using System.Collections.Generic;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Result of loading a lookback-bounded candle range up to an inclusive end date,
/// indicating whether older aggregated bars exist prior to the returned lookback window.
/// </summary>
public sealed record CandleRangeLoadResult(
    IReadOnlyList<CandleData> Bars,
    bool HasOlderBarsBeforeLookback);
