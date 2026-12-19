using System;
using System.IO;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class McpParityDocumentPrerequisiteTests
{
    [Fact]
    public void MissingDocumentHasItsAbsolutePathAndReasonWhileExistingDocumentDoesNotSkip()
    {
        WithTempRoot(root =>
        {
            string doc = Path.Combine(root.FullName, McpParityDocuments.IntegrationName);
            string reason = Assert.IsType<string>(McpParityDocuments.SkipReasonIfAbsent(doc));
            Assert.Contains("Optional Integration document is not present", reason, StringComparison.Ordinal);
            Assert.Contains(doc, reason, StringComparison.Ordinal);

            File.WriteAllText(doc, "fixture");
            Assert.Null(McpParityDocuments.SkipReasonIfAbsent(doc));
        });
    }

    [Fact]
    public void GenuinelyAbsentDirectoryAndAFileObstructingTheDirectoryAreDifferent()
    {
        WithTempRoot(root =>
        {
            string docs = Path.Combine(root.FullName, "docs");
            string doc = Path.Combine(docs, McpParityDocuments.IntegrationName);
            Assert.Contains(doc, McpParityDocuments.SkipReasonIfAbsent(doc), StringComparison.Ordinal);

            File.WriteAllText(docs, "not a directory");
            Assert.Null(McpParityDocuments.SkipReasonIfAbsent(doc));
        });
    }

    [Fact]
    public void ADirectoryAtTheDocumentPathIsNotARunnerSkip()
    {
        WithTempRoot(root =>
        {
            string path = root.CreateSubdirectory(McpParityDocuments.IntegrationName).FullName;
            Assert.Null(McpParityDocuments.SkipReasonIfAbsent(path));
            var error = Record.Exception(() => File.ReadAllLines(path));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        });
    }

    private static void WithTempRoot(Action<DirectoryInfo> use)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("sa-parity-");
        try { use(root); }
        finally { root.Delete(recursive: true); }
    }
}
