#nullable enable

using System;
using System.Threading;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Initialization result for the 2-state scalar Kalman filter on formation-period data.
/// </summary>
public readonly record struct Kalman2StateInitResult(
    bool IsSuccess,
    double Alpha,
    double Beta,
    double P00,
    double P01,
    double P11,
    double ObservationVarianceR,
    double ProcessVarianceQ,
    HonestValue<double?> CalibrationStatus,
    string? FailureReason);

/// <summary>
/// Single-bar causal prediction, innovation Z-score, and Joseph-form update result.
/// </summary>
public readonly record struct Kalman2StateStepResult(
    bool IsSuccess,
    bool IsObservedUpdate,
    double Alpha,
    double Beta,
    double PredictionError,
    double InnovationVariance,
    HonestValue<double?> ZScore,
    bool IsDiverged,
    string? FailureReason);

/// <summary>
/// Result of formation-only deterministic Nelder-Mead MLE for Kalman (delta, r_scale) parameters.
/// </summary>
public readonly record struct Kalman2StateMleResult(
    bool Converged,
    double Delta,
    double RScale,
    double NegativeLogLikelihood,
    int Iterations,
    string? FailureReason);

/// <summary>
/// Zero-allocation 2-state scalar Kalman filter kernel for dynamic pair hedge estimation.
/// State vector theta_t = [alpha_t, beta_t]^T with observation model y_t = alpha_t + beta_t * x_t + eps_t.
/// Uses 6 scalar state/covariance fields, Joseph-form covariance updates with symmetrization,
/// strict causal 1-step-ahead innovation Z-scores, divergence guards, and optional formation-only Nelder-Mead MLE.
/// </summary>
public sealed class Kalman2StateKernel
{
    public const int MinFormationSamples = 3;
    public const double SxxRegularityTolerance = 1e-12;
    public const double MinResidualVariance = 1e-24;
    public const double MinInnovationVariance = 1e-15;
    public const double MaxAbsBeta = 1e6;
    public const double MaxTraceP = 1e12;

    public const int MleMaxIterations = 200;
    public const int MleCancellationCheckInterval = 16;
    public const double MleFunctionTolerance = 1e-8;
    public const double MleParameterTolerance = 1e-6;
    public const double MleMinLogDelta = -20.0;
    public const double MleMaxLogDelta = -1.0;
    public const double MleMinLogRScale = -6.0;
    public const double MleMaxLogRScale = 6.0;

    private const double NmAlpha = 1.0;
    private const double NmGamma = 2.0;
    private const double NmRho = 0.5;
    private const double NmSigma = 0.5;

    private double _alpha;
    private double _beta;
    private double _p00;
    private double _p01;
    private double _p11;
    private readonly double _r;
    private readonly double _q;
    private readonly bool _isInitialized;
    private bool _isDiverged;
    private string? _failureReason;

    private Kalman2StateKernel(
        bool isInitialized,
        double alpha,
        double beta,
        double p00,
        double p01,
        double p11,
        double r,
        double q,
        HonestValue<double?> calibrationStatus,
        string? failureReason)
    {
        _isInitialized = isInitialized;
        _alpha = alpha;
        _beta = beta;
        _p00 = p00;
        _p01 = p01;
        _p11 = p11;
        _r = r;
        _q = q;
        CalibrationStatus = calibrationStatus;
        _failureReason = failureReason;
        _isDiverged = !isInitialized;
    }

    public bool IsInitialized => _isInitialized;

    public bool IsDiverged => _isDiverged;

    public double Alpha => _alpha;

    public double Beta => _beta;

    public double P00 => _p00;

    public double P01 => _p01;

    public double P11 => _p11;

    public double ObservationVarianceR => _r;

    public double ProcessVarianceQ => _q;

    public HonestValue<double?> CalibrationStatus { get; }

    public string? FailureReason => _failureReason;

    /// <summary>
    /// Creates a new per-run <see cref="Kalman2StateKernel"/> instance from a previously computed initialization result.
    /// </summary>
    public static Kalman2StateKernel FromInitialization(Kalman2StateInitResult init)
    {
        return new Kalman2StateKernel(
            isInitialized: init.IsSuccess,
            alpha: init.Alpha,
            beta: init.Beta,
            p00: init.P00,
            p01: init.P01,
            p11: init.P11,
            r: init.ObservationVarianceR,
            q: init.ProcessVarianceQ,
            calibrationStatus: init.CalibrationStatus,
            failureReason: init.FailureReason);
    }

