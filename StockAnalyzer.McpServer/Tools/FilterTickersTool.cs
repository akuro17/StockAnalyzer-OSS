using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Watchlist;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_filter_tickers: the Tickers-tab rule filter for rules that are sent with the call (nothing has to be saved first), optionally followed by a
/// Screener condition. The universe is a list of symbols, a saved ticker group or every registered symbol; the rules are AND-ed by the same
/// evaluator the saved filters use, the condition is run by the same Screener service as sa_run_screener on the symbols the rules kept.
/// </summary>
internal sealed class FilterTickersTool : IMcpTool, IPreparedResultHandleTool
{
    private const string SymbolsArgument = "symbols";
    private const string GroupIdArgument = "groupId";
    private const string RulesArgument = "rules";
    private const string ScreenerArgument = "screener";
    private const string ConditionKey = "conditionTree";
    private const string IncludeFieldsArgument = "includeFields";
    private const string IncludeMatchesArgument = "includeMatches";
    private const string OffsetArgument = "offset";
    private const string LimitArgument = "limit";
    private const string FieldKey = "field";
    private const string OperatorKey = "operator";
    private const string ValueKey = "value";
    private const string SecondaryValueKey = "secondaryValue";
    private const string IsCompareToFieldKey = "isCompareToField";

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly ITickerGroupResolver _groupResolver;
    private readonly ScreenerConditionBinder _binder;
    private readonly SymbolResolver _symbols;
    private readonly ScreenerComparisonSymbolResolver _comparisonSymbols;
    private readonly McpLimits _limits;
    private readonly McpResultHandleStore _resultHandles;

    public FilterTickersTool(IReadOnlyStockAnalyzerGateway gateway, ITickerGroupResolver groupResolver, ScreenerConditionBinder binder, McpLimits limits, McpResultHandleStore? resultHandles = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _groupResolver = groupResolver ?? throw new ArgumentNullException(nameof(groupResolver));
        _binder = binder ?? throw new ArgumentNullException(nameof(binder));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _resultHandles = resultHandles ?? new McpResultHandleStore();
        _symbols = new SymbolResolver(gateway);
        _comparisonSymbols = new ScreenerComparisonSymbolResolver(gateway, _symbols, limits);
    }

    public string Name => "sa_filter_tickers";

    public string Description =>
        $"Filters up to {_limits.MaxFilterEvaluationSymbols} tickers with inline rules (Tickers-tab evaluator) and an optional screener condition (at most {_limits.MaxScreenerSymbols} symbols); supports {McpResultHandleStore.StoreResultArgument}. " +
        "The result is a snapshot of today's stored data; for past dates use sa_run_screener with asOfDate. " +
        ToolJson.DocLink(Name);

    /// <summary>The one sentence that says the result is today's snapshot (used in the description; the hint of a date argument says the same in other words).</summary>
    private const string SnapshotNotice =
        "The result is a snapshot of today's stored data (the latest stored bars and the stored metadata), not of a past date: do not use it to build the universe of an analysis dated in the past; for that use sa_run_screener with asOfDate, which refuses snapshot columns.";

