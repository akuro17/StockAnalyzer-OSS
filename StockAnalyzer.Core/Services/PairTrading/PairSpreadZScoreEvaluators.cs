#nullable enable

using System;
using System.Buffers;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Strategy interface for computing a pair spread value from forward-adjusted leg prices
/// and optional formation-period regression parameters.
/// </summary>
internal interface ISpreadFormula
{
    SpreadFormulaType FormulaType { get; }

    bool RequiresFormationRegression { get; }

    bool TryTransformForRegression(
        double forwardAdjustedY,
        double forwardAdjustedX,
        out double transformedY,
        out double transformedX);

    double ComputeSpread(
        double forwardAdjustedY,
        double forwardAdjustedX,
        double intercept,
        double hedgeRatio);
}

/// <summary>
/// Strategy interface for causal Z-score evaluation on a pair spread series.
/// </summary>
internal interface IZScoreEvaluator
{
    ZScoreMethodType MethodType { get; }

    LaggedZScoreSnapshot EvaluateAt(
        DateOnly tradingDate,
        ReadOnlySpan<double> spreadSeries,
        int index,
        int window);
}

/// <summary>
/// Log-price residual spread: ln(Y) - (intercept + beta * ln(X)).
/// Exact IEEE-754 equivalent of Phase 1 spread construction.
/// </summary>
internal sealed class LogPriceResidualSpreadFormula : ISpreadFormula
{
    internal static LogPriceResidualSpreadFormula Instance { get; } = new();

    private LogPriceResidualSpreadFormula()
    {
    }

    public SpreadFormulaType FormulaType => SpreadFormulaType.LogPriceResidual;

    public bool RequiresFormationRegression => true;

    public bool TryTransformForRegression(
        double forwardAdjustedY,
        double forwardAdjustedX,
        out double transformedY,
        out double transformedX)
    {
        if (!double.IsFinite(forwardAdjustedY) || !double.IsFinite(forwardAdjustedX)
            || forwardAdjustedY <= 0.0 || forwardAdjustedX <= 0.0)
        {
            transformedY = double.NaN;
            transformedX = double.NaN;
            return false;
        }

        transformedY = Math.Log(forwardAdjustedY);
        transformedX = Math.Log(forwardAdjustedX);
        return double.IsFinite(transformedY) && double.IsFinite(transformedX);
    }

    public double ComputeSpread(
        double forwardAdjustedY,
        double forwardAdjustedX,
        double intercept,
        double hedgeRatio)
    {
        if (!double.IsFinite(forwardAdjustedY) || !double.IsFinite(forwardAdjustedX)
            || forwardAdjustedY <= 0.0 || forwardAdjustedX <= 0.0
            || !double.IsFinite(intercept) || !double.IsFinite(hedgeRatio))
        {
            return double.NaN;
        }

        return Math.Log(forwardAdjustedY) - (intercept + hedgeRatio * Math.Log(forwardAdjustedX));
    }
}

/// <summary>
/// Price-level residual spread: Y - (intercept + beta * X).
/// </summary>
internal sealed class PriceLevelResidualSpreadFormula : ISpreadFormula
{
    internal static PriceLevelResidualSpreadFormula Instance { get; } = new();

    private PriceLevelResidualSpreadFormula()
    {
    }

    public SpreadFormulaType FormulaType => SpreadFormulaType.PriceLevelResidual;

    public bool RequiresFormationRegression => true;

    public bool TryTransformForRegression(
        double forwardAdjustedY,
        double forwardAdjustedX,
        out double transformedY,
        out double transformedX)
    {
        if (!double.IsFinite(forwardAdjustedY) || !double.IsFinite(forwardAdjustedX)
            || forwardAdjustedY <= 0.0 || forwardAdjustedX <= 0.0)
        {
            transformedY = double.NaN;
            transformedX = double.NaN;
            return false;
        }

        transformedY = forwardAdjustedY;
        transformedX = forwardAdjustedX;
        return true;
    }

    public double ComputeSpread(
        double forwardAdjustedY,
        double forwardAdjustedX,
        double intercept,
        double hedgeRatio)
    {
        if (!double.IsFinite(forwardAdjustedY) || !double.IsFinite(forwardAdjustedX)
            || forwardAdjustedY <= 0.0 || forwardAdjustedX <= 0.0
            || !double.IsFinite(intercept) || !double.IsFinite(hedgeRatio))
        {
            return double.NaN;
        }

        return forwardAdjustedY - (intercept + hedgeRatio * forwardAdjustedX);
    }
}

