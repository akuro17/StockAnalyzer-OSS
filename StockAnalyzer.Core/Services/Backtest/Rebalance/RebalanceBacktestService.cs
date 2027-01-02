using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Services.Screener;

namespace StockAnalyzer.Core.Services.Backtest.Rebalance;

/// <summary>
/// Periodic rebalance backtest engine (Spec §10): loads universe daily bars, metadata, facts, and corporate-action history
/// once per run, filters via <see cref="IScreenerService.ScreenOnBarsAsync"/>, ranks via competition sum-of-ranks, executes
/// sells-before-buys with explicit <c>[U-20]</c> delisting vs suspension accounting, and reuses existing reporting calculators.
/// </summary>
public sealed class RebalanceBacktestService : IRebalanceBacktestService
{
    private const int AnnualTradingPeriodsD1 = 252;
    private const int ExecutionWindowCalendarDays = 10;
    private const int StaleCandidateCalendarDays = 10;
    private const int MinMonth = 1;
    private const int MaxMonth = 12;

    private readonly IDataService _dataService;
    private readonly IScreenerService _screenerService;
    private readonly IReadOnlyMarketDataSource? _metadataSource;
    private readonly IReadOnlyFundamentalsSource? _fundamentalsSource;
    private readonly ISplitDividendSource? _splitDividendSource;
    private readonly TimeProvider? _timeProvider;
    private readonly IOhlcQuarantineStore? _quarantineStore;

    public RebalanceBacktestService(
        IDataService dataService,
        IScreenerService screenerService,
        IReadOnlyMarketDataSource? metadataSource = null,
        IReadOnlyFundamentalsSource? fundamentalsSource = null,
        ISplitDividendSource? splitDividendSource = null,
        TimeProvider? timeProvider = null,
        IOhlcQuarantineStore? quarantineStore = null)
    {
        _dataService = dataService ?? throw new ArgumentNullException(nameof(dataService));
        _screenerService = screenerService ?? throw new ArgumentNullException(nameof(screenerService));
        _metadataSource = metadataSource;
        _fundamentalsSource = fundamentalsSource;
        _splitDividendSource = splitDividendSource;
        _timeProvider = timeProvider;
        _quarantineStore = quarantineStore;
    }

