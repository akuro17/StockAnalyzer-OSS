using StockAnalyzer.Core.Models;
using System;

namespace StockAnalyzer.Core.Theme;

/// <summary>
/// Defines the set of colors and styles used in the application.
/// Platform-agnostic (uses IndicatorColor).
/// </summary>
public record ThemeColors
{
    /// <summary>Default warning text color on a dark shell (matches the Dark warning semantic color).</summary>
    public static readonly IndicatorColor DefaultWarningTextDark = IndicatorColor.FromUInt(0xFFFFC107);

    /// <summary>Default warning text color on a light shell (matches the Light warning semantic color, WCAG AA >= 4.5:1 across all light surfaces).</summary>
    public static readonly IndicatorColor DefaultWarningTextLight = IndicatorColor.FromUInt(0xFF8A5A00);

    // Declared before Light and Dark because C# initializes static readonly fields in textual order.
    private static readonly IndicatorColor DefaultShellBackgroundSecondaryDark = IndicatorColor.FromUInt(0xFF181A20);
    private static readonly IndicatorColor DefaultShellBackgroundSecondaryLight = IndicatorColor.FromUInt(0xFFF0F0F0);
    private static readonly IndicatorColor DefaultShellBackgroundTertiaryDark = IndicatorColor.FromUInt(0xFF181A20);
    private static readonly IndicatorColor DefaultShellBackgroundTertiaryLight = IndicatorColor.FromUInt(0xFFF0F0F0);
    private static readonly IndicatorColor DefaultShellBackgroundHoverDark = IndicatorColor.FromUInt(0xFF363A45);
    private static readonly IndicatorColor DefaultShellBackgroundHoverLight = IndicatorColor.FromUInt(0xFFE0E3EB);
    private static readonly IndicatorColor DefaultShellTertiaryTextDark = IndicatorColor.FromUInt(0xFFA0A0A0);
    private static readonly IndicatorColor DefaultShellTertiaryTextLight = IndicatorColor.FromUInt(0xFF5E6771);
    private static readonly IndicatorColor DefaultShellDisabledTextDark = IndicatorColor.FromUInt(0xFF757982);
    private static readonly IndicatorColor DefaultShellDisabledTextLight = IndicatorColor.FromUInt(0xFF808892);
    private static readonly IndicatorColor DefaultShellAccentSecondaryDark = IndicatorColor.FromUInt(0xFF7B9EFF);
    private static readonly IndicatorColor DefaultShellAccentSecondaryLight = IndicatorColor.FromUInt(0xFF005A9E);
    private static readonly IndicatorColor DefaultShellAccentHoverDark = IndicatorColor.FromUInt(0xFF8AA8FF);
    private static readonly IndicatorColor DefaultShellAccentHoverLight = IndicatorColor.FromUInt(0xFF1476B8);
    private static readonly IndicatorColor DefaultShellBorderFocusDark = IndicatorColor.FromUInt(0xFF648CFF);
    private static readonly IndicatorColor DefaultShellBorderFocusLight = IndicatorColor.FromUInt(0xFF007ACC);
    private static readonly IndicatorColor DefaultShellBorderControlDark = IndicatorColor.FromUInt(0xFF737782);
    private static readonly IndicatorColor DefaultShellBorderControlLight = IndicatorColor.FromUInt(0xFF858B92);
    private static readonly IndicatorColor DefaultButtonInactiveBackground = IndicatorColor.FromUInt(0xFF5F5F5F);
    private static readonly IndicatorColor DefaultButtonInactiveHover = IndicatorColor.FromUInt(0xFF707070);
    private static readonly IndicatorColor DefaultShellInfoDark = IndicatorColor.FromUInt(0xFF299AF3);
    private static readonly IndicatorColor DefaultShellInfoLight = IndicatorColor.FromUInt(0xFF0969DA);

