using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Diagnostics.Tracing;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class ReversalEvidenceTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.ReversalEvidence;
    private static readonly string[] Keys = ["LowerWick", "UpperWick", "Body", "Reversal"];
    private static CoreCandleData Bar(int i, decimal o = 100m, decimal h = 102m, decimal l = 98m, decimal c = 100m, long v = 100)
        => new(new DateTime(2000, 1, 1).AddDays(i), o, h, l, c, v);
    private static CoreCandleData[] Case(bool down = false)
    {
        var a = Enumerable.Range(0, 44).Select(i => Bar(i)).ToArray();
        for (int i = 17; i <= 19; i++)
            a[i] = Bar(i, 92 - (i - 17), 94 - (i - 17), 87 - (i - 17), 90 - (i - 17), i == 19 ? 400 : 100);
        a[20] = Bar(20, 89, 96, 86, 94);
        return !down ? a : a.Select(b => b with { Open = 200 - b.Open, Close = 200 - b.Close, High = 200 - b.Low, Low = 200 - b.High }).ToArray();
    }

    private static IIndicatorResult Calculate(CoreCandleData[] bars) => IndicatorFactory.CreateStatic(Type).Calculate(bars);

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    public void StrictReversalsAndAvailability(bool mirror, int sign)
    {
        var a = Case(mirror);
        Assert.Equal(Enumerable.Repeat<decimal?>(null, 20), Calculate(a).GetSeries("Reversal").Take(20));
        var original = Calculate(a);
        Assert.Equal(sign, original.GetSeries("Reversal")[20]);
        log.WriteLine($"Mirror={mirror}; prior closes={string.Join(',', a.Take(20).Select(b => b.Close))}; M=115; Vprev=400; Reversal={original.GetSeries("Reversal")[20]}");
        var c = a[20];
        Assert.Equal((Math.Min(c.Open, c.Close) - c.Low) / (c.High - c.Low), original.GetSeries("LowerWick")[20]);
        Assert.Equal((c.High - Math.Max(c.Open, c.Close)) / (c.High - c.Low), original.GetSeries("UpperWick")[20]);
        Assert.Equal((c.Close - c.Open) / (c.High - c.Low), original.GetSeries("Body")[20]);
        Assert.Equal(IndicatorFactory.CreateStatic(IndicatorType.BOP).Calculate(a).MainValues, original.GetSeries("Body"));
        a[20] = c with { Volume = 0 };
        var zero = Calculate(a);
        Assert.Null(zero.GetSeries("Reversal")[20]);
        foreach (string k in Keys.Take(3)) Assert.Equal(original.GetSeries(k)[20], zero.GetSeries(k)[20]);
        a[20] = c with { Close = mirror ? a[19].Low : a[19].High };
        Assert.Equal(0m, Calculate(a).GetSeries("Reversal")[20]);
        a[20] = c;
        a[17] = a[17] with { Open = a[17].Close };
        Assert.Equal(0m, Calculate(a).GetSeries("Reversal")[20]);
        a = Case(mirror);
        a[19] = a[19] with { Volume = 0 };
        Assert.Equal(0m, Calculate(a).GetSeries("Reversal")[20]);
        for (int i = 0; i < 20; i++) a[i] = a[i] with { Volume = 0 };
        Assert.Null(Calculate(a).GetSeries("Reversal")[20]);
        a = Case(mirror);
        a[20] = Bar(20, 1, 1, 1, 1);
        var flat = Calculate(a);
        Assert.All(Keys.Take(3), k => Assert.Null(flat.GetSeries(k)[20]));
        Assert.Equal(0m, flat.GetSeries("Reversal")[20]);
    }

    [Fact]
    public void OverflowPreservesEarlierRowsAndAFullPrefixIsRequired()
    {
        var a = Enumerable.Range(0, 46).Select(i => Bar(i)).ToArray();
        a[0] = Bar(0, decimal.MaxValue, decimal.MaxValue, decimal.MaxValue, decimal.MaxValue);
        for (int i = 17; i <= 19; i++) a[i] = Bar(i, 101, 102, 99, 100, i == 19 ? 400 : 100);
        a[20] = Bar(20, 99, 106, 98, 105);
        var full = Calculate(a);
        Assert.All(Keys, k => Assert.Null(full.GetSeries(k)[20]));
        Assert.Null(full.GetSeries("Reversal")[21]);
        Assert.Equal(0m, Calculate(a[1..]).GetSeries("Reversal")[20]);
        Assert.Equal(0m, full.GetSeries("Reversal")[41]);
        log.WriteLine($"full[20]=null/null/null/null; full[21]={full.GetSeries("Reversal")[21]?.ToString() ?? "null"}; suffix[21]={Calculate(a[1..]).GetSeries("Reversal")[20]}; full[41]={full.GetSeries("Reversal")[41]}");
        foreach (var source in new[] { a, Case(), Case(true) })
        {
            full = Calculate(source);
            for (int i = 1; i <= source.Length; i++)
            {
                var prefix = Calculate(source[..i]);
                foreach (string k in Keys) Assert.Equal(full.GetSeries(k).Take(i), prefix.GetSeries(k));
            }
        }
    }

    [Fact]
    public void InvalidBarResetsAndHistoryAndUnitsAreExplicit()
    {
        var x = Case();
        foreach (var bad in new[] { x[10] with { High = 1 }, x[10] with { Low = -1 }, x[10] with { Volume = -1 } })
        {
            x[10] = bad;
            var y = Calculate(x);
            Assert.All(Keys, k => Assert.Null(y.GetSeries(k)[10]));
            Assert.Null(y.GetSeries("Reversal")[30]);
            Assert.Equal(0m, y.GetSeries("Reversal")[31]);
        }
        var ci = (CoreReversalEvidenceIndicator)IndicatorFactory.CreateStatic(Type);
        Assert.True(ci.Calculate(Case()).IsSuccessful);
        foreach (var bars in new IReadOnlyList<CoreCandleData>[] { null!, new[] { x[0], x[0] }, new[] { x[1], x[0] }, new[] { x[0], null! } })
        {
            var result = ci.Calculate(bars!);
            Assert.False(result.IsSuccessful);
            Assert.Contains(bars is null ? "null" : "index 1", result.ErrorMessage);
            Assert.Empty(ci.UpperWick);
            Assert.Empty(result.MainValues);
        }
        Assert.Empty(ci.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        var one = ci.Calculate(x[..1]);
        Assert.Equal(.5m, one.MainValues.Single());
        Assert.Same(one.GetSeries("LowerWick"), one.MainValues);
        Assert.Equal(ChannelNormalization.None, FeatureChannelNormalizationDefaults.ForIndicator(Type));
        var rule = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = Type } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(rule));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(rule));
        Assert.False(IndicatorTimeframePolicy.RequiresCanonicalDaily(Type));
        var settings = ci.GetDefaultSettings();
        Assert.False(settings.IsOverlay);
        Assert.Equal(-1m, settings.MinValue);
        Assert.Equal(1m, settings.MaxValue);
        Assert.Equal(Keys[..3], settings.SeriesColors.Select(x => x.Name));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(Keys, units.Keys);
        Assert.Equal(new[] { "ratio", "ratio", "ratio", "signal" }, Keys.Select(k => units[k]));
    }

    [Fact]
    public void AutoHealDropsSuppressedColorRowsAndPreservesNamedRows()
    {
        var settings = IndicatorFactory.CreateStatic(Type).GetDefaultSettings();
        var retained = settings.SeriesColors.ToArray();
        for (int i = 0; i < retained.Length; i++)
        {
            retained[i].Color = IndicatorColor.FromRgb((byte)(1 + i), 2, 3);
            retained[i].IsVisible = i != 1;
        }
        var colors = retained.Select(sc => sc.Color).ToArray();
        var visibility = retained.Select(sc => sc.IsVisible).ToArray();
        foreach (string hidden in new[] { IndicatorResult.MainSeriesName, nameof(CoreReversalEvidenceIndicator.Reversal) })
        {
            settings.SeriesColors.Add(new SeriesColorConfig { Name = hidden, TargetSeries = [hidden] });
        }

        for (int pass = 0; pass < 2; pass++)
        {
            DefaultCoreIndicatorSettings.AutoHeal(settings);
            Assert.Equal(retained, settings.SeriesColors.ToArray());
            Assert.Equal(colors, settings.SeriesColors.Select(sc => sc.Color));
            Assert.Equal(visibility, settings.SeriesColors.Select(sc => sc.IsVisible));
            Assert.Equal(Keys[..3], settings.SeriesColors.Select(sc => sc.Name));
        }

        Assert.All(Keys, k => Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, k)));
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, nameof(CoreReversalEvidenceIndicator.Reversal)));
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(Type, IndicatorResult.MainSeriesName));
        log.WriteLine("AutoHeal: LowerWick,UpperWick,Body retained; Main,Reversal removed; four data rows remain.");
    }

    [Fact]
    public void PureLoopAllocatesNothingAndRentalReturnsOnCancellation()
    {
        var input = Case();
        var bars = input.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        var ctx = new PatternSeriesContext(bars, bars.Length);
        var values = Keys.Select(_ => new decimal?[bars.Length]).ToArray();
        void Run() => ReversalEvidenceMath.Fill(ctx, values[0], values[1], values[2], values[3], default);
        Run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);
        var ci = (CoreReversalEvidenceIndicator)IndicatorFactory.CreateStatic(Type);
        using var cancel = new CancellationTokenSource();
        using var watch = new PoolWatch(cancel);
        watch.Thread = Environment.CurrentManagedThreadId;
        Assert.ThrowsAny<OperationCanceledException>(() => ci.CalculateAsync(input, new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        watch.Thread = 0;
        Assert.Single(watch.Rented);
        Assert.Equal(watch.Rented, watch.Returned);
        Assert.Equal(1m, ci.Calculate(input).GetSeries("Reversal")[20]);
        log.WriteLine($"loop={allocated} B; rent={watch.Rented.Count}; return={watch.Returned.Count}; same handle=true");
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
