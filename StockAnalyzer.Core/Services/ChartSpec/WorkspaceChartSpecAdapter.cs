using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Core.Services.ChartSpec;

/// <summary>
/// Options passed when projecting a saved <see cref="WorkspaceSettings"/> into <see cref="ChartSpecV1"/>.
/// </summary>
public sealed record ChartSpecWorkspaceProjectionOptions(
    PriceScaleType PriceScale = PriceScaleType.Linear,
    ChartAppearanceThemeRequest ThemeMode = ChartAppearanceThemeRequest.Current,
    string? Background = null,
    string? PreferredFontFamily = null,
    int WidthPx = ChartSpecLimits.DefaultWidthPx,
    int HeightPx = ChartSpecLimits.DefaultHeightPx,
    bool IncludeHeader = true,
    bool IncludeVolume = true,
    bool IncludeHistogram = false,
    bool IncludeSavedDrawings = false,
    string? DrawingContextName = null,
    ChartRangeSpec? ExplicitRangeOverride = null);

/// <summary>
/// Bidirectional adapter between persisted <see cref="WorkspaceSettings"/> (SchemaVersion 2) and declarative <see cref="ChartSpecV1"/>.
/// Never mutates <see cref="GlobalChartSettings"/> or writes files to disk.
/// </summary>
public static class WorkspaceChartSpecAdapter
{
    public const string UnsupportedTimeframeReason = "WORKSPACE_UNSUPPORTED_TIMEFRAME";
    public const string UnsupportedChartTypeReason = "WORKSPACE_UNSUPPORTED_CHART_TYPE";
    public const string UnsupportedIndicatorReason = "WORKSPACE_UNSUPPORTED_INDICATOR";
    public const string ViewportNotPersistedReason = "VIEWPORT_NOT_PERSISTED_IN_WORKSPACE_V2";
    public const string DrawingsNotPersistedReason = "DRAWINGS_NOT_PERSISTED_IN_WORKSPACE_V2";

    /// <summary>
    /// Creates an immutable default <see cref="ChartAppearanceSnapshot"/> when no persisted appearance file is supplied.
    /// </summary>
    public static ChartAppearanceSnapshot CreateDefaultAppearanceSnapshot()
    {
        return new ChartAppearanceSnapshot(
            new GlobalChartSettings(),
            Theme.AppThemeMode.Dark,
            Theme.ThemeColors.Dark,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Array.Empty<string>());
    }

    public static ChartSpecProjectionResult<ChartSpecV1> FromWorkspace(
        WorkspaceSettings workspace,
        ChartAppearanceSnapshot? appearance = null,
        DrawingDocumentState? drawings = null,
        ChartSpecWorkspaceProjectionOptions? options = null,
        ChartSpecProjectionMode mode = ChartSpecProjectionMode.Strict,
        SymbolLookupSnapshot? symbolSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        ChartAppearanceSnapshot snapshot = appearance ?? CreateDefaultAppearanceSnapshot();
        ChartSpecWorkspaceProjectionOptions opts = options ?? new ChartSpecWorkspaceProjectionOptions();
        var omitted = new List<ChartSpecUnsupportedItem>();

        string symbol = workspace.SelectedTicker?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return ChartSpecProjectionResult<ChartSpecV1>.Failure(new[]
            {
                new ChartSpecUnsupportedItem(nameof(workspace.SelectedTicker), "Workspace", ChartSpecValidator.InvalidSymbolCode, "Workspace SelectedTicker is empty."),
            });
        }

        if (!TryResolveTimeFrame(workspace.SelectedTimeframe, out TimeFrame frame))
        {
            var item = new ChartSpecUnsupportedItem(
                nameof(workspace.SelectedTimeframe),
                "TimeFrame",
                UnsupportedTimeframeReason,
                $"Workspace timeframe '{workspace.SelectedTimeframe ?? "<null>"}' is not supported (expected Daily, Weekly, or Monthly).");
            if (mode == ChartSpecProjectionMode.Strict)
            {
                return ChartSpecProjectionResult<ChartSpecV1>.Failure(new[] { item });
            }

            omitted.Add(item);
            frame = TimeFrame.D1;
        }

