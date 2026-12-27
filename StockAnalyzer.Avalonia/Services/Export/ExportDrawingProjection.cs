using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Utilities;

namespace StockAnalyzer.Avalonia.Services.Export;

internal sealed class ExportDrawingProjection : IDisposable
{
    internal ChartObjectManager Manager { get; } = new();
    internal LayeredDrawingScene? Scene { get; private set; }
    private MaterializedDrawingDocument? _copy;
    private readonly List<(IChartObject Source, ICoordinateTransform Transform)> _pinned = new();
    private readonly List<(IChartObject Source, ICoordinateTransform Transform, DrawingViewportEligibilityContext Eligibility, bool IsEffectiveScreenSpace)> _tracked = new();

    internal async Task PreparePinnedAsync(SingleChartExportSource source, DrawingCalculationContext calculation,
        List<string> exclusions, CancellationToken token)
    {
        var owner = source.Owner;
        foreach (var (drawing, transform) in _pinned)
        {
            token.ThrowIfCancellationRequested();
            source.Validate();
            if (!await Manager.Projections.PrepareExportAsync(drawing, transform, calculation,
                owner.SelectedTimeFrame, owner.IsApplyingRlReplay || owner.RlPresentation != null, token, owner.CalculateSpecialProjectionAsync))
                exclusions.Add(SingleChartSceneBuilder.Exclusion(drawing.CustomName ?? drawing.Type.ToString(), "Drawing"));
        }
        foreach (var (drawing, transform, eligibility, isEffectiveScreenSpace) in _tracked)
        {
            token.ThrowIfCancellationRequested();
            source.Validate();
            if (!await Manager.Projections.PrepareMainVisibleStartExportAsync(
                drawing, transform, calculation, eligibility, token,
                isEffectiveScreenSpace: isEffectiveScreenSpace,
                timeframe: owner.SelectedTimeFrame,
                replay: owner.IsApplyingRlReplay || owner.RlPresentation != null,
                special: owner.CalculateSpecialProjectionAsync))
                exclusions.Add(SingleChartSceneBuilder.Exclusion(drawing.CustomName ?? drawing.Type.ToString(), "Drawing"));
        }
    }

    public void Dispose()
    {
        Manager.Projections.Clear();
        _copy?.Dispose();
    }

