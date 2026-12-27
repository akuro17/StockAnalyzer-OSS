using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Rendering;

/// <summary>A series that is drawn: its name in the indicator result and its values for the drawn window (one per drawn bar, null where there is no value).</summary>
public sealed record AiChartSelectedSeries(string Name, IReadOnlyList<decimal?> Values);

/// <summary>
/// Chooses which output series of an indicator result an AI chart image draws, and cuts them to the drawn window (rule R-3 of plan 15: warm-up values never reach the picture
/// or the price range). A series is left out when the chart leaves it out (signal series, the series of <see cref="IndicatorChartSuppression"/>, the up-trend flag),
/// when the chart draws it as histogram bars (the name contains "Histogram"), or when its values equal those of a series already chosen (an alias of the main series).
/// At most <see cref="AiChartImageStyle.MaxSeriesPerIndicator"/> are kept, in the order of the result (the main series first).
/// </summary>
public static class AiChartSeriesSelector
{
    /// <summary>Canonical causal Ichimoku series names drawn in AI and batch chart images.</summary>
    public static readonly string[] IchimokuDrawnSeries =
    {
        CoreIchimokuIndicator.TenkanSenSeriesName,
        CoreIchimokuIndicator.KijunSenSeriesName,
        CoreIchimokuIndicator.SenkouSpanASeriesName,
        CoreIchimokuIndicator.SenkouSpanBSeriesName,
    };

    /// <summary>
    /// The drawn series. <paramref name="windowStart"/> is the index of the first drawn bar inside the result and <paramref name="windowCount"/> the number of drawn bars;
    /// a result shorter than the window gives null values for the missing bars. A failed result gives no series.
    /// </summary>
    public static IReadOnlyList<AiChartSelectedSeries> Select(IndicatorType type, IIndicatorResult result, int windowStart, int windowCount, CoreIndicatorParameterBase? parameters = null)
    {
        var selected = new List<AiChartSelectedSeries>();
        if (!result.IsSuccessful || windowCount <= 0)
        {
            return selected;
        }

        foreach (string name in result.SeriesNames)
        {
            if (selected.Count >= AiChartImageStyle.MaxSeriesPerIndicator)
            {
                break;
            }

            if (IsLeftOut(type, name, parameters))
            {
                continue;
            }

            IReadOnlyList<decimal?> window = Window(result.GetSeries(name), windowStart, windowCount);
            if (window.All(v => v is null) || selected.Any(s => SameValues(s.Values, window)))
            {
                continue;
            }

            selected.Add(new AiChartSelectedSeries(name, window));
        }

        return selected;
    }

    /// <summary>
    /// The series with exactly these names, in this order, cut to the drawn window; the cap of <see cref="AiChartImageStyle.MaxSeriesPerIndicator"/> and the left-out rules do not apply.
    /// For an indicator whose series the image draws as a set (the four causal lines of Ichimoku). A name the result does not have, and a series without any value in the window, are left out.
    /// A failed result gives no series.
    /// </summary>
    public static IReadOnlyList<AiChartSelectedSeries> SelectNamed(IIndicatorResult result, IReadOnlyList<string> names, int windowStart, int windowCount)
    {
        var selected = new List<AiChartSelectedSeries>();
        if (!result.IsSuccessful || windowCount <= 0)
        {
            return selected;
        }

        foreach (string name in names)
        {
            if (!result.SeriesNames.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            IReadOnlyList<decimal?> window = Window(result.GetSeries(name), windowStart, windowCount);
            if (window.Any(v => v is not null))
            {
                selected.Add(new AiChartSelectedSeries(name, window));
            }
        }

        return selected;
    }

    /// <summary>
    /// The values of the histogram of an oscillator for the drawn window: the first series of the result drawn as histogram bars
    /// that the chart does not suppress (<see cref="IndicatorChartSuppression"/>), or null when there is none or it has no value in the window.
    /// These are the series <see cref="Select"/> leaves out of the lines.
    /// </summary>
    public static IReadOnlyList<decimal?>? SelectHistogram(IndicatorType type, IIndicatorResult result, int windowStart, int windowCount, CoreIndicatorParameterBase? parameters = null)
    {
        if (!result.IsSuccessful || windowCount <= 0)
        {
            return null;
        }

        foreach (string name in result.SeriesNames)
        {
            if (!IsHistogramSeries(type, name) || IndicatorChartSuppression.IsSuppressed(type, name, parameters))
            {
                continue;
            }

            IReadOnlyList<decimal?> window = Window(result.GetSeries(name), windowStart, windowCount);
            return window.Any(v => v is not null) ? window : null;
        }

        return null;
    }

    /// <summary>
    /// True for a series name that the image never draws as a line. <paramref name="parameters"/> is the parameter object of the indicator, for the series that a parameter hides
    /// (KST Signal while ShowSignal is off): the image follows the chart, and a left-out series also stays out of the image's value range, which is computed from the chosen series only.
    /// </summary>
    public static bool IsLeftOut(IndicatorType type, string seriesName, CoreIndicatorParameterBase? parameters = null)
        => seriesName == IndicatorSeriesNames.UpTrendFlag
           || IndicatorSeriesNames.IsSignalSeries(seriesName)
           || IsHistogramSeries(type, seriesName)
           || IndicatorChartSuppression.IsSuppressed(type, seriesName, parameters);

    private static bool IsHistogramSeries(IndicatorType type, string seriesName)
        => seriesName.Contains("Histogram", StringComparison.OrdinalIgnoreCase)
           || (CoreBoundaryPatternIndicatorBase.IsBoundaryPatternType(type)
               && string.Equals(seriesName, nameof(CoreBoundaryPatternIndicatorBase.Breakout), StringComparison.Ordinal));

    private static IReadOnlyList<decimal?> Window(IReadOnlyList<decimal?> series, int start, int count)
    {
        var window = new decimal?[count];
        for (int i = 0; i < count; i++)
        {
            int index = start + i;
            window[i] = index >= 0 && index < series.Count ? series[index] : null;
        }

        return window;
    }

    private static bool SameValues(IReadOnlyList<decimal?> a, IReadOnlyList<decimal?> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }
}
