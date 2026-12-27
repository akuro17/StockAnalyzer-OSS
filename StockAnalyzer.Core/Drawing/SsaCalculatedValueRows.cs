using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Core.Drawing;

/// <summary>
/// SSoT for the SSA diagnostic rows shown in the Data Window by every SSA drawing object
/// (separability of the reconstructed components and the nu^2 forecast-stability indicator).
/// </summary>
public static class SsaCalculatedValueRows
{
    public const string SeparabilityKey = "SSA Separability";
    public const string StabilityKey = "SSA Stability (ν²)";
    public const int SynchronousEmbeddingLimit = 128;
    public const int DeferredEmbeddingLimit = 256;
    public const int DeferredSampleLimit = 2500;

    public static bool HasNondegenerateResidual(ReadOnlySpan<double> residual)
    {
        bool nonzero = false;
        foreach (double value in residual)
        {
            if (!double.IsFinite(value)) return false;
            if (Math.Abs(value) > SsaDecompositionEngine.DegenerateSeriesEpsilon) nonzero = true;
        }
        return nonzero;
    }

    public static bool HasNondegenerateResidual(List<double> samples, SsaDetrendMode mode)
    {
        if (samples.Count == 0) return false;
        var buffer = LargeBufferPool<double>.Rent(samples.Count);
        try
        {
            var residual = buffer.AsSpan(0, samples.Count);
            SsaDecompositionEngine.Detrend(CollectionsMarshal.AsSpan(samples), residual, mode, out _, out _);
            return HasNondegenerateResidual(residual);
        }
        finally { LargeBufferPool<double>.Return(buffer); }
    }

    public static DrawingCalculatedValue GuardedSeparability(double value)
    {
        var row = Separability(value);
        return row.NumericValue.HasValue ? row : HilbertPolarCalculatedValueRows.Scalar(SeparabilityKey, null, "-");
    }

    public static DrawingCalculatedValue GuardedStability(double value, bool stable)
    {
        var row = Stability(value, stable);
        return row.NumericValue.HasValue ? row : HilbertPolarCalculatedValueRows.Scalar(StabilityKey, null, "-");
    }

    /// <summary>Separability score row: percent value with the <see cref="SsaDiagnostics.GetSeparabilityGrade"/> label.</summary>
    public static DrawingCalculatedValue Separability(double separabilityScore)
    {
        string grade = SsaDiagnostics.GetSeparabilityGrade(separabilityScore);
        return new DrawingCalculatedValue(
            SeparabilityKey,
            SeparabilityKey,
            IndicatorCalculationHelper.ToDecimalOrNull(separabilityScore),
            string.Create(DrawingValueFormat.Culture, $"{separabilityScore:F1}% ({grade})"),
            separabilityScore >= SsaDiagnostics.GoodSeparabilityScore ? IndicatorColor.Bullish : IndicatorColor.Bearish);
    }

    /// <summary>Forecast-stability row: nu^2 with a Stable / Caution label.</summary>
    public static DrawingCalculatedValue Stability(double nuSquared, bool isStable)
    {
        return new DrawingCalculatedValue(
            StabilityKey,
            StabilityKey,
            IndicatorCalculationHelper.ToDecimalOrNull(nuSquared),
            string.Create(DrawingValueFormat.Culture, $"{nuSquared:F3} ({(isStable ? "Stable" : "Caution")})"),
            isStable ? IndicatorColor.Bullish : IndicatorColor.Bearish);
    }
}
