using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Export;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Filesystem implementation of <see cref="IChartExportWriteGateway"/> with three-phase non-nested
/// <see cref="SerializedPathGate"/> locking, atomic file writes, and BOM-free LF-only manifest serialization.
/// </summary>
public sealed class FileChartExportWriteGateway : IChartExportWriteGateway
{
    public const string FileAlreadyExistsReason = "FILE_ALREADY_EXISTS";
    public const string CorruptManifestRebuiltWarningCode = "CORRUPT_MANIFEST_REBUILT";
    public const string DefaultManifestFileName = "manifest.json";
    public const string StatusSucceeded = "succeeded";
    public const string StatusSkipped = "skipped";
    public const string StatusFailed = "failed";
    public const int MaxManifestBytes = 4 * 1024 * 1024;

    private const int ReadChunkSize = 16 * 1024;
    private const int MaxUniqueManifestAttempts = 8;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _exportRootDir;
    private readonly int _maxManifestBytes;

    /// <summary>
    /// Creates a gateway anchored at the canonical <c>Data/Exports/Charts</c> root directory.
    /// </summary>
    public FileChartExportWriteGateway()
        : this(PathDiscovery.ResolveChartExportsDirectoryWithoutCreating(), MaxManifestBytes)
    {
    }

    /// <summary>
    /// Creates a gateway anchored at an explicit export root directory with an optional manifest size cap (primarily for DI and tests).
    /// </summary>
    public FileChartExportWriteGateway(string exportRootDir, int maxManifestBytes = MaxManifestBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxManifestBytes);
        _exportRootDir = ChartExportPathValidator.NormalizeExportRoot(exportRootDir);
        _maxManifestBytes = maxManifestBytes;
    }

    /// <inheritdoc />
    public string ExportRootDirectory => _exportRootDir;

    /// <summary>
    /// Maximum allowed byte length when reading an existing export manifest.
    /// </summary>
    public int MaxManifestSizeBytes => _maxManifestBytes;

    /// <inheritdoc />
    public bool TryPrecheckExistingImage(string? subdir, string fileName, out string relativeKey)
    {
        ChartExportResolvedPath resolved = ChartExportPathValidator.ResolveAndValidateTargetPath(
            _exportRootDir,
            subdir,
            fileName,
            isManifest: false);

        relativeKey = resolved.RelativeKey;
        return File.Exists(resolved.FullPath);
    }

    /// <inheritdoc />
    public bool TryPrecheckExistingImage(string? subdir, string fileName, ImageExportFormat format, out string relativeKey)
    {
        ChartExportResolvedPath resolved = ChartExportPathValidator.ResolveAndValidateTargetPath(_exportRootDir, subdir, fileName, format);
        relativeKey = resolved.RelativeKey;
        return File.Exists(resolved.FullPath);
    }

    /// <inheritdoc />
    public async Task<ChartExportManifestSnapshot> ReadManifestSnapshotAsync(
        string? subdir,
        string? manifestFileName = null,
        CancellationToken ct = default)
    {
        string effectiveFileName = string.IsNullOrEmpty(manifestFileName)
            ? DefaultManifestFileName
            : manifestFileName;

        ChartExportResolvedPath resolved = ChartExportPathValidator.ResolveAndValidateTargetPath(
            _exportRootDir,
            subdir,
            effectiveFileName,
            isManifest: true);

        // Phase 0 lock: acquire only the manifest path gate and release before any Phase 1 image work.
        using (await SerializedPathGate.AcquireAsync(resolved.FullPath, ct).ConfigureAwait(false))
        {
            ChartExportPathValidator.ValidateExistingPathBeforeWrite(
                resolved.NormalizedRoot,
                resolved.SubdirSegments,
                resolved.FullPath,
                resolved.RelativeKey);

            if (!File.Exists(resolved.FullPath))
            {
                return new ChartExportManifestSnapshot
                {
                    RelativeKey = resolved.RelativeKey,
                    Status = ChartExportManifestReadStatus.NotFound,
                };
            }

            try
            {
                (byte[] existingBytes, bool sizeExceeded) = await TryReadFileWithSizeCapAsync(resolved.FullPath, ct).ConfigureAwait(false);
                if (sizeExceeded)
                {
                    return new ChartExportManifestSnapshot
                    {
                        RelativeKey = resolved.RelativeKey,
                        Status = ChartExportManifestReadStatus.SizeLimitExceeded,
                        ErrorMessage = $"Existing manifest '{resolved.RelativeKey}' exceeds the maximum allowed size of {_maxManifestBytes} bytes.",
                    };
                }

                ChartExportManifestDocument document = DeserializeManifestOrThrow(existingBytes, resolved.RelativeKey);
                return new ChartExportManifestSnapshot
                {
                    RelativeKey = resolved.RelativeKey,
                    Status = ChartExportManifestReadStatus.Found,
                    Document = document,
                };
            }
            catch (ChartExportManifestCorruptException ex)
            {
                return new ChartExportManifestSnapshot
                {
                    RelativeKey = resolved.RelativeKey,
                    Status = ChartExportManifestReadStatus.Corrupt,
                    ErrorMessage = SanitizeErrorMessage(ex),
                };
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new UnauthorizedAccessException(
                    $"Access denied while reading export manifest '{resolved.RelativeKey}'.",
                    ex);
            }
            catch (IOException ex)
            {
                throw WrapIoExceptionWithoutHostPath(ex, $"I/O error while reading export manifest '{resolved.RelativeKey}'.");
            }
        }
    }

    /// <inheritdoc />
    public async Task<ChartExportImageVerificationResult> VerifyExistingImageAsync(
        string? subdir,
        string fileName,
        CancellationToken ct = default)
    {
        ChartExportResolvedPath resolved = ChartExportPathValidator.ResolveAndValidateTargetPath(
            _exportRootDir,
            subdir,
            fileName,
            isManifest: false);

        return await VerifyExistingImageCoreAsync(resolved, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ChartExportImageVerificationResult> VerifyExistingImageAsync(
        string? subdir, string fileName, ImageExportFormat format, CancellationToken ct = default)
    {
        ChartExportResolvedPath resolved = ChartExportPathValidator.ResolveAndValidateTargetPath(_exportRootDir, subdir, fileName, format);
        return await VerifyExistingImageCoreAsync(resolved, ct).ConfigureAwait(false);
    }

    private static async Task<ChartExportImageVerificationResult> VerifyExistingImageCoreAsync(
        ChartExportResolvedPath resolved, CancellationToken ct)
    {
        // Phase 1 lock: acquire only the image target path gate (strictly non-nested with the manifest gate).
        using (await SerializedPathGate.AcquireAsync(resolved.FullPath, ct).ConfigureAwait(false))
        {
            ChartExportPathValidator.ValidateExistingPathBeforeWrite(
                resolved.NormalizedRoot,
                resolved.SubdirSegments,
                resolved.FullPath,
                resolved.RelativeKey);

            var fileInfo = new FileInfo(resolved.FullPath);
            if (!fileInfo.Exists || fileInfo.LinkTarget is not null)
            {
                return new ChartExportImageVerificationResult(resolved.RelativeKey, IsValidNonEmptyFile: false, FileSizeBytes: 0L);
            }

            FileAttributes attrs = fileInfo.Attributes;
            if (attrs.HasFlag(FileAttributes.ReparsePoint) || attrs.HasFlag(FileAttributes.Directory))
            {
                return new ChartExportImageVerificationResult(resolved.RelativeKey, IsValidNonEmptyFile: false, FileSizeBytes: 0L);
            }

            long length = fileInfo.Length;
            return new ChartExportImageVerificationResult(
                resolved.RelativeKey,
                IsValidNonEmptyFile: length > 0L,
                FileSizeBytes: length > 0L ? length : 0L);
        }
    }

    /// <inheritdoc />
    public async Task<ChartExportImageWriteResult> WriteImageAsync(
        ChartExportImageWriteRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PngBytes.IsEmpty)
        {
            throw new ArgumentException("PNG payload must not be empty.", nameof(request));
        }

        ChartExportResolvedPath resolved = ChartExportPathValidator.ResolveAndValidateTargetPath(
            _exportRootDir,
            request.Subdir,
            request.FileName,
            isManifest: false);

        return await WriteImageCoreAsync(resolved, request.PngBytes, request.Metadata, request.Overwrite, ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ChartExportImageWriteResult> WriteEncodedImageAsync(
        string? subdir, string fileName, ChartEncodedImage image, bool overwrite, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ct.ThrowIfCancellationRequested();
        ChartExportResolvedPath resolved = ChartExportPathValidator.ResolveAndValidateTargetPath(
            _exportRootDir, subdir, fileName, image.Format);
        return await WriteImageCoreAsync(resolved, image.Bytes, null, overwrite, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ChartExportImageWriteResult> WriteEncodedImageWithMetadataAsync(
        string? subdir, string fileName, ChartEncodedImage image, ChartImageMetadata metadata,
        bool writeSidecar, bool overwrite, long maxEncodedBytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEncodedBytes);
        ct.ThrowIfCancellationRequested();
        if (writeSidecar && image.Format != ImageExportFormat.Webp)
        {
            throw new ArgumentException("A chart image metadata sidecar is only available for WebP.", nameof(writeSidecar));
        }

        ChartExportResolvedPath resolved = ChartExportPathValidator.ResolveAndValidateTargetPath(
            _exportRootDir, subdir, fileName, image.Format);
        ReadOnlyMemory<byte> payload = PrepareEncodedMetadata(image, metadata);
        if (payload.Length > maxEncodedBytes)
        {
            throw new InvalidOperationException("Chart image with embedded metadata exceeds its admitted output size.");
        }

        byte[]? sidecarBytes = null;
        ChartExportResolvedPath? sidecar = null;
        if (writeSidecar)
        {
            string imageSha256 = Convert.ToHexString(SHA256.HashData(image.Bytes.Span)).ToLowerInvariant();
            string json = JsonSerializer.Serialize(new
            {
                imageKey = resolved.RelativeKey,
                imageSha256,
                metadata,
            }, ManifestJsonOptions);
            if (Encoding.UTF8.GetByteCount(json) > _maxManifestBytes)
            {
                throw new InvalidOperationException("Chart image metadata sidecar exceeds the existing JSON size limit.");
            }

            sidecarBytes = Encoding.UTF8.GetBytes(json);
            // The name binds the sidecar to both actual image bytes and metadata, so a later overwrite
            // or independent writer can never relabel an older sidecar.
            string sidecarName = string.Concat(fileName, ".", ContentHash.OfText(json), ChartExportPathValidator.JsonExtension);
            sidecar = ChartExportPathValidator.ResolveAndValidateTargetPath(_exportRootDir, subdir, sidecarName, isManifest: true);
        }

        ChartExportImageWriteResult result = await WriteImageCoreAsync(resolved, payload, null, overwrite, ct).ConfigureAwait(false);
        if (result.Status != ChartExportWriteStatus.Succeeded || sidecar is not { } target || sidecarBytes is null)
        {
            return result;
        }

        // The image has already committed. Its result remains truthful even if the independent
        // sidecar write fails or is cancelled; never try to roll back another writer's file.
        try
        {
            using (await SerializedPathGate.AcquireAsync(target.FullPath, ct).ConfigureAwait(false))
            {
                ChartExportPathValidator.ValidateExistingPathBeforeWrite(
                    target.NormalizedRoot, target.SubdirSegments, target.FullPath, target.RelativeKey);
                bool created = await AtomicFileWriter.WriteAllBytesIfNotExistsAsync(target.FullPath, sidecarBytes, ct).ConfigureAwait(false);
                if (!created)
                {
                    ChartExportPathValidator.ValidateTargetFilePath(target.FullPath, target.RelativeKey);
                    var info = new FileInfo(target.FullPath);
                    if (!info.Exists || info.Length != sidecarBytes.LongLength
                        || !string.Equals(ContentHash.OfFile(target.FullPath),
                            Convert.ToHexString(SHA256.HashData(sidecarBytes)).ToLowerInvariant(), StringComparison.Ordinal))
                    {
                        throw new IOException("Existing chart image metadata sidecar does not match its expected content.");
                    }
                }
            }

            return result with { MetadataSidecarRelativeKey = target.RelativeKey };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return result with { Reason = "Chart image was saved, but its metadata sidecar write was cancelled." };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return result with { Reason = "Chart image was saved, but its metadata sidecar could not be written." };
        }
    }

    private static ReadOnlyMemory<byte> PrepareEncodedMetadata(ChartEncodedImage image, ChartImageMetadata metadata)
        => image.Format switch
        {
            ImageExportFormat.Png => PngMetadataEncoder.InjectMetadata(image.Bytes.Span, metadata),
            ImageExportFormat.Jpeg => JpegMetadataEncoder.InjectMetadata(image.Bytes.Span, metadata),
            _ => image.Bytes,
        };

    private async Task<ChartExportImageWriteResult> WriteImageCoreAsync(
        ChartExportResolvedPath resolved, ReadOnlyMemory<byte> payload, ChartImageMetadata? legacyPngMetadata,
        bool overwrite, CancellationToken ct)
    {
        // Phase 1 lock: acquire only the image target path gate (never nested with the manifest gate).
        using (await SerializedPathGate.AcquireAsync(resolved.FullPath, ct).ConfigureAwait(false))
        {
            try
            {
                ChartExportPathValidator.ValidateExistingPathBeforeWrite(
                    resolved.NormalizedRoot,
                    resolved.SubdirSegments,
                    resolved.FullPath,
                    resolved.RelativeKey);

                if (!overwrite && File.Exists(resolved.FullPath))
                {
                    return new ChartExportImageWriteResult
                    {
                        RelativeKey = resolved.RelativeKey,
                        Status = ChartExportWriteStatus.Skipped,
                        Reason = FileAlreadyExistsReason,
                        BytesWritten = 0,
                    };
                }

                EnsureValidatedDirectoryHierarchy(resolved.NormalizedRoot, resolved.SubdirSegments);

                ReadOnlyMemory<byte> finalPayload = PreparePngPayload(payload, legacyPngMetadata);

                if (overwrite)
                {
                    await AtomicFileWriter.WriteAllBytesAsync(resolved.FullPath, finalPayload, ct).ConfigureAwait(false);
                    return new ChartExportImageWriteResult
                    {
                        RelativeKey = resolved.RelativeKey,
                        Status = ChartExportWriteStatus.Succeeded,
                        BytesWritten = finalPayload.Length,
                    };
                }

                bool created = await AtomicFileWriter.WriteAllBytesIfNotExistsAsync(resolved.FullPath, finalPayload, ct).ConfigureAwait(false);
                if (!created)
                {
                    // Re-check target path after race collision to reject any concurrently planted symlink/reparse point.
                    ChartExportPathValidator.ValidateTargetFilePath(resolved.FullPath, resolved.RelativeKey);
                    return new ChartExportImageWriteResult
                    {
                        RelativeKey = resolved.RelativeKey,
                        Status = ChartExportWriteStatus.Skipped,
                        Reason = FileAlreadyExistsReason,
                        BytesWritten = 0,
                    };
                }

                return new ChartExportImageWriteResult
                {
                    RelativeKey = resolved.RelativeKey,
                    Status = ChartExportWriteStatus.Succeeded,
                    BytesWritten = finalPayload.Length,
                };
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new UnauthorizedAccessException(
                    $"Access denied while writing export image '{resolved.RelativeKey}'.",
                    ex);
            }
            catch (IOException ex)
            {
                throw WrapIoExceptionWithoutHostPath(ex, $"I/O error while writing export image '{resolved.RelativeKey}'.");
            }
        }
    }

    /// <inheritdoc />
    public async Task<ChartExportManifestWriteResult> WriteManifestAsync(
        ChartExportManifestWriteRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Entries);
        if (!Enum.IsDefined(request.Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Mode, "Unknown chart export manifest mode.");
        }

        DateTimeOffset generatedAtUtc = (request.GeneratedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        bool autoGenerateUniqueName = request.Mode == ChartExportManifestMode.Unique
            && string.IsNullOrEmpty(request.ManifestFileName);

        int maxAttempts = autoGenerateUniqueName ? MaxUniqueManifestAttempts : 1;

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            string manifestFileName = autoGenerateUniqueName
                ? BuildUniqueManifestFileName(generatedAtUtc)
                : (string.IsNullOrEmpty(request.ManifestFileName) ? DefaultManifestFileName : request.ManifestFileName);

            ChartExportResolvedPath resolved = ChartExportPathValidator.ResolveAndValidateTargetPath(
                _exportRootDir,
                request.Subdir,
                manifestFileName,
                isManifest: true);

            // Phase 2 lock: acquire only the manifest path gate (strictly non-nested with PNG gates).
            using (await SerializedPathGate.AcquireAsync(resolved.FullPath, ct).ConfigureAwait(false))
            {
                try
                {
                    ChartExportPathValidator.ValidateExistingPathBeforeWrite(
                        resolved.NormalizedRoot,
                        resolved.SubdirSegments,
                        resolved.FullPath,
                        resolved.RelativeKey);

                    EnsureValidatedDirectoryHierarchy(resolved.NormalizedRoot, resolved.SubdirSegments);

                    bool corruptManifestRebuilt = false;
                    IReadOnlyList<ChartExportManifestEntry> mergedEntries;
                    if (request.Mode == ChartExportManifestMode.Merge && File.Exists(resolved.FullPath))
                    {
                        try
                        {
                            byte[] existingBytes = await ReadFileWithSizeCapAsync(resolved.FullPath, resolved.RelativeKey, ct).ConfigureAwait(false);
                            ChartExportManifestDocument existingDoc = DeserializeManifestOrThrow(existingBytes, resolved.RelativeKey);
                            mergedEntries = MergeEntries(existingDoc.Entries, request.Entries);
                        }
                        catch (ChartExportManifestCorruptException) when (request.RebuildOnCorrupt)
                        {
                            corruptManifestRebuilt = true;
                            mergedEntries = MergeEntries(Array.Empty<ChartExportManifestEntry>(), request.Entries);
                        }
                    }
                    else
                    {
                        if (request.Mode == ChartExportManifestMode.CliSingle && request.RebuildOnCorrupt && File.Exists(resolved.FullPath))
                        {
                            try
                            {
                                byte[] existingBytes = await ReadFileWithSizeCapAsync(resolved.FullPath, resolved.RelativeKey, ct).ConfigureAwait(false);
                                _ = DeserializeManifestOrThrow(existingBytes, resolved.RelativeKey);
                            }
                            catch (ChartExportManifestCorruptException)
                            {
                                corruptManifestRebuilt = true;
                            }
                        }

                        mergedEntries = MergeEntries(Array.Empty<ChartExportManifestEntry>(), request.Entries);
                    }

                    var document = new ChartExportManifestDocument
                    {
                        SchemaVersion = 1,
                        GeneratedAtUtc = generatedAtUtc,
                        Aborted = request.Aborted,
                        AbortReason = request.AbortReason,
                        Entries = mergedEntries,
                        LastRunExceptions = request.LastRunExceptions is { Count: > 0 } exceptions ? exceptions : null,
                    };

                    byte[] manifestBytes = SerializeManifestUtf8Lf(document);
                    if (manifestBytes.Length > _maxManifestBytes)
                    {
                        throw new InvalidOperationException(
                            $"Serialized manifest '{resolved.RelativeKey}' ({manifestBytes.Length} bytes) exceeds the maximum allowed size of {_maxManifestBytes} bytes.");
                    }

                    if (request.Mode == ChartExportManifestMode.Unique)
                    {
                        bool created = await AtomicFileWriter.WriteAllBytesIfNotExistsAsync(resolved.FullPath, manifestBytes, ct).ConfigureAwait(false);
                        if (!created)
                        {
                            if (autoGenerateUniqueName)
                            {
                                continue;
                            }

                            throw new IOException($"Manifest '{resolved.RelativeKey}' already exists.");
                        }
                    }
                    else
                    {
                        await AtomicFileWriter.WriteAllBytesAsync(resolved.FullPath, manifestBytes, ct).ConfigureAwait(false);
                    }

                    return new ChartExportManifestWriteResult
                    {
                        RelativeKey = resolved.RelativeKey,
                        ManifestWritten = true,
                        EntryCount = mergedEntries.Count,
                        Aborted = request.Aborted,
                        CorruptManifestRebuilt = corruptManifestRebuilt,
                        WarningCode = corruptManifestRebuilt ? CorruptManifestRebuiltWarningCode : null,
                    };
                }
                catch (ChartExportManifestCorruptException)
                {
                    throw;
                }
                catch (UnauthorizedAccessException ex)
                {
                    throw new UnauthorizedAccessException(
                        $"Access denied while writing export manifest '{resolved.RelativeKey}'.",
                        ex);
                }
                catch (IOException ex)
                {
                    throw WrapIoExceptionWithoutHostPath(ex, $"I/O error while writing export manifest '{resolved.RelativeKey}'.");
                }
            }
        }

        throw new IOException("Failed to allocate a unique chart export manifest filename after multiple attempts.");
    }

    /// <inheritdoc />
    public async Task<ChartExportManifestWriteResult> TryWriteAbortedManifestAsync(
        ChartExportManifestWriteRequest request,
        IEnumerable<string>? tempFilesToCleanup = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Entries);

        CleanupOwnedTemporaryFiles(tempFilesToCleanup);

        ChartExportManifestWriteRequest abortedRequest = request with { Aborted = true };

        try
        {
            return await WriteManifestAsync(abortedRequest, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            string fallbackKey = BuildFallbackRelativeKey(abortedRequest);
            return new ChartExportManifestWriteResult
            {
                RelativeKey = fallbackKey,
                ManifestWritten = false,
                EntryCount = abortedRequest.Entries.Count,
                Aborted = true,
                ErrorMessage = SanitizeErrorMessage(ex),
            };
        }
    }

    private static ReadOnlyMemory<byte> PreparePngPayload(ReadOnlyMemory<byte> pngBytes, ChartImageMetadata? metadata)
    {
        if (metadata is null)
        {
            return pngBytes;
        }

        // Keep ReadOnlySpan<byte> strictly inside this synchronous helper (C# 12 async compatibility).
        return PngMetadataEncoder.InjectMetadata(pngBytes.Span, metadata);
    }

    private static string BuildUniqueManifestFileName(DateTimeOffset generatedAtUtc)
    {
        string timestamp = generatedAtUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        string shortId = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture).Substring(0, 8);
        return string.Create(CultureInfo.InvariantCulture, $"manifest_{timestamp}_{shortId}.json");
    }

    private static void EnsureValidatedDirectoryHierarchy(string normalizedRoot, IReadOnlyList<string> segments)
    {
        Directory.CreateDirectory(normalizedRoot);
        ThrowIfDirectoryReparsePoint(normalizedRoot, "Export root directory must not be a symbolic link or reparse point.");

        string current = normalizedRoot;
        for (int i = 0; i < segments.Count; i++)
        {
            current = Path.Combine(current, segments[i]);
            Directory.CreateDirectory(current);
            ThrowIfDirectoryReparsePoint(current, "Export subdirectory must not be a symbolic link or reparse point.");
        }
    }

    private static void ThrowIfDirectoryReparsePoint(string directoryPath, string message)
    {
        var dirInfo = new DirectoryInfo(directoryPath);
        if (dirInfo.LinkTarget is not null || (File.GetAttributes(directoryPath) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(message);
        }
    }

    private async Task<byte[]> ReadFileWithSizeCapAsync(string fullPath, string relativeKey, CancellationToken ct)
    {
        (byte[] bytes, bool sizeExceeded) = await TryReadFileWithSizeCapAsync(fullPath, ct).ConfigureAwait(false);
        if (sizeExceeded)
        {
            throw new ChartExportManifestCorruptException(
                $"Existing manifest '{relativeKey}' exceeds the maximum allowed size of {_maxManifestBytes} bytes.");
        }

        return bytes;
    }

    private async Task<(byte[] Bytes, bool SizeExceeded)> TryReadFileWithSizeCapAsync(string fullPath, CancellationToken ct)
    {
        await using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            4096,
            useAsync: true);

        if (stream.CanSeek && stream.Length > _maxManifestBytes)
        {
            return (Array.Empty<byte>(), true);
        }

        using var memory = new MemoryStream(stream.CanSeek ? (int)Math.Min(stream.Length, _maxManifestBytes) : 4096);
        byte[] buffer = new byte[ReadChunkSize];
        long totalRead = 0;
        int bytesRead;
        while ((bytesRead = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            totalRead += bytesRead;
            if (totalRead > _maxManifestBytes)
            {
                return (Array.Empty<byte>(), true);
            }

            memory.Write(buffer, 0, bytesRead);
        }

        return (memory.ToArray(), false);
    }

    private static ChartExportManifestDocument DeserializeManifestOrThrow(byte[] rawBytes, string relativeKey)
    {
        ReadOnlySpan<byte> payload = StripUtf8Bom(rawBytes);
        if (payload.IsEmpty)
        {
            throw new ChartExportManifestCorruptException($"Existing manifest '{relativeKey}' is empty.");
        }

        ChartExportManifestDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ChartExportManifestDocument>(payload, ManifestJsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new ChartExportManifestCorruptException($"Existing manifest '{relativeKey}' contains invalid JSON.", ex);
        }

        if (document is null || document.Entries is null)
        {
            throw new ChartExportManifestCorruptException($"Existing manifest '{relativeKey}' is missing required entries.");
        }

        if (document.SchemaVersion != 1)
        {
            throw new ChartExportManifestCorruptException(
                $"Existing manifest '{relativeKey}' has unsupported schemaVersion '{document.SchemaVersion}'.");
        }

        for (int i = 0; i < document.Entries.Count; i++)
        {
            ChartExportManifestEntry? entry = document.Entries[i];
            if (entry is null
                || !ChartExportPathValidator.TryValidateRelativeKey(entry.RelativeKey)
                || string.IsNullOrWhiteSpace(entry.Symbol)
                || string.IsNullOrWhiteSpace(entry.Status))
            {
                throw new ChartExportManifestCorruptException(
                    $"Existing manifest '{relativeKey}' contains a null or invalid entry at index {i}.");
            }
        }

        return document;
    }

    private static ReadOnlySpan<byte> StripUtf8Bom(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return bytes.Slice(3);
        }

        return bytes;
    }

    private static IReadOnlyList<ChartExportManifestEntry> MergeEntries(
        IReadOnlyList<ChartExportManifestEntry> existingEntries,
        IReadOnlyList<ChartExportManifestEntry> incomingEntries)
    {
        int initialCapacity = Math.Max(existingEntries.Count, incomingEntries.Count);
        var merged = new Dictionary<string, ChartExportManifestEntry>(initialCapacity, StringComparer.Ordinal);

        for (int i = 0; i < existingEntries.Count; i++)
        {
            ChartExportManifestEntry entry = existingEntries[i];
            if (entry is null || string.IsNullOrWhiteSpace(entry.RelativeKey))
            {
                continue;
            }

            merged[entry.RelativeKey] = entry;
        }

        for (int i = 0; i < incomingEntries.Count; i++)
        {
            ChartExportManifestEntry incoming = incomingEntries[i];
            if (incoming is null)
            {
                throw new ArgumentException("Manifest entries must not contain null elements.", nameof(incomingEntries));
            }

            if (!ChartExportPathValidator.TryValidateRelativeKey(incoming.RelativeKey))
            {
                throw new ArgumentException("Manifest entry relativeKey is invalid.", nameof(incomingEntries));
            }

            if (string.IsNullOrWhiteSpace(incoming.Status))
            {
                throw new ArgumentException("Manifest entry status must not be empty.", nameof(incomingEntries));
            }

            if (merged.TryGetValue(incoming.RelativeKey, out ChartExportManifestEntry? existing)
                && IsStatus(incoming.Status, StatusSkipped)
                && IsStatus(existing.Status, StatusSucceeded))
            {
                // Preserve existing succeeded record when a subsequent run skipped the file.
                continue;
            }

            merged[incoming.RelativeKey] = incoming;
        }

        var ordered = new List<ChartExportManifestEntry>(merged.Values);
        ordered.Sort((a, b) => string.CompareOrdinal(a.RelativeKey, b.RelativeKey));
        return ordered;
    }

    private static bool IsStatus(string? status, string expected)
        => string.Equals(status, expected, StringComparison.OrdinalIgnoreCase);

    private static byte[] SerializeManifestUtf8Lf(ChartExportManifestDocument document)
    {
        byte[] rawUtf8 = JsonSerializer.SerializeToUtf8Bytes(document, ManifestJsonOptions);

        // Single-pass strip of CR (0x0D) and append trailing LF (0x0A) without UTF-16 LOH allocations.
        int crCount = 0;
        for (int i = 0; i < rawUtf8.Length; i++)
        {
            if (rawUtf8[i] == (byte)'\r')
            {
                crCount++;
            }
        }

        bool needsTrailingLf = rawUtf8.Length == 0 || rawUtf8[^1] != (byte)'\n';
        byte[] output = new byte[rawUtf8.Length - crCount + (needsTrailingLf ? 1 : 0)];
        int dst = 0;
        for (int i = 0; i < rawUtf8.Length; i++)
        {
            byte b = rawUtf8[i];
            if (b != (byte)'\r')
            {
                output[dst++] = b;
            }
        }

        if (needsTrailingLf)
        {
            output[dst] = (byte)'\n';
        }

        return output;
    }

    private void CleanupOwnedTemporaryFiles(IEnumerable<string>? tempFilesToCleanup)
    {
        if (tempFilesToCleanup is null)
        {
            return;
        }

        foreach (string? candidate in tempFilesToCleanup)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !Path.IsPathFullyQualified(candidate))
            {
                continue;
            }

            try
            {
                string fullPath = Path.GetFullPath(candidate);
                string fileName = Path.GetFileName(fullPath);
                if (!fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                    || !AttestedFileNames.IsPlain(fileName))
                {
                    continue;
                }

                if (!ChartExportPathValidator.IsStrictlyContainedInRoot(_exportRootDir, fullPath))
                {
                    continue;
                }

                string? parentDir = Path.GetDirectoryName(fullPath);
                if (string.IsNullOrEmpty(parentDir))
                {
                    continue;
                }

                // Validate _exportRootDir and every intermediate directory down to parentDir before deleting.
                ChartExportPathValidator.ValidateDirectoryChainToPathNoReparsePoint(_exportRootDir, parentDir);

                var fileInfo = new FileInfo(fullPath);
                if (fileInfo.LinkTarget is not null)
                {
                    continue;
                }

                FileAttributes attributes = File.GetAttributes(fullPath);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
                {
                    continue;
                }

                File.Delete(fullPath);
            }
            catch (Exception ex) when (ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or PathTooLongException
                or InvalidOperationException)
            {
                // Best-effort cleanup only; never leak exceptions from abort cleanup.
            }
        }
    }

    private static string BuildFallbackRelativeKey(ChartExportManifestWriteRequest request)
    {
        string fileName = !string.IsNullOrWhiteSpace(request.ManifestFileName)
            && ChartExportPathValidator.TryValidateManifestFileName(request.ManifestFileName, out _)
            ? request.ManifestFileName
            : DefaultManifestFileName;

        return ChartExportPathValidator.TryValidateSubdir(request.Subdir, out string[] segments, out _)
            ? ChartExportPathValidator.BuildRelativeKey(segments, fileName)
            : fileName;
    }

    private IOException WrapIoExceptionWithoutHostPath(IOException ex, string fallbackMessage)
    {
        if (!ContainsPotentialHostPath(ex.Message))
        {
            return ex;
        }

        return new IOException(fallbackMessage, ex);
    }

    private string SanitizeErrorMessage(Exception ex)
    {
        return ex switch
        {
            ChartExportManifestCorruptException corrupt => ContainsPotentialHostPath(corrupt.Message)
                ? "Existing chart export manifest is corrupt."
                : corrupt.Message,
            UnauthorizedAccessException => "Access denied while writing the chart export manifest.",
            IOException => "I/O error occurred while writing the chart export manifest.",
            InvalidOperationException invalidOp => ContainsPotentialHostPath(invalidOp.Message)
                ? "Export path validation failed while writing the chart export manifest."
                : invalidOp.Message,
            ArgumentException argEx => ContainsPotentialHostPath(argEx.Message)
                ? "Invalid chart export manifest argument."
                : argEx.Message,
            _ => "Unexpected error occurred while writing the chart export manifest.",
        };
    }

    private bool ContainsPotentialHostPath(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return false;
        }

        if (message.Contains(_exportRootDir, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (message.Contains(":\\", StringComparison.Ordinal)
            || message.Contains(":/", StringComparison.Ordinal)
            || message.Contains("\\\\", StringComparison.Ordinal))
        {
            return true;
        }

        // Detect POSIX absolute paths embedded in OS I/O error messages (e.g., "Could not find file '/tmp/...'").
        if (message.Contains("'/", StringComparison.Ordinal)
            || message.Contains("\"/", StringComparison.Ordinal)
            || message.StartsWith("/", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }
}
