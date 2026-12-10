namespace StockAnalyzer.Core.Models.UserSeries;

/// <summary>Where and how the incoming bars join the existing series.</summary>
public enum UserSeriesInsertMode
{
    /// <summary>Merge by date: the bars of both series are put in date order (bars may interleave). The default.</summary>
    ByTimestamp,

    /// <summary>Insert the incoming block before the first existing bar.</summary>
    Prepend,

    /// <summary>Insert the incoming block after the last existing bar.</summary>
    Append,

    /// <summary>Insert the incoming block before the existing bar at <see cref="UserSeriesInsertOptions.Index"/> (0 to n).</summary>
    AtIndex,

    /// <summary>Insert the incoming block before the first existing bar dated on or after <see cref="UserSeriesInsertOptions.AnchorDate"/>.</summary>
    BeforeTimestamp,

    /// <summary>Insert the incoming block before the first existing bar dated after <see cref="UserSeriesInsertOptions.AnchorDate"/>.</summary>
    AfterTimestamp,
}

/// <summary>What happens when the dates of the incoming block do not fit between its neighbours (position modes only).</summary>
public enum UserSeriesAdjustment
{
    /// <summary>Nothing moves; the block must already fit between its neighbours. The default.</summary>
    StrictValidate,

    /// <summary>The incoming dates are replaced by consecutive calendar days after the previous bar, and the later existing bars move later if they would collide.</summary>
    ShiftSuffix,

    /// <summary>The incoming dates are spread over the free days between two existing bars (existing bars do not move).</summary>
    InterpolateGap,
}

/// <summary>What happens to a date that both series hold (<see cref="UserSeriesInsertMode.ByTimestamp"/> only).</summary>
public enum UserSeriesConflictPolicy
{
    /// <summary>The merge is refused. The default.</summary>
    Fail,

    /// <summary>The existing bar stays and the incoming bar of that date is dropped.</summary>
    SkipIncoming,

    /// <summary>The incoming bar replaces the whole existing bar of that date.</summary>
    OverwriteExisting,
}

/// <summary>The choices of one merge. A combination the matrix does not list is refused as <see cref="UserSeriesErrorCode.InvalidOptionCombination"/>.</summary>
public sealed record UserSeriesInsertOptions
{
    public UserSeriesInsertMode Mode { get; init; } = UserSeriesInsertMode.ByTimestamp;

    /// <summary>Required for <see cref="UserSeriesInsertMode.AtIndex"/> (0 to n); null for every other mode.</summary>
    public int? Index { get; init; }

    /// <summary>Required for the Before and After modes (it need not be the date of an existing bar); null for every other mode.</summary>
    public DateTime? AnchorDate { get; init; }

    public UserSeriesAdjustment Adjustment { get; init; } = UserSeriesAdjustment.StrictValidate;

    public UserSeriesConflictPolicy Conflict { get; init; } = UserSeriesConflictPolicy.Fail;
}

/// <summary>
/// What a merge would do, derived from the same plan that <see cref="Interfaces.IUserSeriesMergeEngine.Merge"/> executes, so the preview and the merge agree by construction.
/// When <see cref="CanApply"/> is false the fields that describe the result are 0 or null.
/// </summary>
public sealed record UserSeriesMergePreview
{
    public bool CanApply { get; init; }

    /// <summary>The reasons the merge is refused, in the order they were found.</summary>
    public IReadOnlyList<UserSeriesErrorCode> ErrorCodes { get; init; } = Array.Empty<UserSeriesErrorCode>();

    /// <summary>A short English description for each reason, with the boundary or date that failed.</summary>
    public IReadOnlyList<UserSeriesRowError> Errors { get; init; } = Array.Empty<UserSeriesRowError>();

    public int ExistingCount { get; init; }

    public int IncomingCount { get; init; }

    /// <summary>How many incoming bars end up in the result.</summary>
    public int InsertedCount { get; init; }

    /// <summary>How many incoming bars were dropped because the existing bar of that date stays (<see cref="UserSeriesConflictPolicy.SkipIncoming"/>).</summary>
    public int SkippedCount { get; init; }

    /// <summary>How many existing bars were replaced by the incoming bar of the same date (<see cref="UserSeriesConflictPolicy.OverwriteExisting"/>).</summary>
    public int OverwrittenCount { get; init; }

    /// <summary>How many existing bars got a later date (<see cref="UserSeriesAdjustment.ShiftSuffix"/>).</summary>
    public int ShiftedExistingCount { get; init; }

    /// <summary>By how many calendar days the existing bars after the block moved later (0 when none moved).</summary>
    public int ShiftDeltaDays { get; init; }

    /// <summary>The insert index k of a position mode; null for <see cref="UserSeriesInsertMode.ByTimestamp"/> and for a new series.</summary>
    public int? ResolvedIndex { get; init; }

    /// <summary>The date of the existing bar just before the block (position modes; null when the block starts the series).</summary>
    public DateTime? BoundaryBeforeDate { get; init; }

    /// <summary>The date of the existing bar just after the block (position modes; null when the block ends the series).</summary>
    public DateTime? BoundaryAfterDate { get; init; }

    /// <summary>The first date the incoming block has in the result (null when no incoming bar is in the result).</summary>
    public DateTime? IncomingFirstDate { get; init; }

    /// <summary>The last date the incoming block has in the result.</summary>
    public DateTime? IncomingLastDate { get; init; }

    public int ResultCount { get; init; }

    public DateTime? ResultFirstDate { get; init; }

    public DateTime? ResultLastDate { get; init; }

    /// <summary>The index in the result of the first bar that comes from the incoming series (-1 when none does).</summary>
    public int FirstIncomingResultIndex { get; init; } = -1;

    /// <summary>The index in the result of the last bar that comes from the incoming series (-1 when none does).</summary>
    public int LastIncomingResultIndex { get; init; } = -1;
}

/// <summary>The outcome of a merge: the preview and, when it can be applied, the resulting bars.</summary>
public sealed record UserSeriesMergeResult(UserSeriesMergePreview Preview, IReadOnlyList<CandleData> Bars);
