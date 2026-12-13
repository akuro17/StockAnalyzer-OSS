#nullable enable

using System;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Incremental O(1)-per-bar accumulator for the Ploberger and Kramer (1992)
/// OLS residual CUSUM structural-break test.
/// Maintains exact IEEE-754 summation order equivalence with <see cref="OlsCusumKernel.Compute"/>
/// across the full prefix without resetting cumulative sums between formation and trading periods.
/// </summary>
internal struct OlsCusumAccumulator
{
    private const double SigmaZeroTolerance = 1e-12;

    private readonly int _degreesOfFreedom;
    private readonly bool _hasCustomDegreesOfFreedom;
    private int _count;
    private double _sumSq;
    private double _cumSum;
    private double _maxAbsCumSum;
    private bool _hasNonFinite;

    /// <summary>
    /// Initializes a new incremental OLS-CUSUM accumulator with default degrees of freedom.
    /// </summary>
    public OlsCusumAccumulator()
        : this(OlsCusumKernel.DefaultDegreesOfFreedom)
    {
    }

    /// <summary>
    /// Initializes a new incremental OLS-CUSUM accumulator with the specified degrees of freedom.
    /// </summary>
    internal OlsCusumAccumulator(int degreesOfFreedom)
    {
        if (degreesOfFreedom < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(degreesOfFreedom),
                degreesOfFreedom,
                "Degrees of freedom must be non-negative.");
        }

        _degreesOfFreedom = degreesOfFreedom;
        _hasCustomDegreesOfFreedom = true;
        _count = 0;
        _sumSq = 0.0;
        _cumSum = 0.0;
        _maxAbsCumSum = 0.0;
        _hasNonFinite = false;
    }

    internal int Count => _count;

    internal bool HasNonFinite => _hasNonFinite;

    /// <summary>
    /// Adds a single residual observation in O(1) time.
    /// Non-finite residuals mark the accumulator so <see cref="Evaluate"/> returns
    /// <see cref="OlsCusumKernel.NonFiniteInputReason"/>, matching <see cref="OlsCusumKernel.Compute"/>.
    /// </summary>
    internal void Add(double residual)
    {
        _count++;
        if (!double.IsFinite(residual))
        {
            _hasNonFinite = true;
            return;
        }

        _sumSq += residual * residual;
        _cumSum += residual;
        double absCum = Math.Abs(_cumSum);
        if (absCum > _maxAbsCumSum)
        {
            _maxAbsCumSum = absCum;
        }
    }

    /// <summary>
    /// Adds a residual observation only when it is finite, skipping NaN and infinite values.
    /// </summary>
    internal void AddFinite(double residual)
    {
        if (!double.IsFinite(residual))
        {
            return;
        }

        Add(residual);
    }

    /// <summary>
    /// Evaluates the OLS-CUSUM statistic, asymptotic Kolmogorov p-value, and 1% regime-break flag
    /// from the accumulated prefix in O(1) time.
    /// </summary>
    internal readonly OlsCusumResult Evaluate()
    {
        int effectiveDf = _hasCustomDegreesOfFreedom
            ? _degreesOfFreedom
            : OlsCusumKernel.DefaultDegreesOfFreedom;

        if (_count <= effectiveDf || _count < 2)
        {
            return CreateUnassessed(_count, OlsCusumKernel.InsufficientSampleReason);
        }

        if (_hasNonFinite)
        {
            return CreateUnassessed(_count, OlsCusumKernel.NonFiniteInputReason);
        }

        double sigma = Math.Sqrt(Math.Max(0.0, _sumSq / (_count - effectiveDf)));
        if (!double.IsFinite(sigma) || sigma <= SigmaZeroTolerance)
        {
            return CreateUnassessed(_count, OlsCusumKernel.ZeroVarianceReason);
        }

        double maxStatistic = _maxAbsCumSum / (sigma * Math.Sqrt(_count));
        if (!double.IsFinite(maxStatistic))
        {
            return CreateUnassessed(_count, OlsCusumKernel.NonFiniteStatisticReason);
        }

        double pValue = OlsCusumKernel.ComputeKolmogorovPValue(maxStatistic);
        bool isRegimeBroken = maxStatistic > OlsCusumKernel.CriticalValue1Percent;

        return new OlsCusumResult(
            MaxStatistic: HonestValue<double?>.Calculated(maxStatistic),
            CriticalValue5Percent: HonestValue<double?>.Calculated(OlsCusumKernel.CriticalValue5Percent),
            PValue: HonestValue<double?>.Calculated(pValue),
            IsRegimeBroken: isRegimeBroken,
            SampleSize: _count);
    }

    private static OlsCusumResult CreateUnassessed(int sampleSize, string reason) =>
        new(
            MaxStatistic: HonestValue<double?>.Unassessed(reason),
            CriticalValue5Percent: HonestValue<double?>.Calculated(OlsCusumKernel.CriticalValue5Percent),
            PValue: HonestValue<double?>.Unassessed(reason),
            IsRegimeBroken: false,
            SampleSize: sampleSize);
}
