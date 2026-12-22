using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Screener;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

/// <summary>
/// Guard against silent localization gaps: <see cref="LocalizationManager.Get"/> returns the debug
/// fallback <c>"[" + key + "]"</c> for an unknown key, so a <c>{l:Localize KEY}</c> added to XAML but
/// not to every locale file only surfaces when a user reports the raw <c>[KEY]</c> text in the UI
/// (as happened with <c>Group_Parameters</c> / <c>Group_Colors</c> and
/// <c>FilterSettings_ToolTip_TextInputMode</c>). This test fails instead, naming the key and the file.
/// Scope: keys referenced from <c>*.axaml</c> via the <c>l:Localize</c> markup extension, plus the
/// keys <c>DataWindowViewModel</c> resolves from code (see
/// <see cref="DataWindowViewModel_CodeReferencedLocalizationKeys_ResolveInEveryLocale"/>), the literal
/// <c>LocalizationManager.Instance["..."]</c> keys of <c>TickerListViewModel</c>, the settings category
/// title keys and the enum keys the <c>EnumToLocalizedNameConverter</c> resolves for the Tickers settings
/// page. Keys looked up from code in other files are still not covered here.
/// </summary>
public class LocalizationKeyCoverageTests
{
    // Split "StockAnalyzer.Avalonia.Resources.Locales.{0}.json" once, so the resource-name shape lives
    // only in LocalizationManager and this test stays correct if it ever changes.
    private static readonly string LocaleResourcePrefix =
        LocalizationManager.LocaleResourceNameFormat.Substring(0, LocalizationManager.LocaleResourceNameFormat.IndexOf("{0}", StringComparison.Ordinal));
    private static readonly string LocaleResourceSuffix =
        LocalizationManager.LocaleResourceNameFormat.Substring(LocalizationManager.LocaleResourceNameFormat.IndexOf("{0}", StringComparison.Ordinal) + "{0}".Length);

    /// <summary>Language codes of every embedded <c>Resources/Locales/*.json</c> actually shipped in
    /// the Avalonia assembly - discovered, not hardcoded, so a newly added locale is covered
    /// automatically.</summary>
    private static readonly string[] Locales = DiscoverLocaleCodes();

    private static readonly Regex LocalizeKeyPattern =
        new(@"\{\s*l:Localize\s+(?:Key\s*=\s*)?([A-Za-z0-9_.]+)", RegexOptions.Compiled);

    // A string-literal argument to GetString("..."); the parameter declaration GetString(string key)
    // and the variable form Instance[key] both fail the quotes, so only real key literals match.
    private static readonly Regex GetStringKeyPattern =
        new(@"GetString\(\s*""([A-Za-z0-9_]+)""\s*\)", RegexOptions.Compiled);

    // A string-literal key in LocalizationManager.Instance["..."]; the variable form Instance[key] fails the quotes.
    private static readonly Regex InstanceKeyPattern =
        new(@"LocalizationManager\.Instance\[\s*""([A-Za-z0-9_]+)""\s*\]", RegexOptions.Compiled);

