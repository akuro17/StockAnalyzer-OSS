using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Avalonia.Views.Controls;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views.Controls;

/// <summary>
/// The "?" help button: it opens with Enter / Space / click, closes with Escape, never reaches the default button or the Escape binding of the window,
/// shows only one popup and hides itself without text. The host window of the key tests holds no ScrollViewer: a real key press cannot be used headless
/// while a ScrollViewer has AllowAutoHide=False (SA_UI_SUBWINDOW_STANDARD 5.1 / the dispatcher loop guard).
/// The Space key cannot be tested headless: any Button (without a flyout too) ends in "Dispatcher job loop detected" on a Space press; Space is the standard
/// Button key and the control adds nothing to it (manual check M-8).
/// </summary>
[Collection("LocalizationSharedState")]
public sealed class HelpTipTests
{
    private const string HelpText = "Allowed range: 0 or more and less than 1.";

    private sealed class Rig
    {
        public required Window Window { get; init; }
        public required HelpTip Tip { get; init; }
        public required Button DefaultButton { get; init; }
        public int DefaultClicks { get; set; }
        public int ClosingCount { get; set; }
    }

    /// <summary>A sub-window like the real ones: Escape closes it (SubWindowKeys), a default button reacts to Enter, no ScrollViewer.</summary>
    private static Rig CreateRig(string? text = HelpText)
    {
        LocalizationManager.Instance.Initialize("en");
        var tip = new HelpTip { Text = text };
        var defaultButton = new Button { Content = "OK", IsDefault = true };
        var window = new Window { Width = 400, Height = 300, Content = new StackPanel { Children = { defaultButton, tip } } };
        var rig = new Rig { Window = window, Tip = tip, DefaultButton = defaultButton };
        defaultButton.Click += (_, _) => rig.DefaultClicks++;
        window.Closing += (_, _) => rig.ClosingCount++;
        SubWindowKeys.CloseOnEscape(window);
        window.Show();
        tip.TriggerButton.Focus();
        return rig;
    }

    private static void Press(Rig rig, PhysicalKey key) => rig.Window.KeyPressQwerty(key, RawInputModifiers.None);

    [AvaloniaFact]
    public void TheButton_IsFocusable_AndHasANameAndTheHelpTextForAScreenReader()
    {
        var rig = CreateRig();
        try
        {
            Button button = rig.Tip.TriggerButton;
            Assert.True(button.Focusable);
            Assert.True(button.IsTabStop);
            Assert.Same(button, rig.Window.FocusManager!.GetFocusedElement());
            Assert.Equal(LocalizationManager.Instance["Common_Help"], AutomationProperties.GetName(button));
            Assert.Equal("Help", AutomationProperties.GetName(button));
            Assert.Equal(HelpText, AutomationProperties.GetHelpText(button));
            Assert.True(button.Bounds.Width >= StockAnalyzer.Avalonia.Common.HelpTipUiLayout.HitTargetSize && button.Bounds.Height >= StockAnalyzer.Avalonia.Common.HelpTipUiLayout.HitTargetSize,
                $"HelpTip trigger hit area must be >= 24x24 DIP, got {button.Bounds.Width}x{button.Bounds.Height}");
            var visualBadge = Assert.IsType<Border>(button.Content);
            Assert.Equal(StockAnalyzer.Avalonia.Common.HelpTipUiLayout.Diameter, visualBadge.Bounds.Width, 0.5);
            Assert.Equal(StockAnalyzer.Avalonia.Common.HelpTipUiLayout.Diameter, visualBadge.Bounds.Height, 0.5);
        }
        finally { rig.Window.Close(); }
    }

    [AvaloniaFact]
    public void T1_Enter_OpensTheFlyout_WithoutPressingTheDefaultButtonOrClosingTheWindow()
    {
        var rig = CreateRig();
        try
        {
            Press(rig, PhysicalKey.Enter);

            Assert.True(rig.Tip.IsFlyoutOpen);
            Assert.Equal(0, rig.DefaultClicks);
            Assert.Equal(0, rig.ClosingCount);
        }
        finally { rig.Window.Close(); }
    }

    [AvaloniaFact]
    public void T2_Escape_ClosesOnlyTheFlyout_AndASecondEscapeClosesTheWindow()
    {
        var rig = CreateRig();
        try
        {
            Press(rig, PhysicalKey.Enter);
            Assert.True(rig.Tip.IsFlyoutOpen);

            Press(rig, PhysicalKey.Escape);
            Assert.False(rig.Tip.IsFlyoutOpen);
            Assert.Equal(0, rig.ClosingCount);
            Assert.True(rig.Window.IsVisible);

            Press(rig, PhysicalKey.Escape);
            Assert.Equal(1, rig.ClosingCount);
        }
        finally { rig.Window.Close(); }
    }

    [AvaloniaFact]
    public void T3_Escape_ClosesOnlyTheFlyout_WhereverTheFocusIsWhileItIsOpen()
    {
        var rig = CreateRig();
        try
        {
            Press(rig, PhysicalKey.Enter);
            Assert.True(rig.Tip.IsFlyoutOpen);

            // The flyout content may or may not take the focus. Either way the first Escape must close only the flyout.
            var focused = rig.Window.FocusManager!.GetFocusedElement() as Visual;
            bool focusStaysOnTheButton = ReferenceEquals(focused, rig.Tip.TriggerButton);
            if (!focusStaysOnTheButton)
            {
                Assert.NotNull(focused);
                Assert.NotSame(rig.Window, focused);
            }

            Press(rig, PhysicalKey.Escape);

            Assert.False(rig.Tip.IsFlyoutOpen);
            Assert.Equal(0, rig.ClosingCount);
            Assert.Equal(0, rig.DefaultClicks);
        }
        finally { rig.Window.Close(); }
    }

