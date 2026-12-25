using System;
using System.Linq;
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
