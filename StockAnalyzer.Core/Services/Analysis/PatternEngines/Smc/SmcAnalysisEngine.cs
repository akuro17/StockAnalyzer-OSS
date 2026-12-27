using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Smc;

namespace StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc;

/// <summary>
/// Causal single-pass Model P engine for Smart Money Concepts (SMC) indicators:
/// Market Structure Shift (MSS), Liquidity Sweep (Single Swing / EQH / EQL / Inducement),
/// and shared pure primitives (<see cref="TryDetectFvg"/>, <see cref="IsDisplacement"/>).
/// All pool/zone buffers are value-type arrays rented from <see cref="ArrayPool{T}.Shared"/> for ZeroAllocation bar loops.
/// </summary>
public static partial class SmcAnalysisEngine
{
    internal const int TimelineKindMss = 1;
    internal const int TimelineKindSweep = 2;
    internal const int TimelineKindOrderBlock = 3;
    internal const int TimelineKindBreaker = 4;
    internal const int TimelineKindFvg = 5;
    internal const int TimelineKindIfvg = 6;

    internal readonly record struct SmcTimelineKey(int Kind, int EntityId, int OccurrenceIndex);

    internal struct SmcLiquidityPoolRecord
    {
        public int PoolId;
        public SmcLiquidityType Type;
        public SmcLiquidityStatus Status;
        public SmcDirection Side;
        public decimal Price;
        public int AnchorPivotIndex;
        public int LastPivotIndex;
        public int ConfirmedAtIndex;
        public int PendingSinceIndex;
        public int TouchCount;
    }

    internal struct SmcZoneRecord
    {
        public int ZoneId;
        public SmcZoneType Type;
        public SmcZoneStatus Status;
        public SmcDirection Direction;
        public decimal OriginalTop;
        public decimal OriginalBottom;
        public decimal EffectiveTop;
        public decimal EffectiveBottom;
        public int OriginBarIndex;
        public int ConfirmedAtIndex;
        public int FlippedAtIndex;
        public int TouchCount;
        public bool WasInsidePrevBar;
        public bool PrecededBySweepOrShift;
        public int ActiveSignalEventId;
    }

    /// <summary>Runs the causal Market Structure Shift with Displacement engine.</summary>
    public static PatternBarResult[] RunMss(
        PatternSeriesContext ctx,
        CoreSmcMssParameter p,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(p);
        p.Validate();

        if (ctx.Count == 0)
        {
            return Array.Empty<PatternBarResult>();
        }

        int count = ctx.Count;
        int runtimeNMin = p.ComputeRuntimeMinBars();
        StructureShiftAnalysis analysis = AnalyzeStructureShifts(ctx, p.ZigZagThresholdPercent, cancellationToken);
        IReadOnlyList<StructureShiftEvent> events = analysis.Events;

        var timeline = new PatternEventTimeline<SmcTimelineKey>(count);
        int eventCursor = 0;
        bool bullFvgAtTMinus1 = false;
        bool bearFvgAtTMinus1 = false;

        for (int t = 0; t < count; t++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool bullFvgAtT = false;
            bool bearFvgAtT = false;

            if (p.RequireFvgForDisplacement && ctx.IsValid(t))
            {
                if (TryDetectFvg(
                    ctx,
                    t,
                    p.AtrPeriod,
                    PatternSpecConstants.SmcFvgDefaultAtrMultiplier,
                    PatternSpecConstants.SmcFvgDefaultMinPercent,
                    out int fvgDir,
                    out _,
                    out _))
                {
                    bullFvgAtT = fvgDir > 0;
                    bearFvgAtT = fvgDir < 0;
                }
            }

            while (eventCursor < events.Count && events[eventCursor].Bar < t)
            {
                eventCursor++;
            }

            while (eventCursor < events.Count && events[eventCursor].Bar == t)
            {
                StructureShiftEvent e = events[eventCursor];
                eventCursor++;

                if (t + 1 < runtimeNMin)
                {
                    continue;
                }

                bool hasSameDirectionFvg = e.Direction > 0
                    ? (bullFvgAtT || bullFvgAtTMinus1)
                    : (bearFvgAtT || bearFvgAtTMinus1);

                if (IsDisplacement(
                    ctx,
                    t,
                    e.Direction,
                    p.AtrPeriod,
                    p.DisplacementAtrMultiplier,
                    p.DisplacementMinBodyRatio,
                    p.RequireFvgForDisplacement,
                    hasSameDirectionFvg,
                    p.RequireVolumeConfirmation,
                    p.VolumeMultiplier))
                {
                    timeline.TryFire(
                        new SmcTimelineKey(TimelineKindMss, e.SwingBar, t),
                        e.Direction,
                        t,
                        p.SignalPersistenceBars,
                        null,
                        t,
                        out _);
                }
            }

            bullFvgAtTMinus1 = bullFvgAtT;
            bearFvgAtTMinus1 = bearFvgAtT;
        }

        PatternBarResult[] results = timeline.Resolve(
            PatternEngineSupport.AllowsBullish(p.DirectionMode),
            PatternEngineSupport.AllowsBearish(p.DirectionMode));
        PatternEngineSupport.ClearInconsistentBars(ctx, results);
        return results;
    }

