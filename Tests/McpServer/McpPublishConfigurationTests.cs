using System;
using System.IO;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class McpPublishConfigurationTests
{
    private static readonly Lazy<string> RepoRoot = new(TestRepositoryRoot.Find);

    [Theory]
    [InlineData(".github/workflows/publish-dev.yml")]
    [InlineData(".github/workflows/publish-release.yml")]
    public void GitHubWorkflowIncludesMcpServerCommandReference(string workflowPath)
    {
        string fullPath = Path.Combine(RepoRoot.Value, workflowPath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Workflow file not found: {workflowPath}");
        string content = File.ReadAllText(fullPath);
        Assert.Contains("Ensure MCP Server Command Reference in publish output", content, StringComparison.Ordinal);
        Assert.Contains("docs/MCP_SERVER_COMMAND_REFERENCE.md", content, StringComparison.Ordinal);
        Assert.Contains("Verified docs/MCP_SERVER_COMMAND_REFERENCE.md in publish directory.", content, StringComparison.Ordinal);
        Assert.Contains("Ensure MCP Tool Documentation in publish output", content, StringComparison.Ordinal);
        Assert.Contains("docs/MCP", content, StringComparison.Ordinal);
        Assert.Contains("Verified docs/MCP in publish directory.", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseWorkflowPublishesTheFormulaFileNextToTheSpecificationDocuments()
    {
        string content = File.ReadAllText(Path.Combine(RepoRoot.Value, ".github", "workflows", "publish-release.yml"));
        Assert.Contains("Ensure specification documents in publish output", content, StringComparison.Ordinal);
        Assert.Contains("docs/API_SPECIFICATION.md", content, StringComparison.Ordinal);
        Assert.Contains("docs/indicators_formulas.md", content, StringComparison.Ordinal);
        Assert.Contains("Source = \"docs/formula_code_reference_policy.md\"; Dest = (Join-Path $docsDest \"formula_code_reference_policy.md\")", content, StringComparison.Ordinal);
        Assert.Contains("Verified docs/API_SPECIFICATION.md, docs/indicators_formulas.md and docs/formula_code_reference_policy.md in publish directory.", content, StringComparison.Ordinal);
        Assert.DoesNotContain("docs/SKILL", content, StringComparison.Ordinal);
        Assert.DoesNotContain("$skillDest", content, StringComparison.Ordinal);
        Assert.DoesNotContain("docs/ja/API_SPECIFICATION.md", content, StringComparison.Ordinal);
    }

    [Fact]
    public void McpServerProject_IncludesDocsMcp()
    {
        string csproj = File.ReadAllText(Path.Combine(RepoRoot.Value, "StockAnalyzer.McpServer", "StockAnalyzer.McpServer.csproj"));
        Assert.Contains(@"..\docs\MCP\**\*.md", csproj, StringComparison.Ordinal);
        Assert.Contains("CopyToPublishDirectory", csproj, StringComparison.Ordinal);
    }
}

public sealed class McpPublishPrivateReleaseTests
{
    [PrerequisiteFact]
    public void OssExportScript_IncludesDocsMcp()
    {
        string ossScriptPath = TestPrerequisites.EnsurePrivateRepositoryFileOrSkip(
            ".agent", "skills", "sa_release_file", "scripts", "prepare_oss_files.ps1");
        string ossScript = File.ReadAllText(ossScriptPath);
        Assert.Contains(@"docs\MCP", ossScript, StringComparison.Ordinal);
        Assert.Contains("$mcpDocsDirName = \"MCP\"", ossScript, StringComparison.Ordinal);
    }
}
