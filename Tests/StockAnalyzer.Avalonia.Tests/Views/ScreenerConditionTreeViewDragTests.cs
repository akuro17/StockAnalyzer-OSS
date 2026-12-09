using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.ViewModels.Screener;
using StockAnalyzer.Avalonia.Views.Screener;
using StockAnalyzer.Core.Models.Screener;
using Xunit;
using Point = Avalonia.Point;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>The shared condition tree view takes a dropped condition by itself (it does not depend on the window that hosts it).</summary>
public class ScreenerConditionTreeViewDragTests
{
    private static void Render()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void ADropOnARow_MovesTheDraggedConditionThere()
    {
        var tree = new ScreenerConditionTreeViewModel(maxDepth: 4, maxNodes: 8, maxNameLength: 16);
        var first = new ScreenerIndicatorEntry { Label = "first" };
        var second = new ScreenerIndicatorEntry { Label = "second" };
        tree.TryAddLeaf(first);
        tree.TryAddLeaf(second);
        tree.Root.IsExpanded = true;
        var view = new ScreenerConditionTreeView { DataContext = tree };
        var window = new Window { Content = view, Width = 400, Height = 300 };

        try
        {
            window.Show();
            Render();
            Assert.True(DragDrop.GetAllowDrop(view));
            var dragged = (ScreenerConditionLeafViewModel)tree.Root.Children[1];
            Border targetRow = view.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Classes.Contains("ConditionRow") && border.DataContext == tree.Root.Children[0]);
            Point upperHalf = targetRow.TranslatePoint(new Point(targetRow.Bounds.Width / 2, 1), view)!.Value;

#pragma warning disable CS0618 // The view uses the same drag API
            var data = new DataObject();
            data.Set(ScreenerConditionTreeView.ConditionLeafFormat, dragged);
            view.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, view, upperHalf, KeyModifiers.None));
#pragma warning restore CS0618

            Assert.Equal(new[] { second, first }, tree.Root.Children.Cast<ScreenerConditionLeafViewModel>().Select(leaf => leaf.Entry));
        }
        finally
        {
            window.Close();
        }
    }
}
