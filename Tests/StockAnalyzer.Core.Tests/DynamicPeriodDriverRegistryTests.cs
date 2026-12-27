using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Advanced;
using StockAnalyzer.Core.Models.Indicators.MovingAverages;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Models.Indicators.Statistics;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests;

public class DynamicPeriodDriverRegistryTests
{
    private readonly ITestOutputHelper _output;
    public DynamicPeriodDriverRegistryTests(ITestOutputHelper output) => _output = output;

    internal static CoreCandleData[] Candles(int count) => Enumerable.Range(0, count)
        .Select(i =>
        {
            decimal p = 100m + (decimal)Math.Sin(i * 0.29) * 10m + i / 10m;
            return new CoreCandleData(new DateTime(2020,1,1).AddDays(i), p, p + 1, p - 1, p, 1000L);
        }).ToArray();

    [Theory]
    [InlineData(IndicatorType.HilbertTransform, "Main")]
    [InlineData(IndicatorType.FFTCycle, "Main")]
    [InlineData(IndicatorType.SSACycle, "DominantPeriod")]
    [InlineData(IndicatorType.Autocorrelation, "DominantPeriod")]
    [InlineData(IndicatorType.IFFTInstantaneousPhase, "LocalPeriod")]
    public void FactorySeriesIsPrefixInvariant(IndicatorType type, string name)
    {
        var candles = Candles(320);
        var changed = candles.Take(280).Concat(candles.Skip(280).Select(c =>
            new CoreCandleData(c.Timestamp, c.Open + 123m,c.High + 123m,c.Low + 123m,c.Close + 123m,c.Volume))).ToArray();
        var typeFactory = IndicatorFactory.Default;
        var one = typeFactory.Create(type)!.Calculate(candles);
        var two = typeFactory.Create(type)!.Calculate(changed);
        var prefix = typeFactory.Create(type)!.Calculate(candles.Take(280).ToArray());
        Assert.True(one.IsSuccessful);
        Assert.Contains(name, one.SeriesNames);
        Assert.Contains(one.GetSeries(name), x => x.HasValue);
        Assert.Equal(prefix.GetSeries(name).ToArray(), one.GetSeries(name).Take(280).ToArray());
        Assert.Equal(prefix.GetSeries(name).ToArray(), two.GetSeries(name).Take(280).ToArray());
        _output.WriteLine($"{type}/{name} cells=280*2 last={prefix.GetSeries(name).Last()}");
    }

    [Theory]
    [InlineData(IndicatorType.FFTCycle, "Oscillator")]
    [InlineData(IndicatorType.Autocorrelation, "RawPeriod")]
    [InlineData(IndicatorType.Autocorrelation, "Main")]
    [InlineData(IndicatorType.SSACycle, "DominantPeriod")]
    [InlineData(IndicatorType.Ichimoku, "ChikouSpan")]
    public void LegacySavedSeriesMatchesOldBranch(IndicatorType type, string selected)
    {
        var candles = Candles(320);
        var driver = new CoreIndicatorSettings { Id = "driver", TypeEnum = type, OutputSeriesName = selected,
            IsEnabled = true, PriceSource = PriceType.Close };
        var consumer = new CoreIndicatorSettings { Id = "consumer", TypeEnum = IndicatorType.EMA, IsEnabled = true,
            ParameterObject = new CoreEmaParameter { Period = 10 }, PriceSource = PriceType.Close,
            DynamicPeriodIndicatorId = driver.Id, DynamicPeriodOutputSeriesName = selected };
        var results = new AnalysisPipelineService().CalculateIndicators(candles, new[] { consumer, driver });
        Assert.True(results[driver.Id].IsSuccessful);
        var values = results[driver.Id].GetSeries(selected);
        if (selected == "Main" && type == IndicatorType.Autocorrelation)
            values = results[driver.Id].GetSeries("Period");
        if (type == IndicatorType.Ichimoku)
            values = candles.Select(c => (decimal?)c.Close).ToArray();
        var smoothed = AdaptiveSmoothingHelper.SmoothDriverSeries(values);
        var expected = AdaptiveSmoothingHelper.IsPeriodNativeDriverType(type) ? smoothed
            : AdaptiveSmoothingHelper.NormalizeDriverSeriesCausal(smoothed);
        var actual = Assert.IsType<IndicatorResult>(results[consumer.Id]);
        Assert.True(actual.IsSuccessful);
        Assert.Equal(expected.ToArray(), actual.EffectiveDynamicPeriods!.ToArray());
        _output.WriteLine($"{type}/{selected} effective count={expected.Count} first={expected.FirstOrDefault(v => v.HasValue)} last={expected.Last()} emaLast={actual.MainValues.Last()}");
    }