    public static readonly ThemeColors Light = new ThemeColors
    {
        ChartBackground = IndicatorColor.FromUInt(0xFFF0F0F0),
        GridLine = IndicatorColor.FromUInt(0xFFE0E3EB),
        AxisText = IndicatorColor.FromUInt(0xFF555555),
        Crosshair = IndicatorColor.FromUInt(0xFF555555),
        CrosshairLineAlpha = IndicatorColor.FromArgb(0xA0, 0x55, 0x55, 0x55),
        CrosshairText = IndicatorColor.FromRgb(0x55, 0x55, 0x55),
        ZeroLine = IndicatorColor.FromUInt(0xFFCCCCCC),
        Bullish = IndicatorColor.FromUInt(0xFF388E3C),
        Bearish = IndicatorColor.FromUInt(0xFFC62828),
        BullishWick = IndicatorColor.FromUInt(0xFF388E3C),
        BearishWick = IndicatorColor.FromUInt(0xFFC62828),
        VolumeUp = IndicatorColor.FromUInt(0xFF388E3C),
        VolumeDown = IndicatorColor.FromUInt(0xFFC62828),
        SemanticPlus = IndicatorColor.FromUInt(0xFF317C35),
        SemanticMinus = IndicatorColor.FromUInt(0xFFC62828),
        SemanticNeutral = IndicatorColor.FromUInt(0xFF1F2328),

        // Shell Colors
        ShellBackground = IndicatorColor.FromUInt(0xFFF0F0F0),
        ShellBackgroundSecondary = DefaultShellBackgroundSecondaryLight,
        ShellBackgroundTertiary = DefaultShellBackgroundTertiaryLight,
        ShellBackgroundHover = DefaultShellBackgroundHoverLight,
        ShellText = IndicatorColor.FromUInt(0xFF1F2328),
        ShellSecondaryText = IndicatorColor.FromUInt(0xFF656D76),
        ShellTertiaryText = DefaultShellTertiaryTextLight,
        ShellDisabledText = DefaultShellDisabledTextLight,
        ShellAccent = IndicatorColor.FromUInt(0xFF0070BC),
        ShellAccentSecondary = DefaultShellAccentSecondaryLight,
        ShellAccentHover = DefaultShellAccentHoverLight,
        ShellBorder = IndicatorColor.FromUInt(0xFFD0D7DE),
        ShellBorderFocus = DefaultShellBorderFocusLight,
        ShellBorderControl = DefaultShellBorderControlLight,
        ShellWarningText = DefaultWarningTextLight,
        ShellInfo = DefaultShellInfoLight,

        // Button Colors
        ButtonBackground = IndicatorColor.FromUInt(0xFF007ACC),
        ButtonText = IndicatorColor.FromUInt(0xFFFFFFFF),
        ButtonHover = IndicatorColor.FromUInt(0xFF177BBF),
        ButtonPressed = IndicatorColor.FromUInt(0xFF005A9E),
        ButtonInactiveBackground = DefaultButtonInactiveBackground,
        ButtonInactiveHover = DefaultButtonInactiveHover,

        // Control Surface Colors
        ControlBackground = IndicatorColor.FromUInt(0xFFF3F4F6),
        ControlBackgroundHover = IndicatorColor.FromUInt(0xFFE5E7EB),
        ControlBackgroundPressed = IndicatorColor.FromUInt(0xFFD1D5DB),

        IsDark = false
    };

