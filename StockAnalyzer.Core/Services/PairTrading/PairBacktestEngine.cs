#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Per-bar causal trace snapshot emitted by <see cref="PairBacktestEngine.RunWithTrace"/>
/// for prefix-invariance and lookahead-bias verification.
/// </summary>
public readonly record struct PairBacktestBarTrace(
    DateOnly TradingDate,
    HonestValue<double?> ZScore,
    PairFsmState FsmState,
    PairFsmAction FsmAction,
    decimal GrossEquity,
    decimal NetEquity);

/// <summary>
/// Combined backtest response and per-bar causal execution trace.
/// </summary>
public sealed record PairBacktestTraceResult(
    PairBacktestResponse Response,
    ImmutableArray<PairBacktestBarTrace> BarTraces);

// Internal diagnostic only: the terminal session itself is not evaluated as an
// execution or as a valuation. Dates and marks describe the evaluated prefix.
internal sealed record PairTerminalRunResult(
    DateOnly DeclaredTerminalDate,
    DateOnly? EvaluatedThrough,
    ImmutableArray<PairTradeRecord> ClosedTrades,
    HonestValue<decimal?> PrefixRealizedGrossPnl,
    HonestValue<decimal?> PrefixRealizedNetPnl,
    PairUnresolvedTerminalInventory? UnresolvedInventory,
    PairProvenTerminalFill? TerminalFill = null)
{
    internal ImmutableArray<PairWalkForwardMark> WalkForwardMarks { get; init; } = ImmutableArray<PairWalkForwardMark>.Empty;
}

internal sealed class PairWalkForwardPrimaryPass
{
    internal bool Started { get; set; }
}

internal sealed record PairUnresolvedTerminalInventory(
    PairPositionSide Side,
    int SharesY,
    int SharesX,
    DateOnly? LastValuationDateY,
    DateOnly? LastValuationDateX,
    bool HasPendingExit,
    decimal EntryTransactionCost,
    decimal AccruedBorrowCost,
    decimal AccruedNetDividends,
    HonestValue<decimal?> GrossMarkedPnl,
    HonestValue<decimal?> NetMarkedPnl);

/// <summary>
/// Strictly causal walk-forward pair-trading backtest engine.
/// Estimates formation parameters strictly on [0 .. FormationLookbackDays - 1],
/// evaluates causal Z-scores (StrictlyLagged, FormationStatic, or OuSScore) and causal OLS-CUSUM on [0 .. t]
/// without next-bar lookahead, executes orders at next trading bar RawOpen (or RawClose in delayed-close
/// robustness mode), and tracks decimal accounting for 4-leg costs, daily short borrow fees
/// (252 trading-day or 365 calendar-day basis), and ex-dividend-date raw dividends with optional withholding.
/// </summary>
public static class PairBacktestEngine
{
    public const string InsufficientObservationsReason = "INSUFFICIENT_OBSERVATIONS";
    public const string FormationRegressionFailedReason = "FORMATION_REGRESSION_FAILED";
    public const string ZeroVolatilityReason = "ZERO_VOLATILITY";
    public const string ZeroDownsideDeviationReason = "ZERO_DOWNSIDE_DEVIATION";
    public const string NoCompletedTradesReason = "NO_COMPLETED_TRADES";
    public const string NoLosingTradesReason = "NO_LOSING_TRADES";
    public const string DelayedCloseNotRequestedReason = "DELAYED_CLOSE_ROBUSTNESS_NOT_REQUESTED";
    public const string EndOfBacktestForcedCloseReason = "END_OF_BACKTEST_FORCED_CLOSE";
    public const string ParameterizedCostDefaultWarning = "PARAMETERIZED_TRANSACTION_COST_DEFAULT_USED";
    public const string ParameterizedBorrowDefaultWarning = "PARAMETERIZED_BORROW_RATE_DEFAULT_USED";
    public const string ShortConstraintAssumedAvailableWarning = "SHORT_CONSTRAINT_ASSUMED_AVAILABLE_UNVERIFIED";
    public const string SurvivorshipBiasUnmitigatedWarning = "SURVIVORSHIP_BIAS_UNMITIGATED";
    public const string InvalidSplitFactorOrOverflowWarning = "INVALID_SPLIT_FACTOR_OR_OVERFLOW";
    public const string PendingEntryCancelledOnExSplitDateWarning = "PENDING_ENTRY_CANCELLED_ON_EX_SPLIT_DATE";
    public const string PendingRebalanceCancelledOnExSplitDateWarning = "PENDING_REBALANCE_CANCELLED_ON_EX_SPLIT_DATE";
    public const string SplitFractionalShareCashSettledWarning = "SPLIT_FRACTIONAL_SHARE_CASH_SETTLED";
    public const string ReverseSplitZeroSharesReason = "REVERSE_SPLIT_ZERO_SHARES";

    private const double ZeroTolerance = 1e-12;
    private const double MaxFiniteCostRateBound = 1e12;
    private const decimal BasisPointsPerUnit = 10_000m;
    private const decimal PercentPerUnit = 100m;
    private const decimal DefaultBorrowDayCountDenominator = 252m;

    /// <summary>
    /// Executes a strictly causal pair-trading backtest and returns the summary response.
    /// </summary>
    public static PairBacktestResponse Run(
        PairBacktestRequest request,
        AlignedPairData alignedData,
        CancellationToken cancellationToken = default)
    {
        return RunWithTrace(request, alignedData, ReadOnlySpan<DualPriceBar>.Empty, cancellationToken).Response;
    }

    /// <summary>
    /// Executes a strictly causal pair-trading backtest with optional benchmark bars
    /// (required for <see cref="NeutralizationMode.MarketBetaNeutral"/>) and returns the summary response.
    /// </summary>
    public static PairBacktestResponse Run(
        PairBacktestRequest request,
        AlignedPairData alignedData,
        ReadOnlySpan<DualPriceBar> benchmarkBars,
        CancellationToken cancellationToken = default)
    {
        return RunWithTrace(request, alignedData, benchmarkBars, cancellationToken).Response;
    }

    /// <summary>
    /// Executes a strictly causal pair-trading backtest and returns both the summary response
    /// and the per-bar causal execution trace.
    /// </summary>
    public static PairBacktestTraceResult RunWithTrace(
        PairBacktestRequest request,
        AlignedPairData alignedData,
        CancellationToken cancellationToken = default)
    {
        return RunWithTrace(request, alignedData, ReadOnlySpan<DualPriceBar>.Empty, cancellationToken);
    }

    /// <summary>
    /// Executes a strictly causal pair-trading backtest with optional benchmark bars
    /// and returns both the summary response and the per-bar causal execution trace.
    /// </summary>
    public static PairBacktestTraceResult RunWithTrace(
        PairBacktestRequest request,
        AlignedPairData alignedData,
        ReadOnlySpan<DualPriceBar> benchmarkBars,
        CancellationToken cancellationToken = default)
    {
        return RunShared(request, alignedData, benchmarkBars, null, null, out _, cancellationToken)!;
    }

    /// <summary>
    /// Evaluates the prefix before a supplied terminal date when qualified terminal
    /// fill evidence is not available. It never turns a priced bar into a proved
    /// fill and never infers or rewrites the terminal boundary from observed bars.
    /// </summary>
    internal static PairTerminalRunResult RunWithoutProvenTerminalFill(
        PairBacktestRequest request,
        AlignedPairData alignedData,
        DateOnly declaredTerminalDate,
        CancellationToken cancellationToken = default) =>
        RunTerminalMode(request, alignedData, declaredTerminalDate, null, cancellationToken);

    internal static PairTerminalRunResult RunWithRegisteredTerminalEvidence(
        PairBacktestRequest request,
        PairTerminalExecutionScope scope,
        CancellationToken cancellationToken = default) =>
        RunRegisteredTerminalMode(request, scope, cancellationToken, null);

    internal static PairTerminalRunResult RunWalkForwardFold(PairBacktestRequest request,
        PairTerminalExecutionScope scope, PairWalkForwardPrimaryPass primaryPass, CancellationToken cancellationToken) =>
        RunRegisteredTerminalMode(request, scope, cancellationToken, primaryPass);

    private static PairTerminalRunResult RunRegisteredTerminalMode(PairBacktestRequest request,
        PairTerminalExecutionScope scope, CancellationToken cancellationToken, PairWalkForwardPrimaryPass? primaryPass)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        DateOnly terminal = scope.Plan.TerminalDate;
        AlignedPairData data = scope.Snapshot.Data;
        if (!string.Equals(request.SymbolY, data.SymbolY, StringComparison.Ordinal)
            || !string.Equals(request.SymbolX, data.SymbolX, StringComparison.Ordinal)
            || scope.Plan.Sessions.Length > request.TradingPeriodDays
            || (request.StartDate is { } start && scope.Plan.Sessions[0] < start))
        {
            const string mismatchedScope = "TERMINAL_SCOPE_MISMATCH";
            var unavailable = HonestValue<decimal?>.Unassessed(mismatchedScope);
            return new(terminal, null, ImmutableArray<PairTradeRecord>.Empty, unavailable, unavailable, null);
        }

