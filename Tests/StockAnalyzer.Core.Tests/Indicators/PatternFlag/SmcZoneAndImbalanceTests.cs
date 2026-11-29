#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Smc;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Smc;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc;
using StockAnalyzer.Core.Tests.PatternEngines;
using Xunit;

namespace StockAnalyzer.Core.Tests.Indicators.PatternFlag;

/// <summary>
/// Targeted tests for SMC Master Prompt 2:
/// <see cref="CoreSmcOrderBlockIndicator"/>, <see cref="CoreSmcBreakerBlockIndicator"/>,
/// <see cref="CoreSmcFairValueGapIndicator"/>, and <see cref="CoreSmcInversionFvgIndicator"/>,
/// covering DEC-2, DEC-5, DEC-6, Table B lifecycles, hold cancellation, and buffer safety.
/// </summary>
public class SmcZoneAndImbalanceTests
{
    private static readonly IndicatorFactory Factory = new();

    private static CoreCandleData[] ToCore(IEnumerable<CandleData> bars)
        => bars.Select(b => new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();

    private static IIndicatorResult Calculate(IndicatorType type, IEnumerable<CandleData> bars, CoreIndicatorParameterBase? parameters = null)
    {
        IIndicatorResult result = Factory.Create(type, parameters)!.Calculate(ToCore(bars));
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        return result;
    }

    private static CandleData[] CreateFlatBars(int count, decimal mid = 100m, decimal halfRange = 1m)
    {
        var bars = new CandleData[count];
        for (int i = 0; i < count; i++)
        {
            bars[i] = PatternEngineTestBars.Bar(i, mid, mid + halfRange, mid - halfRange, mid);
        }

        return bars;
    }

    [Fact]
    public void Dec6_DynamicMinBars_ZoneIndicators_EmitNullAcrossAllSeriesUntilRuntimeNMin()
    {
        CandleData[] bars = PatternEngineTestBars.Walk(11, 60);

        var obParam = new CoreSmcOrderBlockParameter { AtrPeriod = 30 };
        var bbParam = new CoreSmcBreakerBlockParameter { AtrPeriod = 30 };
        Assert.Equal(33, obParam.ComputeRuntimeMinBars());
        Assert.Equal(33, bbParam.ComputeRuntimeMinBars());
        Assert.Equal(500, obParam.GetRequiredWarmupBars());
        Assert.Equal(500, bbParam.GetRequiredWarmupBars());

        IIndicatorResult obRes = Calculate(IndicatorType.SmcOrderBlock, bars, obParam);
        IIndicatorResult bbRes = Calculate(IndicatorType.SmcBreakerBlock, bars, bbParam);
        for (int t = 0; t < 32; t++)
        {
            Assert.Null(obRes.GetSeries(IndicatorResult.MainSeriesName)[t]);
            Assert.Null(obRes.GetSeries(IndicatorSeriesNames.PatternDirection)[t]);
            Assert.Null(obRes.GetSeries(nameof(CoreSmcOrderBlockIndicator.DemandOb))[t]);
            Assert.Null(obRes.GetSeries(nameof(CoreSmcOrderBlockIndicator.SupplyOb))[t]);

            Assert.Null(bbRes.GetSeries(IndicatorResult.MainSeriesName)[t]);
            Assert.Null(bbRes.GetSeries(IndicatorSeriesNames.PatternDirection)[t]);
            Assert.Null(bbRes.GetSeries(nameof(CoreSmcBreakerBlockIndicator.BullishBreaker))[t]);
            Assert.Null(bbRes.GetSeries(nameof(CoreSmcBreakerBlockIndicator.BearishBreaker))[t]);
        }

        Assert.NotNull(obRes.GetSeries(IndicatorResult.MainSeriesName)[32]);
        Assert.NotNull(bbRes.GetSeries(IndicatorResult.MainSeriesName)[32]);

        var fvgParam = new CoreSmcFvgParameter { AtrPeriod = 30 };
        var ifvgParam = new CoreSmcInversionFvgParameter { AtrPeriod = 30 };
        Assert.Equal(33, fvgParam.ComputeRuntimeMinBars());
        Assert.Equal(33, ifvgParam.ComputeRuntimeMinBars());
        Assert.Equal(500, fvgParam.GetRequiredWarmupBars());
        Assert.Equal(500, ifvgParam.GetRequiredWarmupBars());

        IIndicatorResult fvgRes = Calculate(IndicatorType.SmcFairValueGap, bars, fvgParam);
        IIndicatorResult ifvgRes = Calculate(IndicatorType.SmcInversionFvg, bars, ifvgParam);
        for (int t = 0; t < 32; t++)
        {
            Assert.Null(fvgRes.GetSeries(IndicatorResult.MainSeriesName)[t]);
            Assert.Null(fvgRes.GetSeries(IndicatorSeriesNames.PatternDirection)[t]);
            Assert.Null(fvgRes.GetSeries(nameof(CoreSmcFairValueGapIndicator.BullishFvg))[t]);
            Assert.Null(fvgRes.GetSeries(nameof(CoreSmcFairValueGapIndicator.BearishFvg))[t]);

            Assert.Null(ifvgRes.GetSeries(IndicatorResult.MainSeriesName)[t]);
            Assert.Null(ifvgRes.GetSeries(IndicatorSeriesNames.PatternDirection)[t]);
            Assert.Null(ifvgRes.GetSeries(nameof(CoreSmcInversionFvgIndicator.BullishIfvg))[t]);
            Assert.Null(ifvgRes.GetSeries(nameof(CoreSmcInversionFvgIndicator.BearishIfvg))[t]);
        }

        Assert.NotNull(fvgRes.GetSeries(IndicatorResult.MainSeriesName)[32]);
        Assert.NotNull(ifvgRes.GetSeries(IndicatorResult.MainSeriesName)[32]);

        // Default MinBars (21) check + DEC-5 runtimeNMin >= 7 lower bound guarantee.
        var defaultOb = new CoreSmcOrderBlockParameter();
        var defaultFvg = new CoreSmcFvgParameter();
        Assert.Equal(21, defaultOb.ComputeRuntimeMinBars());
        Assert.Equal(21, defaultFvg.ComputeRuntimeMinBars());
        Assert.True(defaultOb.ComputeRuntimeMinBars() >= 7);
    }

    [Fact]
    public void Dec2_PreProtectedBarMinusOne_FallbackScanWorksAndCorruptLookbackCreatesNoOb()
    {
        CandleData[] bars = CreateFlatBars(35);
        bars[23] = PatternEngineTestBars.Bar(23, 102m, 102.5m, 99.5m, 100m); // Bearish origin candle at 23
        bars[24] = PatternEngineTestBars.Bar(24, 100m, 110m, 99.8m, 109.5m);
        var ctx = new PatternSeriesContext(bars, bars.Length);

        var trend = Enumerable.Repeat(1, bars.Length).ToArray();
        var protectedMinusOne = Enumerable.Repeat(-1, bars.Length).ToArray();
        var ev = new StructureShiftEvent(24, StructureShiftKind.Bos, 1, 15, 105m, -1, 0m);
        var analysis = new StructureShiftAnalysis(new[] { ev }, trend, protectedMinusOne);

        var p = new CoreSmcOrderBlockParameter
        {
            MaxObLookbackBars = 4,
            MinObBodyAtrRatio = 0m,
            ObSignalMode = SmcObSignalMode.OnCreation,
            SignalPersistenceBars = 0,
        };

        // 1. preProtectedBar == -1 falls back to Math.Max(0, t - MaxObLookbackBars) and selects bar 23.
        Assert.True(SmcAnalysisEngine.TryCreateOrderBlockProbe(ctx, analysis, ev, t: 24, p, out int originIdx));
        Assert.Equal(23, originIdx);

        // 2. t == 0 -> empty scan creates no OB and never throws.
        Assert.False(SmcAnalysisEngine.TryCreateOrderBlockProbe(ctx, analysis, ev, t: 0, p, out int originAtZero));
        Assert.Equal(-1, originAtZero);

        // 3. All bars in fallback window [20..23] have invalid OHLC -> creates no OB and never throws.
        CandleData[] corruptBars = (CandleData[])bars.Clone();
        for (int k = 20; k <= 23; k++)
        {
            corruptBars[k] = PatternEngineTestBars.Bar(k, 100m, 95m, 105m, 100m); // High < Low
        }

        var corruptCtx = new PatternSeriesContext(corruptBars, corruptBars.Length);
        var corruptAnalysis = new StructureShiftAnalysis(new[] { ev }, trend, protectedMinusOne);
        Assert.False(SmcAnalysisEngine.TryCreateOrderBlockProbe(corruptCtx, corruptAnalysis, ev, t: 24, p, out int originOnCorrupt));
        Assert.Equal(-1, originOnCorrupt);
    }

    [Fact]
    public void OrderBlock_PrimaryOpposingVsFallbackTieBreak_AndZoneRangeMode_AndSingleObPerBar()
    {
        // Clean swing structure: (0,100) -> (10,120) -> (20,108) -> (30,130) -> (40,118) -> (45,138) -> (65,140)
        // Bar 45 breaks 130.3 as Bullish BOS with preProtectedBar = 40.
        CandleData[] BuildAnchoredCycle(bool allBullishInWindow)
        {
            CandleData[] bars = FormationFixtures.FromAnchors(new (int Index, decimal Price)[]
            {
                (0, 100m), (10, 120m), (20, 108m), (30, 130m), (40, 118m), (45, 138m), (65, 140m),
            });

            if (allBullishInWindow)
            {
                // Make every bar in [40..44] strictly bullish so primary scan finds nothing and fallback triggers.
                // Bars 41 and 43 tie on lowest Low = 115m; tie-break must pick k = 43 (closest to bar 45).
                bars[40] = PatternEngineTestBars.Bar(40, 117m, 119m, 116.5m, 118.5m);
                bars[41] = PatternEngineTestBars.Bar(41, 116m, 118m, 115m, 117m);   // BodyOnly [116..117]
                bars[42] = PatternEngineTestBars.Bar(42, 117m, 120m, 116.5m, 119.5m);
                bars[43] = PatternEngineTestBars.Bar(43, 118m, 121m, 115m, 119m);   // BodyOnly [118..119], Low=115 tie!
                bars[44] = PatternEngineTestBars.Bar(44, 120m, 129m, 119.5m, 128m); // Below 130.3
            }
            else
            {
                // Primary bearish origin at bar 42: FullCandle [115..124], BodyOnly [120..123].
                bars[42] = PatternEngineTestBars.Bar(42, 123m, 124m, 115m, 120m);
                bars[43] = PatternEngineTestBars.Bar(43, 120m, 125m, 119.5m, 124.5m);
                bars[44] = PatternEngineTestBars.Bar(44, 124.5m, 129.5m, 124m, 129m);
            }

            bars[45] = PatternEngineTestBars.Bar(45, 129m, 139m, 128.5m, 138m); // Bullish BOS breaking 130.3
            for (int i = 46; i < bars.Length; i++)
            {
                bars[i] = PatternEngineTestBars.Bar(i, 135m, 136m, 134m, 135m);
            }

            return bars;
        }

        // 1. FullCandle [115..124] vs BodyOnly [120..123] on bar 42 primary origin.
        CandleData[] primaryBars = BuildAnchoredCycle(allBullishInWindow: false);
        primaryBars[52] = PatternEngineTestBars.Bar(52, 117m, 118m, 116m, 117.5m); // Inside FullCandle, below BodyOnly

        IIndicatorResult fullRes = Calculate(IndicatorType.SmcOrderBlock, primaryBars, new CoreSmcOrderBlockParameter
        {
            MinObBodyAtrRatio = 0m,
            ZoneRangeMode = SmcZoneRangeMode.FullCandle,
            ObSignalMode = SmcObSignalMode.OnTouch,
            SignalPersistenceBars = 0,
        });
        IIndicatorResult bodyRes = Calculate(IndicatorType.SmcOrderBlock, primaryBars, new CoreSmcOrderBlockParameter
        {
            MinObBodyAtrRatio = 0m,
            ZoneRangeMode = SmcZoneRangeMode.BodyOnly,
            ObSignalMode = SmcObSignalMode.OnTouch,
            SignalPersistenceBars = 0,
        });
        Assert.Equal(1m, fullRes.GetSeries(nameof(CoreSmcOrderBlockIndicator.DemandOb))[52]);
        Assert.Equal(0m, bodyRes.GetSeries(nameof(CoreSmcOrderBlockIndicator.DemandOb))[52]);

        // 2. Fallback tie-break picks bar 43 (BodyOnly [118..119]) rather than bar 41 (BodyOnly [116..117]).
        CandleData[] fallbackBars = BuildAnchoredCycle(allBullishInWindow: true);
        fallbackBars[52] = PatternEngineTestBars.Bar(52, 118.4m, 118.8m, 118.2m, 118.6m);
        IIndicatorResult tieRes = Calculate(IndicatorType.SmcOrderBlock, fallbackBars, new CoreSmcOrderBlockParameter
        {
            MaxObLookbackBars = 5, // Scan window [40..44] where every bar is bullish
            MinObBodyAtrRatio = 0m,
            ZoneRangeMode = SmcZoneRangeMode.BodyOnly,
            ObSignalMode = SmcObSignalMode.OnTouch,
            SignalPersistenceBars = 0,
        });
        Assert.Equal(1m, tieRes.GetSeries(nameof(CoreSmcOrderBlockIndicator.DemandOb))[52]);

        // Only 1 OB side fires at bar 45 under OnCreation.
        IIndicatorResult createRes = Calculate(IndicatorType.SmcOrderBlock, primaryBars, new CoreSmcOrderBlockParameter
        {
            MinObBodyAtrRatio = 0m,
            ObSignalMode = SmcObSignalMode.OnCreation,
            SignalPersistenceBars = 0,
        });
        Assert.Equal(1m, createRes.GetSeries(nameof(CoreSmcOrderBlockIndicator.DemandOb))[45]);
        Assert.Equal(0m, createRes.GetSeries(nameof(CoreSmcOrderBlockIndicator.SupplyOb))[45]);
    }

    [Fact]
    public void OrderBlock_DiscreteTouchDebounce_FiresOncePerVisitAndCapsAtMaxTouchSignalsPerZone()
    {
        CandleData[] bars = CreateFlatBars(55, mid: 105m, halfRange: 0.5m);
        bars[22] = PatternEngineTestBars.Bar(22, 106m, 120m, 105.5m, 119m);
        bars[23] = PatternEngineTestBars.Bar(23, 119m, 119.5m, 110m, 110.5m);
        bars[24] = PatternEngineTestBars.Bar(24, 110.5m, 111m, 105m, 106m);
        bars[25] = PatternEngineTestBars.Bar(25, 106m, 107m, 100m, 101m);
        bars[26] = PatternEngineTestBars.Bar(26, 101.5m, 102m, 96m, 98m);
        bars[27] = PatternEngineTestBars.Bar(27, 98.5m, 125m, 98m, 124m);

        for (int i = 28; i < 55; i++)
        {
            bars[i] = PatternEngineTestBars.Bar(i, 124m, 125m, 123m, 124m);
        }

        // Visit #1: continuous dwell at bars 30, 31, 32.
        bars[30] = PatternEngineTestBars.Bar(30, 103m, 103.5m, 100m, 101m);
        bars[31] = PatternEngineTestBars.Bar(31, 101m, 101.5m, 99.5m, 100.5m);
        bars[32] = PatternEngineTestBars.Bar(32, 100.5m, 101.2m, 99m, 101m);
        // Visit #2 at bar 35 after exiting above Top (102).
        bars[35] = PatternEngineTestBars.Bar(35, 103m, 103.5m, 100.5m, 101.5m);
        // Visit #3 at bar 38 blocked by MaxTouchSignalsPerZone = 2.
        bars[38] = PatternEngineTestBars.Bar(38, 103m, 103.5m, 100.5m, 101.5m);

        var p = new CoreSmcOrderBlockParameter
        {
            ZigZagThresholdPercent = 5m,
            MinObBodyAtrRatio = 0m,
            ZoneRangeMode = SmcZoneRangeMode.FullCandle,
            ObSignalMode = SmcObSignalMode.OnTouch,
            MaxTouchSignalsPerZone = 2,
            SignalPersistenceBars = 0,
        };

        IReadOnlyList<decimal?> demand = Calculate(IndicatorType.SmcOrderBlock, bars, p)
            .GetSeries(nameof(CoreSmcOrderBlockIndicator.DemandOb));

        Assert.Equal(0m, demand[27]);
        Assert.Equal(1m, demand[30]);
        Assert.Equal(0m, demand[31]);
        Assert.Equal(0m, demand[32]);
        Assert.Equal(0m, demand[33]);
        Assert.Equal(1m, demand[35]);
        Assert.Equal(0m, demand[38]);
    }

    [Fact]
    public void Dec5_AndBreaker_PromotesOnlySweepQualifiedOb_ResetsAgeClock_PreventsDoubleFlip_AndMovesReverseSafe()
    {
        // Build an uptrend where Bullish BOS at bosBar has !IsDisplacement (wide upper wick -> BodyRatio < 0.65)
        // and precedes/misses a raw BullishSweep at bar 41, proving DEC-5 uses raw sweep bars (SignalPersistenceBars = 0).
        CandleData[] BuildBreakerScenario(bool sweepInsideWindow, bool secondObPresent)
        {
            // (0,100)->(10,120)->(20,108)->(30,130)->(39,115)->(41 sweep Low(20)/Low(39))->(bosBar breaking 130.3)
            CandleData[] bars = CreateFlatBars(95, mid: 120m, halfRange: 0.4m);
            for (int i = 0; i <= 10; i++) bars[i] = PatternEngineTestBars.Bar(i, 105m + i, 106m + i, 104m + i, 105.5m + i);
            bars[10] = PatternEngineTestBars.Bar(10, 114m, 120m, 113.5m, 119.5m);
            bars[15] = PatternEngineTestBars.Bar(15, 112m, 113m, 108m, 109m); // SwingLow=108 (< -10%)
            bars[20] = PatternEngineTestBars.Bar(20, 115m, 123m, 114.5m, 122.5m); // Decides Trend=+1, Protected=108
            bars[25] = PatternEngineTestBars.Bar(25, 122.5m, 130m, 122m, 129m); // SwingHigh=130

            // Build clean fractal SwingLow at bar 33 (Low=116, L>=3, R>=3 confirmed by bar 36).
            for (int i = 26; i <= 32; i++) bars[i] = PatternEngineTestBars.Bar(i, 121m, 122m, 119m, 120m);
            bars[33] = PatternEngineTestBars.Bar(33, 120m, 121m, 116m, 119m);
            for (int i = 34; i <= 38; i++) bars[i] = PatternEngineTestBars.Bar(i, 121m, 122m, 119m, 120m);

            // Bar 39 sweeps SwingLow(33)=116 (Low=114, Close=118) -> raw BullishSweep at bar 39!
            bars[39] = PatternEngineTestBars.Bar(39, 120m, 121m, 114m, 118m);

            int bosBar = sweepInsideWindow ? 43 : 48;
            for (int i = 40; i < bosBar - 1; i++)
            {
                bars[i] = PatternEngineTestBars.Bar(i, 123m, 124m, 122m, 123.5m);
            }

            // Bearish OB origin candle right before bosBar: FullCandle [117..124].
            bars[bosBar - 1] = PatternEngineTestBars.Bar(bosBar - 1, 123.5m, 124m, 117m, 119m);
            // Non-displacement Bullish BOS breaking 130: large upper wick (Open=128, Close=131, High=142 -> BodyRatio ~ 0.21 < 0.65 -> isDisp=false!).
            bars[bosBar] = PatternEngineTestBars.Bar(bosBar, 128m, 142m, 127.5m, 131m);

            if (!secondObPresent)
            {
                int flipBar = bosBar + 4; // 47 if inside window
                for (int i = bosBar + 1; i < flipBar; i++)
                {
                    bars[i] = PatternEngineTestBars.Bar(i, 130m, 131m, 129m, 130m);
                }

                // Close below Bottom=117 -> flips into Bearish Breaker (flippedAt = 47) if PrecededBySweepOrShift == true!
                bars[flipBar] = PatternEngineTestBars.Bar(flipBar, 120m, 120.5m, 113m, 115m);

                // Stay below 117 until bar 65 (65 - 43 = 22 > MaxZoneAgeBars=20, while 65 - 47 = 18 <= 20!).
                for (int i = flipBar + 1; i < 65; i++)
                {
                    bars[i] = PatternEngineTestBars.Bar(i, 112m, 113m, 111m, 112m);
                }

                // Probe Bearish Breaker [117..124] at bar 65 without closing above Top=124.
                bars[65] = PatternEngineTestBars.Bar(65, 115m, 121m, 114.5m, 116m);
                // Close above Top=124 at bar 68 -> terminal Invalidated (non-double-flip guard).
                bars[68] = PatternEngineTestBars.Bar(68, 120m, 127m, 119.5m, 126m);
                bars[70] = PatternEngineTestBars.Bar(70, 125m, 125.5m, 121m, 122m);
            }
            else
            {
                // Add SwingHigh(45)=142 confirmed on pullback to 132 at bar 47, then 2nd Bullish BOS at bar 50 with OB [125..130].
                bars[44] = PatternEngineTestBars.Bar(44, 131m, 132m, 130.5m, 131.5m);
                bars[45] = PatternEngineTestBars.Bar(45, 132m, 144m, 131.5m, 143m);
                bars[46] = PatternEngineTestBars.Bar(46, 136m, 136.5m, 131m, 132m);
                bars[47] = PatternEngineTestBars.Bar(47, 132m, 132.5m, 127m, 128m);
                bars[48] = PatternEngineTestBars.Bar(48, 128m, 129m, 126m, 127m);
                bars[49] = PatternEngineTestBars.Bar(49, 129.5m, 130m, 125m, 127m);
                bars[50] = PatternEngineTestBars.Bar(50, 130m, 152m, 129.5m, 146m); // BOS #2 above 144 -> OB #2 [125..130]
                bars[51] = PatternEngineTestBars.Bar(51, 145m, 146m, 144m, 145m);
                bars[52] = PatternEngineTestBars.Bar(52, 120m, 121m, 112m, 114m); // Mitigates BOTH OB [117..124] and OB [125..130]!
            }

            return bars;
        }

        // Verify standalone raw sweep hits at bar 39.
        CandleData[] withinBars = BuildBreakerScenario(sweepInsideWindow: true, secondObPresent: false);
        Assert.Equal(1m, Calculate(
            IndicatorType.SmcLiquiditySweep,
            withinBars,
            new CoreSmcLiquiditySweepParameter { SignalPersistenceBars = 0 })
            .GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BullishSweep))[39]);

