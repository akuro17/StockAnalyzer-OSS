using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.Services.Export;
using StockAnalyzer.Avalonia.Tests.Drawing;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

public class ChartImageExportServiceTests
{
    private static (ChartDataSnapshot, ChartLayoutContext, ICoordinateTransform, IChartRenderConfig) CreateTestContext()
    {
        var candles = new List<CoreCandleData>();
        var baseDate = new DateTime(2026, 1, 1);
        for (int i = 0; i < 20; i++)
        {
            candles.Add(new CoreCandleData(
                baseDate.AddDays(i),
                100m + i,
                110m + i,
                90m + i,
                105m + i,
                1000 + i * 100));
        }

        var snapshot = new ChartDataSnapshot(
            candles: candles,
            startIndex: 0,
            count: 20);

        var bounds = new Rect(0, 0, 800, 600);
        var layout = ChartLayoutService.CreateLayout(bounds, ChartType.Candlestick);

        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 600);
        var themeManager = new ThemeManager();

        var config = new CandlestickRenderConfig(
            ThemeManager: themeManager,
            ChartType: ChartType.Candlestick,
            CurrentPrice: 105.0,
            BullishColor: IndicatorColor.FromRgb(0, 200, 0),
            BearishColor: IndicatorColor.FromRgb(200, 0, 0),
            NeutralColor: IndicatorColor.FromRgb(128, 128, 128),
            ReversalLabelColor: new NamedColor("Green", "#00FF00"),
            PriceLabelColor: new NamedColor("White", "#FFFFFF"),
            VisibleStartIndex: 0,
            VisibleCandleCount: 20,
            Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false,
            ShowGhostProjections: false,
            GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: false,
            RenderScaling: 1.0,
            IsSubWindowVisible: false,
            InvertOscillator: false,
            DefaultDrawingThickness: 1.0,
            CrosshairLabelVisible: false,
            MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null,
            MultiWaveBearishColor: null);

