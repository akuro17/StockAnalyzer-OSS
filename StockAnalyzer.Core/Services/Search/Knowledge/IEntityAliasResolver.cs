using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search.Knowledge;

public sealed record EntityMentionMatch(
    EntityDictionaryEntry Entity,
    int StartIndex,
    int Length,
    string MatchedAlias);

public interface IEntityAliasResolver
{
    IReadOnlyList<EntityMentionMatch> FindMentions(string text, IReadOnlyList<EntityDictionaryEntry> dictionary);

    /// <summary>Returns false with no partial mentions if the query or dictionary work bounds cannot be honored.</summary>
    bool TryFindBoundedMentions(
        IReadOnlyList<string> queryParts,
        IReadOnlyList<EntityDictionaryEntry> dictionary,
        int maxDictionaryEntries,
        CancellationToken cancellationToken,
        out IReadOnlyList<EntityMentionMatch> matches);
}