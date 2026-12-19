using System;
using System.IO;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

internal static class McpParityDocuments
{
    internal const string IntegrationName = "SA_AI_INTEGRATION.md";
    internal const string CommandReferenceName = "MCP_SERVER_COMMAND_REFERENCE.md";
    internal static string IntegrationPath => Path.Combine(TestRepositoryRoot.Find(), "docs", IntegrationName);
    internal static string CommandReferencePath => Path.Combine(TestRepositoryRoot.Find(), "docs", CommandReferenceName);

    internal static string? SkipReasonIfAbsent(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return null;
        }
        catch (FileNotFoundException)
        {
            return MissingReason(path);
        }
        catch (DirectoryNotFoundException)
        {
            // If a file blocks the directory path, or the path could not be inspected, let the actual read fail.
            return HasDirectoryAncestorWithoutObstruction(Path.GetDirectoryName(path)) ? MissingReason(path) : null;
        }
        catch (IOException)
        {
            return null; // Discovery should not turn read or other I/O errors into a skip.
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool HasDirectoryAncestorWithoutObstruction(string? parent)
    {
        while (parent is not null)
        {
            try { return (File.GetAttributes(parent) & FileAttributes.Directory) != 0; }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            parent = Path.GetDirectoryName(parent);
        }

        return false;
    }

    private static string MissingReason(string path)
        => $"Optional Integration document is not present: {path}.";
}

// xUnit 2.5.3 reads FactAttribute.Skip at discovery. Unsupported/read errors must reach the test body, not disappear at discovery.
[AttributeUsage(AttributeTargets.Method)]
internal sealed class OptionalIntegrationDocumentFactAttribute : FactAttribute
{
    public OptionalIntegrationDocumentFactAttribute()
    {
        string path;
        try { path = McpParityDocuments.IntegrationPath; }
        catch (InvalidOperationException) { return; } // The body will report that the repository root cannot be found.
        Skip = McpParityDocuments.SkipReasonIfAbsent(path);
    }
}
