using System.Collections;

namespace StockAnalyzer.Core.Drawing;

/// <summary>A non-copying, inclusive slice for explicitly extended drawing calculations.</summary>
public sealed class StatisticalRangeWindow : IReadOnlyList<CoreCandleData>
{
    public const int MaximumBars = 2000;
    private readonly IReadOnlyList<CoreCandleData> _source;
    private readonly int _first;

    private StatisticalRangeWindow(IReadOnlyList<CoreCandleData> source, int first, int requested)
    {
        _source = source;
        RequestedBars = requested;
        Count = Math.Min(requested, MaximumBars);
        _first = first + requested - Count;
        EffectiveStartTime = Count == 0 ? null : source[_first].Timestamp;
        EffectiveEndTime = Count == 0 ? null : source[_first + Count - 1].Timestamp;
    }

    public static StatisticalRangeWindow Empty { get; } = new(Array.Empty<CoreCandleData>(), 0, 0);
    public int RequestedBars { get; }
    public int Count { get; }
    public bool IsTruncated => Count != RequestedBars;
    public DateTime? EffectiveStartTime { get; }
    public DateTime? EffectiveEndTime { get; }
    public CoreCandleData this[int index] => (uint)index < (uint)Count ? _source[_first + index] : throw new ArgumentOutOfRangeException(nameof(index));

    public static StatisticalRangeWindow Resolve(IReadOnlyList<CoreCandleData>? candles, DateTime a, DateTime b, DateTime? asOf = null)
    {
        if (candles is null || candles.Count == 0) return Empty;
        for (int i = 1; i < candles.Count; i++)
            if (candles[i].Timestamp < candles[i - 1].Timestamp)
                throw new ArgumentException("Extended drawing candles must be in ascending timestamp order.", nameof(candles));
        DateTime first = a <= b ? a : b, last = a <= b ? b : a;
        if (asOf.HasValue && asOf.Value < last) last = asOf.Value;
        return last >= first && DrawingRangeBars.TryFind(candles, first, last, out int i0, out int i1)
            ? new StatisticalRangeWindow(candles, i0, i1 - i0 + 1) : Empty;
    }

    public IEnumerator<CoreCandleData> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
