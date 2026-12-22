using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.ChartSpec;

namespace StockAnalyzer.Core.Services.Drawing;

/// <summary>
/// Thread-safe, cross-process-locked persistence service for isolated AI-owned drawings and append-only audit trails.
/// Enforces channel-derived ownership, expected-revision CAS, All-Or-Nothing batch validation, and atomic swaps.
/// </summary>
public sealed class AiDrawingWriteService : IAiDrawingWriteService, IDisposable
{
    private static readonly decimal MaxCoordinatePriceMagnitude = 1_000_000_000_000_000m; // 1e15

    private readonly string _aiDrawingsDirectory;
    private readonly AiDrawingWriteSettings _settings;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _inProcessLocks = new(StringComparer.OrdinalIgnoreCase);
    private int _disposed;

    internal Func<DateTime> UtcNowProvider { get; init; } = static () => DateTime.UtcNow;
    internal int LockTimeoutMs { get; init; } = AiDrawingLimits.LockTimeoutMs;
    internal Action? BeforeAtomicSwap { get; init; }

    public AiDrawingWriteService(string? aiDrawingsDirectory = null, AiDrawingWriteSettings? settings = null)
    {
        _aiDrawingsDirectory = string.IsNullOrWhiteSpace(aiDrawingsDirectory)
            ? PathDiscovery.ResolveDataPathWithoutCreating(null, AiDrawingFileNames.FolderName)
            : aiDrawingsDirectory;
        _settings = settings ?? new AiDrawingWriteSettings();
        _jsonOptions = DrawingDocumentJsonOptions.Create();
        _jsonOptions.WriteIndented = true;
    }

    public static AiDrawingWriteService ForApplicationData(AiDrawingWriteSettings? settings = null)
        => new(PathDiscovery.ResolveDataPathWithoutCreating(null, AiDrawingFileNames.FolderName), settings);

    public async Task<AiDrawingDocumentState?> ReadDocumentAsync(
        string symbol,
        TimeFrame timeFrame,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!TryResolvePaths(symbol, timeFrame, snapshot, out DrawingDocumentKey key, out string aiPath, out _))
        {
            return null;
        }

        if (!File.Exists(aiPath))
        {
            return null;
        }

        SemaphoreSlim gate = _inProcessLocks.GetOrAdd(aiPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadAndValidateExistingAsync(aiPath, key, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AiDrawingWriteResult> ApplyBatchAsync(
        string symbol,
        TimeFrame timeFrame,
        string contextName,
        long expectedRevision,
        string actorChannel,
        IReadOnlyList<AiDrawingWriteOperation> operations,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (string.IsNullOrWhiteSpace(actorChannel))
        {
            return Failed(AiDrawingWriteStatus.PermissionDenied, 0, "PERMISSION_DENIED", "Actor channel is required.");
        }

        if (string.IsNullOrWhiteSpace(contextName) || ChartSpecValidator.ContainsUnsafeToken(contextName))
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", "Drawing context name is invalid.");
        }

        if (operations is null || operations.Count == 0)
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", "At least one operation is required.");
        }

        if (operations.Count > AiDrawingLimits.MaxOperationsPerCall)
        {
            return Failed(AiDrawingWriteStatus.LimitExceeded, 0, "LIMIT_EXCEEDED", $"Operation count {operations.Count} exceeds limit {AiDrawingLimits.MaxOperationsPerCall}.");
        }

        if (!TryResolvePaths(symbol, timeFrame, snapshot, out DrawingDocumentKey key, out string aiPath, out string auditPath))
        {
            return Failed(AiDrawingWriteStatus.PermissionDenied, 0, "INVALID_SYMBOL", "Symbol or timeframe is invalid or synthetic expressions are not permitted.");
        }

        if (expectedRevision < 0)
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", "expectedRevision must be >= 0.");
        }

        // Pre-validate every operation before acquiring disk locks (All-Or-Nothing)
        for (int i = 0; i < operations.Count; i++)
        {
            AiDrawingWriteResult? validationError = ValidateOperationInput(operations[i], i);
            if (validationError is not null)
            {
                return validationError;
            }
        }