    public async Task<RebalanceBacktestResult> RunAsync(
        RebalanceBacktestRequest request,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        List<string> universe = ValidateAndCanonicalize(request, out IReadOnlyList<FiledLookupKey> filedRankKeys);

        // 1. Preload bars, metadata, facts, and corporate-action history once per symbol.
        LoadedUniverseData loaded = await LoadUniverseAsync(universe, request.Filter, filedRankKeys, request.EndDate, cancellationToken).ConfigureAwait(false);
        ValidateUniformCurrency(loaded.MetadataBySymbol);

        DateOnly[] tradingCalendar = RebalanceCalendar.BuildTradingCalendar(loaded.BarsBySymbol.Values, request.StartDate, request.EndDate);
        List<DateOnly> evaluationDates = RebalanceCalendar.ComputeEvaluationDates(tradingCalendar, request.Frequency, request.Month);
        if (evaluationDates.Count == 0)
        {
            throw new RebalanceInsufficientDataException(
                $"No rebalance evaluation date exists within [{request.StartDate:yyyy-MM-dd}, {request.EndDate:yyyy-MM-dd}] for frequency {request.Frequency}.");
        }

        if (evaluationDates.Count > request.MaxEvaluationDates)
        {
            throw new RebalanceEvaluationDatesExceededException(evaluationDates.Count, request.MaxEvaluationDates);
        }

        IScreenerService runScreener = CreateRunScreener(loaded, universe);
        var extractor = ScreenerValueExtractor.Default;
        var sizingConfig = new BacktestConfiguration
        {
            InitialCapital = request.Account.InitialCapital,
            CommissionFlat = request.Account.CommissionFlat,
            CommissionPerUnit = request.Account.CommissionPerUnit,
            SlippageRatio = request.Account.SlippageRatio,
            InitialMarginRatio = 1m,
            SizingModel = PositionSizingModel.PercentOfEquity,
            SizingParameter = 1m / request.Holdings
        };
        decimal defaultWeight = 1m / request.Holdings;

        var symbolIndexByName = new Dictionary<string, int>(universe.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < universe.Count; i++)
        {
            symbolIndexByName[universe[i]] = i;
        }

        decimal cash = request.Account.InitialCapital;
        var holdings = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var ledgerDeltas = new List<LedgerDelta>();
        var rebalanceRows = new List<RebalanceEventSummary>(Math.Min(evaluationDates.Count, request.MaxReturnedRebalances));
        int remainingPolicyEntries = request.MaxReturnedPolicyEntries;
        bool hasDelistedOrStale = false;
        // Keep drafts only for returned evaluations, keyed by their actual last market date in the execution window.
        var disclosures = request.IncludePolicyDetails && request.MaxReturnedRebalances > 0
            ? new Dictionary<DateOnly, List<(int Row, PolicyEvidence Evidence)>>() : null;

        // 2. Run periodic rebalance decisions chronologically.
        for (int evalIdx = 0; evalIdx < evaluationDates.Count; evalIdx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateOnly evalDate = evaluationDates[evalIdx];
            progress?.Report((int)((evalIdx * 100L) / evaluationDates.Count));

            DateOnly recentCutoffExclusive = evalDate.AddDays(-StaleCandidateCalendarDays);
            DateOnly executionCutoffInclusive = MinDate(evalDate.AddDays(ExecutionWindowCalendarDays), request.EndDate);

            // Step 5: portfolio equity as of E.
            bool disclose = disclosures is not null && evalIdx < request.MaxReturnedRebalances;
            var beforePositions = disclose ? new List<RebalanceHeldPosition>(holdings.Count) : null;
            decimal beforeMarketValue = 0m;
            decimal equityAtE = cash;
            foreach ((string heldSymbol, decimal heldQty) in holdings)
            {
                if (heldQty <= 0m)
                {
                    continue;
                }

                var bars = loaded.BarsBySymbol[heldSymbol];
                int at = RebalanceCalendar.FindLastBarIndexOnOrBefore(bars, evalDate);
                decimal closeAtE = at < 0 ? 0m : bars[at].Close;
                decimal value = checked(heldQty * closeAtE);
                equityAtE = checked(equityAtE + value);
                if (beforePositions is not null)
                {
                    // An actual holding necessarily has a previously observed market bar.
                    beforePositions.Add(new(heldSymbol, heldQty, DateOnly.FromDateTime(bars[at].Timestamp), closeAtE, value));
                    beforeMarketValue = checked(beforeMarketValue + value);
                }
            }

            // Step 2: candidates with a bar in (E - 10d, E] + as-of screener filter.
            var candidates = new List<string>(universe.Count);
            foreach (string symbol in universe)
            {
                IReadOnlyList<CandleData> bars = loaded.BarsBySymbol[symbol];
                int lastIdx = RebalanceCalendar.FindLastBarIndexOnOrBefore(bars, evalDate);
                if (lastIdx >= 0 && DateOnly.FromDateTime(bars[lastIdx].Timestamp) > recentCutoffExclusive)
                {
                    candidates.Add(symbol);
                }
            }

            int noRecentBarCount = universe.Count - candidates.Count;
            IReadOnlyList<string> filtered;
            if (request.Filter is not null && candidates.Count > 0)
            {
                ScreenerBarsResult screenResult = await runScreener.ScreenOnBarsAsync(
                    candidates,
                    request.Filter,
                    TimeFrame.D1,
                    new ScreenerBarSelection(evalDate, CompleteBarsOnly: true),
                    NoOpProgress.Instance,
                    cancellationToken).ConfigureAwait(false);
                filtered = screenResult.Matched;
            }
            else
            {
                filtered = candidates;
            }

            int filteredOutCount = candidates.Count - filtered.Count;

            // Step 3: compute filed context (if rankBy references filed columns) & rank filtered candidates.
            IScreenerEvaluationContext? rankContext = null;
            if (filedRankKeys.Count > 0 && filtered.Count > 0)
            {
                rankContext = await ScreenerFiledInspector.ComputeContextAsync(
                    filtered,
                    filedRankKeys,
                    loaded.FundamentalsSource,
                    loaded.SplitDividendSource,
                    sym => Task.FromResult(loaded.MetadataBySymbol.GetValueOrDefault(sym) ?? TickerMetadata.Unknown),
                    evalDate,
                    ScreenerEvaluationContext.ForAsOfDate(evalDate),
                    _timeProvider,
                    cancellationToken).ConfigureAwait(false);
            }

            // Cache bar slices at E once per filtered candidate across all rank keys.
            var slicedBars = new Dictionary<string, IReadOnlyList<CandleData>>(filtered.Count, StringComparer.OrdinalIgnoreCase);
            foreach (string symbol in filtered)
            {
                IReadOnlyList<CandleData> allBars = loaded.BarsBySymbol[symbol];
                int lastIdx = RebalanceCalendar.FindLastBarIndexOnOrBefore(allBars, evalDate);
                slicedBars[symbol] = lastIdx >= 0
                    ? new ReadOnlyListPrefixSlice<CandleData>(allBars, lastIdx + 1)
                    : Array.Empty<CandleData>();
            }

            var ranked = RebalanceRanker.Rank(
                filtered,
                request.RankBy,
                request.RankMode,
                request.IncludeRankDetails && evalIdx < request.MaxReturnedRebalances,
                (symbol, side) =>
                {
                    TickerMetadata meta = loaded.MetadataBySymbol.GetValueOrDefault(symbol) ?? TickerMetadata.Unknown;
                    return extractor.ExtractValueNullable(side, slicedBars[symbol], meta, secondary: null, symbol, rankContext);
                },
                cancellationToken);
            var ranking = ranked.Select(request.Holdings, request.Policy.BufferRanks, holdings);
            int selectedCount = ranking.Selected.Count;
            bool redistribute = request.Policy.ShortfallMode == RebalanceShortfallMode.RedistributeSelected;
            decimal entrySizeRatio = redistribute && selectedCount > 0 ? 1m / selectedCount : defaultWeight;
            PolicyEvidence? evidence = null;
            Dictionary<string, int>? ordinals = null;
            if (disclose)
            {
                beforePositions!.Sort(static (a,b) => StringComparer.Ordinal.Compare(a.Symbol,b.Symbol));
                decimal targetCash = selectedCount == 0 ? 1m : redistribute ? 0m : (decimal)(request.Holdings - selectedCount) / request.Holdings;
                evidence = new(evalDate, request.Policy, request.Account, request.Holdings, selectedCount, targetCash,
                    new(cash, beforeMarketValue, equityAtE, beforePositions));
                // Each actual holding plus each newly selected symbol produces one target AND one execution row.
                // Reject before those rows are allocated; no partially disclosed result can escape.
                int entries = beforePositions.Count;
                foreach (var selected in ranking.Selected)
                    if (!holdings.ContainsKey(selected.Symbol)) entries++;
                if (entries > remainingPolicyEntries) throw new RebalancePolicyEvidenceLimitException();
                remainingPolicyEntries -= entries;
                ordinals = new(ranked.Eligible.Count, StringComparer.Ordinal);
                for (int i = 0; i < ranked.Eligible.Count; i++) ordinals.Add(ranked.Eligible[i].Symbol, i + 1);
            }

            // Step 5: target quantity per selected symbol using Close(E) and InitialMarginRatio = 1 [U-18].
            var selectedEntries = new List<RebalanceSelectedEntry>(ranking.Selected.Count);
            var targetBySymbol = new Dictionary<string, decimal>(ranking.Selected.Count, StringComparer.OrdinalIgnoreCase);
            foreach (RebalanceSelectedEntry entry in ranking.Selected)
            {
                IReadOnlyList<CandleData> slice = slicedBars[entry.Symbol];
                decimal closeAtE = slice.Count > 0 ? slice[^1].Close : 0m;
                decimal targetQty = closeAtE > 0m
                    ? BacktestEngine.ComputeEntryQuantity(sizingConfig, equityAtE, closeAtE, entrySizeRatio)
                    : 0m;
                targetQty = Math.Max(0m, targetQty);
                selectedEntries.Add(entry with { TargetQuantity = targetQty });
                targetBySymbol[entry.Symbol] = targetQty;
                if (evidence is not null)
                {
                    decimal held = holdings.GetValueOrDefault(entry.Symbol);
                    int rank = ordinals![entry.Symbol];
                    var why = request.Policy.BufferRanks > 0 && held > 0m && rank <= (long)request.Holdings + request.Policy.BufferRanks
                        ? RebalanceSelectionReason.RetainedWithinBuffer : RebalanceSelectionReason.RankSelected;
                    var qtyWhy = closeAtE <= 0m ? RebalanceQuantityReason.NonPositiveReference
                        : equityAtE * entrySizeRatio <= request.Account.CommissionFlat ? RebalanceQuantityReason.BudgetAtOrBelowFee
                        : targetQty == 0m ? RebalanceQuantityReason.WholeSharesZero : RebalanceQuantityReason.WholeShares;
                    evidence.Targets.Add(new(entry.Symbol, why, rank, entrySizeRatio, DateOnly.FromDateTime(slice[^1].Timestamp),
                        closeAtE, targetQty, held, qtyWhy));
                }
            }

            if (evidence is not null)
            {
                var recent = candidates.ToHashSet(StringComparer.Ordinal);
                foreach (var held in beforePositions!)
                {
                    if (targetBySymbol.ContainsKey(held.Symbol)) continue;
                    int? rank = ordinals!.TryGetValue(held.Symbol, out int r) ? r : null;
                    var why = !recent.Contains(held.Symbol) ? RebalanceSelectionReason.NoRecentBar
                        : !slicedBars.ContainsKey(held.Symbol) ? RebalanceSelectionReason.FilteredOut
                        : rank is null ? RebalanceSelectionReason.MissingRankValue : RebalanceSelectionReason.OutsideSelection;
                    evidence.Targets.Add(new(held.Symbol, why, rank, 0m, held.CloseDate, held.Close, 0m, held.Quantity,
                        RebalanceQuantityReason.NotSelected));
                }
            }

            // Step 6 & Step 7: sells first (ordinal order), then buys (rank order).
            decimal sellNotional = 0m;
            decimal buyNotional = 0m;
            int noExecSellDeferred = 0;
            int noExecBuyDropped = 0;
            int insufficientCashSkipped = 0;
            int delistedLiquidatedCount = 0;
            var delistedAtEval = new List<string>();

            var sellSymbols = new List<string>(holdings.Count);
            foreach ((string sym, decimal heldQty) in holdings)
            {
                if (heldQty <= 0m)
                {
                    continue;
                }

                decimal targetQty = targetBySymbol.GetValueOrDefault(sym, 0m);
                if (heldQty > targetQty)
                {
                    sellSymbols.Add(sym);
                }
            }

            sellSymbols.Sort(StringComparer.Ordinal);
            foreach (string sym in sellSymbols)
            {
                decimal heldQty = holdings[sym];
                decimal targetQty = targetBySymbol.GetValueOrDefault(sym, 0m);
                decimal sellQty = heldQty - targetQty;
                IReadOnlyList<CandleData> bars = loaded.BarsBySymbol[sym];

                int execIdx = RebalanceCalendar.FindFirstBarIndexInWindow(bars, evalDate, executionCutoffInclusive);
                if (execIdx >= 0)
                {
                    CandleData execBar = bars[execIdx];
                    decimal fillPrice = checked(execBar.Open * (1m - request.Account.SlippageRatio));
                    if (fillPrice <= 0m)
                    {
                        noExecSellDeferred++;
                        evidence?.NotFilled(sym, RebalanceOrderSide.Sell, RebalanceExecutionStatus.DeferredNonPositivePrice,
                            sellQty, DateOnly.FromDateTime(execBar.Timestamp), execBar.Open);
                        continue;
                    }

                    decimal gross = checked(sellQty * fillPrice);
                    decimal commission = checked(request.Account.CommissionFlat + sellQty * request.Account.CommissionPerUnit);
                    decimal cashDelta = checked(gross - commission);

                    cash = checked(cash + cashDelta);
                    SetHolding(holdings, sym, heldQty - sellQty);
                    sellNotional = checked(sellNotional + gross);
                    var fillDate = DateOnly.FromDateTime(execBar.Timestamp);
                    ledgerDeltas.Add(new LedgerDelta(fillDate, symbolIndexByName[sym], -sellQty, cashDelta));
                    evidence?.Filled(sym, RebalanceOrderSide.Sell, RebalanceExecutionStatus.Filled, sellQty, sellQty,
                        fillDate, fillDate, execBar.Open, fillPrice, cashDelta);
                }
                else
                {
                    // [U-20]: liquidate ONLY if last stored bar <= endDate is strictly older than E - 10 days.
                    DateOnly? lastStored = loaded.LastBarDateUpToEnd[sym];
                    if (ResolveDelistingClose(sym, evalDate, recentCutoffExclusive, lastStored, bars) is { } closePrice)
                    {
                        decimal gross = checked(heldQty * closePrice);
                        decimal commission = checked(request.Account.CommissionFlat + heldQty * request.Account.CommissionPerUnit);
                        decimal cashDelta = checked(gross - commission);

                        cash = checked(cash + cashDelta);
                        holdings.Remove(sym);
                        sellNotional = checked(sellNotional + gross);
                        delistedLiquidatedCount++;
                        delistedAtEval.Add(sym);
                        hasDelistedOrStale = true;
                        ledgerDeltas.Add(new LedgerDelta(evalDate, symbolIndexByName[sym], -heldQty, cashDelta));
                        evidence?.Filled(sym, RebalanceOrderSide.Sell, RebalanceExecutionStatus.StaleLiquidation,
                            sellQty, heldQty, evalDate, lastStored, closePrice, closePrice, cashDelta);
                    }
                    else
                    {
                        noExecSellDeferred++;
                        evidence?.NotFilled(sym, RebalanceOrderSide.Sell, RebalanceExecutionStatus.DeferredNoBar, sellQty);
                    }
                }
            }

            foreach (RebalanceSelectedEntry selected in selectedEntries)
            {
                decimal heldQty = holdings.GetValueOrDefault(selected.Symbol, 0m);
                if (selected.TargetQuantity <= heldQty)
                {
                    continue; // Zero-delta or excess already handled as a sell above.
                }

                decimal requested = selected.TargetQuantity - heldQty;
                decimal buyQty = requested;
                IReadOnlyList<CandleData> bars = loaded.BarsBySymbol[selected.Symbol];
                int execIdx = RebalanceCalendar.FindFirstBarIndexInWindow(bars, evalDate, executionCutoffInclusive);
                if (execIdx < 0)
                {
                    noExecBuyDropped++;
                    evidence?.NotFilled(selected.Symbol, RebalanceOrderSide.Buy, RebalanceExecutionStatus.DroppedNoBar, requested);
                    continue;
                }

                CandleData execBar = bars[execIdx];
                decimal fillPrice = checked(execBar.Open * (1m + request.Account.SlippageRatio));
                if (fillPrice <= 0m)
                {
                    noExecBuyDropped++;
                    evidence?.NotFilled(selected.Symbol, RebalanceOrderSide.Buy, RebalanceExecutionStatus.DroppedNonPositivePrice,
                        requested, DateOnly.FromDateTime(execBar.Timestamp), execBar.Open);
                    continue;
                }

                decimal unitCost = checked(fillPrice + request.Account.CommissionPerUnit);
                decimal cost = checked(request.Account.CommissionFlat + buyQty * unitCost);
                if (cost > cash)
                {
                    decimal reduced = cash > request.Account.CommissionFlat
                        ? Math.Floor(checked(cash - request.Account.CommissionFlat) / unitCost)
                        : 0m;
                    if (reduced <= 0m)
                    {
                        insufficientCashSkipped++;
                        evidence?.NotFilled(selected.Symbol, RebalanceOrderSide.Buy, RebalanceExecutionStatus.SkippedCash,
                            requested, DateOnly.FromDateTime(execBar.Timestamp), execBar.Open);
                        continue;
                    }

                    buyQty = reduced;
                    cost = checked(request.Account.CommissionFlat + buyQty * unitCost);
                }

                decimal gross = checked(buyQty * fillPrice);
                cash = checked(cash - cost);
                holdings[selected.Symbol] = heldQty + buyQty;
                buyNotional = checked(buyNotional + gross);
                DateOnly fillDate = DateOnly.FromDateTime(execBar.Timestamp);
                ledgerDeltas.Add(new LedgerDelta(fillDate, symbolIndexByName[selected.Symbol], +buyQty, -cost));
                evidence?.Filled(selected.Symbol, RebalanceOrderSide.Buy,
                    buyQty < requested ? RebalanceExecutionStatus.PartialCash : RebalanceExecutionStatus.Filled,
                    requested, buyQty, fillDate, fillDate, execBar.Open, fillPrice, -cost);
            }

            decimal turnover = equityAtE > 0m
                ? checked(sellNotional + buyNotional) / checked(2m * equityAtE)
                : 0m;

            if (evalIdx < request.MaxReturnedRebalances)
            {
                if (evidence is not null)
                {
                    foreach (var target in evidence.Targets.Where(t => t.TargetQuantity == t.HeldQuantity).OrderBy(t => t.Symbol, StringComparer.Ordinal))
                        evidence.NotFilled(target.Symbol, RebalanceOrderSide.None, target.HeldQuantity == 0m
                            ? RebalanceExecutionStatus.RoundedToZero : RebalanceExecutionStatus.NoChange, 0m);
                    int last = Array.BinarySearch(tradingCalendar, executionCutoffInclusive);
                    DateOnly date = tradingCalendar[last >= 0 ? last : ~last - 1];
                    if (!disclosures!.TryGetValue(date, out var rows)) disclosures.Add(date, rows = new());
                    rows.Add((rebalanceRows.Count, evidence));
                }
                rebalanceRows.Add(new RebalanceEventSummary(
                    evalDate,
                    selectedEntries,
                    new RebalanceDroppedCounts(
                        NoRecentBarCount: noRecentBarCount,
                        FilteredOutCount: filteredOutCount,
                        MissingRankValueCount: ranking.MissingRankValueCount,
                        NoExecutionBarSellDeferredCount: noExecSellDeferred,
                        NoExecutionBarBuyDroppedCount: noExecBuyDropped,
                        InsufficientCashBuySkippedCount: insufficientCashSkipped,
                        DelistedLiquidatedCount: delistedLiquidatedCount),
                    turnover,
                    delistedAtEval) { RankDetails = ranking.Details });
            }
        }

        // Step 8: reconstruct daily equity on every date in T = cash + sum(qty * last close <= date).
        ImmutableArray<EquityPoint> dailyPoints = BuildDailyEquityPoints(
            universe,
            loaded.BarsBySymbol,
            tradingCalendar,
            ledgerDeltas,
            request.Account.InitialCapital,
            cancellationToken, disclosures, rebalanceRows);

        // Step 9: compute report metrics with existing StockAnalyzer calculators.
        var reportConfig = new BacktestConfiguration
        {
            InitialCapital = request.Account.InitialCapital,
            CommissionFlat = request.Account.CommissionFlat,
            CommissionPerUnit = request.Account.CommissionPerUnit,
            SlippageRatio = request.Account.SlippageRatio,
            TradingDaysPerYear = AnnualTradingPeriodsD1,
            InitialMarginRatio = 1m,
            SizingModel = PositionSizingModel.PercentOfEquity,
            SizingParameter = 1m / request.Holdings
        };
        var syntheticResult = new BacktestResult(
            ImmutableArray<BacktestOrder>.Empty,
            ImmutableArray<BacktestFill>.Empty,
            ImmutableArray<BacktestTrade>.Empty,
            dailyPoints,
            ImmutableArray<BacktestSignal>.Empty,
            reportConfig,
            RunStatus.Completed,
            "Rebalance",
            Array.Empty<byte>(),
            isInsufficientData: false);

        DateTime evalStartUtc = tradingCalendar[0].ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        DateTime evalEndUtc = tradingCalendar[^1].ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var reportOptions = new BacktestReportOptions(TimeFrame.D1, 0, evalStartUtc, evalEndUtc)
        {
            AnnualPeriods = AnnualTradingPeriodsD1,
            ComputeAdjustedSortinoBootstrap = false
        };

        EquitySample sample = EquitySample.Build(syntheticResult, reportOptions, cancellationToken);
        MetricValue totalReturn = MetricCalculation.Run(MetricUnit.ReturnRatio, () => BasicMetricsCalculator.ComputeTotalReturn(sample.Equity));
        MetricValue cagr = MetricCalculation.Run(MetricUnit.ReturnRatio, () => BasicMetricsCalculator.ComputeCagr(sample.Equity, reportOptions, cancellationToken));

        MetricValue maxDrawdown;
        try
        {
            ImmutableArray<double> ddSeries = DrawdownSeriesCalculator.ComputeDrawdownRatioSeries(sample.Equity, cancellationToken);
            maxDrawdown = MetricCalculation.Run(MetricUnit.DrawdownRatio, () => DrawdownSeriesCalculator.ComputeMaxDrawdown(ddSeries, cancellationToken));
        }
        catch (OverflowException)
        {
            maxDrawdown = MetricCalculation.Failure(MetricUnit.DrawdownRatio, MetricReason.ArithmeticOverflow);
        }

        MetricValue barSharpe = RiskAdjustedMetricsCalculator.ComputeBarSharpe(sample, rf: 0m, cancellationToken);
        MetricValue annualizedSharpe = RiskAdjustedMetricsCalculator.ComputeAnnualizedSharpe(barSharpe, AnnualTradingPeriodsD1);

        ImmutableArray<PeriodicReturn> yearlyReturns = PeriodicReturnsCalculator.Calculate(
            request.Account.InitialCapital,
            dailyPoints,
            tradingCalendar[0].ToDateTime(TimeOnly.MinValue),
            tradingCalendar[^1].ToDateTime(TimeOnly.MinValue)).Yearly;

        ImmutableArray<EquityCurvePoint> equityCurve = request.EquityCurveGranularity switch
        {
            RebalanceEquityCurveGranularity.None => ImmutableArray<EquityCurvePoint>.Empty,
            RebalanceEquityCurveGranularity.Weekly => EquityCurveSampler.Sample(request.Account.InitialCapital, dailyPoints, EquityCurveResolution.Weekly),
            RebalanceEquityCurveGranularity.Monthly => EquityCurveSampler.Sample(request.Account.InitialCapital, dailyPoints, EquityCurveResolution.Monthly),
            _ => throw new ArgumentOutOfRangeException(nameof(request.EquityCurveGranularity))
        };

        var warnings = new List<string>(3)
        {
            RebalanceBacktestWarnings.SurvivorshipBias,
            RebalanceBacktestWarnings.DividendsExcluded
        };
        if (hasDelistedOrStale)
        {
            warnings.Add(RebalanceBacktestWarnings.DelistedOrStale);
        }

        bool truncated = evaluationDates.Count > rebalanceRows.Count;

        progress?.Report(100);

        return new RebalanceBacktestResult(
            StartDate: request.StartDate,
            EndDate: request.EndDate,
            UniverseCount: universe.Count,
            EvaluationDatesCount: evaluationDates.Count,
            TotalRebalanceRows: evaluationDates.Count,
            RebalanceRowsTruncated: truncated,
            Rebalances: rebalanceRows,
            InitialCapital: request.Account.InitialCapital,
            FinalEquity: dailyPoints[^1].Equity,
            TotalReturn: totalReturn,
            Cagr: cagr,
            MaxDrawdown: maxDrawdown,
            AnnualizedSharpe: annualizedSharpe,
            YearlyReturns: yearlyReturns,
            EquityCurve: equityCurve,
            Warnings: warnings);
    }

