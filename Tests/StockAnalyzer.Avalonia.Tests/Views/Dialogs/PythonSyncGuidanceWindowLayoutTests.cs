using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views.Dialogs;

[Collection("LocalizationSharedState")]
public sealed class PythonSyncGuidanceWindowLayoutTests
{
    private const double LayoutTolerance = 0.5;

    [AvaloniaTheory]
    [InlineData("en", true, false, null)]
    [InlineData("ja", true, false, 1)]
    [InlineData("en", false, true, 0)]
    [InlineData("ja", false, true, null)]
    public void MissingPackageGuidance_WrapsAllBodyTextWithinTheViewport(
        string language, bool registered, bool windows, int? packageCount)
    {
        string previousLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.Initialize(language);
        try
        {
            string[] packages = packageCount.HasValue
                ? PythonPackageSets.Update.Take(packageCount.Value).ToArray()
                : PythonPackageSets.Update.ToArray();
            var status = new PythonSyncEnvironmentStatus(PythonSyncEnvironmentState.MissingRequiredPackages,
                null, null, packages, string.Empty);
            var vm = new PythonSyncGuidanceViewModel(status, registered, isWindows: windows);
            var window = new PythonSyncGuidanceWindow { DataContext = vm };
            try
            {
                window.Show();
                SettleLayout();
                ScrollViewer body = FindBody(window);
                Border wrapper = AssertBodyLayout(body);
                AssertWindowLayout(window, body, vm);
                var texts = wrapper.GetLogicalDescendants().OfType<TextBlock>().ToArray();
                var banner = Assert.Single(texts, t => t.Text == LocalizationManager.Instance["PythonSyncGuide_TickerRegisteredNotice"]);
                Assert.Equal(registered, banner.IsEffectivelyVisible);
                var reason = Assert.Single(texts, t => t.Text == vm.ReasonMessage);
                Assert.All(packages, package => Assert.Contains(package, reason.Text!));
                Assert.False(texts.Single(t => t.Text == vm.DiagnosticDetail).IsEffectivelyVisible);
                var boxes = wrapper.GetLogicalDescendants().OfType<TextBox>().ToArray();
                Assert.Equal(new[] { vm.SetupCommandsText, vm.AppSettingsSnippetText }, boxes.Select(t => t.Text));
                Assert.All(boxes, box => { Assert.True(box.IsReadOnly); Assert.True(box.AcceptsReturn); });

                // Without the banner or diagnostic, expand the test window to the measured full body height.
                if (!registered && packageCount == 0)
                {
                    window.SizeToContent = SizeToContent.Manual;
                    window.MaxHeight = double.PositiveInfinity;
                    window.Height = body.Extent.Height + window.Bounds.Height - body.Viewport.Height + 1;
                    SettleLayout();
                    AssertBodyLayout(body);
                    AssertWindowLayout(window, body, vm);
                    Assert.True(body.Extent.Height <= body.Viewport.Height + LayoutTolerance);
                    Assert.Equal(0, body.Offset.Y);
                }
            }
            finally { window.Close(); }
        }
        finally { LocalizationManager.Instance.Initialize(previousLanguage); }
    }

    [AvaloniaTheory]
    [InlineData(PythonSyncEnvironmentState.ConfiguredPythonPathInvalid)]
    [InlineData(PythonSyncEnvironmentState.ProbeFailed)]
    public void LongPathAndDiagnostic_StayWithinViewportAndCanScrollToTheEnd(PythonSyncEnvironmentState state)
    {
        string previousLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.Initialize("en");
        try
        {
            string diagnostic = string.Join('\n', Enumerable.Repeat(new string('x', 512), 32));
            var status = new PythonSyncEnvironmentStatus(state, null, "/" + new string('x', 512),
                Array.Empty<string>(), diagnostic);
            var vm = new PythonSyncGuidanceViewModel(status, tickerAlreadyRegistered: true, isWindows: false);
            var window = new PythonSyncGuidanceWindow { DataContext = vm };
            try
            {
                window.Show();
                window.SizeToContent = SizeToContent.Manual;
                window.Height = 400;
                SettleLayout();
                ScrollViewer body = FindBody(window);
                Border wrapper = AssertBodyLayout(body);
                TextBlock diagnosticBlock = Assert.Single(wrapper.GetLogicalDescendants().OfType<TextBlock>(),
                    t => t.Text == diagnostic);
                Assert.True(diagnosticBlock.IsEffectivelyVisible);
                Assert.True(body.Extent.Height > body.Viewport.Height);
                double end = body.Extent.Height - body.Viewport.Height;
                body.Offset = new Vector(0, end);
                SettleLayout();
                Assert.InRange(body.Offset.Y, end - LayoutTolerance, end + LayoutTolerance);
                AssertBodyLayout(body);
                ScrollContentPresenter presenter = FindPresenter(body);
                Rect diagnosticBounds = BoundsIn(diagnosticBlock, presenter);
                Assert.InRange(diagnosticBounds.Bottom, 0, presenter.Bounds.Height + LayoutTolerance);
                AssertWindowLayout(window, body, vm);
            }
            finally { window.Close(); }
        }
        finally { LocalizationManager.Instance.Initialize(previousLanguage); }
    }

    private static ScrollViewer FindBody(PythonSyncGuidanceWindow window) =>
        window.GetLogicalDescendants().OfType<ScrollViewer>().Single(s => Grid.GetRow(s) == 1);

