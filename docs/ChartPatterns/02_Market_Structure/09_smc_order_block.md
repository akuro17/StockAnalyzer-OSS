# SMC Order Block (`SmcOrderBlock`) — Strict Formal Specification (v3.0)
[Canonical SMC specification revision](SMC_SPEC_VERSION.md)

- **Category**: `Market Structure`
- **IndicatorType**: `SmcOrderBlock` (Display: `"SMC Order Block"`)
- **Indicator Class**: `CoreSmcOrderBlockIndicator : CorePatternEngineIndicatorBase`
- **Parameter Class**: `CoreSmcOrderBlockParameter : CoreSmcOrderBlockParameterBase` (`StockAnalyzer.Core/Models/Parameters/CoreSmcOrderBlockParameter.cs`)
- **Visible Sub-Window & Data-Tab Series**: `DemandOb` (`+1m`, `#FF26A69A`), `SupplyOb` (`-1m`, `#FFEF5350`)
- **Hidden Screener/Backtest Helper Series**: `Main` (`{null, 0m, 1m}`), `Direction` (`{null, -1m, 0m, +1m}`)
- **Minimum Required History $N_{\min}$**: `max(21, AtrPeriod + 3, 7)` (default `21` bars; all series `Main`, `Direction`, `DemandOb`, `SupplyOb` emit `null` when $t + 1 < N_{\min}$)
- **Common Mathematical Definitions**: [00_COMMON_MATHEMATICAL_DEFINITIONS.md](../00_COMMON_MATHEMATICAL_DEFINITIONS.md)

## Visual Reference

![SMC Order Block](../../ChartPatterns_Images/02_Market_Structure/09_smc_order_block.webp)

> [!NOTE]
> This chart image is a conceptual visual illustration for reference only. Actual detection results depend on the strict mathematical rules, parameters, and market data, and may not match this illustration.

## 1. Pattern Overview
Identifies institutional Supply and Demand Order Blocks as the last qualifying opposing candle preceding a confirmed `BOS` or `CHoCH` structural break, and tracks discrete retest mitigations, expiry, invalidation, or promotion to Breaker Block.

## 2. Creation Trigger & Origin Candle Scan (Step 6)
- **Single OB Per Structural Event**: Executed **at most once per bar `t`** ONLY when `StructureShiftAnalysis.Events` emits a `Bos` or `Choch` event at bar $t$ (MSS is an attribute on that same event, preventing duplicate OBs).
- **Backward Scan Bounds**:
  - `preProtectedBar = (t > 0) ? analysis.ProtectedSwingBar[t - 1] : -1` (`DEC-2` Option A: zero mutation of `StructureShiftEngine.cs`).
  - `scanStart = (preProtectedBar >= 0 && preProtectedBar < t) ? Math.Max(preProtectedBar, t - p.MaxObLookbackBars) : Math.Max(0, t - p.MaxObLookbackBars)`.
- **Demand Order Block (`Direction == +1`)**:
  - Scan $k = t - 1$ down to `scanStart`, skipping any bar where `!ctx.IsValid(k)`.
  - **ATR Guard**: If `p.MinObBodyAtrRatio > 0m` and (`!PatternMath.TryAtrCtx(ctx, k - 1, p.AtrPeriod, out decimal atr, out _)` or `atr <= 0m`), bar $k$ is skipped for **both** Primary and Fallback selection. If no bar in `[scanStart, t - 1]` passes the ATR check when `MinObBodyAtrRatio > 0m`, no OB is emitted.
  - Primary match: largest $k$ with $C_k < O_k$ AND (`p.MinObBodyAtrRatio == 0m` OR $B_k \ge p.\text{MinObBodyAtrRatio} \cdot \text{atr}$).
  - Fallback if no primary match: eligible bar in `[scanStart, t - 1]` (ATR check relaxed only when `p.MinObBodyAtrRatio == 0m`) with minimum $L_k$ (tie-break: **largest `k`**, closest to break bar).
  - If all bars in `[scanStart, t - 1]` violate the OHLC or ATR guard, emit no OB.