    private static List<string> ValidateAndCanonicalize(
        RebalanceBacktestRequest request,
        out IReadOnlyList<FiledLookupKey> filedRankKeys)
    {
        if (request.Symbols is null || request.Symbols.Count == 0)
        {
            throw new ArgumentException("Universe symbols cannot be empty.", nameof(request));
        }

        var canonical = new List<string>(request.Symbols.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < request.Symbols.Count; i++)
        {
            string raw = request.Symbols[i];
            if (!TickerSymbol.TryCanonicalizeNonSynthetic(raw, out string sym))
            {
                throw new ArgumentException($"Invalid symbol '{raw}' at index {i}.", nameof(request));
            }

            if (seen.Add(sym))
            {
                canonical.Add(sym);
            }
        }

        if (request.MaxReturnedPolicyEntries < 0) throw new ArgumentOutOfRangeException(nameof(request.MaxReturnedPolicyEntries));
        if (!Enum.IsDefined(request.Policy.ShortfallMode) || request.Policy.BufferRanks < 0)
            throw new ArgumentOutOfRangeException(nameof(request.Policy));
        if (!Enum.IsDefined(request.RankMode)) throw new ArgumentOutOfRangeException(nameof(request.RankMode));

        if (request.Holdings < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request.Holdings), request.Holdings, "Holdings must be at least 1.");
        }

        if (request.Month < MinMonth || request.Month > MaxMonth)
        {
            throw new ArgumentOutOfRangeException(nameof(request.Month), request.Month, "Month must be between 1 and 12.");
        }

        if (request.StartDate > request.EndDate)
        {
            throw new ArgumentException($"StartDate ({request.StartDate:yyyy-MM-dd}) must be <= EndDate ({request.EndDate:yyyy-MM-dd}).", nameof(request));
        }

        if (request.Account is null)
        {
            throw new ArgumentNullException(nameof(request.Account));
        }

        if (request.Account.InitialCapital <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(request.Account.InitialCapital), "InitialCapital must be positive.");
        }

        if (request.Account.CommissionFlat < 0m || request.Account.CommissionPerUnit < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(request.Account), "Commissions must be non-negative.");
        }

        if (request.Account.SlippageRatio < 0m || request.Account.SlippageRatio >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(request.Account.SlippageRatio), "SlippageRatio must be in [0, 1).");
        }

        if (request.MaxReturnedRebalances < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request.MaxReturnedRebalances), "MaxReturnedRebalances must be non-negative.");
        }

        if (request.MaxEvaluationDates < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request.MaxEvaluationDates), "MaxEvaluationDates must be at least 1.");
        }

        if (request.RankBy is null || request.RankBy.Count == 0 || request.RankBy.Count > 4)
        {
            throw new ArgumentException("RankBy must specify between 1 and 4 rank keys.", nameof(request));
        }

        var rankSideList = new List<ScreenerIndicatorSideConfig>(request.RankBy.Count);
        foreach (RebalanceRankKey key in request.RankBy)
        {
            if (key?.Side is null)
            {
                throw new ArgumentException("RankBy entries cannot have null Side.", nameof(request));
            }

            if (key.Side.CategoryType == ScreenerItemCategoryType.Criteria)
            {
                throw new ArgumentException("RankBy cannot use Criteria pattern sides.", nameof(request));
            }

            ValidatePointInTimeSide(key.Side, "rankBy");
            rankSideList.Add(key.Side);
        }

        if (request.Filter is not null)
        {
            ValidateConditionSides(request.Filter);
            ScreenerComparisonRequirement filterComp = ScreenerComparisonSymbols.Inspect(request.Filter);
            if (filterComp.Symbols.Count > 0)
            {
                throw new ArgumentException("Two-ticker comparison symbols are not supported in rebalance filter.", nameof(request));
            }
        }

        ScreenerComparisonRequirement rankComp = ScreenerComparisonSymbols.Inspect(rankSideList);
        if (rankComp.Symbols.Count > 0)
        {
            throw new ArgumentException("Two-ticker comparison symbols are not supported in rebalance rankBy.", nameof(request));
        }

        filedRankKeys = ScreenerFiledInspector.ReferencedColumns(
            entries: rankSideList.Select(s => new ScreenerIndicatorEntry { LeftHand = s, RightHand = s, TargetMode = RightHandTargetMode.NumericValue, IsEnabled = true }));

        return canonical;
    }

    private static void ValidateConditionSides(IScreeningCondition condition)
    {
        switch (condition)
        {
            case ScreenerIndicatorEntry entry:
                ValidateEntrySides(entry);
                break;
            case ScreenerConditionTreeCondition tree:
                ValidateTreeNode(tree.Root);
                break;
        }
    }

    private static void ValidateTreeNode(IScreenerConditionNode node)
    {
        switch (node)
        {
            case ScreenerConditionLeaf leaf when leaf.Entry.IsEnabled:
                ValidateEntrySides(leaf.Entry);
                break;
            case ScreenerConditionGroup group:
                foreach (IScreenerConditionNode child in group.Children)
                {
                    ValidateTreeNode(child);
                }

                break;
        }
    }

    private static void ValidateEntrySides(ScreenerIndicatorEntry entry)
    {
        ValidatePointInTimeSide(entry.LeftHand, "filter");
        if (entry.TargetMode == RightHandTargetMode.Indicator)
        {
            ValidatePointInTimeSide(entry.RightHand, "filter");
        }
    }

    private static void ValidatePointInTimeSide(ScreenerIndicatorSideConfig side, string role)
    {
        if (side.FiscalOffset < ScreenerIndicatorSideConfig.MinFiscalOffset || side.FiscalOffset > ScreenerIndicatorSideConfig.MaxFiscalOffset)
        {
            throw new ArgumentOutOfRangeException(nameof(side.FiscalOffset), side.FiscalOffset, $"FiscalOffset must be in {ScreenerIndicatorSideConfig.MinFiscalOffset}..{ScreenerIndicatorSideConfig.MaxFiscalOffset}.");
        }

        if (side.CategoryType == ScreenerItemCategoryType.Column)
        {
            bool isBarColumn = ScreenerValueExtractor.IsCandleValueColumn(side);
            bool isFiledColumn = ScreenerValueExtractor.IsFiledColumn(side);
            if (!isBarColumn && !isFiledColumn)
            {
                throw new ArgumentException($"Snapshot column '{side.DisplayName ?? side.OutputName ?? side.CustomDisplayName}' cannot be used in historical rebalance {role}.");
            }

            if (isFiledColumn && side.Offset != 0)
            {
                throw new ArgumentException($"Filed column '{side.DisplayName ?? side.OutputName}' cannot use non-zero bar offset in rebalance {role}.");
            }
        }
    }

    private async Task<LoadedUniverseData> LoadUniverseAsync(
        IReadOnlyList<string> universe,
        IScreeningCondition? filter,
        IReadOnlyList<FiledLookupKey> filedRankKeys,
        DateOnly endDate,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<FiledLookupKey> filterFiledCols = filter is not null
            ? ScreenerFiledInspector.ReferencedColumns(filter)
            : Array.Empty<FiledLookupKey>();

        bool needsFacts = filterFiledCols.Count > 0 || filedRankKeys.Count > 0;
        bool needsSplitDividend = filterFiledCols.Any(k => ScreenerFiledInspector.RequiresSplitDividend(k.Member))
            || filedRankKeys.Any(k => ScreenerFiledInspector.RequiresSplitDividend(k.Member));

        int symbolCount = universe.Count;
        var slots = new LoadedSymbolSlot[symbolCount];
        int maxConcurrency = Math.Clamp(Environment.ProcessorCount, 2, 8);
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = new Task[symbolCount];

        for (int idx = 0; idx < symbolCount; idx++)
        {
            int slotIdx = idx;
            string symbol = universe[slotIdx];
            tasks[slotIdx] = LoadSymbolAsync(symbol, slotIdx, slots, gate, endDate, needsFacts, needsSplitDividend, cancellationToken);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var barsBySymbol = new Dictionary<string, IReadOnlyList<CandleData>>(symbolCount, StringComparer.OrdinalIgnoreCase);
        var lastDateUpToEnd = new Dictionary<string, DateOnly?>(symbolCount, StringComparer.OrdinalIgnoreCase);
        var metadataBySymbol = new Dictionary<string, TickerMetadata?>(symbolCount, StringComparer.OrdinalIgnoreCase);
        var factsBySymbol = new Dictionary<string, FundamentalsReadResult>(symbolCount, StringComparer.OrdinalIgnoreCase);
        var splitBySymbol = new Dictionary<string, SplitDividendHistory>(symbolCount, StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < symbolCount; i++)
        {
            string symbol = universe[i];
            LoadedSymbolSlot slot = slots[i];
            barsBySymbol[symbol] = slot.Bars;
            lastDateUpToEnd[symbol] = slot.LastBarDate;
            metadataBySymbol[symbol] = slot.Metadata;
            if (slot.HasFacts)
            {
                factsBySymbol[symbol] = slot.Facts;
            }

            if (slot.HasSplitDividend)
            {
                splitBySymbol[symbol] = slot.SplitDividend;
            }
        }

        return new LoadedUniverseData(
            barsBySymbol,
            lastDateUpToEnd,
            metadataBySymbol,
            new PreloadedDailyDataService(barsBySymbol),
            new PreloadedFundamentalsSource(factsBySymbol),
            new PreloadedSplitDividendSource(splitBySymbol),
            new ReadOnlyMetadataMarketDataProvider(new PreloadedMarketDataSource(universe, metadataBySymbol)));
    }

    private readonly record struct LoadedSymbolSlot(
        IReadOnlyList<CandleData> Bars,
        DateOnly? LastBarDate,
        TickerMetadata? Metadata,
        bool HasFacts,
        FundamentalsReadResult Facts,
        bool HasSplitDividend,
        SplitDividendHistory SplitDividend);

    private async Task LoadSymbolAsync(
        string symbol,
        int index,
        LoadedSymbolSlot[] slots,
        SemaphoreSlim gate,
        DateOnly endDate,
        bool needsFacts,
        bool needsSplitDividend,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_quarantineStore is not null)
            {
                await _quarantineStore.ThrowIfQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);
            }

            IReadOnlyList<CandleData> rawBars = await _dataService.LoadCandlesAsync(symbol, TimeFrame.D1, count: 0).ConfigureAwait(false);
            IReadOnlyList<CandleData> boundedBars = BoundBarsUpToEndDate(rawBars, endDate, out DateOnly? lastBarDate);

            TickerMetadata? metadata = _metadataSource is not null
                ? await _metadataSource.TryGetStoredMetadataAsync(symbol, cancellationToken).ConfigureAwait(false)
                : null;

            bool hasFacts = needsFacts && _fundamentalsSource is not null;
            FundamentalsReadResult facts = hasFacts
                ? await _fundamentalsSource!.LoadFactsAsync(symbol, cancellationToken).ConfigureAwait(false)
                : default;

            bool hasSplit = needsSplitDividend && _splitDividendSource is not null;
            SplitDividendHistory split = hasSplit
                ? await _splitDividendSource!.LoadHistoryAsync(symbol, cancellationToken).ConfigureAwait(false)
                : SplitDividendHistory.Missing;

            slots[index] = new LoadedSymbolSlot(boundedBars, lastBarDate, metadata, hasFacts, facts, hasSplit, split);
        }
        finally
        {
            gate.Release();
        }
    }

    private static IReadOnlyList<CandleData> BoundBarsUpToEndDate(
        IReadOnlyList<CandleData> rawBars,
        DateOnly endDate,
        out DateOnly? lastBarDate)
    {
        if (rawBars.Count == 0)
        {
            lastBarDate = null;
            return Array.Empty<CandleData>();
        }

        int lastIdx = RebalanceCalendar.FindLastBarIndexOnOrBefore(rawBars, endDate);
        if (lastIdx < 0)
        {
            lastBarDate = null;
            return Array.Empty<CandleData>();
        }

        lastBarDate = DateOnly.FromDateTime(rawBars[lastIdx].Timestamp);
        if (lastIdx == rawBars.Count - 1)
        {
            return rawBars;
        }

        return new ReadOnlyListPrefixSlice<CandleData>(rawBars, lastIdx + 1);
    }

    private static void ValidateUniformCurrency(IReadOnlyDictionary<string, TickerMetadata?> metadataBySymbol)
    {
        var currencies = new SortedSet<string>(StringComparer.Ordinal);
        bool hasMissingCurrency = false;
        foreach (TickerMetadata? meta in metadataBySymbol.Values)
        {
            if (meta is { Currency: { } currency } && !string.IsNullOrWhiteSpace(currency))
            {
                currencies.Add(currency.Trim().ToUpperInvariant());
            }
            else
            {
                hasMissingCurrency = true;
            }
        }

        if (currencies.Count > 0 && hasMissingCurrency)
        {
            currencies.Add("(missing)");
        }

        if (currencies.Count > 1)
        {
            throw new RebalanceCurrencyMismatchException(currencies.ToList(), nameof(metadataBySymbol));
        }
    }

    private IScreenerService CreateRunScreener(LoadedUniverseData loaded, IReadOnlyList<string> universe)
    {
        if (_screenerService is ScreenerService concrete)
        {
            return concrete.CreateRebalanceScreener(
                loaded.DataService,
                loaded.FundamentalsSource,
                loaded.SplitDividendSource,
                loaded.MetadataProvider);
        }

        return _screenerService;
    }

    private static ImmutableArray<EquityPoint> BuildDailyEquityPoints(
        IReadOnlyList<string> universe,
        IReadOnlyDictionary<string, IReadOnlyList<CandleData>> barsBySymbol,
        DateOnly[] tradingCalendar,
        List<LedgerDelta> ledgerDeltas,
        decimal initialCapital,
        CancellationToken cancellationToken,
        Dictionary<DateOnly, List<(int Row, PolicyEvidence Evidence)>>? disclosures,
        List<RebalanceEventSummary> rows)
    {
        ledgerDeltas.Sort(static (a, b) => a.Date.CompareTo(b.Date));

        int symbolCount = universe.Count;
        var symbolBars = new IReadOnlyList<CandleData>[symbolCount];
        var barCursors = new int[symbolCount];
        var heldQtyByIdx = new decimal[symbolCount];
        for (int s = 0; s < symbolCount; s++)
        {
            symbolBars[s] = barsBySymbol[universe[s]];
        }

        var points = ImmutableArray.CreateBuilder<EquityPoint>(tradingCalendar.Length);
        var activeHeld = new List<int>(Math.Min(symbolCount, 32));
        var isHeld = new bool[symbolCount];
        decimal cash = initialCapital;
        int deltaCursor = 0;

        for (int i = 0; i < tradingCalendar.Length; i++)
        {
            if ((i & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            DateOnly date = tradingCalendar[i];
            while (deltaCursor < ledgerDeltas.Count && ledgerDeltas[deltaCursor].Date <= date)
            {
                LedgerDelta delta = ledgerDeltas[deltaCursor];
                cash = checked(cash + delta.CashDelta);
                int symIdx = delta.SymbolIndex;
                decimal updatedQty = checked(heldQtyByIdx[symIdx] + delta.QtyDelta);
                heldQtyByIdx[symIdx] = updatedQty;
                if (!isHeld[symIdx] && updatedQty > 0m)
                {
                    isHeld[symIdx] = true;
                    activeHeld.Add(symIdx);
                }

                deltaCursor++;
            }

            decimal marketValue = 0m;
            for (int a = activeHeld.Count - 1; a >= 0; a--)
            {
                int s = activeHeld[a];
                decimal qty = heldQtyByIdx[s];
                if (qty <= 0m)
                {
                    activeHeld[a] = activeHeld[^1];
                    activeHeld.RemoveAt(activeHeld.Count - 1);
                    isHeld[s] = false;
                    continue;
                }

                IReadOnlyList<CandleData> bars = symbolBars[s];
                int cursor = barCursors[s];
                while (cursor + 1 < bars.Count && DateOnly.FromDateTime(bars[cursor + 1].Timestamp) <= date)
                {
                    cursor++;
                }

                barCursors[s] = cursor;
                decimal lastClose = cursor < bars.Count && DateOnly.FromDateTime(bars[cursor].Timestamp) <= date
                    ? bars[cursor].Close
                    : 0m;
                marketValue = checked(marketValue + qty * lastClose);
            }

            decimal equity = checked(cash + marketValue);
            if (disclosures is not null && disclosures.TryGetValue(date, out var pending))
            {
                var positions = new List<RebalanceValuedPosition>(activeHeld.Count);
                foreach (int s in activeHeld)
                {
                    var bar = symbolBars[s][barCursors[s]];
                    decimal qty = heldQtyByIdx[s], value = checked(qty * bar.Close);
                    positions.Add(new(universe[s], qty, DateOnly.FromDateTime(bar.Timestamp), bar.Close, value,
                        equity > 0m ? value / equity : null));
                }
                positions.Sort(static (a,b) => StringComparer.Ordinal.Compare(a.Symbol,b.Symbol));
                var snapshot = new RebalanceReconciled(date, cash, marketValue, equity, equity > 0m ? cash / equity : null,
                    equity > 0m ? null : "NonPositiveEquity", positions);
                foreach (var (row, evidence) in pending)
                    rows[row] = rows[row] with { PolicyDetails = evidence.Finish(snapshot) };
            }
            points.Add(new EquityPoint(
                BarIndex: i,
                Timestamp: date.ToDateTime(TimeOnly.MinValue),
                Equity: equity,
                Cash: cash,
                MarketValue: marketValue,
                HeldMargin: 0m));
        }

        return points.MoveToImmutable();
    }

    // Only for held sells without an execution bar. Null is a deferral, never a price.
    internal static decimal? ResolveDelistingClose(string symbol, DateOnly evaluationDate, DateOnly cutoff,
        DateOnly? lastStored, IReadOnlyList<CandleData>? bars)
    {
        if (lastStored is not { } last)
            throw new RebalanceDelistingDataException(RebalanceDelistingDataException.Missing, symbol, evaluationDate, null);
        if (last >= cutoff) return null;

        int index = bars is null ? -1 : RebalanceCalendar.FindLastBarIndexOnOrBefore(bars, last);
        if (index < 0)
            throw new RebalanceDelistingDataException(RebalanceDelistingDataException.Missing, symbol, evaluationDate, last);
        CandleData bar = bars![index];
        if (DateOnly.FromDateTime(bar.Timestamp) != last)
            throw new RebalanceDelistingDataException(RebalanceDelistingDataException.Missing, symbol, evaluationDate, last);
        decimal close = bar.Close;
        if (close <= 0m)
            throw new RebalanceDelistingDataException(RebalanceDelistingDataException.Invalid, symbol, evaluationDate, last);
        return close;
    }

    private static void SetHolding(Dictionary<string, decimal> holdings, string symbol, decimal newQty)
    {
        if (newQty <= 0m)
        {
            holdings.Remove(symbol);
        }
        else
        {
            holdings[symbol] = newQty;
        }
    }

    private static DateOnly MinDate(DateOnly a, DateOnly b) => a <= b ? a : b;

    // This builder is never allocated for default calls or truncated evaluations.
    private sealed class PolicyEvidence(DateOnly date, RebalancePolicy policy, RebalanceAccountSettings account,
        int requestedCount, int selectedCount, decimal targetCashWeight, RebalanceBefore before)
    {
        internal List<RebalanceTarget> Targets { get; } = new();
        private readonly List<RebalanceExecution> _executions = new();
        private decimal _fixed, _unit, _commission, _impact;

        internal void NotFilled(string symbol, RebalanceOrderSide side, RebalanceExecutionStatus status, decimal requested,
            DateOnly? referenceDate = null, decimal? referencePrice = null)
            => _executions.Add(new(date, symbol, side, status, requested, 0m, null, referenceDate, referencePrice, null,
                0m, account.CommissionPerUnit, 0m, 0m, 0m, 0m));

        internal void Filled(string symbol, RebalanceOrderSide side, RebalanceExecutionStatus status, decimal requested,
            decimal quantity, DateOnly fillDate, DateOnly? referenceDate, decimal referencePrice, decimal fillPrice, decimal cashDelta)
        {
            decimal unit = checked(quantity * account.CommissionPerUnit);
            decimal commission = checked(account.CommissionFlat + unit);
            decimal impact = checked(quantity * Math.Abs(fillPrice - referencePrice));
            _executions.Add(new(date, symbol, side, status, requested, quantity, fillDate, referenceDate, referencePrice,
                fillPrice, account.CommissionFlat, account.CommissionPerUnit, unit, commission, impact, cashDelta));
            _fixed = checked(_fixed + account.CommissionFlat);
            _unit = checked(_unit + unit);
            _commission = checked(_commission + commission);
            _impact = checked(_impact + impact);
        }

        internal RebalancePolicyDetails Finish(RebalanceReconciled reconciled)
            => new(date, "Equal", policy.ShortfallMode, policy.BufferRanks, requestedCount, selectedCount, targetCashWeight,
                before, Targets, _executions, new(_fixed, _unit, _commission, _impact), reconciled);
    }

    private readonly record struct LedgerDelta(DateOnly Date, int SymbolIndex, decimal QtyDelta, decimal CashDelta);

    private sealed record LoadedUniverseData(
        IReadOnlyDictionary<string, IReadOnlyList<CandleData>> BarsBySymbol,
        IReadOnlyDictionary<string, DateOnly?> LastBarDateUpToEnd,
        IReadOnlyDictionary<string, TickerMetadata?> MetadataBySymbol,
        PreloadedDailyDataService DataService,
        PreloadedFundamentalsSource FundamentalsSource,
        PreloadedSplitDividendSource SplitDividendSource,
        ReadOnlyMetadataMarketDataProvider MetadataProvider);

    private sealed class NoOpProgress : IProgress<int>
    {
        public static NoOpProgress Instance { get; } = new();
        public void Report(int value) { }
    }
}
