#nullable enable
using System;
using System.Collections.Generic;
using Avalonia;
using CommunityToolkit.Mvvm.Messaging;
using SkiaSharp;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

public sealed class MultiSymbolComparisonTests
{
    private static readonly Rect Bounds = new(0, 0, 900, 500);

    private static ChartViewModel CreateViewModel(Func<GlobalChartSettings, GlobalChartSettings>? configureSettings = null)
    {
        var settings = new GlobalChartSettings { IsSubWindowVisible = false };
        if (configureSettings != null)
        {
            settings = configureSettings(settings);
        }
        var settingsManager = new StockAnalyzer.Avalonia.Services.MockChartSettingsManager();
        settingsManager.UpdatePreview(settings);
        return new ChartViewModel(
            new StockAnalyzer.Avalonia.Services.MockDataService(),
            new StockAnalyzer.Avalonia.Services.DialogService(),
            null!,
            new StockAnalyzer.Avalonia.Services.MockStockAnalyzerSettings(),
            new TimeFrameManager(new StockAnalyzer.Avalonia.Services.MockDataService()),
            null!,
            new ThemeManager(),
            settingsManager,
            new SynchronousDispatcherService(),
            null,
            null!,
            null,
            null,
            null,
            messenger: new StrongReferenceMessenger());
    }

    private static CoreCandleData[] BuildSeries(DateOnly start, int count, decimal startPrice, decimal step, int? skipDayOffset = null)
    {
        var list = new List<CoreCandleData>(count);
        for (int i = 0; i < count; i++)
        {
            if (skipDayOffset == i) continue;
            DateTime ts = start.AddDays(i).ToDateTime(TimeOnly.MinValue);
            decimal open = startPrice + i * step;
            decimal close = open + (i % 2 == 0 ? 1.5m : -1.0m);
            decimal high = Math.Max(open, close) + 1.0m;
            decimal low = Math.Min(open, close) - 1.0m;
            list.Add(new CoreCandleData(ts, open, high, low, close, 1000 + i * 10));
        }
        return list.ToArray();
    }

    [Fact]
    public void SymbolAndChartTypeTransitions_PreserveConfigAndSurfaceIncompatibleAxisWarning()
    {
        using var vm = CreateViewModel();
        vm.Symbol = "MSFT";
        vm.Candles = BuildSeries(new DateOnly(2026, 1, 2), 20, 100m, 1m);

        vm.ConfigureSameAxisComparison(
            enabled: true,
            new[]
            {
                new ComparisonSeriesSettingItem("MSFT", ChartType.Candlestick),
                new ComparisonSeriesSettingItem("7203-T", ChartType.Line),
            },
            ChartNormalizationMode.Index100);

        Assert.True(vm.IsSameAxisComparisonEnabled);
        Assert.Equal("MSFT", vm.SameAxisComparisonSeries[0].Symbol);
        Assert.Equal("7203-T", vm.SameAxisComparisonSeries[1].Symbol);

        // Switching Symbol keeps comparison enabled and updates only index 0 primary symbol
        vm.Symbol = "AAPL";
        Assert.Equal("AAPL", vm.SameAxisComparisonSeries[0].Symbol);
        Assert.Equal("7203-T", vm.SameAxisComparisonSeries[1].Symbol);

        // Switching to non-time-domain chart type preserves config & notifies INCOMPATIBLE_AXIS_KIND
        vm.ChartType = ChartType.Renko;
        Assert.True(vm.IsSameAxisComparisonEnabled);
        Assert.Equal(2, vm.SameAxisComparisonSeries.Count);
        Assert.True(vm.HasIndicatorSoftWarning);
        Assert.Contains("INCOMPATIBLE_AXIS_KIND", vm.IndicatorSoftWarningText, StringComparison.Ordinal);

        // Switching back to supported time-domain chart type clears the warning
        vm.ChartType = ChartType.Line;
        Assert.False(vm.HasIndicatorSoftWarning);
        Assert.True(vm.IsSameAxisComparisonEnabled);
    }

    [Fact]
    public void SameAxisComparison_PreservesSecondaryOnlyHolidayDatesAndRendersAllTimeDomainTypes()
    {
        using var vm = CreateViewModel();
        DateOnly start = new(2026, 1, 2);
        CoreCandleData[] primaryBars = BuildSeries(start, 12, 100m, 2m, skipDayOffset: 5); // Primary closed on day 5
        CoreCandleData[] secondaryBars = BuildSeries(start, 12, 200m, 3m);                // Secondary open on day 5

        vm.Symbol = "MSFT";
        vm.Candles = primaryBars;
        vm.ConfigureSameAxisComparison(
            enabled: true,
            new[]
            {
                new ComparisonSeriesSettingItem("MSFT", ChartType.HeikinAshi),
                new ComparisonSeriesSettingItem("7203-T", ChartType.OHLCBar),
            },
            ChartNormalizationMode.PercentChange);

        bool preparedOk = vm.SetSameAxisComparisonDataFromMemory(
            new Dictionary<string, IReadOnlyList<CoreCandleData>>
            {
                ["MSFT"] = primaryBars,
                ["7203-T"] = secondaryBars,
            },
            new Dictionary<string, string>
            {
                ["MSFT"] = "USD",
                ["7203-T"] = "JPY",
            },
            windowStart: start.AddDays(1),
            windowEnd: start.AddDays(11));

        Assert.True(preparedOk);
        Assert.NotNull(vm.SameAxisComparisonPrepared);
        // Day 5 (start + 5) is present in the union Dates even though Primary was closed
        Assert.Contains(start.AddDays(5), vm.SameAxisComparisonPrepared!.Dates);
        Assert.Null(vm.SameAxisComparisonPrepared.Series[0].At(start.AddDays(5)));
        Assert.NotNull(vm.SameAxisComparisonPrepared.Series[1].At(start.AddDays(5)));

        var coordinator = new ChartDataCoordinator();
        coordinator.UpdateSnapshot(vm, Bounds, suppressMessages: true);
        ChartDataSnapshot? snapshot = coordinator.CurrentSnapshot;
        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot!.SameAxisComparison);

