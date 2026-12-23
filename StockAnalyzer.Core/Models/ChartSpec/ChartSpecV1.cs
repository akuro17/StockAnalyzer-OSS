using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Core.Models.ChartSpec;

/// <summary>
/// Bounded declarative limits for <see cref="ChartSpecV1"/> validation and projection.
/// </summary>
public static class ChartSpecLimits
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxSymbolLength = 64;
    public const int MaxFontFamilyLength = 128;
    public const int MaxIndicators = 64;
    public const int MaxParametersPerIndicator = 64;
    public const int MaxParameterKeyLength = 64;
    public const int MaxParameterValueLength = 256;
    public const int MaxDrawings = 1_000;
    public const int MaxTotalDrawingPoints = 65_536;
    public const int MinWidthPx = 64;
    public const int MaxWidthPx = 8_192;
    public const int MinHeightPx = 20;
    public const int MaxHeightPx = 8_192;
    public const int MaxBarCount = 50_000;
    public const int DefaultWidthPx = 1_200;
    public const int DefaultHeightPx = 760;
    public const int DefaultBarCount = 200;
}

/// <summary>
/// Shared JSON serialization options for <see cref="ChartSpecV1"/> contracts.
/// </summary>
public static class ChartSpecJsonOptions
{
    public static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

/// <summary>
/// Discriminates whether a <see cref="ChartRangeSpec"/> specifies a causal bar-count window or an explicit UTC viewport.
/// </summary>
public enum ChartRangeKind
{
    CausalWindow = 0,
    VisibleViewport = 1,
}

/// <summary>
/// Causal input window specification: trailing <see cref="BarCount"/> bars ending on or before <see cref="EndDate"/>.
/// </summary>
public sealed record CausalWindowSpec(
    DateOnly? EndDate,
    int BarCount,
    bool CompleteBarsOnly = false);

/// <summary>
/// Explicit visible UTC viewport window specification [<see cref="StartUtc"/>, <see cref="EndUtc"/>].
/// </summary>
public sealed record VisibleViewportSpec(
    DateTime StartUtc,
    DateTime EndUtc);

/// <summary>
/// Discriminated union for chart time range semantics. Prevents conflating causal input bars with visual zoom viewports.
/// </summary>
public sealed record ChartRangeSpec(
    ChartRangeKind Kind,
    CausalWindowSpec? CausalWindow = null,
    VisibleViewportSpec? VisibleViewport = null)
{
    public static ChartRangeSpec Causal(int barCount, DateOnly? endDate = null, bool completeBarsOnly = false)
        => new(ChartRangeKind.CausalWindow, CausalWindow: new CausalWindowSpec(endDate, barCount, completeBarsOnly));

    public static ChartRangeSpec Viewport(DateTime startUtc, DateTime endUtc)
        => new(
            ChartRangeKind.VisibleViewport,
            VisibleViewport: new VisibleViewportSpec(
                startUtc.Kind == DateTimeKind.Utc ? startUtc : DateTime.SpecifyKind(startUtc, DateTimeKind.Utc),
                endUtc.Kind == DateTimeKind.Utc ? endUtc : DateTime.SpecifyKind(endUtc, DateTimeKind.Utc)));
}

/// <summary>
/// Declarative appearance intent for <see cref="ChartSpecV1"/>.
/// Keeps requested visual settings separated from data provenance and rendered pixel coordinates.
/// </summary>
public sealed record ChartAppearanceSpec(
    ChartAppearanceThemeRequest ThemeMode = ChartAppearanceThemeRequest.Current,
    string? Background = null,
    string? PreferredFontFamily = null,
    int WidthPx = ChartSpecLimits.DefaultWidthPx,
    int HeightPx = ChartSpecLimits.DefaultHeightPx,
    bool IncludeHeader = true,
    bool IncludeVolume = true,
    bool IncludeHistogram = false,
    bool IncludeSavedDrawings = false,
    AiChartPreset? Preset = null,
    AiChartPrimarySeriesType SeriesType = AiChartPrimarySeriesType.Candlestick,
    ChartNormalizationMode Normalization = ChartNormalizationMode.None,
    AiChartYAxisScaleMode? YAxisScaleMode = null,
    int? MinBarsToRender = null,
    AiChartBaselineOptions? Baseline = null,
    AiChartMinimalOptions? Minimal = null,
    decimal? CompactVerticalPaddingPercent = null);

/// <summary>
/// Declarative indicator configuration entry inside <see cref="ChartSpecV1"/>.
/// </summary>
public sealed record ChartSpecIndicatorEntry(
    string Id,
    IndicatorType Type,
    IndicatorTimeframe Timeframe,
    PriceType PriceSource,
    bool IsEnabled,
    string? SourceIndicatorId,
    string? SourceOutputSeriesName,
    string? DynamicPeriodIndicatorId,
    string? DynamicPeriodOutputSeriesName,
    string OutputSeriesName,
    IReadOnlyDictionary<string, string> Parameters,
    IReadOnlyList<uint> ColorsArgb,
    bool IsOverlay = true,
    decimal? MinValue = null,
    decimal? MaxValue = null,
    string? OverlayPanelId = null,
    bool IncludeZeroBaseline = false);

/// <summary>
/// Read-only ownership marker for a projected drawing object inside <see cref="ChartSpecV1"/>.
/// </summary>
public enum ChartSpecDrawingOwner
{
    User = 0,
    Ai = 1,
}

/// <summary>
/// Read-only declarative projection of a drawing object inside <see cref="ChartSpecV1"/>.
/// </summary>
public sealed record ChartSpecDrawingRef(
    Guid ObjectId,
    string TypeName,
    PanelKey Panel,
    DrawingCoordinateKind CoordinateKind,
    IReadOnlyList<DrawingStoredPoint> Points,
    ChartSpecDrawingOwner Owner = ChartSpecDrawingOwner.User,
    bool IsVisible = true,
    LineExtendMode Extend = LineExtendMode.None,
    ChannelMode ChannelMode = ChannelMode.Parallel,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DrawingDeclaration? Declaration = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DrawingDeclarationPaint? UserPaint = null);

/// <summary>
/// Read-only provenance metadata separated from requested <see cref="ChartSpecV1"/> inputs.
/// </summary>
public sealed record ChartSpecProvenance(
    DateTime? DataAsOfUtc = null,
    string? StyleHash = null,
    int? ResolvedBarCount = null,
    string? WorkspaceName = null,
    DateTime? WorkspaceSavedAtUtc = null);

/// <summary>
/// Versioned declarative chart specification (v1) enabling deterministic GUI-workspace-image roundtrip.
/// Purely declarative and read-only; contains no executable expressions, URLs, or arbitrary filesystem paths.
/// </summary>
public sealed record ChartSpecV1(
    int SchemaVersion,
    string Symbol,
    TimeFrame TimeFrame,
    ChartType ChartType,
    PriceScaleType PriceScale,
    ChartRangeSpec Range,
    ChartAppearanceSpec Appearance,
    IReadOnlyList<ChartSpecIndicatorEntry> Indicators,
    IReadOnlyList<ChartSpecDrawingRef> Drawings,
    ChartSpecProvenance? Provenance = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<TransformedGroupRecord>? TransformedGroups=null);

/// <summary>
/// Controls behavior when an element in <see cref="ChartSpecV1"/> cannot be represented in a target projection.
/// </summary>
public enum ChartSpecProjectionMode
{
    /// <summary>Fail closed when any element cannot be represented without semantic loss.</summary>
    Strict = 0,

