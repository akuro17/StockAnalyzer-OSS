using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services.Export;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

public sealed class IndicatorImageExportServiceTests
{
    private static (ChartDataSnapshot Snapshot, ChartLayoutContext Layout, ICoordinateTransform Transform, IChartRenderConfig Config, List<CoreIndicatorSettings> Settings) CreateIndicatorContext()
    {
        var candles = new List<CoreCandleData>();
        var baseDate = new DateTime(2026, 1, 1);
        for (int i = 0; i < 30; i++)
        {
            decimal open = 100m + i * 1.5m;
            decimal close = open + (i % 2 == 0 ? 3m : -1m);
            candles.Add(new CoreCandleData(
                baseDate.AddDays(i),
                open,
                Math.Max(open, close) + 2m,
                Math.Min(open, close) - 2m,
                close,
                1000 + i * 50));
        }

        var smaSetting = new CoreIndicatorSettings
        {
            Id = "sma_5",
            DisplayName = "SMA(5)",
            TypeEnum = IndicatorType.SMA,
            IsEnabled = true,
            IsOverlay = true,
            Color = IndicatorColor.FromRgb(255, 165, 0),
            Thickness = 2.0
        };

        var rsiSetting = new CoreIndicatorSettings
        {
            Id = "rsi_14",
            DisplayName = "RSI(14)",
            TypeEnum = IndicatorType.RSI,
            IsEnabled = true,
            IsOverlay = false,
            Color = IndicatorColor.FromRgb(0, 180, 255),
            Thickness = 2.0
        };

        var allNullSetting = new CoreIndicatorSettings
        {
            Id = "rsi_null",
            DisplayName = "RSI(Empty)",
            TypeEnum = IndicatorType.RSI,
            IsEnabled = true,
            IsOverlay = false,
            Color = IndicatorColor.FromRgb(255, 0, 255),
            Thickness = 2.0
        };

        var smaValues = Enumerable.Range(0, 30).Select(i => (decimal?)(101m + i * 1.5m)).ToList();
        var rsiValues = Enumerable.Range(0, 30).Select(i => (decimal?)(35m + (i % 10) * 4m)).ToList();
        var nullValues = Enumerable.Repeat((decimal?)null, 30).ToList();

        var results = new Dictionary<string, IIndicatorResult>
        {
            [smaSetting.Id] = IndicatorResult.Success(smaValues),
            [rsiSetting.Id] = IndicatorResult.Success(rsiValues),
            [allNullSetting.Id] = IndicatorResult.Success(nullValues)
        };

        var settings = new List<CoreIndicatorSettings> { smaSetting, rsiSetting, allNullSetting };
        var snapshot = new ChartDataSnapshot(
            candles: candles,
            symbol: "7203-T",
            timeframe: "Daily",
            indicatorResults: results,
            indicatorSettings: settings,
            startIndex: 0,
            count: 30);

        var bounds = new Rect(0, 0, 800, 500);
        var layout = ChartLayoutService.CreateLayout(bounds, ChartType.Candlestick, settings, true, true);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 500);
        var themeManager = new ThemeManager();

        var config = new CandlestickRenderConfig(
            ThemeManager: themeManager,
            ChartType: ChartType.Candlestick,
            CurrentPrice: 145.0,
            BullishColor: IndicatorColor.FromRgb(0, 200, 0),
            BearishColor: IndicatorColor.FromRgb(200, 0, 0),
            NeutralColor: IndicatorColor.FromRgb(128, 128, 128),
            ReversalLabelColor: new NamedColor("Green", "#00FF00"),
            PriceLabelColor: new NamedColor("White", "#FFFFFF"),
            VisibleStartIndex: 0,
            VisibleCandleCount: 30,
            Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false,
            ShowGhostProjections: false,
            GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: false,
            RenderScaling: 1.0,
            IsSubWindowVisible: true,
            InvertOscillator: false,
            DefaultDrawingThickness: 1.0,
            CrosshairLabelVisible: false,
            MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null,
            MultiWaveBearishColor: null);