    public static readonly ThemeColors Dark = new ThemeColors
    {
        ChartBackground = IndicatorColor.FromUInt(0xFF181A20),
        GridLine = IndicatorColor.FromUInt(0xFF2A2E39),
        AxisText = IndicatorColor.FromUInt(0xFF7F828C),
        Crosshair = IndicatorColor.FromUInt(0xFF758696),
        CrosshairLineAlpha = IndicatorColor.FromArgb(0xA0, 0x75, 0x86, 0x96),
        CrosshairText = IndicatorColor.FromRgb(0x75, 0x86, 0x96),
        ZeroLine = IndicatorColor.FromUInt(0xFF444444),
        Bullish = IndicatorColor.FromUInt(0xFF4CAF50),
        Bearish = IndicatorColor.FromUInt(0xFFF44336),
        BullishWick = IndicatorColor.FromUInt(0xFF4CAF50),
        BearishWick = IndicatorColor.FromUInt(0xFFF44336),
        VolumeUp = IndicatorColor.FromUInt(0xFF4CAF50),
        VolumeDown = IndicatorColor.FromUInt(0xFFF44336),
        SemanticPlus = IndicatorColor.FromUInt(0xFF4CAF50),
        SemanticMinus = IndicatorColor.FromUInt(0xFFF6665B),
        SemanticNeutral = IndicatorColor.FromUInt(0xFFE0E0E0),
        HeaderBackground = IndicatorColor.FromArgb(180, 30, 30, 30),
        VolumeProfileBorder = IndicatorColor.FromArgb(100, 200, 200, 200),
        GeometricLabelText = IndicatorColor.FromArgb(200, 200, 200, 200),

        // Shell Colors
        ShellBackground = IndicatorColor.FromUInt(0xFF181A20),
        ShellBackgroundSecondary = DefaultShellBackgroundSecondaryDark,
        ShellBackgroundTertiary = DefaultShellBackgroundTertiaryDark,
        ShellBackgroundHover = DefaultShellBackgroundHoverDark,
        ShellText = IndicatorColor.FromUInt(0xFFE0E0E0),
        ShellSecondaryText = IndicatorColor.FromUInt(0xFFBAC2CE),
        ShellTertiaryText = DefaultShellTertiaryTextDark,
        ShellDisabledText = DefaultShellDisabledTextDark,
        ShellAccent = IndicatorColor.FromUInt(0xFF698FFF),
        ShellAccentSecondary = DefaultShellAccentSecondaryDark,
        ShellAccentHover = DefaultShellAccentHoverDark,
        ShellBorder = IndicatorColor.FromUInt(0xFF363A45),
        ShellBorderFocus = DefaultShellBorderFocusDark,
        ShellBorderControl = DefaultShellBorderControlDark,
        ShellWarningText = DefaultWarningTextDark,
        ShellInfo = DefaultShellInfoDark,

        // Button Colors
        ButtonBackground = IndicatorColor.FromUInt(0xFF2D64F0),
        ButtonText = IndicatorColor.FromUInt(0xFFF5F5FF),
        ButtonHover = IndicatorColor.FromUInt(0xFF426BD3),
        ButtonPressed = IndicatorColor.FromUInt(0xFF234BC8),
        ButtonInactiveBackground = DefaultButtonInactiveBackground,
        ButtonInactiveHover = DefaultButtonInactiveHover,

        // Control Surface Colors
        ControlBackground = IndicatorColor.FromUInt(0xFF252930),
        ControlBackgroundHover = IndicatorColor.FromUInt(0xFF2D333B),
        ControlBackgroundPressed = IndicatorColor.FromUInt(0xFF1C2128),

        IsDark = true
    };

    public bool IsDark { get; init; } = false;

    // Chart Backgrounds
    public IndicatorColor ChartBackground { get; init; } = IndicatorColor.FromUInt(0xFFF8F9FA);
    public IndicatorColor TrainingPeriodTrain { get; init; } = IndicatorColor.FromUInt(0x2669B58C);
    public IndicatorColor TrainingPeriodValidation { get; init; } = IndicatorColor.FromUInt(0x26E3AF50);
    public IndicatorColor TrainingPeriodOos { get; init; } = IndicatorColor.FromUInt(0x267E8CE0);

    /// <summary>Attention heat overlay (T24): the alpha is the opacity of the most attended bar (planning value); every other bar scales it by w / max(w).</summary>
    public IndicatorColor AttentionHeat { get; init; } = IndicatorColor.FromUInt(0x73B455D6);

    // Grid & Axes
    public IndicatorColor GridLine { get; init; } = IndicatorColor.FromUInt(0xFFE0E3EB);
    public IndicatorColor AxisText { get; init; } = IndicatorColor.FromUInt(0xFF9598A1);
    public IndicatorColor Crosshair { get; init; } = IndicatorColor.FromUInt(0xFF9598A1);
    public IndicatorColor ZeroLine { get; init; } = IndicatorColor.FromUInt(0xFFCCCCCC);

    // Candle/Chart Colors
    public IndicatorColor Bullish { get; init; } = IndicatorColor.FromUInt(0xFF388E3C);
    public IndicatorColor Bearish { get; init; } = IndicatorColor.FromUInt(0xFFC62828);
    public IndicatorColor BullishWick { get; init; } = IndicatorColor.FromUInt(0xFF388E3C);
    public IndicatorColor BearishWick { get; init; } = IndicatorColor.FromUInt(0xFFC62828);
    public IndicatorColor Neutral { get; init; } = new IndicatorColor(255, 128, 128, 128); // Gray

    // Semantic Colors
    public IndicatorColor SemanticPlus { get; init; } = IndicatorColor.FromUInt(0xFF388E3C);
    public IndicatorColor SemanticMinus { get; init; } = IndicatorColor.FromUInt(0xFFC62828);
    public IndicatorColor SemanticNeutral { get; init; } = IndicatorColor.FromUInt(0xFF787B86);

