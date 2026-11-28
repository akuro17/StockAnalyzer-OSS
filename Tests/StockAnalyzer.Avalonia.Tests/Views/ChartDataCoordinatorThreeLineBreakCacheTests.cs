using System;
using System.Linq;
using Avalonia;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Models;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// The Three Line Break blocks of the coordinator are a cache of the loaded candles. Whatever replaces the candles (another symbol, a refresh, a window that slides by one bar and keeps the
/// same count because the load is capped) the chart has to show the blocks of the candles that are loaded now, never the blocks of an earlier series.
/// </summary>
public class ChartDataCoordinatorThreeLineBreakCacheTests
{
    private const int CandleCount = 60;
    private const decimal ScaleOfOtherSymbol = 50m;
    private const decimal CrashClose = 40m;
    private const decimal ExpectedMinimumHighPrice = 1000m;

    private static readonly Rect ControlBounds = new(0, 0, 1200, 700);

    private static ChartViewModel CreateViewModel(CoreCandleData[] candles) => new()
    {
        Candles = candles,
        ChartType = ChartType.ThreeLineBreak,
    };

    private static CoreCandleData[] Scale(CoreCandleData[] source, decimal factor) => source
        .Select(c => new CoreCandleData(c.Timestamp, c.Open * factor, c.High * factor, c.Low * factor, c.Close * factor, c.Volume))
        .ToArray();

    private static ChartDataSnapshot Snapshot(ChartViewModel vm, ChartDataCoordinator coordinator)
    {
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        return coordinator.CurrentSnapshot;
    }

    private static void AssertBlocksBelongTo(ChartDataSnapshot snapshot, CoreCandleData[] candles)
    {
        var closes = candles.Select(c => c.Close).ToHashSet();
        Assert.NotNull(snapshot.AllCandles);
        Assert.NotEmpty(snapshot.AllCandles!);
        Assert.All(snapshot.AllCandles!, block =>
        {
            Assert.Contains(block.Open, closes);
            Assert.Contains(block.Close, closes);
        });
    }

    [Fact]
    public void SymbolSwitch_WithSameCandleCount_ShowsBlocksOfTheNewCandles()
    {
        var candlesA = SwingingCandles.Create(CandleCount);
        var candlesB = Scale(candlesA, ScaleOfOtherSymbol);
        var vm = CreateViewModel(candlesA);
        var coordinator = new ChartDataCoordinator();

        Snapshot(vm, coordinator);

        // The symbol changes first; the candles of the new symbol arrive later (ChartViewModel.LoadDataInternalAsync).
        vm.Symbol = "BBB";
        Snapshot(vm, coordinator);
        vm.Candles = candlesB;
        var snapshot = Snapshot(vm, coordinator);

        AssertBlocksBelongTo(snapshot, candlesB);
        Assert.True(snapshot.MaxPrice > ExpectedMinimumHighPrice, $"MaxPrice was {snapshot.MaxPrice}");
    }

    [Fact]
    public void CandlesReplaced_WithSameSymbolAndCount_ShowsBlocksOfTheNewCandles()
    {
        var candlesA = SwingingCandles.Create(CandleCount);
        var candlesB = Scale(candlesA, ScaleOfOtherSymbol);
        var vm = CreateViewModel(candlesA);
        var coordinator = new ChartDataCoordinator();

        Snapshot(vm, coordinator);
        vm.Candles = candlesB;
        var snapshot = Snapshot(vm, coordinator);

        AssertBlocksBelongTo(snapshot, candlesB);
        Assert.True(snapshot.MaxPrice > ExpectedMinimumHighPrice, $"MaxPrice was {snapshot.MaxPrice}");
    }

    [Fact]
    public void CapWindowSlidesByOneBar_NewCloseBeyondTheLastBlock_AddsTheNewBlock()
    {
        // Loaded candles are capped (MaxCandleCount): when a new bar arrives the oldest one drops out and the count stays the same.
        var history = SwingingCandles.Create(CandleCount + 1);
        var crash = new CoreCandleData(history[^1].Timestamp, CrashClose, CrashClose, CrashClose, CrashClose, 1);
        var firstWindow = history.Take(CandleCount).ToArray();
        var secondWindow = history.Skip(1).Take(CandleCount - 1).Append(crash).ToArray();
        Assert.Equal(firstWindow.Length, secondWindow.Length);

        var vm = CreateViewModel(firstWindow);
        var coordinator = new ChartDataCoordinator();
        Snapshot(vm, coordinator);

        vm.Candles = secondWindow;
        var snapshot = Snapshot(vm, coordinator);

        Assert.NotNull(snapshot.AllCandles);
        Assert.Equal(CrashClose, snapshot.AllCandles![^1].Close);
        Assert.False(snapshot.AllCandles![^1].Close >= snapshot.AllCandles![^1].Open);
    }

    [Fact]
    public void CandlesReplaced_WithDifferentCount_ShowsBlocksOfTheNewCandles()
    {
        var candlesA = SwingingCandles.Create(CandleCount);
        var candlesB = Scale(SwingingCandles.Create(CandleCount + 7), ScaleOfOtherSymbol);
        var vm = CreateViewModel(candlesA);
        var coordinator = new ChartDataCoordinator();

        Snapshot(vm, coordinator);
        vm.Candles = candlesB;
        var snapshot = Snapshot(vm, coordinator);

        AssertBlocksBelongTo(snapshot, candlesB);
    }

    [Fact]
    public void LineCountChange_RebuildsTheBlocks()
    {
        var candles = SwingingCandles.Create(CandleCount);
        var vm = CreateViewModel(candles);
        var coordinator = new ChartDataCoordinator();

        int blocksWithThreeLines = Snapshot(vm, coordinator).AllCandles!.Count;
        vm.ThreeLineBreakLineCount = 1;
        int blocksWithOneLine = Snapshot(vm, coordinator).AllCandles!.Count;

        Assert.NotEqual(blocksWithThreeLines, blocksWithOneLine);
    }
}
