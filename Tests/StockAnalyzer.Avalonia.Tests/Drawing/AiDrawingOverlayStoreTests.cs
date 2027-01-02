using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.LiveChartIpc;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.LiveChartIpc;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Drawing;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class AiDrawingOverlayStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly List<IDisposable> _disposables = new();

    public AiDrawingOverlayStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"sa_ai_overlay_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        for (int i = _disposables.Count - 1; i >= 0; i--)
        {
            _disposables[i].Dispose();
        }

        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class RecordingStaticPostDispatcher : IDispatcherService
    {
        public int GenericPostCount { get; private set; }
        public int NonGenericPostCount { get; private set; }

        public bool CheckAccess() => true;
        public void VerifyAccess() { }

        public void Post(Action action)
        {
            NonGenericPostCount++;
            action();
        }

        public void Post<T>(Action<T> action, T state)
        {
            GenericPostCount++;
            action(state);
        }

        public Task PostAsync(Func<Task> action) => action();
        public Task PostAsync<TState>(Func<TState, Task> action, TState state) => action(state);
    }

    private static AiEvidenceMetadata MakeEvidence()
    {
        DateTime now = DateTime.UtcNow;
        return new AiEvidenceMetadata(
            "unit-test",
            "overlay verification",
            Array.Empty<string>(),
            null,
            IsRetrospective: false,
            now,
            now);
    }

    private static AiDrawingRecord MakeRecord(
        DrawingOwnerKind owner = DrawingOwnerKind.Ai,
        AiDrawingAdoptionStatus status = AiDrawingAdoptionStatus.Pending,
        string typeName = "HorizontalLine",
        decimal price = 150m,
        PanelKey? panel = null,
        DrawingDeclaration? declaration = null)
        => new(
            Guid.NewGuid(),
            owner,
            typeName,
            panel ?? PanelKey.Main,
            declaration?.CoordinateKind ?? DrawingCoordinateKind.UtcTime,
            declaration is not null
                ? Array.Empty<DrawingStoredPoint>()
                : new[] { new DrawingStoredPoint(DrawingCoordinateKind.UtcTime, DateTime.UtcNow, null, price) },
            new Dictionary<string, object?>(),
            MakeEvidence(),
            status,
            adoptedUserObjectId: null,
            decisionAtUtc: null,
            declaration: declaration);

    private static AiDrawingDocumentState MakeDoc(
        string symbol,
        long revision,
        IReadOnlyList<AiDrawingRecord> records,
        string contextName = DrawingContextNames.Standard)
        => new(
            AiDrawingLimits.CurrentSchemaVersion,
            new DrawingDocumentKey(symbol, TimeframeType.Daily),
            revision,
            new[] { new AiDrawingContextState(contextName, records) });

    private ChartViewModel CreateChartVm(string symbol, IDispatcherService dispatcher, IAiDrawingWriteService? aiService = null)
    {
        var settingsManager = new MockChartSettingsManager();
        settingsManager.UpdatePreview(new GlobalChartSettings { IsSubWindowVisible = false });
        var dataService = new MockDataService();
        var vm = new ChartViewModel(
            dataService,
            new DialogService(),
            null!,
            new MockStockAnalyzerSettings(),
            new TimeFrameManager(dataService),
            null!,
            new Core.Theme.ThemeManager(),
            settingsManager,
            dispatcher,
            null,
            null!,
            null,
            null,
            null,
            messenger: new StrongReferenceMessenger());

        vm.IsSyncEnabled = false;
        vm.Symbol = symbol;
        vm.SelectedTimeFrame = TimeframeType.Daily;
        vm.AiDrawingWriteService = aiService;
        _disposables.Add(vm);
        return vm;
    }

    [Fact]
    public void Store_FiltersStrictlyToPendingAiOwnedNonGroupRecords()
    {
        var store = new AiDrawingOverlayStore();
        var key = new DrawingDocumentKey("AAPL", TimeframeType.Daily);

        var records = new[]
        {
            MakeRecord(DrawingOwnerKind.Ai, AiDrawingAdoptionStatus.Pending, price: 100m),
            MakeRecord(DrawingOwnerKind.User, AiDrawingAdoptionStatus.Pending, price: 110m),
            MakeRecord(DrawingOwnerKind.Ai, AiDrawingAdoptionStatus.Adopted, price: 120m),
            MakeRecord(DrawingOwnerKind.Ai, AiDrawingAdoptionStatus.Rejected, price: 130m),
        };

        AiOverlaySceneSnapshot snap = store.PublishFromDocument(key, ChartDrawingContextType.Standard, MakeDoc("AAPL", 7, records));

        Assert.Equal(7, snap.AiDocumentRevision);
        Assert.Single(snap.PendingRecords);
        Assert.Equal(100m, snap.PendingRecords[0].Points[0].YValue);
        Assert.False(snap.IsLimitExceeded);
        Assert.Same(snap, store.CurrentSnapshot);
    }

    [Fact]
    public void Store_EnforcesHardCapOf200PendingRecords_AndSetsLimitExceededFlag()
    {
        var store = new AiDrawingOverlayStore();
        var key = new DrawingDocumentKey("MSFT", TimeframeType.Daily);
        var records = new List<AiDrawingRecord>(AiDrawingLimits.MaxObjectsPerContext + 5);
        for (int i = 0; i < AiDrawingLimits.MaxObjectsPerContext + 5; i++)
        {
            records.Add(MakeRecord(price: 100m + i));
        }

        AiOverlaySceneSnapshot snap = store.PublishFromDocument(key, ChartDrawingContextType.Standard, MakeDoc("MSFT", 3, records));

        Assert.Equal(AiDrawingLimits.MaxObjectsPerContext, snap.PendingRecords.Count);
        Assert.True(snap.IsLimitExceeded);
    }

    [Fact]
    public void CacheKey_DetectsChangeInEveryTupleComponent()
    {
        var key = new DrawingDocumentKey("AAPL", TimeframeType.Daily);
        var baseKey = new AiOverlayCacheKey(key, 1, ChartDrawingContextType.Standard, 1, 10);

        Assert.False(AiDrawingOverlayStore.NeedsRebuild(baseKey, baseKey));
        Assert.True(AiDrawingOverlayStore.NeedsRebuild(baseKey, baseKey with { Key = new DrawingDocumentKey("MSFT", TimeframeType.Daily) }));
        Assert.True(AiDrawingOverlayStore.NeedsRebuild(baseKey, baseKey with { AiDocumentRevision = 2 }));
        Assert.True(AiDrawingOverlayStore.NeedsRebuild(baseKey, baseKey with { Context = ChartDrawingContextType.Linear }));
        Assert.True(AiDrawingOverlayStore.NeedsRebuild(baseKey, baseKey with { PanelCount = 2 }));
        Assert.True(AiDrawingOverlayStore.NeedsRebuild(baseKey, baseKey with { ViewportRevision = 11 }));
    }

    [Fact]
    public void Renderer_ReusesNativeResourcesAcrossRepeatedFrames_AndAppliesAlphaAttenuation()
    {
        Assert.Equal((byte)199, AiDrawingOverlayRenderer.ApplyAiAlpha(255));
        Assert.Equal((byte)32, AiDrawingOverlayRenderer.ApplyAiAlpha(10));
        Assert.Equal((byte)32, AiDrawingOverlayRenderer.ApplyAiAlpha(0));

        using var renderer = new AiDrawingOverlayRenderer();
        using var surface = SKSurface.Create(new SKImageInfo(320, 200));
        SKCanvas canvas = surface.Canvas;

        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddDays(30);
        var dataTransform = new LinearCoordinateTransform(start, end, 90m, 110m, 320, 200);
        var screenTransform = new ScreenSpaceCoordinateTransform(320, 200);

        var pathDoc = new VectorPathDocument
        {
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Commands = new[]
            {
                VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.2)),
                VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.8, 0.7)),
            },
            Style = new VectorPathStyle
            {
                StrokeArgb = 0xFFFF0000,
                StrokeDash = VectorPathStrokeDash.Dash,
                StrokeWidthPx = 2.0,
            },
        };

        var records = new[]
        {
            MakeRecord(typeName: "HorizontalLine", price: 100m),
            MakeRecord(
                typeName: "VectorPath",
                declaration: DrawingDeclaration.CapturePath(pathDoc)),
            MakeRecord(
                typeName: "Text",
                declaration: DrawingDeclaration.CaptureText(
                    new DrawingStoredPoint(DrawingCoordinateKind.ViewportNormalized, null, 0.5m, 0.5m),
                    "AI Note",
                    new TextStyleContract())),
        };

        var snap = new AiOverlaySceneSnapshot(
            new DrawingDocumentKey("AAPL", TimeframeType.Daily),
            1,
            ChartDrawingContextType.Standard,
            records,
            IsLimitExceeded: false);

        int initialCreateCount = renderer.NativeResourceCreateCount;
        for (int frame = 0; frame < 10; frame++)
        {
            canvas.Clear(SKColors.White);
            renderer.RenderPanel(
                canvas,
                snap,
                PanelKey.Main,
                dataTransform,
                screenTransform,
                320f,
                200f,
                SKColors.Blue);
        }

        Assert.Equal(initialCreateCount, renderer.NativeResourceCreateCount);
        Assert.Equal(10, renderer.RenderedFrameCount);

        // Repeat Dispose must be safe.
        renderer.Dispose();
    }

    [Fact]
    public void Pipeline_SuppressesAiOverlay_WhenSameAxisComparisonIsActive()
    {
        using var pipeline = new ChartRenderPipeline();
        using var surfaceWithComparison = SKSurface.Create(new SKImageInfo(320, 200));
        using var surfaceNormal = SKSurface.Create(new SKImageInfo(320, 200));

        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddDays(30);
        var dataTransform = new LinearCoordinateTransform(start, end, 90m, 110m, 320, 200);

        var snap = new AiOverlaySceneSnapshot(
            new DrawingDocumentKey("AAPL", TimeframeType.Daily),
            1,
            ChartDrawingContextType.Standard,
            new[] { MakeRecord(typeName: "HorizontalLine", price: 100m) },
            IsLimitExceeded: false);

        var themeManager = new Core.Theme.ThemeManager();
        var config = new MinimalRenderConfig(themeManager);
        var layout = new ChartLayoutContext(
            new global::Avalonia.Rect(0, 0, 320, 200),
            new global::Avalonia.Rect(0, 0, 320, 200),
            default,
            Array.Empty<global::Avalonia.Rect>(),
            0f,
            0f,
            0f,
            0f);
        var objManager = new ChartObjectManager();
        var ruler = new RulerRenderer();
        var mainRenderer = new NoOpChartRenderer();

        var normalSnapshot = new ChartDataSnapshot(Array.Empty<Candle>());

        var comparisonSnapshot = new ChartDataSnapshot(Array.Empty<Candle>())
        {
            SameAxisComparison = new StockAnalyzer.Core.Rendering.PreparedNormalizedComparison(
                anchor: null,
                unit: StockAnalyzer.Core.Rendering.ChartNormalizationMode.PercentChange,
                dates: Array.Empty<DateOnly>(),
                series: Array.Empty<StockAnalyzer.Core.Rendering.NormalizedComparisonSeries>(),
                errorCode: "EMPTY",
                lease: null),
        };

        pipeline.Execute(
            surfaceNormal.Canvas,
            layout,
            normalSnapshot,
            mainRenderer,
            config,
            ChartType.Candlestick,
            dataTransform,
            objManager,
            ruler,
            default,
            isCrosshairVisible: false,
            new global::Avalonia.Rect(0, 0, 320, 200),
            snapPoint: null,
            currentDrawingObject: null,
            aiOverlaySnapshot: snap);

        pipeline.Execute(
            surfaceWithComparison.Canvas,
            layout,
            comparisonSnapshot,
            mainRenderer,
            config,
            ChartType.Candlestick,
            dataTransform,
            objManager,
            ruler,
            default,
            isCrosshairVisible: false,
            new global::Avalonia.Rect(0, 0, 320, 200),
            snapPoint: null,
            currentDrawingObject: null,
            aiOverlaySnapshot: snap);

        using SKImage imgNormal = surfaceNormal.Snapshot();
        using SKImage imgComparison = surfaceWithComparison.Snapshot();
        using SKPixmap pixNormal = imgNormal.PeekPixels();
        using SKPixmap pixComp = imgComparison.PeekPixels();

        bool normalDrewOverlay = false;
        bool comparisonDrewOverlay = false;
        for (int x = 10; x < 310; x++)
        {
            if (pixNormal.GetPixelColor(x, 100) != pixNormal.GetPixelColor(x, 50))
            {
                normalDrewOverlay = true;
            }
            if (pixComp.GetPixelColor(x, 100) != pixComp.GetPixelColor(x, 50))
            {
                comparisonDrewOverlay = true;
            }
        }

        Assert.True(normalDrewOverlay);
        Assert.False(comparisonDrewOverlay);
    }

    [Fact]
    public void Renderer_DrawsFullWidthLine_ForCanonicalHorizontalLineObjectTypeName()
    {
        using var renderer = new AiDrawingOverlayRenderer();
        using var surface = SKSurface.Create(new SKImageInfo(320, 200));
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(SKColors.White);

        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var dataTransform = new LinearCoordinateTransform(start, start.AddDays(30), 90m, 110m, 320, 200);
        var screenTransform = new ScreenSpaceCoordinateTransform(320, 200);

        var snap = new AiOverlaySceneSnapshot(
            new DrawingDocumentKey("5334-T", TimeframeType.Weekly),
            1,
            ChartDrawingContextType.Standard,
            new[] { MakeRecord(typeName: "HorizontalLineObject", price: 100m) },
            IsLimitExceeded: false);

        renderer.RenderPanel(canvas, snap, PanelKey.Main, dataTransform, screenTransform, 320f, 200f, SKColors.Black);

        using SKImage image = surface.Snapshot();
        using SKPixmap pixmap = image.PeekPixels();
        bool hasLeftEdgeStroke = false;
        bool hasRightEdgeStroke = false;
        for (int x = 0; x < 40; x++)
        {
            if (pixmap.GetPixelColor(x, 100) != SKColors.White) hasLeftEdgeStroke = true;
        }
        for (int x = 280; x < 320; x++)
        {
            if (pixmap.GetPixelColor(x, 100) != SKColors.White) hasRightEdgeStroke = true;
        }

        Assert.True(hasLeftEdgeStroke);
        Assert.True(hasRightEdgeStroke);
    }

    [Fact]
    public async Task ChartViewModel_And_SyncCommand_UseStaticPost_KeepObjectManagerUntouched_AndParityAcrossTabs()
    {
        var aiService = new AiDrawingWriteService(_tempDir, new AiDrawingWriteSettings());
        var writeRes = await aiService.ApplyBatchAsync(
            "AAPL",
            TimeFrame.D1,
            DrawingContextNames.Standard,
            expectedRevision: 0,
            actorChannel: "unit-test",
            new[]
            {
                new AiDrawingWriteOperation(
                    AiDrawingOperationKind.Create,
                    Guid.NewGuid(),
                    "HorizontalLine",
                    PanelKey.Main,
                    DrawingCoordinateKind.UtcTime,
                    new[] { new DrawingStoredPoint(DrawingCoordinateKind.UtcTime, DateTime.UtcNow.Date, null, 150m) },
                    new Dictionary<string, object?>(),
                    MakeEvidence()),
            });
        Assert.Equal(AiDrawingWriteStatus.Succeeded, writeRes.Status);

        var mainDispatcher = new RecordingStaticPostDispatcher();
        var tabDispatcher = new RecordingStaticPostDispatcher();
        var mainVm = CreateChartVm("AAPL", mainDispatcher, aiService);
        var tabVm = CreateChartVm("AAPL", tabDispatcher, aiService);

        long mainRevBefore = mainVm.ObjectManager.Revision;
        long tabRevBefore = tabVm.ObjectManager.Revision;

        string settingsPath = Path.Combine(_tempDir, "mcp_settings.json");
        var settingsManager = new McpServerSettingsManager(settingsPath);
        await settingsManager.SaveAsync(new McpServerSettings { EnableLiveChartControl = true });

        var handler = new LiveChartCommandHandler(
            () => new LiveChartTargetCollection(new[]
            {
                new LiveChartTargetEntry(mainVm, LiveChartTargetKind.MainChart, "Main", null, false, true),
                new LiveChartTargetEntry(tabVm, LiveChartTargetKind.ChartTab, "Tab", "Right", false, false),
            }, false),
            settingsManager,
            mainDispatcher);

        LiveChartCommandResponse syncResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-sync-overlay",
                "unit-test",
                LiveChartOperation.SyncAiDrawingsOverlay,
                PayloadJson: LiveChartIpcWire.SerializePayload(new SyncAiDrawingsOverlayPayload(AllTabs: true))),
            CancellationToken.None);

        Assert.True(syncResp.Ok);
        Assert.NotNull(syncResp.Snapshot);
        Assert.Equal(1, syncResp.Snapshot.AiOverlayObjectCount);
        Assert.Equal(writeRes.CurrentRevision, syncResp.Snapshot.AiOverlayRevision);
        Assert.Equal(1, mainVm.AiOverlayStore.CurrentSnapshot.PendingRecords.Count);
        Assert.Equal(1, tabVm.AiOverlayStore.CurrentSnapshot.PendingRecords.Count);

        // User ObjectManager must remain completely untouched.
        Assert.Equal(mainRevBefore, mainVm.ObjectManager.Revision);
        Assert.Equal(tabRevBefore, tabVm.ObjectManager.Revision);

        // RefreshAiOverlayAsync MUST use static generic Post<T>.
        Assert.True(mainDispatcher.GenericPostCount >= 1);
        Assert.True(tabDispatcher.GenericPostCount >= 1);
    }

    private sealed class MinimalRenderConfig : IChartRenderConfig
    {
        private static readonly NamedColor DefaultLabelColor = new("Default", SKColors.Gray);

        public MinimalRenderConfig(Core.Theme.IThemeManager themeManager) => ThemeManager = themeManager;

        public Core.Theme.IThemeManager ThemeManager { get; }
        public ChartType ChartType => ChartType.Candlestick;
        public double CurrentPrice => 100.0;
        public IndicatorColor BullishColor => ThemeManager.CurrentTheme.Bullish;
        public IndicatorColor BearishColor => ThemeManager.CurrentTheme.Bearish;
        public IndicatorColor NeutralColor => ThemeManager.CurrentTheme.Neutral;
        public NamedColor ReversalLabelColor => DefaultLabelColor;
        public NamedColor PriceLabelColor => DefaultLabelColor;
        public int VisibleStartIndex => 0;
        public int VisibleCandleCount => 30;
        public ICoordinateTransform? Transform => null;
        public Core.Models.Point MousePosition => default;
        public bool ShowMultiWavePatterns => false;
        public bool ShowGhostProjections => false;
        public int MultiWavePatternMaxLines => 0;
        public IndicatorColor? MultiWaveBullishColor => null;
        public IndicatorColor? MultiWaveBearishColor => null;
        public float GhostProjectionFontSize => 10f;
        public bool ShowGhostLabelsOnHoverOnly => false;
        public double RenderScaling => 1.0;
        public bool IsSubWindowVisible => false;
        public bool InvertOscillator => false;
        public double DefaultDrawingThickness => 1.5;
        public bool CrosshairLabelVisible => false;
    }

    private sealed class NoOpChartRenderer : IChartRenderer
    {
        public void Render(SKCanvas canvas, global::Avalonia.Rect bounds, ChartDataSnapshot snapshot, IChartRenderConfig config) { }
    }
}
