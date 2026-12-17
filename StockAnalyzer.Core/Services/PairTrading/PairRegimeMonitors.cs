#nullable enable

using System;
using System.Buffers;
using System.Collections.Immutable;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Per-bar evaluation snapshot returned by <see cref="PairRegimeMonitorSet.ObserveBar"/>.
/// </summary>
internal readonly record struct RegimeMonitorEvaluation(
    bool IsRegimeBroken,
    bool BetaDriftTriggered,
    bool RollingEgTriggered,
    bool RollingOuTriggered,
    int BetaDriftConsecutiveCount,
    int RollingEgConsecutiveCount,
    int RollingOuConsecutiveCount,
    PairRegimeObservationStatus BetaDriftStatus,
    PairRegimeObservationStatus RollingEgStatus,
    PairRegimeObservationStatus RollingOuStatus);

/// <summary>
/// Per-run independent stateful regime-break monitor set for opt-in backtest monitors:
/// BETA_DRIFT_BREACH, ROLLING_EG_PVALUE_BREACH, and ROLLING_OU_UNIT_ROOT.
/// Must be instantiated fresh per backtest run (never registered as a DI singleton).
/// </summary>
internal sealed class PairRegimeMonitorSet
{
    internal const string BetaDriftBreachTrigger = "BETA_DRIFT_BREACH";
    internal const string RollingEgPValueBreachTrigger = "ROLLING_EG_PVALUE_BREACH";
    internal const string RollingOuUnitRootTrigger = "ROLLING_OU_UNIT_ROOT";

    private const double FormationBetaZeroTolerance = 1e-12;

    private readonly RegimeMonitorOptions _options;
    private readonly InformationCriterionMode _egCriterion;
    private readonly DeterministicTrendMode _egTrendMode;

    private readonly double[]? _egRingY;
    private readonly double[]? _egRingX;
    private int _egHead;
    private int _egCount;

    private readonly double[]? _ouRingSpread;
    private int _ouHead;
    private int _ouCount;

    private int _betaDriftConsecutiveCount;
    private int _rollingEgConsecutiveCount;
    private int _rollingOuConsecutiveCount;

    private bool _betaDriftTriggered;
    private bool _rollingEgTriggered;
    private bool _rollingOuTriggered;

    /// <summary>
    /// Creates a new per-run monitor set validated against <see cref="PairTradingDefaults"/> bounds.
    /// </summary>
    internal PairRegimeMonitorSet(
        RegimeMonitorOptions? options,
        InformationCriterionMode egCriterion = InformationCriterionMode.Aic,
        DeterministicTrendMode egTrendMode = DeterministicTrendMode.Constant)
    {
        if (!Enum.IsDefined(egCriterion))
        {
            throw new ArgumentOutOfRangeException(
                nameof(egCriterion),
                egCriterion,
                "Unsupported information criterion mode.");
        }

        if (!Enum.IsDefined(egTrendMode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(egTrendMode),
                egTrendMode,
                "Unsupported deterministic trend mode.");
        }

        _options = options ?? new RegimeMonitorOptions();
        _egCriterion = egCriterion;
        _egTrendMode = egTrendMode;

        PairTradingDefaults.ValidateRegimeDebounceDays(_options.DebounceDays);

        if (_options.EnableBetaDriftMonitor)
        {
            PairTradingDefaults.ValidateBetaDriftThreshold(_options.BetaDriftThreshold);
        }

        if (_options.EnableRollingEgMonitor)
        {
            PairTradingDefaults.ValidateRollingEgParameters(
                _options.RollingEgWindow,
                _options.RollingEgPValueThreshold);
            _egRingY = new double[_options.RollingEgWindow];
            _egRingX = new double[_options.RollingEgWindow];
        }

        if (_options.EnableRollingOuMonitor)
        {
            PairTradingDefaults.ValidateRollingOuWindow(_options.RollingOuWindow);
            _ouRingSpread = new double[_options.RollingOuWindow];
        }
    }

    /// <summary>
    /// Gets whether at least one opt-in regime monitor is enabled.
    /// </summary>
    internal bool HasAnyEnabledMonitor =>
        _options.EnableBetaDriftMonitor
        || _options.EnableRollingEgMonitor
        || _options.EnableRollingOuMonitor;

    /// <summary>
    /// Gets whether any enabled monitor has reached the debounce threshold.
    /// </summary>
    internal bool IsRegimeBroken =>
        _betaDriftTriggered || _rollingEgTriggered || _rollingOuTriggered;

    /// <summary>
    /// Gets the current consecutive breach count for the beta-drift monitor.
    /// </summary>
    internal int BetaDriftConsecutiveCount => _betaDriftConsecutiveCount;

