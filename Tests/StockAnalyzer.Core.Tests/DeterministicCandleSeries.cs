using System.Collections.Generic;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Tests;

/// <summary>
/// A deterministic candle series for tests that pin exact decimal values (no random generator, no culture or platform dependence, all arithmetic in decimal).
/// The close follows a fixed zig-zag, optionally with a constant drift per bar; the open is the previous close; the range extends 0.5 beyond the body on both sides.
/// Golden values captured on this series must not be regenerated with another formula: a change of the formula moves every pinned value that uses it.
/// </summary>
internal static class DeterministicCandleSeries
{
    private const decimal BaseClose = 100m;
    private const int UpStepModulus = 13;
    private const int UpStepMultiplier = 7;
    private const decimal UpStepSize = 0.5m;
    private const int DownStepModulus = 5;
    private const int DownStepMultiplier = 3;
    private const decimal DownStepSize = 0.75m;
    private const decimal WickExtension = 0.5m;
    private const long BarVolume = 1000;

    /// <summary>The zig-zag series with <paramref name="driftPerBar"/> added per bar (0 = no drift).</summary>
    public static List<CoreCandleData> Create(int bars, System.DateTime firstTimestamp, decimal driftPerBar = 0m)
    {
        var candles = new List<CoreCandleData>(bars);
        decimal previousClose = 0m;
        for (int i = 0; i < bars; i++)
        {
            decimal close = BaseClose + ((i * UpStepMultiplier) % UpStepModulus) * UpStepSize - ((i * DownStepMultiplier) % DownStepModulus) * DownStepSize;
            if (driftPerBar != 0m)
            {
                close += i * driftPerBar;
            }

            decimal open = i > 0 ? previousClose : close;
            decimal high = System.Math.Max(open, close) + WickExtension;
            decimal low = System.Math.Min(open, close) - WickExtension;
            candles.Add(new CoreCandleData(firstTimestamp.AddDays(i), open, high, low, close, BarVolume));
            previousClose = close;
        }

        return candles;
    }
}
