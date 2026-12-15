using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;
using Avalonia.Threading;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;

namespace StockAnalyzer.Avalonia.Views;

public partial class TickerListView : UserControl
{
    public TickerListView()
    {
        InitializeComponent();
        var treeView = this.FindControl<TreeView>("TickersTreeView");
        if (treeView != null)
        {
            treeView.AddHandler(PointerPressedEvent, OnTreeViewPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);

            // TreeViewItem has a built-in header double-tap handler (Avalonia.Controls.TreeViewItem.
            // OnHeaderDoubleTapped) that ALSO toggles IsExpanded, subscribed directly on PART_HeaderPresenter.
            // Because Gestures.DoubleTappedEvent only routes via Bubble (no Tunnel), that built-in handler
            // always runs before any handler we attach on an ancestor, so it cannot be pre-empted - only
            // compensated for after the fact. Without this, rapid clicks that Avalonia recognizes as a
            // double-tap get toggled twice (once by our single-press handler below, once by the built-in),
            // cancelling out roughly every other click.
            treeView.AddHandler(Gestures.DoubleTappedEvent, OnTreeViewDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        }

        // AutoCompleteBox.ItemFilter/ItemSelector are delegate-typed CLR properties, not simple
        // Avalonia styled properties - there is no XAML markup for them, so they're wired here, same
        // as Notes' SearchSuggestionBox (NoteTimelineView.axaml.cs).
        if (this.FindControl<AutoCompleteBox>("TickerTagFilterBox") is { } tickerTagFilterBox)
        {
            tickerTagFilterBox.ItemFilter = FilterTickerTagSuggestion;
            tickerTagFilterBox.ItemSelector = SelectTickerTagSuggestionText;
        }

        if (this.FindControl<TreeDataGrid>("MainGrid") is { } mainGrid)
        {
            mainGrid.AddHandler(PointerPressedEvent, OnMainGridPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        }
    }

    // ---- Auto Play (TickerAutoPlay design): the sort the user applied to the grid
    // exists only here (TreeDataGrid rows), so the View hands the ViewModel the current visible order and scrolls
    // the row Auto Play selected into view.
    private TickerListViewModel? _attachedViewModel;
    private Func<IReadOnlyList<WatchlistItemViewModel>?>? _orderProvider;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachAutoPlay();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachAutoPlay();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree())
        {
            DetachAutoPlay();
            AttachAutoPlay();
        }
    }

    private void AttachAutoPlay()
    {
        if (DataContext is not TickerListViewModel vm || ReferenceEquals(_attachedViewModel, vm)) return;

        _attachedViewModel = vm;
        _orderProvider = GetVisibleRowOrder;
        vm.VisibleOrderProvider = _orderProvider;
        vm.AutoPlaySelectionApplied += OnAutoPlaySelectionApplied;
    }

    private void DetachAutoPlay()
    {
        var vm = _attachedViewModel;
        if (vm == null) return;

        // Another view of the same ViewModel may have attached later; only clear what this view installed.
        if (ReferenceEquals(vm.VisibleOrderProvider, _orderProvider)) vm.VisibleOrderProvider = null;
        vm.AutoPlaySelectionApplied -= OnAutoPlaySelectionApplied;
        _attachedViewModel = null;
        _orderProvider = null;
    }

