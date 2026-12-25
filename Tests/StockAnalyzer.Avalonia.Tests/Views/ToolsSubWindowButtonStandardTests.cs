using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SkiaSharp;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Avalonia.Views.Backtest;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// Verifies SA_UI_SUBWINDOW_STANDARD §4.1 button theme compliance (PrimaryButtonStyle vs SecondaryButtonStyle),
/// Japanese/scaled non-clipping sizing, and glyph color/luminance uniformity across "Cancel".
/// </summary>
[Collection("LocalizationSharedState")]
public sealed class ToolsSubWindowButtonStandardTests
{
    private static void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static ControlTheme RequireTheme(string key)
        => Assert.IsType<ControlTheme>(Application.Current!.FindResource(key));

    private static void AssertPrimaryButton(Button button, string context)
    {
        var primary = RequireTheme("PrimaryButtonStyle");
        Assert.True(ReferenceEquals(button.Theme, primary),
            $"{context}: '{button.Content}' must use PrimaryButtonStyle (found Theme={button.Theme}, Classes=[{string.Join(",", button.Classes)}])");
        Assert.False(button.Classes.Contains("accent"),
            $"{context}: '{button.Content}' should use PrimaryButtonStyle rather than ad-hoc Classes=\"accent\"");
    }

    private static void AssertSecondaryButton(Button button, string context)
    {
        var secondary = RequireTheme("SecondaryButtonStyle");
        Assert.True(ReferenceEquals(button.Theme, secondary),
            $"{context}: '{button.Content}' must use SecondaryButtonStyle (found Theme={button.Theme}, Classes=[{string.Join(",", button.Classes)}])");
        Assert.False(button.Classes.Contains("accent"),
            $"{context}: '{button.Content}' must NOT use Classes=\"accent\"");
    }

