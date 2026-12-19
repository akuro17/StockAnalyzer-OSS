using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class PythonSyncOutcomeTests
{
    private static readonly string[] Targets = { "AAA", "BAD", "OLD", "BBB" };
    private static JsonObject Document() => JsonNode.Parse("""
        {"schema":"stockanalyzer.daily-sync","version":1,"invocation":"test","complete":true,
         "targets":["AAA","BAD","OLD","BBB"],"results":[
         {"symbol":"AAA","status":"Published","invalidCount":0,"reasons":[]},
         {"symbol":"BAD","status":"RejectedInvalidVendorData","invalidCount":2,"reasons":["NegativeVolume"]},
         {"symbol":"OLD","status":"NoUpdate","invalidCount":0,"reasons":[]},
         {"symbol":"BBB","status":"Published","invalidCount":0,"reasons":[]}]}
        """)!.AsObject();

    private static PythonSyncReport Read(JsonObject document, int exit = 1, bool daily = true)
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "terminal.json");
        File.WriteAllText(path, document.ToJsonString());
        return PythonSyncOutcome.Read(path, "test", Targets, exit, daily);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("sa-l10-outcome-test-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(true);
    }

    private sealed class Generator : ITimeFrameParquetGenerator
    {
        internal List<string?> Symbols { get; } = new();
        internal Func<string?, CancellationToken, int> Run { get; set; } = (_, _) => 0;
        public Task<int> GenerateAsync(string? symbol = null, CancellationToken cancellationToken = default)
        {
            Symbols.Add(symbol);
            return Task.FromResult(Run(symbol, cancellationToken));
        }
        public Task<bool> GenerateForSymbolAsync(string symbol, IReadOnlyList<CandleData> dailyBars, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    [Fact]
    public async Task MixedTerminal_DerivesEveryExplicitPublicationOnce_ThenFailsTyped()
    {
        var generator = new Generator();
        await using var service = new PythonService(new PythonIpcTestSettingsBase(), timeframeGenerator: generator);
        var error = await Assert.ThrowsAsync<PythonSyncRejectedException>(() =>
            service.CompleteUpdateOutcomeAsync(Read(Document()), null, null, CancellationToken.None));
        Assert.Equal(new[] { "AAA", "BBB" }, generator.Symbols);
        Assert.Equal(new[] { "BAD" }, error.RejectedSymbols);
        Assert.Empty(error.GenerationFailures);
    }

    [Fact]
    public async Task AllRejected_DerivesNone()
    {
        var d = Document();
        foreach (var item in d["results"]!.AsArray())
        {
            item!["status"] = "RejectedInvalidVendorData";
            item["invalidCount"] = 1;
            item["reasons"] = new JsonArray("NonPositivePrice");
        }
        var generator = new Generator();
        await using var service = new PythonService(new PythonIpcTestSettingsBase(), timeframeGenerator: generator);
        await Assert.ThrowsAsync<PythonSyncRejectedException>(() => service.CompleteUpdateOutcomeAsync(Read(d), null, null, CancellationToken.None));
        Assert.Empty(generator.Symbols);
    }

    [Fact]
    public async Task GenerationFailureIsDistinct_DoesNotReplayOrMaskRejection()
    {
        var generator = new Generator { Run = (s, _) => s == "AAA" ? 1 : 0 };
        await using var service = new PythonService(new PythonIpcTestSettingsBase(), timeframeGenerator: generator);
        var error = await Assert.ThrowsAsync<PythonSyncRejectedException>(() =>
            service.CompleteUpdateOutcomeAsync(Read(Document()), "AAA,BAD,OLD,BBB", null, CancellationToken.None));
        Assert.Equal(new[] { "AAA", "BBB" }, generator.Symbols);
        Assert.Single(error.GenerationFailures);
        Assert.Contains("AAA", error.GenerationFailures[0]);
    }

    [Fact]
    public async Task CancellationBeforeOrBetweenDerivedSymbols_StartsNoFurtherGeneration()
    {
        using var cts = new CancellationTokenSource();
        var generator = new Generator { Run = (_, _) => { cts.Cancel(); return 0; } };
        await using var service = new PythonService(new PythonIpcTestSettingsBase(), timeframeGenerator: generator);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.CompleteUpdateOutcomeAsync(Read(Document()), null, null, cts.Token));
        Assert.Equal(new[] { "AAA" }, generator.Symbols);
        generator.Symbols.Clear();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.CompleteUpdateOutcomeAsync(Read(Document()), null, null, cts.Token));
        Assert.Empty(generator.Symbols);
    }

    [Theory]
    [InlineData("version")][InlineData("schema")][InlineData("stale")][InlineData("incomplete")]
    [InlineData("duplicate")][InlineData("unknown")][InlineData("count")][InlineData("reason")]
    [InlineData("status")][InlineData("targets")][InlineData("terminal")][InlineData("route")]
    [InlineData("wrongtype")][InlineData("exit")]
    public void MalformedOrAmbiguousReports_AreFatalAndNotRetryable(string fault)
    {
        var d = Document();
        switch (fault)
        {
            case "version": d["version"] = 2; break;
            case "schema": d["schema"] = "other"; break;
            case "stale": d["invocation"] = "old"; break;
            case "terminal": d["complete"] = false; break;
            case "incomplete": d["results"]!.AsArray().RemoveAt(3); break;
            case "duplicate": d["results"]![1]!["symbol"] = "AAA"; break;
            case "unknown": d["results"]![0]!["symbol"] = "EVIL"; break;
            case "count": d["results"]![1]!["invalidCount"] = 0; break;
            case "reason": d["results"]![1]!["reasons"] = new JsonArray("unknown"); break;
            case "status": d["results"]![0]!["status"] = "MaybeSuccess"; break;
            case "targets": d["targets"]![1] = "EVIL"; break;
            case "route": d["results"]![0]!["status"] = "MetadataOnly"; break;
            case "wrongtype": d["results"]![1]!["invalidCount"] = true; break;
        }
        var exception = Assert.Throws<PythonSyncOutcomeException>(() => Read(d, fault == "exit" ? 0 : 1));
        Assert.IsNotType<IOException>(exception);
        Assert.IsNotType<InvalidOperationException>(exception);
    }

    [Theory]
    [InlineData("missing")][InlineData("truncated")][InlineData("duplicateProperty")][InlineData("oversized")]
    public void MissingOrCorruptTransport_IsFatal(string fault)
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "terminal.json");
        string raw = Document().ToJsonString();
        if (fault == "truncated") raw = raw[..^5];
        if (fault == "duplicateProperty") raw = raw.Replace("\"version\":1", "\"version\":1,\"version\":1");
        if (fault == "oversized") raw += new string(' ', 100_000);
        if (fault != "missing") File.WriteAllText(path, raw);
        Assert.Throws<PythonSyncOutcomeException>(() => PythonSyncOutcome.Read(path, "test", Targets, 1, true));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task CompleteSuccess_PreservesExistingGenerationRoute(bool metadataOnly)
    {
        var d = Document();
        foreach (var item in d["results"]!.AsArray())
        {
            item!["status"] = metadataOnly ? "MetadataOnly" : "Published";
            item["invalidCount"] = 0;
            item["reasons"] = new JsonArray();
        }
        var generator = new Generator();
        await using var service = new PythonService(new PythonIpcTestSettingsBase(), timeframeGenerator: generator);
        await service.CompleteUpdateOutcomeAsync(Read(d, 0, !metadataOnly), null, null, CancellationToken.None);
        Assert.Single(generator.Symbols);
        Assert.Null(generator.Symbols[0]);
    }

    [Fact]
    public void SnapshotCanonicalizesDeduplicatesAndUsesExistingConfigFallback()
    {
        using var directory = new TemporaryDirectory();
        Assert.Equal(new[] { "AAA", "7203-T", "BRK-B" }, PythonSyncOutcome.SnapshotTargets("aaa,AAA,7203,BRK.B", directory.Path));
        Assert.Equal(new[] { "^GSPC" }, PythonSyncOutcome.SnapshotTargets(null, directory.Path));
        File.WriteAllText(Path.Combine(directory.Path, "tickers.json"), "[\"aaa\",\"AAA\",null,3,\"../bad\"]");
        Assert.Equal(new[] { "AAA" }, PythonSyncOutcome.SnapshotTargets(null, directory.Path));
    }

    [Fact]
    public void OriginalSyncSessionConfigPositionalContractAndInitOnlyTrimRemainIndependent()
    {
        var options = new SyncSessionConfig(true, false, true, false, 1m, 2m, 5, true, false) { TrimLatestBarsCount = 4 };
        var (daily, metadata, auto, history, min, max, years, force, impute) = options;
        Assert.Equal((true, false, true, false, 1m, 2m, 5, true, false), (daily, metadata, auto, history, min, max, years, force, impute));
        Assert.Equal(4, options.TrimLatestBarsCount);
        Assert.Equal(0, new SyncSessionConfig(true, false, true, false, 1m, 2m, 5).TrimLatestBarsCount);
    }

    [Fact]
    public void OwnedStagesAreExactInvocationPathsInTheActualDailyAndMetadataVolumes()
    {
        using var directory = new TemporaryDirectory();
        string scripts = Path.Combine(directory.Path, "StockAnalyzer.Python");
        const string id = "0123456789abcdef0123456789abcdef";
        Assert.Equal(new[]
        {
            Path.Combine(directory.Path, "Data", "Daily", $".sa-sync-{id}-daily.tmp"),
            Path.Combine(directory.Path, "Data", "Metadata", $".sa-sync-{id}-range.tmp"),
            Path.Combine(directory.Path, "Data", "Metadata", $".sa-sync-{id}-forced.tmp")
        }, PythonSyncOutcome.OwnedStagePaths(scripts, null, id));
        Assert.Equal(new[]
        {
            Path.Combine(directory.Path, "override", "Daily", $".sa-sync-{id}-daily.tmp"),
            Path.Combine(directory.Path, "override", "Metadata", $".sa-sync-{id}-range.tmp"),
            Path.Combine(directory.Path, "Data", "Metadata", $".sa-sync-{id}-forced.tmp")
        }, PythonSyncOutcome.OwnedStagePaths(scripts, Path.Combine("..", "override", "Daily"), id));
        Assert.Throws<ArgumentException>(() => PythonSyncOutcome.OwnedStagePaths(scripts, null, "../elsewhere"));
    }


    [Fact]
    public async Task UnclaimedReservationIsFencedAtomicallyBeforeAnyStageCleanup()
    {
        using var directory = new TemporaryDirectory();
        string pending = Path.Combine(directory.Path, PythonSyncOutcome.StageReservation);
        File.WriteAllText(pending, "");
        Assert.True(await PythonSyncOutcome.TryCloseOwnedStagesAsync(directory.Path, TimeSpan.FromSeconds(1)));
        Assert.False(File.Exists(pending));
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task LiveWriterPidAndMalformedEvidenceNeverAuthorizeCleanup()
    {
        using var directory = new TemporaryDirectory();
        string pid = Path.Combine(directory.Path, PythonSyncOutcome.StageProcessId);
        File.WriteAllText(pid, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.False(await PythonSyncOutcome.TryCloseOwnedStagesAsync(directory.Path, TimeSpan.FromMilliseconds(10)));
        File.WriteAllText(pid, "malformed");
        Assert.False(await PythonSyncOutcome.TryCloseOwnedStagesAsync(directory.Path, TimeSpan.FromSeconds(1)));
        Assert.True(File.Exists(pid));
    }


    [Fact]
    public async Task ConfirmedWriterFenceCleansOnlyExactInvocationStagesAndPrivateTransfer()
    {
        using var directory = new TemporaryDirectory();
        var invocation = Directory.CreateDirectory(Path.Combine(directory.Path, "private"));
        var childTransfer = invocation.CreateSubdirectory("child-transfer");
        File.WriteAllText(Path.Combine(childTransfer.FullName, "unfinished.json"), "private");
        File.WriteAllText(Path.Combine(invocation.FullName, PythonSyncOutcome.StageReservation), "");
        string[] stages = PythonSyncOutcome.OwnedStagePaths(Path.Combine(directory.Path, "scripts"),
            Path.Combine(directory.Path, "override", "Daily"), "0123456789abcdef0123456789abcdef");
        foreach (string stage in stages)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stage)!);
            File.WriteAllText(stage, "invocation owns this");
        }
        string active = Path.Combine(directory.Path, "override", "Daily", "AAA.parquet");
        string unrelated = Path.Combine(directory.Path, "Data", "Metadata", ".other-sync.tmp");
        File.WriteAllText(active, "active");
        File.WriteAllText(unrelated, "other");
        Assert.True(await PythonSyncOutcome.TryCloseOwnedStagesAsync(invocation.FullName, TimeSpan.FromSeconds(1)));
        var errors = new List<Exception>();
        PythonSyncOutcome.DeleteOwnedArtifacts(invocation, stages, errors.Add);
        Assert.Empty(errors);
        Assert.False(Directory.Exists(invocation.FullName));
        Assert.All(stages, stage => Assert.False(File.Exists(stage)));
        Assert.Equal("active", File.ReadAllText(active));
        Assert.Equal("other", File.ReadAllText(unrelated));
    }

}
