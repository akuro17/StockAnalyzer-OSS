using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using System.Linq;

namespace StockAnalyzer.Avalonia.Views.Controls;

/// <summary>
/// A round "?" button that opens the explanation of the field next to it (<see cref="Text"/>, passed localized by the host). Click, Enter and Space open it;
/// Escape, a focus change and a click outside close it. In a sub-window the first Escape closes only the flyout (see <see cref="HideOpenFlyout"/>) and a second Escape closes the window as usual. The control has no ToolTip, so the flyout is the only popup.
/// An empty <see cref="Text"/> hides the control.
/// Rule for what moves here: only a sentence that explains a term, a range or a format, whose absence does not change the result of the operation, and that holds
/// no warning, disclaimer or note about an action that cannot be undone. Any other sentence stays visible next to the field.
/// One owner-decided exception (2026-12-09): the reason why a Ticker Dashboard signal set could not be evaluated is shown here, while the set name stays marked
/// with a double line in the warning color (SA_UI_SUBWINDOW_STANDARD, "Help Button (HelpTip)").
/// </summary>
public partial class HelpTip : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<HelpTip, string?>(nameof(Text));

    public HelpTip()
    {
        InitializeComponent();
        UpdateParts();
    }

    /// <summary>The explanation shown in the flyout and read by a screen reader as the help text.</summary>
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    /// <summary>The "?" button (focus target of the control).</summary>
    public Button TriggerButton => Trigger;

    /// <summary>True while the flyout is open.</summary>
    public bool IsFlyoutOpen => HelpFlyout.IsOpen;

    // The flyout and its text are not in the name scope of the control (they are not visual children), so they are read from the button.
    internal FlyoutBase HelpFlyout => Trigger.Flyout!;
    private TextBlock Body => (TextBlock)((Flyout)HelpFlyout).Content!;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            UpdateParts();
        }
    }

    private void UpdateParts()
    {
        if (Trigger is null) return; // before InitializeComponent finished
        Body.Text = Text;
        AutomationProperties.SetHelpText(Trigger, Text);
        bool hasText = !string.IsNullOrWhiteSpace(Text);
        IsVisible = hasText;
        if (!hasText && HelpFlyout.IsOpen) HelpFlyout.Hide();
    }

    /// <summary>
    /// Closes the open flyout of a help button under <paramref name="root"/> and returns true; returns false when none is open. The Escape binding of a sub-window
    /// (SubWindowKeys.CloseOnEscape) runs this first: a key binding of the window runs before the controls below it see the key (and closing the window would close
    /// the flyout with it), so the first Escape must be spent on the flyout there.
    /// </summary>
    internal static bool HideOpenFlyout(Visual root)
    {
        HelpTip? open = root.GetVisualDescendants().OfType<HelpTip>().FirstOrDefault(tip => tip.IsFlyoutOpen);
        if (open is null) return false;
        open.HelpFlyout.Hide();
        return true;
    }
}