        SemaphoreSlim gate = _inProcessLocks.GetOrAdd(aiPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using FileStream? lockStream = await TryAcquireCrossProcessLockAsync(aiPath + ".lock", cancellationToken).ConfigureAwait(false);
            if (lockStream is null)
            {
                return Failed(AiDrawingWriteStatus.Busy, 0, "SERVER_BUSY", "AI drawing document is locked by another process.");
            }

            AiDrawingDocumentState currentDoc;
            try
            {
                currentDoc = await ReadAndValidateExistingAsync(aiPath, key, cancellationToken).ConfigureAwait(false)
                    ?? new AiDrawingDocumentState(AiDrawingLimits.CurrentSchemaVersion, key, 0, Array.Empty<AiDrawingContextState>());
            }
            catch (DataUnavailableException ex)
            {
                return Failed(AiDrawingWriteStatus.Unavailable, 0, "DATA_UNAVAILABLE", ex.Message);
            }

            if (currentDoc.Revision != expectedRevision)
            {
                return Failed(
                    AiDrawingWriteStatus.Conflict,
                    currentDoc.Revision,
                    "REVISION_CONFLICT",
                    $"Stale revision: expected {expectedRevision}, current {currentDoc.Revision}.");
            }

            return await ExecuteMutationUnderLockAsync(
                currentDoc,
                contextName,
                actorChannel,
                operations,
                aiPath,
                auditPath,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AiDrawingWriteResult> RecordUserDecisionAsync(
        string symbol,
        TimeFrame timeFrame,
        string contextName,
        Guid aiObjectId,
        AiDrawingAdoptionStatus decision,
        Guid? adoptedUserObjectId = null,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (decision == AiDrawingAdoptionStatus.Pending)
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", "Decision must be Adopted or Rejected.");
        }

        if (decision == AiDrawingAdoptionStatus.Adopted && (!adoptedUserObjectId.HasValue || adoptedUserObjectId.Value == Guid.Empty))
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", "Adopted decision requires a non-empty adoptedUserObjectId.");
        }

        if (!TryResolvePaths(symbol, timeFrame, snapshot, out DrawingDocumentKey key, out string aiPath, out string auditPath))
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_SYMBOL", "Invalid symbol or timeframe.");
        }