    internal static ExportDrawingProjection Create(SingleChartExportSource source, ExportChartTypeContext chart,
        ReverseWatchCurveData? reverse, DrawingCalculationContext calculation, List<string> exclusions)
    {
        var projection = new ExportDrawingProjection();
        var owner = source.Owner;
        var live = owner.ObjectManager;
        if (live.Objects.Count == 0) return projection;
        var context = live.CurrentContext;
        var mode = source.Snapshot.ChartType == ChartType.ReverseWatch ? ChartAxisMode.Volume :
            source.Snapshot.ChartType.IsIndexBased() ? ChartAxisMode.Index : ChartAxisMode.GaplessTime;
        var metadata = new Dictionary<ChartDrawingContextType, DrawingCoordinateMetadata>
        {
            [context] = new(mode, mode != ChartAxisMode.Volume)
        };
        var state = DrawingDocumentCodec.Capture(live, new DrawingDocumentKey(owner.Symbol, owner.SelectedTimeFrame),
            live.Revision, coordinateMetadata: metadata, layers: owner.LayerService.GetAllLayers());
        // The codec assigns stable lineage IDs to adopted objects. Runtime IDs cannot replace them.
        var active = state.Contexts.Single(c => c.ContextName == context.ToString());
        if (active.Objects.Count != live.Objects.Count) throw new ExportConversionException("Stale");
        var originals = active.Objects.Zip(live.Objects).ToDictionary(p => p.First.ObjectId, p => p.Second);
        var copy = projection._copy = DrawingDocumentCodec.Materialize(new DrawingDocumentState(state.Version,
            state.Key, state.Revision, new[] { active }));
        try
        {
            var layers = copy.Layers[context];
            var screen = layers.Where(l => l.IsScreenSpace).SelectMany(l => l.ObjectIds).ToHashSet();
            var hidden = layers.Where(l => !l.IsVisible).SelectMany(l => l.ObjectIds).ToHashSet();
            var rejected = new HashSet<Guid>();
            // Slot/volume ticks can represent an individual anchor, but not a time-domain group transform.
            if ((chart.Type == ChartType.ReverseWatch || chart.Type.IsIndexBased()) && active.TransformedGroups is { } groups)
            {
                foreach (var entry in groups)
                    if (entry.Group.Domain == GroupCoordinateDomain.DataTimePriceLinear)
                        rejected.Add(entry.Group.GroupId);
            }
            var objects = copy.Objects[context];
            foreach (var obj in objects)
            {
                var id = copy.RuntimeToPersistentIds[obj.Id];
                if (hidden.Contains(obj.Id) || !live.IsVisible(originals[id].Id)) continue;
                var key = DrawingPanelResolver.TryResolvePanelKey(obj.PanelIndex, source.Snapshot.IndicatorSettings,
                    owner.EffectiveIsSubWindowVisible);
                if (key == null || DrawingPanelResolver.TryGetPanelIndex(key.Value, chart.Snapshot.IndicatorSettings,
                    chart.Config.IsSubWindowVisible) is not int panel)
                {
                    rejected.Add(id);
                    continue;
                }
                obj.PanelIndex = panel;
                if (obj is VectorPathObject path)
                {
                    if (path.Domain == VectorPathCoordinateDomain.NormalizedViewport) continue;
                    VectorPathPoint? Project(VectorPathPoint? p)
                    {
                        if (p == null) return null;
                        if (p.Time is { } t && Map(source, chart, reverse, t) is { } mapped)
                            return p with { Time = mapped };
                        rejected.Add(id);
                        return p;
                    }
                    path.Commands = path.Commands.Select(c => c with
                    {
                        Point = Project(c.Point), Control1 = Project(c.Control1), Control2 = Project(c.Control2)
                    }).ToList();
                    continue;
                }
                if (screen.Contains(obj.Id) || obj.IsPinnedToChart) continue;
                var controls = obj switch
                {
                    FreehandObject stroke => stroke.OriginalControls,
                    TextObject text => text.OriginalControls,
                    _ => null
                };
                for (int i = 0; i < obj.Points.Count; i++)
                {
                    var point = obj.Points[i];
                    if (controls?.Read(point, i) is { } stored)
                    {
                        if (stored.Kind == DrawingCoordinateKind.ViewportNormalized) continue;
                        if (stored.XValue.HasValue && stored.XValue != point.Time.Ticks)
                        {
                            rejected.Add(id);
                            break;
                        }
                        if (obj is FreehandObject stroke) stroke.OriginalControls = null;
                        if (obj is TextObject text) text.OriginalControls = null;
                    }
                    if (Map(source, chart, reverse, point.Time) is not DateTime time)
                    {
                        rejected.Add(id);
                        break;
                    }
                    obj.Points[i] = new(time, point.Price);
                }
            }
            // Link records use persistent IDs. Reject connected groups as a unit.
            int prior;
            do
            {
                prior = rejected.Count;
                if (active.TransformedGroups != null)
                {
                    foreach (var entry in active.TransformedGroups)
                    {
                        var group = entry.Group;
                        if (!rejected.Contains(group.GroupId) &&
                            !group.Children.Any(child => rejected.Contains(child.ChildId))) continue;
                        rejected.Add(group.GroupId);
                        foreach (var child in group.Children) rejected.Add(child.ChildId);
                    }
                }
                foreach (var group in copy.LinkGroups[context])
                    if (rejected.Contains(group.ParentObjectId) || group.ChildObjectIds.Any(rejected.Contains))
                    {
                        rejected.Add(group.ParentObjectId);
                        rejected.UnionWith(group.ChildObjectIds);
                    }
            } while (prior != rejected.Count);

            projection.Manager.SwitchContext(context);
            var subPanels = new SubWindowTransformCoordinator();
            subPanels.UpdateTransforms(chart.Layout, chart.Snapshot, chart.Transform,
                chart.Config.IsSubWindowVisible, chart.Config.InvertOscillator);
            foreach (var obj in objects)
            {
                var id = copy.RuntimeToPersistentIds[obj.Id];
                if (hidden.Contains(obj.Id) || !live.IsVisible(originals[id].Id)) continue;
                bool isEffectiveScreen = screen.Contains(obj.Id) || obj.IsPinnedToChart;
                if (!rejected.Contains(id) && DrawingPlacementPolicy.IsMainVisibleStartEnabled(obj))
                {
                    if (obj.PanelIndex >= 0
                        || !DrawingPlacementPolicy.IsSupportedTool(obj)
                        || !DrawingViewportRangeResolver.IsSupportedChartType(chart.Type)
                        || owner.IsSymbolSyntheticPublic)
                    {
                        rejected.Add(id);
                    }
                    else
                    {
                        var eligibility = new DrawingViewportEligibilityContext(
                            chart.Type, chart.Transform.Metadata.IsMainWindowVisible, owner.IsSymbolSyntheticPublic, false);
                        projection._tracked.Add((obj, chart.Transform, eligibility, isEffectiveScreen));
                    }
                }
                else if (!rejected.Contains(id) && isEffectiveScreen && DrawingPinPolicy.NeedsProjection(obj))
                {
                    var target = obj.PanelIndex < 0 ? chart.Transform : subPanels.GetTransform(obj.PanelIndex);
                    if (target == null) rejected.Add(id);
                    else projection._pinned.Add((obj, target));
                }
                if (rejected.Contains(id))
                    exclusions.Add(SingleChartSceneBuilder.Exclusion(obj.CustomName ?? obj.Type.ToString(), "Drawing"));
                else projection.Manager.AddObject(obj);
            }
            projection.Manager.LoadLinkGroups(context, copy.LinkGroups[context], copy.PersistentToRuntimeIds);
            DrawingRecalculation.AfterObjectsCreated(projection.Manager.Objects, calculation);
            var service = new DrawingLayerService();
            service.InitializeLayers(layers);
            LayeredDrawingSceneFactory.TryBuildSnapshotScene(projection.Manager, service,
                chart.Snapshot.IndicatorSettings, chart.Config.IsSubWindowVisible, out var scene, out _);
            projection.Scene = scene;
            return projection;
        }
        catch
        {
            projection.Dispose();
            throw;
        }
    }

