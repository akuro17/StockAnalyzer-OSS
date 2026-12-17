#nullable enable

using System;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairFsmBacktestAndRiskTests
{
    // =========================================================================
    // 1. LotSizingKernel (Spec C.5 + Step-Down + Domain & Overflow Guards)
    // =========================================================================

    [Fact]
    public void LotSizingKernel_SpecC5Example_FailsAt5PercentWithoutStepDown_PassesAt20Percent_AndRescuesWithStepDown()
    {
        // Spec C.5: priceY = 3000, priceX = 1200, beta = 0.80, alloc = 1,800,000, lot = 100
        // Independent nearest-lot rounding gives 300 / 700 shares -> ratio = 840000/900000 = 0.933333..., err = 16.6667%
        LotSizingResult failedNoStepDown = LotSizingKernel.Compute(
            priceY: 3000m,
            priceX: 1200m,
            hedgeRatio: 0.80,
            allocatedGrossCapital: 1_800_000m,
            lotSizeY: 100,
            lotSizeX: 100,
            maxLotErrorRatio: 0.05,
            maxStepDownSteps: 0);

        Assert.False(failedNoStepDown.PassedRoundingCheck);
        Assert.Equal(300, failedNoStepDown.SharesY);
        Assert.Equal(700, failedNoStepDown.SharesX);
        Assert.Equal(900_000m, failedNoStepDown.NotionalY.Value);
        Assert.Equal(840_000m, failedNoStepDown.NotionalX.Value);
        Assert.Equal(60_000m, failedNoStepDown.NetNotional.Value);
        Assert.Equal(0, failedNoStepDown.StepDownCount);
        Assert.True(failedNoStepDown.RoundingTrackingErrorRatio.HasValue);
        Assert.Equal(1.0 / 6.0, failedNoStepDown.RoundingTrackingErrorRatio.Value!.Value, 10);
        Assert.Equal(LotSizingKernel.LotRoundingErrorExceededReason, failedNoStepDown.RoundingTrackingErrorRatio.Reason);

        // With 20% tolerance, initial rounding passes at StepDownCount == 0.
        LotSizingResult passedAt20Percent = LotSizingKernel.Compute(
            priceY: 3000m,
            priceX: 1200m,
            hedgeRatio: 0.80,
            allocatedGrossCapital: 1_800_000m,
            lotSizeY: 100,
            lotSizeX: 100,
            maxLotErrorRatio: 0.20,
            maxStepDownSteps: 0);

        Assert.True(passedAt20Percent.PassedRoundingCheck);
        Assert.Equal(300, passedAt20Percent.SharesY);
        Assert.Equal(700, passedAt20Percent.SharesX);
        Assert.Equal(0, passedAt20Percent.StepDownCount);

        // With 5% tolerance and step-down enabled, step 1 (200 / 400 shares) achieves exact 0% tracking error.
        LotSizingResult rescuedByStepDown = LotSizingKernel.Compute(
            priceY: 3000m,
            priceX: 1200m,
            hedgeRatio: 0.80,
            allocatedGrossCapital: 1_800_000m,
            lotSizeY: 100,
            lotSizeX: 100,
            maxLotErrorRatio: 0.05,
            maxStepDownSteps: 10);

        Assert.True(rescuedByStepDown.PassedRoundingCheck);
        Assert.Equal(1, rescuedByStepDown.StepDownCount);
        Assert.Equal(200, rescuedByStepDown.SharesY);
        Assert.Equal(400, rescuedByStepDown.SharesX);
        Assert.Equal(600_000m, rescuedByStepDown.NotionalY.Value);
        Assert.Equal(480_000m, rescuedByStepDown.NotionalX.Value);
        Assert.Equal(120_000m, rescuedByStepDown.NetNotional.Value);
        Assert.Equal(0.0, rescuedByStepDown.RoundingTrackingErrorRatio.Value!.Value, 12);
    }

    [Fact]
    public void LotSizingKernel_ReturnsUnassessedForOutOfDomainAndOverflowInputs()
    {
        LotSizingResult badPrice = LotSizingKernel.Compute(0m, 100m, 1.0, 100_000m);
        Assert.False(badPrice.PassedRoundingCheck);
        Assert.Equal(HonestValueStatus.Unassessed, badPrice.RoundingTrackingErrorRatio.Status);
        Assert.Equal(LotSizingKernel.NonPositivePriceReason, badPrice.RoundingTrackingErrorRatio.Reason);

        LotSizingResult badBeta = LotSizingKernel.Compute(100m, 100m, double.NaN, 100_000m);
        Assert.False(badBeta.PassedRoundingCheck);
        Assert.Equal(HonestValueStatus.Unassessed, badBeta.RoundingTrackingErrorRatio.Status);
        Assert.Equal(LotSizingKernel.InvalidHedgeRatioReason, badBeta.RoundingTrackingErrorRatio.Reason);

        LotSizingResult extremeBeta = LotSizingKernel.Compute(100m, 100m, 1e30, 100_000m);
        Assert.False(extremeBeta.PassedRoundingCheck);
        Assert.Equal(HonestValueStatus.Unassessed, extremeBeta.RoundingTrackingErrorRatio.Status);
        Assert.Equal(LotSizingKernel.InvalidHedgeRatioReason, extremeBeta.RoundingTrackingErrorRatio.Reason);

        LotSizingResult overflowCap = LotSizingKernel.Compute(0.0001m, 0.0001m, 1.0, decimal.MaxValue);
        Assert.False(overflowCap.PassedRoundingCheck);
        Assert.Equal(HonestValueStatus.Unassessed, overflowCap.RoundingTrackingErrorRatio.Status);
        Assert.Equal(LotSizingKernel.NumericOverflowReason, overflowCap.RoundingTrackingErrorRatio.Reason);

        LotSizingResult insufficientCap = LotSizingKernel.Compute(5000m, 5000m, 1.0, 100_000m, lotSizeY: 100, lotSizeX: 100);
        Assert.False(insufficientCap.PassedRoundingCheck);
        Assert.Equal(HonestValueStatus.Unassessed, insufficientCap.RoundingTrackingErrorRatio.Status);
        Assert.Equal(LotSizingKernel.InsufficientCapitalReason, insufficientCap.RoundingTrackingErrorRatio.Reason);

        Assert.Equal(100, LotSizingKernel.ResolveLotSize(null, "JPX_TSE"));
        Assert.Equal(1, LotSizingKernel.ResolveLotSize(null, "US"));
    }

    // =========================================================================
    // 2. PairStateMachine Priority Hierarchy & T-NORM-04 & T-BND-03 & M6
    // =========================================================================

    [Fact]
    public void PairStateMachine_T_NORM_04_RegimeBrokenDominatesPendingExitAndEscalatesPriority()
    {
        PairRuntimeOrthogonalState openWithMeanRevExit = new(
            PositionSide: PairPositionSide.LongYShortX,
            EntryDate: new DateOnly(2025, 1, 10),
            HoldingTradingDays: 5,
            CooldownRemainingDays: 0,
            PendingExitPriority: PairPendingExitPriority.MeanReversionExit,
            EntryHedgeRatio: 1.0,
            SharesY: 100,
            SharesX: 100,
            CumulativeBorrowCost: 0m,
            CumulativeNetDividends: 0m);

        PairFsmEvaluationInput input = CreateFsmInput(
            zScore: 0.0,
            isRegimeBroken: true,
            currentState: openWithMeanRevExit);

        PairFsmTransition transition = PairStateMachine.Evaluate(input);

        Assert.Equal(PairFsmState.RegimeBroken, transition.State);
        Assert.Equal(PairFsmAction.HaltRegimeBreak, transition.Action);
        Assert.Equal(PairPendingExitPriority.RegimeBreakExit, transition.EffectiveExitPriority);
        Assert.Equal(PairPendingExitPriority.RegimeBreakExit, transition.NextState.PendingExitPriority);
        Assert.Equal(6, transition.NextState.HoldingTradingDays);
        Assert.Contains(PairStateMachine.RegimeBrokenReason, transition.ReasonCodes);
    }

    [Fact]
    public void PairStateMachine_M6_UnassessedZScoreDoesNotBlockOpenPendingExitOrRegimeBroken()
    {
        PairRuntimeOrthogonalState openWithPendingExit = new(
            PositionSide: PairPositionSide.LongYShortX,
            EntryDate: new DateOnly(2025, 1, 10),
            HoldingTradingDays: 4,
            CooldownRemainingDays: 0,
            PendingExitPriority: PairPendingExitPriority.StopLossExit,
            EntryHedgeRatio: 1.0,
            SharesY: 100,
            SharesX: 100,
            CumulativeBorrowCost: 0m,
            CumulativeNetDividends: 0m);

        // Open + PendingExit + Unassessed Z-score MUST still execute pending exit.
        PairFsmEvaluationInput pendingUnassessed = new(
            TradingDate: new DateOnly(2025, 2, 3),
            IsStrategyEnabled: true,
            HasSufficientData: false,
            HasDataFault: false,
            IsRegimeBroken: false,
            BothLegsTradableNextOpen: true,
            PassedLotSizing: true,
            ZScore: HonestValue<double?>.Unassessed("ZERO_STDDEV_GUARD"),
            EntryZ: 2.0,
            ExitZ: 0.5,
            StopZ: 3.5,
            BiasZ: 1.0,
            MaxHoldingTradingDays: 40,
            CooldownTradingDays: 5,
            CurrentState: openWithPendingExit);

        PairFsmTransition exitTransition = PairStateMachine.Evaluate(pendingUnassessed);
        Assert.Equal(PairFsmState.PendingExit, exitTransition.State);
        Assert.Equal(PairFsmAction.ExecutePendingExit, exitTransition.Action);
        Assert.Equal(PairPendingExitPriority.StopLossExit, exitTransition.EffectiveExitPriority);
        Assert.Equal(5, exitTransition.NextState.HoldingTradingDays);

        // Open + RegimeBroken + Unassessed Z-score MUST still halt regime break and escalate exit.
        PairFsmEvaluationInput regimeUnassessed = pendingUnassessed with
        {
            IsRegimeBroken = true,
            CurrentState = openWithPendingExit with { PendingExitPriority = PairPendingExitPriority.None },
        };

        PairFsmTransition regimeTransition = PairStateMachine.Evaluate(regimeUnassessed);
        Assert.Equal(PairFsmState.RegimeBroken, regimeTransition.State);
        Assert.Equal(PairFsmAction.HaltRegimeBreak, regimeTransition.Action);
        Assert.Equal(PairPendingExitPriority.RegimeBreakExit, regimeTransition.EffectiveExitPriority);
    }

    [Fact]
    public void PairStateMachine_PendingExitEscalatesMonotonicallyAndNeverDowngrades()
    {
        PairRuntimeOrthogonalState openWithStopLoss = new(
            PositionSide: PairPositionSide.LongYShortX,
            EntryDate: new DateOnly(2025, 1, 10),
            HoldingTradingDays: 3,
            CooldownRemainingDays: 0,
            PendingExitPriority: PairPendingExitPriority.StopLossExit,
            EntryHedgeRatio: 1.0,
            SharesY: 100,
            SharesX: 100,
            CumulativeBorrowCost: 0m,
            CumulativeNetDividends: 0m);

        // Even if Z-score reverts to 0.0 (MeanReversion), priority stays at StopLossExit (never downgrades).
        PairFsmTransition deferred = PairStateMachine.Evaluate(CreateFsmInput(
            zScore: 0.0,
            bothLegsTradableNextOpen: false,
            currentState: openWithStopLoss));

        Assert.Equal(PairFsmState.PendingExit, deferred.State);
        Assert.Equal(PairFsmAction.HoldPosition, deferred.Action);
        Assert.Equal(PairPendingExitPriority.StopLossExit, deferred.EffectiveExitPriority);

        // DataFault escalates StopLossExit -> DataFaultEmergencyExit.
        PairFsmTransition escalated = PairStateMachine.Evaluate(CreateFsmInput(
            zScore: 0.0,
            hasDataFault: true,
            bothLegsTradableNextOpen: false,
            currentState: deferred.NextState));

        Assert.Equal(PairFsmState.PendingExit, escalated.State);
        Assert.Equal(PairFsmAction.EscalatePendingExit, escalated.Action);
        Assert.Equal(PairPendingExitPriority.DataFaultEmergencyExit, escalated.EffectiveExitPriority);
    }

    [Theory]
    [InlineData(-3.5)]
    [InlineData(-4.25)]
    [InlineData(3.5)]
    [InlineData(5.0)]
    public void PairStateMachine_T_BND_03_BlocksNewEntryWhenAbsZScoreAtOrBeyondStopBound(double extremeZ)
    {
        PairFsmTransition transition = PairStateMachine.Evaluate(CreateFsmInput(
            zScore: extremeZ,
            currentState: PairRuntimeOrthogonalState.Initial));

        Assert.Equal(PairFsmState.BiasedWatch, transition.State);
        Assert.Equal(PairFsmAction.None, transition.Action);
        Assert.Contains(PairStateMachine.EntryBlockedBeyondStopBoundReason, transition.ReasonCodes);
    }

    [Fact]
    public void PairStateMachine_SchedulesBoundedEntriesAndRespectsCooldownAndDisabled()
    {
        PairFsmTransition longEntry = PairStateMachine.Evaluate(CreateFsmInput(
            zScore: -2.5,
            currentState: PairRuntimeOrthogonalState.Initial));
        Assert.Equal(PairFsmState.BiasedWatch, longEntry.State);
        Assert.Equal(PairFsmAction.ScheduleLongSpreadEntry, longEntry.Action);

        PairFsmTransition shortEntry = PairStateMachine.Evaluate(CreateFsmInput(
            zScore: 2.5,
            currentState: PairRuntimeOrthogonalState.Initial));
        Assert.Equal(PairFsmState.BiasedWatch, shortEntry.State);
        Assert.Equal(PairFsmAction.ScheduleShortSpreadEntry, shortEntry.Action);

        // Cooldown blocks entry and decrements remaining days.
        PairRuntimeOrthogonalState cooldownState = PairStateMachine.ApplyExitFill(cooldownTradingDays: 2);
        PairFsmTransition cd1 = PairStateMachine.Evaluate(CreateFsmInput(zScore: -2.5, currentState: cooldownState));
        Assert.Equal(PairFsmState.Cooldown, cd1.State);
        Assert.Equal(PairFsmAction.EnterCooldown, cd1.Action);
        Assert.Equal(1, cd1.NextState.CooldownRemainingDays);

        // Disabled short-circuits everything.
        PairFsmTransition disabled = PairStateMachine.Evaluate(CreateFsmInput(
            zScore: -2.5,
            isStrategyEnabled: false,
            hasDataFault: true,
            isRegimeBroken: true,
            currentState: PairRuntimeOrthogonalState.Initial));
        Assert.Equal(PairFsmState.Disabled, disabled.State);
        Assert.Equal(PairFsmAction.None, disabled.Action);
    }

    // =========================================================================
    // 3. T-BND-04 Sortino Rollinger-Hoffman Full-N Denominator
    // =========================================================================

    [Fact]
    public void PairBacktestEngine_T_BND_04_SortinoUsesFullObservationCountDenominator()
    {
        // 9 positive (+0.01) and 1 negative (-0.02) daily returns, MAR = 0.0
        // Verified in Python 3:
        // mean = 0.007, TDD(full N=10) = sqrt(0.0004 / 10) = 0.006324555320336759
        // Sortino(full N=10) = (0.007 / TDD) * sqrt(252) = 17.569860557215585
        double[] returns = { 0.01, 0.01, 0.01, 0.01, 0.01, 0.01, 0.01, 0.01, 0.01, -0.02 };

        HonestValue<double?> sortino = PairBacktestEngine.ComputeSortinoRatio(returns, dailyMar: 0.0);

        Assert.Equal(HonestValueStatus.Calculated, sortino.Status);
        Assert.True(sortino.HasValue);
        Assert.Equal(17.569860557215585, sortino.Value!.Value, 9);

        // All non-negative returns -> Unassessed("ZERO_DOWNSIDE_DEVIATION")
        double[] allPositive = { 0.01, 0.02, 0.015, 0.005 };
        HonestValue<double?> noDownside = PairBacktestEngine.ComputeSortinoRatio(allPositive, dailyMar: 0.0);
        Assert.Equal(HonestValueStatus.Unassessed, noDownside.Status);
        Assert.Equal(PairBacktestEngine.ZeroDownsideDeviationReason, noDownside.Reason);
    }

    // =========================================================================
    // 4. T-BT-01 & T-LEAK-02: 4-Leg Cost, Borrow, Ex-Div Timing, Turnover, MDD, Determinism
    // =========================================================================

    [Fact]
    public void PairBacktestEngine_T_BT_01_And_T_LEAK_02_ComputesExactDecimalAccountingAndNextBarOpenExecution()
    {
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 50);
        PairBacktestRequest request = new(
            SymbolY: "SYMY",
            SymbolX: "SYMX",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: 30,
            TradingPeriodDays: 20,
            ZScoreWindow: 20,
            EntryZ: 2.0,
            ExitZ: 0.5,
            StopZ: 3.5,
            BiasZ: 1.0,
            CooldownTradingDays: 5,
            MaxHoldingTradingDays: 40,
            AllocatedGrossCapital: 20_000m,
            CapitalBaseMode: PairCapitalBaseMode.GrossNotional,
            RiskFreeRateAnnualPercent: 0.0,
            OneWayCostBps: 15.0,
            AnnualBorrowRatePercent: 3.0,
            LotSizeYOverride: 1,
            LotSizeXOverride: 1,
            IncludeDelayedCloseRobustnessTest: true);

        PairBacktestResponse result = PairBacktestEngine.Run(request, data);
        PairBacktestResponse secondRun = PairBacktestEngine.Run(request, data);

        // Bit-exact determinism across consecutive runs.
        Assert.Equal(result.NetTotalPnl, secondRun.NetTotalPnl);
        Assert.Equal(result.NetSharpeRatio, secondRun.NetSharpeRatio);
        Assert.Equal(result.MaxDrawdownRatio, secondRun.MaxDrawdownRatio);
        Assert.Equal(result.AnnualizedTurnover, secondRun.AnnualizedTurnover);

        Assert.Equal(1, result.TotalTrades);
        Assert.Single(result.Trades);
        PairTradeRecord trade = result.Trades[0];

        // Entry signaled at bar 32 close -> executed at bar 33 RawOpen (100, 100)
        // Ex-dividend on bar 34 (held across bar 33 close): Y=+2.0, X=+0.5 -> NetDividends = 150m
        // Exit signaled at bar 34 close -> executed at bar 35 RawOpen (110, 105)
        Assert.Equal(PairPositionSide.LongYShortX, trade.Side);
        Assert.Equal(data.BacktestBarsY[33].TradingDate, trade.EntryDate);
        Assert.Equal(data.BacktestBarsY[35].TradingDate, trade.ExitDate);
        Assert.Equal(2, trade.HoldingTradingDays);
        Assert.Equal(100, trade.SharesY);
        Assert.Equal(100, trade.SharesX);
        Assert.Equal(100m, trade.EntryPriceY);
        Assert.Equal(100m, trade.EntryPriceX);
        Assert.Equal(110m, trade.ExitPriceY);
        Assert.Equal(105m, trade.ExitPriceX);

        // Exact accounting verified in Python 3 (M1: multiply before /252):
        // Price PnL = 500m, NetDividends = 150m, GrossPnl = 650m
        // 4-leg tx cost = (20000 + 21500) * 0.0015 = 62.25m
        // Borrow cost (bar 33 & bar 34) = 2 * (10000 * 0.03 / 252)
        decimal expectedBorrow = 2m * (10_000m * 0.03m / 252m);
        decimal expectedNetPnl = 650m - 62.25m - expectedBorrow;

        Assert.Equal(150m, trade.NetDividends);
        Assert.Equal(650m, trade.GrossPnl);
        Assert.Equal(62.25m, trade.TransactionCosts);
        Assert.Equal(expectedBorrow, trade.BorrowCosts);
        Assert.Equal(expectedNetPnl, trade.NetPnl);
        Assert.Equal(PairStateMachine.MeanReversionExitTriggeredReason, trade.ExitReason);

        Assert.Equal(650m, result.GrossTotalPnl.Value);
        Assert.Equal(expectedNetPnl, result.NetTotalPnl.Value);
        Assert.Equal(HonestValueStatus.Unassessed, result.ProfitFactor.Status);
        Assert.Equal(PairBacktestEngine.NoLosingTradesReason, result.ProfitFactor.Reason);

        // M4: One-way annualized turnover = (41500 / 20000) * (252 / (2 * 20)) = 13.0725
        Assert.Equal(13.0725, result.AnnualizedTurnover.Value!.Value, 10);

        // M5: MaxDrawdownRatio <= 0, verified in Python 3: E35 / E34 - 1 = -0.015883738930
        Assert.True(result.MaxDrawdownRatio.Value!.Value <= 0.0);
        Assert.Equal(-0.015883738930, result.MaxDrawdownRatio.Value!.Value, 9);

        // S5: Spec F.1 mandatory warnings
        Assert.Contains(PairBacktestEngine.ShortConstraintAssumedAvailableWarning, result.Warnings);
        Assert.Contains(PairBacktestEngine.SurvivorshipBiasUnmitigatedWarning, result.Warnings);

        // T-LEAK-02: Delayed-close robustness test uses RawClose and differs from RawOpen execution.
        Assert.Equal(HonestValueStatus.Calculated, result.DelayedCloseNetReturnRatio.Status);
        Assert.NotEqual(result.NetReturnRatio.Value!.Value, result.DelayedCloseNetReturnRatio.Value!.Value);

        // 3x3 CostSensitivityGrid: 9 cells, higher costs strictly lower NetTotalPnl.
        Assert.Equal(9, result.CostSensitivityGrid.Length);
        decimal lowestCostPnl = result.CostSensitivityGrid[0].NetTotalPnl.Value!.Value;
        decimal highestCostPnl = result.CostSensitivityGrid[8].NetTotalPnl.Value!.Value;
        Assert.True(lowestCostPnl > highestCostPnl);
    }

    [Fact]
    public void TerminalProofExecutesOnlyTheEarlierCloseOrder()
    {
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 36);
        DateOnly friday = new(2025, 2, 7);
        DateOnly monday = new(2025, 2, 10);
        data = data with
        {
            BacktestBarsY = data.BacktestBarsY.SetItem(34, data.BacktestBarsY[34] with { TradingDate = friday })
                .SetItem(35, data.BacktestBarsY[35] with { TradingDate = monday }),
            BacktestBarsX = data.BacktestBarsX.SetItem(34, data.BacktestBarsX[34] with { TradingDate = friday })
                .SetItem(35, data.BacktestBarsX[35] with { TradingDate = monday }),
        };
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);
        PairTerminalExecutionScope scope = BuildTerminalFixtureScope(data, 35, PairTerminalFillKind.NextOpen);
        PairTerminalRunResult result = PairBacktestEngine.RunWithRegisteredTerminalEvidence(request, scope);

        PairTradeRecord trade = Assert.Single(result.ClosedTrades);
        var fill = Assert.IsType<PairProvenTerminalFill>(result.TerminalFill);
        Assert.Equal(friday, fill.ScheduledAtClose);
        Assert.Equal(friday, result.EvaluatedThrough);
        Assert.Equal(monday, fill.ExecutedOn);
        Assert.Equal(monday, trade.ExitDate);
        Assert.Equal("fixture-calendar-v1", fill.PlanRevision);
        Assert.Equal(PairTerminalFillKind.NextOpen, fill.FillKind);
        Assert.Equal(110m, trade.ExitPriceY);
        Assert.Equal(105m, trade.ExitPriceX);
        Assert.Equal(0m, result.PrefixRealizedNetPnl.Value);
        Assert.Equal(650m, fill.GrossRealizedIncrement);
        Assert.Equal(650m - 62.25m - 2m * (300m / 252m), fill.NetRealizedIncrement);
        Assert.Equal(fill.NetRealizedIncrement, trade.NetPnl);
        Assert.Null(result.UnresolvedInventory);
    }

    [Fact]
    public void RegisteredDelayedCloseUsesCloseRatherThanOpenWhenExplicitlyEnabled()
    {
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 36);
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0) with
        {
            IncludeDelayedCloseRobustnessTest = true,
        };
        PairTerminalExecutionScope scope = BuildTerminalFixtureScope(data, 35, PairTerminalFillKind.DelayedClose);
        var result = PairBacktestEngine.RunWithRegisteredTerminalEvidence(request, scope);
        PairTradeRecord trade = Assert.Single(result.ClosedTrades);
        Assert.Equal(PairTerminalFillKind.DelayedClose, result.TerminalFill!.FillKind);
        Assert.Equal(106m, trade.ExitPriceY);
        Assert.Equal(104m, trade.ExitPriceX);
    }

    [Fact]
    public void RegisteredEarlierPendingOrderKeepsOriginalCloseAcrossGapAndPriorityChange()
    {
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 37, nullOpenXAtIndex: 35);
        data = data with
        {
            BacktestBarsX = data.BacktestBarsX.SetItem(35, data.BacktestBarsX[35] with { RawClose = 0m }),
        };
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);
        PairTerminalExecutionScope scope = BuildTerminalFixtureScope(data, 36, PairTerminalFillKind.NextOpen);
        PairTerminalRunResult result = PairBacktestEngine.RunWithRegisteredTerminalEvidence(request, scope);
        var fill = Assert.IsType<PairProvenTerminalFill>(result.TerminalFill);
        Assert.Equal(data.BacktestBarsY[34].TradingDate, fill.ScheduledAtClose);
        Assert.Equal(data.BacktestBarsY[36].TradingDate, fill.ExecutedOn);
        Assert.Single(result.ClosedTrades);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public void RegisteredTerminalDoesNotTreatMissingClosesOrAnInheritedEmergencyAsAReservation(
        bool invalidObservedCloses, bool laterObservedClose, bool onlyYObserved)
    {
        const int faultIndex = 34;
        int terminalIndex = laterObservedClose ? 36 : 35;
        AlignedPairData data = BuildSyntheticBacktestData(
            totalBars: terminalIndex + 1,
            nullOpenYAtIndex: laterObservedClose ? 35 : null,
            nullOpenXAtIndex: laterObservedClose ? 35 : null);
        data = data with
        {
            BacktestBarsY = data.BacktestBarsY.SetItem(faultIndex, data.BacktestBarsY[faultIndex] with
            {
                RawClose = invalidObservedCloses ? 0m : 108m,
                IsObserved = invalidObservedCloses || onlyYObserved,
                RawDividend = 0m,
            }),
            BacktestBarsX = data.BacktestBarsX.SetItem(faultIndex, data.BacktestBarsX[faultIndex] with
            {
                RawClose = invalidObservedCloses ? 0m : 100m,
                IsObserved = invalidObservedCloses,
                RawDividend = 0m,
            }),
        };
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);
        PairTerminalRunResult result = PairBacktestEngine.RunWithRegisteredTerminalEvidence(request,
            BuildTerminalFixtureScope(data, terminalIndex, PairTerminalFillKind.NextOpen));

        Assert.Empty(result.ClosedTrades);
        Assert.Null(result.TerminalFill);
        Assert.Equal(0m, result.PrefixRealizedGrossPnl.Value);
        Assert.Equal(0m, result.PrefixRealizedNetPnl.Value);
        Assert.Equal(data.BacktestBarsY[terminalIndex - 1].TradingDate, result.EvaluatedThrough);
        var inventory = Assert.IsType<PairUnresolvedTerminalInventory>(result.UnresolvedInventory);
        Assert.Equal(PairPositionSide.LongYShortX, inventory.Side);
        Assert.True(inventory.HasPendingExit);

        PairTradeRecord ordinaryExit = Assert.Single(PairBacktestEngine.Run(request, data).Trades);
        Assert.Equal(data.BacktestBarsY[terminalIndex].TradingDate, ordinaryExit.ExitDate);
        Assert.Equal(PairStateMachine.DataFaultEmergencyExitReason, ordinaryExit.ExitReason);
    }

    [Fact]
    public void RegisteredOpenCanApplyAnAttestedTerminalSplitAndDividendBeforeCashSettlement()
    {
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 36);
        data = data with
        {
            BacktestBarsY = data.BacktestBarsY.SetItem(35, data.BacktestBarsY[35] with
            {
                SplitFactor = 2m, RawOpen = 55m, RawClose = 53m, RawDividend = 1m,
            }),
        };
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);
        PairTerminalExecutionScope scope = BuildTerminalFixtureScope(data, 35, PairTerminalFillKind.NextOpen);
        PairTerminalRunResult result = PairBacktestEngine.RunWithRegisteredTerminalEvidence(request, scope);
        PairTradeRecord trade = Assert.Single(result.ClosedTrades);
        Assert.Equal(200, trade.SharesY);
        Assert.Equal(55m, trade.ExitPriceY);
        Assert.Equal(350m, trade.NetDividends);
        Assert.Equal(850m, result.TerminalFill!.GrossRealizedIncrement);
    }

    [Theory]
    [InlineData("unregistered")]
    [InlineData("unobserved-proof")]
    [InlineData("wrong-symbol")]
    [InlineData("wrong-generation")]
    [InlineData("wrong-date")]
    [InlineData("mixed-kind")]
    [InlineData("wrong-calendar")]
    [InlineData("wrong-snapshot")]
    [InlineData("different-price")]
    [InlineData("wrong-actions")]
    [InlineData("duplicate-registration")]
    [InlineData("missing-terminal-row")]
    [InlineData("missing-open")]
    [InlineData("unobserved-row")]
    [InlineData("zero-open")]
    [InlineData("same-day-order-only")]
    [InlineData("scheduled-close-not-in-plan")]
    [InlineData("delayed-mode-disabled")]
    [InlineData("delayed-fractional-without-observed-open")]
    public void TerminalExecutionRefusesAnyUnprovenNecessaryCondition(string failure)
    {
        int terminalIndex = failure == "same-day-order-only" ? 34 : 35;
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 38);
        DualPriceBar legY = data.BacktestBarsY[terminalIndex];
        DualPriceBar legX = data.BacktestBarsX[terminalIndex];
        DateOnly final = legY.TradingDate;
        PairTerminalFillKind kind = failure.StartsWith("delayed-", StringComparison.Ordinal)
            ? PairTerminalFillKind.DelayedClose : PairTerminalFillKind.NextOpen;
        if (failure is "missing-open" or "zero-open" or "unobserved-row" or "delayed-fractional-without-observed-open")
        {
            legY = legY with
            {
                RawOpen = failure == "zero-open" ? 0m : failure == "unobserved-row" ? 110m : null,
                IsObserved = failure != "unobserved-row",
                SplitFactor = failure == "delayed-fractional-without-observed-open" ? 0.333m : 1m,
            };
            data = data with { BacktestBarsY = data.BacktestBarsY.SetItem(terminalIndex, legY) };
        }

        if (failure == "missing-terminal-row")
        {
            data = data with
            {
                BacktestBarsY = data.BacktestBarsY.RemoveAt(terminalIndex),
                BacktestBarsX = data.BacktestBarsX.RemoveAt(terminalIndex),
            };
        }

        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0) with
        {
            IncludeDelayedCloseRobustnessTest = failure == "delayed-fractional-without-observed-open",
        };
        var snapshot = new PairTerminalAlignment(data, new(new string('a', 64), 17), new(new string('b', 64), 17));
        var sessions = ImmutableArray.CreateBuilder<DateOnly>();
        for (int i = 30; i < terminalIndex; i++)
        {
            if (failure != "scheduled-close-not-in-plan" || i != 34)
            {
                sessions.Add(data.BacktestBarsY[i].TradingDate);
            }
        }

        sessions.Add(final);
        var plan = new PairTerminalSessionPlan("fixture-v1", sessions.ToImmutable(), final);
        PairTerminalObservation y = ObserveTerminalFixture(snapshot.Data.SymbolY, snapshot.GenerationY, legY, kind);
        PairTerminalObservation x = ObserveTerminalFixture(snapshot.Data.SymbolX, snapshot.GenerationX, legX, kind);
        var registration = new PairTerminalRegistration(snapshot, plan, y, x);
        registration = failure switch
        {
            "unobserved-proof" => registration with { LegX = x with { ActuallyObserved = false } },
            "wrong-symbol" => registration with { LegX = x with { Symbol = y.Symbol } },
            "wrong-generation" => registration with { LegX = x with { Generation = new(new string('c', 64), 17) } },
            "wrong-date" => registration with { LegX = x with { Date = data.BacktestBarsX[34].TradingDate } },
            "mixed-kind" => registration with { LegX = x with { Kind = PairTerminalFillKind.DelayedClose } },
            "wrong-calendar" => registration with { Plan = new("fixture-wrong", plan.Sessions, final) },
            "wrong-snapshot" => registration with { Snapshot = snapshot with { } },
            "different-price" => registration with { LegX = x with { Price = 99m } },
            "wrong-actions" => registration with { LegX = x with { Dividend = 1m } },
            _ => registration,
        };
        ImmutableArray<PairTerminalRegistration> registered = failure switch
        {
            "unregistered" => [],
            "duplicate-registration" => [registration, registration],
            _ => [registration],
        };
        var result = PairBacktestEngine.RunWithRegisteredTerminalEvidence(request,
            new(snapshot, plan, new(registered), kind));
        Assert.Null(result.TerminalFill);
        Assert.Empty(result.ClosedTrades);
        Assert.NotNull(result.UnresolvedInventory);
        Assert.Equal(final, result.DeclaredTerminalDate);
        Assert.True(result.EvaluatedThrough < final);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void TerminalProofRequiresAnUnambiguousTerminalRowForBothLegs(bool duplicateY, bool duplicateX)
    {
        const int terminalIndex = 35;
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 37, appendFutureShockAfterIndex: terminalIndex);
        DateOnly terminal = data.BacktestBarsY[terminalIndex].TradingDate;
        data = data with
        {
            BacktestBarsY = duplicateY ? data.BacktestBarsY.SetItem(36, data.BacktestBarsY[36] with { TradingDate = terminal })
                : data.BacktestBarsY,
            BacktestBarsX = duplicateX ? data.BacktestBarsX.SetItem(36, data.BacktestBarsX[36] with { TradingDate = terminal })
                : data.BacktestBarsX,
        };
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);
        PairTerminalRunResult result = PairBacktestEngine.RunWithRegisteredTerminalEvidence(request,
            BuildTerminalFixtureScope(data, terminalIndex, PairTerminalFillKind.NextOpen));

        if (duplicateY || duplicateX)
        {
            Assert.Empty(result.ClosedTrades);
            Assert.Null(result.TerminalFill);
            Assert.NotNull(result.UnresolvedInventory);
            Assert.Equal(data.BacktestBarsY[34].TradingDate, result.EvaluatedThrough);
        }
        else
        {
            Assert.Equal(110m, Assert.Single(result.ClosedTrades).ExitPriceY);
            Assert.Equal(terminal, result.TerminalFill!.ExecutedOn);
            Assert.Null(result.UnresolvedInventory);
        }
    }

    [Fact]
    public void DeclaredTerminalCalendarRejectsDuplicatesAndMismatchedLastSession()
    {
        DateOnly first = new(2025, 2, 7);
        DateOnly last = new(2025, 2, 10);
        Assert.Throws<ArgumentException>(() => new PairTerminalSessionPlan("fixture", [first, first, last], last));
        Assert.Throws<ArgumentException>(() => new PairTerminalSessionPlan("fixture", [last, first], first));
        Assert.Throws<ArgumentException>(() => new PairTerminalSessionPlan("fixture", [first], last));
    }

    private static PairTerminalExecutionScope BuildTerminalFixtureScope(
        AlignedPairData data, int terminalIndex, PairTerminalFillKind kind)
    {
        var snapshot = new PairTerminalAlignment(data, new(new string('a', 64), 17), new(new string('b', 64), 17));
        var sessions = ImmutableArray.CreateBuilder<DateOnly>(terminalIndex - 29);
        for (int i = 30; i <= terminalIndex; i++)
        {
            sessions.Add(data.BacktestBarsY[i].TradingDate);
        }

        var plan = new PairTerminalSessionPlan("fixture-calendar-v1", sessions.MoveToImmutable(),
            data.BacktestBarsY[terminalIndex].TradingDate);
        var registered = new PairTerminalRegistration(snapshot, plan,
            ObserveTerminalFixture(data.SymbolY, snapshot.GenerationY, data.BacktestBarsY[terminalIndex], kind),
            ObserveTerminalFixture(data.SymbolX, snapshot.GenerationX, data.BacktestBarsX[terminalIndex], kind));
        return new(snapshot, plan, new([registered]), kind);
    }

    private static PairTerminalObservation ObserveTerminalFixture(string symbol, PairBarFileGeneration generation,
        DualPriceBar bar, PairTerminalFillKind kind) =>
        new(symbol, generation, bar.TradingDate, kind, true,
            kind == PairTerminalFillKind.NextOpen ? bar.RawOpen : bar.RawClose, bar.SplitFactor, bar.RawDividend);

    [Fact]
    public void UnprovenTerminalWithNoPriorExitMustNotForceACompletedTrade()
    {
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 50);
        DateOnly terminal = data.BacktestBarsY[34].TradingDate;
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0) with
        {
            EndDate = terminal,
        };

        PairBacktestResponse legacy = PairBacktestEngine.Run(request, data);
        Assert.Equal(PairBacktestEngine.EndOfBacktestForcedCloseReason, Assert.Single(legacy.Trades).ExitReason);

        PairTerminalRunResult result = PairBacktestEngine.RunWithoutProvenTerminalFill(request, data, terminal);
        Assert.Equal(terminal, result.DeclaredTerminalDate);
        Assert.Equal(data.BacktestBarsY[33].TradingDate, result.EvaluatedThrough);
        Assert.Empty(result.ClosedTrades);
        Assert.Equal(0m, result.PrefixRealizedGrossPnl.Value);
        Assert.Equal(0m, result.PrefixRealizedNetPnl.Value);

        var inventory = Assert.IsType<PairUnresolvedTerminalInventory>(result.UnresolvedInventory);
        Assert.Equal(PairPositionSide.LongYShortX, inventory.Side);
        Assert.Equal(100, inventory.SharesY);
        Assert.Equal(100, inventory.SharesX);
        Assert.False(inventory.HasPendingExit);
        Assert.Equal(result.EvaluatedThrough, inventory.LastValuationDateY);
        Assert.Equal(result.EvaluatedThrough, inventory.LastValuationDateX);
        Assert.Equal(0m, inventory.AccruedNetDividends); // Declared day 34 was not observed for execution.
        Assert.Equal(30m, inventory.EntryTransactionCost);
        decimal borrow = 300m / 252m;
        Assert.Equal(borrow, inventory.AccruedBorrowCost);
        Assert.Equal(200m, inventory.GrossMarkedPnl.Value);
        Assert.Equal(200m - 30m - borrow, inventory.NetMarkedPnl.Value);
    }

    [Theory]
    [InlineData("leg-unobserved")]
    [InlineData("zero")]
    [InlineData("missing")]
    [InlineData("positive-but-unproved")]
    [InlineData("terminal-absent")]
    public void PendingExitAtUnprovenTerminalLeavesOnlyPrefixCashAndInventory(string terminalEvidence)
    {
        const int cutoffIndex = 35;
        AlignedPairData baseline = BuildSyntheticBacktestData(totalBars: cutoffIndex + 1);
        DateOnly terminal = baseline.BacktestBarsY[cutoffIndex].TradingDate;
        AlignedPairData data = terminalEvidence == "terminal-absent"
            ? BuildSyntheticBacktestData(totalBars: cutoffIndex)
            : BuildSyntheticBacktestData(totalBars: 50, appendFutureShockAfterIndex: cutoffIndex);
        if (terminalEvidence != "terminal-absent")
        {
            DualPriceBar unknownY = data.BacktestBarsY[cutoffIndex] with
            {
                RawOpen = terminalEvidence == "missing" ? null : terminalEvidence == "zero" ? 0m : 110m,
                IsObserved = terminalEvidence != "leg-unobserved",
                RawDividend = 1_000_000m,
                SplitFactor = 7m,
            };
            data = data with { BacktestBarsY = data.BacktestBarsY.SetItem(cutoffIndex, unknownY) };
        }

        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);
        PairTerminalRunResult result = PairBacktestEngine.RunWithoutProvenTerminalFill(request, data, terminal);
        Assert.Empty(result.ClosedTrades);
        Assert.Equal(0m, result.PrefixRealizedGrossPnl.Value);
        Assert.Equal(0m, result.PrefixRealizedNetPnl.Value);
        Assert.Equal(terminal, result.DeclaredTerminalDate);
        Assert.Equal(baseline.BacktestBarsY[34].TradingDate, result.EvaluatedThrough);

        var inventory = Assert.IsType<PairUnresolvedTerminalInventory>(result.UnresolvedInventory);
        Assert.True(inventory.HasPendingExit);
        Assert.Equal(result.EvaluatedThrough, inventory.LastValuationDateY);
        Assert.Equal(result.EvaluatedThrough, inventory.LastValuationDateX);
        Assert.Equal(100, inventory.SharesY);
        Assert.Equal(100, inventory.SharesX);
        Assert.Equal(150m, inventory.AccruedNetDividends);
        Assert.Equal(30m, inventory.EntryTransactionCost);
        decimal borrow = 2m * (300m / 252m);
        Assert.Equal(borrow, inventory.AccruedBorrowCost);
        Assert.Equal(950m, inventory.GrossMarkedPnl.Value);
        Assert.Equal(950m - 30m - borrow, inventory.NetMarkedPnl.Value);
    }

    [Theory]
    [InlineData("known-split-without-close", false)]
    [InlineData("unknown-split-with-valid-close", false)]
    [InlineData("known-split-with-valid-close", true)]
    public void UnprovenTerminalMarksOnlyInTheCurrentHeldShareBasis(string basis, bool expectedMark)
    {
        const int basisIndex = 34;
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 50);
        DateOnly terminal = data.BacktestBarsY[basisIndex + 1].TradingDate;
        DualPriceBar basisBar = data.BacktestBarsY[basisIndex] with
        {
            SplitFactor = basis == "unknown-split-with-valid-close" ? 0m : 2m,
            RawOpen = basis == "unknown-split-with-valid-close" ? null : 52m,
            RawClose = basis == "known-split-without-close" ? 0m : 54m,
        };
        data = data with { BacktestBarsY = data.BacktestBarsY.SetItem(basisIndex, basisBar) };
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);

        PairTerminalRunResult result = PairBacktestEngine.RunWithoutProvenTerminalFill(request, data, terminal);
        Assert.Empty(result.ClosedTrades);
        Assert.Equal(0m, result.PrefixRealizedNetPnl.Value);
        var position = Assert.IsType<PairUnresolvedTerminalInventory>(result.UnresolvedInventory);
        Assert.Equal(basis == "unknown-split-with-valid-close" ? 100 : 200, position.SharesY);
        Assert.Equal(100, position.SharesX);
        Assert.Equal(expectedMark ? HonestValueStatus.Calculated : HonestValueStatus.Unassessed, position.GrossMarkedPnl.Status);
        Assert.Equal(expectedMark ? HonestValueStatus.Calculated : HonestValueStatus.Unassessed, position.NetMarkedPnl.Status);
        if (expectedMark)
        {
            Assert.Equal(1150m, position.GrossMarkedPnl.Value);
            Assert.Equal(basisBar.TradingDate, position.LastValuationDateY);
        }
        else
        {
            Assert.Null(position.GrossMarkedPnl.Value);
            Assert.Null(position.NetMarkedPnl.Value);
        }
    }

    [Fact]
    public void UnprovenTerminalKeepsPreviouslyExecutedExitAndDoesNotMarkItAgain()
    {
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 50);
        DateOnly terminal = data.BacktestBarsY[36].TradingDate;
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);

        PairTerminalRunResult result = PairBacktestEngine.RunWithoutProvenTerminalFill(request, data, terminal);
        PairTradeRecord legacyTrade = Assert.Single(PairBacktestEngine.Run(request, data).Trades);
        PairTradeRecord earlierTrade = Assert.Single(result.ClosedTrades);
        Assert.Equal(data.BacktestBarsY[35].TradingDate, earlierTrade.ExitDate);
        Assert.Equal(legacyTrade, earlierTrade);
        Assert.Equal(legacyTrade.GrossPnl, result.PrefixRealizedGrossPnl.Value);
        Assert.Equal(legacyTrade.NetPnl, result.PrefixRealizedNetPnl.Value);
        Assert.Null(result.UnresolvedInventory);
    }

    [Fact]
    public void UnprovenTerminalCannotBackfillAnAbsentEvaluatedPrefix()
    {
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 50);
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);
        DateOnly terminal = data.BacktestBarsY[20].TradingDate;
        PairTerminalRunResult result = PairBacktestEngine.RunWithoutProvenTerminalFill(request, data, terminal);
        Assert.Equal(terminal, result.DeclaredTerminalDate);
        Assert.Null(result.EvaluatedThrough);
        Assert.Empty(result.ClosedTrades);
        Assert.Null(result.UnresolvedInventory);
        Assert.Equal(HonestValueStatus.Unassessed, result.PrefixRealizedGrossPnl.Status);
        Assert.Equal(HonestValueStatus.Unassessed, result.PrefixRealizedNetPnl.Status);
    }

    [Fact]
    public void UnprovenTerminalRejectsALegWithAFutureDateInsteadOfEvaluatingIt()
    {
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 50);
        var request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);
        DateOnly terminal = data.BacktestBarsY[35].TradingDate;
        data = data with
        {
            BacktestBarsX = data.BacktestBarsX.SetItem(34, data.BacktestBarsX[34] with { TradingDate = terminal }),
        };
        Assert.Throws<ArgumentException>(() => PairBacktestEngine.RunWithoutProvenTerminalFill(request, data, terminal));
    }

    [Fact]
    public void PairBacktestEngine_CancelsPendingEntryAndDefersPendingExitWhenLegOpenIsNull()
    {
        // Case A: Bar 33 (entry execution bar) has RawOpen == null on Y -> pending entry is canceled (0 trades).
        AlignedPairData blockedEntryData = BuildSyntheticBacktestData(totalBars: 50, nullOpenYAtIndex: 33);
        PairBacktestRequest request = CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0);

        PairBacktestResponse entryCanceled = PairBacktestEngine.Run(request, blockedEntryData);
        Assert.Equal(0, entryCanceled.TotalTrades);

        // Case B: Bar 35 (exit execution bar) has RawOpen == null on X -> pending exit defers to bar 36 RawOpen.
        AlignedPairData deferredExitData = BuildSyntheticBacktestData(totalBars: 50, nullOpenXAtIndex: 35);
        PairBacktestResponse exitDeferred = PairBacktestEngine.Run(request, deferredExitData);
        Assert.Equal(1, exitDeferred.TotalTrades);
        Assert.Equal(deferredExitData.BacktestBarsY[36].TradingDate, exitDeferred.Trades[0].ExitDate);
    }

    // =========================================================================
    // 5. T-BT-02: Capital Base Mode Exact Ratios (1 : 2 : 10/3) & Sharpe Behavior
    // =========================================================================

    [Fact]
    public void PairBacktestEngine_T_BT_02_CapitalBaseModesScaleReturnsByExactRatiosAndPreserveZeroRfSharpe()
    {
        AlignedPairData data = BuildSyntheticBacktestData(totalBars: 50);

        PairBacktestResponse grossMode0 = PairBacktestEngine.Run(
            CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 0.0), data);
        PairBacktestResponse singleMode0 = PairBacktestEngine.Run(
            CreateCapitalModeRequest(PairCapitalBaseMode.SingleLeg, rfAnnualPercent: 0.0), data);
        PairBacktestResponse marginMode0 = PairBacktestEngine.Run(
            CreateCapitalModeRequest(PairCapitalBaseMode.Margin30Percent, rfAnnualPercent: 0.0), data);

        double rGross = grossMode0.NetReturnRatio.Value!.Value;
        double rSingle = singleMode0.NetReturnRatio.Value!.Value;
        double rMargin = marginMode0.NetReturnRatio.Value!.Value;

        Assert.Equal(rGross * 2.0, rSingle, 12);
        Assert.Equal(rGross * (10.0 / 3.0), rMargin, 12);

        // At Rf = 0%, Sharpe ratio is strictly invariant across capital base modes.
        double sGross0 = grossMode0.NetSharpeRatio.Value!.Value;
        double sSingle0 = singleMode0.NetSharpeRatio.Value!.Value;
        double sMargin0 = marginMode0.NetSharpeRatio.Value!.Value;
        Assert.Equal(sGross0, sSingle0, 10);
        Assert.Equal(sGross0, sMargin0, 10);

        // At Rf = 4%, Sharpe ratio depends on the capital base scaling.
        PairBacktestResponse grossMode4 = PairBacktestEngine.Run(
            CreateCapitalModeRequest(PairCapitalBaseMode.GrossNotional, rfAnnualPercent: 4.0), data);
        PairBacktestResponse marginMode4 = PairBacktestEngine.Run(
            CreateCapitalModeRequest(PairCapitalBaseMode.Margin30Percent, rfAnnualPercent: 4.0), data);
        Assert.NotEqual(
            grossMode4.NetSharpeRatio.Value!.Value,
            marginMode4.NetSharpeRatio.Value!.Value);
    }

    // =========================================================================
    // 6. T-LEAK-01: Bit-Exact Prefix Invariance Across ALL Shared Prefix Bars (M2)
    // =========================================================================

    [Fact]
    public void PairBacktestEngine_T_LEAK_01_PrefixInvarianceHoldsBitExactlyThroughFinalSharedBar()
    {
        AlignedPairData prefixData = BuildSyntheticBacktestData(totalBars: 45);
        AlignedPairData extendedShockedData = BuildSyntheticBacktestData(totalBars: 55, appendFutureShockAfterIndex: 44);

        PairBacktestRequest request = new(
            SymbolY: "SYMY",
            SymbolX: "SYMX",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: 30,
            TradingPeriodDays: 40,
            ZScoreWindow: 20,
            EntryZ: 2.0,
            ExitZ: 0.5,
            StopZ: 3.5,
            BiasZ: 1.0,
            CooldownTradingDays: 5,
            MaxHoldingTradingDays: 40,
            AllocatedGrossCapital: 20_000m,
            CapitalBaseMode: PairCapitalBaseMode.GrossNotional,
            RiskFreeRateAnnualPercent: 0.0,
            OneWayCostBps: 15.0,
            AnnualBorrowRatePercent: 3.0,
            LotSizeYOverride: 1,
            LotSizeXOverride: 1,
            IncludeDelayedCloseRobustnessTest: false);

        PairBacktestTraceResult prefixTrace = PairBacktestEngine.RunWithTrace(request, prefixData);
        PairBacktestTraceResult extendedTrace = PairBacktestEngine.RunWithTrace(request, extendedShockedData);

        int sharedBars = prefixTrace.BarTraces.Length;
        Assert.True(sharedBars >= 10);
        Assert.True(extendedTrace.BarTraces.Length > sharedBars);

        // Zero next-bar lookahead: ALL shared prefix bars [0 .. sharedBars - 1] including final bar must match bit-for-bit.
        for (int i = 0; i < sharedBars; i++)
        {
            PairBacktestBarTrace p = prefixTrace.BarTraces[i];
            PairBacktestBarTrace e = extendedTrace.BarTraces[i];

            Assert.Equal(p.TradingDate, e.TradingDate);
            Assert.Equal(p.ZScore, e.ZScore);
            Assert.Equal(p.FsmState, e.FsmState);
            Assert.Equal(p.FsmAction, e.FsmAction);
            Assert.Equal(p.GrossEquity, e.GrossEquity);
            Assert.Equal(p.NetEquity, e.NetEquity);
        }
    }

    // =========================================================================
    // 7. T-ERR-03: PairRiskEvaluator Beta Exposure, Unacquired Disclosures & Overflow
    // =========================================================================

    [Fact]
    public void PairRiskEvaluator_T_ERR_03_ComputesMarketBetaAndEnforcesHonestUnacquiredDisclosures()
    {
        (AlignedPairData pairData, DualPriceBar[] benchmarkBars) = BuildBetaTestData(count: 60);

        PairRiskEvaluationRequest request = new(
            SymbolY: "SYMY",
            SymbolX: "SYMX",
            BenchmarkSymbol: "SPY",
            AsOfDate: null,
            LookbackDays: 60,
            AllocatedGrossCapital: 1_800_000m,
            MarketProfileId: "US",
            LotSizeYOverride: 1,
            LotSizeXOverride: 1);

        // When annualBorrowRatePercent is null, ShortBorrowFeeEstimate MUST be Unacquired (never 0m).
        PairRiskEvaluationResponse unacquiredBorrowResp = PairRiskEvaluator.Evaluate(
            request,
            pairData,
            hedgeRatio: 0.80,
            referenceSide: PairPositionSide.LongYShortX,
            benchmarkBars: benchmarkBars,
            annualBorrowRatePercent: null);

        Assert.Equal(HonestValueStatus.Calculated, unacquiredBorrowResp.BetaY.Status);
        Assert.Equal(HonestValueStatus.Calculated, unacquiredBorrowResp.BetaX.Status);
        Assert.Equal(HonestValueStatus.Calculated, unacquiredBorrowResp.NetMarketBetaExposure.Status);
        Assert.Equal(1.2, unacquiredBorrowResp.BetaY.Value!.Value, 9);
        Assert.Equal(0.6, unacquiredBorrowResp.BetaX.Value!.Value, 9);
        Assert.Equal(0.40, unacquiredBorrowResp.NetMarketBetaExposure.Value!.Value, 9);

        Assert.Equal(HonestValueStatus.Unacquired, unacquiredBorrowResp.ShortBorrowFeeEstimate.Status);
        Assert.False(unacquiredBorrowResp.ShortBorrowFeeEstimate.HasValue);
        Assert.Equal(PairRiskEvaluator.BorrowRateDataUnacquiredReason, unacquiredBorrowResp.ShortBorrowFeeEstimate.Reason);

        Assert.Equal(HonestValueStatus.Unacquired, unacquiredBorrowResp.EarningsCalendarRisk.Status);
        Assert.Equal(PairRiskEvaluator.EarningsCalendarUnacquiredReason, unacquiredBorrowResp.EarningsCalendarRisk.Reason);
        Assert.Equal(HonestValueStatus.Unacquired, unacquiredBorrowResp.ShortSaleRestrictionRisk.Status);
        Assert.Equal(PairRiskEvaluator.ShortSaleRestrictionDataUnacquiredReason, unacquiredBorrowResp.ShortSaleRestrictionRisk.Reason);
        Assert.Equal(HonestValueStatus.Unacquired, unacquiredBorrowResp.OrderBookLiquidityRisk.Status);
        Assert.Equal(PairRiskEvaluator.OrderBookDataUnacquiredReason, unacquiredBorrowResp.OrderBookLiquidityRisk.Reason);

        // S5: When benchmarkBars is empty, BetaY/BetaX/NetMarketBetaExposure MUST be Unacquired.
        PairRiskEvaluationResponse noBenchmarkResp = PairRiskEvaluator.Evaluate(
            request,
            pairData,
            hedgeRatio: 0.80,
            referenceSide: PairPositionSide.LongYShortX,
            benchmarkBars: default,
            annualBorrowRatePercent: 3.0);

        Assert.Equal(HonestValueStatus.Unacquired, noBenchmarkResp.BetaY.Status);
        Assert.Equal(PairRiskEvaluator.BenchmarkDataUnacquiredReason, noBenchmarkResp.BetaY.Reason);
        Assert.Equal(HonestValueStatus.Unacquired, noBenchmarkResp.BetaX.Status);
        Assert.Equal(HonestValueStatus.Unacquired, noBenchmarkResp.NetMarketBetaExposure.Status);

        // When annualBorrowRatePercent is provided, ShortBorrowFeeEstimate is Parameterized.
        PairRiskEvaluationResponse paramBorrowResp = PairRiskEvaluator.Evaluate(
            request,
            pairData,
            hedgeRatio: 0.80,
            referenceSide: PairPositionSide.LongYShortX,
            benchmarkBars: benchmarkBars,
            annualBorrowRatePercent: 3.0,
            holdingTradingDaysEstimate: 40);

        Assert.Equal(HonestValueStatus.Parameterized, paramBorrowResp.ShortBorrowFeeEstimate.Status);
        decimal expectedFee = 800_000m * 0.03m * 40m / 252m;
        Assert.Equal(expectedFee, paramBorrowResp.ShortBorrowFeeEstimate.Value!.Value);

        // M7: Overflow resilience for extreme hedgeRatio = 1e30.
        PairRiskEvaluationResponse extremeBetaResp = PairRiskEvaluator.Evaluate(
            request,
            pairData,
            hedgeRatio: 1e30,
            referenceSide: PairPositionSide.LongYShortX,
            benchmarkBars: benchmarkBars,
            annualBorrowRatePercent: 3.0);
        Assert.Equal(HonestValueStatus.Unassessed, extremeBetaResp.ShortBorrowFeeEstimate.Status);
        Assert.Equal(LotSizingKernel.InvalidHedgeRatioReason, extremeBetaResp.ShortBorrowFeeEstimate.Reason);
    }

    // =========================================================================
    // Test Data Helpers
    // =========================================================================

    private static PairFsmEvaluationInput CreateFsmInput(
        double zScore,
        bool isStrategyEnabled = true,
        bool hasSufficientData = true,
        bool hasDataFault = false,
        bool isRegimeBroken = false,
        bool bothLegsTradableNextOpen = true,
        bool passedLotSizing = true,
        PairRuntimeOrthogonalState? currentState = null)
    {
        return new PairFsmEvaluationInput(
            TradingDate: new DateOnly(2025, 2, 3),
            IsStrategyEnabled: isStrategyEnabled,
            HasSufficientData: hasSufficientData,
            HasDataFault: hasDataFault,
            IsRegimeBroken: isRegimeBroken,
            BothLegsTradableNextOpen: bothLegsTradableNextOpen,
            PassedLotSizing: passedLotSizing,
            ZScore: HonestValue<double?>.Calculated(zScore),
            EntryZ: 2.0,
            ExitZ: 0.5,
            StopZ: 3.5,
            BiasZ: 1.0,
            MaxHoldingTradingDays: 40,
            CooldownTradingDays: 5,
            CurrentState: currentState ?? PairRuntimeOrthogonalState.Initial);
    }

    private static PairBacktestRequest CreateCapitalModeRequest(
        PairCapitalBaseMode mode,
        double rfAnnualPercent)
    {
        return new PairBacktestRequest(
            SymbolY: "SYMY",
            SymbolX: "SYMX",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: 30,
            TradingPeriodDays: 20,
            ZScoreWindow: 20,
            EntryZ: 2.0,
            ExitZ: 0.5,
            StopZ: 3.5,
            BiasZ: 1.0,
            CooldownTradingDays: 5,
            MaxHoldingTradingDays: 40,
            AllocatedGrossCapital: 20_000m,
            CapitalBaseMode: mode,
            RiskFreeRateAnnualPercent: rfAnnualPercent,
            OneWayCostBps: 15.0,
            AnnualBorrowRatePercent: 3.0,
            LotSizeYOverride: 1,
            LotSizeXOverride: 1,
            IncludeDelayedCloseRobustnessTest: false);
    }

    internal static AlignedPairData BuildSyntheticBacktestData(
        int totalBars,
        int? appendFutureShockAfterIndex = null,
        int? nullOpenYAtIndex = null,
        int? nullOpenXAtIndex = null)
    {
        const int formationCount = 30;
        double[] lnX = new double[totalBars];
        for (int i = 0; i < totalBars; i++)
        {
            lnX[i] = Math.Log(100.0) + 0.004 * Math.Sin(i * 0.5) + 0.002 * i;
        }

        // Project formation spread orthogonal to 1 and lnX so Formation OLS recovers intercept = 0, beta = 1.
        double[] rawU = new double[formationCount];
        double meanX = 0.0;
        double meanU = 0.0;
        for (int i = 0; i < formationCount; i++)
        {
            rawU[i] = (i % 2 == 0) ? 0.01 : -0.01;
            meanX += lnX[i];
            meanU += rawU[i];
        }

        meanX /= formationCount;
        meanU /= formationCount;

        double sxx = 0.0;
        double sux = 0.0;
        for (int i = 0; i < formationCount; i++)
        {
            double dx = lnX[i] - meanX;
            sxx += dx * dx;
            sux += (rawU[i] - meanU) * dx;
        }

        double slopeAdj = sux / sxx;

        ImmutableArray<DualPriceBar>.Builder barsY = ImmutableArray.CreateBuilder<DualPriceBar>(totalBars);
        ImmutableArray<DualPriceBar>.Builder barsX = ImmutableArray.CreateBuilder<DualPriceBar>(totalBars);
        DateOnly startDate = new(2025, 1, 2);

        for (int i = 0; i < totalBars; i++)
        {
            double u;
            if (i < formationCount)
            {
                u = rawU[i] - meanU - slopeAdj * (lnX[i] - meanX);
            }
            else if (i == 32)
            {
                u = -0.025; // Triggers LongSpread entry (z ~ -2.617)
            }
            else if (i == 33)
            {
                u = -0.015; // Open day 1, still below -ExitZ
            }
            else if (i == 34)
            {
                u = 0.002;  // Reverts above -ExitZ -> triggers MeanReversionExit
            }
            else if (appendFutureShockAfterIndex.HasValue && i > appendFutureShockAfterIndex.Value)
            {
                u = 0.35;   // Extreme future shock for T-LEAK-01 prefix invariance test
            }
            else
            {
                u = 0.0;
            }

            double adjX = Math.Exp(lnX[i]);
            double adjY = Math.Exp(lnX[i] + u);

            decimal? rawOpenY = 100m;
            decimal rawCloseY = 100m;
            decimal? rawOpenX = 100m;
            decimal rawCloseX = 100m;
            decimal divY = 0m;
            decimal divX = 0m;

            if (i == 33)
            {
                rawOpenY = 100m;
                rawCloseY = 102m;
                rawOpenX = 100m;
                rawCloseX = 100m;
            }
            else if (i == 34)
            {
                // Ex-dividend date for positions held across bar 33 close (M3)
                rawOpenY = 103m;
                rawCloseY = 108m;
                rawOpenX = 100m;
                rawCloseX = 100m;
                divY = 2.0m;
                divX = 0.5m;
            }
            else if (i == 35)
            {
                rawOpenY = 110m;
                rawCloseY = 106m;
                rawOpenX = 105m;
                rawCloseX = 104m;
            }
            else if (appendFutureShockAfterIndex.HasValue && i > appendFutureShockAfterIndex.Value)
            {
                rawOpenY = 250m;
                rawCloseY = 260m;
                rawOpenX = 60m;
                rawCloseX = 55m;
            }

            if (nullOpenYAtIndex == i)
            {
                rawOpenY = null;
            }

            if (nullOpenXAtIndex == i)
            {
                rawOpenX = null;
            }

            DateOnly date = startDate.AddDays(i);
            barsY.Add(new DualPriceBar(date, adjY, rawOpenY, rawCloseY, divY, IsObserved: true));
            barsX.Add(new DualPriceBar(date, adjX, rawOpenX, rawCloseX, divX, IsObserved: true));
        }

        ImmutableArray<DualPriceBar> yArr = barsY.MoveToImmutable();
        ImmutableArray<DualPriceBar> xArr = barsX.MoveToImmutable();
        return new AlignedPairData(
            Pair: PairCanonicalKey.Create("SYMY", "SYMX"),
            SymbolY: "SYMY",
            SymbolX: "SYMX",
            StatisticalBarsY: yArr,
            StatisticalBarsX: xArr,
            BacktestBarsY: yArr,
            BacktestBarsX: xArr,
            InnerJoinCount: totalBars,
            UnionCount: totalBars,
            MissingRatio: 0.0,
            MaxConsecutiveMissingDays: 0);
    }

    private static (AlignedPairData PairData, DualPriceBar[] BenchmarkBars) BuildBetaTestData(int count)
    {
        ImmutableArray<DualPriceBar>.Builder barsY = ImmutableArray.CreateBuilder<DualPriceBar>(count);
        ImmutableArray<DualPriceBar>.Builder barsX = ImmutableArray.CreateBuilder<DualPriceBar>(count);
        DualPriceBar[] bench = new DualPriceBar[count];
        DateOnly startDate = new(2025, 1, 2);

        double lnM = Math.Log(100.0);
        double lnY = Math.Log(100.0);
        double lnX = Math.Log(100.0);

        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                double rM = 0.01 * Math.Sin(i * 0.7) + 0.002 * Math.Cos(i * 1.3);
                lnM += rM;
                lnY += 1.2 * rM;
                lnX += 0.6 * rM;
            }

            DateOnly date = startDate.AddDays(i);
            barsY.Add(new DualPriceBar(date, Math.Exp(lnY), 100m, 100m, 0m, IsObserved: true));
            barsX.Add(new DualPriceBar(date, Math.Exp(lnX), 100m, 100m, 0m, IsObserved: true));
            bench[i] = new DualPriceBar(date, Math.Exp(lnM), 100m, 100m, 0m, IsObserved: true);
        }

        ImmutableArray<DualPriceBar> yArr = barsY.MoveToImmutable();
        ImmutableArray<DualPriceBar> xArr = barsX.MoveToImmutable();
        AlignedPairData pairData = new(
            Pair: PairCanonicalKey.Create("SYMY", "SYMX"),
            SymbolY: "SYMY",
            SymbolX: "SYMX",
            StatisticalBarsY: yArr,
            StatisticalBarsX: xArr,
            BacktestBarsY: yArr,
            BacktestBarsX: xArr,
            InnerJoinCount: count,
            UnionCount: count,
            MissingRatio: 0.0,
            MaxConsecutiveMissingDays: 0);

        return (pairData, bench);
    }
}
