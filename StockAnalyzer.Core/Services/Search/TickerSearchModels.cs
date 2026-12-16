using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search;

public enum TickerSearchField
{
    Symbol,
    ShortName,
    LongName,
    Sector,
    Industry,
    LongBusinessSummary,
    Tag,
    Reminder,
    Notes,
    Hashtags,
    NotesCache
}

public static class TickerSearchFieldNames
{
    public const string Symbol = "symbol";
    public const string ShortName = "shortName";
    public const string LongName = "longName";
    public const string Sector = "sector";
    public const string Industry = "industry";
    public const string LongBusinessSummary = "longBusinessSummary";
    public const string Tag = "tag";
    public const string Reminder = "reminder";
    public const string Notes = "notes";
    public const string Hashtags = "hashtags";
    public const string NotesCache = "notesCache";

    public static readonly ImmutableArray<TickerSearchField> DefaultFields =
        ImmutableArray.Create(
            TickerSearchField.Symbol,
            TickerSearchField.ShortName,
            TickerSearchField.LongName,
            TickerSearchField.Sector,
            TickerSearchField.Industry,
            TickerSearchField.LongBusinessSummary,
            TickerSearchField.Tag,
            TickerSearchField.Reminder);

    public static readonly ImmutableArray<TickerSearchField> AllFields =
        ImmutableArray.Create(
            TickerSearchField.Symbol,
            TickerSearchField.ShortName,
            TickerSearchField.LongName,
            TickerSearchField.Sector,
            TickerSearchField.Industry,
            TickerSearchField.LongBusinessSummary,
            TickerSearchField.Tag,
            TickerSearchField.Reminder,
            TickerSearchField.Notes,
            TickerSearchField.Hashtags);

    public static readonly ImmutableArray<TickerSearchField> SnippetPriorityOrder =
        ImmutableArray.Create(
            TickerSearchField.LongBusinessSummary,
            TickerSearchField.Notes,
            TickerSearchField.NotesCache,
            TickerSearchField.Reminder,
            TickerSearchField.LongName,
            TickerSearchField.ShortName,
            TickerSearchField.Sector,
            TickerSearchField.Industry,
            TickerSearchField.Tag,
            TickerSearchField.Hashtags,
            TickerSearchField.Symbol);

    public static readonly ImmutableArray<string> AllJsonNames =
        ImmutableArray.Create(
            Symbol,
            ShortName,
            LongName,
            Sector,
            Industry,
            LongBusinessSummary,
            Tag,
            Reminder,
            Notes,
            Hashtags);

    public static string ToJsonName(TickerSearchField field) => field switch
    {
        TickerSearchField.Symbol => Symbol,
        TickerSearchField.ShortName => ShortName,
        TickerSearchField.LongName => LongName,
        TickerSearchField.Sector => Sector,
        TickerSearchField.Industry => Industry,
        TickerSearchField.LongBusinessSummary => LongBusinessSummary,
        TickerSearchField.Tag => Tag,
        TickerSearchField.Reminder => Reminder,
        TickerSearchField.Notes => Notes,
        TickerSearchField.Hashtags => Hashtags,
        TickerSearchField.NotesCache => NotesCache,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Unsupported ticker search field.")
    };

    /// <summary>
    /// Parses one of the 10 closed-set MCP JSON field names using strict Ordinal matching.
    /// Internal GUI-only fields such as NotesCache are intentionally excluded.
    /// </summary>
    public static bool TryParse(string? name, out TickerSearchField field)
    {
        switch (name)
        {
            case Symbol:
                field = TickerSearchField.Symbol;
                return true;
            case ShortName:
                field = TickerSearchField.ShortName;
                return true;
            case LongName:
                field = TickerSearchField.LongName;
                return true;
            case Sector:
                field = TickerSearchField.Sector;
                return true;
            case Industry:
                field = TickerSearchField.Industry;
                return true;
            case LongBusinessSummary:
                field = TickerSearchField.LongBusinessSummary;
                return true;
            case Tag:
                field = TickerSearchField.Tag;
                return true;
            case Reminder:
                field = TickerSearchField.Reminder;
                return true;
            case Notes:
                field = TickerSearchField.Notes;
                return true;
            case Hashtags:
                field = TickerSearchField.Hashtags;
                return true;
            default:
                field = default;
                return false;
        }
    }
}

public enum TickerSearchMatchMode
{
    All,
    Any
}

public enum TickerSearchSortBy
{
    MatchCount,
    Symbol,
    Relevance
}

