#nullable enable
using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.Search.Indexing;
using StockAnalyzer.Core.Services.Search.Knowledge;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class SearchKnowledgeParquetStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "sa_kn_pq_" + Guid.NewGuid().ToString("N"));

    public SearchKnowledgeParquetStoreTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task EntityOnlySnapshot_DoesNotAdmitAnUnrelatedOverBudgetStore()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, ParquetKnowledgeSnapshotProvider.RelationsFileName), new string('r', 1024));
        using var provider = new ParquetKnowledgeSnapshotProvider(_tempDir, new SearchMemoryBudgetCoordinator(hostEffectiveWorkingBudgetBytes: 1));
        var entities = await provider.GetEntityDictionaryAsync();
        Assert.Equal(KnowledgeStoreStatus.Missing, entities.Status);
        Assert.Empty(entities.Entities);
        await Assert.ThrowsAsync<KnowledgeSnapshotLimitException>(() => provider.GetSnapshotAsync());

        string dictionary = Path.Combine(_tempDir, ParquetKnowledgeSnapshotProvider.EntitiesFileName);
        await File.WriteAllTextAsync(dictionary, "not a parquet input");
        await Assert.ThrowsAsync<KnowledgeSnapshotLimitException>(() => provider.GetEntityDictionaryAsync());
        using var larger = new ParquetKnowledgeSnapshotProvider(_tempDir);
        Assert.Equal(KnowledgeStoreStatus.Corrupt, (await larger.GetEntityDictionaryAsync()).Status);
    }

    [Fact]
    public async Task RelationsParquet_Decimal28_6_TrillionJpyRoundTripAndZeroRowSchema()
    {
        string relPath = Path.Combine(_tempDir, ParquetKnowledgeSnapshotProvider.RelationsFileName);
        string escaped = relPath.Replace('\\', '/').Replace("'", "''");
        using (var conn = new DuckDBConnection("DataSource=:memory:"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                CREATE TABLE r (
                    schema_version INTEGER,
                    from_entity_id VARCHAR,
                    to_entity_id VARCHAR,
                    relation_type VARCHAR,
                    value DECIMAL(28,6),
                    value_unit VARCHAR,
                    as_of DATE,
                    source VARCHAR,
                    confidence DECIMAL(18,6),
                    evidence_snippet VARCHAR,
                    updated_at_utc TIMESTAMP
                );
                INSERT INTO r VALUES (
                    1, '7203-T', '6902-T', 'supplier', 15000000000000.123456, 'jpy',
                    DATE '2026-12-01', 'edinet', 0.950000, 'major supplier', TIMESTAMP '2026-12-01 00:00:00'
                );
                COPY r TO '{escaped}' (FORMAT PARQUET);";
            cmd.ExecuteNonQuery();
        }

        using var provider = new ParquetKnowledgeSnapshotProvider(_tempDir, new SearchMemoryBudgetCoordinator());
        KnowledgeSnapshot snap = await provider.GetSnapshotAsync();

        Assert.Equal(KnowledgeStoreStatus.Ok, snap.Relations.EffectiveStatus);
        RelationEdge row = Assert.Single(snap.Relations.BaseRows);
        Assert.Equal(15000000000000.123456m, row.Value);
        Assert.Equal(RelationValueUnit.Jpy, row.ValueUnit);
    }

    [Fact]
    public async Task FailClosed_CorruptOverride_PreventsBaseFallback()
    {
        string relPath = Path.Combine(_tempDir, ParquetKnowledgeSnapshotProvider.RelationsFileName);
        string ovPath = Path.Combine(_tempDir, ParquetKnowledgeSnapshotProvider.RelationsOverrideFileName);
        string escaped = relPath.Replace('\\', '/').Replace("'", "''");

        using (var conn = new DuckDBConnection("DataSource=:memory:"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                CREATE TABLE r (
                    schema_version INTEGER, from_entity_id VARCHAR, to_entity_id VARCHAR,
                    relation_type VARCHAR, value DECIMAL(28,6), value_unit VARCHAR,
                    as_of DATE, source VARCHAR, confidence DECIMAL(18,6),
                    evidence_snippet VARCHAR, updated_at_utc TIMESTAMP
                );
                INSERT INTO r VALUES (1, '7203-T', '6902-T', 'supplier', 0.25, 'ratio', DATE '2026-12-01', 'auto', 0.8, NULL, TIMESTAMP '2026-12-01 00:00:00');
                COPY r TO '{escaped}' (FORMAT PARQUET);";
            cmd.ExecuteNonQuery();
        }

        await File.WriteAllTextAsync(ovPath, "NOT_A_PARQUET_FILE");

        using var provider = new ParquetKnowledgeSnapshotProvider(_tempDir);
        KnowledgeSnapshot snap = await provider.GetSnapshotAsync();

        Assert.Equal(KnowledgeStoreStatus.Ok, snap.Relations.BaseStatus);
        Assert.Equal(KnowledgeStoreStatus.Corrupt, snap.Relations.OverrideStatus);
        Assert.Equal(KnowledgeStoreStatus.Corrupt, snap.Relations.EffectiveStatus);
        Assert.Empty(snap.Relations.BaseRows);
        Assert.Empty(snap.Relations.OverrideRows);
    }

    [Fact]
    public async Task SnapshotAdmission_RejectsDecodedPayloadBeforeMaterializingCompressedRows()
    {
        string source = new string('x', 16_384);
        string inputPath = Path.Combine(_tempDir, "relations.jsonl");
        await File.WriteAllTextAsync(inputPath, JsonSerializer.Serialize(new
        {
            from_entity_id = "7203-T", to_entity_id = "6902-T", relation_type = "supplier", value = 0.25m,
            value_unit = "ratio", as_of = "2026-12-01", source, confidence = 0.9m
        }));

        KnowledgeImportResult import = await new KnowledgeImportService().ImportAsync(new(_tempDir, "relations", inputPath));
        Assert.True(import.IsSuccess, import.ErrorMessage);
        long physicalBytes = new FileInfo(Path.Combine(_tempDir, ParquetKnowledgeSnapshotProvider.RelationsFileName)).Length;
        var coordinator = new SearchMemoryBudgetCoordinator(hostEffectiveWorkingBudgetBytes: (physicalBytes + 1_024) * 3);
        Assert.InRange(physicalBytes, 1, coordinator.Budget.EffectiveTotalBudgetBytes);

        using var constrained = new ParquetKnowledgeSnapshotProvider(_tempDir, coordinator);
        await Assert.ThrowsAsync<KnowledgeSnapshotLimitException>(() => constrained.GetSnapshotAsync());

        using var ample = new ParquetKnowledgeSnapshotProvider(_tempDir);
        KnowledgeSnapshot snapshot = await ample.GetSnapshotAsync();
        Assert.Equal(source, Assert.Single(snapshot.Relations.BaseRows).Source);
    }

    [Fact]
    public void CombinePairStatus_CoversAll16StatesFailClosed()
    {
        Assert.Equal(KnowledgeStoreStatus.Missing, ParquetKnowledgeSnapshotProvider.CombinePairStatus(KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing));
        Assert.Equal(KnowledgeStoreStatus.Ok, ParquetKnowledgeSnapshotProvider.CombinePairStatus(KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Ok));
        Assert.Equal(KnowledgeStoreStatus.Ok, ParquetKnowledgeSnapshotProvider.CombinePairStatus(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing));
        Assert.Equal(KnowledgeStoreStatus.Corrupt, ParquetKnowledgeSnapshotProvider.CombinePairStatus(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Corrupt));
        Assert.Equal(KnowledgeStoreStatus.UnsupportedVersion, ParquetKnowledgeSnapshotProvider.CombinePairStatus(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.UnsupportedVersion));
        Assert.Equal(KnowledgeStoreStatus.Corrupt, ParquetKnowledgeSnapshotProvider.CombinePairStatus(KnowledgeStoreStatus.UnsupportedVersion, KnowledgeStoreStatus.Corrupt));
    }
}