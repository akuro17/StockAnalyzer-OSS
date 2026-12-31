using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services.Backup;

/// <summary>Input for read-only verification of an external backup/restore package.</summary>
public sealed record BackupPackageVerifyRequest(
    string PackageDirectory,
    string? ManifestPath = null,
    string? DestinationDirectory = null);

/// <summary>
/// Redacted structural verification outcome (zero host filesystem paths).
/// Because completeness certification remains held until an approved full-system inventory is adopted,
/// a valid package reports <see cref="IsStructurallyValid"/> = <c>true</c> with
/// <see cref="CompletenessCertified"/> = <c>false</c> and <see cref="RestoreEligible"/> = <c>false</c>.
/// </summary>
public sealed record BackupPackageVerificationResult(
    bool IsStructurallyValid,
    string Status,
    bool CompletenessCertified,
    bool RestoreEligible,
    bool WriterQuiescenceCertified,
    string? ConsistencyMode,
    int StoreCount,
    int FileCount,
    long TotalVerifiedBytes,
    string? FailureCode,
    string Message)
{
    public static BackupPackageVerificationResult Invalid(string failureCode, string message, string? consistencyMode = null, int storeCount = 0, int fileCount = 0)
        => new(
            IsStructurallyValid: false,
            Status: "invalid",
            CompletenessCertified: false,
            RestoreEligible: false,
            WriterQuiescenceCertified: false,
            ConsistencyMode: consistencyMode,
            StoreCount: storeCount,
            FileCount: fileCount,
            TotalVerifiedBytes: 0,
            FailureCode: failureCode,
            Message: message);

    public static BackupPackageVerificationResult StructuralOnlyValid(string consistencyMode, int storeCount, int fileCount, long totalVerifiedBytes)
        => new(
            IsStructurallyValid: true,
            Status: "structural_only",
            CompletenessCertified: false,
            RestoreEligible: false,
            WriterQuiescenceCertified: false,
            ConsistencyMode: consistencyMode,
            StoreCount: storeCount,
            FileCount: fileCount,
            TotalVerifiedBytes: totalVerifiedBytes,
            FailureCode: null,
            Message: "Manifest v1 structure and payload digests verified read-only; completeness certification and restore remain held.");
}

/// <summary>
/// Strictly read-only verifier for external backup/restore packages (manifest v1 + SHA-256 payload digests).
/// Never writes, creates backups, stages files, opens SQLite journals, deletes stray sidecars, or mutates any root.
/// </summary>
public static class BackupPackageVerifier
{
    public const int SupportedManifestVersion = 1;
    public const int MaxSupportedStoreSchemaVersion = 10;
    public const string ManifestFileName = "backup_manifest.json";

    private static readonly string[] StraySidecarSuffixes =
    {
        ".wal", ".shm", "-wal", "-shm", ".sqlite-wal", ".sqlite-shm", ".swap", ".tmp", ".bak",
    };

    private sealed record StoreSpec(string StoreId, int SchemaVersion, string Prefix);
    private sealed record PayloadSpec(string StoreId, string RelativePath, long SizeBytes, string Sha256);

