using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

public sealed class UserSeriesMergeEngineTests
{
    private static readonly DateTime Origin = new(2026, 1, 1);
    private readonly UserSeriesMergeEngine _engine = new();

    /// <summary>A bar on day <paramref name="day"/> after the origin; the close tells the bars apart.</summary>
    private static CandleData Bar(int day, decimal close = 10m, long volume = 100) =>
        new(Origin.AddDays(day), close, close + 1m, close - 1m, close, volume);

    private static List<CandleData> Bars(params int[] days) => days.Select(d => Bar(d, 100m + d)).ToList();

    private static List<CandleData> Incoming(params int[] days) => days.Select(d => Bar(d, 500m + d)).ToList();

    private static int[] Days(IEnumerable<CandleData> bars) => bars.Select(b => (int)(b.Timestamp.Date - Origin).TotalDays).ToArray();

    private static UserSeriesInsertOptions At(UserSeriesInsertMode mode, UserSeriesAdjustment adjustment = UserSeriesAdjustment.StrictValidate, int? index = null, int? anchorDay = null) =>
        new()
        {
            Mode = mode,
            Adjustment = adjustment,
            Index = index,
            AnchorDate = anchorDay is { } day ? Origin.AddDays(day) : null,
        };

    private static UserSeriesInsertOptions ByDate(UserSeriesConflictPolicy conflict = UserSeriesConflictPolicy.Fail) =>
        new() { Mode = UserSeriesInsertMode.ByTimestamp, Conflict = conflict };

    private static void AssertSamePreview(UserSeriesMergePreview expected, UserSeriesMergePreview actual)
    {
        Assert.Equal(expected.CanApply, actual.CanApply);
        Assert.Equal(expected.ErrorCodes, actual.ErrorCodes);
        Assert.Equal(expected.Errors, actual.Errors);
        Assert.Equal(expected.ExistingCount, actual.ExistingCount);
        Assert.Equal(expected.IncomingCount, actual.IncomingCount);
        Assert.Equal(expected.InsertedCount, actual.InsertedCount);
        Assert.Equal(expected.SkippedCount, actual.SkippedCount);
        Assert.Equal(expected.OverwrittenCount, actual.OverwrittenCount);
        Assert.Equal(expected.ShiftedExistingCount, actual.ShiftedExistingCount);
        Assert.Equal(expected.ShiftDeltaDays, actual.ShiftDeltaDays);
        Assert.Equal(expected.ResolvedIndex, actual.ResolvedIndex);
        Assert.Equal(expected.BoundaryBeforeDate, actual.BoundaryBeforeDate);
        Assert.Equal(expected.BoundaryAfterDate, actual.BoundaryAfterDate);
        Assert.Equal(expected.IncomingFirstDate, actual.IncomingFirstDate);
        Assert.Equal(expected.IncomingLastDate, actual.IncomingLastDate);
        Assert.Equal(expected.ResultCount, actual.ResultCount);
        Assert.Equal(expected.ResultFirstDate, actual.ResultFirstDate);
        Assert.Equal(expected.ResultLastDate, actual.ResultLastDate);
        Assert.Equal(expected.FirstIncomingResultIndex, actual.FirstIncomingResultIndex);
        Assert.Equal(expected.LastIncomingResultIndex, actual.LastIncomingResultIndex);
    }

    private static void AssertStrictlyAscending(IReadOnlyList<CandleData> bars)
    {
        for (int i = 1; i < bars.Count; i++)
        {
            Assert.True(bars[i].Timestamp.Date > bars[i - 1].Timestamp.Date, $"bar {i} is not after bar {i - 1}");
        }
    }