    /// <summary>Runs the causal Liquidity Sweep (Single Swings, Equal Highs/Lows, Inducement) engine.</summary>
    public static PatternBarResult[] RunLiquiditySweep(
        PatternSeriesContext ctx,
        CoreSmcLiquiditySweepParameter p,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(p);
        p.Validate();

        if (ctx.Count == 0)
        {
            return Array.Empty<PatternBarResult>();
        }

        int count = ctx.Count;
        int runtimeNMin = p.ComputeRuntimeMinBars();
        int maxPools = p.MaxActivePools;
        int minInterval = p.MinEqualSwingIntervalBars, maxInterval = p.MaxEqualSwingIntervalBars;
        StructureShiftAnalysis analysis = AnalyzeStructureShifts(ctx, p.ZigZagThresholdPercent, cancellationToken);
        IReadOnlyList<StructureShiftEvent> events = analysis.Events;

        SmcLiquidityPoolRecord[] buyPools = ArrayPool<SmcLiquidityPoolRecord>.Shared.Rent(maxPools);
        SmcLiquidityPoolRecord[] sellPools = ArrayPool<SmcLiquidityPoolRecord>.Shared.Rent(maxPools);
        int buyCount = 0;
        int sellCount = 0;
        int nextPoolId = 1;

        var timeline = new PatternEventTimeline<SmcTimelineKey>(count);
        int eventCursor = 0;
        int lastBosBarIndex = -1;
        bool inducementRegisteredForCurrentBos = false;

        try
        {
            for (int t = 0; t < count; t++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                AdvancePools(ctx, p, t, t > 0 ? analysis.TrendState[t - 1] : 0,
                    t > 0 ? analysis.ProtectedSwingBar[t - 1] : -1, lastBosBarIndex,
                    ref inducementRegisteredForCurrentBos, buyPools, ref buyCount, sellPools, ref sellCount,
                    ref nextPoolId, runtimeNMin, maxPools, minInterval, maxInterval, timeline, out _, out _);

                // Step 5: Advance structural events at bar t for subsequent bars' Inducement tracking (DEC-7)
                while (eventCursor < events.Count && events[eventCursor].Bar < t)
                {
                    eventCursor++;
                }

                while (eventCursor < events.Count && events[eventCursor].Bar == t)
                {
                    StructureShiftEvent e = events[eventCursor];
                    eventCursor++;
                    UpdateBosInducementState(e, ref lastBosBarIndex, ref inducementRegisteredForCurrentBos);
                }
            }
        }
        finally
        {
            ArrayPool<SmcLiquidityPoolRecord>.Shared.Return(buyPools);
            ArrayPool<SmcLiquidityPoolRecord>.Shared.Return(sellPools);
        }

        PatternBarResult[] results = timeline.Resolve(
            PatternEngineSupport.AllowsBullish(p.DirectionMode),
            PatternEngineSupport.AllowsBearish(p.DirectionMode));
        PatternEngineSupport.ClearInconsistentBars(ctx, results);
        return results;
    }

