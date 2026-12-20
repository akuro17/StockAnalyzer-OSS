#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.Search.Indexing;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class KnowledgeImportServiceTests : IDisposable
{
    private readonly string _tempDir = TestDataIsolationBootstrap.NewTempDirectory("TestSearchKnowledgeImport");

    public KnowledgeImportServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    private const string CsvHeader = "from_entity_id,to_entity_id,relation_type,value,value_unit,as_of,source,confidence,evidence_snippet,updated_at_utc\n";
    private const string ValidCsvRow = "A,B,supplier,25.5,percent,2026-12-01,fixture,0.9,\"a, \"\"quoted\"\" line\nnext\",2026-12-01T00:00:00.123456Z\n";

    [Theory]
    [InlineData((KnowledgeLayerScope)(-1))]
    [InlineData((KnowledgeLayerScope)123)]
    public async Task ImportRejectsNonWritableLayersBeforeReadingOrCreatingTheStore(KnowledgeLayerScope layer)
    {
        string input = Path.Combine(_tempDir, "relations.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        var importer = new KnowledgeImportService();

        // An invalid layer takes precedence over input access, even when a file is missing.
        var noInput = await importer.ImportAsync(new(search, "relations", input, Layer: layer));
        Assert.False(noInput.IsSuccess);
        Assert.Contains("layer", noInput.ErrorMessage!, StringComparison.Ordinal);

        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow);
        var validInput = await importer.ImportAsync(new(search, "relations", input, Layer: layer));
        Assert.False(validInput.IsSuccess);
        Assert.Contains("layer", validInput.ErrorMessage!, StringComparison.Ordinal);
        Assert.False(Directory.Exists(search));
    }

    [Fact]
    public async Task StrictCsv_VerifiedBytesPublishOneKindAndReadExactValues()
    {
        string input = Path.Combine(_tempDir, "relations.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        Directory.CreateDirectory(search);
        string unrelated = Path.Combine(search, "unrelated.marker");
        byte[] untouched = { 1, 2, 3 };
        await File.WriteAllBytesAsync(unrelated, untouched);
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var service = new KnowledgeImportService();
        var result = await service.ImportAsync(new(search, "relations", input));
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(1, result.ImportedRowCounts["relations"]);
        Assert.Equal(untouched, await File.ReadAllBytesAsync(unrelated));
        Assert.False(File.Exists(Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsOverrideFileName)));
        Assert.Empty(Directory.EnumerateFiles(search, "*.tmp.*"));
        using var provider = new ParquetKnowledgeSnapshotProvider(search);
        RelationEdge row = Assert.Single((await provider.GetSnapshotAsync()).Relations.BaseRows);
        Assert.Equal(0.255m, row.Value);
        Assert.Equal(0.9m, row.Confidence);
        Assert.Equal("a, \"quoted\" line\nnext", row.EvidenceSnippet);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(1234560), row.UpdatedAtUtc);

        // A valid header-only file may publish a typed empty store only with explicit MinRows = 0.
        await File.WriteAllTextAsync(input, CsvHeader);
        var empty = await service.ImportAsync(new(search, "relations", input, MinRows: 0));
        Assert.True(empty.IsSuccess, empty.ErrorMessage);
        var after = (await provider.GetSnapshotAsync()).Relations;
        Assert.Equal(KnowledgeStoreStatus.Ok, after.EffectiveStatus);
        Assert.Empty(after.BaseRows);
    }

    [Theory]
    [InlineData(KnowledgeLayerScope.Base)]
    [InlineData(KnowledgeLayerScope.Override)]
    public async Task ImportPublishesOnlyTheRequestedWritableLayer(KnowledgeLayerScope layer)
    {
        string input = Path.Combine(_tempDir, "relations.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow);
        var result = await new KnowledgeImportService().ImportAsync(new(search, "relations", input, Layer: layer));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(layer == KnowledgeLayerScope.Base, File.Exists(Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsFileName)));
        Assert.Equal(layer == KnowledgeLayerScope.Override, File.Exists(Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsOverrideFileName)));
    }

    [Theory]
    [InlineData("\"abc\"x,def,supplier,1,jpy,2026-12-01,fixture,1,,2026-12-01T00:00:00Z\n")]
    [InlineData("A,B,supplier,1,jpy,2026-12-01,fixture,1,,2026-12-01T00:00:00Z\n")]
    [InlineData("A,C,supplier,NaN,jpy,2026-12-01,fixture,1,,2026-12-01T00:00:00Z\n")]
    [InlineData("A,C,supplier,10000000000000000000000,jpy,2026-12-01,fixture,1,,2026-12-01T00:00:00Z\n")]
    [InlineData("A,C,supplier,0.1000001,jpy,2026-12-01,fixture,1,,2026-12-01T00:00:00Z\n")]
    [InlineData("A,C,supplier,100.1,percent,2026-12-01,fixture,1,,2026-12-01T00:00:00Z\n")]
    [InlineData("A,C,supplier,1,jpy,2026-02-30,fixture,1,,2026-12-01T00:00:00Z\n")]
    [InlineData("A,C,supplier,1,jpy,2026-12-01,fixture,1,,2026-12-01T00:00:00+09:00\n")]
    public async Task StrictCsv_BadSecondDataRowNeverWritesEvenWithValidFirstRow(string invalid)
    {
        string input = Path.Combine(_tempDir, "relations.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow + invalid);
        KnowledgeImportResult result = await new KnowledgeImportService().ImportAsync(new(search, "relations", input));
        Assert.False(result.IsSuccess);
        Assert.Contains("Record 3:", result.ErrorMessage!);
        Assert.False(Directory.Exists(search));
    }

    [Fact]
    public async Task StrictCsv_RejectsUnsupportedEncodingAndUnknownHeaderBeforeCreatingSearchRoot()
    {
        string input = Path.Combine(_tempDir, "relations.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        var service = new KnowledgeImportService();
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow, Encoding.Unicode);
        Assert.False((await service.ImportAsync(new(search, "relations", input))).IsSuccess);
        await File.WriteAllTextAsync(input, CsvHeader.TrimEnd() + ",not_a_field\n" + ValidCsvRow);
        Assert.False((await service.ImportAsync(new(search, "relations", input))).IsSuccess);
        Assert.False(Directory.Exists(search));
    }

    [Fact]
    public async Task StrictCsv_BusyCancelOrPublishFailureKeepOldBytesAndNoStagingFile()
    {
        string input = Path.Combine(_tempDir, "relations.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        string path = Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsFileName);
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow);
        var service = new KnowledgeImportService();
        Assert.True((await service.ImportAsync(new(search, "relations", input))).IsSuccess);
        byte[] original = await File.ReadAllBytesAsync(path);
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow.Replace("25.5", "45.5", StringComparison.Ordinal));

        using (var held = SearchStoreWriteLease.TryAcquire(search, CancellationToken.None))
        {
            Assert.NotNull(held);
            var busy = await service.ImportAsync(new(search, "relations", input));
            Assert.False(busy.IsSuccess);
            Assert.True(busy.IsBusy);
            Assert.Contains("SEARCH_STORE_BUSY", busy.ErrorMessage!);
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.Empty(Directory.EnumerateFiles(search, "*.tmp.*"));
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ImportAsync(new(search, "relations", input), cts.Token));
        if (OperatingSystem.IsWindows())
        {
            using var readWithoutDelete = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.False((await service.ImportAsync(new(search, "relations", input))).IsSuccess);
        }

        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.EnumerateFiles(search, "*.tmp.*"));
        Assert.Throws<IOException>(() => SearchStoreWriteLease.GetContainedPath(search, "../outside.parquet"));
    }

    [Fact]
    public async Task StrictCsv_RefusesSourceBeyondByteBudgetBeforeReadingOrCreatingAnything()
    {
        string input = Path.Combine(_tempDir, "relations.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        await using (var file = File.Create(input))
        {
            file.SetLength(SearchMemoryBudgetCoordinator.TotalHardCapBytes + 1);
        }

        var result = await new KnowledgeImportService().ImportAsync(new(search, "relations", input));
        Assert.False(result.IsSuccess);
        Assert.Contains("byte budget", result.ErrorMessage!);
        Assert.False(Directory.Exists(search));
    }

    [Fact]
    public async Task ImportAsync_ValidJsonlWithPercent_WritesParquetAndIsReadable()
    {
        string inputPath = Path.Combine(_tempDir, "relations.jsonl");
        string searchDir = Path.Combine(_tempDir, "Search");
        await File.WriteAllTextAsync(inputPath, "{\"from_entity_id\":\"7203-T\",\"to_entity_id\":\"6902-T\",\"relation_type\":\"supplier\",\"value\":25.5,\"value_unit\":\"percent\",\"as_of\":\"2026-12-01\",\"source\":\"edinet\",\"confidence\":0.9}\n");

        var svc = new KnowledgeImportService();
        KnowledgeImportResult res = await svc.ImportAsync(new KnowledgeImportRequest(searchDir, "relations", inputPath, MinRows: 1));

        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.Equal(1, res.ImportedRowCounts["relations"]);

        using var reader = new ParquetKnowledgeSnapshotProvider(searchDir);
        KnowledgeSnapshot snap = await reader.GetSnapshotAsync();
        Assert.Equal(KnowledgeStoreStatus.Ok, snap.Relations.EffectiveStatus);
        RelationEdge edge = Assert.Single(snap.Relations.BaseRows);
        Assert.Equal(0.255m, edge.Value);
        Assert.Equal(RelationValueUnit.Ratio, edge.ValueUnit);
    }

    [Fact]
    public async Task ImportAsync_BelowMinRows_RollsBackAndWritesNothing()
    {
        string inputPath = Path.Combine(_tempDir, "empty.jsonl");
        string searchDir = Path.Combine(_tempDir, "Search");
        await File.WriteAllTextAsync(inputPath, string.Empty);

        var svc = new KnowledgeImportService();
        KnowledgeImportResult res = await svc.ImportAsync(new KnowledgeImportRequest(searchDir, "relations", inputPath, MinRows: 1));

        Assert.False(res.IsSuccess);
        Assert.False(Directory.Exists(searchDir));
    }

    [Theory]
    [InlineData("entities", false, "relations.jsonl")]
    [InlineData("all", false, "relations.jsonl")]
    [InlineData("relations", true, "relations.jsonl")]
    [InlineData("relations", false, "relations.csv")]
    public async Task ImportAsync_UnsupportedInput_DoesNotClaimSuccessOrCreateDestination(string kind, bool seed, string fileName)
    {
        string input = Path.Combine(_tempDir, fileName);
        string destination = Path.Combine(_tempDir, "Search");
        await File.WriteAllTextAsync(input, string.Empty);
        var svc = new KnowledgeImportService();

        KnowledgeImportResult result = await svc.ImportAsync(new(destination, kind, input, SeedCompanyMaster: seed, MinRows: 0));

        Assert.False(result.IsSuccess);
        Assert.Empty(result.ImportedRowCounts);
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public async Task ImportAsync_ZeroMinimumAllowsAnEmptyValidatedFile()
    {
        string input = Path.Combine(_tempDir, "relations.jsonl");
        string destination = Path.Combine(_tempDir, "Search");
        await File.WriteAllTextAsync(input, string.Empty);
        var svc = new KnowledgeImportService();

        KnowledgeImportResult result = await svc.ImportAsync(new(destination, "relations", input, MinRows: 0));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, result.ImportedRowCounts["relations"]);
        using var reader = new ParquetKnowledgeSnapshotProvider(destination);
        KnowledgeSnapshot snapshot = await reader.GetSnapshotAsync();
        Assert.Equal(KnowledgeStoreStatus.Ok, snapshot.Relations.EffectiveStatus);
        Assert.Empty(snapshot.Relations.BaseRows);
    }

    [Theory]
    [InlineData(false, false, 0, false, false)]
    [InlineData(true, false, 0, false, false)]
    [InlineData(false, false, 1, true, false)]
    [InlineData(true, false, 1, true, false)]
    [InlineData(false, false, 0, true, true)]
    [InlineData(true, false, 0, true, true)]
    [InlineData(false, true, 0, false, true)]
    [InlineData(true, true, 0, false, true)]
    [InlineData(false, true, 1, false, true)]
    [InlineData(true, true, 1, false, true)]
    [InlineData(false, true, 2, true, false)]
    [InlineData(true, true, 2, true, false)]
    public async Task SafeImport_AcknowledgementMinimumAndDryRun(bool existing, bool nonempty, int minimum, bool acknowledge, bool success)
    {
        string input = Path.Combine(_tempDir, "relations.CSV");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        string target = Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsFileName);
        var importer = new KnowledgeImportService();
        if (existing)
        {
            await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow);
            Assert.True((await importer.ImportAsync(new(search, "relations", input))).IsSuccess);
        }

        byte[]? original = existing ? await File.ReadAllBytesAsync(target) : null;
        string[] names = existing ? Directory.GetFileSystemEntries(search).OrderBy(s => s, StringComparer.Ordinal).ToArray() : [];
        await File.WriteAllTextAsync(input, CsvHeader + (nonempty ? ValidCsvRow : ""));
        var request = new KnowledgeSafeImportRequest(search, "relations", input, MinRows: minimum, AllowEmptyReplacement: acknowledge);

        void AssertInventoryUnchanged()
        {
            if (existing)
            {
                Assert.Equal(original, File.ReadAllBytes(target));
                Assert.Equal(names, Directory.GetFileSystemEntries(search).OrderBy(s => s, StringComparer.Ordinal));
            }
            else Assert.False(Directory.Exists(search));
        }

        var dry = await importer.ImportSafelyAsync(request with { DryRun = true });
        Assert.Equal(success, dry.IsSuccess);
        Assert.True(dry.DryRun);
        Assert.Null(dry.BackupFileName);
        if (success) Assert.Equal(nonempty ? 1 : 0, dry.ImportedRowCounts["relations"]);
        AssertInventoryUnchanged();

        var write = await importer.ImportSafelyAsync(request);
        Assert.Equal(success, write.IsSuccess);
        if (!success)
        {
            Assert.Null(write.BackupFileName);
            AssertInventoryUnchanged();
            return;
        }

        Assert.Equal(nonempty ? 1 : 0, write.ImportedRowCounts["relations"]);
        if (existing) Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(search, write.BackupFileName!)));
        else Assert.Null(write.BackupFileName);
        Assert.Empty(Directory.EnumerateFiles(search, "*.tmp.*"));
        var (status, rows) = ParquetKnowledgeSnapshotProvider.ReadRelationsFile(target, false, CancellationToken.None);
        Assert.Equal(KnowledgeStoreStatus.Ok, status);
        if (nonempty) Assert.Equal(0.255m, Assert.Single(rows).Value);
        else Assert.Empty(rows);
    }

    [Fact]
    public async Task SafeImport_ExplicitCsvProducesTwoExactPriorOverrideBackups()
    {
        string input = Path.Combine(_tempDir, "input.jsonl");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        string target = Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsOverrideFileName);
        Directory.CreateDirectory(search);
        string marker = Path.Combine(search, "unrelated.marker");
        byte[] markerContents = [1, 7, 9];
        await File.WriteAllBytesAsync(marker, markerContents);
        byte[]? prior = null;
        string? firstBackup = null;
        var importer = new KnowledgeImportService();
        for (int i = 0; i < 3; i++)
        {
            string percent = i switch { 0 => "25.5", 1 => "35.5", _ => "45.5" };
            await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow.Replace("25.5", percent, StringComparison.Ordinal),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var request = new KnowledgeSafeImportRequest(search, "relations", input, Layer: KnowledgeLayerScope.Override, InputFormat: "csv");

            if (i == 0)
            {
                Assert.False((await importer.ImportSafelyAsync(request with { InputFormat = "jsonl", AllowEmptyReplacement = true })).IsSuccess);
                Assert.False((await importer.ImportSafelyAsync(request with { InputFormat = "unknown" })).IsSuccess);
                Assert.Equal(new[] { marker }, Directory.EnumerateFileSystemEntries(search));
            }

            var result = await importer.ImportSafelyAsync(request);
            Assert.True(result.IsSuccess, result.ErrorMessage);
            if (prior is null) Assert.Null(result.BackupFileName);
            else
            {
                string name = Assert.IsType<string>(result.BackupFileName);
                Assert.Matches(@"^relations_override[.]parquet[.]bak[.][0-9]{8}T[0-9]{13}Z[.][a-f0-9]{32}$", name);
                Assert.Equal(prior, await File.ReadAllBytesAsync(Path.Combine(search, name)));
                if (i == 1) firstBackup = name;
                else Assert.NotEqual(firstBackup, name);
            }

            var (status, rows) = ParquetKnowledgeSnapshotProvider.ReadRelationsFile(target, true, CancellationToken.None);
            Assert.Equal(KnowledgeStoreStatus.Ok, status);
            var row = Assert.Single(rows);
            Assert.Equal(0.255m + i * 0.1m, row.Value);
            Assert.Equal(0.9m, row.Confidence);
            Assert.Equal("a, \"quoted\" line\nnext", row.EvidenceSnippet);
            prior = await File.ReadAllBytesAsync(target);
        }

        Assert.Equal(markerContents, await File.ReadAllBytesAsync(marker));
        Assert.Equal(2, Directory.GetFiles(search, "*.bak.*").Length);
        Assert.False(File.Exists(Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsFileName)));
        Assert.Empty(Directory.EnumerateFiles(search, "*.tmp.*"));
    }

    [Fact]
    public async Task SafeImport_BusyStagedMismatchAndBackupCollisionPreserveFiles()
    {
        string input = Path.Combine(_tempDir, "input.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        string target = Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsFileName);
        var request = new KnowledgeSafeImportRequest(search, "relations", input);
        var service = new KnowledgeImportService();
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow);
        Assert.True((await service.ImportSafelyAsync(request)).IsSuccess);
        byte[] original = await File.ReadAllBytesAsync(target);
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow.Replace("25.5", "45.5", StringComparison.Ordinal));
        string otherStage = Path.Combine(search, "not-this-import.tmp.parquet");
        string backupName = "relations.parquet.bak.existing";
        string priorBackup = Path.Combine(search, backupName);
        byte[] marker = [3, 4, 5];
        await File.WriteAllBytesAsync(otherStage, marker);
        await File.WriteAllBytesAsync(priorBackup, marker);

        using (var lease = SearchStoreWriteLease.TryAcquire(search, CancellationToken.None))
        {
            Assert.NotNull(lease);
            var busy = await service.ImportSafelyAsync(request);
            Assert.True(busy.IsBusy);
            Assert.False(busy.IsSuccess);
        }

        // A readable but different Parquet requires full equality, not only readability.
        var mismatch = await new KnowledgeImportService(stage => File.Copy(target, stage, overwrite: true)).ImportSafelyAsync(request);
        Assert.False(mismatch.IsSuccess);
        Assert.Contains("Staged relation Parquet verification failed", mismatch.ErrorMessage!);
        var collision = await new KnowledgeImportService(null, _ => backupName).ImportSafelyAsync(request);
        Assert.False(collision.IsSuccess);
        Assert.Contains("backup destination already exists", collision.ErrorMessage!);
        Assert.Null(collision.BackupFileName);

        if (OperatingSystem.IsWindows())
        {
            using var held = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.False((await service.ImportSafelyAsync(request)).IsSuccess);
        }

        Assert.Equal(original, await File.ReadAllBytesAsync(target));
        Assert.Equal(marker, await File.ReadAllBytesAsync(otherStage));
        Assert.Equal(marker, await File.ReadAllBytesAsync(priorBackup));
        Assert.Equal(new[] { otherStage }, Directory.EnumerateFiles(search, "*.tmp.*"));
        Assert.Equal(new[] { priorBackup }, Directory.EnumerateFiles(search, "*.bak.*"));
    }

    [Fact]
    public async Task SafeImport_CancellationBoundaries()
    {
        string input = Path.Combine(_tempDir, "input.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        string target = Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsFileName);
        var request = new KnowledgeSafeImportRequest(search, "relations", input);
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow);
        Assert.True((await new KnowledgeImportService().ImportSafelyAsync(request)).IsSuccess);
        byte[] original = await File.ReadAllBytesAsync(target);
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow.Replace("25.5", "45.5", StringComparison.Ordinal));

        using var before = new CancellationTokenSource();
        var cancellable = new KnowledgeImportService(null, _ =>
        {
            before.Cancel();
            return "relations.parquet.bak.canceled";
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancellable.ImportSafelyAsync(request, before.Token));
        Assert.Equal(original, await File.ReadAllBytesAsync(target));
        Assert.Empty(Directory.EnumerateFiles(search, "*.bak.*"));
        Assert.Empty(Directory.EnumerateFiles(search, "*.tmp.*"));

        using var after = new CancellationTokenSource();
        var committed = new KnowledgeImportService(null, observePublication: committed => { if (committed) after.Cancel(); });
        var result = await committed.ImportSafelyAsync(request, after.Token);
        Assert.True(after.IsCancellationRequested);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(search, result.BackupFileName!)));
        var (status, rows) = ParquetKnowledgeSnapshotProvider.ReadRelationsFile(target, false, CancellationToken.None);
        Assert.Equal(KnowledgeStoreStatus.Ok, status);
        Assert.Equal(0.455m, Assert.Single(rows).Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FinalPublicationCancellationAppliesOnlyToSafeImport(bool safe, bool existing)
    {
        string input = Path.Combine(_tempDir, "input.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        string target = Path.Combine(search, ParquetKnowledgeSnapshotProvider.RelationsFileName);
        var request = new KnowledgeImportRequest(search, "relations", input);
        byte[]? prior = null;
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow);
        if (existing)
        {
            Assert.True((await new KnowledgeImportService().ImportAsync(request)).IsSuccess);
            prior = await File.ReadAllBytesAsync(target);
        }
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow.Replace("25.5", "45.5", StringComparison.Ordinal));

        using var cancellation = new CancellationTokenSource();
        var importer = new KnowledgeImportService(null, observePublication: _ => cancellation.Cancel());
        if (safe)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => importer.ImportSafelyAsync(
                new(search, "relations", input), cancellation.Token));
            if (prior is null) Assert.False(File.Exists(target));
            else Assert.Equal(prior, await File.ReadAllBytesAsync(target));
        }
        else
        {
            var result = await importer.ImportAsync(request, cancellation.Token);
            Assert.True(result.IsSuccess, result.ErrorMessage);
            var (status, rows) = ParquetKnowledgeSnapshotProvider.ReadRelationsFile(target, false, CancellationToken.None);
            Assert.Equal(KnowledgeStoreStatus.Ok, status);
            Assert.Equal(0.455m, Assert.Single(rows).Value);
        }

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Empty(Directory.EnumerateFiles(search, "*.bak.*"));
        Assert.Empty(Directory.EnumerateFiles(search, "*.tmp.*"));
    }

    [Fact]
    public async Task LegacyReplacementStillUsesNoBackups()
    {
        string input = Path.Combine(_tempDir, "input.csv");
        string search = SearchStoreWriteLease.GetSearchRoot(_tempDir);
        var request = new KnowledgeImportRequest(search, "relations", input);
        var importer = new KnowledgeImportService();
        await File.WriteAllTextAsync(input, CsvHeader + ValidCsvRow);
        Assert.True((await importer.ImportAsync(request)).IsSuccess);
        await File.WriteAllTextAsync(input, CsvHeader);
        Assert.True((await importer.ImportAsync(request with { MinRows = 0 })).IsSuccess);
        Assert.Empty(Directory.EnumerateFiles(search, "*.bak.*"));
    }
}