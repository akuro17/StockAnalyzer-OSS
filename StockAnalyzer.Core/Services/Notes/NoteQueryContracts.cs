using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Notes;

[Flags]
public enum NoteTraversalFlags
{
    None = 0,
    DepthExceeded = 1,
    Cycle = 2,
    Unsupported = 4,
}

public sealed record NoteTraversalResult(IReadOnlyList<Note> Items, NoteTraversalFlags Flags)
{
    internal static readonly NoteTraversalResult Empty = new(Array.Empty<Note>(), NoteTraversalFlags.None);
    internal static readonly NoteTraversalResult Unsupported = new(Array.Empty<Note>(), NoteTraversalFlags.Unsupported);
}

public enum NoteDeletionScope
{
    ActiveOnly = 0,
    DeletedOnly = 1,
    All = 2,
}

public enum NoteTextMatchMode
{
    All = 0,
    Any = 1,
}

public enum NoteQuerySortOrder
{
    PinnedThenNewest = 0,
    NewestFirst = 1,
}

public enum NoteTickerFilterScope
{
    All = 0,
    UntickeredOnly = 1,
    SpecificTickers = 2,
    RegisteredTagsOnly = 3,
}

public enum NoteCountMode
{
    None = 0,
    ExactTotal = 1,
}

public enum NoteContextMode
{
    TimelineRootsWithDescendants = 0,
    FlatOnly = 1,
}

public sealed record NoteQueryCursor(bool IsPinned, long CreatedAtUtcTicks, string Id);

/// <summary>
/// Immutable query criteria for <c>INoteQueryService</c>.
/// All active ticker dimensions (<see cref="ScopeTickers"/>, <see cref="RegisteredTagTickers"/>,
/// <see cref="SelectedTickers"/>, <see cref="CanonicalTicker"/>) are combined with logical AND;
/// when <see cref="TickerFilterScope"/> is <see cref="NoteTickerFilterScope.UntickeredOnly"/>,
/// <c>CanonicalTicker IS NULL</c> is strictly enforced alongside any other constraints.
/// </summary>
public sealed record NoteQueryCriteria
{
    public ImmutableHashSet<string>? ScopeTickers { get; init; }

    public ImmutableHashSet<string>? RegisteredTagTickers { get; init; }

    public ImmutableHashSet<string>? SelectedTickers { get; init; }

    public NoteTickerFilterScope TickerFilterScope { get; init; } = NoteTickerFilterScope.All;

    public string? CanonicalTicker { get; init; }

    public DateTime? PeriodStartInclusive { get; init; }

    public DateTime? PeriodEndInclusive { get; init; }

    public DateTime? UpdatedAfterExclusive { get; init; }

    public string? NormalizedHashtag { get; init; }

    public ImmutableArray<string> NormalizedSearchTerms { get; init; } = ImmutableArray<string>.Empty;

    public NoteTextMatchMode TextMatchMode { get; init; } = NoteTextMatchMode.All;

    public NoteDeletionScope DeletionScope { get; init; } = NoteDeletionScope.ActiveOnly;

    public NoteQuerySortOrder SortOrder { get; init; } = NoteQuerySortOrder.PinnedThenNewest;

    public NoteCountMode CountMode { get; init; } = NoteCountMode.None;

    public NoteContextMode ContextMode { get; init; } = NoteContextMode.TimelineRootsWithDescendants;

    public int PageSize { get; init; } = 50;

    public int Offset { get; init; }

    public NoteQueryCursor? Cursor { get; init; }

    public int? ShortKeywordScanRowLimit { get; init; }
}

public sealed record NotePageResult(
    IReadOnlyList<Note> Items,
    IReadOnlyList<Note> Descendants,
    NoteQueryCursor? NextCursor,
    bool HasMore,
    int? TotalMatchedCount,
    bool IsSearchTruncated);

public sealed record NoteLatestBodyProjection(
    string CanonicalTicker,
    string Body,
    long CreatedAtUtcTicks);

public sealed record CatalystQueryCriteria(
    string? CanonicalTicker,
    DateOnly FromDateInclusive,
    DateOnly ToDateInclusive,
    NoteDeletionScope DeletionScope = NoteDeletionScope.ActiveOnly);
