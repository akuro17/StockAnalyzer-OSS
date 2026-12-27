using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics.Tracing;
using System.Threading.Tasks;
using System.Threading;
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

public sealed class StructureConfluenceTests(ITestOutputHelper log)
{
    private static readonly IndicatorType[] Owners = [IndicatorType.MarketStructureBos, IndicatorType.MarketStructureChoch,
        IndicatorType.SmcLiquiditySweep, IndicatorType.SmcFairValueGap, IndicatorType.SmcOrderBlock];
    private static readonly DateTime Start = new(2000, 1, 1);
    private static CoreCandleData B(int i, decimal o, decimal h, decimal l, decimal c, long v = 100) => new(Start.AddMinutes(i), o, h, l, c, v);
    private static CandleData[] Raw(CoreCandleData[] bars) => bars.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();
    private static CoreCandleData[] Walk(int n, int seed)
    {
        var random = new Random(seed);
        decimal c = 390m;
        return Enumerable.Range(0, n).Select(t =>
        {
            decimal o = c + random.Next(-65, 66) / 10m;
            c = Math.Max(50m, o + (t % 52 < 27 ? 1m : -1m) * random.Next(15, 101) / 10m + random.Next(-100, 101) / 10m);
            return B(t, o, Math.Max(o, c) + random.Next(1, 81) / 10m, Math.Min(o, c) - random.Next(1, 81) / 10m, c, random.Next(2500));
        }).ToArray();
    }

    private static decimal?[][] Fill(CoreCandleData[] bars)
    {
        var input = Raw(bars);
        var state = new StructureConfluenceMath.Calculation(input, input.Length);
        var cols = Enumerable.Range(0, 4).Select(_ => new decimal?[input.Length]).ToArray();
        StructureConfluenceMath.Fill(input, input.Length, state, cols[0], cols[1], cols[2], cols[3], default);
        return cols;
    }
    private static decimal?[] Expected(decimal?[] x)
    {
        decimal? s = x[0] is decimal b && x[1] is decimal c ? Math.Sign(b + c) : null;
        decimal? i = x[3] is decimal f && x[4] is decimal o ? Math.Sign(f + o) : null;
        decimal? a = s.HasValue && i.HasValue && x[2].HasValue ? (s == i && s == x[2] ? s : 0m) : null;
        return [s, x[2], i, a];
    }
    private static void MatchOwners(CoreCandleData[] bars, decimal?[][] actual, int offset = 0)
    {
        var old = Owners.Select(k => IndicatorFactory.CreateStatic(k).Calculate(bars)).ToArray();
        foreach (var x in old) Assert.True(x.IsSuccessful, x.ErrorMessage);
        var dirs = old.Select(x => x.GetSeries("Direction")).ToArray();
        for (int t = 0; t < bars.Length; t++)
        {
            var expected = Expected(dirs.Select(d => d[t]).ToArray());
            for (int c = 0; c < 4; c++) Assert.Equal(expected[c], actual[c][offset + t]);
        }
    }

    [Fact]
    public void AllSignsNullsCancellationAndBothAgreements()
    {
        int?[] values = [null, -1, 0, 1];
        foreach (var b in values) foreach (var c in values) foreach (var l in values) foreach (var f in values) foreach (var o in values)
                        {
                            var x = StructureConfluenceMath.Combine(b, c, l, f, o);
                            Assert.Equal(Expected([b, c, l, f, o]), new decimal?[] { x.Structure, x.Liquidity, x.Imbalance, x.Agreement });
                        }
    }

