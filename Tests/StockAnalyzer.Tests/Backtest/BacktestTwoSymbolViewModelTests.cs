using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.ViewModels.Backtest;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Screener;
using Xunit;

namespace StockAnalyzer.Tests.Backtest;

/// <summary>The indicators that compare two symbols on the backtest window: the picker, the timing note and the missing-data error.</summary>
public class BacktestTwoSymbolViewModelTests
{
    private static BacktestIndicatorSelectionViewModel CreateSelection()
        => new(new ScreenerCatalogProvider(), NullLocalizationService.Instance, new FakeToastNotificationService(), IndicatorFactory.Default);

    private static void Select(BacktestIndicatorSelectionViewModel vm, IndicatorType type)
        => vm.SelectedCatalogItem = vm.FilteredItems.First(i => i.IndicatorType == type);

    private static void SetSymbol(CoreIndicatorSettings? settings, string symbol)
        => ((ICrossTickerParameter)settings!.ParameterObject!).ComparisonSymbol = symbol;

    [Fact]
    public void Picker_OffersEveryTwoSymbolIndicator()
    {
        BacktestIndicatorSelectionViewModel vm = CreateSelection();
        IndicatorType[] twoSymbol = IndicatorFactory.Default.GetRegisteredTypes().Where(ScreenerIndicatorEligibility.IsTwoTickerType).ToArray();

        HashSet<IndicatorType> offered = vm.FilteredItems.Select(i => i.IndicatorType!.Value).ToHashSet();

        Assert.Equal(18, twoSymbol.Length);
        Assert.All(twoSymbol, type => Assert.Contains(type, offered));
        Assert.DoesNotContain(IndicatorType.MarketBreadth, offered);
        Assert.DoesNotContain(IndicatorType.McClellanOscillator, offered);
        Assert.DoesNotContain(IndicatorType.ZigZag, offered);
    }

    [Fact]
    public void TimingNote_IsShownOnlyWhileTheSideNamesAComparisonSymbol()
    {
        BacktestIndicatorSelectionViewModel vm = CreateSelection();

        Select(vm, IndicatorType.PairRatio);
        Assert.False(vm.IsLeftConditionTimingNoteVisible);

        SetSymbol(vm.LeftConditionSettings, "SPY");
        Assert.True(vm.IsLeftConditionTimingNoteVisible);
        Assert.False(vm.IsRightConditionTimingNoteVisible);

        SetSymbol(vm.LeftConditionSettings, string.Empty);
        Assert.False(vm.IsLeftConditionTimingNoteVisible);

        SetSymbol(vm.LeftConditionSettings, "SPY");
        Select(vm, IndicatorType.SMA);
        Assert.False(vm.IsLeftConditionTimingNoteVisible);
    }

    [Fact]
    public void TimingNote_OfTheRightSide_FollowsItsOwnSymbol_AndLeavesWithNumericMode()
    {
        BacktestIndicatorSelectionViewModel vm = CreateSelection();
        Select(vm, IndicatorType.SMA);
        vm.SetConditionRightModeIndicatorCommand.Execute(null);
        Select(vm, IndicatorType.RollingBeta);

        SetSymbol(vm.RightConditionSettings, "SPY");

        Assert.True(vm.IsRightConditionTimingNoteVisible);
        Assert.False(vm.IsLeftConditionTimingNoteVisible);

        vm.SetConditionRightModeNumericCommand.Execute(null);
        Assert.False(vm.IsRightConditionTimingNoteVisible);
    }

    [Fact]
    public void AddedCondition_CarriesTheComparisonSymbol()
    {
        BacktestIndicatorSelectionViewModel vm = CreateSelection();
        Select(vm, IndicatorType.PairRatio);
        SetSymbol(vm.LeftConditionSettings, "spy");

        vm.AddEntryConditionCommand.Execute(null);

        var leaf = Assert.IsType<BacktestConditionLeaf>(Assert.Single(vm.ConditionTree.Build().EntryLong.Children));
        Assert.Equal("SPY", Assert.IsType<CorePairRatioParameter>(leaf.Comparison.Left.Parameters).ComparisonSymbol);
    }

    [Fact]
    public void Add_IsDisabledWithAReason_WhileARequiredComparisonSymbolIsBlank()
    {
        BacktestIndicatorSelectionViewModel vm = CreateSelection();
        Select(vm, IndicatorType.PairRatio);

        Assert.False(vm.AddEntryConditionCommand.CanExecute(null));
        Assert.False(vm.AddExitConditionCommand.CanExecute(null));
        Assert.False(vm.AddBothConditionCommand.CanExecute(null));
        Assert.NotNull(vm.ConditionBlockedReason);
        vm.AddEntryConditionCommand.Execute(null);
        Assert.Empty(vm.ConditionTree.Build().EntryLong.Children);

        SetSymbol(vm.LeftConditionSettings, "SPY");
        Assert.True(vm.AddEntryConditionCommand.CanExecute(null));
        Assert.Null(vm.ConditionBlockedReason);

        SetSymbol(vm.LeftConditionSettings, "  ");
        Assert.False(vm.AddEntryConditionCommand.CanExecute(null));

        Select(vm, IndicatorType.SMA);
        Assert.True(vm.AddEntryConditionCommand.CanExecute(null));
        Assert.Null(vm.ConditionBlockedReason);
    }

