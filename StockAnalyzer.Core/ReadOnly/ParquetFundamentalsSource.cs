using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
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
/// DuckDB-backed read-only reader for <c>Data/Fundamentals/{canonicalSymbol}.facts.parquet</c>
/// with an LRU cache keyed by file path, byte length, and last write time.
/// Never creates directories or files.
/// </summary>
public sealed class ParquetFundamentalsSource : IReadOnlyFundamentalsSource
{
    public const int DefaultCacheCapacity = 512;
    private const string FactsSuffix = ".facts.parquet";

    private readonly MarketDataSettings _settings;
    private readonly IReadOnlyParquetConnectionPool? _readPool;
    private readonly DuckDBConnectionManager? _dbManager;
    private readonly ILogger<ParquetFundamentalsSource> _logger;
    private readonly BoundedLruCache<ParquetFileCacheKey, IReadOnlyList<FiledFact>> _cache;
    private readonly IDatasetGenerationVerifier? _generationVerifier;

    public ParquetFundamentalsSource(
        IOptions<MarketDataSettings> settings,
        IReadOnlyParquetConnectionPool? readPool = null,
        DuckDBConnectionManager? dbManager = null,
        ILogger<ParquetFundamentalsSource>? logger = null,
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
        _logger = logger ?? NullLogger<ParquetFundamentalsSource>.Instance;
        _cache = new BoundedLruCache<ParquetFileCacheKey, IReadOnlyList<FiledFact>>(cacheCapacity, ParquetFileCacheKeyComparer.Instance);
        _generationVerifier = generationVerifier;
    }

    internal int CacheCount => _cache.Count;

    internal void SeedEntryForTest(string filePath, long length, long lastWriteTimeUtcTicks, IReadOnlyList<FiledFact> facts, string? generationId = null)
        => _cache.TryAdd(new ParquetFileCacheKey(Path.GetFullPath(filePath), length, lastWriteTimeUtcTicks, generationId), facts);

    public async Task<FundamentalsReadResult> LoadFactsAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(canonicalSymbol))
        {
            return FundamentalsReadResult.Missing;
        }

        string canonical = TickerSymbol.Canonicalize(canonicalSymbol);
        if (!AttestedFileNames.IsPlain(canonical))
        {
            return FundamentalsReadResult.Missing;
        }

        string baseDir = ResolveFundamentalsDirectory(_settings);
        if (!Directory.Exists(baseDir))
        {
            return FundamentalsReadResult.Missing;
        }

        string filePath = Path.Combine(baseDir, canonical + FactsSuffix);
        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            return FundamentalsReadResult.Missing;
        }

        string datasetIdentity = DatasetGenerationIdentity.Fundamentals(canonical);
        DatasetGenerationEvidence? evidenceBefore = null;
        bool cacheAllowed = _generationVerifier is null
            || DatasetGenerationIdentity.TryVerify(_generationVerifier, datasetIdentity, out evidenceBefore);

        var cacheKey = new ParquetFileCacheKey(Path.GetFullPath(filePath), info.Length, info.LastWriteTimeUtc.Ticks, evidenceBefore?.GenerationId);
        if (cacheAllowed && _cache.TryGet(cacheKey, out var cached))
        {
            return new FundamentalsReadResult(FundamentalsReadStatus.Read, cached);
        }

        try
        {
            IReadOnlyList<FiledFact> facts = await DuckDbParquetReadHelper.ExecuteReadAsync(
                _readPool,
                _dbManager,
                "LoadFundamentals",
                canonical,
                filePath,
                _logger,
                (conn, ct) => ReadFactsAsync(conn, filePath, ct),
                cancellationToken).ConfigureAwait(false);

            if (cacheAllowed
                && (_generationVerifier is null
                    || (evidenceBefore is not null
                        && DatasetGenerationIdentity.TryVerify(_generationVerifier, datasetIdentity, out DatasetGenerationEvidence? evidenceAfter)
                        && string.Equals(evidenceAfter.GenerationId, evidenceBefore.GenerationId, StringComparison.Ordinal))))
            {
                _cache.TryAdd(cacheKey, facts);
            }
            return new FundamentalsReadResult(FundamentalsReadStatus.Read, facts);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read point-in-time fundamentals Parquet for {Symbol} at {FilePath}.", canonical, filePath);
            return FundamentalsReadResult.Unreadable;
        }
    }

    internal static string ResolveFundamentalsDirectory(MarketDataSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.FundamentalsDataPath))
        {
            return PathDiscovery.ResolveDataPathWithoutCreating(settings.FundamentalsDataPath, MarketDataSettings.DefaultFundamentalsDataPath);
        }

        if (!string.IsNullOrWhiteSpace(settings.DailyDataPath) && Path.IsPathRooted(settings.DailyDataPath))
        {
            string fullDaily = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.DailyDataPath));
            string? parent = Path.GetDirectoryName(fullDaily);
            if (!string.IsNullOrEmpty(parent))
            {
                return Path.Combine(parent, PathDiscovery.FundamentalsFolderName);
            }
        }

        return PathDiscovery.ResolveDataPathWithoutCreating(null, MarketDataSettings.DefaultFundamentalsDataPath);
    }

    private static async Task<IReadOnlyList<FiledFact>> ReadFactsAsync(
        DbConnection connection,
        string filePath,
        CancellationToken cancellationToken)
    {
        string escaped = ParquetMarketDataProvider.FormatDuckDbPath(filePath);
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT schema_version, mapping_version, symbol, item, period_start, period_end, split_basis_date,
                   value, unit, consolidation, standard, source, doc_id, form, element, filed_date, ingested_at
            FROM read_parquet('{escaped}')
            """;

        var facts = new List<FiledFact>();
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            for (int col = 0; col < 17; col++)
            {
                if (col != 4 && reader.IsDBNull(col))
                {
                    throw new InvalidDataException($"Fundamentals Parquet column {col} cannot be null.");
                }
            }

            int schemaVersion = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
            if (schemaVersion != FundamentalItemsCatalog.ExpectedSchemaVersion)
            {
                throw new InvalidDataException(
                    $"Unsupported fundamentals Parquet schema_version {schemaVersion}; expected {FundamentalItemsCatalog.ExpectedSchemaVersion}.");
            }

            facts.Add(new FiledFact(
                SchemaVersion: schemaVersion,
                MappingVersion: Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                Symbol: reader.GetString(2),
                Item: reader.GetString(3),
                PeriodStart: reader.IsDBNull(4) ? null : DuckDbParquetReadHelper.ConvertToDateOnly(reader.GetValue(4)),
                PeriodEnd: DuckDbParquetReadHelper.ConvertToDateOnly(reader.GetValue(5)),
                SplitBasisDate: DuckDbParquetReadHelper.ConvertToDateOnly(reader.GetValue(6)),
                Value: DuckDbParquetReadHelper.ConvertToDecimal(reader.GetValue(7)),
                Unit: reader.GetString(8),
                Consolidation: reader.GetString(9),
                Standard: reader.GetString(10),
                Source: reader.GetString(11),
                DocId: reader.GetString(12),
                Form: reader.GetString(13),
                Element: reader.GetString(14),
                FiledDate: DuckDbParquetReadHelper.ConvertToDateOnly(reader.GetValue(15)),
                IngestedAt: DuckDbParquetReadHelper.ConvertToUtcDateTime(reader.GetValue(16))));
        }

        return Array.AsReadOnly(facts.ToArray());
    }
}
