using System;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using SkiaSharp;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Utils;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class ChartPresentationContractTests(ITestOutputHelper output)
{
    private static readonly DateTime Start = new(2024, 1, 2);

    [Theory]
    [InlineData(ChartType.Candlestick)]
    [InlineData(ChartType.HeikinAshi)]
    [InlineData(ChartType.Line)]
    [InlineData(ChartType.Area)]
    [InlineData(ChartType.Dot)]
    [InlineData(ChartType.OHLCBar)]
    [InlineData(ChartType.Invisible)]
    public void PriceTimeTypesAcceptAllFourScalesOnlyAsExplicitCoreSelections(ChartType type)
    {
        ResolvedChartRenderSpec typed = Typed(type);
        Assert.Equal(ChartRenderAxisKind.Time, typed.AxisKind);
        var omitted = ChartPresentationContract.Resolve(typed, new());
        Assert.True(omitted.SupportsPriceTimeAxis);
        Assert.Null(omitted.ExplicitPriceScale);
        Assert.Throws<InvalidOperationException>(() => omitted.ProjectInBoundsY(5m, new(0m, 10m), 100d));
        foreach (PriceScaleType scale in Enum.GetValues<PriceScaleType>())
        {
            var resolved = ChartPresentationContract.Resolve(typed, new(scale));
            Assert.Same(typed, resolved.Chart);
            Assert.Equal(scale, resolved.ExplicitPriceScale);
        }
    }

    [Theory]
    [InlineData(ChartType.Renko)]
    [InlineData(ChartType.Kagi)]
    [InlineData(ChartType.PointAndFigure)]
    [InlineData(ChartType.ThreeLineBreak)]
    [InlineData(ChartType.ReverseWatch)]
    [InlineData(ChartType.RelativePerformance)]
    public void SpecializedAxesArePreservedAndRejectExplicitGenericOptions(ChartType type)
    {
        ResolvedChartRenderSpec typed = Typed(type);
        var resolved = ChartPresentationContract.Resolve(typed, new());
        Assert.Null(resolved.ExplicitPriceScale);
        Assert.False(resolved.SupportsPriceTimeAxis);
        Assert.Null(resolved.GeometryUnit);
        Assert.Same(typed, resolved.Chart);
        foreach (PriceScaleType scale in Enum.GetValues<PriceScaleType>())
            Assert.Throws<ArgumentException>(() => ChartPresentationContract.Resolve(typed, new(scale)));
        Assert.Throws<ArgumentException>(() => ChartPresentationContract.Resolve(typed, new(ManualBounds: new(1m, 2m))));
        Assert.Throws<ArgumentException>(() => ChartPresentationContract.Resolve(typed, new(Normalization: ChartNormalizationMode.Index100)));
    }

    [Theory]
    [InlineData(ChartNormalizationMode.Index100)]
    [InlineData(ChartNormalizationMode.PercentChange)]
    public void PercentAxisRejectsEitherNormalizationBeforeData(ChartNormalizationMode normalization)
    {
        var error = Assert.Throws<ArgumentException>(() =>
            ChartPresentationContract.Resolve(Typed(ChartType.Line), new(PriceScaleType.Percent, normalization)));
        Assert.Contains("cannot be combined", error.Message);
    }

    [Theory]
    [InlineData(ChartNormalizationMode.Index100, 100, 110, (int)ChartPresentationUnit.Index100)]
    [InlineData(ChartNormalizationMode.PercentChange, 0, 10, (int)ChartPresentationUnit.Percent)]
    public void ExistingNormalizerAndFirstDrawnReferenceStayDecimal(
        ChartNormalizationMode normalization, int first, int next, int expectedUnit)
    {
        var resolved = ChartPresentationContract.Resolve(Typed(ChartType.Line), new(Normalization: normalization));
        CandleData[] drawn = [Bar(Start, 100m), Bar(Start.AddDays(3), 110m)];
        decimal[] actual = new decimal[drawn.Length];
        decimal[] direct = new decimal[drawn.Length];

        var result = resolved.NormalizeDrawn(drawn, actual, AiChartLayoutOptions.DefaultMinBarsToRender, 2, out var reference);
        var directResult = ChartSeriesNormalizer.Normalize(drawn, direct, normalization, AiChartLayoutOptions.DefaultMinBarsToRender, 2);

        Assert.Null(resolved.ExplicitPriceScale);
        Assert.True(result.IsSuccess);
        Assert.Equal(directResult, result);
        Assert.Equal(direct, actual);
        Assert.Equal(new[] { (decimal)first, (decimal)next }, actual);
        Assert.Equal(new ChartPresentationReference(100m, Start, ChartPresentationBaseSource.FirstDrawnClose), reference);
        Assert.Equal((ChartPresentationUnit)expectedUnit, resolved.GeometryUnit);
        Assert.Equal((ChartPresentationUnit)expectedUnit, resolved.AxisUnit);
        output.WriteLine($"mode={normalization}; base={reference}; expected=[{first},{next}]; actual=[{string.Join(",",actual)}]; delta=[{actual[0]-first},{actual[1]-next}]");
    }

    [Fact]
    public void InvalidFirstDrawnBaseDoesNotFallBackToLaterPositiveClose()
    {
        var resolved = ChartPresentationContract.Resolve(Typed(ChartType.Area), new(Normalization: ChartNormalizationMode.Index100));
        foreach (decimal invalidBase in new[] { 0m, -1m })
        {
            CandleData[] drawn = [Bar(Start, invalidBase), Bar(Start.AddDays(1), 110m)];
            var result = resolved.NormalizeDrawn(drawn, new decimal[drawn.Length], 2, 2, out var reference);
            Assert.False(result.IsSuccess);
            Assert.Equal(AiChartRenderException.InvalidBaseValueCode, result.FailureCode);
            Assert.Null(reference);
        }
        CandleData[] overflow = [Bar(Start, 0.0000000000000000000000000001m), Bar(Start.AddDays(1), decimal.MaxValue)];
        var overflowResult = resolved.NormalizeDrawn(overflow, new decimal[overflow.Length], 2, 2, out _);
        Assert.Equal(AiChartRenderException.InvalidBaseValueCode, overflowResult.FailureCode);
    }

    [Fact]
    public void PercentAxisSelectionKeepsRawPriceGeometry()
    {
        var resolved = ChartPresentationContract.Resolve(Typed(ChartType.Candlestick), new(PriceScaleType.Percent));
        Assert.Equal(ChartPresentationUnit.RawPrice, resolved.GeometryUnit);
        Assert.Equal(ChartPresentationUnit.Percent, resolved.AxisUnit);
        Assert.Equal(25d, resolved.ProjectInBoundsY(150m, new ChartPresentationBounds(0m, 200m), 100d));
    }

    [Fact]
    public void LogDecadesProjectAtEqualIntervalsUsingExistingCoordinateTransform()
    {
        var bounds = new ChartPresentationBounds(10m, 1000m);
        var resolved = ChartPresentationContract.Resolve(Typed(ChartType.Candlestick), new(PriceScaleType.Log, ManualBounds: bounds));
        decimal[] prices = [10m, 100m, 1000m];
        const double height = 120d;
        double[] actual = prices.Select(p => resolved.ProjectInBoundsY(p, new(1m, 2000m), height)).ToArray();
        double[] direct = prices.Select(p => new CoordinateTransform().GetY(p, bounds.Max, bounds.Min, height, isLogScale: true)).ToArray();
        Assert.Equal(new[] { 120d, 60d, 0d }, actual);
        Assert.Equal(direct, actual);
        Assert.Equal(actual[0] - actual[1], actual[1] - actual[2]);
        Assert.Equal(bounds, resolved.Options.ManualBounds);
        var loaded = typeof(ChartPresentationContract).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; pid={Environment.ProcessId}; assembly={loaded.Location}; mvid={loaded.ManifestModule.ModuleVersionId}; sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(loaded.Location)))}");
        output.WriteLine($"bounds={bounds}; height={height}; input=[10,100,1000]; y=[{string.Join(",",actual)}]; intervals=[{actual[0]-actual[1]},{actual[1]-actual[2]}]");
    }

    [Fact]
    public void LogValidatesConsumedDataAndBoundsWithoutDroppingOrReplacingValues()
    {
        var typed = Typed(ChartType.Line);
        var resolved = ChartPresentationContract.Resolve(typed, new(PriceScaleType.Log));
        decimal?[] withGap = [10m, null, 100m];
        resolved.ValidatePriceDomain(withGap);
        Assert.Equal(new decimal?[] { 10m, null, 100m }, withGap);
        foreach (decimal invalid in new[] { 0m, -1m })
        {
            decimal?[] values = [10m, null, invalid, 100m];
            var dataError = Assert.Throws<AiChartRenderException>(() => resolved.ValidatePriceDomain(values));
            Assert.Equal(ChartPresentationContract.NonPositiveLogPriceCode, dataError.ErrorCode);
            Assert.Contains("position 2", dataError.Message);
            Assert.Equal(new decimal?[] { 10m, null, invalid, 100m }, values);
            var minError = Assert.Throws<AiChartRenderException>(() =>
                ChartPresentationContract.Resolve(typed, new(PriceScaleType.Log, ManualBounds: new(invalid, 100m))));
            Assert.Equal("NON_POSITIVE_LOG_PRICE", minError.ErrorCode);
            var maxError = Assert.Throws<AiChartRenderException>(() =>
                ChartPresentationContract.Resolve(typed, new(PriceScaleType.Log, ManualBounds: new(10m, invalid))));
            Assert.Equal("NON_POSITIVE_LOG_PRICE", maxError.ErrorCode);
            Assert.Equal("NON_POSITIVE_LOG_PRICE",
                Assert.Throws<AiChartRenderException>(() => resolved.ProjectInBoundsY(invalid, new(10m, 100m), 120d)).ErrorCode);
        }
        Assert.Throws<ArgumentException>(() =>
            ChartPresentationContract.Resolve(typed, new(PriceScaleType.Log, ManualBounds: new(10m, 10m))));
        Assert.Throws<ArgumentException>(() =>
            ChartPresentationContract.Resolve(typed, new(PriceScaleType.Linear, ManualBounds: new(5m, -5m))));
    }

    [Fact]
    public void InvertedFlipsYOnlyAndAllowsNegativeManualPriceBounds()
    {
        var typed = Typed(ChartType.OHLCBar);
        ChartPresentationBounds bounds = new(-20m, 20m);
        var linear = ChartPresentationContract.Resolve(typed, new(PriceScaleType.Linear, ManualBounds: bounds));
        var inverted = ChartPresentationContract.Resolve(typed, new(PriceScaleType.Inverted, ManualBounds: bounds));
        decimal[] prices = [-20m, -10m, 0m, 10m, 20m];
        const double height = 80d;
        double[] linearY = prices.Select(p => linear.ProjectInBoundsY(p, bounds, height)).ToArray();
        double[] invertedY = prices.Select(p => inverted.ProjectInBoundsY(p, bounds, height)).ToArray();
        Assert.Equal(new[] { 80d, 60d, 40d, 20d, 0d }, linearY);
        Assert.Equal(new[] { 0d, 20d, 40d, 60d, 80d }, invertedY);
        var existing = new CoordinateTransform();
        Assert.Equal(prices.Select(p => existing.GetY(p, bounds.Max, bounds.Min, height)), linearY);
        Assert.Equal(prices.Select(p => existing.GetY(p, bounds.Max, bounds.Min, height, isInverted: true)), invertedY);
        Assert.All(linearY.Zip(invertedY), y => Assert.Equal(height, y.First + y.Second));
        Assert.Equal(new[] { -20m, -10m, 0m, 10m, 20m }, prices);
        Assert.Equal(bounds, inverted.Options.ManualBounds);
        Assert.Throws<ArgumentOutOfRangeException>(() => inverted.ProjectInBoundsY(21m, bounds, height));
        output.WriteLine($"manual={bounds}; linear=[{string.Join(",",linearY)}]; inverted=[{string.Join(",",invertedY)}]; sum per pair={height}");
    }

    [Fact]
    public void ExistingBaselineCrossingIsExactAndCannotBridgeNullOrEquality()
    {
        var baseline = new AiChartBaselineOptions(Mode: AiChartBaselineMode.Value, Value: 100m);
        var minimal = AiChartMinimalOptions.SparklineDefault;
        var resolved = ChartPresentationContract.Resolve(Typed(ChartType.Area), new(Baseline: baseline, Minimal: minimal));
        Assert.Same(minimal, resolved.Options.Minimal);
        Assert.Same(baseline, resolved.Options.Baseline);
        Assert.True(resolved.TryGetExplicitBaselineCrossing(90m, 110m, out decimal t));
        Assert.Equal(0.5m, t);
        Assert.True(BaselineCrossingMath.TryComputeCrossingT(90m, 110m, 100m, out decimal direct));
        Assert.Equal(direct, t);
        Assert.False(resolved.TryGetExplicitBaselineCrossing(null, 110m, out _));
        Assert.False(resolved.TryGetExplicitBaselineCrossing(100m, 110m, out _));
        // 90→99 would cross 95. It must not cross the declared Value of 100.
        Assert.False(resolved.TryGetExplicitBaselineCrossing(90m, 99m, out _));
        Assert.Throws<ArgumentException>(() => ChartPresentationContract.Resolve(Typed(ChartType.Dot), new(Baseline: baseline)));
        output.WriteLine($"crossing 90→110 at 100: expected=0.5; actual={t}; delta={t-0.5m}");
    }

    [Fact]
    public void ImplicitBaselinesAreNotFabricatedByTheStandaloneContract()
    {
        var line = Typed(ChartType.Line);
        var autoNone = ChartPresentationContract.Resolve(line, new(Baseline: new(Mode: AiChartBaselineMode.Auto)));
        Assert.Equal(AiChartBaselineMode.Auto, autoNone.Options.Baseline?.Mode);
        Assert.False(autoNone.TryGetExplicitBaselineCrossing(90m, 110m, out _));

        var firstClose = ChartPresentationContract.Resolve(line,
            new(Baseline: new(Mode: AiChartBaselineMode.FirstClose)));
        Assert.Equal(AiChartBaselineMode.FirstClose, firstClose.Options.Baseline?.Mode);
        Assert.False(firstClose.TryGetExplicitBaselineCrossing(90m, 110m, out _));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(AiChartMinimalOptions.MaxPaddingPx, true)]
    [InlineData(AiChartMinimalOptions.MaxPaddingPx + 1, false)]
    public void CompactPaddingUsesExistingUnclampedBoundary(int padding, bool accepted)
    {
        var chart = Typed(ChartType.Line);
        var compact = AiChartMinimalOptions.SparklineDefault with { PaddingPx = padding };
        var options = new ChartPresentationOptions(Minimal: compact);
        if (accepted)
        {
            var resolved = ChartPresentationContract.Resolve(chart, options);
            Assert.Same(compact, resolved.Options.Minimal);
            Assert.Equal(padding, resolved.Options.Minimal?.PaddingPx);
        }
        else
        {
            var error = Assert.Throws<ArgumentOutOfRangeException>(() => ChartPresentationContract.Resolve(chart, options));
            Assert.Equal(padding, Assert.IsType<int>(error.ActualValue));
        }

        output.WriteLine($"padding={padding}; accepted={accepted}; max={AiChartMinimalOptions.MaxPaddingPx}");
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Log)]
    [InlineData(PriceScaleType.Inverted)]
    public void RendererConnection_LinePngUsesSameForwardAndInverse(PriceScaleType scale)
    {
        const decimal min = 1m;
        const decimal max = 10_000m;
        decimal[] values = [10m, 100m, 1000m];
        CandleData[] prices = values.Select((value, i) => Bar(Start.AddDays(i), value)).ToArray();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
        using var baselineProfile = RendererProfile();
        var labels = new RecordingRendererText(baselineProfile.TextPolicy);
        using var profile = new ChartRenderProfile(ChartRenderProfile.UserSettingsStyleName, baselineProfile.Palette,
            baselineProfile.SeriesAssigner, labels, baselineProfile.HeaderRenderer);
        var request = RendererRequest(typed);
        var result = AiChartImageRenderer.RenderPresentation(request, profile, new(scale, ManualBounds: new(min, max)));

        Assert.Equal(min, result.Axes.PriceMin);
        Assert.Equal(max, result.Axes.PriceMax);
        Assert.Equal(prices.Select(c => c.Timestamp), result.Bars.Select(b => b.Date));
        Assert.Equal(prices.Select(c => c.Close), typed.Candles.Select(c => c.Close));
        double top = result.Axes.PricePlotTopPx;
        double height = result.Axes.PricePlotBottomPx - top;
        var transform = new AiChartPlotTransform((int)result.Axes.PricePlotLeftPx, (int)top,
            (int)(result.Axes.PricePlotRightPx - result.Axes.PricePlotLeftPx), (int)height, min, max, values.Length, scale);
        var expectedFractions = scale switch
        {
            PriceScaleType.Log => new[] { 0.75, 0.5, 0.25 },
            PriceScaleType.Inverted => values.Select(v => (double)((v - min) / (max - min))).ToArray(),
            _ => values.Select(v => 1d - (double)((v - min) / (max - min))).ToArray(),
        };
        double[] actual = result.Bars.Select(b => b.CloseYPx).ToArray();
        for (int i = 0; i < values.Length; i++)
        {
            Assert.InRange(Math.Abs(actual[i] - (top + height * expectedFractions[i])), 0, 0.01);
            Assert.InRange(Math.Abs(values[i] - transform.ValueAt(transform.YPx(values[i]))), 0m, 0.00000001m);
            Assert.Equal(result.Bars[i].CloseYPx, result.TypedSeries!.Sources[i].YPx);
        }
        if (scale == PriceScaleType.Log)
            Assert.InRange(Math.Abs((actual[0] - actual[1]) - (actual[1] - actual[2])), 0, 0.02);

        Assert.Equal(AiChartImageStyle.PriceTickFractions.Count, labels.Drawn.Count);
        foreach ((string label, float baselineY) in labels.Drawn)
        {
            double row = Math.Round(baselineY - AiChartImageStyle.FontSizePx * AiChartImageStyle.TextCentreRatio
                - AiChartImageStyle.PixelCentreOffsetPx);
            double fraction = (row + AiChartImageStyle.PixelCentreOffsetPx - top) / height;
            decimal independentlyExpected = scale switch
            {
                PriceScaleType.Log => (decimal)Math.Pow(10d, 4d * (1d - fraction)),
                PriceScaleType.Inverted => min + (max - min) * (decimal)fraction,
                _ => min + (max - min) * (decimal)(1d - fraction),
            };
            Assert.Equal(AiChartImageRenderer.FormatPrice(independentlyExpected), label);
        }

        using var raster = SKBitmap.Decode(result.Png);
        Assert.NotNull(raster);
        Assert.Equal(request.WidthPx, raster.Width);
        Assert.Equal(request.HeightPx, raster.Height);
        var linear = AiChartImageRenderer.RenderPresentation(request, baselineProfile,
            new(PriceScaleType.Linear, ManualBounds: new(min, max)));
        if (scale == PriceScaleType.Linear)
        {
            Assert.Equal(linear.Bars.Select(b => b.CloseYPx), actual);
        }
        else
        {
            Assert.False(linear.Png.SequenceEqual(result.Png));
            if (scale == PriceScaleType.Inverted)
            {
                for (int i = 0; i < actual.Length; i++)
                    Assert.InRange(Math.Abs(actual[i] + linear.Bars[i].CloseYPx - 2d * top - height), 0, 0.02);
            }
        }

        var assembly = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; pid={Environment.ProcessId}; assembly={assembly.Location}; mvid={assembly.ManifestModule.ModuleVersionId}; sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(assembly.Location)))}");
        output.WriteLine($"scale={scale}; data=[{string.Join(",", values)}]; bounds=[{min},{max}]; top={top}; height={height}; expected=[{string.Join(",", expectedFractions.Select(y => top + height * y))}]; actual=[{string.Join(",", actual)}]; inverse=[{string.Join(",", values.Select(v => transform.ValueAt(transform.YPx(v))))}]; labels=[{string.Join(",", labels.Drawn.Select(p => p.Label))}]; PNG={result.Png.Length} B");
    }

    [Theory]
    [InlineData(ChartType.Line)]
    [InlineData(ChartType.Candlestick)]
    [InlineData(ChartType.HeikinAshi)]
    public void RendererConnection_UnspecifiedAndOldFallbackRetainPngGeometryAndWarnings(ChartType type)
    {
        CandleData[] prices = [
            new(Start, 80m, 110m, 70m, 100m, 40),
            new(Start.AddDays(1), 120m, 140m, 100m, 105m, 20),
            new(Start.AddDays(2), 110m, 130m, 90m, 115m, 50),
        ];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(type), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed) with { IncludeVolume = true };
        var original = AiChartImageRenderer.Render(request, profile);
        var unspecified = AiChartImageRenderer.RenderPresentation(request, profile, new());
        Assert.Equal(original.Png, unspecified.Png);
        Assert.Equal(original.Axes, unspecified.Axes);
        Assert.Equal(original.Bars, unspecified.Bars);
        Assert.Equal(original.Warnings, unspecified.Warnings);
        Assert.DoesNotContain(AiChartImageRenderer.LogScaleFallbackWarning, original.Warnings ?? Array.Empty<string>());

        var legacyLog = AiChartImageRenderer.Render(request with { PriceScale = PriceScaleType.Log }, profile);
        Assert.Equal(original.Png, legacyLog.Png);
        Assert.Equal(original.Axes, legacyLog.Axes);
        Assert.Equal(original.Bars, legacyLog.Bars);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, legacyLog.Warnings!);

        if (type is ChartType.Line or ChartType.Candlestick)
        {
            var newLinear = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear));
            Assert.Equal(original.Png, newLinear.Png);
            Assert.Equal(original.Bars, newLinear.Bars);
            var newInverted = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Inverted));
            Assert.Equal(original.Panels.Where(p => p.Kind != AiChartPanelKind.Price),
                newInverted.Panels.Where(p => p.Kind != AiChartPanelKind.Price));
        }
        else
        {
            Assert.Throws<NotSupportedException>(() =>
                AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Inverted)));
        }

        output.WriteLine($"old typed {type}; exact PNG size={original.Png.Length}; legacy Log bytes and bars unchanged; warning={AiChartImageRenderer.LogScaleFallbackWarning}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RendererConnection_NonPositiveDrawnLogCloseRefusesBeforeRendering(int invalid)
    {
        CandleData[] prices = [Bar(Start, 10m), Bar(Start.AddDays(1), invalid), Bar(Start.AddDays(2), 100m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        var error = Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Log, ManualBounds: new(1m, 1000m))));
        Assert.Equal("NON_POSITIVE_LOG_PRICE", error.ErrorCode);
        Assert.Contains("position 1", error.Message);
        Assert.Equal(prices.Select(c => c.Close), typed.Candles.Select(c => c.Close));
        output.WriteLine($"invalid drawn position=1; price={invalid}; reason={error.ErrorCode}; data preserved");
    }

    [Fact]
    public void RendererConnection_UnconnectedPriceCombinationsDoNotSilentlyPaint()
    {
        CandleData[] prices = [Bar(Start, 10m), Bar(Start.AddDays(1), 100m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        Assert.Throws<NotSupportedException>(() =>
            AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Percent)));
        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Percent, ChartNormalizationMode.Index100)));
        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Percent, ChartNormalizationMode.PercentChange)));
        Assert.Contains("Clipping", Assert.Throws<NotSupportedException>(() =>
            AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Log, ManualBounds: new(30m, 200m)))).Message);
        using var frozen = ChartRenderProfile.CreateAiRecognitionV1(AiChartBackground.White);
        Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.RenderPresentation(request, frozen, new(PriceScaleType.Log)));
    }

    [Fact]
    public void RendererConnection_InvertedRejectsUnrepresentableManualRangeWithoutLinearRescue()
    {
        CandleData[] prices = [Bar(Start, 10m), Bar(Start.AddDays(1), 100m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        ChartPresentationBounds wide = new(decimal.MinValue, decimal.MaxValue);
        var original = new AiChartPlotTransform(0, 0, 120, 80, wide.Min, wide.Max, prices.Length);
        Assert.Equal(40d, original.YPx(0m));
        var error = Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Inverted, ManualBounds: wide)));
        Assert.Contains("range is too wide", error.Message);
        output.WriteLine($"ordered manual bounds=[{wide.Min},{wide.Max}]; legacy Y(0)=40; explicit inverted rejected: {error.Message}");
    }

    [Theory]
    [InlineData(ChartType.Candlestick)]
    [InlineData(ChartType.Line)]
    [InlineData(ChartType.Area)]
    [InlineData(ChartType.Dot)]
    [InlineData(ChartType.OHLCBar)]
    [InlineData(ChartType.Invisible)]
    public void LogPadding_TypedAutoRangeUsesPositiveSourceAndKeepsOldLinearRoute(ChartType type)
    {
        CandleData[] prices = [new(Start, 20m, 30m, 10m, 20m, 10), new(Start.AddDays(1), 100m, 200m, 80m, 150m, 20)];
        decimal rawMin = type is ChartType.Line or ChartType.Area ? 20m : 10m;
        decimal rawMax = type is ChartType.Line or ChartType.Area ? 150m : 200m;
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(type), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        var original = AiChartImageRenderer.Render(request, profile);
        var explicitLinear = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear));
        Assert.Equal(original.Png, explicitLinear.Png);
        Assert.Equal(original.Axes.PriceMin, explicitLinear.Axes.PriceMin);
        Assert.Equal(original.Axes.PriceMax, explicitLinear.Axes.PriceMax);

        var image = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Log));
        double height = image.Axes.PricePlotBottomPx - image.Axes.PricePlotTopPx;
        double ratio = (double)(rawMax / rawMin);
        double padFactor = Math.Pow(ratio, 10d / height); // Standard image and GUI rule: ten physical pixels per edge.
        double expectedMin = (double)rawMin / padFactor;
        double expectedMax = (double)rawMax * padFactor;
        Assert.InRange(Math.Abs((double)image.Axes.PriceMin - expectedMin), 0d, 1e-10);
        Assert.InRange(Math.Abs((double)image.Axes.PriceMax - expectedMax), 0d, 1e-10);
        Assert.Equal(prices.Select(c => c.Close), typed.Candles.Select(c => c.Close));
        for (int i = 0; i < prices.Length; i++)
        {
            double distance = height * Math.Log(expectedMax / (double)prices[i].Close) / Math.Log(expectedMax / expectedMin);
            Assert.InRange(Math.Abs(image.Bars[i].CloseYPx - (image.Axes.PricePlotTopPx + distance)), 0d, 0.01d);
        }

        var manual = AiChartImageRenderer.RenderPresentation(request, profile,
            new(PriceScaleType.Log, ManualBounds: new(1m, 1_000m)));
        Assert.Equal(1m, manual.Axes.PriceMin);
        Assert.Equal(1_000m, manual.Axes.PriceMax);
        Assert.NotEmpty(image.Png);
        output.WriteLine($"{type}: source [{rawMin},{rawMax}], height={height}, old linear=[{original.Axes.PriceMin},{original.Axes.PriceMax}], log actual=[{image.Axes.PriceMin},{image.Axes.PriceMax}], expected=[{expectedMin:R},{expectedMax:R}]");
        RendererAreaLogIdentity();
    }

    [Fact]
    public void LogPadding_SharedArithmeticRetainsAsymmetryAndCallerOwnedCollapsePolicy()
    {
        double min = Math.Log(10d);
        double max = Math.Log(200d);
        var padded = AiChartImageRenderer.ApplyLogSpacePadding(min, max, max - min, 200m, 10m, 25m);
        Assert.InRange(Math.Abs(Math.Exp(padded.Min) - 10d / Math.Pow(20d, 1d / 8d)), 0d, 1e-12);
        Assert.InRange(Math.Abs(Math.Exp(padded.Max) - 200d * Math.Pow(20d, 1d / 20d)), 0d, 1e-12);
        Assert.Equal((min, max), AiChartImageRenderer.ApplyLogSpacePadding(min, max, max - min, 100m, 0m, 0m));
        var rescued = AiChartImageRenderer.ApplyLogSpacePadding(min, min, 1d, 0.5m, 2m, 3m);
        Assert.Equal((min - 3d, min + 2d), rescued);
        output.WriteLine($"log asymmetric edges 10px/25px and separately supplied unit span: {padded.Min:R} / {padded.Max:R}");
    }

    [Fact]
    public void LogPadding_WideAndTinyPositivePricesAreNotClampedToGuiSafetyRange()
    {
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var profile = RendererProfile();
        foreach (var (min, max) in new[] { (1m, 1_000m), (0.0000000000000000000000000001m, 0.000000000000000000000000003m) })
        {
            CandleData[] prices = [Bar(Start, min), Bar(Start.AddDays(1), max)];
            using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
            var request = RendererRequest(typed);
            var image = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Log));
            Assert.True(image.Axes.PriceMin > 0m && image.Axes.PriceMin <= min);
            Assert.True(image.Axes.PriceMax >= max);
            Assert.NotEmpty(image.Png);
            if (min == 1m)
                Assert.True(AiChartImageRenderer.Render(request, profile).Axes.PriceMin < 0m);
            else
                Assert.True(image.Axes.PriceMax < 0.0000000001m);
            output.WriteLine($"positive [{min},{max}]; effective=[{image.Axes.PriceMin},{image.Axes.PriceMax}]; PNG={image.Png.Length} B");
        }
    }

    [Theory]
    [InlineData("collapsed")]
    [InlineData("underflow")]
    [InlineData("overflow")]
    public void LogPadding_InvalidAutoBoundsRejectSeparatelyFromBadConsumedPrice(string scenario)
    {
        decimal smallest = 0.0000000000000000000000000001m;
        (decimal min, decimal max) = scenario switch
        {
            "collapsed" => (10_000_000_000_000_000_000_000_000_000m,
                10_000_000_000_000_000_000_000_000_001m),
            "underflow" => (smallest, 1_000_000_000m),
            _ => (1m, decimal.MaxValue),
        };
        CandleData[] prices = [Bar(Start, min), Bar(Start.AddDays(1), max)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
        using var baseline = RendererProfile();
        var labels = new RecordingRendererText(baseline.TextPolicy);
        using var profile = new ChartRenderProfile(ChartRenderProfile.UserSettingsStyleName, baseline.Palette,
            baseline.SeriesAssigner, labels, baseline.HeaderRenderer);
        var invalid = Assert.Throws<ArgumentException>(() =>
            AiChartImageRenderer.RenderPresentation(RendererRequest(typed), profile, new(PriceScaleType.Log)));
        Assert.Contains("automatic logarithmic price bounds", invalid.Message);
        Assert.Empty(labels.Drawn);
        Assert.Equal(prices.Select(c => c.Close), typed.Candles.Select(c => c.Close));
        output.WriteLine($"{scenario}; positive inputs={min},{max}; no fallback or labels; {invalid.Message}");
    }

    [Fact]
    public void LogPadding_CompactCloseRangeKeepsExistingFinalEdgeFraction()
    {
        CandleData[] prices = [Bar(Start, 10m), Bar(Start.AddDays(1), 200m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        request = request with { LayoutOptions = request.LayoutOptions! with
            { Preset = AiChartPreset.Sparkline, CompactVerticalPaddingPercent = 10m } };
        var image = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Log));
        double height = image.Axes.PricePlotBottomPx - image.Axes.PricePlotTopPx;
        double factor = Math.Pow(20d, 1d / 8d);
        Assert.InRange(Math.Abs((double)image.Axes.PriceMin - 10d / factor), 0d, 1e-10);
        Assert.InRange(Math.Abs((double)image.Axes.PriceMax - 200d * factor), 0d, 1e-10);
        Assert.InRange(Math.Abs(image.Bars[0].CloseYPx - (image.Axes.PricePlotBottomPx - height / 10d)), 0d, 0.01d);
        Assert.InRange(Math.Abs(image.Bars[1].CloseYPx - (image.Axes.PricePlotTopPx + height / 10d)), 0d, 0.01d);
        output.WriteLine($"compact close edges {image.Bars[1].CloseYPx:R} / {image.Bars[0].CloseYPx:R}; plot {height:R}, ratio .10");
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Inverted)]
    public void RendererConnection_ManualLineClipsWithoutAffectingAdjacentVolume(PriceScaleType scale)
    {
        CandleData[] prices = [Bar(Start, -5m), Bar(Start.AddDays(1), 5m), Bar(Start.AddDays(2), 15m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed) with { IncludeVolume = true };
        var baseline = AiChartImageRenderer.Render(request, profile);
        var clipped = AiChartImageRenderer.RenderPresentation(request, profile, new(scale, ManualBounds: new(0m, 10m)));
        Assert.Equal(0m, clipped.Axes.PriceMin);
        Assert.Equal(10m, clipped.Axes.PriceMax);
        Assert.Contains(clipped.Bars, bar => bar.CloseYPx < clipped.Axes.PricePlotTopPx);
        Assert.Contains(clipped.Bars, bar => bar.CloseYPx > clipped.Axes.PricePlotBottomPx);
        Assert.Equal(prices.Select(c => c.Close), typed.Candles.Select(c => c.Close));
        using var unchanged = SKBitmap.Decode(baseline.Png);
        using var actual = SKBitmap.Decode(clipped.Png);
        var volume = Assert.Single(clipped.Panels.Where(p => p.Kind == AiChartPanelKind.Volume));
        int left = (int)clipped.Axes.PricePlotLeftPx;
        int right = (int)clipped.Axes.PricePlotRightPx;
        int above = (int)volume.TopPx;
        int below = (int)volume.BottomPx;
        int changes = 0;
        for (int y = above; y < below; y++)
        for (int x = left; x < right; x++)
            changes += actual.GetPixel(x, y) == unchanged.GetPixel(x, y) ? 0 : 1;
        Assert.Equal(0, changes);
        output.WriteLine($"scale={scale}; clipped bounds=[0,10]; retained raw closes [-5,5,15]; adjacent volume pixels={(right-left)*(below-above)}; differences={changes}");
    }

    [Fact]
    public void RendererConnection_LogExtremeManualRangeRefusesBeforePriceLabels()
    {
        decimal max = decimal.MaxValue - 1_000_000_000_000_000_000m;
        decimal min = max - 100_000_000_000_000_000_000m;
        Assert.True(0m < min && min < max && (double)min < (double)max);
        CandleData[] prices = [Bar(Start, min), Bar(Start.AddDays(1), max)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
        using var baseline = RendererProfile();
        var labels = new RecordingRendererText(baseline.TextPolicy);
        using var profile = new ChartRenderProfile(ChartRenderProfile.UserSettingsStyleName, baseline.Palette,
            baseline.SeriesAssigner, labels, baseline.HeaderRenderer);
        var request = RendererRequest(typed);
        var options = new ChartPresentationOptions(PriceScaleType.Log, ManualBounds: new(min, max));
        output.WriteLine($"positive ordered bounds=[{min},{max}]; actual double endpoints distinct; price axis enabled");
        var error = Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderPresentation(request, profile, options));
        Assert.Contains("price labels", error.Message);
        Assert.IsType<OverflowException>(error.InnerException);
        Assert.Empty(labels.Drawn);
        Assert.Equal(prices.Select(c => c.Close), typed.Candles.Select(c => c.Close));
        var withoutLabels = request with { LayoutOptions = request.LayoutOptions! with { Minimal = request.LayoutOptions.Minimal! with { IncludePriceAxis = false } } };
        var noAxis = AiChartImageRenderer.RenderPresentation(withoutLabels, profile, options);
        Assert.Equal(min, noAxis.Axes.PriceMin);
        Assert.Equal(max, noAxis.Axes.PriceMax);
        Assert.NotEmpty(noAxis.Png);
        var assembly = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"refusal before labels={error.Message}; cause={error.InnerException!.GetType().Name}; no-axis PNG={noAxis.Png.Length} B; sdk runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; pid={Environment.ProcessId}; Core MVID={assembly.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(assembly.Location)))}");
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Log)]
    [InlineData(PriceScaleType.Inverted)]
    public void RendererArea_OffUsesPanelBottomAndSharedCoordinates(PriceScaleType scale)
    {
        decimal[] closes = [10m, 100m, 1000m];
        decimal max = scale == PriceScaleType.Log ? 10_000m : 250m;
        // Ordinary scales use in-range asymmetric points to keep the fill test well away from either edge.
        if (scale != PriceScaleType.Log)
            closes = [10m, 100m, 200m];
        const decimal min = 1m;
        CandleData[] prices = closes.Select((value, i) => Bar(Start.AddDays(i), value)).ToArray();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Area), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        var bounds = new ChartPresentationBounds(min, max);
        var result = AiChartImageRenderer.RenderPresentation(request, profile, new(scale,
            ManualBounds: bounds, Baseline: new(Mode: AiChartBaselineMode.Off, FillAlpha: byte.MaxValue)));
        var noFill = AiChartImageRenderer.RenderPresentation(request, profile, new(scale,
            ManualBounds: bounds, Baseline: new(Mode: AiChartBaselineMode.Off, FillAlpha: 0)));
        Assert.Null(result.ResolvedBaseline);
        Assert.Equal(result.Bars, noFill.Bars);
        Assert.Equal(prices.Select(p => p.Timestamp), result.Bars.Select(b => b.Date));
        Assert.Equal(closes, typed.Candles.Select(c => c.Close));
        Assert.Equal(min, result.Axes.PriceMin);
        Assert.Equal(max, result.Axes.PriceMax);
        double top = result.Axes.PricePlotTopPx;
        double bottom = result.Axes.PricePlotBottomPx;
        double height = bottom - top;
        double[] fractions = scale switch
        {
            PriceScaleType.Log => [0.75d, 0.5d, 0.25d],
            PriceScaleType.Inverted => closes.Select(v => (double)((v - min) / (max - min))).ToArray(),
            _ => closes.Select(v => 1d - (double)((v - min) / (max - min))).ToArray(),
        };
        var transform = new AiChartPlotTransform((int)result.Axes.PricePlotLeftPx, (int)top,
            (int)(result.Axes.PricePlotRightPx - result.Axes.PricePlotLeftPx), (int)height, min, max, closes.Length, scale);
        for (int i = 0; i < closes.Length; i++)
        {
            Assert.InRange(Math.Abs(result.Bars[i].CloseYPx - (top + fractions[i] * height)), 0d, 0.01d);
            Assert.InRange(Math.Abs(closes[i] - transform.ValueAt(transform.YPx(closes[i]))), 0m, 0.00000001m);
        }
        if (scale == PriceScaleType.Inverted)
        {
            var linear = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear, ManualBounds: bounds));
            for (int i = 0; i < closes.Length; i++)
                Assert.InRange(Math.Abs(linear.Bars[i].CloseYPx + result.Bars[i].CloseYPx - top - bottom), 0d, 0.02d);
        }

        using var filled = SKBitmap.Decode(result.Png);
        using var empty = SKBitmap.Decode(noFill.Png);
        Assert.NotNull(filled);
        Assert.NotNull(empty);
        int x = (int)result.Bars[1].XPx;
        int below = (int)Math.Round((result.Bars[1].CloseYPx + bottom) / 2d);
        int above = (int)Math.Round((result.Bars[1].CloseYPx + top) / 2d);
        Assert.NotEqual(empty.GetPixel(x, below), filled.GetPixel(x, below));
        Assert.Equal(empty.GetPixel(x, above), filled.GetPixel(x, above));
        output.WriteLine($"Area {scale} Off: bounds=[{min},{max}]; values=[{string.Join(",",closes)}]; expected=[{string.Join(",",fractions.Select(f => top + f*height))}]; Y=[{string.Join(",",result.Bars.Select(b => b.CloseYPx))}]; inverse=[{string.Join(",",closes.Select(v => transform.ValueAt(transform.YPx(v))))}]; bottom sample ({x},{below}) differs; top sample ({x},{above}) equal; PNG={result.Png.Length} B");
        RendererAreaLogIdentity();
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Log)]
    [InlineData(PriceScaleType.Inverted)]
    public void RendererArea_ValueUsesRawDecimalCrossingAndStoredStyle(PriceScaleType scale)
    {
        CandleData[] prices = [Bar(Start, 10m), Bar(Start.AddDays(1), 1000m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Area), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        const decimal baseline = 100m;
        ChartPresentationBounds bounds = scale == PriceScaleType.Log ? new(1m, 10_000m) : new(1m, 1100m);
        var style = new AiChartBaselineOptions(AiChartBaselineMode.Value, baseline,
            AboveColorHex: "#FF0000", BelowColorHex: "#0000FF", LineColorHex: "#00FF00",
            LineStyle: AiChartBaselineLineStyle.Solid, FillAlpha: byte.MaxValue);
        var result = AiChartImageRenderer.RenderPresentation(request, profile, new(scale, ManualBounds: bounds, Baseline: style));
        Assert.Equal(baseline, result.ResolvedBaseline);
        Assert.True(BaselineCrossingMath.TryComputeCrossingT(10m, 1000m, baseline, out decimal sharedT));
        decimal expectedT = 1m / 11m;
        Assert.Equal(expectedT, sharedT);

        double top = result.Axes.PricePlotTopPx;
        double height = result.Axes.PricePlotBottomPx - top;
        double inverseFraction = (double)((baseline - bounds.Min) / (bounds.Max - bounds.Min));
        double baseFraction = scale == PriceScaleType.Log ? 0.5d : scale == PriceScaleType.Inverted
            ? inverseFraction : 1d - inverseFraction;
        double yBase = top + height * baseFraction;
        double x0 = result.Bars[0].XPx;
        double x1 = result.Bars[1].XPx;
        double expectedX = x0 + (x1 - x0) * (double)expectedT;

        using var png = SKBitmap.Decode(result.Png);
        Assert.NotNull(png);
        var aboveColor = new SKColor(255, 0, 0);
        var belowColor = new SKColor(0, 0, 255);
        var lineColor = new SKColor(0, 255, 0);

        int belowX = (int)Math.Round(x0 + (expectedX - x0) / 4d);
        int aboveX = (int)Math.Round(expectedX + (x1 - expectedX) / 3d);
        double belowBoundary = result.Bars[0].CloseYPx + (yBase - result.Bars[0].CloseYPx) * (belowX - x0) / (expectedX - x0);
        double aboveBoundary = yBase + (result.Bars[1].CloseYPx - yBase) * (aboveX - expectedX) / (x1 - expectedX);
        int belowY = (int)Math.Round((belowBoundary + yBase) / 2d);
        int aboveY = (int)Math.Round((aboveBoundary + yBase) / 2d);
        Assert.Equal(belowColor, png.GetPixel(belowX, belowY));
        Assert.Equal(aboveColor, png.GetPixel(aboveX, aboveY));
        int guideX = (int)Math.Round((result.Axes.PricePlotLeftPx + x0) / 2d);
        int guideY = (int)Math.Round(yBase);
        Assert.Contains(Enumerable.Range(guideY - 1, 3), y => png.GetPixel(guideX, y) == lineColor);
        if (scale == PriceScaleType.Log)
        {
            // At one quarter of the segment, screen-linear splitting would still be below;
            // the agreed raw decimal crossing has already put this point above.
            int logX = (int)Math.Round(x0 + (x1 - x0) / 4d);
            double logY = yBase + (result.Bars[1].CloseYPx - yBase) * (logX - expectedX) / (x1 - expectedX);
            Assert.Equal(aboveColor, png.GetPixel(logX, (int)Math.Round((logY + yBase) / 2d)));
        }

        output.WriteLine($"Area {scale} Value: baseline={baseline}; expected/raw t={expectedT}/{sharedT}; delta={sharedT-expectedT}; crossing=({expectedX},{yBase}); sampled Red/Blue and Green guide; PNG={result.Png.Length} B");
    }

    [Fact]
    public void RendererArea_EqualityKeepsBaselineStrokeWithoutFillingBelow()
    {
        CandleData[] prices = [Bar(Start, 100m), Bar(Start.AddDays(1), 100m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Area), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        var style = new AiChartBaselineOptions(AiChartBaselineMode.Value, 100m,
            AboveColorHex: "#FF0000", BelowColorHex: "#0000FF", FillAlpha: byte.MaxValue, ShowLine: false);
        var result = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Log, ManualBounds: new(1m, 10_000m), Baseline: style));
        var noFill = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Log,
            ManualBounds: new(1m, 10_000m), Baseline: style with { FillAlpha = 0 }));
        Assert.Equal(100m, result.ResolvedBaseline);
        Assert.Equal(result.Png, noFill.Png);
        using var image = SKBitmap.Decode(result.Png);
        int x = (int)Math.Round((result.Bars[0].XPx + result.Bars[1].XPx) / 2d);
        int y = (int)Math.Round(result.Bars[0].CloseYPx);
        Assert.Contains(Enumerable.Range(y - 1, 3), row =>
        {
            SKColor pixel = image.GetPixel(x, row);
            return pixel.Red > pixel.Blue && pixel.Red > pixel.Green;
        });
        output.WriteLine($"equal baseline bars [100,100]: x={x}, Y={y}; baseline stroke present, fill-on and fill-off PNG exact");
    }

    [Fact]
    public void RendererArea_RejectsActualInvalidLogBaselineAndDefersOtherBaselineModes()
    {
        CandleData[] prices = [Bar(Start, 10m), Bar(Start.AddDays(1), 100m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Area), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        foreach (decimal invalid in new[] { 0m, -1m })
        {
            var option = new ChartPresentationOptions(PriceScaleType.Log,
                ManualBounds: new(1m, 1000m), Baseline: new(AiChartBaselineMode.Value, invalid));
            var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderPresentation(request, profile, option));
            Assert.Equal("NON_POSITIVE_LOG_PRICE", error.ErrorCode);
        }
        Assert.Throws<NotSupportedException>(() => AiChartImageRenderer.RenderPresentation(request, profile,
            new(PriceScaleType.Log, ManualBounds: new(1m, 1000m), Baseline: new(AiChartBaselineMode.Value, 2000m))));
        foreach (var mode in new[] { AiChartBaselineMode.Auto, AiChartBaselineMode.FirstClose })
            Assert.Throws<NotSupportedException>(() => AiChartImageRenderer.RenderPresentation(request, profile,
                new(PriceScaleType.Linear, Baseline: new(Mode: mode))));
        Assert.Throws<NotSupportedException>(() => AiChartImageRenderer.RenderPresentation(request, profile,
            new(Baseline: new(AiChartBaselineMode.Value, 20m))));
        Assert.Equal(prices.Select(c => c.Close), typed.Candles.Select(c => c.Close));
    }

    [Fact]
    public void RendererArea_UnspecifiedAndExplicitLinearPreserveLegacyPng()
    {
        CandleData[] prices = [Bar(Start, 10m), Bar(Start.AddDays(1), 100m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Area), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        var original = AiChartImageRenderer.Render(request, profile);
        var unspecified = AiChartImageRenderer.RenderPresentation(request, profile, new());
        var explicitLinear = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear));
        var flatLegacyLog = AiChartImageRenderer.Render(request with { PriceScale = PriceScaleType.Log }, profile);
        Assert.Equal(original.Png, unspecified.Png);
        Assert.Equal(original.Png, explicitLinear.Png);
        Assert.Equal(original.Png, flatLegacyLog.Png);
        Assert.Equal(original.Bars, explicitLinear.Bars);
        Assert.Null(original.ResolvedBaseline);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, flatLegacyLog.Warnings!);
        Assert.DoesNotContain(AiChartImageRenderer.LogScaleFallbackWarning, explicitLinear.Warnings ?? Array.Empty<string>());
        output.WriteLine($"Area legacy/unspecified/explicit Linear PNG byte equality across {original.Png.Length} B");
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Log)]
    [InlineData(PriceScaleType.Inverted)]
    public void RendererDot_PaintsStoredDirectionColorsAtTheActualProjectedCloses(PriceScaleType scale)
    {
        const decimal min = 1m;
        const decimal max = 10_000m;
        decimal[] closes = [100m, 10m, 100m, 100m, 1000m];
        CandleData[] raw = closes.Select((value, i) => new CandleData(Start.AddDays(i),
            value + 1m, value + 2m, value - 1m, value, 10)).ToArray();
        var settings = new GlobalChartSettings
        {
            DotUpColor = "#E01050", DotDownColor = "#3010E0", DotNaturalColor = "#10A060",
            DotBaseRadius = 6, DotShape = DotShapeType.Square,
        };
        var spec = ChartTypeRenderContract.Resolve(ChartType.Dot, null, settings);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(spec, raw, 1, raw.Length - 1, budget);
        using var profile = RendererProfile();
        AiChartImageRequest request = RendererRequest(typed);
        AiChartImageResult result = AiChartImageRenderer.RenderPresentation(request, profile,
            new(scale, ManualBounds: new(min, max)));
        Assert.Equal(ChartRenderAxisKind.Time, result.TypedSeries!.AxisKind);
        Assert.Equal(closes.Skip(1), typed.Candles.Select(c => c.Close));
        Assert.Equal(raw.Skip(1).Select(c => c.Timestamp), result.Bars.Select(b => b.Date));
        Assert.Equal(min, result.Axes.PriceMin);
        Assert.Equal(max, result.Axes.PriceMax);
        var axes = result.Axes;
        double height = axes.PricePlotBottomPx - axes.PricePlotTopPx;
        var transform = new AiChartPlotTransform((int)axes.PricePlotLeftPx, (int)axes.PricePlotTopPx,
            (int)(axes.PricePlotRightPx - axes.PricePlotLeftPx), (int)height, min, max, result.Bars.Count, scale);
        double ExpectedY(decimal price) => axes.PricePlotTopPx + height * (scale switch
        {
            PriceScaleType.Log => 1d - Math.Log10((double)price) / 4d,
            PriceScaleType.Inverted => (double)((price - min) / (max - min)),
            _ => 1d - (double)((price - min) / (max - min)),
        });
        using var image = SKBitmap.Decode(result.Png);
        Assert.NotNull(image);
        SKColor[] colors = [new(0x30, 0x10, 0xE0), new(0xE0, 0x10, 0x50), new(0x10, 0xA0, 0x60), new(0xE0, 0x10, 0x50)];
        for (int i = 0; i < result.Bars.Count; i++)
        {
            var bar = result.Bars[i];
            CandleData candle = raw[i + 1];
            double[] expected = [ExpectedY(candle.Open), ExpectedY(candle.High), ExpectedY(candle.Low), ExpectedY(candle.Close)];
            double[] actual = [bar.OpenYPx, bar.HighYPx, bar.LowYPx, bar.CloseYPx];
            double maxDelta = 0d;
            for (int component = 0; component < expected.Length; component++)
            {
                // Image bar coordinates are snapped to two decimals, midpoint away from zero.
                expected[component] = Math.Round(expected[component], 2, MidpointRounding.AwayFromZero);
                double delta = Math.Abs(expected[component] - actual[component]);
                Assert.InRange(delta, 0d, .01d);
                maxDelta = Math.Max(maxDelta, delta);
            }
            output.WriteLine($"Dot {scale} bar={i} expected OHLC Y=({string.Join(",", expected)}); actual=({string.Join(",", actual)}); maxDeltaPx={maxDelta:R}");
            Assert.Equal(bar.CloseYPx, result.TypedSeries.Sources[i].YPx);
            Assert.InRange(Math.Abs(transform.ValueAt(transform.YPx(candle.Close)) - candle.Close), 0m, .00000001m);
            Assert.Equal(colors[i], image.GetPixel((int)Math.Floor(bar.XPx), (int)Math.Floor(bar.CloseYPx)));
        }
        Assert.Equal(Enumerable.Range(1, 4), result.TypedSeries.Sources.Select(s => s.SourceIndex));
        output.WriteLine($"Dot {scale}: closeY={string.Join(",", result.Bars.Select(b => b.CloseYPx))}; OHLC/4 saved-color centers PASS");
        RendererAreaLogIdentity();
    }

    [Theory]
    [InlineData(10, 12, 0, 10, 2)]
    [InlineData(0, 12, 0, 10, 0)]
    [InlineData(10, 12, -1, -1, 2)]
    public void RendererDot_LogRefusesNonPositiveConsumedOhlcBeforeRendering(int open, int high, int low, int close, int component)
    {
        CandleData[] candles = [Bar(Start, 100m), new(Start.AddDays(1), open, high, low, close, 10)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Dot), candles, 0, candles.Length, budget);
        using var profile = RendererProfile();
        var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderPresentation(
            RendererRequest(typed), profile, new(PriceScaleType.Log, ManualBounds: new(1m, 1_000m))));
        Assert.Equal(ChartPresentationContract.NonPositiveLogPriceCode, error.ErrorCode);
        Assert.Contains($"position {component}", error.Message);
        Assert.Equal(candles[1], typed.Candles[1]);
    }

    [Fact]
    public void RendererDot_UnspecifiedAndExplicitLinearPreserveLegacyPngAndLogBoundsStayStrict()
    {
        CandleData[] candles = [Bar(Start, 10m), Bar(Start.AddDays(1), 100m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Dot), candles, 0, candles.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        var legacy = AiChartImageRenderer.Render(request, profile);
        var oldLog = AiChartImageRenderer.Render(request with { PriceScale = PriceScaleType.Log }, profile);
        var explicitLinear = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear));
        Assert.Equal(legacy.Png, AiChartImageRenderer.RenderPresentation(request, profile, new()).Png);
        Assert.Equal(legacy.Png, explicitLinear.Png);
        Assert.Equal(legacy.Png, oldLog.Png);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, oldLog.Warnings!);
        Assert.DoesNotContain(AiChartImageRenderer.LogScaleFallbackWarning, explicitLinear.Warnings ?? Array.Empty<string>());
        Assert.Contains("Clipping", Assert.Throws<NotSupportedException>(() => AiChartImageRenderer.RenderPresentation(
            request, profile, new(PriceScaleType.Log, ManualBounds: new(20m, 200m)))).Message);
        var badBounds = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderPresentation(
            request, profile, new(PriceScaleType.Log, ManualBounds: new(0m, 200m))));
        Assert.Equal(ChartPresentationContract.NonPositiveLogPriceCode, badBounds.ErrorCode);
        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderPresentation(
            request, profile, new(PriceScaleType.Linear, ChartNormalizationMode.Index100)));
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Log)]
    [InlineData(PriceScaleType.Inverted)]
    public void RendererOhlc_PaintsHighLowStemAndLeftOpenRightCloseAtPairedCoordinates(PriceScaleType scale)
    {
        const decimal min = 1m;
        const decimal max = 200m;
        CandleData[] raw =
        [
            new(Start, 25m, 90m, 10m, 60m, 10),
            new(Start.AddDays(1), 80m, 100m, 20m, 40m, 15),
        ];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.OHLCBar), raw, 0, raw.Length, budget);
        using var profile = RendererProfile();
        AiChartImageResult result = AiChartImageRenderer.RenderPresentation(RendererRequest(typed), profile,
            new(scale, ManualBounds: new(min, max)));
        var axes = result.Axes;
        Assert.Equal(ChartRenderAxisKind.Time, result.TypedSeries!.AxisKind);
        Assert.Equal(min, axes.PriceMin);
        Assert.Equal(max, axes.PriceMax);
        Assert.Equal(raw, typed.Candles);
        Assert.Equal(raw.Select(c => c.Timestamp), result.Bars.Select(b => b.Date));
        double top = axes.PricePlotTopPx, height = axes.PricePlotBottomPx - top;
        double width = axes.PricePlotRightPx - axes.PricePlotLeftPx;
        var projection = new AiChartPlotTransform((int)axes.PricePlotLeftPx, (int)top, (int)width,
            (int)height, min, max, raw.Length, scale);
        double ExpectedY(decimal price)
        {
            double f = scale == PriceScaleType.Log
                ? Math.Log10((double)price) / Math.Log10((double)max)
                : (double)((price - min) / (max - min));
            return Math.Round(top + height * (scale == PriceScaleType.Inverted ? f : 1d - f),
                2, MidpointRounding.AwayFromZero);
        }

        using var png = SKBitmap.Decode(result.Png);
        Assert.NotNull(png);
        SKColor background = profile.Palette.Background.ToSKColor();
        int half = AiChartImageRenderer.BodyWidthPx(projection.RawBodyWidthPx) / 2;
        Assert.True(half > 4);
        for (int i = 0; i < raw.Length; i++)
        {
            CandleData candle = raw[i];
            var bar = result.Bars[i];
            double[] expected = [ExpectedY(candle.Open), ExpectedY(candle.High), ExpectedY(candle.Low), ExpectedY(candle.Close)];
            double[] actual = [bar.OpenYPx, bar.HighYPx, bar.LowYPx, bar.CloseYPx];
            Assert.InRange(Math.Abs(axes.PricePlotLeftPx + (i + .5d) * width / raw.Length - bar.XPx), 0d, .01d);
            Assert.Equal(bar.CloseYPx, result.TypedSeries.Sources[i].YPx);
            Assert.Equal(i, result.TypedSeries.Sources[i].SourceIndex);
            foreach (var (price, component) in new[] { candle.Open, candle.High, candle.Low, candle.Close }.Select((v, j) => (v, j)))
            {
                Assert.InRange(Math.Abs(expected[component] - actual[component]), 0d, .01d);
                Assert.InRange(Math.Abs(projection.ValueAt(projection.YPx(price)) - price), 0m, .00000001m);
            }
            int x = (int)Math.Floor(bar.XPx);
            int lx = x - half / 2, rx = x + half / 2;
            Assert.True(HasOhlcInk(png, background, x, (bar.HighYPx + bar.LowYPx) / 2d));
            Assert.True(HasOhlcInk(png, background, lx, bar.OpenYPx));
            Assert.False(HasOhlcInk(png, background, rx, bar.OpenYPx));
            Assert.True(HasOhlcInk(png, background, rx, bar.CloseYPx));
            Assert.False(HasOhlcInk(png, background, lx, bar.CloseYPx));
            Assert.False(HasOhlcInk(png, background, x, Math.Min(bar.HighYPx, bar.LowYPx) - 3d));
            Assert.False(HasOhlcInk(png, background, x, Math.Max(bar.HighYPx, bar.LowYPx) + 3d));
            output.WriteLine($"OHLCBar {scale} bar={i}; expected Y=({string.Join(",", expected)}); actual Y=({string.Join(",", actual)}); X={bar.XPx:R}; stem/open/close actual PNG PASS");
        }
        RendererAreaLogIdentity();
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Inverted)]
    public void RendererOhlc_ClipsStemAtManualPanelEdgesAndPreservesOriginalOhlc(PriceScaleType scale)
    {
        CandleData[] raw =
        [
            new(Start, 35m, 90m, 10m, 60m, 10),
            new(Start.AddDays(1), 42m, 65m, 30m, 50m, 15),
        ];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.OHLCBar), raw, 0, raw.Length, budget);
        using var profile = RendererProfile();
        var result = AiChartImageRenderer.RenderPresentation(RendererRequest(typed) with { IncludeVolume = true }, profile,
            new(scale, ManualBounds: new(20m, 70m)));
        var axes = result.Axes;
        Assert.Equal(20m, axes.PriceMin);
        Assert.Equal(70m, axes.PriceMax);
        Assert.Equal(raw, typed.Candles);
        var bar = result.Bars[0];
        Assert.True(Math.Min(bar.LowYPx, bar.HighYPx) < axes.PricePlotTopPx);
        Assert.True(Math.Max(bar.LowYPx, bar.HighYPx) > axes.PricePlotBottomPx);
        using var png = SKBitmap.Decode(result.Png);
        Assert.NotNull(png);
        int x = (int)Math.Floor(bar.XPx);
        SKColor bg = profile.Palette.Background.ToSKColor();
        Assert.True(HasOhlcInk(png, bg, x, axes.PricePlotTopPx + 2));
        Assert.True(HasOhlcInk(png, bg, x, axes.PricePlotBottomPx - 3));
        Assert.False(HasOhlcInk(png, bg, x, axes.PricePlotTopPx - 3));
        Assert.False(HasOhlcInk(png, bg, x, axes.PricePlotBottomPx + 3));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RendererOhlc_LogRefusesNonPositiveLowEvenWhenOpenAndCloseArePositive(int low)
    {
        CandleData[] raw = [new(Start, 35m, 90m, low, 60m, 10), Bar(Start.AddDays(1), 60m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.OHLCBar), raw, 0, raw.Length, budget);
        using var profile = RendererProfile();
        var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderPresentation(
            RendererRequest(typed), profile, new(PriceScaleType.Log, ManualBounds: new(1m, 200m))));
        Assert.Equal(ChartPresentationContract.NonPositiveLogPriceCode, error.ErrorCode);
        Assert.Contains("position 2", error.Message);
        Assert.Equal(raw, typed.Candles);
    }

    [Fact]
    public void RendererOhlcManualLogClip_OnlyRendersTheIntersectionAndTicksWithVisibleRawPrices()
    {
        decimal tiny = 0.0000000000000000000000000001m;
        CandleData[] raw =
        [
            new(Start,            20m,          150m,       5m,        80m,        11),
            new(Start.AddDays(1), 100.000001m,  120m,       30m,       50m,        22),
            new(Start.AddDays(2), 50m,          80m,        5m,        9.999999m,  33),
            new(Start.AddDays(3), 101m,         120m,       100.000001m, 105m,     44),
            new(Start.AddDays(4), 9.99m,        9.999999m,  5m,        8m,         55),
            new(Start.AddDays(5), 100m,         130m,       8m,        10m,        66),
            new(Start.AddDays(6), 40m,          200m,       9m,        40m,        77),
            new(Start.AddDays(7), 50m, decimal.MaxValue, tiny,         60m,        88),
        ];
        const decimal min = 10m, max = 100m;
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.OHLCBar), raw, 0, raw.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed) with { IncludeVolume = true };
        var options = new ChartPresentationOptions(PriceScaleType.Log, ManualBounds: new(min, max));
        var actual = AiChartImageRenderer.RenderPresentation(request, profile, options);
        var axes = actual.Axes;
        Assert.Equal(min, axes.PriceMin);
        Assert.Equal(max, axes.PriceMax);
        Assert.Equal(raw, typed.Candles);
        Assert.Equal(raw.Select(c => c.Timestamp), actual.Bars.Select(c => c.Date));
        Assert.Equal(raw.Select(c => c.Timestamp), actual.TypedSeries!.Sources.Select(c => c.SourceDate));
        double top = axes.PricePlotTopPx, bottom = axes.PricePlotBottomPx;
        double height = bottom - top;
        double Y(decimal price) => bottom - height * Math.Log10((double)price / 10d);
        for (int i = 0; i < raw.Length; i++)
        {
            var position = actual.Bars[i];
            decimal[] values = [raw[i].Open, raw[i].High, raw[i].Low, raw[i].Close];
            double[] measured = [position.OpenYPx, position.HighYPx, position.LowYPx, position.CloseYPx];
            for (int j = 0; j < values.Length; j++)
                Assert.InRange(Math.Abs(Y(values[j]) - measured[j]), 0d, .01d);
            Assert.Equal(position.CloseYPx, actual.TypedSeries.Sources[i].YPx);
            output.WriteLine($"manual Log bar{i} OHLC=[{string.Join(",", values)}], expected Y=[{string.Join(",", values.Select(Y))}], retained Y=[{string.Join(",", measured)}].");
        }

        Assert.True(actual.Bars[0].HighYPx < top && actual.Bars[0].LowYPx > bottom);
        Assert.True(actual.Bars[7].HighYPx < top && actual.Bars[7].LowYPx > bottom);
        Assert.True(actual.Bars[3].OpenYPx < top && actual.Bars[4].CloseYPx > bottom);
        Assert.Equal(top, actual.Bars[5].OpenYPx);
        Assert.Equal(bottom, actual.Bars[5].CloseYPx);
        // The two just-outside ticks round to the exact panel edge in returned
        // two-decimal metadata. Painting still uses the authoritative decimal.
        Assert.Equal(top, actual.Bars[1].OpenYPx);
        Assert.Equal(bottom, actual.Bars[2].CloseYPx);

        using var png = SKBitmap.Decode(actual.Png);
        Assert.NotNull(png);
        SKColor background = profile.Palette.Background.ToSKColor();
        SKColor paintUp = profile.Palette.Up.ToSKColor();
        SKColor paintDown = profile.Palette.Down.ToSKColor();
        int body = AiChartImageRenderer.BodyWidthPx((axes.PricePlotRightPx - axes.PricePlotLeftPx) / raw.Length * .8d);
        int dx = Math.Max(2, body / 4);
        int X(int index) => (int)Math.Floor(actual.Bars[index].XPx);
        SKColor Pixel(int x, double y) => png.GetPixel(x, (int)Math.Floor(y));
        Assert.NotEqual(background, Pixel(X(0), top));
        Assert.NotEqual(background, Pixel(X(0), bottom - 1));
        Assert.NotEqual(background, Pixel(X(7), top));
        Assert.NotEqual(background, Pixel(X(7), bottom - 1));
        Assert.True(HasOhlcInk(png, background, X(0) - dx, Y(20m)));
        Assert.False(HasOhlcInk(png, background, X(0) + dx, Y(20m)));
        Assert.True(HasOhlcInk(png, background, X(0) + dx, Y(80m)));
        Assert.False(HasOhlcInk(png, background, X(0) - dx, Y(80m)));
        Assert.True(HasOhlcInk(png, background, X(1) + dx, Y(50m)));
        Assert.True(HasOhlcInk(png, background, X(2) - dx, Y(50m)));
        for (int o = 0; o < 2; o++)
        {
            Assert.Equal(background, Pixel(X(1) - dx, top + o));
            Assert.Equal(background, Pixel(X(2) + dx, bottom - 1 - o));
        }
        Assert.NotEqual(background, Pixel(X(1), top));
        Assert.Equal(background, Pixel(X(1), bottom - 1));
        Assert.Equal(background, Pixel(X(2), top));
        Assert.NotEqual(background, Pixel(X(2), bottom - 1));
        Assert.NotEqual(background, Pixel(X(5) - dx, top));
        Assert.NotEqual(background, Pixel(X(5) + dx, bottom - 1));
        Assert.Equal(background, Pixel(X(5) + dx, top));
        Assert.Equal(background, Pixel(X(5) - dx, bottom - 1));

        foreach (int whollyOutside in new[] { 3, 4 })
        {
            for (int y = (int)top; y < (int)bottom; y++)
            for (int x = X(whollyOutside) - dx; x <= X(whollyOutside) + dx; x++)
                Assert.Equal(background, png.GetPixel(x, y));
        }

        void ShapeColor(int index, int x, double y, SKColor expected)
        {
            var colored = Enumerable.Range(-1, 3).Select(dy => Pixel(x, y + dy)).Where(c => c != background).ToArray();
            Assert.NotEmpty(colored);
            // An antialiased 1px stroke can blend with white: select the most
            // saturated sample and compare which palette color it approaches.
            static int Difference(SKColor a, SKColor b) => Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue);
            var sample = colored.MinBy(c => Difference(c, expected));
            Assert.True(Difference(sample, expected) < Difference(sample, expected == paintUp ? paintDown : paintUp),
                $"OHLC style at bar {index}: {sample} did not match {expected}.");
        }
        ShapeColor(0, X(0) - dx, Y(20m), paintUp);
        ShapeColor(1, X(1) + dx, Y(50m), paintDown);
        ShapeColor(6, X(6) + dx, Y(40m), paintUp); // Existing OHLC uses Close >= Open.

        // The adjacent volume panel is the same as the old in-range Log path
        // with identical timestamps, volumes and candle directions.
        CandleData[] inside = raw.Select(c => c with
        {
            High = 95m, Low = 15m,
            Open = c.Close > c.Open ? 40m : c.Close < c.Open ? 60m : 50m,
            Close = c.Close > c.Open ? 60m : c.Close < c.Open ? 40m : 50m,
        }).ToArray();
        using var control = ChartTypeSeriesBuilder.Build(Typed(ChartType.OHLCBar), inside, 0, inside.Length, budget);
        var baseline = AiChartImageRenderer.RenderPresentation(RendererRequest(control) with { IncludeVolume = true }, profile, options);
        using var baselinePng = SKBitmap.Decode(baseline.Png);
        Assert.NotNull(baselinePng);
        var volume = Assert.Single(actual.Panels.Where(p => p.Kind == AiChartPanelKind.Volume));
        int different = 0;
        for (int y = (int)volume.TopPx; y < (int)volume.BottomPx; y++)
        for (int x = (int)axes.PricePlotLeftPx; x < (int)axes.PricePlotRightPx; x++)
            different += png.GetPixel(x, y) == baselinePng.GetPixel(x, y) ? 0 : 1;
        Assert.Equal(0, different);
        output.WriteLine($"upper/lower clipping, fully outside 2, near-boundary AA ticks absent and boundary-equal ticks present; adjacent volume diff={different}; unchanged source={raw.Length}.");
        RendererAreaLogIdentity();
    }

    [Fact]
    public void RendererOhlcManualLogClip_PreviousOmittedLinearPngAndClampedHelperAreUnchanged()
    {
        CandleData[] raw = [new(Start, 35m, 90m, 10m, 60m, 10), Bar(Start.AddDays(1), 60m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.OHLCBar), raw, 0, raw.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        var old = AiChartImageRenderer.Render(request, profile);
        var fallback = AiChartImageRenderer.Render(request with { PriceScale = PriceScaleType.Log }, profile);
        Assert.Equal(old.Png, AiChartImageRenderer.RenderPresentation(request, profile, new()).Png);
        Assert.Equal(old.Png, AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear)).Png);
        Assert.Equal(old.Png, fallback.Png);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, fallback.Warnings!);

        var oldTransform = new AiChartPlotTransform(0, 0, 100, 90, 10m, 100m, 2, PriceScaleType.Log);
        Assert.Equal(0d, oldTransform.YPx(120m));
        Assert.Equal(90d, oldTransform.YPx(5m));
        Assert.Equal(100m, oldTransform.ValueAt(-50d));
        Assert.Equal(10m, oldTransform.ValueAt(120d));
        Assert.True(oldTransform.UnclampedLogYPx(120m) < 0d);
        Assert.True(oldTransform.UnclampedLogYPx(5m) > 90d);

        var manual = AiChartImageRenderer.RenderPresentation(request, profile,
            new(PriceScaleType.Log, ManualBounds: new(1m, 200m)));
        Assert.InRange(manual.Bars[0].HighYPx, manual.Axes.PricePlotTopPx, manual.Axes.PricePlotBottomPx);
        Assert.InRange(manual.Bars[0].LowYPx, manual.Axes.PricePlotTopPx, manual.Axes.PricePlotBottomPx);
        output.WriteLine($"Omitted/legacy warning/explicit Linear PNG exact ({old.Png.Length} B); old forward and inverse still clamp, new forward doesn't.");
    }

    [Theory]
    [InlineData("open")]
    [InlineData("high")]
    [InlineData("low")]
    [InlineData("close")]
    [InlineData("min")]
    [InlineData("max")]
    public void RendererOhlcManualLogClip_RejectsNonPositiveConsumedPricesOrManualEnds(string component)
    {
        CandleData c = new(Start, 40m, 140m, 5m, 60m, 13);
        c = component switch
        {
            "open" => c with { Open = 0m },
            "high" => c with { High = -1m },
            "low" => c with { Low = 0m },
            "close" => c with { Close = -1m },
            _ => c,
        };
        decimal min = component == "min" ? 0m : 10m;
        decimal max = component == "max" ? -1m : 100m;
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        CandleData[] raw = [c, Bar(Start.AddDays(1), 40m)];
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.OHLCBar), raw, 0, raw.Length, budget);
        using var profile = RendererProfile();
        var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderPresentation(
            RendererRequest(typed), profile, new(PriceScaleType.Log, ManualBounds: new(min, max))));
        Assert.Equal(ChartPresentationContract.NonPositiveLogPriceCode, error.ErrorCode);
        Assert.Equal(raw, typed.Candles);
        output.WriteLine($"Manual Log non-positive {component}: {error.ErrorCode}.");
    }

    [Fact]
    public void RendererOhlcManualLogClip_RejectsNarrowUnresolvableRangeAndDoesNotPublishOnCancellation()
    {
        CandleData[] raw = [new(Start, 90m, 120m, 70m, 110m, 10), Bar(Start.AddDays(1), 100m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.OHLCBar), raw, 0, raw.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        var fault = Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderPresentation(
            request, profile, new(PriceScaleType.Log, ManualBounds: new(100m, 100.0000001m))));
        Assert.Contains("too narrow for unclamped projection", fault.Message);
        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderPresentation(
            request, profile, new(PriceScaleType.Log, ManualBounds: new(100m, 100m))));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var error = Assert.ThrowsAny<OperationCanceledException>(() => AiChartImageRenderer.RenderPresentation(
            request, profile, new ChartPresentationOptions(PriceScaleType.Log, ManualBounds: new(10m, 100m)), cancelled.Token));
        Assert.Equal(cancelled.Token, error.CancellationToken);
        Assert.Equal(raw, typed.Candles);
        output.WriteLine($"Unresolved positive narrow projection refuses separately from price-domain rejection; cancellation retains token; {fault.Message}");
    }

    private static bool HasOhlcInk(SKBitmap png, SKColor background, int x, double y)
    {
        int centre = (int)Math.Floor(y);
        for (int dy = -1; dy <= 1; dy++)
            if (x >= 0 && x < png.Width && centre + dy >= 0 && centre + dy < png.Height
                && png.GetPixel(x, centre + dy) != background)
                return true;
        return false;
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Log)]
    [InlineData(PriceScaleType.Inverted)]
    public void RendererCandle_PaintsExistingBodyAndWicksAtIndependentlyProjectedPrices(PriceScaleType scale)
    {
        const decimal min = 1m, max = 200m;
        CandleData[] prices =
        [
            new(Start, 25m, 90m, 10m, 60m, 10),
            new(Start.AddDays(1), 80m, 100m, 20m, 40m, 15),
            new(Start.AddDays(2), 55m, 95m, 25m, 55m, 8),
        ];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Candlestick), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var result = AiChartImageRenderer.RenderPresentation(RendererRequest(typed), profile,
            new(scale, ManualBounds: new(min, max)));
        var axes = result.Axes;
        Assert.Equal(min, axes.PriceMin);
        Assert.Equal(max, axes.PriceMax);
        Assert.Equal(ChartRenderAxisKind.Time, result.TypedSeries!.AxisKind);
        Assert.Equal(prices, typed.Candles);
        Assert.Equal(prices.Select(p => p.Timestamp), result.Bars.Select(b => b.Date));
        double h = axes.PricePlotBottomPx - axes.PricePlotTopPx;
        double w = axes.PricePlotRightPx - axes.PricePlotLeftPx;
        var projection = new AiChartPlotTransform((int)axes.PricePlotLeftPx, (int)axes.PricePlotTopPx, (int)w, (int)h, min, max, prices.Length, scale);
        double Expected(decimal price)
        {
            double fraction = scale == PriceScaleType.Log
                ? Math.Log10((double)price) / Math.Log10((double)max)
                : (double)((price - min) / (max - min));
            return Math.Round(axes.PricePlotTopPx + h * (scale == PriceScaleType.Inverted ? fraction : 1d - fraction),
                2, MidpointRounding.AwayFromZero);
        }
        AiChartImageResult? linearPair = scale == PriceScaleType.Inverted
            ? AiChartImageRenderer.RenderPresentation(RendererRequest(typed), profile,
                new(PriceScaleType.Linear, ManualBounds: new(min, max)))
            : null;
        using var png = SKBitmap.Decode(result.Png);
        Assert.NotNull(png);
        SKColor bg = profile.Palette.Background.ToSKColor();
        SKColor[] colors = [profile.Palette.Up.ToSKColor(), profile.Palette.Down.ToSKColor(), profile.Palette.Doji.ToSKColor()];
        int side = AiChartImageRenderer.BodyWidthPx(projection.RawBodyWidthPx) / 4;
        Assert.True(side > 3);
        for (int i = 0; i < prices.Length; i++)
        {
            CandleData c = prices[i];
            var b = result.Bars[i];
            decimal[] vals = [c.Open, c.High, c.Low, c.Close];
            double[] expected = vals.Select(Expected).ToArray();
            double[] actual = [b.OpenYPx, b.HighYPx, b.LowYPx, b.CloseYPx];
            for (int j = 0; j < vals.Length; j++)
            {
                Assert.InRange(Math.Abs(expected[j] - actual[j]), 0d, .01d);
                Assert.InRange(Math.Abs(projection.ValueAt(projection.YPx(vals[j])) - vals[j]), 0m, .00000001m);
            }
            if (linearPair is not null)
            {
                var pair = linearPair.Bars[i];
                double sum = axes.PricePlotTopPx + axes.PricePlotBottomPx;
                double[] linear = [pair.OpenYPx, pair.HighYPx, pair.LowYPx, pair.CloseYPx];
                for (int j = 0; j < linear.Length; j++)
                    Assert.InRange(Math.Abs(linear[j] + actual[j] - sum), 0d, .01d);
                Assert.Equal(pair.XPx, b.XPx);
                Assert.Equal(pair.Date, b.Date);
                Assert.True(b.HighYPx > b.LowYPx);
            }
            Assert.InRange(Math.Abs(axes.PricePlotLeftPx + (i + .5d) * w / prices.Length - b.XPx), 0d, .01d);
            Assert.Equal(b.CloseYPx, result.TypedSeries.Sources[i].YPx);
            int x = (int)Math.Floor(b.XPx);
            int body = (int)Math.Floor((expected[0] + expected[3]) / 2d);
            int upper = (int)Math.Floor((Math.Min(expected[1], expected[2]) + Math.Min(expected[0], expected[3])) / 2d);
            int lower = (int)Math.Floor((Math.Max(expected[1], expected[2]) + Math.Max(expected[0], expected[3])) / 2d);
            Assert.Equal(colors[i], png.GetPixel(x + side, body));
            Assert.Equal(colors[i], png.GetPixel(x, upper));
            Assert.Equal(colors[i], png.GetPixel(x, lower));
            Assert.Equal(bg, png.GetPixel(x + side, upper));
            Assert.Equal(bg, png.GetPixel(x + side, lower));
            output.WriteLine($"Candlestick {scale} bar={i}; expected Y=({string.Join(",", expected)}); actual Y=({string.Join(",", actual)}); X={b.XPx:R}; colored body/up and down wicks actual PNG PASS");
        }
        RendererAreaLogIdentity();
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Inverted)]
    public void RendererCandle_ClipsTheExistingWickAtBothManualEdgesWithoutTouchingVolume(PriceScaleType scale)
    {
        CandleData[] prices =
        [
            new(Start, 35m, 90m, 10m, 60m, 10),
            new(Start.AddDays(1), 90m, 110m, 85m, 98m, 15),
        ];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Candlestick), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed) with { IncludeVolume = true };
        var result = AiChartImageRenderer.RenderPresentation(request, profile, new(scale, ManualBounds: new(20m, 70m)));
        var axes = result.Axes;
        Assert.Equal(20m, axes.PriceMin);
        Assert.Equal(70m, axes.PriceMax);
        Assert.Equal(prices, typed.Candles);
        var bar = result.Bars[0];
        Assert.True(Math.Min(bar.HighYPx, bar.LowYPx) < axes.PricePlotTopPx);
        Assert.True(Math.Max(bar.HighYPx, bar.LowYPx) > axes.PricePlotBottomPx);
        using var png = SKBitmap.Decode(result.Png);
        Assert.NotNull(png);
        int x = (int)Math.Floor(bar.XPx);
        var bg = profile.Palette.Background.ToSKColor();
        var up = profile.Palette.Up.ToSKColor();
        Assert.Equal(up, png.GetPixel(x, (int)axes.PricePlotTopPx + 2));
        Assert.Equal(up, png.GetPixel(x, (int)axes.PricePlotBottomPx - 2));
        Assert.Equal(bg, png.GetPixel(x, (int)axes.PricePlotTopPx - 2));
        Assert.Equal(bg, png.GetPixel(x, (int)axes.PricePlotBottomPx + 2));
        int outsideX = (int)Math.Floor(result.Bars[1].XPx);
        for (int y = (int)axes.PricePlotTopPx; y < axes.PricePlotBottomPx; y++)
            Assert.Equal(bg, png.GetPixel(outsideX, y));
        if (scale == PriceScaleType.Inverted)
        {
            var linear = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear, ManualBounds: new(20m, 70m)));
            using var linearPng = SKBitmap.Decode(linear.Png);
            Assert.NotNull(linearPng);
            var volume = Assert.Single(result.Panels.Where(q => q.Kind == AiChartPanelKind.Volume));
            Assert.Equal(volume, Assert.Single(linear.Panels.Where(q => q.Kind == AiChartPanelKind.Volume)));
            int delta = 0;
            for (int y = (int)volume.TopPx; y < volume.BottomPx; y++)
            for (int col = 0; col < png.Width; col++)
                if (png.GetPixel(col, y) != linearPng.GetPixel(col, y)) delta++;
            Assert.Equal(0, delta);
            output.WriteLine($"Candlestick Inverted: wick clipped at [{axes.PricePlotTopPx},{axes.PricePlotBottomPx}), fully excluded candle has no pixels, neighboring volume delta={delta}");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RendererCandle_LogRejectsNonPositiveWickEvenWhenItsBodyIsPositive(int low)
    {
        CandleData[] prices = [new(Start, 35m, 90m, low, 60m, 10), Bar(Start.AddDays(1), 60m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Candlestick), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderPresentation(
            RendererRequest(typed), profile, new(PriceScaleType.Log, ManualBounds: new(1m, 200m))));
        Assert.Equal(ChartPresentationContract.NonPositiveLogPriceCode, error.ErrorCode);
        Assert.Contains("position 2", error.Message);
        Assert.Equal(prices, typed.Candles);
    }

    [Fact]
    public void RendererCandle_UnconnectedLogClipNeverFallsBackAndLegacyIsStable()
    {
        CandleData[] prices = [new(Start, 35m, 90m, 10m, 60m, 10), Bar(Start.AddDays(1), 60m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Candlestick), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        foreach (var bounds in new[] { new ChartPresentationBounds(20m, 200m), new ChartPresentationBounds(1m, 80m) })
            Assert.Contains("Clipping", Assert.Throws<NotSupportedException>(() => AiChartImageRenderer.RenderPresentation(
                request, profile, new(PriceScaleType.Log, ManualBounds: bounds))).Message);
        var legacy = AiChartImageRenderer.Render(request, profile);
        var fallback = AiChartImageRenderer.Render(request with { PriceScale = PriceScaleType.Log }, profile);
        Assert.Equal(legacy.Png, AiChartImageRenderer.RenderPresentation(request, profile, new()).Png);
        Assert.Equal(legacy.Png, AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear)).Png);
        Assert.Equal(legacy.Png, fallback.Png);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, fallback.Warnings!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RendererRawPercent_UsesActuallyDrawnCloseForGuiLabelsAndPreservesRawGeometry(bool manual)
    {
        DateTime start = new(2024, 10, 2, 14, 30, 0, DateTimeKind.Utc);
        CandleData[] allBars =
        [
            Bar(start, 321m), Bar(start.AddDays(1), 100m), Bar(start.AddDays(2), 110m),
            Bar(start.AddDays(3), 90m), Bar(start.AddDays(4), 125m),
        ];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), allBars, 1, 4, budget);
        using var normalProfile = RendererProfile();
        var recorded = new RecordingRendererText(normalProfile.TextPolicy);
        using var percentProfile = new ChartRenderProfile(ChartRenderProfile.UserSettingsStyleName, normalProfile.Palette,
            normalProfile.SeriesAssigner, recorded, normalProfile.HeaderRenderer);
        var request = RendererRequest(typed) with { Candles = allBars };
        ChartPresentationBounds? bounds = manual ? new(80m, 130m) : null;
        var options = new ChartPresentationOptions(PriceScaleType.Percent, ManualBounds: bounds);
        var (image, reference) = AiChartImageRenderer.RenderRawPercentLine(request, percentProfile, options);
        var linear = AiChartImageRenderer.RenderPresentation(request, normalProfile, new(PriceScaleType.Linear, ManualBounds: bounds));
        Assert.Equal(100m, reference.Price);
        Assert.Equal(allBars[1].Timestamp, reference.Date);
        Assert.Equal(DateTimeKind.Utc, reference.Date.Kind);
        Assert.Equal(ChartPresentationBaseSource.FirstDrawnClose, reference.Source);
        Assert.Equal(1, image.TypedSeries!.Sources[0].SourceIndex);
        Assert.Null(image.NormalizationBaseClose);
        Assert.Equal(linear.Bars, image.Bars);
        Assert.Equal(linear.Axes, image.Axes);
        Assert.Equal(linear.Panels, image.Panels);
        if (manual)
        {
            Assert.Equal(80m, image.Axes.PriceMin);
            Assert.Equal(130m, image.Axes.PriceMax);
        }

        var arithmetic = ChartPresentationContract.Resolve(Typed(ChartType.Line), options).WithPositiveRawPercentReference(allBars[1]);
        Assert.Equal(-10m, arithmetic.RawPercentAt(90m));
        Assert.Equal(0m, arithmetic.RawPercentAt(100m));
        Assert.Equal(10m, arithmetic.RawPercentAt(110m));
        Assert.Equal(ChartPresentationUnit.RawPrice, arithmetic.GeometryUnit);
        Assert.Equal(ChartPresentationUnit.Percent, arithmetic.AxisUnit);
        double top = image.Axes.PricePlotTopPx, height = image.Axes.PricePlotBottomPx - top;
        var axes = image.Axes;
        Assert.Equal(AiChartImageStyle.PriceTickFractions.Count, recorded.Drawn.Count);
        foreach ((string label, float baselineY) in recorded.Drawn)
        {
            double row = Math.Round(baselineY - AiChartImageStyle.FontSizePx * AiChartImageStyle.TextCentreRatio
                - AiChartImageStyle.PixelCentreOffsetPx);
            decimal rawAtTick = axes.PriceMax - (axes.PriceMax - axes.PriceMin)
                * (decimal)((row + AiChartImageStyle.PixelCentreOffsetPx - top) / height);
            decimal expectedPercent = (rawAtTick - 100m) / 100m * 100m;
            string expected = expectedPercent.ToString("+0.00;-0.00;0.00", System.Globalization.CultureInfo.InvariantCulture) + "%";
            Assert.Equal(expected, label);
            output.WriteLine($"rawPercent manual={manual}; reference={reference.Price}@{reference.Date:o}; row={row:R}; expected={expected}; actual={label}");
        }
        using var normalizedRaster = SKBitmap.Decode(image.Png);
        using var originalRaster = SKBitmap.Decode(linear.Png);
        Assert.NotNull(normalizedRaster);
        Assert.NotNull(originalRaster);
        int plotDelta = 0, labelDelta = 0;
        for (int y = 0; y < normalizedRaster.Height; y++)
        for (int x = 0; x < normalizedRaster.Width; x++)
        {
            if (normalizedRaster.GetPixel(x, y) == originalRaster.GetPixel(x, y)) continue;
            if (x < axes.PricePlotRightPx) plotDelta++;
            else labelDelta++;
        }
        Assert.Equal(0, plotDelta);
        Assert.True(labelDelta > 0);
        var legacy = AiChartImageRenderer.Render(request, normalProfile);
        var oldPercent = AiChartImageRenderer.Render(request with { PriceScale = PriceScaleType.Percent }, normalProfile);
        Assert.Equal(legacy.Png, oldPercent.Png);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, oldPercent.Warnings!);
        output.WriteLine($"rawPercent [90,100,110] => [-10,0,10]; plot pixel delta={plotDelta}; label pixel delta={labelDelta}; old route PNG byte equal");
        RendererAreaLogIdentity();
    }

    [Theory]
    [InlineData(ChartNormalizationMode.Index100)]
    [InlineData(ChartNormalizationMode.PercentChange)]
    public void RendererRawPercent_DoesNotCombineWithEitherNormalization(ChartNormalizationMode normalization)
    {
        CandleData[] prices = [Bar(Start, 100m), Bar(Start.AddDays(1), 110m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        Assert.Contains("cannot be combined", Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderRawPercentLine(
            RendererRequest(typed), profile, new(PriceScaleType.Percent, normalization))).Message);
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Log)]
    [InlineData(PriceScaleType.Inverted)]
    public void RendererInvisible_MaintainsRawAxisAndAllCoordinatesWithoutPrimaryInk(PriceScaleType scale)
    {
        const decimal min = 1m, max = 200m;
        CandleData[] prices =
        [
            new(Start, 25m, 90m, 10m, 60m, 10),
            new(Start.AddDays(1), 80m, 100m, 20m, 40m, 15),
        ];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Invisible), prices, 0, prices.Length, budget);
        using var candleControl = ChartTypeSeriesBuilder.Build(Typed(ChartType.Candlestick), prices, 0, prices.Length, budget);
        using var profileBaseline = RendererProfile();
        var labels = new RecordingRendererText(profileBaseline.TextPolicy);
        using var profile = new ChartRenderProfile(ChartRenderProfile.UserSettingsStyleName, profileBaseline.Palette,
            profileBaseline.SeriesAssigner, labels, profileBaseline.HeaderRenderer);
        var request = RendererRequest(typed);
        var result = AiChartImageRenderer.RenderPresentation(request, profile, new(scale, ManualBounds: new(min, max)));
        var axes = result.Axes;
        Assert.Equal(min, axes.PriceMin);
        Assert.Equal(max, axes.PriceMax);
        Assert.Equal(ChartRenderAxisKind.Time, result.TypedSeries!.AxisKind);
        Assert.Equal(prices, typed.Candles);
        Assert.Equal(prices.Select(p => p.Timestamp), result.Bars.Select(p => p.Date));
        double h = axes.PricePlotBottomPx - axes.PricePlotTopPx;
        double w = axes.PricePlotRightPx - axes.PricePlotLeftPx;
        double ExpectedY(decimal price)
        {
            var ratio = scale == PriceScaleType.Log
                ? Math.Log10((double)price) / Math.Log10((double)max)
                : (double)((price - min) / (max - min));
            return Math.Round(axes.PricePlotTopPx + h * (scale == PriceScaleType.Inverted ? ratio : 1d - ratio),
                2, MidpointRounding.AwayFromZero);
        }
        var projection = new AiChartPlotTransform((int)axes.PricePlotLeftPx, (int)axes.PricePlotTopPx,
            (int)w, (int)h, min, max, prices.Length, scale);
        Assert.Equal(AiChartImageStyle.PriceTickFractions.Count, labels.Drawn.Count);
        foreach (var (label, baselineY) in labels.Drawn)
        {
            double row = Math.Round(baselineY - AiChartImageStyle.FontSizePx * AiChartImageStyle.TextCentreRatio
                - AiChartImageStyle.PixelCentreOffsetPx);
            double fraction = (row + AiChartImageStyle.PixelCentreOffsetPx - axes.PricePlotTopPx) / h;
            decimal expected = scale switch
            {
                PriceScaleType.Log => (decimal)Math.Pow(10d, Math.Log10((double)max) * (1d - fraction)),
                PriceScaleType.Inverted => min + (max - min) * (decimal)fraction,
                _ => min + (max - min) * (decimal)(1d - fraction),
            };
            Assert.Equal(AiChartImageRenderer.FormatPrice(expected), label);
        }

        for (int i = 0; i < prices.Length; i++)
        {
            CandleData c = prices[i];
            var bar = result.Bars[i];
            decimal[] raw = [c.Open, c.High, c.Low, c.Close];
            double[] actual = [bar.OpenYPx, bar.HighYPx, bar.LowYPx, bar.CloseYPx];
            double[] expected = raw.Select(ExpectedY).ToArray();
            Assert.Equal(i, result.TypedSeries.Sources[i].SourceIndex);
            Assert.Equal(bar.CloseYPx, result.TypedSeries.Sources[i].YPx);
            Assert.InRange(Math.Abs(axes.PricePlotLeftPx + (i + .5d) * w / prices.Length - bar.XPx), 0d, .01d);
            for (int j = 0; j < raw.Length; j++)
            {
                Assert.InRange(Math.Abs(expected[j] - actual[j]), 0d, .01d);
                Assert.InRange(Math.Abs(projection.ValueAt(projection.YPx(raw[j])) - raw[j]), 0m, .00000001m);
            }
            output.WriteLine($"Invisible {scale} index={i}; expected Y=({string.Join(",", expected)}); actual Y=({string.Join(",", actual)}); X={bar.XPx:R}");
        }
        using var invisible = SKBitmap.Decode(result.Png);
        var visible = AiChartImageRenderer.RenderPresentation(RendererRequest(candleControl), profileBaseline,
            new(PriceScaleType.Linear, ManualBounds: new(min, max)));
        using var visibleRaster = SKBitmap.Decode(visible.Png);
        Assert.NotNull(invisible);
        Assert.NotNull(visibleRaster);
        SKColor bg = profileBaseline.Palette.Background.ToSKColor();
        int invisibleInk = 0, controlInk = 0;
        for (int y = (int)axes.PricePlotTopPx; y < axes.PricePlotBottomPx; y++)
        for (int x = (int)axes.PricePlotLeftPx; x < axes.PricePlotRightPx; x++)
        {
            if (invisible.GetPixel(x, y) != bg) invisibleInk++;
            if (visibleRaster.GetPixel(x, y) != bg) controlInk++;
        }
        Assert.Equal(0, invisibleInk);
        Assert.True(controlInk > 0);
        output.WriteLine($"Invisible {scale}: price panel colored pixels={invisibleInk}; visible control pixels={controlInk}; raw axis labels verified.");
        RendererAreaLogIdentity();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RendererInvisible_RefusesNonPositiveLogOhlcEvenWithoutPrimaryInk(int low)
    {
        CandleData[] prices = [new(Start, 35m, 90m, low, 60m, 10), Bar(Start.AddDays(1), 50m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Invisible), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderPresentation(
            RendererRequest(typed), profile, new(PriceScaleType.Log, ManualBounds: new(1m, 200m))));
        Assert.Equal(ChartPresentationContract.NonPositiveLogPriceCode, error.ErrorCode);
        Assert.Contains("position 2", error.Message);
        Assert.Equal(prices, typed.Candles);
    }

    [Fact]
    public void RendererInvisible_LogDoesNotClampOutOfBoundsMetadataAndLegacyRouteStaysUnchanged()
    {
        CandleData[] prices = [new(Start, 35m, 90m, 10m, 60m, 10), Bar(Start.AddDays(1), 60m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Invisible), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        foreach (var bounds in new[] { new ChartPresentationBounds(20m, 200m), new ChartPresentationBounds(1m, 80m) })
            Assert.Throws<NotSupportedException>(() => AiChartImageRenderer.RenderPresentation(
                request, profile, new(PriceScaleType.Log, ManualBounds: bounds)));
        var legacy = AiChartImageRenderer.Render(request, profile);
        var fallback = AiChartImageRenderer.Render(request with { PriceScale = PriceScaleType.Log }, profile);
        Assert.Equal(legacy.Png, AiChartImageRenderer.RenderPresentation(request, profile, new()).Png);
        Assert.Equal(legacy.Png, AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear)).Png);
        Assert.Equal(legacy.Png, fallback.Png);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, fallback.Warnings!);
    }

    [Fact]
    public void RendererCandle_FrozenCompatibilityProfilesEmitIdenticalInputFingerprints()
    {
        CandleData[] prices =
        [
            new(Start, 25m, 90m, 10m, 60m, 10),
            new(Start.AddDays(1), 80m, 100m, 20m, 40m, 15),
            new(Start.AddDays(2), 55m, 95m, 25m, 55m, 8),
        ];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var candle = ChartTypeSeriesBuilder.Build(Typed(ChartType.Candlestick), prices, 0, prices.Length, budget);
        using var ha = ChartTypeSeriesBuilder.Build(Typed(ChartType.HeikinAshi), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(candle) with { IncludeVolume = true };
        var haRequest = RendererRequest(ha) with { IncludeVolume = true };
        var baseline = AiChartImageRenderer.Render(request, profile);
        var omitted = AiChartImageRenderer.RenderPresentation(request, profile, new());
        var fallback = AiChartImageRenderer.Render(request with { PriceScale = PriceScaleType.Inverted }, profile);
        var explicitLinear = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear));
        var explicitLog = AiChartImageRenderer.RenderPresentation(request, profile,
            new(PriceScaleType.Log, ManualBounds: new(1m, 200m)));
        var legacyHa = AiChartImageRenderer.Render(haRequest, profile);
        var haFallback = AiChartImageRenderer.Render(haRequest with { PriceScale = PriceScaleType.Inverted }, profile);
        var recognition = AiChartImageRenderer.Render(new AiChartImageRequest(prices, 940, 540, AiChartBackground.White, false));
        Assert.Equal(baseline.Png, omitted.Png);
        Assert.Equal(baseline.Png, fallback.Png);
        Assert.Equal(baseline.Png, explicitLinear.Png);
        Assert.Equal(legacyHa.Png, haFallback.Png);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, fallback.Warnings!);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, haFallback.Warnings!);
        Assert.Throws<NotSupportedException>(() => AiChartImageRenderer.RenderPresentation(
            haRequest, profile, new(PriceScaleType.Inverted)));
        foreach (var (mode, image) in new[]
        {
            ("Candlestick-legacy", baseline), ("Candlestick-Linear", explicitLinear),
            ("Candlestick-Log", explicitLog), ("HeikinAshi-legacy", legacyHa), ("AiRecognitionV1", recognition),
        })
            output.WriteLine($"CANDLE COMPAT {mode} bytes={image.Png.Length} SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image.Png))}");
        RendererAreaLogIdentity();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RendererRawPercent_NonPositiveFirstVisibleCloseDoesNotChooseLaterPositiveClose(int invalid)
    {
        CandleData[] prices = [Bar(Start, 321m), Bar(Start.AddDays(1), invalid), Bar(Start.AddDays(2), 100m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 1, 2, budget);
        using var inherited = RendererProfile();
        var labels = new RecordingRendererText(inherited.TextPolicy);
        using var profile = new ChartRenderProfile(ChartRenderProfile.UserSettingsStyleName, inherited.Palette,
            inherited.SeriesAssigner, labels, inherited.HeaderRenderer);
        var request = RendererRequest(typed) with { Candles = prices };
        var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderRawPercentLine(
            request, profile, new(PriceScaleType.Percent)));
        Assert.Equal(AiChartRenderException.InvalidBaseValueCode, error.ErrorCode);
        Assert.Contains("first displayed close", error.Message);
        Assert.Empty(labels.Drawn);
        Assert.Equal(new decimal[] { invalid, 100m }, typed.Candles.Select(c => c.Close));
        output.WriteLine($"Raw Percent displayed origin {invalid} rejected; hidden 321 and next 100 unused; reason={error.ErrorCode}");
    }

    [Theory]
    [InlineData("subtract")]
    [InlineData("divide")]
    [InlineData("multiply")]
    public void RendererRawPercent_RejectsEachDecimalOverflowStageBeforeDrawingLabels(string step)
    {
        decimal basis, min, max;
        switch (step)
        {
            case "subtract":
                basis = decimal.MaxValue / 2m;
                min = decimal.MinValue * .75m;
                max = decimal.MinValue * .70m;
                Assert.Throws<OverflowException>(() => { _ = min - basis; });
                break;
            case "divide":
                basis = 0.0000000000000000000000000001m;
                min = 100m;
                max = 200m;
                decimal difference = min - basis;
                Assert.Throws<OverflowException>(() => { _ = difference / basis; });
                break;
            default:
                Assert.Equal("multiply", step);
                basis = 1m;
                min = 1_000_000_000_000_000_000_000_000_000m;
                max = min * 2m;
                decimal quotient = (min - basis) / basis;
                Assert.Throws<OverflowException>(() => { _ = quotient * 100m; });
                break;
        }
        CandleData[] prices = [Bar(Start, basis), Bar(Start.AddDays(1), basis)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.Line), prices, 0, prices.Length, budget);
        using var inherited = RendererProfile();
        var labels = new RecordingRendererText(inherited.TextPolicy);
        using var profile = new ChartRenderProfile(ChartRenderProfile.UserSettingsStyleName, inherited.Palette,
            inherited.SeriesAssigner, labels, inherited.HeaderRenderer);
        var options = new ChartPresentationOptions(PriceScaleType.Percent, ManualBounds: new(min, max));
        var arithmetic = ChartPresentationContract.Resolve(Typed(ChartType.Line), options)
            .WithPositiveRawPercentReference(prices[0]);
        Assert.Equal(AiChartRenderException.InvalidBaseValueCode,
            Assert.Throws<AiChartRenderException>(() => arithmetic.RawPercentAt(min)).ErrorCode);
        var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderRawPercentLine(
            RendererRequest(typed), profile, options));
        Assert.Equal(AiChartRenderException.InvalidBaseValueCode, error.ErrorCode);
        Assert.Empty(labels.Drawn);
        Assert.Equal(new decimal[] { basis, basis }, typed.Candles.Select(c => c.Close));
        output.WriteLine($"Raw Percent overflow={step}; reference={basis}; raw range=[{min},{max}]; reason={error.ErrorCode}; labels=0");
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Log)]
    public void RendererHeikinAshi_UsesConvertedVisibleOhlcAndExistingCandles(PriceScaleType scale)
    {
        // Raw second bar is a down bar and the third is a doji. After the earlier
        // seed (42.5, 46.25), their HA opens are 44.375 and 52.1875 and both rise.
        CandleData[] prices = HeikinAshiCompatibilityBars();
        CandleData[] source = [.. prices, Bar(Start.AddDays(3), -1000m)];
        CandleData[] expected =
        [
            new(Start.AddDays(1), 44.375m, 100m, 20m, 60m, 15),
            new(Start.AddDays(2), 52.1875m, 95m, 25m, 57.5m, 8),
        ];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.HeikinAshi), source, 1, 2, budget);
        using var prefix = ChartTypeSeriesBuilder.Build(Typed(ChartType.HeikinAshi), prices, 1, 2, budget);
        Assert.Equal(expected, typed.Candles);
        Assert.Equal(expected, prefix.Candles);
        Assert.Equal(expected.Select(c => c.Timestamp), typed.Metadata.Sources.Select(c => c.SourceDate));

        using var profile = RendererProfile();
        var request = RendererRequest(typed) with { Candles = source };
        const decimal min = 1m;
        const decimal max = 200m;
        var result = AiChartImageRenderer.RenderPresentation(request, profile, new(scale, ManualBounds: new(min, max)));
        var causal = AiChartImageRenderer.RenderPresentation(RendererRequest(prefix), profile, new(scale, ManualBounds: new(min, max)));
        Assert.Equal(result.Png, causal.Png);
        Assert.Equal(min, result.Axes.PriceMin);
        Assert.Equal(max, result.Axes.PriceMax);
        Assert.Equal(expected.Length, result.Bars.Count);
        double top = result.Axes.PricePlotTopPx;
        double bottom = result.Axes.PricePlotBottomPx;
        double left = result.Axes.PricePlotLeftPx;
        double width = result.Axes.PricePlotRightPx - left;
        double height = bottom - top;
        using var png = SKBitmap.Decode(result.Png);
        Assert.NotNull(png);
        SKColor up = profile.Palette.Up.ToSKColor();
        for (int i = 0; i < expected.Length; i++)
        {
            CandleData c = expected[i];
            var bar = result.Bars[i];
            decimal[] ohlc = [c.Open, c.High, c.Low, c.Close];
            double[] expectedY = ohlc.Select(value => bottom - height * (scale == PriceScaleType.Log
                ? Math.Log10((double)value) / Math.Log10((double)max)
                : (double)((value - min) / (max - min)))).ToArray();
            double[] actualY = [bar.OpenYPx, bar.HighYPx, bar.LowYPx, bar.CloseYPx];
            for (int j = 0; j < expectedY.Length; j++)
                Assert.InRange(Math.Abs(actualY[j] - expectedY[j]), 0d, .01d);
            Assert.InRange(Math.Abs(bar.XPx - (left + width * (i + .5d) / expected.Length)), 0d, .01d);
            Assert.Equal(c.Timestamp, bar.Date);
            Assert.Equal(c.Timestamp, result.TypedSeries!.Sources[i].SourceDate);
            int x = (int)Math.Floor(bar.XPx);
            int body = (int)Math.Floor((expectedY[0] + expectedY[3]) / 2d);
            int upper = (int)Math.Floor((expectedY[1] + expectedY[3]) / 2d);
            int lower = (int)Math.Floor((expectedY[2] + expectedY[0]) / 2d);
            Assert.Equal(up, png.GetPixel(x + 3, body));
            Assert.Equal(up, png.GetPixel(x, upper));
            Assert.Equal(up, png.GetPixel(x, lower));
            output.WriteLine($"Heikin-Ashi {scale} bar={i} {c.Timestamp:O}: OHLC {string.Join(",", ohlc)}; expected Y={string.Join(",", expectedY)}; actual Y={string.Join(",", actualY)}; PNG body/upper/lower up color.");
        }

        if (scale == PriceScaleType.Log)
        {
            var auto = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Log));
            double padFactor = Math.Pow(100d / 20d, 10d / (auto.Axes.PricePlotBottomPx - auto.Axes.PricePlotTopPx));
            Assert.InRange(Math.Abs((double)auto.Axes.PriceMin - 20d / padFactor), 0d, 1e-10);
            Assert.InRange(Math.Abs((double)auto.Axes.PriceMax - 100d * padFactor), 0d, 1e-10);
        }

        RendererAreaLogIdentity();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void RendererHeikinAshi_LogRefusesNonPositiveConsumedOpenWithPositiveRawAndHaCloses(int seed)
    {
        CandleData[] prices = [Bar(Start, seed), Bar(Start.AddDays(1), 100m), Bar(Start.AddDays(2), 110m)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.HeikinAshi), prices, 1, 2, budget);
        Assert.All(prices.Skip(1), c => Assert.True(c.Low > 0m));
        Assert.All(typed.Candles, c => Assert.True(c.Close > 0m));
        Assert.Equal((decimal)seed, typed.Candles[0].Open);
        Assert.Equal((decimal)seed, typed.Candles[0].Low);
        using var profile = RendererProfile();
        var request = RendererRequest(typed);
        var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderPresentation(
            request, profile, new(PriceScaleType.Log, ManualBounds: new(1m, 1_000m))));
        Assert.Equal(ChartPresentationContract.NonPositiveLogPriceCode, error.ErrorCode);
        Assert.Contains("position 0", error.Message);
        output.WriteLine($"Visible raw and HA closes positive; translated open/low={seed}; {error.ErrorCode}.");
    }

    [Theory]
    [InlineData(45, 200)]
    [InlineData(1, 90)]
    public void RendererHeikinAshi_LogRejectsOutOfRangeTransformedWicksEvenIfClosesFit(int low, int high)
    {
        CandleData[] prices = HeikinAshiCompatibilityBars();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.HeikinAshi), prices, 1, 2, budget);
        Assert.All(typed.Candles, c => Assert.InRange(c.Close, (decimal)low, (decimal)high));
        Assert.True(typed.Candles[0].Low < low || typed.Candles[0].High > high);
        using var profile = RendererProfile();
        var refusal = Assert.Throws<NotSupportedException>(() => AiChartImageRenderer.RenderPresentation(
            RendererRequest(typed), profile, new(PriceScaleType.Log, ManualBounds: new(low, high))));
        Assert.Contains("Clipping a logarithmic HeikinAshi", refusal.Message);
        output.WriteLine($"All HA closes in [{low},{high}]; out-of-range wick refuses rather than clamps.");
    }

    [Fact]
    public void RendererHeikinAshi_LegacyFingerprintWarningAndExplicitLinearRemainPinned()
    {
        CandleData[] prices = HeikinAshiCompatibilityBars();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Typed(ChartType.HeikinAshi), prices, 0, prices.Length, budget);
        using var profile = RendererProfile();
        var request = RendererRequest(typed) with { IncludeVolume = true };
        var legacy = AiChartImageRenderer.Render(request, profile);
        var legacyLog = AiChartImageRenderer.Render(request with { PriceScale = PriceScaleType.Log }, profile);
        var explicitLinear = AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Linear));
        const string frozen = "E8932ADB998DA4FAAB78500F3B306EFAC17BF9ACF313ED732D718400FCA17AF9";
        Assert.Equal(5399, legacy.Png.Length);
        Assert.Equal(frozen, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(legacy.Png)));
        Assert.Equal(legacy.Png, legacyLog.Png);
        Assert.Equal(legacy.Png, explicitLinear.Png);
        Assert.Contains(AiChartImageRenderer.LogScaleFallbackWarning, legacyLog.Warnings!);
        Assert.Throws<NotSupportedException>(() =>
            AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Inverted)));
        Assert.Throws<NotSupportedException>(() =>
            AiChartImageRenderer.RenderPresentation(request, profile, new(PriceScaleType.Percent)));
        output.WriteLine($"Prior pre-wick HA PNG reference: {frozen}; 5,399 B; legacy Log fallback and explicit Linear exact.");
    }

    private static CandleData[] HeikinAshiCompatibilityBars() =>
    [
        new(Start, 25m, 90m, 10m, 60m, 10),
        new(Start.AddDays(1), 80m, 100m, 20m, 40m, 15),
        new(Start.AddDays(2), 55m, 95m, 25m, 55m, 8),
    ];

    private void RendererAreaLogIdentity()
    {
        var a = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; pid={Environment.ProcessId}; MVID={a.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(a.Location)))}");
    }

    private static ChartRenderProfile RendererProfile()
        => ChartRenderProfile.CreateUserSettings(new ChartAppearanceSnapshot(new GlobalChartSettings(), AppThemeMode.Light,
            ThemeColors.Light, new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);

    private static AiChartImageRequest RendererRequest(ChartTypeSeries typed) =>
        new(typed.Candles, 940, 540, AiChartBackground.White, false,
            LayoutOptions: new(Minimal: new(IncludeTimeAxis: false, IncludeLegend: false, IncludeGrid: false)), TypedSeries: typed);

    private sealed class RecordingRendererText(IChartTextPolicy inner) : IChartTextPolicy
    {
        internal List<(string Label, float BaselineY)> Drawn { get; } = new();
        public string Sanitize(string text) => inner.Sanitize(text);
        public float MeasureText(string text, float fontSizePx, bool bold = false) => inner.MeasureText(text, fontSizePx, bold);
        public void DrawText(SKCanvas canvas, string text, float x, float y, float fontSizePx, SKColor color, bool bold = false)
        {
            Drawn.Add((text, y));
            inner.DrawText(canvas, text, x, y, fontSizePx, color, bold);
        }
        public string TruncateWithEllipsis(string text, float fontSizePx, float maxWidthPx, bool bold = false)
            => inner.TruncateWithEllipsis(text, fontSizePx, maxWidthPx, bold);
        public void Dispose() { }
    }

    private static CandleData Bar(DateTime date, decimal close) => new(date, close, close, close, close, 10);
    private static ResolvedChartRenderSpec Typed(ChartType type) => ChartTypeRenderContract.Resolve(type, null, new GlobalChartSettings());
}
