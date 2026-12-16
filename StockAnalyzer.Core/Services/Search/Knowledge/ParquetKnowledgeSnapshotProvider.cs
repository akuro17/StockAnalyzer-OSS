using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search.Knowledge;

/// <summary>
/// Read-only Parquet snapshot provider for the 6 Data/Search/ files with
/// 16-state fail-closed Base/Override transitions, 0-row schema validation,
/// and self-loop isolation.
/// </summary>
public sealed class ParquetKnowledgeSnapshotProvider : IKnowledgeSnapshotProvider, IEntityDictionarySnapshotProvider
{
    public const string RelationsFileName = "relations.parquet";
    public const string RelationsOverrideFileName = "relations_override.parquet";
    public const string EntitiesFileName = "entities.parquet";
    public const string StructuredTagsFileName = "structured_tags.parquet";
    public const string StructuredTagsOverrideFileName = "structured_tags_override.parquet";
    public const string SummaryProvenanceFileName = "summary_provenance.parquet";

    // The fixed costs cover row records/reference arrays; the multiplier also covers UTF-16 and
    // entity-alias JSON decoding overhead. This is a conservative managed-materialization estimate.
    internal const long RelationRowBytes = 256;
    private const long TagRowBytes = 192;
    private const long EntityRowBytes = 256;
    private const long TextPayloadByteFactor = 16;

    private static readonly string[] RelationTextColumns = { "from_entity_id", "to_entity_id", "relation_type", "value_unit", "source", "evidence_snippet" };
    private static readonly string[] TagTextColumns = { "canonical_symbol", "axis", "tag_id", "source", "assigned_by", "evidence_snippet" };
    private static readonly string[] EntityTextColumns = { "entity_id", "canonical_symbol", "canonical_name", "entity_kind", "aliases_json", "edinet_code", "security_code", "source" };
    private static readonly string[] ProvenanceTextColumns = { "canonical_symbol", "summary_source", "summary_edinet_doc_id" };

    private readonly string _searchDirectory;
    private readonly SearchMemoryBudgetCoordinator _budgetCoordinator;
    private bool _disposed;

    public ParquetKnowledgeSnapshotProvider(
        string searchDirectory,
        SearchMemoryBudgetCoordinator? budgetCoordinator = null)
    {
        _searchDirectory = searchDirectory ?? throw new ArgumentNullException(nameof(searchDirectory));
        _budgetCoordinator = budgetCoordinator ?? new SearchMemoryBudgetCoordinator();
    }

    public static KnowledgeStoreStatus CombinePairStatus(KnowledgeStoreStatus baseStatus, KnowledgeStoreStatus overrideStatus)
    {
        if (baseStatus == KnowledgeStoreStatus.Corrupt || overrideStatus == KnowledgeStoreStatus.Corrupt)
        {
            return KnowledgeStoreStatus.Corrupt;
        }

        if (baseStatus == KnowledgeStoreStatus.UnsupportedVersion || overrideStatus == KnowledgeStoreStatus.UnsupportedVersion)
        {
            return KnowledgeStoreStatus.UnsupportedVersion;
        }

        if (baseStatus == KnowledgeStoreStatus.Missing && overrideStatus == KnowledgeStoreStatus.Missing)
        {
            return KnowledgeStoreStatus.Missing;
        }

        return KnowledgeStoreStatus.Ok;
    }

