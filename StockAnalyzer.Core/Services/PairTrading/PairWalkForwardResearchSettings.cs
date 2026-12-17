#nullable enable

using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>Optional per-user or per-run settings for the isolated pair research path.</summary>
public sealed record PairWalkForwardPreferenceOverrides(
    long? OosSessionBudget = null,
    long? SimulationPassBudget = null,
    long? PairDateVisitBudget = null,
    int? DefaultWindows = null,
    int? MinimumPsrSessions = null);

internal sealed record PairWalkForwardResearchSettings(PairWalkForwardCapacityPolicy Capacity, int MinimumPsrSessions)
{
    internal const string InvalidPsrDisplaySessions = "INVALID_PSR_DISPLAY_SESSIONS";

    internal static PairWalkForwardResearchSettings? Resolve(
        PairWalkForwardPreferenceOverrides? saved,
        PairWalkForwardPreferenceOverrides? explicitOverrides,
        PairWalkForwardCapacityPolicy? initialCapacity,
        out string? reason)
    {
        reason = FindInvalidReason(explicitOverrides) ?? FindInvalidReason(saved);
        if (reason is not null)
        {
            return null;
        }

        PairWalkForwardCapacityPolicy initial = initialCapacity ?? PairWalkForwardCapacityPolicy.Default;
        var capacity = new PairWalkForwardCapacityPolicy(
            explicitOverrides?.OosSessionBudget ?? saved?.OosSessionBudget ?? initial.OosSessionBudget,
            explicitOverrides?.SimulationPassBudget ?? saved?.SimulationPassBudget ?? initial.SimulationPassBudget,
            explicitOverrides?.PairDateVisitBudget ?? saved?.PairDateVisitBudget ?? initial.PairDateVisitBudget,
            explicitOverrides?.DefaultWindows ?? saved?.DefaultWindows ?? initial.DefaultWindows);
        if (!capacity.IsValid)
        {
            reason = PairWalkForwardAdmission.InvalidCapacity;
            return null;
        }

        return new(capacity, explicitOverrides?.MinimumPsrSessions ?? saved?.MinimumPsrSessions
            ?? PairWalkForwardOosReport.MinimumPsrSessions);
    }

    private static string? FindInvalidReason(PairWalkForwardPreferenceOverrides? preferences)
    {
        if (preferences is null)
        {
            return null;
        }

        if (preferences.OosSessionBudget is <= 0 || preferences.SimulationPassBudget is <= 0
            || preferences.PairDateVisitBudget is <= 0 || preferences.DefaultWindows is <= 0)
        {
            return PairWalkForwardAdmission.InvalidCapacity;
        }

        return preferences.MinimumPsrSessions is < NormalityAndTailMath.MinTailStatisticCount
            ? InvalidPsrDisplaySessions
            : null;
    }
}
