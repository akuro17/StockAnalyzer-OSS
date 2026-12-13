#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Per-bar output produced by a per-run <see cref="IPairHedgeEstimator"/> instance.
/// </summary>
public readonly record struct HedgeEstimateResult(
    bool IsValid,
    double Intercept,
    double HedgeRatio,
    HonestValue<double?>? DirectZScore,
    double? DirectSpread,
    double? DirectStdDev,
    bool HasDataFault,
    string? FailureReason);

/// <summary>
/// Per-run hedge ratio estimator abstraction. Implementations MUST be instantiated per backtest run
/// and NEVER registered as DI singletons.
/// </summary>
internal interface IPairHedgeEstimator
{
    HedgeEstimationMethod Method { get; }

    bool IsDynamic { get; }

    bool EntryGateAllowed { get; }

    HonestValue<double?> CalibrationStatus { get; }

    string? InitializationWarning { get; }

    HedgeEstimateResult EvaluateBar(
        int barIndex,
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        ISpreadFormula spreadFormula);
}

/// <summary>
/// Static formation-period OLS hedge estimator (Phase 1 default behavior).
/// </summary>
internal sealed class StaticFormationOlsHedgeEstimator : IPairHedgeEstimator
{
    private readonly double _intercept;
    private readonly double _hedgeRatio;

    internal StaticFormationOlsHedgeEstimator(double intercept, double hedgeRatio)
    {
        _intercept = intercept;
        _hedgeRatio = hedgeRatio;
    }

    public HedgeEstimationMethod Method => HedgeEstimationMethod.StaticFormationOls;

    public bool IsDynamic => false;

    public bool EntryGateAllowed => true;

    public HonestValue<double?> CalibrationStatus => HonestValue<double?>.Calculated(_hedgeRatio);

    public string? InitializationWarning => null;

    public HedgeEstimateResult EvaluateBar(
        int barIndex,
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        ISpreadFormula spreadFormula)
    {
        return new HedgeEstimateResult(
            IsValid: true,
            Intercept: _intercept,
            HedgeRatio: _hedgeRatio,
            DirectZScore: null,
            DirectSpread: null,
            DirectStdDev: null,
            HasDataFault: false,
            FailureReason: null);
    }
}

/// <summary>
/// Per-run 2-state scalar Kalman filter hedge estimator wrapping <see cref="Kalman2StateKernel"/>.
/// </summary>
internal sealed class Kalman2StateHedgeEstimator : IPairHedgeEstimator
{
    private readonly Kalman2StateKernel _kernel;

    internal Kalman2StateHedgeEstimator(Kalman2StateInitResult initResult)
    {
        _kernel = Kalman2StateKernel.FromInitialization(initResult);
        EntryGateAllowed = initResult.IsSuccess;
        InitializationWarning = initResult.IsSuccess ? null : initResult.FailureReason;
    }

    public HedgeEstimationMethod Method => HedgeEstimationMethod.KalmanFilter2State;

    public bool IsDynamic => true;

    public bool EntryGateAllowed { get; }

    public HonestValue<double?> CalibrationStatus => _kernel.CalibrationStatus;

    public string? InitializationWarning { get; }

