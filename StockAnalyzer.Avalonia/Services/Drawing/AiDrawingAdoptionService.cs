using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.Services.Drawing;

/// <summary>
/// Result of an explicit user adoption or rejection of an AI-owned drawing proposal.
/// </summary>
public sealed record AiDrawingAdoptionOutcome(
    bool IsSuccess,
    Guid? AdoptedUserObjectId,
    AdoptionLineage? Lineage,
    long AiDocumentRevision,
    string? ErrorMessage = null);

/// <summary>
/// Handles explicit GUI user adoption/rejection of AI-proposed drawings.
/// Adoption creates an independent user-owned copy in <see cref="ChartObjectManager"/> with immutable
/// <see cref="AdoptionLineage"/> so subsequent AI commands can never mutate the adopted user object.
/// </summary>
public sealed class AiDrawingAdoptionService
{
    private readonly IAiDrawingWriteService _aiWriteService;

    public AiDrawingAdoptionService(IAiDrawingWriteService aiWriteService)
    {
        _aiWriteService = aiWriteService ?? throw new ArgumentNullException(nameof(aiWriteService));
    }

    public async Task<AiDrawingAdoptionOutcome> AdoptToUserLayerAsync(
        string symbol,
        TimeFrame timeFrame,
        string contextName,
        Guid aiObjectId,
        ChartObjectManager userObjectManager,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userObjectManager);

        AiDrawingDocumentState? doc = await _aiWriteService.ReadDocumentAsync(symbol, timeFrame, snapshot, cancellationToken).ConfigureAwait(false);
        if (doc is null)
        {
            return new AiDrawingAdoptionOutcome(false, null, null, 0, "AI drawing document not found.");
        }

        AiDrawingRecord? target = FindRecord(doc, contextName, aiObjectId);
        if (target is null)
        {
            return new AiDrawingAdoptionOutcome(false, null, null, doc.Revision, $"AI object '{aiObjectId}' not found.");
        }

        if (target.Owner != DrawingOwnerKind.Ai)
        {
            return new AiDrawingAdoptionOutcome(false, null, null, doc.Revision, "Target object is not AI-owned.");
        }

        if (target.AdoptionStatus == AiDrawingAdoptionStatus.Adopted)
        {
            return new AiDrawingAdoptionOutcome(false, target.AdoptedUserObjectId, null, doc.Revision, "AI object has already been adopted.");
        }

        Type? concreteType = ChartObjectTypeRegistry.Resolve(target.TypeName);
        if (concreteType is null)
        {
            return new AiDrawingAdoptionOutcome(false, null, null, doc.Revision, $"Unknown chart object type '{target.TypeName}'.");
        }

        IChartObject copy = ChartObjectInstanceFactory.Create(concreteType);
        try
        {
            copy.Points.Clear();
            foreach (DrawingStoredPoint pt in target.Points)
            {
                copy.Points.Add(DrawingDocumentCodec.ConvertStoredToChartPoint(pt, target.CoordinateKind));
            }

            DrawingDocumentCodec.ApplyParameters(copy, concreteType, target.StyleAndParameters);
            copy.PanelIndex = target.Panel.Kind == PanelKind.Main ? -1 : (target.Panel.OverlayPanelId ?? -1);
            userObjectManager.AddObject(copy);
        }
        catch (Exception ex)
        {
            if (copy is IDisposable disposable)
            {
                disposable.Dispose();
            }

            return new AiDrawingAdoptionOutcome(false, null, null, doc.Revision, $"Failed to materialize adopted copy: {ex.Message}");
        }

        AiDrawingWriteResult writeResult = await _aiWriteService.RecordUserDecisionAsync(
            symbol,
            timeFrame,
            contextName,
            aiObjectId,
            AiDrawingAdoptionStatus.Adopted,
            copy.Id,
            snapshot,
            cancellationToken).ConfigureAwait(false);

        if (writeResult.Status != AiDrawingWriteStatus.Succeeded)
        {
            userObjectManager.RemoveObject(copy.Id);
            return new AiDrawingAdoptionOutcome(false, null, null, writeResult.CurrentRevision, writeResult.Message);
        }

        var lineage = new AdoptionLineage(aiObjectId, doc.Revision, DateTime.UtcNow, copy.Id);
        return new AiDrawingAdoptionOutcome(true, copy.Id, lineage, writeResult.CurrentRevision);
    }

    public async Task<AiDrawingAdoptionOutcome> RejectProposalAsync(
        string symbol,
        TimeFrame timeFrame,
        string contextName,
        Guid aiObjectId,
        SymbolLookupSnapshot? snapshot = null,
        CancellationToken cancellationToken = default)
    {
        AiDrawingWriteResult result = await _aiWriteService.RecordUserDecisionAsync(
            symbol,
            timeFrame,
            contextName,
            aiObjectId,
            AiDrawingAdoptionStatus.Rejected,
            adoptedUserObjectId: null,
            snapshot,
            cancellationToken).ConfigureAwait(false);

        return result.Status == AiDrawingWriteStatus.Succeeded
            ? new AiDrawingAdoptionOutcome(true, null, null, result.CurrentRevision)
            : new AiDrawingAdoptionOutcome(false, null, null, result.CurrentRevision, result.Message);
    }

    private static AiDrawingRecord? FindRecord(AiDrawingDocumentState doc, string contextName, Guid aiObjectId)
    {
        foreach (AiDrawingContextState ctx in doc.Contexts)
        {
            if (!string.Equals(ctx.ContextName, contextName, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (AiDrawingRecord obj in ctx.Objects)
            {
                if (obj.ObjectId == aiObjectId)
                {
                    return obj;
                }
            }
        }

        return null;
    }
}