public readonly record struct ZeroMatchDiagnosticOptions(
    bool ScopeRestricted,
    int UniverseCount,
    bool NeedsMetadata,
    string MetadataStatus,
    bool NeedsNotes,
    string? NotesStatus,
    MetadataSnapshotIndexStatus IndexStatus,
    int NonEmptyRequestedFieldCount,
    bool CheckOutOfScope,
    int FullRegisteredMatchCount,
    bool AliasDictionaryLoaded,
    int TotalUnregisteredCandidateCount)
{
    public bool HasIncompleteRequestedEvidence { get; init; }
}

public readonly record struct UnregisteredCandidateOptions(
    bool IncludeCandidates,
    int Limit = UnregisteredCandidateOptions.DefaultLimit)
{
    public const int DefaultLimit = 10;
    public const int MaxLimit = 20;
}

public static class ZeroMatchReasonEvaluator
{
    /// <summary>
    /// 5-step mutually exclusive predicate for ZeroMatchReason (Phase 2 Section 3.4).
    /// Returns null when totalMatchCount &gt; 0.
    /// </summary>
    public static ZeroMatchReason? Evaluate(int totalMatchCount, in ZeroMatchDiagnosticOptions options)
    {
        if (totalMatchCount > 0)
        {
            return null;
        }

        if (options.ScopeRestricted && options.UniverseCount == 0)
        {
            return ZeroMatchReason.OutOfScope;
        }

        bool notesBroken = options.NeedsNotes && options.NotesStatus is "missing" or "busy" or "unavailable";
        if ((options.NeedsMetadata && (!string.Equals(options.MetadataStatus, "ok", StringComparison.Ordinal)
                || options.IndexStatus == MetadataSnapshotIndexStatus.UnavailableEmpty))
            || notesBroken || options.HasIncompleteRequestedEvidence || options.NonEmptyRequestedFieldCount == 0)
        {
            return ZeroMatchReason.DataInsufficient;
        }

        if (options.ScopeRestricted && options.CheckOutOfScope && options.FullRegisteredMatchCount > 0)
        {
            return ZeroMatchReason.OutOfScope;
        }

        if (options.AliasDictionaryLoaded && options.TotalUnregisteredCandidateCount > 0)
        {
            return ZeroMatchReason.Unregistered;
        }

        return ZeroMatchReason.NotMentioned;
    }
}

public enum TickerSearchQueryValidationError
{
    None,
    InvalidArgument,
    LimitExceeded
}

public enum MetadataSnapshotIndexStatus
{
    MemoryHit,
    MemoryRebuilt,
    DiskIndexHit,
    DiskIndexStaleFallback,
    DiskIndexCorruptFallback,
    UnavailableEmpty
}

public enum MetadataLongTextMode
{
    Full,
    CompactEvicted
}

public sealed record TickerSearchSnippetOptions
{
    public static TickerSearchSnippetOptions Default { get; } = new();

    public int MaxSnippetsPerTicker { get; init; }

    public int ContextGraphemes { get; init; }

    public int MaxMergedGraphemes { get; init; }

    public int MaxMergedOrigUtf16Units { get; init; }

    public int MaxUtf16Units { get; init; }

    public TickerSearchSnippetOptions(
        int MaxSnippetsPerTicker = 3,
        int ContextGraphemes = 40,
        int MaxMergedGraphemes = 100,
        int MaxMergedOrigUtf16Units = 78,
        int MaxUtf16Units = 80)
    {
        if (MaxSnippetsPerTicker < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxSnippetsPerTicker), "Must be at least 1.");
        }

        if (ContextGraphemes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ContextGraphemes), "Must be non-negative.");
        }

        if (MaxMergedGraphemes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxMergedGraphemes), "Must be at least 1.");
        }

        if (MaxMergedOrigUtf16Units < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxMergedOrigUtf16Units), "Must be at least 1.");
        }

        if (MaxUtf16Units < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxUtf16Units), "Must be at least 1.");
        }

        this.MaxSnippetsPerTicker = MaxSnippetsPerTicker;
        this.ContextGraphemes = ContextGraphemes;
        this.MaxMergedGraphemes = MaxMergedGraphemes;
        this.MaxMergedOrigUtf16Units = MaxMergedOrigUtf16Units;
        this.MaxUtf16Units = MaxUtf16Units;
    }
}

public sealed record TickerSearchQueryParseResult(
    bool IsSuccess,
    TickerSearchQueryValidationError Error,
    string? ErrorMessage,
    ImmutableArray<string> NormalizedTokens,
    string NormalizedQuery)
{
    public static TickerSearchQueryParseResult Success(
        ImmutableArray<string> normalizedTokens,
        string normalizedQuery) =>
        new(
            IsSuccess: true,
            Error: TickerSearchQueryValidationError.None,
            ErrorMessage: null,
            NormalizedTokens: normalizedTokens,
            NormalizedQuery: normalizedQuery);

    public static TickerSearchQueryParseResult Failure(
        TickerSearchQueryValidationError error,
        string errorMessage) =>
        new(
            IsSuccess: false,
            Error: error,
            ErrorMessage: errorMessage,
            NormalizedTokens: ImmutableArray<string>.Empty,
            NormalizedQuery: string.Empty);
}