    public HedgeEstimateResult EvaluateBar(
        int barIndex,
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        ISpreadFormula spreadFormula)
    {
        if (!_kernel.IsInitialized)
        {
            string reason = InitializationWarning ?? PairTradingReasonCodes.KalmanInitSingular;
            return new HedgeEstimateResult(
                IsValid: false,
                Intercept: double.NaN,
                HedgeRatio: double.NaN,
                DirectZScore: HonestValue<double?>.Unassessed(reason),
                DirectSpread: null,
                DirectStdDev: null,
                HasDataFault: false,
                FailureReason: reason);
        }

        DualPriceBar barY = barsY[barIndex];
        DualPriceBar barX = barsX[barIndex];
        double ty = double.NaN;
        double tx = double.NaN;
        bool isObserved = barY.IsObserved
                          && barX.IsObserved
                          && spreadFormula.TryTransformForRegression(
                              barY.ForwardAdjustedClose,
                              barX.ForwardAdjustedClose,
                              out ty,
                              out tx);

        Kalman2StateStepResult step = _kernel.Step(ty, tx, isObserved);
        if (step.IsDiverged)
        {
            return new HedgeEstimateResult(
                IsValid: false,
                Intercept: step.Alpha,
                HedgeRatio: step.Beta,
                DirectZScore: step.ZScore,
                DirectSpread: null,
                DirectStdDev: null,
                HasDataFault: true,
                FailureReason: step.FailureReason ?? PairTradingReasonCodes.KalmanStateDiverged);
        }

        if (!step.IsObservedUpdate)
        {
            return new HedgeEstimateResult(
                IsValid: false,
                Intercept: step.Alpha,
                HedgeRatio: step.Beta,
                DirectZScore: step.ZScore,
                DirectSpread: null,
                DirectStdDev: null,
                HasDataFault: false,
                FailureReason: PairTradingReasonCodes.MissingObservation);
        }

        double stdDev = Math.Sqrt(step.InnovationVariance);
        return new HedgeEstimateResult(
            IsValid: true,
            Intercept: step.Alpha,
            HedgeRatio: step.Beta,
            DirectZScore: step.ZScore,
            DirectSpread: step.PredictionError,
            DirectStdDev: stdDev,
            HasDataFault: false,
            FailureReason: null);
    }
}

/// <summary>
/// Strictly causal lagged rolling OLS hedge estimator over window [t - W_beta .. t - 1]
/// using only genuinely observed bars on both legs (LOCF bars excluded).
/// </summary>
public sealed class RollingOlsHedgeEstimator : IPairHedgeEstimator
{
    private const double SxxRegularityTolerance = 1e-12;
    private readonly int _window;
    private readonly int _minRequiredObserved;

    public RollingOlsHedgeEstimator(int window)
    {
        PairTradingDefaults.ValidateRollingHedgeWindow(window);
        _window = window;
        _minRequiredObserved = Math.Max(
            PairTradingDefaults.MinRollingHedgeWindow,
            (int)Math.Ceiling(0.95 * window));
    }

    public HedgeEstimationMethod Method => HedgeEstimationMethod.RollingOls;

    public bool IsDynamic => true;

    public bool EntryGateAllowed => true;

    public HonestValue<double?> CalibrationStatus => HonestValue<double?>.Calculated(_window);

    public string? InitializationWarning => null;

    public HedgeEstimateResult EvaluateBar(
        int barIndex,
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        SpreadFormulaType formulaType = SpreadFormulaType.LogPriceResidual)
    {
        return EvaluateBarInternal(barIndex, barsY, barsX, PairSpreadZScoreFactory.CreateSpreadFormula(formulaType));
    }

    HedgeEstimateResult IPairHedgeEstimator.EvaluateBar(
        int barIndex,
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        ISpreadFormula spreadFormula) => EvaluateBarInternal(barIndex, barsY, barsX, spreadFormula);

    private HedgeEstimateResult EvaluateBarInternal(
        int barIndex,
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        ISpreadFormula spreadFormula)
    {
        ArgumentNullException.ThrowIfNull(barsY);
        ArgumentNullException.ThrowIfNull(barsX);
        if (barsY.Count != barsX.Count)
        {
            throw new ArgumentException("Bar lists Y and X must have equal length.", nameof(barsX));
        }

        if (barIndex < 0 || barIndex > barsY.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(barIndex), barIndex, "Bar index is out of range.");
        }

        if (barIndex < _window)
        {
            return CreateFailed(PairTradingReasonCodes.InsufficientRollingWindow);
        }

        int start = barIndex - _window;
        int validCount = 0;
        double sumX = 0.0;
        double sumY = 0.0;

