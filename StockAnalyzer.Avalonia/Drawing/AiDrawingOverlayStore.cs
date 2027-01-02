using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Five-tuple cache invalidation key for the read-only AI drawing live overlay layer.
/// </summary>
public readonly record struct AiOverlayCacheKey(
    DrawingDocumentKey Key,
    long AiDocumentRevision,
    ChartDrawingContextType Context,
    int PanelCount,
    long ViewportRevision);

/// <summary>
/// Immutable scene snapshot published off the UI thread and read lock-free by the render thread.
/// Contains strictly pending AI-owned drawing records capped at <see cref="AiDrawingLimits.MaxObjectsPerContext"/>.
/// </summary>
public sealed record AiOverlaySceneSnapshot(
    DrawingDocumentKey Key,
    long AiDocumentRevision,
    ChartDrawingContextType Context,
    IReadOnlyList<AiDrawingRecord> PendingRecords,
    bool IsLimitExceeded)
{
    public static AiOverlaySceneSnapshot Empty(
        DrawingDocumentKey key = default,
        ChartDrawingContextType context = ChartDrawingContextType.Standard)
        => new(key, 0, context, Array.Empty<AiDrawingRecord>(), IsLimitExceeded: false);
}

/// <summary>
/// Per-<see cref="ViewModels.ChartViewModel"/> isolated storage for pending AI-owned drawing overlays.
/// Never stores objects inside <see cref="ChartObjectManager"/>, never bumps user drawing revision,
/// and never writes <c>Data/Drawings/</c>.
/// </summary>
public sealed class AiDrawingOverlayStore
{
    private AiOverlaySceneSnapshot _currentSnapshot = AiOverlaySceneSnapshot.Empty();

    /// <summary>Lock-free snapshot read for the 60fps render thread.</summary>
    public AiOverlaySceneSnapshot CurrentSnapshot => Volatile.Read(ref _currentSnapshot);

    /// <summary>
    /// Filters an AI drawing document strictly to pending AI-owned non-group records for
    /// <paramref name="context"/>, enforces <see cref="AiDrawingLimits.MaxObjectsPerContext"/>,
    /// and publishes the immutable snapshot via <see cref="Volatile.Write{T}"/>.
    /// </summary>
    public AiOverlaySceneSnapshot PublishFromDocument(
        DrawingDocumentKey key,
        ChartDrawingContextType context,
        AiDrawingDocumentState? document)
    {
        if (document is null || document.Contexts.Count == 0)
        {
            var empty = new AiOverlaySceneSnapshot(
                key,
                document?.Revision ?? 0,
                context,
                Array.Empty<AiDrawingRecord>(),
                IsLimitExceeded: false);
            Volatile.Write(ref _currentSnapshot, empty);
            return empty;
        }

        string contextName = MapContextName(context);
        AiDrawingContextState? matchedContext = null;
        for (int i = 0; i < document.Contexts.Count; i++)
        {
            if (string.Equals(document.Contexts[i].ContextName, contextName, StringComparison.Ordinal))
            {
                matchedContext = document.Contexts[i];
                break;
            }
        }

        if (matchedContext is null || matchedContext.Objects.Count == 0)
        {
            var empty = new AiOverlaySceneSnapshot(
                key,
                document.Revision,
                context,
                Array.Empty<AiDrawingRecord>(),
                IsLimitExceeded: false);
            Volatile.Write(ref _currentSnapshot, empty);
            return empty;
        }

        var filtered = new List<AiDrawingRecord>(Math.Min(matchedContext.Objects.Count, AiDrawingLimits.MaxObjectsPerContext));
        bool limitExceeded = false;
        for (int i = 0; i < matchedContext.Objects.Count; i++)
        {
            AiDrawingRecord record = matchedContext.Objects[i];
            if (record.Owner != DrawingOwnerKind.Ai || record.AdoptionStatus != AiDrawingAdoptionStatus.Pending)
            {
                continue;
            }

            if (record.Declaration?.Key == "group")
            {
                continue;
            }

            if (filtered.Count >= AiDrawingLimits.MaxObjectsPerContext)
            {
                limitExceeded = true;
                break;
            }

            filtered.Add(record);
        }

        var snapshot = new AiOverlaySceneSnapshot(
            key,
            document.Revision,
            context,
            filtered.Count == 0 ? Array.Empty<AiDrawingRecord>() : filtered.ToArray(),
            limitExceeded);

        Volatile.Write(ref _currentSnapshot, snapshot);
        return snapshot;
    }

    /// <summary>Clears the active overlay snapshot without modifying user drawings.</summary>
    public void Clear()
    {
        Volatile.Write(ref _currentSnapshot, AiOverlaySceneSnapshot.Empty());
    }

    /// <summary>Returns true when any component of the 5-tuple overlay cache key changed.</summary>
    public static bool NeedsRebuild(AiOverlayCacheKey previous, AiOverlayCacheKey current)
        => previous != current;

    public static string MapContextName(ChartDrawingContextType context)
        => context == ChartDrawingContextType.Standard
            ? DrawingContextNames.Standard
            : context.ToString();
}