        // Outside SweepPrecedenceWindowBars=5 (39 -> 48 is 9 bars > 5) with !IsDisplacement: OB is NOT qualified for Breaker flip!
        CandleData[] outsideBars = BuildBreakerScenario(sweepInsideWindow: false, secondObPresent: false);
        IReadOnlyList<decimal?> outsideFlip = Calculate(
            IndicatorType.SmcBreakerBlock,
            outsideBars,
            new CoreSmcBreakerBlockParameter
            {
                ZigZagThresholdPercent = 5m,
                MinObBodyAtrRatio = 0m,
                SweepPrecedenceWindowBars = 5,
                BreakerSignalMode = SmcBreakerSignalMode.OnFlip,
                MaxZoneAgeBars = 20,
                SignalPersistenceBars = 0,
            })
            .GetSeries(nameof(CoreSmcBreakerBlockIndicator.BearishBreaker));
        Assert.Equal(0m, outsideFlip[52]);

        // Inside SweepPrecedenceWindowBars=5 (39 -> 43 is 4 bars <= 5): promotes at bar 47!
        IReadOnlyList<decimal?> insideFlip = Calculate(
            IndicatorType.SmcBreakerBlock,
            withinBars,
            new CoreSmcBreakerBlockParameter
            {
                ZigZagThresholdPercent = 5m,
                MinObBodyAtrRatio = 0m,
                SweepPrecedenceWindowBars = 5,
                BreakerSignalMode = SmcBreakerSignalMode.OnFlip,
                MaxZoneAgeBars = 20,
                SignalPersistenceBars = 0,
            })
            .GetSeries(nameof(CoreSmcBreakerBlockIndicator.BearishBreaker));
        Assert.Equal(-1m, insideFlip[47]);

