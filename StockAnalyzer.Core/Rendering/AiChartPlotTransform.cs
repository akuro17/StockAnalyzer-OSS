using StockAnalyzer.Utils;
using StockAnalyzer.Utilities;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Price and bar index to image pixels for one panel. It is the application's <see cref="CoordinateTransform"/> (which works in panel-local coordinates)
/// plus the offset of the panel inside the image, so a price never meets a pixel except through that transformation layer. Pixel values are doubles in
/// pixel-edge coordinates (the origin is the top left corner of the image; the pixel that holds the point (x, y) is (floor x, floor y)); prices stay decimal.
/// </summary>
public sealed class AiChartPlotTransform
{
    private readonly CoordinateTransform _transform = new();
    private readonly decimal _max;
    private readonly decimal _min;
    private readonly int _count;
    private readonly bool _isLogScale;
    private readonly bool _isInverted;

    public AiChartPlotTransform(int plotLeftPx, int plotTopPx, int plotWidthPx, int plotHeightPx, decimal min, decimal max, int barCount)
        : this(plotLeftPx, plotTopPx, plotWidthPx, plotHeightPx, min, max, barCount, explicitPriceScale: null)
    {
    }

    internal AiChartPlotTransform(int plotLeftPx, int plotTopPx, int plotWidthPx, int plotHeightPx,
        decimal min, decimal max, int barCount, PriceScaleType? explicitPriceScale)
    {
        if (plotWidthPx <= 0 || plotHeightPx <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(plotWidthPx), "The plot area must have a positive size.");
        }

        if (max <= min)
        {
            // The transformation layer answers the panel centre for such a range; the caller widens a flat range first (AiChartPriceRange).
            throw new ArgumentException("The value range must have a positive width.", nameof(max));
        }