    [Fact]
    public void RegistryIsExactAndContainsOnlyTheFivePairs()
    {
        var expected = new (IndicatorType, string)[]
        {
            (IndicatorType.HilbertTransform, "Main"), (IndicatorType.FFTCycle, "Main"),
            (IndicatorType.SSACycle, "DominantPeriod"), (IndicatorType.Autocorrelation, "DominantPeriod"),
            (IndicatorType.IFFTInstantaneousPhase, "LocalPeriod")
        };
        Assert.Equal(5, DynamicPeriodDriverRegistry.EligibleSeries.Count);
        foreach (var (type, series) in expected)
        {
            Assert.True(DynamicPeriodDriverRegistry.IsEligible(type, series));
            Assert.True(DynamicPeriodDriverRegistry.HasAnyEligibleSeries(type));
            Assert.False(DynamicPeriodDriverRegistry.IsEligible(type, series.ToLowerInvariant()));
            Assert.False(DynamicPeriodDriverRegistry.IsEligible(type, null));
            Assert.False(DynamicPeriodDriverRegistry.IsEligible(type, " "));
        }
        foreach (var (type, series) in new[]
        {
            (IndicatorType.ClothoidMovingAverage, nameof(CoreClothoidMovingAverageIndicator.EffectiveLag)), (IndicatorType.ClothoidMovingAverage, nameof(CoreClothoidMovingAverageIndicator.EffectiveSampleSize)),
            (IndicatorType.ADFStationarity, CoreAdfStationarityIndicator.HalfLifeSeriesName), (IndicatorType.Bocpd, CoreBocpdIndicator.ExpectedRunLengthSeriesName),
            (IndicatorType.Bocpd, CoreBocpdIndicator.MapRunLengthSeriesName), (IndicatorType.CointegrationSpread, CoreCointegrationSpreadIndicator.HalfLifeSeriesName),
            (IndicatorType.CrossCorrelation, CoreCrossCorrelationIndicator.OptimalLagSeriesName), (IndicatorType.AdaptiveRSI, nameof(CoreAdaptiveRsiIndicator.DominantPeriod)),
            (IndicatorType.Autocorrelation, CoreAutocorrelationIndicator.RawPeriodSeriesName),
            (IndicatorType.FFTCycle, "Unknown"), ((IndicatorType)int.MaxValue, "Main")
        })
            Assert.False(DynamicPeriodDriverRegistry.IsEligible(type, series));
        Assert.False(DynamicPeriodDriverRegistry.HasAnyEligibleSeries(IndicatorType.AdaptiveRSI));
    }

    [Theory]
    [InlineData(IndicatorType.FFTCycle, "Main", true)]
    [InlineData(IndicatorType.FFTCycle, "Oscillator", false)]
    [InlineData(IndicatorType.FFTCycle, "NotARealSeries", false)]
    [InlineData(IndicatorType.Autocorrelation, "Main", true)]
    [InlineData(IndicatorType.Autocorrelation, "Period", true)]
    [InlineData(IndicatorType.Autocorrelation, "RawPeriod", false)]
    [InlineData(IndicatorType.SSACycle, "DominantPeriod", true)]
    [InlineData(IndicatorType.IFFTInstantaneousPhase, "LocalPeriod", true)]
    [InlineData(IndicatorType.HilbertTransform, "Main", true)]
    [InlineData(IndicatorType.Ichimoku, "ChikouSpan", false)]
    public async System.Threading.Tasks.Task OptInUsesExactlyResolvedSeries(IndicatorType type, string series, bool native)
    {
        var candles = Candles(320);
        var driver = new CoreIndicatorSettings { Id = "driver", TypeEnum = type, IsEnabled = true,
            PriceSource = PriceType.Close, OutputSeriesName = series };
        var consumer = new CoreIndicatorSettings { Id = "consumer", TypeEnum = IndicatorType.EMA, IsEnabled = true,
            ParameterObject = new CoreEmaParameter { Period = 10 }, PriceSource = PriceType.Close,
            DynamicPeriodIndicatorId = driver.Id };
        var membership = System.Collections.Immutable.ImmutableDictionary<string, DynamicPeriodBinding>.Empty.Add(
            consumer.Id, new(driver.Id, DynamicPeriodSeriesResolver.CanonicalRequest(consumer, driver)));
        var input = new DynamicPeriodCalculationSettings(new[] { consumer, driver }, membership);
        var pipeline = new AnalysisPipelineService();
        var sync = pipeline.CalculateIndicators(candles, input);
        var async = await pipeline.CalculateIndicatorsAsync(candles, input);
        var result = sync[driver.Id];
        IReadOnlyList<decimal?> source = series == "NotARealSeries" ? result.MainValues :
            type == IndicatorType.Autocorrelation && (series == "Main" || series == "Period") ? result.GetSeries("DominantPeriod") :
            type == IndicatorType.Ichimoku ? candles.Select(c => (decimal?)c.Close).ToArray() : result.GetSeries(series);
        var smooth = AdaptiveSmoothingHelper.SmoothDriverSeries(source);
        IReadOnlyList<decimal?> expected = native ? smooth : AdaptiveSmoothingHelper.NormalizeDriverSeriesCausal(smooth);
        Assert.Equal(native, DynamicPeriodSeriesResolver.Resolve(consumer, driver, result, membership[consumer.Id],
            () => candles.Select(c => (decimal?)c.Close).ToArray()).Native);
        foreach (var results in new[] { sync, async })
        {
            var r = Assert.IsType<IndicatorResult>(results[consumer.Id]);
            Assert.True(r.IsSuccessful);
            Assert.Equal(expected.ToArray(), r.EffectiveDynamicPeriods!.ToArray());
        }
        _output.WriteLine($"{type}/{series}, Native={native}, effective last={expected.Last()}, EMA last={sync[consumer.Id].MainValues.Last()}");
    }


