using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Search.Query;

public enum SearchQuerySyntaxKind
{
    Plain,
    Advanced
}

public interface ISearchQueryEvaluator
{
    SearchQuerySyntaxKind SyntaxKind { get; }

    ImmutableArray<TickerSearchMatch> Evaluate(
        IReadOnlyList<string> universeSymbols,
        IReadOnlyDictionary<string, TickerSearchRecord> recordsBySymbol,
        TickerSearchRequest request,
        IReadOnlyList<Note>? notes = null,
        CancellationToken cancellationToken = default);
}