    [Fact]
    public void RealFiveOwnersComparedAtEveryPrefixAndBeyondScaleSwitch()
    {
        var bars = Walk(328, 731);
        var c = bars[^1].Close;
        var future = bars.Append(B(bars.Length, c, c + 1.0000000000000000001m, c - 1m, c)).ToArray();
        var full = Fill(future);
        MatchOwners(future, full);
        for (int n = 1; n <= bars.Length; n++)
        {
            var prefix = bars[..n]; var actual = Fill(prefix);
            MatchOwners(prefix, actual);
            for (int col = 0; col < 4; col++) Assert.Equal(full[col].Take(n), actual[col]);
        }
        var both = Walk(600, 2);
        MatchOwners(both, Fill(both));
        foreach (var owner in Owners)
        {
            var directions = IndicatorFactory.CreateStatic(owner).Calculate(both).GetSeries("Direction");
            Assert.Contains<decimal?>(1m, directions); Assert.Contains<decimal?>(-1m, directions);
        }
    }

    [Theory]
    [InlineData(78, 87, -1)]
    [InlineData(102, 264, 1)]
    public void ActualAllOwnersAgreeAtDocumentedBar(int seed, int index, int direction)
    {
        var rng = new Random(seed);
        var bars = Walk(600, seed).Select((v, t) =>
        {
            if (rng.Next(7) != 0) return v;
            decimal pad = rng.Next(10, 65);
            return rng.Next(2) == 0 ? v with { High = v.High + pad } : v with { Low = Math.Max(1m, v.Low - pad) };
        }).ToArray();
        var expected = new decimal?[] { direction, 0, direction, 0, direction };
        Assert.Equal(expected, Owners.Select(k => IndicatorFactory.CreateStatic(k).Calculate(bars).GetSeries("Direction")[index]));
        var result = IndicatorFactory.CreateStatic(IndicatorType.StructureConfluence).Calculate(bars);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Same(result.GetSeries("Main"), result.GetSeries("Structure"));
        foreach (var key in new[] { "Structure", "Liquidity", "Imbalance", "Agreement" }) Assert.Equal(direction, result.GetSeries(key)[index]);
        var actual = Fill(bars); MatchOwners(bars, actual); MatchEveryOldPrefix(bars, actual);
    }

    [Theory]
    [InlineData(1000000, 70000)]
    [InlineData(800000, 87500)]
    public void LegacyLongRunAndCacheSwitchAgree(int high, int boundary)
    {
        var bars = Enumerable.Range(0, boundary + 2).Select(i =>
        {
            decimal c = high - 1000m + i % 13 * 11m;
            return B(i, c, high, high - 1500, c);
        }).ToArray();
        var a = Fill(bars); MatchOwners(bars, a);
        foreach (int n in new[] { boundary - 1, boundary, boundary + 1 })
        {
            var p = Fill(bars[..n]); MatchOwners(bars[..n], p);
            for (int k = 0; k < 4; k++) Assert.Equal(a[k].Take(n), p[k]);
        }
    }

    [Fact]
    public void AllFourRowsAreResetOnlyOnActualFaultAndRestartAtNextCandle()
    {
        const decimal tiny = .0000000000000000000000000001m;
        var bars = Enumerable.Range(0, 81).Select(t => { decimal v = t < 40 ? tiny : t == 40 ? decimal.MaxValue : 1m; return B(t, v, v, v, v, 1); }).ToArray();
        var a = Fill(bars); MatchOwners(bars[..40], a); MatchOwners(bars[41..], a, 41);
        Assert.All(a, x => Assert.Null(x[40]));
        Assert.Equal(new decimal?[] { 0, null, null, null }, a.Select(c => c[60]));
        Assert.All(a, c => Assert.Equal(0m, c[61]));
        for (int n = 1; n <= bars.Length; n++)
        {
            var p = Fill(bars[..n]);
            for (int k = 0; k < 4; k++) Assert.Equal(a[k].Take(n), p[k]);
        }
    }

