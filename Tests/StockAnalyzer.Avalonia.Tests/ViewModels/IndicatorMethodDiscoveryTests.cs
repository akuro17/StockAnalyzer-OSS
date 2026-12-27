using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Backtest;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("LocalizationSharedState")]
public sealed class IndicatorMethodDiscoveryTests
{
    // Appendix A acceptance data, including the seven independently selectable P25 shapes.
    private static readonly Dictionary<IndicatorType, (string Ja, string En)> Expected = new()
    {
        [IndicatorType.ThrustContinuity] = ("スラスト連続性と実体拡大", "Thrust continuity and body expansion"),
        [IndicatorType.WilliamsFractal] = ("フラクタル分析", "Fractal analysis"),
        [IndicatorType.RsiFailureSwing] = ("RSI失敗スイング", "RSI failure swing"),
        [IndicatorType.GapRecovery] = ("窓埋め分析", "Gap filling"),
        [IndicatorType.BreakoutPersistence] = ("高値・安値更新頻度と押し目の浅さ", "High and low renewal frequency / Pullback severity"),
        [IndicatorType.ConfirmedLegs] = ("ジグザグ分析 / スイング分析 / 押し目深度と回復速度 / 時間価格対称性分析", "ZigZag analysis / Swing analysis / Retracement and recovery / Time price symmetry"),
        [IndicatorType.OscillatorConfirmation] = ("コンバージェンス / オシレーター反転分析", "Convergence / Oscillator reversal"),
        [IndicatorType.ResidualChannel] = ("回帰チャネル", "Regression channel"),
        [IndicatorType.ReturnHistogram] = ("ヒストグラム分析", "Histogram analysis"),
        [IndicatorType.CausalHaar] = ("ウェーブレット解析", "Wavelet analysis / Haar"),
        [IndicatorType.CalendarReturns] = ("季節性分析", "Seasonality"),
        [IndicatorType.SwingChannel] = ("トレンドライン分析 / チャネル分析", "Trendline analysis / Channel analysis"),
        [IndicatorType.RangeImpulse] = ("ディスプレイスメント / プレミアム・ディスカウント", "Displacement / Premium discount"),
        [IndicatorType.SpreadVolume] = ("VSA", "Volume Spread Analysis / VSA / No Supply / No Demand"),
        [IndicatorType.TripleReversal] = ("トリプルトップ・ボトム", "Triple top / Triple bottom"),
        [IndicatorType.Rectangle] = ("レクタングル / 境界ブレイクアウト", "Rectangle / Boundary Breakout"),
        [IndicatorType.RisingWedge] = ("ウェッジ / 境界ブレイクアウト", "Wedge / Boundary Breakout"),
        [IndicatorType.FallingWedge] = ("ウェッジ / 境界ブレイクアウト", "Wedge / Boundary Breakout"),
        [IndicatorType.AscendingTriangle] = ("三角保ち合い / 境界ブレイクアウト", "Triangle / Boundary Breakout"),
        [IndicatorType.DescendingTriangle] = ("三角保ち合い / 境界ブレイクアウト", "Triangle / Boundary Breakout"),
        [IndicatorType.SymmetricTriangle] = ("三角保ち合い / 境界ブレイクアウト", "Triangle / Boundary Breakout"),
        [IndicatorType.Pennant] = ("ペナント / 境界ブレイクアウト", "Pennant / Boundary Breakout"),
        [IndicatorType.CupHandle] = ("カップウィズハンドル", "Cup with handle"),
        [IndicatorType.DailyAmd] = ("AMDモデル", "AMD model / Accumulation Manipulation Distribution"),
        [IndicatorType.NominalCycles] = ("サイクル分析 / ハーストサイクル理論", "Cycle analysis / Hurst cycle theory / FLD / VTL"),
        [IndicatorType.StructureConfluence] = ("スマートマネーコンセプト（SMC）", "Smart Money Concepts / SMC"),
        [IndicatorType.ReversalEvidence] = ("プライスアクション分析 / 逆張り分析（価格・出来高推定） / 逆張り分析", "Price action / Contrarian analysis"),
        [IndicatorType.MarketPhases] = ("マーケットサイクル理論", "Market cycle theory"),
        [IndicatorType.DowConfirmation] = ("ダウ理論", "Dow theory"),
    };

    private static IndicatorSettingsDialogViewModel Library()
    {
        var templates = new Mock<ITemplateService>();
        templates.Setup(s => s.GetAllAsync<IndicatorTemplate>(TemplateType.Indicator))
            .ReturnsAsync(new List<IndicatorTemplate>());
        return new IndicatorSettingsDialogViewModel(Mock.Of<IDialogService>(), IndicatorFactory.Default,
            Mock.Of<IToastNotificationService>(), templates.Object, Mock.Of<IIndicatorUserDefaultService>())
            { IsLibraryMode = true };
    }

