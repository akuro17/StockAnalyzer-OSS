using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.Views.Notes;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Avalonia.Tests.Views.Notes;

[Collection("LocalizationSharedState")]
public sealed class NoteTimelineView_NarrowPaneTests(ITestOutputHelper output)
{
    private const double FixtureTabWidth = 628; // Headless fixture content width is 604 DIPs with the existing tab chrome.
    // Japanese note, used as an unchanged typography sample either side of the layout change.
    private const string Body = "\u5f53\u65e5\u306e\u6c7a\u7b97\u4e88\u5b9a\u3092\u78ba\u8a8d\u3057\u5e02\u5834\u306e\u52d5\u304d\u3092\u6bd4\u8f03\u3059\u308b\u3002\u682a\u5f0f\u5206\u6790\u306e\u7d50\u679c\u3092\u8a18\u9332\u3059\u308b\u3002";

    private static void Layout()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static SelectableTextBlock BodyOf(NoteTimelineView view) => view.GetVisualDescendants()
        .OfType<SelectableTextBlock>().First(b => b.Name == "BodyTextBlock" && b.IsEffectivelyVisible);

    [AvaloniaFact]
    public async Task AtFixtureRightTabWidthNoteBodyCanFitSuccessiveJapaneseCharacters()
    {
        string root = TestDataIsolationBootstrap.NewTempDirectory("NarrowTimeline");
        string locale = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.Initialize("ja");
        var (timeline, repository, _) = await NoteTimelineTestFixture.CreateTimelineAsync(root);
        using (timeline)
        {
            var now = DateTime.Now;
            await repository.CreateAsync(new Note(Guid.NewGuid(), Body, now, now));
            await timeline.RefreshAsync();
            var view = new NoteTimelineView { DataContext = timeline };
            var host = new TabControl { Width = FixtureTabWidth, ItemsSource = new[] { new TabItem { Header = "Notes", Content = view } } };
            var window = new Window { Width = 1000, Height = 650, Content = host };
            try
            {
                window.Show();
                Layout();
                var body = BodyOf(view);
                int firstLineLength = body.TextLayout.TextLines[0].Length;
                output.WriteLine($"host={host.Bounds.Width}, view={view.Bounds.Width}, body={body.Bounds.Width}, firstLine={firstLineLength}, DPI={window.RenderScaling * 96}, locale=ja, font={body.FontFamily.Name}/{body.FontSize}, sample={Body}");
                Assert.True(firstLineLength >= 2, $"Only {firstLineLength} consecutive sample characters on the first line; body width={body.Bounds.Width}.");
            }
            finally
            {
                window.Close();
                LocalizationManager.Instance.Initialize(locale);
            }
        }
    }

