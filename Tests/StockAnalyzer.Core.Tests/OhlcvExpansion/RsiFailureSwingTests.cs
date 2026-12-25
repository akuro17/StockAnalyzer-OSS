using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class RsiFailureSwingTests(ITestOutputHelper log)
{
    private static CoreRsiFailureSwingIndicator Create(PatternDirectionMode mode = PatternDirectionMode.Both)
        => Assert.IsType<CoreRsiFailureSwingIndicator>(IndicatorFactory.CreateStatic(IndicatorType.RsiFailureSwing,
            new CoreRsiFailureSwingParameter { DirectionMode = mode }));

    private static CoreRsiIndicator Rsi()
        => Assert.IsType<CoreRsiIndicator>(IndicatorFactory.CreateStatic(IndicatorType.RSI,
            new CoreRsiParameter { Period = 14 }));

    private static CoreCandleData Bar(int t, decimal close)
        => new(new DateTime(2020, 1, 1).AddDays(t), close, close, close, close, 0);

    private static CoreCandleData[] Bars(IEnumerable<decimal> close) => close.Select((c, t) => Bar(t, c)).ToArray();

    private static decimal[] FirstSwing(int side = 1)
    {
        decimal price = 100m;
        var result = new List<decimal> { price };
        foreach (decimal step in Enumerable.Repeat(1m, 14).Concat(new[] { -7m, 2m, -7m }))
        {
            price += side * step;
            result.Add(price);
        }
        return result.ToArray();
    }

    private static string Text(IEnumerable<decimal?> values) =>
        string.Join(",", values.Select(x => x?.ToString(CultureInfo.InvariantCulture) ?? "null"));

    private static (bool Bullish, bool Bearish)[] Events(decimal?[] values)
    {
        RsiFailureSwingMath.State state = default;
        return values.Select((r, t) => state.Advance(r, t)).ToArray();
    }

    [Fact]
    public void StrictThresholdEqualityAndRestartApplyOnBothSides()
    {
        decimal?[][] cases =
        [
            [75m, 60m, 68m, 60m, 59m],
            [70m, 60m, 68m, 59m],
            [75m, 60m, 72m, 59m],
            [75m, 60m, 70m, 59m],
            [75m, 60m, 68m, 70m, 59m],
            [75m, 75m, 60m, 60m, 68m, 68m, 60m, 59m],
            [75m, 60m, 68m, null, 59m],
            [75m, 60m, 72m, 60m, 68m, 59m],
            [75m, 60m, 68m, 72m, 60m, 68m, 59m],
            [75m, 60m, 68m, 59m, 58m]
        ];
        int[] expected = [4, -1, -1, -1, -1, 7, -1, 5, 6, 3];
        for (int i = 0; i < cases.Length; i++)
        {
            var top = Events(cases[i]);
            var bottom = Events(cases[i].Select(r => 100m - r).ToArray());
            for (int t = 0; t < top.Length; t++)
            {
                Assert.Equal((false, t == expected[i]), top[t]);
                Assert.Equal((t == expected[i], false), bottom[t]);
            }
            log.WriteLine($"RSI=[{Text(cases[i])}] bearish={expected[i]} mirrored bullish={expected[i]}");
        }
    }

    [Fact]
    public void ExpiryIsInclusiveAndHigherAUpdatesTheOrigin()
    {
        decimal?[] at50 = new decimal?[51];
        at50[0] = 75; at50[1] = 60;
        Array.Fill(at50, 68m, 2, 48);
        at50[50] = 59;
        decimal?[] at51 = new decimal?[52];
        at50.CopyTo(at51, 0);
        at51[50] = 68; at51[51] = 59;
        Assert.True(Events(at50)[50].Bearish);
        Assert.False(Events(at51)[51].Bearish);
        Assert.True(Events(at50.Select(r => 100m - r).ToArray())[50].Bullish);
        Assert.False(Events(at51.Select(r => 100m - r).ToArray())[51].Bullish);

        decimal?[] reset = Enumerable.Repeat<decimal?>(75m, 52).ToArray();
        reset[50] = 76; reset[51] = 60;
        Assert.True(Events(reset.Concat(new decimal?[] { 68, 59 }).ToArray())[^1].Bearish);
        // Equal A does not renew the timer.
        reset[50] = 75; reset[51] = 60;
        Assert.False(Events(reset.Concat(new decimal?[] { 68, 59 }).ToArray())[^1].Bearish);

        decimal?[] rearm = at51[..51].Concat(new decimal?[] { 76, 60, 68, 59 }).ToArray();
        Assert.True(Events(rearm)[^1].Bearish);
        log.WriteLine("age50=1 age51=0; strict higher A resets age; same A does not; expiry reevaluates current bar");
    }

    [Fact]
    public void OppositeMachinesRunIndependently()
    {
        // The bearish peak starts before the bullish candidate; the bearish
        // break may occur while the bullish trough is still being refined.
        var output = Events([75m, 25m, 40m, 20m, 35m, 32m, 45m]);
        Assert.True(output[3].Bearish);
        Assert.True(output[6].Bullish);
    }

    [Theory]
    [InlineData(1, PatternDirectionMode.Both, -1)]
    [InlineData(-1, PatternDirectionMode.Both, 1)]
    [InlineData(1, PatternDirectionMode.BullishOnly, 0)]
    [InlineData(-1, PatternDirectionMode.BearishOnly, 0)]
    [InlineData(1, PatternDirectionMode.BearishOnly, -1)]
    [InlineData(-1, PatternDirectionMode.BullishOnly, 1)]
    public void FactoryPriceWitnessFirstEligibleBarAndDirection(int side, PatternDirectionMode mode, int sign)
    {
        var bars = Bars(FirstSwing(side));
        var result = Create(mode).Calculate(bars);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        foreach (string key in result.SeriesNamesList)
            Assert.All(result.GetSeries(key).Take(17), x => Assert.Null(x));
        Assert.Equal(sign == 0 ? 0m : 1m, result.MainValues[17]);
        Assert.Equal((decimal)sign, result.GetSeries("Direction")[17]);
        Assert.Equal(sign == 1 ? 1m : 0m, result.GetSeries("BullishRsiFailureSwing")[17]);
        Assert.Equal(sign == -1 ? -1m : 0m, result.GetSeries("BearishRsiFailureSwing")[17]);
        log.WriteLine($"input={Text(bars.Select(b => (decimal?)b.Close))}; RSI={Text(Rsi().Calculate(bars).MainValues)}; direction={sign}; mode={mode}");
    }

    [Fact]
    public void EveryPrefixAndRetainedResultAreExact()
    {
        var input = FirstSwing().Concat(FirstSwing(-1)).Concat(FirstSwing())
            .Concat(Enumerable.Repeat(100m, 24)).Concat(FirstSwing(-1)).ToArray();
        var bars = Bars(input);
        var owner = Rsi();
        var originalRsi = owner.Calculate(bars).MainValues.ToArray();
        CoreRsiIndicator.WilderState wilder = default;
        for (int t = 1; t < bars.Length; t++)
            Assert.Equal(originalRsi[t], owner.AdvanceWilder(ref wilder, bars[t].Close - bars[t - 1].Close));

        var indicator = Create();
        var full = indicator.Calculate(bars);
        Assert.True(full.IsSuccessful, full.ErrorMessage);
        var snapshot = full.SeriesNamesList.ToDictionary(k => k, k => full.GetSeries(k).ToArray());
        Assert.Contains(1m, full.MainValues);
        Assert.Equal(new[] { "Main", "Direction", "BullishRsiFailureSwing", "BearishRsiFailureSwing" }, full.SeriesNamesList);
        for (int n = 1; n <= bars.Length; n++)
        {
            var part = indicator.Calculate(bars[..n]);
            Assert.True(part.IsSuccessful, part.ErrorMessage);
            foreach (var pair in snapshot) Assert.Equal(pair.Value.Take(n), part.GetSeries(pair.Key));
        }
        foreach (var pair in snapshot) Assert.Equal(pair.Value, full.GetSeries(pair.Key));
        Assert.Empty(indicator.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.False(indicator.Calculate(null!).IsSuccessful);
        log.WriteLine("P09_CLOSE=" + Text(input.Select(x => (decimal?)x)));
        log.WriteLine("P09_RSI=" + Text(originalRsi));
        foreach (var pair in snapshot) log.WriteLine("P09_" + pair.Key + "=" + Text(pair.Value));
    }

    [Fact]
    public void FlatSeedIsNeutralAndInvalidCandlesStartANewSegment()
    {
        var flat = Bars(Enumerable.Repeat(100m, 20));
        Assert.Equal(50m, Rsi().Calculate(flat).MainValues[14]);
        var flatResult = Create().Calculate(flat);
        foreach (string key in flatResult.SeriesNamesList)
        {
            Assert.All(flatResult.GetSeries(key).Take(17), x => Assert.Null(x));
            Assert.All(flatResult.GetSeries(key).Skip(17), x => Assert.Equal(0m, x));
        }

        var original = Bars(FirstSwing().Take(17).Append(100m).Concat(FirstSwing(-1)));
        foreach (var invalid in new[] { original[17] with { High = 99 }, original[17] with { Low = 0 },
                     Bar(17, -1), original[17] with { Volume = -1 } })
        {
            var sample = (CoreCandleData[])original.Clone();
            sample[17] = invalid;
            var actual = Create().Calculate(sample);
            var suffix = Create().Calculate(sample[18..]);
            Assert.True(actual.IsSuccessful, actual.ErrorMessage);
            foreach (string key in actual.SeriesNamesList)
            {
                Assert.Null(actual.GetSeries(key)[17]);
                Assert.Equal(suffix.GetSeries(key), actual.GetSeries(key).Skip(18));
            }
            Assert.Equal(1m, actual.GetSeries("BullishRsiFailureSwing")[35]);
        }
    }

    [Fact]
    public void StructuralErrorsAreRejectedBeforeAnyPublication()
    {
        var candles = Bars(FirstSwing().Append(100m));
        foreach (var invalid in new[] { candles[17], candles[18] with { Timestamp = candles[17].Timestamp.AddTicks(-1) }, null })
        {
            var sample = (CoreCandleData[])candles.Clone();
            sample[18] = invalid!;
            var actual = Create().Calculate(sample);
            Assert.False(actual.IsSuccessful);
            Assert.Contains("index 18", actual.ErrorMessage);
            Assert.Empty(actual.SeriesNamesList);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OverflowKeepsTheEarlierPrefixAndResetsBothMachines(bool seedOverflow)
    {
        decimal[] overflowing = seedOverflow
            ? [1m, decimal.MaxValue, 1m, decimal.MaxValue]
            : Enumerable.Repeat(100m, 14).Concat(new[] { 101m, 102m, decimal.MaxValue, 1m, decimal.MaxValue }).ToArray();
        var bars = Bars(FirstSwing().Concat(new[] { -1m }).Concat(overflowing).Concat(FirstSwing(-1)));
        int bad = FirstSwing().Length + overflowing.Length;
        int next = bad + 1;
        var indicator = Create();
        var prefix = indicator.Calculate(bars[..bad]);
        var full = indicator.Calculate(bars);
        Assert.True(full.IsSuccessful, full.ErrorMessage);
        var suffix = indicator.Calculate(bars[next..]);
        Assert.Equal(1m, prefix.MainValues[17]);
        foreach (string key in full.SeriesNamesList)
        {
            Assert.Equal(prefix.GetSeries(key), full.GetSeries(key).Take(bad));
            Assert.Null(full.GetSeries(key)[bad]);
            Assert.All(full.GetSeries(key).Skip(next).Take(17), x => Assert.Null(x));
            Assert.Equal(suffix.GetSeries(key), full.GetSeries(key).Skip(next));
            for (int n = bad; n <= bars.Length; n++)
                Assert.Equal(full.GetSeries(key).Take(n), indicator.Calculate(bars[..n]).GetSeries(key));
        }
        Assert.Equal(1m, full.GetSeries("BullishRsiFailureSwing")[next + 17]);
        log.WriteLine($"overflow={(seedOverflow ? "seed" : "update")}; bad index={bad}; prior event={prefix.MainValues[17]}; next event={next+17}; prefix and full suffix exact");
        log.WriteLine("overflow input=" + Text(bars.Select(b => (decimal?)b.Close)));
        log.WriteLine("Main=" + Text(full.MainValues));
    }

    [Fact]
    public void LegacyFactoryFingerprintAndWholeFailureRemainUnchanged()
    {
        var owner = Rsi();
        decimal?[] series = Enumerable.Range(0, 41).Select(i => (decimal?)(101 + i * 17 % 13)).ToArray();
        series[21] = null;
        var result = owner.CalculateSeries(series);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        string raw = Text(result.MainValues);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        Assert.Equal("6C7842B0CE7B9690D3A228881F66474F31C1803588F67394294C0159459ED3A4", hash);
        Assert.Equal(41, owner.BullishSignals.Count);
        Assert.Equal(41, owner.BearishSignals.Count);
        Assert.All(owner.BullishSignals, Assert.Null);
        Assert.All(owner.BearishSignals, Assert.Null);
        var prices = FirstSwing();
        owner.Calculate(Bars(prices));
        Assert.Equal(1m, owner.BearishSignals[15]);
        Assert.All(owner.BearishSignals.Where((_, i) => i != 15), Assert.Null);
        Assert.All(owner.BullishSignals, Assert.Null);
        decimal?[] extreme = Enumerable.Repeat<decimal?>(100m, 14)
            .Concat(new decimal?[] { 101m, 102m, decimal.MaxValue, 1m, decimal.MaxValue }).ToArray();
        Assert.Equal(100m, owner.CalculateSeries(extreme[..17]).MainValues[^1]);
        Assert.Equal(48.148148148148148148148148117m, owner.CalculateSeries(extreme[..18]).MainValues[^1]);
        var oldFailure = owner.CalculateSeries(extreme);
        Assert.False(oldFailure.IsSuccessful);
        Assert.Empty(oldFailure.MainValues);
        Assert.Equal("Series calculation error: Value was either too large or too small for a Decimal.", oldFailure.ErrorMessage);
        log.WriteLine("legacy 41 points=" + raw + "; SHA256=" + hash);
        log.WriteLine("legacy 17=100; 18=48.148148148148148148148148117; 19=" + oldFailure.ErrorMessage);
    }

    [Fact]
    public void WarmedWilderAndFsmPerBarLoopDoesNotAllocate()
    {
        var owner = Rsi();
        decimal[] changes = Enumerable.Repeat(1m, 14).Concat(new[] { -7m, 2m, -7m }).ToArray();

        // Measure only the warmed inner value-type step, not result/factory setup.
        int Inner()
        {
            CoreRsiIndicator.WilderState wilder = default;
            RsiFailureSwingMath.State swing = default;
            int events = 0;
            for (int t = 0; t < changes.Length; t++)
                if (swing.Advance(owner.AdvanceWilder(ref wilder, changes[t]), t).Bearish) events++;
            return events;
        }
        Assert.Equal(1, Inner());
        for (int i = 0; i < 100; i++) Inner();
        int count = 0;
        long bytes = AllocationProbe.Minimum(() =>
        {
            for (int i = 0; i < 1000; i++) count += Inner();
        }, () => count = 0);
        Assert.Equal(1000, count);
        Assert.Equal(0L, bytes);
        log.WriteLine($"RSI+FSM 17000 steps per window (AllocationProbe.Minimum, max {AllocationProbe.Samples} windows); events={count}; minimum allocated={bytes} B");
    }

    [Fact]
    public void CancellationReturnsTheRentedCandleArrayAndRetrySucceeds()
    {
        var indicator = Create();
        var bars = Bars(FirstSwing());
        using var pre = new CancellationTokenSource();
        pre.Cancel();
        var ex = Assert.ThrowsAny<OperationCanceledException>(() =>
            indicator.CalculateAsync(bars, new CoreExecutionContext(null, pre.Token)).GetAwaiter().GetResult());
        Assert.Equal(pre.Token, ex.CancellationToken);

        using var mid = new CancellationTokenSource();
        using var listener = new PoolListener(mid);
        listener.Start();
        ex = Assert.ThrowsAny<OperationCanceledException>(() =>
            indicator.CalculateAsync(bars, new CoreExecutionContext(null, mid.Token)).GetAwaiter().GetResult());
        listener.Stop();
        Assert.Equal(mid.Token, ex.CancellationToken);
        Assert.Equal(1, listener.Rents);
        Assert.Equal(1, listener.Returns);
        Assert.Equal(listener.RentedId, listener.ReturnedId);
        Assert.Equal(1m, indicator.Calculate(bars).MainValues[^1]);
        log.WriteLine($"Candle array rent/return={listener.Rents}/{listener.Returns}, same buffer={listener.RentedId==listener.ReturnedId}");
    }

    private sealed class PoolListener(CancellationTokenSource cancel) : System.Diagnostics.Tracing.EventListener
    {
        private int _thread, _pool;
        public int Rents, Returns, RentedId, ReturnedId;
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
            if (e.EventName == "BufferRented") { Rents++; RentedId = id; cancel.Cancel(); }
            if (e.EventName == "BufferReturned") { Returns++; ReturnedId = id; }
        }
    }

    [Fact]
    public void FactoryUnitsHistoryAndWorkspaceRegistration()
    {
        var type = IndicatorType.RsiFailureSwing;
        Assert.Contains(type, IndicatorFactory.GetRegisteredTypesStatic());
        // Pre-P23 catalog at 0dae67640: UTF-8 type names in declaration order, separated by LF.
        Assert.Equal("502E490E5D201D4BE52C869A9268B08D4B6101084BD4B97B1E99E119923D5895",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",
                PatternFlagIndicatorCatalog.Rows.Take(65).Select(row => row.Type.ToString()))))));
        Assert.Equal(18, PatternFlagIndicatorCatalog.Get(type).MinBars);
        var settings = Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum == type));
        Assert.False(settings.IsOverlay);
        var p = Assert.IsType<CoreRsiFailureSwingParameter>(settings.ParameterObject);
        Assert.Equal(PatternDirectionMode.Both, p.DirectionMode);
        Assert.Equal(PatternFlagParameterLimits.WarmupBars, p.GetRequiredWarmupBars());
        p.DirectionMode = PatternDirectionMode.BearishOnly;
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        var restored = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        Assert.Equal(type, restored.TypeEnum);
        Assert.Equal(PatternDirectionMode.BearishOnly, Assert.IsType<CoreRsiFailureSwingParameter>(restored.ParameterObject).DirectionMode);
        Assert.Throws<ArgumentOutOfRangeException>(() => Create((PatternDirectionMode)999));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal("boolean", units["Main"]);
        foreach (string key in new[] { "Direction", "BullishRsiFailureSwing", "BearishRsiFailureSwing" })
            Assert.Equal("signal", units[key]);
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, "Main"));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, "Direction"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(type, "BullishRsiFailureSwing"));
        var config = new ScreenerIndicatorSideConfig { IndicatorType = type };
        var condition = new ScreenerIndicatorEntry { LeftHand = config };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
        Assert.Equal(1m, new ScreenerValueExtractor().ExtractValueNullable(config, Bars(FirstSwing())));
    }
}
