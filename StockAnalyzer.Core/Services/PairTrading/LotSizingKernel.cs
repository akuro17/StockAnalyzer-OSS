#nullable enable

using System;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Pure lot-rounded position sizing kernel for two-leg pair trades in accounting decimal precision.
/// Supports deterministic step-down search when initial lot rounding exceeds the tracking error limit
/// or allocated gross capital budget, across all 12 Phase 2 spread-by-neutralization cells.
/// </summary>
public static class LotSizingKernel
{
    public const string NonPositivePriceReason = "NON_POSITIVE_PRICE";
    public const string InvalidHedgeRatioReason = "INVALID_HEDGE_RATIO";
    public const string InsufficientCapitalReason = "INSUFFICIENT_CAPITAL";
    public const string LotRoundingErrorExceededReason = "LOT_ROUNDING_ERROR_EXCEEDED";
    public const string NumericOverflowReason = "NUMERIC_OVERFLOW";
    public const string PriceRatioUsesDollarNeutralSizingWarning = "PRICE_RATIO_USES_DOLLAR_NEUTRAL_SIZING";

    internal const double MinAbsHedgeRatio = 1e-12;
    internal const double MaxAbsHedgeRatio = 1e12;
    internal const double MinAbsMarketBeta = 1e-8;

    /// <summary>
    /// Resolves the share lot size from an explicit override or market profile identifier.
    /// </summary>
    public static int ResolveLotSize(int? overrideLotSize, string? marketProfileId)
    {
        if (overrideLotSize.HasValue)
        {
            if (overrideLotSize.Value <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(overrideLotSize),
                    overrideLotSize.Value,
                    "Lot size override must be strictly positive.");
            }

            return overrideLotSize.Value;
        }

