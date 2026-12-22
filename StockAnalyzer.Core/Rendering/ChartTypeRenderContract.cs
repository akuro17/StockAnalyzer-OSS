using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Chart;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Core.Rendering;

public static class ChartTypeRenderContract
{
    public const int MinImageLineCount = 1;
    public const int MaxImageLineCount = 20;

    public static ChartRenderAxisKind AxisKind(ChartType type) => type == ChartType.ReverseWatch ? ChartRenderAxisKind.XY
        : ChartTypeCapabilitiesRegistry.Get(type).IsIndexBased ? ChartRenderAxisKind.Index : ChartRenderAxisKind.Time;

    public static bool AllowsVolume(ChartType type) =>
        AxisKind(type) == ChartRenderAxisKind.Time && type != ChartType.RelativePerformance;

    public static bool UsesCloseStyle(ChartType type) => type is ChartType.Line or ChartType.Area;

    public static ChartType ParseType(string value) => ParseNamedEnum<ChartType>(value, "chartType");

    public static ChartTypeParameterOverrides ParseParameters(ChartType type, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("parameters must be an object.", "parameters");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new ChartTypeParameterOverrides();
        bool sized = type is ChartType.Renko or ChartType.Kagi or ChartType.PointAndFigure;
        foreach (JsonProperty property in value.EnumerateObject())
        {
            string key = property.Name;
            if (!seen.Add(key))
                throw new ArgumentException($"Duplicate parameter '{key}'.", "parameters");
            if (sized)
            {
                result = key switch
                {
                    "sizingMode" => result with { SizingMode = EnumValue<ChartSizingMode>(property) },
                    "size" => result with { Size = DecimalValue(property) },
                    "percentage" => result with { Percentage = DecimalValue(property) },
                    "atrPeriod" => result with { AtrPeriod = IntValue(property) },
                    "atrMultiplier" => result with { AtrMultiplier = DecimalValue(property) },
                    "roundingMode" => result with { RoundingMode = EnumValue<ChartRoundingMode>(property) },
                    "fallbackMode" => result with { FallbackMode = EnumValue<AutoFallbackMode>(property) },
                    "reversal" when type is ChartType.PointAndFigure or ChartType.Renko => result with { Reversal = IntValue(property) },
                    "initialColumn" when type == ChartType.Kagi => result with { InitialColumn = IntValue(property) },
                    _ => throw Unsupported(type, key),
                };
            }
            else if (type == ChartType.ThreeLineBreak)
            {
                result = key switch
                {
                    "lineCount" => result with { LineCount = IntValue(property) },
                    "minimumMove" => result with { MinimumMove = DecimalValue(property) },
                    "tolerance" => result with { Tolerance = DecimalValue(property) },
                    _ => throw Unsupported(type, key),
                };
            }
            else
            {
                throw Unsupported(type, key);
            }
        }

        ValidateOverrides(result);
        return result;
    }

