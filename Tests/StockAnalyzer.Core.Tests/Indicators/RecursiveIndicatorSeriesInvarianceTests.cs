using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.MovingAverages;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Models.Indicators.Volatility;
using StockAnalyzer.Core.Optimization;
using Xunit;

namespace StockAnalyzer.Core.Tests.Indicators;

/// <summary>
/// F-1 (sequential unification): a recursive indicator (RSI, EMA, MACD) calculates the series it is given bar by bar, so the value at a bar depends only on
/// the bars 0..i (P1), never on the machine or the execution mode (P2), and on the series start only through the decaying seed (P3). The control rows (SMA, Bollinger
/// Bands, ATR) are window sums or never used the parallel driver; they prove that the test reaches the parallel path without changing the answer.
/// </summary>
public class RecursiveIndicatorSeriesInvarianceTests
{
    // The length must exceed max(s) + max(B) + MinComparedBars of every shifted row (8000 > 3001 + 1000 + 100); a row that does not fits fails the guard in P3.
    private const int SeriesLength = 8000;
    private const int MinComparedBars = 100;
    private const decimal ShiftTolerance = 0.000001m;

    private static readonly int[] PrefixLengths = { 999, 1999, 2500, 4001, SeriesLength };
    private static readonly int[] NullPrefixLengths = { 999, 2500, SeriesLength };
    private static readonly int[] NullBarIndices = { 500, 501, 2600 };

    private sealed record Row(string Name, Func<CoreIndicatorBase> Create, int BurnIn);

    // BurnIn 0 = no start-shift property (control rows). Burn-in per family: RSI 20 x Period (Wilder decays by (1 - 1/P) per bar).
    private static readonly Row[] Rows =
    {
        new("RSI 5", () => new CoreRsiIndicator { Period = 5 }, 20 * 5),
        new("RSI 14", () => new CoreRsiIndicator { Period = 14 }, 20 * 14),
        new("RSI 50", () => new CoreRsiIndicator { Period = 50 }, 20 * 50),
        // EMA decays by (1 - 2/(P+1)) per bar, about twice as fast as Wilder: burn-in 10 x Period. MACD: 10 x (Slow + Signal).
        new("EMA 14", () => new CoreEmaIndicator { Period = 14 }, 10 * 14),
        new("EMA 200", () => new CoreEmaIndicator { Period = 200 }, 10 * 200),
        new("MACD 12/26/9", () => new CoreMacdIndicator { FastPeriod = 12, SlowPeriod = 26, SignalPeriod = 9 }, 10 * (26 + 9)),
        new("SMA 20", () => new CoreSmaIndicator { Period = 20 }, 0),
        new("Bollinger 20/2", () => new CoreBollingerBandsIndicator { Period = 20, StdDevMultiplier = 2m }, 0),
        new("ATR 14", () => new CoreAtrIndicator { Period = 14 }, 0),
    };

    // Rows whose series-based entry point (CalculateSeries) is exercised with null prices.
    private static readonly string[] NullRowNames = { "RSI 14", "EMA 14" };

    private static readonly IReadOnlyList<CoreCandleData> Series = BuildSeries(SeriesLength);

    public static TheoryData<string> ExactRowNames()
    {
        var data = new TheoryData<string>();
        foreach (var row in Rows) data.Add(row.Name);
        return data;
    }

    public static TheoryData<string, int> ShiftCases()
    {
        var data = new TheoryData<string, int>();
        foreach (var row in Rows.Where(r => r.BurnIn > 0))
        {
            foreach (var s in new[] { 1, 700, 1500, 3001 }) data.Add(row.Name, s);
        }
        return data;
    }

    public static TheoryData<string> NullRows()
    {
        var data = new TheoryData<string>();
        foreach (var name in NullRowNames) data.Add(name);
        return data;
    }

    /// <summary>P1: the first k values on k bars equal the first k values on all bars (exact, every output series).</summary>
    [Theory]
    [MemberData(nameof(ExactRowNames))]
    public void P1_PrefixIsExact(string rowName)
    {
        var row = FindRow(rowName);
        var full = Run(row, Series, context: null);

        foreach (var k in PrefixLengths)
        {
            var prefix = Run(row, Series.Take(k).ToList(), context: null);
            AssertSameSeriesNames(rowName, full, prefix);
            foreach (var name in full.Keys)
            {
                var diff = FirstDifference(full[name], 0, prefix[name], 0, k, 0m);
                Assert.True(diff == null, $"{rowName} series '{name}' prefix k={k} differs from the full-series value: {diff} (ProcessorCount={Environment.ProcessorCount})");
            }
        }
    }

    /// <summary>P2: the result does not depend on the execution mode (chunk count) or on the machine: every mode gives the same values.</summary>
    [Theory]
    [MemberData(nameof(ExactRowNames))]
    public void P2_ExecutionModeDoesNotChangeTheValues(string rowName)
    {
        var row = FindRow(rowName);
        var reference = Run(row, Series, context: null);

        foreach (var mode in new[] { ExecutionMode.Balanced, ExecutionMode.HighPerformance, ExecutionMode.LowImpact })
        {
            var result = Run(row, Series, new OptimizationContext(mode));
            AssertSameSeriesNames(rowName, reference, result);
            foreach (var name in reference.Keys)
            {
                var diff = FirstDifference(reference[name], 0, result[name], 0, SeriesLength, 0m);
                Assert.True(diff == null, $"{rowName} series '{name}' mode {mode} differs from the default: {diff} (ProcessorCount={Environment.ProcessorCount})");
            }
        }
    }