        if (barCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(barCount), barCount, "At least one bar.");
        }

        PlotLeftPx = plotLeftPx;
        PlotTopPx = plotTopPx;
        PlotWidthPx = plotWidthPx;
        PlotHeightPx = plotHeightPx;
        _min = min;
        _max = max;
        _count = barCount;
        _isLogScale = explicitPriceScale == PriceScaleType.Log;
        _isInverted = explicitPriceScale == PriceScaleType.Inverted;
        if (_isInverted)
        {
            try
            {
                // The shared inverted coordinate math requires a decimal difference.
                _ = max - min;
            }
            catch (OverflowException ex)
            {
                throw new ArgumentException("The inverted price range is too wide for the coordinate transform.", nameof(max), ex);
            }
        }
    }

    public int PlotLeftPx { get; }

    public int PlotTopPx { get; }

    public int PlotWidthPx { get; }

    public int PlotHeightPx { get; }

    /// <summary>The horizontal room of one bar in pixels.</summary>
    public double BarSpacingPx => (double)PlotWidthPx / _count;

    /// <summary>The y of a value, in image pixels.</summary>
    public double YPx(decimal value)
    {
        try
        {
            return PlotTopPx + _transform.GetY(value, _max, _min, PlotHeightPx, _isLogScale, _isInverted);
        }
        catch (OverflowException) when (!_isLogScale && !_isInverted)
        {
            double dMin = (double)_min;
            double dMax = (double)_max;
            double dRange = dMax - dMin;
            if (!double.IsFinite(dRange) || dRange <= 0.0)
            {
                return PlotTopPx + (PlotHeightPx / 2.0);
            }

            return PlotTopPx + (PlotHeightPx * (1.0 - (((double)value - dMin) / dRange)));
        }
        catch (OverflowException) when (_isInverted)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "The price cannot be projected in the inverted coordinate domain.");
        }
    }

    /// <summary>True forward projection for a typed manual-log OHLC intersection, independent of the painted endpoints.</summary>
    internal double UnclampedLogYPx(decimal value)
        => PlotTopPx + LogScaleTransform.PriceToY_LogUnclamped(value, _min, _max, PlotHeightPx);

    /// <summary>The value at an image y; the inverse of <see cref="YPx"/>.</summary>
    public decimal ValueAt(double yPx)
    {
        try
        {
            return _transform.GetPrice(yPx - PlotTopPx, _max, _min, PlotHeightPx, _isLogScale, _isInverted);
        }
        catch (OverflowException) when (!_isLogScale && !_isInverted)
        {
            double dMin = (double)_min;
            double dMax = (double)_max;
            double dRange = dMax - dMin;
            double dVal = !double.IsFinite(dRange) || dRange <= 0.0
                ? (dMin / 2.0) + (dMax / 2.0)
                : dMin + ((1.0 - ((yPx - PlotTopPx) / PlotHeightPx)) * dRange);

            if (double.IsNaN(dVal))
            {
                return 0m;
            }

            try
            {
                return (decimal)dVal;
            }
            catch (OverflowException)
            {
                return dVal < 0.0 ? decimal.MinValue : decimal.MaxValue;
            }
        }
        catch (OverflowException) when (_isInverted)
        {
            throw new ArgumentOutOfRangeException(nameof(yPx), yPx, "The screen coordinate cannot be inverted into a decimal price.");
        }
    }

    /// <summary>The x of the centre of a bar, in image pixels.</summary>
    public double CenterXPx(int index) => PlotLeftPx + _transform.GetX(index, _count, PlotWidthPx);

    /// <summary>
    /// The x of a position given in bar units (0 is the first bar, 1.5 half way between the second and the third; outside the bars too), in image pixels: the line through the
    /// centres of the bars, the same formula as <see cref="CenterXPx(int)"/>.
    /// </summary>
    public double CenterXPx(double barPosition) => PlotLeftPx + (barPosition * BarSpacingPx) + (BarSpacingPx / 2);

    /// <summary>The width of a candle in the transformation layer (80% of the bar spacing); the renderer turns it into whole pixels.</summary>
    public double RawBodyWidthPx => _transform.GetCandleWidth(_count, PlotWidthPx);

    /// <summary>The reported precision of a pixel position: two decimals. The picture and the reported numbers use the same rounded value.</summary>
    public static double Snap(double pixel) => Math.Round(pixel, 2, MidpointRounding.AwayFromZero);

    /// <summary>The subpixel x coordinate of a bar centre without integer pixel-column snapping.</summary>
    public float SubpixelXPx(int index) => (float)CenterXPx(index);

    /// <summary>The subpixel y coordinate of a value without integer pixel-row snapping.</summary>
    public float SubpixelYPx(decimal value) => (float)YPx(value);

    /// <summary>The pixel row or column that holds a snapped coordinate.</summary>
    public static int PixelOf(double snapped) => (int)Math.Floor(snapped);
}

/// <summary>The value range of a price panel, with the space around the data that the application's price panel adds.</summary>
public static class AiChartPriceRange
{
    /// <summary>
    /// The high and low of the drawn candles and of the values of the drawn series, then padding on both sides as <c>PricePaddingPx</c> pixels of the panel
    /// (price per pixel = range / panel height, as the application's price panel does). A range of zero uses one price unit per panel height for that
    /// conversion, so the result always has a positive width, also for zero and negative values.
    /// The caller passes only values that are drawn and inside the drawn window (no warm-up values, no series left out of the image): rule R-3 of plan 15.
    /// </summary>
    public static (decimal Min, decimal Max) Compute(
        IReadOnlyList<CandleData> candles,
        IEnumerable<IReadOnlyList<decimal?>>? drawnSeries,
        int plotHeightPx,
        decimal? extraMin = null,
        decimal? extraMax = null)
    {
        if (candles.Count == 0)
        {
            throw new ArgumentException("At least one candle.", nameof(candles));
        }

        decimal min = decimal.MaxValue;
        decimal max = decimal.MinValue;
        foreach (CandleData candle in candles)
        {
            min = Math.Min(min, candle.Low);
            max = Math.Max(max, candle.High);
        }

        if (drawnSeries is not null)
        {
            foreach (IReadOnlyList<decimal?> series in drawnSeries)
            {
                foreach (decimal? value in series)
                {
                    if (value is { } v)
                    {
                        min = Math.Min(min, v);
                        max = Math.Max(max, v);
                    }
                }
            }
        }

        if (extraMin is { } eMin)
        {
            min = Math.Min(min, eMin);
        }

        if (extraMax is { } eMax)
        {
            max = Math.Max(max, eMax);
        }

        decimal halfSpan = SafeSubtract(max / 2m, min / 2m);
        if (max == min)
        {
            halfSpan = 0.5m;
        }

        decimal halfPricePerPixel = halfSpan / Math.Max(1, plotHeightPx);
        decimal pad = SafeMultiply(halfPricePerPixel, 2m * AiChartImageStyle.PricePaddingPx);
        return EnsureDoubleDistinctRange(SafeSubtract(min, pad), SafeAdd(max, pad), min, max);
    }

