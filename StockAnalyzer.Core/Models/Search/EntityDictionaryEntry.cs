using System;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.Search;

public sealed record EntityDictionaryEntry(
    int SchemaVersion,
    string EntityId,
    string? CanonicalSymbol,
    string CanonicalName,
    EntityKind EntityKind,
    ImmutableArray<string> Aliases,
    string? EdinetCode,
    string? SecurityCode,
    bool IsRegistered,
    int MentionCount,
    bool RequiresContextGuard,
    string Source,
    DateTime UpdatedAtUtc)
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxAliasCount = 64;
    public const int MaxAliasLength = 64;

    public int EntityKindRank => (int)EntityKind;
}