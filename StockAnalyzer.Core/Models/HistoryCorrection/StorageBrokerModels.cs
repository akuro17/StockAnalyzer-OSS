using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Models.HistoryCorrection;

/// <summary>
/// Configuration for the optional external/dedicated storage broker authority.
/// All host-specific roots, endpoints, and identities are supplied externally via configuration—never hardcoded.
/// </summary>
public sealed class StorageBrokerOptions
{
    public const string SectionName = "StorageBroker";
    public const string DefaultEndpointName = "StockAnalyzer.StorageBroker.v1";

    public const int DefaultConnectTimeoutMs = 3_000;
    public const int DefaultPreviewTimeoutMs = 30_000;
    public const int DefaultCommitTimeoutMs = 60_000;
    public const int DefaultRecoveryTimeoutMs = 120_000;
    public const int DefaultConsentChallengeTtlSeconds = 120;

    public const long DefaultStagingMaxBytes = 512L * 1024 * 1024;
    public const long DefaultJournalMaxBytes = 256L * 1024 * 1024;
    public const int DefaultJournalRetentionDays = 30;
    public const long DefaultArchiveMaxBytes = 5L * 1024 * 1024 * 1024;
    public const int DefaultArchiveRetentionDays = 365;
    public const int DefaultArchiveWarningPercent = 80;
    public const long DefaultAuditMaxBytes = 1024L * 1024 * 1024;
    public const int DefaultAuditRetentionYears = 3;

    public bool Enabled { get; set; }
    public string EndpointName { get; set; } = DefaultEndpointName;
    public string? ExpectedServiceIdentity { get; set; }
    public string? ManagedDataRoot { get; set; }
    public string? BrokerStorageRoot { get; set; }
    public string LogicalRootId { get; set; } = "default";

    public int ConnectTimeoutMs { get; set; } = DefaultConnectTimeoutMs;
    public int PreviewTimeoutMs { get; set; } = DefaultPreviewTimeoutMs;
    public int CommitTimeoutMs { get; set; } = DefaultCommitTimeoutMs;
    public int RecoveryTimeoutMs { get; set; } = DefaultRecoveryTimeoutMs;
    public int ConsentChallengeTtlSeconds { get; set; } = DefaultConsentChallengeTtlSeconds;

    public long StagingMaxBytes { get; set; } = DefaultStagingMaxBytes;
    public long JournalMaxBytes { get; set; } = DefaultJournalMaxBytes;
    public int JournalRetentionDays { get; set; } = DefaultJournalRetentionDays;
    public long ArchiveMaxBytes { get; set; } = DefaultArchiveMaxBytes;
    public int ArchiveRetentionDays { get; set; } = DefaultArchiveRetentionDays;
    public int ArchiveWarningPercent { get; set; } = DefaultArchiveWarningPercent;
    public long AuditMaxBytes { get; set; } = DefaultAuditMaxBytes;
    public int AuditRetentionYears { get; set; } = DefaultAuditRetentionYears;
}

public enum StorageAuthorityMode
{
    Unmigrated = 0,
    ManagedAvailable = 1,
    ManagedUnavailable = 2,
}

public sealed record StorageAuthorityDetection(
    StorageAuthorityMode Mode,
    bool MarkerPresent,
    string? LogicalRootId,
    string? Reason);

public sealed record StorageAuthorityMarker(
    int SchemaVersion,
    string LogicalRootId,
    bool ManagedMode,
    string? ExpectedServiceIdentity,
    DateTimeOffset CreatedUtc);

public enum StorageBrokerOperationClass
{
    ClassA_HumanConsent = 1,
    ClassB_AuthenticatedIpc = 2,
}

public enum StorageBrokerOperationKind
{
    HistoryCorrection = 1,
    RegenerateTimeFrames = 2,
    VendorSync = 3,
    VendorDelete = 4,
    UserSeriesImport = 5,
    UserSeriesDelete = 6,
    UserMetadata = 7,
    ManifestReconcile = 8,
}

public enum StorageBrokerErrorCode
{
    None = 0,
    AuthorityUnavailable = 1,
    Busy = 2,
    SourceChanged = 3,
    ValidationFailed = 4,
    ConsentRequired = 5,
    ConsentExpired = 6,
    ConsentInvalid = 7,
    ConsentIdentityMismatch = 8,
    UnauthorizedClient = 9,
    UntrustedServer = 10,
    ProtectedUserSeries = 11,
    AlreadyApplied = 12,
    RecoveryRequired = 13,
    OutcomeUnknown = 14,
    CrossVolumeRejected = 15,
    InvalidRequest = 16,
    Timeout = 17,
}

public enum StorageBrokerTransactionState
{
    Unknown = 0,
    Preflight = 1,
    Staged = 2,
    Publishing = 3,
    Verified = 4,
    Committed = 5,
    RolledBack = 6,
    RecoveryRequired = 7,
}

public sealed record StorageBrokerPatchEntry(
    DateOnly Day,
    int FieldMask,
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal? Close,
    long? Volume,
    string? Origin);

public sealed record StorageBrokerPreviewRequest(
    string LogicalRootId,
    string CanonicalSymbol,
    string SourceSha256,
    string SchemaDigest,
    long ExpectedGeneration,
    IReadOnlyList<StorageBrokerPatchEntry> Patches,
    string ClientRequestId);

public sealed record StorageBrokerPreviewResult(
    bool Success,
    StorageBrokerErrorCode ErrorCode,
    string? Message,
    string? PreviewId,
    string? PlanDigest,
    DateTimeOffset? ConsentExpiresUtc,
    long SourceGeneration,
    IReadOnlyList<string> OrderedWarnings,
    int InsertedCount,
    int UpdatedCount,
    int UnchangedCount);

public sealed record StorageBrokerConsentSummary(
    bool Success,
    StorageBrokerErrorCode ErrorCode,
    string? Message,
    string? PreviewId,
    string? PlanDigest,
    string? CanonicalSymbol,
    string? LogicalRootId,
    DateTimeOffset? ConsentExpiresUtc,
    IReadOnlyList<string> OrderedWarnings,
    int InsertedCount,
    int UpdatedCount);

public sealed record StorageBrokerCommitRequest(
    string PreviewId,
    string PlanDigest,
    string TransactionId,
    string? ClientSessionId = null);

public sealed record StorageBrokerClassBRequest(
    StorageBrokerOperationKind Kind,
    string LogicalRootId,
    string CanonicalSymbol,
    string TransactionId,
    string? SourceSha256 = null,
    long? ExpectedGeneration = null,
    string? StagedCandidatePath = null,
    DateTime? DeleteCutoffDate = null,
    string? MetadataJson = null);

public sealed record StorageBrokerTransactionResult(
    bool Success,
    StorageBrokerErrorCode ErrorCode,
    string? Message,
    string TransactionId,
    StorageBrokerTransactionState State,
    long ResultingGeneration,
    string? ResultingD1Sha256,
    bool AlreadyApplied);

public sealed record StorageBrokerSnapshotInfo(
    bool Success,
    StorageBrokerErrorCode ErrorCode,
    long Generation,
    string? LogicalRootId,
    bool IsRecoveryRequired,
    long ArchiveBytes,
    bool ArchiveWarningReached,
    IReadOnlyList<string> RecoveryRequiredTransactionIds);

public sealed record UserSeriesBrokerPayload(
    bool ProvisionalDates,
    StockAnalyzer.Core.Models.UserSeries.UserSeriesMetadataInput? Metadata);

internal sealed record StorageBrokerWireEnvelope(
    string Action,
    string? PayloadJson);