    [Theory]
    [InlineData(TimeFrame.W1, false)]
    [InlineData(TimeFrame.MN1, false)]
    [InlineData(TimeFrame.D1, true)]
    public void Add_AllowsOnlyADailyFrameForATwoSymbolSide(TimeFrame frame, bool allowed)
    {
        BacktestIndicatorSelectionViewModel vm = CreateSelection();
        Select(vm, IndicatorType.PairRatio);
        SetSymbol(vm.LeftConditionSettings, "SPY");

        vm.LeftConditionFrame = vm.AvailableConditionFrames.First(option => option.Value == frame);

        Assert.Equal(allowed, vm.AddEntryConditionCommand.CanExecute(null));
        Assert.Equal(allowed, vm.ConditionBlockedReason is null);

        // A single-symbol indicator keeps every frame.
        Select(vm, IndicatorType.SMA);
        Assert.True(vm.AddEntryConditionCommand.CanExecute(null));
    }

    [Fact]
    public void Add_ChecksTheRightSideOnlyInIndicatorMode()
    {
        BacktestIndicatorSelectionViewModel vm = CreateSelection();
        Select(vm, IndicatorType.SMA);
        vm.SetConditionRightModeIndicatorCommand.Execute(null);
        Select(vm, IndicatorType.RollingBeta);

        Assert.False(vm.AddEntryConditionCommand.CanExecute(null));
        Assert.NotNull(vm.ConditionBlockedReason);

        vm.SetConditionRightModeNumericCommand.Execute(null);
        Assert.True(vm.AddEntryConditionCommand.CanExecute(null));
        Assert.Null(vm.ConditionBlockedReason);
    }

    [Fact]
    public void Add_AcceptsABlankSymbolForATypeThatComparesPriceWithVolume()
    {
        BacktestIndicatorSelectionViewModel vm = CreateSelection();

        Select(vm, IndicatorType.Correlation);

        Assert.True(vm.AddEntryConditionCommand.CanExecute(null));
        Assert.Null(vm.ConditionBlockedReason);
    }

    [Fact]
    public async Task Run_OnWeeklyBars_ExplainsInTheUsersLanguageThatTheRunMustBeDaily()
    {
        var bar = new CandleData(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m, 100m, 100m, 100m, 1000);
        BacktestWindowViewModel vm = BacktestTestFactory.CreateViewModel(
            dataService: new FakeDataService(new[] { bar }),
            localizationService: new FakeLocalizationService(
                new Dictionary<string, string> { ["Backtest_Error_TwoTickerNeedsDailyRun"] = "daily run needed: {0}" }));
        vm.Symbol = "TEST";
        vm.Frame = TimeFrame.W1;
        vm.IndicatorSelection.LoadLegacyEntries(new BacktestConditionEntry
        {
            Left = new BacktestConditionSide { IndicatorType = IndicatorType.PairRatio, Parameters = new CorePairRatioParameter { ComparisonSymbol = "SPY" } },
            RightNumericValue = 1m,
        });

        await vm.RunBacktestCommand.ExecuteAsync(null);

        Assert.Equal(BacktestRunState.Idle, vm.State);
        Assert.Equal("daily run needed: PairRatio", vm.StatusMessage);
    }

    [Fact]
    public async Task Run_WithoutStoredComparisonData_NamesTheSymbolInTheStatus()
    {
        var bar = new CandleData(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), 100m, 100m, 100m, 100m, 1000);
        BacktestWindowViewModel vm = BacktestTestFactory.CreateViewModel(
            dataService: new FakeDataService(new[] { bar }, symbolWithoutBars: "NODATA"),
            localizationService: new FakeLocalizationService(
                new Dictionary<string, string> { ["Backtest_Error_ComparisonDataMissing"] = "no stored data: {0}" }));
        vm.Symbol = "TEST";
        vm.IndicatorSelection.LoadLegacyEntries(new BacktestConditionEntry
        {
            Left = new BacktestConditionSide { IndicatorType = IndicatorType.PairRatio, Parameters = new CorePairRatioParameter { ComparisonSymbol = "NODATA" } },
            RightNumericValue = 1m,
        });

        await vm.RunBacktestCommand.ExecuteAsync(null);

        Assert.Equal(BacktestRunState.Idle, vm.State);
        Assert.Equal("no stored data: NODATA", vm.StatusMessage);
    }
}
