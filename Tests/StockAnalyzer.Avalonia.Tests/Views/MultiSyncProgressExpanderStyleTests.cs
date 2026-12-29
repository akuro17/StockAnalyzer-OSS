using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// Verifies that MultiSyncProgressWindow ("Sync Progress") renders its collapsible Advanced Sync Settings
/// Expander header/body and DataGridColumnHeader/filler header with Brush.Background.Primary
/// across Light/Dark themes, live theme switches, hover/pressed states, and keyboard focus.
/// </summary>
[Collection("LocalizationSharedState")]
public sealed class MultiSyncProgressExpanderStyleTests
{
    private static readonly MethodInfo SyncThemeResourcesMethod =
        typeof(StockAnalyzer.Avalonia.App).GetMethod("SyncThemeResources", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static Color ToAvColor(IndicatorColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    private static Color GetSolidColor(IBrush? brush)
    {
        var solid = Assert.IsAssignableFrom<ISolidColorBrush>(brush);
        Assert.Equal(255, solid.Color.A);
        return solid.Color;
    }

    private static void ApplyPalette(ThemeColors palette)
    {
        var app = (StockAnalyzer.Avalonia.App)Application.Current!;
        SyncThemeResourcesMethod.Invoke(app, new object[] { palette });
        Pump();
    }

    private static MultiSyncProgressWindow MountWindowWithRows()
    {
        var watchlist = new Mock<IWatchlistManager>();
        watchlist.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile>());
        var tickerListVm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: new Mock<IPythonService>().Object,
            messenger: new WeakReferenceMessenger(),
            dispatcherService: new SynchronousDispatcherService(),
            watchlistManager: watchlist.Object,
            portfolioManager: null!,
            dialogService: new Mock<IDialogService>().Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        var vm = new MultiSyncProgressViewModel(tickerListVm);
        for (int i = 0; i < 12; i++)
        {
            vm.AddItem(new SyncItemViewModel(new SyncItemModel($"SYM{i:00}", "D1")));
        }

        var window = new MultiSyncProgressWindow { DataContext = vm };
        window.Show();
        Pump();
        return window;
    }

    private static global::Avalonia.Point CenterInWindow(Window window, Visual visual)
    {
        var pt = visual.TranslatePoint(new global::Avalonia.Point(visual.Bounds.Width / 2.0, visual.Bounds.Height / 2.0), window);
        Assert.True(pt.HasValue, $"Could not translate center point for {visual.GetType().Name}");
        return pt!.Value;
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExpanderAndDataGridHeaders_MatchPrimaryBackgroundAndBorders_InBothThemesAndStates(bool isDark)
    {
        ThemeColors palette = isDark ? ThemeColors.Dark : ThemeColors.Light;
        Color expectedBg = ToAvColor(palette.ShellBackground);
        Color expectedBorder = ToAvColor(palette.ShellBorder);
        Color expectedText = ToAvColor(palette.ShellText);
        Color expectedDisabledText = ToAvColor(palette.ShellDisabledText);

        ApplyPalette(palette);
        var window = MountWindowWithRows();
        try
        {
            var expander = window.GetVisualDescendants().OfType<Expander>().Single();
            var headerToggle = expander.GetVisualDescendants().OfType<ToggleButton>()
                .Single(t => t.Name == "ExpanderHeader");
            var toggleBg = headerToggle.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "ToggleButtonBackground");
            var chevron = headerToggle.GetVisualDescendants().OfType<global::Avalonia.Controls.Shapes.Path>()
                .Single(p => p.Name == "ExpandCollapseChevron");
            var expanderContent = expander.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "ExpanderContent");

            foreach (bool expanded in new[] { true, false })
            {
                expander.IsExpanded = expanded;
                Pump();

                Assert.Equal(expectedBg, GetSolidColor(toggleBg.Background));
                Assert.Equal(expectedBorder, GetSolidColor(toggleBg.BorderBrush));
                Assert.Equal(expectedText, GetSolidColor(headerToggle.Foreground));
                Assert.Equal(expectedText, GetSolidColor(chevron.Stroke));

                if (expanded)
                {
                    Assert.Equal(expectedBg, GetSolidColor(expanderContent.Background));
                    Assert.Equal(expectedBorder, GetSolidColor(expanderContent.BorderBrush));
                }
            }

            var grid = window.GetVisualDescendants().OfType<DataGrid>().Single();
            Assert.Equal(expectedBorder, GetSolidColor(grid.HorizontalGridLinesBrush));

            var headersPresenter = grid.GetVisualDescendants().OfType<DataGridColumnHeadersPresenter>()
                .Single(p => p.Name == "PART_ColumnHeadersPresenter");
            Assert.Equal(expectedBg, GetSolidColor(headersPresenter.Background));

            var columnHeaders = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().ToList();
            Assert.Equal(6, grid.Columns.Count);
            Assert.True(columnHeaders.Count >= grid.Columns.Count);
            foreach (var colHeader in columnHeaders)
            {
                Color expectedColText = colHeader.IsEnabled ? expectedText : expectedDisabledText;
                Assert.Equal(expectedBg, GetSolidColor(colHeader.Background));
                Assert.Equal(expectedColText, GetSolidColor(colHeader.Foreground));
                Assert.Equal(expectedBorder, GetSolidColor(colHeader.BorderBrush));
                Assert.False(colHeader.AreSeparatorsVisible);
            }
        }
        finally
        {
            window.Close();
            ApplyPalette(ThemeColors.Dark);
        }
    }

