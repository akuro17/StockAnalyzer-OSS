using System.Linq;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class IndicatorRegistrationFiscalOffsetTests
{
    [Fact]
    public void IndicatorRegistrationViewModel_ExcludesFiledColumnsFromGuiCatalog_AndCarriesFiscalOffsetWhenRebuildingSide()
    {
        var catalog = new ScreenerCatalogProvider();
        var vm = new IndicatorRegistrationViewModel(indicatorFactory: IndicatorFactory.Default, catalogProvider: catalog);

        // GUI Screener catalog never lists point-in-time filed columns yet.
        Assert.DoesNotContain(vm.FilteredIndicators, item => ScreenerFiledColumns.TryFind(item.ShortName, out _));

        // Carrying FiscalOffset through CreateSideConfig preserves it when a side is rebuilt.
        vm.LeftSelectedIndicator = vm.FilteredIndicators.First(i => i.CategoryType == ScreenerItemCategoryType.Column);
        vm.LeftFiscalOffset = 2;
        vm.RegisterIndicatorCommand.Execute(null);

        ScreenerIndicatorEntry created = Assert.Single(vm.RegisteredEntries);
        Assert.Equal(2, created.LeftHand.FiscalOffset);
    }
}
