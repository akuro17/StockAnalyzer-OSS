using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Export;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Manifest write strategy for chart image exports.
/// </summary>
public enum ChartExportManifestMode
{
    /// <summary>Writes a collision-safe unique manifest file (<c>manifest_&lt;timestamp&gt;_&lt;id&gt;.json</c>).</summary>
    Unique = 0,

    /// <summary>Merges entries into an existing manifest keyed by <c>relativeKey</c>, failing fast on corrupt JSON unless <c>RebuildOnCorrupt</c> is enabled.</summary>
    Merge = 1,

    /// <summary>Writes directly to <c>manifest.json</c> for single-run CLI exports.</summary>
    CliSingle = 2,
}

/// <summary>
/// Outcome status of a single chart image write operation.
/// </summary>
public enum ChartExportWriteStatus
{
    Succeeded = 0,
    Skipped = 1,
    Failed = 2,
}

/// <summary>
/// Outcome status of reading an existing export manifest snapshot in Phase 0.
/// </summary>
public enum ChartExportManifestReadStatus
{
    Found = 0,
    NotFound = 1,
    Corrupt = 2,
    SizeLimitExceeded = 3,
}

/// <summary>
/// Raised when an existing export manifest cannot be parsed or violates the manifest schema during a merge.
/// </summary>
public sealed class ChartExportManifestCorruptException : IOException
{
    public const string DefaultErrorCode = "DATA_UNAVAILABLE";

    public string ErrorCode => DefaultErrorCode;

    public ChartExportManifestCorruptException(string message)
        : base(message)
    {
    }

    public ChartExportManifestCorruptException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Request payload for writing a single chart PNG image through <see cref="IChartExportWriteGateway"/>.
/// </summary>
public sealed record ChartExportImageWriteRequest
{
    public required string FileName { get; init; }
    public string? Subdir { get; init; }
    public required ReadOnlyMemory<byte> PngBytes { get; init; }
    public ChartImageMetadata? Metadata { get; init; }
    public bool Overwrite { get; init; }
}

/// <summary>
/// Result of a single chart PNG image write operation. Contains only root-relative keys (never host absolute paths).
/// </summary>
public sealed record ChartExportImageWriteResult
{
    public required string RelativeKey { get; init; }
    public required ChartExportWriteStatus Status { get; init; }
    public string? Reason { get; init; }
    public long BytesWritten { get; init; }
    public string? MetadataSidecarRelativeKey { get; init; }
}

/// <summary>
/// Result of verifying an existing exported image file in Phase 1 under its per-path lock.
/// </summary>
public sealed record ChartExportImageVerificationResult(
    string RelativeKey,
    bool IsValidNonEmptyFile,
    long FileSizeBytes);

/// <summary>
/// Result of reading a manifest snapshot in Phase 0 under the manifest path lock.
/// </summary>
public sealed record ChartExportManifestSnapshot
{
    public required string RelativeKey { get; init; }
    public required ChartExportManifestReadStatus Status { get; init; }
    public ChartExportManifestDocument? Document { get; init; }
    public string? ErrorMessage { get; init; }

