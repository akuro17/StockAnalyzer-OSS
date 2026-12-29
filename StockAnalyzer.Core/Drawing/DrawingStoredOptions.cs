using System.Text.Json;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Drawing;

/// <summary>
/// Boundary selection for frame-based tools when <c>TrackMainVisibleStart</c> is enabled:
/// <see cref="StartBoundary"/> (<c>1-B</c>, default) ends calculation at the frame's left/start time;
/// <see cref="EndBoundary"/> (<c>1-A</c>) ends calculation at the frame's right/end time.
/// </summary>
public enum MainVisibleStartEndTarget
{
    StartBoundary = 0,
    EndBoundary = 1
}

/// <summary>
/// Reads the options a saved chart object kept, from the <c>StyleAndParameters</c> of its record. The names are the camel-cased property names of the chart objects
/// (the codec of StockAnalyzer.Avalonia writes every public settable property that way); a test in StockAnalyzer.Avalonia.Tests saves real objects and reads them back
/// through this class, so a renamed property cannot go unnoticed. An option that is missing or of another kind keeps the default a new chart object starts with.
/// </summary>
public static class DrawingStoredOptions
{
    /// <summary>Saved by <c>LongShortPositionObject</c> only (the property with a private setter): the tool the object is, LongPosition or ShortPosition.</summary>
    public const string ToolKey = "type";

    public const string ShowExtensionsKey = "showExtensions";
    public const string PitchforkKindKey = "pitchforkType";
    public const string StdDevMultiplierKey = "stdDevMultiplier";
    public const string ExtendRightKey = "extendRight";
    public const string PriceSourceKey = "priceSource";
    public const string ShowBand1Key = "showBand1";
    public const string Band1MultiplierKey = "band1Multiplier";
    public const string ShowBand2Key = "showBand2";
    public const string Band2MultiplierKey = "band2Multiplier";
    public const string PivotPeriodKey = "period";
    /// <summary>The property <c>ExtendMode</c> of two kinds of object: the pivot lines (<see cref="PivotLineExtendMode"/>) and the trend line (<see cref="LineExtendMode"/>).</summary>
    public const string ExtendModeKey = "extendMode";

    public const string PivotExtendModeKey = ExtendModeKey;
    public const string ChannelModeKey = "channelMode";
    public const string IsVisibleKey = "isVisible";
    public const string IsPinnedToChartKey = "isPinnedToChart";
    public const string TrackMainVisibleStartKey = "trackMainVisibleStart";
    public const string LegacyMainVisibleStartBarSpanKey = "mainVisibleStartBarSpan";
    public const string MainVisibleStartEndTargetKey = "mainVisibleStartEndTarget";
    public const string MainVisibleStartBarOffsetKey = "mainVisibleStartBarOffset";
    public const int MinMainVisibleStartBarOffset = -10000;
    public const int MaxMainVisibleStartBarOffset = 10000;
    public const string IndicatorValueAtEntryKey = "indicatorValueAtEntry";
    public const string ShowEqualDistanceKey = "showEqualDistance";
    public const string ShowEqualPercentageKey = "showEqualPercentage";
    public const string ShowDoubleReturnKey = "showDoubleReturn";
    public const string ShowEProjectionKey = "showEProjection";
    public const string ShowNTProjectionKey = "showNTProjection";

    // DistributionRange keys
    public const string OverlayFlagsKey = "overlayFlags";
    public const string ShowExtendedStatisticsKey = "showExtendedStatistics";
    public const string TrimFractionKey = "trimFraction";
    public const string TailConfidenceKey = "tailConfidence";
    public const string DataModeKey = "dataMode";
    public const string BinningRuleKey = "binningRule";
    public const string FixedBinCountKey = "fixedBinCount";
    public const string ReferenceDistributionKey = "referenceDistribution";
    public const string OverrideStudentTDegreesOfFreedomKey = "overrideStudentTDegreesOfFreedom";
    public const string StudentTDegreesOfFreedomKey = "studentTDegreesOfFreedom";
    public const string GevShapeParameterKey = "gevShapeParameter";
    public const string BandwidthMultiplierKey = "bandwidthMultiplier";
    public const string ReferenceLineModeKey = "referenceLineMode";

    // GarchVolatilityCone and RangeRegimeDiagnosticCard keys
    public const string ForecastBarsKey = "forecastBars";
    public const string PeriodsPerYearKey = "periodsPerYear";

    /// <summary>The tool name a saved object gives itself (<see cref="ToolKey"/>), or null.</summary>
    public static string? ReadTool(IReadOnlyDictionary<string, object?> parameters) => Text(parameters, ToolKey);

