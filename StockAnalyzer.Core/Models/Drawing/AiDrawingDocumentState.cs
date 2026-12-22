using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Models.Drawing;

/// <summary>
/// Server-derived channel ownership for drawing records.
/// AI channels can never impersonate <see cref="User"/> or mutate <see cref="User"/> records.
/// </summary>
public enum DrawingOwnerKind
{
    User = 0,
    Ai = 1,
}

/// <summary>
/// Review/adoption state of an AI-proposed drawing object.
/// </summary>
public enum AiDrawingAdoptionStatus
{
    Pending = 0,
    Adopted = 1,
    Rejected = 2,
}

/// <summary>
/// Bounded resource limits for AI-owned drawing persistence and audit logs.
/// </summary>
public static class AiDrawingLimits
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxFileBytes = 1_048_576;
    public const int MaxOperationsPerCall = 32;
    public const int MaxObjectsPerContext = 200;
    public const int MaxControlPointsPerObject = 256;
    public const int MaxTextLength = 2_000;
    public const int MaxCreatedByLength = 128;
    public const int MaxReasonLength = 1_000;
    public const int MaxReferences = 16;
    public const int MaxReferenceLength = 256;
    public const int DefaultMaxAuditEntriesPerDocument = 500;
    public const int DefaultMaxAuditAgeDays = 90;
    public const int LockTimeoutMs = 5_000;
}

/// <summary>
/// Configuration settings bound from <c>AiIntegration:DrawingsWrite</c>.
/// </summary>
public sealed record AiDrawingWriteSettings(
    int MaxAuditEntriesPerDocument = AiDrawingLimits.DefaultMaxAuditEntriesPerDocument,
    int MaxAuditAgeDays = AiDrawingLimits.DefaultMaxAuditAgeDays,
    int MaxObjectsPerContext = AiDrawingLimits.MaxObjectsPerContext)
{
    public const string SectionName = "AiIntegration:DrawingsWrite";
}

/// <summary>
/// Provenance and causal As-Of metadata attached to an AI-owned drawing.
/// </summary>
public sealed record AiEvidenceMetadata(
    string CreatedBy,
    string Reason,
    IReadOnlyList<string> References,
    DateOnly? AsOfDate,
    bool IsRetrospective,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

/// <summary>
/// Immutable lineage metadata attached when a GUI user explicitly adopts an AI drawing into the user layer.
/// </summary>
public sealed record AdoptionLineage(
    Guid SourceAiObjectId,
    long SourceAiRevision,
    DateTime AdoptedAtUtc,
    Guid AdoptedUserObjectId);

/// <summary>
/// Persistent record of one AI-owned drawing proposal inside <see cref="AiDrawingDocumentState"/>.
/// </summary>
public sealed record AiDrawingRecord
{
    [JsonPropertyName("objectId")]
    public Guid ObjectId { get; }

    [JsonPropertyName("owner")]
    public DrawingOwnerKind Owner { get; }

    [JsonPropertyName("typeName")]
    public string TypeName { get; }

    [JsonPropertyName("panel")]
    public PanelKey Panel { get; }

    [JsonPropertyName("coordinateKind")]
    public DrawingCoordinateKind CoordinateKind { get; }

    [JsonPropertyName("points")]
    public IReadOnlyList<DrawingStoredPoint> Points { get; }

    [JsonPropertyName("styleAndParameters")]
    public IReadOnlyDictionary<string, object?> StyleAndParameters { get; }

    [JsonPropertyName("evidence")]
    public AiEvidenceMetadata Evidence { get; }

    [JsonPropertyName("adoptionStatus")]
    public AiDrawingAdoptionStatus AdoptionStatus { get; }

    [JsonPropertyName("adoptedUserObjectId")]
    public Guid? AdoptedUserObjectId { get; }

    [JsonPropertyName("decisionAtUtc")]
    public DateTime? DecisionAtUtc { get; }

    [JsonConstructor]
    public AiDrawingRecord(
        Guid objectId,
        DrawingOwnerKind owner,
        string typeName,
        PanelKey panel,
        DrawingCoordinateKind coordinateKind,
        IReadOnlyList<DrawingStoredPoint>? points,
        IReadOnlyDictionary<string, object?>? styleAndParameters,
        AiEvidenceMetadata evidence,
        AiDrawingAdoptionStatus adoptionStatus = AiDrawingAdoptionStatus.Pending,
        Guid? adoptedUserObjectId = null,
        DateTime? decisionAtUtc = null)
    {
        ObjectId = objectId;
        Owner = owner;
        TypeName = typeName ?? throw new ArgumentNullException(nameof(typeName));
        Panel = panel;
        CoordinateKind = coordinateKind;
        Points = points is not null ? Array.AsReadOnly(points.ToArray()) : Array.Empty<DrawingStoredPoint>();
        StyleAndParameters = styleAndParameters is not null
            ? new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?>(styleAndParameters, StringComparer.OrdinalIgnoreCase))
            : new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?>());
        Evidence = evidence ?? throw new ArgumentNullException(nameof(evidence));
        AdoptionStatus = adoptionStatus;
        AdoptedUserObjectId = adoptedUserObjectId;
        DecisionAtUtc = decisionAtUtc;
    }

    public DrawingObjectRecord ToDrawingObjectRecord()
        => new(ObjectId, TypeName, Panel, CoordinateKind, Points, StyleAndParameters);
}

/// <summary>
/// Context partition inside <see cref="AiDrawingDocumentState"/>.
/// </summary>
public sealed record AiDrawingContextState(
    string ContextName,
    IReadOnlyList<AiDrawingRecord> Objects);

/// <summary>
/// Root document persisted under <c>Data/Drawings/AI/{ticker}.{timeframe}.ai.json</c>.
/// Completely isolated from user drawing documents.
/// </summary>
public sealed record AiDrawingDocumentState(
    int Version,
    DrawingDocumentKey Key,
    long Revision,
    IReadOnlyList<AiDrawingContextState> Contexts);

/// <summary>
/// Immutable append-only audit event written alongside AI drawing mutations.
/// </summary>
public sealed record AiDrawingAuditEntry(
    long Sequence,
    DateTime TimestampUtc,
    string Operation,
    string ActorChannel,
    string CreatedBy,
    Guid? ObjectId,
    long BeforeRevision,
    long AfterRevision,
    bool IsRetrospective,
    string Reason);

public enum AiDrawingOperationKind
{
    Create = 0,
    Update = 1,
    Delete = 2,
}

public sealed record AiDrawingWriteOperation(
    AiDrawingOperationKind Kind,
    Guid ObjectId,
    string? TypeName = null,
    PanelKey? Panel = null,
    DrawingCoordinateKind? CoordinateKind = null,
    IReadOnlyList<DrawingStoredPoint>? Points = null,
    IReadOnlyDictionary<string, object?>? StyleAndParameters = null,
    AiEvidenceMetadata? Evidence = null,
    DrawingOwnerKind? RequestedOwner = null);

public enum AiDrawingWriteStatus
{
    Succeeded = 0,
    Conflict = 1,
    NotFound = 2,
    PermissionDenied = 3,
    InvalidArgument = 4,
    Busy = 5,
    Unavailable = 6,
    LimitExceeded = 7,
    AlreadyDecided = 8,
}

public sealed record AiDrawingWriteResult(
    AiDrawingWriteStatus Status,
    long CurrentRevision,
    IReadOnlyList<Guid> AffectedObjectIds,
    bool IsRetrospective,
    string? ErrorCode = null,
    string? Message = null,
    IReadOnlyList<string>? Warnings = null);
