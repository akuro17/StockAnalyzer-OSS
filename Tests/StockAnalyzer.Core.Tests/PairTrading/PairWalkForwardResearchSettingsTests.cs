#nullable enable

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;
using Xunit;
using static StockAnalyzer.Core.Tests.PairTrading.PairWalkForwardServiceTests;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairWalkForwardResearchSettingsTests
{
    [Fact]
    public async Task MissingPreferencesMatchTheExistingCorePath()
    {
        var reader = new VerifiedFixtureReader(Fixture(43));
        var service = new PairWalkForwardService(reader);
        PairWalkForwardRequest request = Request(43) with { MaxWindows = null };

        PairWalkForwardWithOosStatistics legacy = await service.RunWithOosStatisticsAsync(request);
        PairWalkForwardWithOosStatistics configured = await service.RunWithResearchSettingsAsync(request, null);

        Assert.Equal(2, reader.Calls);
        Assert.Equal(20, reader.Last!.MaxWindows);
        Assert.Equal(legacy.Run.Admitted, configured.Run.Admitted);
        Assert.Equal(legacy.Run.PairDateVisits, configured.Run.PairDateVisits);
        Assert.Equal(legacy.Run.Aggregate.Equity.ToArray(), configured.Run.Aggregate.Equity.ToArray());
        Assert.Equal(legacy.OosStatistics, configured.OosStatistics);
        Assert.Equal(30, configured.OosStatistics.PsrMinimumSessions);
        Assert.Equal(0.0, configured.OosStatistics.BenchmarkSharpe);
        Assert.Equal(0.0, configured.OosStatistics.RiskFreeRate);
    }

    [Fact]
    public async Task MixedPrecedenceReachesTheRealAdmissionAndChangesOnlyPsrVisibility()
    {
        var reader = new VerifiedFixtureReader(Fixture(43));
        var service = new PairWalkForwardService(reader);
        PairWalkForwardRequest request = Request(43) with { MaxWindows = 2 };
        var saved = new PairWalkForwardPreferenceOverrides(1, 2, 86, 1, 20);
        var explicitPreferences = new PairWalkForwardPreferenceOverrides(
            OosSessionBudget: 12, MinimumPsrSessions: NormalityAndTailMath.MinTailStatisticCount);

        PairWalkForwardWithOosStatistics selected = await service.RunWithResearchSettingsAsync(
            request, saved, explicitPreferences);
        PairWalkForwardWithOosStatistics legacy = await service.RunWithOosStatisticsAsync(request);

        Assert.Equal(2, reader.Calls);
        Assert.Equal(new PairWalkForwardBudget(12, 2, 86), selected.Run.Admitted);
        Assert.Equal(2, selected.Run.SimulationPasses);
        Assert.Equal(legacy.Run.Aggregate.Equity.ToArray(), selected.Run.Aggregate.Equity.ToArray());
        Assert.Equal(12, selected.OosStatistics.VerifiedSessions);
        Assert.Equal(NormalityAndTailMath.MinTailStatisticCount, selected.OosStatistics.PsrMinimumSessions);
        Assert.Equal(legacy.OosStatistics.Statistics.Mean, selected.OosStatistics.Statistics.Mean);
        Assert.NotNull(selected.OosStatistics.Statistics.ProbabilisticSharpeRatio);
        Assert.Null(selected.OosStatistics.Statistics.PsrUnavailableReason);
        Assert.Equal("INSUFFICIENT_PSR_SESSIONS", legacy.OosStatistics.Statistics.PsrUnavailableReason);
    }

    [Theory]
    [InlineData("OOS_SESSIONS", 11L, 2L, 86L)]
    [InlineData("SIMULATION_PASSES", 12L, 1L, 86L)]
    [InlineData("PAIR_DATE_VISITS", 12L, 2L, 85L)]
    public async Task ChosenBudgetFailsBeforeTheReader(string reason, long oos, long passes, long visits)
    {
        var reader = new VerifiedFixtureReader(null);
        var service = new PairWalkForwardService(reader);

        PairWalkForwardWithOosStatistics result = await service.RunWithResearchSettingsAsync(
            Request(43) with { MaxWindows = 2 }, new(oos, passes, visits));

        Assert.Equal(0, reader.Calls);
        Assert.Equal("LIMIT_EXCEEDED", result.Run.Status);
        Assert.Equal(reason, result.Run.Reason);
        Assert.Equal(reason, result.OosStatistics.EvidenceUnavailableReason);
        Assert.Null(result.OosStatistics.Statistics.ProbabilisticSharpeRatio);
    }

    [Theory]
    [InlineData(0L, 1L, 1L, 1, 30, "INVALID_RESOURCE_BUDGET")]
    [InlineData(1L, -1L, 1L, 1, 30, "INVALID_RESOURCE_BUDGET")]
    [InlineData(1L, 1L, 0L, 1, 30, "INVALID_RESOURCE_BUDGET")]
    [InlineData(1L, 1L, 1L, 0, 30, "INVALID_RESOURCE_BUDGET")]
    [InlineData(1L, 1L, 1L, 1, 3, "INVALID_PSR_DISPLAY_SESSIONS")]
    public async Task InvalidSavedAndExplicitValuesNeverBecomeMissing(
        long oos, long passes, long visits, int windows, int sampleFloor, string expected)
    {
        var reader = new VerifiedFixtureReader(null);
        var service = new PairWalkForwardService(reader);
        var invalid = new PairWalkForwardPreferenceOverrides(oos, passes, visits, windows, sampleFloor);
        var ordinary = new PairWalkForwardPreferenceOverrides(2520, 40, 25200, 20, 30);
        var request = Request(43);

        PairWalkForwardWithOosStatistics badSaved = await service.RunWithResearchSettingsAsync(
            request, invalid, ordinary);
        PairWalkForwardWithOosStatistics badExplicit = await service.RunWithResearchSettingsAsync(
            request, ordinary, invalid);

        Assert.Equal(0, reader.Calls);
        Assert.Equal("INVALID_ARGUMENT", badSaved.Run.Status);
        Assert.Equal("INVALID_ARGUMENT", badExplicit.Run.Status);
        Assert.Equal(expected, badSaved.Run.Reason);
        Assert.Equal(expected, badExplicit.Run.Reason);
        Assert.Null(badSaved.Run.Admitted);
        Assert.Null(badExplicit.Run.Admitted);
    }

    [Fact]
    public async Task PositiveNativeMaximumValuesDoNotCauseAutomaticTruncationOrUnboundedAllocation()
    {
        var reader = new VerifiedFixtureReader(Fixture(43));
        var service = new PairWalkForwardService(reader);
        var high = new PairWalkForwardPreferenceOverrides(
            long.MaxValue, long.MaxValue, long.MaxValue, int.MaxValue, int.MaxValue);

        PairWalkForwardWithOosStatistics result = await service.RunWithResearchSettingsAsync(
            Request(43) with { MaxWindows = null }, high);

        Assert.Equal(1, reader.Calls);
        Assert.Equal(int.MaxValue, reader.Last!.MaxWindows);
        Assert.Equal(2, result.Run.SimulationPasses);
        Assert.Null(result.Run.Status);
        Assert.Equal(12, result.OosStatistics.VerifiedSessions);
        Assert.Equal(int.MaxValue, result.OosStatistics.PsrMinimumSessions);
        Assert.Equal("INSUFFICIENT_PSR_SESSIONS", result.OosStatistics.Statistics.PsrUnavailableReason);
        Assert.NotNull(result.OosStatistics.Statistics.SampleStandardDeviation);
    }

    [Fact]
    public async Task AChangedSavedPreferenceAppliesToTheNextRunNotAnAwaitingOne()
    {
        var reader = new PausedFixtureReader(new VerifiedFixtureReader(Fixture(43)));
        var service = new PairWalkForwardService(reader);
        PairWalkForwardRequest request = Request(43) with { MaxWindows = null };
        var saved = new PairWalkForwardPreferenceOverrides(DefaultWindows: 2, MinimumPsrSessions: 4);
        Task<PairWalkForwardWithOosStatistics> pending = service.RunWithResearchSettingsAsync(request, saved).AsTask();

        try
        {
            await reader.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(pending.IsCompleted);
            saved = saved with { DefaultWindows = 1, MinimumPsrSessions = 20 };
        }
        finally
        {
            reader.Release.TrySetResult();
        }

        PairWalkForwardWithOosStatistics first = await pending;
        PairWalkForwardWithOosStatistics second = await service.RunWithResearchSettingsAsync(request, saved);

        Assert.Equal(2, first.Run.SimulationPasses);
        Assert.Equal(4, first.OosStatistics.PsrMinimumSessions);
        Assert.NotNull(first.OosStatistics.Statistics.ProbabilisticSharpeRatio);
        Assert.Equal(0, second.Run.SimulationPasses);
        Assert.Equal("COMPLETE_WINDOWS", second.Run.Reason);
        Assert.Equal(20, second.OosStatistics.PsrMinimumSessions);
    }

    [Fact]
    public void MathematicalFloorIsNotTheFormerDisplayDefault()
    {
        int floor = NormalityAndTailMath.MinTailStatisticCount;
        double[] sample = [-0.02, -0.01, 0.01, 0.02];
        PairWalkForwardDailyStatistics four = PairWalkForwardOosStatistics.Calculate(sample, minimumPsrSessions: floor);
        PairWalkForwardDailyStatistics three = PairWalkForwardOosStatistics.Calculate(sample.AsSpan(0, 3),
            minimumPsrSessions: floor);

        Assert.Equal(0.5, four.ProbabilisticSharpeRatio);
        Assert.Equal("INSUFFICIENT_PSR_SESSIONS", three.PsrUnavailableReason);
        Assert.Null(three.ProbabilisticSharpeRatio);
        Assert.NotNull(three.Mean);
    }

    private sealed class PausedFixtureReader(IPairWalkForwardBoundedReader underlying) : IPairWalkForwardBoundedReader
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<PairWalkForwardVerifiedInput?> ReadAsync(
            PairWalkForwardAdmission admission, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return await underlying.ReadAsync(admission, cancellationToken).ConfigureAwait(false);
        }
    }
}