    public Task<KnowledgeSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        // Hold read handles through both passes; a missing or unreadable file is never reopened
        // as a payload after admission. Collect the whole snapshot estimate before building rows.
        var handles = new List<FileStream>();
        try
        {
            Admission relBase = EstimateFile(RelationsFileName, RelationRowBytes, RelationTextColumns, handles, cancellationToken);
            Admission relOverride = EstimateFile(RelationsOverrideFileName, RelationRowBytes, RelationTextColumns, handles, cancellationToken, hasNote: true);
            Admission tagBase = EstimateFile(StructuredTagsFileName, TagRowBytes, TagTextColumns, handles, cancellationToken);
            Admission tagOverride = EstimateFile(StructuredTagsOverrideFileName, TagRowBytes, TagTextColumns, handles, cancellationToken, hasNote: true);
            Admission entities = EstimateFile(EntitiesFileName, EntityRowBytes, EntityTextColumns, handles, cancellationToken);
            Admission provenance = EstimateFile(SummaryProvenanceFileName, EntityRowBytes, ProvenanceTextColumns, handles, cancellationToken);
            // Each estimate is at most the existing 256 MiB absolute cap; six estimates fit in long.
            long estimate = relBase.Bytes + relOverride.Bytes + tagBase.Bytes + tagOverride.Bytes + entities.Bytes + provenance.Bytes;
            using var lease = _budgetCoordinator.ReserveSnapshot(estimate);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(LoadSnapshot(relBase, relOverride, tagBase, tagOverride, entities, provenance, cancellationToken));
        }
        finally
        {
            foreach (FileStream handle in handles)
            {
                handle.Dispose();
            }
        }
    }

    public Task<EntityDictionarySnapshot> GetEntityDictionaryAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var handles = new List<FileStream>(1);
        try
        {
            Admission entities = EstimateFile(EntitiesFileName, EntityRowBytes, EntityTextColumns, handles, cancellationToken);
            using var lease = _budgetCoordinator.ReserveSnapshot(entities.Bytes);
            var (status, entries) = LoadAdmitted<EntityDictionaryEntry>(entities, path => ReadEntitiesFile(path, cancellationToken));
            return Task.FromResult(new EntityDictionarySnapshot(status, entries));
        }
        finally
        {
            foreach (FileStream handle in handles)
            {
                handle.Dispose();
            }
        }
    }

    private KnowledgeSnapshot LoadSnapshot(
        Admission relBase,
        Admission relOverride,
        Admission tagBase,
        Admission tagOverride,
        Admission entityPlan,
        Admission provenance,
        CancellationToken cancellationToken)
    {
        (KnowledgeStoreStatus relBaseStatus, ImmutableArray<RelationEdge> relBaseRows) =
            LoadAdmitted(relBase, path => ReadRelationsFile(path, isOverride: false, cancellationToken));
        (KnowledgeStoreStatus relOvStatus, ImmutableArray<RelationEdge> relOvRows) =
            LoadAdmitted(relOverride, path => ReadRelationsFile(path, isOverride: true, cancellationToken));
        KnowledgeStoreStatus relEffStatus = CombinePairStatus(relBaseStatus, relOvStatus);
        if (relEffStatus != KnowledgeStoreStatus.Ok)
        {
            relBaseRows = ImmutableArray<RelationEdge>.Empty;
            relOvRows = ImmutableArray<RelationEdge>.Empty;
        }

        (KnowledgeStoreStatus tagBaseStatus, ImmutableArray<StructuredTagRecord> tagBaseRows) =
            LoadAdmitted(tagBase, path => ReadStructuredTagsFile(path, isOverride: false, cancellationToken));
        (KnowledgeStoreStatus tagOvStatus, ImmutableArray<StructuredTagRecord> tagOvRows) =
            LoadAdmitted(tagOverride, path => ReadStructuredTagsFile(path, isOverride: true, cancellationToken));
        KnowledgeStoreStatus tagEffStatus = CombinePairStatus(tagBaseStatus, tagOvStatus);
        if (tagEffStatus != KnowledgeStoreStatus.Ok)
        {
            tagBaseRows = ImmutableArray<StructuredTagRecord>.Empty;
            tagOvRows = ImmutableArray<StructuredTagRecord>.Empty;
        }

        (KnowledgeStoreStatus entStatus, ImmutableArray<EntityDictionaryEntry> entities) =
            LoadAdmitted<EntityDictionaryEntry>(entityPlan, path => ReadEntitiesFile(path, cancellationToken));
        (KnowledgeStoreStatus provStatus, ImmutableArray<SummaryProvenanceRecord> provRows) =
            LoadAdmitted<SummaryProvenanceRecord>(provenance, path => ReadSummaryProvenanceFile(path, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();

        var degraded = ImmutableArray<string>.Empty;
        if (_budgetCoordinator is not null)
        {
            _budgetCoordinator.ReportUsage(SearchStoreKind.Relations, ((long)relBaseRows.Length + relOvRows.Length) * RelationRowBytes);
            _budgetCoordinator.ReportUsage(SearchStoreKind.StructuredTags, ((long)tagBaseRows.Length + tagOvRows.Length) * TagRowBytes);
            SearchBudgetDecision decision = _budgetCoordinator.ReportUsage(
                SearchStoreKind.Entities,
                ((long)entities.Length + provRows.Length) * EntityRowBytes);

            if (!decision.DemotedKnowledgeStores.IsDefaultOrEmpty)
            {
                var names = ImmutableArray.CreateBuilder<string>(decision.DemotedKnowledgeStores.Length);
                foreach (SearchStoreKind k in decision.DemotedKnowledgeStores)
                {
                    names.Add(k.ToString().ToLowerInvariant());
                }

                degraded = names.ToImmutable();
            }
        }

        return new KnowledgeSnapshot(
            Relations: new KnowledgeStorePairSnapshot<RelationEdge>(relEffStatus, relBaseStatus, relOvStatus, relBaseRows, relOvRows),
            StructuredTags: new KnowledgeStorePairSnapshot<StructuredTagRecord>(tagEffStatus, tagBaseStatus, tagOvStatus, tagBaseRows, tagOvRows),
            EntitiesStatus: entStatus,
            Entities: entities,
            SummaryProvenanceStatus: provStatus,
            SummaryProvenance: provRows,
            DegradedKnowledgeStores: degraded);
    }

    private readonly record struct Admission(string Path, KnowledgeStoreStatus Status, long Bytes);

    private static (KnowledgeStoreStatus, ImmutableArray<T>) LoadAdmitted<T>(
        Admission file, Func<string, (KnowledgeStoreStatus, ImmutableArray<T>)> read)
        => file.Status == KnowledgeStoreStatus.Ok ? read(file.Path) : (file.Status, ImmutableArray<T>.Empty);

    private Admission EstimateFile(
        string name, long rowBytes, string[] textColumns, List<FileStream> handles, CancellationToken cancellationToken, bool hasNote = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.Combine(_searchDirectory, name);
        try
        {
            var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            handles.Add(handle);
            long cap = _budgetCoordinator.Budget.EffectiveTotalBudgetBytes;
            if (handle.Length > cap)
            {
                throw new KnowledgeSnapshotLimitException();
            }

            using var conn = OpenReadOnlyDuckDb();
            string escaped = EscapeDuckDbPath(path);
            using var cmd = conn.CreateCommand();

            // Reject oversize Parquet storage before scanning variable-width values. A compressed
            // dictionary can still expand, so the decoded UTF-8 sizes are measured separately below.
            cmd.CommandText = $"SELECT TRY_CAST(COALESCE(SUM(total_uncompressed_size), 0) AS BIGINT) FROM parquet_metadata('{escaped}')";
            if (cmd.ExecuteScalar() is not long storageBytes || storageBytes < 0 || storageBytes > cap)
            {
                throw new KnowledgeSnapshotLimitException();
            }

            long rows = ReadRowCount(conn, escaped);
            if (rows < 0 || rows > cap / rowBytes)
            {
                throw new KnowledgeSnapshotLimitException();
            }

            if (rows == 0)
            {
                // Still let the existing reader validate required columns of empty stores.
                return new Admission(path, KnowledgeStoreStatus.Ok, 0);
            }

            var bytesByColumn = new string[textColumns.Length + (hasNote ? 1 : 0)];
            for (int i = 0; i < textColumns.Length; i++)
            {
                bytesByColumn[i] = TextBytesSql(textColumns[i]);
            }

            if (hasNote)
            {
                bytesByColumn[^1] = TextBytesSql("note");
            }

            // Scalar aggregation only: no managed row or string materialization occurs here.
            cmd.CommandText = $"SELECT TRY_CAST(SUM({string.Join(" + ", bytesByColumn)}) AS BIGINT) FROM read_parquet('{escaped}')";
            long fixedBytes = rows * rowBytes;
            if (cmd.ExecuteScalar() is not long textBytes || textBytes < 0 || textBytes > (cap - fixedBytes) / TextPayloadByteFactor)
            {
                throw new KnowledgeSnapshotLimitException();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new Admission(path, KnowledgeStoreStatus.Ok, Math.Max(storageBytes, fixedBytes + textBytes * TextPayloadByteFactor));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new Admission(path, KnowledgeStoreStatus.Missing, 0);
        }
        catch (Exception ex) when (ex is DuckDBException or IOException or UnauthorizedAccessException)
        {
            // No estimate for this file: never fall back to an unbounded reader.
            return new Admission(path, KnowledgeStoreStatus.Corrupt, 0);
        }
    }

    // The column names come only from the fixed local projection above.
    internal static string TextBytesSql(string column) => $"COALESCE(octet_length(encode(CAST({column} AS VARCHAR))), 0)";

    internal static (KnowledgeStoreStatus, ImmutableArray<RelationEdge>) ReadRelationsFile(string path, bool isOverride, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return (KnowledgeStoreStatus.Missing, ImmutableArray<RelationEdge>.Empty);
        }

        try
        {
            using var conn = OpenReadOnlyDuckDb();
            string escaped = EscapeDuckDbPath(path);
            HashSet<string> cols = ReadColumnNames(conn, escaped);
            string[] required = isOverride
                ? new[] { "schema_version", "from_entity_id", "to_entity_id", "relation_type", "value", "value_unit", "as_of", "source", "confidence", "evidence_snippet", "updated_at_utc", "is_deleted", "tombstone_as_of_max", "note" }
                : new[] { "schema_version", "from_entity_id", "to_entity_id", "relation_type", "value", "value_unit", "as_of", "source", "confidence", "evidence_snippet", "updated_at_utc" };

            if (!HasAllColumns(cols, required))
            {
                return (KnowledgeStoreStatus.Corrupt, ImmutableArray<RelationEdge>.Empty);
            }

            long rowCount = ReadRowCount(conn, escaped);
            if (rowCount == 0)
            {
                return (KnowledgeStoreStatus.Ok, ImmutableArray<RelationEdge>.Empty);
            }

            var builder = ImmutableArray.CreateBuilder<RelationEdge>((int)Math.Min(rowCount, int.MaxValue));
            using var cmd = conn.CreateCommand();
            cmd.CommandText = isOverride
                ? $"SELECT schema_version, from_entity_id, to_entity_id, relation_type, value, value_unit, as_of, source, confidence, evidence_snippet, updated_at_utc, is_deleted, tombstone_as_of_max, note FROM read_parquet('{escaped}')"
                : $"SELECT schema_version, from_entity_id, to_entity_id, relation_type, value, value_unit, as_of, source, confidence, evidence_snippet, updated_at_utc FROM read_parquet('{escaped}')";

            using DbDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.IsDBNull(0)) return (KnowledgeStoreStatus.Corrupt, ImmutableArray<RelationEdge>.Empty);
                int ver = reader.GetInt32(0);
                if (ver > RelationEdge.CurrentSchemaVersion) return (KnowledgeStoreStatus.UnsupportedVersion, ImmutableArray<RelationEdge>.Empty);
                if (ver <= 0) return (KnowledgeStoreStatus.Corrupt, ImmutableArray<RelationEdge>.Empty);

                string fromId = reader.GetString(1);
                string toId = reader.GetString(2);
                if (string.Equals(fromId, toId, StringComparison.Ordinal))
                {
                    return (KnowledgeStoreStatus.Corrupt, ImmutableArray<RelationEdge>.Empty);
                }

                string relType = reader.GetString(3);
                decimal? val = reader.IsDBNull(4) ? null : reader.GetDecimal(4);
                if (!TryParseValueUnit(reader.GetString(5), out RelationValueUnit unit))
                {
                    return (KnowledgeStoreStatus.Corrupt, ImmutableArray<RelationEdge>.Empty);
                }

                DateOnly asOf = ReadDateOnly(reader, 6);
                string source = reader.GetString(7);
                decimal confidence = reader.GetDecimal(8);
                string? snippet = reader.IsDBNull(9) ? null : reader.GetString(9);
                DateTime updatedAtUtc = DateTime.SpecifyKind(reader.GetDateTime(10), DateTimeKind.Utc);

                bool isDeleted = isOverride && !reader.IsDBNull(11) && reader.GetBoolean(11);
                DateOnly? tombMax = isOverride && !reader.IsDBNull(12) ? ReadDateOnly(reader, 12) : null;
                string? note = isOverride && !reader.IsDBNull(13) ? reader.GetString(13) : null;

                if (!RelationEdge.IsValidValueAndUnit(val, unit, isDeleted))
                {
                    return (KnowledgeStoreStatus.Corrupt, ImmutableArray<RelationEdge>.Empty);
                }

                builder.Add(new RelationEdge(ver, fromId, toId, relType, val, unit, asOf, source, confidence, snippet, updatedAtUtc, isDeleted, tombMax, note));
            }

            return (KnowledgeStoreStatus.Ok, builder.ToImmutable());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (KnowledgeStoreStatus.Corrupt, ImmutableArray<RelationEdge>.Empty);
        }
    }

    private static (KnowledgeStoreStatus, ImmutableArray<StructuredTagRecord>) ReadStructuredTagsFile(string path, bool isOverride, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return (KnowledgeStoreStatus.Missing, ImmutableArray<StructuredTagRecord>.Empty);
        }

        try
        {
            using var conn = OpenReadOnlyDuckDb();
            string escaped = EscapeDuckDbPath(path);
            HashSet<string> cols = ReadColumnNames(conn, escaped);
            string[] required = isOverride
                ? new[] { "schema_version", "canonical_symbol", "axis", "tag_id", "sensitivity_sign", "as_of", "source", "assigned_by", "confidence", "evidence_snippet", "updated_at_utc", "is_deleted", "tombstone_as_of_max", "note" }
                : new[] { "schema_version", "canonical_symbol", "axis", "tag_id", "sensitivity_sign", "as_of", "source", "assigned_by", "confidence", "evidence_snippet", "updated_at_utc" };

            if (!HasAllColumns(cols, required))
            {
                return (KnowledgeStoreStatus.Corrupt, ImmutableArray<StructuredTagRecord>.Empty);
            }

            long rowCount = ReadRowCount(conn, escaped);
            if (rowCount == 0)
            {
                return (KnowledgeStoreStatus.Ok, ImmutableArray<StructuredTagRecord>.Empty);
            }

            var builder = ImmutableArray.CreateBuilder<StructuredTagRecord>((int)Math.Min(rowCount, int.MaxValue));
            using var cmd = conn.CreateCommand();
            cmd.CommandText = isOverride
                ? $"SELECT schema_version, canonical_symbol, axis, tag_id, sensitivity_sign, as_of, source, assigned_by, confidence, evidence_snippet, updated_at_utc, is_deleted, tombstone_as_of_max, note FROM read_parquet('{escaped}')"
                : $"SELECT schema_version, canonical_symbol, axis, tag_id, sensitivity_sign, as_of, source, assigned_by, confidence, evidence_snippet, updated_at_utc FROM read_parquet('{escaped}')";

            using DbDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.IsDBNull(0)) return (KnowledgeStoreStatus.Corrupt, ImmutableArray<StructuredTagRecord>.Empty);
                int ver = reader.GetInt32(0);
                if (ver > StructuredTagRecord.CurrentSchemaVersion) return (KnowledgeStoreStatus.UnsupportedVersion, ImmutableArray<StructuredTagRecord>.Empty);
                if (ver <= 0) return (KnowledgeStoreStatus.Corrupt, ImmutableArray<StructuredTagRecord>.Empty);

                string symbol = reader.GetString(1);
                if (!TryParseAxis(reader.GetString(2), out StructuredTagAxis axis))
                {
                    return (KnowledgeStoreStatus.Corrupt, ImmutableArray<StructuredTagRecord>.Empty);
                }

                string tagId = reader.GetString(3);
                sbyte? sign = reader.IsDBNull(4) ? null : Convert.ToSByte(reader.GetValue(4), CultureInfo.InvariantCulture);
                DateOnly asOf = ReadDateOnly(reader, 5);
                string source = reader.GetString(6);
                string assignedBy = reader.GetString(7);
                decimal confidence = reader.GetDecimal(8);
                string? snippet = reader.IsDBNull(9) ? null : reader.GetString(9);
                DateTime updatedAtUtc = DateTime.SpecifyKind(reader.GetDateTime(10), DateTimeKind.Utc);
                bool isDeleted = isOverride && !reader.IsDBNull(11) && reader.GetBoolean(11);
                DateOnly? tombMax = isOverride && !reader.IsDBNull(12) ? ReadDateOnly(reader, 12) : null;
                string? note = isOverride && !reader.IsDBNull(13) ? reader.GetString(13) : null;

                if (!StructuredTagRecord.IsValidSensitivitySign(axis, sign, isDeleted))
                {
                    return (KnowledgeStoreStatus.Corrupt, ImmutableArray<StructuredTagRecord>.Empty);
                }

                builder.Add(new StructuredTagRecord(ver, symbol, axis, tagId, sign, asOf, source, assignedBy, confidence, snippet, updatedAtUtc, isDeleted, tombMax, note));
            }

            return (KnowledgeStoreStatus.Ok, builder.ToImmutable());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (KnowledgeStoreStatus.Corrupt, ImmutableArray<StructuredTagRecord>.Empty);
        }
    }

    private static (KnowledgeStoreStatus, ImmutableArray<EntityDictionaryEntry>) ReadEntitiesFile(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return (KnowledgeStoreStatus.Missing, ImmutableArray<EntityDictionaryEntry>.Empty);
        }

        try
        {
            using var conn = OpenReadOnlyDuckDb();
            string escaped = EscapeDuckDbPath(path);
            HashSet<string> cols = ReadColumnNames(conn, escaped);
            string[] required = { "schema_version", "entity_id", "canonical_symbol", "canonical_name", "entity_kind", "aliases_json", "edinet_code", "security_code", "is_registered", "mention_count", "requires_context_guard", "source", "updated_at_utc" };
            if (!HasAllColumns(cols, required))
            {
                return (KnowledgeStoreStatus.Corrupt, ImmutableArray<EntityDictionaryEntry>.Empty);
            }

            long rowCount = ReadRowCount(conn, escaped);
            if (rowCount == 0)
            {
                return (KnowledgeStoreStatus.Ok, ImmutableArray<EntityDictionaryEntry>.Empty);
            }

            var builder = ImmutableArray.CreateBuilder<EntityDictionaryEntry>((int)Math.Min(rowCount, int.MaxValue));
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT schema_version, entity_id, canonical_symbol, canonical_name, entity_kind, aliases_json, edinet_code, security_code, is_registered, mention_count, requires_context_guard, source, updated_at_utc FROM read_parquet('{escaped}')";

            using DbDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.IsDBNull(0)) return (KnowledgeStoreStatus.Corrupt, ImmutableArray<EntityDictionaryEntry>.Empty);
                int ver = reader.GetInt32(0);
                if (ver > EntityDictionaryEntry.CurrentSchemaVersion) return (KnowledgeStoreStatus.UnsupportedVersion, ImmutableArray<EntityDictionaryEntry>.Empty);
                if (ver <= 0) return (KnowledgeStoreStatus.Corrupt, ImmutableArray<EntityDictionaryEntry>.Empty);

                string entityId = reader.GetString(1);
                string? canonicalSymbol = reader.IsDBNull(2) ? null : reader.GetString(2);
                string canonicalName = reader.GetString(3);
                if (!TryParseEntityKind(reader.GetString(4), out EntityKind kind))
                {
                    return (KnowledgeStoreStatus.Corrupt, ImmutableArray<EntityDictionaryEntry>.Empty);
                }

                string aliasesJson = reader.IsDBNull(5) ? "[]" : reader.GetString(5);
                string[]? parsedAliases = JsonSerializer.Deserialize<string[]>(aliasesJson);
                ImmutableArray<string> aliases = parsedAliases is null ? ImmutableArray<string>.Empty : parsedAliases.ToImmutableArray();

                string? edinetCode = reader.IsDBNull(6) ? null : reader.GetString(6);
                string? securityCode = reader.IsDBNull(7) ? null : reader.GetString(7);
                bool isRegistered = reader.GetBoolean(8);
                int mentionCount = reader.GetInt32(9);
                bool requiresGuard = reader.GetBoolean(10);
                string source = reader.GetString(11);
                DateTime updatedAtUtc = DateTime.SpecifyKind(reader.GetDateTime(12), DateTimeKind.Utc);

                builder.Add(new EntityDictionaryEntry(ver, entityId, canonicalSymbol, canonicalName, kind, aliases, edinetCode, securityCode, isRegistered, mentionCount, requiresGuard, source, updatedAtUtc));
            }

            return (KnowledgeStoreStatus.Ok, builder.ToImmutable());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (KnowledgeStoreStatus.Corrupt, ImmutableArray<EntityDictionaryEntry>.Empty);
        }
    }

    private static (KnowledgeStoreStatus, ImmutableArray<SummaryProvenanceRecord>) ReadSummaryProvenanceFile(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return (KnowledgeStoreStatus.Missing, ImmutableArray<SummaryProvenanceRecord>.Empty);
        }

        try
        {
            using var conn = OpenReadOnlyDuckDb();
            string escaped = EscapeDuckDbPath(path);
            HashSet<string> cols = ReadColumnNames(conn, escaped);
            string[] required = { "schema_version", "canonical_symbol", "summary_is_truncated", "summary_source", "summary_as_of", "summary_edinet_doc_id", "updated_at_utc" };
            if (!HasAllColumns(cols, required))
            {
                return (KnowledgeStoreStatus.Corrupt, ImmutableArray<SummaryProvenanceRecord>.Empty);
            }

            long rowCount = ReadRowCount(conn, escaped);
            if (rowCount == 0)
            {
                return (KnowledgeStoreStatus.Ok, ImmutableArray<SummaryProvenanceRecord>.Empty);
            }

            var builder = ImmutableArray.CreateBuilder<SummaryProvenanceRecord>((int)Math.Min(rowCount, int.MaxValue));
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT schema_version, canonical_symbol, summary_is_truncated, summary_source, summary_as_of, summary_edinet_doc_id, updated_at_utc FROM read_parquet('{escaped}')";

            using DbDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.IsDBNull(0)) return (KnowledgeStoreStatus.Corrupt, ImmutableArray<SummaryProvenanceRecord>.Empty);
                int ver = reader.GetInt32(0);
                if (ver > SummaryProvenanceRecord.CurrentSchemaVersion) return (KnowledgeStoreStatus.UnsupportedVersion, ImmutableArray<SummaryProvenanceRecord>.Empty);
                if (ver <= 0) return (KnowledgeStoreStatus.Corrupt, ImmutableArray<SummaryProvenanceRecord>.Empty);

                string symbol = reader.GetString(1);
                bool? isTruncated = reader.IsDBNull(2) ? null : reader.GetBoolean(2);
                string? source = reader.IsDBNull(3) ? null : reader.GetString(3);
                DateOnly? asOf = reader.IsDBNull(4) ? null : ReadDateOnly(reader, 4);
                string? docId = reader.IsDBNull(5) ? null : reader.GetString(5);
                DateTime updatedAtUtc = DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc);

                builder.Add(new SummaryProvenanceRecord(ver, symbol, isTruncated, source, asOf, docId, updatedAtUtc));
            }

            return (KnowledgeStoreStatus.Ok, builder.ToImmutable());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (KnowledgeStoreStatus.Corrupt, ImmutableArray<SummaryProvenanceRecord>.Empty);
        }
    }

    private static DuckDBConnection OpenReadOnlyDuckDb()
    {
        var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SET threads=1;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    private static string EscapeDuckDbPath(string path) => path.Replace('\\', '/').Replace("'", "''");

    private static HashSet<string> ReadColumnNames(DuckDBConnection conn, string escapedPath)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"DESCRIBE SELECT * FROM read_parquet('{escapedPath}')";
        using DbDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cols.Add(reader.GetString(0));
        }

        return cols;
    }

    private static long ReadRowCount(DuckDBConnection conn, string escapedPath)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM read_parquet('{escapedPath}')";
        object? scalar = cmd.ExecuteScalar();
        return scalar is null ? 0L : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private static bool HasAllColumns(HashSet<string> actual, string[] required)
    {
        foreach (string col in required)
        {
            if (!actual.Contains(col))
            {
                return false;
            }
        }

        return true;
    }

    private static DateOnly ReadDateOnly(DbDataReader reader, int ordinal)
    {
        object raw = reader.GetValue(ordinal);
        if (raw is DateOnly d) return d;
        if (raw is DateTime dt) return DateOnly.FromDateTime(dt);
        return DateOnly.Parse(Convert.ToString(raw, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);
    }

    private static bool TryParseValueUnit(string raw, out RelationValueUnit unit)
    {
        switch (raw)
        {
            case "none": unit = RelationValueUnit.None; return true;
            case "ratio": unit = RelationValueUnit.Ratio; return true;
            case "jpy": unit = RelationValueUnit.Jpy; return true;
            case "usd": unit = RelationValueUnit.Usd; return true;
            case "count": unit = RelationValueUnit.Count; return true;
            default: unit = default; return false;
        }
    }

    private static bool TryParseAxis(string raw, out StructuredTagAxis axis)
    {
        switch (raw)
        {
            case "theme": axis = StructuredTagAxis.Theme; return true;
            case "value_chain": axis = StructuredTagAxis.ValueChain; return true;
            case "sensitivity": axis = StructuredTagAxis.Sensitivity; return true;
            default: axis = default; return false;
        }
    }

    private static bool TryParseEntityKind(string raw, out EntityKind kind)
    {
        switch (raw)
        {
            case "listed_company": kind = EntityKind.ListedCompany; return true;
            case "unlisted_company": kind = EntityKind.UnlistedCompany; return true;
            case "group_or_brand": kind = EntityKind.GroupOrBrand; return true;
            case "other": kind = EntityKind.Other; return true;
            default: kind = default; return false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
    }
}