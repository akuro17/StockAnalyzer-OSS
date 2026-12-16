using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search.Knowledge;

/// <summary>
/// Deterministic longest-match entity alias resolver with 3-key tie-breaking,
/// ASCII alphanumeric boundary checks, and +/-15 UTF-16 char context guard (12 anchors).
/// </summary>
public sealed class EntityAliasResolver : IEntityAliasResolver
{
    public const int ContextGuardWindowChars = 15;

    private static readonly string[] ContextGuardAnchors =
    {
        "\u682a\u5f0f\u4f1a\u793e",
        "(\u682a)",
        "hd",
        "\u30db\u30fc\u30eb\u30c7\u30a3\u30f3\u30b0\u30b9",
        "\u30b0\u30eb\u30fc\u30d7",
        "\u89aa\u4f1a\u793e",
        "\u5b50\u4f1a\u793e",
        "\u95a2\u9023\u4f1a\u793e",
        "\u95a2\u4fc2\u4f1a\u793e",
        "\u5927\u682a\u4e3b",
        "\u51fa\u8cc7",
        "\u9023\u7d50"
    };

    public IReadOnlyList<EntityMentionMatch> FindMentions(string text, IReadOnlyList<EntityDictionaryEntry> dictionary)
    {
        if (string.IsNullOrEmpty(text) || dictionary is null || dictionary.Count == 0)
        {
            return Array.Empty<EntityMentionMatch>();
        }

        string normalizedText = TickerSearchTextNormalizer.NormalizeText(text);
        if (normalizedText.Length == 0)
        {
            return Array.Empty<EntityMentionMatch>();
        }

        var candidates = new List<(string Alias, EntityDictionaryEntry Entry)>();
        foreach (EntityDictionaryEntry entry in dictionary)
        {
            AddAlias(candidates, entry.CanonicalName, entry);
            if (!entry.Aliases.IsDefaultOrEmpty)
            {
                foreach (string alias in entry.Aliases)
                {
                    AddAlias(candidates, alias, entry);
                }
            }
        }

        if (candidates.Count == 0)
        {
            return Array.Empty<EntityMentionMatch>();
        }

        SortCandidates(candidates);
        var matches = new List<EntityMentionMatch>();
        Scan(normalizedText, candidates, matches, CancellationToken.None);
        return matches;
    }

    public bool TryFindBoundedMentions(
        IReadOnlyList<string> queryParts,
        IReadOnlyList<EntityDictionaryEntry> dictionary,
        int maxDictionaryEntries,
        CancellationToken cancellationToken,
        out IReadOnlyList<EntityMentionMatch> matches)
    {
        matches = Array.Empty<EntityMentionMatch>();
        cancellationToken.ThrowIfCancellationRequested();
        if (maxDictionaryEntries < 1 || dictionary.Count > maxDictionaryEntries)
        {
            return false;
        }

        int length = 0;
        if (queryParts.Count > Query.AstQueryParser.MaxLeafTerms)
        {
            return false;
        }

        var texts = new List<string>(queryParts.Count);
        foreach (string part in queryParts)
        {
            if (part.Length > TickerSearchTextNormalizer.MaxRawQueryLength)
            {
                return false;
            }

            string text = TickerSearchTextNormalizer.NormalizeText(part);
            length += text.Length;
            if (length > TickerSearchTextNormalizer.MaxNormalizedQueryLength)
            {
                return false;
            }

            if (text.Length > 0)
            {
                texts.Add(text);
            }
        }

        var candidates = new List<(string Alias, EntityDictionaryEntry Entry)>();
        foreach (EntityDictionaryEntry entry in dictionary)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.CanonicalName.Length > TickerSearchTextNormalizer.MaxRawQueryLength
                || (!entry.Aliases.IsDefault && entry.Aliases.Length > EntityDictionaryEntry.MaxAliasCount))
            {
                return false;
            }

            AddAlias(candidates, entry.CanonicalName, entry, texts);
            if (entry.Aliases.IsDefaultOrEmpty)
            {
                continue;
            }

