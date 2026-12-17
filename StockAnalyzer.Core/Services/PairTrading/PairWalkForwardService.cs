#nullable enable

using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// In-process admission boundary for qualified immutable D1 data. This delivery has only an isolated
/// fixture reader, not a file reader or a claim that current Daily provides verified price/calendar data.
/// A future physical implementation must enforce hard raw-row and byte bounds before materialization.
/// </summary>
internal interface IPairWalkForwardBoundedReader
{
    ValueTask<PairWalkForwardVerifiedInput?> ReadAsync(PairWalkForwardAdmission admission, CancellationToken cancellationToken);
}

internal readonly record struct PairWalkForwardTerminalFact(
    DateOnly Date, PairTerminalObservation LegY, PairTerminalObservation LegX);

/// <summary>Typed proof from the trusted adapter, never raw column presence, a request flag, or an untrusted file.</summary>
internal sealed record PairWalkForwardVerifiedInput(
    string PlanRevision, PairTerminalAlignment Snapshot, ImmutableArray<DateOnly> CommonSessions,
    ImmutableArray<PairWalkForwardTerminalFact> TerminalFacts);

internal sealed record PairWalkForwardRun(
    string? Status, string? Reason, PairWalkForwardBudget? Admitted, int SimulationPasses, long PairDateVisits,
    int TailOosAvailable, int TailOosMissing, ImmutableArray<PairWalkForwardWindow> Windows,
    PairWalkForwardLedger Aggregate);