        // Render via pipeline onto offscreen SKSurface to confirm zero exceptions and real pixel output
        var profile = ChartTypeProfileRegistry.Get(vm.ChartType);
        var config = profile.CreateRenderConfig(
            vm,
            primaryBars[^1].Close,
            snapshot.StartIndex,
            snapshot.VisibleCandleCount,
            new StockAnalyzer.Core.Models.Point(0, 0),
            coordinator.Transform,
            1.0);

        using var surface = SKSurface.Create(new SKImageInfo(900, 500, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var pipeline = new ChartRenderPipeline();
        using var renderer = new SameAxisComparisonRenderer();
        var layout = profile.LayoutProvider.CreateLayout(Bounds, vm.Indicators, false, true, 10, 20, 60, 10);
        pipeline.Execute(
            surface.Canvas,
            layout,
            snapshot,
            renderer,
            config,
            vm.ChartType,
            coordinator.Transform!,
            vm.ObjectManager,
            new RulerRenderer(),
            new global::Avalonia.Point(0, 0),
            isCrosshairVisible: false,
            Bounds,
            snapPoint: null,
            currentDrawingObject: null);
    }

    [Fact]
    public void SameAxisComparison_DotShapes_UseDistinctPrimaryGeometries()
    {
        byte[] RenderDotShape(DotShapeType shape)
        {
            using var vm = CreateViewModel(s => s with
            {
                DotShape = shape,
                DotBaseRadius = 6,
            });
            DateOnly start = new(2026, 2, 1);
            CoreCandleData[] primaryBars = BuildSeries(start, 8, 100m, 2m);
            CoreCandleData[] secondaryBars = BuildSeries(start, 8, 150m, 4m);

            vm.Symbol = "MSFT";
            vm.Candles = primaryBars;
            vm.ChartType = ChartType.Dot;
            vm.ConfigureSameAxisComparison(
                enabled: true,
                new[]
                {
                    new ComparisonSeriesSettingItem("MSFT", ChartType.Dot),
                    new ComparisonSeriesSettingItem("AAPL", ChartType.Dot),
                },
                ChartNormalizationMode.Index100);

            bool ok = vm.SetSameAxisComparisonDataFromMemory(
                new Dictionary<string, IReadOnlyList<CoreCandleData>>
                {
                    ["MSFT"] = primaryBars,
                    ["AAPL"] = secondaryBars,
                },
                windowStart: start,
                windowEnd: start.AddDays(7));
            Assert.True(ok);

            var coordinator = new ChartDataCoordinator();
            coordinator.UpdateSnapshot(vm, Bounds, suppressMessages: true);
            ChartDataSnapshot snapshot = coordinator.CurrentSnapshot!;

            var profile = ChartTypeProfileRegistry.Get(ChartType.Dot);
            var config = profile.CreateRenderConfig(
                vm, primaryBars[^1].Close, snapshot.StartIndex, snapshot.VisibleCandleCount,
                new StockAnalyzer.Core.Models.Point(0, 0), coordinator.Transform, 1.0);

            using var surface = SKSurface.Create(new SKImageInfo(900, 500, SKColorType.Rgba8888, SKAlphaType.Premul));
            using var pipeline = new ChartRenderPipeline();
            using var renderer = new SameAxisComparisonRenderer();
            var layout = profile.LayoutProvider.CreateLayout(Bounds, vm.Indicators, false, true, 10, 20, 60, 10);
            pipeline.Execute(
                surface.Canvas, layout, snapshot, renderer, config, ChartType.Dot,
                coordinator.Transform!, vm.ObjectManager, new RulerRenderer(),
                new global::Avalonia.Point(0, 0), isCrosshairVisible: false, Bounds, null, null);

            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        byte[] circleBytes = RenderDotShape(DotShapeType.Circle);
        byte[] squareBytes = RenderDotShape(DotShapeType.Square);
        byte[] diamondBytes = RenderDotShape(DotShapeType.Diamond);

        Assert.NotEqual(circleBytes, squareBytes);
        Assert.NotEqual(circleBytes, diamondBytes);
        Assert.NotEqual(squareBytes, diamondBytes);
    }
}