    /// <summary>
    /// Initializes the 2-state Kalman filter from formation-period OLS on [0 .. L - 1].
    /// Non-finite entries in <paramref name="formationY"/> or <paramref name="formationX"/> are treated as unobserved bars.
    /// </summary>
    public static Kalman2StateInitResult TryInitializeFromFormation(
        ReadOnlySpan<double> formationY,
        ReadOnlySpan<double> formationX,
        double delta = PairTradingDefaults.DefaultKalmanDelta,
        double? observationVarianceOverride = null,
        double? processVarianceOverride = null,
        bool useFormationMle = false,
        CancellationToken cancellationToken = default)
    {
        if (formationY.Length != formationX.Length)
        {
            throw new ArgumentException("Formation Y and X spans must have equal length.", nameof(formationX));
        }

        PairTradingDefaults.ValidateKalmanDelta(delta);
        PairTradingDefaults.ValidateKalmanVarianceOverrides(observationVarianceOverride, processVarianceOverride);
        cancellationToken.ThrowIfCancellationRequested();

        int length = formationY.Length;
        int validCount = 0;
        double sumX = 0.0;
        double sumY = 0.0;

        for (int i = 0; i < length; i++)
        {
            double y = formationY[i];
            double x = formationX[i];
            if (!double.IsFinite(y) || !double.IsFinite(x))
            {
                continue;
            }

            sumY += y;
            sumX += x;
            validCount++;
        }

        if (validCount < MinFormationSamples)
        {
            return CreateFailedInit(PairTradingReasonCodes.KalmanInitSingular);
        }

        double meanX = sumX / validCount;
        double meanY = sumY / validCount;
        double sxx = 0.0;
        double sxy = 0.0;

        for (int i = 0; i < length; i++)
        {
            double y = formationY[i];
            double x = formationX[i];
            if (!double.IsFinite(y) || !double.IsFinite(x))
            {
                continue;
            }

            double dx = x - meanX;
            double dy = y - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
        }

        double sxxFloor = SxxRegularityTolerance * Math.Max(1.0, validCount * meanX * meanX);
        if (!double.IsFinite(sxx) || !double.IsFinite(sxy) || sxx <= sxxFloor)
        {
            return CreateFailedInit(PairTradingReasonCodes.KalmanInitSingular);
        }

        double beta0 = sxy / sxx;
        double alpha0 = meanY - beta0 * meanX;
        if (!double.IsFinite(alpha0) || !double.IsFinite(beta0) || Math.Abs(beta0) > MaxAbsBeta)
        {
            return CreateFailedInit(PairTradingReasonCodes.KalmanInitSingular);
        }

        double ssr = 0.0;
        for (int i = 0; i < length; i++)
        {
            double y = formationY[i];
            double x = formationX[i];
            if (!double.IsFinite(y) || !double.IsFinite(x))
            {
                continue;
            }

            double residual = y - (alpha0 + beta0 * x);
            ssr += residual * residual;
        }

        double sigma2 = ssr / (validCount - 2);
        if (!double.IsFinite(sigma2) || sigma2 <= MinResidualVariance)
        {
            return CreateFailedInit(PairTradingReasonCodes.KalmanInitSingular);
        }

        // P0 = sigma2 * (X'X)^(-1) using numerically stable centered form.
        double p00 = sigma2 * (1.0 / validCount + (meanX * meanX) / sxx);
        double p01 = sigma2 * (-meanX / sxx);
        double p11 = sigma2 * (1.0 / sxx);
        double det0 = p00 * p11 - p01 * p01;
        double trace0 = p00 + p11;

        if (!double.IsFinite(p00) || !double.IsFinite(p01) || !double.IsFinite(p11)
            || !double.IsFinite(det0) || !double.IsFinite(trace0)
            || p00 <= 0.0 || p11 <= 0.0 || det0 <= 0.0 || trace0 > MaxTraceP)
        {
            return CreateFailedInit(PairTradingReasonCodes.KalmanInitSingular);
        }

        double resolvedR;
        double resolvedQ;
        HonestValue<double?> calibrationStatus;

        if (useFormationMle)
        {
            Kalman2StateMleResult mle = OptimizeFormationMle(
                formationY,
                formationX,
                alpha0,
                beta0,
                p00,
                p01,
                p11,
                sigma2,
                cancellationToken);

            if (!mle.Converged)
            {
                return CreateFailedInit(PairTradingReasonCodes.KalmanMleNonConvergent);
            }

            resolvedR = observationVarianceOverride ?? (mle.RScale * sigma2);
            resolvedQ = processVarianceOverride ?? (mle.Delta * resolvedR);
            calibrationStatus = observationVarianceOverride.HasValue || processVarianceOverride.HasValue
                ? HonestValue<double?>.Parameterized(resolvedQ, PairTradingReasonCodes.KalmanParameterizedQr)
                : HonestValue<double?>.Calculated(mle.Delta);
        }
        else
        {
            resolvedR = observationVarianceOverride ?? sigma2;
            // KalmanProcessVarianceOverride takes precedence over KalmanDelta: Q = q_override * I_2.
            resolvedQ = processVarianceOverride ?? (delta * resolvedR);
            calibrationStatus = HonestValue<double?>.Parameterized(
                resolvedQ,
                PairTradingReasonCodes.KalmanParameterizedQr);
        }

        if (!double.IsFinite(resolvedR) || resolvedR <= 0.0
            || !double.IsFinite(resolvedQ) || resolvedQ <= 0.0)
        {
            return CreateFailedInit(PairTradingReasonCodes.KalmanInitSingular);
        }

        return new Kalman2StateInitResult(
            IsSuccess: true,
            Alpha: alpha0,
            Beta: beta0,
            P00: p00,
            P01: p01,
            P11: p11,
            ObservationVarianceR: resolvedR,
            ProcessVarianceQ: resolvedQ,
            CalibrationStatus: calibrationStatus,
            FailureReason: null);
    }

