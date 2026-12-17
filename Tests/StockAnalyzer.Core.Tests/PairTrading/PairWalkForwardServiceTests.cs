#nullable enable

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairWalkForwardServiceTests
{
    [Theory]
    [InlineData(20, 126, 1, 100, null)]
    [InlineData(1, 2521, 1, 100, "OOS_SESSIONS")]
    [InlineData(long.MaxValue, 2, 1, 1, "OOS_SESSIONS")]
    [InlineData(20, 1, 2, 630, null)]
    [InlineData(1, 1, 41, 1, "SIMULATION_PASSES")]
    [InlineData(2, 1, long.MaxValue, 1, "SIMULATION_PASSES")]
    [InlineData(1, 1, 1, 25200, null)]
    [InlineData(1, 1, 1, 25201, "PAIR_DATE_VISITS")]
    [InlineData(2, 1, 1, long.MaxValue, "PAIR_DATE_VISITS")]
    public void CheckedAdmissionSeparatesAllThreeLimits(
        long windows, long days, long paths, long dates, string? rejectedDimension)
    {
        bool admitted = PairWalkForwardAdmission.TryMeasure(windows, days, paths, dates, out var budget, out string? issue);
        Assert.Equal(rejectedDimension, issue);
        Assert.Equal(rejectedDimension is null, admitted);
        if (admitted)
        {
            Assert.Equal(new(windows * days, windows * paths, windows * paths * dates), budget);
        }
    }

    [Fact]
    public async Task RejectionsBeforeReaderAreNotTruncationOrHiddenExtraSimulation()
    {
        var reader = new VerifiedFixtureReader(null);
        var service = new PairWalkForwardService(reader);
        PairWalkForwardRequest request = Request(43);
        var cases = new (PairWalkForwardRequest Request, string Status, string Reason)[]
        {
            (request with { TradingPeriodDays = 127, MaxWindows = 20 }, "LIMIT_EXCEEDED", "OOS_SESSIONS"),
            (request with { EndDate = request.StartDate!.Value.AddDays(1260), MaxWindows = 20 }, "LIMIT_EXCEEDED", "PAIR_DATE_VISITS"),
            (request with { MaxWindows = 0 }, "INVALID_ARGUMENT", "INVALID_WINDOW_OR_CAPITAL"),
            (request with { StepDays = 5 }, "INVALID_ARGUMENT", "INVALID_WINDOW_OR_CAPITAL"),
            (request with { StartDate = null }, "INVALID_ARGUMENT", "INVALID_WINDOW_OR_CAPITAL"),
            (request with { AllocatedGrossCapital = 0m }, "INVALID_ARGUMENT", "INVALID_WINDOW_OR_CAPITAL"),
            (request with { WindowMode = PairWalkForwardWindowMode.Expanding }, "INVALID_ARGUMENT", "INVALID_WINDOW_OR_CAPITAL"),
            (request with { BoundaryPolicy = WalkForwardBoundaryPolicyType.CarryOverWithOldHedge },
                "INVALID_ARGUMENT", "INVALID_WINDOW_OR_CAPITAL"),
            (request with { IncludeCostSensitivityGrid = true }, "INVALID_ARGUMENT", "UNSUPPORTED_WALK_FORWARD_OPTION"),
            (request with { DsrTrialCount = 100 }, "INVALID_ARGUMENT", "UNSUPPORTED_WALK_FORWARD_OPTION"),
            (request with { SymbolY = "SYMX", SymbolX = "SYMX" }, "INVALID_ARGUMENT", "INVALID_DIRECTED_CANONICAL_PAIR"),
            (request with { SymbolY = "SYM__Y" }, "INVALID_ARGUMENT", "INVALID_DIRECTED_CANONICAL_PAIR"),
            (request with { LotSizeYOverride = 0 }, "INVALID_ARGUMENT", "INVALID_ENGINE_PARAMETERS"),
            (request with { EntryZ = double.NaN }, "INVALID_ARGUMENT", "INVALID_ENGINE_PARAMETERS"),
        };

        foreach (var item in cases)
        {
            PairWalkForwardRun response = await service.RunAsync(item.Request);
            Assert.Equal(item.Status, response.Status);
            Assert.Equal(item.Reason, response.Reason);
            Assert.Empty(response.Windows);
            Assert.Equal(0, response.SimulationPasses);
            Assert.Equal(0, response.PairDateVisits);
        }

        Assert.Equal(0, reader.Calls);
    }

    [Theory]
    [InlineData(1e-30, 0.0)]
    [InlineData(1e-27, 0.0)]
    [InlineData(0.0, 1e-30)]
    [InlineData(0.0, 1e-27)]
    [InlineData(double.NaN, 0.0)]
    [InlineData(0.0, double.PositiveInfinity)]
    [InlineData(1e13, 0.0)]
    [InlineData(0.0, -1.0)]
    public async Task InvalidResearchCostsAreRejectedBeforeTheBoundedReader(double costBps, double borrowPercent)
    {
        var reader = new VerifiedFixtureReader(Fixture(36));
        var result = await new PairWalkForwardService(reader).RunAsync(Request(36) with
        {
            OneWayCostBps = costBps,
            AnnualBorrowRatePercent = borrowPercent,
        });

        Assert.Equal("INVALID_ARGUMENT", result.Status);
        Assert.Equal("INVALID_ENGINE_PARAMETERS", result.Reason);
        Assert.Equal(0, reader.Calls);
        Assert.Equal(0, result.SimulationPasses);
        Assert.Empty(result.Windows);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(1e-24, 1e-26)]
    [InlineData(null, null)]
    public async Task RepresentableResearchCostsReachActualAccounting(double? costBps, double? borrowPercent)
    {
        var reader = new VerifiedFixtureReader(Fixture(36));
        var result = await new PairWalkForwardService(reader).RunAsync(Request(36) with
        {
            OneWayCostBps = costBps,
            AnnualBorrowRatePercent = borrowPercent,
        });

        Assert.Null(result.Status);
        Assert.Equal(1, reader.Calls);
        var trade = Assert.Single(Assert.Single(result.Windows).Terminal!.ClosedTrades);
        decimal expectedCosts = costBps switch { null => 62.25m, 0.0 => 0m, _ => 41_500m * 1e-28m };
        decimal expectedBorrow = borrowPercent switch { null => 2m * (300m / 252m), 0.0 => 0m, _ => 2m * (10_000m * 1e-28m / 252m) };
        Assert.Equal(expectedCosts, trade.TransactionCosts);
        Assert.Equal(expectedBorrow, trade.BorrowCosts);
    }

    [Fact]
    public void ChosenPositiveBudgetsCanExceedFormerDefaultsAndKeepTheirOwnBoundaries()
    {
        var capacity = new PairWalkForwardCapacityPolicy(2_624, 41, 26_240, 25);
        Assert.True(PairWalkForwardAdmission.TryMeasure(41, 64, 1, 640, out var allowed, out _, capacity));
        Assert.Equal(new PairWalkForwardBudget(2_624, 41, 26_240), allowed);

        Assert.False(PairWalkForwardAdmission.TryMeasure(41, 64, 1, 640, out _, out string? overOos,
            capacity with { OosSessionBudget = 2_623 }));
        Assert.Equal("OOS_SESSIONS", overOos);
        Assert.False(PairWalkForwardAdmission.TryMeasure(41, 64, 1, 640, out _, out string? overPass,
            capacity with { SimulationPassBudget = 40 }));
        Assert.Equal("SIMULATION_PASSES", overPass);
        Assert.False(PairWalkForwardAdmission.TryMeasure(41, 64, 1, 640, out _, out string? overVisits,
            capacity with { PairDateVisitBudget = 26_239 }));
        Assert.Equal("PAIR_DATE_VISITS", overVisits);
        Assert.False(PairWalkForwardAdmission.TryMeasure(2, 1, 1, long.MaxValue, out _, out string? overflow,
            new(long.MaxValue, long.MaxValue, long.MaxValue, int.MaxValue)));
        Assert.Equal("PAIR_DATE_VISITS", overflow);
    }

    [Fact]
    public async Task LowerOrInvalidCapacitiesRefuseBeforeReaderAndDoNotMeanUnlimited()
    {
        var reader = new VerifiedFixtureReader(null);
        PairWalkForwardCapacityPolicy normal = PairWalkForwardCapacityPolicy.Default;
        var request = Request(43);
        var limited = await new PairWalkForwardService(reader, normal with { OosSessionBudget = 17 }).RunAsync(request);
        Assert.Equal("LIMIT_EXCEEDED", limited.Status);
        Assert.Equal("OOS_SESSIONS", limited.Reason);
        Assert.Equal(0, limited.SimulationPasses);

        foreach (PairWalkForwardCapacityPolicy invalid in new[]
        {
            normal with { OosSessionBudget = 0 },
            normal with { SimulationPassBudget = -1 },
            normal with { PairDateVisitBudget = 0 },
            normal with { DefaultWindows = 0 },
        })
        {
            PairWalkForwardRun refused = await new PairWalkForwardService(reader, invalid).RunAsync(request);
            Assert.Equal("INVALID_ARGUMENT", refused.Status);
            Assert.Equal("INVALID_RESOURCE_BUDGET", refused.Reason);
        }

        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public async Task HigherExplicitCapacityReachesTheRealEngineAndPsrDoesNotReapplyTheFormerCap()
    {
        const int formation = 30;
        const int windows = 41;
        const int evaluation = 64;
        const int expected = windows * evaluation;
        const int inputRows = formation + expected;
        var request = Request(inputRows) with
        {
            MaxWindows = windows, TradingPeriodDays = evaluation, EntryZ = 99.0, StopZ = 100.0,
        };
        var baselineReader = new VerifiedFixtureReader(null);
        PairWalkForwardRun baseline = await new PairWalkForwardService(baselineReader).RunAsync(request);
        Assert.Equal("OOS_SESSIONS", baseline.Reason);
        Assert.Equal(0, baselineReader.Calls);

        var reader = new VerifiedFixtureReader(Fixture(inputRows));
        var capacity = new PairWalkForwardCapacityPolicy(expected, windows, (long)windows * inputRows, windows - 1);
        PairWalkForwardWithOosStatistics result =
            await new PairWalkForwardService(reader, capacity).RunWithOosStatisticsAsync(request);
        Assert.Equal(1, reader.Calls);
        Assert.Equal(windows, result.Run.SimulationPasses);
        Assert.Equal(windows * (formation + evaluation), result.Run.PairDateVisits);
        Assert.Equal(expected, result.OosStatistics.ExpectedSessions);
        Assert.Equal(expected, result.OosStatistics.VerifiedSessions);
        Assert.Null(result.OosStatistics.EvidenceUnavailableReason);
        Assert.Equal("FLAT_OOS_RETURNS", result.OosStatistics.Statistics.PsrUnavailableReason);

        PairWalkForwardRun fewerDefaultWindows = await new PairWalkForwardService(reader, capacity)
            .RunAsync(request with { MaxWindows = null });
        Assert.Equal("COMPLETE_WINDOWS", fewerDefaultWindows.Reason);
        Assert.Equal(0, fewerDefaultWindows.SimulationPasses);
    }

    [Theory]
    [InlineData(1501, 1)]
    [InlineData(30, 2521)]
    public async Task LargerFormationOrEvaluationUsesActualApprovedWorkRatherThanLegacyEstimatorCaps(int formation, int evaluation)
    {
        int inputRows = formation + evaluation;
        var request = Request(inputRows) with
        {
            MaxWindows = 1, FormationLookbackDays = formation, TradingPeriodDays = evaluation,
            EntryZ = 99.0, StopZ = 100.0,
        };
        var reader = new VerifiedFixtureReader(Fixture(inputRows));
        var capacity = new PairWalkForwardCapacityPolicy(evaluation, 1, inputRows, 20);
        PairWalkForwardRun result = await new PairWalkForwardService(reader, capacity).RunAsync(request);
        Assert.Null(result.Status);
        Assert.Equal(1, reader.Calls);
        Assert.Equal(1, result.SimulationPasses);
        Assert.Equal(inputRows, result.PairDateVisits);
        Assert.True(Assert.Single(result.Windows).Complete);
        Assert.Equal(evaluation, result.Aggregate.Equity.Length);
    }

    [Fact]
    public async Task CancellationBeforeAndDuringAdmissionIsNotARejectionOrAPartialResult()
    {
        using var cancellation = new CancellationTokenSource();
        var reader = new VerifiedFixtureReader(Fixture(43), afterRead: cancellation.Cancel);
        var service = new PairWalkForwardService(reader);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RunAsync(Request(43), cancellation.Token).AsTask());
        Assert.Equal(1, reader.Calls);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RunAsync(Request(43), cancellation.Token).AsTask());
        Assert.Equal(1, reader.Calls);
    }

    [Fact]
    public async Task CountsFullWindowsAndUsesActualPrimaryWithPT02TerminalCash()
    {
        PairWalkForwardVerifiedInput input = Fixture(43);
        var reader = new VerifiedFixtureReader(input);
        PairWalkForwardRun result = await new PairWalkForwardService(reader).RunAsync(Request(43));

        Assert.Null(result.Status);
        Assert.Equal(1, reader.Calls);
        Assert.Equal(43, reader.Last!.MaximumRowsPerLeg);
        Assert.Equal(new PairWalkForwardBudget(18, 3, 129), result.Admitted);
        Assert.Equal(2, result.Windows.Length);
        Assert.Equal(2, result.SimulationPasses);
        Assert.Equal(72, result.PairDateVisits);
        Assert.Equal(1, result.TailOosAvailable);
        Assert.Equal(5, result.TailOosMissing);
        var first = result.Windows[0];
        var second = result.Windows[1];
        Assert.Equal(input.CommonSessions[0], first.FormationStart);
        Assert.Equal(input.CommonSessions[29], first.FormationEnd);
        Assert.Equal(input.CommonSessions[30], first.EvaluationStart);
        Assert.Equal(input.CommonSessions[35], first.EvaluationEnd);
        Assert.Equal(input.CommonSessions[6], second.FormationStart);
        Assert.Equal(input.CommonSessions[35], second.FormationEnd);
        Assert.Equal(input.CommonSessions[36], second.EvaluationStart);
        Assert.Equal(input.CommonSessions[41], second.EvaluationEnd);
        Assert.True(first.Complete);
        Assert.Equal(6, first.UnionLedger.Length);
        var proven = Assert.IsType<PairProvenTerminalFill>(first.Terminal!.TerminalFill);
        Assert.Equal(input.CommonSessions[34], proven.ScheduledAtClose);
        Assert.Equal(input.CommonSessions[35], proven.ExecutedOn);
        Assert.Equal(650m - 62.25m - 2m * (300m / 252m), proven.NetRealizedIncrement);
        Assert.Equal(proven.NetRealizedIncrement, first.UnionLedger[^1].NetChangeFromFoldStart);
        Assert.Equal(proven.NetRealizedIncrement, Assert.Single(first.Terminal.ClosedTrades).NetPnl);
        Assert.Empty(second.Terminal!.ClosedTrades);
        Assert.Null(second.Terminal.UnresolvedInventory);
        Assert.Equal(proven.NetRealizedIncrement, result.Aggregate.NetPnl);
    }

    [Fact]
    public async Task SuffixAndUnknownFirstTerminalCannotLeakIntoAnotherIndependentFold()
    {
        PairWalkForwardVerifiedInput ordinary = Fixture(43);
        PairWalkForwardVerifiedInput shocked = Fixture(43, shockAfter: 35);
        PairWalkForwardRun baseRun = await new PairWalkForwardService(new VerifiedFixtureReader(ordinary)).RunAsync(Request(43));
        PairWalkForwardRun changed = await new PairWalkForwardService(new VerifiedFixtureReader(shocked)).RunAsync(Request(43));
        Assert.Equal(baseRun.Windows[0].UnionLedger.AsSpan().ToArray(), changed.Windows[0].UnionLedger.AsSpan().ToArray());
        Assert.Equal(baseRun.Windows[0].Terminal!.TerminalFill, changed.Windows[0].Terminal!.TerminalFill);

        ordinary = ordinary with { TerminalFacts = ordinary.TerminalFacts.RemoveAt(35) };
        PairWalkForwardRun unproved = await new PairWalkForwardService(new VerifiedFixtureReader(ordinary)).RunAsync(Request(43));
        Assert.Equal(2, unproved.SimulationPasses);
        Assert.Equal("UNRESOLVED_TERMINAL_INVENTORY", unproved.Windows[0].UnavailableReason);
        Assert.NotNull(unproved.Windows[0].Terminal!.UnresolvedInventory);
        Assert.Empty(unproved.Windows[0].Terminal!.ClosedTrades);
        Assert.Null(unproved.Windows[0].UnionLedger[^1].NetChangeFromFoldStart);
        Assert.Equal(baseRun.Windows[1].UnionLedger.AsSpan().ToArray(), unproved.Windows[1].UnionLedger.AsSpan().ToArray());
        Assert.Null(unproved.Aggregate.NetPnl);
        Assert.Null(unproved.Aggregate.CapitalExhausted);
    }

    [Fact]
    public async Task MissingDeclaredTerminalBarDoesNotErasePrefixOrAdvanceAnEarlierExit()
    {
        PairWalkForwardVerifiedInput input = Fixture(36);
        AlignedPairData aligned = input.Snapshot.Data;
        input = input with
        {
            Snapshot = input.Snapshot with
            {
                Data = aligned with
                {
                    BacktestBarsY = aligned.BacktestBarsY.RemoveAt(35),
                    BacktestBarsX = aligned.BacktestBarsX.RemoveAt(35),
                },
            },
        };
        var result = await new PairWalkForwardService(new VerifiedFixtureReader(input)).RunAsync(Request(36));
        var window = Assert.Single(result.Windows);
        Assert.Equal(1, result.SimulationPasses);
        Assert.Equal(35, result.PairDateVisits);
        Assert.Equal("UNRESOLVED_TERMINAL_INVENTORY", window.UnavailableReason);
        Assert.NotNull(window.Terminal!.UnresolvedInventory);
        Assert.Empty(window.Terminal.ClosedTrades);
        Assert.Equal(input.CommonSessions[34], window.Terminal.EvaluatedThrough);
        Assert.Equal(input.CommonSessions[35], window.UnionLedger[^1].Date);
        Assert.Null(window.UnionLedger[^1].NetChangeFromFoldStart);
        Assert.Null(result.Aggregate.NetPnl);
    }

    [Theory]
    [InlineData(33, false)]
    [InlineData(34, true)]
    public async Task MissingInteriorPlannedSessionCannotMoveOrdersOrCashIntoItsSuffix(int missing, bool heldBeforeGap)
    {
        PairWalkForwardVerifiedInput input = Fixture(43);
        AlignedPairData data = input.Snapshot.Data;
        input = input with
        {
            Snapshot = input.Snapshot with
            {
                Data = data with
                {
                    BacktestBarsY = data.BacktestBarsY.RemoveAt(missing),
                    BacktestBarsX = data.BacktestBarsX.RemoveAt(missing),
                },
            },
        };
        PairWalkForwardRun run = await new PairWalkForwardService(new VerifiedFixtureReader(input)).RunAsync(Request(43));
        Assert.Equal(2, run.Windows.Length);
        PairWalkForwardWindow first = run.Windows[0];
        Assert.Equal(input.CommonSessions[35], first.EvaluationEnd);
        Assert.Equal(input.CommonSessions[35], first.Terminal!.DeclaredTerminalDate);
        Assert.Equal(input.CommonSessions[missing - 1], first.Terminal.EvaluatedThrough);
        Assert.Equal(heldBeforeGap, first.Terminal.UnresolvedInventory is not null);
        Assert.Null(first.Terminal.TerminalFill);
        Assert.Empty(first.Terminal.ClosedTrades);
        Assert.Equal("MISSING_VERIFIED_EVALUATION_OBSERVATION", first.UnavailableReason);
        Assert.Contains(new PairWalkForwardMark(input.CommonSessions[missing], null), first.UnionLedger);
        Assert.DoesNotContain(first.UnionLedger, mark => mark.Date >= input.CommonSessions[missing]
            && mark.NetChangeFromFoldStart.HasValue);
        // This overlapping formation has the missing row and is not silently shifted either.
        Assert.Equal("MISSING_VERIFIED_FORMATION_OBSERVATION", run.Windows[1].UnavailableReason);
        Assert.Null(run.Aggregate.NetPnl);
    }

    [Fact]
    public async Task LaterNonOverlappingFormationStillRunsAfterAnEarlierFullyMissingSession()
    {
        PairWalkForwardVerifiedInput input = Fixture(75);
        AlignedPairData data = input.Snapshot.Data;
        input = input with
        {
            Snapshot = input.Snapshot with
            {
                Data = data with
                {
                    BacktestBarsY = data.BacktestBarsY.RemoveAt(33),
                    BacktestBarsX = data.BacktestBarsX.RemoveAt(33),
                },
            },
        };
        PairWalkForwardRun run = await new PairWalkForwardService(new VerifiedFixtureReader(input))
            .RunAsync(Request(75) with { StepDays = 36 });
        Assert.Equal(2, run.SimulationPasses);
        Assert.Equal("MISSING_VERIFIED_EVALUATION_OBSERVATION", run.Windows[0].UnavailableReason);
        Assert.True(run.Windows[1].Complete);
        Assert.Equal(input.CommonSessions[36], run.Windows[1].FormationStart);
        Assert.NotEmpty(run.Windows[1].UnionLedger);
        Assert.Null(run.Aggregate.NetPnl);
    }

    [Fact]
    public async Task KalmanUsesItsDirectInnovationForKnownMarksAndKeepsAnInvalidDayUnknown()
    {
        PairWalkForwardRequest request = Request(33) with
        {
            TradingPeriodDays = 3,
            HedgeModel = new HedgeModelOptions { Method = HedgeEstimationMethod.KalmanFilter2State },
        };
        PairWalkForwardVerifiedInput input = Fixture(33);
        var result = await new PairWalkForwardService(new VerifiedFixtureReader(input)).RunAsync(request);
        var window = Assert.Single(result.Windows);
        Assert.Equal(1, result.SimulationPasses);
        Assert.True(window.Complete);
        Assert.Equal(3, window.UnionLedger.Length);
        Assert.All(window.UnionLedger, mark => Assert.Equal(0m, mark.NetChangeFromFoldStart));
        Assert.Equal(0m, result.Aggregate.NetPnl);

        AlignedPairData data = input.Snapshot.Data;
        data = data with { BacktestBarsY = data.BacktestBarsY.SetItem(30, data.BacktestBarsY[30] with { RawClose = 0m }) };
        input = input with { Snapshot = input.Snapshot with { Data = data } };
        var unknown = await new PairWalkForwardService(new VerifiedFixtureReader(input)).RunAsync(request);
        Assert.Equal("MISSING_VERIFIED_EVALUATION_OBSERVATION", Assert.Single(unknown.Windows).UnavailableReason);
        Assert.Null(unknown.Windows[0].UnionLedger[0].NetChangeFromFoldStart);
        Assert.Null(unknown.Aggregate.NetPnl);
    }

    [Fact]
    public async Task UnprovedSplitOnOneSidedUnionDoesNotFabricateRealizedCash()
    {
        PairWalkForwardVerifiedInput input = Fixture(36, calendarStride: 2);
        AlignedPairData data = input.Snapshot.Data;
        DateOnly splitDate = data.BacktestBarsY[34].TradingDate.AddDays(1);
        data = data with
        {
            BacktestBarsY = data.BacktestBarsY.Insert(35, data.BacktestBarsY[34] with
                { TradingDate = splitDate, SplitFactor = 0.6m, RawOpen = null, RawDividend = 0m }),
            BacktestBarsX = data.BacktestBarsX.Insert(35, data.BacktestBarsX[34] with
                { TradingDate = splitDate, IsObserved = false, RawOpen = null, RawDividend = 0m }),
        };
        input = input with { Snapshot = input.Snapshot with { Data = data } };
        var run = await new PairWalkForwardService(new VerifiedFixtureReader(input)).RunAsync(Request(71));
        var window = Assert.Single(run.Windows);
        Assert.Equal("UNRESOLVED_TERMINAL_INVENTORY", window.UnavailableReason);
        Assert.Empty(window.Terminal!.ClosedTrades);
        Assert.NotNull(window.Terminal.UnresolvedInventory);
        Assert.False(window.Terminal.UnresolvedInventory!.NetMarkedPnl.HasValue);
        Assert.Null(run.Aggregate.NetPnl);
    }

    [Fact]
    public async Task SingleSessionMayVerifyFlatCashButNeverInventAnOrderOrEvidence()
    {
        PairWalkForwardVerifiedInput data = Fixture(31);
        PairWalkForwardRequest request = Request(31) with { TradingPeriodDays = 1 };
        PairWalkForwardRun proven = await new PairWalkForwardService(new VerifiedFixtureReader(data)).RunAsync(request);
        Assert.Equal(1, proven.SimulationPasses);
        Assert.Equal(31, proven.PairDateVisits);
        var window = Assert.Single(proven.Windows);
        Assert.Null(window.Terminal!.EvaluatedThrough);
        Assert.Empty(window.Terminal.ClosedTrades);
        Assert.Equal(0m, Assert.Single(window.UnionLedger).NetChangeFromFoldStart);
        Assert.Equal(0m, proven.Aggregate.NetPnl);

        var sameDay = data.TerminalFacts[^1];
        data = data with { TerminalFacts = data.TerminalFacts.SetItem(data.TerminalFacts.Length - 1,
            sameDay with { LegX = sameDay.LegX with { Generation = data.Snapshot.GenerationY } }) };
        PairWalkForwardRun missing = await new PairWalkForwardService(new VerifiedFixtureReader(data)).RunAsync(request);
        Assert.Equal("UNVERIFIED_TERMINAL_OBSERVATION", Assert.Single(missing.Windows).UnavailableReason);
        Assert.Null(missing.Aggregate.NetPnl);
    }

    [Fact]
    public async Task UnionGapIsRetainedInTheOosRunNotFormationOrDenominator()
    {
        PairWalkForwardVerifiedInput input = Fixture(36, calendarStride: 2);
        AlignedPairData aligned = input.Snapshot.Data;
        DateOnly inFormation = aligned.BacktestBarsY[17].TradingDate.AddDays(1);
        DateOnly inEvaluation = aligned.BacktestBarsY[30].TradingDate.AddDays(1);
        var extended = aligned with
        {
            BacktestBarsY = aligned.BacktestBarsY.Insert(31, aligned.BacktestBarsY[30] with { TradingDate = inEvaluation })
                .Insert(18, aligned.BacktestBarsY[17] with { TradingDate = inFormation }),
            BacktestBarsX = aligned.BacktestBarsX.Insert(31, aligned.BacktestBarsX[30] with
                { TradingDate = inEvaluation, IsObserved = false, RawOpen = null })
                .Insert(18, aligned.BacktestBarsX[17] with { TradingDate = inFormation, IsObserved = false, RawOpen = null }),
        };
        input = input with { Snapshot = input.Snapshot with { Data = extended } };
        PairWalkForwardRun result = await new PairWalkForwardService(new VerifiedFixtureReader(input))
            .RunAsync(Request(71));
        var window = Assert.Single(result.Windows);
        Assert.Equal(1, result.SimulationPasses);
        Assert.Equal(37, result.PairDateVisits);
        Assert.Equal(6, window.Sessions.Length);
        Assert.Equal(7, window.UnionLedger.Length);
        Assert.Contains(new PairWalkForwardMark(inEvaluation, null), window.UnionLedger);
        Assert.DoesNotContain(window.UnionLedger, mark => mark.Date == inFormation);
        Assert.DoesNotContain(result.Aggregate.Equity, mark => mark.Date == inEvaluation);
    }

    [Fact]
    public async Task InsufficientAxisAndExcessCompleteWindowsCannotCreatePartialTraining()
    {
        var shortReader = new VerifiedFixtureReader(Fixture(33));
        var shortRun = await new PairWalkForwardService(shortReader).RunAsync(Request(33));
        Assert.Equal(1, shortReader.Calls);
        Assert.Empty(shortRun.Windows);
        Assert.Equal(3, shortRun.TailOosAvailable);
        Assert.Equal(3, shortRun.TailOosMissing);
        Assert.Equal("NO_COMPLETE_WINDOW", shortRun.Aggregate.UnavailableReason);
        Assert.Equal(0, shortRun.SimulationPasses);

        PairWalkForwardVerifiedInput input = Fixture(43);
        var countReader = new VerifiedFixtureReader(input);
        var excess = await new PairWalkForwardService(countReader).RunAsync(Request(43) with { MaxWindows = 1 });
        Assert.Equal(1, countReader.Calls);
        Assert.Equal("LIMIT_EXCEEDED", excess.Status);
        Assert.Equal("COMPLETE_WINDOWS", excess.Reason);
        Assert.Equal(0, excess.SimulationPasses);
        Assert.Empty(excess.Windows);
    }

    [Fact]
    public async Task DirectionAndDuplicateOrUnprovedAxisFailClosedRatherThanReorder()
    {
        PairWalkForwardVerifiedInput input = Fixture(36);
        var wrongGeneration = input with { Snapshot = input.Snapshot with { GenerationX = default } };
        var duplicateAxis = input with { CommonSessions = input.CommonSessions.SetItem(4, input.CommonSessions[3]) };
        var omitted = input with { CommonSessions = input.CommonSessions.RemoveAt(31) };
        foreach (var wrong in new[] { wrongGeneration, duplicateAxis, omitted })
        {
            var result = await new PairWalkForwardService(new VerifiedFixtureReader(wrong)).RunAsync(Request(36));
            Assert.Equal("DATA_UNAVAILABLE", result.Status);
            Assert.Equal(0, result.SimulationPasses);
        }

        var reversed = Request(36) with { SymbolY = "SYMX", SymbolX = "SYMY" };
        var reverseResult = await new PairWalkForwardService(new VerifiedFixtureReader(input)).RunAsync(reversed);
        Assert.Equal("DATA_UNAVAILABLE", reverseResult.Status);
        Assert.Equal(0, reverseResult.SimulationPasses);
    }

    [Fact]
    public void LedgerUsesFixedCapitalAndUnclampedPeakDrawdownAcrossIndependentFolds()
    {
        DateOnly day = new(2025, 3, 1);
        PairWalkForwardWindow first = Window(day, [20m, -30m]);
        PairWalkForwardWindow second = Window(day.AddDays(2), [-70m, -90m]);
        PairWalkForwardLedger result = PairWalkForwardLedger.Reduce(100m, [first, second]);

        Assert.Equal(-120m, result.NetPnl);
        Assert.Equal(-20m / 120m - 1m, result.SignedMaxDrawdown);
        Assert.True(result.CapitalExhausted);
        Assert.True(result.EquityDeficit);
        Assert.Equal(new[] { 120m, 70m, 0m, -20m }, result.Equity.Select(p => p.AnalysisEquity).ToArray());
        Assert.Equal(new[] { .2m, -.5m, -.7m, -.2m }, result.Equity.Select(p => p.ReturnOnFixedCapital).ToArray());

        PairWalkForwardLedger onlyZero = PairWalkForwardLedger.Reduce(100m, [Window(day, [-100m])]);
        Assert.True(onlyZero.CapitalExhausted);
        Assert.False(onlyZero.EquityDeficit);
        Assert.Equal(-1m, onlyZero.SignedMaxDrawdown);
        Assert.Null(PairWalkForwardLedger.Reduce(100m, [first, Window(day.AddDays(1), [0m])]).NetPnl);
        Assert.Null(PairWalkForwardLedger.Reduce(100m, [first, Window(day.AddDays(2), [null])]).NetPnl);
        var duplicate = first with { UnionLedger = first.UnionLedger.Insert(1, first.UnionLedger[0]) };
        Assert.Null(PairWalkForwardLedger.Reduce(100m, [duplicate]).NetPnl);
        Assert.Equal(PairWalkForwardLedger.ArithmeticOverflow,
            PairWalkForwardLedger.Reduce(decimal.MaxValue, [Window(day, [decimal.MaxValue])]).UnavailableReason);
    }

    private static PairWalkForwardWindow Window(DateOnly start, ImmutableArray<decimal?> values)
    {
        ImmutableArray<DateOnly> axis = Enumerable.Range(0, values.Length).Select(i => start.AddDays(i)).ToImmutableArray();
        return new(0, start.AddDays(-30), start.AddDays(-1), axis[0], axis[^1], axis,
            axis.Select((day, i) => new PairWalkForwardMark(day, values[i])).ToImmutableArray(), null, null);
    }

    internal static PairWalkForwardRequest Request(int calendarDays) => new()
    {
        SymbolY = "SYMY", SymbolX = "SYMX", StartDate = new DateOnly(2025, 1, 2),
        EndDate = new DateOnly(2025, 1, 2).AddDays(calendarDays - 1),
        FormationLookbackDays = 30, TradingPeriodDays = 6, MaxWindows = 3, AllocatedGrossCapital = 20_000m,
        OneWayCostBps = 15.0, AnnualBorrowRatePercent = 3.0, LotSizeYOverride = 1, LotSizeXOverride = 1,
    };

    internal static PairWalkForwardVerifiedInput Fixture(int bars, int? shockAfter = null, int calendarStride = 1)
    {
        AlignedPairData data = PairFsmBacktestAndRiskTests.BuildSyntheticBacktestData(bars, shockAfter);
        DateOnly start = data.BacktestBarsY[0].TradingDate;
        ImmutableArray<DualPriceBar> y = data.BacktestBarsY.Select((bar, i) =>
            bar with { TradingDate = start.AddDays(i * calendarStride) }).ToImmutableArray();
        ImmutableArray<DualPriceBar> x = data.BacktestBarsX.Select((bar, i) =>
            bar with { TradingDate = start.AddDays(i * calendarStride) }).ToImmutableArray();

        var snapshot = new PairTerminalAlignment(data with { BacktestBarsY = y, BacktestBarsX = x },
            new(new string(shockAfter.HasValue ? 'c' : 'a', 64), 17),
            new(new string(shockAfter.HasValue ? 'd' : 'b', 64), 17));
        var terminal = ImmutableArray.CreateBuilder<PairWalkForwardTerminalFact>(bars);
        for (int i = 0; i < bars; i++)
        {
            terminal.Add(new(y[i].TradingDate, Fact(data.SymbolY, snapshot.GenerationY, y[i]),
                Fact(data.SymbolX, snapshot.GenerationX, x[i])));
        }

        return new("isolated-declared-d1-fixture", snapshot, y.Select(bar => bar.TradingDate).ToImmutableArray(),
            terminal.MoveToImmutable());
    }

    private static PairTerminalObservation Fact(string symbol, PairBarFileGeneration generation, DualPriceBar bar) =>
        new(symbol, generation, bar.TradingDate, PairTerminalFillKind.NextOpen, true, bar.RawOpen, bar.SplitFactor, bar.RawDividend);

    internal sealed class VerifiedFixtureReader(PairWalkForwardVerifiedInput? input, Action? afterRead = null) : IPairWalkForwardBoundedReader
    {
        public int Calls { get; private set; }
        public PairWalkForwardAdmission? Last { get; private set; }

        public ValueTask<PairWalkForwardVerifiedInput?> ReadAsync(PairWalkForwardAdmission admission, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            Last = admission;
            if (input is not null && (input.Snapshot.Data.BacktestBarsY.Length > admission.MaximumRowsPerLeg
                || input.Snapshot.Data.BacktestBarsX.Length > admission.MaximumRowsPerLeg))
            {
                throw new InvalidOperationException("Fixture must refuse before returning rows outside the reader bound.");
            }

            afterRead?.Invoke();
            return ValueTask.FromResult(input);
        }
    }
}