    // Tools
    public IndicatorColor RulerFill { get; init; } = IndicatorColor.FromArgb(30, 0, 0, 255);
    public IndicatorColor RulerStroke { get; init; } = new IndicatorColor(255, 0, 0, 255); // Blue
    public IndicatorColor RulerBackground { get; init; } = IndicatorColor.FromArgb(160, 0, 0, 0);
    public IndicatorColor RulerArea { get; init; } = IndicatorColor.FromArgb(50, 0, 120, 215);
    public IndicatorColor RulerText { get; init; } = new IndicatorColor(255, 255, 255, 255); // White

    public IndicatorColor CrosshairLineAlpha { get; init; } = IndicatorColor.FromArgb(0xA0, 0x08, 0x12, 0x1F);
    public IndicatorColor CrosshairText { get; init; } = IndicatorColor.FromRgb(0x08, 0x12, 0x1F);

    /// <summary>
    /// Creates a new ThemeColors instance with derived crosshair colors based on a base IndicatorColor.
    /// Used to maintain UI-agnostic ViewModels.
    /// </summary>
    public ThemeColors WithDerivedCrosshair(IndicatorColor crosshairBase)
    {
        return this with
        {
            Crosshair = crosshairBase,
            CrosshairLineAlpha = crosshairBase.WithAlpha(0xA0),
            CrosshairText = crosshairBase.WithAlpha(0xFF)
        };
    }

    // Volume Profile
    public IndicatorColor VolumeProfileFill { get; init; } = IndicatorColor.FromArgb(50, 0, 0, 255);
    public IndicatorColor VolumeProfilePOC { get; init; } = IndicatorDefaultConstants.VolumeProfilePocColor; // Red (single definition)
    public IndicatorColor VolumeProfileBorder { get; init; } = IndicatorColor.FromArgb(100, 100, 100, 100);

    // Volume
    public IndicatorColor VolumeUp { get; init; } = IndicatorColor.FromUInt(0xFF388E3C);
    public IndicatorColor VolumeDown { get; init; } = IndicatorColor.FromUInt(0xFFC62828);

    // Header & Info
    public IndicatorColor HeaderBackground { get; init; } = IndicatorColor.FromArgb(180, 255, 255, 255);

    // Shell UI Colors
    public IndicatorColor ShellBackground { get; init; } = IndicatorColor.FromUInt(0xFF181A20);
    public IndicatorColor ShellText { get; init; } = IndicatorColor.FromUInt(0xFFE0E0E0);
    public IndicatorColor ShellSecondaryText { get; init; } = IndicatorColor.FromUInt(0xFFBAC2CE);

    private readonly IndicatorColor? _shellWarningText;
    private readonly IndicatorColor? _shellBackgroundSecondary;
    private readonly IndicatorColor? _shellBackgroundTertiary;
    private readonly IndicatorColor? _shellBackgroundHover;
    private readonly IndicatorColor? _shellTertiaryText;
    private readonly IndicatorColor? _shellDisabledText;
    private readonly IndicatorColor? _shellAccentSecondary;
    private readonly IndicatorColor? _shellAccentHover;
    private readonly IndicatorColor? _shellBorderFocus;
    private readonly IndicatorColor? _shellBorderControl;
    private readonly IndicatorColor? _buttonInactiveBackground;
    private readonly IndicatorColor? _buttonInactiveHover;
    private readonly IndicatorColor? _shellInfo;

    /// <summary>
    /// Text color of warning and caution messages. When no value is stored (a theme file written before this item existed)
    /// the default of the theme's own mode applies, so a stored Light theme never falls back to the Dark amber.
    /// </summary>
    public IndicatorColor ShellWarningText
    {
        get => _shellWarningText ?? (IsDark ? DefaultWarningTextDark : DefaultWarningTextLight);
        init => _shellWarningText = value;
    }

    public IndicatorColor ShellBackgroundSecondary
    {
        get => _shellBackgroundSecondary ?? (IsDark ? DefaultShellBackgroundSecondaryDark : DefaultShellBackgroundSecondaryLight);
        init => _shellBackgroundSecondary = value;
    }

