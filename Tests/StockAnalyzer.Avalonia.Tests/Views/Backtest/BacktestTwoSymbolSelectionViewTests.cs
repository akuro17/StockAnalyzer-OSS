using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.ViewModels.Backtest;
using StockAnalyzer.Avalonia.Views.Backtest;
using StockAnalyzer.Avalonia.Views.Controls;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views.Backtest;

/// <summary>
/// The real condition cards with a two-symbol indicator: each side has a comparison symbol box, and typing a symbol on either side shows the
/// visible caution about market time differences, with a "?" for the explanation, once below the row of the Add buttons.
/// </summary>
public class BacktestTwoSymbolSelectionViewTests
{
    private static void Render()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static Grid TimingNote(BacktestIndicatorSelectionView view)
        => view.GetVisualDescendants().OfType<Grid>()
            .Single(g => AutomationProperties.GetAutomationId(g) == "Backtest_Condition_TimingNote");

    private static double AddButtonsBottom(BacktestIndicatorSelectionView view, BacktestIndicatorSelectionViewModel viewModel)
        => new[] { viewModel.AddEntryConditionCommand, viewModel.AddExitConditionCommand, viewModel.AddBothConditionCommand }
            .Select(command => AddButton(view, viewModel, command))
            .Max(b => b.TranslatePoint(new global::Avalonia.Point(0, b.Bounds.Height), view)!.Value.Y);

    // The two parameter forms in document order: the left card first, then the right card.
    private static AutoCompleteBox SymbolBox(BacktestIndicatorSelectionView view, int card)
        => Assert.Single(view.GetVisualDescendants().OfType<DynamicIndicatorSettingsView>().ElementAt(card)
            .GetVisualDescendants().OfType<AutoCompleteBox>());

    [AvaloniaFact]
    public void ASymbolTypedOnEitherSide_ShowsOneNoteBelowTheAddButtons()
    {
        var viewModel = new BacktestIndicatorSelectionViewModel(
            new ScreenerCatalogProvider(), NullLocalizationService.Instance, toastService: null, indicatorFactory: IndicatorFactory.Default);
        var view = new BacktestIndicatorSelectionView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 1200, Height = 900 };
        try
        {
            window.Show();
            viewModel.SelectedCatalogItem = viewModel.FilteredItems.First(i => i.IndicatorType == IndicatorType.PairRatio);
            viewModel.SetConditionRightModeIndicatorCommand.Execute(null);
            viewModel.SelectedCatalogItem = viewModel.FilteredItems.First(i => i.IndicatorType == IndicatorType.RollingBeta);
            Render();

            Assert.False(TimingNote(view).IsVisible);

            SymbolBox(view, 0).Text = "spy";
            Render();

            Assert.Equal("SPY", ((ICrossTickerParameter)viewModel.LeftConditionSettings!.ParameterObject!).ComparisonSymbol);
            Assert.True(TimingNote(view).IsVisible);
            Assert.True(Assert.Single(TimingNote(view).GetVisualDescendants().OfType<HelpTip>()).IsVisible);
            Assert.True(TimingNote(view).TranslatePoint(default, view)!.Value.Y >= AddButtonsBottom(view, viewModel), "the note must be below the buttons");

            SymbolBox(view, 0).Text = string.Empty;
            Render();

            Assert.False(TimingNote(view).IsVisible);

            SymbolBox(view, 1).Text = "qqq";
            Render();

            Assert.True(TimingNote(view).IsVisible);
        }
        finally { window.Close(); }
    }

    private static Button AddButton(BacktestIndicatorSelectionView view, BacktestIndicatorSelectionViewModel viewModel, System.Windows.Input.ICommand command)
        => view.GetVisualDescendants().OfType<Button>().Single(b => ReferenceEquals(b.Command, command));

    [AvaloniaFact]
    public void TheBlockedReason_IsShownBelowTheAddButtons_AndTheirLabelsAreNotCutOff()
    {
        var viewModel = new BacktestIndicatorSelectionViewModel(
            new ScreenerCatalogProvider(), NullLocalizationService.Instance, toastService: null, indicatorFactory: IndicatorFactory.Default);
        var view = new BacktestIndicatorSelectionView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 1200, Height = 900 };
        try
        {
            window.Show();
            viewModel.SelectedCatalogItem = viewModel.FilteredItems.First(i => i.IndicatorType == IndicatorType.PairRatio);
            Render();

            TextBlock reason = view.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => AutomationProperties.GetAutomationId(t) == "Backtest_Condition_BlockedReason");
            Button[] buttons =
            {
                AddButton(view, viewModel, viewModel.AddEntryConditionCommand),
                AddButton(view, viewModel, viewModel.AddExitConditionCommand),
                AddButton(view, viewModel, viewModel.AddBothConditionCommand),
            };
            Assert.True(reason.IsVisible);
            Assert.True(reason.TranslatePoint(default, view)!.Value.Y >= AddButtonsBottom(view, viewModel), "the reason must be below the buttons");

            foreach (Button button in buttons)
            {
                TextBlock label = Assert.Single(button.GetVisualDescendants().OfType<TextBlock>());
                var unconstrained = new TextBlock { Text = label.Text, FontSize = label.FontSize, FontFamily = label.FontFamily, FontWeight = label.FontWeight };
                unconstrained.Measure(Size.Infinity);
                Assert.True(
                    label.Bounds.Height >= unconstrained.DesiredSize.Height && label.Bounds.Width >= unconstrained.DesiredSize.Width,
                    $"'{label.Text}' gets {label.Bounds.Size} but needs {unconstrained.DesiredSize}");
            }
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData("en.json")]
    [InlineData("ja.json")]
    public void TheNewTexts_ExistInTheLocale(string fileName)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(TestRepositoryRoot.Find(), "StockAnalyzer.Avalonia", "Resources", "Locales", fileName)));
        Dictionary<string, string?> locale = document.RootElement.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.String)
            .ToDictionary(p => p.Name, p => p.Value.GetString());

        Assert.False(string.IsNullOrWhiteSpace(locale["Backtest_TwoTicker_TimingNote"]));
        Assert.False(string.IsNullOrWhiteSpace(locale["Backtest_TwoTicker_TimingHelp"]));
        Assert.Contains("{0}", locale["Backtest_Error_ComparisonDataMissing"]);
    }
}
