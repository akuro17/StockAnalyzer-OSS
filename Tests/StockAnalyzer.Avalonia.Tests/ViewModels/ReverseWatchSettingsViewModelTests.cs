using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class ReverseWatchSettingsViewModelTests
{
    [Fact]
    public async Task LargePeriodAndDataCount_AndNonFiniteThickness_PersistSafely()
    {
        var manager = new FakeChartSettingsManager();
        var sut = new ReverseWatchSettingsViewModel(manager);

        Assert.True(sut.PeriodMaximum > 200m);
        Assert.True(sut.DataCountMaximum > 1000m);

        sut.Period = 1500;
        sut.DataCount = 25_000;
        sut.LineThickness = float.NaN;

        await sut.SaveChangesAsync();

        Assert.Equal(1500, manager.Current.ReverseWatchPeriod);
        Assert.Equal(25_000, manager.Current.ReverseWatchDataCount);
        Assert.Equal(ChartSettingsConstants.DefaultReverseWatchLineThickness, manager.Current.ReverseWatchLineThickness);
    }
}
