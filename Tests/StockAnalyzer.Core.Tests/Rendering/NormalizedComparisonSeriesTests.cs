using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Threading;
using SkiaSharp;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class NormalizedComparisonSeriesTests(ITestOutputHelper log)
{
    private static readonly DateOnly Day = new(2026, 1, 5);

    [Theory]
    [InlineData(ChartNormalizationMode.Index100, 100)]
    [InlineData(ChartNormalizationMode.PercentChange, 0)]
    public void CommonAxisUsesEachPastObservedBasisAndKeepsRealGaps(
        ChartNormalizationMode mode, int origin)
    {
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000_000);
        var a = Source("AAA", "USD", ChartType.Candlestick,
            Obs(-1, 100), Obs(1, 112, 110, 115, 105, 37), Obs(3, 120));
        var b = Source("BBB", "JPY", ChartType.OHLCBar,
            Obs(-2, 200), Obs(1, 224, 220, 230, 210, 5), Obs(2, 210));
        // A later-listing primary would be excluded, not substituted; its rows cannot create axis dates.
        var later = Source("NEW", "EUR", ChartType.Line, Obs(0, 9), Obs(4, 10));
        using var result = ComparisonRenderContract.Prepare([later, a, b], Day.AddDays(-1), Day.AddDays(4), budget, mode);

        Assert.Null(result.ErrorCode);
        Assert.Equal(Day.AddDays(-1), result.Anchor);
        Assert.Equal(mode, result.Unit);
        Assert.Equal("NEW", result.PrimarySymbol);
        Assert.Equal(new[] { "NEW", "AAA", "BBB" }, result.Series.Select(x => x.CanonicalSymbol));
        Assert.Equal(new[] { Day.AddDays(-1), Day.AddDays(1), Day.AddDays(2), Day.AddDays(3) }, result.Dates);
        Assert.Equal(ComparisonSeriesOmission.NoObservationAtOrBeforeAnchor, result.Series[0].Omission);
        Assert.Null(result.Series[0].Basis);
        Assert.Null(result.GapCount(0));

        NormalizedComparisonSeries av = result.Series[1], bv = result.Series[2];
        Assert.Equal((Day.AddDays(-1), 100m), (av.Basis!.Value.SessionDate, av.Basis.Value.Close));
        Assert.Equal((Day.AddDays(-2), 200m), (bv.Basis!.Value.SessionDate, bv.Basis.Value.Close));
        Assert.Equal("USD", av.NativeCurrency);
        Assert.Equal("JPY", bv.NativeCurrency);
        Assert.Equal((origin+10m, origin+15m, origin+5m, origin+12m, 37L), Values(av.At(Day.AddDays(1))));
        Assert.Equal((origin+10m, origin+15m, origin+5m, origin+12m, 5L), Values(bv.At(Day.AddDays(1))));
        Assert.Equal(1, result.GapCount(1));
        Assert.Equal(2, result.GapCount(2));
        Assert.Null(av.At(Day.AddDays(2)));
        Assert.Null(bv.At(Day.AddDays(3)));
        Assert.Null(av.At(Day.AddDays(-2)));
        Assert.True(budget.CurrentReservedBytes > 0);
        result.Dispose();
        result.Dispose();
        Assert.Equal(0, budget.CurrentReservedBytes);
        log.WriteLine($"mode={mode}, dtA={av.Basis.Value.SessionDate}, dtB={bv.Basis.Value.SessionDate}; payloadA={Values(av.At(Day.AddDays(1)))} payloadB={Values(bv.At(Day.AddDays(1)))}; decimalDelta=0, gaps=1/2, reservations=0");
    }

    [Fact]
    public void ExplicitSessionDateNotUtcCalendarDateIdentifiesTheBaseAndFutureSuffixLeavesWindowUnchanged()
    {
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000_000);
        DateTime utcTimestamp = Day.AddDays(1).ToDateTime(new TimeOnly(1, 0), DateTimeKind.Utc);
        var original = Source("AAA", "USD", ChartType.Dot,
            new ComparisonObservation(Day, new(utcTimestamp, 3m, 3m, 3m, 3m, 19)),
            Obs(1, 4m));
        // Deliberately impossible future prices/volume must never enter preparation.
        var appended = original with { Observations = original.Observations.Add(Obs(2, 1m, 1m, 0m, 2m, -1)) };
        using var before = ComparisonRenderContract.Prepare([original], null, Day.AddDays(1), budget, ChartNormalizationMode.PercentChange);
        using var after = ComparisonRenderContract.Prepare([appended], null, Day.AddDays(1), budget, ChartNormalizationMode.PercentChange);
        var b = after.Series[0];
        Assert.Equal(Day, after.Anchor);
        Assert.Equal((Day, utcTimestamp), (b.Basis!.Value.SessionDate, b.Basis.Value.Timestamp));
        Assert.Equal(before.Dates, after.Dates.ToArray());
        Assert.Equal(before.Series[0].Basis, b.Basis);
        Assert.Equal(before.Series[0].At(Day.AddDays(1)), b.At(Day.AddDays(1)));
        Assert.Equal(33.333333333333333333333333333m, b.At(Day.AddDays(1))!.Value.Close);
        Assert.Null(b.At(Day.AddDays(2)));
    }

    [Fact]
    public void RefusalReportsActualBaseAndNeverSearchesBackPastInvalidObservationOrForward()
    {
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000_000);
        var zero = Source("ZERO", "USD", ChartType.Area, Obs(-2, 12), Obs(0, 0), Obs(1, 10));
        var negative = Source("NEG", "USD", ChartType.Invisible, Obs(-2, 12), Obs(0, -3), Obs(1, 10));
        var missing = Source("NEW", "USD", ChartType.Line, Obs(1, 10));
        var overflow = Source("MAX", "USD", ChartType.Candlestick, Obs(0, 1), Obs(1, decimal.MaxValue));
        using var result = ComparisonRenderContract.Prepare([zero, negative, missing, overflow], Day, Day.AddDays(1), budget);

        Assert.Equal(ComparisonRenderContract.NoComparableSeriesCode, result.ErrorCode);
        Assert.Empty(result.Dates);
        Assert.Equal("ZERO", result.PrimarySymbol);
        Assert.Equal((ComparisonSeriesOmission.NonPositiveBase, 0m), (result.Series[0].Omission!.Value, result.Series[0].Basis!.Value.Close));
        Assert.Equal((ComparisonSeriesOmission.NonPositiveBase, -3m), (result.Series[1].Omission!.Value, result.Series[1].Basis!.Value.Close));
        Assert.Equal(ComparisonSeriesOmission.NoObservationAtOrBeforeAnchor, result.Series[2].Omission);
        Assert.Null(result.Series[2].Basis);
        Assert.Equal(ComparisonSeriesOmission.NormalizationOverflow, result.Series[3].Omission);
        Assert.Equal(Day, result.Series[3].Basis!.Value.SessionDate);
        Assert.Equal(1m, result.Series[3].Basis!.Value.Close);
        Assert.All(result.Series, item => Assert.Null(item.At(Day.AddDays(1))));
        Assert.True(budget.CurrentReservedBytes > 0);
        result.Dispose();
        Assert.Equal(0, budget.CurrentReservedBytes);

        var good = Source("GOOD", "USD", ChartType.HeikinAshi, Obs(-1, 100), Obs(0, 100));
        using var mixed = ComparisonRenderContract.Prepare([overflow, good], Day, Day.AddDays(1), budget);
        Assert.Null(mixed.ErrorCode);
        Assert.Equal("MAX", mixed.PrimarySymbol);
        Assert.Equal(new[] { Day }, mixed.Dates);
        Assert.Equal(100m, mixed.Series[1].At(Day)!.Value.Close);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuplicateCanonicalInputsRejectBothPositionsRegardlessOfOptions(bool conflicting)
    {
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000_000);
        var first = Source("AAA", "USD", ChartType.Candlestick, Obs(0, 100));
        var second = conflicting
            ? Source("AAA", "USD", ChartType.OHLCBar, Obs(0, 200)) : first;
        var error = Assert.Throws<ArgumentException>(() =>
            ComparisonRenderContract.Prepare([first, Source("BBB", "USD", ChartType.Line, Obs(0, 1)), second], Day, null, budget));
        Assert.Contains("'AAA'", error.Message);
        Assert.Contains("positions 1 and 3", error.Message);
        Assert.Equal(0, budget.CurrentReservedBytes);
    }

    [Fact]
    public void NonTimeAndUnadmittedOrInvalidPreparationNeverPublishPartialResults()
    {
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000_000);
        var first = Source("AAA", "USD", ChartType.Line, Obs(0, 100), Obs(1, 110));
        var other = Source("QQQ", "USD", ChartType.Renko, Obs(0, 100));
        var typeError = Assert.Throws<AiChartRenderException>(() =>
            ComparisonRenderContract.Prepare([first, other], Day, null, budget));
        Assert.Equal(ComparisonRenderContract.IncompatibleAxisCode, typeError.ErrorCode);

        using var denied = new ResourceBudgetCoordinator(explicitCeilingBytes: 1);
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, Assert.Throws<AiChartRenderException>(() =>
            ComparisonRenderContract.Prepare([first], Day, null, denied)).ErrorCode);
        Assert.Equal(0, denied.CurrentReservedBytes);

        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Equal(stop.Token, Assert.Throws<OperationCanceledException>(() =>
            ComparisonRenderContract.Prepare([first], Day, null, budget, cancellationToken: stop.Token)).CancellationToken);
        var invalid = first with { Observations = first.Observations.Add(Obs(2, 1m, 1m, 0m, 2m, -1)) };
        Assert.Throws<ArgumentException>(() => ComparisonRenderContract.Prepare([invalid], Day, null, budget));
        Assert.Equal(0, budget.CurrentReservedBytes);
    }

    [Fact]
    public void LegacyCloseOnlyPerformanceStillUsesItsLegacyForwardBasisAndOtherModesAreUnchanged()
    {
        var series = new Dictionary<string, CandleData?[]>
        {
            ["AAA"] = [Obs(0, 100).Candle, Obs(1, 110).Candle, Obs(2, 115).Candle],
            ["BBB"] = [null, Obs(1, 200).Candle, Obs(2, 220).Candle],
        };
        var data = new ComparisonAlignedData("AAA",
            [Obs(0, 100).Candle.Timestamp, Obs(1, 100).Candle.Timestamp, Obs(2, 100).Candle.Timestamp], series, []);
        Assert.Equal(new decimal?[] { null, 0, 10 }, ComparisonSeriesCalculator.Calculate(data, 0, 3, ComparisonMode.Performance, 2).Series["BBB"].Values);
        Assert.Equal(220m / 115m, ComparisonSeriesCalculator.Calculate(data, 0, 3, ComparisonMode.Ratio, 2).Series["BBB"].Values[2]);
        Assert.Equal(105m, ComparisonSeriesCalculator.Calculate(data, 0, 3, ComparisonMode.Spread, 2).Series["BBB"].Values[2]);
        Assert.Equal(1m, ComparisonSeriesCalculator.Calculate(data, 0, 3, ComparisonMode.ZScore, 2).Series["BBB"].Values[2]);
    }


    [Fact]
    public void ComparisonLineCanvasShowsTwoOwnersWithSharedRangeAndDoesNotBridgeTradeGap()
    {
        const int width = 900, height = 540;
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000_000);
        var first = Source("AAA", "USD", ChartType.Line, Obs(0, 100), Obs(1, 103), Obs(2, 106), Obs(3, 105), Obs(4, 145));
        var second = Source("BBB", "JPY", ChartType.Line, Obs(-1, 200), Obs(1, 210), Obs(3, 240), Obs(4, 245));
        using var prepared = ComparisonRenderContract.Prepare([first, second], Day, Day.AddDays(4), budget, ChartNormalizationMode.Index100);
        using var profile = ChartRenderProfile.CreateUserSettings(
            new ChartAppearanceSnapshot(new GlobalChartSettings(), AppThemeMode.Light, ThemeColors.Light,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);
        long preparing = budget.CurrentReservedBytes;
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var drawing = AiChartImageRenderer.DrawPreparedComparisonLines(surface.Canvas, prepared, profile, width, height, budget);
        using var snapshot = surface.Snapshot();
        using var pixels = SKBitmap.FromImage(snapshot);

        Assert.Equal("AAA", drawing.PrimarySymbol);
        Assert.Equal(ChartNormalizationMode.Index100, drawing.Unit);
        Assert.Equal(2, drawing.DrawnLegendCount);
        Assert.Equal(new[] { "AAA 2026-01-05 100 USD (Index100)", "BBB 2026-01-04 200 JPY (Index100)" }, drawing.Legend.Select(x => x.Label));
        Assert.Equal(0, prepared.GapCount(0));
        Assert.Equal(2, prepared.GapCount(1));
        Assert.Null(prepared.Series[1].At(Day.AddDays(2)));
        Assert.Equal(preparing, budget.CurrentReservedBytes);

        IndicatorColor ownA = ChartColorPalette.Get(0, false), ownB = ChartColorPalette.Get(1, false);
        Assert.Equal("#185FA5", drawing.Legend[0].ColorHex);
        Assert.Equal("#0F6E56", drawing.Legend[1].ColorHex);
        var transform = drawing.Transform;
        IndicatorColor background = profile.Palette.Background;
        double coverageA = MaximumStrokeCoverage(pixels, transform.SubpixelXPx(1), transform.SubpixelYPx(103), ownA, background);
        double coverageB = MaximumStrokeCoverage(pixels, (transform.SubpixelXPx(3) + transform.SubpixelXPx(4)) / 2f,
            (transform.SubpixelYPx(120m) + transform.SubpixelYPx(122.5m)) / 2f, ownB, background);
        double coverageGap = MaximumStrokeCoverage(pixels, transform.SubpixelXPx(2),
            (transform.SubpixelYPx(105m) + transform.SubpixelYPx(120m)) / 2f, ownB, background);
        log.WriteLine($"Pixel coverage at independently expected line positions A={coverageA:F3}, B={coverageB:F3}; missing-slot bridge B={coverageGap:F3}.");
        // A 1.5px antialiased stroke can have no fully covered pixel. Identify the
        // owner by its RGB blend with the actual background, not a near-solid cutoff.
        Assert.InRange(coverageA, 0.5, 1.001);
        Assert.InRange(coverageB, 0.5, 1.001);
        Assert.Equal(0, coverageGap);

        using var denied = new ResourceBudgetCoordinator(explicitCeilingBytes: 1);
        using var untouched = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        untouched.Canvas.Clear(SKColors.Purple);
        var failure = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.DrawPreparedComparisonLines(
            untouched.Canvas, prepared, profile, width, height, denied));
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, failure.ErrorCode);
        using var rejected = untouched.Snapshot();
        using var untouchedPixels = SKBitmap.FromImage(rejected);
        Assert.Equal(SKColors.Purple, untouchedPixels.GetPixel(width / 2, height / 2));
        Assert.Equal(0, denied.CurrentReservedBytes);

        log.WriteLine($"owners={drawing.PrimarySymbol}/BBB; common Axis={drawing.Unit}; basis labels={drawing.Legend[0].Label}, {drawing.Legend[1].Label}; gap no stroke; chart price coordinates 103/120/122.5; borrowed budget balance={preparing}.");
    }


    [Theory]
    [InlineData(ChartType.Line)]
    [InlineData(ChartType.Area)]
    public void ComparisonAreaCanvasUsesExistingFillAndKeepsMissingRunsOpen(ChartType primaryType)
    {
        const int width = 900, height = 540;
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000_000);
        var first = Source("AAA", "USD", primaryType, Obs(0, 100), Obs(1, 102), Obs(2, 103), Obs(3, 103),
            Obs(4, 102), Obs(5, 105), Obs(6, 145));
        var second = Source("BBB", "JPY", ChartType.Area, Obs(-1, 200), Obs(1, 224), Obs(2, 230),
            Obs(4, 224), Obs(5, 230));
        using var prepared = ComparisonRenderContract.Prepare([first, second], Day, Day.AddDays(6), budget);
        using var profile = ChartRenderProfile.CreateUserSettings(
            new ChartAppearanceSnapshot(new GlobalChartSettings(), AppThemeMode.Light, ThemeColors.Light,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);
        long outstanding = budget.CurrentReservedBytes;
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var drawing = AiChartImageRenderer.DrawPreparedComparisonAreas(surface.Canvas, prepared, profile, width, height, budget);
        using var image = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(image);

        Assert.Equal("AAA", drawing.PrimarySymbol);
        Assert.Equal(2, drawing.DrawnLegendCount);
        Assert.Equal("BBB 2026-01-04 200 JPY (Index100)", drawing.Legend[1].Label);
        Assert.Equal("#0F6E56", drawing.Legend[1].ColorHex);
        Assert.Equal(3, prepared.GapCount(1));
        Assert.Null(prepared.Series[1].At(Day.AddDays(3)));
        var transform = drawing.Transform;
        IndicatorColor owner = ChartColorPalette.Get(1, isDark: false), background = profile.Palette.Background;
        float leftX = (transform.SubpixelXPx(1) + transform.SubpixelXPx(2)) / 2f;
        float rightX = (transform.SubpixelXPx(4) + transform.SubpixelXPx(5)) / 2f;
        float inArea = transform.SubpixelYPx(108m);
        float onStroke = (transform.SubpixelYPx(112m) + transform.SubpixelYPx(115m)) / 2f;
        double leftFill = MaximumStrokeCoverage(bitmap, leftX, inArea, owner, background);
        double rightFill = MaximumStrokeCoverage(bitmap, rightX, inArea, owner, background);
        double rightStroke = MaximumStrokeCoverage(bitmap, rightX, onStroke, owner, background);
        double gapFill = MaximumStrokeCoverage(bitmap, transform.SubpixelXPx(3), inArea, owner, background);
        double expectedFill = AiChartBaselineOptions.DefaultFillAlpha / 255d;
        log.WriteLine($"primary={primaryType}; Y(108)={inArea}; expected fill={expectedFill:F3}; left={leftFill:F3}; right={rightFill:F3}; stroke={rightStroke:F3}; gap={gapFill:F3}; reservation={budget.CurrentReservedBytes}/{outstanding}");
        // Conversion into the opaque 8-bit destination rounds by at most one alpha step.
        Assert.InRange(leftFill, expectedFill - 1d / 255d, expectedFill + 1d / 255d);
        Assert.InRange(rightFill, expectedFill - 1d / 255d, expectedFill + 1d / 255d);
        Assert.InRange(rightStroke, 0.5d, 1.001d);
        Assert.Equal(0, gapFill);
        Assert.Equal(outstanding, budget.CurrentReservedBytes);
    }

    [Theory]
    [InlineData(ChartType.Line)]
    [InlineData(ChartType.Area)]
    [InlineData(ChartType.Invisible)]
    public void ComparisonInvisibleCanvasRetainsRealOhlcRangeButPaintsNoOwnerGeometry(ChartType otherType)
    {
        const int width = 900, height = 540;
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000_000);
        var invisible = Source("AAA", "USD", ChartType.Invisible,
            Obs(-1, 100, high: 1000, low: 1),
            Obs(1, 110, open: 112, high: 170, low: 40),
            Obs(3, 105, high: 122, low: 83),
            Obs(7, 120, high: 1000, low: 1));
        var other = Source("BBB", "JPY", otherType,
            Obs(0, 200), Obs(1, 210), Obs(2, 232), Obs(3, 236), Obs(4, 230), Obs(5, 246));
        using var prepared = ComparisonRenderContract.Prepare([invisible, other], Day, Day.AddDays(5), budget);
        using var profile = ChartRenderProfile.CreateUserSettings(
            new ChartAppearanceSnapshot(new GlobalChartSettings(), AppThemeMode.Light, ThemeColors.Light,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);
        long preparing = budget.CurrentReservedBytes;
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var drawing = AiChartImageRenderer.DrawPreparedComparisonAreas(surface.Canvas, prepared, profile, width, height, budget);
        using var image = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(image);

        Assert.Equal("AAA", drawing.PrimarySymbol);
        Assert.Equal(ChartNormalizationMode.Index100, drawing.Unit);
        Assert.Equal(2, drawing.DrawnLegendCount);
        Assert.Equal(new[] { "AAA 2026-01-04 100 USD (Index100)", "BBB 2026-01-05 200 JPY (Index100)" },
            drawing.Legend.Select(x => x.Label));
        Assert.Equal(new[] { "#185FA5", "#0F6E56" }, drawing.Legend.Select(x => x.ColorHex));
        Assert.Equal(4, prepared.GapCount(0));
        Assert.Null(prepared.Series[0].At(Day));
        Assert.Null(prepared.Series[0].At(Day.AddDays(7)));
        Assert.Equal((112m, 170m, 40m, 110m, 10L), Values(prepared.Series[0].At(Day.AddDays(1))));

        var transform = drawing.Transform;
        const decimal low = 40m, high = 170m;
        decimal padding = (high - low) * AiChartImageStyle.PricePaddingPx / transform.PlotHeightPx;
        double lowY = transform.YPx(low - padding), highY = transform.YPx(high + padding);
        Assert.InRange(Math.Abs(lowY - (transform.PlotTopPx + transform.PlotHeightPx)), 0, 0.01d);
        Assert.InRange(Math.Abs(highY - transform.PlotTopPx), 0, 0.01d);

        IndicatorColor ownB = ChartColorPalette.Get(1, false), bg = profile.Palette.Background;
        double otherStroke = MaximumStrokeCoverage(bitmap, (transform.SubpixelXPx(1) + transform.SubpixelXPx(2)) / 2f,
            (transform.SubpixelYPx(105m) + transform.SubpixelYPx(116m)) / 2f, ownB, bg);
        if (otherType != ChartType.Invisible)
            Assert.InRange(otherStroke, 0.5d, 1.001d);

        // Change the real hidden bars, not the axis, dates or legend. Moving the
        // OHLC extrema to a different session exposes any price-dependent glyph,
        // while existing grid pixels and any other visible member stay identical.
        var movedInvisible = Source("AAA", "USD", ChartType.Invisible,
            Obs(-1, 100, high: 1000, low: 1),
            Obs(1, 105, high: 122, low: 83),
            Obs(3, 110, open: 112, high: 170, low: 40),
            Obs(7, 120, high: 1000, low: 1));
        var otherControl = otherType == ChartType.Invisible
            ? Source("BBB", "JPY", ChartType.Invisible,
                Obs(0, 200), Obs(1, 255), Obs(2, 218), Obs(3, 207), Obs(4, 211), Obs(5, 260))
            : other;
        using var control = ComparisonRenderContract.Prepare([movedInvisible, otherControl], Day, Day.AddDays(5), budget);
        Assert.Equal(prepared.Dates, control.Dates);
        Assert.Equal((105m, 122m, 83m, 105m, 10L), Values(control.Series[0].At(Day.AddDays(1))));
        Assert.Equal((112m, 170m, 40m, 110m, 10L), Values(control.Series[0].At(Day.AddDays(3))));
        using var controlSurface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var controlDrawing = AiChartImageRenderer.DrawPreparedComparisonAreas(
            controlSurface.Canvas, control, profile, width, height, budget);
        using var controlImage = controlSurface.Snapshot();
        using var controlBitmap = SKBitmap.FromImage(controlImage);
        Assert.Equal(drawing.Legend, controlDrawing.Legend);
        Assert.Equal(lowY, controlDrawing.Transform.YPx(low - padding));
        Assert.Equal(highY, controlDrawing.Transform.YPx(high + padding));
        Assert.Equal(width * 4, bitmap.RowBytes);
        Assert.Equal(bitmap.RowBytes, controlBitmap.RowBytes);
        Assert.True(bitmap.GetPixelSpan().SequenceEqual(controlBitmap.GetPixelSpan()),
            "Moving real Invisible OHLC with the same axis, dates, and legend must leave every rendered pixel unchanged.");

        control.Dispose();
        Assert.Equal(preparing, budget.CurrentReservedBytes);
        log.WriteLine($"other={otherType}; normalized real extrema 40/170 padded Y={lowY:F2}/{highY:F2}; exact raster equality across {width * height} pixels after moving Invisible OHLC; other stroke coverage {otherStroke:F3}; retained reservations {preparing}/{budget.CurrentReservedBytes}.");
        prepared.Dispose();
        Assert.Equal(0, budget.CurrentReservedBytes);
    }

    [Theory]
    [InlineData(ChartType.Candlestick)]
    [InlineData(ChartType.OHLCBar)]
    [InlineData(ChartType.HeikinAshi)]
    [InlineData(ChartType.Dot)]
    public void RenderComparison_SupportsRemainingTimeDomainChartTypesAndPolarity(ChartType primaryType)
    {
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 4_000_000);
        var a = Source("AAA", "USD", primaryType,
            Obs(-1, 100, 99, 102, 98),
            Obs(0, 110, 100, 115, 98),   // Bullish
            Obs(1, 102, 112, 114, 100),  // Bearish
            Obs(2, 105, 105, 109, 101)); // Doji
        var b = Source("BBB", "JPY", ChartType.Line,
            Obs(-1, 200), Obs(0, 210), Obs(2, 230)); // Gap on offset 1

        using var prepared = ComparisonRenderContract.Prepare(
            ImmutableArray.Create(a, b),
            Day,
            Day.AddDays(2),
            budget,
            ChartNormalizationMode.Index100);
        using var profile = ChartRenderProfile.CreateUserSettings(
            new ChartAppearanceSnapshot(new GlobalChartSettings(), AppThemeMode.Light, ThemeColors.Light,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()),
            includeHeader: true);

        AiChartImageResult result = AiChartImageRenderer.RenderComparison(
            prepared,
            profile,
            640,
            400,
            budget,
            AiChartBackground.White,
            includeVolume: false);

        Assert.NotEmpty(result.Png);
        Assert.Equal(3, result.Bars.Count);
        Assert.Equal(2, result.Legend.Count);
        if (primaryType is ChartType.Candlestick or ChartType.HeikinAshi or ChartType.OHLCBar)
        {
            Assert.Contains($"[{primaryType}]", result.Legend[0].Label, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ComparisonIndicatorUnitClassificationAndScaling_FollowGoldenContract()
    {
        Assert.Equal(
            ComparisonIndicatorTransformKind.PriceLevel,
            IndicatorOutputUnitCatalog.ClassifyForComparison(IndicatorType.SMA, IndicatorResult.MainSeriesName, isOverlay: true));
        Assert.Equal(
            ComparisonIndicatorTransformKind.PriceDifference,
            IndicatorOutputUnitCatalog.ClassifyForComparison(IndicatorType.ATR, IndicatorResult.MainSeriesName, isOverlay: false));
        Assert.Equal(
            ComparisonIndicatorTransformKind.Invariant,
            IndicatorOutputUnitCatalog.ClassifyForComparison(IndicatorType.RSI, IndicatorResult.MainSeriesName, isOverlay: false));
        Assert.Equal(
            ComparisonIndicatorTransformKind.Invariant,
            IndicatorOutputUnitCatalog.ClassifyForComparison(
                IndicatorType.SMA,
                IndicatorResult.MainSeriesName,
                isOverlay: true,
                upstreamInputKind: ComparisonIndicatorTransformKind.Invariant));
        Assert.Equal(
            ComparisonIndicatorTransformKind.Unknown,
            IndicatorOutputUnitCatalog.ClassifyForComparison((IndicatorType)9999, IndicatorResult.MainSeriesName, isOverlay: true));

        // Golden values: b = 200
        Assert.Equal(110m, NormalizedComparisonSeries.RebaseIndicatorValue(220m, 200m, ChartNormalizationMode.Index100, ComparisonIndicatorTransformKind.PriceLevel));
        Assert.Equal(10m, NormalizedComparisonSeries.RebaseIndicatorValue(220m, 200m, ChartNormalizationMode.PercentChange, ComparisonIndicatorTransformKind.PriceLevel));
        Assert.Equal(2.5m, NormalizedComparisonSeries.RebaseIndicatorValue(5m, 200m, ChartNormalizationMode.Index100, ComparisonIndicatorTransformKind.PriceDifference));
        Assert.Equal(60m, NormalizedComparisonSeries.RebaseIndicatorValue(60m, 200m, ChartNormalizationMode.Index100, ComparisonIndicatorTransformKind.Invariant));
        Assert.Throws<AiChartRenderException>(() =>
            NormalizedComparisonSeries.RebaseIndicatorValue(1m, 200m, ChartNormalizationMode.Index100, ComparisonIndicatorTransformKind.Unknown));
    }

    [Fact]
    public void GlobalChartSettings_SourceGenAndValidate_PreserveAndHealSameAxisFields()
    {
        // Legacy JSON missing new keys deserializes safely with defaults
        GlobalChartSettings? legacy = JsonSerializer.Deserialize("{\"DefaultSymbol\":\"7203-T\"}", GlobalChartSettingsJsonContext.Default.GlobalChartSettings);
        Assert.NotNull(legacy);
        GlobalChartSettings validatedLegacy = legacy!.Validate();
        Assert.False(validatedLegacy.UseSameAxisComparison);
        Assert.Empty(validatedLegacy.ComparisonSeries);
        Assert.Equal(ChartNormalizationMode.Index100, validatedLegacy.ComparisonNormalization);

        // Null-valued ComparisonSeries + invalid normalization + duplicate/excess entries heal deterministically
        var dirty = new GlobalChartSettings
        {
            UseSameAxisComparison = true,
            ComparisonNormalization = ChartNormalizationMode.None,
            ComparisonSeries = Enumerable.Range(0, 15)
                .Select(i => new ComparisonSeriesSettingItem(i == 1 ? " msft " : $"T{i:00}", ChartType.Line))
                .Prepend(new ComparisonSeriesSettingItem("  ", ChartType.Line))
                .Prepend(new ComparisonSeriesSettingItem("MSFT", ChartType.Candlestick))
                .ToList(),
        };
        GlobalChartSettings clean = dirty.Validate();
        Assert.True(clean.UseSameAxisComparison);
        Assert.Equal(ChartNormalizationMode.Index100, clean.ComparisonNormalization);
        Assert.Equal(1 + StockAnalyzer.Core.Models.Watchlist.WatchlistConstants.MaxRelativePerformanceTargets, clean.ComparisonSeries.Count);
        Assert.Equal("MSFT", clean.ComparisonSeries[0].Symbol);
        Assert.Single(clean.ComparisonSeries.Where(s => string.Equals(s.Symbol, "MSFT", StringComparison.OrdinalIgnoreCase)));

        // Source-generated round-trip
        string json = JsonSerializer.Serialize(clean, GlobalChartSettingsJsonContext.Default.GlobalChartSettings);
        GlobalChartSettings? roundTripped = JsonSerializer.Deserialize(json, GlobalChartSettingsJsonContext.Default.GlobalChartSettings);
        Assert.NotNull(roundTripped);
        Assert.True(roundTripped!.UseSameAxisComparison);
        Assert.Equal(clean.ComparisonSeries.Count, roundTripped.ComparisonSeries.Count);
        Assert.Equal(ChartNormalizationMode.Index100, roundTripped.ComparisonNormalization);
    }

    private static double MaximumStrokeCoverage(SKBitmap bitmap, float x, float y, IndicatorColor color, IndicatorColor background)
    {
        const int pixelNeighborhood = 3;
        // Allow rounding of RGB compositing at the 8-bit destination, not a change in geometry.
        const double channelRoundoff = 2;
        int px = (int)x, py = (int)y;
        double sr = color.R - background.R, sg = color.G - background.G, sb = color.B - background.B;
        double squaredLength = sr * sr + sg * sg + sb * sb;
        double largest = 0;
        for (int dy = -pixelNeighborhood; dy <= pixelNeighborhood; dy++)
        {
            for (int dx = -pixelNeighborhood; dx <= pixelNeighborhood; dx++)
            {
                SKColor actual = bitmap.GetPixel(px + dx, py + dy);
                double ar = actual.Red - background.R, ag = actual.Green - background.G, ab = actual.Blue - background.B;
                double coverage = (ar * sr + ag * sg + ab * sb) / squaredLength;
                if (coverage > largest && Math.Abs(ar - coverage * sr) <= channelRoundoff
                    && Math.Abs(ag - coverage * sg) <= channelRoundoff && Math.Abs(ab - coverage * sb) <= channelRoundoff)
                    largest = coverage;
            }
        }

        return largest;
    }

    [Theory]
    [InlineData(ChartNormalizationMode.Index100,100,110,90)]
    [InlineData(ChartNormalizationMode.PercentChange,0,10,-10)]
    public void MemberProjectionUsesRealDatesZeroVolumeAndIsolatesOverflows(ChartNormalizationMode mode, int origin, int ap, int bp)
    {
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes:1_000_000);
        var a = Source("EXT20A","USD",ChartType.Line, Obs(0,100), Obs(1,110,volume:0));
        var b = Source("EXT20B","USD",ChartType.HeikinAshi, Obs(0,200), Obs(2,180), Obs(4,decimal.MaxValue)) with { Color = "#1a2B3c" };
        using var result = ComparisonRenderContract.Prepare([a,b], Day, Day.AddDays(2), budget,mode);
        Assert.Equal(new[]{Day,Day.AddDays(1),Day.AddDays(2)},result.Dates);
        var ai = ComparisonMemberProjection.BuildIndices(result.Dates,result.Series[0]);
        var bi = ComparisonMemberProjection.BuildIndices(result.Dates,result.Series[1]);
        Assert.Equal(new[]{0,1,-1},ai);Assert.Equal(new[]{0,-1,1},bi);
        Assert.Equal(0L,ComparisonMemberProjection.SourceCandles(result.Series[0])[1].Volume);
        Assert.Equal(2,ComparisonMemberProjection.SourceCandles(result.Series[1]).Length);
        Assert.Equal(2,result.DisplayMember(1).Authority.Length);
        Assert.True(result.DisplayMember(1).Authority == result.DisplayMember(1).Authority);
        Assert.True(ComparisonMemberProjection.TryScale(new decimal?[]{100,110},ai,100,mode,ComparisonIndicatorTransformKind.PriceLevel,out var av,out _));
        Assert.True(ComparisonMemberProjection.TryScale(new decimal?[]{200,180},bi,200,mode,ComparisonIndicatorTransformKind.PriceLevel,out var bv,out _));
        Assert.Equal(new decimal?[]{origin,ap,null},av); Assert.Equal(new decimal?[]{origin,null,bp},bv);
        Assert.True(ComparisonMemberProjection.TryScale(new decimal?[]{10,10},bi,200,mode,ComparisonIndicatorTransformKind.PriceDifference,out var dif,out _));
        Assert.Equal(new decimal?[]{5,null,5},dif);
        Assert.True(ComparisonMemberProjection.TryScale(new decimal?[]{55,55},bi,200,mode,ComparisonIndicatorTransformKind.Invariant,out var inv,out _));
        Assert.Equal(new decimal?[]{55,null,55},inv);
        Assert.False(ComparisonMemberProjection.TryScale(new decimal?[]{200,decimal.MaxValue},bi,200,mode,ComparisonIndicatorTransformKind.PriceLevel,out var over,out var has));
        Assert.False(has);Assert.Empty(over);
        var axis = new ComparisonDrawingAxis(result,1);
        Assert.True(axis.TryProject(Day.ToDateTime(TimeOnly.MinValue),220m,out var point));
        Assert.Equal((decimal)(origin+10),point.Price); Assert.Equal(0d,point.BarIndex);
        Assert.False(axis.TryProject(Day.AddDays(1).ToDateTime(TimeOnly.MinValue),220m,out _));
        using var hidden = ComparisonRenderContract.Prepare([a,b with {Visible=false}],Day,Day.AddDays(2),budget,mode);
        Assert.Equal(result.Dates,hidden.Dates); Assert.Equal(result.Series[0].Basis,hidden.Series[0].Basis);
        Assert.Throws<ArgumentException>(()=>ComparisonMemberProjection.MemberIndex(hidden,"EXT20B"));
        Assert.Throws<ArgumentException>(()=>ComparisonMemberProjection.MemberIndex(result,"NOTMEMBER"));
        Assert.Equal(0,ComparisonMemberProjection.MemberIndex(hidden,null));
        Assert.Equal(1,ComparisonMemberProjection.MemberIndex(result,"EXT20B"));
        string legacy = "unchanged";Assert.Same(legacy,ComparisonMemberProjection.StyleKey(legacy,new (string?,bool)[]{(null,true)}));
        Assert.NotEqual(legacy,ComparisonMemberProjection.StyleKey(legacy,new (string?,bool)[]{(b.Color,false)}));
        Assert.Null(JsonSerializer.Deserialize<ComparisonSeriesSettingItem>("""{"Symbol":"A","ChartType":0}""")!.Color);
        Assert.True(JsonSerializer.Deserialize<ComparisonSeriesSettingItem>("""{"Symbol":"A","ChartType":0}""")!.Visible);
    }

    private static (decimal Open, decimal High, decimal Low, decimal Close, long Volume) Values(CandleData? value)
    {
        CandleData c = value!.Value;
        return (c.Open, c.High, c.Low, c.Close, c.Volume);
    }

    private static ComparisonRenderSource Source(string name, string currency, ChartType type, params ComparisonObservation[] data)
        => new(name, ChartTypeRenderContract.Resolve(type, null, new GlobalChartSettings()),
            currency, ImmutableArray.CreateRange(data));

    private static ComparisonObservation Obs(int offset, decimal close, decimal? open = null,
        decimal? high = null, decimal? low = null, long volume = 10)
    {
        DateOnly session = Day.AddDays(offset);
        return new(session, new(session.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            open ?? close, high ?? close, low ?? close, close, volume));
    }
}
