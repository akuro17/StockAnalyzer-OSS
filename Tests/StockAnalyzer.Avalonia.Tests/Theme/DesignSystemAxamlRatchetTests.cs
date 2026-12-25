using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Theme;

/// <summary>
/// Per-file vector ratchet across all 103 production .axaml files (106 total minus 3 fixed exclusions).
/// Prevents violation-offset loopholes across files: every file must stay at or below its baseline
/// vector, any newly added .axaml file must have 0 across all 8 checks, and Tier-0 / ParentWindowClose
/// invariants are strictly locked to 0.
/// </summary>
public sealed partial class DesignSystemAxamlRatchetTests
{
    public sealed record FileViolationVector(
        int Non4pxSpacing,
        int TwoPxExceptBorder,
        int InvalidCornerRadius,
        int MissingAllowAutoHideFalse,
        int ParentWindowClose,
        int UnscopedButtonStyle,
        int LiteralFontSize,
        int StaticResourceDynamicKey);

    private static readonly string[] FixedExclusions =
    [
        "Views/Spikes/SkiaSharpPrototypeView.axaml",
        "Views/Spikes/SpikeStyleSelectorView.axaml",
        "Views/SpiralAnalysisView.axaml"
    ];

    private static readonly HashSet<string> AllowedCornerRadiusTokens = new(StringComparer.Ordinal) { "0", "4", "8" };
    private static readonly HashSet<string> Allowed4pxSpacingTokens = new(StringComparer.Ordinal) { "0", "4", "8", "12", "16", "20", "24", "32", "-1" };

    private static readonly string[] Tier0Files =
    [
        "App.axaml",
        "Assets/CalendarDatePickerIcon.axaml",
        "Assets/Colors.axaml",
        "Assets/ModernTheme.axaml",
        "Assets/StockStyles.axaml",
        "Assets/Styles.axaml",
        "Assets/TrainingGroupHeader.axaml"
    ];

    [GeneratedRegex(@"FontSize=""[0-9]|Property=""FontSize""\s+Value=""[0-9]", RegexOptions.CultureInvariant)]
    private static partial Regex LiteralFontSizeRegex();

    [GeneratedRegex(@"\{StaticResource\s+(?:Brush\.|Color\.|Stock\.Brush\.|Brush_Action|Color_Action|Brush_TextPrimary|Brush_FocusVisual|PrimaryButtonStyle|SecondaryButtonStyle|[^\}]*FontSize)", RegexOptions.CultureInvariant)]
    private static partial Regex StaticResourceDynamicKeyRegex();

    [GeneratedRegex(@"<Style\s+Selector=""Button(?:\s*:[^""]*)?""", RegexOptions.CultureInvariant)]
    private static partial Regex UnscopedButtonStyleRegex();

    private static IReadOnlyList<string> DiscoverProductionAxamlFiles(string avaloniaRoot)
    {
        var all = Directory.EnumerateFiles(avaloniaRoot, "*.axaml", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(avaloniaRoot, p).Replace('\\', '/'))
            .Where(rel => !rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase) &&
                          !rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(rel => rel, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(106, all.Length);
        var excluded = new HashSet<string>(FixedExclusions, StringComparer.Ordinal);
        var production = all.Where(rel => !excluded.Contains(rel)).ToArray();
        Assert.Equal(103, production.Length);
        return production;
    }

    internal static FileViolationVector AnalyzeAxaml(string content)
    {
        var doc = XDocument.Parse(content, LoadOptions.SetLineInfo);

        int non4px = 0;
        int twoPx = 0;
        int invalidRadius = 0;
        int missingAutoHide = 0;

        foreach (var el in doc.Descendants())
        {
            if (el.Name.LocalName == "ScrollViewer")
            {
                bool hasAutoHideFalse = string.Equals(el.Attribute("AllowAutoHide")?.Value, "False", StringComparison.Ordinal) ||
                                        (el.Attribute("AllowAutoHide")?.Value?.Contains("TemplateBinding", StringComparison.Ordinal) ?? false);
                bool setsInsideSetter = el.Parent?.Name.LocalName == "Setter";
                if (!hasAutoHideFalse && !setsInsideSetter)
                {
                    missingAutoHide++;
                }
            }

            foreach (var attr in el.Attributes())
            {
                string name = attr.Name.LocalName;
                string value = attr.Value;
                if (name is "Margin" or "Padding" or "Spacing")
                {
                    CountSpacingViolation(value, ref non4px, ref twoPx);
                }
                else if (name == "CornerRadius")
                {
                    CountCornerRadiusViolation(value, ref invalidRadius);
                }
            }

            if (el.Name.LocalName == "Setter")
            {
                string? prop = el.Attribute("Property")?.Value;
                string? val = el.Attribute("Value")?.Value;
                if (prop is "Margin" or "Padding" or "Spacing" && val is not null)
                {
                    CountSpacingViolation(val, ref non4px, ref twoPx);
                }
                else if (prop == "CornerRadius" && val is not null)
                {
                    CountCornerRadiusViolation(val, ref invalidRadius);
                }
            }
        }

        int parentWindowClose = Regex.Matches(content, @"\$parent\[Window\]\.Close", RegexOptions.CultureInvariant).Count;
        int unscopedButton = UnscopedButtonStyleRegex().Matches(content).Count;
        int literalFontSize = LiteralFontSizeRegex().Matches(content).Count;
        int staticResDynamic = StaticResourceDynamicKeyRegex().Matches(content).Count;

        return new FileViolationVector(
            non4px,
            twoPx,
            invalidRadius,
            missingAutoHide,
            parentWindowClose,
            unscopedButton,
            literalFontSize,
            staticResDynamic);
    }

    private static void CountSpacingViolation(string raw, ref int non4px, ref int twoPx)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Contains('{', StringComparison.Ordinal)) return;
        // Exact purpose-whitelisted layout constants in Tier-0 styles: ListScrollGutter (0,0,6,0) & SidebarScrollViewerTheme scrollbar margin (1,0)
        if (raw is "0,0,6,0" or "1,0") return;

