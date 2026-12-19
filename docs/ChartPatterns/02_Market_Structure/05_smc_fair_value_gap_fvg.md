# SMC Fair Value Gap (`SmcFairValueGap`) — Strict Formal Specification (v3.0)
[Canonical SMC specification revision](SMC_SPEC_VERSION.md)

- **Category**: `Market Structure`
- **IndicatorType**: `SmcFairValueGap` (Display: `"SMC Fair Value Gap (FVG)"`)
- **Indicator Class**: `CoreSmcFairValueGapIndicator : CorePatternEngineIndicatorBase`
- **Parameter Class**: `CoreSmcFvgParameter : CoreSmcFvgParameterBase` (`StockAnalyzer.Core/Models/Parameters/CoreSmcFvgParameter.cs`)
- **Visible Sub-Window & Data-Tab Series**: `BullishFvg` (`+1m`, `#FF26A69A`), `BearishFvg` (`-1m`, `#FFEF5350`)
- **Hidden Screener/Backtest Helper Series**: `Main` (`{null, 0m, 1m}`), `Direction` (`{null, -1m, 0m, +1m}`)
- **Minimum Required History $N_{\min}$**: `max(21, AtrPeriod + 3)` (default `21` bars; all series `Main`, `Direction`, `BullishFvg`, `BearishFvg` emit `null` when $t + 1 < N_{\min}$; requires `ATR_ctx(t - 2, AtrPeriod)`)
- **Common Mathematical Definitions**: [00_COMMON_MATHEMATICAL_DEFINITIONS.md](../00_COMMON_MATHEMATICAL_DEFINITIONS.md)

## Visual Reference

![SMC Fair Value Gap (FVG)](../../ChartPatterns_Images/02_Market_Structure/05_smc_fair_value_gap_fvg.webp)

> [!NOTE]
> This chart image is a conceptual visual illustration for reference only. Actual detection results depend on the strict mathematical rules, parameters, and market data, and may not match this illustration.

## 1. Pattern Overview
Detects 3-bar institutional price imbalances (Fair Value Gaps) where a strong middle displacement candle leaves an unmitigated gap between bar $t - 2$ and bar $t$, filtered by a dual-floor minimum gap threshold combining price percentage and context-separated ATR.

## 2. Pure 3-Bar Detection Predicate `TryDetectFvg(t)` (Step 4b; Committed in Step 7)
- **Validity**: Requires $t \ge 2$ and `ctx.AllValid(t - 2, t)`.
- **Dual-Floor Minimum Gap Width $\delta_t$**:
  $$\text{atrTerm} = (\text{PatternMath.TryAtrCtx}(ctx, t - 2, p.\text{AtrPeriod}, \text{out atr}, \text{out } \_) \land \text{atr} > 0\text{m}) \;?\; p.\text{FvgMinAtrMultiplier} \cdot \text{atr} : 0\text{m}$$
  $$\delta_t = \max\left(\frac{p.\text{FvgMinPercent}}{100\text{m}} \cdot C_{t-1},\; \text{atrTerm}\right)$$
- **Bullish FVG**:
  $$L_t > H_{t-2} \;\land\; (L_t - H_{t-2}) \ge \delta_t \;\land\; C_{t-1} > O_{t-1}$$
  - Bounds: `OriginalBottom = EffectiveBottom = H_{t-2}`, `OriginalTop = EffectiveTop = L_t`.
- **Bearish FVG**:
  $$H_t < L_{t-2} \;\land\; (L_{t-2} - H_t) \ge \delta_t \;\land\; C_{t-1} < O_{t-1}$$
  - Bounds: `OriginalBottom = EffectiveBottom = H_t`, `OriginalTop = EffectiveTop = L_{t-2}`.
- *(Middle-candle directional filter $C_{t-1} > O_{t-1}$ / $C_{t-1} < O_{t-1}$ is intentional to require true directional displacement imbalance.)*
- **Step 7 Registration**: Commits the Step 4b candidate into the active FVG buffer with `ConfirmedAtIndex = t`, `Status = Active`, `TouchCount = 0`, `WasInsidePrevBar = false`. If `p.FvgSignalMode == SmcFvgSignalMode.OnCreation`, emits `BullishFvg = +1m` / `BearishFvg = -1m` at bar `t`.