        ChartType chartType = ChartType.Candlestick;
        if (!string.IsNullOrWhiteSpace(workspace.ChartType))
        {
            if (!Enum.TryParse(workspace.ChartType.Trim(), ignoreCase: true, out ChartType parsedType) || !Enum.IsDefined(parsedType))
            {
                var item = new ChartSpecUnsupportedItem(
                    nameof(workspace.ChartType),
                    "ChartType",
                    UnsupportedChartTypeReason,
                    $"Workspace ChartType '{workspace.ChartType}' is not recognized.");
                if (mode == ChartSpecProjectionMode.Strict)
                {
                    return ChartSpecProjectionResult<ChartSpecV1>.Failure(new[] { item });
                }

                omitted.Add(item);
            }
            else
            {
                chartType = parsedType;
            }
        }

        int barCount = workspace.MaxCandleCount > 0 ? Math.Min(workspace.MaxCandleCount, ChartSpecLimits.MaxBarCount) : ChartSpecLimits.DefaultBarCount;
        ChartRangeSpec range = opts.ExplicitRangeOverride ?? ChartRangeSpec.Causal(barCount);

        var indicators = new List<ChartSpecIndicatorEntry>();
        IReadOnlyList<CoreIndicatorSettings> sourceIndicators = workspace.Indicators ?? new List<CoreIndicatorSettings>();
        for (int i = 0; i < sourceIndicators.Count && indicators.Count < ChartSpecLimits.MaxIndicators; i++)
        {
            CoreIndicatorSettings? setting = sourceIndicators[i];
            if (setting is null || setting.TypeEnum is not { } indType || !Enum.IsDefined(indType))
            {
                var item = new ChartSpecUnsupportedItem(
                    setting?.Id ?? $"indicators[{i}]",
                    "Indicator",
                    UnsupportedIndicatorReason,
                    "Indicator entry is null or has an unknown IndicatorType.");
                if (mode == ChartSpecProjectionMode.Strict)
                {
                    return ChartSpecProjectionResult<ChartSpecV1>.Failure(new[] { item });
                }

                omitted.Add(item);
                continue;
            }

            var paramDict = ExtractParameters(setting.ParameterObject);
            var colors = ExtractColors(setting);
            indicators.Add(new ChartSpecIndicatorEntry(
                Id: setting.Id,
                Type: indType,
                Timeframe: setting.Timeframe,
                PriceSource: setting.PriceSource,
                IsEnabled: setting.IsEnabled,
                SourceIndicatorId: setting.SourceIndicatorId,
                SourceOutputSeriesName: setting.SourceOutputSeriesName,
                DynamicPeriodIndicatorId: setting.DynamicPeriodIndicatorId,
                DynamicPeriodOutputSeriesName: setting.DynamicPeriodOutputSeriesName,
                OutputSeriesName: string.IsNullOrWhiteSpace(setting.OutputSeriesName) ? IndicatorResult.MainSeriesName : setting.OutputSeriesName,
                Parameters: paramDict,
                ColorsArgb: colors,
                IsOverlay: setting.IsOverlay,
                MinValue: setting.MinValue,
                MaxValue: setting.MaxValue,
                OverlayPanelId: setting.OverlayPanelId,
                IncludeZeroBaseline: setting.IncludeZeroBaseline));
        }

        IReadOnlyList<ChartSpecDrawingRef> projectedDrawings = ExtractDrawings(drawings, opts.DrawingContextName ?? DrawingContextNames.Standard);

        AiChartPrimarySeriesType seriesType = chartType switch
        {
            ChartType.Line => AiChartPrimarySeriesType.CloseLine,
            ChartType.Area => AiChartPrimarySeriesType.CloseArea,
            ChartType.Invisible => AiChartPrimarySeriesType.None,
            _ => AiChartPrimarySeriesType.Candlestick,
        };

