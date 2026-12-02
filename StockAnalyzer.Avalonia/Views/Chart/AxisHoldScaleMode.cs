using global::Avalonia.Input;

namespace StockAnalyzer.Avalonia.Views.Chart;

/// <summary>
/// Axes scaled by the pointer drag while an <c>Alt + digit</c> hold key is pressed.
/// </summary>
public enum AxisHoldScaleMode
{
    /// <summary>No hold-key scale mode is active.</summary>
    None = 0,

    /// <summary>Time axis only (<c>Alt+1</c>).</summary>
    X = 1,

    /// <summary>Price axis only (<c>Alt+2</c>).</summary>
    Y = 2,

    /// <summary>Time axis and price axis simultaneously (<c>Alt+3</c>).</summary>
    XY = 3
}

/// <summary>
/// Single source of truth mapping keyboard gestures to <see cref="AxisHoldScaleMode"/>.
/// The gesture is the top-row digit with <c>Alt</c> as the only modifier; <c>Alt + NumPad</c> is reserved by Windows
/// for character-code entry and is therefore excluded.
/// </summary>
public static class AxisHoldScaleKeyMap
{
    /// <summary>
    /// Resolves the mode for a key-down gesture. Returns <see cref="AxisHoldScaleMode.None"/> unless
    /// <paramref name="modifiers"/> is exactly <see cref="KeyModifiers.Alt"/> (Ctrl, Shift and Meta absent)
    /// and <paramref name="key"/> is <see cref="Key.D1"/>, <see cref="Key.D2"/> or <see cref="Key.D3"/>.
    /// </summary>
    public static AxisHoldScaleMode Resolve(Key key, KeyModifiers modifiers)
    {
        if (modifiers != KeyModifiers.Alt)
        {
            return AxisHoldScaleMode.None;
        }

        return key switch
        {
            Key.D1 => AxisHoldScaleMode.X,
            Key.D2 => AxisHoldScaleMode.Y,
            Key.D3 => AxisHoldScaleMode.XY,
            _ => AxisHoldScaleMode.None
        };
    }

    /// <summary>True for the physical Alt keys whose release ends the hold-key mode.</summary>
    public static bool IsAltKey(Key key) => key is Key.LeftAlt or Key.RightAlt;

    /// <summary>True when <paramref name="mode"/> scales the time axis.</summary>
    public static bool IncludesX(AxisHoldScaleMode mode) => mode is AxisHoldScaleMode.X or AxisHoldScaleMode.XY;

    /// <summary>True when <paramref name="mode"/> scales the price axis.</summary>
    public static bool IncludesY(AxisHoldScaleMode mode) => mode is AxisHoldScaleMode.Y or AxisHoldScaleMode.XY;
}
