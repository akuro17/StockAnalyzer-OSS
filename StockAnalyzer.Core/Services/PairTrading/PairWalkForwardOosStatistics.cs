#nullable enable

using System;
using System.Threading;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Services.PairTrading;

internal sealed record PairWalkForwardWithOosStatistics(
    PairWalkForwardRun Run, PairWalkForwardOosReport OosStatistics);

internal sealed record PairWalkForwardOosReport(
    int ExpectedSessions, int VerifiedSessions, long PlannedInterwindowExclusions, int IncompleteTailAvailable,
    int IncompleteTailMissing, string? EvidenceUnavailableReason, PairWalkForwardDailyStatistics Statistics)
{
    internal const int MinimumPsrSessions = 30;

    internal string SamplingFrequency => "SCHEDULED_D1_OOS";
    internal double BenchmarkSharpe => 0.0;
    internal double RiskFreeRate => 0.0;
    internal int PsrMinimumSessions { get; init; } = MinimumPsrSessions;
    internal string PsrMeaning => "REFERENCE_ONLY_DEPENDENCE_NOT_CALIBRATED";
}

internal sealed record PairWalkForwardDailyStatistics(
    double? Mean, double? SampleStandardDeviation, double? Sharpe, double? AdjustedSkewness,
    double? AdjustedExcessKurtosis, double? ProbabilisticSharpeRatio, string? PsrUnavailableReason)
{
    internal static PairWalkForwardDailyStatistics Unavailable(string reason) =>
        new(null, null, null, null, null, null, reason);
}

/// <summary>
/// Exact scheduled OOS evidence must be complete before statistics. The existing moment and
/// zero-reference PSR kernels own the unitless numerical conventions; this boundary owns sample policy.
/// </summary>
internal static class PairWalkForwardOosStatistics
{
    internal const string InvalidSessionSequence = "INVALID_OOS_SESSION_SEQUENCE";
    internal const string InsufficientPsr = "INSUFFICIENT_PSR_SESSIONS";
    internal const string UndefinedMoments = "UNDEFINED_OOS_MOMENTS";
    internal const string FlatPsr = "FLAT_OOS_RETURNS";
    internal const string UndefinedPsr = "UNDEFINED_PSR";

