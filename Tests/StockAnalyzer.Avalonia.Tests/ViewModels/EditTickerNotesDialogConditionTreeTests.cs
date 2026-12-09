using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.ViewModels.Screener;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Avalonia.Views.Screener;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// The draft of a signal set on the Ticker Dashboard is the Screener's AND/OR condition tree: it is saved with its structure, comes back to the draft as it was, and a
/// set that cannot be loaded stays registered.
/// </summary>
[Collection("MessengerSharedState")]
public sealed class EditTickerNotesDialogConditionTreeTests
{
    private static EditTickerNotesDialogViewModel Create() =>
        new($"SIG{Guid.NewGuid():N}"[..10], indicatorFactory: IndicatorFactory.Default);

    private static ScreenerIndicatorEntry Entry(decimal value) => new()
    {
        LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.Price, OutputName = "Close" },
        Operator = ComparisonOperator.GreaterThan,
        TargetMode = RightHandTargetMode.NumericValue,
        RightNumericValue = value,
    };

    private static ScreenerConditionTreeViewModel Draft(EditTickerNotesDialogViewModel vm) => vm.IndicatorRegistrationViewModel.ConditionTree;

    /// <summary>The draft as one line, so that operators, names and order are compared at once.</summary>
    private static string Text(ScreenerConditionNodeViewModel node) => node switch
    {
        ScreenerConditionLeafViewModel leaf => leaf.Entry.RightNumericValue.ToString()!,
        ScreenerConditionGroupViewModel group => $"{group.Operator}{(group.Name is null ? "" : ":" + group.Name)}({string.Join(",", group.Children.Select(Text))})",
        _ => throw new InvalidOperationException(),
    };

    /// <summary>(1 OR 2) AND 3, with the OR group named "either".</summary>
    private static void FillNested(EditTickerNotesDialogViewModel vm)
    {
        ScreenerConditionTreeViewModel tree = Draft(vm);
        Assert.True(tree.TryAddGroup(tree.Root, LogicalOperator.Or, "either"));
        tree.SelectedNode = tree.Root.Children[0];
        vm.IndicatorRegistrationViewModel.RegisteredEntries.Add(Entry(1m));
        vm.IndicatorRegistrationViewModel.RegisteredEntries.Add(Entry(2m));
        tree.SelectedNode = null;
        vm.IndicatorRegistrationViewModel.RegisteredEntries.Add(Entry(3m));
    }

    [Fact]
    public void ANestedDraft_IsSavedWithItsStructure_AndComesBackAsItWas()
    {
        EditTickerNotesDialogViewModel vm = Create();
        FillNested(vm);

        vm.BundleConditionsCommand.Execute(null);

        BundledSignalCondition saved = Assert.Single(vm.BundledConditions);
        Assert.NotNull(saved.Structure);
        Assert.Equal("And()", Text(Draft(vm).Root));
        Assert.Empty(vm.IndicatorRegistrationViewModel.RegisteredEntries);

        vm.EditBundleCommand.Execute(saved);

        Assert.Empty(vm.BundledConditions);
        Assert.Equal("And(Or:either(1,2),3)", Text(Draft(vm).Root));
        Assert.Equal(3, vm.IndicatorRegistrationViewModel.RegisteredEntries.Count);

        vm.BundleConditionsCommand.Execute(null);
        vm.EditBundleCommand.Execute(Assert.Single(vm.BundledConditions));

        Assert.Equal("And(Or:either(1,2),3)", Text(Draft(vm).Root));
    }

    [Fact]
    public void APlainAndDraft_IsSavedWithoutAStructure()
    {
        EditTickerNotesDialogViewModel vm = Create();
        vm.IndicatorRegistrationViewModel.RegisteredEntries.Add(Entry(1m));
        vm.IndicatorRegistrationViewModel.RegisteredEntries.Add(Entry(2m));

        vm.BundleConditionsCommand.Execute(null);

        BundledSignalCondition saved = Assert.Single(vm.BundledConditions);
        Assert.Null(saved.Structure);
        Assert.Equal(2, saved.Conditions.Count);
    }

    [Fact]
    public void ADraftWithoutAnEnabledCondition_SavesNothingAndIsKept()
    {
        EditTickerNotesDialogViewModel vm = Create();
        vm.BundleConditionsCommand.Execute(null);

        ScreenerIndicatorEntry disabled = Entry(1m);
        disabled.IsEnabled = false;
        vm.IndicatorRegistrationViewModel.RegisteredEntries.Add(disabled);
        vm.BundleConditionsCommand.Execute(null);

        Assert.Empty(vm.BundledConditions);
        Assert.Single(Draft(vm).Root.Children);
    }

    [Fact]
    public void DeletingALoadedConditionInTheTree_RemovesItFromTheRegisteredEntries()
    {
        EditTickerNotesDialogViewModel vm = Create();
        FillNested(vm);
        vm.BundleConditionsCommand.Execute(null);
        vm.EditBundleCommand.Execute(vm.BundledConditions[0]);

        Draft(vm).Delete(Draft(vm).Root.Children[1]);

        Assert.Equal("And(Or:either(1,2))", Text(Draft(vm).Root));
        Assert.Equal(new[] { 1m, 2m }, vm.IndicatorRegistrationViewModel.RegisteredEntries.Select(e => Convert.ToDecimal(e.RightNumericValue)));
    }

    [Fact]
    public void ASetThatCannotBeLoaded_StaysRegistered_AndTheDraftIsUntouched()
    {
        EditTickerNotesDialogViewModel vm = Create();
        vm.IndicatorRegistrationViewModel.RegisteredEntries.Add(Entry(9m));
        var unreadable = new BundledSignalCondition("broken", SignalTargetType.Long, new[] { Entry(1m) })
        {
            Structure = new SignalConditionNode { Children = new() },
        };
        var tooLarge = new BundledSignalCondition("large", SignalTargetType.Long,
            Enumerable.Range(0, Draft(vm).MaxNodes).Select(i => Entry(i)));
        vm.BundledConditions.Add(unreadable);
        vm.BundledConditions.Add(tooLarge);

        vm.EditBundleCommand.Execute(unreadable);
        vm.EditBundleCommand.Execute(tooLarge);

        Assert.Equal(new[] { unreadable, tooLarge }, vm.BundledConditions);
        Assert.Equal("And(9)", Text(Draft(vm).Root));
        Assert.Single(vm.IndicatorRegistrationViewModel.RegisteredEntries);
    }

    [Fact]
    public void ChangingTheSymbol_EmptiesTheDraft()
    {
        EditTickerNotesDialogViewModel vm = Create();
        FillNested(vm);

        vm.Symbol = $"SIG{Guid.NewGuid():N}"[..10];

        Assert.Equal("And()", Text(Draft(vm).Root));
        Assert.Empty(vm.IndicatorRegistrationViewModel.RegisteredEntries);
    }

    /// <summary>A refusal must be on screen even when the tab is scrolled past the registration view.</summary>
    [AvaloniaFact]
    public void ARefusal_IsShownAtTheBottomOfTheWindow_WhereverTheSignalsTabIsScrolled()
    {
        var toast = new ToastNotificationService();
        var vm = new EditTickerNotesDialogViewModel($"SIG{Guid.NewGuid():N}"[..10], indicatorFactory: IndicatorFactory.Default, toastService: toast);
        var window = new EditTickerNotesDialog { DataContext = vm, Height = 600 };
        try
        {
            window.Show();
            window.GetVisualDescendants().OfType<TabControl>().First().SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            ScrollViewer tab = window.GetVisualDescendants().OfType<ScreenerConditionTreeView>().Single().FindAncestorOfType<ScrollViewer>()!;
            tab.ScrollToEnd();
            var unreadable = new BundledSignalCondition("broken", SignalTargetType.Long, new[] { Entry(1m) })
            {
                Structure = new SignalConditionNode { Children = new() },
            };
            vm.BundledConditions.Add(unreadable);

            vm.EditBundleCommand.Execute(unreadable);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            string message = Assert.IsType<string>(toast.NotificationMessage);
            TextBlock shown = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == message && text.IsEffectivelyVisible);
            // Inside the visible part of the tab: a message that scrolled away is still "visible" for the control tree, but clipped.
            Assert.True(tab.Offset.Y > 0);
            double top = shown.TranslatePoint(default, tab)!.Value.Y;
            Assert.InRange(top, 0, tab.Bounds.Height - shown.Bounds.Height);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheSignalsTab_ShowsTheDraftTree()
    {
        EditTickerNotesDialogViewModel vm = Create();
        var window = new EditTickerNotesDialog { DataContext = vm, Height = 1200 };
        try
        {
            window.Show();
            window.GetVisualDescendants().OfType<TabControl>().First().SelectedIndex = 1;
            FillNested(vm);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            ScreenerConditionTreeView view = Assert.Single(window.GetVisualDescendants().OfType<ScreenerConditionTreeView>(), v => v.DataContext == Draft(vm));
            var rows = view.GetVisualDescendants().OfType<TreeViewItem>().Select(item => item.DataContext).ToList();
            Assert.Equal(5, rows.Count); // root, the OR group, its two conditions, the third condition
            Assert.True(view.Bounds.Width > 0 && view.Bounds.Height > 0);
        }
        finally
        {
            window.Close();
        }
    }
}
