using System.Buffers;
using System.Text;

namespace StockAnalyzer.Core.ReadOnly.SharedData;

public sealed class CompanyMasterSource
{
    public const string RelativePath = "04_jpx-and-other/company-master.csv";
    public const string DefaultDataSourceNote = "Accounting standard and fiscal month reflect the latest filing and may lag recent changes.";
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;

    private readonly SharedDataPathResolver _pathResolver;
    private readonly object _cacheLock = new();
    private CachedMaster? _cache;

    public CompanyMasterSource(SharedDataPathResolver pathResolver)
    {
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
    }

    public CompanyMasterResult Query(CompanyMasterQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Limit < 1 || query.Limit > MaxLimit || query.Offset < 0)
        {
            return new CompanyMasterResult(
                false,
                SharedDataErrorCodes.InvalidArgument,
                $"Limit must be between 1 and {MaxLimit}, and Offset must be >= 0.",
                Array.Empty<CompanyMasterRecord>(),
                0,
                null,
                DefaultDataSourceNote);
        }

        string? canonicalFilter = null;
        if (!string.IsNullOrWhiteSpace(query.Symbol))
        {
            if (!SharedDataSymbolNormalizer.TryNormalizeToCanonical(query.Symbol, out var normalizedSymbol))
            {
                return new CompanyMasterResult(
                    false,
                    SharedDataErrorCodes.InvalidArgument,
                    $"Symbol '{query.Symbol}' is not well formed.",
                    Array.Empty<CompanyMasterRecord>(),
                    0,
                    null,
                    DefaultDataSourceNote);
            }

            canonicalFilter = normalizedSymbol;
        }

        if (query.FiscalMonth is < 1 or > 12)
        {
            return new CompanyMasterResult(
                false,
                SharedDataErrorCodes.InvalidArgument,
                "FiscalMonth must be between 1 and 12.",
                Array.Empty<CompanyMasterRecord>(),
                0,
                null,
                DefaultDataSourceNote);
        }

        var pathResult = _pathResolver.ResolveExistingFile(RelativePath);
        if (!pathResult.IsSuccess)
        {
            return new CompanyMasterResult(
                false,
                pathResult.ErrorCode,
                pathResult.ErrorMessage,
                Array.Empty<CompanyMasterRecord>(),
                0,
                null,
                DefaultDataSourceNote);
        }

        var cached = LoadOrGetCached(pathResult.FullPath!);
        var marketFilter = string.IsNullOrWhiteSpace(query.Market) ? null : query.Market.Trim();
        var sector33Filter = string.IsNullOrWhiteSpace(query.Sector33) ? null : query.Sector33.Trim();
        var sector17Filter = string.IsNullOrWhiteSpace(query.Sector17) ? null : query.Sector17.Trim();
        var stdFilter = string.IsNullOrWhiteSpace(query.AccountingStandard) ? null : query.AccountingStandard.Trim();