    [Fact]
    public void ActualFvgFirstFailurePreservesEarlierNonzeroAndOtherOwners()
    {
        var bars = Enumerable.Range(0, 75).Select(t =>
        {
            if (t < 20) return B(t, 100, 101, 99, 100);
            if (t < 40) { decimal x = 100 + 3 * t; return B(t, x, x + 2, x - 2, x + 1); }
            decimal h = 40000000000000000000000000000m + t;
            return B(t, h - 1, h, 1000, h - 1);
        }).ToArray();
        var a = Fill(bars);
        MatchOwners(bars[..43], a); MatchEveryOldPrefix(bars, a);
        Assert.Equal(1m, a[2][40]); Assert.All(a, col => Assert.Null(col[43]));
        var at = Owners.Select(k => IndicatorFactory.CreateStatic(k).Calculate(bars[..44])).ToArray();
        Assert.Equal(new[] { true, true, true, false, true }, at.Select(o => o.IsSuccessful));
        Assert.All(a, col => Assert.Null(col[44]));
        for (int n = 1; n <= bars.Length; n++)
        {
            var p = Fill(bars[..n]);
            for (int k = 0; k < 4; k++) Assert.Equal(a[k].Take(n), p[k]);
        }
    }

    private static void MatchEveryOldPrefix(CoreCandleData[] bars, decimal?[][] actual)
    {
        int start = 0;
        for (int t = 0; t < bars.Length; t++)
        {
            var p = bars[start..(t + 1)];
            var owners = Owners.Select(k => IndicatorFactory.CreateStatic(k).Calculate(p)).ToArray();
            decimal?[] want;
            if (owners.Any(o => !o.IsSuccessful))
            {
                want = [null, null, null, null];
                start = t + 1;
            }
            else want = Expected(owners.Select(o => o.GetSeries("Direction")[^1]).ToArray());
            Assert.Equal(want, actual.Select(col => col[t]));
        }
    }

    [Theory]
    [InlineData(99999, 0)]
    [InlineData(100000, 1)]
    [InlineData(100001, 1)]
    public void RealPoolMergeAtBelowEqualAndAboveDistance(int cents, int expectedMatch)
    {
        const int length = 61;
        decimal second = cents / 100m;
        var bars = Enumerable.Range(0, length).Select(t => B(t, 970, t == 24 ? 1003 : t == 39 ? second : 971, 969, 970)).ToArray();
        bars[50] = B(50, 970, 1004, 969, 970);
        var witness = new StockAnalyzer.Core.Models.Indicators.Ohlcv.CoreLiquidityMapIndicator().Calculate(bars);
        Assert.True(witness.IsSuccessful, witness.ErrorMessage);
        Assert.Equal(expectedMatch, witness.GetSeries("EqualHigh")[42]);
        var actual = Fill(bars); MatchOwners(bars, actual); MatchEveryOldPrefix(bars, actual);
        log.WriteLine($"second={second}; distance={1003m - second}; percentEps={0.003m * second}; EqualHigh[42]={expectedMatch}; direction[50]={actual[1][50]}");
    }

