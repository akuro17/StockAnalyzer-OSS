using System.Globalization;
using System.Text;
using System.Text.Json;

namespace StockAnalyzer.Core.ReadOnly.SharedData;

public sealed record JQuantsLatestFyLookupResult(
    bool IsSuccess,
    string? ErrorCode,
    string? ErrorMessage,
    IReadOnlyDictionary<string, JQuantsLatestFyRecord> LatestFyByCanonical,
    int SkippedInvalidLines);

public sealed class JQuantsSummarySource
{
    public const string RelativePath = "03_jquants/jquants-summary-all.jsonl";

    private readonly SharedDataPathResolver _pathResolver;
    private readonly object _cacheLock = new();
    private CachedSummary? _cache;

    public JQuantsSummarySource(SharedDataPathResolver pathResolver)
    {
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
    }

    public JQuantsLatestFyLookupResult GetLatestConfirmedFyByCanonical()
    {
        var pathResult = _pathResolver.ResolveExistingFile(RelativePath);
        if (!pathResult.IsSuccess)
        {
            return new JQuantsLatestFyLookupResult(
                false,
                pathResult.ErrorCode,
                pathResult.ErrorMessage,
                new Dictionary<string, JQuantsLatestFyRecord>(StringComparer.Ordinal),
                0);
        }

        var cached = LoadOrGetCached(pathResult.FullPath!);
        return new JQuantsLatestFyLookupResult(
            true,
            null,
            null,
            cached.LatestByCanonical,
            cached.SkippedInvalidLines);
    }

    private CachedSummary LoadOrGetCached(string fullPath)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            lock (_cacheLock)
            {
                _cache = null;
            }

            return new CachedSummary(
                fullPath,
                DateTime.MinValue,
                0,
                new Dictionary<string, JQuantsLatestFyRecord>(StringComparer.Ordinal),
                0);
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

            var rawRows = new List<JQuantsSummaryRawRow>();
            var skipped = 0;

            using (var stream = SharedDataPathResolver.OpenReadShared(fullPath))
            using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false))
            {
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var root = doc.RootElement;
                        if (root.ValueKind != JsonValueKind.Object)
                        {
                            skipped++;
                            continue;
                        }

                        var code = GetString(root, "Code", "code");
                        var disclosedDate = GetString(root, "DiscDate", "disclosedDate", "DisclosedDate");
                        var fyEnd = GetString(root, "CurFYEn", "currentFiscalYearEnd", "CurrentFiscalYearEnd");
                        var periodType = GetString(root, "CurPerType", "currentPeriodType", "CurrentPeriodType");

                        if (code is null || disclosedDate is null || fyEnd is null || periodType is null)
                        {
                            skipped++;
                            continue;
                        }

                        rawRows.Add(new JQuantsSummaryRawRow(
                            code,
                            disclosedDate,
                            fyEnd,
                            periodType,
                            GetNullableDecimal(root, "ShOutFY", "sharesOutstandingFy", "SharesOutstandingFy"),
                            GetNullableDecimal(root, "TrShFY", "treasurySharesFy", "TreasurySharesFy"),
                            GetNullableDecimal(root, "DivAnn", "dividendAnnual", "DividendAnnual"),
                            GetNullableDecimal(root, "EPS", "eps", "Eps"),
                            GetNullableDecimal(root, "BPS", "bps", "Bps")));
                    }
                    catch (JsonException)
                    {
                        skipped++;
                    }
                }
            }

            var extracted = JQuantsSummaryLatestFyExtractor.ExtractLatestConfirmedFyRows(rawRows);
            var latestByCanonical = new Dictionary<string, JQuantsLatestFyRecord>(StringComparer.Ordinal);
            foreach (var record in extracted)
            {
                // ExtractLatestConfirmedFyRows sorts by CanonicalSymbol ASC, FiscalYearEnd DESC.
                latestByCanonical.TryAdd(record.CanonicalSymbol, record);
            }

            var loaded = new CachedSummary(fullPath, mtimeUtc, sizeBytes, latestByCanonical, skipped);
            _cache = loaded;
            return loaded;
        }
    }

    private static string? GetString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                var value = prop.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }

        return null;
    }

    private static decimal? GetNullableDecimal(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var prop))
            {
                continue;
            }

            if (prop.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            if (prop.ValueKind == JsonValueKind.Number)
            {
                return prop.TryGetDecimal(out var numeric) ? numeric : null;
            }

            if (prop.ValueKind == JsonValueKind.String)
            {
                var text = prop.GetString();
                if (string.IsNullOrWhiteSpace(text))
                {
                    return null;
                }

                return decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : null;
            }

            return null;
        }

        return null;
    }

    private sealed record CachedSummary(
        string FullPath,
        DateTime LastWriteTimeUtc,
        long SizeBytes,
        IReadOnlyDictionary<string, JQuantsLatestFyRecord> LatestByCanonical,
        int SkippedInvalidLines);
}
