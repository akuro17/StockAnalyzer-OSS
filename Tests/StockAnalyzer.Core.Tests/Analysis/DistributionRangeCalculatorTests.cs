using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using Xunit;

namespace StockAnalyzer.Core.Tests.Analysis;

public sealed class DistributionRangeCalculatorTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public DistributionRangeCalculatorTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;
    private static readonly DateTime BaseTime = new(2026, 1, 1);

    private static List<CoreCandleData> MakeCandles(IReadOnlyList<decimal> closes)
    {
        var list = new List<CoreCandleData>(closes.Count);
        for (int i = 0; i < closes.Count; i++)
        {
            decimal c = closes[i];
            list.Add(new CoreCandleData(BaseTime.AddDays(i), c - 0.1m, c + 0.5m, c - 0.5m, c, 1000L + i));
        }
        return list;
    }

    [Fact]
    public void Extended_PriceMomentsAndTiedCdfAreComputedOnAnIndependentScratch()
    {
        var bars = MakeCandles([1m, 2m, 3m, 4m]);
        var p = new DistributionRangeParameters { DataMode = DistributionDataMode.Price, ShowExtendedStatistics = true,
            OverlayFlags = DistributionOverlayFlags.CdfCurve };
        var result = DistributionRangeExtendedCalculator.CalculateExtended(bars, bars[0].Timestamp, bars[^1].Timestamp, p);
        Assert.Equal(13, result.Cells.Count);
        Assert.Equal(1.25m, result.Cells[0].Value);
        Assert.Equal(IndicatorCalculationHelper.ToDecimalOrNull(5d / 3), result.Cells[1].Value);
        Assert.Equal(2.5m, result.Prefix.Median);
        Assert.Null(result.Cells[10].Value);
        bars = MakeCandles([1m, 2m, 1m]);
        result = DistributionRangeExtendedCalculator.CalculateExtended(bars, bars[0].Timestamp, bars[^1].Timestamp, p);
        Assert.Equal(128, result.Ecdf.Count);
        Assert.Equal(new DistributionCurvePoint(1m, 2m / 3m), result.Ecdf[0]);
        Assert.Equal(new DistributionCurvePoint(2m, 1m), result.Ecdf[^1]);
        Assert.True(result.Cells[5].Value < 0m);
    }

    [Theory]
    [InlineData(DateTimeKind.Utc)] [InlineData(DateTimeKind.Local)] [InlineData(DateTimeKind.Unspecified)]
    public void ExtendedWindowMetadata_PreservesKindAndInputOrder(DateTimeKind kind)
    {
        var b = MakeCandles([1,2,3,4]);
        for (int i=0;i<b.Count;i++) b[i]=b[i] with {Timestamp=DateTime.SpecifyKind(b[i].Timestamp,kind)};
        var p = new DistributionRangeParameters {ShowExtendedStatistics=true, DataMode=DistributionDataMode.Price};
        DistributionRangeExtendedResult Calc(IReadOnlyList<CoreCandleData>? values,DateTime a,DateTime z,DateTime? t=null) =>
            DistributionRangeExtendedCalculator.CalculateExtended(values,a,z,p,t);
        var e=Calc(b,b[^1].Timestamp,b[0].Timestamp,b[2].Timestamp);
        Assert.Equal(kind,e.Window.EffectiveStartTime!.Value.Kind); Assert.Equal(kind,e.Window.EffectiveEndTime!.Value.Kind);
        Assert.Equal(3,e.Window.RequestedBars);
        foreach (var empty in new[] {Calc(null,b[0].Timestamp,b[^1].Timestamp),Calc([],b[0].Timestamp,b[^1].Timestamp),
            Calc(b,b[0].Timestamp,b[^1].Timestamp,b[0].Timestamp.AddDays(-1))})
        {Assert.Equal(0,empty.Window.Count);Assert.Null(empty.Window.EffectiveStartTime);Assert.Null(empty.Window.EffectiveEndTime);}
        b.Reverse(); Assert.Throws<ArgumentException>(()=>Calc(b,b[0].Timestamp,b[^1].Timestamp));
    }

    [Theory]
    [InlineData(ReferenceDistributionType.Beta)] [InlineData(ReferenceDistributionType.Levy)]
    public void ExtendedRawFitAndEcdf_DoNotRescaleOrShift(ReferenceDistributionType type)
    {
        decimal[] x = [.15m,.24m,.17m,.33m,.36m,.26m,.18m,.13m,.32m,.29m,.23m,.29m];
        var b=MakeCandles(x);
        var p=new DistributionRangeParameters{DataMode=DistributionDataMode.Price,ShowExtendedStatistics=true,OverlayFlags=DistributionRangeParameters.OverlayMask,ReferenceDistribution=type};
        var e=DistributionRangeExtendedCalculator.CalculateExtended(b,b[0].Timestamp,b[^1].Timestamp,p);
        Assert.Equal(ReferenceFitStatus.Fitted,e.ReferenceStatus);
        Assert.Equal(x.Min(),e.ReferenceCurve[0].X);Assert.Equal(x.Max(),e.ReferenceCurve[^1].X);
        Assert.Equal(128,e.ReferenceCurve.Count);
        for(int j=0;j<128;j++)
        {
            decimal grid=x.Min()+(x.Max()-x.Min())*j/127m;
            Assert.Equal(grid,e.ReferenceCurve[j].X);
            Assert.Equal((decimal)x.Count(v=>v<=grid)/x.Length,e.Ecdf[j].Density);
        }
        _output.WriteLine("FIT_ORACLE "+System.Text.Json.JsonSerializer.Serialize(new {type=type.ToString(),inputs=x,e.ReferenceCurve,e.ReferenceSummary,e.Cells,e.Ecdf}));
    }

    [Theory]
    [InlineData(64)] [InlineData(65)] [InlineData(512)] [InlineData(513)] [InlineData(1999)] [InlineData(2000)] [InlineData(2001)]
    public void Extended_ExactIndexSliceAndReturnCount(int n)
    {
        var bars = MakeWavyCandles(n);
        if (n > 2000) bars[0] = bars[0] with { Timestamp = bars[1].Timestamp, Close = 10000m };
        var p = new DistributionRangeParameters { ShowExtendedStatistics = true, PriceSource = PriceType.Close, IncludeKde = false };
        var ext = DistributionRangeExtendedCalculator.CalculateExtended(bars, bars[^1].Timestamp, bars[0].Timestamp, p);
        int effective = Math.Min(n, 2000);
        var expected = DistributionRangeCalculator.Calculate(bars.GetRange(n - effective, effective), p);
        Assert.Equal(n, ext.Window.RequestedBars); Assert.Equal(effective, ext.Window.Count); Assert.Equal(n > 2000, ext.Window.IsTruncated);
        Assert.Equal(effective - 1, ext.Prefix.SampleCount); Assert.Equal(expected.Mean, ext.Prefix.Mean); Assert.Equal(expected.Bins, ext.Prefix.Bins);
    }

    [Fact]
    public void ExtendedRankCvarUsesFloorInclusiveAndSignedLoss()
    {
        // 2000 decimal values use 32000 bytes inside the unmodified kernel. Raising the bar ceiling needs separately authorized pooling.
        Assert.Equal(1499m, DslQuantAndInfoMath.EmpiricalCvar(Enumerable.Range(0, 2000).Select(i => -(decimal)i).ToArray(), .50m).Value);
        Assert.Equal(3m, DslQuantAndInfoMath.EmpiricalCvar([-4m,-3m,-2m,-1m], .5m).Value);
        foreach (decimal sign in new[] { -1m, 1m })
        {
            var closes = new decimal[5]; closes[0] = 100m;
            decimal[] returns = sign < 0 ? [-.04m,-.03m,-.03m,-.01m] : [.01m,.02m,.02m,.04m];
            for (int i = 0; i < returns.Length; i++) closes[i+1] = closes[i] * (1m + returns[i]);
            var bars = MakeCandles(closes);
            var p = new DistributionRangeParameters { DataMode = DistributionDataMode.SimpleReturn, ShowExtendedStatistics = true, TailConfidence = .5m };
            var ext = DistributionRangeExtendedCalculator.CalculateExtended(bars, bars[0].Timestamp, bars[^1].Timestamp, p);
            decimal quantile = sign < 0 ? -.03m : .02m;
            Assert.Equal(-quantile, ext.Cells[10].Value);
            Assert.Equal(quantile, -ext.Cells[10].Value);
        }
    }

    [Fact]
    public void Extended_SupportAndMissingLogPairsAndBudgetAreIndependentOfLegacyRows()
    {
        DistributionRangeExtendedResult Run(decimal[] x, DistributionDataMode mode, ReferenceDistributionType dist, int? budget = null)
        {
            var b = MakeCandles(x);
            return DistributionRangeExtendedCalculator.CalculateExtended(b,b[0].Timestamp,b[^1].Timestamp,
                new() { DataMode=mode, ReferenceDistribution=dist, ShowExtendedStatistics=true }, operationLimit:budget);
        }
        var one = Run([100,0,110,121], DistributionDataMode.LogReturn, ReferenceDistributionType.None);
        Assert.Equal(1, one.Prefix.SampleCount); Assert.Equal(IndicatorCalculationHelper.ToDecimalOrNull(Math.Log(1.1)), one.Prefix.Mean);
        Assert.Equal(DistributionStatisticState.DomainViolation, Run([1,-1,0], DistributionDataMode.LogReturn, ReferenceDistributionType.None).Cells[0].State);
        var flatDomain = Run([0m,0m,0m,0m], DistributionDataMode.Price, ReferenceDistributionType.Beta);
        Assert.Equal(ReferenceFitStatus.DomainViolation,flatDomain.ReferenceStatus);
        Assert.Equal(DistributionStatisticState.DomainViolation,flatDomain.Cells[3].State);
        Assert.Equal(DistributionStatisticState.DomainViolation,flatDomain.Cells[4].State);
        Assert.Equal(DistributionStatisticState.FlatSeries,flatDomain.Cells[0].State);
        var mad = Run([1,1,2], DistributionDataMode.Price, ReferenceDistributionType.None); Assert.Equal(1m, mad.Cells[8].Value); Assert.Equal(1m, mad.Cells[9].Value);
        Assert.Equal(MathErrorCode.BudgetExceeded, Run([1,2,3,4,8], DistributionDataMode.Price, ReferenceDistributionType.None, 0).Cells[8].KernelError);
        foreach (var x in new[] { new decimal[] {0,.2m,.4m}, new decimal[]{.1m,.3m,1m} })
            Assert.Empty(Run(x, DistributionDataMode.Price, ReferenceDistributionType.Beta).ReferenceCurve);
        Assert.Empty(Run([.000000000000001m,.3m,.5m], DistributionDataMode.Price, ReferenceDistributionType.Levy).ReferenceCurve);
        Assert.Equal(128, Run([.1m,.2m,.3m,.4m], DistributionDataMode.Price, ReferenceDistributionType.Beta).ReferenceCurve.Count);
        Assert.Equal(128, Run([1,2,3,4], DistributionDataMode.Price, ReferenceDistributionType.Levy).ReferenceCurve.Count);
        var positive = MakeCandles([100m,101m,100m,105m,104m,109m]);
        foreach(decimal confidence in new[]{.50m,.999m})
        {
            var e=DistributionRangeExtendedCalculator.CalculateExtended(positive,positive[0].Timestamp,positive[^1].Timestamp,
                new(){ShowExtendedStatistics=true,DataMode=DistributionDataMode.SimpleReturn,TailConfidence=confidence});
            Assert.NotNull(e.Cells[10].Value);Assert.NotNull(e.Cells[11].Value);
        }
        Assert.Throws<OperationCanceledException>(()=>DistributionRangeExtendedCalculator.CalculateExtended(positive,positive[0].Timestamp,positive[^1].Timestamp,
            new(){ShowExtendedStatistics=true},cancellationToken:new System.Threading.CancellationToken(true)));
        var negative=MakeCandles([-100m,-50m,0m,-75m,-30m]);
        var signed=DistributionRangeExtendedCalculator.CalculateExtended(negative,negative[0].Timestamp,negative[^1].Timestamp,
            new(){ShowExtendedStatistics=true,DataMode=DistributionDataMode.SimpleReturn});
        Assert.Equal(3,signed.Prefix.SampleCount);Assert.Equal(-.6m,signed.LastObservation);
        double[] skewed = [-.01,-.01,-.01,.75];
        Assert.True(WindowMoments.TryCompute(skewed,FlatWindowRule.Returns,out var moments));
        Assert.True(NormalityAndTailMath.TryCornishFisherValueAtRisk(in moments,.95,out _,out var cf)); Assert.True(double.IsNaN(cf));
        var noCf = Run([100m,99m,98.01m,97.0299m,169.802325m], DistributionDataMode.SimpleReturn, ReferenceDistributionType.None);
        Assert.Null(noCf.Cells[12].Value);
    }

    [Fact]
    public void ExtendedRejectsMissingRequiredLegacyDispersionButAllowsOrdinaryUndefinedRows()
    {
        var p = new DistributionRangeParameters { DataMode = DistributionDataMode.Price, ShowExtendedStatistics = true,
            ReferenceDistribution = ReferenceDistributionType.None };
        const decimal x = 7e27m; // Inside the shared scalar narrowing bound; SD and IQR are outside it.
        var bars = MakeCandles([-x, -x, x, x]);
        var legacy = DistributionRangeCalculator.Calculate(bars, p);
        Assert.Equal(0m, legacy.Mean); Assert.Equal(0m, legacy.Median);
        Assert.Equal(-x, legacy.MinValue); Assert.Equal(x, legacy.MaxValue);
        Assert.Null(legacy.StdDev); Assert.Null(legacy.Iqr);
        _output.WriteLine($"Legacy: N={legacy.SampleCount}, mean={legacy.Mean}, SD={legacy.StdDev}, IQR={legacy.Iqr}");
        Assert.Throws<OverflowException>(()=>DistributionRangeExtendedCalculator.CalculateExtended(bars,bars[0].Timestamp,bars[^1].Timestamp,p));
        foreach (decimal[] input in new[] { new decimal[] { 1m }, new decimal[] { 1m, 1m }, new decimal[] { 1m, 2m }, new decimal[] { 1m, 2m, 3m } })
        {
            bars = MakeCandles(input);
            var r = DistributionRangeExtendedCalculator.CalculateExtended(bars,bars[0].Timestamp,bars[^1].Timestamp,p);
            Assert.Equal(input.Length,r.Prefix.SampleCount);
        }
    }

    [Theory]
    [InlineData(int.MinValue)] [InlineData(-1)] [InlineData(0)]
    public void ExtendedNeverWrapsOrBypassesCallerBudget(int budget)
    {
        var bars = MakeCandles([1,2,3,4,8]);
        var p = new DistributionRangeParameters { DataMode = DistributionDataMode.Price, ShowExtendedStatistics = true };
        var r = DistributionRangeExtendedCalculator.CalculateExtended(bars,bars[0].Timestamp,bars[^1].Timestamp,p,operationLimit:budget);
        _output.WriteLine($"budget={budget}: Huber={r.Cells[8]}, Biweight={r.Cells[9]}");
        Assert.Equal(MathErrorCode.BudgetExceeded,r.Cells[8].KernelError);
        Assert.Equal(MathErrorCode.BudgetExceeded,r.Cells[9].KernelError);
    }

    private static List<CoreCandleData> MakeWavyCandles(int count, decimal basePrice = 100m)
    {
        var closes = new decimal[count];
        for (int i = 0; i < count; i++)
        {
            double wave = Math.Sin(i * 0.37) * 4.2 + Math.Cos(i * 0.13) * 2.1;
            closes[i] = basePrice + i * 0.25m + Math.Round((decimal)wave, 4);
        }
        return MakeCandles(closes);
    }

    [Fact]
    public void Calculate_ClosedRangeContract_IgnoresBarImmediatelyBeforeStart()
    {
        var candles = MakeWavyCandles(30);
        // Poison bar just before range start to prove it is never accessed.
        DateTime start = candles[10].Timestamp;
        DateTime end = candles[25].Timestamp;
        var poisoned = new List<CoreCandleData>(candles);
        poisoned[9] = candles[9] with { Close = 999999m };

        DistributionRangeResult fromFull = DistributionRangeCalculator.Calculate(poisoned, start, end, DistributionRangeParameters.Default);
        DistributionRangeResult fromSlice = DistributionRangeCalculator.Calculate(poisoned.GetRange(10, 16), DistributionRangeParameters.Default);

        Assert.Equal(15, fromFull.SampleCount);
        Assert.Equal(fromSlice.SampleCount, fromFull.SampleCount);
        Assert.Equal(fromSlice.Mean, fromFull.Mean);
        Assert.Equal(fromSlice.StdDev, fromFull.StdDev);
        Assert.Equal(fromSlice.Skewness, fromFull.Skewness);
        Assert.Equal(fromSlice.ExcessKurtosis, fromFull.ExcessKurtosis);
        Assert.Equal(fromSlice.Bins.Count, fromFull.Bins.Count);
    }

    [Fact]
    public void Calculate_ReversedEndpoints_ProduceIdenticalResult()
    {
        var candles = MakeWavyCandles(25);
        var forward = DistributionRangeCalculator.Calculate(candles, candles[3].Timestamp, candles[20].Timestamp);
        var reversed = DistributionRangeCalculator.Calculate(candles, candles[20].Timestamp, candles[3].Timestamp);

        Assert.Equal(forward.SampleCount, reversed.SampleCount);
        Assert.Equal(forward.Mean, reversed.Mean);
        Assert.Equal(forward.StdDev, reversed.StdDev);
        Assert.Equal(forward.Skewness, reversed.Skewness);
        Assert.Equal(forward.ExcessKurtosis, reversed.ExcessKurtosis);
    }

    [Theory]
    [InlineData(DistributionDataMode.LogReturn)]
    [InlineData(DistributionDataMode.SimpleReturn)]
    public void Calculate_InvalidReturnPairs_AreSkippedWithoutBridgingAcrossGap(DistributionDataMode mode)
    {
        // Close = [100, 110, 0, 120, 132, 145]
        // Bar index 2 has Close = 0 -> pairs (1,2) and (2,3) for LogReturn or (2,3) for SimpleReturn cannot bridge 110 -> 120.
        var candles = MakeCandles(new[] { 100m, 110m, 0m, 120m, 132m, 145m });
        var p = new DistributionRangeParameters { DataMode = mode };

        DistributionRangeResult result = DistributionRangeCalculator.Calculate(candles, p);

        if (mode == DistributionDataMode.LogReturn)
        {
            // Valid pairs: (100->110), (120->132), (132->145) => 3 returns (never 110->120)
            Assert.Equal(3, result.SampleCount);
            double r0 = Math.Log(110.0 / 100.0);
            double r1 = Math.Log(132.0 / 120.0);
            double r2 = Math.Log(145.0 / 132.0);
            decimal expectedMean = IndicatorCalculationHelper.ToDecimalOrNull((r0 + r1 + r2) / 3.0)!.Value;
            Assert.Equal(expectedMean, result.Mean);
        }
        else
        {
            // SimpleReturn: (100->110) = +0.1, (110->0) = -1.0, skip (0->120), (120->132) = +0.1, (132->145) = 13/132 => 4 returns
            Assert.Equal(4, result.SampleCount);
        }
    }

    [Fact]
    public void Calculate_OneBarAndTwoBarsInReturnMode_AreInsufficientData()
    {
        var candles = MakeCandles(new[] { 100m, 105m });
        var r1 = DistributionRangeCalculator.Calculate(candles.GetRange(0, 1));
        var r2 = DistributionRangeCalculator.Calculate(candles);

        Assert.Equal(0, r1.SampleCount);
        Assert.Equal(ReferenceFitStatus.InsufficientData, r1.ReferenceStatus);
        Assert.Empty(r1.Bins);
        Assert.Empty(r1.KdeCurve);
        Assert.Empty(r1.ReferenceCurve);

        Assert.Equal(1, r2.SampleCount);
        Assert.NotNull(r2.Mean);
        Assert.Null(r2.Skewness);
        Assert.Null(r2.ExcessKurtosis);
        Assert.Equal(ReferenceFitStatus.InsufficientData, r2.ReferenceStatus);
        Assert.Empty(r2.Bins);
        Assert.Empty(r2.KdeCurve);
        Assert.Empty(r2.ReferenceCurve);
    }

    [Fact]
    public void Calculate_TwoAndThreeSamples_RespectMinimumCountsForSkewnessAndKurtosis()
    {
        var candles = MakeCandles(new[] { 100m, 102m, 108m, 105m, 115m });
        var r2 = DistributionRangeCalculator.Calculate(candles.GetRange(0, 3)); // 2 returns
        var r3 = DistributionRangeCalculator.Calculate(candles.GetRange(0, 4)); // 3 returns
        var r4 = DistributionRangeCalculator.Calculate(candles); // 4 returns

        Assert.Equal(2, r2.SampleCount);
        Assert.Null(r2.Skewness);
        Assert.Null(r2.ExcessKurtosis);

        Assert.Equal(3, r3.SampleCount);
        Assert.NotNull(r3.Skewness);
        Assert.Null(r3.ExcessKurtosis);

        Assert.Equal(4, r4.SampleCount);
        Assert.NotNull(r4.Skewness);
        Assert.NotNull(r4.ExcessKurtosis);
    }

    [Fact]
    public void Calculate_FlatSeries_ReturnsFlatSeriesWithoutBinsOrCurves()
    {
        var flatPrices = MakeCandles(Enumerable.Repeat(100m, 20).ToArray());
        var result = DistributionRangeCalculator.Calculate(flatPrices, new DistributionRangeParameters
        {
            DataMode = DistributionDataMode.Price
        });

        Assert.Equal(20, result.SampleCount);
        Assert.Equal(ReferenceFitStatus.FlatSeries, result.ReferenceStatus);
        Assert.Equal(0m, result.StdDev);
        Assert.Empty(result.Bins);
        Assert.Empty(result.KdeCurve);
        Assert.Empty(result.ReferenceCurve);
    }

    [Theory]
    [InlineData(DistributionBinningRule.FreedmanDiaconis)]
    [InlineData(DistributionBinningRule.Sturges)]
    [InlineData(DistributionBinningRule.Scott)]
    [InlineData(DistributionBinningRule.FixedCount)]
    public void Calculate_BinningRules_RespectClampAndDensityIntegral(DistributionBinningRule rule)
    {
        var candles = MakeWavyCandles(60);
        var p = new DistributionRangeParameters
        {
            BinningRule = rule,
            FixedBinCount = 15,
            IncludeKde = true
        };

        var result = DistributionRangeCalculator.Calculate(candles, p);

        Assert.Equal(59, result.SampleCount);
        Assert.False(result.IsLowSampleSize);
        Assert.InRange(result.Bins.Count, DistributionRangeParameters.MinFixedBinCount, DistributionRangeParameters.MaxFixedBinCount);
        if (rule == DistributionBinningRule.FixedCount)
        {
            Assert.Equal(15, result.Bins.Count);
        }

        Assert.Equal(result.SampleCount, result.Bins.Sum(b => b.Count));
        decimal integral = result.Bins.Sum(b => b.Density * (b.UpperBound - b.LowerBound));
        Assert.InRange(integral, 0.99m, 1.01m);

        Assert.Equal(DistributionRangeParameters.CurveSamplePoints, result.KdeCurve.Count);
        Assert.Equal(result.MinValue, result.KdeCurve[0].X);
        Assert.Equal(result.MaxValue, result.KdeCurve[^1].X);
        Assert.All(result.KdeCurve, pt => Assert.True(pt.Density >= 0m));
    }

    [Fact]
    public void Calculate_PositiveOnlyDistributions_ReturnDomainViolationOnNegativeReturns_WhileKeepingHistogramAndKde()
    {
        var candles = MakeWavyCandles(40);
        ReferenceDistributionType[] positiveOnly =
        {
            ReferenceDistributionType.LogNormal,
            ReferenceDistributionType.Gamma,
            ReferenceDistributionType.Weibull,
            ReferenceDistributionType.Exponential,
            ReferenceDistributionType.Pareto
        };

        foreach (var dist in positiveOnly)
        {
            var result = DistributionRangeCalculator.Calculate(candles, new DistributionRangeParameters
            {
                DataMode = DistributionDataMode.LogReturn,
                ReferenceDistribution = dist,
                IncludeKde = true
            });

            Assert.Equal(ReferenceFitStatus.DomainViolation, result.ReferenceStatus);
            Assert.Empty(result.ReferenceCurve);
            Assert.NotEmpty(result.Bins);
            Assert.Equal(DistributionRangeParameters.CurveSamplePoints, result.KdeCurve.Count);
        }
    }

    [Theory]
    [InlineData(ReferenceDistributionType.Normal)]
    [InlineData(ReferenceDistributionType.StudentT)]
    [InlineData(ReferenceDistributionType.Laplace)]
    [InlineData(ReferenceDistributionType.Logistic)]
    [InlineData(ReferenceDistributionType.Cauchy)]
    [InlineData(ReferenceDistributionType.Gev)]
    [InlineData(ReferenceDistributionType.Uniform)]
    [InlineData(ReferenceDistributionType.LogNormal)]
    [InlineData(ReferenceDistributionType.Gamma)]
    [InlineData(ReferenceDistributionType.Weibull)]
    [InlineData(ReferenceDistributionType.Exponential)]
    [InlineData(ReferenceDistributionType.Pareto)]
    public void Calculate_AllSupportedDistributions_FitOnPositivePrices_WithExactMinMaxEndpoints(ReferenceDistributionType dist)
    {
        var candles = MakeWavyCandles(45, basePrice: 120m);
        var result = DistributionRangeCalculator.Calculate(candles, new DistributionRangeParameters
        {
            DataMode = DistributionDataMode.Price,
            ReferenceDistribution = dist
        });

        Assert.Equal(ReferenceFitStatus.Fitted, result.ReferenceStatus);
        Assert.Equal(DistributionRangeParameters.CurveSamplePoints, result.ReferenceCurve.Count);
        Assert.Equal(result.MinValue, result.ReferenceCurve[0].X);
        Assert.Equal(result.MaxValue, result.ReferenceCurve[^1].X);
        Assert.All(result.ReferenceCurve, pt => Assert.True(pt.Density >= 0m));
        Assert.Contains(result.ReferenceCurve, pt => pt.Density > 0m);
    }

    [Theory]
    [InlineData(-0.5)]
    [InlineData(0.0)]
    [InlineData(0.45)]
    public void Calculate_GevShapes_AcrossSupportedRange_FitSafely(double xiDouble)
    {
        var candles = MakeWavyCandles(50, basePrice: 100m);
        var result = DistributionRangeCalculator.Calculate(candles, new DistributionRangeParameters
        {
            DataMode = DistributionDataMode.LogReturn,
            ReferenceDistribution = ReferenceDistributionType.Gev,
            GevShapeParameter = (decimal)xiDouble
        });

        Assert.Equal(ReferenceFitStatus.Fitted, result.ReferenceStatus);
        Assert.Equal(DistributionRangeParameters.CurveSamplePoints, result.ReferenceCurve.Count);
        Assert.All(result.ReferenceCurve, pt => Assert.True(pt.Density >= 0m));
    }

    [Fact]
    public void Calculate_CauchyZeroIqr_UsesMadFallbackSafely()
    {
        // Construct >50% identical values in the middle so IQR == 0, while outer points keep non-zero spread.
        var prices = Enumerable.Repeat(100m, 14).ToList();
        prices[0] = 90m;
        prices[1] = 92m;
        prices[^2] = 112m;
        prices[^1] = 115m;
        var candles = MakeCandles(prices);

        var result = DistributionRangeCalculator.Calculate(candles, new DistributionRangeParameters
        {
            DataMode = DistributionDataMode.Price,
            ReferenceDistribution = ReferenceDistributionType.Cauchy
        });

        Assert.Equal(ReferenceFitStatus.Fitted, result.ReferenceStatus);
        Assert.Equal(DistributionRangeParameters.CurveSamplePoints, result.ReferenceCurve.Count);
    }

    [Fact]
    public void Calculate_ParetoLeftEndpoint_HandlesDoubleToDecimalRoundingPrecision()
    {
        // Odd decimal values whose double round-trip sits near precision limits.
        var candles = MakeCandles(new[] { 100.123456789m, 101.234567891m, 103.5m, 108.9m, 114.25m, 121.75m, 135.4m });
        var result = DistributionRangeCalculator.Calculate(candles, new DistributionRangeParameters
        {
            DataMode = DistributionDataMode.Price,
            ReferenceDistribution = ReferenceDistributionType.Pareto
        });

        Assert.Equal(ReferenceFitStatus.Fitted, result.ReferenceStatus);
        Assert.Equal(result.MinValue, result.ReferenceCurve[0].X);
        Assert.True(result.ReferenceCurve[0].Density > 0m);
    }

    [Fact]
    public void Calculate_StudentTOverride_ClampsWithinSupportedBounds()
    {
        var candles = MakeWavyCandles(40);
        var tooLow = DistributionRangeCalculator.Calculate(candles, new DistributionRangeParameters
        {
            ReferenceDistribution = ReferenceDistributionType.StudentT,
            OverrideStudentTDegreesOfFreedom = true,
            StudentTDegreesOfFreedom = 0.5m
        });
        var clampedMin = DistributionRangeCalculator.Calculate(candles, new DistributionRangeParameters
        {
            ReferenceDistribution = ReferenceDistributionType.StudentT,
            OverrideStudentTDegreesOfFreedom = true,
            StudentTDegreesOfFreedom = DistributionRangeParameters.MinStudentTDegreesOfFreedom
        });

        Assert.Equal(tooLow.ReferenceParameterSummary, clampedMin.ReferenceParameterSummary);
        Assert.Contains("df=2.1", tooLow.ReferenceParameterSummary, StringComparison.Ordinal);
        Assert.Equal(clampedMin.ReferenceCurve, tooLow.ReferenceCurve);
    }

    [Fact]
    public void Calculate_ExceedingStackAllocThreshold_UsesArrayPoolCleanly()
    {
        var candles = MakeWavyCandles(MathBufferLimits.StackAllocThreshold + 150);
        var result = DistributionRangeCalculator.Calculate(candles, DistributionRangeParameters.Default);

        Assert.Equal(MathBufferLimits.StackAllocThreshold + 149, result.SampleCount);
        Assert.False(result.IsLowSampleSize);
        Assert.Equal(ReferenceFitStatus.Fitted, result.ReferenceStatus);
        Assert.NotEmpty(result.Bins);
        Assert.Equal(DistributionRangeParameters.CurveSamplePoints, result.KdeCurve.Count);
        Assert.Equal(DistributionRangeParameters.CurveSamplePoints, result.ReferenceCurve.Count);
    }
}
