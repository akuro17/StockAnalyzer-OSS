#nullable enable

using System;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Services.PairTrading;

public sealed record PairWalkForwardSettingsPreviewResult(
    bool Accepted, string? Reason, int RequestedWindows, long? OosSessions,
    long? SimulationPasses, long? PairDateVisits, int? MinimumPsrSessions);

/// <summary>Only the no-I/O resource preflight of the isolated Pair Trading Core path.</summary>
public static class PairWalkForwardSettingsPreview
{
    private static readonly PairWalkForwardCapacityPolicy s_defaultCapacity = PairWalkForwardCapacityPolicy.Default;

    public const string InvalidSchedule = "INVALID_PREVIEW_SCHEDULE";
    public const string InvalidResourcePreference = PairWalkForwardAdmission.InvalidCapacity;
    public const string InvalidPsrDisplaySessions = PairWalkForwardResearchSettings.InvalidPsrDisplaySessions;
    public const string OosSessionLimit = PairWalkForwardAdmission.OosDimension;
    public const string SimulationPassLimit = PairWalkForwardAdmission.PassDimension;
    public const string PairDateLimit = PairWalkForwardAdmission.VisitDimension;

    public static PairWalkForwardPreferenceOverrides Defaults { get; } = new(
        s_defaultCapacity.OosSessionBudget, s_defaultCapacity.SimulationPassBudget,
        s_defaultCapacity.PairDateVisitBudget, s_defaultCapacity.DefaultWindows,
        PairWalkForwardOosReport.MinimumPsrSessions);

    public static int MathematicalMinimumPsrSessions => NormalityAndTailMath.MinTailStatisticCount;

    public static PairWalkForwardSettingsPreviewResult Evaluate(
        DateOnly start, DateOnly end, int evaluationSessions, int? requestedWindows,
        PairWalkForwardPreferenceOverrides? savedPreferences,
        PairWalkForwardPreferenceOverrides? explicitPreferences = null)
    {
        PairWalkForwardResearchSettings? settings = PairWalkForwardResearchSettings.Resolve(
            savedPreferences, explicitPreferences, initialCapacity: null, out string? reason);
        if (settings is null)
        {
            return new(false, reason, 0, null, null, null, null);
        }

        int windows = requestedWindows ?? settings.Capacity.DefaultWindows;
        if (start > end || evaluationSessions < 1 || windows < 1)
        {
            return new(false, InvalidSchedule, windows, null, null, null, settings.MinimumPsrSessions);
        }

        long days = PairWalkForwardAdmission.InclusiveCalendarDays(start, end);
        if (!PairWalkForwardAdmission.TryMeasurePrimary(windows, evaluationSessions, days,
            out PairWalkForwardBudget budget, out reason, settings.Capacity))
        {
            return new(false, reason, windows, null, null, null, settings.MinimumPsrSessions);
        }

        return new(true, null, windows, budget.OosSessions, budget.SimulationPasses, budget.PairDateVisits,
            settings.MinimumPsrSessions);
    }
}