        var tokens = raw.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        bool hasNon4px = false;
        bool hasTwo = false;
        foreach (string tok in tokens)
        {
            if (tok == "2") hasTwo = true;
            if (!Allowed4pxSpacingTokens.Contains(tok)) hasNon4px = true;
        }
        if (hasTwo) twoPx++;
        else if (hasNon4px) non4px++;
    }

    private static void CountCornerRadiusViolation(string raw, ref int invalidRadius)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Contains('{', StringComparison.Ordinal)) return;
        var tokens = raw.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Any(t => !AllowedCornerRadiusTokens.Contains(t)))
        {
            invalidRadius++;
        }
    }

    [Fact]
    public void ProductionAxamlFiles_SatisfyPerFileVectorRatchet_AndTier0StrictLocks()
    {
        string root = TestRepositoryRoot.Find();
        string avaloniaRoot = Path.Combine(root, "StockAnalyzer.Avalonia");
        string baselinePath = Path.Combine(root, "Tests", "StockAnalyzer.Avalonia.Tests", "Theme", "design_system_axaml_ratchet_baseline.json");

        var baseline = JsonSerializer.Deserialize<Dictionary<string, FileViolationVector>>(File.ReadAllText(baselinePath))!;
        IReadOnlyList<string> productionFiles = DiscoverProductionAxamlFiles(avaloniaRoot);

        var failures = new List<string>();
        foreach (string rel in productionFiles)
        {
            string content = File.ReadAllText(Path.Combine(avaloniaRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            FileViolationVector actual = AnalyzeAxaml(content);
            FileViolationVector limit = baseline.TryGetValue(rel, out var b)
                ? b
                : new FileViolationVector(0, 0, 0, 0, 0, 0, 0, 0);

            if (actual.Non4pxSpacing > limit.Non4pxSpacing)
                failures.Add($"{rel}: Non4pxSpacing {actual.Non4pxSpacing} > {limit.Non4pxSpacing}");
            if (actual.TwoPxExceptBorder > limit.TwoPxExceptBorder)
                failures.Add($"{rel}: TwoPxExceptBorder {actual.TwoPxExceptBorder} > {limit.TwoPxExceptBorder}");
            if (actual.InvalidCornerRadius > limit.InvalidCornerRadius)
                failures.Add($"{rel}: InvalidCornerRadius {actual.InvalidCornerRadius} > {limit.InvalidCornerRadius}");
            if (actual.MissingAllowAutoHideFalse > limit.MissingAllowAutoHideFalse)
                failures.Add($"{rel}: MissingAllowAutoHideFalse {actual.MissingAllowAutoHideFalse} > {limit.MissingAllowAutoHideFalse}");
            if (actual.ParentWindowClose > 0)
                failures.Add($"{rel}: ParentWindowClose must be 0, found {actual.ParentWindowClose}");
            if (actual.UnscopedButtonStyle > limit.UnscopedButtonStyle)
                failures.Add($"{rel}: UnscopedButtonStyle {actual.UnscopedButtonStyle} > {limit.UnscopedButtonStyle}");
            if (actual.LiteralFontSize > limit.LiteralFontSize)
                failures.Add($"{rel}: LiteralFontSize {actual.LiteralFontSize} > {limit.LiteralFontSize}");
            if (actual.StaticResourceDynamicKey > limit.StaticResourceDynamicKey)
                failures.Add($"{rel}: StaticResourceDynamicKey {actual.StaticResourceDynamicKey} > {limit.StaticResourceDynamicKey}");

            if (Tier0Files.Contains(rel, StringComparer.Ordinal))
            {
                if (actual.InvalidCornerRadius != 0 ||
                    actual.MissingAllowAutoHideFalse != 0 ||
                    actual.ParentWindowClose != 0 ||
                    actual.UnscopedButtonStyle != 0 ||
                    actual.LiteralFontSize != 0 ||
                    actual.StaticResourceDynamicKey != 0 ||
                    (rel.StartsWith("Assets/", StringComparison.Ordinal) && actual != new FileViolationVector(0, 0, 0, 0, 0, 0, 0, 0)))
                {
                    failures.Add($"Tier-0 lock violated in {rel}: {actual}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