internal sealed class PairWalkForwardService(IPairWalkForwardBoundedReader reader,
    PairWalkForwardCapacityPolicy? capacity = null)
{
    private const string DataUnavailable = "DATA_UNAVAILABLE";
    private const string UnverifiedInput = "UNVERIFIED_D1_OR_GENERATION";
    private const string MissingFormation = "MISSING_VERIFIED_FORMATION_OBSERVATION";
    private const string MissingEndpoint = "MISSING_VERIFIED_EVALUATION_ENDPOINT";
    private const string MissingSession = "MISSING_VERIFIED_EVALUATION_OBSERVATION";
    private const string UnresolvedTerminal = "UNRESOLVED_TERMINAL_INVENTORY";
    private const string MissingTerminal = "UNVERIFIED_TERMINAL_OBSERVATION";
    private const string WindowCountDimension = "COMPLETE_WINDOWS";

    internal ValueTask<PairWalkForwardWithOosStatistics> RunWithOosStatisticsAsync(
        PairWalkForwardRequest request, CancellationToken cancellationToken = default) =>
        RunWithOosStatisticsCoreAsync(request, capacity, PairWalkForwardOosReport.MinimumPsrSessions, cancellationToken);

    internal ValueTask<PairWalkForwardWithOosStatistics> RunWithResearchSettingsAsync(
        PairWalkForwardRequest request, PairWalkForwardPreferenceOverrides? savedPreferences,
        PairWalkForwardPreferenceOverrides? explicitPreferences = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);

        PairWalkForwardResearchSettings? settings = PairWalkForwardResearchSettings.Resolve(
            savedPreferences, explicitPreferences, capacity, out string? reason);
        if (settings is null)
        {
            PairWalkForwardRun run = Rejected(PairWalkForwardAdmission.InvalidArgument, reason!, null);
            PairWalkForwardOosReport report = PairWalkForwardOosStatistics.Summarize(run,
                request.StepDays ?? request.TradingPeriodDays, request.TradingPeriodDays, cancellationToken);
            return ValueTask.FromResult(new PairWalkForwardWithOosStatistics(run, report));
        }

        // Capture both resolved choices before entering the reader. No mid-run settings lookup.
        return RunWithOosStatisticsCoreAsync(request, settings.Capacity, settings.MinimumPsrSessions, cancellationToken);
    }

    private async ValueTask<PairWalkForwardWithOosStatistics> RunWithOosStatisticsCoreAsync(
        PairWalkForwardRequest request, PairWalkForwardCapacityPolicy? runCapacity, int minimumPsrSessions,
        CancellationToken cancellationToken)
    {
        PairWalkForwardRun run = await RunCoreAsync(request, runCapacity, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        PairWalkForwardOosReport report = PairWalkForwardOosStatistics.Summarize(run,
            request.StepDays ?? request.TradingPeriodDays, request.TradingPeriodDays, cancellationToken, minimumPsrSessions);
        cancellationToken.ThrowIfCancellationRequested();
        return new(run, report);
    }

    internal ValueTask<PairWalkForwardRun> RunAsync(
        PairWalkForwardRequest request, CancellationToken cancellationToken = default) =>
        RunCoreAsync(request, capacity, cancellationToken);

    private async ValueTask<PairWalkForwardRun> RunCoreAsync(
        PairWalkForwardRequest request, PairWalkForwardCapacityPolicy? runCapacity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PairWalkForwardAdmission? admission = PairWalkForwardAdmission.TryCreate(request, out string? status, out string? reason, runCapacity);
        if (admission is null)
        {
            return Rejected(status!, reason!, null);
        }

        PairWalkForwardVerifiedInput? input = await reader.ReadAsync(admission, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (input is null || !TryValidateSnapshot(input, admission, cancellationToken, out int[] dayLookup))
        {
            return Rejected(DataUnavailable, UnverifiedInput, admission.Budget);
        }

        cancellationToken.ThrowIfCancellationRequested();
        int n = input.CommonSessions.Length;
        int f = request.FormationLookbackDays;
        int d = request.TradingPeriodDays;
        long minimumAxis = checked((long)f + d);
        long complete = n < minimumAxis ? 0 : 1 + (n - minimumAxis) / admission.Step;
        if (complete > admission.MaxWindows)
        {
            return Rejected(PairWalkForwardAdmission.LimitExceeded, WindowCountDimension, admission.Budget);
        }

        long nextStart = checked(complete * admission.Step + f);
        int tailAvailable = (int)Math.Max(0, n - nextStart);
        int tailMissing = d - tailAvailable;
        if (complete == 0)
        {
            return new(null, null, admission.Budget, 0, 0, tailAvailable, tailMissing,
                ImmutableArray<PairWalkForwardWindow>.Empty, PairWalkForwardLedger.Unavailable(PairWalkForwardLedger.NoCompleteWindow));
        }

        // Count all exact fold slots before the first simulation without retaining repeated bar copies.
        // Layout is derived from immutable source, so sizing and materialization cannot diverge.
        var plans = new FoldPlan[(int)complete];
        long requiredVisits = 0;
        for (int k = 0; k < plans.Length; k++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int first = checked(k * admission.Step);
            FoldPlan plan = PlanWindow(input, admission, dayLookup, first, f, d, k, cancellationToken);
            requiredVisits = checked(requiredVisits + plan.PairDateSlots);
            if (requiredVisits > admission.Budget.PairDateVisits)
            {
                return Rejected(PairWalkForwardAdmission.LimitExceeded, PairWalkForwardAdmission.VisitDimension, admission.Budget);
            }

            plans[k] = plan;
        }

        int passes = 0;
        long visits = 0;
        var windows = ImmutableArray.CreateBuilder<PairWalkForwardWindow>(plans.Length);
        foreach (FoldPlan plan in plans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PairWalkForwardWindow window = CreateWindow(input, plan);
            if (plan.UnavailableReason is null)
            {
                PairTerminalExecutionScope scope = CreateScope(input, admission, dayLookup, plan, window, cancellationToken);
                var primaryPass = new PairWalkForwardPrimaryPass();
                try
                {
                    // This exact terminal route branches out before either robustness or the legacy cost grid.
                    PairTerminalRunResult result = PairBacktestEngine.RunWalkForwardFold(
                        admission.EngineRequest with { StartDate = window.FormationStart, EndDate = window.EvaluationEnd },
                        scope, primaryPass, cancellationToken);
                    if (plan.MissingSessionDate is { } missing && !result.WalkForwardMarks.IsEmpty)
                    {
                        result = result with
                        {
                            WalkForwardMarks = result.WalkForwardMarks.Insert(result.WalkForwardMarks.Length - 1, new(missing, null)),
                        };
                    }

                    string? failure = plan.MissingSessionDate.HasValue ? MissingSession
                        : result.UnresolvedInventory is not null ? UnresolvedTerminal
                        : !result.PrefixRealizedNetPnl.HasValue ? result.PrefixRealizedNetPnl.Reason ?? MissingSession
                        : result.WalkForwardMarks.IsEmpty || !result.WalkForwardMarks[^1].NetChangeFromFoldStart.HasValue
                            ? MissingTerminal
                        : !HasCompleteLedger(window.Sessions, result.WalkForwardMarks, cancellationToken) ? MissingSession : null;
                    window = window with { UnionLedger = result.WalkForwardMarks, Terminal = result, UnavailableReason = failure };
                }
                catch (OverflowException)
                {
                    window = window with { UnavailableReason = PairWalkForwardLedger.ArithmeticOverflow };
                }
                finally
                {
                    if (primaryPass.Started)
                    {
                        passes++;
                        visits = checked(visits + plan.PairDateSlots);
                    }
                }
            }

            windows.Add(window);
        }

        cancellationToken.ThrowIfCancellationRequested();
        ImmutableArray<PairWalkForwardWindow> output = windows.MoveToImmutable();
        PairWalkForwardLedger ledger = PairWalkForwardLedger.Reduce(request.AllocatedGrossCapital, output, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new(null, null, admission.Budget, passes, visits, tailAvailable, tailMissing, output, ledger);
    }

    private static PairWalkForwardRun Rejected(string status, string reason, PairWalkForwardBudget? budget) =>
        new(status, reason, budget, 0, 0, 0, 0, ImmutableArray<PairWalkForwardWindow>.Empty,
            PairWalkForwardLedger.Unavailable(reason));

    private static bool TryValidateSnapshot(PairWalkForwardVerifiedInput input, PairWalkForwardAdmission admission,
        CancellationToken cancellationToken, out int[] dates)
    {
        dates = [];
        PairTerminalAlignment snapshot = input.Snapshot;
        AlignedPairData data = snapshot.Data;
        ImmutableArray<DualPriceBar> y = data.BacktestBarsY;
        ImmutableArray<DualPriceBar> x = data.BacktestBarsX;
        if (string.IsNullOrWhiteSpace(input.PlanRevision) || !snapshot.GenerationY.IsValid || !snapshot.GenerationX.IsValid
            || !string.Equals(data.SymbolY, admission.EngineRequest.SymbolY, StringComparison.Ordinal)
            || !string.Equals(data.SymbolX, admission.EngineRequest.SymbolX, StringComparison.Ordinal)
            || data.Pair != admission.Pair
            || y.IsDefault || x.IsDefault || y.Length != x.Length || y.Length > admission.MaximumRowsPerLeg
            || input.CommonSessions.IsDefault || input.CommonSessions.Length > admission.MaximumRowsPerLeg
            || input.TerminalFacts.IsDefault || input.TerminalFacts.Length > admission.MaximumRowsPerLeg)
        {
            return false;
        }

        DateOnly? previous = null;
        foreach (DateOnly day in input.CommonSessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (day < admission.Start || day > admission.End || (previous.HasValue && day <= previous.Value))
            {
                return false;
            }

            previous = day;
        }

        // Require at most one unique fact per sorted declared date; registrations are never selected by order.
        previous = null;
        foreach (PairWalkForwardTerminalFact fact in input.TerminalFacts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((previous.HasValue && fact.Date <= previous.Value)
                || input.CommonSessions.BinarySearch(fact.Date) < 0)
            {
                return false;
            }

            previous = fact.Date;
        }

        dates = new int[admission.MaximumRowsPerLeg];
        Array.Fill(dates, -1);
        previous = null;
        for (int i = 0; i < y.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateOnly date = y[i].TradingDate;
            if (date != x[i].TradingDate || date < admission.Start || date > admission.End
                || (previous.HasValue && date <= previous.Value)
                || (!y[i].IsObserved && !x[i].IsObserved)
                || (y[i].IsObserved && x[i].IsObserved && input.CommonSessions.BinarySearch(date) < 0))
            {
                return false;
            }

            dates[date.DayNumber - admission.Start.DayNumber] = i;
            previous = date;
        }

        return true;
    }

    private static FoldPlan PlanWindow(PairWalkForwardVerifiedInput input, PairWalkForwardAdmission admission,
        int[] dates, int first, int formation, int evaluation, int index, CancellationToken cancellationToken)
    {
        int split = first + formation;
        ImmutableArray<DateOnly> axis = input.CommonSessions;
        AlignedPairData original = input.Snapshot.Data;
        for (int i = first; i < split; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int j = dates[axis[i].DayNumber - admission.Start.DayNumber];
            if (j < 0 || !ObservedClose(original.BacktestBarsY[j]) || !ObservedClose(original.BacktestBarsX[j]))
            {
                return new(index, first, formation, evaluation, -1, -1, null, MissingFormation);
            }
        }

        int beginDay = axis[split].DayNumber - admission.Start.DayNumber;
        int endDay = axis[split + evaluation - 1].DayNumber - admission.Start.DayNumber;
        int begin = dates[beginDay];
        if (begin < 0 && evaluation > 1)
        {
            return new(index, first, formation, evaluation, -1, -1, null, MissingEndpoint);
        }

        DateOnly? missingSession = null;
        for (int i = split + 1; i < split + evaluation - 1; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int day = axis[i].DayNumber - admission.Start.DayNumber;
            if (dates[day] >= 0)
            {
                continue;
            }

            // A wholly absent declared session is not a tradable next bar. Do not stage any suffix rows.
            missingSession = axis[i];
            endDay = day - 1;
            break;
        }

        int end = dates[endDay];
        while (end < 0 && endDay > beginDay)
        {
            cancellationToken.ThrowIfCancellationRequested();
            end = dates[--endDay];
        }

        return new(index, first, formation, evaluation, begin, end, missingSession, null);
    }

    private static PairWalkForwardWindow CreateWindow(PairWalkForwardVerifiedInput input, FoldPlan plan)
    {
        ReadOnlySpan<DateOnly> axis = input.CommonSessions.AsSpan();
        var sessions = ImmutableArray.Create(axis.Slice(plan.FirstEvaluation, plan.EvaluationCount).ToArray());
        return new(plan.Index, axis[plan.FirstFormation], axis[plan.FirstEvaluation - 1],
            sessions[0], sessions[^1], sessions, ImmutableArray<PairWalkForwardMark>.Empty, null, plan.UnavailableReason);
    }

    private static PairTerminalExecutionScope CreateScope(PairWalkForwardVerifiedInput input,
        PairWalkForwardAdmission admission, int[] dates, FoldPlan plan, PairWalkForwardWindow window,
        CancellationToken cancellationToken)
    {
        AlignedPairData original = input.Snapshot.Data;
        var y = ImmutableArray.CreateBuilder<DualPriceBar>(plan.PairDateSlots);
        var x = ImmutableArray.CreateBuilder<DualPriceBar>(plan.PairDateSlots);
        for (int i = plan.FirstFormation; i < plan.FirstEvaluation; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int row = dates[input.CommonSessions[i].DayNumber - admission.Start.DayNumber];
            y.Add(original.BacktestBarsY[row]);
            x.Add(original.BacktestBarsX[row]);
        }

        // Only this fold is materialized. Its exact planned terminal remains unchanged even when
        // the known prefix stops earlier. Keep real one-sided union rows for the existing engine.
        int observedTogether = plan.FormationCount;
        int consecutiveGap = 0;
        int longestGap = 0;
        for (int row = plan.BeginRow; row >= 0 && row <= plan.EndRow; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DualPriceBar legY = original.BacktestBarsY[row];
            DualPriceBar legX = original.BacktestBarsX[row];
            y.Add(legY);
            x.Add(legX);
            if (legY.IsObserved && legX.IsObserved)
            {
                observedTogether++;
                consecutiveGap = 0;
            }
            else
            {
                longestGap = Math.Max(longestGap, ++consecutiveGap);
            }
        }

        var localData = new AlignedPairData(original.Pair, original.SymbolY, original.SymbolX,
            ImmutableArray<DualPriceBar>.Empty, ImmutableArray<DualPriceBar>.Empty,
            y.MoveToImmutable(), x.MoveToImmutable(), observedTogether, plan.PairDateSlots,
            (plan.PairDateSlots - observedTogether) / (double)plan.PairDateSlots, longestGap);
        var snapshot = new PairTerminalAlignment(localData, input.Snapshot.GenerationY, input.Snapshot.GenerationX);
        var terminal = new PairTerminalSessionPlan(input.PlanRevision, window.Sessions, window.EvaluationEnd);
        // Facts are validated unique and sorted before planning. Bind only the exact terminal date
        // and leave the per-leg comparison of price/split/dividend to the existing PT02 registry.
        ImmutableArray<PairTerminalRegistration> registrations = ImmutableArray<PairTerminalRegistration>.Empty;
        if (TryFindTerminalFact(input.TerminalFacts, window.EvaluationEnd, out PairWalkForwardTerminalFact fact))
        {
            registrations = ImmutableArray.Create(new PairTerminalRegistration(snapshot, terminal, fact.LegY, fact.LegX));
        }

        return new(snapshot, terminal, new PairTerminalEvidenceRegistry(registrations), PairTerminalFillKind.NextOpen);
    }

    private static bool TryFindTerminalFact(ImmutableArray<PairWalkForwardTerminalFact> facts, DateOnly date,
        out PairWalkForwardTerminalFact fact)
    {
        int lo = 0;
        int hi = facts.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            PairWalkForwardTerminalFact candidate = facts[mid];
            if (candidate.Date == date)
            {
                fact = candidate;
                return true;
            }

            if (candidate.Date < date)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        fact = default;
        return false;
    }

    private static bool ObservedClose(DualPriceBar bar) => bar.IsObserved
        && bar.RawClose > 0m && bar.SplitFactor > 0m
        && double.IsFinite(bar.ForwardAdjustedClose) && bar.ForwardAdjustedClose > 0.0;

    private static bool HasCompleteLedger(ImmutableArray<DateOnly> sessions, ImmutableArray<PairWalkForwardMark> marks,
        CancellationToken cancellationToken)
    {
        int i = 0;
        foreach (PairWalkForwardMark mark in marks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i < sessions.Length && mark.Date == sessions[i] && mark.NetChangeFromFoldStart.HasValue)
            {
                i++;
            }
        }

        return i == sessions.Length;
    }

    private readonly record struct FoldPlan(int Index, int FirstFormation, int FormationCount, int EvaluationCount,
        int BeginRow, int EndRow, DateOnly? MissingSessionDate, string? UnavailableReason)
    {
        internal int FirstEvaluation => FirstFormation + FormationCount;
        internal int PairDateSlots => UnavailableReason is null
            ? checked(FormationCount + (BeginRow < 0 ? 0 : EndRow - BeginRow + 1))
            : 0;
    }
}
