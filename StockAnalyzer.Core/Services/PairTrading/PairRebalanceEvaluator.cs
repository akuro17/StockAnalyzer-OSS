#nullable enable

using System;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Decision output of the deadband rebalance evaluator for an open position on bar t close.
/// </summary>
public readonly record struct RebalanceEvaluationResult(
    bool ShouldScheduleRebalance,
    int TargetSharesY,
    int TargetSharesX,
    double TargetHedgeRatio,
    string? WarningCode)
{
    public static RebalanceEvaluationResult None => new(false, 0, 0, 0.0, null);
}

/// <summary>
/// Accounting delta produced by executing a T+1 open rebalance fill on an open position.
/// </summary>
public readonly record struct RebalanceFillResult(
    int NewSharesY,
    int NewSharesX,
    decimal NewEntryPriceY,
    decimal NewEntryPriceX,
    decimal NewEntryTransactionCost,
    decimal RealizedGrossPnlDelta,
    decimal RealizedNetPnlDelta,
    decimal PartialCloseGrossPnlDelta,
    decimal PartialCloseTransactionCostDelta,
    decimal TradedNotional);

/// <summary>
/// Evaluates deadband rebalance triggers for held pair positions (without modifying PairStateMachine)
/// and applies exact decimal conservation accounting for add-on and partial-close rebalance fills.
/// </summary>
public static class PairRebalanceEvaluator
{
    public const string RebalanceBlockedBetaSignFlipWarning = "REBALANCE_BLOCKED_BETA_SIGN_FLIP";

    private const double ZeroBetaTolerance = 1e-12;

    /// <summary>
    /// Evaluates whether an open position should schedule a T+1 open rebalance order.
    /// Enforces the strict logical AND precondition:
    /// (OpenLongSpread || OpenShortSpread) &amp;&amp; HoldPosition &amp;&amp; PendingExitPriority == None
    /// &amp;&amp; no pending order &amp;&amp; !hasDataFault.
    /// </summary>
    public static RebalanceEvaluationResult Evaluate(
        PairFsmTransition transition,
        PairRuntimeOrthogonalState currentState,
        bool hasPendingOrder,
        bool hasDataFault,
        double? rebalanceDeadband,
        bool hasValidEstimatedBeta,
        double estimatedBeta,
        decimal evalCloseY,
        decimal evalCloseX,
        decimal allocatedGrossCapital,
        SpreadFormulaType spreadFormulaType,
        NeutralizationMode neutralizationMode,
        double? marketBetaY,
        double? marketBetaX,
        int lotSizeY,
        int lotSizeX,
        bool usePhase2SpreadOptions) =>
        EvaluateWithSizingPolicy(transition, currentState, hasPendingOrder, hasDataFault, rebalanceDeadband,
            hasValidEstimatedBeta, estimatedBeta, evalCloseY, evalCloseX, allocatedGrossCapital, spreadFormulaType,
            neutralizationMode, marketBetaY, marketBetaX, lotSizeY, lotSizeX, usePhase2SpreadOptions, useSharedNarrowing: false);

