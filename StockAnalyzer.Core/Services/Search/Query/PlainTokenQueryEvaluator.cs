using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Search.Query;

public sealed class PlainTokenQueryEvaluator : ISearchQueryEvaluator
{
    private readonly TickerSearchEngine _engine;

    public PlainTokenQueryEvaluator(TickerSearchEngine? engine = null)
    {
        _engine = engine ?? new TickerSearchEngine();
    }

    public SearchQuerySyntaxKind SyntaxKind => SearchQuerySyntaxKind.Plain;

    public ImmutableArray<TickerSearchMatch> Evaluate(
        IReadOnlyList<string> universeSymbols,
        IReadOnlyDictionary<string, TickerSearchRecord> recordsBySymbol,
        TickerSearchRequest request,
        IReadOnlyList<Note>? notes = null,
        CancellationToken cancellationToken = default)
        => _engine.Search(universeSymbols, recordsBySymbol, request, notes, cancellationToken);
}