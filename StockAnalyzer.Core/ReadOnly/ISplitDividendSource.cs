using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Fundamentals;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Read-only source of daily corporate action columns (<c>dividends</c>, <c>stock_splits</c>, and <c>close</c>)
/// from the daily Parquet store, preserving <see langword="null"/> as "not fetched" (never <c>0.0</c>).
/// </summary>
public interface ISplitDividendSource
{
    Task<SplitDividendHistory> LoadHistoryAsync(string canonicalSymbol, CancellationToken cancellationToken = default);
}

public sealed class EmptySplitDividendSource : ISplitDividendSource
{
    public static EmptySplitDividendSource Instance { get; } = new();

    private EmptySplitDividendSource()
    {
    }

    public Task<SplitDividendHistory> LoadHistoryAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
        => Task.FromResult(SplitDividendHistory.Missing);
}
