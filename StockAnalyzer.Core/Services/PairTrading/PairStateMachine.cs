#nullable enable

using System;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Pure 9-state deterministic finite state machine for pair-trading execution control.
/// Enforces strict priority short-circuiting, monotonic pending-exit escalation,
/// bounded entry guards (|z| &lt; StopZ), and post-exit cooldown discipline.
/// </summary>
public static class PairStateMachine
{
    public const string StrategyDisabledReason = "STRATEGY_DISABLED";
    public const string DataFaultEmergencyExitReason = "DATA_FAULT_EMERGENCY_EXIT";
    public const string InsufficientDataReason = "INSUFFICIENT_DATA";
    public const string RegimeBrokenReason = "REGIME_BROKEN";
    public const string PendingExitExecuteReason = "PENDING_EXIT_EXECUTE";
    public const string PendingExitEscalatedReason = "PENDING_EXIT_ESCALATED";
    public const string PendingExitDeferredReason = "PENDING_EXIT_DEFERRED";
    public const string CooldownActiveReason = "COOLDOWN_ACTIVE";
    public const string StopLossTriggeredReason = "STOP_LOSS_TRIGGERED";
    public const string MaxHoldingPeriodTriggeredReason = "MAX_HOLDING_PERIOD_TRIGGERED";
    public const string MeanReversionExitTriggeredReason = "MEAN_REVERSION_EXIT_TRIGGERED";
    public const string HoldOpenPositionReason = "HOLD_OPEN_POSITION";
    public const string EntryBlockedBeyondStopBoundReason = "ENTRY_BLOCKED_BEYOND_STOP_BOUND";
    public const string LongSpreadEntryScheduledReason = "LONG_SPREAD_ENTRY_SCHEDULED";
    public const string ShortSpreadEntryScheduledReason = "SHORT_SPREAD_ENTRY_SCHEDULED";
    public const string EntryBlockedLotSizingReason = "LOT_ROUNDING_ERROR_EXCEEDED";
    public const string EntryBlockedNextOpenNotTradableReason = "NEXT_OPEN_NOT_TRADABLE";
    public const string LongSpreadBiasReason = "LONG_SPREAD_BIAS";
    public const string ShortSpreadBiasReason = "SHORT_SPREAD_BIAS";
    public const string NeutralReason = "NEUTRAL";

    /// <summary>
    /// Evaluates one bar close against the 9-state FSM priority hierarchy.
    /// </summary>
    public static PairFsmTransition Evaluate(PairFsmEvaluationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.ZScore);

        PairTradingDefaults.ValidateZThresholds(input.EntryZ, input.ExitZ, input.StopZ, input.BiasZ);
        PairTradingDefaults.ValidateCooldownDays(input.CooldownTradingDays);

