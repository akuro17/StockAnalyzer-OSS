using System.Reflection;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Theme;

public sealed class AppThemeResourceSyncTests
{
    private static readonly MethodInfo SyncThemeResourcesMethod =
        typeof(StockAnalyzer.Avalonia.App).GetMethod("SyncThemeResources", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static global::Avalonia.Media.Color ToAvColor(StockAnalyzer.Core.Models.IndicatorColor c) =>
        global::Avalonia.Media.Color.FromArgb(c.A, c.R, c.G, c.B);

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void SyncThemeResources_UnifiesBackgroundTiersWithChartBackground_SeparatesActionSecondary_AndSyncsAll12StockBrushes(bool dark)
    {
        var app = (StockAnalyzer.Avalonia.App)Application.Current!;
        var palette = dark ? ThemeColors.Dark : ThemeColors.Light;

        SyncThemeResourcesMethod.Invoke(app, new object[] { palette });

        var bg1 = Assert.IsType<global::Avalonia.Media.Color>(app.Resources["Color.Background.Primary"]);
        var bg2 = Assert.IsType<global::Avalonia.Media.Color>(app.Resources["Color.Background.Secondary"]);
        var bg3 = Assert.IsType<global::Avalonia.Media.Color>(app.Resources["Color.Background.Tertiary"]);
        Assert.Equal(ToAvColor(palette.ChartBackground), bg1);
        Assert.Equal(ToAvColor(palette.ShellBackground), bg1);
        Assert.Equal(ToAvColor(palette.ShellBackgroundSecondary), bg2);
        Assert.Equal(ToAvColor(palette.ShellBackgroundTertiary), bg3);
        Assert.Equal(bg1, bg2);
        Assert.Equal(bg1, bg3);

        var actionPrimary = Assert.IsType<SolidColorBrush>(app.Resources["Brush_ActionPrimary"]);
        var actionSecondary = Assert.IsType<SolidColorBrush>(app.Resources["Brush_ActionSecondary"]);
        Assert.Equal(ToAvColor(palette.ButtonBackground), actionPrimary.Color);
        Assert.Equal(ToAvColor(palette.ShellBackgroundSecondary), actionSecondary.Color);
        Assert.NotEqual(actionPrimary.Color, actionSecondary.Color);

        foreach (var stockKey in new[]
        {
            "Stock.Brush.Background",
            "Stock.Brush.Background.Hover",
            "Stock.Brush.Foreground",
            "Stock.Brush.Foreground.Inverse",
            "Stock.Brush.Border",
            "Stock.Brush.Accent",
            "Stock.Brush.Disabled",
            "Stock.Brush.Focus",
            "Stock.Brush.Bullish",
            "Stock.Brush.Bullish.Dark",
            "Stock.Brush.Bearish",
            "Stock.Brush.Bearish.Dark"
        })
        {
            Assert.IsType<SolidColorBrush>(app.Resources[stockKey]);
        }

        // Same-color sync reuses the existing mutable SolidColorBrush instance.
        var beforeBrush = Assert.IsType<SolidColorBrush>(app.Resources["Brush.Background.Secondary"]);
        SyncThemeResourcesMethod.Invoke(app, new object[] { palette });
        var afterBrush = Assert.IsType<SolidColorBrush>(app.Resources["Brush.Background.Secondary"]);
        Assert.Same(beforeBrush, afterBrush);
    }

    [AvaloniaFact]
    public void SyncThemeResources_ReplacesFrozenBrushSafely_AndDropsStaleAbaSequence()
    {
        var app = (StockAnalyzer.Avalonia.App)Application.Current!;
        var frozen = new SolidColorBrush(Colors.Magenta);
        // ImmutableSolidColorBrush implements ISolidColorBrush/IBrush; even if a custom frozen SolidColorBrush or IBrush is placed,
        // SyncThemeResources must replace or update without throwing.
        app.Resources["Brush.Background.Secondary"] = frozen.ToImmutable();

        SyncThemeResourcesMethod.Invoke(app, new object[] { ThemeColors.Light });
        var replaced = Assert.IsType<SolidColorBrush>(app.Resources["Brush.Background.Secondary"]);
        Assert.Equal(ToAvColor(ThemeColors.Light.ShellBackgroundSecondary), replaced.Color);

        // Advance through normal SyncThemeResources first so shared _appliedThemeSyncSeq stays small,
        // then replay sequence 1 to verify stale out-of-order updates are dropped.
        SyncThemeResourcesMethod.Invoke(app, new object[] { ThemeColors.Dark });
        SyncThemeResourcesMethod.Invoke(app, new object[] { ThemeColors.Dark });
        var darkPrimary = Assert.IsType<global::Avalonia.Media.Color>(app.Resources["Color.Background.Primary"]);
        Assert.Equal(ToAvColor(ThemeColors.Dark.ShellBackground), darkPrimary);

        app.ApplyThemeResourcesCore(ThemeColors.Light, 1);
        var stillDark = Assert.IsType<global::Avalonia.Media.Color>(app.Resources["Color.Background.Primary"]);
        Assert.Equal(ToAvColor(ThemeColors.Dark.ShellBackground), stillDark);
    }
}
