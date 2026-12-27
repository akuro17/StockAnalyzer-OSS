using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using Xunit;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class MarketPhaseTransitionsTests
{
    private const IndicatorType Type = IndicatorType.MarketPhaseTransitions;
    private static CoreMarketPhaseTransitionsIndicator Subject() =>
        Assert.IsType<CoreMarketPhaseTransitionsIndicator>(IndicatorFactory.CreateStatic(Type));

    private static CoreCandleData Bar(int t, decimal close, decimal high = 105, decimal low = 100) =>
        new(new DateTime(2020, 1, 1).AddDays(t), close, high, low, close, 0);

    private static CoreCandleData[] History()
    {
        var bars = Enumerable.Range(0, 68).Select(t => Bar(t, 102)).ToArray();
        bars[20] = Bar(20, 105);
        bars[21] = Bar(21, 100);
        bars[22] = Bar(22, 106, 106, 106);
        bars[44] = Bar(44, 99, 99, 99);
        for (int t = 45; t < bars.Length; t++) bars[t] = Bar(t, 100, 101, 99);
        return bars;
    }

    [Fact]
    public void AdjacentRowsOnlyAndNoAllocations()
    {
        decimal?[] phases = [null, 0, 0, 2, 2, 3, null, 4, 2, 4];
        decimal?[] durations = [null, 1, 2, 1, 2, 1, null, 1, 1, 1];
        var changed = new decimal?[phases.Length];
        var from = new decimal?[phases.Length];
        var to = new decimal?[phases.Length];
        var prior = new decimal?[phases.Length];
        void Run()
        {
            phases.CopyTo(to, 0);
            durations.CopyTo(prior, 0);
            MarketPhaseTransitionsMath.Project(changed, from, to, prior, default);
        }
        Run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);
        Assert.Equal(new decimal?[] { null, null, 0, 1, 0, 1, null, null, 1, 1 }, changed);
        Assert.Equal(new decimal?[] { null, null, null, 0, null, 2, null, null, 4, 2 }, from);
        Assert.Equal(new decimal?[] { null, null, null, 2, null, 3, null, null, 2, 4 }, to);
        Assert.Equal(new decimal?[] { null, null, null, 2, null, 2, null, null, 1, 1 }, prior);
    }

    [Fact]
    public async Task FrozenTransitionsIncludeUnknownAndCompletedDurationWithPrefixParity()
    {
        var bars = History();
        var ci = Subject();
        var result = ci.Calculate(bars);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Same(result.MainValues, result.GetSeries("Changed"));
        Assert.Equal(new[] { "Main", "Changed", "FromPhase", "ToPhase", "PriorBars" }, result.SeriesNamesList);
        var expected = new (int t, int from, int to, int prior)[] { (22, 0, 2, 2), (43, 2, 3, 21), (44, 3, 4, 1), (64, 4, 1, 20) };
        Assert.Equal(expected.Select(e => e.t), Enumerable.Range(0, bars.Length).Where(i => ci.Changed[i] == 1));
        for (int t = 0; t < bars.Length; t++)
        {
            var hit = expected.SingleOrDefault(e => e.t == t);
            bool transition = hit.prior != 0;
            Assert.Equal(t < 21 ? (decimal?)null : transition ? 1 : 0, ci.Changed[t]);
            Assert.Equal(transition ? (decimal?)hit.from : null, ci.FromPhase[t]);
            Assert.Equal(transition ? (decimal?)hit.to : null, ci.ToPhase[t]);
            Assert.Equal(transition ? (decimal?)hit.prior : null, ci.PriorBars[t]);
        }
        for (int n = 1; n <= bars.Length; n++)
        {
            var prefix = await ci.CalculateAsync(bars[..n], new CoreExecutionContext(null, default));
            foreach (var name in result.SeriesNamesList)
                Assert.Equal(result.GetSeries(name)!.Take(n), prefix.GetSeries(name));
        }
    }

    [Fact]
    public void DirectReversalsAreUnsignedEventsAndKeepBothCodes()
    {
        var bars = History()[..25];
        bars[23] = Bar(23, 99, 99, 99);
        bars[24] = Bar(24, 107, 107, 107);
        var ci = Subject();
        ci.Calculate(bars);
        Assert.Equal(new decimal?[] { 1, 1 }, ci.Changed.Skip(23));
        Assert.Equal(new decimal?[] { 2, 4 }, ci.FromPhase.Skip(23));
        Assert.Equal(new decimal?[] { 4, 2 }, ci.ToPhase.Skip(23));
        Assert.Equal(new decimal?[] { 1, 1 }, ci.PriorBars.Skip(23));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void GapsResetAdjacencyAndNoArithmeticIsAddedToExtremePrices(int kind)
    {
        var bars = History();
        bars[23] = kind switch
        {
            0 => bars[23] with { Low = 0m },
            1 => bars[23] with { High = 1m },
            _ => bars[23] with { Volume = -1 }
        };
        var ci = Subject();
        ci.Calculate(bars);
        Assert.Equal(1m, ci.Changed[22]);
        foreach (var series in new[] { ci.Changed, ci.FromPhase, ci.ToPhase, ci.PriorBars })
            Assert.All(series.Skip(23).Take(22), Assert.Null);
        Assert.Equal(0m, ci.Changed[45]);
        var extremes = Enumerable.Range(0, 22).Select(t => Bar(t, decimal.MaxValue, decimal.MaxValue, 1)).ToArray();
        Assert.Equal(0m, ci.Calculate(extremes).MainValues[^1]);
    }

    [Theory]
    [InlineData(TimeFrame.D1)]
    [InlineData(TimeFrame.W1)]
    [InlineData(TimeFrame.MN1)]
    public void FullHistoryPrecedesSlicingAndBacktestPreservesAvailability(TimeFrame frame)
    {
        var bars = History()[..23];
        var window = bars[22..];
        var proof = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(window, bars, this, "P33", frame, null);
        var ci = Subject();
        var result = ci.Calculate(proof);
        Assert.Equal(1m, Assert.Single(result.MainValues));
        Assert.Same(result.MainValues, result.GetSeries("Changed"));
        Assert.Equal(0m, Assert.Single(ci.FromPhase));
        Assert.Equal(2m, Assert.Single(ci.ToPhase));
        Assert.Equal(2m, Assert.Single(ci.PriorBars));
        window[0] = Bar(22, 100);
        Assert.False(ci.Calculate(proof).IsSuccessful);
        Assert.Empty(ci.PriorBars);

        var data = bars.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();
        var input = FullHistoryIndicatorInput<CandleData>.FromLoadedHistory(data[20..], data, this, "P33", frame, null);
        var set = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, input, frame,
            [new("change", Type, null, OutputName: "Changed", StrictOutputName: true),
             new("prior", Type, null, OutputName: "PriorBars", StrictOutputName: true)]);
        Assert.Null(set.ValueAt("change", 0));
        Assert.Equal(0m, set.ValueAt("change", 1));
        Assert.Equal(1m, set.ValueAt("change", 2));
        Assert.Null(set.ValueAt("prior", 1));
        Assert.Equal(2m, set.ValueAt("prior", 2));
    }

    [Fact]
    public void ScreenerRespectsOffsetsAndNull()
    {
        var side = new ScreenerIndicatorSideConfig { IndicatorType = Type, OutputName = "Changed" };
        var condition = new ScreenerIndicatorEntry { LeftHand = side };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
        var extractor = new ScreenerValueExtractor();
        var bars = History()[..23];
        Assert.Equal(1m, extractor.ExtractValueNullable(side, bars));
        side.Offset = 1;
        Assert.Equal(0m, extractor.ExtractValueNullable(side, bars));
        side.Offset = 2;
        Assert.Null(extractor.ExtractValueNullable(side, bars));
    }

    [Fact]
    public void RejectMalformedInputsAndCancelWithoutLeakingOldValues()
    {
        var ci = Subject();
        var bars = History();
        Assert.True(ci.Calculate(bars).IsSuccessful);
        Assert.False(ci.Calculate(null!).IsSuccessful);
        Assert.Empty(ci.ToPhase);
        Assert.Empty(ci.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.Null(Assert.Single(ci.Calculate(bars[..1]).MainValues));
        foreach (var second in new[] { null, bars[1], bars[0] })
        {
            var result = ci.Calculate(new CoreCandleData[] { bars[1], second! });
            Assert.False(result.IsSuccessful);
            Assert.Contains("index 1", result.ErrorMessage);
        }
        Assert.False(ci.CalculateSeries(new decimal?[] { 1, 2 }).IsSuccessful);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ci.CalculateAsync(bars, new CoreExecutionContext(null, new CancellationToken(true))).GetAwaiter().GetResult());
        Assert.Empty(ci.Changed);
    }

    [Fact]
    public void OnlyChangedIsPlottedAndSettingsRoundTrip()
    {
        var settings = Subject().GetDefaultSettings();
        var template = IndicatorFactory.CreateStatic(IndicatorType.CupHandle)!.GetDefaultSettings();
        Assert.Equal(template.MinValue, settings.MinValue);
        Assert.Equal(template.MaxValue, settings.MaxValue);
        Assert.Equal(template.Color, settings.Color);
        Assert.False(settings.IsEnabled);
        Assert.False(settings.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Trend, settings.Category);
        Assert.Equal(22, settings.ParameterObject!.GetRequiredWarmupBars());
        Assert.Equal(SeriesPrimitiveType.Histogram, SeriesRenderStyleCatalog.ResolveDefaultPrimitive(settings, "Changed"));
        Assert.Equal("Changed", Assert.Single(settings.SeriesColors).Name);
        Assert.Equal((int)IndicatorType.IchimokuProjections + 1, (int)Type);
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(new[] { "Changed", "FromPhase", "ToPhase", "PriorBars" }, units.Keys);
        Assert.Equal(IndicatorResult.MainSeriesName, IndicatorOutputSeriesResolver.Normalize(Type, "Changed"));
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.Equal("boolean", units["Changed"]);
        Assert.Equal("dimensionless", units["FromPhase"]);
        Assert.Equal("dimensionless", units["ToPhase"]);
        Assert.Equal("bars", units["PriorBars"]);
        foreach (var key in units.Keys)
        {
            Assert.Equal(key != "Changed", IndicatorChartSuppression.IsSuppressed(Type, key));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, key));
            if (key != "Changed") settings.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });
        }
        DefaultCoreIndicatorSettings.AutoHeal(settings);
        Assert.Equal("Changed", Assert.Single(settings.SeriesColors).Name);
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        var restored = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        Assert.Equal(Type, restored.TypeEnum);
        Assert.IsType<CoreMarketPhaseTransitionsParameter>(restored.ParameterObject);
    }
}
