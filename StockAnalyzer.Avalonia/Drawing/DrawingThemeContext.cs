using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Avalonia.Services.Drawing;
using SkiaSharp;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Live-updating theme/font values for the handful of IChartObject drawing tools whose text
/// labels need to stay readable across theme changes (e.g. LongShortPositionObject,
/// TargetPriceProjectionObject). IChartObject implementers are plain POCOs with no DI and no
/// access to IThemeManager/IFontSettingsManager (Render(SKCanvas, ICoordinateTransform) carries
/// neither); changing that shared interface to thread settings through would touch every one of
/// the ~44 drawing-tool classes for the benefit of just two. This static context is initialized
/// once at app startup and kept in sync via PropertyChanged subscriptions, so drawing objects can
/// read a cheap, always-current value at render time without any per-object wiring.
/// </summary>
public static class DrawingThemeContext
{
    public static SKColor TextColor { get; private set; } = SKColors.Black;
    public static SKColor ChartBackground { get; private set; } = SKColors.White;
    public static bool IsDark { get; private set; }
    public static float FontSize { get; private set; } = (float)StockAnalyzer.Avalonia.Services.FontDefaults.Detail;
    public static float DetailFontSize => FontSize;
    public static float HelperFontSize { get; private set; } = (float)StockAnalyzer.Avalonia.Services.FontDefaults.Helper;
    public static float BaseFontSize { get; private set; } = (float)StockAnalyzer.Avalonia.Services.FontDefaults.Base;

    // Settings > Theme > "Main Text" / "App Background", used as the default (non-live-rebinding)
    // color for chart-object text paints and background boxes, following the same "captured at
    // construction time" pattern as DefaultColor/DefaultStrokeThickness below.
    public static SKColor MainTextSkColor { get; private set; } = SKColors.Black;
    public static global::Avalonia.Media.Color MainTextColor { get; private set; } = global::Avalonia.Media.Colors.Black;
    public static global::Avalonia.Media.Color AppBackgroundColor { get; private set; } = global::Avalonia.Media.Colors.White;

    // Drawing Tool Settings
    public static SKColor DefaultSkColor { get; private set; } = SKColor.Parse(StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultDrawingColor);
    public static global::Avalonia.Media.Color DefaultColor { get; private set; } = global::Avalonia.Media.Color.Parse(StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultDrawingColor);
    public static SKColor HandleColor { get; private set; } = SKColor.Parse(StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultDrawingHandleColor);
    public static global::Avalonia.Media.Color HandleAvaloniaColor { get; private set; } = global::Avalonia.Media.Color.Parse(StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultDrawingHandleColor);
    public static SKColor AnchorPointColor { get; private set; } = SKColor.Parse(StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultAnchorPointColor);
    public static global::Avalonia.Media.Color AnchorPointAvaloniaColor { get; private set; } = global::Avalonia.Media.Color.Parse(StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultAnchorPointColor);
    public static float DrawingFontSize { get; private set; } = StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultDrawingFontSize;
    public static float DrawingIconFontSize { get; private set; } = StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultDrawingIconFontSize;
    private static SKTypeface? _defaultTextTypeface;
    public static SKTypeface DefaultTextTypeface => _defaultTextTypeface ??= (SKFontManager.Default.MatchCharacter('あ') ?? SKTypeface.Default);
    public static double DefaultStrokeThickness { get; private set; } = 1.0;
    public static double DefaultHighlighterThickness { get; private set; } = 12.0;

    /// <summary>
    /// SSoT tolerance threshold for screen coordinate geometry calculations (1/20th of a physical screen pixel).
    /// Protects against single-precision float rounding noise and IEEE 754 1 ULP limitations on 4K/8K displays.
    /// </summary>
    public const float ScreenGeometryEpsilon = 0.05f;

