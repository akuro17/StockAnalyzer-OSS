using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using StockAnalyzer.Avalonia.Common;

namespace StockAnalyzer.Avalonia.Views;

/// <summary>
/// Prediction Models (Tools menu): a modeless, ownerless window; <c>DialogService.ShowPredictionModelsWindowAsync</c> keeps one instance. It never closes
/// itself; closing it disposes the view model.
/// </summary>
public partial class PredictionModelsWindow : Window
{
    public PredictionModelsWindow()
    {
        InitializeComponent();
        SubWindowKeys.CloseOnEscape(this);
        Opened += (_, _) => WindowWorkingAreaFit.ClampHeight(this); // the design height 820 does not fit the working area of a 125 percent display
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e) => BeginMoveDrag(e);

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
