using StockAnalyzer.Core.Models.Indicators.Volatility;

namespace StockAnalyzer.Core.Models.Indicators;

// GUI-only provenance. Never a numeric series, persisted setting or CustomData payload.
internal readonly record struct ExtremeObservation(DateTime? Timestamp, int ElapsedBars, decimal? CloseDeviationPercent);

internal interface IExtremeDisplayEvidence
{
    ExtremeObservation? ReadExtreme(int index, bool upper);
}

internal interface ICaptureExtremeWinners
{
    ExtremeWinnerCapture? Capture { get; set; }
}

internal sealed class ExtremeWinnerCapture : IExtremeDisplayEvidence
{
    private int[]? _upper, _lower;
    // Capture only immutable display values. A chart's source list may be an ArraySegment over a
    // rented buffer which is cleared/overwritten as soon as the chart calculation returns.
    private DateTime?[]? _timestamps;
    private decimal?[]? _percent;
    private int _upperOffset, _lowerOffset;

    internal int[] Allocate(int count, bool upper)
        => upper ? _upper = new int[count] : _lower = new int[count];

    internal void Bind(IIndicatorResult result, IReadOnlyList<CoreCandleData> axis, bool priceLevel)
    {
        if (result is not IndicatorResult concrete || !result.IsSuccessful || (_upper is null && _lower is null)) return;
        bool channel = _upper != null && _lower != null;
        _timestamps = new DateTime?[axis.Count];
        for (int i = 0; i < axis.Count; i++) _timestamps[i] = axis[i]?.Timestamp;
        if (!channel && priceLevel) _percent = new decimal?[axis.Count];
        if (_upper != null) _upperOffset = Prepare(_upper, channel ? result.GetSeries(nameof(CoreDonchianChannelIndicator.UpperBand)) : result.MainValues);
        if (_lower != null) _lowerOffset = Prepare(_lower, channel ? result.GetSeries(nameof(CoreDonchianChannelIndicator.LowerBand)) : result.MainValues);
        concrete.ExtremeEvidence = this;

        int Prepare(int[] winners, IReadOnlyList<decimal?> values)
        {
            // The existing series adapter can pad a candle-only indicator's valid slice with leading nulls.
            int offset = values.Count - winners.Length;
            for (int k = 0; k < winners.Length; k++)
            {
                int i = k + offset;
                if (offset < 0 || (uint)i >= (uint)axis.Count || values[i] is not decimal extreme || (uint)winners[k] > (uint)k)
                { winners[k] = -1; continue; }
                if (_percent != null && extreme != 0m && axis[i] is { } candle)
                {
                    try { _percent[i] = (candle.Close - extreme) / extreme * 100m; }
                    catch (OverflowException) { /* Only the percentage is unrepresentable. */ }
                }
            }
            return offset;
        }
    }

    public ExtremeObservation? ReadExtreme(int index, bool upper)
    {
        int[]? winners = upper ? _upper : _lower;
        if (_timestamps is null || winners is null || (uint)index >= (uint)_timestamps.Length) return null;
        int offset = upper ? _upperOffset : _lowerOffset, local = index - offset;
        if (offset < 0 || (uint)local >= (uint)winners.Length || winners[local] < 0) return null;
        int origin = offset + winners[local];
        return new(_timestamps[origin], index - origin, _percent?[index]);
    }
}
