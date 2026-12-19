# SMC Inversion FVG (`SmcInversionFvg`) — Strict Formal Specification (v3.0)
[Canonical SMC specification revision](SMC_SPEC_VERSION.md)

- **Category**: `Market Structure`
- **IndicatorType**: `SmcInversionFvg` (Display: `"SMC Inversion FVG (IFVG)"`)
- **Indicator Class**: `CoreSmcInversionFvgIndicator : CorePatternEngineIndicatorBase`
- **Parameter Class**: `CoreSmcInversionFvgParameter : CoreSmcFvgParameterBase` (`StockAnalyzer.Core/Models/Parameters/CoreSmcInversionFvgParameter.cs`)
- **Visible Sub-Window & Data-Tab Series**: `BullishIfvg` (`+1m`, `#FF26A69A`), `BearishIfvg` (`-1m`, `#FFEF5350`)
- **Hidden Screener/Backtest Helper Series**: `Main` (`{null, 0m, 1m}`), `Direction` (`{null, -1m, 0m, +1m}`)
- **Minimum Required History $N_{\min}$**: `max(21, AtrPeriod + 3)` (default `21` bars; all series `Main`, `Direction`, `BullishIfvg`, `BearishIfvg` emit `null` when $t + 1 < N_{\min}$)
- **Common Mathematical Definitions**: [00_COMMON_MATHEMATICAL_DEFINITIONS.md](../00_COMMON_MATHEMATICAL_DEFINITIONS.md)

## Visual Reference

![SMC Inversion FVG (IFVG)](../../ChartPatterns_Images/02_Market_Structure/06_smc_inversion_fvg_ifvg.webp)

> [!NOTE]
> This chart image is a conceptual visual illustration for reference only. Actual detection results depend on the strict mathematical rules, parameters, and market data, and may not match this illustration.

## 1. Pattern Overview
An unexpired Fair Value Gap whose immutable outer boundary (`OriginalBottom` / `OriginalTop`) is breached on a closing basis, flipping polarity from support imbalance to resistance (`BearishIfvg`) or resistance imbalance to support (`BullishIfvg`). Prior wick fills (including 50% CE or 100% full wick penetration without a closing break) do NOT disqualify an `SmcInversionFvg` candidate.

## 2. Inversion Eligibility & `Original` Bound Restoration (Step 3)
- **Strict Decoupling from `FillMode`**: While `SmcInversionFvg` is running (`targetIfvg == true`), the pre-inversion `FairValueGap` stage skips all `FillMode` wick-fill / shrink / `Filled` checks (`OriginalTop` and `OriginalBottom` remain intact). ONLY `Expired` (`t - ConfirmedAtIndex > MaxZoneAgeBars`) or a closing break transitions the FVG stage (`t > ConfirmedAtIndex`).
- **Bullish FVG $\to$ Bearish IFVG**: Triggered when $C_t < \text{OriginalBottom}$.
  - Mutate: `Type = SmcZoneType.InversionFvg`, `Status = SmcZoneStatus.Inverted`, `Direction = SmcDirection.Bearish`, `EffectiveTop = OriginalTop`, `EffectiveBottom = OriginalBottom`, `FlippedAtIndex = t`, `TouchCount = 0`, `WasInsidePrevBar = false`.
  - If `p.IfvgSignalMode == SmcIfvgSignalMode.OnInversion`: emit `BearishIfvg = -1m` at bar `t`.
- **Bearish FVG $\to$ Bullish IFVG**: Triggered when $C_t > \text{OriginalTop}$.
  - Exact mirror (`Direction = SmcDirection.Bullish`, emits `BullishIfvg = +1m` if `OnInversion`).

## 3. Age Clock, Eviction & Single-Inversion Terminal Invariant
- **Age Clock**: Measured strictly from **`t - FlippedAtIndex > p.MaxZoneAgeBars`** (combined two-stage FVG + IFVG lifetime is bounded by $2 \times \text{MaxZoneAgeBars}$). Under the default `500`-bar limit (`GetRequiredWarmupBars() = max(500, N_min)`), differences in loaded chart history length (e.g., 500 vs. 2,000 bars) can affect boundary continuity when 400–500-bar-old zones remain alive.
- **No Double Inversion**: Closing beyond the far side of an IFVG transitions it to terminal `Invalidated` (never flips back to an FVG).
- **Immediate Terminal Removal & Eviction (`MaxActiveZones`)**: In reverse scan (`idx--`), any terminal FVG (`Expired`) or terminal IFVG (`Expired` / `Invalidated`) is immediately removed via `RemoveAtSwapLast`. Live capacity eviction compares `(EffectiveAgeAnchor, ZoneId)` ascending so same-bar multi-inversions sharing `FlippedAtIndex` evict deterministically by smallest `ZoneId`.

## 4. Retest Mitigation & Terminal Re-Invalidation (Step 3, `t > FlippedAtIndex`)
Let `intersects = (L_t <= OriginalTop) && (H_t >= OriginalBottom)`:
1. If `t - FlippedAtIndex > p.MaxZoneAgeBars`: `Status = Expired` (terminal); cancel persistence hold (`timeline.InvalidateFrom`) and immediately remove via `RemoveAtSwapLast`.
2. Else if Bullish IFVG and $C_t < \text{OriginalBottom}$ (Bearish IFVG: $C_t > \text{OriginalTop}$): `Status = Invalidated` (terminal); cancel persistence hold (`timeline.InvalidateFrom`) and immediately remove via `RemoveAtSwapLast`.
3. Else if `intersects`:
   - `Status = Touched`.
   - If `!WasInsidePrevBar`: `TouchCount++`; if `p.IfvgSignalMode == SmcIfvgSignalMode.OnRetest && TouchCount <= p.MaxTouchSignalsPerZone`, emit `BullishIfvg = +1m` (or `BearishIfvg = -1m`).
   - Set `WasInsidePrevBar = true`.
4. Else (`!intersects`): set `WasInsidePrevBar = false`.

## 5. Parameters & Boundary Contract (`CoreSmcInversionFvgParameter`)
Shares base gap/duration bounds via `CoreSmcFvgParameterBase` (excludes `FillMode` and `FvgSignalMode`). Engine entry enforces `p.Validate()`.

| Property | Type | Default | Range | Unit |
| :--- | :--- | :--- | :--- | :--- |
| `DirectionMode` | `PatternDirectionMode` | `Both` | Defined enum | — |
| `AtrPeriod` | `int` | `14` | `[2, 200]` | bars |
| `FvgMinAtrMultiplier` | `decimal` | `0.20m` | `[0.0, 5.0]` | ATR multiple |
| `FvgMinPercent` | `decimal` | `0.1m` | `[0.0, 5.0]` | % |
| `IfvgSignalMode` | `SmcIfvgSignalMode` | `OnInversion` | `OnInversion` / `OnRetest` | — |
| `MaxTouchSignalsPerZone` | `int` | `1` | `[1, 10]` | touches |
| `MaxZoneAgeBars` | `int` | `500` | `[20, 5000]` | bars |
| `MaxActiveZones` | `int` | `50` | `[5, 200]` | zones/polarity |
| `SignalPersistenceBars` | `int` | `0` | `[0, 50]` | bars |