/// <summary>
/// Price ratio spread: Y / X.
/// </summary>
internal sealed class PriceRatioSpreadFormula : ISpreadFormula
{
    internal static PriceRatioSpreadFormula Instance { get; } = new();

    private PriceRatioSpreadFormula()
    {
    }

    public SpreadFormulaType FormulaType => SpreadFormulaType.PriceRatio;

    public bool RequiresFormationRegression => false;

    public bool TryTransformForRegression(
        double forwardAdjustedY,
        double forwardAdjustedX,
        out double transformedY,
        out double transformedX)
    {
        transformedY = forwardAdjustedY;
        transformedX = forwardAdjustedX;
        return double.IsFinite(forwardAdjustedY) && double.IsFinite(forwardAdjustedX)
            && forwardAdjustedY > 0.0 && forwardAdjustedX > 0.0;
    }

    public double ComputeSpread(
        double forwardAdjustedY,
        double forwardAdjustedX,
        double intercept,
        double hedgeRatio)
    {
        if (!double.IsFinite(forwardAdjustedY) || !double.IsFinite(forwardAdjustedX)
            || forwardAdjustedY <= 0.0 || forwardAdjustedX <= 0.0)
        {
            return double.NaN;
        }

        return forwardAdjustedY / forwardAdjustedX;
    }
}

/// <summary>
/// Simple price difference spread: Y - X.
/// </summary>
internal sealed class SimplePriceDifferenceSpreadFormula : ISpreadFormula
{
    internal static SimplePriceDifferenceSpreadFormula Instance { get; } = new();

    private SimplePriceDifferenceSpreadFormula()
    {
    }

    public SpreadFormulaType FormulaType => SpreadFormulaType.SimplePriceDifference;

    public bool RequiresFormationRegression => false;

    public bool TryTransformForRegression(
        double forwardAdjustedY,
        double forwardAdjustedX,
        out double transformedY,
        out double transformedX)
    {
        transformedY = forwardAdjustedY;
        transformedX = forwardAdjustedX;
        return double.IsFinite(forwardAdjustedY) && double.IsFinite(forwardAdjustedX)
            && forwardAdjustedY > 0.0 && forwardAdjustedX > 0.0;
    }

    public double ComputeSpread(
        double forwardAdjustedY,
        double forwardAdjustedX,
        double intercept,
        double hedgeRatio)
    {
        if (!double.IsFinite(forwardAdjustedY) || !double.IsFinite(forwardAdjustedX)
            || forwardAdjustedY <= 0.0 || forwardAdjustedX <= 0.0)
        {
            return double.NaN;
        }

        return forwardAdjustedY - forwardAdjustedX;
    }
}

/// <summary>
/// Strictly lagged rolling Z-score evaluator delegating directly to <see cref="LaggedZScoreKernel"/>.
/// Exact IEEE-754 equivalent of Phase 1 Z-score evaluation.
/// </summary>
internal sealed class StrictlyLaggedZScoreEvaluator : IZScoreEvaluator
{
    internal static StrictlyLaggedZScoreEvaluator Instance { get; } = new();

    private StrictlyLaggedZScoreEvaluator()
    {
    }

    public ZScoreMethodType MethodType => ZScoreMethodType.StrictlyLagged;

    public LaggedZScoreSnapshot EvaluateAt(
        DateOnly tradingDate,
        ReadOnlySpan<double> spreadSeries,
        int index,
        int window)
    {
        return LaggedZScoreKernel.ComputeAt(
            tradingDate,
            spreadSeries,
            index,
            window,
            ZScoreWindowMode.StrictlyLagged);
    }
}

/// <summary>
/// Static formation-period Z-score evaluator freezing (mean, sample stddev) estimated strictly
/// on the formation window and applying them causally across the trading period.
/// </summary>
internal sealed class FormationStaticZScoreEvaluator : IZScoreEvaluator
{
    private readonly bool _isValid;
    private readonly double _mean;
    private readonly double _stdDev;
    private readonly string _unassessedReason;

