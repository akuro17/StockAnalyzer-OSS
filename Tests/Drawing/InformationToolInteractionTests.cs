using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using Avalonia.Media;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;

namespace StockAnalyzer.Tests.Drawing;

public class InformationToolInteractionTests
{
    [Fact]
    public void DrawingToolCategoryService_CursorsCategory_ContainsInformationTool()
    {
        var categories = DrawingToolCategoryService.GetCategories();
        var cursorsCategory = categories.FirstOrDefault(c => c.NameKey == "DrawCat_Cursors");

        Assert.NotNull(cursorsCategory);
        var toolInfo = cursorsCategory.Tools.FirstOrDefault(t => t.Tool == DrawingTool.Information);

        Assert.NotNull(toolInfo);
        Assert.Equal("\u2139\uFE0F", toolInfo.Icon);
        Assert.Equal("DrawTool_Information", toolInfo.NameKey);
    }

    [Fact]
    public void ChartObjectManager_InformationObject_ProvidesO1CachedAccess()
    {
        var manager = new ChartObjectManager();
        Assert.Null(manager.InformationObject);

        using var infoObj1 = new InformationObject();
        infoObj1.Points.Add(new ChartPoint(new DateTime(2026, 1, 1), 100m));

        bool added1 = manager.AddObject(infoObj1);
        Assert.True(added1);
        Assert.Same(infoObj1, manager.InformationObject);

        // Attempting to add a second InformationObject is rejected
        using var infoObj2 = new InformationObject();
        infoObj2.Points.Add(new ChartPoint(new DateTime(2026, 1, 2), 110m));

        bool added2 = manager.AddObject(infoObj2);
        Assert.False(added2);
        Assert.Same(infoObj1, manager.InformationObject);

        // Removing the object clears the cached property
        bool removed = manager.RemoveObject(infoObj1.Id);
        Assert.True(removed);
        Assert.Null(manager.InformationObject);
    }

    [Fact]
    public void ChartObjectManager_AddInformationObject_EnforcesSingleInstance()
    {
        var manager = new ChartObjectManager();
        using var infoObj1 = new InformationObject();
        infoObj1.Points.Add(new ChartPoint(new DateTime(2026, 1, 1), 100m));

        bool added1 = manager.AddObject(infoObj1);
        Assert.True(added1);
        Assert.Single(manager.Objects);
        Assert.Equal(ChartObjectType.Information, manager.Objects[0].Type);

        // Adding a second InformationObject must be rejected (|S| <= 1)
        using var infoObj2 = new InformationObject();
        infoObj2.Points.Add(new ChartPoint(new DateTime(2026, 1, 2), 110m));

        bool added2 = manager.AddObject(infoObj2);
        Assert.False(added2);
        Assert.Single(manager.Objects);
        Assert.Same(infoObj1, manager.Objects[0]);

        // Removing the first object permits adding a new one
        bool removed = manager.RemoveObject(infoObj1.Id);
        Assert.True(removed);
        Assert.Empty(manager.Objects);

        bool addedAgain = manager.AddObject(infoObj2);
        Assert.True(addedAgain);
        Assert.Single(manager.Objects);
        Assert.Same(infoObj2, manager.Objects[0]);
    }

    [Fact]
    public void InformationObject_IndividualProperties_DefaultsAndOverrides()
    {
        using var infoObj = new InformationObject();

        Assert.Equal(ChartObjectType.Information, infoObj.Type);
        Assert.Equal(1.0, infoObj.Thickness);
        Assert.Equal(10, infoObj.FillOpacity);
        Assert.False(infoObj.HasCustomFillColor);
        Assert.False(infoObj.HasCustomFontColor);
        Assert.False(infoObj.HasCustomFontSize);

        // Verify custom individual overrides
        infoObj.Color = Colors.Magenta;
        infoObj.Thickness = 2.5;
        infoObj.FillColor = Colors.DarkSlateGray;
        infoObj.FillOpacity = 80;
        infoObj.FontColor = Colors.LightGoldenrodYellow;
        infoObj.FontSize = 14.5;

        Assert.Equal(Colors.Magenta, infoObj.Color);
        Assert.Equal(2.5, infoObj.Thickness);
        Assert.Equal(Colors.DarkSlateGray, infoObj.FillColor);
        Assert.True(infoObj.HasCustomFillColor);
        Assert.Equal(80, infoObj.FillOpacity);
        Assert.Equal(Colors.LightGoldenrodYellow, infoObj.FontColor);
        Assert.True(infoObj.HasCustomFontColor);
        Assert.Equal(14.5, infoObj.FontSize);
        Assert.True(infoObj.HasCustomFontSize);
    }

