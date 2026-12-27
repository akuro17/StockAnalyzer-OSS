using System;
using System.IO;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models.Export;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Export;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Strategies;
using StockAnalyzer.Core.Theme;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.Core.Services.Export;
using Xunit.Abstractions;
using StockAnalyzer.McpServer;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class RenderChartTypesTests(ITestOutputHelper log)
{

    [Fact]
    public void PnfPrimaryPixels_PreserveOriginalGuiAcrossBoundaryAndRedrawStates()
    {
        using var renderer = new PointAndFigureRenderer();
        foreach (var item in new[] { (1999, 1000, 13.25f), (2000, 1000, 13.25f), (2001, 1000, 13.25f),
            (125, 10, 13.25f), (800, 10, 80f), (2000, 1000, 13.25f), (2001, 1000, 13.25f) })
        {
            int width = item.Item1, count = item.Item2;
            float boxHeight = item.Item3;
            var plot = new AiChartPlotTransform(20, 20, width, 212, 0m, 106m / (decimal)boxHeight, count);
            var transform = new PnfTestTransform(plot);
            const decimal size = 0.5m;
            var columns = new[] {
                new CandleData(new DateTime(2024, 1, 1), 1m, 2m, 1m, 2m, 10),
                new CandleData(new DateTime(2024, 1, 2), 2m, 2m, 1m, 1m, 20),
            };
            var snapshot = new ChartDataSnapshot(coreCandles: columns.Select(c =>
                new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray(),
                chartType: ChartType.PointAndFigure, minBrickSize: size, maxBrickSize: size);
            var config = new PnfRenderConfig {
                Transform = transform, ChartType = ChartType.PointAndFigure, PnfBoxSize = size,
                PnfBullishColor = IndicatorColor.FromRgb(255, 0, 136), PnfBearishColor = IndicatorColor.FromRgb(136, 68, 255),
                BullishColor = IndicatorColor.FromRgb(0, 255, 0), BearishColor = IndicatorColor.FromRgb(255, 0, 0),
            };
            using var bitmap = new SkiaSharp.SKBitmap(width + 40, 252, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
            using (var canvas = new SkiaSharp.SKCanvas(bitmap))
            {
                canvas.Clear(SkiaSharp.SKColors.White);
                renderer.Render(canvas, new global::Avalonia.Rect(20, 20, width, 212), snapshot, config);
            }
            string key = $"pnf-{width}-{count}-{boxHeight.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            RecordOrComparePnfPixels(key, bitmap.Bytes, bitmap);
            var settings = new GlobalChartSettings { PnfSizingMode = ChartSizingMode.Fixed, PnfBoxSize = size,
                PnfBullishColor = "#FF0088", PnfBearishColor = "#8844FF" };
            var spec = ChartTypeRenderContract.Resolve(ChartType.PointAndFigure, null, settings);
            var metadata = new ChartImageSeriesMetadata(ChartRenderAxisKind.Index, 2, 2, 0, 2,
                Array.Empty<ChartImageElementSource>(), spec, size);
            using var series = new ChartTypeSeries(columns, metadata, new CancellationTokenSource());
            var bars = columns.Select((c, i) => new AiChartBarPosition(i, c.Timestamp, plot.CenterXPx(i),
                plot.YPx(c.Open), plot.YPx(c.High), plot.YPx(c.Low), plot.YPx(c.Close))).ToArray();
            using var typedBitmap = new SkiaSharp.SKBitmap(width + 40, 252, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
            using (var canvas = new SkiaSharp.SKCanvas(typedBitmap))
            using (var fill = new SkiaSharp.SKPaint())
            {
                canvas.Clear(SkiaSharp.SKColors.White);
                TypedPrimarySeriesRenderer.Instance.Draw(canvas, new PrimarySeriesRenderContext {
                    Candles = columns, Bars = bars, Transform = plot, TypedSeries = series,
                    Panel = new AiChartPanelRect(AiChartPanelKind.Price, 20, 232),
                    Palette = ChartRenderPalette.FromAiRecognitionV1(AiChartBackground.White),
                    BodyWidthPx = 1, FillPaint = fill,
                });
            }
            Assert.Equal(bitmap.Bytes, typedBitmap.Bytes);
            log.WriteLine($"CMT06_PF_TYPED_DELTA key={key} differentBytes=0 bytes={bitmap.ByteCount}");

            float columnWidth = (float)plot.BarSpacingPx;
            float stroke = columnWidth <= 2f ? Math.Max(1f, columnWidth) : Math.Clamp(Math.Min(boxHeight, columnWidth) / 10f, 1f, 5f);
            log.WriteLine(FormattableString.Invariant($"CMT06_PF key={key} width={columnWidth:R} boxHeight={boxHeight:R} dense={columnWidth <= 2f} stroke={stroke:R} Xrx={Math.Max(0.5f,columnWidth/2):R} Xry={Math.Max(0.5f,boxHeight/2):R} Orx={Math.Max(0.5f,columnWidth/2)+stroke/4:R} Ory={Math.Max(0.5f,boxHeight/2)+stroke/4:R} up=FFFF0088 down=FF8844FF Xcap=Square Ocap=Butt"));
        }
        log.WriteLine($"CMT06_PF_RUNTIME runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} guiMvid={typeof(PointAndFigureRenderer).Assembly.ManifestModule.ModuleVersionId} coreMvid={typeof(AiChartImageRenderer).Assembly.ManifestModule.ModuleVersionId}");
    }

    private void RecordOrComparePnfPixels(string key, byte[] pixels, SkiaSharp.SKBitmap bitmap)
    {
        string? baseline = Environment.GetEnvironmentVariable("CMT06_PF_BASELINE");
        string? output = Environment.GetEnvironmentVariable("CMT06_PF_OUTPUT");
        if (output is not null)
        {
            Directory.CreateDirectory(output);
            File.WriteAllBytes(Path.Combine(output, key + ".rgba"), pixels);
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(output, key + ".png"), encoded.ToArray());
        }
        if (baseline is not null)
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(baseline, key + ".rgba")), pixels);
            log.WriteLine($"CMT06_PF_ORIGINAL_DELTA key={key} differentBytes=0 bytes={pixels.Length}");
        }
        log.WriteLine($"CMT06_PF_PIXELS key={key} sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels))}");
    }

    [Theory]
    [InlineData(DotShapeType.Circle)]
    [InlineData(DotShapeType.Square)]
    [InlineData(DotShapeType.Diamond)]
    public void DotPrimaryPaintAndShapeMatchGuiForCloseAtFullAndClippedViewport(DotShapeType shape)
    {
        var day = new DateTime(2024, 1, 1);
        decimal[] closes = [100, 103, 99, 99, 105];
        CandleData[] source = closes.Select((close, i) =>
            new CandleData(day.AddDays(i), close + 3, close + 4, close - 1, close, 10)).ToArray();
        var coreSource = source.Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        var settings = new GlobalChartSettings
        {
            DotUpColor = "#FF0088", DotDownColor = "#8844FF", DotNaturalColor = "#187BC0",
            DotBaseRadius = 8, DotShape = shape, DotPriceType = PriceType.High,
        };
        var spec = ChartTypeRenderContract.Resolve(ChartType.Dot, null, settings);
        var appearance = spec.DotAppearance!;
        Assert.Equal(spec.StyleKey, ChartTypeRenderContract.Resolve(ChartType.Dot, null,
            settings with { DotPriceType = PriceType.Close }).StyleKey);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 10_000_000);
        using var guiRenderer = new DotChartRenderer();
        foreach (int firstBar in new[] { 0, 1 })
        {
            int count = source.Length - firstBar;
            using var series = ChartTypeSeriesBuilder.Build(spec, source, firstBar, count, budget);
            Assert.Equal(firstBar == 0 ? (decimal?)null : closes[firstBar - 1], series.PrecedingDotClose);
            Assert.Equal(closes.Skip(firstBar), series.Candles.Select(c => c.Close));
            var snapshot = new ChartDataSnapshot(coreCandles: coreSource, startIndex: firstBar, count: count, allCandles: coreSource, chartType: ChartType.Dot);
            Assert.Equal(count, snapshot.Candles.Count);
            foreach (int spacing in new[] { 2, 40 })
            {
                const int left = 20, top = 20, height = 160;
                int width = spacing * count;
                var plot = new AiChartPlotTransform(left, top, width, height, 80, 120, count);
                var transform = new PnfTestTransform(plot, timeOverride: time => time == DateTime.MinValue
                    ? left : plot.CenterXPx((time - day).Days - firstBar) - spacing / 2d);
                var config = new DotChartRenderConfig
                {
                    Transform = transform, ChartType = ChartType.Dot, DotShape = shape,
                    DotPriceType = PriceType.Close, DotBaseRadius = appearance.BaseRadius,
                    DotUpColor = appearance.Up, DotDownColor = appearance.Down, DotNaturalColor = appearance.Neutral,
                };
                var points = series.Candles.Select((c, i) => new AiChartBarPosition(i, c.Timestamp,
                    plot.CenterXPx(i), plot.YPx(c.Open), plot.YPx(c.High), plot.YPx(c.Low), plot.YPx(c.Close))).ToArray();
                using var gui = new global::SkiaSharp.SKBitmap(width + left * 2, height + top * 2,
                    global::SkiaSharp.SKColorType.Rgba8888, global::SkiaSharp.SKAlphaType.Premul);
                using var typed = new global::SkiaSharp.SKBitmap(width + left * 2, height + top * 2,
                    global::SkiaSharp.SKColorType.Rgba8888, global::SkiaSharp.SKAlphaType.Premul);
                using (var canvas = new global::SkiaSharp.SKCanvas(gui))
                {
                    canvas.Clear(global::SkiaSharp.SKColors.White);
                    guiRenderer.Render(canvas, new global::Avalonia.Rect(left, top, width, height), snapshot, config);
                }
                using (var canvas = new global::SkiaSharp.SKCanvas(typed))
                using (var fill = new global::SkiaSharp.SKPaint())
                {
                    canvas.Clear(global::SkiaSharp.SKColors.White);
                    TypedPrimarySeriesRenderer.Instance.Draw(canvas, new PrimarySeriesRenderContext
                    {
                        Candles = series.Candles, Bars = points, Transform = plot, TypedSeries = series,
                        Panel = new AiChartPanelRect(AiChartPanelKind.Price, top, top + height),
                        Palette = ChartRenderPalette.FromAiRecognitionV1(AiChartBackground.White),
                        BodyWidthPx = 1, FillPaint = fill,
                    });
                }
                byte[] expected = gui.Bytes, actual = typed.Bytes;
                int differences = expected.Zip(actual, (a, b) => a == b ? 0 : 1).Sum();
                log.WriteLine($"shape={shape}; start={firstBar}; step={spacing}; precedingClose={series.PrecedingDotClose}; radius={DotPrimaryGeometry.CalculateRadius(appearance.BaseRadius, spacing)}; byteDelta={differences}; bytes={actual.Length}");
                Assert.Equal(0, differences);
                if (FrozenDotGui.Value is { } baseline)
                {
                    byte[] original = RenderFrozenDotGui(baseline, coreSource, firstBar, count, transform, config,
                        left, top, width, height);
                    int originalDelta = original.Zip(expected, (a, b) => a == b ? 0 : 1).Sum();
                    log.WriteLine($"frozenGuiDelta={originalDelta}; frozenGuiMvid={baseline.ManifestModule.ModuleVersionId}");
                    Assert.Equal(0, originalDelta);
                }
                if (spacing == 40)
                {
                    // Fixture directions are neutral/up/down/neutral/up; the first clipped bar is still up.
                    IndicatorColor[] colors = [appearance.Neutral, appearance.Up, appearance.Down, appearance.Neutral, appearance.Up];
                    for (int i = 0; i < points.Length; i++)
                    {
                        IndicatorColor expectedColor = colors[i + firstBar];
                        global::SkiaSharp.SKColor actualColor = typed.GetPixel((int)points[i].XPx, (int)points[i].CloseYPx);
                        Assert.Equal(new global::SkiaSharp.SKColor(expectedColor.R, expectedColor.G, expectedColor.B, expectedColor.A), actualColor);
                    }
                }
            }
        }
        Assert.Equal(0, budget.CurrentReservedBytes);
    }

    private static readonly Lazy<System.Reflection.Assembly?> FrozenDotGui = new(() =>
    {
        string? path = Environment.GetEnvironmentVariable("CMT06_DOT_GUI_BASELINE_DLL");
        if (path is null) return null;
        using (var stream = File.OpenRead(path))
        {
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            Assert.Equal("384863542A3F27618195F016F8185CD8FE3144413115CC20638C30AD995EF15A", sha);
        }
        var loadContext = new System.Runtime.Loader.AssemblyLoadContext("CMT06-FrozenGui", isCollectible: false);
        return loadContext.LoadFromAssemblyPath(Path.GetFullPath(path));
    });

    private static byte[] RenderFrozenDotGui(System.Reflection.Assembly assembly, CoreCandleData[] allSource,
        int firstBar, int count, PnfTestTransform transform, DotChartRenderConfig config, int left, int top, int width, int height)
    {
        const string prefix = "StockAnalyzer.Avalonia.Views.Chart.";
        Type rendererType = assembly.GetType(prefix + "Renderers.DotChartRenderer", throwOnError: true)!;
        Type snapshotType = assembly.GetType(prefix + "ChartDataSnapshot", throwOnError: true)!;
        Type configType = assembly.GetType(prefix + "Renderers.DotChartRenderConfig", throwOnError: true)!;
        var constructor = snapshotType.GetConstructors().Single(ctor => ctor.GetParameters()[0].Name == "coreCandles");
        var args = constructor.GetParameters().Select(p => p.Name switch
        {
            "coreCandles" or "allCandles" => allSource,
            "startIndex" => (object)firstBar,
            "count" => count,
            "chartType" => ChartType.Dot,
            _ => p.DefaultValue,
        }).ToArray();
        var snapshot = constructor.Invoke(args);
        object frozenConfig = Activator.CreateInstance(configType)!;
        void Set(string property, object value) => configType.GetProperty(property)!.SetValue(frozenConfig, value);

        var transformProperty = configType.GetProperty("Transform")!;
        var proxy = (FrozenDotCoordinateProxy)System.Reflection.DispatchProxy.Create(
            transformProperty.PropertyType, typeof(FrozenDotCoordinateProxy));
        proxy.Map = (time, value) => transform.ChartToScreen(new StockAnalyzer.Avalonia.Drawing.ChartPoint(time, value));
        Set("Transform", proxy);
        Set("ChartType", ChartType.Dot);
        Set("DotShape", config.DotShape);
        Set("DotPriceType", config.DotPriceType);
        Set("DotBaseRadius", config.DotBaseRadius);
        Set("DotUpColor", config.DotUpColor);
        Set("DotDownColor", config.DotDownColor);
        Set("DotNaturalColor", config.DotNaturalColor);

        using var bitmap = new global::SkiaSharp.SKBitmap(width + left * 2, height + top * 2,
            global::SkiaSharp.SKColorType.Rgba8888, global::SkiaSharp.SKAlphaType.Premul);
        using var canvas = new global::SkiaSharp.SKCanvas(bitmap);
        using var renderer = (IDisposable)Activator.CreateInstance(rendererType)!;
        canvas.Clear(global::SkiaSharp.SKColors.White);
        rendererType.GetMethod("Render")!.Invoke(renderer,
            [canvas, new global::Avalonia.Rect(left, top, width, height), snapshot, frozenConfig]);
        return bitmap.Bytes;
    }

    public class FrozenDotCoordinateProxy : System.Reflection.DispatchProxy
    {
        public Func<DateTime, decimal, global::Avalonia.Point> Map { get; set; } = null!;

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method?.Name != "ChartToScreen" || args?[0] is not { } point)
                throw new NotSupportedException("Unexpected frozen Dot coordinate operation: " + method?.Name);
            Type type = point.GetType();
            return Map((DateTime)type.GetProperty("Time")!.GetValue(point)!,
                (decimal)type.GetProperty("Price")!.GetValue(point)!);
        }
    }

    [Theory]
    [InlineData(3.25f)]
    [InlineData(8f)]
    public void KagiPrimaryPaintMatchesGuiPixelsAtEqualEffectiveCoordinates(float thickness)
    {
        var start = new DateTime(2024, 1, 1);
        decimal[] prices = [100, 103, 98, 97, 104, 100, 110, 96, 108];
        CandleData[] source = prices.Select((price, i) =>
            new CandleData(start.AddDays(i), price, price, price, price, 0)).ToArray();
        var settings = new GlobalChartSettings
        {
            KagiReversalMode = ChartSizingMode.Fixed, KagiReversalAmount = 2,
            KagiBullishColor = "#FF0088", KagiBearishColor = "#8844FF", KagiLineThickness = thickness,
        };
        var spec = ChartTypeRenderContract.Resolve(ChartType.Kagi, null, settings);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 10_000_000);
        using var series = ChartTypeSeriesBuilder.Build(spec, source, 0, source.Length, budget);
        var columns = series.Columns!;
        var appearance = spec.KagiAppearance!;
        Assert.Contains(true, series.Yang!);
        Assert.Contains(false, series.Yang!);
        Assert.Contains(series.Candles, candle => candle.Close < candle.Open);
        Assert.Contains(series.Candles, candle => candle.Close > candle.Open);
        Assert.True(columns.Distinct().Count() < columns.Length);
        const int left = 20, top = 20, width = 360, height = 210;
        var plot = new AiChartPlotTransform(left, top, width, height, 90, 120, columns[^1] - columns[0] + 1);
        var points = series.Candles.Select((c, i) => new AiChartBarPosition(i, c.Timestamp,
            AiChartPlotTransform.Snap(TypedPrimarySeriesRenderer.ProjectIndex(i, series, plot)), plot.YPx(c.Open),
            plot.YPx(c.High), plot.YPx(c.Low), plot.YPx(c.Close))).ToArray();
        var xByColumn = columns.Distinct().ToDictionary(col => col, col => points[Array.IndexOf(columns, col)].XPx);
        var transform = new PnfTestTransform(plot, col => xByColumn[col]);
        var snapshot = new ChartDataSnapshot(candles: series.Candles.Select(c =>
            new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray(),
            chartType: ChartType.Kagi, kagiColumnMap: columns);
        var config = new KagiRenderConfig
        {
            Transform = transform, ChartType = ChartType.Kagi, RenderScaling = 1,
            KagiBullishColor = appearance.BullishColor, KagiBearishColor = appearance.BearishColor,
            KagiLineThickness = thickness,
        };
        using var gui = new global::SkiaSharp.SKBitmap(width + left * 2, height + top * 2,
            global::SkiaSharp.SKColorType.Rgba8888, global::SkiaSharp.SKAlphaType.Premul);
        using var typed = new global::SkiaSharp.SKBitmap(width + left * 2, height + top * 2,
            global::SkiaSharp.SKColorType.Rgba8888, global::SkiaSharp.SKAlphaType.Premul);
        using (var guiRenderer = new KagiRenderer())
        using (var guiCanvas = new global::SkiaSharp.SKCanvas(gui))
        {
            guiCanvas.Clear(global::SkiaSharp.SKColors.White);
            guiRenderer.Render(guiCanvas, new global::Avalonia.Rect(left, top, width, height), snapshot, config);
        }
        using (var typedCanvas = new global::SkiaSharp.SKCanvas(typed))
        using (var fill = new global::SkiaSharp.SKPaint())
        {
            typedCanvas.Clear(global::SkiaSharp.SKColors.White);
            TypedPrimarySeriesRenderer.Instance.Draw(typedCanvas, new PrimarySeriesRenderContext
            {
                Candles = series.Candles, Bars = points, Transform = plot, TypedSeries = series,
                Panel = new AiChartPanelRect(AiChartPanelKind.Price, top, top + height),
                Palette = ChartRenderPalette.FromAiRecognitionV1(AiChartBackground.White),
                BodyWidthPx = 1, FillPaint = fill,
            });
        }
        byte[] expected = gui.Bytes, actual = typed.Bytes;
        int differences = expected.Zip(actual, (a, b) => a == b ? 0 : 1).Sum();
        log.WriteLine($"input={string.Join(',', prices)}; segments={series.Candles.Count}; columns={string.Join(',', columns)}; yin={thickness}; yang={thickness + 1f}; bytes={actual.Length}; differentBytes={differences}");
        Assert.Equal(0, differences);
    }

    private sealed class PnfTestTransform(AiChartPlotTransform plot, Func<int, double>? xOverride = null,
        Func<DateTime, double>? timeOverride = null)
        : StockAnalyzer.Avalonia.Drawing.ICoordinateTransform
    {
        public global::Avalonia.Point ChartToScreen(StockAnalyzer.Avalonia.Drawing.ChartPoint p) =>
            new((timeOverride?.Invoke(p.Time) ?? xOverride?.Invoke((int)p.Time.Ticks)
                ?? plot.CenterXPx((int)p.Time.Ticks)) - plot.PlotLeftPx, plot.YPx(p.Price) - plot.PlotTopPx);
        public double ScaleX => plot.BarSpacingPx;
        public double GetXFromIndex(double index) => plot.CenterXPx(index) - plot.PlotLeftPx;
        public double GetYFromPrice(decimal price) => plot.YPx(price) - plot.PlotTopPx;
        public double CanvasWidth => plot.PlotWidthPx;
        public double CanvasHeight => plot.PlotHeightPx;
        public global::Avalonia.Rect ScreenRect => new(0, 0, CanvasWidth, CanvasHeight);
        public double ViewportX => 0;
        public double ViewportWidth => CanvasWidth;
        public PriceScaleType PriceScale => PriceScaleType.Linear;
        public StockAnalyzer.Avalonia.Drawing.TransformMetadata Metadata => default;
        public IReadOnlyList<DateTime>? TimeMap => null;
        public void SetTimeMap(IReadOnlyList<DateTime> timeMap) => throw new NotSupportedException();
        public void UpdateRange(DateTime minTime, DateTime maxTime, decimal minPrice, decimal maxPrice, double? width = null, double? height = null) => throw new NotSupportedException();
        public StockAnalyzer.Avalonia.Drawing.ChartPoint ScreenToChart(global::Avalonia.Point p) => throw new NotSupportedException();
        public global::Avalonia.Point NumericToScreen(double x, double y) => throw new NotSupportedException();
        public (double x, double y) ScreenToNumeric(global::Avalonia.Point p) => throw new NotSupportedException();
    }


    [Fact]
    public async Task PnfSnapshot_FreezesDedicatedColorsFromAcceptedGeneration()
    {
        var dispatcher = new QueuedChartPublication();
        using var data = new DeferredStartupData();
        using var vm = new ChartViewModel(data, new DialogService(),
            new ChartStrategyFactory(new IChartStrategy[] { new PointAndFigureChartStrategy() }),
            new MockStockAnalyzerSettings(), new TimeFrameManager(data), null!, new ThemeManager(),
            new MockChartSettingsManager(), dispatcher, null, new AnalysisPipelineService(),
            messenger: new StrongReferenceMessenger());
        vm.ChartType = ChartType.PointAndFigure;
        vm.PnfSizingMode = ChartSizingMode.Fixed;
        vm.PnfBoxSize = 5m;
        vm.PnfReversal = 3;
        vm.PnfBullishColor = HsvData.FromHtmlSafe("#FF0088");
        vm.PnfBearishColor = HsvData.FromHtmlSafe("#8844FF");
        var source = new[] { 100m, 120m, 100m, 130m }.Select((p, i) =>
            new CoreCandleData(new DateTime(2024, 1, 1).AddDays(i), p, p, p, p, 10)).ToArray();
        vm.Candles = source;
        (await dispatcher.TakeAsync())();
        var coordinator = new ChartDataCoordinator();
        coordinator.UpdateSnapshot(vm, new global::Avalonia.Rect(0, 0, 900, 550), suppressMessages: true);
        var snapshot = vm.CurrentSnapshot!;
        var generation = snapshot.TypedExportGeneration!;
        Assert.NotNull(generation);
        Assert.Same(source, generation.SourceIdentity);
        Assert.Same(vm.PnfDataAdapter, generation.Adapter);
        var frozen = generation.Spec.PnfAppearance!;
        Assert.NotNull(frozen);
        Assert.Equal(IndicatorColor.FromRgb(255, 0, 136), frozen.BullishColor);
        Assert.Equal(IndicatorColor.FromRgb(136, 68, 255), frozen.BearishColor);
        vm.PnfBullishColor = HsvData.FromHtmlSafe("#001122");
        Assert.Same(frozen, snapshot.TypedExportGeneration!.Spec.PnfAppearance);
        var settings = new GlobalChartSettings { PnfBullishColor = "#00FF00", PnfBearishColor = "#FF0000" };
        using var profile = ChartRenderProfile.CreateUserSettings(new ChartAppearanceSnapshot(settings,
            AppThemeMode.Dark, ThemeColors.Dark, new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        var service = new ChartImageExportService();
        foreach (var dimensions in new[] { (900, 550), (750, 460) })
        {
            var result = service.RenderTypedChartImage(snapshot, 0, source.Length,
                new(Array.Empty<CandleData>(), dimensions.Item1, dimensions.Item2, AiChartBackground.White, false), profile, budget);
            Assert.Equal(frozen, result.TypedSeries!.EffectiveParameters.PnfAppearance);
            Assert.Equal(5m, result.TypedSeries.EffectiveSize);
            Assert.Equal(0, budget.CurrentReservedBytes);
            log.WriteLine($"CMT06_PF_SNAPSHOT size={dimensions} generation={generation.Generation} source={source.Length} elements={result.TypedSeries.ElementCount} colors={frozen.StyleKey} reserved=0");
        }
    }

    [Fact]
    public async Task GuiPriorityGeneration_DropsDelayedOldAdapter_ExportsAcceptedInputs()
    {
        var dispatcher = new QueuedChartPublication();
        using var data = new DeferredStartupData();
        using var vm = new ChartViewModel(data, new DialogService(),
            new ChartStrategyFactory(new IChartStrategy[] { new RenkoChartStrategy() }),
            new MockStockAnalyzerSettings(), new TimeFrameManager(data), null!,
            new ThemeManager(), new MockChartSettingsManager(), dispatcher, null, new AnalysisPipelineService(),
            messenger: new StrongReferenceMessenger());
        DateTime day = new(2024, 1, 1);
        static CoreCandleData[] Bars(DateTime first, params decimal[] values) =>
            values.Select((p, i) => new CoreCandleData(first.AddDays(i), p, p, p, p, 10)).ToArray();
        vm.ChartType = ChartType.Renko;
        vm.RenkoSizingMode = ChartSizingMode.Fixed;
        vm.RenkoReversal = 2;
        vm.RenkoBrickSize = 10m;
        vm.Candles = Bars(day, 100m, 120m, 100m);
        Action old = await dispatcher.TakeAsync();

        vm.RenkoBrickSize = 5m;
        IReadOnlyList<CoreCandleData> acceptedSource = ImmutableArray.CreateRange(Bars(day, 200m, 212m, 208m));
        vm.Candles = acceptedSource;
        Action newest = await dispatcher.TakeAsync();
        newest();
        var acceptedAdapter = vm.RenkoDataAdapter;
        Assert.NotNull(acceptedAdapter);
        var generation = vm.GetTypedBlockExportGeneration(ChartType.Renko, acceptedAdapter);
        Assert.NotNull(generation);
        Assert.Equal(5m, generation!.EffectiveSize);
        Assert.Equal(5m, generation.StrategyParameters!.ManualSize);
        Assert.Same(acceptedSource, generation.SourceIdentity);
        Assert.Same(acceptedSource, generation.Source);
        Assert.IsType<ImmutableArray<CoreCandleData>>(generation.Source);

        old();
        Assert.Same(acceptedAdapter, vm.RenkoDataAdapter);
        Assert.Same(generation, vm.GetTypedBlockExportGeneration(ChartType.Renko, vm.RenkoDataAdapter));

        var coordinator = new ChartDataCoordinator();
        coordinator.UpdateSnapshot(vm, new global::Avalonia.Rect(0, 0, 900, 550), suppressMessages: true);
        var snapshot = vm.CurrentSnapshot!;
        Assert.Same(generation, snapshot.TypedExportGeneration);
        var appearance = new ChartAppearanceSnapshot(new GlobalChartSettings(), AppThemeMode.Dark, ThemeColors.Dark,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>());
        using var profile = ChartRenderProfile.CreateUserSettings(appearance, includeHeader: false);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        var export = new ChartImageExportService();
        var viewportSize = new AiChartImageRequest(Array.Empty<CandleData>(), 900, 550, AiChartBackground.White, false);
        var first = export.RenderTypedChartImage(snapshot, 0, 3, viewportSize, profile, budget);
        var resized = export.RenderTypedChartImage(snapshot, 0, 3, viewportSize with { WidthPx = 750, HeightPx = 460 }, profile, budget);
        Assert.Equal(900, first.WidthPx);
        Assert.Equal(750, resized.WidthPx);
        Assert.Equal(first.TypedSeries!.EffectiveParameters, resized.TypedSeries!.EffectiveParameters);
        // Source/provenance is invariant; actual image pixels properly change with the output dimensions.
        Assert.Equal(first.TypedSeries.Sources.Select(x => x with { XPx = null, YPx = null }).ToArray(),
            resized.TypedSeries.Sources.Select(x => x with { XPx = null, YPx = null }).ToArray());
        Assert.NotNull(first.TypedSeries.Sources[0].XPx);
        Assert.NotNull(resized.TypedSeries.Sources[0].XPx);
        Assert.NotEqual(first.TypedSeries.Sources[0].XPx, resized.TypedSeries.Sources[0].XPx);
        Assert.Equal(5m, resized.TypedSeries.EffectiveSize);
        Assert.Equal(0, budget.CurrentReservedBytes);
    }

    [Fact]
    public async Task GuiDialog_OptInSavesCapturedViewport_AndRejectsUnsupportedOrStale()
    {
        // Raster-only preview; no application, visual tree, window, or input automation.
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        static async Task WaitForPreviewAsync(ExportChartImageDialogViewModel dialog)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (dialog.IsLoadingPreview) await Task.Delay(10, timeout.Token);
        }
        var dispatcher = new QueuedChartPublication();
        using var data = new DeferredStartupData();
        var theme = new ThemeManager();
        var settings = new MockChartSettingsManager();
        using var vm = new ChartViewModel(data, new DialogService(),
            new ChartStrategyFactory(new IChartStrategy[] { new RenkoChartStrategy() }),
            new MockStockAnalyzerSettings(), new TimeFrameManager(data), null!,
            theme, new MockChartSettingsManager(), dispatcher, null, new AnalysisPipelineService(),
            messenger: new StrongReferenceMessenger());
        vm.ChartType = ChartType.Renko;
        vm.RenkoSizingMode = ChartSizingMode.Fixed;
        vm.RenkoBrickSize = 5m;
        vm.RenkoReversal = 2;
        var day = new DateTime(2024, 1, 1);
        vm.Candles = new[] { 100m, 120m, 104m, 125m }.Select((p, i) =>
            new CoreCandleData(day.AddDays(i), p, p, p, p, 10)).ToArray();
        (await dispatcher.TakeAsync())();
        var coordinator = new ChartDataCoordinator();
        var bounds = new global::Avalonia.Rect(0, 0, 900, 550);
        coordinator.UpdateSnapshot(vm, bounds, suppressMessages: true);
        var snapshot = vm.CurrentSnapshot!;
        Assert.NotNull(snapshot.TypedExportGeneration);
        var layout = ChartLayoutService.CreateLayout(bounds, ChartType.Renko);
        var transform = ChartExportTransformHelper.CreateExportTransform(layout, snapshot, ChartType.Renko,
            vm.Candles, false, true, vm.PriceScale);
        var chartProfile = ChartTypeProfileRegistry.Get(ChartType.Renko);
        var config = chartProfile.CreateRenderConfig(vm, vm.CurrentPrice,
            snapshot.StartIndex, snapshot.VisibleCandleCount, new StockAnalyzer.Core.Models.Point(0, 0), transform, 1.0);
        var dialogService = new DelayedConfirmationDialog();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        var service = new ChartImageExportService();
        string root = Directory.CreateTempSubdirectory("cmt06-dialog-").FullName;
        ExportChartImageDialogViewModel Open() => new(snapshot, layout, transform, vm.ObjectManager,
            chartProfile.CreateRenderer(), config, ChartType.Renko, new RulerRenderer(), theme, service,
            dialogService, symbol: "FIX", timeframe: "Daily", chartSettingsManager: settings,
            typedResourceBudget: budget);
        try
        {
            using var dialog = Open();
            Assert.False(dialog.ExportUsingCurrentChartType);
            dialog.SaveDirectory = root;
            dialog.SelectedSizeMode = ChartExportSizeMode.CurrentWindow;
            dialog.SelectedFormat = ImageExportFormat.Png;
            dialog.IncludeIndicators = false;
            dialog.IncludeVisualHeader = false;
            dialog.EmbedFileMetadata = false;
            dialog.FileName = "legacy";
            await dialog.SaveCommand.ExecuteAsync(null);
            byte[] legacyBytes = await File.ReadAllBytesAsync(Path.Combine(root, "legacy.png"));
            using var legacy = SkiaSharp.SKBitmap.Decode(legacyBytes);
            Assert.NotNull(legacy);

            dialog.ExportUsingCurrentChartType = true;
            await WaitForPreviewAsync(dialog);
            Assert.True(dialog.PreviewImage is not null, dialog.StatusMessage);
            Assert.Equal(480, dialog.PreviewImage!.PixelSize.Width);
            dialog.FileName = "typed";
            await dialog.SaveCommand.ExecuteAsync(null);
            string typedPath = Path.Combine(root, "typed.png");
            Assert.True(File.Exists(typedPath), $"Status={dialog.StatusMessage}; target={dialog.SelectedTargetMode}; format={dialog.SelectedFormat}; crosshair={dialog.IncludeCrosshair}; indicators={dialog.IncludeIndicators}; drawings={vm.ObjectManager.Count}; price={snapshot.PriceScale}; typed={snapshot.TypedExportGeneration!.CanPublish?.Invoke()}; lifetime={snapshot.TypedExportGeneration.Lifetime.IsCancellationRequested}; counts={snapshot.Candles.Count}/{snapshot.AllCandles?.Count} start={snapshot.StartIndex}");
            byte[] typed = await File.ReadAllBytesAsync(typedPath);
            using var current = SkiaSharp.SKBitmap.Decode(typed);
            Assert.NotNull(current);
            Assert.Equal((legacy.Width, legacy.Height), (current.Width, current.Height));
            var appearance = new ChartAppearanceSnapshot(new GlobalChartSettings(),
                dialog.SelectedTheme?.Mode ?? AppThemeMode.Dark, dialog.SelectedTheme?.Colors ?? theme.CurrentTheme,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>());
            using var profile = ChartRenderProfile.CreateUserSettings(appearance, includeHeader: false);
            var direct = service.RenderTypedChartImage(snapshot, 0, snapshot.TypedExportGeneration!.SourceCount,
                new(Array.Empty<CandleData>(), current.Width, current.Height, AiChartBackground.White, false),
                profile, budget, useSnapshotViewport: true);
            Assert.Equal(snapshot.Candles.Count, direct.TypedSeries!.VisibleCount);
            Assert.Equal(snapshot.StartIndex, direct.TypedSeries.VisibleStart);
            Assert.Equal(direct.Png, typed);
            log.WriteLine($"CMT06_DIALOG preview={dialog.PreviewImage.PixelSize}; OFF={legacy.Width}x{legacy.Height} ON={current.Width}x{current.Height} viewport={direct.TypedSeries.VisibleCount} first={snapshot.StartIndex} raw={snapshot.TypedExportGeneration.SourceCount}");

            dialog.SelectedSizeMode = ChartExportSizeMode.Custom;
            dialog.CustomSizingMode = ChartExportCustomSizingMode.Free;
            dialog.CustomWidth = 750;
            dialog.CustomHeight = 460;
            dialog.FileName = "reflow";
            await dialog.SaveCommand.ExecuteAsync(null);
            string reflowPath = Path.Combine(root, "reflow.png");
            Assert.True(File.Exists(reflowPath), dialog.StatusMessage);
            using var reflow = SkiaSharp.SKBitmap.Decode(reflowPath);
            Assert.NotNull(reflow);
            Assert.Equal((750, 460), (reflow.Width, reflow.Height));

            dialog.SelectedTargetMode = ChartExportTargetMode.AllActiveIndicators;
            dialog.FileName = "forbidden";
            await dialog.SaveCommand.ExecuteAsync(null);
            Assert.NotEmpty(dialog.StatusMessage);
            Assert.False(File.Exists(Path.Combine(root, "forbidden.png")));
            dialog.SelectedTargetMode = ChartExportTargetMode.FullChart;

            dialog.FileName = "typed";
            Task overwrite = dialog.SaveCommand.ExecuteAsync(null);
            await dialogService.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            dialog.ExportUsingCurrentChartType = false;
            Assert.Null(dialog.PreviewImage);
            dialogService.Reply.SetResult(true);
            await overwrite;
            Assert.Equal(typed, await File.ReadAllBytesAsync(typedPath));
            await WaitForPreviewAsync(dialog);
            Assert.NotNull(dialog.PreviewImage);
            dialog.SelectedSizeMode = ChartExportSizeMode.CurrentWindow;
            dialog.FileName = "legacy-again";
            await dialog.SaveCommand.ExecuteAsync(null);
            Assert.Equal(legacyBytes, await File.ReadAllBytesAsync(Path.Combine(root, "legacy-again.png")));

            using var reopened = Open();
            Assert.False(reopened.ExportUsingCurrentChartType);
            Assert.DoesNotContain("ExportUsingCurrentChartType", JsonSerializer.Serialize(settings.Current), StringComparison.Ordinal);
            dialog.ExportUsingCurrentChartType = true;
            vm.Candles = new[] { 300m, 320m }.Select((p, i) =>
                new CoreCandleData(day.AddDays(i), p, p, p, p, 10)).ToArray();
            dialog.FileName = "stale";
            await dialog.SaveCommand.ExecuteAsync(null);
            Assert.NotEmpty(dialog.StatusMessage);
            Assert.False(File.Exists(Path.Combine(root, "stale.png")));
            log.WriteLine($"CMT06_DIALOG reflow={reflow.Width}x{reflow.Height} refusedFiles=0 overwrittenBytes=0 reopened={reopened.ExportUsingCurrentChartType} legacyDelta=0 typedDirectDelta=0");
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(root)) File.Delete(file);
            Directory.Delete(root);
        }
    }

    [Fact]
    public void GuiBorrowedSource_WaitsForTypedBudget_AndRechecksGenerationAndCancellation()
    {
        var day = new DateTime(2024, 1, 1);
        var bars = new[] { 100m, 120m, 100m }.Select((p, i) =>
            new CoreCandleData(day.AddDays(i), p, p, p, p, 10)).ToArray();
        var source = new BorrowedSource(bars);
        var spec = ChartTypeRenderContract.Resolve(ChartType.Renko,
            new ChartTypeParameterOverrides(Reversal: 2),
            new GlobalChartSettings { RenkoSizingMode = ChartSizingMode.Fixed, RenkoBrickSize = 10m });
        bool current = true;
        var generation = new TypedChartExportGeneration(spec, source) { CanPublish = () => current };
        var snapshot = new ChartDataSnapshot(coreCandles: bars, typedExportGeneration: generation);
        using var refused = new ResourceBudgetCoordinator(explicitCeilingBytes: 1);
        var limit = Assert.Throws<AiChartRenderException>(() =>
            ChartExportTransformHelper.CreateTypedExportSeries(snapshot, 0, bars.Length, refused, default));
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, limit.ErrorCode);
        Assert.Equal(0, source.Reads);
        Assert.Equal(0, refused.CurrentReservedBytes);

        using var accepted = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        source.OnRead = _ => Assert.True(accepted.CurrentReservedBytes >= bars.Length * IntPtr.Size);
        using (var series = ChartExportTransformHelper.CreateTypedExportSeries(snapshot, 0, bars.Length, accepted, default))
        {
            Assert.Equal(new[] { 120m }, series.Candles.Select(x => x.Close).ToArray());
            Assert.Equal(6, source.Reads); // capture plus identity/content recheck; the builder now has its own refs.
        }
        Assert.Equal(0, accepted.CurrentReservedBytes);

        using var cts = new CancellationTokenSource();
        int started = source.Reads;
        source.OnRead = _ => cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ChartExportTransformHelper.CreateTypedExportSeries(snapshot, 0, bars.Length, accepted, cts.Token));
        Assert.Equal(1, source.Reads - started);
        Assert.Equal(0, accepted.CurrentReservedBytes);

        source.OnRead = _ => current = false;
        Assert.Throws<InvalidOperationException>(() =>
            ChartExportTransformHelper.CreateTypedExportSeries(snapshot, 0, bars.Length, accepted, default));
        started = source.Reads;
        Assert.Throws<InvalidOperationException>(() =>
            ChartExportTransformHelper.CreateTypedExportSeries(snapshot, 0, bars.Length, accepted, default));
        Assert.Equal(started, source.Reads);
        Assert.Equal(0, accepted.CurrentReservedBytes);
        log.WriteLine($"CMT06_CAPTURE refusedReads=0 admittedReads=6 canceledReads=1 staleAdditionalReads=0 reservedAfter={accepted.CurrentReservedBytes}");
    }

    private sealed class BorrowedSource(CoreCandleData[] items) : IReadOnlyList<CoreCandleData>
    {
        public int Reads { get; private set; }
        public Action<int>? OnRead { get; set; }
        public int Count => items.Length;
        public CoreCandleData this[int i]
        {
            get
            {
                Reads++;
                OnRead?.Invoke(i);
                return items[i];
            }
        }
        public IEnumerator<CoreCandleData> GetEnumerator() => ((IEnumerable<CoreCandleData>)items).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class DelayedConfirmationDialog : DialogService, IDialogService
    {
        public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<bool> IDialogService.ShowConfirmationAsync(string title, string message)
        {
            Entered.TrySetResult(true);
            return Reply.Task;
        }
    }

    private sealed class DeferredStartupData : IDataService, IDisposable
    {
        private readonly TaskCompletionSource<IReadOnlyList<CandleData>> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100) => _completion.Task;
        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame,
            int count, bool includePartialBar, CancellationToken cancellationToken = default) => _completion.Task.WaitAsync(cancellationToken);
        public void Dispose() => _completion.TrySetResult(Array.Empty<CandleData>());
    }

    private sealed class QueuedChartPublication : IDispatcherService
    {
        private readonly ConcurrentQueue<Action> _callbacks = new();
        private readonly SemaphoreSlim _available = new(0);
        public void Post(Action action) => action();
        public void Post<T>(Action<T> action, T state)
        {
            if (state is ITuple tuple && tuple.Length >= 3 && tuple[2] is ChartStrategyResult)
            {
                _callbacks.Enqueue(() => action(state));
                _available.Release();
            }
            else action(state);
        }
        public async Task<Action> TakeAsync()
        {
            if (!await _available.WaitAsync(TimeSpan.FromSeconds(10)) || !_callbacks.TryDequeue(out Action? queued))
                throw new TimeoutException("Chart strategy result did not reach publication.");
            return queued;
        }
        public Task PostAsync(Func<Task> action) => action();
        public Task PostAsync<T>(Func<T, Task> action, T state) => action(state);
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
    }

    [Theory]
    [InlineData("Kagi", "Index")]
    [InlineData("ReverseWatch", "XY")]
    public async Task TypedCoordinates_NoUniformFalsehood_AndOnlyNewOutputGetsBatchMetadata(string type, string axis)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(140, "msft");
        string outputDir = Path.Combine(fixture.Root, "ChartExports");
        var config = new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build();
        using var runtime = McpServerComposition.Create(config, new LogSink(new StringWriter()),
            enableChartExport: true, chartExportsDirectory: outputDir);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "MSFT",
            Enumerable.Range(0, 140).Select(i => (100m + (i % 20 < 10 ? i % 20 : 20 - i % 20))).ToList());

        string parameters = type == "Kagi" ? ""","parameters":{"sizingMode":"Fixed","size":1}""" : string.Empty;
        string options = "\"style\":\"UserSettings\",\"chartType\":\"" + type + "\"" + parameters +
            ",\"barCount\":40,\"width\":900,\"height\":550";
        using JsonDocument render = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
            "{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\"," + options + "}"))!;
        Assert.False(McpTestSupport.IsError(render), McpTestSupport.Structured(render).GetRawText());
        JsonElement single = McpTestSupport.Structured(render);
        Assert.Equal(axis, single.GetProperty("axisKind").GetString());
        Assert.False(single.GetProperty("axes").TryGetProperty("barSpacingPx", out _));
        Assert.False(single.GetProperty("axes").TryGetProperty("firstBarCenterXPx", out _));
        JsonElement first = single.GetProperty("sourceMap")[0];
        Assert.True(first.TryGetProperty("xPx", out var xPx));
        if (type == "Kagi") Assert.True(first.TryGetProperty("columnIndex", out _));
        else Assert.True(first.TryGetProperty("xValue", out _));
        string exportArgs = "{\"symbols\":[\"MSFT\"],\"timeFrames\":[\"D1\"],\"exportSubdir\":\"typed_audit\"," + options + "}";
        using JsonDocument created = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_export_chart_images", exportArgs))!;
        Assert.False(McpTestSupport.IsError(created), McpTestSupport.Structured(created).GetRawText());
        JsonElement batch = McpTestSupport.Structured(created);
        Assert.Equal(1, batch.GetProperty("succeeded").GetInt32());
        JsonElement item = batch.GetProperty("renderedCharts")[0];
        Assert.Equal(axis, item.GetProperty("axisKind").GetString());
        Assert.Equal(single.GetProperty("elementCount").GetInt32(), item.GetProperty("elementCount").GetInt32());
        Assert.Equal(single.GetProperty("sourceMap").GetRawText(), item.GetProperty("sourceMap").GetRawText());
        string key = item.GetProperty("relativeKey").GetString()!;
        Assert.True(File.Exists(Path.Combine(outputDir, key.Replace('/', Path.DirectorySeparatorChar))));
        using JsonDocument skipped = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_export_chart_images", exportArgs))!;
        Assert.Equal(0, McpTestSupport.Structured(skipped).GetProperty("renderedCharts").GetArrayLength());

        log.WriteLine($"type={type}; axis={axis}; elements={item.GetProperty("elementCount")}; first xPx={xPx}; relativeKey={key}");
        log.WriteLine(first.GetRawText());

        var cli = new List<string>
        {
            "--export-charts", "--symbols", "MSFT", "--timeframes", "D1", "--style", "UserSettings",
            "--chart-type", type, "--bar-count", "40", "--width", "900", "--height", "550",
            "--export-subdir", "typed_cli",
        };
        if (type == "Kagi")
        {
            cli.Add("--parameters");
            cli.Add("""{"sizingMode":"Fixed","size":1}""");
        }
        var command = Assert.IsType<McpCommand.ExportCharts>(McpCommandLine.Parse(cli.ToArray()).Command);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = await ChartExportCliRunner.RunWithConfigurationAsync(command.Options, config, stdout, stderr,
            writeGatewayOverride: new FileChartExportWriteGateway(outputDir, FileChartExportWriteGateway.MaxManifestBytes));
        Assert.True(exit == McpCommandLine.ExitOk, stdout + stderr.ToString());
        using JsonDocument cliResult = JsonDocument.Parse(stdout.ToString());
        JsonElement cliItem = cliResult.RootElement.GetProperty("renderedCharts")[0];
        Assert.Equal(axis, cliItem.GetProperty("axisKind").GetString());
        Assert.Equal(item.GetProperty("sourceMap").GetRawText(), cliItem.GetProperty("sourceMap").GetRawText());
        Assert.True(File.Exists(Path.Combine(outputDir, cliItem.GetProperty("relativeKey").GetString()!.Replace('/', Path.DirectorySeparatorChar))));
        log.WriteLine($"CLI exit={exit}; axis={axis}; elements={cliItem.GetProperty("elementCount")}");
        log.WriteLine(cliItem.GetProperty("sourceMap")[0].GetRawText());
    }

    [Fact]
    public void TypedComparisonAdmission_RefusesOrCancelsWithoutHoldingAReservation()
    {
        using var refused = new ResourceBudgetCoordinator(explicitCeilingBytes: 1);
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode,
            Assert.Throws<AiChartRenderException>(() => ChartImageToolSupport.AdmitTypedComparison(refused, 60, 2, default)).ErrorCode);
        Assert.Throws<OperationCanceledException>(() => ChartImageToolSupport.AdmitTypedComparison(refused, 60, 2, new CancellationToken(true)));
        Assert.Equal(0L, refused.CurrentReservedBytes);
        using var accepted = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000_000);
        using (ChartImageToolSupport.AdmitTypedComparison(accepted, 60, 2, default))
            Assert.True(accepted.CurrentReservedBytes > 0);
        Assert.Equal(0L, accepted.CurrentReservedBytes);
    }

    [Fact]
    public async Task ChartType_TlbBoundaries_AndLegacyNullDiscriminator()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(120, "msft");
        using var runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build(),
            new LogSink(new StringWriter()));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        const string shared = """{"symbol":"MSFT","timeFrame":"D1","style":"UserSettings","barCount":25,"width":900,"height":550""";
        async Task<JsonDocument> CallAsync(string suffix)
            => (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image", shared + suffix + "}"))!;

        using var legacy = await CallAsync("");
        using var absent = await CallAsync(",\"chartType\":null");
        Assert.Equal(McpTestSupport.Structured(legacy).GetRawText(), McpTestSupport.Structured(absent).GetRawText());
        using var invisible = await CallAsync(",\"chartType\":\"Invisible\"");
        Assert.False(McpTestSupport.IsError(invisible), McpTestSupport.Structured(invisible).GetRawText());
        Assert.Equal("Time", McpTestSupport.Structured(invisible).GetProperty("axisKind").GetString());
        foreach (int value in new[] { 1, 20 })
        {
            using var result = await CallAsync(",\"chartType\":\"ThreeLineBreak\",\"parameters\":{\"lineCount\":" + value + "}");
            Assert.False(McpTestSupport.IsError(result), McpTestSupport.Structured(result).GetRawText());
            Assert.Equal(value, McpTestSupport.Structured(result).GetProperty("effectiveParameters").GetProperty("lineCount").GetInt32());
            Assert.Equal("Index", McpTestSupport.Structured(result).GetProperty("axisKind").GetString());
        }
        using var conflict = await CallAsync(",\"chartType\":\"Candlestick\",\"seriesType\":\"Candlestick\"");
        using var outside = await CallAsync(",\"chartType\":\"ThreeLineBreak\",\"parameters\":{\"lineCount\":21}");
        Assert.True(McpTestSupport.IsError(conflict));
        Assert.True(McpTestSupport.IsError(outside));
    }

    [Theory]
    [InlineData(0.49f, false)]
    [InlineData(ChartSettingsConstants.MinBlockChartLineThickness, true)]
    [InlineData(ChartSettingsConstants.MaxBlockChartLineThickness, true)]
    [InlineData(11f, false)]
    public async Task KagiTypedSettingsRejectOutOfRangeThicknessBeforeLegacySanitizing(float thickness, bool valid)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(2, "msft");
        string path = Path.Combine(fixture.Root, FileReadOnlyChartAppearanceSource.ChartSettingsFileName);
        string json = JsonSerializer.Serialize(new { KagiLineThickness = thickness });
        await File.WriteAllTextAsync(path, json);
        var source = new FileReadOnlyChartAppearanceSource(path,
            Path.Combine(fixture.Root, FileReadOnlyChartAppearanceSource.ThemeFileName),
            Path.Combine(fixture.Root, FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName),
            trustedRootDirectory: fixture.Root);
        ChartAppearanceSnapshot legacy = await source.LoadSnapshotAsync();
        Assert.Equal(Math.Clamp(thickness, ChartSettingsConstants.MinBlockChartLineThickness,
            ChartSettingsConstants.MaxBlockChartLineThickness), legacy.ChartSettings.KagiLineThickness);
        if (valid)
        {
            ChartAppearanceSnapshot strict = await source.LoadTypedSnapshotAsync(ChartType.Kagi);
            Assert.Equal(thickness, strict.ChartSettings.KagiLineThickness);
            Assert.Equal(thickness, ChartTypeRenderContract.Resolve(ChartType.Kagi, null, strict.ChartSettings)
                .KagiAppearance!.LineThickness);
        }
        else
        {
            var error = await Assert.ThrowsAsync<DataUnavailableException>(() => source.LoadTypedSnapshotAsync(ChartType.Kagi));
            Assert.Equal(nameof(GlobalChartSettings.KagiLineThickness),
                Assert.IsType<ArgumentOutOfRangeException>(error.InnerException).ParamName);
            Assert.NotNull(await source.LoadTypedSnapshotAsync(ChartType.Candlestick));
        }
        Assert.Equal(json, await File.ReadAllTextAsync(path));
        log.WriteLine(FormattableString.Invariant(
            $"saved={thickness}; strict={(valid ? "accepted" : "rejected")}; legacy={legacy.ChartSettings.KagiLineThickness}; sourceUnchanged=true"));
    }

    [Fact]
    public async Task FrozenAiProfileRejectsAllExplicitTypesBeforeOutputAndTreatsNullAsOmitted()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(60, "msft");
        string outputDir = Path.Combine(fixture.Root, "Cmt06FrozenProfile");
        var config = new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build();
        using var runtime = McpServerComposition.Create(config, new LogSink(new StringWriter()),
            enableChartExport: true, chartExportsDirectory: outputDir);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        const string settings = "\"style\":\"AiRecognitionV1\",\"barCount\":30,\"width\":900,\"height\":550";
        string singleArgs = "{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\"," + settings;
        string batchArgs = "{\"symbols\":[\"MSFT\"],\"timeFrames\":[\"D1\"],\"exportSubdir\":\"profile_matrix\"," + settings;
        var types = Enum.GetValues<ChartType>();
        Assert.Equal(13, types.Length);
        foreach (ChartType type in types)
        {
            string suffix = ",\"chartType\":\"" + type + "\"}";
            using var single = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image", singleArgs + suffix))!;
            using var batch = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_export_chart_images", batchArgs + suffix))!;
            Assert.True(McpTestSupport.IsError(single));
            Assert.True(McpTestSupport.IsError(batch));
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(single));
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(batch));
            Assert.Contains("UserSettings", McpTestSupport.Structured(single).GetRawText());
            Assert.Contains("UserSettings", McpTestSupport.Structured(batch).GetRawText());
            Assert.Single(McpTestSupport.Result(single).GetProperty("content").EnumerateArray());
            log.WriteLine($"type={type}; single={McpTestSupport.Structured(single).GetRawText()}; batch={McpTestSupport.Structured(batch).GetRawText()}");
        }
        Assert.True(!Directory.Exists(outputDir) || !Directory.EnumerateFiles(outputDir, "*", SearchOption.AllDirectories).Any());

        using var omitted = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image", singleArgs + "}"))!;
        using var explicitNull = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image", singleArgs + ",\"chartType\":null}"))!;
        Assert.False(McpTestSupport.IsError(omitted), McpTestSupport.Structured(omitted).GetRawText());
        Assert.False(McpTestSupport.IsError(explicitNull), McpTestSupport.Structured(explicitNull).GetRawText());
        Assert.Equal(McpTestSupport.Structured(omitted).GetRawText(), McpTestSupport.Structured(explicitNull).GetRawText());
        byte[] expectedPng = McpTestSupport.Result(omitted).GetProperty("content")[1].GetProperty("data").GetBytesFromBase64();
        byte[] actualPng = McpTestSupport.Result(explicitNull).GetProperty("content")[1].GetProperty("data").GetBytesFromBase64();
        Assert.Equal(expectedPng, actualPng);
        log.WriteLine($"allTypes={types.Length}; refusals={types.Length * 2}; outputFiles=0; nullAndOmittedStructuredDelta=0; pngBytes={actualPng.Length}; pngDelta=0");
    }
    [Fact]
    public async Task RelativePerformance_RenderLoadsSavedSecondaryAndRespectsExplicitCutoff()
    {
        const int sourceCount = 140, changeInWindow = 115, changeAfterCutoff = 135;
        const string cutoff = "2024-05-09";
        var primary = Enumerable.Repeat(100m, sourceCount).ToArray();
        var baselineSecondary = Enumerable.Repeat(200m, sourceCount).ToArray();
        var inWindow = (decimal[])baselineSecondary.Clone();
        inWindow[changeInWindow] = 240m;
        var afterCutoff = (decimal[])baselineSecondary.Clone();
        afterCutoff[changeAfterCutoff] = 1000m;

        async Task<(byte[] Png, decimal Min, decimal Max)> Render(decimal[] secondary)
        {
            // A new data tree and runtime per run prevent stale loader/cache data from masking a change.
            using var fixture = ReadOnlyDataTreeFixture.Create(sourceCount, "msft", "aapl");
            ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "MSFT", primary);
            ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "AAPL", secondary);
            string chartPath = Path.Combine(fixture.Root, FileReadOnlyChartAppearanceSource.ChartSettingsFileName);
            string settingsJson = JsonSerializer.Serialize(new
            {
                ComparisonTargets = new[] { "AAPL" },
                RelativePerformanceMode = ComparisonMode.Performance,
            });
            await File.WriteAllTextAsync(chartPath, settingsJson);
            var source = new FileReadOnlyChartAppearanceSource(chartPath,
                Path.Combine(fixture.Root, FileReadOnlyChartAppearanceSource.ThemeFileName),
                Path.Combine(fixture.Root, FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName),
                trustedRootDirectory: fixture.Root);
            using var runtime = McpServerComposition.Create(
                new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build(),
                new LogSink(new StringWriter()), chartAppearanceSource: source);
            await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

            string arguments = $$"""{"symbol":"MSFT","timeFrame":"D1","style":"UserSettings","chartType":"RelativePerformance","barCount":30,"width":900,"height":550,"includeHeader":false,"endDate":"{{cutoff}}"}""";
            using var reply = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image", arguments))!;
            JsonElement result = McpTestSupport.Structured(reply);
            Assert.False(McpTestSupport.IsError(reply), result.GetRawText());
            Assert.Equal("Time", result.GetProperty("axisKind").GetString());
            Assert.Equal(130, result.GetProperty("sourceBarCount").GetInt32());
            Assert.Equal(30, result.GetProperty("barCountDrawn").GetInt32());
            var sources = result.GetProperty("sourceMap").EnumerateArray().ToArray();
            Assert.Equal(Enumerable.Range(100, 30), sources.Select(x => x.GetProperty("sourceIndex").GetInt32()));
            Assert.Equal(cutoff, sources[^1].GetProperty("sourceDate").GetString());
            Assert.Equal(settingsJson, await File.ReadAllTextAsync(chartPath));

            JsonElement axes = result.GetProperty("axes");
            byte[] png = McpTestSupport.Result(reply).GetProperty("content")[1].GetProperty("data").GetBytesFromBase64();
            return (png, axes.GetProperty("priceMin").GetDecimal(), axes.GetProperty("priceMax").GetDecimal());
        }

        var baseline = await Render(baselineSecondary);
        var causal = await Render(inWindow);
        var future = await Render(afterCutoff);
        foreach (var (label, actual) in new[] { ("baseline", baseline), ("causal", causal), ("future-only", future) })
        {
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(actual.Png));
            log.WriteLine(FormattableString.Invariant($"{label}: axes=[{actual.Min},{actual.Max}]; pngBytes={actual.Png.Length}; sha256={sha}"));
        }

        // Absolute 0.05 pad for a flat zero series; otherwise 5% of the [0,+20] percentage span.
        Assert.Equal((-0.05m, 0.05m), (baseline.Min, baseline.Max));
        Assert.Equal((-1m, 21m), (causal.Min, causal.Max));
        Assert.False(baseline.Png.AsSpan().SequenceEqual(causal.Png));
        Assert.Equal((baseline.Min, baseline.Max), (future.Min, future.Max));
        Assert.Equal(baseline.Png, future.Png);
    }

    [Fact]
    public async Task RelativePerformance_CliLoadsSavedSecondaryAndRespectsExplicitCutoff()
    {
        const int sourceCount = 140, inWindowIndex = 115, afterCutoffIndex = 135;
        const string cutoff = "2024-05-09";
        var primary = Enumerable.Repeat(100m, sourceCount).ToArray();
        var secondary = Enumerable.Repeat(200m, sourceCount).ToArray();
        var inWindow = (decimal[])secondary.Clone();
        inWindow[inWindowIndex] = 240m;
        var afterCutoff = (decimal[])secondary.Clone();
        afterCutoff[afterCutoffIndex] = 1000m;
        string[] comparisonTargets = ["AAPL"];

        var command = Assert.IsType<McpCommand.ExportCharts>(McpCommandLine.Parse([
            "--export-charts", "--symbols", "MSFT", "--timeframes", "D1", "--style", "UserSettings",
            "--chart-type", "RelativePerformance", "--bar-count", "30", "--width", "900", "--height", "550",
            "--end-date", cutoff, "--no-header", "--export-subdir", "session"
        ]).Command);

        async Task<(byte[] Png, global::SkiaSharp.SKColor[] Pixels)> Export(decimal[] targetClose)
        {
            // Separate data/output trees keep the real file gateway and caches isolated by scenario.
            using var fixture = ReadOnlyDataTreeFixture.Create(sourceCount, "msft", "aapl");
            ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "MSFT", primary);
            ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "AAPL", targetClose);
            string chartPath = Path.Combine(fixture.Root, FileReadOnlyChartAppearanceSource.ChartSettingsFileName);
            string settingsJson = JsonSerializer.Serialize(new
            {
                ComparisonTargets = comparisonTargets,
                RelativePerformanceMode = ComparisonMode.Performance,
            });
            await File.WriteAllTextAsync(chartPath, settingsJson);
            var source = new FileReadOnlyChartAppearanceSource(chartPath,
                Path.Combine(fixture.Root, FileReadOnlyChartAppearanceSource.ThemeFileName),
                Path.Combine(fixture.Root, FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName),
                trustedRootDirectory: fixture.Root);
            string outputDir = Path.Combine(fixture.Root, "Cmt06RelativePerformanceCli");
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exit = await ChartExportCliRunner.RunWithConfigurationAsync(command.Options,
                new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build(),
                stdout, stderr, writeGatewayOverride: new FileChartExportWriteGateway(outputDir, FileChartExportWriteGateway.MaxManifestBytes),
                appearanceSourceOverride: source);
            Assert.True(exit == McpCommandLine.ExitOk, stdout.ToString() + stderr.ToString());

            using JsonDocument report = JsonDocument.Parse(stdout.ToString());
            Assert.Equal(1, report.RootElement.GetProperty("succeeded").GetInt32());
            JsonElement item = Assert.Single(report.RootElement.GetProperty("renderedCharts").EnumerateArray());
            Assert.Equal("Time", item.GetProperty("axisKind").GetString());
            Assert.Equal(130, item.GetProperty("sourceBarCount").GetInt32());
            Assert.Equal(30, item.GetProperty("visibleCount").GetInt32());
            var map = item.GetProperty("sourceMap").EnumerateArray().ToArray();
            Assert.Equal(Enumerable.Range(100, 30), map.Select(x => x.GetProperty("sourceIndex").GetInt32()));
            Assert.Equal(cutoff, map[^1].GetProperty("sourceDate").GetString());
            Assert.Equal(settingsJson, await File.ReadAllTextAsync(chartPath));

            string relative = item.GetProperty("relativeKey").GetString()!;
            Assert.False(Path.IsPathRooted(relative));
            string imagePath = Path.GetFullPath(Path.Combine(outputDir, relative));
            Assert.StartsWith(outputDir + Path.DirectorySeparatorChar, imagePath, StringComparison.Ordinal);
            byte[] png = await File.ReadAllBytesAsync(imagePath);
            using var bitmap = global::SkiaSharp.SKBitmap.Decode(png);
            Assert.NotNull(bitmap);
            Assert.Equal(900, bitmap.Width);
            Assert.Equal(550, bitmap.Height);
            return (png, bitmap.Pixels);
        }

        var baseline = await Export(secondary);
        var causal = await Export(inWindow);
        var future = await Export(afterCutoff);
        int PixelDifference(global::SkiaSharp.SKColor[] actual)
        {
            Assert.Equal(baseline.Pixels.Length, actual.Length);
            int different = 0;
            for (int i = 0; i < actual.Length; i++)
            {
                if (!baseline.Pixels[i].Equals(actual[i])) different++;
            }
            return different;
        }
        int causalDelta = PixelDifference(causal.Pixels);
        int futureDelta = PixelDifference(future.Pixels);
        foreach (var (label, png, delta) in new[] { ("baseline", baseline.Png, 0),
            ("causal", causal.Png, causalDelta), ("future-only", future.Png, futureDelta) })
        {
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png));
            var metadata = PngMetadataEncoder.ReadItxtMetadata(png);
            Assert.Equal("MSFT", metadata["Symbol"]);
            Assert.Equal(cutoff, metadata["DataAsOf"]);
            string creation = metadata["Creation Time"];
            Assert.True(DateTime.TryParseExact(creation, "O", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out DateTime created) && created.Kind == DateTimeKind.Utc);
            log.WriteLine($"{label}: pixels={baseline.Pixels.Length}; pixelDelta={delta}; pngBytes={png.Length}; sha256={sha}; creation={creation}; dataAsOf={metadata["DataAsOf"]}");
        }

        // Atomic export embeds GeneratedAt in PNG metadata. All other iTXt fields still agree when only post-cutoff data changes.
        static KeyValuePair<string, string>[] StableMetadata(byte[] png) => PngMetadataEncoder.ReadItxtMetadata(png)
            .Where(pair => pair.Key != "Creation Time").OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        Assert.Equal(StableMetadata(baseline.Png), StableMetadata(future.Png));
        Assert.True(causalDelta > 0, "Changing an admitted saved-secondary bar must change the real CLI image.");
        Assert.Equal(0, futureDelta);
    }

    [Theory]
    [InlineData("Candlestick", "Time")]
    [InlineData("HeikinAshi", "Time")]
    [InlineData("Line", "Time")]
    [InlineData("Area", "Time")]
    [InlineData("Dot", "Time")]
    [InlineData("OHLCBar", "Time")]
    [InlineData("Renko", "Index")]
    [InlineData("Kagi", "Index")]
    [InlineData("PointAndFigure", "Index")]
    [InlineData("ThreeLineBreak", "Index")]
    [InlineData("ReverseWatch", "XY")]
    [InlineData("RelativePerformance", "Time")]
    [InlineData("Invisible", "Time")]
    public async Task AllChartTypesConnectThroughActualRenderAndBatchAdapters(string type, string expectedAxis)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(160, "msft");
        string outputDir = Path.Combine(fixture.Root, "Cmt06TypedAdapter");
        var config = new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build();
        using var runtime = McpServerComposition.Create(config, new LogSink(new StringWriter()),
            enableChartExport: true, chartExportsDirectory: outputDir);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        const int count = 140, requested = 30;
        // A deterministic triangular series with nonzero ATR and recurrent reversals.
        var closes = Enumerable.Range(0, count).Select(i => 100m + (i % 20 < 10 ? i % 20 : 20 - i % 20)).ToArray();
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "MSFT", closes);
        const string cutoff = "2024-05-09"; // day 129, zero based; ten later bars exist.
        string parameters = type is "Renko" or "Kagi" or "PointAndFigure"
            ? ""","parameters":{"sizingMode":"Fixed","size":1}"""
            : string.Empty;
        string args = $"\"style\":\"UserSettings\",\"chartType\":\"{type}\",\"barCount\":{requested},\"width\":900,\"height\":550,\"endDate\":\"{cutoff}\"" + parameters;
        using var singleResponse = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
            "{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\"," + args + "}"))!;
        JsonElement single = McpTestSupport.Structured(singleResponse);
        Assert.False(McpTestSupport.IsError(singleResponse), single.GetRawText());
        Assert.Equal(expectedAxis, single.GetProperty("axisKind").GetString());
        Assert.Equal(130, single.GetProperty("sourceBarCount").GetInt32());
        Assert.Equal(requested, single.GetProperty("barCountDrawn").GetInt32());
        int visible = single.GetProperty("visibleCount").GetInt32();
        Assert.InRange(visible, 1, single.GetProperty("elementCount").GetInt32());
        JsonElement sourceMap = single.GetProperty("sourceMap");
        Assert.NotEmpty(sourceMap.EnumerateArray());
        foreach (JsonElement entry in sourceMap.EnumerateArray())
        {
            Assert.InRange(entry.GetProperty("sourceIndex").GetInt32(), 0, 129);
            Assert.True(string.CompareOrdinal(entry.GetProperty("sourceDate").GetString(), cutoff) <= 0);
        }

        byte[] png = McpTestSupport.Result(singleResponse).GetProperty("content")[1].GetProperty("data").GetBytesFromBase64();
        using var bitmap = global::SkiaSharp.SKBitmap.Decode(png);
        Assert.Equal(900, bitmap.Width);
        Assert.Equal(550, bitmap.Height);
        if (expectedAxis == "XY" || type == "Kagi")
        {
            Assert.False(single.GetProperty("axes").TryGetProperty("barSpacingPx", out _));
        }

        using var batchResponse = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_export_chart_images",
            "{\"symbols\":[\"MSFT\"],\"timeFrames\":[\"D1\"],\"exportSubdir\":\"matrix\"," + args + "}"))!;
        JsonElement batch = McpTestSupport.Structured(batchResponse);
        Assert.False(McpTestSupport.IsError(batchResponse), batch.GetRawText());
        Assert.Equal(1, batch.GetProperty("succeeded").GetInt32());
        JsonElement item = batch.GetProperty("renderedCharts")[0];
        Assert.Equal(expectedAxis, item.GetProperty("axisKind").GetString());
        Assert.Equal(single.GetProperty("elementCount").GetInt32(), item.GetProperty("elementCount").GetInt32());
        Assert.Equal(sourceMap.GetRawText(), item.GetProperty("sourceMap").GetRawText());
        string key = item.GetProperty("relativeKey").GetString()!;
        using var final = global::SkiaSharp.SKBitmap.Decode(Path.Combine(outputDir, key.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(bitmap.Width, final.Width);
        Assert.Equal(bitmap.Height, final.Height);
        var cli = new List<string>
        {
            "--export-charts", "--symbols", "MSFT", "--timeframes", "D1", "--style", "UserSettings",
            "--chart-type", type, "--bar-count", "30", "--width", "900", "--height", "550",
            "--end-date", cutoff, "--export-subdir", "matrix_cli",
        };
        if (type is "Renko" or "Kagi" or "PointAndFigure")
        {
            cli.Add("--parameters");
            cli.Add("""{"sizingMode":"Fixed","size":1}""");
        }
        var command = Assert.IsType<McpCommand.ExportCharts>(McpCommandLine.Parse(cli.ToArray()).Command);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = await ChartExportCliRunner.RunWithConfigurationAsync(command.Options, config, stdout, stderr,
            writeGatewayOverride: new FileChartExportWriteGateway(outputDir, FileChartExportWriteGateway.MaxManifestBytes));
        Assert.True(exit == McpCommandLine.ExitOk, stdout + stderr.ToString());
        using JsonDocument cliResult = JsonDocument.Parse(stdout.ToString());
        Assert.Equal(1, cliResult.RootElement.GetProperty("succeeded").GetInt32());
        JsonElement cliItem = cliResult.RootElement.GetProperty("renderedCharts")[0];
        Assert.Equal(expectedAxis, cliItem.GetProperty("axisKind").GetString());
        Assert.Equal(item.GetProperty("elementCount").GetInt32(), cliItem.GetProperty("elementCount").GetInt32());
        Assert.Equal(sourceMap.GetRawText(), cliItem.GetProperty("sourceMap").GetRawText());
        string cliKey = cliItem.GetProperty("relativeKey").GetString()!;
        using var cliBitmap = global::SkiaSharp.SKBitmap.Decode(Path.Combine(outputDir, cliKey.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(final.Width, cliBitmap.Width);
        Assert.Equal(final.Height, cliBitmap.Height);

        log.WriteLine($"type={type} axis={expectedAxis} bars={single.GetProperty("sourceBarCount").GetInt32()} visible={visible} end={cutoff} sourceMapDelta=0 png={final.Width}x{final.Height} CLI exit={exit} cliSourceMapDelta=0 cliPng={cliBitmap.Width}x{cliBitmap.Height}");
    }

    [Theory]
    [InlineData("Candlestick")]
    [InlineData("HeikinAshi")]
    [InlineData("OHLCBar")]
    [InlineData("Line")]
    [InlineData("Area")]
    [InlineData("Dot")]
    [InlineData("Invisible")]
    [InlineData("Renko")]
    [InlineData("Kagi")]
    [InlineData("PointAndFigure")]
    [InlineData("ThreeLineBreak")]
    [InlineData("ReverseWatch")]
    public async Task AllTwelvePriceNativeChartTypes_SupportHorizontalLines(string type)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(160, "msft");
        var config = new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build();
        using var runtime = McpServerComposition.Create(config, new LogSink(new StringWriter()));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        var closes = Enumerable.Range(0, 140).Select(i => 100m + (i % 20 < 10 ? i % 20 : 20 - i % 20)).ToArray();
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "MSFT", closes);
        string parameters = type is "Renko" or "Kagi" or "PointAndFigure"
            ? ""","parameters":{"sizingMode":"Fixed","size":1}"""
            : string.Empty;
        string requestJson = $$"""
            {"symbol":"MSFT","timeFrame":"D1","style":"UserSettings","chartType":"{{type}}","barCount":30,"width":800,"height":500{{parameters}},
             "horizontalLines":[{"price":105,"label":"Pivot","lineStyle":"Dashed"},{"price":150,"label":"Target","outOfRange":"ExpandRange"}]}
            """;

        using JsonDocument resp = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image", requestJson))!;
        JsonElement structured = McpTestSupport.Structured(resp);
        Assert.False(McpTestSupport.IsError(resp), structured.GetRawText());
        JsonElement hLines = structured.GetProperty("horizontalLines");
        Assert.Equal(2, hLines.GetArrayLength());
        Assert.True(hLines[0].GetProperty("visible").GetBoolean());
        Assert.True(hLines[1].GetProperty("visible").GetBoolean());
        Assert.True(structured.GetProperty("axes").GetProperty("priceMax").GetDecimal() >= 150m);
    }

    [Fact]
    public async Task RelativePerformanceChartType_RejectsHorizontalLines()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(160, "msft");
        var config = new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build();
        using var runtime = McpServerComposition.Create(config, new LogSink(new StringWriter()));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument resp = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
            """{"symbol":"MSFT","timeFrame":"D1","style":"UserSettings","chartType":"RelativePerformance","horizontalLines":[{"price":105}]}"""))!;
        Assert.True(McpTestSupport.IsError(resp));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(resp));
    }
}