public sealed record MetadataSnapshotDiagnostics
{
    private readonly DateTime? _maxMetadataLastUpdatedUtc;
    private readonly DateTime? _builtAtUtc;

    public string DirectoryFingerprintSha256 { get; init; }

    public int IndexedFileCount { get; init; }

    public int UnreadableMetadataCount { get; init; }

    public DateTime? MaxMetadataLastUpdatedUtc
    {
        get => _maxMetadataLastUpdatedUtc;
        init
        {
            if (value is { Kind: not DateTimeKind.Utc })
            {
                throw new ArgumentException(
                    "MaxMetadataLastUpdatedUtc must have DateTimeKind.Utc.",
                    nameof(MaxMetadataLastUpdatedUtc));
            }

            _maxMetadataLastUpdatedUtc = value;
        }
    }

    public DateTime? BuiltAtUtc
    {
        get => _builtAtUtc;
        init
        {
            if (value is { Kind: not DateTimeKind.Utc })
            {
                throw new ArgumentException(
                    "BuiltAtUtc must have DateTimeKind.Utc.",
                    nameof(BuiltAtUtc));
            }

            _builtAtUtc = value;
        }
    }

    public MetadataSnapshotIndexStatus IndexStatus { get; init; }

    public MetadataLongTextMode LongTextMode { get; init; }

    public long BuildElapsedMilliseconds { get; init; }

    public MetadataSnapshotDiagnostics(
        string DirectoryFingerprintSha256,
        int IndexedFileCount,
        int UnreadableMetadataCount,
        DateTime? MaxMetadataLastUpdatedUtc,
        DateTime? BuiltAtUtc,
        MetadataSnapshotIndexStatus IndexStatus,
        MetadataLongTextMode LongTextMode,
        long BuildElapsedMilliseconds)
    {
        this.DirectoryFingerprintSha256 = DirectoryFingerprintSha256 ?? string.Empty;
        this.IndexedFileCount = IndexedFileCount;
        this.UnreadableMetadataCount = UnreadableMetadataCount;
        this.MaxMetadataLastUpdatedUtc = MaxMetadataLastUpdatedUtc;
        this.BuiltAtUtc = BuiltAtUtc;
        this.IndexStatus = IndexStatus;
        this.LongTextMode = LongTextMode;
        this.BuildElapsedMilliseconds = BuildElapsedMilliseconds;
    }
}

public sealed record TickerSearchRecord
{
    private readonly DateTime? _metadataLastUpdatedUtc;

    public string CanonicalSymbol { get; init; }

    public string? ShortName { get; init; }

    public string? LongName { get; init; }

    public string? Region { get; init; }

    public string? Sector { get; init; }

    public string? Industry { get; init; }

    public string? Currency { get; init; }

    public string? Tag { get; init; }

    public DateTime? MetadataLastUpdatedUtc
    {
        get => _metadataLastUpdatedUtc;
        init
        {
            if (value is { Kind: not DateTimeKind.Utc })
            {
                throw new ArgumentException(
                    "MetadataLastUpdatedUtc must have DateTimeKind.Utc.",
                    nameof(MetadataLastUpdatedUtc));
            }

            _metadataLastUpdatedUtc = value;
        }
    }

    public bool HasBusinessSummary { get; init; }

    public string? LongBusinessSummary { get; init; }

    public string? Reminder { get; init; }

    public string? NotesCache { get; init; }

    public TickerSearchRecord(
        string CanonicalSymbol,
        string? ShortName,
        string? LongName,
        string? Region,
        string? Sector,
        string? Industry,
        string? Currency,
        string? Tag,
        DateTime? MetadataLastUpdatedUtc,
        bool HasBusinessSummary,
        string? LongBusinessSummary = null,
        string? Reminder = null,
        string? NotesCache = null)
    {
        this.CanonicalSymbol = CanonicalSymbol ?? throw new ArgumentNullException(nameof(CanonicalSymbol));
        this.ShortName = ShortName;
        this.LongName = LongName;
        this.Region = Region;
        this.Sector = Sector;
        this.Industry = Industry;
        this.Currency = Currency;
        this.Tag = Tag;
        this.MetadataLastUpdatedUtc = MetadataLastUpdatedUtc;
        this.HasBusinessSummary = HasBusinessSummary;
        this.LongBusinessSummary = LongBusinessSummary;
        this.Reminder = Reminder;
        this.NotesCache = NotesCache;
    }
}

