using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Docs;

/// <summary>
/// docs/indicators_formulas.md numbers its sections "## N. Title". Sections 1..41 are consecutive; 50, 51, 60 and 61 are fixed numbers of the specification
/// (52..59 are intentionally absent) and must not be renumbered. The document's update date lives in the document itself (<c>Last Updated</c>) and is not
/// repeated in the OSS README, which would create a second place to keep in step.
/// </summary>
public sealed class FormulaReferenceNumberingTests
{
    private const int FirstFixedSectionNumber = 50;

    private static readonly Regex SectionHeading = new(@"^## (\d+)\. ", RegexOptions.Compiled);

    private static readonly Lazy<string> RepositoryRoot = new(TestRepositoryRoot.Find);

    private static List<int> ReadSectionNumbers(string markdown)
    {
        var numbers = new List<int>();
        bool inCodeBlock = false;
        foreach (string line in markdown.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCodeBlock = !inCodeBlock;
                continue;
            }

            if (inCodeBlock)
            {
                continue;
            }

            Match match = SectionHeading.Match(line);
            if (match.Success)
            {
                numbers.Add(int.Parse(match.Groups[1].Value));
            }
        }

        return numbers;
    }

    [Fact]
    public void SectionNumbers_BelowFifty_AreConsecutiveFromOne_AndTheFixedNumbersAreAscendingWithoutDuplicates()
    {
        string text = File.ReadAllText(Path.Combine(RepositoryRoot.Value, "docs", "indicators_formulas.md"));
        List<int> numbers = ReadSectionNumbers(text);

        List<int> sequential = numbers.Where(n => n < FirstFixedSectionNumber).ToList();
        Assert.Equal(Enumerable.Range(1, sequential.Count).ToList(), sequential);

        List<int> fixedNumbers = numbers.Where(n => n >= FirstFixedSectionNumber).ToList();
        Assert.Equal(fixedNumbers.Distinct().OrderBy(n => n).ToList(), fixedNumbers);
        Assert.Equal(new[] { 50, 51, 60, 61 }, fixedNumbers);
    }

    [Fact]
    public void SectionNumberReader_IgnoresHeadingsInsideCodeBlocks_AndReadsTheOthersInOrder()
    {
        const string markdown = "## 1. A\n```\n## 2. Not a heading\n```\n## 2. B\n### 3. Sub heading\n## 50. C\n";

        Assert.Equal(new[] { 1, 2, 50 }, ReadSectionNumbers(markdown));
    }

    [Fact]
    public void OssReadme_DoesNotRepeatTheUpdateDateOrAVersionTable()
    {
        string path = Path.Combine(RepositoryRoot.Value, "docs", "OSS", "README.md");
        string text = File.ReadAllText(path);

        Assert.DoesNotContain("Last Updated", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Document versions", text, StringComparison.OrdinalIgnoreCase);
    }
}
