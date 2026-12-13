using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Docs;

/// <summary>
/// Runs the export helper that rewrites the links to the formula file (<see cref="FormulaFilePublicationTests"/>). It starts PowerShell, so it
/// is slow and runs alone; the checks that only read files stay in the fast loop.
/// </summary>
[Collection("ChildProcess")]
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class FormulaLinkRewriteTests
{
    private const string PublishedLinkTarget = "](formula_code_reference_policy.md#x";

    private static readonly Lazy<string> RepositoryRoot = new(TestRepositoryRoot.Find);

    [Fact]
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
                "Show '](../Github/ChartPatterns/a.md' 'docs\\ReferenceManual\\09_indicator_catalog.md'",
                "Show '](Github/ChartPatterns/a.md' 'docs\\DRAWING_TOOLS_GUIDE.md'",
                "Show '](Github/ChartPatterns/a.md' 'docs\\MCP\\README.md'",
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
                "](../ChartPatterns/a.md",
                "](ChartPatterns/a.md",
                "](Github/ChartPatterns/a.md",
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
