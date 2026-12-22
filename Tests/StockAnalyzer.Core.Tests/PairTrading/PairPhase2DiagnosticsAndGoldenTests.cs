#nullable enable

using System;
using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairPhase2DiagnosticsAndGoldenTests
{
    private const double GoldenTolerance = 1e-8;
    private const double BertramTolerance = 1e-7;

    private static JsonDocument LoadGoldenDocument()
    {
        string path = Path.Combine(
            AppContext.BaseDirectory,
            "Assets",
            "PairTrading",
            "phase2a_reference_golden.json");
        if (!File.Exists(path))
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8; i++)
            {
                string candidate = Path.Combine(dir, "Tests", "StockAnalyzer.Core.Tests", "Assets", "PairTrading", "phase2a_reference_golden.json");
                if (File.Exists(candidate))
                {
                    path = candidate;
                    break;
                }

                DirectoryInfo? parent = Directory.GetParent(dir);
                if (parent is null)
                {
                    break;
                }

                dir = parent.FullName;
            }
        }

        Assert.True(File.Exists(path), $"Golden asset not found: {path}");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    private static double[] ReadDoubleArray(JsonElement arrayElement)
    {
        int len = arrayElement.GetArrayLength();
        double[] values = new double[len];
        int i = 0;
        foreach (JsonElement elem in arrayElement.EnumerateArray())
        {
            values[i++] = elem.GetDouble();
        }

        return values;
    }

    [Fact]
    public void GoldenReference_MacKinnonCt_KpssCt_HolmBonferroni_MatchPython()
    {
        using JsonDocument doc = LoadGoldenDocument();

        JsonElement mk = doc.RootElement.GetProperty("macKinnonCt");
        double cv5 = MacKinnonTables.GetCriticalValue(
            mk.GetProperty("variablesN").GetInt32(),
            MacKinnonSignificanceLevel.FivePercent,
            mk.GetProperty("sampleSizeT").GetInt32(),
            DeterministicTrendMode.ConstantAndTrend);
        Assert.InRange(Math.Abs(cv5 - mk.GetProperty("expectedCriticalValue5Percent").GetDouble()), 0.0, GoldenTolerance);

        JsonElement kpss = doc.RootElement.GetProperty("kpssCt");
        double[] kpssSeries = ReadDoubleArray(kpss.GetProperty("series"));
        KpssResult kpssResult = KpssKernel.ComputeTrendStationarity(kpssSeries);
        Assert.Equal(kpss.GetProperty("expectedBandwidth").GetInt32(), kpssResult.Bandwidth);
        Assert.True(kpssResult.Statistic.HasValue);
        Assert.InRange(
            Math.Abs(kpssResult.Statistic.Value!.Value - kpss.GetProperty("expectedStatistic").GetDouble()),
            0.0,
            GoldenTolerance);

        JsonElement holm = doc.RootElement.GetProperty("holmBonferroni");
        double[] rawPs = ReadDoubleArray(holm.GetProperty("rawPValues"));
        double[] expAdj = ReadDoubleArray(holm.GetProperty("expectedAdjustedInOriginalOrder"));
        double[] adj = HolmBonferroniKernel.AdjustInOriginalOrder(rawPs);
        Assert.Equal(expAdj.Length, adj.Length);
        for (int i = 0; i < expAdj.Length; i++)
        {
            Assert.InRange(Math.Abs(adj[i] - expAdj[i]), 0.0, GoldenTolerance);
        }
    }

    [Fact]
    public void GoldenReference_BertramExpectedReturn_And_BertramSharpe_MatchMpmath()
    {
        using JsonDocument doc = LoadGoldenDocument();

        JsonElement er = doc.RootElement.GetProperty("bertramExpectedReturn");
        BertramThresholdResult erResult = BertramThresholdKernel.ComputeOptimalThreshold(
            OptimalThresholdMethod.BertramExpectedReturn,
            SpreadFormulaType.LogPriceResidual,
            theta: er.GetProperty("theta").GetDouble(),
            sigmaEq: er.GetProperty("sigmaEq").GetDouble(),
            hedgeRatio: er.GetProperty("hedgeRatio").GetDouble(),
            oneWayCostBps: er.GetProperty("oneWayCostBps").GetDouble());

        Assert.Equal(HonestValueStatus.Calculated, erResult.DimensionlessCost.Status);
        Assert.Equal(HonestValueStatus.Calculated, erResult.OptimalEntryZ.Status);
        Assert.InRange(Math.Abs(erResult.DimensionlessCost.Value!.Value - er.GetProperty("expectedDimensionlessCost").GetDouble()), 0.0, BertramTolerance);
        Assert.InRange(Math.Abs(erResult.OptimalEntryZ.Value!.Value - er.GetProperty("expectedOptimalEntryZ").GetDouble()), 0.0, BertramTolerance);
        Assert.InRange(Math.Abs(erResult.ExpectedTradeDurationDays.Value!.Value - er.GetProperty("expectedDurationDays").GetDouble()), 0.0, 1e-5);
        Assert.InRange(Math.Abs(erResult.ExpectedObjectiveValue.Value!.Value - er.GetProperty("expectedObjectiveValue").GetDouble()), 0.0, BertramTolerance);

        JsonElement sr = doc.RootElement.GetProperty("bertramSharpe");
        BertramThresholdResult srResult = BertramThresholdKernel.ComputeOptimalThreshold(
            OptimalThresholdMethod.BertramSharpe,
            SpreadFormulaType.LogPriceResidual,
            theta: sr.GetProperty("theta").GetDouble(),
            sigmaEq: sr.GetProperty("sigmaEq").GetDouble(),
            hedgeRatio: sr.GetProperty("hedgeRatio").GetDouble(),
            oneWayCostBps: sr.GetProperty("oneWayCostBps").GetDouble(),
            riskFreeRateAnnualPercent: sr.GetProperty("riskFreeRateAnnualPercent").GetDouble(),
            tradingDaysPerYear: sr.GetProperty("tradingDaysPerYear").GetInt32());

        Assert.Equal(HonestValueStatus.Calculated, srResult.OptimalEntryZ.Status);
        Assert.InRange(Math.Abs(srResult.OptimalEntryZ.Value!.Value - sr.GetProperty("expectedOptimalEntryZ").GetDouble()), 0.0, 1e-5);
        Assert.InRange(Math.Abs(srResult.ExpectedTradeDurationDays.Value!.Value - sr.GetProperty("expectedDurationDays").GetDouble()), 0.0, 1e-4);
        Assert.InRange(Math.Abs(srResult.ExpectedObjectiveValue.Value!.Value - sr.GetProperty("expectedObjectiveValue").GetDouble()), 0.0, 1e-5);
    }

    [Fact]
    public void BertramThresholdKernel_EnforcesStrictPositiveCost_NonLogFormula_AndDoubleOverflowCap()
    {
        // Zero transaction cost yields no finite optimal threshold -> Unassessed(BertramCostExceedsDomain).
        BertramThresholdResult zeroCost = BertramThresholdKernel.ComputeOptimalThreshold(
            OptimalThresholdMethod.BertramExpectedReturn,
            SpreadFormulaType.LogPriceResidual,
            theta: 0.08,
            sigmaEq: 0.04,
            hedgeRatio: 1.0,
            oneWayCostBps: 0.0);
        Assert.Equal(HonestValueStatus.Unassessed, zeroCost.OptimalEntryZ.Status);
        Assert.Equal(PairTradingReasonCodes.BertramCostExceedsDomain, zeroCost.OptimalEntryZ.Reason);

        // Non-log spread formula -> NotApplicable(BertramRequiresLogPriceResidual).
        BertramThresholdResult nonLog = BertramThresholdKernel.ComputeOptimalThreshold(
            OptimalThresholdMethod.BertramExpectedReturn,
            SpreadFormulaType.PriceRatio,
            theta: 0.08,
            sigmaEq: 0.04,
            hedgeRatio: 1.0,
            oneWayCostBps: 15.0);
        Assert.Equal(HonestValueStatus.NotApplicable, nonLog.OptimalEntryZ.Status);
        Assert.Equal(PairTradingReasonCodes.BertramRequiresLogPriceResidual, nonLog.OptimalEntryZ.Reason);

        // Overflow guard strictly below exp(0.5 * a^2) overflow (a ~= 37.677).
        Assert.True(double.IsNaN(BertramThresholdKernel.ComputeExpectedCycleTimeDimensionless(37.5)));
        Assert.True(double.IsNaN(BertramThresholdKernel.ComputeExpectedCycleTimeDimensionless(50.0)));
        Assert.True(double.IsFinite(BertramThresholdKernel.ComputeExpectedCycleTimeDimensionless(3.0)));
    }

    [Fact]
    public void GoldenReference_Dsr_And_ClosedSetReasonCodes_MatchSpecification()
    {
        using JsonDocument doc = LoadGoldenDocument();
        JsonElement dsrElem = doc.RootElement.GetProperty("dsr");
        double[] returns = ReadDoubleArray(dsrElem.GetProperty("dailyReturns"));

        DsrResult dsr = DsrAndPlaceboKernel.ComputeDsr(
            returns,
            trialCount: dsrElem.GetProperty("trialCount").GetInt32(),
            trialSharpeVariance: dsrElem.GetProperty("trialSharpeVariance").GetDouble());

        Assert.Equal(HonestValueStatus.Calculated, dsr.DeflatedSharpeRatio.Status);
        Assert.InRange(Math.Abs(dsr.ObservedDailySharpe.Value!.Value - dsrElem.GetProperty("expectedObservedDailySharpe").GetDouble()), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(dsr.SampleSkewness.Value!.Value - dsrElem.GetProperty("expectedSampleSkewness").GetDouble()), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(dsr.SampleExcessKurtosis.Value!.Value - dsrElem.GetProperty("expectedSampleExcessKurtosis").GetDouble()), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(dsr.BenchmarkSharpeThreshold.Value!.Value - dsrElem.GetProperty("expectedBenchmarkSharpeThreshold").GetDouble()), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(dsr.DeflatedSharpeRatio.Value!.Value - dsrElem.GetProperty("expectedDeflatedSharpeRatio").GetDouble()), 0.0, GoldenTolerance);

        // Locked OD-03 reason code: trialCount >= 2, no trialSharpeVariance, < 2 valid placebo Sharpes.
        DsrResult missingVar = DsrAndPlaceboKernel.ComputeDsr(returns, trialCount: 10, trialSharpeVariance: null);
        Assert.Equal(HonestValueStatus.Unassessed, missingVar.DeflatedSharpeRatio.Status);
        Assert.Equal(PairTradingReasonCodes.TrialSharpeVarianceRequired, missingVar.DeflatedSharpeRatio.Reason);

        // Single trial reduces to PSR (SR_0 = 0).
        DsrResult singleTrial = DsrAndPlaceboKernel.ComputeDsr(returns, trialCount: 1);
        Assert.Equal(HonestValueStatus.Parameterized, singleTrial.TrialCount.Status);
        Assert.Equal(PairTradingReasonCodes.DsrSingleTrialPsrEquivalent, singleTrial.TrialCount.Reason);
    }

    [Fact]
    public void PlaceboKernel_ProducesDeterministicSeedAndRejectsSmallUniverse()
    {
        PairCanonicalKey pair = PairCanonicalKey.Create("AAA", "BBB");
        DateOnly start = new(2024, 1, 2);
        DateOnly end = new(2024, 12, 31);

        ulong seed1 = DsrAndPlaceboKernel.ComputeDeterministicPlaceboSeed(pair, start, end);
        ulong seed2 = DsrAndPlaceboKernel.ComputeDeterministicPlaceboSeed(PairCanonicalKey.Create("BBB", "AAA"), start, end);
        Assert.Equal(seed1, seed2);

        PlaceboTestResult tooSmall = DsrAndPlaceboKernel.ComputePlaceboResult(
            observedSharpe: HonestValue<double?>.Calculated(1.2),
            validPlaceboSharpes: ReadOnlySpan<double>.Empty,
            requestedIterations: 10,
            universePairCount: 5,
            seedUsed: seed1);
        Assert.Equal(HonestValueStatus.Unassessed, tooSmall.EmpiricalPValue.Status);
        Assert.Equal(PairTradingReasonCodes.InsufficientPlaceboUniverse, tooSmall.EmpiricalPValue.Reason);
    }

    [Fact]
    public void GoldenReference_VolatilityRegimesR7_MatchesPython()
    {
        using JsonDocument doc = LoadGoldenDocument();
        JsonElement vol = doc.RootElement.GetProperty("volatilityRegimesR7");
        double[] returns = ReadDoubleArray(vol.GetProperty("dailyReturns"));

        VolatilityRegimeDiagnostics result = PairBacktestMetricsCalculator.ComputeVolatilityRegimesR7(returns);
        Assert.Equal(HonestValueStatus.Calculated, result.LowerTertileThreshold.Status);
        Assert.Equal(HonestValueStatus.Calculated, result.UpperTertileThreshold.Status);
        Assert.InRange(Math.Abs(result.LowerTertileThreshold.Value!.Value - vol.GetProperty("expectedLowerTertile").GetDouble()), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(result.UpperTertileThreshold.Value!.Value - vol.GetProperty("expectedUpperTertile").GetDouble()), 0.0, GoldenTolerance);
        Assert.Equal(3, result.Buckets.Length);
        Assert.Equal(vol.GetProperty("expectedLowCount").GetInt32(), result.Buckets[0].ObservationCount);
        Assert.Equal(vol.GetProperty("expectedMidCount").GetInt32(), result.Buckets[1].ObservationCount);
        Assert.Equal(vol.GetProperty("expectedHighCount").GetInt32(), result.Buckets[2].ObservationCount);
    }

    [Fact]
    public void BreakEvenOneWayCostBps_MatchesHandComputedBothLegsEntryAndExit()
    {
        // Hand calculation:
        //   Leg Y entry: 100 shares * $100 = $10,000; exit: 100 shares * $106 = $10,600 (gross +$600)
        //   Leg X entry: 200 shares * $50  = $10,000; exit: 200 shares * $51  = $10,200 (gross -$200)
        //   Net dividends = +$50 -> pre-cost grossTotalPnlIncludingDividends = $600 - $200 + $50 = $450
        //   Borrow fee = $50 -> preCostPnl = $450 - $50 = $400
        //   totalOneWayNotional (both legs, entry + exit) = 10,000 + 10,600 + 10,000 + 10,200 = $40,800
        //   breakEvenBps = (400 / 40_800) * 10_000 = 98.03921568627450980392156863m bps
        decimal expected = (400m / 40_800m) * 10_000m;
        HonestValue<decimal?> result = PairBacktestMetricsCalculator.ComputeBreakEvenOneWayCostBps(
            grossTotalPnlIncludingDividends: 450m,
            totalBorrowCost: 50m,
            totalOneWayNotional: 40_800m);
        Assert.Equal(HonestValueStatus.Calculated, result.Status);
        Assert.Equal(expected, result.Value!.Value);

        // Non-positive pre-cost PnL -> Unassessed(NonPositivePreTransactionPnl).
        HonestValue<decimal?> nonPos = PairBacktestMetricsCalculator.ComputeBreakEvenOneWayCostBps(40m, 50m, 40_800m);
        Assert.Equal(HonestValueStatus.Unassessed, nonPos.Status);
        Assert.Equal(PairTradingReasonCodes.NonPositivePreTransactionPnl, nonPos.Reason);

        // Zero notional -> Unassessed(NoCompletedTrades).
        HonestValue<decimal?> noTrades = PairBacktestMetricsCalculator.ComputeBreakEvenOneWayCostBps(100m, 0m, 0m);
        Assert.Equal(HonestValueStatus.Unassessed, noTrades.Status);
        Assert.Equal(PairTradingReasonCodes.NoCompletedTrades, noTrades.Reason);

        // Cost-dependent threshold active -> NotApplicable(CostDependentThresholdNonMonotonic).
        HonestValue<decimal?> costDep = PairBacktestMetricsCalculator.ComputeBreakEvenOneWayCostBps(
            450m, 50m, 40_800m, costDependentThresholdActive: true);
        Assert.Equal(HonestValueStatus.NotApplicable, costDep.Status);
        Assert.Equal(PairTradingReasonCodes.CostDependentThresholdNonMonotonic, costDep.Reason);

        // Decimal overflow -> Unassessed(NumericOverflow).
        HonestValue<decimal?> overflow = PairBacktestMetricsCalculator.ComputeBreakEvenOneWayCostBps(
            decimal.MaxValue, -1m, 1m);
        Assert.Equal(HonestValueStatus.Unassessed, overflow.Status);
        Assert.Equal(PairTradingReasonCodes.NumericOverflow, overflow.Reason);
    }
}