    /// <summary>
    /// Advances the filter by one trading bar using strictly causal 1-step-ahead prediction error
    /// and Joseph-form covariance update with symmetrization.
    /// </summary>
    public Kalman2StateStepResult Step(double y, double x, bool isObserved)
    {
        if (!_isInitialized || _isDiverged)
        {
            string reason = _failureReason ?? PairTradingReasonCodes.KalmanStateDiverged;
            return new Kalman2StateStepResult(
                IsSuccess: false,
                IsObservedUpdate: false,
                Alpha: _alpha,
                Beta: _beta,
                PredictionError: double.NaN,
                InnovationVariance: double.NaN,
                ZScore: HonestValue<double?>.Unassessed(reason),
                IsDiverged: true,
                FailureReason: reason);
        }

        // 1. Predict: theta_{t|t-1} = theta_{t-1|t-1}, P_{t|t-1} = P_{t-1|t-1} + Q.
        double aPred = _alpha;
        double bPred = _beta;
        double p00Pred = _p00 + _q;
        double p01Pred = _p01;
        double p11Pred = _p11 + _q;

        // 2. Unobserved bar: skip observation update, keep increased uncertainty, guard tr(P) <= 1e12.
        if (!isObserved || !double.IsFinite(y) || !double.IsFinite(x))
        {
            double detPred = p00Pred * p11Pred - p01Pred * p01Pred;
            double tracePred = p00Pred + p11Pred;
            if (!double.IsFinite(p00Pred) || !double.IsFinite(p01Pred) || !double.IsFinite(p11Pred)
                || !double.IsFinite(detPred) || !double.IsFinite(tracePred)
                || p00Pred <= 0.0 || p11Pred <= 0.0 || detPred <= 0.0 || tracePred > MaxTraceP)
            {
                return MarkDiverged();
            }

            _p00 = p00Pred;
            _p01 = p01Pred;
            _p11 = p11Pred;

            return new Kalman2StateStepResult(
                IsSuccess: true,
                IsObservedUpdate: false,
                Alpha: _alpha,
                Beta: _beta,
                PredictionError: double.NaN,
                InnovationVariance: double.NaN,
                ZScore: HonestValue<double?>.Unassessed(PairTradingReasonCodes.MissingObservation),
                IsDiverged: false,
                FailureReason: null);
        }

        // 3. Strictly causal 1-step-ahead prediction error (BEFORE update).
        double e = y - (aPred + bPred * x);
        double s = p00Pred + 2.0 * x * p01Pred + x * x * p11Pred + _r;
        if (!double.IsFinite(e) || !double.IsFinite(s) || s <= MinInnovationVariance)
        {
            return MarkDiverged();
        }

        double z = e / Math.Sqrt(s);
        if (!double.IsFinite(z))
        {
            return MarkDiverged();
        }

        // 4. Joseph-form state/covariance update with symmetrization and divergence guard.
        if (!TryApplyJosephUpdate(
                aPred,
                bPred,
                p00Pred,
                p01Pred,
                p11Pred,
                x,
                e,
                s,
                _r,
                out double aNew,
                out double bNew,
                out double p00New,
                out double p01New,
                out double p11New))
        {
            return MarkDiverged();
        }

        _alpha = aNew;
        _beta = bNew;
        _p00 = p00New;
        _p01 = p01New;
        _p11 = p11New;

        return new Kalman2StateStepResult(
            IsSuccess: true,
            IsObservedUpdate: true,
            Alpha: aNew,
            Beta: bNew,
            PredictionError: e,
            InnovationVariance: s,
            ZScore: HonestValue<double?>.Calculated(z),
            IsDiverged: false,
            FailureReason: null);
    }

