#nullable enable

using System;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

internal readonly record struct PairWalkForwardBudget(
    long OosSessions, long SimulationPasses, long PairDateVisits);

/// <summary>Resource preferences, not mathematical or hardware-imposed upper bounds.</summary>
internal sealed record PairWalkForwardCapacityPolicy(
    long OosSessionBudget, long SimulationPassBudget, long PairDateVisitBudget, int DefaultWindows)
{
    internal static PairWalkForwardCapacityPolicy Default { get; } = new(2_520, 40, 25_200, 20);

    internal bool IsValid =>
        OosSessionBudget > 0 && SimulationPassBudget > 0 && PairDateVisitBudget > 0 && DefaultWindows > 0;
}

internal sealed record PairWalkForwardAdmission(
    PairBacktestRequest EngineRequest,
    PairCanonicalKey Pair,
    DateOnly Start,
    DateOnly End,
    int MaxWindows,
    int Step,
    int MaximumRowsPerLeg,
    PairWalkForwardBudget Budget)
{
    internal const string InvalidArgument = "INVALID_ARGUMENT";
    internal const string InvalidCapacity = "INVALID_RESOURCE_BUDGET";
    internal const string LimitExceeded = "LIMIT_EXCEEDED";
    internal const string OosDimension = "OOS_SESSIONS";
    internal const string PassDimension = "SIMULATION_PASSES";
    internal const string VisitDimension = "PAIR_DATE_VISITS";

    // The only implemented path. Keep this count at the actual Core dispatch seam.
    private const int PrimaryPassesPerWindow = 1;

    internal static PairWalkForwardAdmission? TryCreate(
        PairWalkForwardRequest request, out string? status, out string? reason,
        PairWalkForwardCapacityPolicy? capacity = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        status = InvalidArgument;
        capacity ??= PairWalkForwardCapacityPolicy.Default;
        if (!capacity.IsValid)
        {
            reason = InvalidCapacity;
            return null;
        }

        reason = "INVALID_WINDOW_OR_CAPITAL";
        int windows = request.MaxWindows ?? capacity.DefaultWindows;
        int step = request.StepDays ?? request.TradingPeriodDays;
        if (request.StartDate is not { } start || request.EndDate is not { } end || start > end
            || windows < 1
            || request.FormationLookbackDays < PairTradingDefaults.MinEngleGrangerSampleSize
            || request.TradingPeriodDays < 1 || step < request.TradingPeriodDays
            || request.WindowMode != PairWalkForwardWindowMode.Rolling
            || request.BoundaryPolicy != WalkForwardBoundaryPolicyType.ForceCloseAtWindowEnd
            || request.CapitalBaseMode != PairCapitalBaseMode.GrossNotional
            || request.AllocatedGrossCapital <= 0m)
        {
            return null;
        }

        if (!TickerSymbol.TryCanonicalizeNonSynthetic(request.SymbolY, out string y)
            || !TickerSymbol.TryCanonicalizeNonSynthetic(request.SymbolX, out string x)
            || !string.Equals(y, request.SymbolY, StringComparison.Ordinal)
            || !string.Equals(x, request.SymbolX, StringComparison.Ordinal))
        {
            reason = "INVALID_DIRECTED_CANONICAL_PAIR";
            return null;
        }

        PairCanonicalKey pair;
        try
        {
            pair = PairCanonicalKey.Create(y, x);
        }
        catch (ArgumentException)
        {
            reason = "INVALID_DIRECTED_CANONICAL_PAIR";
            return null;
        }

        if (request.IncludeCostSensitivityGrid || request.IncludeBreakEvenCost || request.OptimalThreshold is not null
            || request.DsrTrialCount.HasValue || request.TrialSharpeVariance.HasValue
            || !request.PlaceboPoolSymbols.IsDefaultOrEmpty || request.PlaceboIterations.HasValue || request.PlaceboSeed.HasValue
            || request.RegimeSplitMode != RegimeSplitMode.None || request.RegimeMonitor is not null
            || request.RiskFreeRateAnnualPercent != 0.0
            || request.EgResidualDirectionPolicy != EgResidualDirectionPolicy.ForceYOnX
            || request.SpreadModel?.Neutralization == NeutralizationMode.MarketBetaNeutral)
        {
            reason = "UNSUPPORTED_WALK_FORWARD_OPTION";
            return null;
        }

        long days = InclusiveCalendarDays(start, end);
        if (!TryMeasurePrimary(windows, request.TradingPeriodDays, days,
            out PairWalkForwardBudget budget, out reason, capacity))
        {
            status = LimitExceeded;
            return null;
        }

        var parameters = new PairBacktestRequest(y, x, start, end, request.FormationLookbackDays,
            request.TradingPeriodDays, request.ZScoreWindow, request.EntryZ, request.ExitZ, request.StopZ,
            request.BiasZ, request.CooldownTradingDays, request.MaxHoldingTradingDays,
            request.AllocatedGrossCapital, request.CapitalBaseMode, request.RiskFreeRateAnnualPercent,
            request.OneWayCostBps, request.AnnualBorrowRatePercent, request.LotSizeYOverride,
            request.LotSizeXOverride, MarketProfileId: request.MarketProfileId, StrictPriceBasis: true)
        {
            HedgeModel = request.HedgeModel,
            SpreadModel = request.SpreadModel,
            RegimeMonitor = request.RegimeMonitor,
            MarketConventions = request.MarketConventions,
        };
        try
        {
            PairBacktestEngine.ValidateWalkForwardParameters(parameters);
        }
        catch (ArgumentException)
        {
            reason = "INVALID_ENGINE_PARAMETERS";
            return null;
        }

        status = reason = null;
        // DateOnly's representable interval is strictly within Int32. Keep the checked cast
        // and independent raw per-leg row ceiling derived from that actual interval.
        return new(parameters, pair, start, end, windows, step, checked((int)days), budget);
    }

    internal static long InclusiveCalendarDays(DateOnly start, DateOnly end) =>
        checked((long)end.DayNumber - start.DayNumber + 1);

    internal static bool TryMeasurePrimary(int windows, int daysPerWindow, long calendarDays,
        out PairWalkForwardBudget budget, out string? dimension, PairWalkForwardCapacityPolicy capacity) =>
        TryMeasure(windows, daysPerWindow, PrimaryPassesPerWindow, calendarDays, out budget, out dimension, capacity);

    // Units remain distinct: planned OOS day slots, engine invocations, and upper pair-date slots.
    // It is deliberately not a raw file-byte or elapsed-time budget.
    internal static bool TryMeasure(long windows, long daysPerWindow, long passesPerWindow, long calendarDays,
        out PairWalkForwardBudget budget, out string? dimension, PairWalkForwardCapacityPolicy? capacity = null)
    {
        budget = default;
        capacity ??= PairWalkForwardCapacityPolicy.Default;
        if (!capacity.IsValid)
        {
            dimension = InvalidCapacity;
            return false;
        }

        dimension = OosDimension;
        if (windows <= 0 || daysPerWindow <= 0 || passesPerWindow <= 0 || calendarDays <= 0)
        {
            return false;
        }

        try
        {
            long sessions = checked(windows * daysPerWindow);
            if (sessions > capacity.OosSessionBudget)
            {
                return false;
            }

            dimension = PassDimension;
            long passes = checked(windows * passesPerWindow);
            if (passes > capacity.SimulationPassBudget)
            {
                return false;
            }

            dimension = VisitDimension;
            long visits = checked(passes * calendarDays);
            if (visits > capacity.PairDateVisitBudget)
            {
                return false;
            }

            budget = new(sessions, passes, visits);
            dimension = null;
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }
}
