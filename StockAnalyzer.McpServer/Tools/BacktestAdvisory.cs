using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Configuration;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// Shared advisory diagnostics for MCP backtest and screener tools (<c>SIZING_NOTIONAL_SMALL</c>, <c>SAMPLE_TOO_SMALL</c>,
/// <c>ZERO_FRICTION_ASSUMPTIONS</c>, <c>PRICE_LIMIT_ALWAYS_FILL</c>, <c>PRICE_RETURN_EXCLUDES_DIVIDENDS</c>, and <c>SURVIVORSHIP_BIAS_UNIVERSE</c>).
/// Appends additive warnings/disclosures without altering any Core calculation, metric, or factory default.
/// </summary>
internal static class BacktestAdvisory
{
    public const string SizingNotionalSmallCode = "SIZING_NOTIONAL_SMALL";
    public const string SampleTooSmallCode = "SAMPLE_TOO_SMALL";
    public const string ZeroFrictionAssumptionsCode = "ZERO_FRICTION_ASSUMPTIONS";
    public const string PriceLimitAlwaysFillCode = "PRICE_LIMIT_ALWAYS_FILL";
    public const string PriceReturnExcludesDividendsCode = "PRICE_RETURN_EXCLUDES_DIVIDENDS";
    public const string SurvivorshipBiasUniverseCode = "SURVIVORSHIP_BIAS_UNIVERSE";

    public const string OpenPositionUnresolvedCode = "OPEN_POSITION_UNRESOLVED";

    public static string ForOpenPositionUnresolved(string reason)
        => reason switch
        {
            BacktestOpenPosition.UnmatchedEntryCount => $"{OpenPositionUnresolvedCode}: The run ends with a position in the market, but its fills do not show exactly one unmatched entry fill, so openPosition is omitted; report.totalPnL still includes the position's mark-to-market.",
            BacktestOpenPosition.EntrySideMarketValueMismatch => $"{OpenPositionUnresolvedCode}: The run ends with a position in the market, but the side of the final entry fill does not match the sign of the final market value, so openPosition is omitted; report.totalPnL still includes the position's mark-to-market.",
            _ => throw new ArgumentOutOfRangeException(nameof(reason)),
        };

    public const string LowTradeCountCode = "LOW_TRADE_COUNT";
    public const string StopLossNeverExitedCode = "STOP_LOSS_NEVER_EXITED";
    public const string OpenPositionAtEndCode = "OPEN_POSITION_AT_END";
    public const string ProfitFactorInfiniteCode = "PROFIT_FACTOR_INFINITE";

    /// <summary>True for 1 up to <c>minTrades - 1</c> closed trades: 0 trades is "nothing happened", not "too few to judge".</summary>
    private static bool IsLowTradeCount(int trades, McpLimits limits) => trades >= 1 && trades < limits.BacktestMinTradesForConfidence;

    private const string LowTradeCountConsequence = "profitFactor, winRate and the ratio metrics are statistically unreliable";

    /// <summary>Single run: fires for 1 up to <c>BacktestMinTradesForConfidence - 1</c> closed trades.</summary>
    public static string? ForSingleTradeCount(int totalTrades, McpLimits limits)
        => IsLowTradeCount(totalTrades, limits)
            ? FormattableString.Invariant($"{LowTradeCountCode}: Only {totalTrades} closed trade(s); {LowTradeCountConsequence} below {limits.BacktestMinTradesForConfidence} trades.")
            : null;

    /// <summary>
    /// Single run: fires when the report's profit factor has status <see cref="MetricStatus.PositiveInfinity"/>, that is when there is at least one closed trade,
    /// the gross profit is above 0 and the gross loss is 0. 0 closed trades (InsufficientData), all-breakeven trades (Undefined) and a missing report give null.
    /// States the observed fact only. Separate from the sweep helper <c>BacktestSweep.PositiveInfinityWarning</c>, which needs an objective and talks about ranking.
    /// </summary>
    public static string? ForSingleProfitFactorInfinite(BacktestReport? report)
        => report is { ProfitFactor.Status: MetricStatus.PositiveInfinity }
            ? FormattableString.Invariant($"{ProfitFactorInfiniteCode}: profitFactor is infinite (value null, status PositiveInfinity) because the gross loss of the {report.TotalTrades} closed trade(s) is 0; the ratio has no size, so read winRate, expectedPayoff and the trade list.")
            : null;

