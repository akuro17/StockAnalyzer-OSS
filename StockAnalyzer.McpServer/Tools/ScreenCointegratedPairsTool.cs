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
/// I(1) prechecks, bidirectional Engle-Granger cointegration, KPSS stationarity, OU half-life, and BH-FDR control.
/// </summary>
internal sealed class ScreenCointegratedPairsTool : IMcpTool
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
                    $"Benjamini-Hochberg FDR significance level strictly in (0, 1). Default {PairTradingDefaults.DefaultBhFdrAlpha}."))
            .Boolean("requireSameSector", "When true, restrict candidate pairs to matching sector metadata. Default true.")
            .Boolean("strictPriceBasis", "When true, fail if signal and accounting price bases cannot be verified without fallback. Default false.")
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
        "Screen unordered stock pairs across a symbol list using I(1) prechecks, bidirectional Engle-Granger cointegration, KPSS stationarity, OU half-life, and Benjamini-Hochberg FDR control. "
        + ToolJson.DocLink(Name);

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForAsOfDate;

    public string CompactUsageHint =>
        "Pass decimalPlaces: 4, storeResult: true, or a smaller maxReturnedPairs.";

    public string ExampleArgumentsJson =>
        """{"symbols":["7203-T","7267-T","7201-T"],"formationLookbackDays":252,"bhFdrAlpha":0.05}""";

    public string InputSchemaJson { get; }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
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
            MaxReturnedPairs: maxReturnedPairs);

        PairScreenResponse response;
        try
        {
            response = await _gateway.RunPairScreeningAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ToolException)
        {
            throw PairTradingMcpMapper.MapDomainException(ex);
        }

        if (storeResult)
        {
            string handleId = _resultStore.Store(response);
            response = response with { ResultHandleId = handleId };
        }

        return ToolJson.Build(writer =>
            PairTradingMcpMapper.WritePairScreenResponse(
                writer,
                response,
                _limits.MaxReturnedWarnings,
                decimalPlaces));
    }
}
