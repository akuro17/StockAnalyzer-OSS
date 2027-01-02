#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class AiChartImageRendererUserStyleTests
{
    private static List<CandleData> CreateSampleCandles(int count = 30)
    {
        var list = new List<CandleData>(count);
        var start = new DateTime(2026, 1, 5);
        for (int i = 0; i < count; i++)
        {
            decimal open = 1000m + (i * 5m);
            decimal close = open + (i % 2 == 0 ? 12m : -8m);
            decimal high = Math.Max(open, close) + 6m;
            decimal low = Math.Min(open, close) - 6m;
            list.Add(new CandleData
            {
                Timestamp = start.AddDays(i),
                Open = open,
                High = high,
                Low = low,
                Close = close,
                Volume = 100_000 + (i * 1_000),
            });
        }

        return list;
    }

    private static ChartAppearanceSnapshot CreateSnapshot(AppThemeMode mode)
    {
        ThemeColors theme = mode == AppThemeMode.Light ? ThemeColors.Light : ThemeColors.Dark;
        return new ChartAppearanceSnapshot(
            new GlobalChartSettings
            {
                CandlestickBullishColor = "#00B050",
                CandlestickBearishColor = "#FF0000",
                CandlestickNeutralColor = "#808080",
            },
            mode,
            theme,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Array.Empty<string>());
    }

    [Fact]
    public void Render_AiRecognitionV1_ProfileOverloadIsByteIdenticalToDefaultOverload()
    {
        List<CandleData> candles = CreateSampleCandles(25);
        var smaValues = new decimal?[candles.Count];
        for (int i = 0; i < candles.Count; i++)
        {
            smaValues[i] = candles[i].Close;
        }

        var request = new AiChartImageRequest(
            candles,
            640,
            400,
            AiChartBackground.White,
            IncludeVolume: true,
            Overlays: new[]
            {
                new AiChartOverlay("sma20", IndicatorType.SMA, 20, new[] { new AiChartLineSeries("Main", smaValues) }),
            },
            Markers: new[] { new AiChartMarker(5, IsBuy: true), new AiChartMarker(15, IsBuy: false) });

        AiChartImageResult legacy = AiChartImageRenderer.Render(request);
        using ChartRenderProfile profile = ChartRenderProfile.CreateAiRecognitionV1(AiChartBackground.White);
        AiChartImageResult viaProfile = AiChartImageRenderer.Render(request, profile);

        Assert.Null(legacy.Warnings);
        Assert.Null(viaProfile.Warnings);
        Assert.Equal(legacy.Png, viaProfile.Png);
    }

    [Theory]
    [InlineData(AppThemeMode.Dark)]
    [InlineData(AppThemeMode.Light)]
    public void Render_UserSettings_AppliesThemePaletteAnd52PxHeader(AppThemeMode mode)
    {
        ChartAppearanceSnapshot snapshot = CreateSnapshot(mode);
        using ChartRenderProfile profile = ChartRenderProfile.CreateUserSettings(snapshot, includeHeader: true);

        var request = new AiChartImageRequest(
            CreateSampleCandles(20),
            800,
            500,
            AiChartBackground.White,
            IncludeVolume: true,
            HeaderMetadata: new AiChartHeaderMetadata(
                Symbol: "7203.T",
                ShortName: "\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA",
                Timeframe: "D1",
                IndicatorSummary: "SMA(20), EMA(50), RSI(14)",
                Brand: "StockAnalyzer",
                DataAsOf: "2026-12-12"));

        AiChartImageResult result = AiChartImageRenderer.Render(request, profile);

        Assert.NotEmpty(result.Png);
        Assert.Null(result.Warnings);
        Assert.Equal(UserChartHeaderRenderer.DefaultHeaderHeightPx + AiChartImageStyle.MarginTopPx, result.Panels[0].TopPx);

        using SKBitmap bitmap = SKBitmap.Decode(result.Png);
        Assert.Equal(800, bitmap.Width);
        Assert.Equal(500, bitmap.Height);

        // Top-left pixel inside header band matches HeaderBackground.
        SKColor headerPixel = bitmap.GetPixel(1, 1);
        Assert.Equal(snapshot.ThemeColors.ShellBackground.R, headerPixel.Red);
        Assert.Equal(snapshot.ThemeColors.ShellBackground.G, headerPixel.Green);
        Assert.Equal(snapshot.ThemeColors.ShellBackground.B, headerPixel.Blue);

        // Margin pixel below header matches ChartBackground.
        SKColor chartBgPixel = bitmap.GetPixel(2, UserChartHeaderRenderer.DefaultHeaderHeightPx + 5);
        Assert.Equal(snapshot.ThemeColors.ChartBackground.R, chartBgPixel.Red);
        Assert.Equal(snapshot.ThemeColors.ChartBackground.G, chartBgPixel.Green);
        Assert.Equal(snapshot.ThemeColors.ChartBackground.B, chartBgPixel.Blue);
    }

    [Fact]
    public void Render_UserSettings_WithoutHeader_ReservesZeroHeaderPixels()
    {
        using ChartRenderProfile profile = ChartRenderProfile.CreateUserSettings(CreateSnapshot(AppThemeMode.Dark), includeHeader: false);
        var request = new AiChartImageRequest(CreateSampleCandles(15), 640, 360, AiChartBackground.White, IncludeVolume: false);

        AiChartImageResult result = AiChartImageRenderer.Render(request, profile);

        Assert.Equal(0, profile.HeaderHeightPx);
        Assert.Equal(AiChartImageStyle.MarginTopPx, result.Panels[0].TopPx);
    }

    [Fact]
    public void Render_UserSettings_SharedProfileIsThreadSafeAcrossParallelRenders()
    {
        using ChartRenderProfile profile = ChartRenderProfile.CreateUserSettings(CreateSnapshot(AppThemeMode.Dark), includeHeader: true);
        List<CandleData> candles = CreateSampleCandles(20);
        var results = new byte[8][];

        System.Threading.Tasks.Parallel.For(0, results.Length, i =>
        {
            var req = new AiChartImageRequest(
                candles,
                640,
                400,
                AiChartBackground.White,
                IncludeVolume: true,
                HeaderMetadata: new AiChartHeaderMetadata(
                    Symbol: $"SYM{i}",
                    ShortName: "\u3042\u682A",
                    Timeframe: "D1"));
            results[i] = AiChartImageRenderer.Render(req, profile).Png;
        });

        for (int i = 0; i < results.Length; i++)
        {
            Assert.NotNull(results[i]);
            Assert.NotEmpty(results[i]);
        }
    }

    [Fact]
    public void Render_DisposedProfile_ThrowsObjectDisposedException()
    {
        ChartRenderProfile profile = ChartRenderProfile.CreateUserSettings(CreateSnapshot(AppThemeMode.Dark), includeHeader: true);
        profile.Dispose();

        var request = new AiChartImageRequest(CreateSampleCandles(15), 640, 400, AiChartBackground.White, IncludeVolume: false);
        Assert.Throws<ObjectDisposedException>(() => AiChartImageRenderer.Render(request, profile));
    }

    [Fact]
    public void Render_NearZeroDifferenceDrawings_DoNotCrashOrEmitNaN()
    {
        const double tinyDelta = 1e-320;
        var request = new AiChartImageRequest(
            CreateSampleCandles(20),
            640,
            400,
            AiChartBackground.White,
            IncludeVolume: false,
            Drawings: new[]
            {
                new AiChartDrawing(
                    AiChartDrawingKind.TrendLine,
                    new[] { new AiChartDrawingPoint(5.0, 1020m), new AiChartDrawingPoint(5.0 + tinyDelta, 1020m) },
                    Extend: LineExtendMode.Both),
                new AiChartDrawing(
                    AiChartDrawingKind.Ray,
                    new[] { new AiChartDrawingPoint(5.0, 1020m), new AiChartDrawingPoint(5.0 + tinyDelta, 1020m) }),
                new AiChartDrawing(
                    AiChartDrawingKind.ParallelChannel,
                    new[]
                    {
                        new AiChartDrawingPoint(5.0, 1020m),
                        new AiChartDrawingPoint(5.0 + tinyDelta, 1030m),
                        new AiChartDrawingPoint(8.0, 1010m),
                    },
                    ChannelMode: ChannelMode.Parallel),
            });

        AiChartImageResult result = AiChartImageRenderer.Render(request);

        Assert.NotEmpty(result.Png);
        Assert.NotNull(result.Drawings);
        Assert.Equal(3, result.Drawings!.Count);
        for (int i = 0; i < result.Drawings.Count; i++)
        {
            IReadOnlyList<AiChartPixelPoint> pts = result.Drawings[i].Points;
            for (int p = 0; p < pts.Count; p++)
            {
                Assert.True(double.IsFinite(pts[p].XPx));
                Assert.True(double.IsFinite(pts[p].YPx));
            }
        }
    }

    [Theory]
    [InlineData(4097, 400)]
    [InlineData(400, 4097)]
    public void Render_ExceedingDimensionLimit_ThrowsArgumentOutOfRangeException(int width, int height)
    {
        var request = new AiChartImageRequest(CreateSampleCandles(10), width, height, AiChartBackground.White, IncludeVolume: false);
        Assert.Throws<ArgumentOutOfRangeException>(() => AiChartImageRenderer.Render(request));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(1_000_001d)]
    [InlineData(-1_000_001d)]
    public void Render_InvalidDrawingBarIndex_ThrowsArgumentException(double invalidBarIndex)
    {
        var request = new AiChartImageRequest(
            CreateSampleCandles(10),
            640,
            400,
            AiChartBackground.White,
            IncludeVolume: false,
            Drawings: new[]
            {
                new AiChartDrawing(
                    AiChartDrawingKind.VerticalLine,
                    new[] { new AiChartDrawingPoint(invalidBarIndex, 1000m) }),
            });

        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.Render(request));
    }

    [Fact]
    public void Render_LogPriceScale_FallsBackToLinearAndEmitsWarning()
    {
        var request = new AiChartImageRequest(
            CreateSampleCandles(15),
            640,
            400,
            AiChartBackground.White,
            IncludeVolume: false,
            PriceScale: PriceScaleType.Log);

        AiChartImageResult result = AiChartImageRenderer.Render(request);

        Assert.NotNull(result.Warnings);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, result.Warnings);
    }

    [Fact]
    public void Ascii_FastPathReturnsOriginalInstanceForPrintableAscii()
    {
        string printable = "SMA(20) - 2026-12-12";
        string result = AiChartImageRenderer.Ascii(printable);

        Assert.Same(printable, result);
        Assert.Equal("ABC??", AiChartImageRenderer.Ascii("ABC\u3042\u682A"));
    }

    [Fact]
    public void AiChartTimeAxis_DuplicateAdjacentTimestamps_DoesNotReturnNaNOrThrow()
    {
        var t0 = new DateTime(2026, 12, 1);
        var t1 = new DateTime(2026, 12, 2);
        var t2 = new DateTime(2026, 12, 3);
        var barTimes = new[] { t0, t1, t1, t2 };

        double pos = AiChartTimeAxis.BarPosition(barTimes, t1.AddHours(12));
        Assert.True(double.IsFinite(pos));
        Assert.Equal(2.5d, pos, 6);

        var t3 = new DateTime(2026, 12, 4);
        var t4 = new DateTime(2026, 12, 5);
        var nonMonotonicDuplicateBracket = new[] { t0, t1, t3, t1, t4 };
        double guardedPos = AiChartTimeAxis.BarPosition(nonMonotonicDuplicateBracket, t2);
        Assert.True(double.IsFinite(guardedPos));
    }

    [Fact]
    public void Render_UserSettings_VolumeLinesGroupResolvesDistinctColorsPatternsOverridesAndEqualPeriods()
    {
        List<CandleData> candles = CreateSampleCandles(25);
        decimal?[] values = candles.Select(c => (decimal?)c.Volume).ToArray();
        ChartAppearanceSnapshot snapshot = CreateSnapshot(AppThemeMode.Dark);
        using ChartRenderProfile profile = ChartRenderProfile.CreateUserSettings(snapshot, includeHeader: false);

        var line1 = new AiChartOscillator("v5a", new[] { new AiChartLineSeries("Main", values) }, null, null, false, Type: IndicatorType.VolumeMA);
        var line2 = new AiChartOscillator("v5b", new[] { new AiChartLineSeries("Main", values) }, null, null, false, Type: IndicatorType.VolumeMA);

        var layoutOpts = new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.Candlestick, IncludeHeader: false);
        AiChartImageResult grouped = AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 800, 500, AiChartBackground.White, IncludeVolume: true, LayoutOptions: layoutOpts)
            {
                VolumeLines = new[] { line1, line2 },
            },
            profile);

        Assert.Equal(new[] { "price", "volume" }, grouped.Panels.Select(p => p.Id));
        Assert.Equal(2, grouped.Legend.Count);
        Assert.Equal(new[] { "v5a", "v5b" }, grouped.Legend.Select(l => l.Label));
        Assert.NotEqual(grouped.Legend[0].ColorHex, grouped.Legend[1].ColorHex);
        Assert.Equal(AiChartLineStyle.Solid, grouped.Legend[0].LineStyle);
        Assert.Equal(AiChartLineStyle.Dash, grouped.Legend[1].LineStyle);

        var overridden = AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 800, 500, AiChartBackground.White, IncludeVolume: true, LayoutOptions: layoutOpts)
            {
                VolumeLines = new[]
                {
                    line1 with { ColorHexOverride = "#11AA22" },
                    line2 with { ColorHexOverride = "#DD3344" },
                },
            },
            profile);
        Assert.Equal("#11AA22", overridden.Legend[0].ColorHex);
        Assert.Equal("#DD3344", overridden.Legend[1].ColorHex);
        Assert.Equal(AiChartLineStyle.Solid, overridden.Legend[0].LineStyle);
        Assert.Equal(AiChartLineStyle.Dash, overridden.Legend[1].LineStyle);
    }
}