        return RunTerminalMode(request, data, terminal, scope, cancellationToken, primaryPass);
    }

    private static PairTerminalRunResult RunTerminalMode(
        PairBacktestRequest request,
        AlignedPairData alignedData,
        DateOnly declaredTerminalDate,
        PairTerminalExecutionScope? terminalScope,
        CancellationToken cancellationToken,
        PairWalkForwardPrimaryPass? primaryPass = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.StartDate is { } start && declaredTerminalDate < start)
            || (request.EndDate is { } end && declaredTerminalDate > end))
        {
            throw new ArgumentOutOfRangeException(nameof(declaredTerminalDate), "The terminal date must be within the requested window.");
        }

        PairBacktestTraceResult? unavailable = RunShared(
            request, alignedData, ReadOnlySpan<DualPriceBar>.Empty, declaredTerminalDate, terminalScope, out var prefix,
            cancellationToken, walkForwardPass: primaryPass);
        return prefix ?? new(
            declaredTerminalDate, null, ImmutableArray<PairTradeRecord>.Empty,
            unavailable!.Response.GrossTotalPnl, unavailable.Response.NetTotalPnl, null);
    }

    internal static PairBacktestTraceResult RunWithCausalDiagnostics(
        PairBacktestRequest request,
        AlignedPairData alignedData,
        PairBacktestBenchmarkInput? benchmark,
        PairCausalDiagnosticsSession diagnostics,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        ReadOnlySpan<DualPriceBar> bars = benchmark is not null && !benchmark.Bars.IsDefault
            ? benchmark.Bars.AsSpan()
            : ReadOnlySpan<DualPriceBar>.Empty;
        return RunShared(request, alignedData, bars, null, null, out _, cancellationToken, diagnostics, benchmark)!;
    }

    private static PairBacktestTraceResult? RunShared(
        PairBacktestRequest request,
        AlignedPairData alignedData,
        ReadOnlySpan<DualPriceBar> benchmarkBars,
        DateOnly? terminalExclusive,
        PairTerminalExecutionScope? terminalScope,
        out PairTerminalRunResult? terminalResult,
        CancellationToken cancellationToken,
        PairCausalDiagnosticsSession? diagnostics = null,
        PairBacktestBenchmarkInput? diagnosticBenchmark = null,
        PairWalkForwardPrimaryPass? walkForwardPass = null)
    {
        terminalResult = null;
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(alignedData);
        cancellationToken.ThrowIfCancellationRequested();

        ValidateRequest(request, alignedData);

        double oneWayCostBps = request.OneWayCostBps ?? PairTradingDefaults.DefaultOneWayCostBps;
        double annualBorrowRatePercent = request.AnnualBorrowRatePercent ?? PairTradingDefaults.DefaultAnnualBorrowRatePercent;
        PairTradingDefaults.ValidateCostParameters(oneWayCostBps, annualBorrowRatePercent);
        ValidateCostRateOverflowBound(oneWayCostBps, annualBorrowRatePercent);

        int lotSizeY = LotSizingKernel.ResolveLotSize(request.LotSizeYOverride, request.MarketProfileId);
        int lotSizeX = LotSizingKernel.ResolveLotSize(request.LotSizeXOverride, request.MarketProfileId);

        SpreadFormulaType spreadFormulaType = request.SpreadModel?.Formula ?? SpreadFormulaType.LogPriceResidual;
        ZScoreMethodType zScoreMethod = request.SpreadModel?.ZScoreMethod ?? ZScoreMethodType.StrictlyLagged;
        NeutralizationMode neutralizationMode = request.SpreadModel?.Neutralization ?? NeutralizationMode.CointegrationRatioNeutral;
        ISpreadFormula spreadFormula = PairSpreadZScoreFactory.CreateSpreadFormula(spreadFormulaType);

        MarketConventionsOptions? marketConventions = request.MarketConventions;
        int tradingDaysPerYear = PairSpreadZScoreFactory.ResolveTradingDaysPerYear(
            marketConventions?.AnnualizationMode ?? AnnualizationMode.Fixed252,
            request.MarketProfileId);
        BorrowDayCountBasis borrowDayCountBasis = marketConventions?.BorrowDayCountBasis ?? BorrowDayCountBasis.TradingDays252;
        decimal dividendWithholdingFactor = marketConventions?.DividendWithholdingFactor
            ?? PairTradingDefaults.DefaultDividendWithholdingFactor;

        List<DualPriceBar> barsY = new(alignedData.BacktestBarsY.Length);
        List<DualPriceBar> barsX = new(alignedData.BacktestBarsX.Length);
        FilterBarsByDateRange(alignedData, request.StartDate, request.EndDate, terminalExclusive, barsY, barsX, out int terminalIndex);
        if (diagnostics is not null)
        {
            ValidateObservedRouteDates(barsY, barsX);
        }

        List<string> warnings = new()
        {
            ShortConstraintAssumedAvailableWarning,
            SurvivorshipBiasUnmitigatedWarning,
        };
        if (request.OneWayCostBps is null)
        {
            warnings.Add(ParameterizedCostDefaultWarning);
        }

        if (request.AnnualBorrowRatePercent is null)
        {
            warnings.Add(ParameterizedBorrowDefaultWarning);
        }

        int totalBars = barsY.Count;
        // A one-session walk-forward fold has formation plus the terminal evidence slot,
        // but no preterminal OOS dates on which to create exposure or an order.
        if (totalBars < request.FormationLookbackDays + (walkForwardPass is null ? 1 : 0))
        {
            warnings.Add(InsufficientObservationsReason);
            DateOnly fallbackDate = totalBars > 0 ? barsY[0].TradingDate : DateOnly.MinValue;
            DateOnly fallbackEndDate = totalBars > 0 ? barsY[totalBars - 1].TradingDate : DateOnly.MinValue;
            PairBacktestResponse emptyResponse = CreateUnassessedResponse(
                alignedData.Pair,
                alignedData.SymbolY,
                alignedData.SymbolX,
                fallbackDate,
                fallbackEndDate,
                fallbackEndDate,
                fallbackEndDate,
                request.AllocatedGrossCapital,
                request.CapitalBaseMode,
                InsufficientObservationsReason,
                warnings.ToImmutableArray());
            return new PairBacktestTraceResult(emptyResponse, ImmutableArray<PairBacktestBarTrace>.Empty);
        }

        int formationEndIndex = request.FormationLookbackDays - 1;
        int tradingStartIndex = formationEndIndex + 1;
        int tradingEndIndex = walkForwardPass is not null
            ? totalBars - 1
            : Math.Min(totalBars - 1, formationEndIndex + request.TradingPeriodDays);

        HedgeModelOptions? hedgeModel = request.HedgeModel;
        HedgeEstimationMethod hedgeMethod = hedgeModel?.Method ?? HedgeEstimationMethod.StaticFormationOls;
        double intercept = 0.0;
        double hedgeRatio = 1.0;
        Kalman2StateInitResult? kalmanInitResult = null;
        bool entryGateAllowed = true;

        if (hedgeMethod == HedgeEstimationMethod.KalmanFilter2State)
        {
            Kalman2StateInitResult kInit = PairHedgeEstimatorFactory.InitializeKalmanOnFormation(
                barsY,
                barsX,
                formationEndIndex,
                spreadFormula,
                hedgeModel!,
                cancellationToken);
            kalmanInitResult = kInit;
            if (kInit.IsSuccess)
            {
                intercept = kInit.Alpha;
                hedgeRatio = kInit.Beta;
            }
            else
            {
                // Block new entries on Kalman init / MLE non-convergence; never fall back to default delta.
                entryGateAllowed = false;
                if (!string.IsNullOrEmpty(kInit.FailureReason))
                {
                    AddUniqueWarning(warnings, kInit.FailureReason);
                }
            }
        }
        else if (hedgeMethod == HedgeEstimationMethod.StaticFormationOls && spreadFormula.RequiresFormationRegression)
        {
            if (!TryEstimateFormationOls(barsY, barsX, formationEndIndex, spreadFormula, out intercept, out hedgeRatio))
            {
                warnings.Add(FormationRegressionFailedReason);
                PairBacktestResponse failedResponse = CreateUnassessedResponse(
                    alignedData.Pair,
                    alignedData.SymbolY,
                    alignedData.SymbolX,
                    barsY[0].TradingDate,
                    barsY[formationEndIndex].TradingDate,
                    barsY[tradingStartIndex].TradingDate,
                    barsY[tradingEndIndex].TradingDate,
                    request.AllocatedGrossCapital,
                    request.CapitalBaseMode,
                    FormationRegressionFailedReason,
                    warnings.ToImmutableArray());
                return new PairBacktestTraceResult(failedResponse, ImmutableArray<PairBacktestBarTrace>.Empty);
            }
        }
        else if (!HasSufficientObservedFormationBars(barsY, barsX, formationEndIndex))
        {
            warnings.Add(FormationRegressionFailedReason);
            PairBacktestResponse failedResponse = CreateUnassessedResponse(
                alignedData.Pair,
                alignedData.SymbolY,
                alignedData.SymbolX,
                barsY[0].TradingDate,
                barsY[formationEndIndex].TradingDate,
                barsY[tradingStartIndex].TradingDate,
                barsY[tradingEndIndex].TradingDate,
                request.AllocatedGrossCapital,
                request.CapitalBaseMode,
                FormationRegressionFailedReason,
                warnings.ToImmutableArray());
            return new PairBacktestTraceResult(failedResponse, ImmutableArray<PairBacktestBarTrace>.Empty);
        }

        double? marketBetaY = null;
        double? marketBetaX = null;
        if (neutralizationMode == NeutralizationMode.MarketBetaNeutral)
        {
            bool hasBenchmark = !string.IsNullOrWhiteSpace(request.SpreadModel?.BenchmarkSymbol)
                                && !benchmarkBars.IsEmpty;
            DateOnly formationCutoff = barsY[formationEndIndex].TradingDate;
            string? benchmarkSymbol = diagnosticBenchmark?.CanonicalSymbol;
            string? benchmarkFailure = diagnosticBenchmark?.UnavailableReason;
            ReadOnlySpan<DualPriceBar> formationBenchmark = benchmarkBars;
            if (diagnostics is not null)
            {
                if (!TickerSymbol.TryCanonicalizeNonSynthetic(request.SpreadModel?.BenchmarkSymbol, out string expected)
                    || !string.Equals(expected, benchmarkSymbol, StringComparison.Ordinal))
                {
                    benchmarkFailure ??= PairCausalDiagnosticsSession.BenchmarkIdentityMismatch;
                    hasBenchmark = false;
                }
                else if (benchmarkFailure is not null)
                {
                    hasBenchmark = false;
                }
                else if (!TryTakeBenchmarkFormation(benchmarkBars, formationCutoff, out int observedPrefixLength))
                {
                    benchmarkFailure = PairRiskEvaluator.BenchmarkDataUnacquiredReason;
                    hasBenchmark = false;
                }
                else
                {
                    formationBenchmark = benchmarkBars[..observedPrefixLength];
                }
            }

            if (hasBenchmark && PairRiskEvaluator.TryEstimateMarketBetas(
                    barsY, barsX, formationEndIndex + 1, formationBenchmark,
                    request.FormationLookbackDays, out double estBetaY, out double estBetaX,
                    out benchmarkFailure))
            {
                if (LotSizingKernel.TryResolveMarketBetaNotionalRatio(estBetaY, estBetaX, out _, out _,
                    useSharedNarrowing: diagnostics is not null))
                {
                    marketBetaY = estBetaY;
                    marketBetaX = estBetaX;
                    benchmarkFailure = null;
                }
                else
                {
                    benchmarkFailure = PairTradingReasonCodes.MarketBetaNeutralInfeasible;
                }
            }

            if (!marketBetaY.HasValue || !marketBetaX.HasValue)
            {
                // Benchmark uncertainty is never a new exit or regime transition.
                entryGateAllowed = false;
                AddUniqueWarning(warnings, PairTradingReasonCodes.MarketBetaNeutralInfeasible);
                benchmarkFailure ??= PairRiskEvaluator.BenchmarkDataUnacquiredReason;
            }

            diagnostics?.RecordBenchmark(benchmarkSymbol, formationCutoff, marketBetaY, marketBetaX, benchmarkFailure);
        }

        SimulationConfig simConfig = new(
            UsePhase2SpreadOptions: request.SpreadModel is not null,
            SpreadFormula: spreadFormula,
            ZScoreMethod: zScoreMethod,
            NeutralizationMode: neutralizationMode,
            MarketBetaY: marketBetaY,
            MarketBetaX: marketBetaX,
            EntryGateAllowed: entryGateAllowed,
            TradingDaysPerYear: tradingDaysPerYear,
            BorrowDayCountBasis: borrowDayCountBasis,
            DividendWithholdingFactor: dividendWithholdingFactor,
            HedgeModel: hedgeModel,
            KalmanInitResult: kalmanInitResult,
            UseSharedFinancialNarrowing: diagnostics is not null || walkForwardPass is not null);

        if (walkForwardPass is not null && !entryGateAllowed)
        {
            var unavailable = HonestValue<decimal?>.Unassessed(FormationRegressionFailedReason);
            terminalResult = new(terminalExclusive!.Value, null, ImmutableArray<PairTradeRecord>.Empty,
                unavailable, unavailable, null);
            return null;
        }

        bool terminalDelayedClose = terminalScope?.FillKind == PairTerminalFillKind.DelayedClose;
        TerminalAdmission? terminalAdmission = null;
        if (terminalScope is { } scope && terminalIndex >= 0 && tradingEndIndex == barsY.Count - 1
            && (!terminalDelayedClose || request.IncludeDelayedCloseRobustnessTest))
        {
            DualPriceBar terminalY = alignedData.BacktestBarsY[terminalIndex];
            DualPriceBar terminalX = alignedData.BacktestBarsX[terminalIndex];
            terminalAdmission = new(scope, terminalY, terminalX);
        }

        if (walkForwardPass is not null)
        {
            walkForwardPass.Started = true;
        }

        SimulationOutput primarySim = RunCoreSimulation(
            request,
            barsY,
            barsX,
            tradingStartIndex,
            tradingEndIndex,
            intercept,
            hedgeRatio,
            lotSizeY,
            lotSizeX,
            oneWayCostBps,
            annualBorrowRatePercent,
            simConfig,
            useCloseExecution: terminalDelayedClose && request.IncludeDelayedCloseRobustnessTest,
            captureTrace: terminalExclusive is null,
            captureWarnings: terminalExclusive is null,
            unresolvedTerminalDate: terminalExclusive,
            terminalAdmission: terminalAdmission,
            cancellationToken,
            diagnostics,
            captureWalkForward: walkForwardPass is not null);

        if (terminalExclusive.HasValue)
        {
            // The diagnostic is the primary evaluated prefix only, not a replacement
            // for the public full response or its robustness and cost-grid simulations.
            terminalResult = primarySim.TerminalResult ?? throw new InvalidOperationException("Missing terminal prefix result.");
            return null;
        }

        for (int i = 0; i < primarySim.Warnings.Length; i++)
        {
            AddUniqueWarning(warnings, primarySim.Warnings[i]);
        }

        if (primarySim.ForcedCloseApplied)
        {
            AddUniqueWarning(warnings, EndOfBacktestForcedCloseReason);
        }

        HonestValue<double?> delayedCloseReturn = HonestValue<double?>.NotApplicable(DelayedCloseNotRequestedReason);
        if (request.IncludeDelayedCloseRobustnessTest)
        {
            SimulationOutput delayedSim = RunCoreSimulation(
                request,
                barsY,
                barsX,
                tradingStartIndex,
                tradingEndIndex,
                intercept,
                hedgeRatio,
                lotSizeY,
                lotSizeX,
                oneWayCostBps,
                annualBorrowRatePercent,
                simConfig,
                useCloseExecution: true,
                captureTrace: false,
                captureWarnings: false,
                unresolvedTerminalDate: null,
                terminalAdmission: null,
                cancellationToken);
            delayedCloseReturn = delayedSim.Metrics.NetReturnRatio;
        }

        ImmutableArray<PairCostSensitivityCell>.Builder gridBuilder =
            ImmutableArray.CreateBuilder<PairCostSensitivityCell>(
                PairTradingDefaults.SensitivityOneWayCostBps.Length
                * PairTradingDefaults.SensitivityAnnualBorrowRatesPercent.Length);

        foreach (double gridCostBps in PairTradingDefaults.SensitivityOneWayCostBps)
        {
            foreach (double gridBorrowRate in PairTradingDefaults.SensitivityAnnualBorrowRatesPercent)
            {
                cancellationToken.ThrowIfCancellationRequested();

                SimulationOutput gridSim = RunCoreSimulation(
                    request,
                    barsY,
                    barsX,
                    tradingStartIndex,
                    tradingEndIndex,
                    intercept,
                    hedgeRatio,
                    lotSizeY,
                    lotSizeX,
                    gridCostBps,
                    gridBorrowRate,
                    simConfig,
                    useCloseExecution: false,
                    captureTrace: false,
                    captureWarnings: false,
                    unresolvedTerminalDate: null,
                    terminalAdmission: null,
                    cancellationToken);

                gridBuilder.Add(new PairCostSensitivityCell(
                    OneWayCostBps: gridCostBps,
                    AnnualBorrowRatePercent: gridBorrowRate,
                    NetTotalPnl: gridSim.Metrics.NetTotalPnl,
                    NetReturnRatio: gridSim.Metrics.NetReturnRatio,
                    NetSharpeRatio: gridSim.Metrics.NetSharpeRatio));
            }
        }

        HonestValue<decimal?>? breakEvenBps = null;
        if (request.IncludeBreakEvenCost)
        {
            bool costDependentThreshold = request.OptimalThreshold is { Method: not OptimalThresholdMethod.None, ApplyCausallyToBacktest: true };
            decimal totalBorrowCost = primarySim.TotalBorrowCost;
            decimal grossTotalPnl = primarySim.Metrics.GrossTotalPnl.Value ?? 0m;
            breakEvenBps = PairBacktestMetricsCalculator.ComputeBreakEvenOneWayCostBps(
                grossTotalPnl,
                totalBorrowCost,
                primarySim.TotalTradedNotional,
                costDependentThreshold);
        }

        BertramThresholdResult? optimalThreshold = null;
        if (request.OptimalThreshold is { Method: not OptimalThresholdMethod.None } opt)
        {
            double[] formationResiduals = new double[formationEndIndex + 1];
            bool allFiniteResiduals = true;
            for (int i = 0; i <= formationEndIndex; i++)
            {
                double val = simConfig.SpreadFormula.ComputeSpread(
                    barsY[i].ForwardAdjustedClose,
                    barsX[i].ForwardAdjustedClose,
                    intercept,
                    hedgeRatio);
                if (!double.IsFinite(val))
                {
                    allFiniteResiduals = false;
                    break;
                }

                formationResiduals[i] = val;
            }

            if (allFiniteResiduals)
            {
                OuHalfLifeResult ouResult = OuHalfLifeKernel.Estimate(formationResiduals);
                optimalThreshold = BertramThresholdKernel.ComputeOptimalThreshold(
                    opt.Method,
                    simConfig.SpreadFormula.FormulaType,
                    ouResult,
                    hedgeRatio,
                    opt.OneWayCostBpsOverride ?? oneWayCostBps,
                    opt.RiskFreeRateAnnualPercentOverride ?? request.RiskFreeRateAnnualPercent,
                    simConfig.TradingDaysPerYear,
                    request.BiasZ,
                    request.StopZ);
            }
        }

        PairBacktestResponse response = new(
            Pair: alignedData.Pair,
            SymbolY: alignedData.SymbolY,
            SymbolX: alignedData.SymbolX,
            FormationStartDate: barsY[0].TradingDate,
            FormationEndDate: barsY[formationEndIndex].TradingDate,
            TradingStartDate: barsY[tradingStartIndex].TradingDate,
            TradingEndDate: barsY[tradingEndIndex].TradingDate,
            AllocatedGrossCapital: request.AllocatedGrossCapital,
            CapitalBaseMode: request.CapitalBaseMode,
            TotalTrades: primarySim.Trades.Length,
            WinRate: primarySim.Metrics.WinRate,
            GrossTotalPnl: primarySim.Metrics.GrossTotalPnl,
            NetTotalPnl: primarySim.Metrics.NetTotalPnl,
            GrossReturnRatio: primarySim.Metrics.GrossReturnRatio,
            NetReturnRatio: primarySim.Metrics.NetReturnRatio,
            GrossSharpeRatio: primarySim.Metrics.GrossSharpeRatio,
            NetSharpeRatio: primarySim.Metrics.NetSharpeRatio,
            GrossSortinoRatio: primarySim.Metrics.GrossSortinoRatio,
            NetSortinoRatio: primarySim.Metrics.NetSortinoRatio,
            MaxDrawdownRatio: primarySim.Metrics.MaxDrawdownRatio,
            ProfitFactor: primarySim.Metrics.ProfitFactor,
            AnnualizedTurnover: primarySim.Metrics.AnnualizedTurnover,
            DelayedCloseNetReturnRatio: delayedCloseReturn,
            Trades: primarySim.Trades,
            CostSensitivityGrid: gridBuilder.MoveToImmutable(),
            Warnings: warnings.ToImmutableArray())
        {
            BreakEvenOneWayCostBps = breakEvenBps,
            OptimalThreshold = optimalThreshold,
        };

        return new PairBacktestTraceResult(response, primarySim.Traces);
    }

    /// <summary>
    /// Computes the fixed committed capital base for the selected mode.
    /// </summary>
    public static decimal ComputeCapitalBase(decimal allocatedGrossCapital, PairCapitalBaseMode mode) =>
        PairAccountingPrimitives.ComputeCapitalBase(allocatedGrossCapital, mode);

    /// <summary>
    /// Computes annualized Sharpe ratio with sample standard deviation (ddof = 1).
    /// </summary>
    public static HonestValue<double?> ComputeSharpeRatio(ReadOnlySpan<double> dailyReturns, double dailyRiskFreeRate) =>
        PairBacktestMetricsCalculator.ComputeSharpeRatio(dailyReturns, dailyRiskFreeRate);

    /// <summary>
    /// Computes annualized Rollinger-Hoffman Sortino ratio using the full observation count N
    /// as the target downside deviation denominator (never the negative-return count).
    /// </summary>
    public static HonestValue<double?> ComputeSortinoRatio(ReadOnlySpan<double> dailyReturns, double dailyMar) =>
        PairBacktestMetricsCalculator.ComputeSortinoRatio(dailyReturns, dailyMar);

    private static SimulationOutput RunCoreSimulation(
        PairBacktestRequest request,
        List<DualPriceBar> barsY,
        List<DualPriceBar> barsX,
        int tradingStartIndex,
        int tradingEndIndex,
        double intercept,
        double hedgeRatio,
        int lotSizeY,
        int lotSizeX,
        double oneWayCostBps,
        double annualBorrowRatePercent,
        SimulationConfig simConfig,
        bool useCloseExecution,
        bool captureTrace,
        bool captureWarnings,
        DateOnly? unresolvedTerminalDate,
        TerminalAdmission? terminalAdmission,
        CancellationToken cancellationToken,
        PairCausalDiagnosticsSession? diagnostics = null,
        bool captureWalkForward = false)
    {
        int totalNeeded = tradingEndIndex + 1;
        int tradingDays = tradingEndIndex - tradingStartIndex + 1;

        using PairSimulationWorkspace workspace = new(totalNeeded, tradingDays);
        Span<double> spreadSeries = workspace.SpreadSeries;

        IPairHedgeEstimator? hedgeEstimator = PairHedgeEstimatorFactory.CreatePerRunEstimator(
            simConfig.HedgeModel,
            simConfig.KalmanInitResult);
        bool isDynamicHedge = hedgeEstimator is not null && hedgeEstimator.IsDynamic;
        bool isKalmanHedge = hedgeEstimator is not null
                             && hedgeEstimator.Method == HedgeEstimationMethod.KalmanFilter2State;
        double? rebalanceDeadband = simConfig.HedgeModel?.RebalanceDeadband;

        if (!isDynamicHedge)
        {
            for (int i = 0; i < totalNeeded; i++)
            {
                double adjY = barsY[i].ForwardAdjustedClose;
                double adjX = barsX[i].ForwardAdjustedClose;
                if (barsY[i].IsObserved
                    && barsX[i].IsObserved
                    && double.IsFinite(adjY)
                    && double.IsFinite(adjX)
                    && adjY > 0.0
                    && adjX > 0.0)
                {
                    spreadSeries[i] = simConfig.UsePhase2SpreadOptions
                        ? simConfig.SpreadFormula.ComputeSpread(adjY, adjX, intercept, hedgeRatio)
                        : Math.Log(adjY) - (intercept + hedgeRatio * Math.Log(adjX));
                }
                else
                {
                    spreadSeries[i] = double.NaN;
                }
            }
        }
        else if (!isKalmanHedge)
        {
            // Rolling OLS / Rolling TLS: populate formation-period causal rolling spreads for lagged Z-score warmup.
            for (int i = 0; i < tradingStartIndex; i++)
            {
                HedgeEstimateResult formEst = hedgeEstimator!.EvaluateBar(i, barsY, barsX, simConfig.SpreadFormula);
                double adjY = barsY[i].ForwardAdjustedClose;
                double adjX = barsX[i].ForwardAdjustedClose;
                if (formEst.IsValid
                    && barsY[i].IsObserved
                    && barsX[i].IsObserved
                    && double.IsFinite(adjY)
                    && double.IsFinite(adjX)
                    && adjY > 0.0
                    && adjX > 0.0)
                {
                    spreadSeries[i] = simConfig.SpreadFormula.ComputeSpread(adjY, adjX, formEst.Intercept, formEst.HedgeRatio);
                }
                else
                {
                    spreadSeries[i] = double.NaN;
                }
            }

            for (int i = tradingStartIndex; i < totalNeeded; i++)
            {
                spreadSeries[i] = double.NaN;
            }
        }
        else
        {
            spreadSeries.Fill(double.NaN);
        }

        IZScoreEvaluator? zScoreEvaluator = !isKalmanHedge && simConfig.UsePhase2SpreadOptions
            ? PairSpreadZScoreFactory.CreateZScoreEvaluator(
                simConfig.ZScoreMethod,
                spreadSeries.Slice(0, tradingStartIndex))
            : null;

        // Accumulate all finite formation-period residuals without resetting at the trading boundary.
        // Per Phase 2 spec section 3.1, OLS-CUSUM is only active for StaticFormationOls.
        bool demeanCusumByFormationMean = !isDynamicHedge && !simConfig.SpreadFormula.RequiresFormationRegression;
        double cusumFormationMean = 0.0;
        if (demeanCusumByFormationMean)
        {
            double meanSum = 0.0;
            int meanCount = 0;
            for (int i = 0; i < tradingStartIndex; i++)
            {
                double val = spreadSeries[i];
                if (double.IsFinite(val))
                {
                    meanSum += val;
                    meanCount++;
                }
            }

            if (meanCount > 0)
            {
                cusumFormationMean = meanSum / meanCount;
            }
        }

        OlsCusumAccumulator cusumAccumulator = new(
            demeanCusumByFormationMean ? 1 : OlsCusumKernel.DefaultDegreesOfFreedom);
        if (!isDynamicHedge)
        {
            for (int i = 0; i < tradingStartIndex; i++)
            {
                double residual = demeanCusumByFormationMean
                    ? spreadSeries[i] - cusumFormationMean
                    : spreadSeries[i];
                cusumAccumulator.AddFinite(residual);
            }
        }

        decimal oneWayCostRate = simConfig.UseSharedFinancialNarrowing
            ? NormalizeResearchCostRate(oneWayCostBps, BasisPointsPerUnit, nameof(oneWayCostBps))
            : (decimal)oneWayCostBps / BasisPointsPerUnit;
        decimal annualBorrowRate = simConfig.UseSharedFinancialNarrowing
            ? NormalizeResearchCostRate(annualBorrowRatePercent, PercentPerUnit, nameof(annualBorrowRatePercent))
            : (decimal)annualBorrowRatePercent / PercentPerUnit;
        bool useCalendarBorrowBasis = simConfig.BorrowDayCountBasis == BorrowDayCountBasis.CalendarDays365;
        decimal borrowDayCountDenominator = useCalendarBorrowBasis
            ? PairTradingDefaults.CalendarDaysPerYear
            : DefaultBorrowDayCountDenominator;

        Span<decimal> grossEquities = workspace.GrossEquities;
        Span<decimal> netEquities = workspace.NetEquities;
        List<PairTradeRecord> trades = new();
        ImmutableArray<PairBacktestBarTrace>.Builder? traceBuilder = captureTrace
            ? ImmutableArray.CreateBuilder<PairBacktestBarTrace>(tradingDays)
            : null;

        var ledger = captureWalkForward ? ImmutableArray.CreateBuilder<PairWalkForwardMark>(tradingDays + 1) : null;

        PairRuntimeOrthogonalState state = PairRuntimeOrthogonalState.Initial;
        PendingOrder pendingOrder = PendingOrder.None;

        decimal realizedGrossPnl = 0m;
        decimal realizedNetPnl = 0m;
        decimal entryPriceY = 0m;
        decimal entryPriceX = 0m;
        decimal entryTransactionCost = 0m;
        decimal openTradeFractionalGrossPnl = 0m;
        decimal openTradeFractionalEntryCost = 0m;
        decimal openTradeRebalanceGrossPnl = 0m;
        decimal openTradeRebalanceTransactionCosts = 0m;
        int openTradeRebalanceCount = 0;
        decimal totalTradedNotional = 0m;
        decimal lastValidRawCloseY = FindLatestValidClose(barsY, tradingStartIndex - 1, out DateOnly? lastValuationDateY);
        decimal lastValidRawCloseX = FindLatestValidClose(barsX, tradingStartIndex - 1, out DateOnly? lastValuationDateX);
        DateOnly? lastBasisChangeY = null;
        DateOnly? lastBasisChangeX = null;
        DateOnly? lastHeldSplitFault = null;
        bool forcedCloseApplied = false;
        List<string>? simWarnings = null;
        bool canInitiateExposure = PairCausalDiagnosticsSession.CanInitiateExposure(simConfig.NeutralizationMode,
            simConfig.UseSharedFinancialNarrowing, simConfig.MarketBetaY.HasValue && simConfig.MarketBetaX.HasValue);
        // Rolling models do not have an approved fixed estimate for a like-for-like beta-drift comparison.
        double? monitorFormationBeta = (!isDynamicHedge && simConfig.SpreadFormula.RequiresFormationRegression)
            || (isKalmanHedge && simConfig.KalmanInitResult is { IsSuccess: true }) ? hedgeRatio : null;

        for (int t = tradingStartIndex; t <= tradingEndIndex; t++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int dayIdx = t - tradingStartIndex;
            DualPriceBar barY = barsY[t];
            DualPriceBar barX = barsX[t];
            decimal priorValidRawCloseY = lastValidRawCloseY;
            decimal priorValidRawCloseX = lastValidRawCloseX;

            // (-1). Causal ex-split / reverse-split held-position adjustment BEFORE dividends and open execution.
            bool splitDataFault = false;
            bool invalidSplitY = barY.IsObserved && (barY.SplitFactor <= 0m
                || (captureWalkForward && barY.SplitFactor != 1m && barY.RawOpen is not > 0m));
            bool invalidSplitX = barX.IsObserved && (barX.SplitFactor <= 0m
                || (captureWalkForward && barX.SplitFactor != 1m && barX.RawOpen is not > 0m));
            if (invalidSplitY || invalidSplitX)
            {
                splitDataFault = true;
                RecordSimWarning(ref simWarnings, captureWarnings, InvalidSplitFactorOrOverflowWarning);
                if (pendingOrder.Kind == PendingOrderKind.EnterLongSpread
                    || pendingOrder.Kind == PendingOrderKind.EnterShortSpread
                    || pendingOrder.Kind == PendingOrderKind.Rebalance)
                {
                    pendingOrder = PendingOrder.None;
                }

                if (state.PositionSide != PairPositionSide.Flat)
                {
                    if (captureWalkForward)
                    {
                        lastHeldSplitFault = barY.TradingDate;
                    }

                    state = state with
                    {
                        PendingExitPriority = PairPendingExitPriority.DataFaultEmergencyExit,
                    };
                    pendingOrder = new PendingOrder(
                        PendingOrderKind.Exit,
                        0,
                        0,
                        PairStateMachine.GetExitReasonCode(PairPendingExitPriority.DataFaultEmergencyExit),
                            CloseReservationWitness: pendingOrder.CloseReservationWitness);
                }
            }
            else
            {
                bool hasSplitY = barY.IsObserved && barY.SplitFactor != 1m;
                bool hasSplitX = barX.IsObserved && barX.SplitFactor != 1m;
                if (hasSplitY || hasSplitX)
                {
                    if (pendingOrder.Kind == PendingOrderKind.EnterLongSpread
                        || pendingOrder.Kind == PendingOrderKind.EnterShortSpread)
                    {
                        pendingOrder = PendingOrder.None;
                        RecordSimWarning(ref simWarnings, captureWarnings, PendingEntryCancelledOnExSplitDateWarning);
                    }
                    else if (pendingOrder.Kind == PendingOrderKind.Rebalance)
                    {
                        pendingOrder = PendingOrder.None;
                        RecordSimWarning(ref simWarnings, captureWarnings, PendingRebalanceCancelledOnExSplitDateWarning);
                    }

                    if (state.PositionSide != PairPositionSide.Flat)
                    {
                        if (!TryApplyHeldPositionSplitAdjustment(
                                ref state,
                                ref entryPriceY,
                                ref entryPriceX,
                                ref entryTransactionCost,
                                ref realizedGrossPnl,
                                ref realizedNetPnl,
                                ref openTradeFractionalGrossPnl,
                                ref openTradeFractionalEntryCost,
                                barY,
                                barX,
                                hasSplitY,
                                hasSplitX,
                                priorValidRawCloseY,
                                priorValidRawCloseX,
                                out bool fractionalSettled,
                                out bool zeroShareLegOccurred))
                        {
                            splitDataFault = true;
                            RecordSimWarning(ref simWarnings, captureWarnings, InvalidSplitFactorOrOverflowWarning);
                            state = state with
                            {
                                PendingExitPriority = PairPendingExitPriority.DataFaultEmergencyExit,
                            };
                            pendingOrder = new PendingOrder(
                                PendingOrderKind.Exit,
                                0,
                                0,
                                PairStateMachine.GetExitReasonCode(PairPendingExitPriority.DataFaultEmergencyExit),
                                    CloseReservationWitness: pendingOrder.CloseReservationWitness);
                        }
                        else
                        {
                            if (fractionalSettled)
                            {
                                RecordSimWarning(ref simWarnings, captureWarnings, SplitFractionalShareCashSettledWarning);
                            }

                            if (zeroShareLegOccurred)
                            {
                                state = state with
                                {
                                    PendingExitPriority = PairPendingExitPriority.DataFaultEmergencyExit,
                                };
                                pendingOrder = new PendingOrder(
                                    PendingOrderKind.Exit,
                                    0,
                                    0,
                                    ReverseSplitZeroSharesReason,
                                    CloseReservationWitness: pendingOrder.CloseReservationWitness);
                            }
                        }
                    }
                }
            }

            if (unresolvedTerminalDate.HasValue)
            {
                if (barY.IsObserved && barY.SplitFactor != 1m)
                {
                    lastBasisChangeY = barY.TradingDate;
                }

                if (barX.IsObserved && barX.SplitFactor != 1m)
                {
                    lastBasisChangeX = barX.TradingDate;
                }

                if (splitDataFault && state.PositionSide != PairPositionSide.Flat)
                {
                    lastHeldSplitFault = barY.TradingDate;
                }
            }

            if (barY.IsObserved && barY.RawClose > 0m)
            {
                lastValidRawCloseY = barY.RawClose;
                lastValuationDateY = barY.TradingDate;
            }

            if (barX.IsObserved && barX.RawClose > 0m)
            {
                lastValidRawCloseX = barX.RawClose;
                lastValuationDateX = barX.TradingDate;
            }

            // 0. Accrue ex-dividend-date raw dividends BEFORE morning open execution,
            // strictly for positions held across the prior trading day's close.
            if (state.PositionSide != PairPositionSide.Flat)
            {
                decimal dayDividends = PairAccountingPrimitives.ComputeDailyDividends(
                    state.PositionSide,
                    state.SharesY,
                    state.SharesX,
                    barY.RawDividend,
                    barX.RawDividend,
                    simConfig.DividendWithholdingFactor);
                if (dayDividends != 0m)
                {
                    state = state with
                    {
                        CumulativeNetDividends = state.CumulativeNetDividends + dayDividends,
                    };
                }
            }

            // 1. Execute scheduled order from bar t - 1 at bar t execution price (strictly causal).
            if (pendingOrder.Kind != PendingOrderKind.None && (!captureWalkForward || !lastHeldSplitFault.HasValue))
            {
                if (pendingOrder.Kind == PendingOrderKind.Exit && state.PositionSide != PairPositionSide.Flat)
                {
                    if (TryGetExitExecutionPrices(
                            barY,
                            barX,
                            state.SharesY,
                            state.SharesX,
                            priorValidRawCloseY,
                            priorValidRawCloseX,
                            useCloseExecution,
                            out decimal execY,
                            out decimal execX))
                    {
                        PairTradeRecord trade = PairAccountingPrimitives.ClosePosition(
                            trades.Count + 1,
                            state,
                            entryPriceY,
                            entryPriceX,
                            entryTransactionCost,
                            execY,
                            execX,
                            barY.TradingDate,
                            oneWayCostRate,
                            pendingOrder.ExitReason,
                            out decimal exitNotional);

                        realizedGrossPnl += trade.GrossPnl;
                        realizedNetPnl += trade.NetPnl;
                        totalTradedNotional += exitNotional;

                        trades.Add(IncludePriorOpenTradeActivity(trade, openTradeFractionalGrossPnl,
                            openTradeFractionalEntryCost, openTradeRebalanceGrossPnl, openTradeRebalanceTransactionCosts,
                            openTradeRebalanceCount));

                        int appliedCooldown = string.Equals(
                            pendingOrder.ExitReason,
                            PairStateMachine.MeanReversionExitTriggeredReason,
                            StringComparison.Ordinal)
                            ? 0
                            : request.CooldownTradingDays;

                        state = PairStateMachine.ApplyExitFill(appliedCooldown);
                        entryPriceY = 0m;
                        entryPriceX = 0m;
                        entryTransactionCost = 0m;
                        openTradeFractionalGrossPnl = 0m;
                        openTradeFractionalEntryCost = 0m;
                        openTradeRebalanceGrossPnl = 0m;
                        openTradeRebalanceTransactionCosts = 0m;
                        openTradeRebalanceCount = 0;
                        pendingOrder = PendingOrder.None;
                    }
                    // For Exit orders, retain pendingOrder so execution defers cleanly to the next tradable open.
                }
                else if ((pendingOrder.Kind == PendingOrderKind.EnterLongSpread
                          || pendingOrder.Kind == PendingOrderKind.EnterShortSpread)
                         && state.PositionSide == PairPositionSide.Flat)
                {
                    if (TryGetExecutionPrices(barY, barX, useCloseExecution, out decimal execY, out decimal execX))
                    {
                        PairPositionSide side = pendingOrder.Kind == PendingOrderKind.EnterLongSpread
                            ? PairPositionSide.LongYShortX
                            : PairPositionSide.ShortYLongX;

                        entryPriceY = execY;
                        entryPriceX = execX;
                        decimal entryNotional = PairAccountingPrimitives.ComputeLegNotional(
                            pendingOrder.SharesY,
                            execY,
                            pendingOrder.SharesX,
                            execX);
                        entryTransactionCost = PairAccountingPrimitives.ComputeTransactionCost(
                            entryNotional,
                            oneWayCostRate);
                        openTradeFractionalGrossPnl = 0m;
                        openTradeFractionalEntryCost = 0m;
                        openTradeRebalanceGrossPnl = 0m;
                        openTradeRebalanceTransactionCosts = 0m;
                        openTradeRebalanceCount = 0;
                        totalTradedNotional += entryNotional;

                        if (lastValidRawCloseY <= 0m)
                        {
                            lastValidRawCloseY = execY;
                        }

                        if (lastValidRawCloseX <= 0m)
                        {
                            lastValidRawCloseX = execX;
                        }

                        double entryBeta = pendingOrder.TargetHedgeRatio != 0.0
                            ? pendingOrder.TargetHedgeRatio
                            : hedgeRatio;

                        state = PairStateMachine.ApplyEntryFill(
                            side,
                            barY.TradingDate,
                            entryBeta,
                            pendingOrder.SharesY,
                            pendingOrder.SharesX);
                        pendingOrder = PendingOrder.None;
                    }
                    else
                    {
                        // Entry cannot execute if either leg is untradable at open; cancel pending entry.
                        pendingOrder = PendingOrder.None;
                    }
                }
                else if (pendingOrder.Kind == PendingOrderKind.Rebalance
                         && state.PositionSide != PairPositionSide.Flat)
                {
                    if (TryGetExecutionPrices(barY, barX, useCloseExecution, out decimal execY, out decimal execX))
                    {
                        RebalanceFillResult fill = PairRebalanceEvaluator.ApplyFill(
                            state.PositionSide,
                            state.SharesY,
                            state.SharesX,
                            entryPriceY,
                            entryPriceX,
                            entryTransactionCost,
                            pendingOrder.SharesY,
                            pendingOrder.SharesX,
                            execY,
                            execX,
                            oneWayCostRate);

                        entryPriceY = fill.NewEntryPriceY;
                        entryPriceX = fill.NewEntryPriceX;
                        entryTransactionCost = fill.NewEntryTransactionCost;
                        realizedGrossPnl = checked(realizedGrossPnl + fill.RealizedGrossPnlDelta);
                        realizedNetPnl = checked(realizedNetPnl + fill.RealizedNetPnlDelta);
                        openTradeRebalanceGrossPnl = checked(openTradeRebalanceGrossPnl + fill.PartialCloseGrossPnlDelta);
                        openTradeRebalanceTransactionCosts = checked(openTradeRebalanceTransactionCosts + fill.PartialCloseTransactionCostDelta);
                        openTradeRebalanceCount++;
                        totalTradedNotional = checked(totalTradedNotional + fill.TradedNotional);

                        state = state with
                        {
                            SharesY = fill.NewSharesY,
                            SharesX = fill.NewSharesX,
                            EntryHedgeRatio = pendingOrder.TargetHedgeRatio,
                        };
                    }

                    // Rebalance executes on T+1 open or is cancelled for that day only (never deferred).
                    pendingOrder = PendingOrder.None;
                }
            }

            decimal evalCloseY = barY.RawClose > 0m ? barY.RawClose : lastValidRawCloseY;
            decimal evalCloseX = barX.RawClose > 0m ? barX.RawClose : lastValidRawCloseX;

            // 2. Accrue daily short-leg borrow cost while open (252 trading-day or 365 calendar-day basis).
            if (state.PositionSide != PairPositionSide.Flat)
            {
                int elapsedBorrowDays = useCalendarBorrowBasis && t > 0 && state.EntryDate != barY.TradingDate
                    ? Math.Max(1, barY.TradingDate.DayNumber - barsY[t - 1].TradingDate.DayNumber)
                    : 1;

                decimal dayBorrowCost = PairAccountingPrimitives.ComputeDailyBorrowCost(
                    state.PositionSide,
                    state.SharesY,
                    state.SharesX,
                    evalCloseY,
                    evalCloseX,
                    annualBorrowRate,
                    borrowDayCountDenominator,
                    elapsedBorrowDays);

                if (dayBorrowCost != 0m)
                {
                    state = state with
                    {
                        CumulativeBorrowCost = state.CumulativeBorrowCost + dayBorrowCost,
                    };
                }
            }

            // 3. Evaluate causal hedge ratio, Z-score, OLS-CUSUM (static only), lot sizing, FSM, and deadband rebalance using strictly F_t.
            HonestValue<double?> zScore;
            bool isRegimeBroken = false;
            bool hasDataFault;
            double currentBeta = hedgeRatio;
            bool hasValidCurrentBeta = true;
            double? observedKalmanSpread = null;

            if (!isDynamicHedge)
            {
                ReadOnlySpan<double> causalSpread = spreadSeries.Slice(0, t + 1);
                LaggedZScoreSnapshot zSnapshot = zScoreEvaluator is not null
                    ? zScoreEvaluator.EvaluateAt(barY.TradingDate, causalSpread, t, request.ZScoreWindow)
                    : LaggedZScoreKernel.ComputeAt(
                        barY.TradingDate,
                        causalSpread,
                        t,
                        request.ZScoreWindow,
                        ZScoreWindowMode.StrictlyLagged);
                zScore = zSnapshot.ZScore;

                double cusumResidual = demeanCusumByFormationMean
                    ? spreadSeries[t] - cusumFormationMean
                    : spreadSeries[t];
                cusumAccumulator.AddFinite(cusumResidual);

                OlsCusumResult cusumResult = cusumAccumulator.Evaluate();
                isRegimeBroken = cusumResult.IsRegimeBroken;
                hasDataFault = splitDataFault || !double.IsFinite(spreadSeries[t]) || barY.RawClose <= 0m || barX.RawClose <= 0m;
            }
            else
            {
                HedgeEstimateResult estimate = hedgeEstimator!.EvaluateBar(t, barsY, barsX, simConfig.SpreadFormula);
                hasValidCurrentBeta = estimate.IsValid && double.IsFinite(estimate.HedgeRatio);
                if (hasValidCurrentBeta)
                {
                    currentBeta = estimate.HedgeRatio;
                }

                if (estimate.HasDataFault && !string.IsNullOrEmpty(estimate.FailureReason))
                {
                    RecordSimWarning(ref simWarnings, captureWarnings, estimate.FailureReason);
                }

                if (isKalmanHedge)
                {
                    observedKalmanSpread = estimate.DirectSpread;
                    zScore = estimate.DirectZScore
                        ?? HonestValue<double?>.Unassessed(estimate.FailureReason ?? PairTradingReasonCodes.KalmanStateDiverged);

                    bool invalidObservedRawClose = (barY.IsObserved && barY.RawClose <= 0m)
                                                   || (barX.IsObserved && barX.RawClose <= 0m);
                    hasDataFault = splitDataFault || estimate.HasDataFault || invalidObservedRawClose;
                }
                else
                {
                    double adjY = barY.ForwardAdjustedClose;
                    double adjX = barX.ForwardAdjustedClose;
                    bool bothObservedPositive = barY.IsObserved
                                                && barX.IsObserved
                                                && double.IsFinite(adjY)
                                                && double.IsFinite(adjX)
                                                && adjY > 0.0
                                                && adjX > 0.0;

                    if (estimate.IsValid && bothObservedPositive)
                    {
                        spreadSeries[t] = simConfig.SpreadFormula.ComputeSpread(adjY, adjX, estimate.Intercept, estimate.HedgeRatio);
                        ReadOnlySpan<double> causalSpread = spreadSeries.Slice(0, t + 1);
                        LaggedZScoreSnapshot zSnapshot = zScoreEvaluator is not null
                            ? zScoreEvaluator.EvaluateAt(barY.TradingDate, causalSpread, t, request.ZScoreWindow)
                            : LaggedZScoreKernel.ComputeAt(
                                barY.TradingDate,
                                causalSpread,
                                t,
                                request.ZScoreWindow,
                                ZScoreWindowMode.StrictlyLagged);
                        zScore = zSnapshot.ZScore;
                    }
                    else
                    {
                        spreadSeries[t] = double.NaN;
                        string unassessedReason = !estimate.IsValid && !string.IsNullOrEmpty(estimate.FailureReason)
                            ? estimate.FailureReason
                            : PairTradingReasonCodes.MissingObservation;
                        zScore = HonestValue<double?>.Unassessed(unassessedReason);
                    }

                    bool invalidObservedRawClose = (barY.IsObserved && barY.RawClose <= 0m)
                                                   || (barX.IsObserved && barX.RawClose <= 0m);
                    hasDataFault = splitDataFault || estimate.HasDataFault || invalidObservedRawClose;
                }
            }

            bool observesDiagnostics = diagnostics?.Observes == true;
            double observedSpread = observesDiagnostics || ledger is not null
                ? (isKalmanHedge ? observedKalmanSpread ?? double.NaN : spreadSeries[t])
                : double.NaN;
            if (observesDiagnostics)
            {
                diagnostics!.Observe(barY, barX, hasDataFault, hasValidCurrentBeta ? currentBeta : null,
                    monitorFormationBeta, double.IsFinite(observedSpread) ? observedSpread : null);
            }

            LotSizingResult? lotResult = null;
            if (hasValidCurrentBeta && canInitiateExposure)
            {
                if (simConfig.UsePhase2SpreadOptions || simConfig.UseSharedFinancialNarrowing)
                {
                    lotResult = LotSizingKernel.ComputeWithSizingPolicy(
                        barY.RawClose,
                        barX.RawClose,
                        currentBeta,
                        request.AllocatedGrossCapital,
                        simConfig.SpreadFormula.FormulaType,
                        simConfig.NeutralizationMode,
                        out string? sizingWarning,
                        marketBetaY: simConfig.MarketBetaY,
                        marketBetaX: simConfig.MarketBetaX,
                        lotSizeY: lotSizeY,
                        lotSizeX: lotSizeX,
                        useSharedNarrowing: simConfig.UseSharedFinancialNarrowing);

                    if (sizingWarning is not null)
                    {
                        RecordSimWarning(ref simWarnings, captureWarnings, sizingWarning);
                    }
                }
                else
                {
                    lotResult = LotSizingKernel.Compute(
                        barY.RawClose,
                        barX.RawClose,
                        currentBeta,
                        request.AllocatedGrossCapital,
                        lotSizeY,
                        lotSizeX);
                }
            }

            bool passedLotSizing = lotResult is { PassedRoundingCheck: true }
                                   && simConfig.EntryGateAllowed
                                   && hasValidCurrentBeta;

            PairFsmEvaluationInput fsmInput = new(
                TradingDate: barY.TradingDate,
                IsStrategyEnabled: true,
                HasSufficientData: zScore.HasValue,
                HasDataFault: hasDataFault,
                IsRegimeBroken: isRegimeBroken,
                BothLegsTradableNextOpen: true,
                PassedLotSizing: passedLotSizing,
                ZScore: zScore,
                EntryZ: request.EntryZ,
                ExitZ: request.ExitZ,
                StopZ: request.StopZ,
                BiasZ: request.BiasZ,
                MaxHoldingTradingDays: request.MaxHoldingTradingDays,
                CooldownTradingDays: request.CooldownTradingDays,
                CurrentState: state);

            PairFsmTransition transition = PairStateMachine.Evaluate(fsmInput);
            state = transition.NextState;

            if (transition.Action == PairFsmAction.ScheduleLongSpreadEntry && lotResult is not null)
            {
                pendingOrder = new PendingOrder(
                    PendingOrderKind.EnterLongSpread,
                    lotResult.SharesY,
                    lotResult.SharesX,
                    string.Empty,
                    currentBeta);
            }
            else if (transition.Action == PairFsmAction.ScheduleShortSpreadEntry && lotResult is not null)
            {
                pendingOrder = new PendingOrder(
                    PendingOrderKind.EnterShortSpread,
                    lotResult.SharesY,
                    lotResult.SharesX,
                    string.Empty,
                    currentBeta);
            }
            else if (transition.Action == PairFsmAction.ExecutePendingExit
                     || transition.Action == PairFsmAction.ScheduleExit
                     || transition.Action == PairFsmAction.EscalatePendingExit
                     || (transition.Action == PairFsmAction.HaltRegimeBreak
                         && state.PositionSide != PairPositionSide.Flat))
            {
                string exitReason = pendingOrder.Kind == PendingOrderKind.Exit
                                    && string.Equals(pendingOrder.ExitReason, ReverseSplitZeroSharesReason, StringComparison.Ordinal)
                    ? ReverseSplitZeroSharesReason
                    : MapPriorityToExitReason(transition.EffectiveExitPriority);
                DateOnly? closeReservationWitness = pendingOrder.CloseReservationWitness;
                if (unresolvedTerminalDate.HasValue && pendingOrder.Kind != PendingOrderKind.Exit
                    && barY.IsObserved && barX.IsObserved && barY.RawClose > 0m && barX.RawClose > 0m)
                {
                    // Both observed closes support a new decision at this paired close.
                    // An existing risk exit keeps its original witness (including none).
                    closeReservationWitness = barY.TradingDate;
                }

                pendingOrder = new PendingOrder(PendingOrderKind.Exit, 0, 0, exitReason, CloseReservationWitness: closeReservationWitness);
            }

            if (rebalanceDeadband.HasValue && canInitiateExposure)
            {
                RebalanceEvaluationResult rebalanceEval = PairRebalanceEvaluator.EvaluateWithSizingPolicy(
                    transition: transition,
                    currentState: state,
                    hasPendingOrder: pendingOrder.Kind != PendingOrderKind.None,
                    hasDataFault: hasDataFault,
                    rebalanceDeadband: rebalanceDeadband,
                    hasValidEstimatedBeta: hasValidCurrentBeta,
                    estimatedBeta: currentBeta,
                    evalCloseY: evalCloseY,
                    evalCloseX: evalCloseX,
                    allocatedGrossCapital: request.AllocatedGrossCapital,
                    spreadFormulaType: simConfig.SpreadFormula.FormulaType,
                    neutralizationMode: simConfig.NeutralizationMode,
                    marketBetaY: simConfig.MarketBetaY,
                    marketBetaX: simConfig.MarketBetaX,
                    lotSizeY: lotSizeY,
                    lotSizeX: lotSizeX,
                    usePhase2SpreadOptions: simConfig.UsePhase2SpreadOptions,
                    useSharedNarrowing: simConfig.UseSharedFinancialNarrowing);

                if (rebalanceEval.WarningCode is not null)
                {
                    RecordSimWarning(ref simWarnings, captureWarnings, rebalanceEval.WarningCode);
                }

                if (rebalanceEval.ShouldScheduleRebalance)
                {
                    pendingOrder = new PendingOrder(
                        PendingOrderKind.Rebalance,
                        rebalanceEval.TargetSharesY,
                        rebalanceEval.TargetSharesX,
                        string.Empty,
                        rebalanceEval.TargetHedgeRatio);
                }
            }

            // 4. Mark-to-market equity at bar t close using carry-forward valid close prices.
            decimal unrealizedPricePnl = PairAccountingPrimitives.ComputeUnrealizedPricePnl(
                state.PositionSide,
                state.SharesY,
                state.SharesX,
                entryPriceY,
                entryPriceX,
                evalCloseY,
                evalCloseX);

            decimal grossEquity = realizedGrossPnl + unrealizedPricePnl + state.CumulativeNetDividends;
            decimal netEquity = realizedNetPnl
                                + unrealizedPricePnl
                                + state.CumulativeNetDividends
                                - (state.PositionSide != PairPositionSide.Flat ? entryTransactionCost : 0m)
                                - state.CumulativeBorrowCost;

            // 5. Force-close any remaining open position at final trading bar close.
            if (unresolvedTerminalDate is null && t == tradingEndIndex && state.PositionSide != PairPositionSide.Flat)
            {
                PairTradeRecord forcedTrade = PairAccountingPrimitives.ClosePosition(
                    trades.Count + 1,
                    state,
                    entryPriceY,
                    entryPriceX,
                    entryTransactionCost,
                    evalCloseY,
                    evalCloseX,
                    barY.TradingDate,
                    oneWayCostRate,
                    EndOfBacktestForcedCloseReason,
                    out decimal exitNotional);

                realizedGrossPnl += forcedTrade.GrossPnl;
                realizedNetPnl += forcedTrade.NetPnl;
                totalTradedNotional += exitNotional;
                forcedCloseApplied = true;

                trades.Add(IncludePriorOpenTradeActivity(forcedTrade, openTradeFractionalGrossPnl,
                    openTradeFractionalEntryCost, openTradeRebalanceGrossPnl, openTradeRebalanceTransactionCosts,
                    openTradeRebalanceCount));

                grossEquity = realizedGrossPnl;
                netEquity = realizedNetPnl;
                state = PairStateMachine.ApplyExitFill(request.CooldownTradingDays);
                entryPriceY = 0m;
                entryPriceX = 0m;
                entryTransactionCost = 0m;
                openTradeFractionalGrossPnl = 0m;
                openTradeFractionalEntryCost = 0m;
                openTradeRebalanceGrossPnl = 0m;
                openTradeRebalanceTransactionCosts = 0m;
                openTradeRebalanceCount = 0;
                pendingOrder = PendingOrder.None;
            }

            grossEquities[dayIdx] = grossEquity;
            netEquities[dayIdx] = netEquity;

            if (ledger is not null)
            {
                bool known = barY.IsObserved && barX.IsObserved && barY.RawClose > 0m && barX.RawClose > 0m
                    && double.IsFinite(observedSpread) && !hasDataFault && !lastHeldSplitFault.HasValue;
                ledger.Add(new(barY.TradingDate, known ? netEquity : null));
            }

            if (traceBuilder is not null)
            {
                traceBuilder.Add(new PairBacktestBarTrace(
                    TradingDate: barY.TradingDate,
                    ZScore: zScore,
                    FsmState: transition.State,
                    FsmAction: transition.Action,
                    GrossEquity: grossEquity,
                    NetEquity: netEquity));
            }
        }

        if (unresolvedTerminalDate is { } terminalDate)
        {
            PairUnresolvedTerminalInventory? unresolved = null;
            PairProvenTerminalFill? terminalFill = null;
            if (state.PositionSide != PairPositionSide.Flat && (state.SharesY > 0 || state.SharesX > 0))
            {
                bool heldBasisKnown = !lastHeldSplitFault.HasValue
                    || (state.EntryDate is { } entryDate && entryDate > lastHeldSplitFault.Value);
                if (heldBasisKnown && pendingOrder.Kind == PendingOrderKind.Exit
                    && pendingOrder.CloseReservationWitness is { } scheduled && terminalAdmission is { } admitted
                    && admitted.Scope.Plan.HasEarlierSession(scheduled)
                    && TryApplyProvenTerminalExit(admitted, scheduled, pendingOrder.ExitReason, trades.Count + 1,
                        state, entryPriceY, entryPriceX, entryTransactionCost, oneWayCostRate,
                        simConfig.DividendWithholdingFactor, openTradeFractionalGrossPnl, openTradeFractionalEntryCost,
                        openTradeRebalanceGrossPnl, openTradeRebalanceTransactionCosts, openTradeRebalanceCount,
                        out PairTradeRecord? terminalTrade, out terminalFill))
                {
                    trades.Add(terminalTrade!);
                }
                else
                {
                    // No trade: continue to report only independently valid prefix marks.
                    bool basisAvailable = heldBasisKnown
                        && (state.SharesY == 0 || !lastBasisChangeY.HasValue || lastValuationDateY >= lastBasisChangeY)
                        && (state.SharesX == 0 || !lastBasisChangeX.HasValue || lastValuationDateX >= lastBasisChangeX);
                    unresolved = BuildUnresolvedTerminalInventory(state, entryPriceY, entryPriceX,
                        entryTransactionCost, lastValidRawCloseY, lastValidRawCloseX,
                        lastValuationDateY, lastValuationDateX, pendingOrder.Kind == PendingOrderKind.Exit, basisAvailable);
                }
            }

            if (ledger is not null)
            {
                decimal? terminalNet = null;
                if (terminalFill is not null)
                {
                    terminalNet = checked(realizedNetPnl + terminalFill.NetRealizedIncrement);
                }
                else if (state.PositionSide == PairPositionSide.Flat && !lastHeldSplitFault.HasValue
                    && terminalAdmission is { } flat && flat.Scope.Registry.TryGetPrices(
                        flat.Scope.Snapshot, flat.Scope.Plan, flat.Scope.FillKind, flat.LegY, flat.LegX, out _, out _))
                {
                    // An observed terminal date with proven flat cash adds no PnL. Nothing is
                    // marked or executed on the terminal when the evidence or exact cash is missing.
                    terminalNet = realizedNetPnl;
                }

                ledger.Add(new(terminalDate, terminalNet));
            }

            PairTerminalRunResult terminalResult = new(
                terminalDate, tradingDays == 0 ? null : barsY[tradingEndIndex].TradingDate, trades.ToImmutableArray(),
                HonestValue<decimal?>.Calculated(realizedGrossPnl),
                HonestValue<decimal?>.Calculated(realizedNetPnl), unresolved, terminalFill)
            {
                WalkForwardMarks = ledger is null ? ImmutableArray<PairWalkForwardMark>.Empty : ledger.MoveToImmutable(),
            };
            return new SimulationOutput(null, ImmutableArray<PairTradeRecord>.Empty, ImmutableArray<PairBacktestBarTrace>.Empty,
                false, ImmutableArray<string>.Empty, terminalResult);
        }

        decimal capitalBase = ComputeCapitalBase(request.AllocatedGrossCapital, request.CapitalBaseMode);
        BacktestMetrics metrics = PairBacktestMetricsCalculator.ComputeMetrics(
            grossEquities,
            netEquities,
            workspace.GrossReturns,
            workspace.NetReturns,
            trades,
            capitalBase,
            totalTradedNotional,
            request.RiskFreeRateAnnualPercent);

        if (simConfig.TradingDaysPerYear != PairTradingDefaults.UsEquitiesTradingDaysPerYear)
        {
            metrics = ReannualizeMetrics(
                metrics,
                workspace.GrossReturns.Slice(0, tradingDays),
                workspace.NetReturns.Slice(0, tradingDays),
                capitalBase,
                totalTradedNotional,
                request.RiskFreeRateAnnualPercent,
                simConfig.TradingDaysPerYear);
        }

        decimal totalBorrowCost = state.CumulativeBorrowCost;
        for (int i = 0; i < trades.Count; i++)
        {
            totalBorrowCost = checked(totalBorrowCost + trades[i].BorrowCosts);
        }

        return new SimulationOutput(
            LegacyMetrics: metrics,
            Trades: trades.ToImmutableArray(),
            Traces: traceBuilder is not null
                ? traceBuilder.MoveToImmutable()
                : ImmutableArray<PairBacktestBarTrace>.Empty,
            ForcedCloseApplied: forcedCloseApplied,
            Warnings: simWarnings is not null
                ? simWarnings.ToImmutableArray()
                : ImmutableArray<string>.Empty,
            TotalBorrowCost: totalBorrowCost,
            TotalTradedNotional: totalTradedNotional);
    }

    private static bool TryApplyProvenTerminalExit(
        TerminalAdmission admitted,
        DateOnly scheduled,
        string exitReason,
        int tradeNumber,
        PairRuntimeOrthogonalState state,
        decimal entryPriceY, decimal entryPriceX, decimal entryCost, decimal oneWayCostRate,
        decimal dividendWithholdingFactor,
        decimal fractionalGross, decimal fractionalEntryCost,
        decimal rebalanceGross, decimal rebalanceCosts, int rebalanceCount,
        out PairTradeRecord? trade, out PairProvenTerminalFill? fill)
    {
        trade = null;
        fill = null;
        PairTerminalExecutionScope scope = admitted.Scope;
        if (state.SharesY <= 0 || state.SharesX <= 0
            || !scope.Registry.TryGetPrices(scope.Snapshot, scope.Plan, scope.FillKind,
                admitted.LegY, admitted.LegX, out decimal execY, out decimal execX))
        {
            return false;
        }

        decimal splitCashGross = 0m;
        decimal splitCashNet = 0m;
        bool hasSplitY = admitted.LegY.SplitFactor != 1m;
        bool hasSplitX = admitted.LegX.SplitFactor != 1m;
        if (hasSplitY || hasSplitX)
        {
            // Only evidenced next-open prices may be used for fractional settlement.
            // Declining the delayed-close case with fractional settlement is safer
            // than silently substituting a close or an earlier price for that open.
            bool isOpenFill = scope.FillKind == PairTerminalFillKind.NextOpen;
            if (!TryApplyHeldPositionSplitAdjustment(ref state, ref entryPriceY, ref entryPriceX,
                    ref entryCost, ref splitCashGross, ref splitCashNet, ref fractionalGross,
                    ref fractionalEntryCost,
                    admitted.LegY with { RawOpen = isOpenFill ? execY : null },
                    admitted.LegX with { RawOpen = isOpenFill ? execX : null },
                    hasSplitY, hasSplitX, 0m, 0m, out _, out bool zeroShareLeg)
                || zeroShareLeg)
            {
                return false;
            }
        }

        try
        {
            decimal dividends = PairAccountingPrimitives.ComputeDailyDividends(
                state.PositionSide, state.SharesY, state.SharesX,
                admitted.LegY.RawDividend, admitted.LegX.RawDividend, dividendWithholdingFactor);
            state = state with { CumulativeNetDividends = checked(state.CumulativeNetDividends + dividends) };
            PairTradeRecord executed = PairAccountingPrimitives.ClosePosition(tradeNumber, state,
                entryPriceY, entryPriceX, entryCost, execY, execX, scope.Plan.TerminalDate,
                oneWayCostRate, exitReason, out _);

            decimal cashGross = checked(splitCashGross + executed.GrossPnl);
            decimal cashNet = checked(splitCashNet + executed.NetPnl);
            trade = IncludePriorOpenTradeActivity(executed, fractionalGross, fractionalEntryCost,
                rebalanceGross, rebalanceCosts, rebalanceCount);
            fill = new(scheduled, scope.Plan.TerminalDate, scope.FillKind, scope.Plan.RevisionId, cashGross, cashNet);
            return true;
        }
        catch (OverflowException)
        {
            trade = null;
            return false;
        }
    }

    private static PairTradeRecord IncludePriorOpenTradeActivity(
        PairTradeRecord trade, decimal fractionalGross, decimal fractionalEntryCost,
        decimal rebalanceGross, decimal rebalanceCosts, int rebalanceCount)
    {
        decimal extraGross = checked(fractionalGross + rebalanceGross);
        decimal extraCosts = checked(fractionalEntryCost + rebalanceCosts);
        return extraGross == 0m && extraCosts == 0m && rebalanceCount == 0
            ? trade
            : trade with
            {
                GrossPnl = checked(trade.GrossPnl + extraGross),
                TransactionCosts = checked(trade.TransactionCosts + extraCosts),
                NetPnl = checked(trade.NetPnl + extraGross - extraCosts),
                RebalanceCount = rebalanceCount,
            };
    }

    private static PairUnresolvedTerminalInventory BuildUnresolvedTerminalInventory(
        PairRuntimeOrthogonalState state,
        decimal entryPriceY, decimal entryPriceX, decimal entryCost,
        decimal markY, decimal markX, DateOnly? markDateY, DateOnly? markDateX,
        bool hasPendingExit, bool basisAvailable)
    {
        const string unavailableMark = "TERMINAL_PREFIX_MARK_UNAVAILABLE";
        HonestValue<decimal?> grossMark = HonestValue<decimal?>.Unassessed(unavailableMark);
        HonestValue<decimal?> netMark = grossMark;
        if (basisAvailable
            && (state.SharesY == 0 || (markY > 0m && markDateY.HasValue))
            && (state.SharesX == 0 || (markX > 0m && markDateX.HasValue)))
        {
            try
            {
                decimal pricePnl = PairAccountingPrimitives.ComputeUnrealizedPricePnl(
                    state.PositionSide, state.SharesY, state.SharesX, entryPriceY, entryPriceX, markY, markX);
                decimal gross = checked(pricePnl + state.CumulativeNetDividends);
                decimal net = checked(gross - entryCost - state.CumulativeBorrowCost);
                grossMark = HonestValue<decimal?>.Calculated(gross);
                netMark = HonestValue<decimal?>.Calculated(net);
            }
            catch (OverflowException)
            {
                // Nonrepresentable marks do not discard prior cash or turn into a fill.
            }
        }

        return new(state.PositionSide, state.SharesY, state.SharesX, markDateY, markDateX, hasPendingExit,
            entryCost, state.CumulativeBorrowCost, state.CumulativeNetDividends, grossMark, netMark);
    }

    private static BacktestMetrics ReannualizeMetrics(
        BacktestMetrics baseMetrics,
        ReadOnlySpan<double> grossReturns,
        ReadOnlySpan<double> netReturns,
        decimal capitalBase,
        decimal totalTradedNotional,
        double riskFreeRateAnnualPercent,
        int tradingDaysPerYear)
    {
        double annDays = tradingDaysPerYear;
        double rfDaily = riskFreeRateAnnualPercent / 100.0 / annDays;
        int n = netReturns.Length;

        HonestValue<double?> annualizedTurnover = n > 0
            ? HonestValue<double?>.Calculated((double)(totalTradedNotional / capitalBase) * (annDays / (2.0 * n)))
            : HonestValue<double?>.Unassessed(InsufficientObservationsReason);

        return baseMetrics with
        {
            GrossSharpeRatio = ComputeSharpeRatioWithAnnualization(grossReturns, rfDaily, annDays),
            NetSharpeRatio = ComputeSharpeRatioWithAnnualization(netReturns, rfDaily, annDays),
            GrossSortinoRatio = ComputeSortinoRatioWithAnnualization(grossReturns, rfDaily, annDays),
            NetSortinoRatio = ComputeSortinoRatioWithAnnualization(netReturns, rfDaily, annDays),
            AnnualizedTurnover = annualizedTurnover,
        };
    }

    private static HonestValue<double?> ComputeSharpeRatioWithAnnualization(
        ReadOnlySpan<double> dailyReturns,
        double dailyRiskFreeRate,
        double tradingDaysPerYear)
    {
        int n = dailyReturns.Length;
        if (n < 2 || !double.IsFinite(dailyRiskFreeRate))
        {
            return HonestValue<double?>.Unassessed(InsufficientObservationsReason);
        }

        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(dailyReturns[i]))
            {
                return HonestValue<double?>.Unassessed(InsufficientObservationsReason);
            }

            sum += dailyReturns[i];
        }

        double mean = sum / n;
        double sumSqDiff = 0.0;
        for (int i = 0; i < n; i++)
        {
            double diff = dailyReturns[i] - mean;
            sumSqDiff += diff * diff;
        }

        double stdDev = Math.Sqrt(sumSqDiff / (n - 1));
        if (!double.IsFinite(stdDev) || stdDev < ZeroTolerance)
        {
            return HonestValue<double?>.Unassessed(ZeroVolatilityReason);
        }

        double sharpe = ((mean - dailyRiskFreeRate) / stdDev) * Math.Sqrt(tradingDaysPerYear);
        return double.IsFinite(sharpe)
            ? HonestValue<double?>.Calculated(sharpe)
            : HonestValue<double?>.Unassessed(ZeroVolatilityReason);
    }

    private static HonestValue<double?> ComputeSortinoRatioWithAnnualization(
        ReadOnlySpan<double> dailyReturns,
        double dailyMar,
        double tradingDaysPerYear)
    {
        int n = dailyReturns.Length;
        if (n < 2 || !double.IsFinite(dailyMar))
        {
            return HonestValue<double?>.Unassessed(InsufficientObservationsReason);
        }

        double sum = 0.0;
        double sumSqDownside = 0.0;
        for (int i = 0; i < n; i++)
        {
            double r = dailyReturns[i];
            if (!double.IsFinite(r))
            {
                return HonestValue<double?>.Unassessed(InsufficientObservationsReason);
            }

            sum += r;
            double shortfall = r - dailyMar;
            if (shortfall < 0.0)
            {
                sumSqDownside += shortfall * shortfall;
            }
        }

        double targetDownsideDeviation = Math.Sqrt(sumSqDownside / n);
        if (!double.IsFinite(targetDownsideDeviation) || targetDownsideDeviation < ZeroTolerance)
        {
            return HonestValue<double?>.Unassessed(ZeroDownsideDeviationReason);
        }

        double mean = sum / n;
        double sortino = ((mean - dailyMar) / targetDownsideDeviation) * Math.Sqrt(tradingDaysPerYear);
        return double.IsFinite(sortino)
            ? HonestValue<double?>.Calculated(sortino)
            : HonestValue<double?>.Unassessed(ZeroDownsideDeviationReason);
    }

    private static bool HasSufficientObservedFormationBars(
        List<DualPriceBar> barsY,
        List<DualPriceBar> barsX,
        int formationEndIndex)
    {
        int count = 0;
        for (int i = 0; i <= formationEndIndex; i++)
        {
            if (!barsY[i].IsObserved || !barsX[i].IsObserved)
            {
                continue;
            }

            double y = barsY[i].ForwardAdjustedClose;
            double x = barsX[i].ForwardAdjustedClose;
            if (double.IsFinite(y) && double.IsFinite(x) && y > 0.0 && x > 0.0)
            {
                count++;
                if (count >= 2)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryEstimateFormationOls(
        List<DualPriceBar> barsY,
        List<DualPriceBar> barsX,
        int formationEndIndex,
        ISpreadFormula spreadFormula,
        out double intercept,
        out double hedgeRatio)
    {
        intercept = 0.0;
        hedgeRatio = 0.0;

        int count = 0;
        double sumX = 0.0;
        double sumY = 0.0;
        for (int i = 0; i <= formationEndIndex; i++)
        {
            if (!barsY[i].IsObserved || !barsX[i].IsObserved)
            {
                continue;
            }

            double y = barsY[i].ForwardAdjustedClose;
            double x = barsX[i].ForwardAdjustedClose;
            if (!spreadFormula.TryTransformForRegression(y, x, out double ty, out double tx))
            {
                continue;
            }

            sumY += ty;
            sumX += tx;
            count++;
        }

        if (count < PairTradingDefaults.MinEngleGrangerSampleSize)
        {
            return false;
        }

        double meanX = sumX / count;
        double meanY = sumY / count;
        double sxx = 0.0;
        double sxy = 0.0;

        for (int i = 0; i <= formationEndIndex; i++)
        {
            if (!barsY[i].IsObserved || !barsX[i].IsObserved)
            {
                continue;
            }

            double y = barsY[i].ForwardAdjustedClose;
            double x = barsX[i].ForwardAdjustedClose;
            if (!spreadFormula.TryTransformForRegression(y, x, out double ty, out double tx))
            {
                continue;
            }

            double dx = tx - meanX;
            double dy = ty - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
        }

        if (sxx <= 1e-24 || !double.IsFinite(sxx) || !double.IsFinite(sxy))
        {
            return false;
        }

        hedgeRatio = sxy / sxx;
        intercept = meanY - hedgeRatio * meanX;
        return double.IsFinite(hedgeRatio) && double.IsFinite(intercept) && Math.Abs(hedgeRatio) > ZeroTolerance;
    }

    private static decimal FindLatestValidClose(List<DualPriceBar> bars, int upToIndex, out DateOnly? valuationDate)
    {
        for (int i = upToIndex; i >= 0; i--)
        {
            if (bars[i].IsObserved && bars[i].RawClose > 0m)
            {
                valuationDate = bars[i].TradingDate;
                return bars[i].RawClose;
            }
        }

        valuationDate = null;
        return 0m;
    }

    private static bool TryApplyHeldPositionSplitAdjustment(
        ref PairRuntimeOrthogonalState state,
        ref decimal entryPriceY,
        ref decimal entryPriceX,
        ref decimal entryTransactionCost,
        ref decimal realizedGrossPnl,
        ref decimal realizedNetPnl,
        ref decimal openTradeFractionalGrossPnl,
        ref decimal openTradeFractionalEntryCost,
        DualPriceBar barY,
        DualPriceBar barX,
        bool hasSplitY,
        bool hasSplitX,
        decimal priorValidRawCloseY,
        decimal priorValidRawCloseX,
        out bool fractionalSettled,
        out bool zeroShareLegOccurred)
    {
        fractionalSettled = false;
        zeroShareLegOccurred = false;

        int signY = state.PositionSide == PairPositionSide.LongYShortX ? 1 : -1;
        int signX = -signY;

        int newSharesY = state.SharesY;
        int newSharesX = state.SharesX;
        decimal newEntryPriceY = entryPriceY;
        decimal newEntryPriceX = entryPriceX;
        decimal totalFractionalGrossPnl = 0m;
        decimal totalFractionalEntryCost = 0m;
        bool anyFractional = false;
        bool anyZeroShares = false;

        try
        {
            checked
            {
                decimal totalEntryNotionalBefore =
                    state.SharesY * entryPriceY + state.SharesX * entryPriceX;

                if (hasSplitY && state.SharesY > 0)
                {
                    decimal settlePriceY = barY.RawOpen
                        ?? (priorValidRawCloseY > 0m ? priorValidRawCloseY / barY.SplitFactor : 0m);
                    if (!TryComputeLegSplitAdjustment(
                            signY,
                            state.SharesY,
                            entryPriceY,
                            barY.SplitFactor,
                            settlePriceY,
                            totalEntryNotionalBefore,
                            entryTransactionCost,
                            out newSharesY,
                            out newEntryPriceY,
                            out decimal fracGrossY,
                            out decimal fracEntryCostY,
                            out bool legFracY))
                    {
                        return false;
                    }

                    if (legFracY)
                    {
                        anyFractional = true;
                        totalFractionalGrossPnl += fracGrossY;
                        totalFractionalEntryCost += fracEntryCostY;
                    }

                    if (newSharesY == 0)
                    {
                        anyZeroShares = true;
                    }
                }

                if (hasSplitX && state.SharesX > 0)
                {
                    decimal settlePriceX = barX.RawOpen
                        ?? (priorValidRawCloseX > 0m ? priorValidRawCloseX / barX.SplitFactor : 0m);
                    if (!TryComputeLegSplitAdjustment(
                            signX,
                            state.SharesX,
                            entryPriceX,
                            barX.SplitFactor,
                            settlePriceX,
                            totalEntryNotionalBefore,
                            entryTransactionCost,
                            out newSharesX,
                            out newEntryPriceX,
                            out decimal fracGrossX,
                            out decimal fracEntryCostX,
                            out bool legFracX))
                    {
                        return false;
                    }

                    if (legFracX)
                    {
                        anyFractional = true;
                        totalFractionalGrossPnl += fracGrossX;
                        totalFractionalEntryCost += fracEntryCostX;
                    }

                    if (newSharesX == 0)
                    {
                        anyZeroShares = true;
                    }
                }

                if (totalFractionalEntryCost > entryTransactionCost)
                {
                    totalFractionalEntryCost = entryTransactionCost;
                }

                decimal updatedEntryTransactionCost = entryTransactionCost - totalFractionalEntryCost;
                decimal updatedRealizedGross = realizedGrossPnl + totalFractionalGrossPnl;
                decimal updatedRealizedNet = realizedNetPnl + totalFractionalGrossPnl - totalFractionalEntryCost;
                decimal updatedOpenFracGross = openTradeFractionalGrossPnl + totalFractionalGrossPnl;
                decimal updatedOpenFracEntryCost = openTradeFractionalEntryCost + totalFractionalEntryCost;

                state = state with
                {
                    SharesY = newSharesY,
                    SharesX = newSharesX,
                };
                entryPriceY = newEntryPriceY;
                entryPriceX = newEntryPriceX;
                entryTransactionCost = updatedEntryTransactionCost;
                realizedGrossPnl = updatedRealizedGross;
                realizedNetPnl = updatedRealizedNet;
                openTradeFractionalGrossPnl = updatedOpenFracGross;
                openTradeFractionalEntryCost = updatedOpenFracEntryCost;

                fractionalSettled = anyFractional;
                zeroShareLegOccurred = anyZeroShares;
                return true;
            }
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static bool TryComputeLegSplitAdjustment(
        int legSign,
        int oldSharesAbs,
        decimal oldEntryPrice,
        decimal splitFactor,
        decimal settlePrice,
        decimal totalEntryNotionalBefore,
        decimal totalEntryTransactionCostBefore,
        out int newSharesAbs,
        out decimal newEntryPrice,
        out decimal fractionalGrossPnl,
        out decimal fractionalEntryCost,
        out bool hadFractional)
    {
        newSharesAbs = oldSharesAbs;
        newEntryPrice = oldEntryPrice;
        fractionalGrossPnl = 0m;
        fractionalEntryCost = 0m;
        hadFractional = false;

        if (splitFactor <= 0m)
        {
            return false;
        }

        checked
        {
            decimal qExact = oldSharesAbs * splitFactor;
            decimal qNewAbsDec = decimal.Truncate(qExact);
            if (qNewAbsDec < 0m || qNewAbsDec > int.MaxValue)
            {
                return false;
            }

            decimal qFrac = qExact - qNewAbsDec;
            decimal adjustedEntryPrice = oldEntryPrice / splitFactor;
            if (adjustedEntryPrice <= 0m)
            {
                return false;
            }

            if (qFrac > 0m)
            {
                if (settlePrice <= 0m)
                {
                    return false;
                }

                fractionalGrossPnl = legSign * qFrac * (settlePrice - adjustedEntryPrice);
                if (totalEntryNotionalBefore > 0m && totalEntryTransactionCostBefore > 0m)
                {
                    decimal settledEntryNotional = qFrac * adjustedEntryPrice;
                    fractionalEntryCost = totalEntryTransactionCostBefore * settledEntryNotional / totalEntryNotionalBefore;
                    if (fractionalEntryCost < 0m)
                    {
                        fractionalEntryCost = 0m;
                    }
                }

                hadFractional = true;
            }

            newSharesAbs = (int)qNewAbsDec;
            newEntryPrice = adjustedEntryPrice;
            return true;
        }
    }

    private static bool TryGetExitExecutionPrices(
        DualPriceBar barY,
        DualPriceBar barX,
        int sharesY,
        int sharesX,
        decimal priorValidRawCloseY,
        decimal priorValidRawCloseX,
        bool useCloseExecution,
        out decimal priceY,
        out decimal priceX)
    {
        if (sharesY > 0 && sharesX > 0)
        {
            return TryGetExecutionPrices(barY, barX, useCloseExecution, out priceY, out priceX);
        }

        priceY = 0m;
        priceX = 0m;

        if (sharesY > 0)
        {
            decimal? candidateY = useCloseExecution ? barY.RawClose : barY.RawOpen;
            if (!barY.IsObserved || !candidateY.HasValue || candidateY.Value <= 0m)
            {
                return false;
            }

            priceY = candidateY.Value;
        }
        else
        {
            decimal? fallbackY = useCloseExecution ? barY.RawClose : barY.RawOpen;
            priceY = fallbackY is > 0m ? fallbackY.Value : priorValidRawCloseY;
        }

        if (sharesX > 0)
        {
            decimal? candidateX = useCloseExecution ? barX.RawClose : barX.RawOpen;
            if (!barX.IsObserved || !candidateX.HasValue || candidateX.Value <= 0m)
            {
                return false;
            }

            priceX = candidateX.Value;
        }
        else
        {
            decimal? fallbackX = useCloseExecution ? barX.RawClose : barX.RawOpen;
            priceX = fallbackX is > 0m ? fallbackX.Value : priorValidRawCloseX;
        }

        return true;
    }

    private static void RecordSimWarning(ref List<string>? warnings, bool captureWarnings, string warningCode)
    {
        if (!captureWarnings)
        {
            return;
        }

        warnings ??= new List<string>(2);
        AddUniqueWarning(warnings, warningCode);
    }

    private static void AddUniqueWarning(List<string> warnings, string warningCode)
    {
        for (int i = 0; i < warnings.Count; i++)
        {
            if (string.Equals(warnings[i], warningCode, StringComparison.Ordinal))
            {
                return;
            }
        }

        warnings.Add(warningCode);
    }

    private static bool TryGetExecutionPrices(
        DualPriceBar barY,
        DualPriceBar barX,
        bool useCloseExecution,
        out decimal priceY,
        out decimal priceX)
    {
        priceY = 0m;
        priceX = 0m;

        if (!barY.IsObserved || !barX.IsObserved)
        {
            return false;
        }

        decimal? candidateY = useCloseExecution ? barY.RawClose : barY.RawOpen;
        decimal? candidateX = useCloseExecution ? barX.RawClose : barX.RawOpen;

        if (!candidateY.HasValue || !candidateX.HasValue || candidateY.Value <= 0m || candidateX.Value <= 0m)
        {
            return false;
        }

        priceY = candidateY.Value;
        priceX = candidateX.Value;
        return true;
    }

    private static string MapPriorityToExitReason(PairPendingExitPriority priority)
    {
        return priority == PairPendingExitPriority.None
            ? EndOfBacktestForcedCloseReason
            : PairStateMachine.GetExitReasonCode(priority);
    }

    private static decimal NormalizeResearchCostRate(double value, decimal unitsPerRatio, string parameterName)
    {
        decimal? normalized = IndicatorCalculationHelper.ToDecimalOrNull(value) / unitsPerRatio;
        if (normalized is not { } rate || (value != 0.0 && rate <= 0m))
        {
            throw new ArgumentOutOfRangeException(parameterName, value,
                "The configured financial rate is not representable as a decimal ratio.");
        }

        return rate;
    }

    internal static void ValidateResearchCostRates(double oneWayCostBps, double annualBorrowRatePercent)
    {
        ValidateCostRateOverflowBound(oneWayCostBps, annualBorrowRatePercent);
        _ = NormalizeResearchCostRate(oneWayCostBps, BasisPointsPerUnit, nameof(oneWayCostBps));
        _ = NormalizeResearchCostRate(annualBorrowRatePercent, PercentPerUnit, nameof(annualBorrowRatePercent));
    }

    internal static DateOnly? GetDiagnosticsFormationCutoff(PairBacktestRequest request, AlignedPairData alignedData)
    {
        int accepted = 0;
        foreach (DualPriceBar legY in alignedData.BacktestBarsY)
        {
            if (IsInsideRequestedDates(legY.TradingDate, request.StartDate, request.EndDate)
                && ++accepted == request.FormationLookbackDays)
            {
                return legY.TradingDate;
            }
        }

        return null;
    }

    private static bool IsInsideRequestedDates(DateOnly date, DateOnly? start, DateOnly? end) =>
        (!start.HasValue || date >= start.Value) && (!end.HasValue || date <= end.Value);

    private static void ValidateObservedRouteDates(List<DualPriceBar> barsY, List<DualPriceBar> barsX)
    {
        for (int i = 0; i < barsY.Count; i++)
        {
            DateOnly date = barsY[i].TradingDate;
            if (barsX[i].TradingDate != date || (i > 0 && date <= barsY[i - 1].TradingDate))
            {
                throw new ArgumentException("Causal diagnostics require unique matching leg dates.");
            }
        }
    }

    private static bool TryTakeBenchmarkFormation(ReadOnlySpan<DualPriceBar> benchmark, DateOnly cutoff, out int length)
    {
        length = 0;
        while (length < benchmark.Length && benchmark[length].TradingDate <= cutoff)
        {
            if (length > 0 && benchmark[length].TradingDate <= benchmark[length - 1].TradingDate)
            {
                return false;
            }

            length++;
        }

        return length > 0;
    }

    private static void FilterBarsByDateRange(
        AlignedPairData alignedData,
        DateOnly? startDate,
        DateOnly? endDate,
        DateOnly? terminalExclusive,
        List<DualPriceBar> barsY,
        List<DualPriceBar> barsX,
        out int terminalIndex)
    {
        terminalIndex = -1;
        int n = alignedData.BacktestBarsY.Length;
        for (int i = 0; i < n; i++)
        {
            DateOnly date = alignedData.BacktestBarsY[i].TradingDate;
            if (terminalExclusive is { } terminal)
            {
                // Keep the declared session outside the prefix. It can be handed
                // to a separate evidence gate; later values are never examined.
                if (date >= terminal)
                {
                    if (date == terminal && alignedData.BacktestBarsX[i].TradingDate == terminal
                        && (i == n - 1 || (alignedData.BacktestBarsY[i + 1].TradingDate > terminal
                                           && alignedData.BacktestBarsX[i + 1].TradingDate > terminal)))
                    {
                        // Only the adjacent date keys are inspected, never subsequent
                        // prices. A duplicate or nonascending boundary is not evidence.
                        terminalIndex = i;
                    }

                    break;
                }

                if (alignedData.BacktestBarsX[i].TradingDate != date
                    || (i > 0 && date <= alignedData.BacktestBarsY[i - 1].TradingDate))
                {
                    throw new ArgumentException("The evaluated prefix requires aligned, ascending dates.", nameof(alignedData));
                }
            }

            if (!IsInsideRequestedDates(date, startDate, endDate))
            {
                continue;
            }

            barsY.Add(alignedData.BacktestBarsY[i]);
            barsX.Add(alignedData.BacktestBarsX[i]);
        }
    }

    private static void ValidateCostRateOverflowBound(double oneWayCostBps, double annualBorrowRatePercent)
    {
        if (oneWayCostBps > MaxFiniteCostRateBound)
        {
            throw new ArgumentOutOfRangeException(
                nameof(oneWayCostBps),
                oneWayCostBps,
                $"One-way cost bps must not exceed {MaxFiniteCostRateBound}.");
        }

        if (annualBorrowRatePercent > MaxFiniteCostRateBound)
        {
            throw new ArgumentOutOfRangeException(
                nameof(annualBorrowRatePercent),
                annualBorrowRatePercent,
                $"Annual borrow rate percentage must not exceed {MaxFiniteCostRateBound}.");
        }
    }

    internal static void ValidateWalkForwardParameters(PairBacktestRequest request)
    {
        ValidateRequest(request, null);
        _ = LotSizingKernel.ResolveLotSize(request.LotSizeYOverride, request.MarketProfileId);
        _ = LotSizingKernel.ResolveLotSize(request.LotSizeXOverride, request.MarketProfileId);
        double costs = request.OneWayCostBps ?? PairTradingDefaults.DefaultOneWayCostBps;
        double borrow = request.AnnualBorrowRatePercent ?? PairTradingDefaults.DefaultAnnualBorrowRatePercent;
        PairTradingDefaults.ValidateCostParameters(costs, borrow);
        ValidateResearchCostRates(costs, borrow);
    }

    private static void ValidateRequest(PairBacktestRequest request, AlignedPairData? alignedData)
    {
        PairTradingDefaults.ValidateZThresholds(request.EntryZ, request.ExitZ, request.StopZ, request.BiasZ);
        PairTradingDefaults.ValidateZScoreWindow(request.ZScoreWindow);
        PairTradingDefaults.ValidateCooldownDays(request.CooldownTradingDays);

        if (request.FormationLookbackDays < PairTradingDefaults.MinEngleGrangerSampleSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.FormationLookbackDays,
                $"Formation lookback days must be at least {PairTradingDefaults.MinEngleGrangerSampleSize}.");
        }

        if (request.TradingPeriodDays < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.TradingPeriodDays,
                "Trading period days must be at least 1.");
        }

        if (request.MaxHoldingTradingDays < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.MaxHoldingTradingDays,
                "Maximum holding trading days must be at least 1.");
        }

        if (request.AllocatedGrossCapital <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.AllocatedGrossCapital,
                "Allocated gross capital must be strictly positive.");
        }

        if (!double.IsFinite(request.RiskFreeRateAnnualPercent))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.RiskFreeRateAnnualPercent,
                "Risk-free rate annual percentage must be finite.");
        }

        if (request.StartDate.HasValue && request.EndDate.HasValue && request.StartDate.Value > request.EndDate.Value)
        {
            throw new ArgumentException("StartDate cannot be later than EndDate.", nameof(request));
        }

        if (alignedData is not null && alignedData.BacktestBarsY.Length != alignedData.BacktestBarsX.Length)
        {
            throw new ArgumentException(
                "AlignedPairData backtest bar arrays must have equal length.",
                nameof(alignedData));
        }

        SpreadFormulaType spreadFormula = request.SpreadModel?.Formula ?? SpreadFormulaType.LogPriceResidual;
        ZScoreMethodType zScoreMethod = request.SpreadModel?.ZScoreMethod ?? ZScoreMethodType.StrictlyLagged;
        NeutralizationMode neutralizationMode = request.SpreadModel?.Neutralization ?? NeutralizationMode.CointegrationRatioNeutral;
        HedgeEstimationMethod hedgeMethod = request.HedgeModel?.Method ?? HedgeEstimationMethod.StaticFormationOls;

        if (!Enum.IsDefined(hedgeMethod))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                hedgeMethod,
                "Unsupported hedge estimation method.");
        }

        PairSpreadZScoreFactory.ValidateFormulaAndHedgeMethod(spreadFormula, hedgeMethod);

        if (request.HedgeModel is not null)
        {
            PairTradingDefaults.ValidateKalmanDelta(request.HedgeModel.KalmanDelta);
            PairTradingDefaults.ValidateKalmanVarianceOverrides(
                request.HedgeModel.KalmanObservationVarianceOverride,
                request.HedgeModel.KalmanProcessVarianceOverride);
            PairTradingDefaults.ValidateRollingHedgeWindow(request.HedgeModel.RollingWindow);
            if (request.HedgeModel.RebalanceDeadband.HasValue)
            {
                PairTradingDefaults.ValidateRebalanceDeadband(request.HedgeModel.RebalanceDeadband.Value);
            }
        }

        if (!Enum.IsDefined(zScoreMethod))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                zScoreMethod,
                "Unsupported Z-score method type.");
        }

        if (!Enum.IsDefined(neutralizationMode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                neutralizationMode,
                "Unsupported neutralization mode.");
        }

        if (request.MarketConventions is not null)
        {
            if (!Enum.IsDefined(request.MarketConventions.AnnualizationMode))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request),
                    request.MarketConventions.AnnualizationMode,
                    "Unsupported annualization mode.");
            }

            if (!Enum.IsDefined(request.MarketConventions.BorrowDayCountBasis))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request),
                    request.MarketConventions.BorrowDayCountBasis,
                    "Unsupported borrow day-count basis.");
            }

            PairTradingDefaults.ValidateDividendWithholdingFactor(request.MarketConventions.DividendWithholdingFactor);
        }
    }

    private static PairBacktestResponse CreateUnassessedResponse(
        PairCanonicalKey pair,
        string symbolY,
        string symbolX,
        DateOnly formationStartDate,
        DateOnly formationEndDate,
        DateOnly tradingStartDate,
        DateOnly tradingEndDate,
        decimal allocatedGrossCapital,
        PairCapitalBaseMode capitalBaseMode,
        string reason,
        ImmutableArray<string> warnings)
    {
        return new PairBacktestResponse(
            Pair: pair,
            SymbolY: symbolY,
            SymbolX: symbolX,
            FormationStartDate: formationStartDate,
            FormationEndDate: formationEndDate,
            TradingStartDate: tradingStartDate,
            TradingEndDate: tradingEndDate,
            AllocatedGrossCapital: allocatedGrossCapital,
            CapitalBaseMode: capitalBaseMode,
            TotalTrades: 0,
            WinRate: HonestValue<double?>.Unassessed(reason),
            GrossTotalPnl: HonestValue<decimal?>.Unassessed(reason),
            NetTotalPnl: HonestValue<decimal?>.Unassessed(reason),
            GrossReturnRatio: HonestValue<double?>.Unassessed(reason),
            NetReturnRatio: HonestValue<double?>.Unassessed(reason),
            GrossSharpeRatio: HonestValue<double?>.Unassessed(reason),
            NetSharpeRatio: HonestValue<double?>.Unassessed(reason),
            GrossSortinoRatio: HonestValue<double?>.Unassessed(reason),
            NetSortinoRatio: HonestValue<double?>.Unassessed(reason),
            MaxDrawdownRatio: HonestValue<double?>.Unassessed(reason),
            ProfitFactor: HonestValue<double?>.Unassessed(reason),
            AnnualizedTurnover: HonestValue<double?>.Unassessed(reason),
            DelayedCloseNetReturnRatio: HonestValue<double?>.Unassessed(reason),
            Trades: ImmutableArray<PairTradeRecord>.Empty,
            CostSensitivityGrid: ImmutableArray<PairCostSensitivityCell>.Empty,
            Warnings: warnings);
    }

    private enum PendingOrderKind
    {
        None = 0,
        EnterLongSpread = 1,
        EnterShortSpread = 2,
        Exit = 3,
        Rebalance = 4,
    }

    private readonly record struct PendingOrder(
        PendingOrderKind Kind,
        int SharesY,
        int SharesX,
        string ExitReason,
        double TargetHedgeRatio = 0.0,
        DateOnly? CloseReservationWitness = null)
    {
        public static PendingOrder None => new(PendingOrderKind.None, 0, 0, string.Empty, 0.0);
    }

    private sealed record SimulationConfig(
        bool UsePhase2SpreadOptions,
        ISpreadFormula SpreadFormula,
        ZScoreMethodType ZScoreMethod,
        NeutralizationMode NeutralizationMode,
        double? MarketBetaY,
        double? MarketBetaX,
        bool EntryGateAllowed,
        int TradingDaysPerYear,
        BorrowDayCountBasis BorrowDayCountBasis,
        decimal DividendWithholdingFactor,
        HedgeModelOptions? HedgeModel,
        Kalman2StateInitResult? KalmanInitResult,
        bool UseSharedFinancialNarrowing);

    private readonly record struct TerminalAdmission(
        PairTerminalExecutionScope Scope,
        DualPriceBar LegY,
        DualPriceBar LegX);

    private sealed record SimulationOutput(
        BacktestMetrics? LegacyMetrics,
        ImmutableArray<PairTradeRecord> Trades,
        ImmutableArray<PairBacktestBarTrace> Traces,
        bool ForcedCloseApplied,
        ImmutableArray<string> Warnings,
        PairTerminalRunResult? TerminalResult = null,
        decimal TotalBorrowCost = 0m,
        decimal TotalTradedNotional = 0m)
    {
        public BacktestMetrics Metrics => LegacyMetrics
            ?? throw new InvalidOperationException("A terminal prefix has no full legacy metrics.");
    }
}