        SemaphoreSlim gate = _inProcessLocks.GetOrAdd(aiPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using FileStream? lockStream = await TryAcquireCrossProcessLockAsync(aiPath + ".lock", cancellationToken).ConfigureAwait(false);
            if (lockStream is null)
            {
                return Failed(AiDrawingWriteStatus.Busy, 0, "SERVER_BUSY", "AI drawing document is locked by another process.");
            }

            AiDrawingDocumentState? existing;
            try
            {
                existing = await ReadAndValidateExistingAsync(aiPath, key, cancellationToken).ConfigureAwait(false);
            }
            catch (DataUnavailableException ex)
            {
                return Failed(AiDrawingWriteStatus.Unavailable, 0, "DATA_UNAVAILABLE", ex.Message);
            }

            if (existing is null)
            {
                return Failed(AiDrawingWriteStatus.NotFound, 0, "NOT_FOUND", "AI drawing document does not exist.");
            }

            DateTime nowUtc = UtcNowProvider();
            var contexts = existing.Contexts.ToList();
            int ctxIndex = contexts.FindIndex(c => string.Equals(c.ContextName, contextName, StringComparison.Ordinal));
            if (ctxIndex < 0)
            {
                return Failed(AiDrawingWriteStatus.NotFound, existing.Revision, "NOT_FOUND", $"Context '{contextName}' not found.");
            }

            var objects = contexts[ctxIndex].Objects.ToList();
            int objIndex = objects.FindIndex(o => o.ObjectId == aiObjectId);
            if (objIndex < 0)
            {
                return Failed(AiDrawingWriteStatus.NotFound, existing.Revision, "NOT_FOUND", $"AI object '{aiObjectId}' not found.");
            }

            AiDrawingRecord target = objects[objIndex];
            if (target.Owner != DrawingOwnerKind.Ai)
            {
                return Failed(AiDrawingWriteStatus.PermissionDenied, existing.Revision, "PERMISSION_DENIED", "Target record is not AI-owned.");
            }

            objects[objIndex] = new AiDrawingRecord(
                target.ObjectId,
                target.Owner,
                target.TypeName,
                target.Panel,
                target.CoordinateKind,
                target.Points,
                target.StyleAndParameters,
                target.Evidence,
                decision,
                decision == AiDrawingAdoptionStatus.Adopted ? adoptedUserObjectId : null,
                nowUtc);

            contexts[ctxIndex] = new AiDrawingContextState(contextName, objects);
            long nextRevision = existing.Revision + 1;
            var nextDoc = new AiDrawingDocumentState(AiDrawingLimits.CurrentSchemaVersion, key, nextRevision, contexts);

            await WriteDocumentAtomicallyAsync(aiPath, nextDoc, cancellationToken).ConfigureAwait(false);
            var audit = new AiDrawingAuditEntry(
                nextRevision,
                nowUtc,
                decision == AiDrawingAdoptionStatus.Adopted ? "Adopt" : "Reject",
                "GuiUser",
                "User",
                aiObjectId,
                existing.Revision,
                nextRevision,
                target.Evidence.IsRetrospective,
                decision == AiDrawingAdoptionStatus.Adopted ? $"Adopted as user object {adoptedUserObjectId}" : "Rejected by user");
            await AppendAuditAsync(auditPath, new[] { audit }, cancellationToken).ConfigureAwait(false);

            return new AiDrawingWriteResult(AiDrawingWriteStatus.Succeeded, nextRevision, new[] { aiObjectId }, target.Evidence.IsRetrospective);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<AiDrawingAuditEntry>> ReadAuditAsync(
        string symbol,
        TimeFrame timeFrame,
        int limit = 100,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (limit <= 0)
        {
            return Array.Empty<AiDrawingAuditEntry>();
        }

        if (!TryResolvePaths(symbol, timeFrame, snapshot, out _, out string aiPath, out string auditPath) || !File.Exists(auditPath))
        {
            return Array.Empty<AiDrawingAuditEntry>();
        }

        SemaphoreSlim gate = _inProcessLocks.GetOrAdd(aiPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string[] lines = await File.ReadAllLinesAsync(auditPath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            var entries = new List<AiDrawingAuditEntry>(Math.Min(limit, lines.Length));
            for (int i = Math.Max(0, lines.Length - limit); i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i]))
                {
                    continue;
                }

                AiDrawingAuditEntry? entry = JsonSerializer.Deserialize<AiDrawingAuditEntry>(lines[i], _jsonOptions);
                if (entry is not null)
                {
                    entries.Add(entry);
                }
            }

            return entries;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<int> PurgeAuditAsync(
        string symbol,
        TimeFrame timeFrame,
        int? keepMaxEntries = null,
        int? maxAgeDays = null,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!TryResolvePaths(symbol, timeFrame, snapshot, out _, out string aiPath, out string auditPath) || !File.Exists(auditPath))
        {
            return 0;
        }

        int effectiveMaxEntries = Math.Max(0, keepMaxEntries ?? _settings.MaxAuditEntriesPerDocument);
        int effectiveMaxDays = Math.Max(0, maxAgeDays ?? _settings.MaxAuditAgeDays);
        DateTime cutoffUtc = UtcNowProvider().AddDays(-effectiveMaxDays);

        SemaphoreSlim gate = _inProcessLocks.GetOrAdd(aiPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using FileStream? lockStream = await TryAcquireCrossProcessLockAsync(aiPath + ".lock", cancellationToken).ConfigureAwait(false);
            if (lockStream is null)
            {
                throw new IOException("Timed out acquiring AI drawing lock for audit purge.");
            }

            string[] lines = await File.ReadAllLinesAsync(auditPath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            var kept = new List<AiDrawingAuditEntry>(lines.Length);
            int totalParsed = 0;

            for (int i = 0; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i]))
                {
                    continue;
                }

                AiDrawingAuditEntry? entry = JsonSerializer.Deserialize<AiDrawingAuditEntry>(lines[i], _jsonOptions);
                if (entry is null)
                {
                    continue;
                }

                totalParsed++;
                if (effectiveMaxDays > 0 && entry.TimestampUtc < cutoffUtc)
                {
                    continue;
                }

                kept.Add(entry);
            }

            if (kept.Count > effectiveMaxEntries)
            {
                kept.RemoveRange(0, kept.Count - effectiveMaxEntries);
            }

            int removed = totalParsed - kept.Count;
            if (removed <= 0)
            {
                return 0;
            }

            var compactOptions = DrawingDocumentJsonOptions.Create();
            compactOptions.WriteIndented = false;
            var sb = new StringBuilder();
            for (int i = 0; i < kept.Count; i++)
            {
                sb.AppendLine(JsonSerializer.Serialize(kept[i], compactOptions));
            }

