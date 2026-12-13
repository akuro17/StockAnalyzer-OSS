using System.Buffers;
using System.Text;

namespace StockAnalyzer.Core.ReadOnly.SharedData;

public sealed class IndexConstituentsSource
{
    public const string RelativePath = "04_jpx-and-other/constituents-snapshot.csv";

    private readonly SharedDataPathResolver _pathResolver;
    private readonly object _cacheLock = new();
    private CachedSnapshot? _cache;

    public IndexConstituentsSource(SharedDataPathResolver pathResolver)
    {
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
    }

    public IndexConstituentsResult ListConstituents(IndexConstituentsQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (string.IsNullOrWhiteSpace(query.IndexCode))
        {
            return new IndexConstituentsResult(
                false,
                SharedDataErrorCodes.InvalidArgument,
                "IndexCode must not be empty.",
                string.Empty,
                Array.Empty<IndexConstituentRecord>(),
                0,
                false,
                null);
        }

        var normalizedIndex = query.IndexCode.Trim();
        var pathResult = _pathResolver.ResolveExistingFile(RelativePath);
        if (!pathResult.IsSuccess)
        {
            return new IndexConstituentsResult(
                false,
                pathResult.ErrorCode,
                pathResult.ErrorMessage,
                normalizedIndex,
                Array.Empty<IndexConstituentRecord>(),
                0,
                false,
                null);
        }

        var cached = LoadOrGetCached(pathResult.FullPath!);
        var matched = new List<IndexConstituentRecord>();
        var allHaveWeight = true;
        string? latestAsOf = null;

        foreach (var row in cached.Records)
        {
            if (!string.Equals(row.IndexOrEtfCode, normalizedIndex, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!row.Weight.HasValue)
            {
                allHaveWeight = false;
            }

            if (!string.IsNullOrEmpty(row.AsOf) &&
                (latestAsOf is null || string.CompareOrdinal(row.AsOf, latestAsOf) > 0))
            {
                latestAsOf = row.AsOf;
            }

            matched.Add(query.IncludeCanonicalSymbol
                ? row
                : row with { CanonicalSymbol = null });
        }

        var weightAvailable = matched.Count > 0 && allHaveWeight;

        return new IndexConstituentsResult(
            true,
            null,
            null,
            normalizedIndex,
            matched,
            matched.Count,
            weightAvailable,
            latestAsOf ?? cached.LatestAsOf);
    }

    /// <summary>
    /// Spec §7.2: Blocks weighted average / market-cap contribution calculation whenever any weight is null.
    /// Never falls back to implicit equal-weighting.
    /// </summary>
    public static WeightedCalculationGuardResult EnsureWeightAvailableForWeightedCalculation(IndexConstituentsResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!result.IsSuccess)
        {
            return new WeightedCalculationGuardResult(false, result.ErrorCode, result.ErrorMessage);
        }

        if (!result.WeightAvailable)
        {
            return new WeightedCalculationGuardResult(
                false,
                SharedDataErrorCodes.WeightDataUnavailable,
                $"Weight data is unavailable for index '{result.IndexCode}'. Implicit equal-weighting is prohibited.");
        }

        return new WeightedCalculationGuardResult(true, null, null);
    }

    private CachedSnapshot LoadOrGetCached(string fullPath)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            lock (_cacheLock)
            {
                _cache = null;
            }