    public IndicatorColor ShellBackgroundTertiary
    {
        get => _shellBackgroundTertiary ?? (IsDark ? DefaultShellBackgroundTertiaryDark : DefaultShellBackgroundTertiaryLight);
        init => _shellBackgroundTertiary = value;
    }

    public IndicatorColor ShellBackgroundHover
    {
        get => _shellBackgroundHover ?? (IsDark ? DefaultShellBackgroundHoverDark : DefaultShellBackgroundHoverLight);
        init => _shellBackgroundHover = value;
    }

    public IndicatorColor ShellTertiaryText
    {
        get => _shellTertiaryText ?? (IsDark ? DefaultShellTertiaryTextDark : DefaultShellTertiaryTextLight);
        init => _shellTertiaryText = value;
    }

    public IndicatorColor ShellDisabledText
    {
        get => _shellDisabledText ?? (IsDark ? DefaultShellDisabledTextDark : DefaultShellDisabledTextLight);
        init => _shellDisabledText = value;
    }

    public IndicatorColor ShellAccentSecondary
    {
        get => _shellAccentSecondary ?? (IsDark ? DefaultShellAccentSecondaryDark : DefaultShellAccentSecondaryLight);
        init => _shellAccentSecondary = value;
    }

    public IndicatorColor ShellAccentHover
    {
        get => _shellAccentHover ?? (IsDark ? DefaultShellAccentHoverDark : DefaultShellAccentHoverLight);
        init => _shellAccentHover = value;
    }

    public IndicatorColor ShellBorderFocus
    {
        get => _shellBorderFocus ?? (IsDark ? DefaultShellBorderFocusDark : DefaultShellBorderFocusLight);
        init => _shellBorderFocus = value;
    }

    public IndicatorColor ShellBorderControl
    {
        get => _shellBorderControl ?? (IsDark ? DefaultShellBorderControlDark : DefaultShellBorderControlLight);
        init => _shellBorderControl = value;
    }

    public IndicatorColor ButtonInactiveBackground
    {
        get => _buttonInactiveBackground ?? DefaultButtonInactiveBackground;
        init => _buttonInactiveBackground = value;
    }

    public IndicatorColor ButtonInactiveHover
    {
        get => _buttonInactiveHover ?? DefaultButtonInactiveHover;
        init => _buttonInactiveHover = value;
    }

    public IndicatorColor ShellInfo
    {
        get => _shellInfo ?? (IsDark ? DefaultShellInfoDark : DefaultShellInfoLight);
        init => _shellInfo = value;
    }

    public IndicatorColor ShellAccent { get; init; } = IndicatorColor.FromUInt(0xFF007ACC);
    public IndicatorColor ShellBorder { get; init; } = IndicatorColor.FromUInt(0xFF363A45);

    // Button Colors
    public IndicatorColor ButtonBackground { get; init; } = IndicatorColor.FromUInt(0xFF007ACC);
    public IndicatorColor ButtonText { get; init; } = IndicatorColor.FromUInt(0xFFFFFFFF);
    public IndicatorColor ButtonHover { get; init; } = IndicatorColor.FromUInt(0xFF1C97EA);
    public IndicatorColor ButtonPressed { get; init; } = IndicatorColor.FromUInt(0xFF005A9E);

    // Control Surface Colors
    public IndicatorColor ControlBackground { get; init; } = IndicatorColor.FromUInt(0xFFF3F4F6);
    public IndicatorColor ControlBackgroundHover { get; init; } = IndicatorColor.FromUInt(0xFFE5E7EB);
    public IndicatorColor ControlBackgroundPressed { get; init; } = IndicatorColor.FromUInt(0xFFD1D5DB);

    // Chart Types
    public IndicatorColor AreaChartFillBase { get; init; } = new IndicatorColor(255, 30, 144, 255); // DodgerBlue
    public IndicatorColor LineChartLine { get; init; } = new IndicatorColor(255, 30, 144, 255); // DodgerBlue
    public IndicatorColor OhlcBullish { get; init; } = IndicatorColor.FromRgb(0x10, 0xB9, 0x81);
    public IndicatorColor OhlcBearish { get; init; } = IndicatorColor.FromRgb(0xEF, 0x44, 0x44);

    // Indicators
    public IndicatorColor IchimokuTenkan { get; init; } = new IndicatorColor(255, 0, 0, 255); // Blue
    public IndicatorColor IchimokuKijun { get; init; } = new IndicatorColor(255, 255, 0, 0); // Red
    public IndicatorColor IchimokuChikou { get; init; } = new IndicatorColor(255, 0, 128, 0); // Green
    public IndicatorColor IchimokuSenkou { get; init; } = new IndicatorColor(255, 255, 165, 0); // Orange