        var appearanceSpec = new ChartAppearanceSpec(
            ThemeMode: opts.ThemeMode,
            Background: opts.Background,
            PreferredFontFamily: opts.PreferredFontFamily,
            WidthPx: opts.WidthPx,
            HeightPx: opts.HeightPx,
            IncludeHeader: opts.IncludeHeader,
            IncludeVolume: opts.IncludeVolume,
            IncludeHistogram: opts.IncludeHistogram,
            IncludeSavedDrawings: opts.IncludeSavedDrawings,
            SeriesType: seriesType);

        string styleHash = ComputeSpecStyleHash(snapshot, appearanceSpec, indicators, range, chartType);
        DateTime savedAtUtc = workspace.LastModified.Kind == DateTimeKind.Utc
            ? workspace.LastModified
            : DateTime.SpecifyKind(workspace.LastModified, DateTimeKind.Utc);

        var spec = new ChartSpecV1(
            SchemaVersion: ChartSpecLimits.CurrentSchemaVersion,
            Symbol: symbol,
            TimeFrame: frame,
            ChartType: chartType,
            PriceScale: opts.PriceScale,
            Range: range,
            Appearance: appearanceSpec,
            Indicators: indicators,
            Drawings: projectedDrawings,
            Provenance: new ChartSpecProvenance(
                StyleHash: styleHash,
                WorkspaceName: workspace.Name,
                WorkspaceSavedAtUtc: savedAtUtc),
            TransformedGroups: drawings?.Contexts.FirstOrDefault(c=>c.ContextName==(opts.DrawingContextName??DrawingContextNames.Standard)).TransformedGroups?.Select(g=>g.Group).ToArray());