            foreach (string alias in entry.Aliases)
            {
                if (alias is not null && alias.Length > EntityDictionaryEntry.MaxAliasLength)
                {
                    return false;
                }

                AddAlias(candidates, alias, entry, texts);
            }
        }

        SortCandidates(candidates);
        var found = new List<EntityMentionMatch>();
        foreach (string text in texts)
        {
            Scan(text, candidates, found, cancellationToken);
        }

        matches = found;
        return true;
    }

    private static void SortCandidates(List<(string Alias, EntityDictionaryEntry Entry)> candidates) =>
        candidates.Sort(static (a, b) =>
        {
            int cmp = b.Alias.Length.CompareTo(a.Alias.Length);
            if (cmp != 0) return cmp;
            cmp = b.Entry.IsRegistered.CompareTo(a.Entry.IsRegistered);
            if (cmp != 0) return cmp;
            cmp = b.Entry.EntityKindRank.CompareTo(a.Entry.EntityKindRank);
            if (cmp != 0) return cmp;
            return StringComparer.Ordinal.Compare(a.Entry.EntityId, b.Entry.EntityId);
        });

    private static void Scan(
        string normalizedText,
        List<(string Alias, EntityDictionaryEntry Entry)> candidates,
        List<EntityMentionMatch> matches,
        CancellationToken cancellationToken)
    {
        int pos = 0;
        while (pos < normalizedText.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EntityMentionMatch? best = null;
            foreach ((string alias, EntityDictionaryEntry entry) in candidates)
            {
                if (pos + alias.Length > normalizedText.Length)
                {
                    continue;
                }

                if (!normalizedText.AsSpan(pos, alias.Length).Equals(alias.AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!PassesAsciiBoundary(normalizedText, pos, alias.Length))
                {
                    continue;
                }

                if (entry.RequiresContextGuard && !HasContextAnchor(normalizedText, pos, alias.Length))
                {
                    continue;
                }

                best = new EntityMentionMatch(entry, pos, alias.Length, alias);
                break;
            }

            if (best is not null)
            {
                matches.Add(best);
                pos += best.Length;
            }
            else
            {
                pos++;
            }
        }

    }

    private static void AddAlias(
        List<(string Alias, EntityDictionaryEntry Entry)> list,
        string? raw,
        EntityDictionaryEntry entry,
        IReadOnlyList<string>? relevantTexts = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        string norm = TickerSearchTextNormalizer.NormalizeText(raw).Trim();
        if (norm.Length == 0)
        {
            return;
        }

        if (relevantTexts is not null)
        {
            // An alias absent as an ordinal substring cannot win any resolver comparison.
            bool present = false;
            foreach (string text in relevantTexts)
            {
                if (text.Contains(norm, StringComparison.OrdinalIgnoreCase))
                {
                    present = true;
                    break;
                }
            }

            if (!present)
            {
                return;
            }
        }

        list.Add((norm, entry));
    }

    private static bool PassesAsciiBoundary(string text, int start, int length)
    {
        if (IsAsciiAlphaNum(text[start]) && start > 0 && IsAsciiAlphaNum(text[start - 1]))
        {
            return false;
        }

        int end = start + length;
        if (IsAsciiAlphaNum(text[end - 1]) && end < text.Length && IsAsciiAlphaNum(text[end]))
        {
            return false;
        }

        return true;
    }

    private static bool IsAsciiAlphaNum(char c) =>
        (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

    private static bool HasContextAnchor(string text, int start, int length)
    {
        int windowStart = Math.Max(0, start - ContextGuardWindowChars);
        int windowEnd = Math.Min(text.Length, start + length + ContextGuardWindowChars);
        ReadOnlySpan<char> window = text.AsSpan(windowStart, windowEnd - windowStart);

        foreach (string anchor in ContextGuardAnchors)
        {
            if (window.IndexOf(anchor.AsSpan(), StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }
}