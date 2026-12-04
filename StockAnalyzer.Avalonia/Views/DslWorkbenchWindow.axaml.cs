using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Calculator;

namespace StockAnalyzer.Avalonia.Views;

public partial class DslWorkbenchWindow : Window
{
    private DslWorkbenchViewModel? _subscribedViewModel;

    public DslWorkbenchWindow()
    {
        InitializeComponent();
        SubWindowKeys.CloseOnEscape(this);

        ExpressionsList.AddHandler(PointerPressedEvent, OnExpressionsListPointerPressed, RoutingStrategies.Tunnel);
        ExpressionsList.AddHandler(GotFocusEvent, OnExpressionsListGotFocus, RoutingStrategies.Bubble);

        DataContextChanged += (_, _) =>
        {
            if (_subscribedViewModel is not null)
            {
                _subscribedViewModel.RequestClose -= Close;
            }

            _subscribedViewModel = DataContext as DslWorkbenchViewModel;
            if (_subscribedViewModel is not null)
            {
                _subscribedViewModel.RequestClose += Close;
            }
        };

        Closed += (_, _) =>
        {
            if (_subscribedViewModel is not null)
            {
                _subscribedViewModel.RequestClose -= Close;
                _subscribedViewModel.Dispose();
                _subscribedViewModel = null;
            }
        };
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void BindingSymbolBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not AutoCompleteBox box) return;
        if (e.Key == Key.Enter && _subscribedViewModel is not null)
        {
            SymbolAutoCompleteInputHelper.ApplyTypedSymbol(box.Text, symbol => _subscribedViewModel.ApplyUserBindingSymbol(symbol));
            box.IsDropDownOpen = false;
        }
    }

    private void BindingSymbolBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is AutoCompleteBox box &&
            box.SelectedItem is string selectedSymbol &&
            _subscribedViewModel is not null)
        {
            SymbolAutoCompleteInputHelper.ApplySelectedSymbol(
                selectedSymbol,
                _subscribedViewModel.NewBindingSymbol,
                symbol => _subscribedViewModel.ApplyUserBindingSymbol(symbol));
        }
    }

    private void OnFunctionListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_subscribedViewModel is null)
        {
            return;
        }

        CalculatorFunctionInfo? fn = (e.Source as Control)?.DataContext as CalculatorFunctionInfo
            ?? _subscribedViewModel.SelectedFunction;
        if (fn is not null && _subscribedViewModel.InsertFunctionCommand.CanExecute(fn))
        {
            _subscribedViewModel.InsertFunctionCommand.Execute(fn);
            e.Handled = true;
        }
    }

    private void OnExpressionsListPointerPressed(object? sender, PointerPressedEventArgs e)
        => SelectExpressionRowFromEventSource(e.Source);

    private void OnExpressionsListGotFocus(object? sender, GotFocusEventArgs e)
        => SelectExpressionRowFromEventSource(e.Source);

    private void SelectExpressionRowFromEventSource(object? source)
    {
        if (_subscribedViewModel is null || source is not Control control)
        {
            return;
        }

        if (control is Button || control.FindAncestorOfType<Button>() is not null)
        {
            return;
        }

        DslExpressionRowItem? row = control.DataContext as DslExpressionRowItem
            ?? control.FindAncestorOfType<ListBoxItem>()?.DataContext as DslExpressionRowItem;
        if (row is not null)
        {
            _subscribedViewModel.SelectedExpressionRow = row;
        }
    }
}