    /// <summary>False only when the object was saved hidden (<c>IsVisible</c> false); a missing or other value is visible.</summary>
    public static bool IsVisible(IReadOnlyDictionary<string, object?> parameters) => Bool(parameters, IsVisibleKey) ?? true;

    /// <summary>True only when the object was saved pinned to chart viewport (<c>IsPinnedToChart</c> true); missing defaults to false.</summary>
    public static bool IsPinnedToChart(IReadOnlyDictionary<string, object?> parameters) => Bool(parameters, IsPinnedToChartKey) ?? false;

    /// <summary>True only when the object opted into main-chart visible-start tracking (<c>TrackMainVisibleStart</c> true); missing defaults to false.</summary>
    public static bool IsMainVisibleStartTracked(IReadOnlyDictionary<string, object?> parameters) => Bool(parameters, TrackMainVisibleStartKey) ?? false;

    /// <summary>Clamps a user-configured <c>MainVisibleStartBarOffset</c> to the SSoT range [-10000, +10000].</summary>
    public static int ClampMainVisibleStartBarOffset(int offset) => Math.Clamp(offset, MinMainVisibleStartBarOffset, MaxMainVisibleStartBarOffset);

    /// <summary>Reads the frame calculation end boundary target (<c>StartBoundary</c> when missing).</summary>
    public static MainVisibleStartEndTarget ReadMainVisibleStartEndTarget(IReadOnlyDictionary<string, object?> parameters) =>
        Enumeration<MainVisibleStartEndTarget>(parameters, MainVisibleStartEndTargetKey) ?? MainVisibleStartEndTarget.StartBoundary;

    /// <summary>Reads and clamps the signed bar offset from main visible start (<c>0</c> when missing).</summary>
    public static int ReadMainVisibleStartBarOffset(IReadOnlyDictionary<string, object?> parameters) =>
        parameters.TryGetValue(MainVisibleStartBarOffsetKey, out object? value)
        && value is JsonElement { ValueKind: JsonValueKind.Number } element
        && element.TryGetInt32(out int offset)
            ? ClampMainVisibleStartBarOffset(offset)
            : 0;

    /// <summary>The extend mode of a saved trend line; <see cref="LineExtendMode.None"/> when missing.</summary>
    public static LineExtendMode ReadLineExtendMode(IReadOnlyDictionary<string, object?> parameters) => Enumeration<LineExtendMode>(parameters, ExtendModeKey) ?? LineExtendMode.None;

    /// <summary>The channel mode of a saved parallel channel; <see cref="ChannelMode.Parallel"/> when missing.</summary>
    public static ChannelMode ReadChannelMode(IReadOnlyDictionary<string, object?> parameters) => Enumeration<ChannelMode>(parameters, ChannelModeKey) ?? ChannelMode.Parallel;

