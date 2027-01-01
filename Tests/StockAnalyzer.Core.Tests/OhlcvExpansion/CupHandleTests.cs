using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

#pragma warning disable CS0618 // Deliberately testing de-registered CoreCupHandleIndicator math directly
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
    private static CoreCupHandleIndicator Create(CoreCupHandleParameter? parameter = null)
    {
        var indicator = new CoreCupHandleIndicator();
        if (parameter is not null) indicator.Configure(parameter);
        return indicator;
    }
    private static IReadOnlyList<CoreCandleData> Proof(CoreCandleData[] x, TimeFrame frame = TimeFrame.D1)
        => FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(x, x, typeof(CupHandleTests), "TEST", frame, null);
    private static IReadOnlyList<decimal?> Run(CoreCandleData[] x, CoreCupHandleParameter? parameter = null)
    {
        var result = Create(parameter).Calculate(x); Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Equal(new[] { "Main" }, result.SeriesNamesList);
        return result.MainValues;
    }

    private static CoreCandleData[] PositiveWithLengths(DateTime first, int cupLen, int handleLen, int leadingFlatBars = 0, long cupVol = 1000, long handleVol = 500)
    {
        CoreCandleData Bar(int i, decimal c, decimal h, decimal l, long v) => new(first.AddDays(i), c, h, l, c, v);
        int leftRim = leadingFlatBars;
        int rightRim = leadingFlatBars + cupLen - 1;
        int breakout = leadingFlatBars + cupLen + handleLen;
        int bottomStart = leftRim + cupLen / 2 - (cupLen + 4) / 10;
        int bottomEnd = bottomStart + (cupLen + 4) / 5;
        return Enumerable.Range(0, breakout + 1).Select(i =>
        {
            if (i < leadingFlatBars) return Bar(i, 100, 100, 100, cupVol);
            if (i == leftRim) return Bar(i, 120, 125, 119, cupVol);
            if (i == rightRim) return Bar(i, 122, 124, 120, cupVol);
            if (i > rightRim && i < breakout) return Bar(i, 115, 123, 110, handleVol);
            if (i == breakout) return Bar(i, 126, 127, 125, cupVol);
            return Bar(i, 100, 110, i >= bottomStart && i <= bottomEnd ? 90 : 98, cupVol);
        }).ToArray();
    }

    [Fact]
    public void PureFormationShapeAndVolumeFilterRules()
    {
        var x = Positive(Start); var result = Run(x);
        Assert.All(result.Take(20), Assert.Null);
        Assert.All(result.Skip(20).Take(40), v => Assert.Equal(0m, v));
        Assert.Equal(1m, result[60]);
        foreach (var (index, bar, expected) in new (int, CoreCandleData, decimal?)[]
        {
            (60,x[60] with {Volume=0},1m), (60,x[60] with {Volume=1},1m),
            (60,x[60] with {Close=124,Low=124},0m),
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

        // Test (d): All zero-volume bars (indices) auto-bypass under default RequireVolumeConfirmation = true and when false.
        var indexBars = Positive(Start).Select(c => c with { Volume = 0 }).ToArray();
        Assert.Equal(1m, Run(indexBars)[60]);
        Assert.Equal(1m, Run(indexBars, new CoreCupHandleParameter { RequireVolumeConfirmation = false })[60]);

        // Test (f): One-sided zero volume returns 0m (ineligible, never null or 1m) when RequireVolumeConfirmation = true, and 1m when false.
        foreach (var range in new[] { (20, 54), (55, 59) })
        {
            var oneSided = Positive(Start);
            for (int i = range.Item1; i <= range.Item2; i++) oneSided[i] = oneSided[i] with { Volume = 0 };
            Assert.Equal(0m, Run(oneSided, new CoreCupHandleParameter { RequireVolumeConfirmation = true })[60]);
            Assert.Equal(1m, Run(oneSided, new CoreCupHandleParameter { RequireVolumeConfirmation = false })[60]);
        }
        log.WriteLine("index[0..19]=null; index60=1 (pure formation + index bypass + one-sided zero=0m)");
    }

    // This oracle scans each candidate's original bars. It does not use rank counts, ring slots or product constants.
    private static decimal? Direct(CoreCandleData[] x, int t, int start,
        int minCup = CoreCupHandleParameter.DefaultCup, int minHandle = CoreCupHandleParameter.DefaultHandle,
        bool requireVolume = CoreCupHandleParameter.DefaultRequireVolumeConfirmation,
        decimal maxHandleVolumePercent = CoreCupHandleParameter.DefaultHandleVolumePercent)
    {
        int minSpan = Math.Max(minCup, minHandle + 1) + minHandle;
        if (t - start < minSpan) return null;
        decimal Vol(int i, int j) { decimal sum = 0; for (; i <= j; i++) sum += (decimal)x[i].Volume; return sum; }
        decimal volumeFactor = maxHandleVolumePercent / 100m;
        bool eligible = false;
        for (int h = minHandle; h <= 25; h++)
        {
            int b = t - h - 1;
            int cupStart = Math.Max(minCup, h + 1);
            if (b - start + 1 < cupStart) break;
            var vh = Vol(b + 1, t - 1);
            for (int m = cupStart; m <= 325; m++)
            {
                int a = b - m + 1; if (a < start) break;
                eligible = true;
                var vc = Vol(a, b);
                if (requireVolume)
                {
                    bool zeroBoth = vc == 0m && vh == 0m;
                    if (!zeroBoth && (vc <= 0m || vh <= 0m || vh / h >= (vc / m) * volumeFactor)) continue;
                }
                if (x[b].High < 0.95m * x[a].High) continue;
                int p = a; decimal max = x[a].High;
                for (int i = a + 1; i <= b; i++) { max = Math.Max(max, x[i].High); if (x[i].Low < x[p].Low) p = i; }
                decimal d = x[a].High - x[p].Low;
                if (max != x[a].High || p - a < 0.25m * (m - 1) || p - a > 0.75m * (m - 1) || d < 0.12m * max || d > 0.33m * max) continue;
                int hits = 0; for (int i = a; i <= b; i++) if (x[i].Low <= x[p].Low + 0.2m * d) hits++;
                if (hits * 5 < m) continue;
                bool handle = true; for (int i = b + 1; i < t; i++) if (x[i].High > x[b].High || x[i].Low < max - d / 2m) handle = false;
                if (handle && x[t - 1].Close < x[b].Close && x[t].Close > x[b].High) return 1m;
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
            else expected = Direct(x, t, start);
            Assert.Equal(expected, result[t]);
            Assert.Equal(result.Take(t + 1), Run(x[..(t + 1)]));
        }
        Assert.Equal(1m, result[60]); Assert.Null(result[72]); Assert.Null(result[92]); Assert.Equal(1m, result[^1]);
        log.WriteLine($"oracle={x.Length}; full prefix cells={x.Length * (x.Length + 1) / 2}; differences=0");
    }

    [Fact]
    public void All6465CandidatesAndWarmAllocationAndTimeIncludingPreprocessing()
    {
        var core = Enumerable.Range(0, 351).Select(i => new CoreCandleData(Start.AddDays(i), 100, 100, 100, 100, 100)).ToArray();
        var bars = core.Select(Raw).ToArray(); var output = new decimal?[bars.Length]; var s = Scratch();
        var k350 = CupHandleMath.Fill(bars, 350, output, s, default);
        var k351 = CupHandleMath.Fill(bars, 351, output, s, default);
        Assert.Equal(6465, k351 - k350);
        Assert.Equal(0m, output[349]); Assert.Equal(0m, output[350]);
        Assert.Equal(Direct(core, 350, 0), output[350]);
        var expected = Positive(Start); var positive = expected.Select(Raw).ToArray();
        CupHandleMath.Fill(positive, positive.Length, output, s, default);
        Assert.Equal(1m, output[60]);
        CupHandleMath.Fill(bars, bars.Length, output, s, default);
        long bytes = AllocationProbe.Minimum(() => CupHandleMath.Fill(bars, bars.Length, output, s, default));
        long begin = Stopwatch.GetTimestamp(); var n = CupHandleMath.Fill(bars, bars.Length, output, s, default);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(begin);
        Assert.Equal(0, bytes);
        log.WriteLine($"bars=351; candidates={n}; lastBarCandidates={k351 - k350}; elapsedMs={elapsed.TotalMilliseconds:F4}; usPerBar={elapsed.TotalMicroseconds / 351:F4}; warmedBytes={bytes}");
    }

    [Fact]
    public void FullHistoryTruncationSensitivity_NotEven350BarsCanProveLatestValue()
    {
        var x = PositiveWithLengths(Start, cupLen: 325, handleLen: 25);
        Assert.Equal(351, x.Length);
        var full = Run(x);
        var suffix = Run(x[1..]);
        Assert.Equal(1m, full[^1]);
        Assert.Equal(0m, suffix[^1]);
        foreach (var frame in new[] { TimeFrame.D1, TimeFrame.W1 })
        {
            var proof = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(x[1..], x, this, "TEST", frame, null);
            var fromProof = Create().Calculate(proof);
            Assert.True(fromProof.IsSuccessful, fromProof.ErrorMessage);
            Assert.Equal(full.Skip(1), fromProof.MainValues);
        }
        log.WriteLine("t350 full=1; 350-bar truncated=0; 350-bar window backed by whole history=1 on D1 and W1.");
    }

    [Fact]
    public void DailyProofFactoryScreenerBacktestAndFailureIsolation()
    {
        Assert.False(IndicatorFactory.IsRegisteredStatic(IndicatorType.CupHandle));
        Assert.Null(IndicatorFactory.CreateStatic(IndicatorType.CupHandle));
        Assert.False(PatternFlagIndicatorCatalog.Contains(IndicatorType.CupHandle));
        Assert.Null(IndicatorOutputUnitCatalog.GetSeriesUnits(IndicatorType.CupHandle));

        var x = Positive(Start); var indicator = Create(); var old = indicator.Calculate(x);
        Assert.True(old.IsSuccessful, old.ErrorMessage);
        Assert.Equal(1m, old.MainValues[^1]);
        Assert.False(indicator.Calculate(null!).IsSuccessful); Assert.Empty(indicator.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.Null(Run(x[..1])[0]);
        foreach (var bad in new[] { x[0].Timestamp, x[0].Timestamp.AddDays(-1) })
        {
            var y = (CoreCandleData[])x.Clone(); y[1] = y[1] with { Timestamp = bad };
            Assert.Contains("index 1", indicator.Calculate(y).ErrorMessage);
            Assert.Contains("index 1", indicator.Calculate(Proof(y)).ErrorMessage);
        }
        var z = (CoreCandleData[])x.Clone(); z[1] = null!;
        Assert.Contains("index 1", indicator.Calculate(z).ErrorMessage);
        Assert.Contains("index 1", indicator.Calculate(Proof(z)).ErrorMessage);
        foreach (var change in new[] { x[42] with { Low = -1 }, x[42] with { Volume = -1 }, x[42] with { High = 1 }, x[42] with { Open = 0, Close = 0, Low = 0 } })
        { var y = (CoreCandleData[])x.Clone(); y[42] = change; Assert.Null(Run(y)[60]); }
        Assert.Equal(1m, old.MainValues[^1]);

        var fullRaw = Run(x).ToArray();
        foreach (var frame in new[] { TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1, TimeFrame.M5 })
        {
            var proven = indicator.Calculate(Proof(x, frame));
            Assert.True(proven.IsSuccessful, proven.ErrorMessage);
            Assert.Equal(fullRaw, proven.MainValues.ToArray());
            Assert.Equal(1m, proven.MainValues[^1]);
        }
        Assert.False(indicator.GetDefaultSettings().IsOverlay);
        Assert.Equal(typeof(CoreCupHandleParameter), indicator.GetDefaultSettings().ParameterObject.GetType());
        log.WriteLine("Core Main[60]=1 across timeframes; de-registered from IndicatorFactory and catalogs.");
    }

    [Fact]
    public void AProofWhoseBackingHistoryChangedIsRejectedButAnUnprovenWindowCalculatesOnItsOwn()
    {
        var history = Positive(Start).ToList();
        var window = history.TakeLast(1).ToList();
        var proof = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(window, history, this, "TEST", TimeFrame.D1, null);
        Assert.NotSame(window, proof);
        var valid = Create().Calculate(proof);
        Assert.True(valid.IsSuccessful, valid.ErrorMessage);
        Assert.Equal(1m, Assert.Single(valid.MainValues));

        // Same timestamp, still valid OHLCV, but no longer the same complete overlapping record.
        history[^1] = history[^1] with { Volume = history[^1].Volume + 1 };
        var invalid = Create().Calculate(proof);
        Assert.False(invalid.IsSuccessful);
        Assert.Equal("CupHandle window must be an exact suffix of history.", invalid.ErrorMessage);

        var unproven = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(window, history, this, "TEST", TimeFrame.D1, null);
        Assert.Same(window, unproven);
        var raw = Create().Calculate(unproven);
        Assert.True(raw.IsSuccessful, raw.ErrorMessage);
        Assert.Null(Assert.Single(raw.MainValues));
    }

    [Fact]
    public void AScalarSeriesCannotStandInForOhlcvCandles()
    {
        var result = Create().CalculateSeries(new decimal?[] { 100m, 101m });
        Assert.False(result.IsSuccessful);
        Assert.Equal("CupHandle requires OHLCV candles.", result.ErrorMessage);
    }

    [Fact]
    public void WeeklyBarsWithSplitMinCupAndHandleBars_DetectsCupAndRespectsLowerBounds()
    {
        var weekly = PositiveWithLengths(Start, cupLen: 15, handleLen: 5)
            .Select((b, i) => b with { Timestamp = Start.AddDays(7 * i) })
            .ToArray();
        Assert.Equal(1m, Run(weekly, new CoreCupHandleParameter { MinCupBars = 15, MinHandleBars = 5 })[20]);
        Assert.Null(Run(weekly, new CoreCupHandleParameter { MinCupBars = 16, MinHandleBars = 5 })[20]);
        Assert.Null(Run(weekly, new CoreCupHandleParameter { MinCupBars = 15, MinHandleBars = 6 })[20]);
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

    [Fact]
    public void SplitCupAndHandleParameters_ValidateCloneSerializeAndIsolateConfigure()
    {
        var settings = Create().GetDefaultSettings();
        var parameter = Assert.IsType<CoreCupHandleParameter>(settings.ParameterObject);
        Assert.Equal(15, parameter.MinCupBars);
        Assert.Equal(5, parameter.MinHandleBars);
        Assert.True(parameter.RequireVolumeConfirmation);
        Assert.Equal(100m, parameter.MaxHandleVolumePercent);

        PropertyInfo cupProp = typeof(CoreCupHandleParameter).GetProperty(nameof(CoreCupHandleParameter.MinCupBars))!;
        var cupRange = Assert.Single(cupProp.GetCustomAttributes<RangeAttribute>(inherit: false));
        var cupCoreRange = Assert.Single(cupProp.GetCustomAttributes<CoreParameterRangeAttribute>(inherit: false));
        Assert.Equal((10, 325), (cupRange.Minimum, cupRange.Maximum));
        Assert.Equal((10, 325), (cupCoreRange.Minimum, cupCoreRange.Maximum));

        PropertyInfo handleProp = typeof(CoreCupHandleParameter).GetProperty(nameof(CoreCupHandleParameter.MinHandleBars))!;
        var handleRange = Assert.Single(handleProp.GetCustomAttributes<RangeAttribute>(inherit: false));
        var handleCoreRange = Assert.Single(handleProp.GetCustomAttributes<CoreParameterRangeAttribute>(inherit: false));
        Assert.Equal((2, 25), (handleRange.Minimum, handleRange.Maximum));
        Assert.Equal((2, 25), (handleCoreRange.Minimum, handleCoreRange.Maximum));

        PropertyInfo pctProp = typeof(CoreCupHandleParameter).GetProperty(nameof(CoreCupHandleParameter.MaxHandleVolumePercent))!;
        var pctRange = Assert.Single(pctProp.GetCustomAttributes<RangeAttribute>(inherit: false));
        var pctCoreRange = Assert.Single(pctProp.GetCustomAttributes<CoreParameterRangeAttribute>(inherit: false));
        Assert.Equal((10.0, 200.0), (pctRange.Minimum, pctRange.Maximum));
        Assert.Equal((10.0, 200.0), (pctCoreRange.Minimum, pctCoreRange.Maximum));

        foreach (int invalidCup in new[] { -1, 0, 9, 326 })
        {
            var bad = new CoreCupHandleParameter { MinCupBars = invalidCup };
            Assert.Equal(nameof(CoreCupHandleParameter.MinCupBars), Assert.Throws<ArgumentOutOfRangeException>(bad.Validate).ParamName);
        }
        foreach (int invalidHandle in new[] { -1, 0, 1, 26 })
        {
            var bad = new CoreCupHandleParameter { MinHandleBars = invalidHandle };
            Assert.Equal(nameof(CoreCupHandleParameter.MinHandleBars), Assert.Throws<ArgumentOutOfRangeException>(bad.Validate).ParamName);
        }
        // Supplemental 2: MaxHandleVolumePercent is always validated even when RequireVolumeConfirmation is false.
        foreach (decimal invalidPct in new[] { -1m, 0m, 9.9m, 200.1m })
        {
            var bad = new CoreCupHandleParameter { RequireVolumeConfirmation = false, MaxHandleVolumePercent = invalidPct };
            Assert.Equal(nameof(CoreCupHandleParameter.MaxHandleVolumePercent), Assert.Throws<ArgumentOutOfRangeException>(bad.Validate).ParamName);
        }

        new CoreCupHandleParameter { MinCupBars = 10, MinHandleBars = 2, MaxHandleVolumePercent = 10m }.Validate();
        new CoreCupHandleParameter { MinCupBars = 325, MinHandleBars = 25, MaxHandleVolumePercent = 200m }.Validate();

        long versionBefore = settings.MathematicalVersion;
        parameter.MinCupBars = 120;
        Assert.True(settings.MathematicalVersion > versionBefore);
        versionBefore = settings.MathematicalVersion;
        parameter.MinHandleBars = 12;
        Assert.True(settings.MathematicalVersion > versionBefore);
        versionBefore = settings.MathematicalVersion;
        parameter.RequireVolumeConfirmation = false;
        Assert.True(settings.MathematicalVersion > versionBefore);
        versionBefore = settings.MathematicalVersion;
        parameter.MaxHandleVolumePercent = 80m;
        Assert.True(settings.MathematicalVersion > versionBefore);

        var clone = Assert.IsType<CoreCupHandleParameter>(parameter.Clone());
        clone.MinCupBars = 15;
        clone.MinHandleBars = 5;
        clone.RequireVolumeConfirmation = true;
        clone.MaxHandleVolumePercent = 100m;
        Assert.Equal(120, parameter.MinCupBars);
        Assert.Equal(12, parameter.MinHandleBars);
        Assert.False(parameter.RequireVolumeConfirmation);
        Assert.Equal(80m, parameter.MaxHandleVolumePercent);
        Assert.Equal(15, clone.MinCupBars);
        Assert.Equal(5, clone.MinHandleBars);
        Assert.True(clone.RequireVolumeConfirmation);
        Assert.Equal(100m, clone.MaxHandleVolumePercent);

        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        var node = JsonSerializer.SerializeToNode(settings, options)!;
        var restored = Assert.IsType<CoreCupHandleParameter>(node.Deserialize<CoreIndicatorSettings>(options)!.ParameterObject);
        Assert.Equal(120, restored.MinCupBars);
        Assert.Equal(12, restored.MinHandleBars);
        Assert.False(restored.RequireVolumeConfirmation);
        Assert.Equal(80m, restored.MaxHandleVolumePercent);

        var paramNode = node[nameof(CoreIndicatorSettings.ParameterObject)]!.AsObject();
        Assert.True(paramNode.Remove(nameof(CoreCupHandleParameter.MinCupBars)));
        Assert.True(paramNode.Remove(nameof(CoreCupHandleParameter.MinHandleBars)));
        Assert.True(paramNode.Remove(nameof(CoreCupHandleParameter.RequireVolumeConfirmation)));
        Assert.True(paramNode.Remove(nameof(CoreCupHandleParameter.MaxHandleVolumePercent)));
        var legacy = Assert.IsType<CoreCupHandleParameter>(node.Deserialize<CoreIndicatorSettings>(options)!.ParameterObject);
        Assert.Equal(15, legacy.MinCupBars);
        Assert.Equal(5, legacy.MinHandleBars);
        Assert.True(legacy.RequireVolumeConfirmation);
        Assert.Equal(100m, legacy.MaxHandleVolumePercent);

        // Mutating the parameter after Configure() must not alter the configured indicator.
        var configuredParam = new CoreCupHandleParameter { MinCupBars = 15, MinHandleBars = 5 };
        var indicator = Create(configuredParam);
        configuredParam.MinCupBars = 325;
        configuredParam.MinHandleBars = 25;
        configuredParam.RequireVolumeConfirmation = true;
        configuredParam.MaxHandleVolumePercent = 10m;
        var xDefault = PositiveWithLengths(Start, cupLen: 15, handleLen: 5);
        var result = indicator.Calculate(Proof(xDefault));
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Equal(1m, result.MainValues[20]);
    }

    [Fact]
    public void PureFormationBoundaries_Default_Minimum_Inverted_Legacy_And_StrictPercent()
    {
        // Test (b): Default (15, 5) detects on 21st bar (t=20) without prior +20% trend or 50-bar volume surge.
        var xDefault = PositiveWithLengths(Start, cupLen: 15, handleLen: 5);
        var rDefault = Run(xDefault);
        Assert.All(rDefault.Take(20), Assert.Null);
        Assert.Equal(1m, rDefault[20]);

        // Test (c): Minimum bounds (10, 2) detect on 13th bar (t=12), preserve all prefixes, and allocate 0 bytes.
        var xMin = PositiveWithLengths(Start, cupLen: 10, handleLen: 2);
        var rMin = Run(xMin, new CoreCupHandleParameter { MinCupBars = 10, MinHandleBars = 2 });
        Assert.All(rMin.Take(12), Assert.Null);
        Assert.Equal(1m, rMin[12]);
        for (int n = 1; n <= xMin.Length; n++)
        {
            Assert.Equal(rMin.Take(n), Run(xMin[..n], new CoreCupHandleParameter { MinCupBars = 10, MinHandleBars = 2 }));
        }
        var rawMin = xMin.Select(Raw).ToArray();
        var outputMin = new decimal?[rawMin.Length];
        var scratch = Scratch();
        Assert.Throws<ArgumentOutOfRangeException>(() => CupHandleMath.Fill(rawMin, rawMin.Length, outputMin, scratch, default, minCupBars: 9));
        Assert.Throws<ArgumentOutOfRangeException>(() => CupHandleMath.Fill(rawMin, rawMin.Length, outputMin, scratch, default, minCupBars: 326));
        Assert.Throws<ArgumentOutOfRangeException>(() => CupHandleMath.Fill(rawMin, rawMin.Length, outputMin, scratch, default, minHandleBars: 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => CupHandleMath.Fill(rawMin, rawMin.Length, outputMin, scratch, default, minHandleBars: 26));
        Assert.Throws<ArgumentOutOfRangeException>(() => CupHandleMath.Fill(rawMin, rawMin.Length, outputMin, scratch, default, maxHandleVolumePercent: 9.9m));
        Assert.Throws<ArgumentOutOfRangeException>(() => CupHandleMath.Fill(rawMin, rawMin.Length, outputMin, scratch, default, maxHandleVolumePercent: 200.1m));
        CupHandleMath.Fill(rawMin, rawMin.Length, outputMin, scratch, default, minCupBars: 10, minHandleBars: 2);
        long bytes = AllocationProbe.Minimum(() => CupHandleMath.Fill(rawMin, rawMin.Length, outputMin, scratch, default, minCupBars: 10, minHandleBars: 2));
        Assert.Equal(0, bytes);

        // Test (a): Inverted (MinCupBars=10, MinHandleBars=25) enforces m > h => effective MinCup=26, MinBars=52.
        var inverted = new CoreCupHandleParameter { MinCupBars = 10, MinHandleBars = 25 };
        var eqCup25 = PositiveWithLengths(Start, cupLen: 25, handleLen: 25); // m == h (51 bars): must remain all null.
        Assert.All(Run(eqCup25, inverted), Assert.Null);
        var gtCup26 = PositiveWithLengths(Start, cupLen: 26, handleLen: 25); // m = 26 > h = 25 (52 bars): t=51 emits 1m.
        var rGt = Run(gtCup26, inverted);
        Assert.All(rGt.Take(51), Assert.Null);
        Assert.Equal(1m, rGt[51]);

        // Test (e): Explicit legacy (35, 5) detects Positive(Start) at [60] and rejects shorter (15, 5).
        Assert.Null(Run(xDefault, new CoreCupHandleParameter { MinCupBars = 35, MinHandleBars = 5 })[20]);
        Assert.Equal(1m, Run(Positive(Start), new CoreCupHandleParameter { MinCupBars = 35, MinHandleBars = 5 })[60]);

        // Test (g): Strict < boundary for MaxHandleVolumePercent at both 100m and 80m.
        Assert.Equal(0m, Run(PositiveWithLengths(Start, 15, 5, cupVol: 1000, handleVol: 1000),
            new CoreCupHandleParameter { MaxHandleVolumePercent = 100m })[20]);
        Assert.Equal(1m, Run(PositiveWithLengths(Start, 15, 5, cupVol: 1000, handleVol: 999),
            new CoreCupHandleParameter { MaxHandleVolumePercent = 100m })[20]);
        Assert.Equal(0m, Run(PositiveWithLengths(Start, 15, 5, cupVol: 1000, handleVol: 800),
            new CoreCupHandleParameter { MaxHandleVolumePercent = 80m })[20]);
        Assert.Equal(1m, Run(PositiveWithLengths(Start, 15, 5, cupVol: 1000, handleVol: 799),
            new CoreCupHandleParameter { MaxHandleVolumePercent = 80m })[20]);
    }

    [Fact]
    public void MaxCupAndHandleBounds_325Plus25_RequireAll351BarsAndEvaluateUniqueMaxCandidate()
    {
        var maxPositive = PositiveWithLengths(Start, cupLen: 325, handleLen: 25);
        Assert.Equal(351, maxPositive.Length);
        var positiveResult = Run(maxPositive, new CoreCupHandleParameter { MinCupBars = 325, MinHandleBars = 25 });
        Assert.All(positiveResult.Take(350), Assert.Null);
        Assert.Equal(1m, positiveResult[350]);

        var flat = Enumerable.Range(0, 351)
            .Select(i => new CandleData(Start.AddDays(i), 100, 100, 100, 100, 100))
            .ToArray();
        var output = new decimal?[flat.Length];
        long evaluated = CupHandleMath.Fill(flat, flat.Length, output, Scratch(), default, minCupBars: 325, minHandleBars: 25);
        Assert.Equal(1, evaluated);
        Assert.All(output.Take(350), Assert.Null);
        Assert.Equal(0m, output[350]);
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
