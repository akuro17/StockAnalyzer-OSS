using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Core.Services.Analysis;

/// <summary>
/// Additive capability implemented by analysis pipelines and gateways that accept un-forward-filled
/// raw daily comparison candles for cross-ticker indicators evaluated on a higher timeframe.
/// </summary>
public interface ICrossTickerTimeFrameCalculation
{
    /// <summary>
    /// Calculates all enabled indicators asynchronously with explicit <paramref name="timeFrame"/>,
    /// optional <paramref name="rawSecondaryCandlesBySymbol"/> for higher-timeframe cross-ticker alignment,
    /// optional <paramref name="endDate"/> cutoff, and <paramref name="cancellationToken"/>.
    /// </summary>
    Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData>>? rawSecondaryCandlesBySymbol,
        TimeFrame timeFrame,
        DateOnly? endDate = null,
        CancellationToken cancellationToken = default);
}