    private static void AdvancePools(PatternSeriesContext ctx, CoreSmcLiquiditySweepParameter p, int t,
        int priorTrend, int priorProtectedBar, int lastBosBarIndex, ref bool inducementRegisteredForCurrentBos,
        SmcLiquidityPoolRecord[] buyPools, ref int buyCount, SmcLiquidityPoolRecord[] sellPools, ref int sellCount,
        ref int nextPoolId, int runtimeNMin, int maxPools, int minInterval, int maxInterval, PatternEventTimeline<SmcTimelineKey>? timeline,
        out bool equalHigh, out bool equalLow)
    {
        equalHigh = equalLow = false;
        bool isValidBar = ctx.IsValid(t);

        // Step 2: Causal pivot extraction, EQH/EQL clustering, and Inducement tagging
        // Uses t - 1 trend/protected state and lastBosBarIndex strictly from events before bar t (DEC-7).
        if (isValidBar && SmcPivotExtractor.TryExtractAt(
            ctx,
            t,
            p.LeftBars,
            p.RightBars,
            p.AtrPeriod,
            p.MinSwingProminenceAtrRatio,
            out SmcPivotExtractor.ExtractedSwings swings))
        {
            if (swings.HasHigh)
            {
                equalHigh = ClusterAndInsertPool(
                    ctx,
                    buyPools,
                    ref buyCount,
                    maxPools,
                    ref nextPoolId,
                    SmcDirection.Bearish,
                    swings.HighPrice,
                    swings.PivotIndex,
                    t,
                    p.AtrPeriod,
                    p.LiquidityAtrMultiplier,
                    p.LiquidityPercentTolerance,
                    minInterval,
                    maxInterval,
                    p.MaxPoolAgeBars,
                    priorTrend,
                    priorProtectedBar,
                    lastBosBarIndex,
                    ref inducementRegisteredForCurrentBos);
            }

            if (swings.HasLow)
            {
                equalLow = ClusterAndInsertPool(
                    ctx,
                    sellPools,
                    ref sellCount,
                    maxPools,
                    ref nextPoolId,
                    SmcDirection.Bullish,
                    swings.LowPrice,
                    swings.PivotIndex,
                    t,
                    p.AtrPeriod,
                    p.LiquidityAtrMultiplier,
                    p.LiquidityPercentTolerance,
                    minInterval,
                    maxInterval,
                    p.MaxPoolAgeBars,
                    priorTrend,
                    priorProtectedBar,
                    lastBosBarIndex,
                    ref inducementRegisteredForCurrentBos);
            }
        }

        // Step 4a: Evaluate existing liquidity pools (ConfirmedAtIndex < t) per Table A
        if (isValidBar)
        {
            CandleData bar = ctx[t];

            EvaluatePoolsAtBar(
                sellPools,
                sellCount,
                bar,
                t,
                isSellSide: true,
                p.MaxPoolAgeBars,
                p.MaxSweepLookbackBars,
                p.IncludeSingleSwings,
                p.IncludeEqualHighsLows,
                p.IncludeInducement,
                p.SignalPersistenceBars,
                runtimeNMin,
                timeline,
                out _);

            EvaluatePoolsAtBar(
                buyPools,
                buyCount,
                bar,
                t,
                isSellSide: false,
                p.MaxPoolAgeBars,
                p.MaxSweepLookbackBars,
                p.IncludeSingleSwings,
                p.IncludeEqualHighsLows,
                p.IncludeInducement,
                p.SignalPersistenceBars,
                runtimeNMin,
                timeline,
                out _);
        }
    }

    // Default sweep/OB/FVG owners have separate timelines. The internal structure thresholds
    // of sweep and OB are currently identical, but their defaults remain independently owned.
    internal sealed class ConfluenceDirections
    {
        private readonly CoreSmcLiquiditySweepParameter _sweep = new();
        private readonly CoreSmcOrderBlockParameter _ob = new();
        private readonly CoreSmcFvgParameter _fvg = new();
        private readonly PatternSeriesContext _ctx;
        private readonly StructureShiftEngine.Cursor _sweepStructure, _obStructure;
        private readonly PatternEventTimeline<SmcTimelineKey> _st, _ot, _ft;
        private readonly SmcLiquidityPoolRecord[] _buy, _sell;
        private readonly SmcZoneRecord[] _ou, _od, _fu, _fd;
        private readonly int _smin, _omin, _fmin;
        private int _nb, _ns, _nou, _nod, _nfu, _nfd, _poolId, _obId, _fvgId, _lastBos;
        private bool _inducement;

