using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Screener;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Screener;

/// <summary>
/// <see cref="ScreenerIndicatorEligibility"/> is the Screener's single entry point for "may this output be evaluated". Its rule differs from
/// <see cref="BacktestIndicatorEligibility"/> in exactly one way: an indicator that compares two symbols (<see cref="ICrossTickerIndicator"/>) is NOT refused for being
/// "synchronously unsupported" (that refusal only existed because the L2 causality test could not evaluate it without a comparison symbol; the two-ticker L2 test now proves
/// it causal in both symbols). Everything else answers exactly what the Backtest rule answers, for every indicator type and every output name. The types and names come from the
/// registry, not from a list in this file.
/// </summary>
public sealed class ScreenerIndicatorEligibilityTests
{
    private static bool IsTwoTicker(IndicatorType type) => IndicatorFactory.CreateStatic(type) is ICrossTickerIndicator;
    private static bool IsUniverseBreadth(IndicatorType type) => IndicatorFactory.CreateStatic(type) is IUniverseBreadthIndicator;

    private static IEnumerable<(IndicatorType Type, string? Output)> Cases()
    {
        foreach (IndicatorType type in Enum.GetValues<IndicatorType>().Distinct())
        {
            yield return (type, null);
            yield return (type, IndicatorResult.MainSeriesName);
            yield return (type, "   ");
            foreach (string name in IndicatorOutputSeriesResolver.GetDisplayNames(type, IndicatorFactory.Default))
            {
                yield return (type, name);
            }
        }

        // The series-level rule: Ichimoku's ChikouSpan carries a future close.
        yield return (IndicatorType.Ichimoku, "ChikouSpan");
        yield return (IndicatorType.Ichimoku, "chikouspan");
    }