    private static Button FindByLocalizedContent(Window window, string localeKey)
    {
        string text = LocalizationManager.Instance[localeKey];
        return window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, text));
    }

    private static (SettingsWindow Window, SettingsViewModel ViewModel, ServiceProvider Provider) MountSettingsWindow()
    {
        var theme = new ThemeManager();
        var dialogs = new Mock<IDialogService>();
        var services = new ServiceCollection();
        services.AddSingleton<IThemeManager>(theme);
        services.AddTransient<ThemeSettingsViewModel>();
        services.AddSingleton(dialogs.Object);
        var provider = services.BuildServiceProvider();
        var vm = new SettingsViewModel(provider);
        vm.SelectedCategory = SettingsConstants.Categories.First(c => c.Key == SettingsConstants.Keys.Theme);
        var window = new SettingsWindow { DataContext = vm };
        window.Show();
        Pump();
        return (window, vm, provider);
    }

    private static FilterSettingsWindow MountFilterSettingsWindow()
    {
        var localization = new Mock<ILocalizationService>();
        localization.Setup(l => l.GetString(It.IsAny<string>())).Returns((string key) => LocalizationManager.Instance[key]);
        var vm = new FilterSettingsViewModel(new FilterSettings(), localization.Object, new WatchlistColumnRegistryWrapper(), Mock.Of<ITemplateService>());
        var window = new FilterSettingsWindow { DataContext = vm };
        window.Show();
        Pump();
        return window;
    }

    private static (IndicatorPropertiesDialog Window, IndicatorPropertiesViewModel ViewModel) MountIndicatorPropertiesDialog()
    {
        var settings = new CoreIndicatorSettings
        {
            Id = "test_sma",
            TypeEnum = IndicatorType.SMA,
            Category = CoreIndicatorCategory.Trend,
            IsEnabled = true,
            IsOverlay = true,
            Color = new IndicatorColor(255, 0, 200, 255)
        };
        var vm = new IndicatorPropertiesViewModel(
            settings,
            new CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger(),
            new SynchronousDispatcherService());
        var window = new IndicatorPropertiesDialog { DataContext = vm };
        window.Show();
        Pump();
        return (window, vm);
    }

    private static (IndicatorSettingsWindow Window, IndicatorSettingsDialogViewModel ViewModel) MountIndicatorSettingsWindow()
    {
        var vm = new IndicatorSettingsDialogViewModel(
            Mock.Of<IDialogService>(),
            IndicatorFactory.Default,
            Mock.Of<IToastNotificationService>(),
            Mock.Of<ITemplateService>(),
            Mock.Of<IIndicatorUserDefaultService>());
        var window = new IndicatorSettingsWindow { DataContext = vm };
        window.Show();
        Pump();
        return (window, vm);
    }

    private static (int MaxDeviation, SKColor WorstSample, int WorstX, List<(int X, double Intensity)> ColumnPeaks) MeasureColorLine(
        SKBitmap bmp,
        int x0,
        int x1,
        int y0,
        int y1,
        SKColor bg,
        Color fgColor)
    {
        double dr = fgColor.R - bg.Red;
        double dg = fgColor.G - bg.Green;
        double db = fgColor.B - bg.Blue;
        double denom = dr * dr + dg * dg + db * db;
        Assert.True(denom > 0);

        int maxDev = 0;
        var worst = default(SKColor);
        int worstX = -1;
        var colPeaks = new List<(int X, double Intensity)>();

        for (int x = x0; x <= x1; x++)
        {
            double maxIntensity = 0;
            for (int y = y0; y <= y1; y++)
            {
                var p = bmp.GetPixel(x, y);
                double pr = p.Red - bg.Red;
                double pg = p.Green - bg.Green;
                double pb = p.Blue - bg.Blue;
                double t = Math.Clamp((pr * dr + pg * dg + pb * db) / denom, 0.0, 1.0);
                if (t > maxIntensity) maxIntensity = t;
                int dev = Math.Max(
                    (int)Math.Round(Math.Abs(p.Red - (bg.Red + t * dr))),
                    Math.Max(
                        (int)Math.Round(Math.Abs(p.Green - (bg.Green + t * dg))),
                        (int)Math.Round(Math.Abs(p.Blue - (bg.Blue + t * db)))));
                if (dev > maxDev)
                {
                    maxDev = dev;
                    worst = p;
                    worstX = x;
                }
            }
            if (maxIntensity > 0.15)
            {
                colPeaks.Add((x, maxIntensity));
            }
        }

        return (maxDev, worst, worstX, colPeaks);
    }

    [AvaloniaFact]
    public void SettingsWindow_FooterButtons_FollowPrimaryAndSecondaryStandard()
    {
        using var _ = new UiLanguage("en");
        var (window, vm, provider) = MountSettingsWindow();
        try
        {
            AssertSecondaryButton(FindByLocalizedContent(window, "Btn_ResetToDefault"), nameof(SettingsWindow));
            AssertPrimaryButton(FindByLocalizedContent(window, "Btn_OK"), nameof(SettingsWindow));
            AssertSecondaryButton(FindByLocalizedContent(window, "Btn_Cancel"), nameof(SettingsWindow));
            AssertPrimaryButton(FindByLocalizedContent(window, "Btn_Apply"), nameof(SettingsWindow));
        }
        finally
        {
            window.Close();
            vm.Dispose();
            provider.Dispose();
        }
    }

    [AvaloniaFact]
    public void FilterSettingsWindow_FooterButtons_FollowPrimaryAndSecondaryStandard()
    {
        using var _ = new UiLanguage("en");
        var window = MountFilterSettingsWindow();
        try
        {
            AssertPrimaryButton(FindByLocalizedContent(window, "Btn_OK"), nameof(FilterSettingsWindow));
            AssertSecondaryButton(FindByLocalizedContent(window, "Btn_Cancel"), nameof(FilterSettingsWindow));
            AssertPrimaryButton(FindByLocalizedContent(window, "Btn_Apply"), nameof(FilterSettingsWindow));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void IndicatorPropertiesDialog_FooterButtons_FollowPrimaryAndSecondaryStandard()
    {
        using var _ = new UiLanguage("en");
        var (window, vm) = MountIndicatorPropertiesDialog();
        try
        {
            AssertSecondaryButton(FindByLocalizedContent(window, "Btn_Reset"), nameof(IndicatorPropertiesDialog));
            AssertPrimaryButton(FindByLocalizedContent(window, "Btn_OK"), nameof(IndicatorPropertiesDialog));
            AssertSecondaryButton(FindByLocalizedContent(window, "Btn_Cancel"), nameof(IndicatorPropertiesDialog));
            AssertPrimaryButton(FindByLocalizedContent(window, "Btn_Apply"), nameof(IndicatorPropertiesDialog));
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
    }

    [AvaloniaFact]
    public void IndicatorSettingsWindow_And_BacktestWindow_And_ScreenerWindow_FollowStandard()
    {
        using var _ = new UiLanguage("en");

        var (indWin, indVm) = MountIndicatorSettingsWindow();
        try
        {
            AssertSecondaryButton(FindByLocalizedContent(indWin, "Btn_Reset"), nameof(IndicatorSettingsWindow));
            AssertPrimaryButton(FindByLocalizedContent(indWin, "Btn_OK"), nameof(IndicatorSettingsWindow));
            AssertSecondaryButton(FindByLocalizedContent(indWin, "Btn_Cancel"), nameof(IndicatorSettingsWindow));
            AssertPrimaryButton(FindByLocalizedContent(indWin, "Btn_Apply"), nameof(IndicatorSettingsWindow));
        }
        finally
        {
            indWin.Close();
            indVm.Dispose();
        }

        var btWin = new BacktestWindow();
        try
        {
            btWin.Show();
            Pump();
            AssertPrimaryButton(FindByLocalizedContent(btWin, "Backtest_Btn_Run"), nameof(BacktestWindow));
            AssertSecondaryButton(FindByLocalizedContent(btWin, "Btn_Cancel"), nameof(BacktestWindow));
            AssertSecondaryButton(FindByLocalizedContent(btWin, "Btn_Reset"), nameof(BacktestWindow));
        }
        finally
        {
            btWin.Close();
        }

        var scWin = new ScreenerWindow { DataContext = new ScreenerViewModel() };
        try
        {
            scWin.Show();
            Pump();
            AssertPrimaryButton(FindByLocalizedContent(scWin, "Btn_Scan"), nameof(ScreenerWindow));
            AssertSecondaryButton(FindByLocalizedContent(scWin, "Btn_Cancel"), nameof(ScreenerWindow));
        }
        finally
        {
            scWin.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("SecondaryButtonStyle")]
    [InlineData("PrimaryButtonStyle")]
    public void CancelButton_FinalGlyphL_HasSameColorBalanceAsPrecedingCharacters(string themeKey)
    {
        using var _ = new UiLanguage("en");
        var theme = RequireTheme(themeKey);
        var button = new Button
        {
            Content = LocalizationManager.Instance["Btn_Cancel"],
            Theme = theme,
            MinWidth = 100,
            MinHeight = 36,
            HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            VerticalContentAlignment = global::Avalonia.Layout.VerticalAlignment.Center
        };
        var host = new Border
        {
            Width = 160,
            Height = 64,
            Background = new SolidColorBrush(Color.Parse("#FF181A20")),
            Child = button
        };
        var window = new Window { Width = 160, Height = 64, Content = host };
        try
        {
            window.Show();
            Pump();

            using var rtb = new RenderTargetBitmap(new PixelSize(160, 64), new Vector(96, 96));
            rtb.Render(host);
            using var ms = new MemoryStream();
            rtb.Save(ms);
            using var bmp = SKBitmap.Decode(ms.ToArray());
            Assert.NotNull(bmp);

            var bg = bmp!.GetPixel(40, 20);
            var fgColor = Assert.IsType<SolidColorBrush>(button.Foreground).Color;
            var (maxDev, worst, worstX, _) = MeasureColorLine(bmp, 36, 124, 22, 42, bg, fgColor);

            Assert.True(maxDev <= 4,
                $"{themeKey} Cancel glyph pixels deviate from bg->fg color line (maxDeviation={maxDev} at x={worstX}: RGB=({worst.Red},{worst.Green},{worst.Blue}), bg=({bg.Red},{bg.Green},{bg.Blue}), fg=({fgColor.R},{fgColor.G},{fgColor.B}))");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ScreenerAndBacktest_CancelButtons_HaveNoColorFringingAndNoClipping()
    {
        using var _ = new UiLanguage("en");
        var results = new List<string>();

        static string CheckCancelButton(Button cancel, string name)
        {
            var presenter = cancel.GetVisualDescendants().OfType<ContentPresenter>().Single();
            var accessText = presenter.GetVisualDescendants().OfType<AccessText>().Single();
            Assert.True(accessText.Bounds.Width <= presenter.Bounds.Width + 0.5,
                $"{name} Cancel text ({accessText.Bounds.Width:F2}) overflows ContentPresenter ({presenter.Bounds.Width:F2})");
            Assert.Equal(TextRenderingMode.Antialias, RenderOptions.GetTextRenderingMode(accessText));

            var parent = Assert.IsAssignableFrom<Control>(cancel.Parent);
            var pos = cancel.TranslatePoint(new global::Avalonia.Point(0, 0), parent)!.Value;
            int pw = Math.Max(1, (int)Math.Ceiling(parent.Bounds.Width));
            int ph = Math.Max(1, (int)Math.Ceiling(parent.Bounds.Height));
            using var rtb = new RenderTargetBitmap(new PixelSize(pw, ph), new Vector(96, 96));
            rtb.Render(parent);
            using var ms = new MemoryStream();
            rtb.Save(ms);
            using var bmp = SKBitmap.Decode(ms.ToArray());
            Assert.NotNull(bmp);

            int bx0 = Math.Max(0, (int)Math.Floor(pos.X) + 4);
            int bx1 = Math.Min(pw - 1, (int)Math.Ceiling(pos.X + cancel.Bounds.Width) - 4);
            int by0 = Math.Max(0, (int)Math.Floor(pos.Y) + 4);
            int by1 = Math.Min(ph - 1, (int)Math.Ceiling(pos.Y + cancel.Bounds.Height) - 4);

            var bg = bmp!.GetPixel(bx0 + 4, (by0 + by1) / 2);
            var fgColor = Assert.IsType<SolidColorBrush>(cancel.Foreground).Color;
            var (maxDev, worst, worstX, colPeaks) = MeasureColorLine(bmp, bx0, bx1, by0, by1, bg, fgColor);

            Assert.True(maxDev <= 4,
                $"{name} Cancel (enabled={cancel.IsEffectivelyEnabled}) maxDev={maxDev} at x={worstX} RGB=({worst.Red},{worst.Green},{worst.Blue})");

            Assert.True(colPeaks.Count >= 10, $"{name} Cancel rendered too few glyph columns ({colPeaks.Count})");
            double precedingPeak = colPeaks.Take(colPeaks.Count - 3).Max(c => c.Intensity);
            double lastGlyphPeak = colPeaks.TakeLast(2).Max(c => c.Intensity);
            if (lastGlyphPeak < precedingPeak * 0.90)
                return $"{name}: FAIL l={lastGlyphPeak:F3} vs Cance={precedingPeak:F3} bounds={cancel.Bounds} tail=[{string.Join(", ", colPeaks.TakeLast(6).Select(c => $"x={c.X}:{c.Intensity:F2}"))}]";
            return string.Empty;
        }

        var scWin = new ScreenerWindow { DataContext = new ScreenerViewModel() };
        try
        {
            scWin.Show();
            Pump();
            var r = CheckCancelButton(FindByLocalizedContent(scWin, "Btn_Cancel"), nameof(ScreenerWindow));
            if (r.Length > 0) results.Add(r);
        }
        finally { scWin.Close(); }

        var btWin = new BacktestWindow();
        try
        {
            btWin.Show();
            Pump();
            var r = CheckCancelButton(FindByLocalizedContent(btWin, "Btn_Cancel"), nameof(BacktestWindow));
            if (r.Length > 0) results.Add(r);
        }
        finally { btWin.Close(); }

        var (indWin, indVm) = MountIndicatorSettingsWindow();
        try
        {
            var r = CheckCancelButton(FindByLocalizedContent(indWin, "Btn_Cancel"), nameof(IndicatorSettingsWindow));
            if (r.Length > 0) results.Add(r);
        }
        finally { indWin.Close(); indVm.Dispose(); }

        var (setWin, setVm, setProvider) = MountSettingsWindow();
        try
        {
            var r = CheckCancelButton(FindByLocalizedContent(setWin, "Btn_Cancel"), nameof(SettingsWindow));
            if (r.Length > 0) results.Add(r);
        }
        finally { setWin.Close(); setVm.Dispose(); setProvider.Dispose(); }

        Assert.True(results.Count == 0, string.Join(" | ", results));
    }

    [AvaloniaFact]
    public void JapaneseLocalization_FooterCancelButtons_DoNotClipText()
    {
        using var _ = new UiLanguage("ja");

        static void AssertNoClip(Button button, string context)
        {
            var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().Single();
            var accessText = presenter.GetVisualDescendants().OfType<AccessText>().Single();
            Assert.True(accessText.Bounds.Width <= presenter.Bounds.Width + 0.5,
                $"{context} '{button.Content}' text ({accessText.Bounds.Width:F2}) overflows ContentPresenter ({presenter.Bounds.Width:F2})");
        }

        var (setWin, setVm, setProvider) = MountSettingsWindow();
        try { AssertNoClip(FindByLocalizedContent(setWin, "Btn_Cancel"), nameof(SettingsWindow)); }
        finally { setWin.Close(); setVm.Dispose(); setProvider.Dispose(); }

        var filterWin = MountFilterSettingsWindow();
        try { AssertNoClip(FindByLocalizedContent(filterWin, "Btn_Cancel"), nameof(FilterSettingsWindow)); }
        finally { filterWin.Close(); }

        var (propWin, propVm) = MountIndicatorPropertiesDialog();
        try { AssertNoClip(FindByLocalizedContent(propWin, "Btn_Cancel"), nameof(IndicatorPropertiesDialog)); }
        finally { propWin.Close(); propVm.Dispose(); }

        var (indWin, indVm) = MountIndicatorSettingsWindow();
        try { AssertNoClip(FindByLocalizedContent(indWin, "Btn_Cancel"), nameof(IndicatorSettingsWindow)); }
        finally { indWin.Close(); indVm.Dispose(); }

        var scWin = new ScreenerWindow { DataContext = new ScreenerViewModel() };
        try
        {
            scWin.Show();
            Pump();
            AssertNoClip(FindByLocalizedContent(scWin, "Btn_Cancel"), nameof(ScreenerWindow));
        }
        finally { scWin.Close(); }

        var btWin = new BacktestWindow();
        try
        {
            btWin.Show();
            Pump();
            AssertNoClip(FindByLocalizedContent(btWin, "Btn_Cancel"), nameof(BacktestWindow));
        }
        finally { btWin.Close(); }
    }
}