    internal static RebalanceEvaluationResult EvaluateWithSizingPolicy(
        PairFsmTransition transition,
        PairRuntimeOrthogonalState currentState,
        bool hasPendingOrder,
        bool hasDataFault,
        double? rebalanceDeadband,
        bool hasValidEstimatedBeta,
        double estimatedBeta,
        decimal evalCloseY,
        decimal evalCloseX,
        decimal allocatedGrossCapital,
        SpreadFormulaType spreadFormulaType,
        NeutralizationMode neutralizationMode,
        double? marketBetaY,
        double? marketBetaX,
        int lotSizeY,
        int lotSizeX,
        bool usePhase2SpreadOptions,
        bool useSharedNarrowing)
    {
        if (!rebalanceDeadband.HasValue)
        {
            return RebalanceEvaluationResult.None;
        }

        bool isOpenHoldState =
            (transition.State == PairFsmState.OpenLongSpread
             || transition.State == PairFsmState.OpenShortSpread)
            && transition.Action == PairFsmAction.HoldPosition
            && currentState.PendingExitPriority == PairPendingExitPriority.None
            && !hasPendingOrder
            && !hasDataFault;

        if (!isOpenHoldState)
        {
            return RebalanceEvaluationResult.None;
        }

        if (!hasValidEstimatedBeta || !double.IsFinite(estimatedBeta))
        {
            return RebalanceEvaluationResult.None;
        }

        double heldBeta = currentState.EntryHedgeRatio;
        if (!double.IsFinite(heldBeta) || Math.Abs(heldBeta) <= ZeroBetaTolerance)
        {
            return RebalanceEvaluationResult.None;
        }

        // Prohibit rebalance when beta flips sign or collapses to zero.
        if (estimatedBeta * heldBeta <= 0.0 || Math.Abs(estimatedBeta) <= ZeroBetaTolerance)
        {
            return new RebalanceEvaluationResult(
                ShouldScheduleRebalance: false,
                TargetSharesY: 0,
                TargetSharesX: 0,
                TargetHedgeRatio: 0.0,
                WarningCode: RebalanceBlockedBetaSignFlipWarning);
        }

        double relativeDrift = Math.Abs(estimatedBeta - heldBeta) / Math.Abs(heldBeta);
        if (relativeDrift <= rebalanceDeadband.Value)
        {
            return RebalanceEvaluationResult.None;
        }

        if (evalCloseY <= 0m || evalCloseX <= 0m)
        {
            return RebalanceEvaluationResult.None;
        }

        string? sizingWarning = null;
        LotSizingResult targetSizing = usePhase2SpreadOptions || useSharedNarrowing
            ? LotSizingKernel.ComputeWithSizingPolicy(
                evalCloseY,
                evalCloseX,
                estimatedBeta,
                allocatedGrossCapital,
                spreadFormulaType,
                neutralizationMode,
                out sizingWarning,
                marketBetaY,
                marketBetaX,
                lotSizeY,
                lotSizeX,
                useSharedNarrowing)
            : LotSizingKernel.Compute(
                evalCloseY,
                evalCloseX,
                estimatedBeta,
                allocatedGrossCapital,
                lotSizeY,
                lotSizeX);

        if (!targetSizing.PassedRoundingCheck)
        {
            return new RebalanceEvaluationResult(
                ShouldScheduleRebalance: false,
                TargetSharesY: 0,
                TargetSharesX: 0,
                TargetHedgeRatio: 0.0,
                WarningCode: sizingWarning);
        }

        if (targetSizing.SharesY == currentState.SharesY
            && targetSizing.SharesX == currentState.SharesX)
        {
            return new RebalanceEvaluationResult(
                ShouldScheduleRebalance: false,
                TargetSharesY: 0,
                TargetSharesX: 0,
                TargetHedgeRatio: 0.0,
                WarningCode: sizingWarning);
        }

        return new RebalanceEvaluationResult(
            ShouldScheduleRebalance: true,
            TargetSharesY: targetSizing.SharesY,
            TargetSharesX: targetSizing.SharesX,
            TargetHedgeRatio: estimatedBeta,
            WarningCode: sizingWarning);
    }

