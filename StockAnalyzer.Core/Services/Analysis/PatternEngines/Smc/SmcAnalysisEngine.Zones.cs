using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Smc;

namespace StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc;

public static partial class SmcAnalysisEngine
{
    /// <summary>Runs the causal SMC Order Block engine.</summary>
    public static PatternBarResult[] RunOrderBlock(
        PatternSeriesContext ctx,
        CoreSmcOrderBlockParameter p,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(p);
        return RunOrderBlockFamily(
            ctx,
            p,
            p.ObSignalMode,
            PatternFlagParameterLimits.SmcBreakerSignalModeDefault,
            PatternFlagParameterLimits.SmcSweepPrecedenceWindowDefault,
            targetBreaker: false,
            cancellationToken);
    }

    /// <summary>Runs the causal SMC Breaker Block engine.</summary>
    public static PatternBarResult[] RunBreakerBlock(
        PatternSeriesContext ctx,
        CoreSmcBreakerBlockParameter p,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(p);
        return RunOrderBlockFamily(
            ctx,
            p,
            PatternFlagParameterLimits.SmcObSignalModeDefault,
            p.BreakerSignalMode,
            p.SweepPrecedenceWindowBars,
            targetBreaker: true,
            cancellationToken);
    }

    /// <summary>Runs the causal SMC Fair Value Gap (FVG) engine.</summary>
    public static PatternBarResult[] RunFairValueGap(
        PatternSeriesContext ctx,
        CoreSmcFvgParameter p,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(p);
        return RunFvgFamily(
            ctx,
            p,
            p.FvgSignalMode,
            PatternFlagParameterLimits.SmcIfvgSignalModeDefault,
            p.FillMode,
            targetIfvg: false,
            cancellationToken);
    }

    /// <summary>Runs the causal SMC Inversion Fair Value Gap (IFVG) engine.</summary>
    public static PatternBarResult[] RunInversionFvg(
        PatternSeriesContext ctx,
        CoreSmcInversionFvgParameter p,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(p);
        return RunFvgFamily(
            ctx,
            p,
            PatternFlagParameterLimits.SmcFvgSignalModeDefault,
            p.IfvgSignalMode,
            PatternFlagParameterLimits.SmcFvgFillModeDefault,
            targetIfvg: true,
            cancellationToken);
    }

    private static PatternBarResult[] RunOrderBlockFamily(
        PatternSeriesContext ctx,
        CoreSmcOrderBlockParameterBase p,
        SmcObSignalMode obSignalMode,
        SmcBreakerSignalMode breakerSignalMode,
        int sweepPrecedenceWindowBars,
        bool targetBreaker,
        CancellationToken cancellationToken)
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
        int maxZones = p.MaxActiveZones;
        int sweepPoolCap = PatternSpecConstants.SmcLiquidityDefaultMaxActivePools;

        StructureShiftAnalysis analysis = AnalyzeStructureShifts(ctx, p.ZigZagThresholdPercent, cancellationToken);
        IReadOnlyList<StructureShiftEvent> events = analysis.Events;

        SmcLiquidityPoolRecord[]? buyPools = null;
        SmcLiquidityPoolRecord[]? sellPools = null;
        SmcZoneRecord[]? bullZones = null;
        SmcZoneRecord[]? bearZones = null;
        SmcZoneRecord[]? flippedToBear = null;
        SmcZoneRecord[]? flippedToBull = null;

        int buyPoolCount = 0;
        int sellPoolCount = 0;
        int bullZoneCount = 0;
        int bearZoneCount = 0;
        int nextPoolId = 1;
        int nextZoneId = 1;

        var timeline = new PatternEventTimeline<SmcTimelineKey>(count);
        int eventCursor = 0;
        int lastBosBarIndex = -1;
        bool inducementRegisteredForCurrentBos = false;
        int lastBullSweepBar = -1;
        int lastBearSweepBar = -1;

