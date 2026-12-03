using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Views.Controls;
using StockAnalyzer.Avalonia.Views.Dialogs;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

[Collection("LocalizationSharedState")]
public class AddTickerWindowTests
{
    [AvaloniaFact]
    public void AddTickerWindow_ShouldInitializeWithoutCrashing()
    {
        var window = new AddTickerWindow();
        Assert.NotNull(window);
    }

    [AvaloniaFact]
    public void TheFileFormat_IsExplainedFromAHelpTipNextToTheImportButton_NotAsAlwaysVisibleText()
    {
        LocalizationManager.Instance.Initialize("en");
        var window = new AddTickerWindow();
        window.Show();
        try
        {
            string format = LocalizationManager.Instance["AddTicker_FormatHelp"];
            var tips = window.GetVisualDescendants().OfType<HelpTip>().ToList();

            var tip = Assert.Single(tips);
            Assert.Equal(format, tip.Text);
            Assert.True(tip.IsVisible);
            Assert.True(tip.TriggerButton.Focusable);

            // The explanation lives in the flyout only; no plain text with the same words stays on the window.
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<global::Avalonia.Controls.TextBlock>(), t => t.Text == format);
        }
        finally { window.Close(); }
    }
}
