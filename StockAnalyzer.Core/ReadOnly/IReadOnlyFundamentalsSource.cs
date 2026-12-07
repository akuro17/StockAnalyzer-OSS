using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Fundamentals;

namespace StockAnalyzer.Core.ReadOnly;

public enum FundamentalsReadStatus
{
    Read,
    FileMissing,
    Unreadable
}

public sealed record FundamentalsReadResult(
    FundamentalsReadStatus Status,
    IReadOnlyList<FiledFact> Facts)
{
    public static FundamentalsReadResult Missing { get; } =
        new(FundamentalsReadStatus.FileMissing, System.Array.Empty<FiledFact>());

    public static FundamentalsReadResult Unreadable { get; } =
        new(FundamentalsReadStatus.Unreadable, System.Array.Empty<FiledFact>());
}

/// <summary>
/// Read-only source of point-in-time fundamental facts stored in <c>Data/Fundamentals/{symbol}.facts.parquet</c>.
/// </summary>
public interface IReadOnlyFundamentalsSource
{
    Task<FundamentalsReadResult> LoadFactsAsync(string canonicalSymbol, CancellationToken cancellationToken = default);
}
