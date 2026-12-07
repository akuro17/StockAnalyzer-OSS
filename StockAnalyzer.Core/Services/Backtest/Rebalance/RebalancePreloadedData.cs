using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Services.Backtest.Rebalance;

/// <summary>
/// Zero-copy prefix slice over a preloaded bar list, avoiding per-date allocations when evaluating indicators.
/// </summary>
internal sealed class ReadOnlyListPrefixSlice<T> : IReadOnlyList<T>
{
    private readonly IReadOnlyList<T> _source;
    private readonly int _count;

    public ReadOnlyListPrefixSlice(IReadOnlyList<T> source, int count)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        if ((uint)count > (uint)source.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        _count = count;
    }

    public int Count => _count;

    public T this[int index] => (uint)index < (uint)_count
        ? _source[index]
        : throw new ArgumentOutOfRangeException(nameof(index));

    public IEnumerator<T> GetEnumerator()
    {
        for (int i = 0; i < _count; i++)
        {
            yield return _source[i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Run-scoped in-memory <see cref="IDataService"/> serving D1 bars loaded once at the start of a rebalance run.
/// </summary>
internal sealed class PreloadedDailyDataService : IDataService
{
    private readonly IReadOnlyDictionary<string, IReadOnlyList<CandleData>> _barsBySymbol;

    public PreloadedDailyDataService(IReadOnlyDictionary<string, IReadOnlyList<CandleData>> barsBySymbol)
    {
        _barsBySymbol = barsBySymbol;
    }

    public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
    {
        if (timeFrame != TimeFrame.D1 || !_barsBySymbol.TryGetValue(symbol, out IReadOnlyList<CandleData>? all) || all.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<CandleData>>(Array.Empty<CandleData>());
        }

        if (count <= 0 || count >= all.Count)
        {
            return Task.FromResult(all);
        }

        int start = all.Count - count;
        var tail = new List<CandleData>(count);
        for (int i = start; i < all.Count; i++)
        {
            tail.Add(all[i]);
        }

        return Task.FromResult<IReadOnlyList<CandleData>>(tail);
    }
}

/// <summary>
/// Run-scoped in-memory <see cref="IReadOnlyFundamentalsSource"/> preventing repeated Parquet reads or LRU cache evictions across rebalance dates.
/// </summary>
internal sealed class PreloadedFundamentalsSource : IReadOnlyFundamentalsSource
{
    private readonly IReadOnlyDictionary<string, FundamentalsReadResult> _factsBySymbol;

    public PreloadedFundamentalsSource(IReadOnlyDictionary<string, FundamentalsReadResult> factsBySymbol)
    {
        _factsBySymbol = factsBySymbol;
    }

    public Task<FundamentalsReadResult> LoadFactsAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
        => Task.FromResult(_factsBySymbol.TryGetValue(canonicalSymbol, out FundamentalsReadResult? result)
            ? result
            : FundamentalsReadResult.Missing);
}

/// <summary>
/// Run-scoped in-memory <see cref="ISplitDividendSource"/> preventing repeated daily Parquet scans across rebalance dates.
/// </summary>
internal sealed class PreloadedSplitDividendSource : ISplitDividendSource
{
    private readonly IReadOnlyDictionary<string, SplitDividendHistory> _historyBySymbol;

    public PreloadedSplitDividendSource(IReadOnlyDictionary<string, SplitDividendHistory> historyBySymbol)
    {
        _historyBySymbol = historyBySymbol;
    }

    public Task<SplitDividendHistory> LoadHistoryAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
        => Task.FromResult(_historyBySymbol.TryGetValue(canonicalSymbol, out SplitDividendHistory? history)
            ? history
            : SplitDividendHistory.Missing);
}

/// <summary>
/// Run-scoped in-memory <see cref="IReadOnlyMarketDataSource"/> serving ticker metadata loaded once per symbol.
/// </summary>
internal sealed class PreloadedMarketDataSource : IReadOnlyMarketDataSource
{
    private readonly IReadOnlyList<string> _symbols;
    private readonly IReadOnlyDictionary<string, TickerMetadata?> _metadataBySymbol;

    public PreloadedMarketDataSource(
        IReadOnlyList<string> symbols,
        IReadOnlyDictionary<string, TickerMetadata?> metadataBySymbol)
    {
        _symbols = symbols;
        _metadataBySymbol = metadataBySymbol;
    }

    public Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(_symbols);

    public Task<TickerMetadata?> TryGetStoredMetadataAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
        => Task.FromResult(_metadataBySymbol.TryGetValue(canonicalSymbol, out TickerMetadata? meta) ? meta : null);

    public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
        => Task.FromResult<DateTimeOffset?>(null);
}
