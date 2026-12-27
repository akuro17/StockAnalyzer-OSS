using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Diagnostics.Tracing;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class FailedSwingZoneTests(ITestOutputHelper log)
{
    private static readonly string[] Keys = ["Top", "Bottom", "Retest"];
    private static readonly DateTime Start = new(2024, 1, 1);
    private static CoreCandleData Bar(int i, decimal close) => new(Start.AddDays(i), close, close, close, close, 0);
    private static CoreCandleData[] Bars(params decimal[] prices) => prices.Select((p, i) => Bar(i, p)).ToArray();
    private static CoreFailedSwingZoneIndicator Create() => new();

    private static IIndicatorResult Run(CoreCandleData[] bars)
    {
        var result = Create().Calculate(bars);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Equal(new[] { "Main", "Top", "Bottom", "Retest" }, result.SeriesNamesList);
        Assert.Same(result.MainValues, result.GetSeries("Top"));
        var top = result.GetSeries("Top");
        var bottom = result.GetSeries("Bottom");
        var retest = result.GetSeries("Retest");
        for (int t = 0; t < bars.Length; t++)
        {
            if (retest[t] is -1m or 1m)
            {
                Assert.True(t > 0);
                Assert.True(top[t - 1].HasValue && bottom[t - 1].HasValue);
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
    [InlineData(false)]
    [InlineData(true)]
    public void StrictPreviousTupleAndFullOriginCandleThenFirstInclusiveHit(bool mirror)
    {
        // The lower high's body is at 17. Do not discard its low of 16 or high of 18.
        var bars = Bars(20, 12, 17, 12, 11, 15, 15);
        bars[2] = bars[2] with { High = 18, Low = 16 };
        bars[5] = bars[5] with { High = 16 };
        if (mirror)
            bars = bars.Select(b => b with { Open = 40 - b.Open, Close = 40 - b.Close, High = 40 - b.Low, Low = 40 - b.High }).ToArray();
        var r = Run(bars);
        Assert.Equal(Enumerable.Repeat<decimal?>(null, 4), r.GetSeries("Retest").Take(4));
        Assert.Equal(mirror ? 24m : 18m, r.MainValues[4]);
        Assert.Equal(mirror ? 22m : 16m, r.GetSeries("Bottom")[4]);
        Assert.Equal(0m, r.GetSeries("Retest")[4]);
        Assert.Null(r.MainValues[5]);
        Assert.Equal(mirror ? 1m : -1m, r.GetSeries("Retest")[5]);
        Assert.Equal(0m, r.GetSeries("Retest")[6]);
        CheckPrefixes(bars, r);
        log.WriteLine($"mirror={mirror}; top={r.MainValues[4]}, bottom={r.GetSeries("Bottom")[4]}, retest={r.GetSeries("Retest")[5]}");
    }

    [Fact]
    public void EqualCrossDoesNotCreateAndCrossAtConfirmationIsTooEarly()
    {
        var equal = Run(Bars(20, 12, 18, 12, 12, 11));
        Assert.Null(equal.MainValues[4]); Assert.Equal(18m, equal.MainValues[5]);
        var early = Run(Bars(20, 12, 18, 11, 11));
        Assert.All(early.MainValues, Assert.Null);
        var repeated = Run(Bars(20, 12, 18, 12, 11, 18, 12, 11));
        Assert.Null(repeated.MainValues[5]);
        // A fresh qualifying tuple, not the prior broken triple, is required to create another zone.
        Assert.All(repeated.MainValues.Skip(5), Assert.Null);
    }

    [Theory]
    [InlineData(16, 0)]
    [InlineData(18, -1)]
    public void OldZoneIsEvaluatedBeforeItsReplacement(int crossingClose, int retest)
    {
        var bars = Bars(20, 12, 18, 12, 11, 14, 12, 13, crossingClose, 12);
        var r = Run(bars);
        Assert.Equal(18m, r.MainValues[4]);
        Assert.Equal(18m, r.GetSeries("Top")[7]);
        Assert.Equal(18m, r.GetSeries("Bottom")[7]);
        Assert.Equal(retest, r.GetSeries("Retest")[8]); Assert.Equal(12m, r.MainValues[8]);
        Assert.Equal(1m, r.GetSeries("Retest")[9]); Assert.Null(r.MainValues[9]);
        CheckPrefixes(bars, r);
    }

    [Theory]
    [InlineData(50, false, -1)]
    [InlineData(51, false, 0)]
    [InlineData(1, true, 0)]
    public void AgeAndStrictCloseInvalidationPrecedeInclusiveWickTouch(int age, bool above, int expected)
    {
        var bars = Bars(20, 12, 18, 12, 11).Concat(Enumerable.Range(5, age).Select(i => Bar(i, 11))).ToArray();
        bars[^1] = bars[^1] with { Close = above ? 19m : 18m, High = above ? 19m : 18m };
        var r = Run(bars);
        Assert.Equal(expected, r.GetSeries("Retest")[^1]);
        Assert.Null(r.MainValues[^1]);
        CheckPrefixes(bars, r);
    }

    [Fact]
    public void DataAndPoolPreflightAndPerBarReset()
    {
        var good = Bars(20, 12, 18, 12, 11, 18);
        var ind = Create();
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        foreach (var invalid in new[] { good[0], good[0] with { Timestamp = Start.AddTicks(-1) }, null })
        {
            var r = ind.Calculate(new[] { good[0], invalid! });
            Assert.False(r.IsSuccessful); Assert.Contains("index 1", r.ErrorMessage);
        }
        foreach (var bad in new[] { Bar(6, 0), Bar(6, -1), Bar(6, 2) with { Low = 3 }, Bar(6, 2) with { Volume = -1 } })
        {
            var bars = good.Append(bad).Concat(good.Select((b, i) => b with { Timestamp = Start.AddDays(i + 7) })).ToArray();
            var r = Run(bars);
            foreach (string key in Keys)
            {
                Assert.Null(r.GetSeries(key)[6]); Assert.Equal(Run(good).GetSeries(key), r.GetSeries(key).Skip(7));
            }
            CheckPrefixes(bars, r);
        }
        var extreme = Bars(0.0000000000000000000000000001m, decimal.MaxValue)
            .Concat(good.Select((b, i) => b with { Timestamp = Start.AddDays(i + 2) })).ToArray();
        var ex = Run(extreme);
        foreach (string key in Keys)
        {
            Assert.Null(ex.GetSeries(key)[1]); Assert.Equal(Run(good).GetSeries(key), ex.GetSeries(key).Skip(2));
        }
        Assert.Equal(18m, ind.Calculate(good[..5]).MainValues[^1]);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.Empty(ind.Bottom); Assert.Empty(ind.Retest);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutoHealOnReloadDropsHiddenStylesAndRestoresDefaultsIfOnlyOrphansRemain(bool onlyOrphans)
    {
        var settings = Create().GetDefaultSettings();
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        if (!onlyOrphans)
        {
            settings.SeriesColors[0].Color = IndicatorColor.FromRgb(12, 34, 56);
            settings.SeriesColors[0].IsVisible = false;
        }
        string expected = JsonSerializer.Serialize(settings.SeriesColors, options);
        if (onlyOrphans) settings.SeriesColors.Clear();
        foreach (string key in new[] { "Main", "mAiN", "Retest", "rEtEsT" })
            settings.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });

        var loaded = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        string beforeAutoHeal = JsonSerializer.Serialize(loaded.SeriesColors, options);
        DefaultCoreIndicatorSettings.AutoHeal(loaded);
        Assert.Equal(beforeAutoHeal, JsonSerializer.Serialize(loaded.SeriesColors, options));
    }

    [Fact]
    public void PriceAndEventHaveDistinctUnitsAndTheAdapterNeedsFullHistory()
    {
        const IndicatorType type = IndicatorType.FailedSwingZone;
        Assert.DoesNotContain(DefaultCoreIndicatorSettings.GetDefault(), s => s.TypeEnum == type);
        Assert.False(IndicatorFactory.IsRegisteredStatic(type));
        var settings = Create().GetDefaultSettings();
        Assert.IsType<CoreFailedSwingZoneParameter>(settings.ParameterObject);
        Assert.True(settings.IsOverlay);
        Assert.Equal(ChannelNormalization.WindowMinMax, FeatureChannelNormalizationDefaults.ForIndicator(type));
        Assert.Null(IndicatorOutputUnitCatalog.GetSeriesUnits(type));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, "Retest"));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type, "Retest"));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, "Main"));
        Assert.All(new[] { "Top", "Bottom" }, s => Assert.False(IndicatorChartSuppression.IsSuppressed(type, s)));
        var rule = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = type } };
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(type));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(rule));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(rule));
    }

    [Fact]
    public void WarmLoopAllocatesZeroAndPoolIsReturnedOnCancellation()
    {
        var x = Bars(20, 12, 18, 12, 11, 18); var raw = x.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();
        var ctx = new PatternSeriesContext(raw, raw.Length); var a = new decimal?[x.Length]; var b = new decimal?[x.Length]; var c = new decimal?[x.Length];
        void Fill() => FailedSwingZoneMath.Fill(ctx, a, b, c, default);
        for (int i = 0; i < 64; i++) Fill();
        long bytes = AllocationProbe.Minimum(() => { for (int i = 0; i < 1000; i++) Fill(); });
        Assert.Equal(0L, bytes); Assert.Equal(-1m, c[^1]);
        using var cancel = new CancellationTokenSource(); using var obs = new PoolWatch(cancel);
        obs.Thread = Environment.CurrentManagedThreadId;
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => Create().CalculateAsync(x, new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        obs.Thread = 0; Assert.Equal(cancel.Token, ex.CancellationToken); Assert.Single(obs.Rented); Assert.Equal(obs.Rented, obs.Returned);
        log.WriteLine($"1000 Fill calls={bytes} B; rent={obs.Rented.Count}, return={obs.Returned.Count}, same={obs.Rented.SequenceEqual(obs.Returned)}");
    }
    private sealed class PoolWatch(CancellationTokenSource cancel) : EventListener
    {
        internal int Thread; internal readonly List<int> Rented = new(), Returned = new();
        private readonly int pool = System.Buffers.ArrayPool<CandleData>.Shared.GetHashCode();
        protected override void OnEventSourceCreated(EventSource src) { if (src.Name == "System.Buffers.ArrayPoolEventSource") EnableEvents(src, EventLevel.Verbose); }
        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (Thread == 0 || Thread != Environment.CurrentManagedThreadId || e.Payload is not { Count: >= 3 } p || p[2] is not int id || id != pool || p[0] is not int buffer) return;
            if (e.EventName == "BufferRented") { Rented.Add(buffer); cancel.Cancel(); }
            if (e.EventName == "BufferReturned") Returned.Add(buffer);
        }
    }
}
