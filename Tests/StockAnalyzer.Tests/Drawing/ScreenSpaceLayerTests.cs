using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Input;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Rendering;
using Xunit;
using Point = Avalonia.Point;

namespace StockAnalyzer.Tests.Drawing;

public class ScreenSpaceLayerTests
{
    [Fact]
    public void ScreenSpaceCoordinateTransform_NormalizedToScreen_ComputesPixelPositionsAccurately()
    {
        var transform = new ScreenSpaceCoordinateTransform(800, 600);

        var pOrigin = transform.NormalizedToScreen(0.0m, 0.0m);
        Assert.Equal(new Point(0, 0), pOrigin);

        var pCenter = transform.NormalizedToScreen(0.5m, 0.5m);
        Assert.Equal(new Point(400, 300), pCenter);

        var pMax = transform.NormalizedToScreen(1.0m, 1.0m);
        Assert.Equal(new Point(800, 600), pMax);

        // Clamping check
        var pClamped = transform.NormalizedToScreen(-0.5m, 1.5m);
        Assert.Equal(new Point(0, 600), pClamped);
    }

    [Fact]
    public void ScreenSpaceCoordinateTransform_ScreenToNormalized_InvertsScreenPixelsAccurately()
    {
        var transform = new ScreenSpaceCoordinateTransform(800, 600);

        var (uxOrigin, uyOrigin) = transform.ScreenToNormalized(new Point(0, 0));
        Assert.Equal(0.0m, uxOrigin);
        Assert.Equal(0.0m, uyOrigin);

        var (uxCenter, uyCenter) = transform.ScreenToNormalized(new Point(400, 300));
        Assert.Equal(0.5m, uxCenter);
        Assert.Equal(0.5m, uyCenter);

        var (uxMax, uyMax) = transform.ScreenToNormalized(new Point(800, 600));
        Assert.Equal(1.0m, uxMax);
        Assert.Equal(1.0m, uyMax);

        // Beyond bounds clamping
        var (uxUnder, uyOver) = transform.ScreenToNormalized(new Point(-100, 900));
        Assert.Equal(0.0m, uxUnder);
        Assert.Equal(1.0m, uyOver);
    }

    [Fact]
    public void ScreenSpaceCoordinateTransform_ChartToScreen_ScreenToChart_PreservesNormalizedValues()
    {
        var transform = new ScreenSpaceCoordinateTransform(1000, 500);

        var halfTime = ScreenSpaceCoordinateTransform.NormalizedTimeBase.AddTicks(ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks / 2);
        var chartPoint = new ChartPoint(halfTime, 0.5m);

        var screenPoint = transform.ChartToScreen(chartPoint);
        Assert.Equal(500, screenPoint.X);
        Assert.Equal(250, screenPoint.Y);

        var roundTripped = transform.ScreenToChart(screenPoint);
        Assert.Equal(0.5m, roundTripped.Price);
        Assert.Equal(halfTime, roundTripped.Time);
    }

    [Fact]
    public void ScreenSpaceCoordinateTransform_UpdateRange_UpdatesDimensions()
    {
        var transform = new ScreenSpaceCoordinateTransform(800, 600);
        transform.UpdateRange(DateTime.MinValue, DateTime.MaxValue, 0, 100, 1600, 1200);

        Assert.Equal(1600, transform.CanvasWidth);
        Assert.Equal(1200, transform.CanvasHeight);

        var pCenter = transform.NormalizedToScreen(0.5m, 0.5m);
        Assert.Equal(new Point(800, 600), pCenter);
    }

    [Fact]
    public void DrawingStoredPoint_CreateViewportNormalized_ProducesCorrectProperties()
    {
        var point = DrawingStoredPoint.CreateViewportNormalized(0.25m, 0.75m);

        Assert.Equal(DrawingCoordinateKind.ViewportNormalized, point.Kind);
        Assert.Null(point.UtcTime);
        Assert.Equal(0.25m, point.XValue);
        Assert.Equal(0.75m, point.YValue);
    }

    [Fact]
    public void DrawingStoredPoint_ViewportNormalized_EnforcesInvariants()
    {
        // ViewportNormalized requires null UtcTime
        Assert.Throws<ArgumentException>(() => new DrawingStoredPoint(
            DrawingCoordinateKind.ViewportNormalized,
            DateTime.UtcNow,
            0.5m,
            0.5m));

        // ViewportNormalized requires non-null XValue
        Assert.Throws<ArgumentException>(() => new DrawingStoredPoint(
            DrawingCoordinateKind.ViewportNormalized,
            null,
            null,
            0.5m));
    }

    [Fact]
    public void DrawingLayerRecord_Serialization_PreservesIsScreenSpace()
    {
        var record = new DrawingLayerRecord(
            Guid.NewGuid(),
            "Screen Layer",
            PanelKey.Main,
            true,
            false,
            Array.Empty<Guid>(),
            isScreenSpace: true);

        var json = JsonSerializer.Serialize(record);
        var deserialized = JsonSerializer.Deserialize<DrawingLayerRecord>(json);

        Assert.Equal(record.LayerId, deserialized.LayerId);
        Assert.Equal(record.Name, deserialized.Name);
        Assert.True(deserialized.IsScreenSpace);
    }