    /// <summary>
    /// The range of an oscillator panel, with the rule and numbers of the application's sub-panel range (<c>PanelValueRangeCalculator</c>): the indicator's fixed range when it has one;
    /// otherwise the smallest and largest drawn value (zero included when <paramref name="includeZeroBaseline"/>), widened by 5% of the range on both sides, or by 10% of the value
    /// (0.05 for zero) when all values are the same; 0 to 1 when there is no value (the application's range for a successful result without a value). The values are the drawn ones
    /// inside the drawn window only (rule R-3 of plan 15). A fixed range whose maximum is not above its minimum is ignored and the range comes from the values (owner decision E-2 = D2-A):
    /// the application would return it as it is, but the transformation layer needs a positive width, and no tool call can produce such a range (the registry defaults all have minimum
    /// below maximum and MCP sets none). Whatever the input, the result has a positive width.
    /// </summary>
    public static (decimal Min, decimal Max) ComputeOscillator(
        IEnumerable<IReadOnlyList<decimal?>> drawnSeries,
        decimal? fixedMin,
        decimal? fixedMax,
        bool includeZeroBaseline,
        IReadOnlyList<decimal?>? histogramValues = null)
    {
        if (fixedMin is { } fixedLow && fixedMax is { } fixedHigh && fixedHigh > fixedLow)
        {
            return (fixedLow, fixedHigh);
        }

        decimal min = decimal.MaxValue;
        decimal max = decimal.MinValue;
        bool hasValue = false;
        // A histogram counts like a drawn series; its bars start at zero, so zero stays inside the range as soon as there is a bar to draw.
        IEnumerable<IReadOnlyList<decimal?>> all = histogramValues is null ? drawnSeries : drawnSeries.Append(histogramValues);
        bool histogramHasValue = histogramValues is not null && histogramValues.Any(v => v is not null);
        foreach (IReadOnlyList<decimal?> series in all)
        {
            foreach (decimal? value in series)
            {
                if (value is { } v)
                {
                    min = Math.Min(min, v);
                    max = Math.Max(max, v);
                    hasValue = true;
                }
            }
        }

        if (!hasValue)
        {
            return (AiChartImageStyle.OscillatorEmptyMin, AiChartImageStyle.OscillatorEmptyMax);
        }

        if (includeZeroBaseline || histogramHasValue)
        {
            min = Math.Min(min, 0m);
            max = Math.Max(max, 0m);
        }

        decimal buffer = (max - min) * AiChartImageStyle.OscillatorBufferRatio;
        if (buffer == 0m)
        {
            buffer = Math.Abs(min) > 0m ? Math.Abs(min) * AiChartImageStyle.OscillatorFlatBufferRatio : AiChartImageStyle.OscillatorFlatBufferOfZero;
        }

        return (min - buffer, max + buffer);
    }

