using System.Globalization;
using System.Text;
using System.Text.Json;

namespace StockAnalyzer.Core.ReadOnly.SharedData;

public sealed class EdinetManifestSource
{
    public const string RelativePath = "02_edinet/edinet-constituent-manifest.jsonl";
    public const string ConstituentManifestRelativePath = "02_edinet/edinet-constituent-manifest.jsonl";
    public const string InterimManifestRelativePath = "02_edinet/edinet-interim-manifest.jsonl";
    public const string DefaultFreshnessPolicy = "jquants_free_12w_delay";
    public const string DefaultDataSourceNote = "1Q/3Q come from J-Quants Free (12-week trailing delay); 2Q details come from latest EDINET interim report (160).";
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;

    private readonly SharedDataPathResolver _pathResolver;
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, CachedManifest> _cache = new(StringComparer.Ordinal);

    public EdinetManifestSource(SharedDataPathResolver pathResolver)
    {
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
    }

    public EdinetFilingsResult ListFilings(EdinetFilingsQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var freshness = BuildFreshnessMetadata(query.JQuantsMaxDisclosedDate, query.ReferenceJstDate);

        if (query.Limit < 1 || query.Limit > MaxLimit || query.Offset < 0)
        {
            return new EdinetFilingsResult(
                false,
                SharedDataErrorCodes.InvalidArgument,
                $"Limit must be between 1 and {MaxLimit}, and Offset must be >= 0.",
                Array.Empty<EdinetFilingRecord>(),
                0,
                0,
                null,
                freshness);
        }

        string? canonicalFilter = null;
        if (!string.IsNullOrWhiteSpace(query.Symbol))
        {
            if (!SharedDataSymbolNormalizer.TryNormalizeToCanonical(query.Symbol, out var normalizedSymbol))
            {
                return new EdinetFilingsResult(
                    false,
                    SharedDataErrorCodes.InvalidArgument,
                    $"Symbol '{query.Symbol}' is not well formed.",
                    Array.Empty<EdinetFilingRecord>(),
                    0,
                    0,
                    null,
                    freshness);
            }

            canonicalFilter = normalizedSymbol;
        }

        var bundle = string.IsNullOrWhiteSpace(query.Bundle) ? "all" : query.Bundle.Trim().ToLowerInvariant();
        if (bundle is not ("constituent" or "interim" or "all"))
        {
            return new EdinetFilingsResult(
                false,
                SharedDataErrorCodes.InvalidArgument,
                $"Unsupported bundle: {query.Bundle}. Allowed: constituent, interim, all.",
                Array.Empty<EdinetFilingRecord>(),
                0,
                0,
                null,
                freshness);
        }

        if (!string.IsNullOrWhiteSpace(query.DocTypeCode))
        {
            var docType = query.DocTypeCode.Trim();
            if (docType is not ("120" or "130" or "160"))
            {
                return new EdinetFilingsResult(
                    false,
                    SharedDataErrorCodes.InvalidArgument,
                    $"Unsupported docTypeCode: {query.DocTypeCode}. Allowed: 120, 130, 160 (140 is abolished).",
                    Array.Empty<EdinetFilingRecord>(),
                    0,
                    0,
                    null,
                    freshness);
            }
        }

        var targetBundles = bundle switch
        {
            "constituent" => new[] { ("constituent", ConstituentManifestRelativePath) },
            "interim" => new[] { ("interim", InterimManifestRelativePath) },
            _ => new[] { ("constituent", ConstituentManifestRelativePath), ("interim", InterimManifestRelativePath) }
        };

        var allRecords = new List<EdinetFilingRecord>();
        var skippedInvalidLines = 0;
        string? latestAsOf = null;
        var loadedAny = false;
        SharedDataPathResult? firstMissingError = null;

        foreach (var (bundleName, relativePath) in targetBundles)
        {
            var pathResult = _pathResolver.ResolveExistingFile(relativePath);
            if (!pathResult.IsSuccess)
            {
                if (pathResult.ErrorCode is SharedDataErrorCodes.SharedDataRootUnset or SharedDataErrorCodes.InvalidPathOutOfRoot)
                {
                    return new EdinetFilingsResult(
                        false,
                        pathResult.ErrorCode,
                        pathResult.ErrorMessage,
                        Array.Empty<EdinetFilingRecord>(),
                        0,
                        0,
                        null,
                        freshness);
                }

                firstMissingError ??= pathResult;
                continue;
            }

            loadedAny = true;
            var cached = LoadOrGetCached(pathResult.FullPath!, bundleName);
            allRecords.AddRange(cached.Records);
            skippedInvalidLines += cached.SkippedInvalidLines;
            if (!string.IsNullOrEmpty(cached.LatestAsOf) &&
                (latestAsOf is null || string.CompareOrdinal(cached.LatestAsOf, latestAsOf) > 0))
            {
                latestAsOf = cached.LatestAsOf;
            }
        }

        if (!loadedAny && firstMissingError is not null)
        {
            return new EdinetFilingsResult(
                false,
                firstMissingError.Value.ErrorCode,
                firstMissingError.Value.ErrorMessage,
                Array.Empty<EdinetFilingRecord>(),
                0,
                0,
                null,
                freshness);
        }

        var docTypeFilter = string.IsNullOrWhiteSpace(query.DocTypeCode)
            ? null
            : query.DocTypeCode.Trim();

        var filtered = new List<EdinetFilingRecord>();
        foreach (var record in allRecords)
        {
            if (canonicalFilter is not null && !string.Equals(record.CanonicalSymbol, canonicalFilter, StringComparison.Ordinal))
            {
                continue;
            }

            if (docTypeFilter is not null && !string.Equals(record.DocTypeCode, docTypeFilter, StringComparison.Ordinal))
            {
                continue;
            }

            filtered.Add(record);
        }

        // Spec §2.3: periodEnd DESC, filedDate DESC (tie-break: docTypeCode DESC so "130" correction precedes "120")
        filtered.Sort(static (a, b) =>
        {
            var cmp = string.CompareOrdinal(b.PeriodEnd, a.PeriodEnd);
            if (cmp != 0) return cmp;
            cmp = string.CompareOrdinal(b.FiledDate, a.FiledDate);
            if (cmp != 0) return cmp;
            cmp = string.CompareOrdinal(b.DocTypeCode, a.DocTypeCode);
            if (cmp != 0) return cmp;
            return string.CompareOrdinal(a.DocId, b.DocId);
        });

        var totalCount = filtered.Count;
        IReadOnlyList<EdinetFilingRecord> page = query.Offset >= totalCount
            ? Array.Empty<EdinetFilingRecord>()
            : filtered.GetRange(query.Offset, Math.Min(query.Limit, totalCount - query.Offset));

        return new EdinetFilingsResult(
            true,
            null,
            null,
            page,
            totalCount,
            skippedInvalidLines,
            latestAsOf,
            freshness);
    }

