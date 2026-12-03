using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Docs;

/// <summary>
/// The formula resource file is developed at docs/SKILL/formula_code_reference_policy.md and published at docs/formula_code_reference_policy.md.
/// The links in the two specification documents are rewritten by the export (shared helper), so no published source may name the old path in any other form,
/// and the rewrite rules are checked by running the helper itself.
/// </summary>
[Collection("ChildProcess")]
public sealed class FormulaFilePublicationTests
{
    private const string DevelopmentPath = "SKILL/formula_code_reference_policy.md";
    private const string PublishedLinkTarget = "](formula_code_reference_policy.md#x";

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

    [Fact]
    public void TheFormulaFile_IsPublishedAtTheDocsTopLevel_UnderItsOwnName()
    {
        string helper = File.ReadAllText(Path.Combine(RepositoryRoot.Value, ".agent", "skills", "_shared", "oss_doc_publication.ps1"));

        Assert.Contains(@"Source = 'docs\SKILL\formula_code_reference_policy.md'; Destination = 'docs\formula_code_reference_policy.md'", helper, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(RepositoryRoot.Value, "docs", "SKILL", "formula_code_reference_policy.md")), "The development file must stay at docs/SKILL/.");
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ConvertOssDocText_RewritesTheFormulaLinksPerDestination_AndKeepsTheOtherRules()
    {
        string? pwsh = FindPowerShell();
        if (pwsh is null)
        {
            return; // xunit 2.5 has no dynamic skip: without pwsh there is nothing to run.
        }

        string helper = Path.Combine(RepositoryRoot.Value, ".agent", "skills", "_shared", "oss_doc_publication.ps1");
        string scriptDirectory = Path.Combine(Path.GetTempPath(), "sa_formula_publication_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scriptDirectory);
        try
        {
            string script = Path.Combine(scriptDirectory, "check.ps1");
            File.WriteAllText(script, string.Join('\n', new[]
            {
                $". '{helper}'",
                "function Show([string]$text, [string]$destination) { Write-Output (Convert-OssDocText -Text $text -DestinationRelPath $destination) }",
                "Show '](SKILL/formula_code_reference_policy.md#x' 'docs\\indicators_formulas.md'",
                "Show '](SKILL/formula_code_reference_policy.md#x' 'docs/indicators_formulas.md'",
                "Show '](../SKILL/formula_code_reference_policy.md#x' 'docs\\API_SPECIFICATION.md'",
                "Show '](SKILL/formula_code_reference_policy.md#x' 'docs\\other.md'",
                "Show '](../SKILL/formula_code_reference_policy.md#x' 'docs\\indicators_formulas.md'",
                "Show 'see docs/ja/API_SPECIFICATION.md' 'docs\\other.md'",
                "Show 'see docs/Github/a.md' 'docs\\other.md'",
                "Show 'see docs/OSS/a.md' 'docs\\other.md'",
                "Write-Output (($OssDocMappings | ForEach-Object { $_.Destination }) -join ';')",
            }) + "\n");

            var info = new ProcessStartInfo(pwsh)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script })
            {
                info.ArgumentList.Add(argument);
            }

            using var process = Process.Start(info)!;
            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            Assert.True(process.WaitForExit(60_000), "pwsh did not finish.");
            Assert.True(process.ExitCode == 0, "pwsh failed: " + error);

            string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
            Assert.Equal(new[]
            {
                PublishedLinkTarget,
                PublishedLinkTarget,
                PublishedLinkTarget,
                "](SKILL/formula_code_reference_policy.md#x",
                "](../SKILL/formula_code_reference_policy.md#x",
                "see docs/API_SPECIFICATION.md",
                "see docs/a.md",
                "see docs/ReferenceManual/a.md",
                @"docs\indicators_formulas.md;docs\API_SPECIFICATION.md;docs\formula_code_reference_policy.md",
            }, lines);
        }
        finally
        {
            Directory.Delete(scriptDirectory, recursive: true);
        }
    }

    private static string? FindPowerShell()
    {
        string executable = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(directory.Trim('"'), executable);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
