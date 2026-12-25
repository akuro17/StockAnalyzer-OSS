using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.Core.Utilities;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Theme;

public sealed class DesignSystemThemeContractTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new IndicatorColorJsonConverter() }
    };

    private static XDocument LoadColorsAxaml()
    {
        string path = Path.Combine(TestRepositoryRoot.Find(), "StockAnalyzer.Avalonia", "Assets", "Colors.axaml");
        return XDocument.Load(path);
    }

    private static Dictionary<string, IndicatorColor> ReadThemeDictionaryColors(XDocument doc, string themeKey)
    {
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace avNs = "https://github.com/avaloniaui";

        var dict = doc.Root!
            .Descendants(avNs + "ResourceDictionary")
            .First(d => string.Equals(d.Attribute(xNs + "Key")?.Value, themeKey, StringComparison.Ordinal));

        var result = new Dictionary<string, IndicatorColor>(StringComparer.Ordinal);
        foreach (var el in dict.Elements(avNs + "Color"))
        {
            string key = el.Attribute(xNs + "Key")!.Value;
            result[key] = ParseHexColor(el.Value.Trim());
        }
        return result;
    }

    private static Dictionary<string, IndicatorColor> ReadTopLevelSolidBrushes(XDocument doc)
    {
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace avNs = "https://github.com/avaloniaui";

        var result = new Dictionary<string, IndicatorColor>(StringComparer.Ordinal);
        foreach (var el in doc.Root!.Elements(avNs + "SolidColorBrush"))
        {
            string key = el.Attribute(xNs + "Key")!.Value;
            string? rawColor = el.Attribute("Color")?.Value;
            if (rawColor is not null && rawColor.StartsWith('#'))
            {
                result[key] = ParseHexColor(rawColor);
            }
        }
        return result;
    }

    internal static IndicatorColor ParseHexColor(string hex)
    {
        string s = hex.TrimStart('#');
        if (s.Length == 6) s = "FF" + s;
        Assert.Equal(8, s.Length);
        return IndicatorColor.FromArgb(
            Convert.ToByte(s[0..2], 16),
            Convert.ToByte(s[2..4], 16),
            Convert.ToByte(s[4..6], 16),
            Convert.ToByte(s[6..8], 16));
    }

    [Fact]
    public void ColorsAxaml_DarkLightDefault_HaveIdenticalKeySets()
    {
        XDocument doc = LoadColorsAxaml();
        var dark = ReadThemeDictionaryColors(doc, "Dark");
        var light = ReadThemeDictionaryColors(doc, "Light");
        var def = ReadThemeDictionaryColors(doc, "Default");

        Assert.Equal(dark.Keys.OrderBy(k => k, StringComparer.Ordinal), light.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(dark.Keys.OrderBy(k => k, StringComparer.Ordinal), def.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Contains("Color.Text.Inverse", dark.Keys);
        Assert.Contains("Color.Border.Control", dark.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThemeColors_MatchesColorsAxaml_AllMappedTokens(bool isDark)
    {
        XDocument doc = LoadColorsAxaml();
        var dict = ReadThemeDictionaryColors(doc, isDark ? "Dark" : "Light");
        ThemeColors palette = isDark ? ThemeColors.Dark : ThemeColors.Light;

        Assert.Equal(palette.ShellBackground, dict["Color.Background.Primary"]);
        Assert.Equal(palette.ShellBackgroundSecondary, dict["Color.Background.Secondary"]);
        Assert.Equal(palette.ShellBackgroundTertiary, dict["Color.Background.Tertiary"]);
        Assert.Equal(palette.ShellBackgroundHover, dict["Color.Background.Hover"]);
        Assert.Equal(palette.ShellText, dict["Color.Text.Primary"]);
        Assert.Equal(palette.ShellSecondaryText, dict["Color.Text.Secondary"]);
        Assert.Equal(palette.ShellTertiaryText, dict["Color.Text.Tertiary"]);
        Assert.Equal(palette.ShellDisabledText, dict["Color.Text.Disabled"]);
        Assert.Equal(palette.ButtonText, dict["Color.Text.Inverse"]);
        Assert.Equal(palette.ShellAccent, dict["Color.Accent.Primary"]);
        Assert.Equal(palette.ShellAccentSecondary, dict["Color.Accent.Secondary"]);
        Assert.Equal(palette.ShellAccentHover, dict["Color.Accent.Glow"]);
        Assert.Equal(palette.ShellBorder, dict["Color.Border.Primary"]);
        Assert.Equal(palette.ShellBorderFocus, dict["Color.Border.Focus"]);
        Assert.Equal(palette.ShellBorderControl, dict["Color.Border.Control"]);
        Assert.Equal(palette.SemanticPlus, dict["Color.Semantic.Success"]);
        Assert.Equal(palette.ShellWarningText, dict["Color.Semantic.Warning"]);
        Assert.Equal(palette.SemanticMinus, dict["Color.Semantic.Error"]);
        Assert.Equal(palette.ShellInfo, dict["Color.Semantic.Info"]);
        Assert.Equal(palette.ChartBackground, dict["Color.Chart.Background"]);
        Assert.Equal(palette.ButtonBackground, dict["Color.Button.Background"]);
        Assert.Equal(palette.ButtonText, dict["Color.Button.Text"]);
        Assert.Equal(palette.ButtonHover, dict["Color.Button.Hover"]);
        Assert.Equal(palette.ButtonPressed, dict["Color.Button.Pressed"]);

        var brushes = ReadTopLevelSolidBrushes(doc);
        Assert.Equal(palette.ButtonInactiveBackground, brushes["Brush.Button.InactiveBackground"]);
        Assert.Equal(palette.ButtonInactiveHover, brushes["Brush.Button.InactiveHover"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThemeColors_JsonRoundTrip_RecordEquality_AndLegacyMissing12Keys(bool isDark)
    {
        ThemeColors original = isDark ? ThemeColors.Dark : ThemeColors.Light;
        string json = JsonSerializer.Serialize(original, JsonOptions);
        var roundTripped = JsonSerializer.Deserialize<ThemeColors>(json, JsonOptions);

        Assert.NotNull(roundTripped);
        Assert.Equal(original, roundTripped);

        var node = JsonNode.Parse(json)!.AsObject();
        foreach (string key in new[]
        {
            nameof(ThemeColors.ShellBackgroundSecondary),
            nameof(ThemeColors.ShellBackgroundTertiary),
            nameof(ThemeColors.ShellBackgroundHover),
            nameof(ThemeColors.ShellTertiaryText),
            nameof(ThemeColors.ShellDisabledText),
            nameof(ThemeColors.ShellAccentSecondary),
            nameof(ThemeColors.ShellAccentHover),
            nameof(ThemeColors.ShellBorderFocus),
            nameof(ThemeColors.ShellBorderControl),
            nameof(ThemeColors.ButtonInactiveBackground),
            nameof(ThemeColors.ButtonInactiveHover),
            nameof(ThemeColors.ShellInfo)
        })
        {
            Assert.True(node.Remove(key));
        }

        var legacy = JsonSerializer.Deserialize<ThemeColors>(node.ToJsonString(), JsonOptions);
        Assert.NotNull(legacy);
        Assert.Equal(original.ShellBackgroundSecondary, legacy!.ShellBackgroundSecondary);
        Assert.Equal(original.ShellBackgroundTertiary, legacy.ShellBackgroundTertiary);
        Assert.Equal(original.ShellBackgroundHover, legacy.ShellBackgroundHover);
        Assert.Equal(original.ShellBorderControl, legacy.ShellBorderControl);
        Assert.Equal(original.ShellInfo, legacy.ShellInfo);
    }
}