    /// <summary>The range of the volume panel: from zero to the largest volume; one when every volume is zero.</summary>
    public static (decimal Min, decimal Max) ComputeVolume(IReadOnlyList<CandleData> candles)
    {
        long largest = 0;
        foreach (CandleData candle in candles)
        {
            largest = Math.Max(largest, candle.Volume);
        }

        return (0m, largest == 0 ? 1m : largest);
    }

    /// <summary>
    /// Computes the Y-axis range for a single-value close or normalized series with optional overlay series inclusion,
    /// baseline inclusion, flat-series widening, compact vertical percentage padding, and overflow/double-precision collapse protection.
    /// </summary>
    public static (decimal Min, decimal Max) ComputeSeriesRange(
        ReadOnlySpan<decimal> values,
        decimal? baseline,
        bool isCompact,
        decimal compactVerticalPaddingPercent,
        int plotHeightPx,
        IEnumerable<IReadOnlyList<decimal?>>? overlaySeries = null,
        decimal? extraMin = null,
        decimal? extraMax = null)
    {
        if (values.IsEmpty)
        {
            throw new ArgumentException("At least one value is required.", nameof(values));
        }

        if (isCompact && (compactVerticalPaddingPercent < 0m || compactVerticalPaddingPercent > 20m))
        {
            throw new ArgumentOutOfRangeException(
                nameof(compactVerticalPaddingPercent),
                compactVerticalPaddingPercent,
                "Compact vertical padding percent must be between 0 and 20.");
        }

        decimal vMin = values[0];
        decimal vMax = values[0];
        for (int i = 1; i < values.Length; i++)
        {
            decimal v = values[i];
            if (v < vMin) vMin = v;
            if (v > vMax) vMax = v;
        }

        if (overlaySeries is not null)
        {
            AccumulateSeriesBounds(overlaySeries, cloud: null, histogramValues: null, ref vMin, ref vMax, out _, out _);
        }

        if (baseline is { } b)
        {
            if (b < vMin) vMin = b;
            if (b > vMax) vMax = b;
        }

        if (extraMin is { } eMin)
        {
            if (eMin < vMin) vMin = eMin;
        }

        if (extraMax is { } eMax)
        {
            if (eMax > vMax) vMax = eMax;
        }

        return ApplyPaddingAndPrecisionGuard(vMin, vMax, baseline, isCompact, compactVerticalPaddingPercent, plotHeightPx);
    }

