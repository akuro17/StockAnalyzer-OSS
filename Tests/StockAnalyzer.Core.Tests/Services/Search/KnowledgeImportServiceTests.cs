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
}