using System.Collections.Immutable;

namespace StockAnalyzer.Core.Services.Search.Query;

public enum ProximityDirection
{
    Undirected,
    Ordered
}

public abstract record SearchQueryNode;

public sealed record TermQueryNode(
    string Text,
    bool IsPhrase,
    TickerSearchField? FieldFilter) : SearchQueryNode;

public sealed record ProximityQueryNode(
    TermQueryNode Left,
    TermQueryNode Right,
    ProximityDirection Direction,
    int MaxGapChars) : SearchQueryNode;

public sealed record NotQueryNode(
    SearchQueryNode Inner) : SearchQueryNode;

public sealed record AndQueryNode(
    ImmutableArray<SearchQueryNode> Clauses) : SearchQueryNode;

public sealed record AstQueryParseResult(
    bool IsSuccess,
    TickerSearchQueryValidationError Error,
    string? ErrorMessage,
    AndQueryNode? Root,
    string NormalizedQuery,
    ImmutableArray<string> PositiveTerms);