    /// <summary>
    /// Squared screen geometry tolerance threshold (0.05^2 = 0.0025f) for zero-allocation distance-squared comparisons.
    /// </summary>
    public const float ScreenGeometryEpsilonSquared = 0.0025f;
    public static bool SmartGuidesEnabled { get; private set; } = StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultSmartGuidesEnabled;
    public static double SmartGuideSnapDistance { get; private set; } = StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultSmartGuideSnapDistance;
    public static int ControlPointHideTimeoutMs { get; private set; } = StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultControlPointHideTimeoutSeconds * 1000;
    public static StockAnalyzer.Core.Models.DrawingToolContinuationMode DrawingToolContinuationMode { get; private set; } = StockAnalyzer.Core.Models.DrawingToolContinuationMode.ReturnToPointer;
    public static StockAnalyzer.Core.Models.DrawingLinkMode DrawingLinkMode { get; private set; } = StockAnalyzer.Core.Models.DrawingLinkMode.SnapToParentAnchorPoint;
    private static readonly object IconServiceLock = new();
    private static readonly List<WeakReference<IconObject>> PendingIcons = new();
    private static IIconDrawingService? _iconDrawingService;

    public static IIconDrawingService? IconDrawingService
    {
        get => Volatile.Read(ref _iconDrawingService);
        set
        {
            WeakReference<IconObject>[] pending;
            lock (IconServiceLock)
            {
                Volatile.Write(ref _iconDrawingService, value);
                if (value == null) return;
                pending = PendingIcons.ToArray();
                PendingIcons.Clear();
            }
            // Never decode or invoke object code while holding the context lock.
            foreach (var weak in pending)
                if (weak.TryGetTarget(out var icon)) icon.PrepareWaitingBitmap();
        }
    }

    internal static IIconDrawingService? GetIconServiceOrWait(IconObject icon)
    {
        lock (IconServiceLock)
        {
            if (_iconDrawingService != null) return _iconDrawingService;
            bool present = false;
            for (int i = PendingIcons.Count - 1; i >= 0; i--)
            {
                if (!PendingIcons[i].TryGetTarget(out var target) || !target.IsAwaitingIconService)
                    PendingIcons.RemoveAt(i);
                else if (ReferenceEquals(target, icon)) present = true;
            }
            if (!present && icon.IsAwaitingIconService) PendingIcons.Add(new(icon));
            return null;
        }
    }

    internal static void RemoveResolvedIconWaiter(IconObject icon)
    {
        lock (IconServiceLock)
        {
            for (int i = PendingIcons.Count - 1; i >= 0; i--)
            {
                if (!PendingIcons[i].TryGetTarget(out var target) ||
                    (ReferenceEquals(target, icon) && !target.IsAwaitingIconService))
                    PendingIcons.RemoveAt(i);
            }
        }
    }

    private static bool _initialized;

    /// <summary>Testability seam: sets the link mode directly, bypassing the once-only Initialize() guard.</summary>
    internal static void SetDrawingLinkModeForTesting(StockAnalyzer.Core.Models.DrawingLinkMode mode) => DrawingLinkMode = mode;

    /// <summary>Testability seam: sets the continuation mode directly, bypassing the once-only Initialize() guard.</summary>
    internal static void SetDrawingToolContinuationModeForTesting(StockAnalyzer.Core.Models.DrawingToolContinuationMode mode) => DrawingToolContinuationMode = mode;

    /// <summary>Testability seam: sets the control-point hide timeout directly, bypassing the once-only Initialize() guard.</summary>
    internal static void SetControlPointHideTimeoutMsForTesting(int ms) => ControlPointHideTimeoutMs = ms;

    /// <summary>Testability seam: sets <see cref="IsDark"/> directly, bypassing the once-only Initialize() guard.</summary>
    internal static void SetIsDarkForTesting(bool isDark) => IsDark = isDark;

    private static StockAnalyzer.Core.Services.IChartSettingsManager? _chartSettingsManager;