    /// <summary>
    /// Runs deterministic 2D Nelder-Mead optimization of the formation-period negative log-likelihood
    /// over phi = (ln(delta), ln(r_scale)) in [-20, -1] x [-6, 6].
    /// </summary>
    public static Kalman2StateMleResult OptimizeFormationMle(
        ReadOnlySpan<double> formationY,
        ReadOnlySpan<double> formationX,
        double alpha0,
        double beta0,
        double p00Init,
        double p01Init,
        double p11Init,
        double sigma2Formation,
        CancellationToken cancellationToken = default)
    {
        if (formationY.Length != formationX.Length)
        {
            throw new ArgumentException("Formation Y and X spans must have equal length.", nameof(formationX));
        }

        if (!double.IsFinite(sigma2Formation) || sigma2Formation <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sigma2Formation),
                sigma2Formation,
                "Formation residual variance must be finite and strictly positive.");
        }

        int length = formationY.Length;
        int burnIn = Math.Min(10, length / 5);

        double logDefaultDelta = Math.Log(PairTradingDefaults.DefaultKalmanDelta);
        SimplexVertex v0 = new(logDefaultDelta, 0.0, EvaluateNegativeLogLikelihood(
            formationY, formationX, burnIn, alpha0, beta0, p00Init, p01Init, p11Init, sigma2Formation,
            logDefaultDelta, 0.0));
        SimplexVertex v1 = new(logDefaultDelta + 1.0, 0.0, EvaluateNegativeLogLikelihood(
            formationY, formationX, burnIn, alpha0, beta0, p00Init, p01Init, p11Init, sigma2Formation,
            logDefaultDelta + 1.0, 0.0));
        SimplexVertex v2 = new(logDefaultDelta, 0.5, EvaluateNegativeLogLikelihood(
            formationY, formationX, burnIn, alpha0, beta0, p00Init, p01Init, p11Init, sigma2Formation,
            logDefaultDelta, 0.5));

        int iterations = 0;
        for (int iter = 0; iter < MleMaxIterations; iter++)
        {
            if ((iter % MleCancellationCheckInterval) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            SortThreeVertices(ref v0, ref v1, ref v2);

            if (!double.IsFinite(v0.Value))
            {
                return new Kalman2StateMleResult(
                    Converged: false,
                    Delta: double.NaN,
                    RScale: double.NaN,
                    NegativeLogLikelihood: double.PositiveInfinity,
                    Iterations: iter,
                    FailureReason: PairTradingReasonCodes.KalmanMleNonConvergent);
            }

            double fRange = v2.Value - v0.Value;
            double paramSpan = ComputeMaxInfNormSpan(v0, v1, v2);
            if (double.IsFinite(fRange) && fRange <= MleFunctionTolerance && paramSpan <= MleParameterTolerance)
            {
                double convergedDelta = Math.Exp(v0.LogDelta);
                double convergedRScale = Math.Exp(v0.LogRScale);
                if (double.IsFinite(convergedDelta) && double.IsFinite(convergedRScale)
                    && convergedDelta > 0.0 && convergedRScale > 0.0)
                {
                    return new Kalman2StateMleResult(
                        Converged: true,
                        Delta: convergedDelta,
                        RScale: convergedRScale,
                        NegativeLogLikelihood: v0.Value,
                        Iterations: iter,
                        FailureReason: null);
                }
            }

            iterations = iter + 1;

            // Centroid of the two best vertices (v0, v1).
            double c0 = 0.5 * (v0.LogDelta + v1.LogDelta);
            double c1 = 0.5 * (v0.LogRScale + v1.LogRScale);

            // Reflection.
            double r0 = c0 + NmAlpha * (c0 - v2.LogDelta);
            double r1 = c1 + NmAlpha * (c1 - v2.LogRScale);
            double fr = EvaluateNegativeLogLikelihood(
                formationY, formationX, burnIn, alpha0, beta0, p00Init, p01Init, p11Init, sigma2Formation, r0, r1);

            if (fr < v1.Value && fr >= v0.Value)
            {
                v2 = new SimplexVertex(r0, r1, fr);
                continue;
            }

            if (fr < v0.Value)
            {
                // Expansion.
                double e0 = c0 + NmGamma * (r0 - c0);
                double e1 = c1 + NmGamma * (r1 - c1);
                double fe = EvaluateNegativeLogLikelihood(
                    formationY, formationX, burnIn, alpha0, beta0, p00Init, p01Init, p11Init, sigma2Formation, e0, e1);
                v2 = fe < fr
                    ? new SimplexVertex(e0, e1, fe)
                    : new SimplexVertex(r0, r1, fr);
                continue;
            }

            // Contraction (outside if fr < v2.Value, otherwise inside).
            bool contracted = false;
            if (fr < v2.Value)
            {
                double oc0 = c0 + NmRho * (r0 - c0);
                double oc1 = c1 + NmRho * (r1 - c1);
                double foc = EvaluateNegativeLogLikelihood(
                    formationY, formationX, burnIn, alpha0, beta0, p00Init, p01Init, p11Init, sigma2Formation, oc0, oc1);
                if (foc <= fr)
                {
                    v2 = new SimplexVertex(oc0, oc1, foc);
                    contracted = true;
                }
            }
            else
            {
                double ic0 = c0 + NmRho * (v2.LogDelta - c0);
                double ic1 = c1 + NmRho * (v2.LogRScale - c1);
                double fic = EvaluateNegativeLogLikelihood(
                    formationY, formationX, burnIn, alpha0, beta0, p00Init, p01Init, p11Init, sigma2Formation, ic0, ic1);
                if (fic < v2.Value)
                {
                    v2 = new SimplexVertex(ic0, ic1, fic);
                    contracted = true;
                }
            }

            if (!contracted)
            {
                // Shrink toward v0.
                double s10 = v0.LogDelta + NmSigma * (v1.LogDelta - v0.LogDelta);
                double s11 = v0.LogRScale + NmSigma * (v1.LogRScale - v0.LogRScale);
                double fs1 = EvaluateNegativeLogLikelihood(
                    formationY, formationX, burnIn, alpha0, beta0, p00Init, p01Init, p11Init, sigma2Formation, s10, s11);
                v1 = new SimplexVertex(s10, s11, fs1);

                double s20 = v0.LogDelta + NmSigma * (v2.LogDelta - v0.LogDelta);
                double s21 = v0.LogRScale + NmSigma * (v2.LogRScale - v0.LogRScale);
                double fs2 = EvaluateNegativeLogLikelihood(
                    formationY, formationX, burnIn, alpha0, beta0, p00Init, p01Init, p11Init, sigma2Formation, s20, s21);
                v2 = new SimplexVertex(s20, s21, fs2);
            }
        }

        // Final convergence check after last iteration.
        SortThreeVertices(ref v0, ref v1, ref v2);
        if (double.IsFinite(v0.Value)
            && double.IsFinite(v2.Value)
            && (v2.Value - v0.Value) <= MleFunctionTolerance
            && ComputeMaxInfNormSpan(v0, v1, v2) <= MleParameterTolerance)
        {
            double convergedDelta = Math.Exp(v0.LogDelta);
            double convergedRScale = Math.Exp(v0.LogRScale);
            if (double.IsFinite(convergedDelta) && double.IsFinite(convergedRScale)
                && convergedDelta > 0.0 && convergedRScale > 0.0)
            {
                return new Kalman2StateMleResult(
                    Converged: true,
                    Delta: convergedDelta,
                    RScale: convergedRScale,
                    NegativeLogLikelihood: v0.Value,
                    Iterations: iterations,
                    FailureReason: null);
            }
        }

        return new Kalman2StateMleResult(
            Converged: false,
            Delta: double.NaN,
            RScale: double.NaN,
            NegativeLogLikelihood: double.IsFinite(v0.Value) ? v0.Value : double.PositiveInfinity,
            Iterations: iterations,
            FailureReason: PairTradingReasonCodes.KalmanMleNonConvergent);
    }

    private static double EvaluateNegativeLogLikelihood(
        ReadOnlySpan<double> formationY,
        ReadOnlySpan<double> formationX,
        int burnIn,
        double alpha0,
        double beta0,
        double p00Init,
        double p01Init,
        double p11Init,
        double sigma2Formation,
        double logDelta,
        double logRScale)
    {
        if (!double.IsFinite(logDelta) || !double.IsFinite(logRScale)
            || logDelta < MleMinLogDelta || logDelta > MleMaxLogDelta
            || logRScale < MleMinLogRScale || logRScale > MleMaxLogRScale)
        {
            return double.PositiveInfinity;
        }

        double delta = Math.Exp(logDelta);
        double r = Math.Exp(logRScale) * sigma2Formation;
        double q = delta * r;
        if (!double.IsFinite(r) || r <= 0.0 || !double.IsFinite(q) || q <= 0.0)
        {
            return double.PositiveInfinity;
        }

        double a = alpha0;
        double b = beta0;
        double p00 = p00Init;
        double p01 = p01Init;
        double p11 = p11Init;

        double sumNll = 0.0;
        int scoredCount = 0;

        for (int t = 0; t < formationY.Length; t++)
        {
            double p00Pred = p00 + q;
            double p01Pred = p01;
            double p11Pred = p11 + q;

            double y = formationY[t];
            double x = formationX[t];
            if (!double.IsFinite(y) || !double.IsFinite(x))
            {
                double detPred = p00Pred * p11Pred - p01Pred * p01Pred;
                double tracePred = p00Pred + p11Pred;
                if (!double.IsFinite(detPred) || detPred <= 0.0 || p00Pred <= 0.0 || p11Pred <= 0.0 || tracePred > MaxTraceP)
                {
                    return double.PositiveInfinity;
                }

                p00 = p00Pred;
                p01 = p01Pred;
                p11 = p11Pred;
                continue;
            }

            double e = y - (a + b * x);
            double s = p00Pred + 2.0 * x * p01Pred + x * x * p11Pred + r;
            if (!double.IsFinite(e) || !double.IsFinite(s) || s <= MinInnovationVariance)
            {
                return double.PositiveInfinity;
            }

            if (t >= burnIn)
            {
                double term = Math.Log(s) + (e * e) / s;
                if (!double.IsFinite(term))
                {
                    return double.PositiveInfinity;
                }

                sumNll += term;
                scoredCount++;
            }

            if (!TryApplyJosephUpdate(
                    a,
                    b,
                    p00Pred,
                    p01Pred,
                    p11Pred,
                    x,
                    e,
                    s,
                    r,
                    out double aNew,
                    out double bNew,
                    out double p00New,
                    out double p01New,
                    out double p11New))
            {
                return double.PositiveInfinity;
            }

            a = aNew;
            b = bNew;
            p00 = p00New;
            p01 = p01New;
            p11 = p11New;
        }

        if (scoredCount == 0)
        {
            return double.PositiveInfinity;
        }

        double nll = 0.5 * sumNll;
        return double.IsFinite(nll) ? nll : double.PositiveInfinity;
    }

    private static bool TryApplyJosephUpdate(
        double aPred,
        double bPred,
        double p00Pred,
        double p01Pred,
        double p11Pred,
        double x,
        double e,
        double s,
        double r,
        out double aNew,
        out double bNew,
        out double p00New,
        out double p01New,
        out double p11New)
    {
        double k0 = (p00Pred + x * p01Pred) / s;
        double k1 = (p01Pred + x * p11Pred) / s;
        aNew = aPred + k0 * e;
        bNew = bPred + k1 * e;

        double m00 = 1.0 - k0;
        double m01 = -k0 * x;
        double m10 = -k1;
        double m11 = 1.0 - k1 * x;

        double t00 = m00 * p00Pred + m01 * p01Pred;
        double t01 = m00 * p01Pred + m01 * p11Pred;
        double t10 = m10 * p00Pred + m11 * p01Pred;
        double t11 = m10 * p01Pred + m11 * p11Pred;

        double p00Tilde = t00 * m00 + t01 * m01 + r * k0 * k0;
        double p01Tilde = t00 * m10 + t01 * m11 + r * k0 * k1;
        double p10Tilde = t10 * m00 + t11 * m01 + r * k1 * k0;
        double p11Tilde = t10 * m10 + t11 * m11 + r * k1 * k1;

        p00New = p00Tilde;
        p01New = 0.5 * (p01Tilde + p10Tilde);
        p11New = p11Tilde;

        double det = p00New * p11New - p01New * p01New;
        double trace = p00New + p11New;
        return double.IsFinite(aNew)
            && double.IsFinite(bNew)
            && double.IsFinite(p00New)
            && double.IsFinite(p01New)
            && double.IsFinite(p11New)
            && double.IsFinite(det)
            && double.IsFinite(trace)
            && p00New > 0.0
            && p11New > 0.0
            && det > 0.0
            && Math.Abs(bNew) <= MaxAbsBeta
            && trace <= MaxTraceP;
    }

    private static void SortThreeVertices(ref SimplexVertex v0, ref SimplexVertex v1, ref SimplexVertex v2)
    {
        if (v1.Value < v0.Value)
        {
            (v0, v1) = (v1, v0);
        }

        if (v2.Value < v1.Value)
        {
            (v1, v2) = (v2, v1);
        }

        if (v1.Value < v0.Value)
        {
            (v0, v1) = (v1, v0);
        }
    }

    private static double ComputeMaxInfNormSpan(SimplexVertex v0, SimplexVertex v1, SimplexVertex v2)
    {
        double d01 = Math.Max(Math.Abs(v1.LogDelta - v0.LogDelta), Math.Abs(v1.LogRScale - v0.LogRScale));
        double d02 = Math.Max(Math.Abs(v2.LogDelta - v0.LogDelta), Math.Abs(v2.LogRScale - v0.LogRScale));
        double d12 = Math.Max(Math.Abs(v2.LogDelta - v1.LogDelta), Math.Abs(v2.LogRScale - v1.LogRScale));
        return Math.Max(d01, Math.Max(d02, d12));
    }

    private static Kalman2StateInitResult CreateFailedInit(string reason)
    {
        return new Kalman2StateInitResult(
            IsSuccess: false,
            Alpha: double.NaN,
            Beta: double.NaN,
            P00: double.NaN,
            P01: double.NaN,
            P11: double.NaN,
            ObservationVarianceR: double.NaN,
            ProcessVarianceQ: double.NaN,
            CalibrationStatus: HonestValue<double?>.Unassessed(reason),
            FailureReason: reason);
    }

    private Kalman2StateStepResult MarkDiverged()
    {
        _isDiverged = true;
        _failureReason = PairTradingReasonCodes.KalmanStateDiverged;
        return new Kalman2StateStepResult(
            IsSuccess: false,
            IsObservedUpdate: false,
            Alpha: _alpha,
            Beta: _beta,
            PredictionError: double.NaN,
            InnovationVariance: double.NaN,
            ZScore: HonestValue<double?>.Unassessed(PairTradingReasonCodes.KalmanStateDiverged),
            IsDiverged: true,
            FailureReason: PairTradingReasonCodes.KalmanStateDiverged);
    }

    private readonly record struct SimplexVertex(double LogDelta, double LogRScale, double Value);
}
