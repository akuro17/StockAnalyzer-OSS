using System;
using System.Diagnostics.CodeAnalysis;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Attested dataset generation evidence covering both the target dataset identity and all relevant writers.
/// Quarantine-only manifests or filesystem timestamps (<see cref="IsQuarantineOrTimestampOnly"/>) never establish freshness.
/// </summary>
public sealed record DatasetGenerationEvidence(
    string DatasetIdentity,
    string GenerationId,
    bool CoversAllRelevantWriters,
    bool IsQuarantineOrTimestampOnly = false)
{
    public bool IsVerifiedFor(string expectedDatasetIdentity)
        => !string.IsNullOrWhiteSpace(expectedDatasetIdentity)
           && !string.IsNullOrWhiteSpace(DatasetIdentity)
           && string.Equals(DatasetIdentity, expectedDatasetIdentity, StringComparison.Ordinal)
           && !string.IsNullOrWhiteSpace(GenerationId)
           && CoversAllRelevantWriters
           && !IsQuarantineOrTimestampOnly;
}

/// <summary>
/// Read-side verifier that reports whether an authoritative cross-writer generation is known for a dataset.
/// </summary>
public interface IDatasetGenerationVerifier
{
    DatasetGenerationEvidence? TryGetVerifiedGeneration(string datasetIdentity);
}

/// <summary>
/// Default D13 A read-only host verifier when no unified cross-writer generation publisher exists:
/// always reports unverified so cached entries bypass both lookup and insertion.
/// </summary>
public sealed class UnverifiedDatasetGenerationVerifier : IDatasetGenerationVerifier
{
    public static UnverifiedDatasetGenerationVerifier Instance { get; } = new();

    private UnverifiedDatasetGenerationVerifier() { }

    public DatasetGenerationEvidence? TryGetVerifiedGeneration(string datasetIdentity) => null;
}

/// <summary>Canonical dataset identity helpers shared across generation-gated read-only caches.</summary>
public static class DatasetGenerationIdentity
{
    public static string TimeFrameSeries(string canonicalSymbol, TimeFrame timeFrame)
        => $"{canonicalSymbol}:{timeFrame}";

    public static string Fundamentals(string canonicalSymbol)
        => $"fundamentals:{canonicalSymbol}";

    public static string SplitDividend(string canonicalSymbol)
        => $"split_dividend:{canonicalSymbol}";

    internal static bool TryVerify(
        IDatasetGenerationVerifier verifier,
        string datasetIdentity,
        [NotNullWhen(true)] out DatasetGenerationEvidence? verified)
    {
        verified = null;
        if (string.IsNullOrWhiteSpace(datasetIdentity))
        {
            return false;
        }

        DatasetGenerationEvidence? candidate;
        try
        {
            candidate = verifier.TryGetVerifiedGeneration(datasetIdentity);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }

        if (candidate is null || !candidate.IsVerifiedFor(datasetIdentity))
        {
            return false;
        }

        verified = candidate;
        return true;
    }
}
