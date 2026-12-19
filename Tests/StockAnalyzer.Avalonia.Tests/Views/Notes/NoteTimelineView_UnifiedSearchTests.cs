using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using static StockAnalyzer.Avalonia.Tests.TestHelpers.NoteTimelineTestFixture;
using StockAnalyzer.Avalonia.ViewModels.Notes;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views.Notes;

/// <summary>
/// Real-UI regression coverage for sa_implement Task 3 (unified Ticker/Watchlist/Portfolio/Filter/Tag
/// search box, sa_analysis_report.md §10): mounts the actual NoteTimelineView.axaml so the real
/// AutoCompleteBox - its FilterMode="Custom" binding, the code-behind-wired ItemFilter/ItemSelector,
/// the SearchSuggestionItemTemplate DataTemplate, and the SelectionChanged wiring to
/// NoteTimelineViewModel.SelectSuggestion - are exercised end to end, not just at the ViewModel level.
/// Replaces the old NoteTimelineView_ScopeMenuTests.cs, whose target controls (ScopeMenuButton/
/// ScopeTreeView, the "Tag ▼" ListBox) no longer exist after this task removed them.
///
/// FakeDialogService/FakeWatchlistManager/FakeMarketDataProvider/FakeTickerStateStore, and the
/// NoteTimelineViewModel construction helper itself, live in
/// StockAnalyzer.Avalonia.Tests.TestHelpers.NoteTestDoubles.cs (sa_constraint_check Phase 2: shared
/// across the whole Notes test suite). IDispatcherService uses the project-wide
/// StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService.
/// </summary>
public class NoteTimelineView_UnifiedSearchTests
{
    [AvaloniaFact]
    public async Task NDB06_GroupedHeadlessSearchStatusLayout()
    {
        // Use the same disposable renderer/font scope as the existing NT04 rendered regression.
        // The default headless glyph stub must not enter caches used by a later Skia raster test.
        var locatorType = typeof(AvaloniaLocator);
        var enterScope = locatorType.GetMethod("EnterScope");
        Assert.NotNull(enterScope);
        using var rendererScope = Assert.IsAssignableFrom<IDisposable>(enterScope.Invoke(null, null));
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        var locator = locatorType.GetProperty("CurrentMutable")!.GetValue(null);
        var fontBackendType = typeof(FontManager).Assembly.GetType("Avalonia.Platform.IFontManagerImpl", throwOnError: true)!;
        var fontBackend = locatorType.GetMethod("GetService")!.Invoke(locator, [fontBackendType]);
        var fontManager = Assert.IsType<FontManager>(Activator.CreateInstance(typeof(FontManager), [fontBackend]));
        using var localFonts = fontManager as IDisposable;
        locatorType.GetMethod("BindToSelf")!.MakeGenericMethod(typeof(FontManager)).Invoke(locator, [fontManager]);

        string folder = Path.Combine(Path.GetTempPath(), "sa_ndb06_layout_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var storage = new StockAnalyzer.Core.Common.DataStorageState(new(false,
                StockAnalyzer.Core.Common.DataStorageReadOnlyReason.DataRootNotWritable, folder, null));
            var settings = new FakeNotesSettingsManager();
            settings.SetTimelinePageSize(10); // Render one page; the SQL candidate window still contains 5,000 rows.
            var (timeline, _, _) = await CreateTimelineAsync(folder, dataStorageState: storage, notesSettingsManager: settings,
                dispatcherService: new DispatcherService(),
                messenger: new CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger());
            using var lifetime = timeline;
            using (var fixture = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(folder, NoteDatabaseConnectionManager.DatabaseFileName), Pooling = false
            }.ToString()))
            {
                fixture.Open();
                using var seed = fixture.CreateCommand();
                seed.CommandText = """
                    WITH RECURSIVE fixture(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM fixture WHERE i < $count)
                    INSERT INTO Notes(Id, Body, CreatedAt, UpdatedAt, NormalizedBody, CreatedAtUtcTicks, UpdatedAtUtcTicks)
                    SELECT printf('00000000-0000-0000-0000-%012d',i), 'a b c d e f g h i j',
                        '2026-01-02T00:00:00.0000000Z', '2026-01-02T00:00:00.0000000Z',
                        'a b c d e f g h i j', 639029088000000000, 639029088000000000 FROM fixture;
                    """;
                seed.Parameters.AddWithValue("$count", NoteQueryService.DefaultShortKeywordScanRowLimit + 1);
                Assert.Equal(NoteQueryService.DefaultShortKeywordScanRowLimit + 1, seed.ExecuteNonQuery());
            }
            var view = new StockAnalyzer.Avalonia.Views.Notes.NoteTimelineView { DataContext = timeline };
            var window = new Window { Content = view, Width = 1120, Height = 780 };
            window.Show();
            try
            {
                Layout();
                var omitted = view.FindControl<TextBlock>("NoteSearchTermsOmittedBanner")!;
                var readOnly = view.FindControl<Border>("NotesReadOnlyBanner")!;
                var search = view.FindControl<AutoCompleteBox>("SearchSuggestionBox")!;
                Assert.NotNull(omitted);
                Assert.NotNull(readOnly);
                Assert.NotNull(search);
                // Edit the actual mounted search box after initial binding has settled.
                search.Text = "a b c d e f g h i j k";
                Layout();
                Assert.Equal("a b c d e f g h i j k", timeline.SearchText);
                await timeline.TriggerImmediateSearchAsync();
                Layout();
                Assert.False(timeline.IsStorageWritable);
                Assert.True(timeline.IsSearchTruncatedVisible,
                    $"One extra structural row must truncate: rows={timeline.DisplayedNotes.Count}; query={timeline.FilterCriteria.SearchText}");
                Assert.True(timeline.IsSearchTermsOmittedVisible);
                var stack = Assert.IsType<StackPanel>(omitted.Parent);
                string truncationText = LocalizationManager.Instance["Note_SearchTruncatedBanner"];
                var truncation = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == truncationText);
                Assert.True(omitted.IsEffectivelyVisible, $"Term warning not rendered: visible={omitted.IsVisible}, bounds={omitted.Bounds}");
                Assert.True(truncation.IsEffectivelyVisible, $"Scan warning not rendered: visible={truncation.IsVisible}, bounds={truncation.Bounds}");
                Assert.True(readOnly.IsEffectivelyVisible, $"Read-only banner not rendered: visible={readOnly.IsVisible}, bounds={readOnly.Bounds}");
                Assert.Same(truncation, stack.Children[stack.Children.IndexOf(omitted) - 1]);
                Assert.IsType<ItemsControl>(stack.Children[stack.Children.IndexOf(omitted) + 1]);
                Assert.Equal(TextWrapping.Wrap, omitted.TextWrapping);
                Assert.Equal(truncation.FontSize, omitted.FontSize);
                Assert.Equal(truncation.Foreground, omitted.Foreground);
                Assert.True(readOnly.Bounds.Bottom <= search.Bounds.Top);
                Assert.True(search.Bounds.Bottom <= truncation.Bounds.Top);
                Assert.True(truncation.Bounds.Bottom <= omitted.Bounds.Top);
                var singleLine = new TextBlock
                {
                    FontFamily = omitted.FontFamily, FontSize = omitted.FontSize, Text = omitted.Text,
                };
                singleLine.Measure(Size.Infinity);
                Assert.True(omitted.Bounds.Width > 0 && omitted.Bounds.Width < singleLine.DesiredSize.Width);
                Assert.True(omitted.Bounds.Height > singleLine.DesiredSize.Height);
                var browse = new { Window = window.Bounds, ReadOnly = readOnly.Bounds, Search = search.Bounds,
                    Truncation = truncation.Bounds, Omitted = omitted.Bounds, SingleLine = singleLine.DesiredSize };
                using var frame = new global::Avalonia.Media.Imaging.RenderTargetBitmap(
                    new PixelSize((int)view.Bounds.Width, (int)view.Bounds.Height), new Vector(96, 96));
                frame.Render(view);
                using var frameBytes = new MemoryStream();
                frame.Save(frameBytes);
                byte[] renderedBytes = frameBytes.ToArray();
                using var pixels = SkiaSharp.SKBitmap.Decode(renderedBytes);
                Assert.NotNull(pixels);
                Assert.Equal(new PixelSize(1120, 780), new PixelSize(pixels.Width, pixels.Height));
                Assert.Equal(2, pixels.Pixels.Distinct().Take(2).Count());

                // Mount an already-open composer in read-only storage to verify the existing disabled Save presentation.
                timeline.BeginCreateCommand.Execute(null);
                Assert.NotNull(timeline.EditingNote);
                timeline.EditingNote!.Body = "synthetic draft";
                Layout();
                var save = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                    b => ReferenceEquals(b.Command, timeline.SaveEditCommand));
                Assert.False(save.IsEffectivelyEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(save));
                string tip = Assert.IsType<string>(ToolTip.GetTip(save));
                Assert.NotEmpty(tip);
                Assert.Equal(timeline.EditingNote!.StorageDisabledToolTip, tip);
                Assert.True(readOnly.IsEffectivelyVisible);
                Assert.False(truncation.IsEffectivelyVisible || omitted.IsEffectivelyVisible);
                var saveInfo = new { Bounds = save.Bounds, Enabled = save.IsEffectivelyEnabled, Tip = tip };
                timeline.CancelEditCommand.Execute(null);
                Layout();
                Assert.True(truncation.IsEffectivelyVisible && omitted.IsEffectivelyVisible);
                timeline.SelectedDetailItem = timeline.DisplayedNotes[0];
                Layout();
                Assert.True(readOnly.IsEffectivelyVisible);
                Assert.False(truncation.IsEffectivelyVisible || omitted.IsEffectivelyVisible);
                timeline.SelectedDetailItem = null;
                search.Text = "a b c d e f g h i j";
                Layout();
                Assert.Equal("a b c d e f g h i j", timeline.SearchText);
                await timeline.TriggerImmediateSearchAsync();
                Layout();
                Assert.True(truncation.IsEffectivelyVisible);
                Assert.False(omitted.IsEffectivelyVisible);

                if (Environment.GetEnvironmentVariable("NDB06_EVIDENCE") is { Length: > 0 } evidence)
                {
                    await File.WriteAllBytesAsync(Path.Combine(evidence, "grouped-headless-layout.png"), renderedBytes);
                    await File.WriteAllTextAsync(Path.Combine(evidence, "grouped-headless-layout.json"),
                        JsonSerializer.Serialize(new { Browse = browse, Save = saveInfo,
                            AtTen = new { Truncation = truncation.IsEffectivelyVisible, Omitted = omitted.IsEffectivelyVisible },
                            AtEleven = true, ComposerAndDetailHideSearchWarnings = true }, new JsonSerializerOptions { WriteIndented = true }));
                }
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            // The shared fixture initializer pools its writable connection; release only this fixture.
            using var fixturePool = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(folder, NoteDatabaseConnectionManager.DatabaseFileName),
                Mode = SqliteOpenMode.ReadWriteCreate,
            }.ToString());
            SqliteConnection.ClearPool(fixturePool);
            Directory.Delete(folder, recursive: true);
        }

        static void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static async Task<(NoteTimelineViewModel Timeline, Window Window, StockAnalyzer.Avalonia.Views.Notes.NoteTimelineView View, WatchlistNode WatchlistNode)> MountViewAsync(
        string tempDir, Func<NoteRepository, Task>? seedNotesAsync = null)
    {
        var marketDataProvider = new FakeMarketDataProvider(
            availableTickers: new[] { "7203.T", "9984.T" },
            tickerToTag: new Dictionary<string, string> { ["7203.T"] = "Automotive" });

        var watchlist = new WatchlistProfile(Guid.NewGuid(), "Semiconductor", IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
            new[] { new WatchlistItem("7203.T", DateTimeOffset.UtcNow) });
        var portfolio = new WatchlistProfile(Guid.NewGuid(), "My Portfolio", IndicatorColor.FromRgb(255, 0, 0), isPortfolio: true,
            new[] { new WatchlistItem("9984.T", DateTimeOffset.UtcNow) });
        var tickerStateStore = new FakeTickerStateStore();
        tickerStateStore.Groups.Add(new AllTickersNode("All Tickers"));
        var watchlistNode = new WatchlistNode(watchlist);
        tickerStateStore.Groups.Add(watchlistNode);
        tickerStateStore.Groups.Add(new PortfolioNode(portfolio));
        tickerStateStore.Groups.Add(new FilterNode(new StockAnalyzer.Core.Models.Settings.FilterSettings { Name = "Surging" }));

        var (timeline, noteRepository, _) = await CreateTimelineAsync(
            tempDir,
            watchlistManager: new FakeWatchlistManager(new[] { watchlist, portfolio }),
            marketDataProvider: marketDataProvider,
            tickerStateStore: tickerStateStore);
        await timeline.LoadAvailableFilterOptionsAsync();

        if (seedNotesAsync is not null)
        {
            await seedNotesAsync(noteRepository);
            // Deterministically populate AvailableHashtags/AvailableSearchSuggestions (rebuilt inside
            // RefreshCoreAsync from activeNotes) before mounting, rather than racing the constructor's
            // own fire-and-forget initial RefreshAsync call.
            await timeline.RefreshAsync();
        }

        var view = new StockAnalyzer.Avalonia.Views.Notes.NoteTimelineView { DataContext = timeline };
        var window = new Window { Content = view, Width = 480, Height = 600 };
        window.Show();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();

        return (timeline, window, view, watchlistNode);
    }

    /// <summary>Task A (SAで実装, Note Tab Enhancements) added NoteScopeSuggestionKind.NoTicker as an
    /// always-present sixth suggestion kind (未分類 - notes with no linked ticker), so the box's
    /// ItemsSource now carries six kinds, not five.</summary>
    [AvaloniaFact]
    public async Task SearchSuggestionBox_ItemsSource_ContainsAllSixSuggestionKinds()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_note_unified_search_ui_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        try
        {
            var (_, window, view, _) = await MountViewAsync(tempDir);
            try
            {
                var searchBox = view.FindControl<AutoCompleteBox>("SearchSuggestionBox");
                Assert.NotNull(searchBox);

                var suggestions = Assert.IsAssignableFrom<IEnumerable<NoteScopeSuggestion>>(searchBox!.ItemsSource).ToList();
                var kinds = suggestions.Select(s => s.Kind).ToHashSet();

                Assert.Equal(
                    new HashSet<NoteScopeSuggestionKind>
                    {
                        NoteScopeSuggestionKind.Ticker,
                        NoteScopeSuggestionKind.Watchlist,
                        NoteScopeSuggestionKind.Portfolio,
                        NoteScopeSuggestionKind.Filter,
                        NoteScopeSuggestionKind.Tag,
                        NoteScopeSuggestionKind.NoTicker,
                    },
                    kinds);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (7th round) fix request #2: the unified search box must filter by
    /// prefix only, matching every other AutoCompleteBox in the app (FilterMode="StartsWith") -
    /// typing a substring that appears mid-string ("conductor", from "Semiconductor") must NOT
    /// surface that suggestion, only a genuine prefix ("Semi") may. Invokes the real ItemFilter
    /// delegate wired onto the mounted AutoCompleteBox in code-behind, not a reimplementation.</summary>
    [AvaloniaFact]
    public async Task SearchSuggestionBox_ItemFilter_MatchesPrefixOnly_NotMidStringSubstring()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_note_unified_search_ui_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        try
        {
            var (_, window, view, _) = await MountViewAsync(tempDir);
            try
            {
                var searchBox = view.FindControl<AutoCompleteBox>("SearchSuggestionBox");
                Assert.NotNull(searchBox);
                Assert.NotNull(searchBox!.ItemFilter);

                var suggestions = ((IEnumerable<NoteScopeSuggestion>)searchBox.ItemsSource!).ToList();
                var watchlistSuggestion = suggestions.Single(s => s.Kind == NoteScopeSuggestionKind.Watchlist);
                Assert.Equal("Semiconductor", watchlistSuggestion.DisplayName);

                Assert.False(searchBox.ItemFilter!("conductor", watchlistSuggestion), "mid-string substring must not match");
                Assert.True(searchBox.ItemFilter!("Semi", watchlistSuggestion), "a genuine prefix must still match");
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>Regression coverage for the Flyout-reentrancy crash lesson learned earlier this
    /// feature (sa_step_log_NoteFeature.md): the old scope-menu Flyout crashed when a selection was
    /// applied from inside its own popup's event handler. The unified box no longer manually opens/
    /// closes any popup (AutoCompleteBox owns its own dropdown lifecycle), but this proves selecting
    /// a suggestion via the real SelectedItem-set path (exactly what a user's click drives) still
    /// applies correctly and does not crash the process.</summary>
    [AvaloniaFact]
    public async Task SelectingWatchlistSuggestion_UpdatesSelectedScopeNode_AndDoesNotCrash()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_note_unified_search_ui_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        try
        {
            var (timeline, window, view, watchlistNode) = await MountViewAsync(tempDir);
            try
            {
                var searchBox = view.FindControl<AutoCompleteBox>("SearchSuggestionBox");
                Assert.NotNull(searchBox);

                var suggestions = ((IEnumerable<NoteScopeSuggestion>)searchBox!.ItemsSource!).ToList();
                var watchlistSuggestion = suggestions.Single(s => s.Kind == NoteScopeSuggestionKind.Watchlist);

                searchBox.SelectedItem = watchlistSuggestion;
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                Assert.Same(watchlistNode, timeline.SelectedScopeNode);
                Assert.Equal("Semiconductor", searchBox.Text);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [AvaloniaFact]
    public async Task SelectingTagSuggestion_FiltersTimeline_AndDoesNotCrash()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_note_unified_search_ui_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        try
        {
            var (timeline, window, view, _) = await MountViewAsync(tempDir);
            try
            {
                var searchBox = view.FindControl<AutoCompleteBox>("SearchSuggestionBox");
                Assert.NotNull(searchBox);

                var suggestions = ((IEnumerable<NoteScopeSuggestion>)searchBox!.ItemsSource!).ToList();
                var tagSuggestion = suggestions.Single(s => s.Kind == NoteScopeSuggestionKind.Tag);

                searchBox.SelectedItem = tagSuggestion;
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                Assert.Equal("Automotive", searchBox.Text);
                Assert.NotNull(timeline.FilterCriteria.RegisteredTagTickers);
                Assert.IsType<AllTickersNode>(timeline.SelectedScopeNode);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement Task 2 (Note Hashtag Filtering), real-UI regression: a Hashtag entry
    /// appears in the real mounted AutoCompleteBox's ItemsSource once a Note carrying that hashtag
    /// exists, and selecting it via the real SelectedItem-set path filters the displayed timeline -
    /// same end-to-end proof as SelectingTagSuggestion_FiltersTimeline_AndDoesNotCrash, but for the
    /// Note-body-derived Hashtag dimension instead of the ticker-level registered Tag.</summary>
    [AvaloniaFact]
    public async Task SelectingHashtagSuggestion_FiltersTimeline_AndDoesNotCrash()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_note_unified_search_ui_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        try
        {
            var (timeline, window, view, _) = await MountViewAsync(tempDir, async noteRepository =>
            {
                await noteRepository.CreateAsync(new Note(Guid.NewGuid(), "tagged", DateTime.Now, DateTime.Now)
                {
                    Hashtags = ImmutableArray.Create("earnings"),
                });
                await noteRepository.CreateAsync(new Note(Guid.NewGuid(), "untagged", DateTime.Now, DateTime.Now));
            });
            try
            {
                var searchBox = view.FindControl<AutoCompleteBox>("SearchSuggestionBox");
                Assert.NotNull(searchBox);

                var suggestions = ((IEnumerable<NoteScopeSuggestion>)searchBox!.ItemsSource!).ToList();
                var hashtagSuggestion = suggestions.Single(s => s.Kind == NoteScopeSuggestionKind.Hashtag);
                Assert.Equal("#earnings", hashtagSuggestion.DisplayName);

                searchBox.SelectedItem = hashtagSuggestion;
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                Assert.Equal("#earnings", searchBox.Text);
                Assert.Equal("earnings", timeline.FilterCriteria.SelectedHashtag);
                Assert.IsType<AllTickersNode>(timeline.SelectedScopeNode);

                await timeline.RefreshAsync();
                Assert.Single(timeline.DisplayedNotes);
                Assert.Equal("tagged", timeline.DisplayedNotes[0].Note.Body);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (5th round) fix request #6, real-UI regression: manually clearing the
    /// real AutoCompleteBox's Text (exactly what a user deleting all typed characters does) must
    /// fire the code-behind's TextChanged handler and actually reset the active Watchlist filter -
    /// proving the wiring in NoteTimelineView.axaml.cs, not just the ViewModel-level
    /// ClearActiveSuggestionFilter method in isolation.</summary>
    [AvaloniaFact]
    public async Task ClearingSearchSuggestionBoxTextByHand_ResetsActiveWatchlistFilter()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_note_unified_search_ui_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        try
        {
            var (timeline, window, view, watchlistNode) = await MountViewAsync(tempDir);
            try
            {
                var searchBox = view.FindControl<AutoCompleteBox>("SearchSuggestionBox");
                Assert.NotNull(searchBox);

                var suggestions = ((IEnumerable<NoteScopeSuggestion>)searchBox!.ItemsSource!).ToList();
                var watchlistSuggestion = suggestions.Single(s => s.Kind == NoteScopeSuggestionKind.Watchlist);
                searchBox.SelectedItem = watchlistSuggestion;
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                Assert.Same(watchlistNode, timeline.SelectedScopeNode);

                // Act: simulate the user deleting all typed characters, exactly as backspacing to
                // empty would - this is what used to leave the old filter silently stuck active.
                searchBox.Text = string.Empty;
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                Assert.IsType<AllTickersNode>(timeline.SelectedScopeNode);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [AvaloniaFact]
    public async Task SearchBarRow_HeightRemainsConstant_WhenDetailItemOpenedAndClosed()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_note_search_row_height_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        try
        {
            var note = new Note(Guid.NewGuid(), "Test Note", DateTime.UtcNow, DateTime.UtcNow);
            var (timeline, window, view, _) = await MountViewAsync(tempDir, async repo => await repo.CreateAsync(note));
            try
            {
                await timeline.RefreshAsync();
                Assert.NotEmpty(timeline.DisplayedNotes);

                var searchBox = view.FindControl<AutoCompleteBox>("SearchSuggestionBox");
                Assert.NotNull(searchBox);

                // Parent container of SearchSuggestionBox is the search bar stack panel
                var searchBarContainer = (StackPanel)searchBox!.Parent!;
                Assert.NotNull(searchBarContainer);

                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                double normalHeight = searchBarContainer.Bounds.Height;
                Assert.True(normalHeight > 0, "SearchBar container should have measured a non-zero height");

                // Navigate to detail view (simulate clicking card timestamp to open individual note)
                timeline.DisplayedNotes[0].OpenDetailCommand.Execute(null);

                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                Assert.NotNull(timeline.SelectedDetailItem);
                double detailHeight = searchBarContainer.Bounds.Height;
                Assert.Equal(normalHeight, detailHeight);

                // Navigate back via BackToListCommand
                timeline.BackToListCommand.Execute(null);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();

                Assert.Null(timeline.SelectedDetailItem);
                double returnedHeight = searchBarContainer.Bounds.Height;
                Assert.Equal(normalHeight, returnedHeight);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_improve: Verifies that the Search & Filter card has only ONE input box (AutoCompleteBox)
    /// without any secondary TextBox, and typing free-text in it updates SearchText directly.</summary>
    [AvaloniaFact]
    public async Task SingleInputContainer_ContainsOnlyOneInputBox_AndDrivesFreeTextSearch()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_note_single_input_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        try
        {
            var (timeline, window, view, _) = await MountViewAsync(tempDir);
            try
            {
                var searchBox = view.FindControl<AutoCompleteBox>("SearchSuggestionBox");
                Assert.NotNull(searchBox);

                var searchBarContainer = (StackPanel)searchBox!.Parent!;
                Assert.NotNull(searchBarContainer);

                // Assert there is only one AutoCompleteBox and NO secondary TextBox in the container
                Assert.Single(searchBarContainer.Children.OfType<AutoCompleteBox>());
                Assert.Empty(searchBarContainer.Children.OfType<TextBox>());

                // Assert typing free-text drives SearchText
                searchBox.Text = "revenue growth";
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("revenue growth", timeline.SearchText);

                // Assert clearing box resets SearchText
                searchBox.Text = string.Empty;
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(string.Empty, timeline.SearchText);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }
}

