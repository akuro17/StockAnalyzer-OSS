using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.Search.Indexing;

namespace StockAnalyzer.McpServer.CommandLine;

/// <summary>
/// Thin CLI runner for --import-search-knowledge and --rebuild-search-index.
/// Strictly delegates all file I/O to StockAnalyzer.Core to preserve McpServerSurfaceGuardTests.
/// </summary>
internal static class SearchMaintenanceCliRunner
{
    internal static async Task<int> RunWithConsoleCancellationAsync(
        Stream output,
        TextWriter stderr,
        Func<TextWriter, TextWriter, CancellationToken, Task<int>> run,
        CancellationToken cancellationToken = default)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        void OnCancel(object? sender, ConsoleCancelEventArgs args)
        {
            args.Cancel = true;
            cancellation.Cancel();
        }

        Console.CancelKeyPress += OnCancel;
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            using var stdout = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true)
            {
                NewLine = "\n",
            };
            return await run(stdout, stderr, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            await stderr.WriteLineAsync("Search maintenance cancelled.").ConfigureAwait(false);
            return McpCommandLine.ExitInitializationFailed;
        }
        finally
        {
            Console.CancelKeyPress -= OnCancel;
        }
    }

    public static async Task<int> RunImportAsync(
        ImportSearchKnowledgeCliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken,
        string? baseDirectory = null)
    {
        var (dataRoot, exitCode) = await ResolveDataRootAsync(stderr, baseDirectory).ConfigureAwait(false);
        if (dataRoot is null)
        {
            return exitCode;
        }

        string searchDir = SearchStoreWriteLease.GetSearchRoot(dataRoot);

        var layer = string.Equals(options.Layer, "override", StringComparison.Ordinal)
            ? KnowledgeLayerScope.Override
            : KnowledgeLayerScope.Base;

        var service = new KnowledgeImportService();
        KnowledgeSafeImportResult result = await service.ImportSafelyAsync(
            new KnowledgeSafeImportRequest(
                SearchDirectory: searchDir,
                Kind: options.Kind,
                InputPath: options.InputPath,
                Layer: layer,
                SeedCompanyMaster: options.SeedCompanyMaster,
                MinRows: options.MinRows,
                DryRun: options.DryRun,
                AllowEmptyReplacement: options.AllowEmptyReplacement,
                InputFormat: options.InputFormat),
            cancellationToken).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            await stderr.WriteLineAsync(result.ErrorMessage ?? "Knowledge import failed.").ConfigureAwait(false);
            return McpCommandLine.ExitInitializationFailed;
        }

        var summary = new Dictionary<string, object>
        {
            ["status"] = "ok",
            ["dryRun"] = result.DryRun,
            ["importedRowCounts"] = result.ImportedRowCounts,
        };
        if (result.BackupFileName is not null) summary["backupFileName"] = result.BackupFileName;
        string json = JsonSerializer.Serialize(summary);
        await stdout.WriteLineAsync(json).ConfigureAwait(false);
        return McpCommandLine.ExitOk;
    }

    public static async Task<int> RunRebuildAsync(
        RebuildSearchIndexCliOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken,
        string? baseDirectory = null)
    {
        var (dataRoot, exitCode) = await ResolveDataRootAsync(stderr, baseDirectory).ConfigureAwait(false);
        if (dataRoot is null)
        {
            return exitCode;
        }

        var service = new SearchIndexRebuildService();
        SearchIndexRebuildResult result = await service.RebuildAsync(
            new SearchIndexRebuildRequest(dataRoot, options.Force),
            cancellationToken).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            await stderr.WriteLineAsync(result.ErrorMessage ?? "Search index rebuild failed.").ConfigureAwait(false);
            return McpCommandLine.ExitInitializationFailed;
        }

        if (options.Json)
        {
            string json = JsonSerializer.Serialize(new
            {
                status = "ok",
                metadataIndexStatus = result.Rebuilt ? "rebuilt" : "unchanged",
                metadataRecordCount = result.MetadataRecordCount,
                metadataFingerprint = result.MetadataFingerprint,
                updatedMentionEntityCount = result.UpdatedMentionEntityCount
            });
            await stdout.WriteLineAsync(json).ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync(result.Rebuilt ? "Search index rebuilt successfully." : "Search index is already current.").ConfigureAwait(false);
        }

        return McpCommandLine.ExitOk;
    }

    // These maintenance paths only consume the data-root configuration, not stdio or tool limits.
    private static async Task<(string? DataRoot, int ExitCode)> ResolveDataRootAsync(TextWriter stderr, string? baseDirectory)
    {
        try
        {
            return (PathDiscovery.ResolveDataRootWithoutCreating(baseDirectory), McpCommandLine.ExitOk);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or PathTooLongException)
        {
            await stderr.WriteLineAsync("Invalid search maintenance data-root configuration.").ConfigureAwait(false);
            return (null, McpCommandLine.ExitInvalidConfiguration);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await stderr.WriteLineAsync("Search maintenance data root is unavailable.").ConfigureAwait(false);
            return (null, McpCommandLine.ExitInitializationFailed);
        }
    }
}