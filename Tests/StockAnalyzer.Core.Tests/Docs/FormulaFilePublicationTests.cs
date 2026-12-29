using System;
using System.Collections.Generic;
using System.IO;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Docs;

/// <summary>
/// The formula resource file is developed at docs/SKILL/formula_code_reference_policy.md and published at docs/formula_code_reference_policy.md.
/// The links in the two specification documents are rewritten by the export (shared helper), so no published source may name the old path in any other form,
/// and the rewrite rules are checked by running the helper itself (<see cref="FormulaLinkRewriteTests"/>).
/// </summary>
public sealed class FormulaFilePublicationTests
{
    private const string DevelopmentPath = "SKILL/formula_code_reference_policy.md";

    private static readonly Lazy<string> RepositoryRoot = new(TestRepositoryRoot.Find);

    [Fact]
    public void PublishedSources_NameTheDevelopmentPathOnlyInTheTwoRewrittenLinkForms()
    {
        var offenders = new List<string>();
        foreach (string path in PublicDocsPolicy.PublishedMarkdownFiles(RepositoryRoot.Value))
        {
            string text = File.ReadAllText(Path.Combine(RepositoryRoot.Value, path.Replace('/', Path.DirectorySeparatorChar)));
            string withoutLinks = text
                .Replace("](../" + DevelopmentPath + "#", string.Empty, StringComparison.Ordinal)
                .Replace("](" + DevelopmentPath + "#", string.Empty, StringComparison.Ordinal);
            if (withoutLinks.Contains(DevelopmentPath, StringComparison.Ordinal))
            {
                offenders.Add(path);
            }
        }

        Assert.True(offenders.Count == 0, "These published sources name the development path of the formula file outside a rewritten link: " + string.Join(", ", offenders));
    }
}

public sealed class FormulaFilePrivateReleaseTests
{
    private static readonly Lazy<string> RepositoryRoot = new(TestRepositoryRoot.Find);

    [PrerequisiteFact]
    public void TheFormulaFile_IsPublishedAtTheDocsTopLevel_UnderItsOwnName()
    {
        string helperPath = TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
            ".agent", "skills", "_shared", "oss_doc_publication.ps1");
        string helper = File.ReadAllText(helperPath);

        Assert.Contains(@"Source = 'docs\SKILL\formula_code_reference_policy.md'; Destination = 'docs\formula_code_reference_policy.md'", helper, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(RepositoryRoot.Value, "docs", "SKILL", "formula_code_reference_policy.md")), "The development file must stay at docs/SKILL/.");
    }
}
