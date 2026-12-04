using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels.Dialogs;

public class ChartGeneralSettingsViewTests
{
    /// <summary>
    /// The ghost projection font size box must offer the whole range the ViewModel saves. A narrower range lowers a stored value as soon as the
    /// page is shown, and the next save writes the lowered value.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(8f)]
    [InlineData(32.5f)]
    [InlineData(48f)]
    public void TheGhostFontSizeBox_KeepsEveryValueTheViewModelSaves(float size)
    {
        var vm = new ChartGeneralSettingsViewModel(new MockChartSettingsManager(), NullLogger<ChartGeneralSettingsViewModel>.Instance)
        {
            GhostProjectionFontSize = size,
        };
        var view = new global::StockAnalyzer.Avalonia.Views.Dialogs.ChartGeneralSettingsView { DataContext = vm };
        var window = new Window { Content = view, Width = 800, Height = 900 };
        window.Show();
        try
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            // The font size box is the only one on the page with the "0.0" format and a step of 1.
            NumericUpDown box = view.GetVisualDescendants().OfType<NumericUpDown>().Single(n => n.FormatString == "0.0" && n.Increment == 1.0m);

            Assert.Equal(ChartSettingsConstants.MinDrawingFontSizeDecimal, box.Minimum);
            Assert.Equal(ChartSettingsConstants.MaxDrawingFontSizeDecimal, box.Maximum);
            Assert.Equal((decimal)size, box.Value);
            Assert.Equal(size, vm.GhostProjectionFontSize);
        }
        finally
        {
            window.Close();
        }
    }
}