        internal ConfluenceDirections(IReadOnlyList<CandleData> bars, int count)
        {
            // OB can read ATR ending at t - MaxObLookbackBars - 1; sweep at t - RightBars - 1.
            _ctx = new(bars, Math.Max(PatternSpecConstants.AtrPeriod, Math.Max(_sweep.AtrPeriod,
                Math.Max(_ob.AtrPeriod, _fvg.AtrPeriod))), Math.Max(_sweep.RightBars, _ob.MaxObLookbackBars));
            _sweepStructure = new(_ctx, StructureParameters(_sweep.ZigZagThresholdPercent), count);
            _obStructure = new(_ctx, StructureParameters(_ob.ZigZagThresholdPercent), count);
            _buy = new SmcLiquidityPoolRecord[_sweep.MaxActivePools]; _sell = new SmcLiquidityPoolRecord[_sweep.MaxActivePools];
            _ou = new SmcZoneRecord[_ob.MaxActiveZones]; _od = new SmcZoneRecord[_ob.MaxActiveZones];
            _fu = new SmcZoneRecord[_fvg.MaxActiveZones]; _fd = new SmcZoneRecord[_fvg.MaxActiveZones];
            _smin = _sweep.ComputeRuntimeMinBars(); _omin = _ob.ComputeRuntimeMinBars(); _fmin = _fvg.ComputeRuntimeMinBars();
            _st = new(count); _ot = new(count); _ft = new(count);
            // Up to two distinct fractal pools per bar; each pool can fire only once.
            _st.Reserve(checked(count * 2));
            // At most one OB and one FVG are created per bar. A zone can fire on
            // creation OR at most its configured number of distinct touches.
            _ot.Reserve(checked(count * Math.Max(1, _ob.MaxTouchSignalsPerZone)));
            _ft.Reserve(checked(count * Math.Max(1, _fvg.MaxTouchSignalsPerZone)));
        }

        internal PatternSeriesContext Context => _ctx;

        internal void Reset(int start)
        {
            _ctx.ResetValidSegment(start);
            _sweepStructure.Reset(); _obStructure.Reset();
            _st.Reset(); _ot.Reset(); _ft.Reset();
            _nb = _ns = _nou = _nod = _nfu = _nfd = 0;
            _poolId = _obId = _fvgId = 1;
            _lastBos = -1;
            _inducement = false;
        }

        internal void Advance(int t, out int? sweep, out int? fvg, out int? ob)
        {
            int trend = _sweepStructure.Trend, prot = _sweepStructure.ProtectedSwingBar;
            var shift = _sweepStructure.Advance(t);
            AdvancePools(_ctx, _sweep, t, trend, prot, _lastBos, ref _inducement, _buy, ref _nb, _sell, ref _ns,
                ref _poolId, _smin, _sweep.MaxActivePools, _sweep.MinEqualSwingIntervalBars, _sweep.MaxEqualSwingIntervalBars,
                _st, out _, out _);
            if (shift is { } e) UpdateBosInducementState(in e, ref _lastBos, ref _inducement);
            sweep = Current(_st, t, _smin, _sweep.DirectionMode);

            AdvanceFvg(_ctx, t, _fvg, _fvg.FvgSignalMode, PatternFlagParameterLimits.SmcIfvgSignalModeDefault,
                _fvg.FillMode, false, _fmin, _fvg.MaxActiveZones, _fu, ref _nfu, _fd, ref _nfd, null, null, ref _fvgId, _ft);
            fvg = Current(_ft, t, _fmin, _fvg.DirectionMode);

            int prior = _obStructure.ProtectedSwingBar;
            var obShift = _obStructure.Advance(t);
            var bar = _ctx[t];
            AdvanceObZones(in bar, t, _ob, _ob.ObSignalMode, PatternFlagParameterLimits.SmcBreakerSignalModeDefault, false,
                _omin, _ob.MaxActiveZones, _ou, ref _nou, _od, ref _nod, null, null, _ot);
            if (obShift is { } o)
                TryCreateOrderBlock(_ctx, prior, in o, t, _ob, _ob.ObSignalMode, PatternFlagParameterLimits.SmcSweepPrecedenceWindowDefault,
                    false, _omin, -1, -1, ref _obId, _ou, ref _nou, _od, ref _nod, _ob.MaxActiveZones, _ot);
            ob = Current(_ot, t, _omin, _ob.DirectionMode);
        }

        private static int? Current(PatternEventTimeline<SmcTimelineKey> timeline, int t, int minimum, PatternDirectionMode filter)
            => t + 1 < minimum ? null : timeline.DirectionAt(t, PatternEngineSupport.AllowsBullish(filter), PatternEngineSupport.AllowsBearish(filter));
    }