    [Fact]
    public void InformationSettingsPanelDefinition_CanHandle_MatchesInformationObjectOnly()
    {
        var definition = new InformationSettingsPanelDefinition();
        using var infoObj = new InformationObject();
        using var otherObj = new AngleObject(new ChartPoint(DateTime.Now, 100m), new ChartPoint(DateTime.Now, 110m));

        Assert.True(definition.CanHandle(infoObj));
        Assert.False(definition.CanHandle(otherObj));
    }

    [Fact]
    public void InformationObject_HitTest_DetectsCardBoundsAndAnchorMarker()
    {
        using var infoObj = new InformationObject();
        var point = new ChartPoint(new DateTime(2026, 1, 1), 100m);
        infoObj.Points.Add(point);

        // Simulate rendered card bounds at top-left [10, 10, 210, 160]
        infoObj.LastRenderedBounds = new global::Avalonia.Rect(10, 10, 200, 150);

        var transform = new LinearCoordinateTransform(new DateTime(2026, 1, 1), new DateTime(2026, 1, 10), 50m, 150m, 800, 600);

        // 1. Inside card bounds -> Hit
        Assert.True(infoObj.HitTest(new global::Avalonia.Point(50, 50), transform));

        // 2. Far outside card and anchor -> Miss
        Assert.False(infoObj.HitTest(new global::Avalonia.Point(700, 500), transform));

        // 3. Near anchor point -> Hit
        var anchorScreen = transform.ChartToScreen(point);
        Assert.True(infoObj.HitTest(new global::Avalonia.Point(anchorScreen.X + 2, anchorScreen.Y + 2), transform));

        // 4. Hidden object -> Always miss
        infoObj.IsVisible = false;
        Assert.False(infoObj.HitTest(new global::Avalonia.Point(50, 50), transform));
    }

    [Fact]
    public void LayersPanel_DisplayName_ResolvesCorrectlyForInformationObject()
    {
        using var infoObj = new InformationObject();
        string name = DrawingObjectDisplayNameHelper.GetDisplayName(infoObj);
        Assert.False(string.IsNullOrWhiteSpace(name));

        // When CustomName is specified, it takes priority
        infoObj.CustomName = "Custom Info Badge";
        Assert.Equal("Custom Info Badge", DrawingObjectDisplayNameHelper.GetDisplayName(infoObj));
    }

    [Fact]
    public void InformationObject_DrawGeometry_RendersAtAnchorAndInitializesFallbackOnlyWhenEmpty()
    {
        using var bitmap = new SkiaSharp.SKBitmap(800, 600);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        var transform = new LinearCoordinateTransform(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31),
            0m, 200m,
            800, 600);

        using var infoObj = new InformationObject();
        var time = new DateTime(2026, 1, 15);
        infoObj.Snapshot = new ChartInformationSnapshot(time, null, Array.Empty<IndicatorInformationItem>(), Array.Empty<DrawingInformationItem>());

        // When Points is empty, first render initializes a default fallback point once
        Assert.Empty(infoObj.Points);
        infoObj.Render(canvas, transform);
        canvas.Flush();
        Assert.Single(infoObj.Points);

        // When Points[0] is explicitly placed at a custom anchor, DrawGeometry must preserve it (no forced top-left overwrite)
        var customPoint = new ChartPoint(new DateTime(2026, 1, 20), 100m);
        infoObj.Points[0] = customPoint;
        infoObj.IsPinnedToChart = false;
        infoObj.Render(canvas, transform);
        canvas.Flush();

