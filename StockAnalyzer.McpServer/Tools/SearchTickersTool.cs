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
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.ReadOnly.SharedData;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.Core.Services.Search.Query;
using StockAnalyzer.Core.Services.UserSeries;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_search_tickers: full-text search across stored ticker metadata (business summary, names,
/// sector, industry, tag, reminder) and optional Ticker Notes / hashtags with bounded context snippets.
/// </summary>
internal sealed class SearchTickersTool : IMcpTool, IPreparedResultHandleTool
{
    private const string QueryArgument = "query";
    private const string SavedQueryIdArgument = "savedQueryId";
    private const string QuerySyntaxArgument = "querySyntax";
    private const string SearchFieldsArgument = "searchFields";
    private const string MatchModeArgument = "matchMode";
    private const string SortByArgument = "sortBy";
    private const string OffsetArgument = "offset";
    private const string LimitArgument = "limit";
    private const string IncludeSnippetsArgument = "includeSnippets";
    private const string IncludeMatchesArgument = "includeMatches";
    private const string GroupIdArgument = "groupId";
    private const string CheckOutOfScopeArgument = "checkOutOfScope";
    private const string IncludeUnregisteredCandidatesArgument = "includeUnregisteredCandidates";
    private const string UnregisteredCandidateLimitArgument = "unregisteredCandidateLimit";

    private const int DefaultLimit = 20;
    private const int MaxLimitWithSnippets = 20;
    private const int MaxLimitWithoutSnippets = 100;
    private const int SnippetShortNameMaxUtf16Units = 64;
    private const int SnippetLongNameMaxUtf16Units = 128;
    private const int SnippetTextMaxUtf16Units = 80;
    private const int SnippetShortNameMaxDualJsonBytes = 480;
    private const int SnippetLongNameMaxDualJsonBytes = 960;
    private const int SnippetTextMaxDualJsonBytes = 600;

    private static readonly string ValidFieldsHintList = string.Join(", ", TickerSearchFieldNames.AllJsonNames);

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly IMetadataSearchSnapshotProvider _snapshotProvider;
    private readonly ITickerGroupResolver _groupResolver;
    private readonly IReadOnlyNoteSource _noteSource;
    private readonly McpLimits _limits;
    private readonly McpResultHandleStore _resultHandles;
    private readonly TickerSearchEngine _searchEngine;
    private readonly IReadOnlyTemplateSource? _templateSource;
    private readonly IRelationPresetCatalog? _presetCatalog;
    private readonly IEntityDictionarySnapshotProvider? _entityDictionary;
    private readonly IEntityAliasResolver _entityAliasResolver;

    public SearchTickersTool(
        IReadOnlyStockAnalyzerGateway gateway,
        IMetadataSearchSnapshotProvider snapshotProvider,
        ITickerGroupResolver groupResolver,
        IReadOnlyNoteSource noteSource,
        McpLimits limits,
        McpResultHandleStore? resultHandles = null,
        TickerSearchEngine? searchEngine = null,
        IReadOnlyTemplateSource? templateSource = null,
        IRelationPresetCatalog? presetCatalog = null,
        IKnowledgeSnapshotProvider? knowledgeProvider = null,
        IEntityAliasResolver? entityAliasResolver = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
        _groupResolver = groupResolver ?? throw new ArgumentNullException(nameof(groupResolver));
        _noteSource = noteSource ?? throw new ArgumentNullException(nameof(noteSource));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _resultHandles = resultHandles ?? new McpResultHandleStore();
        _searchEngine = searchEngine ?? new TickerSearchEngine();
        _templateSource = templateSource;
        _presetCatalog = presetCatalog;
        _entityDictionary = knowledgeProvider as IEntityDictionarySnapshotProvider;
        _entityAliasResolver = entityAliasResolver ?? new EntityAliasResolver();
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
        .String(QueryArgument, "Query (1..10 tokens).")
        .String(SavedQueryIdArgument, "Saved query or preset ID.")
        .String(QuerySyntaxArgument, "plain or advanced.", allowedValues: new[] { "plain", "advanced" })
        .StringArray(SearchFieldsArgument, "Fields (default: 8 metadata).", minItems: 1)
        .String(MatchModeArgument, "All or Any.", allowedValues: new[] { "All", "Any" })
        .String(SortByArgument, "matchCount, symbol, or relevance.", allowedValues: new[] { "matchCount", "symbol", "relevance" })
        .Integer(OffsetArgument, "Skip count.", defaultValue: 0, minimum: 0)
        .Integer(LimitArgument, "Page size (<=20 w/ snippets).", defaultValue: DefaultLimit, minimum: 1, maximum: MaxLimitWithoutSnippets)
        .Boolean(IncludeSnippetsArgument, "Include snippets.")
        .Boolean(McpResultHandleStore.StoreResultArgument, "Store resultId.")
        .Boolean(IncludeMatchesArgument, "Include matches.")
        .String(GroupIdArgument, "Group guid.")
        .String(McpResultHandleStore.SymbolsFromResultIdArgument, "Prior resultId.")
        .Integer(McpResultHandleStore.ResultOffsetArgument, "Handle offset.", defaultValue: 0, minimum: 0)
        .Integer(McpResultHandleStore.ResultLimitArgument, $"Handle limit.", minimum: 1, maximum: _limits.MaxFilterEvaluationSymbols)
        .Boolean(CheckOutOfScopeArgument, "Check all tickers on 0 hits.")
        .Boolean(IncludeUnregisteredCandidatesArgument, "Include unregistered hits.")
        .Integer(UnregisteredCandidateLimitArgument, "Unregistered diagnostic page limit.", defaultValue: UnregisteredCandidateOptions.DefaultLimit,
            minimum: 1, maximum: UnregisteredCandidateOptions.MaxLimit)
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
        => (await PrepareResultAsync(arguments, cancellationToken).ConfigureAwait(false)).CompleteDirectCall(cancellationToken);

    public async Task<PreparedResultHandleOutput> PrepareResultAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        // Step 1: Validate query / savedQueryId exclusivity and querySyntax
        string? rawQuery = ToolArgs.String(arguments, QueryArgument);
        string? savedQueryId = ToolArgs.String(arguments, SavedQueryIdArgument)?.Trim();
        if ((rawQuery is not null) == (savedQueryId is not null))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Specify exactly one of '{QueryArgument}' or '{SavedQueryIdArgument}'.",
                rawQuery is null ? QueryArgument : SavedQueryIdArgument);
        }

        string? explicitSyntax = ToolArgs.String(arguments, QuerySyntaxArgument);
        if (explicitSyntax is not null)
        {
            ValidateQuerySyntax(explicitSyntax, QuerySyntaxArgument);
        }

        string querySyntax = explicitSyntax ?? "plain";
        bool syntaxFromSaved = false;
        SearchQueryTemplate? saved = null;
        if (savedQueryId is not null)
        {
            saved = await ResolveSavedQueryAsync(savedQueryId, cancellationToken).ConfigureAwait(false);
            if (saved is null)
            {
                throw new ToolException(ToolErrorCodes.TemplateNotFound, $"Saved query '{savedQueryId}' was not found.", SavedQueryIdArgument);
            }

            if (saved.SchemaVersion != SearchQueryTemplate.CurrentSchemaVersion)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, "Unsupported saved search schema version.", SavedQueryIdArgument);
            }

            if (!string.IsNullOrEmpty(saved.RelationFilter) || !string.IsNullOrEmpty(saved.TagFilter))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    "Saved search v1 does not execute relation or tag filters.",
                    SavedQueryIdArgument);
            }

            rawQuery = saved.QueryText;
            if (explicitSyntax is null && !string.IsNullOrWhiteSpace(saved.QuerySyntax))
            {
                querySyntax = saved.QuerySyntax;
                ValidateQuerySyntax(querySyntax, SavedQueryIdArgument);
                syntaxFromSaved = true;
            }
        }

        // Step 1b: Resolve effective searchFields, matchMode, and sortBy once (explicit > saved > default)
        ImmutableArray<TickerSearchField> searchFields = ResolveEffectiveSearchFields(arguments, saved, out bool explicitSearchFieldsProvided);
        (TickerSearchMatchMode matchMode, string matchModeText) = ResolveEffectiveMatchMode(arguments, saved, out bool modeFromSaved);
        (TickerSearchSortBy sortBy, string sortByText) = ResolveEffectiveSortBy(arguments, saved);

        if (querySyntax == "advanced" && matchMode == TickerSearchMatchMode.Any)
        {
            string conflictParam = (syntaxFromSaved, modeFromSaved) switch
            {
                (true, true) => SavedQueryIdArgument,
                (true, false) => MatchModeArgument,
                (false, true) => QuerySyntaxArgument,
                (false, false) => MatchModeArgument,
            };
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "querySyntax 'advanced' cannot be combined with matchMode 'Any'.",
                conflictParam);
        }

        bool checkOutOfScope = ToolArgs.Boolean(arguments, CheckOutOfScopeArgument) ?? false;
        bool includeUnregistered = ToolArgs.Boolean(arguments, IncludeUnregisteredCandidatesArgument) ?? false;
        long? rawUnregLimit = ToolArgs.Integer(arguments, UnregisteredCandidateLimitArgument);
        if (rawUnregLimit.HasValue && !includeUnregistered)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{UnregisteredCandidateLimitArgument}' requires '{IncludeUnregisteredCandidatesArgument}' true.",
                UnregisteredCandidateLimitArgument);
        }

        long candidateLimit = rawUnregLimit ?? UnregisteredCandidateOptions.DefaultLimit;
        if (candidateLimit is < 1 or > UnregisteredCandidateOptions.MaxLimit)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{UnregisteredCandidateLimitArgument}' must be between 1 and {UnregisteredCandidateOptions.MaxLimit}.",
                UnregisteredCandidateLimitArgument);
        }

        int unregisteredLimit = (int)candidateLimit;
        string queryErrorParameter = savedQueryId is not null ? SavedQueryIdArgument : QueryArgument;

        TickerSearchQueryParseResult parsedQuery;
        AndQueryNode? advancedRoot = null;
        if (querySyntax == "advanced")
        {
            AstQueryParseResult astRes = AstQueryParser.Parse(rawQuery, searchFields, matchMode);
            if (!astRes.IsSuccess)
            {
                string astParam = savedQueryId is not null
                    && explicitSearchFieldsProvided
                    && astRes.Error == TickerSearchQueryValidationError.InvalidArgument
                    && astRes.ErrorMessage?.Contains("is not in active searchFields.", StringComparison.Ordinal) == true
                    ? SearchFieldsArgument
                    : queryErrorParameter;
                throw new ToolException(
                    astRes.Error == TickerSearchQueryValidationError.LimitExceeded ? ToolErrorCodes.LimitExceeded : ToolErrorCodes.InvalidArgument,
                    astRes.ErrorMessage ?? "Invalid advanced query.",
                    astParam);
            }

            advancedRoot = astRes.Root;
            parsedQuery = TickerSearchQueryParseResult.Success(astRes.PositiveTerms, astRes.NormalizedQuery);
        }
        else
        {
            parsedQuery = TickerSearchTextNormalizer.ParseQuery(rawQuery);
        }
        if (!parsedQuery.IsSuccess)
        {
            if (parsedQuery.Error == TickerSearchQueryValidationError.LimitExceeded)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    parsedQuery.ErrorMessage ?? "Query exceeded allowed length or token limits.",
                    queryErrorParameter,
                    $"Use at most {TickerSearchTextNormalizer.MaxRawQueryLength} raw characters and {TickerSearchTextNormalizer.MaxUniqueTokenCount} unique tokens.");
            }

            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                parsedQuery.ErrorMessage ?? "Invalid search query.",
                queryErrorParameter,
                $"Provide 1..{TickerSearchTextNormalizer.MaxUniqueTokenCount} non-empty tokens (each up to {TickerSearchTextNormalizer.MaxTokenLength} NFKC characters).");
        }

        // Step 2: Validate hashtag-only search token requirement against resolved searchFields
        if (searchFields.Length == 1
            && searchFields[0] == TickerSearchField.Hashtags
            && TickerSearchTextNormalizer.PrepareHashtagTokens(parsedQuery.NormalizedTokens).IsEmpty)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "Query has no searchable hashtag tokens after trimming leading '#'.",
                queryErrorParameter,
                "Include at least one non-'#' character in query when searching only hashtags.");
        }

        // Step 3: Validate offset, includeSnippets, storeResult, includeMatches, limit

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

        ResolvedUniverse universe = await ResolveUniverseAsync(groupIdRaw, resultIdRaw, sliceOffset, sliceLimit, warnings, storeResult, cancellationToken).ConfigureAwait(false);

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
            metadataStatus = advancedRoot is not null && snapshot.Diagnostics.IndexStatus == MetadataSnapshotIndexStatus.UnavailableEmpty
                ? "unavailable"
                : "ok";
        }
        catch (DataUnavailableException)
        {
            metadataStatus = "unavailable";
            if (advancedRoot is null && needsMetadata && !needsNotes)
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
                    if (advancedRoot is null && (!needsMetadata || metadataStatus == "unavailable"))
                    {
                        throw new ToolException(
                            ToolErrorCodes.ServerBusy,
                            "Ticker notes database is temporarily busy.",
                            hint: "Retry in a moment.");
                    }

                    if (advancedRoot is null)
                    {
                        partialResult = true;
                        warnings.Add("Ticker notes database was temporarily busy; results reflect metadata fields only (matchMode 'All' may under-match).");
                    }
                }
                catch (DataUnavailableException)
                {
                    notesStatus = "unavailable";
                    if (advancedRoot is null && (!needsMetadata || metadataStatus == "unavailable"))
                    {
                        throw new ToolException(
                            ToolErrorCodes.DataUnavailable,
                            "Ticker notes database is temporarily unreadable.",
                            hint: "Retry in a moment.");
                    }

                    if (advancedRoot is null)
                    {
                        partialResult = true;
                        warnings.Add("Ticker notes database was unavailable; results reflect metadata fields only (matchMode 'All' may under-match).");
                    }
                }
            }
        }

        if (advancedRoot is null && needsMetadata && metadataStatus == "unavailable")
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
        var compactCoverage = useCompactStreaming ? new CompactFieldCoverage() : null;

        AdvancedSearchOptions? advanced = advancedRoot is not null
            ? new(advancedRoot, metadataStatus == "ok", notesStatus == "ok")
            : null;
        ImmutableArray<TickerSearchMatch> allMatches;
        if (useCompactStreaming)
        {
            allMatches = await SearchWithCompactStreamingAsync(
                universe.Symbols, snapshot, searchRequest, notesBySymbol, streamingUnreadableSymbols, advanced,
                compactCoverage, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            allMatches = EvaluateBatch(universe.Symbols, snapshot.RecordsBySymbol, searchRequest, notes, advanced,
                snapshot.UnreadableSymbols, null, cancellationToken, out AdvancedSearchIssue issue);
            ThrowIfIncomplete(issue);
        }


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
                advanced is not null,
                cancellationToken).ConfigureAwait(false);
        }

        if (streamingUnreadableSymbols.Count > 0)
        {
            warnings.Add($"{streamingUnreadableSymbols.Count} metadata file(s) were unreadable during long-text streaming and skipped.");
        }


        CoverageSummary coverage = ComputeCoverage(universe.Symbols, searchFields, snapshot, notes, streamingUnreadableSymbols, compactCoverage);
        bool scopeRestricted = groupIdRaw is not null || resultIdRaw is not null;
        bool usesMetadataFields = searchFields.Any(IsMetadataField);
        bool requestedSourcesHealthy = !partialResult
            && (!usesMetadataFields || (metadataStatus == "ok" && snapshot.Diagnostics.IndexStatus != MetadataSnapshotIndexStatus.UnavailableEmpty
                && coverage.UnreadableMetadataCount == 0 && compactCoverage?.MissingProjection != true))
            && (!needsNotes || notesStatus == "ok");
        int? outOfScopeMatchCount = null;
        if (checkOutOfScope && scopeRestricted && allMatches.Length == 0 && universe.Symbols.Count > 0
            && requestedSourcesHealthy && coverage.NonEmptyRequestedFieldCount > 0)
        {
            outOfScopeMatchCount = await TryCountMatchesOutsideScopeAsync(universe, snapshot, searchRequest,
                notes, notesBySymbol, advanced, useCompactStreaming, usesMetadataFields, warnings, cancellationToken).ConfigureAwait(false);
        }

        CandidateDiagnostics candidates = includeUnregistered
            ? await GetUnregisteredCandidatesAsync(
                advancedRoot is null ? ImmutableArray.Create(parsedQuery.NormalizedQuery) : parsedQuery.NormalizedTokens,
                universe.RegisteredSymbols, unregisteredLimit, cancellationToken).ConfigureAwait(false)
            : default;
        McpResultHandleStore.PreparedPublication? pending = storeResult
            ? _resultHandles.Prepare(Name, allMatches.Select(m => m.Symbol).ToArray(),
                captureRows: false, sortValues: null, resultIdRaw)
            : null;
        string? storedResultId = pending?.Entry.ResultId;
        long elapsedMs = Math.Max(0L, (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
        string[] searchFieldJsonNames = searchFields.Select(TickerSearchFieldNames.ToJsonName).ToArray();
        string indexStatusText = FormatIndexStatus(snapshot.Diagnostics.IndexStatus);

        string json = BuildUtf8Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("query", parsedQuery.NormalizedQuery);
            writer.WriteString("querySyntax", querySyntax);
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
            writer.WriteNumber("buildElapsedMs", snapshot.Diagnostics.BuildElapsedMilliseconds);
            if (snapshot.Diagnostics.BuiltAtUtc is { } builtAt)
            {
                writer.WriteString("builtAtUtc", builtAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            }
            else
            {
                writer.WriteNull("builtAtUtc");
            }

            writer.WriteString("longTextMode", snapshot.Diagnostics.LongTextMode == MetadataLongTextMode.CompactEvicted ? "compact_evicted" : "full");
            writer.WriteBoolean("scopeRestricted", scopeRestricted);
            writer.WriteBoolean("outOfScopeChecked", outOfScopeMatchCount.HasValue);
            if (outOfScopeMatchCount is { } measuredOutside)
            {
                writer.WriteNumber("outOfScopeMatchCount", measuredOutside);
            }

            writer.WriteBoolean("aliasDictionaryLoaded", candidates.DictionaryLoaded);
            var zmOpts = new ZeroMatchDiagnosticOptions(
                ScopeRestricted: scopeRestricted,
                UniverseCount: universe.Symbols.Count,
                NeedsMetadata: usesMetadataFields,
                MetadataStatus: metadataStatus,
                NeedsNotes: needsNotes,
                NotesStatus: notesStatus,
                IndexStatus: snapshot.Diagnostics.IndexStatus,
                NonEmptyRequestedFieldCount: coverage.NonEmptyRequestedFieldCount,
                CheckOutOfScope: outOfScopeMatchCount.HasValue,
                FullRegisteredMatchCount: outOfScopeMatchCount ?? 0,
                AliasDictionaryLoaded: candidates.DictionaryLoaded,
                TotalUnregisteredCandidateCount: candidates.TotalCount ?? 0)
            {
                HasIncompleteRequestedEvidence = !requestedSourcesHealthy,
            };
            ZeroMatchReason? zmReason = ZeroMatchReasonEvaluator.Evaluate(allMatches.Length, in zmOpts);
            WriteNullableField(writer, "zeroMatchReason", FormatZeroMatchReason(zmReason));
            if (includeUnregistered)
            {
                writer.WriteString("aliasDictionaryStatus", candidates.Status);
                if (candidates.TotalCount is { } total)
                {
                    writer.WriteNumber("totalUnregisteredCandidateCount", total);
                }
                else
                {
                    writer.WriteNull("totalUnregisteredCandidateCount");
                }

                writer.WriteStartArray("unregisteredCandidates");
                foreach (EntityMentionMatch candidate in candidates.Page)
                {
                    writer.WriteStartObject();
                    writer.WriteString("entityId", candidate.Entity.EntityId);
                    writer.WriteString("canonicalName", candidate.Entity.CanonicalName);
                    writer.WriteString("matchedAlias", candidate.MatchedAlias);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }
            else
            {
                writer.WriteNumber("totalUnregisteredCandidateCount", 0);
            }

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
        return new PreparedResultHandleOutput(json, pending);
    }

    private async Task<ImmutableArray<TickerSearchMatch>> SearchWithCompactStreamingAsync(
        IReadOnlyList<string> universeSymbols,
        MetadataSearchSnapshot snapshot,
        TickerSearchRequest searchRequest,
        IReadOnlyDictionary<string, IReadOnlyList<Note>>? notesBySymbol,
        HashSet<string> streamingUnreadableSymbols,
        AdvancedSearchOptions? advanced,
        CompactFieldCoverage? compactCoverage,
        CancellationToken cancellationToken)
    {
        var evaluatedSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var collected = new List<TickerSearchMatch>();
        var requestedScope = advanced is not null || compactCoverage?.ValidateScope == true
            ? new HashSet<string>(universeSymbols, StringComparer.OrdinalIgnoreCase)
            : null;
        AdvancedSearchIssue issues = AdvancedSearchIssue.None;
        bool streamFailed = false;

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
                        if ((requestedScope is not null
                                && (!requestedScope.Contains(canonical) || !snapshot.RecordsBySymbol.ContainsKey(canonical)))
                            || !evaluatedSymbols.Add(canonical))
                        {
                            continue;
                        }

                        chunkSymbols.Add(canonical);
                        if (snapshot.RecordsBySymbol.TryGetValue(canonical, out TickerSearchRecord? baseRecord))
                        {
                            compactCoverage?.Record(entry.Value);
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
                        ImmutableArray<TickerSearchMatch> chunkMatches = EvaluateBatch(chunkSymbols, chunkRecords, searchRequest,
                            chunkNotes, advanced, snapshot.UnreadableSymbols, null, ct, out AdvancedSearchIssue issue);
                        issues |= issue;
                        collected.AddRange(chunkMatches);
                    }

                    return Task.CompletedTask;
                },
                unreadableBatch => RecordUnreadableSymbols(streamingUnreadableSymbols, unreadableBatch),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DataUnavailableException)
        {
            if (advanced is null)
            {
                throw MetadataUnavailable();
            }

            streamFailed = true;
        }

        var remainingSymbols = new List<string>();
        foreach (string symbol in universeSymbols)
        {
            if (evaluatedSymbols.Contains(symbol))
            {
                continue;
            }

            if (compactCoverage is not null && (streamFailed || snapshot.RecordsBySymbol.ContainsKey(symbol)))
            {
                compactCoverage.MissingProjection = true;
            }

            if (advanced is not null)
            {
                // No projection for a known snapshot row is not proof its evicted fields are empty.
                if (streamFailed || snapshot.RecordsBySymbol.ContainsKey(symbol))
                {
                    streamingUnreadableSymbols.Add(symbol);
                }

                remainingSymbols.Add(symbol);
            }
            else if (!streamingUnreadableSymbols.Contains(symbol))
            {
                remainingSymbols.Add(symbol);
            }
        }

        if (remainingSymbols.Count > 0)
        {
            IReadOnlyList<Note>? remainingNotes = CollectNotesForSymbols(remainingSymbols, notesBySymbol);
            ImmutableArray<TickerSearchMatch> remainingMatches = EvaluateBatch(remainingSymbols, snapshot.RecordsBySymbol,
                searchRequest, remainingNotes, advanced, snapshot.UnreadableSymbols, streamingUnreadableSymbols,
                cancellationToken, out AdvancedSearchIssue issue);
            issues |= issue;
            collected.AddRange(remainingMatches);
        }

        ThrowIfIncomplete(issues);
        if (advanced is not null && searchRequest.SortBy == TickerSearchSortBy.Relevance)
        {
            collected.Sort(TickerSearchEngine.CompareByRelevance);
        }
        else
        {
            collected.Sort((left, right) => CompareMatches(left, right, searchRequest.SortBy));
        }

        return collected.ToImmutableArray();
    }

    private async Task<CandidateDiagnostics> GetUnregisteredCandidatesAsync(
        ImmutableArray<string> queryParts,
        IReadOnlySet<string>? registeredSymbols,
        int limit,
        CancellationToken cancellationToken)
    {
        static CandidateDiagnostics Unavailable(string status, bool dictionaryLoaded = false) =>
            new(status, dictionaryLoaded, null, Array.Empty<EntityMentionMatch>());

        if (_entityDictionary is null)
        {
            return Unavailable("unavailable");
        }

        EntityDictionarySnapshot dictionary;
        try
        {
            dictionary = await _entityDictionary.GetEntityDictionaryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (KnowledgeSnapshotLimitException)
        {
            return Unavailable("limit_exceeded");
        }
        catch (DataUnavailableException)
        {
            return Unavailable("unavailable");
        }

        if (dictionary.Status != KnowledgeStoreStatus.Ok)
        {
            return Unavailable(dictionary.Status switch
            {
                KnowledgeStoreStatus.Missing => "missing",
                KnowledgeStoreStatus.UnsupportedVersion => "unsupported_version",
                _ => "corrupt",
            });
        }

        IReadOnlyList<EntityMentionMatch> matches;
        try
        {
            if (!_entityAliasResolver.TryFindBoundedMentions(queryParts, dictionary.Entities, _limits.MaxFilterEvaluationSymbols,
                cancellationToken, out matches))
            {
                return Unavailable("limit_exceeded", dictionaryLoaded: true);
            }
        }
        catch (ArgumentException)
        {
            // An unnormalizable dictionary value is not evidence of zero candidates.
            return Unavailable("corrupt");
        }

        if (matches.Count == 0)
        {
            return new("ok", true, 0, Array.Empty<EntityMentionMatch>());
        }

        var registeredEntityIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (EntityDictionaryEntry entry in dictionary.Entities)
        {
            if (entry.IsRegistered)
            {
                registeredEntityIds.Add(entry.EntityId);
            }
        }

        var selected = new HashSet<string>(StringComparer.Ordinal);
        var page = new List<EntityMentionMatch>(Math.Min(limit, matches.Count));
        foreach (EntityMentionMatch match in matches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EntityDictionaryEntry entity = match.Entity;
            if (string.IsNullOrWhiteSpace(entity.EntityId) || entity.IsRegistered || registeredEntityIds.Contains(entity.EntityId))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(entity.CanonicalSymbol))
            {
                if (!TickerSymbol.TryCanonicalizeNonSynthetic(entity.CanonicalSymbol, out string canonical) || IsSyntheticUserSeries(canonical))
                {
                    continue;
                }

                try
                {
                    registeredSymbols ??= await LoadRegisteredSearchUniverseAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DataUnavailableException)
                {
                    return Unavailable("unavailable", dictionaryLoaded: true);
                }

                if (registeredSymbols.Contains(canonical))
                {
                    continue;
                }
            }

            if (selected.Add(entity.EntityId) && page.Count < limit)
            {
                page.Add(match);
            }
        }

        return new("ok", true, selected.Count, page);
    }

    private readonly record struct CandidateDiagnostics(
        string? Status, bool DictionaryLoaded, int? TotalCount, IReadOnlyList<EntityMentionMatch> Page);

    private async Task<int?> TryCountMatchesOutsideScopeAsync(
        ResolvedUniverse universe,
        MetadataSearchSnapshot snapshot,
        TickerSearchRequest request,
        IReadOnlyList<Note>? notes,
        IReadOnlyDictionary<string, IReadOnlyList<Note>>? notesBySymbol,
        AdvancedSearchOptions? advanced,
        bool useCompactStreaming,
        bool usesMetadataFields,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlySet<string> registered = universe.RegisteredSymbols ?? await LoadRegisteredSearchUniverseAsync(cancellationToken).ConfigureAwait(false);
            var inScope = new HashSet<string>(universe.Symbols, StringComparer.Ordinal);
            var outside = new List<string>();
            foreach (string symbol in registered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (inScope.Contains(symbol))
                {
                    continue;
                }

                if (outside.Count == _limits.MaxFilterEvaluationSymbols)
                {
                    warnings.Add("Out-of-scope check was skipped because the remaining registered universe exceeds the search limit.");
                    return null;
                }

                if (usesMetadataFields && snapshot.UnreadableSymbols.Contains(symbol))
                {
                    warnings.Add("Out-of-scope check could not prove a count because some requested metadata is unreadable.");
                    return null;
                }

                outside.Add(symbol);
            }

            if (outside.Count == 0)
            {
                return 0;
            }

            outside.Sort(StringComparer.Ordinal);
            if (useCompactStreaming)
            {
                var unreadable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var evidence = new CompactFieldCoverage { ValidateScope = true };
                ImmutableArray<TickerSearchMatch> matches = await SearchWithCompactStreamingAsync(
                    outside, snapshot, request, notesBySymbol, unreadable, advanced, evidence, cancellationToken).ConfigureAwait(false);
                if (unreadable.Count > 0 || evidence.MissingProjection)
                {
                    warnings.Add("Out-of-scope check could not prove a count because some streamed metadata is missing or unreadable.");
                    return null;
                }

                return matches.Length;
            }

            ImmutableArray<TickerSearchMatch> results = EvaluateBatch(outside, snapshot.RecordsBySymbol, request,
                notes, advanced, snapshot.UnreadableSymbols, null, cancellationToken, out AdvancedSearchIssue issue);
            ThrowIfIncomplete(issue);
            return results.Length;
        }
        catch (DataUnavailableException)
        {
            warnings.Add("Out-of-scope check was skipped because the registered universe was unavailable.");
            return null;
        }
        catch (ToolException ex) when (ex.Code is ToolErrorCodes.DataUnavailable or ToolErrorCodes.LimitExceeded)
        {
            warnings.Add($"Out-of-scope check could not prove a count ({ex.Code}).");
            return null;
        }
    }

    private ImmutableArray<TickerSearchMatch> EvaluateBatch(
        IReadOnlyList<string> symbols,
        IReadOnlyDictionary<string, TickerSearchRecord> records,
        TickerSearchRequest request,
        IReadOnlyList<Note>? notes,
        AdvancedSearchOptions? advanced,
        IReadOnlySet<string> unreadableMetadata,
        IReadOnlySet<string>? unreadableLongText,
        CancellationToken cancellationToken,
        out AdvancedSearchIssue issue)
    {
        if (advanced is { } options)
        {
            return _searchEngine.SearchAdvanced(symbols, records, request, options.Root, notes,
                options.MetadataAvailable, options.NotesAvailable, unreadableMetadata, unreadableLongText, cancellationToken, out issue);
        }

        issue = AdvancedSearchIssue.None;
        return _searchEngine.Search(symbols, records, request, notes, cancellationToken);
    }

    private static void ThrowIfIncomplete(AdvancedSearchIssue issue)
    {
        if ((issue & AdvancedSearchIssue.LimitExceeded) != 0)
        {
            throw new ToolException(ToolErrorCodes.LimitExceeded,
                "Advanced search cannot prove complete results or ranking within the proximity occurrence limit.", QueryArgument);
        }

        if ((issue & AdvancedSearchIssue.DataUnavailable) != 0)
        {
            throw new ToolException(ToolErrorCodes.DataUnavailable,
                "Required search evidence is missing or unreadable. No partial results were returned.", QueryArgument);
        }
    }

    private readonly record struct AdvancedSearchOptions(AndQueryNode Root, bool MetadataAvailable, bool NotesAvailable);

    private async Task<Dictionary<string, ImmutableArray<TickerSearchSnippet>>> ExtractPageSnippetsAsync(
        IReadOnlyList<TickerSearchMatch> page,
        MetadataSearchSnapshot snapshot,
        TickerSearchRequest snippetRequest,
        IReadOnlyDictionary<string, IReadOnlyList<Note>>? notesBySymbol,
        bool useCompactStreaming,
        HashSet<string> streamingUnreadableSymbols,
        bool advanced,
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

                if (advanced)
                {
                    foreach (string symbol in longTextSymbols)
                    {
                        if (!streamedPageLongText.ContainsKey(symbol) || streamingUnreadableSymbols.Contains(symbol))
                        {
                            ThrowIfIncomplete(AdvancedSearchIssue.DataUnavailable);
                        }
                    }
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
            TickerSearchRequest requestForMatch = advanced
                ? snippetRequest with { SearchFields = match.MatchedFields }
                : snippetRequest;
            result[match.Symbol] = _searchEngine.ExtractSnippets(record, match.Symbol, requestForMatch, symbolNotes);
        }

        return result;
    }

    private async Task<ResolvedUniverse> ResolveUniverseAsync(
        string? groupIdRaw,
        string? resultIdRaw,
        int sliceOffset,
        int? sliceLimit,
        List<string> warnings,
        bool storeResult,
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

        HashSet<string> registered = await LoadRegisteredSearchUniverseAsync(cancellationToken).ConfigureAwait(false);
        if (resultIdRaw is not null)
        {
            IReadOnlyList<string> slice = storeResult
                ? _resultHandles.ResolveSymbolsSliceForSave(resultIdRaw, 0, _limits.MaxFilterEvaluationSymbols, sliceOffset, sliceLimit, limitKey: null)
                : _resultHandles.ResolveSymbolsSlice(resultIdRaw, 0, _limits.MaxFilterEvaluationSymbols, sliceOffset, sliceLimit);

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
            return new ResolvedUniverse("resultHandle", null, evaluated, registered);
        }

        var allSymbols = new List<string>(registered);
        allSymbols.Sort(StringComparer.Ordinal);
        return new ResolvedUniverse("all", null, allSymbols, registered);
    }

    private async Task<HashSet<string>> LoadRegisteredSearchUniverseAsync(CancellationToken cancellationToken)
    {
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

        return registered;
    }

    private static ImmutableArray<TickerSearchField> ResolveEffectiveSearchFields(
        JsonElement arguments,
        SearchQueryTemplate? saved,
        out bool explicitProvided)
    {
        if (arguments.ValueKind == JsonValueKind.Object
            && arguments.TryGetProperty(SearchFieldsArgument, out _))
        {
            explicitProvided = true;
            return ReadSearchFields(arguments);
        }

        explicitProvided = false;
        if (saved is not null && saved.SearchFields is { Count: > 0 })
        {
            return ParseSearchFields(saved.SearchFields, SavedQueryIdArgument, indexedParameter: false, savedContext: true);
        }

        return TickerSearchFieldNames.DefaultFields;
    }

    private static (TickerSearchMatchMode Mode, string Text) ResolveEffectiveMatchMode(
        JsonElement arguments,
        SearchQueryTemplate? saved,
        out bool fromSaved)
    {
        if (ToolArgs.String(arguments, MatchModeArgument) is not null)
        {
            fromSaved = false;
            return ReadMatchMode(arguments);
        }

        if (saved is not null && !string.IsNullOrWhiteSpace(saved.MatchMode))
        {
            fromSaved = true;
            return ParseMatchMode(saved.MatchMode, SavedQueryIdArgument, savedContext: true);
        }

        fromSaved = false;
        return (TickerSearchMatchMode.All, "All");
    }

    private static (TickerSearchSortBy SortBy, string Text) ResolveEffectiveSortBy(
        JsonElement arguments,
        SearchQueryTemplate? saved)
    {
        if (ToolArgs.String(arguments, SortByArgument) is not null)
        {
            return ReadSortBy(arguments);
        }

        if (saved is not null && !string.IsNullOrWhiteSpace(saved.SortBy))
        {
            return ParseSortBy(saved.SortBy, SavedQueryIdArgument, savedContext: true);
        }

        return (TickerSearchSortBy.MatchCount, "matchCount");
    }

    private static ImmutableArray<TickerSearchField> ReadSearchFields(JsonElement arguments)
    {
        if (arguments.ValueKind == JsonValueKind.Object
            && arguments.TryGetProperty(SearchFieldsArgument, out JsonElement rawElement)
            && rawElement.ValueKind == JsonValueKind.Null)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{SearchFieldsArgument}' must be of type array.",
                SearchFieldsArgument);
        }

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

        return ParseSearchFields(rawFields, SearchFieldsArgument, indexedParameter: true, savedContext: false);
    }

    private static ImmutableArray<TickerSearchField> ParseSearchFields(
        IReadOnlyList<string> rawFields,
        string parameterName,
        bool indexedParameter,
        bool savedContext)
    {
        ImmutableArray<TickerSearchField>.Builder builder = ImmutableArray.CreateBuilder<TickerSearchField>(rawFields.Count);
        var seen = new HashSet<TickerSearchField>();
        for (int index = 0; index < rawFields.Count; index++)
        {
            string? name = rawFields[index];
            if (!TickerSearchFieldNames.TryParse(name, out TickerSearchField parsed))
            {
                string message = savedContext
                    ? $"Saved query contains unknown search field '{name ?? "<null>"}'."
                    : $"Unknown search field '{name ?? "<null>"}'.";
                string param = indexedParameter ? $"{parameterName}[{index}]" : parameterName;
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    message,
                    param,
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
        return raw is null
            ? (TickerSearchMatchMode.All, "All")
            : ParseMatchMode(raw, MatchModeArgument, savedContext: false);
    }

    private static (TickerSearchMatchMode Mode, string Text) ParseMatchMode(string raw, string parameterName, bool savedContext) => raw switch
    {
        "All" => (TickerSearchMatchMode.All, "All"),
        "Any" => (TickerSearchMatchMode.Any, "Any"),
        _ => throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            savedContext ? $"Saved query contains unknown {MatchModeArgument} '{raw}'." : $"Unknown {MatchModeArgument} '{raw}'.",
            parameterName,
            "Use 'All' or 'Any'."),
    };

    private static (TickerSearchSortBy SortBy, string Text) ReadSortBy(JsonElement arguments)
    {
        string? raw = ToolArgs.String(arguments, SortByArgument);
        return raw is null
            ? (TickerSearchSortBy.MatchCount, "matchCount")
            : ParseSortBy(raw, SortByArgument, savedContext: false);
    }

    private static (TickerSearchSortBy SortBy, string Text) ParseSortBy(string raw, string parameterName, bool savedContext) => raw switch
    {
        "matchCount" => (TickerSearchSortBy.MatchCount, "matchCount"),
        "symbol" => (TickerSearchSortBy.Symbol, "symbol"),
        "relevance" => (TickerSearchSortBy.Relevance, "relevance"),
        _ => throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            savedContext ? $"Saved query contains unknown {SortByArgument} '{raw}'." : $"Unknown {SortByArgument} '{raw}'.",
            parameterName,
            "Use 'matchCount', 'symbol', or 'relevance'."),
    };

    private static void ValidateQuerySyntax(string querySyntax, string parameter)
    {
        if (querySyntax is not ("plain" or "advanced"))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Unknown {QuerySyntaxArgument} '{querySyntax}'.", parameter);
        }
    }

    private async Task<SearchQueryTemplate?> ResolveSavedQueryAsync(string savedQueryId, CancellationToken cancellationToken)
    {
        if (_presetCatalog is not null && _presetCatalog.TryGetByPresetId(savedQueryId, out SearchQueryTemplate? preset))
        {
            return preset;
        }

        if (_templateSource is not null && Guid.TryParse(savedQueryId, out Guid guid))
        {
            return await _templateSource.GetSearchQueryTemplateAsync(guid, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private static string? FormatZeroMatchReason(ZeroMatchReason? reason) => reason switch
    {
        ZeroMatchReason.DataInsufficient => "data_insufficient",
        ZeroMatchReason.OutOfScope => "out_of_scope",
        ZeroMatchReason.Unregistered => "unregistered",
        ZeroMatchReason.NotMentioned => "not_mentioned",
        _ => null,
    };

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
        ImmutableArray<TickerSearchField> searchFields,
        MetadataSearchSnapshot snapshot,
        IReadOnlyList<Note>? notes,
        IReadOnlySet<string>? streamingUnreadableSymbols,
        CompactFieldCoverage? compactCoverage)
    {
        int withMetadata = 0;
        int withBusinessSummary = 0;
        int withTag = 0;
        int withReminder = 0;
        int unreadableMetadata = 0;
        var nonEmptyFields = new HashSet<TickerSearchField>();
        if (searchFields.Contains(TickerSearchField.Symbol) && universeSymbols.Count > 0)
        {
            nonEmptyFields.Add(TickerSearchField.Symbol);
        }

        if (compactCoverage is not null)
        {
            if (compactCoverage.BusinessSummaries > 0 && searchFields.Contains(TickerSearchField.LongBusinessSummary))
            {
                nonEmptyFields.Add(TickerSearchField.LongBusinessSummary);
            }

            if (compactCoverage.Reminders > 0 && searchFields.Contains(TickerSearchField.Reminder))
            {
                nonEmptyFields.Add(TickerSearchField.Reminder);
            }
        }

        foreach (string symbol in universeSymbols)
        {
            if (streamingUnreadableSymbols?.Contains(symbol) == true || snapshot.UnreadableSymbols.Contains(symbol))
            {
                unreadableMetadata++;
                continue;
            }

            if (!snapshot.RecordsBySymbol.TryGetValue(symbol, out TickerSearchRecord? record))
            {
                continue;
            }

            foreach (TickerSearchField field in searchFields)
            {
                if (!nonEmptyFields.Contains(field) && HasRequestedMetadataValue(field, record))
                {
                    nonEmptyFields.Add(field);
                }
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

        if (notes is { Count: > 0 } && (searchFields.Contains(TickerSearchField.Notes) || searchFields.Contains(TickerSearchField.Hashtags)))
        {
            var inScope = new HashSet<string>(universeSymbols, StringComparer.Ordinal);
            foreach (Note note in notes)
            {
                if (note.IsDeleted || string.IsNullOrWhiteSpace(note.RelatedTicker)
                    || !inScope.Contains(TickerSymbol.Canonicalize(note.RelatedTicker)))
                {
                    continue;
                }

                if (searchFields.Contains(TickerSearchField.Notes) && HasSearchValue(note.Body))
                {
                    nonEmptyFields.Add(TickerSearchField.Notes);
                }

                if (searchFields.Contains(TickerSearchField.Hashtags) && !note.Hashtags.IsDefaultOrEmpty && note.Hashtags.Any(HasSearchValue))
                {
                    nonEmptyFields.Add(TickerSearchField.Hashtags);
                }
            }
        }

        return new CoverageSummary(
            universeSymbols.Count,
            withMetadata,
            withBusinessSummary,
            withTag,
            compactCoverage?.Reminders ?? withReminder,
            unreadableMetadata,
            nonEmptyFields.Count);
    }

    private static bool IsMetadataField(TickerSearchField field) =>
        field is not (TickerSearchField.Symbol or TickerSearchField.Notes or TickerSearchField.Hashtags);

    private static bool HasSearchValue(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            return !string.IsNullOrWhiteSpace(TickerSearchTextNormalizer.NormalizeText(text));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool HasRequestedMetadataValue(TickerSearchField field, TickerSearchRecord record)
    {
        if (field == TickerSearchField.Tag)
        {
            foreach (ReadOnlySpan<char> tag in new TagTokenEnumerator(record.Tag.AsSpan()))
            {
                if (System.Text.Ascii.IsValid(tag) || HasSearchValue(tag.ToString()))
                {
                    return true;
                }
            }

            return false;
        }

        return HasSearchValue(field switch
        {
            TickerSearchField.ShortName => record.ShortName,
            TickerSearchField.LongName => record.LongName,
            TickerSearchField.Sector => record.Sector,
            TickerSearchField.Industry => record.Industry,
            TickerSearchField.LongBusinessSummary => record.LongBusinessSummary,
            TickerSearchField.Reminder => record.Reminder,
            _ => null,
        });
    }

    private sealed class CompactFieldCoverage
    {
        public int BusinessSummaries { get; private set; }
        public int Reminders { get; private set; }
        public bool MissingProjection { get; set; }
        public bool ValidateScope { get; init; }

        public void Record(TickerLongTextProjection projection)
        {
            if (HasSearchValue(projection.LongBusinessSummary)) BusinessSummaries++;
            if (HasSearchValue(projection.Reminder)) Reminders++;
        }
    }

    private static string FormatIndexStatus(MetadataSnapshotIndexStatus status) => status switch
    {
        MetadataSnapshotIndexStatus.MemoryHit => "memory_hit",
        MetadataSnapshotIndexStatus.MemoryRebuilt => "memory_rebuilt",
        MetadataSnapshotIndexStatus.DiskIndexHit => "disk_index_hit",
        MetadataSnapshotIndexStatus.DiskIndexStaleFallback => "disk_index_stale_fallback",
        MetadataSnapshotIndexStatus.DiskIndexCorruptFallback => "disk_index_corrupt_fallback",
        MetadataSnapshotIndexStatus.UnavailableEmpty => "unavailable_empty",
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
        canonicalSymbol.StartsWith(UserSeriesSymbolPolicy.ReservedPrefix, StringComparison.OrdinalIgnoreCase);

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

    private sealed record ResolvedUniverse(string Kind, string? GroupId, List<string> Symbols, IReadOnlySet<string>? RegisteredSymbols = null);

    private sealed record CoverageSummary(
        int UniverseCount,
        int WithMetadataCount,
        int WithBusinessSummaryCount,
        int WithTagCount,
        int WithReminderCount,
        int UnreadableMetadataCount,
        int NonEmptyRequestedFieldCount);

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
