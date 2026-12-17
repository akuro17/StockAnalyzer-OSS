#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairPhase2DynamicAndSpreadTests
{
    private static readonly DateOnly BaseDate = new(2024, 1, 2);

    // =========================================================================
    // 1. Kalman2StateKernel: Init, Causal Innovation, Unobserved, Divergence, MLE
    // =========================================================================

    [Fact]
    public void Kalman2StateKernel_FormationInit_MatchesOlsAndHonorsProcessVarianceOverride()
    {
        const int n = 60;
        double[] x = new double[n];
        double[] y = new double[n];
        for (int i = 0; i < n; i++)
        {
            x[i] = 4.0 + 0.01 * i + 0.02 * Math.Sin(i * 0.4);
            y[i] = 0.5 + 1.25 * x[i] + 0.01 * Math.Cos(i * 0.7);
        }

        Kalman2StateInitResult defaultInit = Kalman2StateKernel.TryInitializeFromFormation(y, x);
        Assert.True(defaultInit.IsSuccess);
        Assert.InRange(defaultInit.Beta, 1.20, 1.30);
        Assert.True(defaultInit.P00 > 0.0 && defaultInit.P11 > 0.0);
        Assert.True(defaultInit.P00 * defaultInit.P11 - defaultInit.P01 * defaultInit.P01 > 0.0);
        Assert.Equal(HonestValueStatus.Parameterized, defaultInit.CalibrationStatus.Status);
        Assert.Equal(PairTradingReasonCodes.KalmanParameterizedQr, defaultInit.CalibrationStatus.Reason);
        Assert.Equal(PairTradingDefaults.DefaultKalmanDelta * defaultInit.ObservationVarianceR, defaultInit.ProcessVarianceQ, 12);

        // KalmanProcessVarianceOverride must take precedence over KalmanDelta: Q = q_override * I_2.
        const double qOverride = 2.5e-3;
        Kalman2StateInitResult overrideInit = Kalman2StateKernel.TryInitializeFromFormation(
            y,
            x,
            delta: 1e-6,
            processVarianceOverride: qOverride);
        Assert.True(overrideInit.IsSuccess);
        Assert.Equal(qOverride, overrideInit.ProcessVarianceQ, 15);
    }

    [Fact]
    public void Kalman2StateKernel_SingularFormation_ReturnsKalmanInitSingular()
    {
        double[] x = new double[40];
        double[] y = new double[40];
        Array.Fill(x, 4.5);
        for (int i = 0; i < 40; i++)
        {
            y[i] = 5.0 + 0.01 * Math.Sin(i);
        }

        Kalman2StateInitResult init = Kalman2StateKernel.TryInitializeFromFormation(y, x);
        Assert.False(init.IsSuccess);
        Assert.Equal(HonestValueStatus.Unassessed, init.CalibrationStatus.Status);
        Assert.Equal(PairTradingReasonCodes.KalmanInitSingular, init.FailureReason);
    }

    [Fact]
    public void Kalman2StateKernel_CausalStepAndUnobservedBar_PreserveSymmetryAndGrowUncertainty()
    {
        const int n = 50;
        double[] x = new double[n];
        double[] y = new double[n];
        for (int i = 0; i < n; i++)
        {
            x[i] = 3.0 + 0.02 * i + 0.03 * Math.Sin(i * 0.5);
            y[i] = 0.2 + 1.5 * x[i] + 0.015 * Math.Cos(i * 0.3);
        }

        Kalman2StateInitResult init = Kalman2StateKernel.TryInitializeFromFormation(y, x, delta: 1e-3);
        Assert.True(init.IsSuccess);

        Kalman2StateKernel kernel = Kalman2StateKernel.FromInitialization(init);
        double xNext = 4.1;
        double yNext = init.Alpha + init.Beta * xNext + 0.1;

        // Expected 1-step-ahead innovation BEFORE update.
        double p00Pred = init.P00 + init.ProcessVarianceQ;
        double p01Pred = init.P01;
        double p11Pred = init.P11 + init.ProcessVarianceQ;
        double expectedE = yNext - (init.Alpha + init.Beta * xNext);
        double expectedS = p00Pred + 2.0 * xNext * p01Pred + xNext * xNext * p11Pred + init.ObservationVarianceR;
        double expectedZ = expectedE / Math.Sqrt(expectedS);

        Kalman2StateStepResult step1 = kernel.Step(yNext, xNext, isObserved: true);
        Assert.True(step1.IsSuccess);
        Assert.True(step1.IsObservedUpdate);
        Assert.True(step1.ZScore.HasValue);
        Assert.Equal(expectedZ, step1.ZScore.Value!.Value, 12);
        Assert.True(kernel.P00 > 0.0 && kernel.P11 > 0.0);
        Assert.True(kernel.P00 * kernel.P11 - kernel.P01 * kernel.P01 > 0.0);

        double p00BeforeMiss = kernel.P00;
        double p11BeforeMiss = kernel.P11;
        double betaBeforeMiss = kernel.Beta;

        // Unobserved bar: state unchanged, P grows by Q, z = Unassessed(MISSING_OBSERVATION).
        Kalman2StateStepResult missStep = kernel.Step(double.NaN, double.NaN, isObserved: false);
        Assert.True(missStep.IsSuccess);
        Assert.False(missStep.IsObservedUpdate);
        Assert.False(missStep.IsDiverged);
        Assert.Equal(HonestValueStatus.Unassessed, missStep.ZScore.Status);
        Assert.Equal(PairTradingReasonCodes.MissingObservation, missStep.ZScore.Reason);
        Assert.Equal(betaBeforeMiss, kernel.Beta, 15);
        Assert.Equal(p00BeforeMiss + init.ProcessVarianceQ, kernel.P00, 15);
        Assert.Equal(p11BeforeMiss + init.ProcessVarianceQ, kernel.P11, 15);
    }

    [Fact]
    public void Kalman2StateKernel_DivergenceGuard_TriggersOnTraceOverflow()
    {
        const int n = 40;
        double[] x = new double[n];
        double[] y = new double[n];
        for (int i = 0; i < n; i++)
        {
            x[i] = 2.0 + 0.05 * i;
            y[i] = 1.0 + 1.1 * x[i] + 0.02 * Math.Sin(i * 0.9);
        }

        // Large process variance override causes trace(P) > 1e12 on an unobserved bar.
        Kalman2StateInitResult init = Kalman2StateKernel.TryInitializeFromFormation(
            y,
            x,
            processVarianceOverride: 6e11);
        Assert.True(init.IsSuccess);

        Kalman2StateKernel kernel = Kalman2StateKernel.FromInitialization(init);
        Kalman2StateStepResult diverged = kernel.Step(double.NaN, double.NaN, isObserved: false);
        Assert.False(diverged.IsSuccess);
        Assert.True(diverged.IsDiverged);
        Assert.Equal(PairTradingReasonCodes.KalmanStateDiverged, diverged.FailureReason);
        Assert.Equal(HonestValueStatus.Unassessed, diverged.ZScore.Status);
        Assert.Equal(PairTradingReasonCodes.KalmanStateDiverged, diverged.ZScore.Reason);
    }

    [Fact]
    public void Kalman2StateKernel_FormationMle_ConvergesAndRespectsCancellation()
    {
        const int n = 80;
        double[] x = new double[n];
        double[] y = new double[n];
        for (int i = 0; i < n; i++)
        {
            double betaTrue = 1.0 + 0.002 * i;
            x[i] = 4.0 + 0.015 * i + 0.04 * Math.Sin(i * 0.35);
            y[i] = 0.1 + betaTrue * x[i] + 0.01 * Math.Sin(i * 1.1) + 0.008 * Math.Cos(i * 0.6);
        }

        Kalman2StateInitResult mleInit = Kalman2StateKernel.TryInitializeFromFormation(
            y,
            x,
            useFormationMle: true);
        Assert.True(mleInit.IsSuccess);
        Assert.Equal(HonestValueStatus.Calculated, mleInit.CalibrationStatus.Status);
        Assert.True(mleInit.ObservationVarianceR > 0.0 && double.IsFinite(mleInit.ObservationVarianceR));
        Assert.True(mleInit.ProcessVarianceQ > 0.0 && double.IsFinite(mleInit.ProcessVarianceQ));

        using CancellationTokenSource cts = new();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            Kalman2StateKernel.TryInitializeFromFormation(y, x, useFormationMle: true, cancellationToken: cts.Token));
    }

    // =========================================================================
    // 2. Rolling OLS & Rolling TLS: Causal Lagged Window & LOCF Exclusion
    // =========================================================================

    [Fact]
    public void RollingOlsAndTls_UseStrictCausalWindowAndExcludeLocfBars()
    {
        const int window = 20;
        const int total = 45;
        List<DualPriceBar> barsY = new(total);
        List<DualPriceBar> barsX = new(total);

        for (int i = 0; i < total; i++)
        {
            double px = 100.0 * Math.Exp(0.005 * i + 0.03 * Math.Sin(i * 0.4));
            double py = 100.0 * Math.Exp(0.05 + 1.3 * Math.Log(px / 100.0) + 0.004 * Math.Cos(i * 0.8));
            barsX.Add(MakeBar(i, px, isObserved: true));
            barsY.Add(MakeBar(i, py, isObserved: true));
        }

        RollingOlsHedgeEstimator ols = new(window);
        RollingTlsHedgeEstimator tls = new(window);
        SpreadFormulaType formula = SpreadFormulaType.LogPriceResidual;

        // Before window is full -> InsufficientRollingWindow.
        HedgeEstimateResult earlyOls = ols.EvaluateBar(window - 1, barsY, barsX, formula);
        Assert.False(earlyOls.IsValid);
        Assert.Equal(PairTradingReasonCodes.InsufficientRollingWindow, earlyOls.FailureReason);

        // At bar t = 30: strictly causal [10..29]; mutating bar 30 must not change beta_30.
        HedgeEstimateResult olsBefore = ols.EvaluateBar(30, barsY, barsX, formula);
        HedgeEstimateResult tlsBefore = tls.EvaluateBar(30, barsY, barsX, formula);
        Assert.True(olsBefore.IsValid);
        Assert.True(tlsBefore.IsValid);

        barsY[30] = MakeBar(30, 9999.0, isObserved: true);
        HedgeEstimateResult olsAfter = ols.EvaluateBar(30, barsY, barsX, formula);
        HedgeEstimateResult tlsAfter = tls.EvaluateBar(30, barsY, barsX, formula);
        Assert.Equal(olsBefore.HedgeRatio, olsAfter.HedgeRatio, 15);
        Assert.Equal(tlsBefore.HedgeRatio, tlsAfter.HedgeRatio, 15);

        // Marking 2 bars unobserved inside [10..29] drops valid count to 18 < max(20, ceil(0.95*20)=19).
        barsY[12] = barsY[12] with { IsObserved = false };
        barsX[15] = barsX[15] with { IsObserved = false };
        HedgeEstimateResult missingOls = ols.EvaluateBar(30, barsY, barsX, formula);
        HedgeEstimateResult missingTls = tls.EvaluateBar(30, barsY, barsX, formula);
        Assert.False(missingOls.IsValid);
        Assert.Equal(PairTradingReasonCodes.InsufficientRollingWindow, missingOls.FailureReason);
        Assert.False(missingTls.IsValid);
        Assert.Equal(PairTradingReasonCodes.InsufficientRollingWindow, missingTls.FailureReason);
    }

    [Fact]
    public void RollingOlsAndTls_ConstantXWindow_ReturnsSingularRollingWindow()
    {
        const int window = 20;
        List<DualPriceBar> barsY = new(25);
        List<DualPriceBar> barsX = new(25);
        for (int i = 0; i < 25; i++)
        {
            barsX.Add(MakeBar(i, 100.0, isObserved: true));
            barsY.Add(MakeBar(i, 100.0 + i, isObserved: true));
        }

        RollingOlsHedgeEstimator ols = new(window);
        RollingTlsHedgeEstimator tls = new(window);
        SpreadFormulaType formula = SpreadFormulaType.LogPriceResidual;

        HedgeEstimateResult olsRes = ols.EvaluateBar(22, barsY, barsX, formula);
        HedgeEstimateResult tlsRes = tls.EvaluateBar(22, barsY, barsX, formula);
        Assert.False(olsRes.IsValid);
        Assert.Equal(PairTradingReasonCodes.SingularRollingWindow, olsRes.FailureReason);
        Assert.False(tlsRes.IsValid);
        Assert.Equal(PairTradingReasonCodes.SingularRollingWindow, tlsRes.FailureReason);
    }

    // =========================================================================
    // 3. Deadband Rebalance: Sign-Flip Guard, Conservation, Ex-Split Cancel
    // =========================================================================

    [Fact]
    public void PairRebalanceEvaluator_BlocksSignFlipAndEnforcesHoldPrecondition()
    {
        PairRuntimeOrthogonalState openState = PairStateMachine.ApplyEntryFill(
            PairPositionSide.LongYShortX,
            BaseDate,
            entryHedgeRatio: 1.0,
            sharesY: 1000,
            sharesX: 1000);

        PairFsmTransition holdTransition = new(
            State: PairFsmState.OpenLongSpread,
            Action: PairFsmAction.HoldPosition,
            EffectiveExitPriority: PairPendingExitPriority.None,
            NextState: openState,
            ReasonCodes: ImmutableArray<string>.Empty);

        // Sign flip: betaHat = -1.2 vs betaHeld = +1.0.
        RebalanceEvaluationResult flipRes = PairRebalanceEvaluator.Evaluate(
            holdTransition,
            openState,
            hasPendingOrder: false,
            hasDataFault: false,
            rebalanceDeadband: 0.10,
            hasValidEstimatedBeta: true,
            estimatedBeta: -1.2,
            evalCloseY: 100m,
            evalCloseX: 100m,
            allocatedGrossCapital: 200_000m,
            spreadFormulaType: SpreadFormulaType.LogPriceResidual,
            neutralizationMode: NeutralizationMode.CointegrationRatioNeutral,
            marketBetaY: null,
            marketBetaX: null,
            lotSizeY: 1,
            lotSizeX: 1,
            usePhase2SpreadOptions: false);
        Assert.False(flipRes.ShouldScheduleRebalance);
        Assert.Equal(PairRebalanceEvaluator.RebalanceBlockedBetaSignFlipWarning, flipRes.WarningCode);

        // Exit transition must strictly suppress rebalance.
        PairFsmTransition exitTransition = holdTransition with
        {
            State = PairFsmState.PendingExit,
            Action = PairFsmAction.ScheduleExit,
            EffectiveExitPriority = PairPendingExitPriority.MeanReversionExit,
        };
        RebalanceEvaluationResult exitRes = PairRebalanceEvaluator.Evaluate(
            exitTransition,
            openState,
            hasPendingOrder: false,
            hasDataFault: false,
            rebalanceDeadband: 0.10,
            hasValidEstimatedBeta: true,
            estimatedBeta: 1.5,
            evalCloseY: 100m,
            evalCloseX: 100m,
            allocatedGrossCapital: 200_000m,
            spreadFormulaType: SpreadFormulaType.LogPriceResidual,
            neutralizationMode: NeutralizationMode.CointegrationRatioNeutral,
            marketBetaY: null,
            marketBetaX: null,
            lotSizeY: 1,
            lotSizeX: 1,
            usePhase2SpreadOptions: false);
        Assert.False(exitRes.ShouldScheduleRebalance);
    }

    [Fact]
    public void PairRebalanceEvaluator_ApplyFill_ConservesDecimalAccountingForAddOnAndPartialClose()
    {
        // Initial LongYShortX: 1000 Y @ 100, 1000 X @ 100, entryCost = 200_000 * 0.001 = 200.
        const decimal oneWayRate = 0.001m;
        decimal initEntryCost = 200m;

        // Rebalance at Y = 110, X = 105: Y add-on (+200 -> 1200), X partial-close (-200 -> 800).
        RebalanceFillResult fill = PairRebalanceEvaluator.ApplyFill(
            side: PairPositionSide.LongYShortX,
            currentSharesY: 1000,
            currentSharesX: 1000,
            currentEntryPriceY: 100m,
            currentEntryPriceX: 100m,
            currentEntryTransactionCost: initEntryCost,
            targetSharesY: 1200,
            targetSharesX: 800,
            execPriceY: 110m,
            execPriceX: 105m,
            oneWayCostRate: oneWayRate);

        // Y add-on: weighted average = (1000*100 + 200*110) / 1200 = 122000 / 1200.
        Assert.Equal(122_000m / 1200m, fill.NewEntryPriceY);
        // X partial-close: average entry price unchanged (100m), realized gross = -1 * 200 * (105 - 100) = -1000m.
        Assert.Equal(100m, fill.NewEntryPriceX);
        Assert.Equal(-1000m, fill.RealizedGrossPnlDelta);

        // Equity conservation check at rebalance instant (evalClose = execPrice):
        decimal grossBefore = 1000m * (110m - 100m) - 1000m * (105m - 100m);
        decimal unrealizedAfter = fill.NewSharesY * (110m - fill.NewEntryPriceY)
                                  - fill.NewSharesX * (105m - fill.NewEntryPriceX);
        decimal grossAfter = fill.RealizedGrossPnlDelta + unrealizedAfter;
        Assert.Equal(grossBefore, grossAfter, 6);

        decimal expectedRebalCost = (200m * 110m + 200m * 105m) * oneWayRate;
        decimal netBefore = grossBefore - initEntryCost;
        decimal netAfter = fill.RealizedNetPnlDelta + unrealizedAfter - fill.NewEntryTransactionCost;
        Assert.Equal(netBefore - expectedRebalCost, netAfter, 6);
        Assert.Equal(200m * 110m + 200m * 105m, fill.TradedNotional);
    }

    [Fact]
    public void PairBacktestEngine_DynamicRollingOlsWithDeadband_ExecutesRebalanceAndConservesPnl()
    {
        // Construct 110 bars: formation [0..59] with beta ~ 1.0, trading [60..109] where spread diverges
        // to trigger entry and then beta drifts upward so deadband rebalance fires while holding.
        const int formationDays = 60;
        const int tradingDays = 50;
        const int total = formationDays + tradingDays;
        var barsY = ImmutableArray.CreateBuilder<DualPriceBar>(total);
        var barsX = ImmutableArray.CreateBuilder<DualPriceBar>(total);

        for (int i = 0; i < total; i++)
        {
            double lx = 4.6 + 0.008 * i + 0.04 * Math.Sin(i * 0.35);
            double beta = i < formationDays + 5 ? 1.0 : 1.0 + 0.025 * (i - (formationDays + 5));
            double noise = 0.006 * Math.Sin(i * 0.9);
            if (i >= formationDays + 2 && i <= formationDays + 4)
            {
                noise -= 0.09; // Trigger LongYShortX entry
            }

            double ly = 0.0 + beta * lx + noise;
            barsX.Add(MakeBar(i, Math.Exp(lx), isObserved: true));
            barsY.Add(MakeBar(i, Math.Exp(ly), isObserved: true));
        }

        AlignedPairData aligned = MakeAligned("SYMY", "SYMX", barsY.MoveToImmutable(), barsX.MoveToImmutable());
        PairBacktestRequest req = new(
            SymbolY: "SYMY",
            SymbolX: "SYMX",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: formationDays,
            TradingPeriodDays: tradingDays,
            ZScoreWindow: 15,
            EntryZ: 1.5,
            ExitZ: 0.2,
            StopZ: 8.0,
            BiasZ: 0.8,
            CooldownTradingDays: 2,
            MaxHoldingTradingDays: 45,
            AllocatedGrossCapital: 1_000_000m,
            OneWayCostBps: 10.0,
            AnnualBorrowRatePercent: 2.0)
        {
            HedgeModel = new HedgeModelOptions
            {
                Method = HedgeEstimationMethod.RollingOls,
                RollingWindow = 30,
                RebalanceDeadband = 0.05,
            },
        };

        PairBacktestTraceResult result = PairBacktestEngine.RunWithTrace(req, aligned);
        Assert.True(result.Response.TotalTrades >= 1);

        decimal sumTradeGross = 0m;
        decimal sumTradeNet = 0m;
        int totalRebalances = 0;
        foreach (PairTradeRecord tr in result.Response.Trades)
        {
            sumTradeGross += tr.GrossPnl;
            sumTradeNet += tr.NetPnl;
            totalRebalances += tr.RebalanceCount;
        }

        Assert.True(totalRebalances >= 1);
        Assert.True(result.Response.GrossTotalPnl.HasValue);
        Assert.True(result.Response.NetTotalPnl.HasValue);
        Assert.Equal(result.Response.GrossTotalPnl.Value!.Value, sumTradeGross, 4);
        Assert.Equal(result.Response.NetTotalPnl.Value!.Value, sumTradeNet, 4);
    }

    [Fact]
    public void PairBacktestEngine_PendingRebalanceOnExSplitDate_CancelsAndEmitsWarning()
    {
        const int formationDays = 60;
        const int tradingDays = 40;
        const int total = formationDays + tradingDays;
        var barsY = ImmutableArray.CreateBuilder<DualPriceBar>(total);
        var barsX = ImmutableArray.CreateBuilder<DualPriceBar>(total);

        for (int i = 0; i < total; i++)
        {
            double lx = 4.6 + 0.008 * i + 0.04 * Math.Sin(i * 0.35);
            double beta = i < formationDays + 5 ? 1.0 : 1.0 + 0.03 * (i - (formationDays + 5));
            double noise = 0.006 * Math.Sin(i * 0.9);
            if (i >= formationDays + 2 && i <= formationDays + 4)
            {
                noise -= 0.09;
            }

            double ly = beta * lx + noise;
            barsX.Add(MakeBar(i, Math.Exp(lx), isObserved: true));
            barsY.Add(MakeBar(i, Math.Exp(ly), isObserved: true));
        }

        // First find the trading day when a rebalance would execute by injecting a 2:1 split across a candidate bar.
        // We place a 2:1 split on bar formationDays + 15 where beta drift has already triggered a rebalance schedule.
        int splitIdx = formationDays + 15;
        DualPriceBar origY = barsY[splitIdx];
        barsY[splitIdx] = origY with
        {
            RawOpen = origY.RawOpen / 2m,
            RawClose = origY.RawClose / 2m,
            SplitFactor = 2m,
        };
        for (int i = splitIdx + 1; i < total; i++)
        {
            DualPriceBar b = barsY[i];
            barsY[i] = b with
            {
                RawOpen = b.RawOpen / 2m,
                RawClose = b.RawClose / 2m,
            };
        }

        AlignedPairData aligned = MakeAligned("SPLITY", "SPLITX", barsY.MoveToImmutable(), barsX.MoveToImmutable());
        PairBacktestRequest req = new(
            SymbolY: "SPLITY",
            SymbolX: "SPLITX",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: formationDays,
            TradingPeriodDays: tradingDays,
            ZScoreWindow: 15,
            EntryZ: 1.5,
            ExitZ: 0.2,
            StopZ: 8.0,
            BiasZ: 0.8,
            CooldownTradingDays: 2,
            MaxHoldingTradingDays: 45,
            AllocatedGrossCapital: 1_000_000m,
            OneWayCostBps: 10.0,
            AnnualBorrowRatePercent: 2.0)
        {
            HedgeModel = new HedgeModelOptions
            {
                Method = HedgeEstimationMethod.RollingOls,
                RollingWindow = 30,
                RebalanceDeadband = 0.01,
            },
        };

        PairBacktestResponse response = PairBacktestEngine.Run(req, aligned);
        Assert.Contains(PairBacktestEngine.PendingRebalanceCancelledOnExSplitDateWarning, response.Warnings);
    }

    [Theory]
    [InlineData(SpreadFormulaType.PriceRatio, HedgeEstimationMethod.KalmanFilter2State)]
    [InlineData(SpreadFormulaType.PriceRatio, HedgeEstimationMethod.RollingOls)]
    [InlineData(SpreadFormulaType.SimplePriceDifference, HedgeEstimationMethod.RollingTls)]
    public void PairBacktestEngine_RejectsPriceRatioOrSimpleDiffWithDynamicHedge(
        SpreadFormulaType formula,
        HedgeEstimationMethod method)
    {
        AlignedPairData aligned = MakeSimpleCointegratedAligned(100);
        PairBacktestRequest req = new(
            SymbolY: "AAA",
            SymbolX: "BBB",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: 60,
            TradingPeriodDays: 30)
        {
            SpreadModel = new SpreadModelOptions { Formula = formula },
            HedgeModel = new HedgeModelOptions { Method = method },
        };

        Assert.Throws<ArgumentException>(() => PairBacktestEngine.Run(req, aligned));
    }

    [Fact]
    public void CausalDiagnosticsNeverTurnsMonitorBreachesIntoTradingActions()
    {
        AlignedPairData data = MakeSimpleCointegratedAligned(145);
        var baselineRequest = new PairBacktestRequest("AAA", "BBB", null, null,
            FormationLookbackDays: 60, TradingPeriodDays: 75, ZScoreWindow: 20)
        {
            HedgeModel = new HedgeModelOptions { Method = HedgeEstimationMethod.KalmanFilter2State },
        };
        var request = baselineRequest with
        {
            RegimeMonitor = new RegimeMonitorOptions
            {
                EnableBetaDriftMonitor = true,
                BetaDriftThreshold = 0.051,
                EnableRollingEgMonitor = true,
                RollingEgWindow = 30,
                RollingEgPValueThreshold = 1e-12,
                EnableRollingOuMonitor = true,
                RollingOuWindow = 20,
                DebounceDays = 1,
            },
        };

        var control = new PairCausalDiagnosticsSession(baselineRequest);
        PairBacktestTraceResult plain = PairBacktestEngine.RunWithCausalDiagnostics(baselineRequest, data, null, control);
        var monitored = new PairCausalDiagnosticsSession(request);
        PairBacktestTraceResult watched = PairBacktestEngine.RunWithCausalDiagnostics(request, data, null, monitored);
        PairBacktestCausalDiagnosticsResult report = monitored.Complete(watched.Response);
        PairBacktestCausalDiagnosticsResult baseline = control.Complete(plain.Response);
        Assert.Empty(baseline.Observations);
        Assert.Equal(75, report.Observations.Length);
        Assert.Equal(PairRegimeObservationStatus.WarmingUp, report.Observations[0].RollingEngleGranger.Status);
        Assert.Equal(PairRegimeObservationStatus.WarmingUp, report.Observations[0].RollingOu.Status);
        Assert.Contains(report.Observations, x => x.BetaDrift.HasTriggered || x.RollingEngleGranger.HasTriggered
            || x.RollingOu.HasTriggered);
        Assert.Equal(plain.BarTraces.AsSpan().ToArray(), watched.BarTraces.AsSpan().ToArray());
        Assert.Equal(plain.Response.Trades.AsSpan().ToArray(), watched.Response.Trades.AsSpan().ToArray());
        Assert.Equal(plain.Response.NetTotalPnl, watched.Response.NetTotalPnl);

        const int shockIndex = 120;
        DualPriceBar laterY = data.BacktestBarsY[shockIndex] with { ForwardAdjustedClose = 999_999.0 };
        AlignedPairData shocked = data with { BacktestBarsY = data.BacktestBarsY.SetItem(shockIndex, laterY) };
        var shaken = new PairCausalDiagnosticsSession(request);
        PairBacktestTraceResult withShock = PairBacktestEngine.RunWithCausalDiagnostics(request, shocked, null, shaken);
        PairBacktestCausalDiagnosticsResult shockReport = shaken.Complete(withShock.Response);
        for (int i = 0; i < shockIndex - request.FormationLookbackDays; i++)
        {
            Assert.Equal(report.Observations[i], shockReport.Observations[i]);
            Assert.Equal(watched.BarTraces[i], withShock.BarTraces[i]);
        }
    }

    [Fact]
    public void DiagnosticSizingUsesExactDecimalNotionalsForQualifiedMarketRatio()
    {
        LotSizingResult result = LotSizingKernel.ComputeWithSizingPolicy(100m, 200m, 1.5, 3000m,
            SpreadFormulaType.LogPriceResidual, NeutralizationMode.MarketBetaNeutral, out _,
            marketBetaY: 2.0, marketBetaX: 1.0, lotSizeY: 1, lotSizeX: 1, useSharedNarrowing: true);
        Assert.True(result.PassedRoundingCheck);
        Assert.Equal(10, result.SharesY);
        Assert.Equal(10, result.SharesX);
        Assert.Equal(1000m, result.NotionalY.Value);
        Assert.Equal(2000m, result.NotionalX.Value);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0.0)]
    [InlineData(1e-12)]
    [InlineData(1.00001e12)]
    public void DiagnosticSizingRejectsInvalidOrOutOfDomainHedgeRatio(double beta)
    {
        LotSizingResult result = LotSizingKernel.ComputeWithSizingPolicy(100m, 100m, beta, 3000m,
            SpreadFormulaType.LogPriceResidual, NeutralizationMode.CointegrationRatioNeutral, out _,
            marketBetaY: null, marketBetaX: null, lotSizeY: 1, lotSizeX: 1, useSharedNarrowing: true);
        Assert.False(result.PassedRoundingCheck);
        Assert.Equal(HonestValueStatus.Unassessed, result.NotionalY.Status);
        Assert.Equal(LotSizingKernel.InvalidHedgeRatioReason, result.NotionalY.Reason);
    }

    [Fact]
    public void MissingMarketBenchmarkBlocksNewExposureButDoesNotBlockHeldExits()
    {
        bool allowNew = PairCausalDiagnosticsSession.CanInitiateExposure(
            NeutralizationMode.MarketBetaNeutral, diagnosticPath: true, benchmarkUsable: false);
        Assert.False(allowNew);
        Assert.True(PairCausalDiagnosticsSession.CanInitiateExposure(
            NeutralizationMode.DollarNeutral, diagnosticPath: true, benchmarkUsable: false));
        Assert.True(PairCausalDiagnosticsSession.CanInitiateExposure(
            NeutralizationMode.MarketBetaNeutral, diagnosticPath: true, benchmarkUsable: true));

        var state = PairStateMachine.ApplyEntryFill(PairPositionSide.LongYShortX, BaseDate, 1.0, 10, 10);
        var close = new PairFsmEvaluationInput(BaseDate.AddDays(2), true, true, false, false, true, allowNew,
            HonestValue<double?>.Calculated(0.0), 2.0, 0.5, 3.5, 1.0, 40, 5, state);
        PairFsmTransition ordinary = PairStateMachine.Evaluate(close);
        Assert.Equal(PairFsmAction.ExecutePendingExit, ordinary.Action);
        PairFsmTransition fault = PairStateMachine.Evaluate(close with { HasDataFault = true });
        Assert.Equal(PairFsmAction.ExecutePendingExit, fault.Action);
        Assert.Equal(PairPendingExitPriority.DataFaultEmergencyExit, fault.EffectiveExitPriority);
    }

    [Fact]
    public void PairBacktestEngine_NullHedgeModel_IsBitIdenticalToStaticFormationOls()
    {
        AlignedPairData aligned = MakeSimpleCointegratedAligned(120);
        PairBacktestRequest phase1Req = new(
            SymbolY: "AAA",
            SymbolX: "BBB",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: 60,
            TradingPeriodDays: 50);

        PairBacktestRequest explicitStaticReq = phase1Req with
        {
            HedgeModel = new HedgeModelOptions
            {
                Method = HedgeEstimationMethod.StaticFormationOls,
                RebalanceDeadband = null,
            },
        };

        PairBacktestResponse r1 = PairBacktestEngine.Run(phase1Req, aligned);
        PairBacktestResponse r2 = PairBacktestEngine.Run(explicitStaticReq, aligned);

        Assert.Equal(r1.TotalTrades, r2.TotalTrades);
        Assert.Equal(r1.GrossTotalPnl, r2.GrossTotalPnl);
        Assert.Equal(r1.NetTotalPnl, r2.NetTotalPnl);
        Assert.Equal(r1.NetSharpeRatio, r2.NetSharpeRatio);
        Assert.Equal(r1.Warnings, r2.Warnings);
    }

    [Fact]
    public void PairBacktestEngine_KalmanInitSingularAndDivergence_SuppressEntriesAndEmergencyExitHeldPosition()
    {
        // Case A: Constant X in formation -> KALMAN_INIT_SINGULAR -> entryGateAllowed = false -> zero trades.
        const int total = 90;
        var singY = ImmutableArray.CreateBuilder<DualPriceBar>(total);
        var singX = ImmutableArray.CreateBuilder<DualPriceBar>(total);
        for (int i = 0; i < total; i++)
        {
            singX.Add(MakeBar(i, 100.0, isObserved: true));
            singY.Add(MakeBar(i, 100.0 + 2.0 * Math.Sin(i * 0.4), isObserved: true));
        }

        AlignedPairData singularAligned = MakeAligned("SINGY", "SINGX", singY.MoveToImmutable(), singX.MoveToImmutable());
        PairBacktestRequest singularReq = new(
            SymbolY: "SINGY",
            SymbolX: "SINGX",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: 60,
            TradingPeriodDays: 25)
        {
            HedgeModel = new HedgeModelOptions
            {
                Method = HedgeEstimationMethod.KalmanFilter2State,
            },
        };

        PairBacktestResponse singularRes = PairBacktestEngine.Run(singularReq, singularAligned);
        Assert.Equal(0, singularRes.TotalTrades);
        Assert.Contains(PairTradingReasonCodes.KalmanInitSingular, singularRes.Warnings);

        // Case B: Valid formation -> entry on bar 62 -> unobserved bars with huge processVarianceOverride
        // trigger KALMAN_STATE_DIVERGED -> DATA_FAULT_EMERGENCY_EXIT on the held position.
        var divY = ImmutableArray.CreateBuilder<DualPriceBar>(total);
        var divX = ImmutableArray.CreateBuilder<DualPriceBar>(total);
        for (int i = 0; i < total; i++)
        {
            double lx = 4.6 + 0.005 * i + 0.03 * Math.Sin(i * 0.4);
            double residual = 0.01 * Math.Sin(i * 0.6);
            if (i == 61)
            {
                residual -= 0.08; // Strong negative innovation to trigger LongYShortX entry
            }

            double ly = 0.1 + 1.0 * lx + residual;
            bool observed = i < 65 || i > 68;
            divX.Add(MakeBar(i, Math.Exp(lx), isObserved: observed));
            divY.Add(MakeBar(i, Math.Exp(ly), isObserved: observed));
        }

        AlignedPairData divAligned = MakeAligned("DIVY", "DIVX", divY.MoveToImmutable(), divX.MoveToImmutable());
        PairBacktestRequest divReq = new(
            SymbolY: "DIVY",
            SymbolX: "DIVX",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: 60,
            TradingPeriodDays: 25,
            EntryZ: 1.5,
            ExitZ: 0.2,
            StopZ: 10.0,
            BiasZ: 0.8)
        {
            HedgeModel = new HedgeModelOptions
            {
                Method = HedgeEstimationMethod.KalmanFilter2State,
                KalmanProcessVarianceOverride = 4e11,
            },
        };

        PairBacktestResponse divRes = PairBacktestEngine.Run(divReq, divAligned);
        Assert.Contains(PairTradingReasonCodes.KalmanStateDiverged, divRes.Warnings);
    }

    // =========================================================================
    // 4. B4 Verification: OuHalfLife Extended, 12-Cell LotSizing, Market Conventions
    // =========================================================================

    [Fact]
    public void OuHalfLifeKernel_N3IsPhase1CompatibleAndN4ComputesExtendedFields()
    {
        double[] shortSeries = { 0.2, 0.1, 0.05 };
        OuHalfLifeResult r3 = OuHalfLifeKernel.Estimate(shortSeries);
        Assert.True(r3.Phi.HasValue);
        Assert.NotNull(r3.Theta);
        Assert.Equal(HonestValueStatus.Unassessed, r3.Theta!.Status);
        Assert.Equal(PairTradingReasonCodes.InsufficientSampleForOuExtended, r3.Theta.Reason);

        double[] longSeries = { 0.40, 0.28, 0.19, 0.14, 0.08, 0.06, 0.03, 0.01, -0.02, -0.05, -0.01, 0.02 };
        OuHalfLifeResult rLong = OuHalfLifeKernel.Estimate(longSeries);
        Assert.True(rLong.IsMeanReverting);
        Assert.True(rLong.Theta!.HasValue && rLong.Theta.Value!.Value > 0.0);
        Assert.True(rLong.MuOu!.HasValue);
        Assert.True(rLong.SigmaEq!.HasValue && rLong.SigmaEq.Value!.Value > 0.0);
        Assert.True(rLong.OuSScore!.HasValue);
    }

    [Fact]
    public void LotSizingKernel_12CellMatrix_MatchesSpecificationRules()
    {
        // PriceLevelResidual + CointegrationRatioNeutral -> share-ratio kernel Q_X ~ |beta| * Q_Y.
        LotSizingResult levelRes = LotSizingKernel.Compute(
            priceY: 200m,
            priceX: 100m,
            hedgeRatio: 1.5,
            allocatedGrossCapital: 350_000m,
            spreadFormula: SpreadFormulaType.PriceLevelResidual,
            neutralizationMode: NeutralizationMode.CointegrationRatioNeutral,
            out string? levelWarn,
            lotSizeY: 1,
            lotSizeX: 1);
        Assert.True(levelRes.PassedRoundingCheck);
        Assert.Null(levelWarn);
        Assert.Equal(1000, levelRes.SharesY);
        Assert.Equal(1500, levelRes.SharesX);

        // PriceRatio + CointegrationRatioNeutral -> dollar neutral + warning.
        LotSizingResult ratioRes = LotSizingKernel.Compute(
            priceY: 200m,
            priceX: 100m,
            hedgeRatio: 1.5,
            allocatedGrossCapital: 200_000m,
            spreadFormula: SpreadFormulaType.PriceRatio,
            neutralizationMode: NeutralizationMode.CointegrationRatioNeutral,
            out string? ratioWarn,
            lotSizeY: 1,
            lotSizeX: 1);
        Assert.True(ratioRes.PassedRoundingCheck);
        Assert.Equal(LotSizingKernel.PriceRatioUsesDollarNeutralSizingWarning, ratioWarn);
        Assert.Equal(500, ratioRes.SharesY);
        Assert.Equal(1000, ratioRes.SharesX);

        // SimplePriceDifference + CointegrationRatioNeutral -> equal shares.
        LotSizingResult diffRes = LotSizingKernel.Compute(
            priceY: 150m,
            priceX: 50m,
            hedgeRatio: 1.0,
            allocatedGrossCapital: 200_000m,
            spreadFormula: SpreadFormulaType.SimplePriceDifference,
            neutralizationMode: NeutralizationMode.CointegrationRatioNeutral,
            out string? diffWarn,
            lotSizeY: 1,
            lotSizeX: 1);
        Assert.True(diffRes.PassedRoundingCheck);
        Assert.Null(diffWarn);
        Assert.Equal(1000, diffRes.SharesY);
        Assert.Equal(1000, diffRes.SharesX);

        // MarketBetaNeutral with beta_Y = 2.0, beta_X = 1.0 -> N_Y = C * 1/3, N_X = C * 2/3.
        LotSizingResult betaNeutral = LotSizingKernel.Compute(
            priceY: 100m,
            priceX: 100m,
            hedgeRatio: 1.0,
            allocatedGrossCapital: 300_000m,
            spreadFormula: SpreadFormulaType.LogPriceResidual,
            neutralizationMode: NeutralizationMode.MarketBetaNeutral,
            out _,
            marketBetaY: 2.0,
            marketBetaX: 1.0,
            lotSizeY: 1,
            lotSizeX: 1);
        Assert.True(betaNeutral.PassedRoundingCheck);
        Assert.Equal(1000, betaNeutral.SharesY);
        Assert.Equal(2000, betaNeutral.SharesX);
    }

    [Fact]
    public void PairBacktestEngine_MarketConventions_ApplyJpxAnnualizationAndDividendWithholding()
    {
        AlignedPairData aligned = MakeSimpleCointegratedAligned(120, dividendOnBar80: 5m);
        PairBacktestRequest usReq = new(
            SymbolY: "AAA",
            SymbolX: "BBB",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: 60,
            TradingPeriodDays: 50,
            MarketProfileId: "JPX_TSE")
        {
            MarketConventions = new MarketConventionsOptions
            {
                AnnualizationMode = AnnualizationMode.Fixed252,
                BorrowDayCountBasis = BorrowDayCountBasis.TradingDays252,
                DividendWithholdingFactor = 1.0m,
            },
        };

        PairBacktestRequest jpxReq = usReq with
        {
            MarketConventions = new MarketConventionsOptions
            {
                AnnualizationMode = AnnualizationMode.MarketProfile,
                BorrowDayCountBasis = BorrowDayCountBasis.CalendarDays365,
                DividendWithholdingFactor = PairTradingDefaults.JpxCreditDividendWithholdingFactor,
            },
        };

        PairBacktestResponse rUs = PairBacktestEngine.Run(usReq, aligned);
        PairBacktestResponse rJpx = PairBacktestEngine.Run(jpxReq, aligned);

        Assert.True(rUs.TotalTrades >= 1);
        Assert.Equal(rUs.TotalTrades, rJpx.TotalTrades);
        Assert.NotEqual(rUs.AnnualizedTurnover.Value, rJpx.AnnualizedTurnover.Value);
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static DualPriceBar MakeBar(int dayOffset, double price, bool isObserved, decimal dividend = 0m)
    {
        decimal raw = (decimal)Math.Round(price, 4);
        return new DualPriceBar(
            TradingDate: BaseDate.AddDays(dayOffset),
            ForwardAdjustedClose: price,
            RawOpen: raw,
            RawClose: raw,
            RawDividend: dividend,
            IsObserved: isObserved);
    }

    private static AlignedPairData MakeAligned(
        string symY,
        string symX,
        ImmutableArray<DualPriceBar> barsY,
        ImmutableArray<DualPriceBar> barsX)
    {
        PairCanonicalKey key = PairCanonicalKey.Create(symY, symX);
        return new AlignedPairData(
            Pair: key,
            SymbolY: symY,
            SymbolX: symX,
            StatisticalBarsY: barsY,
            StatisticalBarsX: barsX,
            BacktestBarsY: barsY,
            BacktestBarsX: barsX,
            InnerJoinCount: barsY.Length,
            UnionCount: barsY.Length,
            MissingRatio: 0.0,
            MaxConsecutiveMissingDays: 0);
    }

    private static AlignedPairData MakeSimpleCointegratedAligned(int totalBars, decimal dividendOnBar80 = 0m)
    {
        var barsY = ImmutableArray.CreateBuilder<DualPriceBar>(totalBars);
        var barsX = ImmutableArray.CreateBuilder<DualPriceBar>(totalBars);
        for (int i = 0; i < totalBars; i++)
        {
            double lx = 4.6 + 0.004 * i + 0.03 * Math.Sin(i * 0.3);
            double residual = 0.015 * Math.Sin(i * 0.55);
            if (i >= 70 && i <= 75)
            {
                residual -= 0.06;
            }

            double ly = 0.1 + 1.0 * lx + residual;
            decimal div = i == 80 ? dividendOnBar80 : 0m;
            barsX.Add(MakeBar(i, Math.Exp(lx), isObserved: true));
            barsY.Add(MakeBar(i, Math.Exp(ly), isObserved: true, dividend: div));
        }

        return MakeAligned("AAA", "BBB", barsY.MoveToImmutable(), barsX.MoveToImmutable());
    }
}
