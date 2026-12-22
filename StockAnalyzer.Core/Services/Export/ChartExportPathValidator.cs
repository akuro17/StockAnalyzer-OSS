using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Export;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Resolved and validated chart export target path strictly contained inside an export root directory.
/// </summary>
public readonly record struct ChartExportResolvedPath(
    string NormalizedRoot,
    string TargetDirectory,
    string FullPath,
    string RelativeKey,
    string[] SubdirSegments);

/// <summary>
/// Validates subdirectories, filenames, symlink/reparse-point invariants, and root containment
/// for chart image and manifest exports.
/// </summary>
public static class ChartExportPathValidator
{
    public const int MaxSubdirDepth = 2;
    public const int MaxSubdirSegmentLength = 64;
    public const string PngExtension = ".png";
    public const string JsonExtension = ".json";
    public const int MaxIndicatorIdLength = 48;
    public const int MaxFileNameSuffixLength = 32;
    public const string DefaultGuiIndicatorFallback = "indicator";

    /// <summary>
    /// Validates an optional relative subdirectory path.
    /// Accepts <see langword="null"/> or empty string (export root), rejects backslashes,
    /// leading/trailing slashes, empty segments, depth greater than <see cref="MaxSubdirDepth"/>,
    /// and any segment failing <see cref="AttestedFileNames.IsPlain(string?)"/>.
    /// </summary>
    public static bool TryValidateSubdir(string? subdir, out string[] normalizedSegments, out string? errorMessage)
    {
        if (subdir is null || subdir.Length == 0)
        {
            normalizedSegments = Array.Empty<string>();
            errorMessage = null;
            return true;
        }

        if (string.IsNullOrWhiteSpace(subdir))
        {
            normalizedSegments = Array.Empty<string>();
            errorMessage = "Subdirectory must not be whitespace-only.";
            return false;
        }

        if (subdir.Contains('\\', StringComparison.Ordinal))
        {
            normalizedSegments = Array.Empty<string>();
            errorMessage = "Subdirectory must use '/' as the path separator.";
            return false;
        }

        if (subdir[0] == '/' || subdir[^1] == '/')
        {
            normalizedSegments = Array.Empty<string>();
            errorMessage = "Subdirectory must not start or end with '/'.";
            return false;
        }

        if (subdir.Contains("//", StringComparison.Ordinal))
        {
            normalizedSegments = Array.Empty<string>();
            errorMessage = "Subdirectory must not contain empty path segments.";
            return false;
        }

        string[] segments = subdir.Split('/');
        if (segments.Length > MaxSubdirDepth)
        {
            normalizedSegments = Array.Empty<string>();
            errorMessage = $"Subdirectory depth must not exceed {MaxSubdirDepth} levels.";
            return false;
        }

        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i].Length > MaxSubdirSegmentLength)
            {
                normalizedSegments = Array.Empty<string>();
                errorMessage = $"Subdirectory segment length must not exceed {MaxSubdirSegmentLength} characters.";
                return false;
            }

            if (!AttestedFileNames.IsPlain(segments[i]))
            {
                normalizedSegments = Array.Empty<string>();
                errorMessage = "Subdirectory contains an invalid or reserved path segment.";
                return false;
            }
        }

        normalizedSegments = segments;
        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Validates a PNG export filename. Enforces strict lowercase <c>.png</c> extension and plain filename rules.
    /// </summary>
    public static bool TryValidatePngFileName(string? fileName, out string? errorMessage)
        => TryValidateFileNameWithExtension(fileName, PngExtension, out errorMessage);

    /// <summary>
    /// Validates a JSON manifest filename. Enforces strict lowercase <c>.json</c> extension and plain filename rules.
    /// </summary>
    public static bool TryValidateManifestFileName(string? fileName, out string? errorMessage)
        => TryValidateFileNameWithExtension(fileName, JsonExtension, out errorMessage);

    /// <summary>
    /// Validates a manifest <c>relativeKey</c> (forward-slash separated plain segments, no traversal or separators at ends).
    /// </summary>
    public static bool TryValidateRelativeKey(string? relativeKey)
    {
        if (string.IsNullOrWhiteSpace(relativeKey))
        {
            return false;
        }

        if (relativeKey.Contains('\\', StringComparison.Ordinal)
            || relativeKey[0] == '/'
            || relativeKey[^1] == '/'
            || relativeKey.Contains("//", StringComparison.Ordinal))
        {
            return false;
        }

        string[] segments = relativeKey.Split('/');
        if (segments.Length == 0 || segments.Length > MaxSubdirDepth + 1)
        {
            return false;
        }

        for (int i = 0; i < segments.Length; i++)
        {
            if (i < segments.Length - 1 && segments[i].Length > MaxSubdirSegmentLength)
            {
                return false;
            }

            if (!AttestedFileNames.IsPlain(segments[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Builds a deterministic, OS-safe lowercase <c>.png</c> filename from canonical symbol, timeframe token,
    /// and optional end date using <see cref="ChartExportFileNameGenerator.SanitizeComponent(string, string)"/>.
    /// </summary>
    public static string BuildChartPngFileName(string canonicalSymbol, string timeFrameToken, DateOnly? endDate = null)
    {
        string cleanSymbol = ChartExportFileNameGenerator.FormatSymbolComponent(canonicalSymbol);
        string cleanTimeFrame = ChartExportFileNameGenerator.SanitizeComponent(timeFrameToken, "Daily");

        string stem = endDate.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{cleanSymbol}_{cleanTimeFrame}_{endDate.Value:yyyyMMdd}")
            : string.Create(CultureInfo.InvariantCulture, $"{cleanSymbol}_{cleanTimeFrame}");

        stem = ChartExportFileNameGenerator.EnsureNotReserved(stem);
        string fileName = stem + PngExtension;

        if (!TryValidatePngFileName(fileName, out string? error))
        {
            throw new ArgumentException(error ?? "Generated PNG filename is invalid.", nameof(canonicalSymbol));
        }

        return fileName;
    }

    /// <summary>
    /// Validates a raw <c>fileNameSuffix</c> before sanitization, rejecting control characters,
    /// path separators (<c>/</c>, <c>\</c>), and parent traversal (<c>..</c>).
    /// </summary>
    public static bool TryValidateRawFileNameSuffix(string? rawSuffix, out string? errorMessage)
    {
        if (rawSuffix is null)
        {
            errorMessage = null;
            return true;
        }

        for (int i = 0; i < rawSuffix.Length; i++)
        {
            char c = rawSuffix[i];
            if (char.IsControl(c))
            {
                errorMessage = "File name suffix must not contain control characters.";
                return false;
            }

            if (c == '/' || c == '\\')
            {
                errorMessage = "File name suffix must not contain path separators.";
                return false;
            }
        }

        if (rawSuffix.Contains("..", StringComparison.Ordinal))
        {
            errorMessage = "File name suffix must not contain parent-directory traversal ('..').";
            return false;
        }

        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Sanitizes an arbitrary filename token using NFC normalization, ASCII <c>[A-Za-z0-9_-]</c> filtering,
    /// consecutive underscore collapsing, edge trimming (<c>_</c>, <c>-</c>, <c>.</c>), max-length truncation,
    /// and Windows reserved device name prefixing.
    /// </summary>
    public static string SanitizeFileNameToken(string? raw, int maxLength, string? emptyFallback = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);

        if (string.IsNullOrEmpty(raw))
        {
            if (emptyFallback is not null)
            {
                return emptyFallback;
            }

            throw new ArgumentException("File name token must not be empty.", nameof(raw));
        }

        string normalized = raw.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(Math.Min(normalized.Length, maxLength + 1));
        bool previousWasUnderscore = false;

        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            bool isAllowed = (c is >= 'A' and <= 'Z')
                || (c is >= 'a' and <= 'z')
                || (c is >= '0' and <= '9')
                || c == '_'
                || c == '-';

            if (isAllowed)
            {
                if (c == '_')
                {
                    if (!previousWasUnderscore)
                    {
                        sb.Append('_');
                        previousWasUnderscore = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    previousWasUnderscore = false;
                }
            }
            else if (!previousWasUnderscore)
            {
                sb.Append('_');
                previousWasUnderscore = true;
            }
        }

        string trimmed = sb.ToString().Trim('_', '-', '.');
        if (trimmed.Length > maxLength)
        {
            trimmed = trimmed.Substring(0, maxLength).TrimEnd('_', '-', '.');
        }

        if (trimmed.Length == 0)
        {
            if (emptyFallback is not null)
            {
                return emptyFallback;
            }

            throw new ArgumentException("File name token becomes empty after sanitization.", nameof(raw));
        }

        if (WindowsDeviceFileName.IsReserved(trimmed))
        {
            if (trimmed.Length >= maxLength)
            {
                trimmed = maxLength == 1
                    ? "_"
                    : "_" + trimmed.Substring(0, maxLength - 1).TrimEnd('_', '-', '.');
            }
            else
            {
                trimmed = "_" + trimmed;
            }
        }

        return trimmed;
    }

    /// <summary>
    /// Sanitizes an MCP/CLI indicator identifier to at most <see cref="MaxIndicatorIdLength"/> characters,
    /// throwing <see cref="ArgumentException"/> when the sanitized result is empty.
    /// </summary>
    public static string SanitizeIndicatorId(string? rawIndicatorId)
        => SanitizeFileNameToken(rawIndicatorId, MaxIndicatorIdLength, emptyFallback: null);

    /// <summary>
    /// Sanitizes a GUI indicator display name to at most <see cref="MaxIndicatorIdLength"/> characters,
    /// falling back to <see cref="DefaultGuiIndicatorFallback"/> when the sanitized result is empty.
    /// </summary>
    public static string SanitizeGuiIndicatorName(string? rawIndicatorName)
        => SanitizeFileNameToken(rawIndicatorName, MaxIndicatorIdLength, emptyFallback: DefaultGuiIndicatorFallback);

    /// <summary>
    /// Validates and sanitizes an optional MCP/CLI <c>fileNameSuffix</c> to at most <see cref="MaxFileNameSuffixLength"/> characters.
    /// Returns <see langword="null"/> when <paramref name="rawSuffix"/> is <see langword="null"/>.
    /// </summary>
    public static string? SanitizeFileNameSuffix(string? rawSuffix)
    {
        if (rawSuffix is null)
        {
            return null;
        }

        if (!TryValidateRawFileNameSuffix(rawSuffix, out string? error))
        {
            throw new ArgumentException(error ?? "Invalid file name suffix.", nameof(rawSuffix));
        }

        return SanitizeFileNameToken(rawSuffix, MaxFileNameSuffixLength, emptyFallback: null);
    }

    /// <summary>
    /// Builds an MCP/CLI chart PNG filename: <c>{Symbol}_{TimeFrame}[_{SanitizedSuffix}][_{yyyyMMdd}].png</c>.
    /// </summary>
    public static string BuildChartPngFileName(
        string canonicalSymbol,
        string timeFrameToken,
        DateOnly? endDate,
        string? fileNameSuffix)
    {
        if (fileNameSuffix is null)
        {
            return BuildChartPngFileName(canonicalSymbol, timeFrameToken, endDate);
        }

        string cleanSymbol = ChartExportFileNameGenerator.FormatSymbolComponent(canonicalSymbol);
        string cleanTimeFrame = ChartExportFileNameGenerator.SanitizeComponent(timeFrameToken, "Daily");
        string? cleanSuffix = SanitizeFileNameSuffix(fileNameSuffix);

        var sb = new StringBuilder(cleanSymbol.Length + cleanTimeFrame.Length + 48);
        sb.Append(cleanSymbol).Append('_').Append(cleanTimeFrame);
        if (!string.IsNullOrEmpty(cleanSuffix))
        {
            sb.Append('_').Append(cleanSuffix);
        }

        if (endDate.HasValue)
        {
            sb.Append('_').Append(endDate.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        }

        string stem = ChartExportFileNameGenerator.EnsureNotReserved(sb.ToString());
        string fileName = stem + PngExtension;
        if (!TryValidatePngFileName(fileName, out string? error))
        {
            throw new ArgumentException(error ?? "Generated PNG filename is invalid.", nameof(canonicalSymbol));
        }

        return fileName;
    }

    /// <summary>
    /// Builds a fixed-length collision-safe MCP/CLI comparison chart PNG filename:
    /// <c>{PrimarySymbol}_cmp_{Hash8}_{TimeFrame}[_{SanitizedSuffix}][_{yyyyMMdd}].png</c>.
    /// </summary>
    public static string BuildComparisonChartPngFileName(
        string primaryCanonicalSymbol,
        string comparisonHash8,
        string timeFrameToken,
        DateOnly? endDate = null,
        string? fileNameSuffix = null)
    {
        string cleanSymbol = ChartExportFileNameGenerator.FormatSymbolComponent(primaryCanonicalSymbol);
        string cleanHash = SanitizeFileNameToken(comparisonHash8, 8, "00000000").ToLowerInvariant();
        string cleanTimeFrame = ChartExportFileNameGenerator.SanitizeComponent(timeFrameToken, "Daily");
        string? cleanSuffix = SanitizeFileNameSuffix(fileNameSuffix);

        var sb = new StringBuilder(cleanSymbol.Length + cleanTimeFrame.Length + 48);
        sb.Append(cleanSymbol).Append("_cmp_").Append(cleanHash).Append('_').Append(cleanTimeFrame);
        if (!string.IsNullOrEmpty(cleanSuffix))
        {
            sb.Append('_').Append(cleanSuffix);
        }

        if (endDate.HasValue)
        {
            sb.Append('_').Append(endDate.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        }

        string stem = ChartExportFileNameGenerator.EnsureNotReserved(sb.ToString());
        string fileName = stem + PngExtension;
        if (!TryValidatePngFileName(fileName, out string? error))
        {
            throw new ArgumentException(error ?? "Generated comparison PNG filename is invalid.", nameof(primaryCanonicalSymbol));
        }

        return fileName;
    }

    /// <summary>
    /// Builds an MCP/CLI standalone indicator PNG filename:
    /// <c>{Symbol}_{TimeFrame}_ind_{SanitizedIndicatorId}[_{SanitizedSuffix}][_{yyyyMMdd}].png</c>.
    /// </summary>
    public static string BuildStandaloneIndicatorPngFileName(
        string canonicalSymbol,
        string timeFrameToken,
        string indicatorId,
        DateOnly? endDate = null,
        string? fileNameSuffix = null)
    {
        string cleanSymbol = ChartExportFileNameGenerator.FormatSymbolComponent(canonicalSymbol);
        string cleanTimeFrame = ChartExportFileNameGenerator.SanitizeComponent(timeFrameToken, "Daily");
        string cleanIndicatorId = SanitizeIndicatorId(indicatorId);
        string? cleanSuffix = SanitizeFileNameSuffix(fileNameSuffix);

        var sb = new StringBuilder(cleanSymbol.Length + cleanTimeFrame.Length + cleanIndicatorId.Length + 64);
        sb.Append(cleanSymbol).Append('_').Append(cleanTimeFrame).Append("_ind_").Append(cleanIndicatorId);
        if (!string.IsNullOrEmpty(cleanSuffix))
        {
            sb.Append('_').Append(cleanSuffix);
        }

        if (endDate.HasValue)
        {
            sb.Append('_').Append(endDate.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        }

        string stem = ChartExportFileNameGenerator.EnsureNotReserved(sb.ToString());
        string fileName = stem + PngExtension;
        if (!TryValidatePngFileName(fileName, out string? error))
        {
            throw new ArgumentException(error ?? "Generated standalone indicator PNG filename is invalid.", nameof(indicatorId));
        }

        return fileName;
    }

    /// <summary>
    /// Pre-flight collision check for MCP/CLI batch exports using <see cref="StringComparer.OrdinalIgnoreCase"/>.
    /// Throws <see cref="ArgumentException"/> before any file is written when two planned names collide.
    /// </summary>
    public static void ValidateNoFileNameCollisions(IEnumerable<string> plannedFileNames)
    {
        ArgumentNullException.ThrowIfNull(plannedFileNames);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string fileName in plannedFileNames)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            if (!seen.Add(fileName))
            {
                throw new ArgumentException(
                    $"Planned export filenames contain a case-insensitive collision on '{fileName}'.",
                    nameof(plannedFileNames));
            }
        }
    }

    /// <summary>
    /// Resolves case-insensitive filename collisions for GUI exports by appending <c>_2</c>, <c>_3</c>, ...
    /// before the file extension.
    /// </summary>
    public static IReadOnlyList<string> ResolveUniqueFileNames(IEnumerable<string> plannedFileNames)
    {
        ArgumentNullException.ThrowIfNull(plannedFileNames);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolved = new List<string>();

        foreach (string fileName in plannedFileNames)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            if (seen.Add(fileName))
            {
                resolved.Add(fileName);
                continue;
            }

            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            int suffix = 2;
            string candidate;
            do
            {
                candidate = string.Create(CultureInfo.InvariantCulture, $"{stem}_{suffix}{ext}");
                suffix++;
            }
            while (!seen.Add(candidate));

            resolved.Add(candidate);
        }

        return resolved;
    }

    /// <summary>
    /// Builds a normalized forward-slash relative key from validated subdirectory segments and filename.
    /// </summary>
    public static string BuildRelativeKey(IReadOnlyList<string> subdirSegments, string fileName)
    {
        ArgumentNullException.ThrowIfNull(subdirSegments);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return subdirSegments.Count == 0
            ? fileName
            : string.Join('/', subdirSegments) + "/" + fileName;
    }

    /// <summary>
    /// Normalizes and validates the export root directory. Rejects UNC paths, symlinks, reparse points, and existing files.
    /// </summary>
    public static string NormalizeExportRoot(string exportRootDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportRootDir);

        if (IsUncPath(exportRootDir))
        {
            throw new ArgumentException("Export root directory must not be a UNC path.", nameof(exportRootDir));
        }

        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(exportRootDir));
        if (IsUncPath(normalizedRoot))
        {
            throw new ArgumentException("Export root directory must not be a UNC path.", nameof(exportRootDir));
        }

        ValidateRootEntry(normalizedRoot);
        return normalizedRoot;
    }

    /// <summary>
    /// Explicitly validates a user-chosen batch export root directory before any work starts:
    /// checks UNC/reparse/file invariants via <see cref="NormalizeExportRoot"/>, ensures no containment
    /// overlap with <paramref name="forbiddenRoots"/>, creates the directory if missing, and verifies writability.
    /// </summary>
    public static string ValidateExplicitExportRoot(
        string exportRootDir,
        IEnumerable<string?>? forbiddenRoots = null)
    {
        string normalizedRoot = NormalizeExportRoot(exportRootDir);

        if (forbiddenRoots is not null)
        {
            foreach (string? rawForbidden in forbiddenRoots)
            {
                if (string.IsNullOrWhiteSpace(rawForbidden))
                {
                    continue;
                }

                string normalizedForbidden;
                try
                {
                    normalizedForbidden = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawForbidden.Trim()));
                }
                catch (Exception)
                {
                    continue;
                }

                if (string.Equals(normalizedRoot, normalizedForbidden, PathDiscovery.PathComparison)
                    || IsStrictlyContainedInRoot(normalizedForbidden, normalizedRoot)
                    || IsStrictlyContainedInRoot(normalizedRoot, normalizedForbidden))
                {
                    throw new InvalidOperationException(
                        "Export directory overlaps an application data, market data, or configuration directory.");
                }
            }
        }

        if (!Directory.Exists(normalizedRoot))
        {
            Directory.CreateDirectory(normalizedRoot);
        }

        ValidateRootEntry(normalizedRoot);

        // Verify actual filesystem write permission without falling back to any other directory.
        string probePath = Path.Combine(normalizedRoot, $".sa_write_probe_{Guid.NewGuid():N}.tmp");
        using (var probe = new FileStream(
            probePath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 1,
            FileOptions.DeleteOnClose))
        {
            probe.WriteByte(0);
        }

        return normalizedRoot;
    }

    /// <summary>
    /// Resolves and validates a target export path strictly inside <paramref name="exportRootDir"/>.
    /// Checks reparse points across the root-to-target chain, prefix containment, and existing directories
    /// before any existence check or write occurs.
    /// </summary>
    public static ChartExportResolvedPath ResolveAndValidateTargetPath(
        string exportRootDir,
        string? subdir,
        string fileName,
        bool isManifest = false)
        => ResolveAndValidateTargetPathCore(exportRootDir, subdir, fileName, isManifest, null);

    /// <summary>Validates an explicitly formatted image using the existing root and path checks.</summary>
    public static ChartExportResolvedPath ResolveAndValidateTargetPath(
        string exportRootDir, string? subdir, string fileName, ImageExportFormat encodedFormat)
    {
        if (!Enum.IsDefined(encodedFormat))
        {
            throw new ArgumentOutOfRangeException(nameof(encodedFormat));
        }

        return ResolveAndValidateTargetPathCore(exportRootDir, subdir, fileName, false, encodedFormat);
    }

    private static ChartExportResolvedPath ResolveAndValidateTargetPathCore(
        string exportRootDir, string? subdir, string fileName, bool isManifest, ImageExportFormat? encodedFormat)
    {
        string normalizedRoot = NormalizeExportRoot(exportRootDir);

        if (!TryValidateSubdir(subdir, out string[] segments, out string? subdirError))
        {
            throw new ArgumentException(subdirError ?? "Invalid subdirectory.", nameof(subdir));
        }

        bool validName = isManifest
            ? TryValidateManifestFileName(fileName, out string? nameError)
            : encodedFormat is { } format
                ? TryValidateFileNameWithExtension(fileName, ChartExportFileNameGenerator.GetFileExtension(format), out nameError)
                : TryValidatePngFileName(fileName, out nameError);
        if (!validName)
        {
            throw new ArgumentException(nameError ?? "Invalid export filename.", nameof(fileName));
        }

        string targetDirectory = normalizedRoot;
        for (int i = 0; i < segments.Length; i++)
        {
            targetDirectory = Path.Combine(targetDirectory, segments[i]);
        }

        targetDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
        string fullPath = Path.GetFullPath(Path.Combine(targetDirectory, fileName));
        string relativeKey = BuildRelativeKey(segments, fileName);

        // Enforce strict root-prefix containment before touching the filesystem.
        EnsureContainedDirectory(normalizedRoot, targetDirectory);
        EnsureStrictlyContainedPath(normalizedRoot, fullPath);

        // Validate every directory from exportRootDir down to targetDirectory and the target path itself.
        ValidateDirectoryChainNoReparsePoint(normalizedRoot, segments);
        ValidateTargetFilePath(fullPath, relativeKey);

        return new ChartExportResolvedPath(normalizedRoot, targetDirectory, fullPath, relativeKey, segments);
    }

    /// <summary>
    /// Re-validates the root-to-target directory chain and target file path after acquiring a path lock.
    /// </summary>
    public static void ValidateExistingPathBeforeWrite(
        string normalizedRoot,
        IReadOnlyList<string> subdirSegments,
        string fullPath,
        string relativeKey)
    {
        ValidateRootEntry(normalizedRoot);
        EnsureStrictlyContainedPath(normalizedRoot, fullPath);
        ValidateDirectoryChainNoReparsePoint(normalizedRoot, subdirSegments);
        ValidateTargetFilePath(fullPath, relativeKey);
    }

    /// <summary>
    /// Validates that <paramref name="fullPath"/> is not a symbolic link, reparse point, or existing directory.
    /// </summary>
    public static void ValidateTargetFilePath(string fullPath, string relativeKey)
    {
        var fileInfo = new FileInfo(fullPath);
        if (fileInfo.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Export target '{relativeKey}' must not be a symbolic link or reparse point.");
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(fullPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException($"Export target '{relativeKey}' must not be a symbolic link or reparse point.");
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                throw new IOException($"Export target '{relativeKey}' points to an existing directory.");
            }
        }
        catch (FileNotFoundException)
        {
            // Target file does not exist yet.
        }
        catch (DirectoryNotFoundException)
        {
            // Target parent directory does not exist yet.
        }
    }

    /// <summary>
    /// Validates <paramref name="normalizedRoot"/> and every intermediate directory down to
    /// <paramref name="directoryFullPath"/> against symbolic links and reparse points.
    /// </summary>
    public static void ValidateDirectoryChainToPathNoReparsePoint(string normalizedRoot, string directoryFullPath)
    {
        ValidateRootEntry(normalizedRoot);

        string normalizedTargetDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryFullPath));
        if (string.Equals(normalizedTargetDir, normalizedRoot, PathDiscovery.PathComparison))
        {
            return;
        }

        if (!IsStrictlyContainedInRoot(normalizedRoot, normalizedTargetDir))
        {
            throw new InvalidOperationException("Target directory escapes the export root.");
        }

        string relativeDir = Path.GetRelativePath(normalizedRoot, normalizedTargetDir);
        string[] segments = relativeDir.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        ValidateDirectoryChainNoReparsePoint(normalizedRoot, segments);
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="candidateFullPath"/> is strictly inside
    /// <paramref name="normalizedRoot"/> using OS-appropriate path comparison and a trailing separator guard.
    /// </summary>
    public static bool IsStrictlyContainedInRoot(string normalizedRoot, string candidateFullPath)
    {
        if (string.IsNullOrEmpty(normalizedRoot) || string.IsNullOrEmpty(candidateFullPath))
        {
            return false;
        }

        string rootPrefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;

        return candidateFullPath.StartsWith(rootPrefix, PathDiscovery.PathComparison);
    }

    private static bool IsUncPath(string path)
        => path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);

    private static bool TryValidateFileNameWithExtension(string? fileName, string requiredExtension, out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            errorMessage = "Filename must not be empty.";
            return false;
        }

        if (fileName.Contains('/', StringComparison.Ordinal) || fileName.Contains('\\', StringComparison.Ordinal))
        {
            errorMessage = "Filename must not contain path separators.";
            return false;
        }

        if (!fileName.EndsWith(requiredExtension, StringComparison.Ordinal))
        {
            errorMessage = $"Filename must end with lowercase '{requiredExtension}'.";
            return false;
        }

        if (fileName.Length <= requiredExtension.Length)
        {
            errorMessage = $"Filename must include a non-empty name before '{requiredExtension}'.";
            return false;
        }

        if (!AttestedFileNames.IsPlain(fileName))
        {
            errorMessage = "Filename contains invalid characters or a reserved system name.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    private static void EnsureContainedDirectory(string normalizedRoot, string targetDirectory)
    {
        if (string.Equals(targetDirectory, normalizedRoot, PathDiscovery.PathComparison))
        {
            return;
        }

        if (!IsStrictlyContainedInRoot(normalizedRoot, targetDirectory))
        {
            throw new InvalidOperationException("Export target directory escapes the export root.");
        }
    }

    private static void EnsureStrictlyContainedPath(string normalizedRoot, string fullPath)
    {
        if (!IsStrictlyContainedInRoot(normalizedRoot, fullPath))
        {
            throw new InvalidOperationException("Export target path escapes the export root.");
        }
    }

    private static void ValidateRootEntry(string normalizedRoot)
    {
        var dirInfo = new DirectoryInfo(normalizedRoot);
        if (dirInfo.LinkTarget is not null)
        {
            throw new InvalidOperationException("Export root directory must not be a symbolic link or reparse point.");
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(normalizedRoot);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("Export root directory must not be a symbolic link or reparse point.");
            }

            if ((attributes & FileAttributes.Directory) == 0)
            {
                throw new IOException("Export root path points to an existing file rather than a directory.");
            }
        }
        catch (FileNotFoundException)
        {
            // Root directory does not exist yet; allowed until creation time.
        }
        catch (DirectoryNotFoundException)
        {
            // Parent of root directory does not exist yet; allowed until creation time.
        }
    }

    private static void ValidateDirectoryChainNoReparsePoint(string normalizedRoot, IReadOnlyList<string> segments)
    {
        string current = normalizedRoot;
        for (int i = 0; i < segments.Count; i++)
        {
            current = Path.Combine(current, segments[i]);

            var dirInfo = new DirectoryInfo(current);
            if (dirInfo.LinkTarget is not null)
            {
                throw new InvalidOperationException("Export subdirectory must not be a symbolic link or reparse point.");
            }

            try
            {
                FileAttributes attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException("Export subdirectory must not be a symbolic link or reparse point.");
                }

                if ((attributes & FileAttributes.Directory) == 0)
                {
                    throw new IOException("Export subdirectory path conflicts with an existing file.");
                }
            }
            catch (FileNotFoundException)
            {
                // Directory segment does not exist yet; deeper segments cannot exist either.
                break;
            }
            catch (DirectoryNotFoundException)
            {
                break;
            }
        }
    }
}