    // Reverse Watch Phases (Default)
    public IndicatorColor RwPhase1 { get; init; } = new IndicatorColor(255, 255, 0, 0); // Red
    public IndicatorColor RwPhase2 { get; init; } = new IndicatorColor(255, 255, 165, 0); // Orange
    public IndicatorColor RwPhase3 { get; init; } = new IndicatorColor(255, 255, 255, 0); // Yellow
    public IndicatorColor RwPhase4 { get; init; } = new IndicatorColor(255, 144, 238, 144); // LightGreen
    public IndicatorColor RwPhase5 { get; init; } = new IndicatorColor(255, 0, 128, 0); // Green
    public IndicatorColor RwPhase6 { get; init; } = new IndicatorColor(255, 0, 255, 255); // Cyan
    public IndicatorColor RwPhase7 { get; init; } = new IndicatorColor(255, 0, 0, 255); // Blue
    public IndicatorColor RwPhase8 { get; init; } = new IndicatorColor(255, 255, 0, 255); // Magenta

    // Reverse Watch XY Chart
    public IndicatorColor RwChartBackground { get; init; } = IndicatorColor.FromRgb(30, 30, 30);
    public IndicatorColor RwGridLine { get; init; } = IndicatorColor.FromRgb(40, 40, 40);
    public IndicatorColor RwAxisLine { get; init; } = IndicatorColor.FromRgb(80, 80, 80);
    public IndicatorColor RwAxisText { get; init; } = IndicatorColor.FromRgb(150, 150, 150);
    public IndicatorColor RwCurvePath { get; init; } = IndicatorColor.FromRgb(100, 100, 100);
    public IndicatorColor RwHoverPoint { get; init; } = new IndicatorColor(255, 255, 0, 0); // Red

    // Geometric Pattern Overlay (Prompt 33-7)
    public IndicatorColor GeometricResistanceLine { get; init; } = IndicatorColor.FromArgb(180, 220, 50, 50);
    public IndicatorColor GeometricSupportLine { get; init; } = IndicatorColor.FromArgb(180, 50, 150, 50);
    public IndicatorColor GeometricFormationFill { get; init; } = IndicatorColor.FromArgb(25, 100, 100, 200);
    public IndicatorColor GeometricLabelText { get; init; } = IndicatorColor.FromArgb(200, 80, 80, 80);

    // Harmonic Patterns (Prompt 33-9)
    public IndicatorColor HarmonicLineColor { get; init; } = new IndicatorColor(255, 0, 0, 255); // Blue
    public IndicatorColor HarmonicFillBull { get; init; } = IndicatorColor.FromArgb(30, 0, 0, 255);
    public IndicatorColor HarmonicFillBear { get; init; } = IndicatorColor.FromArgb(30, 255, 0, 0);
    public IndicatorColor HarmonicPrzBull { get; init; } = IndicatorColor.FromArgb(50, 0, 255, 0);
    public IndicatorColor HarmonicPrzBear { get; init; } = IndicatorColor.FromArgb(50, 255, 0, 0);

    // Cross Markers (Oscillator GC/DC)
    public IndicatorColor CrossMarkerGolden { get; init; } = IndicatorColor.FromArgb(0xE0, 0x10, 0xB9, 0x81);
    public IndicatorColor CrossMarkerDead { get; init; } = IndicatorColor.FromArgb(0xE0, 0xEF, 0x44, 0x44);

    public IndicatorColor GetSemanticColor(SemanticRole role) => role switch
    {
        SemanticRole.Bullish => Bullish,
        SemanticRole.Bearish => Bearish,
        SemanticRole.Neutral => SemanticNeutral,
        SemanticRole.Support => GeometricSupportLine,
        SemanticRole.Resistance => GeometricResistanceLine,
        SemanticRole.EntryLong => CrossMarkerGolden,
        SemanticRole.EntryShort => CrossMarkerDead,
        SemanticRole.Exit => SemanticNeutral,
        SemanticRole.PivotHigh => SemanticMinus,
        SemanticRole.PivotLow => SemanticPlus,
        _ => Neutral, // Fallback
    };
}
