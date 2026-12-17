#nullable enable

using System;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

internal enum PairTerminalFillKind
{
    NextOpen = 1,
    DelayedClose = 2,
}

/// <summary>A caller-declared simulation axis, not an assertion about an exchange calendar.</summary>
internal sealed class PairTerminalSessionPlan
{
    internal PairTerminalSessionPlan(string revisionId, ImmutableArray<DateOnly> sessions, DateOnly terminalDate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(revisionId);
        if (sessions.IsDefaultOrEmpty || sessions[^1] != terminalDate)
        {
            throw new ArgumentException("The ordered plan must end at its declared terminal date.", nameof(sessions));
        }

        for (int i = 1; i < sessions.Length; i++)
        {
            if (sessions[i] <= sessions[i - 1])
            {
                throw new ArgumentException("Planned sessions must be strictly ascending and unique.", nameof(sessions));
            }
        }

        RevisionId = revisionId;
        Sessions = sessions;
        TerminalDate = terminalDate;
    }

    internal string RevisionId { get; }

    internal ImmutableArray<DateOnly> Sessions { get; }

    internal DateOnly TerminalDate { get; }

    internal bool HasEarlierSession(DateOnly date) => date < TerminalDate && Sessions.BinarySearch(date) >= 0;
}

/// <summary>The in-process adapter must pin these immutable aligned bars to their two ordered revisions.</summary>
internal sealed record PairTerminalAlignment(
    AlignedPairData Data,
    PairBarFileGeneration GenerationY,
    PairBarFileGeneration GenerationX);

internal readonly record struct PairTerminalObservation(
    string Symbol,
    PairBarFileGeneration Generation,
    DateOnly Date,
    PairTerminalFillKind Kind,
    bool ActuallyObserved,
    decimal? Price,
    decimal SplitFactor,
    decimal Dividend);

internal sealed record PairTerminalRegistration(
    PairTerminalAlignment Snapshot,
    PairTerminalSessionPlan Plan,
    PairTerminalObservation LegY,
    PairTerminalObservation LegX);

/// <summary>
/// Internal trust boundary. Registrations come directly from an approved in-process
/// adapter, never from request fields, Parquet values, sidecars, or a mutable store.
/// No production adapter registers terminal observations at present.
/// </summary>
internal sealed class PairTerminalEvidenceRegistry(ImmutableArray<PairTerminalRegistration> registrations)
{
    internal bool TryGetPrices(
        PairTerminalAlignment snapshot,
        PairTerminalSessionPlan plan,
        PairTerminalFillKind kind,
        DualPriceBar legY,
        DualPriceBar legX,
        out decimal priceY,
        out decimal priceX)
    {
        priceY = 0m;
        priceX = 0m;
        if (registrations.IsDefaultOrEmpty || !snapshot.GenerationY.IsValid || !snapshot.GenerationX.IsValid
            || !legY.IsObserved || !legX.IsObserved
            || legY.TradingDate != plan.TerminalDate || legX.TradingDate != plan.TerminalDate
            || string.Equals(snapshot.Data.SymbolY, snapshot.Data.SymbolX, StringComparison.Ordinal))
        {
            return false;
        }

        bool found = false;
        foreach (PairTerminalRegistration registration in registrations)
        {
            if (!ReferenceEquals(registration.Plan, plan) || !ReferenceEquals(registration.Snapshot, snapshot)
                || !Matches(registration.LegY, snapshot.Data.SymbolY, snapshot.GenerationY, legY, kind)
                || !Matches(registration.LegX, snapshot.Data.SymbolX, snapshot.GenerationX, legX, kind))
            {
                continue;
            }

            if (found)
            {
                priceY = 0m;
                priceX = 0m;
                return false;
            }

            priceY = registration.LegY.Price!.Value;
            priceX = registration.LegX.Price!.Value;
            found = true;
        }

        return found;
    }

    private static bool Matches(
        PairTerminalObservation observation, string symbol, PairBarFileGeneration generation,
        DualPriceBar bar, PairTerminalFillKind kind)
    {
        decimal? recordedPrice = kind switch
        {
            PairTerminalFillKind.NextOpen => bar.RawOpen,
            PairTerminalFillKind.DelayedClose => bar.RawClose,
            _ => null,
        };

        return observation.ActuallyObserved
            && observation.Kind == kind
            && string.Equals(observation.Symbol, symbol, StringComparison.Ordinal)
            && observation.Generation == generation
            && observation.Date == bar.TradingDate
            && observation.Price is > 0m && observation.Price == recordedPrice
            && observation.SplitFactor > 0m && observation.SplitFactor == bar.SplitFactor
            && observation.Dividend >= 0m && observation.Dividend == bar.RawDividend;
    }
}

internal sealed record PairTerminalExecutionScope(
    PairTerminalAlignment Snapshot,
    PairTerminalSessionPlan Plan,
    PairTerminalEvidenceRegistry Registry,
    PairTerminalFillKind FillKind);

/// <summary>Same-run cash addition only; amounts already realized in the prefix are excluded.</summary>
internal sealed record PairProvenTerminalFill(
    DateOnly ScheduledAtClose,
    DateOnly ExecutedOn,
    PairTerminalFillKind FillKind,
    string PlanRevision,
    decimal GrossRealizedIncrement,
    decimal NetRealizedIncrement);
