using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Recalculation of derived drawing state after an object has been moved. SSoT shared by the chart drag
/// interaction and by operations that reposition objects without a drag (e.g. link-time anchor point snap).
/// Depends only on data (candles / <see cref="DrawingCalculationContext"/>), never on view models or views.
/// </summary>
public static class DrawingRecalculation
{
    /// <summary>
    /// Per-frame lightweight recalculation after a whole-object move. Heavy recomputation (pattern detection,
    /// histogram rebuilds) is deliberately excluded here and deferred to <see cref="AfterMoveCompleted"/>.
    /// </summary>
    public static void AfterMoveFrame(IChartObject obj, IReadOnlyList<CoreCandleData> candles)
    {
        if (DrawingPinPolicy.IsViewport(obj) || DrawingPlacementPolicy.IsMainVisibleStartEnabled(obj)) return;
        if (obj is DistributionRangeObject or Objects.RangeRegimeDiagnosticCardObject) { BeginExtendedDrag(obj); return; }
        if (obj is StockAnalyzer.Avalonia.Drawing.Objects.SsaAnomalyHighlightObject ssaAnomaly)
        {
            ssaAnomaly.Recalculate(candles);
        }
        else if (obj is not StockAnalyzer.Avalonia.Drawing.Objects.GeometricPatternObject &&
                 obj is not StockAnalyzer.Avalonia.Drawing.Objects.HarmonicPatternObject &&
                 obj is not StockAnalyzer.Avalonia.Drawing.Objects.AutoElliottWaveObject &&
                 obj is not AnchoredVwapObject &&
                 obj is not FixedRangeVolumeProfileObject &&
                 obj is not TimeAtPriceObject &&
                 obj is not DistributionRangeObject &&
                 obj is not IRangeAnalysisDrawing)
        {
            DeferredComputationRecalculator.TryRecalculate(obj, candles);
        }
    }

    /// <summary>Marks an extended statistics drawing as dragging; no frame calculation is performed.</summary>
    internal static void BeginExtendedDrag(IChartObject obj)
    {
        if (obj is DistributionRangeObject distribution) distribution.BeginExtendedDrag();
        else if (obj is Objects.RangeRegimeDiagnosticCardObject card) card.BeginExtendedDrag();
    }

    /// <summary>
    /// Recalculates patterns/analyses once a move or drag has finished, instead of on every PointerMoved frame
    /// (LINQ + regression/histogram/pattern-detection recompute per frame caused visible drag stutter, and for
    /// Harmonic/Elliott it also made large patterns flicker as candle subsets changed). Does nothing when the
    /// context carries no candles.
    /// </summary>
    public static void AfterMoveCompleted(IChartObject obj, DrawingCalculationContext context)
    {
        if (obj is DistributionRangeObject distribution) distribution.CompleteExtendedDrag();
        else if (obj is Objects.RangeRegimeDiagnosticCardObject card) card.CompleteExtendedDrag();
        if (context.Candles == null || DrawingPinPolicy.IsViewport(obj) || DrawingPlacementPolicy.IsMainVisibleStartEnabled(obj)) return;
        if (obj is StockAnalyzer.Avalonia.Drawing.Objects.HarmonicPatternObject harmonic)
        {
            harmonic.Recalculate(CandleDataConverter.ToLazy(context.Candles));
        }
        else if (obj is StockAnalyzer.Avalonia.Drawing.Objects.AutoElliottWaveObject elliott)
        {
            elliott.Recalculate(CandleDataConverter.ToLazy(context.Candles));
        }
        else if (obj is StockAnalyzer.Avalonia.Drawing.Objects.GeometricPatternObject geometric)
        {
            geometric.Recalculate(CandleDataConverter.ToLazy(context.Candles));
        }
        else
        {
            DeferredComputationRecalculator.TryRecalculate(obj, context);
        }
    }

    /// <summary>
    /// Snaps a fixed-period range drawing (<see cref="IPeriodSnappedRange"/>) after an edit the user has confirmed: placement, handle release, move completion or a period change in the settings.
    /// Called EXPLICITLY at those four places, before the transaction is committed and before the recalculation; it is deliberately not part of <see cref="AfterMoveFrame"/>, <see cref="AfterMoveCompleted"/>,
    /// <see cref="AfterObjectsCreated"/> or the recalculator, so a load, a data refresh, a paste, an undo or a recalculation never moves an anchor. Returns true when the object changed.
    /// </summary>
    public static bool SnapRangeAfterEdit(IChartObject? obj, IReadOnlyList<CoreCandleData>? candles, RangeSnapKind kind, int draggedPointIndex = -1)
    {
        return obj is IPeriodSnappedRange snapped && !DrawingPinPolicy.IsViewport(obj) && !DrawingPlacementPolicy.IsMainVisibleStartEnabled(obj) && candles != null && candles.Count > 0 && snapped.SnapToPeriod(candles, kind, draggedPointIndex);
    }

    /// <summary>
    /// Derives the candle-dependent state of drawing objects that were just created as copies (Ctrl+D duplicate, paste, layer-panel copy).
    /// A copy carries only the public properties and points of its source, never the derived state that
    /// <see cref="DeferredComputationRecalculator"/> builds, so without this call it keeps showing the empty state
    /// (for example 0 bars / 0 volume) until the next data refresh or drag. Does nothing when the context carries no candles.
    /// </summary>
    public static void AfterObjectsCreated(IEnumerable<IChartObject>? objects, DrawingCalculationContext context)
    {
        if (objects == null || !context.HasCandles) return;

        foreach (var obj in objects)
        {
            DeferredComputationRecalculator.TryRecalculate(obj, context);
        }
    }
}
