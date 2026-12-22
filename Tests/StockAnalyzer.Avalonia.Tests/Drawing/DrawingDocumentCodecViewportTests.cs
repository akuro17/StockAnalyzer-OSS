using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services.ChartSpec;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class DrawingDocumentCodecViewportTests
{
    [Fact]
    public void CaptureAndMaterialize_ScreenSpaceLayer_PreservesIsScreenSpaceAndViewportNormalized()
    {
        var manager = new ChartObjectManager();
        DateTime halfNormalizedX = ScreenSpaceCoordinateTransform.NormalizedTimeBase
            .AddTicks(ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks / 2);
        var line = new TrendLineObject(
            new ChartPoint(halfNormalizedX, 0.25m),
            new ChartPoint(ScreenSpaceCoordinateTransform.NormalizedTimeBase.AddTicks(ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks), 0.75m));
        manager.AddObject(line);

        var layerId = Guid.NewGuid();
        var layers = new List<DrawingLayerRecord>
        {
            new(layerId, "HUD Overlay", PanelKey.Main, isVisible: true, isEditLocked: false, new[] { line.Id }, isScreenSpace: true),
        };

        var key = new DrawingDocumentKey("MSFT", TimeframeType.Daily);
        DrawingDocumentState captured = DrawingDocumentCodec.Capture(manager, key, revision: 3, layers: layers);

        DrawingContextState ctx = captured.Contexts.Single(c => c.ContextName == DrawingContextNames.Standard);
        DrawingLayerRecord capturedLayer = Assert.Single(ctx.Layers);
        Assert.True(capturedLayer.IsScreenSpace);

        DrawingObjectRecord capturedObj = Assert.Single(ctx.Objects);
        Assert.Equal(DrawingCoordinateKind.ViewportNormalized, capturedObj.CoordinateKind);
        Assert.Equal(0.5m, capturedObj.Points[0].XValue);
        Assert.Equal(0.25m, capturedObj.Points[0].YValue);

        string json = DrawingDocumentCodec.SerializeToJson(captured);
        DrawingDocumentState roundtripped = DrawingDocumentCodec.DeserializeFromJson(json);

        using MaterializedDrawingDocument mat = DrawingDocumentCodec.Materialize(roundtripped);
        DrawingLayerRecord matLayer = Assert.Single(mat.Layers[ChartDrawingContextType.Standard]);
        Assert.True(matLayer.IsScreenSpace);

        IChartObject matObj = Assert.Single(mat.Objects[ChartDrawingContextType.Standard]);
        Assert.Equal(halfNormalizedX, matObj.Points[0].Time);
        Assert.Equal(0.25m, matObj.Points[0].Price);
    }

    [Fact]
    public void AvaloniaBridge_CapturesAndReappliesWorkspaceWithScreenSpaceDrawings()
    {
        var manager = new ChartObjectManager();
        var line = new HorizontalLineObject(new ChartPoint(new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc), 150m));
        manager.AddObject(line);

        var layers = new List<DrawingLayerRecord>
        {
            new(Guid.NewGuid(), "Default", PanelKey.Main, true, false, new[] { line.Id }, isScreenSpace: false),
        };

        var workspace = new WorkspaceSettings
        {
            Name = "AvaloniaRoundtrip",
            SelectedTicker = "MSFT",
            SelectedTimeframe = "Daily",
            MaxCandleCount = 180,
            ChartType = "Candlestick",
        };

        ChartSpecProjectionResult<ChartSpecV1> captured = AvaloniaWorkspaceChartSpecBridge.CaptureSpec(
            workspace,
            manager,
            layers);

        Assert.True(captured.IsSuccess);
        Assert.Single(captured.Value!.Drawings);
        Assert.Equal("HorizontalLineObject", captured.Value.Drawings[0].TypeName);

        ChartSpecProjectionResult<WorkspaceSettings> applied = AvaloniaWorkspaceChartSpecBridge.ApplySpecToWorkspace(
            captured.Value,
            workspace,
            ChartSpecProjectionMode.PreviewOmit);

        Assert.True(applied.IsSuccess);
        Assert.True(applied.IsLossy); // Drawings live in DrawingDocumentState, not WorkspaceSettings v2
        Assert.Equal("MSFT", applied.Value!.SelectedTicker);
        Assert.Equal(180, applied.Value.MaxCandleCount);
    }
}