    private static string[] DiscoverLocaleCodes()
    {
        return typeof(LocalizationManager).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(LocaleResourcePrefix, StringComparison.Ordinal)
                        && n.EndsWith(LocaleResourceSuffix, StringComparison.Ordinal)
                        && n.Length > LocaleResourcePrefix.Length + LocaleResourceSuffix.Length)
            .Select(n => n.Substring(LocaleResourcePrefix.Length, n.Length - LocaleResourcePrefix.Length - LocaleResourceSuffix.Length))
            .Where(code => !code.Contains('.'))
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToArray();
    }

    private static string LocaleResourceName(string languageCode) =>
        string.Format(LocalizationManager.LocaleResourceNameFormat, languageCode);

    [Fact]
    public void EveryLocalizeKeyInXaml_ResolvesInEveryLocale()
    {
        var localeKeys = Locales.ToDictionary(l => l, LoadLocaleKeys);
        var axamlKeys = ScanAxamlLocalizeKeys();

        Assert.NotEmpty(axamlKeys);

        var problems = new List<string>();
        foreach (var (key, files) in axamlKeys.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            foreach (var locale in Locales)
            {
                if (!localeKeys[locale].Contains(key))
                {
                    problems.Add($"  '{key}' missing from {locale}.json  (used in: {string.Join(", ", files.OrderBy(f => f, StringComparer.Ordinal))})");
                }
            }
        }

        Assert.True(
            problems.Count == 0,
            "XAML l:Localize keys with no localization entry:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void NT02_NoteSearchBannerAndSaveTooltip_UseExistingBindingsAndLocales()
    {
        var document = System.Xml.Linq.XDocument.Load(Path.Combine(TestSolution.Root,
            "StockAnalyzer.Avalonia", "Views", "Notes", "NoteTimelineView.axaml"));
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var search = document.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "SearchSuggestionBox");
        var banner = Assert.Single(search.Parent!.Elements().Where(e =>
            (string?)e.Attribute("Text") == "{l:Localize Note_SearchTruncatedBanner}"));
        Assert.Equal("{Binding IsSearchTruncatedVisible}", (string?)banner.Attribute("IsVisible"));
        Assert.DoesNotContain(banner.Ancestors(), e => e.Name.LocalName == "ItemsControl");
        var save = document.Descendants().Single(e => e.Name.LocalName == "Button" &&
            ((string?)e.Attribute("Command"))?.EndsWith(".SaveEditCommand}", StringComparison.Ordinal) == true);
        Assert.Equal("{Binding StorageDisabledToolTip}", (string?)save.Attribute("ToolTip.Tip"));
        Assert.Equal("True", (string?)save.Attribute("ToolTip.ShowOnDisabled"));
        foreach (var locale in Locales)
        {
            var keys = LoadLocaleKeys(locale);
            Assert.Contains("Note_SearchTruncatedBanner", keys);
            Assert.Contains("Note_ReadOnlyBanner", keys);
        }
    }

    [Fact]
    public void Scan_FindsAPlausibleNumberOfKeys()
    {
        var axamlKeys = ScanAxamlLocalizeKeys();
        Assert.True(axamlKeys.Count > 100, $"Expected the axaml scan to find >100 distinct l:Localize keys, found {axamlKeys.Count}. The scan or the source path is probably broken.");

        Assert.True(Locales.Length >= 2, $"Locale discovery found {Locales.Length} embedded locale(s) ({string.Join(", ", Locales)}); expected at least 'en' and 'ja'. The manifest-resource scan is probably broken.");
        Assert.Contains("en", Locales);

        foreach (var locale in Locales)
        {
            Assert.True(LoadLocaleKeys(locale).Count > 100, $"Locale '{locale}' resolved to too few keys; embedded resource lookup is probably broken.");
        }
    }

    /// <summary>
    /// A locale JSON with a repeated top-level key is silently resolved last-wins by
    /// <see cref="LocalizationManager"/>, so appending a block without de-duplicating against the
    /// existing keys changes resolved strings invisibly (this is exactly what broke the Ichimoku
    /// parameter labels). Fail loudly instead, naming every duplicated key.
    /// </summary>
    [Fact]
    public void NoLocaleFileHasDuplicateTopLevelKeys()
    {
        var problems = new List<string>();
        foreach (var locale in Locales)
        {
            var dups = LoadLocaleKeyList(locale)
                .GroupBy(k => k, StringComparer.Ordinal)
                .Where(g => g.Count() > 1)
                .Select(g => $"  {locale}.json: '{g.Key}' x{g.Count()}")
                .OrderBy(s => s, StringComparer.Ordinal);
            problems.AddRange(dups);
        }

        Assert.True(problems.Count == 0, "Duplicate top-level keys in locale files:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// Every localization key must exist in every shipped locale; a key present in one locale only
    /// surfaces as the raw <c>[KEY]</c> fallback for users of the other language.
    /// </summary>
    [Fact]
    public void LocaleKeySets_AreIdenticalAcrossLocales()
    {
        var sets = Locales.ToDictionary(l => l, LoadLocaleKeys);

        var problems = new List<string>();
        foreach (var locale in Locales)
        {
            foreach (var other in Locales.Where(o => o != locale))
            {
                foreach (var key in sets[locale].Except(sets[other]).OrderBy(k => k, StringComparer.Ordinal))
                    problems.Add($"  '{key}' is in {locale}.json but missing from {other}.json");
            }
        }

        Assert.True(problems.Count == 0, "Locale key sets diverge:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// <see cref="StockAnalyzer.Avalonia.ViewModels.DataWindowViewModel"/> resolves its section-title
    /// and unit-label strings by calling <c>ILocalizationService.GetString("...")</c> from code, not via
    /// <c>l:Localize</c> in XAML, so <see cref="EveryLocalizeKeyInXaml_ResolvesInEveryLocale"/> never
    /// sees them and <see cref="LocaleKeySets_AreIdenticalAcrossLocales"/> stays green while a key is
    /// absent from <em>every</em> locale. That is exactly how <c>DataWindow_Section_Drawings</c> shipped
    /// missing and surfaced as the raw <c>[DataWindow_Section_Drawings]</c> fallback in the Data tab.
    /// This scans the view model source for the literal keys instead of enumerating them here, so keys
    /// added to <c>DataWindowViewModel</c> later are covered without editing this test.
    /// </summary>
    [Fact]
    public void DataWindowViewModel_CodeReferencedLocalizationKeys_ResolveInEveryLocale()
    {
        var source = File.ReadAllText(
            Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia", "ViewModels", "DataWindowViewModel.cs"));

        var keys = GetStringKeyPattern.Matches(source)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        // Sentinel: if the regex or the source path breaks, fail loudly rather than pass vacuously.
        Assert.True(keys.Count >= 3, $"Expected to scan >=3 GetString(\"...\") keys from DataWindowViewModel.cs, found {keys.Count}.");

        var localeKeys = Locales.ToDictionary(l => l, LoadLocaleKeys);

        var problems = new List<string>();
        foreach (var key in keys)
        {
            foreach (var locale in Locales)
            {
                if (!localeKeys[locale].Contains(key))
                    problems.Add($"  '{key}' (DataWindowViewModel.cs) missing from {locale}.json");
            }
        }

        Assert.True(problems.Count == 0, "DataWindow code-referenced localization keys with no entry:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// <c>TickerListViewModel</c> resolves its messages from code (<c>LocalizationManager.Instance["..."]</c>),
    /// which the XAML scan never sees. That is how the Auto Play refusal message
    /// (<c>TickerList_AutoPlay_EmptyList</c>) could have shipped without an entry. The literal keys are scanned
    /// from the source, so keys added later are covered without editing this test.
    /// </summary>
    [Fact]
    public void TickerListViewModel_CodeReferencedLocalizationKeys_ResolveInEveryLocale()
    {
        var source = File.ReadAllText(
            Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia", "ViewModels", "TickerListViewModel.cs"));

        var keys = InstanceKeyPattern.Matches(source)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        // Sentinels: the scan itself must work, and the Auto Play keys must be part of it.
        Assert.True(keys.Count >= 10, $"Expected to scan >=10 Instance[\"...\"] keys from TickerListViewModel.cs, found {keys.Count}.");
        Assert.Contains("TickerList_AutoPlay_EmptyList", keys);
        Assert.Contains("TickerList_AutoPlay_Unavailable", keys);

        AssertKeysResolveInEveryLocale(keys, "TickerListViewModel.cs");
    }

    /// <summary>
    /// <c>ScreenerViewModel</c> resolves its status messages from code (<c>LocalizationManager.Instance["..."]</c>), which the XAML scan never sees; the literal keys are
    /// scanned from the source, so keys added later are covered without editing this test. The refusals of a condition come from <c>ScreenerUnavailableText</c> (shared with
    /// the Ticker Dashboard) and are covered by their reason.
    /// </summary>
    [Fact]
    public void ScreenerViewModel_CodeReferencedLocalizationKeys_ResolveInEveryLocale()
    {
        var source = File.ReadAllText(
            Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia", "ViewModels", "ScreenerViewModel.cs"));

        var keys = InstanceKeyPattern.Matches(source)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        // Sentinel: the scan itself must work, and the one two-symbol message the view model still names must be part of it.
        Assert.Contains("Screener_Status_ComparisonSymbolMissing", keys);

        AssertKeysResolveInEveryLocale(keys, "ScreenerViewModel.cs");
    }

    [Fact]
    public void FilterSettingsViewModel_CodeReferencedLocalizationKeys_ResolveInEveryLocale()
    {
        var source = File.ReadAllText(
            Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia", "ViewModels", "Dialogs", "FilterSettingsViewModel.cs"));

        var keys = Regex.Matches(source, @"""(FilterSettings_[A-Za-z0-9_]+)""")
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(keys.Count >= 11, $"Expected >= 11 FilterSettings_* keys in FilterSettingsViewModel.cs, found {keys.Count}.");
        AssertKeysResolveInEveryLocale(keys, "FilterSettingsViewModel.cs");
    }

    [Fact]
    public void EveryReasonAConditionCannotBeEvaluated_HasAMessageInEveryLocale()
    {
        var keys = Enum.GetValues<StockAnalyzer.Core.Services.Screener.ScreenerUnavailableReason>()
            .Select(StockAnalyzer.Avalonia.Common.ScreenerUnavailableText.KeyOf)
            .ToList();

        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        AssertKeysResolveInEveryLocale(keys, "ScreenerUnavailableText.cs");
    }

    [Fact]
    public void PerformanceSettingsViewModel_CodeReferencedLocalizationKeys_ResolveInEveryLocale()
    {
        var source = File.ReadAllText(
            Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia", "ViewModels", "Dialogs", "PerformanceSettingsViewModel.cs"));

        var keys = InstanceKeyPattern.Matches(source)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(keys.Count >= 14, $"Expected >=14 Instance[\"...\"] keys in PerformanceSettingsViewModel.cs, found {keys.Count}.");
        Assert.Contains("Settings_Performance_Preset_AutoDetected", keys);
        Assert.Contains("Settings_Performance_RestartBannerFormat", keys);

        AssertKeysResolveInEveryLocale(keys, "PerformanceSettingsViewModel.cs");
    }

    [Fact]
    public void ExportChartImageDialogViewModel_CodeReferencedLocalizationKeys_ResolveInEveryLocale()
    {
        var source = File.ReadAllText(
            Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia", "ViewModels", "Dialogs", "ExportChartImageDialogViewModel.cs"));

        var keys = Regex.Matches(source, @"LocalizeOrDefault\(\s*""([A-Za-z0-9_]+)""")
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(keys.Count >= 8, $"Expected >=8 LocalizeOrDefault keys in ExportChartImageDialogViewModel.cs, found {keys.Count}.");
        Assert.Contains("Dialog_ExportChartImage_OverwriteConfirm", keys);
        Assert.Contains("Dialog_ExportChartImage_RatioClampedFormat", keys);
        Assert.Contains("Dialog_ExportChartImage_SaveCancelled", keys);

        AssertKeysResolveInEveryLocale(keys, "ExportChartImageDialogViewModel.cs");
    }

    [Fact]
    public void ExportChartAspectRatioEnums_HaveLocalizedKeysInEveryLocale()
    {
        var sizingModeKeys = Enum.GetValues<ChartExportCustomSizingMode>()
            .Select(m => $"Enum_{nameof(ChartExportCustomSizingMode)}_{m}");
        var axisKeys = Enum.GetValues<ChartExportRatioBaseAxis>()
            .Select(a => $"Enum_{nameof(ChartExportRatioBaseAxis)}_{a}");

        AssertKeysResolveInEveryLocale(sizingModeKeys.Concat(axisKeys).ToList(), "ExportChartEnums");
    }

    /// <summary>
    /// <see cref="StockAnalyzer.Avalonia.ViewModels.IndicatorRegistrationViewModel"/> resolves header and
    /// navigation titles by calling <c>ILocalizationService.GetString("...")</c> from code, which the XAML
    /// scan never sees. This scans the view model source for literal keys so keys added later are covered.
    /// </summary>
    [Fact]
    public void IndicatorRegistrationViewModel_CodeReferencedLocalizationKeys_ResolveInEveryLocale()
    {
        var source = File.ReadAllText(
            Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia", "ViewModels", "IndicatorRegistrationViewModel.cs"));

        var keys = GetStringKeyPattern.Matches(source)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        // Sentinel: if the regex or the source path breaks, fail loudly rather than pass vacuously.
        Assert.True(keys.Count >= 5, $"Expected to scan >=5 GetString(\"...\") keys from IndicatorRegistrationViewModel.cs, found {keys.Count}.");

        AssertKeysResolveInEveryLocale(keys, "IndicatorRegistrationViewModel.cs");
    }

    /// <summary>
    /// <see cref="StockAnalyzer.Avalonia.ViewModels.Backtest.BacktestIndicatorSelectionViewModel"/> resolves
    /// messages, field labels, and frame titles by calling <c>ILocalizationService.GetString("...")</c> from code.
    /// This scans the view model source for literal keys so keys added later are covered.
    /// </summary>
    [Fact]
    public void BacktestIndicatorSelectionViewModel_CodeReferencedLocalizationKeys_ResolveInEveryLocale()
    {
        var source = File.ReadAllText(
            Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia", "ViewModels", "Backtest", "BacktestIndicatorSelectionViewModel.cs"));

        var keys = GetStringKeyPattern.Matches(source)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        // Sentinel: if the regex or the source path breaks, fail loudly rather than pass vacuously.
        Assert.True(keys.Count >= 10, $"Expected to scan >=10 GetString(\"...\") keys from BacktestIndicatorSelectionViewModel.cs, found {keys.Count}.");

        AssertKeysResolveInEveryLocale(keys, "BacktestIndicatorSelectionViewModel.cs");
    }

    [Fact]
    public void DslWorkbenchViewModel_CodeReferencedLocalizationKeys_ResolveInEveryLocale()
    {
        var source = File.ReadAllText(
            Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia", "ViewModels", "DslWorkbenchViewModel.cs"));

        var workbenchKeyPattern = new Regex(@"GetLocalized(?:OrDefault|Format)\(\s*""([A-Za-z0-9_]+)""\s*,", RegexOptions.Compiled);
        var keys = workbenchKeyPattern.Matches(source)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(keys.Count >= 18, $"Expected >=18 localized keys in DslWorkbenchViewModel.cs, found {keys.Count}.");
        AssertKeysResolveInEveryLocale(keys, "DslWorkbenchViewModel.cs");
    }

    /// <summary>
    /// Navigation group titles in Screener and Backtest are resolved from <see cref="ScreenerIndicatorGroup.LocalizationKey"/>;
    /// each group's key must resolve in every locale or fall back to an unlocalized raw key.
    /// </summary>
    [Fact]
    public void ScreenerIndicatorGroup_CatalogLocalizationKeys_ResolveInEveryLocale()
    {
        var keys = ScreenerIndicatorGroup.GetDefaultGroups()
            .Select(g => g.LocalizationKey)
            .Where(k => !string.IsNullOrEmpty(k))
            .Select(k => k!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(18, keys.Count);
        AssertKeysResolveInEveryLocale(keys, "ScreenerIndicatorGroup.GetDefaultGroups()");
    }

    /// <summary>
    /// Backtest template condition section headers are dynamically constructed as
    /// <c>Backtest_Template_Root_{section}{side}</c> in <c>BacktestIndicatorSelectionViewModel</c>.
    /// Every canonical root must resolve in every locale.
    /// </summary>
    [Fact]
    public void BacktestTemplateRootKeys_ResolveInEveryLocale()
    {
        var keys = BacktestConditionTree.CanonicalRoots
            .Select(r => $"Backtest_Template_Root_{BacktestConditionTree.RootName(r.Section, r.Side)}")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(6, keys.Count);
        AssertKeysResolveInEveryLocale(keys, "BacktestConditionTree.CanonicalRoots");
    }

    /// <summary>
    /// A settings category title is resolved by <c>LocalizeConverter</c> from <c>SettingsCategory.TitleKey</c>, not by
    /// <c>l:Localize</c>, so a new category (Tickers) with a title key missing from a locale would show its raw key.
    /// </summary>
    [Fact]
    public void SettingsCategoryTitleKeys_ResolveInEveryLocale()
    {
        var keys = new List<string>();
        void Collect(IEnumerable<StockAnalyzer.Avalonia.Models.SettingsCategory> categories)
        {
            foreach (var category in categories)
            {
                keys.Add(category.TitleKey);
                Collect(category.Children);
            }
        }
        Collect(StockAnalyzer.Avalonia.Models.SettingsConstants.Categories);

        Assert.Contains("Settings_Tickers", keys);
        AssertKeysResolveInEveryLocale(keys.Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList(), "SettingsConstants.Categories");
    }

    /// <summary>
    /// The Tickers settings ComboBox shows <c>TickerColumnSelectionScope</c> through
    /// <c>EnumToLocalizedNameConverter</c>, which resolves the key <c>{EnumTypeName}_{Value}</c> at runtime; nothing in
    /// XAML or C# spells those keys out, so each value needs an explicit check (a renamed value silently loses its label).
    /// </summary>
    [Fact]
    public void TickerColumnSelectionScope_ConverterResolvedKeys_ResolveInEveryLocale()
    {
        var keys = Enum.GetValues<StockAnalyzer.Core.Models.Settings.TickerColumnSelectionScope>()
            .Select(v => $"{nameof(StockAnalyzer.Core.Models.Settings.TickerColumnSelectionScope)}_{v}")
            .ToList();

        Assert.Equal(2, keys.Count);
        AssertKeysResolveInEveryLocale(keys, "EnumToLocalizedNameConverter");
    }

    /// <summary>
    /// The "Read more" wording shared by the Notes timeline toggle and the Tickers Notes popup is resolved from C#
    /// (<c>NoteReadMoreLabel</c>), which the XAML scan never sees. Its English wording must stay "Read more" so the
    /// timeline toggle ("Read more" + arrow) reads exactly as it did before it was localized.
    /// </summary>
    [Fact]
    public void NoteReadMoreLabel_LocalizationKey_ResolvesInEveryLocale_WithUnchangedEnglishWording()
    {
        var key = StockAnalyzer.Avalonia.Common.NoteReadMoreLabel.LocalizationKey;
        AssertKeysResolveInEveryLocale(new[] { key }, "NoteReadMoreLabel");

        using var stream = typeof(LocalizationManager).Assembly.GetManifestResourceStream(LocaleResourceName("en"));
        Assert.NotNull(stream);
        using var document = JsonDocument.Parse(stream!);
        Assert.Equal("Read more", document.RootElement.GetProperty(key).GetString());
    }

    /// <summary>
    /// The timeline toggle's "Show less" wording is resolved from C# as well. English is the wording in every shipped
    /// locale on purpose (the Japanese UI keeps the English toggle words, as the "Read more" key does).
    /// </summary>
    [Fact]
    public void NoteShowLessLabel_LocalizationKey_ResolvesInEveryLocale_WithEnglishWording()
    {
        var key = StockAnalyzer.Avalonia.Common.NoteReadMoreLabel.ShowLessLocalizationKey;
        AssertKeysResolveInEveryLocale(new[] { key }, "NoteReadMoreLabel.ShowLess");

        foreach (var locale in new[] { "en", "ja" })
        {
            using var stream = typeof(LocalizationManager).Assembly.GetManifestResourceStream(LocaleResourceName(locale));
            Assert.NotNull(stream);
            using var document = JsonDocument.Parse(stream!);
            Assert.Equal("Show less", document.RootElement.GetProperty(key).GetString());
        }
    }

    /// <summary>
    /// The "redock into a full panel" notice is built in <c>MainWindowViewModel</c> from a title, two message templates (panel full,
    /// re-host failed) and the four panel labels, resolved from code, so the XAML scan never sees them. The panel-full template must keep
    /// its two placeholders (panel names, tab cap) and the re-host-failed template its three (plus the failed tab count) in every locale.
    /// </summary>
    [Fact]
    public void RedockPanelFullNotice_LocalizationKeys_ResolveInEveryLocale_WithBothPlaceholders()
    {
        var keys = StockAnalyzer.Avalonia.ViewModels.MainWindowViewModel.RedockPanelFullLocalizationKeys;

        Assert.Equal(7, keys.Count);
        AssertKeysResolveInEveryLocale(keys, "MainWindowViewModel.RedockPanelFull");

        foreach (var locale in Locales)
        {
            using var stream = typeof(LocalizationManager).Assembly.GetManifestResourceStream(LocaleResourceName(locale));
            Assert.NotNull(stream);
            using var document = JsonDocument.Parse(stream!);
            var template = document.RootElement.GetProperty(StockAnalyzer.Avalonia.ViewModels.MainWindowViewModel.RedockPanelFullMessageKey).GetString();
            Assert.Contains("{0}", template);
            Assert.Contains("{1}", template);

            var failedTemplate = document.RootElement.GetProperty(StockAnalyzer.Avalonia.ViewModels.MainWindowViewModel.RedockRehostFailedMessageKey).GetString();
            Assert.Contains("{0}", failedTemplate);
            Assert.Contains("{1}", failedTemplate);
            Assert.Contains("{2}", failedTemplate);
        }
    }

    /// <summary>
    /// The Settings > Backtest equity-color ComboBox shows <c>BacktestEquityColorMode</c> through
    /// <c>EnumToLocalizedDisplayNameConverter</c>, which resolves <c>Enum_{EnumTypeName}_{Value}</c> at runtime; nothing in XAML or C#
    /// spells those keys out, so every defined value needs an explicit check (a renamed value silently loses its label).
    /// </summary>
    [Fact]
    public void BacktestEquityColorMode_ConverterResolvedKeys_ResolveInEveryLocale()
    {
        var keys = Enum.GetValues<StockAnalyzer.Core.Models.Backtest.Configuration.BacktestEquityColorMode>()
            .Select(v => $"Enum_{nameof(StockAnalyzer.Core.Models.Backtest.Configuration.BacktestEquityColorMode)}_{v}")
            .ToList();

        Assert.Equal(3, keys.Count);
        AssertKeysResolveInEveryLocale(keys, "EnumToLocalizedDisplayNameConverter");
    }

    [Fact]
    public void MarketBreadth_LocalizationKeys_ResolveInEveryLocale()
    {
        var keys = new List<string> { "Param_UniverseGroupId", "Param_MetricMode" };
        keys.AddRange(
            Enum.GetValues<StockAnalyzer.Core.Models.Parameters.MarketBreadthMetricMode>()
                .Select(v => $"Enum_{nameof(StockAnalyzer.Core.Models.Parameters.MarketBreadthMetricMode)}_{v}"));

        Assert.Equal(8, keys.Count);
        AssertKeysResolveInEveryLocale(keys, "MarketBreadth ParameterViewBuilder");
    }

    private static void AssertKeysResolveInEveryLocale(IReadOnlyList<string> keys, string origin)
    {
        var localeKeys = Locales.ToDictionary(l => l, LoadLocaleKeys);

        var problems = new List<string>();
        foreach (var key in keys)
        {
            foreach (var locale in Locales)
            {
                if (!localeKeys[locale].Contains(key))
                    problems.Add($"  '{key}' ({origin}) missing from {locale}.json");
            }
        }

        Assert.True(problems.Count == 0, $"Code-referenced localization keys with no entry ({origin}):\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// Depth-1 property names in file order, duplicates preserved (unlike <see cref="LoadLocaleKeys"/>
    /// whose HashSet collapses them). Uses <see cref="Utf8JsonReader"/> so it is insensitive to
    /// formatting.
    /// </summary>
    private static IReadOnlyList<string> LoadLocaleKeyList(string languageCode)
    {
        var assembly = typeof(LocalizationManager).Assembly;
        var resourceName = LocaleResourceName(languageCode);

        using var stream = assembly.GetManifestResourceStream(resourceName);
        Assert.True(stream != null, $"Embedded locale resource not found: {resourceName}");

        using var ms = new MemoryStream();
        stream!.CopyTo(ms);

        var reader = new Utf8JsonReader(ms.ToArray());
        var keys = new List<string>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1)
            {
                var name = reader.GetString()!;
                if (!name.StartsWith("_", StringComparison.Ordinal))
                    keys.Add(name);
            }
        }
        return keys;
    }

    private static Dictionary<string, IReadOnlyList<string>> ScanAxamlLocalizeKeys()
    {
        var avaloniaDir = Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia");
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(avaloniaDir, "*.axaml", SearchOption.AllDirectories))
        {
            var normalized = file.Replace('\\', '/');
            if (normalized.Contains("/bin/") || normalized.Contains("/obj/"))
                continue;

            var rel = Path.GetRelativePath(avaloniaDir, file).Replace('\\', '/');
            var text = File.ReadAllText(file);

            foreach (Match m in LocalizeKeyPattern.Matches(text))
            {
                var key = m.Groups[1].Value;
                if (!result.TryGetValue(key, out var files))
                {
                    files = new List<string>();
                    result[key] = files;
                }
                if (!files.Contains(rel))
                    files.Add(rel);
            }
        }

        return result.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value, StringComparer.Ordinal);
    }

    private static HashSet<string> LoadLocaleKeys(string languageCode)
    {
        var assembly = typeof(LocalizationManager).Assembly;
        var resourceName = LocaleResourceName(languageCode);

        using var stream = assembly.GetManifestResourceStream(resourceName);
        Assert.True(stream != null, $"Embedded locale resource not found: {resourceName}");

        using var reader = new StreamReader(stream!, Encoding.UTF8);
        using var document = JsonDocument.Parse(reader.ReadToEnd());

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Name.StartsWith("_", StringComparison.Ordinal))
                continue;
            if (property.Value.ValueKind == JsonValueKind.String)
                keys.Add(property.Name);
        }
        return keys;
    }
    [Theory]
    [InlineData("en", "Fit within {0}")]
    // Japanese text fixtures use Unicode escapes while asserting the exact resource wording.
    [InlineData("ja", "{0}\u4EE5\u5185\u306B\u30D5\u30A3\u30C3\u30C8")]
    public void Ir03_FixedSizePresetLabels_ExplicitlyDescribeMaximumBounds(string locale, string pattern)
    {
        using var stream = typeof(LocalizationManager).Assembly.GetManifestResourceStream(LocaleResourceName(locale));
        Assert.NotNull(stream);
        using var document = JsonDocument.Parse(stream!);
        foreach (var preset in new[]
        {
            (ChartExportSizeMode.Preset1280x720, "1280 × 720", "HD"),
            (ChartExportSizeMode.Preset1920x1080, "1920 × 1080", "Full HD"),
            (ChartExportSizeMode.Preset3840x2160, "3840 × 2160", "4K UHD")
        })
        {
            var key = $"Enum_ChartExportSizeMode_{preset.Item1}";
            Assert.Equal(string.Format(pattern, preset.Item2) + $" ({preset.Item3})",
                document.RootElement.GetProperty(key).GetString());
        }
        // CurrentWindow has no fixed bounding dimensions; Custom keeps its existing exact-size contract.
        Assert.Equal(locale == "en" ? "Current Window Size" : "\u73FE\u5728\u306E\u30A6\u30A3\u30F3\u30C9\u30A6\u30B5\u30A4\u30BA",
            document.RootElement.GetProperty("Enum_ChartExportSizeMode_CurrentWindow").GetString());
        Assert.Equal(locale == "en" ? "Custom Size" : "\u30AB\u30B9\u30BF\u30E0\u30B5\u30A4\u30BA",
            document.RootElement.GetProperty("Enum_ChartExportSizeMode_Custom").GetString());
    }

    [Fact]
    public void BatchExportAndComparisonRenderer_CodeReferencedKeys_ResolveInEveryLocale()
    {
        var scanTargets = new[]
        {
            Path.Combine("StockAnalyzer.Avalonia", "ViewModels", "Dialogs", "ChartBatchExportViewModel.cs"),
            Path.Combine("StockAnalyzer.Avalonia", "Views", "Chart", "Renderers", "SameAxisComparisonRenderer.cs"),
        };

        var literalCallPattern = new Regex(@"(?:LocalizeOrDefault|TryGet)\(\s*""([A-Za-z0-9_]+)""", RegexOptions.Compiled);
        var localeKeys = Locales.ToDictionary(l => l, LoadLocaleKeys);
        var problems = new List<string>();
        int totalFound = 0;

        foreach (string relPath in scanTargets)
        {
            string source = File.ReadAllText(Path.Combine(TestSolution.Root, relPath));
            var keys = literalCallPattern.Matches(source)
                .Select(m => m.Groups[1].Value)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();
            totalFound += keys.Count;

            foreach (string key in keys)
            {
                foreach (string locale in Locales)
                {
                    if (!localeKeys[locale].Contains(key))
                    {
                        problems.Add($"  '{key}' ({relPath}) missing from {locale}.json");
                    }
                }
            }
        }

        Assert.True(totalFound >= 15, $"Expected to scan >=15 keys from batch/comparison sources, found {totalFound}.");
        Assert.True(problems.Count == 0, "Code-referenced localization keys with no entry:\n" + string.Join("\n", problems));
    }
}
