#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Evaluates pair-level execution risk: lot sizing (supporting Phase 2 spread formulas and neutralization modes),
/// market beta exposure against an optional benchmark, parameterized short borrow fee estimates
/// (252 trading-day or 365 calendar-day basis), and honest Unacquired disclosures for external feeds.
/// </summary>
public static class PairRiskEvaluator
{
    public const string BenchmarkDataUnacquiredReason = "BENCHMARK_DATA_UNACQUIRED";
    public const string InsufficientObservationsReason = "INSUFFICIENT_OBSERVATIONS";
    public const string ZeroBenchmarkVarianceReason = "ZERO_BENCHMARK_VARIANCE";
    public const string BorrowRateDataUnacquiredReason = "BORROW_RATE_DATA_UNACQUIRED";
    public const string EstimatedFromParameterizedBorrowRateReason = "ESTIMATED_FROM_PARAMETERIZED_BORROW_RATE";
    public const string EarningsCalendarUnacquiredReason = "EARNINGS_CALENDAR_UNACQUIRED";
    public const string ShortSaleRestrictionDataUnacquiredReason = "SHORT_SALE_RESTRICTION_DATA_UNACQUIRED";
    public const string OrderBookDataUnacquiredReason = "ORDER_BOOK_DATA_UNACQUIRED";
    public const string FlatReferencePositionReason = "FLAT_REFERENCE_POSITION";

    private const int MinBetaReturnObservations = 30;
    private const double MinBenchmarkVariance = 1e-24;
    private const double MaxFiniteBorrowRatePercent = 1e12;
    private const decimal TradingDaysPerYearDecimal = 252m;

    /// <summary>
    /// Evaluates pair risk metrics as of the latest eligible bar in <paramref name="alignedData"/>.
    /// Preserves Phase 1 signature and exact default behavior.
    /// </summary>
    public static PairRiskEvaluationResponse Evaluate(
        PairRiskEvaluationRequest request,
        AlignedPairData alignedData,
        double hedgeRatio,
        PairPositionSide referenceSide = PairPositionSide.LongYShortX,
        ReadOnlySpan<DualPriceBar> benchmarkBars = default,
        double? annualBorrowRatePercent = null,
        int holdingTradingDaysEstimate = PairTradingDefaults.DefaultMaxHoldingTradingDays)
    {
        return Evaluate(
            request,
            alignedData,
            hedgeRatio,
            spreadModel: null,
            referenceSide: referenceSide,
            benchmarkBars: benchmarkBars,
            annualBorrowRatePercent: annualBorrowRatePercent,
            holdingTradingDaysEstimate: holdingTradingDaysEstimate);
    }

    /// <summary>
    /// Evaluates pair risk metrics with optional Phase 2 spread formula and neutralization sizing options.
    /// </summary>
    public static PairRiskEvaluationResponse Evaluate(
        PairRiskEvaluationRequest request,
        AlignedPairData alignedData,
        double hedgeRatio,
        SpreadModelOptions? spreadModel,
        PairPositionSide referenceSide = PairPositionSide.LongYShortX,
        ReadOnlySpan<DualPriceBar> benchmarkBars = default,
        double? annualBorrowRatePercent = null,
        int holdingTradingDaysEstimate = PairTradingDefaults.DefaultMaxHoldingTradingDays)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(alignedData);

