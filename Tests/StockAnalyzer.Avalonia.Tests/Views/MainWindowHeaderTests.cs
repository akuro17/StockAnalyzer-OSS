using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.Views;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

[Collection("LocalizationSharedState")]
public class MainWindowHeaderTests
{
    [AvaloniaFact]
    public void Row0_HostsMenuLoadAndTickerWithoutImage_AndRow1HostsChartControls()
    {
        LocalizationManager.Instance.Initialize("en");
        var window = new MainWindow();

        Assert.NotNull(window.Icon);

        var rootGrid = Assert.IsType<Grid>(window.Content);
        Assert.Equal(56, rootGrid.RowDefinitions[0].Height.Value);

        var row0Border = rootGrid.Children.OfType<Border>().Single(b => Grid.GetRow(b) == 0);
        var row1Border = rootGrid.Children.OfType<Border>().Single(b => Grid.GetRow(b) == 1);

        Assert.Empty(row0Border.GetLogicalDescendants().OfType<Image>());

        var row0Menus = row0Border.GetLogicalDescendants().OfType<Menu>().ToList();
        Assert.Single(row0Menus);
        var menuIds = row0Menus[0].Items.OfType<MenuItem>()
            .Select(AutomationProperties.GetAutomationId)
            .ToArray();
        Assert.Equal(new[] { "Menu_File", "Menu_View", "Menu_Tools" }, menuIds);

        Assert.Contains(row0Border.GetLogicalDescendants().OfType<Button>(),
            b => b.Classes.Contains("InlineHeaderButton"));
        Assert.Single(row0Border.GetLogicalDescendants().OfType<AutoCompleteBox>());
        Assert.Contains(row0Border.GetLogicalDescendants().OfType<ComboBox>(),
            cb => AutomationProperties.GetAutomationId(cb) == "ChartTypeComboBox");

        Assert.Empty(row1Border.GetLogicalDescendants().OfType<Menu>());
        Assert.Empty(row1Border.GetLogicalDescendants().OfType<AutoCompleteBox>());
        Assert.Empty(row1Border.GetLogicalDescendants().OfType<ComboBox>());
        Assert.Contains(row1Border.GetLogicalDescendants().OfType<RadioButton>(),
            rb => AutomationProperties.GetAutomationId(rb) == "Timeframe_Daily");
        Assert.Single(row1Border.GetLogicalDescendants().OfType<NumericUpDown>());
    }

    [AvaloniaTheory]
    [InlineData(1280, 16.0)]
    [InlineData(1280, 24.0)]
    [InlineData(500, 16.0)]
    [InlineData(500, 24.0)]
    public void Row0AndRow1_DoNotOverlapVerticallyOrIntrudeIntoCaptionSafeZone(double width, double baseFontSize)
    {
        LocalizationManager.Instance.Initialize("en");
        var app = Application.Current;
        object? previousBase = null;
        bool hadPreviousBase = app != null && app.Resources.TryGetResource("BaseFontSize", null, out previousBase);
        if (app != null)
        {
            app.Resources["BaseFontSize"] = baseFontSize;
        }

        var parts = MainWindowViewModelFactory.Create();
        using var mainVm = parts.Vm;
        var window = new MainWindow
        {
            DataContext = mainVm,
            Width = width,
            Height = 720,
        };

        try
        {
            window.Show();
            window.UpdateLayout();

            var rootGrid = Assert.IsType<Grid>(window.Content);
            var row0Border = rootGrid.Children.OfType<Border>().Single(b => Grid.GetRow(b) == 0);
            var row1Border = rootGrid.Children.OfType<Border>().Single(b => Grid.GetRow(b) == 1);

            Assert.True(row0Border.ClipToBounds);
            Assert.True(row1Border.ClipToBounds);
            Assert.Equal(56.0, row0Border.Bounds.Height, 0.5);
            Assert.True(row1Border.Bounds.Height > 0);
            Assert.True(row0Border.Bounds.Bottom <= row1Border.Bounds.Top,
                $"Row0 bottom ({row0Border.Bounds.Bottom}) overlapped Row1 top ({row1Border.Bounds.Top}).");

            var outerHeaderGrid = Assert.IsType<Grid>(row0Border.Child);
            Assert.Equal(140.0, outerHeaderGrid.ColumnDefinitions[1].Width.Value);

            var leftContainer = Assert.IsType<Grid>(outerHeaderGrid.Children.Single(c => Grid.GetColumn((Control)c) == 0));
            Assert.True(leftContainer.ClipToBounds);
            Assert.True(leftContainer.Bounds.Right <= outerHeaderGrid.Bounds.Width - 140.0 + 0.5,
                $"Left container right ({leftContainer.Bounds.Right}) intruded into 140px safe zone (limit {outerHeaderGrid.Bounds.Width - 140.0}).");

            var menu = leftContainer.Children.OfType<Menu>().Single();
            var loadButton = leftContainer.Children.OfType<Button>().Single();
            var tickerBox = leftContainer.Children.OfType<AutoCompleteBox>().Single();
            var chartTypeComboBox = leftContainer.Children.OfType<ComboBox>().Single();

            Assert.True(menu.Bounds.Bottom <= row0Border.Bounds.Height + 0.5);
            Assert.True(loadButton.Bounds.Bottom <= row0Border.Bounds.Height + 0.5);
            Assert.True(tickerBox.Bounds.Bottom <= row0Border.Bounds.Height + 0.5);
            Assert.True(chartTypeComboBox.Bounds.Bottom <= row0Border.Bounds.Height + 0.5);
            Assert.True(menu.Bounds.Right <= loadButton.Bounds.Left + 0.5);
            Assert.True(loadButton.Bounds.Right <= tickerBox.Bounds.Left + 0.5);
            Assert.True(tickerBox.Bounds.Right <= chartTypeComboBox.Bounds.Left + 0.5);
        }
        finally
        {
            window.Close();
            if (app != null)
            {
                if (hadPreviousBase && previousBase != null)
                {
                    app.Resources["BaseFontSize"] = previousBase;
                }
                else
                {
                    app.Resources.Remove("BaseFontSize");
                }
            }
        }
    }

