using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Core.Drawing;

public static class HilbertPolarCalculatedValueRows
{
    public static void AppendSnapshot(in HilbertSampleResult hilbert, in PolarSampleResult polar,
        IList<DrawingCalculatedValue> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        bool warmup = hilbert.IsWarmup || polar.IsWarmup;
        decimal? period = !warmup && polar.IsCycleFrequencyValid && polar.InstantaneousPeriod > 0m
            ? polar.InstantaneousPeriod : null;
        decimal? phase = !warmup && hilbert.IsValid && polar.IsPhaseValid
            ? IndicatorCalculationHelper.ToDecimalOrNull(hilbert.PhaseDeg) : null;
        decimal? frequency = !warmup && polar.IsCycleFrequencyValid
            ? IndicatorCalculationHelper.ToDecimalOrNull(polar.CycleAngularFrequency) : null;
        destination.Add(Scalar("Hilbert Period", period, period.HasValue ? string.Create(DrawingValueFormat.Culture, $"{period:F1} bars") : "-"));
        destination.Add(Scalar("Hilbert Phase", phase, phase.HasValue ? string.Create(DrawingValueFormat.Culture, $"{phase:F1}°") : "-"));
        destination.Add(Scalar("Hilbert Cycle Angular Frequency", frequency, frequency.HasValue ? string.Create(DrawingValueFormat.Culture, $"{frequency:F4} rad/bar") : "-"));
        destination.Add(Status(true, warmup, !warmup && period.HasValue && phase.HasValue && frequency.HasValue));
    }

    internal static DrawingCalculatedValue Scalar(string key, decimal? value, string text)
        => new(key, key, value, value.HasValue ? text : "-", IndicatorColor.Gray);

    public static DrawingCalculatedValue Status(bool causal, bool warmup, bool valid)
        => new("Status Flags", "Status Flags", null,
            $"Causal={(causal ? "Y" : "N")}, Warmup={(warmup ? "Y" : "N")}, Valid={(valid ? "Y" : "N")}",
            valid ? IndicatorColor.Bullish : IndicatorColor.Bearish);
}