    internal readonly record struct LiquidityObservation(decimal? BuyLevel, decimal? SellLevel, bool EqualHigh, bool EqualLow);

    internal sealed class LiquidityObserver : IDisposable
    {
        private readonly PatternSeriesContext _ctx;
        private readonly CoreSmcLiquiditySweepParameter _p;
        private readonly int _minimum;
        private readonly StructureShiftEngine.Cursor _structure;
        private readonly SmcLiquidityPoolRecord[] _buys, _sells;
        private int _buyCount, _sellCount, _nextId = 1, _bos = -1;
        private bool _inducement, _disposed;

        internal LiquidityObserver(PatternSeriesContext ctx, CoreSmcLiquiditySweepParameter p, int capacity)
        {
            _ctx = ctx;
            _p = p;
            _minimum = p.ComputeRuntimeMinBars();
            _structure = new(ctx, StructureParameters(p.ZigZagThresholdPercent), capacity);
            _buys = ArrayPool<SmcLiquidityPoolRecord>.Shared.Rent(p.MaxActivePools);
            try { _sells = ArrayPool<SmcLiquidityPoolRecord>.Shared.Rent(p.MaxActivePools); }
            catch { ArrayPool<SmcLiquidityPoolRecord>.Shared.Return(_buys); throw; }
        }

        internal LiquidityObservation Advance(int t)
        {
            AdvancePools(_ctx, _p, t, _structure.Trend, _structure.ProtectedSwingBar, _bos, ref _inducement,
                _buys, ref _buyCount, _sells, ref _sellCount, ref _nextId, _minimum, _p.MaxActivePools, _p.MinEqualSwingIntervalBars, _p.MaxEqualSwingIntervalBars,
                null, out bool high, out bool low);
            if (_structure.Advance(t) is { } e) UpdateBosInducementState(e, ref _bos, ref _inducement);
            decimal close = _ctx[t].Close;
            return new(Nearest(_buys, _buyCount, close, true), Nearest(_sells, _sellCount, close, false), high, low);
        }

        private static decimal? Nearest(SmcLiquidityPoolRecord[] pools, int count, decimal close, bool buy)
        {
            decimal? best = null;
            for (int i = 0; i < count; i++)
            {
                ref readonly var pool = ref pools[i];
                if (pool.Status != SmcLiquidityStatus.Active) continue;
                if (buy ? pool.Type is not (SmcLiquidityType.SingleHigh or SmcLiquidityType.EqualHighs)
                        : pool.Type is not (SmcLiquidityType.SingleLow or SmcLiquidityType.EqualLows)) continue;
                if (buy ? pool.Price > close && (best is null || pool.Price < best.Value)
                        : pool.Price < close && (best is null || pool.Price > best.Value)) best = pool.Price;
            }
            return best;
        }

        internal void Reset()
        {
            _buyCount = _sellCount = 0;
            _nextId = 1;
            _bos = -1;
            _inducement = false;
            _structure.Reset();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ArrayPool<SmcLiquidityPoolRecord>.Shared.Return(_sells);
            ArrayPool<SmcLiquidityPoolRecord>.Shared.Return(_buys);
        }
    }

    internal static StructureShiftAnalysis AnalyzeStructureShifts(
        PatternSeriesContext ctx,
        decimal zigZagThresholdPercent,
        CancellationToken cancellationToken)
    {
        // DEC-1 Option A: explicitly pin DirectionMode = Both and inherit PatternFlagParameterLimits defaults
        // (MinSwingAtrMultiplier = 1.5m, MaxPivotAgeBars = 100, BreakoutMarginPercent = 0.0m, RequireVolumeConfirmation = false).
        return StructureShiftEngine.Analyze(ctx, StructureParameters(zigZagThresholdPercent), cancellationToken);
    }

    private static CoreStructureShiftParameter StructureParameters(decimal threshold) => new()
    {
        DirectionMode = PatternDirectionMode.Both,
        ZigZagThresholdPercent = threshold,
    };

    internal static void UpdateBosInducementState(
        in StructureShiftEvent e,
        ref int lastBosBarIndex,
        ref bool inducementRegisteredForCurrentBos)
    {
        if (e.Kind == StructureShiftKind.Bos)
        {
            lastBosBarIndex = e.Bar;
            inducementRegisteredForCurrentBos = false;
        }
        else
        {
            // DEC-7 Option A: CHoCH flips trend, resetting any prior-trend BOS inducement anchor.
            lastBosBarIndex = -1;
            inducementRegisteredForCurrentBos = false;
        }
    }