    private const string DateArgumentHint =
        "sa_filter_tickers evaluates the latest stored bars and the stored metadata and has no date argument; to filter on a past date use sa_run_screener with 'asOfDate' (bar columns only).";

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["asOfDate"] = DateArgumentHint,
        ["endDate"] = DateArgumentHint,
    };

    // The Screener condition can read long histories of up to MaxScreenerSymbols symbols, so the tool gets the longer time limit of sa_run_screener.
    public bool IsHeavy => true;

    public string? CompactUsageHint => "Pass a smaller limit, fewer includeFields, or includeMatches: false with storeResult: true.";

    public string? ExampleArgumentsJson =>
        "{\"symbols\":[\"MSFT\",\"AAPL\"],\"rules\":[{\"field\":\"Close\",\"operator\":\">\",\"value\":\"100\"}],\"screener\":{\"conditionTree\":{\"left\":{\"indicator\":\"RSI\",\"parameters\":{\"Period\":14}},\"comparison\":\"LessThan\",\"right\":70}},\"includeFields\":[\"Close\",\"ChangePercent\"],\"limit\":50}";

    public string InputSchemaJson => ToolSchema.Object()
        .StringArray(SymbolsArgument, $"Symbols to filter (1..{_limits.MaxFilterEvaluationSymbols}); omit all universe args for all registered. Excludes {GroupIdArgument}, {McpResultHandleStore.SymbolsFromResultIdArgument}.", minItems: 1)
        .String(GroupIdArgument, $"Workspace ticker group guid. Excludes {SymbolsArgument}, {McpResultHandleStore.SymbolsFromResultIdArgument}.")
        .String(McpResultHandleStore.SymbolsFromResultIdArgument, $"Handle from sa_run_screener/sa_filter_tickers ({McpResultHandleStore.StoreResultArgument}). Excludes {SymbolsArgument}, {GroupIdArgument}.")
        .Integer(McpResultHandleStore.ResultOffsetArgument, $"0-based offset in {McpResultHandleStore.SymbolsFromResultIdArgument}.", defaultValue: 0, minimum: 0)
        .Integer(McpResultHandleStore.ResultLimitArgument, $"Max symbols from {McpResultHandleStore.SymbolsFromResultIdArgument}.", minimum: 1, maximum: _limits.MaxFilterEvaluationSymbols)
        .ObjectArray(
            RulesArgument,
            $"Filter rules, at most {_limits.MaxInlineFilterRules}; all must hold. Omit or send [] for no rule.",
            ToolSchema.Object()
                .String(FieldKey, "Ticker column name or alias, for example Close, Sector, Tag, TrailingPE.", required: true)
                .String(OperatorKey, "Comparison operator valid for the field kind (see the tool description).", required: true)
                .String(ValueKey, "Operand; Between: lower bound; In: comma list; or a field name. Omit only for IsEmpty/IsNotEmpty.")
                .String(SecondaryValueKey, "Between/NotBetween upper bound.")
                .Boolean(IsCompareToFieldKey, "true: value names a same-kind field. Default false."))
        .NestedObject(
            ScreenerArgument,
            "A Screener condition applied after the rules, to the symbols they kept.",
            ToolSchema.Object().FreeObject(ConditionKey, "Condition tree, in the grammar of sa_run_screener.", required: true))
        .StringArray(IncludeFieldsArgument, "Ticker columns to add to each returned match; each must be a known column name or alias.")
        .Integer(OffsetArgument, "Count of matches to skip.", defaultValue: 0, minimum: 0)
        .Integer(LimitArgument, $"Page size.", defaultValue: _limits.DefaultTickerPageSize, minimum: 1, maximum: _limits.MaxTickersPerPage)
        .Boolean(SymbolResolver.AllowUnregisteredArgument, "Allow off-list symbols with stored daily bars via symbols/symbolsFromResultId only; groupId/all use registered symbols. Default false.")
        .Boolean(McpResultHandleStore.StoreResultArgument, $"Store all matching symbols in memory and return {McpResultHandleStore.ResultIdKey} for downstream tools. Default false.")
        .Boolean(IncludeMatchesArgument, $"Include matches in the response. Default true; false requires {McpResultHandleStore.StoreResultArgument} true and cannot be combined with {IncludeFieldsArgument}.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
        => (await PrepareResultAsync(arguments, cancellationToken).ConfigureAwait(false)).CompleteDirectCall(cancellationToken);

    public async Task<PreparedResultHandleOutput> PrepareResultAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        int offset = ToolArgs.NonNegativeWithin(arguments, OffsetArgument, 0, int.MaxValue);
        int limit = ToolArgs.PositiveWithin(arguments, LimitArgument, _limits.DefaultTickerPageSize, _limits.MaxTickersPerPage);
        bool allowUnregistered = ToolArgs.Boolean(arguments, SymbolResolver.AllowUnregisteredArgument) ?? false;
        bool storeResult = ToolArgs.Boolean(arguments, McpResultHandleStore.StoreResultArgument) ?? false;
        bool includeMatches = ToolArgs.Boolean(arguments, IncludeMatchesArgument) ?? true;
        IReadOnlyList<FilterRule> rules = ReadRules(arguments);
        IReadOnlyList<string> includeFields = ReadIncludeFields(arguments);
        if (!includeMatches && !storeResult)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{IncludeMatchesArgument}' false requires '{McpResultHandleStore.StoreResultArgument}' true.",
                IncludeMatchesArgument,
                $"Set {McpResultHandleStore.StoreResultArgument} to true, or omit {IncludeMatchesArgument}.");
        }

        if (!includeMatches && includeFields.Count > 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{IncludeFieldsArgument}' cannot be used when '{IncludeMatchesArgument}' is false.",
                IncludeFieldsArgument,
                $"Omit {IncludeFieldsArgument} or set {IncludeMatchesArgument} to true.");
        }

        // The shape of everything the client sent, and the symbols its screener condition names, are checked before any rule is evaluated,
        // so a mistake in the screener is reported whatever the rules leave over. Only the number of symbols that reach the screener depends on the data.
        var warnings = new List<string>();
        foreach (FilterRuleMissingMigrationWarning migrationWarning in FilterRuleValidator.FindMissingValueAffectedRules(rules))
        {
            warnings.Add(
                $"Rule {migrationWarning.RuleIndex} ({migrationWarning.Field} {migrationWarning.Operator}): missing or blank values no longer match comparison operators. Replace with IsEmpty or IsNotEmpty.");
        }

        BoundScreenerCondition? screener = null;
        IReadOnlyList<string> comparisonSymbols = Array.Empty<string>();
        string screenerPath = $"{ScreenerArgument}.{ConditionKey}";
        if (arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(ScreenerArgument, out JsonElement screenerElement))
        {
            screener = _binder.Bind(screenerElement.GetProperty(ConditionKey), screenerPath);
            if (ScreenerHistoryRequirements.HasCanonicalDailyIndicator(screener.Condition))
                throw new ToolException(ToolErrorCodes.InvalidArgument, StockAnalyzer.Core.Models.Indicators.IndicatorTimeframePolicy.ExplicitDailyRequestRequired, screenerPath);
            comparisonSymbols = await _comparisonSymbols.ResolveAsync(screener.ComparisonSymbols, screenerPath, allowUnregistered, warnings, cancellationToken).ConfigureAwait(false);
        }

        var evaluator = new TickerFilterEvaluator(_gateway);
        Universe universe = await ResolveUniverseAsync(arguments, allowUnregistered, rules, evaluator, warnings, storeResult, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<string> matches = rules.Count == 0
            ? universe.Symbols
            : await evaluator.FilterAsync(universe.Symbols, rules, cancellationToken).ConfigureAwait(false);

        int? screenerEvaluated = null;
        if (screener is not null && matches.Count > 0)
        {
            if (matches.Count > _limits.MaxScreenerSymbols)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"{matches.Count} symbols reach the screener, which exceeds the limit of {_limits.MaxScreenerSymbols}.",
                    screenerPath,
                    McpLimitsSnapshot.ConfigurationHint(nameof(McpLimits.MaxScreenerSymbols), "Narrow the universe or add rules so that fewer symbols remain for the screener."));
            }

            screenerEvaluated = matches.Count;
            IReadOnlyList<string> screened = await _gateway.RunScreenerAsync(matches, screener.Condition, RunScreenerTool.ScreenerTimeFrame, comparisonSymbols, cancellationToken).ConfigureAwait(false);
            matches = screened.OrderBy(symbol => symbol, StringComparer.Ordinal).ToList();
        }


        List<string> page = includeMatches ? matches.Skip(offset).Take(limit).ToList() : new List<string>();
        var rows = new Dictionary<string, TickerRow>(StringComparer.Ordinal);
        if (includeFields.Count > 0)
        {
            bool needsCandles = includeFields.Any(TickerRow.RequiresCandles);
            foreach (string symbol in page)
            {
                rows[symbol] = await evaluator.GetRowAsync(symbol, needsCandles, cancellationToken).ConfigureAwait(false);
            }
        }

        McpResultHandleStore.PreparedPublication? pending = storeResult
            ? _resultHandles.Prepare(Name, matches, captureRows: false, sortValues: null,
                ToolArgs.String(arguments, McpResultHandleStore.SymbolsFromResultIdArgument))
            : null;
        string? storedResultId = pending?.Entry.ResultId;
        string json = ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteStartObject("universe");
            writer.WriteString("kind", universe.Kind);
            writer.WriteNumber("inputCount", universe.InputCount);
            writer.WriteNumber("unregisteredCount", universe.UnregisteredCount);
            if (universe.GroupId is not null)
            {
                writer.WriteString("groupId", universe.GroupId);
            }

            writer.WriteNumber("evaluatedCount", universe.Symbols.Count);
            writer.WriteEndObject();
            writer.WriteNumber("ruleCount", rules.Count);
            writer.WriteBoolean("screenerApplied", screener is not null);
            if (screener is not null)
            {
                writer.WriteStartObject("screener");
                writer.WriteNumber("evaluatedSymbolCount", screenerEvaluated ?? 0);
                writer.WriteNumber("treeNodeCount", screener.NodeCount);
                writer.WriteNumber("treeDepth", screener.Depth);
                writer.WriteEndObject();
            }

            writer.WriteNumber("totalMatchCount", matches.Count);
            writer.WriteNumber("offset", offset);
            writer.WriteNumber("limit", limit);
            writer.WriteNumber("returnedCount", page.Count);
            writer.WriteBoolean("hasMore", includeMatches && (long)offset + page.Count < matches.Count);
            if (storedResultId is not null)
            {
                writer.WriteString(McpResultHandleStore.ResultIdKey, storedResultId);
            }
            writer.WriteStartArray("matches");
            foreach (string symbol in page)
            {
                writer.WriteStartObject();
                writer.WriteString("symbol", symbol);
                if (includeFields.Count > 0)
                {
                    writer.WriteStartObject("fields");
                    foreach (string field in includeFields)
                    {
                        writer.WritePropertyName(field);
                        // The value a rule on this column reads: null for a price column that was never filled (the symbol has no bars).
                        WriteFieldValue(writer, FilterRuleEvaluator.GetPropertyValue(rows[symbol], field));
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("warnings");
            foreach (string warning in warnings)
            {
                writer.WriteStringValue(warning);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
        return new PreparedResultHandleOutput(json, pending);
    }

    private IReadOnlyList<FilterRule> ReadRules(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(RulesArgument, out JsonElement array))
        {
            return Array.Empty<FilterRule>();
        }

        if (array.GetArrayLength() > _limits.MaxInlineFilterRules)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"At most {_limits.MaxInlineFilterRules} rules per call.",
                RulesArgument,
                McpLimitsSnapshot.ConfigurationHint(nameof(McpLimits.MaxInlineFilterRules), "Send fewer rules."));
        }

        var rules = new List<FilterRule>();
        int index = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            string? value = ToolArgs.String(item, ValueKey);
            var rule = new FilterRule
            {
                Field = ToolArgs.String(item, FieldKey)!,
                Operator = ToolArgs.String(item, OperatorKey)!,
                Value = value ?? string.Empty,
                IsCompareToField = ToolArgs.Boolean(item, IsCompareToFieldKey) ?? false,
                SecondaryValue = ToolArgs.String(item, SecondaryValueKey),
            };

            FilterRuleProblem? problem = FilterRuleValidator.Validate(rule);
            // Only a unary operator may omit the value: an empty text is a legal operand elsewhere and would match silently.
            if (problem is null && value is null && FilterOperatorCatalog.GetArity(rule.Operator) != FilterOperatorArity.Unary)
            {
                problem = new FilterRuleProblem(FilterRuleProblemPart.Value, $"Operator '{rule.Operator}' needs a value.");
            }

            // An upper bound no operator reads would be dropped without a word.
            string? unusedKey = null;
            if (problem is null && !string.IsNullOrWhiteSpace(rule.SecondaryValue) && FilterOperatorCatalog.GetArity(rule.Operator) != FilterOperatorArity.Range)
            {
                unusedKey = SecondaryValueKey;
                problem = new FilterRuleProblem(FilterRuleProblemPart.Value, $"Operator '{rule.Operator}' takes no {SecondaryValueKey}.");
            }

            if (problem is not null)
            {
                string key = unusedKey ?? problem.Part switch
                {
                    FilterRuleProblemPart.Field => FieldKey,
                    FilterRuleProblemPart.Operator => OperatorKey,
                    _ => ValueKey,
                };
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    problem.Message,
                    $"{RulesArgument}[{index}].{key}",
                    "Fields and aliases are the Tickers-tab column names; see the operator lists in the tool description.");
            }

            rules.Add(rule);
            index++;
        }

        return rules;
    }

    private static IReadOnlyList<string> ReadIncludeFields(JsonElement arguments)
    {
        IReadOnlyList<string>? requested = ToolArgs.StringArray(arguments, IncludeFieldsArgument);
        if (requested is null || requested.Count == 0)
        {
            return Array.Empty<string>();
        }

        int maximum = TickerRow.KnownFieldNames.Count;
        if (requested.Count > maximum)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"At most {maximum} fields (the number of known ticker columns and aliases).",
                IncludeFieldsArgument,
                "Send fewer field names.");
        }

        var distinct = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < requested.Count; index++)
        {
            if (!TickerRow.IsKnownField(requested[index]))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{requested[index]}' is not a known ticker field.",
                    $"{IncludeFieldsArgument}[{index}]",
                    "Use a Tickers-tab column name or alias.");
            }

            if (seen.Add(requested[index]))
            {
                distinct.Add(requested[index]);
            }
        }

        return distinct;
    }

    private async Task<Universe> ResolveUniverseAsync(
        JsonElement arguments, bool allowUnregistered, IReadOnlyList<FilterRule> rules, TickerFilterEvaluator evaluator, List<string> warnings, bool storeResult, CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? requested = ToolArgs.StringArray(arguments, SymbolsArgument);
        string? groupIdRaw = ToolArgs.String(arguments, GroupIdArgument)?.Trim();
        string? resultIdRaw = ToolArgs.String(arguments, McpResultHandleStore.SymbolsFromResultIdArgument);

        if (resultIdRaw is not null && (requested is not null || groupIdRaw is not null))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{McpResultHandleStore.SymbolsFromResultIdArgument}' cannot be combined with '{SymbolsArgument}' or '{GroupIdArgument}'.",
                McpResultHandleStore.SymbolsFromResultIdArgument,
                "Send at most one of symbols, groupId, or symbolsFromResultId.");
        }

        if (requested is not null && groupIdRaw is not null)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{SymbolsArgument}' and '{GroupIdArgument}' cannot be combined.", GroupIdArgument, "Send one of them, or neither for every registered symbol.");
        }

        (int sliceOffset, int? sliceLimit) = McpResultHandleStore.ReadSliceArguments(arguments, resultIdRaw, 1, _limits.MaxFilterEvaluationSymbols, nameof(McpLimits.MaxFilterEvaluationSymbols));
        IReadOnlyList<string> available = await _gateway.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false);

        if (resultIdRaw is not null)
        {
            IReadOnlyList<string> slice = storeResult
                ? _resultHandles.ResolveSymbolsSliceForSave(resultIdRaw, 0, _limits.MaxFilterEvaluationSymbols, sliceOffset, sliceLimit, nameof(McpLimits.MaxFilterEvaluationSymbols))
                : _resultHandles.ResolveSymbolsSlice(resultIdRaw, 0, _limits.MaxFilterEvaluationSymbols, sliceOffset, sliceLimit, nameof(McpLimits.MaxFilterEvaluationSymbols));
            return await ValidateSymbolUniverseAsync("resultHandle", slice, available, allowUnregistered, rejectUnregistered: true, rules, evaluator, warnings, cancellationToken).ConfigureAwait(false);
        }

        if (requested is not null)
        {
            if (requested.Count > _limits.MaxFilterEvaluationSymbols)
            {
                throw LimitExceeded(requested.Count, SymbolsArgument);
            }

            return await ValidateSymbolUniverseAsync("symbols", requested, available, allowUnregistered, rejectUnregistered: false, rules, evaluator, warnings, cancellationToken).ConfigureAwait(false);
        }

        if (groupIdRaw is not null)
        {
            (Guid groupId, GroupMembers group) = await GroupMembersLookup.ResolveAsync(_groupResolver, groupIdRaw, GroupIdArgument, _limits.MaxFilterEvaluationSymbols, cancellationToken).ConfigureAwait(false);

            if (group.Symbols.Count > _limits.MaxFilterEvaluationSymbols)
            {
                throw LimitExceeded(group.Symbols.Count, GroupIdArgument);
            }

            if (group.UnregisteredCount > 0)
            {
                warnings.Add($"{group.UnregisteredCount} member(s) of the group are not registered and were left out.");
            }

            return new Universe("group", group.Symbols.Count + group.UnregisteredCount, group.UnregisteredCount, group.Symbols.ToList(), groupId.ToString("D").ToLowerInvariant());
        }

        List<string> distinct = available.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.Ordinal).ToList();
        // A malformed entry of the user's ticker list has no usable file name, so no row can be built for it.
        List<string> all = distinct.Where(TickerSymbol.IsWellFormed).ToList();
        if (all.Count > _limits.MaxFilterEvaluationSymbols)
        {
            throw LimitExceeded(all.Count, SymbolsArgument);
        }

        if (all.Count < distinct.Count)
        {
            warnings.Add($"{distinct.Count - all.Count} entr{(distinct.Count - all.Count == 1 ? "y" : "ies")} of the ticker list are not well-formed symbols and were left out.");
        }

        return new Universe("all", distinct.Count, 0, all, null);
    }

    private async Task<Universe> ValidateSymbolUniverseAsync(
        string kind,
        IReadOnlyList<string> requested,
        IReadOnlyList<string> available,
        bool allowUnregistered,
        bool rejectUnregistered,
        IReadOnlyList<FilterRule> rules,
        TickerFilterEvaluator evaluator,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var snapshot = new SymbolLookupSnapshot(available);
        var evaluated = new SortedSet<string>(StringComparer.Ordinal);
        var unregistered = new SortedSet<string>(StringComparer.Ordinal);
        bool rulesReadBars = TickerFilterEvaluator.NeedsCandles(rules);
        using IDisposable snapshotScope = SymbolLookupSnapshotScope.Enter(snapshot);
        for (int index = 0; index < requested.Count; index++)
        {
            string path = rejectUnregistered ? McpResultHandleStore.SymbolsFromResultIdArgument : $"{SymbolsArgument}[{index}]";
            _ = SymbolResolver.ValidateShapePreservingAmbiguous(requested[index], path);
            SymbolClassification classified = snapshot.Classify(requested[index]);
            string canonical = classified.CanonicalSymbol;
            if (classified.Kind == SymbolClassificationKind.LiteralAvailable)
            {
                evaluated.Add(canonical);
                continue;
            }

            if (!allowUnregistered && rejectUnregistered)
            {
                throw new ToolException(
                    ToolErrorCodes.SymbolNotFound,
                    $"Symbol '{canonical}' is not registered.",
                    McpResultHandleStore.SymbolsFromResultIdArgument,
                    "Pass allowUnregistered: true to evaluate unregistered symbols from a result handle, or call sa_list_tickers.");
            }

            if (allowUnregistered && !unregistered.Contains(canonical))
            {
                // When a rule reads the bars anyway, the evaluator reads and keeps them here, so the symbol is not read a second time.
                bool hasBars = rulesReadBars
                    ? await evaluator.HasStoredBarsAsync(canonical, cancellationToken).ConfigureAwait(false)
                    : await _symbols.HasStoredBarsAsync(canonical, cancellationToken).ConfigureAwait(false);
                if (!hasBars)
                {
                    throw SymbolResolver.NotStored(canonical, path);
                }

                evaluated.Add(canonical);
            }

            unregistered.Add(canonical);
        }

        if (unregistered.Count > 0)
        {
            warnings.Add(allowUnregistered
                ? SymbolResolver.OffListWarning(unregistered)
                : $"{unregistered.Count} symbol(s) are not registered and were left out: {SymbolResolver.NameList(unregistered)}.");
        }

        return new Universe(kind, requested.Count, unregistered.Count, evaluated.ToList(), null);
    }

    private ToolException LimitExceeded(int count, string parameter) => new(
        ToolErrorCodes.LimitExceeded,
        $"The universe has {count} symbols, which exceeds the limit of {_limits.MaxFilterEvaluationSymbols}.",
        parameter,
        McpLimitsSnapshot.ConfigurationHint(nameof(McpLimits.MaxFilterEvaluationSymbols), "Send fewer symbols or a smaller group."));

    private static void WriteFieldValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case decimal number:
                writer.WriteNumberValue(number);
                break;
            case double number when double.IsFinite(number):
                writer.WriteNumberValue(number);
                break;
            case double:
                writer.WriteNullValue();
                break;
            case long number:
                writer.WriteNumberValue(number);
                break;
            case int number:
                writer.WriteNumberValue(number);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case DateTimeOffset moment:
                writer.WriteStringValue(ToolJson.FormatDateTime(moment.UtcDateTime));
                break;
            case DateTime moment:
                writer.WriteStringValue(ToolJson.FormatDateTime(moment));
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private sealed record Universe(string Kind, int InputCount, int UnregisteredCount, IReadOnlyList<string> Symbols, string? GroupId);
}
