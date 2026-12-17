using System.Collections.Immutable;
using System.Text.Json;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_search_notes: the user's Ticker Notes (the investment journal) filtered by words, ticker, hashtag and creation date, newest first (owner decision U-08).
/// Words are matched as plain text, case-insensitively, as the Notes filter of the application does (<see cref="NoteFilterEngine"/>): <c>%</c>, <c>_</c> and <c>\</c> mean themselves.
/// Read-only: the database is opened read-only and the notes in the trash are never returned.
/// </summary>
internal sealed class SearchNotesTool : IMcpTool
{
    private const string QueryArgument = "query";
    private const string MatchModeArgument = "matchMode";
    private const string TickerArgument = "ticker";
    private const string HashtagArgument = "hashtag";
    private const string CreatedFromArgument = "createdFrom";
    private const string CreatedToArgument = "createdTo";
    private const string UpdatedAfterArgument = "updatedAfter";
    private const string OffsetArgument = "offset";
    private const string LimitArgument = "limit";
    private const string IncludeParentContextArgument = "includeParentContext";
    private const string SnippetOnlyArgument = "snippetOnly";
    private const string MatchAll = "All";
    private const string MatchAny = "Any";

    /// <summary>The most words one query may hold; more is LIMIT_EXCEEDED (the words are never cut).</summary>
    internal const int MaxQueryWords = 10;

    private readonly INoteQueryService _queryService;
    private readonly McpLimits _limits;
    private readonly bool _compactDefaults;

    public SearchNotesTool(INoteQueryService queryService, McpLimits limits, bool compactDefaults = false)
    {
        _queryService = queryService ?? throw new ArgumentNullException(nameof(queryService));
        _limits = limits;
        _compactDefaults = compactDefaults;
    }

    public string Name => "sa_search_notes";

    public string Description =>
        $"Searches the user's Ticker Notes (up to {MaxQueryWords} query words, newest first). " +
        $"{MatchModeArgument} ({MatchAll}/{MatchAny}), {TickerArgument}, {HashtagArgument}, date bounds, {IncludeParentContextArgument}, and {SnippetOnlyArgument} filter and shape results. " +
        $"Excludes trash; read-only. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? CompactUsageHint => "Pass snippetOnly: true, includeParentContext: false, or a smaller limit.";

    public string? ExampleArgumentsJson => "{\"query\":\"earnings guidance\",\"matchMode\":\"All\",\"ticker\":\"7203-T\",\"limit\":20}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(QueryArgument, $"Words to find in the note text, separated by white space (at most {MaxQueryWords}); plain text, case-insensitive.")
        .String(MatchModeArgument, $"{MatchAll}: every word must be in the note. {MatchAny}: at least one. Default {MatchAll}.", allowedValues: new[] { MatchAll, MatchAny })
        .String(TickerArgument, "Only notes whose related ticker is this symbol.")
        .String(HashtagArgument, "Only notes carrying this hashtag (with or without '#', case-insensitive).")
        .String(CreatedFromArgument, $"First creation date to include ({ToolJson.DateFormat}).")
        .String(CreatedToArgument, $"Last creation date to include ({ToolJson.DateFormat}).")
        .String(UpdatedAfterArgument, "Notes with UpdatedAt > local yyyy-MM-dd[THH:mm:ss[.f]].")
        .Integer(OffsetArgument, "Matches to skip. Default 0.", defaultValue: 0, minimum: 0)
        .Integer(LimitArgument, $"Most notes returned. Default and maximum {_limits.MaxReturnedNotes}.", defaultValue: _limits.MaxReturnedNotes, minimum: 1, maximum: _limits.MaxReturnedNotes)
        .Boolean(IncludeParentContextArgument, "true adds a preview of the replied-to and the quoted note. Default false.")
        .Boolean(SnippetOnlyArgument, $"true caps note body at {NoteToolSupport.BodySnippetMaxChars} characters and adds bodyTruncated. Default {(_compactDefaults ? "true" : "false")}.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string[] words = (ToolArgs.String(arguments, QueryArgument) ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (words.Length > MaxQueryWords)
        {
            throw new ToolException(ToolErrorCodes.LimitExceeded, $"At most {MaxQueryWords} words per query.", QueryArgument, $"Use {MaxQueryWords} or fewer words.");
        }

        bool matchAll = !string.Equals(ToolArgs.String(arguments, MatchModeArgument), MatchAny, StringComparison.Ordinal);
        string? ticker = ToolArgs.String(arguments, TickerArgument) is { } tickerText ? SymbolResolver.Canonical(tickerText, TickerArgument, allowSynthetic: false) : null;
        string? hashtag = ToolArgs.String(arguments, HashtagArgument)?.Trim().TrimStart('#', '\uFF03');
        if (hashtag is { Length: 0 })
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{HashtagArgument}' is empty.", HashtagArgument);
        }

