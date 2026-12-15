using System;

namespace StockAnalyzer.Core.Models.Portfolio;

/// <summary>
/// Matches one tag against a tag list written as comma- or semicolon-separated tokens (e.g. "Growth, Tech;Value").
/// A tag matches when a whole token equals it, ignoring case and surrounding spaces; a part of a token does not match.
/// Same algorithm as the Watchlist filter's tag rule, available to Core (the Screener's text conditions).
/// </summary>
public static class TagMatcher
{
    /// <summary>True when <paramref name="targetTag"/> is one of the tokens of <paramref name="tags"/>; false when either is null, empty or only spaces.</summary>
    public static bool Contains(string? tags, string? targetTag)
    {
        if (string.IsNullOrEmpty(tags) || string.IsNullOrEmpty(targetTag)) return false;

        var targetSpan = targetTag.AsSpan().Trim();
        if (targetSpan.IsEmpty) return false;

        foreach (ReadOnlySpan<char> token in new TagTokenEnumerator(tags.AsSpan()))
        {
            if (token.Equals(targetSpan, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