        Assert.Single(infoObj.Points);
        Assert.Equal(customPoint, infoObj.Points[0]);
        var expectedScreen = transform.ChartToScreen(customPoint);
        Assert.True(Math.Abs(expectedScreen.X - infoObj.LastRenderedBounds.X) < 1.0);
        Assert.True(Math.Abs(expectedScreen.Y - infoObj.LastRenderedBounds.Y) < 1.0);
    }

    [Fact]
    public void InformationObject_IsSelected_PreservesConfiguredColor()
    {
        using var infoObj = new InformationObject();
        infoObj.Color = Colors.DarkOrange;

        // Changing selection state to true
        infoObj.IsSelected = true;

        Assert.Equal(Colors.DarkOrange, infoObj.Color);
        Assert.Equal(new SkiaSharp.SKColor(Colors.DarkOrange.R, Colors.DarkOrange.G, Colors.DarkOrange.B, Colors.DarkOrange.A), infoObj.SkiaColor);
    }

    [Fact]
    public void InformationObject_Translate_UpdatesAnchorAndClearsSymbolSwitchClamp()
    {
        using var infoObj = new InformationObject();
        var originalPoint = new ChartPoint(new DateTime(2026, 1, 1), 100m);
        infoObj.Points.Add(originalPoint);
        infoObj.ClampToViewportOnSymbolSwitch = true;

        infoObj.Translate(TimeSpan.FromDays(5), 50m);

        Assert.Single(infoObj.Points);
        Assert.Equal(originalPoint.Time.AddDays(5), infoObj.Points[0].Time);
        Assert.Equal(150m, infoObj.Points[0].Price);
        Assert.False(infoObj.ClampToViewportOnSymbolSwitch);
    }

    [Fact]
    public void InformationObject_Render_ZeroOpacity_RendersCleanly()
    {
        using var bitmap = new SkiaSharp.SKBitmap(800, 600);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        var transform = new LinearCoordinateTransform(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31),
            0m, 200m,
            800, 600);

        using var infoObj = new InformationObject();
        infoObj.FillOpacity = 0;
        var time = new DateTime(2026, 1, 15);
        var candle = new CandleInformation("2026/01/15", "100.000", "105.000", "99.000", "104.000", "1,000", "+4.000", "+4.00%", StockAnalyzer.Core.Theme.ThemeColors.Dark.SemanticPlus);
        infoObj.Snapshot = new ChartInformationSnapshot(time, candle, Array.Empty<IndicatorInformationItem>(), Array.Empty<DrawingInformationItem>());

        infoObj.Render(canvas, transform);
        canvas.Flush();

        Assert.True(infoObj.LastRenderedBounds.Width > 0);
        Assert.True(infoObj.LastRenderedBounds.Height > 0);
    }

    [Fact]
    public void InformationObject_DrawingDocumentCodec_CaptureAndSerialize_ExcludesEphemeralProperties()
    {
        var manager = new ChartObjectManager();
        using var infoObj = new InformationObject();
        infoObj.Points.Add(new ChartPoint(new DateTime(2026, 1, 1), 100m));
        var time = new DateTime(2026, 1, 15);
        var candle = new CandleInformation("2026/01/15", "100.000", "105.000", "99.000", "104.000", "1,000", "+4.000", "+4.00%", StockAnalyzer.Core.Theme.ThemeColors.Dark.SemanticPlus);
        infoObj.Snapshot = new ChartInformationSnapshot(time, candle, Array.Empty<IndicatorInformationItem>(), Array.Empty<DrawingInformationItem>());

        manager.AddObject(infoObj);

        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var state = DrawingDocumentCodec.Capture(manager, key, revision: 1);
        string json = DrawingDocumentCodec.SerializeToJson(state);

        Assert.NotNull(json);
        Assert.DoesNotContain("\"snapshot\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"lastRenderedBounds\"", json, StringComparison.OrdinalIgnoreCase);

        // Deserialization and Materialization should succeed without unrecognized parameter errors
        var deserialized = DrawingDocumentCodec.DeserializeFromJson(json);
        using var doc = DrawingDocumentCodec.Materialize(deserialized);
        Assert.Single(doc.Objects[ChartDrawingContextType.Standard]);
        var restoredInfo = Assert.IsType<InformationObject>(doc.Objects[ChartDrawingContextType.Standard][0]);
        Assert.Null(restoredInfo.Snapshot);
    }

    [Fact]
    public void InformationObject_DrawingEditCoordinator_ExecuteEdit_DoesNotThrow()
    {
        var manager = new ChartObjectManager();
        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var session = new DrawingDocumentSession(key);
        using var history = new DrawingHistoryService(key);
        using var coordinator = new DrawingEditCoordinator(manager, history, session);

        var infoObj = new InformationObject();
        infoObj.Snapshot = new ChartInformationSnapshot(
            new DateTime(2026, 1, 15),
            new CandleInformation("2026/01/15", "100.000", "105.000", "99.000", "104.000", "1,000", "+4.000", "+4.00%", StockAnalyzer.Core.Theme.ThemeColors.Dark.SemanticPlus),
            Array.Empty<IndicatorInformationItem>(),
            Array.Empty<DrawingInformationItem>()
        );

        // Simulates the exact call in ChartInteractionController when placing the Information tool
        var result = coordinator.ExecuteEdit(DrawingOperationKind.Add, () =>
        {
            manager.AddObject(infoObj);
            manager.SelectObject(infoObj.Id);
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(1, coordinator.UndoCount);
        Assert.Same(infoObj, manager.InformationObject);

        // Undo
        var undoResult = coordinator.Undo();
        Assert.True(undoResult.IsSuccess);
        Assert.Null(manager.InformationObject);

        // Redo
        var redoResult = coordinator.Redo();
        Assert.True(redoResult.IsSuccess);
        Assert.NotNull(manager.InformationObject);
    }

    [Fact]
    public void InformationObject_DrawingEditCoordinator_Cancel_PreservesSnapshot()
    {
        var manager = new ChartObjectManager();
        var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
        var session = new DrawingDocumentSession(key);
        using var history = new DrawingHistoryService(key);
        using var coordinator = new DrawingEditCoordinator(manager, history, session);

        var infoObj = new InformationObject();
        var originalSnapshot = new ChartInformationSnapshot(
            new DateTime(2026, 1, 15),
            new CandleInformation("2026/01/15", "100.000", "105.000", "99.000", "104.000", "1,000", "+4.000", "+4.00%", StockAnalyzer.Core.Theme.ThemeColors.Dark.SemanticPlus),
            Array.Empty<IndicatorInformationItem>(),
            Array.Empty<DrawingInformationItem>()
        );
        infoObj.Snapshot = originalSnapshot;

        coordinator.ExecuteEdit(DrawingOperationKind.Add, () =>
        {
            manager.AddObject(infoObj);
        });

        // Simulate beginning a Move drag operation (as happens on double-tap) then cancelling it
        var begin = coordinator.BeginEdit(DrawingOperationKind.Move);
        Assert.True(begin.IsSuccess);

        coordinator.Cancel(begin.Token);

        // After cancel and state restoration, manager.InformationObject must retain the non-null Snapshot
        Assert.NotNull(manager.InformationObject);
        Assert.NotNull(manager.InformationObject.Snapshot);
        Assert.Same(originalSnapshot, manager.InformationObject.Snapshot);
    }

    [Fact]
    public void InformationObject_LayoutEngine_ExplicitLineBreaks_NoAutoWrap_AndEmptySlotSuppression()
    {
        using var bitmap = new SkiaSharp.SKBitmap(1200, 600);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        var transform = new ScreenSpaceCoordinateTransform(1200, 600);

        var time = new DateTime(2026, 1, 15);
        var candle = new CandleInformation("2026/01/15", "100.000", "105.000", "99.000", "104.000", "1,000", "+4.000", "+4.00%", StockAnalyzer.Core.Theme.ThemeColors.Dark.SemanticPlus);
        var snapshot = new ChartInformationSnapshot(time, candle, Array.Empty<IndicatorInformationItem>(), Array.Empty<DrawingInformationItem>(), Symbol: "7203");

        using var infoObj = new InformationObject();
        infoObj.Points.Add(transform.ScreenToChart(new global::Avalonia.Point(20, 20)));
        infoObj.Snapshot = snapshot;

        // 1. No LineBreak items -> everything flows on a single horizontal line (plus empty Indicators/Drawings suppressed!)
        infoObj.LayoutItems = new System.Collections.Generic.List<InformationLayoutItemRecord>
        {
            InformationFieldCatalog.Field(InformationFieldCatalog.Symbol),
            InformationFieldCatalog.Field(InformationFieldCatalog.Open),
            InformationFieldCatalog.Field(InformationFieldCatalog.High),
            InformationFieldCatalog.Field(InformationFieldCatalog.Indicators),
            InformationFieldCatalog.Field(InformationFieldCatalog.Drawings)
        };
        infoObj.Render(canvas, transform);
        canvas.Flush();
        double singleLineHeight = infoObj.LastRenderedBounds.Height;
        double singleLineWidth = infoObj.LastRenderedBounds.Width;

        // 2. Insert 1 explicit LineBreak between Open and High -> height increases by 1 lineHeight, width shrinks
        infoObj.LayoutItems = new System.Collections.Generic.List<InformationLayoutItemRecord>
        {
            InformationFieldCatalog.Field(InformationFieldCatalog.Symbol),
            InformationFieldCatalog.Field(InformationFieldCatalog.Open),
            InformationFieldCatalog.LineBreak(),
            InformationFieldCatalog.Field(InformationFieldCatalog.High),
            InformationFieldCatalog.Field(InformationFieldCatalog.Indicators),
            InformationFieldCatalog.Field(InformationFieldCatalog.Drawings)
        };
        infoObj.Render(canvas, transform);
        canvas.Flush();
        double twoLineHeight = infoObj.LastRenderedBounds.Height;
        Assert.True(twoLineHeight > singleLineHeight);
        Assert.True(infoObj.LastRenderedBounds.Width <= singleLineWidth);

        // 3. Consecutive LineBreak adds an explicit spacer line
        infoObj.LayoutItems = new System.Collections.Generic.List<InformationLayoutItemRecord>
        {
            InformationFieldCatalog.Field(InformationFieldCatalog.Symbol),
            InformationFieldCatalog.LineBreak(),
            InformationFieldCatalog.LineBreak(),
            InformationFieldCatalog.Field(InformationFieldCatalog.High)
        };
        infoObj.Render(canvas, transform);
        canvas.Flush();
        Assert.True(infoObj.LastRenderedBounds.Height > twoLineHeight);
    }

    [Fact]
    public void InformationObject_Slots_VerticalDefault_Vs_HorizontalMode()
    {
        using var bitmap = new SkiaSharp.SKBitmap(1200, 600);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        var transform = new ScreenSpaceCoordinateTransform(1200, 600);

        var indicators = new[]
        {
            new IndicatorInformationItem("SMA(20)", "100.000", IndicatorColor.FromRgb(255, 0, 0)),
            new IndicatorInformationItem("EMA(50)", "102.000", IndicatorColor.FromRgb(0, 255, 0)),
            new IndicatorInformationItem("RSI(14)", "55.000", IndicatorColor.FromRgb(0, 0, 255))
        };
        var snapshot = new ChartInformationSnapshot(new DateTime(2026, 1, 15), null, indicators, Array.Empty<DrawingInformationItem>());

        using var infoObj = new InformationObject();
        infoObj.Points.Add(transform.ScreenToChart(new global::Avalonia.Point(20, 20)));
        infoObj.LayoutItems = new System.Collections.Generic.List<InformationLayoutItemRecord>
        {
            InformationFieldCatalog.Field(InformationFieldCatalog.Indicators)
        };
        infoObj.Snapshot = snapshot;

        // Default is Vertical (3 rows)
        Assert.Equal(InformationSlotLayoutMode.Vertical, infoObj.IndicatorsSlotMode);
        infoObj.Render(canvas, transform);
        canvas.Flush();
        double verticalHeight = infoObj.LastRenderedBounds.Height;
        double verticalWidth = infoObj.LastRenderedBounds.Width;

        // Horizontal (1 row, wider)
        infoObj.IndicatorsSlotMode = InformationSlotLayoutMode.Horizontal;
        infoObj.Render(canvas, transform);
        canvas.Flush();
        Assert.True(infoObj.LastRenderedBounds.Height < verticalHeight);
        Assert.True(infoObj.LastRenderedBounds.Width > verticalWidth);
    }

    [Fact]
    public void InformationObject_ClampToViewportOnSymbolSwitch_ClampsWithoutMutatingPoints()
    {
        using var bitmap = new SkiaSharp.SKBitmap(800, 600);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        var newSymbolTransform = new LinearCoordinateTransform(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31),
            1000m, 2000m,
            800, 600);

        using var infoObj = new InformationObject { IsPinnedToChart = false };
        var offRangeAnchor = new ChartPoint(new DateTime(2026, 1, 15), 100m); // Far below [1000, 2000]
        infoObj.Points.Add(offRangeAnchor);
        infoObj.ClampToViewportOnSymbolSwitch = true;
        infoObj.Snapshot = new ChartInformationSnapshot(new DateTime(2026, 1, 15), null, Array.Empty<IndicatorInformationItem>(), Array.Empty<DrawingInformationItem>(), Symbol: "9984");

        infoObj.Render(canvas, newSymbolTransform);
        canvas.Flush();

        // Points[0] must NOT be overwritten, yet rendered bounds must stay inside [0, 800] x [0, 600]
        Assert.Equal(offRangeAnchor, infoObj.Points[0]);
        Assert.True(infoObj.LastRenderedBounds.Y >= 0 && infoObj.LastRenderedBounds.Bottom <= 600);
    }

    [Fact]
    public void InformationObject_HudSettings_RoundTrip_PreservesBreaksAndNullColors()
    {
        using var infoObj = new InformationObject
        {
            IsPinnedToChart = false,
            IndicatorsSlotMode = InformationSlotLayoutMode.Horizontal,
            DrawingsSlotMode = InformationSlotLayoutMode.Vertical,
            FillOpacity = 42,
            BorderOpacity = 25,
            FontSize = 15.0
        };
        infoObj.Points.Add(new ChartPoint(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), 500m));

        var customField = InformationFieldCatalog.Field(InformationFieldCatalog.Close);
        customField.CustomFontColorArgb = Colors.Yellow.ToUInt32();
        var inheritedField = InformationFieldCatalog.Field(InformationFieldCatalog.Change);
        inheritedField.CustomFontColorArgb = null;

        infoObj.LayoutItems = new System.Collections.Generic.List<InformationLayoutItemRecord>
        {
            customField,
            InformationFieldCatalog.LineBreak(),
            inheritedField
        };

        var hud = infoObj.ToHudSettings();
        using var restored = InformationObject.FromHudSettings(hud);

        Assert.False(restored.IsPinnedToChart);
        Assert.False(restored.HasCustomFontColor);
        Assert.Equal(InformationSlotLayoutMode.Horizontal, restored.IndicatorsSlotMode);
        Assert.Equal(InformationSlotLayoutMode.Vertical, restored.DrawingsSlotMode);
        Assert.Equal(42, restored.FillOpacity);
        Assert.Equal(25, restored.BorderOpacity);
        Assert.Equal(15.0, restored.FontSize);
        Assert.Equal(Colors.Yellow.ToUInt32(), restored.LayoutItems[0].CustomFontColorArgb);
        Assert.Equal(InformationItemKind.LineBreak, restored.LayoutItems[1].Kind);
        Assert.Null(restored.LayoutItems[2].CustomFontColorArgb);
    }

    [Fact]
    public void InformationObject_IndividualIndicatorAndDrawingItems_RenderSelectively_AndNormalizePreservesRemovals()
    {
        using var bitmap = new SkiaSharp.SKBitmap(1200, 600);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        var transform = new ScreenSpaceCoordinateTransform(1200, 600);

        var indicators = new[]
        {
            new IndicatorInformationItem("SMA(20)", "100.000", IndicatorColor.FromRgb(255, 0, 0)),
            new IndicatorInformationItem("EMA(50)", "102.000", IndicatorColor.FromRgb(0, 255, 0))
        };
        var drawings = new[]
        {
            new DrawingInformationItem("Horizontal Line", "Price", "105.000", IndicatorColor.FromRgb(0, 128, 255)),
            new DrawingInformationItem("Trend Line", "Angle", "12.5 deg", IndicatorColor.FromRgb(255, 255, 0))
        };
        var snapshot = new ChartInformationSnapshot(new DateTime(2026, 1, 15), null, indicators, drawings, Symbol: "7203");

        using var infoObj = new InformationObject();
        infoObj.Points.Add(transform.ScreenToChart(new global::Avalonia.Point(20, 20)));
        infoObj.Snapshot = snapshot;

        var smaItem = InformationFieldCatalog.Field(InformationFieldCatalog.MakeIndicatorKey("SMA(20)"));
        smaItem.CustomFontColorArgb = Colors.Yellow.ToUInt32();
        var hlineItem = InformationFieldCatalog.Field(InformationFieldCatalog.MakeDrawingKey("Horizontal Line - Price"));

        infoObj.LayoutItems = new System.Collections.Generic.List<InformationLayoutItemRecord>
        {
            InformationFieldCatalog.Field(InformationFieldCatalog.Symbol),
            InformationFieldCatalog.LineBreak(),
            smaItem,
            hlineItem
        };

        // NormalizeLayout must NOT force back removed Market Data fields
        Assert.Equal(4, infoObj.LayoutItems.Count);
        infoObj.Render(canvas, transform);
        canvas.Flush();
        Assert.True(infoObj.LastRenderedBounds.Width > 0);
        Assert.True(infoObj.LastRenderedBounds.Height > 0);
    }

    [Fact]
    public void InformationObject_Dispose_IsIdempotent_AndRenderAfterDisposeDoesNotThrow()
    {
        using var bitmap = new SkiaSharp.SKBitmap(400, 300);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        var transform = new ScreenSpaceCoordinateTransform(400, 300);
        var infoObj = new InformationObject
        {
            Snapshot = new ChartInformationSnapshot(new DateTime(2026, 1, 15), null, Array.Empty<IndicatorInformationItem>(), Array.Empty<DrawingInformationItem>(), Symbol: "7203")
        };

        infoObj.Dispose();
        infoObj.Dispose();

        var ex = Record.Exception(() => infoObj.Render(canvas, transform));
        Assert.Null(ex);
    }

    [Fact]
    public void DrawingDocumentCodec_InformationObject_DeepClonesLayoutItems_AndPreservesUnsetFillColor()
    {
        using var original = new InformationObject();
        original.Points.Add(new ChartPoint(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 100m));
        original.LayoutItems = new System.Collections.Generic.List<InformationLayoutItemRecord>
        {
            InformationFieldCatalog.Field(InformationFieldCatalog.Symbol)
        };
        Assert.False(original.HasCustomFillColor);
        Assert.False(original.HasCustomFontColor);

        var parameters = DrawingDocumentCodec.ExtractParameters(original);
        var extractedItems = Assert.IsType<System.Collections.Generic.List<InformationLayoutItemRecord>>(parameters["layoutItems"]);
        Assert.Single(extractedItems);
        extractedItems[0].IsVisible = false;
        Assert.True(original.LayoutItems[0].IsVisible);

        using var target = new InformationObject { FillColor = Colors.Red, FontColor = Colors.Blue };
        Assert.True(target.HasCustomFillColor);
        Assert.True(target.HasCustomFontColor);

        DrawingDocumentCodec.ApplyParameters(target, typeof(InformationObject), parameters);

        Assert.False(target.HasCustomFillColor);
        Assert.False(target.HasCustomFontColor);
        Assert.NotSame(extractedItems, target.LayoutItems);
        Assert.NotSame(extractedItems[0], target.LayoutItems[0]);
    }

    [Fact]
    public void ChartObjectJsonConverter_SkipsJsonIgnoreProperties_OnInformationObject()
    {
        using var info = new InformationObject
        {
            Snapshot = new ChartInformationSnapshot(new DateTime(2026, 1, 15), null, Array.Empty<IndicatorInformationItem>(), Array.Empty<DrawingInformationItem>(), Symbol: "7203"),
            LastRenderedBounds = new global::Avalonia.Rect(10, 20, 100, 50)
        };
        info.Points.Add(new ChartPoint(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 100m));

        var options = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
        };
        options.Converters.Add(new ChartObjectJsonConverter());
        options.Converters.Add(new AvaloniaColorJsonConverter());

        string json = System.Text.Json.JsonSerializer.Serialize<IChartObject>(info, options);

        Assert.DoesNotContain("\"snapshot\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"lastRenderedBounds\":", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ChartObjectJsonConverter_RoundTrip_PreservesUnsetFillAndFontColor()
    {
        using var info = new InformationObject();
        info.Points.Add(new ChartPoint(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 100m));
        Assert.False(info.HasCustomFillColor);
        Assert.False(info.HasCustomFontColor);

        var options = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
        };
        options.Converters.Add(new ChartObjectJsonConverter());
        options.Converters.Add(new AvaloniaColorJsonConverter());

        string json = System.Text.Json.JsonSerializer.Serialize<IChartObject>(info, options);
        using var restored = Assert.IsType<InformationObject>(System.Text.Json.JsonSerializer.Deserialize<IChartObject>(json, options));

        Assert.False(restored.HasCustomFillColor);
        Assert.False(restored.HasCustomFontColor);
    }

    [Fact]
    public void ChartObjectManager_RetireDetachedObject_DefersDisposeUntilRenderScopeEnds()
    {
        var manager = new ChartObjectManager();
        var scene = new LayeredDrawingScene();
        manager.AttachRetirementListener(scene);

        var info = new InformationObject();
        info.Points.Add(new ChartPoint(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), 100m));
        info.Snapshot = new ChartInformationSnapshot(new DateTime(2026, 1, 15), null, Array.Empty<IndicatorInformationItem>(), Array.Empty<DrawingInformationItem>(), Symbol: "7203");
        manager.AddObject(info);

        using var bitmap = new SkiaSharp.SKBitmap(400, 300);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        var transform = new ScreenSpaceCoordinateTransform(400, 300);

        using (manager.BeginRenderScope())
        {
            var detached = manager.DetachInformationObject();
            Assert.Same(info, detached);
            manager.RetireDetachedObject(detached);

            // While RenderScope is still active, rendering must NOT throw ObjectDisposedException
            var exDuringScope = Record.Exception(() => info.Render(canvas, transform));
            Assert.Null(exDuringScope);
        }

        // After RenderScope exits, NativeResourceGate cleanly guards late calls without throwing
        var exAfterScope = Record.Exception(() => info.Render(canvas, transform));
        Assert.Null(exAfterScope);
    }

    [Fact]
    public void ChartInteractionController_InformationPlacement_ExtractsClickedBarTimestamp_EvenWhenPinned()
    {
        var candles = new List<CoreCandleData>();
        for (int i = 0; i < 10; i++)
        {
            decimal close = 100m + i * 10m;
            candles.Add(new CoreCandleData(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i), close, close + 5m, close - 5m, close, 1000));
        }

        var viewModel = new ChartViewModel
        {
            Candles = candles,
            CurrentTool = DrawingTool.Information
        };
        var controller = new ChartInteractionController(new MagnetSnapService(), new DialogService(), new SmartGuideService());
        var transform = new LinearCoordinateTransform(
            candles[0].Timestamp,
            candles[^1].Timestamp,
            0m,
            300m,
            1000,
            600);

        // Click near right edge (last candle), NOT first candle
        var clickPos = new global::Avalonia.Point(950, 200);
        bool handled = controller.HandlePointerPressed(clickPos, clickPos, viewModel, transform, KeyModifiers.None, 1);

        Assert.True(handled);
        var infoObj = viewModel.ObjectManager.InformationObject;
        Assert.NotNull(infoObj);
        Assert.True(infoObj!.IsPinnedToChart);
        Assert.NotNull(infoObj.Snapshot);
        Assert.Equal(candles[^1].Timestamp, infoObj.Snapshot!.Timestamp);
    }
}