    /// <summary>
    /// Optimisation: the subject is the best (rank 1) combination only, never the other combinations; its in-sample trade count and, when an out-of-sample run
    /// exists, that run's trade count. One message at most, fired when either count is low.
    /// </summary>
    public static string? ForOptimizeTradeCount(int bestInSampleTrades, int? bestOutOfSampleTrades, McpLimits limits)
    {
        bool inSampleLow = IsLowTradeCount(bestInSampleTrades, limits);
        bool outOfSampleLow = bestOutOfSampleTrades is { } oos && IsLowTradeCount(oos, limits);
        if (!inSampleLow && !outOfSampleLow)
        {
            return null;
        }

        string counts = bestOutOfSampleTrades is { } outOfSample
            ? FormattableString.Invariant($"{bestInSampleTrades} closed trade(s) in-sample and {outOfSample} out-of-sample")
            : FormattableString.Invariant($"{bestInSampleTrades} closed trade(s) in-sample");
        return FormattableString.Invariant($"{LowTradeCountCode}: The best combination made only {counts}; {LowTradeCountConsequence} below {limits.BacktestMinTradesForConfidence} trades.");
    }

    /// <summary>
    /// Walk-forward: the subject is the aggregate out-of-sample closed trades (the sum over the windows that have an out-of-sample run); one message at most,
    /// with every window's count in it (a call has at most <c>MaxWalkForwardWindows</c> windows, so the list is bounded by that limit). A sum of 0 does not fire.
    /// </summary>
    public static string? ForWalkForwardTradeCount(IReadOnlyList<int> outOfSampleTradesPerWindow, McpLimits limits)
    {
        int sum = 0;
        for (int i = 0; i < outOfSampleTradesPerWindow.Count; i++)
        {
            sum += outOfSampleTradesPerWindow[i];
        }

        if (!IsLowTradeCount(sum, limits))
        {
            return null;
        }

        string listed = string.Join(",", outOfSampleTradesPerWindow.Select(count => count.ToString(CultureInfo.InvariantCulture)));
        return FormattableString.Invariant($"{LowTradeCountCode}: The out-of-sample parts of all windows made only {sum} closed trade(s) in total (windows n=[{listed}]); {LowTradeCountConsequence} below {limits.BacktestMinTradesForConfidence} trades.");
    }

    /// <summary>
    /// Fires when a stop-loss is set together with at least one other stop (ATR stop or trailing stop), the run closed at least one trade and none of them
    /// exited as a stop-loss. States the observed fact only: another stop may have exited first, or the stop-loss level was never reached.
    /// </summary>
    public static string? ForStopLossNeverExited(BacktestRiskManagementSettings? risk, IReadOnlyList<BacktestTrade> trades)
    {
        if (risk?.StopLossPercent is null || trades.Count < 1)
        {
            return null;
        }

        var otherStops = new List<string>(2);
        if (risk.DynamicExits?.AtrStop is not null)
        {
            otherStops.Add(BacktestExitReasons.AtrStop);
        }

        if (risk.DynamicExits?.TrailingStop is not null)
        {
            otherStops.Add(BacktestExitReasons.TrailingStop);
        }

        if (otherStops.Count == 0)
        {
            return null;
        }

        for (int i = 0; i < trades.Count; i++)
        {
            if (string.Equals(trades[i].ExitReason, BacktestExitReasons.StopLoss, StringComparison.Ordinal))
            {
                return null;
            }
        }

        return FormattableString.Invariant($"{StopLossNeverExitedCode}: stopLossRatio was set but 0 of {trades.Count} exits were {BacktestExitReasons.StopLoss}; other stops also set: {string.Join(", ", otherStops)}. This states an observed fact only (another stop exited first, or the stop-loss level was never reached); it does not mean the stop-loss parameter is dead.");
    }

    /// <summary>Sweeps: <paramref name="openCount"/> of <paramref name="total"/> runs of the given kind ended with a position still open (their mark-to-market is inside the return, the open trade is not in the trade count).</summary>
    public static string? ForSweepOpenPositionAtEnd(int openCount, int total, string runKind)
        => openCount < 1
            ? null
            : FormattableString.Invariant($"{OpenPositionAtEndCode}: {openCount} of {total} {runKind} ended with an open position; its mark-to-market is inside the reported return while the closed-trade count excludes it.");

