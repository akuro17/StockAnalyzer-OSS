using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace StockAnalyzer.Avalonia.Views
{
    public partial class ScreenerWindow : Window
    {
        public ScreenerWindow()
        {
            InitializeComponent();
            SubWindowKeys.CloseOnEscape(this);
        }

        /// <summary>Closing the window stops its running scan and releases the view-model's subscriptions (the view-model is created per window).</summary>
        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            (DataContext as IDisposable)?.Dispose();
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
}
