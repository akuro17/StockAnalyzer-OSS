using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Backtest;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Avalonia.Views.Notes;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Theme;

/// <summary>
/// Contract Test 5: Verifies all 14 dialogs converted from fixed non-resizable shells remain resizable,
/// hook WindowWorkingAreaFit.ClampHeight on Opened, provide non-auto-hiding scrollbars where forms can
/// exceed compact heights, and keep footer action buttons unclipped under FHD 150% DPI and 24px font scaling.
/// </summary>
public sealed class DesignSystemWindowFitContractTests
{
    private static readonly string[] All14WindowRelativePaths =
    [
        "Views/Dialogs/AddTickerWindow.axaml",
        "Views/Dialogs/BacktestMetricsColumnChooserWindow.axaml",
        "Views/Dialogs/BacktestTradeHistoryColumnChooserWindow.axaml",
        "Views/Dialogs/ColorPickerDialog.axaml",
        "Views/Dialogs/ColumnChooserWindow.axaml",
        "Views/Dialogs/ConditionGroupEditWindow.axaml",
        "Views/Dialogs/DrawingSettingsDialog.axaml",
        "Views/Dialogs/EditTransactionDialog.axaml",
        "Views/Dialogs/FilterSettingsWindow.axaml",
        "Views/Dialogs/FilterTemplatePickerDialog.axaml",
        "Views/Dialogs/PythonSyncGuidanceWindow.axaml",
        "Views/Dialogs/SettingsWindow.axaml",
        "Views/MultiSyncProgressWindow.axaml",
        "Views/Notes/NoteTrashWindow.axaml"
    ];

    private static readonly string[] NewlyWrappedScrollViewerWindows =
    [
        "Views/Dialogs/ConditionGroupEditWindow.axaml",
        "Views/Dialogs/EditTransactionDialog.axaml",
        "Views/Dialogs/SettingsWindow.axaml",
        "Views/MultiSyncProgressWindow.axaml",
        "Views/Notes/NoteTrashWindow.axaml"
    ];

