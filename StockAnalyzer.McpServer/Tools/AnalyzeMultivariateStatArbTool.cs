#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// MCP tool <c>sa_analyze_multivariate_stat_arb</c>: runs Phase 2B multivariate statistical arbitrage
/// (Johansen, PCA eigenportfolios, ETF factor residual regression) or post-hoc multi-pair portfolio netting diagnostics.
/// </summary>
internal sealed class AnalyzeMultivariateStatArbTool : IMcpTool
{
    private static readonly string[] ModeNames = Enum.GetNames<MultivariateStatArbMode>();
    private static readonly string[] PcaModeNames = Enum.GetNames<PcaMatrixMode>();

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly McpLimits _limits;
    private readonly bool _compactDefaults;

    public AnalyzeMultivariateStatArbTool(
        IReadOnlyStockAnalyzerGateway gateway,
        McpLimits limits,
        bool compactDefaults = false)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _compactDefaults = compactDefaults;

        int maxPcaTop = Math.Min(3, _limits.MaxPairScreenSymbols);
        string baseSchema = ToolSchema.Object()
            .String("mode", "Mode.", required: true, allowedValues: ModeNames)
            .StringArray("symbols", "Tickers.")
            .StringArray("factorSymbols", "Factors (1..5).")
            .String("startDate", "Start.")
            .String("endDate", "End.")
            .Integer(
                "lookbackDays",
                "Bars.",
                defaultValue: PairTradingDefaults.DefaultFormationLookbackDays,
                minimum: 1,
                maximum: PairTradingDefaults.MaxEngleGrangerSampleSize)
            .Integer("johansenDetOrder", "Det (-1..1).", defaultValue: 0, minimum: -1, maximum: 1)
            .Integer(
                "johansenArDiffLags",
                "Lags (1..10).",
                defaultValue: PairTradingDefaults.DefaultJohansenArDiffLags,
                minimum: PairTradingDefaults.MinJohansenArDiffLags,
                maximum: PairTradingDefaults.MaxJohansenArDiffLags)
            .String("pcaMode", "PCA matrix.", allowedValues: PcaModeNames)
            .Integer(
                "pcaTopComponents",
                "PCA K.",
                defaultValue: maxPcaTop,
                minimum: 1,
                maximum: _limits.MaxPairScreenSymbols)
            .Number("marginRateRatio", "Margin (0..1].")
            .Number("annualBorrowRatePercent", "Borrow %.")
            .Number("oneWayCostBps", "Cost bps.")
            .String("marketProfileId", PairTradingMcpMapper.MarketProfileDescription)
            .Boolean("strictPriceBasis", PairTradingMcpMapper.StrictPriceBasisDescription)
            .Integer(
                "zScoreWindow",
                "Z win.",
                defaultValue: PairTradingDefaults.DefaultZScoreWindow,
                minimum: PairTradingDefaults.MinZScoreWindow,
                maximum: PairTradingDefaults.MaxZScoreWindow)
            .Number("entryZ", "Entry Z.")
            .Number("exitZ", "Exit Z.")
            .Number("stopZ", "Stop Z.")
            .Number("biasZ", "Bias Z.")
            .Integer(
                "cooldownTradingDays",
                "Cooldown.",
                defaultValue: PairTradingDefaults.DefaultCooldownTradingDays,
                minimum: PairTradingDefaults.MinCooldownTradingDays,
                maximum: PairTradingDefaults.MaxCooldownTradingDays)
            .Integer(
                "maxHoldingTradingDays",
                "Max hold.",
                defaultValue: PairTradingDefaults.DefaultMaxHoldingTradingDays,
                minimum: 1,
                maximum: 2520)
            .Integer(
                "maxSpreadSeriesBars",
                "Tail bars.",
                defaultValue: _limits.DefaultPairSpreadSeriesBars,
                minimum: 1,
                maximum: _limits.MaxPairSpreadSeriesBars)
            .Integer(
                SeriesOutputOptions.DecimalPlacesArgument,
                SeriesOutputOptions.DecimalPlacesDescription("numbers", _compactDefaults),
                minimum: 0,
                maximum: SeriesOutputOptions.MaxDecimalPlaces)
            .Build();

        int maxNettingPairs = _limits.MaxPairNettingPairs;
        InputSchemaJson = PairTradingMcpMapper.AppendNestedObjectSchemas(
            baseSchema,
            props =>
            {
                props["nettingPairs"] = PairTradingMcpMapper.BuildNettingPairsSchema(maxNettingPairs);
                props["hedgeModel"] = PairTradingMcpMapper.BuildHedgeModelSchema();
                props["spreadModel"] = PairTradingMcpMapper.BuildSpreadModelSchema();
                props["marketConventions"] = PairTradingMcpMapper.BuildMarketConventionsSchema();
            });
    }

    public string Name => "sa_analyze_multivariate_stat_arb";

    public bool IsHeavy => true;

    public string Description =>
        "Run multivariate stat-arb (Johansen, PCA eigenportfolios, ETF factor residuals) or post-hoc multi-pair portfolio netting. "
        + ToolJson.DocLink(Name);

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForStartAndEndDate;

    public string CompactUsageHint =>
        "Pass mode (Johansen|PcaEigenportfolio|FactorResidualRegression|PortfolioNetting) with symbols, factorSymbols, or nettingPairs.";

    public string ExampleArgumentsJson =>
        """{"mode":"Johansen","symbols":["7203-T","7267-T","7201-T"],"lookbackDays":252}""";

    public string InputSchemaJson { get; }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        MultivariateStatArbRequest request = PairTradingMcpMapper.ParseMultivariateStatArbRequest(arguments, _limits);

        int maxSpreadSeriesBars = PairTradingMcpMapper.ParseBoundedPositiveLimit(
            arguments,
            "maxSpreadSeriesBars",
            _limits.DefaultPairSpreadSeriesBars,
            1,
            _limits.MaxPairSpreadSeriesBars);

        int? defaultDecimalPlaces = _compactDefaults ? SeriesOutputOptions.DefaultCompactDecimalPlaces : null;
        int? decimalPlaces = PairTradingMcpMapper.ParseDecimalPlaces(arguments, defaultDecimalPlaces);

        MultivariateStatArbResponse response;
        try
        {
            response = await _gateway
                .RunMultivariateStatArbAsync(request, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not ToolException and not OperationCanceledException)
        {
            throw PairTradingMcpMapper.MapDomainException(ex);
        }

        return ToolJson.Build(writer => PairTradingMcpMapper.WriteMultivariateStatArbResponse(
            writer,
            response,
            request.MarginRateRatio,
            maxSpreadSeriesBars,
            _limits.MaxReturnedWarnings,
            decimalPlaces));
    }
}