    internal static bool TryDetectFvg(
        PatternSeriesContext ctx,
        int t,
        int atrPeriod,
        decimal fvgMinAtrMultiplier,
        decimal fvgMinPercent,
        out int direction,
        out decimal bottom,
        out decimal top)
    {
        direction = 0;
        bottom = 0m;
        top = 0m;

        if (t < 2 || !ctx.AllValid(t - 2, t))
        {
            return false;
        }

        CandleData c0 = ctx[t - 2];
        CandleData c1 = ctx[t - 1];
        CandleData c2 = ctx[t];

        decimal atrTerm = PatternMath.TryAtrCtx(ctx, t - 2, atrPeriod, out decimal atr, out _) && atr > 0m
            ? fvgMinAtrMultiplier * atr
            : 0m;
        decimal minGap = Math.Max((fvgMinPercent / 100m) * c1.Close, atrTerm);

        if (c2.Low > c0.High && (c2.Low - c0.High) >= minGap && c1.Close > c1.Open)
        {
            direction = 1;
            bottom = c0.High;
            top = c2.Low;
            return true;
        }

        if (c2.High < c0.Low && (c0.Low - c2.High) >= minGap && c1.Close < c1.Open)
        {
            direction = -1;
            bottom = c2.High;
            top = c0.Low;
            return true;
        }

        return false;
    }

    internal static bool IsDisplacement(
        PatternSeriesContext ctx,
        int t,
        int direction,
        int atrPeriod,
        decimal displacementAtrMultiplier,
        decimal displacementMinBodyRatio,
        bool requireFvg,
        bool hasSameDirectionFvg,
        bool requireVolumeConfirmation,
        decimal volumeMultiplier)
    {
        if (!ctx.IsValid(t) || direction == 0)
        {
            return false;
        }

        if (!PatternMath.TryAtrCtx(ctx, t - 1, atrPeriod, out decimal atr, out _) || atr <= 0m)
        {
            return false;
        }

        CandleData bar = ctx[t];
        decimal body = Math.Abs(bar.Close - bar.Open);
        decimal range = bar.High - bar.Low;

        if (body < displacementAtrMultiplier * atr)
        {
            return false;
        }

        if (range <= 0m || (body / range) < displacementMinBodyRatio)
        {
            return false;
        }

        if ((direction > 0 && bar.Close <= bar.Open) || (direction < 0 && bar.Close >= bar.Open))
        {
            return false;
        }

        if (requireFvg && !hasSameDirectionFvg)
        {
            return false;
        }

        return PatternMath.VolumeConfirmed(ctx, bar.Volume, t - 1, requireVolumeConfirmation, volumeMultiplier);
    }