        if (request.LookbackDays < MinBetaReturnObservations)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.LookbackDays,
                $"LookbackDays must be at least {MinBetaReturnObservations}.");
        }

        if (request.AllocatedGrossCapital <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.AllocatedGrossCapital,
                "Allocated gross capital must be strictly positive.");
        }

        if (holdingTradingDaysEstimate < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(holdingTradingDaysEstimate),
                holdingTradingDaysEstimate,
                "Holding trading days estimate must be at least 1.");
        }

        if (request.HoldingDaysAssumption.HasValue && request.HoldingDaysAssumption.Value < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.HoldingDaysAssumption.Value,
                "HoldingDaysAssumption must be at least 1.");
        }

        if (spreadModel is not null)
        {
            if (!Enum.IsDefined(spreadModel.Formula))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(spreadModel),
                    spreadModel.Formula,
                    "Unsupported spread formula type.");
            }

            if (!Enum.IsDefined(spreadModel.ZScoreMethod))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(spreadModel),
                    spreadModel.ZScoreMethod,
                    "Unsupported Z-score method type.");
            }

            if (!Enum.IsDefined(spreadModel.Neutralization))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(spreadModel),
                    spreadModel.Neutralization,
                    "Unsupported neutralization mode.");
            }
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

        double? effectiveAnnualBorrowRatePercent = annualBorrowRatePercent ?? request.AnnualBorrowRatePercent;
        int effectiveHoldingDays = request.HoldingDaysAssumption ?? holdingTradingDaysEstimate;

        if (effectiveAnnualBorrowRatePercent.HasValue)
        {
            PairTradingDefaults.ValidateCostParameters(0.0, effectiveAnnualBorrowRatePercent.Value);
            if (effectiveAnnualBorrowRatePercent.Value > MaxFiniteBorrowRatePercent)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(annualBorrowRatePercent),
                    effectiveAnnualBorrowRatePercent.Value,
                    $"Annual borrow rate percentage must not exceed {MaxFiniteBorrowRatePercent}.");
            }
        }

        if (alignedData.BacktestBarsY.Length != alignedData.BacktestBarsX.Length)
        {
            throw new ArgumentException(
                "AlignedPairData backtest bar arrays must have equal length.",
                nameof(alignedData));
        }

        int lotSizeY = LotSizingKernel.ResolveLotSize(request.LotSizeYOverride, request.MarketProfileId);
        int lotSizeX = LotSizingKernel.ResolveLotSize(request.LotSizeXOverride, request.MarketProfileId);

        List<DualPriceBar> eligibleY = new(alignedData.BacktestBarsY.Length);
        List<DualPriceBar> eligibleX = new(alignedData.BacktestBarsY.Length);
        for (int i = 0; i < alignedData.BacktestBarsY.Length; i++)
        {
            DualPriceBar barY = alignedData.BacktestBarsY[i];
            DualPriceBar barX = alignedData.BacktestBarsX[i];
            if (request.AsOfDate.HasValue && barY.TradingDate > request.AsOfDate.Value)
            {
                continue;
            }

            if (barY.IsObserved && barX.IsObserved)
            {
                eligibleY.Add(barY);
                eligibleX.Add(barX);
            }
        }

        List<string> warnings = new()
        {
            EarningsCalendarUnacquiredReason,
            ShortSaleRestrictionDataUnacquiredReason,
            OrderBookDataUnacquiredReason,
        };

        DateOnly resolvedAsOfDate = eligibleY.Count > 0
            ? eligibleY[eligibleY.Count - 1].TradingDate
            : (request.AsOfDate ?? DateOnly.MinValue);

        string? effectiveBenchmarkSymbol = !string.IsNullOrWhiteSpace(request.BenchmarkSymbol)
            ? request.BenchmarkSymbol
            : spreadModel?.BenchmarkSymbol;

        bool hasBenchmarkInput = !string.IsNullOrWhiteSpace(effectiveBenchmarkSymbol) && !benchmarkBars.IsEmpty;
        bool betaEstimated = false;
        double estimatedBetaY = 0.0;
        double estimatedBetaX = 0.0;
        string betaFailureReason = BenchmarkDataUnacquiredReason;
        if (hasBenchmarkInput)
        {
            betaEstimated = TryEstimateMarketBetas(
                eligibleY,
                eligibleX,
                eligibleY.Count,
                benchmarkBars,
                request.LookbackDays,
                out estimatedBetaY,
                out estimatedBetaX,
                out betaFailureReason);
        }

        LotSizingResult lotSizing;
        if (spreadModel is null)
        {
            lotSizing = eligibleY.Count > 0
                ? LotSizingKernel.Compute(
                    eligibleY[eligibleY.Count - 1].RawClose,
                    eligibleX[eligibleX.Count - 1].RawClose,
                    hedgeRatio,
                    request.AllocatedGrossCapital,
                    lotSizeY,
                    lotSizeX)
                : LotSizingKernel.Compute(
                    0m,
                    0m,
                    hedgeRatio,
                    request.AllocatedGrossCapital,
                    lotSizeY,
                    lotSizeX);
        }
        else
        {
            double? sizingMarketBetaY = spreadModel.Neutralization == NeutralizationMode.MarketBetaNeutral && betaEstimated
                ? estimatedBetaY
                : null;
            double? sizingMarketBetaX = spreadModel.Neutralization == NeutralizationMode.MarketBetaNeutral && betaEstimated
                ? estimatedBetaX
                : null;

            decimal rawCloseY = eligibleY.Count > 0 ? eligibleY[eligibleY.Count - 1].RawClose : 0m;
            decimal rawCloseX = eligibleX.Count > 0 ? eligibleX[eligibleX.Count - 1].RawClose : 0m;
            lotSizing = LotSizingKernel.Compute(
                rawCloseY,
                rawCloseX,
                hedgeRatio,
                request.AllocatedGrossCapital,
                spreadModel.Formula,
                spreadModel.Neutralization,
                out string? sizingWarning,
                marketBetaY: sizingMarketBetaY,
                marketBetaX: sizingMarketBetaX,
                lotSizeY: lotSizeY,
                lotSizeX: lotSizeX);

            if (sizingWarning is not null)
            {
                AddUniqueWarning(warnings, sizingWarning);
            }
        }

        if (!lotSizing.PassedRoundingCheck)
        {
            AddUniqueWarning(
                warnings,
                lotSizing.RoundingTrackingErrorRatio.Reason ?? LotSizingKernel.LotRoundingErrorExceededReason);
        }

        (HonestValue<string?> benchmarkSymbolValue,
         HonestValue<double?> betaY,
         HonestValue<double?> betaX,
         HonestValue<double?> netBeta) = ComputeMarketBetaExposure(
            effectiveBenchmarkSymbol,
            hasBenchmarkInput,
            betaEstimated,
            estimatedBetaY,
            estimatedBetaX,
            betaFailureReason,
            spreadModel,
            lotSizing,
            hedgeRatio,
            referenceSide,
            warnings);

        decimal borrowDayCountDenominator = request.MarketConventions?.BorrowDayCountBasis == BorrowDayCountBasis.CalendarDays365
            ? PairTradingDefaults.CalendarDaysPerYear
            : TradingDaysPerYearDecimal;

        HonestValue<decimal?> borrowFeeEstimate = ComputeShortBorrowFeeEstimate(
            effectiveAnnualBorrowRatePercent,
            effectiveHoldingDays,
            borrowDayCountDenominator,
            request.AllocatedGrossCapital,
            spreadModel,
            lotSizing,
            hedgeRatio,
            referenceSide,
            warnings);

        return new PairRiskEvaluationResponse(
            Pair: alignedData.Pair,
            SymbolY: alignedData.SymbolY,
            SymbolX: alignedData.SymbolX,
            AsOfDate: resolvedAsOfDate,
            BenchmarkSymbol: benchmarkSymbolValue,
            BetaY: betaY,
            BetaX: betaX,
            NetMarketBetaExposure: netBeta,
            LotSizing: lotSizing,
            ShortBorrowFeeEstimate: borrowFeeEstimate,
            EarningsCalendarRisk: HonestValue<string?>.Unacquired(EarningsCalendarUnacquiredReason),
            ShortSaleRestrictionRisk: HonestValue<string?>.Unacquired(ShortSaleRestrictionDataUnacquiredReason),
            OrderBookLiquidityRisk: HonestValue<string?>.Unacquired(OrderBookDataUnacquiredReason),
            Warnings: warnings.ToImmutableArray());
    }

    /// <summary>
    /// Estimates causal OLS market betas (beta_Y, beta_X) against <paramref name="benchmarkBars"/>
    /// using log returns over at most <paramref name="lookbackDays"/> return observations
    /// within the prefix <c>[0 .. count - 1]</c>.
    /// Shared by <see cref="PairRiskEvaluator"/> and <see cref="PairBacktestEngine"/>.
    /// </summary>
    internal static bool TryEstimateMarketBetas(
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        int count,
        ReadOnlySpan<DualPriceBar> benchmarkBars,
        int lookbackDays,
        out double betaY,
        out double betaX,
        out string failureReason)
    {
        betaY = 0.0;
        betaX = 0.0;

        if (benchmarkBars.IsEmpty)
        {
            failureReason = BenchmarkDataUnacquiredReason;
            return false;
        }

        int boundedCount = Math.Min(count, Math.Min(barsY.Count, barsX.Count));
        if (boundedCount <= 1 || lookbackDays < MinBetaReturnObservations)
        {
            failureReason = InsufficientObservationsReason;
            return false;
        }

        Dictionary<DateOnly, double> benchmarkByDate = new();
        for (int i = 0; i < benchmarkBars.Length; i++)
        {
            DualPriceBar bar = benchmarkBars[i];
            if (bar.IsObserved && double.IsFinite(bar.ForwardAdjustedClose) && bar.ForwardAdjustedClose > 0.0)
            {
                benchmarkByDate[bar.TradingDate] = bar.ForwardAdjustedClose;
            }
        }

        List<(double AdjY, double AdjX, double AdjM)> aligned = new();
        for (int i = 0; i < boundedCount; i++)
        {
            DualPriceBar barY = barsY[i];
            DualPriceBar barX = barsX[i];
            if (!barY.IsObserved || !barX.IsObserved)
            {
                continue;
            }

            DateOnly date = barY.TradingDate;
            double adjY = barY.ForwardAdjustedClose;
            double adjX = barX.ForwardAdjustedClose;
            if (double.IsFinite(adjY) && double.IsFinite(adjX)
                && adjY > 0.0 && adjX > 0.0
                && benchmarkByDate.TryGetValue(date, out double adjM))
            {
                aligned.Add((adjY, adjX, adjM));
            }
        }

        int maxPoints = lookbackDays + 1;
        int startIdx = aligned.Count > maxPoints ? aligned.Count - maxPoints : 0;
        int returnCount = aligned.Count - startIdx - 1;
        if (returnCount < MinBetaReturnObservations)
        {
            failureReason = InsufficientObservationsReason;
            return false;
        }

        double[] rY = new double[returnCount];
        double[] rX = new double[returnCount];
        double[] rM = new double[returnCount];
        double meanY = 0.0;
        double meanX = 0.0;
        double meanM = 0.0;

        for (int i = 0; i < returnCount; i++)
        {
            var prev = aligned[startIdx + i];
            var curr = aligned[startIdx + i + 1];
            rY[i] = Math.Log(curr.AdjY / prev.AdjY);
            rX[i] = Math.Log(curr.AdjX / prev.AdjX);
            rM[i] = Math.Log(curr.AdjM / prev.AdjM);
            meanY += rY[i];
            meanX += rX[i];
            meanM += rM[i];
        }

        meanY /= returnCount;
        meanX /= returnCount;
        meanM /= returnCount;

        double varM = 0.0;
        double covYM = 0.0;
        double covXM = 0.0;
        for (int i = 0; i < returnCount; i++)
        {
            double dm = rM[i] - meanM;
            varM += dm * dm;
            covYM += (rY[i] - meanY) * dm;
            covXM += (rX[i] - meanX) * dm;
        }

        if (!double.IsFinite(varM) || varM <= MinBenchmarkVariance)
        {
            failureReason = ZeroBenchmarkVarianceReason;
            return false;
        }

        double computedBetaY = covYM / varM;
        double computedBetaX = covXM / varM;
        if (!double.IsFinite(computedBetaY) || !double.IsFinite(computedBetaX))
        {
            failureReason = ZeroBenchmarkVarianceReason;
            return false;
        }

        betaY = computedBetaY;
        betaX = computedBetaX;
        failureReason = string.Empty;
        return true;
    }

    private static (
        HonestValue<string?> BenchmarkSymbol,
        HonestValue<double?> BetaY,
        HonestValue<double?> BetaX,
        HonestValue<double?> NetBeta) ComputeMarketBetaExposure(
        string? benchmarkSymbol,
        bool hasBenchmarkInput,
        bool betaEstimated,
        double betaY,
        double betaX,
        string betaFailureReason,
        SpreadModelOptions? spreadModel,
        LotSizingResult lotSizing,
        double hedgeRatio,
        PairPositionSide referenceSide,
        List<string> warnings)
    {
        if (!hasBenchmarkInput || string.IsNullOrWhiteSpace(benchmarkSymbol))
        {
            warnings.Add(BenchmarkDataUnacquiredReason);
            return (
                HonestValue<string?>.Unacquired(BenchmarkDataUnacquiredReason),
                HonestValue<double?>.Unacquired(BenchmarkDataUnacquiredReason),
                HonestValue<double?>.Unacquired(BenchmarkDataUnacquiredReason),
                HonestValue<double?>.Unacquired(BenchmarkDataUnacquiredReason));
        }

        string trimmedBenchmark = benchmarkSymbol.Trim().ToUpperInvariant();
        HonestValue<string?> benchmarkValue = HonestValue<string?>.Calculated(trimmedBenchmark);

        if (!betaEstimated)
        {
            warnings.Add(betaFailureReason);
            return (
                benchmarkValue,
                HonestValue<double?>.Unassessed(betaFailureReason),
                HonestValue<double?>.Unassessed(betaFailureReason),
                HonestValue<double?>.Unassessed(betaFailureReason));
        }

        HonestValue<double?> netBetaValue;
        if (referenceSide == PairPositionSide.Flat)
        {
            netBetaValue = HonestValue<double?>.NotApplicable(FlatReferencePositionReason);
        }
        else
        {
            double signY = referenceSide == PairPositionSide.LongYShortX ? 1.0 : -1.0;
            double signX = -signY;

            if (lotSizing.NotionalY.HasValue && lotSizing.NotionalX.HasValue
                && lotSizing.NotionalY.Value.HasValue && lotSizing.NotionalX.Value.HasValue
                && lotSizing.NotionalY.Value.Value > 0m && lotSizing.NotionalX.Value.Value > 0m)
            {
                double ny = (double)lotSizing.NotionalY.Value.Value;
                double nx = (double)lotSizing.NotionalX.Value.Value;
                double netBeta = (signY * ny * betaY + signX * nx * betaX) / (ny + nx);
                netBetaValue = HonestValue<double?>.Calculated(netBeta);
            }
            else if (spreadModel?.Neutralization == NeutralizationMode.MarketBetaNeutral)
            {
                netBetaValue = HonestValue<double?>.Unassessed(PairTradingReasonCodes.MarketBetaNeutralInfeasible);
            }
            else if (IsEqualDollarFallback(spreadModel))
            {
                double netBeta = signY * 0.5 * betaY + signX * 0.5 * betaX;
                netBetaValue = HonestValue<double?>.Calculated(netBeta);
            }
            else if (double.IsFinite(hedgeRatio)
                     && Math.Abs(hedgeRatio) > LotSizingKernel.MinAbsHedgeRatio
                     && Math.Abs(hedgeRatio) <= LotSizingKernel.MaxAbsHedgeRatio)
            {
                double absBeta = Math.Abs(hedgeRatio);
                double wY = 1.0 / (1.0 + absBeta);
                double wX = absBeta / (1.0 + absBeta);
                double netBeta = signY * wY * betaY + signX * wX * betaX;
                netBetaValue = HonestValue<double?>.Calculated(netBeta);
            }
            else
            {
                netBetaValue = HonestValue<double?>.Unassessed(LotSizingKernel.InvalidHedgeRatioReason);
            }
        }

        return (
            benchmarkValue,
            HonestValue<double?>.Calculated(betaY),
            HonestValue<double?>.Calculated(betaX),
            netBetaValue);
    }

    private static HonestValue<decimal?> ComputeShortBorrowFeeEstimate(
        double? annualBorrowRatePercent,
        int holdingDaysEstimate,
        decimal borrowDayCountDenominator,
        decimal allocatedGrossCapital,
        SpreadModelOptions? spreadModel,
        LotSizingResult lotSizing,
        double hedgeRatio,
        PairPositionSide referenceSide,
        List<string> warnings)
    {
        if (!annualBorrowRatePercent.HasValue)
        {
            warnings.Add(BorrowRateDataUnacquiredReason);
            return HonestValue<decimal?>.Unacquired(BorrowRateDataUnacquiredReason);
        }

        if (referenceSide == PairPositionSide.Flat)
        {
            return HonestValue<decimal?>.NotApplicable(FlatReferencePositionReason);
        }

        decimal shortNotional;
        if (lotSizing.NotionalY.HasValue && lotSizing.NotionalX.HasValue
            && lotSizing.NotionalY.Value.HasValue && lotSizing.NotionalX.Value.HasValue
            && lotSizing.NotionalY.Value.Value > 0m && lotSizing.NotionalX.Value.Value > 0m)
        {
            shortNotional = referenceSide == PairPositionSide.LongYShortX
                ? lotSizing.NotionalX.Value.Value
                : lotSizing.NotionalY.Value.Value;
        }
        else if (spreadModel?.Neutralization == NeutralizationMode.MarketBetaNeutral)
        {
            return HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.MarketBetaNeutralInfeasible);
        }
        else if (IsEqualDollarFallback(spreadModel))
        {
            shortNotional = allocatedGrossCapital / 2m;
        }
        else if (double.IsFinite(hedgeRatio)
                 && Math.Abs(hedgeRatio) > LotSizingKernel.MinAbsHedgeRatio
                 && Math.Abs(hedgeRatio) <= LotSizingKernel.MaxAbsHedgeRatio)
        {
            try
            {
                decimal absBeta = (decimal)Math.Abs(hedgeRatio);
                decimal targetY = allocatedGrossCapital / (1m + absBeta);
                decimal targetX = allocatedGrossCapital - targetY;
                shortNotional = referenceSide == PairPositionSide.LongYShortX ? targetX : targetY;
            }
            catch (OverflowException)
            {
                return HonestValue<decimal?>.Unassessed(LotSizingKernel.NumericOverflowReason);
            }
        }
        else
        {
            return HonestValue<decimal?>.Unassessed(LotSizingKernel.InvalidHedgeRatioReason);
        }

        try
        {
            decimal annualRate = (decimal)annualBorrowRatePercent.Value / 100m;
            decimal estimatedFee = shortNotional * annualRate * holdingDaysEstimate / borrowDayCountDenominator;
            return HonestValue<decimal?>.Parameterized(estimatedFee, EstimatedFromParameterizedBorrowRateReason);
        }
        catch (OverflowException)
        {
            return HonestValue<decimal?>.Unassessed(LotSizingKernel.NumericOverflowReason);
        }
    }

    private static bool IsEqualDollarFallback(SpreadModelOptions? spreadModel)
    {
        if (spreadModel is null)
        {
            return false;
        }

        return spreadModel.Neutralization == NeutralizationMode.DollarNeutral
            || (spreadModel.Formula == SpreadFormulaType.PriceRatio
                && spreadModel.Neutralization == NeutralizationMode.CointegrationRatioNeutral);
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
}