    private static bool Alias(IndicatorType? type, string query) =>
        type.HasValue && Expected.TryGetValue(type.Value, out var terms) &&
        (terms.Ja + " / " + terms.En).Split(" / ").Any(s => s.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase));

    private static bool Legacy(string display, string name, string query) =>
        display.Contains(query, StringComparison.OrdinalIgnoreCase) || name.Contains(query, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void SearchesPreserveEligibleRowsAndOrder()
    {
        using var library = Library();
        using var screener = new IndicatorRegistrationViewModel(IndicatorFactory.Default);
        var all = screener.NavGroups.First(g => g.IsAllFilters);
        screener.SelectedGroupItem = all;
        var backtest = new BacktestIndicatorSelectionViewModel(new ScreenerCatalogProvider(),
            new LocalizationService(), IndicatorFactory.Default);
        var rows = library.FilteredCatalogItems.ToArray();
        var filters = screener.FilteredIndicators.ToArray();
        var runs = backtest.FilteredItems.ToArray();
        Assert.DoesNotContain(rows, r => r.Type is IndicatorType.BoundaryBreakout
            or IndicatorType.IchimokuProjections
            or IndicatorType.FibonacciMap
            or IndicatorType.FailedSwingZone
            or IndicatorType.GannMap
            or IndicatorType.LiquidityMap);
        Assert.All(Expected.Keys, t => Assert.Single(rows, r => r.Type == t));
        Assert.Contains(filters, r => r.IndicatorType == IndicatorType.SpreadVolume);
        Assert.Contains(runs, r => r.IndicatorType == IndicatorType.SpreadVolume);

        var queries = Expected.Values.SelectMany(v => (v.Ja + " / " + v.En).Split(" / "))
            .Concat(new[] { " vSa ", "  ", "", "MA", " RSI ", "NoSuchAlias_999", "CWT", "intraday AMD", null });
        foreach (var query in queries.Distinct())
        {
            library.SearchText = screener.SearchText = backtest.SearchText = query!;
            // Re-select All to run the same filter synchronously without a debounce timer wait.
            screener.SelectedGroupItem = null;
            screener.SelectedGroupItem = all;
            var q = query?.Trim() ?? "";
            Assert.Equal(rows.Where(r => Legacy(r.DisplayName, r.ShortName, q) || Alias(r.Type, q)),
                library.FilteredCatalogItems);
            Assert.Equal(filters.Where(r => Legacy(r.DisplayName, r.ShortName, q) ||
                (r.CategoryType == ScreenerItemCategoryType.Indicator && Alias(r.IndicatorType, q))),
                screener.FilteredIndicators);
            Assert.Equal(runs.Where(r => Legacy(r.DisplayName, r.ShortName, q.Length == 0 ? "" : query!)
                || Alias(r.IndicatorType, q)), backtest.FilteredItems);
        }
    }

    [Fact]
    public void RefreshChangesOnlyCaptionsAndUnsubscribes()
    {
        var locale = LocalizationManager.Instance;
        var previous = locale.CurrentLanguage;
        var path = Path.Combine(TestSolution.Root, "StockAnalyzer.Avalonia", "Resources", "Locales");
        try
        {
            using var vm = Library();
            var selected = vm.AllCatalogItems.Single(r => r.Type == IndicatorType.SpreadVolume);
            vm.SelectedCatalogItem = selected;
            var editor = Assert.IsType<CoreIndicatorSettings>(vm.SelectedLibraryIndicatorSettings);
            editor.DisplayName = "Custom VSA";
            var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
            var saved = JsonSerializer.Serialize(editor, options);
            var restored = JsonSerializer.Deserialize<CoreIndicatorSettings>(saved, options)!;
            Assert.Equal(editor.TypeEnum, restored.TypeEnum);
            Assert.Equal(editor.DisplayName, restored.DisplayName);
            Assert.Equal(editor.ParameterObject?.GetType(), restored.ParameterObject?.GetType());
            foreach (var language in new[] { "ja", "en", "ja" })
            {
                locale.Initialize(language, path);
                Assert.Same(selected, vm.SelectedCatalogItem);
                Assert.Same(editor, vm.SelectedLibraryIndicatorSettings);
                Assert.Equal(saved, JsonSerializer.Serialize(editor, options));
                foreach (var row in vm.AllCatalogItems)
                {
                    if (!Expected.TryGetValue(row.Type, out var names))
                    {
                        Assert.Equal(row.DisplayName, row.CatalogCaption);
                        Assert.Null(row.CatalogToolTip);
                        continue;
                    }

                    var alias = (language == "ja" ? names.Ja : names.En).Split(" / ")[0];
                    Assert.True(locale.TryGet($"MethodScope_{row.Type}", out var scope));
                    Assert.False(string.IsNullOrWhiteSpace(scope));
                    var suffix = alias.Equals(row.DisplayName, StringComparison.OrdinalIgnoreCase) ? "" : " — " + alias;
                    Assert.Equal($"{row.DisplayName}{suffix} ({scope})", row.CatalogCaption);
                    Assert.Equal(row.CatalogCaption, row.CatalogToolTip);
                }
            }

            vm.IsPriceSelected = true;
            var price = IndicatorSettingsDialogViewModel.PriceCatalogItems.Last();
            vm.SelectedCatalogItem = price;
            locale.Initialize("en", path);
            Assert.Same(price, vm.SelectedCatalogItem);
            Assert.Equal(price.PriceType, vm.SelectedLibraryIndicatorSettings!.PriceSource);
            vm.Dispose();
            var caption = selected.CatalogCaption;
            locale.Initialize("ja", path);
            Assert.Equal(caption, selected.CatalogCaption);
        }
        finally { locale.Initialize(previous, path); }
    }

    [Fact]
    public void AliasesAreRestrictedToRealIndicatorRows()
    {
        var item = new ScreenerCatalogItem { IndicatorType = IndicatorType.StructureConfluence };
        foreach (var category in new[] { ScreenerItemCategoryType.Column, ScreenerItemCategoryType.Criteria })
        {
            item.CategoryType = category;
            Assert.False(IndicatorMethodDiscovery.Matches(item, "SMC"));
        }
        item.CategoryType = ScreenerItemCategoryType.Indicator;
        foreach (var type in new IndicatorType?[] { null, IndicatorType.Price, IndicatorType.BoundaryBreakout })
        {
            item.IndicatorType = type;
            Assert.False(IndicatorMethodDiscovery.Matches(item, "Triangle"));
            Assert.False(IndicatorMethodDiscovery.Matches(item, "Boundary Breakout"));
        }
    }
}
