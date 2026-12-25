using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Theme;

public sealed class DesignSystemWcagContrastTests
{
    private const double NormalTextThreshold = 4.5;
    private const double UiComponentThreshold = 3.0;

    internal static double RelativeLuminance(IndicatorColor color)
    {
        static double Linearize(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
    }

    internal static IndicatorColor CompositeOver(IndicatorColor foreground, IndicatorColor background)
    {
        if (foreground.A == 255) return foreground;
        double a = foreground.A / 255.0;
        double inv = 1.0 - a;
        return IndicatorColor.FromArgb(
            255,
            (byte)Math.Round(a * foreground.R + inv * background.R, MidpointRounding.AwayFromZero),
            (byte)Math.Round(a * foreground.G + inv * background.G, MidpointRounding.AwayFromZero),
            (byte)Math.Round(a * foreground.B + inv * background.B, MidpointRounding.AwayFromZero));
    }

    internal static double ContrastRatio(IndicatorColor foreground, IndicatorColor background)
    {
        IndicatorColor fg = CompositeOver(foreground, background);
        double l1 = RelativeLuminance(fg);
        double l2 = RelativeLuminance(background);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThemeContrast_NormalTextPairs_MeetAa45To1(bool isDark)
    {
        ThemeColors p = isDark ? ThemeColors.Dark : ThemeColors.Light;
        var backgrounds = new[] { p.ShellBackground, p.ShellBackgroundSecondary, p.ShellBackgroundTertiary };
        var foregrounds = new[]
        {
            ("ShellText", p.ShellText),
            ("ShellSecondaryText", p.ShellSecondaryText),
            ("ShellTertiaryText", p.ShellTertiaryText),
            ("ShellAccent", p.ShellAccent),
            ("ShellAccentSecondary", p.ShellAccentSecondary),
            ("SemanticPlus", p.SemanticPlus),
            ("ShellWarningText", p.ShellWarningText),
            ("SemanticMinus", p.SemanticMinus),
            ("ShellInfo", p.ShellInfo)
        };

        foreach (var bg in backgrounds)
        {
            foreach (var (name, fg) in foregrounds)
            {
                double cr = ContrastRatio(fg, bg);
                Assert.True(cr >= NormalTextThreshold, $"{(isDark ? "Dark" : "Light")} {name} ({fg}) vs {bg} CR={cr:F4} < {NormalTextThreshold}");
            }
        }

        // Hover & Tertiary surfaces used by SecondaryButtonStyle states
        Assert.True(ContrastRatio(p.ShellText, p.ShellBackgroundHover) >= NormalTextThreshold);

        // Button text against primary & inactive button states
        Assert.True(ContrastRatio(p.ButtonText, p.ButtonBackground) >= NormalTextThreshold);
        Assert.True(ContrastRatio(p.ButtonText, p.ButtonHover) >= NormalTextThreshold);
        Assert.True(ContrastRatio(p.ButtonText, p.ButtonPressed) >= NormalTextThreshold);
        Assert.True(ContrastRatio(p.ButtonText, p.ButtonInactiveBackground) >= NormalTextThreshold);
        Assert.True(ContrastRatio(p.ButtonText, p.ButtonInactiveHover) >= NormalTextThreshold);

        // Chart text & StockStyles parity
        Assert.True(ContrastRatio(p.AxisText, p.ChartBackground) >= NormalTextThreshold);
        Assert.True(ContrastRatio(p.SemanticPlus, p.ChartBackground) >= NormalTextThreshold);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThemeContrast_UiAndControlBorderPairs_Meet3To1(bool isDark)
    {
        ThemeColors p = isDark ? ThemeColors.Dark : ThemeColors.Light;
        var backgrounds = new[] { p.ShellBackground, p.ShellBackgroundSecondary, p.ShellBackgroundTertiary };

        foreach (var bg in backgrounds)
        {
            double disabledCr = ContrastRatio(p.ShellDisabledText, bg);
            Assert.True(disabledCr >= UiComponentThreshold, $"{(isDark ? "Dark" : "Light")} ShellDisabledText vs {bg} CR={disabledCr:F4}");

            double borderControlCr = ContrastRatio(p.ShellBorderControl, bg);
            Assert.True(borderControlCr >= UiComponentThreshold, $"{(isDark ? "Dark" : "Light")} ShellBorderControl vs {bg} CR={borderControlCr:F4}");

            double borderFocusCr = ContrastRatio(p.ShellBorderFocus, bg);
            Assert.True(borderFocusCr >= UiComponentThreshold, $"{(isDark ? "Dark" : "Light")} ShellBorderFocus vs {bg} CR={borderFocusCr:F4}");
        }
    }

    [Fact]
    public void StockStylesAxaml_DefinedColors_MeetAa45To1()
    {
        string path = Path.Combine(TestRepositoryRoot.Find(), "StockAnalyzer.Avalonia", "Assets", "StockStyles.axaml");
        XDocument doc = XDocument.Load(path);
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace avNs = "https://github.com/avaloniaui";

        var brushes = doc.Root!.Elements(avNs + "SolidColorBrush")
            .ToDictionary(e => e.Attribute(xNs + "Key")!.Value, e => DesignSystemThemeContractTests.ParseHexColor(e.Attribute("Color")!.Value));

        IndicatorColor darkChartSurface = IndicatorColor.FromUInt(0xFF2D2D30);
        Assert.True(ContrastRatio(brushes["Stock.Brush.Bullish"], darkChartSurface) >= NormalTextThreshold);
        Assert.True(ContrastRatio(brushes["Stock.Brush.Bearish"], darkChartSurface) >= NormalTextThreshold);
        Assert.True(ContrastRatio(brushes["Stock.Brush.Foreground.Inverse"], brushes["Stock.Brush.Accent"]) >= NormalTextThreshold);
        Assert.True(ContrastRatio(brushes["Stock.Brush.Foreground.Inverse"], brushes["Stock.Brush.Bullish.Dark"]) >= NormalTextThreshold);
        Assert.True(ContrastRatio(brushes["Stock.Brush.Foreground.Inverse"], brushes["Stock.Brush.Bearish.Dark"]) >= NormalTextThreshold);
    }
}