    internal FormationStaticZScoreEvaluator(ReadOnlySpan<double> formationSpreadSeries)
    {
        int finiteCount = 0;
        double sum = 0.0;
        double minVal = double.PositiveInfinity;
        double maxVal = double.NegativeInfinity;

        for (int i = 0; i < formationSpreadSeries.Length; i++)
        {
            double value = formationSpreadSeries[i];
            if (!double.IsFinite(value))
            {
                continue;
            }

            sum += value;
            if (value < minVal)
            {
                minVal = value;
            }

            if (value > maxVal)
            {
                maxVal = value;
            }

            finiteCount++;
        }

        if (finiteCount < 2)
        {
            _isValid = false;
            _mean = 0.0;
            _stdDev = 0.0;
            _unassessedReason = PairTradingReasonCodes.InsufficientSample;
            return;
        }

        if (minVal == maxVal)
        {
            _isValid = false;
            _mean = sum / finiteCount;
            _stdDev = 0.0;
            _unassessedReason = LaggedZScoreKernel.ZeroStdDevGuardReason;
            return;
        }

        double mean = sum / finiteCount;
        double sumSq = 0.0;
        for (int i = 0; i < formationSpreadSeries.Length; i++)
        {
            double value = formationSpreadSeries[i];
            if (!double.IsFinite(value))
            {
                continue;
            }

            double diff = value - mean;
            sumSq += diff * diff;
        }

        double stdDev = Math.Sqrt(sumSq / (finiteCount - 1));
        if (!double.IsFinite(mean) || !double.IsFinite(stdDev))
        {
            _isValid = false;
            _mean = 0.0;
            _stdDev = 0.0;
            _unassessedReason = LaggedZScoreKernel.NonFiniteWindowStatsReason;
            return;
        }

        if (stdDev < LaggedZScoreKernel.ZeroStdDevThreshold)
        {
            _isValid = false;
            _mean = mean;
            _stdDev = stdDev;
            _unassessedReason = LaggedZScoreKernel.ZeroStdDevGuardReason;
            return;
        }

        _isValid = true;
        _mean = mean;
        _stdDev = stdDev;
        _unassessedReason = string.Empty;
    }

    public ZScoreMethodType MethodType => ZScoreMethodType.FormationStatic;

    public LaggedZScoreSnapshot EvaluateAt(
        DateOnly tradingDate,
        ReadOnlySpan<double> spreadSeries,
        int index,
        int window)
    {
        if (index < 0 || index >= spreadSeries.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Index is outside the bounds of spreadSeries.");
        }

        double currentSpread = spreadSeries[index];
        if (!double.IsFinite(currentSpread))
        {
            return new LaggedZScoreSnapshot(
                TradingDate: tradingDate,
                Window: window,
                SpreadValue: HonestValue<double?>.Unassessed(LaggedZScoreKernel.NonFiniteSpreadReason),
                LaggedMean: HonestValue<double?>.Unassessed(LaggedZScoreKernel.NonFiniteSpreadReason),
                LaggedStdDev: HonestValue<double?>.Unassessed(LaggedZScoreKernel.NonFiniteSpreadReason),
                ZScore: HonestValue<double?>.Unassessed(LaggedZScoreKernel.NonFiniteSpreadReason));
        }

        if (!_isValid)
        {
            return new LaggedZScoreSnapshot(
                TradingDate: tradingDate,
                Window: window,
                SpreadValue: HonestValue<double?>.Calculated(currentSpread),
                LaggedMean: HonestValue<double?>.Unassessed(_unassessedReason),
                LaggedStdDev: HonestValue<double?>.Unassessed(_unassessedReason),
                ZScore: HonestValue<double?>.Unassessed(_unassessedReason));
        }

        double zScore = (currentSpread - _mean) / _stdDev;
        if (!double.IsFinite(zScore))
        {
            return new LaggedZScoreSnapshot(
                TradingDate: tradingDate,
                Window: window,
                SpreadValue: HonestValue<double?>.Calculated(currentSpread),
                LaggedMean: HonestValue<double?>.Calculated(_mean),
                LaggedStdDev: HonestValue<double?>.Calculated(_stdDev),
                ZScore: HonestValue<double?>.Unassessed(LaggedZScoreKernel.NonFiniteZScoreReason));
        }

        return new LaggedZScoreSnapshot(
            TradingDate: tradingDate,
            Window: window,
            SpreadValue: HonestValue<double?>.Calculated(currentSpread),
            LaggedMean: HonestValue<double?>.Calculated(_mean),
            LaggedStdDev: HonestValue<double?>.Calculated(_stdDev),
            ZScore: HonestValue<double?>.Calculated(zScore));
    }
}