public sealed class MetadataSearchSnapshot
{
    public static MetadataSearchSnapshot Empty { get; } = new(
        recordsBySymbol: ImmutableDictionary<string, TickerSearchRecord>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
        registeredTags: ImmutableArray<string>.Empty,
        tagToSymbols: ImmutableDictionary<string, ImmutableHashSet<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
        symbolToTags: ImmutableDictionary<string, ImmutableArray<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
        unreadableSymbols: ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase),
        diagnostics: new MetadataSnapshotDiagnostics(
            DirectoryFingerprintSha256: string.Empty,
            IndexedFileCount: 0,
            UnreadableMetadataCount: 0,
            MaxMetadataLastUpdatedUtc: null,
            BuiltAtUtc: null,
            IndexStatus: MetadataSnapshotIndexStatus.UnavailableEmpty,
            LongTextMode: MetadataLongTextMode.Full,
            BuildElapsedMilliseconds: 0));

    public MetadataSearchSnapshot(
        IReadOnlyDictionary<string, TickerSearchRecord> recordsBySymbol,
        ImmutableArray<string> registeredTags,
        IReadOnlyDictionary<string, ImmutableHashSet<string>> tagToSymbols,
        IReadOnlyDictionary<string, ImmutableArray<string>> symbolToTags,
        ImmutableHashSet<string> unreadableSymbols,
        MetadataSnapshotDiagnostics diagnostics)
    {
        if (recordsBySymbol is null)
        {
            throw new ArgumentNullException(nameof(recordsBySymbol));
        }

        if (tagToSymbols is null)
        {
            throw new ArgumentNullException(nameof(tagToSymbols));
        }

        if (symbolToTags is null)
        {
            throw new ArgumentNullException(nameof(symbolToTags));
        }

        RecordsBySymbol = FreezeOrdinalIgnoreCase(recordsBySymbol);
        RegisteredTags = registeredTags.IsDefault ? ImmutableArray<string>.Empty : registeredTags;
        TagToSymbols = FreezeOrdinalIgnoreCase(tagToSymbols);
        SymbolToTags = FreezeOrdinalIgnoreCase(symbolToTags);
        UnreadableSymbols = unreadableSymbols ?? throw new ArgumentNullException(nameof(unreadableSymbols));
        Diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    }

    public IReadOnlyDictionary<string, TickerSearchRecord> RecordsBySymbol { get; }

    public ImmutableArray<string> RegisteredTags { get; }

    public IReadOnlyDictionary<string, ImmutableHashSet<string>> TagToSymbols { get; }

    public IReadOnlyDictionary<string, ImmutableArray<string>> SymbolToTags { get; }

    public ImmutableHashSet<string> UnreadableSymbols { get; }

    public MetadataSnapshotDiagnostics Diagnostics { get; }

    private static ImmutableDictionary<string, TValue> FreezeOrdinalIgnoreCase<TValue>(
        IReadOnlyDictionary<string, TValue> source)
    {
        if (source is ImmutableDictionary<string, TValue> immutable
            && ReferenceEquals(immutable.KeyComparer, StringComparer.OrdinalIgnoreCase))
        {
            return immutable;
        }

        ImmutableDictionary<string, TValue>.Builder builder =
            ImmutableDictionary.CreateBuilder<string, TValue>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, TValue> entry in source)
        {
            builder[entry.Key] = entry.Value;
        }

        return builder.ToImmutable();
    }
}

public sealed record TickerSearchSnippet(
    TickerSearchField Field,
    string FieldName,
    string Text);

[Flags]
public enum AdvancedSearchIssue
{
    None = 0,
    DataUnavailable = 1,
    LimitExceeded = 2,
}

public sealed record TickerSearchMatch(
    string Symbol,
    string? ShortName,
    string? LongName,
    string? Sector,
    string? Industry,
    ImmutableArray<TickerSearchField> MatchedFields,
    int MatchCount,
    int StructuredMatchCount,
    IReadOnlyDictionary<TickerSearchField, int> FieldMatchCounts,
    ImmutableArray<TickerSearchSnippet> Snippets,
    int MatchTier = 1,
    int MinProximityGap = Query.AstQueryEvaluator.NoProximityGapSentinel)
{
    /// <summary>Normalized UTF-16 gap of an actual proximity witness, null when not applicable.</summary>
    public int? MeasuredProximityGap =>
        MinProximityGap == Query.AstQueryEvaluator.NoProximityGapSentinel ? null : MinProximityGap;
}

public sealed record TickerSearchRequest(
    ImmutableArray<string> NormalizedTokens,
    ImmutableArray<TickerSearchField> SearchFields,
    TickerSearchMatchMode MatchMode = TickerSearchMatchMode.All,
    TickerSearchSortBy SortBy = TickerSearchSortBy.MatchCount,
    TickerSearchSnippetOptions? SnippetOptions = null);
