using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;

namespace StockAnalyzer.Avalonia.Views.Dialogs;

public partial class ExportChartImageView : Window
{
    private bool _isClosingAfterBatchDrain;
    private bool _isDrainingBatchOnClose;

    public ExportChartImageView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is ExportChartImageDialogViewModel vm)
        {
            vm.RequestClose = result => Close(result);
            _ = vm.InitializeAsync();
        }
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_isClosingAfterBatchDrain && DataContext is ExportChartImageDialogViewModel vm && vm.BatchExport.IsRunning)
        {
            e.Cancel = true;
            if (!_isDrainingBatchOnClose)
            {
                _isDrainingBatchOnClose = true;
                vm.BatchExport.CancelBatch();
                _ = DrainBatchAndCloseAsync(vm);
            }
            return;
        }
        base.OnClosing(e);
    }

    private async Task DrainBatchAndCloseAsync(ExportChartImageDialogViewModel vm)
    {
        try
        {
            await vm.BatchExport.WaitForIdleAsync();
        }
        catch
        {
            // Ignore cancellation/export failures during window shutdown drain.
        }
        finally
        {
            _isClosingAfterBatchDrain = true;
            Close(false);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is IDisposable d)
        {
            d.Dispose();
        }
        base.OnClosed(e);
    }
}
