using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels.Notes;
using StockAnalyzer.Avalonia.Views.Notes;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Notes;
using Xunit;
using static StockAnalyzer.Avalonia.Tests.TestHelpers.NoteTimelineTestFixture;

namespace StockAnalyzer.Avalonia.Tests.Views.Notes;

[Collection("LocalizationSharedState")]
public sealed class NoteTimelineView_CatalystAndTimelinePagingTests
{
    private static void Layout()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task CatalystCalendarAndPaging_BindAccuratelyInMountedView()
    {
        using var rendererScope = SkiaHeadlessRenderScope.Enter();
        string originalLocale = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.Initialize("en");
        string folder = Path.Combine(Path.GetTempPath(), "sa_n08_view_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var settings = new FakeNotesSettingsManager();
            settings.SetUpcomingCatalystsLimit(2);
            settings.SetTimelinePageSize(10);
            var (timeline, repo, _) = await CreateTimelineAsync(
                folder,
                notesSettingsManager: settings,
                dispatcherService: new DispatcherService(),
                messenger: new CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger());
            using var lifetime = timeline;

            DateTime baseDay = DateTime.Today.AddDays(1);
            await repo.CreateAsync(new Note(Guid.Parse("00000000-0000-0000-0000-000000000001"), "cat 1", CreatedUtc(1), CreatedUtc(1))
                { CatalystDate = baseDay, RelatedTicker = "AAPL" });
            await repo.CreateAsync(new Note(Guid.Parse("00000000-0000-0000-0000-000000000002"), "cat 2", CreatedUtc(2), CreatedUtc(2))
                { CatalystDate = baseDay, RelatedTicker = "MSFT" });
            await repo.CreateAsync(new Note(Guid.Parse("00000000-0000-0000-0000-000000000003"), "cat 3", CreatedUtc(3), CreatedUtc(3))
                { CatalystDate = baseDay.AddDays(1), RelatedTicker = "NVDA" });
            await repo.CreateAsync(new Note(Guid.Parse("00000000-0000-0000-0000-000000000004"), "cat 4", CreatedUtc(4), CreatedUtc(4))
                { CatalystDate = baseDay.AddMonths(1), RelatedTicker = "GOOG" });
            await timeline.OpenTrashCommand.ExecuteAsync(null);

            var view = new NoteTimelineView { DataContext = timeline };
            var window = new Window { Content = view, Width = 1120, Height = 780 };
            window.Show();
            try
            {
                Layout();
                var catalystsPageCount = view.FindControl<TextBlock>("CatalystsPageCount")!;
                var prevBtn = view.FindControl<Button>("PreviousCatalystsPageButton")!;
                var nextBtn = view.FindControl<Button>("NextCatalystsPageButton")!;
                var calendarToggle = view.FindControl<ToggleButton>("CatalystCalendarToggle")!;
                var timelinePageCount = view.FindControl<TextBlock>("TimelinePageCount")!;

                Assert.True(catalystsPageCount.IsEffectivelyVisible);
                Assert.Equal("1-2 of 4", catalystsPageCount.Text);
                Assert.False(prevBtn.IsEffectivelyEnabled);
                Assert.True(nextBtn.IsEffectivelyEnabled);
                Assert.True(timelinePageCount.IsEffectivelyVisible);
                Assert.Equal("1-4 of 4", timelinePageCount.Text);

                nextBtn.Command!.Execute(null);
                Layout();
                Assert.Equal("3-4 of 4", catalystsPageCount.Text);
                Assert.True(prevBtn.IsEffectivelyEnabled);
                Assert.False(nextBtn.IsEffectivelyEnabled);

                calendarToggle.IsChecked = true;
                Layout();
                DateOnly filterDay = DateOnly.FromDateTime(baseDay);
                timeline.SelectCatalystDayCommand.Execute(filterDay);
                Layout();
                Assert.Equal("1-2 of 2", catalystsPageCount.Text);
                Assert.False(nextBtn.IsEffectivelyEnabled);

                timeline.NextCatalystMonthCommand.Execute(null);
                Layout();
                Assert.Equal(filterDay.Month == 12 ? 1 : filterDay.Month + 1, timeline.CatalystCalendarMonth!.Value.Month);
                timeline.ClearCatalystDayCommand.Execute(null);
                Layout();
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            LocalizationManager.Instance.Initialize(originalLocale);
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task ZeroMatchedWithSearchTruncated_DisplaysEmptyCountSeparatelyFromBanner()
    {
        using var rendererScope = SkiaHeadlessRenderScope.Enter();
        string originalLocale = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.Initialize("en");
        string folder = Path.Combine(Path.GetTempPath(), "sa_n08_zero_trunc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var (timeline, _, _) = await CreateTimelineAsync(
                folder,
                dispatcherService: new DispatcherService(),
                messenger: new CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger());
            using var lifetime = timeline;

            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(folder, NoteDatabaseConnectionManager.DatabaseFileName),
                Pooling = false,
            }.ToString()))
            {
                db.Open();
                using var seed = db.CreateCommand();
                seed.CommandText = """
                    WITH RECURSIVE fixture(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM fixture WHERE i < $count)
                    INSERT INTO Notes(Id, Body, CreatedAt, UpdatedAt, NormalizedBody, CreatedAtUtcTicks, UpdatedAtUtcTicks)
                    SELECT printf('00000000-0000-0000-0000-%012d', i), 'plain note entry',
                        '2026-01-02T00:00:00.0000000Z', '2026-01-02T00:00:00.0000000Z',
                        'plain note entry', 639029088000000000, 639029088000000000
                    FROM fixture;
                    """;
                seed.Parameters.AddWithValue("$count", NoteQueryService.DefaultShortKeywordScanRowLimit + 1);
                seed.ExecuteNonQuery();
            }

            await timeline.RefreshAsync();
            var view = new NoteTimelineView { DataContext = timeline };
            var window = new Window { Content = view, Width = 1120, Height = 780 };
            window.Show();
            try
            {
                Layout();
                timeline.SearchText = "zz";
                await timeline.TriggerImmediateSearchAsync();
                Layout();

                var timelinePageCount = view.FindControl<TextBlock>("TimelinePageCount")!;
                string bannerText = LocalizationManager.Instance["Note_SearchTruncatedBanner"];
                var banner = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == bannerText);

                Assert.Equal(0, timeline.TimelineMatchedTotalCount);
                Assert.Equal(0, timeline.TimelineDisplayedMatchedCount);
                Assert.Equal("0 of 0", timelinePageCount.Text);
                Assert.True(timeline.IsSearchTruncatedVisible);
                Assert.True(banner.IsEffectivelyVisible);
                Assert.DoesNotContain("partial", timelinePageCount.Text, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            LocalizationManager.Instance.Initialize(originalLocale);
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }

    private static DateTime CreatedUtc(int minute) => new(2026, 9, 1, 12, minute, 0, DateTimeKind.Utc);
}
