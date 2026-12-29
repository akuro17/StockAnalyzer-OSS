using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Docs;

/// <summary>
/// Documents published to StockAnalyzer-OSS are English only and carry no internal-environment text.
/// Every published document is checked; the pin lists (idiom of <see cref="SpecYamlBlockTests"/>.KnownDuplicateIds) are empty, so any new violation fails the test.
/// A document that must be published before it is cleaned is added to a pin list, and removed again when repaired (the "still pending" tests fail when it is not).
/// </summary>
public sealed class EnglishPublicDocsGuardTests
{
    private const int ReportedHitsPerFile = 5;

    /// <summary>Files that still contain Japanese characters. Empty: every published document is English. A document that must be published before it is translated is pinned here.</summary>
    private static readonly string[] PendingEnglishFiles = Array.Empty<string>();

    /// <summary>Files that still contain internal-environment text (drive paths, file links, agent or rule file names).</summary>
    private static readonly string[] PendingLeakFiles = Array.Empty<string>();

    private static readonly Lazy<string> RepositoryRoot = new(TestRepositoryRoot.Find);

    [Fact]
    public void PagesSiteConfigurationOverridesAndBuildScript_ExistInRepository()
    {
        string root = RepositoryRoot.Value;
        Assert.True(File.Exists(Path.Combine(root, "mkdocs.yml")), "Missing mkdocs.yml");
        Assert.True(File.Exists(Path.Combine(root, "requirements-docs.txt")), "Missing requirements-docs.txt");
        Assert.True(File.Exists(Path.Combine(root, ".github", "workflows", "pages.yml")), "Missing .github/workflows/pages.yml");
        Assert.True(Directory.Exists(Path.Combine(root, ".github", "pages_overrides")), "Missing .github/pages_overrides");
        Assert.True(File.Exists(Path.Combine(root, ".github", "scripts", "build_pages_docs.py")), "Missing .github/scripts/build_pages_docs.py");
    }

    [Fact]
    public void ThePublishedSetContainsEveryRequiredDocument_SoAnEmptyScanCannotPass()
    {
        var published = PublicDocsPolicy.PublishedMarkdownFiles(RepositoryRoot.Value);
        var missing = PublicDocsPolicy.RequiredDocuments.Where(path => !published.Contains(path)).ToList();

        Assert.True(missing.Count == 0, "Missing published documents: " + string.Join(", ", missing));
        Assert.True(published.Count >= PublicDocsPolicy.RequiredDocuments.Count, "The published set is unexpectedly small: " + published.Count);
    }

    [Fact]
    public void PublishedMarkdown_ContainsNoJapaneseCharacters()
    {
        var failures = PublicDocsPolicy.PublishedMarkdownFiles(RepositoryRoot.Value)
            .Where(path => !PendingEnglishFiles.Contains(path))
            .Select(path => (Path: path, Lines: PublicDocsPolicy.MatchingLines(RepositoryRoot.Value, path, PublicDocsPolicy.CjkCharacter)))
            .Where(result => result.Lines.Count > 0)
            .Select(result => $"{result.Path}: {result.Lines.Count} line(s), first at {string.Join(", ", result.Lines.Take(ReportedHitsPerFile))}")
            .ToList();

        Assert.True(failures.Count == 0, "Published documents must be English only (no Japanese characters):\n" + string.Join('\n', failures));
    }

    [Fact]
    public void PendingEnglishFiles_AreStillPending()
    {
        var repaired = PendingEnglishFiles
            .Where(path => PublicDocsPolicy.MatchingLines(RepositoryRoot.Value, path, PublicDocsPolicy.CjkCharacter).Count == 0)
            .ToList();

        Assert.True(repaired.Count == 0, "These files no longer contain Japanese: remove them from PendingEnglishFiles:\n" + string.Join('\n', repaired));
    }

    [Fact]
    public void PublishedMarkdown_ContainsNoInternalPathsOrAgentFiles()
    {
        var failures = PublicDocsPolicy.PublishedMarkdownFiles(RepositoryRoot.Value)
            .Where(path => !PendingLeakFiles.Contains(path))
            .Select(path => (Path: path, Hits: PublicDocsPolicy.LeakHits(RepositoryRoot.Value, path)))
            .Where(result => result.Hits.Count > 0)
            .Select(result => $"{result.Path}: {result.Hits.Count} hit(s), first at line {string.Join(", ", result.Hits.Take(ReportedHitsPerFile))}")
            .ToList();

        Assert.True(failures.Count == 0, "Published documents must not contain internal paths, file links or agent/rule file names:\n" + string.Join('\n', failures));
    }

    [Fact]
    public void PendingLeakFiles_AreStillLeaking()
    {
        var repaired = PendingLeakFiles
            .Where(path => PublicDocsPolicy.LeakHits(RepositoryRoot.Value, path).Count == 0)
            .ToList();

        Assert.True(repaired.Count == 0, "These files no longer leak: remove them from PendingLeakFiles:\n" + string.Join('\n', repaired));
    }

