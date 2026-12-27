using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Threading;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Formations;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class CupHandleTests(ITestOutputHelper log)
{
    internal static CoreCandleData[] Positive(DateTime first)
    {
        CoreCandleData Bar(int i, decimal c, decimal h, decimal l, long v) => new(first.AddDays(i), c, h, l, c, v);
        return Enumerable.Range(0, 61).Select(i => i switch
        {
            < 20 => Bar(i, 100, 100, 100, 1000),
            20 => Bar(i, 120, 125, 119, 1000),
            54 => Bar(i, 122, 124, 120, 1000),
            >= 55 and < 60 => Bar(i, 115, 123, 110, 500),
            60 => Bar(i, 126, 127, 125, 1500),
            _ => Bar(i, 100, 110, i is >= 33 and <= 39 ? 90 : 98, 1000)
        }).ToArray();
    }

    private static readonly DateTime Start = new(2024, 1, 1);
    private static CupHandleMath.Scratch Scratch() => new();
    private static CandleData Raw(CoreCandleData c) => new(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
    private static CoreCupHandleIndicator Create() => Assert.IsType<CoreCupHandleIndicator>(IndicatorFactory.CreateStatic(IndicatorType.CupHandle));
    private static IReadOnlyList<CoreCandleData> Proof(CoreCandleData[] x) => CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(x, x, TimeFrame.D1);
    private static IReadOnlyList<decimal?> Run(CoreCandleData[] x)
    {
        var result = Create().Calculate(Proof(x)); Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Equal(new[] { "Main" }, result.SeriesNamesList);
        return result.MainValues;
    }

    [Fact]
    public void FirstEligibleHasStrictBreakoutVolumeAndEarliestBottom()
    {
        var x = Positive(Start); var result = Run(x);
        Assert.All(result.Take(60), Assert.Null); Assert.Equal(1m, result[60]);
        foreach (var (index, bar, expected) in new (int, CoreCandleData, decimal?)[]
        {
            (60,x[60] with {Volume=1330},1m), (60,x[60] with {Volume=1329},0m),
            (60,x[60] with {Volume=0},null), (60,x[60] with {Close=124,Low=124},0m),
            (21,x[21] with {Low=90},0m), (39,x[39] with {Low=98},0m),
            (59,x[59] with {Close=122},0m), (55,x[55] with {Low=107},0m)
        })
        {
            var y = (CoreCandleData[])x.Clone(); y[index] = bar; Assert.Equal(expected, Run(y)[60]);
        }
        // These cups have equal minimum, maximum and sum, but seven versus six lows in the lower band.
        var seven = Positive(Start); seven[38] = seven[38] with { Low = 96 }; seven[40] = seven[40] with { Low = 100 };
        var six = (CoreCandleData[])seven.Clone(); six[38] = six[38] with { Low = 98.1m }; six[40] = six[40] with { Low = 97.9m };
        var first = seven[20..55].Select(q => q.Low); var second = six[20..55].Select(q => q.Low);
        Assert.Equal((first.Min(), first.Max(), first.Sum()), (second.Min(), second.Max(), second.Sum()));
        Assert.Equal(1m, Run(seven)[60]); Assert.Equal(0m, Run(six)[60]);
        var scattered = Positive(Start);
        for (int i = 21; i < 54; i++) scattered[i] = scattered[i] with { Low = i is 33 or 35 or 37 or 39 or 41 or 43 or 45 ? 90 : 98 };
        Assert.Equal(1m, Run(scattered)[60]);
        for (int i = 34; i <= 39; i++) x[i] = x[i] with { Low = 98 };
        Assert.Equal(0m, Run(x)[60]); // A sharp V, not a U.
        Assert.Null(Run(x.Select(c => c with { Volume = 0 }).ToArray())[60]);
        foreach (var group in new[] { (20, 54), (55, 59), (10, 59) })
        {
            var y = Positive(Start); for (int i = group.Item1; i <= group.Item2; i++) y[i] = y[i] with { Volume = 0 };
            Assert.Null(Run(y)[60]);
        }
        log.WriteLine("index[0..59]=null; index60=1; previous50=47500/50=950; volume1330=1,1329=0,0=null; one-touch V=0");
    }

    // This oracle scans each candidate's original bars. It does not use rank counts, ring slots or product constants.
    private static decimal? Direct(CoreCandleData[] x, int t, int start)
    {
        if (t - start < 60 || x[t].Volume == 0) return null;
        decimal Vol(int i, int j) { decimal sum = 0; for (; i <= j; i++) sum += (decimal)x[i].Volume; return sum; }
        var prior = Vol(t - 50, t - 1); if (prior == 0) return null;
        bool eligible = false;
        for (int h = 5; h <= 25; h++)
        {
            int b = t - h - 1; if (b - start - 20 + 1 < 35) break;
            var vh = Vol(b + 1, t - 1); if (vh == 0) continue;
            for (int m = 35; m <= 325; m++)
            {
                int a = b - m + 1; if (a < start + 20) break;
                // In the synthetic oracle volumes are nonnegative; stop the availability scan at its first positive bar.
                int vi = a; while (vi <= b && x[vi].Volume == 0) vi++;
                if (vi > b) continue;
                eligible = true;
                if (x[a].Close < checked(1.2m * x[a - 20].Close) || x[b].High < 0.95m * x[a].High) continue;
                int p = a; decimal max = x[a].High;
                for (int i = a + 1; i <= b; i++) { max = Math.Max(max, x[i].High); if (x[i].Low < x[p].Low) p = i; }
                decimal d = x[a].High - x[p].Low;
                if (max != x[a].High || p - a < 0.25m * (m - 1) || p - a > 0.75m * (m - 1) || d < 0.12m * max || d > 0.33m * max) continue;
                int hits = 0; for (int i = a; i <= b; i++) if (x[i].Low <= x[p].Low + 0.2m * d) hits++;
                if (hits * 5 < m) continue;
                bool handle = true; for (int i = b + 1; i < t; i++) if (x[i].High > x[b].High || x[i].Low < max - d / 2m) handle = false;
                if (handle && x[t - 1].Close < x[b].Close && vh / h < Vol(a, b) / m && x[t].Close > x[b].High && x[t].Volume >= 1.4m * (prior / 50m)) return 1m;
            }
        }
        return eligible ? 0m : null;
    }

    [Fact]
    public void BruteForceExactAcrossAllPrefixesAndReset()
    {
        var x = Enumerable.Range(0, 3).SelectMany(k => Positive(Start.AddDays(61 * k))).ToArray();
        x[72] = x[72] with { Low = -1m };
        var result = Run(x); int start = 0;
        for (int t = 0; t < x.Length; t++)
        {
            decimal? expected = null;
            if (!Raw(x[t]).IsValid() || x[t].Low <= 0) start = t + 1;
            else try { expected = Direct(x, t, start); } catch (OverflowException) { start = t + 1; }
            Assert.Equal(expected, result[t]);
            Assert.Equal(result.Take(t + 1), Run(x[..(t + 1)]));
        }
        Assert.Equal(1m, result[60]); Assert.Null(result[72]); Assert.Null(result[132]); Assert.Equal(1m, result[^1]);
        log.WriteLine($"oracle={x.Length}; full prefix cells={x.Length * (x.Length + 1) / 2}; differences=0");
    }

    [Fact]
    public void All6111CandidatesAndWarmAllocationAndTimeIncludingPreprocessing()
    {
        var core = Enumerable.Range(0, 371).Select(i => new CoreCandleData(Start.AddDays(i), 100, 100, 100, 100, 100)).ToArray();
        var bars = core.Select(Raw).ToArray(); var output = new decimal?[bars.Length]; var s = Scratch();
        var k370 = CupHandleMath.Fill(bars, 370, output, s, default);
        var k371 = CupHandleMath.Fill(bars, 371, output, s, default);
        Assert.Equal(6111, k371 - k370);
        Assert.Equal(0m, output[369]); Assert.Equal(0m, output[370]);
        Assert.Equal(Direct(core, 370, 0), output[370]);
        var expected = Positive(Start); var positive = expected.Select(Raw).ToArray();
        Assert.Equal(1, CupHandleMath.Fill(positive, positive.Length, output, s, default));
        Assert.Equal(1m, output[60]);
        CupHandleMath.Fill(bars, bars.Length, output, s, default);
        long bytes = AllocationProbe.Minimum(() => CupHandleMath.Fill(bars, bars.Length, output, s, default));
        long begin = Stopwatch.GetTimestamp(); var n = CupHandleMath.Fill(bars, bars.Length, output, s, default);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(begin);
        Assert.Equal(0, bytes);
        log.WriteLine($"bars=371; candidates={n}; lastBarCandidates={k371 - k370}; elapsedMs={elapsed.TotalMilliseconds:F4}; usPerBar={elapsed.TotalMicroseconds / 371:F4}; warmedBytes={bytes}");
    }

    [Fact]
    public void OverflowCascadeRequiresFullHistory_NotEven371BarsCanProveLatestValue()
    {
        var x = Enumerable.Range(0, 372).Select(i => new CoreCandleData(Start.AddDays(i), 100, 100, 100, 100, 100)).ToArray();
        for (int i = 0; i <= 354; i += 59) x[i] = x[i] with { Open = decimal.MaxValue, High = decimal.MaxValue, Low = decimal.MaxValue, Close = decimal.MaxValue };
        var limit = decimal.MaxValue / 1.2m;
        foreach (var v in new[] { limit - 1, limit, limit + 1, decimal.MaxValue })
        {
            var bound = Positive(Start); bound[0] = bound[0] with { Open = v, High = v, Low = v, Close = v };
            decimal? expected; try { expected = Direct(bound, 60, 0); } catch (OverflowException) { expected = null; }
            Assert.Equal(expected, Run(bound)[60]);
        }
        var raw = x.Select(Raw).ToArray(); var outp = new decimal?[raw.Length]; var scratch = Scratch();
        Assert.Equal(0, AllocationProbe.Minimum(() => CupHandleMath.Fill(raw, raw.Length, outp, scratch, default)));
        var full = Run(x); var suffix = Run(x[1..]);
        var daily = CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(x[1..], x, TimeFrame.D1);
        var fromProof = Create().Calculate(daily);
        Assert.True(fromProof.IsSuccessful, fromProof.ErrorMessage); Assert.Equal(full.Skip(1), fromProof.MainValues);
        Assert.Equal(0m, full[^1]); Assert.Null(suffix[^1]);
        int start = 0; for (int t = 0; t < x.Length; t++) { decimal? answer = null; try { answer = Direct(x, t, start); } catch (OverflowException) { start = t + 1; } Assert.Equal(answer, full[t]); }
        Assert.Null(full[60]); Assert.All(full.Skip(61).Take(60), Assert.Null);
        Assert.Equal(0m, full[121]); // After the reset at 60 the first valid bar is 61: 61 + (61 - 1).
        log.WriteLine("t371 full=0; 371-bar truncated=null; 371-bar window backed by whole history=0.");
    }

    [Fact]
    public void DailyProofFactoryScreenerBacktestAndFailureIsolation()
    {
        var x = Positive(Start); var indicator = Create(); var old = indicator.Calculate(Proof(x));
        Assert.Equal(1m, old.MainValues[^1]);
        Assert.False(indicator.Calculate(x).IsSuccessful); Assert.Empty(indicator.Values);
        Assert.False(indicator.Calculate(null!).IsSuccessful); Assert.Empty(indicator.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.Null(Run(x[..1])[0]);
        foreach (var bad in new[] { x[0].Timestamp, x[0].Timestamp.AddDays(-1) })
        { var y = (CoreCandleData[])x.Clone(); y[1] = y[1] with { Timestamp = bad }; Assert.Contains("index 1", indicator.Calculate(Proof(y)).ErrorMessage); }
        var z = (CoreCandleData[])x.Clone(); z[1] = null!; Assert.Contains("index 1", indicator.Calculate(Proof(z)).ErrorMessage);
        foreach (var change in new[] { x[1] with { Low = -1 }, x[1] with { Volume = -1 }, x[1] with { High = 1 }, x[1] with { Open = 0, Close = 0, Low = 0 } })
        { var y = (CoreCandleData[])x.Clone(); y[1] = change; Assert.Null(Run(y)[60]); }
        Assert.Equal(1m, old.MainValues[^1]);
        var req = new ScreenerIndicatorEntry { LeftHand = new() { CategoryType = ScreenerItemCategoryType.Indicator, IndicatorType = IndicatorType.CupHandle } };
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(req));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(req));
        Assert.Equal(1m, new ScreenerValueExtractor().ExtractValueNullable(req.LeftHand, Proof(x)));
        Assert.Null(new ScreenerValueExtractor().ExtractValueNullable(req.LeftHand, x));
        var raw = x.Select(Raw).ToArray(); var factory = new IndicatorFactory();
        var requests = new[] { new StrategyIndicatorRequest("cup", IndicatorType.CupHandle, null) };
        var daily = CanonicalDailyIndicatorInput<CandleData>.FromLoadedHistory(raw, raw, TimeFrame.D1);
        var results = ConditionSeriesEvaluator.PrepareIndicators(factory, daily, TimeFrame.D1, requests); Assert.Equal(1m, results.ValueAt("cup", 60));
        foreach (var frame in new[] { TimeFrame.W1, TimeFrame.MN1, TimeFrame.M5 })
        {
            Assert.False(IndicatorTimeframePolicy.CanCalculateCanonicalDaily(IndicatorType.CupHandle, true, frame));
            Assert.Throws<InvalidOperationException>(() => ConditionSeriesEvaluator.PrepareIndicators(factory, daily, frame, requests));
        }
        Assert.False(IndicatorTimeframePolicy.CanCalculateCanonicalDaily(IndicatorType.CupHandle, true, TimeFrame.D1, IndicatorTimeframe.Weekly));
        Assert.False(IndicatorTimeframePolicy.CanCalculateCanonicalDaily(IndicatorType.CupHandle, true, TimeFrame.D1, IndicatorTimeframe.Monthly));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(IndicatorType.CupHandle)!; Assert.Equal("boolean", units[Assert.Single(IndicatorOutputSeriesResolver.GetDisplayNames(IndicatorType.CupHandle))]);
        Assert.Equal("Main", IndicatorOutputSeriesResolver.Normalize(IndicatorType.CupHandle, nameof(IndicatorType.CupHandle)));
        Assert.False(IndicatorChartSuppression.IsSuppressed(IndicatorType.CupHandle, "Main"));
        Assert.False(indicator.GetDefaultSettings().IsOverlay);
        Assert.Equal(typeof(CoreCupHandleParameter), indicator.GetDefaultSettings().ParameterObject.GetType());
        log.WriteLine("Core Main[60]=1, screener=1, backtest=1; history request=0, daily minimum=61; units=boolean.");
    }

    [Fact]
    public void CancellingAfterRentalReturnsTheSameBuffer()
    {
        var x = Positive(Start); using var cancel = new CancellationTokenSource(); using var obs = new PoolWatch(cancel);
        obs.Thread = Environment.CurrentManagedThreadId;
        var exception = Assert.ThrowsAny<OperationCanceledException>(() => Create().CalculateAsync(Proof(x), new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        obs.Thread = 0;
        Assert.Equal(cancel.Token, exception.CancellationToken);
        Assert.Single(obs.Rented); Assert.Equal(obs.Rented, obs.Returned);
        log.WriteLine($"rents={obs.Rented.Count}; returns={obs.Returned.Count}; identical buffer=true");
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
