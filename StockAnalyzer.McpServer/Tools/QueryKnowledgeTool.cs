using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.Core.Services.Search.Query;
using StockAnalyzer.Core.Services.UserSeries;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_query_knowledge: unified read-only MCP tool for querying relations, structured tags,
/// entity dictionary entries, and saved search queries/presets.
/// </summary>
internal sealed class QueryKnowledgeTool : IMcpTool, IPreparedResultHandleTool
{
    public const string ToolName = "sa_query_knowledge";
    private const string ResolveUnregisteredSymbolsArgument = "resolveUnregisteredSymbols";
    private const string DetailsArgument = "includeReachedEntityDetails";
    private const string EntityDetailsArgument = "includeEntityRegistrationDetails";
    private const int DefaultLimit = 20;
    private const int MaxLimit = 100;
    private const int McpMaxHops = 3;

    [Flags]
    internal enum QueryMode
    {
        Relations = 1, Tags = 2, Entities = 4, SavedQueries = 8,
        All = Relations | Tags | Entities | SavedQueries
    }

    internal static readonly FrozenDictionary<string, QueryMode> AllowedModes = new Dictionary<string, QueryMode>(StringComparer.Ordinal)
    {
        ["mode"] = QueryMode.All, ["offset"] = QueryMode.All, ["limit"] = QueryMode.All,
        ["asOf"] = QueryMode.Relations | QueryMode.Tags, ["layerScope"] = QueryMode.Relations | QueryMode.Tags,
        [McpResultHandleStore.StoreResultArgument] = QueryMode.Relations | QueryMode.Tags | QueryMode.Entities,
        [McpResultHandleStore.SymbolsFromResultIdArgument] = QueryMode.Relations,
        [McpResultHandleStore.ResultOffsetArgument] = QueryMode.Relations, [McpResultHandleStore.ResultLimitArgument] = QueryMode.Relations,
        [ResolveUnregisteredSymbolsArgument] = QueryMode.Relations, [DetailsArgument] = QueryMode.Relations,
        [EntityDetailsArgument] = QueryMode.Entities,
        ["symbol"] = QueryMode.Relations | QueryMode.Tags | QueryMode.Entities, ["entityId"] = QueryMode.Relations | QueryMode.Entities,
        ["relationTypes"] = QueryMode.Relations, ["direction"] = QueryMode.Relations, ["maxHops"] = QueryMode.Relations,
        ["minValue"] = QueryMode.Relations, ["maxValue"] = QueryMode.Relations, ["valueUnit"] = QueryMode.Relations,
        ["minConfidence"] = QueryMode.Relations | QueryMode.Tags,
        ["axis"] = QueryMode.Tags, ["tagIds"] = QueryMode.Tags, ["sensitivitySign"] = QueryMode.Tags,
        ["query"] = QueryMode.Entities | QueryMode.SavedQueries, ["isRegistered"] = QueryMode.Entities,
        ["id"] = QueryMode.SavedQueries, ["includePresets"] = QueryMode.SavedQueries
    }.ToFrozenDictionary(StringComparer.Ordinal);

