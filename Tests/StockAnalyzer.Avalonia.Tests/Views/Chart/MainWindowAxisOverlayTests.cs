using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Avalonia.Views.Chart;
using Xunit;
using ChartUiConstants = StockAnalyzer.Avalonia.Common.ChartConstants;

namespace StockAnalyzer.Avalonia.Tests.Views.Chart;

[Collection("LocalizationSharedState")]
public class MainWindowAxisOverlayTests
{
    [AvaloniaFact]
    public void MainWindow_HasAutoFitToggleButtonNextToGearButton_AndYAxisContextMenuItems()
    {
        var window = new MainWindow();

        // 1. Auto Fit ToggleButton sits beside price-scale-btn inside MainWindow's chart overlay
        var autoToggle = window.GetLogicalDescendants()
            .OfType<ToggleButton>()
            .FirstOrDefault(tb => AutomationProperties.GetAutomationId(tb) == "Chart_AutoFitToggleButton");

        Assert.NotNull(autoToggle);
        Assert.Equal(ChartUiConstants.BottomRightOverlayButtonSize, autoToggle!.Width);
        Assert.Equal(ChartUiConstants.BottomRightOverlayButtonSize, autoToggle.Height);

        var parentStack = Assert.IsType<StackPanel>(autoToggle.Parent);
        Assert.Contains(parentStack.Children.OfType<Button>(), b => b.Classes.Contains("price-scale-btn"));

        // 2. Y-axis right-click context menu items exist at top of MainWindow's ChartCanvasBorder.ContextMenu
        var border = window.FindControl<Border>("ChartCanvasBorder");
        Assert.NotNull(border);
        Assert.NotNull(border!.ContextMenu);

        var menuItems = border.ContextMenu!.Items.Cast<object>().ToList();
        var autoMenuItem = menuItems.OfType<MenuItem>()
            .FirstOrDefault(m => AutomationProperties.GetAutomationId(m) == "Chart_ContextAutoFitMenuItem");
        var resetMenuItem = menuItems.OfType<MenuItem>()
            .FirstOrDefault(m => AutomationProperties.GetAutomationId(m) == "Chart_ContextResetChartViewMenuItem");

        Assert.NotNull(autoMenuItem);
        Assert.NotNull(resetMenuItem);

        // Bindings respond dynamically to IsContextMenuOnYAxis when DataContext is MainWindowViewModel
        var parts = MainWindowViewModelFactory.Create();
        using var mainVm = parts.Vm; // self-registers on the shared messenger: dispose before the test ends
        window.DataContext = parts.Vm;
        border.ContextMenu.DataContext = parts.Vm;

        parts.Vm.ChartViewModel.SetContextMenuAxisTarget(false);
        Assert.False(autoMenuItem!.IsVisible);
        Assert.False(resetMenuItem!.IsVisible);

        parts.Vm.ChartViewModel.SetContextMenuAxisTarget(true, -1);
        Assert.True(autoMenuItem.IsVisible);
        Assert.True(resetMenuItem.IsVisible);

        // Auto Fit ToggleButton keeps transparent background, unchanging foreground, and swaps ON=AspectRatio / OFF=FitScreen
        window.Show();
        autoToggle.ApplyTemplate();

        var templateIcons = autoToggle.GetVisualDescendants().OfType<PathIcon>().ToList();
        var iconOn = templateIcons.FirstOrDefault(p => p.Name == "PART_IconOn");
        var iconOff = templateIcons.FirstOrDefault(p => p.Name == "PART_IconOff");
        Assert.NotNull(iconOn);
        Assert.NotNull(iconOff);
        Assert.Equal(Geometry.Parse(SharedIconGeometries.AspectRatio).ToString(), iconOn!.Data?.ToString());
        Assert.Equal(Geometry.Parse(SharedIconGeometries.FitScreen).ToString(), iconOff!.Data?.ToString());

        autoToggle.IsChecked = true;
        Assert.Equal(Colors.Transparent, (autoToggle.Background as ISolidColorBrush)?.Color);
        var fgOn = (autoToggle.Foreground as ISolidColorBrush)?.Color;
        Assert.True(iconOn.IsVisible);
        Assert.False(iconOff.IsVisible);

        autoToggle.IsChecked = false;
        Assert.Equal(Colors.Transparent, (autoToggle.Background as ISolidColorBrush)?.Color);
        var fgOff = (autoToggle.Foreground as ISolidColorBrush)?.Color;
        Assert.Equal(fgOn, fgOff);
        Assert.False(iconOn.IsVisible);
        Assert.True(iconOff.IsVisible);

        // Keyboard/non-ChartControl ContextRequested on ChartCanvasBorder resets IsContextMenuOnYAxis to false
        parts.Vm.ChartViewModel.SetContextMenuAxisTarget(true, -1);
        Assert.True(parts.Vm.ChartViewModel.IsContextMenuOnYAxis);
        border.RaiseEvent(new global::Avalonia.Controls.ContextRequestedEventArgs());
        Assert.False(parts.Vm.ChartViewModel.IsContextMenuOnYAxis);

        window.Close();
    }

    [AvaloniaFact]
    public void ChartView_HasAutoFitToggleButton_AndYAxisContextMenuItems()
    {
        var view = new ChartView();

        var autoToggle = view.GetLogicalDescendants()
            .OfType<ToggleButton>()
            .FirstOrDefault(tb => AutomationProperties.GetAutomationId(tb) == "Chart_AutoFitToggleButton");
        Assert.NotNull(autoToggle);

        var chartControl = view.GetLogicalDescendants().OfType<ChartBaseControl>().FirstOrDefault();
        Assert.NotNull(chartControl?.ContextMenu);

        var menuItems = chartControl!.ContextMenu!.Items.Cast<object>().OfType<MenuItem>().ToList();
        Assert.True(menuItems.Count >= 4);
        Assert.Contains(menuItems, m => AutomationProperties.GetAutomationId(m) == "Chart_ContextAutoFitMenuItem");
        Assert.Contains(menuItems, m => AutomationProperties.GetAutomationId(m) == "Chart_ContextResetChartViewMenuItem");
    }

    [AvaloniaFact]
    public void IsEventSourceInsideTextBox_IdentifiesTextBoxAndNonTextBoxControls()
    {
        var textBox = new TextBox();
        Assert.True(ChartBaseControl.IsEventSourceInsideTextBox(textBox));
        Assert.False(ChartBaseControl.IsEventSourceInsideTextBox(new Border()));
        Assert.False(ChartBaseControl.IsEventSourceInsideTextBox(null));
    }
}
