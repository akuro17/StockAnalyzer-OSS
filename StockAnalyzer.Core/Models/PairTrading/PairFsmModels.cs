using System;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.PairTrading;

/// <summary>
/// Nine-state priority-short-circuiting finite state machine for two-leg pair trading.
/// </summary>
public enum PairFsmState
{
    Disabled = 0,
    InsufficientData = 1,
    RegimeBroken = 2,
    PendingExit = 3,
    Cooldown = 4,
    OpenLongSpread = 5,
    OpenShortSpread = 6,
    BiasedWatch = 7,
    FlatReady = 8,
}

/// <summary>
/// Monotonically escalating exit priority for pending two-leg exits.
/// </summary>
public enum PairPendingExitPriority
{
    None = 0,
    MeanReversionExit = 1,
    MaxHoldingPeriodExit = 2,
    StopLossExit = 3,
    RegimeBreakExit = 4,
    DataFaultEmergencyExit = 5,
}

/// <summary>
/// Extension helpers enforcing monotonic priority escalation for pending pair exits.
/// </summary>
public static class PairPendingExitPriorityExtensions
{
    public static PairPendingExitPriority Escalate(
        this PairPendingExitPriority current,
        PairPendingExitPriority candidate)
    {
        if (!Enum.IsDefined(current))
        {
            throw new ArgumentOutOfRangeException(
                nameof(current),
                current,
                "Current exit priority is not a defined PairPendingExitPriority value.");
        }

        if (!Enum.IsDefined(candidate))
        {
            throw new ArgumentOutOfRangeException(
                nameof(candidate),
                candidate,
                "Candidate exit priority is not a defined PairPendingExitPriority value.");
        }

        return candidate > current ? candidate : current;
    }
}

/// <summary>
/// Discrete action emitted by the pair-trading finite state machine on a trading bar.
/// </summary>
public enum PairFsmAction
{
    None = 0,
    ScheduleLongSpreadEntry = 1,
    ScheduleShortSpreadEntry = 2,
    ScheduleExit = 3,
    EscalatePendingExit = 4,
    ExecutePendingExit = 5,
    HoldPosition = 6,
    EnterCooldown = 7,
    HaltRegimeBreak = 8,
}

/// <summary>
/// Immutable orthogonal runtime state tracked bar-by-bar across a pair-trading simulation.
/// </summary>
public readonly record struct PairRuntimeOrthogonalState(
    PairPositionSide PositionSide,
    DateOnly? EntryDate,
    int HoldingTradingDays,
    int CooldownRemainingDays,
    PairPendingExitPriority PendingExitPriority,
    double EntryHedgeRatio,
    int SharesY,
    int SharesX,
    decimal CumulativeBorrowCost,
    decimal CumulativeNetDividends)
{
    public static PairRuntimeOrthogonalState Initial { get; } = new(
        PositionSide: PairPositionSide.Flat,
        EntryDate: null,
        HoldingTradingDays: 0,
        CooldownRemainingDays: 0,
        PendingExitPriority: PairPendingExitPriority.None,
        EntryHedgeRatio: 0.0,
        SharesY: 0,
        SharesX: 0,
        CumulativeBorrowCost: 0m,
        CumulativeNetDividends: 0m);
}

/// <summary>
/// Per-bar input snapshot supplied to the pair-trading finite state machine evaluator.
/// </summary>
public sealed record PairFsmEvaluationInput(
    DateOnly TradingDate,
    bool IsStrategyEnabled,
    bool HasSufficientData,
    bool HasDataFault,
    bool IsRegimeBroken,
    bool BothLegsTradableNextOpen,
    bool PassedLotSizing,
    HonestValue<double?> ZScore,
    double EntryZ,
    double ExitZ,
    double StopZ,
    double BiasZ,
    int MaxHoldingTradingDays,
    int CooldownTradingDays,
    PairRuntimeOrthogonalState CurrentState);

/// <summary>
/// Deterministic transition output emitted by the pair-trading finite state machine.
/// </summary>
public sealed record PairFsmTransition(
    PairFsmState State,
    PairFsmAction Action,
    PairPendingExitPriority EffectiveExitPriority,
    PairRuntimeOrthogonalState NextState,
    ImmutableArray<string> ReasonCodes);
