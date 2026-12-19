# SMC Breaker Block (`SmcBreakerBlock`) — Strict Formal Specification (v3.0)
[Canonical SMC specification revision](SMC_SPEC_VERSION.md)

- **Category**: `Market Structure`
- **IndicatorType**: `SmcBreakerBlock` (Display: `"SMC Breaker Block"`)
- **Indicator Class**: `CoreSmcBreakerBlockIndicator : CorePatternEngineIndicatorBase`
- **Parameter Class**: `CoreSmcBreakerBlockParameter : CoreSmcOrderBlockParameterBase` (`StockAnalyzer.Core/Models/Parameters/CoreSmcBreakerBlockParameter.cs`)
- **Visible Sub-Window & Data-Tab Series**: `BullishBreaker` (`+1m`, `#FF26A69A`), `BearishBreaker` (`-1m`, `#FFEF5350`)
- **Hidden Screener/Backtest Helper Series**: `Main` (`{null, 0m, 1m}`), `Direction` (`{null, -1m, 0m, +1m}`)
- **Minimum Required History $N_{\min}$**: `max(21, AtrPeriod + 3, 7)` (default `21` bars; all series `Main`, `Direction`, `BullishBreaker`, `BearishBreaker` emit `null` when $t + 1 < N_{\min}$)
- **Common Mathematical Definitions**: [00_COMMON_MATHEMATICAL_DEFINITIONS.md](../00_COMMON_MATHEMATICAL_DEFINITIONS.md)

## Visual Reference

![SMC Breaker Block](../../ChartPatterns_Images/02_Market_Structure/10_smc_breaker_block.webp)

> [!NOTE]
> This chart image is a conceptual visual illustration for reference only. Actual detection results depend on the strict mathematical rules, parameters, and market data, and may not match this illustration.

## 1. Pattern Overview
A failed Order Block (constructed per [09_smc_order_block.md](09_smc_order_block.md) §2, including the strict ATR guard when `MinObBodyAtrRatio > 0m`) that was originally backed by a Liquidity Sweep or Structure Shift (`PrecededBySweepOrShift == true`) and is subsequently invalidated on a closing basis, flipping its polarity from Support to Resistance (`BearishBreaker`) or Resistance to Support (`BullishBreaker`).
- **Breaker Qualification (`PrecededBySweepOrShift`)**: `true` iff a same-direction internal Liquidity Sweep (`BullishSweep` for Demand OB; `BearishSweep` for Supply OB) occurred within `[t - p.SweepPrecedenceWindowBars, t]` (evaluated at break bar `t`) OR the Step 5 event was `StructureShiftKind.Choch` OR `IsDisplacement(t)` was `true`. Per `DEC-5`, internal Sweep uses `DirectionMode = Both`, `SignalPersistenceBars = 0` (raw sweep bars only), and skips EQH/EQL merge on unavailable/`0m` ATR (`DEC-W7` 7b); internal `IsDisplacement` uses `CoreSmcMssParameter` defaults (`AtrPeriod = p.AtrPeriod`). Both take their thresholds, bar counts and pool limits from the `PatternSpecConstants` defaults for every `SmcBreakerBlock` instance and use `AtrPeriod = p.AtrPeriod`; neither reads the parameters of any `SmcLiquiditySweep` or `SmcMarketStructureShift` indicator instance (the engine receives only `CoreSmcBreakerBlockParameter`). Unqualified closed OBs transition to terminal `Invalidated` and are immediately removed via `RemoveAtSwapLast`.

## 2. Polarity Inversion Trigger (Step 3)
An `Active` or `Touched` Order Block with `t > ConfirmedAtIndex` and `PrecededBySweepOrShift == true` flips when:
- **Demand OB $\to$ Bearish Breaker**: $C_t < \text{OriginalBottom}$.
  - Mutate: `Type = SmcZoneType.BreakerBlock`, `Status = SmcZoneStatus.Breaker`, `Direction = SmcDirection.Bearish`, `FlippedAtIndex = t`, `TouchCount = 0`, `WasInsidePrevBar = false`.
  - If `p.BreakerSignalMode == SmcBreakerSignalMode.OnFlip`: emit `BearishBreaker = -1m` at bar `t`.