        return (snapshot, layout, transform, config, settings);
    }

    [Fact]
    public void ChartLayoutProviderBase_SingleSubPanelWithoutMainWindow_OmitsLeadingPanelGap()
    {
        var (_, _, _, _, settings) = CreateIndicatorContext();
        var rsiOnly = new[] { settings[1] };
        var bounds = new Rect(0, 0, 800, 400);

        var layout = ChartLayoutService.CreateLayout(
            bounds,
            ChartType.Candlestick,
            rsiOnly,
            showIndicators: true,
            isMainWindowVisible: false);

        Assert.Single(layout.PanelAreas);
        var panel = layout.PanelAreas[0];
        double expectedTop = bounds.Y + layout.MarginTop;
        double expectedHeight = bounds.Height - layout.MarginTop - layout.MarginBottom;
        Assert.Equal(expectedTop, panel.Top, 3);
        Assert.Equal(expectedHeight, panel.Height, 3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ChartLayoutProviderBase_SubPanelsWithoutMainWindow_StayWithinVerticalMargins(int panelCount)
    {
        var (_, _, _, _, settings) = CreateIndicatorContext();
        var subIndicators = Enumerable.Range(0, panelCount)
            .Select(i => new CoreIndicatorSettings
            {
                Id = $"sub_{i}",
                DisplayName = $"Sub_{i}",
                TypeEnum = IndicatorType.RSI,
                IsEnabled = true,
                IsOverlay = false,
                Color = settings[1].Color,
                Thickness = 2.0
            })
            .ToList();
        var bounds = new Rect(0, 0, 800, 400);

        var layout = ChartLayoutService.CreateLayout(
            bounds,
            ChartType.Candlestick,
            subIndicators,
            showIndicators: true,
            isMainWindowVisible: false);

        Assert.Equal(panelCount, layout.PanelAreas.Count);
        Assert.Equal(bounds.Y + layout.MarginTop, layout.PanelAreas[0].Top, 6);
        Assert.True(layout.PanelAreas[^1].Bottom <= bounds.Y + bounds.Height - layout.MarginBottom + 1e-6);
        Assert.Equal(bounds.Y + bounds.Height - layout.MarginBottom, layout.PanelAreas[^1].Bottom, 6);
        if (panelCount == 2)
        {
            Assert.Equal(ChartTheme.PanelGap, layout.PanelAreas[1].Top - layout.PanelAreas[0].Bottom, 6);
        }
    }

    [Fact]
    public async Task RenderSingleIndicatorImageAsync_SubPanelTransparentPng_HasTransparentBackgroundAndDrawnPixels()
    {
        var (snapshot, layout, transform, config, settings) = CreateIndicatorContext();
        IIndicatorImageExportService sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Png,
            SizeMode = ChartExportSizeMode.Custom,
            CustomWidth = 600,
            CustomHeight = 300,
            IncludeVisualHeader = false,
            UseTransparentBackground = true,
            EmbedFileMetadata = false
        };

        byte[] pngBytes = await sut.RenderSingleIndicatorImageAsync(
            snapshot, layout, transform, settings[1], options, new ThemeManager(),
            config, ChartType.Candlestick, new ChartImageMetadata { Symbol = "7203-T", CompanyName = "Toyota" });

        Assert.NotEmpty(pngBytes);
        using var bmp = SKBitmap.Decode(pngBytes);
        Assert.NotNull(bmp);
        Assert.Equal(600, bmp.Width);
        Assert.Equal(300, bmp.Height);
        Assert.Equal((byte)0, bmp.GetPixel(0, 0).Alpha);

        bool hasNonTransparentPixel = false;
        for (int y = 0; y < bmp.Height && !hasNonTransparentPixel; y += 2)
        {
            for (int x = 0; x < bmp.Width; x += 2)
            {
                if (bmp.GetPixel(x, y).Alpha > 0)
                {
                    hasNonTransparentPixel = true;
                    break;
                }
            }
        }
        Assert.True(hasNonTransparentPixel);
    }

    [Theory]
    [InlineData("IndicatorAuto")]
    [InlineData("PriceRange")]
    public async Task RenderSingleIndicatorImageAsync_OverlayIndicator_SupportsScaleModesAndJpegDoubleGuard(string scaleMode)
    {
        var (snapshot, layout, transform, config, settings) = CreateIndicatorContext();
        IIndicatorImageExportService sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Jpeg,
            Quality = 88,
            SizeMode = ChartExportSizeMode.Custom,
            CustomWidth = 600,
            CustomHeight = 300,
            IncludeVisualHeader = false,
            UseTransparentBackground = true,
            IndicatorYAxisScaleMode = scaleMode,
            EmbedFileMetadata = false
        };

        byte[] jpegBytes = await sut.RenderSingleIndicatorImageAsync(
            snapshot, layout, transform, settings[0], options, new ThemeManager(),
            config, ChartType.Candlestick, new ChartImageMetadata { Symbol = "7203-T" });

        Assert.NotEmpty(jpegBytes);
        using var bmp = SKBitmap.Decode(jpegBytes);
        Assert.NotNull(bmp);
        Assert.Equal((byte)255, bmp.GetPixel(0, 0).Alpha);
    }

    [Fact]
    public async Task RenderSingleIndicatorImageAsync_AllNullIndicator_ReturnsEmptyWithoutThrowing()
    {
        var (snapshot, layout, transform, config, settings) = CreateIndicatorContext();
        IIndicatorImageExportService sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Png,
            SizeMode = ChartExportSizeMode.Custom,
            CustomWidth = 600,
            CustomHeight = 300,
            IncludeVisualHeader = false,
            EmbedFileMetadata = false
        };

        byte[] bytes = await sut.RenderSingleIndicatorImageAsync(
            snapshot, layout, transform, settings[2], options, new ThemeManager(),
            config, ChartType.Candlestick, new ChartImageMetadata { Symbol = "7203-T" });

        Assert.Empty(bytes);
    }

    [Fact]
    public async Task ExportIndicatorsToDirectoryAsync_ReusesSurfaceCleanlySkipsAllNullAndDeduplicatesNames()
    {
        var (snapshot, layout, transform, config, settings) = CreateIndicatorContext();
        // Add a second indicator with the same display name as settings[1] to verify _2 suffixing
        var duplicateRsi = new CoreIndicatorSettings
        {
            Id = "rsi_14_dup",
            DisplayName = "RSI(14)",
            TypeEnum = IndicatorType.RSI,
            IsEnabled = true,
            IsOverlay = false,
            Color = IndicatorColor.FromRgb(255, 80, 80),
            Thickness = 2.0
        };
        var resultsWithDup = new Dictionary<string, IIndicatorResult>(snapshot.IndicatorResults!)
        {
            [duplicateRsi.Id] = snapshot.IndicatorResults![settings[1].Id]
        };
        var allSettings = new List<CoreIndicatorSettings>(settings) { duplicateRsi };
        var batchSnapshot = new ChartDataSnapshot(
            candles: snapshot.Candles,
            symbol: "7203-T",
            timeframe: "Daily",
            indicatorResults: resultsWithDup,
            indicatorSettings: allSettings,
            startIndex: 0,
            count: snapshot.Candles.Count);

        string tempDir = Path.Combine(Path.GetTempPath(), $"ind_batch_export_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            IIndicatorImageExportService sut = new ChartImageExportService();
            var options = new ChartImageExportOptions
            {
                Format = ImageExportFormat.Png,
                SizeMode = ChartExportSizeMode.Custom,
                CustomWidth = 500,
                CustomHeight = 250,
                IncludeVisualHeader = false,
                UseTransparentBackground = true,
                EmbedFileMetadata = false
            };

            var metadata = new ChartImageMetadata
            {
                Symbol = "7203-T",
                CompanyName = "Toyota",
                GeneratedAt = new DateTime(2026, 2, 15, 12, 0, 0)
            };

            var result = await sut.ExportIndicatorsToDirectoryAsync(
                batchSnapshot,
                layout,
                transform,
                allSettings,
                tempDir,
                options,
                new ThemeManager(),
                config,
                ChartType.Candlestick,
                metadata);

            Assert.Equal(4, result.TotalRequested);
            Assert.Equal(3, result.SucceededCount);
            Assert.Equal(1, result.SkippedCount);

            var skippedItem = Assert.Single(result.Items, x => !x.Succeeded);
            Assert.Equal("rsi_null", skippedItem.IndicatorId);
            Assert.Equal("INDICATOR_ALL_NULL", skippedItem.SkipReason);

            var succeededPaths = result.Items.Where(x => x.Succeeded).Select(x => x.FilePath!).ToList();
            Assert.Equal(3, succeededPaths.Count);
            Assert.Equal(3, succeededPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Contains(succeededPaths, p => Path.GetFileNameWithoutExtension(p).EndsWith("_2", StringComparison.Ordinal));

            foreach (var path in succeededPaths)
            {
                Assert.True(File.Exists(path));
                byte[] bytes = await File.ReadAllBytesAsync(path);
                using var bmp = SKBitmap.Decode(bytes);
                Assert.NotNull(bmp);
                Assert.Equal(500, bmp.Width);
                Assert.Equal(250, bmp.Height);
                // Reused surface must be cleanly cleared to transparent before each indicator
                Assert.Equal((byte)0, bmp.GetPixel(0, 0).Alpha);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RenderSingleIndicatorImageAsync_OverlayIndicatorAuto_AlignsAxisAndDrawsOffPriceOverlay()
    {
        var (snapshot, layout, transform, config, settings) = CreateIndicatorContext();
        // Overlay indicator whose values (500..530) sit completely outside candle range (100..150)
        var highOverlay = new CoreIndicatorSettings
        {
            Id = "sma_high",
            DisplayName = "SMA(High)",
            TypeEnum = IndicatorType.SMA,
            IsEnabled = true,
            IsOverlay = true,
            Color = IndicatorColor.FromRgb(255, 80, 0),
            Thickness = 3.0
        };
        var highValues = Enumerable.Range(0, snapshot.Candles.Count).Select(i => (decimal?)(500m + i)).ToList();
        var results = new Dictionary<string, IIndicatorResult>(snapshot.IndicatorResults!)
        {
            [highOverlay.Id] = IndicatorResult.Success(highValues)
        };
        var highSnapshot = new ChartDataSnapshot(
            candles: snapshot.Candles,
            symbol: "7203-T",
            timeframe: "Daily",
            indicatorResults: results,
            indicatorSettings: new List<CoreIndicatorSettings> { highOverlay },
            startIndex: 0,
            count: snapshot.Candles.Count,
            overrideMinPrice: 100m,
            overrideMaxPrice: 150m);

        IIndicatorImageExportService sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Png,
            SizeMode = ChartExportSizeMode.Custom,
            CustomWidth = 600,
            CustomHeight = 300,
            IncludeVisualHeader = false,
            UseTransparentBackground = true,
            IndicatorYAxisScaleMode = "IndicatorAuto",
            EmbedFileMetadata = false
        };

        byte[] pngBytes = await sut.RenderSingleIndicatorImageAsync(
            highSnapshot, layout, transform, highOverlay, options, new ThemeManager(),
            config, ChartType.Candlestick, new ChartImageMetadata { Symbol = "7203-T" });

        Assert.NotEmpty(pngBytes);
        using var bmp = SKBitmap.Decode(pngBytes);
        Assert.NotNull(bmp);

        // Verify orange overlay stroke pixels appear inside the chart area (not clipped off-screen above 150)
        bool foundOrangeStroke = false;
        for (int y = 10; y < bmp.Height - 20 && !foundOrangeStroke; y++)
        {
            for (int x = 20; x < bmp.Width - 60; x++)
            {
                var px = bmp.GetPixel(x, y);
                if (px.Alpha > 128 && px.Red > 200 && px.Green < 140 && px.Blue < 40)
                {
                    foundOrangeStroke = true;
                    break;
                }
            }
        }
        Assert.True(foundOrangeStroke);
    }

    [Fact]
    public async Task RenderSingleIndicatorImageAsync_SubPanelWithZeroAllocatedPanels_ReturnsEmptyWithoutBlankImage()
    {
        var (snapshot, layout, transform, config, _) = CreateIndicatorContext();
        var granville = new CoreIndicatorSettings
        {
            Id = "granville_no_sub",
            DisplayName = "GranvilleLaw",
            TypeEnum = IndicatorType.GranvilleLaw,
            IsEnabled = true,
            IsOverlay = false,
            Color = IndicatorColor.FromRgb(0, 200, 120),
            Thickness = 2.0
        };
        var vals = Enumerable.Range(0, snapshot.Candles.Count).Select(i => (decimal?)(100m + i)).ToList();
        var results = new Dictionary<string, IIndicatorResult>
        {
            [granville.Id] = IndicatorResult.Success(vals)
        };
        var granSnapshot = new ChartDataSnapshot(
            candles: snapshot.Candles,
            symbol: "7203-T",
            timeframe: "Daily",
            indicatorResults: results,
            indicatorSettings: new List<CoreIndicatorSettings> { granville },
            startIndex: 0,
            count: snapshot.Candles.Count);

        IIndicatorImageExportService sut = new ChartImageExportService();
        var options = new ChartImageExportOptions
        {
            Format = ImageExportFormat.Png,
            SizeMode = ChartExportSizeMode.Custom,
            CustomWidth = 600,
            CustomHeight = 300,
            IncludeVisualHeader = false,
            EmbedFileMetadata = false
        };

        byte[] bytes = await sut.RenderSingleIndicatorImageAsync(
            granSnapshot, layout, transform, granville, options, new ThemeManager(),
            config, ChartType.Candlestick, new ChartImageMetadata { Symbol = "7203-T" });

        Assert.Empty(bytes);
    }
}