        // Under OnTouch + MaxZoneAgeBars=20: bar 65 (65-47=18 <= 20, while 65-43=22 > 20) proves FlippedAtIndex reset age clock.
        IIndicatorResult onTouchRes = Calculate(
            IndicatorType.SmcBreakerBlock,
            withinBars,
            new CoreSmcBreakerBlockParameter
            {
                ZigZagThresholdPercent = 5m,
                MinObBodyAtrRatio = 0m,
                SweepPrecedenceWindowBars = 5,
                BreakerSignalMode = SmcBreakerSignalMode.OnTouch,
                MaxZoneAgeBars = 20,
                SignalPersistenceBars = 0,
            });
        Assert.Equal(0m, onTouchRes.GetSeries(nameof(CoreSmcBreakerBlockIndicator.BearishBreaker))[47]);
        Assert.Equal(-1m, onTouchRes.GetSeries(nameof(CoreSmcBreakerBlockIndicator.BearishBreaker))[65]);
        // Non-double-flip guard: bar 68 close > Top=124 invalidates permanently.
        Assert.Equal(0m, onTouchRes.GetSeries(nameof(CoreSmcBreakerBlockIndicator.BullishBreaker))[68]);
        Assert.Equal(0m, onTouchRes.GetSeries(nameof(CoreSmcBreakerBlockIndicator.BullishBreaker))[70]);
        Assert.Equal(0m, onTouchRes.GetSeries(nameof(CoreSmcBreakerBlockIndicator.BearishBreaker))[70]);

