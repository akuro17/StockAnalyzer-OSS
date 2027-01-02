using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Backtest.Rebalance;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// <c>sa_run_rebalance_backtest</c>: runs a periodic rebalance backtest over point-in-time screener conditions
/// and 1..4 competition-ranked sides across D1 bars. Read-only (heavy); registered by default.
/// </summary>
internal sealed class RunRebalanceBacktestTool : IMcpTool
{
    public const string ToolName = "sa_run_rebalance_backtest";

    private const string SymbolsArgument = "symbols";
    private const string GroupIdArgument = "groupId";
    private const string FilterArgument = "filter";
    private const string RankByArgument = "rankBy";
    private const string RankModeArgument = "rankMode";
    private const string RankDetailsArgument = "includeRankDetails";
    private const string PolicyArgument = "policy";
    private const string PolicyDetailsArgument = "includePolicyDetails";
    private const string ShortfallKey = "shortfallMode";
    private const string BufferKey = "bufferRanks";
    private static readonly JsonSerializerOptions PolicyJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };
    // A conservative lower bound on bytes per target/execution pair: these mandatory ASCII key names alone
    // appear in every pair, in both Dual and TextOnly. Omit all values, punctuation, other fields and envelope.
    private static int MinimumPolicyEntryBytes =>
        "evaluationIdsymbolsidestatusrequestedQuantityfilledQuantityfillDatereferenceDatereferencePricefillPricefixedFeeperUnitRateunitFeecommissionslippageImpactcashDelta"u8.Length
        + "symbolselectionReasonordinalRanktargetWeightreferenceDatereferenceClosetargetQuantityheldQuantityquantityReason"u8.Length;
    private const string DirectionKey = "direction";
    private const string HoldingsArgument = "holdings";
    private const string FrequencyArgument = "frequency";
    private const string MonthArgument = "month";
    private const string StartDateArgument = "startDate";
    private const string EndDateArgument = "endDate";
    private const string AccountArgument = "account";
    private const string EquityCurveArgument = BacktestDiagnostics.EquityCurveArgument;

    private const int DefaultAnchorMonth = 7; // [U-19]
    private const int MinRankKeys = 1;
    private const int MaxRankKeys = 4;

    private static readonly string[] AccountKeys = { "initialCapital", "commissionFlat", "commissionPerUnit", "slippageRatio" };

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly ITickerGroupResolver _groupResolver;
    private readonly SymbolResolver _symbols;
    private readonly ScreenerConditionBinder _binder;
    private readonly IRebalanceBacktestService _rebalanceService;
    private readonly McpLimits _limits;
    private readonly McpResultHandleStore _resultHandles;

    public RunRebalanceBacktestTool(
        IReadOnlyStockAnalyzerGateway gateway,
        ITickerGroupResolver groupResolver,
        SymbolResolver symbols,
        ScreenerConditionBinder binder,
        IRebalanceBacktestService rebalanceService,
        McpLimits limits,
        McpResultHandleStore? resultHandles = null)
    {
        _gateway = gateway;
        _groupResolver = groupResolver;
        _symbols = symbols;
        _binder = binder;
        _rebalanceService = rebalanceService;
        _limits = limits;
        _resultHandles = resultHandles ?? new McpResultHandleStore();
    }

    public string Name => ToolName;

    public string Description =>
        $"Runs a periodic rebalance backtest across 1..{_limits.MaxRebalanceUniverseSymbols} symbols (symbols, groupId, or {McpResultHandleStore.SymbolsFromResultIdArgument}) with point-in-time screener filter and 1..{MaxRankKeys} rankBy sides on D1 bars. " +
        "Japanese 100-share trading units are not reproduced (quantities are whole shares). Read-only (heavy). " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => true;

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForStartAndEndDate;

    public string? CompactUsageHint => "Keep includeEquityCurve None or narrow the date range / universe.";

    public string? ExampleArgumentsJson =>
        "{\"symbols\":[\"AAPL\",\"MSFT\"],\"rankBy\":[{\"column\":\"FiledRevenue\",\"direction\":\"Descending\"}],\"holdings\":1,\"frequency\":\"Annual\",\"month\":7,\"startDate\":\"2024-01-01\",\"endDate\":\"2025-12-31\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .StringArray(SymbolsArgument, $"1..{_limits.MaxRebalanceUniverseSymbols}; exclusive.", minItems: 1)
        .String(GroupIdArgument, $"GUID.")
        .String(McpResultHandleStore.SymbolsFromResultIdArgument, $"Handle.")
        .Integer(McpResultHandleStore.ResultOffsetArgument, $"0-based.", defaultValue: 0, minimum: 0)
        .Integer(McpResultHandleStore.ResultLimitArgument, $"Count.", minimum: 1, maximum: _limits.MaxRebalanceUniverseSymbols)
        .FreeObject(FilterArgument, "PIT tree.")
        .ObjectArray(RankByArgument, $"1..{MaxRankKeys} ordered sides.", ToolSchema.OpenObject(), required: true, minItems: MinRankKeys)
        .String(RankModeArgument, "Default CompetitionRank.", allowedValues: Enum.GetNames<RebalanceRankMode>())
        .Boolean(RankDetailsArgument, "Default false.")
        .NullableObject(PolicyArgument, ToolSchema.Object()
            .String(ShortfallKey, "Default KeepCash.", allowedValues: Enum.GetNames<RebalanceShortfallMode>())
            .Integer(BufferKey, "Ranks.", minimum: 0, maximum: _limits.MaxRebalanceUniverseSymbols))
        .Boolean(PolicyDetailsArgument, "Default false.")
        .Integer(HoldingsArgument, $"Count.", required: true, minimum: 1, maximum: _limits.MaxRebalanceHoldings)
        .String(FrequencyArgument, $"Default {RebalanceFrequency.Annual}.", allowedValues: Enum.GetNames<RebalanceFrequency>())
        .Integer(MonthArgument, $"Anchor.", defaultValue: DefaultAnchorMonth, minimum: 1, maximum: 12)
        .String(StartDateArgument, $"{ToolJson.DateFormat}.", required: true)
        .String(EndDateArgument, $"{ToolJson.DateFormat}.", required: true)
        .FreeObject(AccountArgument, "Capital/costs.")
        .String(EquityCurveArgument, $"Default {RebalanceEquityCurveGranularity.None}.", allowedValues: Enum.GetNames<RebalanceEquityCurveGranularity>())
        .Boolean(SymbolResolver.AllowUnregisteredArgument, "Off-list D1.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        DateOnly startDate = ToolArgs.Date(arguments, StartDateArgument)
            ?? throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{StartDateArgument}' is required.", StartDateArgument);
        DateOnly endDate = ToolArgs.Date(arguments, EndDateArgument)
            ?? throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{EndDateArgument}' is required.", EndDateArgument);
        if (startDate > endDate)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{StartDateArgument} must not be after {EndDateArgument}.", StartDateArgument);
        }

        (RebalanceRankMode mode, bool details) = BindRankOptions(arguments);
        (RebalancePolicy policy, bool policyDetails) = BindPolicy(arguments);
        int holdings = ParseHoldings(arguments);
        RebalanceFrequency frequency = ParseFrequency(arguments);
        int month = ParseMonth(arguments);
        RebalanceEquityCurveGranularity curveGranularity = ParseCurveGranularity(arguments);
        RebalanceAccountSettings account = ParseAccount(arguments);
        bool allowUnregistered = ToolArgs.Boolean(arguments, SymbolResolver.AllowUnregisteredArgument) ?? false;

        IScreeningCondition? filter = BindFilter(arguments);
        IReadOnlyList<RebalanceRankKey> rankBy = BindRankBy(arguments);

        (List<string> universe, List<string> universeWarnings, string universeSourceParam) = await ResolveUniverseAsync(arguments, allowUnregistered, cancellationToken).ConfigureAwait(false);

        RebalanceBacktestResult result;
        try
        {
            result = await _rebalanceService.RunAsync(
                new RebalanceBacktestRequest(
                    Symbols: universe,
                    Filter: filter,
                    RankBy: rankBy,
                    Holdings: holdings,
                    Frequency: frequency,
                    Month: month,
                    StartDate: startDate,
                    EndDate: endDate,
                    Account: account,
                    EquityCurveGranularity: curveGranularity,
                    MaxReturnedRebalances: _limits.MaxReturnedTrades,
                    MaxEvaluationDates: _limits.MaxRebalanceDates) { RankMode = mode, IncludeRankDetails = details,
                        Policy = policy, IncludePolicyDetails = policyDetails,
                        MaxReturnedPolicyEntries = _limits.MaxResponseBytes / MinimumPolicyEntryBytes },
                progress: null,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (RebalanceCurrencyMismatchException ex)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, ex.Message, universeSourceParam, "Use a single-currency universe.");
        }
        catch (RebalanceDelistingDataException ex)
        {
            throw new ToolException(ToolErrorCodes.DataUnavailable, "A held symbol cannot be priced for delisting liquidation.")
            { DelistingFailure = ex };
        }
        catch (RebalanceInsufficientDataException ex)
        {
            throw new ToolException(ToolErrorCodes.InsufficientMarketData, ex.Message, StartDateArgument, "Widen the date range or choose a different rebalance month/frequency.");
        }
        catch (RebalanceEvaluationDatesExceededException ex)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                ex.Message,
                EndDateArgument,
                $"Raise {McpLimits.SectionName}:{nameof(McpLimits.MaxRebalanceDates)} in appsettings.json (up to 600) or shorten the date range.");
        }
        catch (RebalancePolicyEvidenceLimitException ex)
        {
            throw new ToolException(ToolErrorCodes.LimitExceeded, ex.Message, hint: "Narrow the date range or request fewer holdings.");
        }
        catch (OverflowException)
        {
            throw new ToolException(
                ToolErrorCodes.BacktestArithmeticOverflow,
                "Rebalance backtest arithmetic overflowed decimal bounds.",
                AccountArgument,
                "Lower initialCapital or narrow the date range.");
        }

        return WriteResponse(result, universeWarnings, holdings, frequency, month, curveGranularity, mode, rankBy);
    }

    private static (RebalanceRankMode, bool) BindRankOptions(JsonElement arguments)
    {
        bool sawMode = false, sawDetails = false, details = false;
        RebalanceRankMode mode = RebalanceRankMode.CompetitionRank;
        foreach (JsonProperty property in arguments.EnumerateObject())
        {
            if (property.NameEquals(RankModeArgument))
            {
                if (sawMode || property.Value.ValueKind != JsonValueKind.String)
                    throw new ToolException(ToolErrorCodes.InvalidArgument, "Expected a single rankMode string.", RankModeArgument);
                sawMode = true;
                mode = property.Value.GetString() switch
                {
                    nameof(RebalanceRankMode.CompetitionRank) => RebalanceRankMode.CompetitionRank,
                    nameof(RebalanceRankMode.MidrankPercentile) => RebalanceRankMode.MidrankPercentile,
                    _ => throw new ToolException(ToolErrorCodes.InvalidArgument, "Unknown rankMode.", RankModeArgument)
                };
            }
            else if (property.NameEquals(RankDetailsArgument))
            {
                if (sawDetails || property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new ToolException(ToolErrorCodes.InvalidArgument, "Expected a single includeRankDetails boolean.", RankDetailsArgument);
                sawDetails = true;
                details = property.Value.GetBoolean();
            }
        }
        return (mode, details);
    }

    private (RebalancePolicy, bool) BindPolicy(JsonElement arguments)
    {
        static ToolException Invalid(string name) => new(ToolErrorCodes.InvalidArgument, $"Invalid or duplicate '{name}'.", name);
        bool seen = false, seenDetails = false, details = false;
        long buffer = 0;
        var mode = RebalanceShortfallMode.KeepCash;
        foreach (JsonProperty top in arguments.EnumerateObject())
        {
            if (top.NameEquals(PolicyDetailsArgument))
            {
                if (seenDetails || top.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid(PolicyDetailsArgument);
                seenDetails = true; details = top.Value.GetBoolean();
            }
            else if (top.NameEquals(PolicyArgument))
            {
                if (seen) throw Invalid(PolicyArgument);
                seen = true;
                if (top.Value.ValueKind == JsonValueKind.Null) continue;
                if (top.Value.ValueKind != JsonValueKind.Object) throw Invalid(PolicyArgument);
                bool seenMode = false, seenBuffer = false;
                foreach (JsonProperty child in top.Value.EnumerateObject())
                {
                    string path = PolicyArgument + "." + child.Name;
                    switch (child.Name)
                    {
                        case ShortfallKey when !seenMode && child.Value.ValueKind == JsonValueKind.String:
                            seenMode = true;
                            mode = child.Value.GetString() switch
                            {
                                nameof(RebalanceShortfallMode.KeepCash) => RebalanceShortfallMode.KeepCash,
                                nameof(RebalanceShortfallMode.RedistributeSelected) => RebalanceShortfallMode.RedistributeSelected,
                                _ => throw Invalid(path)
                            };
                            break;
                        case BufferKey when !seenBuffer && child.Value.ValueKind == JsonValueKind.Number && child.Value.TryGetInt64(out long raw):
                            seenBuffer = true;
                            buffer = raw; break;
                        default: throw Invalid(path);
                    }
                }
            }
        }
        // Check the range only after all new keys and shapes have been validated: duplicate input is
        // INVALID_ARGUMENT regardless of the order of its values. Keep the original Int64 until it fits.
        const string bufferPath = PolicyArgument + "." + BufferKey;
        if (buffer < 0) throw Invalid(bufferPath);
        if (buffer > _limits.MaxRebalanceUniverseSymbols) throw new ToolException(ToolErrorCodes.LimitExceeded,
            $"{bufferPath} exceeds {nameof(McpLimits.MaxRebalanceUniverseSymbols)} ({_limits.MaxRebalanceUniverseSymbols}).", bufferPath);
        return (new(mode, checked((int)buffer)), details);
    }

    private int ParseHoldings(JsonElement arguments)
    {
        long? raw = ToolArgs.Integer(arguments, HoldingsArgument);
        if (raw is null)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{HoldingsArgument}' is required.", HoldingsArgument);
        }

        if (raw < 1)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{HoldingsArgument}' must be at least 1.", HoldingsArgument);
        }

        if (raw > _limits.MaxRebalanceHoldings)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"Argument '{HoldingsArgument}' ({raw}) exceeds {_limits.MaxRebalanceHoldings}.",
                HoldingsArgument,
                $"Raise {McpLimits.SectionName}:{nameof(McpLimits.MaxRebalanceHoldings)} in appsettings.json (up to 500) or use {_limits.MaxRebalanceHoldings} or fewer.");
        }

        return (int)raw;
    }

    private static RebalanceFrequency ParseFrequency(JsonElement arguments)
    {
        string? raw = ToolArgs.String(arguments, FrequencyArgument);
        if (raw is null)
        {
            return RebalanceFrequency.Annual;
        }

        if (Enum.TryParse(raw, ignoreCase: false, out RebalanceFrequency parsed) && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"Unknown {FrequencyArgument} '{raw}'.",
            FrequencyArgument,
            $"Supported: {string.Join(", ", Enum.GetNames<RebalanceFrequency>())}.");
    }

    private static int ParseMonth(JsonElement arguments)
    {
        long? raw = ToolArgs.Integer(arguments, MonthArgument);
        if (raw is null)
        {
            return DefaultAnchorMonth;
        }

        if (raw < 1 || raw > 12)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{MonthArgument}' must be between 1 and 12.", MonthArgument);
        }

        return (int)raw;
    }

    private static RebalanceEquityCurveGranularity ParseCurveGranularity(JsonElement arguments)
    {
        string? raw = ToolArgs.String(arguments, EquityCurveArgument);
        if (raw is null)
        {
            return RebalanceEquityCurveGranularity.None;
        }

        if (Enum.TryParse(raw, ignoreCase: false, out RebalanceEquityCurveGranularity parsed) && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"Unknown {EquityCurveArgument} '{raw}'.",
            EquityCurveArgument,
            $"Supported: {string.Join(", ", Enum.GetNames<RebalanceEquityCurveGranularity>())}.");
    }

    private static RebalanceAccountSettings ParseAccount(JsonElement arguments)
    {
        if (!arguments.TryGetProperty(AccountArgument, out JsonElement account) || account.ValueKind == JsonValueKind.Null)
        {
            return new RebalanceAccountSettings(
                InitialCapital: BacktestDefaults.InitialCapital,
                CommissionFlat: BacktestDefaults.CommissionFlat,
                CommissionPerUnit: BacktestDefaults.CommissionPerUnit,
                SlippageRatio: BacktestDefaults.SlippageRatio);
        }

        ConditionJson.RequireObject(account, AccountArgument);
        ConditionJson.RejectUnknownKeys(account, AccountArgument, AccountKeys);

        decimal initialCapital = ToolArgs.Decimal(account, "initialCapital") ?? BacktestDefaults.InitialCapital;
        decimal commissionFlat = ToolArgs.Decimal(account, "commissionFlat") ?? BacktestDefaults.CommissionFlat;
        decimal commissionPerUnit = ToolArgs.Decimal(account, "commissionPerUnit") ?? BacktestDefaults.CommissionPerUnit;
        decimal slippageRatio = ToolArgs.Decimal(account, "slippageRatio") ?? BacktestDefaults.SlippageRatio;

        if (initialCapital <= 0m)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "account.initialCapital must be > 0.", $"{AccountArgument}.initialCapital");
        }

        if (commissionFlat < 0m)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "account.commissionFlat must be >= 0.", $"{AccountArgument}.commissionFlat");
        }

        if (commissionPerUnit < 0m)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "account.commissionPerUnit must be >= 0.", $"{AccountArgument}.commissionPerUnit");
        }

        if (slippageRatio < 0m || slippageRatio >= 1m)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "account.slippageRatio must satisfy 0 <= s < 1.", $"{AccountArgument}.slippageRatio");
        }

        return new RebalanceAccountSettings(initialCapital, commissionFlat, commissionPerUnit, slippageRatio);
    }

    private IScreeningCondition? BindFilter(JsonElement arguments)
    {
        if (!arguments.TryGetProperty(FilterArgument, out JsonElement filterObj) || filterObj.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        BoundScreenerCondition bound = _binder.Bind(filterObj, FilterArgument);
        if (bound.ComparisonSymbols.Count > 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Two-ticker comparison symbols are not supported in rebalance filter.", FilterArgument);
        }

        if (bound.ExplicitFrameSides.Count > 0)
        {
            foreach (ScreenerIndicatorSideConfig explicitSide in bound.ExplicitFrameSides)
            {
                if (explicitSide.TimeFrame != TimeFrame.D1)
                {
                    throw new ToolException(ToolErrorCodes.UnsupportedTimeFrame, $"Rebalance filter evaluates D1 bars only; side requested {explicitSide.TimeFrame}.", FilterArgument);
                }
            }
        }

        _binder.RequireAsOfCompatible(bound.Leaves, isTemplate: false, StartDateArgument);
        return bound.Condition;
    }

    private IReadOnlyList<RebalanceRankKey> BindRankBy(JsonElement arguments)
    {
        if (!arguments.TryGetProperty(RankByArgument, out JsonElement rankArray) || rankArray.ValueKind != JsonValueKind.Array)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{RankByArgument}' must be a non-empty array of rank keys.", RankByArgument);
        }

        int count = rankArray.GetArrayLength();
        if (count < MinRankKeys)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{RankByArgument}' must contain at least {MinRankKeys} key.", RankByArgument);
        }

        if (count > MaxRankKeys)
        {
            throw new ToolException(ToolErrorCodes.LimitExceeded, $"Argument '{RankByArgument}' allows at most {MaxRankKeys} rank keys.", RankByArgument);
        }

        var keys = new List<RebalanceRankKey>(count);
        for (int i = 0; i < count; i++)
        {
            string itemPath = $"{RankByArgument}[{i}]";
            JsonElement item = rankArray[i];
            ConditionJson.RequireObject(item, itemPath);

            RebalanceSortDirection direction = RebalanceSortDirection.Descending;
            if (item.TryGetProperty(DirectionKey, out JsonElement dirElem) && dirElem.ValueKind != JsonValueKind.Null)
            {
                if (dirElem.ValueKind != JsonValueKind.String)
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"{itemPath}.{DirectionKey} must be 'Ascending' or 'Descending'.", $"{itemPath}.{DirectionKey}");
                }

                string dirText = dirElem.GetString()!;
                if (!Enum.TryParse(dirText, ignoreCase: false, out direction) || !Enum.IsDefined(direction))
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"Unknown {DirectionKey} '{dirText}'.", $"{itemPath}.{DirectionKey}", "Use 'Ascending' or 'Descending'.");
                }
            }

            using JsonDocument sideOnlyDoc = StripDirectionProperty(item);
            BoundSortSide bound = _binder.BindSortSide(sideOnlyDoc.RootElement, itemPath);
            if (bound.ComparisonSymbols.Count > 0)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, "Two-ticker comparison symbols are not supported in rankBy.", itemPath);
            }

            if (bound.NamesFrame && bound.Side.TimeFrame != TimeFrame.D1)
            {
                throw new ToolException(ToolErrorCodes.UnsupportedTimeFrame, $"Rebalance rankBy evaluates D1 bars only; side requested {bound.Side.TimeFrame}.", itemPath);
            }

            _binder.RequireAsOfCompatible(new[] { bound.Leaf }, isTemplate: false, StartDateArgument);
            keys.Add(new RebalanceRankKey(bound.Side, direction));
        }

        return keys;
    }

    private static JsonDocument StripDirectionProperty(JsonElement obj)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (JsonProperty prop in obj.EnumerateObject())
            {
                if (!string.Equals(prop.Name, DirectionKey, StringComparison.Ordinal))
                {
                    prop.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        return JsonDocument.Parse(stream.ToArray());
    }

    private async Task<(List<string> Universe, List<string> Warnings, string SourceParam)> ResolveUniverseAsync(
        JsonElement arguments,
        bool allowUnregistered,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? requested = ToolArgs.StringArray(arguments, SymbolsArgument);
        string? groupIdRaw = ToolArgs.String(arguments, GroupIdArgument);
        string? resultId = ToolArgs.String(arguments, McpResultHandleStore.SymbolsFromResultIdArgument);

        int sourceCount = (requested is not null ? 1 : 0) + (groupIdRaw is not null ? 1 : 0) + (resultId is not null ? 1 : 0);
        if (sourceCount > 1)
        {
            string param = resultId is not null ? McpResultHandleStore.SymbolsFromResultIdArgument : GroupIdArgument;
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{SymbolsArgument}', '{GroupIdArgument}' and '{McpResultHandleStore.SymbolsFromResultIdArgument}' cannot be combined.", param);
        }

        if (sourceCount == 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Give one of '{SymbolsArgument}', '{GroupIdArgument}' or '{McpResultHandleStore.SymbolsFromResultIdArgument}'.", SymbolsArgument);
        }

        (int sliceOffset, int? sliceLimit) = McpResultHandleStore.ReadSliceArguments(arguments, resultId, 1, _limits.MaxRebalanceUniverseSymbols);
        var warnings = new List<string>();

        if (resultId is not null)
        {
            IReadOnlyList<string> stored = _resultHandles.ResolveSymbolsSlice(resultId, 1, _limits.MaxRebalanceUniverseSymbols, sliceOffset, sliceLimit);
            var canonicalized = new List<string>(stored.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < stored.Count; i++)
            {
                string raw = stored[i];
                if (!TickerSymbol.TryCanonicalizeNonSynthetic(raw, out string sym))
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Result handle '{resultId}' contains unsupported or synthetic symbol '{raw}' at index {i}.",
                        McpResultHandleStore.SymbolsFromResultIdArgument,
                        "Pass a result handle containing individual physical ticker symbols only.");
                }

                if (seen.Add(sym))
                {
                    canonicalized.Add(sym);
                }
            }

            return (canonicalized, warnings, McpResultHandleStore.SymbolsFromResultIdArgument);
        }

        if (requested is not null)
        {
            if (requested.Count == 0)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, "At least 1 symbol is required.", SymbolsArgument);
            }

            if (requested.Count > _limits.MaxRebalanceUniverseSymbols)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Universe contains {requested.Count} symbols, exceeding MaxRebalanceUniverseSymbols ({_limits.MaxRebalanceUniverseSymbols}).",
                    SymbolsArgument,
                    $"Raise {McpLimits.SectionName}:{nameof(McpLimits.MaxRebalanceUniverseSymbols)} in appsettings.json (up to 5000) or narrow the universe.");
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var universe = new List<string>(requested.Count);
            var offList = new SortedSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < requested.Count; i++)
            {
                ResolvedSymbol resolved = await _symbols.ResolveAsync(
                    requested[i],
                    $"{SymbolsArgument}[{i}]",
                    allowUnregistered,
                    cancellationToken,
                    allowSynthetic: false).ConfigureAwait(false);
                if (!resolved.IsRegistered)
                {
                    offList.Add(resolved.Symbol);
                }

                if (seen.Add(resolved.Symbol))
                {
                    universe.Add(resolved.Symbol);
                }
            }

            if (offList.Count > 0)
            {
                warnings.Add(SymbolResolver.OffListWarning(offList));
            }

            return (universe, warnings, SymbolsArgument);
        }

        // groupId
        (Guid _, GroupMembers group) = await GroupMembersLookup.ResolveAsync(
            _groupResolver,
            groupIdRaw!,
            GroupIdArgument,
            _limits.MaxRebalanceUniverseSymbols,
            cancellationToken).ConfigureAwait(false);

        var distinct = group.Symbols.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count == 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "The group contains no symbols.", GroupIdArgument);
        }

        if (distinct.Count > _limits.MaxRebalanceUniverseSymbols)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"The group contains {distinct.Count} symbols, exceeding MaxRebalanceUniverseSymbols ({_limits.MaxRebalanceUniverseSymbols}).",
                GroupIdArgument,
                $"Raise {McpLimits.SectionName}:{nameof(McpLimits.MaxRebalanceUniverseSymbols)} in appsettings.json (up to 5000) or pick a smaller group.");
        }

        if (group.UnregisteredCount > 0)
        {
            warnings.Add($"{group.UnregisteredCount} member(s) of the group are not registered and were left out.");
        }

        return (distinct, warnings, GroupIdArgument);
    }

    private static string WriteResponse(
        RebalanceBacktestResult result,
        IReadOnlyList<string> universeWarnings,
        int holdings,
        RebalanceFrequency frequency,
        int month,
        RebalanceEquityCurveGranularity curveGranularity,
        RebalanceRankMode mode, IReadOnlyList<RebalanceRankKey> rankBy)
    {
        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("startDate", ToolJson.FormatDate(result.StartDate));
            writer.WriteString("endDate", ToolJson.FormatDate(result.EndDate));
            writer.WriteNumber("universeCount", result.UniverseCount);
            writer.WriteNumber("holdings", holdings);
            writer.WriteString("frequency", frequency.ToString());
            writer.WriteNumber("month", month);
            writer.WriteNumber("evaluationDatesCount", result.EvaluationDatesCount);
            writer.WriteNumber("initialCapital", result.InitialCapital);
            writer.WriteNumber("finalEquity", result.FinalEquity);

            writer.WriteStartObject("report");
            BacktestReportJson.WriteMetric(writer, "totalReturn", result.TotalReturn);
            BacktestReportJson.WriteMetric(writer, "cagr", result.Cagr);
            BacktestReportJson.WriteMetric(writer, "maxDrawdown", result.MaxDrawdown);
            BacktestReportJson.WriteMetric(writer, "annualizedSharpe", result.AnnualizedSharpe);

            writer.WriteStartArray("yearlyReturns");
            foreach (PeriodicReturn yr in result.YearlyReturns)
            {
                writer.WriteStartObject();
                writer.WriteNumber("year", yr.Year);
                ToolJson.WriteNullableNumber(writer, "returnRatio", yr.ReturnRatio);
                writer.WriteBoolean("isPartial", yr.IsPartial);
                if (yr.Reason is { } reason)
                {
                    writer.WriteString("reason", reason);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();

            if (curveGranularity != RebalanceEquityCurveGranularity.None)
            {
                EquityCurveResolution resolution = curveGranularity == RebalanceEquityCurveGranularity.Weekly
                    ? EquityCurveResolution.Weekly
                    : EquityCurveResolution.Monthly;
                BacktestDiagnostics.WriteEquityCurve(writer, resolution, result.EquityCurve);
            }

            if (mode == RebalanceRankMode.MidrankPercentile)
            {
                writer.WriteStartObject("rankScoring");
                WriteRankUnits(writer, mode);
                writer.WriteStartArray("directions");
                foreach (RebalanceRankKey key in rankBy) writer.WriteStringValue(key.Direction.ToString());
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteNumber("totalRebalanceRows", result.TotalRebalanceRows);
            writer.WriteBoolean("rebalanceRowsTruncated", result.RebalanceRowsTruncated);
            writer.WriteStartArray("rebalances");
            foreach (RebalanceEventSummary ev in result.Rebalances)
            {
                writer.WriteStartObject();
                writer.WriteString("evaluationDate", ToolJson.FormatDate(ev.EvaluationDate));

                writer.WriteStartArray("selected");
                foreach (RebalanceSelectedEntry s in ev.Selected)
                {
                    writer.WriteStartObject();
                    writer.WriteString("symbol", s.Symbol);
                    writer.WriteNumber("score", s.Score);
                    writer.WriteNumber("targetQuantity", s.TargetQuantity);
                    if (s.SelectionScore is { } score) writer.WriteNumber("selectionScore", score);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();

                writer.WriteStartObject("droppedCounts");
                writer.WriteNumber("noRecentBarCount", ev.DroppedCounts.NoRecentBarCount);
                writer.WriteNumber("filteredOutCount", ev.DroppedCounts.FilteredOutCount);
                writer.WriteNumber("missingRankValueCount", ev.DroppedCounts.MissingRankValueCount);
                writer.WriteNumber("noExecutionBarSellDeferredCount", ev.DroppedCounts.NoExecutionBarSellDeferredCount);
                writer.WriteNumber("noExecutionBarBuyDroppedCount", ev.DroppedCounts.NoExecutionBarBuyDroppedCount);
                writer.WriteNumber("insufficientCashBuySkippedCount", ev.DroppedCounts.InsufficientCashBuySkippedCount);
                writer.WriteNumber("delistedLiquidatedCount", ev.DroppedCounts.DelistedLiquidatedCount);
                writer.WriteEndObject();

                if (ev.RankDetails is { } details) WriteRankDetails(writer, details);
                if (ev.PolicyDetails is { } policy)
                {
                    writer.WritePropertyName("policyDetails");
                    JsonSerializer.Serialize(writer, policy, PolicyJson);
                }
                writer.WriteNumber("turnover", ev.Turnover);
                if (ev.DelistedSymbols.Count > 0)
                {
                    ToolJson.WriteStringArray(writer, "delistedSymbols", ev.DelistedSymbols);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            var allWarnings = new List<string>(result.Warnings.Count + universeWarnings.Count);
            allWarnings.AddRange(result.Warnings);
            allWarnings.AddRange(universeWarnings);
            ToolJson.WriteStringArray(writer, "warnings", allWarnings);

            writer.WriteEndObject();
        });
    }

    private static void WriteRankUnits(Utf8JsonWriter writer, RebalanceRankMode mode)
    {
        writer.WriteString("mode", mode.ToString());
        writer.WriteString("unit", mode == RebalanceRankMode.CompetitionRank ? "CompetitionRankSum" : "DisadvantagePointSum");
        writer.WriteString("order", "Ascending");
    }

    private static void WriteRankDetails(Utf8JsonWriter w, RebalanceRankDetails details)
    {
        w.WriteStartObject("rankDetails");
        WriteRankUnits(w, details.Mode);
        w.WriteNumber("candidateCount", details.CandidateCount);
        w.WriteNumber("allKeysValidCount", details.AllKeysValidCount);
        w.WriteNumber("missingAnyKeyCount", details.CandidateCount - details.AllKeysValidCount);
        w.WriteStartArray("keys");
        foreach (var key in details.Keys)
        {
            int missing = details.CandidateCount - key.ValidCount;
            w.WriteStartObject();
            w.WriteNumber("keyIndex", key.KeyIndex);
            w.WriteString("direction", key.Direction.ToString());
            w.WriteNumber("validCount", key.ValidCount);
            w.WriteNumber("missingCount", missing);
            w.WriteNumber("denominatorCount", key.ValidCount);
            w.WriteStartArray("missingReasons");
            if (missing > 0)
            {
                w.WriteStartObject();
                w.WriteString("reason", "ValueUnavailable");
                w.WriteNumber("count", missing);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("selected");
        foreach (var row in details.Selected)
        {
            w.WriteStartObject();
            w.WriteString("symbol", row.Symbol);
            w.WriteNumber("ordinalRank", row.OrdinalRank);
            w.WriteNumber("selectionScore", row.SelectionScore);
            w.WriteStartArray("keys");
            foreach (var key in row.Keys)
            {
                w.WriteStartObject();
                w.WriteNumber("keyIndex", key.KeyIndex);
                w.WriteNumber("value", key.Value);
                w.WriteNumber("points", key.Points);
                if (key.RawPercentile is { } raw) w.WriteNumber("rawPercentile", raw);
                else w.WriteNumber("competitionRank", key.CompetitionRank);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