    private static Border AssertBodyLayout(ScrollViewer body)
    {
        Assert.Equal("BodyScroll", body.Name);
        Assert.Same(Application.Current!.FindResource("SidebarScrollViewerTheme"), body.Theme);
        Assert.False(body.AllowAutoHide);
        Assert.Equal(ScrollBarVisibility.Auto, body.VerticalScrollBarVisibility);
        Assert.Equal(ScrollBarVisibility.Disabled, body.HorizontalScrollBarVisibility);
        Assert.Equal(new Thickness(0), body.Padding);
        var wrapper = Assert.IsType<Border>(body.Content);
        Assert.Equal(new Thickness(24, 16, 24, 16), wrapper.Padding);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(wrapper.Background).Color);
        double width = body.Viewport.Width;
        Assert.True(double.IsFinite(width) && width > 0);
        Assert.InRange(wrapper.MaxWidth, width - LayoutTolerance, width + LayoutTolerance);
        Assert.True(wrapper.Bounds.Width > wrapper.Padding.Left + wrapper.Padding.Right);
        Assert.True(wrapper.Bounds.Width <= width + LayoutTolerance);
        Assert.Equal(0, body.Offset.X);
        ScrollContentPresenter presenter = FindPresenter(body);
        Assert.InRange(presenter.Bounds.Width, width - LayoutTolerance, width + LayoutTolerance);
        AssertHorizontalContainment(BoundsIn(wrapper, presenter), presenter.Bounds.Width);
        var stack = Assert.IsType<StackPanel>(wrapper.Child);
        Assert.True(stack.Bounds.Width > 0);
        double left = stack.TranslatePoint(default, wrapper)!.Value.X;
        Assert.InRange(left, 24 - LayoutTolerance, 24 + LayoutTolerance);
        Assert.InRange(wrapper.Bounds.Width - left - stack.Bounds.Width, 24 - LayoutTolerance, 24 + LayoutTolerance);
        foreach (Control text in stack.GetLogicalDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible))
        {
            string? value;
            if (text is TextBlock block)
            {
                Assert.Equal(TextWrapping.Wrap, block.TextWrapping);
                value = block.Text;
            }
            else if (text is TextBox box)
            {
                Assert.Equal(TextWrapping.Wrap, box.TextWrapping);
                value = box.Text;
            }
            else
                continue;

            if (!string.IsNullOrEmpty(value))
                Assert.True(text.Bounds.Width > 0 && text.Bounds.Height > 0, $"Visible text has no usable area: {text.GetType().Name}");

            Rect relativeToWrapper = BoundsIn(text, wrapper);
            Assert.True(relativeToWrapper.Left >= wrapper.Padding.Left - LayoutTolerance &&
                relativeToWrapper.Right <= wrapper.Bounds.Width - wrapper.Padding.Right + LayoutTolerance,
                $"{text.GetType().Name} occupies {relativeToWrapper} outside the wrapper content.");
            AssertHorizontalContainment(BoundsIn(text, presenter), presenter.Bounds.Width);
            Control parent = Assert.IsAssignableFrom<Control>(text.GetVisualParent());
            AssertHorizontalContainment(BoundsIn(text, parent), parent.Bounds.Width);
        }
        return wrapper;
    }

    private static ScrollContentPresenter FindPresenter(ScrollViewer body) => body.GetVisualDescendants()
        .OfType<ScrollContentPresenter>().Single(presenter => ReferenceEquals(presenter.TemplatedParent, body));

    private static Rect BoundsIn(Control control, Visual relativeTo) =>
        new(control.TranslatePoint(default, relativeTo)!.Value, control.Bounds.Size);

    private static void AssertHorizontalContainment(Rect bounds, double availableWidth)
    {
        Assert.True(bounds.Left >= -LayoutTolerance && bounds.Right <= availableWidth + LayoutTolerance,
            $"Horizontal bounds {bounds} exceed width {availableWidth}.");
    }

    private static void AssertContained(Control control, Control container)
    {
        Assert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0);
        Rect bounds = BoundsIn(control, container);
        AssertHorizontalContainment(bounds, container.Bounds.Width);
        Assert.True(bounds.Top >= -LayoutTolerance && bounds.Bottom <= container.Bounds.Height + LayoutTolerance,
            $"Vertical bounds {bounds} exceed height {container.Bounds.Height}.");
    }

    private static void AssertWindowLayout(PythonSyncGuidanceWindow window, ScrollViewer body, PythonSyncGuidanceViewModel vm)
    {
        var grid = Assert.IsType<Grid>(body.GetLogicalParent());
        var header = Assert.Single(grid.Children.OfType<Border>(), border => Grid.GetRow(border) == 0);
        var footer = Assert.Single(grid.Children.OfType<Border>(), border => Grid.GetRow(border) == 2);
        AssertContained(header, window);
        AssertContained(body, window);
        AssertContained(footer, window);
        Assert.True(BoundsIn(header, window).Bottom <= BoundsIn(body, window).Top + LayoutTolerance);
        Assert.True(BoundsIn(body, window).Bottom <= BoundsIn(footer, window).Top + LayoutTolerance);
        AssertContained(Assert.Single(header.GetLogicalDescendants().OfType<TextBlock>()), header);

        Button[] buttons = footer.GetLogicalDescendants().OfType<Button>().ToArray();
        Assert.Equal(2, buttons.Length);
        Button copy = Assert.Single(buttons, button => ReferenceEquals(button.Command, vm.CopyCommandsCommand));
        Button ok = Assert.Single(buttons, button => Equals(button.Content, LocalizationManager.Instance["Btn_OK"]));
        AssertContained(copy, footer);
        AssertContained(ok, footer);
        Assert.True(BoundsIn(copy, footer).Right <= BoundsIn(ok, footer).Left + LayoutTolerance);
    }

    private static void SettleLayout()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }
}