    internal static bool ClusterAndInsertPool(
        PatternSeriesContext ctx,
        SmcLiquidityPoolRecord[] pools,
        ref int poolCount,
        int maxPools,
        ref int nextPoolId,
        SmcDirection side,
        decimal price,
        int pivotIndex,
        int t,
        int atrPeriod,
        decimal liquidityAtrMultiplier,
        decimal liquidityPercentTolerance,
        int effMinInterval,
        int effMaxInterval,
        int maxPoolAgeBars,
        int priorTrend,
        int priorProtectedBar,
        int lastBosBarIndex,
        ref bool inducementRegisteredForCurrentBos)
    {
        bool isBuySide = side == SmcDirection.Bearish;
        decimal atr = 0m;
        bool atrRequiredAndMissing = liquidityAtrMultiplier > 0m
            && (!PatternMath.TryAtrCtx(ctx, t - 1, atrPeriod, out atr, out _) || atr <= 0m);

        int bestIdx = -1;
        if (!atrRequiredAndMissing)
        {
            decimal atrTerm = liquidityAtrMultiplier > 0m ? liquidityAtrMultiplier * atr : 0m;
            decimal eps = Math.Max((liquidityPercentTolerance / 100m) * price, atrTerm);

            decimal bestDiff = decimal.MaxValue;
            int bestConf = -1;
            int bestPoolId = -1;

            for (int idx = 0; idx < poolCount; idx++)
            {
                ref SmcLiquidityPoolRecord pool = ref pools[idx];
                if (pool.Status != SmcLiquidityStatus.Active)
                {
                    continue;
                }

                bool isClusterableType = isBuySide
                    ? pool.Type is SmcLiquidityType.SingleHigh or SmcLiquidityType.EqualHighs
                    : pool.Type is SmcLiquidityType.SingleLow or SmcLiquidityType.EqualLows;
                if (!isClusterableType)
                {
                    continue;
                }

                int interval = pivotIndex - pool.LastPivotIndex;
                if (interval < effMinInterval || interval > effMaxInterval)
                {
                    continue;
                }

                if (t - pool.ConfirmedAtIndex > maxPoolAgeBars)
                {
                    continue;
                }

                decimal diff = Math.Abs(price - pool.Price);
                if (diff > eps)
                {
                    continue;
                }

                if (diff < bestDiff
                    || (diff == bestDiff && (pool.ConfirmedAtIndex > bestConf || (pool.ConfirmedAtIndex == bestConf && pool.PoolId > bestPoolId))))
                {
                    bestDiff = diff;
                    bestConf = pool.ConfirmedAtIndex;
                    bestPoolId = pool.PoolId;
                    bestIdx = idx;
                }
            }
        }

        if (bestIdx >= 0)
        {
            ref SmcLiquidityPoolRecord matched = ref pools[bestIdx];
            matched.Type = isBuySide ? SmcLiquidityType.EqualHighs : SmcLiquidityType.EqualLows;
            matched.TouchCount++;
            matched.LastPivotIndex = pivotIndex;
            return true;
        }

        SmcLiquidityType poolType = isBuySide ? SmcLiquidityType.SingleHigh : SmcLiquidityType.SingleLow;
        if (!inducementRegisteredForCurrentBos && lastBosBarIndex >= 0 && priorProtectedBar >= 0 && pivotIndex > lastBosBarIndex && t > lastBosBarIndex)
        {
            if (!isBuySide && priorTrend == 1 && price > ctx[priorProtectedBar].Low)
            {
                poolType = SmcLiquidityType.Inducement;
                inducementRegisteredForCurrentBos = true;
            }
            else if (isBuySide && priorTrend == -1 && price < ctx[priorProtectedBar].High)
            {
                poolType = SmcLiquidityType.Inducement;
                inducementRegisteredForCurrentBos = true;
            }
        }

        var record = new SmcLiquidityPoolRecord
        {
            PoolId = nextPoolId++,
            Type = poolType,
            Status = SmcLiquidityStatus.Active,
            Side = side,
            Price = price,
            AnchorPivotIndex = pivotIndex,
            LastPivotIndex = pivotIndex,
            ConfirmedAtIndex = t,
            PendingSinceIndex = -1,
            TouchCount = 1,
        };

        if (poolCount < maxPools)
        {
            pools[poolCount++] = record;
            return false;
        }

        // Evict terminal pools first, then oldest Active (smallest ConfirmedAtIndex, tie-break smallest PoolId)
        int evictIdx = -1;
        int minConf = int.MaxValue;
        int minPoolId = int.MaxValue;

        for (int idx = 0; idx < poolCount; idx++)
        {
            SmcLiquidityPoolRecord candidate = pools[idx];
            if (candidate.Status is SmcLiquidityStatus.Expired or SmcLiquidityStatus.Consumed or SmcLiquidityStatus.Swept)
            {
                if (candidate.ConfirmedAtIndex < minConf || (candidate.ConfirmedAtIndex == minConf && candidate.PoolId < minPoolId))
                {
                    minConf = candidate.ConfirmedAtIndex;
                    minPoolId = candidate.PoolId;
                    evictIdx = idx;
                }
            }
        }

        if (evictIdx < 0)
        {
            for (int idx = 0; idx < poolCount; idx++)
            {
                SmcLiquidityPoolRecord candidate = pools[idx];
                if (candidate.Status == SmcLiquidityStatus.Active)
                {
                    if (candidate.ConfirmedAtIndex < minConf || (candidate.ConfirmedAtIndex == minConf && candidate.PoolId < minPoolId))
                    {
                        minConf = candidate.ConfirmedAtIndex;
                        minPoolId = candidate.PoolId;
                        evictIdx = idx;
                    }
                }
            }
        }

        if (evictIdx < 0)
        {
            for (int idx = 0; idx < poolCount; idx++)
            {
                SmcLiquidityPoolRecord candidate = pools[idx];
                if (candidate.ConfirmedAtIndex < minConf || (candidate.ConfirmedAtIndex == minConf && candidate.PoolId < minPoolId))
                {
                    minConf = candidate.ConfirmedAtIndex;
                    minPoolId = candidate.PoolId;
                    evictIdx = idx;
                }
            }
        }

        pools[evictIdx] = record;
        return false;
    }

