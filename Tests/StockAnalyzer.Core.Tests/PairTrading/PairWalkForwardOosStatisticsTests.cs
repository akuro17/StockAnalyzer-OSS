#nullable enable

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairWalkForwardOosStatisticsTests
{
    private static readonly DateOnly TestDay = new(2025, 1, 2);
    private const decimal Capital = 20_000m;

    [Theory]
    [InlineData(29, false)]
    [InlineData(30, true)]
    [InlineData(31, true)]
    public void ThirtyIsThePsrFloorNotTheMeanOrSampleVarianceFloor(int sessions, bool showPsr)
    {
        var stats = PairWalkForwardOosStatistics.Calculate(Triad(sessions, 0.002));
        Assert.NotNull(stats.Mean);
        Assert.NotNull(stats.SampleStandardDeviation);
        Assert.Equal(showPsr, stats.ProbabilisticSharpeRatio.HasValue);
        Assert.Equal(showPsr ? null : "INSUFFICIENT_PSR_SESSIONS", stats.PsrUnavailableReason);
    }

    [Theory]
    [InlineData(-0.002, -0.12041594578792296, 0.2585132867684787)]
    [InlineData(0.0, 0.0, 0.5)]
    [InlineData(0.002, 0.12041594578792296, 0.7414867132315213)]
    public void SignedDailyPsrMatchesIndependentSymmetricTriadOracle(double mean, double expectedSharpe, double expectedPsr)
    {
        // 30 returns: 10 of each of mean-0.02, mean, mean+0.02.
        // Exact central M2 = 0.008; s = sqrt(0.008/29); raw population kurtosis = 1.5;
        // adjusted G2 = -29*40.5/(28*27). The CDF references are independent
        // integration of the standard-normal density via its convergent series about zero.
        var stats = PairWalkForwardOosStatistics.Calculate(Triad(30, mean));
        Assert.Equal(mean, stats.Mean!.Value, 13);
        Assert.Equal(0.016609095970747993, stats.SampleStandardDeviation!.Value, 13);
        Assert.Equal(expectedSharpe, stats.Sharpe!.Value, 12);
        Assert.Equal(0.0, stats.AdjustedSkewness!.Value, 12);
        Assert.Equal(-1.5535714285714284, stats.AdjustedExcessKurtosis!.Value, 12);
        Assert.Equal(expectedPsr, stats.ProbabilisticSharpeRatio!.Value, 10);
        Assert.Null(stats.PsrUnavailableReason);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonfiniteDoesNotDropAnObservationOrBecomeAnEndpoint(double nonfinite)
    {
        double[] values = Triad(30, 0.002);
        values[14] = nonfinite;
        var stats = PairWalkForwardOosStatistics.Calculate(values);
        Assert.Null(stats.Mean);
        Assert.Null(stats.ProbabilisticSharpeRatio);
        Assert.Equal("UNDEFINED_OOS_MOMENTS", stats.PsrUnavailableReason);
    }

    [Fact]
    public void FlatUnsupportedRadicandAndFiniteCdfEndpointsRemainDistinct()
    {
        var empty = PairWalkForwardOosStatistics.Calculate([]);
        Assert.Equal("UNDEFINED_OOS_MOMENTS", empty.PsrUnavailableReason);
        var flat = PairWalkForwardOosStatistics.Calculate(new double[30]);
        Assert.Equal(0.0, flat.Mean);
        Assert.Equal(0.0, flat.SampleStandardDeviation);
        Assert.Null(flat.Sharpe);
        Assert.Null(flat.ProbabilisticSharpeRatio);
        Assert.Equal("FLAT_OOS_RETURNS", flat.PsrUnavailableReason);

        // Balanced two-point returns: adjusted G2 + 2 = -4/27 at n=30, G1 = 0.
        // V=1-SR^2/27, so at and above the analytic SR root V is not admissible.
        double s = 0.001 * Math.Sqrt(30.0 / 29.0);
        double singularMean = s * Math.Sqrt(27.0);
        double[] nearRoot = Enumerable.Range(0, 30)
            .Select(i => singularMean + (i % 2 == 0 ? 0.001 : -0.001)).ToArray();
        var singular = PairWalkForwardOosStatistics.Calculate(nearRoot);
        Assert.NotNull(singular.Sharpe);
        Assert.Null(singular.ProbabilisticSharpeRatio);
        Assert.Equal("UNDEFINED_PSR", singular.PsrUnavailableReason);
        var negativeV = PairWalkForwardOosStatistics.Calculate(nearRoot.Select(v => v + 0.001).ToArray());
        Assert.Null(negativeV.ProbabilisticSharpeRatio);
        Assert.Equal("UNDEFINED_PSR", negativeV.PsrUnavailableReason);
        Assert.Equal(1.0, PairWalkForwardOosStatistics.Calculate(nearRoot.Select(v => v - 0.000001).ToArray()).ProbabilisticSharpeRatio);
        // Clear finite domain on each side of the distribution with an ordinary bounded input.
        Assert.Equal(1.0, PairWalkForwardOosStatistics.Calculate(Triad(2520, 0.022)).ProbabilisticSharpeRatio);
        Assert.Equal(0.0, PairWalkForwardOosStatistics.Calculate(Triad(2520, -0.022)).ProbabilisticSharpeRatio);
    }

    [Fact]
    public void CancellationInAdmittedLedgerStageDoesNotReturnAnAggregate()
    {
        ImmutableArray<PairWalkForwardWindow> windows = [Window(TestDay, 2624)];
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var exception = Assert.Throws<OperationCanceledException>(
            () => PairWalkForwardLedger.Reduce(Capital, windows, cancellation.Token));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public void CancellationInAdmittedOosEvidenceDoesNotReturnStatistics()
    {
        const int sessions = 2624;
        PairWalkForwardRun run = Build([Window(TestDay, sessions)]);
        Assert.Equal(sessions, run.Aggregate.Equity.Length);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var exception = Assert.Throws<OperationCanceledException>(
            () => PairWalkForwardOosStatistics.Summarize(run, sessions, sessions, cancellation.Token));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public void CancellationInSharedMomentsDoesNotReturnPsrOrACommittedMoment()
    {
        double[] returns = Triad(2624, 0.002);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var statisticsException = Assert.Throws<OperationCanceledException>(
            () => PairWalkForwardOosStatistics.Calculate(returns, cancellation.Token));
        Assert.Equal(cancellation.Token, statisticsException.CancellationToken);
    }

    [Fact]
    public void CancellationInTheSharedKernelPreservesTheRequestedToken()
    {
        double[] returns = Triad(2624, 0.002);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var momentsException = Assert.Throws<OperationCanceledException>(
            () => WindowMoments.TryComputeCancellable(returns, FlatWindowRule.Returns, out _, cancellation.Token));
        Assert.Equal(cancellation.Token, momentsException.CancellationToken);
    }

    [Theory]
    [InlineData(FlatWindowRule.Returns)]
    [InlineData(FlatWindowRule.Series)]
    public void UncancelledMomentChunksAreExactlyEquivalentToTheLegacySpanKernel(FlatWindowRule rule)
    {
        double[] values = Triad(2624, 0.002);
        using var cancellation = new CancellationTokenSource();

        Assert.True(WindowMoments.TryCompute(values, rule, out var legacy));
        Assert.True(WindowMoments.TryComputeCancellable(values, rule, out var cancellable, cancellation.Token));
        Assert.Equal(legacy, cancellable);
        Assert.Equal(PairWalkForwardOosStatistics.Calculate(values),
            PairWalkForwardOosStatistics.Calculate(values, cancellation.Token));
    }

    [Fact]
    public void PlannedInterwindowAndTrailingExclusionsDoNotShrinkOrPadADisclosedSample()
    {
        var first = Window(TestDay, 15);
        var second = Window(TestDay.AddDays(17), 15);
        var run = Build([first, second], tailAvailable: 2, tailMissing: 13);
        PairWalkForwardOosReport stats = PairWalkForwardOosStatistics.Summarize(run, step: 17, evaluationDays: 15);
        Assert.Equal(30, stats.ExpectedSessions);
        Assert.Equal(30, stats.VerifiedSessions);
        Assert.Equal(2, stats.PlannedInterwindowExclusions);
        Assert.Equal(2, stats.IncompleteTailAvailable);
        Assert.Equal(13, stats.IncompleteTailMissing);
        Assert.Null(stats.EvidenceUnavailableReason);
        Assert.Equal(0.5, stats.Statistics.ProbabilisticSharpeRatio);
        Assert.Equal("SCHEDULED_D1_OOS", stats.SamplingFrequency);
        Assert.Equal(0.0, stats.BenchmarkSharpe);
        Assert.Equal(0.0, stats.RiskFreeRate);
        Assert.Equal(30, stats.PsrMinimumSessions);
        Assert.Equal("REFERENCE_ONLY_DEPENDENCE_NOT_CALIBRATED", stats.PsrMeaning);
    }

    [Fact]
    public void MissingAndUnresolvedEvidenceNeverBecomesAnEstimatedPartialSample()
    {
        var first = Window(TestDay, 16);
        var second = Window(TestDay.AddDays(16), 16);
        var missing = second with
        {
            UnionLedger = second.UnionLedger.RemoveAt(2),
            UnavailableReason = "MISSING_VERIFIED_EVALUATION_OBSERVATION",
        };
        PairWalkForwardOosReport interrupted = PairWalkForwardOosStatistics.Summarize(Build([first, missing]), 16, 16);
        Assert.Equal(32, interrupted.ExpectedSessions);
        Assert.Equal(31, interrupted.VerifiedSessions);
        Assert.Equal(PairWalkForwardLedger.IncompleteEvidence, interrupted.EvidenceUnavailableReason);
        Assert.Null(interrupted.Statistics.Mean);
        Assert.Null(interrupted.Statistics.ProbabilisticSharpeRatio);

        var unsettled = second with { UnavailableReason = "UNRESOLVED_TERMINAL_INVENTORY" };
        PairWalkForwardOosReport unresolved = PairWalkForwardOosStatistics.Summarize(Build([first, unsettled]), 16, 16);
        Assert.Equal(32, unresolved.ExpectedSessions);
        Assert.Equal(32, unresolved.VerifiedSessions);
        Assert.Equal(PairWalkForwardLedger.IncompleteEvidence, unresolved.EvidenceUnavailableReason);
        Assert.Null(unresolved.Statistics.ProbabilisticSharpeRatio);
    }

    [Fact]
    public void OutOfOrderOrDuplicateDeclaredAndObservedDatesAreRefusedRatherThanDeduplicated()
    {
        var first = Window(TestDay, 15);
        var duplicate = first with { UnionLedger = first.UnionLedger.Insert(6, first.UnionLedger[5]) };
        var duplicateSchedule = first with { Sessions = first.Sessions.SetItem(5, first.Sessions[4]) };
        var earlierFold = Window(TestDay.AddDays(-15), 15);
        foreach (ImmutableArray<PairWalkForwardWindow> windows in new ImmutableArray<PairWalkForwardWindow>[]
            { [duplicate], [duplicateSchedule], [first, earlierFold], [first, first] })
        {
            var stats = PairWalkForwardOosStatistics.Summarize(Build(windows), 15, 15);
            Assert.Equal(windows.Length * 15, stats.ExpectedSessions);
            Assert.Equal(0, stats.VerifiedSessions);
            Assert.Equal("INVALID_OOS_SESSION_SEQUENCE", stats.EvidenceUnavailableReason);
            Assert.Null(stats.Statistics.ProbabilisticSharpeRatio);
        }
    }

    [Fact]
    public async Task OptInUsesOneRealPto5RunAndLeavesLegacyScopeIntact()
    {
        const int count = 60;
        AlignedPairData data = PairFsmBacktestAndRiskTests.BuildSyntheticBacktestData(count);
        var snapshot = new PairTerminalAlignment(data, new(new string('a', 64), 32), new(new string('b', 64), 32));
        DateOnly[] sessions = data.BacktestBarsY.Select(bar => bar.TradingDate).ToArray();
        var end = new PairWalkForwardTerminalFact(sessions[^1],
            Observation(data.SymbolY, snapshot.GenerationY, data.BacktestBarsY[^1]),
            Observation(data.SymbolX, snapshot.GenerationX, data.BacktestBarsX[^1]));
        var source = new IsolatedSource(new("verified-pt06-test-scope", snapshot, sessions.ToImmutableArray(), [end]));
        var request = new PairWalkForwardRequest
        {
            SymbolY = data.SymbolY,
            SymbolX = data.SymbolX,
            StartDate = sessions[0],
            EndDate = sessions[^1],
            MaxWindows = 1,
            FormationLookbackDays = 30,
            TradingPeriodDays = 30,
            EntryZ = 99.0,
            StopZ = 100.0,
            AllocatedGrossCapital = Capital,
        };
        var service = new PairWalkForwardService(source);
        PairWalkForwardWithOosStatistics withStats = await service.RunWithOosStatisticsAsync(request);
        Assert.Equal(1, source.Calls);
        Assert.Equal(1, withStats.Run.SimulationPasses);
        Assert.Equal(60, withStats.Run.PairDateVisits);
        Assert.Equal(30, withStats.OosStatistics.ExpectedSessions);
        Assert.Equal(30, withStats.OosStatistics.VerifiedSessions);
        Assert.Null(withStats.OosStatistics.EvidenceUnavailableReason);
        Assert.Equal(0.0, withStats.OosStatistics.Statistics.Mean);
        Assert.Equal("FLAT_OOS_RETURNS", withStats.OosStatistics.Statistics.PsrUnavailableReason);
        Assert.Null(withStats.OosStatistics.Statistics.ProbabilisticSharpeRatio);

        PairWalkForwardRun legacy = await service.RunAsync(request);
        Assert.Equal(2, source.Calls);
        Assert.Equal(legacy.SimulationPasses, withStats.Run.SimulationPasses);
        Assert.Equal(legacy.Aggregate.NetPnl, withStats.Run.Aggregate.NetPnl);
        Assert.Equal(legacy.Aggregate.Equity.ToArray(), withStats.Run.Aggregate.Equity.ToArray());
    }

    private static double[] Triad(int n, double mean) =>
        Enumerable.Range(0, n).Select(i => mean + (((i % 3) - 1) * 0.02)).ToArray();

    private static PairWalkForwardRun Build(ImmutableArray<PairWalkForwardWindow> windows, int tailAvailable = 0,
        int tailMissing = 0) =>
        new(null, null, new PairWalkForwardBudget(windows.Sum(window => window.Sessions.Length), windows.Length,
            windows.Sum(window => window.UnionLedger.Length)),
            0, 0, tailAvailable, tailMissing, windows, PairWalkForwardLedger.Reduce(Capital, windows));

    private static PairWalkForwardWindow Window(DateOnly start, int count)
    {
        ImmutableArray<DateOnly> sessions = Enumerable.Range(0, count).Select(start.AddDays).ToImmutableArray();
        decimal localNet = 0m;
        var marks = ImmutableArray.CreateBuilder<PairWalkForwardMark>(count);
        for (int i = 0; i < count; i++)
        {
            localNet += ((i % 3) - 1) * 0.02m * Capital;
            marks.Add(new(sessions[i], localNet));
        }

        return new(0, start.AddDays(-30), start.AddDays(-1), start, sessions[^1], sessions, marks.MoveToImmutable(), null, null);
    }

    private static PairTerminalObservation Observation(string symbol, PairBarFileGeneration generation, DualPriceBar bar) =>
        new(symbol, generation, bar.TradingDate, PairTerminalFillKind.NextOpen, bar.IsObserved, bar.RawOpen,
            bar.SplitFactor, bar.RawDividend);

    private sealed class IsolatedSource(PairWalkForwardVerifiedInput fixture) : IPairWalkForwardBoundedReader
    {
        internal int Calls { get; private set; }

        public ValueTask<PairWalkForwardVerifiedInput?> ReadAsync(PairWalkForwardAdmission admission, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fixture.CommonSessions.Length > admission.MaximumRowsPerLeg)
            {
                throw new InvalidOperationException("Fixture must refuse before returning excess rows.");
            }

            Calls++;
            return ValueTask.FromResult<PairWalkForwardVerifiedInput?>(fixture);
        }
    }
}