    public bool Exists => Status == ChartExportManifestReadStatus.Found;
}

/// <summary>
/// Single exported chart entry persisted inside an export manifest.
/// </summary>
public sealed record ChartExportManifestEntry
{
    public required string RelativeKey { get; init; }
    public required string Symbol { get; init; }
    public required string Status { get; init; }
    public string? Reason { get; init; }
    public string? Timeframe { get; init; }
    public string? Style { get; init; }
    public string? StyleHash { get; init; }
    public string? DataAsOf { get; init; }
    public long BytesWritten { get; init; }
    public DateTimeOffset? UpdatedAtUtc { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MetadataSidecarRelativeKey { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceDailyAsOf { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FirstBarDate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastBarDate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BarCountDrawn { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RequestedBarCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NormalizationMode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BaseDate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? BaseClose { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? LastClose { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IndicatorId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Warnings { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChartPriceAdjustmentEvidence? PriceAdjustment { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChartDerivedFromEvidence? DerivedFrom { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChartRenderConditionsEvidence? RenderConditions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MissingReason { get; init; }
}

/// <summary>One terminal exception or outstanding image, identified in the validated run's plan order.</summary>
public sealed record ChartExportExceptionTarget(
    string RelativeKey, string Symbol, string TimeFrame,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? IndicatorId,
    int TargetOrdinal, int UnitIndex, string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ReasonCode)
{
    public const string Unprocessed = "unprocessed";
}

/// <summary>
/// Serialized JSON manifest document describing exported chart images.
/// </summary>
public sealed record ChartExportManifestDocument
{
    public int SchemaVersion { get; init; } = 1;
    public DateTimeOffset GeneratedAtUtc { get; init; }
    public bool Aborted { get; init; }
    public string? AbortReason { get; init; }
    public IReadOnlyList<ChartExportManifestEntry> Entries { get; init; } = Array.Empty<ChartExportManifestEntry>();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ChartExportExceptionTarget>? LastRunExceptions { get; init; }
}

/// <summary>
/// Request payload for writing or merging a chart export manifest.
/// </summary>
public sealed record ChartExportManifestWriteRequest
{
    public string? Subdir { get; init; }
    public required ChartExportManifestMode Mode { get; init; }
    public string? ManifestFileName { get; init; }
    public required IReadOnlyList<ChartExportManifestEntry> Entries { get; init; }
    public IReadOnlyList<ChartExportExceptionTarget>? LastRunExceptions { get; init; }
    public bool Aborted { get; init; }
    public string? AbortReason { get; init; }
    public DateTimeOffset? GeneratedAtUtc { get; init; }
    public bool RebuildOnCorrupt { get; init; }
}

/// <summary>
/// Result of writing or merging a chart export manifest.
/// </summary>
public sealed record ChartExportManifestWriteResult
{
    public required string RelativeKey { get; init; }
    public required bool ManifestWritten { get; init; }
    public required int EntryCount { get; init; }
    public required bool Aborted { get; init; }
    public string? ErrorMessage { get; init; }
    public bool CorruptManifestRebuilt { get; init; }
    public string? WarningCode { get; init; }
}

/// <summary>
/// Atomic, path-validated filesystem write gateway for exported chart PNG images and manifests.
/// </summary>
public interface IChartExportWriteGateway
{
    /// <summary>
    /// Normalized root directory under which all chart exports and manifests are strictly contained.
    /// </summary>
    string ExportRootDirectory { get; }

    /// <summary>
    /// Validates the target PNG path (including symlink/reparse-point and directory checks) and returns
    /// whether the target image already exists so callers can skip rendering when <c>overwrite</c> is false.
    /// </summary>
    bool TryPrecheckExistingImage(string? subdir, string fileName, out string relativeKey);

    bool TryPrecheckExistingImage(string? subdir, string fileName, ImageExportFormat format, out string relativeKey)
        => throw new NotSupportedException("This chart export gateway does not support explicitly formatted images.");

    Task<ChartExportImageVerificationResult> VerifyExistingImageAsync(
        string? subdir, string fileName, ImageExportFormat format, CancellationToken ct = default)
        => throw new NotSupportedException("This chart export gateway does not support explicitly formatted images.");

    /// <summary>
    /// Phase 0: Reads and validates an existing export manifest snapshot under a standalone manifest lock
    /// (immediately released before any Phase 1 image locks are acquired).
    /// </summary>
    Task<ChartExportManifestSnapshot> ReadManifestSnapshotAsync(
        string? subdir,
        string? manifestFileName = null,
        CancellationToken ct = default)
    {
        string effectiveFileName = string.IsNullOrWhiteSpace(manifestFileName)
            ? FileChartExportWriteGateway.DefaultManifestFileName
            : manifestFileName;
        string relativeKey = ChartExportPathValidator.TryValidateSubdir(subdir, out string[] segments, out _)
            ? ChartExportPathValidator.BuildRelativeKey(segments, effectiveFileName)
            : effectiveFileName;

        return Task.FromResult(new ChartExportManifestSnapshot
        {
            RelativeKey = relativeKey,
            Status = ChartExportManifestReadStatus.NotFound,
        });
    }

    /// <summary>
    /// Phase 1 helper: Verifies under a standalone PNG path lock that an existing target image
    /// is present, is not a reparse point or directory, and has a positive byte length.
    /// </summary>
    Task<ChartExportImageVerificationResult> VerifyExistingImageAsync(
        string? subdir,
        string fileName,
        CancellationToken ct = default)
    {
        bool exists = TryPrecheckExistingImage(subdir, fileName, out string relativeKey);
        return Task.FromResult(new ChartExportImageVerificationResult(
            relativeKey,
            IsValidNonEmptyFile: exists,
            FileSizeBytes: exists ? 1L : 0L));
    }

    /// <summary>
    /// Phase 1: Validates the target path, optionally injects PNG <c>iTXt</c> metadata, and atomically writes the PNG.
    /// </summary>
    Task<ChartExportImageWriteResult> WriteImageAsync(ChartExportImageWriteRequest request, CancellationToken ct = default);

    /// <summary>
    /// Writes a format-validated payload with an extension for that format. Older gateway implementations
    /// fail explicitly instead of sending non-PNG bytes through the legacy PNG write path.
    /// </summary>
    Task<ChartExportImageWriteResult> WriteEncodedImageAsync(
        string? subdir, string fileName, ChartEncodedImage image, bool overwrite, CancellationToken ct = default)
        => throw new NotSupportedException("This chart export gateway does not support explicitly formatted images.");

    /// <summary>
    /// Writes verified image bytes with their feature-owned metadata. The caller holds the estimated
    /// metadata and image allocations until the write and any requested sidecar have completed.
    /// </summary>
    Task<ChartExportImageWriteResult> WriteEncodedImageWithMetadataAsync(
        string? subdir, string fileName, ChartEncodedImage image, ChartImageMetadata metadata,
        bool writeSidecar, bool overwrite, long maxEncodedBytes, CancellationToken ct = default)
        => throw new NotSupportedException("This chart export gateway does not support formatted image metadata.");

    /// <summary>
    /// Phase 2: Validates the manifest path and atomically writes or merges the export manifest JSON.
    /// </summary>
    Task<ChartExportManifestWriteResult> WriteManifestAsync(ChartExportManifestWriteRequest request, CancellationToken ct = default);

    /// <summary>
    /// Best-effort fail-fast abort handler: removes only caller-owned temporary <c>.tmp</c> files inside
    /// the export root and attempts to persist an <c>aborted: true</c> manifest without throwing I/O errors.
    /// </summary>
    Task<ChartExportManifestWriteResult> TryWriteAbortedManifestAsync(
        ChartExportManifestWriteRequest request,
        IEnumerable<string>? tempFilesToCleanup = null,
        CancellationToken ct = default);
}