    /// <summary>
    /// Gets the current consecutive breach count for the rolling Engle-Granger monitor.
    /// </summary>
    internal int RollingEgConsecutiveCount => _rollingEgConsecutiveCount;

    /// <summary>
    /// Gets the current consecutive breach count for the rolling OU unit-root monitor.
    /// </summary>
    internal int RollingOuConsecutiveCount => _rollingOuConsecutiveCount;

    /// <summary>
    /// Processes a single trading bar across all enabled monitors using independent
    /// consecutive breach counters. Unobserved or Unassessed evaluations preserve each
    /// monitor's counter unchanged.
    /// </summary>
    internal RegimeMonitorEvaluation ObserveBar(
        double? currentBeta,
        double? formationBeta,
        double? seriesYValue,
        double? seriesXValue,
        double? spreadValue)
    {
        int debounce = _options.DebounceDays;

        PairRegimeObservationStatus betaStatus = _options.EnableBetaDriftMonitor
            ? UpdateBetaDriftMonitor(currentBeta, formationBeta, debounce)
            : PairRegimeObservationStatus.Disabled;
        PairRegimeObservationStatus egStatus = _options.EnableRollingEgMonitor
            ? UpdateRollingEgMonitor(seriesYValue, seriesXValue, debounce)
            : PairRegimeObservationStatus.Disabled;
        PairRegimeObservationStatus ouStatus = _options.EnableRollingOuMonitor
            ? UpdateRollingOuMonitor(spreadValue, debounce)
            : PairRegimeObservationStatus.Disabled;

        return new RegimeMonitorEvaluation(
            IsRegimeBroken: IsRegimeBroken,
            BetaDriftTriggered: _betaDriftTriggered,
            RollingEgTriggered: _rollingEgTriggered,
            RollingOuTriggered: _rollingOuTriggered,
            BetaDriftConsecutiveCount: _betaDriftConsecutiveCount,
            RollingEgConsecutiveCount: _rollingEgConsecutiveCount,
            RollingOuConsecutiveCount: _rollingOuConsecutiveCount,
            BetaDriftStatus: betaStatus, RollingEgStatus: egStatus, RollingOuStatus: ouStatus);
    }

