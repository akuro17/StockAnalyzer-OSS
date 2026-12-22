using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Split and dividend adjustment state reported in chart rendering and manifest evidence.
/// When upstream market-data records do not attest adjustment state, both values stay <see cref="UnknownState"/>.
/// </summary>
public sealed record ChartPriceAdjustmentEvidence(
    string Split,
    string Dividend)
{
    public const string AdjustedState = "adjusted";
    public const string UnadjustedState = "unadjusted";
    public const string UnknownState = "unknown";

    /// <summary>Default un-inferred state when the underlying data store tracks neither split nor dividend adjustment.</summary>
    public static ChartPriceAdjustmentEvidence Unknown { get; } = new(UnknownState, UnknownState);
}

/// <summary>
/// Derivation provenance attached when a rendered or exported chart targets a binary synthetic expression.
/// Omitted (null) for physical literal tickers.
/// </summary>
public sealed record ChartDerivedFromEvidence(
    string Expression,
    string Operator,
    string LeftSymbol,
    string RightSymbol,
    string AlignmentMode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AdoptedTimelineSymbol = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LeftLatestDate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RightLatestDate = null)
{
    public const string StrictInnerJoinMode = "StrictInnerJoin";

    public static ChartDerivedFromEvidence Create(
        SyntheticSymbolExpression expression,
        SyntheticCandleComputationResult? diagnostics = null)
        => new(
            Expression: expression.CanonicalExpression,
            Operator: expression.OperatorChar.ToString(),
            LeftSymbol: expression.LeftSymbol,
            RightSymbol: expression.RightSymbol,
            AlignmentMode: StrictInnerJoinMode,
            AdoptedTimelineSymbol: diagnostics?.AdoptedTimelineSymbol,
            LeftLatestDate: diagnostics?.LeftLatestDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            RightLatestDate: diagnostics?.RightLatestDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
}

/// <summary>
/// Effective rendering conditions recorded exclusively when a PNG image was freshly rendered and emitted/written cleanly.
/// </summary>
public sealed record ChartRenderConditionsEvidence(
    string Background,
    string SeriesType,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Preset,
    string Normalize,
    string ThemeMode)
{
    public static string FormatBackgroundToken(ChartBackgroundSpec backgroundSpec, ChartRenderPalette palette)
    {
        if (backgroundSpec.IsCustomOpaqueHex && !string.IsNullOrEmpty(backgroundSpec.UppercaseHex))
        {
            return backgroundSpec.UppercaseHex!;
        }

        if (backgroundSpec.IsTransparent || palette.IsTransparentBackground)
        {
            return "Transparent";
        }

        return $"#{palette.Background.R:X2}{palette.Background.G:X2}{palette.Background.B:X2}";
    }
}

/// <summary>
/// Closed priority lattice of trustworthy data/render unavailability codes.
/// Never emitted for cancellations, filesystem I/O failures, path violations, or <c>INDICATOR_ALL_NULL</c>.
/// </summary>
public static class ChartMissingReasonCodes
{
    public const string ConstituentUnreadable = "constituent_unreadable";
    public const string ConstituentMissing = "constituent_missing";
    public const string QualityThresholdRejected = "quality_threshold_rejected";
    public const string StrictAlignmentEmpty = "strict_alignment_empty";
    public const string AsOfNoBars = "as_of_no_bars";
    public const string InsufficientRequestedBars = "insufficient_requested_bars";

    public static int PriorityOf(string? code) => code switch
    {
        ConstituentUnreadable => 1,
        ConstituentMissing => 2,
        QualityThresholdRejected => 3,
        StrictAlignmentEmpty => 4,
        AsOfNoBars => 5,
        InsufficientRequestedBars => 6,
        _ => int.MaxValue,
    };

    /// <summary>Selects the highest-priority known missing-reason code, or null when no valid candidate is present.</summary>
    public static string? ResolveByPriority(params string?[] candidates)
        => ResolveByPriority((IEnumerable<string?>)candidates);

    /// <summary>Selects the highest-priority known missing-reason code, or null when no valid candidate is present.</summary>
    public static string? ResolveByPriority(IEnumerable<string?> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        string? best = null;
        int bestPriority = int.MaxValue;
        foreach (string? candidate in candidates)
        {
            int priority = PriorityOf(candidate);
            if (priority < bestPriority)
            {
                bestPriority = priority;
                best = candidate;
            }
        }

        return best;
    }
}
