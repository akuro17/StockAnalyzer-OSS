using Avalonia;

namespace StockAnalyzer.Avalonia.Common;

/// <summary>Layout tokens of the "?" help button (Views/Controls/HelpTip), in device independent pixels.</summary>
public static class HelpTipUiLayout
{
    /// <summary>Diameter of the visual round badge, the gap between a label and its button, and the border width.</summary>
    public const double Diameter = 16, LabelGap = 4, BorderWidth = 1;

    /// <summary>WCAG 2.2 AA minimum interactive hit-target size in device independent pixels.</summary>
    public const double HitTargetSize = 24;

    /// <summary>The symbol on the button. It is the same in every language, so it is not a localized string.</summary>
    public const string Glyph = "?";

    /// <summary>The widest the help text grows before it wraps.</summary>
    public const double FlyoutMaximumWidth = 320;

    /// <summary>Space between a label and its button.</summary>
    public static Thickness LabelGapMargin { get; } = new(LabelGap, 0, 0, 0);
    public static Thickness ButtonPadding { get; } = new(0);
    public static Thickness ButtonBorder { get; } = new(BorderWidth);
    public static CornerRadius ButtonCorner { get; } = new(Diameter / 2);
}
