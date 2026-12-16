using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Views;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests;

/// <summary>
/// The header Tools menu: the order of its items and separators, and the two model groups.
/// </summary>
// Re-initializes the shared static LocalizationManager.Instance (see LocalizationSharedStateCollection.cs).
[Collection("LocalizationSharedState")]
public class MainWindowToolsMenuTests
{
    /// <summary>The Tools menu keeps the owner's four groups; Import Time Series stays under Add Ticker. Search-relation import is not a GUI menu action.</summary>
    [AvaloniaFact]
    public void ToolsMenu_HasTheFourGroupsInTheOwnerOrder()
    {
        LocalizationManager.Instance.Initialize("en");
        var window = new MainWindow();
        var tools = window.GetLogicalDescendants().OfType<MenuItem>().Single(m => AutomationProperties.GetAutomationId(m) == "Menu_Tools");
        var children = tools.Items.Cast<object>().ToList();

        // Two items have no AutomationId (Tab Window, Diagnostic Logs); they are identified by their localized header.
        string Identify(object child)
        {
            if (child is Separator) return "-";
            var item = Assert.IsType<MenuItem>(child);
            string? id = AutomationProperties.GetAutomationId(item);
            if (!string.IsNullOrEmpty(id)) return id;
            if (Equals(item.Header, LocalizationManager.Instance["Menu_AddChartPanel"])) return "TabWindow";
            if (Equals(item.Header, LocalizationManager.Instance["LogViewer_Title"])) return "DiagnosticLogs";
            return $"?{item.Header}";
        }

        var expected = new[]
        {
            "Menu_Screener", "Menu_Backtest", "Menu_IndicatorSettings", "Menu_DslWorkbench",
            "-",
            ToolsMenuUiConstants.ModelTraining, ToolsMenuUiConstants.ModelExecution,
            "-",
            "TabWindow", "Menu_AddTicker", "Menu_ImportUserSeries",
            "-",
            "Menu_McpServer", "Menu_ThemeSettings", "DiagnosticLogs",
        };

        Assert.DoesNotContain(tools.GetLogicalDescendants().OfType<MenuItem>(), item =>
            AutomationProperties.GetAutomationId(item) == "Menu_ImportSearchRelations"
            || Equals(item.Header, LocalizationManager.Instance["SearchRelationsImport_Menu"]));
        Assert.Equal(15, children.Count);                                   // 12 items + 3 separators
        Assert.Equal(expected, children.Select(Identify));
        Assert.Equal(new[] { 4, 7, 11 }, children.Select((c, i) => (c, i)).Where(t => t.c is Separator).Select(t => t.i));   // none first, last or adjacent

        Assert.Equal("DSL Workbench", LocalizationManager.Instance.Get("Menu_DslWorkbench"));
        Assert.Equal("DSL Workbench", LocalizationManager.Instance.Get("DslWorkbench_Title"));

        // Add Ticker stays right after Tab Window; Import Time Series stays right before the separator.
        int addTicker = expected.ToList().IndexOf("Menu_AddTicker");
        Assert.Equal("TabWindow", Identify(children[addTicker - 1]));
        Assert.Equal("Menu_ImportUserSeries", Identify(children[addTicker + 1]));
        Assert.IsType<Separator>(children[addTicker + 2]);
    }

    [AvaloniaFact]
    public void ToolsMenu_GroupsTheModelWindowsIntoModelTrainingAndModelExecution_InTheOwnerOrder()
    {
        LocalizationManager.Instance.Initialize("en");
        var window = new MainWindow();
        var tools = window.GetLogicalDescendants().OfType<MenuItem>().Single(m => AutomationProperties.GetAutomationId(m) == "Menu_Tools");
        string Id(object item) => AutomationProperties.GetAutomationId((MenuItem)item);
        var groups = tools.Items.Cast<object>().OfType<MenuItem>().Where(m => Id(m) is not null).ToDictionary(Id);

        Assert.Equal(new[] { "Menu_TrainingWizard", RlUiConstants.Menu, PrlUiConstants.Menu },
            groups[ToolsMenuUiConstants.ModelTraining].Items.Cast<object>().Select(Id));
        Assert.Equal(new[] { PredictionModelsUiConstants.Menu, RlUiConstants.PlaybackMenu },
            groups[ToolsMenuUiConstants.ModelExecution].Items.Cast<object>().Select(Id));
        Assert.All(new[] { "Menu_TrainingWizard", RlUiConstants.Menu, PrlUiConstants.Menu, PredictionModelsUiConstants.Menu, RlUiConstants.PlaybackMenu },
            id => Assert.DoesNotContain(tools.Items.Cast<object>().OfType<MenuItem>(), m => Id(m) == id));   // no longer direct children of Tools
        Assert.Equal("Model Training", LocalizationManager.Instance.Get("Menu_ModelTraining"));
        Assert.Equal("Reinforcement Learning Playback", LocalizationManager.Instance.Get("Settings_RlPlayback"));
    }
}
