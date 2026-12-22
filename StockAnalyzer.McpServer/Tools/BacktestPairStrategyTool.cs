using System.Text.Json;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// MCP tool <c>sa_backtest_pair_strategy</c>: runs a strictly causal two-leg pair-trading backtest with
/// gross/net separation, lot-rounded sizing, borrow/dividend accounting, and 3x3 cost sensitivity analysis.
/// </summary>
internal sealed class BacktestPairStrategyTool : IMcpTool
{
    public const int MinTradingPeriodDays = 1;
    public const int MaxTradingPeriodDays = 2520;
    public const int MinMaxHoldingTradingDays = 1;
    public const int MaxMaxHoldingTradingDays = 2520;

    private static readonly string[] CapitalBaseModeNames =
    {
        nameof(PairCapitalBaseMode.GrossNotional),
        nameof(PairCapitalBaseMode.SingleLeg),
        nameof(PairCapitalBaseMode.Margin30Percent),
    };

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly McpLimits _limits;
    private readonly bool _compactDefaults;

    public BacktestPairStrategyTool(
        IReadOnlyStockAnalyzerGateway gateway,
        McpLimits limits,
        bool compactDefaults = false)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _compactDefaults = compactDefaults;

        InputSchemaJson = ToolSchema.Object()
            .String("symbolY", "Dependent leg ticker symbol (e.g. 7203-T or AAPL).", required: true)
            .String("symbolX", "Hedge leg ticker, distinct from symbolY.", required: true)
            .String("startDate", $"Inclusive start date ({ToolJson.DateFormat}). Must be on or before endDate when both are set.")
            .String("endDate", $"Inclusive end date ({ToolJson.DateFormat}). Default: latest available common date.")
            .Integer(
                "formationLookbackDays",
                FormattableString.Invariant(
                    $"Formation lookback window in trading days ({PairTradingDefaults.MinEngleGrangerSampleSize}..{PairTradingDefaults.MaxEngleGrangerSampleSize}). Default {PairTradingDefaults.DefaultFormationLookbackDays}."),
                defaultValue: PairTradingDefaults.DefaultFormationLookbackDays,
                minimum: PairTradingDefaults.MinEngleGrangerSampleSize,
                maximum: PairTradingDefaults.MaxEngleGrangerSampleSize)
            .Integer(
                "tradingPeriodDays",
                FormattableString.Invariant(
                    $"Out-of-sample trading period length in trading days ({MinTradingPeriodDays}..{MaxTradingPeriodDays}). Default {PairTradingDefaults.DefaultTradingPeriodDays}."),
                defaultValue: PairTradingDefaults.DefaultTradingPeriodDays,
                minimum: MinTradingPeriodDays,
                maximum: MaxTradingPeriodDays)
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
            .Integer(
                "cooldownTradingDays",
                FormattableString.Invariant(
                    $"Cooldown period after stop-loss or regime break in trading days ({PairTradingDefaults.MinCooldownTradingDays}..{PairTradingDefaults.MaxCooldownTradingDays}). Default {PairTradingDefaults.DefaultCooldownTradingDays}."),
                defaultValue: PairTradingDefaults.DefaultCooldownTradingDays,
                minimum: PairTradingDefaults.MinCooldownTradingDays,
                maximum: PairTradingDefaults.MaxCooldownTradingDays)
            .Integer(
                "maxHoldingTradingDays",
                FormattableString.Invariant(
                    $"Maximum holding duration per trade in trading days ({MinMaxHoldingTradingDays}..{MaxMaxHoldingTradingDays}). Default {PairTradingDefaults.DefaultMaxHoldingTradingDays}."),
                defaultValue: PairTradingDefaults.DefaultMaxHoldingTradingDays,
                minimum: MinMaxHoldingTradingDays,
                maximum: MaxMaxHoldingTradingDays)
            .Number(
                "allocatedGrossCapital",
                FormattableString.Invariant(
                    $"Gross capital for both legs (>0, accounting currency). Default {PairTradingDefaults.DefaultAllocatedGrossCapital}."))
            .String(
                "capitalBaseMode",
                "Capital denominator basis for return and turnover ratios. Default GrossNotional.",
                allowedValues: CapitalBaseModeNames)
            .Number("riskFreeRateAnnualPercent", "Annualized risk-free rate in percent for Sharpe/Sortino calculations. Default 0.")
            .Number("oneWayCostBps", "One-way transaction cost in basis points (>= 0). Default: market profile setting.")
            .Number("annualBorrowRatePercent", "Annualized short-borrow rate in percent (>= 0). Default: market profile setting.")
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
            .Boolean("includeDelayedCloseRobustnessTest", "When true, compute delayed-close execution robustness net return. Default false.")
            .String("marketProfileId", PairTradingMcpMapper.MarketProfileDescription)
            .Boolean("strictPriceBasis", PairTradingMcpMapper.StrictPriceBasisDescription)
            .NestedObject("optimalThreshold", "Bertram (2010) optimal threshold config.", PairTradingMcpMapper.BuildOptimalThresholdSchema(includeApplyFlag: true))
            .Boolean("includeBreakEvenCost", "Emit break-even one-way bps. Default false.")
            .Integer(
                "maxReturnedTrades",
                FormattableString.Invariant(
                    $"Maximum closed trade records returned inline (0..{_limits.MaxPairBacktestTrades}). Default {_limits.MaxPairBacktestTrades}."),
                defaultValue: _limits.MaxPairBacktestTrades,
                minimum: 0,
                maximum: _limits.MaxPairBacktestTrades)
            .Integer(
                SeriesOutputOptions.DecimalPlacesArgument,
                SeriesOutputOptions.DecimalPlacesDescription("output numbers", _compactDefaults),
                minimum: 0,
                maximum: SeriesOutputOptions.MaxDecimalPlaces)
            .Build();
    }

    public string Name => "sa_backtest_pair_strategy";

    public bool IsHeavy => true;

    public string Description =>
        "Run a strictly causal two-leg pair-trading backtest with next-open execution, lot-rounded sizing, gross/net PnL separation, borrow/dividend accounting, and a 3x3 cost sensitivity grid. "
        + ToolJson.DocLink(Name);

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForStartAndEndDate;

    public string CompactUsageHint =>
        "Pass decimalPlaces: 4, maxReturnedTrades: 0, or a shorter date range.";

    public string ExampleArgumentsJson =>
        """{"symbolY":"7203-T","symbolX":"7267-T","formationLookbackDays":252,"tradingPeriodDays":63,"zScoreWindow":20}""";

    public string InputSchemaJson { get; }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string symbolY = PairTradingMcpMapper.ParseRequiredSymbol(arguments, "symbolY");
        string symbolX = PairTradingMcpMapper.ParseRequiredSymbol(arguments, "symbolX");
        PairTradingMcpMapper.EnsureDistinctPairSymbols(symbolY, symbolX, "symbolX");

        DateOnly? startDate = PairTradingMcpMapper.ParseOptionalDate(arguments, "startDate");
        DateOnly? endDate = PairTradingMcpMapper.ParseOptionalDate(arguments, "endDate");
        PairTradingMcpMapper.ValidateDateRange(startDate, endDate);

        int formationLookbackDays = PairTradingMcpMapper.ParseIntWithinRange(
            arguments,
            "formationLookbackDays",
            PairTradingDefaults.DefaultFormationLookbackDays,
            PairTradingDefaults.MinEngleGrangerSampleSize,
            PairTradingDefaults.MaxEngleGrangerSampleSize);
        int tradingPeriodDays = PairTradingMcpMapper.ParseIntWithinRange(
            arguments,
            "tradingPeriodDays",
            PairTradingDefaults.DefaultTradingPeriodDays,
            MinTradingPeriodDays,
            MaxTradingPeriodDays);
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

        int cooldownTradingDays = PairTradingMcpMapper.ParseIntWithinRange(
            arguments,
            "cooldownTradingDays",
            PairTradingDefaults.DefaultCooldownTradingDays,
            PairTradingDefaults.MinCooldownTradingDays,
            PairTradingDefaults.MaxCooldownTradingDays);
        int maxHoldingTradingDays = PairTradingMcpMapper.ParseIntWithinRange(
            arguments,
            "maxHoldingTradingDays",
            PairTradingDefaults.DefaultMaxHoldingTradingDays,
            MinMaxHoldingTradingDays,
            MaxMaxHoldingTradingDays);
        decimal allocatedGrossCapital = PairTradingMcpMapper.ParsePositiveDecimal(
            arguments,
            "allocatedGrossCapital",
            PairTradingDefaults.DefaultAllocatedGrossCapital);
        PairCapitalBaseMode capitalBaseMode = PairTradingMcpMapper.ParseCapitalBaseMode(
            arguments,
            "capitalBaseMode",
            PairCapitalBaseMode.GrossNotional);
        double riskFreeRateAnnualPercent = PairTradingMcpMapper.ParseFiniteDouble(
            arguments,
            "riskFreeRateAnnualPercent",
            0.0);
        double? oneWayCostBps = PairTradingMcpMapper.ParseOptionalNonNegativeDouble(arguments, "oneWayCostBps");
        double? annualBorrowRatePercent = PairTradingMcpMapper.ParseOptionalNonNegativeDouble(arguments, "annualBorrowRatePercent");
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
        bool includeDelayedCloseRobustnessTest = PairTradingMcpMapper.ParseOptionalBoolean(
            arguments,
            "includeDelayedCloseRobustnessTest",
            defaultValue: false);
        string? marketProfileId = PairTradingMcpMapper.ParseOptionalNonEmptyString(arguments, "marketProfileId");
        bool strictPriceBasis = PairTradingMcpMapper.ParseOptionalBoolean(arguments, "strictPriceBasis", defaultValue: false);
        OptimalThresholdOptions? optimalThreshold = PairTradingMcpMapper.ParseOptionalOptimalThreshold(arguments, allowApplyCausally: true);
        bool includeBreakEvenCost = PairTradingMcpMapper.ParseOptionalBoolean(arguments, "includeBreakEvenCost", defaultValue: false);
        int maxReturnedTrades = PairTradingMcpMapper.ParseIntWithinRange(
            arguments,
            "maxReturnedTrades",
            _limits.MaxPairBacktestTrades,
            0,
            _limits.MaxPairBacktestTrades);
        int? defaultDecimalPlaces = _compactDefaults ? SeriesOutputOptions.DefaultCompactDecimalPlaces : null;
        int? decimalPlaces = PairTradingMcpMapper.ParseDecimalPlaces(arguments, defaultDecimalPlaces);

        var request = new PairBacktestRequest(
            SymbolY: symbolY,
            SymbolX: symbolX,
            StartDate: startDate,
            EndDate: endDate,
            FormationLookbackDays: formationLookbackDays,
            TradingPeriodDays: tradingPeriodDays,
            ZScoreWindow: zScoreWindow,
            EntryZ: entryZ,
            ExitZ: exitZ,
            StopZ: stopZ,
            BiasZ: biasZ,
            CooldownTradingDays: cooldownTradingDays,
            MaxHoldingTradingDays: maxHoldingTradingDays,
            AllocatedGrossCapital: allocatedGrossCapital,
            CapitalBaseMode: capitalBaseMode,
            RiskFreeRateAnnualPercent: riskFreeRateAnnualPercent,
            OneWayCostBps: oneWayCostBps,
            AnnualBorrowRatePercent: annualBorrowRatePercent,
            LotSizeYOverride: lotSizeYOverride,
            LotSizeXOverride: lotSizeXOverride,
            IncludeDelayedCloseRobustnessTest: includeDelayedCloseRobustnessTest,
            MarketProfileId: marketProfileId,
            StrictPriceBasis: strictPriceBasis)
        {
            OptimalThreshold = optimalThreshold,
            IncludeBreakEvenCost = includeBreakEvenCost,
        };

        PairBacktestResponse response;
        try
        {
            response = await _gateway.RunPairBacktestAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ToolException)
        {
            throw PairTradingMcpMapper.MapDomainException(ex);
        }

        return ToolJson.Build(writer =>
            PairTradingMcpMapper.WritePairBacktestResponse(
                writer,
                response,
                maxReturnedTrades,
                _limits.MaxReturnedWarnings,
                decimalPlaces));
    }
}
