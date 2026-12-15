using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_search_tickers: full-text search across stored ticker metadata (business summary, names,
/// sector, industry, tag, reminder) and optional Ticker Notes / hashtags with bounded context snippets.
/// </summary>
internal sealed class SearchTickersTool : IMcpTool
{
    private const string QueryArgument = "query";
    private const string SearchFieldsArgument = "searchFields";
    private const string MatchModeArgument = "matchMode";
    private const string SortByArgument = "sortBy";
    private const string OffsetArgument = "offset";
    private const string LimitArgument = "limit";
    private const string IncludeSnippetsArgument = "includeSnippets";
    private const string IncludeMatchesArgument = "includeMatches";
    private const string GroupIdArgument = "groupId";

    private const int DefaultLimit = 20;
    private const int MaxLimitWithSnippets = 20;
    private const int MaxLimitWithoutSnippets = 100;
    private const int SnippetShortNameMaxUtf16Units = 64;
    private const int SnippetLongNameMaxUtf16Units = 128;
    private const int SnippetTextMaxUtf16Units = 80;
    private const int SnippetShortNameMaxDualJsonBytes = 480;
    private const int SnippetLongNameMaxDualJsonBytes = 960;
    private const int SnippetTextMaxDualJsonBytes = 600;
    private const string SyntheticUserSeriesPrefix = "USR-";

    private static readonly string ValidFieldsHintList = string.Join(", ", TickerSearchFieldNames.AllJsonNames);

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly IMetadataSearchSnapshotProvider _snapshotProvider;
    private readonly ITickerGroupResolver _groupResolver;
    private readonly IReadOnlyNoteSource _noteSource;
    private readonly McpLimits _limits;
    private readonly McpResultHandleStore _resultHandles;
    private readonly TickerSearchEngine _searchEngine;

    public SearchTickersTool(
        IReadOnlyStockAnalyzerGateway gateway,
        IMetadataSearchSnapshotProvider snapshotProvider,
        ITickerGroupResolver groupResolver,
        IReadOnlyNoteSource noteSource,
        McpLimits limits,
        McpResultHandleStore? resultHandles = null,
        TickerSearchEngine? searchEngine = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
        _groupResolver = groupResolver ?? throw new ArgumentNullException(nameof(groupResolver));
        _noteSource = noteSource ?? throw new ArgumentNullException(nameof(noteSource));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _resultHandles = resultHandles ?? new McpResultHandleStore();
        _searchEngine = searchEngine ?? new TickerSearchEngine();
    }

    public string Name => "sa_search_tickers";

    public string Description =>
        "Full-text ticker search with snippets; use sa_list_tickers to page. Read-only. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? OutputSchemaJson => null;

    public string? CompactUsageHint =>
        "Pass a smaller limit, omit includeSnippets, narrow searchFields, or use includeMatches: false with storeResult: true.";

    public string? ExampleArgumentsJson =>
        "{\"query\":\"semiconductor AI\",\"searchFields\":[\"longBusinessSummary\",\"shortName\"],\"limit\":20,\"includeSnippets\":true}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(QueryArgument, "Query (1..10 tokens).", required: true)
        .StringArray(SearchFieldsArgument, "Fields (default: 8 metadata).", minItems: 1)
        .String(MatchModeArgument, "All or Any.", allowedValues: new[] { "All", "Any" })
        .String(SortByArgument, "matchCount or symbol.", allowedValues: new[] { "matchCount", "symbol" })
        .Integer(OffsetArgument, "Skip count.", defaultValue: 0, minimum: 0)
        .Integer(LimitArgument, "Page size (<=20 w/ snippets).", defaultValue: DefaultLimit, minimum: 1, maximum: MaxLimitWithoutSnippets)
        .Boolean(IncludeSnippetsArgument, "Include snippets.")
        .Boolean(McpResultHandleStore.StoreResultArgument, "Store resultId.")
        .Boolean(IncludeMatchesArgument, "Include matches.")
        .String(GroupIdArgument, "Group guid.")
        .String(McpResultHandleStore.SymbolsFromResultIdArgument, "Prior resultId.")
        .Integer(McpResultHandleStore.ResultOffsetArgument, "Handle offset.", defaultValue: 0, minimum: 0)
        .Integer(McpResultHandleStore.ResultLimitArgument, $"Handle limit (1..{_limits.MaxFilterEvaluationSymbols}).", minimum: 1, maximum: _limits.MaxFilterEvaluationSymbols)
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        // Step 1: Validate and parse query
        string? rawQuery = ToolArgs.String(arguments, QueryArgument);
        TickerSearchQueryParseResult parsedQuery = TickerSearchTextNormalizer.ParseQuery(rawQuery);
        if (!parsedQuery.IsSuccess)
        {
            if (parsedQuery.Error == TickerSearchQueryValidationError.LimitExceeded)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    parsedQuery.ErrorMessage ?? "Query exceeded allowed length or token limits.",
                    QueryArgument,
                    $"Use at most {TickerSearchTextNormalizer.MaxRawQueryLength} raw characters and {TickerSearchTextNormalizer.MaxUniqueTokenCount} unique tokens.");
            }

            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                parsedQuery.ErrorMessage ?? "Invalid search query.",
                QueryArgument,
                $"Provide 1..{TickerSearchTextNormalizer.MaxUniqueTokenCount} non-empty tokens (each up to {TickerSearchTextNormalizer.MaxTokenLength} NFKC characters).");
        }

        // Step 2: Validate searchFields (closed set of 10, Ordinal, deduplicated)
        ImmutableArray<TickerSearchField> searchFields = ReadSearchFields(arguments);
        if (searchFields.Length == 1
            && searchFields[0] == TickerSearchField.Hashtags
            && TickerSearchTextNormalizer.PrepareHashtagTokens(parsedQuery.NormalizedTokens).IsEmpty)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "Query has no searchable hashtag tokens after trimming leading '#'.",
                QueryArgument,
                "Include at least one non-'#' character in query when searching only hashtags.");
        }

        // Step 3: Validate matchMode, sortBy, offset, includeSnippets, storeResult, includeMatches, limit
        (TickerSearchMatchMode matchMode, string matchModeText) = ReadMatchMode(arguments);
        (TickerSearchSortBy sortBy, string sortByText) = ReadSortBy(arguments);

        long rawOffset = ToolArgs.Integer(arguments, OffsetArgument) ?? 0;
        if (rawOffset < 0 || rawOffset > int.MaxValue)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{OffsetArgument}' must be between 0 and {int.MaxValue}.",
                OffsetArgument);
        }

        int offset = (int)rawOffset;
        bool includeSnippets = ToolArgs.Boolean(arguments, IncludeSnippetsArgument) ?? false;
        bool storeResult = ToolArgs.Boolean(arguments, McpResultHandleStore.StoreResultArgument) ?? false;
        bool includeMatches = ToolArgs.Boolean(arguments, IncludeMatchesArgument) ?? true;

        if (!includeMatches && !storeResult)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{IncludeMatchesArgument}' false requires '{McpResultHandleStore.StoreResultArgument}' true.",
                IncludeMatchesArgument,
                $"Set {McpResultHandleStore.StoreResultArgument} to true, or omit {IncludeMatchesArgument}.");
        }

        if (!includeMatches && includeSnippets)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{IncludeSnippetsArgument}' cannot be true when '{IncludeMatchesArgument}' is false.",
                IncludeSnippetsArgument,
                $"Set {IncludeSnippetsArgument} to false or set {IncludeMatchesArgument} to true.");
        }

        int maxLimit = includeSnippets ? MaxLimitWithSnippets : MaxLimitWithoutSnippets;
        int limit = ReadLimit(arguments, maxLimit, includeSnippets);

        // Step 4: Validate groupId / symbolsFromResultId exclusivity and slice arguments
        string? groupIdRaw = ToolArgs.String(arguments, GroupIdArgument)?.Trim();
        string? resultIdRaw = ToolArgs.String(arguments, McpResultHandleStore.SymbolsFromResultIdArgument)?.Trim();
        if (groupIdRaw is not null && resultIdRaw is not null)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{GroupIdArgument}' and '{McpResultHandleStore.SymbolsFromResultIdArgument}' cannot be combined.",
                McpResultHandleStore.SymbolsFromResultIdArgument,
                $"Specify either {GroupIdArgument} or {McpResultHandleStore.SymbolsFromResultIdArgument}, or neither for all registered tickers.");
        }

        (int sliceOffset, int? sliceLimit) = McpResultHandleStore.ReadSliceArguments(arguments, resultIdRaw, 1, _limits.MaxFilterEvaluationSymbols);

        // Step 5: Storage loading & search execution
        long startTimestamp = Stopwatch.GetTimestamp();
        var warnings = new List<string>();

        ResolvedUniverse universe = await ResolveUniverseAsync(groupIdRaw, resultIdRaw, sliceOffset, sliceLimit, warnings, cancellationToken).ConfigureAwait(false);

        bool needsNotes = false;
        bool needsMetadata = false;
        bool needsMetadataLongText = false;
        foreach (TickerSearchField field in searchFields)
        {
            if (field is TickerSearchField.Notes or TickerSearchField.Hashtags)
            {
                needsNotes = true;
            }
            else
            {
                needsMetadata = true;
                if (field is TickerSearchField.LongBusinessSummary or TickerSearchField.Reminder)
                {
                    needsMetadataLongText = true;
                }
            }
        }

        MetadataSearchSnapshot snapshot = MetadataSearchSnapshot.Empty;
        string metadataStatus;
        try
        {
            snapshot = await _gateway.GetMetadataSearchSnapshotAsync(cancellationToken).ConfigureAwait(false);
            metadataStatus = "ok";
        }
        catch (DataUnavailableException)
        {
            metadataStatus = "unavailable";
            if (needsMetadata && !needsNotes)
            {
                throw MetadataUnavailable();
            }
        }

        if (metadataStatus == "ok" && snapshot.UnreadableSymbols.Count > 0)
        {
            warnings.Add($"{snapshot.UnreadableSymbols.Count} metadata file(s) were unreadable and skipped.");
        }

        string? notesStatus = null;
        IReadOnlyList<Note>? notes = null;
        bool partialResult = false;
        if (needsNotes)
        {
            if (_noteSource is SqliteReadOnlyNoteSource sqlite && !sqlite.DatabaseFileExists)
            {
                notesStatus = "missing";
                notes = Array.Empty<Note>();
            }
            else
            {
                try
                {
                    notes = await _noteSource.GetActiveNotesAsync(cancellationToken).ConfigureAwait(false);
                    notesStatus = "ok";
                }
                catch (DataUnavailableException ex) when (ex.IsBusy)
                {
                    notesStatus = "busy";
                    if (!needsMetadata || metadataStatus == "unavailable")
                    {
                        throw new ToolException(
                            ToolErrorCodes.ServerBusy,
                            "Ticker notes database is temporarily busy.",
                            hint: "Retry in a moment.");
                    }

                    partialResult = true;
                    warnings.Add("Ticker notes database was temporarily busy; results reflect metadata fields only (matchMode 'All' may under-match).");
                }
                catch (DataUnavailableException)
                {
                    notesStatus = "unavailable";
                    if (!needsMetadata || metadataStatus == "unavailable")
                    {
                        throw new ToolException(
                            ToolErrorCodes.DataUnavailable,
                            "Ticker notes database is temporarily unreadable.",
                            hint: "Retry in a moment.");
                    }

                    partialResult = true;
                    warnings.Add("Ticker notes database was unavailable; results reflect metadata fields only (matchMode 'All' may under-match).");
                }
            }
        }

        if (needsMetadata && metadataStatus == "unavailable")
        {
            partialResult = true;
            warnings.Add("Stored metadata was unavailable; results reflect notes fields only (matchMode 'All' may under-match).");
        }

        var searchRequest = new TickerSearchRequest(
            NormalizedTokens: parsedQuery.NormalizedTokens,
            SearchFields: searchFields,
            MatchMode: matchMode,
            SortBy: sortBy,
            SnippetOptions: null);

        bool useCompactStreaming = metadataStatus == "ok"
            && needsMetadataLongText
            && snapshot.Diagnostics.LongTextMode == MetadataLongTextMode.CompactEvicted
            && universe.Symbols.Count > 0;

        Dictionary<string, IReadOnlyList<Note>>? notesBySymbol =
            notes is { Count: > 0 } && (useCompactStreaming || (includeMatches && includeSnippets))
                ? GroupNotesBySymbol(notes)
                : null;

        var streamingUnreadableSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ImmutableArray<TickerSearchMatch> allMatches = useCompactStreaming
            ? await SearchWithCompactStreamingAsync(universe.Symbols, snapshot, searchRequest, notesBySymbol, streamingUnreadableSymbols, cancellationToken).ConfigureAwait(false)
            : _searchEngine.Search(universe.Symbols, snapshot.RecordsBySymbol, searchRequest, notes, cancellationToken);

        string? storedResultId = storeResult
            ? _resultHandles.Store(Name, allMatches.Select(m => m.Symbol).ToArray()).ResultId
            : null;

        List<TickerSearchMatch> page = includeMatches
            ? allMatches.Skip(offset).Take(limit).ToList()
            : new List<TickerSearchMatch>();

        Dictionary<string, ImmutableArray<TickerSearchSnippet>>? snippetsBySymbol = null;
        if (includeMatches && includeSnippets && page.Count > 0)
        {
            snippetsBySymbol = await ExtractPageSnippetsAsync(
                page,
                snapshot,
                searchRequest with { SnippetOptions = TickerSearchSnippetOptions.Default },
                notesBySymbol,
                useCompactStreaming,
                streamingUnreadableSymbols,
                cancellationToken).ConfigureAwait(false);
        }

        if (streamingUnreadableSymbols.Count > 0)
        {
            warnings.Add($"{streamingUnreadableSymbols.Count} metadata file(s) were unreadable during long-text streaming and skipped.");
        }

        CoverageSummary coverage = ComputeCoverage(universe.Symbols, snapshot, streamingUnreadableSymbols);
        long elapsedMs = Math.Max(0L, (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
        string[] searchFieldJsonNames = searchFields.Select(TickerSearchFieldNames.ToJsonName).ToArray();
        string indexStatusText = FormatIndexStatus(snapshot.Diagnostics.IndexStatus);

        return BuildUtf8Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("query", parsedQuery.NormalizedQuery);
            ToolJson.WriteStringArray(writer, "normalizedTokens", parsedQuery.NormalizedTokens);
            ToolJson.WriteStringArray(writer, "searchFields", searchFieldJsonNames);
            writer.WriteString("matchMode", matchModeText);
            writer.WriteString("sortBy", sortByText);

            writer.WriteStartObject("universe");
            writer.WriteString("kind", universe.Kind);
            if (universe.GroupId is not null)
            {
                writer.WriteString("groupId", universe.GroupId);
            }

            writer.WriteNumber("evaluatedCount", universe.Symbols.Count);
            writer.WriteEndObject();

            writer.WriteNumber("totalMatchCount", allMatches.Length);
            writer.WriteNumber("offset", offset);
            writer.WriteNumber("limit", limit);
            writer.WriteNumber("returnedCount", page.Count);
            writer.WriteBoolean("hasMore", includeMatches && (long)offset + page.Count < allMatches.Length);
            writer.WriteBoolean("partialResult", partialResult);

            writer.WriteStartObject("sourceStatuses");
            writer.WriteString("metadata", metadataStatus);
            if (notesStatus is not null)
            {
                writer.WriteString("notes", notesStatus);
            }

            writer.WriteEndObject();

            writer.WriteString("indexStatus", indexStatusText);
            writer.WriteNumber("elapsedMs", elapsedMs);

            writer.WriteStartObject("metadataCoverage");
            writer.WriteNumber("universeCount", coverage.UniverseCount);
            writer.WriteNumber("withMetadataCount", coverage.WithMetadataCount);
            writer.WriteNumber("withBusinessSummaryCount", coverage.WithBusinessSummaryCount);
            writer.WriteNumber("withTagCount", coverage.WithTagCount);
            writer.WriteNumber("withReminderCount", coverage.WithReminderCount);
            writer.WriteNumber("indexedFileCount", snapshot.Diagnostics.IndexedFileCount);
            writer.WriteNumber("unreadableMetadataCount", coverage.UnreadableMetadataCount);
            if (snapshot.Diagnostics.MaxMetadataLastUpdatedUtc is { } maxUpdated)
            {
                writer.WriteString("maxMetadataLastUpdated", maxUpdated.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            }
            else
            {
                writer.WriteNull("maxMetadataLastUpdated");
            }

            writer.WriteEndObject();

            if (storedResultId is not null)
            {
                writer.WriteString(McpResultHandleStore.ResultIdKey, storedResultId);
            }

            if (includeMatches)
            {
                writer.WriteStartArray("matches");
                foreach (TickerSearchMatch match in page)
                {
                    writer.WriteStartObject();
                    writer.WriteString("symbol", match.Symbol);
                    WriteNullableField(
                        writer,
                        "shortName",
                        includeSnippets && match.ShortName is not null
                            ? TruncateForDualJsonBudget(match.ShortName, SnippetShortNameMaxUtf16Units, SnippetShortNameMaxDualJsonBytes)
                            : match.ShortName);
                    WriteNullableField(
                        writer,
                        "longName",
                        includeSnippets && match.LongName is not null
                            ? TruncateForDualJsonBudget(match.LongName, SnippetLongNameMaxUtf16Units, SnippetLongNameMaxDualJsonBytes)
                            : match.LongName);
                    WriteNullableField(writer, "sector", match.Sector);
                    WriteNullableField(writer, "industry", match.Industry);

                    writer.WriteStartArray("matchedFields");
                    foreach (TickerSearchField field in match.MatchedFields)
                    {
                        writer.WriteStringValue(TickerSearchFieldNames.ToJsonName(field));
                    }

                    writer.WriteEndArray();
                    writer.WriteNumber("matchCount", match.MatchCount);

                    writer.WriteStartObject("fieldMatchCounts");
                    foreach (TickerSearchField field in match.MatchedFields)
                    {
                        if (match.FieldMatchCounts.TryGetValue(field, out int count) && count > 0)
                        {
                            writer.WriteNumber(TickerSearchFieldNames.ToJsonName(field), count);
                        }
                    }

                    writer.WriteEndObject();

                    if (includeSnippets)
                    {
                        writer.WriteStartArray("snippets");
                        if (snippetsBySymbol is not null && snippetsBySymbol.TryGetValue(match.Symbol, out ImmutableArray<TickerSearchSnippet> snippets))
                        {
                            foreach (TickerSearchSnippet snippet in snippets)
                            {
                                writer.WriteStartObject();
                                writer.WriteString("field", snippet.FieldName);
                                writer.WriteString("text", TruncateForDualJsonBudget(snippet.Text, SnippetTextMaxUtf16Units, SnippetTextMaxDualJsonBytes));
                                writer.WriteEndObject();
                            }
                        }

                        writer.WriteEndArray();
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            ToolJson.WriteStringArray(writer, "warnings", warnings);
            writer.WriteEndObject();
        });
    }

    private async Task<ImmutableArray<TickerSearchMatch>> SearchWithCompactStreamingAsync(
        IReadOnlyList<string> universeSymbols,
        MetadataSearchSnapshot snapshot,
        TickerSearchRequest searchRequest,
        IReadOnlyDictionary<string, IReadOnlyList<Note>>? notesBySymbol,
        HashSet<string> streamingUnreadableSymbols,
        CancellationToken cancellationToken)
    {
        var evaluatedSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var collected = new List<TickerSearchMatch>();

        try
        {
            await _snapshotProvider.StreamLongTextChunksAsync(
                universeSymbols,
                (chunk, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var chunkSymbols = new List<string>(chunk.Count);
                    var chunkRecords = new Dictionary<string, TickerSearchRecord>(chunk.Count, StringComparer.OrdinalIgnoreCase);

                    foreach (KeyValuePair<string, TickerLongTextProjection> entry in chunk)
                    {
                        string canonical = TickerSymbol.Canonicalize(entry.Key);
                        if (!evaluatedSymbols.Add(canonical))
                        {
                            continue;
                        }

                        chunkSymbols.Add(canonical);
                        if (snapshot.RecordsBySymbol.TryGetValue(canonical, out TickerSearchRecord? baseRecord))
                        {
                            chunkRecords[canonical] = baseRecord with
                            {
                                LongBusinessSummary = entry.Value.LongBusinessSummary,
                                Reminder = entry.Value.Reminder,
                                NotesCache = entry.Value.NotesCache,
                            };
                        }
                    }

                    if (chunkSymbols.Count > 0)
                    {
                        IReadOnlyList<Note>? chunkNotes = CollectNotesForSymbols(chunkSymbols, notesBySymbol);
                        ImmutableArray<TickerSearchMatch> chunkMatches = _searchEngine.Search(chunkSymbols, chunkRecords, searchRequest, chunkNotes, ct);
                        collected.AddRange(chunkMatches);
                    }

                    return Task.CompletedTask;
                },
                unreadableBatch => RecordUnreadableSymbols(streamingUnreadableSymbols, unreadableBatch),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DataUnavailableException)
        {
            throw MetadataUnavailable();
        }

        var remainingSymbols = new List<string>();
        foreach (string symbol in universeSymbols)
        {
            if (!evaluatedSymbols.Contains(symbol) && !streamingUnreadableSymbols.Contains(symbol))
            {
                remainingSymbols.Add(symbol);
            }
        }

        if (remainingSymbols.Count > 0)
        {
            IReadOnlyList<Note>? remainingNotes = CollectNotesForSymbols(remainingSymbols, notesBySymbol);
            ImmutableArray<TickerSearchMatch> remainingMatches = _searchEngine.Search(remainingSymbols, snapshot.RecordsBySymbol, searchRequest, remainingNotes, cancellationToken);
            collected.AddRange(remainingMatches);
        }

        collected.Sort((left, right) => CompareMatches(left, right, searchRequest.SortBy));
        return collected.ToImmutableArray();
    }

    private async Task<Dictionary<string, ImmutableArray<TickerSearchSnippet>>> ExtractPageSnippetsAsync(
        IReadOnlyList<TickerSearchMatch> page,
        MetadataSearchSnapshot snapshot,
        TickerSearchRequest snippetRequest,
        IReadOnlyDictionary<string, IReadOnlyList<Note>>? notesBySymbol,
        bool useCompactStreaming,
        HashSet<string> streamingUnreadableSymbols,
        CancellationToken cancellationToken)
    {
        Dictionary<string, TickerLongTextProjection>? streamedPageLongText = null;
        if (useCompactStreaming)
        {
            var longTextSymbols = new List<string>(page.Count);
            foreach (TickerSearchMatch match in page)
            {
                if (NeedsLongTextSnippet(match.MatchedFields))
                {
                    longTextSymbols.Add(match.Symbol);
                }
            }

            if (longTextSymbols.Count > 0)
            {
                streamedPageLongText = new Dictionary<string, TickerLongTextProjection>(longTextSymbols.Count, StringComparer.OrdinalIgnoreCase);
                try
                {
                    await _snapshotProvider.StreamLongTextChunksAsync(
                        longTextSymbols,
                        (chunk, ct) =>
                        {
                            ct.ThrowIfCancellationRequested();
                            foreach (KeyValuePair<string, TickerLongTextProjection> entry in chunk)
                            {
                                streamedPageLongText[TickerSymbol.Canonicalize(entry.Key)] = entry.Value;
                            }

                            return Task.CompletedTask;
                        },
                        unreadableBatch => RecordUnreadableSymbols(streamingUnreadableSymbols, unreadableBatch),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (DataUnavailableException)
                {
                    throw MetadataUnavailable();
                }
            }
        }

        var result = new Dictionary<string, ImmutableArray<TickerSearchSnippet>>(page.Count, StringComparer.OrdinalIgnoreCase);
        foreach (TickerSearchMatch match in page)
        {
            cancellationToken.ThrowIfCancellationRequested();
            snapshot.RecordsBySymbol.TryGetValue(match.Symbol, out TickerSearchRecord? record);
            if (record is not null
                && streamedPageLongText is not null
                && streamedPageLongText.TryGetValue(match.Symbol, out TickerLongTextProjection? longText))
            {
                record = record with
                {
                    LongBusinessSummary = longText.LongBusinessSummary,
                    Reminder = longText.Reminder,
                    NotesCache = longText.NotesCache,
                };
            }

            IReadOnlyList<Note>? symbolNotes = notesBySymbol is not null && notesBySymbol.TryGetValue(match.Symbol, out IReadOnlyList<Note>? bucket)
                ? bucket
                : null;
            result[match.Symbol] = _searchEngine.ExtractSnippets(record, match.Symbol, snippetRequest, symbolNotes);
        }

        return result;
    }

    private async Task<ResolvedUniverse> ResolveUniverseAsync(
        string? groupIdRaw,
        string? resultIdRaw,
        int sliceOffset,
        int? sliceLimit,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (groupIdRaw is not null)
        {
            ResolvedGroup resolved = await GroupMembersLookup.ResolveAsync(
                _groupResolver,
                groupIdRaw,
                GroupIdArgument,
                _limits.MaxFilterEvaluationSymbols,
                cancellationToken).ConfigureAwait(false);

            if (resolved.Members.UnregisteredCount > 0)
            {
                warnings.Add($"{resolved.Members.UnregisteredCount} member(s) of the group are not registered and were excluded.");
            }

            if (resolved.Members.UnknownRuleFields.Count > 0)
            {
                warnings.Add($"The saved group filter names unknown field(s) that match nothing: {string.Join(", ", resolved.Members.UnknownRuleFields)}.");
            }

            var filtered = new List<string>(resolved.Members.Symbols.Count);
            int syntheticExcluded = 0;
            foreach (string raw in resolved.Members.Symbols)
            {
                if (!TickerSymbol.IsWellFormed(raw))
                {
                    continue;
                }

                string canonical = TickerSymbol.Canonicalize(raw);
                if (IsSyntheticUserSeries(canonical))
                {
                    syntheticExcluded++;
                    continue;
                }

                filtered.Add(canonical);
            }

            if (syntheticExcluded > 0)
            {
                warnings.Add($"{syntheticExcluded} synthetic user series symbol(s) were excluded.");
            }

            filtered.Sort(StringComparer.Ordinal);
            return new ResolvedUniverse("group", resolved.Id.ToString("D").ToLowerInvariant(), filtered);
        }

        IReadOnlyList<string> available = await _gateway.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false);
        var registered = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in available)
        {
            if (!TickerSymbol.IsWellFormed(raw))
            {
                continue;
            }

            string canonical = TickerSymbol.Canonicalize(raw);
            if (!IsSyntheticUserSeries(canonical))
            {
                registered.Add(canonical);
            }
        }

        if (resultIdRaw is not null)
        {
            IReadOnlyList<string> slice = _resultHandles.ResolveSymbolsSlice(
                resultIdRaw,
                minCount: 0,
                maxCount: _limits.MaxFilterEvaluationSymbols,
                sliceOffset,
                sliceLimit);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var evaluated = new List<string>(slice.Count);
            int excludedCount = 0;
            foreach (string raw in slice)
            {
                if (!TickerSymbol.IsWellFormed(raw))
                {
                    excludedCount++;
                    continue;
                }

                string canonical = TickerSymbol.Canonicalize(raw);
                if (IsSyntheticUserSeries(canonical) || !registered.Contains(canonical))
                {
                    excludedCount++;
                    continue;
                }

                if (seen.Add(canonical))
                {
                    evaluated.Add(canonical);
                }
            }

            if (excludedCount > 0)
            {
                warnings.Add($"{excludedCount} symbol(s) from the result handle were unregistered or synthetic and were excluded.");
            }

            evaluated.Sort(StringComparer.Ordinal);
            return new ResolvedUniverse("resultHandle", null, evaluated);
        }

        var allSymbols = new List<string>(registered);
        allSymbols.Sort(StringComparer.Ordinal);
        return new ResolvedUniverse("all", null, allSymbols);
    }

    private static ImmutableArray<TickerSearchField> ReadSearchFields(JsonElement arguments)
    {
        IReadOnlyList<string>? rawFields = ToolArgs.StringArray(arguments, SearchFieldsArgument);
        if (rawFields is null)
        {
            return TickerSearchFieldNames.DefaultFields;
        }

        if (rawFields.Count == 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{SearchFieldsArgument}' must name at least one field, or be omitted.",
                SearchFieldsArgument,
                $"Valid fields: {ValidFieldsHintList}.");
        }

        ImmutableArray<TickerSearchField>.Builder builder = ImmutableArray.CreateBuilder<TickerSearchField>(rawFields.Count);
        var seen = new HashSet<TickerSearchField>();
        for (int index = 0; index < rawFields.Count; index++)
        {
            string name = rawFields[index];
            if (!TickerSearchFieldNames.TryParse(name, out TickerSearchField parsed))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Unknown search field '{name}'.",
                    $"{SearchFieldsArgument}[{index}]",
                    $"Valid fields: {ValidFieldsHintList}.");
            }

            if (seen.Add(parsed))
            {
                builder.Add(parsed);
            }
        }

        return builder.DrainToImmutable();
    }

    private static (TickerSearchMatchMode Mode, string Text) ReadMatchMode(JsonElement arguments)
    {
        string? raw = ToolArgs.String(arguments, MatchModeArgument);
        return raw switch
        {
            null or "All" => (TickerSearchMatchMode.All, "All"),
            "Any" => (TickerSearchMatchMode.Any, "Any"),
            _ => throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Unknown {MatchModeArgument} '{raw}'.",
                MatchModeArgument,
                "Use 'All' or 'Any'."),
        };
    }

    private static (TickerSearchSortBy SortBy, string Text) ReadSortBy(JsonElement arguments)
    {
        string? raw = ToolArgs.String(arguments, SortByArgument);
        return raw switch
        {
            null or "matchCount" => (TickerSearchSortBy.MatchCount, "matchCount"),
            "symbol" => (TickerSearchSortBy.Symbol, "symbol"),
            _ => throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Unknown {SortByArgument} '{raw}'.",
                SortByArgument,
                "Use 'matchCount' or 'symbol'."),
        };
    }

    private static int ReadLimit(JsonElement arguments, int maxLimit, bool includeSnippets)
    {
        long? raw = ToolArgs.Integer(arguments, LimitArgument);
        if (raw is null)
        {
            return DefaultLimit;
        }

        if (raw.Value < 1)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{LimitArgument}' must be at least 1.",
                LimitArgument);
        }

        if (raw.Value > maxLimit)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"Argument '{LimitArgument}' ({raw.Value}) exceeds the limit of {maxLimit}{(includeSnippets ? " when includeSnippets is true" : string.Empty)}.",
                LimitArgument,
                includeSnippets
                    ? $"Use {LimitArgument} {MaxLimitWithSnippets} or less with {IncludeSnippetsArgument} true, or set {IncludeSnippetsArgument} to false (up to {MaxLimitWithoutSnippets})."
                    : $"Use {LimitArgument} {MaxLimitWithoutSnippets} or less.");
        }

        return (int)raw.Value;
    }

    private static ToolException MetadataUnavailable() => new(
        ToolErrorCodes.DataUnavailable,
        "Stored metadata is temporarily unreadable.",
        hint: "Retry in a moment.");

    private static bool NeedsLongTextSnippet(ImmutableArray<TickerSearchField> matchedFields)
    {
        foreach (TickerSearchField field in matchedFields)
        {
            if (field is TickerSearchField.LongBusinessSummary or TickerSearchField.Reminder)
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, IReadOnlyList<Note>>? GroupNotesBySymbol(IReadOnlyList<Note>? notes)
    {
        if (notes is null || notes.Count == 0)
        {
            return null;
        }

        var grouped = new Dictionary<string, List<Note>>(StringComparer.OrdinalIgnoreCase);
        foreach (Note note in notes)
        {
            if (note.IsDeleted || string.IsNullOrWhiteSpace(note.RelatedTicker))
            {
                continue;
            }

            string trimmed = note.RelatedTicker.Trim();
            if (!TickerSymbol.IsWellFormed(trimmed))
            {
                continue;
            }

            string canonical = TickerSymbol.Canonicalize(trimmed);
            if (!grouped.TryGetValue(canonical, out List<Note>? bucket))
            {
                bucket = new List<Note>();
                grouped[canonical] = bucket;
            }

            bucket.Add(note);
        }

        if (grouped.Count == 0)
        {
            return null;
        }

        var result = new Dictionary<string, IReadOnlyList<Note>>(grouped.Count, StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, List<Note>> kvp in grouped)
        {
            result[kvp.Key] = kvp.Value;
        }

        return result;
    }

    private static IReadOnlyList<Note>? CollectNotesForSymbols(
        IReadOnlyList<string> symbols,
        IReadOnlyDictionary<string, IReadOnlyList<Note>>? notesBySymbol)
    {
        if (notesBySymbol is null || notesBySymbol.Count == 0 || symbols.Count == 0)
        {
            return null;
        }

        List<Note>? collected = null;
        foreach (string symbol in symbols)
        {
            if (notesBySymbol.TryGetValue(symbol, out IReadOnlyList<Note>? bucket))
            {
                collected ??= new List<Note>(bucket.Count);
                collected.AddRange(bucket);
            }
        }

        return collected;
    }

    private static void RecordUnreadableSymbols(HashSet<string> target, IReadOnlyCollection<string> symbols)
    {
        if (symbols.Count == 0)
        {
            return;
        }

        lock (target)
        {
            foreach (string symbol in symbols)
            {
                if (!string.IsNullOrWhiteSpace(symbol))
                {
                    target.Add(TickerSymbol.Canonicalize(symbol));
                }
            }
        }
    }

    private static CoverageSummary ComputeCoverage(
        IReadOnlyList<string> universeSymbols,
        MetadataSearchSnapshot snapshot,
        IReadOnlySet<string>? streamingUnreadableSymbols)
    {
        int withMetadata = 0;
        int withBusinessSummary = 0;
        int withTag = 0;
        int withReminder = 0;
        int unreadableMetadata = 0;

        foreach (string symbol in universeSymbols)
        {
            if (streamingUnreadableSymbols is not null && streamingUnreadableSymbols.Contains(symbol))
            {
                unreadableMetadata++;
                continue;
            }

            if (!snapshot.RecordsBySymbol.TryGetValue(symbol, out TickerSearchRecord? record))
            {
                if (snapshot.UnreadableSymbols.Contains(symbol))
                {
                    unreadableMetadata++;
                }

                continue;
            }

            withMetadata++;
            if (record.HasBusinessSummary)
            {
                withBusinessSummary++;
            }

            if (!string.IsNullOrWhiteSpace(record.Tag))
            {
                withTag++;
            }

            if (!string.IsNullOrWhiteSpace(record.Reminder))
            {
                withReminder++;
            }
        }

        return new CoverageSummary(
            universeSymbols.Count,
            withMetadata,
            withBusinessSummary,
            withTag,
            withReminder,
            unreadableMetadata);
    }

    private static string FormatIndexStatus(MetadataSnapshotIndexStatus status) => status switch
    {
        MetadataSnapshotIndexStatus.MemoryHit => "memory_hit",
        MetadataSnapshotIndexStatus.MemoryRebuilt => "memory_rebuilt",
        MetadataSnapshotIndexStatus.DiskIndexHit => "disk_index_hit",
        MetadataSnapshotIndexStatus.DiskIndexStaleFallback => "disk_index_stale_fallback",
        MetadataSnapshotIndexStatus.DiskIndexCorruptFallback => "disk_index_corrupt_fallback",
        _ => "memory_hit",
    };

    private static int CompareMatches(TickerSearchMatch left, TickerSearchMatch right, TickerSearchSortBy sortBy)
    {
        if (sortBy == TickerSearchSortBy.MatchCount)
        {
            int countCompare = right.MatchCount.CompareTo(left.MatchCount);
            if (countCompare != 0)
            {
                return countCompare;
            }

            int structuredCompare = right.StructuredMatchCount.CompareTo(left.StructuredMatchCount);
            if (structuredCompare != 0)
            {
                return structuredCompare;
            }
        }

        return StringComparer.Ordinal.Compare(left.Symbol, right.Symbol);
    }

    private static bool IsSyntheticUserSeries(string canonicalSymbol) =>
        canonicalSymbol.StartsWith(SyntheticUserSeriesPrefix, StringComparison.OrdinalIgnoreCase);

    private static void WriteNullableField(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    private sealed record ResolvedUniverse(string Kind, string? GroupId, List<string> Symbols);

    private sealed record CoverageSummary(
        int UniverseCount,
        int WithMetadataCount,
        int WithBusinessSummaryCount,
        int WithTagCount,
        int WithReminderCount,
        int UnreadableMetadataCount);

    private static string TruncateForDualJsonBudget(string text, int maxUtf16Units, int maxDualJsonBytes)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        string bounded = TickerSearchTextNormalizer.TruncateByGraphemeUtf16(text, maxUtf16Units);
        int usedBytes = 0;
        int idx = 0;
        int lastSafeEnd = 0;
        while (idx < bounded.Length)
        {
            int elemLen = StringInfo.GetNextTextElementLength(bounded, idx);
            if (elemLen <= 0)
            {
                elemLen = 1;
            }

            int elemBytes = 0;
            for (int k = idx; k < idx + elemLen; k++)
            {
                char ch = bounded[k];
                if (char.IsSurrogate(ch))
                {
                    elemBytes += 13;
                }
                else if (ch >= 0x80)
                {
                    elemBytes += 9;
                }
                else if (ch < 0x20 || ch == '"' || ch == '\\' || ch == '<' || ch == '>' || ch == '&' || ch == '\'' || ch == '+')
                {
                    elemBytes += 13;
                }
                else
                {
                    elemBytes += 2;
                }
            }

            if (usedBytes + elemBytes > maxDualJsonBytes)
            {
                break;
            }

            usedBytes += elemBytes;
            idx += elemLen;
            lastSafeEnd = idx;
        }

        return lastSafeEnd >= bounded.Length ? bounded : bounded[..lastSafeEnd];
    }

    private static string BuildUtf8Json(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        var options = new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        using (var writer = new Utf8JsonWriter(stream, options))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