    [Fact]
    public void PublicContractsCancellationAndConcurrentInstances()
    {
        const IndicatorType type = IndicatorType.StructureConfluence;
        var keys = new[] { "Structure", "Liquidity", "Imbalance", "Agreement" };
        var bars = Walk(328, 731);
        var ci = (CoreStructureConfluenceIndicator)IndicatorFactory.CreateStatic(type);
        Assert.True(ci.Calculate(bars).IsSuccessful);
        var nullInput = ci.Calculate((IReadOnlyList<CoreCandleData>)null!);
        Assert.False(nullInput.IsSuccessful);
        Assert.Equal("Candles data is null.", nullInput.ErrorMessage);
        Assert.Empty(nullInput.MainValues);
        Assert.Empty(ci.Structure);
        Assert.Empty(ci.Liquidity);
        Assert.Empty(ci.Imbalance);
        Assert.Empty(ci.Agreement);
        Assert.True(ci.Calculate(bars).IsSuccessful);
        var nullBar = ci.Calculate(new CoreCandleData[] { bars[0], null!, bars[2] });
        Assert.False(nullBar.IsSuccessful);
        Assert.Equal("Invalid candle at index 1: null or non-increasing timestamp.", nullBar.ErrorMessage);
        Assert.Empty(nullBar.MainValues);
        Assert.Empty(ci.Structure);
        Assert.Empty(ci.Liquidity);
        Assert.Empty(ci.Imbalance);
        Assert.Empty(ci.Agreement);
        log.WriteLine($"null input: {nullInput.ErrorMessage}; null element: {nullBar.ErrorMessage}; no partial publication.");
        Assert.Equal(ChannelNormalization.None, FeatureChannelNormalizationDefaults.ForIndicator(type));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal(keys, units.Keys);
        Assert.All(keys, k => Assert.Equal("signal", units[k]));
        Assert.Equal("signal", IndicatorOutputUnitCatalog.GetIndicatorUnit(units));
        Assert.Equal(ComparisonIndicatorTransformKind.Invariant, IndicatorOutputUnitCatalog.ClassifyForComparison(type, "Main", false));
        Assert.Equal(keys, ci.GetDefaultSettings().SeriesColors.Select(x => x.Name));
        Assert.Equal(-1m, ci.GetDefaultSettings().MinValue);
        Assert.Equal(1m, ci.GetDefaultSettings().MaxValue);
        var rule = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = type } };
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(type));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(rule));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(rule));
        Assert.False(IndicatorTimeframePolicy.RequiresCanonicalDaily(type));
        Assert.Empty(ci.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.Empty(ci.Liquidity); Assert.Empty(ci.Imbalance); Assert.Empty(ci.Agreement);
        Assert.All(ci.Calculate(bars[..1]).MainValues, v => Assert.Null(v));
        foreach (var b in new[] { new[] { bars[0], bars[0] }, new[] { bars[1], bars[0] } })
        {
            var bad = ci.Calculate(b); Assert.False(bad.IsSuccessful); Assert.Contains("index 1", bad.ErrorMessage); Assert.Empty(ci.Structure);
        }
        var original = ci.Calculate(bars);
        Assert.True(original.IsSuccessful);
        using var cancel = new CancellationTokenSource();
        using var pool = new PoolWatch(cancel);
        pool.Thread = Environment.CurrentManagedThreadId;
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => ci.CalculateAsync(bars, new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        pool.Thread = 0;
        Assert.Equal(cancel.Token, ex.CancellationToken); Assert.Single(pool.Rented); Assert.Equal(pool.Rented, pool.Returned);
        Assert.True(ci.Calculate(bars).IsSuccessful);
        var concurrent = Enumerable.Range(0, 2).Select(_ => Task.Run(() => IndicatorFactory.CreateStatic(type).Calculate(bars))).ToArray();
        Task.WaitAll(concurrent);
        foreach (var job in concurrent) foreach (var key in keys) Assert.Equal(original.GetSeries(key), job.Result.GetSeries(key));
        log.WriteLine($"pool rent={pool.Rented.Count} return={pool.Returned.Count} same=true; retry and independent instances diff=0");
    }

    [Fact]
    public void RepeatedInvalidBarsClearAllHistoriesButZeroVolumeIsValid()
    {
        var b = Walk(122, 731);
        b[40] = b[40] with { Low = -1m };
        b[41] = b[41] with { Volume = -1 };
        b[81] = b[81] with { High = b[81].Low - 1 };
        b[82] = b[82] with { Volume = 0 };
        var a = Fill(b);
        foreach (var i in new[] { 40, 41, 81 }) Assert.All(a, c => Assert.Null(c[i]));
        MatchOwners(b[..40], a); MatchOwners(b[42..81], a, 42); MatchOwners(b[82..], a, 82);
    }

    [Fact]
    public void RealConfluenceContextRetainsTheOldestObWindowAcrossResets()
    {
        var original = Walk(163, 2);
        foreach (int t in new[] { 47, 117 }) original[t] = original[t] with { High = original[t].High + 0.0000000000000000001m };
        var bars = Raw(original);
        var cursor = new StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc.SmcAnalysisEngine.ConfluenceDirections(bars, bars.Length);
        int matches = 0;
        foreach (var (start, stop) in new[] { (0, 80), (81, 163) })
        {
            cursor.Reset(start);
            for (int t = start; t < stop; t++)
            {
                cursor.Context.AppendValidBar();
                var old = new PatternSeriesContext(bars[start..(t + 1)], t - start + 1);
                foreach (int offset in new[] { 1, 2, 4, 21 })
                {
                    int end = t - start - offset;
                    bool available = PatternMath.TryAtrCtx(old, end, 14, out decimal oldAtr, out decimal oldBody);
                    Assert.Equal(available, PatternMath.TryAtrCtx(cursor.Context, end, 14, out decimal atr, out decimal body));
                    Assert.Equal(decimal.GetBits(oldAtr), decimal.GetBits(atr));
                    Assert.Equal(decimal.GetBits(oldBody), decimal.GetBits(body));
                    if (available && offset == 21) matches++;
                }
            }
        }
        Assert.True(matches > 80);
        log.WriteLine($"Oldest OB ATR end=t-21; usable 4-word matches={matches}; lags 1/2/4/21, including scale-19 and interval restart.");
        original[80] = original[80] with { Volume = -1 };
        var actual = Fill(original); MatchOwners(original[..80], actual); MatchOwners(original[81..], actual, 81);
    }

    [Fact]
    public void StreamingTimelineSharesBatchTiePersistenceAndInvalidationRules()
    {
        var x = new PatternEventTimeline<int>(12);
        x.Reserve(8);
        var now = new int[12];
        for (int t = 0; t < 12; t++)
        {
            if (t == 1) { Assert.True(x.TryFire(1, 1, t, 5, 2m, t, out _)); Assert.False(x.TryFire(1, -1, t, 0, null, t, out _)); }
            if (t == 3) { x.TryFire(2, -1, t, 5, 3m, t, out _); x.TryFire(3, 1, t, 2, 3m, t, out _); }
            if (t == 4) x.InvalidateFrom(2, t);
            if (t == 7) x.InvalidateFrom(1, t + 1);
            now[t] = x.DirectionAt(t, true, true);
        }
        Assert.Equal(x.Resolve().Select(r => r.Direction), now);
        Assert.Equal(1, now[3]); Assert.Equal(-1, now[4]); Assert.Equal(0, now[8]);
        x.Reset(); Assert.Equal(0, x.DirectionAt(1, true, true));
    }

    [Fact]
    public void NormalLoopAllocatesNothingFaultPathMeasuredSeparately()
    {
        var bars = Raw(Walk(400, 731));
        var calc = new StructureConfluenceMath.Calculation(bars, bars.Length);
        var a = new decimal?[bars.Length]; var b = new decimal?[bars.Length]; var c = new decimal?[bars.Length]; var d = new decimal?[bars.Length];
        void Run() => StructureConfluenceMath.Fill(bars, bars.Length, calc, a, b, c, d, default);
        Run(); Run();
        long before = GC.GetAllocatedBytesForCurrentThread(); Run();
        long normal = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, normal);
        for (int t = 0; t < bars.Length; t++)
        {
            decimal v = t < 40 ? .0000000000000000000000000001m : t == 40 ? decimal.MaxValue : 1m;
            bars[t] = new CandleData(Start.AddMinutes(t), v, v, v, v, 1);
        }
        Run(); before = GC.GetAllocatedBytesForCurrentThread(); Run();
        long fault = GC.GetAllocatedBytesForCurrentThread() - before;
        log.WriteLine($"normal={normal} B; fault={fault} B (exception included)");
        Assert.Null(a[40]); Assert.Equal(0m, a[61]);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => StructureConfluenceMath.Fill(bars, bars.Length, calc, a, b, c, d, cancel.Token));
        Run(); Assert.Equal(0m, d[61]);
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