    [AvaloniaFact]
    public void T4_HasNoToolTip_SoTheFlyoutIsTheOnlyPopup()
    {
        var rig = CreateRig();
        try
        {
            Button button = rig.Tip.TriggerButton;
            Assert.Null(ToolTip.GetTip(button));
            Assert.Null(ToolTip.GetTip(rig.Tip));

            rig.Window.MouseMove(button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), rig.Window)!.Value);
            Press(rig, PhysicalKey.Enter);

            Assert.True(rig.Tip.IsFlyoutOpen);
            Assert.False(ToolTip.GetIsOpen(button));
            Assert.Null(ToolTip.GetTip(button));
            Assert.Equal(HelpText, AutomationProperties.GetHelpText(button));
        }
        finally { rig.Window.Close(); }
    }

    [AvaloniaFact]
    public void T5_WithoutText_TheWholeControlIsHidden_AndAnOpenFlyoutIsClosed()
    {
        var rig = CreateRig();
        try
        {
            Assert.True(rig.Tip.IsVisible);
            Press(rig, PhysicalKey.Enter);
            Assert.True(rig.Tip.IsFlyoutOpen);

            rig.Tip.Text = string.Empty;

            Assert.False(rig.Tip.IsVisible);
            Assert.False(rig.Tip.IsFlyoutOpen);

            rig.Tip.Text = HelpText;
            Assert.True(rig.Tip.IsVisible);
        }
        finally { rig.Window.Close(); }
    }

    [AvaloniaFact]
    public void ANewControlWithoutText_IsHidden()
    {
        Assert.False(new HelpTip().IsVisible);
        Assert.False(new HelpTip { Text = "  " }.IsVisible);
    }

    // ---- Locale and placement: the RL and Portfolio RL cost labels ----

    private static string AvaloniaPath(params string[] parts) => Path.Combine(new[] { TestRepositoryRoot.Find(), "StockAnalyzer.Avalonia" }.Concat(parts).ToArray());

    private static Dictionary<string, string> LoadLocale(string fileName)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(AvaloniaPath("Resources", "Locales", fileName)));
        return document.RootElement.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.String)
            .ToDictionary(p => p.Name, p => p.Value.GetString() ?? string.Empty);
    }

    [Theory]
    [InlineData("en.json", "Slippage ratio", "Liquidation penalty ratio", "Allowed range: 0 or more and less than 1.", "Help")]
    // Non-English locale values are written as \u escapes: the source stays English-only.
    [InlineData("ja.json", "\u30B9\u30EA\u30C3\u30DA\u30FC\u30B8\u6BD4\u7387", "\u5F37\u5236\u6E05\u7B97\u30DA\u30CA\u30EB\u30C6\u30A3\u6BD4\u7387", "\u6307\u5B9A\u3067\u304D\u308B\u7BC4\u56F2: 0 \u4EE5\u4E0A 1 \u672A\u6E80\u3002", "\u30D8\u30EB\u30D7")]
    public void TheRlCostLabels_HaveNoRangeInParentheses_AndTheRangeIsInTheHelpKeys(string localeFile, string slippage, string liquidation, string help, string common)
    {
        var locale = LoadLocale(localeFile);

        Assert.Equal(slippage, locale["Rl.Slippage"]);
        Assert.Equal(liquidation, locale["Rl.Liquidation"]);
        Assert.Equal(help, locale["Rl.Help.Slippage"]);
        Assert.Equal(help, locale["Rl.Help.Liquidation"]);
        Assert.Equal(common, locale["Common_Help"]);
    }

    [Theory]
    [InlineData("RlTrainingWindow.axaml")]
    [InlineData("PortfolioRlWindow.axaml")]
    public void TheCostWindows_PlaceAHelpTipForEachOfTheTwoRatios_AfterTheirInput(string view)
    {
        string xaml = File.ReadAllText(AvaloniaPath("Views", view));

        foreach (var (label, helpKey) in new[] { ("Rl.Slippage", "Rl.Help.Slippage"), ("Rl.Liquidation", "Rl.Help.Liquidation") })
        {
            int tipIndex = xaml.IndexOf($"<controls:HelpTip Grid.Column=\"1\" Margin=\"{{x:Static ui:HelpTipUiLayout.LabelGapMargin}}\" Text=\"{{l:Localize {helpKey}}}\"", System.StringComparison.Ordinal);
            Assert.True(tipIndex >= 0, $"{view} has no HelpTip with {helpKey}.");

            // The input (the element that carries the label as its automation name) is declared before the HelpTip, so Tab stops on the "?" right after the input.
            int inputIndex = xaml.LastIndexOf($"AutomationProperties.Name=\"{{l:Localize {label}}}\"", tipIndex, System.StringComparison.Ordinal);
            Assert.True(inputIndex >= 0 && inputIndex < tipIndex, $"{view}: the input of {label} must come before its HelpTip.");
        }
    }
}
