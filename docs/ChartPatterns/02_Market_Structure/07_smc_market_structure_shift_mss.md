# SMC Market Structure Shift with Displacement (`SmcMarketStructureShift`) — Strict Formal Specification (v3.0)
[Canonical SMC specification revision](SMC_SPEC_VERSION.md)

- **Category**: `Market Structure`
- **IndicatorType**: `SmcMarketStructureShift` (Display: `"SMC Market Structure Shift (MSS)"`)
- **Indicator Class**: `CoreSmcMarketStructureShiftIndicator : CorePatternEngineIndicatorBase`
- **Parameter Class**: `CoreSmcMssParameter` (`StockAnalyzer.Core/Models/Parameters/CoreSmcMssParameter.cs`)
- **Visible Sub-Window & Data-Tab Series**: `BullishMss` (`+1m`, `#FF26A69A`), `BearishMss` (`-1m`, `#FFEF5350`)
- **Hidden Screener/Backtest Helper Series**: `Main` (`{null, 0m, 1m}`), `Direction` (`{null, -1m, 0m, +1m}`)
- **Minimum Required History $N_{\min}$**: `max(21, AtrPeriod + 3)` (default `21` bars; all series `Main`, `Direction`, `BullishMss`, `BearishMss` emit `null` when $t + 1 < N_{\min}$)
- **Common Mathematical Definitions**: [00_COMMON_MATHEMATICAL_DEFINITIONS.md](../00_COMMON_MATHEMATICAL_DEFINITIONS.md)

## Visual Reference

![SMC Market Structure Shift (MSS)](../../ChartPatterns_Images/02_Market_Structure/07_smc_market_structure_shift_mss.webp)

> [!NOTE]
> This chart image is a conceptual visual illustration for reference only. Actual detection results depend on the strict mathematical rules, parameters, and market data, and may not match this illustration.

## 1. Pattern Overview
Extends confirmed Break of Structure (`BOS`) and Change of Character (`CHoCH`) events from the shared `StructureShiftEngine` with strict institutional **Displacement** criteria (body expansion vs context ATR, wick rejection / body dominance, directional close, optional FVG accompaniment, and optional volume confirmation).

## 2. Prior Context & Structural Prerequisite
- Executes in **Step 5** of the 8-step causal pipeline (`Model P`, single forward pass).
- **Structural Break Prerequisite**: `StructureShiftEngine.Analyze(ctx, shiftParam, cancellationToken)` emits a `StructureShiftEvent` at bar $t$ with `Direction == +1` (Bullish BOS/CHoCH) or `Direction == -1` (Bearish BOS/CHoCH).
  - Per `DEC-1` (Option A), `shiftParam` sets `ZigZagThresholdPercent = p.ZigZagThresholdPercent`, explicitly pins `DirectionMode = PatternDirectionMode.Both`, and keeps all other `CoreStructureShiftParameter` fields at `PatternFlagParameterLimits` defaults.

## 3. Duration & Persistence
- **Signal Timing**: Fires strictly on the break bar $t$ (`ConfirmedAtIndex = t`).
- **Persistence**: `SignalPersistenceBars` (default `0`, range `[0, 50]`), lighting `[t, t + SignalPersistenceBars]` via `PatternEventTimeline<SmcTimelineKey>`.
- **FVG Lookback Window**: When `RequireFvgForDisplacement == true`, checks Step 4b `TryDetectFvg` at bar $t$ or $t - 1$ (causally known before Step 5).

## 4. Quantitative Displacement Predicate `IsDisplacement(t)`
Let $B_t = |C_t - O_t|$, $R_t = H_t - L_t$, and $e = t - 1$. All conditions MUST hold simultaneously:
1. **OHLCV Guard**: `ctx.IsValid(t)` is `true`.
2. **Context ATR Availability**: `PatternMath.TryAtrCtx(ctx, t - 1, p.AtrPeriod, out decimal atr, out _)` is `true` and `atr > 0m`.
3. **Body Expansion**: $B_t \ge p.\text{DisplacementAtrMultiplier} \cdot \text{atr}$ (default `1.50m`).
4. **Body Dominance (Wick Rejection)**: $R_t > 0\text{m} \;\land\; \dfrac{B_t}{R_t} \ge p.\text{DisplacementMinBodyRatio}$ (default `0.65m`).
5. **Directional Close Alignment**:
   - Bullish (`direction == +1`): $C_t > O_t$.
   - Bearish (`direction == -1`): $C_t < O_t$.
6. **Optional FVG Accompaniment (`p.RequireFvgForDisplacement`, default `false`)**:
   - If `true`: `(direction > 0 ? (bullFvgAtT || bullFvgAtTMinus1) : (bearFvgAtT || bearFvgAtTMinus1))` using the Step 4b pure 3-bar FVG predicate (with default `FvgMinPercent = 0.1m`, `FvgMinAtrMultiplier = 0.20m`, `AtrPeriod = p.AtrPeriod`). The two defaults are `PatternSpecConstants.SmcFvgDefaultMinPercent` and `PatternSpecConstants.SmcFvgDefaultAtrMultiplier` for every `SmcMarketStructureShift` instance; the predicate does not read the parameters of any `SmcFairValueGap` indicator instance (the engine receives only `CoreSmcMssParameter`).
7. **Optional Volume Confirmation (`p.RequireVolumeConfirmation`, default `false`)**:
   - `PatternMath.VolumeConfirmed(ctx, ctx[t].Volume, t - 1, p.RequireVolumeConfirmation, p.VolumeMultiplier)` (default `1.25m`; bypassed when `AvgVol == 0m`).

## 5. Signal Output, Direction Masking & Invalidation
- Engine entry enforces `p.Validate()` fail-fast; Screener warmup stays floored at `GetRequiredWarmupBars() = max(500, N_min)`.
- Internal `StructureShiftEngine` and FVG flags ALWAYS run bidirectionally regardless of `p.DirectionMode`.
- `PatternEventTimeline.Resolve(AllowsBullish, AllowsBearish)` masks non-selected direction to `0m` at output time only.
- `PatternEngineSupport.ClearInconsistentBars(ctx, results)` clears any OHLC-invalid bar during persistence hold.

## 6. Parameters & Boundary Contract (`CoreSmcMssParameter`)
| Property | Type | Default | Range | Unit |
| :--- | :--- | :--- | :--- | :--- |
| `DirectionMode` | `PatternDirectionMode` | `Both` | Defined enum | — |
| `ZigZagThresholdPercent` | `decimal` | `5.0m` | `[0.5, 30.0]` | % |
| `AtrPeriod` | `int` | `14` | `[2, 200]` | bars |
| `DisplacementAtrMultiplier` | `decimal` | `1.50m` | `[0.5, 10.0]` | ATR multiple |
| `DisplacementMinBodyRatio` | `decimal` | `0.65m` | `[0.30, 1.00]` | ratio |
| `RequireFvgForDisplacement` | `bool` | `false` | `bool` | — |
| `RequireVolumeConfirmation` | `bool` | `false` | `bool` | — |
| `VolumeMultiplier` | `decimal` | `1.25m` | `[1.0, 5.0]` | multiple |
| `SignalPersistenceBars` | `int` | `0` | `[0, 50]` | bars |