    internal static PairWalkForwardOosReport Summarize(PairWalkForwardRun run, int step, int evaluationDays,
        CancellationToken cancellationToken = default, int minimumPsrSessions = PairWalkForwardOosReport.MinimumPsrSessions)
    {
        PairWalkForwardOosReport Unavailable(int expected, int verified, long excluded, string reason) =>
            new(expected, verified, excluded, run.TailOosAvailable, run.TailOosMissing, reason,
                PairWalkForwardDailyStatistics.Unavailable(reason))
            {
                PsrMinimumSessions = minimumPsrSessions,
            };

        cancellationToken.ThrowIfCancellationRequested();
        if (run.Status is not null || run.Windows.IsDefaultOrEmpty)
        {
            return Unavailable(0, 0, 0, run.Reason ?? run.Aggregate.UnavailableReason
                ?? PairWalkForwardLedger.NoCompleteWindow);
        }

        long excluded = (run.Windows.Length - 1L) * Math.Max(0L, (long)step - evaluationDays);
        if (run.Admitted is not { } admitted)
        {
            return Unavailable(0, 0, excluded, InvalidSessionSequence);
        }

        int expected = 0;
        foreach (PairWalkForwardWindow window in run.Windows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (window.Sessions.IsDefaultOrEmpty || window.Sessions.Length != evaluationDays)
            {
                return Unavailable(expected, 0, excluded, InvalidSessionSequence);
            }

            long next = (long)expected + window.Sessions.Length;
            if (next > admitted.OosSessions || next > Array.MaxLength)
            {
                return Unavailable(expected, 0, excluded, InvalidSessionSequence);
            }

            expected = (int)next;
        }

        int verified = 0;
        bool allWindowsComplete = true;
        DateOnly? previousSession = null;
        DateOnly? previousMark = null;
        foreach (PairWalkForwardWindow window in run.Windows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (window.Sessions[0] != window.EvaluationStart || window.Sessions[^1] != window.EvaluationEnd)
            {
                return Unavailable(expected, 0, excluded, InvalidSessionSequence);
            }

            allWindowsComplete &= window.Complete;
            foreach (DateOnly scheduled in window.Sessions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (previousSession.HasValue && scheduled <= previousSession.Value)
                {
                    return Unavailable(expected, 0, excluded, InvalidSessionSequence);
                }

                previousSession = scheduled;
            }

            int next = 0;
            foreach (PairWalkForwardMark mark in window.UnionLedger.AsSpan())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (mark.Date < window.EvaluationStart || mark.Date > window.EvaluationEnd
                    || (previousMark.HasValue && mark.Date <= previousMark.Value))
                {
                    return Unavailable(expected, 0, excluded, InvalidSessionSequence);
                }

                previousMark = mark.Date;
                while (next < window.Sessions.Length && window.Sessions[next] < mark.Date)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    next++;
                }

                if (next < window.Sessions.Length && window.Sessions[next] == mark.Date)
                {
                    if (mark.NetChangeFromFoldStart.HasValue)
                    {
                        verified++;
                    }

                    next++;
                }
            }
        }

        if (!allWindowsComplete || verified != expected || run.Aggregate.UnavailableReason is not null
            || !run.Aggregate.NetPnl.HasValue)
        {
            return Unavailable(expected, verified, excluded,
                run.Aggregate.UnavailableReason ?? PairWalkForwardLedger.IncompleteEvidence);
        }

        if (run.Aggregate.Equity.IsDefault || run.Aggregate.Equity.Length != expected)
        {
            return Unavailable(expected, verified, excluded, InvalidSessionSequence);
        }

        // This allocation is bounded by the already admitted OOS session budget; there is no market-data I/O.
        cancellationToken.ThrowIfCancellationRequested();
        var returns = new double[expected];
        int point = 0;
        foreach (PairWalkForwardWindow window in run.Windows)
        {
            foreach (DateOnly scheduled in window.Sessions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PairWalkForwardEquityPoint equity = run.Aggregate.Equity[point];
                if (equity.Date != scheduled)
                {
                    return Unavailable(expected, verified, excluded, InvalidSessionSequence);
                }

                returns[point++] = (double)equity.ReturnOnFixedCapital;
            }
        }

        PairWalkForwardDailyStatistics statistics = Calculate(returns, cancellationToken, minimumPsrSessions);
        cancellationToken.ThrowIfCancellationRequested();
        return new(expected, verified, excluded, run.TailOosAvailable, run.TailOosMissing, null, statistics)
        {
            PsrMinimumSessions = minimumPsrSessions,
        };
    }

    internal static PairWalkForwardDailyStatistics Calculate(ReadOnlySpan<double> returns,
        CancellationToken cancellationToken = default, int minimumPsrSessions = PairWalkForwardOosReport.MinimumPsrSessions)
    {
        if (!WindowMoments.TryComputeCancellable(returns, FlatWindowRule.Returns, out WindowMoments moments,
            cancellationToken))
        {
            return PairWalkForwardDailyStatistics.Unavailable(UndefinedMoments);
        }

        double s = moments.SampleStandardDeviation;
        double? sharpe = moments.IsFlat ? null : FiniteOrNull(moments.Mean / s);
        double? psr = null;
        string? reason;
        if (moments.Count < minimumPsrSessions)
        {
            reason = InsufficientPsr;
        }
        else if (moments.IsFlat)
        {
            reason = FlatPsr;
        }
        else
        {
            double result = NormalityAndTailMath.ProbabilisticSharpeRatio(in moments);
            psr = result is >= 0.0 and <= 1.0 ? result : null;
            reason = psr.HasValue ? null : UndefinedPsr;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(FiniteOrNull(moments.Mean), FiniteOrNull(s), sharpe, FiniteOrNull(moments.SampleSkewness),
            FiniteOrNull(moments.SampleExcessKurtosis), psr, reason);
    }

    private static double? FiniteOrNull(double value) => double.IsFinite(value) ? value : null;
}
