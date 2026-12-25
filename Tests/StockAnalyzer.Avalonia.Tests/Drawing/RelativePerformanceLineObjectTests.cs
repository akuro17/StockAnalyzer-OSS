using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models;
using Xunit;
using Point = global::Avalonia.Point;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class RelativePerformanceLineObjectTests
{
    private static readonly DateTime BaseTime = new(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new ChartObjectJsonConverter(), new AvaloniaColorJsonConverter(), new JsonStringEnumConverter() }
    };

    private static List<CoreCandleData> MakeCandles(int count, decimal spikeAtZero = 100m)
    {
        var list = new List<CoreCandleData>(count);
        for (int i = 0; i < count; i++)
        {
            decimal close = i == 0 ? spikeAtZero : 100m + (i * 0.5m);
            list.Add(new CoreCandleData(BaseTime.AddDays(i), close, close + 1m, Math.Max(0.01m, close - 1m), close, 1000L));
        }

        return list;
    }

    [Fact]
    public void Registration_BehaviorCategoryEnumsAndLocales()
    {
        var behavior = DrawingToolBehaviorRegistry.GetBehavior(DrawingTool.RelativePerformanceLine);
        Assert.NotNull(behavior);
        Assert.Equal(1, behavior!.RequiredSteps);
        Assert.False(behavior.FinishesOnRelease);

        var cycles = DrawingToolCategoryService.GetCategories().Single(c => c.NameKey == "DrawCat_Cycles");
        Assert.Contains(cycles.Tools, t => t.Tool == DrawingTool.RelativePerformanceLine && t.NameKey == "DrawTool_RelativePerformanceLine");

        Assert.Equal(DrawingTool.RangeRegimeDiagnosticCard + 1, DrawingTool.RelativePerformanceLine);
        Assert.Equal(ChartObjectType.VectorPath + 1, ChartObjectType.RelativePerformanceLine);

        using var obj = new RelativePerformanceLineObject(new ChartPoint(BaseTime, 100m));
        Assert.Equal(ChartObjectType.RelativePerformanceLine, obj.Type);
        Assert.Same(typeof(RelativePerformanceLineObject), ChartObjectTypeRegistry.Resolve(nameof(RelativePerformanceLineObject)));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    public void LocaleKeys_ExistForToolAndParameters(string code)
    {
        string root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "StockAnalyzer.Avalonia", "Resources", "Locales", $"{code}.json")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        Assert.NotNull(root);
        using var stream = File.OpenRead(Path.Combine(root!, "StockAnalyzer.Avalonia", "Resources", "Locales", $"{code}.json"));
        JsonElement locale = JsonDocument.Parse(stream).RootElement;

        foreach (string key in new[]
        {
            "DrawTool_RelativePerformanceLine",
            "Param_DisplayMode",
            "Param_ShowPreLine",
            "Param_PreLinePeriodBars",
            "Param_ShowPostLine",
            "Param_PostLinePeriodBars",
            "Param_SelfLookbackPeriodBars",
            "Param_RateOfChangePeriodBars",
            "Param_BarDirection",
            "Enum_RelativePerformanceDisplayMode_Line",
            "Enum_RelativePerformanceDisplayMode_Bar",
            "Enum_RelativePerformanceBarDirection_Forward",
            "Enum_RelativePerformanceBarDirection_Backward"
        })
        {
            Assert.True(locale.TryGetProperty(key, out JsonElement val) && !string.IsNullOrWhiteSpace(val.GetString()), $"[{code}] missing {key}");
        }
    }

    [Fact]
    public void ComparisonSymbols_PresetApply_DeepCopiesAndNormalizes()
    {
        var preset = new RelativePerformanceLineObject(new ChartPoint(BaseTime, 100m))
        {
            DisplayMode = RelativePerformanceDisplayMode.Bar,
            BarDirection = RelativePerformanceBarDirection.Backward,
            RateOfChangePeriodBars = 15,
            ComparisonSymbols = new List<string> { " msft ", "NVDA", "msft" }
        };

        var target = new RelativePerformanceLineObject(new ChartPoint(BaseTime.AddDays(5), 110m));
        // Simulate DrawingToolPresetService property copy
        target.DisplayMode = preset.DisplayMode;
        target.BarDirection = preset.BarDirection;
        target.RateOfChangePeriodBars = preset.RateOfChangePeriodBars;
        target.ComparisonSymbols = preset.ComparisonSymbols;

        Assert.NotSame(preset.ComparisonSymbols, target.ComparisonSymbols);
        Assert.Equal(new[] { "MSFT", "NVDA" }, target.ComparisonSymbols);

        target.ComparisonSymbols.Add("AMZN");
        Assert.Equal(2, preset.ComparisonSymbols.Count);
    }

    [Fact]
    public void SerializationRoundTrip_PreservesAllParametersAndPoints()
    {
        using var original = new RelativePerformanceLineObject(new ChartPoint(BaseTime.AddDays(10), 125m))
        {
            DisplayMode = RelativePerformanceDisplayMode.Bar,
            ShowPreLine = false,
            PreLinePeriodBars = 30,
            ShowPostLine = true,
            PostLinePeriodBars = 45,
            SelfLookbackPeriodBars = 25,
            RateOfChangePeriodBars = 12,
            BarDirection = RelativePerformanceBarDirection.Backward,
            ComparisonSymbols = new List<string> { "MSFT", "NVDA" },
            StrokeStyle = DrawingStrokeStyle.Dash,
            Color = Colors.CornflowerBlue,
            Thickness = 2.5
        };

        string json = JsonSerializer.Serialize<IChartObject>(original, JsonOptions);
        using var restored = Assert.IsType<RelativePerformanceLineObject>(JsonSerializer.Deserialize<IChartObject>(json, JsonOptions));

        Assert.Equal(original.Points[0].Time, restored.Points[0].Time);
        Assert.Equal(RelativePerformanceDisplayMode.Bar, restored.DisplayMode);
        Assert.False(restored.ShowPreLine);
        Assert.Equal(30, restored.PreLinePeriodBars);
        Assert.True(restored.ShowPostLine);
        Assert.Equal(45, restored.PostLinePeriodBars);
        Assert.Equal(25, restored.SelfLookbackPeriodBars);
        Assert.Equal(12, restored.RateOfChangePeriodBars);
        Assert.Equal(RelativePerformanceBarDirection.Backward, restored.BarDirection);
        Assert.Equal(new[] { "MSFT", "NVDA" }, restored.ComparisonSymbols);
        Assert.Equal(DrawingStrokeStyle.Dash, restored.StrokeStyle);
    }

    [Fact]
    public void Render_LineAndBarModes_RenderPixelsAndSupportLogScaleAndHitTest()
    {
        var candles = MakeCandles(80);
        using var obj = new RelativePerformanceLineObject(new ChartPoint(BaseTime.AddDays(40), 120m))
        {
            PreLinePeriodBars = 15,
            PostLinePeriodBars = 15,
            SelfLookbackPeriodBars = 10,
            RateOfChangePeriodBars = 10
        };

        Assert.True(DeferredComputationRecalculator.TryRecalculate(obj, new DrawingCalculationContext(candles, Symbol: "AAPL")));
        Assert.True(obj.CachedResult.IsValid);

        // Log scale transform on main chart must not crash or alter independent linear % Y rendering
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 500)
        {
            PriceScale = PriceScaleType.Log,
            Metadata = new TransformMetadata(false, true, ChartType.Candlestick)
        };
        transform.UpdateRange(BaseTime, BaseTime.AddDays(79), 50m, 200m, 800, 500);

        using var bitmap = new SKBitmap(800, 500);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        canvas.ClipRect(new SKRect(0, 0, 800, 500));

        obj.Render(canvas, transform);
        Assert.Contains(bitmap.Pixels, p => p != SKColors.Black);

        Point anchorScreen = transform.ChartToScreen(obj.Points[0]);
        Assert.True(obj.HitTest(new Point(anchorScreen.X, 250), transform));
        Assert.False(obj.HitTest(new Point(anchorScreen.X + 40, 250), transform));

        // Switch to Bar mode and render descending bars
        obj.DisplayMode = RelativePerformanceDisplayMode.Bar;
        obj.Recalculate(candles, "AAPL");
        canvas.Clear(SKColors.Black);
        obj.Render(canvas, transform);
        Assert.Contains(bitmap.Pixels, p => p != SKColors.Black);
        Assert.NotEmpty(obj.GetCalculatedValues(BaseTime.AddDays(50)));
    }

    [Fact]
    public void Render_NonTimeBasedChart_DoesNotThrowAndDrawsVerticalAnchorSafely()
    {
        var candles = MakeCandles(30);
        using var obj = new RelativePerformanceLineObject(new ChartPoint(BaseTime.AddDays(10), 105m));
        obj.Recalculate(candles, "AAPL");

        var renkoTransform = new GenericCoordinateTransform(ChartAxisMode.Index, 600, 400)
        {
            PriceScale = PriceScaleType.Linear,
            Metadata = new TransformMetadata(false, true, ChartType.Renko)
        };
        renkoTransform.SetIndexRange(0, 30);
        renkoTransform.SetPriceRange(90m, 130m);

        using var bitmap = new SKBitmap(600, 400);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        canvas.ClipRect(new SKRect(0, 0, 600, 400));

        obj.Render(canvas, renkoTransform);
        Assert.Contains(bitmap.Pixels, p => p != SKColors.Black);
    }

    [Fact]
    public void Dispose_GuardsSubsequentRenderWithoutThrow()
    {
        var candles = MakeCandles(40);
        var obj = new RelativePerformanceLineObject(new ChartPoint(BaseTime.AddDays(20), 110m));
        obj.Recalculate(candles, "AAPL");

        var transform = new LinearCoordinateTransform(BaseTime, BaseTime.AddDays(39), 90m, 130m, 600, 400);
        using var bitmap = new SKBitmap(600, 400);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        canvas.ClipRect(new SKRect(0, 0, 600, 400));

        obj.Dispose();
        obj.Render(canvas, transform);
        Assert.All(bitmap.Pixels, p => Assert.Equal(SKColors.Black, p));
    }

    [Fact]
    public void DrawingEditCoordinator_UndoRedo_PreservesPrimarySymbolAndFiresSnapshotRestored()
    {
        var candles = MakeCandles(40);
        var key = new global::StockAnalyzer.Core.Models.Drawing.DrawingDocumentKey("AAPL", TimeframeType.Daily);
        var manager = new ChartObjectManager();
        var history = new global::StockAnalyzer.Avalonia.Services.Drawing.DrawingHistoryService(key);
        var session = new global::StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSession(key);
        using var coordinator = new global::StockAnalyzer.Avalonia.Services.Drawing.DrawingEditCoordinator(
            manager,
            history,
            session,
            candlesProvider: () => candles,
            symbolProvider: () => "AAPL");

        int restoredCount = 0;
        coordinator.SnapshotRestored += (_, _) => restoredCount++;

        var obj = new RelativePerformanceLineObject(new ChartPoint(BaseTime.AddDays(20), 110m))
        {
            SelfLookbackPeriodBars = 10
        };

        var addResult = coordinator.ExecuteEdit(global::StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Add, () => manager.AddObject(obj));
        Assert.True(addResult.IsSuccess);

        var editResult = coordinator.ExecuteEdit(global::StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.StyleChange, () =>
        {
            var current = Assert.IsType<RelativePerformanceLineObject>(manager.Objects.Single());
            current.SelfLookbackPeriodBars = 5;
        });
        Assert.True(editResult.IsSuccess);

        var undoResult = coordinator.Undo();
        Assert.True(undoResult.IsSuccess);
        var afterUndo = Assert.IsType<RelativePerformanceLineObject>(manager.Objects.Single());
        Assert.Equal(10, afterUndo.SelfLookbackPeriodBars);
        Assert.True(afterUndo.CachedResult.IsValid);
        Assert.Equal("AAPL", afterUndo.CachedResult.PrimarySymbol);
        Assert.Equal(1, restoredCount);

        var redoResult = coordinator.Redo();
        Assert.True(redoResult.IsSuccess);
        var afterRedo = Assert.IsType<RelativePerformanceLineObject>(manager.Objects.Single());
        Assert.Equal(5, afterRedo.SelfLookbackPeriodBars);
        Assert.True(afterRedo.CachedResult.IsValid);
        Assert.Equal("AAPL", afterRedo.CachedResult.PrimarySymbol);
        Assert.Equal(2, restoredCount);
    }
}
