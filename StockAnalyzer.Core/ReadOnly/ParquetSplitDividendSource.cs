using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// DuckDB-backed read-only reader of <c>date, close, dividends, stock_splits</c> from daily Parquet files.
/// Preserves <see langword="null"/> corporate-action entries (including legacy 6-column files) and never creates files.
/// </summary>
public sealed class ParquetSplitDividendSource : ISplitDividendSource
{
    public const int DefaultCacheCapacity = 512;
    private const string ParquetSearchPattern = "*.parquet";

    private readonly MarketDataSettings _settings;
    private readonly IReadOnlyParquetConnectionPool? _readPool;
    private readonly DuckDBConnectionManager? _dbManager;
    private readonly ILogger<ParquetSplitDividendSource> _logger;
    private readonly BoundedLruCache<ParquetFileCacheKey, IReadOnlyList<SplitDividendRow>> _cache;
    private readonly IDatasetGenerationVerifier? _generationVerifier;

    public ParquetSplitDividendSource(
        IOptions<MarketDataSettings> settings,
        IReadOnlyParquetConnectionPool? readPool = null,
        DuckDBConnectionManager? dbManager = null,
        ILogger<ParquetSplitDividendSource>? logger = null,
        int cacheCapacity = DefaultCacheCapacity,
        IDatasetGenerationVerifier? generationVerifier = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (readPool is null && dbManager is null)
        {
            throw new ArgumentException("Either readPool or dbManager must be provided.");
        }

        _settings = settings.Value;
        _readPool = readPool;
        _dbManager = dbManager;
        _logger = logger ?? NullLogger<ParquetSplitDividendSource>.Instance;
        _cache = new BoundedLruCache<ParquetFileCacheKey, IReadOnlyList<SplitDividendRow>>(cacheCapacity, ParquetFileCacheKeyComparer.Instance);
        _generationVerifier = generationVerifier;
    }

    internal int CacheCount => _cache.Count;

    internal void SeedEntryForTest(string filePath, long length, long lastWriteTimeUtcTicks, IReadOnlyList<SplitDividendRow> rows, string? generationId = null)
        => _cache.TryAdd(new ParquetFileCacheKey(Path.GetFullPath(filePath), length, lastWriteTimeUtcTicks, generationId), rows);

    public async Task<SplitDividendHistory> LoadHistoryAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(canonicalSymbol))
        {
            return SplitDividendHistory.Missing;
        }

        string canonical = TickerSymbol.Canonicalize(canonicalSymbol);
        string dailyDir = PathDiscovery.ResolveDataPathWithoutCreating(_settings.DailyDataPath, MarketDataSettings.DefaultDailyDataPath, ParquetSearchPattern);
        if (!Directory.Exists(dailyDir))
        {
            return SplitDividendHistory.Missing;
        }

        string? filePath = ParquetMarketDataProvider.ResolveFilePath(dailyDir, canonical);
        if (filePath is null)
        {
            return SplitDividendHistory.Missing;
        }

        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            return SplitDividendHistory.Missing;
        }

        string datasetIdentity = DatasetGenerationIdentity.SplitDividend(canonical);
        DatasetGenerationEvidence? evidenceBefore = null;
        bool cacheAllowed = _generationVerifier is null
            || DatasetGenerationIdentity.TryVerify(_generationVerifier, datasetIdentity, out evidenceBefore);

        var cacheKey = new ParquetFileCacheKey(Path.GetFullPath(filePath), info.Length, info.LastWriteTimeUtc.Ticks, evidenceBefore?.GenerationId);
        if (cacheAllowed && _cache.TryGet(cacheKey, out var cached))
        {
            return new SplitDividendHistory(Exists: true, IsReadable: true, Rows: cached);
        }

        try
        {
            IReadOnlyList<SplitDividendRow> rows = await DuckDbParquetReadHelper.ExecuteReadAsync(
                _readPool,
                _dbManager,
                "LoadSplitDividend",
                canonical,
                filePath,
                _logger,
                (conn, ct) => ReadRowsAsync(conn, filePath, ct),
                cancellationToken).ConfigureAwait(false);

            if (cacheAllowed
                && (_generationVerifier is null
                    || (evidenceBefore is not null
                        && DatasetGenerationIdentity.TryVerify(_generationVerifier, datasetIdentity, out DatasetGenerationEvidence? evidenceAfter)
                        && string.Equals(evidenceAfter.GenerationId, evidenceBefore.GenerationId, StringComparison.Ordinal))))
            {
                _cache.TryAdd(cacheKey, rows);
            }
            return new SplitDividendHistory(Exists: true, IsReadable: true, Rows: rows);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read daily corporate-action columns for {Symbol} at {FilePath}.", canonical, filePath);
            return SplitDividendHistory.Unreadable;
        }
    }

    private static async Task<IReadOnlyList<SplitDividendRow>> ReadRowsAsync(
        DbConnection connection,
        string filePath,
        CancellationToken cancellationToken)
    {
        string escaped = ParquetMarketDataProvider.FormatDuckDbPath(filePath);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using (var describeCmd = connection.CreateCommand())
        {
            describeCmd.CommandText = $"DESCRIBE SELECT * FROM read_parquet('{escaped}')";
            using var describeReader = await describeCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await describeReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!describeReader.IsDBNull(0))
                {
                    columns.Add(describeReader.GetString(0));
                }
            }
        }

        if (!columns.Contains("date"))
        {
            throw new InvalidDataException("Daily Parquet file does not contain required 'date' column.");
        }

        string closeExpr = columns.Contains("close") ? "close" : "NULL";
        string dividendsExpr = columns.Contains("dividends") ? "dividends" : "NULL";
        string stockSplitsExpr = columns.Contains("stock_splits") ? "stock_splits" : "NULL";

        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT date, {closeExpr}, {dividendsExpr}, {stockSplitsExpr}
            FROM read_parquet('{escaped}')
            WHERE date IS NOT NULL
            ORDER BY date ASC
            """;

        var rows = new List<SplitDividendRow>();
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (reader.IsDBNull(0)) continue;

            DateOnly date = DuckDbParquetReadHelper.ConvertToDateOnly(reader.GetValue(0));
            decimal? close = DuckDbParquetReadHelper.ReadNullableFloatingOrDecimal(reader.GetValue(1));
            decimal? dividends = DuckDbParquetReadHelper.ReadNullableFloatingOrDecimal(reader.GetValue(2));
            decimal? stockSplits = DuckDbParquetReadHelper.ReadNullableFloatingOrDecimal(reader.GetValue(3));

            rows.Add(new SplitDividendRow(date, dividends, stockSplits, close));
        }

        return Array.AsReadOnly(rows.ToArray());
    }
}