    [Fact]
    public void AutocorrelationAliasRequiresTheActualSharedSource()
    {
        var driver = new CoreIndicatorSettings { Id = "d", TypeEnum = IndicatorType.Autocorrelation, IsEnabled = true };
        var consumer = new CoreIndicatorSettings { Id = "c", TypeEnum = IndicatorType.EMA, IsEnabled = true, DynamicPeriodIndicatorId = driver.Id };
        var edge = new DynamicPeriodBinding(driver.Id, CoreAutocorrelationIndicator.DominantPeriodSeriesName);
        IReadOnlyList<decimal?> main = new decimal?[] { 1m, 2m, 3m };
        IReadOnlyList<decimal?> dom = new decimal?[] { 7m, 8m, 9m };
        var result = IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = main,
            [CoreAutocorrelationIndicator.DominantPeriodSeriesName] = dom
        });
        var fallback = DynamicPeriodSeriesResolver.Resolve(consumer, driver, result, edge, static () => Array.Empty<decimal?>());
        Assert.True(fallback.Native);
        Assert.Same(dom, fallback.Values);
        consumer.DynamicPeriodOutputSeriesName = CoreAutocorrelationIndicator.PeriodSeriesName;
        var missing = DynamicPeriodSeriesResolver.Resolve(consumer, driver, result, edge, static () => Array.Empty<decimal?>());
        Assert.False(missing.Native);
        Assert.Same(main, missing.Values);

        IReadOnlyList<decimal?> period = new decimal?[] { 7m, 8m, 9m }; // Equal values do not prove an alias.
        result = IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = main,
            [CoreAutocorrelationIndicator.DominantPeriodSeriesName] = dom,
            [CoreAutocorrelationIndicator.PeriodSeriesName] = period
        });
        var distinct = DynamicPeriodSeriesResolver.Resolve(consumer, driver, result, edge, static () => Array.Empty<decimal?>());
        Assert.False(distinct.Native);
        Assert.Same(period, distinct.Values);
    }

    [Fact]
    public void NoNativeOnMissingDisabledSelfOrSubstitutedClose()
    {
        var driver = new CoreIndicatorSettings { Id = "d", TypeEnum = IndicatorType.FFTCycle, IsEnabled = true };
        var consumer = new CoreIndicatorSettings { Id = "c", TypeEnum = IndicatorType.EMA, IsEnabled = true, DynamicPeriodIndicatorId = driver.Id };
        var edge = new DynamicPeriodBinding(driver.Id, IndicatorResult.MainSeriesName);
        var close = Candles(280).Select(c => (decimal?)c.Close).ToArray();
        var real = IndicatorFactory.Default.Create(IndicatorType.FFTCycle)!.Calculate(Candles(280));
        Assert.True(DynamicPeriodSeriesResolver.Resolve(consumer, driver, real, edge, () => close).Native);
        Assert.False(DynamicPeriodSeriesResolver.Resolve(consumer, driver, null, edge, () => close).Native);
        driver.IsEnabled = false;
        Assert.False(DynamicPeriodSeriesResolver.Resolve(consumer, driver, real, edge, () => close).Native);
        driver.IsEnabled = true;
        consumer.Id = driver.Id;
        Assert.False(DynamicPeriodSeriesResolver.Resolve(consumer, driver, real, edge, () => close).Native);
        var substitute = DynamicPeriodResolution.FromClose(close);
        Assert.False(substitute.Native);
        Assert.Equal(AdaptiveSmoothingHelper.NormalizeDriverSeriesCausal(AdaptiveSmoothingHelper.SmoothDriverSeries(close)),
            substitute.CalculatePeriods());
    }
}
