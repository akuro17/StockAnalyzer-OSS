#nullable enable
using System;
using System.Collections.Immutable;
using System.Threading;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class EntityAliasResolverTests
{
    private static readonly DateTime NowUtc = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void BoundedMentions_RetainLegacyWinnerAndRefuseWorkBeyondCeiling()
    {
        var baseEntity = new EntityDictionaryEntry(1, "U:z", null, "Alpha", EntityKind.UnlistedCompany, ImmutableArray<string>.Empty,
            null, null, false, 0, false, "fixture", NowUtc);
        var dictionary = new[]
        {
            baseEntity,
            baseEntity with { EntityId = "U:a" },
            baseEntity with { EntityId = "R:1", CanonicalName = "Beta", IsRegistered = true },
            baseEntity with { EntityId = "U:b", CanonicalName = "Beta" },
        };
        var resolver = new EntityAliasResolver();
        string text = "ALPHA Beta";
        var legacy = resolver.FindMentions(text, dictionary);
        Assert.True(resolver.TryFindBoundedMentions(new[] { text }, dictionary, 4, CancellationToken.None, out var bounded));
        Assert.Equal(legacy, bounded);
        Assert.Equal("U:a", bounded[0].Entity.EntityId);
        Assert.True(bounded[1].Entity.IsRegistered);
        Assert.False(resolver.TryFindBoundedMentions(new[] { text }, dictionary, 3, CancellationToken.None, out var capped));
        Assert.Empty(capped);
        Assert.False(resolver.TryFindBoundedMentions(new[] { new string('a', 257) }, dictionary, 4, CancellationToken.None, out var longQuery));
        Assert.Empty(longQuery);
    }

    [Fact]
    public void FindMentions_RespectsAsciiWordBoundaryAndContextGuard()
    {
        var guarded = new EntityDictionaryEntry(
            1, "UNREG:ai_corp", null, "AI", EntityKind.UnlistedCompany,
            ImmutableArray<string>.Empty, null, null, false, 0, RequiresContextGuard: true, "manual", NowUtc);

        var resolver = new EntityAliasResolver();

        // Embedded in ASCII word "RAIL" -> must not match
        Assert.Empty(resolver.FindMentions("RAIL transport", new[] { guarded }));

        // Standalone without anchor -> blocked by context guard
        Assert.Empty(resolver.FindMentions("AI technology trends", new[] { guarded }));

        // Standalone with anchor "\u682a\u5f0f\u4f1a\u793e" within 15 chars -> matches
        var matches = resolver.FindMentions("\u682a\u5f0f\u4f1a\u793eAI\u306e\u7814\u7a76", new[] { guarded });
        EntityMentionMatch m = Assert.Single(matches);
        Assert.Equal("UNREG:ai_corp", m.Entity.EntityId);
    }
}