    /// <summary>Omit unrepresentable elements cleanly and emit a complete structured omission report.</summary>
    PreviewOmit = 1,
}

/// <summary>
/// Structured diagnostic describing an omitted, unsupported, or lossy element during projection or validation.
/// </summary>
public sealed record ChartSpecUnsupportedItem(
    string Id,
    string Category,
    string ReasonCode,
    string Message);

/// <summary>
/// Result wrapper for <see cref="ChartSpecV1"/> validation and projection operations.
/// </summary>
public sealed record ChartSpecProjectionResult<T>(
    bool IsSuccess,
    T? Value,
    bool IsLossy,
    IReadOnlyList<ChartSpecUnsupportedItem> OmittedItems)
{
    public static ChartSpecProjectionResult<T> Success(T value, IReadOnlyList<ChartSpecUnsupportedItem>? omittedItems = null)
    {
        IReadOnlyList<ChartSpecUnsupportedItem> items = omittedItems ?? Array.Empty<ChartSpecUnsupportedItem>();
        return new ChartSpecProjectionResult<T>(true, value, items.Count > 0, items);
    }

    public static ChartSpecProjectionResult<T> Failure(IReadOnlyList<ChartSpecUnsupportedItem> items)
        => new(false, default, items.Count > 0, items);
}
