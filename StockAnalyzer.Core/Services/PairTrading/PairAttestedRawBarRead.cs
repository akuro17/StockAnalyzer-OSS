#nullable enable

using System;
using System.Collections.Immutable;
using System.Threading;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

public enum PairAttestedReadStatus
{
    Unavailable = 0,
    MissingSidecar,
    InvalidSidecar,
    UnverifiedSource,
    UnsupportedEvidenceIssuer,
    Verified,
}

public readonly record struct PairAttestedRawBarRead(
    PairAttestedReadStatus Status,
    PairAttestedRawBarSnapshot? Snapshot = null);

public readonly record struct PairBarFileGeneration(string Sha256, long ByteLength)
{
    internal bool IsValid
    {
        get
        {
            if (ByteLength <= 0 || Sha256 is not { Length: 64 })
            {
                return false;
            }

            foreach (char value in Sha256)
            {
                if (value is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
                {
                    return false;
                }
            }

            return true;
        }
    }
}

public enum PairAttestedSourceBasis
{
    Unknown = 0,
    LatestShareAdjusted,
}

public readonly record struct PairAttestedSession(DateOnly TradingDate, decimal SplitFactor);

/// <summary>
/// Result of a trusted read-only adapter holding one immutable market-data generation.
/// Neither a JSON flag nor matching file metadata grants this trust. The adapter must
/// establish its approved source and independently certified session/action coverage
/// before populating this object. Rows end at the requested cutoff; expected sessions
/// extend through the share-basis date and include explicit 1 for no-event sessions.
/// </summary>
public sealed record PairAttestedRawBarSnapshot(
    string CanonicalSymbol,
    string SourceId,
    PairAttestedSourceBasis SourceBasis,
    DateOnly? InclusiveCutoff,
    PairBarFileGeneration OpenedGeneration,
    PairBarFileGeneration EvidenceGeneration,
    DateOnly CoverageFirstSession,
    DateOnly ShareBasisDate,
    bool CorporateActionsComplete,
    ImmutableArray<PairAttestedSession> ExpectedSessions,
    ImmutableArray<PairRawBar> Rows)
{
    internal bool TryGetSuffixMultiplier(
        string symbol, DateOnly? endDate, CancellationToken cancellationToken, out decimal multiplier)
    {
        multiplier = 0m;
        if (!string.Equals(CanonicalSymbol, symbol, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(SourceId)
            || SourceBasis != PairAttestedSourceBasis.LatestShareAdjusted
            || InclusiveCutoff != endDate
            || OpenedGeneration != EvidenceGeneration
            || !OpenedGeneration.IsValid
            || !CorporateActionsComplete
            || Rows.IsDefaultOrEmpty
            || ExpectedSessions.IsDefaultOrEmpty
            || ExpectedSessions[0].TradingDate != CoverageFirstSession
            || ExpectedSessions[^1].TradingDate != ShareBasisDate
            || (endDate is { } requested && (requested < CoverageFirstSession || requested > ShareBasisDate)))
        {
            return false;
        }

        DateOnly lastAllowed = endDate ?? ShareBasisDate;
        int rowIndex = Rows.Length - 1;
        decimal suffix = 1m;
        decimal cumulative = 1m;
        for (int ix = ExpectedSessions.Length - 1; ix >= 0; ix--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PairAttestedSession session = ExpectedSessions[ix];
            if ((ix < ExpectedSessions.Length - 1 && session.TradingDate >= ExpectedSessions[ix + 1].TradingDate)
                || session.SplitFactor <= 0m)
            {
                return false;
            }

            try
            {
                if (session.TradingDate > lastAllowed)
                {
                    suffix = checked(suffix * session.SplitFactor);
                }
                else
                {
                    if (rowIndex < 0)
                    {
                        return false;
                    }

                    PairRawBar bar = Rows[rowIndex--];
                    if (bar.TradingDate != session.TradingDate
                        || bar.SplitFactor != session.SplitFactor
                        || bar.RawDividend is not decimal dividend || dividend < 0m
                        || (dividend > 0m && checked(dividend * cumulative) <= 0m)
                        || bar.RawClose <= 0m || checked(bar.RawClose * cumulative) <= 0m
                        || (bar.RawOpen is decimal open && (open <= 0m || checked(open * cumulative) <= 0m)))
                    {
                        return false;
                    }
                }

                // Also check the full interval, including factors that can overflow or
                // underflow only once the reconstruction walks backwards into in-scope bars.
                cumulative = checked(cumulative * session.SplitFactor);
                if (cumulative <= 0m || suffix <= 0m)
                {
                    return false;
                }
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        if (rowIndex >= 0)
        {
            return false;
        }

        multiplier = suffix;
        return true;
    }
}