    public static string? ForZeroFriction(BacktestConfiguration configuration)
    {
        if (configuration.CommissionFlat != 0m || configuration.CommissionPerUnit != 0m || configuration.SlippageRatio != 0m)
        {
            return null;
        }

        return $"{ZeroFrictionAssumptionsCode}: Backtest uses zero commission and zero slippage (commissionFlat=0, commissionPerUnit=0, slippageRatio=0); reported returns may overstate live net performance unless explicit transaction costs are specified.";
    }

    public static string? ForSweepZeroFriction(IReadOnlyList<BoundBacktestSettings> combinations)
    {
        for (int i = 0; i < combinations.Count; i++)
        {
            if (ForZeroFriction(combinations[i].Configuration) is { } warning)
            {
                return warning;
            }
        }

        return null;
    }

    public static string? ForPriceLimitAlwaysFill(BacktestConfiguration configuration)
    {
        if (configuration.PriceLimitFillMode != PriceLimitFillMode.AlwaysFill)
        {
            return null;
        }

        return $"{PriceLimitAlwaysFillCode}: PriceLimitFillMode is AlwaysFill; simulated orders still fill at bar prices even when a bar is locked at an exchange price limit (use RejectIfAtLimitPrice for limit-bar fill rejection).";
    }

    public static string? ForSweepPriceLimitAlwaysFill(IReadOnlyList<BoundBacktestSettings> combinations)
    {
        for (int i = 0; i < combinations.Count; i++)
        {
            if (ForPriceLimitAlwaysFill(combinations[i].Configuration) is { } warning)
            {
                return warning;
            }
        }

        return null;
    }

    public static string ForPriceReturnExcludesDividends()
        => $"{PriceReturnExcludesDividendsCode}: Backtest evaluates split-adjusted price return excluding cash dividends (total return may differ for dividend-paying equities).";

    public static string ForSurvivorshipUniverse()
        => $"{SurvivorshipBiasUniverseCode}: Evaluation uses only symbols present in the local Parquet dataset; delisted symbols removed from disk are excluded (survivorship bias).";

    public static void AppendBacktestAdvisories(IList<string> target, BacktestConfiguration configuration)
    {
        if (ForZeroFriction(configuration) is { } zeroFriction)
        {
            target.Add(zeroFriction);
        }

        if (ForPriceLimitAlwaysFill(configuration) is { } alwaysFill)
        {
            target.Add(alwaysFill);
        }

        target.Add(ForPriceReturnExcludesDividends());
        target.Add(ForSurvivorshipUniverse());
    }

    public static void AppendSweepAdvisories(IList<string> target, IReadOnlyList<BoundBacktestSettings> combinations)
    {
        if (ForSweepZeroFriction(combinations) is { } zeroFriction)
        {
            target.Add(zeroFriction);
        }

        if (ForSweepPriceLimitAlwaysFill(combinations) is { } alwaysFill)
        {
            target.Add(alwaysFill);
        }

        target.Add(ForPriceReturnExcludesDividends());
        target.Add(ForSurvivorshipUniverse());
    }

    public static bool HasExplicitSizingParameter(JsonElement arguments)
        => arguments.ValueKind == JsonValueKind.Object
           && arguments.TryGetProperty(BacktestSettingsBinder.AccountArgument, out JsonElement account)
           && HasExplicitSizingParameter((JsonElement?)account);

    public static bool HasExplicitSizingParameter(JsonElement? accountElement)
        => accountElement is { ValueKind: JsonValueKind.Object } account
           && account.TryGetProperty("sizingParameter", out _);

    public static decimal? HighestCloseInRange(IReadOnlyList<CandleData> stored, DateOnly start, DateOnly end)
    {
        decimal maxClose = 0m;
        bool found = false;
        for (int i = 0; i < stored.Count; i++)
        {
            DateOnly day = DateOnly.FromDateTime(stored[i].Timestamp);
            if (day < start || day > end)
            {
                continue;
            }

            decimal close = stored[i].Close;
            if (!found || close > maxClose)
            {
                maxClose = close;
                found = true;
            }
        }

        return found && maxClose > 0m ? maxClose : null;
    }

    public static decimal? HighestCloseInRanges(IReadOnlyList<CandleData> stored, IReadOnlyList<(DateOnly Start, DateOnly End)> ranges)
    {
        decimal maxClose = 0m;
        bool found = false;
        for (int i = 0; i < stored.Count; i++)
        {
            DateOnly day = DateOnly.FromDateTime(stored[i].Timestamp);
            bool inside = false;
            for (int r = 0; r < ranges.Count; r++)
            {
                if (day >= ranges[r].Start && day <= ranges[r].End)
                {
                    inside = true;
                    break;
                }
            }

            if (!inside)
            {
                continue;
            }

            decimal close = stored[i].Close;
            if (!found || close > maxClose)
            {
                maxClose = close;
                found = true;
            }
        }

        return found && maxClose > 0m ? maxClose : null;
    }