    internal static void ValidateModeArguments(JsonElement arguments, string mode, FrozenDictionary<string, QueryMode> allowedModes)
    {
        QueryMode selected = mode switch
        {
            "relations" => QueryMode.Relations, "tags" => QueryMode.Tags,
            "entities" => QueryMode.Entities, "saved_queries" => QueryMode.SavedQueries,
            _ => throw new ToolException(ToolErrorCodes.InvalidArgument, $"Unsupported mode '{mode}'.", "mode")
        };
        string? first = null;
        string? duplicate = null;
        var admitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in arguments.EnumerateObject())
        {
            string key = property.Name;
            if (!allowedModes.TryGetValue(key, out var modes) || (modes & selected) == 0)
            {
                if (first is null || string.CompareOrdinal(key, first) < 0) first = key;
            }
            else if (!admitted.Add(key) && (duplicate is null || string.CompareOrdinal(key, duplicate) < 0))
                duplicate = key;
        }
        if (first is not null)
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{first}' is not allowed for mode '{mode}'.", first);
        if (duplicate is not null) throw DuplicateArgument(duplicate);
    }

    private static ToolException DuplicateArgument(string key) =>
        new(ToolErrorCodes.InvalidArgument, $"Duplicate argument '{key}'.", key);

    private readonly IReadOnlyMarketDataSource _registeredTickerSource;
    private readonly IKnowledgeSnapshotProvider _snapshotProvider;
    private readonly IRelationGraphQueryService _relationService;
    private readonly IStructuredTagQueryService _tagService;
    private readonly IReadOnlyTemplateSource _templateSource;
    private readonly IRelationPresetCatalog _presetCatalog;
    private readonly McpResultHandleStore _resultHandles;
    private readonly McpLimits _limits;

    public QueryKnowledgeTool(
        IReadOnlyMarketDataSource registeredTickerSource,
        IKnowledgeSnapshotProvider snapshotProvider,
        IRelationGraphQueryService relationService,
        IStructuredTagQueryService tagService,
        IReadOnlyTemplateSource templateSource,
        IRelationPresetCatalog presetCatalog,
        McpResultHandleStore resultHandles,
        McpLimits limits)
    {
        _registeredTickerSource = registeredTickerSource ?? throw new ArgumentNullException(nameof(registeredTickerSource));
        _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
        _relationService = relationService ?? throw new ArgumentNullException(nameof(relationService));
        _tagService = tagService ?? throw new ArgumentNullException(nameof(tagService));
        _templateSource = templateSource ?? throw new ArgumentNullException(nameof(templateSource));
        _presetCatalog = presetCatalog ?? throw new ArgumentNullException(nameof(presetCatalog));
        _resultHandles = resultHandles ?? throw new ArgumentNullException(nameof(resultHandles));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
    }

    public string Name => ToolName;

    public string Description =>
        "Queries local relations, structured tags, entities, or saved queries. Read-only. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? OutputSchemaJson => null;

    public string? CompactUsageHint => "Narrow mode filters, reduce limit.";

    public string? ExampleArgumentsJson => "{\"mode\":\"saved_queries\",\"includePresets\":true}";

    public string InputSchemaJson => OmitOptInDescription(ToolSchema.Object()
        .String("mode", "Mode.", required: true, allowedValues: new[] { "relations", "tags", "entities", "saved_queries" })
        .Integer("offset", "Offset.", defaultValue: 0, minimum: 0, maximum: int.MaxValue)
        .Integer("limit", "Limit.", defaultValue: DefaultLimit, minimum: 1, maximum: MaxLimit)
        .String("asOf", "YYYY-MM-DD.")
        .String("layerScope", "Layer.", allowedValues: new[] { "effective", "base", "override" })
        .Boolean(McpResultHandleStore.StoreResultArgument, "Store handle.")
        .String(McpResultHandleStore.SymbolsFromResultIdArgument, "Restrict relation traversal seeds to this handle.")
        .Integer(McpResultHandleStore.ResultOffsetArgument, "Handle offset.", defaultValue: 0, minimum: 0)
        .Integer(McpResultHandleStore.ResultLimitArgument, "Handle limit.", minimum: 1, maximum: _limits.MaxFilterEvaluationSymbols)
        .Boolean(ResolveUnregisteredSymbolsArgument, string.Empty)
        .Boolean(DetailsArgument, string.Empty)
        .Boolean(EntityDetailsArgument, string.Empty)
        .String("symbol", "Symbol.")
        .String("entityId", "Entity ID.")
        .StringArray("relationTypes", "Rel types.", minItems: 1)
        .String("direction", "Direction.", allowedValues: new[] { "out", "in", "both" })
        .Integer("maxHops", "Hops (1..3).", defaultValue: 1, minimum: 1, maximum: McpMaxHops)
        .Number("minValue", "Min value.")
        .Number("maxValue", "Max value.")
        .String("valueUnit", "Unit.", allowedValues: new[] { "ratio", "jpy", "usd", "count" })
        .Number("minConfidence", "Min conf.")
        .String("axis", "Axis.", allowedValues: new[] { "theme", "value_chain", "sensitivity" })
        .StringArray("tagIds", "Tag IDs.", minItems: 1)
        .Number("sensitivitySign", "Sign (-1..1).")
        .String("query", "Query.")
        .Boolean("isRegistered", "Registered.")
        .String("id", "Query ID.")
        .Boolean("includePresets", "Presets.")
        .Build());

    private static string OmitOptInDescription(string inputSchema)
    {
        // The optional field is documented in the tool resource. Do not spend catalog bytes on a
        // redundant description, or shorten legacy discovery text (which is used for keyword matching).
        JsonNode schema = JsonNode.Parse(inputSchema)!;
        schema["properties"]![ResolveUnregisteredSymbolsArgument]!.AsObject().Remove("description");
        schema["properties"]![DetailsArgument]!.AsObject().Remove("description");
        schema["properties"]![EntityDetailsArgument]!.AsObject().Remove("description");
        return schema.ToJsonString();
    }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
        => (await PrepareResultAsync(arguments, cancellationToken).ConfigureAwait(false)).CompleteDirectCall(cancellationToken);

    public async Task<PreparedResultHandleOutput> PrepareResultAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        try
        {
            return await InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false);
        }
        catch (KnowledgeSnapshotLimitException ex)
        {
            throw new ToolException(ToolErrorCodes.LimitExceeded, ex.Message);
        }
    }

    private async Task<PreparedResultHandleOutput> InvokeCoreAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        // A repeated selector has no unambiguous mode; do not read either value.
        if (arguments.ValueKind == JsonValueKind.Object)
        {
            bool seenMode = false;
            foreach (var property in arguments.EnumerateObject())
                if (property.NameEquals("mode"u8))
                {
                    if (seenMode) throw DuplicateArgument("mode");
                    seenMode = true;
                }
        }
        string mode = ToolArgs.String(arguments, "mode")
            ?? throw new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'mode' is required.", "mode");
        ValidateModeArguments(arguments, mode, AllowedModes);

        bool showDetails = false;
        if (ToolArgs.HasNonNullProperty(arguments, DetailsArgument, out var opt))
        {
            if (opt.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new ToolException(ToolErrorCodes.InvalidArgument, "Expected a boolean.", DetailsArgument);
            showDetails = opt.GetBoolean();
        }
        bool showEntityDetails = false;
        if (ToolArgs.HasNonNullProperty(arguments, EntityDetailsArgument, out var entityOpt))
        {
            if (entityOpt.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new ToolException(ToolErrorCodes.InvalidArgument, "Expected a boolean.", EntityDetailsArgument);
            showEntityDetails = entityOpt.GetBoolean();
        }
        bool resolveUnregisteredSymbols = ToolArgs.Boolean(arguments, ResolveUnregisteredSymbolsArgument) ?? false;
        if (resolveUnregisteredSymbols && (ToolArgs.String(arguments, "symbol") is null
            || ToolArgs.String(arguments, "entityId") is not null
            || ToolArgs.String(arguments, McpResultHandleStore.SymbolsFromResultIdArgument) is not null))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument,
                "Unregistered resolution requires a direct relation symbol, without an entity ID or input handle.",
                ResolveUnregisteredSymbolsArgument);
        }

        long rawOffset = ReadInt64(arguments, "offset", 0);
        if (rawOffset < 0 || rawOffset > int.MaxValue)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument 'offset' must be within [0, {int.MaxValue}].", "offset");
        }

        int offset = (int)rawOffset;
        string? inputHandle = ToolArgs.String(arguments, McpResultHandleStore.SymbolsFromResultIdArgument)?.Trim();
        (int seedOffset, int? seedLimit) = McpResultHandleStore.ReadSliceArguments(
            arguments, inputHandle, minLimit: 1, maxLimit: _limits.MaxFilterEvaluationSymbols);

        int limit = ToolArgs.PositiveWithin(arguments, "limit", DefaultLimit, MaxLimit);
        bool storeResult = ToolArgs.Boolean(arguments, McpResultHandleStore.StoreResultArgument) ?? false;

        if (mode == "saved_queries")
        {
            return new PreparedResultHandleOutput(
                await HandleSavedQueriesAsync(arguments, offset, limit, cancellationToken).ConfigureAwait(false));
        }

        DateOnly? asOf = ParseOptionalDate(arguments, "asOf");
        KnowledgeQueryLayerScope layerScope = ParseLayerScope(arguments);

        if (mode == "tags")
        {
            return await HandleTagsAsync(arguments, offset, limit, asOf, layerScope, storeResult, cancellationToken).ConfigureAwait(false);
        }

        if (mode == "entities")
        {
            return await HandleEntitiesAsync(arguments, offset, limit, storeResult, showEntityDetails, cancellationToken).ConfigureAwait(false);
        }

        return await HandleRelationsAsync(arguments, offset, limit, asOf, layerScope, storeResult, inputHandle,
            seedOffset, seedLimit, resolveUnregisteredSymbols, showDetails, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> HandleSavedQueriesAsync(JsonElement arguments, int offset, int limit, CancellationToken cancellationToken)
    {
        string? id = ToolArgs.String(arguments, "id")?.Trim();
        string? query = ToolArgs.String(arguments, "query")?.Trim();
        bool includePresets = ToolArgs.Boolean(arguments, "includePresets") ?? true;

        var items = new List<SearchQueryTemplate>();
        if (includePresets)
        {
            items.AddRange(_presetCatalog.GetPresets());
        }

        SearchQueryTemplateListing userListing = await _templateSource.ListSearchQueryTemplatesAsync(cancellationToken).ConfigureAwait(false);
        items.AddRange(userListing.Templates);

        if (id is not null)
        {
            SearchQueryTemplate? hit = items.FirstOrDefault(t =>
                string.Equals(t.PresetId, id, StringComparison.Ordinal)
                || string.Equals(t.Id.ToString("D"), id, StringComparison.OrdinalIgnoreCase));
            if (hit is null)
            {
                throw new ToolException(ToolErrorCodes.TemplateNotFound, $"Saved query '{id}' was not found.", "id");
            }

            items = new List<SearchQueryTemplate> { hit };
        }
        else if (!string.IsNullOrWhiteSpace(query))
        {
            items = items.Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        List<SearchQueryTemplate> page = items.Skip(offset).Take(limit).ToList();
        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("mode", "saved_queries");
            writer.WriteString("storeStatus", "ok");
            writer.WriteBoolean("aliasDictionaryLoaded", false);
            writer.WriteNumber("totalCount", items.Count);
            writer.WriteNumber("offset", offset);
            writer.WriteNumber("limit", limit);
            writer.WriteNumber("returnedCount", page.Count);
            writer.WriteBoolean("hasMore", (long)offset + page.Count < items.Count);
            if (userListing.UnreadableFileCount > 0)
            {
                writer.WriteBoolean("partialResult", true);
                ToolJson.WriteStringArray(writer, "warnings", new[] { $"{userListing.UnreadableFileCount} saved query file(s) could not be read." });
            }

            writer.WriteStartArray("items");
            foreach (SearchQueryTemplate tpl in page)
            {
                writer.WriteStartObject();
                writer.WriteString("id", tpl.PresetId ?? tpl.Id.ToString("D"));
                writer.WriteString("name", tpl.Name);
                writer.WriteBoolean("isSystem", tpl.IsSystem);
                writer.WriteString("querySyntax", tpl.QuerySyntax);
                writer.WriteString("queryText", tpl.QueryText);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    private async Task<PreparedResultHandleOutput> HandleTagsAsync(
        JsonElement arguments,
        int offset,
        int limit,
        DateOnly? asOf,
        KnowledgeQueryLayerScope layerScope,
        bool storeResult,
        CancellationToken cancellationToken)
    {
        string? symbol = ToolArgs.String(arguments, "symbol")?.Trim();
        StructuredTagAxis? axis = ParseOptionalAxis(arguments);
        IReadOnlyList<string>? tagIds = ToolArgs.StringArray(arguments, "tagIds");
        sbyte? sign = ParseOptionalSensitivitySign(arguments, axis);
        decimal? minConf = ReadMinConfidence(arguments);

        StructuredTagQueryResult res = await _tagService.QueryAsync(
            new StructuredTagQueryRequest(symbol, axis, tagIds, sign, minConf, asOf, layerScope),
            cancellationToken).ConfigureAwait(false);

        if (res.StoreStatus is KnowledgeStoreStatus.Corrupt or KnowledgeStoreStatus.UnsupportedVersion)
        {
            throw new ToolException(ToolErrorCodes.DataUnavailable, $"Structured tags store status is {res.StoreStatus}.");
        }

        McpResultHandleStore.PreparedPublication? pending = storeResult
            ? await PrepareRegisteredSymbolsAsync(res.Items.Select(i => i.CanonicalSymbol), cancellationToken).ConfigureAwait(false)
            : null;
        string? resultId = pending?.Entry.ResultId;

        List<StructuredTagRecord> page = res.Items.Skip(offset).Take(limit).ToList();
        string json = ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("mode", "tags");
            writer.WriteString("layerScope", layerScope.ToString().ToLowerInvariant());
            writer.WriteString("storeStatus", FormatStoreStatus(res.StoreStatus));
            writer.WriteBoolean("aliasDictionaryLoaded", false);
            writer.WriteNumber("totalCount", res.Items.Count);
            writer.WriteNumber("offset", offset);
            writer.WriteNumber("limit", limit);
            writer.WriteNumber("returnedCount", page.Count);
            writer.WriteBoolean("hasMore", (long)offset + page.Count < res.Items.Count);
            if (resultId is not null) writer.WriteString(McpResultHandleStore.ResultIdKey, resultId);

            writer.WriteStartArray("items");
            foreach (StructuredTagRecord item in page)
            {
                writer.WriteStartObject();
                writer.WriteString("canonicalSymbol", item.CanonicalSymbol);
                writer.WriteString("axis", FormatAxis(item.Axis));
                writer.WriteString("tagId", item.TagId);
                if (item.SensitivitySign.HasValue) writer.WriteNumber("sensitivitySign", item.SensitivitySign.Value);
                writer.WriteNumber("confidence", item.Confidence);
                writer.WriteString("asOf", item.AsOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
        return new PreparedResultHandleOutput(json, pending);
    }

    private async Task<PreparedResultHandleOutput> HandleEntitiesAsync(
        JsonElement arguments,
        int offset,
        int limit,
        bool storeResult,
        bool showEntityDetails,
        CancellationToken cancellationToken)
    {
        HashSet<string>? liveRegistered = showEntityDetails
            ? await ReadRegisteredSymbolsAsync(cancellationToken).ConfigureAwait(false)
            : null;

        KnowledgeSnapshot snap = await _snapshotProvider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (snap.EntitiesStatus is KnowledgeStoreStatus.Corrupt or KnowledgeStoreStatus.UnsupportedVersion)
        {
            throw new ToolException(ToolErrorCodes.DataUnavailable, $"Entities store status is {snap.EntitiesStatus}.");
        }

        string? query = ToolArgs.String(arguments, "query")?.Trim();
        string? symbol = ToolArgs.String(arguments, "symbol")?.Trim();
        string? entityId = ToolArgs.String(arguments, "entityId")?.Trim();
        bool? isRegistered = ToolArgs.Boolean(arguments, "isRegistered");

        var filtered = new List<EntityDictionaryEntry>();
        foreach (EntityDictionaryEntry e in snap.Entities)
        {
            if (symbol is not null && !string.Equals(e.CanonicalSymbol, symbol, StringComparison.OrdinalIgnoreCase)) continue;
            if (entityId is not null && !string.Equals(e.EntityId, entityId, StringComparison.Ordinal)) continue;
            if (isRegistered.HasValue && e.IsRegistered != isRegistered.Value) continue;
            if (!string.IsNullOrWhiteSpace(query) && !e.CanonicalName.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            filtered.Add(e);
        }

        int unregisteredEntityCount = 0;
        int unresolvedEntityCount = 0;
        if (showEntityDetails)
        {
            foreach (EntityDictionaryEntry e in filtered)
            {
                if (!TryCanonicalRegisteredShape(e.CanonicalSymbol, out string resolved))
                {
                    unresolvedEntityCount++;
                }
                else if (!liveRegistered!.Contains(resolved))
                {
                    unregisteredEntityCount++;
                }
            }
        }

        McpResultHandleStore.PreparedPublication? pending = storeResult
            ? await PrepareRegisteredSymbolsAsync(filtered.Where(e => e.IsRegistered).Select(e => e.CanonicalSymbol), cancellationToken, liveRegistered).ConfigureAwait(false)
            : null;
        string? resultId = pending?.Entry.ResultId;

        List<EntityDictionaryEntry> page = filtered.Skip(offset).Take(limit).ToList();
        string json = ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("mode", "entities");
            writer.WriteString("storeStatus", FormatStoreStatus(snap.EntitiesStatus));
            writer.WriteBoolean("aliasDictionaryLoaded", snap.EntitiesStatus == KnowledgeStoreStatus.Ok);
            writer.WriteNumber("totalCount", filtered.Count);
            writer.WriteNumber("offset", offset);
            writer.WriteNumber("limit", limit);
            writer.WriteNumber("returnedCount", page.Count);
            writer.WriteBoolean("hasMore", (long)offset + page.Count < filtered.Count);
            if (showEntityDetails)
            {
                writer.WriteNumber("unregisteredEntityCount", unregisteredEntityCount);
                writer.WriteNumber("unresolvedEntityCount", unresolvedEntityCount);
            }
            if (resultId is not null) writer.WriteString(McpResultHandleStore.ResultIdKey, resultId);

            writer.WriteStartArray("items");
            foreach (EntityDictionaryEntry item in page)
            {
                writer.WriteStartObject();
                writer.WriteString("entityId", item.EntityId);
                if (item.CanonicalSymbol is not null) writer.WriteString("canonicalSymbol", item.CanonicalSymbol);
                writer.WriteString("canonicalName", item.CanonicalName);
                writer.WriteBoolean("isRegistered", item.IsRegistered);
                writer.WriteNumber("mentionCount", item.MentionCount);
                if (showEntityDetails)
                {
                    string? resolved = TryCanonicalRegisteredShape(item.CanonicalSymbol, out string key) ? key : null;
                    writer.WriteString("resolvedSymbol", resolved);
                    writer.WriteBoolean("dictionaryIsRegistered", item.IsRegistered);
                    if (resolved is not null) writer.WriteBoolean("isLiveRegistered", liveRegistered!.Contains(resolved));
                    else writer.WriteNull("isLiveRegistered");
                    writer.WriteString("unresolvedReason", resolved is null ? "no_valid_canonical_symbol" : null);
                }
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
        return new PreparedResultHandleOutput(json, pending);
    }

    private async Task<PreparedResultHandleOutput> HandleRelationsAsync(
        JsonElement arguments,
        int offset,
        int limit,
        DateOnly? asOf,
        KnowledgeQueryLayerScope layerScope,
        bool storeResult,
        string? inputHandle,
        int seedOffset,
        int? seedLimit,
        bool resolveUnregisteredSymbols,
        bool showDetails,
        CancellationToken cancellationToken)
    {
        string? symbol = ToolArgs.String(arguments, "symbol");
        string? entityId = ToolArgs.String(arguments, "entityId")?.Trim();
        if ((symbol is not null && entityId is not null) || (symbol is null && entityId is null && inputHandle is null))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Specify one relation selector, or use a result handle for seeds.");
        }

        if (entityId is { Length: 0 })
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "An entity ID must not be empty.", "entityId");
        }

        if (symbol is not null)
        {
            symbol = SymbolResolver.Canonical(symbol, "symbol", allowSynthetic: false);
        }

        long rawHops = ReadInt64(arguments, "maxHops", 1);
        if (rawHops < 1)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'maxHops' must be at least 1.", "maxHops");
        }

        if (rawHops > McpMaxHops)
        {
            throw new ToolException(ToolErrorCodes.LimitExceeded, $"Argument 'maxHops' exceeds {McpMaxHops}.", "maxHops");
        }

        int maxHops = (int)rawHops;
        IReadOnlyList<string>? relTypes = ToolArgs.StringArray(arguments, "relationTypes");
        if (maxHops >= 2 && relTypes is not { Count: > 0 })
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'relationTypes' is required for two or more hops.", "relationTypes");
        }

        RelationValueUnit? unit = ReadValueUnit(arguments);
        decimal? minValue = ToolArgs.Decimal(arguments, "minValue");
        decimal? maxValue = ToolArgs.Decimal(arguments, "maxValue");
        if ((minValue.HasValue || maxValue.HasValue) && !unit.HasValue)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'valueUnit' is required with value bounds.", "valueUnit");
        }

        if (minValue > maxValue)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "minValue cannot exceed maxValue.", "minValue");
        }

        if (unit == RelationValueUnit.Ratio)
        {
            ValidateRatio(minValue, "minValue");
            ValidateRatio(maxValue, "maxValue");
        }

        decimal? minConfidence = ReadMinConfidence(arguments);
        string dirRaw = ToolArgs.String(arguments, "direction") ?? "both";
        RelationDirection dir = dirRaw switch
        {
            "out" => RelationDirection.Outbound,
            "in" => RelationDirection.Inbound,
            "both" => RelationDirection.Both,
            _ => throw new ToolException(ToolErrorCodes.InvalidArgument, $"Invalid direction '{dirRaw}'.", "direction")
        };

        IReadOnlySet<string>? registered = null;
        HashSet<string>? seedSymbols = null;
        if (inputHandle is not null)
        {
            IReadOnlyList<string> slice = storeResult
                ? _resultHandles.ResolveSymbolsSliceForSave(inputHandle, 0, _limits.MaxFilterEvaluationSymbols, seedOffset, seedLimit, limitKey: null)
                : _resultHandles.ResolveSymbolsSlice(inputHandle, 0, _limits.MaxFilterEvaluationSymbols, seedOffset, seedLimit);
            if (slice.Count == 0)
            {
                return WriteRelations(offset, limit, layerScope, storeResult, inputHandle, null, showDetails);
            }

            registered = await ReadRegisteredSymbolsAsync(cancellationToken).ConfigureAwait(false);
            seedSymbols = new HashSet<string>(StringComparer.Ordinal);
            foreach (string seed in slice)
            {
                if (TryCanonicalRegisteredShape(seed, out string canonical) && registered.Contains(canonical)
                    && (symbol is null || string.Equals(symbol, canonical, StringComparison.Ordinal)))
                {
                    seedSymbols.Add(canonical);
                }
            }

            if (seedSymbols.Count == 0)
            {
                return WriteRelations(offset, limit, layerScope, storeResult, inputHandle, null, showDetails);
            }
        }

        if ((storeResult || showDetails) && registered is null)
        {
            registered = await ReadRegisteredSymbolsAsync(cancellationToken).ConfigureAwait(false);
        }

        string? selector = symbol ?? entityId;
        RelationGraphQueryResult res = await _relationService.QueryAsync(
            new RelationGraphQueryRequest(
                StartEntityIds: selector is null ? Array.Empty<string>() : new[] { selector },
                RelationTypes: relTypes,
                Direction: dir,
                MaxHops: maxHops,
                MinValue: minValue,
                MaxValue: maxValue,
                ValueUnit: unit,
                MinConfidence: minConfidence,
                AsOf: asOf,
                LayerScope: layerScope,
                CoreMaxHopsCap: McpMaxHops)
            {
                AllowedSeedSymbols = seedSymbols,
                StartIsCanonicalSymbol = symbol is not null,
                ResolveUnregisteredSymbols = resolveUnregisteredSymbols,
                RegisteredSymbols = storeResult ? registered : null,
                DetailRegistration = showDetails ? registered : null,
            },
            cancellationToken).ConfigureAwait(false);

        if (res.Error == RelationGraphQueryError.InvalidArgument)
            throw new ToolException(ToolErrorCodes.InvalidArgument, res.ErrorMessage ?? "Invalid relation query.");
        if (res.Error == RelationGraphQueryError.LimitExceeded)
            throw new ToolException(ToolErrorCodes.LimitExceeded, res.ErrorMessage ?? "Relation query exceeded limits.");
        if (res.Error == RelationGraphQueryError.DataUnavailable)
            throw new ToolException(ToolErrorCodes.DataUnavailable, res.ErrorMessage ?? "Relation store unavailable.");

        return WriteRelations(offset, limit, layerScope, storeResult, inputHandle, res, showDetails);
    }

    private PreparedResultHandleOutput WriteRelations(int offset, int limit, KnowledgeQueryLayerScope layerScope, bool storeResult, string? inputHandle, RelationGraphQueryResult? res, bool showDetails)
    {
        McpResultHandleStore.PreparedPublication? pending = storeResult
            ? _resultHandles.Prepare(ToolName, res?.ReachedCanonicalSymbols ?? Array.Empty<string>(),
                captureRows: false, sortValues: null, inputHandle)
            : null;
        string? resultId = pending?.Entry.ResultId;
        IReadOnlyList<RelationGraphHit> items = res?.Items ?? Array.Empty<RelationGraphHit>();
        List<RelationGraphHit> page = items.Skip(offset).Take(limit).ToList();
        string json = ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("mode", "relations");
            writer.WriteString("layerScope", layerScope.ToString().ToLowerInvariant());
            writer.WriteString("storeStatus", res is null ? "not_checked" : FormatStoreStatus(res.StoreStatus));
            writer.WriteBoolean("aliasDictionaryLoaded", false);
            writer.WriteNumber("totalCount", items.Count);
            writer.WriteNumber("offset", offset);
            writer.WriteNumber("limit", limit);
            writer.WriteNumber("returnedCount", page.Count);
            writer.WriteBoolean("hasMore", (long)offset + page.Count < items.Count);
            if (resultId is not null) writer.WriteString(McpResultHandleStore.ResultIdKey, resultId);

            if (showDetails)
            {
                var details = res?.ReachedEntities;
                writer.WriteNumber("reachedEntityCount", details?.Count ?? 0);
                writer.WriteNumber("unregisteredEntityCount", details?.Values.Count(row => row.IsLiveRegistered == false) ?? 0);
                writer.WriteNumber("unresolvedEntityCount", details?.Values.Count(row => row.ResolvedSymbol is null) ?? 0);
                var ids = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var hit in page)
                {
                    if (hit.ReachedFrom) ids.Add(hit.Edge.FromEntityId);
                    if (hit.ReachedTo) ids.Add(hit.Edge.ToEntityId);
                }
                writer.WriteStartArray("reachedEntities");
                foreach (string id in ids)
                {
                    var row = details![id];
                    writer.WriteStartObject();
                    writer.WriteString("entityId", id);
                    writer.WriteString("resolvedSymbol", row.ResolvedSymbol);
                    if (row.DictionaryIsRegistered is bool bit) writer.WriteBoolean("dictionaryIsRegistered", bit);
                    else writer.WriteNull("dictionaryIsRegistered");
                    if (row.IsLiveRegistered is bool live) writer.WriteBoolean("isLiveRegistered", live);
                    else writer.WriteNull("isLiveRegistered");
                    writer.WriteString("unresolvedReason", row.UnresolvedReason);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            writer.WriteStartObject("traversalStats");
            writer.WriteNumber("visitedNodeCount", res?.Stats.VisitedNodeCount ?? 0);
            writer.WriteNumber("traversedEdgeCount", res?.Stats.TraversedEdgeCount ?? 0);
            writer.WriteNumber("cyclePrunedCount", res?.Stats.CyclePrunedCount ?? 0);
            writer.WriteEndObject();

            writer.WriteStartArray("items");
            foreach (RelationGraphHit hit in page)
            {
                writer.WriteStartObject();
                writer.WriteNumber("hopDepth", hit.HopDepth);
                writer.WriteString("fromEntityId", hit.Edge.FromEntityId);
                writer.WriteString("toEntityId", hit.Edge.ToEntityId);
                writer.WriteString("relationType", hit.Edge.RelationType);
                if (hit.Edge.Value.HasValue) writer.WriteNumber("value", hit.Edge.Value.Value);
                writer.WriteString("valueUnit", hit.Edge.ValueUnit.ToString().ToLowerInvariant());
                writer.WriteNumber("confidence", hit.Edge.Confidence);
                writer.WriteString("asOf", hit.Edge.AsOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
        return new PreparedResultHandleOutput(json, pending);
    }

    private static DateOnly? ParseOptionalDate(JsonElement args, string name)
    {
        string? raw = ToolArgs.String(args, name)?.Trim();
        if (raw is null) return null;
        if (!DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{name}' must be YYYY-MM-DD.", name);
        }

        return parsed;
    }

    private static KnowledgeQueryLayerScope ParseLayerScope(JsonElement args)
    {
        string? raw = ToolArgs.String(args, "layerScope");
        return raw switch
        {
            null or "effective" => KnowledgeQueryLayerScope.Effective,
            "base" => KnowledgeQueryLayerScope.Base,
            "override" => KnowledgeQueryLayerScope.Override,
            _ => throw new ToolException(ToolErrorCodes.InvalidArgument, $"Invalid layerScope '{raw}'.", "layerScope")
        };
    }

    private static StructuredTagAxis? ParseOptionalAxis(JsonElement args)
    {
        string? raw = ToolArgs.String(args, "axis");
        return raw switch
        {
            null => null,
            "theme" => StructuredTagAxis.Theme,
            "value_chain" => StructuredTagAxis.ValueChain,
            "sensitivity" => StructuredTagAxis.Sensitivity,
            _ => throw new ToolException(ToolErrorCodes.InvalidArgument, $"Invalid axis '{raw}'.", "axis")
        };
    }

    private static sbyte? ParseOptionalSensitivitySign(JsonElement args, StructuredTagAxis? axis)
    {
        if (!args.TryGetProperty("sensitivitySign", out JsonElement el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (axis != StructuredTagAxis.Sensitivity)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "'sensitivitySign' requires axis 'sensitivity'.", "sensitivitySign");
        }

        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out int val) || val is not (-1 or 0 or 1))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "'sensitivitySign' must be -1, 0, or 1.", "sensitivitySign");
        }

        return (sbyte)val;
    }

    private static decimal? ReadMinConfidence(JsonElement args)
    {
        decimal? confidence = ToolArgs.Decimal(args, "minConfidence");
        ValidateRatio(confidence, "minConfidence");
        return confidence;
    }

    private static void ValidateRatio(decimal? value, string name)
    {
        if (value is < 0m or > 1m)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{name}' must be within [0, 1].", name);
        }
    }

    private static RelationValueUnit? ReadValueUnit(JsonElement args) => ToolArgs.String(args, "valueUnit") switch
    {
        null => null,
        "ratio" => RelationValueUnit.Ratio,
        "jpy" => RelationValueUnit.Jpy,
        "usd" => RelationValueUnit.Usd,
        "count" => RelationValueUnit.Count,
        _ => throw new ToolException(ToolErrorCodes.InvalidArgument,
            "Use ratio, jpy, usd, or count. Percent is supported only at ingestion.", "valueUnit"),
    };

    private static long ReadInt64(JsonElement args, string parameter, long defaultValue)
    {
        if (!ToolArgs.HasNonNullProperty(args, parameter, out JsonElement value))
        {
            return defaultValue;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long result))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{parameter}' must be a signed 64-bit integer.", parameter);
        }

        return result;
    }

    private async Task<HashSet<string>> ReadRegisteredSymbolsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var registered = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in await _registeredTickerSource.GetVerifiedRegisteredTickersAsync(cancellationToken).ConfigureAwait(false))
            {
                if (TryCanonicalRegisteredShape(raw, out string canonical))
                {
                    registered.Add(canonical);
                }
            }

            return registered;
        }
        catch (DataUnavailableException)
        {
            throw new ToolException(ToolErrorCodes.DataUnavailable, "The registered ticker universe is unavailable.");
        }
    }

    private async Task<McpResultHandleStore.PreparedPublication> PrepareRegisteredSymbolsAsync(
        IEnumerable<string?> candidates,
        CancellationToken cancellationToken,
        HashSet<string>? preloadedRegistered = null)
    {
        var symbols = new SortedSet<string>(StringComparer.Ordinal);
        HashSet<string>? registered = preloadedRegistered;
        foreach (string? candidate in candidates)
        {
            if (TryCanonicalRegisteredShape(candidate, out string canonical))
            {
                registered ??= await ReadRegisteredSymbolsAsync(cancellationToken).ConfigureAwait(false);
                if (registered.Contains(canonical))
                {
                    symbols.Add(canonical);
                }
            }
        }

        return _resultHandles.Prepare(ToolName, symbols.ToArray(), captureRows: false, sortValues: null, inputResultId: null);
    }

    private static bool TryCanonicalRegisteredShape(string? value, out string canonical) =>
        TickerSymbol.TryCanonicalizeNonSynthetic(value, out canonical)
        && !canonical.StartsWith(UserSeriesSymbolPolicy.ReservedPrefix, StringComparison.Ordinal);

    private static string FormatStoreStatus(KnowledgeStoreStatus status) => status switch
    {
        KnowledgeStoreStatus.Ok => "ok",
        KnowledgeStoreStatus.Missing => "missing",
        KnowledgeStoreStatus.Corrupt => "corrupt",
        KnowledgeStoreStatus.UnsupportedVersion => "unsupported_version",
        _ => "corrupt"
    };

    private static string FormatAxis(StructuredTagAxis axis) => axis switch
    {
        StructuredTagAxis.Theme => "theme",
        StructuredTagAxis.ValueChain => "value_chain",
        StructuredTagAxis.Sensitivity => "sensitivity",
        _ => "theme"
    };
}