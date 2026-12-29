using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Common;
using System.Collections.Immutable;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Notes;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Notes;
using Xunit;
using Xunit.Abstractions;
using Fixture = StockAnalyzer.Avalonia.Tests.ViewModels.Notes.NoteTimelineViewModelTests.Nt02Fixture;

using PublicationDispatcher = StockAnalyzer.Avalonia.Tests.ViewModels.Notes.NoteTimelineViewModelTests.Nt02PublicationDispatcher;

namespace StockAnalyzer.Avalonia.Tests.ViewModels.Notes;

[Collection("LocalizationSharedState")]
public sealed class CatalystPaginationTests : IDisposable
{
    private readonly CultureInfo _originalCulture = CultureInfo.CurrentCulture;
    private readonly string _originalLanguage = LocalizationManager.Instance.CurrentLanguage;
    private readonly ITestOutputHelper output;

    public CatalystPaginationTests(ITestOutputHelper testOutput)
    {
        output = testOutput;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        LocalizationManager.Instance.Initialize("en");
    }

    public void Dispose()
    {
        LocalizationManager.Instance.Initialize(_originalLanguage);
        CultureInfo.CurrentCulture = _originalCulture;
    }

    private static readonly DateTime Created = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
    private static Note Make(int i, DateTime? date = null) => new(
        Guid.Parse($"00000000-0000-0000-0000-{i:D12}"), $"catalyst {i}", Created, Created)
        { CatalystDate = date ?? DateTime.Today.AddDays(i), RelatedTicker = "AAPL" };

    private static async Task Seed(Fixture f, int n)
    {
        for (int i = 1; i <= n; i++) await f.Repository.CreateAsync(Make(i));
        await f.Timeline.OpenTrashCommand.ExecuteAsync(null); // existing accepted metadata-refresh entry
    }