- **Supply OB $\to$ Bullish Breaker**: $C_t > \text{OriginalTop}$.
  - Mutate: `Type = SmcZoneType.BreakerBlock`, `Status = SmcZoneStatus.Breaker`, `Direction = SmcDirection.Bullish`, `FlippedAtIndex = t`, `TouchCount = 0`, `WasInsidePrevBar = false`.
  - If `p.BreakerSignalMode == SmcBreakerSignalMode.OnFlip`: emit `BullishBreaker = +1m` at bar `t`.

## 3. Age Clock, Eviction & Single-Flip Terminal Invariant
- **Age Clock**: Measured strictly from **`t - FlippedAtIndex > p.MaxZoneAgeBars`** (resets on flip so a newly promoted Breaker does not immediately expire; total two-stage OB + Breaker lifetime is bounded by $2 \times \text{MaxZoneAgeBars}$). Under the default `500`-bar limit (`GetRequiredWarmupBars() = max(500, N_min)`), comparing charts with shorter vs. longer loaded history (e.g., 500 vs. 2,000 bars) can reflect boundary differences from 400–500-bar-old zones.
- **No Double Flip**: Once a Breaker Block is closed beyond its opposite boundary, it transitions to terminal `Invalidated` and NEVER flips back into an Order Block or second Breaker.
- **Immediate Terminal Removal & Eviction (`MaxActiveZones`)**: In reverse scan (`idx--`), terminal OBs and Breakers (`Expired`/`Invalidated`) are immediately removed via `RemoveAtSwapLast`. Live capacity eviction compares `(EffectiveAgeAnchor, ZoneId)` ascending so simultaneous same-bar flips sharing `FlippedAtIndex` evict deterministically by smallest `ZoneId`.

## 4. Retest Mitigation & Terminal Re-Invalidation (Step 3, `t > FlippedAtIndex`)
Let `intersects = (L_t <= OriginalTop) && (H_t >= OriginalBottom)`:
1. If `t - FlippedAtIndex > p.MaxZoneAgeBars`: `Status = Expired` (terminal); cancel persistence hold (`timeline.InvalidateFrom`) and immediately remove via `RemoveAtSwapLast`.
2. Else if Bullish Breaker and $C_t < \text{OriginalBottom}$ (Bearish Breaker: $C_t > \text{OriginalTop}$): `Status = Invalidated` (terminal); cancel persistence hold (`timeline.InvalidateFrom`) and immediately remove via `RemoveAtSwapLast`.
3. Else if `intersects`:
   - `Status = Touched`.
   - If `!WasInsidePrevBar`: `TouchCount++`; if `p.BreakerSignalMode == SmcBreakerSignalMode.OnTouch && TouchCount <= p.MaxTouchSignalsPerZone`, emit `BullishBreaker = +1m` (or `BearishBreaker = -1m`).
   - Set `WasInsidePrevBar = true`.
4. Else (`!intersects`): set `WasInsidePrevBar = false`.

## 5. Parameters & Boundary Contract (`CoreSmcBreakerBlockParameter`)
Inherits shared OB/Breaker geometry & lifecycle bounds from `CoreSmcOrderBlockParameterBase` (excludes `ObSignalMode`). Engine entry enforces `p.Validate()`.

| Property | Type | Default | Range | Unit |
| :--- | :--- | :--- | :--- | :--- |
| `DirectionMode` | `PatternDirectionMode` | `Both` | Defined enum | — |
| `ZigZagThresholdPercent` | `decimal` | `5.0m` | `[0.5, 30.0]` | % |
| `AtrPeriod` | `int` | `14` | `[2, 200]` | bars |
| `ZoneRangeMode` | `SmcZoneRangeMode` | `FullCandle` | `FullCandle` / `BodyOnly` | — |
| `MaxObLookbackBars` | `int` | `20` | `[3, 100]` | bars |
| `MinObBodyAtrRatio` | `decimal` | `0.20m` | `[0.0, 2.0]` | ATR multiple |
| `SweepPrecedenceWindowBars` | `int` | `10` | `[1, 50]` | bars |
| `BreakerSignalMode` | `SmcBreakerSignalMode` | `OnTouch` | `OnTouch` / `OnFlip` | — |
| `MaxTouchSignalsPerZone` | `int` | `1` | `[1, 10]` | touches |
| `MaxZoneAgeBars` | `int` | `500` | `[20, 5000]` | bars |
| `MaxActiveZones` | `int` | `50` | `[5, 200]` | zones/polarity |
| `SignalPersistenceBars` | `int` | `0` | `[0, 50]` | bars |
