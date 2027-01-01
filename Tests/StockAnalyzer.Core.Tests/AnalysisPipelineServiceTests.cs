using Moq;
using Xunit;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Tests;

/// <summary>
/// Tests for AnalysisPipelineService verifying pipeline-level behavior:
/// indicator creation via IIndicatorFactory, error isolation between indicators,
/// DAG dependency sorting, indicator-on-indicator chaining, and dynamic adaptive modulation.
/// </summary>
public class AnalysisPipelineServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefinedUnregisteredOnly_UsesActualRegistryAndKeepsExistingPrecedence(bool asynchronous)
    {
        var candles = CreateTestCandles(24);
        var factory = IndicatorFactory.Default;
        async Task<Dictionary<string, IIndicatorResult>> Run(IIndicatorFactory f, params CoreIndicatorSettings[] rows)
        {
            var pipe = new AnalysisPipelineService(indicatorFactory: f);
            return asynchronous ? await pipe.CalculateIndicatorsAsync(candles, rows) : pipe.CalculateIndicators(candles, rows);
        }
        var missing = Enum.GetValues<IndicatorType>().Distinct().Where(type => !factory.IsRegistered(type)).ToArray();
        Assert.Contains(missing, type => type.ToString() == "CupHandle");
        var rows = missing.SelectMany(type => new[] { false, true }.Select(enabled =>
            new CoreIndicatorSettings { Id = $"{type}-{enabled}", TypeEnum = type, IsEnabled = enabled })).ToArray();
        var control = CreateSetting("registered", IndicatorType.SMA);
        var normal = await Run(factory, control);
        var mixed = await Run(factory, rows.Append(control).ToArray());
        Assert.Equal(normal[control.Id].MainValues, mixed[control.Id].MainValues);
        foreach (var row in rows)
        {
            var expected = ScreenerHistoryRequirements.NeedsVerifiedHistory(row.TypeEnum)
                ? FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(row.TypeEnum)
                : IndicatorTimeframePolicy.RequiresCanonicalDaily(row.TypeEnum!.Value)
                    ? IndicatorTimeframePolicy.CanonicalDailyRequired : $"Indicator unavailable (unregistered): {row.TypeEnum}.";
            Assert.False(mixed[row.Id].IsSuccessful);
            Assert.Equal(expected, row.ErrorMessage);
            Assert.Equal(expected, mixed[row.Id].ErrorMessage);
        }
        if (asynchronous)
        {
            var proof = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(candles,candles,this,"fixture",TimeFrame.D1,null);
            var gated = rows.Where(r=>ScreenerHistoryRequirements.NeedsVerifiedHistory(r.TypeEnum)).ToArray();
            var admitted = await new AnalysisPipelineService().CalculateIndicatorsAsync(proof,gated,null,TimeFrame.D1,CancellationToken.None);
            Assert.NotEmpty(gated);
            foreach(var r in gated) Assert.Equal($"Indicator unavailable (unregistered): {r.TypeEnum}.",admitted[r.Id].ErrorMessage);
        }
        var filtered=await Run(factory,rows.Where(r=>r.IsEnabled).ToArray());
        Assert.All(rows.Where(r=>!r.IsEnabled),r=>Assert.False(filtered.ContainsKey(r.Id)));

        var alternate = new Mock<IIndicatorFactory>();
        var type = IndicatorType.EMA;
        var alternateRow = CreateSetting("alternate", type);
        alternate.Setup(f=>f.IsRegistered(type)).Returns(false);
        Assert.Equal("Indicator unavailable (unregistered): EMA.", (await Run(alternate.Object, alternateRow))[alternateRow.Id].ErrorMessage);
        alternate.Setup(f=>f.IsRegistered(type)).Returns(true);
        Assert.Empty(await Run(alternate.Object, CreateSetting("known-null", type)));
        alternate.Setup(f=>f.IsRegistered(type)).Throws(new InvalidOperationException("registry inaccessible"));
        Assert.Empty(await Run(alternate.Object, CreateSetting("unknown-status", type)));
        alternate.Setup(f=>f.IsRegistered(type)).Throws(new OperationCanceledException("no caller token is passed to IsRegistered"));
        Assert.Empty(await Run(alternate.Object,CreateSetting("unavailable-registry",type)));
        alternate.Setup(f=>f.Create(type, It.IsAny<CoreIndicatorParameterBase?>())).Throws(new InvalidOperationException("factory fault"));
        Assert.Equal("Init Error: factory fault", (await Run(alternate.Object, CreateSetting("fault", type)))["fault"].ErrorMessage);
        Assert.Empty(await Run(factory, new CoreIndicatorSettings { Id="null-type" }, CreateSetting("undefined", (IndicatorType)int.MaxValue)));
        // A previously rejected profile-bound parameter must still reach ConfigureUnchecked and actual calculation.
        var retry = new Mock<IIndicatorFactory>();
        var profile = new Mock<IPerformanceProfileService>();
        static ResourceValueWithSource<T> Res<T>(T value) => new(value,EffectiveResourceSource.PerformanceProfile);
        var resources = new ResolvedPerformanceResources("fixture","fixture",Res(1),Res(67108864L),Res(0L),Res(false),Res(100000),Res(64),
            Res(4096),Res(512),Res(100),Res(10000),Res(1024));
        profile.Setup(p=>p.ResolveEffectiveResources(null)).Returns(resources);
        var param=new CoreEntropyParameter();
        retry.Setup(f=>f.Create(IndicatorType.Entropy,param)).Throws(new ArgumentOutOfRangeException());
        retry.Setup(f=>f.Create(IndicatorType.Entropy,null)).Returns(()=>factory.Create(IndicatorType.Entropy));
        var retryService=new AnalysisPipelineService(indicatorFactory:retry.Object,performanceProfileService:profile.Object);
        var entropy = new CoreIndicatorSettings{Id="retry",TypeEnum=IndicatorType.Entropy,ParameterObject=param,IsEnabled=true};
        var retried=asynchronous?await retryService.CalculateIndicatorsAsync(candles,[entropy]):retryService.CalculateIndicators(candles,[entropy]);
        Assert.True(retried[entropy.Id].IsSuccessful,retried[entropy.Id].ErrorMessage);
        retry.Verify(f=>f.Create(IndicatorType.Entropy,null),Times.Once);
        retry.Verify(f=>f.IsRegistered(It.IsAny<IndicatorType>()),Times.Never);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        if (asynchronous)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new AnalysisPipelineService().CalculateIndicatorsAsync(candles,rows,null,canceled.Token));
    }

    private static List<CoreCandleData> CreateTestCandles(int count = 10)
    {
        var startDate = DateTime.Today;
        return Enumerable.Range(0, count).Select(i => new CoreCandleData(
            startDate.AddDays(i), 100 + i, 102 + i, 98 + i, 100 + i, 1000
        )).ToList();
    }

    private static CoreIndicatorSettings CreateSetting(
        string id, IndicatorType type, bool isEnabled = true)
    {
        return new CoreIndicatorSettings
        {
            Id = id,
            IsEnabled = isEnabled,
            TypeEnum = type,
            ParameterObject = new CoreSmaParameter { Period = 5 }
        };
    }

    // =====================================================================
    // 1. Valid indicator returns successful result
    // =====================================================================

    [Fact]
    public void CalculateIndicators_WithValidSmaIndicator_ReturnsSuccess()
    {
        var service = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default);

        var candles = CreateTestCandles(10);
        var settings = new List<CoreIndicatorSettings>
        {
            CreateSetting("TestSMA", IndicatorType.SMA)
        };

        var result = service.CalculateIndicators(candles, settings);

        Assert.NotNull(result);
        Assert.True(result.ContainsKey("TestSMA"));
        Assert.True(result["TestSMA"].IsSuccessful);
        Assert.NotEmpty(result["TestSMA"].MainValues);
    }

    // =====================================================================
    // 2. Null or empty candles returns empty dictionary
    // =====================================================================

    [Fact]
    public void CalculateIndicators_WithNullCandles_ReturnsEmptyDictionary()
    {
        var service = new AnalysisPipelineService();

        var result = service.CalculateIndicators(null!, new List<CoreIndicatorSettings>());

        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public void CalculateIndicators_WithEmptyCandles_ReturnsEmptyDictionary()
    {
        var service = new AnalysisPipelineService();

        var result = service.CalculateIndicators(
            new List<CoreCandleData>(),
            new List<CoreIndicatorSettings> { CreateSetting("SMA1", IndicatorType.SMA) });

        Assert.NotNull(result);
        Assert.Empty(result);
    }

    // =====================================================================
    // 3. Disabled indicator is still calculated (for sidebar value display)
    // =====================================================================

    [Fact]
    public void CalculateIndicators_DisabledIndicator_IsStillCalculated()
    {
        var service = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default);

        var candles = CreateTestCandles();
        var settings = new List<CoreIndicatorSettings>
        {
            CreateSetting("DisabledSMA", IndicatorType.SMA, isEnabled: false)
        };

        var result = service.CalculateIndicators(candles, settings);

        Assert.NotNull(result);
        Assert.Contains("DisabledSMA", result.Keys);
        Assert.True(result["DisabledSMA"].IsSuccessful);
    }

    // =====================================================================
    // 4. Async pipeline with mock Python service
    // =====================================================================

    [Fact]
    public async Task CalculateIndicatorsAsync_WithMockPythonService_ReturnsSuccess()
    {
        var mockPython = new Mock<IPythonService>();
        var service = new AnalysisPipelineService(
            pythonService: mockPython.Object,
            indicatorFactory: IndicatorFactory.Default);

        var candles = CreateTestCandles(20);
        var settings = new List<CoreIndicatorSettings>
        {
            CreateSetting("AsyncSMA", IndicatorType.SMA)
        };

        var result = await service.CalculateIndicatorsAsync(candles, settings);

        Assert.NotNull(result);
        Assert.True(result.ContainsKey("AsyncSMA"));
        Assert.True(result["AsyncSMA"].IsSuccessful);
    }

    // =====================================================================
    // 5. One indicator crash does not affect others (error isolation)
    // =====================================================================

    [Fact]
    public void CalculateIndicators_IndicatorCrash_ReturnsFailureResult_WithoutAffectingOthers()
    {
        // The faulty dependency returns an absent snapshot; creation succeeds, but the real
        // profile-aware calculation rejects the snapshot. Check its error independently of the pipeline.
        var profiles = new Mock<IPerformanceProfileService>(MockBehavior.Strict);
        profiles.Setup(p => p.ResolveEffectiveResources(null)).Returns((ResolvedPerformanceResources)null!);
        var factory = IndicatorFactory.Default;
        var candles = CreateTestCandles();
        var entropy = Assert.IsAssignableFrom<IProfileAwareIndicator>(factory.Create(IndicatorType.Entropy));
        var error = Assert.Throws<ArgumentNullException>(() => entropy.CalculateWithProfile(candles, null!));
        Assert.Equal("resources", error.ParamName);

        var service = new AnalysisPipelineService(indicatorFactory: factory, performanceProfileService: profiles.Object);
        var crash = new CoreIndicatorSettings { Id = "CrashEntropy", TypeEnum = IndicatorType.Entropy, IsEnabled = true };
        var result = service.CalculateIndicators(candles, new[] { crash, CreateSetting("GoodSMA", IndicatorType.SMA) });

        profiles.Verify(p => p.ResolveEffectiveResources(null), Times.Once);
        Assert.False(result["CrashEntropy"].IsSuccessful);
        Assert.Equal($"Crash: {error.Message}", result["CrashEntropy"].ErrorMessage);
        Assert.True(result["GoodSMA"].IsSuccessful);
        Assert.Equal(new decimal?[] { null, null, null, null, 102m, 103m, 104m, 105m, 106m, 107m }, result["GoodSMA"].MainValues);
    }

    // =====================================================================
    // 6. DAG Topological Sorting & Dependency Chaining
    // =====================================================================

    [Fact]
    public void SortSettingsByDependency_OrdersDependenciesCorrectly()
    {
        var settingA = CreateSetting("IndA", IndicatorType.SMA);
        var settingB = CreateSetting("IndB", IndicatorType.RSI);
        settingB.SourceIndicatorId = "IndA";

        var settingC = CreateSetting("IndC", IndicatorType.EMA);
        settingC.DynamicPeriodIndicatorId = "IndB";

        // Pass in reverse order [C, B, A]
        var input = new List<CoreIndicatorSettings> { settingC, settingB, settingA };
        var sorted = AnalysisPipelineService.SortSettingsByDependency(input);

        Assert.Equal(3, sorted.Count);
        Assert.Equal("IndA", sorted[0].Id);
        Assert.Equal("IndB", sorted[1].Id);
        Assert.Equal("IndC", sorted[2].Id);
    }

    [Fact]
    public void SortSettingsByDependency_WithCircularDependency_RecoversGracefully()
    {
        var settingA = CreateSetting("IndA", IndicatorType.SMA);
        var settingB = CreateSetting("IndB", IndicatorType.EMA);
        settingA.SourceIndicatorId = "IndB";
        settingB.SourceIndicatorId = "IndA";

        var input = new List<CoreIndicatorSettings> { settingA, settingB };
        var sorted = AnalysisPipelineService.SortSettingsByDependency(input);

        // All items should be returned without throwing
        Assert.Equal(2, sorted.Count);
        Assert.Contains(sorted, s => s.Id == "IndA");
        Assert.Contains(sorted, s => s.Id == "IndB");
    }

    [Fact]
    public void CalculateIndicators_IndicatorChaining_FeedsUpstreamOutputIntoDownstream()
    {
        var service = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default);

        var candles = CreateTestCandles(30);

        var settingSma = CreateSetting("Sma1", IndicatorType.SMA);
        settingSma.ParameterObject = new CoreSmaParameter { Period = 3 };

        var settingRsi = CreateSetting("RsiOnSma", IndicatorType.RSI);
        settingRsi.ParameterObject = new CoreSmaParameter { Period = 3 };
        settingRsi.SourceIndicatorId = "Sma1"; // RSI of SMA

        var settings = new List<CoreIndicatorSettings> { settingRsi, settingSma }; // Input in arbitrary order

        var result = service.CalculateIndicators(candles, settings);

        Assert.True(result.ContainsKey("Sma1"));
        Assert.True(result["Sma1"].IsSuccessful);

        Assert.True(result.ContainsKey("RsiOnSma"));
        Assert.True(result["RsiOnSma"].IsSuccessful);

        // Verify that RsiOnSma calculated from SMA series (which has null warmup at indices 0, 1)
        Assert.Equal(30, result["RsiOnSma"].MainValues.Count);
    }

    [Fact]
    public void CalculateIndicators_DynamicPeriodDriver_DrivesAdaptiveIndicator()
    {
        var service = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default);

        var candles = CreateTestCandles(40);

        var htSetting = new CoreIndicatorSettings
        {
            Id = "HT1",
            IsEnabled = true,
            TypeEnum = IndicatorType.HilbertTransform,
            ParameterObject = new CoreHilbertTransformParameter { MinPeriod = 2, MaxPeriod = 50 }
        };

        var emaSetting = new CoreIndicatorSettings
        {
            Id = "AdaptiveEMA",
            IsEnabled = true,
            TypeEnum = IndicatorType.EMA,
            ParameterObject = new CoreSmaParameter { Period = 10 },
            DynamicPeriodIndicatorId = "HT1"
        };

        var settings = new List<CoreIndicatorSettings> { emaSetting, htSetting };

        var result = service.CalculateIndicators(candles, settings);

        Assert.True(result.ContainsKey("HT1"));
        Assert.True(result["HT1"].IsSuccessful);
        Assert.True(result.ContainsKey("AdaptiveEMA"));
        Assert.True(result["AdaptiveEMA"].IsSuccessful);
        Assert.Equal(40, result["AdaptiveEMA"].MainValues.Count);
    }

    [Fact]
    public void CalculateIndicators_PriceScaleDynamicPeriodDriver_RespondsToDriverPeriodChange()
    {
        // Regression test: a non-period-native driver (e.g. a plain SMA of price) must be normalized into a
        // usable period range. Before the fix, its raw price-scale output (always > the hardcoded 200-bar clamp
        // for this candle set) saturated to the same fixed period regardless of the driver's own settings, so
        // changing the driver's period had zero effect on the driven indicator.
        var service = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default);

        var candles = CreateTestCandles(300); // close prices rise from 100 to ~399, comfortably above the old 200-bar clamp

        var driverShort = new CoreIndicatorSettings
        {
            Id = "DriverShort",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 25 }
        };

        var driverLong = new CoreIndicatorSettings
        {
            Id = "DriverLong",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 250 }
        };

        var drivenViaShort = new CoreIndicatorSettings
        {
            Id = "DrivenViaShort",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 5 },
            DynamicPeriodIndicatorId = "DriverShort"
        };

        var drivenViaLong = new CoreIndicatorSettings
        {
            Id = "DrivenViaLong",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 5 },
            DynamicPeriodIndicatorId = "DriverLong"
        };

        var settings = new List<CoreIndicatorSettings> { driverShort, driverLong, drivenViaShort, drivenViaLong };
        var result = service.CalculateIndicators(candles, settings);

        Assert.True(result["DrivenViaShort"].IsSuccessful);
        Assert.True(result["DrivenViaLong"].IsSuccessful);

        bool anyDifference = false;
        for (int i = 0; i < candles.Count; i++)
        {
            var a = result["DrivenViaShort"].MainValues[i];
            var b = result["DrivenViaLong"].MainValues[i];
            if (a.HasValue && b.HasValue && a.Value != b.Value)
            {
                anyDifference = true;
                break;
            }
        }

        Assert.True(anyDifference, "Changing the dynamic period driver's own period must change the driven indicator's output.");
    }

    [Fact]
    public void CalculateIndicators_DynamicPeriodDriver_PeriodNativeHilbertUsedDirectly()
    {
        // Regression guard: period-native drivers (Hilbert Transform / FFT Cycle) already output bar counts and
        // must keep receiving their raw values unmodified (Direct mapping), not the min-max normalization applied
        // to non-period-native driver types.
        var service = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default);

        var candles = CreateTestCandles(60);

        var htSetting = new CoreIndicatorSettings
        {
            Id = "HT1",
            IsEnabled = true,
            TypeEnum = IndicatorType.HilbertTransform,
            ParameterObject = new CoreHilbertTransformParameter { MinPeriod = 2, MaxPeriod = 50 }
        };

        var smaSetting = new CoreIndicatorSettings
        {
            Id = "AdaptiveSMA",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 5 },
            DynamicPeriodIndicatorId = "HT1"
        };

        var settings = new List<CoreIndicatorSettings> { smaSetting, htSetting };
        var result = service.CalculateIndicators(candles, settings);

        Assert.True(result["AdaptiveSMA"].IsSuccessful);
        Assert.Equal(60, result["AdaptiveSMA"].MainValues.Count);
    }

    [Fact]
    public void CalculateIndicators_DynamicPeriodDriver_SharedByMultipleConsumers_BothSucceed()
    {
        // Regression test: a single dynamic-period-driver result (read via result[DynamicPeriodIndicatorId])
        // must be usable by more than one downstream indicator at once without interference, since the
        // AnalysisPipelineService result dictionary is a shared, read-only lookup for all consumers.
        var service = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default);

        var candles = CreateTestCandles(60);

        var htSetting = new CoreIndicatorSettings
        {
            Id = "HT1",
            IsEnabled = true,
            TypeEnum = IndicatorType.HilbertTransform,
            ParameterObject = new CoreHilbertTransformParameter { MinPeriod = 2, MaxPeriod = 50 }
        };

        var consumerA = new CoreIndicatorSettings
        {
            Id = "ConsumerA",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 5 },
            DynamicPeriodIndicatorId = "HT1"
        };

        var consumerB = new CoreIndicatorSettings
        {
            Id = "ConsumerB",
            IsEnabled = true,
            TypeEnum = IndicatorType.EMA,
            ParameterObject = new CoreSmaParameter { Period = 10 },
            DynamicPeriodIndicatorId = "HT1"
        };

        var settings = new List<CoreIndicatorSettings> { consumerA, consumerB, htSetting };

        var result = service.CalculateIndicators(candles, settings);

        Assert.True(result["HT1"].IsSuccessful);
        Assert.True(result["ConsumerA"].IsSuccessful);
        Assert.True(result["ConsumerB"].IsSuccessful);
        Assert.Equal(60, result["ConsumerA"].MainValues.Count);
        Assert.Equal(60, result["ConsumerB"].MainValues.Count);
    }

    [Fact]
    public void CalculateIndicators_DuplicateSettingsId_DoesNotThrow()
    {
        // Regression test: the dynamic-period-driver lookup dictionary built inside CalculateIndicators
        // must tolerate duplicate CoreIndicatorSettings.Id values the same way SortSettingsByDependency's
        // own id-keyed map does (last one wins), instead of throwing ArgumentException like a raw
        // Enumerable.ToDictionary() call would.
        var service = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default);

        var candles = CreateTestCandles(40);

        var duplicateA = CreateSetting("DUPLICATE_ID", IndicatorType.SMA);
        var duplicateB = CreateSetting("DUPLICATE_ID", IndicatorType.SMA);

        var driven = new CoreIndicatorSettings
        {
            Id = "Driven",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 5 },
            DynamicPeriodIndicatorId = "DUPLICATE_ID"
        };

        var settings = new List<CoreIndicatorSettings> { duplicateA, duplicateB, driven };

        var exception = Record.Exception(() => service.CalculateIndicators(candles, settings));

        Assert.Null(exception);
    }

    [Fact]
    public void CalculateIndicators_WithAutocorrelationDynamicPeriodDriver_AutomaticallyResolvesPeriodSeries()
    {
        var service = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default);

        int count = 100;
        var candles = new List<CoreCandleData>();
        var startDate = DateTime.Today;
        for (int i = 0; i < count; i++)
        {
            decimal p = 100m + 10m * (decimal)Math.Sin(2.0 * Math.PI * i / 16.0);
            candles.Add(new CoreCandleData(startDate.AddDays(i), p, p + 1m, p - 1m, p, 1000L));
        }

        var autocorrSetting = new CoreIndicatorSettings
        {
            Id = "AutoCorr1",
            IsEnabled = true,
            TypeEnum = IndicatorType.Autocorrelation,
            ParameterObject = new CoreAutocorrelationParameter
            {
                Period = 25,
                MinLag = 5,
                MaxLag = 30
            }
        };

        var drivenSma = new CoreIndicatorSettings
        {
            Id = "DrivenSMA",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 10 },
            DynamicPeriodIndicatorId = "AutoCorr1"
            // OutputSeriesName is null/empty, should automatically resolve to "Period"
        };

        var settings = new List<CoreIndicatorSettings> { autocorrSetting, drivenSma };

        var result = service.CalculateIndicators(candles, settings);

        Assert.True(result.ContainsKey("AutoCorr1"));
        Assert.True(result["AutoCorr1"].IsSuccessful);
        Assert.True(result.ContainsKey("DrivenSMA"));
        Assert.True(result["DrivenSMA"].IsSuccessful);
        Assert.Equal(count, result["DrivenSMA"].MainValues.Count);
    }

    [Fact]
    public void CalculateIndicators_WithParameterPriceSource_SynchronizesSettingAndCalculatesCorrectly()
    {
        var service = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default);

        int count = 70;
        var candles = new List<CoreCandleData>();
        var startDate = DateTime.Today;
        for (int i = 0; i < count; i++)
        {
            decimal close = 100m + (decimal)Math.Sin(i * 0.5) * 5m;
            decimal high = close + 10m + (decimal)Math.Cos(i * 1.2) * 4m;
            candles.Add(new CoreCandleData(startDate.AddDays(i), close, high, close - 2m, close, 1000L));
        }

        var setting = new CoreIndicatorSettings
        {
            Id = "AutoCorrHigh",
            IsEnabled = true,
            TypeEnum = IndicatorType.Autocorrelation,
            PriceSource = PriceType.Close, // initially Close
            ParameterObject = new CoreAutocorrelationParameter
            {
                Period = 20,
                MinLag = 5,
                MaxLag = 25,
                PriceSource = PriceType.High // Parameter set to High
            }
        };

        var result = service.CalculateIndicators(candles, new[] { setting });

        Assert.True(result["AutoCorrHigh"].IsSuccessful);
        Assert.Equal(PriceType.High, setting.PriceSource); // Setting should be synchronized to High
    }

    [Fact]
    public void CalculateIndicators_IchimokuChikouSpanAsDynamicPeriodDriver_FallsBackToClose_NoLookAhead()
    {
        // Ichimoku's ChikouSpan carries the FUTURE close (Close[t + Displacement]) at bar t. Used as an adaptive-period driver it would leak future data,
        // so the pipeline must substitute the current Close - the result must equal the one driven by a plain Close series.
        var service = new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default);

        int count = 120;
        var candles = new List<CoreCandleData>();
        var startDate = DateTime.Today;
        for (int i = 0; i < count; i++)
        {
            decimal close = 100m + (decimal)Math.Sin(i * 0.3) * 8m + i * 0.1m;
            candles.Add(new CoreCandleData(startDate.AddDays(i), close, close + 1m, close - 1m, close, 1000L));
        }

        CoreIndicatorSettings Driven(string id, string driverId) => new()
        {
            Id = id,
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 10 },
            DynamicPeriodIndicatorId = driverId,
        };

        var chikouDriver = new CoreIndicatorSettings
        {
            Id = "Ichi",
            IsEnabled = true,
            TypeEnum = IndicatorType.Ichimoku,
            ParameterObject = new CoreIchimokuParameter(),
            OutputSeriesName = StockAnalyzer.Core.Models.Indicators.Trend.CoreIchimokuIndicator.ChikouSpanSeriesName,
        };
        var closeDriver = new CoreIndicatorSettings { Id = "CloseDriver", IsEnabled = true, TypeEnum = IndicatorType.Price, PriceSource = PriceType.Close };

        var viaChikou = service.CalculateIndicators(candles, new[] { chikouDriver, Driven("A", "Ichi") });
        var viaClose = service.CalculateIndicators(candles, new[] { closeDriver, Driven("B", "CloseDriver") });

        Assert.True(viaChikou["A"].IsSuccessful);
        Assert.True(viaClose["B"].IsSuccessful);
        Assert.Equal(viaClose["B"].MainValues, viaChikou["A"].MainValues);
    }

    [Fact]
    public void CalculateIndicators_PerEdgeOutputSeriesNames_AllowSingleUpstreamToFeedDistinctSeries()
    {
        var service = new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default);

        var candles = new List<CoreCandleData>();
        var startDate = DateTime.Today.AddDays(-120);
        for (int i = 0; i < 120; i++)
        {
            decimal close = 100m + (decimal)Math.Sin(i * 0.25) * 10m + i * 0.2m;
            candles.Add(new CoreCandleData(startDate.AddDays(i), close, close + 1m, close - 1m, close, 1000L));
        }

        var macd = new CoreIndicatorSettings
        {
            Id = "Macd1",
            IsEnabled = true,
            TypeEnum = IndicatorType.MACD,
            ParameterObject = new CoreMacdParameter(),
            OutputSeriesName = IndicatorResult.MainSeriesName,
        };
        var smaSignal = new CoreIndicatorSettings
        {
            Id = "SmaSignal",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 5 },
            SourceIndicatorId = "Macd1",
            SourceOutputSeriesName = "Signal",
        };
        var smaHist = new CoreIndicatorSettings
        {
            Id = "SmaHist",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 5 },
            SourceIndicatorId = "Macd1",
            SourceOutputSeriesName = "Histogram",
        };
        var smaDyn = new CoreIndicatorSettings
        {
            Id = "SmaDyn",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 5 },
            SourceIndicatorId = "Macd1",
            SourceOutputSeriesName = "Signal",
            DynamicPeriodIndicatorId = "Macd1",
            DynamicPeriodOutputSeriesName = "Histogram",
        };

        var results = service.CalculateIndicators(candles, new[] { macd, smaSignal, smaHist, smaDyn });

        Assert.Equal(IndicatorResult.MainSeriesName, macd.OutputSeriesName);
        Assert.True(results["SmaSignal"].IsSuccessful);
        Assert.True(results["SmaHist"].IsSuccessful);
        Assert.True(results["SmaDyn"].IsSuccessful);
        Assert.NotEqual(results["SmaSignal"].MainValues, results["SmaHist"].MainValues);

        // Compare against explicit separate upstream OutputSeriesName settings to verify numerical equivalence.
        var macdSigRef = new CoreIndicatorSettings
        {
            Id = "MacdSigRef",
            IsEnabled = true,
            TypeEnum = IndicatorType.MACD,
            ParameterObject = new CoreMacdParameter(),
            OutputSeriesName = "Signal",
        };
        var smaSigFallback = new CoreIndicatorSettings
        {
            Id = "SmaSigFallback",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 5 },
            SourceIndicatorId = "MacdSigRef",
        };
        var fallbackResults = service.CalculateIndicators(candles, new[] { macdSigRef, smaSigFallback });
        Assert.Equal(fallbackResults["SmaSigFallback"].MainValues, results["SmaSignal"].MainValues);
    }

    [Fact]
    public void DynamicPeriodChikouViaPerEdgeOutputSeriesName_IsStillBlockedByCausalityGuard()
    {
        var service = new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default);

        int count = 120;
        var candles = new List<CoreCandleData>();
        var startDate = DateTime.Today;
        for (int i = 0; i < count; i++)
        {
            decimal close = 100m + (decimal)Math.Sin(i * 0.3) * 8m + i * 0.1m;
            candles.Add(new CoreCandleData(startDate.AddDays(i), close, close + 1m, close - 1m, close, 1000L));
        }

        // Upstream stays on default Main/TenkanSen while edge explicitly requests ChikouSpan.
        var ichimoku = new CoreIndicatorSettings
        {
            Id = "Ichi",
            IsEnabled = true,
            TypeEnum = IndicatorType.Ichimoku,
            ParameterObject = new CoreIchimokuParameter(),
        };
        var consumer = new CoreIndicatorSettings
        {
            Id = "A",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 10 },
            DynamicPeriodIndicatorId = "Ichi",
            DynamicPeriodOutputSeriesName = StockAnalyzer.Core.Models.Indicators.Trend.CoreIchimokuIndicator.ChikouSpanSeriesName,
        };
        var closeDriver = new CoreIndicatorSettings { Id = "CloseDriver", IsEnabled = true, TypeEnum = IndicatorType.Price, PriceSource = PriceType.Close };
        var closeConsumer = new CoreIndicatorSettings
        {
            Id = "B",
            IsEnabled = true,
            TypeEnum = IndicatorType.SMA,
            ParameterObject = new CoreSmaParameter { Period = 10 },
            DynamicPeriodIndicatorId = "CloseDriver",
        };

        var viaChikou = service.CalculateIndicators(candles, new[] { ichimoku, consumer });
        var viaClose = service.CalculateIndicators(candles, new[] { closeDriver, closeConsumer });

        Assert.True(viaChikou["A"].IsSuccessful);
        Assert.True(viaClose["B"].IsSuccessful);
        Assert.Equal(viaClose["B"].MainValues, viaChikou["A"].MainValues);
    }
}
