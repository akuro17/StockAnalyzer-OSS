using System.IO;
using System.Text.Json;
using StockAnalyzer.Core.Services.Search.Indexing;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

public sealed class SearchImportSafetyTests : IDisposable
{
    private readonly string _root = TestDataIsolationBootstrap.NewTempDirectory("TestSafeCliImport");

    [Theory]
    [InlineData("--kind", "relations", "--kind", "relations")]
    [InlineData("--input", "a.csv", "--input", "b.csv")]
    [InlineData("--layer", "base", "--layer", "override")]
    [InlineData("--min-rows", "0", "--min-rows", "0")]
    [InlineData("--format", "csv", "--format", "jsonl")]
    [InlineData("--dry-run", "--dry-run", "--kind", "relations")]
    [InlineData("--seed-company-master", "--seed-company-master", "--kind", "relations")]
    [InlineData("--allow-empty-replacement", "--allow-empty-replacement", "--kind", "relations")]
    public void EachFlagMayAppearOnlyOnce(string first, string second, string third, string fourth)
    {
        var parsed = McpCommandLine.Parse([McpCommandLine.ImportSearchKnowledgeToken, first, second, third, fourth]);
        Assert.Contains("Duplicate", Assert.IsType<McpCommand.Invalid>(parsed.Command).Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(64, McpCommandLine.ExitInvalidUsage);
    }

    [Theory]
    [InlineData("--format", "csv,jsonl")]
    [InlineData("--format", "CSV")]
    [InlineData("--format", "--dry-run")]
    [InlineData("--format=csv", "unused")]
    [InlineData("--min-rows", "-1")]
    [InlineData("--allow-empty-replacement", "true")]
    public void InvalidInvocationIsAnArgumentFailure(string flag, string value)
    {
        var parsed = McpCommandLine.Parse([McpCommandLine.ImportSearchKnowledgeToken, "--kind", "relations", "--input", "x", flag, value]);
        Assert.IsType<McpCommand.Invalid>(parsed.Command);
        Assert.Equal(64, McpCommandLine.ExitInvalidUsage);
    }

    [Theory]
    [InlineData("--dry-run")]
    [InlineData("--unrecognized")]
    [InlineData("--allow-empty-replacement")]
    [InlineData("--")]
    [InlineData("-h")]
    [InlineData("/?")]
    public void MissingInputCannotConsumeAnOption(string option)
    {
        var parsed = McpCommandLine.Parse([McpCommandLine.ImportSearchKnowledgeToken, "--kind", "relations", "--input", option]);
        Assert.Contains("Missing value for '--input'", Assert.IsType<McpCommand.Invalid>(parsed.Command).Message);
    }

    [Fact]
    public void ExplicitPathCanNameAnOptionLikeFileWithoutConsumingDryRun()
    {
        var parsed = McpCommandLine.Parse([McpCommandLine.ImportSearchKnowledgeToken, "--kind", "relations", "--input", "./--dry-run", "--dry-run"]);
        var command = Assert.IsType<McpCommand.ImportSearchKnowledge>(parsed.Command);
        Assert.Equal("./--dry-run", command.Options.InputPath);
        Assert.True(command.Options.DryRun);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyWithoutAcknowledgementFailsBeforeAnyStoreWrite(bool dryRun)
    {
        Directory.CreateDirectory(_root);
        string input = Path.Combine(_root, "input.jsonl");
        await File.WriteAllTextAsync(input, "");
        string search = SearchStoreWriteLease.GetSearchRoot(Path.Combine(_root, "Data"));
        var (code, stdout, stderr) = await Run(input, dryRun ? ["--min-rows", "0", "--dry-run"] : ["--min-rows", "0"]);
        Assert.Equal(1, code);
        Assert.Empty(stdout);
        Assert.Contains("--allow-empty-replacement", stderr);
        Assert.False(Directory.Exists(search));
    }

    [Fact]
    public async Task SummaryAddsBasenameOnlyForReplacement()
    {
        Directory.CreateDirectory(_root);
        string input = Path.Combine(_root, "wrong-extension.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(Path.Combine(_root, "Data"));
        string target = Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsFileName);
        const string row = """
            {"from_entity_id":"A","to_entity_id":"B","relation_type":"supplier","value":25.5,"value_unit":"percent","as_of":"2026-12-01","source":"fixture"}
            """;
        await File.WriteAllTextAsync(input, row);
        var wrongParser = await Run(input, "--min-rows", "0");
        Assert.Equal(1, wrongParser.Code);
        Assert.Empty(wrongParser.Stdout);
        Assert.False(Directory.Exists(search));

        var create = await Run(input, "--format", "jsonl", "--min-rows", "0");
        Assert.Equal(0, create.Code);
        Assert.Empty(create.Stderr);
        using var created = JsonDocument.Parse(create.Stdout);
        Assert.Equal("ok", created.RootElement.GetProperty("status").GetString());
        Assert.False(created.RootElement.GetProperty("dryRun").GetBoolean());
        Assert.Equal(1, created.RootElement.GetProperty("importedRowCounts").GetProperty("relations").GetInt32());
        Assert.False(created.RootElement.TryGetProperty("backupFileName", out _));
        byte[] original = await File.ReadAllBytesAsync(target);

        await File.WriteAllTextAsync(input, "");
        var dry = await Run(input, "--format", "jsonl", "--min-rows", "0", "--allow-empty-replacement", "--dry-run");
        Assert.Equal(0, dry.Code);
        Assert.Empty(dry.Stderr);
        using var validated = JsonDocument.Parse(dry.Stdout);
        Assert.True(validated.RootElement.GetProperty("dryRun").GetBoolean());
        Assert.Equal(0, validated.RootElement.GetProperty("importedRowCounts").GetProperty("relations").GetInt32());
        Assert.False(validated.RootElement.TryGetProperty("backupFileName", out _));
        Assert.Equal(original, await File.ReadAllBytesAsync(target));
        Assert.Empty(Directory.GetFiles(search, "*.bak.*"));

        var replace = await Run(input, "--format", "jsonl", "--min-rows", "0", "--allow-empty-replacement");
        Assert.Equal(0, replace.Code);
        Assert.Empty(replace.Stderr);
        using var replaced = JsonDocument.Parse(replace.Stdout);
        Assert.Equal(0, replaced.RootElement.GetProperty("importedRowCounts").GetProperty("relations").GetInt32());
        string name = replaced.RootElement.GetProperty("backupFileName").GetString()!;
        Assert.Equal(Path.GetFileName(name), name);
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(search, name)));
    }

    private async Task<(int Code, string Stdout, string Stderr)> Run(string path, params string[] flags)
    {
        // Existing Data within a unique sandbox keeps the runner on the test's physical root.
        Directory.CreateDirectory(Path.Combine(_root, "Data"));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var parsed = McpCommandLine.Parse([McpCommandLine.ImportSearchKnowledgeToken, "--kind", "relations", "--input", path, .. flags]);
        var options = Assert.IsType<McpCommand.ImportSearchKnowledge>(parsed.Command).Options;
        int code = await SearchMaintenanceCliRunner.RunImportAsync(options, stdout, stderr, CancellationToken.None, _root);
        return (code, stdout.ToString(), stderr.ToString());
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