    /// <summary>P3: starting the series s bars later changes a value only through the decaying seed: after the burn-in the values agree to 1e-6.</summary>
    [Theory]
    [MemberData(nameof(ShiftCases))]
    public void P3_StartShiftAgreesAfterBurnIn(string rowName, int shift)
    {
        var row = FindRow(rowName);
        var full = Run(row, Series, context: null);
        var shifted = Run(row, Series.Skip(shift).ToList(), context: null);
        AssertSameSeriesNames(rowName, full, shifted);

        int firstCompared = shift + row.BurnIn;
        int compared = SeriesLength - firstCompared;
        // Vacuous-pass guard: a row that compares (almost) nothing proves nothing.
        Assert.True(compared >= MinComparedBars, $"{rowName} s={shift}: only {compared} bars are compared (series {SeriesLength}, burn-in {row.BurnIn}); the test design is vacuous.");

        foreach (var name in full.Keys)
        {
            var diff = FirstDifference(full[name], firstCompared, shifted[name], firstCompared - shift, compared, ShiftTolerance);
            Assert.True(diff == null, $"{rowName} series '{name}' s={shift}: {diff} ({compared} bars compared, ProcessorCount={Environment.ProcessorCount})");
        }
    }

    /// <summary>P1 with missing prices: through the series entry point the prefix is still exact; the null semantics themselves are not asserted here.</summary>
    [Theory]
    [MemberData(nameof(NullRows))]
    public void P1_PrefixIsExactWithNullPrices(string rowName)
    {
        var row = FindRow(rowName);
        var closes = Series.Select(c => (decimal?)c.Close).ToList();
        foreach (var i in NullBarIndices) closes[i] = null;

        var full = RunSeries(row, closes);
        foreach (var k in NullPrefixLengths)
        {
            var prefix = RunSeries(row, closes.Take(k).ToList());
            var diff = FirstDifference(full, 0, prefix, 0, k, 0m);
            Assert.True(diff == null, $"{rowName} (null at {string.Join(",", NullBarIndices)}) prefix k={k} differs from the full-series value: {diff} (ProcessorCount={Environment.ProcessorCount})");
        }
    }

    private static Row FindRow(string name) => Rows.Single(r => r.Name == name);

    private static Dictionary<string, IReadOnlyList<decimal?>> Run(Row row, IReadOnlyList<CoreCandleData> candles, OptimizationContext? context)
    {
        var indicator = row.Create();
        var result = context == null ? indicator.Calculate(candles) : indicator.Calculate(candles, context);
        Assert.True(result.IsSuccessful, $"{row.Name}: {result.ErrorMessage}");

        // Copy: the indicator reuses its lists.
        var copy = new Dictionary<string, IReadOnlyList<decimal?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in result.SeriesNames) copy[name] = result.GetSeries(name).ToArray();
        return copy;
    }

    private static IReadOnlyList<decimal?> RunSeries(Row row, IReadOnlyList<decimal?> series)
    {
        var result = row.Create().CalculateSeries(series);
        Assert.True(result.IsSuccessful, $"{row.Name}: {result.ErrorMessage}");
        return result.MainValues.ToArray();
    }

    private static void AssertSameSeriesNames(string rowName, Dictionary<string, IReadOnlyList<decimal?>> expected, Dictionary<string, IReadOnlyList<decimal?>> actual)
    {
        Assert.True(expected.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).SequenceEqual(actual.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase),
            $"{rowName}: the output series differ: [{string.Join(",", expected.Keys)}] vs [{string.Join(",", actual.Keys)}]");
    }

    /// <summary>The first index where the two windows differ by more than the tolerance (a null versus a value is always a difference), or null when they agree.</summary>
    private static string? FirstDifference(IReadOnlyList<decimal?> expected, int expectedStart, IReadOnlyList<decimal?> actual, int actualStart, int count, decimal tolerance)
    {
        for (int n = 0; n < count; n++)
        {
            var e = expected[expectedStart + n];
            var a = actual[actualStart + n];
            if (e.HasValue != a.HasValue)
            {
                return $"first difference at bar {expectedStart + n}: {Format(e)} vs {Format(a)}";
            }

            if (e.HasValue && Math.Abs(e.Value - a!.Value) > tolerance)
            {
                return $"first difference at bar {expectedStart + n}: {Format(e)} vs {Format(a)} (|diff| {Math.Abs(e.Value - a.Value)})";
            }
        }

        return null;
    }

    private static string Format(decimal? value) => value.HasValue ? value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null";

    /// <summary>The deterministic series S of the plan: Close = 100 + 10 sin(i/7) + 3 sin(i/31) + ((i x 37) mod 11 - 5) x 0.1 rounded to 2 decimals; Open = previous Close.</summary>
    private static List<CoreCandleData> BuildSeries(int length)
    {
        var bars = new List<CoreCandleData>(length);
        var start = new DateTime(2000, 1, 3, 0, 0, 0, DateTimeKind.Utc);
        decimal previousClose = 0m;
        for (int i = 0; i < length; i++)
        {
            double raw = 100.0 + 10.0 * Math.Sin(i / 7.0) + 3.0 * Math.Sin(i / 31.0) + ((i * 37) % 11 - 5) * 0.1;
            decimal close = Math.Round((decimal)raw, 2, MidpointRounding.AwayFromZero);
            decimal open = i == 0 ? close : previousClose;
            decimal high = Math.Max(open, close) + 0.3m;
            decimal low = Math.Min(open, close) - 0.3m;
            bars.Add(new CoreCandleData(start.AddDays(i), open, high, low, close, 1000));
            previousClose = close;
        }

        return bars;
    }
}