    [Theory]
    [InlineData("docs/MCP/tools/sa_get_ticker_metadata.md")]
    [InlineData("docs/MCP/tools/sa_get_symbol_coverage.md")]
    [InlineData("docs/MCP/tools/sa_run_screener.md")]
    [InlineData("docs/MCP/tools/sa_evaluate_expressions.md")]
    public void EditedMcpToolDocuments_StayAscii(string relativePath)
    {
        string text = File.ReadAllText(Path.Combine(RepositoryRoot.Value, relativePath.Replace('/', Path.DirectorySeparatorChar)));

        Assert.True(text.All(character => character < 128), $"{relativePath} contains a non-ASCII character.");
    }

    [Theory]
    [InlineData("\u3042", true)]
    [InlineData("\u6F22", true)]
    [InlineData("\u30AB", true)]
    [InlineData("\uFF08", true)]
    [InlineData("\uFF71", true)]
    [InlineData("\u3001", true)]
    [InlineData("\u00D7 \u2264 \u2192 \u00E9 \u2014 \uD83D\uDCCB", false)]
    [InlineData("plain ASCII text 123", false)]
    public void TheJapaneseCharacterTestSeparatesJapaneseFromMathAndTypographicSymbols(string text, bool expected)
    {
        Assert.Equal(expected, PublicDocsPolicy.CjkCharacter.IsMatch(text));
    }

    [Theory]
    [InlineData(@"see docs", true)]
    [InlineData("see Y:/Temp/plan.md", true)]
    [InlineData("[x](file:///i:/stock/docs/a.md)", true)]
    [InlineData("the file AGENTS.md", true)]
    [InlineData("the rules in claude.md", true)]
    [InlineData(@"under .agent\skills", true)]
    [InlineData(@"C:\Users\someone", true)]
    [InlineData("https://example.org/api:/v1 and the SA_ARCHITECTURE_RULES.md name", false)]
    [InlineData("docs/ja/Future_Improvements.md as a plain name", false)]
    public void TheInternalEnvironmentPatternsMatchOnlyInternalText(string text, bool expected)
    {
        bool matched = PublicDocsPolicy.InternalLeakPatterns.Any(entry => entry.Pattern.IsMatch(text));

        Assert.Equal(expected, matched);
    }
}

public sealed class EnglishPublicDocsPrivateReleaseTests
{
    private static string ReadPrivateRepositoryFile(params string[] parts)
        => File.ReadAllText(TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(parts));