    /// <summary>The indicator types the Screener enables although the Backtest refuses them: two-ticker and universe-breadth types in the Backtest's unsupported lists.</summary>
    private static IndicatorType[] EnabledByTheScreenerOnly()
        => BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes
            .Concat(BacktestIndicatorEligibility.CrossTickerUnsupportedTypes)
            .Where(t => IsTwoTicker(t) || IsUniverseBreadth(t))
            .Distinct()
            .OrderBy(type => type.ToString(), StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void EveryOtherTypeAndOutputGetsTheAnswerOfTheBacktestRule()
    {
        IndicatorType[] enabled = EnabledByTheScreenerOnly();
        int compared = 0;
        foreach ((IndicatorType type, string? output) in Cases())
        {
            if (enabled.Contains(type))
            {
                continue;
            }

            Assert.True(
                BacktestIndicatorEligibility.Check(type, output) == ScreenerIndicatorEligibility.Check(type, output),
                $"Check({type}, {output ?? "null"})");
            Assert.True(
                BacktestIndicatorEligibility.IsAllowed(type, output) == ScreenerIndicatorEligibility.IsAllowed(type, output),
                $"IsAllowed({type}, {output ?? "null"})");
            compared++;
        }

        Assert.True(compared > 100, $"only {compared} cases were compared");
    }

    [Fact]
    public void TheTwoTickerTypesTheBacktestRefusesAsSynchronouslyUnsupported_AreAllowedInTheScreener_EverySeries()
    {
        IndicatorType[] enabled = EnabledByTheScreenerOnly();

        // The twenty types (eighteen two-symbol types including DEF-02 Correlation/CrossCorrelation/RankCorrelation, plus MarketBreadth and McClellanOscillator; derived from the registry).
        // DSL expansion run I-2 added TreynorRatio, InformationRatio, TrackingError and RollingCovariance; DEF-02 unified Correlation, CrossCorrelation, and RankCorrelation into CrossTickerUnsupported.
        Assert.Equal(
            new[]
            {
                IndicatorType.CointegrationSpread, IndicatorType.Correlation, IndicatorType.CrossCorrelation, IndicatorType.CrossTickerDtw, IndicatorType.GrangerCausality, IndicatorType.JohansenCointegration,
                IndicatorType.MansfieldRS, IndicatorType.MarketBreadth, IndicatorType.McClellanOscillator,
                IndicatorType.PairRatio, IndicatorType.PairSpread, IndicatorType.RankCorrelation, IndicatorType.Ratiocator, IndicatorType.RollingAlpha, IndicatorType.RollingBeta, IndicatorType.RollingRSquared,
                IndicatorType.TreynorRatio, IndicatorType.InformationRatio, IndicatorType.TrackingError, IndicatorType.RollingCovariance,
            }.OrderBy(type => type.ToString(), StringComparer.Ordinal),
            enabled);

        foreach (IndicatorType type in enabled)
        {
            BacktestIndicatorViolationReason expectedBacktestReason = BacktestIndicatorEligibility.CrossTickerUnsupportedTypes.Contains(type)
                ? BacktestIndicatorViolationReason.CrossTickerUnsupported
                : BacktestIndicatorViolationReason.SynchronousCalculationUnsupported;
            Assert.Equal(expectedBacktestReason, BacktestIndicatorEligibility.Check(type, null));
            Assert.True(ScreenerIndicatorEligibility.IsAllowed(type), type.ToString());
            Assert.False(ScreenerIndicatorEligibility.IsTypeBlocked(type), type.ToString());
            Assert.Equal(IsUniverseBreadth(type), ScreenerIndicatorEligibility.IsUniverseBreadthType(type));
            foreach (string name in IndicatorOutputSeriesResolver.GetDisplayNames(type, IndicatorFactory.Default))
            {
                Assert.True(ScreenerIndicatorEligibility.IsAllowed(type, name), $"{type}.{name}");
            }

            // The Backtest, the training export and the prediction validation still refuse them.
            Assert.False(BacktestIndicatorEligibility.IsAllowed(type), type.ToString());
            Assert.True(BacktestIndicatorEligibility.IsTypeBlocked(type), type.ToString());
        }
    }

    [Fact]
    public void TheTwoTickerTypesTheScreenerAlreadyEvaluated_StayAllowedInScreener_AndAreCrossTickerUnsupportedInBacktest()
    {
        foreach (IndicatorType type in new[] { IndicatorType.Correlation, IndicatorType.CrossCorrelation, IndicatorType.RankCorrelation })
        {
            Assert.True(ScreenerIndicatorEligibility.IsAllowed(type), type.ToString());
            Assert.False(ScreenerIndicatorEligibility.IsTypeBlocked(type), type.ToString());
            Assert.False(BacktestIndicatorEligibility.IsAllowed(type), type.ToString());
            Assert.Equal(BacktestIndicatorViolationReason.CrossTickerUnsupported, BacktestIndicatorEligibility.Check(type, null));
        }
    }

    [Fact]
    public void AnyPythonOrPlaceholderTypeThatIsNotTwoTicker_StaysRefused_AndTheFormerPlaceholdersAreNowAllowed()
    {
        // Today every type of the unsupported list is either a two-symbol type or a universe-breadth type, so the loop below has nothing to check;
        // the expected set is stated explicitly so adding any other type to the list requires updating this array and enforces Screener refusal.
        IndicatorType[] expectedUnsupported = Array.Empty<IndicatorType>();
        IndicatorType[] remainingUnsupported = BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes
            .Where(type => !IsTwoTicker(type) && !IsUniverseBreadth(type))
            .ToArray();
        Assert.Equal(expectedUnsupported, remainingUnsupported);

        foreach (IndicatorType type in remainingUnsupported)
        {
            Assert.False(ScreenerIndicatorEligibility.IsAllowed(type), type.ToString());
            Assert.True(ScreenerIndicatorEligibility.IsTypeBlocked(type), type.ToString());
            Assert.Equal(BacktestIndicatorViolationReason.SynchronousCalculationUnsupported, ScreenerIndicatorEligibility.Check(type, null));
        }

        // The three former placeholders (implemented by WebAiExpansion plan 04) are not two-ticker and are no longer refused by anybody.
        foreach (IndicatorType type in new[] { IndicatorType.Entropy, IndicatorType.Garch11, IndicatorType.HurstExponent })
        {
            Assert.False(IsTwoTicker(type), type.ToString());
            Assert.True(ScreenerIndicatorEligibility.IsAllowed(type), type.ToString());
            Assert.True(BacktestIndicatorEligibility.IsAllowed(type), type.ToString());
        }
    }

    [Fact]
    public void ANonCausalTypeOrSeriesIsRefusedWhateverItsKind()
    {
        foreach (IndicatorType type in BacktestIndicatorEligibility.NonCausalIndicatorTypes)
        {
            Assert.Equal(BacktestIndicatorViolationReason.NonCausal, ScreenerIndicatorEligibility.Check(type, null));
            Assert.True(ScreenerIndicatorEligibility.IsTypeBlocked(type), type.ToString());
        }

        foreach ((IndicatorType type, string series) in BacktestIndicatorEligibility.NonCausalSeries)
        {
            Assert.Equal(BacktestIndicatorViolationReason.NonCausal, ScreenerIndicatorEligibility.Check(type, series));
        }
    }

    [Fact]
    public void TheTypeLevelBlockDiffersFromTheBacktestsOnlyForTheEnabledTwoTickerTypes()
    {
        IndicatorType[] enabled = EnabledByTheScreenerOnly();
        foreach (IndicatorType type in Enum.GetValues<IndicatorType>().Distinct())
        {
            bool expected = BacktestIndicatorEligibility.IsTypeBlocked(type) && !enabled.Contains(type);
            Assert.True(expected == ScreenerIndicatorEligibility.IsTypeBlocked(type), type.ToString());
        }
    }

    [Fact]
    public void TheComparisonIsNotVacuousAllowedAndRefusedAnswersBothOccur()
    {
        var answers = Cases().Select(item => ScreenerIndicatorEligibility.Check(item.Type, item.Output)).Distinct().ToArray();

        Assert.Contains(BacktestIndicatorViolationReason.None, answers);
        Assert.Contains(BacktestIndicatorViolationReason.NonCausal, answers);

        // The Screener evaluates the two-symbol types, and the three former placeholders (Entropy, Garch11, HurstExponent) are implemented, so no Screener answer is
        // "synchronous calculation unsupported" any more; that refusal still occurs for the same cases on the Backtest side, which keeps the comparison non-vacuous.
        var backtestAnswers = Cases().Select(item => BacktestIndicatorEligibility.Check(item.Type, item.Output)).Distinct().ToArray();
        Assert.Contains(BacktestIndicatorViolationReason.SynchronousCalculationUnsupported, backtestAnswers);
    }

    [Fact]
    public void TheOptionalOutputNameDefaultsToTheMainSeries()
    {
        Assert.True(ScreenerIndicatorEligibility.IsAllowed(IndicatorType.SMA));
        Assert.False(ScreenerIndicatorEligibility.IsAllowed(IndicatorType.ZigZag));
    }

    [Fact]
    public void TheAnswerIsTheSameOnEveryCall_TheTypeCheckIsCached()
    {
        // The scan asks per side per symbol; the cache of the two-ticker check must never change an answer.
        for (int round = 0; round < 3; round++)
        {
            foreach (IndicatorType type in EnabledByTheScreenerOnly())
            {
                Assert.True(ScreenerIndicatorEligibility.IsAllowed(type), type.ToString());
            }
        }
    }

    [Fact]
    public void ScreenerOnlyTypes_AreExactlyTheFifteenTwoSymbolAndTwoUniverseBreadthTypesTheBacktestRefuses()
    {
        IndicatorType[] expected =
        {
            IndicatorType.RollingBeta, IndicatorType.RollingAlpha, IndicatorType.RollingRSquared, IndicatorType.CointegrationSpread,
            IndicatorType.GrangerCausality, IndicatorType.JohansenCointegration,
            IndicatorType.PairRatio, IndicatorType.PairSpread, IndicatorType.Ratiocator, IndicatorType.CrossTickerDtw, IndicatorType.MansfieldRS,
            IndicatorType.McClellanOscillator, IndicatorType.MarketBreadth,
            // DSL expansion run I-2
            IndicatorType.TreynorRatio, IndicatorType.InformationRatio, IndicatorType.TrackingError, IndicatorType.RollingCovariance
        };

        IndicatorType[] actual = Enum.GetValues<IndicatorType>().Distinct().Where(IndicatorFactory.Default.IsRegistered).Where(OfferedByTheScreenerOnly).ToArray();

        Assert.Equal(expected.OrderBy(t => t.ToString(), StringComparer.Ordinal), actual.OrderBy(t => t.ToString(), StringComparer.Ordinal));
        // Correlation (refused by the Backtest, offered to Scatter and ticker notes) and Entropy are not Screener-only.
        Assert.False(OfferedByTheScreenerOnly(IndicatorType.Correlation));
        Assert.False(OfferedByTheScreenerOnly(IndicatorType.Entropy));
    }

    private static bool OfferedByTheScreenerOnly(IndicatorType type)
        => ScreenerIndicatorEligibility.IsTypeBlockedForScatter(type) && !ScreenerIndicatorEligibility.IsTypeBlocked(type);
}
