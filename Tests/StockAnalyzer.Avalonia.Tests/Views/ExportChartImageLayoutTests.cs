using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Views.Dialogs;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

[Collection("LocalizationSharedState")]
public sealed class ExportChartImageLayoutTests
{
    private static XDocument LoadExportView()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "StockAnalyzer.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return XDocument.Load(Path.Combine(directory.FullName, "StockAnalyzer.Avalonia",
            "Views", "Dialogs", "ExportChartImageView.axaml"));
    }

    [AvaloniaFact]
    public void HeaderAndSingleExportTogglesShareBaseFontSize()
    {
        const double detailSize = 13;
        const double initialSize = 17;
        const double updatedSize = 21;
        var window = new ExportChartImageView();
        try
        {
            window.Show();
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            ScrollViewer SelectOptions(int index)
            {
                tabs.SelectedIndex = index;
                window.UpdateLayout();
                return OptionsViewer(tabs);
            }

            static CheckBox FindToggle(ScrollViewer viewer, string suffix)
            {
                var key = "Dialog_ExportChartImage_" + suffix;
                Assert.True(LocalizationManager.Instance.TryGet(key, out var label), key);
                return Assert.Single(viewer.GetVisualDescendants().OfType<CheckBox>()
                    .Where(toggle => Equals(toggle.Content, label)));
            }

            var batchSize = FindToggle(SelectOptions(1), "Batch_IncludeHeader").FontSize;
            var single = SelectOptions(0);
            var expander = single.GetVisualDescendants().OfType<Expander>()
                .Single(e => e.Header is TextBlock text &&
                    text.Text == LocalizationManager.Instance.Get("Dialog_ExportChartImage_HeaderItems_Title"));
            expander.IsVisible = true;
            expander.IsExpanded = true;
            single.Resources["DetailFontSize"] = detailSize;
            foreach (var size in new[] { initialSize, updatedSize })
            {
                single.Resources["BaseFontSize"] = size;
                window.UpdateLayout();
                Assert.Equal(size, Assert.IsType<TextBlock>(expander.Header).FontSize);
                foreach (var suffix in new[]
                {
                    "IncludeHeader", "Header_Symbol", "Header_CompanyName", "Header_Timeframe",
                    "Header_DateRange", "Header_Indicators", "Header_Brand", "EmbedMetadata",
                    "TransparentBackground", "IncludeCrosshair"
                })
                    Assert.Equal(size, FindToggle(single, suffix).FontSize);
            }
            Assert.Equal(batchSize, FindToggle(SelectOptions(1), "Batch_IncludeHeader").FontSize);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void BothTabViewersDeclarePermanentOverflowBars()
    {
        var view = LoadExportView();
        XNamespace ns = "https://github.com/avaloniaui";
        var tabs = view.Descendants(ns + "TabItem").ToArray();
        Assert.Equal(2, tabs.Length);
        foreach (var tab in tabs)
        {
            var viewer = Assert.Single(tab.Descendants(ns + "ScrollViewer"));
            Assert.Equal("False", (string?)viewer.Attribute("AllowAutoHide"));
            Assert.Equal("Auto", (string?)viewer.Attribute("VerticalScrollBarVisibility"));
            Assert.Equal("Disabled", (string?)viewer.Attribute("HorizontalScrollBarVisibility"));
        }
    }

    [AvaloniaFact]
    public void PopupUsesSeparateBarAndTabBarAppearsOnlyAboveViewportHeight()
    {
        var window = new ExportChartImageView();
        try
        {
            window.Show();
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            foreach (var index in new[] { 0, 1 })
            {
                tabs.SelectedIndex = index;
                window.UpdateLayout();
                var viewer = OptionsViewer(tabs);
                var combo = viewer.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible);
                combo.ItemsSource = Enumerable.Range(1, 40).Select(i => $"Option {i}").ToArray();
                combo.IsDropDownOpen = true;
                window.UpdateLayout();
                var popup = combo.GetVisualDescendants().OfType<Popup>().Single();
                var list = popup.Child!.GetVisualDescendants().OfType<ScrollViewer>().Single();
                Assert.Same(Application.Current!.FindResource("SidebarScrollViewerTheme"), list.Theme);
                Assert.False(list.AllowAutoHide);
                Assert.Equal(ScrollBarVisibility.Auto, list.VerticalScrollBarVisibility);
                Assert.Equal(ScrollBarVisibility.Disabled, list.HorizontalScrollBarVisibility);
                combo.IsDropDownOpen = false;

                var bar = VerticalBar(viewer);
                var probe = new Border();
                viewer.Content = probe;
                window.UpdateLayout();
                var height = viewer.Viewport.Height;
                Assert.True(height > 0);
                foreach (var delta in new[] { -1, 0, 1, 0 })
                {
                    probe.Height = height + delta;
                    window.UpdateLayout();
                    Assert.Equal(delta > 0, bar.IsVisible);
                }
            }
        }
        finally { window.Close(); }
    }

    private static ScrollViewer OptionsViewer(TabControl tabs) =>
        tabs.GetVisualDescendants().OfType<ScrollViewer>()
            .Single(v => v.Classes.Contains("exportOptions") && v.IsEffectivelyVisible);

    private static ScrollBar VerticalBar(ScrollViewer viewer) =>
        viewer.GetVisualDescendants().OfType<ScrollBar>()
            .Single(b => b.TemplatedParent == viewer && b.Orientation == Orientation.Vertical);

    [AvaloniaTheory]
    [InlineData("en", 820, 600)]
    [InlineData("ja", 820, 600)]
    [InlineData("en", 940, 760)]
    [InlineData("ja", 940, 760)]
    public void OptionsAndCountersStayInsidePresenter(string language, int width, int height)
    {
        var locale = LocalizationManager.Instance;
        var previous = locale.CurrentLanguage;
        locale.Initialize(language);
        var window = new ExportChartImageView { Width = width, Height = height };
        try
        {
            window.Show();
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            var footer = Assert.IsType<Grid>(window.Content).Children.OfType<Border>().Single(b => Grid.GetRow(b) == 2);
            var footerBounds = footer.Bounds;
            foreach (var index in new[] { 0, 1 })
            {
                tabs.SelectedIndex = index;
                window.UpdateLayout();
                var viewer = OptionsViewer(tabs);
                var content = Assert.IsAssignableFrom<Control>(viewer.Content);
                var bar = VerticalBar(viewer);
                Assert.False(bar.AllowAutoHide);
                foreach (var combo in content.GetVisualDescendants().OfType<ComboBox>())
                {
                    Assert.False(ScrollViewer.GetAllowAutoHide(combo));
                    Assert.Equal(ScrollBarVisibility.Auto, ScrollViewer.GetVerticalScrollBarVisibility(combo));
                    Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(combo));
                }

                foreach (var expanded in new[] { false, true })
                {
                    if (index == 0)
                    {
                        var expander = content.GetVisualDescendants().OfType<Expander>().Single();
                        expander.IsVisible = true;
                        expander.IsExpanded = expanded;
                    }
                    else
                    {
                        var counts = content.GetVisualDescendants().OfType<WrapPanel>()
                            .Single(p => p.Children.Count == 5);
                        foreach (var label in counts.Children.Cast<TextBlock>())
                            label.Inlines!.OfType<global::Avalonia.Controls.Documents.Run>().Last().Text =
                                expanded ? "2147483647" : "0";
                        window.UpdateLayout();
                        Assert.All(counts.Children, c => Assert.True(c.Bounds.Right <= counts.Bounds.Width));
                        if (expanded) Assert.True(counts.Children.Last().Bounds.Y > counts.Children.First().Bounds.Y);
                    }

                    window.UpdateLayout();
                    Assert.True(viewer.Extent.Width <= viewer.Viewport.Width);
                    Assert.Equal(viewer.Extent.Height > viewer.Viewport.Height, bar.IsVisible);
                    if (!bar.IsVisible) continue;
                    Assert.True(bar.IsEnabled && bar.Bounds.Width > 0);
                    var end = viewer.Extent.Height - viewer.Viewport.Height;
                    foreach (var offset in new[] { 0, end / 2, end })
                    {
                        viewer.Offset = new Vector(0, offset);
                        window.UpdateLayout();
                        var right = content.TranslatePoint(new Point(content.Bounds.Width, 0), bar);
                        Assert.True(right.HasValue && right.Value.X <= -8, $"Content edge relative to bar: {right}");
                        foreach (var label in content.GetVisualDescendants().OfType<TextBlock>()
                                     .Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0))
                        {
                            var edge = label.TranslatePoint(new Point(label.Bounds.Width, 0), bar);
                            Assert.True(edge.HasValue && edge.Value.X <= -8, $"{label.Text} ends at {edge}");
                        }
                        Assert.Equal(footerBounds, footer.Bounds);
                        Assert.Equal(offset, viewer.Offset.Y, 5);
                    }
                }
            }
        }
        finally
        {
            window.Close();
            locale.Initialize(previous);
        }
    }
}