    [AvaloniaFact]
    public void ShouldBeginWindowMove_NullAndSpacerBorder_ReturnTrue_AndHeaderControls_ReturnFalse()
    {
        Assert.True(MainWindow.ShouldBeginWindowMove(null));

        LocalizationManager.Instance.Initialize("en");
        var parts = MainWindowViewModelFactory.Create();
        using var mainVm = parts.Vm;
        var window = new MainWindow
        {
            DataContext = mainVm,
            Width = 1000,
            Height = 720,
        };

        try
        {
            window.Show();
            window.UpdateLayout();

            var rootGrid = Assert.IsType<Grid>(window.Content);
            var row0Border = rootGrid.Children.OfType<Border>().Single(b => Grid.GetRow(b) == 0);
            var outerHeaderGrid = Assert.IsType<Grid>(row0Border.Child);
            var leftContainer = Assert.IsType<Grid>(outerHeaderGrid.Children.Single(c => Grid.GetColumn((Control)c) == 0));

            var menu = leftContainer.Children.OfType<Menu>().Single();
            var fileMenuItem = menu.Items.OfType<MenuItem>().First();
            var loadButton = leftContainer.Children.OfType<Button>().Single();
            var tickerBox = leftContainer.Children.OfType<AutoCompleteBox>().Single();
            var chartTypeComboBox = leftContainer.Children.OfType<ComboBox>().Single();
            var spacerBorder = leftContainer.Children.OfType<Border>().Single(b => Grid.GetColumn(b) == 4);
            var tickerInnerTextBox = tickerBox.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
            var comboInnerVisual = chartTypeComboBox.GetVisualDescendants().FirstOrDefault(v => !ReferenceEquals(v, chartTypeComboBox));

            Assert.True(MainWindow.ShouldBeginWindowMove(row0Border));
            Assert.True(MainWindow.ShouldBeginWindowMove(spacerBorder));

            Assert.False(MainWindow.ShouldBeginWindowMove(menu));
            Assert.False(MainWindow.ShouldBeginWindowMove(fileMenuItem));
            Assert.False(MainWindow.ShouldBeginWindowMove(loadButton));
            Assert.False(MainWindow.ShouldBeginWindowMove(tickerBox));
            Assert.False(MainWindow.ShouldBeginWindowMove(chartTypeComboBox));
            Assert.NotNull(tickerInnerTextBox);
            Assert.False(MainWindow.ShouldBeginWindowMove(tickerInnerTextBox));
            Assert.NotNull(comboInnerVisual);
            Assert.False(MainWindow.ShouldBeginWindowMove(comboInnerVisual));
        }
        finally
        {
            window.Close();
        }
    }
}
