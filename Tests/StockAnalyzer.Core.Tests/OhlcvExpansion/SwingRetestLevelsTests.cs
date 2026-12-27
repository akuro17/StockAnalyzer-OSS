using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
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
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class SwingRetestLevelsTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.SwingRetestLevels;
    private static readonly string[] Keys = ["Retest", "TestedTop", "TestedBottom"];
    private static readonly DateTime Start = new(2024, 1, 1);

    private static CoreCandleData Bar(int i, decimal close) => new(Start.AddDays(i), close, close, close, close, 0);
    private static CoreCandleData[] Bars(params decimal[] prices) => prices.Select((p, i) => Bar(i, p)).ToArray();

    private static CoreSwingRetestLevelsIndicator Create() =>
        Assert.IsType<CoreSwingRetestLevelsIndicator>(IndicatorFactory.CreateStatic(Type));

    private static CoreFailedSwingZoneIndicator CreateParent() => new();

    private static IIndicatorResult Run(CoreCandleData[] bars)
    {
        var result = Create().Calculate(bars);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Equal(new[] { "Main", "Retest", "TestedTop", "TestedBottom" }, result.SeriesNamesList);
        Assert.Same(result.MainValues, result.GetSeries("TestedTop"));

        var parent = CreateParent().Calculate(bars);
        Assert.True(parent.IsSuccessful, parent.ErrorMessage);
        Assert.Equal(parent.GetSeries("Retest"), result.GetSeries("Retest"));
        var parentTop = parent.GetSeries("Top");
        var parentBottom = parent.GetSeries("Bottom");
        var retest = result.GetSeries("Retest");
        var testedTop = result.GetSeries("TestedTop");
        var testedBottom = result.GetSeries("TestedBottom");
        for (int t = 0; t < bars.Length; t++)
        {
            if (retest[t] is -1m or 1m)
            {
                Assert.True(t > 0);
                Assert.True(parentTop[t - 1].HasValue && parentBottom[t - 1].HasValue);
                Assert.Equal(parentTop[t - 1], testedTop[t]);
                Assert.Equal(parentBottom[t - 1], testedBottom[t]);
            }
            else
            {
                Assert.Null(testedTop[t]);
                Assert.Null(testedBottom[t]);
            }
        }

        return result;
    }

    private static void CheckPrefixes(CoreCandleData[] bars, IIndicatorResult full)
    {
        for (int i = 1; i <= bars.Length; i++)
        {
            var prefix = Run(bars[..i]);
            foreach (string key in Keys) Assert.Equal(full.GetSeries(key).Take(i), prefix.GetSeries(key));
        }
    }

    [Theory]
    [InlineData(16, 0)]
    [InlineData(18, -1)]
    public void OldZoneIsEvaluatedBeforeItsReplacementAndMatchesVisibleSlice(int crossingClose, int expectedRetest)
    {
        var bars = Bars(20, 12, 18, 12, 11, 14, 12, 13, crossingClose, 12);
        var full = Run(bars);
        var parent = CreateParent().Calculate(bars);
        Assert.Equal(expectedRetest, full.GetSeries("Retest")[8]);
        Assert.Equal(12m, parent.MainValues[8]);

        if (expectedRetest == -1)
        {
            Assert.Equal(parent.GetSeries("Top")[7], full.GetSeries("TestedTop")[8]);
            Assert.Equal(parent.GetSeries("Bottom")[7], full.GetSeries("TestedBottom")[8]);
            Assert.Equal(18m, full.MainValues[8]);
        }
        else
        {
            Assert.Null(full.GetSeries("TestedTop")[8]);
            Assert.Null(full.GetSeries("TestedBottom")[8]);
        }

        Assert.Equal(1m, full.GetSeries("Retest")[9]);
        Assert.Equal(12m, full.GetSeries("TestedTop")[9]);
        Assert.Equal(12m, full.GetSeries("TestedBottom")[9]);
        CheckPrefixes(bars, full);

        var sliceProof = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(
            bars[8..], bars, this, "P27", TimeFrame.D1, null);
        var sliced = Create().Calculate(sliceProof);
        Assert.True(sliced.IsSuccessful, sliced.ErrorMessage);
        foreach (string key in full.SeriesNamesList)
            Assert.Equal(full.GetSeries(key).Skip(8), sliced.GetSeries(key));
    }

    [Fact]
    public void ActiveZoneTouchedAtUpperEdgeEmitsOldDistinctBoundsEvenOnSameBarReplacement()
    {
        // Bullish zone [100, 105] created at t=4, touched at 105 at t=8 while bearish [110, 115] replaces it at t=8.
        var bars = Bars(80, 130, 102, 130, 135, 108, 112, 108, 106);
        bars[2] = bars[2] with { High = 105m, Low = 100m };
        bars[6] = bars[6] with { High = 115m, Low = 110m };
        bars[8] = bars[8] with { High = 106m, Low = 105m };

        var parent = CreateParent().Calculate(bars);
        Assert.True(parent.IsSuccessful, parent.ErrorMessage);
        Assert.Equal(105m, parent.GetSeries("Top")[7]);
        Assert.Equal(100m, parent.GetSeries("Bottom")[7]);
        Assert.Equal(115m, parent.GetSeries("Top")[8]);
        Assert.Equal(110m, parent.GetSeries("Bottom")[8]);

        var result = Run(bars);
        Assert.Equal(1m, result.GetSeries("Retest")[8]);
        Assert.Equal(105m, result.GetSeries("TestedTop")[8]);
        Assert.Equal(100m, result.GetSeries("TestedBottom")[8]);
        CheckPrefixes(bars, result);
        log.WriteLine($"t=8 retest={result.GetSeries("Retest")[8]}, tested=[{result.GetSeries("TestedBottom")[8]}, {result.GetSeries("TestedTop")[8]}]");
    }

    [Theory]
    [InlineData(50, false, -1)]
    [InlineData(51, false, 0)]
    [InlineData(1, true, 0)]
    public void AgeAndBearishCloseInvalidationPrecedeOverlap(int age, bool above, int expected)
    {
        var bars = Bars(200, 90, 103, 90, 85).Concat(Enumerable.Range(5, age).Select(i => Bar(i, 85))).ToArray();
        bars[2] = bars[2] with { High = 105m, Low = 100m };
        bars[^1] = bars[^1] with { Close = above ? 106m : 105m, High = above ? 106m : 105m };

        var result = Run(bars);
        Assert.Equal(expected, result.GetSeries("Retest")[^1]);
        if (expected == -1)
        {
            Assert.Equal(105m, result.GetSeries("TestedTop")[^1]);
            Assert.Equal(100m, result.GetSeries("TestedBottom")[^1]);
        }
        else
        {
            Assert.Null(result.GetSeries("TestedTop")[^1]);
            Assert.Null(result.GetSeries("TestedBottom")[^1]);
        }
        CheckPrefixes(bars, result);
    }

    [Fact]
    public void ProjectRejectsSourceInvariantViolationsWithoutPartialOutputAndPreservesZeroVsNullMask()
    {
        static void AssertFails(decimal?[] tops, decimal?[] bottoms, decimal?[] retests)
        {
            var outTop = Enumerable.Repeat<decimal?>(999m, retests.Length).ToArray();
            var outBottom = Enumerable.Repeat<decimal?>(999m, retests.Length).ToArray();
            Assert.False(SwingRetestLevelsMath.Project(tops, bottoms, retests, outTop, outBottom, default));
            Assert.All(outTop, Assert.Null);
            Assert.All(outBottom, Assert.Null);
        }

        // Absolute-first hit at t=0.
        AssertFails([105m, 105m], [100m, 100m], [-1m, 0m]);
        AssertFails([105m, 105m], [100m, 100m], [1m, 0m]);
        // Missing top only at t-1.
        AssertFails([null, 105m], [100m, 100m], [0m, 1m]);
        // Missing bottom only at t-1.
        AssertFails([105m, 105m], [null, 100m], [0m, -1m]);
        // Both missing at t-1 (with a prior valid bar so partial output would otherwise exist).
        AssertFails([105m, null, 105m], [100m, null, 100m], [0m, 1m, -1m]);

        // Zero vs null Retest preserves original mask and leaves tested prices null.
        decimal?[] validTops = [null, 105m, 105m, null];
        decimal?[] validBottoms = [null, 100m, 100m, null];
        decimal?[] validRetests = [null, 0m, -1m, null];
        var testedTops = new decimal?[validRetests.Length];
        var testedBottoms = new decimal?[validRetests.Length];
        Assert.True(SwingRetestLevelsMath.Project(validTops, validBottoms, validRetests, testedTops, testedBottoms, default));
        Assert.Equal(new decimal?[] { null, null, 105m, null }, testedTops);
        Assert.Equal(new decimal?[] { null, null, 100m, null }, testedBottoms);
        Assert.Equal(new decimal?[] { null, 0m, -1m, null }, validRetests);
    }

    [Theory]
    [InlineData(TimeFrame.D1)]
    [InlineData(TimeFrame.W1)]
    [InlineData(TimeFrame.MN1)]
    public void FullHistoryPrecedesSlicingAndBacktestAndScreenerUseFullOrigin(TimeFrame frame)
    {
        var bars = Bars(20, 12, 18, 12, 11, 14, 12, 13, 18, 12);
        var window = bars[8..];
        var proof = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(window, bars, this, "P27", frame, null);
        var ci = Create();
        var result = ci.Calculate(proof);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Equal(new decimal?[] { -1m, 1m }, ci.Retest);
        Assert.Equal(new decimal?[] { 18m, 12m }, ci.TestedTop);
        Assert.Equal(new decimal?[] { 18m, 12m }, ci.TestedBottom);

        window[0] = Bar(8, 10);
        Assert.False(ci.Calculate(proof).IsSuccessful);
        Assert.Empty(ci.Retest);
        Assert.Empty(ci.TestedBottom);

        var data = bars.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();
        var input = FullHistoryIndicatorInput<CandleData>.FromLoadedHistory(data[8..], data, this, "P27", frame, null);
        var set = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, input, frame,
        [
            new("retest", Type, null, OutputName: "Retest", StrictOutputName: true),
            new("top", Type, null, OutputName: "TestedTop", StrictOutputName: true),
            new("bottom", Type, null, OutputName: "TestedBottom", StrictOutputName: true),
        ]);
        Assert.Equal(-1m, set.ValueAt("retest", 0));
        Assert.Equal(18m, set.ValueAt("top", 0));
        Assert.Equal(18m, set.ValueAt("bottom", 0));
        Assert.Equal(1m, set.ValueAt("retest", 1));
        Assert.Equal(12m, set.ValueAt("top", 1));
        Assert.Equal(12m, set.ValueAt("bottom", 1));

        var side = new ScreenerIndicatorSideConfig { IndicatorType = Type, OutputName = "TestedTop" };
        var rule = new ScreenerIndicatorEntry { LeftHand = side };
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(Type));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(rule));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(rule));
        var extractor = new ScreenerValueExtractor();
        Assert.Equal(12m, extractor.ExtractValueNullable(side, bars));
        side.Offset = 1;
        Assert.Equal(18m, extractor.ExtractValueNullable(side, bars));
        side.Offset = 2;
        Assert.Null(extractor.ExtractValueNullable(side, bars));
    }

    [Fact]
    public void MalformedInputsInvalidBarsOverflowAndEmptyAreHandledWithoutLeakingState()
    {
        var good = Bars(20, 12, 18, 12, 11, 18);
        var ind = Create();
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.False(ind.CalculateSeries(new decimal?[] { 1m, 2m }).IsSuccessful);
        foreach (var invalid in new[] { good[0], good[0] with { Timestamp = Start.AddTicks(-1) }, null })
        {
            var r = ind.Calculate(new[] { good[0], invalid! });
            Assert.False(r.IsSuccessful);
            Assert.Contains("index 1", r.ErrorMessage);
        }

        foreach (var bad in new[] { Bar(6, 0), Bar(6, -1), Bar(6, 2) with { Low = 3 }, Bar(6, 2) with { Volume = -1 } })
        {
            var bars = good.Append(bad).Concat(good.Select((b, i) => b with { Timestamp = Start.AddDays(i + 7) })).ToArray();
            var r = Run(bars);
            foreach (string key in Keys)
            {
                Assert.Null(r.GetSeries(key)[6]);
                Assert.Equal(Run(good).GetSeries(key), r.GetSeries(key).Skip(7));
            }
            CheckPrefixes(bars, r);
        }

        var extreme = Bars(0.0000000000000000000000000001m, decimal.MaxValue)
            .Concat(good.Select((b, i) => b with { Timestamp = Start.AddDays(i + 2) })).ToArray();
        var ex = Run(extreme);
        foreach (string key in Keys)
        {
            Assert.Null(ex.GetSeries(key)[1]);
            Assert.Equal(Run(good).GetSeries(key), ex.GetSeries(key).Skip(2));
        }

        Assert.Equal(18m, ind.Calculate(good).MainValues[^1]);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.Empty(ind.Retest);
        Assert.Empty(ind.TestedTop);
        Assert.Empty(ind.TestedBottom);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsDotStyleSuppressionUnitsAndAutoHealMatchContract(bool onlyOrphans)
    {
        var settings = Create().GetDefaultSettings();
        Assert.Equal(Type, settings.TypeEnum);
        Assert.Equal(CoreIndicatorCategory.Trend, settings.Category);
        Assert.False(settings.IsEnabled);
        Assert.True(settings.IsOverlay);
        Assert.IsType<CoreSwingRetestLevelsParameter>(settings.ParameterObject);
        Assert.Equal(0, settings.ParameterObject!.GetRequiredWarmupBars());
        Assert.Equal((int)IndicatorType.MarketPhaseTransitions + 1, (int)Type);

        Assert.Equal(new[] { nameof(CoreSwingRetestLevelsIndicator.TestedTop), nameof(CoreSwingRetestLevelsIndicator.TestedBottom) },
            settings.SeriesColors.Select(s => s.Name));
        Assert.All(settings.SeriesColors, s => Assert.Equal(SeriesPrimitiveType.Dot, s.RenderPrimitive));
        Assert.Equal(NullGapPolicy.BreakPath, SeriesRenderStyleCatalog.ResolveNullGapPolicy(Type));
        foreach (string plotted in new[] { "TestedTop", "TestedBottom", "Main" })
        {
            Assert.Equal(SeriesPrimitiveType.Dot, SeriesRenderStyleCatalog.ResolveDefaultPrimitive(settings, plotted));
            Assert.Equal(SeriesPrimitiveType.Dot, SeriesRenderStyleCatalog.ResolveEffectivePrimitive(settings, plotted));
        }

        var topConfig = settings.SeriesColors[0];
        topConfig.RenderPrimitive = SeriesRenderStyleCatalog.NormalizePrimitiveOverride(settings, "TestedTop", SeriesPrimitiveType.Line);
        Assert.Equal(SeriesPrimitiveType.Line, SeriesRenderStyleCatalog.ResolveExplicitPrimitive(settings, "TestedTop"));
        topConfig.RenderPrimitive = SeriesRenderStyleCatalog.NormalizePrimitiveOverride(settings, "TestedTop", SeriesPrimitiveType.Dot);
        Assert.Null(topConfig.RenderPrimitive);
        Assert.Equal(SeriesPrimitiveType.Dot, SeriesRenderStyleCatalog.ResolveExplicitPrimitive(settings, "TestedTop"));
        Assert.Equal(SeriesPrimitiveType.Dot, SeriesRenderStyleCatalog.ResolveExplicitPrimitive(settings, "testedbottom"));

        Assert.Equal(ChannelNormalization.WindowMinMax, FeatureChannelNormalizationDefaults.ForIndicator(Type));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(new[] { "Retest", "TestedTop", "TestedBottom" }, units.Keys);
        Assert.Equal("signal", units["Retest"]);
        Assert.Equal("price", units["TestedTop"]);
        Assert.Equal("price", units["TestedBottom"]);
        Assert.Equal(IndicatorResult.MainSeriesName, IndicatorOutputSeriesResolver.Normalize(Type, "TestedTop"));
        Assert.Equal(ComparisonIndicatorTransformKind.PriceLevel, IndicatorOutputUnitCatalog.ClassifyForComparison(Type, "Main", isOverlay: true));

        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, "Retest"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(Type, "TestedTop"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(Type, "TestedBottom"));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.All(Keys, k => Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, k)));

        settings = Create().GetDefaultSettings();
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        if (!onlyOrphans)
        {
            settings.SeriesColors[0].Color = IndicatorColor.FromRgb(12, 34, 56);
            settings.SeriesColors[0].IsVisible = false;
            settings.SeriesColors[0].RenderPrimitive = null;
        }
        string expected = JsonSerializer.Serialize(settings.SeriesColors, options);
        if (onlyOrphans) settings.SeriesColors.Clear();
        foreach (string key in new[] { "Main", "mAiN", "Retest", "rEtEsT" })
            settings.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });

        var loaded = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        DefaultCoreIndicatorSettings.AutoHeal(loaded);
        Assert.Equal(expected, JsonSerializer.Serialize(loaded.SeriesColors, options));
        DefaultCoreIndicatorSettings.AutoHeal(loaded);
        Assert.Equal(expected, JsonSerializer.Serialize(loaded.SeriesColors, options));
        Assert.IsType<CoreSwingRetestLevelsParameter>(loaded.ParameterObject);
    }

    [Fact]
    public void WarmLoopAllocatesZeroAndPoolIsReturnedOnCancellation()
    {
        var x = Bars(20, 12, 18, 12, 11, 18);
        var raw = x.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();
        var ctx = new PatternSeriesContext(raw, raw.Length);
        var retest = new decimal?[x.Length];
        var testedTop = new decimal?[x.Length];
        var testedBottom = new decimal?[x.Length];
        bool Fill() => SwingRetestLevelsMath.Fill(ctx, retest, testedTop, testedBottom, default);
        for (int i = 0; i < 64; i++) Assert.True(Fill());
        long bytes = AllocationProbe.Minimum(() => { for (int i = 0; i < 1000; i++) Fill(); });
        Assert.Equal(0L, bytes);
        Assert.Equal(-1m, retest[^1]);
        Assert.Equal(18m, testedTop[^1]);
        Assert.Equal(18m, testedBottom[^1]);

        using var cancel = new CancellationTokenSource();
        using var obs = new PoolWatch(cancel) { Thread = Environment.CurrentManagedThreadId };
        var ex = Assert.ThrowsAny<OperationCanceledException>(() =>
            Create().CalculateAsync(x, new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        obs.Thread = 0;
        Assert.Equal(cancel.Token, ex.CancellationToken);
        Assert.Single(obs.Rented);
        Assert.Equal(obs.Rented, obs.Returned);
        log.WriteLine($"1000 Fill calls={bytes} B; rent={obs.Rented.Count}, return={obs.Returned.Count}");
    }

    private sealed class PoolWatch(CancellationTokenSource cancel) : EventListener
    {
        internal int Thread;
        internal readonly List<int> Rented = new(), Returned = new();
        private readonly int _pool = ArrayPool<CandleData>.Shared.GetHashCode();

        protected override void OnEventSourceCreated(EventSource src)
        {
            if (src.Name == "System.Buffers.ArrayPoolEventSource") EnableEvents(src, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (Thread == 0 || Thread != Environment.CurrentManagedThreadId ||
                e.Payload is not { Count: >= 3 } p || p[2] is not int id || id != _pool || p[0] is not int buffer)
                return;
            if (e.EventName == "BufferRented") { Rented.Add(buffer); cancel.Cancel(); }
            if (e.EventName == "BufferReturned") Returned.Add(buffer);
        }
    }
}
