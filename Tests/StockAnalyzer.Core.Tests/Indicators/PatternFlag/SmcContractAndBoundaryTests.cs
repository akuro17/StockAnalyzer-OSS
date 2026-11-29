#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Tests.Backtest.Verification;
using StockAnalyzer.Core.Tests.PatternEngines;
using Xunit;

namespace StockAnalyzer.Core.Tests.Indicators.PatternFlag;

/// <summary>
/// Master Prompt 3 comprehensive contract, boundary, causality, convergence (DEC-4),
/// normalization (DEC-3), and allocation-scaling tests across all 6 SMC indicator types.
/// </summary>
public class SmcContractAndBoundaryTests
{
    private static readonly IndicatorFactory Factory = new();

    public static IEnumerable<object[]> SmcTypes()
    {
        yield return new object[] { IndicatorType.SmcMarketStructureShift };
        yield return new object[] { IndicatorType.SmcLiquiditySweep };
        yield return new object[] { IndicatorType.SmcOrderBlock };
        yield return new object[] { IndicatorType.SmcBreakerBlock };
        yield return new object[] { IndicatorType.SmcFairValueGap };
        yield return new object[] { IndicatorType.SmcInversionFvg };
    }

    private static CoreCandleData[] ToCore(IEnumerable<CandleData> bars)
        => bars.Select(b => new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();

    private static CoreCandleData[] BuildWalk(int seed, int count)
        => ToCore(SyntheticBars.SeededRandomWalk(seed, count, 100m));

    private static IIndicatorResult Calculate(IndicatorType type, IReadOnlyList<CoreCandleData> candles, CoreIndicatorParameterBase? parameters = null)
    {
        IIndicatorResult result = Factory.Create(type, parameters)!.Calculate(candles);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        return result;
    }

    [Theory]
    [MemberData(nameof(SmcTypes))]
    public void ExtremeLengths_EmptyLen1Len20Len21_RespectNullAndNMinContracts(IndicatorType type)
    {
        // Empty input
        IIndicatorResult empty = Calculate(type, Array.Empty<CoreCandleData>());
        Assert.Empty(empty.MainValues);

        // Length 1 input
        CoreCandleData[] single = BuildWalk(1, 1);
        IIndicatorResult len1 = Calculate(type, single);
        Assert.Single(len1.MainValues);
        Assert.Null(len1.MainValues[0]);

        // Length 20 (< default runtimeNMin = 21) -> all series null at every index
        PatternFlagSpec spec = PatternFlagIndicatorCatalog.Get(type);
        CoreCandleData[] shortSeries = BuildWalk(1, 20);
        IIndicatorResult len20 = Calculate(type, shortSeries);
        foreach (string sName in new[] { IndicatorResult.MainSeriesName, IndicatorSeriesNames.PatternDirection, spec.BullishSeries!, spec.BearishSeries! })
        {
            IReadOnlyList<decimal?> series = len20.GetSeries(sName);
            Assert.Equal(20, series.Count);
            Assert.All(series, v => Assert.Null(v));
        }

        // Length 21 (== default runtimeNMin = 21) -> indices 0..19 null, index 20 non-null
        CoreCandleData[] exactNMin = BuildWalk(1, 21);
        IIndicatorResult len21 = Calculate(type, exactNMin);
        foreach (string sName in new[] { IndicatorResult.MainSeriesName, IndicatorSeriesNames.PatternDirection, spec.BullishSeries!, spec.BearishSeries! })
        {
            IReadOnlyList<decimal?> series = len21.GetSeries(sName);
            Assert.Equal(21, series.Count);
            for (int t = 0; t < 20; t++)
            {
                Assert.Null(series[t]);
            }

            Assert.NotNull(series[20]);
        }
    }

    [Theory]
    [MemberData(nameof(SmcTypes))]
    public void OhlcInvalidBars_ZeroAtr_AndZeroRangeBars_DoNotThrowAndPreserveValidDomain(IndicatorType type)
    {
        // Flat zero-volatility / zero-range / zero-ATR series: O=H=L=C=100, R_t=0, ATR=0
        var flat = new CoreCandleData[60];
        DateTime start = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < flat.Length; i++)
        {
            flat[i] = new CoreCandleData(start.AddDays(i), 100m, 100m, 100m, 100m, 0L);
        }

        IIndicatorResult flatRes = Calculate(type, flat);
        PatternFlagSpec spec = PatternFlagIndicatorCatalog.Get(type);
        for (int t = 20; t < flat.Length; t++)
        {
            Assert.Equal(0m, flatRes.GetSeries(IndicatorResult.MainSeriesName)[t]);
            Assert.Equal(0m, flatRes.GetSeries(IndicatorSeriesNames.PatternDirection)[t]);
            Assert.Equal(0m, flatRes.GetSeries(spec.BullishSeries!)[t]);
            Assert.Equal(0m, flatRes.GetSeries(spec.BearishSeries!)[t]);
        }

        // Corrupt OHLC bars (High < Low, and non-positive Open) injected into a real walk
        CoreCandleData[] corrupted = BuildWalk(5, 80);
        corrupted[30] = new CoreCandleData(corrupted[30].Timestamp, 100m, 95m, 105m, 100m, 1000L);
        corrupted[45] = new CoreCandleData(corrupted[45].Timestamp, 0m, 102m, 98m, 100m, 1000L);

        IIndicatorResult corruptedRes = Calculate(type, corrupted);
        foreach (int idx in new[] { 30, 45 })
        {
            Assert.Equal(0m, corruptedRes.GetSeries(IndicatorResult.MainSeriesName)[idx]);
            Assert.Equal(0m, corruptedRes.GetSeries(IndicatorSeriesNames.PatternDirection)[idx]);
            Assert.Equal(0m, corruptedRes.GetSeries(spec.BullishSeries!)[idx]);
            Assert.Equal(0m, corruptedRes.GetSeries(spec.BearishSeries!)[idx]);
        }
    }