    internal static DateTime? Map(SingleChartExportSource source, ExportChartTypeContext chart,
        ReverseWatchCurveData? reverse, DateTime time)
    {
        var origin = source.Snapshot;
        if (origin.ChartType == ChartType.RelativePerformance || chart.Type == ChartType.RelativePerformance)
            return null;
        if (origin.ChartType == ChartType.ReverseWatch)
        {
            var matches = source.Reverse?.Points.Where(p => p.VolumeAverage == time.Ticks).Take(2).ToArray();
            if (matches?.Length != 1) return null;
            var dates = source.Raw.Where(c => c.Timestamp.Date == matches[0].Date.Date).Take(2).ToArray();
            if (dates.Length != 1) return null;
            time = dates[0].Timestamp;
        }
        else if (origin.ChartType.IsIndexBased() && time.Ticks <= int.MaxValue)
        {
            DateTime? match = null;
            for (int i = 0; i < origin.Candles.Count; i++)
            {
                if ((origin.KagiColumnMap?[i] ?? origin.StartIndex + i) != time.Ticks) continue;
                if (match.HasValue && match != origin.Candles[i].Timestamp) return null;
                match = origin.Candles[i].Timestamp;
            }
            if (!match.HasValue) return null;
            time = match.Value;
        }
        if (chart.Type == ChartType.ReverseWatch)
        {
            var points = reverse?.Points.Where(p => p.Date.Date == time.Date).Take(2).ToArray();
            if (points?.Length != 1) return null;
            decimal x = points[0].VolumeAverage;
            if (reverse!.Points.Count(p => p.VolumeAverage == x) != 1) return null;
            return x >= 0 && x <= DateTime.MaxValue.Ticks && decimal.Truncate(x) == x ? new DateTime((long)x) : null;
        }
        if (!chart.Type.IsIndexBased()) return time;
        var snapshot = chart.Snapshot;
        long? slot = null;
        for (int i = 0; i < snapshot.Candles.Count; i++)
        {
            int index = snapshot.StartIndex + i;
            if (snapshot.Candles[i].Timestamp != time &&
                (snapshot.ElementDates is not { } dates || index >= dates.Count ||
                 dates[index].Start > time || dates[index].End < time)) continue;
            long x = checked((long)snapshot.GetLogicalXIndex(i, chart.Config));
            if (slot.HasValue && slot != x) return null;
            slot = x;
        }
        return slot is >= 0 ? new DateTime(slot.Value) : null;
    }
}