        DateOnly? from = ToolArgs.Date(arguments, CreatedFromArgument);
        DateOnly? to = ToolArgs.Date(arguments, CreatedToArgument);
        if (from > to)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{CreatedFromArgument}' is after '{CreatedToArgument}'.", CreatedFromArgument);
        }

        DateTime? updatedAfter = ToolArgs.LocalDateTime(arguments, UpdatedAfterArgument);
        int offset = ToolArgs.NonNegativeWithin(arguments, OffsetArgument, 0, int.MaxValue);
        int limit = ToolArgs.PositiveWithin(arguments, LimitArgument, _limits.MaxReturnedNotes, _limits.MaxReturnedNotes);
        bool includeContext = ToolArgs.Boolean(arguments, IncludeParentContextArgument) ?? false;
        bool snippetOnly = ToolArgs.Boolean(arguments, SnippetOnlyArgument) ?? _compactDefaults;

        var criteria = new NoteQueryCriteria
        {
            CanonicalTicker = ticker,
            NormalizedHashtag = hashtag,
            PeriodStartInclusive = from?.ToDateTime(TimeOnly.MinValue),
            PeriodEndInclusive = to?.ToDateTime(TimeOnly.MaxValue),
            UpdatedAfterExclusive = updatedAfter,
            NormalizedSearchTerms = ImmutableArray.CreateRange(words),
            TextMatchMode = matchAll ? NoteTextMatchMode.All : NoteTextMatchMode.Any,
            DeletionScope = NoteDeletionScope.ActiveOnly,
            SortOrder = NoteQuerySortOrder.NewestFirst,
            CountMode = NoteCountMode.ExactTotal,
            ContextMode = NoteContextMode.FlatOnly,
            PageSize = limit,
            Offset = offset,
            ShortKeywordScanRowLimit = NoteQueryService.DefaultShortKeywordScanRowLimit,
        };

        NotePageResult page = await NoteToolSupport.ReadAsync(() => _queryService.QueryPageAsync(criteria, cancellationToken)).ConfigureAwait(false);
        IReadOnlyList<Note> returned = page.Items;
        IReadOnlyDictionary<Guid, Note>? context = includeContext
            ? await LoadContextAsync(returned, cancellationToken).ConfigureAwait(false)
            : null;
        int totalMatched = page.TotalMatchedCount ?? returned.Count;

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString(MatchModeArgument, matchAll ? MatchAll : MatchAny);
            writer.WriteNumber("totalMatched", totalMatched);
            writer.WriteNumber("returnedCount", returned.Count);
            if (offset > 0)
            {
                writer.WriteNumber(OffsetArgument, offset);
            }

            writer.WriteNumber(LimitArgument, limit);
            writer.WriteBoolean("truncated", page.HasMore || totalMatched > offset + returned.Count);
            if (page.IsSearchTruncated)
            {
                writer.WriteBoolean("isSearchTruncated", true);
            }

            writer.WriteStartArray("notes");
            foreach (Note note in returned)
            {
                NoteToolSupport.WriteNote(writer, note, context, snippetOnly, words);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    private async Task<IReadOnlyDictionary<Guid, Note>> LoadContextAsync(IEnumerable<Note> notes, CancellationToken cancellationToken)
    {
        Guid[] ids = notes
            .SelectMany(n => new[] { n.ParentNoteId, n.QuotedNoteId })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, Note>();
        }

        IReadOnlyList<Note> loaded = await NoteToolSupport.ReadAsync(() => _queryService.GetByIdsAsync(ids, cancellationToken)).ConfigureAwait(false);
        return loaded.ToDictionary(n => n.Id);
    }
}
