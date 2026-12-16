using System.Collections.Immutable;

namespace StockAnalyzer.Core.Services.Search.Query;

/// <summary>
/// Shared grapheme-safe snippet extraction helper delegating to the canonical core algorithm.
/// </summary>
public static class SearchSnippetExtractor
{
    public static ImmutableArray<string> ExtractForText(
        string? originalText,
        ImmutableArray<string> tokens,
        int maxSnippets = TickerSearchEngine.MaxSnippetsPerTicker)
        => TickerSearchEngine.ExtractSnippetsForText(originalText, tokens, maxSnippets);
}