/// <summary>
/// Continuous-time Ornstein-Uhlenbeck s-score evaluator freezing formation-estimated
/// equilibrium mean (mu_OU) and equilibrium standard deviation (sigma_eq) for causal trading-period scoring.
/// </summary>
internal sealed class OuSScoreZScoreEvaluator : IZScoreEvaluator
{
    private readonly bool _isValid;
    private readonly double _muOu;
    private readonly double _sigmaEq;
    private readonly string _unassessedReason;

    internal OuSScoreZScoreEvaluator(ReadOnlySpan<double> formationSpreadSeries)
    {
        int finiteCount = 0;
        for (int i = 0; i < formationSpreadSeries.Length; i++)
        {
            if (double.IsFinite(formationSpreadSeries[i]))
            {
                finiteCount++;
            }
        }

        if (finiteCount < 4)
        {
            _isValid = false;
            _muOu = 0.0;
            _sigmaEq = 0.0;
            _unassessedReason = finiteCount < 3
                ? PairTradingReasonCodes.InsufficientSample
                : PairTradingReasonCodes.InsufficientSampleForOuExtended;
            return;
        }

        double[] buffer = ArrayPool<double>.Shared.Rent(finiteCount);
        OuHalfLifeResult ou;
        try
        {
            int written = 0;
            for (int i = 0; i < formationSpreadSeries.Length; i++)
            {
                double value = formationSpreadSeries[i];
                if (double.IsFinite(value))
                {
                    buffer[written++] = value;
                }
            }

            ou = OuHalfLifeKernel.Estimate(buffer.AsSpan(0, written));
        }
        finally
        {
            ArrayPool<double>.Shared.Return(buffer);
        }
        if (ou.MuOu is { HasValue: true, Value: { } muOu }
            && ou.SigmaEq is { HasValue: true, Value: { } sigmaEq }
            && double.IsFinite(muOu)
            && double.IsFinite(sigmaEq))
        {
            if (sigmaEq < LaggedZScoreKernel.ZeroStdDevThreshold)
            {
                _isValid = false;
                _muOu = muOu;
                _sigmaEq = sigmaEq;
                _unassessedReason = LaggedZScoreKernel.ZeroStdDevGuardReason;
                return;
            }

            _isValid = true;
            _muOu = muOu;
            _sigmaEq = sigmaEq;
            _unassessedReason = string.Empty;
            return;
        }

        _isValid = false;
        _muOu = 0.0;
        _sigmaEq = 0.0;
        _unassessedReason = ou.SigmaEq?.Reason
            ?? ou.MuOu?.Reason
            ?? ou.HalfLifeTradingDays.Reason
            ?? PairTradingReasonCodes.InvalidOuParameters;
    }

    public ZScoreMethodType MethodType => ZScoreMethodType.OuSScore;

    public LaggedZScoreSnapshot EvaluateAt(
        DateOnly tradingDate,
        ReadOnlySpan<double> spreadSeries,
        int index,
        int window)
    {
        if (index < 0 || index >= spreadSeries.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Index is outside the bounds of spreadSeries.");
        }

        double currentSpread = spreadSeries[index];
        if (!double.IsFinite(currentSpread))
        {
            return new LaggedZScoreSnapshot(
                TradingDate: tradingDate,
                Window: window,
                SpreadValue: HonestValue<double?>.Unassessed(LaggedZScoreKernel.NonFiniteSpreadReason),
                LaggedMean: HonestValue<double?>.Unassessed(LaggedZScoreKernel.NonFiniteSpreadReason),
                LaggedStdDev: HonestValue<double?>.Unassessed(LaggedZScoreKernel.NonFiniteSpreadReason),
                ZScore: HonestValue<double?>.Unassessed(LaggedZScoreKernel.NonFiniteSpreadReason));
        }

        if (!_isValid)
        {
            return new LaggedZScoreSnapshot(
                TradingDate: tradingDate,
                Window: window,
                SpreadValue: HonestValue<double?>.Calculated(currentSpread),
                LaggedMean: HonestValue<double?>.Unassessed(_unassessedReason),
                LaggedStdDev: HonestValue<double?>.Unassessed(_unassessedReason),
                ZScore: HonestValue<double?>.Unassessed(_unassessedReason));
        }

        double sScore = (currentSpread - _muOu) / _sigmaEq;
        if (!double.IsFinite(sScore))
        {
            return new LaggedZScoreSnapshot(
                TradingDate: tradingDate,
                Window: window,
                SpreadValue: HonestValue<double?>.Calculated(currentSpread),
                LaggedMean: HonestValue<double?>.Calculated(_muOu),
                LaggedStdDev: HonestValue<double?>.Calculated(_sigmaEq),
                ZScore: HonestValue<double?>.Unassessed(LaggedZScoreKernel.NonFiniteZScoreReason));
        }

        return new LaggedZScoreSnapshot(
            TradingDate: tradingDate,
            Window: window,
            SpreadValue: HonestValue<double?>.Calculated(currentSpread),
            LaggedMean: HonestValue<double?>.Calculated(_muOu),
            LaggedStdDev: HonestValue<double?>.Calculated(_sigmaEq),
            ZScore: HonestValue<double?>.Calculated(sScore));
    }
}