            string tempAudit = auditPath + ".tmp";
            await File.WriteAllTextAsync(tempAudit, sb.ToString(), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            ReplaceOrMove(tempAudit, auditPath);
            return removed;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<AiDrawingWriteResult> ExecuteMutationUnderLockAsync(
        AiDrawingDocumentState currentDoc,
        string contextName,
        string actorChannel,
        IReadOnlyList<AiDrawingWriteOperation> operations,
        string aiPath,
        string auditPath,
        CancellationToken cancellationToken)
    {
        DateTime nowUtc = UtcNowProvider();
        var contexts = currentDoc.Contexts.ToList();
        int ctxIndex = contexts.FindIndex(c => string.Equals(c.ContextName, contextName, StringComparison.Ordinal));
        List<AiDrawingRecord> objects = ctxIndex >= 0
            ? contexts[ctxIndex].Objects.ToList()
            : new List<AiDrawingRecord>();

        var affectedIds = new List<Guid>(operations.Count);
        var auditEvents = new List<AiDrawingAuditEntry>(operations.Count);
        var warnings = new List<string>();
        bool anyRetrospective = false;
        long nextRevision = currentDoc.Revision + 1;

        for (int i = 0; i < operations.Count; i++)
        {
            AiDrawingWriteOperation op = operations[i];
            int existingIdx = objects.FindIndex(o => o.ObjectId == op.ObjectId);

            switch (op.Kind)
            {
                case AiDrawingOperationKind.Create:
                    if (existingIdx >= 0)
                    {
                        return Failed(AiDrawingWriteStatus.Conflict, currentDoc.Revision, "DUPLICATE_OBJECT_ID", $"Object '{op.ObjectId}' already exists.");
                    }

                    if (objects.Count >= _settings.MaxObjectsPerContext)
                    {
                        return Failed(AiDrawingWriteStatus.LimitExceeded, currentDoc.Revision, "LIMIT_EXCEEDED", $"Context object count exceeds {_settings.MaxObjectsPerContext}.");
                    }

                    bool isRetrospectiveCreate = IsRetrospective(op.Points!, op.Evidence!.AsOfDate);
                    anyRetrospective |= isRetrospectiveCreate;
                    var createdEvidence = op.Evidence with
                    {
                        IsRetrospective = isRetrospectiveCreate,
                        CreatedAtUtc = nowUtc,
                        UpdatedAtUtc = nowUtc,
                    };
                    var createdRecord = new AiDrawingRecord(
                        op.ObjectId,
                        DrawingOwnerKind.Ai,
                        op.TypeName!,
                        op.Panel ?? PanelKey.Main,
                        op.CoordinateKind ?? DrawingCoordinateKind.UtcTime,
                        op.Points!,
                        op.StyleAndParameters,
                        createdEvidence,
                        AiDrawingAdoptionStatus.Pending);
                    objects.Add(createdRecord);
                    affectedIds.Add(op.ObjectId);
                    auditEvents.Add(new AiDrawingAuditEntry(
                        nextRevision,
                        nowUtc,
                        "Create",
                        actorChannel,
                        createdEvidence.CreatedBy,
                        op.ObjectId,
                        currentDoc.Revision,
                        nextRevision,
                        isRetrospectiveCreate,
                        createdEvidence.Reason));
                    break;

                case AiDrawingOperationKind.Update:
                    if (existingIdx < 0)
                    {
                        return Failed(AiDrawingWriteStatus.NotFound, currentDoc.Revision, "NOT_FOUND", $"Object '{op.ObjectId}' not found in context '{contextName}'.");
                    }

                    AiDrawingRecord prev = objects[existingIdx];
                    if (prev.Owner != DrawingOwnerKind.Ai)
                    {
                        return Failed(AiDrawingWriteStatus.PermissionDenied, currentDoc.Revision, "PERMISSION_DENIED", $"Object '{op.ObjectId}' is not AI-owned.");
                    }

                    if (prev.AdoptionStatus != AiDrawingAdoptionStatus.Pending)
                    {
                        return Failed(AiDrawingWriteStatus.AlreadyDecided, currentDoc.Revision, "ALREADY_DECIDED", $"Object '{op.ObjectId}' has status '{prev.AdoptionStatus}' and cannot be mutated by AI.");
                    }

                    IReadOnlyList<DrawingStoredPoint> nextPoints = op.Points ?? prev.Points;
                    AiEvidenceMetadata nextEvidence = op.Evidence is not null
                        ? op.Evidence with { CreatedAtUtc = prev.Evidence.CreatedAtUtc, UpdatedAtUtc = nowUtc }
                        : prev.Evidence with { UpdatedAtUtc = nowUtc };
                    bool isRetrospectiveUpdate = IsRetrospective(nextPoints, nextEvidence.AsOfDate);
                    anyRetrospective |= isRetrospectiveUpdate;
                    nextEvidence = nextEvidence with { IsRetrospective = isRetrospectiveUpdate };

                    objects[existingIdx] = new AiDrawingRecord(
                        prev.ObjectId,
                        DrawingOwnerKind.Ai,
                        op.TypeName ?? prev.TypeName,
                        op.Panel ?? prev.Panel,
                        op.CoordinateKind ?? prev.CoordinateKind,
                        nextPoints,
                        op.StyleAndParameters ?? prev.StyleAndParameters,
                        nextEvidence,
                        AiDrawingAdoptionStatus.Pending);
                    affectedIds.Add(op.ObjectId);
                    auditEvents.Add(new AiDrawingAuditEntry(
                        nextRevision,
                        nowUtc,
                        "Update",
                        actorChannel,
                        nextEvidence.CreatedBy,
                        op.ObjectId,
                        currentDoc.Revision,
                        nextRevision,
                        isRetrospectiveUpdate,
                        nextEvidence.Reason));
                    break;

                case AiDrawingOperationKind.Delete:
                    if (existingIdx < 0)
                    {
                        return Failed(AiDrawingWriteStatus.NotFound, currentDoc.Revision, "NOT_FOUND", $"Object '{op.ObjectId}' not found in context '{contextName}'.");
                    }

                    AiDrawingRecord target = objects[existingIdx];
                    if (target.Owner != DrawingOwnerKind.Ai)
                    {
                        return Failed(AiDrawingWriteStatus.PermissionDenied, currentDoc.Revision, "PERMISSION_DENIED", $"Object '{op.ObjectId}' is not AI-owned.");
                    }

                    if (target.AdoptionStatus != AiDrawingAdoptionStatus.Pending)
                    {
                        return Failed(AiDrawingWriteStatus.AlreadyDecided, currentDoc.Revision, "ALREADY_DECIDED", $"Object '{op.ObjectId}' has status '{target.AdoptionStatus}' and cannot be deleted by AI.");
                    }

                    objects.RemoveAt(existingIdx);
                    affectedIds.Add(op.ObjectId);
                    auditEvents.Add(new AiDrawingAuditEntry(
                        nextRevision,
                        nowUtc,
                        "Delete",
                        actorChannel,
                        op.Evidence?.CreatedBy ?? target.Evidence.CreatedBy,
                        op.ObjectId,
                        currentDoc.Revision,
                        nextRevision,
                        target.Evidence.IsRetrospective,
                        op.Evidence?.Reason ?? "Deleted by AI"));
                    break;
            }
        }

        if (anyRetrospective)
        {
            warnings.Add("One or more AI drawings contain anchor points dated after the declared asOfDate (isRetrospective = true).");
        }

        if (ctxIndex >= 0)
        {
            contexts[ctxIndex] = new AiDrawingContextState(contextName, objects);
        }
        else
        {
            contexts.Add(new AiDrawingContextState(contextName, objects));
        }

        var nextDoc = new AiDrawingDocumentState(AiDrawingLimits.CurrentSchemaVersion, currentDoc.Key, nextRevision, contexts);
        await WriteDocumentAtomicallyAsync(aiPath, nextDoc, cancellationToken).ConfigureAwait(false);
        await AppendAuditAsync(auditPath, auditEvents, cancellationToken).ConfigureAwait(false);

        return new AiDrawingWriteResult(
            AiDrawingWriteStatus.Succeeded,
            nextRevision,
            affectedIds,
            anyRetrospective,
            Warnings: warnings.Count > 0 ? warnings : null);
    }

    private AiDrawingWriteResult? ValidateOperationInput(AiDrawingWriteOperation op, int index)
    {
        if (op.RequestedOwner is { } requested && requested != DrawingOwnerKind.Ai)
        {
            return Failed(AiDrawingWriteStatus.PermissionDenied, 0, "PERMISSION_DENIED", $"operations[{index}] cannot specify owner '{requested}'; MCP writes are strictly AI-owned.");
        }

        if (op.ObjectId == Guid.Empty)
        {
            return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].objectId must be a non-empty UUID.");
        }

        if (op.Kind == AiDrawingOperationKind.Create)
        {
            if (string.IsNullOrWhiteSpace(op.TypeName) || ChartSpecValidator.ContainsUnsafeToken(op.TypeName))
            {
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].typeName is invalid.");
            }

            if (op.Points is null || op.Points.Count == 0)
            {
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].points must be non-empty.");
            }

