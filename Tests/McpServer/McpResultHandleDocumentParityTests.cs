using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Guarantees parity between <see cref="McpResultHandleStore.MaxHandles"/> and the documented
/// result-handle capacity in the MCP reference docs.
/// </summary>
public sealed class McpResultHandleDocumentParityTests
{
    private static readonly Regex MaxHandlesPhraseRegex = new(
        @"active in-memory symbol result handles \(max (\d+)\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static TheoryData<string> DocumentPaths => new()
    {
        "docs/MCP/tools/sa_list_result_handles.md",
        "docs/MCP/README.md",
        "docs/MCP_SERVER_COMMAND_REFERENCE.md",
    };

    [Theory]
    [MemberData(nameof(DocumentPaths))]
    public void DocumentedMaxHandles_MatchesRuntimeMaxHandles(string relativePath)
    {
        string root = TestRepositoryRoot.Find();
        string fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Documentation file not found: {relativePath} ({fullPath})");

        string content = File.ReadAllText(fullPath);
        MatchCollection matches = MaxHandlesPhraseRegex.Matches(content);

        Assert.True(
            matches.Count == 1,
            $"Expected exactly 1 match for \"{MaxHandlesPhraseRegex}\" in {relativePath}, found {matches.Count}.");

        int documentedLimit = int.Parse(matches[0].Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(
            documentedLimit == McpResultHandleStore.MaxHandles,
            $"Documented result-handle limit in {relativePath} is {documentedLimit}, expected {McpResultHandleStore.MaxHandles}.");
    }

    [Fact]
    public void CommandReferenceReturnFieldMaxHandles_MatchesRuntimeMaxHandles()
    {
        const string relativePath = "docs/MCP_SERVER_COMMAND_REFERENCE.md";
        string root = TestRepositoryRoot.Find();
        string fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Documentation file not found: {relativePath} ({fullPath})");

        string content = File.ReadAllText(fullPath);
        MatchCollection matches = Regex.Matches(content, @"`maxHandles` \(`(\d+)`\)");

        Assert.True(
            matches.Count == 1,
            $"Expected exactly 1 match for `maxHandles` (`N`) in {relativePath}, found {matches.Count}.");

        int documentedLimit = int.Parse(matches[0].Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(
            documentedLimit == McpResultHandleStore.MaxHandles,
            $"Documented Return Fields maxHandles in {relativePath} is {documentedLimit}, expected {McpResultHandleStore.MaxHandles}.");
    }
}
