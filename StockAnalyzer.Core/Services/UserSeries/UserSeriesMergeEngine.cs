using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <summary>
/// The merge of an incoming daily series into an existing one (see <see cref="IUserSeriesMergeEngine"/>). Dates are compared as calendar days (the date part of the timestamp).
/// One step is one calendar day (<see cref="TimeSpan.TicksPerDay"/>): the series is daily. Everything runs in one pass over both series, O(n + m).
/// </summary>
public sealed class UserSeriesMergeEngine : IUserSeriesMergeEngine
{

    public UserSeriesMergePreview Preview(IReadOnlyList<CandleData> existing, IReadOnlyList<CandleData> incoming, UserSeriesInsertOptions options) =>
        Compute(existing, incoming, options).Preview;

    public UserSeriesMergeResult Merge(IReadOnlyList<CandleData> existing, IReadOnlyList<CandleData> incoming, UserSeriesInsertOptions options) =>
        Compute(existing, incoming, options);

    /// <summary>The single plan: both public methods return (a part of) its result.</summary>
    private static UserSeriesMergeResult Compute(IReadOnlyList<CandleData> existing, IReadOnlyList<CandleData> incoming, UserSeriesInsertOptions options)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<UserSeriesRowError>();
        int n = existing.Count;
        int m = incoming.Count;

        if (!IsStrictlyAscending(existing))
        {
            Fail(errors, UserSeriesErrorCode.ExistingSeriesReadFailed, "The existing series is not in strictly ascending date order.");
            return Refused(n, m, errors);
        }

        if (!HasValidCombination(options, n, errors))
        {
            return Refused(n, m, errors);
        }

        if (m == 0)
        {
            Fail(errors, UserSeriesErrorCode.NoValidRows, "There is no incoming bar.");
            return Refused(n, m, errors);
        }

        if (!CheckIncoming(incoming, options.Mode, errors))
        {
            return Refused(n, m, errors);
        }

        if (n == 0)
        {
            return NewSeries(incoming, errors);
        }