            if (op.Evidence is null)
            {
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].evidence is required.");
            }
        }

        if (op.Points is not null)
        {
            if (op.Points.Count > AiDrawingLimits.MaxControlPointsPerObject)
            {
                return Failed(AiDrawingWriteStatus.LimitExceeded, 0, "LIMIT_EXCEEDED", $"operations[{index}].points count {op.Points.Count} exceeds {AiDrawingLimits.MaxControlPointsPerObject}.");
            }

            for (int p = 0; p < op.Points.Count; p++)
            {
                if (Math.Abs(op.Points[p].YValue) > MaxCoordinatePriceMagnitude)
                {
                    return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].points[{p}].yValue exceeds magnitude limit.");
                }
            }
        }

        if (op.StyleAndParameters is not null)
        {
            foreach ((string k, object? v) in op.StyleAndParameters)
            {
                if (string.IsNullOrWhiteSpace(k) || ChartSpecValidator.ContainsUnsafeToken(k))
                {
                    return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}] has unsafe style/parameter key.");
                }

                if (v is string text)
                {
                    if (text.Length > AiDrawingLimits.MaxTextLength || ChartSpecValidator.ContainsUnsafeToken(text))
                    {
                        return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].{k} exceeds {AiDrawingLimits.MaxTextLength} chars or contains unsafe tokens.");
                    }
                }
            }
        }

        if (op.Evidence is not null)
        {
            if (string.IsNullOrWhiteSpace(op.Evidence.CreatedBy) || op.Evidence.CreatedBy.Length > AiDrawingLimits.MaxCreatedByLength || ChartSpecValidator.ContainsUnsafeToken(op.Evidence.CreatedBy))
            {
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].evidence.createdBy is invalid.");
            }

            if (string.IsNullOrWhiteSpace(op.Evidence.Reason) || op.Evidence.Reason.Length > AiDrawingLimits.MaxReasonLength || ChartSpecValidator.ContainsUnsafeToken(op.Evidence.Reason))
            {
                return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].evidence.reason is invalid.");
            }

            if (op.Evidence.References is not null)
            {
                if (op.Evidence.References.Count > AiDrawingLimits.MaxReferences)
                {
                    return Failed(AiDrawingWriteStatus.LimitExceeded, 0, "LIMIT_EXCEEDED", $"operations[{index}].evidence.references exceeds {AiDrawingLimits.MaxReferences}.");
                }

                for (int r = 0; r < op.Evidence.References.Count; r++)
                {
                    string reference = op.Evidence.References[r];
                    if (reference.Length > AiDrawingLimits.MaxReferenceLength || ChartSpecValidator.ContainsUnsafeToken(reference))
                    {
                        return Failed(AiDrawingWriteStatus.InvalidArgument, 0, "INVALID_ARGUMENT", $"operations[{index}].evidence.references[{r}] is invalid.");
                    }
                }
            }
        }

        return null;
    }

    private static bool IsRetrospective(IReadOnlyList<DrawingStoredPoint> points, DateOnly? asOfDate)
    {
        if (asOfDate is not { } asOf)
        {
            return false;
        }

        for (int i = 0; i < points.Count; i++)
        {
            if (points[i].UtcTime is { } utc && DateOnly.FromDateTime(utc) > asOf)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<AiDrawingDocumentState?> ReadAndValidateExistingAsync(string aiPath, DrawingDocumentKey expectedKey, CancellationToken cancellationToken)
    {
        if (!File.Exists(aiPath))
        {
            return null;
        }

        string json;
        try
        {
            await using var stream = new FileStream(aiPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
            if (stream.Length > AiDrawingLimits.MaxFileBytes)
            {
                throw new DataUnavailableException($"AI drawing file exceeds limit {AiDrawingLimits.MaxFileBytes} bytes.");
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DataUnavailableException("AI drawing file is unreadable.", ex);
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            throw new DataUnavailableException("AI drawing file is empty or corrupt.");
        }

        try
        {
            AiDrawingDocumentState? parsed = JsonSerializer.Deserialize<AiDrawingDocumentState>(json, _jsonOptions);
            if (parsed is null || parsed.Version != AiDrawingLimits.CurrentSchemaVersion)
            {
                throw new DataUnavailableException($"AI drawing file has unsupported schema version {parsed?.Version}.");
            }

            if (parsed.Key != expectedKey)
            {
                throw new DataUnavailableException("AI drawing file key mismatch.");
            }

            return parsed;
        }
        catch (JsonException ex)
        {
            throw new DataUnavailableException("AI drawing file contains corrupt JSON and will not be overwritten.", ex);
        }
    }

    private async Task WriteDocumentAtomicallyAsync(string aiPath, AiDrawingDocumentState doc, CancellationToken cancellationToken)
    {
        string dir = Path.GetDirectoryName(aiPath)!;
        Directory.CreateDirectory(dir);

        string tempPath = aiPath + ".tmp";
        try
        {
            string json = JsonSerializer.Serialize(doc, _jsonOptions);
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            await using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                await writer.WriteAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
            }

            BeforeAtomicSwap?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            ReplaceOrMove(tempPath, aiPath);
        }
        catch
        {
            TryDeleteBestEffort(tempPath);
            throw;
        }
    }

    private async Task AppendAuditAsync(string auditPath, IReadOnlyList<AiDrawingAuditEntry> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return;
        }

        string dir = Path.GetDirectoryName(auditPath)!;
        Directory.CreateDirectory(dir);

        var compactOptions = DrawingDocumentJsonOptions.Create();
        compactOptions.WriteIndented = false;

        var sb = new StringBuilder();
        for (int i = 0; i < entries.Count; i++)
        {
            sb.AppendLine(JsonSerializer.Serialize(entries[i], compactOptions));
        }

        await File.AppendAllTextAsync(auditPath, sb.ToString(), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
    }

    private static void ReplaceOrMove(string tempPath, string destPath)
    {
        if (File.Exists(destPath))
        {
            try
            {
                File.Replace(tempPath, destPath, null);
                return;
            }
            catch (IOException)
            {
                // Fallback for virtual volume boundaries
            }
        }

        File.Move(tempPath, destPath, overwrite: true);
    }

    private static void TryDeleteBestEffort(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of temp artifact
        }
    }

    private async Task<FileStream?> TryAcquireCrossProcessLockAsync(string lockPath, CancellationToken cancellationToken)
    {
        string dir = Path.GetDirectoryName(lockPath)!;
        Directory.CreateDirectory(dir);

        long deadlineTicks = Environment.TickCount64 + Math.Max(1, LockTimeoutMs);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException)
            {
                if (Environment.TickCount64 >= deadlineTicks)
                {
                    return null;
                }

                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private bool TryResolvePaths(
        string symbol,
        TimeFrame timeFrame,
        SymbolLookupSnapshot? snapshot,
        out DrawingDocumentKey key,
        out string aiPath,
        out string auditPath)
    {
        key = default;
        aiPath = string.Empty;
        auditPath = string.Empty;

        if (!MonitoringTimeframes.TryFrom(timeFrame, out TimeframeType timeframeType))
        {
            return false;
        }

        if (AiDrawingFileNames.TryCreate(symbol, timeframeType, snapshot, out string normalizedTicker, out string aiFileName, out string auditFileName) != DrawingFileNameRefusal.None)
        {
            return false;
        }

        if (!AiDrawingFileNames.TryResolveContainedPath(_aiDrawingsDirectory, aiFileName, out aiPath))
        {
            return false;
        }

        string auditRelative = Path.Combine(AiDrawingFileNames.AuditSubfolderName, auditFileName);
        if (!AiDrawingFileNames.TryResolveContainedPath(_aiDrawingsDirectory, auditRelative, out auditPath))
        {
            return false;
        }

        key = new DrawingDocumentKey(normalizedTicker, timeframeType);
        return true;
    }

    private static AiDrawingWriteResult Failed(AiDrawingWriteStatus status, long revision, string errorCode, string message)
        => new(status, revision, Array.Empty<Guid>(), false, errorCode, message);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            foreach (SemaphoreSlim gate in _inProcessLocks.Values)
            {
                gate.Dispose();
            }

            _inProcessLocks.Clear();
        }
    }
}