    public static ResolvedChartRenderSpec Resolve(
        ChartType type,
        ChartTypeParameterOverrides? input,
        GlobalChartSettings settings,
        bool settingsMissing = false)
    {
        input ??= new ChartTypeParameterOverrides();
        ValidateOverrides(input);
        var spec = new ResolvedChartRenderSpec(type, AxisKind(type));
        switch (type)
        {
            case ChartType.Dot:
                if (!Enum.IsDefined(settings.DotShape))
                    throw new ArgumentOutOfRangeException(nameof(settings.DotShape));
                if (!double.IsFinite(settings.DotBaseRadius)
                    || settings.DotBaseRadius < ChartSettingsConstants.MinDotBaseRadius
                    || settings.DotBaseRadius > ChartSettingsConstants.MaxDotBaseRadius)
                    throw new ArgumentOutOfRangeException(nameof(settings.DotBaseRadius));
                return spec with
                {
                    DotAppearance = new DotPrimaryAppearance(
                        ResolveSavedDotColor(settings.DotUpColor, nameof(settings.DotUpColor)),
                        ResolveSavedDotColor(settings.DotDownColor, nameof(settings.DotDownColor)),
                        ResolveSavedDotColor(settings.DotNaturalColor, nameof(settings.DotNaturalColor)),
                        (float)settings.DotBaseRadius, settings.DotShape),
                };
            case ChartType.ThreeLineBreak:
                return spec with
                {
                    LineCount = input.LineCount ?? ChartConstants.DefaultThreeLineBreakLineCount,
                    MinimumMove = input.MinimumMove ?? ChartConstants.DefaultThreeLineBreakMinMove,
                    Tolerance = input.Tolerance ?? ChartConstants.ThreeLineBreakTrendThreshold,
                    ParameterOrigin = input.LineCount.HasValue ? "Request" : "ChartDefault",
                };
            case ChartType.Renko:
            case ChartType.Kagi:
            case ChartType.PointAndFigure:
                var saved = type switch
                {
                    ChartType.Renko => new BlockChartSizingSpec(settings.RenkoSizingMode, settings.RenkoBrickSize, settings.RenkoBrickPercent, settings.RenkoAtrPeriod, settings.RenkoAtrMultiplier, settings.RenkoRoundingMode, settings.RenkoFallbackMode),
                    ChartType.Kagi => new BlockChartSizingSpec(settings.KagiReversalMode, settings.KagiReversalAmount, settings.KagiReversalPercent, settings.KagiAtrPeriod, settings.KagiAtrMultiplier, settings.KagiRoundingMode, settings.KagiFallbackMode),
                    _ => new BlockChartSizingSpec(settings.PnfSizingMode, settings.PnfBoxSize, settings.PnfBoxPercent, settings.PnfAtrPeriod, settings.PnfAtrMultiplier, settings.PnfRoundingMode, settings.PnfFallbackMode),
                };
                ValidateSizing(saved);
                if (type == ChartType.Kagi &&
                    (!float.IsFinite(settings.KagiLineThickness)
                     || settings.KagiLineThickness < ChartSettingsConstants.MinBlockChartLineThickness
                     || settings.KagiLineThickness > ChartSettingsConstants.MaxBlockChartLineThickness))
                {
                    throw new ArgumentOutOfRangeException(nameof(settings.KagiLineThickness),
                        FormattableString.Invariant(
                            $"Expected {ChartSettingsConstants.MinBlockChartLineThickness} through {ChartSettingsConstants.MaxBlockChartLineThickness}."));
                }

                int? reversal = type switch
                {
                    ChartType.PointAndFigure => input.Reversal ?? settings.PnfReversal,
                    ChartType.Renko => input.Reversal ?? settings.RenkoReversal,
                    _ => null,
                };
                int? column = type == ChartType.Kagi ? input.InitialColumn ?? settings.KagiInitialColumn : null;
                ValidateOverrides(new ChartTypeParameterOverrides(Reversal: reversal, InitialColumn: column));
                return spec with
                {
                    Sizing = new BlockChartSizingSpec(
                        input.SizingMode ?? saved.Mode, input.Size ?? saved.ManualSize,
                        input.Percentage ?? saved.Percentage, input.AtrPeriod ?? saved.AtrPeriod,
                        input.AtrMultiplier ?? saved.AtrMultiplier, input.RoundingMode ?? saved.Rounding,
                        input.FallbackMode ?? saved.Fallback),
                    Reversal = reversal,
                    InitialColumn = column,
                    KagiAppearance = type == ChartType.Kagi
                        ? new(
                            HsvData.FromHtmlSafe(settings.KagiBullishColor).ToIndicatorColor(),
                            HsvData.FromHtmlSafe(settings.KagiBearishColor).ToIndicatorColor(),
                            settings.KagiLineThickness)
                        : null,
                    PnfAppearance = type == ChartType.PointAndFigure
                        ? new(HsvData.FromHtmlSafe(settings.PnfBullishColor).ToIndicatorColor(),
                            HsvData.FromHtmlSafe(settings.PnfBearishColor).ToIndicatorColor())
                        : null,
                    ParameterOrigin = settingsMissing ? "ChartDefault" : "SavedSettings",
                };
            case ChartType.ReverseWatch:
                Range(settings.ReverseWatchPeriod, ChartSettingsConstants.MinReverseWatchPeriod, ChartSettingsConstants.MaxReverseWatchPeriod, "ReverseWatchPeriod");
                Range(settings.ReverseWatchDataCount, ChartSettingsConstants.MinReverseWatchDataCount, ChartSettingsConstants.MaxReverseWatchDataCount, "ReverseWatchDataCount");
                return spec with
                {
                    ReverseWatch = new(settings.ReverseWatchPeriod, settings.ReverseWatchIsMaBased, settings.ReverseWatchIsLogScaleVolume, settings.ReverseWatchDataCount),
                    ParameterOrigin = settingsMissing ? "ChartDefault" : "SavedSettings",
                };
            case ChartType.RelativePerformance:
                if (!Enum.IsDefined(settings.RelativePerformanceMode))
                    throw new ArgumentException("Invalid saved comparison mode.");
                Range(settings.ComparisonZScorePeriod, 1, ComparisonSeriesDefaults.MaxZScorePeriod, "ComparisonZScorePeriod");
                return spec with { ComparisonMode = settings.RelativePerformanceMode, ComparisonZScorePeriod = settings.ComparisonZScorePeriod };
            default:
                return spec;
        }
    }