    /// <summary>
    /// Applies T+1 rebalance fill accounting with exact decimal conservation across add-on (DeltaQ &gt; 0)
    /// and partial-close (DeltaQ &lt; 0) legs.
    /// </summary>
    public static RebalanceFillResult ApplyFill(
        PairPositionSide side,
        int currentSharesY,
        int currentSharesX,
        decimal currentEntryPriceY,
        decimal currentEntryPriceX,
        decimal currentEntryTransactionCost,
        int targetSharesY,
        int targetSharesX,
        decimal execPriceY,
        decimal execPriceX,
        decimal oneWayCostRate)
    {
        if (!Enum.IsDefined(side) || side == PairPositionSide.Flat)
        {
            throw new ArgumentException("Rebalance requires a valid open pair position side.", nameof(side));
        }

        if (currentSharesY < 0 || currentSharesX < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentSharesY),
                "Current share counts must be non-negative.");
        }

        if ((currentSharesY > 0 && currentEntryPriceY <= 0m)
            || (currentSharesX > 0 && currentEntryPriceX <= 0m))
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentEntryPriceY),
                "Current entry prices must be strictly positive when holding shares.");
        }

        if (currentEntryTransactionCost < 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentEntryTransactionCost),
                currentEntryTransactionCost,
                "Current entry transaction cost must be non-negative.");
        }

        if (oneWayCostRate < 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(oneWayCostRate),
                oneWayCostRate,
                "One-way transaction cost rate must be non-negative.");
        }

        if (targetSharesY <= 0 || targetSharesX <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetSharesY),
                "Target rebalance share counts must be strictly positive.");
        }

        if (execPriceY <= 0m || execPriceX <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(execPriceY),
                "Rebalance execution prices must be strictly positive.");
        }

        int signY = side == PairPositionSide.LongYShortX ? 1 : -1;
        int signX = -signY;

        checked
        {
            decimal totalEntryNotionalBefore =
                currentSharesY * currentEntryPriceY + currentSharesX * currentEntryPriceX;

            ApplyLegFill(
                signY,
                currentSharesY,
                currentEntryPriceY,
                targetSharesY,
                execPriceY,
                oneWayCostRate,
                totalEntryNotionalBefore,
                currentEntryTransactionCost,
                out decimal newEntryPriceY,
                out decimal addEntryCostY,
                out decimal deductedEntryCostY,
                out decimal partialCloseExitCostY,
                out decimal partialCloseGrossY,
                out decimal tradedNotionalY);

            ApplyLegFill(
                signX,
                currentSharesX,
                currentEntryPriceX,
                targetSharesX,
                execPriceX,
                oneWayCostRate,
                totalEntryNotionalBefore,
                currentEntryTransactionCost,
                out decimal newEntryPriceX,
                out decimal addEntryCostX,
                out decimal deductedEntryCostX,
                out decimal partialCloseExitCostX,
                out decimal partialCloseGrossX,
                out decimal tradedNotionalX);

            decimal totalDeductedEntryCost = deductedEntryCostY + deductedEntryCostX;
            if (totalDeductedEntryCost > currentEntryTransactionCost)
            {
                totalDeductedEntryCost = currentEntryTransactionCost;
            }

            decimal totalAddEntryCost = addEntryCostY + addEntryCostX;
            decimal totalPartialCloseExitCost = partialCloseExitCostY + partialCloseExitCostX;
            decimal totalPartialCloseGross = partialCloseGrossY + partialCloseGrossX;

            decimal newEntryTransactionCost = currentEntryTransactionCost - totalDeductedEntryCost + totalAddEntryCost;
            decimal partialCloseTransactionCostDelta = totalDeductedEntryCost + totalPartialCloseExitCost;
            decimal realizedNetPnlDelta = totalPartialCloseGross - partialCloseTransactionCostDelta;
            decimal totalTradedNotional = tradedNotionalY + tradedNotionalX;

            return new RebalanceFillResult(
                NewSharesY: targetSharesY,
                NewSharesX: targetSharesX,
                NewEntryPriceY: newEntryPriceY,
                NewEntryPriceX: newEntryPriceX,
                NewEntryTransactionCost: newEntryTransactionCost,
                RealizedGrossPnlDelta: totalPartialCloseGross,
                RealizedNetPnlDelta: realizedNetPnlDelta,
                PartialCloseGrossPnlDelta: totalPartialCloseGross,
                PartialCloseTransactionCostDelta: partialCloseTransactionCostDelta,
                TradedNotional: totalTradedNotional);
        }
    }

    private static void ApplyLegFill(
        int legSign,
        int currentShares,
        decimal currentEntryPrice,
        int targetShares,
        decimal execPrice,
        decimal oneWayCostRate,
        decimal totalEntryNotionalBefore,
        decimal totalEntryTransactionCostBefore,
        out decimal newEntryPrice,
        out decimal addEntryCost,
        out decimal deductedEntryCost,
        out decimal partialCloseExitCost,
        out decimal partialCloseGrossPnl,
        out decimal tradedNotional)
    {
        int delta = targetShares - currentShares;
        if (delta == 0)
        {
            newEntryPrice = currentEntryPrice;
            addEntryCost = 0m;
            deductedEntryCost = 0m;
            partialCloseExitCost = 0m;
            partialCloseGrossPnl = 0m;
            tradedNotional = 0m;
            return;
        }

        checked
        {
            if (delta > 0)
            {
                // Add-on: weighted-average entry price update, add cost to entryTransactionCost, realizedPnl = 0.
                decimal addNotional = delta * execPrice;
                newEntryPrice = (currentShares * currentEntryPrice + addNotional) / targetShares;
                addEntryCost = PairAccountingPrimitives.ComputeTransactionCost(addNotional, oneWayCostRate);
                deductedEntryCost = 0m;
                partialCloseExitCost = 0m;
                partialCloseGrossPnl = 0m;
                tradedNotional = addNotional;
                return;
            }

            // Partial close: average entry price unchanged, deduct proportional entry cost, book realized PnL.
            int closedShares = -delta;
            decimal closeNotional = closedShares * execPrice;
            newEntryPrice = currentEntryPrice;
            addEntryCost = 0m;
            partialCloseExitCost = PairAccountingPrimitives.ComputeTransactionCost(closeNotional, oneWayCostRate);
            partialCloseGrossPnl = legSign * closedShares * (execPrice - currentEntryPrice);
            tradedNotional = closeNotional;

            if (totalEntryNotionalBefore > 0m && totalEntryTransactionCostBefore > 0m)
            {
                decimal closedEntryNotional = closedShares * currentEntryPrice;
                deductedEntryCost = totalEntryTransactionCostBefore * closedEntryNotional / totalEntryNotionalBefore;
                if (deductedEntryCost < 0m)
                {
                    deductedEntryCost = 0m;
                }
            }
            else
            {
                deductedEntryCost = 0m;
            }
        }
    }
}
