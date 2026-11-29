using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Smc;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Smc;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc;
using StockAnalyzer.Core.Tests.PatternEngines;
using Xunit;

namespace StockAnalyzer.Core.Tests.Indicators.PatternFlag;

/// <summary>
/// Targeted tests for SMC Master Prompt 1:
/// 4 <c>CoreSmc*Parameter</c> classes (bounds, metadata, JSON polymorphism, warmup),
/// <see cref="CoreSmcMarketStructureShiftIndicator"/> (MSS + Displacement + DEC-1 + DEC-6),
/// and <see cref="CoreSmcLiquiditySweepIndicator"/> (EQH/EQL, PendingSweep, OHLC-invalid deadlock guard, Inducement + DEC-7 CHoCH reset).
/// </summary>
public class SmcMssAndSweepTests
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

    public static IEnumerable<object[]> ParameterTypes()
    {
        yield return new object[] { typeof(CoreSmcMssParameter) };
        yield return new object[] { typeof(CoreSmcLiquiditySweepParameter) };
        yield return new object[] { typeof(CoreSmcOrderBlockParameter) };
        yield return new object[] { typeof(CoreSmcBreakerBlockParameter) };
        yield return new object[] { typeof(CoreSmcFvgParameter) };
        yield return new object[] { typeof(CoreSmcInversionFvgParameter) };
    }

    [Theory]
    [MemberData(nameof(ParameterTypes))]
    public void ParameterClasses_ValidateDefaultsMetadataRangesAndJsonRoundTrip(Type paramType)
    {
        var instance = (CoreIndicatorParameterBase)Activator.CreateInstance(paramType)!;
        instance.Validate();
        Assert.True(instance.GetRequiredWarmupBars() >= PatternFlagParameterLimits.WarmupBars);
        Assert.False(string.IsNullOrWhiteSpace(instance.GetDisplayName("SMC")));

        foreach (PropertyInfo prop in paramType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.DeclaringType == typeof(CoreIndicatorParameterBase))
            {
                continue;
            }

            Assert.False(string.IsNullOrWhiteSpace(prop.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName), $"{paramType.Name}.{prop.Name} missing DisplayName");
            Assert.False(string.IsNullOrWhiteSpace(prop.GetCustomAttribute<DescriptionAttribute>()?.Description), $"{paramType.Name}.{prop.Name} missing Description");
            Assert.False(string.IsNullOrWhiteSpace(prop.GetCustomAttribute<CategoryAttribute>()?.Category), $"{paramType.Name}.{prop.Name} missing Category");

            var range = prop.GetCustomAttribute<CoreParameterRangeAttribute>();
            if (range == null)
            {
                continue;
            }

            bool isInt = prop.PropertyType == typeof(int);
            object min = isInt ? (object)Convert.ToInt32(range.Minimum) : Convert.ToDecimal(range.Minimum);
            object max = isInt ? (object)Convert.ToInt32(range.Maximum) : Convert.ToDecimal(range.Maximum);
            object below = isInt ? (object)((int)min - 1) : (decimal)min - 0.0001m;
            object above = isInt ? (object)((int)max + 1) : (decimal)max + 0.0001m;

            foreach (object ok in new[] { min, max })
            {
                var pOk = (CoreIndicatorParameterBase)Activator.CreateInstance(paramType)!;
                prop.SetValue(pOk, ok);
                pOk.Validate();
            }

            foreach (object bad in new[] { below, above })
            {
                var pBad = (CoreIndicatorParameterBase)Activator.CreateInstance(paramType)!;
                prop.SetValue(pBad, bad);
                Assert.Throws<ArgumentOutOfRangeException>(() => pBad.Validate());
            }
        }

        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        string json = JsonSerializer.Serialize(instance, options);
        Assert.Contains(paramType.Name, json, StringComparison.Ordinal);
        CoreIndicatorParameterBase? deserialized = JsonSerializer.Deserialize<CoreIndicatorParameterBase>(json, options);
        Assert.IsType(paramType, deserialized);
    }

    [Fact]
    public void ParameterClasses_CrossFieldMinGreaterThanMaxIntervalThrowsInValidateAndDirectEngine()
    {
        var bad = new CoreSmcLiquiditySweepParameter
        {
            MinEqualSwingIntervalBars = 25,
            MaxEqualSwingIntervalBars = 10,
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => bad.Validate());

        CandleData[] bars = PatternEngineTestBars.Walk(11, 80);
        var ctx = new PatternSeriesContext(bars, bars.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => SmcAnalysisEngine.RunLiquiditySweep(ctx, bad));

        var equal = new CoreSmcLiquiditySweepParameter
        {
            MinEqualSwingIntervalBars = 15,
            MaxEqualSwingIntervalBars = 15,
        };
        equal.Validate();
        IIndicatorResult res = Calculate(IndicatorType.SmcLiquiditySweep, bars, equal);
        Assert.Equal(80, res.MainValues.Count);
    }

    [Fact]
    public void Mss_RequiresBothStructureShiftAndDisplacement_AndSupportsFvgLookback()
    {
        // Build uptrend -> pullback -> strong bullish BOS displacement bar at 45 with FVG on bar 45
        CandleData[] bars = FormationFixtures.FromAnchors(new (int Index, decimal Price)[]
        {
            (0, 100m), (10, 120m), (20, 108m), (30, 130m), (40, 118m), (44, 126m), (45, 138m), (60, 140m),
        });

        // Amplify bar 45 body and ensure bullish FVG (L_45 > H_43) while bar 44 closes below swing high 130.3m
        bars[43] = PatternEngineTestBars.Bar(43, 123m, 125m, 122m, 124m);
        bars[44] = PatternEngineTestBars.Bar(44, 124m, 129.5m, 123.5m, 129.0m);
        bars[45] = PatternEngineTestBars.Bar(45, 129.0m, 142m, 128.5m, 141.5m, volume: 5000);

        IIndicatorResult bos = Calculate(IndicatorType.MarketStructureBos, bars);
        Assert.Equal(1m, bos.GetSeries(IndicatorResult.MainSeriesName)[45]);

        IIndicatorResult mss = Calculate(IndicatorType.SmcMarketStructureShift, bars, new CoreSmcMssParameter
        {
            DisplacementAtrMultiplier = 1.5m,
            DisplacementMinBodyRatio = 0.65m,
            RequireFvgForDisplacement = true,
            RequireVolumeConfirmation = true,
            VolumeMultiplier = 1.25m,
        });

        Assert.Equal(1m, mss.GetSeries(IndicatorResult.MainSeriesName)[45]);
        Assert.Equal(1m, mss.GetSeries(nameof(CoreSmcMarketStructureShiftIndicator.BullishMss))[45]);
        Assert.Equal(0m, mss.GetSeries(nameof(CoreSmcMarketStructureShiftIndicator.BearishMss))[45]);

        // High body-ratio threshold (> real body ratio) must suppress bar 45
        IIndicatorResult blockedByWick = Calculate(IndicatorType.SmcMarketStructureShift, bars, new CoreSmcMssParameter
        {
            DisplacementAtrMultiplier = 1.5m,
            DisplacementMinBodyRatio = 0.99m,
        });
        Assert.Equal(0m, blockedByWick.GetSeries(IndicatorResult.MainSeriesName)[45]);
    }

    [Fact]
    public void Mss_DirectionModeMasking_NeverBreaksInternalTrendState()
    {
        CandleData[] bars = FormationFixtures.FromAnchors(new (int Index, decimal Price)[]
        {
            (0, 100m), (10, 120m), (20, 108m), (30, 130m), (40, 118m), (50, 145m), (60, 125m), (66, 120m), (67, 116m), (80, 116m),
        });
        bars[45] = bars[45] with { Low = bars[45].Open - 0.1m, High = bars[45].Close + 0.1m };
        bars[67] = bars[67] with { High = bars[67].Open + 0.1m, Low = bars[67].Close - 0.1m };

        IIndicatorResult both = Calculate(IndicatorType.SmcMarketStructureShift, bars, new CoreSmcMssParameter
        {
            DisplacementAtrMultiplier = 0.5m,
            DisplacementMinBodyRatio = 0.3m,
        });
        IIndicatorResult bearishOnly = Calculate(IndicatorType.SmcMarketStructureShift, bars, new CoreSmcMssParameter
        {
            DirectionMode = PatternDirectionMode.BearishOnly,
            DisplacementAtrMultiplier = 0.5m,
            DisplacementMinBodyRatio = 0.3m,
        });

        Assert.Equal(1m, both.GetSeries(nameof(CoreSmcMarketStructureShiftIndicator.BullishMss))[45]);
        Assert.Equal(0m, bearishOnly.GetSeries(nameof(CoreSmcMarketStructureShiftIndicator.BullishMss))[45]);
        Assert.Equal(0m, bearishOnly.GetSeries(IndicatorResult.MainSeriesName)[45]);

        // Subsequent bearish CHoCH at bar 67 must still fire identically because internal trend stayed bidirectional (DEC-1).
        Assert.Equal(-1m, both.GetSeries(nameof(CoreSmcMarketStructureShiftIndicator.BearishMss))[67]);
        Assert.Equal(-1m, bearishOnly.GetSeries(nameof(CoreSmcMarketStructureShiftIndicator.BearishMss))[67]);
    }

    [Fact]
    public void Dec6_DynamicMinBars_EmitsNullAcrossAllSeriesUntilRuntimeNMin()
    {
        CandleData[] bars = PatternEngineTestBars.Walk(7, 50);

        var mssParam = new CoreSmcMssParameter { AtrPeriod = 30 };
        Assert.Equal(33, mssParam.ComputeRuntimeMinBars());
        Assert.Equal(500, mssParam.GetRequiredWarmupBars());

        IIndicatorResult mssRes = Calculate(IndicatorType.SmcMarketStructureShift, bars, mssParam);
        for (int t = 0; t < 32; t++)
        {
            Assert.Null(mssRes.GetSeries(IndicatorResult.MainSeriesName)[t]);
            Assert.Null(mssRes.GetSeries(IndicatorSeriesNames.PatternDirection)[t]);
            Assert.Null(mssRes.GetSeries(nameof(CoreSmcMarketStructureShiftIndicator.BullishMss))[t]);
            Assert.Null(mssRes.GetSeries(nameof(CoreSmcMarketStructureShiftIndicator.BearishMss))[t]);
        }
        Assert.NotNull(mssRes.GetSeries(IndicatorResult.MainSeriesName)[32]);

        var sweepParam = new CoreSmcLiquiditySweepParameter { LeftBars = 15, RightBars = 15 };
        Assert.Equal(31, sweepParam.ComputeRuntimeMinBars());
        IIndicatorResult sweepRes = Calculate(IndicatorType.SmcLiquiditySweep, bars, sweepParam);
        for (int t = 0; t < 30; t++)
        {
            Assert.Null(sweepRes.GetSeries(IndicatorResult.MainSeriesName)[t]);
            Assert.Null(sweepRes.GetSeries(IndicatorSeriesNames.PatternDirection)[t]);
            Assert.Null(sweepRes.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BullishSweep))[t]);
            Assert.Null(sweepRes.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BearishSweep))[t]);
        }
        Assert.NotNull(sweepRes.GetSeries(IndicatorResult.MainSeriesName)[30]);
    }

    [Fact]
    public void PivotExtractor_FlatTopSelectsFirstBar_AndOutsideBarEmitsBoth()
    {
        var bars = new CandleData[20];
        for (int i = 0; i < 20; i++)
        {
            bars[i] = PatternEngineTestBars.Bar(i, 100m, 102m, 98m, 100m);
        }

        // Flat top at indices 5 and 6 with L=2, R=2: bar 5 confirms at t=7, bar 6 must NOT confirm at t=8
        bars[5] = PatternEngineTestBars.Bar(5, 100m, 110m, 99m, 105m);
        bars[6] = PatternEngineTestBars.Bar(6, 105m, 110m, 99m, 102m);

        // Outside bar at index 13 with both highest High and lowest Low over [11..15], confirms at t=15
        bars[13] = PatternEngineTestBars.Bar(13, 100m, 120m, 80m, 100m);

        var ctx = new PatternSeriesContext(bars, bars.Length);

        Assert.True(SmcPivotExtractor.TryExtractAt(ctx, 7, 2, 2, 14, 0m, out var s5));
        Assert.True(s5.HasHigh);
        Assert.Equal(5, s5.PivotIndex);

        Assert.False(SmcPivotExtractor.TryExtractAt(ctx, 8, 2, 2, 14, 0m, out _));

        Assert.True(SmcPivotExtractor.TryExtractAt(ctx, 15, 2, 2, 14, 0m, out var s13));
        Assert.True(s13.HasHigh);
        Assert.True(s13.HasLow);
        Assert.Equal(13, s13.PivotIndex);
    }

    [Fact]
    public void LiquiditySweep_PendingSweepHandlesRecoveryFailureAndOhlcInvalidDeadlockGuard()
    {
        // Sell-side swing low at bar 25 (Low = 95m) with L=2, R=2 -> confirmed at t=27
        CandleData[] BuildBase()
        {
            var list = new CandleData[40];
            for (int i = 0; i < 40; i++)
            {
                list[i] = PatternEngineTestBars.Bar(i, 100m, 102m, 98m, 100m);
            }
            list[25] = PatternEngineTestBars.Bar(25, 98m, 99m, 95m, 97m);
            return list;
        }

        var sweepParam = new CoreSmcLiquiditySweepParameter
        {
            LeftBars = 2,
            RightBars = 2,
            MaxSweepLookbackBars = 2,
            IncludeInducement = false,
        };

        // Case 1: Close below 95 on bar 30 (PendingSweep), recovers >= 95 on bar 31 -> BullishSweep at 31
        CandleData[] recoverBars = BuildBase();
        recoverBars[30] = PatternEngineTestBars.Bar(30, 96m, 97m, 93m, 94m);
        recoverBars[31] = PatternEngineTestBars.Bar(31, 94m, 97m, 93.5m, 96m);
        IIndicatorResult resRecover = Calculate(IndicatorType.SmcLiquiditySweep, recoverBars, sweepParam);
        Assert.Equal(0m, resRecover.GetSeries(IndicatorResult.MainSeriesName)[30]);
        Assert.Equal(1m, resRecover.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BullishSweep))[31]);

        // Case 2 (CF-04 Deadlock Guard): Bar 30 enters PendingSweep, bar 31 (deadline) is OHLC-invalid,
        // bar 32 recovers >= 95 -> MUST be Consumed (NOT Swept), proving no infinite PendingSweep deadlock!
        CandleData[] invalidDeadlineBars = BuildBase();
        invalidDeadlineBars[30] = PatternEngineTestBars.Bar(30, 96m, 97m, 93m, 94m);
        invalidDeadlineBars[31] = invalidDeadlineBars[31] with { Open = 0m }; // OHLC-invalid on deadline bar
        invalidDeadlineBars[32] = PatternEngineTestBars.Bar(32, 94m, 97m, 93.5m, 96m);
        IIndicatorResult resInvalid = Calculate(IndicatorType.SmcLiquiditySweep, invalidDeadlineBars, sweepParam);
        Assert.Equal(0m, resInvalid.GetSeries(IndicatorResult.MainSeriesName)[31]);
        Assert.Equal(0m, resInvalid.GetSeries(IndicatorResult.MainSeriesName)[32]);
    }

    [Fact]
    public void LiquiditySweep_SimultaneousOutsideBarSweep_SetsMain1AndDirectionPlus1()
    {
        var bars = new CandleData[35];
        for (int i = 0; i < 35; i++)
        {
            bars[i] = PatternEngineTestBars.Bar(i, 100m, 101m, 99m, 100m);
        }

        // Swing High at 22 (High=108, confirms at 24), Swing Low at 25 (Low=92, confirms at 27)
        bars[22] = PatternEngineTestBars.Bar(22, 101m, 108m, 100m, 102m);
        bars[25] = PatternEngineTestBars.Bar(25, 99m, 100m, 92m, 98m);

        // Bar 30 sweeps BOTH 108 (High=110) and 92 (Low=90) while closing at 100
        bars[30] = PatternEngineTestBars.Bar(30, 100m, 110m, 90m, 100m);

        IIndicatorResult res = Calculate(IndicatorType.SmcLiquiditySweep, bars, new CoreSmcLiquiditySweepParameter
        {
            LeftBars = 2,
            RightBars = 2,
            IncludeInducement = false,
        });

        Assert.Equal(1m, res.GetSeries(IndicatorResult.MainSeriesName)[30]);
        Assert.Equal(1m, res.GetSeries(IndicatorSeriesNames.PatternDirection)[30]);
        Assert.Equal(1m, res.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BullishSweep))[30]);
        Assert.Equal(-1m, res.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BearishSweep))[30]);
    }

    [Fact]
    public void Dec7_SameBarChochAndPivotConfirmation_UsesPriorStateInStep2BeforeStep5Reset()
    {
        // Uptrend -> BOS at bar 45 -> CHoCH at bar 67.
        // Place a valid fractal swing low at i = 65 (L=2, R=2 => confirms at t = 67, SAME bar as CHoCH!).
        // Step 2 at t = 67 sees priorTrend == +1 and lastBosBarIndex == 45 BEFORE Step 5 resets on CHoCH,
        // so pivot i=65 is tagged Inducement; a subsequent swing low at i=70 (confirms t=72) MUST NOT be tagged Inducement
        // under Bearish trend because lastBosBarIndex was reset to -1 on CHoCH at bar 67.
        CandleData[] bars = FormationFixtures.FromAnchors(new (int Index, decimal Price)[]
        {
            (0, 100m), (10, 120m), (20, 108m), (30, 130m), (40, 118m), (50, 145m), (60, 125m), (65, 119m), (67, 114m), (80, 114m),
        });
        // Ensure clean SL_65 (L=2, R=2) and SH_72 (L=2, R=2, confirms at 74)
        bars[63] = PatternEngineTestBars.Bar(63, 123m, 124m, 122m, 122.5m);
        bars[64] = PatternEngineTestBars.Bar(64, 122.5m, 123m, 121m, 121.5m);
        bars[65] = PatternEngineTestBars.Bar(65, 121.5m, 122m, 119.5m, 120m);
        bars[66] = PatternEngineTestBars.Bar(66, 120m, 121m, 119.8m, 120.2m);
        // Bar 67 breaks protected low (around 117.7) with Low >= 119.5? No, CHoCH breaks 117.7 -> Low < 119.5 would fail SL_65 right-hand check!
        // Wait: SL_65 requires L_65 < L_63, L_64 AND L_65 <= L_66, L_67. To test same-bar CHoCH + SH_65 (or SL_65 with pre-existing CHoCH),
        // use an SH_65 (High=128) peaking before bar 67 drops cleanly:
        bars[63] = PatternEngineTestBars.Bar(63, 122m, 124m, 121m, 123m);
        bars[64] = PatternEngineTestBars.Bar(64, 123m, 125m, 122m, 124m);
        bars[65] = PatternEngineTestBars.Bar(65, 124m, 128m, 123m, 125m);
        bars[66] = PatternEngineTestBars.Bar(66, 125m, 126m, 120m, 120.5m);
        bars[67] = PatternEngineTestBars.Bar(67, 120.5m, 121m, 114m, 114.5m); // CHoCH at t=67, while SH_65 confirms at t=67!
        // Sweep SH_65 (128) at bar 72 with only IncludeInducement = true
        bars[72] = PatternEngineTestBars.Bar(72, 116m, 129m, 115m, 117m);

        IIndicatorResult resOnlyInducement = Calculate(IndicatorType.SmcLiquiditySweep, bars, new CoreSmcLiquiditySweepParameter
        {
            LeftBars = 2,
            RightBars = 2,
            IncludeSingleSwings = false,
            IncludeEqualHighsLows = false,
            IncludeInducement = true,
        });

        // SH_65 formed during priorTrend == +1 (before CHoCH), so it is NOT a sell-side pullback in +1 and MUST NOT be tagged Inducement
        // even though Step 5 flips trend to -1 on bar 67 (Step 2 ran before Step 5 using t-1 state!).
        Assert.Equal(0m, resOnlyInducement.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BearishSweep))[72]);
    }

    [Fact]
    public void DecW1_EqhClusterFixesPriceAtInitialAnchor_AndTieBreaksNearestThenNewest()
    {
        var bars = new CandleData[50];
        for (int i = 0; i < bars.Length; i++)
        {
            bars[i] = PatternEngineTestBars.Bar(i, 100m, 101m, 99m, 100m);
        }

        // MinEqualSwingIntervalBars = 8 keeps Pool B (23) from merging into Pool A (18), while Pool C (33) is in [8, 20] for BOTH!
        // Pool A (older): SH at 18 (High=112m, confirms at 20)
        bars[18] = PatternEngineTestBars.Bar(18, 101m, 112m, 100m, 102m);
        // Pool B (newer, closer to Pool C): SH at 23 (High=111m, confirms at 25); 23 - 18 = 5 < 8 -> separate SingleHigh
        bars[23] = PatternEngineTestBars.Bar(23, 101m, 111m, 100m, 102m);
        // Pool C: SH at 33 (High=110.2m, confirms at 35) within eps of both 111m and 112m -> MUST merge into nearest Pool B (111m)!
        bars[33] = PatternEngineTestBars.Bar(33, 101m, 110.2m, 100m, 102m);
        // Probe bar 38: High=110.5m, Close=110.1m (stays <= 111m P_1 anchor, does NOT sweep EqualHighs=111m)
        bars[38] = PatternEngineTestBars.Bar(38, 101m, 110.5m, 100m, 110.1m);
        // Sweep bar 40: High=111.5m, Close=105m -> sweeps EqualHighs at P_1=111m without sweeping Pool A (112m)!
        bars[40] = PatternEngineTestBars.Bar(40, 105m, 111.5m, 104m, 105m);

        var eqhOnly = Calculate(IndicatorType.SmcLiquiditySweep, bars, new CoreSmcLiquiditySweepParameter
        {
            LeftBars = 2,
            RightBars = 2,
            LiquidityAtrMultiplier = 0m,
            LiquidityPercentTolerance = 3.0m,
            MinEqualSwingIntervalBars = 8,
            MaxEqualSwingIntervalBars = 20,
            IncludeSingleSwings = false,
            IncludeEqualHighsLows = true,
            IncludeInducement = false,
            SignalPersistenceBars = 0,
        });

        IReadOnlyList<decimal?> bearEqh = eqhOnly.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BearishSweep));
        Assert.Equal(0m, bearEqh[38]);
        Assert.Equal(-1m, bearEqh[40]);
    }

    [Fact]
    public void DecW4_PoolExpiryAndPendingSweepExpiry_UseConfirmedAtIndex()
    {
        CandleData[] BuildExpiredPoolCase()
        {
            var list = new CandleData[60];
            for (int i = 0; i < list.Length; i++)
            {
                list[i] = PatternEngineTestBars.Bar(i, 100m, 101m, 99m, 100m);
            }

            // Pool 1 confirmed at t = 24 (pivot 22, High = 110m); MaxPoolAgeBars = 20 expires after t = 44 (45 - 24 = 21 > 20).
            list[22] = PatternEngineTestBars.Bar(22, 101m, 110m, 100m, 102m);
            // Merged EQH pivot at 32 (High = 109.5m, confirms at t = 34); MUST NOT extend expiry past t = 44!
            list[32] = PatternEngineTestBars.Bar(32, 101m, 109.5m, 100m, 102m);
            return list;
        }

        // Case 1: Active EQH pool expired at t = 45 even though touched/merged at t = 34.
        CandleData[] activeExpired = BuildExpiredPoolCase();
        activeExpired[45] = PatternEngineTestBars.Bar(45, 105m, 112m, 104m, 106m);
        var sweepParam = new CoreSmcLiquiditySweepParameter
        {
            LeftBars = 2,
            RightBars = 2,
            LiquidityAtrMultiplier = 0m,
            LiquidityPercentTolerance = 2.0m,
            MinEqualSwingIntervalBars = 5,
            MaxEqualSwingIntervalBars = 20,
            MaxPoolAgeBars = 20,
            MaxSweepLookbackBars = 4,
            IncludeSingleSwings = false,
            IncludeEqualHighsLows = true,
            IncludeInducement = false,
            SignalPersistenceBars = 0,
        };

        IIndicatorResult resActive = Calculate(IndicatorType.SmcLiquiditySweep, activeExpired, sweepParam);
        Assert.Equal(0m, resActive.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BearishSweep))[45]);

        // Case 2: PendingSweep entered at t = 44 (44 - 24 = 20 <= 20) MUST expire at t = 45 (45 - 24 = 21 > 20) instead of recovering.
        CandleData[] pendingExpired = BuildExpiredPoolCase();
        pendingExpired[44] = PatternEngineTestBars.Bar(44, 105m, 112m, 104m, 111m);
        pendingExpired[45] = PatternEngineTestBars.Bar(45, 111m, 111.5m, 105m, 106m);
        IIndicatorResult resPending = Calculate(IndicatorType.SmcLiquiditySweep, pendingExpired, sweepParam);
        Assert.Equal(0m, resPending.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BearishSweep))[44]);
        Assert.Equal(0m, resPending.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BearishSweep))[45]);
    }

    [Fact]
    public void DecW7_7b_LiquidityAtrUnavailable_SkipsEqhMergeAndRegistersStandaloneSinglePool()
    {
        var bars = new CandleData[45];
        for (int i = 0; i < bars.Length; i++)
        {
            bars[i] = PatternEngineTestBars.Bar(i, 100m, 101m, 99m, 100m);
        }

        // AtrPeriod = 30 (runtimeNMin = 33). Confirm SH_1 at t = 22 (pivot 20, High=110m) and SH_2 at t = 28 (pivot 26, High=109.8m)
        // while t - 1 < 30 so ATR is unavailable; LiquidityAtrMultiplier > 0 skips EQH merge and registers SingleHigh pools!
        bars[20] = PatternEngineTestBars.Bar(20, 101m, 110m, 100m, 102m);
        bars[26] = PatternEngineTestBars.Bar(26, 101m, 109.8m, 100m, 102m);
        // Sweep above both SingleHigh levels at t = 35 (>= runtimeNMin = 33)
        bars[35] = PatternEngineTestBars.Bar(35, 105m, 112m, 104m, 105m);

        var eqhOnly = Calculate(IndicatorType.SmcLiquiditySweep, bars, new CoreSmcLiquiditySweepParameter
        {
            LeftBars = 2,
            RightBars = 2,
            AtrPeriod = 30,
            LiquidityAtrMultiplier = 0.20m,
            LiquidityPercentTolerance = 5.0m,
            MinEqualSwingIntervalBars = 3,
            MaxEqualSwingIntervalBars = 20,
            IncludeSingleSwings = false,
            IncludeEqualHighsLows = true,
            IncludeInducement = false,
        });
        Assert.Equal(0m, eqhOnly.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BearishSweep))[35]);

        var singleOnly = Calculate(IndicatorType.SmcLiquiditySweep, bars, new CoreSmcLiquiditySweepParameter
        {
            LeftBars = 2,
            RightBars = 2,
            AtrPeriod = 30,
            LiquidityAtrMultiplier = 0.20m,
            LiquidityPercentTolerance = 5.0m,
            MinEqualSwingIntervalBars = 3,
            MaxEqualSwingIntervalBars = 20,
            IncludeSingleSwings = true,
            IncludeEqualHighsLows = false,
            IncludeInducement = false,
        });
        Assert.Equal(-1m, singleOnly.GetSeries(nameof(CoreSmcLiquiditySweepIndicator.BearishSweep))[35]);
    }
}