    [Theory]
    [MemberData(nameof(SmcTypes))]
    public void DirectionModeMasking_AndCatalogSuppressionAndNormalizationDefaults_Hold(IndicatorType type)
    {
        PatternFlagSpec spec = PatternFlagIndicatorCatalog.Get(type);
        CoreCandleData[] candles = BuildWalk(7, 150);

        Assert.Equal(ChannelNormalization.None, FeatureChannelNormalizationDefaults.ForIndicator(type));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, IndicatorResult.MainSeriesName));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, IndicatorSeriesNames.PatternDirection));
        Assert.False(IndicatorChartSuppression.IsSuppressed(type, spec.BullishSeries!));
        Assert.False(IndicatorChartSuppression.IsSuppressed(type, spec.BearishSeries!));

        CoreIndicatorParameterBase pBull = FormationFixtures.RelaxedParameters(type)!;
        pBull.GetType().GetProperty("DirectionMode")!.SetValue(pBull, PatternDirectionMode.BullishOnly);
        IIndicatorResult bullRes = Calculate(type, candles, pBull);

        IReadOnlyList<decimal?> bullMain = bullRes.GetSeries(IndicatorResult.MainSeriesName);
        IReadOnlyList<decimal?> bullDir = bullRes.GetSeries(IndicatorSeriesNames.PatternDirection);
        IReadOnlyList<decimal?> bullPos = bullRes.GetSeries(spec.BullishSeries!);
        IReadOnlyList<decimal?> bullNeg = bullRes.GetSeries(spec.BearishSeries!);

        for (int t = 20; t < candles.Length; t++)
        {
            Assert.Equal(0m, bullNeg[t]);
            Assert.True(bullPos[t] is 0m or 1m);
            Assert.Equal(bullPos[t] == 1m ? 1m : 0m, bullMain[t]);
            Assert.Equal(bullPos[t] == 1m ? 1m : 0m, bullDir[t]);
        }

        CoreIndicatorParameterBase pBear = FormationFixtures.RelaxedParameters(type)!;
        pBear.GetType().GetProperty("DirectionMode")?.SetValue(pBear, PatternDirectionMode.BearishOnly);
        IIndicatorResult bearRes = Calculate(type, candles, pBear);

        IReadOnlyList<decimal?> bearMain = bearRes.GetSeries(IndicatorResult.MainSeriesName);
        IReadOnlyList<decimal?> bearDir = bearRes.GetSeries(IndicatorSeriesNames.PatternDirection);
        IReadOnlyList<decimal?> bearPos = bearRes.GetSeries(spec.BullishSeries!);
        IReadOnlyList<decimal?> bearNeg = bearRes.GetSeries(spec.BearishSeries!);

        for (int t = 20; t < candles.Length; t++)
        {
            Assert.Equal(0m, bearPos[t]);
            Assert.True(bearNeg[t] is 0m or -1m);
            Assert.Equal(bearNeg[t] == -1m ? 1m : 0m, bearMain[t]);
            Assert.Equal(bearNeg[t] == -1m ? -1m : 0m, bearDir[t]);
        }
    }

    [Theory]
    [MemberData(nameof(SmcTypes))]
    public void StrictCausality_L2PrefixInvariance_HoldsAcrossAllSeries(IndicatorType type)
    {
        PatternFlagSpec spec = PatternFlagIndicatorCatalog.Get(type);
        CoreIndicatorParameterBase? p = FormationFixtures.RelaxedParameters(type);
        CoreCandleData[] full = BuildWalk(13, 140);
        IIndicatorResult fullRes = Calculate(type, full, p);

        foreach (int prefixLen in new[] { 40, 80, 110 })
        {
            IIndicatorResult prefixRes = Calculate(type, full.Take(prefixLen).ToArray(), p);
            foreach (string sName in new[] { IndicatorResult.MainSeriesName, IndicatorSeriesNames.PatternDirection, spec.BullishSeries!, spec.BearishSeries! })
            {
                IReadOnlyList<decimal?> expected = fullRes.GetSeries(sName).Take(prefixLen).ToArray();
                IReadOnlyList<decimal?> actual = prefixRes.GetSeries(sName);
                Assert.True(expected.SequenceEqual(actual), $"{type} {sName} prefixLen={prefixLen} violated L2 causality (lookahead/repainting).");
            }
        }
    }

    [Theory]
    [MemberData(nameof(SmcTypes))]
    public void Dec4_Convergence2000Vs500_ProducesNonVacuousSignalsAndIdenticalTail(IndicatorType type)
    {
        const int WholeBars = 2000;
        const int LoadedBars = 500;
        const int CheckedBars = 100;

        int signalCount = 0;
        PatternFlagSpec spec = PatternFlagIndicatorCatalog.Get(type);

        foreach (int seed in new[] { 1, 2, 3, 4 })
        {
            CoreCandleData[] whole = BuildWalk(seed, WholeBars);
            CoreCandleData[] tail = whole.Skip(WholeBars - LoadedBars).ToArray();

            IIndicatorResult wholeRes = Calculate(type, whole, FormationFixtures.RelaxedParameters(type));
            IIndicatorResult tailRes = Calculate(type, tail, FormationFixtures.RelaxedParameters(type));

            foreach (string sName in new[] { IndicatorResult.MainSeriesName, IndicatorSeriesNames.PatternDirection, spec.BullishSeries!, spec.BearishSeries! })
            {
                IReadOnlyList<decimal?> expected = wholeRes.GetSeries(sName).Skip(WholeBars - CheckedBars).ToArray();
                IReadOnlyList<decimal?> actual = tailRes.GetSeries(sName).Skip(LoadedBars - CheckedBars).ToArray();
                Assert.True(expected.SequenceEqual(actual), $"{type} {sName} seed={seed} failed 2000 vs 500 convergence on last {CheckedBars} bars.");
            }

            signalCount += wholeRes.GetSeries(IndicatorResult.MainSeriesName)
                .Skip(WholeBars - CheckedBars)
                .Count(v => v == 1m);
        }

        Assert.True(signalCount > 0, $"{type} produced 0 signals in the convergence check window (test would be vacuous).");
    }

    [Theory]
    [MemberData(nameof(SmcTypes))]
    public void BarLoopAllocationScaling_DoesNotAllocateProportionalToBarCountBeyondOutputBuffers(IndicatorType type)
    {
        CoreCandleData[] walk500 = BuildWalk(21, 500);
        CoreCandleData[] walk2500 = BuildWalk(21, 2500);
        CoreIndicatorParameterBase? p = FormationFixtures.RelaxedParameters(type);

        // Warm up JIT & ArrayPool buckets cleanly before measuring.
        ICoreIndicator warmup = Factory.Create(type, p)!;
        Assert.True(warmup.Calculate(walk500).IsSuccessful);
        Assert.True(warmup.Calculate(walk2500).IsSuccessful);

        CandleData[] plain500 = walk500.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        CandleData[] plain2500 = walk2500.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        var ctx500 = new PatternSeriesContext(plain500, plain500.Length);
        var ctx2500 = new PatternSeriesContext(plain2500, plain2500.Length);

        // Pre-warm lazy prefix cache and engine once so first-run pool/lazy allocations are excluded.
        RunDirectEngine(type, ctx500, p);
        RunDirectEngine(type, ctx2500, p);

        long before500 = GC.GetAllocatedBytesForCurrentThread();
        PatternBarResult[] res500 = RunDirectEngine(type, ctx500, p);
        long alloc500 = GC.GetAllocatedBytesForCurrentThread() - before500;
        GC.KeepAlive(res500);

        long before2500 = GC.GetAllocatedBytesForCurrentThread();
        PatternBarResult[] res2500 = RunDirectEngine(type, ctx2500, p);
        long alloc2500 = GC.GetAllocatedBytesForCurrentThread() - before2500;
        GC.KeepAlive(res2500);

        // Per-bar engine delta across 2,000 extra bars must reflect only fixed output array + timeline backing buffers (~<= 512 bytes/bar),
        // proving no per-bar heap allocation of zones, pools, or closures inside the t-loop.
        long deltaBytes = alloc2500 - alloc500;
        double bytesPerExtraBar = deltaBytes / 2000.0;
        Assert.True(bytesPerExtraBar <= 512.0, $"{type} allocated {bytesPerExtraBar:F1} B/extra bar (alloc500={alloc500}, alloc2500={alloc2500}).");
    }

    private static PatternBarResult[] RunDirectEngine(IndicatorType type, PatternSeriesContext ctx, CoreIndicatorParameterBase? p) => type switch
    {
        IndicatorType.SmcMarketStructureShift => global::StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc.SmcAnalysisEngine.RunMss(ctx, (CoreSmcMssParameter)p!),
        IndicatorType.SmcLiquiditySweep => global::StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc.SmcAnalysisEngine.RunLiquiditySweep(ctx, (CoreSmcLiquiditySweepParameter)p!),
        IndicatorType.SmcOrderBlock => global::StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc.SmcAnalysisEngine.RunOrderBlock(ctx, (CoreSmcOrderBlockParameter)p!),
        IndicatorType.SmcBreakerBlock => global::StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc.SmcAnalysisEngine.RunBreakerBlock(ctx, (CoreSmcBreakerBlockParameter)p!),
        IndicatorType.SmcFairValueGap => global::StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc.SmcAnalysisEngine.RunFairValueGap(ctx, (CoreSmcFvgParameter)p!),
        IndicatorType.SmcInversionFvg => global::StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc.SmcAnalysisEngine.RunInversionFvg(ctx, (CoreSmcInversionFvgParameter)p!),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}
