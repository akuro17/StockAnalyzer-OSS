using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Models;
using Point = Avalonia.Point;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>UI-owned projection slots. Paint and hit testing only read fully published results.</summary>
internal sealed class PinnedDrawingProjection
{
    private enum ProjectionMode : byte
    {
        ScreenPin = 0,
        MainVisibleStart = 1,
        ScreenPinnedMainVisibleStart = 2
    }

    private sealed class Slot
    {
        internal volatile IChartObject? Result;
        internal Key? Revision;
        internal ChartPoint[] Anchors = [];
        internal DateTime? EndCutoff;
        internal DrawingTrackedRangeWindow? TrackedWindow;
        internal long Generation;
        internal long Seen;
        internal bool Running;
        internal ScreenSpaceCoordinateTransform? Viewport;
        internal Work? Pending;
        internal CancellationTokenSource? Cancellation;
        internal MainVisibleStartStatus Status = MainVisibleStartStatus.Eligible;
    }

    private readonly record struct Key(ProjectionMode Mode, long Data, long Objects, long Layers, int Panel, bool Selected,
        DrawingCalculationContext Context, TimeframeType Timeframe, bool Replay, double Width, double Height,
        double ViewportX, double ViewportWidth, double Left, double Span, double Scale, PriceScaleType PriceScale,
        TransformMetadata Metadata, object? TimeMap, DateTime Start, DateTime End, decimal Top, decimal Bottom,
        DrawingViewportEligibilityContext? Eligibility);
    private sealed record Work(IChartObject Source, IChartObject Copy, DrawingCalculationContext Context, long Generation, TimeframeType Timeframe, bool Replay,
        Func<IChartObject, DrawingCalculationContext, TimeframeType, bool, CancellationToken, Task<bool>>? Special,
        bool Tracked = false,
        DrawingTrackedRangeWindow? TrackedWindow = null);

    private readonly ChartObjectManager _manager;
    private readonly Dictionary<IChartObject, Slot> _slots = new(ReferenceEqualityComparer.Instance);
    private static readonly ConditionalWeakTable<IChartObject, Slot> Published = new();
    private readonly DrawingViewportRangeResolver.RangeValidationCache _rangeCache = new();
    private long _frame;
    internal event Action? Changed;
    internal event Action<IChartObject, MainVisibleStartStatus>? StatusChanged;

    internal PinnedDrawingProjection(ChartObjectManager manager) => _manager = manager;

    internal static IChartObject? Resolve(IChartObject source, bool screen)
    {
        if (screen)
        {
            if (!DrawingPinPolicy.NeedsProjection(source)) return source;
            return Published.TryGetValue(source, out var slot) ? slot.Result : null;
        }

        if (DrawingPlacementPolicy.IsMainVisibleStartEnabled(source))
        {
            return Published.TryGetValue(source, out var slot) ? slot.Result : null;
        }

        return source;
    }

    internal static IChartObject? Resolve(IChartObject source) => Resolve(source, DrawingPinPolicy.IsViewport(source));

    internal MainVisibleStartStatus GetStatus(IChartObject source)
    {
        if (_slots.TryGetValue(source, out var slot)) return slot.Status;
        if (Published.TryGetValue(source, out var pubSlot)) return pubSlot.Status;
        return MainVisibleStartStatus.Eligible;
    }

    internal void BeginFrame() => ++_frame;

    internal void EndFrame()
    {
        foreach (var (source, slot) in _slots)
        {
            if (slot.Seen == _frame) continue;
            _slots.Remove(source);
            Published.Remove(source);
            Invalidate(slot);
        }
    }

    internal void Clear()
    {
        BeginFrame();
        EndFrame();
    }

    internal void InvalidateObject(IChartObject source)
    {
        if (source == null) return;
        if (_slots.Remove(source, out var slot))
        {
            Published.Remove(source);
            Invalidate(slot);
            SetStatus(source, slot, MainVisibleStartStatus.Eligible);
        }
        else if (Published.TryGetValue(source, out var pubSlot))
        {
            Published.Remove(source);
            Invalidate(pubSlot);
        }
    }

    private void SetStatus(IChartObject source, Slot slot, MainVisibleStartStatus status)
    {
        if (slot.Status == status) return;
        slot.Status = status;
        StatusChanged?.Invoke(source, status);
    }

