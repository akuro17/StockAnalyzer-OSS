using System.Collections.Generic;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.MovingAverages;

[StockAnalyzerIndicator(IndicatorType.EMA)]
public class CoreEmaIndicator : CoreIndicatorBase
{
    public int Period { get; set; } = 20;

    public override string Name => $"EMA ({Period})";

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreSmaParameter param)
        {
            Period = param.Period;
        }
    }

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
    {
        if (dynamicPeriods != null && dynamicPeriods.Count > 0)
        {
            var dynamicResults = AdaptiveSmoothingHelper.CalculateAdaptiveEma(series, dynamicPeriods, Period);
            _values.Clear();
            _values.AddRange(dynamicResults);
            return IndicatorResult.Success(_values);
        }

        // The EMA carries its previous value, so the series is calculated in one pass from its first bar: the value at a bar depends only on the bars up to it.
        var results = CalculateSequential(series);

        _values.Clear();
        _values.AddRange(results);

        return IndicatorResult.Success(_values);
    }

    private List<decimal?> CalculateSequential(IReadOnlyList<decimal?> series)
    {
        int end = series.Count;
        var results = new List<decimal?>(end);

        decimal? ema = null;
        decimal multiplier = 2m / (Period + 1);

        for (int i = 0; i < end; i++)
        {
            if (i < Period - 1)
            {
                ema = null;
            }
            else if (ema == null)
            {
                decimal sum = 0;
                bool valid = true;
                for (int j = 0; j < Period; j++)
                {
                    var val = series[i - j];
                    if (!val.HasValue)
                    {
                        valid = false;
                        break;
                    }
                    sum += val.Value;
                }
                if (valid)
                {
                    ema = sum / Period;
                }
            }
            else
            {
                var val = series[i];
                if (val.HasValue)
                {
                    ema = (val.Value - ema.Value) * multiplier + ema.Value;
                }
                else
                {
                    ema = null;
                }
            }

            results.Add(ema);
        }

        return results;
    }
}
