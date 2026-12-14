#nullable enable
using System;
using System.Collections.Generic;
using SkiaSharp;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class AiChartSparklineAndIndicatorOnlyTests
{
    private static ChartRenderProfile CreateUserProfile(
        bool includeHeader = true,
        AiChartBackground background = AiChartBackground.White,
        AppThemeMode theme = AppThemeMode.Light)
    {
        ThemeColors colors = theme == AppThemeMode.Dark ? ThemeColors.Dark : ThemeColors.Light;
        var snapshot = new ChartAppearanceSnapshot(
            new GlobalChartSettings(),
            theme,
            colors,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Array.Empty<string>());

        return ChartRenderProfile.CreateUserSettings(snapshot, preferredFontFamily: null, includeHeader: includeHeader, background: background);
    }

    private static List<CandleData> CreateCandles(int count, decimal startClose = 100m, decimal step = 1m)
    {
        var candles = new List<CandleData>(count);
        DateTime start = new(2026, 1, 2);
        for (int i = 0; i < count; i++)
        {
            decimal close = startClose + (i * step);
            decimal open = close - 0.5m;
            decimal high = Math.Max(open, close) + 1.0m;
            decimal low = Math.Min(open, close) - 1.0m;
            candles.Add(new CandleData(start.AddDays(i), open, high, low, close, 1_000 + (i * 10)));
        }

        return candles;
    }

    private static List<CandleData> CreateCrossingCandles(int count)
    {
        var candles = new List<CandleData>(count);
        DateTime start = new(2026, 1, 2);
        for (int i = 0; i < count; i++)
        {
            decimal delta = ((i % 6) - 2.5m) * 4m;
            decimal close = 100m + delta;
            decimal open = close - 0.5m;
            decimal high = close + 1m;
            decimal low = close - 1m;
            candles.Add(new CandleData(start.AddDays(i), open, high, low, close, 1_000));
        }

        return candles;
    }

    [Fact]
    public void AiRecognitionV1_DefaultNullLayoutOptions_IsBitForBitDeterministic()
    {
        List<CandleData> candles = CreateCandles(30);
        var request = new AiChartImageRequest(candles, 640, 360, AiChartBackground.White, IncludeVolume: true);

        AiChartImageResult first = AiChartImageRenderer.Render(request);
        AiChartImageResult second = AiChartImageRenderer.Render(request);

        Assert.NotEmpty(first.Png);
        Assert.Equal(first.Png, second.Png);
        Assert.Null(first.NormalizationBaseClose);
        Assert.Null(first.ResolvedBaseline);
        Assert.Null(first.Warnings);
    }

    [Fact]
    public void AiRecognitionV1_RejectsTransparentBackgroundAndAllExtendedOptions()
    {
        List<CandleData> candles = CreateCandles(20);

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(new AiChartImageRequest(candles, 640, 360, AiChartBackground.Transparent, IncludeVolume: false)));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(new AiChartImageRequest(
                candles,
                160,
                40,
                AiChartBackground.White,
                IncludeVolume: false,
                LayoutOptions: AiChartLayoutOptions.CreateSparkline())));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(new AiChartImageRequest(
                candles,
                640,
                360,
                AiChartBackground.White,
                IncludeVolume: false,
                LayoutOptions: new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.CloseLine))));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(new AiChartImageRequest(
                candles,
                640,
                360,
                AiChartBackground.White,
                IncludeVolume: false,
                LayoutOptions: new AiChartLayoutOptions(Normalization: ChartNormalizationMode.Index100))));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(new AiChartImageRequest(
                candles,
                640,
                360,
                AiChartBackground.White,
                IncludeVolume: false,
                LayoutOptions: new AiChartLayoutOptions(Minimal: AiChartMinimalOptions.SparklineDefault))));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(new AiChartImageRequest(
                candles,
                640,
                360,
                AiChartBackground.White,
                IncludeVolume: false,
                LayoutOptions: new AiChartLayoutOptions(YAxisScaleMode: AiChartYAxisScaleMode.IndicatorAuto))));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(new AiChartImageRequest(
                candles,
                640,
                360,
                AiChartBackground.White,
                IncludeVolume: false,
                LayoutOptions: new AiChartLayoutOptions(CompactChartMaxPixels: 500_000))));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(new AiChartImageRequest(
                candles,
                640,
                360,
                AiChartBackground.White,
                IncludeVolume: false,
                LayoutOptions: new AiChartLayoutOptions(MinCompactImageWidthPx: 100))));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(new AiChartImageRequest(
                candles,
                640,
                360,
                AiChartBackground.White,
                IncludeVolume: false,
                LayoutOptions: new AiChartLayoutOptions(CompactVerticalPaddingPercent: 10m))));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(new AiChartImageRequest(
                candles,
                640,
                360,
                AiChartBackground.White,
                IncludeVolume: false,
                LayoutOptions: new AiChartLayoutOptions(IncludeHeader: false))));
    }

    [Fact]
    public void NonNormalized_SingleBarCloseLine_RendersSinglePointWithoutThrowing()
    {
        List<CandleData> singleBar = CreateCandles(1, startClose: 125m);
        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false);

        var options = new AiChartLayoutOptions(
            SeriesType: AiChartPrimarySeriesType.CloseLine,
            Normalization: ChartNormalizationMode.None,
            MinBarsToRender: 1,
            Minimal: AiChartMinimalOptions.SparklineDefault,
            IncludeHeader: false);

        AiChartImageResult result = AiChartImageRenderer.Render(
            new AiChartImageRequest(singleBar, 160, 40, AiChartBackground.White, IncludeVolume: false, LayoutOptions: options),
            profile);

        Assert.NotEmpty(result.Png);
        Assert.Single(result.Bars);
        Assert.Null(result.NormalizationBaseClose);
    }

    [Fact]
    public void LayoutOptions_InvalidBoundsAndBlankHexColors_ThrowExpectedExceptions()
    {
        List<CandleData> candles = CreateCandles(10);
        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(
                    candles,
                    160,
                    40,
                    AiChartBackground.White,
                    IncludeVolume: false,
                    LayoutOptions: new AiChartLayoutOptions(
                        SeriesType: AiChartPrimarySeriesType.CloseLine,
                        Minimal: new AiChartMinimalOptions(false, false, false, false, PaddingPx: -1),
                        IncludeHeader: false)),
                profile));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(
                    candles,
                    160,
                    40,
                    AiChartBackground.White,
                    IncludeVolume: false,
                    LayoutOptions: new AiChartLayoutOptions(
                        SeriesType: AiChartPrimarySeriesType.CloseLine,
                        MinCompactImageWidthPx: 0,
                        IncludeHeader: false)),
                profile));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(
                    candles,
                    160,
                    40,
                    AiChartBackground.White,
                    IncludeVolume: false,
                    LayoutOptions: new AiChartLayoutOptions(
                        SeriesType: AiChartPrimarySeriesType.CloseLine,
                        MinCompactImageHeightPx: 0,
                        IncludeHeader: false)),
                profile));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(
                    candles,
                    160,
                    40,
                    AiChartBackground.White,
                    IncludeVolume: false,
                    LayoutOptions: new AiChartLayoutOptions(
                        SeriesType: AiChartPrimarySeriesType.CloseLine,
                        CompactChartMaxPixels: -1,
                        IncludeHeader: false)),
                profile));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(
                    candles,
                    160,
                    40,
                    AiChartBackground.White,
                    IncludeVolume: false,
                    LayoutOptions: new AiChartLayoutOptions(
                        SeriesType: AiChartPrimarySeriesType.CloseLine,
                        MinLineBarSpacingPx: 0m,
                        IncludeHeader: false)),
                profile));

        // Explicit empty or whitespace baseline color hex must be rejected.
        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(
                    candles,
                    160,
                    40,
                    AiChartBackground.White,
                    IncludeVolume: false,
                    LayoutOptions: AiChartLayoutOptions.CreateSparkline(
                        baseline: new AiChartBaselineOptions(Mode: AiChartBaselineMode.Auto, AboveColorHex: ""))),
                profile));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(
                    candles,
                    160,
                    40,
                    AiChartBackground.White,
                    IncludeVolume: false,
                    LayoutOptions: AiChartLayoutOptions.CreateSparkline(
                        baseline: new AiChartBaselineOptions(Mode: AiChartBaselineMode.Auto, BelowColorHex: "   "))),
                profile));
    }

    [Fact]
    public void ExtremeDecimalRangeAndBaselineSplit_DoNotThrowOverflowException()
    {
        decimal[] extremeValues = { -decimal.MaxValue, decimal.MaxValue };
        (decimal min, decimal max) = AiChartPriceRange.ComputeSeriesRange(
            extremeValues,
            baseline: 0m,
            isCompact: true,
            compactVerticalPaddingPercent: 5m,
            plotHeightPx: 36);

        Assert.True((double)max > (double)min);
        Assert.True(double.IsFinite((double)min));
        Assert.True(double.IsFinite((double)max));

        var extremeCandles = new List<CandleData>
        {
            new(new DateTime(2026, 1, 2), -decimal.MaxValue, -decimal.MaxValue, -decimal.MaxValue, -decimal.MaxValue, 100),
            new(new DateTime(2026, 1, 3), decimal.MaxValue, decimal.MaxValue, decimal.MaxValue, decimal.MaxValue, 100),
        };
        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false);

        var options = new AiChartLayoutOptions(
            SeriesType: AiChartPrimarySeriesType.CloseArea,
            Normalization: ChartNormalizationMode.None,
            Baseline: new AiChartBaselineOptions(Mode: AiChartBaselineMode.Value, Value: 0m),
            Minimal: AiChartMinimalOptions.SparklineDefault,
            IncludeHeader: false);

        AiChartImageResult result = AiChartImageRenderer.Render(
            new AiChartImageRequest(extremeCandles, 160, 40, AiChartBackground.White, IncludeVolume: false, LayoutOptions: options),
            profile);

        Assert.NotEmpty(result.Png);
    }

    [Fact]
    public void CloseLine_NonNormalized_IncludesOverlayRangeInYAxisBounds()
    {
        List<CandleData> candles = CreateCandles(20, startClose: 100m, step: 0.5m);
        var highOverlayValues = new decimal?[20];
        for (int i = 0; i < 20; i++)
        {
            highOverlayValues[i] = 200m;
        }

        var overlay = new AiChartOverlay("sma20", IndicatorType.SMA, 20, new[] { new AiChartLineSeries("SMA20", highOverlayValues) });
        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false);

        var options = new AiChartLayoutOptions(
            SeriesType: AiChartPrimarySeriesType.CloseLine,
            Normalization: ChartNormalizationMode.None,
            IncludeHeader: false);

        AiChartImageResult result = AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 480, 240, AiChartBackground.White, IncludeVolume: false, Overlays: new[] { overlay }, LayoutOptions: options),
            profile);

        Assert.True(result.Axes.PriceMax >= 200m);
    }

    [Theory]
    [InlineData(AiChartPrimarySeriesType.CloseLine, ChartNormalizationMode.Index100, 100)]
    [InlineData(AiChartPrimarySeriesType.CloseArea, ChartNormalizationMode.Index100, 100)]
    [InlineData(AiChartPrimarySeriesType.CloseLine, ChartNormalizationMode.PercentChange, 0)]
    [InlineData(AiChartPrimarySeriesType.CloseArea, ChartNormalizationMode.PercentChange, 0)]
    public void Sparkline_160x40_RendersNormalizedTwoPathBaselineSplit(
        AiChartPrimarySeriesType seriesType,
        ChartNormalizationMode normalization,
        decimal expectedBaseline)
    {
        List<CandleData> candles = CreateCrossingCandles(60);
        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false, background: AiChartBackground.White);

        AiChartLayoutOptions options = AiChartLayoutOptions.CreateSparkline(
            requestedBarCount: 60,
            baseline: new AiChartBaselineOptions(
                Mode: AiChartBaselineMode.Auto,
                AboveColorHex: "#1B5E20",
                BelowColorHex: "#B71C1C",
                LineColorHex: "#616161",
                LineStyle: AiChartBaselineLineStyle.Dashed,
                FillAlpha: 64,
                ShowLine: true),
            seriesType: seriesType,
            normalization: normalization);

        var request = new AiChartImageRequest(candles, 160, 40, AiChartBackground.White, IncludeVolume: false, LayoutOptions: options);
        AiChartImageResult result = AiChartImageRenderer.Render(request, profile);

        Assert.Equal(160, result.WidthPx);
        Assert.Equal(40, result.HeightPx);
        Assert.Equal(candles[0].Close, result.NormalizationBaseClose);
        Assert.Equal(expectedBaseline, result.ResolvedBaseline);
        Assert.True(result.Axes.PriceMin <= expectedBaseline);
        Assert.True(result.Axes.PriceMax >= expectedBaseline);
        Assert.Null(result.Warnings);

        using SKBitmap bitmap = SKBitmap.Decode(result.Png);
        Assert.NotNull(bitmap);
        Assert.Equal(160, bitmap.Width);
        Assert.Equal(40, bitmap.Height);
    }

    [Fact]
    public void Sparkline_FlatSeries_IncludesBaselineAndWidensRange()
    {
        List<CandleData> candles = CreateCandles(20, startClose: 250m, step: 0m);
        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false);

        AiChartLayoutOptions options = AiChartLayoutOptions.CreateSparkline(
            requestedBarCount: 20,
            seriesType: AiChartPrimarySeriesType.CloseArea,
            normalization: ChartNormalizationMode.Index100);

        AiChartImageResult result = AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 160, 40, AiChartBackground.White, IncludeVolume: false, LayoutOptions: options),
            profile);

        Assert.Equal(100m, result.ResolvedBaseline);
        Assert.Equal(99m, result.Axes.PriceMin);
        Assert.Equal(101m, result.Axes.PriceMax);
    }

    [Fact]
    public void Sparkline_OverplottedBars_EmitsOverplottedWarning_AndRejectsBelowMinSpacing()
    {
        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false);
        AiChartLayoutOptions options = AiChartLayoutOptions.CreateSparkline(requestedBarCount: 200);

        // Plot width is 160 - 4 = 156 px. 200 bars => 0.78 px/bar (>= 0.5 min, < 1.0 -> OVERPLOTTED_SERIES).
        List<CandleData> overplottedCandles = CreateCrossingCandles(200);
        AiChartImageResult result = AiChartImageRenderer.Render(
            new AiChartImageRequest(overplottedCandles, 160, 40, AiChartBackground.White, IncludeVolume: false, LayoutOptions: options),
            profile);

        Assert.NotNull(result.Warnings);
        Assert.Contains(AiChartImageRenderer.OverplottedSeriesWarning, result.Warnings);

        // 400 bars => 0.39 px/bar (< 0.5 min -> rejected).
        List<CandleData> tooManyCandles = CreateCrossingCandles(400);
        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(tooManyCandles, 160, 40, AiChartBackground.White, IncludeVolume: false, LayoutOptions: options),
                profile));
    }

    [Fact]
    public void Sparkline_TransparentBackground_LeavesCornerAlphaZero_AndKeepsLegendAlpha230()
    {
        List<CandleData> candles = CreateCrossingCandles(30);
        var smaValues = new decimal?[30];
        for (int i = 0; i < 30; i++)
        {
            smaValues[i] = 100m;
        }

        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false, background: AiChartBackground.Transparent);
        AiChartLayoutOptions options = AiChartLayoutOptions.CreateSparkline(
            requestedBarCount: 30,
            minimal: new AiChartMinimalOptions(
                IncludePriceAxis: false,
                IncludeTimeAxis: false,
                IncludeLegend: true,
                IncludeGrid: false,
                PaddingPx: 2));

        var overlay = new AiChartOverlay("sma20", IndicatorType.SMA, 20, new[] { new AiChartLineSeries("SMA", smaValues) });
        AiChartImageResult result = AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 160, 40, AiChartBackground.Transparent, IncludeVolume: false, Overlays: new[] { overlay }, LayoutOptions: options),
            profile);

        Assert.True(profile.Palette.IsTransparentBackground);
        Assert.Equal(AiChartImageStyle.LegendFillAlpha, profile.Palette.LegendFill.A);

        using SKBitmap bitmap = SKBitmap.Decode(result.Png);
        Assert.NotNull(bitmap);
        Assert.Equal((byte)0, bitmap.GetPixel(0, 0).Alpha);
    }

    [Fact]
    public void Sparkline_InsufficientBarsAndZeroBaseClose_ThrowAiChartRenderExceptionWithClosedErrorCodes()
    {
        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false);
        AiChartLayoutOptions options = AiChartLayoutOptions.CreateSparkline(requestedBarCount: 10);

        List<CandleData> singleBar = CreateCandles(1);
        AiChartRenderException insufficient = Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(singleBar, 160, 40, AiChartBackground.White, IncludeVolume: false, LayoutOptions: options),
                profile));
        Assert.Equal(AiChartRenderException.InsufficientBarsCode, insufficient.ErrorCode);

        List<CandleData> zeroBase = new()
        {
            new CandleData(new DateTime(2026, 1, 2), 0m, 1m, 0m, 0m, 100),
            new CandleData(new DateTime(2026, 1, 3), 10m, 11m, 9m, 10m, 100),
        };
        AiChartRenderException invalidBase = Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(zeroBase, 160, 40, AiChartBackground.White, IncludeVolume: false, LayoutOptions: options),
                profile));
        Assert.Equal(AiChartRenderException.InvalidBaseValueCode, invalidBase.ErrorCode);
    }

    [Fact]
    public void ComputeSeriesRange_ValidatesPaddingBounds_AndGuardsDoublePrecisionCollapse()
    {
        decimal[] normalValues = { 100m, 110m };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiChartPriceRange.ComputeSeriesRange(normalValues, baseline: null, isCompact: true, compactVerticalPaddingPercent: -0.1m, plotHeightPx: 36));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiChartPriceRange.ComputeSeriesRange(normalValues, baseline: null, isCompact: true, compactVerticalPaddingPercent: 20.1m, plotHeightPx: 36));

        // Values separated by 1e-20 around 1e12 collapse when cast to IEEE-754 double.
        decimal[] tinyDeltaValues = { 1_000_000_000_000m, 1_000_000_000_000.00000000000000000001m };
        (decimal min, decimal max) = AiChartPriceRange.ComputeSeriesRange(
            tinyDeltaValues,
            baseline: null,
            isCompact: true,
            compactVerticalPaddingPercent: 5m,
            plotHeightPx: 36);

        Assert.True((double)max > (double)min);
    }

    [Fact]
    public void IndicatorOnly_Overlay_SupportsIndicatorAutoAndPriceRange_AndHasNullOptionalPricePanel()
    {
        List<CandleData> candles = CreateCandles(30, startClose: 100m, step: 2m);
        var smaValues = new decimal?[30];
        for (int i = 0; i < 30; i++)
        {
            smaValues[i] = 105m + (i * 0.5m);
        }

        var overlay = new AiChartOverlay("sma20", IndicatorType.SMA, 20, new[] { new AiChartLineSeries("SMA20", smaValues) });
        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false);

        var autoOptions = new AiChartLayoutOptions(
            SeriesType: AiChartPrimarySeriesType.None,
            YAxisScaleMode: AiChartYAxisScaleMode.IndicatorAuto,
            IncludeHeader: false);

        AiChartLayout indicatorLayout = AiChartLayout.Create(480, 240, includeVolume: false, oscillatorCount: 0, headerHeightPx: 0, autoOptions);
        Assert.Null(indicatorLayout.OptionalPricePanel);
        Assert.Throws<InvalidOperationException>(() => _ = indicatorLayout.PricePanel);

        AiChartImageResult autoResult = AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 480, 240, AiChartBackground.White, IncludeVolume: false, Overlays: new[] { overlay }, LayoutOptions: autoOptions),
            profile);

        Assert.Single(autoResult.Panels);
        Assert.Equal("sma20", autoResult.Panels[0].Id);
        Assert.NotNull(autoResult.Axes);
        Assert.Equal(autoResult.Panels[0].ValueMin, autoResult.Axes.PriceMin);
        Assert.Equal(autoResult.Panels[0].ValueMax, autoResult.Axes.PriceMax);

        var priceRangeOptions = new AiChartLayoutOptions(
            SeriesType: AiChartPrimarySeriesType.None,
            YAxisScaleMode: AiChartYAxisScaleMode.PriceRange,
            IncludeHeader: false);

        AiChartImageResult priceRangeResult = AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 480, 240, AiChartBackground.White, IncludeVolume: false, Overlays: new[] { overlay }, LayoutOptions: priceRangeOptions),
            profile);

        Assert.True(priceRangeResult.Axes.PriceMax > autoResult.Axes.PriceMax);
    }

    [Fact]
    public void IndicatorOnly_Oscillator_RendersSingleFullHeightPanel_AndEnforcesGates()
    {
        List<CandleData> candles = CreateCandles(30);
        var rsiValues = new decimal?[30];
        var allNullValues = new decimal?[30];
        for (int i = 0; i < 30; i++)
        {
            rsiValues[i] = 30m + (i * 1.2m);
        }

        var rsi = new AiChartOscillator("rsi14", new[] { new AiChartLineSeries("RSI", rsiValues) }, FixedMin: 0m, FixedMax: 100m, IncludeZeroBaseline: false, Type: IndicatorType.RSI);
        using ChartRenderProfile profile = CreateUserProfile(includeHeader: false);
        var options = new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.None, IncludeHeader: false);

        AiChartImageResult result = AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 480, 240, AiChartBackground.White, IncludeVolume: false, Oscillators: new[] { rsi }, LayoutOptions: options),
            profile);

        Assert.Single(result.Panels);
        Assert.Equal("rsi14", result.Panels[0].Id);
        Assert.Equal(0m, result.Axes.PriceMin);
        Assert.Equal(100m, result.Axes.PriceMax);

        // Oscillator with PriceRange is rejected.
        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(
                    candles,
                    480,
                    240,
                    AiChartBackground.White,
                    IncludeVolume: false,
                    Oscillators: new[] { rsi },
                    LayoutOptions: new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.None, YAxisScaleMode: AiChartYAxisScaleMode.PriceRange, IncludeHeader: false)),
                profile));

        // Undrawable indicator -> UNSUPPORTED_INDICATOR.
        var undrawable = new AiChartOverlay("renko", IndicatorType.Renko, null, new[] { new AiChartLineSeries("Main", rsiValues) });
        AiChartRenderException unsupported = Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(candles, 480, 240, AiChartBackground.White, IncludeVolume: false, Overlays: new[] { undrawable }, LayoutOptions: options),
                profile));
        Assert.Equal(AiChartRenderException.UnsupportedIndicatorCode, unsupported.ErrorCode);

        // All-null indicator -> INDICATOR_ALL_NULL before ComputeOscillator fallback.
        var emptyOsc = new AiChartOscillator("macd_empty", new[] { new AiChartLineSeries("MACD", allNullValues) }, FixedMin: null, FixedMax: null, IncludeZeroBaseline: true, Type: IndicatorType.MACD);
        AiChartRenderException allNull = Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(candles, 480, 240, AiChartBackground.White, IncludeVolume: false, Oscillators: new[] { emptyOsc }, LayoutOptions: options),
                profile));
        Assert.Equal(AiChartRenderException.IndicatorAllNullCode, allNull.ErrorCode);

        // Exclusions: includeVolume = true, markers non-empty, or 0 indicators -> ArgumentException.
        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(candles, 480, 240, AiChartBackground.White, IncludeVolume: true, Oscillators: new[] { rsi }, LayoutOptions: options),
                profile));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(candles, 480, 240, AiChartBackground.White, IncludeVolume: false, Oscillators: new[] { rsi }, Markers: new[] { new AiChartMarker(5, true) }, LayoutOptions: options),
                profile));

        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.Render(
                new AiChartImageRequest(candles, 480, 240, AiChartBackground.White, IncludeVolume: false, LayoutOptions: options),
                profile));
    }
}