    public static string? ForSingleSizing(
        BacktestConfiguration configuration,
        decimal? highestClose,
        int totalTrades,
        bool sizingParameterExplicit,
        McpLimits limits)
    {
        if (configuration.SizingModel != PositionSizingModel.FixedQuantity
            || totalTrades < 1
            || configuration.InitialCapital <= 0m
            || highestClose is not { } maxClose
            || maxClose <= 0m
            || configuration.SizingParameter < 0m)
        {
            return null;
        }

        if (configuration.SizingParameter > 0m && maxClose > decimal.MaxValue / configuration.SizingParameter)
        {
            return null;
        }

        decimal ratio = configuration.SizingParameter * maxClose / configuration.InitialCapital;
        return FormatSizingWarningIfSmall(ratio, configuration.SizingParameter, sizingParameterExplicit, limits);
    }

    public static string? ForPortfolioSizing(
        BacktestConfiguration configuration,
        IReadOnlyList<decimal> sleeveHighestCloses,
        int pooledTrades,
        bool sizingParameterExplicit,
        McpLimits limits)
    {
        if (configuration.SizingModel != PositionSizingModel.FixedQuantity
            || pooledTrades < 1
            || configuration.InitialCapital <= 0m
            || sleeveHighestCloses.Count == 0
            || configuration.SizingParameter < 0m)
        {
            return null;
        }

        decimal notionalSum = 0m;
        for (int i = 0; i < sleeveHighestCloses.Count; i++)
        {
            decimal close = sleeveHighestCloses[i];
            if (close <= 0m)
            {
                continue;
            }

            if (configuration.SizingParameter > 0m && close > decimal.MaxValue / configuration.SizingParameter)
            {
                return null;
            }

            decimal term = configuration.SizingParameter * close;
            if (notionalSum > decimal.MaxValue - term)
            {
                return null;
            }

            notionalSum += term;
        }

        if (notionalSum <= 0m)
        {
            return null;
        }

        decimal ratio = notionalSum / configuration.InitialCapital;
        return FormatSizingWarningIfSmall(ratio, configuration.SizingParameter, sizingParameterExplicit, limits);
    }

    public static string? ForSweepSizing(
        IReadOnlyList<BoundBacktestSettings> combinations,
        decimal? highestClose,
        bool hasAnyTrade,
        bool sizingParameterExplicit,
        McpLimits limits)
    {
        if (!hasAnyTrade || highestClose is not { } maxClose || maxClose <= 0m)
        {
            return null;
        }

        decimal? maxRatio = null;
        decimal maxRatioSizing = 0m;
        for (int i = 0; i < combinations.Count; i++)
        {
            BacktestConfiguration cfg = combinations[i].Configuration;
            if (cfg.SizingModel != PositionSizingModel.FixedQuantity
                || cfg.InitialCapital <= 0m
                || cfg.SizingParameter < 0m)
            {
                continue;
            }

            if (cfg.SizingParameter > 0m && maxClose > decimal.MaxValue / cfg.SizingParameter)
            {
                return null;
            }

            decimal ratio = cfg.SizingParameter * maxClose / cfg.InitialCapital;
            if (maxRatio is null || ratio > maxRatio.Value)
            {
                maxRatio = ratio;
                maxRatioSizing = cfg.SizingParameter;
            }
        }

        if (maxRatio is null)
        {
            return null;
        }

        return FormatSizingWarningIfSmall(maxRatio.Value, maxRatioSizing, sizingParameterExplicit, limits);
    }

    public static string? ForSingleSampleSize(int evaluatedBarCount, McpLimits limits)
    {
        if (evaluatedBarCount <= 0 || evaluatedBarCount >= limits.BacktestMinBarsForRatioMetrics)
        {
            return null;
        }

        return FormattableString.Invariant(
            $"{SampleTooSmallCode}: Only {evaluatedBarCount} evaluated bar(s) were tested; ratio metrics and bootstrap intervals require at least {limits.BacktestMinBarsForRatioMetrics} evaluated bars.");
    }

