using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// MCP tool <c>sa_screen_cointegrated_pairs</c>: screens unordered pairs across a symbol universe using
/// bidirectional Engle-Granger, KPSS and OU half-life. BH is exploratory; optional frozen-family BY adds I(1) diagnostics.
/// </summary>
internal sealed class ScreenCointegratedPairsTool : IMcpStagedResultTool
{
    public const int MinScreenSymbols = 2;

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly McpLimits _limits;
    private readonly PairScreeningResultStore _resultStore;
    private readonly bool _compactDefaults;

    public ScreenCointegratedPairsTool(
        IReadOnlyStockAnalyzerGateway gateway,
        McpLimits limits,
        PairScreeningResultStore resultStore,
        bool compactDefaults = false)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _resultStore = resultStore ?? throw new ArgumentNullException(nameof(resultStore));
        _compactDefaults = compactDefaults;

        InputSchemaJson = ToolSchema.Object()
            .StringArray(
                "symbols",
                FormattableString.Invariant(
                    $"Distinct non-synthetic ticker symbols to screen ({MinScreenSymbols}..{_limits.MaxPairScreenSymbols}; unordered pair count n*(n-1)/2 must not exceed {_limits.MaxPairScreenPairs})."),
                required: true,
                minItems: MinScreenSymbols)
            .String("asOfDate", $"Optional point-in-time cutoff date ({ToolJson.DateFormat}). Default: latest available common date.")
            .Integer(
                "formationLookbackDays",
                FormattableString.Invariant(
                    $"Formation lookback window in trading days ({PairTradingDefaults.MinEngleGrangerSampleSize}..{PairTradingDefaults.MaxEngleGrangerSampleSize}). Default {PairTradingDefaults.DefaultFormationLookbackDays}."),
                defaultValue: PairTradingDefaults.DefaultFormationLookbackDays,
                minimum: PairTradingDefaults.MinEngleGrangerSampleSize,
                maximum: PairTradingDefaults.MaxEngleGrangerSampleSize)
            .Number(
                "bhFdrAlpha",
                FormattableString.Invariant(
                    $"Nominal alpha for exploratory BH and optional frozen-family BY numerical labels, strictly in (0, 1). Default {PairTradingDefaults.DefaultBhFdrAlpha}."))
            .Boolean("requireSameSector", "When true, restrict candidate pairs to matching sector metadata. Default true.")
            .Boolean("strictPriceBasis", "When true, fail if signal and accounting price bases cannot be verified without fallback. Default false.")
            .Boolean("includeFrozenByDiagnostics", "When true, return a separate fixed-family Benjamini-Yekutieli numerical diagnostic without an FDR guarantee. Default false.")
            .String("marketProfileId", "Optional market profile override (e.g. JPX_TSE, US_EQUITIES).")
            .Integer(
                "maxReturnedPairs",
                FormattableString.Invariant(
                    $"Maximum ranked candidate pairs returned inline (1..{_limits.MaxPairScreenReturnedCandidates}). Default {_limits.MaxPairScreenReturnedCandidates}."),
                defaultValue: _limits.MaxPairScreenReturnedCandidates,
                minimum: 1,
                maximum: _limits.MaxPairScreenReturnedCandidates)
            .Boolean("storeResult", "When true, store the screening response in the in-memory LRU cache and return resultHandleId. Default false.")
            .Integer(
                SeriesOutputOptions.DecimalPlacesArgument,
                SeriesOutputOptions.DecimalPlacesDescription("output numbers", _compactDefaults),
                minimum: 0,
                maximum: SeriesOutputOptions.MaxDecimalPlaces)
            .Build();
    }

    public string Name => "sa_screen_cointegrated_pairs";

    public bool IsHeavy => true;

    public string Description =>
        "Screen unordered stock pairs with bidirectional Engle-Granger, KPSS and OU half-life. BH is exploratory. "
        + "Optional frozen-family BY adds I(1) prechecks and numerical labels; neither establishes nominal FDR control. "
        + ToolJson.DocLink(Name);

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForAsOfDate;

    public string CompactUsageHint =>
        "Pass decimalPlaces: 4, storeResult: true, or a smaller maxReturnedPairs.";

    public string ExampleArgumentsJson =>
        """{"symbols":["7203-T","7267-T","7201-T"],"formationLookbackDays":252,"bhFdrAlpha":0.05}""";

    public string InputSchemaJson { get; }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        StagedToolResult staged = await PrepareResultAsync(arguments, cancellationToken).ConfigureAwait(false);
        return staged.Complete is { } complete
            ? complete(static json => (json, true), cancellationToken)
            : staged.StructuredJson;
    }

    public async Task<StagedToolResult> PrepareResultAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ImmutableArray<string> symbols = PairTradingMcpMapper.ParseRequiredSymbolsArray(
            arguments,
            "symbols",
            MinScreenSymbols,
            _limits.MaxPairScreenSymbols);

        long pairCount = (long)symbols.Length * (symbols.Length - 1) / 2;
        if (pairCount > _limits.MaxPairScreenPairs)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Symbol count ({symbols.Length}) produces {pairCount} unordered pairs, exceeding the maximum of {_limits.MaxPairScreenPairs}."),
                "symbols");
        }

        DateOnly? asOfDate = PairTradingMcpMapper.ParseOptionalDate(arguments, "asOfDate");
        int formationLookbackDays = PairTradingMcpMapper.ParseIntWithinRange(
            arguments,
            "formationLookbackDays",
            PairTradingDefaults.DefaultFormationLookbackDays,
            PairTradingDefaults.MinEngleGrangerSampleSize,
            PairTradingDefaults.MaxEngleGrangerSampleSize);
        double bhFdrAlpha = PairTradingMcpMapper.ParseBhFdrAlpha(
            arguments,
            "bhFdrAlpha",
            PairTradingDefaults.DefaultBhFdrAlpha);
        bool requireSameSector = PairTradingMcpMapper.ParseOptionalBoolean(arguments, "requireSameSector", defaultValue: true);
        bool strictPriceBasis = PairTradingMcpMapper.ParseOptionalBoolean(arguments, "strictPriceBasis", defaultValue: false);
        string? marketProfileId = PairTradingMcpMapper.ParseOptionalNonEmptyString(arguments, "marketProfileId");
        int maxReturnedPairs = PairTradingMcpMapper.ParseIntWithinRange(
            arguments,
            "maxReturnedPairs",
            _limits.MaxPairScreenReturnedCandidates,
            1,
            _limits.MaxPairScreenReturnedCandidates);
        bool storeResult = PairTradingMcpMapper.ParseOptionalBoolean(arguments, "storeResult", defaultValue: false);
        bool includeFrozenBy = PairTradingMcpMapper.ParseOptionalBoolean(arguments, "includeFrozenByDiagnostics", defaultValue: false);
        int? defaultDecimalPlaces = _compactDefaults ? SeriesOutputOptions.DefaultCompactDecimalPlaces : null;
        int? decimalPlaces = PairTradingMcpMapper.ParseDecimalPlaces(arguments, defaultDecimalPlaces);

        var request = new PairScreenRequest(
            Symbols: symbols,
            AsOfDate: asOfDate,
            FormationLookbackDays: formationLookbackDays,
            BhFdrAlpha: bhFdrAlpha,
            RequireSameSector: requireSameSector,
            StrictPriceBasis: strictPriceBasis,
            MarketProfileId: marketProfileId,
            MaxReturnedPairs: maxReturnedPairs)
        {
            FrozenByDiagnostics = includeFrozenBy ? new(_limits.MaxPairScreenPairs, maxReturnedPairs) : null,
        };

        PairScreenResponse response;
        try
        {
            response = await _gateway.RunPairScreeningAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ToolException)
        {
            throw PairTradingMcpMapper.MapDomainException(ex);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!storeResult)
        {
            return new(FormatResponse(response, decimalPlaces));
        }

        // Inline diagnostics are not retained. The executor alone accepts or refuses publication.
        PairScreenResponse retained = response.FrozenBy is null ? response : response with { FrozenBy = null };
        return new(string.Empty, (format, commitToken) => _resultStore.FormatAndStore(
            retained, handle => format(FormatResponse(response with { ResultHandleId = handle }, decimalPlaces)),
            commitToken));
    }

    private string FormatResponse(PairScreenResponse response, int? decimalPlaces) =>
        ToolJson.Build(writer => PairTradingMcpMapper.WritePairScreenResponse(
            writer, response, _limits.MaxReturnedWarnings, decimalPlaces));
}