    /// <summary>
    /// Computes the Y-axis range for a standalone indicator export (<see cref="AiChartPrimarySeriesType.None"/>).
    /// Supports <see cref="AiChartYAxisScaleMode.IndicatorAuto"/> and <see cref="AiChartYAxisScaleMode.PriceRange"/>.
    /// Flat non-compact ranges use Core oscillator/sub-panel parity (10% of magnitude, or 0.05m when zero),
    /// whereas GUI standalone overlay previews in <c>ChartRenderPipeline.ExecuteSingleIndicator</c> use
    /// price-area preview padding (5% of magnitude, or 1m when zero).
    /// </summary>
    public static (decimal Min, decimal Max) ComputeStandaloneIndicatorRange(
        IReadOnlyList<CandleData> candles,
        IEnumerable<IReadOnlyList<decimal?>> drawnSeries,
        AiChartCloud? cloud,
        AiChartYAxisScaleMode scaleMode,
        decimal? fixedMin,
        decimal? fixedMax,
        bool includeZeroBaseline,
        IReadOnlyList<decimal?>? histogramValues,
        bool isCompact,
        decimal compactVerticalPaddingPercent,
        int plotHeightPx)
    {
        if (isCompact && (compactVerticalPaddingPercent < 0m || compactVerticalPaddingPercent > 20m))
        {
            throw new ArgumentOutOfRangeException(
                nameof(compactVerticalPaddingPercent),
                compactVerticalPaddingPercent,
                "Compact vertical padding percent must be between 0 and 20.");
        }

        if (scaleMode == AiChartYAxisScaleMode.PriceRange)
        {
            if (candles.Count == 0)
            {
                throw new ArgumentException("At least one candle.", nameof(candles));
            }

            decimal min = decimal.MaxValue;
            decimal max = decimal.MinValue;
            for (int i = 0; i < candles.Count; i++)
            {
                if (candles[i].Low < min) min = candles[i].Low;
                if (candles[i].High > max) max = candles[i].High;
            }

            AccumulateSeriesBounds(drawnSeries, cloud, null, ref min, ref max, out _, out _);
            return ApplyPaddingAndPrecisionGuard(min, max, baseline: null, isCompact, compactVerticalPaddingPercent, plotHeightPx);
        }

        if (fixedMin is { } fixedLow && fixedMax is { } fixedHigh && fixedHigh > fixedLow)
        {
            return EnsureDoubleDistinctRange(fixedLow, fixedHigh, fixedLow, fixedHigh);
        }

        decimal indMin = decimal.MaxValue;
        decimal indMax = decimal.MinValue;
        AccumulateSeriesBounds(drawnSeries, cloud, histogramValues, ref indMin, ref indMax, out bool hasValue, out bool histogramHasValue);
        if (!hasValue)
        {
            return (AiChartImageStyle.OscillatorEmptyMin, AiChartImageStyle.OscillatorEmptyMax);
        }

        if (includeZeroBaseline || histogramHasValue)
        {
            if (0m < indMin) indMin = 0m;
            if (0m > indMax) indMax = 0m;
        }

        if (isCompact)
        {
            return ApplyPaddingAndPrecisionGuard(indMin, indMax, baseline: null, isCompact: true, compactVerticalPaddingPercent, plotHeightPx);
        }

        decimal halfSpan = SafeSubtract(indMax / 2m, indMin / 2m);
        decimal buffer = SafeMultiply(halfSpan, 2m * AiChartImageStyle.OscillatorBufferRatio);
        if (buffer == 0m)
        {
            buffer = indMin != 0m
                ? Math.Abs(indMin / 10m)
                : AiChartImageStyle.OscillatorFlatBufferOfZero;
        }

        return EnsureDoubleDistinctRange(SafeSubtract(indMin, buffer), SafeAdd(indMax, buffer), indMin, indMax);
    }

    private static void AccumulateSeriesBounds(
        IEnumerable<IReadOnlyList<decimal?>> drawnSeries,
        AiChartCloud? cloud,
        IReadOnlyList<decimal?>? histogramValues,
        ref decimal min,
        ref decimal max,
        out bool hasValue,
        out bool histogramHasValue)
    {
        hasValue = false;
        histogramHasValue = false;

        foreach (IReadOnlyList<decimal?> series in drawnSeries)
        {
            for (int i = 0; i < series.Count; i++)
            {
                if (series[i] is { } v)
                {
                    if (v < min) min = v;
                    if (v > max) max = v;
                    hasValue = true;
                }
            }
        }

        if (cloud is not null)
        {
            for (int i = 0; i < cloud.SpanA.Count; i++)
            {
                if (cloud.SpanA[i] is { } a)
                {
                    if (a < min) min = a;
                    if (a > max) max = a;
                    hasValue = true;
                }
            }

            for (int i = 0; i < cloud.SpanB.Count; i++)
            {
                if (cloud.SpanB[i] is { } b)
                {
                    if (b < min) min = b;
                    if (b > max) max = b;
                    hasValue = true;
                }
            }
        }

        if (histogramValues is not null)
        {
            for (int i = 0; i < histogramValues.Count; i++)
            {
                if (histogramValues[i] is { } h)
                {
                    if (h < min) min = h;
                    if (h > max) max = h;
                    hasValue = true;
                    histogramHasValue = true;
                }
            }
        }
    }