    /// <summary>
    /// Sets the default active drawing color (used by Eyedropper and palette selectors).
    /// </summary>
    public static void SetDefaultColor(SKColor color)
    {
        DefaultSkColor = color;
        DefaultColor = global::Avalonia.Media.Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue);
    }

    /// <summary>
    /// Resets the active drawing color back to the settings/theme appearance default.
    /// </summary>
    public static void ResetDefaultColor()
    {
        if (TryGetConfiguredColor(out var configured)) SetDefaultColor(configured);
    }

    private static bool TryGetConfiguredColor(out SKColor configured)
    {
        var settings = _chartSettingsManager?.Current;
        var text = !string.IsNullOrWhiteSpace(settings?.DrawingDefaultColor)
            ? settings.DrawingDefaultColor
            : StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultDrawingColor;
        return SKColor.TryParse(text, out configured);
    }

    /// <summary>Read the appearance default without changing the eyedropper or palette selection.</summary>
    internal static global::Avalonia.Media.Color GetConfiguredDrawingColor() =>
        TryGetConfiguredColor(out var color)
            ? global::Avalonia.Media.Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue)
            : DefaultColor;

    public static void Initialize(
        IThemeManager themeManager,
        IFontSettingsManager fontSettingsManager,
        StockAnalyzer.Core.Services.IChartSettingsManager? chartSettingsManager = null,
        StockAnalyzer.Avalonia.Services.Drawing.IIconDrawingService? iconDrawingService = null)
    {
        if (iconDrawingService != null)
        {
            IconDrawingService = iconDrawingService;
        }
        if (chartSettingsManager != null)
        {
            _chartSettingsManager = chartSettingsManager;
        }

        if (_initialized) return;
        _initialized = true;

        UpdateTextColor(themeManager);
        UpdateChartBackground(themeManager);
        UpdateFontSize(fontSettingsManager);
        if (chartSettingsManager != null)
        {
            UpdateChartDrawingSettings(chartSettingsManager);
            chartSettingsManager.SettingsChanged += () => UpdateChartDrawingSettings(chartSettingsManager);
        }

        themeManager.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == null || e.PropertyName == nameof(IThemeManager.CurrentTheme))
            {
                UpdateTextColor(themeManager);
                UpdateChartBackground(themeManager);
            }
        };

        fontSettingsManager.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == null ||
                e.PropertyName == nameof(IFontSettingsManager.DetailFontSize) ||
                e.PropertyName == nameof(IFontSettingsManager.HelperFontSize) ||
                e.PropertyName == nameof(IFontSettingsManager.BaseFontSize))
            {
                UpdateFontSize(fontSettingsManager);
            }
        };
    }

    private static void UpdateTextColor(IThemeManager themeManager)
    {
        IsDark = themeManager.CurrentTheme.IsDark;
        TextColor = themeManager.CurrentTheme.AxisText.ToSkColor();

        var mainTextSk = themeManager.CurrentTheme.ShellText.ToSkColor();
        MainTextSkColor = mainTextSk;
        MainTextColor = global::Avalonia.Media.Color.FromArgb(mainTextSk.Alpha, mainTextSk.Red, mainTextSk.Green, mainTextSk.Blue);
    }

    private static void UpdateChartBackground(IThemeManager themeManager)
    {
        ChartBackground = themeManager.CurrentTheme.ChartBackground.ToSkColor();

        var appBgSk = themeManager.CurrentTheme.ShellBackground.ToSkColor();
        AppBackgroundColor = global::Avalonia.Media.Color.FromArgb(appBgSk.Alpha, appBgSk.Red, appBgSk.Green, appBgSk.Blue);
    }

    private static void UpdateFontSize(IFontSettingsManager fontSettingsManager)
    {
        FontSize = (float)fontSettingsManager.DetailFontSize;
        HelperFontSize = (float)fontSettingsManager.HelperFontSize;
        BaseFontSize = (float)fontSettingsManager.BaseFontSize;
    }

    private static void UpdateChartDrawingSettings(StockAnalyzer.Core.Services.IChartSettingsManager chartSettingsManager)
    {
        var settings = chartSettingsManager.Current;
        DrawingFontSize = settings.DrawingFontSize;
        DrawingIconFontSize = settings.DrawingIconFontSize;
        DefaultStrokeThickness = settings.DefaultStrokeThickness;

        var defColorStr = !string.IsNullOrWhiteSpace(settings.DrawingDefaultColor)
            ? settings.DrawingDefaultColor
            : StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultDrawingColor;

        if (SKColor.TryParse(defColorStr, out var defSk))
        {
            DefaultSkColor = defSk;
            DefaultColor = global::Avalonia.Media.Color.FromArgb(defSk.Alpha, defSk.Red, defSk.Green, defSk.Blue);
        }

        var handleColorStr = !string.IsNullOrWhiteSpace(settings.DrawingHandleColor)
            ? settings.DrawingHandleColor
            : StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultDrawingHandleColor;

        if (SKColor.TryParse(handleColorStr, out var hSk))
        {
            HandleColor = hSk;
            HandleAvaloniaColor = global::Avalonia.Media.Color.FromArgb(hSk.Alpha, hSk.Red, hSk.Green, hSk.Blue);
        }

        var anchorColorStr = !string.IsNullOrWhiteSpace(settings.AnchorPointColor)
            ? settings.AnchorPointColor
            : StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.DefaultAnchorPointColor;

        if (SKColor.TryParse(anchorColorStr, out var aSk))
        {
            AnchorPointColor = aSk;
            AnchorPointAvaloniaColor = global::Avalonia.Media.Color.FromArgb(aSk.Alpha, aSk.Red, aSk.Green, aSk.Blue);
        }

        SmartGuidesEnabled = settings.SmartGuidesEnabled;
        SmartGuideSnapDistance = settings.SmartGuideSnapDistance;
        ControlPointHideTimeoutMs = settings.ControlPointHideTimeoutSeconds * 1000;
        DrawingToolContinuationMode = settings.DrawingToolContinuationMode;
        DrawingLinkMode = settings.DrawingLinkMode;
    }

    internal static SKColor GetCardBackgroundColor(uint? customArgb, byte fixedAlpha = 240)
    {
        if (customArgb is { } argb)
        {
            byte r = (byte)((argb >> 16) & 0xFF);
            byte g = (byte)((argb >> 8) & 0xFF);
            byte b = (byte)(argb & 0xFF);
            return new SKColor(r, g, b, fixedAlpha);
        }

        return ChartBackground.WithAlpha(fixedAlpha);
    }

    internal static SKColor ResolveCardFontColor(uint? customArgb)
    {
        if (customArgb is { } argb)
        {
            byte a = (byte)((argb >> 24) & 0xFF);
            byte r = (byte)((argb >> 16) & 0xFF);
            byte g = (byte)((argb >> 8) & 0xFF);
            byte b = (byte)(argb & 0xFF);
            return new SKColor(r, g, b, a == 0 ? (byte)255 : a);
        }

        return MainTextSkColor;
    }

    internal static SKColor ResolveCardLabelColor(uint? customFontArgb, SKColor effectiveBackground, bool hasCustomBackground)
    {
        if (customFontArgb.HasValue)
        {
            return ResolveCardFontColor(customFontArgb);
        }

        if (!hasCustomBackground)
        {
            return TextColor;
        }

        return IsDarkBackground(effectiveBackground)
            ? new SKColor(226, 232, 240, 255)
            : new SKColor(51, 65, 85, 255);
    }

    internal static SKColor ResolveCardNeutralValueColor(uint? customFontArgb, SKColor effectiveBackground, bool hasCustomBackground)
    {
        if (customFontArgb.HasValue)
        {
            return ResolveCardFontColor(customFontArgb);
        }

        if (!hasCustomBackground)
        {
            return MainTextSkColor;
        }

        return IsDarkBackground(effectiveBackground)
            ? new SKColor(248, 250, 252, 255)
            : new SKColor(15, 23, 42, 255);
    }

    internal static SKColor GetCardHairlineColor(byte alpha = 42)
        => IsDark ? new SKColor(255, 255, 255, alpha) : new SKColor(15, 23, 42, alpha);

    internal static SKColor GetMetricSeverityTextColor(MetricDisplaySeverity severity)
        => GetMetricSeverityTextColor(severity, ChartBackground, customNeutralArgb: null, hasCustomBackground: false);

    internal static SKColor GetMetricSeverityTextColor(
        MetricDisplaySeverity severity,
        SKColor effectiveBackground,
        uint? customNeutralArgb = null,
        bool hasCustomBackground = false)
    {
        if (severity == MetricDisplaySeverity.Neutral)
        {
            return ResolveCardNeutralValueColor(customNeutralArgb, effectiveBackground, hasCustomBackground);
        }

        bool darkBg = IsDarkBackground(effectiveBackground);

        return severity switch
        {
            MetricDisplaySeverity.Alert => darkBg ? new SKColor(213, 94, 0, 255) : new SKColor(180, 70, 0, 255),
            MetricDisplaySeverity.Caution => darkBg ? new SKColor(230, 159, 0, 255) : new SKColor(180, 83, 9, 255),
            _ => ResolveCardNeutralValueColor(customNeutralArgb, effectiveBackground, hasCustomBackground)
        };
    }

    private static bool IsDarkBackground(SKColor background)
        => ((0.299 * background.Red) + (0.587 * background.Green) + (0.114 * background.Blue)) < 128.0;

    internal static SKColor GetDistributionReferenceLineColor()
        => IsDark ? new SKColor(203, 213, 225, 140) : new SKColor(71, 85, 105, 150);
}
