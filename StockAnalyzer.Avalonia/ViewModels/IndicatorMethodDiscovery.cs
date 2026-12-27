using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Screener;

namespace StockAnalyzer.Avalonia.ViewModels;

/// <summary>Search-only method names. Never used to parse or persist indicator identities.</summary>
internal static class IndicatorMethodDiscovery
{
    private sealed record Method(string Japanese, string English, string[] Terms);

    private static Method Names(string ja, string en)
    {
        var japanese = ja.Split(" / ", StringSplitOptions.RemoveEmptyEntries);
        var english = en.Split(" / ", StringSplitOptions.RemoveEmptyEntries);
        return new(japanese[0], english[0], [.. japanese, .. english]);
    }

    private static readonly FrozenDictionary<IndicatorType, Method> Methods =
        new Dictionary<IndicatorType, Method>
        {
            [IndicatorType.ThrustContinuity] = Names("スラスト連続性と実体拡大", "Thrust continuity and body expansion"),
            [IndicatorType.WilliamsFractal] = Names("フラクタル分析", "Fractal analysis"),
            [IndicatorType.RsiFailureSwing] = Names("RSI失敗スイング", "RSI failure swing"),
            [IndicatorType.GapRecovery] = Names("窓埋め分析", "Gap filling"),
            [IndicatorType.BreakoutPersistence] = Names("高値・安値更新頻度と押し目の浅さ", "High and low renewal frequency / Pullback severity"),
            [IndicatorType.ConfirmedLegs] = Names("ジグザグ分析 / スイング分析 / 押し目深度と回復速度 / 時間価格対称性分析", "ZigZag analysis / Swing analysis / Retracement and recovery / Time price symmetry"),
            [IndicatorType.OscillatorConfirmation] = Names("コンバージェンス / オシレーター反転分析", "Convergence / Oscillator reversal"),
            [IndicatorType.ResidualChannel] = Names("回帰チャネル", "Regression channel"),
            [IndicatorType.ReturnHistogram] = Names("ヒストグラム分析", "Histogram analysis"),
            [IndicatorType.CausalHaar] = Names("ウェーブレット解析", "Wavelet analysis / Haar"),
            [IndicatorType.CalendarReturns] = Names("季節性分析", "Seasonality"),
            [IndicatorType.SwingChannel] = Names("トレンドライン分析 / チャネル分析", "Trendline analysis / Channel analysis"),
            [IndicatorType.FibonacciMap] = Names("フィボナッチ分析 / フィボナッチリトレースメント / フィボナッチエクステンション / フィボナッチタイムゾーン", "Fibonacci analysis / Fibonacci retracement / Fibonacci extension / Fibonacci time zones"),
            [IndicatorType.GannMap] = Names("ギャン理論 / ギャンアングル / ギャンファン / ギャンスクエア", "Gann theory / Gann angle / Gann fan / Gann square"),
            [IndicatorType.LiquidityMap] = Names("流動性分析（価格構造からの推定） / バイサイド流動性 / セルサイド流動性 / イコールハイ / イコールロー / 流動性分析", "Liquidity analysis / Buy-side liquidity / Sell-side liquidity / Equal highs / Equal lows"),
            [IndicatorType.RangeImpulse] = Names("ディスプレイスメント / プレミアム・ディスカウント", "Displacement / Premium discount"),
            [IndicatorType.SpreadVolume] = Names("VSA", "Volume Spread Analysis / VSA / No Supply / No Demand"),
            [IndicatorType.TripleReversal] = Names("トリプルトップ・ボトム", "Triple top / Triple bottom"),
            [IndicatorType.Rectangle] = Names("レクタングル / 境界ブレイクアウト", "Rectangle / Boundary Breakout"),
            [IndicatorType.RisingWedge] = Names("ウェッジ / 境界ブレイクアウト", "Wedge / Boundary Breakout"),
            [IndicatorType.FallingWedge] = Names("ウェッジ / 境界ブレイクアウト", "Wedge / Boundary Breakout"),
            [IndicatorType.AscendingTriangle] = Names("三角保ち合い / 境界ブレイクアウト", "Triangle / Boundary Breakout"),
            [IndicatorType.DescendingTriangle] = Names("三角保ち合い / 境界ブレイクアウト", "Triangle / Boundary Breakout"),
            [IndicatorType.SymmetricTriangle] = Names("三角保ち合い / 境界ブレイクアウト", "Triangle / Boundary Breakout"),
            [IndicatorType.Pennant] = Names("ペナント / 境界ブレイクアウト", "Pennant / Boundary Breakout"),
            [IndicatorType.CupHandle] = Names("カップウィズハンドル", "Cup with handle"),
            [IndicatorType.FailedSwingZone] = Names("ミティゲーションブロック", "Mitigation block"),
            [IndicatorType.DailyAmd] = Names("AMDモデル", "AMD model / Accumulation Manipulation Distribution"),
            [IndicatorType.NominalCycles] = Names("サイクル分析 / ハーストサイクル理論", "Cycle analysis / Hurst cycle theory / FLD / VTL"),
            [IndicatorType.IchimokuProjections] = Names("一目均衡表理論", "Ichimoku theory / Ichimoku price targets"),
            [IndicatorType.StructureConfluence] = Names("スマートマネーコンセプト（SMC）", "Smart Money Concepts / SMC"),
            [IndicatorType.ReversalEvidence] = Names("プライスアクション分析 / 逆張り分析（価格・出来高推定） / 逆張り分析", "Price action / Contrarian analysis"),
            [IndicatorType.MarketPhases] = Names("マーケットサイクル理論", "Market cycle theory"),
            [IndicatorType.DowConfirmation] = Names("ダウ理論", "Dow theory"),
        }.ToFrozenDictionary();

    internal static bool Matches(ScreenerCatalogItem item, string trimmedQuery) =>
        item.CategoryType == ScreenerItemCategoryType.Indicator &&
        item.IndicatorType is { } type && Matches(type, trimmedQuery);

    internal static bool Matches(IndicatorType type, string trimmedQuery)
    {
        if (string.IsNullOrWhiteSpace(trimmedQuery) || !Methods.TryGetValue(type, out var method))
            return false;

        foreach (var term in method.Terms)
            if (term.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }

    internal static string? Caption(IndicatorType type, string displayName, LocalizationManager locale)
    {
        if (!Methods.TryGetValue(type, out var method)) return null;
        if (!locale.TryGet($"MethodScope_{type}", out var scope) || string.IsNullOrWhiteSpace(scope))
            return displayName;

        var alias = locale.CurrentLanguage == "ja" ? method.Japanese : method.English;
        return displayName.Equals(alias, StringComparison.OrdinalIgnoreCase)
            ? $"{displayName} ({scope})"
            : $"{displayName} — {alias} ({scope})";
    }
}
