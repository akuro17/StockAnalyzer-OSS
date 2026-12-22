using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators.Chart;

namespace StockAnalyzer.Core.Rendering;

public enum ChartRenderAxisKind { Time, Index, XY }

public sealed record ChartTypeParameterOverrides(
    ChartSizingMode? SizingMode = null,
    decimal? Size = null,
    decimal? Percentage = null,
    int? AtrPeriod = null,
    decimal? AtrMultiplier = null,
    ChartRoundingMode? RoundingMode = null,
    AutoFallbackMode? FallbackMode = null,
    int? Reversal = null,
    int? InitialColumn = null,
    int? LineCount = null,
    decimal? MinimumMove = null,
    decimal? Tolerance = null);

public sealed record ResolvedChartRenderSpec(
    ChartType ChartType,
    ChartRenderAxisKind AxisKind,
    BlockChartSizingSpec? Sizing = null,
    int? Reversal = null,
    int? InitialColumn = null,
    int? LineCount = null,
    decimal? MinimumMove = null,
    decimal? Tolerance = null,
    string? ParameterOrigin = null,
    ReverseWatchRenderSettings? ReverseWatch = null,
    ComparisonMode? ComparisonMode = null,
    int? ComparisonZScorePeriod = null,
    KagiPrimaryAppearance? KagiAppearance = null,
    PointAndFigurePrimaryAppearance? PnfAppearance = null)
{
    internal DotPrimaryAppearance? DotAppearance { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string StyleKey => FormattableString.Invariant(
        $"{ChartType}|{AxisKind}|{Sizing?.Mode}|{Sizing?.ManualSize:G29}|{Sizing?.Percentage:G29}|{Sizing?.AtrPeriod}|{Sizing?.AtrMultiplier:G29}|{Sizing?.Rounding}|{Sizing?.Fallback}|{Reversal}|{InitialColumn}|{LineCount}|{MinimumMove:G29}|{Tolerance:G29}|{ReverseWatch?.Period}|{ReverseWatch?.IsMaBased}|{ReverseWatch?.IsLogScaleVolume}|{ReverseWatch?.DataCount}|{ComparisonMode}|{ComparisonZScorePeriod}")
        + (KagiAppearance is { } style ? "|" + style.StyleKey : string.Empty)
        + (PnfAppearance is { } pnf ? "|Pnf|" + pnf.StyleKey : string.Empty)
        + (DotAppearance is { } dot ? "|Dot|" + dot.StyleKey : string.Empty);
}

/// <summary>Effective stroke settings for the typed Kagi renderer (one output pixel per logical unit).</summary>
public sealed record KagiPrimaryAppearance(IndicatorColor BullishColor, IndicatorColor BearishColor, float LineThickness)
{
    private const float YangAdditionalThickness = 1f;

    public float Width(bool yang) => LineThickness + (yang ? YangAdditionalThickness : 0f);

    [System.Text.Json.Serialization.JsonIgnore]
    public string StyleKey => FormattableString.Invariant(
        $"{BullishColor.A:X2}{BullishColor.R:X2}{BullishColor.G:X2}{BullishColor.B:X2}|{BearishColor.A:X2}{BearishColor.R:X2}{BearishColor.G:X2}{BearishColor.B:X2}|{LineThickness:R}");
}
public sealed record ReverseWatchRenderSettings(int Period, bool IsMaBased, bool IsLogScaleVolume, int DataCount);
public sealed record ChartImageElementSource(int SourceIndex, DateTime SourceDate,
    int? OriginalRangeStart = null, int? OriginalRangeLength = null,
    int? ColumnIndex = null, decimal? XValue = null, decimal? YValue = null,
    double? XPx = null, double? YPx = null);
public sealed record ChartImageSeriesMetadata(
    ChartRenderAxisKind AxisKind,
    int SourceBarCount,
    int ElementCount,
    int VisibleStart,
    int VisibleCount,
    IReadOnlyList<ChartImageElementSource> Sources,
    ResolvedChartRenderSpec EffectiveParameters,
    decimal? EffectiveSize = null,
    int SourceWindowCount = 0,
    decimal? XMin = null,
    decimal? XMax = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasUniformX => AxisKind != ChartRenderAxisKind.XY && EffectiveParameters.ChartType != ChartType.Kagi;
}

/// <summary>Immutable dedicated P&F colors, captured with the typed rendering snapshot.</summary>
public sealed record PointAndFigurePrimaryAppearance(IndicatorColor BullishColor, IndicatorColor BearishColor)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string StyleKey => FormattableString.Invariant(
        $"{BullishColor.A:X2}{BullishColor.R:X2}{BullishColor.G:X2}{BullishColor.B:X2}|{BearishColor.A:X2}{BearishColor.R:X2}{BearishColor.G:X2}{BearishColor.B:X2}");
}

/// <summary>The realized Dot paint and dimensions; only the typed Dot identity uses these settings.</summary>
internal sealed record DotPrimaryAppearance(IndicatorColor Up, IndicatorColor Down, IndicatorColor Neutral,
    float BaseRadius, DotShapeType Shape)
{
    private static string Key(IndicatorColor c) => FormattableString.Invariant($"{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}");

    public string StyleKey => FormattableString.Invariant($"{Key(Up)}|{Key(Down)}|{Key(Neutral)}|{BaseRadius:R}|{(int)Shape}");
}