    // ---- the option matrix -----------------------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> Combinations()
    {
        foreach (UserSeriesInsertMode mode in Enum.GetValues<UserSeriesInsertMode>())
        {
            foreach (UserSeriesAdjustment adjustment in Enum.GetValues<UserSeriesAdjustment>())
            {
                foreach (UserSeriesConflictPolicy conflict in Enum.GetValues<UserSeriesConflictPolicy>())
                {
                    bool byDate = mode == UserSeriesInsertMode.ByTimestamp;
                    bool listed = byDate ? adjustment == UserSeriesAdjustment.StrictValidate : conflict == UserSeriesConflictPolicy.Fail;
                    yield return new object[] { mode, adjustment, conflict, listed };
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Combinations))]
    public void EveryModeAdjustmentAndConflict_IsOnlyRefusedAsACombination_WhenTheMatrixDoesNotListIt(
        UserSeriesInsertMode mode, UserSeriesAdjustment adjustment, UserSeriesConflictPolicy conflict, bool listed)
    {
        var options = new UserSeriesInsertOptions
        {
            Mode = mode,
            Adjustment = adjustment,
            Conflict = conflict,
            Index = mode == UserSeriesInsertMode.AtIndex ? 2 : null,
            AnchorDate = mode is UserSeriesInsertMode.BeforeTimestamp or UserSeriesInsertMode.AfterTimestamp ? Origin.AddDays(15) : null,
        };

        UserSeriesMergePreview preview = _engine.Preview(Bars(0, 10, 20, 30), Incoming(12, 13), options);

        Assert.Equal(!listed, preview.ErrorCodes.Contains(UserSeriesErrorCode.InvalidOptionCombination));
    }

    [Theory]
    [InlineData(UserSeriesInsertMode.AtIndex, null, null)]
    [InlineData(UserSeriesInsertMode.Prepend, 1, null)]
    [InlineData(UserSeriesInsertMode.BeforeTimestamp, null, null)]
    [InlineData(UserSeriesInsertMode.AfterTimestamp, null, null)]
    [InlineData(UserSeriesInsertMode.Append, null, 5)]
    [InlineData(UserSeriesInsertMode.ByTimestamp, null, 5)]
    [InlineData(UserSeriesInsertMode.ByTimestamp, 0, null)]
    [InlineData(UserSeriesInsertMode.AtIndex, 1, 5)]
    public void AnIndexOrAnAnchorThatTheModeDoesNotUseOrLacks_IsAnInvalidCombination(UserSeriesInsertMode mode, int? index, int? anchorDay)
    {
        var options = At(mode, index: index, anchorDay: anchorDay);

        UserSeriesMergePreview preview = _engine.Preview(Bars(0, 10), Incoming(5), options);

        Assert.False(preview.CanApply);
        Assert.Equal(new[] { UserSeriesErrorCode.InvalidOptionCombination }, preview.ErrorCodes);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public void AnIndexOutsideZeroToN_IsRefused(int index)
    {
        UserSeriesMergePreview preview = _engine.Preview(Bars(0, 10, 20), Incoming(5), At(UserSeriesInsertMode.AtIndex, index: index));

        Assert.False(preview.CanApply);
        Assert.Equal(new[] { UserSeriesErrorCode.TargetIndexOutOfRange }, preview.ErrorCodes);
    }

    // ---- a new series (n = 0) ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void ANewSeries_IsTheIncomingBarsInDateOrder()
    {
        UserSeriesMergeResult result = _engine.Merge(Array.Empty<CandleData>(), Incoming(7, 3, 5), ByDate());

        Assert.True(result.Preview.CanApply);
        Assert.Equal(new[] { 3, 5, 7 }, Days(result.Bars));
        Assert.Equal(0, result.Preview.ExistingCount);
        Assert.Equal(3, result.Preview.InsertedCount);
        Assert.Equal(0, result.Preview.FirstIncomingResultIndex);
        Assert.Equal(2, result.Preview.LastIncomingResultIndex);
        Assert.Null(result.Preview.ResolvedIndex);
        Assert.Equal(Origin.AddDays(3), result.Preview.ResultFirstDate);
        Assert.Equal(Origin.AddDays(7), result.Preview.ResultLastDate);
    }

    [Fact]
    public void ANewSeriesWithOneBar_IsThatBar()
    {
        UserSeriesMergeResult result = _engine.Merge(Array.Empty<CandleData>(), Incoming(4), ByDate());

        Assert.Equal(new[] { 4 }, Days(result.Bars));
    }

    [Theory]
    [InlineData(UserSeriesInsertMode.Prepend, UserSeriesAdjustment.StrictValidate, UserSeriesConflictPolicy.Fail)]
    [InlineData(UserSeriesInsertMode.Append, UserSeriesAdjustment.StrictValidate, UserSeriesConflictPolicy.Fail)]
    [InlineData(UserSeriesInsertMode.ByTimestamp, UserSeriesAdjustment.ShiftSuffix, UserSeriesConflictPolicy.Fail)]
    [InlineData(UserSeriesInsertMode.ByTimestamp, UserSeriesAdjustment.StrictValidate, UserSeriesConflictPolicy.OverwriteExisting)]
    [InlineData(UserSeriesInsertMode.ByTimestamp, UserSeriesAdjustment.StrictValidate, UserSeriesConflictPolicy.SkipIncoming)]
    public void ANewSeriesAllowsOnlyByDateStrictValidateAndFail(UserSeriesInsertMode mode, UserSeriesAdjustment adjustment, UserSeriesConflictPolicy conflict)
    {
        var options = new UserSeriesInsertOptions { Mode = mode, Adjustment = adjustment, Conflict = conflict };

        UserSeriesMergePreview preview = _engine.Preview(Array.Empty<CandleData>(), Incoming(1), options);

        Assert.Equal(new[] { UserSeriesErrorCode.InvalidOptionCombination }, preview.ErrorCodes);
    }

    [Fact]
    public void NoIncomingBar_IsRefused()
    {
        UserSeriesMergePreview preview = _engine.Preview(Bars(1), Array.Empty<CandleData>(), ByDate());

        Assert.Equal(new[] { UserSeriesErrorCode.NoValidRows }, preview.ErrorCodes);
    }

    // ---- the incoming bars -------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(UserSeriesInsertMode.ByTimestamp)]
    [InlineData(UserSeriesInsertMode.Append)]
    public void ADateThatOccursTwiceInTheIncomingBars_IsRefused(UserSeriesInsertMode mode)
    {
        UserSeriesMergePreview preview = _engine.Preview(Bars(0), Incoming(5, 6, 5), At(mode));

        Assert.Equal(new[] { UserSeriesErrorCode.DuplicateIncomingTimestamp }, preview.ErrorCodes);
        Assert.Contains("2026-01-06", preview.Errors[0].Detail);
    }

    [Fact]
    public void TheSameDayWithDifferentTimes_IsADuplicateToo()
    {
        var incoming = new List<CandleData>
        {
            new(Origin.AddDays(5), 1m, 2m, 1m, 2m, 1),
            new(Origin.AddDays(5).AddHours(9), 1m, 2m, 1m, 2m, 1),
        };

        UserSeriesMergePreview preview = _engine.Preview(Bars(0), incoming, ByDate());

        Assert.Equal(new[] { UserSeriesErrorCode.DuplicateIncomingTimestamp }, preview.ErrorCodes);
    }

    [Theory]
    [InlineData(UserSeriesInsertMode.Append)]
    [InlineData(UserSeriesInsertMode.Prepend)]
    public void APositionModeNeedsAscendingIncomingBars(UserSeriesInsertMode mode)
    {
        UserSeriesMergePreview preview = _engine.Preview(Bars(0), Incoming(7, 6), At(mode, UserSeriesAdjustment.ShiftSuffix));

        Assert.Equal(new[] { UserSeriesErrorCode.IncomingNotSorted }, preview.ErrorCodes);
    }

    [Fact]
    public void ByDate_SortsTheIncomingBars()
    {
        UserSeriesMergeResult result = _engine.Merge(Bars(0, 10), Incoming(8, 4, 6), ByDate());

        Assert.Equal(new[] { 0, 4, 6, 8, 10 }, Days(result.Bars));
    }

    [Fact]
    public void AnExistingSeriesThatIsNotAscending_IsRefusedNotMerged()
    {
        UserSeriesMergePreview preview = _engine.Preview(new List<CandleData> { Bar(5), Bar(3) }, Incoming(9), ByDate());

        Assert.Equal(new[] { UserSeriesErrorCode.ExistingSeriesReadFailed }, preview.ErrorCodes);
    }

    // ---- merge by date -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ByDate_InterleavesBarsOfBothSeries()
    {
        UserSeriesMergeResult result = _engine.Merge(Bars(0, 10, 20), Incoming(5, 15, 25), ByDate());

        Assert.True(result.Preview.CanApply);
        Assert.Equal(new[] { 0, 5, 10, 15, 20, 25 }, Days(result.Bars));
        Assert.Equal(6, result.Preview.ResultCount);
        Assert.Equal(3, result.Preview.InsertedCount);
        Assert.Equal(1, result.Preview.FirstIncomingResultIndex);
        Assert.Equal(5, result.Preview.LastIncomingResultIndex);
        Assert.Equal(Origin.AddDays(5), result.Preview.IncomingFirstDate);
        Assert.Equal(Origin.AddDays(25), result.Preview.IncomingLastDate);
        Assert.Equal(0, result.Preview.ShiftedExistingCount);
    }

    [Fact]
    public void ByDate_KeepsTheExistingBarsBitForBit()
    {
        List<CandleData> existing = Bars(0, 10, 20);

        UserSeriesMergeResult result = _engine.Merge(existing, Incoming(5), ByDate());

        Assert.Equal(existing[0], result.Bars[0]);
        Assert.Equal(existing[1], result.Bars[2]);
        Assert.Equal(existing[2], result.Bars[3]);
    }

    [Fact]
    public void ByDate_FailListsTheSharedDatesAndChangesNothing()
    {
        UserSeriesMergeResult result = _engine.Merge(Bars(0, 10, 20), Incoming(10, 20, 30), ByDate());

        Assert.False(result.Preview.CanApply);
        Assert.Empty(result.Bars);
        Assert.Equal(new[] { UserSeriesErrorCode.DuplicateTimestamp }, result.Preview.ErrorCodes);
        Assert.Contains("2026-01-11", result.Preview.Errors[0].Detail);
        Assert.Contains("2026-01-21", result.Preview.Errors[0].Detail);
        Assert.Equal(3, result.Preview.ExistingCount);
        Assert.Equal(3, result.Preview.IncomingCount);
    }

    [Fact]
    public void ByDate_OverwriteTakesTheWholeIncomingBarOnASharedDate()
    {
        List<CandleData> existing = Bars(0, 10, 20);
        List<CandleData> incoming = Incoming(10, 15);

        UserSeriesMergeResult result = _engine.Merge(existing, incoming, ByDate(UserSeriesConflictPolicy.OverwriteExisting));

        Assert.Equal(new[] { 0, 10, 15, 20 }, Days(result.Bars));
        Assert.Equal(incoming[0], result.Bars[1]);
        Assert.Equal(1, result.Preview.OverwrittenCount);
        Assert.Equal(0, result.Preview.SkippedCount);
        Assert.Equal(2, result.Preview.InsertedCount);
        Assert.Equal(4, result.Preview.ResultCount);
    }

    [Fact]
    public void ByDate_SkipKeepsTheExistingBarAndDropsTheIncomingOne()
    {
        List<CandleData> existing = Bars(0, 10, 20);

        UserSeriesMergeResult result = _engine.Merge(existing, Incoming(10, 15), ByDate(UserSeriesConflictPolicy.SkipIncoming));

        Assert.Equal(new[] { 0, 10, 15, 20 }, Days(result.Bars));
        Assert.Equal(existing[1], result.Bars[1]);
        Assert.Equal(1, result.Preview.SkippedCount);
        Assert.Equal(0, result.Preview.OverwrittenCount);
        Assert.Equal(1, result.Preview.InsertedCount);
        Assert.Equal(2, result.Preview.FirstIncomingResultIndex);
        Assert.Equal(2, result.Preview.LastIncomingResultIndex);
    }

    [Fact]
    public void ByDate_SkipOfEveryIncomingBar_LeavesNoIncomingBarInTheResult()
    {
        UserSeriesMergeResult result = _engine.Merge(Bars(0, 10), Incoming(0, 10), ByDate(UserSeriesConflictPolicy.SkipIncoming));

        Assert.True(result.Preview.CanApply);
        Assert.Equal(new[] { 0, 10 }, Days(result.Bars));
        Assert.Equal(2, result.Preview.SkippedCount);
        Assert.Equal(0, result.Preview.InsertedCount);
        Assert.Equal(-1, result.Preview.FirstIncomingResultIndex);
        Assert.Equal(-1, result.Preview.LastIncomingResultIndex);
        Assert.Null(result.Preview.IncomingFirstDate);
    }

    // ---- where a block is inserted ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(UserSeriesInsertMode.Prepend, null, null, 0)]
    [InlineData(UserSeriesInsertMode.Append, null, null, 3)]
    [InlineData(UserSeriesInsertMode.AtIndex, 0, null, 0)]
    [InlineData(UserSeriesInsertMode.AtIndex, 2, null, 2)]
    [InlineData(UserSeriesInsertMode.AtIndex, 3, null, 3)]
    [InlineData(UserSeriesInsertMode.BeforeTimestamp, null, 10, 1)]   // an existing date: the block goes before that bar
    [InlineData(UserSeriesInsertMode.BeforeTimestamp, null, 11, 2)]   // no bar on that date: before the first later bar
    [InlineData(UserSeriesInsertMode.BeforeTimestamp, null, -5, 0)]
    [InlineData(UserSeriesInsertMode.BeforeTimestamp, null, 99, 3)]
    [InlineData(UserSeriesInsertMode.AfterTimestamp, null, 10, 2)]    // an existing date: the block goes after that bar
    [InlineData(UserSeriesInsertMode.AfterTimestamp, null, 11, 2)]
    [InlineData(UserSeriesInsertMode.AfterTimestamp, null, -5, 0)]
    [InlineData(UserSeriesInsertMode.AfterTimestamp, null, 20, 3)]
    public void TheInsertIndexIsResolvedFromTheMode(UserSeriesInsertMode mode, int? index, int? anchorDay, int expectedIndex)
    {
        UserSeriesMergePreview preview = _engine.Preview(Bars(0, 10, 20), Incoming(5), At(mode, UserSeriesAdjustment.ShiftSuffix, index, anchorDay));

        Assert.True(preview.CanApply);
        Assert.Equal(expectedIndex, preview.ResolvedIndex);
        Assert.Equal(expectedIndex, preview.FirstIncomingResultIndex);
    }

    [Fact]
    public void TheBoundariesAreTheExistingBarsOnBothSidesOfTheBlock()
    {
        UserSeriesMergeResult result = _engine.Merge(Bars(0, 10, 20), Incoming(12, 13), At(UserSeriesInsertMode.AtIndex, index: 2));

        Assert.Equal(Origin.AddDays(10), result.Preview.BoundaryBeforeDate);
        Assert.Equal(Origin.AddDays(20), result.Preview.BoundaryAfterDate);
        Assert.Equal(new[] { 0, 10, 12, 13, 20 }, Days(result.Bars));
        Assert.Equal(0, result.Preview.ShiftedExistingCount);
        Assert.Equal(0, result.Preview.ShiftDeltaDays);
    }

    [Fact]
    public void AtTheStartAndAtTheEnd_ThereIsOnlyOneBoundary()
    {
        UserSeriesMergePreview start = _engine.Preview(Bars(10, 20), Incoming(1, 2), At(UserSeriesInsertMode.Prepend));
        UserSeriesMergePreview end = _engine.Preview(Bars(10, 20), Incoming(30, 31), At(UserSeriesInsertMode.Append));

        Assert.Null(start.BoundaryBeforeDate);
        Assert.Equal(Origin.AddDays(10), start.BoundaryAfterDate);
        Assert.Equal(Origin.AddDays(20), end.BoundaryBeforeDate);
        Assert.Null(end.BoundaryAfterDate);
    }

    // ---- StrictValidate ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void StrictValidate_RefusesABlockThatDoesNotStartAfterTheBarBeforeIt()
    {
        UserSeriesMergePreview preview = _engine.Preview(Bars(0, 10, 20), Incoming(10, 12), At(UserSeriesInsertMode.AtIndex, index: 2));

        Assert.False(preview.CanApply);
        Assert.Equal(new[] { UserSeriesErrorCode.InsertTimestampOrder }, preview.ErrorCodes);
        Assert.Contains("first incoming date", preview.Errors[0].Detail);
        Assert.Equal(2, preview.ResolvedIndex);
    }

    [Fact]
    public void StrictValidate_RefusesABlockThatDoesNotEndBeforeTheBarAfterIt()
    {
        UserSeriesMergePreview preview = _engine.Preview(Bars(0, 10, 20), Incoming(12, 20), At(UserSeriesInsertMode.AtIndex, index: 2));

        Assert.Equal(new[] { UserSeriesErrorCode.InsertTimestampOrder }, preview.ErrorCodes);
        Assert.Contains("last incoming date", preview.Errors[0].Detail);
    }

    [Fact]
    public void StrictValidate_ReportsBothBoundariesThatFail()
    {
        UserSeriesMergePreview preview = _engine.Preview(Bars(0, 10, 20), Incoming(5, 25), At(UserSeriesInsertMode.AtIndex, index: 2));

        Assert.Equal(2, preview.Errors.Count);
        Assert.Equal(new[] { UserSeriesErrorCode.InsertTimestampOrder }, preview.ErrorCodes);
    }

    [Fact]
    public void StrictValidate_KeepsEveryDateAsGiven()
    {
        UserSeriesMergeResult result = _engine.Merge(Bars(0, 10, 20), Incoming(12, 17), At(UserSeriesInsertMode.AfterTimestamp, anchorDay: 10));

        Assert.Equal(new[] { 0, 10, 12, 17, 20 }, Days(result.Bars));
    }

    // ---- ShiftSuffix ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ShiftSuffix_ReDatesTheBlockAsConsecutiveDaysAfterThePreviousBar()
    {
        UserSeriesMergeResult result = _engine.Merge(Bars(0, 10, 100), Incoming(50, 90), At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.ShiftSuffix, index: 2));

        Assert.Equal(new[] { 0, 10, 11, 12, 100 }, Days(result.Bars));
        Assert.Equal(0, result.Preview.ShiftedExistingCount);
        Assert.Equal(0, result.Preview.ShiftDeltaDays);
        Assert.Equal(Origin.AddDays(11), result.Preview.IncomingFirstDate);
        Assert.Equal(Origin.AddDays(12), result.Preview.IncomingLastDate);
    }

    [Fact]
    public void ShiftSuffix_KeepsTheBarsOfTheBlockExceptForTheirDates()
    {
        List<CandleData> incoming = Incoming(50, 90);

        UserSeriesMergeResult result = _engine.Merge(Bars(0, 10), incoming, At(UserSeriesInsertMode.Append, UserSeriesAdjustment.ShiftSuffix));

        Assert.Equal(incoming[0] with { Timestamp = Origin.AddDays(11) }, result.Bars[2]);
        Assert.Equal(incoming[1] with { Timestamp = Origin.AddDays(12) }, result.Bars[3]);
    }

    [Fact]
    public void ShiftSuffix_MovesTheLaterBarsWhenTheBlockWouldRunIntoThem()
    {
        // e0=0, e1=10, e2=12, e3=20; a block of 4 bars goes between e1 and e2: it takes days 11..14, so e2 and e3 must move 3 days later (12 -> 15, 20 -> 23).
        List<CandleData> existing = Bars(0, 10, 12, 20);

        UserSeriesMergeResult result = _engine.Merge(existing, Incoming(1, 2, 3, 4), At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.ShiftSuffix, index: 2));

        Assert.Equal(new[] { 0, 10, 11, 12, 13, 14, 15, 23 }, Days(result.Bars));
        Assert.Equal(3, result.Preview.ShiftDeltaDays);
        Assert.Equal(2, result.Preview.ShiftedExistingCount);
        Assert.Equal(existing[2] with { Timestamp = Origin.AddDays(15) }, result.Bars[6]);
        Assert.Equal(existing[3] with { Timestamp = Origin.AddDays(23) }, result.Bars[7]);
        AssertStrictlyAscending(result.Bars);
    }

