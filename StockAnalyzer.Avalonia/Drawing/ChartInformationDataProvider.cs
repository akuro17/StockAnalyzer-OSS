using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.Core.Utilities;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Extracts market data, specialized chart metrics, indicator series, and drawing tool metrics
/// at a specific timestamp or coordinate, conforming to DataWindow formatting standards (DisplayFormat SSoT).
/// Functions as a pure, side-effect-free provider adhering to shared function protection rules.
/// </summary>
public static class ChartInformationDataProvider
{
    private static readonly Func<string, string> LocalizeFromManager = key => LocalizationManager.Instance[key];

    /// <summary>
    /// Preserved 7-argument overload for existing callers and isolated unit tests.
    /// </summary>
    public static ChartInformationSnapshot Extract(
        IReadOnlyList<CoreCandleData>? candles,
        IEnumerable<CoreIndicatorSettings>? indicators,
        IReadOnlyDictionary<string, IIndicatorResult>? indicatorResults,
        ChartObjectManager? objectManager,
        DateTime targetTime,
        decimal? targetPrice = null,
        ThemeColors? theme = null)
    {
        return ExtractCore(
            candles: candles,
            indicators: indicators,
            indicatorResults: indicatorResults,
            objectManager: objectManager,
            targetTime: targetTime,
            targetPrice: targetPrice,
            theme: theme,
            symbol: null,
            viewModel: null);
    }