    [PrerequisiteFact]
    public void SharedHelper_DefinesTheMappingsAndTheRewriteRulesOfTheSpecificationDocuments()
    {
        string helper = ReadPrivateRepositoryFile(".agent", "skills", "_shared", "oss_doc_publication.ps1");

        Assert.Contains(@"Source = 'docs\indicators_formulas.md'; Destination = 'docs\indicators_formulas.md'", helper, StringComparison.Ordinal);
        Assert.Contains(@"Source = 'docs\ja\API_SPECIFICATION.md'; Destination = 'docs\API_SPECIFICATION.md'", helper, StringComparison.Ordinal);
        Assert.Contains(@"Source = 'docs\SKILL\formula_code_reference_policy.md'; Destination = 'docs\formula_code_reference_policy.md'", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('docs/ja/API_SPECIFICATION.md', 'docs/API_SPECIFICATION.md')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('](../SKILL/formula_code_reference_policy.md#', '](formula_code_reference_policy.md#')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('](SKILL/formula_code_reference_policy.md#', '](formula_code_reference_policy.md#')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('docs/Github/', 'docs/')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('../Github/', '../')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('](Github/', '](')", helper, StringComparison.Ordinal);
        Assert.Contains("Replace('docs/OSS/', 'docs/ReferenceManual/')", helper, StringComparison.Ordinal);
    }

    [PrerequisiteFact]
    public void SharedHelper_UsesTheSameJapaneseCharacterSetAsThisTestProject()
    {
        string helper = ReadPrivateRepositoryFile(".agent", "skills", "_shared", "oss_doc_publication.ps1");
        Match literal = Regex.Match(helper, @"\$OssCjkPattern = '([^']+)'");

        Assert.True(literal.Success, "The helper has no $OssCjkPattern literal.");
        string expected = string.Concat(PublicDocsPolicy.CjkCharacter.ToString().Select(c => c > 127 ? $"\\u{(int)c:X4}" : c.ToString()));
        Assert.Equal(expected, literal.Groups[1].Value);
    }

    [PrerequisiteFact]
    public void RequiredDocuments_AreExactlyTheDocumentsTheExportScriptsPublishByName()
    {
        string helper = ReadPrivateRepositoryFile(".agent", "skills", "_shared", "oss_doc_publication.ps1");
        string script = ReadPrivateRepositoryFile(".agent", "skills", "sa_release_file", "scripts", "prepare_oss_files.ps1");
        Match copied = Regex.Match(script, @"\$PublicDocsToCopy = @\(([^)]*)\)");

        Assert.True(copied.Success, "The export script has no $PublicDocsToCopy list.");
        var exported = Regex.Matches(copied.Groups[1].Value, "\"([^\"]+)\"").Select(match => match.Groups[1].Value)
            .Concat(Regex.Matches(helper, @"Source = '([^']+)'").Select(match => match.Groups[1].Value))
            .Select(path => path.Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(exported, PublicDocsPolicy.RequiredDocuments.OrderBy(path => path, StringComparer.Ordinal).ToList());
    }

    [PrerequisiteFact]
    public void PublishedRootFilesAndFolders_AreExactlyTheMarkdownTheExportScriptCopiesWholesale()
    {
        string script = ReadPrivateRepositoryFile(".agent", "skills", "sa_release_file", "scripts", "prepare_oss_files.ps1");
        Match files = Regex.Match(script, @"\$FilesToCopy\s*=\s*@\(([^)]*)\)");
        Match folders = Regex.Match(script, @"\$PublicPathSpecs\s*=\s*@\(.*?@\(([^)]*)\)", RegexOptions.Singleline);
        Match github = Regex.Match(script, @"\$GithubDocsSourceRel\s*=\s*""([^""]+)""");

        Assert.True(files.Success && folders.Success && github.Success, "The export script no longer has $FilesToCopy, $PublicPathSpecs or $GithubDocsSourceRel in the expected form; update this test with the script.");
        var rootMarkdown = Regex.Matches(files.Groups[1].Value, "\"([^\"]+\\.md)\"").Select(match => match.Groups[1].Value)
            .OrderBy(path => path, StringComparer.Ordinal).ToList();
        var documentFolders = Regex.Matches(folders.Groups[1].Value, "\"(docs/[^\"]+)\"").Select(match => match.Groups[1].Value)
            .Append(github.Groups[1].Value.Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal).ToList();

        Assert.Equal(rootMarkdown, PublicDocsPolicy.PublishedRootFiles.OrderBy(path => path, StringComparer.Ordinal).ToList());
        Assert.Equal(documentFolders, PublicDocsPolicy.PublishedFolders.OrderBy(path => path, StringComparer.Ordinal).ToList());
    }

    [PrerequisiteFact]
    public void ExportFilesScript_UsesTheSharedRules_KeepsAllowedDocsOnlyAtTheDocsTopLevel_AndStopsOnJapaneseText()
    {
        string script = ReadPrivateRepositoryFile(".agent", "skills", "sa_release_file", "scripts", "prepare_oss_files.ps1");

        Assert.Contains(@"""..\..\_shared\oss_doc_publication.ps1""", script, StringComparison.Ordinal);
        Assert.Contains("foreach ($mapping in $OssDocMappings)", script, StringComparison.Ordinal);
        // The step-5 audit keeps a file whose name is in $AllowedPublicDocs only when it sits directly in docs\ (a same-named file in a subfolder, such as the old docs\SKILL\ copy, is removed).
        Assert.Contains("@($OssDocMappings | ForEach-Object { Split-Path $_.Destination -Leaf })", script, StringComparison.Ordinal);
        Assert.Contains("return -not (($relPath -notmatch '[\\\\/]') -and ($AllowedPublicDocs -contains $_.Name))", script, StringComparison.Ordinal);
        Assert.Contains(@"($OssDocMappings | ForEach-Object { $_.Source -replace '\\', '/' })", script, StringComparison.Ordinal);
        Assert.Contains("Convert-OssDocText -Text $newContent -DestinationRelPath $relativeMarkdown", script, StringComparison.Ordinal);
        Assert.Contains("@(Find-OssNonEnglishLines -Root $TargetDir)", script, StringComparison.Ordinal);
        Assert.Contains("throw \"Japanese characters found in published Markdown", script, StringComparison.Ordinal);
        Assert.Contains("throw \"Specification document missing from the OSS output: $($mapping.Destination)\"", script, StringComparison.Ordinal);
    }

    [PrerequisiteFact]
    public void ExportFilesScript_IncludesPagesSiteConfigurationOverridesAndBuildScript()
    {
        string script = ReadPrivateRepositoryFile(".agent", "skills", "sa_release_file", "scripts", "prepare_oss_files.ps1");

        Assert.Contains("\"mkdocs.yml\"", script, StringComparison.Ordinal);
        Assert.Contains("\"requirements-docs.txt\"", script, StringComparison.Ordinal);
        Assert.Contains("\"pages.yml\"", script, StringComparison.Ordinal);
        Assert.Contains(@".github\pages_overrides", script, StringComparison.Ordinal);
        Assert.Contains(@".github\scripts\build_pages_docs.py", script, StringComparison.Ordinal);
    }

    [PrerequisiteFact]
    public void PatchScript_UsesTheSharedRules()
    {
        string script = ReadPrivateRepositoryFile(".agent", "skills", "sa_release_patch_file", "scripts", "prepare_oss_patch.ps1");

        Assert.Contains(@"""..\..\_shared\oss_doc_publication.ps1""", script, StringComparison.Ordinal);
        Assert.Contains("$OssDocMappings | Where-Object { $_.Source -ieq $relPath }", script, StringComparison.Ordinal);
        Assert.Contains("$mappedDoc.Destination", script, StringComparison.Ordinal);
        Assert.Contains("Convert-OssDocText -Text $patchText -DestinationRelPath $targetRelPath", script, StringComparison.Ordinal);
    }
}
