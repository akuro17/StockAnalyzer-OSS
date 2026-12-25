using Avalonia.Controls;
using Avalonia.Input;
using StockAnalyzer.Avalonia.ViewModels;

namespace StockAnalyzer.Avalonia.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.ClickCount == 2 && CanResize)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }

        BeginMoveDrag(e);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.PrepareExit();
            // Force a final save synchronously to ensure DetachedTabs state is persisted
            vm.ForceSaveOnShutdown();
        }
        base.OnClosing(e);
    }

    private void OnSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.SaveLayoutCommand.Execute(null);
        }
    }

    private void SymbolSearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not AutoCompleteBox box) return;
        if (e.Key == Key.Enter)
        {
            if (DataContext is MainWindowViewModel vm)
            {
                SymbolAutoCompleteInputHelper.ApplyTypedSymbol(box.Text, symbol => vm.SelectedTicker = symbol);
            }
            box.IsDropDownOpen = false;
        }
    }

    private void SymbolSearchBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is AutoCompleteBox box && box.SelectedItem is string selectedSymbol && DataContext is MainWindowViewModel vm)
        {
            // A replay updates the bound chart symbol before AutoCompleteBox confirms its match.
            // Compare against that published symbol so this feedback does not reload ordinary history.
            string? currentSymbol = vm.ChartViewModel.IsApplyingRlReplay || vm.ChartViewModel.HasRlPresentation
                ? vm.ChartViewModel.Symbol : vm.SelectedTicker;
            SymbolAutoCompleteInputHelper.ApplySelectedSymbol(selectedSymbol, currentSymbol, symbol => vm.SelectedTicker = symbol);
        }
    }

    private void ChartCanvasBorder_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, ChartControl) && DataContext is MainWindowViewModel vm)
        {
            vm.ChartViewModel.SetContextMenuAxisTarget(false);
        }
    }
}