    /// <summary>
    /// Extracts a full Data-tab parity ChartInformationSnapshot from a ChartViewModel instance.
    /// </summary>
    public static ChartInformationSnapshot Extract(ChartViewModel viewModel, DateTime targetTime, decimal? targetPrice = null)
    {
        if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));

        return ExtractCore(
            candles: viewModel.Candles,
            indicators: viewModel.Indicators,
            indicatorResults: viewModel.IndicatorResults,
            objectManager: viewModel.ObjectManager,
            targetTime: targetTime,
            targetPrice: targetPrice,
            theme: viewModel.ThemeManager?.CurrentTheme,
            symbol: string.IsNullOrWhiteSpace(viewModel.Symbol) ? "-" : viewModel.Symbol,
            viewModel: viewModel);
    }

    private static ChartInformationSnapshot ExtractCore(
        IReadOnlyList<CoreCandleData>? candles,
        IEnumerable<CoreIndicatorSettings>? indicators,
        IReadOnlyDictionary<string, IIndicatorResult>? indicatorResults,
        ChartObjectManager? objectManager,
        DateTime targetTime,
        decimal? targetPrice,
        ThemeColors? theme,
        string? symbol,
        ChartViewModel? viewModel)
    {
        var effectiveTheme = theme ?? ThemeColors.Dark;
        int globalIndex = FindNearestCandleIndex(candles, targetTime);

        ChartType chartType = viewModel?.ChartType ?? ChartType.Candlestick;
        ChartDataSnapshot? snapshot = viewModel?.CurrentSnapshot;

        // Specialized chart handling
        if (viewModel != null && chartType == ChartType.RelativePerformance)
        {
            var relIndicators = ExtractRelativePerformanceItems(viewModel, globalIndex, effectiveTheme);
            string dateText = (candles != null && globalIndex >= 0 && globalIndex < candles.Count)
                ? DisplayFormat.Timestamp(candles[globalIndex].Timestamp)
                : DisplayFormat.Timestamp(targetTime);
            var relCandle = new CandleInformation(
                DateText: dateText,
                OpenText: string.Empty,
                HighText: string.Empty,
                LowText: string.Empty,
                CloseText: string.Empty,
                VolumeText: string.Empty,
                YesterdayChangeText: string.Empty,
                YesterdayChangeRatioText: string.Empty,
                YesterdayChangeColor: effectiveTheme.SemanticNeutral);
            var relSpec = new SpecializedChartInformation(
                IsOpenVisible: false,
                IsHighVisible: false,
                IsLowVisible: false,
                IsCloseVisible: false,
                IsVolumeVisible: false);
            var relDrawings = ExtractDrawings(objectManager, (candles != null && globalIndex >= 0) ? candles[globalIndex].Timestamp : targetTime, targetPrice);
            return new ChartInformationSnapshot(
                Timestamp: (candles != null && globalIndex >= 0) ? candles[globalIndex].Timestamp : targetTime,
                Candle: relCandle,
                Indicators: relIndicators,
                Drawings: relDrawings,
                Symbol: symbol,
                Specialized: relSpec,
                ActiveChartType: chartType);
        }

        if (viewModel != null && chartType == ChartType.ReverseWatch)
        {
            var rwData = viewModel.CurrentReverseWatchData;
            var rwPoint = FindReverseWatchPoint(rwData?.Points, targetTime, targetPrice) ?? viewModel.LatestReverseWatchPoint;
            CandleInformation? rwCandle = null;
            SpecializedChartInformation rwSpec;
            if (rwPoint != null)
            {
                rwCandle = new CandleInformation(
                    DateText: DisplayFormat.Date(rwPoint.Date),
                    OpenText: string.Empty,
                    HighText: string.Empty,
                    LowText: string.Empty,
                    CloseText: string.Empty,
                    VolumeText: string.Empty,
                    YesterdayChangeText: string.Empty,
                    YesterdayChangeRatioText: string.Empty,
                    YesterdayChangeColor: effectiveTheme.SemanticNeutral);
                rwSpec = new SpecializedChartInformation(
                    IsOpenVisible: false,
                    IsHighVisible: false,
                    IsLowVisible: false,
                    IsCloseVisible: false,
                    IsVolumeVisible: false,
                    ReverseWatchValueText: DisplayFormat.Price(rwPoint.PriceAverage),
                    ReverseWatchVolumeText: DisplayFormat.Volume(rwPoint.VolumeAverage));
            }
            else
            {
                rwSpec = new SpecializedChartInformation(
                    IsOpenVisible: false,
                    IsHighVisible: false,
                    IsLowVisible: false,
                    IsCloseVisible: false,
                    IsVolumeVisible: false);
            }

            var rwDrawings = ExtractDrawings(objectManager, rwPoint?.Date ?? targetTime, targetPrice);
            return new ChartInformationSnapshot(
                Timestamp: rwPoint?.Date ?? targetTime,
                Candle: rwCandle,
                Indicators: Array.Empty<IndicatorInformationItem>(),
                Drawings: rwDrawings,
                Symbol: symbol,
                Specialized: rwSpec,
                ActiveChartType: chartType);
        }

        // Standard or index-based (Kagi/Renko/P&F/TLB) candle & specialized extraction
        bool hasDrawnSeries = viewModel != null
            && snapshot != null
            && chartType.IsIndexBased()
            && snapshot.ChartType == chartType
            && snapshot.AllCandles is { Count: > 0 };

        CoreCandleData? candle = null;
        decimal? previousClose = null;
        decimal? changeClose = null;
        int drawnIndex = -1;

        if (hasDrawnSeries)
        {
            var drawnSeries = snapshot!.AllCandles!;
            drawnIndex = FindNearestDrawnIndex(drawnSeries, snapshot.ElementDates, targetTime);
            candle = drawnSeries[drawnIndex];

            if (chartType == ChartType.Kagi)
            {
                var (colStart, colEnd) = KagiColumns.ColumnBounds(drawnSeries, drawnIndex);
                previousClose = drawnSeries[colStart].Open;
                changeClose = drawnSeries[colEnd].Close;
            }
            else if (drawnIndex > 0)
            {
                previousClose = drawnSeries[drawnIndex - 1].Close;
            }
        }
        else if (candles != null && globalIndex >= 0 && globalIndex < candles.Count)
        {
            candle = candles[globalIndex];
            if (globalIndex > 0)
            {
                previousClose = candles[globalIndex - 1].Close;
            }
        }

        CandleInformation? candleInfo = null;
        if (candle != null)
        {
            string dateText = DisplayFormat.Timestamp(candle.Timestamp);
            string openText = DisplayFormat.Price(candle.Open);
            string highText = DisplayFormat.Price(candle.High);
            string lowText = DisplayFormat.Price(candle.Low);
            string closeText = DisplayFormat.Price(candle.Close);
            string volumeText = DisplayFormat.Volume(candle.Volume);

            string changeText = string.Empty;
            string changeRatioText = string.Empty;
            IndicatorColor changeColor = effectiveTheme.SemanticNeutral;

            if (previousClose.HasValue)
            {
                var change = PriceChange.FromCloses(changeClose ?? candle.Close, previousClose.Value);
                var diff = change.Amount;
                var ratio = change.Percent;
                changeText = DisplayFormat.ChangeAmount(diff);
                changeRatioText = DisplayFormat.ChangeRatio(ratio);
                changeColor = diff > 0
                    ? effectiveTheme.SemanticPlus
                    : (diff < 0 ? effectiveTheme.SemanticMinus : effectiveTheme.SemanticNeutral);
            }

            candleInfo = new CandleInformation(
                DateText: dateText,
                OpenText: openText,
                HighText: highText,
                LowText: lowText,
                CloseText: closeText,
                VolumeText: volumeText,
                YesterdayChangeText: changeText,
                YesterdayChangeRatioText: changeRatioText,
                YesterdayChangeColor: changeColor);
        }

        SpecializedChartInformation? specialized = viewModel != null
            ? ExtractSpecializedInfo(viewModel, snapshot, chartType, hasDrawnSeries ? drawnIndex : globalIndex, candle)
            : null;

        var indicatorItems = ExtractIndicators(viewModel, snapshot, candles, indicators, indicatorResults, globalIndex, drawnIndex, hasDrawnSeries);
        var drawingItems = ExtractDrawings(objectManager, candle?.Timestamp ?? targetTime, candle?.Close ?? targetPrice);

        return new ChartInformationSnapshot(
            Timestamp: candle?.Timestamp ?? targetTime,
            Candle: candleInfo,
            Indicators: indicatorItems,
            Drawings: drawingItems,
            Symbol: symbol,
            Specialized: specialized,
            ActiveChartType: viewModel?.ChartType);
    }

    private static int FindNearestCandleIndex(IReadOnlyList<CoreCandleData>? candles, DateTime targetTime)
    {
        if (candles == null || candles.Count == 0) return -1;

        int low = 0;
        int high = candles.Count - 1;
        while (low <= high)
        {
            int mid = low + (high - low) / 2;
            if (candles[mid].Timestamp == targetTime) return mid;
            if (candles[mid].Timestamp < targetTime) low = mid + 1;
            else high = mid - 1;
        }

        if (low >= candles.Count) return candles.Count - 1;
        if (high < 0) return 0;

        long d1 = Math.Abs((candles[high].Timestamp - targetTime).Ticks);
        long d2 = Math.Abs((candles[low].Timestamp - targetTime).Ticks);
        return d1 <= d2 ? high : low;
    }

    private static int FindNearestDrawnIndex(
        IReadOnlyList<CoreCandleData> series,
        IReadOnlyList<ElementDates>? dates,
        DateTime targetTime)
    {
        if (series.Count == 0) return -1;
        if (dates != null && dates.Count == series.Count)
        {
            for (int i = 0; i < dates.Count; i++)
            {
                if (targetTime >= dates[i].Start && targetTime <= dates[i].End) return i;
            }
        }
        return FindNearestCandleIndex(series, targetTime);
    }

    private static Core.Models.Analysis.ReverseWatchCurvePoint? FindReverseWatchPoint(
        IReadOnlyList<Core.Models.Analysis.ReverseWatchCurvePoint>? points,
        DateTime targetTime,
        decimal? targetPrice)
    {
        if (points == null || points.Count == 0) return null;
        Core.Models.Analysis.ReverseWatchCurvePoint? best = null;
        long bestDiff = long.MaxValue;
        for (int i = 0; i < points.Count; i++)
        {
            long diff = Math.Abs((points[i].Date - targetTime).Ticks);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = points[i];
            }
        }
        return best;
    }

    private static SpecializedChartInformation ExtractSpecializedInfo(
        ChartViewModel viewModel,
        ChartDataSnapshot? snapshot,
        ChartType chartType,
        int index,
        CoreCandleData? candle)
    {
        bool isHighVisible = true;
        bool isLowVisible = true;
        bool isVolumeVisible = true;

        string tlbCount = string.Empty;
        string kagiMove = string.Empty;
        string reversalPrice = string.Empty;
        string renkoCount = string.Empty;
        string updatePrice = string.Empty;
        string pnfBoxCount = string.Empty;
        string trendReversalDate = string.Empty;
        string trendUpdateDate = string.Empty;
        string trendDays = string.Empty;

        if (snapshot != null && chartType.IsIndexBased() && snapshot.ChartType == chartType && snapshot.AllCandles is { Count: > 0 } drawn)
        {
            var span = TrendDates.Describe(drawn, snapshot.ElementDates, index, chartType);
            if (span.ReversalDate is { } revDate) trendReversalDate = DisplayFormat.Date(revDate);
            if (span.UpdateDate is { } updDate) trendUpdateDate = DisplayFormat.Date(updDate);
            if (span.Days is { } days) trendDays = DisplayFormat.Days(days);
        }

        if (chartType == ChartType.Kagi && viewModel.ConvertedKagiCandles != null)
        {
            var kagi = viewModel.ConvertedKagiCandles;
            int kIdx = Math.Clamp(index, 0, Math.Max(0, kagi.Count - 1));
            if (kIdx >= 0 && kIdx < kagi.Count)
            {
                var (colStart, colEnd) = KagiColumns.ColumnBounds(kagi, kIdx);
                kagiMove = DisplayFormat.Price(Math.Abs(kagi[colEnd].Close - kagi[colStart].Open));
                if (viewModel.KagiDataAdapter != null &&
                    KagiLevels.TryGetReversalPrice(kagi, kIdx, viewModel.EffectiveKagiReversalAmount, out var rev))
                {
                    reversalPrice = DisplayFormat.Price(rev);
                }
            }
            isHighVisible = false;
            isLowVisible = false;
            isVolumeVisible = false;
        }
        else if (chartType == ChartType.Renko && viewModel.RenkoDataAdapter != null)
        {
            var adapter = viewModel.RenkoDataAdapter;
            int rIdx = Math.Clamp(index, 0, Math.Max(0, adapter.Count - 1));
            if (rIdx >= 0 && rIdx < adapter.Count)
            {
                var closes = adapter.Closes.Span;
                var opens = adapter.Opens.Span;
                bool isUp = closes[rIdx] >= opens[rIdx];
                int seqStart = rIdx;
                while (seqStart > 0 && (closes[seqStart - 1] >= opens[seqStart - 1]) == isUp) seqStart--;
                renkoCount = DisplayFormat.Count(rIdx - seqStart + 1);

                decimal brickHigh = Math.Max(opens[rIdx], closes[rIdx]);
                decimal brickLow = Math.Min(opens[rIdx], closes[rIdx]);
                if (RenkoLevels.TryDescribe(isUp, brickHigh, brickLow, viewModel.EffectiveRenkoBrickSize, viewModel.RenkoReversal, out var revP, out var nextP))
                {
                    reversalPrice = DisplayFormat.Price(revP);
                    updatePrice = DisplayFormat.Price(nextP);
                }
            }
            isHighVisible = false;
            isLowVisible = false;
            isVolumeVisible = false;
        }
        else if (chartType == ChartType.PointAndFigure && viewModel.PnfDataAdapter != null)
        {
            var adapter = viewModel.PnfDataAdapter;
            int pIdx = Math.Clamp(index, 0, Math.Max(0, adapter.Count - 1));
            if (pIdx >= 0 && pIdx < adapter.Count)
            {
                var highs = adapter.Highs.Span;
                var lows = adapter.Lows.Span;
                var boxSize = viewModel.EffectivePnfBoxSize;
                if (boxSize > 0)
                {
                    int boxCount = Math.Max(1, (int)Math.Round((highs[pIdx] - lows[pIdx]) / boxSize) + 1);
                    pnfBoxCount = DisplayFormat.Count(boxCount);
                }
                if (PointAndFigureLevels.TryDescribe(adapter.Opens.Span, highs, lows, adapter.Closes.Span, pIdx, boxSize, viewModel.PnfReversal, out var revP, out var updP))
                {
                    reversalPrice = DisplayFormat.Price(revP);
                    updatePrice = DisplayFormat.Price(updP);
                }
            }
            isVolumeVisible = false;
        }
        else if (chartType == ChartType.ThreeLineBreak && viewModel.Candles is { Count: > 0 } rawCandles)
        {
            var blocks = ThreeLineBreakConverter.Convert(rawCandles, viewModel.ThreeLineBreakLineCount, Core.ChartConstants.ThreeLineBreakTrendThreshold, viewModel.ThreeLineBreakMinMove);
            if (blocks.Length > 0)
            {
                int targetBlock = blocks.Length - 1;
                if (candle != null)
                {
                    for (int i = 0; i < blocks.Length; i++)
                    {
                        if (blocks[i].EndDate == candle.Timestamp)
                        {
                            targetBlock = i;
                            break;
                        }
                    }
                }
                bool isUp = blocks[targetBlock].IsUp;
                int count = 1;
                for (int i = targetBlock - 1; i >= 0; i--)
                {
                    if (blocks[i].IsUp == isUp) count++;
                    else break;
                }
                tlbCount = DisplayFormat.Count(count);
                if (ThreeLineBreakLevels.TryDescribe(blocks, targetBlock, viewModel.ThreeLineBreakLineCount, out var revP, out _))
                {
                    reversalPrice = DisplayFormat.Price(revP);
                }
            }
            isHighVisible = false;
            isLowVisible = false;
            isVolumeVisible = false;
        }

        return new SpecializedChartInformation(
            IsOpenVisible: true,
            IsHighVisible: isHighVisible,
            IsLowVisible: isLowVisible,
            IsCloseVisible: true,
            IsVolumeVisible: isVolumeVisible,
            ThreeLineBreakCountText: tlbCount,
            KagiMoveText: kagiMove,
            ReversalPriceText: reversalPrice,
            RenkoCountText: renkoCount,
            UpdatePriceText: updatePrice,
            PointAndFigureBoxCountText: pnfBoxCount,
            TrendReversalDateText: trendReversalDate,
            TrendUpdateDateText: trendUpdateDate,
            TrendDaysText: trendDays);
    }

    private static List<IndicatorInformationItem> ExtractRelativePerformanceItems(
        ChartViewModel viewModel,
        int globalIndex,
        ThemeColors theme)
    {
        var list = new List<IndicatorInformationItem>();
        var snapshot = viewModel.CurrentSnapshot;
        if (snapshot?.ComparisonSeries == null) return list;

        int localIndex = globalIndex - viewModel.VisibleStartIndex;
        bool isDark = theme.IsDark;
        var mode = viewModel.ComparisonMode;

        foreach (var kvp in snapshot.ComparisonSeries)
        {
            string sym = kvp.Key;
            var values = kvp.Value;
            if (localIndex < 0 || localIndex >= values.Length) continue;

            decimal? val = values[localIndex];
            string valStr = val.HasValue ? DisplayFormat.ComparisonValue(mode, val.Value) : "N/A";
            int colorIndex = viewModel.SeriesColorIndex.GetOrAdd(sym);
            var color = ChartColorPalette.Get(colorIndex % ChartColorPalette.PaletteSize, isDark);

            string displayName = sym;
            if (sym == viewModel.ComparisonData?.PrimarySymbol && (mode == ComparisonMode.Ratio || mode == ComparisonMode.Spread))
            {
                displayName += ChartConstants.BaseLabelSuffix;
                color = color.WithAlpha(ChartConstants.BaseAlpha);
            }

            list.Add(new IndicatorInformationItem(displayName, valStr, color));
        }

        AssignUniqueIndicatorKeys(list);
        return list;
    }

    private static void AssignUniqueIndicatorKeys(List<IndicatorInformationItem> items)
    {
        if (items.Count <= 1) return;
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++)
        {
            string baseKey = items[i].Name;
            seen.TryGetValue(baseKey, out int count);
            count++;
            seen[baseKey] = count;
            if (count > 1)
            {
                items[i] = items[i] with { ItemKey = $"{baseKey} (#{count})" };
            }
        }
    }

    private static List<IndicatorInformationItem> ExtractIndicators(
        ChartViewModel? viewModel,
        ChartDataSnapshot? snapshot,
        IReadOnlyList<CoreCandleData>? candles,
        IEnumerable<CoreIndicatorSettings>? indicators,
        IReadOnlyDictionary<string, IIndicatorResult>? indicatorResults,
        int globalIndex,
        int drawnIndex,
        bool hasDrawnSeries)
    {
        var indicatorItems = new List<IndicatorInformationItem>();
        if (indicators == null || globalIndex < 0) return indicatorItems;

        bool useSnapshotResults = hasDrawnSeries && snapshot?.IndicatorResults != null;

        foreach (var indicator in indicators)
        {
            if (!indicator.IsEnabled) continue;

            string indicatorName = indicator.ShortDisplayName;
            if (string.IsNullOrEmpty(indicatorName)) indicatorName = indicator.DisplayName;
            if (string.IsNullOrEmpty(indicatorName)) indicatorName = indicator.TypeEnum?.ToString() ?? "Indicator";

            if (indicatorResults == null || !indicatorResults.TryGetValue(indicator.Id, out var result) || result == null)
            {
                continue;
            }

            int lookupIndex = globalIndex;
            if (useSnapshotResults && indicator.TypeEnum is IndicatorType.Highest or IndicatorType.Lowest or IndicatorType.Donchian)
            {
                if (snapshot!.IndicatorResults!.TryGetValue(indicator.Id, out var projected) && SlicedIndicatorResult.Projects(projected, result))
                {
                    result = projected is SlicedIndicatorResult slice ? slice.Unsliced : projected;
                    lookupIndex = drawnIndex >= 0 ? drawnIndex : result.Count - 1;
                }
                else
                {
                    continue;
                }
            }

            var seriesNames = result.SeriesNamesList;
            if (seriesNames == null || seriesNames.Count == 0)
            {
                if (!SeriesRenderStyleCatalog.IsSeriesVisible(indicator, IndicatorResult.MainSeriesName))
                {
                    continue;
                }

                var main = result.MainValues;
                decimal? val = (main != null && lookupIndex >= 0 && lookupIndex < main.Count) ? main[lookupIndex] : null;
                string valStr = val.HasValue ? DisplayFormat.Price(val.Value) : "N/A";
                indicatorItems.Add(new IndicatorInformationItem(indicatorName, valStr, indicator.Color));
                AddExtremeItems(indicatorItems, indicator, result, lookupIndex, indicatorName);
                AddEffectivePeriodItem(indicatorItems, indicator, result, indicatorName, lookupIndex);
                continue;
            }

            var validSeries = new List<string>();
            bool anyHiddenByVisibility = false;
            foreach (var n in seriesNames)
            {
                if (IndicatorSeriesNames.IsDirectionalSignalSeries(n))
                    continue;

                if (IndicatorChartSuppression.IsDataWindowSuppressed(indicator.TypeEnum, n))
                    continue;

                bool isMainExplicitlyMapped = SeriesRenderStyleCatalog.FindSeriesConfig(indicator, IndicatorResult.MainSeriesName) != null;
                if (n == "Main" && !isMainExplicitlyMapped && HasOtherChartableSeriesName(indicator.TypeEnum, seriesNames))
                    continue;

                if (!SeriesRenderStyleCatalog.IsSeriesVisible(indicator, n))
                {
                    anyHiddenByVisibility = true;
                    continue;
                }

                validSeries.Add(n);
            }

            if (validSeries.Count == 0)
            {
                if (anyHiddenByVisibility || !SeriesRenderStyleCatalog.IsSeriesVisible(indicator, IndicatorResult.MainSeriesName))
                {
                    continue;
                }

                var main = result.MainValues;
                decimal? val = (main != null && lookupIndex >= 0 && lookupIndex < main.Count) ? main[lookupIndex] : null;
                string valStr = val.HasValue ? DisplayFormat.Price(val.Value) : "N/A";
                indicatorItems.Add(new IndicatorInformationItem(indicatorName, valStr, indicator.Color));
            }
            else if (validSeries.Count == 1)
            {
                var singleSeriesName = validSeries[0];
                var series = result.GetSeries(singleSeriesName);
                decimal? val = (series != null && lookupIndex >= 0 && lookupIndex < series.Count) ? series[lookupIndex] : null;
                string valStr = val.HasValue ? DisplayFormat.Price(val.Value) : "N/A";
                var singleColor = SeriesRenderStyleCatalog.FindSeriesConfig(indicator, singleSeriesName)?.Color ?? indicator.Color;
                indicatorItems.Add(new IndicatorInformationItem(indicatorName, valStr, singleColor));
            }
            else
            {
                foreach (var seriesName in validSeries)
                {
                    var series = result.GetSeries(seriesName);
                    decimal? val = (series != null && lookupIndex >= 0 && lookupIndex < series.Count) ? series[lookupIndex] : null;
                    string valStr = val.HasValue ? DisplayFormat.Price(val.Value) : "N/A";

                    var childColor = indicator.Color;
                    string label = seriesName;
                    var colorConfig = SeriesRenderStyleCatalog.FindSeriesConfig(indicator, seriesName);
                    if (colorConfig != null)
                    {
                        childColor = colorConfig.Color;
                        if (!string.IsNullOrEmpty(colorConfig.DisplayName)) label = colorConfig.DisplayName;
                    }
                    else if (result.SeriesLabels.TryGetValue(seriesName, out var cachedLabel))
                    {
                        label = cachedLabel;
                    }

                    indicatorItems.Add(new IndicatorInformationItem($"{indicatorName} ({label})", valStr, childColor));
                }
            }

            AddExtremeItems(indicatorItems, indicator, result, lookupIndex, indicatorName);
            AddEffectivePeriodItem(indicatorItems, indicator, result, indicatorName, lookupIndex);
        }

        AssignUniqueIndicatorKeys(indicatorItems);
        return indicatorItems;
    }

    private static List<DrawingInformationItem> ExtractDrawings(
        ChartObjectManager? objectManager,
        DateTime evalTime,
        decimal? evalPrice)
    {
        var drawingItems = new List<DrawingInformationItem>();
        if (objectManager == null || objectManager.Objects.Count == 0) return drawingItems;

        var seenKeys = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var obj in objectManager.Objects)
        {
            if (!obj.IsVisible) continue;
            if (PinnedDrawingProjection.Resolve(obj) is not IDrawingCalculatedValuesProvider provider) continue;

            var values = provider.GetCalculatedValues(evalTime, evalPrice);
            if (values == null || values.Count == 0) continue;

            string displayName = DrawingObjectDisplayNameHelper.GetDisplayName(obj);
            foreach (var val in values)
            {
                string fullLabel = $"{displayName} - {val.Label}";
                seenKeys.TryGetValue(fullLabel, out int count);
                count++;
                seenKeys[fullLabel] = count;
                string? itemKey = count > 1 ? $"{fullLabel} (#{count})" : null;
                string shown = DistributionRangeObject.DisplayMetricLabel(provider, in val, LocalizeFromManager);
                string displayedFull = shown == val.Label ? fullLabel : $"{displayName} - {shown}";
                drawingItems.Add(new DrawingInformationItem(displayName, shown, val.FormattedText, val.Color, displayedFull,
                    displayedFull == fullLabel ? itemKey : itemKey ?? fullLabel));
            }
        }

        return drawingItems;
    }

    private static void AddExtremeItems(
        List<IndicatorInformationItem> items,
        CoreIndicatorSettings indicator,
        IIndicatorResult result,
        int index,
        string indicatorName)
    {
        if (indicator.TypeEnum is not (IndicatorType.Highest or IndicatorType.Lowest or IndicatorType.Donchian)) return;
        if (result is not IExtremeDisplayEvidence evidence) return;

        void AddRow(string key, string valText)
        {
            items.Add(new IndicatorInformationItem($"{indicatorName} {LocalizeFromManager(key)}", valText, indicator.Color));
        }

        void AddSide(bool upper, string dateKey, string elapsedKey, bool includeDeviation)
        {
            ExtremeObservation? obs = evidence.ReadExtreme(index, upper);
            AddRow(dateKey, obs?.Timestamp is { } stamp ? DisplayFormat.Timestamp(stamp) : "N/A");
            AddRow(elapsedKey, obs is { } b ? string.Concat(DisplayFormat.Count(b.ElapsedBars), " ", LocalizeFromManager(EffectivePeriodText.BarsUnitKey)) : "N/A");
            if (includeDeviation)
            {
                AddRow("DataWindow_Extreme_CloseDeviation", obs?.CloseDeviationPercent is decimal pct ? DisplayFormat.ChangeRatio(pct) : "N/A");
            }
        }

        if (indicator.TypeEnum == IndicatorType.Donchian)
        {
            AddSide(true, "DataWindow_Extreme_UpperDate", "DataWindow_Extreme_UpperElapsed", includeDeviation: false);
            AddSide(false, "DataWindow_Extreme_LowerDate", "DataWindow_Extreme_LowerElapsed", includeDeviation: false);
        }
        else
        {
            AddSide(indicator.TypeEnum == IndicatorType.Highest, "DataWindow_Extreme_Date", "DataWindow_Extreme_Elapsed", includeDeviation: true);
        }
    }

    private static bool HasOtherChartableSeriesName(IndicatorType? indicatorType, IReadOnlyList<string> seriesNames)
    {
        for (int i = 0; i < seriesNames.Count; i++)
        {
            string other = seriesNames[i];
            if (other != "Main" &&
                !IndicatorChartSuppression.IsDataWindowSuppressed(indicatorType, other) &&
                !other.Contains("Signal") &&
                !other.Contains("Histogram") &&
                !other.Contains("Trend"))
            {
                return true;
            }
        }
        return false;
    }

    private static void AddEffectivePeriodItem(
        List<IndicatorInformationItem> items,
        CoreIndicatorSettings indicator,
        IIndicatorResult result,
        string indicatorName,
        int globalIndex)
    {
        var periods = EffectiveDynamicPeriodDisplay.Resolve(indicator.DynamicPeriodIndicatorId, result);
        if (periods == null) return;

        items.Add(new IndicatorInformationItem(
            $"{indicatorName} {EffectivePeriodText.Label(LocalizeFromManager)}",
            EffectivePeriodText.Format(periods, globalIndex, LocalizeFromManager),
            indicator.Color));
    }
}