    public static EdinetArtifactPathResult ResolveArtifactPath(EdinetFilingRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (!record.FileAvailable || string.IsNullOrWhiteSpace(record.Path))
        {
            return new EdinetArtifactPathResult(
                false,
                SharedDataErrorCodes.ArtifactNotReady,
                $"Artifact path is not ready for docID={record.DocId}.",
                null);
        }

        return new EdinetArtifactPathResult(true, null, null, record.Path);
    }

    public static EdinetFreshnessMetadata BuildFreshnessMetadata(
        string? jquantsMaxDisclosedDate,
        DateOnly? referenceJstDate = null)
    {
        if (string.IsNullOrWhiteSpace(jquantsMaxDisclosedDate) ||
            !DateOnly.TryParseExact(
                jquantsMaxDisclosedDate.Trim(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var maxDate))
        {
            return new EdinetFreshnessMetadata(
                null,
                null,
                DefaultFreshnessPolicy,
                DefaultDataSourceNote);
        }

        var todayJst = referenceJstDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(9));
        var delayDays = Math.Max(0, todayJst.DayNumber - maxDate.DayNumber);

        return new EdinetFreshnessMetadata(
            maxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            delayDays,
            DefaultFreshnessPolicy,
            DefaultDataSourceNote);
    }

    private CachedManifest LoadOrGetCached(string fullPath, string bundleName)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            lock (_cacheLock)
            {
                _cache.Remove(fullPath);
            }

            return new CachedManifest(DateTime.MinValue, 0, Array.Empty<EdinetFilingRecord>(), 0, null);
        }

        var mtimeUtc = info.LastWriteTimeUtc;
        var sizeBytes = info.Length;

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(fullPath, out var existing) &&
                existing.LastWriteTimeUtc == mtimeUtc &&
                existing.SizeBytes == sizeBytes)
            {
                return existing;
            }

            var records = new List<EdinetFilingRecord>();
            var skipped = 0;
            string? latestAsOf = null;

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

                        var code = GetRequiredString(root, "code");
                        var docId = GetRequiredString(root, "docID");
                        var docTypeCode = GetRequiredString(root, "docTypeCode");
                        var filedDate = GetRequiredString(root, "filedDate");
                        var periodStart = GetRequiredString(root, "periodStart");
                        var periodEnd = GetRequiredString(root, "periodEnd");
                        var filerName = GetRequiredString(root, "filerName");

                        if (code is null || docId is null || docTypeCode is null ||
                            filedDate is null || periodStart is null || periodEnd is null || filerName is null)
                        {
                            skipped++;
                            continue;
                        }

                        if (!SharedDataSymbolNormalizer.TryNormalizeToCanonical(code, out var canonicalSymbol))
                        {
                            skipped++;
                            continue;
                        }

                        var path = GetOptionalString(root, "path");
                        var asOf = GetOptionalString(root, "as_of") ?? string.Empty;
                        var source = GetOptionalString(root, "source") ?? (bundleName == "interim" ? "edinet_interim" : "edinet_constituent");
                        var schemaVersion = GetOptionalString(root, "schema_version") ?? "1.0.0";

                        if (!string.IsNullOrEmpty(asOf) &&
                            (latestAsOf is null || string.CompareOrdinal(asOf, latestAsOf) > 0))
                        {
                            latestAsOf = asOf;
                        }

                        records.Add(new EdinetFilingRecord(
                            code,
                            canonicalSymbol,
                            docId,
                            docTypeCode,
                            filedDate,
                            periodStart,
                            periodEnd,
                            filerName,
                            path,
                            !string.IsNullOrWhiteSpace(path),
                            asOf,
                            source,
                            schemaVersion,
                            bundleName));
                    }
                    catch (JsonException)
                    {
                        skipped++;
                    }
                }
            }

            var loaded = new CachedManifest(mtimeUtc, sizeBytes, records, skipped, latestAsOf);
            _cache[fullPath] = loaded;
            return loaded;
        }
    }

    private static string? GetRequiredString(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = prop.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string? GetOptionalString(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = prop.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private sealed record CachedManifest(
        DateTime LastWriteTimeUtc,
        long SizeBytes,
        IReadOnlyList<EdinetFilingRecord> Records,
        int SkippedInvalidLines,
        string? LatestAsOf);
}
