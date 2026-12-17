#nullable enable

using System;
using System.Collections.Immutable;
using System.Threading;

namespace StockAnalyzer.Core.Services.PairTrading;

internal readonly record struct PairWalkForwardMark(DateOnly Date, decimal? NetChangeFromFoldStart);

internal sealed record PairWalkForwardWindow(
    int Index, DateOnly FormationStart, DateOnly FormationEnd, DateOnly EvaluationStart, DateOnly EvaluationEnd,
    ImmutableArray<DateOnly> Sessions, ImmutableArray<PairWalkForwardMark> UnionLedger,
    PairTerminalRunResult? Terminal, string? UnavailableReason)
{
    internal bool Complete => UnavailableReason is null;
}

internal readonly record struct PairWalkForwardEquityPoint(
    DateOnly Date, decimal NetMonetaryChange, decimal ReturnOnFixedCapital, decimal AnalysisEquity);

internal sealed record PairWalkForwardLedger(
    decimal? NetPnl, decimal? SignedMaxDrawdown, bool? CapitalExhausted, bool? EquityDeficit,
    ImmutableArray<PairWalkForwardEquityPoint> Equity, string? UnavailableReason)
{
    internal const string IncompleteEvidence = "INCOMPLETE_WALK_FORWARD_EVIDENCE";
    internal const string NoCompleteWindow = "NO_COMPLETE_WINDOW";
    internal const string ArithmeticOverflow = "WALK_FORWARD_ARITHMETIC_OVERFLOW";

    internal static PairWalkForwardLedger Unavailable(string reason) =>
        new(null, null, null, null, ImmutableArray<PairWalkForwardEquityPoint>.Empty, reason);

    internal static PairWalkForwardLedger Reduce(decimal capital, ImmutableArray<PairWalkForwardWindow> windows,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capital);
        cancellationToken.ThrowIfCancellationRequested();
        if (windows.IsEmpty)
        {
            return Unavailable(NoCompleteWindow);
        }

        var series = ImmutableArray.CreateBuilder<PairWalkForwardEquityPoint>();
        decimal previousEquity = capital;
        decimal pastNet = 0m;
        decimal peak = capital;
        decimal drawdown = 0m;
        DateOnly? previousDate = null;
        DateOnly? priorUnionDate = null;
        bool exhausted = false;
        bool deficit = false;

        try
        {
            foreach (PairWalkForwardWindow window in windows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!window.Complete || window.Sessions.IsDefaultOrEmpty || window.UnionLedger.IsDefaultOrEmpty)
                {
                    return Unavailable(IncompleteEvidence);
                }

                int sessionIndex = 0;
                decimal? finalFoldNet = null;
                foreach (PairWalkForwardMark mark in window.UnionLedger)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (mark.Date < window.EvaluationStart || mark.Date > window.EvaluationEnd
                        || (priorUnionDate.HasValue && mark.Date <= priorUnionDate.Value))
                    {
                        return Unavailable(IncompleteEvidence);
                    }

                    priorUnionDate = mark.Date;
                    // The engine retains union-only gap observations separately. They do not become
                    // scheduled returns and no fabricated zero is inserted for a missing common key.
                    if (sessionIndex >= window.Sessions.Length || mark.Date < window.Sessions[sessionIndex])
                    {
                        continue;
                    }

                    if (mark.Date != window.Sessions[sessionIndex] || mark.NetChangeFromFoldStart is not { } foldNet
                        || (previousDate.HasValue && mark.Date <= previousDate.Value))
                    {
                        return Unavailable(IncompleteEvidence);
                    }

                    decimal equity = checked(capital + checked(pastNet + foldNet));
                    decimal netStep = checked(equity - previousEquity);
                    decimal dailyReturn = netStep / capital;
                    decimal dd = PairBacktestMetricsCalculator.AdvanceSignedDrawdown(equity, ref peak);
                    drawdown = Math.Min(drawdown, dd);
                    exhausted |= equity <= 0m;
                    deficit |= equity < 0m;
                    series.Add(new(mark.Date, netStep, dailyReturn, equity));
                    finalFoldNet = foldNet;
                    previousEquity = equity;
                    previousDate = mark.Date;
                    sessionIndex++;
                }

                if (sessionIndex != window.Sessions.Length || !finalFoldNet.HasValue
                    || previousDate != window.EvaluationEnd)
                {
                    return Unavailable(IncompleteEvidence);
                }

                pastNet = checked(pastNet + finalFoldNet.Value);
            }
        }
        catch (OverflowException)
        {
            return Unavailable(ArithmeticOverflow);
        }

        ImmutableArray<PairWalkForwardEquityPoint> result = series.ToImmutable();
        cancellationToken.ThrowIfCancellationRequested();
        return new(pastNet, drawdown, exhausted, deficit, result, null);
    }
}