    /// <summary>The statistical reference line mode of a saved <c>DistributionRange</c>; <see cref="DistributionReferenceLineMode.Zero"/> when missing.</summary>
    public static DistributionReferenceLineMode ReadReferenceLineMode(IReadOnlyDictionary<string, object?> parameters)
    {
        if (!parameters.TryGetValue(ReferenceLineModeKey, out object? raw) || raw is null)
        {
            return DistributionReferenceLineMode.Zero;
        }

        if (raw is JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int num) && Enum.IsDefined(typeof(DistributionReferenceLineMode), num))
            {
                return (DistributionReferenceLineMode)num;
            }
            if (el.ValueKind == JsonValueKind.String && Enum.TryParse(el.GetString(), ignoreCase: false, out DistributionReferenceLineMode parsed))
            {
                return parsed;
            }
            return DistributionReferenceLineMode.Zero;
        }

        if (raw is DistributionReferenceLineMode mode && Enum.IsDefined(mode)) return mode;
        if (raw is int i && Enum.IsDefined(typeof(DistributionReferenceLineMode), i)) return (DistributionReferenceLineMode)i;
        if (raw is long l && l is >= 0 and <= 2) return (DistributionReferenceLineMode)(int)l;
        if (raw is string s && Enum.TryParse(s, ignoreCase: false, out DistributionReferenceLineMode strMode)) return strMode;
        return DistributionReferenceLineMode.Zero;
    }

    /// <summary>The options of a saved object.</summary>
    public static DrawingValueOptions Read(IReadOnlyDictionary<string, object?> parameters) => Read(parameters, includeExtendedDistribution: false);

    public static DrawingValueOptions ReadDistribution(IReadOnlyDictionary<string, object?> parameters) => Read(parameters, includeExtendedDistribution: true);

    private static DrawingValueOptions Read(IReadOnlyDictionary<string, object?> parameters, bool includeExtendedDistribution)
    {
        return new DrawingValueOptions
        {
            ShowExtensions = Bool(parameters, ShowExtensionsKey) ?? false,
            PitchforkKind = Enumeration<PitchforkKind>(parameters, PitchforkKindKey) ?? PitchforkKind.Andrews,
            StdDevMultiplier = Decimal(parameters, StdDevMultiplierKey) ?? RegressionTrendValues.DefaultStdDevMultiplier,
            ExtendRight = Bool(parameters, ExtendRightKey) ?? false,
            PriceSource = Enumeration<PriceType>(parameters, PriceSourceKey) ?? PriceType.Typical,
            ShowBand1 = Bool(parameters, ShowBand1Key) ?? false,
            Band1Multiplier = Decimal(parameters, Band1MultiplierKey) ?? AnchoredVwapValues.DefaultBand1Multiplier,
            ShowBand2 = Bool(parameters, ShowBand2Key) ?? false,
            Band2Multiplier = Decimal(parameters, Band2MultiplierKey) ?? AnchoredVwapValues.DefaultBand2Multiplier,
            PivotPeriod = Enumeration<PivotPeriod>(parameters, PivotPeriodKey) ?? PivotPeriod.Day,
            PivotExtendMode = Enumeration<PivotLineExtendMode>(parameters, PivotExtendModeKey) ?? PivotLineExtendMode.None,
            IndicatorValueAtEntry = Decimal(parameters, IndicatorValueAtEntryKey),
            ProjectionTargets = new ProjectionTargetSelection(
                Bool(parameters, ShowEqualDistanceKey) ?? true,
                Bool(parameters, ShowEqualPercentageKey) ?? true,
                Bool(parameters, ShowDoubleReturnKey) ?? true,
                Bool(parameters, ShowEProjectionKey) ?? true,
                Bool(parameters, ShowNTProjectionKey) ?? true),
            DistributionOverlayFlags = includeExtendedDistribution && parameters.TryGetValue(OverlayFlagsKey, out var flags) ? ReadDistributionFlags(flags) : default,
            ShowExtendedStatistics = includeExtendedDistribution && (Bool(parameters, ShowExtendedStatisticsKey) ?? false),
            TrimFraction = includeExtendedDistribution ? Decimal(parameters, TrimFractionKey) : null,
            TailConfidence = includeExtendedDistribution ? Decimal(parameters, TailConfidenceKey) : null,
            DistributionDataMode = Enumeration<DistributionDataMode>(parameters, DataModeKey) ?? DistributionDataMode.LogReturn,
            DistributionPriceSource = Enumeration<PriceType>(parameters, PriceSourceKey) ?? PriceType.Close,
            DistributionBinningRule = Enumeration<DistributionBinningRule>(parameters, BinningRuleKey) ?? DistributionBinningRule.FreedmanDiaconis,
            DistributionFixedBinCount = Int(parameters, FixedBinCountKey) ?? DistributionRangeParameters.DefaultFixedBinCount,
            DistributionReferenceDistribution = Enumeration<ReferenceDistributionType>(parameters, ReferenceDistributionKey) ?? ReferenceDistributionType.Normal,
            DistributionOverrideStudentTDegreesOfFreedom = Bool(parameters, OverrideStudentTDegreesOfFreedomKey) ?? false,
            DistributionStudentTDegreesOfFreedom = Decimal(parameters, StudentTDegreesOfFreedomKey) ?? DistributionRangeParameters.DefaultStudentTDegreesOfFreedom,
            DistributionGevShapeParameter = Decimal(parameters, GevShapeParameterKey) ?? DistributionRangeParameters.DefaultGevShapeParameter,
            DistributionBandwidthMultiplier = Double(parameters, BandwidthMultiplierKey) ?? DistributionRangeParameters.DefaultBandwidthMultiplier,
            GarchForecastBars = Int(parameters, ForecastBarsKey) ?? GarchVolatilityConeValues.DefaultHorizon,
            RegimeCardPeriodsPerYear = Int(parameters, PeriodsPerYearKey) ?? RangeRegimeDiagnosticCardValues.DefaultPeriodsPerYear,
            GarchPriceSource = Enumeration<PriceType>(parameters, PriceSourceKey) ?? PriceType.Close,
        };
    }

    public static DrawingValueOptions ReadRegime(IReadOnlyDictionary<string, object?> parameters) => Read(parameters) with
    {
        VisibleSections = parameters.TryGetValue("visibleSections", out var sections) ? ReadRegimeSections(sections) : default,
        PAdjustMethod = parameters.TryGetValue("pAdjustMethod", out var method) ? ReadRegimeMethod(method) : null
    };

    public static RegimeCardSection ReadRegimeSections(object? raw)
    {
        if (raw is JsonElement e) raw = e.ValueKind == JsonValueKind.String ? e.GetString() : e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out long num) ? num : null;
        if (raw is RegimeCardSection f) return f & RangeRegimeDiagnosticCardValues.SectionMask;
        if (raw is int i) return (RegimeCardSection)i & RangeRegimeDiagnosticCardValues.SectionMask;
        if (raw is long l) return (RegimeCardSection)(int)l & RangeRegimeDiagnosticCardValues.SectionMask;
        if (raw is not string text) throw new FormatException("Expected card section flags.");
        RegimeCardSection result = default;
        foreach (string part in text.Split(','))
        {
            string name = part.Trim();
            if (!Enum.GetNames<RegimeCardSection>().Contains(name, StringComparer.Ordinal)) throw new FormatException($"Unknown card section: {name}.");
            result |= Enum.Parse<RegimeCardSection>(name);
        }
        return result;
    }

    public static MultipleTestingMethod ReadRegimeMethod(object? raw)
    {
        if (raw is JsonElement e) raw = e.ValueKind switch { JsonValueKind.String => e.GetString(),
            JsonValueKind.Number when e.TryGetInt64(out long number) => number, JsonValueKind.Null => null, _ => throw new FormatException("Expected card correction method.") };
        return raw switch
        {
            MultipleTestingMethod m => RangeRegimeDiagnosticCardValues.NormalizeMethod(m),
            int i => i == (int)MultipleTestingMethod.BenjaminiYekutieli ? MultipleTestingMethod.BenjaminiYekutieli : MultipleTestingMethod.Holm,
            long l => l == (long)MultipleTestingMethod.BenjaminiYekutieli ? MultipleTestingMethod.BenjaminiYekutieli : MultipleTestingMethod.Holm,
            string name when Enum.GetNames<MultipleTestingMethod>().Contains(name, StringComparer.Ordinal) => RangeRegimeDiagnosticCardValues.NormalizeMethod(Enum.Parse<MultipleTestingMethod>(name)),
            null => MultipleTestingMethod.Holm,
            _ => throw new FormatException("Unknown card correction method.")
        };
    }

    public static DistributionOverlayFlags ReadDistributionFlags(object? raw)
    {
        if (raw is JsonElement el)
            raw = el.ValueKind == JsonValueKind.String ? el.GetString() : el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int i) ? i : null;
        if (raw is DistributionOverlayFlags saved) return saved & DistributionRangeParameters.OverlayMask;
        if (raw is int number) return (DistributionOverlayFlags)number & DistributionRangeParameters.OverlayMask;
        if (raw is long longValue) return (DistributionOverlayFlags)(int)longValue & DistributionRangeParameters.OverlayMask;
        if (raw is not string text) throw new FormatException("Expected distribution overlay flags.");
        var result = DistributionOverlayFlags.None;
        foreach (var part in text.Split(','))
        {
            var name = part.Trim();
            if (!Enum.GetNames<DistributionOverlayFlags>().Contains(name, StringComparer.Ordinal))
                throw new FormatException($"Unknown distribution overlay flag: {name}.");
            result |= Enum.Parse<DistributionOverlayFlags>(name);
        }
        return result;
    }

    private static int? Int(IReadOnlyDictionary<string, object?> parameters, string key)
        => parameters.TryGetValue(key, out object? value) && value is JsonElement { ValueKind: JsonValueKind.Number } element && element.TryGetInt32(out int number) ? number : null;

    private static double? Double(IReadOnlyDictionary<string, object?> parameters, string key)
        => parameters.TryGetValue(key, out object? value) && value is JsonElement { ValueKind: JsonValueKind.Number } element && element.TryGetDouble(out double number) ? number : null;

    private static bool? Bool(IReadOnlyDictionary<string, object?> parameters, string key)
        => parameters.TryGetValue(key, out object? value) && value is JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } element ? element.GetBoolean() : null;

    private static decimal? Decimal(IReadOnlyDictionary<string, object?> parameters, string key)
        => parameters.TryGetValue(key, out object? value) && value is JsonElement { ValueKind: JsonValueKind.Number } element && element.TryGetDecimal(out decimal number) ? number : null;

    private static string? Text(IReadOnlyDictionary<string, object?> parameters, string key)
        => parameters.TryGetValue(key, out object? value) && value is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() : null;

    private static T? Enumeration<T>(IReadOnlyDictionary<string, object?> parameters, string key) where T : struct, Enum
        => Enum.TryParse(Text(parameters, key), ignoreCase: false, out T parsed) ? parsed : null;
}