/// <summary>
/// Factory and validation utilities for Phase 2 spread formulas, Z-score evaluators,
/// and market-convention annualization resolution.
/// </summary>
internal static class PairSpreadZScoreFactory
{
    /// <summary>
    /// Validates that <paramref name="formula"/> is compatible with <paramref name="hedgeMethod"/>.
    /// Per Phase 2 specification section 3.3, <see cref="SpreadFormulaType.PriceRatio"/> and
    /// <see cref="SpreadFormulaType.SimplePriceDifference"/> require <see cref="HedgeEstimationMethod.StaticFormationOls"/>.
    /// </summary>
    internal static void ValidateFormulaAndHedgeMethod(
        SpreadFormulaType formula,
        HedgeEstimationMethod hedgeMethod)
    {
        if (!Enum.IsDefined(formula))
        {
            throw new ArgumentOutOfRangeException(nameof(formula), formula, "Unsupported spread formula type.");
        }

        if (!Enum.IsDefined(hedgeMethod))
        {
            throw new ArgumentOutOfRangeException(nameof(hedgeMethod), hedgeMethod, "Unsupported hedge estimation method.");
        }

        if ((formula == SpreadFormulaType.PriceRatio || formula == SpreadFormulaType.SimplePriceDifference)
            && hedgeMethod != HedgeEstimationMethod.StaticFormationOls)
        {
            throw new ArgumentException(
                FormattableString.Invariant(
                    $"Spread formula '{formula}' does not support dynamic hedge estimation method '{hedgeMethod}'; only '{HedgeEstimationMethod.StaticFormationOls}' is allowed."),
                nameof(hedgeMethod));
        }
    }

    internal static ISpreadFormula CreateSpreadFormula(SpreadFormulaType formula) =>
        formula switch
        {
            SpreadFormulaType.LogPriceResidual => LogPriceResidualSpreadFormula.Instance,
            SpreadFormulaType.PriceLevelResidual => PriceLevelResidualSpreadFormula.Instance,
            SpreadFormulaType.PriceRatio => PriceRatioSpreadFormula.Instance,
            SpreadFormulaType.SimplePriceDifference => SimplePriceDifferenceSpreadFormula.Instance,
            _ => throw new ArgumentOutOfRangeException(nameof(formula), formula, "Unsupported spread formula type."),
        };

    internal static IZScoreEvaluator CreateZScoreEvaluator(
        ZScoreMethodType method,
        ReadOnlySpan<double> formationSpreadSeries) =>
        method switch
        {
            ZScoreMethodType.StrictlyLagged => StrictlyLaggedZScoreEvaluator.Instance,
            ZScoreMethodType.FormationStatic => new FormationStaticZScoreEvaluator(formationSpreadSeries),
            ZScoreMethodType.OuSScore => new OuSScoreZScoreEvaluator(formationSpreadSeries),
            _ => throw new ArgumentOutOfRangeException(nameof(method), method, "Unsupported Z-score method type."),
        };

    internal static int ResolveTradingDaysPerYear(AnnualizationMode mode, string? marketProfileId)
    {
        return mode switch
        {
            AnnualizationMode.Fixed252 => PairTradingDefaults.UsEquitiesTradingDaysPerYear,
            AnnualizationMode.MarketProfile => IsJpxTseProfile(marketProfileId)
                ? PairTradingDefaults.JpxTseTradingDaysPerYear
                : PairTradingDefaults.UsEquitiesTradingDaysPerYear,
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported annualization mode."),
        };
    }

    private static bool IsJpxTseProfile(string? marketProfileId)
    {
        if (string.IsNullOrWhiteSpace(marketProfileId))
        {
            return false;
        }

        string normalized = marketProfileId.Trim();
        return normalized.Equals("JP", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("TSE", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("JPX", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("JPX_TSE", StringComparison.OrdinalIgnoreCase);
    }
}
