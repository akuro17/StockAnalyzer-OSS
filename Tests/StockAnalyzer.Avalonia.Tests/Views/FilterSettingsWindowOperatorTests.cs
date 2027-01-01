using System;
using System.Globalization;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Media.TextFormatting;
using Avalonia.Input;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Core.Common;
using IndicatorType = StockAnalyzer.Core.Models.IndicatorType;
using StockAnalyzer.Core.Models.Templates;
using TemplateService = StockAnalyzer.Core.Services.TemplateService;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia.Media;
using StockAnalyzer.Avalonia.Converters;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services.Watchlist;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moq;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>The real dialog shows the operator of a stored rule even when the rule's mode does not offer it.</summary>
[Collection("LocalizationSharedState")]
public sealed class FilterSettingsWindowOperatorTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public FilterSettingsWindowOperatorTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    private const int SettleTicks = 8;

    private static readonly (string Token, string Suffix, string Ja, string En)[] Cases =
    {
        (">", "GreaterThan", "\u3088\u308a\u5927\u304d\u3044", "Greater than"),
        (">=", "GreaterThanOrEqual", "\u4ee5\u4e0a", "Greater than or equal to"),
        ("<", "LessThan", "\u3088\u308a\u5c0f\u3055\u3044", "Less than"),
        ("<=", "LessThanOrEqual", "\u4ee5\u4e0b", "Less than or equal to"),
        ("==", "Equal", "\u7b49\u3057\u3044", "Equal to"),
        ("!=", "NotEqual", "\u7b49\u3057\u304f\u306a\u3044", "Not equal to"),
        ("*=", "Contains", "\u542b\u3080", "Contains"),
        ("!*=", "DoesNotContain", "\u542b\u307e\u306a\u3044", "Does not contain"),
        ("StartsWith", "StartsWith", "\u3067\u59cb\u307e\u308b", "Starts with"),
        ("EndsWith", "EndsWith", "\u3067\u7d42\u308f\u308b", "Ends with"),
        ("IsEmpty", "IsEmpty", "\u7a7a\u3067\u3042\u308b", "Is empty"),
        ("IsNotEmpty", "IsNotEmpty", "\u7a7a\u3067\u306a\u3044", "Is not empty"),
        ("Between", "Between", "\u7bc4\u56f2\u5185", "Between"),
        ("NotBetween", "NotBetween", "\u7bc4\u56f2\u5916", "Not between"),
        ("In", "In", "\u4e00\u89a7\u306b\u542b\u307e\u308c\u308b", "In list"),
        ("NotIn", "NotIn", "\u4e00\u89a7\u306b\u542b\u307e\u308c\u306a\u3044", "Not in list"),
    };

    [Fact]
    public void BothShippedResourcesHaveAllExactNamesAndOneOfEachFormatPlaceholder()
    {
        var locale = LocalizationManager.Instance;
        string original = locale.CurrentLanguage;
        try
        {
            foreach (string lang in new[] { "en", "ja" })
            {
                string format = lang == "en" ? "{0} ({1})" : "{0}\uff08{1}\uff09";
                string resource = string.Format(CultureInfo.InvariantCulture, LocalizationManager.LocaleResourceNameFormat, lang);
                using var stream = typeof(LocalizationManager).Assembly.GetManifestResourceStream(resource);
                using var doc = JsonDocument.Parse(stream!);
                string Value(string key) => Assert.Single(doc.RootElement.EnumerateObject(), p => p.NameEquals(key)).Value.GetString()!;
                Assert.Equal(format, Value("Filter_Operator_Format"));
                locale.Initialize(lang);
                foreach (var (token, suffix, ja, en) in Cases)
                {
                    string name = lang == "en" ? en : ja;
                    Assert.Equal(name, Value("Filter_Operator_" + suffix));
                    bool symbolic = Enum.TryParse<ComparisonOperator>(suffix, out var op);
                    string label = symbolic ? string.Format(CultureInfo.InvariantCulture, format, token, name) : name;
                    Assert.Equal(label, FilterOperatorLabelConverter.Format(token));
                    if (symbolic) Assert.Equal(label, FilterOperatorLabelConverter.Format(op));
                }
            }
        }
        finally { locale.Initialize(original); }
    }

    [Fact]
    public void PartialLocaleUsesEnglishThenSuffixWithoutSwitchingLanguageOrNormalizingUnknowns()
    {
        var locale = LocalizationManager.Instance;
        string original = locale.CurrentLanguage;
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "zz.json"), """{"Filter_Operator_Format":" ","Filter_Operator_GreaterThan":" "}""");
            locale.Initialize("zz", dir);
            Assert.Equal("> (Greater than)", FilterOperatorLabelConverter.Format(">"));
            Assert.Equal("Starts with", FilterOperatorLabelConverter.Format("StartsWith"));
            Assert.Equal("StartsWith", FilterOperatorLabelConverter.Format("StartsWith", _ => null));
            Assert.Equal("> (GreaterThan)", FilterOperatorLabelConverter.Format(">", _ => null));
            Assert.Equal("zz", locale.CurrentLanguage);
            Assert.Equal(" not-an-op ", FilterOperatorLabelConverter.Format(" not-an-op "));
            Assert.Equal("-17", FilterOperatorLabelConverter.Format((ComparisonOperator)(-17)));
            Assert.Equal("", FilterOperatorLabelConverter.Format(null));
            Assert.Equal("", FilterOperatorLabelConverter.Format(""));
        }
        finally { locale.Initialize(original); File.Delete(Path.Combine(dir, "zz.json")); Directory.Delete(dir); }
    }

    private static void Settle()
    {
        for (int i = 0; i < SettleTicks; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static readonly string[] Numeric = ["==", "!=", ">", ">=", "<", "<=", "IsEmpty", "IsNotEmpty", "Between", "NotBetween"];
    private static readonly string[] Textual = ["*=", "!*=", "==", "!=", "StartsWith", "EndsWith", "IsEmpty", "IsNotEmpty", "In", "NotIn"];
    private static readonly string[] ScannerNumeric = [">", ">=", "<", "<=", "==", "!="];
    private static readonly string[] ScannerText = ["*=", "!*=", "==", "!="];

    private static object Item(string token, bool scanner) => scanner
        ? Enum.Parse<ComparisonOperator>(Cases.Single(x => x.Token == token).Suffix) : token;

    private static string Full(string token, string language)
    {
        var c = Cases.Single(x => x.Token == token);
        string name = language == "ja" ? c.Ja : c.En;
        return char.IsLetter(token[0]) ? name : language == "ja" ? $"{token}\uff08{name}\uff09" : $"{token} ({name})";
    }

    private static string? Hint(string? field, string language)
    {
        if (field == null) return null;
        string kind = field switch { "Close" => "Numeric", "ShortName" => "Text", "Tag" => "Tag", _ => throw new ArgumentOutOfRangeException(nameof(field)) };
        using var stream = typeof(LocalizationManager).Assembly.GetManifestResourceStream(
            string.Format(CultureInfo.InvariantCulture, LocalizationManager.LocaleResourceNameFormat, language));
        using var doc = JsonDocument.Parse(stream!);
        return doc.RootElement.GetProperty("FilterSettings_OperatorHint_" + kind).GetString();
    }

    private static TextBlock SelectedText(ComboBox box)
    {
        var canonical = TopLevel.GetTopLevel(box) is FilterSettingsWindow filter
            ? ((FilterOperatorLabelConverter)filter.Resources["OperatorLabels"]!).SelectedTemplate : box.SelectionBoxItemTemplate;
        return Assert.IsType<TextBlock>(Assert.Single(box.GetVisualDescendants().OfType<ContentPresenter>(),
            p => ReferenceEquals(p.ContentTemplate, canonical)).Child);
    }

    private static TextBlock PopupText(ComboBox box, int index)
    {
        box.ScrollIntoView(index); Settle();
        var row = Assert.IsType<ComboBoxItem>(box.ContainerFromIndex(index));
        row.BringIntoView(); Settle();
        return Assert.Single(row.GetVisualDescendants().OfType<TextBlock>());
    }

    private static void Fits(TextBlock label)
    {
        Assert.True(label.Bounds.Width > 0 && label.Bounds.Height > 0);
        Assert.All(label.TextLayout.TextLines, line => Assert.False(line.HasCollapsed || line.HasOverflowed, label.Text));
        double width = label.TextLayout.WidthIncludingTrailingWhitespace;
        Assert.True(width > 0 && width <= label.Bounds.Width + 0.01, $"{label.Text}: {width} > {label.Bounds.Width}");
        foreach (var clip in label.GetVisualAncestors().Where(v => v.ClipToBounds))
        {
            var p = label.TranslatePoint(default, clip)!.Value;
            Assert.True(p.X >= -0.01 && p.X + width <= clip.Bounds.Width + 0.01,
                $"{label.Text}: x={p.X}, text={width}, clipped width={clip.Bounds.Width}");
        }
    }

    private static async Task Until(Func<bool> predicate, string reason, int milliseconds = 3000)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Settle();
            if (predicate()) return;
            await Task.Delay(16);
        } while (clock.ElapsedMilliseconds < milliseconds);
        Assert.True(predicate(), reason);
    }

    private static void MovePointer(Window host, Point position)
    {
        // HeadlessWindowExtensions.MouseMove drains only ten render/job rounds. A warm pointerover
        // transition can outlive those rounds; use the same raw input and wall-clock bound as HeadlessDispatcher.
        // The shared helper has no MouseMove overload. Keep this bridge local to the approved fixture.
        var method = typeof(HeadlessWindowExtensions).Assembly
            .GetType("Avalonia.Headless.IHeadlessWindow", throwOnError: true)!
            .GetMethod(nameof(HeadlessWindowExtensions.MouseMove), new[] { typeof(Point), typeof(RawInputModifiers) });
        Assert.NotNull(method);
        Assert.NotNull(host.PlatformImpl);
        Assert.True(HeadlessDispatcher.Settle(), "Dispatcher did not settle before pointer input.");
        method.Invoke(host.PlatformImpl, new object?[] { position, RawInputModifiers.None });
        Assert.True(HeadlessDispatcher.Settle(), "Dispatcher did not settle after pointer input.");
    }

    private static async Task Hover(Window host, ComboBox box, string expected)
    {
        // Use the normal pointer service and timer; do not force IsOpen or replace the bound Tip.
        MovePointer(host, new Point(1, 1));
        await Until(() => !ToolTip.GetIsOpen(box), "Tooltip did not close on pointer exit.");
        box.BringIntoView(); Settle();
        MovePointer(host, box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), host)!.Value);
        await Until(() => ToolTip.GetIsOpen(box), $"Hover did not open: {expected}", ToolTip.GetShowDelay(box) + 3000);
        var tip = Assert.Single(host.GetVisualDescendants().OfType<ToolTip>(), t => t.IsVisible);
        Assert.Contains(tip.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == expected);
        MovePointer(host, new Point(1, 1)); Settle();
    }

    private static FilterSettingsViewModel FilterVm(ITemplateService? store = null) => new(new FilterSettings(),
        new LocalizationService(), new WatchlistColumnRegistryWrapper(), store ?? Mock.Of<ITemplateService>());

    private static ComboBox FilterBox(FilterSettingsWindow window, FilterRuleViewModel rule) =>
        Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(), b => ReferenceEquals(b.DataContext, rule) && b.SelectionBoxItemTemplate != null);

    private static ComboBox ScannerBox(Control view, IndicatorRegistrationViewModel vm) =>
        Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), b => ReferenceEquals(b.ItemsSource, vm.AvailableComparisonOperators));

    private static void SelectCatalog(IndicatorRegistrationViewModel vm, string field)
    {
        vm.SelectLeftTargetCommand.Execute(null);
        var item = Assert.Single(vm.FilteredIndicators, field == "SMA"
            ? i => i.CategoryType == ScreenerItemCategoryType.Indicator && i.IndicatorType == IndicatorType.SMA
            : i => i.CategoryType == ScreenerItemCategoryType.Column && i.GroupName == ScreenerGroupNames.Basic &&
                i.ColumnMemberName == "ShortName" && i.ShortName == "Short Name");
        vm.SelectedIndicator = item;
        Assert.Same(item, vm.LeftSelectedIndicator);
        Assert.Equal(field == "SMA" ? RightHandTargetMode.NumericValue : RightHandTargetMode.StringValue, vm.RightTargetMode);
        Assert.Equal(field == "SMA" ? ComparisonOperator.GreaterThan : ComparisonOperator.Contains, vm.SelectedComparisonOperator);
    }

    private static async Task CheckItem(Window host, ComboBox box, string language, string token, string? field, Func<object> underlying, Action<string>? evidence = null)
    {
        object item = Item(token, field == null);
        box.SelectedItem = item; Settle();
        Assert.Equal(item, box.SelectedItem);
        Assert.Equal(item, underlying());
        var face = SelectedText(box);
        string? closed = face.Text;
        string full = Full(token, language);
        box.IsDropDownOpen = true; Settle();
        var row = PopupText(box, box.SelectedIndex);
        evidence?.Invoke($"token=[{token}], closed=[{closed}], menu=[{row.Text}], underlying=[{box.SelectedItem}], expected menu=[{full}]");
        Assert.Equal(full, row.Text);
        Assert.Equal(TextTrimming.None, row.TextTrimming);
        Fits(row);
        box.IsDropDownOpen = false; Settle();
        string? hint = Hint(field, language);
        string hover = hint == null ? full : full + "\n" + hint;
        evidence?.Invoke($"bound tooltip=[{ToolTip.GetTip(box)}]");
        Assert.Equal(hover, ToolTip.GetTip(box));
        await Hover(host, box, hover);
        evidence?.Invoke($"observed open hover visual=[{hover}]");
        // Make RED distinguish a wrong face from a popup/hover or infrastructure failure.
        Assert.Equal(token, closed);
        face = SelectedText(box);
        Assert.Equal(token, face.Text);
        Assert.Equal(TextAlignment.Left, face.TextAlignment);
        Assert.Equal(HorizontalAlignment.Left, box.HorizontalContentAlignment);
        Fits(face);
    }

    [AvaloniaTheory]
    [InlineData("Filter", "Close", "!=")]
    [InlineData("Filter", "ShortName", "!*=")]
    [InlineData("Screener", "SMA", ">")]
    [InlineData("Screener", "ShortName", "!*=")]
    public async Task RedSelection_RealMenuAndHoverRemainFull_ButClosedFaceIsOnlyToken(string view, string field, string token)
    {
        var locale = LocalizationManager.Instance;
        string original = locale.CurrentLanguage;
        locale.Initialize("en");
        try
        {
            if (view == "Filter")
            {
                var vm = FilterVm();
                vm.AddRuleForField(field);
                var win = new FilterSettingsWindow { DataContext = vm };
                try { win.Show(); Settle(); var r = vm.Rules.Single(); await CheckItem(win, FilterBox(win, r), "en", token, field, () => r.Operator, message => _output.WriteLine(message)); }
                finally { win.Close(); }
            }
            else
            {
                using var vm = new IndicatorRegistrationViewModel(IndicatorFactory.Default);
                var control = new IndicatorRegistrationView { DataContext = vm };
                var win = new Window { Width = 1280, Height = 800, Content = control };
                try { win.Show(); SelectCatalog(vm, field); Settle(); await CheckItem(win, ScannerBox(control, vm), "en", token, null, () => vm.SelectedComparisonOperator, message => _output.WriteLine(message)); }
                finally { win.Close(); }
            }
        }
        finally { locale.Initialize(original); }
    }

    private static void CheckOrder(ComboBox box, string[] tokens, bool scanner) =>
        Assert.Equal(tokens.Select(token => Item(token, scanner)).ToArray(), box.Items.Cast<object>().ToArray());

    private static void SendKey(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwertySettled(key, modifiers); window.KeyReleaseQwertySettled(key, modifiers); Settle();
    }

    private static void Keyboard(Window host, ComboBox box)
    {
        box.SelectedIndex = 0;
        Assert.True(box.Focus()); Settle();
        SendKey(host, PhysicalKey.Tab, RawInputModifiers.Shift);
        var previous = host.FocusManager!.GetFocusedElement();
        Assert.NotNull(previous); Assert.NotSame(box, previous);
        SendKey(host, PhysicalKey.Tab);
        Assert.Same(box, host.FocusManager.GetFocusedElement());
        SendKey(host, PhysicalKey.Space); Assert.True(box.IsDropDownOpen);
        SendKey(host, PhysicalKey.ArrowDown); SendKey(host, PhysicalKey.Enter);
        Assert.False(box.IsDropDownOpen); Assert.Equal(1, box.SelectedIndex);
        // The Filter window has its own Escape-to-cancel key binding. Verify that separately,
        // after the adjacent-control roundtrip, rather than expecting a closed window to keep focus.
        if (host is not FilterSettingsWindow)
        {
            SendKey(host, PhysicalKey.Space); Assert.True(box.IsDropDownOpen);
            SendKey(host, PhysicalKey.Escape); Assert.False(box.IsDropDownOpen);
        }
        Assert.Equal(1, box.SelectedIndex); Assert.Same(box, host.FocusManager.GetFocusedElement());
        SendKey(host, PhysicalKey.Tab);
        var next = host.FocusManager.GetFocusedElement();
        Assert.NotNull(next); Assert.NotSame(box, next); Assert.NotSame(previous, next);
        SendKey(host, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(box, host.FocusManager.GetFocusedElement());
    }

    private static void CloseFilterWithEscape(FilterSettingsWindow window, ComboBox box, FilterRuleViewModel rule)
    {
        Assert.Same(box, window.FocusManager!.GetFocusedElement());
        string selected = Assert.IsType<string>(box.SelectedItem);
        int closed = 0;
        window.Closed += (_, _) => closed++;
        SendKey(window, PhysicalKey.Space);
        Assert.True(box.IsDropDownOpen);
        // The production SubWindowKeys binding consumes Escape on key-down and closes the window.
        // There is no live top level to receive a subsequent key-up.
        window.KeyPressQwertySettled(PhysicalKey.Escape);
        Settle();
        Assert.Equal(1, closed);
        Assert.False(window.IsVisible);
        Assert.Null(window.PlatformImpl);
        Assert.Equal(selected, rule.Operator);
    }

    private static async Task Exercise(Window host, ComboBox box, string[] tokens, string language, string? field, Func<object> underlying)
    {
        bool scanner = field == null;
        CheckOrder(box, tokens, scanner);
        foreach (string token in tokens)
            await CheckItem(host, box, language, token, field, underlying);

        object before = underlying();
        string last = tokens[^1];
        box.IsDropDownOpen = true; Settle();
        var open = PopupText(box, tokens.Length - 1);
        string other = language == "en" ? "ja" : "en";
        var locale = LocalizationManager.Instance;
        locale.Initialize(other); Settle();
        Assert.True(box.IsDropDownOpen);
        Assert.Equal(Full(last, other), open.Text);
        Assert.Equal(last, SelectedText(box).Text);
        CheckOrder(box, tokens, scanner);
        Assert.Equal(before, underlying()); Assert.Equal(before, box.SelectedItem);
        box.IsDropDownOpen = false; Settle();
        string? hint = Hint(field, other);
        await Hover(host, box, Full(last, other) + (hint == null ? "" : "\n" + hint));
        Keyboard(host, box);
    }

    private readonly record struct RowWidths(double Operator, double Value, double Caption);

    private static double Advance(TextBlock face, string text)
    {
        using var layout = new TextLayout(text,
            new Typeface(face.FontFamily, face.FontStyle, face.FontWeight, face.FontStretch),
            face.FontFeatures, face.FontSize, face.Foreground,
            flowDirection: face.FlowDirection, letterSpacing: face.LetterSpacing);
        return layout.WidthIncludingTrailingWhitespace;
    }

    private static void Inside(Visual inner, Visual outer)
    {
        var p = inner.TranslatePoint(default, outer)!.Value;
        Assert.InRange(p.X, 0d, outer.Bounds.Width - inner.Bounds.Width);
        Assert.InRange(p.Y, 0d, outer.Bounds.Height - inner.Bounds.Height);
    }

    private RowWidths MeasureRule(FilterSettingsWindow win, ComboBox box, string token, string language)
    {
        Assert.Contains(token, box.Items.Cast<string>());
        box.SelectedItem = token; Settle();
        Assert.Equal(token, Assert.IsType<FilterRuleViewModel>(box.DataContext).Operator);
        var face = SelectedText(box);
        Assert.Equal(token, face.Text);
        Fits(face);
        // HeadlessWindowImpl reports 1x. The native TextBlock whole-DIP ceiling and the
        // subsequent device-grid rounding are distinct; all integral horizontal edges
        // below must stay exact at this observed scale. Physical/non-1x needs real evidence.
        Assert.Equal(1d, win.RenderScaling);
        // The content host excludes the native padding and arrow column. Measuring just our
        // template child would miss an oversized theme minimum or a leftover fixed Grid column.
        var host = Assert.Single(box.GetVisualDescendants().OfType<ContentControl>(),
            c => ReferenceEquals(c.TemplatedParent, box) && ReferenceEquals(c.ContentTemplate, box.SelectionBoxItemTemplate));
        var digit = Assert.Single(host.GetVisualDescendants().OfType<TextBlock>(), t => !ReferenceEquals(t, face));
        var glyph = Assert.Single(box.GetVisualDescendants().OfType<PathIcon>(), g => g.Name == "DropDownGlyph");
        var row = Assert.IsType<Grid>(box.Parent);
        var value = Assert.Single(row.Children.OfType<Button>(), b => Grid.GetColumn(b) == 3);
        var caption = Assert.Single(Assert.IsType<Grid>(value.Content).Children.OfType<TextBlock>());
        double tokenWidth = Advance(face, token), zero = Advance(face, "0");
        double ct = Math.Ceiling(tokenWidth), cz = Math.Ceiling(zero), budget = ct + cz;
        Assert.Equal(face.FontFamily, digit.FontFamily);
        Assert.Equal(face.FontSize, digit.FontSize);
        Assert.Equal(face.FontWeight, digit.FontWeight);
        Assert.Equal(face.FontStyle, digit.FontStyle);
        Assert.Equal(face.FontStretch, digit.FontStretch);
        Assert.Equal(face.FontFeatures, digit.FontFeatures);
        Assert.Equal(face.FlowDirection, digit.FlowDirection);
        Assert.Equal(face.LetterSpacing, digit.LetterSpacing);
        Assert.Equal(tokenWidth, face.TextLayout.WidthIncludingTrailingWhitespace);
        Assert.Equal(zero, digit.TextLayout.WidthIncludingTrailingWhitespace);
        Fits(digit);
        Assert.Equal("0", digit.Inlines?.Text);
        Assert.True(string.IsNullOrEmpty(digit.Text));
        Assert.Equal(0d, digit.Opacity);
        Assert.False(digit.IsHitTestVisible || digit.Focusable);
        var peer = ControlAutomationPeer.CreatePeerForElement(digit);
        Assert.False(peer.IsControlElement() || peer.IsContentElement());
        Assert.True(string.IsNullOrEmpty(peer.GetName()));
        Assert.Equal(token, Assert.IsAssignableFrom<IValueProvider>(ControlAutomationPeer.CreatePeerForElement(box)).Value);
        foreach (var element in host.GetVisualDescendants().OfType<Control>().Append(host))
        {
            string? name = ControlAutomationPeer.CreatePeerForElement(element).GetName();
            Assert.DoesNotContain("0", name ?? string.Empty);
        }

        // Native intrinsic width: each independent TextBlock measures up to a whole DIP.
        // Derive both advances without using the allocated/arranged sizes as the oracle.
        Assert.Equal(ct, face.DesiredSize.Width);
        Assert.Equal(cz, digit.DesiredSize.Width);
        double tokenCeiling = face.DesiredSize.Width - tokenWidth;
        double digitCeiling = digit.DesiredSize.Width - zero;
        Assert.True(tokenCeiling >= 0 && tokenCeiling < 1);
        Assert.True(digitCeiling >= 0 && digitCeiling < 1);
        var panel = Assert.IsType<StackPanel>(digit.GetVisualParent());
        Assert.Equal(budget, panel.DesiredSize.Width);

        // Device arrangement at the observed 1x: compare each distinct integral edge
        // once in the content host's coordinates, not an accumulated width tolerance.
        double faceLeft = face.TranslatePoint(default, host)!.Value.X;
        double faceRight = face.TranslatePoint(new Point(face.Bounds.Width, 0), host)!.Value.X;
        double digitLeft = digit.TranslatePoint(default, host)!.Value.X;
        double digitRight = digit.TranslatePoint(new Point(digit.Bounds.Width, 0), host)!.Value.X;
        Assert.Equal(0d, faceLeft);
        Assert.Equal(ct, faceRight);
        Assert.Equal(faceRight, digitLeft);
        Assert.Equal(budget, digitRight);
        Assert.Equal(budget, host.Bounds.Width);
        Assert.True(digitRight - (faceLeft + tokenWidth) >= zero);
        var chrome = Assert.IsType<Grid>(glyph.GetVisualParent());
        double hostLeft = host.TranslatePoint(default, chrome)!.Value.X;
        double hostRight = host.TranslatePoint(new Point(host.Bounds.Width, 0), chrome)!.Value.X;
        double arrowColumn = chrome.ColumnDefinitions[1].ActualWidth;
        double arrowLeft = glyph.TranslatePoint(default, chrome)!.Value.X;
        double arrowRight = glyph.TranslatePoint(new Point(glyph.Bounds.Width, 0), chrome)!.Value.X;
        Assert.Equal(box.Padding, host.Margin);
        Assert.Equal(box.Bounds.Width, chrome.Bounds.Width);
        Assert.Equal(host.Margin.Left, hostLeft);
        Assert.Equal(chrome.Bounds.Width - arrowColumn - host.Margin.Right, hostRight);
        Assert.True(hostRight <= arrowLeft && arrowRight <= chrome.Bounds.Width);
        double rowLeft = box.TranslatePoint(default, row)!.Value.X;
        double rowRight = box.TranslatePoint(new Point(box.Bounds.Width, 0), row)!.Value.X;
        double columnStart = row.ColumnDefinitions[0].ActualWidth;
        Assert.Equal(columnStart + box.Margin.Left, rowLeft);
        Assert.Equal(columnStart + row.ColumnDefinitions[1].ActualWidth - box.Margin.Right, rowRight);
        Inside(face, host); Inside(digit, host); Inside(glyph, box); Inside(box, row);
        foreach (var v in new Visual[] { face, digit, glyph })
            foreach (var clip in v.GetVisualAncestors().Where(v => v.ClipToBounds)) Inside(v, clip);

        RowWidths Widths() => new(box.Bounds.Width, row.ColumnDefinitions[3].ActualWidth,
            value.IsVisible ? caption.Bounds.Width : 0);
        var closed = Widths();
        box.IsDropDownOpen = true; Settle();
        var popup = PopupText(box, box.SelectedIndex);
        Assert.Equal(Full(token, language), popup.Text); Fits(popup);
        Assert.Equal(closed, Widths());
        box.IsDropDownOpen = false; Settle();
        Assert.Equal(closed, Widths());
        _output.WriteLine($"{language} {win.Bounds.Width} DIP @{win.RenderScaling}x: {token} {face.FontSize} DIP font; " +
            $"T={tokenWidth}, Z={zero}, Ct={ct}, Cz={cz}, B={budget}, ceilings={tokenCeiling}/{digitCeiling}; " +
            $"face=[{faceLeft},{faceRight}], slot=[{digitLeft},{digitRight}], host=[{hostLeft},{hostRight}], " +
            $"arrow=[{arrowLeft},{arrowRight}], arrowColumn={arrowColumn}, chrome={chrome.Bounds.Width}, " +
            $"rowBox=[{rowLeft},{rowRight}], margin={box.Margin}, row={row.Bounds.Width}, widths={closed}");
        return closed;
    }

    [AvaloniaTheory]
    [InlineData("en")][InlineData("ja")]
    public void Filter_CurrentTokenAndOneDigitLeaveTheRemainingWidthToTheComparison(string language)
    {
        var locale = LocalizationManager.Instance;
        string original = locale.CurrentLanguage;
        var win = new FilterSettingsWindow();
        try
        {
            locale.Initialize(language);
            var vm = FilterVm();
            vm.AddRuleForField("Close"); vm.AddRuleForField("ShortName");
            var number = vm.Rules[0]; var text = vm.Rules[1];
            number.SetModeIndicatorCommand.Execute(null); text.SetModeIndicatorCommand.Execute(null);
            var open = Assert.Single(vm.AvailableFields, f => f.MemberName == "Open");
            number.SelectTargetFieldCommand.Execute(open);
            Assert.Same(open, number.SelectedTargetField);
            win.DataContext = vm; win.Show(); Settle();
            var n = FilterBox(win, number); var t = FilterBox(win, text);
            double normal = win.Width, min = win.MinWidth;
            Assert.Equal(1d, win.RenderScaling);
            Assert.True(normal > min);
            foreach (double width in new[] { normal, min, normal })
            {
                win.Width = width; Settle();
                Assert.Equal(width, win.Bounds.Width);
                n.SelectedItem = ">"; Settle(); // Range/unary operators disallow field mode.
                number.SetModeIndicatorCommand.Execute(null);
                number.SelectTargetFieldCommand.Execute(open);
                var numeric = MeasureRule(win, n, ">", language);
                var target = Assert.Single(Assert.IsType<Grid>(n.Parent).Children.OfType<Button>(), b => Grid.GetColumn(b) == 3);
                var label = Assert.Single(Assert.IsType<Grid>(target.Content).Children.OfType<TextBlock>());
                Assert.True(target.IsVisible);
                Assert.Equal(open.LocalizedHeader, label.Text);
                if (width == normal)
                {
                    if (language == "en") Assert.Equal("Open", label.Text);
                    Fits(label); Inside(label, target);
                }
                MeasureRule(win, n, ">=", language);
                var wide = MeasureRule(win, t, "StartsWith", language);
                var narrow = MeasureRule(win, t, "!*=", language);
                Assert.True(wide.Operator > narrow.Operator);
                Assert.Equal(wide, MeasureRule(win, t, "StartsWith", language));
                if (width == normal)
                {
                    double freed = wide.Operator - narrow.Operator;
                    Assert.True(narrow.Value > wide.Value && narrow.Caption > wide.Caption);
                    Assert.Equal(freed, narrow.Value - wide.Value);
                    Assert.Equal(freed, narrow.Caption - wide.Caption);
                }
                Assert.Equal(numeric, MeasureRule(win, n, ">", language));
                double otherWidth = t.Bounds.Width;
                number.SetModeNumericCommand.Execute(null);
                MeasureRule(win, n, "IsNotEmpty", language); MeasureRule(win, n, "NotBetween", language);
                Assert.Equal(otherWidth, t.Bounds.Width);
            }

            var baseline = MeasureRule(win, t, "StartsWith", language);
            double oldSize = SelectedText(t).FontSize;
            win.FontSize = oldSize * 1.125; Settle();
            var larger = MeasureRule(win, t, "StartsWith", language);
            Assert.True(SelectedText(t).FontSize > oldSize && larger.Operator > baseline.Operator);
        }
        finally { win.Close(); locale.Initialize(original); }
    }

    [AvaloniaTheory]
    [InlineData("Close", "en")][InlineData("Close", "ja")]
    [InlineData("ShortName", "en")][InlineData("ShortName", "ja")]
    [InlineData("Tag", "en")][InlineData("Tag", "ja")]
    public async Task Filter_AllRealItemsInLiteralAndFieldModes(string field, string language)
    {
        var locale = LocalizationManager.Instance;
        string original = locale.CurrentLanguage;
        var vm = FilterVm();
        vm.AddRuleForField(field);
        var r = vm.Rules.Single();
        var tokens = field == "Close" ? Numeric : Textual;
        var win = new FilterSettingsWindow { DataContext = vm };
        try
        {
            locale.Initialize(language); win.Show(); Settle();
            var box = FilterBox(win, r);
            Assert.True(Assert.IsType<Grid>(box.Parent).ColumnDefinitions[Grid.GetColumn(box)].Width.IsAuto);
            Assert.Equal(new Thickness(4, 0), box.Margin);
            Assert.Equal(field == "Close" ? "Numeric" : "String", r.CompareMode);
            await Exercise(win, box, tokens, language, field, () => r.Operator);
            var labels = (FilterOperatorLabelConverter)win.Resources["OperatorLabels"]!;
            CloseFilterWithEscape(win, box, r);
            int detached = labels.Revision;
            locale.Initialize(language);
            Assert.Equal(detached, labels.Revision);

            // Escape ends the real dialog. Reopen before testing the existing mode transition.
            win = new FilterSettingsWindow { DataContext = vm };
            win.Show(); Settle(); box = FilterBox(win, r);
            Assert.Equal(r.Operator, SelectedText(box).Text);
            box.SelectedIndex = 0; Settle(); r.SetModeIndicatorCommand.Execute(null); Settle();
            Assert.Equal("Indicator", r.CompareMode);
            await Exercise(win, box, tokens[..6], language, field, () => r.Operator);
            var fieldLabels = (FilterOperatorLabelConverter)win.Resources["OperatorLabels"]!;
            CloseFilterWithEscape(win, box, r);
            int fieldDetached = fieldLabels.Revision;
            locale.Initialize(language);
            Assert.Equal(fieldDetached, fieldLabels.Revision);
            Assert.Equal(detached, labels.Revision);
        }
        finally { win.Close(); locale.Initialize(original); }
    }

    [AvaloniaTheory]
    [InlineData("en")][InlineData("ja")]
    public async Task Screener_RealSmaAndShortNameInBothLanguages(string language)
    {
        var locale = LocalizationManager.Instance;
        string original = locale.CurrentLanguage;
        using var vm = new IndicatorRegistrationViewModel(IndicatorFactory.Default);
        var view = new IndicatorRegistrationView { DataContext = vm };
        var win = new Window { Content = view, Width = 1280, Height = 800 };
        try
        {
            locale.Initialize(language); win.Show(); Settle();
            var box = ScannerBox(view, vm);
            Assert.Equal(90d, box.Width);
            foreach (var field in new[] { "SMA", "ShortName" })
            {
                locale.Initialize(language); SelectCatalog(vm, field); Settle();
                await Exercise(win, box, field == "SMA" ? ScannerNumeric : ScannerText, language, null, () => vm.SelectedComparisonOperator);
            }
            var labels = (FilterOperatorLabelConverter)view.Resources["OperatorLabels"]!;
            win.Content = null; Settle();
            int detached = labels.Revision;
            locale.Initialize(language); Assert.Equal(detached, labels.Revision);
            win.Content = view; Settle(); box = ScannerBox(view, vm);
            Assert.Equal("!*=", SelectedText(box).Text);
            int attached = labels.Revision;
            locale.Initialize(language); Settle(); Assert.Equal(attached + 1, labels.Revision);
        }
        finally { win.Close(); locale.Initialize(original); }
    }

    [AvaloniaTheory]
    [InlineData("")][InlineData("  ")]
    public async Task Filter_HoverOmitsBlankHint(string hint)
    {
        var locale = LocalizationManager.Instance;
        string original = locale.CurrentLanguage;
        var localizer = new Mock<ILocalizationService>();
        localizer.Setup(l => l.GetString(It.IsAny<string>())).Returns((string key) => key);
        localizer.Setup(l => l.GetString("FilterSettings_OperatorHint_Numeric")).Returns(hint);
        var vm = new FilterSettingsViewModel(new FilterSettings(), localizer.Object, new WatchlistColumnRegistryWrapper(), Mock.Of<ITemplateService>());
        vm.AddRuleForField("Close");
        var win = new FilterSettingsWindow { DataContext = vm };
        try
        {
            locale.Initialize("en"); win.Show(); Settle();
            var box = FilterBox(win, vm.Rules.Single()); box.SelectedItem = "!="; Settle();
            await Hover(win, box, "!= (Not equal to)");
        }
        finally { win.Close(); locale.Initialize(original); }
    }

    [AvaloniaFact]
    public void Filter_ProblemTextUsesLiveWarningBrushWithoutChangingValidation()
    {
        const string warningKey = "Brush.Semantic.Warning";
        const string errorKey = "Brush.Semantic.Error";
        const string message = "'' is not a valid number for numeric field 'Close'.";
        const string summary = "Fix or delete invalid filter rules before saving or applying.";
        var locale = LocalizationManager.Instance;
        string original = locale.CurrentLanguage;
        FilterSettingsWindow? win = null;
        try
        {
            locale.Initialize("en");
            var vm = FilterVm();
            vm.AddRuleForField("Close");
            var rule = vm.Rules.Single();
            win = new FilterSettingsWindow { DataContext = vm };
            win.Show(); Settle();
            Assert.Equal("Close", rule.Field);
            Assert.Equal("==", rule.Operator);
            Assert.Equal("Numeric", rule.CompareMode);
            Assert.Equal(string.Empty, rule.Value);
            var label = Assert.Single(win.GetVisualDescendants().OfType<TextBlock>(),
                t => ReferenceEquals(t.DataContext, rule) && Grid.GetRow(t) == 1 && Grid.GetColumnSpan(t) == 5);
            var save = Assert.Single(win.GetVisualDescendants().OfType<Button>(), b => ReferenceEquals(b.Command, vm.SaveCommand));
            var apply = Assert.Single(win.GetVisualDescendants().OfType<Button>(), b => ReferenceEquals(b.Command, vm.ApplyCommand));
            var input = Assert.Single(win.GetVisualDescendants().OfType<TextBox>(),
                b => ReferenceEquals(b.DataContext, rule) && Grid.GetColumn(b) == 3 && b.IsVisible);

            static Color BrushColor(IResourceHost host, string key)
            {
                Assert.True(host.TryFindResource(key, out var resource), key);
                return Assert.IsAssignableFrom<ISolidColorBrush>(resource).Color;
            }

            Color warning = BrushColor(win, warningKey);
            Color error = BrushColor(win, errorKey);
            var app = Application.Current!;
            Assert.Equal(BrushColor(app, warningKey), warning);
            Assert.Equal(BrushColor(app, errorKey), error);
            Assert.NotEqual(warning, error);

            void CheckInvalid(Color expectedWarning)
            {
                Assert.Equal(message, rule.ProblemText);
                Assert.True(rule.HasProblem && label.IsVisible);
                Assert.Equal(message, label.Text);
                Assert.False(save.IsEffectivelyEnabled || apply.IsEffectivelyEnabled);
                Assert.False(vm.SaveCommand.CanExecute(null) || vm.ApplyCommand.CanExecute(null) ||
                    vm.SaveTemplateCommand.CanExecute(null));
                Assert.Equal(summary, vm.ValidationSummaryToolTip);
                Assert.Equal(summary, ToolTip.GetTip(save));
                Assert.Equal(summary, ToolTip.GetTip(apply));
                var actual = Assert.IsAssignableFrom<ISolidColorBrush>(label.Foreground).Color;
                _output.WriteLine($"Invalid: text=[{label.Text}], visible={label.IsVisible}, actual={actual}, warning={expectedWarning}, error={error}, " +
                    $"Save={save.IsEffectivelyEnabled}, Apply={apply.IsEffectivelyEnabled}, Template={vm.SaveTemplateCommand.CanExecute(null)}, tip=[{ToolTip.GetTip(save)}]");
                Assert.Equal(expectedWarning, actual);
                Assert.NotEqual(error, actual);
            }

            CheckInvalid(warning);

            // A window-local resource replacement exercises DynamicResource without touching
            // the user's theme file, shared resources, or any validation state.
            var sentinel = Color.FromRgb(19, 87, 155);
            Assert.NotEqual(warning, sentinel);
            Assert.NotEqual(error, sentinel);
            win.Resources[warningKey] = new SolidColorBrush(sentinel);
            Settle();
            Assert.Equal(sentinel, BrushColor(win, warningKey));
            Assert.Equal(error, BrushColor(win, errorKey));
            Assert.Equal(warning, BrushColor(app, warningKey));
            Assert.Equal(error, BrushColor(app, errorKey));
            CheckInvalid(sentinel);

            input.Text = "1"; Settle();
            Assert.Equal("1", rule.Value);
            Assert.False(rule.HasProblem || label.IsVisible);
            Assert.True(string.IsNullOrEmpty(rule.ProblemText));
            Assert.True(save.IsEffectivelyEnabled && apply.IsEffectivelyEnabled);
            Assert.True(vm.SaveCommand.CanExecute(null) && vm.ApplyCommand.CanExecute(null) &&
                vm.SaveTemplateCommand.CanExecute(null));
            Assert.Null(vm.ValidationSummaryToolTip);
            Assert.Null(ToolTip.GetTip(save));
            Assert.Null(ToolTip.GetTip(apply));
            _output.WriteLine($"Valid: value={rule.Value}, visible={label.IsVisible}, Save={save.IsEffectivelyEnabled}, Apply={apply.IsEffectivelyEnabled}, Template={vm.SaveTemplateCommand.CanExecute(null)}");

            input.Text = string.Empty; Settle();
            Assert.Equal(string.Empty, rule.Value);
            CheckInvalid(sentinel);
        }
        finally { win?.Close(); locale.Initialize(original); }
    }

    [AvaloniaFact]
    public void SelectedTemplate_DoesNotNormalizeOrInventAnItem()
    {
        var labels = new FilterOperatorLabelConverter();
        var box = new ComboBox { ItemTemplate = labels.PopupTemplate, SelectionBoxItemTemplate = labels.SelectedTemplate };
        var win = new Window { Content = box };
        try
        {
            win.Show(); Settle();
            Assert.Empty(box.Items);
            Assert.Null(box.SelectedItem);
            Assert.DoesNotContain(box.GetVisualDescendants().OfType<TextBlock>(), b => !string.IsNullOrEmpty(b.Text));
            foreach (var (item, expected) in new (object, string)[] { (" not-an-op ", " not-an-op "), ("", ""), ((ComparisonOperator)(-17), "-17"), (13, "") })
            {
                box.Items.Add(item);
                box.SelectedItem = item; Settle();
                Assert.Equal(item, box.SelectedItem);
                Assert.Equal(expected, SelectedText(box).Text);
            }
            box.SelectedIndex = -1; Settle();
            Assert.Null(box.SelectedItem);
            Assert.DoesNotContain(box.GetVisualDescendants().OfType<TextBlock>(), b => !string.IsNullOrEmpty(b.Text));
        }
        finally { win.Close(); }
    }

    private static DirectoryInfo CanonicalTempParent(DirectoryInfo directory)
    {
        // Preserve the Windows no-reparse policy. Unix's OS temp path can legitimately have
        // symbolic-link ancestors (for example macOS /var and /tmp); resolve only that existing path.
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            Assert.True(visited.Add(directory.FullName), "Temporary directory link cycle.");
            DirectoryInfo? link = null;
            for (DirectoryInfo? ancestor = directory; ancestor != null; ancestor = ancestor.Parent)
            {
                Assert.True(ancestor.Exists, ancestor.FullName);
                bool isLink = ancestor.Attributes.HasFlag(FileAttributes.ReparsePoint);
                if (OperatingSystem.IsWindows())
                    Assert.False(isLink, ancestor.FullName);
                else if (isLink)
                    link = ancestor; // Resolve the highest linked ancestor first.
            }
            if (link == null) return directory;
            // Unix readlink must see the link itself, not a trailing-slash directory lookup.
            var resolved = new DirectoryInfo(Path.TrimEndingDirectorySeparator(link.FullName))
                .ResolveLinkTarget(returnFinalTarget: true);
            Assert.NotNull(resolved);
            var target = new DirectoryInfo(resolved.FullName);
            Assert.True(target.Exists, target.FullName);
            directory = new DirectoryInfo(Path.Combine(target.FullName, Path.GetRelativePath(link.FullName, directory.FullName)));
        }
    }

    private static string CreateIsolatedStoreRoot()
    {
        DirectoryInfo parent = CanonicalTempParent(new DirectoryInfo(Path.GetTempPath()));
        // The platform creates a unique empty immediate child, not a predictable or reused directory.
        DirectoryInfo created = Directory.CreateTempSubdirectory("SA_P08_");
        Assert.NotNull(created.Parent);
        DirectoryInfo actualParent = CanonicalTempParent(created.Parent);
        Assert.True(string.Equals(Path.TrimEndingDirectorySeparator(parent.FullName),
            Path.TrimEndingDirectorySeparator(actualParent.FullName),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal),
            "Temporary directory was created outside the resolved parent.");
        var root = new DirectoryInfo(Path.Combine(parent.FullName, created.Name));
        Assert.True(root.Exists, root.FullName);
        // Unlike an existing Unix OS-temp ancestor, the new test store itself must never be a link.
        Assert.False(root.Attributes.HasFlag(FileAttributes.ReparsePoint), root.FullName);
        Assert.Empty(root.EnumerateFileSystemInfos());
        return root.FullName;
    }

    [AvaloniaTheory]
    [InlineData("en", "ja")][InlineData("ja", "en")]
    public async Task BothEditors_SaveLoadOrderedConditionsUsingFreshStore(string from, string to)
    {
        var locale = LocalizationManager.Instance;
        string original = locale.CurrentLanguage;
        string? enabled = Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable);
        string? oldRoot = Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable);
        string root = CreateIsolatedStoreRoot();
        try
        {
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, "1");
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable, root);
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
            Assert.Equal(root, PathDiscovery.ResolveDataRootWithoutCreating());
            foreach (var type in new[] { TemplateType.Filter, TemplateType.Screener, TemplateType.Indicator, TemplateType.Column })
                Assert.Equal(Path.Combine(root, "Templates", type.ToString()), PathDiscovery.ResolveTemplatesDirectoryWithoutCreating(type));
            foreach (string filename in new[] { "indicator_templates.json", "column_templates.json" })
                Assert.Equal(Path.Combine(root, "Config", filename), PathDiscovery.ResolveConfigPathWithoutCreating(filename));

            locale.Initialize(from);
            Guid filterId, screenerId;
            using (var writer = new TemplateService())
            {
                // Complete the real legacy-path check before either editor starts its initial catalog load.
                await writer.EnsureMigratedAsync();
                var filters = FilterVm(writer);
                filters.AddRuleForField("Close"); filters.AddRuleForField("ShortName");
                var window = new FilterSettingsWindow { DataContext = filters };
                try
                {
                    window.Show(); Settle();
                    FilterBox(window, filters.Rules[0]).SelectedItem = ">=";
                    FilterBox(window, filters.Rules[1]).SelectedItem = "!*="; Settle();
                    filters.Rules[0].Value = "1"; filters.Rules[1].Value = "P08";
                    filters.NewTemplateName = "P08 filter";
                    Assert.True(filters.SaveTemplateCommand.CanExecute(null));
                    await ((IAsyncRelayCommand)filters.SaveTemplateCommand).ExecuteAsync(null);
                    filterId = Assert.Single(filters.Templates).Id;
                }
                finally { window.Close(); }

                using var vm = new IndicatorRegistrationViewModel(IndicatorFactory.Default, templateService: writer);
                var view = new IndicatorRegistrationView { DataContext = vm };
                var host = new Window { Content = view, Width = 1280, Height = 800 };
                try
                {
                    host.Show(); Settle();
                    var box = ScannerBox(view, vm);
                    SelectCatalog(vm, "SMA"); Settle();
                    box.SelectedItem = ComparisonOperator.GreaterThanOrEqual;
                    vm.RightNumericValue = 1m; Settle();
                    Assert.True(vm.RegisterIndicatorCommand.CanExecute(null)); vm.RegisterIndicatorCommand.Execute(null);
                    SelectCatalog(vm, "ShortName"); Settle();
                    box.SelectedItem = ComparisonOperator.DoesNotContain;
                    vm.RightStringValue = "P08"; Settle();
                    Assert.True(vm.RegisterIndicatorCommand.CanExecute(null)); vm.RegisterIndicatorCommand.Execute(null);
                    vm.NewTemplateName = "P08 screener";
                    await vm.SaveTemplateCommand.ExecuteAsync(null);
                    screenerId = Assert.Single(vm.Templates).Id;
                }
                finally { host.Close(); }
            }
            Assert.True(File.Exists(Path.Combine(root, "Templates", "Filter", $"{filterId}.json")));
            Assert.True(File.Exists(Path.Combine(root, "Templates", "Screener", $"{screenerId}.json")));
            locale.Initialize(to);
            using var reader = new TemplateService();
            var loaded = FilterVm(reader);
            await Until(() => loaded.Templates.Count == 1, "Fresh filter editor did not discover saved template.");
            var template = loaded.Templates.Single();
            Assert.Equal(filterId, template.Id);
            await ((IAsyncRelayCommand)loaded.LoadTemplateCommand).ExecuteAsync(template);
            var reopened = new FilterSettingsWindow { DataContext = loaded };
            try
            {
                reopened.Show(); Settle();
                Assert.Equal(2, loaded.Rules.Count);
                for (int i = 0; i < loaded.Rules.Count; i++)
                {
                    var r = loaded.Rules[i];
                    string field = i == 0 ? "Close" : "ShortName";
                    string op = i == 0 ? ">=" : "!*=";
                    Assert.Equal(field, r.Field); Assert.Equal(i == 0 ? "1" : "P08", r.Value);
                    Assert.Equal(i == 0 ? "Numeric" : "String", r.CompareMode);
                    Assert.False(r.IsCompareToField); Assert.Null(r.SecondaryValue);
                    Assert.False(r.HasProblem);
                    var box = FilterBox(reopened, r);
                    // Read the actual presentation before ever writing a new selection to the loaded control.
                    Assert.Equal(op, r.Operator); Assert.Equal(op, box.SelectedItem); Assert.Equal(op, SelectedText(box).Text);
                    await Hover(reopened, box, Full(op, to) + "\n" + Hint(field, to));
                }
            }
            finally { reopened.Close(); }

            using var restored = new IndicatorRegistrationViewModel(IndicatorFactory.Default, templateService: reader);
            var restoredView = new IndicatorRegistrationView { DataContext = restored };
            var restoredHost = new Window { Content = restoredView, Width = 1280, Height = 800 };
            try
            {
                restoredHost.Show(); Settle();
                await Until(() => restored.Templates.Count == 1, "Fresh screener did not discover saved template.");
                var saved = restored.Templates.Single();
                Assert.Equal(screenerId, saved.Id);
                var editorBeforeLoad = restored.LeftSelectedIndicator;
                await restored.LoadTemplateCommand.ExecuteAsync(saved); Settle();
                Assert.Same(editorBeforeLoad, restored.LeftSelectedIndicator); // Loading restores entries, not the editor.
                Assert.Collection(restored.RegisteredEntries, a =>
                {
                    Assert.Equal(ScreenerItemCategoryType.Indicator, a.LeftHand.CategoryType);
                    Assert.Equal(IndicatorType.SMA, a.LeftHand.IndicatorType);
                    Assert.Equal(ComparisonOperator.GreaterThanOrEqual, a.Operator);
                    Assert.Equal(RightHandTargetMode.NumericValue, a.TargetMode); Assert.Equal(1m, a.RightNumericValue);
                }, b =>
                {
                    Assert.Equal(ScreenerItemCategoryType.Column, b.LeftHand.CategoryType);
                    Assert.Equal("ShortName", ScreenerTextFields.Resolve(b.LeftHand.OutputName));
                    Assert.Equal(ComparisonOperator.DoesNotContain, b.Operator);
                    Assert.Equal(RightHandTargetMode.StringValue, b.TargetMode); Assert.Equal("P08", b.RightStringValue);
                });
            }
            finally { restoredHost.Close(); }
        }
        finally
        {
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable, oldRoot);
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, enabled);
            locale.Initialize(original);
            // Retain the tiny isolated template artifacts for provenance; no production template is accessed.
        }
    }


    [AvaloniaTheory]
    [InlineData("Close", "Between", "Open", "Indicator")]
    [InlineData("Sector", "In", "Industry", "Indicator")]
    [InlineData("ShortName", "P08Unknown", "Sector", "Indicator")]
    public void AStoredRuleWithAFieldComparisonOnAListOrRangeOperator_ShowsItsOperator(string field, string op, string target, string mode)
    {
        var localization = new Mock<ILocalizationService>();
        localization.Setup(l => l.GetString(It.IsAny<string>())).Returns((string key) => key);
        var settings = new FilterSettings { Rules = { new FilterRule { Field = field, Operator = op, Value = target, IsCompareToField = true, CompareMode = mode } } };
        var viewModel = new FilterSettingsViewModel(settings, localization.Object, new WatchlistColumnRegistryWrapper(), Mock.Of<ITemplateService>());
        var window = new FilterSettingsWindow { DataContext = viewModel };

        window.Show();
        for (int tick = 0; tick < SettleTicks; tick++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        ComboBox operatorBox = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(), box => box.ItemsSource is System.Collections.IEnumerable items && items.Cast<object>().Contains(op));
        Assert.Equal(op, operatorBox.SelectedItem);
        Assert.Equal(op, viewModel.Rules[0].Operator);
        Assert.Equal(op, SelectedText(operatorBox).Text);
        Assert.Equal(operatorBox.Items.Count - 1, operatorBox.SelectedIndex);
        Assert.True(viewModel.Rules[0].HasProblem);
        window.Close();
    }
}