- **Supply Order Block (`Direction == -1`)**: Exact mirror ($C_k > O_k$, fallback maximum $H_k$, tie-break largest $k$).
- **Zone Bounds (`ZoneRangeMode`)**:
  - `FullCandle`: `OriginalBottom = EffectiveBottom = L_k`, `OriginalTop = EffectiveTop = H_k`.
  - `BodyOnly`: `OriginalBottom = EffectiveBottom = Math.Min(O_k, C_k)`, `OriginalTop = EffectiveTop = Math.Max(O_k, C_k)`.
- **Target Separation**: When running `SmcOrderBlock` (`targetBreaker == false`), internal Liquidity Sweep / internal `IsDisplacement` / Breaker promotion evaluations are skipped (`PrecededBySweepOrShift` applies only to `SmcBreakerBlock`).

## 3. Duration, Capacity & Eviction
- **Expiry**: `t - ConfirmedAtIndex > p.MaxZoneAgeBars` $\to$ `Expired` (terminal); immediately removed from active buffer via `RemoveAtSwapLast`. Engine entry runs `p.Validate()`, and Screener warmup stays `GetRequiredWarmupBars() = max(500, N_min)`. Under the default `500`-bar limit, comparing shorter vs. longer loaded history (e.g., 500 vs. 2,000 bars) can reflect boundary differences from 400–500-bar-old zones.
- **Capacity Guard (`MaxActiveZones`, default `50` per polarity)**: Because terminal records (`Expired`/`Invalidated`) are immediately removed on transition, eviction selects the oldest remaining live zone ordered by `(ConfirmedAtIndex, ZoneId)` ascending.

## 4. Mitigation, Discrete Touch Debounce & Invalidation (Step 3, `t > ConfirmedAtIndex`)
Evaluated in reverse buffer order (`idx--`). Let `intersects = (L_t <= OriginalTop) && (H_t >= OriginalBottom)`:
1. If `t - ConfirmedAtIndex > p.MaxZoneAgeBars`: `Status = Expired`; cancel active persistence hold (`timeline.InvalidateFrom`) and immediately remove via `RemoveAtSwapLast`.
2. Else if Demand OB and $C_t < \text{OriginalBottom}$ (Supply OB: $C_t > \text{OriginalTop}$):
   - Cancel active OB persistence hold (`timeline.InvalidateFrom`); set `Status = Invalidated` (terminal) and immediately remove via `RemoveAtSwapLast`.
3. Else if `intersects`:
   - `Status = Touched`.
   - If `!WasInsidePrevBar`: `TouchCount++`; if `p.ObSignalMode == SmcObSignalMode.OnTouch && TouchCount <= p.MaxTouchSignalsPerZone`, emit `DemandOb = +1m` (or `SupplyOb = -1m`).
   - Set `WasInsidePrevBar = true`.
4. Else (`!intersects`): set `WasInsidePrevBar = false`.
- **Creation Signal Mode**: If `p.ObSignalMode == SmcObSignalMode.OnCreation`, emit `DemandOb = +1m` / `SupplyOb = -1m` at Step 6 (`t = ConfirmedAtIndex`).

## 5. Parameters & Boundary Contract (`CoreSmcOrderBlockParameter`)
| Property | Type | Default | Range | Unit |
| :--- | :--- | :--- | :--- | :--- |
| `DirectionMode` | `PatternDirectionMode` | `Both` | Defined enum | — |
| `ZigZagThresholdPercent` | `decimal` | `5.0m` | `[0.5, 30.0]` | % |
| `AtrPeriod` | `int` | `14` | `[2, 200]` | bars |
| `ZoneRangeMode` | `SmcZoneRangeMode` | `FullCandle` | `FullCandle` / `BodyOnly` | — |
| `MaxObLookbackBars` | `int` | `20` | `[3, 100]` | bars |
| `MinObBodyAtrRatio` | `decimal` | `0.20m` | `[0.0, 2.0]` | ATR multiple |
| `ObSignalMode` | `SmcObSignalMode` | `OnTouch` | `OnTouch` / `OnCreation` | — |
| `MaxTouchSignalsPerZone` | `int` | `1` | `[1, 10]` | touches |
| `MaxZoneAgeBars` | `int` | `500` | `[20, 5000]` | bars |
| `MaxActiveZones` | `int` | `50` | `[5, 200]` | zones/polarity |
| `SignalPersistenceBars` | `int` | `0` | `[0, 50]` | bars |