        for (int i = start; i < barIndex; i++)
        {
            DualPriceBar barY = barsY[i];
            DualPriceBar barX = barsX[i];
            if (!barY.IsObserved || !barX.IsObserved)
            {
                continue;
            }

            if (!spreadFormula.TryTransformForRegression(
                    barY.ForwardAdjustedClose,
                    barX.ForwardAdjustedClose,
                    out double ty,
                    out double tx))
            {
                continue;
            }

            sumY += ty;
            sumX += tx;
            validCount++;
        }

        if (validCount < _minRequiredObserved)
        {
            return CreateFailed(PairTradingReasonCodes.InsufficientRollingWindow);
        }

        double meanX = sumX / validCount;
        double meanY = sumY / validCount;
        double sxx = 0.0;
        double sxy = 0.0;

        for (int i = start; i < barIndex; i++)
        {
            DualPriceBar barY = barsY[i];
            DualPriceBar barX = barsX[i];
            if (!barY.IsObserved || !barX.IsObserved)
            {
                continue;
            }

            if (!spreadFormula.TryTransformForRegression(
                    barY.ForwardAdjustedClose,
                    barX.ForwardAdjustedClose,
                    out double ty,
                    out double tx))
            {
                continue;
            }

            double dx = tx - meanX;
            double dy = ty - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
        }

        double sxxFloor = SxxRegularityTolerance * Math.Max(1.0, validCount * meanX * meanX);
        if (!double.IsFinite(sxx) || !double.IsFinite(sxy) || sxx <= sxxFloor)
        {
            return CreateFailed(PairTradingReasonCodes.SingularRollingWindow);
        }

        double beta = sxy / sxx;
        double alpha = meanY - beta * meanX;
        if (!double.IsFinite(beta) || !double.IsFinite(alpha))
        {
            return CreateFailed(PairTradingReasonCodes.SingularRollingWindow);
        }

        return new HedgeEstimateResult(
            IsValid: true,
            Intercept: alpha,
            HedgeRatio: beta,
            DirectZScore: null,
            DirectSpread: null,
            DirectStdDev: null,
            HasDataFault: false,
            FailureReason: null);
    }

    private static HedgeEstimateResult CreateFailed(string reason)
    {
        return new HedgeEstimateResult(
            IsValid: false,
            Intercept: double.NaN,
            HedgeRatio: double.NaN,
            DirectZScore: null,
            DirectSpread: null,
            DirectStdDev: null,
            HasDataFault: false,
            FailureReason: reason);
    }
}

/// <summary>
/// Strictly causal lagged rolling Total Least Squares (TLS) hedge estimator over window [t - W_beta .. t - 1]
/// using only genuinely observed bars on both legs (LOCF bars excluded) and pooled scratch buffers.
/// </summary>
public sealed class RollingTlsHedgeEstimator : IPairHedgeEstimator
{
    private const double SxxRegularityTolerance = 1e-12;
    private readonly int _window;
    private readonly int _minRequiredObserved;

    public RollingTlsHedgeEstimator(int window)
    {
        PairTradingDefaults.ValidateRollingHedgeWindow(window);
        _window = window;
        _minRequiredObserved = Math.Max(
            PairTradingDefaults.MinRollingHedgeWindow,
            (int)Math.Ceiling(0.95 * window));
    }

    public HedgeEstimationMethod Method => HedgeEstimationMethod.RollingTls;

    public bool IsDynamic => true;

    public bool EntryGateAllowed => true;

    public HonestValue<double?> CalibrationStatus => HonestValue<double?>.Calculated(_window);

    public string? InitializationWarning => null;

    public HedgeEstimateResult EvaluateBar(
        int barIndex,
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        SpreadFormulaType formulaType = SpreadFormulaType.LogPriceResidual)
    {
        return EvaluateBarInternal(barIndex, barsY, barsX, PairSpreadZScoreFactory.CreateSpreadFormula(formulaType));
    }

    HedgeEstimateResult IPairHedgeEstimator.EvaluateBar(
        int barIndex,
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        ISpreadFormula spreadFormula) => EvaluateBarInternal(barIndex, barsY, barsX, spreadFormula);

