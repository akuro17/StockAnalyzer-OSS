using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Formations;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class TripleReversalTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.TripleReversal;
    private static readonly string[] Keys = ["Main", "Direction", "BullishTripleReversal", "BearishTripleReversal"];
    private static readonly decimal[] Top = [100, 94, 102, 93, 101, 93, 92];
    private static readonly decimal[] Bottom = [100, 108, 98.1m, 109, 99, 109, 110];
    private static CoreCandleData[] Bars(IEnumerable<decimal> prices) => prices.Select((p, i) =>
        new CoreCandleData(new DateTime(2024, 1, 1).AddDays(i), p, p, p, p, 0)).ToArray();
    private static CoreTripleReversalIndicator Create(PatternDirectionMode mode = PatternDirectionMode.Both) =>
        Assert.IsType<CoreTripleReversalIndicator>(IndicatorFactory.CreateStatic(Type, new CoreTripleReversalParameter { DirectionMode = mode }));
    private static decimal?[] Output(IIndicatorResult result, int t) => Keys.Select(k => result.GetSeries(k)[t]).ToArray();

    [Theory]
    [InlineData(false, PatternDirectionMode.Both, -1)]
    [InlineData(true, PatternDirectionMode.Both, 1)]
    [InlineData(false, PatternDirectionMode.BullishOnly, 0)]
    [InlineData(true, PatternDirectionMode.BearishOnly, 0)]
    public void OrderedConfirmedTupleFiresOnce(bool bottom, PatternDirectionMode mode, int side)
    {
        var seq = bottom ? Bottom.Concat([109m, 110m]) : Top.Concat([93m, 92m]);
        var r = Create(mode).Calculate(Bars(seq)); Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(Keys, r.SeriesNamesList);
        for (int t = 0; t < 6; t++) Assert.All(Output(r, t), v => Assert.Null(v));
        Assert.Equal(new decimal?[] { Math.Abs(side), side, Math.Max(side, 0), Math.Min(side, 0) }, Output(r, 6));
        Assert.All(Output(r, 7), v => Assert.Equal(0m, v)); Assert.All(Output(r, 8), v => Assert.Equal(0m, v));
        log.WriteLine($"side={side} index6=[{string.Join(",", Output(r, 6))}]");
    }

    [Theory]
    [InlineData(120, -1)]
    [InlineData(121, 0)]
    public void AgeUsesFirstSourceIndex(int age, int side)
    {
        var bars = Bars(Top.Take(6).Concat(Enumerable.Repeat(93m, age - 6)).Append(92m));
        var r = Create().Calculate(bars);
        Assert.Equal(side, r.GetSeries("Direction")[age]);
    }

    [Fact]
    public void EqualityAndMissingVersusFalse()
    {
        var exact = Create().Calculate(Bars([100m, 95m, 102m, 93m, 101m, 93m, 92m]));
        Assert.Equal(-1m, exact.GetSeries("Direction")[6]);
        foreach (var seq in new decimal[][] { [100,94,102.001m,93,101,93,92],
            [100,94,102,93,101,92,92], [100,94,102,93,101,94,93] })
            Assert.Equal(0m, Create().Calculate(Bars(seq)).MainValues[6]);
        Assert.All(Create().Calculate(Bars([100, 94, 102, 93, 93, 93, 93])).MainValues, v => Assert.Null(v));
        Assert.All(Create().Calculate(Bars(Enumerable.Repeat(100m, 400))).MainValues, v => Assert.Null(v));
    }

    [Fact]
    public void PrefixesInvalidAndOverflowKeepAllFourMasks()
    {
        var both = Bars(Top.Concat([0m]).Concat(Bottom).Concat([0m]).Concat(Top));
        foreach (var bad in new[] { both[7], both[6] with { Volume = -1 }, both[6] with { High = 2 }, both[6] with { Low = -1 } })
        {
            both[7] = bad with { Timestamp = both[6].Timestamp.AddDays(1) };
            var full = Create().Calculate(both); Assert.True(full.IsSuccessful, full.ErrorMessage);
            Assert.Equal(-1, full.GetSeries("Direction")[6]); Assert.Equal(1, full.GetSeries("Direction")[14]);
            Assert.Equal(-1, full.GetSeries("Direction")[22]);
            for (int i = 7; i < 14; i++) Assert.All(Output(full, i), v => Assert.Null(v));
            CheckPrefixes(both);
        }
        var over = Bars(new[] { 0.0000000000000000000000000001m, decimal.MaxValue }.Concat(Top)); var ov = Create().Calculate(over);
        Assert.All(Output(ov, 1), v => Assert.Null(v));
        Assert.Equal(-1, ov.GetSeries("Direction")[8]); CheckPrefixes(over);
        var direct = Bars(Top.Concat([0m, 0.0000000000000000000000000001m, decimal.MaxValue]).Concat(Bottom));
        var post = Create().Calculate(direct); Assert.Equal(-1, post.GetSeries("Direction")[6]);
        Assert.Null(post.MainValues[9]); Assert.Equal(1, post.GetSeries("Direction")[16]); CheckPrefixes(direct);
    }

    [Theory]
    [InlineData(false, 8, -1)]
    [InlineData(false, 9, -1)]
    [InlineData(false, 10, 0)]
    [InlineData(true, 8, 1)]
    [InlineData(true, 9, 1)]
    [InlineData(true, 10, 0)]
    public void MinimumLengthCountsInclusiveSourceBarsOnly(bool bottom, int minimum, int side)
    {
        decimal[] prices = bottom ? Bottom : Top;
        // Extend the first four source pivots by one flat bar each: source indices 0,2,4,6,8.
        var bars = Bars(prices.Take(4).SelectMany(p => new[] { p, p }).Concat(prices.Skip(4)));
        var parameter = new CoreTripleReversalParameter
        {
            MinTripleTopFormationBars = bottom ? 119 : minimum,
            MinTripleBottomFormationBars = bottom ? minimum : 119
        };
        var indicator = IndicatorFactory.CreateStatic(Type, parameter);
        parameter.MinTripleTopFormationBars = parameter.MinTripleBottomFormationBars = 119;
        var result = indicator.Calculate(bars);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.All(Output(result, 9), Assert.Null);
        Assert.Equal(new decimal?[] { Math.Abs(side), side, Math.Max(side, 0), Math.Min(side, 0) }, Output(result, 10));
    }

    [Fact]
    public void FormationBoundsAndLegacyWorkspaceAreIndependent()
    {
        var s = Create().GetDefaultSettings();
        var p = Assert.IsType<CoreTripleReversalParameter>(s.ParameterObject);
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        p.DirectionMode = PatternDirectionMode.BearishOnly;
        p.MinTripleTopFormationBars = 119;
        p.MinTripleBottomFormationBars = 9;
        p.Validate();
        var clone = Assert.IsType<CoreTripleReversalParameter>(p.Clone());
        clone.MinTripleTopFormationBars = 5;
        Assert.Equal((119, 9), (p.MinTripleTopFormationBars, p.MinTripleBottomFormationBars));
        Assert.Equal((5, 9), (clone.MinTripleTopFormationBars, clone.MinTripleBottomFormationBars));
        var node = JsonSerializer.SerializeToNode(s, options)!;
        var restored = Assert.IsType<CoreTripleReversalParameter>(node.Deserialize<CoreIndicatorSettings>(options)!.ParameterObject);
        Assert.Equal((119, 9), (restored.MinTripleTopFormationBars, restored.MinTripleBottomFormationBars));
        var savedParameters = node[nameof(s.ParameterObject)]!.AsObject();
        foreach (string key in new[] { nameof(p.MinTripleTopFormationBars), nameof(p.MinTripleBottomFormationBars) })
        {
            Assert.True(savedParameters.Remove(key));
            var prop = typeof(CoreTripleReversalParameter).GetProperty(key)!;
            var range = Assert.Single(prop.GetCustomAttributes(typeof(CoreParameterRangeAttribute), false).Cast<CoreParameterRangeAttribute>());
            Assert.Equal(5, range.Minimum); Assert.Equal(119, range.Maximum);
            foreach (int invalid in new[] { -1, 0, 4, 120 })
            {
                var bad = new CoreTripleReversalParameter();
                prop.SetValue(bad, invalid);
                Assert.Equal(key, Assert.Throws<ArgumentOutOfRangeException>(bad.Validate).ParamName);
            }
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CoreTripleReversalParameter>("{\"" + key + "\":5.5}"));
        }
        var legacy = Assert.IsType<CoreTripleReversalParameter>(node.Deserialize<CoreIndicatorSettings>(options)!.ParameterObject);
        Assert.Equal((5, 5, PatternDirectionMode.BearishOnly),
            (legacy.MinTripleTopFormationBars, legacy.MinTripleBottomFormationBars, legacy.DirectionMode));
    }

    private static void CheckPrefixes(CoreCandleData[] bars)
    {
        var full = Create().Calculate(bars);
        for (int n = 1; n <= bars.Length; n++)
        {
            var prefix = Create().Calculate(bars[..n]); Assert.True(prefix.IsSuccessful, prefix.ErrorMessage);
            foreach (string k in Keys) Assert.Equal(full.GetSeries(k).Take(n), prefix.GetSeries(k));
        }
    }

    [Fact]
    public void RegistrationUnitsDefaultsAndOriginal66Order()
    {
        var rows = PatternFlagIndicatorCatalog.Rows; Assert.Equal(68, rows.Count);
        Assert.Equal(IndicatorType.CupHandle, rows[67].Type);
        Assert.Equal(Type, rows[66].Type); Assert.Equal(IndicatorType.SpreadVolume, rows[65].Type);
        var before = rows.Take(66).Select(r => r.Type.ToString()).ToArray();
        Assert.Equal(66, before.Length);
        Assert.Equal("E962FD77ADFCE83CF45AFF41807F2F658DD3E594C74D8F050E7A7F23403041F1",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", before)))));
        Assert.Equal(68, rows.Select(r => r.Type).Distinct().Count());
        Assert.Contains(Type, IndicatorFactory.GetRegisteredTypesStatic());
        var s = Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(x => x.TypeEnum == Type));
        var p = Assert.IsType<CoreTripleReversalParameter>(s.ParameterObject); p.DirectionMode = PatternDirectionMode.BearishOnly;
        Assert.Equal(7, rows[66].MinBars);
        Assert.Equal(PatternFlagParameterLimits.WarmupBars, p.GetRequiredWarmupBars());
        Assert.Throws<ArgumentOutOfRangeException>(() => Create((PatternDirectionMode)999));
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        var restore = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(s, options), options)!;
        Assert.Equal(p.DirectionMode, Assert.IsType<CoreTripleReversalParameter>(restore.ParameterObject).DirectionMode);
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(new[] { "boolean", "signal", "signal", "signal" }, Keys.Select(k => units[k]));
        var condition = new ScreenerIndicatorEntry { LeftHand = new() { IndicatorType = Type, CategoryType = ScreenerItemCategoryType.Indicator } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition)); Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
    }

    [Fact]
    public void InvalidStructuresPreCancelAndHotLoop()
    {
        var ind = Create(); var b = Bars(Top);
        var prior = ind.Calculate(b); Assert.Equal(-1, prior.GetSeries("Direction")[6]);
        foreach (var bad in new CoreCandleData?[] { null, b[0], b[0] with { Timestamp = b[0].Timestamp.AddDays(-1) } })
        {
            var failure = ind.Calculate([b[0], bad!]); Assert.False(failure.IsSuccessful); Assert.Contains("index 1", failure.ErrorMessage);
            Assert.Empty(ind.BullishTripleReversal); Assert.Empty(ind.BearishTripleReversal);
        }
        Assert.False(ind.Calculate(null!).IsSuccessful); Assert.Empty(ind.Calculate([]).MainValues);
        Assert.Null(ind.Calculate([b[0]]).MainValues[0]); Assert.False(ind.CalculateSeries([1m]).IsSuccessful);
        using var stop = new CancellationTokenSource(); stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(b, new CoreExecutionContext(null, stop.Token)).GetAwaiter().GetResult(); });
        Assert.Equal(-1, prior.GetSeries("Direction")[6]);
        var raw = b.Select(x => new CandleData(x.Timestamp, x.Open, x.High, x.Low, x.Close, x.Volume)).ToArray();
        var ctx = new PatternSeriesContext(raw, raw.Length); int sum = 0;
        long bytes = AllocationProbe.Minimum(() => { for (int n = 0; n < 1000; n++) { TripleReversalMath.State s = default; for (int i = 0; i < raw.Length; i++) sum += s.Step(ctx, i, 5, 5) ?? 0; } }, () => sum = 0);
        Assert.Equal(0, bytes); Assert.Equal(-1000, sum); log.WriteLine($"7000 steps: bytes={bytes} sum={sum}");
    }
    [Fact]
    public void CancellationDuringOwnedConversionReturnsTheSamePooledArray()
    {
        var b = Bars(Top); var ind = Create();
        using var stop = new CancellationTokenSource();
        var list = new InterruptingList(b, stop, b.Length + 2);
        using var pool = new CandlePoolObserver(); pool.Start();
        var ex = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            ind.CalculateAsync(list, new CoreExecutionContext(null, stop.Token)).GetAwaiter().GetResult();
        });
        pool.Stop();
        Assert.Equal(stop.Token, ex.CancellationToken); Assert.Equal(1, pool.Rents); Assert.Equal(1, pool.Returns);
        Assert.Equal(pool.RentId, pool.ReturnId);
        log.WriteLine($"cancel: rent={pool.Rents} return={pool.Returns} same={pool.RentId == pool.ReturnId}");
        Assert.Equal(-1m, ind.Calculate(b).GetSeries("Direction")[6]);
    }

    private sealed class CandlePoolObserver : System.Diagnostics.Tracing.EventListener
    {
        private int _thread, _pool;
        public int Rents, Returns, RentId, ReturnId;
        public void Start() { _pool = System.Buffers.ArrayPool<CandleData>.Shared.GetHashCode(); _thread = Environment.CurrentManagedThreadId; }
        public void Stop() => _thread = 0;
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "System.Buffers.ArrayPoolEventSource")
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose);
        }
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (_thread == 0 || _thread != Environment.CurrentManagedThreadId || e.Payload is not { Count: >= 3 } p ||
                p[2] is not int pool || pool != _pool || p[0] is not int id) return;
            if (e.EventName == "BufferRented") { Rents++; RentId = id; }
            if (e.EventName == "BufferReturned") { Returns++; ReturnId = id; }
        }
    }

    private sealed class InterruptingList(CoreCandleData[] bars, CancellationTokenSource cancel, int stop) : IReadOnlyList<CoreCandleData>
    {
        private int _reads;
        public int Count => bars.Length;
        public CoreCandleData this[int i] { get { if (++_reads == stop) cancel.Cancel(); return bars[i]; } }
        public IEnumerator<CoreCandleData> GetEnumerator() => ((IEnumerable<CoreCandleData>)bars).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

}
