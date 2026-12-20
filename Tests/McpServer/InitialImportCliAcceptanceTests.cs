using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.Core.Services.Search.Indexing;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class InitialImportCliAcceptanceTests
{
    [Fact]
    public void Parse_ImportSearchKnowledge_ValidAndInvalidCases()
    {
        McpCommandLineResult ok = McpCommandLine.Parse(new[]
        {
            McpCommandLine.ImportSearchKnowledgeToken,
            "--kind", "relations",
            "--input", "relations.jsonl",
            "--layer", "base",
            "--min-rows", "1",
            "--dry-run"
        });
        var cmd = Assert.IsType<McpCommand.ImportSearchKnowledge>(ok.Command);
        Assert.Equal("relations", cmd.Options.Kind);
        Assert.Equal("relations.jsonl", cmd.Options.InputPath);
        Assert.Equal("base", cmd.Options.Layer);
        Assert.Equal(1, cmd.Options.MinRows);
        Assert.True(cmd.Options.DryRun);

        // Missing --kind
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[] { McpCommandLine.ImportSearchKnowledgeToken }).Command);

        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[]
        {
            McpCommandLine.ImportSearchKnowledgeToken, "--kind", "relations"
        }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[]
        {
            McpCommandLine.ImportSearchKnowledgeToken, "--kind", "unknown", "--input", "relations.jsonl"
        }).Command);
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[]
        {
            McpCommandLine.ImportSearchKnowledgeToken, "--kind", "relations", "--input", "relations.jsonl", "--layer", "effective"
        }).Command);
        Assert.Equal(64, McpCommandLine.ExitInvalidUsage);

        // Mutually exclusive with MCP flags
        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[]
        {
            McpCommandLine.ImportSearchKnowledgeToken, "--kind", "relations", "--toolset", "core"
        }).Command);
    }

    [Fact]
    public void Parse_RebuildSearchIndex_ValidAndInvalidCases()
    {
        McpCommandLineResult ok = McpCommandLine.Parse(new[]
        {
            McpCommandLine.RebuildSearchIndexToken,
            "--force",
            "--json"
        });
        var cmd = Assert.IsType<McpCommand.RebuildSearchIndex>(ok.Command);
        Assert.True(cmd.Options.Force);
        Assert.True(cmd.Options.Json);

        Assert.IsType<McpCommand.Invalid>(McpCommandLine.Parse(new[]
        {
            McpCommandLine.RebuildSearchIndexToken, "--help"
        }).Command);
    }

    [Fact]
    public async Task ImportCsv_CliAndAnotherProcessRespectSameExclusiveLeaseAndDoNotPublishOnContention()
    {
        string scratch = TestDataIsolationBootstrap.NewTempDirectory("TestSearchImportProcess");
        string search = SearchStoreWriteLease.GetSearchRoot(scratch);
        Directory.CreateDirectory(search);
        string input = Path.Combine(scratch, "relations.csv");
        string marker = Path.Combine(search, SearchStoreWriteLease.LockFileName);
        string target = Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsFileName);
        const string header = "from_entity_id,to_entity_id,relation_type,value,value_unit,as_of,source\n";
        await File.WriteAllTextAsync(input, header + "A,B,supplier,25,percent,2026-12-01,test\n");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            async Task<(int Exit, string Output, string Error)> RunCli()
            {
                using Process child = McpServerHostTests.StartIsolatedServer(scratch,
                    McpCommandLine.ImportSearchKnowledgeToken, "--kind", "relations", "--input", input);
                child.StandardInput.Close();
                Task<string> output = child.StandardOutput.ReadToEndAsync(deadline.Token);
                await child.WaitForExitAsync(deadline.Token);
                return (child.ExitCode, await output, await McpServerHostTests.ErrorOutputAsync(child));
            }

            using (var heldByParent = new FileStream(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var refused = await RunCli();
                Assert.Equal(1, refused.Exit);
                Assert.Equal(string.Empty, refused.Output);
                Assert.Contains("SEARCH_STORE_BUSY", refused.Error);
                Assert.Equal(new[] { marker }, Directory.EnumerateFiles(search));
            }

            var imported = await RunCli();
            Assert.Equal(0, imported.Exit);
            Assert.Equal(string.Empty, imported.Error);
            using (JsonDocument output = JsonDocument.Parse(imported.Output))
            {
                Assert.Equal(1, output.RootElement.GetProperty("importedRowCounts").GetProperty("relations").GetInt32());
            }

            byte[] original = await File.ReadAllBytesAsync(target);
            if (OperatingSystem.IsWindows())
            {
                // The holder touches only this unique scratch lock, never a real Data directory.
                var start = new ProcessStartInfo("pwsh")
                {
                    RedirectStandardInput = true, RedirectStandardOutput = true,
                    RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                };
                start.ArgumentList.Add("-NoProfile");
                start.ArgumentList.Add("-NonInteractive");
                start.ArgumentList.Add("-Command");
                start.ArgumentList.Add("$f=[IO.File]::Open($env:SA_SCRATCH_LOCK,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None); try {[Console]::WriteLine('LOCKED'); [void][Console]::ReadLine()} finally {$f.Dispose()}");
                start.Environment["SA_SCRATCH_LOCK"] = marker;
                using Process childHolder = Process.Start(start)!;
                try
                {
                    Assert.Equal("LOCKED", await childHolder.StandardOutput.ReadLineAsync(deadline.Token));
                    var blocked = await new KnowledgeImportService().ImportAsync(new(search, "relations", input), deadline.Token);
                    Assert.True(blocked.IsBusy);
                    Assert.Equal(original, await File.ReadAllBytesAsync(target, deadline.Token));
                    Assert.Equal(new[] { target, marker }.OrderBy(item => item, StringComparer.Ordinal),
                        Directory.EnumerateFiles(search).OrderBy(item => item, StringComparer.Ordinal));
                }
                finally
                {
                    childHolder.StandardInput.Close();
                    await childHolder.WaitForExitAsync(deadline.Token);
                }
            }
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public async Task RebuildCli_PersistsTypedEmptyIndexAndDistinguishesForceFromUnchanged()
    {
        string scratch = TestDataIsolationBootstrap.NewTempDirectory("TestSearchIndexMaintenanceCli");
        string metadata = Path.Combine(scratch, "Metadata");
        Directory.CreateDirectory(metadata);
        try
        {
            async Task<JsonDocument> Invoke(bool force)
            {
                string[] args = force
                    ? new[] { McpCommandLine.RebuildSearchIndexToken, "--json", "--force" }
                    : new[] { McpCommandLine.RebuildSearchIndexToken, "--json" };
                using Process child = McpServerHostTests.StartIsolatedServer(scratch, args);
                child.StandardInput.Close();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                Task<string> output = child.StandardOutput.ReadToEndAsync(timeout.Token);
                await child.WaitForExitAsync(timeout.Token);
                string error = await McpServerHostTests.ErrorOutputAsync(child);
                Assert.True(child.ExitCode == 0, error);
                Assert.Empty(error);
                return JsonDocument.Parse(await output);
            }

            using JsonDocument first = await Invoke(false);
            Assert.Equal("rebuilt", first.RootElement.GetProperty("metadataIndexStatus").GetString());
            Assert.Equal(0, first.RootElement.GetProperty("metadataRecordCount").GetInt32());
            Assert.Equal(0, first.RootElement.GetProperty("updatedMentionEntityCount").GetInt32());
            using JsonDocument second = await Invoke(false);
            Assert.Equal("unchanged", second.RootElement.GetProperty("metadataIndexStatus").GetString());
            using JsonDocument force = await Invoke(true);
            Assert.Equal("rebuilt", force.RootElement.GetProperty("metadataIndexStatus").GetString());
            Assert.Equal(first.RootElement.GetProperty("metadataFingerprint").GetString(),
                force.RootElement.GetProperty("metadataFingerprint").GetString());
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MaintenanceConsoleDispatch_ReturnsFailureWithoutSuccessOnCancellation(bool cancelBeforeDispatch)
    {
        using var cancellation = new CancellationTokenSource();
        using var stdout = new MemoryStream();
        using var stderr = new StringWriter();
        bool dispatched = false;
        if (cancelBeforeDispatch) cancellation.Cancel();

        int exit = await SearchMaintenanceCliRunner.RunWithConsoleCancellationAsync(stdout, stderr,
            (_, _, token) =>
            {
                dispatched = true;
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The operation did not receive cancellation.");
            }, cancellation.Token);

        Assert.Equal(!cancelBeforeDispatch, dispatched);
        Assert.Equal(McpCommandLine.ExitInitializationFailed, exit);
        Assert.Equal(0L, stdout.Length);
        Assert.Equal("Search maintenance cancelled." + stderr.NewLine, stderr.ToString());
    }

    [Fact]
    public async Task MaintenanceRunner_DistinguishesSuccessRuntimeFailureAndInvalidConfiguration()
    {
        string root = Path.Combine(Path.GetTempPath(), "sa-search-maintenance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string dataRoot = Path.Combine(root, "Data");
            Directory.CreateDirectory(dataRoot);
            string input = Path.Combine(root, "relations.jsonl");
            await File.WriteAllTextAsync(input, string.Empty);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var options = new ImportSearchKnowledgeCliOptions("relations", input, "base", false, 0, false);

            Assert.Equal(1, await SearchMaintenanceCliRunner.RunRebuildAsync(new(true, true), stdout, stderr, CancellationToken.None, root));
            Assert.Empty(stdout.ToString());
            Assert.Contains("Metadata directory does not exist", stderr.ToString());
            Assert.Empty(Directory.EnumerateFileSystemEntries(dataRoot));
            stderr.GetStringBuilder().Clear();

            Assert.Equal(1, await SearchMaintenanceCliRunner.RunImportAsync(options with { Kind = "all" }, stdout, stderr, CancellationToken.None, root));
            Assert.Empty(stdout.ToString());
            Assert.Contains("not supported", stderr.ToString());
            Assert.Empty(Directory.EnumerateFileSystemEntries(dataRoot));
            stderr.GetStringBuilder().Clear();

            Assert.Equal(2, await SearchMaintenanceCliRunner.RunRebuildAsync(new(false, false), stdout, stderr, CancellationToken.None, root + "\0"));
            Assert.Empty(stdout.ToString());
            Assert.Contains("Invalid", stderr.ToString());
            Assert.Empty(Directory.EnumerateFileSystemEntries(dataRoot));
            stderr.GetStringBuilder().Clear();

            Assert.Equal(0, await SearchMaintenanceCliRunner.RunImportAsync(options with { DryRun = true, AllowEmptyReplacement = true }, stdout, stderr, CancellationToken.None, root));
            using var json = JsonDocument.Parse(stdout.ToString());
            Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
            Assert.True(json.RootElement.GetProperty("dryRun").GetBoolean());
            Assert.Equal(0, json.RootElement.GetProperty("importedRowCounts").GetProperty("relations").GetInt32());
            Assert.Empty(stderr.ToString());
            Assert.Empty(Directory.EnumerateFileSystemEntries(dataRoot));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}