    [AvaloniaFact]
    public void ExpanderAndDataGridHeaders_FollowLiveThemeAndCustomShellBackgroundChanges()
    {
        ApplyPalette(ThemeColors.Light);
        var window = MountWindowWithRows();
        try
        {
            var expander = window.GetVisualDescendants().OfType<Expander>().Single();
            expander.IsExpanded = false;
            Pump();

            var toggleBg = expander.GetVisualDescendants().OfType<ToggleButton>()
                .Single(t => t.Name == "ExpanderHeader")
                .GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "ToggleButtonBackground");
            var grid = window.GetVisualDescendants().OfType<DataGrid>().Single();
            var colHeader = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First();
            var fillerOrTrailingHeader = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().Last();
            var headersPresenter = grid.GetVisualDescendants().OfType<DataGridColumnHeadersPresenter>()
                .Single(p => p.Name == "PART_ColumnHeadersPresenter");

            Assert.Equal(ToAvColor(ThemeColors.Light.ShellBackground), GetSolidColor(toggleBg.Background));
            Assert.Equal(ToAvColor(ThemeColors.Light.ShellBackground), GetSolidColor(colHeader.Background));
            Assert.Equal(ToAvColor(ThemeColors.Light.ShellBackground), GetSolidColor(fillerOrTrailingHeader.Background));
            Assert.Equal(ToAvColor(ThemeColors.Light.ShellBackground), GetSolidColor(headersPresenter.Background));

            ApplyPalette(ThemeColors.Dark);
            Assert.Equal(ToAvColor(ThemeColors.Dark.ShellBackground), GetSolidColor(toggleBg.Background));
            Assert.Equal(ToAvColor(ThemeColors.Dark.ShellBackground), GetSolidColor(colHeader.Background));
            Assert.Equal(ToAvColor(ThemeColors.Dark.ShellBackground), GetSolidColor(fillerOrTrailingHeader.Background));
            Assert.Equal(ToAvColor(ThemeColors.Dark.ShellBackground), GetSolidColor(headersPresenter.Background));

            var customBg = IndicatorColor.FromUInt(0xFFE2E8F0);
            ApplyPalette(ThemeColors.Light with { ShellBackground = customBg });
            Assert.Equal(ToAvColor(customBg), GetSolidColor(toggleBg.Background));
            Assert.Equal(ToAvColor(customBg), GetSolidColor(colHeader.Background));
            Assert.Equal(ToAvColor(customBg), GetSolidColor(fillerOrTrailingHeader.Background));
            Assert.Equal(ToAvColor(customBg), GetSolidColor(headersPresenter.Background));
        }
        finally
        {
            window.Close();
            ApplyPalette(ThemeColors.Dark);
        }
    }

    [AvaloniaFact]
    public void ExpanderHeaderAndColumnHeader_HandleHoverPressedAndFocusVisibleStates()
    {
        ThemeColors palette = ThemeColors.Light;
        ApplyPalette(palette);
        var window = MountWindowWithRows();
        try
        {
            var expander = window.GetVisualDescendants().OfType<Expander>().Single();
            expander.IsExpanded = false;
            Pump();

            var headerToggle = expander.GetVisualDescendants().OfType<ToggleButton>()
                .Single(t => t.Name == "ExpanderHeader");
            var toggleBg = headerToggle.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "ToggleButtonBackground");
            var chevronBorder = headerToggle.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "ExpandCollapseChevronBorder");

            // Expander header hover & press (wait until compositor publishes hit-test tree per L9)
            global::Avalonia.Point expanderPt = CenterInWindow(window, headerToggle);
            HeadlessWindowInput.WaitUntilHittable(window, expanderPt);

            window.MouseMove(expanderPt);
            Pump();
            Assert.Equal(ToAvColor(palette.ShellBackgroundHover), GetSolidColor(toggleBg.Background));
            Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(chevronBorder.Background).Color);

            window.MouseDown(expanderPt, MouseButton.Left);
            Pump();
            // Default presets share Primary == Secondary == Tertiary, so :pressed returns from Hover to Tertiary (same RGB as Primary).
            Assert.Equal(ToAvColor(palette.ShellBackgroundTertiary), GetSolidColor(toggleBg.Background));

            window.MouseUp(expanderPt, MouseButton.Left);
            window.MouseMove(new global::Avalonia.Point(2, 2));
            Pump();
            Assert.Equal(ToAvColor(palette.ShellBackground), GetSolidColor(toggleBg.Background));

            // Keyboard focus-visible border must remain visible and use Brush.Border.Focus.
            // Move focus off headerToggle first because the pointer click above already focused it with NavigationMethod.Pointer.
            window.FocusManager?.ClearFocus();
            Pump();
            Assert.True(headerToggle.Focus(NavigationMethod.Tab));
            Pump();
            Assert.True(headerToggle.Classes.Contains(":focus-visible"));
            Assert.Equal(ToAvColor(palette.ShellBorderFocus), GetSolidColor(toggleBg.BorderBrush));

            // DataGridColumnHeader hover, press, and focus-visible
            var colHeader = window.GetVisualDescendants().OfType<DataGridColumnHeader>()
                .First(h => h.Bounds.Width > 20 && h.IsVisible);
            global::Avalonia.Point colPt = CenterInWindow(window, colHeader);
            HeadlessWindowInput.WaitUntilHittable(window, colPt);

            window.MouseMove(colPt);
            Pump();
            Assert.Equal(ToAvColor(palette.ShellBackgroundHover), GetSolidColor(colHeader.Background));

            window.MouseDown(colPt, MouseButton.Left);
            Pump();
            Assert.Equal(ToAvColor(palette.ShellBackgroundTertiary), GetSolidColor(colHeader.Background));

            window.MouseUp(colPt, MouseButton.Left);
            window.MouseMove(new global::Avalonia.Point(2, 2));
            Pump();
            Assert.Equal(ToAvColor(palette.ShellBackground), GetSolidColor(colHeader.Background));

            ((IPseudoClasses)colHeader.Classes).Set(":focus-visible", true);
            Pump();
            Assert.Equal(ToAvColor(palette.ShellBorderFocus), GetSolidColor(colHeader.BorderBrush));
        }
        finally
        {
            window.Close();
            ApplyPalette(ThemeColors.Dark);
        }
    }
}