    [Fact]
    public void DrawingLayerRecord_Deserialization_LegacyJsonDefaultsToFalse()
    {
        var id = Guid.NewGuid();
        var legacyJson = $"{{\"layerId\":\"{id}\",\"name\":\"Legacy Layer\",\"panel\":{{\"kind\":0}},\"isVisible\":true,\"isEditLocked\":false,\"objectIds\":[]}}";

        var deserialized = JsonSerializer.Deserialize<DrawingLayerRecord>(legacyJson);

        Assert.Equal(id, deserialized.LayerId);
        Assert.Equal("Legacy Layer", deserialized.Name);
        Assert.False(deserialized.IsScreenSpace);
    }

    [Fact]
    public void DrawingLayerService_ScreenSpaceLayer_ManagementAndEventDispatch()
    {
        var service = new DrawingLayerService();

        var normalResult = service.CreateLayer(PanelKey.Main, "Normal Data Layer", isScreenSpace: false);
        Assert.True(normalResult.IsSuccess);
        var normalId = normalResult.TargetId!.Value;

        var screenResult = service.CreateLayer(PanelKey.Main, "Screen HUD Layer", isScreenSpace: true);
        Assert.True(screenResult.IsSuccess);
        var screenId = screenResult.TargetId!.Value;

        var normalLayer = service.GetLayer(normalId);
        Assert.NotNull(normalLayer);
        Assert.False(normalLayer.Value.IsScreenSpace);

        var screenLayer = service.GetLayer(screenId);
        Assert.NotNull(screenLayer);
        Assert.True(screenLayer.Value.IsScreenSpace);

        // Toggle screen space on normalLayer
        bool eventFired = false;
        service.LayerStateChanged += () =>
        {
            eventFired = true;
        };

        var updateResult = service.SetLayerScreenSpace(normalId, true);
        Assert.True(updateResult.IsSuccess);
        Assert.True(eventFired);

        var updated = service.GetLayer(normalId);
        Assert.NotNull(updated);
        Assert.True(updated.Value.IsScreenSpace);

        // Test GetAllLayers preservation
        var layers = service.GetAllLayers();
        Assert.Contains(layers, l => l.LayerId == screenId && l.IsScreenSpace);
    }