    private static void ValidateSizing(BlockChartSizingSpec value) => ValidateOverrides(new(
        value.Mode, value.ManualSize, value.Percentage, value.AtrPeriod,
        value.AtrMultiplier, value.Rounding, value.Fallback));

    private static void ValidateOverrides(ChartTypeParameterOverrides p)
    {
        if (p.SizingMode is { } mode && !Enum.IsDefined(mode)
            || p.RoundingMode is { } rounding && !Enum.IsDefined(rounding)
            || p.FallbackMode is { } fallback && !Enum.IsDefined(fallback))
            throw new ArgumentException("Invalid sizing, rounding or fallback mode.", "parameters");
        Range(p.Size, ChartSettingsConstants.MinBlockChartSize, (decimal)IndicatorDefaultConstants.BlockChartOverlayMaxSize, "size");
        Range(p.Percentage, ChartSettingsConstants.MinBlockChartPercentage, ChartSettingsConstants.MaxBlockChartPercentage, "percentage");
        Range(p.AtrPeriod, IndicatorDefaultConstants.BlockChartOverlayMinAtrPeriod, IndicatorDefaultConstants.BlockChartOverlayMaxAtrPeriod, "atrPeriod");
        Range(p.AtrMultiplier, (decimal)IndicatorDefaultConstants.BlockChartOverlayMinAtrMultiplier, (decimal)IndicatorDefaultConstants.BlockChartOverlayMaxAtrMultiplier, "atrMultiplier");
        Range(p.Reversal, ChartSettingsConstants.MinPnfReversal, ChartSettingsConstants.MaxPnfReversal, "reversal");
        Range(p.InitialColumn, 0, 10000, "initialColumn");
        Range(p.LineCount, MinImageLineCount, MaxImageLineCount, "lineCount");
        Range(p.MinimumMove, 0m, decimal.MaxValue, "minimumMove");
        Range(p.Tolerance, 0m, decimal.MaxValue, "tolerance");
    }

    private static IndicatorColor ResolveSavedDotColor(string? value, string setting)
    {
        string? color = value?.Trim();
        if (color is null || color.Length is not (7 or 9) || color[0] != '#' || color[1] == '#')
            throw new ArgumentException("Expected a saved chart hex color.", setting);
        // Observe invalid saved values before GlobalChartSettings.Validate replaces them with defaults.
        // Reuse the GUI's HTML/HSV conversion, including legal transparent saved colors.
        HsvData parsed = HsvData.FromHtmlSafe(color, new HsvData { A = double.NaN });
        if (!double.IsFinite(parsed.A))
            throw new ArgumentException("Expected a saved chart hex color.", setting);
        return parsed.ToIndicatorColor();
    }

    private static void Range(decimal? value, decimal min, decimal max, string key)
    {
        if (value is { } x && (x < min || x > max))
            throw new ArgumentOutOfRangeException(key, value, FormattableString.Invariant($"Expected {min} through {max}."));
    }

    private static T ParseNamedEnum<T>(string value, string key) where T : struct, Enum =>
        Enum.GetNames<T>().Any(name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase))
            && Enum.TryParse(value, true, out T parsed) ? parsed
            : throw new ArgumentException($"Unknown {key}.", key);
    private static T EnumValue<T>(JsonProperty p) where T : struct, Enum =>
        p.Value.ValueKind == JsonValueKind.String ? ParseNamedEnum<T>(p.Value.GetString()!, p.Name)
        : throw new ArgumentException($"'{p.Name}' must be a named string value.", "parameters");
    private static decimal DecimalValue(JsonProperty p) =>
        p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDecimal(out decimal value) ? value
        : throw new ArgumentException($"'{p.Name}' must be a decimal number.", "parameters");
    private static int IntValue(JsonProperty p) =>
        p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int value) ? value
        : throw new ArgumentException($"'{p.Name}' must be an integer.", "parameters");
    private static ArgumentException Unsupported(ChartType type, string key) =>
        new($"Parameter '{key}' is not supported for {type}.", "parameters");
}
