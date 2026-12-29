using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace StockAnalyzer.Avalonia.Views.Notes;

public partial class NoteTrashWindow : Window
{
    public NoteTrashWindow()
    {
        InitializeComponent();
        SubWindowKeys.CloseOnEscape(this);
        Opened += (_, _) => StockAnalyzer.Avalonia.Common.WindowWorkingAreaFit.ClampHeight(this);
#if DEBUG
        this.AttachDevTools();
#endif
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