            return new CachedSnapshot(fullPath, DateTime.MinValue, 0, Array.Empty<IndexConstituentRecord>(), null);
        }

        var mtimeUtc = info.LastWriteTimeUtc;
        var sizeBytes = info.Length;

        lock (_cacheLock)
        {
            if (_cache is not null &&
                string.Equals(_cache.FullPath, fullPath, StringComparison.Ordinal) &&
                _cache.LastWriteTimeUtc == mtimeUtc &&
                _cache.SizeBytes == sizeBytes)
            {
                return _cache;
            }

            var records = new List<IndexConstituentRecord>();
            string? latestAsOf = null;

            using (var stream = SharedDataPathResolver.OpenReadShared(fullPath))
            using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false))
            {
                var headerLine = reader.ReadLine();
                if (headerLine is null)
                {
                    return new CachedSnapshot(fullPath, mtimeUtc, sizeBytes, records, null);
                }

                var headerMap = BuildHeaderMap(headerLine.AsSpan());
                Span<Range> stackRanges = stackalloc Range[16];

                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    var span = line.AsSpan();
                    var ranges = SharedDataTextParser.SplitCsvLineWithFallback(span, stackRanges, out var rented, out var fieldCount);
                    try
                    {
                        if (fieldCount < 2)
                        {
                            continue;
                        }

                        var indexCode = GetField(span, ranges, fieldCount, headerMap, "index_or_etf_code", 0);
                        var constituentCode = GetField(span, ranges, fieldCount, headerMap, "constituent_code", 1);
                        if (indexCode is null || constituentCode is null)
                        {
                            continue;
                        }

                        if (!SharedDataSymbolNormalizer.TryNormalizeToCanonical(constituentCode, out var canonicalSymbol))
                        {
                            continue;
                        }

                        var weight = GetDecimalField(span, ranges, fieldCount, headerMap, "weight", 2);
                        var asOf = GetField(span, ranges, fieldCount, headerMap, "as_of", 3) ?? string.Empty;
                        var source = GetField(span, ranges, fieldCount, headerMap, "source", 4) ?? "index_constituents";
                        var schemaVersion = GetField(span, ranges, fieldCount, headerMap, "schema_version", 5) ?? "1.0.0";

                        if (!string.IsNullOrEmpty(asOf) &&
                            (latestAsOf is null || string.CompareOrdinal(asOf, latestAsOf) > 0))
                        {
                            latestAsOf = asOf;
                        }

                        records.Add(new IndexConstituentRecord(
                            indexCode,
                            constituentCode,
                            canonicalSymbol,
                            weight,
                            asOf,
                            source,
                            schemaVersion));
                    }
                    finally
                    {
                        if (rented is not null)
                        {
                            ArrayPool<Range>.Shared.Return(rented);
                        }
                    }
                }
            }

            var loaded = new CachedSnapshot(fullPath, mtimeUtc, sizeBytes, records, latestAsOf);
            _cache = loaded;
            return loaded;
        }
    }

    private static Dictionary<string, int> BuildHeaderMap(ReadOnlySpan<char> headerLine)
    {
        Span<Range> stackRanges = stackalloc Range[16];
        var ranges = SharedDataTextParser.SplitCsvLineWithFallback(headerLine, stackRanges, out var rented, out var count);
        try
        {
            var map = new Dictionary<string, int>(count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < count; i++)
            {
                var key = SharedDataTextParser.ParseNullableCsvString(headerLine[ranges[i]]);
                if (!string.IsNullOrEmpty(key) && !map.ContainsKey(key))
                {
                    map[key] = i;
                }
            }

            return map;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<Range>.Shared.Return(rented);
            }
        }
    }

    private static string? GetField(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> ranges,
        int count,
        Dictionary<string, int> map,
        string columnName,
        int fallbackIndex)
    {
        var idx = map.TryGetValue(columnName, out var mapped) ? mapped : fallbackIndex;
        if (idx < 0 || idx >= count)
        {
            return null;
        }

        return SharedDataTextParser.ParseNullableCsvString(line[ranges[idx]]);
    }

    private static decimal? GetDecimalField(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> ranges,
        int count,
        Dictionary<string, int> map,
        string columnName,
        int fallbackIndex)
    {
        var idx = map.TryGetValue(columnName, out var mapped) ? mapped : fallbackIndex;
        if (idx < 0 || idx >= count)
        {
            return null;
        }

        return SharedDataTextParser.ParseNullableDecimal(line[ranges[idx]]);
    }

    private sealed record CachedSnapshot(
        string FullPath,
        DateTime LastWriteTimeUtc,
        long SizeBytes,
        IReadOnlyList<IndexConstituentRecord> Records,
        string? LatestAsOf);
}