## 3. Fill Modes, `PartialFill` & Touch Mitigation (Step 3, `t > ConfirmedAtIndex`)
Evaluated in reverse buffer order (`idx = count - 1` down to `0`) only for `Active` or `PartialFill` FVGs (for Bullish FVG; Bearish FVG is exact mirror with $H_t \ge \text{EffectiveBottom}$):
1. If `t - ConfirmedAtIndex > p.MaxZoneAgeBars`: `Status = Expired` (terminal); cancel persistence hold and immediately remove via `RemoveAtSwapLast`.
2. Else if $C_t < \text{OriginalBottom}$ (Bearish: $C_t > \text{OriginalTop}$): `Status = Invalidated` (terminal); cancel persistence hold and immediately remove via `RemoveAtSwapLast` (IFVG promotion is omitted when running `SmcFairValueGap` alone).
3. Else if $L_t \le \text{EffectiveTop}$:
   - If `!WasInsidePrevBar`: `TouchCount++`; if `p.FvgSignalMode == SmcFvgSignalMode.OnTouch && TouchCount <= p.MaxTouchSignalsPerZone`, emit `BullishFvg = +1m`.
   - Set `WasInsidePrevBar = true`.
   - Apply `p.FillMode`:
     - `DynamicShrink`: `EffectiveTop = Math.Min(EffectiveTop, L_t)`; if `EffectiveTop <= OriginalBottom` $\to$ `Status = Filled` (terminal), else `Status = PartialFill`.
     - `HalfConsequentEncroachment`: if $L_t \le (\text{OriginalTop} + \text{OriginalBottom}) / 2\text{m}$ $\to$ `Status = Filled` (terminal), else `Status = PartialFill`.
     - `Full`: if $L_t \le \text{OriginalBottom}$ $\to$ `Status = Filled` (terminal), else `Status = PartialFill`.
   - **`Filled` Hold Cancellation & Immediate Removal**: Upon transitioning to `Filled`, any active persistence hold (`OnCreation` or an earlier touch) is terminated immediately (`CancelHold` at bar `t`); however, when `OnTouch` fires on bar `t` and the same bar also completes `Filled`, bar `t` itself remains lit (`+1m`/`-1m`) and persistence is truncated from `t + 1` onward (`CancelHoldAfterBar`). Terminal `Filled` records are then immediately removed via `RemoveAtSwapLast`.
4. Else ($L_t > \text{EffectiveTop}$): set `WasInsidePrevBar = false`.
- **Capacity Guard (`MaxActiveZones`, default `50` per polarity)**: Because terminal records (`Expired`/`Filled`/`Invalidated`) are removed immediately on transition, capacity eviction selects the oldest remaining live zone ordered by `(ConfirmedAtIndex, ZoneId)` ascending.
- **Validation & History-Window Note (`MaxZoneAgeBars = 500`)**: Engine entry calls `p.Validate()` fail-fast; Screener warmup stays floored at `GetRequiredWarmupBars() = max(500, N_min)`. Under the default `500`-bar lifetime, comparing charts with shorter vs. longer loaded history (e.g., 500 vs. 2,000 bars) can show boundary differences when 400–500-bar-old unfilled zones remain active or newly expire near the evaluation window.

## 4. Parameters & Boundary Contract (`CoreSmcFvgParameter`)
| Property | Type | Default | Range | Unit |
| :--- | :--- | :--- | :--- | :--- |
| `DirectionMode` | `PatternDirectionMode` | `Both` | Defined enum | — |
| `AtrPeriod` | `int` | `14` | `[2, 200]` | bars |
| `FvgMinAtrMultiplier` | `decimal` | `0.20m` | `[0.0, 5.0]` | ATR multiple |
| `FvgMinPercent` | `decimal` | `0.1m` | `[0.0, 5.0]` | % |
| `FillMode` | `SmcFvgFillMode` | `DynamicShrink` | `Full` / `HalfConsequentEncroachment` / `DynamicShrink` | — |
| `FvgSignalMode` | `SmcFvgSignalMode` | `OnCreation` | `OnCreation` / `OnTouch` | — |
| `MaxTouchSignalsPerZone` | `int` | `1` | `[1, 10]` | touches |
| `MaxZoneAgeBars` | `int` | `500` | `[20, 5000]` | bars |
| `MaxActiveZones` | `int` | `50` | `[5, 200]` | zones/polarity |
| `SignalPersistenceBars` | `int` | `0` | `[0, 50]` | bars |