    public static async Task<BackupPackageVerificationResult> VerifyPackageAsync(
        BackupPackageVerifyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.PackageDirectory)
            || !string.Equals(request.PackageDirectory, request.PackageDirectory.Trim(), StringComparison.Ordinal))
        {
            return BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Package directory argument must be non-empty without surrounding whitespace.");
        }

        string packageRoot = Path.GetFullPath(request.PackageDirectory);
        if (!Directory.Exists(packageRoot))
        {
            return BackupPackageVerificationResult.Invalid("PACKAGE_MISSING", "Package directory does not exist.");
        }

        if (HasSymlinkOrReparsePointInChain(packageRoot))
        {
            return BackupPackageVerificationResult.Invalid("SYMLINK_REJECTED", "Package root or ancestor traverses a symbolic link or reparse point.");
        }

        string manifestPath = string.IsNullOrWhiteSpace(request.ManifestPath)
            ? Path.Combine(packageRoot, ManifestFileName)
            : Path.GetFullPath(request.ManifestPath);

        if (HasSymlinkOrReparsePointInChain(manifestPath) || !File.Exists(manifestPath))
        {
            return BackupPackageVerificationResult.Invalid("MANIFEST_MISSING", "Backup manifest file is missing or traverses a symbolic link.");
        }

        byte[] manifestBytes;
        try
        {
            using var fs = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            manifestBytes = new byte[fs.Length];
            int read = 0;
            while (read < manifestBytes.Length)
            {
                int n = await fs.ReadAsync(manifestBytes.AsMemory(read), cancellationToken).ConfigureAwait(false);
                if (n == 0) break;
                read += n;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Backup manifest could not be read.");
        }

        if (HasDuplicateJsonKeys(manifestBytes))
        {
            return BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Backup manifest contains duplicate JSON property keys.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(manifestBytes, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
        }
        catch (JsonException)
        {
            return BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Backup manifest JSON is malformed.");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Backup manifest root must be a JSON object.");
            }

            if (!TryReadInt(doc.RootElement, "manifest_version", out int manifestVersion) || manifestVersion != SupportedManifestVersion)
            {
                return BackupPackageVerificationResult.Invalid("UNSUPPORTED_MANIFEST_VERSION", "Manifest version is missing or unsupported.");
            }

            if (!TryReadUtcTimestamp(doc.RootElement, "created_utc"))
            {
                return BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Manifest 'created_utc' must be a valid UTC ISO-8601 timestamp.");
            }

            if (!doc.RootElement.TryGetProperty("consistency_mode", out JsonElement modeEl)
                || modeEl.ValueKind != JsonValueKind.String)
            {
                return BackupPackageVerificationResult.Invalid("UNSUPPORTED_CONSISTENCY_MODE", "Manifest 'consistency_mode' is missing.");
            }

            string consistencyMode = modeEl.GetString()!;
            if (consistencyMode is not ("offline_strong" or "online_per_store"))
            {
                return BackupPackageVerificationResult.Invalid("UNSUPPORTED_CONSISTENCY_MODE", "Manifest 'consistency_mode' must be 'offline_strong' or 'online_per_store'.");
            }

            if (!TryParseStores(doc.RootElement, consistencyMode, out Dictionary<string, StoreSpec>? stores, out BackupPackageVerificationResult? storeFailure))
            {
                return storeFailure!;
            }

            if (!TryParseFiles(doc.RootElement, stores!, consistencyMode, out List<PayloadSpec>? files, out BackupPackageVerificationResult? fileFailure))
            {
                return fileFailure!;
            }

            if (!TryEnumeratePackageDiskFiles(packageRoot, manifestPath, out HashSet<string>? diskFiles, out BackupPackageVerificationResult? diskFailure, consistencyMode, stores!.Count, files!.Count))
            {
                return diskFailure!;
            }

            var declaredPaths = new HashSet<string>(files.Select(f => f.RelativePath), StringComparer.Ordinal);
            if (!declaredPaths.SetEquals(diskFiles!))
            {
                return BackupPackageVerificationResult.Invalid(
                    "PAYLOAD_SET_MISMATCH",
                    "Payload file set on disk does not match manifest files exactly.",
                    consistencyMode,
                    stores.Count,
                    files.Count);
            }

            if (!string.IsNullOrWhiteSpace(request.DestinationDirectory))
            {
                BackupPackageVerificationResult? destFailure = CheckDestinationCollisions(request.DestinationDirectory, stores.Values, consistencyMode, stores.Count, files.Count);
                if (destFailure is not null)
                {
                    return destFailure;
                }
            }

            long totalVerifiedBytes = 0;
            foreach (PayloadSpec spec in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string fullPath = Path.Combine(packageRoot, spec.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (IsSymlinkOrReparsePoint(new FileInfo(fullPath)))
                {
                    return BackupPackageVerificationResult.Invalid("SYMLINK_REJECTED", "Payload file must not be a symbolic link or reparse point.", consistencyMode, stores.Count, files.Count);
                }

                using var payloadStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (payloadStream.Length != spec.SizeBytes)
                {
                    return BackupPackageVerificationResult.Invalid("DIGEST_OR_SIZE_MISMATCH", $"Payload size mismatch for store '{spec.StoreId}'.", consistencyMode, stores.Count, files.Count);
                }

                byte[] hash = await SHA256.HashDataAsync(payloadStream, cancellationToken).ConfigureAwait(false);
                string actualSha = Convert.ToHexString(hash).ToLowerInvariant();
                if (!string.Equals(actualSha, spec.Sha256, StringComparison.Ordinal))
                {
                    return BackupPackageVerificationResult.Invalid("DIGEST_OR_SIZE_MISMATCH", $"Payload SHA-256 digest mismatch for store '{spec.StoreId}'.", consistencyMode, stores.Count, files.Count);
                }

                totalVerifiedBytes = checked(totalVerifiedBytes + spec.SizeBytes);
            }

            return BackupPackageVerificationResult.StructuralOnlyValid(consistencyMode, stores.Count, files.Count, totalVerifiedBytes);
        }
    }

    private static bool TryParseStores(
        JsonElement root,
        string consistencyMode,
        out Dictionary<string, StoreSpec>? stores,
        out BackupPackageVerificationResult? failure)
    {
        stores = null;
        failure = null;

        if (!root.TryGetProperty("stores", out JsonElement storesEl)
            || storesEl.ValueKind != JsonValueKind.Array
            || storesEl.GetArrayLength() == 0)
        {
            failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Manifest 'stores' must be a non-empty array.", consistencyMode);
            return false;
        }

        var map = new Dictionary<string, StoreSpec>(StringComparer.Ordinal);
        var caseInsensitiveIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedPrefixes = new List<string>();

        foreach (JsonElement item in storesEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("store_id", out JsonElement idEl)
                || idEl.ValueKind != JsonValueKind.String)
            {
                failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Each store entry must declare a string 'store_id'.", consistencyMode);
                return false;
            }

            string storeId = idEl.GetString()!;
            if (string.IsNullOrWhiteSpace(storeId) || !string.Equals(storeId, storeId.Trim(), StringComparison.Ordinal))
            {
                failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Store 'store_id' must be non-empty without surrounding whitespace.", consistencyMode);
                return false;
            }

            if (!map.ContainsKey(storeId) && !caseInsensitiveIds.Add(storeId))
            {
                failure = BackupPackageVerificationResult.Invalid("DUPLICATE_OR_ALIASING_ENTRY", "Duplicate or case-aliasing 'store_id' in manifest stores.", consistencyMode);
                return false;
            }

            if (map.ContainsKey(storeId))
            {
                failure = BackupPackageVerificationResult.Invalid("DUPLICATE_OR_ALIASING_ENTRY", "Duplicate 'store_id' in manifest stores.", consistencyMode);
                return false;
            }

            if (!TryReadUtcTimestamp(item, "captured_utc"))
            {
                failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Store 'captured_utc' must be a valid UTC ISO-8601 timestamp.", consistencyMode);
                return false;
            }

            int schemaVer;
            if (!(TryReadInt(item, "schema_version", out schemaVer) || TryReadInt(item, "user_version", out schemaVer))
                || schemaVer < 0
                || schemaVer > MaxSupportedStoreSchemaVersion)
            {
                failure = BackupPackageVerificationResult.Invalid("UNSUPPORTED_STORE_SCHEMA", "Store schema_version/user_version is missing or unsupported.", consistencyMode);
                return false;
            }

            if (!item.TryGetProperty("prefix", out JsonElement prefixEl) || prefixEl.ValueKind != JsonValueKind.String)
            {
                failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Each store must declare a disjoint relative 'prefix'.", consistencyMode);
                return false;
            }

            string? prefix = NormalizeSafeRelativePath(prefixEl.GetString());
            if (prefix is null)
            {
                failure = BackupPackageVerificationResult.Invalid("PATH_SECURITY_VIOLATION", "Store 'prefix' violates relative path security rules.", consistencyMode);
                return false;
            }

            foreach (string existing in normalizedPrefixes)
            {
                if (IsSameOrAncestorPrefix(prefix, existing))
                {
                    failure = BackupPackageVerificationResult.Invalid("OWNERSHIP_VIOLATION", "Store prefixes must be pairwise disjoint.", consistencyMode);
                    return false;
                }
            }

            normalizedPrefixes.Add(prefix);
            map.Add(storeId, new StoreSpec(storeId, schemaVer, prefix));
        }

        stores = map;
        return true;
    }

    private static bool TryParseFiles(
        JsonElement root,
        IReadOnlyDictionary<string, StoreSpec> stores,
        string consistencyMode,
        out List<PayloadSpec>? files,
        out BackupPackageVerificationResult? failure)
    {
        files = null;
        failure = null;

        if (!root.TryGetProperty("files", out JsonElement filesEl)
            || filesEl.ValueKind != JsonValueKind.Array
            || filesEl.GetArrayLength() == 0)
        {
            failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Manifest 'files' must be a non-empty array.", consistencyMode, stores.Count);
            return false;
        }

        var list = new List<PayloadSpec>(filesEl.GetArrayLength());
        var seenOrdinal = new HashSet<string>(StringComparer.Ordinal);
        var seenAlias = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (JsonElement item in filesEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("store_id", out JsonElement idEl)
                || idEl.ValueKind != JsonValueKind.String)
            {
                failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Each file entry must declare a string 'store_id'.", consistencyMode, stores.Count);
                return false;
            }

            string storeId = idEl.GetString()!;
            if (!stores.TryGetValue(storeId, out StoreSpec? store))
            {
                failure = BackupPackageVerificationResult.Invalid("OWNERSHIP_VIOLATION", "File entry references an undeclared store_id.", consistencyMode, stores.Count);
                return false;
            }

            if (!item.TryGetProperty("relative_path", out JsonElement relEl) || relEl.ValueKind != JsonValueKind.String)
            {
                failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "Each file entry must declare 'relative_path'.", consistencyMode, stores.Count);
                return false;
            }

            string? normalized = NormalizeSafeRelativePath(relEl.GetString());
            if (normalized is null || string.Equals(normalized, ManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                failure = BackupPackageVerificationResult.Invalid("PATH_SECURITY_VIOLATION", "File entry 'relative_path' violates relative path security rules.", consistencyMode, stores.Count);
                return false;
            }

            if (!IsSameOrAncestorPrefix(normalized, store.Prefix) || normalized.Length < store.Prefix.Length)
            {
                failure = BackupPackageVerificationResult.Invalid("OWNERSHIP_VIOLATION", "File entry 'relative_path' lies outside its owning store prefix.", consistencyMode, stores.Count);
                return false;
            }

            if (!seenOrdinal.Add(normalized) || !seenAlias.Add(normalized))
            {
                failure = BackupPackageVerificationResult.Invalid("DUPLICATE_OR_ALIASING_ENTRY", "Duplicate or aliasing 'relative_path' in manifest files.", consistencyMode, stores.Count);
                return false;
            }

            if (!item.TryGetProperty("size_bytes", out JsonElement sizeEl)
                || sizeEl.ValueKind != JsonValueKind.Number
                || !sizeEl.TryGetInt64(out long sizeBytes)
                || sizeBytes < 0)
            {
                failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "File entry 'size_bytes' must be a non-negative Int64.", consistencyMode, stores.Count);
                return false;
            }

            if (!item.TryGetProperty("sha256", out JsonElement shaEl) || shaEl.ValueKind != JsonValueKind.String)
            {
                failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "File entry 'sha256' must be a 64-character lowercase hex string.", consistencyMode, stores.Count);
                return false;
            }

            string sha = shaEl.GetString()!;
            if (!IsLowercaseHex64(sha))
            {
                failure = BackupPackageVerificationResult.Invalid("MANIFEST_INVALID", "File entry 'sha256' must be exact lowercase 64-hex.", consistencyMode, stores.Count);
                return false;
            }

            list.Add(new PayloadSpec(storeId, normalized, sizeBytes, sha));
        }

        files = list;
        return true;
    }

    private static bool TryEnumeratePackageDiskFiles(
        string packageRoot,
        string manifestPath,
        out HashSet<string>? diskFiles,
        out BackupPackageVerificationResult? failure,
        string consistencyMode,
        int storeCount,
        int declaredFileCount)
    {
        diskFiles = null;
        failure = null;
        string fullManifestPath = Path.GetFullPath(manifestPath);
        var found = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<(string FullDir, string RelPrefix)>();
        stack.Push((packageRoot, string.Empty));

        while (stack.Count > 0)
        {
            var (dirPath, relPrefix) = stack.Pop();
            var dirInfo = new DirectoryInfo(dirPath);
            if (IsSymlinkOrReparsePoint(dirInfo))
            {
                failure = BackupPackageVerificationResult.Invalid("SYMLINK_REJECTED", "Symbolic link or reparse point directory encountered in package.", consistencyMode, storeCount, declaredFileCount);
                return false;
            }

            foreach (FileSystemInfo entry in dirInfo.EnumerateFileSystemInfos())
            {
                if (IsSymlinkOrReparsePoint(entry))
                {
                    failure = BackupPackageVerificationResult.Invalid("SYMLINK_REJECTED", "Symbolic link or reparse point encountered in package.", consistencyMode, storeCount, declaredFileCount);
                    return false;
                }

                string rel = string.IsNullOrEmpty(relPrefix) ? entry.Name : $"{relPrefix}/{entry.Name}";
                if (entry is DirectoryInfo)
                {
                    stack.Push((entry.FullName, rel));
                    continue;
                }

                if (string.Equals(Path.GetFullPath(entry.FullName), fullManifestPath, PathDiscovery.PathComparison)
                    || (string.IsNullOrEmpty(relPrefix) && string.Equals(entry.Name, ManifestFileName, StringComparison.Ordinal)))
                {
                    continue;
                }

                if (IsStraySidecarName(entry.Name))
                {
                    failure = BackupPackageVerificationResult.Invalid("STRAY_SIDECAR_FOUND", "Stray WAL/SHM/swap/temporary sidecar file detected in package (not deleted).", consistencyMode, storeCount, declaredFileCount);
                    return false;
                }

                found.Add(rel);
            }
        }

        diskFiles = found;
        return true;
    }

    private static BackupPackageVerificationResult? CheckDestinationCollisions(
        string destinationDir,
        IEnumerable<StoreSpec> stores,
        string consistencyMode,
        int storeCount,
        int fileCount)
    {
        if (!string.Equals(destinationDir, destinationDir.Trim(), StringComparison.Ordinal))
        {
            return BackupPackageVerificationResult.Invalid("DESTINATION_COLLISION", "Destination directory argument must be trimmed.", consistencyMode, storeCount, fileCount);
        }

        string destRoot = Path.GetFullPath(destinationDir);
        if (HasSymlinkOrReparsePointInChain(destRoot))
        {
            return BackupPackageVerificationResult.Invalid("SYMLINK_REJECTED", "Destination directory traverses a symbolic link or reparse point.", consistencyMode, storeCount, fileCount);
        }

        if (!Directory.Exists(destRoot))
        {
            return null;
        }

        foreach (StoreSpec store in stores)
        {
            string storeDir = Path.Combine(destRoot, store.Prefix.Replace('/', Path.DirectorySeparatorChar));
            if (HasSymlinkOrReparsePointInChain(storeDir))
            {
                return BackupPackageVerificationResult.Invalid("DESTINATION_COLLISION", "Destination store path collides with a symbolic link or reparse point.", consistencyMode, storeCount, fileCount);
            }

            if (File.Exists(storeDir))
            {
                return BackupPackageVerificationResult.Invalid("DESTINATION_COLLISION", "Destination store prefix collides with an existing regular file.", consistencyMode, storeCount, fileCount);
            }

            if (Directory.Exists(storeDir))
            {
                foreach (FileInfo file in new DirectoryInfo(storeDir).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    if (IsSymlinkOrReparsePoint(file))
                    {
                        return BackupPackageVerificationResult.Invalid("SYMLINK_REJECTED", "Destination contains a symbolic link or reparse point.", consistencyMode, storeCount, fileCount);
                    }

                    if (IsStraySidecarName(file.Name))
                    {
                        return BackupPackageVerificationResult.Invalid("DESTINATION_COLLISION", "Destination contains an active or stray WAL/SHM/swap/temp sidecar file.", consistencyMode, storeCount, fileCount);
                    }
                }
            }
        }

        return null;
    }

    private static string? NormalizeSafeRelativePath(string? raw)
    {
        if (string.IsNullOrEmpty(raw)
            || !string.Equals(raw, raw.Trim(), StringComparison.Ordinal)
            || raw.Contains('\0')
            || raw.Contains('\\')
            || raw.Contains(':')
            || raw.StartsWith('/')
            || raw.EndsWith('/'))
        {
            return null;
        }

        string[] segments = raw.Split('/');
        foreach (string seg in segments)
        {
            if (string.IsNullOrEmpty(seg) || seg is "." or "..")
            {
                return null;
            }
        }

        return string.Join('/', segments);
    }

    private static bool IsSameOrAncestorPrefix(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return a.StartsWith(b + "/", StringComparison.OrdinalIgnoreCase)
            || b.StartsWith(a + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsStraySidecarName(string fileName)
        => StraySidecarSuffixes.Any(s => fileName.EndsWith(s, StringComparison.OrdinalIgnoreCase));

    private static bool IsLowercaseHex64(string value)
    {
        if (value.Length != 64) return false;
        foreach (char c in value)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            {
                return false;
            }
        }
        return true;
    }

    private static bool TryReadInt(JsonElement obj, string propName, out int value)
    {
        value = 0;
        return obj.TryGetProperty(propName, out JsonElement el)
            && el.ValueKind == JsonValueKind.Number
            && el.TryGetInt32(out value);
    }

    private static bool TryReadUtcTimestamp(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out JsonElement el) || el.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? raw = el.GetString();
        if (string.IsNullOrWhiteSpace(raw)
            || !string.Equals(raw, raw.Trim(), StringComparison.Ordinal)
            || (!raw.Contains('T') && !raw.Contains('t'))
            || !(raw.EndsWith("Z", StringComparison.Ordinal) || raw.EndsWith("+00:00", StringComparison.Ordinal)))
        {
            return false;
        }

        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsed)
            && parsed.Offset == TimeSpan.Zero;
    }

    private static bool HasDuplicateJsonKeys(byte[] jsonBytes)
    {
        try
        {
            var reader = new Utf8JsonReader(jsonBytes, new JsonReaderOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            var stack = new Stack<HashSet<string>>();
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        stack.Push(new HashSet<string>(StringComparer.Ordinal));
                        break;
                    case JsonTokenType.EndObject:
                        stack.Pop();
                        break;
                    case JsonTokenType.PropertyName:
                        if (!stack.Peek().Add(reader.GetString()!))
                        {
                            return true;
                        }
                        break;
                }
            }
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsSymlinkOrReparsePoint(FileSystemInfo info)
        => info.LinkTarget is not null || (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0);

    private static bool HasSymlinkOrReparsePointInChain(string fullPath)
        => PathDiscovery.HasReparsePointOrSymlinkInChain(fullPath);
}
