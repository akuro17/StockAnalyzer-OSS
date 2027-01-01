using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>
/// Unified SQLite Note query service implementing Schema v5 FTS5 trigram + CandidateWindow INSTR
/// hybrid search, keyset root paging with single-CTE descendant loading, recursive ancestor
/// resolution, lightweight ticker-body projections, FTS5 corruption self-healing, and transparent
/// Schema v4 read-only fallback.
/// </summary>
public sealed class NoteQueryService : INoteQueryService
{
    public const int DefaultShortKeywordScanRowLimit = 5_000;
    internal const int MaxSearchTerms = 10;
    internal const int MaxRecursiveThreadDepth = 64;

    private const int SqliteErrorGeneric = 1;
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADb = 26;
    private const int SqliteCorruptVtab = 267;

    private readonly INoteReadConnectionFactory _connectionFactory;
    private readonly INoteSchemaState? _schemaState;
    private readonly ILogger<NoteQueryService> _logger;

    public NoteQueryService(
        INoteReadConnectionFactory connectionFactory,
        INoteSchemaState? schemaState = null,
        ILogger<NoteQueryService>? logger = null)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _schemaState = schemaState;
        _logger = logger ?? NullLogger<NoteQueryService>.Instance;
        var detailFactory = connectionFactory.ForDetailReads;
        _detailReads = ReferenceEquals(detailFactory, connectionFactory) ? this : new NoteQueryService(detailFactory, schemaState, logger);
    }

    private readonly NoteQueryService _detailReads;
    INoteQueryService INoteQueryService.ForDetailReads => _detailReads;

    public Task<NoteTraversalResult> GetAncestorsWithStatusAsync(Guid noteId, CancellationToken cancellationToken = default) =>
        _detailReads.TraverseAsync(noteId, ancestors: true, includeDeleted: true, cancellationToken);

    public Task<NoteTraversalResult> GetDescendantsAsync(Guid noteId, bool includeDeleted, CancellationToken cancellationToken = default) =>
        _detailReads.TraverseAsync(noteId, ancestors: false, includeDeleted, cancellationToken);

    private async Task<NoteTraversalResult> TraverseAsync(Guid seed, bool ancestors, bool includeDeleted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var lease = await _connectionFactory.AcquireAsync(ct).ConfigureAwait(false);
        if (lease.Connection is not { } connection || lease.IsDatabaseMissing) return NoteTraversalResult.Empty;
        await using var command = connection.CreateCommand();
        // A single SELECT holds the same snapshot for the walk and every boundary edge.
        // A node has one parent. Stopping the edge returning into this path also prevents duplicate output.
        var join = ancestors ? "n.Id = w.ParentNoteId" : "n.ParentNoteId = w.Id";
        command.CommandText = $"""
            WITH RECURSIVE Walk(Id, ParentNoteId, Depth, Path, Stop) AS (
                SELECT Id, ParentNoteId, 0, '|' || Id || '|', 0 FROM Notes WHERE Id = $seed
                UNION ALL
                SELECT n.Id, n.ParentNoteId, w.Depth + 1, w.Path || n.Id || '|',
                       CASE WHEN instr(w.Path, '|' || n.Id || '|') > 0 THEN $cycle
                            WHEN w.Depth >= $limit THEN $depth ELSE 0 END
                FROM Walk w JOIN Notes n ON {join} WHERE w.Stop = 0
            )
            SELECT w.Depth, w.Stop, n.*
            FROM Walk w LEFT JOIN Notes n ON w.Stop = 0 AND n.Id = w.Id AND ($includeDeleted OR n.IsDeleted = 0)
            WHERE w.Depth > 0 AND (w.Stop <> 0 OR n.Id IS NOT NULL);
            """;
        command.Parameters.AddWithValue("$seed", seed.ToString("D"));
        command.Parameters.AddWithValue("$cycle", (int)NoteTraversalFlags.Cycle);
        command.Parameters.AddWithValue("$depth", (int)NoteTraversalFlags.DepthExceeded);
        command.Parameters.AddWithValue("$limit", MaxRecursiveThreadDepth);
        command.Parameters.AddWithValue("$includeDeleted", includeDeleted);
        var rows = new List<(int Depth, Note Item)>();
        var flags = NoteTraversalFlags.None;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            var stop = (NoteTraversalFlags)reader.GetInt32(1);
            flags |= stop;
            if (stop == NoteTraversalFlags.None) rows.Add((reader.GetInt32(0), NoteRepository.MapNote(reader)));
        }
        ct.ThrowIfCancellationRequested();
        // Order on mapped timestamps (v4 has no UTC-ticks column and can contain mixed offsets).
        var ordered = ancestors ? rows.OrderByDescending(r => r.Depth) : rows.OrderBy(r => r.Depth)
            .ThenBy(r => NoteRowCodec.ToUtcTicks(r.Item.CreatedAt)).ThenBy(r => r.Item.Id.ToString("D"), StringComparer.Ordinal);
        return new(ordered.Select(r => r.Item).ToImmutableArray(), flags);
    }

    public async Task<NotePageResult> QueryPageAsync(
        NoteQueryCriteria criteria,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        await using NoteReadConnectionLease lease = await _connectionFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease.IsDatabaseMissing || lease.Connection is null)
        {
            return new NotePageResult(
                Array.Empty<Note>(),
                Array.Empty<Note>(),
                NextCursor: null,
                HasMore: false,
                TotalMatchedCount: criteria.CountMode == NoteCountMode.ExactTotal ? 0 : null,
                IsSearchTruncated: false);
        }

        if (lease.SchemaVersion < NoteSchemaInitializer.CurrentSchemaVersion)
        {
            return await QueryPageV4FallbackAsync(lease.Connection, criteria, cancellationToken).ConfigureAwait(false);
        }

        SearchTermsPartition terms = PartitionSearchTerms(criteria.NormalizedSearchTerms);
        bool usesFts = terms.FtsTerms.Count > 0;

        try
        {
            return await ExecuteV5QueryPageAsync(
                lease.Connection,
                criteria,
                terms,
                forceInstrFallback: false,
                cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException ex) when (usesFts && IsFtsCorruptionError(ex))
        {
            _logger.LogWarning(ex, "NotesFts query failed due to FTS5 corruption/schema mismatch; falling back to INSTR scan.");

            NotePageResult fallbackResult = await ExecuteV5QueryPageAsync(
                lease.Connection,
                criteria,
                terms,
                forceInstrFallback: true,
                cancellationToken).ConfigureAwait(false);

            if (lease.IsWritable && _schemaState is not { IsDegradedReadOnly: true })
            {
                await TryRebuildFtsBestEffortAsync(lease.Connection, cancellationToken).ConfigureAwait(false);
            }

            return fallbackResult;
        }
    }

    public async Task<Note?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using NoteReadConnectionLease lease = await _connectionFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease.IsDatabaseMissing || lease.Connection is null)
        {
            return null;
        }

        await using SqliteCommand command = lease.Connection.CreateCommand();
        command.CommandText = "SELECT * FROM Notes WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id.ToString("D"));

        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? NoteRepository.MapNote(reader)
            : null;
    }

    public async Task<IReadOnlyList<Note>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var distinctIds = ids.Distinct().ToList();
        if (distinctIds.Count == 0)
        {
            return Array.Empty<Note>();
        }

        await using NoteReadConnectionLease lease = await _connectionFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease.IsDatabaseMissing || lease.Connection is null)
        {
            return Array.Empty<Note>();
        }

        await using SqliteCommand command = lease.Connection.CreateCommand();
        string idsJson = JsonSerializer.Serialize(distinctIds.Select(static id => id.ToString("D")));
        command.CommandText = "SELECT * FROM Notes WHERE Id IN (SELECT value FROM json_each($idsJson));";
        command.Parameters.AddWithValue("$idsJson", idsJson);

        return await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountDeletedAsync(CancellationToken cancellationToken = default)
    {
        await using NoteReadConnectionLease lease = await _connectionFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease.IsDatabaseMissing || lease.Connection is null)
        {
            return 0;
        }

        await using SqliteCommand command = lease.Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Notes WHERE IsDeleted = 1;";
        object? scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
    }

    public async Task<IReadOnlyList<Note>> GetAncestorChainAsync(Guid noteId, CancellationToken cancellationToken = default)
    {
        await using NoteReadConnectionLease lease = await _connectionFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease.IsDatabaseMissing || lease.Connection is null)
        {
            return Array.Empty<Note>();
        }

        await using SqliteCommand command = lease.Connection.CreateCommand();
        command.CommandText = $"""
            WITH RECURSIVE Ancestors(Id, ParentNoteId, Depth, Path) AS (
                SELECT p.Id, p.ParentNoteId, 1, '|' || c.Id || '|' || p.Id || '|'
                FROM Notes c
                INNER JOIN Notes p ON p.Id = c.ParentNoteId
                WHERE c.Id = $noteId AND c.ParentNoteId IS NOT NULL AND p.Id <> c.Id
                UNION ALL
                SELECT p.Id, p.ParentNoteId, a.Depth + 1, a.Path || p.Id || '|'
                FROM Ancestors a
                INNER JOIN Notes p ON p.Id = a.ParentNoteId
                WHERE a.ParentNoteId IS NOT NULL
                  AND a.Depth < {MaxRecursiveThreadDepth.ToString(CultureInfo.InvariantCulture)}
                  AND INSTR(a.Path, '|' || p.Id || '|') = 0
            )
            SELECT n.*
            FROM Notes n
            INNER JOIN Ancestors a ON n.Id = a.Id
            ORDER BY a.Depth DESC;
            """;
        command.Parameters.AddWithValue("$noteId", noteId.ToString("D"));

        return await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Note>> GetDeletedNotesReferencedAsParentAsync(CancellationToken cancellationToken = default)
    {
        await using NoteReadConnectionLease lease = await _connectionFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease.IsDatabaseMissing || lease.Connection is null)
        {
            return Array.Empty<Note>();
        }

        await using SqliteCommand command = lease.Connection.CreateCommand();
        command.CommandText = "SELECT * FROM Notes WHERE IsDeleted = 1 AND Id IN (SELECT DISTINCT ParentNoteId FROM Notes WHERE ParentNoteId IS NOT NULL);";
        return await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetAllUsedHashtagsAsync(CancellationToken cancellationToken = default)
    {
        await using NoteReadConnectionLease lease = await _connectionFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease.IsDatabaseMissing || lease.Connection is null)
        {
            return Array.Empty<string>();
        }

        if (lease.SchemaVersion < NoteSchemaInitializer.CurrentSchemaVersion)
        {
            return await GetAllUsedHashtagsV4FallbackAsync(lease.Connection, cancellationToken).ConfigureAwait(false);
        }

        await using SqliteCommand command = lease.Connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT h.NormalizedTag
            FROM NoteHashtags h
            INNER JOIN Notes n ON n.Id = h.NoteId
            WHERE n.IsDeleted = 0
            ORDER BY h.NormalizedTag ASC;
            """;

        var tags = new List<string>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tags.Add(reader.GetString(0));
        }

        return tags;
    }

    public async Task<IReadOnlyList<Note>> GetUpcomingCatalystsAsync(
        CatalystQueryCriteria criteria,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        await using NoteReadConnectionLease lease = await _connectionFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease.IsDatabaseMissing || lease.Connection is null)
        {
            return Array.Empty<Note>();
        }

        if (lease.SchemaVersion < NoteSchemaInitializer.CurrentSchemaVersion)
        {
            return await GetUpcomingCatalystsV4FallbackAsync(lease.Connection, criteria, cancellationToken).ConfigureAwait(false);
        }

        var conditions = new List<string>
        {
            "n.CatalystDate IS NOT NULL",
            "substr(n.CatalystDate, 1, 10) >= $fromDate",
            "substr(n.CatalystDate, 1, 10) <= $toDate",
        };

        await using SqliteCommand command = lease.Connection.CreateCommand();
        command.Parameters.AddWithValue("$fromDate", criteria.FromDateInclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$toDate", criteria.ToDateInclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        AppendDeletionScopePredicate(conditions, criteria.DeletionScope);

        if (criteria.CanonicalTicker is not null)
        {
            string? canonicalTicker = NoteRowCodec.CanonicalizeTicker(criteria.CanonicalTicker);
            if (canonicalTicker is null)
            {
                return Array.Empty<Note>();
            }

            conditions.Add("n.CanonicalTicker = $canonicalTicker");
            command.Parameters.AddWithValue("$canonicalTicker", canonicalTicker);
        }

        command.CommandText = $"""
            SELECT n.*
            FROM Notes n
            WHERE {string.Join(" AND ", conditions)}
            ORDER BY substr(n.CatalystDate, 1, 10) ASC, n.CreatedAtUtcTicks DESC, n.Id DESC;
            """;

        return await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<NoteLatestBodyProjection?> GetLatestBodyForTickerAsync(
        string canonicalTicker,
        CancellationToken cancellationToken = default)
    {
        string? normalizedTicker = NoteRowCodec.CanonicalizeTicker(canonicalTicker);
        if (normalizedTicker is null)
        {
            return null;
        }

        await using NoteReadConnectionLease lease = await _connectionFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease.IsDatabaseMissing || lease.Connection is null)
        {
            return null;
        }

        if (lease.SchemaVersion < NoteSchemaInitializer.CurrentSchemaVersion)
        {
            IReadOnlyDictionary<string, NoteLatestBodyProjection> dict =
                await GetLatestBodiesByTickerV4FallbackAsync(lease.Connection, new[] { normalizedTicker }, cancellationToken).ConfigureAwait(false);
            return dict.TryGetValue(normalizedTicker, out NoteLatestBodyProjection? found) ? found : null;
        }

        await using SqliteCommand command = lease.Connection.CreateCommand();
        command.CommandText = """
            SELECT CanonicalTicker, Body, CreatedAtUtcTicks
            FROM Notes
            WHERE CanonicalTicker = $ticker AND IsDeleted = 0
            ORDER BY CreatedAtUtcTicks DESC, Id DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$ticker", normalizedTicker);

        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new NoteLatestBodyProjection(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt64(2));
    }

    public async Task<IReadOnlyDictionary<string, NoteLatestBodyProjection>> GetLatestBodiesByTickerAsync(
        IReadOnlyCollection<string> canonicalTickers,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(canonicalTickers);

        var normalizedTickers = new HashSet<string>(StringComparer.Ordinal);
        foreach (string ticker in canonicalTickers)
        {
            string? canonical = NoteRowCodec.CanonicalizeTicker(ticker);
            if (canonical is not null)
            {
                normalizedTickers.Add(canonical);
            }
        }

        if (normalizedTickers.Count == 0)
        {
            return ImmutableDictionary<string, NoteLatestBodyProjection>.Empty;
        }

        await using NoteReadConnectionLease lease = await _connectionFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease.IsDatabaseMissing || lease.Connection is null)
        {
            return ImmutableDictionary<string, NoteLatestBodyProjection>.Empty;
        }

        if (lease.SchemaVersion < NoteSchemaInitializer.CurrentSchemaVersion)
        {
            return await GetLatestBodiesByTickerV4FallbackAsync(lease.Connection, normalizedTickers, cancellationToken).ConfigureAwait(false);
        }

        await using SqliteCommand command = lease.Connection.CreateCommand();
        command.CommandText = """
            WITH Ranked AS (
                SELECT
                    CanonicalTicker,
                    Body,
                    CreatedAtUtcTicks,
                    ROW_NUMBER() OVER (PARTITION BY CanonicalTicker ORDER BY CreatedAtUtcTicks DESC, Id DESC) AS RowNum
                FROM Notes
                WHERE IsDeleted = 0
                  AND CanonicalTicker IN (SELECT value FROM json_each($tickersJson))
            )
            SELECT CanonicalTicker, Body, CreatedAtUtcTicks
            FROM Ranked
            WHERE RowNum = 1;
            """;
        command.Parameters.AddWithValue("$tickersJson", JsonSerializer.Serialize(normalizedTickers));

        var results = new Dictionary<string, NoteLatestBodyProjection>(normalizedTickers.Count, StringComparer.Ordinal);
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string ticker = reader.GetString(0);
            results[ticker] = new NoteLatestBodyProjection(ticker, reader.GetString(1), reader.GetInt64(2));
        }

        return results;
    }

    private async Task<NotePageResult> ExecuteV5QueryPageAsync(
        SqliteConnection connection,
        NoteQueryCriteria criteria,
        SearchTermsPartition terms,
        bool forceInstrFallback,
        CancellationToken cancellationToken)
    {
        int pageSize = Math.Max(1, criteria.PageSize);
        int offset = Math.Max(0, criteria.Offset);
        int? scanLimit = null;
        if (criteria.ShortKeywordScanRowLimit is { } requestedLimit)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(requestedLimit, 0, nameof(criteria));
            scanLimit = requestedLimit;
        }
        string orderByClause = BuildOrderByClause(criteria.SortOrder, alias: "n");
        string windowOrderByClause = BuildOrderByClause(criteria.SortOrder, alias: "w");

        List<string> ftsTerms = forceInstrFallback ? new List<string>() : terms.FtsTerms;
        List<string> instrTerms = forceInstrFallback ? terms.AllTerms : terms.ShortTerms;

        bool hasTextFilter = ftsTerms.Count > 0 || instrTerms.Count > 0;
        bool isShortOnlyOrAnyHybrid = hasTextFilter &&
            ((ftsTerms.Count == 0 && instrTerms.Count > 0) ||
             (criteria.TextMatchMode == NoteTextMatchMode.Any && ftsTerms.Count > 0 && instrTerms.Count > 0));

        bool isSearchTruncated = false;
        List<Note> fetchedNotes;
        int? totalMatchedCount = null;

        if (!isShortOnlyOrAnyHybrid)
        {
            await using SqliteCommand command = connection.CreateCommand();
            var structuralConditions = new List<string>();
            BuildStructuralPredicates(structuralConditions, command, criteria, includeRootFilter: criteria.ContextMode == NoteContextMode.TimelineRootsWithDescendants && !hasTextFilter);

            if (ftsTerms.Count > 0)
            {
                string ftsOp = criteria.TextMatchMode == NoteTextMatchMode.All ? " AND " : " OR ";
                string ftsMatchExpr = string.Join(ftsOp, ftsTerms.Select(QuoteFts));
                structuralConditions.Add("n.rowid IN (SELECT rowid FROM NotesFts WHERE NotesFts MATCH $ftsMatch)");
                command.Parameters.AddWithValue("$ftsMatch", ftsMatchExpr);
            }

            if (instrTerms.Count > 0)
            {
                // Reached only in All mode when |F| >= 1 and |S| >= 1 (FTS5 pre-filters candidates).
                for (int i = 0; i < instrTerms.Count; i++)
                {
                    string paramName = $"$instr{i}";
                    structuralConditions.Add($"INSTR(n.NormalizedBody, {paramName}) > 0");
                    command.Parameters.AddWithValue(paramName, instrTerms[i]);
                }
            }

            string whereSql = structuralConditions.Count > 0 ? $"WHERE {string.Join(" AND ", structuralConditions)}" : string.Empty;

            if (criteria.CountMode == NoteCountMode.ExactTotal)
            {
                await using SqliteCommand countCommand = connection.CreateCommand();
                CloneParameters(command, countCommand);
                countCommand.CommandText = $"SELECT COUNT(*) FROM Notes n {whereSql};";
                totalMatchedCount = Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            var pagedConditions = new List<string>(structuralConditions);
            AppendCursorPredicate(pagedConditions, command, criteria.Cursor, criteria.SortOrder, alias: "n");
            string pagedWhereSql = pagedConditions.Count > 0 ? $"WHERE {string.Join(" AND ", pagedConditions)}" : string.Empty;

            command.CommandText = BuildPagedSelectSql("Notes n", pagedWhereSql, orderByClause, pageSize + 1, criteria.Cursor is null ? offset : 0, command);
            fetchedNotes = await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);
        }
        else if (ftsTerms.Count == 0)
        {
            // Short keywords only (1-2 Runes) or forced INSTR fallback.
            await using SqliteCommand command = connection.CreateCommand();
            var structuralConditions = new List<string>();
            BuildStructuralPredicates(structuralConditions, command, criteria, includeRootFilter: false);

            var instrConditions = new List<string>(instrTerms.Count);
            for (int i = 0; i < instrTerms.Count; i++)
            {
                string paramName = $"$instr{i}";
                instrConditions.Add($"INSTR(w.NormalizedBody, {paramName}) > 0");
                command.Parameters.AddWithValue(paramName, instrTerms[i]);
            }

            string instrOp = criteria.TextMatchMode == NoteTextMatchMode.All ? " AND " : " OR ";
            string instrPredicate = $"({string.Join(instrOp, instrConditions)})";

            string baseWhereSql = structuralConditions.Count > 0 ? $"WHERE {string.Join(" AND ", structuralConditions)}" : string.Empty;
            string windowLimitSql = scanLimit is { } limit
                ? $"LIMIT {(limit + 1).ToString(CultureInfo.InvariantCulture)}"
                : string.Empty;

            if (scanLimit is { } boundedLimit)
            {
                await using SqliteCommand probeCommand = connection.CreateCommand();
                CloneParameters(command, probeCommand);
                probeCommand.CommandText = $"""
                    SELECT COUNT(*) FROM (
                        SELECT 1 FROM Notes n
                        {baseWhereSql}
                        ORDER BY {orderByClause}
                        {windowLimitSql}
                    );
                    """;
                int probedCount = Convert.ToInt32(await probeCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                isSearchTruncated = probedCount > boundedLimit;
            }

            string windowFilterSql = scanLimit is { } activeLimit
                ? $"""
                  WITH CandidateWindow AS (
                      SELECT n.*
                      FROM Notes n
                      {baseWhereSql}
                      ORDER BY {orderByClause}
                      LIMIT {activeLimit.ToString(CultureInfo.InvariantCulture)}
                  )
                  """
                : $"""
                  WITH CandidateWindow AS (
                      SELECT n.*
                      FROM Notes n
                      {baseWhereSql}
                  )
                  """;

            if (criteria.CountMode == NoteCountMode.ExactTotal)
            {
                await using SqliteCommand countCommand = connection.CreateCommand();
                CloneParameters(command, countCommand);
                countCommand.CommandText = $"""
                    {windowFilterSql}
                    SELECT COUNT(*) FROM CandidateWindow w
                    WHERE {instrPredicate};
                    """;
                totalMatchedCount = Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            var outerConditions = new List<string> { instrPredicate };
            AppendCursorPredicate(outerConditions, command, criteria.Cursor, criteria.SortOrder, alias: "w");
            string outerWhereSql = $"WHERE {string.Join(" AND ", outerConditions)}";

            command.CommandText = $"""
                {windowFilterSql}
                {BuildPagedSelectSql("CandidateWindow w", outerWhereSql, windowOrderByClause, pageSize + 1, criteria.Cursor is null ? offset : 0, command)}
                """;
            fetchedNotes = await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // Any mode hybrid: |F| >= 1 AND |S| >= 1.
            // Union FTS5 matches (with structural filters) and CandidateWindow INSTR matches (with structural filters), then sort & page.
            await using SqliteCommand command = connection.CreateCommand();
            var structuralConditions = new List<string>();
            BuildStructuralPredicates(structuralConditions, command, criteria, includeRootFilter: false);
            string baseWhereSql = structuralConditions.Count > 0 ? $"WHERE {string.Join(" AND ", structuralConditions)}" : string.Empty;

            string ftsMatchExpr = string.Join(" OR ", ftsTerms.Select(QuoteFts));
            command.Parameters.AddWithValue("$ftsMatch", ftsMatchExpr);

            var instrConditions = new List<string>(instrTerms.Count);
            for (int i = 0; i < instrTerms.Count; i++)
            {
                string paramName = $"$instr{i}";
                instrConditions.Add($"INSTR(w.NormalizedBody, {paramName}) > 0");
                command.Parameters.AddWithValue(paramName, instrTerms[i]);
            }

            string instrPredicate = $"({string.Join(" OR ", instrConditions)})";

            if (scanLimit is { } boundedLimit)
            {
                await using SqliteCommand probeCommand = connection.CreateCommand();
                CloneParameters(command, probeCommand);
                probeCommand.CommandText = $"""
                    SELECT COUNT(*) FROM (
                        SELECT 1 FROM Notes n
                        {baseWhereSql}
                        ORDER BY {orderByClause}
                        LIMIT {(boundedLimit + 1).ToString(CultureInfo.InvariantCulture)}
                    );
                    """;
                int probedCount = Convert.ToInt32(await probeCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                isSearchTruncated = probedCount > boundedLimit;
            }

            string candidateWindowCte = scanLimit is { } activeLimit
                ? $"""
                  CandidateWindow AS (
                      SELECT n.*
                      FROM Notes n
                      {baseWhereSql}
                      ORDER BY {orderByClause}
                      LIMIT {activeLimit.ToString(CultureInfo.InvariantCulture)}
                  )
                  """
                : $"""
                  CandidateWindow AS (
                      SELECT n.*
                      FROM Notes n
                      {baseWhereSql}
                  )
                  """;

            string ftsWherePrefix = structuralConditions.Count > 0 ? $"{baseWhereSql} AND " : "WHERE ";
            string unionCte = $"""
                WITH {candidateWindowCte},
                MatchedIds AS (
                    SELECT n.Id
                    FROM Notes n
                    {ftsWherePrefix}n.rowid IN (SELECT rowid FROM NotesFts WHERE NotesFts MATCH $ftsMatch)
                    UNION
                    SELECT w.Id
                    FROM CandidateWindow w
                    WHERE {instrPredicate}
                )
                """;

            if (criteria.CountMode == NoteCountMode.ExactTotal)
            {
                await using SqliteCommand countCommand = connection.CreateCommand();
                CloneParameters(command, countCommand);
                countCommand.CommandText = $"""
                    {unionCte}
                    SELECT COUNT(*) FROM MatchedIds;
                    """;
                totalMatchedCount = Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            var outerConditions = new List<string> { "n.Id IN (SELECT Id FROM MatchedIds)" };
            AppendCursorPredicate(outerConditions, command, criteria.Cursor, criteria.SortOrder, alias: "n");
            string outerWhereSql = $"WHERE {string.Join(" AND ", outerConditions)}";

            command.CommandText = $"""
                {unionCte}
                {BuildPagedSelectSql("Notes n", outerWhereSql, orderByClause, pageSize + 1, criteria.Cursor is null ? offset : 0, command)}
                """;
            fetchedNotes = await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);
        }

        bool hasMore = fetchedNotes.Count > pageSize;
        IReadOnlyList<Note> pageItems = hasMore ? fetchedNotes.Take(pageSize).ToList() : fetchedNotes;
        NoteQueryCursor? nextCursor = hasMore && pageItems.Count > 0
            ? new NoteQueryCursor(
                pageItems[^1].IsPinned,
                NoteRowCodec.ToUtcTicks(pageItems[^1].CreatedAt),
                pageItems[^1].Id.ToString("D"))
            : null;

        IReadOnlyList<Note> descendants = Array.Empty<Note>();
        if (criteria.ContextMode == NoteContextMode.TimelineRootsWithDescendants && pageItems.Count > 0)
        {
            descendants = await LoadDescendantsForRootsAsync(connection, pageItems, cancellationToken).ConfigureAwait(false);
        }

        return new NotePageResult(
            pageItems,
            descendants,
            nextCursor,
            hasMore,
            totalMatchedCount,
            isSearchTruncated);
    }

    private static async Task<IReadOnlyList<Note>> LoadDescendantsForRootsAsync(
        SqliteConnection connection,
        IReadOnlyList<Note> roots,
        CancellationToken cancellationToken)
    {
        if (roots.Count == 0)
        {
            return Array.Empty<Note>();
        }

        await using SqliteCommand command = connection.CreateCommand();
        string rootIdsJson = JsonSerializer.Serialize(roots.Select(static r => r.Id.ToString("D")));
        command.CommandText = $"""
            WITH RECURSIVE Descendants(Id, Depth, Path) AS (
                SELECT n.Id, 1, '|' || n.ParentNoteId || '|' || n.Id || '|'
                FROM Notes n
                WHERE n.ParentNoteId IN (SELECT value FROM json_each($rootIdsJson)) AND n.Id <> n.ParentNoteId
                UNION ALL
                SELECT n.Id, d.Depth + 1, d.Path || n.Id || '|'
                FROM Notes n
                INNER JOIN Descendants d ON n.ParentNoteId = d.Id
                WHERE d.Depth < {MaxRecursiveThreadDepth.ToString(CultureInfo.InvariantCulture)}
                  AND INSTR(d.Path, '|' || n.Id || '|') = 0
            )
            SELECT DISTINCT n.*
            FROM Notes n
            INNER JOIN Descendants d ON n.Id = d.Id;
            """;
        command.Parameters.AddWithValue("$rootIdsJson", rootIdsJson);

        return await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private async Task<NotePageResult> QueryPageV4FallbackAsync(
        SqliteConnection connection,
        NoteQueryCriteria criteria,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        var conditions = new List<string>();
        AppendDeletionScopePredicate(conditions, criteria.DeletionScope);
        string whereSql = conditions.Count > 0 ? $"WHERE {string.Join(" AND ", conditions)}" : string.Empty;
        command.CommandText = $"SELECT * FROM Notes n {whereSql};";

        List<Note> allScopedNotes = await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);
        SearchTermsPartition terms = PartitionSearchTerms(criteria.NormalizedSearchTerms);
        bool hasTextFilter = terms.AllTerms.Count > 0;

        string? normalizedHashtag = string.IsNullOrWhiteSpace(criteria.NormalizedHashtag)
            ? null
            : NoteRowCodec.NormalizeTag(criteria.NormalizedHashtag);
        if (string.IsNullOrEmpty(normalizedHashtag))
        {
            normalizedHashtag = null;
        }

        string? canonicalFilterTicker = criteria.CanonicalTicker is not null
            ? NoteRowCodec.CanonicalizeTicker(criteria.CanonicalTicker)
            : null;
        bool impossibleTicker = criteria.CanonicalTicker is not null && canonicalFilterTicker is null;

        ImmutableHashSet<string>? scopeSet = CanonicalizeTickerSet(criteria.ScopeTickers);
        ImmutableHashSet<string>? regTagSet = CanonicalizeTickerSet(criteria.RegisteredTagTickers);
        ImmutableHashSet<string>? selectedSet = CanonicalizeTickerSet(criteria.SelectedTickers);

        var filterCriteria = new NoteFilterCriteria
        {
            ScopeTickers = scopeSet,
            RegisteredTagTickers = regTagSet,
            SelectedTickers = selectedSet,
            NoTickerOnly = criteria.TickerFilterScope == NoteTickerFilterScope.UntickeredOnly,
            PeriodStartInclusive = criteria.PeriodStartInclusive,
            PeriodEndInclusive = criteria.PeriodEndInclusive,
        };

        long? updatedAfterTicks = criteria.UpdatedAfterExclusive is { } ua ? NoteRowCodec.ToUtcTicks(ua) : null;
        bool requireRoot = criteria.ContextMode == NoteContextMode.TimelineRootsWithDescendants && !hasTextFilter;

        var matched = new List<Note>();
        if (!impossibleTicker)
        {
            foreach (Note note in allScopedNotes)
            {
                if (requireRoot && note.ParentNoteId is not null)
                {
                    continue;
                }

                if (!NoteFilterEngine.Matches(note, filterCriteria))
                {
                    continue;
                }

                if (canonicalFilterTicker is not null &&
                    !string.Equals(NoteRowCodec.CanonicalizeTicker(note.RelatedTicker), canonicalFilterTicker, StringComparison.Ordinal))
                {
                    continue;
                }

                if (updatedAfterTicks is { } uaTicks && NoteRowCodec.ToUtcTicks(note.UpdatedAt) <= uaTicks)
                {
                    continue;
                }

                if (normalizedHashtag is not null &&
                    !NoteRowCodec.ExtractDistinctNormalizedTags(note.Body).Contains(normalizedHashtag, StringComparer.Ordinal))
                {
                    continue;
                }

                if (hasTextFilter && !MatchesNormalizedTermsV4(note.Body, terms.AllTerms, criteria.TextMatchMode))
                {
                    continue;
                }

                matched.Add(note);
            }
        }

        matched.Sort((a, b) => CompareNotes(a, b, criteria.SortOrder));

        int? totalMatchedCount = criteria.CountMode == NoteCountMode.ExactTotal ? matched.Count : null;
        int pageSize = Math.Max(1, criteria.PageSize);
        int offset = Math.Max(0, criteria.Offset);

        IEnumerable<Note> sliced = matched;
        if (criteria.Cursor is { } cursor)
        {
            sliced = matched.Where(n => IsAfterCursor(n, cursor, criteria.SortOrder));
        }
        else if (offset > 0)
        {
            sliced = matched.Skip(offset);
        }

        List<Note> fetched = sliced.Take(pageSize + 1).ToList();
        bool hasMore = fetched.Count > pageSize;
        IReadOnlyList<Note> pageItems = hasMore ? fetched.Take(pageSize).ToList() : fetched;
        NoteQueryCursor? nextCursor = hasMore && pageItems.Count > 0
            ? new NoteQueryCursor(
                pageItems[^1].IsPinned,
                NoteRowCodec.ToUtcTicks(pageItems[^1].CreatedAt),
                pageItems[^1].Id.ToString("D"))
            : null;

        IReadOnlyList<Note> descendants = Array.Empty<Note>();
        if (criteria.ContextMode == NoteContextMode.TimelineRootsWithDescendants && pageItems.Count > 0)
        {
            descendants = await CollectDescendantsInMemoryV4Async(connection, pageItems, cancellationToken).ConfigureAwait(false);
        }

        return new NotePageResult(
            pageItems,
            descendants,
            nextCursor,
            hasMore,
            totalMatchedCount,
            IsSearchTruncated: false);
    }

    private static async Task<IReadOnlyList<Note>> CollectDescendantsInMemoryV4Async(
        SqliteConnection connection,
        IReadOnlyList<Note> roots,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM Notes WHERE ParentNoteId IS NOT NULL;";
        List<Note> allReplies = await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);

        var byParent = new Dictionary<Guid, List<Note>>();
        foreach (Note reply in allReplies)
        {
            if (reply.ParentNoteId is { } parentId)
            {
                if (!byParent.TryGetValue(parentId, out List<Note>? list))
                {
                    list = new List<Note>();
                    byParent[parentId] = list;
                }

                list.Add(reply);
            }
        }

        var visited = new HashSet<Guid>();
        var queue = new Queue<(Guid Id, int Depth)>();
        foreach (Note root in roots)
        {
            visited.Add(root.Id);
            queue.Enqueue((root.Id, 0));
        }

        var descendants = new List<Note>();
        while (queue.Count > 0)
        {
            (Guid currentId, int depth) = queue.Dequeue();
            if (depth >= MaxRecursiveThreadDepth || !byParent.TryGetValue(currentId, out List<Note>? children))
            {
                continue;
            }

            foreach (Note child in children)
            {
                if (visited.Add(child.Id))
                {
                    descendants.Add(child);
                    queue.Enqueue((child.Id, depth + 1));
                }
            }
        }

        return descendants;
    }

    private static async Task<IReadOnlyList<string>> GetAllUsedHashtagsV4FallbackAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT Body FROM Notes WHERE IsDeleted = 0;";

        var tags = new HashSet<string>(StringComparer.Ordinal);
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string body = reader.GetString(0);
            foreach (string tag in NoteRowCodec.ExtractDistinctNormalizedTags(body))
            {
                tags.Add(tag);
            }
        }

        var sorted = tags.ToList();
        sorted.Sort(StringComparer.Ordinal);
        return sorted;
    }

    private static async Task<IReadOnlyList<Note>> GetUpcomingCatalystsV4FallbackAsync(
        SqliteConnection connection,
        CatalystQueryCriteria criteria,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        var conditions = new List<string>
        {
            "n.CatalystDate IS NOT NULL",
            "substr(n.CatalystDate, 1, 10) >= $fromDate",
            "substr(n.CatalystDate, 1, 10) <= $toDate",
        };
        command.Parameters.AddWithValue("$fromDate", criteria.FromDateInclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$toDate", criteria.ToDateInclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        AppendDeletionScopePredicate(conditions, criteria.DeletionScope);

        command.CommandText = $"SELECT n.* FROM Notes n WHERE {string.Join(" AND ", conditions)};";
        List<Note> notes = await ReadNotesAsync(command, cancellationToken).ConfigureAwait(false);

        if (criteria.CanonicalTicker is not null)
        {
            string? canonicalTicker = NoteRowCodec.CanonicalizeTicker(criteria.CanonicalTicker);
            if (canonicalTicker is null)
            {
                return Array.Empty<Note>();
            }

            notes = notes
                .Where(n => string.Equals(NoteRowCodec.CanonicalizeTicker(n.RelatedTicker), canonicalTicker, StringComparison.Ordinal))
                .ToList();
        }

        notes.Sort(CatalystNoteOrdering.Compare);

        return notes;
    }

    private static async Task<IReadOnlyDictionary<string, NoteLatestBodyProjection>> GetLatestBodiesByTickerV4FallbackAsync(
        SqliteConnection connection,
        IReadOnlyCollection<string> canonicalTickers,
        CancellationToken cancellationToken)
    {
        var targetSet = new HashSet<string>(canonicalTickers, StringComparer.Ordinal);
        var results = new Dictionary<string, NoteLatestBodyProjection>(targetSet.Count, StringComparer.Ordinal);
        var latestIds = new Dictionary<string, string>(targetSet.Count, StringComparer.Ordinal);

        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT Id, RelatedTicker, Body, CreatedAt FROM Notes WHERE IsDeleted = 0 AND RelatedTicker IS NOT NULL;";

        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string id = reader.GetString(0);
            string? relatedTicker = reader.IsDBNull(1) ? null : reader.GetString(1);
            string? canonical = NoteRowCodec.CanonicalizeTicker(relatedTicker);
            if (canonical is null || !targetSet.Contains(canonical))
            {
                continue;
            }

            string body = reader.GetString(2);
            long createdAtUtcTicks = NoteRowCodec.ToUtcTicks(NoteRowCodec.DeserializeDateTime(reader.GetString(3)));

            if (!results.TryGetValue(canonical, out NoteLatestBodyProjection? existing) ||
                createdAtUtcTicks > existing.CreatedAtUtcTicks ||
                (createdAtUtcTicks == existing.CreatedAtUtcTicks && string.CompareOrdinal(id, latestIds[canonical]) > 0))
            {
                results[canonical] = new NoteLatestBodyProjection(canonical, body, createdAtUtcTicks);
                latestIds[canonical] = id;
            }
        }

        return results;
    }

    private async Task TryRebuildFtsBestEffortAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await using SqliteCommand rebuildCommand = connection.CreateCommand();
            rebuildCommand.CommandText = "INSERT INTO NotesFts(NotesFts) VALUES('rebuild');";
            await rebuildCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Successfully rebuilt NotesFts index after corruption detection.");
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Best-effort NotesFts rebuild failed; search fallback results remain valid.");
        }
    }

    private static bool IsFtsCorruptionError(SqliteException ex)
    {
        return ex.SqliteErrorCode is SqliteCorrupt or SqliteNotADb ||
               ex.SqliteExtendedErrorCode == SqliteCorruptVtab ||
               (ex.SqliteErrorCode == SqliteErrorGeneric &&
                ex.Message.Contains("NotesFts", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Indicates whether the existing effective-term limit omits a distinct normalized
    /// term. Uses the same ordered normalization as the query without changing its input.</summary>
    public static bool HasOmittedEffectiveSearchTerms(ImmutableArray<string> terms)
    {
        int count = 0;
        foreach (string _ in NoteRowCodec.EnumerateDistinctNormalizedSearchTerms(terms))
        {
            if (++count > MaxSearchTerms)
            {
                return true;
            }
        }
        return false;
    }

    internal static SearchTermsPartition PartitionSearchTerms(ImmutableArray<string> rawTerms)
    {
        if (rawTerms.IsDefaultOrEmpty)
        {
            return SearchTermsPartition.Empty;
        }

        var allTerms = new List<string>();
        var ftsTerms = new List<string>();
        var shortTerms = new List<string>();

        foreach (string token in NoteRowCodec.EnumerateDistinctNormalizedSearchTerms(rawTerms))
        {
            allTerms.Add(token);
            if (CountRunes(token) >= 3)
            {
                ftsTerms.Add(token);
            }
            else
            {
                shortTerms.Add(token);
            }

            if (allTerms.Count == MaxSearchTerms)
            {
                break;
            }
        }

        return new SearchTermsPartition(allTerms, ftsTerms, shortTerms);
    }

    private static int CountRunes(string text)
    {
        int count = 0;
        foreach (Rune _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    private static string QuoteFts(string token) => $"\"{token.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static void BuildStructuralPredicates(
        List<string> conditions,
        SqliteCommand command,
        NoteQueryCriteria criteria,
        bool includeRootFilter)
    {
        if (includeRootFilter)
        {
            conditions.Add(criteria.DeletionScope == NoteDeletionScope.ActiveOnly
                ? "(n.ParentNoteId IS NULL OR EXISTS (SELECT 1 FROM Notes p WHERE p.Id = n.ParentNoteId AND p.IsDeleted = 1))"
                : "n.ParentNoteId IS NULL");
        }

        AppendDeletionScopePredicate(conditions, criteria.DeletionScope);

        if (criteria.TickerFilterScope == NoteTickerFilterScope.UntickeredOnly)
        {
            conditions.Add("n.CanonicalTicker IS NULL");
        }

        AppendTickerSetPredicate(conditions, command, "n.CanonicalTicker", criteria.ScopeTickers, "$scopeTickers");
        AppendTickerSetPredicate(conditions, command, "n.CanonicalTicker", criteria.RegisteredTagTickers, "$regTagTickers");
        AppendTickerSetPredicate(conditions, command, "n.CanonicalTicker", criteria.SelectedTickers, "$selectedTickers");

        if (criteria.CanonicalTicker is not null)
        {
            string? canonicalTicker = NoteRowCodec.CanonicalizeTicker(criteria.CanonicalTicker);
            if (canonicalTicker is null)
            {
                conditions.Add("1 = 0");
            }
            else
            {
                conditions.Add("n.CanonicalTicker = $canonicalTicker");
                command.Parameters.AddWithValue("$canonicalTicker", canonicalTicker);
            }
        }

        if (criteria.PeriodStartInclusive is { } periodStart)
        {
            conditions.Add("n.CreatedAtUtcTicks >= $periodStartTicks");
            command.Parameters.AddWithValue("$periodStartTicks", NoteRowCodec.ToUtcTicks(periodStart));
        }

        if (criteria.PeriodEndInclusive is { } periodEnd)
        {
            conditions.Add("n.CreatedAtUtcTicks <= $periodEndTicks");
            command.Parameters.AddWithValue("$periodEndTicks", NoteRowCodec.ToUtcTicks(periodEnd));
        }

        if (criteria.UpdatedAfterExclusive is { } updatedAfter)
        {
            conditions.Add("n.UpdatedAtUtcTicks > $updatedAfterUtcTicks");
            command.Parameters.AddWithValue("$updatedAfterUtcTicks", NoteRowCodec.ToUtcTicks(updatedAfter));
        }

        if (!string.IsNullOrWhiteSpace(criteria.NormalizedHashtag))
        {
            string normalizedTag = NoteRowCodec.NormalizeTag(criteria.NormalizedHashtag);
            if (normalizedTag.Length > 0)
            {
                conditions.Add("EXISTS (SELECT 1 FROM NoteHashtags h WHERE h.NoteId = n.Id AND h.NormalizedTag = $normalizedHashtag)");
                command.Parameters.AddWithValue("$normalizedHashtag", normalizedTag);
            }
        }
    }

    private static void AppendDeletionScopePredicate(List<string> conditions, NoteDeletionScope scope)
    {
        switch (scope)
        {
            case NoteDeletionScope.ActiveOnly:
                conditions.Add("n.IsDeleted = 0");
                break;
            case NoteDeletionScope.DeletedOnly:
                conditions.Add("n.IsDeleted = 1");
                break;
            case NoteDeletionScope.All:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scope), scope, null);
        }
    }

    private static void AppendTickerSetPredicate(
        List<string> conditions,
        SqliteCommand command,
        string columnName,
        ImmutableHashSet<string>? tickers,
        string paramName)
    {
        if (tickers is null)
        {
            return;
        }

        ImmutableHashSet<string>? canonicalSet = CanonicalizeTickerSet(tickers);
        if (canonicalSet is null || canonicalSet.Count == 0)
        {
            conditions.Add("1 = 0");
            return;
        }

        conditions.Add($"{columnName} IN (SELECT value FROM json_each({paramName}))");
        command.Parameters.AddWithValue(paramName, JsonSerializer.Serialize(canonicalSet));
    }

    private static ImmutableHashSet<string>? CanonicalizeTickerSet(ImmutableHashSet<string>? tickers)
    {
        if (tickers is null)
        {
            return null;
        }

        var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string ticker in tickers)
        {
            string? canonical = NoteRowCodec.CanonicalizeTicker(ticker);
            if (canonical is not null)
            {
                builder.Add(canonical);
            }
        }

        return builder.ToImmutable();
    }

    private static string BuildOrderByClause(NoteQuerySortOrder sortOrder, string alias) => sortOrder switch
    {
        NoteQuerySortOrder.PinnedThenNewest => $"{alias}.IsPinned DESC, {alias}.CreatedAtUtcTicks DESC, {alias}.Id DESC",
        NoteQuerySortOrder.NewestFirst => $"{alias}.CreatedAtUtcTicks DESC, {alias}.Id DESC",
        _ => throw new ArgumentOutOfRangeException(nameof(sortOrder), sortOrder, null),
    };

    private static void AppendCursorPredicate(
        List<string> conditions,
        SqliteCommand command,
        NoteQueryCursor? cursor,
        NoteQuerySortOrder sortOrder,
        string alias)
    {
        if (cursor is null)
        {
            return;
        }

        command.Parameters.AddWithValue("$cursorTicks", cursor.CreatedAtUtcTicks);
        command.Parameters.AddWithValue("$cursorId", cursor.Id);

        if (sortOrder == NoteQuerySortOrder.PinnedThenNewest)
        {
            command.Parameters.AddWithValue("$cursorPinned", cursor.IsPinned ? 1 : 0);
            conditions.Add(
                $"({alias}.IsPinned < $cursorPinned OR " +
                $"({alias}.IsPinned = $cursorPinned AND {alias}.CreatedAtUtcTicks < $cursorTicks) OR " +
                $"({alias}.IsPinned = $cursorPinned AND {alias}.CreatedAtUtcTicks = $cursorTicks AND {alias}.Id < $cursorId))");
        }
        else
        {
            conditions.Add(
                $"({alias}.CreatedAtUtcTicks < $cursorTicks OR " +
                $"({alias}.CreatedAtUtcTicks = $cursorTicks AND {alias}.Id < $cursorId))");
        }
    }

    private static string BuildPagedSelectSql(
        string fromClause,
        string whereSql,
        string orderByClause,
        int limit,
        int offset,
        SqliteCommand command)
    {
        command.Parameters.AddWithValue("$limit", limit);
        if (offset > 0)
        {
            command.Parameters.AddWithValue("$offset", offset);
            return $"SELECT * FROM {fromClause} {whereSql} ORDER BY {orderByClause} LIMIT $limit OFFSET $offset;";
        }

        return $"SELECT * FROM {fromClause} {whereSql} ORDER BY {orderByClause} LIMIT $limit;";
    }

    private static void CloneParameters(SqliteCommand source, SqliteCommand destination)
    {
        foreach (SqliteParameter parameter in source.Parameters)
        {
            destination.Parameters.AddWithValue(parameter.ParameterName, parameter.Value ?? DBNull.Value);
        }
    }

    private static bool MatchesNormalizedTermsV4(
        string body,
        IReadOnlyList<string> normalizedTerms,
        NoteTextMatchMode matchMode)
    {
        string normalizedBody = NoteRowCodec.NormalizeBody(body);
        if (matchMode == NoteTextMatchMode.All)
        {
            for (int i = 0; i < normalizedTerms.Count; i++)
            {
                if (!normalizedBody.Contains(normalizedTerms[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        for (int i = 0; i < normalizedTerms.Count; i++)
        {
            if (normalizedBody.Contains(normalizedTerms[i], StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static int CompareNotes(Note a, Note b, NoteQuerySortOrder sortOrder)
    {
        if (sortOrder == NoteQuerySortOrder.PinnedThenNewest)
        {
            int pinCompare = b.IsPinned.CompareTo(a.IsPinned);
            if (pinCompare != 0)
            {
                return pinCompare;
            }
        }

        int ticksCompare = NoteRowCodec.ToUtcTicks(b.CreatedAt).CompareTo(NoteRowCodec.ToUtcTicks(a.CreatedAt));
        if (ticksCompare != 0)
        {
            return ticksCompare;
        }

        return string.CompareOrdinal(b.Id.ToString("D"), a.Id.ToString("D"));
    }

    private static bool IsAfterCursor(Note note, NoteQueryCursor cursor, NoteQuerySortOrder sortOrder)
    {
        long noteTicks = NoteRowCodec.ToUtcTicks(note.CreatedAt);
        string noteId = note.Id.ToString("D");

        if (sortOrder == NoteQuerySortOrder.PinnedThenNewest)
        {
            int notePinned = note.IsPinned ? 1 : 0;
            int cursorPinned = cursor.IsPinned ? 1 : 0;
            if (notePinned != cursorPinned)
            {
                return notePinned < cursorPinned;
            }
        }

        if (noteTicks != cursor.CreatedAtUtcTicks)
        {
            return noteTicks < cursor.CreatedAtUtcTicks;
        }

        return string.CompareOrdinal(noteId, cursor.Id) < 0;
    }

    private static async Task<List<Note>> ReadNotesAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        var results = new List<Note>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(NoteRepository.MapNote(reader));
        }

        return results;
    }

    internal sealed record SearchTermsPartition(
        List<string> AllTerms,
        List<string> FtsTerms,
        List<string> ShortTerms)
    {
        public static readonly SearchTermsPartition Empty = new(new List<string>(), new List<string>(), new List<string>());
    }
}
