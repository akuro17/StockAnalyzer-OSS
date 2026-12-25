using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Watchlist;

namespace StockAnalyzer.Core.Services.Screener;

/// <summary>Why a condition cannot be evaluated at all. A condition with such a reason is never reported as "not met" without saying so.</summary>
public enum ScreenerUnavailableReason
{
    /// <summary>The symbol has no stored daily bar.</summary>
    NoDailyBars,

    /// <summary>The condition exceeds the configured Offset, depth or node limits.</summary>
    ConditionLimit,

    /// <summary>A side that compares two symbols reads a time frame other than D1.</summary>
    TwoTickerOffDaily,

    /// <summary>A side whose indicator needs a comparison symbol names none.</summary>
    ComparisonSymbolRequired,

    /// <summary>A comparison symbol is named while another side reads weekly or monthly bars.</summary>
    ComparisonWithOtherFrames,

    /// <summary>More different comparison symbols than one view can align.</summary>
    TooManyComparisonSymbols,

    /// <summary>A named comparison symbol has no stored daily bar.</summary>
    ComparisonSymbolMissing,

    /// <summary>The symbols a ranked value (RS Rating, relative column) needs could not be read or scored.</summary>
    UniverseUnavailable,

    /// <summary>The evaluation failed with an unexpected error (logged).</summary>
    EvaluationFailed
}

/// <summary>A refusal found before anything is read; <paramref name="Argument"/> fills the placeholder of its message (a side name or a limit), or is null.</summary>
public sealed record ScreenerScanViolation(ScreenerUnavailableReason Reason, string? Argument);

/// <summary>
/// The rules a condition with two-symbol sides must meet before it is evaluated. The one definition behind the Screener tab's scan and the Ticker Dashboard signals.
/// </summary>
public static class ScreenerScanRules
{
    /// <summary>Consumers that cannot supply comparison bars in side-frame mode must refuse the whole template.</summary>
    public static ScreenerScanViolation? SideFrameTemplateViolation(ScreenerIndicatorTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var leaves = template.Entries.Where(entry => entry.IsEnabled)
            .Select(entry => (IScreenerConditionNode)new ScreenerConditionLeaf(entry)).ToImmutableArray();
        var condition = new ScreenerConditionTreeCondition(new ScreenerConditionGroup(LogicalOperator.And, leaves));
        var requirement = ScreenerComparisonSymbols.Inspect(condition);
        // A sort side can force this mode even if the template itself is daily.
        return FirstViolation(condition, requirement) ?? (requirement.Symbols.Count > 0
            ? new ScreenerScanViolation(ScreenerUnavailableReason.ComparisonWithOtherFrames, null)
            : null);
    }

    /// <summary>The GUI comparison scan supplies all requested frames.</summary>
    public static ScreenerScanViolation? GuiComparisonViolation(ScreenerComparisonRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(requirement);
        if (requirement.SymbolRequiredSide is { } missing)
            return new ScreenerScanViolation(ScreenerUnavailableReason.ComparisonSymbolRequired, missing.DisplayName);

        return SymbolLimitViolation(requirement);
    }

    /// <summary>
    /// The first rule <paramref name="condition"/> breaks, or null. <paramref name="requirement"/> is <see cref="ScreenerComparisonSymbols.Inspect(IScreeningCondition?)"/> of the
    /// same condition. Order: a two-symbol side off D1, a required symbol that is blank, a named symbol next to weekly or monthly sides, too many symbols.
    /// </summary>
    public static ScreenerScanViolation? FirstViolation(IScreeningCondition condition, ScreenerComparisonRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(requirement);

        if (requirement.OffDailySide is { } offDaily)
        {
            // The comparison symbol's bars are daily: a two-symbol side on weekly or monthly bars has no value.
            return new ScreenerScanViolation(ScreenerUnavailableReason.TwoTickerOffDaily, offDaily.DisplayName);
        }

        if (requirement.SymbolRequiredSide is { } symbolRequired)
        {
            // A type that cannot give a value without a comparison symbol (every two-symbol type but Correlation and CrossCorrelation) would match nothing, silently.
            return new ScreenerScanViolation(ScreenerUnavailableReason.ComparisonSymbolRequired, symbolRequired.DisplayName);
        }

        if (requirement.Symbols.Count > 0 && ScreenerSideFrames.UsesNonDailyBars(condition))
        {
            // A scan in which a side reads weekly or monthly bars is given no comparison bars.
            return new ScreenerScanViolation(ScreenerUnavailableReason.ComparisonWithOtherFrames, null);
        }

        return SymbolLimitViolation(requirement);
    }

    private static ScreenerScanViolation? SymbolLimitViolation(ScreenerComparisonRequirement requirement)
    {
        if (requirement.Symbols.Count > WatchlistConstants.MaxRelativePerformanceTargets)
        {
            // The same most the chart aligns for the two-symbol indicators of one view.
            return new ScreenerScanViolation(
                ScreenerUnavailableReason.TooManyComparisonSymbols,
                WatchlistConstants.MaxRelativePerformanceTargets.ToString(CultureInfo.CurrentCulture));
        }

        return null;
    }
}