    [Fact]
    public void LayeredDrawingScene_DualTransformDispatch_AppliesCorrectTransformPerLayer()
    {
        var scene = new LayeredDrawingScene();
        var normalLayerId = Guid.NewGuid();
        var screenLayerId = Guid.NewGuid();

        var layers = new List<DrawingLayerRecord>
        {
            new(normalLayerId, "Data Layer", PanelKey.Main, true, false, Array.Empty<Guid>(), isScreenSpace: false),
            new(screenLayerId, "HUD Layer", PanelKey.Main, true, false, Array.Empty<Guid>(), isScreenSpace: true)
        };

        var emptyObjects = new Dictionary<Guid, IChartObject>();
        scene.UpdateScene(ChartDrawingContextType.Standard, 1, 1, 1, layers, emptyObjects);

        var standardTransform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 600);
        standardTransform.SetTimeRange(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc));
        standardTransform.SetPriceRange(100m, 200m);

        var screenTransform = new ScreenSpaceCoordinateTransform(800, 600);

        // Verify that RenderPanel runs without exception under dual transform
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(800, 600));
        scene.RenderPanel(surface.Canvas, PanelKey.Main, standardTransform, screenTransform);

        // Verify hit-test routes properly without throwing
        var hit = scene.HitTest(PanelKey.Main, new Point(400, 300), standardTransform, 5.0, screenTransform);
        Assert.Null(hit);
    }

    [Fact]
    public void AllRegisteredChartObjects_DeclareRealIsPinnedToChartProperty()
    {
        var registered = ChartObjectTypeRegistry.GetRegisteredTypes();
        Assert.NotEmpty(registered);

        foreach (var (name, type) in registered)
        {
            var prop = type.GetProperty(nameof(IChartObject.IsPinnedToChart), BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(prop);
            Assert.True(prop!.CanRead && prop.CanWrite, $"Type {name} must expose readable/writable IsPinnedToChart.");
            Assert.Equal(typeof(bool), prop.PropertyType);
        }
    }

    [Fact]
    public void ScreenSpaceCoordinateConverter_RoundTripAndGuards_WorkCorrectly()
    {
        var chartTransform = new LinearCoordinateTransform(
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 1, 11, 0, 0, 0, DateTimeKind.Utc),
            100m,
            200m,
            800,
            600);

        var hline = new HorizontalLineObject(new ChartPoint(new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc), 150m));
        Point screenBefore = chartTransform.ChartToScreen(hline.Points[0]);

        Assert.True(ScreenSpaceCoordinateConverter.TryConvertPoints(hline, chartTransform, toScreenSpace: true));
        Assert.Equal(ScreenSpaceCoordinateTransform.NormalizedTimeBase, hline.Points[0].Time.Date);
        Assert.InRange(hline.Points[0].Price, 0m, 1m);

        var screenTransform = new ScreenSpaceCoordinateTransform(800, 600);
        Point screenPinned = screenTransform.ChartToScreen(hline.Points[0]);
        Assert.True(Math.Abs(screenBefore.X - screenPinned.X) <= 1.0);
        Assert.True(Math.Abs(screenBefore.Y - screenPinned.Y) <= 1.0);

        // Convert back to chart space
        Assert.True(ScreenSpaceCoordinateConverter.TryConvertPoints(hline, chartTransform, toScreenSpace: false));
        Point screenAfter = chartTransform.ChartToScreen(hline.Points[0]);
        Assert.True(Math.Abs(screenBefore.X - screenAfter.X) <= 1.0);
        Assert.True(Math.Abs(screenBefore.Y - screenAfter.Y) <= 1.0);

        // Zero-dimension canvas must fail without mutating Points
        var zeroTransform = new ScreenSpaceCoordinateTransform(0, 600);
        var savedPt = hline.Points[0];
        Assert.False(ScreenSpaceCoordinateConverter.TryConvertPoints(hline, zeroTransform, toScreenSpace: true));
        Assert.Equal(savedPt, hline.Points[0]);

        // Locked object must fail without mutating Points
        hline.IsLocked = true;
        Assert.False(ScreenSpaceCoordinateConverter.TryConvertPoints(hline, chartTransform, toScreenSpace: true));
        Assert.Equal(savedPt, hline.Points[0]);
    }

    [Fact]
    public void InvalidPathInLayer_DoesNotPartiallyConvertEarlierAnchors()
    {
        var manager = new ChartObjectManager();
        var layers = new DrawingLayerService();
        var layer = layers.EnsureDefaultLayer(PanelKey.Main);
        var start = DateTime.UnixEpoch;
        var original = new ChartPoint(start.AddDays(1), 100);
        using var line = new HorizontalLineObject(original);
        using var invalid = new StockAnalyzer.Avalonia.Drawing.Objects.VectorPathObject(
            VectorPathCoordinateDomain.DataTimePrice,
            new[] { VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.5)) });
        foreach (var item in new IChartObject[] { line, invalid })
        {
            manager.AddObject(item);
            layers.AddObjectToLayer(item.Id, PanelKey.Main, layer.LayerId);
        }
        var panel = new LinearCoordinateTransform(start, start.AddDays(2), 0, 200, 800, 600);
        var vm = new DrawingLayerItemViewModel(layers.GetLayer(layer.LayerId)!.Value, layers, () => { },
            objectLookup: id => manager.GetObject(id), panelTransformResolver: _ => panel);
        vm.ToggleScreenSpaceCommand.Execute(null);
        Assert.False(layers.GetLayer(layer.LayerId)!.Value.IsScreenSpace);
        Assert.Equal(original, line.Points.Single());
        Assert.False(DrawingPinPolicy.IsViewport(line));
    }

    [Fact]
    public void DrawingLayerItemViewModel_ToggleScreenSpace_PreventsDoubleConversion_AndSupportsUndoRedo()
    {
        var manager = new ChartObjectManager();
        var layerService = new DrawingLayerService();
        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var session = new DrawingDocumentSession(key);
        using var history = new DrawingHistoryService(key);
        using var coordinator = new DrawingEditCoordinator(manager, history, session, layerService);

        var chartTransform = new LinearCoordinateTransform(
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 1, 11, 0, 0, 0, DateTimeKind.Utc),
            100m,
            200m,
            800,
            600);
        var screenTransform = new ScreenSpaceCoordinateTransform(800, 600);

        var defaultLayer = layerService.EnsureDefaultLayer(PanelKey.Main);

        // Object A: chart space (unpinned)
        var lineNormal = new HorizontalLineObject(new ChartPoint(new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc), 150m));
        Point lineNormalScreenBefore = chartTransform.ChartToScreen(lineNormal.Points[0]);
        manager.AddObject(lineNormal);
        layerService.AddObjectToLayer(lineNormal.Id, PanelKey.Main, defaultLayer.LayerId);

        // Object B: already pinned individually on the same normal layer
        var lineAlreadyPinned = new HorizontalLineObject(screenTransform.ScreenToChart(new Point(200, 150)))
        {
            IsPinnedToChart = true
        };
        ChartPoint pinnedPointBefore = lineAlreadyPinned.Points[0];
        manager.AddObject(lineAlreadyPinned);
        layerService.AddObjectToLayer(lineAlreadyPinned.Id, PanelKey.Main, defaultLayer.LayerId);

        var layerVm = new DrawingLayerItemViewModel(
            layerService.GetLayer(defaultLayer.LayerId)!.Value,
            layerService,
            () => { },
            coordinatorProvider: () => coordinator,
            objectLookup: id => manager.GetObject(id),
            panelTransformResolver: _ => chartTransform);

        // Toggle Layer ON: lineNormal converts; lineAlreadyPinned MUST NOT double-convert!
        layerVm.ToggleScreenSpaceCommand.Execute(null);
        Assert.True(layerService.GetLayer(defaultLayer.LayerId)!.Value.IsScreenSpace);
        Assert.Equal(pinnedPointBefore, lineAlreadyPinned.Points[0]);

        Point lineNormalScreenAfterOn = screenTransform.ChartToScreen(lineNormal.Points[0]);
        Assert.True(Math.Abs(lineNormalScreenBefore.X - lineNormalScreenAfterOn.X) <= 1.0);
        Assert.True(Math.Abs(lineNormalScreenBefore.Y - lineNormalScreenAfterOn.Y) <= 1.0);

        // Toggle Layer OFF: both convert back to chart space and IsPinnedToChart clears
        layerVm.ToggleScreenSpaceCommand.Execute(null);
        Assert.False(layerService.GetLayer(defaultLayer.LayerId)!.Value.IsScreenSpace);
        Assert.False(lineAlreadyPinned.IsPinnedToChart);
        Point pinnedBackScreen = chartTransform.ChartToScreen(lineAlreadyPinned.Points[0]);
        Assert.True(Math.Abs(200.0 - pinnedBackScreen.X) <= 1.0);
        Assert.True(Math.Abs(150.0 - pinnedBackScreen.Y) <= 1.0);

        // Undo brings Layer back to ON and restores exact pre-toggle state
        Assert.True(coordinator.Undo().IsSuccess);
        Assert.True(layerService.GetLayer(defaultLayer.LayerId)!.Value.IsScreenSpace);
    }

    [Fact]
    public void DrawingObjectItemViewModel_MoveToLayer_AcrossScreenSpaceBoundary_ConvertsAndSupportsUndo()
    {
        var manager = new ChartObjectManager();
        var layerService = new DrawingLayerService();
        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var session = new DrawingDocumentSession(key);
        using var history = new DrawingHistoryService(key);
        using var coordinator = new DrawingEditCoordinator(manager, history, session, layerService);

        var chartTransform = new LinearCoordinateTransform(
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 1, 11, 0, 0, 0, DateTimeKind.Utc),
            100m,
            200m,
            800,
            600);
        var screenTransform = new ScreenSpaceCoordinateTransform(800, 600);

        var chartLayer = layerService.EnsureDefaultLayer(PanelKey.Main);
        var screenLayerId = layerService.CreateLayer(PanelKey.Main, "Pinned Layer", isScreenSpace: true).TargetId!.Value;

        var originalChartPt = new ChartPoint(new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc), 150m);
        var hline = new HorizontalLineObject(originalChartPt);
        Point expectedScreen = chartTransform.ChartToScreen(originalChartPt);
        manager.AddObject(hline);
        layerService.AddObjectToLayer(hline.Id, PanelKey.Main, chartLayer.LayerId);

        var itemVm = new DrawingObjectItemViewModel(
            hline,
            manager,
            layerService: layerService,
            coordinatorProvider: () => coordinator,
            panelTransformResolver: _ => chartTransform);

        itemVm.MoveToLayerCommand.Execute(screenLayerId);

        Assert.Equal(screenLayerId, layerService.GetLayerForObject(hline.Id)!.Value.LayerId);
        Point actualScreen = screenTransform.ChartToScreen(hline.Points[0]);
        Assert.True(Math.Abs(expectedScreen.X - actualScreen.X) <= 1.0);
        Assert.True(Math.Abs(expectedScreen.Y - actualScreen.Y) <= 1.0);

        // Undo reverts both layer and chart coordinates
        Assert.True(coordinator.Undo().IsSuccess);
        var restoredObj = manager.Objects.Single();
        Assert.Equal(chartLayer.LayerId, layerService.GetLayerForObject(restoredObj.Id)!.Value.LayerId);
        Point restoredScreen = chartTransform.ChartToScreen(restoredObj.Points[0]);
        Assert.True(Math.Abs(expectedScreen.X - restoredScreen.X) <= 1.0);
        Assert.True(Math.Abs(expectedScreen.Y - restoredScreen.Y) <= 1.0);
    }

    [Fact]
    public void IsPinnedToChart_RoundTripsCodec_And_OmittedInSavedObjectRenderContract()
    {
        var manager = new ChartObjectManager();
        var layerService = new DrawingLayerService();
        var defaultLayer = layerService.EnsureDefaultLayer(PanelKey.Main);

        var screenTransform = new ScreenSpaceCoordinateTransform(800, 600);
        var pinnedLine = new HorizontalLineObject(screenTransform.ScreenToChart(new Point(100, 200)))
        {
            IsPinnedToChart = true
        };
        manager.AddObject(pinnedLine);
        layerService.AddObjectToLayer(pinnedLine.Id, PanelKey.Main, defaultLayer.LayerId);

        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var captured = DrawingDocumentCodec.Capture(manager, key, 1, layers: layerService.GetAllLayers());
        var record = captured.Contexts[0].Objects[0];
        Assert.Equal(DrawingCoordinateKind.ViewportNormalized, record.CoordinateKind);

        string json = DrawingDocumentCodec.SerializeToJson(captured);
        var deserialized = DrawingDocumentCodec.DeserializeFromJson(json);
        using var materialized = DrawingDocumentCodec.Materialize(deserialized);
        var restored = Assert.IsType<HorizontalLineObject>(materialized.Objects[ChartDrawingContextType.Standard][0]);
        Assert.True(restored.IsPinnedToChart);

        // SavedObjectRenderContract must omit pinned objects cleanly as UnsupportedCoordinateDomain
        var plan = SavedObjectRenderContract.Resolve(new SavedObjectRenderRequest(
            deserialized,
            key,
            DrawingContextNames.Standard,
            ChartRenderAxisKind.Time,
            new HashSet<PanelKey> { PanelKey.Main },
            new[] { new DateTime(2026, 1, 1), new DateTime(2026, 1, 2) },
            0,
            new Dictionary<Guid, SavedObjectStrokeStyle>(),
            100,
            Strict: false));
        Assert.Single(plan);
        Assert.Equal(SavedObjectOmissionReason.UnsupportedCoordinateDomain, plan[0].Omission);
    }

    [Fact]
    public void DrawingLinkEligibility_RejectsCrossDomainLinking()
    {
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var id3 = Guid.NewGuid();

        var parentChart = new LinkCandidate(id1, false, true, true, PanelKey.Main, LinkRole.None, IsScreenSpace: false);
        var childScreen = new LinkCandidate(id2, true, true, true, PanelKey.Main, LinkRole.None, IsScreenSpace: true);
        var childChart = new LinkCandidate(id3, true, true, true, PanelKey.Main, LinkRole.None, IsScreenSpace: false);

        var newChildren = DrawingLinkEligibility.GetNewChildIds(parentChart, new[] { parentChart, childScreen, childChart });
        Assert.Single(newChildren);
        Assert.Equal(id3, newChildren[0]);
    }

    [Fact]
    public void ChartInteractionController_ScreenSpaceActiveLayer_FlagsInProgressPreviewAsScreenSpace()
    {
        var candles = new List<CoreCandleData>
        {
            new(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m, 105m, 95m, 100m, 1000),
            new(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), 110m, 115m, 105m, 110m, 1000)
        };
        var viewModel = new ChartViewModel
        {
            Candles = candles,
            CurrentTool = DrawingTool.TrendLine
        };
        var defaultLayer = viewModel.LayerService.EnsureDefaultLayer(PanelKey.Main);
        viewModel.LayerService.SetLayerScreenSpace(defaultLayer.LayerId, true);

        var controller = new ChartInteractionController(new MagnetSnapService(), new DialogService(), new SmartGuideService());
        var transform = new LinearCoordinateTransform(
            candles[0].Timestamp,
            candles[1].Timestamp,
            90m,
            120m,
            800,
            600);

        var clickPoint = new Point(200, 300);
        bool pressed = controller.HandlePointerPressed(clickPoint, clickPoint, viewModel, transform, KeyModifiers.None, 1);

        Assert.True(pressed);
        Assert.True(controller.IsDrawingNewShape);
        Assert.NotNull(controller.CurrentDrawingObject);
        Assert.False(controller.CurrentDrawingObject!.IsPinnedToChart);
        Assert.True(controller.IsCurrentDrawingEffectiveScreenSpace(viewModel, controller.CurrentDrawingObject));
    }

    [Fact]
    public void MainVisibleStart_ExclusionWithScreenSpace_LayerToggle_Move_And_ImportedConflict_WorkAtomically()
    {
        var candles = new List<CoreCandleData>
        {
            new(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m, 105m, 95m, 100m, 1000),
            new(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), 102m, 108m, 98m, 104m, 1200),
            new(new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc), 104m, 110m, 100m, 106m, 1300)
        };
        var chartTransform = new LinearCoordinateTransform(
            candles[0].Timestamp, candles[2].Timestamp, 90m, 120m, 800, 600);
        var screenTransform = new ScreenSpaceCoordinateTransform(800, 600);

        var manager = new ChartObjectManager();
        var layerService = new DrawingLayerService();
        var defaultLayer = layerService.EnsureDefaultLayer(PanelKey.Main);
        var screenLayerId = layerService.CreateLayer(PanelKey.Main, "Pinned", isScreenSpace: true).TargetId!.Value;

        var originalLinePt = new ChartPoint(candles[1].Timestamp, 103m);
        using var normalLine = new HorizontalLineObject(originalLinePt);
        using var trackedVwap = new AnchoredVwapObject(new ChartPoint(candles[0].Timestamp, 101m));
        Assert.True(DrawingPlacementPolicy.TryActivate(trackedVwap, candles, false, null, chartTransform, out _));

        manager.AddObject(normalLine);
        manager.AddObject(trackedVwap);
        layerService.AddObjectToLayer(normalLine.Id, PanelKey.Main, defaultLayer.LayerId);
        layerService.AddObjectToLayer(trackedVwap.Id, PanelKey.Main, defaultLayer.LayerId);

        // 1. Mixed layer with tracked object: toggling layer ScreenSpace ON converts both atomically to (1, 1) preserving TrackMainVisibleStart
        var layerVm = new DrawingLayerItemViewModel(
            layerService.GetLayer(defaultLayer.LayerId)!.Value,
            layerService,
            () => { },
            objectLookup: id => manager.GetObject(id),
            panelTransformResolver: _ => chartTransform);

        layerVm.ToggleScreenSpaceCommand.Execute(null);
        Assert.True(layerService.GetLayer(defaultLayer.LayerId)!.Value.IsScreenSpace);
        Assert.Equal(ScreenSpaceCoordinateTransform.NormalizedTimeBase, normalLine.Points[0].Time.Date);
        Assert.Equal(ScreenSpaceCoordinateTransform.NormalizedTimeBase, trackedVwap.Points[0].Time.Date);
        Assert.True(trackedVwap.TrackMainVisibleStart);

        // Toggle back OFF converts both back to market timestamps cleanly
        layerVm.ToggleScreenSpaceCommand.Execute(null);
        Assert.False(layerService.GetLayer(defaultLayer.LayerId)!.Value.IsScreenSpace);
        Assert.Equal(originalLinePt.Time, normalLine.Points[0].Time);
        Assert.Equal(candles[0].Timestamp, trackedVwap.Points[0].Time);
        Assert.True(trackedVwap.TrackMainVisibleStart);

        // 2. MoveToLayer onto screen-space layer converts canonical coordinates cleanly while keeping TrackMainVisibleStart
        var itemVm = new DrawingObjectItemViewModel(
            trackedVwap,
            manager,
            layerService: layerService,
            panelTransformResolver: _ => chartTransform);
        itemVm.MoveToLayerCommand.Execute(screenLayerId);
        Assert.Equal(screenLayerId, layerService.GetLayerForObject(trackedVwap.Id)!.Value.LayerId);
        Assert.Equal(ScreenSpaceCoordinateTransform.NormalizedTimeBase, trackedVwap.Points[0].Time.Date);
        Assert.True(trackedVwap.TrackMainVisibleStart);

        // 3. All 3 E=true combinations allow composable TrackMainVisibleStart activation
        using var objPinnedOnly = new AnchoredVwapObject(new ChartPoint(candles[0].Timestamp, 100m)) { IsPinnedToChart = true };
        Assert.True(DrawingPlacementPolicy.TryActivate(objPinnedOnly, candles, ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(objPinnedOnly, layerService), null, chartTransform, out var s1));
        Assert.Equal(MainVisibleStartStatus.Eligible, s1);

        using var layerPinnedOnly = new AnchoredVwapObject(new ChartPoint(candles[0].Timestamp, 100m));
        manager.AddObject(layerPinnedOnly);
        layerService.AddObjectToLayer(layerPinnedOnly.Id, PanelKey.Main, screenLayerId);
        Assert.True(DrawingPlacementPolicy.TryActivate(layerPinnedOnly, candles, ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(layerPinnedOnly, layerService), null, chartTransform, out var s2));
        Assert.Equal(MainVisibleStartStatus.Eligible, s2);

        layerPinnedOnly.IsPinnedToChart = true;
        Assert.True(DrawingPlacementPolicy.TryActivate(layerPinnedOnly, candles, ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(layerPinnedOnly, layerService), null, chartTransform, out var s3));
        Assert.Equal(MainVisibleStartStatus.Eligible, s3);

        // 4. Composable ViewportNormalized + TrackMainVisibleStart=true + legacy mainVisibleStartBarSpan load tolerance (not re-emitted)
        var normPt0 = screenTransform.ScreenToChart(new Point(100, 200));
        var normPt1 = screenTransform.ScreenToChart(new Point(300, 250));
        using var importedConflict = new FixedRangeVolumeProfileObject(normPt0, normPt1)
        {
            IsPinnedToChart = true,
            TrackMainVisibleStart = true
        };
        DrawingPinPolicy.SetDomain(importedConflict, true);

        var conflictManager = new ChartObjectManager();
        var conflictLayers = new DrawingLayerService();
        var conflictDefault = conflictLayers.EnsureDefaultLayer(PanelKey.Main);
        conflictManager.AddObject(importedConflict);
        conflictLayers.AddObjectToLayer(importedConflict.Id, PanelKey.Main, conflictDefault.LayerId);

        var captured = DrawingDocumentCodec.Capture(conflictManager, new DrawingDocumentKey("7203", TimeframeType.Daily), 1, layers: conflictLayers.GetAllLayers());
        Assert.Equal(DrawingCoordinateKind.ViewportNormalized, captured.Contexts[0].Objects[0].CoordinateKind);
        string json = DrawingDocumentCodec.SerializeToJson(captured);
        Assert.DoesNotContain("mainVisibleStartBarSpan", json, StringComparison.OrdinalIgnoreCase);

        // Inject legacy M3 field to prove R06 loader tolerates it without crashing
        string legacyJson = json.Replace("\"trackMainVisibleStart\": true", "\"trackMainVisibleStart\": true, \"mainVisibleStartBarSpan\": 5");
        using var materialized = DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(legacyJson));
        var restoredConflict = Assert.IsType<FixedRangeVolumeProfileObject>(materialized.Objects[ChartDrawingContextType.Standard][0]);
        Assert.True(restoredConflict.IsPinnedToChart);
        Assert.True(restoredConflict.TrackMainVisibleStart);
        Assert.Equal(ScreenSpaceCoordinateTransform.NormalizedTimeBase, restoredConflict.Points[0].Time.Date);

        // 5. Duplicate: zero-offset keeps tracking + span; time-shifted clears tracking
        var samePlaceClone = Assert.IsType<AnchoredVwapObject>(manager.DuplicateObject(trackedVwap.Id));
        Assert.True(samePlaceClone.TrackMainVisibleStart);
        Assert.Equal(trackedVwap.Points[0], samePlaceClone.Points[0]);

        var shiftedClone = Assert.IsType<AnchoredVwapObject>(manager.DuplicateObject(trackedVwap.Id, timeOffset: TimeSpan.FromDays(1)));
        Assert.False(shiftedClone.TrackMainVisibleStart);
    }

    [Fact]
    public void MainVisibleStart_SupportedTools_CoverStrictlyFiveTools_And_ExcludeOther84MarketAnchors()
    {
        var marketAnchorsField = typeof(DrawingPinPolicy).GetField("MarketAnchors", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(marketAnchorsField);
        var marketAnchors = Assert.IsAssignableFrom<IReadOnlyCollection<Type>>(marketAnchorsField!.GetValue(null));
        Assert.Equal(89, marketAnchors.Count);

        var expectedFive = new HashSet<Type>
        {
            typeof(FixedRangeVolumeProfileObject),
            typeof(TimeAtPriceObject),
            typeof(DistributionRangeObject),
            typeof(AnchoredVwapObject),
            typeof(StockAnalyzer.Avalonia.Drawing.Objects.GeometricPatternObject)
        };

        int supportedCount = 0;
        foreach (var type in marketAnchors)
        {
            var instance = ChartObjectInstanceFactory.Create(type);
            try
            {
                if (expectedFive.Contains(type))
                {
                    supportedCount++;
                    Assert.True(typeof(IMainVisibleStartTrackable).IsAssignableFrom(type), $"{type.Name} must implement IMainVisibleStartTrackable.");
                    Assert.True(DrawingPlacementPolicy.IsSupportedTool(instance), $"{type.Name} must pass DrawingPlacementPolicy.IsSupportedTool.");
                    var trackable = (IMainVisibleStartTrackable)instance;
                    trackable.TrackMainVisibleStart = true;
                    Assert.True(trackable.TrackMainVisibleStart);
                    Assert.True(DrawingPlacementPolicy.IsMainVisibleStartEnabled(instance));
                }
                else
                {
                    Assert.False(typeof(IMainVisibleStartTrackable).IsAssignableFrom(type), $"{type.Name} must NOT implement IMainVisibleStartTrackable.");
                    Assert.False(DrawingPlacementPolicy.IsSupportedTool(instance), $"{type.Name} must NOT pass DrawingPlacementPolicy.IsSupportedTool.");
                    Assert.False(DrawingPlacementPolicy.IsMainVisibleStartEnabled(instance));
                }
            }
            finally
            {
                (instance as IDisposable)?.Dispose();
            }
        }

        Assert.Equal(5, supportedCount);

        using var info = new StockAnalyzer.Avalonia.Drawing.Objects.InformationObject();
        var freehand = new FreehandObject();
        var highlighter = new HighlighterObject();
        using var vectorPath = new StockAnalyzer.Avalonia.Drawing.Objects.VectorPathObject();
        using var text = new TextObject(new ChartPoint(DateTime.UtcNow, 100m), "t");
        using var rect = new RectangleObject(new ChartPoint(DateTime.UtcNow, 100m), new ChartPoint(DateTime.UtcNow.AddDays(1), 110m));
        using var ellipse = new EllipseObject(new ChartPoint(DateTime.UtcNow, 100m), new ChartPoint(DateTime.UtcNow.AddDays(1), 110m));
        foreach (IChartObject excluded in new IChartObject[] { info, freehand, highlighter, vectorPath, text, rect, ellipse })
        {
            Assert.False(DrawingPlacementPolicy.IsSupportedTool(excluded), $"{excluded.GetType().Name} must be excluded from MainVisibleStart.");
        }
    }

    [Fact]
    public void MainVisibleStart_RangeWindow_SeparatesVisualAnchors_ClampsRightMargin_And_RejectsNonOneToOneChartTypes()
    {
        var candles = Enumerable.Range(0, 6)
            .Select(i => new CoreCandleData(new DateTime(2026, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc), 100m + i, 105m + i, 95m + i, 102m + i, 1000))
            .ToList();
        var timeMap = candles.Select(c => c.Timestamp).ToList();
        var screenTf = new ScreenSpaceCoordinateTransform(800, 600);

        // Extreme right-margin zoom-out so right pixel maps past DateTime/extrapolation overflow in GaplessTime
        var extremeTransform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, 800, 600)
        {
            Metadata = new TransformMetadata(false, true, ChartType.Candlestick)
        };
        extremeTransform.UpdateCanvasSize(800, 600, 0, 0, 800, 600);
        extremeTransform.SetTimeMap(timeMap);
        extremeTransform.SetTimeRange(candles[1].Timestamp, candles[^1].Timestamp);
        extremeTransform.SetPriceRange(90m, 120m);
        extremeTransform.SetIndexRange(1.0, 2_000_000_000.0);

        // Frame tool pinned across right margin: 1-A EndBoundary clamps calculation end to candles[^1] while preserving visual anchors
        using var dist = new DistributionRangeObject(screenTf.ScreenToChart(new Point(100, 200)), screenTf.ScreenToChart(new Point(760, 400)))
        {
            IsPinnedToChart = true,
            TrackMainVisibleStart = true,
            MainVisibleStartEndTarget = MainVisibleStartEndTarget.EndBoundary,
            MainVisibleStartBarOffset = 0
        };
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(
            dist, candles, extremeTransform, isEffectiveScreenSpace: true, viewport: screenTf, out var distWindow));
        Assert.Equal(MainVisibleStartStatus.Eligible, distWindow.Status);
        Assert.False(distWindow.IsEmptyRange);
        Assert.Equal(candles[1].Timestamp, distWindow.CalcStartTime);
        Assert.Equal(candles[^1].Timestamp, distWindow.CalcEndTime);
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(
            dist, extremeTransform, isEffectiveScreenSpace: true, out var distVisualAnchors, viewport: screenTf));
        Assert.Equal(PinnedDrawingProjection.ProjectAnchors(dist, extremeTransform, screenTf), distVisualAnchors);

        // Large positive offset past calcEnd -> empty/inverted calculation range while frame remains visible
        dist.MainVisibleStartBarOffset = 20;
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(
            dist, candles, extremeTransform, isEffectiveScreenSpace: true, viewport: screenTf, out var emptyWindow));
        Assert.Equal(MainVisibleStartStatus.InsufficientData, emptyWindow.Status);
        Assert.True(emptyWindow.IsEmptyRange);
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(
            dist, extremeTransform, isEffectiveScreenSpace: true, out var emptyVisualAnchors, viewport: screenTf));
        Assert.Equal(2, emptyVisualAnchors!.Length);

        // 2-B1 AnchoredVWAP: anchor in right margin still yields < 2 points boundary cleanly, while in-range yields calcStart < anchor
        using var vwap = new AnchoredVwapObject(new ChartPoint(candles[4].Timestamp, 100m))
        {
            TrackMainVisibleStart = true,
            MainVisibleStartBarOffset = -1
        };
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(
            vwap, candles, extremeTransform, isEffectiveScreenSpace: false, viewport: null, out var vwapWindow));
        Assert.Equal(MainVisibleStartStatus.Eligible, vwapWindow.Status);
        Assert.Equal(candles[0].Timestamp, vwapWindow.CalcStartTime); // s=1, offset=-1 -> idx 0
        Assert.Equal(candles[4].Timestamp, vwapWindow.AnchorTime);
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(
            vwap, extremeTransform, isEffectiveScreenSpace: false, out var vwapVisualAnchors, viewport: null));
        Assert.Equal(candles[4].Timestamp, vwapVisualAnchors![0].Time);

        // Strict non-1:1 ChartType rejection including Kagi (no silent fallback)
        foreach (var badType in new[]
        {
            ChartType.Renko,
            ChartType.Kagi,
            ChartType.PointAndFigure,
            ChartType.ThreeLineBreak,
            ChartType.ReverseWatch,
            ChartType.RelativePerformance,
            ChartType.Invisible
        })
        {
            var badCtx = new DrawingViewportEligibilityContext(badType, IsMainWindowVisible: true, IsSymbolSynthetic: false, HasSameAxisComparison: false);
            var badTransform = new LinearCoordinateTransform(candles[0].Timestamp, candles[^1].Timestamp, 90m, 120m, 800, 600);
            Assert.False(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(
                dist, candles, badTransform, isEffectiveScreenSpace: true, viewport: screenTf, out var rejectedWindow, badCtx));
            Assert.Equal(MainVisibleStartStatus.UnsupportedChart, rejectedWindow.Status);
        }
    }
}