    private HedgeEstimateResult EvaluateBarInternal(
        int barIndex,
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        ISpreadFormula spreadFormula)
    {
        ArgumentNullException.ThrowIfNull(barsY);
        ArgumentNullException.ThrowIfNull(barsX);
        if (barsY.Count != barsX.Count)
        {
            throw new ArgumentException("Bar lists Y and X must have equal length.", nameof(barsX));
        }

        if (barIndex < 0 || barIndex > barsY.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(barIndex), barIndex, "Bar index is out of range.");
        }

        if (barIndex < _window)
        {
            return CreateFailed(PairTradingReasonCodes.InsufficientRollingWindow);
        }

        int start = barIndex - _window;
        int validCount = 0;
        double sumX = 0.0;
        double sumY = 0.0;

        for (int i = start; i < barIndex; i++)
        {
            DualPriceBar barY = barsY[i];
            DualPriceBar barX = barsX[i];
            if (!barY.IsObserved || !barX.IsObserved)
            {
                continue;
            }

            if (!spreadFormula.TryTransformForRegression(
                    barY.ForwardAdjustedClose,
                    barX.ForwardAdjustedClose,
                    out double ty,
                    out double tx))
            {
                continue;
            }

            sumY += ty;
            sumX += tx;
            validCount++;
        }

        if (validCount < _minRequiredObserved)
        {
            return CreateFailed(PairTradingReasonCodes.InsufficientRollingWindow);
        }

        double meanX = sumX / validCount;
        double meanY = sumY / validCount;
        double sxx = 0.0;
        double syy = 0.0;
        double sxy = 0.0;

        for (int i = start; i < barIndex; i++)
        {
            DualPriceBar barY = barsY[i];
            DualPriceBar barX = barsX[i];
            if (!barY.IsObserved || !barX.IsObserved)
            {
                continue;
            }

            if (!spreadFormula.TryTransformForRegression(
                    barY.ForwardAdjustedClose,
                    barX.ForwardAdjustedClose,
                    out double ty,
                    out double tx))
            {
                continue;
            }

            double dx = tx - meanX;
            double dy = ty - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        double sxxFloor = SxxRegularityTolerance * Math.Max(1.0, validCount * meanX * meanX);
        if (!double.IsFinite(sxx) || !double.IsFinite(syy) || !double.IsFinite(sxy) || sxx <= sxxFloor)
        {
            return CreateFailed(PairTradingReasonCodes.SingularRollingWindow);
        }

        if (!TrySolveScalarTls(meanX, meanY, sxx, syy, sxy, validCount, out double alpha, out double beta))
        {
            return CreateFailed(PairTradingReasonCodes.SingularRollingWindow);
        }

        return new HedgeEstimateResult(
            IsValid: true,
            Intercept: alpha,
            HedgeRatio: beta,
            DirectZScore: null,
            DirectSpread: null,
            DirectStdDev: null,
            HasDataFault: false,
            FailureReason: null);
    }

    private static bool TrySolveScalarTls(
        double meanX,
        double meanY,
        double sxx,
        double syy,
        double sxy,
        int n,
        out double intercept,
        out double hedgeRatio)
    {
        intercept = double.NaN;
        hedgeRatio = double.NaN;

        if (IsNearZeroVariance(sxx, meanX, n) || IsNearZeroVariance(syy, meanY, n))
        {
            return false;
        }

        double scale = Math.Sqrt(sxx) * Math.Sqrt(syy);
        if (!double.IsFinite(scale) || Math.Abs(sxy) <= SmallMatrixMath.RankTolerance * scale)
        {
            return false;
        }

        // Exact sign-branched hypot formulation matching TlsRegressionKernel.Fit.
        double diff = syy - sxx;
        double hypot = double.Hypot(diff, 2.0 * sxy);
        double beta = diff >= 0.0
            ? (diff + hypot) / (2.0 * sxy)
            : (2.0 * sxy) / (hypot - diff);
        double alpha = meanY - (beta * meanX);

        if (!double.IsFinite(beta) || !double.IsFinite(alpha))
        {
            return false;
        }

        intercept = alpha;
        hedgeRatio = beta;
        return true;
    }

