using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Controls;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services.Screener;
using Xunit;
using Point = Avalonia.Point;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// A signal set that could not be evaluated is marked on the Ticker Dashboard (a double warning-colored line through its name, and the app's "?" in the place of the status) and the "?" tells why.
/// An evaluated set carries none of those marks.
/// </summary>
[Collection("MessengerSharedState")]
public sealed class SignalStatusDisplayTests
{
    private const string UnavailableName = "Set unavailable";
    private const string MetName = "Set met";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>The first set cannot be evaluated (its comparison symbol has no data), the second one is met.</summary>
    private sealed class FixedEvaluator : ISignalBundleEvaluator
    {
        public Task<IReadOnlyList<SignalOutcome>> EvaluateAsync(string symbol, IReadOnlyList<IScreeningCondition> conditions, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SignalOutcome>>(new[]
            {
                SignalOutcome.NotEvaluated(ScreenerUnavailableReason.ComparisonSymbolMissing, "ZZZZ"),
                new SignalOutcome(true)
            });
    }

    private static void Render()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<(EditTickerNotesDialog Window, EditTickerNotesDialogViewModel Vm)> ShowAsync()
    {
        var vm = new EditTickerNotesDialogViewModel($"SIG{Guid.NewGuid():N}"[..10], signalEvaluator: new FixedEvaluator());
        vm.BundledConditions.Add(new BundledSignalCondition(UnavailableName, SignalTargetType.Long, new[] { new ScreenerIndicatorEntry() }));
        vm.BundledConditions.Add(new BundledSignalCondition(MetName, SignalTargetType.Short, new[] { new ScreenerIndicatorEntry() }));
        // Tall enough for the whole Signals tab, so that the sets can be pointed at without scrolling.
        var window = new EditTickerNotesDialog { DataContext = vm, Height = 1200 };
        window.Show();
        vm.EvaluateSignals();
        await vm.PendingEvaluation.WaitAsync(Patience);
        window.GetVisualDescendants().OfType<TabControl>().First().SelectedIndex = 1;
        Render();
        return (window, vm);
    }

    private static TextBlock Shown(Window window, string setName, Func<TextBlock, bool> match) =>
        Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
            text => text.DataContext is BundledSignalCondition bundle && bundle.Name == setName && text.IsEffectivelyVisible && match(text));

    private static IBrush Brush(Window window, string key)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out object? resource));
        return Assert.IsAssignableFrom<IBrush>(resource);
    }

    private static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static HelpTip HelpOf(Window window, string setName) =>
        Assert.Single(window.GetVisualDescendants().OfType<HelpTip>(), tip => tip.DataContext is BundledSignalCondition bundle && bundle.Name == setName);

    [AvaloniaFact]
    public async Task AnUnavailableSet_HasADoubleWarningLineAndAHelpMarkInsteadOfADash_AnEvaluatedOneHasNeither()
    {
        var (window, vm) = await ShowAsync();
        try
        {
            TextBlock struckName = Shown(window, UnavailableName, text => text.Text == UnavailableName);
            TextBlock met = Shown(window, MetName, text => text.Text == "True");
            TextBlock plainName = Shown(window, MetName, text => text.Text == MetName);

            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(),
                text => text.DataContext is BundledSignalCondition && text.Text == "-" && text.IsEffectivelyVisible);
            HelpTip help = HelpOf(window, UnavailableName);
            Assert.True(help.IsEffectivelyVisible);
            Assert.Equal(vm.BundledConditions[0].StatusReason, help.Text);
            Assert.Contains("ZZZZ", help.Text);

            Assert.Equal(2, struckName.TextDecorations!.Count);
            Assert.All(struckName.TextDecorations, line =>
            {
                Assert.Equal(TextDecorationLocation.Strikethrough, line.Location);
                Assert.Equal(ColorOf(Brush(window, "Brush.Semantic.Warning")), ColorOf(line.Stroke));
            });
            Assert.NotEqual(struckName.TextDecorations[0].StrokeOffset, struckName.TextDecorations[1].StrokeOffset);

            Assert.False(HelpOf(window, MetName).IsVisible);
            Assert.Equal(ColorOf(Brush(window, "Brush.Semantic.Success")), ColorOf(met.Foreground));
            Assert.True(plainName.TextDecorations is null || plainName.TextDecorations.Count == 0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheHelpMark_CanBePointedAt_AndPressingItOpensTheReason()
    {
        var (window, _) = await ShowAsync();
        try
        {
            HelpTip help = HelpOf(window, UnavailableName);
            Button button = help.TriggerButton;
            Point center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;

            var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(center));
            Assert.Contains(button, hit.GetSelfAndVisualAncestors());

            // Pressed through the automation interface: simulated mouse input loops the headless dispatcher while a ScrollViewer has AllowAutoHide=False (see HelpTipTests).
            ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(button)).Invoke();
            Render();

            Assert.True(help.IsFlyoutOpen);
        }
        finally
        {
            window.Close();
        }
    }
}