    /// <summary>The row items in the order the grid currently shows them; null when the grid has no rows model
    /// yet or a row is not a ticker row.</summary>
    private IReadOnlyList<WatchlistItemViewModel>? GetVisibleRowOrder()
    {
        var rows = this.FindControl<TreeDataGrid>("MainGrid")?.Rows;
        if (rows == null) return null;

        var result = new List<WatchlistItemViewModel>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Model is not WatchlistItemViewModel item) return null;
            result.Add(item);
        }
        return result;
    }

    private void OnAutoPlaySelectionApplied(object? sender, string symbol)
    {
        // Deferred so layout has consumed the new selection first.
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var grid = this.FindControl<TreeDataGrid>("MainGrid");
                var rows = grid?.Rows;
                if (grid == null || rows == null) return;

                for (var i = 0; i < rows.Count; i++)
                {
                    if (rows[i].Model is WatchlistItemViewModel item && item.Symbol == symbol)
                    {
                        grid.RowsPresenter?.BringIntoView(i);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Auto Play scroll-into-view failed: {ex.Message}");
            }
        });
    }

    // The Text binding is OneWay so an existing filter is restored when the View is recreated.
    // Forward user edits explicitly to keep the live filter synchronized in the other direction.
    private void TickerTagFilterBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is not AutoCompleteBox box) return;
        if (DataContext is TickerListViewModel vm)
        {
            vm.TickerTagFilter.FilterText = box.Text;
        }
    }

    private void TickerTagFilterBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || sender is not AutoCompleteBox box)
        {
            return;
        }

        if (DataContext is TickerListViewModel vm)
        {
            vm.TickerTagFilter.ClearFilterImmediate();
        }

        box.IsDropDownOpen = false;
        box.Text = string.Empty;
        e.Handled = true;
    }

    private static bool FilterTickerTagSuggestion(string? search, object? item) =>
        item is TickerTagFilterSuggestion suggestion &&
        (string.IsNullOrEmpty(search) || suggestion.Value.Contains(search, StringComparison.OrdinalIgnoreCase));

    private static string SelectTickerTagSuggestionText(string? search, object? item) =>
        item is TickerTagFilterSuggestion suggestion ? suggestion.Value : search ?? string.Empty;

    private void OnTreeViewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var treeViewItem = ResolveExpandableTreeViewItem(e.Source as Visual);
        if (treeViewItem != null)
        {
            treeViewItem.IsExpanded = !treeViewItem.IsExpanded;
        }
    }

    private void OnTreeViewDoubleTapped(object? sender, TappedEventArgs e)
    {
        var treeViewItem = ResolveExpandableTreeViewItem(e.Source as Visual);
        if (treeViewItem == null) return;

        // Undo the built-in TreeViewItem.OnHeaderDoubleTapped toggle that already ran for this
        // same gesture (see comment on the AddHandler call in the constructor).
        treeViewItem.IsExpanded = !treeViewItem.IsExpanded;
    }

    // Shared by the single-press toggle and the double-tap compensation handler above: resolves
    // the TreeViewItem under the pointer only when the click landed on its header and it has
    // children to expand/collapse.
    private static TreeViewItem? ResolveExpandableTreeViewItem(Visual? source)
    {
        var treeViewItem = source?.FindAncestorOfType<TreeViewItem>();
        if (treeViewItem == null) return null;

        var header = source?.FindAncestorOfType<ContentPresenter>();
        if (header == null || header.Name != "PART_HeaderPresenter") return null;

        var dataContext = treeViewItem.DataContext as TickerGroupNode;
        if (dataContext == null || dataContext.Children == null || dataContext.Children.Count == 0) return null;

        return treeViewItem;
    }

    private void OnMainGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not TreeDataGrid grid || DataContext is not TickerListViewModel vm) return;
        if (!e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual sourceVisual &&
            (sourceVisual.FindAncestorOfType<CheckBox>(includeSelf: true) != null ||
             sourceVisual.FindAncestorOfType<global::Avalonia.Controls.Primitives.TreeDataGridColumnHeader>(includeSelf: true) != null ||
             sourceVisual.FindAncestorOfType<global::Avalonia.Controls.Primitives.ScrollBar>(includeSelf: true) != null))
        {
            return;
        }

        var row = (e.Source as Visual)?.FindAncestorOfType<global::Avalonia.Controls.Primitives.TreeDataGridRow>(includeSelf: true)
            ?? FindHitTreeDataGridRow(grid, e.GetPosition(grid));
        if (row == null) return;

        var clickedItem = row.DataContext as WatchlistItemViewModel;
        if (clickedItem == null)
        {
            int rowIndex = row.RowIndex;
            var rows = grid.Rows;
            if (rows != null && rowIndex >= 0 && rowIndex < rows.Count)
            {
                clickedItem = rows[rowIndex].Model as WatchlistItemViewModel;
            }
        }

        if (clickedItem != null)
        {
            vm.NotifyUserClickedTickerRow(clickedItem);
        }
    }

    private static global::Avalonia.Controls.Primitives.TreeDataGridRow? FindHitTreeDataGridRow(TreeDataGrid grid, global::Avalonia.Point gridPoint)
    {
        // TreeDataGridRow empty cell space without a background can hit-test as ScrollContentPresenter.
        foreach (var visual in grid.GetVisualDescendants())
        {
            if (visual is global::Avalonia.Controls.Primitives.TreeDataGridRow { IsEffectivelyVisible: true } candidate)
            {
                var origin = candidate.TranslatePoint(default, grid);
                if (origin.HasValue && new Rect(origin.Value, candidate.Bounds.Size).Contains(gridPoint))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
