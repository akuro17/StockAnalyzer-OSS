using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Watchlist;

namespace StockAnalyzer.Avalonia.Services
{
    public class WatchlistFilterEngine
    {
        private const int MaxPropertyCacheSize = 100;
        private static readonly ConcurrentDictionary<string, PropertyInfo?> _propertyCache = new(StringComparer.OrdinalIgnoreCase);

        public static PropertyInfo? GetCachedPropertyInfo(string? propertyName)
        {
            if (string.IsNullOrEmpty(propertyName)) return null;

            if (_propertyCache.TryGetValue(propertyName, out var cachedProp))
            {
                return cachedProp;
            }

            var prop = typeof(WatchlistItemViewModel).GetProperty(propertyName);
            if (prop != null)
            {
                if (_propertyCache.Count >= MaxPropertyCacheSize)
                {
                    _propertyCache.Clear();
                }
                _propertyCache[propertyName] = prop;
            }

            return prop;
        }

        public static object? GetPropertyValue(IFilterableSymbol item, string? propertyName)
            => FilterRuleEvaluator.GetPropertyValue(item, propertyName);

        /// <summary>True when <paramref name="targetTag"/> is one of the comma- or semicolon-separated tokens of <paramref name="tags"/>; the single algorithm is <see cref="TagMatcher.Contains"/> (Core), shared with the Screener's text conditions.</summary>
        public static bool ContainsTag(string tags, string targetTag) => FilterRuleEvaluator.ContainsTag(tags, targetTag);

        public static bool TryGetDecimalValue(object value, out decimal result)
            => FilterRuleEvaluator.TryGetDecimalValue(value, out result);

        /// <summary>
        /// The row to evaluate when <paramref name="row"/> was not filled by the grid. If a rule reads a column that depends on daily bars,
        /// those columns come from the stored bars through <see cref="TickerRowCalculator"/> (as in <see cref="TickerFilterEvaluator"/>);
        /// every other column stays with <paramref name="row"/>. Without stored bars the row is returned unchanged.
        /// </summary>
        public static async Task<IFilterableSymbol> WithDailyBarsAsync(
            IFilterableSymbol row, TickerMetadata metadata, IMarketDataProvider provider, IReadOnlyList<FilterRule>? rules)
        {
            if (!TickerFilterEvaluator.NeedsCandles(rules)) return row;

            IReadOnlyList<CandleData>? bars;
            try
            {
                // Callers are on the UI thread and reading the stored bars can block.
                bars = await Task.Run(() => provider.GetTickersDataAsync(row.Symbol, TimeFrame.D1));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                bars = null;
            }

            return bars is { Count: > 0 } ? new BarColumnsRow(row, TickerRowCalculator.Compute(row.Symbol, metadata, bars)) : row;
        }

        private sealed class BarColumnsRow(IFilterableSymbol row, TickerRow bars) : IFilterableSymbol
        {
            public string Symbol => row.Symbol;

            public string? Tag => row.Tag;

            public object? GetPropertyValue(string propertyName) => TickerRow.RequiresCandles(propertyName)
                ? bars.GetPropertyValue(propertyName)
                : FilterRuleEvaluator.GetPropertyValue(row, propertyName);
        }

        public bool EvaluateSettings(IFilterableSymbol item, FilterSettings settings)
            => FilterRuleEvaluator.Evaluate(item, settings);

        public bool EvaluateRule(IFilterableSymbol item, FilterRule rule)
            => FilterRuleEvaluator.EvaluateRule(item, rule);
    }
}