        if (input.MaxHoldingTradingDays < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(input),
                input.MaxHoldingTradingDays,
                "Maximum holding trading days must be at least 1.");
        }

        PairRuntimeOrthogonalState current = input.CurrentState;
        bool isOpen = current.PositionSide != PairPositionSide.Flat;
        int nextHoldingDays = isOpen ? current.HoldingTradingDays + 1 : 0;

        // Priority 1: Disabled
        if (!input.IsStrategyEnabled)
        {
            return new PairFsmTransition(
                State: PairFsmState.Disabled,
                Action: PairFsmAction.None,
                EffectiveExitPriority: current.PendingExitPriority,
                NextState: current,
                ReasonCodes: ImmutableArray.Create(StrategyDisabledReason));
        }

        // Priority 2: Data fault emergency exit when open
        if (isOpen && input.HasDataFault)
        {
            PairPendingExitPriority escalated =
                current.PendingExitPriority.Escalate(PairPendingExitPriority.DataFaultEmergencyExit);
            PairRuntimeOrthogonalState next = current with
            {
                PendingExitPriority = escalated,
                HoldingTradingDays = nextHoldingDays,
            };
            PairFsmAction action = input.BothLegsTradableNextOpen
                ? PairFsmAction.ExecutePendingExit
                : (current.PendingExitPriority == PairPendingExitPriority.None
                    ? PairFsmAction.ScheduleExit
                    : PairFsmAction.EscalatePendingExit);

            return new PairFsmTransition(
                State: PairFsmState.PendingExit,
                Action: action,
                EffectiveExitPriority: escalated,
                NextState: next,
                ReasonCodes: ImmutableArray.Create(DataFaultEmergencyExitReason));
        }

        bool hasValidZScore = input.ZScore.HasValue
            && input.ZScore.Value.HasValue
            && double.IsFinite(input.ZScore.Value.Value);

        // Priority 3: RegimeBroken (strictly dominates PendingExit, Cooldown, InsufficientData when open, Open, Flat)
        if (input.IsRegimeBroken)
        {
            if (isOpen)
            {
                PairPendingExitPriority escalated =
                    current.PendingExitPriority.Escalate(PairPendingExitPriority.RegimeBreakExit);
                PairRuntimeOrthogonalState next = current with
                {
                    PendingExitPriority = escalated,
                    HoldingTradingDays = nextHoldingDays,
                };
                return new PairFsmTransition(
                    State: PairFsmState.RegimeBroken,
                    Action: PairFsmAction.HaltRegimeBreak,
                    EffectiveExitPriority: escalated,
                    NextState: next,
                    ReasonCodes: ImmutableArray.Create(RegimeBrokenReason));
            }

            if (input.HasDataFault || !input.HasSufficientData || !hasValidZScore)
            {
                string reason = input.HasDataFault ? DataFaultEmergencyExitReason : InsufficientDataReason;
                return new PairFsmTransition(
                    State: PairFsmState.InsufficientData,
                    Action: PairFsmAction.None,
                    EffectiveExitPriority: PairPendingExitPriority.None,
                    NextState: current,
                    ReasonCodes: ImmutableArray.Create(reason));
            }

            return new PairFsmTransition(
                State: PairFsmState.RegimeBroken,
                Action: PairFsmAction.HaltRegimeBreak,
                EffectiveExitPriority: PairPendingExitPriority.None,
                NextState: current,
                ReasonCodes: ImmutableArray.Create(RegimeBrokenReason));
        }

        // Priority 4: Active PendingExit with monotonic escalation (never blocked by Unassessed Z-score)
        if (isOpen && current.PendingExitPriority != PairPendingExitPriority.None)
        {
            PairPendingExitPriority todayTrigger = hasValidZScore && input.HasSufficientData
                ? EvaluateOpenExitPriority(
                    current.PositionSide,
                    nextHoldingDays,
                    input.ZScore.Value!.Value,
                    input.ExitZ,
                    input.StopZ,
                    input.MaxHoldingTradingDays)
                : (nextHoldingDays >= input.MaxHoldingTradingDays
                    ? PairPendingExitPriority.MaxHoldingPeriodExit
                    : PairPendingExitPriority.None);

            PairPendingExitPriority escalated = current.PendingExitPriority.Escalate(todayTrigger);
            PairRuntimeOrthogonalState next = current with
            {
                PendingExitPriority = escalated,
                HoldingTradingDays = nextHoldingDays,
            };

            if (input.BothLegsTradableNextOpen)
            {
                return new PairFsmTransition(
                    State: PairFsmState.PendingExit,
                    Action: PairFsmAction.ExecutePendingExit,
                    EffectiveExitPriority: escalated,
                    NextState: next,
                    ReasonCodes: ImmutableArray.Create(PendingExitExecuteReason));
            }

            bool didEscalate = escalated > current.PendingExitPriority;
            return new PairFsmTransition(
                State: PairFsmState.PendingExit,
                Action: didEscalate ? PairFsmAction.EscalatePendingExit : PairFsmAction.HoldPosition,
                EffectiveExitPriority: escalated,
                NextState: next,
                ReasonCodes: ImmutableArray.Create(
                    didEscalate ? PendingExitEscalatedReason : PendingExitDeferredReason));
        }

        // Insufficient data / missing Z-score check (after open RegimeBroken and PendingExit guards)
        if (!isOpen && (input.HasDataFault || !input.HasSufficientData || !hasValidZScore))
        {
            string reason = input.HasDataFault ? DataFaultEmergencyExitReason : InsufficientDataReason;
            return new PairFsmTransition(
                State: PairFsmState.InsufficientData,
                Action: PairFsmAction.None,
                EffectiveExitPriority: PairPendingExitPriority.None,
                NextState: current,
                ReasonCodes: ImmutableArray.Create(reason));
        }

        if (isOpen && (!input.HasSufficientData || !hasValidZScore))
        {
            PairRuntimeOrthogonalState heldOnInsufficient = current with
            {
                HoldingTradingDays = nextHoldingDays,
            };
            return new PairFsmTransition(
                State: PairFsmState.InsufficientData,
                Action: PairFsmAction.HoldPosition,
                EffectiveExitPriority: current.PendingExitPriority,
                NextState: heldOnInsufficient,
                ReasonCodes: ImmutableArray.Create(InsufficientDataReason));
        }

        double zScore = input.ZScore.Value!.Value;

        // Priority 5: Cooldown (when flat)
        if (!isOpen && current.CooldownRemainingDays > 0)
        {
            PairRuntimeOrthogonalState next = current with
            {
                CooldownRemainingDays = current.CooldownRemainingDays - 1,
            };

            return new PairFsmTransition(
                State: PairFsmState.Cooldown,
                Action: PairFsmAction.EnterCooldown,
                EffectiveExitPriority: PairPendingExitPriority.None,
                NextState: next,
                ReasonCodes: ImmutableArray.Create(CooldownActiveReason));
        }

        // Priority 6: Open position (LongYShortX or ShortYLongX)
        if (isOpen)
        {
            PairPendingExitPriority exitTrigger = EvaluateOpenExitPriority(
                current.PositionSide,
                nextHoldingDays,
                zScore,
                input.ExitZ,
                input.StopZ,
                input.MaxHoldingTradingDays);

            if (exitTrigger != PairPendingExitPriority.None)
            {
                PairRuntimeOrthogonalState next = current with
                {
                    PendingExitPriority = exitTrigger,
                    HoldingTradingDays = nextHoldingDays,
                };
                PairFsmAction action = input.BothLegsTradableNextOpen
                    ? PairFsmAction.ExecutePendingExit
                    : PairFsmAction.ScheduleExit;

                return new PairFsmTransition(
                    State: PairFsmState.PendingExit,
                    Action: action,
                    EffectiveExitPriority: exitTrigger,
                    NextState: next,
                    ReasonCodes: ImmutableArray.Create(GetExitReasonCode(exitTrigger)));
            }

            PairRuntimeOrthogonalState heldState = current with
            {
                HoldingTradingDays = nextHoldingDays,
            };
            PairFsmState openState = current.PositionSide == PairPositionSide.LongYShortX
                ? PairFsmState.OpenLongSpread
                : PairFsmState.OpenShortSpread;

            return new PairFsmTransition(
                State: openState,
                Action: PairFsmAction.HoldPosition,
                EffectiveExitPriority: PairPendingExitPriority.None,
                NextState: heldState,
                ReasonCodes: ImmutableArray.Create(HoldOpenPositionReason));
        }

        // Priority 7 & 8: Flat (BiasedWatch vs FlatReady) with bounded entry guard |z| < StopZ
        double absZ = Math.Abs(zScore);
        if (absZ >= input.StopZ)
        {
            return new PairFsmTransition(
                State: PairFsmState.BiasedWatch,
                Action: PairFsmAction.None,
                EffectiveExitPriority: PairPendingExitPriority.None,
                NextState: current,
                ReasonCodes: ImmutableArray.Create(EntryBlockedBeyondStopBoundReason));
        }

        if (zScore <= -input.EntryZ)
        {
            return EvaluateEntrySchedule(
                current,
                PairFsmAction.ScheduleLongSpreadEntry,
                LongSpreadEntryScheduledReason,
                input.PassedLotSizing,
                input.BothLegsTradableNextOpen);
        }

        if (zScore >= input.EntryZ)
        {
            return EvaluateEntrySchedule(
                current,
                PairFsmAction.ScheduleShortSpreadEntry,
                ShortSpreadEntryScheduledReason,
                input.PassedLotSizing,
                input.BothLegsTradableNextOpen);
        }

        if (zScore <= -input.BiasZ)
        {
            return new PairFsmTransition(
                State: PairFsmState.BiasedWatch,
                Action: PairFsmAction.None,
                EffectiveExitPriority: PairPendingExitPriority.None,
                NextState: current,
                ReasonCodes: ImmutableArray.Create(LongSpreadBiasReason));
        }

        if (zScore >= input.BiasZ)
        {
            return new PairFsmTransition(
                State: PairFsmState.BiasedWatch,
                Action: PairFsmAction.None,
                EffectiveExitPriority: PairPendingExitPriority.None,
                NextState: current,
                ReasonCodes: ImmutableArray.Create(ShortSpreadBiasReason));
        }

        return new PairFsmTransition(
            State: PairFsmState.FlatReady,
            Action: PairFsmAction.None,
            EffectiveExitPriority: PairPendingExitPriority.None,
            NextState: current,
            ReasonCodes: ImmutableArray.Create(NeutralReason));
    }

    /// <summary>
    /// Creates the orthogonal runtime state immediately after an entry fill executes at bar open.
    /// HoldingTradingDays starts at 0 and is incremented uniformly at each bar close while open.
    /// </summary>
    public static PairRuntimeOrthogonalState ApplyEntryFill(
        PairPositionSide side,
        DateOnly entryDate,
        double entryHedgeRatio,
        int sharesY,
        int sharesX)
    {
        if (side == PairPositionSide.Flat)
        {
            throw new ArgumentException("Entry fill side cannot be Flat.", nameof(side));
        }

        if (sharesY <= 0 || sharesX <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sharesY),
                "Entry share counts must be strictly positive.");
        }

        return new PairRuntimeOrthogonalState(
            PositionSide: side,
            EntryDate: entryDate,
            HoldingTradingDays: 0,
            CooldownRemainingDays: 0,
            PendingExitPriority: PairPendingExitPriority.None,
            EntryHedgeRatio: entryHedgeRatio,
            SharesY: sharesY,
            SharesX: sharesX,
            CumulativeBorrowCost: 0m,
            CumulativeNetDividends: 0m);
    }

    /// <summary>
    /// Creates the orthogonal runtime state immediately after an exit fill executes.
    /// </summary>
    public static PairRuntimeOrthogonalState ApplyExitFill(int cooldownTradingDays)
    {
        PairTradingDefaults.ValidateCooldownDays(cooldownTradingDays);

        return new PairRuntimeOrthogonalState(
            PositionSide: PairPositionSide.Flat,
            EntryDate: null,
            HoldingTradingDays: 0,
            CooldownRemainingDays: cooldownTradingDays,
            PendingExitPriority: PairPendingExitPriority.None,
            EntryHedgeRatio: 0.0,
            SharesY: 0,
            SharesX: 0,
            CumulativeBorrowCost: 0m,
            CumulativeNetDividends: 0m);
    }

    internal static string GetExitReasonCode(PairPendingExitPriority priority)
    {
        return priority switch
        {
            PairPendingExitPriority.StopLossExit => StopLossTriggeredReason,
            PairPendingExitPriority.MaxHoldingPeriodExit => MaxHoldingPeriodTriggeredReason,
            PairPendingExitPriority.MeanReversionExit => MeanReversionExitTriggeredReason,
            PairPendingExitPriority.RegimeBreakExit => RegimeBrokenReason,
            PairPendingExitPriority.DataFaultEmergencyExit => DataFaultEmergencyExitReason,
            _ => HoldOpenPositionReason,
        };
    }

    private static PairFsmTransition EvaluateEntrySchedule(
        PairRuntimeOrthogonalState current,
        PairFsmAction entryAction,
        string scheduledReason,
        bool passedLotSizing,
        bool bothLegsTradableNextOpen)
    {
        if (!passedLotSizing)
        {
            return new PairFsmTransition(
                State: PairFsmState.BiasedWatch,
                Action: PairFsmAction.None,
                EffectiveExitPriority: PairPendingExitPriority.None,
                NextState: current,
                ReasonCodes: ImmutableArray.Create(EntryBlockedLotSizingReason));
        }

        if (!bothLegsTradableNextOpen)
        {
            return new PairFsmTransition(
                State: PairFsmState.BiasedWatch,
                Action: PairFsmAction.None,
                EffectiveExitPriority: PairPendingExitPriority.None,
                NextState: current,
                ReasonCodes: ImmutableArray.Create(EntryBlockedNextOpenNotTradableReason));
        }

        return new PairFsmTransition(
            State: PairFsmState.BiasedWatch,
            Action: entryAction,
            EffectiveExitPriority: PairPendingExitPriority.None,
            NextState: current,
            ReasonCodes: ImmutableArray.Create(scheduledReason));
    }

    private static PairPendingExitPriority EvaluateOpenExitPriority(
        PairPositionSide positionSide,
        int holdingDaysAfterBar,
        double zScore,
        double exitZ,
        double stopZ,
        int maxHoldingTradingDays)
    {
        bool isStopLoss = positionSide == PairPositionSide.LongYShortX
            ? zScore <= -stopZ
            : zScore >= stopZ;
        if (isStopLoss)
        {
            return PairPendingExitPriority.StopLossExit;
        }

        if (holdingDaysAfterBar >= maxHoldingTradingDays)
        {
            return PairPendingExitPriority.MaxHoldingPeriodExit;
        }

        bool isMeanReversion = positionSide == PairPositionSide.LongYShortX
            ? zScore >= -exitZ
            : zScore <= exitZ;
        if (isMeanReversion)
        {
            return PairPendingExitPriority.MeanReversionExit;
        }

        return PairPendingExitPriority.None;
    }
}