    private static bool IsNearZeroVariance(double sumSq, double mean, int n)
    {
        if (!double.IsFinite(sumSq) || sumSq <= 0.0)
        {
            return true;
        }

        double stdScale = Math.Sqrt(sumSq);
        double relFloor = SmallMatrixMath.RankTolerance * Math.Max(1.0, Math.Abs(mean) * Math.Sqrt(n));
        return !double.IsFinite(stdScale) || stdScale <= relFloor;
    }

    private static HedgeEstimateResult CreateFailed(string reason)
    {
        return new HedgeEstimateResult(
            IsValid: false,
            Intercept: double.NaN,
            HedgeRatio: double.NaN,
            DirectZScore: null,
            DirectSpread: null,
            DirectStdDev: null,
            HasDataFault: false,
            FailureReason: reason);
    }
}

/// <summary>
/// Factory for creating per-run hedge estimators and calibrating formation-period Kalman initialization.
/// </summary>
internal static class PairHedgeEstimatorFactory
{
    internal static Kalman2StateInitResult InitializeKalmanOnFormation(
        IReadOnlyList<DualPriceBar> barsY,
        IReadOnlyList<DualPriceBar> barsX,
        int formationEndIndex,
        ISpreadFormula spreadFormula,
        HedgeModelOptions options,
        CancellationToken cancellationToken)
    {
        int length = formationEndIndex + 1;
        double[]? bufferY = null;
        double[]? bufferX = null;
        try
        {
            bufferY = ArrayPool<double>.Shared.Rent(length);
            bufferX = ArrayPool<double>.Shared.Rent(length);
            for (int i = 0; i < length; i++)
            {
                DualPriceBar barY = barsY[i];
                DualPriceBar barX = barsX[i];
                if (barY.IsObserved
                    && barX.IsObserved
                    && spreadFormula.TryTransformForRegression(
                        barY.ForwardAdjustedClose,
                        barX.ForwardAdjustedClose,
                        out double ty,
                        out double tx))
                {
                    bufferY[i] = ty;
                    bufferX[i] = tx;
                }
                else
                {
                    bufferY[i] = double.NaN;
                    bufferX[i] = double.NaN;
                }
            }

            return Kalman2StateKernel.TryInitializeFromFormation(
                bufferY.AsSpan(0, length),
                bufferX.AsSpan(0, length),
                delta: options.KalmanDelta,
                observationVarianceOverride: options.KalmanObservationVarianceOverride,
                processVarianceOverride: options.KalmanProcessVarianceOverride,
                useFormationMle: options.UseFormationMle,
                cancellationToken: cancellationToken);
        }
        finally
        {
            if (bufferY is not null)
            {
                ArrayPool<double>.Shared.Return(bufferY);
            }

            if (bufferX is not null)
            {
                ArrayPool<double>.Shared.Return(bufferX);
            }
        }
    }

    internal static IPairHedgeEstimator? CreatePerRunEstimator(
        HedgeModelOptions? options,
        Kalman2StateInitResult? kalmanInitResult)
    {
        HedgeEstimationMethod method = options?.Method ?? HedgeEstimationMethod.StaticFormationOls;
        return method switch
        {
            HedgeEstimationMethod.StaticFormationOls => null,
            HedgeEstimationMethod.KalmanFilter2State =>
                new Kalman2StateHedgeEstimator(
                    kalmanInitResult ?? throw new InvalidOperationException("Kalman initialization result is required.")),
            HedgeEstimationMethod.RollingOls =>
                new RollingOlsHedgeEstimator(options?.RollingWindow ?? PairTradingDefaults.DefaultRollingHedgeWindow),
            HedgeEstimationMethod.RollingTls =>
                new RollingTlsHedgeEstimator(options?.RollingWindow ?? PairTradingDefaults.DefaultRollingHedgeWindow),
            _ => throw new ArgumentOutOfRangeException(nameof(options), method, "Unsupported hedge estimation method."),
        };
    }
}