        return (snapshot, layout, transform, config);
    }

    [Fact]
    public async Task RenderChartImageAsync_ReturnsValidPng_WithEmbeddedMetadata()
    {
        // Arrange
        var (snapshot, layout, transform, config) = CreateTestContext();
        var sut = new ChartImageExportService();
        var objectManager = new ChartObjectManager();
        var renderer = new CandleStickRenderer();
        var rulerRenderer = new RulerRenderer();
        var themeManager = new ThemeManager();

        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Png,
            Scale = 1.0f,
            IncludeVisualHeader = true,
            EmbedFileMetadata = true,
            IncludeCrosshair = false
        };

        var metadata = new ChartImageMetadata
        {
            Symbol = "7203",
            // Japanese company name ("Toyota Motor") for PNG iTXt embedding verification.
            CompanyName = "\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA",
            Timeframe = "Daily",
            StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 1, 20),
            IndicatorsSummary = "SMA(20)",
            GeneratedAt = new DateTime(2026, 8, 20)
        };

        // Act
        var result = await sut.RenderChartImageAsync(
            snapshot, layout, transform, options, themeManager,
            objectManager, renderer, config, ChartType.Candlestick, rulerRenderer, metadata);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Length > 100);

        // Verify PNG signature: 89 50 4E 47
        Assert.Equal(0x89, result[0]);
        Assert.Equal(0x50, result[1]);
        Assert.Equal(0x4E, result[2]);
        Assert.Equal(0x47, result[3]);

        // Verify metadata was injected
        var text = Encoding.UTF8.GetString(result);
        Assert.Contains("7203", text);
        // Expected UTF-8 Japanese company name inside exported PNG bytes.
        Assert.Contains("\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA", text);
        Assert.Contains("SMA(20)", text);
    }

    [Fact]
    public async Task RenderChartImageAsync_WithDarkAndLightThemes_Succeeds()
    {
        // Arrange
        var (snapshot, layout, transform, config) = CreateTestContext();
        var sut = new ChartImageExportService();
        var objectManager = new ChartObjectManager();
        var renderer = new CandleStickRenderer();
        var rulerRenderer = new RulerRenderer();
        var themeManager = new ThemeManager();
        var metadata = new ChartImageMetadata { Symbol = "AAPL" };

        var darkOptions = new ChartImageExportOptions
        {
            ThemeMode = ChartImageExportThemeMode.Dark,
            Format = ImageExportFormat.Png
        };
        var lightOptions = new ChartImageExportOptions
        {
            ThemeMode = ChartImageExportThemeMode.Light,
            Format = ImageExportFormat.Png
        };

        // Act
        var darkResult = await sut.RenderChartImageAsync(
            snapshot, layout, transform, darkOptions, themeManager,
            objectManager, renderer, config, ChartType.Candlestick, rulerRenderer, metadata);

        var lightResult = await sut.RenderChartImageAsync(
            snapshot, layout, transform, lightOptions, themeManager,
            objectManager, renderer, config, ChartType.Candlestick, rulerRenderer, metadata);

        // Assert
        Assert.NotNull(darkResult);
        Assert.NotNull(lightResult);
        Assert.True(darkResult.Length > 0);
        Assert.True(lightResult.Length > 0);
    }

    [Fact]
    public async Task RenderChartPreviewAsync_ReturnsThumbnailBytes()
    {
        // Arrange
        var (snapshot, layout, transform, config) = CreateTestContext();
        var sut = new ChartImageExportService();
        var objectManager = new ChartObjectManager();
        var renderer = new CandleStickRenderer();
        var rulerRenderer = new RulerRenderer();
        var themeManager = new ThemeManager();
        var metadata = new ChartImageMetadata { Symbol = "AAPL" };
        var options = new ChartImageExportOptions();

        // Act
        var preview = await sut.RenderChartPreviewAsync(
            snapshot, layout, transform, options, themeManager,
            objectManager, renderer, config, ChartType.Candlestick, rulerRenderer, metadata, previewMaxWidth: 300);

        // Assert
        Assert.NotNull(preview);
        Assert.True(preview.Length > 0);
    }

    private static readonly ChartImageExportOptions DeterministicOptions = new()
    {
        Format = ImageExportFormat.Png,
        Scale = 1.0f,
        IncludeVisualHeader = false,
        EmbedFileMetadata = false,
        IncludeCrosshair = false
    };

    private sealed record LayeredFixture(
        ChartObjectManager Manager,
        DrawingLayerService Layers,
        Guid LowerLayerId,
        Guid UpperLayerId,
        TrendLineObject LowerLine,
        TrendLineObject UpperLine,
        GenericCoordinateTransform Transform,
        ChartDataSnapshot Snapshot,
        ChartLayoutContext Layout,
        IChartRenderConfig Config);

    /// <summary>Two overlapping identical-geometry thick lines (red below, blue above) in two Main-panel layers.</summary>
    private static LayeredFixture CreateLayeredFixture()
    {
        var (snapshot, layout, _, config) = CreateTestContext();

        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 600);
        transform.UpdateCanvasSize(layout.TotalBounds.Width, layout.TotalBounds.Height,
            layout.ChartArea.X, layout.ChartArea.Y, layout.ChartArea.Width, layout.ChartArea.Height);
        transform.SetTimeRange(snapshot.Candles[0].Timestamp, snapshot.Candles[^1].Timestamp);
        transform.SetPriceRange(80m, 140m);

        var p1 = new ChartPoint(snapshot.Candles[3].Timestamp, 100m);
        var p2 = new ChartPoint(snapshot.Candles[15].Timestamp, 120m);
        var lower = new TrendLineObject(p1, p2) { Color = global::Avalonia.Media.Colors.Red, Thickness = 8 };
        var upper = new TrendLineObject(p1, p2) { Color = global::Avalonia.Media.Colors.Blue, Thickness = 8 };

        var manager = new ChartObjectManager();
        manager.AddObject(lower);
        manager.AddObject(upper);

        var layers = new DrawingLayerService();
        var lowerLayerId = layers.GetLayersForPanel(StockAnalyzer.Core.Models.Drawing.PanelKey.Main)[0].LayerId;
        layers.CreateLayer(StockAnalyzer.Core.Models.Drawing.PanelKey.Main, "Upper");
        var upperLayerId = layers.GetLayersForPanel(StockAnalyzer.Core.Models.Drawing.PanelKey.Main)[1].LayerId;
        layers.AddObjectToLayer(lower.Id, StockAnalyzer.Core.Models.Drawing.PanelKey.Main, lowerLayerId);
        layers.AddObjectToLayer(upper.Id, StockAnalyzer.Core.Models.Drawing.PanelKey.Main, upperLayerId);

        return new LayeredFixture(manager, layers, lowerLayerId, upperLayerId, lower, upper, transform, snapshot, layout, config);
    }

    private static Task<byte[]> RenderLayered(LayeredFixture f, ChartObjectManager manager, LayeredDrawingScene? scene)
        => new ChartImageExportService().RenderLayeredChartImageAsync(
            f.Snapshot, f.Layout, f.Transform, DeterministicOptions, new ThemeManager(),
            manager, new CandleStickRenderer(), f.Config, ChartType.Candlestick, new RulerRenderer(),
            new ChartImageMetadata { Symbol = "TEST" }, scene);

    private static LayeredDrawingScene BuildScene(LayeredFixture f)
    {
        Assert.True(LayeredDrawingSceneFactory.TryBuildSnapshotScene(
            f.Manager, f.Layers, null, false, out var scene, out _));
        return scene!;
    }

    private static global::SkiaSharp.SKColor PixelAtLineMidpoint(LayeredFixture f, byte[] png)
    {
        using var bitmap = global::SkiaSharp.SKBitmap.Decode(png);
        var mid = f.Transform.ChartToScreen(new ChartPoint(
            f.Snapshot.Candles[9].Timestamp, 110m));
        return bitmap.GetPixel((int)Math.Round(mid.X), (int)Math.Round(mid.Y));
    }

    /// <summary>
    /// A removal while the export renders from its scene (D-3): the object is neither disposed under the render nor drawn after its disposal; it is disposed
    /// when the render's scope ends. The scene is registered with the manager the way the export dialog registers it.
    /// </summary>
    private static (RenderLifetimeSpy Remover, RenderLifetimeSpy Target, LayeredDrawingScene Scene) AddRemovalDuringRender(
        LayeredFixture f, Action<RenderLifetimeSpy>? afterRemoval = null)
    {
        var target = new RenderLifetimeSpy();
        RenderLifetimeSpy? remover = null;
        remover = new RenderLifetimeSpy(onRender: () =>
        {
            Assert.True(f.Manager.RemoveObject(target.Id));
            afterRemoval?.Invoke(target);
        });
        foreach (var added in new[] { remover, target })
        {
            Assert.True(f.Manager.AddObject(added));
            f.Layers.AddObjectToLayer(added.Id, StockAnalyzer.Core.Models.Drawing.PanelKey.Main, f.LowerLayerId);
        }

        return (remover, target, BuildScene(f));
    }

    [Fact]
    public async Task RenderLayeredChartImageAsync_HoldsTheRenderScope_SoARemovalDuringTheRenderIsDisposedAfterIt()
    {
        var f = CreateLayeredFixture();
        int disposesInsideTheRender = -1;
        var (_, target, scene) = AddRemovalDuringRender(f, removed => disposesInsideTheRender = removed.DisposeCount);
        using var registration = f.Manager.AttachRetirementListener(scene);

        await RenderLayered(f, f.Manager, scene);

        Assert.Equal(0, disposesInsideTheRender);
        Assert.False(target.RenderedAfterDispose);
        Assert.Equal(1, target.DisposeCount);
    }

    [Fact]
    public async Task RenderLayeredChartImageAsync_ThatFails_StillLeavesTheRenderScope()
    {
        var f = CreateLayeredFixture();
        var (_, target, scene) = AddRemovalDuringRender(f, _ => throw new InvalidOperationException("render failure injected by the test"));
        using var registration = f.Manager.AttachRetirementListener(scene);

        try
        {
            await RenderLayered(f, f.Manager, scene);
        }
        catch (Exception)
        {
            // Whether the pipeline lets the failure out is not under test; the scope is.
        }

        Assert.Equal(1, target.DisposeCount);   // disposed when the scope ended, in the finally
        var later = new RenderLifetimeSpy();
        Assert.True(f.Manager.AddObject(later));
        Assert.True(f.Manager.RemoveObject(later.Id));
        Assert.Equal(1, later.DisposeCount);    // no scope is left behind: nothing is deferred any more
    }

    [Fact]
    public async Task RenderLayeredChartImageAsync_NullScene_IsByteIdenticalToLegacyRender()
    {
        var f = CreateLayeredFixture();
        var legacy = await new ChartImageExportService().RenderChartImageAsync(
            f.Snapshot, f.Layout, f.Transform, DeterministicOptions, new ThemeManager(),
            f.Manager, new CandleStickRenderer(), f.Config, ChartType.Candlestick, new RulerRenderer(),
            new ChartImageMetadata { Symbol = "TEST" });

        var layered = await RenderLayered(f, f.Manager, null);

        Assert.Equal(legacy, layered);
    }

    [Fact]
    public async Task RenderLayeredChartImageAsync_HiddenLayer_DoesNotDrawItsObjects()
    {
        var f = CreateLayeredFixture();
        var baseline = await RenderLayered(f, new ChartObjectManager(), null);

        f.Layers.SetLayerVisibility(f.LowerLayerId, false);
        f.Layers.SetLayerVisibility(f.UpperLayerId, false);
        var allHidden = await RenderLayered(f, f.Manager, BuildScene(f));

        f.Layers.SetLayerVisibility(f.UpperLayerId, true);
        var upperVisible = await RenderLayered(f, f.Manager, BuildScene(f));

        Assert.Equal(baseline, allHidden);
        Assert.NotEqual(baseline, upperVisible);
    }

    [Fact]
    public async Task RenderLayeredChartImageAsync_LayerOrder_MatchesScreenFrontMostLayer()
    {
        var f = CreateLayeredFixture();

        var blueOnTop = await RenderLayered(f, f.Manager, BuildScene(f));
        f.Layers.MoveLayer(f.LowerLayerId, +1); // red layer moves above blue
        var redOnTop = await RenderLayered(f, f.Manager, BuildScene(f));

        var blue = new global::SkiaSharp.SKColor(0, 0, 255, 255);
        var red = new global::SkiaSharp.SKColor(255, 0, 0, 255);
        Assert.Equal(blue, PixelAtLineMidpoint(f, blueOnTop));
        Assert.Equal(red, PixelAtLineMidpoint(f, redOnTop));
    }

    [Fact]
    public async Task ExportToFileAsync_OverwritesAnExistingExport_AndLeavesNoTemporaryFile()
    {
        var sut = new ChartImageExportService();
        var directory = Path.Combine(Path.GetTempPath(), $"test_chart_export_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "chart.png");
        byte[] first = [1, 2, 3];
        byte[] second = [9, 8, 7, 6, 5];

        try
        {
            Assert.True(await sut.ExportToFileAsync(target, first));
            Assert.True(await sut.ExportToFileAsync(target, second));

            Assert.Equal(second, await File.ReadAllBytesAsync(target));
            Assert.Equal(new[] { "chart.png" }, Array.ConvertAll(Directory.GetFiles(directory), Path.GetFileName));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task ExportToFileAsync_WritesFileAtomically()
    {
        // Arrange
        var sut = new ChartImageExportService();
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_chart_export_{Guid.NewGuid():N}.png");
        byte[] dummyData = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

        try
        {
            // Act
            var success = await sut.ExportToFileAsync(tempFile, dummyData);

            // Assert
            Assert.True(success);
            Assert.True(File.Exists(tempFile));
            var readBytes = await File.ReadAllBytesAsync(tempFile);
            Assert.Equal(dummyData, readBytes);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Theory]
    [InlineData(800, 483, ImageExportFormat.Png)]
    [InlineData(800, 483, ImageExportFormat.Webp)]
    [InlineData(1600, 965, ImageExportFormat.Png)]
    [InlineData(800, 800, ImageExportFormat.Png)]
    public async Task RenderChartImageAsync_CustomSize_OutputsExactRequestedPixelDimensions(
        int targetWidth,
        int targetHeight,
        ImageExportFormat format)
    {
        var (snapshot, layout, transform, config) = CreateTestContext();
        var sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = format,
            SizeMode = ChartExportSizeMode.Custom,
            CustomWidth = targetWidth,
            CustomHeight = targetHeight,
            Scale = 1.0f,
            IncludeVisualHeader = true,
            EmbedFileMetadata = false
        };

        var bytes = await sut.RenderChartImageAsync(
            snapshot, layout, transform, options, new ThemeManager(),
            new ChartObjectManager(), new CandleStickRenderer(), config, ChartType.Candlestick, new RulerRenderer(),
            new ChartImageMetadata { Symbol = "8306-T", CompanyName = "MUFG" });

        Assert.NotEmpty(bytes);
        using var bitmap = global::SkiaSharp.SKBitmap.Decode(bytes);
        Assert.NotNull(bitmap);
        Assert.Equal(targetWidth, bitmap.Width);
        Assert.Equal(targetHeight, bitmap.Height);
    }

    [Fact]
    public async Task RenderChartPreviewAsync_CustomSize_ScalesProportionallyFromTargetDimensions()
    {
        var (snapshot, layout, transform, config) = CreateTestContext();
        var sut = new ChartImageExportService();

        var smallerOptions = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Png,
            SizeMode = ChartExportSizeMode.Custom,
            CustomWidth = 800,
            CustomHeight = 483,
            Scale = 1.0f,
            IncludeVisualHeader = true
        };
        var largerOptions = smallerOptions with
        {
            CustomWidth = 1600,
            CustomHeight = 965
        };

        var smallPreview = await sut.RenderChartPreviewAsync(
            snapshot, layout, transform, smallerOptions, new ThemeManager(),
            new ChartObjectManager(), new CandleStickRenderer(), config, ChartType.Candlestick, new RulerRenderer(),
            new ChartImageMetadata { Symbol = "8306-T" }, previewMaxWidth: 480);
        var largePreview = await sut.RenderChartPreviewAsync(
            snapshot, layout, transform, largerOptions, new ThemeManager(),
            new ChartObjectManager(), new CandleStickRenderer(), config, ChartType.Candlestick, new RulerRenderer(),
            new ChartImageMetadata { Symbol = "8306-T" }, previewMaxWidth: 480);

        using var smallBitmap = global::SkiaSharp.SKBitmap.Decode(smallPreview);
        using var largeBitmap = global::SkiaSharp.SKBitmap.Decode(largePreview);
        Assert.Equal(480, smallBitmap.Width);
        Assert.Equal(290, smallBitmap.Height);
        Assert.Equal(480, largeBitmap.Width);
        Assert.Equal(290, largeBitmap.Height);
    }

    [Fact]
    public async Task RenderChartImageAsync_IncludeCrosshair_WithAndWithoutAnchor_RendersCrosshairPixels()
    {
        var (snapshot, layout, _, config) = CreateTestContext();
        var transform = ChartExportTransformHelper.CreateExportTransform(
            layout, snapshot, ChartType.Candlestick, snapshot.Candles, false, true, PriceScaleType.Linear);
        var sut = new ChartImageExportService();
        var objectManager = new ChartObjectManager();
        var renderer = new CandleStickRenderer();
        var rulerRenderer = new RulerRenderer();
        var themeManager = new ThemeManager();
        var metadata = new ChartImageMetadata { Symbol = "8306-T" };

        var baseline = await sut.RenderChartImageAsync(
            snapshot, layout, transform,
            DeterministicOptions with { IncludeCrosshair = false },
            themeManager, objectManager, renderer, config, ChartType.Candlestick, rulerRenderer, metadata);

        var withAnchor = await sut.RenderChartImageAsync(
            snapshot, layout, transform,
            DeterministicOptions with
            {
                IncludeCrosshair = true,
                CrosshairAnchor = new ExportCrosshairAnchor(snapshot.Candles[10].Timestamp, 110m, 10, 0.5, 0.5)
            },
            themeManager, objectManager, renderer, config, ChartType.Candlestick, rulerRenderer, metadata);

        var withFallback = await sut.RenderChartImageAsync(
            snapshot, layout, transform,
            DeterministicOptions with { IncludeCrosshair = true, CrosshairAnchor = null },
            themeManager, objectManager, renderer, config, ChartType.Candlestick, rulerRenderer, metadata);

        Assert.NotEqual(baseline, withAnchor);
        Assert.NotEqual(baseline, withFallback);
    }

    [Fact]
    public void CreateExportTransform_ReverseWatch_ConfiguresVolumeRangeFromBounds()
    {
        var (snapshot, layout, _, _) = CreateTestContext();
        var points = new List<StockAnalyzer.Core.Models.Analysis.ReverseWatchCurvePoint>
        {
            new()
            {
                Date = snapshot.Candles[0].Timestamp,
                PriceAverage = 100m,
                VolumeAverage = 1000m,
                Open = 100m,
                High = 105m,
                Low = 95m,
                Close = 100m,
                Volume = 1000m,
                Index = 0,
                Phase = StockAnalyzer.Core.Models.Analysis.ReverseWatchPhase.Phase1
            },
            new()
            {
                Date = snapshot.Candles[1].Timestamp,
                PriceAverage = 120m,
                VolumeAverage = 5000m,
                Open = 115m,
                High = 125m,
                Low = 110m,
                Close = 120m,
                Volume = 5000m,
                Index = 1,
                Phase = StockAnalyzer.Core.Models.Analysis.ReverseWatchPhase.Phase2
            }
        };
        var bounds = new StockAnalyzer.Core.Models.Analysis.ReverseWatchCurveBounds
        {
            MinVolume = 1000m,
            MaxVolume = 5000m,
            MinPrice = 100m,
            MaxPrice = 120m
        };
        var rwData = new StockAnalyzer.Core.Models.Analysis.ReverseWatchCurveData
        {
            Points = points,
            Bounds = bounds,
            Period = 20,
            StockCode = "TEST"
        };

        var transform = ChartExportTransformHelper.CreateExportTransform(
            layout, snapshot, ChartType.ReverseWatch, snapshot.Candles, false, true, PriceScaleType.Linear, rwData);

        Assert.Equal(ChartAxisMode.Volume, transform.Mode);
        var leftPoint = transform.ChartToScreen(new ChartPoint(new DateTime(1000L), 100m));
        var rightPoint = transform.ChartToScreen(new ChartPoint(new DateTime(5000L), 120m));
        Assert.True(rightPoint.X > leftPoint.X);
        Assert.True(leftPoint.Y > rightPoint.Y);
    }

    [Fact]
    public async Task RenderChartImageAsync_JpegWithEmbedMetadata_InjectsApp1ExifSegment()
    {
        var (snapshot, layout, transform, config) = CreateTestContext();
        var sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Jpeg,
            Quality = 85,
            EmbedFileMetadata = true,
            IncludeVisualHeader = false
        };
        var metadata = new ChartImageMetadata
        {
            Symbol = "8306-T",
            // Japanese sample company name for JPEG EXIF verification.
            CompanyName = "\u4E09\u83F1UFJ",
            Timeframe = "Daily",
            IndicatorsSummary = "SMA(20)"
        };

        var bytes = await sut.RenderChartImageAsync(
            snapshot, layout, transform, options, new ThemeManager(),
            new ChartObjectManager(), new CandleStickRenderer(), config, ChartType.Candlestick, new RulerRenderer(), metadata);

        Assert.True(bytes.Length > 4);
        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xD8, bytes[1]);
        string asciiProbe = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 256));
        Assert.Contains("Exif", asciiProbe);
        Assert.Contains("8306-T", asciiProbe);
    }

    [Fact]
    public async Task RenderChartImageAsync_WebpWithEmbedMetadata_ProducesValidWebpWithoutExifInjection()
    {
        var (snapshot, layout, transform, config) = CreateTestContext();
        var sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Webp,
            Quality = 85,
            EmbedFileMetadata = true,
            IncludeVisualHeader = false
        };

        var bytes = await sut.RenderChartImageAsync(
            snapshot, layout, transform, options, new ThemeManager(),
            new ChartObjectManager(), new CandleStickRenderer(), config, ChartType.Candlestick, new RulerRenderer(),
            new ChartImageMetadata { Symbol = "8306-T" });

        Assert.True(bytes.Length > 12);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WEBP", Encoding.ASCII.GetString(bytes, 8, 4));
        using var bmp = global::SkiaSharp.SKBitmap.Decode(bytes);
        Assert.NotNull(bmp);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenderChartImageAsync_CustomRatioOutput_PreservesExactDimensionsWithAndWithoutVisualHeader(bool includeHeader)
    {
        var (snapshot, layout, transform, config) = CreateTestContext();
        var sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Png,
            SizeMode = ChartExportSizeMode.Custom,
            CustomWidth = 1000,
            CustomHeight = 500,
            Scale = 1.0f,
            IncludeVisualHeader = includeHeader,
            EmbedFileMetadata = false
        };

        var bytes = await sut.RenderChartImageAsync(
            snapshot, layout, transform, options, new ThemeManager(),
            new ChartObjectManager(), new CandleStickRenderer(), config, ChartType.Candlestick, new RulerRenderer(),
            new ChartImageMetadata { Symbol = "7203-T", CompanyName = "Toyota" });

        Assert.NotEmpty(bytes);
        using var bitmap = global::SkiaSharp.SKBitmap.Decode(bytes);
        Assert.NotNull(bitmap);
        Assert.Equal(1000, bitmap.Width);
        Assert.Equal(500, bitmap.Height);
    }

    [Fact]
    public async Task RenderChartImageAsync_TransparentPng_ProducesTransparentBackgroundPixels()
    {
        var (snapshot, layout, transform, config) = CreateTestContext();
        var sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Png,
            SizeMode = ChartExportSizeMode.Custom,
            CustomWidth = 640,
            CustomHeight = 400,
            IncludeVisualHeader = true,
            UseTransparentBackground = true,
            EmbedFileMetadata = false
        };

        var bytes = await sut.RenderChartImageAsync(
            snapshot, layout, transform, options, new ThemeManager(),
            new ChartObjectManager(), new CandleStickRenderer(), config, ChartType.Candlestick, new RulerRenderer(),
            new ChartImageMetadata { Symbol = "7203-T", CompanyName = "Toyota" });

        Assert.NotEmpty(bytes);
        using var bitmap = global::SkiaSharp.SKBitmap.Decode(bytes);
        Assert.NotNull(bitmap);
        Assert.Equal(640, bitmap.Width);
        Assert.Equal(400, bitmap.Height);
        // Top-left header corner must be fully transparent (alpha == 0)
        Assert.Equal((byte)0, bitmap.GetPixel(0, 0).Alpha);
        // Bottom-left margin corner must also be transparent
        Assert.Equal((byte)0, bitmap.GetPixel(0, bitmap.Height - 1).Alpha);
    }

    [Fact]
    public async Task RenderChartImageAsync_JpegWithTransparentFlag_DoubleGuardProducesOpaqueJpeg()
    {
        var (snapshot, layout, transform, config) = CreateTestContext();
        var sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Jpeg,
            Quality = 90,
            SizeMode = ChartExportSizeMode.Custom,
            CustomWidth = 640,
            CustomHeight = 400,
            IncludeVisualHeader = true,
            UseTransparentBackground = true,
            EmbedFileMetadata = false
        };

        var bytes = await sut.RenderChartImageAsync(
            snapshot, layout, transform, options, new ThemeManager(),
            new ChartObjectManager(), new CandleStickRenderer(), config, ChartType.Candlestick, new RulerRenderer(),
            new ChartImageMetadata { Symbol = "7203-T", CompanyName = "Toyota" });

        Assert.NotEmpty(bytes);
        // JPEG SOI marker 0xFF 0xD8
        Assert.True(bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8);
        using var bitmap = global::SkiaSharp.SKBitmap.Decode(bytes);
        Assert.NotNull(bitmap);
        Assert.Equal((byte)255, bitmap.GetPixel(0, 0).Alpha);
        Assert.Equal((byte)255, bitmap.GetPixel(0, bitmap.Height - 1).Alpha);
    }
}