    [Fact]
    public void All14ConvertedDialogs_EnableResize_AndHookWorkingAreaClampOnOpened()
    {
        string root = TestRepositoryRoot.Find();
        string avaloniaRoot = Path.Combine(root, "StockAnalyzer.Avalonia");

        foreach (string rel in All14WindowRelativePaths)
        {
            string fullAxaml = Path.Combine(avaloniaRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            string axaml = File.ReadAllText(fullAxaml);
            string codeBehind = File.ReadAllText(fullAxaml + ".cs");

            var doc = XDocument.Parse(axaml);
            XElement rootEl = doc.Root!;
            Assert.Equal("True", rootEl.Attribute("CanResize")?.Value);
            Assert.Contains("WindowWorkingAreaFit.ClampHeight(this)", codeBehind, StringComparison.Ordinal);
        }

        foreach (string rel in NewlyWrappedScrollViewerWindows)
        {
            string fullAxaml = Path.Combine(avaloniaRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            var doc = XDocument.Parse(File.ReadAllText(fullAxaml));
            var viewers = doc.Descendants().Where(e => e.Name.LocalName == "ScrollViewer").ToArray();
            Assert.NotEmpty(viewers);
            Assert.All(viewers, v => Assert.Equal("False", v.Attribute("AllowAutoHide")?.Value));
        }

        // Verify EditTransactionDialog unsets SizeToContent and FilterSettingsWindow uses 1024x600 (Min 800x520)
        var editDoc = XDocument.Parse(File.ReadAllText(Path.Combine(avaloniaRoot, "Views", "Dialogs", "EditTransactionDialog.axaml")));
        Assert.Null(editDoc.Root!.Attribute("SizeToContent"));

        var filterDoc = XDocument.Parse(File.ReadAllText(Path.Combine(avaloniaRoot, "Views", "Dialogs", "FilterSettingsWindow.axaml")));
        Assert.Equal("1024", filterDoc.Root!.Attribute("Width")?.Value);
        Assert.Equal("600", filterDoc.Root!.Attribute("Height")?.Value);
        Assert.Equal("800", filterDoc.Root!.Attribute("MinWidth")?.Value);
        Assert.Equal("520", filterDoc.Root!.Attribute("MinHeight")?.Value);
    }

    [AvaloniaFact]
    public void All14ConvertedDialogs_KeepFooterButtonsWithinBounds_UnderFhd150DpiAndLargeFont()
    {
        var manager = new FontSettingsManager(Path.Combine(Path.GetTempPath(), $"b12-font-{Guid.NewGuid():N}.json"));
        var res = Application.Current!.Resources;
        try
        {
            manager.SetBaseFontSize(24.0);
            manager.SetTitleFontSize(24.0);
            manager.SetDetailFontSize(20.0);
            manager.SetHelperFontSize(18.0);
            Dispatcher.UIThread.RunJobs();

            Func<Window>[] factories =
            [
                () => new AddTickerWindow(),
                () => new BacktestMetricsColumnChooserWindow { DataContext = new BacktestMetricsColumnChooserViewModel() },
                () => new BacktestTradeHistoryColumnChooserWindow { DataContext = new BacktestTradeHistoryColumnChooserViewModel() },
                () => new ColorPickerDialog(),
                () => new ColumnChooserWindow(),
                () => new ConditionGroupEditWindow { DataContext = new ConditionGroupEditDialogViewModel(new ConditionGroupEditRequest(IsNew: true, null, Core.Models.Screener.LogicalOperator.And, AllowName: true, 32)) },
                () => new DrawingSettingsDialog(),
                () => new EditTransactionDialog(),
                () => new FilterSettingsWindow(),
                () => new FilterTemplatePickerDialog(),
                () => new PythonSyncGuidanceWindow(),
                () => new SettingsWindow(),
                () => new MultiSyncProgressWindow(),
                () => new NoteTrashWindow()
            ];

            // FHD 150% DPI working area (1920x1008 px -> 1280x672 DIP) plus tighter clamp check (420 DIP)
            var fhd150 = new PixelRect(0, 0, 1920, 1008);
            var tight150 = new PixelRect(0, 0, 1920, 630);

            foreach (Func<Window> create in factories)
            {
                Window w = create();
                try
                {
                    Assert.True(w.CanResize, $"{w.GetType().Name} must set CanResize=True.");
                    w.Show();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();

                    WindowWorkingAreaFit.ClampHeight(w, fhd150, 1.5);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(w.Bounds.Height <= 672.5, $"{w.GetType().Name} exceeded FHD 150% working area height.");
                    AssertButtonsWithinWindow(w);
                    AssertBodyInputsDoNotClipFont(w);

                    WindowWorkingAreaFit.ClampHeight(w, tight150, 1.5);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(w.Bounds.Height <= 420.5, $"{w.GetType().Name} did not clamp to tight working area.");
                    AssertButtonsWithinWindow(w);
                }
                finally
                {
                    w.Close();
                }
            }
        }
        finally
        {
            FontSettingsManager.SeedDefaultResources(res);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void AssertButtonsWithinWindow(Window window)
    {
        var visibleButtons = window.GetVisualDescendants()
            .OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.Bounds.Height > 0 && b.GetVisualAncestors().All(a => a is not ScrollViewer))
            .ToArray();

        Assert.NotEmpty(visibleButtons);
        foreach (Button btn in visibleButtons)
        {
            Point? topLeft = btn.TranslatePoint(new Point(0, 0), window);
            Assert.NotNull(topLeft);
            double bottom = topLeft!.Value.Y + btn.Bounds.Height;
            Assert.True(bottom <= window.Bounds.Height + 1.0,
                $"{window.GetType().Name}: button '{btn.Content}' bottom ({bottom:F1}) clipped past window height ({window.Bounds.Height:F1}).");
        }
    }

    private static void AssertBodyInputsDoNotClipFont(Window window)
    {
        var inputs = window.GetVisualDescendants()
            .OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && c.Bounds.Height > 0 && c is TextBox or ComboBox or NumericUpDown);

        foreach (Control input in inputs)
        {
            double fontSize = input switch
            {
                TextBox tb => tb.FontSize,
                ComboBox cb => cb.FontSize,
                NumericUpDown nud => nud.FontSize,
                _ => 0
            };

            if (fontSize >= 20.0)
            {
                Assert.True(input.Bounds.Height >= fontSize + 6.0,
                    $"{window.GetType().Name}: {input.GetType().Name} ({input.Name}) height ({input.Bounds.Height:F1}) clips FontSize={fontSize:F1}.");
            }
        }
    }
}