        return options.Mode == UserSeriesInsertMode.ByTimestamp
            ? MergeByDate(existing, incoming, options.Conflict, errors)
            : InsertBlock(existing, incoming, options, errors);
    }

    // ---- options ------------------------------------------------------------------------------------------------------------------

    private static bool HasValidCombination(UserSeriesInsertOptions options, int existingCount, List<UserSeriesRowError> errors)
    {
        bool needsIndex = options.Mode == UserSeriesInsertMode.AtIndex;
        bool needsAnchor = options.Mode is UserSeriesInsertMode.BeforeTimestamp or UserSeriesInsertMode.AfterTimestamp;
        bool byDate = options.Mode == UserSeriesInsertMode.ByTimestamp;
        bool isNewSeries = existingCount == 0;

        string? problem = null;
        if (needsIndex != options.Index.HasValue)
        {
            problem = needsIndex ? "AtIndex needs an Index." : "Index is only for AtIndex.";
        }
        else if (needsAnchor != options.AnchorDate.HasValue)
        {
            problem = needsAnchor ? "Before and After need an AnchorDate." : "AnchorDate is only for BeforeTimestamp and AfterTimestamp.";
        }
        else if (isNewSeries && (!byDate || options.Adjustment != UserSeriesAdjustment.StrictValidate || options.Conflict != UserSeriesConflictPolicy.Fail))
        {
            problem = "A new series is read as it is: by date, StrictValidate, Fail.";
        }
        else if (byDate && options.Adjustment != UserSeriesAdjustment.StrictValidate)
        {
            problem = "Merging by date has no adjustment: use StrictValidate.";
        }
        else if (!byDate && options.Conflict != UserSeriesConflictPolicy.Fail)
        {
            problem = "A block inserted at a position has no conflict policy: use Fail.";
        }

        if (problem is null)
        {
            return true;
        }

        Fail(errors, UserSeriesErrorCode.InvalidOptionCombination, problem);
        return false;
    }

    // ---- incoming bars ------------------------------------------------------------------------------------------------------------

    private static bool CheckIncoming(IReadOnlyList<CandleData> incoming, UserSeriesInsertMode mode, List<UserSeriesRowError> errors)
    {
        long[] days = incoming.Select(Day).ToArray();
        long[] sorted = (long[])days.Clone();
        Array.Sort(sorted);

        var duplicates = new List<long>();
        for (int i = 1; i < sorted.Length; i++)
        {
            if (sorted[i] == sorted[i - 1] && (duplicates.Count == 0 || duplicates[^1] != sorted[i]))
            {
                duplicates.Add(sorted[i]);
            }
        }

        if (duplicates.Count > 0)
        {
            Fail(errors, UserSeriesErrorCode.DuplicateIncomingTimestamp,
                $"{duplicates.Count} date(s) occur more than once in the incoming bars: {ListDates(duplicates)}.");
            return false;
        }

        if (mode == UserSeriesInsertMode.ByTimestamp)
        {
            return true;
        }

        for (int i = 1; i < days.Length; i++)
        {
            if (days[i] < days[i - 1])
            {
                Fail(errors, UserSeriesErrorCode.IncomingNotSorted,
                    $"The incoming bars are not in ascending date order: bar {i + 1} ({ToDate(days[i])}) is before bar {i} ({ToDate(days[i - 1])}).");
                return false;
            }
        }

        return true;
    }

    // ---- new series ---------------------------------------------------------------------------------------------------------------

    private static UserSeriesMergeResult NewSeries(IReadOnlyList<CandleData> incoming, List<UserSeriesRowError> errors)
    {
        CandleData[] bars = incoming.ToArray();
        Array.Sort(bars, static (a, b) => Day(a).CompareTo(Day(b)));
        return Finish(Array.Empty<CandleData>(), incoming.Count, bars, firstIncoming: 0, lastIncoming: bars.Length - 1,
            insertedCount: bars.Length, skippedCount: 0, overwrittenCount: 0, shiftedCount: 0, shiftDays: 0,
            resolvedIndex: null, boundaryBefore: null, boundaryAfter: null, errors);
    }

    // ---- merge by date --------------------------------------------------------------------------------------------------------

    private static UserSeriesMergeResult MergeByDate(IReadOnlyList<CandleData> existing, IReadOnlyList<CandleData> incoming, UserSeriesConflictPolicy conflict, List<UserSeriesRowError> errors)
    {
        CandleData[] a = incoming.ToArray();
        Array.Sort(a, static (x, y) => Day(x).CompareTo(Day(y)));

        var shared = new List<long>();
        for (int i = 0, j = 0; i < existing.Count && j < a.Length;)
        {
            long e = Day(existing[i]);
            long x = Day(a[j]);
            if (e < x)
            {
                i++;
            }
            else if (e > x)
            {
                j++;
            }
            else
            {
                shared.Add(e);
                i++;
                j++;
            }
        }

        if (shared.Count > 0 && conflict == UserSeriesConflictPolicy.Fail)
        {
            Fail(errors, UserSeriesErrorCode.DuplicateTimestamp,
                $"{shared.Count} date(s) exist in both series: {ListDates(shared)}.");
            return Refused(existing.Count, incoming.Count, errors);
        }

        var result = new List<CandleData>(existing.Count + a.Length);
        int firstIncoming = -1;
        int lastIncoming = -1;
        int inserted = 0;

        void AddIncoming(CandleData bar)
        {
            if (firstIncoming < 0)
            {
                firstIncoming = result.Count;
            }

            lastIncoming = result.Count;
            result.Add(bar);
            inserted++;
        }

        int p = 0;
        int q = 0;
        while (p < existing.Count || q < a.Length)
        {
            if (q >= a.Length)
            {
                result.Add(existing[p++]);
            }
            else if (p >= existing.Count)
            {
                AddIncoming(a[q++]);
            }
            else
            {
                long e = Day(existing[p]);
                long x = Day(a[q]);
                if (e < x)
                {
                    result.Add(existing[p++]);
                }
                else if (e > x)
                {
                    AddIncoming(a[q++]);
                }
                else if (conflict == UserSeriesConflictPolicy.OverwriteExisting)
                {
                    AddIncoming(a[q]);
                    p++;
                    q++;
                }
                else
                {
                    result.Add(existing[p++]);
                    q++;
                }
            }
        }

        bool overwrite = conflict == UserSeriesConflictPolicy.OverwriteExisting;
        return Finish(existing, incoming.Count, result, firstIncoming, lastIncoming,
            insertedCount: inserted,
            skippedCount: conflict == UserSeriesConflictPolicy.SkipIncoming ? shared.Count : 0,
            overwrittenCount: overwrite ? shared.Count : 0,
            shiftedCount: 0, shiftDays: 0, resolvedIndex: null, boundaryBefore: null, boundaryAfter: null, errors);
    }

    // ---- insert a block at a position -------------------------------------------------------------------------------------------------

    private static UserSeriesMergeResult InsertBlock(IReadOnlyList<CandleData> existing, IReadOnlyList<CandleData> incoming, UserSeriesInsertOptions options, List<UserSeriesRowError> errors)
    {
        int n = existing.Count;
        int m = incoming.Count;
        if (!TryResolveIndex(existing, options, errors, out int k))
        {
            return Refused(n, m, errors);
        }

        DateTime? before = k > 0 ? existing[k - 1].Timestamp.Date : null;
        DateTime? after = k < n ? existing[k].Timestamp.Date : null;

        long[] blockDays = new long[m];
        if (!TryAdjust(existing, incoming, options.Adjustment, k, blockDays, errors, out long shiftTicks))
        {
            return Refused(n, m, errors, k, before, after);
        }

        // The result is ascending, so its first and last dates are the extremes.
        long firstDay = k > 0 ? Day(existing[0]) : blockDays[0];
        long lastDay = k < n ? Day(existing[n - 1]) + shiftTicks : blockDays[m - 1];
        if (!IsWithinRange(firstDay, lastDay, errors))
        {
            return Refused(n, m, errors, k, before, after);
        }

        var result = new List<CandleData>(n + m);
        for (int i = 0; i < k; i++)
        {
            result.Add(existing[i]);
        }

        for (int j = 0; j < m; j++)
        {
            result.Add(incoming[j] with { Timestamp = new DateTime(blockDays[j]) });
        }

        for (int i = k; i < n; i++)
        {
            result.Add(shiftTicks == 0 ? existing[i] : existing[i] with { Timestamp = new DateTime(Day(existing[i]) + shiftTicks) });
        }

        int shiftDays = (int)(shiftTicks / TimeSpan.TicksPerDay);
        return Finish(existing, m, result, firstIncoming: k, lastIncoming: k + m - 1,
            insertedCount: m, skippedCount: 0, overwrittenCount: 0,
            shiftedCount: shiftTicks == 0 ? 0 : n - k, shiftDays: shiftDays,
            resolvedIndex: k, boundaryBefore: before, boundaryAfter: after, errors);
    }

    private static bool TryResolveIndex(IReadOnlyList<CandleData> existing, UserSeriesInsertOptions options, List<UserSeriesRowError> errors, out int k)
    {
        int n = existing.Count;
        k = 0;
        switch (options.Mode)
        {
            case UserSeriesInsertMode.Prepend:
                k = 0;
                return true;
            case UserSeriesInsertMode.Append:
                k = n;
                return true;
            case UserSeriesInsertMode.AtIndex:
                k = options.Index!.Value;
                if (k < 0 || k > n)
                {
                    Fail(errors, UserSeriesErrorCode.TargetIndexOutOfRange, $"Index {k} is outside 0 to {n}.");
                    return false;
                }

                return true;
            default:
                long anchor = options.AnchorDate!.Value.Date.Ticks;
                bool strictlyAfter = options.Mode == UserSeriesInsertMode.AfterTimestamp;
                k = n;
                for (int i = 0; i < n; i++)
                {
                    long day = Day(existing[i]);
                    if (strictlyAfter ? day > anchor : day >= anchor)
                    {
                        k = i;
                        break;
                    }
                }

                return true;
        }
    }

    /// <summary>
    /// Decides the dates of the block (<paramref name="blockDays"/>, ticks of midnight) and how far the existing bars from k on move later (<paramref name="shiftTicks"/>).
    /// </summary>
    private static bool TryAdjust(IReadOnlyList<CandleData> existing, IReadOnlyList<CandleData> incoming, UserSeriesAdjustment adjustment, int k, long[] blockDays, List<UserSeriesRowError> errors, out long shiftTicks)
    {
        int n = existing.Count;
        int m = incoming.Count;
        shiftTicks = 0;

        switch (adjustment)
        {
            case UserSeriesAdjustment.StrictValidate:
            {
                for (int j = 0; j < m; j++)
                {
                    blockDays[j] = Day(incoming[j]);
                }

                bool ok = true;
                if (k > 0 && Day(existing[k - 1]) >= blockDays[0])
                {
                    Fail(errors, UserSeriesErrorCode.InsertTimestampOrder,
                        $"The first incoming date {ToDate(blockDays[0])} is not after the existing bar before the position ({ToDate(Day(existing[k - 1]))}).");
                    ok = false;
                }

                if (k < n && blockDays[m - 1] >= Day(existing[k]))
                {
                    Fail(errors, UserSeriesErrorCode.InsertTimestampOrder,
                        $"The last incoming date {ToDate(blockDays[m - 1])} is not before the existing bar after the position ({ToDate(Day(existing[k]))}).");
                    ok = false;
                }

                return ok;
            }

            case UserSeriesAdjustment.ShiftSuffix:
            {
                // The incoming dates are dropped: the block takes consecutive calendar days (weekends included) next to its neighbour.
                if (k > 0)
                {
                    long previous = Day(existing[k - 1]);
                    for (int j = 0; j < m; j++)
                    {
                        blockDays[j] = previous + (j + 1L) * TimeSpan.TicksPerDay;
                    }
                }
                else
                {
                    long next = Day(existing[0]);
                    for (int j = 0; j < m; j++)
                    {
                        blockDays[j] = next - (m - j) * (long)TimeSpan.TicksPerDay;
                    }
                }

                if (k > 0 && k < n)
                {
                    shiftTicks = Math.Max(0L, blockDays[m - 1] + TimeSpan.TicksPerDay - Day(existing[k]));
                }

                return true;
            }

            default:
            {
                if (k == 0 || k == n)
                {
                    Fail(errors, UserSeriesErrorCode.InsertGapNotApplicable, "InterpolateGap needs a position between two existing bars.");
                    return false;
                }

                long left = Day(existing[k - 1]);
                long gap = (Day(existing[k]) - left) / TimeSpan.TicksPerDay;
                long free = gap - 1;
                if (free < m)
                {
                    Fail(errors, UserSeriesErrorCode.InsertGapInsufficient,
                        $"The {ToDate(left)} to {ToDate(Day(existing[k]))} gap has {free} free day(s); the incoming block has {m} bar(s).");
                    return false;
                }

                // floor((j + 1) * gap / (m + 1)) is strictly increasing in j because gap / (m + 1) >= 1, and the last value is at most gap - 1.
                for (int j = 0; j < m; j++)
                {
                    blockDays[j] = left + (j + 1L) * gap / (m + 1L) * TimeSpan.TicksPerDay;
                }

                return true;
            }
        }
    }

    private static bool IsWithinRange(long firstDay, long lastDay, List<UserSeriesRowError> errors)
    {
        if (firstDay < UserSeriesImportLimits.MinDate.Ticks)
        {
            Fail(errors, UserSeriesErrorCode.TimestampUnderflow, $"The series would start before {UserSeriesCellParser.FormatDay(UserSeriesImportLimits.MinDate)}.");
            return false;
        }

        if (lastDay > UserSeriesImportLimits.MaxDate.Ticks)
        {
            Fail(errors, UserSeriesErrorCode.TimestampOverflow, $"The series would end after {UserSeriesCellParser.FormatDay(UserSeriesImportLimits.MaxDate)}.");
            return false;
        }

        return true;
    }

    // ---- result ----------------------------------------------------------------------------------------------------------------------

    private static UserSeriesMergeResult Finish(
        IReadOnlyList<CandleData> existing,
        int incomingCount,
        IReadOnlyList<CandleData> result,
        int firstIncoming,
        int lastIncoming,
        int insertedCount,
        int skippedCount,
        int overwrittenCount,
        int shiftedCount,
        int shiftDays,
        int? resolvedIndex,
        DateTime? boundaryBefore,
        DateTime? boundaryAfter,
        List<UserSeriesRowError> errors)
    {
        if (result.Count > UserSeriesImportLimits.MaxTotalSeriesRows)
        {
            Fail(errors, UserSeriesErrorCode.SeriesRowLimitExceeded,
                $"The series would hold {result.Count} bars; the limit is {UserSeriesImportLimits.MaxTotalSeriesRows}.");
            return Refused(existing.Count, incomingCount, errors, resolvedIndex, boundaryBefore, boundaryAfter);
        }

        var preview = new UserSeriesMergePreview
        {
            CanApply = true,
            ExistingCount = existing.Count,
            IncomingCount = incomingCount,
            InsertedCount = insertedCount,
            SkippedCount = skippedCount,
            OverwrittenCount = overwrittenCount,
            ShiftedExistingCount = shiftedCount,
            ShiftDeltaDays = shiftDays,
            ResolvedIndex = resolvedIndex,
            BoundaryBeforeDate = boundaryBefore,
            BoundaryAfterDate = boundaryAfter,
            IncomingFirstDate = firstIncoming >= 0 ? result[firstIncoming].Timestamp.Date : null,
            IncomingLastDate = lastIncoming >= 0 ? result[lastIncoming].Timestamp.Date : null,
            ResultCount = result.Count,
            ResultFirstDate = result.Count > 0 ? result[0].Timestamp.Date : null,
            ResultLastDate = result.Count > 0 ? result[^1].Timestamp.Date : null,
            FirstIncomingResultIndex = firstIncoming,
            LastIncomingResultIndex = lastIncoming,
        };
        return new UserSeriesMergeResult(preview, result);
    }

    private static UserSeriesMergeResult Refused(int existingCount, int incomingCount, List<UserSeriesRowError> errors, int? resolvedIndex = null, DateTime? boundaryBefore = null, DateTime? boundaryAfter = null)
    {
        var preview = new UserSeriesMergePreview
        {
            CanApply = false,
            ErrorCodes = errors.Select(static e => e.Code).Distinct().ToArray(),
            Errors = errors.Take(UserSeriesImportLimits.MaxReportedRowErrors).ToArray(),
            ExistingCount = existingCount,
            IncomingCount = incomingCount,
            ResolvedIndex = resolvedIndex,
            BoundaryBeforeDate = boundaryBefore,
            BoundaryAfterDate = boundaryAfter,
        };
        return new UserSeriesMergeResult(preview, Array.Empty<CandleData>());
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------------------------

    private static long Day(CandleData bar) => bar.Timestamp.Date.Ticks;

    private static bool IsStrictlyAscending(IReadOnlyList<CandleData> bars)
    {
        for (int i = 1; i < bars.Count; i++)
        {
            if (Day(bars[i]) <= Day(bars[i - 1]))
            {
                return false;
            }
        }

        return true;
    }

    private static void Fail(List<UserSeriesRowError> errors, UserSeriesErrorCode code, string detail) => errors.Add(new UserSeriesRowError(0, code, detail));

    private static string ToDate(long dayTicks) => UserSeriesCellParser.FormatDay(new DateTime(dayTicks));

    private static string ListDates(List<long> dayTicks)
    {
        string text = string.Join(", ", dayTicks.Take(UserSeriesImportLimits.MaxReportedRowErrors).Select(ToDate));
        return dayTicks.Count > UserSeriesImportLimits.MaxReportedRowErrors ? text + ", ..." : text;
    }
}
