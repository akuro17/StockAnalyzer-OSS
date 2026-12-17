#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>Request-local diagnostic; the allowed hypothesis set is immutable before evaluation.</summary>
internal sealed class FrozenByScreenCollector(
    ImmutableArray<PairCanonicalKey> family,
    ImmutableDictionary<string, int> preFamilyExclusions)
{
    private const string FamilyPolicy = "CANONICAL_PAIRS_CURRENT_METADATA_PREFILTER";
    private const string GuaranteeStatus = "NOT_ESTABLISHED_PIT_OR_MARGINAL_VALIDITY";
    private const string NotAttempted = "BY_NOT_ATTEMPTED";
    private const string InsufficientCoverage = "BY_INCOMPLETE_FORMATION_COVERAGE";
    private const string UnassessedI1 = "BY_I1_HEURISTIC_UNASSESSED";
    private const string FailedI1 = "BY_I1_HEURISTIC_NOT_MET";
    private const string InvalidMarginal = "BY_BIDIRECTIONAL_EG_UNASSESSED";
    private readonly Dictionary<string, FrozenByScreenRow> _rows = new(StringComparer.Ordinal);

    internal void RecordUnavailable(PairCanonicalKey pair, string reason, bool attempted = false) =>
        _rows.Add(pair.PairId, EmptyRow(pair, reason, attempted));

    internal void Evaluate(
        PairCanonicalKey pair,
        ReadOnlySpan<double> logA,
        ReadOnlySpan<double> logB,
        int requestedLength,
        EngleGrangerResult eg,
        KpssResult kpss,
        CancellationToken cancellationToken)
    {
        if (logA.Length != requestedLength || logB.Length != requestedLength)
        {
            RecordUnavailable(pair, InsufficientCoverage, attempted: true);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        UnitRootPrecheckResult preA = EngleGrangerKernel.RunUnitRootPrecheck(pair.SymbolA, logA);
        cancellationToken.ThrowIfCancellationRequested();
        UnitRootPrecheckResult preB = EngleGrangerKernel.RunUnitRootPrecheck(pair.SymbolB, logB);
        FrozenByScreenRow row = EmptyRow(pair, UnassessedI1, attempted: true) with
        {
            PrecheckA = preA,
            PrecheckB = preB,
            DiagnosticResidualDirection = EngleGrangerDirection.YOnX,
        };

        // The existing precheck distinguishes the two strict threshold inequalities.
        // Its false flag alone does not distinguish a failed test from missing evidence.
        if (HasPValue(preA.LevelAdfPValue) && HasPValue(preA.DiffAdfPValue)
            && HasPValue(preB.LevelAdfPValue) && HasPValue(preB.DiffAdfPValue))
        {
            row = row with { UnassessedReason = FailedI1 };
            if (preA.IsIntegratedOrderOne && preB.IsIntegratedOrderOne)
            {
                row = row with { UnassessedReason = InvalidMarginal };
                if (eg.YOnX.SampleSize == requestedLength && eg.XOnY.SampleSize == requestedLength
                    && HasPValue(eg.YOnX.RawPValue) && HasPValue(eg.XOnY.RawPValue)
                    && eg.YOnX.AdfStatistic.HasValue && eg.XOnY.AdfStatistic.HasValue
                    && HasPValue(eg.BonferroniPValue))
                {
                    row = row with
                    {
                        UnassessedReason = null,
                        RawPValue = eg.BonferroniPValue.Value,
                        SelectedTestDirection = eg.SelectedDirection,
                        EgKpssEvidenceConflict = kpss.PValue.HasValue
                            ? eg.PassesAtAlpha5Percent && kpss.RejectsStationarityAt5Percent
                            : null,
                        EgLagYOnX = eg.YOnX.SelectedLag,
                        EgLagXOnY = eg.XOnY.SelectedLag,
                    };
                }
            }
        }

        _rows.Add(pair.PairId, row);
    }

    internal FrozenByScreenReport Build(double alpha, int rowLimit, int exploratoryBhPassCount,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var validSubset = new List<BhFdrInput>();
        var reasons = new Dictionary<string, int>(StringComparer.Ordinal);
        int attempted = 0;
        foreach (PairCanonicalKey pair in family)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Normalized pair identifiers contain no newlines, so the framing is unique.
            digest.AppendData(Encoding.UTF8.GetBytes(pair.PairId + "\n"));
            if (_rows.TryGetValue(pair.PairId, out FrozenByScreenRow? row))
            {
                attempted += row.Attempted ? 1 : 0;
                if (row.RawPValue is { } p)
                {
                    validSubset.Add(new(pair, p));
                    continue;
                }
            }

            string reason = row?.UnassessedReason ?? NotAttempted;
            reasons[reason] = reasons.TryGetValue(reason, out int count) ? count + 1 : 1;
        }

        BhFdrResultItem[] adjusted = FrozenByFdrKernel.Apply(family.Length, CollectionsMarshal.AsSpan(validSubset), alpha, cancellationToken);
        var ranks = new Dictionary<string, BhFdrResultItem>(adjusted.Length, StringComparer.Ordinal);
        int thresholdPass = 0;
        foreach (BhFdrResultItem result in adjusted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ranks.Add(result.Pair.PairId, result);
            thresholdPass += result.IsSignificant ? 1 : 0;
        }

        int returned = Math.Min(rowLimit, family.Length);
        var rows = ImmutableArray.CreateBuilder<FrozenByScreenRow>(returned);
        for (int i = 0; i < returned; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PairCanonicalKey pair = family[i];
            FrozenByScreenRow row = _rows.TryGetValue(pair.PairId, out FrozenByScreenRow? evaluated)
                ? evaluated
                : EmptyRow(pair, NotAttempted, attempted: false);
            if (ranks.TryGetValue(pair.PairId, out BhFdrResultItem result))
            {
                row = row with
                {
                    Rank = result.Rank,
                    AdjustedQValue = result.AdjustedQValue,
                    MeetsNumericalByThreshold = result.IsSignificant,
                };
            }

            rows.Add(row);
        }

        var report = new FrozenByScreenReport(FamilyPolicy, Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant(),
            family.Length, attempted, adjusted.Length, family.Length - adjusted.Length, thresholdPass,
            exploratoryBhPassCount, alpha, FrozenByFdrKernel.HarmonicFactor(family.Length, cancellationToken),
            family.IsEmpty ? "NO_ELIGIBLE_PAIRS" : adjusted.Length == 0 ? "NO_VALID_P_VALUES" : "NUMERICAL_DIAGNOSTIC_ONLY",
            GuaranteeStatus, preFamilyExclusions, reasons.ToImmutableDictionary(StringComparer.Ordinal), rows.MoveToImmutable(),
            returned < family.Length);
        cancellationToken.ThrowIfCancellationRequested();
        return report;
    }

    private static FrozenByScreenRow EmptyRow(PairCanonicalKey pair, string reason, bool attempted) =>
        new(pair, attempted, reason, null, null, null, null, null, null, null, null, null, null, null);

    private static bool HasPValue(HonestValue<double?> value) =>
        value.HasValue && value.Value is { } p && FrozenByFdrKernel.IsValidPValue(p);
}
