using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Messaging;
using Moq;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.ViewModels.Notes;
using StockAnalyzer.Avalonia.Views.Controls;
using StockAnalyzer.Avalonia.Views.Notes;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Avalonia.Views.Backtest;
using StockAnalyzer.Avalonia.Views.Dialogs;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// Escape closes every sub-window (SA_UI_SUBWINDOW_STANDARD 5.1). A XAML <c>KeyBinding</c> with <c>$parent[Window]</c> cannot reach its window (its
/// command stays null), so the binding is made in code by <see cref="SubWindowKeys"/>; the test checks what the binding runs (a real key press cannot be
/// used headless while a ScrollViewer has AllowAutoHide=False).
/// </summary>
public sealed class SubWindowEscapeTests
{
    // TryHandle runs Avalonia's actual gesture match and command, without pumping a real key
    // through the headless ScrollViewer. The scroll-free Reverse Watch window can use real keys.
    private static void Escape(Window window)
    {
        var binding = Assert.Single(window.KeyBindings, k => k.Gesture.Key == Key.Escape);
        Assert.Equal(KeyModifiers.None, binding.Gesture.KeyModifiers);
        var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = window };
        binding.TryHandle(key);
        Assert.True(key.Handled);
    }

    private static async Task<object?> CheckModal(Window window, Action finish, Action? prepare = null, Action? beforeCancel = null)
    {
        var owner = new Window();
        int closing = 0, closed = 0;
        window.Closing += (_, _) => closing++;
        window.Closed += (_, _) => closed++;
        try
        {
            var root = Assert.IsAssignableFrom<Panel>(window.Content is Border border ? border.Child : window.Content);
            var tip = new HelpTip { Text = "Escape check" };
            root.Children.Add(tip);
            owner.Show();
            var result = window.ShowDialog<object?>(owner);
            prepare?.Invoke();
            for (int i = 0; i < 2; i++)
            {
                tip.HelpFlyout.ShowAt(tip.TriggerButton);
                Assert.True(tip.IsFlyoutOpen);
                if (window is ReverseWatchCurveWindow) window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                else Escape(window);
                Assert.False(tip.IsFlyoutOpen);
                Assert.True(window.IsVisible);
                Assert.False(result.IsCompleted);
                Assert.Equal(0, closing);
                beforeCancel?.Invoke();
            }

            finish();
            Assert.False(window.IsVisible);
            Assert.Equal(1, closing);
            Assert.Equal(1, closed);
            return await result;
        }
        finally { if (window.IsVisible) window.Close(); owner.Close(); }
    }

    [AvaloniaFact]
    public async Task IndicatorEscapeCancelsOnceWithoutApplyingPendingEdits()
    {
        var original = DefaultCoreIndicatorSettings.GetDefault().First(s => s.TypeEnum == IndicatorType.SMA);
        using var vm = new IndicatorPropertiesViewModel(original, new WeakReferenceMessenger(), new SynchronousDispatcherService());
        var window = new IndicatorPropertiesDialog { DataContext = vm };
        int applies = 0, cancels = 0;
        vm.OnApplyCallback = _ => applies++;
        var close = vm.RequestClose!;
        vm.RequestClose = result => { Assert.Equal(false, result); cancels++; close(result); };
        string previous = original.DisplayName;
        vm.EditingSettings.DisplayName = previous + " pending";
        Assert.Equal(false, await CheckModal(window, () => Escape(window), beforeCancel: () => Assert.Equal(0, cancels)));
        Assert.False(vm.DialogResult);
        Assert.Equal(1, cancels);
        Assert.Equal(0, applies);
        Assert.Equal(previous, original.DisplayName);
    }

    [AvaloniaTheory]
    [InlineData(DrawingSettingsResult.None)]
    [InlineData(DrawingSettingsResult.Changed)]
    [InlineData(DrawingSettingsResult.Deleted)]
    public async Task DrawingEscapeAndCommittedResultsUseOneTransaction(DrawingSettingsResult expected)
    {
        using var line = new HorizontalLineObject(default) { Color = Colors.Blue, Thickness = 7 };
        var token = DrawingEditToken.NewToken();
        var coordinator = new Mock<IDrawingEditCoordinator>();
        coordinator.Setup(c => c.BeginEdit(DrawingOperationKind.SettingsApply)).Returns(DrawingBeginResult.Succeeded(token));
        coordinator.Setup(c => c.Commit(token)).Returns(DrawingCommandResult.Success());
        int paints = 0, saves = 0;
        var window = new DrawingSettingsDialog(line, null, _ => saves++, coordinator.Object) { RedrawPreview = () => paints++ };
        void Click(string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var result = await CheckModal(window, () =>
        {
            if (expected == DrawingSettingsResult.None) Escape(window);
            else Click(expected == DrawingSettingsResult.Changed ? "OkButton" : "DeleteButton");
        }, () => Click("ResetButton"), () =>
        {
            Assert.Equal(1, paints);
            coordinator.Verify(c => c.Cancel(token), Times.Never);
            coordinator.Verify(c => c.Commit(token), Times.Never);
        });
        Assert.Equal(expected, result);
        bool committed = expected == DrawingSettingsResult.Changed;
        Assert.Equal(committed ? 1 : 2, paints);
        coordinator.Verify(c => c.Commit(token), committed ? Times.Once() : Times.Never());
        coordinator.Verify(c => c.Cancel(token), committed ? Times.Never() : Times.Once());
        if (!committed) { Assert.Equal(Colors.Blue, line.Color); Assert.Equal(7, line.Thickness); }
        Assert.Equal(0, saves);
    }

    [AvaloniaFact]
    public async Task BulkTagEscapeClearsOnlyOnCancel()
    {
        var tag = new object();
        var window = new BulkTagEditWindow { Tag = tag };
        Assert.Null(await CheckModal(window, () => Escape(window), beforeCancel: () => Assert.Same(tag, window.Tag)));
        Assert.Null(window.Tag);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveSyncConsumesEscapeButNormalCloseStillStopsOnce(bool titleBar)
    {
        var watchlist = new Mock<IWatchlistManager>();
        watchlist.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile>());
        using var tickers = new TickerListViewModel(Mock.Of<IMarketDataProvider>(), Mock.Of<IPythonService>(), new WeakReferenceMessenger(),
            new SynchronousDispatcherService(), watchlist.Object, null!, Mock.Of<IDialogService>(), null!, new MockChartSettingsManager());
        var vm = new MultiSyncProgressViewModel(tickers) { DeleteLatestBarsCount = 4 };
        var model = new SyncItemModel("TEST", "D1");
        var item = new SyncItemViewModel(model);
        vm.AddItem(item);
        model.MarkSyncing();
        item.UpdateFromModel();
        Assert.Equal(1, vm.SyncingCount);
        int stops = 0;
        vm.RequestStopAll += () => stops++;
        var window = new MultiSyncProgressWindow { DataContext = vm };
        Assert.Null(await CheckModal(window, () =>
        {
            Escape(window);
            Escape(window);
            Assert.True(window.IsVisible);
            Assert.Equal(0, stops);
            Assert.Equal(4, vm.DeleteLatestBarsCount);
            if (titleBar) window.Close();
            else
            {
                model.MarkComplete();
                item.UpdateFromModel();
                Assert.Equal(0, vm.SyncingCount);
                Escape(window);
            }
        }));
        Assert.Equal(1, stops);
        Assert.Equal(0, vm.DeleteLatestBarsCount);
    }

    [AvaloniaFact]
    public async Task ColorEscapeReturnsNullInsteadOfTheSelectedColor()
    {
        var window = new ColorPickerDialog(Colors.Orange);
        Assert.Null(await CheckModal(window, () => Escape(window)));
    }

    [AvaloniaFact]
    public async Task FilterEscapeUsesTheExistingCancelResultAndRevertsAnAppliedPreviewOnce()
    {
        var vm = new FilterSettingsViewModel(new FilterSettings { Name = "Original" }, new LocalizationService(),
            new WatchlistColumnRegistryWrapper(), Mock.Of<ITemplateService>());
        var window = new FilterSettingsWindow { DataContext = vm };
        int cancels = 0, saves = 0;
        var previews = new List<string>();
        vm.RequestCancel += (_, _) => cancels++;
        vm.RequestClose += (_, _) => saves++;
        vm.RequestApply += (_, result) => previews.Add(result.Name);
        vm.Name = "Preview";
        vm.ApplyCommand.Execute(null);
        Assert.Null(await CheckModal(window, () => Escape(window), beforeCancel: () => Assert.Equal(0, cancels)));
        Assert.Equal(new[] { "Preview", "Original" }, previews);
        Assert.Equal(1, cancels);
        Assert.Equal(0, saves);
    }

    [AvaloniaFact]
    public async Task ReverseWatchEscapeRoutesARealKeyThroughTheNormalCloseLifecycle()
    {
        var window = new ReverseWatchCurveWindow();
        Assert.Single(window.KeyBindings, k => k.Gesture.Key == Key.Escape);
        Assert.Null(await CheckModal(window, () => window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None)));
    }

    [AvaloniaFact]
    public async Task TrashEscapeLeavesTheSameDeletedNoteInTheRepository()
    {
        var dir = Directory.CreateTempSubdirectory("sa_escape_trash_");
        try
        {
            var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: dir.FullName, pooling: false);
            await new NoteSchemaInitializer(manager).InitializeAsync();
            var repository = new NoteRepository(manager);
            var note = new Note(Guid.NewGuid(), "Retained", DateTime.UnixEpoch, DateTime.UnixEpoch);
            await repository.CreateAsync(note);
            await repository.SoftDeleteAsync(note.Id);
            using var vm = new NoteTrashViewModel(repository, new TickerMetadataNotesCacheSynchronizer(repository, new UserStrategyMetadataRepository()),
                new OrphanedAttachmentScanResultHolder(), new FakeNotesSettingsManager(), new SynchronousDispatcherService(), new WeakReferenceMessenger());
            await vm.RefreshAsync();
            Assert.True(Assert.Single(vm.DeletedNotes).RestoreCommand.CanExecute(null));
            var window = new NoteTrashWindow { DataContext = vm };
            Assert.Null(await CheckModal(window, () => Escape(window)));
            Assert.Equal(note.Id, Assert.Single(await repository.GetAllDeletedAsync()).Id);
        }
        finally { dir.Delete(recursive: true); }
    }


    private static void AssertEscapeCloses(Window window)
    {
        try
        {
            window.Show();
            var escape = Assert.Single(window.KeyBindings, k => k.Gesture.Key == Key.Escape);
            Assert.NotNull(escape.Command);
            escape.Command!.Execute(null);
            Assert.False(window.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact] public void TheBacktestWindowClosesOnEscape() => AssertEscapeCloses(new BacktestWindow());
    [AvaloniaFact] public void TheSettingsWindowClosesOnEscape() => AssertEscapeCloses(new SettingsWindow());
    [AvaloniaFact] public void TheScreenerWindowClosesOnEscapeAndKeepsEnterForTheScan() { var window = new ScreenerWindow(); Assert.Single(window.KeyBindings, k => k.Gesture.Key == Key.Enter); AssertEscapeCloses(window); }
    [AvaloniaFact] public void TheLogViewerClosesOnEscape() => AssertEscapeCloses(new LogViewerView());
    [AvaloniaFact] public void TheRlPlaybackWindowClosesOnEscape() => AssertEscapeCloses(new RlPlaybackWindow());
    [AvaloniaFact] public void ThePredictionModelsWindowClosesOnEscape() => AssertEscapeCloses(new PredictionModelsWindow());
    [AvaloniaFact] public void ThePythonSyncGuidanceWindowClosesOnEscape() => AssertEscapeCloses(new PythonSyncGuidanceWindow());

    [AvaloniaFact]
    public void TheCloseButtonsOfTrainingWizardAndScreenerCloseTheirWindows()
    {
        var wizard = new TrainingWizardWindow();
        try
        {
            wizard.Show();
            var closeButton = global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(wizard)
                .OfType<Button>()
                .Single(b => global::Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "TrainingWizard_Btn_Close");
            Assert.Null(closeButton.Command);
            closeButton.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.False(wizard.IsVisible);
        }
        finally { wizard.Close(); }

        var screener = new ScreenerWindow();
        try
        {
            screener.Show();
            var cancelButton = global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(screener)
                .OfType<Button>()
                .Single(b => global::Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "Screener_Btn_Cancel");
            Assert.Null(cancelButton.Command);
            cancelButton.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.False(screener.IsVisible);
        }
        finally { screener.Close(); }
    }
}