    [Fact]
    public void ShiftSuffix_MovesNothingWhenTheBlockEndsJustBeforeTheNextBar()
    {
        // The block takes days 11, 12 and the next bar is on day 13: delta = max(0, 12 + 1 - 13) = 0.
        UserSeriesMergeResult result = _engine.Merge(Bars(0, 10, 13), Incoming(1, 2), At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.ShiftSuffix, index: 2));

        Assert.Equal(new[] { 0, 10, 11, 12, 13 }, Days(result.Bars));
        Assert.Equal(0, result.Preview.ShiftDeltaDays);
        Assert.Equal(0, result.Preview.ShiftedExistingCount);
    }

    [Fact]
    public void ShiftSuffix_AtTheStart_PlacesTheBlockOnTheDaysBeforeTheFirstBar()
    {
        UserSeriesMergeResult result = _engine.Merge(Bars(10, 20), Incoming(1, 2, 3), At(UserSeriesInsertMode.Prepend, UserSeriesAdjustment.ShiftSuffix));

        Assert.Equal(new[] { 7, 8, 9, 10, 20 }, Days(result.Bars));
        Assert.Equal(0, result.Preview.ShiftedExistingCount);
    }

    [Fact]
    public void ShiftSuffix_BeforeTheMinimumDate_IsAnUnderflow()
    {
        var existing = new List<CandleData> { new(UserSeriesImportLimits.MinDate.AddDays(1), 1m, 2m, 1m, 2m, 1) };
        var incoming = new List<CandleData> { Bar(0), Bar(1) };

        UserSeriesMergePreview preview = _engine.Preview(existing, incoming, At(UserSeriesInsertMode.Prepend, UserSeriesAdjustment.ShiftSuffix));

        Assert.Equal(new[] { UserSeriesErrorCode.TimestampUnderflow }, preview.ErrorCodes);
    }

    [Fact]
    public void ShiftSuffix_AtTheMinimumDateItself_IsAccepted()
    {
        var existing = new List<CandleData> { new(UserSeriesImportLimits.MinDate.AddDays(2), 1m, 2m, 1m, 2m, 1) };
        var incoming = new List<CandleData> { Bar(0), Bar(1) };

        UserSeriesMergeResult result = _engine.Merge(existing, incoming, At(UserSeriesInsertMode.Prepend, UserSeriesAdjustment.ShiftSuffix));

        Assert.True(result.Preview.CanApply);
        Assert.Equal(UserSeriesImportLimits.MinDate, result.Bars[0].Timestamp);
    }

    [Fact]
    public void ShiftSuffix_PastTheMaximumDate_IsAnOverflow()
    {
        var existing = new List<CandleData>
        {
            new(UserSeriesImportLimits.MaxDate.AddDays(-20), 1m, 2m, 1m, 2m, 1),
            new(UserSeriesImportLimits.MaxDate, 1m, 2m, 1m, 2m, 1),
        };
        var incoming = new List<CandleData> { Bar(0), Bar(1), Bar(2) };

        // Three bars take the 3 days after the first bar and stay clear of the last one: nothing moves.
        UserSeriesMergePreview fits = _engine.Preview(existing, incoming, At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.ShiftSuffix, index: 1));
        Assert.True(fits.CanApply);
        Assert.Equal(0, fits.ShiftDeltaDays);

        // A block of 25 bars runs 5 days into the last bar, which would then end after the maximum date.
        var large = Enumerable.Range(0, 25).Select(i => Bar(i)).ToList();
        UserSeriesMergePreview overflow = _engine.Preview(existing, large, At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.ShiftSuffix, index: 1));
        Assert.Equal(new[] { UserSeriesErrorCode.TimestampOverflow }, overflow.ErrorCodes);
    }

    [Fact]
    public void ShiftSuffix_AtTheEnd_PastTheMaximumDate_IsAnOverflow()
    {
        var existing = new List<CandleData> { new(UserSeriesImportLimits.MaxDate, 1m, 2m, 1m, 2m, 1) };

        UserSeriesMergePreview preview = _engine.Preview(existing, new List<CandleData> { Bar(0) }, At(UserSeriesInsertMode.Append, UserSeriesAdjustment.ShiftSuffix));

        Assert.Equal(new[] { UserSeriesErrorCode.TimestampOverflow }, preview.ErrorCodes);
    }

    // ---- InterpolateGap ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void InterpolateGap_SpreadsTheBlockOverTheFreeDays()
    {
        // The gap between day 0 and day 10 has 9 free days; 2 bars go to floor(1 * 10 / 3) = 3 and floor(2 * 10 / 3) = 6.
        UserSeriesMergeResult result = _engine.Merge(Bars(0, 10, 20), Incoming(40, 50), At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.InterpolateGap, index: 1));

        Assert.Equal(new[] { 0, 3, 6, 10, 20 }, Days(result.Bars));
        Assert.Equal(0, result.Preview.ShiftedExistingCount);
    }

    [Fact]
    public void InterpolateGap_LeavesTheExistingBarsUntouched()
    {
        List<CandleData> existing = Bars(0, 10, 20);

        UserSeriesMergeResult result = _engine.Merge(existing, Incoming(40), At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.InterpolateGap, index: 1));

        Assert.Equal(existing[0], result.Bars[0]);
        Assert.Equal(existing[1], result.Bars[2]);
        Assert.Equal(existing[2], result.Bars[3]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void InterpolateGap_NeedsAPositionBetweenTwoExistingBars(int index)
    {
        UserSeriesMergePreview preview = _engine.Preview(Bars(0, 10, 20), Incoming(5), At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.InterpolateGap, index: index));

        Assert.Equal(new[] { UserSeriesErrorCode.InsertGapNotApplicable }, preview.ErrorCodes);
    }

    [Fact]
    public void InterpolateGap_RefusesABlockThatDoesNotFitTheFreeDays()
    {
        // Days 0 and 4 leave 3 free days; 4 bars do not fit.
        UserSeriesMergePreview preview = _engine.Preview(Bars(0, 4), Incoming(1, 2, 3, 4), At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.InterpolateGap, index: 1));

        Assert.Equal(new[] { UserSeriesErrorCode.InsertGapInsufficient }, preview.ErrorCodes);
    }

    [Fact]
    public void InterpolateGap_UsesEveryFreeDayWhenTheBlockFillsTheGapExactly()
    {
        UserSeriesMergeResult result = _engine.Merge(Bars(0, 4), Incoming(1, 2, 3), At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.InterpolateGap, index: 1));

        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, Days(result.Bars));
    }

    [Fact]
    public void InterpolateGap_StaysStrictlyInsideTheGapAndStrictlyAscending_ForEverySmallGapAndBlockSize()
    {
        for (int gap = 2; gap <= 40; gap++)
        {
            for (int m = 1; m <= gap - 1; m++)
            {
                List<CandleData> existing = Bars(0, gap);
                List<CandleData> incoming = Incoming(Enumerable.Range(100, m).ToArray());

                UserSeriesMergeResult result = _engine.Merge(existing, incoming, At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.InterpolateGap, index: 1));

                Assert.True(result.Preview.CanApply, $"gap {gap}, m {m}");
                AssertStrictlyAscending(result.Bars);
                Assert.Equal(m + 2, result.Bars.Count);
                Assert.True(result.Bars[1].Timestamp > Origin && result.Bars[m].Timestamp < Origin.AddDays(gap), $"gap {gap}, m {m}");
            }
        }
    }

    // ---- limits -----------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AResultOverTheRowLimit_IsRefused()
    {
        var existing = Enumerable.Range(0, 40_000).Select(i => new CandleData(new DateTime(2000, 1, 1).AddDays(i), 10m, 11m, 9m, 10m, 1)).ToList();
        var incoming = Enumerable.Range(0, 35_001).Select(i => new CandleData(new DateTime(1900, 1, 1).AddDays(i), 10m, 11m, 9m, 10m, 1)).ToList();

        UserSeriesMergePreview preview = _engine.Preview(existing, incoming, ByDate());

        Assert.False(preview.CanApply);
        Assert.Equal(new[] { UserSeriesErrorCode.SeriesRowLimitExceeded }, preview.ErrorCodes);
    }

    [Fact]
    public void AResultOfExactlyTheRowLimit_IsAccepted()
    {
        var existing = Enumerable.Range(0, 40_000).Select(i => new CandleData(new DateTime(2000, 1, 1).AddDays(i), 10m, 11m, 9m, 10m, 1)).ToList();
        var incoming = Enumerable.Range(0, 35_000).Select(i => new CandleData(new DateTime(1900, 1, 1).AddDays(i), 10m, 11m, 9m, 10m, 1)).ToList();

        UserSeriesMergeResult result = _engine.Merge(existing, incoming, ByDate());

        Assert.True(result.Preview.CanApply);
        Assert.Equal(UserSeriesImportLimits.MaxTotalSeriesRows, result.Bars.Count);
    }

    // ---- the preview is the merge -------------------------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> Scenarios()
    {
        yield return new object[] { new[] { 0, 10, 20 }, new[] { 5, 15 }, ByDate() };
        yield return new object[] { new[] { 0, 10, 20 }, new[] { 10, 15 }, ByDate() };
        yield return new object[] { new[] { 0, 10, 20 }, new[] { 10, 15 }, ByDate(UserSeriesConflictPolicy.SkipIncoming) };
        yield return new object[] { new[] { 0, 10, 20 }, new[] { 10, 15 }, ByDate(UserSeriesConflictPolicy.OverwriteExisting) };
        yield return new object[] { new[] { 0, 10, 20 }, new[] { 12, 13 }, At(UserSeriesInsertMode.AtIndex, index: 2) };
        yield return new object[] { new[] { 0, 10, 20 }, new[] { 12, 25 }, At(UserSeriesInsertMode.AtIndex, index: 2) };
        yield return new object[] { new[] { 0, 10, 12, 20 }, new[] { 1, 2, 3, 4 }, At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.ShiftSuffix, index: 2) };
        yield return new object[] { new[] { 0, 10, 20 }, new[] { 40, 50 }, At(UserSeriesInsertMode.AtIndex, UserSeriesAdjustment.InterpolateGap, index: 1) };
        yield return new object[] { new[] { 0, 10, 20 }, new[] { 40, 50 }, At(UserSeriesInsertMode.Prepend, UserSeriesAdjustment.InterpolateGap) };
        yield return new object[] { Array.Empty<int>(), new[] { 4, 2 }, ByDate() };
        yield return new object[] { new[] { 0, 10 }, new[] { 5, 5 }, ByDate() };
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void ThePreviewEqualsThePreviewOfTheMerge_InEveryField(int[] existingDays, int[] incomingDays, UserSeriesInsertOptions options)
    {
        List<CandleData> existing = Bars(existingDays);
        List<CandleData> incoming = Incoming(incomingDays);

        UserSeriesMergePreview preview = _engine.Preview(existing, incoming, options);
        UserSeriesMergeResult merge = _engine.Merge(existing, incoming, options);

        AssertSamePreview(preview, merge.Preview);
        Assert.Equal(merge.Preview.CanApply, merge.Bars.Count == merge.Preview.ResultCount && merge.Bars.Count > 0);
        if (merge.Preview.CanApply)
        {
            AssertStrictlyAscending(merge.Bars);
            Assert.Equal(merge.Preview.ResultFirstDate, merge.Bars[0].Timestamp.Date);
            Assert.Equal(merge.Preview.ResultLastDate, merge.Bars[^1].Timestamp.Date);
            Assert.Equal(merge.Preview.IncomingFirstDate, merge.Bars[merge.Preview.FirstIncomingResultIndex].Timestamp.Date);
            Assert.Equal(merge.Preview.IncomingLastDate, merge.Bars[merge.Preview.LastIncomingResultIndex].Timestamp.Date);
        }
    }

    [Fact]
    public void ATimeOfDayInTheExistingBars_DoesNotMakeTheSameDayADifferentDate()
    {
        var existing = new List<CandleData> { new(Origin.AddDays(5).AddHours(9), 1m, 2m, 1m, 2m, 1) };

        UserSeriesMergePreview preview = _engine.Preview(existing, Incoming(5), ByDate());

        Assert.Equal(new[] { UserSeriesErrorCode.DuplicateTimestamp }, preview.ErrorCodes);
    }
}