        var filtered = new List<CompanyMasterRecord>();
        foreach (var item in cached.Records)
        {
            if (canonicalFilter is not null && !string.Equals(item.CanonicalSymbol, canonicalFilter, StringComparison.Ordinal))
            {
                continue;
            }

            if (marketFilter is not null && !string.Equals(item.Market, marketFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (sector33Filter is not null && !string.Equals(item.Sector33, sector33Filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (sector17Filter is not null && !string.Equals(item.Sector17, sector17Filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (query.FiscalMonth.HasValue && item.FiscalMonth != query.FiscalMonth.Value)
            {
                continue;
            }

            if (stdFilter is not null && !string.Equals(item.AccountingStandard, stdFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (query.IsStock.HasValue && item.IsStock != query.IsStock.Value)
            {
                continue;
            }

            filtered.Add(item);
        }

        var totalCount = filtered.Count;
        IReadOnlyList<CompanyMasterRecord> page = query.Offset >= totalCount
            ? Array.Empty<CompanyMasterRecord>()
            : filtered.GetRange(query.Offset, Math.Min(query.Limit, totalCount - query.Offset));

        return new CompanyMasterResult(
            true,
            null,
            null,
            page,
            totalCount,
            cached.LatestAsOf,
            DefaultDataSourceNote);
    }

    private CachedMaster LoadOrGetCached(string fullPath)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            lock (_cacheLock)
            {
                _cache = null;
            }

            return new CachedMaster(fullPath, DateTime.MinValue, 0, Array.Empty<CompanyMasterRecord>(), null);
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

            var records = new List<CompanyMasterRecord>();
            string? latestAsOf = null;

            using (var stream = SharedDataPathResolver.OpenReadShared(fullPath))
            using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false))
            {
                var headerLine = reader.ReadLine();
                if (headerLine is null)
                {
                    return new CachedMaster(fullPath, mtimeUtc, sizeBytes, records, null);
                }

                var headerMap = BuildHeaderMap(headerLine.AsSpan());
                Span<Range> stackRanges = stackalloc Range[32];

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
                        if (fieldCount < 3)
                        {
                            continue;
                        }

                        var code = GetField(span, ranges, fieldCount, headerMap, "code", 0);
                        var name = GetField(span, ranges, fieldCount, headerMap, "name", 1);
                        var market = GetField(span, ranges, fieldCount, headerMap, "market", 2);
                        if (code is null || name is null || market is null)
                        {
                            continue;
                        }

                        if (!SharedDataSymbolNormalizer.TryNormalizeToCanonical(code, out var canonicalSymbol))
                        {
                            continue;
                        }

                        var fiscalMonthRaw = GetIntField(span, ranges, fieldCount, headerMap, "fiscal_month", 8);
                        int? fiscalMonth = fiscalMonthRaw is >= 1 and <= 12 ? fiscalMonthRaw : null;
                        var asOf = GetField(span, ranges, fieldCount, headerMap, "as_of", 14) ?? string.Empty;

                        if (!string.IsNullOrEmpty(asOf) &&
                            (latestAsOf is null || string.CompareOrdinal(asOf, latestAsOf) > 0))
                        {
                            latestAsOf = asOf;
                        }

                        records.Add(new CompanyMasterRecord(
                            code,
                            canonicalSymbol,
                            name,
                            market,
                            GetField(span, ranges, fieldCount, headerMap, "sector33", 3),
                            GetField(span, ranges, fieldCount, headerMap, "sector17", 4),
                            GetField(span, ranges, fieldCount, headerMap, "scale", 5),
                            GetBoolField(span, ranges, fieldCount, headerMap, "is_stock", 6),
                            GetBoolField(span, ranges, fieldCount, headerMap, "registered", 7),
                            fiscalMonth,
                            GetField(span, ranges, fieldCount, headerMap, "edinet_code", 9),
                            GetField(span, ranges, fieldCount, headerMap, "accounting_standard", 10),
                            GetField(span, ranges, fieldCount, headerMap, "consolidated_flag", 11),
                            GetField(span, ranges, fieldCount, headerMap, "listing_date", 12),
                            GetField(span, ranges, fieldCount, headerMap, "delisting_date", 13),
                            asOf,
                            GetField(span, ranges, fieldCount, headerMap, "source", 15) ?? "company_master_local_merge",
                            GetField(span, ranges, fieldCount, headerMap, "schema_version", 16) ?? "1.0.0"));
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

            var loaded = new CachedMaster(fullPath, mtimeUtc, sizeBytes, records, latestAsOf);
            _cache = loaded;
            return loaded;
        }
    }

    private static Dictionary<string, int> BuildHeaderMap(ReadOnlySpan<char> headerLine)
    {
        Span<Range> stackRanges = stackalloc Range[32];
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

    private static int? GetIntField(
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

        return SharedDataTextParser.ParseNullableInt(line[ranges[idx]]);
    }

    private static bool GetBoolField(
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
            return false;
        }

        return SharedDataTextParser.ParseNullableBool(line[ranges[idx]]) ?? false;
    }

    private sealed record CachedMaster(
        string FullPath,
        DateTime LastWriteTimeUtc,
        long SizeBytes,
        IReadOnlyList<CompanyMasterRecord> Records,
        string? LatestAsOf);
}
