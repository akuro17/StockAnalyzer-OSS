using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Docs;

/// <summary>
/// Enforces the canonical <c>### Formulas</c> Markdown heading in <c>docs/indicators_formulas.md</c>
/// and canonical <c>source_section: "Formulas"</c> in <c>docs/SKILL/formula_code_reference_policy.md</c>.
/// </summary>
public sealed partial class FormulaHeadingNormalizationTests
{
    public const string CanonicalHeading = "### Formulas";

    private static readonly Lazy<string> RepositoryRoot = new(TestRepositoryRoot.Find);

    [GeneratedRegex(@"^\s*#{1,6}\s*.*\bFormulas\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingWithFormulas();

    [GeneratedRegex(@"^source_section:\s*(.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex SourceSectionLine();

    [GeneratedRegex(@"\bFormulas\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PluralFormulasWord();

    private static string StripMatchingQuotes(string value)
    {
        if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }

        return value;
    }

    internal static (int CanonicalCount, List<(int LineNumber, string Line)> NonCanonical) InspectHeadings(string markdown)
    {
        int canonicalCount = 0;
        var nonCanonical = new List<(int LineNumber, string Line)>();
        bool inCodeBlock = false;
        string[] lines = markdown.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            string rawLine = lines[i].EndsWith('\r') ? lines[i][..^1] : lines[i];
            if (rawLine.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCodeBlock = !inCodeBlock;
                continue;
            }

            if (inCodeBlock)
            {
                continue;
            }

            if (!HeadingWithFormulas().IsMatch(rawLine))
            {
                continue;
            }

            if (string.Equals(rawLine, CanonicalHeading, StringComparison.Ordinal))
            {
                canonicalCount++;
            }
            else
            {
                nonCanonical.Add((i + 1, rawLine));
            }
        }

        return (canonicalCount, nonCanonical);
    }

    internal static List<(int LineNumber, string Value)> FindNonCanonicalFormulaSourceSections(string policyMarkdown)
    {
        var nonCanonical = new List<(int LineNumber, string Value)>();
        bool inYamlBlock = false;
        bool targetsIndicatorsFormulas = false;
        string[] lines = policyMarkdown.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            string rawLine = lines[i].EndsWith('\r') ? lines[i][..^1] : lines[i];
            string trimmed = rawLine.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inYamlBlock = !inYamlBlock && trimmed.Equals("```yaml", StringComparison.OrdinalIgnoreCase);
                targetsIndicatorsFormulas = false;
                continue;
            }

            if (!inYamlBlock)
            {
                continue;
            }

            if (trimmed.StartsWith("source:", StringComparison.Ordinal))
            {
                targetsIndicatorsFormulas = trimmed.Contains("docs/indicators_formulas.md", StringComparison.Ordinal);
                continue;
            }

            if (!targetsIndicatorsFormulas)
            {
                continue;
            }

            Match match = SourceSectionLine().Match(trimmed);
            if (!match.Success)
            {
                continue;
            }

            string value = StripMatchingQuotes(match.Groups[1].Value);
            if (PluralFormulasWord().IsMatch(value) && !string.Equals(value, "Formulas", StringComparison.Ordinal))
            {
                nonCanonical.Add((i + 1, value));
            }
        }

        return nonCanonical;
    }

    [Fact]
    public void IndicatorsFormulas_AllFormulasHeadings_AreExactCanonicalH3Formulas()
    {
        string path = Path.Combine(RepositoryRoot.Value, "docs", "indicators_formulas.md");
        string markdown = File.ReadAllText(path);

        var (canonicalCount, nonCanonical) = InspectHeadings(markdown);

        Assert.True(canonicalCount >= 1, "Expected at least one canonical '### Formulas' heading.");
        Assert.True(
            nonCanonical.Count == 0,
            "Found non-canonical Formulas headings: " + string.Join(", ", nonCanonical.ConvertAll(x => $"L{x.LineNumber}: '{x.Line}'")));
    }

    [Fact]
    public void FormulaPolicy_AllFormulasSourceSections_UseCanonicalFormulasKey()
    {
        string path = Path.Combine(RepositoryRoot.Value, "docs", "SKILL", "formula_code_reference_policy.md");
        string markdown = File.ReadAllText(path);

        var nonCanonical = FindNonCanonicalFormulaSourceSections(markdown);

        Assert.True(
            nonCanonical.Count == 0,
            "Found non-canonical source_section values: " + string.Join(", ", nonCanonical.ConvertAll(x => $"L{x.LineNumber}: '{x.Value}'")));
    }

    [Fact]
    public void HeadingScanner_RejectsVariantsAndTrailingSpaces_WhileExemptingCodeBlocksAndSingularFormula()
    {
        const string sample =
            "### Formulas\n" +
            "### 2. SNR Calculation via Continuous Clamp Formula\n" +
            "### \U0001F4D0 Formula Definitions (15 Types)\n" +
            "```yaml\n" +
            "  - value: '### \U0001F9EE Formulas'\n" +
            "```\n" +
            "### Formulas (Ehlers)\n" +
            "### \U0001F9EE Formulas\n" +
            "#### Formulas\n" +
            "###Formulas\n" +
            "### Formulas \n";

        var (canonicalCount, nonCanonical) = InspectHeadings(sample);

        Assert.Equal(1, canonicalCount);
        Assert.Equal(5, nonCanonical.Count);
        Assert.Equal("### Formulas (Ehlers)", nonCanonical[0].Line);
        Assert.Equal("### \U0001F9EE Formulas", nonCanonical[1].Line);
        Assert.Equal("#### Formulas", nonCanonical[2].Line);
        Assert.Equal("###Formulas", nonCanonical[3].Line);
        Assert.Equal("### Formulas ", nonCanonical[4].Line);
    }

    [Fact]
    public void SourceSectionScanner_RejectsVariantFormulas_WhileAllowingOtherSectionKinds()
    {
        const string sample =
            "```yaml\n" +
            "source: \"docs/indicators_formulas.md\"\n" +
            "source_section: \"Formulas\"\n" +
            "```\n" +
            "```yaml\n" +
            "source: \"docs/indicators_formulas.md\"\n" +
            "source_section: 'Formulas'\n" +
            "```\n" +
            "```yaml\n" +
            "source: \"docs/indicators_formulas.md\"\n" +
            "source_section: \"\U0001F9EA Test Cases\"\n" +
            "```\n" +
            "```yaml\n" +
            "source: \"docs/indicators_formulas.md\"\n" +
            "source_section: \"Formulas (Ehlers)\"\n" +
            "```\n" +
            "```yaml\n" +
            "source: \"docs/indicators_formulas.md\"\n" +
            "source_section: 'Formulas (Blau)'\n" +
            "```\n" +
            "```yaml\n" +
            "source: \"docs/indicators_formulas.md\"\n" +
            "source_section: Formulas (Rescaled)\n" +
            "```\n";

        var nonCanonical = FindNonCanonicalFormulaSourceSections(sample);

        Assert.Equal(3, nonCanonical.Count);
        Assert.Equal("Formulas (Ehlers)", nonCanonical[0].Value);
        Assert.Equal("Formulas (Blau)", nonCanonical[1].Value);
        Assert.Equal("Formulas (Rescaled)", nonCanonical[2].Value);
    }
}