    internal static bool EvaluatePoolsAtBar(
        SmcLiquidityPoolRecord[] pools,
        int poolCount,
        in CandleData bar,
        int t,
        bool isSellSide,
        int maxPoolAgeBars,
        int maxSweepLookbackBars,
        bool includeSingleSwings,
        bool includeEqualHighsLows,
        bool includeInducement,
        int signalPersistenceBars,
        int runtimeNMin,
        PatternEventTimeline<SmcTimelineKey>? timeline,
        out bool anySweepEmitted)
    {
        anySweepEmitted = false;
        int sweepDirection = isSellSide ? 1 : -1;

        for (int idx = 0; idx < poolCount; idx++)
        {
            ref SmcLiquidityPoolRecord pool = ref pools[idx];
            if (pool.ConfirmedAtIndex >= t)
            {
                continue;
            }

            if (pool.Status is SmcLiquidityStatus.Swept or SmcLiquidityStatus.Consumed or SmcLiquidityStatus.Expired)
            {
                continue;
            }

            if (t - pool.ConfirmedAtIndex > maxPoolAgeBars)
            {
                pool.Status = SmcLiquidityStatus.Expired;
                continue;
            }

            if (pool.Status == SmcLiquidityStatus.Active)
            {
                bool breached = isSellSide ? bar.Low < pool.Price : bar.High > pool.Price;
                if (!breached)
                {
                    continue;
                }

                bool recovered = isSellSide ? bar.Close >= pool.Price : bar.Close <= pool.Price;
                if (recovered)
                {
                    pool.Status = SmcLiquidityStatus.Swept;
                    if (t + 1 >= runtimeNMin && IsPoolTypeEnabled(pool.Type, includeSingleSwings, includeEqualHighsLows, includeInducement))
                    {
                        anySweepEmitted = true;
                        timeline?.TryFire(
                            new SmcTimelineKey(TimelineKindSweep, pool.PoolId, 0),
                            sweepDirection,
                            t,
                            signalPersistenceBars,
                            null,
                            t,
                            out _);
                    }
                }
                else if (maxSweepLookbackBars <= 1)
                {
                    pool.Status = SmcLiquidityStatus.Consumed;
                }
                else
                {
                    pool.Status = SmcLiquidityStatus.PendingSweep;
                    pool.PendingSinceIndex = t;
                }
            }
            else
            {
                // Status == PendingSweep
                int deadlineBar = pool.PendingSinceIndex + maxSweepLookbackBars - 1;
                if (t > deadlineBar)
                {
                    pool.Status = SmcLiquidityStatus.Consumed;
                    continue;
                }

                bool recovered = isSellSide ? bar.Close >= pool.Price : bar.Close <= pool.Price;
                if (recovered)
                {
                    pool.Status = SmcLiquidityStatus.Swept;
                    if (t + 1 >= runtimeNMin && IsPoolTypeEnabled(pool.Type, includeSingleSwings, includeEqualHighsLows, includeInducement))
                    {
                        anySweepEmitted = true;
                        timeline?.TryFire(
                            new SmcTimelineKey(TimelineKindSweep, pool.PoolId, 0),
                            sweepDirection,
                            t,
                            signalPersistenceBars,
                            null,
                            t,
                            out _);
                    }
                }
                else if (t >= deadlineBar)
                {
                    pool.Status = SmcLiquidityStatus.Consumed;
                }
            }
        }

        return anySweepEmitted;
    }

    private static bool IsPoolTypeEnabled(
        SmcLiquidityType type,
        bool includeSingleSwings,
        bool includeEqualHighsLows,
        bool includeInducement) => type switch
        {
            SmcLiquidityType.SingleHigh or SmcLiquidityType.SingleLow => includeSingleSwings,
            SmcLiquidityType.EqualHighs or SmcLiquidityType.EqualLows => includeEqualHighsLows,
            SmcLiquidityType.Inducement => includeInducement,
            _ => false,
        };
}
