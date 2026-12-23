using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Interfaces;

/// <summary>
/// Thread-safe and cross-process-safe write service for isolated AI-owned drawings and audit events.
/// Never touches user-owned <c>Data/Drawings/*.json</c> files.
/// </summary>
public interface IAiDrawingWriteService
{
    Task<AiDrawingDocumentState?> ReadDocumentAsync(
        string symbol,
        TimeFrame timeFrame,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default);

    Task<(AiDrawingDocumentState? Document, IReadOnlyList<AiDrawingAuditEntry> Audit)> ReadSnapshotAsync(
        string symbol, TimeFrame timeFrame, int auditLimit,
        SymbolLookupSnapshot? snapshot = null, CancellationToken cancellationToken = default);

    Task<AiDrawingWriteResult> RecordUserDecisionAtRevisionAsync(
        string symbol, TimeFrame timeFrame, string contextName, Guid aiObjectId,
        AiDrawingAdoptionStatus decision, Guid? adoptedUserObjectId, long expectedRevision,
        SymbolLookupSnapshot? snapshot = null, CancellationToken cancellationToken = default);

    Task<AiDrawingWriteResult> ApplyBatchAsync(
        string symbol,
        TimeFrame timeFrame,
        string contextName,
        long expectedRevision,
        string actorChannel,
        IReadOnlyList<AiDrawingWriteOperation> operations,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default);

    Task<AiDrawingWriteResult> RecordUserDecisionAsync(
        string symbol,
        TimeFrame timeFrame,
        string contextName,
        Guid aiObjectId,
        AiDrawingAdoptionStatus decision,
        Guid? adoptedUserObjectId = null,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AiDrawingAuditEntry>> ReadAuditAsync(
        string symbol,
        TimeFrame timeFrame,
        int limit = 100,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default);

    Task<int> PurgeAuditAsync(
        string symbol,
        TimeFrame timeFrame,
        int? keepMaxEntries = null,
        int? maxAgeDays = null,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default);
}
