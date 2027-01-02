using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Models.Indicators;
using System.Collections.Generic;
using System.Threading;
using Serilog;

namespace StockAnalyzer.Avalonia.Views.Chart;

/// <summary>
/// SkiaSharp-based custom draw operation for chart rendering.
/// Extracted from ChartBaseControl inner class for maintainability.
/// Implements ICustomDrawOperation for Avalonia rendering pipeline.
/// </summary>
internal sealed class ChartDrawOperation : ICustomDrawOperation
{
    private static int s_renderBackendLogged;
    private readonly global::Avalonia.Rect _bounds;
    private readonly ChartDataSnapshot _snapshot;
    private readonly Renderers.IChartRenderer _mainRenderer;
    private readonly Renderers.ChartRenderPipeline _pipeline;

    private readonly Renderers.RulerRenderer _rulerRenderer;
    private readonly global::Avalonia.Point _mousePosition;
    private readonly bool _isCrosshairVisible;
    private readonly global::Avalonia.Rect _controlBounds;
    private readonly Renderers.IChartRenderConfig _renderConfig;
    private readonly Drawing.IChartObject? _currentDrawingObject;
    private readonly Drawing.ChartObjectManager _objectManager;
    private readonly Drawing.ICoordinateTransform _coordinateTransform;
    private readonly global::Avalonia.Point? _snapPoint;
    private readonly ChartType _chartType;
    private readonly Renderers.ChartLayoutContext _layout;
    private readonly Drawing.LayeredDrawingScene? _layeredScene;
    private readonly ViewModels.RlPresentation? _rlPresentation;
    private readonly float _rlFontSize;
    private readonly SKColor _rlForeground;
    private readonly AxisHitResult _hoveredAxis;
    private readonly bool _currentDrawingIsScreenSpace;
    private readonly Drawing.AiOverlaySceneSnapshot? _aiOverlaySnapshot;

    public ChartDrawOperation(
        global::Avalonia.Rect bounds,
        ChartDataSnapshot snapshot,
        ChartType chartType,
        Renderers.IChartRenderer mainRenderer,
        Renderers.ChartRenderPipeline pipeline,
        global::Avalonia.Point mousePosition,
        bool isCrosshairVisible,
        global::Avalonia.Rect controlBounds,
        Renderers.RulerRenderer rulerRenderer,

        Drawing.ChartObjectManager objectManager,
        Drawing.ICoordinateTransform coordinateTransform,
        Renderers.IChartRenderConfig renderConfig,
        Renderers.ChartLayoutContext layout,
        global::Avalonia.Point? snapPoint = null,
        Drawing.IChartObject? currentDrawingObject = null,
        Drawing.LayeredDrawingScene? layeredScene = null,
        ViewModels.RlPresentation? rlPresentation = null, float rlFontSize = 0, SKColor rlForeground = default,
        AxisHitResult hoveredAxis = default,
        bool currentDrawingIsScreenSpace = false,
        Drawing.AiOverlaySceneSnapshot? aiOverlaySnapshot = null)
    {
        _bounds = bounds;
        _snapshot = snapshot;
        _chartType = chartType;
        _mainRenderer = mainRenderer;
        _pipeline = pipeline;
        _layout = layout;

        _rulerRenderer = rulerRenderer;

        _objectManager = objectManager;
        _coordinateTransform = coordinateTransform;
        _snapPoint = snapPoint;
        _mousePosition = mousePosition;
        _isCrosshairVisible = isCrosshairVisible;
        _controlBounds = controlBounds;
        _renderConfig = renderConfig;
        _currentDrawingObject = currentDrawingObject;
        _layeredScene = layeredScene;
        _rlPresentation = rlPresentation; _rlFontSize = rlFontSize; _rlForeground = rlForeground;
        _hoveredAxis = hoveredAxis;
        _currentDrawingIsScreenSpace = currentDrawingIsScreenSpace;
        _aiOverlaySnapshot = aiOverlaySnapshot;
    }

    public global::Avalonia.Rect Bounds => _bounds;

    public void Dispose()
    {
        // No disposal needed here. 
    }

    public bool Equals(ICustomDrawOperation? other)
        // Rendering depends on mutable pipeline, object-manager, transform, and layout state.
        // Reusing a previous custom operation can retain Skia pixels from an earlier pointer frame.
        => false;

    public override bool Equals(object? obj) => Equals(obj as ICustomDrawOperation);

    public override int GetHashCode()
    {
        return System.HashCode.Combine(_bounds, _snapshot, _mousePosition, _isCrosshairVisible);
    }

    public bool HitTest(global::Avalonia.Point p) => _bounds.Contains(p);

    public void Render(ImmediateDrawingContext context)
    {
        // One frame in flight: entered before the pipeline reads any scene array and left in the compiler's finally (using), so an exception while drawing
        // cannot leave the counter up. A drawing object the manager removes meanwhile is disposed when this scope ends, not under the frame.
        using var renderScope = _objectManager.BeginRenderScope();

        var feature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;

        if (feature == null)
        {
            return;
        }

        using var lease = feature.Lease();
        if (Interlocked.Exchange(ref s_renderBackendLogged, 1) == 0)
        {
            bool hasGrContext = lease.GrContext != null;
            Log.Information("Chart SkiaSharp backend initialized. HardwareAccelerated={HasGrContext}", hasGrContext);
        }

        var canvas = lease.SkCanvas;

        canvas.Save();

        using (Drawing.Renderers.ScopedRenderScratch.EnterFrame(canvas))
        {
            _pipeline.Execute(
                canvas,
                _layout,
                _snapshot,
                _mainRenderer,
                _renderConfig,
                _chartType,
                _coordinateTransform,
                _objectManager,
                _rulerRenderer,
                _mousePosition,
                _isCrosshairVisible,
                _controlBounds,
                _snapPoint,
                _currentDrawingObject,
                _layeredScene, _rlPresentation, _rlFontSize, _rlForeground, _hoveredAxis, skipBackground: false, _currentDrawingIsScreenSpace, _aiOverlaySnapshot);
        }

        canvas.Restore();
    }
}
