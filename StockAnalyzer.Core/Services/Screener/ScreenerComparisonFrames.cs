using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;

namespace StockAnalyzer.Core.Services.Screener;

/// <summary>Only matched scalar values survive the scan. No target histories or cached indicators escape.</summary>
public sealed record ScreenerComparisonFrameResult(
    ScreenerSideFramesResult Report,
    IReadOnlyDictionary<string, IReadOnlyDictionary<ScreenerIndicatorSideConfig, decimal?>> Values);

public sealed class MissingScreenerComparisonsException(IReadOnlyList<string> symbols)
    : InvalidOperationException($"Missing comparison data: {string.Join(", ", symbols)}")
{
    public IReadOnlyList<string> Symbols { get; } = symbols;
}

/// <summary>One read-only set of comparison histories per GUI scan, independent of target reporting.</summary>
internal sealed class ScreenerComparisonFrames
{
    private readonly Dictionary<TimeFrame, ScreenerSecondaryCandles> _frames;

    private ScreenerComparisonFrames(Dictionary<TimeFrame, ScreenerSecondaryCandles> frames)
        => _frames = frames;

    public static async Task<ScreenerComparisonFrames> LoadAsync(
        IDataService source, ScreenerBarSelection selection, IReadOnlyList<ScreenerIndicatorSideConfig> sides,
        ScreenerComparisonRequirement requirement, int gap, CancellationToken ct)
    {
        var loader = new ScreenerBarsDataService(source, selection);
        var namedSides = sides.Where(s => ScreenerIndicatorEligibility.IsTwoTickerType(s.IndicatorType))
            .Select(s => (Symbol: ScreenerComparisonSymbols.Of(s), s.TimeFrame))
            .Where(s => s.Symbol != null).ToArray();
        var maps = new Dictionary<TimeFrame, Dictionary<string, IReadOnlyList<CoreCandleData?>>>
        {
            [TimeFrame.D1] = new(StringComparer.OrdinalIgnoreCase)
        };
        var missing = new List<string>();
        foreach (string symbol in requirement.Symbols)
        {
            ct.ThrowIfCancellationRequested();
            // Always inspect stored daily history, even when all selected period bars are incomplete.
            var frames = namedSides.Where(s => SymbolHelper.IsSameSymbol(symbol, s.Symbol!))
                .Select(s => s.TimeFrame).Append(TimeFrame.D1).Distinct().ToArray();
            var bars = await loader.LoadBarSetAsync(symbol, frames, 0).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (bars.Get(TimeFrame.D1).Count == 0)
            {
                missing.Add(symbol);
                continue;
            }

            foreach (TimeFrame frame in frames)
            {
                if (!maps.TryGetValue(frame, out var map))
                    maps[frame] = map = new(StringComparer.OrdinalIgnoreCase);
                IReadOnlyList<CoreCandleData?> values = bars.GetCore(frame).Select(c => (CoreCandleData?)c).ToImmutableArray();
                foreach (string spelling in requirement.Spellings)
                {
                    if (SymbolHelper.IsSameSymbol(symbol, spelling))
                        map[spelling] = values;
                }
            }
        }

        if (missing.Count != 0) throw new MissingScreenerComparisonsException(missing);
        return new ScreenerComparisonFrames(maps.ToDictionary(pair => pair.Key, pair => new ScreenerSecondaryCandles(pair.Value, gap)));
    }

    /// <summary>One evaluation worker owns this projection for one target, including short-circuited display sides.</summary>
    internal sealed class Target(ScreenerComparisonFrames owner) : IScreenerSecondaryCandles
    {
        private readonly Dictionary<ScreenerIndicatorSideConfig, decimal?> _values = new(ReferenceEqualityComparer.Instance);
        private Dictionary<ScreenerIndicatorSideConfig, IReadOnlyList<CoreCandleData>>? _dailyInputs;
        public IReadOnlyDictionary<ScreenerIndicatorSideConfig, decimal?> Values => _values;
        public int MaxGapBars => owner._frames[TimeFrame.D1].MaxGapBars;
        public IReadOnlyList<CoreCandleData?>? Get(string comparisonSymbol) => Get(comparisonSymbol, TimeFrame.D1);
        public IReadOnlyList<CoreCandleData?>? Get(string comparisonSymbol, TimeFrame frame)
            => owner._frames[frame].Get(comparisonSymbol);

        public decimal? Read(ScreenerIndicatorSideConfig side, IScreenerBarSet bars, TickerMetadata metadata,
            string? symbol, IScreenerEvaluationContext? context)
        {
            if (side.CategoryType == ScreenerItemCategoryType.Indicator && IndicatorTimeframePolicy.RequiresCanonicalDaily(side.IndicatorType))
            {
                if (ScreenerSideFrames.FrameOf(side) != TimeFrame.D1 || bars.GetCore(TimeFrame.D1) is not CanonicalDailyIndicatorInput<CoreCandleData> proof)
                    return null;
                _dailyInputs ??= new(ReferenceEqualityComparer.Instance);
                if (!_dailyInputs.TryGetValue(side, out var prior) || !ReferenceEquals(prior, proof))
                {
                    _dailyInputs[side] = proof;
                    _values.Remove(side);
                }
            }
            if (!_values.TryGetValue(side, out decimal? value))
            {
                value = ScreenerValueExtractor.Default.ExtractValueNullableOnSideFrame(
                    side, bars.GetCore(ScreenerSideFrames.FrameOf(side)), metadata, this, symbol, context);
                _values.Add(side, value);
            }
            return value;
        }
    }
}
