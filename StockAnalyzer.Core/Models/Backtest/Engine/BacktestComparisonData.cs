using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.Backtest.Engine;

/// <summary>
/// The daily bars of the comparison symbols a backtest's two-symbol indicators name, with the gap limit of the common-date calculation.
/// <para>
/// The bars are used as stored: no split adjustment and no corporate-action check. Only what the common-date calculation relies on is validated
/// (UTC timestamps in chronological order). Equal timestamps are allowed, because the calculation resolves them (the first bar of a date wins), and
/// no price check is made: the run does not trade these bars.
/// </para>
/// </summary>
public sealed class BacktestComparisonData
{
    /// <summary>
    /// The bars per symbol, keyed by every spelling the run's indicators use (upper case, case-insensitive). An empty series is allowed: it means the
    /// symbol has no bar up to the end of the evaluation period.
    /// </summary>
    public ImmutableDictionary<string, ImmutableArray<CandleData>> BarsBySymbol { get; }

    /// <summary>A longer run of evaluated bars without a comparison bar than this restarts the indicator's calculation.</summary>
    public int MaxGapBars { get; }

    public BacktestComparisonData(IReadOnlyDictionary<string, ImmutableArray<CandleData>> barsBySymbol, int maxGapBars)
    {
        ArgumentNullException.ThrowIfNull(barsBySymbol);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxGapBars, 1);

        var builder = ImmutableDictionary.CreateBuilder<string, ImmutableArray<CandleData>>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, ImmutableArray<CandleData>> entry in barsBySymbol)
        {
            if (string.IsNullOrWhiteSpace(entry.Key))
            {
                throw new ArgumentException("A comparison symbol must not be blank.", nameof(barsBySymbol));
            }
            if (entry.Value.IsDefault)
            {
                throw new ArgumentException($"Comparison bars of '{entry.Key}' must be initialized.", nameof(barsBySymbol));
            }

            ValidateOrder(entry.Key, entry.Value);
            builder[entry.Key.Trim().ToUpperInvariant()] = entry.Value;
        }

        BarsBySymbol = builder.ToImmutable();
        MaxGapBars = maxGapBars;
    }

    private static void ValidateOrder(string symbol, ImmutableArray<CandleData> bars)
    {
        for (int i = 0; i < bars.Length; i++)
        {
            if (bars[i].Timestamp.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException($"Comparison bars of '{symbol}': [{i}].Timestamp.Kind must be DateTimeKind.Utc.", nameof(bars));
            }
            if (i > 0 && bars[i].Timestamp < bars[i - 1].Timestamp)
            {
                throw new ArgumentException($"Comparison bars of '{symbol}': [{i}].Timestamp must not be earlier than [{i - 1}].Timestamp.", nameof(bars));
            }
        }
    }
}
