using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace StockAnalyzer.Avalonia.Views.Dialogs;

/// <summary>
/// Sub-window presenting non-Windows Python environment setup steps when pre-sync validation fails.
/// </summary>
public partial class PythonSyncGuidanceWindow : Window
{
    public PythonSyncGuidanceWindow()
    {
        InitializeComponent();
        SubWindowKeys.CloseOnEscape(this);
        Opened += (_, _) => Common.WindowWorkingAreaFit.ClampHeight(this);
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        BeginMoveDrag(e);
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
