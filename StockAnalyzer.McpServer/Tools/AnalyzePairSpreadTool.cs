using System.Text.Json;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// MCP tool <c>sa_analyze_pair_spread</c>: runs single-pair statistical diagnostics (unit-root precheck,
/// bidirectional Engle-Granger, KPSS, TLS, Johansen, OU half-life, lagged Z-score, OLS-CUSUM), lot-rounded
/// position sizing, and 9-state FSM evaluation for two distinct ticker symbols.
/// </summary>
internal sealed class AnalyzePairSpreadTool : IMcpTool
{
    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly McpLimits _limits;
    private readonly bool _compactDefaults;

    public AnalyzePairSpreadTool(
        IReadOnlyStockAnalyzerGateway gateway,
        McpLimits limits,
        bool compactDefaults = false)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _compactDefaults = compactDefaults;

        InputSchemaJson = ToolSchema.Object()
            .String("symbolY", "Dependent leg ticker symbol (e.g. 7203.T or AAPL).", required: true)
            .String("symbolX", "Hedge leg ticker, distinct from symbolY.", required: true)
            .String("asOfDate", $"Point-in-time cutoff date ({ToolJson.DateFormat}). Default: latest available common date.")
            .Integer(
                "formationLookbackDays",
                FormattableString.Invariant(
                    $"Formation lookback window in trading days ({PairTradingDefaults.MinEngleGrangerSampleSize}..{PairTradingDefaults.MaxEngleGrangerSampleSize}). Default {PairTradingDefaults.DefaultFormationLookbackDays}."),
                defaultValue: PairTradingDefaults.DefaultFormationLookbackDays,
                minimum: PairTradingDefaults.MinEngleGrangerSampleSize,
                maximum: PairTradingDefaults.MaxEngleGrangerSampleSize)
            .Integer(
                "zScoreWindow",
                FormattableString.Invariant(
                    $"Strictly lagged rolling Z-score window in trading days ({PairTradingDefaults.MinZScoreWindow}..{PairTradingDefaults.MaxZScoreWindow}). Default {PairTradingDefaults.DefaultZScoreWindow}."),
                defaultValue: PairTradingDefaults.DefaultZScoreWindow,
                minimum: PairTradingDefaults.MinZScoreWindow,
                maximum: PairTradingDefaults.MaxZScoreWindow)
            .Number(
                "entryZ",
                FormattableString.Invariant(
                    $"Entry Z threshold (0 <= exitZ < biasZ < entryZ < stopZ). Default {PairTradingDefaults.DefaultEntryZ}."))
            .Number(
                "exitZ",
                FormattableString.Invariant($"Mean-reversion exit Z-score threshold. Default {PairTradingDefaults.DefaultExitZ}."))
            .Number(
                "stopZ",
                FormattableString.Invariant($"Stop-loss Z-score threshold. Default {PairTradingDefaults.DefaultStopZ}."))
            .Number(
                "biasZ",
                FormattableString.Invariant($"Biased-watch Z-score threshold. Default {PairTradingDefaults.DefaultBiasZ}."))
            .Number(
                "allocatedGrossCapital",
                FormattableString.Invariant(
                    $"Gross capital for both legs (>0, accounting currency). Default {PairTradingDefaults.DefaultAllocatedGrossCapital}."))
            .String("marketProfileId", PairTradingMcpMapper.MarketProfileDescription)
            .Integer(
                "lotSizeYOverride",
                FormattableString.Invariant(
                    $"Optional lot-size override for symbolY ({PairTradingMcpMapper.MinLotSizeOverride}..{PairTradingMcpMapper.MaxLotSizeOverride})."),
                minimum: PairTradingMcpMapper.MinLotSizeOverride,
                maximum: PairTradingMcpMapper.MaxLotSizeOverride)
            .Integer(
                "lotSizeXOverride",
                FormattableString.Invariant(
                    $"Optional lot-size override for symbolX ({PairTradingMcpMapper.MinLotSizeOverride}..{PairTradingMcpMapper.MaxLotSizeOverride})."),
                minimum: PairTradingMcpMapper.MinLotSizeOverride,
                maximum: PairTradingMcpMapper.MaxLotSizeOverride)
            .Boolean("strictPriceBasis", PairTradingMcpMapper.StrictPriceBasisDescription)
            .NestedObject("optimalThreshold", "Bertram (2010) optimal threshold config.", PairTradingMcpMapper.BuildOptimalThresholdSchema())
            .Integer(
                SeriesOutputOptions.DecimalPlacesArgument,
                SeriesOutputOptions.DecimalPlacesDescription("output numbers", _compactDefaults),
                minimum: 0,
                maximum: SeriesOutputOptions.MaxDecimalPlaces)
            .Build();
    }

    public string Name => "sa_analyze_pair_spread";

    public bool IsHeavy => false;

    public string Description =>
        "Analyze two distinct stocks as a statistical arbitrage pair: I(1) unit-root prechecks, bidirectional Engle-Granger, KPSS, TLS, Johansen, OU half-life, lagged Z-score, OLS-CUSUM stability, lot-rounded position sizing, and 9-state FSM status. "
        + ToolJson.DocLink(Name);

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForAsOfDate;

    public string CompactUsageHint =>
        "Pass decimalPlaces: 4 or a smaller formationLookbackDays.";

    public string ExampleArgumentsJson =>
        """{"symbolY":"7203.T","symbolX":"7267.T","formationLookbackDays":252,"zScoreWindow":20}""";

    public string InputSchemaJson { get; }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string symbolY = PairTradingMcpMapper.ParseRequiredSymbol(arguments, "symbolY");
        string symbolX = PairTradingMcpMapper.ParseRequiredSymbol(arguments, "symbolX");
        PairTradingMcpMapper.EnsureDistinctPairSymbols(symbolY, symbolX, "symbolX");

        DateOnly? asOfDate = PairTradingMcpMapper.ParseOptionalDate(arguments, "asOfDate");
        int formationLookbackDays = PairTradingMcpMapper.ParseIntWithinRange(
            arguments,
            "formationLookbackDays",
            PairTradingDefaults.DefaultFormationLookbackDays,
            PairTradingDefaults.MinEngleGrangerSampleSize,
            PairTradingDefaults.MaxEngleGrangerSampleSize);
        int zScoreWindow = PairTradingMcpMapper.ParseIntWithinRange(
            arguments,
            "zScoreWindow",
            PairTradingDefaults.DefaultZScoreWindow,
            PairTradingDefaults.MinZScoreWindow,
            PairTradingDefaults.MaxZScoreWindow);
        double entryZ = PairTradingMcpMapper.ParseFiniteDouble(arguments, "entryZ", PairTradingDefaults.DefaultEntryZ);
        double exitZ = PairTradingMcpMapper.ParseFiniteDouble(arguments, "exitZ", PairTradingDefaults.DefaultExitZ);
        double stopZ = PairTradingMcpMapper.ParseFiniteDouble(arguments, "stopZ", PairTradingDefaults.DefaultStopZ);
        double biasZ = PairTradingMcpMapper.ParseFiniteDouble(arguments, "biasZ", PairTradingDefaults.DefaultBiasZ);
        PairTradingMcpMapper.ValidateZThresholds(entryZ, exitZ, stopZ, biasZ);

        decimal allocatedGrossCapital = PairTradingMcpMapper.ParsePositiveDecimal(
            arguments,
            "allocatedGrossCapital",
            PairTradingDefaults.DefaultAllocatedGrossCapital);
        string? marketProfileId = PairTradingMcpMapper.ParseOptionalNonEmptyString(arguments, "marketProfileId");
        int? lotSizeYOverride = PairTradingMcpMapper.ParseOptionalIntWithinRange(
            arguments,
            "lotSizeYOverride",
            PairTradingMcpMapper.MinLotSizeOverride,
            PairTradingMcpMapper.MaxLotSizeOverride);
        int? lotSizeXOverride = PairTradingMcpMapper.ParseOptionalIntWithinRange(
            arguments,
            "lotSizeXOverride",
            PairTradingMcpMapper.MinLotSizeOverride,
            PairTradingMcpMapper.MaxLotSizeOverride);
        bool strictPriceBasis = PairTradingMcpMapper.ParseOptionalBoolean(arguments, "strictPriceBasis", defaultValue: false);
        OptimalThresholdOptions? optimalThreshold = PairTradingMcpMapper.ParseOptionalOptimalThreshold(arguments, allowApplyCausally: false);
        int? defaultDecimalPlaces = _compactDefaults ? SeriesOutputOptions.DefaultCompactDecimalPlaces : null;
        int? decimalPlaces = PairTradingMcpMapper.ParseDecimalPlaces(arguments, defaultDecimalPlaces);

        var request = new PairSpreadAnalysisRequest(
            SymbolY: symbolY,
            SymbolX: symbolX,
            AsOfDate: asOfDate,
            FormationLookbackDays: formationLookbackDays,
            ZScoreWindow: zScoreWindow,
            EntryZ: entryZ,
            ExitZ: exitZ,
            StopZ: stopZ,
            BiasZ: biasZ,
            AllocatedGrossCapital: allocatedGrossCapital,
            MarketProfileId: marketProfileId,
            LotSizeYOverride: lotSizeYOverride,
            LotSizeXOverride: lotSizeXOverride,
            StrictPriceBasis: strictPriceBasis)
        {
            OptimalThreshold = optimalThreshold,
        };

        PairSpreadAnalysisResponse response;
        try
        {
            response = await _gateway.CalculatePairSpreadAnalysisAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ToolException)
        {
            throw PairTradingMcpMapper.MapDomainException(ex);
        }

        return ToolJson.Build(writer =>
            PairTradingMcpMapper.WritePairSpreadAnalysisResponse(
                writer,
                response,
                _limits.MaxReturnedWarnings,
                decimalPlaces));
    }
}
