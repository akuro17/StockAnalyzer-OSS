using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Notes;

public enum NoteBulkMode
{
    Atomic,
    BestEffort,
}

public enum NoteBulkItemStatus
{
    Created,
    Updated,
    Unchanged,
    RolledBack,
    Conflict,
    Forbidden,
    Failed,
}

public enum NoteBulkDecisionKind
{
    Created,
    Updated,
    Unchanged,
    Conflict,
    Forbidden,
    InvalidArgument,
}

/// <summary>Single source of truth for <c>sa_upsert_notes_bulk</c> wire names and reason codes.</summary>
public static class NoteBulkWire
{
    public const string ModeAtomic = "atomic";
    public const string ModeBestEffort = "bestEffort";

    public static string ToWireMode(NoteBulkMode mode) => mode switch
    {
        NoteBulkMode.Atomic => ModeAtomic,
        NoteBulkMode.BestEffort => ModeBestEffort,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    public static string ToWireStatus(NoteBulkItemStatus status) => status switch
    {
        NoteBulkItemStatus.Created => "created",
        NoteBulkItemStatus.Updated => "updated",
        NoteBulkItemStatus.Unchanged => "unchanged",
        NoteBulkItemStatus.RolledBack => "rolledBack",
        NoteBulkItemStatus.Conflict => "conflict",
        NoteBulkItemStatus.Forbidden => "forbidden",
        NoteBulkItemStatus.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static class Reasons
    {
        public const string RetiredNoteId = "RetiredNoteId";
        public const string InTrash = "InTrash";
        public const string RevisionMismatch = "RevisionMismatch";
        public const string RevisionRequired = "RevisionRequired";
        public const string ImageTokenViolation = "ImageTokenViolation";
    }

    public static class ErrorCodes
    {
        public const string InvalidArgument = "INVALID_ARGUMENT";
    }
}

public sealed record NoteBulkItem(
    Guid NoteId,
    string Body,
    string? RelatedTicker,
    DateTime? CatalystDate,
    DateTime? ChartAnchorDate,
    TimeFrame? ChartTimeframe,
    IReadOnlySet<string> ClearFields,
    string? ExpectedRevision,
    string? PreValidationErrorCode = null);

public sealed record NoteBulkRequest(
    IReadOnlyList<NoteBulkItem> Items,
    NoteBulkMode Mode = NoteBulkMode.Atomic,
    bool DryRun = false,
    bool AllowOverwriteWithoutRevision = false);

public sealed record NoteBulkDecision(
    NoteBulkDecisionKind Kind,
    string? Reason = null,
    Note? MergedNote = null);

public sealed record NoteBulkItemResult(
    int Index,
    Guid NoteId,
    NoteBulkItemStatus Status,
    string? Reason = null,
    string? Revision = null,
    DateTime? UpdatedAt = null,
    string? ContentSha256 = null,
    string? ErrorCode = null);

public sealed record NoteBulkSummary(
    int Total,
    int Created,
    int Updated,
    int Unchanged,
    int RolledBack,
    int Conflict,
    int Forbidden,
    int Failed);

public sealed record NoteBulkResult(
    NoteWriteStatus ServiceStatus,
    bool DryRun,
    NoteBulkMode Mode,
    bool Committed,
    NoteBulkSummary Summary,
    IReadOnlyList<NoteBulkItemResult> Results);
