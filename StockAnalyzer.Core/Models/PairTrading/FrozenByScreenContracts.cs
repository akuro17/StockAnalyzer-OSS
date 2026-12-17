#nullable enable

using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.PairTrading;

/// <summary>Explicit diagnostic budgets supplied by the caller's existing screening limits.</summary>
public sealed record FrozenByScreenOptions(int MaxFamilySize, int MaxReturnedRows)
{
    public const int MaximumFamilyCapacity = 20_000;
}

/// <summary>One fixed-family hypothesis. Unassessed rows have no rank, p-value, q-value, or decision.</summary>
public sealed record FrozenByScreenRow(
    PairCanonicalKey Pair,
    bool Attempted,
    string? UnassessedReason,
    int? Rank,
    double? RawPValue,
    double? AdjustedQValue,
    bool? MeetsNumericalByThreshold,
    EngleGrangerDirection? SelectedTestDirection,
    EngleGrangerDirection? DiagnosticResidualDirection,
    bool? EgKpssEvidenceConflict,
    UnitRootPrecheckResult? PrecheckA,
    UnitRootPrecheckResult? PrecheckB,
    int? EgLagYOnX,
    int? EgLagXOnY);

/// <summary>
/// The fixed-family numerical Benjamini-Yekutieli diagnostic, independent of the
/// legacy exploratory ranking. Current metadata and test calibration establish
/// neither point-in-time eligibility nor marginal null validity.
/// </summary>
public sealed record FrozenByScreenReport(
    string FamilyPolicy,
    string FamilySha256,
    int FamilySize,
    int AttemptedCount,
    int ValidCount,
    int UnassessedCount,
    int NumericalThresholdPassCount,
    int ExploratoryBhPassCount,
    double Alpha,
    double HarmonicFactor,
    string NumericalStatus,
    string GuaranteeStatus,
    ImmutableDictionary<string, int> PreFamilyExclusions,
    ImmutableDictionary<string, int> UnassessedReasonCounts,
    ImmutableArray<FrozenByScreenRow> Rows,
    bool AreRowsCapped);
