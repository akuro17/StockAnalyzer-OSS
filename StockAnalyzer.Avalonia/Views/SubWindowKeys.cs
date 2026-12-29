using Avalonia.Controls;
using Avalonia.Input;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Views.Controls;

namespace StockAnalyzer.Avalonia.Views;

/// <summary>
/// Key bindings every sub-window shares (SA_UI_SUBWINDOW_STANDARD 5.1: Escape closes). They are made in code because a XAML KeyBinding written as
/// <c>Command="{Binding $parent[Window].Close}"</c> cannot reach its window and its command stays null, so the key does nothing.
/// With a help button's flyout open, the first Escape closes only that flyout (HelpTip.HideOpenFlyout) and the next one closes the window.
/// </summary>
internal static class SubWindowKeys
{
    public static void BindEscape(Window window, System.Action cancel)
        => window.KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.Escape), Command = new RelayCommand(() => { if (!HelpTip.HideOpenFlyout(window)) cancel(); }) });

    public static void CloseOnEscape(Window window)
        => window.KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.Escape), Command = new RelayCommand(() => { if (!HelpTip.HideOpenFlyout(window)) window.Close(); }) });
}
