using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Core.Services.ChartSpec;

/// <summary>
/// Validates <see cref="ChartSpecV1"/> instances strictly before projection, opening, or rendering.
/// Rejects unsupported schema versions, invalid ranges, unsafe paths/URLs/scripts, and resource-cap violations.
/// </summary>
public static class ChartSpecValidator
{
    public const string UnsupportedSchemaVersionCode = "UNSUPPORTED_SPEC_VERSION";
    public const string InvalidSymbolCode = "INVALID_SYMBOL";
    public const string UnsupportedTimeFrameCode = "UNSUPPORTED_TIMEFRAME";
    public const string InvalidChartTypeCode = "INVALID_CHART_TYPE";
    public const string InvalidPriceScaleCode = "INVALID_PRICE_SCALE";
    public const string InvalidRangeCode = "INVALID_RANGE";
    public const string InvalidAppearanceCode = "INVALID_APPEARANCE";
    public const string InvalidIndicatorCode = "INVALID_INDICATOR";
    public const string InvalidDrawingCode = "INVALID_DRAWING";
    public const string UnsafeInputCode = "UNSAFE_INPUT";

    public static ChartSpecProjectionResult<ChartSpecV1> Validate(
        ChartSpecV1? spec,
        SymbolLookupSnapshot? snapshot = null)
    {
        if (spec is null)
        {
            return ChartSpecProjectionResult<ChartSpecV1>.Failure(new[]
            {
                new ChartSpecUnsupportedItem("spec", "Spec", InvalidSymbolCode, "ChartSpecV1 must not be null."),
            });
        }

        var errors = new List<ChartSpecUnsupportedItem>();

        if (spec.SchemaVersion != ChartSpecLimits.CurrentSchemaVersion)
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(spec.SchemaVersion),
                "Version",
                UnsupportedSchemaVersionCode,
                $"SchemaVersion {spec.SchemaVersion} is unsupported; expected {ChartSpecLimits.CurrentSchemaVersion}."));
        }

        ValidateSymbol(spec.Symbol, snapshot, errors);

        if (!DataServiceTimeFrames.Supported.Contains(spec.TimeFrame))
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(spec.TimeFrame),
                "TimeFrame",
                UnsupportedTimeFrameCode,
                $"TimeFrame '{spec.TimeFrame}' is not supported; expected D1, W1, or MN1."));
        }

        if (!Enum.IsDefined(spec.ChartType))
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(spec.ChartType),
                "ChartType",
                InvalidChartTypeCode,
                $"Unknown ChartType '{spec.ChartType}'."));
        }

        if (!Enum.IsDefined(spec.PriceScale))
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(spec.PriceScale),
                "PriceScale",
                InvalidPriceScaleCode,
                $"Unknown PriceScale '{spec.PriceScale}'."));
        }

        ValidateRange(spec.Range, errors);
        ValidateAppearance(spec.Appearance, errors);
        ValidateIndicators(spec.Indicators, errors);
        ValidateDrawings(spec.Drawings, errors);
        if(spec.TransformedGroups is {} groups)
        {
            var checkedGraph=StockAnalyzer.Core.Drawing.TransformedGroupValidator.ValidateGraph(groups,spec.PriceScale);
            if(!checkedGraph.IsValid) errors.Add(new("TransformedGroups","Drawings",InvalidDrawingCode,checkedGraph.Errors[0].Message));
            else if(spec.Drawings is not null)
            {
                var leaves=spec.Drawings.Where(d=>d is not null).GroupBy(d=>d.ObjectId).ToDictionary(g=>g.Key,g=>g.First());
                if(groups.Any(g=>g.Owner!=DrawingOwnerKind.User || leaves.ContainsKey(g.GroupId) ||
                    g.Children.Any(c=>!c.IsSubgroup && (!leaves.TryGetValue(c.ChildId,out var leaf) || leaf.Owner!=ChartSpecDrawingOwner.User ||
                        leaf.CoordinateKind!=(c.Domain==GroupCoordinateDomain.NormalizedScreenOverlay?DrawingCoordinateKind.ViewportNormalized:DrawingCoordinateKind.UtcTime))))) errors.Add(new("TransformedGroups","Drawings",InvalidDrawingCode,"Group child/owner identity differs."));
            }
        }

        return errors.Count == 0
            ? ChartSpecProjectionResult<ChartSpecV1>.Success(spec)
            : ChartSpecProjectionResult<ChartSpecV1>.Failure(errors);
    }

    internal static bool ContainsUnsafeToken(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsControl(c) && c != '\n' && c != '\r' && c != '\t')
            {
                return true;
            }
        }

        if (text.Contains("..", StringComparison.Ordinal)
            || text.Contains("://", StringComparison.OrdinalIgnoreCase)
            || text.Contains("javascript:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<script", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static void ValidateSymbol(string? symbol, SymbolLookupSnapshot? snapshot, List<ChartSpecUnsupportedItem> errors)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            errors.Add(new ChartSpecUnsupportedItem(nameof(ChartSpecV1.Symbol), "Symbol", InvalidSymbolCode, "Symbol must not be empty."));
            return;
        }

        string trimmed = symbol.Trim();
        if (trimmed.Length > ChartSpecLimits.MaxSymbolLength)
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(ChartSpecV1.Symbol),
                "Symbol",
                InvalidSymbolCode,
                $"Symbol length {trimmed.Length} exceeds limit {ChartSpecLimits.MaxSymbolLength}."));
            return;
        }

        if (ContainsUnsafeToken(trimmed) || trimmed.Contains('\\', StringComparison.Ordinal))
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(ChartSpecV1.Symbol),
                "Symbol",
                UnsafeInputCode,
                "Symbol contains disallowed path, control, or URL characters."));
            return;
        }

        if (snapshot is not null)
        {
            SymbolClassification classification = snapshot.Classify(trimmed);
            if (classification.Kind == SymbolClassificationKind.Unresolved)
            {
                errors.Add(new ChartSpecUnsupportedItem(
                    nameof(ChartSpecV1.Symbol),
                    "Symbol",
                    InvalidSymbolCode,
                    $"Symbol '{trimmed}' is invalid or could not be classified."));
            }

            return;
        }

        if (SyntheticSymbolParser.IsSyntheticExpression(trimmed))
        {
            if (!SyntheticSymbolParser.TryParse(trimmed, out SyntheticSymbolExpression expr) || !expr.IsOperatorSupported)
            {
                errors.Add(new ChartSpecUnsupportedItem(
                    nameof(ChartSpecV1.Symbol),
                    "Symbol",
                    InvalidSymbolCode,
                    $"Synthetic symbol expression '{trimmed}' is invalid or uses an unsupported operator."));
            }

            return;
        }

        if (!TickerSymbol.TryCanonicalizeNonSynthetic(trimmed, out _))
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(ChartSpecV1.Symbol),
                "Symbol",
                InvalidSymbolCode,
                $"Symbol '{trimmed}' contains invalid ticker characters."));
        }
    }

    private static void ValidateRange(ChartRangeSpec? range, List<ChartSpecUnsupportedItem> errors)
    {
        if (range is null)
        {
            errors.Add(new ChartSpecUnsupportedItem(nameof(ChartSpecV1.Range), "Range", InvalidRangeCode, "Range must not be null."));
            return;
        }

        if (!Enum.IsDefined(range.Kind))
        {
            errors.Add(new ChartSpecUnsupportedItem(nameof(ChartSpecV1.Range), "Range", InvalidRangeCode, $"Unknown Range.Kind '{range.Kind}'."));
            return;
        }

        switch (range.Kind)
        {
            case ChartRangeKind.CausalWindow:
                if (range.CausalWindow is null || range.VisibleViewport is not null)
                {
                    errors.Add(new ChartSpecUnsupportedItem(
                        nameof(ChartSpecV1.Range),
                        "Range",
                        InvalidRangeCode,
                        "CausalWindow range requires CausalWindow payload and null VisibleViewport."));
                    return;
                }

                if (range.CausalWindow.BarCount < 1 || range.CausalWindow.BarCount > ChartSpecLimits.MaxBarCount)
                {
                    errors.Add(new ChartSpecUnsupportedItem(
                        nameof(CausalWindowSpec.BarCount),
                        "Range",
                        InvalidRangeCode,
                        $"BarCount {range.CausalWindow.BarCount} must be in [1, {ChartSpecLimits.MaxBarCount}]."));
                }
                break;

            case ChartRangeKind.VisibleViewport:
                if (range.VisibleViewport is null || range.CausalWindow is not null)
                {
                    errors.Add(new ChartSpecUnsupportedItem(
                        nameof(ChartSpecV1.Range),
                        "Range",
                        InvalidRangeCode,
                        "VisibleViewport range requires VisibleViewport payload and null CausalWindow."));
                    return;
                }

                if (range.VisibleViewport.StartUtc.Kind != DateTimeKind.Utc
                    || range.VisibleViewport.EndUtc.Kind != DateTimeKind.Utc)
                {
                    errors.Add(new ChartSpecUnsupportedItem(
                        nameof(VisibleViewportSpec),
                        "Range",
                        InvalidRangeCode,
                        "VisibleViewport timestamps must have DateTimeKind.Utc."));
                }

                if (range.VisibleViewport.StartUtc > range.VisibleViewport.EndUtc)
                {
                    errors.Add(new ChartSpecUnsupportedItem(
                        nameof(VisibleViewportSpec),
                        "Range",
                        InvalidRangeCode,
                        "VisibleViewport.StartUtc must be <= EndUtc."));
                }
                break;
        }
    }

    private static void ValidateAppearance(ChartAppearanceSpec? appearance, List<ChartSpecUnsupportedItem> errors)
    {
        if (appearance is null)
        {
            errors.Add(new ChartSpecUnsupportedItem(nameof(ChartSpecV1.Appearance), "Appearance", InvalidAppearanceCode, "Appearance must not be null."));
            return;
        }

        if (!Enum.IsDefined(appearance.ThemeMode))
        {
            errors.Add(new ChartSpecUnsupportedItem(nameof(appearance.ThemeMode), "Appearance", InvalidAppearanceCode, "Invalid ThemeMode."));
        }

        if (!Enum.IsDefined(appearance.SeriesType))
        {
            errors.Add(new ChartSpecUnsupportedItem(nameof(appearance.SeriesType), "Appearance", InvalidAppearanceCode, "Invalid SeriesType."));
        }

        if (!Enum.IsDefined(appearance.Normalization))
        {
            errors.Add(new ChartSpecUnsupportedItem(nameof(appearance.Normalization), "Appearance", InvalidAppearanceCode, "Invalid Normalization."));
        }

        if (appearance.Background is not null && !ChartBackgroundSpec.TryParse(appearance.Background, out _))
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(appearance.Background),
                "Appearance",
                InvalidAppearanceCode,
                $"Invalid background specification '{appearance.Background}'."));
        }

        if (appearance.PreferredFontFamily is not null)
        {
            if (appearance.PreferredFontFamily.Length > ChartSpecLimits.MaxFontFamilyLength
                || ContainsUnsafeToken(appearance.PreferredFontFamily)
                || appearance.PreferredFontFamily.IndexOfAny(new[] { '/', '\\' }) >= 0)
            {
                errors.Add(new ChartSpecUnsupportedItem(
                    nameof(appearance.PreferredFontFamily),
                    "Appearance",
                    UnsafeInputCode,
                    "PreferredFontFamily must be a plain font family name without paths or unsafe characters."));
            }
        }

        if (appearance.WidthPx < ChartSpecLimits.MinWidthPx || appearance.WidthPx > ChartSpecLimits.MaxWidthPx)
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(appearance.WidthPx),
                "Appearance",
                InvalidAppearanceCode,
                $"WidthPx {appearance.WidthPx} must be in [{ChartSpecLimits.MinWidthPx}, {ChartSpecLimits.MaxWidthPx}]."));
        }

        if (appearance.HeightPx < ChartSpecLimits.MinHeightPx || appearance.HeightPx > ChartSpecLimits.MaxHeightPx)
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(appearance.HeightPx),
                "Appearance",
                InvalidAppearanceCode,
                $"HeightPx {appearance.HeightPx} must be in [{ChartSpecLimits.MinHeightPx}, {ChartSpecLimits.MaxHeightPx}]."));
        }

        if (appearance.MinBarsToRender is { } minBars && (minBars < 1 || minBars > ChartSpecLimits.MaxBarCount))
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(appearance.MinBarsToRender),
                "Appearance",
                InvalidAppearanceCode,
                $"MinBarsToRender {minBars} must be in [1, {ChartSpecLimits.MaxBarCount}]."));
        }
    }

    private static void ValidateIndicators(IReadOnlyList<ChartSpecIndicatorEntry>? indicators, List<ChartSpecUnsupportedItem> errors)
    {
        if (indicators is null)
        {
            errors.Add(new ChartSpecUnsupportedItem(nameof(ChartSpecV1.Indicators), "Indicators", InvalidIndicatorCode, "Indicators list must not be null."));
            return;
        }

        if (indicators.Count > ChartSpecLimits.MaxIndicators)
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(ChartSpecV1.Indicators),
                "Indicators",
                InvalidIndicatorCode,
                $"Indicator count {indicators.Count} exceeds limit {ChartSpecLimits.MaxIndicators}."));
            return;
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < indicators.Count; i++)
        {
            ChartSpecIndicatorEntry? entry = indicators[i];
            if (entry is null)
            {
                errors.Add(new ChartSpecUnsupportedItem($"indicators[{i}]", "Indicators", InvalidIndicatorCode, "Indicator entry must not be null."));
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.Id) || ContainsUnsafeToken(entry.Id))
            {
                errors.Add(new ChartSpecUnsupportedItem($"indicators[{i}].id", "Indicators", InvalidIndicatorCode, "Indicator Id must be non-empty and safe."));
            }
            else if (!seenIds.Add(entry.Id))
            {
                errors.Add(new ChartSpecUnsupportedItem(entry.Id, "Indicators", InvalidIndicatorCode, $"Duplicate indicator Id '{entry.Id}'."));
            }

            if (!Enum.IsDefined(entry.Type))
            {
                errors.Add(new ChartSpecUnsupportedItem(entry.Id, "Indicators", InvalidIndicatorCode, $"Unknown IndicatorType '{entry.Type}'."));
            }

            if (!Enum.IsDefined(entry.Timeframe))
            {
                errors.Add(new ChartSpecUnsupportedItem(entry.Id, "Indicators", InvalidIndicatorCode, $"Unknown IndicatorTimeframe '{entry.Timeframe}'."));
            }

            if (!Enum.IsDefined(entry.PriceSource))
            {
                errors.Add(new ChartSpecUnsupportedItem(entry.Id, "Indicators", InvalidIndicatorCode, $"Unknown PriceType '{entry.PriceSource}'."));
            }

            if (entry.Parameters is null)
            {
                errors.Add(new ChartSpecUnsupportedItem(entry.Id, "Indicators", InvalidIndicatorCode, "Indicator Parameters must not be null."));
                continue;
            }

            if (entry.Parameters.Count > ChartSpecLimits.MaxParametersPerIndicator)
            {
                errors.Add(new ChartSpecUnsupportedItem(entry.Id, "Indicators", InvalidIndicatorCode, $"Parameter count {entry.Parameters.Count} exceeds limit {ChartSpecLimits.MaxParametersPerIndicator}."));
            }

            foreach ((string key, string value) in entry.Parameters)
            {
                if (string.IsNullOrWhiteSpace(key) || key.Length > ChartSpecLimits.MaxParameterKeyLength || ContainsUnsafeToken(key))
                {
                    errors.Add(new ChartSpecUnsupportedItem(entry.Id, "Indicators", UnsafeInputCode, $"Invalid parameter key '{key}'."));
                }

                if (value is not null && (value.Length > ChartSpecLimits.MaxParameterValueLength || ContainsUnsafeToken(value)))
                {
                    errors.Add(new ChartSpecUnsupportedItem(entry.Id, "Indicators", UnsafeInputCode, $"Invalid or unsafe parameter value for '{key}'."));
                }
            }
        }
    }

    private static void ValidateDrawings(IReadOnlyList<ChartSpecDrawingRef>? drawings, List<ChartSpecUnsupportedItem> errors)
    {
        if (drawings is null)
        {
            errors.Add(new ChartSpecUnsupportedItem(nameof(ChartSpecV1.Drawings), "Drawings", InvalidDrawingCode, "Drawings list must not be null."));
            return;
        }

        if (drawings.Count > ChartSpecLimits.MaxDrawings)
        {
            errors.Add(new ChartSpecUnsupportedItem(
                nameof(ChartSpecV1.Drawings),
                "Drawings",
                InvalidDrawingCode,
                $"Drawing count {drawings.Count} exceeds limit {ChartSpecLimits.MaxDrawings}."));
            return;
        }

        int totalPoints = 0;
        var seenIds = new HashSet<Guid>();
        for (int i = 0; i < drawings.Count; i++)
        {
            ChartSpecDrawingRef? drawing = drawings[i];
            if (drawing is null)
            {
                errors.Add(new ChartSpecUnsupportedItem($"drawings[{i}]", "Drawings", InvalidDrawingCode, "Drawing entry must not be null."));
                continue;
            }

            if (drawing.ObjectId == Guid.Empty || !seenIds.Add(drawing.ObjectId))
            {
                errors.Add(new ChartSpecUnsupportedItem(drawing.ObjectId.ToString(), "Drawings", InvalidDrawingCode, "Drawing ObjectId must be non-empty and unique."));
            }

            if (string.IsNullOrWhiteSpace(drawing.TypeName) || ContainsUnsafeToken(drawing.TypeName))
            {
                errors.Add(new ChartSpecUnsupportedItem(drawing.ObjectId.ToString(), "Drawings", InvalidDrawingCode, "Drawing TypeName must be non-empty and safe."));
            }

            if (!Enum.IsDefined(drawing.Owner))
            {
                errors.Add(new ChartSpecUnsupportedItem(drawing.ObjectId.ToString(), "Drawings", InvalidDrawingCode, $"Invalid drawing owner '{drawing.Owner}'."));
            }

            if (drawing.Points is null)
            {
                errors.Add(new ChartSpecUnsupportedItem(drawing.ObjectId.ToString(), "Drawings", InvalidDrawingCode, "Drawing Points must not be null."));
                continue;
            }

            if (drawing.Declaration is { } declaration &&
                (drawing.Points.Count != 0 || drawing.CoordinateKind != declaration.CoordinateKind ||
                 drawing.TypeName != declaration.TypeName && drawing.TypeName != declaration.TypeName+"Object"))
                errors.Add(new ChartSpecUnsupportedItem(drawing.ObjectId.ToString(),"Drawings",InvalidDrawingCode,"Incompatible declaration, type or coordinates."));
            totalPoints += drawing.Declaration?.Controls.Count ?? drawing.Points.Count;
            if (totalPoints > ChartSpecLimits.MaxTotalDrawingPoints)
            {
                errors.Add(new ChartSpecUnsupportedItem(
                    drawing.ObjectId.ToString(),
                    "Drawings",
                    InvalidDrawingCode,
                    $"Total drawing points exceed limit {ChartSpecLimits.MaxTotalDrawingPoints}."));
                return;
            }
        }
    }
}