        // Multi-zone reverse-loop flip safety at bar 52.
        CandleData[] multiBars = BuildBreakerScenario(sweepInsideWindow: true, secondObPresent: true);
        IReadOnlyList<decimal?> multiFlip = Calculate(
            IndicatorType.SmcBreakerBlock,
            multiBars,
            new CoreSmcBreakerBlockParameter
            {
                ZigZagThresholdPercent = 5m,
                MinObBodyAtrRatio = 0m,
                SweepPrecedenceWindowBars = 15,
                BreakerSignalMode = SmcBreakerSignalMode.OnFlip,
                SignalPersistenceBars = 0,
            })
            .GetSeries(nameof(CoreSmcBreakerBlockIndicator.BearishBreaker));
        Assert.Equal(-1m, multiFlip[52]);
    }

    [Fact]
    public void FairValueGap_PolarityFillModesAndFilledHoldCancellation()
    {
        CandleData[] BuildFvgBars(bool bullishMiddle)
        {
            CandleData[] bars = CreateFlatBars(45, mid: 100m, halfRange: 0.5m);
            bars[22] = PatternEngineTestBars.Bar(22, 100m, 101m, 99.5m, 100.5m);
            bars[23] = bullishMiddle
                ? PatternEngineTestBars.Bar(23, 101m, 107.5m, 100.5m, 107m)
                : PatternEngineTestBars.Bar(23, 107m, 107.5m, 100.5m, 101m);
            bars[24] = PatternEngineTestBars.Bar(24, 106.8m, 108m, 106m, 107.5m);
            for (int i = 25; i < 45; i++)
            {
                bars[i] = PatternEngineTestBars.Bar(i, 107.5m, 108.5m, 107m, 108m);
            }

            return bars;
        }

        var baseFvgParam = new CoreSmcFvgParameter
        {
            FvgMinAtrMultiplier = 0.5m,
            FvgMinPercent = 0m,
            FvgSignalMode = SmcFvgSignalMode.OnCreation,
            SignalPersistenceBars = 0,
        };

        Assert.Equal(1m, Calculate(IndicatorType.SmcFairValueGap, BuildFvgBars(true), baseFvgParam)
            .GetSeries(nameof(CoreSmcFairValueGapIndicator.BullishFvg))[24]);
        Assert.Equal(0m, Calculate(IndicatorType.SmcFairValueGap, BuildFvgBars(false), baseFvgParam)
            .GetSeries(nameof(CoreSmcFairValueGapIndicator.BullishFvg))[24]);

        // CF-06 bug prevention #1: OnCreation + SignalPersistenceBars = 3, filled at t=26 -> hold canceled AT bar 26!
        CandleData[] fillOnCreateBars = BuildFvgBars(true);
        fillOnCreateBars[26] = PatternEngineTestBars.Bar(26, 107m, 107.5m, 101m, 102m);
        IReadOnlyList<decimal?> createHold = Calculate(
            IndicatorType.SmcFairValueGap,
            fillOnCreateBars,
            new CoreSmcFvgParameter
            {
                FvgMinAtrMultiplier = 0.5m,
                FvgMinPercent = 0m,
                FillMode = SmcFvgFillMode.Full,
                FvgSignalMode = SmcFvgSignalMode.OnCreation,
                SignalPersistenceBars = 3,
            })
            .GetSeries(nameof(CoreSmcFairValueGapIndicator.BullishFvg));
        Assert.Equal(1m, createHold[24]);
        Assert.Equal(1m, createHold[25]);
        Assert.Equal(0m, createHold[26]);
        Assert.Equal(0m, createHold[27]);

        // CF-06 bug prevention #2: OnTouch + SignalPersistenceBars = 3, simultaneous OnTouch + Filled at bar 26 preserves bar 26, cancels 27+.
        IReadOnlyList<decimal?> touchFillHold = Calculate(
            IndicatorType.SmcFairValueGap,
            fillOnCreateBars,
            new CoreSmcFvgParameter
            {
                FvgMinAtrMultiplier = 0.5m,
                FvgMinPercent = 0m,
                FillMode = SmcFvgFillMode.Full,
                FvgSignalMode = SmcFvgSignalMode.OnTouch,
                SignalPersistenceBars = 3,
            })
            .GetSeries(nameof(CoreSmcFairValueGapIndicator.BullishFvg));
        Assert.Equal(0m, touchFillHold[24]);
        Assert.Equal(1m, touchFillHold[26]);
        Assert.Equal(0m, touchFillHold[27]);

        // HalfConsequentEncroachment (midpoint = 103.5) vs DynamicShrink (shrunken [101..103]).
        CandleData[] partialBars = BuildFvgBars(true);
        partialBars[26] = PatternEngineTestBars.Bar(26, 107m, 107.5m, 103m, 104m);
        partialBars[27] = PatternEngineTestBars.Bar(27, 105m, 106m, 104.5m, 105.5m);
        partialBars[28] = PatternEngineTestBars.Bar(28, 105.5m, 106.5m, 105m, 106m);
        partialBars[29] = PatternEngineTestBars.Bar(29, 102.5m, 102.8m, 101.5m, 102m);

        IReadOnlyList<decimal?> ceRes = Calculate(
            IndicatorType.SmcFairValueGap,
            partialBars,
            new CoreSmcFvgParameter
            {
                FvgMinAtrMultiplier = 0.5m,
                FvgMinPercent = 0m,
                FillMode = SmcFvgFillMode.HalfConsequentEncroachment,
                FvgSignalMode = SmcFvgSignalMode.OnTouch,
                SignalPersistenceBars = 0,
            })
            .GetSeries(nameof(CoreSmcFairValueGapIndicator.BullishFvg));
        Assert.Equal(1m, ceRes[26]);
        Assert.Equal(0m, ceRes[29]);

        IReadOnlyList<decimal?> shrinkRes = Calculate(
            IndicatorType.SmcFairValueGap,
            partialBars,
            new CoreSmcFvgParameter
            {
                FvgMinAtrMultiplier = 0.5m,
                FvgMinPercent = 0m,
                FillMode = SmcFvgFillMode.DynamicShrink,
                FvgSignalMode = SmcFvgSignalMode.OnTouch,
                MaxTouchSignalsPerZone = 2,
                SignalPersistenceBars = 0,
            })
            .GetSeries(nameof(CoreSmcFairValueGapIndicator.BullishFvg));
        Assert.Equal(1m, shrinkRes[26]);
        Assert.Equal(1m, shrinkRes[29]);
    }

    [Fact]
    public void InversionFvg_RestoresOriginalBoundsUnderDynamicShrink_NonDoubleInversion_AndMaxActiveZonesEviction()
    {
        CandleData[] bars = CreateFlatBars(45, mid: 100m, halfRange: 0.5m);
        // Bullish FVG at bar 24: OriginalBottom = 101, OriginalTop = 106.
        bars[22] = PatternEngineTestBars.Bar(22, 100m, 101m, 99.5m, 100.5m);
        bars[23] = PatternEngineTestBars.Bar(23, 101m, 107.5m, 100.5m, 107m);
        bars[24] = PatternEngineTestBars.Bar(24, 106.8m, 108m, 106m, 107.5m);
        // Partial shrink at bar 25 down to 102.5 (shrunken band [101..102.5]).
        bars[25] = PatternEngineTestBars.Bar(25, 107m, 107.5m, 102.5m, 104m);
        // High[26]=106.1 prevents spurious Bearish FVG on (24,25,26); Close=99.5 < 101 inverts Bullish FVG -> Bearish IFVG!
        bars[26] = PatternEngineTestBars.Bar(26, 105.5m, 106.1m, 99m, 99.5m);
        // Keep bar 27 strictly outside [101..106] and make gap Low[25]-High[27]=2.0 < FvgMinAtrMultiplier? Better: bars[25] had Close=104,
        // if FvgMinPercent = 3m, (102.5 - 100.8)/99.5 = 1.7% < 3% so spurious Bearish FVG on (25,26,27) is skipped cleanly!
        bars[27] = PatternEngineTestBars.Bar(27, 99.5m, 100.8m, 98.5m, 99m);
        // Retest upper restored band [104..105.5] at bar 28 (outside shrunken 102.5, inside Original [101..106])!
        bars[28] = PatternEngineTestBars.Bar(28, 100m, 105.5m, 99.8m, 104m);
        bars[29] = PatternEngineTestBars.Bar(29, 104m, 104.5m, 103.5m, 104m);
        // Close back above OriginalTop=106 at bar 30 -> terminal Invalidated (NO double inversion back to BullishIfvg!).
        bars[30] = PatternEngineTestBars.Bar(30, 104m, 108m, 103.5m, 107.5m);
        bars[31] = PatternEngineTestBars.Bar(31, 107m, 107.5m, 103m, 105m);

        var ifvgParamBase = new CoreSmcInversionFvgParameter
        {
            FvgMinAtrMultiplier = 0.5m,
            FvgMinPercent = 3m, // Bullish FVG at bar 24 is 5/107 = 4.67% >= 3%, while any small drop gap is < 3%.
            SignalPersistenceBars = 0,
        };

        ifvgParamBase.IfvgSignalMode = SmcIfvgSignalMode.OnInversion;
        IReadOnlyList<decimal?> onInv = Calculate(IndicatorType.SmcInversionFvg, bars, ifvgParamBase)
            .GetSeries(nameof(CoreSmcInversionFvgIndicator.BearishIfvg));
        Assert.Equal(-1m, onInv[26]);

        ifvgParamBase.IfvgSignalMode = SmcIfvgSignalMode.OnRetest;
        IIndicatorResult onRetest = Calculate(IndicatorType.SmcInversionFvg, bars, ifvgParamBase);
        Assert.Equal(0m, onRetest.GetSeries(nameof(CoreSmcInversionFvgIndicator.BearishIfvg))[26]);
        Assert.Equal(-1m, onRetest.GetSeries(nameof(CoreSmcInversionFvgIndicator.BearishIfvg))[28]);
        Assert.Equal(0m, onRetest.GetSeries(nameof(CoreSmcInversionFvgIndicator.BullishIfvg))[30]);
        Assert.Equal(0m, onRetest.GetSeries(nameof(CoreSmcInversionFvgIndicator.BullishIfvg))[31]);

        // MaxActiveZones = 5 eviction check: create 6 stacked Bullish FVGs every 4 bars starting at 24..44.
        // Retesting FVG #1 at bar 48 emits 0 (evicted as oldest!), while retesting FVG #6 at bar 50 emits 1 (kept!).
        CandleData[] capBars = CreateFlatBars(55, mid: 100m, halfRange: 0.4m);
        decimal level = 100m;
        int idx = 22;
        for (int g = 0; g < 6; g++)
        {
            capBars[idx] = PatternEngineTestBars.Bar(idx, level, level + 1m, level - 0.5m, level + 0.5m);
            capBars[idx + 1] = PatternEngineTestBars.Bar(idx + 1, level + 1m, level + 8.5m, level + 0.5m, level + 8m);
            capBars[idx + 2] = PatternEngineTestBars.Bar(idx + 2, level + 7.5m, level + 9m, level + 7m, level + 8.5m);
            capBars[idx + 3] = PatternEngineTestBars.Bar(idx + 3, level + 8.5m, level + 10m, level + 8m, level + 9.5m);
            level += 10m;
            idx += 4; // Next iteration starts at idx=26, 30, 34, 38, 42; ends at 45.
        }

        // Current level = 160; last FVG #6 covers [151..157]. Probe FVG #6 first (retained -> 1m), then drop to FVG #1 (evicted -> 0m).
        capBars[46] = PatternEngineTestBars.Bar(46, 158m, 159m, 157.5m, 158.5m);
        capBars[47] = PatternEngineTestBars.Bar(47, 158m, 159m, 157.5m, 158.5m);
        capBars[48] = PatternEngineTestBars.Bar(48, 155m, 155.5m, 153m, 154m);   // FVG #6 [151..157] retest -> retained!
        capBars[49] = PatternEngineTestBars.Bar(49, 105m, 105.5m, 103m, 104m);   // FVG #1 [101..107] retest -> evicted!

        IReadOnlyList<decimal?> capFvg = Calculate(
            IndicatorType.SmcFairValueGap,
            capBars,
            new CoreSmcFvgParameter
            {
                FvgMinAtrMultiplier = 0.5m,
                FvgMinPercent = 0m,
                FvgSignalMode = SmcFvgSignalMode.OnTouch,
                MaxActiveZones = 5,
                SignalPersistenceBars = 0,
            })
            .GetSeries(nameof(CoreSmcFairValueGapIndicator.BullishFvg));
        Assert.Equal(1m, capFvg[48]);
        Assert.Equal(0m, capFvg[49]);
    }

    [Theory]
    [InlineData(103.0)]  // 50% CE penetration without closing below OriginalBottom=101
    [InlineData(100.2)]  // Full 100% wick penetration below OriginalBottom=101 without closing below 101
    public void DecW2_InversionFvg_IgnoresPriorFullWickAndHalfCeFillBeforeClosingInversion(double wickLowDouble)
    {
        decimal wickLow = (decimal)wickLowDouble;
        CandleData[] bars = CreateFlatBars(40, mid: 100m, halfRange: 0.4m);
        // Bullish FVG at bar 24: [101..106] (50% CE = 103.5)
        bars[22] = PatternEngineTestBars.Bar(22, 100m, 101m, 99.5m, 100.5m);
        bars[23] = PatternEngineTestBars.Bar(23, 101m, 107.5m, 100.5m, 107m);
        bars[24] = PatternEngineTestBars.Bar(24, 106.8m, 108m, 106m, 107.5m);
        // Bar 25 wicks into CE or past 100% bottom while closing at 103 >= 101 (not inverted yet)
        bars[25] = PatternEngineTestBars.Bar(25, 107m, 107.5m, wickLow, 104m);
        // Bar 26 closes at 99.5 < 101 -> MUST invert into BearishIfvg!
        bars[26] = PatternEngineTestBars.Bar(26, 103m, 105.5m, 99m, 99.5m);
        // Retest bar 28 inside restored [101..106]
        bars[27] = PatternEngineTestBars.Bar(27, 99.5m, 100.5m, 98.5m, 99m);
        bars[28] = PatternEngineTestBars.Bar(28, 99.5m, 104m, 99m, 100m);

        var onInv = Calculate(IndicatorType.SmcInversionFvg, bars, new CoreSmcInversionFvgParameter
        {
            FvgMinAtrMultiplier = 0.5m,
            FvgMinPercent = 3m,
            IfvgSignalMode = SmcIfvgSignalMode.OnInversion,
            SignalPersistenceBars = 0,
        }).GetSeries(nameof(CoreSmcInversionFvgIndicator.BearishIfvg));
        Assert.Equal(-1m, onInv[26]);

        var onRetest = Calculate(IndicatorType.SmcInversionFvg, bars, new CoreSmcInversionFvgParameter
        {
            FvgMinAtrMultiplier = 0.5m,
            FvgMinPercent = 3m,
            IfvgSignalMode = SmcIfvgSignalMode.OnRetest,
            SignalPersistenceBars = 0,
        }).GetSeries(nameof(CoreSmcInversionFvgIndicator.BearishIfvg));
        Assert.Equal(0m, onRetest[26]);
        Assert.Equal(-1m, onRetest[28]);
    }

    [Fact]
    public void DecW7_7a_OrderBlock_BlocksFallbackWhenMinBodyAtrPositiveAndAtrUnavailableOrZero()
    {
        CandleData[] bars = CreateFlatBars(35, mid: 100m, halfRange: 0.5m);
        // All bullish bars in lookback [16..19] for Bullish BOS at t = 20 while AtrPeriod = 20 (TryAtrCtx(k - 1, 20) == false!)
        for (int i = 16; i <= 19; i++)
        {
            bars[i] = PatternEngineTestBars.Bar(i, 99m, 101m, 98m - (i - 16), 100.5m);
        }

        var ctx = new PatternSeriesContext(bars, bars.Length);
        var trend = Enumerable.Repeat(1, bars.Length).ToArray();
        var prot = Enumerable.Repeat(16, bars.Length).ToArray();
        var ev = new StructureShiftEvent(20, StructureShiftKind.Bos, 1, 10, 105m, 16, 98m);
        var analysis = new StructureShiftAnalysis(new[] { ev }, trend, prot);

        // MinObBodyAtrRatio == 0m allows Fallback even when ATR is unavailable
        var zeroRatioParam = new CoreSmcOrderBlockParameter { AtrPeriod = 20, MaxObLookbackBars = 4, MinObBodyAtrRatio = 0m };
        Assert.True(SmcAnalysisEngine.TryCreateOrderBlockProbe(ctx, analysis, ev, t: 20, zeroRatioParam, out int fallbackIdx));
        Assert.Equal(19, fallbackIdx);

        // MinObBodyAtrRatio > 0m rejects BOTH Primary and Fallback when ATR is unavailable or 0
        var positiveRatioParam = new CoreSmcOrderBlockParameter { AtrPeriod = 20, MaxObLookbackBars = 4, MinObBodyAtrRatio = 0.2m };
        Assert.False(SmcAnalysisEngine.TryCreateOrderBlockProbe(ctx, analysis, ev, t: 20, positiveRatioParam, out int rejectedIdx));
        Assert.Equal(-1, rejectedIdx);

        // Flat constant series after warmup (ATR == 0m) also suppresses Fallback when MinObBodyAtrRatio > 0m
        CandleData[] flatAllZeroAtr = CreateFlatBars(30, mid: 100m, halfRange: 0m);
        var flatCtx = new PatternSeriesContext(flatAllZeroAtr, flatAllZeroAtr.Length);
        var flatEv = new StructureShiftEvent(25, StructureShiftKind.Bos, 1, 10, 100m, 20, 100m);
        var flatAnalysis = new StructureShiftAnalysis(new[] { flatEv }, Enumerable.Repeat(1, 30).ToArray(), Enumerable.Repeat(20, 30).ToArray());
        Assert.False(SmcAnalysisEngine.TryCreateOrderBlockProbe(flatCtx, flatAnalysis, flatEv, t: 25, positiveRatioParam, out int flatRejected));
        Assert.Equal(-1, flatRejected);
    }

    [Fact]
    public void DecW6_ParameterClasses_HaveZeroCrossIndicatorUnusedProperties()
    {
        Assert.Null(typeof(CoreSmcOrderBlockParameter).GetProperty("BreakerSignalMode"));
        Assert.Null(typeof(CoreSmcOrderBlockParameter).GetProperty("SweepPrecedenceWindowBars"));
        Assert.NotNull(typeof(CoreSmcOrderBlockParameter).GetProperty(nameof(CoreSmcOrderBlockParameter.ObSignalMode)));

        Assert.Null(typeof(CoreSmcBreakerBlockParameter).GetProperty("ObSignalMode"));
        Assert.NotNull(typeof(CoreSmcBreakerBlockParameter).GetProperty(nameof(CoreSmcBreakerBlockParameter.BreakerSignalMode)));
        Assert.NotNull(typeof(CoreSmcBreakerBlockParameter).GetProperty(nameof(CoreSmcBreakerBlockParameter.SweepPrecedenceWindowBars)));

        Assert.Null(typeof(CoreSmcFvgParameter).GetProperty("IfvgSignalMode"));
        Assert.NotNull(typeof(CoreSmcFvgParameter).GetProperty(nameof(CoreSmcFvgParameter.FillMode)));
        Assert.NotNull(typeof(CoreSmcFvgParameter).GetProperty(nameof(CoreSmcFvgParameter.FvgSignalMode)));

        Assert.Null(typeof(CoreSmcInversionFvgParameter).GetProperty("FillMode"));
        Assert.Null(typeof(CoreSmcInversionFvgParameter).GetProperty("FvgSignalMode"));
        Assert.NotNull(typeof(CoreSmcInversionFvgParameter).GetProperty(nameof(CoreSmcInversionFvgParameter.IfvgSignalMode)));

        Assert.True(typeof(CoreSmcOrderBlockParameterBase).IsAbstract);
        Assert.True(typeof(CoreSmcFvgParameterBase).IsAbstract);
    }

    [Fact]
    public void DecW8_TerminalZoneImmediateRemoval_PreventsSwapSkipsInReverseScan()
    {
        // Construct 4 Bullish FVGs; expire earlier zones on the same bars where swapped neighbors remain retested.
        CandleData[] bars = CreateFlatBars(65, mid: 100m, halfRange: 0.3m);
        // FVG #1 at bar 24 [101..106] (expires after bar 44 with MaxZoneAgeBars=20)
        bars[22] = PatternEngineTestBars.Bar(22, 100m, 101m, 99.5m, 100.5m);
        bars[23] = PatternEngineTestBars.Bar(23, 101m, 107.5m, 100.5m, 107m);
        bars[24] = PatternEngineTestBars.Bar(24, 106.8m, 108m, 106m, 107.5m);
        // FVG #2 at bar 28 [111..116] (expires after bar 48 with MaxZoneAgeBars=20)
        bars[26] = PatternEngineTestBars.Bar(26, 110m, 111m, 109.5m, 110.5m);
        bars[27] = PatternEngineTestBars.Bar(27, 111m, 117.5m, 110.5m, 117m);
        bars[28] = PatternEngineTestBars.Bar(28, 116.8m, 118m, 116m, 117.5m);
        // FVG #3 at bar 44 [121..126] (replaces idx=0 when #1 expires at bar 45 via RemoveAtSwapLast!)
        for (int i = 29; i < 42; i++) bars[i] = PatternEngineTestBars.Bar(i, 120m, 120.5m, 119.5m, 120m);
        bars[42] = PatternEngineTestBars.Bar(42, 120m, 121m, 119.5m, 120.5m);
        bars[43] = PatternEngineTestBars.Bar(43, 121m, 127.5m, 120.5m, 127m);
        bars[44] = PatternEngineTestBars.Bar(44, 126.8m, 128m, 126m, 127.5m);
        for (int i = 45; i < 49; i++) bars[i] = PatternEngineTestBars.Bar(i, 127m, 128m, 126.5m, 127.5m);
        // Bar 49: FVG #2 expires at idx=1 while FVG #3 sits at idx=0 (swapped earlier) and gets retested on bar 49 -> MUST NOT be skipped!
        bars[49] = PatternEngineTestBars.Bar(49, 126m, 127m, 123m, 125m);

        IReadOnlyList<decimal?> bull = Calculate(
            IndicatorType.SmcFairValueGap,
            bars,
            new CoreSmcFvgParameter
            {
                FvgMinAtrMultiplier = 0.5m,
                FvgMinPercent = 0m,
                FvgSignalMode = SmcFvgSignalMode.OnTouch,
                MaxZoneAgeBars = 20,
                MaxActiveZones = 5,
                SignalPersistenceBars = 0,
            }).GetSeries(nameof(CoreSmcFairValueGapIndicator.BullishFvg));

        Assert.Equal(1m, bull[49]);
    }

    [Fact]
    public void DecW8_SameBarMultipleInversions_EvictsSmallestZoneIdDeterministically()
    {
        // Stack 5 Bullish FVGs every 4 bars ([101..107], [111..117], [121..127], [131..137], [141..147]).
        // Invert ALL 5 on the exact same bar (FlippedAtIndex identical!) -> reverse scan populates bearZones in
        // reverse ZoneId order [5,4,3,2,1]. A 6th Bearish IFVG then triggers MaxActiveZones=5 eviction and MUST
        // deterministically evict ZoneId #1 [101..107] (not ZoneId #5 at buffer[0]), retaining ZoneId #2 [111..117]..#5.
        CandleData[] bars = CreateFlatBars(65, mid: 100m, halfRange: 0.3m);
        decimal level = 100m;
        int cur = 22;
        for (int g = 0; g < 5; g++)
        {
            bars[cur] = PatternEngineTestBars.Bar(cur, level, level + 1m, level - 0.5m, level + 0.5m);
            bars[cur + 1] = PatternEngineTestBars.Bar(cur + 1, level + 1m, level + 8.5m, level + 0.5m, level + 8m);
            bars[cur + 2] = PatternEngineTestBars.Bar(cur + 2, level + 7.5m, level + 9m, level + 6m, level + 8.5m);   // FVG [level+1 .. level+6]
            // Make cur+3 bearish (C < O) and High >= next level+0.5 so NO intermediate FVGs form between steps!
            bars[cur + 3] = PatternEngineTestBars.Bar(cur + 3, level + 9m, level + 10.5m, level + 8m, level + 8.5m);
            level += 10m;
            cur += 4; // cur reaches 42 (exact 5 FVGs confirmed at 24, 28, 32, 36, 40)
        }

        // Bar 42: single candle closing at 90m (< 101) with Close > Open so (41, 42, 43) does NOT emit a spurious Bearish FVG.
        bars[42] = PatternEngineTestBars.Bar(42, 89.8m, 149.5m, 89.5m, 90m);
        bars[43] = PatternEngineTestBars.Bar(43, 90m, 91m, 89m, 90.5m);

        // Build 6th Bullish FVG [71..76] at bars 44..46, then invert at bar 47 -> bearZones must evict 1 of the 5 tied at bar 42!
        bars[44] = PatternEngineTestBars.Bar(44, 70m, 71m, 69.5m, 70.5m);
        bars[45] = PatternEngineTestBars.Bar(45, 71m, 78.5m, 70.5m, 78m);
        bars[46] = PatternEngineTestBars.Bar(46, 77.5m, 79m, 76m, 78.5m);
        // Bar 47 closes at 68m (< 71) with Close > Open -> inverts FVG #6 into 6th BearishIfvg cleanly (evicting ZoneId #1 [101..106]!)
        bars[47] = PatternEngineTestBars.Bar(47, 67.8m, 78.5m, 67.5m, 68m);
        bars[48] = PatternEngineTestBars.Bar(48, 69m, 96m, 68.5m, 95m);
        // Bar 49 probe evicted Zone #1 [101..106] (below Zone #2 [111..116]) -> MUST be 0m!
        bars[49] = PatternEngineTestBars.Bar(49, 95m, 105m, 94.5m, 104m);
        bars[50] = PatternEngineTestBars.Bar(50, 104m, 105m, 103m, 104m);
        // Bar 51 probe retained Zone #2 [111..116] -> MUST be -1m!
        bars[51] = PatternEngineTestBars.Bar(51, 108m, 114m, 107.5m, 113m);

        IReadOnlyList<decimal?> bear = Calculate(
            IndicatorType.SmcInversionFvg,
            bars,
            new CoreSmcInversionFvgParameter
            {
                FvgMinAtrMultiplier = 0m,
                FvgMinPercent = 2.0m,
                IfvgSignalMode = SmcIfvgSignalMode.OnRetest,
                MaxActiveZones = 5,
                SignalPersistenceBars = 0,
            }).GetSeries(nameof(CoreSmcInversionFvgIndicator.BearishIfvg));

        Assert.Equal(0m, bear[49]);
        Assert.Equal(-1m, bear[51]);
    }
}