    private static void AssertPage(NoteTimelineViewModel vm, int n, int offset, int size)
    {
        Assert.Equal(n, vm.UpcomingCatalystsTotalCount);
        Assert.Equal(offset, vm.UpcomingCatalystsOffset);
        var expectedCount = Math.Min(size, n - offset);
        Assert.Equal(expectedCount, vm.UpcomingCatalysts.Count);
        Assert.Equal(Enumerable.Range(offset + 1, expectedCount).Select(i => Make(i).Id), vm.UpcomingCatalysts.Select(x => x.Note.Id));
        Assert.Equal(offset > 0, vm.PreviousCatalystsPageCommand.CanExecute(null));
        Assert.Equal((long)offset + expectedCount < n, vm.NextCatalystsPageCommand.CanExecute(null));
        var locale = LocalizationManager.Instance;
        var key = n == 0 ? "Note_CatalystsPage_EmptyCount" : "Note_CatalystsPage_Count";
        Assert.True(locale.ContainsKey(key));
        var expectedText = n == 0 ? locale.Get(key)
            : string.Format(CultureInfo.InvariantCulture, locale.Get(key), offset + 1, offset + expectedCount, n);
        Assert.Equal(expectedText, vm.UpcomingCatalystsPageCount);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(7)]
    public async Task Pages_ExactBoundaries_NoExtraReadsOrWrites(int n)
    {
        using var f = await Fixture.CreateAsync();
        f.Settings.SetUpcomingCatalystsLimit(3);
        await Seed(f, n);
        var reads = f.Query.CatalystReads;
        var before = await f.Repository.GetAllActiveAsync();
        var vm = f.Timeline;
        AssertPage(vm, n, 0, 3);
        vm.PreviousCatalystsPageCommand.Execute(null); // forced disabled command is still a no-op
        int offset = 0;
        while (vm.NextCatalystsPageCommand.CanExecute(null))
        {
            vm.NextCatalystsPageCommand.Execute(null); offset += 3; AssertPage(vm, n, offset, 3);
        }
        vm.NextCatalystsPageCommand.Execute(null); AssertPage(vm, n, offset, 3);
        vm.FilterCriteria = new NoteFilterCriteria { SearchText = "absent" };
        await vm.RefreshAsync();
        AssertPage(vm, n, offset, 3); // timeline filters neither replace nor reset the global snapshot
        while (vm.PreviousCatalystsPageCommand.CanExecute(null))
        {
            vm.PreviousCatalystsPageCommand.Execute(null); offset -= 3; AssertPage(vm, n, offset, 3);
        }
        Assert.Equal(reads, f.Query.CatalystReads);
        Assert.Equal(before, await f.Repository.GetAllActiveAsync());
        output.WriteLine($"N={n}, P=3; exact IDs/counts all pages, reads delta=0, tolerance=0; runtime={Environment.Version}");
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task GlobalSnapshot_OrderingRetentionNullTrashAndFilter(bool query)
    {
        using var f = await Fixture.CreateAsync(useQueryService: query);
        var today = DateTime.Today;
        Note[] notes = [Make(1, today.AddDays(-2)), Make(2, today.AddDays(-1)),
            Make(3, today), Make(4, today) with { CreatedAt = Created.ToLocalTime() },
            Make(5, today) with { CreatedAt = Created.AddHours(1) },
            Make(6) with { CatalystDate = null }, Make(7, today)];
        foreach (var n in notes) await f.Repository.CreateAsync(n);
        await f.Repository.SoftDeleteAsync(notes[6].Id);
        await f.Timeline.OpenTrashCommand.ExecuteAsync(null);
        Guid[] expected = [notes[1].Id, notes[4].Id, notes[3].Id, notes[2].Id];
        Assert.Equal(expected, f.Timeline.UpcomingCatalysts.Select(x => x.Note.Id));
        Assert.Equal(4, f.Timeline.UpcomingCatalystsTotalCount);
        f.Timeline.FilterCriteria = new NoteFilterCriteria { SelectedTickers = ImmutableHashSet.Create("NO_MATCH"), SearchText = "absent" };
        await f.Timeline.RefreshAsync();
        Assert.Empty(f.Timeline.DisplayedNotes);
        Assert.Equal(expected, f.Timeline.UpcomingCatalysts.Select(x => x.Note.Id));
        f.Settings.SetUpcomingCatalystsPastDaysRetention(0);
        await f.Timeline.RefreshAsync();
        Assert.Equal(expected.Skip(1), f.Timeline.UpcomingCatalysts.Select(x => x.Note.Id));
        output.WriteLine($"query={query}; expected/actual order={string.Join(",", expected)}, UTC/local tie retained; tolerance=0");
    }

    [Fact]
    public async Task PageSizeRefreshDetailEditDeleteRestore_ReplaceSnapshot()
    {
        using var f = await Fixture.CreateAsync(pageSize: 20);
        f.Settings.SetUpcomingCatalystsLimit(3); await Seed(f, 7);
        var vm = f.Timeline;
        vm.NextCatalystsPageCommand.Execute(null);
        int reads = f.Query.CatalystReads;
        f.Settings.SetUpcomingCatalystsLimit(2);
        AssertPage(vm, 7, 0, 2); Assert.Equal(reads, f.Query.CatalystReads);
        vm.NextCatalystsPageCommand.Execute(null);
        var card = vm.UpcomingCatalysts[0]; card.NavigateCommand.Execute(null);
        await vm.DetailThreadLoadTask!;
        Assert.Equal(Make(3).Id, vm.SelectedDetailItem!.Note.Id);
        vm.SelectedDetailItem.EditCommand.Execute(null);
        vm.EditingNote!.CatalystDate = null;
        await vm.SaveEditCommand.ExecuteAsync(null);
        Assert.Equal(6, vm.UpcomingCatalystsTotalCount); Assert.Equal(0, vm.UpcomingCatalystsOffset);
        Assert.Equal(new[] { 1, 2, 4, 5, 6, 7 }.Select(i => Make(i).Id), ReadAllPages(vm));
        vm.BackToListCommand.Execute(null);
        var first = vm.DisplayedNotes.Single(x => x.Note.Id == Make(1).Id);
        await first.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(5, vm.UpcomingCatalystsTotalCount);
        Assert.Equal(new[] { 2, 4, 5, 6, 7 }.Select(i => Make(i).Id), ReadAllPages(vm));
        await f.Repository.RestoreAsync(Make(1).Id);
        await vm.OpenTrashCommand.ExecuteAsync(null);
        Assert.Equal(6, vm.UpcomingCatalystsTotalCount);
        Assert.Equal(new[] { 1, 2, 4, 5, 6, 7 }.Select(i => Make(i).Id), ReadAllPages(vm));
        vm.NextCatalystsPageCommand.Execute(null);
        await vm.OpenTrashCommand.ExecuteAsync(null);
        Assert.Equal(0, vm.UpcomingCatalystsOffset);
        output.WriteLine("page-size: no read; page→detail→unschedule: N7→6; delete→restore: N6→5→6; refreshed offset=0");
    }

    private static Guid[] ReadAllPages(NoteTimelineViewModel vm)
    {
        while (vm.PreviousCatalystsPageCommand.CanExecute(null)) vm.PreviousCatalystsPageCommand.Execute(null);
        var ids = new List<Guid>();
        do
        {
            ids.AddRange(vm.UpcomingCatalysts.Select(x => x.Note.Id));
            if (!vm.NextCatalystsPageCommand.CanExecute(null)) break;
            vm.NextCatalystsPageCommand.Execute(null);
        } while (true);
        while (vm.PreviousCatalystsPageCommand.CanExecute(null)) vm.PreviousCatalystsPageCommand.Execute(null);
        return ids.ToArray();
    }

    [Theory]
    [InlineData("failure")] [InlineData("cancellation")] [InlineData("stale")] [InlineData("disposed")]
    public async Task RejectedRefresh_DoesNotReplaceConfirmedPage(string mode)
    {
        using var f = await Fixture.CreateAsync();
        f.Settings.SetUpcomingCatalystsLimit(3); await Seed(f, 7);
        var vm = f.Timeline; vm.NextCatalystsPageCommand.Execute(null);
        var enter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<Note>>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Query.Catalysts = (_, _) => { enter.TrySetResult(); return release.Task; };
        var pending = vm.OpenTrashCommand.ExecuteAsync(null);
        await enter.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (mode == "failure") release.SetException(new IOException("synthetic read failure"));
        else if (mode == "cancellation") release.SetException(new OperationCanceledException());
        else if (mode == "disposed") { vm.Dispose(); release.SetResult(Array.Empty<Note>()); }
        else
        {
            f.Query.Catalysts = (_, _) => Task.FromResult<IReadOnlyList<Note>>([Make(1), Make(2), Make(3), Make(4)]);
            await vm.RefreshAsync(); // accepted newer generation
            vm.NextCatalystsPageCommand.Execute(null);
            release.SetResult(Array.Empty<Note>());
        }
        if (mode == "failure") await Assert.ThrowsAsync<IOException>(() => pending);
        else await pending;
        if (mode == "disposed")
        {
            Assert.False(vm.HasConfirmedCatalystSnapshot);
            Assert.False(vm.NextCatalystsPageCommand.CanExecute(null));
            Assert.False(vm.PreviousCatalystsPageCommand.CanExecute(null));
            vm.NextCatalystsPageCommand.Execute(null); vm.PreviousCatalystsPageCommand.Execute(null);
            Assert.Equal(0, vm.UpcomingCatalystsOffset);
            Assert.Equal(0, vm.UpcomingCatalystsTotalCount);
            Assert.Empty(vm.UpcomingCatalysts);
            Assert.Empty(vm.CatalystCalendarDays);
            output.WriteLine("Disposed view releases the former page and ignores the stale outcome.");
            return;
        }
        Assert.Equal(mode switch
        {
            "failure" => LocalizationManager.Instance["Note_CatalystsCalendar_ReadFailed"],
            "cancellation" => LocalizationManager.Instance["Note_CatalystsCalendar_ReadCanceled"],
            _ => string.Empty
        }, vm.CatalystReadStatus);
        Assert.Equal(mode == "stale" ? 4 : 7, vm.UpcomingCatalystsTotalCount);
        Assert.Equal(3, vm.UpcomingCatalystsOffset);
        Assert.Equal(Make(4).Id, vm.UpcomingCatalysts[0].Note.Id);
        output.WriteLine($"rejected={mode}; confirmed offset=3 retained; tolerance=0");
    }

    [Fact]
    public async Task SnapshotCopiesMutableServiceList_AndLocalizesCount()
    {
        using var f = await Fixture.CreateAsync();
        f.Settings.SetUpcomingCatalystsLimit(1);
        var returned = new List<Note> { Make(2), Make(1) };
        f.Query.Catalysts = (criteria, _) =>
        {
            Assert.Null(criteria.CanonicalTicker);
            Assert.Equal(DateOnly.MaxValue, criteria.ToDateInclusive);
            return Task.FromResult<IReadOnlyList<Note>>(returned);
        };
        await f.Timeline.OpenTrashCommand.ExecuteAsync(null);
        returned.Clear();
        Assert.Equal(2, f.Timeline.UpcomingCatalystsTotalCount);
        f.Timeline.NextCatalystsPageCommand.Execute(null);
        Assert.Equal(Make(2).Id, f.Timeline.UpcomingCatalysts[0].Note.Id);
        var english = f.Timeline.UpcomingCatalystsPageCount;
        LocalizationManager.Instance.Initialize("ja");
        Assert.True(LocalizationManager.Instance.TryGet("Note_CatalystsPage_Count", out var japaneseFormat));
        Assert.Equal(string.Format(CultureInfo.InvariantCulture, japaneseFormat, 2, 2, 2), f.Timeline.UpcomingCatalystsPageCount);
        Assert.NotEqual(english, f.Timeline.UpcomingCatalystsPageCount);
        output.WriteLine("service collection mutated after return; snapshot N=2 unchanged; en/ja count exact");
    }
    [Fact]
    public async Task RefreshOverlap_NewerMetadataRequestSurvivesOlderDispatcherCallback()
    {
        var messenger = new WeakReferenceMessenger();
        using var f = await Fixture.CreateAsync(messenger: messenger, pageSize: 20);
        var vm = f.Timeline;
        f.Settings.SetUpcomingCatalystsLimit(3);
        await Seed(f, 7);
        vm.NextCatalystsPageCommand.Execute(null);

        // First pending refresh sees deletion of 1; a second committed deletion arrives after its
        // dispatcher callback has passed the outer generation guard, but before sidebar publication.
        await f.Repository.SoftDeleteAsync(Make(1).Id);
        await f.Repository.SoftDeleteAsync(Make(2).Id);
        var readRealCatalysts = f.Query.Catalysts;
        f.Query.Catalysts = (_, _) => Task.FromResult<IReadOnlyList<Note>>(Enumerable.Range(2, 6).Select(i => Make(i)).ToArray());
        var newerRefresh = Task.CompletedTask;
        var overlapReached = false;
        NotifyCollectionChangedEventHandler? requestNewer = null;
        requestNewer = (_, _) =>
        {
            vm.DisplayedNotes.CollectionChanged -= requestNewer;
            overlapReached = true;
            f.Query.Catalysts = readRealCatalysts;
            messenger.Send(new NotesChangedExternallyMessage());
            // Supersede the notification refresh while still inside the older callback. Neither
            // cancelled attempt may acknowledge the pending request; the following refresh must.
            newerRefresh = vm.RefreshAsync(new CancellationToken(canceled: true));
        };
        vm.DisplayedNotes.CollectionChanged += requestNewer;
        await vm.OpenTrashCommand.ExecuteAsync(null);
        await newerRefresh;
        Assert.True(overlapReached);
        var interim = (vm.UpcomingCatalystsOffset, vm.UpcomingCatalystsTotalCount);
        await vm.RefreshAsync();
        Assert.Equal(new[] { 3, 4, 5, 6, 7 }.Select(i => Make(i).Id), ReadAllPages(vm));
        Assert.Equal((3, 7), interim);
        Assert.Equal(0, vm.UpcomingCatalystsOffset);
        output.WriteLine("External metadata rev during older dispatcher: interim offset/N=(3,7), latest IDs=3,4,5,6,7, final offset=0, tolerance=0");
    }

    [Fact]
    public async Task ColdFailure_DoesNotClaimConfirmedZero_ThenEmptySuccessDoes()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = await Fixture.CreateAsync(awaitInitialRefresh: false, configureQuery: q => q.Catalysts = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Array.Empty<Note>();
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var vm = f.Timeline;
        Assert.Equal(LocalizationManager.Instance["Note_CatalystsCalendar_CountUnknown"], vm.CatalystReadStatus);
        f.Query.Catalysts = (_, _) => Task.FromException<IReadOnlyList<Note>>(new IOException("cold synthetic read"));
        var failure = await Assert.ThrowsAsync<IOException>(() => vm.RefreshAsync());
        Assert.Equal("cold synthetic read", failure.Message);
        Assert.Empty(vm.UpcomingCatalysts);
        Assert.Equal(LocalizationManager.Instance["Note_CatalystsCalendar_ReadFailed"], vm.CatalystReadStatus);
        Assert.Equal(string.Empty, vm.UpcomingCatalystsPageCount);
        Assert.False(vm.PreviousCatalystsPageCommand.CanExecute(null));
        Assert.False(vm.NextCatalystsPageCommand.CanExecute(null));

        f.Query.Catalysts = (_, _) => Task.FromResult<IReadOnlyList<Note>>(Array.Empty<Note>());
        await vm.RefreshAsync();
        AssertPage(vm, 0, 0, f.Settings.UpcomingCatalystsLimit);
        Assert.Equal(string.Empty, vm.CatalystReadStatus);
        output.WriteLine("Cold IOException propagated, count absent; accepted empty snapshot displays its localized zero-count resource, tolerance=0");
    }

    [Fact]
    public async Task PageSize_QueuedSettingRetainsOldPageStrideUntilApplied()
    {
        var dispatcher = new PublicationDispatcher();
        using var f = await Fixture.CreateAsync(dispatcher: dispatcher);
        var vm = f.Timeline;
        f.Settings.SetUpcomingCatalystsLimit(3);
        await Seed(f, 7);
        int reads = f.Query.CatalystReads;
        dispatcher.HoldNextStatefulPost = true;
        f.Settings.SetUpcomingCatalystsLimit(2);
        vm.NextCatalystsPageCommand.Execute(null);
        AssertPage(vm, 7, 3, 3);
        dispatcher.ReleaseHeldPost();
        AssertPage(vm, 7, 0, 2);
        vm.NextCatalystsPageCommand.Execute(null);
        AssertPage(vm, 7, 2, 2);
        Assert.Equal(reads, f.Query.CatalystReads);
        output.WriteLine("Pending P3->2 change: old offset/count=(3,3), applied reset=(0,2), new next=(2,2), reads delta=0");
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CalendarMonthDayAndStreamShareOneSnapshotAndOrderedPages(bool useQueryService)
    {
        using var f = await Fixture.CreateAsync(useQueryService: useQueryService);
        f.Settings.SetUpcomingCatalystsPastDaysRetention(-35);
        f.Settings.SetUpcomingCatalystsLimit(2);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var month = new DateOnly(today.Year, today.Month, 1);
        var sameDay = month.AddDays(1);
        var later = sameDay.AddDays(1);
        var nextMonth = month.AddMonths(1);
        await f.Repository.CreateAsync(Make(1, sameDay.ToDateTime(TimeOnly.MinValue)));
        await f.Repository.CreateAsync(Make(2, sameDay.ToDateTime(TimeOnly.MinValue)));
        await f.Repository.CreateAsync(Make(3, sameDay.ToDateTime(TimeOnly.MinValue)) with { CreatedAt = Created.AddHours(1) });
        await f.Repository.CreateAsync(Make(4, later.ToDateTime(TimeOnly.MinValue)));
        await f.Repository.CreateAsync(Make(5, nextMonth.ToDateTime(TimeOnly.MinValue)));
        await f.Timeline.OpenTrashCommand.ExecuteAsync(null);
        var vm = f.Timeline;
        var reads = f.Query.CatalystReads;
        Assert.Equal(5, vm.UpcomingCatalystsTotalCount);
        Assert.False(vm.IsCatalystCalendarOpen);

        vm.IsCatalystCalendarOpen = true;
        Assert.Equal(month, vm.CatalystCalendarMonth);
        Assert.Equal(4, vm.UpcomingCatalystsTotalCount);
        var dateCell = Assert.Single(vm.CatalystCalendarDays, c => c.Date == sameDay);
        Assert.True(dateCell.CanSelect);
        Assert.Equal(3, dateCell.Count);
        Assert.Equal(new[] { Make(3).Id, Make(2).Id, Make(1).Id, Make(4).Id }, ReadAllPages(vm));
        vm.NextCatalystsPageCommand.Execute(null);
        Assert.Equal(2, vm.UpcomingCatalystsOffset);
        vm.SelectCatalystDayCommand.Execute(sameDay);
        Assert.Equal(sameDay, vm.SelectedCatalystDay);
        Assert.Equal(3, vm.UpcomingCatalystsTotalCount);
        Assert.Equal(0, vm.UpcomingCatalystsOffset);
        vm.NextCatalystsPageCommand.Execute(null);
        Assert.Equal(Make(1).Id, Assert.Single(vm.UpcomingCatalysts).Note.Id);
        Assert.False(vm.NextCatalystsPageCommand.CanExecute(null));

        vm.SelectCatalystDayCommand.Execute(sameDay);
        Assert.Null(vm.SelectedCatalystDay);
        Assert.Equal(4, vm.UpcomingCatalystsTotalCount);
        Assert.Equal(0, vm.UpcomingCatalystsOffset);
        vm.SelectCatalystDayCommand.Execute(sameDay);
        vm.ClearCatalystDayCommand.Execute(null);
        Assert.Null(vm.SelectedCatalystDay);

        vm.SelectCatalystDayCommand.Execute(sameDay);
        vm.NextCatalystMonthCommand.Execute(null);
        Assert.Equal(nextMonth, vm.CatalystCalendarMonth);
        Assert.Null(vm.SelectedCatalystDay);
        Assert.Equal(Make(5).Id, Assert.Single(vm.UpcomingCatalysts).Note.Id);
        vm.PreviousCatalystMonthCommand.Execute(null);
        Assert.Equal(month, vm.CatalystCalendarMonth);
        Assert.Equal(4, vm.UpcomingCatalystsTotalCount);
        vm.NextCatalystsPageCommand.Execute(null);
        f.Settings.SetUpcomingCatalystsLimit(3);
        Assert.Equal(0, vm.UpcomingCatalystsOffset);
        Assert.Equal(3, vm.UpcomingCatalysts.Count);
        if (useQueryService)
        {
            f.Query.Page = (_, _) => Task.FromResult(new NotePageResult(
                new[] { Make(9) }, Array.Empty<Note>(), null, false, null, true));
            vm.SearchText = "synthetic-truncation";
            await vm.TriggerImmediateSearchAsync();
            Assert.True(vm.IsSearchTruncated);
            Assert.Equal(4, vm.UpcomingCatalystsTotalCount);
            Assert.Equal(string.Empty, vm.CatalystReadStatus);
        }
        vm.IsCatalystCalendarOpen = false;
        Assert.Equal(5, vm.UpcomingCatalystsTotalCount);
        Assert.Equal(reads, f.Query.CatalystReads);
    }

    [Fact]
    public async Task RetentionChangeClampsMonthRejectsOldDateAndDistinguishesEmptyFromUnavailable()
    {
        using var f = await Fixture.CreateAsync();
        var vm = f.Timeline;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var currentMonth = new DateOnly(today.Year, today.Month, 1);
        var from = currentMonth.AddMonths(1).AddDays(2);
        vm.IsCatalystCalendarOpen = true;
        vm.SelectCatalystDayCommand.Execute(today);

        f.Settings.SetUpcomingCatalystsPastDaysRetention(from.DayNumber - today.DayNumber);
        await vm.RefreshAsync();
        Assert.Equal(new DateOnly(from.Year, from.Month, 1), vm.CatalystCalendarMonth);
        Assert.Null(vm.SelectedCatalystDay);
        Assert.False(vm.PreviousCatalystMonthCommand.CanExecute(null));
        vm.PreviousCatalystMonthCommand.Execute(null);
        Assert.Equal(from.Month, vm.CatalystCalendarMonth!.Value.Month);
        Assert.True(vm.CatalystMonthContainsOutOfRetentionDays);
        var unavailable = Assert.Single(vm.CatalystCalendarDays, c => c.Date == from.AddDays(-1));
        Assert.False(unavailable.CanSelect);
        Assert.Null(unavailable.Count);
        vm.SelectCatalystDayCommand.Execute(unavailable.Date);
        Assert.Null(vm.SelectedCatalystDay);
        var valid = Assert.Single(vm.CatalystCalendarDays, c => c.Date == from);
        Assert.True(valid.CanSelect);
        Assert.Equal(0, valid.Count);
        vm.SelectCatalystDayCommand.Execute(from);
        Assert.Equal(from, vm.SelectedCatalystDay);
        Assert.Equal(LocalizationManager.Instance["Note_CatalystsPage_EmptyCount"], vm.UpcomingCatalystsPageCount);

        string en = unavailable.Description;
        LocalizationManager.Instance.Initialize("ja");
        var localized = Assert.Single(vm.CatalystCalendarDays, c => c.Date == from.AddDays(-1));
        Assert.NotEqual(en, localized.Description);
        Assert.Equal(LocalizationManager.Instance["Note_CatalystsCalendar_OutOfRetention"], localized.Description);
        Assert.Equal(0, vm.UpcomingCatalystsOffset);
        Assert.Equal(from, vm.SelectedCatalystDay);
    }

    [Theory]
    [InlineData(2027, 28)]
    [InlineData(2028, 29)]
    public void MonthEndAndLeapDayAreInclusiveAtTheFrozenCutoff(int year, int end)
    {
        var today = new DateOnly(year, 3, 1);
        var from = today.AddDays(-1);
        var previous = new DateOnly(year, 2, 1);
        var command = new CommunityToolkit.Mvvm.Input.RelayCommand<DateOnly?>(_ => { });
        var cells = NoteTimelineViewModel.CreateCatalystCalendarDays(previous, from,
            [Make(1, from.ToDateTime(TimeOnly.MinValue)), Make(2, from.AddDays(-1).ToDateTime(TimeOnly.MinValue))],
             null, CultureInfo.InvariantCulture, command);
        Assert.Equal(end, cells.Count(c => c.Date.HasValue));
        var day = Assert.Single(cells, c => c.CanSelect);
        Assert.Equal(new DateOnly(year, 2, end), day.Date);
        Assert.Equal(1, day.Count);
        Assert.All(cells.Where(c => c.Date < from), c => Assert.Null(c.Count));
        Assert.Equal(new DateOnly(year, 3, 1), NoteTimelineViewModel.InitialCatalystMonth(today, from));
    }


    [Fact]
    public async Task DisposeClearsLegacyCatalystSnapshotAndCannotBeRepopulatedByDelayedRefresh()
    {
        var dispatcher = new PublicationDispatcher();
        using var f = await Fixture.CreateAsync(dispatcher: dispatcher);
        await Seed(f, 8);
        var vm = f.Timeline;
        Assert.True(vm.HasConfirmedCatalystSnapshot);
        Assert.NotEmpty(vm.UpcomingCatalysts);
        vm.IsCatalystCalendarOpen = true;
        Assert.NotEmpty(vm.CatalystCalendarDays);

        dispatcher.HoldNextPublication = true;
        var refresh = vm.OpenTrashCommand.ExecuteAsync(null);
        await dispatcher.Queued.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Dispose();
        Assert.False(vm.HasConfirmedCatalystSnapshot);
        Assert.Empty(vm.UpcomingCatalysts);
        Assert.Empty(vm.CatalystCalendarDays);
        Assert.Equal(0, vm.UpcomingCatalystsTotalCount);
        Assert.False(vm.HasNextCatalystsPage);
        Assert.False(vm.HasPreviousCatalystsPage);
        dispatcher.Release.SetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.HasConfirmedCatalystSnapshot);
        Assert.Empty(vm.UpcomingCatalysts);
        Assert.Empty(vm.CatalystCalendarDays);
    }

    [Fact]
    public void PagedListSummary_NullUnconfirmed_Zero_AndRange_NeverMixesStates()
    {
        var unknown = PagedListSummary.Create(PagedListReadState.Unknown, 0, 0, 99, false, true);
        Assert.Null(unknown.TotalMatched);
        Assert.Equal(string.Empty, unknown.FormatCountText("{0}-{1} of {2}", "0 of 0"));

        var failed = PagedListSummary.Create(PagedListReadState.Failed, 0, 10, 50, true, false);
        Assert.Null(failed.TotalMatched);
        Assert.Equal(string.Empty, failed.FormatCountText("{0}-{1} of {2}", "0 of 0"));

        var zeroTruncated = PagedListSummary.Create(PagedListReadState.Confirmed, 0, 0, 0, false, isSearchTruncated: true);
        Assert.Equal("0 of 0", zeroTruncated.FormatCountText("{0}-{1} of {2}", "0 of 0"));
        Assert.True(zeroTruncated.IsSearchTruncated);

        var partial = PagedListSummary.Create(PagedListReadState.Confirmed, 0, 50, 200, hasMore: true, isSearchTruncated: true);
        Assert.Equal("1-50 of 200", partial.FormatCountText("{0}-{1} of {2}", "0 of 0"));
    }

    [Fact]
    public async Task TimelineMatchedCount_WithReplies_GuaranteesZeroToTotalInvariantAcrossSafeReveal()
    {
        using var f = await Fixture.CreateAsync();
        f.Settings.SetTimelinePageSize(4);

        for (int i = 1; i <= 4; i++)
        {
            await f.Repository.CreateAsync(new Note(Guid.Parse($"00000000-0000-0000-0000-{i:D12}"), $"root {i}", Created.AddMinutes(i), Created.AddMinutes(i)));
        }

        // Chain replies (root 2 -> reply 1 -> reply 2) at index 2..4 so pageSize=4 lands between reply 1 and reply 2,
        // forcing ComputeSafeRevealCount to expand DisplayedNotes to 5 while TotalMatched remains 4.
        var root2Id = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var reply1 = new Note(Guid.NewGuid(), "reply 1", Created.AddMinutes(10), Created.AddMinutes(10)) { ParentNoteId = root2Id };
        var reply2 = new Note(Guid.NewGuid(), "reply 2", Created.AddMinutes(11), Created.AddMinutes(11)) { ParentNoteId = reply1.Id };
        await f.Repository.CreateAsync(reply1);
        await f.Repository.CreateAsync(reply2);

        await f.Timeline.RefreshAsync();

        Assert.Equal(5, f.Timeline.DisplayedNotes.Count);
        Assert.Equal(4, f.Timeline.TimelineMatchedTotalCount);
        Assert.Equal(3, f.Timeline.TimelineDisplayedMatchedCount);
        Assert.InRange(f.Timeline.TimelineDisplayedMatchedCount, 0, f.Timeline.TimelineMatchedTotalCount!.Value);
        Assert.Equal("1-3 of 4", f.Timeline.TimelinePageCount);

        await f.Timeline.LoadMoreVisibleNotesAsync();
        Assert.Equal(6, f.Timeline.DisplayedNotes.Count);
        Assert.Equal(4, f.Timeline.TimelineDisplayedMatchedCount);
        Assert.Equal("1-4 of 4", f.Timeline.TimelinePageCount);
    }
}