    /// <summary>
    /// Returns the deterministic list of triggered regime-break reason codes.
    /// </summary>
    internal ImmutableArray<string> GetRegimeBreakTriggers()
    {
        if (!IsRegimeBroken)
        {
            return ImmutableArray<string>.Empty;
        }

        ImmutableArray<string>.Builder builder = ImmutableArray.CreateBuilder<string>(3);
        if (_betaDriftTriggered)
        {
            builder.Add(BetaDriftBreachTrigger);
        }

        if (_rollingEgTriggered)
        {
            builder.Add(RollingEgPValueBreachTrigger);
        }

        if (_rollingOuTriggered)
        {
            builder.Add(RollingOuUnitRootTrigger);
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// Resets all rolling buffers, debounce counters, and trigger flags to initial state.
    /// </summary>
    internal void Reset()
    {
        _egHead = 0;
        _egCount = 0;
        _ouHead = 0;
        _ouCount = 0;

        _betaDriftConsecutiveCount = 0;
        _rollingEgConsecutiveCount = 0;
        _rollingOuConsecutiveCount = 0;

        _betaDriftTriggered = false;
        _rollingEgTriggered = false;
        _rollingOuTriggered = false;
    }

    private PairRegimeObservationStatus UpdateBetaDriftMonitor(double? currentBeta, double? formationBeta, int debounce)
    {
        if (!currentBeta.HasValue || !formationBeta.HasValue)
        {
            return PairRegimeObservationStatus.InputUnavailable;
        }

        double betaNow = currentBeta.Value;
        double betaBase = formationBeta.Value;
        if (!double.IsFinite(betaNow) || !double.IsFinite(betaBase))
        {
            return PairRegimeObservationStatus.InputUnavailable;
        }

        double denom = Math.Abs(betaBase);
        if (denom <= FormationBetaZeroTolerance)
        {
            return PairRegimeObservationStatus.StatisticUnavailable;
        }

        double relativeDrift = Math.Abs(betaNow - betaBase) / denom;
        if (!double.IsFinite(relativeDrift))
        {
            return PairRegimeObservationStatus.StatisticUnavailable;
        }

        if (relativeDrift > _options.BetaDriftThreshold)
        {
            _betaDriftConsecutiveCount++;
            if (_betaDriftConsecutiveCount >= debounce)
            {
                _betaDriftTriggered = true;
            }
        }
        else
        {
            _betaDriftConsecutiveCount = 0;
        }

        return PairRegimeObservationStatus.Evaluated;
    }

    private PairRegimeObservationStatus UpdateRollingEgMonitor(double? seriesYValue, double? seriesXValue, int debounce)
    {
        if (!seriesYValue.HasValue || !seriesXValue.HasValue)
        {
            return PairRegimeObservationStatus.InputUnavailable;
        }

        double yVal = seriesYValue.Value;
        double xVal = seriesXValue.Value;
        if (!double.IsFinite(yVal) || !double.IsFinite(xVal))
        {
            return PairRegimeObservationStatus.InputUnavailable;
        }

        double[] ringY = _egRingY!;
        double[] ringX = _egRingX!;
        int window = ringY.Length;

        ringY[_egHead] = yVal;
        ringX[_egHead] = xVal;
        _egHead = (_egHead + 1) % window;
        if (_egCount < window)
        {
            _egCount++;
        }

        if (_egCount < window)
        {
            return PairRegimeObservationStatus.WarmingUp;
        }

        double[]? yBuffer = null;
        double[]? xBuffer = null;
        try
        {
            yBuffer = ArrayPool<double>.Shared.Rent(window);
            xBuffer = ArrayPool<double>.Shared.Rent(window);
            Span<double> spanY = yBuffer.AsSpan(0, window);
            Span<double> spanX = xBuffer.AsSpan(0, window);

            CopyRingChronological(ringY, _egHead, window, spanY);
            CopyRingChronological(ringX, _egHead, window, spanX);

            EngleGrangerResult egResult = EngleGrangerKernel.RunBidirectional(
                spanY,
                spanX,
                maxLagOverride: null,
                criterion: _egCriterion,
                trendMode: _egTrendMode);

            if (egResult.BonferroniPValue.Status != HonestValueStatus.Calculated
                || !egResult.BonferroniPValue.Value.HasValue
                || !double.IsFinite(egResult.BonferroniPValue.Value.Value))
            {
                return PairRegimeObservationStatus.StatisticUnavailable;
            }

            if (egResult.BonferroniPValue.Value.Value > _options.RollingEgPValueThreshold)
            {
                _rollingEgConsecutiveCount++;
                if (_rollingEgConsecutiveCount >= debounce)
                {
                    _rollingEgTriggered = true;
                }
            }
            else
            {
                _rollingEgConsecutiveCount = 0;
            }
        }
        finally
        {
            if (yBuffer is not null)
            {
                ArrayPool<double>.Shared.Return(yBuffer);
            }

            if (xBuffer is not null)
            {
                ArrayPool<double>.Shared.Return(xBuffer);
            }
        }

        return PairRegimeObservationStatus.Evaluated;
    }

    private PairRegimeObservationStatus UpdateRollingOuMonitor(double? spreadValue, int debounce)
    {
        if (!spreadValue.HasValue || !double.IsFinite(spreadValue.Value))
        {
            return PairRegimeObservationStatus.InputUnavailable;
        }

        double[] ring = _ouRingSpread!;
        int window = ring.Length;

        ring[_ouHead] = spreadValue.Value;
        _ouHead = (_ouHead + 1) % window;
        if (_ouCount < window)
        {
            _ouCount++;
        }

        if (_ouCount < window)
        {
            return PairRegimeObservationStatus.WarmingUp;
        }

        double[]? spreadBuffer = null;
        try
        {
            spreadBuffer = ArrayPool<double>.Shared.Rent(window);
            Span<double> spanSpread = spreadBuffer.AsSpan(0, window);
            CopyRingChronological(ring, _ouHead, window, spanSpread);

            OuHalfLifeResult ouResult = OuHalfLifeKernel.Estimate(spanSpread);
            if (ouResult.Phi.Status != HonestValueStatus.Calculated
                || !ouResult.Phi.Value.HasValue
                || !double.IsFinite(ouResult.Phi.Value.Value))
            {
                return PairRegimeObservationStatus.StatisticUnavailable;
            }

            if (ouResult.Phi.Value.Value >= 1.0)
            {
                _rollingOuConsecutiveCount++;
                if (_rollingOuConsecutiveCount >= debounce)
                {
                    _rollingOuTriggered = true;
                }
            }
            else
            {
                _rollingOuConsecutiveCount = 0;
            }
        }
        finally
        {
            if (spreadBuffer is not null)
            {
                ArrayPool<double>.Shared.Return(spreadBuffer);
            }
        }

        return PairRegimeObservationStatus.Evaluated;
    }

    private static void CopyRingChronological(
        double[] ring,
        int head,
        int window,
        Span<double> destination)
    {
        int firstLen = window - head;
        ring.AsSpan(head, firstLen).CopyTo(destination.Slice(0, firstLen));
        if (head > 0)
        {
            ring.AsSpan(0, head).CopyTo(destination.Slice(firstLen, head));
        }
    }
}