    private void Invalidate(Slot slot)
    {
        ++slot.Generation;
        slot.Revision = null;
        slot.EndCutoff = null;
        slot.TrackedWindow = null;
        slot.Cancellation?.Cancel();
        var previous = slot.Result;
        slot.Result = null;
        if (slot.Pending is { } pending)
        {
            slot.Pending = null;
            _manager.RetireDetachedObject(pending.Copy);
        }
        if (previous == null) return;
        _manager.RetireDetachedObject(previous);
        Changed?.Invoke();
    }

    internal void Update(IChartObject source, ICoordinateTransform? transform, DrawingCalculationContext context,
        long dataRevision, long layerRevision, TimeframeType timeframe, bool replay,
        Func<IChartObject, DrawingCalculationContext, TimeframeType, bool, CancellationToken, Task<bool>>? special = null)
    {
        if (!_slots.TryGetValue(source, out var slot))
        {
            slot = new Slot();
            _slots.Add(source, slot);
            Published.AddOrUpdate(source, slot);
        }
        slot.Seen = _frame;
        SetStatus(source, slot, MainVisibleStartStatus.Eligible);

        if (transform == null || !ValidCanvas(transform) || !context.HasCandles || source.Points.Count == 0)
        {
            Invalidate(slot);
            return;
        }

        try
        {
            var first = transform.ScreenToChart(default);
            var last = transform.ScreenToChart(new Point(transform.CanvasWidth, transform.CanvasHeight));
            var key = new Key(ProjectionMode.ScreenPin, dataRevision, _manager.Revision, layerRevision, source.PanelIndex,
                source.IsSelected, context, timeframe, replay, transform.CanvasWidth, transform.CanvasHeight,
                transform.ViewportX, transform.ViewportWidth, transform.ViewportX, transform.ViewportWidth,
                transform.ScaleX, transform.PriceScale, transform.Metadata, transform.TimeMap,
                first.Time, last.Time, first.Price, last.Price, null);
            if (slot.Revision == key && slot.Viewport != null && SameAnchors(source, transform, slot.Viewport, slot.Anchors)) return;
            Invalidate(slot);
            slot.Revision = key;
            slot.Viewport = new ScreenSpaceCoordinateTransform(transform.CanvasWidth, transform.CanvasHeight);
            slot.Anchors = ProjectAnchors(source, transform, slot.Viewport);
            var copy = CreateCopy(source, slot.Anchors);
            slot.Pending = new Work(source, copy, context, slot.Generation, timeframe, replay, special);
            if (!slot.Running) _ = DrainAsync(slot);
        }
        catch (Exception ex)
        {
            Invalidate(slot);
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    internal void UpdateMainVisibleStart(IChartObject source, ICoordinateTransform? transform, DrawingCalculationContext context,
        long dataRevision, long layerRevision, TimeframeType timeframe, bool replay,
        DrawingViewportEligibilityContext? eligibility = null,
        bool isEffectiveScreenSpace = false,
        Func<IChartObject, DrawingCalculationContext, TimeframeType, bool, CancellationToken, Task<bool>>? special = null)
    {
        if (!_slots.TryGetValue(source, out var slot))
        {
            slot = new Slot();
            _slots.Add(source, slot);
            Published.AddOrUpdate(source, slot);
        }
        slot.Seen = _frame;

        if (!DrawingPlacementPolicy.IsMainVisibleStartEnabled(source) || !DrawingPlacementPolicy.IsSupportedTool(source))
        {
            Invalidate(slot);
            SetStatus(source, slot, MainVisibleStartStatus.UnsupportedTool);
            return;
        }

        if (transform == null || !ValidCanvas(transform) || !context.HasCandles)
        {
            Invalidate(slot);
            SetStatus(source, slot, context.HasCandles ? MainVisibleStartStatus.UnsupportedPanel : MainVisibleStartStatus.NoData);
            return;
        }

        var viewport = isEffectiveScreenSpace ? new ScreenSpaceCoordinateTransform(transform.CanvasWidth, transform.CanvasHeight) : null;
        if (!DrawingViewportRangeResolver.TryResolveVisualAnchors(
                source, transform, isEffectiveScreenSpace, out var visualAnchors, viewport: viewport)
            || visualAnchors == null)
        {
            Invalidate(slot);
            SetStatus(source, slot, MainVisibleStartStatus.UnsupportedChart);
            return;
        }

        if (!DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(
                source, context.Candles, transform, isEffectiveScreenSpace, viewport, out var window, eligibility, _rangeCache, dataRevision))
        {
            Invalidate(slot);
            SetStatus(source, slot, window.Status);
            return;
        }

        try
        {
            var first = transform.ScreenToChart(default);
            var last = transform.ScreenToChart(new Point(transform.CanvasWidth, transform.CanvasHeight));
            var mode = isEffectiveScreenSpace ? ProjectionMode.ScreenPinnedMainVisibleStart : ProjectionMode.MainVisibleStart;
            var key = new Key(mode, dataRevision, _manager.Revision, layerRevision, source.PanelIndex,
                source.IsSelected, context, timeframe, replay, transform.CanvasWidth, transform.CanvasHeight,
                transform.ViewportX, transform.ViewportWidth, transform.ViewportX, transform.ViewportWidth,
                transform.ScaleX, transform.PriceScale, transform.Metadata, transform.TimeMap,
                first.Time, last.Time, first.Price, last.Price, eligibility);
            if (slot.Revision == key && SameResolvedAnchors(slot.Anchors, visualAnchors) && slot.TrackedWindow == window)
            {
                return;
            }

            Invalidate(slot);
            slot.Revision = key;
            slot.Viewport = viewport;
            slot.Anchors = visualAnchors;
            slot.EndCutoff = window.CalcEndTime;
            slot.TrackedWindow = window;
            SetStatus(source, slot, window.Status);
            var copy = CreateMainVisibleStartCopy(source, visualAnchors);
            slot.Pending = new Work(source, copy, context, slot.Generation, timeframe, replay, special, Tracked: true, TrackedWindow: window);
            if (!slot.Running) _ = DrainAsync(slot);
        }
        catch (Exception ex)
        {
            Invalidate(slot);
            SetStatus(source, slot, MainVisibleStartStatus.NoData);
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private async Task DrainAsync(Slot slot)
    {
        if (slot.Pending is not { } work) return;
        slot.Running = true;
        slot.Pending = null;
        using var cancellation = new CancellationTokenSource();
        slot.Cancellation = cancellation;
        bool valid = false;
        MainVisibleStartStatus resultStatus = MainVisibleStartStatus.Eligible;
        try
        {
            valid = await Task.Run(async () =>
            {
                var token = cancellation.Token;
                token.ThrowIfCancellationRequested();
                if (work.Tracked && work.TrackedWindow is { } trackedWindow)
                {
                    return CalculateTracked(work.Copy, work.Context, trackedWindow, out resultStatus);
                }
                if (work.Copy is DtwProjectionObject or RelativePerformanceLineObject && work.Special != null)
                {
                    return await work.Special(work.Copy, work.Context, work.Timeframe, work.Replay, token).ConfigureAwait(false);
                }
                return Calculate(work.Copy, work.Context);
            }, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            slot.Cancellation = null;
            slot.Running = false;
            bool sameGeneration = slot.Generation == work.Generation && slot.Revision?.Objects == _manager.Revision;
            if (valid && sameGeneration)
            {
                slot.Result = work.Copy;
                if (work.Tracked)
                {
                    SetStatus(work.Source, slot, resultStatus);
                }
                Changed?.Invoke();
            }
            else
            {
                if (work.Tracked && sameGeneration)
                {
                    SetStatus(work.Source, slot, resultStatus);
                }
                _manager.RetireDetachedObject(work.Copy);
            }
            if (slot.Pending != null) _ = DrainAsync(slot);
        });
    }

    // Export owns a private document and a target transform. Never borrow live chart results.
    internal async Task<bool> PrepareExportAsync(IChartObject source, ICoordinateTransform transform,
        DrawingCalculationContext context, TimeframeType timeframe, bool replay, CancellationToken token,
        Func<IChartObject, DrawingCalculationContext, TimeframeType, bool, CancellationToken, Task<bool>> special)
    {
        IChartObject? copy = null;
        try
        {
            copy = CreateCopy(source, ProjectAnchors(source, transform));
            bool valid = copy is DtwProjectionObject or RelativePerformanceLineObject
                ? await special(copy, context, timeframe, replay, token)
                : await Task.Run(() => Calculate(copy, context), token);
            token.ThrowIfCancellationRequested();
            if (!valid) return false;
            var slot = new Slot { Result = copy };
            _slots.Add(source, slot);
            Published.Add(source, slot);
            copy = null;
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return false;
        }
        finally { (copy as IDisposable)?.Dispose(); }
    }

    internal async Task<bool> PrepareMainVisibleStartExportAsync(IChartObject source, ICoordinateTransform transform,
        DrawingCalculationContext context, DrawingViewportEligibilityContext eligibility, CancellationToken token,
        bool isEffectiveScreenSpace = false,
        TimeframeType timeframe = TimeframeType.Daily,
        bool replay = false,
        Func<IChartObject, DrawingCalculationContext, TimeframeType, bool, CancellationToken, Task<bool>>? special = null)
    {
        _ = timeframe;
        _ = replay;
        _ = special;
        IChartObject? copy = null;
        try
        {
            var viewport = isEffectiveScreenSpace ? new ScreenSpaceCoordinateTransform(transform.CanvasWidth, transform.CanvasHeight) : null;
            if (!DrawingViewportRangeResolver.TryResolveVisualAnchors(
                    source, transform, isEffectiveScreenSpace, out var visualAnchors, viewport: viewport)
                || visualAnchors == null)
            {
                return false;
            }

            if (!DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(
                    source, context.Candles, transform, isEffectiveScreenSpace, viewport, out var window, eligibility))
            {
                return false;
            }

            copy = CreateMainVisibleStartCopy(source, visualAnchors);
            bool valid = await Task.Run(() => CalculateTracked(copy, context, window, out _), token);
            token.ThrowIfCancellationRequested();
            if (!valid) return false;
            var slot = new Slot { Result = copy, EndCutoff = window.CalcEndTime, TrackedWindow = window };
            _slots.Add(source, slot);
            Published.Add(source, slot);
            copy = null;
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return false;
        }
        finally { (copy as IDisposable)?.Dispose(); }
    }

    private static bool ValidCanvas(ICoordinateTransform t) =>
        double.IsFinite(t.CanvasWidth) && double.IsFinite(t.CanvasHeight) && t.CanvasWidth > 0 && t.CanvasHeight > 0;

    private static bool SameAnchors(IChartObject source, ICoordinateTransform transform,
        ScreenSpaceCoordinateTransform viewport, ChartPoint[] anchors)
    {
        if (anchors.Length != source.Points.Count) return false;
        for (int i = 0; i < anchors.Length; ++i)
        {
            var point = transform.ScreenToChart(viewport.ChartToScreen(source.Points[i]));
            if (anchors[i].Time != point.Time || anchors[i].Price != point.Price) return false;
        }
        return true;
    }

    private static bool SameResolvedAnchors(ChartPoint[] existing, ChartPoint[] next)
    {
        if (existing.Length != next.Length) return false;
        for (int i = 0; i < existing.Length; ++i)
        {
            if (existing[i].Time != next[i].Time || existing[i].Price != next[i].Price) return false;
        }
        return true;
    }

    internal static ChartPoint[] ProjectAnchors(IChartObject source, ICoordinateTransform transform,
        ScreenSpaceCoordinateTransform? viewport = null)
    {
        if (!ValidCanvas(transform) || transform is ScreenSpaceCoordinateTransform || source.Points.Count == 0)
            throw new InvalidOperationException("A real panel transform and anchors are required.");
        viewport ??= new ScreenSpaceCoordinateTransform(transform.CanvasWidth, transform.CanvasHeight);
        var result = new ChartPoint[source.Points.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            ChartPoint stored = source.Points[i];
            long ticks = stored.Time.Ticks - ScreenSpaceCoordinateTransform.NormalizedTimeBase.Ticks;
            if (ticks < 0 || ticks > ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks || stored.Price is < 0 or > 1)
                throw new InvalidOperationException("Invalid viewport anchor.");
            var point = transform.ScreenToChart(viewport.ChartToScreen(stored));
            if (transform.PriceScale == PriceScaleType.Log && point.Price <= 0)
                throw new InvalidOperationException("Invalid logarithmic price.");
            var screen = transform.ChartToScreen(point);
            if (!double.IsFinite(screen.X) || !double.IsFinite(screen.Y))
                throw new InvalidOperationException("Non-finite projection.");
            result[i] = point;
        }
        return result;
    }

    internal static IChartObject CreateMainVisibleStartCopy(IChartObject source, ChartPoint[] anchors)
    {
        var copy = CreateCopy(source, anchors);
        if (copy is IMainVisibleStartTrackable trackable)
        {
            trackable.TrackMainVisibleStart = false;
            trackable.ClearDerivedState();
        }
        if (copy is FixedRangeVolumeProfileObject frvp)
        {
            frvp.SuspendLockRangeForProjection();
        }
        else if (copy is TimeAtPriceObject tap)
        {
            tap.SuspendLockRangeForProjection();
        }
        else if (copy is DistributionRangeObject dist)
        {
            dist.SuspendLockRangeForProjection();
        }
        return copy;
    }

    internal static IChartObject CreateCopy(IChartObject source, ChartPoint[] anchors)
    {
        if (!DrawingPinPolicy.HasAnchorMapping(source))
            throw new NotSupportedException($"Missing pin mapping for {source.GetType().Name}.");
        var type = source.GetType();
        var copy = ChartObjectInstanceFactory.Create(type);
        try
        {
            copy.Points.Clear();
            copy.Points.AddRange(anchors);
            var settings = DrawingDocumentCodec.ExtractParameters(source);
            // Do not restore derived paths, private calculation results or mutable source buffers.
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (!settings.TryGetValue(property.Name, out var value)) continue;
                if (property.Name == nameof(IChartObject.Type)) continue;
                if (property.SetMethod?.IsPublic != true || property.Name.StartsWith("Calculated", StringComparison.Ordinal)
                    || property.Name is "MatchedStartTime" or "MatchedEndTime"
                    or "OriginTime" or "OriginPrice" or "SliceStartTime" or "SliceEndTime" or "SliceMidTime")
                    settings.Remove(property.Name);
                else if (value is List<string> symbols) settings[property.Name] = new List<string>(symbols);
                else if (value is not null and not string && !value.GetType().IsValueType
                    && value is not List<GhostCandle>) settings.Remove(property.Name);
            }
            DrawingDocumentCodec.ApplyParameters(copy, type, settings);
            copy.IsPinnedToChart = false;
            copy.PanelIndex = source.PanelIndex;
            copy.ZIndex = source.ZIndex;
            copy.IsSelected = source.IsSelected;
            if (copy.Type != source.Type) throw new InvalidOperationException("Projection type mismatch.");
            return copy;
        }
        catch
        {
            (copy as IDisposable)?.Dispose();
            throw;
        }
    }

    internal static bool CalculateTracked(
        IChartObject copy,
        DrawingCalculationContext context,
        DrawingTrackedRangeWindow window,
        out MainVisibleStartStatus resultStatus)
    {
        if (context.Candles is not { Count: > 0 } candles || copy.Points.Count == 0)
        {
            resultStatus = MainVisibleStartStatus.NoData;
            return false;
        }

        if (copy is IMainVisibleStartFrameTool frameTool)
        {
            if (window.IsEmptyRange || !window.CalcEndTime.HasValue || window.CalcStartTime > window.CalcEndTime.Value)
            {
                frameTool.ClearProjectedResultForEmptyRange();
                resultStatus = MainVisibleStartStatus.InsufficientData;
                return true;
            }

            DateTime rangeStart = window.CalcStartTime;
            DateTime rangeEnd = window.CalcEndTime.Value;
            if (copy is FixedRangeVolumeProfileObject frvp)
            {
                frvp.RecalculateRange(candles, rangeStart, rangeEnd);
                resultStatus = frvp.Segments.Count > 0 ? MainVisibleStartStatus.Eligible : MainVisibleStartStatus.InsufficientData;
                return true;
            }
            if (copy is TimeAtPriceObject tap)
            {
                tap.RecalculateRange(candles, rangeStart, rangeEnd);
                resultStatus = tap.Segments.Count > 0 ? MainVisibleStartStatus.Eligible : MainVisibleStartStatus.InsufficientData;
                return true;
            }
            if (copy is DistributionRangeObject dist)
            {
                dist.RecalculateRange(candles, rangeStart, rangeEnd);
                resultStatus = dist.RangeBars > 0 ? MainVisibleStartStatus.Eligible : MainVisibleStartStatus.InsufficientData;
                return true;
            }
        }

        if (copy is AnchoredVwapObject vwap)
        {
            bool hasCurve = vwap.RecalculateRangeAndTrim(candles, window.CalcStartTime, window.AnchorTime);
            resultStatus = hasCurve ? MainVisibleStartStatus.Eligible : MainVisibleStartStatus.InsufficientData;
            return hasCurve;
        }

        if (copy is GeometricPatternObject pattern)
        {
            bool hasFormations = pattern.RecalculateRangeAndFilter(candles, window.CalcStartTime, window.AnchorTime);
            resultStatus = hasFormations ? MainVisibleStartStatus.Eligible : MainVisibleStartStatus.InsufficientData;
            return hasFormations;
        }

        resultStatus = MainVisibleStartStatus.UnsupportedTool;
        return false;
    }

    internal static bool Calculate(IChartObject copy, DrawingCalculationContext context)
    {
        if (context.Candles is not { Count: > 0 } candles || copy.Points.Count == 0 || copy is DtwProjectionObject)
            return false;

        if (copy is AnchoredVwapObject or GeometricPatternObject or AutoElliottWaveObject or HarmonicPatternObject)
        {
            if (copy is AutoElliottWaveObject or HarmonicPatternObject && copy.Points.Count < 2) return false;
            foreach (var point in copy.Points)
                if (point.Time < candles[0].Timestamp || point.Time > candles[^1].Timestamp) return false;
        }
        if (copy is GhostFeedObject ghost && ghost.Points.Count >= 2 && ghost.Candles.Count == 0)
            ghost.UpdateEndPoint(ghost.Points[1], candles);
        DeferredComputationRecalculator.TryRecalculate(copy, context);
        return copy switch
        {
            AnchoredVwapObject vwap => vwap.VwapCurve.Count > 0,
            GeometricPatternObject pattern => pattern.Formations is { Count: > 0 },
            AutoElliottWaveObject wave => wave.CachedResults.Count > 0,
            HarmonicPatternObject harmonic => harmonic.CachedResults.Count > 0,
            RegressionTrendObject regression => regression.GetCalculatedValues(regression.Points[0].Time).Count > 0,
            RangeSplineObject spline => spline.ExtractedPoints.Count >= 2,
            DistributionRangeObject distribution => distribution.CachedResult.Bins.Count > 0,
            ClassicPivotPointsObject pivots => pivots.HasValidData,
            FixedRangeVolumeProfileObject volume => volume.ProfileData.Count > 0,
            TimeAtPriceObject time => time.ProfileData.Count > 0,
            FftSpectrumObject spectrum => spectrum.SpectrumBins.Count > 0,
            SsaProjectionObject ssa => ssa.SampleCount > 0,
            SsaMultiComponentObject multi => multi.SampleCount > 0,
            SsaSupportResistanceObject levels => levels.CalculatedResult is { IsEmpty: false },
            SsaAnomalyHighlightObject anomalies => anomalies.CalculatedResult is { IsEmpty: false },
            HoughAutoLinesObject lines => lines.CalculatedResult is { Lines.Count: > 0 },
            HoughMagneticLineObject line => line.CalculatedLine != null,
            HoughKeyLevelsObject key => key.CalculatedLevels.Count > 0,
            HoughParabolicCurveObject curve => curve.CalculatedResult is { IsEmpty: false },
            HoughResonantFanObject fan => fan.CalculatedFanRays.Count > 0,
            AutoTimeCycleObject cycle => cycle.IsCalculated,
            PearsonProjectionObject pearson => pearson.HasMatch,
            FrechetProjectionObject frechet => frechet.HasMatch,
            ArimaProjectionObject arima => arima.ProjectedPath.Count > 0,
            KalmanFilterProjectionObject kalman => kalman.ProjectedPath.Count > 0,
            ClothoidCurveProjectionObject clothoid => clothoid.ProjectedPath.Count > 0,
            FftProjectionObject fft => fft.ProjectedPath.Count > 0,
            HmmProjectionObject hmm => hmm.ProjectedPath.Count > 0,
            RelativePerformanceLineObject relLine => true,
            GhostFeedObject feed => feed.Candles.Count > 0,
            BarPatternObject bar => bar.Candles.Count > 0,
            _ => true
        };
    }
}