        try
        {
            if (targetBreaker)
            {
                buyPools = ArrayPool<SmcLiquidityPoolRecord>.Shared.Rent(sweepPoolCap);
                sellPools = ArrayPool<SmcLiquidityPoolRecord>.Shared.Rent(sweepPoolCap);
                flippedToBear = ArrayPool<SmcZoneRecord>.Shared.Rent(maxZones);
                flippedToBull = ArrayPool<SmcZoneRecord>.Shared.Rent(maxZones);
            }
            bullZones = ArrayPool<SmcZoneRecord>.Shared.Rent(maxZones);
            bearZones = ArrayPool<SmcZoneRecord>.Shared.Rent(maxZones);
            for (int t = 0; t < count; t++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool isValidBar = ctx.IsValid(t);

                // Step 2: Internal causal liquidity swings & clustering (DEC-5: default sweep params, Both, no persistence)
                if (targetBreaker && isValidBar && SmcPivotExtractor.TryExtractAt(
                    ctx,
                    t,
                    PatternSpecConstants.SmcDefaultLeftBars,
                    PatternSpecConstants.SmcDefaultRightBars,
                    p.AtrPeriod,
                    minProminenceAtrRatio: 0m,
                    out SmcPivotExtractor.ExtractedSwings swings))
                {
                    int priorTrend = (t > 0) ? analysis.TrendState[t - 1] : 0;
                    int priorProtectedBar = (t > 0) ? analysis.ProtectedSwingBar[t - 1] : -1;

                    if (swings.HasHigh)
                    {
                        ClusterAndInsertPool(
                            ctx,
                            buyPools!,
                            ref buyPoolCount,
                            sweepPoolCap,
                            ref nextPoolId,
                            SmcDirection.Bearish,
                            swings.HighPrice,
                            swings.PivotIndex,
                            t,
                            p.AtrPeriod,
                            PatternSpecConstants.SmcLiquidityDefaultAtrMultiplier,
                            PatternSpecConstants.SmcLiquidityDefaultPercentTolerance,
                            PatternSpecConstants.SmcLiquidityDefaultMinEqualIntervalBars,
                            PatternSpecConstants.SmcLiquidityDefaultMaxEqualIntervalBars,
                            PatternSpecConstants.SmcLiquidityDefaultMaxPoolAgeBars,
                            priorTrend,
                            priorProtectedBar,
                            lastBosBarIndex,
                            ref inducementRegisteredForCurrentBos);
                    }

                    if (swings.HasLow)
                    {
                        ClusterAndInsertPool(
                            ctx,
                            sellPools!,
                            ref sellPoolCount,
                            sweepPoolCap,
                            ref nextPoolId,
                            SmcDirection.Bullish,
                            swings.LowPrice,
                            swings.PivotIndex,
                            t,
                            p.AtrPeriod,
                            PatternSpecConstants.SmcLiquidityDefaultAtrMultiplier,
                            PatternSpecConstants.SmcLiquidityDefaultPercentTolerance,
                            PatternSpecConstants.SmcLiquidityDefaultMinEqualIntervalBars,
                            PatternSpecConstants.SmcLiquidityDefaultMaxEqualIntervalBars,
                            PatternSpecConstants.SmcLiquidityDefaultMaxPoolAgeBars,
                            priorTrend,
                            priorProtectedBar,
                            lastBosBarIndex,
                            ref inducementRegisteredForCurrentBos);
                    }
                }

                // Step 3: Evaluate existing OB & Breaker zones (reverse scan + staged cross-polarity moves)
                if (isValidBar)
                {
                    CandleData bar = ctx[t];
                    AdvanceObZones(in bar, t, p, obSignalMode, breakerSignalMode, targetBreaker, runtimeNMin, maxZones,
                        bullZones, ref bullZoneCount, bearZones, ref bearZoneCount, flippedToBear, flippedToBull, timeline);

                    if (targetBreaker)
                    {
                        // Step 4a: Internal sweep evaluation (DEC-5: SignalPersistenceBars = 0, raw sweep bar only)
                        if (EvaluatePoolsAtBar(
                            sellPools!,
                            sellPoolCount,
                            bar,
                            t,
                            isSellSide: true,
                            PatternSpecConstants.SmcLiquidityDefaultMaxPoolAgeBars,
                            PatternSpecConstants.SmcLiquidityDefaultMaxSweepLookbackBars,
                            includeSingleSwings: true,
                            includeEqualHighsLows: true,
                            includeInducement: true,
                            signalPersistenceBars: 0,
                            runtimeNMin: 1,
                            timeline: null,
                            out _))
                        {
                            lastBullSweepBar = t;
                        }

                        if (EvaluatePoolsAtBar(
                            buyPools!,
                            buyPoolCount,
                            bar,
                            t,
                            isSellSide: false,
                            PatternSpecConstants.SmcLiquidityDefaultMaxPoolAgeBars,
                            PatternSpecConstants.SmcLiquidityDefaultMaxSweepLookbackBars,
                            includeSingleSwings: true,
                            includeEqualHighsLows: true,
                            includeInducement: true,
                            signalPersistenceBars: 0,
                            runtimeNMin: 1,
                            timeline: null,
                            out _))
                        {
                            lastBearSweepBar = t;
                        }
                    }
                }

                // Step 5 & Step 6: Advance structural events and create at most 1 OB on BOS/CHoCH
                while (eventCursor < events.Count && events[eventCursor].Bar < t)
                {
                    eventCursor++;
                }

                bool obCreatedAtT = false;
                while (eventCursor < events.Count && events[eventCursor].Bar == t)
                {
                    StructureShiftEvent e = events[eventCursor];
                    eventCursor++;
                    if (targetBreaker)
                    {
                        UpdateBosInducementState(e, ref lastBosBarIndex, ref inducementRegisteredForCurrentBos);
                    }

                    if (!isValidBar || obCreatedAtT)
                    {
                        continue;
                    }

                    obCreatedAtT = TryCreateOrderBlock(
                        ctx,
                        t > 0 ? analysis.ProtectedSwingBar[t - 1] : -1,
                        e,
                        t,
                        p,
                        obSignalMode,
                        sweepPrecedenceWindowBars,
                        targetBreaker,
                        runtimeNMin,
                        lastBullSweepBar,
                        lastBearSweepBar,
                        ref nextZoneId,
                        bullZones,
                        ref bullZoneCount,
                        bearZones,
                        ref bearZoneCount,
                        maxZones,
                        timeline);
                }
            }
        }
        finally
        {
            if (buyPools != null) ArrayPool<SmcLiquidityPoolRecord>.Shared.Return(buyPools);
            if (sellPools != null) ArrayPool<SmcLiquidityPoolRecord>.Shared.Return(sellPools);
            if (bullZones != null) ArrayPool<SmcZoneRecord>.Shared.Return(bullZones);
            if (bearZones != null) ArrayPool<SmcZoneRecord>.Shared.Return(bearZones);
            if (flippedToBear != null) ArrayPool<SmcZoneRecord>.Shared.Return(flippedToBear);
            if (flippedToBull != null) ArrayPool<SmcZoneRecord>.Shared.Return(flippedToBull);
        }