        if (!string.IsNullOrWhiteSpace(marketProfileId))
        {
            string normalized = marketProfileId.Trim();
            if (normalized.Equals("JP", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("TSE", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("JPX", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("JPX_TSE", StringComparison.OrdinalIgnoreCase))
            {
                return 100;
            }
        }

        return 1;
    }

    /// <summary>
    /// Computes lot-rounded share counts, leg notionals, net notional, and rounding tracking error
    /// under Phase 1 cointegration notional-ratio neutrality (<c>LogPriceResidual</c>).
    /// </summary>
    public static LotSizingResult Compute(
        decimal priceY,
        decimal priceX,
        double hedgeRatio,
        decimal allocatedGrossCapital,
        int lotSizeY = 1,
        int lotSizeX = 1,
        double maxLotErrorRatio = PairTradingDefaults.DefaultMaxLotErrorRatio,
        int maxStepDownSteps = PairTradingDefaults.DefaultMaxLotStepDownSteps)
    {
        ValidateCommonParameters(allocatedGrossCapital, lotSizeY, lotSizeX, maxLotErrorRatio, maxStepDownSteps);

        if (priceY <= 0m || priceX <= 0m)
        {
            return CreateUnassessed(lotSizeY, lotSizeX, allocatedGrossCapital, NonPositivePriceReason);
        }

        if (!TryConvertRatio(hedgeRatio, out double absBeta, out decimal absBetaDecimal))
        {
            return CreateUnassessed(lotSizeY, lotSizeX, allocatedGrossCapital, InvalidHedgeRatioReason);
        }

        return ComputeNotionalRatioSizing(
            priceY,
            priceX,
            absBeta,
            absBetaDecimal,
            allocatedGrossCapital,
            lotSizeY,
            lotSizeX,
            maxLotErrorRatio,
            maxStepDownSteps);
    }

    /// <summary>
    /// Computes lot-rounded share counts across all 12 Phase 2 combinations of
    /// <see cref="SpreadFormulaType"/> (4) and <see cref="NeutralizationMode"/> (3).
    /// </summary>
    public static LotSizingResult Compute(
        decimal priceY,
        decimal priceX,
        double hedgeRatio,
        decimal allocatedGrossCapital,
        SpreadFormulaType spreadFormula,
        NeutralizationMode neutralizationMode,
        out string? sizingWarning,
        double? marketBetaY = null,
        double? marketBetaX = null,
        int lotSizeY = 1,
        int lotSizeX = 1,
        double maxLotErrorRatio = PairTradingDefaults.DefaultMaxLotErrorRatio,
        int maxStepDownSteps = PairTradingDefaults.DefaultMaxLotStepDownSteps) =>
        ComputeWithSizingPolicy(priceY, priceX, hedgeRatio, allocatedGrossCapital, spreadFormula,
            neutralizationMode, out sizingWarning, marketBetaY, marketBetaX, lotSizeY, lotSizeX,
            useSharedNarrowing: false, maxLotErrorRatio, maxStepDownSteps);

    internal static LotSizingResult ComputeWithSizingPolicy(
        decimal priceY,
        decimal priceX,
        double hedgeRatio,
        decimal allocatedGrossCapital,
        SpreadFormulaType spreadFormula,
        NeutralizationMode neutralizationMode,
        out string? sizingWarning,
        double? marketBetaY,
        double? marketBetaX,
        int lotSizeY,
        int lotSizeX,
        bool useSharedNarrowing,
        double maxLotErrorRatio = PairTradingDefaults.DefaultMaxLotErrorRatio,
        int maxStepDownSteps = PairTradingDefaults.DefaultMaxLotStepDownSteps)
    {
        sizingWarning = null;

        if (!Enum.IsDefined(spreadFormula))
        {
            throw new ArgumentOutOfRangeException(nameof(spreadFormula), spreadFormula, "Unsupported spread formula type.");
        }

        if (!Enum.IsDefined(neutralizationMode))
        {
            throw new ArgumentOutOfRangeException(nameof(neutralizationMode), neutralizationMode, "Unsupported neutralization mode.");
        }

        ValidateCommonParameters(allocatedGrossCapital, lotSizeY, lotSizeX, maxLotErrorRatio, maxStepDownSteps);

        if (priceY <= 0m || priceX <= 0m)
        {
            return CreateUnassessed(lotSizeY, lotSizeX, allocatedGrossCapital, NonPositivePriceReason);
        }

        if (neutralizationMode == NeutralizationMode.MarketBetaNeutral)
        {
            if (!TryResolveMarketBetaNotionalRatio(
                    marketBetaY,
                    marketBetaX,
                    out double betaRatio,
                    out decimal betaRatioDecimal,
                    useSharedNarrowing))
            {
                return CreateUnassessed(
                    lotSizeY,
                    lotSizeX,
                    allocatedGrossCapital,
                    PairTradingReasonCodes.MarketBetaNeutralInfeasible);
            }

            return ComputeNotionalRatioSizing(
                priceY,
                priceX,
                betaRatio,
                betaRatioDecimal,
                allocatedGrossCapital,
                lotSizeY,
                lotSizeX,
                maxLotErrorRatio,
                maxStepDownSteps);
        }

        if (neutralizationMode == NeutralizationMode.DollarNeutral)
        {
            return ComputeNotionalRatioSizing(
                priceY,
                priceX,
                targetNotionalRatio: 1.0,
                targetNotionalRatioDecimal: 1m,
                allocatedGrossCapital,
                lotSizeY,
                lotSizeX,
                maxLotErrorRatio,
                maxStepDownSteps);
        }

        // NeutralizationMode.CointegrationRatioNeutral dispatched by spread formula.
        switch (spreadFormula)
        {
            case SpreadFormulaType.LogPriceResidual:
                if (!useSharedNarrowing)
                {
                    return Compute(priceY, priceX, hedgeRatio, allocatedGrossCapital, lotSizeY, lotSizeX,
                        maxLotErrorRatio, maxStepDownSteps);
                }

                if (!TryConvertRatio(hedgeRatio, out double logBeta, out decimal logBetaDecimal, useSharedNarrowing: true))
                {
                    return CreateUnassessed(lotSizeY, lotSizeX, allocatedGrossCapital, InvalidHedgeRatioReason);
                }

                return ComputeNotionalRatioSizing(priceY, priceX, logBeta, logBetaDecimal, allocatedGrossCapital,
                    lotSizeY, lotSizeX, maxLotErrorRatio, maxStepDownSteps);

            case SpreadFormulaType.PriceLevelResidual:
                if (!TryConvertRatio(hedgeRatio, out double absBeta, out decimal absBetaDecimal, useSharedNarrowing))
                {
                    return CreateUnassessed(lotSizeY, lotSizeX, allocatedGrossCapital, InvalidHedgeRatioReason);
                }

                return ComputeShareRatioSizing(
                    priceY,
                    priceX,
                    absBeta,
                    absBetaDecimal,
                    allocatedGrossCapital,
                    lotSizeY,
                    lotSizeX,
                    maxLotErrorRatio,
                    maxStepDownSteps);

            case SpreadFormulaType.PriceRatio:
                sizingWarning = PriceRatioUsesDollarNeutralSizingWarning;
                return ComputeNotionalRatioSizing(
                    priceY,
                    priceX,
                    targetNotionalRatio: 1.0,
                    targetNotionalRatioDecimal: 1m,
                    allocatedGrossCapital,
                    lotSizeY,
                    lotSizeX,
                    maxLotErrorRatio,
                    maxStepDownSteps);

            case SpreadFormulaType.SimplePriceDifference:
                return ComputeShareRatioSizing(
                    priceY,
                    priceX,
                    targetShareRatio: 1.0,
                    targetShareRatioDecimal: 1m,
                    allocatedGrossCapital,
                    lotSizeY,
                    lotSizeX,
                    maxLotErrorRatio,
                    maxStepDownSteps);

            default:
                throw new ArgumentOutOfRangeException(nameof(spreadFormula), spreadFormula, "Unsupported spread formula type.");
        }
    }

    internal static bool TryResolveMarketBetaNotionalRatio(
        double? marketBetaY,
        double? marketBetaX,
        out double targetNotionalRatio,
        out decimal targetNotionalRatioDecimal,
        bool useSharedNarrowing = false)
    {
        targetNotionalRatio = 0.0;
        targetNotionalRatioDecimal = 0m;

        if (!marketBetaY.HasValue || !marketBetaX.HasValue)
        {
            return false;
        }

        double bY = marketBetaY.Value;
        double bX = marketBetaX.Value;
        if (!double.IsFinite(bY) || !double.IsFinite(bX))
        {
            return false;
        }

        if (Math.Abs(bY) < MinAbsMarketBeta || Math.Abs(bX) < MinAbsMarketBeta)
        {
            return false;
        }

        // Long Y / Short X neutralizes market beta only when both legs share the same beta sign.
        if (bY * bX <= 0.0)
        {
            return false;
        }

        double ratio = Math.Abs(bY) / Math.Abs(bX);
        return TryConvertRatio(ratio, out targetNotionalRatio, out targetNotionalRatioDecimal, useSharedNarrowing);
    }

    private static void ValidateCommonParameters(
        decimal allocatedGrossCapital,
        int lotSizeY,
        int lotSizeX,
        double maxLotErrorRatio,
        int maxStepDownSteps)
    {
        PairTradingDefaults.ValidateLotParameters(maxLotErrorRatio, maxStepDownSteps);

        if (lotSizeY <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lotSizeY),
                lotSizeY,
                "Lot size for Y must be strictly positive.");
        }

        if (lotSizeX <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lotSizeX),
                lotSizeX,
                "Lot size for X must be strictly positive.");
        }

        if (allocatedGrossCapital <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(allocatedGrossCapital),
                allocatedGrossCapital,
                "Allocated gross capital must be strictly positive.");
        }
    }

    private static bool TryConvertRatio(double rawRatio, out double absRatio, out decimal absRatioDecimal,
        bool useSharedNarrowing = false)
    {
        absRatio = 0.0;
        absRatioDecimal = 0m;

        if (!double.IsFinite(rawRatio))
        {
            return false;
        }

        double abs = Math.Abs(rawRatio);
        if (abs <= MinAbsHedgeRatio || abs > MaxAbsHedgeRatio)
        {
            return false;
        }

        if (useSharedNarrowing)
        {
            if (IndicatorCalculationHelper.ToDecimalOrNull(abs) is not decimal narrowed || narrowed <= 0m)
            {
                return false;
            }

            absRatio = abs;
            absRatioDecimal = narrowed;
            return true;
        }

        decimal dec;
        try
        {
            dec = (decimal)abs;
        }
        catch (OverflowException)
        {
            return false;
        }

        if (dec <= 0m)
        {
            return false;
        }

        absRatio = abs;
        absRatioDecimal = dec;
        return true;
    }

    private static LotSizingResult ComputeNotionalRatioSizing(
        decimal priceY,
        decimal priceX,
        double targetNotionalRatio,
        decimal targetNotionalRatioDecimal,
        decimal allocatedGrossCapital,
        int lotSizeY,
        int lotSizeX,
        double maxLotErrorRatio,
        int maxStepDownSteps)
    {
        decimal targetSharesY;
        decimal targetSharesX;
        try
        {
            checked
            {
                decimal targetNotionalY = allocatedGrossCapital / (1m + targetNotionalRatioDecimal);
                decimal targetNotionalX = allocatedGrossCapital - targetNotionalY;
                targetSharesY = targetNotionalY / priceY;
                targetSharesX = targetNotionalX / priceX;
            }
        }
        catch (OverflowException)
        {
            return CreateUnassessed(lotSizeY, lotSizeX, allocatedGrossCapital, NumericOverflowReason);
        }

        long lotsY0 = RoundAwayFromZeroToInt64(targetSharesY / lotSizeY);
        long lotsX0 = RoundAwayFromZeroToInt64(targetSharesX / lotSizeX);

        LotCandidate? bestWithinBudget = null;

        // Step 0: evaluate independent nearest-lot rounding first.
        if (TryEvaluateNotionalCandidate(
                lotsY0,
                lotsX0,
                lotSizeY,
                lotSizeX,
                priceY,
                priceX,
                targetNotionalRatio,
                allocatedGrossCapital,
                stepDownCount: 0,
                out LotCandidate initialCandidate))
        {
            bestWithinBudget = initialCandidate;
            if (initialCandidate.ErrorRatio <= maxLotErrorRatio)
            {
                return BuildPassedResult(lotSizeY, lotSizeX, allocatedGrossCapital, initialCandidate);
            }
        }

        // Step-down search (step = 1 .. maxStepDownSteps).
        if (maxStepDownSteps > 0)
        {
            for (int step = 1; step <= maxStepDownSteps; step++)
            {
                long candidateLotsY = lotsY0 - step;
                if (candidateLotsY < 1)
                {
                    break;
                }

                if (TryFindBestNotionalForLotsY(
                        candidateLotsY,
                        lotSizeY,
                        lotSizeX,
                        priceY,
                        priceX,
                        targetNotionalRatio,
                        targetNotionalRatioDecimal,
                        allocatedGrossCapital,
                        step,
                        out LotCandidate stepCandidate))
                {
                    if (stepCandidate.ErrorRatio <= maxLotErrorRatio)
                    {
                        return BuildPassedResult(lotSizeY, lotSizeX, allocatedGrossCapital, stepCandidate);
                    }

                    if (!bestWithinBudget.HasValue || stepCandidate.ErrorRatio < bestWithinBudget.Value.ErrorRatio)
                    {
                        bestWithinBudget = stepCandidate;
                    }
                }
            }

            // Edge case: when initial lotsY0 == 1 cannot step down further, allow re-matching lotsX at lotsY = 1.
            if (lotsY0 == 1 && TryFindBestNotionalForLotsY(
                    1,
                    lotSizeY,
                    lotSizeX,
                    priceY,
                    priceX,
                    targetNotionalRatio,
                    targetNotionalRatioDecimal,
                    allocatedGrossCapital,
                    stepDownCount: 1,
                    out LotCandidate singleLotCandidate))
            {
                if (singleLotCandidate.ErrorRatio <= maxLotErrorRatio)
                {
                    return BuildPassedResult(lotSizeY, lotSizeX, allocatedGrossCapital, singleLotCandidate);
                }

                if (!bestWithinBudget.HasValue || singleLotCandidate.ErrorRatio < bestWithinBudget.Value.ErrorRatio)
                {
                    bestWithinBudget = singleLotCandidate;
                }
            }
        }

        return FinalizeResult(lotSizeY, lotSizeX, allocatedGrossCapital, bestWithinBudget);
    }

    private static LotSizingResult ComputeShareRatioSizing(
        decimal priceY,
        decimal priceX,
        double targetShareRatio,
        decimal targetShareRatioDecimal,
        decimal allocatedGrossCapital,
        int lotSizeY,
        int lotSizeX,
        double maxLotErrorRatio,
        int maxStepDownSteps)
    {
        decimal targetSharesY;
        decimal targetSharesX;
        try
        {
            checked
            {
                decimal unitBasketCost = priceY + targetShareRatioDecimal * priceX;
                if (unitBasketCost <= 0m)
                {
                    return CreateUnassessed(lotSizeY, lotSizeX, allocatedGrossCapital, NonPositivePriceReason);
                }

                targetSharesY = allocatedGrossCapital / unitBasketCost;
                targetSharesX = targetShareRatioDecimal * targetSharesY;
            }
        }
        catch (OverflowException)
        {
            return CreateUnassessed(lotSizeY, lotSizeX, allocatedGrossCapital, NumericOverflowReason);
        }

        long lotsY0 = RoundAwayFromZeroToInt64(targetSharesY / lotSizeY);
        long lotsX0 = RoundAwayFromZeroToInt64(targetSharesX / lotSizeX);

        LotCandidate? bestWithinBudget = null;

        if (TryEvaluateShareCandidate(
                lotsY0,
                lotsX0,
                lotSizeY,
                lotSizeX,
                priceY,
                priceX,
                targetShareRatio,
                allocatedGrossCapital,
                stepDownCount: 0,
                out LotCandidate initialCandidate))
        {
            bestWithinBudget = initialCandidate;
            if (initialCandidate.ErrorRatio <= maxLotErrorRatio)
            {
                return BuildPassedResult(lotSizeY, lotSizeX, allocatedGrossCapital, initialCandidate);
            }
        }

        if (maxStepDownSteps > 0)
        {
            for (int step = 1; step <= maxStepDownSteps; step++)
            {
                long candidateLotsY = lotsY0 - step;
                if (candidateLotsY < 1)
                {
                    break;
                }

                if (TryFindBestShareForLotsY(
                        candidateLotsY,
                        lotSizeY,
                        lotSizeX,
                        priceY,
                        priceX,
                        targetShareRatio,
                        targetShareRatioDecimal,
                        allocatedGrossCapital,
                        step,
                        out LotCandidate stepCandidate))
                {
                    if (stepCandidate.ErrorRatio <= maxLotErrorRatio)
                    {
                        return BuildPassedResult(lotSizeY, lotSizeX, allocatedGrossCapital, stepCandidate);
                    }

                    if (!bestWithinBudget.HasValue || stepCandidate.ErrorRatio < bestWithinBudget.Value.ErrorRatio)
                    {
                        bestWithinBudget = stepCandidate;
                    }
                }
            }

            if (lotsY0 == 1 && TryFindBestShareForLotsY(
                    1,
                    lotSizeY,
                    lotSizeX,
                    priceY,
                    priceX,
                    targetShareRatio,
                    targetShareRatioDecimal,
                    allocatedGrossCapital,
                    stepDownCount: 1,
                    out LotCandidate singleLotCandidate))
            {
                if (singleLotCandidate.ErrorRatio <= maxLotErrorRatio)
                {
                    return BuildPassedResult(lotSizeY, lotSizeX, allocatedGrossCapital, singleLotCandidate);
                }

                if (!bestWithinBudget.HasValue || singleLotCandidate.ErrorRatio < bestWithinBudget.Value.ErrorRatio)
                {
                    bestWithinBudget = singleLotCandidate;
                }
            }
        }

        return FinalizeResult(lotSizeY, lotSizeX, allocatedGrossCapital, bestWithinBudget);
    }

    private static bool TryFindBestNotionalForLotsY(
        long lotsY,
        int lotSizeY,
        int lotSizeX,
        decimal priceY,
        decimal priceX,
        double targetNotionalRatio,
        decimal targetNotionalRatioDecimal,
        decimal allocatedGrossCapital,
        int stepDownCount,
        out LotCandidate best)
    {
        best = default;

        if (!TryComputeSharesAndNotional(lotsY, lotSizeY, priceY, out _, out decimal notionalY))
        {
            return false;
        }

        if (notionalY >= allocatedGrossCapital)
        {
            return false;
        }

        decimal idealLotsX;
        try
        {
            checked
            {
                decimal denominator = priceX * lotSizeX;
                if (denominator <= 0m)
                {
                    return false;
                }

                idealLotsX = (notionalY * targetNotionalRatioDecimal) / denominator;
            }
        }
        catch (OverflowException)
        {
            return false;
        }

        long floorX = FloorToInt64(idealLotsX);
        long roundX = RoundAwayFromZeroToInt64(idealLotsX);
        long ceilX = CeilingToInt64(idealLotsX);

        bool found = false;
        Span<long> candidatesX = stackalloc long[3] { roundX, floorX, ceilX };
        for (int i = 0; i < candidatesX.Length; i++)
        {
            long lotsX = candidatesX[i];
            if (lotsX < 1)
            {
                continue;
            }

            if (TryEvaluateNotionalCandidate(
                    lotsY,
                    lotsX,
                    lotSizeY,
                    lotSizeX,
                    priceY,
                    priceX,
                    targetNotionalRatio,
                    allocatedGrossCapital,
                    stepDownCount,
                    out LotCandidate candidate))
            {
                if (!found || candidate.ErrorRatio < best.ErrorRatio)
                {
                    best = candidate;
                    found = true;
                }
            }
        }

        return found;
    }

    private static bool TryFindBestShareForLotsY(
        long lotsY,
        int lotSizeY,
        int lotSizeX,
        decimal priceY,
        decimal priceX,
        double targetShareRatio,
        decimal targetShareRatioDecimal,
        decimal allocatedGrossCapital,
        int stepDownCount,
        out LotCandidate best)
    {
        best = default;

        if (!TryComputeSharesAndNotional(lotsY, lotSizeY, priceY, out int sharesY, out decimal notionalY))
        {
            return false;
        }

        if (notionalY >= allocatedGrossCapital)
        {
            return false;
        }

        decimal idealLotsX;
        try
        {
            checked
            {
                idealLotsX = (sharesY * targetShareRatioDecimal) / lotSizeX;
            }
        }
        catch (OverflowException)
        {
            return false;
        }

        long floorX = FloorToInt64(idealLotsX);
        long roundX = RoundAwayFromZeroToInt64(idealLotsX);
        long ceilX = CeilingToInt64(idealLotsX);

        bool found = false;
        Span<long> candidatesX = stackalloc long[3] { roundX, floorX, ceilX };
        for (int i = 0; i < candidatesX.Length; i++)
        {
            long lotsX = candidatesX[i];
            if (lotsX < 1)
            {
                continue;
            }

            if (TryEvaluateShareCandidate(
                    lotsY,
                    lotsX,
                    lotSizeY,
                    lotSizeX,
                    priceY,
                    priceX,
                    targetShareRatio,
                    allocatedGrossCapital,
                    stepDownCount,
                    out LotCandidate candidate))
            {
                if (!found || candidate.ErrorRatio < best.ErrorRatio)
                {
                    best = candidate;
                    found = true;
                }
            }
        }

        return found;
    }

    private static bool TryEvaluateNotionalCandidate(
        long lotsY,
        long lotsX,
        int lotSizeY,
        int lotSizeX,
        decimal priceY,
        decimal priceX,
        double targetNotionalRatio,
        decimal allocatedGrossCapital,
        int stepDownCount,
        out LotCandidate candidate)
    {
        candidate = default;
        if (lotsY < 1 || lotsX < 1)
        {
            return false;
        }

        if (!TryComputeSharesAndNotional(lotsY, lotSizeY, priceY, out int sharesY, out decimal notionalY) ||
            !TryComputeSharesAndNotional(lotsX, lotSizeX, priceX, out int sharesX, out decimal notionalX))
        {
            return false;
        }

        decimal grossNotional;
        try
        {
            grossNotional = checked(notionalY + notionalX);
        }
        catch (OverflowException)
        {
            return false;
        }

        if (grossNotional > allocatedGrossCapital || notionalY <= 0m)
        {
            return false;
        }

        double actualRatio = (double)(notionalX / notionalY);
        double errorRatio = Math.Abs(actualRatio - targetNotionalRatio) / targetNotionalRatio;
        if (!double.IsFinite(errorRatio))
        {
            return false;
        }

        candidate = new LotCandidate(sharesY, sharesX, notionalY, notionalX, errorRatio, stepDownCount);
        return true;
    }

    private static bool TryEvaluateShareCandidate(
        long lotsY,
        long lotsX,
        int lotSizeY,
        int lotSizeX,
        decimal priceY,
        decimal priceX,
        double targetShareRatio,
        decimal allocatedGrossCapital,
        int stepDownCount,
        out LotCandidate candidate)
    {
        candidate = default;
        if (lotsY < 1 || lotsX < 1)
        {
            return false;
        }

        if (!TryComputeSharesAndNotional(lotsY, lotSizeY, priceY, out int sharesY, out decimal notionalY) ||
            !TryComputeSharesAndNotional(lotsX, lotSizeX, priceX, out int sharesX, out decimal notionalX))
        {
            return false;
        }

        decimal grossNotional;
        try
        {
            grossNotional = checked(notionalY + notionalX);
        }
        catch (OverflowException)
        {
            return false;
        }

        if (grossNotional > allocatedGrossCapital || sharesY <= 0)
        {
            return false;
        }

        double actualShareRatio = (double)sharesX / (double)sharesY;
        double errorRatio = Math.Abs(actualShareRatio - targetShareRatio) / targetShareRatio;
        if (!double.IsFinite(errorRatio))
        {
            return false;
        }

        candidate = new LotCandidate(sharesY, sharesX, notionalY, notionalX, errorRatio, stepDownCount);
        return true;
    }

    private static bool TryComputeSharesAndNotional(
        long lots,
        int lotSize,
        decimal price,
        out int shares,
        out decimal notional)
    {
        shares = 0;
        notional = 0m;
        if (lots < 1)
        {
            return false;
        }

        long sharesLong;
        try
        {
            sharesLong = checked(lots * lotSize);
        }
        catch (OverflowException)
        {
            return false;
        }

        if (sharesLong <= 0 || sharesLong > int.MaxValue)
        {
            return false;
        }

        shares = (int)sharesLong;
        try
        {
            notional = checked(shares * price);
        }
        catch (OverflowException)
        {
            return false;
        }

        return notional > 0m;
    }

    private static long RoundAwayFromZeroToInt64(decimal value)
    {
        decimal rounded = Math.Round(value, 0, MidpointRounding.AwayFromZero);
        if (rounded <= 0m)
        {
            return 0;
        }

        if (rounded >= long.MaxValue)
        {
            return long.MaxValue;
        }

        return (long)rounded;
    }

    private static long FloorToInt64(decimal value)
    {
        decimal floored = Math.Floor(value);
        if (floored <= 0m)
        {
            return 0;
        }

        if (floored >= long.MaxValue)
        {
            return long.MaxValue;
        }

        return (long)floored;
    }

    private static long CeilingToInt64(decimal value)
    {
        decimal ceiled = Math.Ceiling(value);
        if (ceiled <= 0m)
        {
            return 0;
        }

        if (ceiled >= long.MaxValue)
        {
            return long.MaxValue;
        }

        return (long)ceiled;
    }

    private static LotSizingResult FinalizeResult(
        int lotSizeY,
        int lotSizeX,
        decimal allocatedGrossCapital,
        LotCandidate? bestWithinBudget)
    {
        if (bestWithinBudget.HasValue)
        {
            LotCandidate best = bestWithinBudget.Value;
            return new LotSizingResult(
                LotSizeY: lotSizeY,
                LotSizeX: lotSizeX,
                SharesY: best.SharesY,
                SharesX: best.SharesX,
                AllocatedGrossCapital: allocatedGrossCapital,
                NotionalY: HonestValue<decimal?>.Calculated(best.NotionalY),
                NotionalX: HonestValue<decimal?>.Calculated(best.NotionalX),
                NetNotional: HonestValue<decimal?>.Calculated(best.NotionalY - best.NotionalX),
                RoundingTrackingErrorRatio: HonestValue<double?>.Calculated(
                    best.ErrorRatio,
                    LotRoundingErrorExceededReason),
                StepDownCount: best.StepDownCount,
                PassedRoundingCheck: false);
        }

        return CreateUnassessed(lotSizeY, lotSizeX, allocatedGrossCapital, InsufficientCapitalReason);
    }

    private static LotSizingResult BuildPassedResult(
        int lotSizeY,
        int lotSizeX,
        decimal allocatedGrossCapital,
        LotCandidate candidate)
    {
        return new LotSizingResult(
            LotSizeY: lotSizeY,
            LotSizeX: lotSizeX,
            SharesY: candidate.SharesY,
            SharesX: candidate.SharesX,
            AllocatedGrossCapital: allocatedGrossCapital,
            NotionalY: HonestValue<decimal?>.Calculated(candidate.NotionalY),
            NotionalX: HonestValue<decimal?>.Calculated(candidate.NotionalX),
            NetNotional: HonestValue<decimal?>.Calculated(candidate.NotionalY - candidate.NotionalX),
            RoundingTrackingErrorRatio: HonestValue<double?>.Calculated(candidate.ErrorRatio),
            StepDownCount: candidate.StepDownCount,
            PassedRoundingCheck: true);
    }

    private static LotSizingResult CreateUnassessed(
        int lotSizeY,
        int lotSizeX,
        decimal allocatedGrossCapital,
        string reason)
    {
        return new LotSizingResult(
            LotSizeY: lotSizeY,
            LotSizeX: lotSizeX,
            SharesY: 0,
            SharesX: 0,
            AllocatedGrossCapital: allocatedGrossCapital,
            NotionalY: HonestValue<decimal?>.Unassessed(reason),
            NotionalX: HonestValue<decimal?>.Unassessed(reason),
            NetNotional: HonestValue<decimal?>.Unassessed(reason),
            RoundingTrackingErrorRatio: HonestValue<double?>.Unassessed(reason),
            StepDownCount: 0,
            PassedRoundingCheck: false);
    }

    private readonly record struct LotCandidate(
        int SharesY,
        int SharesX,
        decimal NotionalY,
        decimal NotionalX,
        double ErrorRatio,
        int StepDownCount);
}
