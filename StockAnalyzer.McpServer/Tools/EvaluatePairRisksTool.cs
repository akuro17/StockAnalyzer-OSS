using System.Text.Json;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// MCP tool <c>sa_evaluate_pair_risks</c>: evaluates pair risk dimensions including market-beta neutrality,
/// lot-rounding tracking error, short-borrow fee estimates, and Data Honesty unacquired/unassessed risk disclosures.
/// </summary>
internal sealed class EvaluatePairRisksTool : IMcpTool
{
    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly McpLimits _limits;
    private readonly bool _compactDefaults;

    public EvaluatePairRisksTool(
        IReadOnlyStockAnalyzerGateway gateway,
        McpLimits limits,
        bool compactDefaults = false)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _compactDefaults = compactDefaults;

        InputSchemaJson = ToolSchema.Object()
            .String("symbolY", "Dependent leg ticker symbol (e.g. 7203.T or AAPL).", required: true)
            .String("symbolX", "Independent/hedge leg ticker symbol; must differ from symbolY.", required: true)
            .String("benchmarkSymbol", "Optional benchmark ticker symbol for market-beta neutrality estimation (e.g. 1306.T or SPY).")
            .String("asOfDate", $"Optional point-in-time cutoff date ({ToolJson.DateFormat}). Default: latest available common date.")
            .Integer(
                "lookbackDays",
                FormattableString.Invariant(
                    $"Lookback window in trading days ({PairTradingDefaults.MinEngleGrangerSampleSize}..{PairTradingDefaults.MaxEngleGrangerSampleSize}). Default {PairTradingDefaults.DefaultFormationLookbackDays}."),
                defaultValue: PairTradingDefaults.DefaultFormationLookbackDays,
                minimum: PairTradingDefaults.MinEngleGrangerSampleSize,
                maximum: PairTradingDefaults.MaxEngleGrangerSampleSize)
            .Number(
                "allocatedGrossCapital",
                FormattableString.Invariant(
                    $"Gross capital allocated across both legs (> 0, accounting currency). Default {PairTradingDefaults.DefaultAllocatedGrossCapital}."))
            .String("marketProfileId", "Optional market profile override (e.g. JPX_TSE, US_EQUITIES).")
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
            .Boolean("strictPriceBasis", "When true, fail if signal and accounting price bases cannot be verified without fallback. Default false.")
            .Integer(
                SeriesOutputOptions.DecimalPlacesArgument,
                SeriesOutputOptions.DecimalPlacesDescription("output numbers", _compactDefaults),
                minimum: 0,
                maximum: SeriesOutputOptions.MaxDecimalPlaces)
            .Build();
    }

    public string Name => "sa_evaluate_pair_risks";

    public bool IsHeavy => false;

    public string Description =>
        "Evaluate market-beta exposure, lot-rounding tracking error, short-borrow fee estimate, and unacquired/unassessed risk disclosures for a two-stock pair. "
        + ToolJson.DocLink(Name);

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForAsOfDate;

    public string CompactUsageHint =>
        "Pass decimalPlaces: 4 or a smaller lookbackDays.";

    public string ExampleArgumentsJson =>
        """{"symbolY":"7203.T","symbolX":"7267.T","benchmarkSymbol":"1306.T","lookbackDays":252}""";

    public string InputSchemaJson { get; }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string symbolY = PairTradingMcpMapper.ParseRequiredSymbol(arguments, "symbolY");
        string symbolX = PairTradingMcpMapper.ParseRequiredSymbol(arguments, "symbolX");
        PairTradingMcpMapper.EnsureDistinctPairSymbols(symbolY, symbolX, "symbolX");

        string? benchmarkSymbol = PairTradingMcpMapper.ParseOptionalSymbol(arguments, "benchmarkSymbol");
        DateOnly? asOfDate = PairTradingMcpMapper.ParseOptionalDate(arguments, "asOfDate");
        int lookbackDays = PairTradingMcpMapper.ParseIntWithinRange(
            arguments,
            "lookbackDays",
            PairTradingDefaults.DefaultFormationLookbackDays,
            PairTradingDefaults.MinEngleGrangerSampleSize,
            PairTradingDefaults.MaxEngleGrangerSampleSize);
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
        int? defaultDecimalPlaces = _compactDefaults ? SeriesOutputOptions.DefaultCompactDecimalPlaces : null;
        int? decimalPlaces = PairTradingMcpMapper.ParseDecimalPlaces(arguments, defaultDecimalPlaces);

        var request = new PairRiskEvaluationRequest(
            SymbolY: symbolY,
            SymbolX: symbolX,
            BenchmarkSymbol: benchmarkSymbol,
            AsOfDate: asOfDate,
            LookbackDays: lookbackDays,
            AllocatedGrossCapital: allocatedGrossCapital,
            MarketProfileId: marketProfileId,
            LotSizeYOverride: lotSizeYOverride,
            LotSizeXOverride: lotSizeXOverride,
            StrictPriceBasis: strictPriceBasis);

        PairRiskEvaluationResponse response;
        try
        {
            response = await _gateway.EvaluatePairRisksAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ToolException)
        {
            throw PairTradingMcpMapper.MapDomainException(ex);
        }

        return ToolJson.Build(writer =>
            PairTradingMcpMapper.WritePairRiskEvaluationResponse(
                writer,
                response,
                _limits.MaxReturnedWarnings,
                decimalPlaces));
    }
}