        PatternBarResult[] results = timeline.Resolve(
            PatternEngineSupport.AllowsBullish(p.DirectionMode),
            PatternEngineSupport.AllowsBearish(p.DirectionMode));
        PatternEngineSupport.ClearInconsistentBars(ctx, results);
        return results;
    }

    private static void AdvanceObZones(in CandleData bar, int t, CoreSmcOrderBlockParameterBase p,
        SmcObSignalMode obSignalMode, SmcBreakerSignalMode breakerSignalMode, bool targetBreaker, int runtimeNMin,
        int maxZones, SmcZoneRecord[] bullZones, ref int bullZoneCount, SmcZoneRecord[] bearZones, ref int bearZoneCount,
        SmcZoneRecord[]? flippedToBear, SmcZoneRecord[]? flippedToBull, PatternEventTimeline<SmcTimelineKey> timeline)
    {
        int toBearCount = 0;
        int toBullCount = 0;

        EvaluateObBreakerBuffer(
            bullZones,
            ref bullZoneCount,
            flippedToBear,
            ref toBearCount,
            bar,
            t,
            p,
            obSignalMode,
            breakerSignalMode,
            targetBreaker,
            runtimeNMin,
            timeline);

        EvaluateObBreakerBuffer(
            bearZones,
            ref bearZoneCount,
            flippedToBull,
            ref toBullCount,
            bar,
            t,
            p,
            obSignalMode,
            breakerSignalMode,
            targetBreaker,
            runtimeNMin,
            timeline);

        if (targetBreaker)
        {
            for (int i = 0; i < toBearCount; i++)
            {
                InsertZoneWithEviction(bearZones, ref bearZoneCount, maxZones, flippedToBear![i]);
            }

            for (int i = 0; i < toBullCount; i++)
            {
                InsertZoneWithEviction(bullZones, ref bullZoneCount, maxZones, flippedToBull![i]);
            }
        }
    }

    private static void EvaluateObBreakerBuffer(
        SmcZoneRecord[] buffer,
        ref int bufferCount,
        SmcZoneRecord[]? flippedTarget,
        ref int flippedCount,
        in CandleData bar,
        int t,
        CoreSmcOrderBlockParameterBase p,
        SmcObSignalMode obSignalMode,
        SmcBreakerSignalMode breakerSignalMode,
        bool targetBreaker,
        int runtimeNMin,
        PatternEventTimeline<SmcTimelineKey> timeline)
    {
        for (int idx = bufferCount - 1; idx >= 0; idx--)
        {
            ref SmcZoneRecord zone = ref buffer[idx];
            if (zone.Status is SmcZoneStatus.Expired or SmcZoneStatus.Invalidated)
            {
                RemoveAtSwapLast(buffer, ref bufferCount, idx);
                continue;
            }

            bool isBullish = zone.Direction == SmcDirection.Bullish;

            if (zone.Type is SmcZoneType.DemandOrderBlock or SmcZoneType.SupplyOrderBlock)
            {
                if (t <= zone.ConfirmedAtIndex)
                {
                    continue;
                }

                if (t - zone.ConfirmedAtIndex > p.MaxZoneAgeBars)
                {
                    if (!targetBreaker)
                    {
                        CancelHold(timeline, ref zone, t);
                    }

                    zone.Status = SmcZoneStatus.Expired;
                    RemoveAtSwapLast(buffer, ref bufferCount, idx);
                    continue;
                }

                bool invalidatedByClose = isBullish ? bar.Close < zone.OriginalBottom : bar.Close > zone.OriginalTop;
                if (invalidatedByClose)
                {
                    if (!targetBreaker)
                    {
                        CancelHold(timeline, ref zone, t);
                        zone.Status = SmcZoneStatus.Invalidated;
                        RemoveAtSwapLast(buffer, ref bufferCount, idx);
                        continue;
                    }

                    if (zone.PrecededBySweepOrShift)
                    {
                        SmcDirection newDir = isBullish ? SmcDirection.Bearish : SmcDirection.Bullish;
                        zone.Type = SmcZoneType.BreakerBlock;
                        zone.Status = SmcZoneStatus.Breaker;
                        zone.Direction = newDir;
                        zone.FlippedAtIndex = t;
                        zone.TouchCount = 0;
                        zone.WasInsidePrevBar = false;
                        zone.ActiveSignalEventId = -1;

                        if (t + 1 >= runtimeNMin && breakerSignalMode == SmcBreakerSignalMode.OnFlip)
                        {
                            EmitSingleHold(
                                timeline,
                                new SmcTimelineKey(TimelineKindBreaker, zone.ZoneId, 0),
                                (int)newDir,
                                t,
                                p.SignalPersistenceBars,
                                ref zone);
                        }

                        flippedTarget![flippedCount++] = zone;
                        RemoveAtSwapLast(buffer, ref bufferCount, idx);
                    }
                    else
                    {
                        zone.Status = SmcZoneStatus.Invalidated;
                        RemoveAtSwapLast(buffer, ref bufferCount, idx);
                    }

                    continue;
                }

                if (bar.Low <= zone.OriginalTop && bar.High >= zone.OriginalBottom)
                {
                    zone.Status = SmcZoneStatus.Touched;
                    if (!zone.WasInsidePrevBar)
                    {
                        zone.TouchCount++;
                        if (!targetBreaker
                            && t + 1 >= runtimeNMin
                            && obSignalMode == SmcObSignalMode.OnTouch
                            && zone.TouchCount <= p.MaxTouchSignalsPerZone)
                        {
                            EmitSingleHold(
                                timeline,
                                new SmcTimelineKey(TimelineKindOrderBlock, zone.ZoneId, zone.TouchCount),
                                (int)zone.Direction,
                                t,
                                p.SignalPersistenceBars,
                                ref zone);
                        }

                        zone.WasInsidePrevBar = true;
                    }
                }
                else
                {
                    zone.WasInsidePrevBar = false;
                }
            }
            else if (zone.Type == SmcZoneType.BreakerBlock)
            {
                if (t <= zone.FlippedAtIndex)
                {
                    continue;
                }

                if (t - zone.FlippedAtIndex > p.MaxZoneAgeBars)
                {
                    if (targetBreaker)
                    {
                        CancelHold(timeline, ref zone, t);
                    }

                    zone.Status = SmcZoneStatus.Expired;
                    RemoveAtSwapLast(buffer, ref bufferCount, idx);
                    continue;
                }

                bool invalidatedByClose = isBullish ? bar.Close < zone.OriginalBottom : bar.Close > zone.OriginalTop;
                if (invalidatedByClose)
                {
                    if (targetBreaker)
                    {
                        CancelHold(timeline, ref zone, t);
                    }

                    zone.Status = SmcZoneStatus.Invalidated;
                    RemoveAtSwapLast(buffer, ref bufferCount, idx);
                    continue;
                }

                if (bar.Low <= zone.OriginalTop && bar.High >= zone.OriginalBottom)
                {
                    zone.Status = SmcZoneStatus.Touched;
                    if (!zone.WasInsidePrevBar)
                    {
                        zone.TouchCount++;
                        if (targetBreaker
                            && t + 1 >= runtimeNMin
                            && breakerSignalMode == SmcBreakerSignalMode.OnTouch
                            && zone.TouchCount <= p.MaxTouchSignalsPerZone)
                        {
                            EmitSingleHold(
                                timeline,
                                new SmcTimelineKey(TimelineKindBreaker, zone.ZoneId, zone.TouchCount),
                                (int)zone.Direction,
                                t,
                                p.SignalPersistenceBars,
                                ref zone);
                        }

                        zone.WasInsidePrevBar = true;
                    }
                }
                else
                {
                    zone.WasInsidePrevBar = false;
                }
            }
        }
    }

    internal static bool TryCreateOrderBlockProbe(
        PatternSeriesContext ctx,
        StructureShiftAnalysis analysis,
        in StructureShiftEvent e,
        int t,
        CoreSmcOrderBlockParameterBase p,
        out int originBarIndex)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(p);
        p.Validate();

        SmcObSignalMode obSignalMode = p is CoreSmcOrderBlockParameter obParam
            ? obParam.ObSignalMode
            : PatternFlagParameterLimits.SmcObSignalModeDefault;
        var bull = new SmcZoneRecord[4];
        var bear = new SmcZoneRecord[4];
        int bc = 0;
        int rc = 0;
        int nextId = 1;
        var timeline = new PatternEventTimeline<SmcTimelineKey>(Math.Max(1, ctx.Count));
        bool ok = TryCreateOrderBlock(
            ctx,
            t > 0 ? analysis.ProtectedSwingBar[t - 1] : -1,
            in e,
            t,
            p,
            obSignalMode,
            PatternFlagParameterLimits.SmcSweepPrecedenceWindowDefault,
            targetBreaker: false,
            runtimeNMin: 1,
            lastBullSweepBar: -1,
            lastBearSweepBar: -1,
            ref nextId,
            bull,
            ref bc,
            bear,
            ref rc,
            maxZones: 4,
            timeline);
        originBarIndex = ok ? (e.Direction > 0 ? bull[0].OriginBarIndex : bear[0].OriginBarIndex) : -1;
        return ok;
    }

    private static bool TryCreateOrderBlock(
        PatternSeriesContext ctx,
        int preProtectedBar,
        in StructureShiftEvent e,
        int t,
        CoreSmcOrderBlockParameterBase p,
        SmcObSignalMode obSignalMode,
        int sweepPrecedenceWindowBars,
        bool targetBreaker,
        int runtimeNMin,
        int lastBullSweepBar,
        int lastBearSweepBar,
        ref int nextZoneId,
        SmcZoneRecord[] bullZones,
        ref int bullZoneCount,
        SmcZoneRecord[] bearZones,
        ref int bearZoneCount,
        int maxZones,
        PatternEventTimeline<SmcTimelineKey> timeline)
    {
        if (t <= 0)
        {
            return false;
        }

        // DEC-2 Option A: preProtectedBar = analysis.ProtectedSwingBar[t - 1]
        int scanStart = (preProtectedBar >= 0 && preProtectedBar < t)
            ? Math.Max(preProtectedBar, t - p.MaxObLookbackBars)
            : Math.Max(0, t - p.MaxObLookbackBars);

        bool isBullish = e.Direction > 0;
        int primaryIdx = -1;
        int fallbackIdx = -1;
        decimal fallbackExtreme = isBullish ? decimal.MaxValue : decimal.MinValue;

        for (int k = t - 1; k >= scanStart; k--)
        {
            if (!ctx.IsValid(k))
            {
                continue;
            }

            decimal atr = 0m;
            if (p.MinObBodyAtrRatio > 0m
                && (!PatternMath.TryAtrCtx(ctx, k - 1, p.AtrPeriod, out atr, out _) || atr <= 0m))
            {
                continue;
            }

            CandleData c = ctx[k];
            if (isBullish)
            {
                if (c.Low < fallbackExtreme)
                {
                    fallbackExtreme = c.Low;
                    fallbackIdx = k;
                }

                if (c.Close < c.Open && (p.MinObBodyAtrRatio <= 0m || Math.Abs(c.Close - c.Open) >= p.MinObBodyAtrRatio * atr))
                {
                    primaryIdx = k;
                    break;
                }
            }
            else
            {
                if (c.High > fallbackExtreme)
                {
                    fallbackExtreme = c.High;
                    fallbackIdx = k;
                }

                if (c.Close > c.Open && (p.MinObBodyAtrRatio <= 0m || Math.Abs(c.Close - c.Open) >= p.MinObBodyAtrRatio * atr))
                {
                    primaryIdx = k;
                    break;
                }
            }
        }

        int originIdx = primaryIdx >= 0 ? primaryIdx : fallbackIdx;
        if (originIdx < 0)
        {
            return false;
        }

        CandleData originBar = ctx[originIdx];
        decimal bottom = p.ZoneRangeMode == SmcZoneRangeMode.BodyOnly
            ? Math.Min(originBar.Open, originBar.Close)
            : originBar.Low;
        decimal top = p.ZoneRangeMode == SmcZoneRangeMode.BodyOnly
            ? Math.Max(originBar.Open, originBar.Close)
            : originBar.High;

        bool precededBySweepOrShift = false;
        if (targetBreaker)
        {
            bool hasRecentSweep = isBullish
                ? (lastBullSweepBar >= 0 && lastBullSweepBar >= t - sweepPrecedenceWindowBars)
                : (lastBearSweepBar >= 0 && lastBearSweepBar >= t - sweepPrecedenceWindowBars);

            // DEC-5: internal IsDisplacement uses CoreSmcMssParameter defaults with AtrPeriod = p.AtrPeriod
            bool isDisp = IsDisplacement(
                ctx,
                t,
                e.Direction,
                p.AtrPeriod,
                PatternSpecConstants.SmcDisplacementDefaultAtrMultiplier,
                PatternSpecConstants.SmcDisplacementDefaultMinBodyRatio,
                requireFvg: false,
                hasSameDirectionFvg: false,
                requireVolumeConfirmation: false,
                volumeMultiplier: PatternSpecConstants.SmcMssDefaultVolumeMultiplier);

            precededBySweepOrShift = hasRecentSweep || e.Kind == StructureShiftKind.Choch || isDisp;
        }

        var record = new SmcZoneRecord
        {
            ZoneId = nextZoneId++,
            Type = isBullish ? SmcZoneType.DemandOrderBlock : SmcZoneType.SupplyOrderBlock,
            Status = SmcZoneStatus.Active,
            Direction = isBullish ? SmcDirection.Bullish : SmcDirection.Bearish,
            OriginalTop = top,
            OriginalBottom = bottom,
            EffectiveTop = top,
            EffectiveBottom = bottom,
            OriginBarIndex = originIdx,
            ConfirmedAtIndex = t,
            FlippedAtIndex = -1,
            TouchCount = 0,
            WasInsidePrevBar = false,
            PrecededBySweepOrShift = precededBySweepOrShift,
            ActiveSignalEventId = -1,
        };

        if (!targetBreaker && t + 1 >= runtimeNMin && obSignalMode == SmcObSignalMode.OnCreation)
        {
            EmitSingleHold(
                timeline,
                new SmcTimelineKey(TimelineKindOrderBlock, record.ZoneId, 0),
                e.Direction,
                t,
                p.SignalPersistenceBars,
                ref record);
        }

        if (isBullish)
        {
            InsertZoneWithEviction(bullZones, ref bullZoneCount, maxZones, record);
        }
        else
        {
            InsertZoneWithEviction(bearZones, ref bearZoneCount, maxZones, record);
        }

        return true;
    }

    private static PatternBarResult[] RunFvgFamily(
        PatternSeriesContext ctx,
        CoreSmcFvgParameterBase p,
        SmcFvgSignalMode fvgSignalMode,
        SmcIfvgSignalMode ifvgSignalMode,
        SmcFvgFillMode fillMode,
        bool targetIfvg,
        CancellationToken cancellationToken)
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
        int maxZones = p.MaxActiveZones;

        SmcZoneRecord[]? bullZones = null;
        SmcZoneRecord[]? bearZones = null;
        SmcZoneRecord[]? flippedToBear = null;
        SmcZoneRecord[]? flippedToBull = null;

        int bullZoneCount = 0;
        int bearZoneCount = 0;
        int nextZoneId = 1;

        var timeline = new PatternEventTimeline<SmcTimelineKey>(count);

        try
        {
            bullZones = ArrayPool<SmcZoneRecord>.Shared.Rent(maxZones);
            bearZones = ArrayPool<SmcZoneRecord>.Shared.Rent(maxZones);
            if (targetIfvg)
            {
                flippedToBear = ArrayPool<SmcZoneRecord>.Shared.Rent(maxZones);
                flippedToBull = ArrayPool<SmcZoneRecord>.Shared.Rent(maxZones);
            }
            for (int t = 0; t < count; t++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                AdvanceFvg(ctx, t, p, fvgSignalMode, ifvgSignalMode, fillMode, targetIfvg, runtimeNMin, maxZones,
                    bullZones, ref bullZoneCount, bearZones, ref bearZoneCount, flippedToBear, flippedToBull, ref nextZoneId, timeline);
            }
        }
        finally
        {
            if (bullZones != null) ArrayPool<SmcZoneRecord>.Shared.Return(bullZones);
            if (bearZones != null) ArrayPool<SmcZoneRecord>.Shared.Return(bearZones);
            if (flippedToBear != null) ArrayPool<SmcZoneRecord>.Shared.Return(flippedToBear);
            if (flippedToBull != null) ArrayPool<SmcZoneRecord>.Shared.Return(flippedToBull);
        }

        PatternBarResult[] results = timeline.Resolve(
            PatternEngineSupport.AllowsBullish(p.DirectionMode),
            PatternEngineSupport.AllowsBearish(p.DirectionMode));
        PatternEngineSupport.ClearInconsistentBars(ctx, results);
        return results;
    }

    private static void AdvanceFvg(PatternSeriesContext ctx, int t, CoreSmcFvgParameterBase p,
        SmcFvgSignalMode fvgSignalMode, SmcIfvgSignalMode ifvgSignalMode, SmcFvgFillMode fillMode, bool targetIfvg,
        int runtimeNMin, int maxZones, SmcZoneRecord[] bullZones, ref int bullZoneCount,
        SmcZoneRecord[] bearZones, ref int bearZoneCount, SmcZoneRecord[]? flippedToBear, SmcZoneRecord[]? flippedToBull,
        ref int nextZoneId, PatternEventTimeline<SmcTimelineKey> timeline)
    {
        if (!ctx.IsValid(t))
        {
            return;
        }

        CandleData bar = ctx[t];

        // Step 3: Evaluate existing FVGs & IFVGs (reverse scan + staged cross-polarity inversions)
        int toBearCount = 0;
        int toBullCount = 0;

        EvaluateFvgIfvgBuffer(
            bullZones,
            ref bullZoneCount,
            flippedToBear,
            ref toBearCount,
            bar,
            t,
            p,
            fvgSignalMode,
            ifvgSignalMode,
            fillMode,
            targetIfvg,
            runtimeNMin,
            timeline);

        EvaluateFvgIfvgBuffer(
            bearZones,
            ref bearZoneCount,
            flippedToBull,
            ref toBullCount,
            bar,
            t,
            p,
            fvgSignalMode,
            ifvgSignalMode,
            fillMode,
            targetIfvg,
            runtimeNMin,
            timeline);

        if (targetIfvg)
        {
            for (int i = 0; i < toBearCount; i++)
            {
                InsertZoneWithEviction(bearZones, ref bearZoneCount, maxZones, flippedToBear![i]);
            }

            for (int i = 0; i < toBullCount; i++)
            {
                InsertZoneWithEviction(bullZones, ref bullZoneCount, maxZones, flippedToBull![i]);
            }
        }

        // Step 4b + Step 7: Detect pure 3-bar FVG and commit to active buffer
        if (TryDetectFvg(ctx, t, p.AtrPeriod, p.FvgMinAtrMultiplier, p.FvgMinPercent, out int fvgDir, out decimal fvgBot, out decimal fvgTop))
        {
            bool isBullish = fvgDir > 0;
            var record = new SmcZoneRecord
            {
                ZoneId = nextZoneId++,
                Type = SmcZoneType.FairValueGap,
                Status = SmcZoneStatus.Active,
                Direction = isBullish ? SmcDirection.Bullish : SmcDirection.Bearish,
                OriginalTop = fvgTop,
                OriginalBottom = fvgBot,
                EffectiveTop = fvgTop,
                EffectiveBottom = fvgBot,
                OriginBarIndex = t - 1,
                ConfirmedAtIndex = t,
                FlippedAtIndex = -1,
                TouchCount = 0,
                WasInsidePrevBar = false,
                PrecededBySweepOrShift = false,
                ActiveSignalEventId = -1,
            };

            if (!targetIfvg && t + 1 >= runtimeNMin && fvgSignalMode == SmcFvgSignalMode.OnCreation)
            {
                EmitSingleHold(
                    timeline,
                    new SmcTimelineKey(TimelineKindFvg, record.ZoneId, 0),
                    fvgDir,
                    t,
                    p.SignalPersistenceBars,
                    ref record);
            }

            if (isBullish)
            {
                InsertZoneWithEviction(bullZones, ref bullZoneCount, maxZones, record);
            }
            else
            {
                InsertZoneWithEviction(bearZones, ref bearZoneCount, maxZones, record);
            }
        }
    }

    private static void EvaluateFvgIfvgBuffer(
        SmcZoneRecord[] buffer,
        ref int bufferCount,
        SmcZoneRecord[]? flippedTarget,
        ref int flippedCount,
        in CandleData bar,
        int t,
        CoreSmcFvgParameterBase p,
        SmcFvgSignalMode fvgSignalMode,
        SmcIfvgSignalMode ifvgSignalMode,
        SmcFvgFillMode fillMode,
        bool targetIfvg,
        int runtimeNMin,
        PatternEventTimeline<SmcTimelineKey> timeline)
    {
        for (int idx = bufferCount - 1; idx >= 0; idx--)
        {
            ref SmcZoneRecord zone = ref buffer[idx];
            if (zone.Status is SmcZoneStatus.Filled or SmcZoneStatus.Expired or SmcZoneStatus.Invalidated)
            {
                RemoveAtSwapLast(buffer, ref bufferCount, idx);
                continue;
            }

            bool isBullish = zone.Direction == SmcDirection.Bullish;

            if (zone.Type == SmcZoneType.FairValueGap)
            {
                if (t <= zone.ConfirmedAtIndex)
                {
                    continue;
                }

                if (t - zone.ConfirmedAtIndex > p.MaxZoneAgeBars)
                {
                    if (!targetIfvg)
                    {
                        CancelHold(timeline, ref zone, t);
                    }

                    zone.Status = SmcZoneStatus.Expired;
                    RemoveAtSwapLast(buffer, ref bufferCount, idx);
                    continue;
                }

                bool invertedByClose = isBullish ? bar.Close < zone.OriginalBottom : bar.Close > zone.OriginalTop;
                if (invertedByClose)
                {
                    if (!targetIfvg)
                    {
                        CancelHold(timeline, ref zone, t);
                        zone.Status = SmcZoneStatus.Invalidated;
                        RemoveAtSwapLast(buffer, ref bufferCount, idx);
                        continue;
                    }

                    SmcDirection newDir = isBullish ? SmcDirection.Bearish : SmcDirection.Bullish;
                    zone.Type = SmcZoneType.InversionFvg;
                    zone.Status = SmcZoneStatus.Inverted;
                    zone.Direction = newDir;
                    zone.EffectiveTop = zone.OriginalTop;
                    zone.EffectiveBottom = zone.OriginalBottom;
                    zone.FlippedAtIndex = t;
                    zone.TouchCount = 0;
                    zone.WasInsidePrevBar = false;
                    zone.ActiveSignalEventId = -1;

                    if (t + 1 >= runtimeNMin && ifvgSignalMode == SmcIfvgSignalMode.OnInversion)
                    {
                        EmitSingleHold(
                            timeline,
                            new SmcTimelineKey(TimelineKindIfvg, zone.ZoneId, 0),
                            (int)newDir,
                            t,
                            p.SignalPersistenceBars,
                            ref zone);
                    }

                    flippedTarget![flippedCount++] = zone;
                    RemoveAtSwapLast(buffer, ref bufferCount, idx);
                    continue;
                }

                if (targetIfvg)
                {
                    // DEC-W2: IFVG eligibility depends solely on expiry and closing inversion against Original bounds.
                    continue;
                }

                bool enteredGap = isBullish ? bar.Low <= zone.EffectiveTop : bar.High >= zone.EffectiveBottom;
                if (enteredGap)
                {
                    bool touchEmitted = false;
                    if (!zone.WasInsidePrevBar)
                    {
                        zone.TouchCount++;
                        if (t + 1 >= runtimeNMin
                            && fvgSignalMode == SmcFvgSignalMode.OnTouch
                            && zone.TouchCount <= p.MaxTouchSignalsPerZone)
                        {
                            EmitSingleHold(
                                timeline,
                                new SmcTimelineKey(TimelineKindFvg, zone.ZoneId, zone.TouchCount),
                                (int)zone.Direction,
                                t,
                                p.SignalPersistenceBars,
                                ref zone);
                            touchEmitted = true;
                        }

                        zone.WasInsidePrevBar = true;
                    }

                    bool filled;
                    switch (fillMode)
                    {
                        case SmcFvgFillMode.DynamicShrink:
                            if (isBullish)
                            {
                                zone.EffectiveTop = Math.Min(zone.EffectiveTop, bar.Low);
                                filled = zone.EffectiveTop <= zone.OriginalBottom;
                            }
                            else
                            {
                                zone.EffectiveBottom = Math.Max(zone.EffectiveBottom, bar.High);
                                filled = zone.EffectiveBottom >= zone.OriginalTop;
                            }
                            break;

                        case SmcFvgFillMode.HalfConsequentEncroachment:
                            decimal mid = (zone.OriginalTop + zone.OriginalBottom) / 2m;
                            filled = isBullish ? bar.Low <= mid : bar.High >= mid;
                            break;

                        default: // SmcFvgFillMode.Full
                            filled = isBullish ? bar.Low <= zone.OriginalBottom : bar.High >= zone.OriginalTop;
                            break;
                    }

                    zone.Status = filled ? SmcZoneStatus.Filled : SmcZoneStatus.PartialFill;

                    if (filled)
                    {
                        if (touchEmitted)
                        {
                            // Preserve bar t's OnTouch signal while terminating t + 1 onward.
                            CancelHoldAfterBar(timeline, ref zone, t);
                        }
                        else
                        {
                            // Cancel any remaining OnCreation or earlier touch persistence hold immediately at bar t.
                            CancelHold(timeline, ref zone, t);
                        }

                        RemoveAtSwapLast(buffer, ref bufferCount, idx);
                    }
                }
                else
                {
                    zone.WasInsidePrevBar = false;
                }
            }
            else if (zone.Type == SmcZoneType.InversionFvg)
            {
                if (t <= zone.FlippedAtIndex)
                {
                    continue;
                }

                if (t - zone.FlippedAtIndex > p.MaxZoneAgeBars)
                {
                    if (targetIfvg)
                    {
                        CancelHold(timeline, ref zone, t);
                    }

                    zone.Status = SmcZoneStatus.Expired;
                    RemoveAtSwapLast(buffer, ref bufferCount, idx);
                    continue;
                }

                bool invalidatedByClose = isBullish ? bar.Close < zone.OriginalBottom : bar.Close > zone.OriginalTop;
                if (invalidatedByClose)
                {
                    if (targetIfvg)
                    {
                        CancelHold(timeline, ref zone, t);
                    }

                    zone.Status = SmcZoneStatus.Invalidated;
                    RemoveAtSwapLast(buffer, ref bufferCount, idx);
                    continue;
                }

                if (bar.Low <= zone.OriginalTop && bar.High >= zone.OriginalBottom)
                {
                    zone.Status = SmcZoneStatus.Touched;
                    if (!zone.WasInsidePrevBar)
                    {
                        zone.TouchCount++;
                        if (targetIfvg
                            && t + 1 >= runtimeNMin
                            && ifvgSignalMode == SmcIfvgSignalMode.OnRetest
                            && zone.TouchCount <= p.MaxTouchSignalsPerZone)
                        {
                            EmitSingleHold(
                                timeline,
                                new SmcTimelineKey(TimelineKindIfvg, zone.ZoneId, zone.TouchCount),
                                (int)zone.Direction,
                                t,
                                p.SignalPersistenceBars,
                                ref zone);
                        }

                        zone.WasInsidePrevBar = true;
                    }
                }
                else
                {
                    zone.WasInsidePrevBar = false;
                }
            }
        }
    }

    private static void CancelHold(PatternEventTimeline<SmcTimelineKey> timeline, ref SmcZoneRecord zone, int t)
    {
        if (zone.ActiveSignalEventId >= 0)
        {
            timeline.InvalidateFrom(zone.ActiveSignalEventId, t);
            zone.ActiveSignalEventId = -1;
        }
    }

    private static void CancelHoldAfterBar(PatternEventTimeline<SmcTimelineKey> timeline, ref SmcZoneRecord zone, int t)
    {
        if (zone.ActiveSignalEventId >= 0)
        {
            timeline.InvalidateFrom(zone.ActiveSignalEventId, t + 1);
            zone.ActiveSignalEventId = -1;
        }
    }

    private static void EmitSingleHold(
        PatternEventTimeline<SmcTimelineKey> timeline,
        SmcTimelineKey key,
        int direction,
        int t,
        int persistenceBars,
        ref SmcZoneRecord zone)
    {
        CancelHold(timeline, ref zone, t);
        if (timeline.TryFire(key, direction, t, persistenceBars, null, t, out int eventId))
        {
            zone.ActiveSignalEventId = eventId;
        }
    }

    private static void RemoveAtSwapLast(SmcZoneRecord[] buffer, ref int count, int index)
    {
        int last = count - 1;
        if (index < last)
        {
            buffer[index] = buffer[last];
        }

        count = last;
    }

    private static void InsertZoneWithEviction(SmcZoneRecord[] buffer, ref int count, int maxZones, in SmcZoneRecord record)
    {
        if (count < maxZones)
        {
            buffer[count++] = record;
            return;
        }

        int evictIdx = -1;
        int minAnchor = int.MaxValue;
        int minZoneId = int.MaxValue;

        // Pass 1: Defensive sweep for any residual terminal zones (Expired / Filled / Invalidated)
        for (int idx = 0; idx < count; idx++)
        {
            SmcZoneRecord candidate = buffer[idx];
            if (candidate.Status is SmcZoneStatus.Expired or SmcZoneStatus.Filled or SmcZoneStatus.Invalidated)
            {
                int anchor = EffectiveAgeAnchor(in candidate);
                if (anchor < minAnchor || (anchor == minAnchor && candidate.ZoneId < minZoneId))
                {
                    minAnchor = anchor;
                    minZoneId = candidate.ZoneId;
                    evictIdx = idx;
                }
            }
        }

        // Pass 2: Evict oldest live zone by (EffectiveAgeAnchor asc, ZoneId asc)
        if (evictIdx < 0)
        {
            for (int idx = 0; idx < count; idx++)
            {
                SmcZoneRecord candidate = buffer[idx];
                int anchor = EffectiveAgeAnchor(in candidate);
                if (anchor < minAnchor || (anchor == minAnchor && candidate.ZoneId < minZoneId))
                {
                    minAnchor = anchor;
                    minZoneId = candidate.ZoneId;
                    evictIdx = idx;
                }
            }
        }

        buffer[evictIdx] = record;
    }

    private static int EffectiveAgeAnchor(in SmcZoneRecord zone)
        => zone.Type is SmcZoneType.BreakerBlock or SmcZoneType.InversionFvg
            ? zone.FlippedAtIndex
            : zone.ConfirmedAtIndex;
}
