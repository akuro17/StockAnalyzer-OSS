#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairPhase2InfraAndSplitTests
{
    private static readonly DateOnly BaseDate = new(2025, 1, 2);

    // =========================================================================
    // 1. OlsCusumAccumulator vs OlsCusumKernel Bit-Equivalence & Default Safety
    // =========================================================================

    [Fact]
    public void OlsCusumAccumulator_MatchesOlsCusumKernel_BitwiseAcrossAllPrefixes()
    {
        double[] residuals = new double[120];
        for (int i = 0; i < residuals.Length; i++)
        {
            double drift = i >= 80 ? 0.045 * (i - 79) : 0.0;
            residuals[i] = 0.01 * Math.Sin(i * 0.37) + 0.004 * Math.Cos(i * 0.71) + drift;
        }

        OlsCusumAccumulator explicitNew = new();
        OlsCusumAccumulator defaultStruct = default;

        for (int i = 0; i < residuals.Length; i++)
        {
            explicitNew.Add(residuals[i]);
            defaultStruct.Add(residuals[i]);

            OlsCusumResult expected = OlsCusumKernel.Compute(residuals.AsSpan(0, i + 1));
            OlsCusumResult actualNew = explicitNew.Evaluate();
            OlsCusumResult actualDefault = defaultStruct.Evaluate();

            AssertCusumBitwiseEqual(expected, actualNew);
            AssertCusumBitwiseEqual(expected, actualDefault);
        }
    }

    [Fact]
    public void OlsCusumAccumulator_DistinguishesExplicitZeroDoF_FromDefaultStruct()
    {
        double[] residuals = { 0.12, -0.08, 0.15, -0.04, 0.09 };

        OlsCusumAccumulator defaultAcc = default;
        OlsCusumAccumulator explicitZeroAcc = new(0);

        for (int i = 0; i < residuals.Length; i++)
        {
            defaultAcc.Add(residuals[i]);
            explicitZeroAcc.Add(residuals[i]);
        }

        OlsCusumResult expectedDefault = OlsCusumKernel.Compute(residuals, OlsCusumKernel.DefaultDegreesOfFreedom);
        OlsCusumResult expectedZero = OlsCusumKernel.Compute(residuals, 0);

        AssertCusumBitwiseEqual(expectedDefault, defaultAcc.Evaluate());
        AssertCusumBitwiseEqual(expectedZero, explicitZeroAcc.Evaluate());
        Assert.NotEqual(
            BitConverter.DoubleToInt64Bits(defaultAcc.Evaluate().MaxStatistic.Value!.Value),
            BitConverter.DoubleToInt64Bits(explicitZeroAcc.Evaluate().MaxStatistic.Value!.Value));
    }

    [Fact]
    public void OlsCusumAccumulator_AddFiniteSkipsNonFinite_WhileAddFlagsNonFiniteInput()
    {
        OlsCusumAccumulator finiteOnly = new();
        finiteOnly.AddFinite(0.1);
        finiteOnly.AddFinite(double.NaN);
        finiteOnly.AddFinite(-0.2);
        finiteOnly.AddFinite(double.PositiveInfinity);
        finiteOnly.AddFinite(0.15);
        finiteOnly.AddFinite(-0.05);

        double[] expectedClean = { 0.1, -0.2, 0.15, -0.05 };
        AssertCusumBitwiseEqual(OlsCusumKernel.Compute(expectedClean), finiteOnly.Evaluate());

        OlsCusumAccumulator withNonFinite = new();
        withNonFinite.Add(0.1);
        withNonFinite.Add(double.NaN);
        withNonFinite.Add(-0.2);
        withNonFinite.Add(0.15);

        OlsCusumResult nonFiniteResult = withNonFinite.Evaluate();
        Assert.Equal(HonestValueStatus.Unassessed, nonFiniteResult.MaxStatistic.Status);
        Assert.Equal(OlsCusumKernel.NonFiniteInputReason, nonFiniteResult.MaxStatistic.Reason);
    }

    // =========================================================================
    // 2. PairSimulationWorkspace Rent, Explicit Init & Idempotent Dispose
    // =========================================================================

    [Fact]
    public void PairSimulationWorkspace_InitializesActiveSlicesAndDisposesIdempotently()
    {
        // Dirty pooled buffers to prove PairSimulationWorkspace clears/initializes active slices on rent.
        double[] dirtyDoubles = ArrayPool<double>.Shared.Rent(32);
        dirtyDoubles.AsSpan().Fill(999.5);
        ArrayPool<double>.Shared.Return(dirtyDoubles, clearArray: false);

        decimal[] dirtyDecimals = ArrayPool<decimal>.Shared.Rent(16);
        dirtyDecimals.AsSpan().Fill(12345.67m);
        ArrayPool<decimal>.Shared.Return(dirtyDecimals, clearArray: false);

        PairSimulationWorkspace workspace = new(totalBars: 20, tradingDays: 10, dynamicScratchLength: 8);
        try
        {
            Assert.Equal(20, workspace.SpreadSeries.Length);
            Assert.Equal(10, workspace.GrossEquities.Length);
            Assert.Equal(10, workspace.NetEquities.Length);
            Assert.Equal(10, workspace.GrossReturns.Length);
            Assert.Equal(10, workspace.NetReturns.Length);
            Assert.Equal(8, workspace.DynamicScratch.Length);

            for (int i = 0; i < workspace.SpreadSeries.Length; i++)
            {
                Assert.True(double.IsNaN(workspace.SpreadSeries[i]));
            }

            for (int i = 0; i < workspace.GrossEquities.Length; i++)
            {
                Assert.Equal(0m, workspace.GrossEquities[i]);
                Assert.Equal(0m, workspace.NetEquities[i]);
                Assert.Equal(0.0, workspace.GrossReturns[i]);
                Assert.Equal(0.0, workspace.NetReturns[i]);
            }

            for (int i = 0; i < workspace.DynamicScratch.Length; i++)
            {
                Assert.Equal(0.0, workspace.DynamicScratch[i]);
            }
        }
        finally
        {
            workspace.Dispose();
        }

        // Idempotent second Dispose must not throw.
        workspace.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _ = workspace.SpreadSeries.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PairSimulationWorkspace(-1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PairSimulationWorkspace(10, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PairSimulationWorkspace(10, 5, -1));
    }

    // =========================================================================
    // 3. PairPriceReconstructor postDateSplitMultiplier & Prefix Invariance
    // =========================================================================

    [Fact]
    public async Task PairPriceReconstructor_PostDateSplitMultiplier_PreservesPrefixInvarianceAndSplitFactorPropagation()
    {
        // Full series has a 2:1 split on day 3 and a 3:1 split on day 4 (cumulative post-day-2 multiplier = 2m * 3m = 6m).
        PairRawBar[] full =
        {
            MakeRawBar(BaseDate.AddDays(0), close: 20m, open: 19m, splitFactor: 0m, rawDividend: 0m),
            MakeRawBar(BaseDate.AddDays(1), close: 21m, open: 20m, splitFactor: 0m, rawDividend: 0.5m),
            MakeRawBar(BaseDate.AddDays(2), close: 22m, open: 21m, splitFactor: 0m, rawDividend: 0m),
            MakeRawBar(BaseDate.AddDays(3), close: 23m, open: 22m, splitFactor: 2m, rawDividend: 0m),
            MakeRawBar(BaseDate.AddDays(4), close: 24m, open: 23m, splitFactor: 3m, rawDividend: 0m),
        };

        ImmutableArray<DualPriceBar> fullDual = PairPriceReconstructor.ReconstructDualPrices(full);
        // Truncate at index 2 (exclusive afterDate = day 2): post-date splits are 2m * 3m = 6m.
        ImmutableArray<DualPriceBar> prefixDual = PairPriceReconstructor.ReconstructDualPrices(
            full.AsSpan(0, 3),
            strictPriceBasis: false,
            postDateSplitMultiplier: 6m);

        Assert.Equal(3, prefixDual.Length);
        for (int i = 0; i < prefixDual.Length; i++)
        {
            Assert.Equal(fullDual[i].TradingDate, prefixDual[i].TradingDate);
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(fullDual[i].ForwardAdjustedClose),
                BitConverter.DoubleToInt64Bits(prefixDual[i].ForwardAdjustedClose));
            Assert.Equal(fullDual[i].RawOpen, prefixDual[i].RawOpen);
            Assert.Equal(fullDual[i].RawClose, prefixDual[i].RawClose);
            Assert.Equal(fullDual[i].RawDividend, prefixDual[i].RawDividend);
            Assert.Equal(fullDual[i].SplitFactor, prefixDual[i].SplitFactor);
        }

        Assert.Equal(1m, fullDual[0].SplitFactor);
        Assert.Equal(2m, fullDual[3].SplitFactor);
        Assert.Equal(3m, fullDual[4].SplitFactor);

        // LOCF unobserved bar must strictly keep SplitFactor == 1m.
        PairRawBar[] rawX =
        {
            MakeRawBar(BaseDate.AddDays(0), close: 100m, open: 99m, splitFactor: 0m),
            MakeRawBar(BaseDate.AddDays(4), close: 105m, open: 104m, splitFactor: 2m),
        };

        AlignedPairData aligned = PairPriceReconstructor.AlignPairSeries(
            "AAA",
            full,
            "BBB",
            rawX,
            strictPriceBasis: false,
            postDateSplitMultiplierY: 1m,
            postDateSplitMultiplierX: 1m);

        Assert.Equal(5, aligned.BacktestBarsX.Length);
        Assert.False(aligned.BacktestBarsX[1].IsObserved);
        Assert.Equal(1m, aligned.BacktestBarsX[1].SplitFactor);
        Assert.True(aligned.BacktestBarsX[4].IsObserved);
        Assert.Equal(2m, aligned.BacktestBarsX[4].SplitFactor);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PairPriceReconstructor.ReconstructDualPrices(full, postDateSplitMultiplier: 0m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PairPriceReconstructor.ReconstructDualPrices(full, postDateSplitMultiplier: -2m));

        decimal emptyMultiplier = await EmptyPairRawBarSource.Instance.GetPostDateSplitMultiplierAsync("AAA", BaseDate);
        Assert.Equal(1m, emptyMultiplier);
    }

    [Fact]
    public async Task PairTradingService_NonStrictEndDate_CallsPostDateSplitMultiplierAcrossAllFourPaths()
    {
        DateOnly endDate = BaseDate.AddDays(69);
        var source = new RecordingPostSplitBarSource(BuildPostSplitPairBars(totalDays: 80, splitOnEndDate: 2m, splitAfterEndDate: 3m));
        var service = new PairTradingService(source);

        // 1. Screening
        await service.ScreenPairsAsync(new PairScreenRequest(["AAA", "BBB"], AsOfDate: endDate, RequireSameSector: false, StrictPriceBasis: false));
        Assert.Equal(new[] { ("AAA", endDate), ("BBB", endDate) }, source.MultiplierCalls);

        // 2. Spread analysis
        source.MultiplierCalls.Clear();
        await service.AnalyzePairSpreadAsync(new PairSpreadAnalysisRequest("AAA", "BBB", AsOfDate: endDate, StrictPriceBasis: false));
        Assert.Equal(new[] { ("AAA", endDate), ("BBB", endDate) }, source.MultiplierCalls);

        // 3. Backtest
        source.MultiplierCalls.Clear();
        await service.RunPairBacktestAsync(CreateRequest(20_000m, 0.0, 0.0) with { EndDate = endDate, StrictPriceBasis = false });
        Assert.Equal(new[] { ("AAA", endDate), ("BBB", endDate) }, source.MultiplierCalls);

        // 4. Risk evaluation (includes benchmark)
        source.MultiplierCalls.Clear();
        await service.EvaluatePairRisksAsync(new PairRiskEvaluationRequest("AAA", "BBB", BenchmarkSymbol: "CCC", AsOfDate: endDate) { StrictPriceBasis = false });
        Assert.Equal(new[] { ("AAA", endDate), ("BBB", endDate), ("CCC", endDate) }, source.MultiplierCalls);

        // Strict price basis must never combine ReadPairRawBarsAsync with GetPostDateSplitMultiplierAsync.
        source.MultiplierCalls.Clear();
        await service.AnalyzePairSpreadAsync(new PairSpreadAnalysisRequest("AAA", "BBB", AsOfDate: endDate, StrictPriceBasis: true));
        Assert.Empty(source.MultiplierCalls);

        // Null endDate has no post-date suffix to multiply.
        source.MultiplierCalls.Clear();
        await service.AnalyzePairSpreadAsync(new PairSpreadAnalysisRequest("AAA", "BBB", AsOfDate: null, StrictPriceBasis: false));
        Assert.Empty(source.MultiplierCalls);
    }

    [Fact]
    public async Task PairTradingService_NonStrictEndDate_UsesStrictExclusiveCutoffAndTreatsZeroSplitAsNoSplit()
    {
        DateOnly endDate = BaseDate.AddDays(69);
        // Split ON endDate (2m) is already reflected in bars <= endDate; only post-date split (3m) multiplies.
        // Zero split factors represent no split (1m) per yfinance schema convention.
        var source = new RecordingPostSplitBarSource(BuildPostSplitPairBars(totalDays: 80, splitOnEndDate: 2m, splitAfterEndDate: 3m));
        var service = new PairTradingService(source);

        // Verify strict date > endDate multiplier computed by source: 3m (not 2m * 3m = 6m).
        decimal multiplier = await source.GetPostDateSplitMultiplierAsync("AAA", endDate);
        Assert.Equal(3m, multiplier);

        // Negative split or overflow must propagate InvalidOperationException rather than silently falling back to 1m.
        var failingSource = new RecordingPostSplitBarSource(
            BuildPostSplitPairBars(totalDays: 80, splitOnEndDate: 0m, splitAfterEndDate: 0m),
            throwOnMultiplier: new InvalidOperationException("Negative stock split factor encountered."));
        var failingService = new PairTradingService(failingSource);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failingService.AnalyzePairSpreadAsync(new PairSpreadAnalysisRequest("AAA", "BBB", AsOfDate: endDate, StrictPriceBasis: false)));
    }

    // =========================================================================
    // 4. Step (-1) Held-Position Split/Reverse-Split Adjustment (All 6 Paths)
    // =========================================================================

    [Fact]
    public void BacktestEngine_StepMinus1_TwoForOneSplitWhileHolding_DoublesSharesHalvesEntryPriceWithZeroPhantomPnl()
    {
        (DualPriceBar[] barsY, DualPriceBar[] barsX) = BuildHeldPositionScenario(
            enterLongSpread: true,
            day2BarY: new DualPriceBar(
                BaseDate.AddDays(62),
                ForwardAdjustedClose: 100.0 * Math.Exp(-0.012),
                RawOpen: 50m,
                RawClose: 50m,
                RawDividend: 0m,
                IsObserved: true)
            {
                SplitFactor = 2m,
            },
            day3And4RawPriceY: 50m);

        PairBacktestResponse response = PairBacktestEngine.Run(
            CreateRequest(allocatedGrossCapital: 20_000m, oneWayCostBps: 0.0, annualBorrowRatePercent: 0.0),
            BuildAlignedData(barsY, barsX));

        Assert.Single(response.Trades);
        PairTradeRecord trade = response.Trades[0];
        Assert.Equal(PairPositionSide.LongYShortX, trade.Side);
        Assert.Equal(200, trade.SharesY);
        Assert.Equal(100, trade.SharesX);
        Assert.Equal(50m, trade.EntryPriceY);
        Assert.Equal(100m, trade.EntryPriceX);
        Assert.Equal(0m, trade.GrossPnl);
        Assert.Equal(0m, trade.NetPnl);
        Assert.DoesNotContain(PairBacktestEngine.SplitFractionalShareCashSettledWarning, response.Warnings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BacktestEngine_StepMinus1_OneForThreeReverseSplit_SettlesFractionalShareCausallyForLongAndShort(bool enterLongSpread)
    {
        decimal splitFactor = 1m / 3m;
        double direction = enterLongSpread ? -1.0 : 1.0;

        (DualPriceBar[] barsY, DualPriceBar[] barsX) = BuildHeldPositionScenario(
            enterLongSpread: enterLongSpread,
            day2BarY: new DualPriceBar(
                BaseDate.AddDays(62),
                ForwardAdjustedClose: 100.0 * Math.Exp(direction * 0.012),
                RawOpen: 330m,
                RawClose: 300m,
                RawDividend: 0m,
                IsObserved: true)
            {
                SplitFactor = splitFactor,
            },
            day3And4RawPriceY: 300m);

        PairBacktestResponse response = PairBacktestEngine.Run(
            CreateRequest(allocatedGrossCapital: 20_000m, oneWayCostBps: 10.0, annualBorrowRatePercent: 0.0),
            BuildAlignedData(barsY, barsX));

        Assert.Single(response.Trades);
        PairTradeRecord trade = response.Trades[0];
        Assert.Equal(33, trade.SharesY);
        Assert.Equal(100, trade.SharesX);
        Assert.Contains(PairBacktestEngine.SplitFractionalShareCashSettledWarning, response.Warnings);

        // 100 * (1/3) = 33.3333... -> q_frac = 1/3, entryPriceNew = 300m, P_settle = 330m -> +/-10m fractional PnL.
        // Remaining 33 shares exit at 300m == entryPriceNew (0 price PnL); leg X enters & exits at 100m (0 price PnL).
        decimal expectedGrossPnl = enterLongSpread ? 10m : -10m;
        Assert.InRange(trade.GrossPnl, expectedGrossPnl - 0.0001m, expectedGrossPnl + 0.0001m);
        Assert.Equal(trade.GrossPnl - trade.TransactionCosts - trade.BorrowCosts, trade.NetPnl);
        Assert.Equal(trade.GrossPnl, response.GrossTotalPnl.Value);
        Assert.Equal(trade.NetPnl, response.NetTotalPnl.Value);
    }

    [Fact]
    public void BacktestEngine_StepMinus1_ZeroShareReverseSplit_ForceClosesRemainingLegInSingleTrade()
    {
        decimal splitFactor = 1m / 3m;

        (DualPriceBar[] barsY, DualPriceBar[] barsX) = BuildHeldPositionScenario(
            enterLongSpread: true,
            day2BarY: new DualPriceBar(
                BaseDate.AddDays(62),
                ForwardAdjustedClose: 100.0 * Math.Exp(-0.012),
                RawOpen: 330m,
                RawClose: 330m,
                RawDividend: 0m,
                IsObserved: true)
            {
                SplitFactor = splitFactor,
            },
            day3And4RawPriceY: 330m);

        // AllocatedGrossCapital = 400m at 100m/share -> 2 shares Y and 2 shares X.
        // 1:3 reverse split on 2 shares -> Q_exact = 2/3, Q_new = 0, q_frac = 2/3 -> forced close on day 2 open.
        PairBacktestResponse response = PairBacktestEngine.Run(
            CreateRequest(allocatedGrossCapital: 400m, oneWayCostBps: 10.0, annualBorrowRatePercent: 0.0),
            BuildAlignedData(barsY, barsX));

        Assert.Single(response.Trades);
        PairTradeRecord trade = response.Trades[0];
        Assert.Equal(PairBacktestEngine.ReverseSplitZeroSharesReason, trade.ExitReason);
        Assert.Equal(BaseDate.AddDays(62), trade.ExitDate);
        Assert.Equal(0, trade.SharesY);
        Assert.Equal(2, trade.SharesX);
        Assert.Contains(PairBacktestEngine.SplitFractionalShareCashSettledWarning, response.Warnings);

        // Fractional PnL = +1 * (2/3) * (330 - 300) = +20m; leg X enters & exits at 100m (0 PnL).
        Assert.InRange(trade.GrossPnl, 19.9999m, 20.0001m);
        Assert.Equal(trade.GrossPnl - trade.TransactionCosts - trade.BorrowCosts, trade.NetPnl);
        Assert.Equal(trade.NetPnl, response.NetTotalPnl.Value);
    }

    [Fact]
    public void BacktestEngine_StepMinus1_ZeroShareReverseSplitWithUntradableOtherLeg_DefersForcedCloseToNextTradableOpen()
    {
        decimal splitFactor = 1m / 3m;

        (DualPriceBar[] barsY, DualPriceBar[] barsX) = BuildHeldPositionScenario(
            enterLongSpread: true,
            day2BarY: new DualPriceBar(
                BaseDate.AddDays(62),
                ForwardAdjustedClose: 100.0 * Math.Exp(-0.012),
                RawOpen: 330m,
                RawClose: 330m,
                RawDividend: 0m,
                IsObserved: true)
            {
                SplitFactor = splitFactor,
            },
            day3And4RawPriceY: 330m);

        // Leg X is unobserved (LOCF) on day 2, so the remaining 2-share short X leg cannot execute at day 2 open
        // and must defer with REVERSE_SPLIT_ZERO_SHARES to day 3 open (95m).
        barsX[62] = new DualPriceBar(
            BaseDate.AddDays(62),
            ForwardAdjustedClose: 100.0,
            RawOpen: null,
            RawClose: 100m,
            RawDividend: 0m,
            IsObserved: false)
        {
            SplitFactor = 1m,
        };
        barsX[63] = new DualPriceBar(
            BaseDate.AddDays(63),
            ForwardAdjustedClose: 100.0,
            RawOpen: 95m,
            RawClose: 95m,
            RawDividend: 0m,
            IsObserved: true)
        {
            SplitFactor = 1m,
        };

        PairBacktestResponse response = PairBacktestEngine.Run(
            CreateRequest(allocatedGrossCapital: 400m, oneWayCostBps: 10.0, annualBorrowRatePercent: 0.0),
            BuildAlignedData(barsY, barsX));

        Assert.Single(response.Trades);
        PairTradeRecord trade = response.Trades[0];
        Assert.Equal(PairBacktestEngine.ReverseSplitZeroSharesReason, trade.ExitReason);
        Assert.Equal(BaseDate.AddDays(63), trade.ExitDate);
        Assert.Equal(0, trade.SharesY);
        Assert.Equal(2, trade.SharesX);
        Assert.Contains(PairBacktestEngine.SplitFractionalShareCashSettledWarning, response.Warnings);

        // Fractional Y PnL = +1 * (2/3) * (330 - 300) = +20m; short X PnL = -1 * 2 * (95 - 100) = +10m; total = +30m.
        Assert.InRange(trade.GrossPnl, 29.9999m, 30.0001m);
        Assert.Equal(trade.GrossPnl - trade.TransactionCosts - trade.BorrowCosts, trade.NetPnl);
        Assert.Equal(trade.NetPnl, response.NetTotalPnl.Value);
    }

    [Fact]
    public void BacktestEngine_StepMinus1_NullRawOpenOnExSplitDate_UsesSplitAdjustedPriorCloseWithoutCloseLookahead()
    {
        decimal splitFactor = 1m / 3m;

        (DualPriceBar[] barsY, DualPriceBar[] barsX) = BuildHeldPositionScenario(
            enterLongSpread: true,
            day2BarY: new DualPriceBar(
                BaseDate.AddDays(62),
                ForwardAdjustedClose: 100.0 * Math.Exp(-0.012),
                RawOpen: null,
                RawClose: 450m,
                RawDividend: 0m,
                IsObserved: true)
            {
                SplitFactor = splitFactor,
            },
            day3And4RawPriceY: 300m);

        PairBacktestResponse response = PairBacktestEngine.Run(
            CreateRequest(allocatedGrossCapital: 20_000m, oneWayCostBps: 0.0, annualBorrowRatePercent: 0.0),
            BuildAlignedData(barsY, barsX));

        Assert.Single(response.Trades);
        PairTradeRecord trade = response.Trades[0];
        Assert.Equal(33, trade.SharesY);
        Assert.Contains(PairBacktestEngine.SplitFractionalShareCashSettledWarning, response.Warnings);

        // Causal fallback settle price = priorValidRawClose (100m) / (1/3) = 300m == adjustedEntryPrice (300m),
        // ignoring today's RawClose (450m), so fractional PnL is 0m and remaining 33 shares exit at 300m -> total GrossPnl = 0m.
        Assert.InRange(trade.GrossPnl, -0.0001m, 0.0001m);
        Assert.Equal(trade.GrossPnl, response.GrossTotalPnl.Value);
    }

    [Fact]
    public void BacktestEngine_StepMinus1_ExSplitDate_CancelsPendingEntryOrder()
    {
        (DualPriceBar[] barsY, DualPriceBar[] barsX) = BuildHeldPositionScenario(
            enterLongSpread: true,
            day2BarY: new DualPriceBar(
                BaseDate.AddDays(62),
                ForwardAdjustedClose: 100.0,
                RawOpen: 50m,
                RawClose: 50m,
                RawDividend: 0m,
                IsObserved: true)
            {
                SplitFactor = 1m,
            },
            day3And4RawPriceY: 50m);

        // Place 2:1 split directly on day 1 (t = 61) when the entry scheduled at t = 60 would fill.
        barsY[61] = new DualPriceBar(
            BaseDate.AddDays(61),
            ForwardAdjustedClose: 100.0,
            RawOpen: 50m,
            RawClose: 50m,
            RawDividend: 0m,
            IsObserved: true)
        {
            SplitFactor = 2m,
        };

        PairBacktestResponse response = PairBacktestEngine.Run(
            CreateRequest(allocatedGrossCapital: 20_000m, oneWayCostBps: 0.0, annualBorrowRatePercent: 0.0),
            BuildAlignedData(barsY, barsX));

        Assert.Contains(PairBacktestEngine.PendingEntryCancelledOnExSplitDateWarning, response.Warnings);
        Assert.Empty(response.Trades);
    }

    [Fact]
    public void BacktestEngine_StepMinus1_NonPositiveObservedSplitAndDefaultDualPriceBar_TriggerGuardWithoutDivideByZero()
    {
        // Case A: Observed bar with SplitFactor == 0m while holding -> INVALID_SPLIT_FACTOR_OR_OVERFLOW + DataFaultEmergencyExit.
        (DualPriceBar[] barsY, DualPriceBar[] barsX) = BuildHeldPositionScenario(
            enterLongSpread: true,
            day2BarY: default(DualPriceBar) with
            {
                TradingDate = BaseDate.AddDays(62),
                ForwardAdjustedClose = 100.0 * Math.Exp(-0.012),
                RawOpen = 100m,
                RawClose = 100m,
                RawDividend = 0m,
                IsObserved = true,
            },
            day3And4RawPriceY: 100m);

        PairBacktestResponse invalidObservedResponse = PairBacktestEngine.Run(
            CreateRequest(allocatedGrossCapital: 20_000m, oneWayCostBps: 0.0, annualBorrowRatePercent: 0.0),
            BuildAlignedData(barsY, barsX));

        Assert.Contains(PairBacktestEngine.InvalidSplitFactorOrOverflowWarning, invalidObservedResponse.Warnings);
        Assert.Single(invalidObservedResponse.Trades);
        Assert.Equal(
            PairStateMachine.GetExitReasonCode(PairPendingExitPriority.DataFaultEmergencyExit),
            invalidObservedResponse.Trades[0].ExitReason);

        // Case B: Unobserved default(DualPriceBar) (SplitFactor == 0m, IsObserved == false) must never throw DivideByZeroException.
        (DualPriceBar[] barsYDefault, DualPriceBar[] barsXDefault) = BuildHeldPositionScenario(
            enterLongSpread: true,
            day2BarY: default(DualPriceBar) with { TradingDate = BaseDate.AddDays(62) },
            day3And4RawPriceY: 100m);

        PairBacktestResponse defaultBarResponse = PairBacktestEngine.Run(
            CreateRequest(allocatedGrossCapital: 20_000m, oneWayCostBps: 0.0, annualBorrowRatePercent: 0.0),
            BuildAlignedData(barsYDefault, barsXDefault));

        Assert.Single(defaultBarResponse.Trades);
        Assert.Equal(
            PairStateMachine.GetExitReasonCode(PairPendingExitPriority.DataFaultEmergencyExit),
            defaultBarResponse.Trades[0].ExitReason);
    }

    [Fact]
    public void BacktestEngine_StepMinus1_LocfUnobservedBar_DoesNotApplySplitAdjustment()
    {
        (DualPriceBar[] barsY, DualPriceBar[] barsX) = BuildHeldPositionScenario(
            enterLongSpread: true,
            day2BarY: new DualPriceBar(
                BaseDate.AddDays(62),
                ForwardAdjustedClose: 100.0 * Math.Exp(-0.012),
                RawOpen: null,
                RawClose: 100m,
                RawDividend: 0m,
                IsObserved: false)
            {
                SplitFactor = 2m,
            },
            day3And4RawPriceY: 100m);

        PairBacktestResponse response = PairBacktestEngine.Run(
            CreateRequest(allocatedGrossCapital: 20_000m, oneWayCostBps: 0.0, annualBorrowRatePercent: 0.0),
            BuildAlignedData(barsY, barsX));

        Assert.Single(response.Trades);
        PairTradeRecord trade = response.Trades[0];
        Assert.Equal(100, trade.SharesY);
        Assert.Equal(100m, trade.EntryPriceY);
        Assert.DoesNotContain(PairBacktestEngine.SplitFractionalShareCashSettledWarning, response.Warnings);
        Assert.DoesNotContain(PairBacktestEngine.InvalidSplitFactorOrOverflowWarning, response.Warnings);
    }

    // =========================================================================
    // Test Helpers
    // =========================================================================

    private static PairRawBar MakeRawBar(
        DateOnly date,
        decimal close,
        decimal? open = null,
        decimal? splitFactor = 0m,
        decimal? rawDividend = 0m) =>
        new PairRawBar(
            TradingDate: date,
            RawOpen: open,
            RawHigh: close,
            RawLow: close,
            RawClose: close,
            Volume: 1_000L,
            SplitFactor: splitFactor,
            RawDividend: rawDividend);

    private static PairBacktestRequest CreateRequest(
        decimal allocatedGrossCapital,
        double oneWayCostBps,
        double annualBorrowRatePercent) =>
        new PairBacktestRequest(
            SymbolY: "AAA",
            SymbolX: "BBB",
            StartDate: null,
            EndDate: null,
            FormationLookbackDays: 60,
            TradingPeriodDays: 10,
            ZScoreWindow: 20,
            EntryZ: 2.0,
            ExitZ: 0.5,
            StopZ: 3.5,
            BiasZ: 1.0,
            CooldownTradingDays: 2,
            MaxHoldingTradingDays: 20,
            AllocatedGrossCapital: allocatedGrossCapital,
            CapitalBaseMode: PairCapitalBaseMode.GrossNotional,
            RiskFreeRateAnnualPercent: 0.0,
            OneWayCostBps: oneWayCostBps,
            AnnualBorrowRatePercent: annualBorrowRatePercent,
            LotSizeYOverride: 1,
            LotSizeXOverride: 1,
            IncludeDelayedCloseRobustnessTest: false);

    private static (DualPriceBar[] BarsY, DualPriceBar[] BarsX) BuildHeldPositionScenario(
        bool enterLongSpread,
        DualPriceBar day2BarY,
        decimal day3And4RawPriceY)
    {
        const int formationDays = 60;
        const int totalBars = 65;
        double direction = enterLongSpread ? -1.0 : 1.0;

        DualPriceBar[] barsY = new DualPriceBar[totalBars];
        DualPriceBar[] barsX = new DualPriceBar[totalBars];

        // Paired formation bars guarantee sum(eps) == 0 and sum(dx * eps) == 0,
        // yielding exact formation OLS intercept = 0 and hedgeRatio = 1.
        for (int i = 0; i < formationDays; i++)
        {
            int pairIndex = i / 2;
            double xPrice = 100.0 * Math.Exp(0.05 * Math.Sin(pairIndex * 0.4));
            double eps = (i % 2 == 0) ? 0.005 : -0.005;
            double yPrice = xPrice * Math.Exp(eps);

            DateOnly date = BaseDate.AddDays(i);
            barsX[i] = new DualPriceBar(date, xPrice, 100m, 100m, 0m, IsObserved: true) { SplitFactor = 1m };
            barsY[i] = new DualPriceBar(date, yPrice, 100m, 100m, 0m, IsObserved: true) { SplitFactor = 1m };
        }

        // t = 60 (trading day 0): signal triggers entry (|Z| ~ 2.34 in (2.0, 3.5)).
        double signalY = 100.0 * Math.Exp(direction * 0.012);
        barsX[60] = new DualPriceBar(BaseDate.AddDays(60), 100.0, 100m, 100m, 0m, IsObserved: true) { SplitFactor = 1m };
        barsY[60] = new DualPriceBar(BaseDate.AddDays(60), signalY, 100m, 100m, 0m, IsObserved: true) { SplitFactor = 1m };

        // t = 61 (trading day 1): entry executes at open (100m / 100m); spread remains wide to hold.
        barsX[61] = new DualPriceBar(BaseDate.AddDays(61), 100.0, 100m, 100m, 0m, IsObserved: true) { SplitFactor = 1m };
        barsY[61] = new DualPriceBar(BaseDate.AddDays(61), signalY, 100m, 100m, 0m, IsObserved: true) { SplitFactor = 1m };

        // t = 62 (trading day 2): scenario-specific ex-split / fault / LOCF bar.
        barsX[62] = new DualPriceBar(BaseDate.AddDays(62), 100.0, 100m, 100m, 0m, IsObserved: true) { SplitFactor = 1m };
        barsY[62] = day2BarY;

        // t = 63 (trading day 3): spread mean-reverts to 0 -> schedules normal exit for t = 64 open.
        barsX[63] = new DualPriceBar(BaseDate.AddDays(63), 100.0, 100m, 100m, 0m, IsObserved: true) { SplitFactor = 1m };
        barsY[63] = new DualPriceBar(BaseDate.AddDays(63), 100.0, day3And4RawPriceY, day3And4RawPriceY, 0m, IsObserved: true) { SplitFactor = 1m };

        // t = 64 (trading day 4): exit executes at open.
        barsX[64] = new DualPriceBar(BaseDate.AddDays(64), 100.0, 100m, 100m, 0m, IsObserved: true) { SplitFactor = 1m };
        barsY[64] = new DualPriceBar(BaseDate.AddDays(64), 100.0, day3And4RawPriceY, day3And4RawPriceY, 0m, IsObserved: true) { SplitFactor = 1m };

        return (barsY, barsX);
    }

    private static AlignedPairData BuildAlignedData(DualPriceBar[] barsY, DualPriceBar[] barsX)
    {
        ImmutableArray<DualPriceBar> yArr = ImmutableArray.Create(barsY);
        ImmutableArray<DualPriceBar> xArr = ImmutableArray.Create(barsX);
        return new AlignedPairData(
            Pair: PairCanonicalKey.Create("AAA", "BBB"),
            SymbolY: "AAA",
            SymbolX: "BBB",
            StatisticalBarsY: yArr,
            StatisticalBarsX: xArr,
            BacktestBarsY: yArr,
            BacktestBarsX: xArr,
            InnerJoinCount: yArr.Length,
            UnionCount: yArr.Length,
            MissingRatio: 0.0,
            MaxConsecutiveMissingDays: 0);
    }

    private static void AssertCusumBitwiseEqual(OlsCusumResult expected, OlsCusumResult actual)
    {
        Assert.Equal(expected.SampleSize, actual.SampleSize);
        Assert.Equal(expected.IsRegimeBroken, actual.IsRegimeBroken);
        Assert.Equal(expected.MaxStatistic.Status, actual.MaxStatistic.Status);
        Assert.Equal(expected.MaxStatistic.Reason, actual.MaxStatistic.Reason);
        Assert.Equal(expected.PValue.Status, actual.PValue.Status);
        Assert.Equal(expected.PValue.Reason, actual.PValue.Reason);

        if (expected.MaxStatistic.HasValue)
        {
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(expected.MaxStatistic.Value!.Value),
                BitConverter.DoubleToInt64Bits(actual.MaxStatistic.Value!.Value));
        }

        if (expected.PValue.HasValue)
        {
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(expected.PValue.Value!.Value),
                BitConverter.DoubleToInt64Bits(actual.PValue.Value!.Value));
        }
    }

    private static Dictionary<string, ImmutableArray<PairRawBar>> BuildPostSplitPairBars(
        int totalDays,
        decimal splitOnEndDate,
        decimal splitAfterEndDate)
    {
        var result = new Dictionary<string, ImmutableArray<PairRawBar>>(StringComparer.Ordinal);
        foreach (string symbol in new[] { "AAA", "BBB", "CCC" })
        {
            var bars = new PairRawBar[totalDays];
            decimal scale = symbol == "AAA" ? 100m : (symbol == "BBB" ? 50m : 200m);
            for (int i = 0; i < totalDays; i++)
            {
                decimal split = i == 69 ? splitOnEndDate : (i == 72 ? splitAfterEndDate : 0m);
                decimal price = scale + (i * 0.1m) + (decimal)(Math.Sin(i * 0.3) * 0.5);
                bars[i] = MakeRawBar(BaseDate.AddDays(i), close: price, open: price, splitFactor: split, rawDividend: 0m);
            }

            result[symbol] = ImmutableArray.Create(bars);
        }

        return result;
    }

    private sealed class RecordingPostSplitBarSource : IPairRawBarSource
    {
        private readonly Dictionary<string, ImmutableArray<PairRawBar>> _bars;
        private readonly Exception? _throwOnMultiplier;

        public RecordingPostSplitBarSource(
            Dictionary<string, ImmutableArray<PairRawBar>> bars,
            Exception? throwOnMultiplier = null)
        {
            _bars = bars;
            _throwOnMultiplier = throwOnMultiplier;
        }

        public List<(string Symbol, DateOnly AfterDateExclusive)> MultiplierCalls { get; } = new();

        public Task<ImmutableArray<PairRawBar>> ReadPairRawBarsAsync(
            string symbol,
            DateOnly? startDate = null,
            DateOnly? endDate = null,
            CancellationToken cancellationToken = default)
        {
            if (!_bars.TryGetValue(symbol, out ImmutableArray<PairRawBar> all))
            {
                return Task.FromResult(ImmutableArray<PairRawBar>.Empty);
            }

            var filtered = ImmutableArray.CreateBuilder<PairRawBar>();
            for (int i = 0; i < all.Length; i++)
            {
                PairRawBar bar = all[i];
                if (startDate.HasValue && bar.TradingDate < startDate.Value)
                {
                    continue;
                }

                if (endDate.HasValue && bar.TradingDate > endDate.Value)
                {
                    continue;
                }

                filtered.Add(bar);
            }

            return Task.FromResult(filtered.ToImmutable());
        }

        public Task<decimal> GetPostDateSplitMultiplierAsync(
            string symbol,
            DateOnly afterDateExclusive,
            CancellationToken cancellationToken = default)
        {
            MultiplierCalls.Add((symbol, afterDateExclusive));
            if (_throwOnMultiplier is not null)
            {
                throw _throwOnMultiplier;
            }

            if (!_bars.TryGetValue(symbol, out ImmutableArray<PairRawBar> all))
            {
                return Task.FromResult(1m);
            }

            decimal multiplier = 1m;
            for (int i = 0; i < all.Length; i++)
            {
                PairRawBar bar = all[i];
                if (bar.TradingDate <= afterDateExclusive)
                {
                    continue;
                }

                if (bar.SplitFactor is < 0m)
                {
                    throw new InvalidOperationException("Negative stock split factor encountered.");
                }

                if (bar.SplitFactor is > 0m and not 1m)
                {
                    checked
                    {
                        multiplier *= bar.SplitFactor.Value;
                    }
                }
            }

            return Task.FromResult(multiplier);
        }
    }
}