    public static string? ForPortfolioSampleSize(
        IReadOnlyList<(string Symbol, int SampleCount)> succeededSleeveSamples,
        McpLimits limits)
    {
        if (succeededSleeveSamples.Count == 0)
        {
            return null;
        }

        int minCount = int.MaxValue;
        string minSymbol = string.Empty;
        for (int i = 0; i < succeededSleeveSamples.Count; i++)
        {
            (string symbol, int count) = succeededSleeveSamples[i];
            if (count > 0 && count < minCount)
            {
                minCount = count;
                minSymbol = symbol;
            }
        }

        if (minCount == int.MaxValue || minCount >= limits.BacktestMinBarsForRatioMetrics)
        {
            return null;
        }

        return FormattableString.Invariant(
            $"{SampleTooSmallCode}: Smallest sleeve {minSymbol} evaluated only {minCount} bar(s); ratio metrics and bootstrap intervals require at least {limits.BacktestMinBarsForRatioMetrics} evaluated bars.");
    }

    public static string? ForOptimizeSampleSize(
        IReadOnlyList<SweepRun> inSample,
        IReadOnlyList<SweepRun> outOfSample,
        McpLimits limits)
    {
        int minCount = int.MaxValue;
        for (int i = 0; i < inSample.Count; i++)
        {
            SweepRun run = inSample[i];
            if (!run.NoEvaluatedBars && run.SampleCount > 0 && run.SampleCount < minCount)
            {
                minCount = run.SampleCount;
            }
        }

        for (int i = 0; i < outOfSample.Count; i++)
        {
            SweepRun run = outOfSample[i];
            if (!run.NoEvaluatedBars && run.SampleCount > 0 && run.SampleCount < minCount)
            {
                minCount = run.SampleCount;
            }
        }

        if (minCount == int.MaxValue || minCount >= limits.BacktestMinBarsForRatioMetrics)
        {
            return null;
        }

        return FormattableString.Invariant(
            $"{SampleTooSmallCode}: Only {minCount} evaluated bar(s) were tested; ratio metrics and bootstrap intervals require at least {limits.BacktestMinBarsForRatioMetrics} evaluated bars.");
    }

    public static string? ForWalkForwardSampleSize(
        IReadOnlyList<(int WindowIndex, int? InSampleCount, int? OutOfSampleCount)> evaluatedWindows,
        McpLimits limits)
    {
        int minCount = int.MaxValue;
        int minWindowIndex = 0;
        string minPart = string.Empty;

        for (int i = 0; i < evaluatedWindows.Count; i++)
        {
            (int windowIndex, int? inSampleCount, int? outOfSampleCount) = evaluatedWindows[i];
            if (inSampleCount is { } ins && ins > 0 && ins < minCount)
            {
                minCount = ins;
                minWindowIndex = windowIndex;
                minPart = "in-sample";
            }

            if (outOfSampleCount is { } oos && oos > 0 && oos < minCount)
            {
                minCount = oos;
                minWindowIndex = windowIndex;
                minPart = "out-of-sample";
            }
        }

        if (minCount == int.MaxValue || minCount >= limits.BacktestMinBarsForRatioMetrics)
        {
            return null;
        }

        return FormattableString.Invariant(
            $"{SampleTooSmallCode}: Window {minWindowIndex} ({minPart}) evaluated only {minCount} bar(s); ratio metrics and bootstrap intervals require at least {limits.BacktestMinBarsForRatioMetrics} evaluated bars.");
    }

    private static string? FormatSizingWarningIfSmall(
        decimal ratio,
        decimal sizingParameter,
        bool sizingParameterExplicit,
        McpLimits limits)
    {
        if (ratio >= limits.BacktestSizingWarnRatio)
        {
            return null;
        }

        string pct = (ratio * 100m).ToString("0.####", CultureInfo.InvariantCulture);
        if (!sizingParameterExplicit)
        {
            return $"{SizingNotionalSmallCode}: The default fixed size of 1 share was used, so the largest possible position is only {pct}% of the initial capital; state a ratio sizing (sizingModel PercentOfEquity) explicitly for meaningful return and risk metrics.";
        }

        string quantityText = sizingParameter.ToString("0.####", CultureInfo.InvariantCulture);
        return $"{SizingNotionalSmallCode}: The fixed size of {quantityText} share(s) makes the largest possible position only {pct}% of the initial capital; state a ratio sizing (sizingModel PercentOfEquity) explicitly for meaningful return and risk metrics.";
    }
}
