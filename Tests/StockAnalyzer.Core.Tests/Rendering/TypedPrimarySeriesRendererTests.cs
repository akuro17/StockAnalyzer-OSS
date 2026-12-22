using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class TypedPrimarySeriesRendererTests(Xunit.Abstractions.ITestOutputHelper log)
{
    [Fact]
    public void PointAndFigure_SharedRulesEmitExactDedicatedGeometry_AndBoundGrowth()
    {
        var up = IndicatorColor.FromRgb(255, 0, 136);
        var down = IndicatorColor.FromRgb(136, 68, 255);
        foreach (float width in new[] { 1.999f, 2f, 2.001f, 12.5f, 80f })
        foreach (bool bullish in new[] { true, false })
        {
            float height = width == 80f ? 80f : 13.25f;
            var emitted = new List<PnfPrimitive>();
            var target = new PnfCapture(emitted, height);
            PointAndFigurePrimaryGeometry.DrawColumn(target, bullish ? 1m : 2m, 2m, 1m,
                bullish ? 2m : 1m, 0.5m, 25f, width, up, down);
            log.WriteLine($"CMT06_PF_PRIMITIVES width={width:R} up={bullish} actual={System.Text.Json.JsonSerializer.Serialize(emitted)}");
            if (width <= 2f)
            {
                Assert.Single(emitted);
                Assert.Equal(new PnfPrimitive(false, 25f, 200f - 5 * height, 25f, 200f - 2 * height,
                    bullish ? up : down, Math.Max(1f, width), bullish), emitted[0]);
            }
            else
            {
                float rx = width / 2f, ry = height / 2f;
                float stroke = Math.Clamp(Math.Min(height, width) / 10f, 1f, 5f);
                Assert.Equal(bullish ? 6 : 3, emitted.Count);
                float cy = 200f - 2.5f * height;
                Assert.Equal(bullish
                    ? new PnfPrimitive(false, 25f - rx, cy - ry, 25f + rx, cy + ry, up, stroke, true)
                    : new PnfPrimitive(true, 25f, cy, rx + stroke / 4f, ry + stroke / 4f, down, stroke, false), emitted[0]);
            }
        }
        var none = new List<PnfPrimitive>();
        var sink = new PnfCapture(none, 13.25f);
        Assert.Throws<OperationCanceledException>(() => PointAndFigurePrimaryGeometry.DrawColumn(sink,
            1m, 2m, 1m, 2m, 0.5m, 25, 12.5f, up, down, new System.Threading.CancellationToken(true)));
        Assert.Empty(none);
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, Assert.Throws<AiChartRenderException>(() =>
            PointAndFigurePrimaryGeometry.DrawColumn(sink, 1m, 2m, 1m, 2m, 0.5m, 25, 12.5f,
                up, down, maximumRows: 2)).ErrorCode);
        Assert.Empty(none);
        PointAndFigurePrimaryGeometry.DrawColumn(sink, 1m, 2m, 1m, 2m, 0.5m, 25, 12.5f,
            up, down, maximumRows: 3);
        Assert.Equal(6, none.Count);
        using var cts = new System.Threading.CancellationTokenSource();
        var interrupted = new List<PnfPrimitive>();
        var interruptSink = new PnfCapture(interrupted, 13.25f, cts);
        Assert.Throws<OperationCanceledException>(() => PointAndFigurePrimaryGeometry.DrawColumn(interruptSink,
            2m, 2m, 1m, 1m, 0.5m, 25, 12.5f, up, down, cts.Token));
        Assert.Single(interrupted);
    }

    [Fact]
    public void PointAndFigure_LegacyIntWrapDrawsOneCell_StrictRejectsBeforeDrawing()
    {
        const decimal low = 100m;
        const decimal high = 2_147_483_747m;
        var up = IndicatorColor.FromRgb(255, 0, 136);
        var down = IndicatorColor.FromRgb(136, 68, 255);
        var output = new List<PnfPrimitive>();
        var target = new PnfCapture(output, 13.25f);
        PointAndFigurePrimaryGeometry.DrawColumn(target, low, high, low, high, 1m, 25f, 12.5f, up, down);
        PnfPrimitive[] legacy = output.ToArray();
        Assert.Equal(2, legacy.Length);
        output.Clear();
        PointAndFigurePrimaryGeometry.DrawColumn(target, low, low, low, low, 1m, 25f, 12.5f, up, down);
        Assert.Equal(legacy, output);
        output.Clear();
        var refusal = Assert.Throws<AiChartRenderException>(() => PointAndFigurePrimaryGeometry.DrawColumn(
            target, low, high, low, high, 1m, 25f, 12.5f, up, down, maximumRows: int.MaxValue));
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, refusal.ErrorCode);
        Assert.Empty(output);
        log.WriteLine($"CMT06_PF_EXTREME low={low} high={high} box=1 legacySegments={legacy.Length} deltaFromOneCell=0 strict={refusal.ErrorCode} strictSegments={output.Count}");
    }

    private sealed record PnfPrimitive(bool Oval, float X1, float Y1, float X2, float Y2,
        IndicatorColor Color, float Stroke, bool SquareCap);
    private readonly struct PnfCapture(List<PnfPrimitive> output, float height,
        System.Threading.CancellationTokenSource? cancel = null) : IPointAndFigureDrawingTarget
    {
        public float ProjectY(decimal price) => 200f - (float)(price * 2m) * height;
        public void Segment(float x1, float y1, float x2, float y2, PointAndFigurePrimaryStroke stroke)
        {
            Assert.True(stroke.OutlineOnly);
            Assert.True(stroke.IsAntialias);
            output.Add(new(false, x1, y1, x2, y2, stroke.Color, stroke.Width, stroke.SquareCap));
            cancel?.Cancel();
        }
        public void Oval(float x, float y, float rx, float ry, PointAndFigurePrimaryStroke stroke)
        {
            Assert.True(stroke.OutlineOnly);
            Assert.True(stroke.IsAntialias);
            output.Add(new(true, x, y, rx, ry, stroke.Color, stroke.Width, stroke.SquareCap));
            cancel?.Cancel();
        }
    }

    [Fact]
    public void PointAndFigure_AppearanceIsImmutableAndOnlyTypedPnfStyleChanges()
    {
        var saved = new GlobalChartSettings { PnfBullishColor = "#FF0088", PnfBearishColor = "#8844FF" };
        var first = ChartTypeRenderContract.Resolve(ChartType.PointAndFigure, null, saved);
        var changed = saved with { PnfBullishColor = "#001122" };
        Assert.NotEqual(first.StyleKey, ChartTypeRenderContract.Resolve(ChartType.PointAndFigure, null, changed).StyleKey);
        Assert.Equal(HsvData.FromHtmlSafe(saved.PnfBullishColor).ToIndicatorColor(), first.PnfAppearance!.BullishColor);
        Assert.Equal(ChartTypeRenderContract.Resolve(ChartType.Kagi, null, saved).StyleKey,
            ChartTypeRenderContract.Resolve(ChartType.Kagi, null, changed).StyleKey);
        Assert.Equal(ChartTypeRenderContract.Resolve(ChartType.Line, null, saved).StyleKey,
            ChartTypeRenderContract.Resolve(ChartType.Line, null, changed).StyleKey);
    }

    [Fact]
    public void PnfColors_DoNotChangeLegacyPngOrLegacyStyleHash()
    {
        var a = new GlobalChartSettings { PnfBullishColor = "#FF0088", PnfBearishColor = "#8844FF" };
        var b = a with { PnfBullishColor = "#00FF00", PnfBearishColor = "#FF0000" };
        static ChartRenderProfile Profile(GlobalChartSettings settings) => ChartRenderProfile.CreateUserSettings(
            new ChartAppearanceSnapshot(settings, AppThemeMode.Dark, ThemeColors.Dark,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);
        using var first = Profile(a);
        using var second = Profile(b);
        CandleData[] candles = Enumerable.Range(0, 20).Select(i => new CandleData(new DateTime(2024, 1, 1).AddDays(i),
            100m + i, 102m + i, 99m + i, 101m + i, 1000)).ToArray();
        var request = new AiChartImageRequest(candles, 900, 550, AiChartBackground.White, false);
        Assert.Equal(AiChartImageRenderer.Render(request, first).Png, AiChartImageRenderer.Render(request, second).Png);
        var palette = first.Palette;
        var hash = new ChartStyleHashSnapshot("UserSettings", "Dark", false, false, false, false,
            900, 550, 20, palette.Background, palette.Grid, palette.Text, palette.Up, palette.Down,
            palette.Doji, palette.VolumeUp, palette.VolumeDown, Array.Empty<ChartStyleHashIndicatorEntry>());
        Assert.DoesNotContain("typed", ChartStyleHashBuilder.BuildCanonicalText(hash), StringComparison.OrdinalIgnoreCase);
        string legacy = ChartStyleHashBuilder.ComputeHash(hash);
        var typedA = hash with { TypedChartKey = ChartTypeRenderContract.Resolve(ChartType.PointAndFigure, null, a).StyleKey };
        var typedB = hash with { TypedChartKey = ChartTypeRenderContract.Resolve(ChartType.PointAndFigure, null, b).StyleKey };
        Assert.NotEqual(ChartStyleHashBuilder.ComputeHash(typedA), ChartStyleHashBuilder.ComputeHash(typedB));
        Assert.Equal(legacy, ChartStyleHashBuilder.ComputeHash(hash with { TypedChartKey = null }));
        log.WriteLine($"CMT06_PF_HASH legacy={legacy} typedA={ChartStyleHashBuilder.ComputeHash(typedA)} typedB={ChartStyleHashBuilder.ComputeHash(typedB)} legacyPngDelta=0");
    }

    [Fact]
    public void DotPaintChangesOnlyTypedIdentityAndPreservesLegacyPng()
    {
        var settings = new GlobalChartSettings
        {
            DotUpColor = "#FF0088", DotDownColor = "#8844FF", DotNaturalColor = "#187BC0",
            DotBaseRadius = 8, DotShape = DotShapeType.Circle,
        };
        var changed = settings with { DotShape = DotShapeType.Diamond, DotBaseRadius = 3, DotUpColor = "#00FF00" };
        var a = ChartTypeRenderContract.Resolve(ChartType.Dot, null, settings);
        var b = ChartTypeRenderContract.Resolve(ChartType.Dot, null, changed);
        Assert.NotEqual(a.StyleKey, b.StyleKey);
        Assert.NotEqual(a.StyleKey, ChartTypeRenderContract.Resolve(ChartType.Dot, null, settings with { DotShape = DotShapeType.Square }).StyleKey);
        Assert.NotEqual(a.StyleKey, ChartTypeRenderContract.Resolve(ChartType.Dot, null, settings with { DotBaseRadius = 7.5 }).StyleKey);
        Assert.NotEqual(a.StyleKey, ChartTypeRenderContract.Resolve(ChartType.Dot, null, settings with { DotDownColor = "#001122" }).StyleKey);
        Assert.NotEqual(a.StyleKey, ChartTypeRenderContract.Resolve(ChartType.Dot, null, settings with { DotNaturalColor = "#001122" }).StyleKey);
        Assert.Equal(ChartTypeRenderContract.Resolve(ChartType.Line, null, settings).StyleKey,
            ChartTypeRenderContract.Resolve(ChartType.Line, null, changed).StyleKey);
        Assert.Throws<ArgumentOutOfRangeException>(() => ChartTypeRenderContract.Resolve(ChartType.Dot, null, settings with { DotBaseRadius = 20.01 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChartTypeRenderContract.Resolve(ChartType.Dot, null, settings with { DotShape = (DotShapeType)99 }));
        Assert.Throws<ArgumentException>(() => ChartTypeRenderContract.Resolve(ChartType.Dot, null, settings with { DotUpColor = "#ZZ0088" }));
        Assert.Equal(0, ChartTypeRenderContract.Resolve(ChartType.Dot, null,
            settings with { DotUpColor = "#00FF0088" }).DotAppearance!.Up.A);

        static ChartRenderProfile Profile(GlobalChartSettings s) => ChartRenderProfile.CreateUserSettings(
            new ChartAppearanceSnapshot(s, AppThemeMode.Dark, ThemeColors.Dark,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);
        using var first = Profile(settings);
        using var second = Profile(changed);
        var candles = Enumerable.Range(0, 20).Select(i => new CandleData(new DateTime(2024, 1, 1).AddDays(i),
            100m + i, 102m + i, 99m + i, 101m + i, 1000)).ToArray();
        var request = new AiChartImageRequest(candles, 900, 550, AiChartBackground.White, false);
        var legacy = AiChartImageRenderer.Render(request, first).Png;
        Assert.Equal(legacy, AiChartImageRenderer.Render(request, second).Png);
        var pal = first.Palette;
        var hash = new ChartStyleHashSnapshot("UserSettings", "Dark", false, false, false, false,
            900, 550, 20, pal.Background, pal.Grid, pal.Text, pal.Up, pal.Down,
            pal.Doji, pal.VolumeUp, pal.VolumeDown, Array.Empty<ChartStyleHashIndicatorEntry>());
        var oldHash = ChartStyleHashBuilder.ComputeHash(hash);
        Assert.Equal(oldHash, ChartStyleHashBuilder.ComputeHash(hash with { TypedChartKey = null }));
        Assert.NotEqual(ChartStyleHashBuilder.ComputeHash(hash with { TypedChartKey = a.StyleKey }),
            ChartStyleHashBuilder.ComputeHash(hash with { TypedChartKey = b.StyleKey }));
        log.WriteLine($"legacyPngBytes={legacy.Length}; legacyByteDelta=0; legacyHash={oldHash}; typedIdentityChanged=true");
    }

    [Fact]
    public void Kagi_RenderAppearance_UsesTheGuiEffectivePaintAndHash()
    {
        var saved = new GlobalChartSettings { KagiBullishColor = "#FF0088", KagiBearishColor = "#8844FF", KagiLineThickness = 3.25f };
        var typed = ChartTypeRenderContract.Resolve(ChartType.Kagi, null, saved);
        var colors = typed.KagiAppearance!;
        Assert.Equal(HsvData.FromHtmlSafe(saved.KagiBullishColor).ToIndicatorColor(), colors.BullishColor);
        Assert.Equal(HsvData.FromHtmlSafe(saved.KagiBearishColor).ToIndicatorColor(), colors.BearishColor);
        Assert.Equal(3.25f, colors.Width(false));
        Assert.Equal(4.25f, colors.Width(true));
        Assert.NotEqual(typed.StyleKey, ChartTypeRenderContract.Resolve(ChartType.Kagi, null, saved with { KagiLineThickness = 3.5f }).StyleKey);
        Assert.NotEqual(typed.StyleKey, ChartTypeRenderContract.Resolve(ChartType.Kagi, null, saved with { KagiBearishColor = "#FFFFFF" }).StyleKey);
    }

    [Fact]
    public void TypedRenko_EmptyAndOneBarHaveDistinctInsufficientReasons()
    {
        var spec = ChartTypeRenderContract.Resolve(ChartType.Renko, null,
            new GlobalChartSettings { RenkoSizingMode = ChartSizingMode.Fixed, RenkoBrickSize = 10m });
        DateTime first = new(2024, 1, 2);
        CandleData[] enough =
        [
            new(first, 100m, 100m, 100m, 100m, 10),
            new(first.AddDays(1), 120m, 120m, 120m, 120m, 20),
        ];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);

        void CheckInsufficient(CandleData[] source, string reason)
        {
            AiChartRenderException error = Assert.Throws<AiChartRenderException>(() =>
            {
                using ChartTypeSeries unexpected = ChartTypeSeriesBuilder.Build(spec, source, 0, source.Length, budget);
            });
            log.WriteLine($"bars={source.Length}; code={error.ErrorCode}; reason={error.Message}; reserved={budget.CurrentReservedBytes}");
            Assert.Equal("INSUFFICIENT_BARS", error.ErrorCode);
            Assert.Contains(reason, error.Message, StringComparison.Ordinal);
            Assert.Equal(0, budget.CurrentReservedBytes);
        }

        CheckInsufficient(Array.Empty<CandleData>(), "There is no source window");
        CheckInsufficient(enough[..1], "At least two source bars");
        using (ChartTypeSeries built = ChartTypeSeriesBuilder.Build(spec, enough, 0, enough.Length, budget))
        {
            Assert.Equal(2, built.Metadata.SourceBarCount);
            Assert.NotEmpty(built.Candles);
            log.WriteLine($"bars=2; emitted={built.Candles.Count}; closes={string.Join(",", built.Candles.Select(c => c.Close))}");
        }
        Assert.Equal(0, budget.CurrentReservedBytes);
    }

    [Fact]
    public void TypedCandlestick_PreservesNegativeFlatAndGappedSourceWindow()
    {
        DateTime first = new(2024, 1, 2);
        CandleData[] physical =
        [
            new(first, -8m, -7m, -10m, -9m, 20),
            new(first.AddDays(1), -7m, -7m, -7m, -7m, 0),
            new(first.AddDays(6), -3m, -2m, -4m, -2m, 33),
            new(first.AddDays(7), -5m, -4m, -6m, -6m, 10),
        ];
        var settings = new GlobalChartSettings();
        var spec = ChartTypeRenderContract.Resolve(ChartType.Candlestick, null, settings);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var profile = ChartRenderProfile.CreateUserSettings(new ChartAppearanceSnapshot(settings, AppThemeMode.Dark,
            ThemeColors.Dark, new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);
        using var built = ChartTypeSeriesBuilder.Build(spec, physical, 1, 3, budget);
        var request = new AiChartImageRequest(built.Candles, 940, 540, AiChartBackground.White, false, TypedSeries: built);
        AiChartImageResult image = AiChartImageRenderer.Render(request, profile);
        var actual = Assert.IsType<ChartImageSeriesMetadata>(image.TypedSeries);

        Assert.Equal(ChartRenderAxisKind.Time, actual.AxisKind);
        Assert.Equal(4, actual.SourceBarCount);
        Assert.Equal(4, actual.ElementCount);
        Assert.Equal(1, actual.VisibleStart);
        Assert.Equal(3, actual.VisibleCount);
        Assert.Equal(3, actual.SourceWindowCount);
        Assert.Equal(new[] { 1, 2, 3 }, actual.Sources.Select(s => s.SourceIndex));
        DateTime[] expectedDates = [new(2024, 1, 3), new(2024, 1, 8), new(2024, 1, 9)];
        log.WriteLine($"visible={actual.VisibleStart}+{actual.VisibleCount}; sourceCount={actual.SourceBarCount}; " +
            $"bars={string.Join(";", built.Candles.Select(c => $"{c.Timestamp:yyyy-MM-dd}/{c.Open}/{c.High}/{c.Low}/{c.Close}/{c.Volume}"))}");
        Assert.Equal(expectedDates, actual.Sources.Select(s => s.SourceDate));
        Assert.Equal(expectedDates, built.Candles.Select(c => c.Timestamp));

        (decimal, decimal, decimal, decimal, long)[] expectedBars =
        [
            (-7m, -7m, -7m, -7m, 0),
            (-3m, -2m, -4m, -2m, 33),
            (-5m, -4m, -6m, -6m, 10),
        ];
        Assert.Equal(expectedBars, built.Candles.Select(c => (c.Open, c.High, c.Low, c.Close, c.Volume)));
        Assert.NotEmpty(image.Png);
    }

    [Fact]
    public void RelativePerformance_UsesLegacyPerSymbolBasesAndKeepsAlignmentGaps()
    {
        const int visibleStart = 1, visibleCount = 4;
        DateTime first = new(2024, 1, 1);
        DateTime[] dates = Enumerable.Range(0, visibleStart + visibleCount).Select(i => first.AddDays(i)).ToArray();
        CandleData At(int i, decimal close) => new(dates[i], close, close, close, close, 10);
        decimal[] primaryCloses = [90m, 100m, 110m, 90m, 120m];
        CandleData[] primary = primaryCloses.Select((close, i) => At(i, close)).ToArray();
        var aligned = new ComparisonAlignedData("MSFT", dates, new Dictionary<string, CandleData?[]>
        {
            ["MSFT"] = primary.Select(c => (CandleData?)c).ToArray(),
            ["AAPL"] = [At(0, 50m), null, At(2, 55m), null, At(4, 60m)],
            ["NVDA"] = [null, null, null, At(3, 200m), At(4, 180m)],
        }, Array.Empty<string>());

        var spec = ChartTypeRenderContract.Resolve(ChartType.RelativePerformance, null,
            new GlobalChartSettings { RelativePerformanceMode = ComparisonMode.Performance });
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var built = ChartTypeSeriesBuilder.Build(spec, primary, visibleStart, visibleCount, budget,
            comparison: aligned);
        Assert.NotNull(built.Comparison);
        Assert.Equal(3, built.Comparison.Series.Count);

        void Check(string symbol, int baselineIndex, decimal baseline, params decimal?[] expected)
        {
            ComparisonSeries actual = built.Comparison.Series[symbol];
            string values = string.Join(",", actual.Values.Select(v => v?.ToString() ?? "null"));
            log.WriteLine($"{symbol}: baseIndex={actual.BaseIndex} basePrice={actual.BasePrice}; values=[{values}]");
            Assert.Equal(baselineIndex, actual.BaseIndex);
            Assert.Equal(baseline, actual.BasePrice);
            Assert.Equal(expected, actual.Values);
        }

        // At the left edge, or fall back to an earlier close, or (legacy Performance only) to a later close.
        Check("MSFT", 1, 100m, 0m, 10m, -10m, 20m);
        Check("AAPL", 0, 50m, null, 10m, null, 20m);
        Check("NVDA", 3, 200m, null, null, 0m, -10m);
        Assert.Equal(ChartRenderAxisKind.Time, built.Metadata.AxisKind);
        Assert.Equal(dates.Length, built.Metadata.SourceBarCount);
        Assert.Equal(visibleCount, built.Metadata.SourceWindowCount);
        Assert.Equal(new[] { 1, 2, 3, 4 }, built.Metadata.Sources.Select(s => s.SourceIndex));
        Assert.Equal(dates[visibleStart..], built.Metadata.Sources.Select(s => s.SourceDate));
    }

    [Theory]
    [InlineData(ChartType.Candlestick)]
    [InlineData(ChartType.HeikinAshi)]
    [InlineData(ChartType.Line)]
    [InlineData(ChartType.Area)]
    [InlineData(ChartType.Dot)]
    [InlineData(ChartType.OHLCBar)]
    [InlineData(ChartType.Renko)]
    [InlineData(ChartType.Kagi)]
    [InlineData(ChartType.PointAndFigure)]
    [InlineData(ChartType.ThreeLineBreak)]
    [InlineData(ChartType.ReverseWatch)]
    [InlineData(ChartType.RelativePerformance)]
    [InlineData(ChartType.Invisible)]
    public void ChartType_RendersThroughCore_WithoutFutureInput(ChartType type)
    {
        DateTime first = new(2024, 1, 1);
        CandleData[] bars = Enumerable.Range(0, 61).Select(i =>
        {
            decimal close = 100m + (i % 20 < 10 ? i % 20 : 20 - i % 20);
            return new CandleData(first.AddDays(i), close, close + 0.25m, close - 0.25m, close, 1000L + (10 * i));
        }).ToArray();
        bars[60] = bars[60] with { Close = 100000000m };
        var settings = new GlobalChartSettings
        {
            RenkoSizingMode = ChartSizingMode.Fixed, KagiReversalMode = ChartSizingMode.Fixed,
            PnfSizingMode = ChartSizingMode.Fixed, ReverseWatchPeriod = 5,
        };
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var profile = ChartRenderProfile.CreateUserSettings(new ChartAppearanceSnapshot(settings, AppThemeMode.Dark,
            ThemeColors.Dark, new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);
        var spec = ChartTypeRenderContract.Resolve(type, null, settings);
        ComparisonAlignedData? comparison = null;
        if (type == ChartType.RelativePerformance)
        {
            CandleData[] allowed = bars[..60];
            comparison = new ComparisonAlignedData("MSFT", allowed.Select(c => c.Timestamp).ToArray(),
                new Dictionary<string, CandleData?[]> { ["MSFT"] = allowed.Select(c => (CandleData?)c).ToArray() },
                Array.Empty<string>());
        }
        using ChartTypeSeries built = ChartTypeSeriesBuilder.Build(spec, bars, 30, 30, budget, comparison: comparison);
        var input = new AiChartImageRequest(built.Candles, 940, 540, AiChartBackground.White, false, TypedSeries: built);
        AiChartImageResult result = AiChartImageRenderer.Render(input, profile);
        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.Render(input));
        built.Dispose();
        using ChartTypeSeries remade = ChartTypeSeriesBuilder.Build(spec, bars[..60], 30, 30, budget, comparison: comparison);
        AiChartImageResult baseline = AiChartImageRenderer.Render(input with { Candles = remade.Candles, TypedSeries = remade }, profile);
        Assert.Equal(baseline.Png, result.Png);
        Assert.Equal(60, result.TypedSeries!.SourceBarCount);
        Assert.Equal(30, result.TypedSeries.SourceWindowCount);
        Assert.All(result.TypedSeries.Sources, x => Assert.InRange(x.SourceIndex, 30, 59));
        Assert.Equal(spec.AxisKind, result.TypedSeries.AxisKind);
        if (type == ChartType.PointAndFigure)
        {
            decimal boxSize = result.TypedSeries.EffectiveSize!.Value;
            decimal snappedTop = Math.Round(remade.Candles.Max(c => c.High) / boxSize) * boxSize + boxSize;
            Assert.True(result.Axes.PriceMax >= snappedTop, "The upper edge of the highest P&F box must be visible.");
        }
    }
}