        ChartSpecProjectionResult<ChartSpecV1> validation = ChartSpecValidator.Validate(spec, symbolSnapshot);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        return ChartSpecProjectionResult<ChartSpecV1>.Success(spec, omitted);
    }

    public static ChartSpecProjectionResult<WorkspaceSettings> ToWorkspaceSettings(
        ChartSpecV1 spec,
        WorkspaceSettings? baseSettings = null,
        ChartSpecProjectionMode mode = ChartSpecProjectionMode.Strict,
        SymbolLookupSnapshot? symbolSnapshot = null,
        IIndicatorFactory? indicatorFactory = null)
    {
        ChartSpecProjectionResult<ChartSpecV1> validation = ChartSpecValidator.Validate(spec, symbolSnapshot);
        if (!validation.IsSuccess)
        {
            return ChartSpecProjectionResult<WorkspaceSettings>.Failure(validation.OmittedItems);
        }

        var omitted = new List<ChartSpecUnsupportedItem>();
        IIndicatorFactory factory = indicatorFactory ?? IndicatorFactory.Default;

        int maxCandleCount = baseSettings?.MaxCandleCount > 0 ? baseSettings.MaxCandleCount : ChartSpecLimits.DefaultBarCount;
        if (spec.Range.Kind == ChartRangeKind.CausalWindow && spec.Range.CausalWindow is not null)
        {
            maxCandleCount = spec.Range.CausalWindow.BarCount;
        }
        else if (spec.Range.Kind == ChartRangeKind.VisibleViewport)
        {
            var item = new ChartSpecUnsupportedItem(
                nameof(ChartSpecV1.Range),
                "Range",
                ViewportNotPersistedReason,
                "VisibleViewport range cannot be persisted in WorkspaceSettings v2; retaining bar count fallback.");
            if (mode == ChartSpecProjectionMode.Strict)
            {
                return ChartSpecProjectionResult<WorkspaceSettings>.Failure(new[] { item });
            }

            omitted.Add(item);
        }

        if (spec.Drawings.Count > 0)
        {
            var item = new ChartSpecUnsupportedItem(
                nameof(ChartSpecV1.Drawings),
                "Drawings",
                DrawingsNotPersistedReason,
                "Drawing objects are stored separately in DrawingDocumentState and are not embedded in WorkspaceSettings v2.");
            if (mode == ChartSpecProjectionMode.Strict)
            {
                return ChartSpecProjectionResult<WorkspaceSettings>.Failure(new[] { item });
            }

            omitted.Add(item);
        }

        if (!MonitoringTimeframes.TryFrom(spec.TimeFrame, out TimeframeType timeframeType))
        {
            return ChartSpecProjectionResult<WorkspaceSettings>.Failure(new[]
            {
                new ChartSpecUnsupportedItem(nameof(spec.TimeFrame), "TimeFrame", ChartSpecValidator.UnsupportedTimeFrameCode, $"Unsupported TimeFrame '{spec.TimeFrame}'."),
            });
        }

        var result = CloneBaseWorkspace(baseSettings);
        result.SchemaVersion = WorkspaceSettings.CurrentSchemaVersion;
        result.SelectedTicker = spec.Symbol;
        result.SelectedTimeframe = timeframeType.ToString();
        result.ChartType = spec.ChartType.ToString();
        result.MaxCandleCount = maxCandleCount;
        result.Indicators = new List<CoreIndicatorSettings>(spec.Indicators.Count);

        for (int i = 0; i < spec.Indicators.Count; i++)
        {
            ChartSpecIndicatorEntry entry = spec.Indicators[i];
            ICoreIndicator? indicator = factory.Create(entry.Type);
            if (indicator is null)
            {
                var item = new ChartSpecUnsupportedItem(
                    entry.Id,
                    "Indicator",
                    UnsupportedIndicatorReason,
                    $"IndicatorType '{entry.Type}' is not registered in IndicatorFactory.");
                if (mode == ChartSpecProjectionMode.Strict)
                {
                    return ChartSpecProjectionResult<WorkspaceSettings>.Failure(new[] { item });
                }

                omitted.Add(item);
                continue;
            }

            CoreIndicatorSettings settings = indicator.GetDefaultSettings();
            settings.Id = entry.Id;
            settings.TypeEnum = entry.Type;
            settings.IsEnabled = entry.IsEnabled;
            settings.Timeframe = entry.Timeframe;
            settings.PriceSource = entry.PriceSource;
            settings.SourceIndicatorId = entry.SourceIndicatorId;
            settings.SourceOutputSeriesName = entry.SourceOutputSeriesName;
            settings.DynamicPeriodIndicatorId = entry.DynamicPeriodIndicatorId;
            settings.DynamicPeriodOutputSeriesName = entry.DynamicPeriodOutputSeriesName;
            settings.OutputSeriesName = string.IsNullOrWhiteSpace(entry.OutputSeriesName)
                ? IndicatorResult.MainSeriesName
                : entry.OutputSeriesName;
            settings.IsOverlay = entry.IsOverlay;
            settings.MinValue = entry.MinValue;
            settings.MaxValue = entry.MaxValue;
            settings.OverlayPanelId = entry.OverlayPanelId;
            settings.IncludeZeroBaseline = entry.IncludeZeroBaseline;

            if (entry.ColorsArgb.Count > 0)
            {
                settings.Color = IndicatorColor.FromUInt(entry.ColorsArgb[0]);
            }

            ApplyParameters(settings.ParameterObject, entry.Parameters);
            settings.UpdateDisplayName();
            result.Indicators.Add(settings);
        }

        return ChartSpecProjectionResult<WorkspaceSettings>.Success(result, omitted);
    }

    internal static string ComputeSpecStyleHash(
        ChartAppearanceSnapshot snapshot,
        ChartAppearanceSpec appearance,
        IReadOnlyList<ChartSpecIndicatorEntry> indicators,
        ChartRangeSpec range,
        ChartType chartType)
    {
        ChartBackgroundSpec bgSpec = ChartBackgroundSpec.Default;
        if (appearance.Background is not null && ChartBackgroundSpec.TryParse(appearance.Background, out ChartBackgroundSpec parsedBg))
        {
            bgSpec = parsedBg;
        }

        ChartRenderPalette palette = ChartRenderPalette.FromUserAppearance(snapshot, bgSpec);
        var hashIndicators = new List<ChartStyleHashIndicatorEntry>(indicators.Count);
        for (int i = 0; i < indicators.Count; i++)
        {
            ChartSpecIndicatorEntry ind = indicators[i];
            if (!ind.IsEnabled)
            {
                continue;
            }

            var paramPairs = new List<KeyValuePair<string, string>>(ind.Parameters.Count + 2);
            foreach ((string k, string v) in ind.Parameters)
            {
                paramPairs.Add(new KeyValuePair<string, string>(k.ToLowerInvariant(), v));
            }

            paramPairs.Add(new KeyValuePair<string, string>("pricesource", ind.PriceSource.ToString()));
            if (ind.Timeframe != IndicatorTimeframe.SameAsChart)
            {
                paramPairs.Add(new KeyValuePair<string, string>("timeframe", ind.Timeframe.ToString()));
            }

            var colors = new List<IndicatorColor>(ind.ColorsArgb.Count);
            for (int c = 0; c < ind.ColorsArgb.Count; c++)
            {
                colors.Add(IndicatorColor.FromUInt(ind.ColorsArgb[c]));
            }

            hashIndicators.Add(new ChartStyleHashIndicatorEntry(
                ind.Id,
                ind.Type.ToString(),
                ind.IsOverlay ? "overlay" : (ind.OverlayPanelId ?? ind.Id),
                paramPairs,
                colors));
        }

        int barCount = range.Kind == ChartRangeKind.CausalWindow && range.CausalWindow is not null
            ? range.CausalWindow.BarCount
            : 0;
        string? startDate = range.Kind == ChartRangeKind.VisibleViewport && range.VisibleViewport is not null
            ? range.VisibleViewport.StartUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : null;
        string? endDate = range.Kind == ChartRangeKind.VisibleViewport && range.VisibleViewport is not null
            ? range.VisibleViewport.EndUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : range.CausalWindow?.EndDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var hashSnapshot = new ChartStyleHashSnapshot(
            StyleName: ChartRenderProfile.UserSettingsStyleName,
            ThemeMode: appearance.ThemeMode == ChartAppearanceThemeRequest.Current
                ? snapshot.EffectiveThemeMode.ToString()
                : appearance.ThemeMode.ToString(),
            IncludeHeader: appearance.IncludeHeader,
            IncludeVolume: appearance.IncludeVolume,
            IncludeHistogram: appearance.IncludeHistogram,
            IncludeSavedDrawings: appearance.IncludeSavedDrawings,
            Width: appearance.WidthPx,
            Height: appearance.HeightPx,
            BarCount: barCount,
            Background: palette.Background,
            Grid: palette.Grid,
            AxisText: palette.Text,
            Bullish: palette.Up,
            Bearish: palette.Down,
            Doji: palette.Doji,
            VolumeUp: palette.VolumeUp,
            VolumeDown: palette.VolumeDown,
            Indicators: hashIndicators,
            StartDate: startDate,
            EndDate: endDate,
            CompleteBarsOnly: range.CausalWindow?.CompleteBarsOnly ?? false,
            Preset: appearance.Preset?.ToString(),
            SeriesType: chartType == ChartType.Candlestick ? null : chartType.ToString(),
            Normalize: appearance.Normalization == ChartNormalizationMode.None ? null : appearance.Normalization.ToString(),
            MinBarsToRender: appearance.MinBarsToRender,
            Baseline: null,
            Minimal: null,
            BackgroundMode: bgSpec.StyleHashBackgroundMode,
            YAxisScaleMode: appearance.YAxisScaleMode?.ToString(),
            CompactVerticalPaddingPercent: appearance.CompactVerticalPaddingPercent);

        return ChartStyleHashBuilder.ComputeHash(hashSnapshot);
    }

    private static bool TryResolveTimeFrame(string? saved, out TimeFrame frame)
    {
        frame = default;
        if (string.IsNullOrWhiteSpace(saved))
        {
            return false;
        }

        if (Enum.TryParse(saved.Trim(), ignoreCase: true, out TimeframeType type) && MonitoringTimeframes.IsSupported(type))
        {
            frame = MonitoringTimeframes.ToCoreTimeFrame(type);
            return true;
        }

        if (Enum.TryParse(saved.Trim(), ignoreCase: true, out TimeFrame direct) && DataServiceTimeFrames.Supported.Contains(direct))
        {
            frame = direct;
            return true;
        }

        return false;
    }

    private static IReadOnlyDictionary<string, string> ExtractParameters(CoreIndicatorParameterBase? parameterObject)
    {
        if (parameterObject is null)
        {
            return new Dictionary<string, string>();
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (PropertyInfo prop in parameterObject.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead || !prop.CanWrite || prop.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (string.Equals(prop.Name, "PriceSource", StringComparison.Ordinal))
            {
                continue;
            }

            object? val = prop.GetValue(parameterObject);
            if (val is null)
            {
                continue;
            }

            string formatted = val switch
            {
                IFormattable formattable when val is not Enum => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => val.ToString() ?? string.Empty,
            };
            result[prop.Name] = formatted;
        }

        return result;
    }

    internal static void ApplyParameters(CoreIndicatorParameterBase? parameterObject, IReadOnlyDictionary<string, string> values)
    {
        if (parameterObject is null || values.Count == 0)
        {
            return;
        }

        Type type = parameterObject.GetType();
        foreach ((string key, string raw) in values)
        {
            PropertyInfo? prop = type.GetProperty(key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is null || !prop.CanWrite || prop.GetIndexParameters().Length > 0)
            {
                continue;
            }

            Type targetType = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
            object? converted = ConvertParameterValue(raw, targetType);
            if (converted is not null)
            {
                prop.SetValue(parameterObject, converted);
            }
        }
    }

    private static object? ConvertParameterValue(string raw, Type targetType)
    {
        if (targetType == typeof(string))
        {
            return raw;
        }

        if (targetType == typeof(int) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i))
        {
            return i;
        }

        if (targetType == typeof(long) && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
        {
            return l;
        }

        if (targetType == typeof(decimal) && decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal dec))
        {
            return dec;
        }

        if (targetType == typeof(double) && double.TryParse(raw, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d))
        {
            return d;
        }

        if (targetType == typeof(float) && float.TryParse(raw, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out float f) && float.IsFinite(f))
        {
            return f;
        }

        if (targetType == typeof(bool) && bool.TryParse(raw, out bool b))
        {
            return b;
        }

        if (targetType.IsEnum && Enum.TryParse(targetType, raw, ignoreCase: true, out object? enumVal))
        {
            return enumVal;
        }

        return null;
    }

    private static IReadOnlyList<uint> ExtractColors(CoreIndicatorSettings setting)
    {
        var colors = new List<uint>();
        if (setting.SeriesColors is { Count: > 0 })
        {
            for (int i = 0; i < setting.SeriesColors.Count; i++)
            {
                colors.Add(ToArgbUInt(setting.SeriesColors[i].Color));
            }
        }
        else
        {
            colors.Add(ToArgbUInt(setting.Color));
        }

        return colors;
    }

    internal static uint ToArgbUInt(IndicatorColor color)
        => ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    private static IReadOnlyList<ChartSpecDrawingRef> ExtractDrawings(DrawingDocumentState? state, string contextName)
    {
        if (state is null)
        {
            return Array.Empty<ChartSpecDrawingRef>();
        }

        foreach (DrawingContextState ctx in state.Value.Contexts)
        {
            if (!string.Equals(ctx.ContextName, contextName, StringComparison.Ordinal))
            {
                continue;
            }

            var refs = new List<ChartSpecDrawingRef>(ctx.Objects.Count);
            var members=ctx.TransformedGroups?.SelectMany(g=>g.Group.Children).Where(ch=>!ch.IsSubgroup).Select(ch=>ch.ChildId).ToHashSet();
            foreach (DrawingObjectRecord obj in ctx.Objects)
            {
                bool isVisible = DrawingStoredOptions.IsVisible(obj.StyleAndParameters);
                LineExtendMode extend = DrawingStoredOptions.ReadLineExtendMode(obj.StyleAndParameters);
                ChannelMode channel = DrawingStoredOptions.ReadChannelMode(obj.StyleAndParameters);
                refs.Add(new ChartSpecDrawingRef(
                    obj.ObjectId,
                    obj.TypeName,
                    obj.Panel,
                    obj.CoordinateKind,
                    obj.Points,
                    ChartSpecDrawingOwner.User,
                    isVisible,
                    extend,
                    channel,
                    obj.Declaration, ReadUserPaint(obj,members?.Contains(obj.ObjectId)==true)));
            }

            return refs;
        }

        return Array.Empty<ChartSpecDrawingRef>();
    }

    private static DrawingDeclarationPaint? ReadUserPaint(DrawingObjectRecord obj,bool groupLeaf)
    {
        if ((obj.Declaration is not { Path:null } && !(groupLeaf && obj.Declaration is null)) || !obj.StyleAndParameters.TryGetValue("Color",out var color) ||
            !obj.StyleAndParameters.TryGetValue("Thickness",out var thickness)) return null;
        string? text=color is System.Text.Json.JsonElement {ValueKind:System.Text.Json.JsonValueKind.String} element ? element.GetString() : color as string;
        if (text is null) throw new ArgumentException("Invalid saved declaration stroke color.");
        if (!SkiaSharp.SKColor.TryParse(text,out var stroke))
        {
            // Pre-canonical GUI metadata can contain an Avalonia named color.
            if (!Enum.TryParse<System.Drawing.KnownColor>(text,true,out var known) ||
                !string.Equals(known.ToString(),text,StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Invalid saved declaration stroke color.");
            stroke=new SkiaSharp.SKColor(unchecked((uint)System.Drawing.Color.FromKnownColor(known).ToArgb()));
        }
        double width = thickness switch
        {
            System.Text.Json.JsonElement {ValueKind:System.Text.Json.JsonValueKind.Number} n when n.TryGetDouble(out var v) => v,
            double d => d, float f => f, decimal m => (double)m, int i => i, _ => double.NaN
        };
        if (!double.IsFinite(width) || width<0 || width>float.MaxValue)
            throw new ArgumentException("Invalid saved declaration stroke width.");
        return new((uint)stroke,width);
    }

    private static WorkspaceSettings CloneBaseWorkspace(WorkspaceSettings? baseSettings)
    {
        if (baseSettings is null)
        {
            return new WorkspaceSettings();
        }

        return new WorkspaceSettings
        {
            Name = baseSettings.Name,
            LastModified = baseSettings.LastModified,
            ThemeSettings = new Dictionary<string, string>(baseSettings.ThemeSettings),
            LeftPanelWidth = baseSettings.LeftPanelWidth,
            RightPanelWidth = baseSettings.RightPanelWidth,
            TopPanelHeight = baseSettings.TopPanelHeight,
            BottomPanelHeight = baseSettings.BottomPanelHeight,
            IsLeftPanelVisible = baseSettings.IsLeftPanelVisible,
            IsRightPanelVisible = baseSettings.IsRightPanelVisible,
            IsTopPanelVisible = baseSettings.IsTopPanelVisible,
            IsBottomPanelVisible = baseSettings.IsBottomPanelVisible,
            IsLeftPanelPinned = baseSettings.IsLeftPanelPinned,
            IsRightPanelPinned = baseSettings.IsRightPanelPinned,
            IsTopPanelPinned = baseSettings.IsTopPanelPinned,
            IsBottomPanelPinned = baseSettings.IsBottomPanelPinned,
            IsMainWindowVisible = baseSettings.IsMainWindowVisible,
            IsSubWindowVisible = baseSettings.IsSubWindowVisible,
            SelectedWatchlistId = baseSettings.SelectedWatchlistId,
            TickerListSidebarWidth = baseSettings.TickerListSidebarWidth,
            TickerListVisibleColumns = new List<string>(baseSettings.TickerListVisibleColumns),
            BacktestTradeVisibleColumns = new List<string>(baseSettings.BacktestTradeVisibleColumns),
            BacktestMetricVisibleNames = new List<string>(baseSettings.BacktestMetricVisibleNames),
            ScreenerResultsVisibleColumns = new List<string>(baseSettings.ScreenerResultsVisibleColumns),
        };
    }
}