    internal static (decimal Min, decimal Max) ExpandRangeWithPadding(
        decimal min,
        decimal max,
        int plotHeightPx,
        bool isCompact = false,
        decimal compactVerticalPaddingPercent = 0m)
        => ApplyPaddingAndPrecisionGuard(min, max, baseline: null, isCompact, compactVerticalPaddingPercent, plotHeightPx);

    private static (decimal Min, decimal Max) ApplyPaddingAndPrecisionGuard(
        decimal vMin,
        decimal vMax,
        decimal? baseline,
        bool isCompact,
        decimal compactVerticalPaddingPercent,
        int plotHeightPx)
    {
        decimal finalMin;
        decimal finalMax;

        if (vMax == vMin)
        {
            if (baseline is { } b)
            {
                finalMin = SafeSubtract(b, 1m);
                finalMax = SafeAdd(b, 1m);
            }
            else
            {
                finalMin = SafeSubtract(vMin, 0.5m);
                finalMax = SafeAdd(vMax, 0.5m);
            }
        }
        else if (isCompact)
        {
            decimal halfSpan = SafeSubtract(vMax / 2m, vMin / 2m);
            decimal p = compactVerticalPaddingPercent / 100m;
            decimal padFactor = p / (1m - (2m * p));
            decimal pad = SafeMultiply(halfSpan * padFactor, 2m);
            finalMin = SafeSubtract(vMin, pad);
            finalMax = SafeAdd(vMax, pad);
        }
        else
        {
            decimal halfSpan = SafeSubtract(vMax / 2m, vMin / 2m);
            decimal halfPricePerPixel = halfSpan / Math.Max(1, plotHeightPx);
            decimal pad = SafeMultiply(halfPricePerPixel, 2m * AiChartImageStyle.PricePaddingPx);
            finalMin = SafeSubtract(vMin, pad);
            finalMax = SafeAdd(vMax, pad);
        }

        return EnsureDoubleDistinctRange(finalMin, finalMax, vMin, vMax);
    }

    private static (decimal Min, decimal Max) EnsureDoubleDistinctRange(
        decimal finalMin,
        decimal finalMax,
        decimal rawMin,
        decimal rawMax)
    {
        double dMin = (double)finalMin;
        double dMax = (double)finalMax;
        if (double.IsFinite(dMin) && double.IsFinite(dMax) && dMax > dMin)
        {
            return (finalMin, finalMax);
        }

        decimal mid = SafeAdd(rawMin / 2m, rawMax / 2m);
        decimal scaledDelta = Math.Abs(mid / 1_000_000m);
        decimal delta = scaledDelta > 1m ? scaledDelta : 1m;
        decimal lo = SafeSubtract(mid, delta);
        decimal hi = SafeAdd(mid, delta);

        double dLo = (double)lo;
        double dHi = (double)hi;
        if (double.IsFinite(dLo) && double.IsFinite(dHi) && dHi > dLo)
        {
            return (lo, hi);
        }

        return (-1m, 1m);
    }

    private static decimal SafeAdd(decimal value, decimal nonNegativeDelta)
    {
        try
        {
            return checked(value + nonNegativeDelta);
        }
        catch (OverflowException)
        {
            return nonNegativeDelta >= 0m ? decimal.MaxValue : decimal.MinValue;
        }
    }

    private static decimal SafeSubtract(decimal value, decimal nonNegativeDelta)
    {
        try
        {
            return checked(value - nonNegativeDelta);
        }
        catch (OverflowException)
        {
            return nonNegativeDelta >= 0m ? decimal.MinValue : decimal.MaxValue;
        }
    }

    private static decimal SafeMultiply(decimal value, decimal factor)
    {
        try
        {
            return checked(value * factor);
        }
        catch (OverflowException)
        {
            return (value >= 0m) == (factor >= 0m) ? decimal.MaxValue : decimal.MinValue;
        }
    }
}