    private void Activate(Window window, Button button)
    {
        output.WriteLine($"Keyboard activation: {button.Name ?? button.Command?.GetType().Name}");
        Assert.True(button.IsEffectivelyVisible, $"Hidden: {button.Name}");
        Assert.True(button.IsEffectivelyEnabled, $"Disabled: {button.Name}");
        Assert.True(button.Focus(NavigationMethod.Tab));
        Assert.Same(button, window.FocusManager!.GetFocusedElement());
        // Route Space through the real focused Avalonia button. Raw headless input pumps render jobs
        // until idle, which the app's style transitions need not reach within its fixed pump count.
        button.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space, Source = button });
        button.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space, Source = button });
        Layout();
    }

    private static void AssertInViewport(Control child, Control viewport)
    {
        Point top = child.TranslatePoint(default, viewport)!.Value;
        const double tolerance = 1d; // independent of layout rounding at the viewport edges
        Assert.True(top.X >= -tolerance && top.Y >= -tolerance
            && top.X + child.Bounds.Width <= viewport.Bounds.Width + tolerance
            && top.Y + child.Bounds.Height <= viewport.Bounds.Height + tolerance,
            $"child={child.Name} origin={top}, bounds={child.Bounds}; viewport={viewport.Bounds}");
    }

    private static double Horizontal(Thickness value) => value.Left + value.Right;

    private static double RequiredRowWidth(params Button[] row)
    {
        var frame = row[0].GetVisualAncestors().OfType<Border>().First();
        double cell = row.Max(button =>
        {
            var face = new Typeface(button.FontFamily, button.FontStyle, button.FontWeight, button.FontStretch);
            var label = new FormattedText(Assert.IsType<string>(button.Content), CultureInfo.CurrentUICulture,
                button.FlowDirection, face, button.FontSize, Brushes.Black);
            return Horizontal(button.Margin) + Math.Max(button.MinWidth,
                label.Width + Horizontal(button.Padding) + Horizontal(button.BorderThickness));
        });
        return row.Length * cell + Horizontal(frame.Margin) + Horizontal(frame.Padding) + Horizontal(frame.BorderThickness);
    }

    [AvaloniaFact]
    public async Task NarrowRightTabPreservesPagingSelectionDraftAndKeyboardAccessAcrossWidthChanges()
    {
        string root = TestDataIsolationBootstrap.NewTempDirectory("NarrowTimelinePaging");
        string locale = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.Initialize("ja");
        var settings = new FakeNotesSettingsManager();
        settings.SetUpcomingCatalystsLimit(2);
        var (timeline, repository, _) = await NoteTimelineTestFixture.CreateTimelineAsync(root, notesSettingsManager: settings);
        using (timeline)
        {
            var now = DateTime.Now;
            for (int i = 1; i <= 4; i++)
                await repository.CreateAsync(new Note(Guid.NewGuid(), Body, now, now) { CatalystDate = DateTime.Today.AddDays(i) });
            // Use the same metadata-refresh entry as the existing CatalystPaginationTests.
            await timeline.OpenTrashCommand.ExecuteAsync(null);
            await timeline.RefreshAsync();

            var view = new NoteTimelineView { DataContext = timeline };
            var host = new TabControl { Width = FixtureTabWidth, ItemsSource = new[] { new TabItem { Header = "Notes", Content = view } } };
            var window = new Window { Width = 1100, Height = 680, Content = host };
            try
            {
                window.Show(); Layout();
                var paneGrid = view.FindControl<Grid>("NotesPaneGrid")!;
                var panelButtons = view.FindControl<Control>("PaneSwitcher")!;
                var search = view.FindControl<ToggleButton>("SearchPaneButton")!;
                var actions = view.FindControl<ToggleButton>("ActionsPaneButton")!;
                var body = view.FindControl<ToggleButton>("BodyPaneButton")!;
                var right = view.FindControl<ScrollViewer>("NotesSearchPane")!;
                var next = view.FindControl<Button>("NextCatalystsPageButton")!;
                var previous = view.FindControl<Button>("PreviousCatalystsPageButton")!;
                var leftSplit = view.FindControl<GridSplitter>("LeftNotesSplitter")!;
                var rightSplit = view.FindControl<GridSplitter>("RightNotesSplitter")!;
                var ids = timeline.UpcomingCatalysts.Select(c => c.Note.Id).ToArray();
                Assert.Equal(2, ids.Length);
                Assert.True(panelButtons.IsEffectivelyVisible);
                Assert.False(leftSplit.IsEffectivelyVisible);
                Assert.False(rightSplit.IsEffectivelyVisible);
                Assert.Equal(0, paneGrid.ColumnDefinitions[1].ActualWidth);
                Assert.Equal(0, paneGrid.ColumnDefinitions[3].ActualWidth);
                Assert.True(body.IsChecked);
                Assert.False(right.IsEffectivelyVisible);

                Activate(window, search);
                Assert.True(search.IsChecked);
                Assert.True(right.IsEffectivelyVisible);
                AssertInViewport(next, right);
                AssertInViewport(previous, right);
                Assert.True(view.FindControl<AutoCompleteBox>("SearchSuggestionBox")!.IsEffectivelyVisible);
                Activate(window, next);
                Assert.True(timeline.UpcomingCatalystsOffset == 2, $"first next: offset={timeline.UpcomingCatalystsOffset}");
                Assert.NotEqual(ids, timeline.UpcomingCatalysts.Select(c => c.Note.Id).ToArray());
                Activate(window, previous);
                Assert.Equal(ids, timeline.UpcomingCatalysts.Select(c => c.Note.Id).ToArray());

                var first = timeline.UpcomingCatalysts[0];
                var detail = view.GetVisualDescendants().OfType<Button>()
                    .First(b => b.IsEffectivelyVisible && ReferenceEquals(b.Command, first.NavigateCommand));
                AssertInViewport(detail, right);
                Activate(window, detail);
                await timeline.DetailThreadLoadTask!;
                Assert.Equal(first.Note.Id, timeline.SelectedDetailItem!.Note.Id);
                Assert.True(body.IsChecked);
                Assert.True(view.FindControl<Panel>("NotesBodyPane")!.IsEffectivelyVisible);
                timeline.BackToListCommand.Execute(null);
                Activate(window, search);
                Activate(window, next); // keep the later page across resize and editing
                Assert.True(timeline.UpcomingCatalystsOffset == 2, $"next after detail: offset={timeline.UpcomingCatalystsOffset}");

                Activate(window, actions);
                Assert.True(actions.IsChecked);
                Assert.False(right.IsEffectivelyVisible);
                timeline.BeginCreateCommand.Execute(null);
                var editing = timeline.EditingNote!;
                // Unsaved Japanese body, retained across the pane and width changes.
                editing.Body = "\u307e\u3060\u4fdd\u5b58\u3057\u3066\u3044\u306a\u3044\u672c\u6587";
                Activate(window, body);
                var editor = view.FindControl<TextBox>("ComposeBodyTextBox")!;
                Assert.Equal(editing.Body, editor.Text);
                Assert.True(editor.IsEffectivelyVisible);

                host.Width = 980;
                Layout();
                Assert.False(panelButtons.IsEffectivelyVisible);
                Assert.True(leftSplit.IsEffectivelyVisible);
                Assert.True(rightSplit.IsEffectivelyVisible);
                var actionsPane = view.FindControl<Grid>("NotesActionsPane")!;
                double actionsMin = Horizontal(actionsPane.Margin) + Math.Max(
                    RequiredRowWidth(view.FindControl<Button>("NewTimelineNoteButton")!),
                    RequiredRowWidth(view.FindControl<Button>("SaveTimelineNoteButton")!, view.FindControl<Button>("CancelTimelineNoteButton")!,
                        view.FindControl<Button>("AttachTimelineNoteButton")!));
                double searchMin = Horizontal(right.Margin) + RequiredRowWidth(previous, next);
                foreach (var (column, measuredMin) in new[] { (paneGrid.ColumnDefinitions[0], actionsMin), (paneGrid.ColumnDefinitions[4], searchMin) })
                {
                    Assert.Equal(new GridLength(250), column.Width);
                    double expectedPixels = Math.Max(250, measuredMin) * window.RenderScaling;
                    output.WriteLine($"Sidebar default={column.Width}, measured minimum={measuredMin}, arranged={column.ActualWidth} DIP.");
                    Assert.InRange(column.ActualWidth * window.RenderScaling, Math.Floor(expectedPixels), Math.Ceiling(expectedPixels));
                }
                Assert.True(editor.IsEffectivelyVisible);
                Assert.Same(editing, timeline.EditingNote);
                Assert.Equal("\u307e\u3060\u4fdd\u5b58\u3057\u3066\u3044\u306a\u3044\u672c\u6587", editor.Text);
                Assert.True(timeline.UpcomingCatalystsOffset == 2, $"after wide: offset={timeline.UpcomingCatalystsOffset}");

                host.Width = FixtureTabWidth;
                Layout();
                Assert.True(panelButtons.IsEffectivelyVisible);
                Assert.False(rightSplit.IsKeyboardFocusWithin);
                Assert.Same(editing, timeline.EditingNote);
                Assert.Equal(2, timeline.UpcomingCatalystsOffset);
                output.WriteLine($"DPI={window.RenderScaling * 96}; Japanese; exact paging IDs and draft preserved across widths.");
            }
            finally
            {
                window.Close();
                LocalizationManager.Instance.Initialize(locale);
            }
        }
    }

    [AvaloniaFact]
    public async Task WideBoundaryFitsMeasuredNoteBodyAndSideControlsAndReactsToFontChangesAtTheSameWidth()
    {
        string root = TestDataIsolationBootstrap.NewTempDirectory("NotesRenderedWidth");
        string locale = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.Initialize("ja");
        var settings = new FakeNotesSettingsManager();
        var (timeline, repository, _) = await NoteTimelineTestFixture.CreateTimelineAsync(root, notesSettingsManager: settings);
        using (timeline)
        {
            var now = DateTime.Now;
            for (int n = 0; n < 14; n++)
                await repository.CreateAsync(new Note(Guid.NewGuid(), Body, now, now));
            await timeline.RefreshAsync();

            var view = new NoteTimelineView { DataContext = timeline };
            var host = new TabControl { Width = 1060, ItemsSource = new[] { new TabItem { Header = "Notes", Content = view } } };
            var window = new Window { Width = 1180, Height = 560, Content = host };
            try
            {
                window.Show(); Layout();
                var switcher = view.FindControl<Control>("PaneSwitcher")!;
                int below = (int)FixtureTabWidth, wide = 1060;
                while (wide - below > 1)
                {
                    int width = (below + wide) / 2;
                    host.Width = width;
                    Layout();
                    if (switcher.IsEffectivelyVisible) below = width;
                    else wide = width;
                }

                host.Width = wide; Layout();
                double wideView = view.Bounds.Width;
                var text = BodyOf(view);
                string sample = LocalizationManager.Instance["Note_ComposeBody_Watermark"][..20];
                var typeface = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
                double sampleWidth = new FormattedText(sample, CultureInfo.CurrentUICulture, text.FlowDirection,
                    typeface, text.FontSize, Brushes.Black).Width;
                double renderedWidth = text.Bounds.Width;
                Assert.False(switcher.IsEffectivelyVisible);
                output.WriteLine($"First wide host={wide}, view={wideView}, rendered={renderedWidth}, sample={sampleWidth}.");
                Assert.True(renderedWidth >= sampleWidth, $"Rendered text width {renderedWidth} does not fit sample width {sampleWidth}.");
                AssertInViewport(view.FindControl<Button>("NewTimelineNoteButton")!, view.FindControl<Grid>("NotesActionsPane")!);
                var search = view.FindControl<ScrollViewer>("NotesSearchPane")!;
                AssertInViewport(view.FindControl<Button>("PreviousCatalystsPageButton")!, search);
                AssertInViewport(view.FindControl<Button>("NextCatalystsPageButton")!, search);

                host.Width = below; Layout();
                Assert.True(switcher.IsEffectivelyVisible);
                Assert.False(view.FindControl<GridSplitter>("LeftNotesSplitter")!.IsEffectivelyVisible);
                Assert.True(BodyOf(view).Bounds.Width >= sampleWidth);
                output.WriteLine($"Wide view={wideView} DIP, body={renderedWidth} DIP, sample width={sampleWidth} DIP; narrow view={view.Bounds.Width} DIP, expanded body={BodyOf(view).Bounds.Width} DIP; scale={window.RenderScaling}.");

                host.Width = wide; Layout();
                Assert.False(switcher.IsEffectivelyVisible);
                settings.SetBodyFontSize(24);
                await timeline.RefreshAsync();
                Layout();
                Assert.Equal(wideView, view.Bounds.Width);
                Assert.Equal(24, BodyOf(view).FontSize);
                var bigger = BodyOf(view);
                double biggerSample = new FormattedText(sample, CultureInfo.CurrentUICulture, bigger.FlowDirection, typeface,
                    bigger.FontSize, Brushes.Black).Width;
                output.WriteLine($"Same viewport {view.Bounds.Width} DIP; font {bigger.FontSize}, sample width {biggerSample} DIP; narrow={switcher.IsEffectivelyVisible}.");
                Assert.Equal(biggerSample > renderedWidth, switcher.IsEffectivelyVisible);
                settings.SetBodyFontSize(16);
                await timeline.RefreshAsync();
                Layout();
                Assert.Equal(wideView, view.Bounds.Width);
                Assert.False(switcher.IsEffectivelyVisible);
            }
            finally
            {
                window.Close();
                LocalizationManager.Instance.Initialize(locale);
            }
        }
    }
}
