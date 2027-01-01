using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Moq;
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

    private static IChartRenderSettings StyleSettings(ChartType type, IThemeManager theme)
    {
        var settings = new Mock<IChartRenderSettings>();
        settings.SetupGet(s => s.ThemeManager).Returns(theme);
        settings.SetupGet(s => s.ChartType).Returns(type);
        settings.SetupGet(s => s.LineChartColor).Returns(new HsvData(1, 210, 1, 1));
        settings.SetupGet(s => s.AreaChartColor).Returns(new HsvData(1, 60, 1, 1));
        settings.SetupGet(s => s.OhlcBullishColor).Returns(new HsvData(1, 120, 1, 1));
        settings.SetupGet(s => s.OhlcBearishColor).Returns(new HsvData(1, 0, 1, 1));
        settings.SetupGet(s => s.DotUpColor).Returns(new HsvData(1, 180, 1, 1));
        settings.SetupGet(s => s.DotDownColor).Returns(new HsvData(1, 240, 1, 1));
        return settings.Object;
    }

    [Fact]
    public void ZeroBarsDisableSwitchingAndOneBarIsPreservedWithoutSyntheticData()
    {
        var (original, layout, transform, _) = CreateTestContext();
        var settings = StyleSettings(ChartType.Candlestick, new ThemeManager());
        Assert.Null(ExportChartTypeContext.CaptureAlternatives(ChartDataSnapshot.Empty, layout, transform, settings, 105m, null));
        var single = new ChartDataSnapshot(candles: new[] { original.Candles[0] }, startIndex: 0, count: 1);
        Assert.False(ExportChartTypeContext.CanSwitch(single, ChartType.Area));
        var alternatives = ExportChartTypeContext.CaptureAlternatives(single, layout, transform, settings, 105m, null);
        Assert.NotNull(alternatives);
        Assert.All(alternatives.Values, c => Assert.Equal(original.Candles[0], Assert.Single(c.Snapshot.Candles)));
    }

    [Fact]
    public void RawStyleMatrixKeepsTheViewportAndMatchesDirectProfileSettings()
    {
        var (snapshot, layout, transform, _) = CreateTestContext();
        var theme = new ThemeManager();
        Assert.Equal(5, ExportChartTypeContext.RawStyles.Count);
        foreach (var source in Enum.GetValues<ChartType>())
        {
            var original = new ChartDataSnapshot(snapshot, source);
            var settings = StyleSettings(source, theme);
            var contexts = ExportChartTypeContext.CaptureAlternatives(original, layout, transform, settings, 105m, null);
            if (!ExportChartTypeContext.RawStyles.Contains(source))
            {
                Assert.Null(contexts);
                continue;
            }
            Assert.NotNull(contexts);
            Assert.Equal(4, contexts.Count);
            Assert.False(contexts.ContainsKey(source));
            foreach (var (target, context) in contexts)
            {
                Assert.Equal(source, original.ChartType);
                Assert.Equal(source, settings.ChartType);
                Assert.Equal(target, context.Snapshot.ChartType);
                Assert.Same(original.Candles, context.Snapshot.Candles);
                Assert.Equal(original.StartIndex, context.Snapshot.StartIndex);
                Assert.Equal(original.MinPrice, context.Snapshot.MinPrice);
                Assert.Equal(original.MaxPrice, context.Snapshot.MaxPrice);
                Assert.Same(transform, context.Transform);
                var direct = StyleSettings(target, theme);
                var expected = ChartTypeProfileRegistry.Get(target).CreateRenderConfig(direct, 105m,
                    original.StartIndex, original.VisibleCandleCount, default, transform, 1.0);
                Assert.Equal(expected.GetType(), context.Config.GetType());
                Assert.Equal(expected.ChartType, context.Config.ChartType);
                Assert.Equal(expected.ReversalLabelColor.Color, context.Config.ReversalLabelColor.Color);
                Assert.Equal(expected.PriceLabelColor.Color, context.Config.PriceLabelColor.Color);
            }
        }
    }

    [Theory]
    [InlineData(ChartType.Line, ImageExportFormat.Png)]
    [InlineData(ChartType.Area, ImageExportFormat.Jpeg)]
    [InlineData(ChartType.OHLCBar, ImageExportFormat.Webp)]
    [InlineData(ChartType.Dot, ImageExportFormat.Png)]
    public async Task AlternativeMatchesDirectLayeredRenderForPreviewAndSave(ChartType target, ImageExportFormat format)
    {
        var f = CreateLayeredFixture();
        var scene = BuildScene(f);
        var theme = new ThemeManager();
        var source = StyleSettings(ChartType.Candlestick, theme);
        var direct = StyleSettings(target, theme);
        var alternative = ExportChartTypeContext.CaptureAlternatives(f.Snapshot, f.Layout, f.Transform, source, 105m, null)![target];
        var profile = ChartTypeProfileRegistry.Get(target);
        var config = profile.CreateRenderConfig(direct, 105m, f.Snapshot.StartIndex,
            f.Snapshot.VisibleCandleCount, default, f.Transform, 1.0);
        var options = DeterministicOptions with { Format = format };
        var service = new ChartImageExportService();
        var metadata = new ChartImageMetadata { Symbol = "TEST" };
        foreach (bool preview in new[] { true, false })
        {
            async Task<byte[]> Render(ChartDataSnapshot data, IChartRenderConfig style, IChartRenderer renderer)
            {
                using var owned = renderer as IDisposable;
                return preview
                    ? await service.RenderLayeredChartPreviewAsync(data, f.Layout, f.Transform, options, theme,
                        f.Manager, renderer, style, target, new RulerRenderer(), metadata, scene, 480)
                    : await service.RenderLayeredChartImageAsync(data, f.Layout, f.Transform, options, theme,
                        f.Manager, renderer, style, target, new RulerRenderer(), metadata, scene);
            }
            using var expected = global::SkiaSharp.SKBitmap.Decode(await Render(new ChartDataSnapshot(f.Snapshot, target), config, profile.CreateRenderer()));
            using var actual = global::SkiaSharp.SKBitmap.Decode(await Render(alternative.Snapshot, alternative.Config, alternative.CreateRenderer()));
            Assert.NotNull(expected);
            Assert.NotNull(actual);
            Assert.Equal(expected.Width, actual.Width);
            Assert.Equal(expected.Height, actual.Height);
            Assert.True(expected.GetPixelSpan().SequenceEqual(actual.GetPixelSpan()));
        }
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

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task GaplessExport_UsesFullMapForPaddedSlice(int start)
    {
        var (source, layout, _, template) = CreateTestContext();
        var bars = source.Candles;
        var snapshot = new ChartDataSnapshot(coreCandles: bars, timeframe: "Daily",
            startIndex: start, count: bars.Count - start, allCandles: bars);
        var transform = ChartExportTransformHelper.CreateExportTransform(
            layout, snapshot, ChartType.Candlestick, bars, false, true, PriceScaleType.Linear);
        var times = bars.Select(c => c.Timestamp).ToArray();
        var left = times[start].AddHours(-12);
        Assert.Equal(StockAnalyzer.Core.Rendering.AiChartTimeAxis.BarPosition(times, left), transform.GetMinIndex(), 9);
        double previous = double.NegativeInfinity;
        foreach (var bar in snapshot.Candles)
        {
            double x = transform.GetXFromTime(bar.Timestamp);
            Assert.InRange(x, 0, transform.ViewportWidth);
            Assert.True(x > previous);
            previous = x;
        }

        var theme = new ThemeManager();
        var config = ((CandlestickRenderConfig)template) with
        {
            Transform = transform, ThemeManager = theme,
            VisibleStartIndex = start, VisibleCandleCount = snapshot.Candles.Count
        };
        var png = await new ChartImageExportService().RenderChartImageAsync(
            snapshot, layout, transform, DeterministicOptions, theme, new ChartObjectManager(),
            new CandleStickRenderer(), config, ChartType.Candlestick, new RulerRenderer(),
            new ChartImageMetadata { Symbol = "8306-T" });
        using var bitmap = global::SkiaSharp.SKBitmap.Decode(png);
        Assert.NotNull(bitmap);
        Assert.Equal((int)layout.TotalBounds.Width, bitmap.Width);
        Assert.Equal((int)layout.TotalBounds.Height, bitmap.Height);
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
    // IR03: real, pinned non-last bullish/bearish candles; the neutral bar is not a body-color oracle.
    internal static (ChartDataSnapshot Snapshot, ChartLayoutContext Layout, GenericCoordinateTransform Transform,
        CandlestickRenderConfig Config, ThemeManager Theme) CreateIr03Fixture(bool withIndicator = false)
    {
        var candles = new List<CoreCandleData>();
        for (int i = 0; i < 8; i++)
        {
            decimal open = 100m;
            decimal close = i == 3 ? 100m : (i % 2 == 0 ? 90m : 110m);
            candles.Add(new CoreCandleData(new DateTime(2026, 1, 1).AddDays(i),
                open, 120m, 80m, close, 1000));
        }
        var settings = new List<CoreIndicatorSettings>();
        var results = new Dictionary<string, StockAnalyzer.Core.Models.Indicators.IIndicatorResult>();
        if (withIndicator)
        {
            var indicator = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(
                IndicatorType.SMA, new StockAnalyzer.Core.Models.Parameters.CoreSmaParameter { Period = 2 });
            Assert.NotNull(indicator);
            var setting = indicator!.GetDefaultSettings();
            setting.Id = "ir03_sma2";
            setting.IsEnabled = true;
            setting.IsOverlay = true;
            settings.Add(setting);
            results.Add(setting.Id, indicator.Calculate(candles));
        }
        var snapshot = new ChartDataSnapshot(candles: candles, symbol: "IR03", timeframe: "Daily",
            indicatorSettings: settings, indicatorResults: results, startIndex: 0, count: candles.Count,
            visibleCandleCount: candles.Count);
        var layout = ChartLayoutService.CreateLayout(new Rect(0, 0, 441, 319), ChartType.Candlestick,
            settings, false, true);
        var transform = ChartExportTransformHelper.CreateExportTransform(layout, snapshot, ChartType.Candlestick,
            candles, false, true, PriceScaleType.Linear);
        var (_, _, _, template) = CreateTestContext();
        var theme = new ThemeManager();
        var config = ((CandlestickRenderConfig)template) with
        {
            ThemeManager = theme, Transform = transform, VisibleCandleCount = candles.Count,
            BullishColor = IndicatorColor.FromRgb(41, 193, 117),
            BearishColor = IndicatorColor.FromRgb(211, 57, 89),
            NeutralColor = IndicatorColor.FromRgb(71, 99, 171)
        };
        return (snapshot, layout, transform, config, theme);
    }

    internal sealed class Ir03Directory : IDisposable
    {
        private readonly DirectoryInfo _directory;
        private readonly string? _cleanupRoot;

        private Ir03Directory(DirectoryInfo directory, string? cleanupRoot)
        {
            _directory = directory;
            _cleanupRoot = cleanupRoot;
        }

        public string DirectoryPath => _directory.FullName;
        public bool KeepEvidence => _cleanupRoot is null;

        public static Ir03Directory Create(string scenario)
        {
            string prefix = "ir03_" + scenario + "_";
            string? evidenceRoot = Environment.GetEnvironmentVariable("SA_IR03_EVIDENCE_DIR");
            if (string.IsNullOrWhiteSpace(evidenceRoot))
            {
                string tempRoot = Path.GetFullPath(Path.GetTempPath());
                return new Ir03Directory(Directory.CreateTempSubdirectory(prefix), tempRoot);
            }

            if (!Path.IsPathFullyQualified(evidenceRoot))
                throw new ArgumentException("IR03 evidence retention requires an absolute directory.");
            var retained = Directory.CreateDirectory(
                Path.Combine(Path.GetFullPath(evidenceRoot), prefix + Guid.NewGuid().ToString("N")));
            return new Ir03Directory(retained, cleanupRoot: null);
        }

        public void Dispose()
        {
            if (_cleanupRoot is null) return;
            // Cleanup is restricted to the one immediate child atomically created for this test.
            if (Path.GetRelativePath(_cleanupRoot, DirectoryPath) != _directory.Name)
                throw new IOException("Refusing to clean an IR03 directory outside its temporary root.");
            RemoveOwnedTree(_directory);
        }

        private static void RemoveOwnedTree(DirectoryInfo directory)
        {
            if (!directory.Exists) return;
            RejectReparsePoint(directory);
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                RejectReparsePoint(entry);
                if (entry is DirectoryInfo child)
                    RemoveOwnedTree(child);
                else
                    entry.Delete();
            }
            directory.Delete(); // Never recursively delete a parent or follow a linked entry.
        }

        private static void RejectReparsePoint(FileSystemInfo entry)
        {
            if ((File.GetAttributes(entry.FullName) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing to follow a reparse point while cleaning an IR03 fixture.");
        }
    }

    public static IEnumerable<object[]> Ir03RasterCases()
    {
        foreach (var size in new[] { "current", "custom", "fhd" })
        foreach (var header in new[] { false, true })
        foreach (var theme in new[] { "current", "dark", "light", "override" })
            yield return new object[] { size, header, theme };
    }

    [Theory]
    [MemberData(nameof(Ir03RasterCases))]
    public async Task Ir03_PreviewAndSavedPng_PreserveExactDimensionsAndConfiguredBodyInteriors(
        string size, bool header, string themeName)
    {
        var f = CreateIr03Fixture();
        var originalTheme = f.Theme.CurrentTheme;
        var originalLayout = f.Layout.TotalBounds;
        var first = f.Snapshot.Candles[1];
        var second = f.Snapshot.Candles[2];
        var point1 = new ChartPoint(first.Timestamp, (first.Open + first.Close) / 2);
        var point2 = new ChartPoint(second.Timestamp, (second.Open + second.Close) / 2);
        var originalPoint1 = f.Transform.ChartToScreen(point1);
        var originalPoint2 = f.Transform.ChartToScreen(point2);
        var originalMetadata = f.Transform.Metadata;
        double totalHeight = 319 + (header ? 52 : 0);
        double fit = Math.Min(1920.0 / 441, 1080 / totalHeight);
        int width = size == "custom" ? 800 : size == "fhd" ? (int)Math.Round(441 * fit) : 441;
        int height = size == "custom" ? 483 : size == "fhd" ? 1080 : (int)totalHeight;
        float fullScale = size == "fhd" ? (float)fit : 1f;
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Png, IncludeVisualHeader = header, EmbedFileMetadata = false,
            IncludeCrosshair = false, UseTransparentBackground = false, Scale = fullScale,
            CustomWidth = size == "custom" ? 800 : null,
            CustomHeight = size == "custom" ? 483 : null,
            ThemeMode = themeName == "current" ? ChartImageExportThemeMode.Current
                : themeName == "light" ? ChartImageExportThemeMode.Light : ChartImageExportThemeMode.Dark,
            OverrideThemeColors = themeName == "override" ? ThemeColors.Light with
            {
                ChartBackground = IndicatorColor.FromRgb(237, 226, 199),
                Bullish = IndicatorColor.FromRgb(255, 0, 255),
                Bearish = IndicatorColor.FromRgb(0, 255, 255)
            } : null
        };
        using var work = Ir03Directory.Create(size + "_" + header + "_" + themeName);
        string directory = work.DirectoryPath;
        var sut = new ChartImageExportService();
        using var renderer = new CandleStickRenderer();
        using var ruler = new RulerRenderer();
        var manager = new ChartObjectManager();
        var metadata = new ChartImageMetadata { Symbol = "IR03", GeneratedAt = new DateTime(2026, 1, 9) };
        var preview = await sut.RenderChartPreviewAsync(f.Snapshot, f.Layout, f.Transform, options,
            f.Theme, manager, renderer, f.Config, ChartType.Candlestick, ruler, metadata, 300);
        var full = await sut.RenderChartImageAsync(f.Snapshot, f.Layout, f.Transform, options,
            f.Theme, manager, renderer, f.Config, ChartType.Candlestick, ruler, metadata);
        string target = Path.Combine(directory, "chart.png");
        Assert.True(await sut.ExportToFileAsync(target, full));
        var saved = await File.ReadAllBytesAsync(target);
        Assert.Equal(full, saved);
        Assert.Equal(new[] { target }, Directory.GetFiles(directory));

        var sampleLayout = size == "custom"
            ? ChartLayoutService.CreateLayout(new Rect(0, 0, 800, 483 - (header ? 52 : 0)),
                ChartType.Candlestick, f.Snapshot.IndicatorSettings, false, true,
                f.Layout.MarginTop, f.Layout.MarginBottom, f.Layout.MarginRight, f.Layout.MarginLeft)
            : f.Layout;
        var sampleTransform = size == "custom"
            ? ChartExportTransformHelper.CreateExportTransform(sampleLayout, f.Snapshot, ChartType.Candlestick,
                f.Snapshot.Candles, false, true, PriceScaleType.Linear)
            : f.Transform;
        var colors = new[] { new global::SkiaSharp.SKColor(41, 193, 117, 255),
            new global::SkiaSharp.SKColor(211, 57, 89, 255) };
        var points = new[] { point1, point2 };
        var observations = new List<string>();
        void Check(byte[] bytes, int expectedWidth, int expectedHeight, float scale, string kind)
        {
            using var bitmap = global::SkiaSharp.SKBitmap.Decode(bytes);
            Assert.NotNull(bitmap);
            Assert.Equal(expectedWidth, bitmap.Width);
            Assert.Equal(expectedHeight, bitmap.Height);
            for (int i = 0; i < points.Length; i++)
            {
                var local = sampleTransform.ChartToScreen(points[i]);
                int x = (int)Math.Floor((local.X + sampleLayout.ChartArea.Left) * scale);
                int y = (int)Math.Floor((local.Y + sampleLayout.ChartArea.Top + (header ? 52 : 0)) * scale);
                // A 3x3 interior patch, not a whole-image color histogram or the wick/last candle.
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    Assert.Equal(colors[i], bitmap.GetPixel(x + dx, y + dy));
                observations.Add($"{kind}: {bitmap.Width}x{bitmap.Height}; bar={i + 1}; x={x}; y={y}; expected=actual={colors[i]}");
            }
        }
        Check(saved, width, height, fullScale, "saved");
        double ratio = Math.Min(1.0, 300.0 / width);
        Check(preview, (int)Math.Round(width * ratio), (int)Math.Round(height * ratio),
            (float)(fullScale * ratio), "preview");
        Assert.Equal(originalPoint1, f.Transform.ChartToScreen(point1));
        Assert.Equal(originalPoint2, f.Transform.ChartToScreen(point2));
        Assert.Equal(originalMetadata, f.Transform.Metadata);
        Assert.Equal(originalLayout, f.Layout.TotalBounds);
        Assert.Same(originalTheme, f.Theme.CurrentTheme);
        Assert.Same(f.Transform, f.Config.Transform);
        Assert.Equal(0, f.Snapshot.StartIndex);
        Assert.Equal(8, f.Snapshot.Candles.Count);
        if (work.KeepEvidence)
        {
            await File.WriteAllBytesAsync(Path.Combine(directory, "preview.evidence"), preview);
            await File.WriteAllLinesAsync(Path.Combine(directory, "observations.txt"), observations);
        }
    }
}
