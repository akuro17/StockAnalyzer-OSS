using System.Collections.Generic;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Oscillators;

[StockAnalyzerIndicator(IndicatorType.RSI)]
public class CoreRsiIndicator : CoreIndicatorBase
{
    public int Period { get; set; } = 14;

    public override string Name => $"RSI ({Period})";
    public override bool IsOverlay => false;

    [StockAnalyzer.Core.Models.Attributes.IndicatorResultIgnore]
    public List<decimal?> BullishSignals { get; } = new();

    [StockAnalyzer.Core.Models.Attributes.IndicatorResultIgnore]
    public List<decimal?> BearishSignals { get; } = new();

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreRsiParameter rsiParam)
        {
            Period = rsiParam.Period;
        }
        else if (parameters is CoreSmaParameter param)
        {
            Period = param.Period;
        }
    }

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
    {
        if (series.Count < 2) return IndicatorResult.Success(_values);

        if (dynamicPeriods != null && dynamicPeriods.Count > 0)
        {
            var dynamicResults = AdaptiveSmoothingHelper.CalculateAdaptiveWilderRsi(series, dynamicPeriods, Period);
            _values.Clear();
            _values.AddRange(dynamicResults);
            GenerateSignals(_values);
            return CreateAutomaticResult();
        }

        // Wilder's recursion carries the previous average, so the series is calculated in one pass from its first bar: the value at a bar depends only on the bars up to it.
        var results = CalculateSequential(series);

        _values.Clear();
        _values.AddRange(results);
        GenerateSignals(_values);

        return CreateAutomaticResult();
    }

    private void GenerateSignals(IReadOnlyList<decimal?> results)
    {
        BullishSignals.Clear();
        BearishSignals.Clear();
        decimal? prevRsi = null;
        foreach (var rsi in results)
        {
            if (prevRsi.HasValue && rsi.HasValue)
            {
                // Bullish: exit oversold (< 30)
                if (prevRsi <= 30m && rsi > 30m) BullishSignals.Add(1m);
                else BullishSignals.Add(null);

                // Bearish: exit overbought (> 70)
                if (prevRsi >= 70m && rsi < 70m) BearishSignals.Add(1m);
                else BearishSignals.Add(null);
            }
            else
            {
                BullishSignals.Add(null);
                BearishSignals.Add(null);
            }
            prevRsi = rsi;
        }
    }

    private List<decimal?> CalculateSequential(IReadOnlyList<decimal?> series)
    {
        int end = series.Count;
        var results = new List<decimal?>(end);

        WilderState state = default;

        for (int i = 0; i < end; i++)
        {
            if (i == 0 || !series[i].HasValue || !series[i - 1].HasValue)
            {
                if (!state.IsInitialized)
                {
                    state = default;
                }
                results.Add(null);
                continue;
            }

            decimal priceCurr = series[i]!.Value;
            decimal pricePrev = series[i - 1]!.Value;
            results.Add(AdvanceWilder(ref state, priceCurr - pricePrev));
        }

        return results;
    }

    // Invocation-local Wilder state. The fixed-period batch calculation and
    // consumers requiring a per-bar segment reset share this exact arithmetic.
    internal struct WilderState
    {
        internal decimal AvgGain, AvgLoss;
        internal int ValidChanges;
        internal bool IsInitialized;
    }

    internal decimal? AdvanceWilder(ref WilderState state, decimal change)
    {
        decimal gain = change > 0 ? change : 0;
        decimal loss = change < 0 ? -change : 0;
        decimal? currentRsi = null;

        if (!state.IsInitialized)
        {
            state.AvgGain += gain;
            state.AvgLoss += loss;
            state.ValidChanges++;

            if (state.ValidChanges == Period)
            {
                state.AvgGain /= Period;
                state.AvgLoss /= Period;
                currentRsi = CalculateRsi(state.AvgGain, state.AvgLoss);
                state.IsInitialized = true;
            }
        }
        else
        {
            state.AvgGain = (state.AvgGain * (Period - 1) + gain) / Period;
            state.AvgLoss = (state.AvgLoss * (Period - 1) + loss) / Period;
            currentRsi = CalculateRsi(state.AvgGain, state.AvgLoss);
        }

        return currentRsi;
    }

    private static decimal CalculateRsi(decimal avgGain, decimal avgLoss)
    {
        if (avgLoss == 0m)
        {
            return avgGain == 0m ? IndicatorCalculationHelper.BoundedOscillatorNeutral : 100.0m;
        }

        decimal rs = avgGain / avgLoss;
        return 100.0m - (100.0m / (1.0m + rs));
    }
}

