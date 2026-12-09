using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moq;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>The real dialog shows the operator of a stored rule even when the rule's mode does not offer it.</summary>
public sealed class FilterSettingsWindowOperatorTests
{
    private const int SettleTicks = 8;

    [AvaloniaTheory]
    [InlineData("Close", "Between", "Open", "Indicator")]
    [InlineData("Sector", "In", "Industry", "Indicator")]
    public void AStoredRuleWithAFieldComparisonOnAListOrRangeOperator_ShowsItsOperator(string field, string op, string target, string mode)
    {
        var localization = new Mock<ILocalizationService>();
        localization.Setup(l => l.GetString(It.IsAny<string>())).Returns((string key) => key);
        var settings = new FilterSettings { Rules = { new FilterRule { Field = field, Operator = op, Value = target, IsCompareToField = true, CompareMode = mode } } };
        var viewModel = new FilterSettingsViewModel(settings, localization.Object, new WatchlistColumnRegistryWrapper(), Mock.Of<ITemplateService>());
        var window = new FilterSettingsWindow { DataContext = viewModel };

        window.Show();
        for (int tick = 0; tick < SettleTicks; tick++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        ComboBox operatorBox = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(), box => box.ItemsSource is System.Collections.IEnumerable items && items.Cast<object>().Contains(op));
        Assert.Equal(op, operatorBox.SelectedItem);
        Assert.Equal(op, viewModel.Rules[0].Operator);
        window.Close();
    }
}
