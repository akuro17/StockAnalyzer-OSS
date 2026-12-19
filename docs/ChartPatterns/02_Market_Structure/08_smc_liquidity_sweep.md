# SMC Liquidity Sweep (`SmcLiquiditySweep`) — Strict Formal Specification (v3.0)
[Canonical SMC specification revision](SMC_SPEC_VERSION.md)

- **Category**: `Market Structure`
- **IndicatorType**: `SmcLiquiditySweep` (Display: `"SMC Liquidity Sweep"`)
- **Indicator Class**: `CoreSmcLiquiditySweepIndicator : CorePatternEngineIndicatorBase`
- **Parameter Class**: `CoreSmcLiquiditySweepParameter` (`StockAnalyzer.Core/Models/Parameters/CoreSmcLiquiditySweepParameter.cs`)
- **Visible Sub-Window & Data-Tab Series**: `BullishSweep` (`+1m`, `#FF26A69A`), `BearishSweep` (`-1m`, `#FFEF5350`)
- **Hidden Screener/Backtest Helper Series**: `Main` (`{null, 0m, 1m}`), `Direction` (`{null, -1m, 0m, +1m}`)
- **Minimum Required History $N_{\min}$**: `max(21, AtrPeriod + 3, LeftBars + RightBars + 1)` (default `21` bars; all series `Main`, `Direction`, `BullishSweep`, `BearishSweep` emit `null` when $t + 1 < N_{\min}$)
- **Common Mathematical Definitions**: [00_COMMON_MATHEMATICAL_DEFINITIONS.md](../00_COMMON_MATHEMATICAL_DEFINITIONS.md)

## Visual Reference

![SMC Liquidity Sweep](../../ChartPatterns_Images/02_Market_Structure/08_smc_liquidity_sweep.webp)

> [!NOTE]
> This chart image is a conceptual visual illustration for reference only. Actual detection results depend on the strict mathematical rules, parameters, and market data, and may not match this illustration.

## 1. Pattern Overview
Detects institutional stop-runs (Liquidity Sweeps) against causal Swing High/Low pools (`SingleHigh`/`SingleLow`), clustered Equal Highs/Lows (`EqualHighs`/`EqualLows`), and internal trend `Inducement` traps, supporting both single-bar wick sweeps and bounded multi-bar close recoveries (`PendingSweep` FSM).

## 2. Liquidity Pool Formation & Inducement (Step 2)
At bar $t \ge L + R$, `SmcPivotExtractor` evaluates candidate bar $i = t - R$ (`PivotIndex = i`, `ConfirmedAtIndex = t`):
- **Cross-Field Parameter Validation**: `CoreSmcLiquiditySweepParameter.Validate()` and engine entry `RunLiquiditySweep` enforce `MinEqualSwingIntervalBars <= MaxEqualSwingIntervalBars` (throwing `ArgumentOutOfRangeException` on violation).
- **ATR Guard for Clustering (`LiquidityAtrMultiplier > 0m`)**:
  - Evaluates $\text{atrOk} = \text{PatternMath.TryAtrCtx}(ctx, t - 1, p.\text{AtrPeriod}, \text{out atr}, \text{out } \_) \land \text{atr} > 0\text{m}$.
  - If $p.\text{LiquidityAtrMultiplier} > 0\text{m}$ and `!atrOk`, EQH/EQL clustering is **skipped** (`bestIdx = -1`), registering the swing directly as a standalone pool (`SingleHigh`/`SingleLow`, or `Inducement` if eligible) so sweep tracking remains uninterrupted.
  - Otherwise, dual-floor tolerance is $\text{atrTerm} = p.\text{LiquidityAtrMultiplier} > 0\text{m} \;?\; p.\text{LiquidityAtrMultiplier} \cdot \text{atr} : 0\text{m}$ and $\epsilon_t = \max\left(\frac{p.\text{LiquidityPercentTolerance}}{100\text{m}} \cdot P_i,\; \text{atrTerm}\right)$.
- **Buy-Side Clustering ($SH_i$, $P_i = H_i$) — Unilateral Band & Immutable Anchor $P_1$**:
  - Because prior bars strictly exceeding `pool.Price` already transition `Active` Buy-side pools out of `Active`, clustering effectively spans $[P_1 - \epsilon_t, P_1]$ (Sell-side mirror: $[P_1, P_1 + \epsilon_t]$). Scan `Active` buy-side pools (`SingleHigh` / `EqualHighs`) satisfying:
    1. `p.MinEqualSwingIntervalBars <= i - pool.LastPivotIndex <= p.MaxEqualSwingIntervalBars`,
    2. `t - pool.ConfirmedAtIndex <= p.MaxPoolAgeBars`,
    3. $|H_i - \text{pool.Price}| \le \epsilon_t$.
  - **Multi-Pool Deterministic Tie-Break**: Smallest $|H_i - \text{pool.Price}|$ (nearest), then largest `ConfirmedAtIndex` (newest), then largest `PoolId`.
  - **Merge**: Promote to `EqualHighs`, `TouchCount++`, `LastPivotIndex = i`. **`pool.Price` ($P_1$) and `ConfirmedAtIndex` ($t_1$) stay fixed** (prevents chaining drift and keeps shallow-wick breaks detectable as `SingleHigh`).
  - **Create**: If no match, add `SingleHigh` (`Price = H_i`, `AnchorPivotIndex = LastPivotIndex = i`, `ConfirmedAtIndex = t`, `TouchCount = 1`).
  - **Sell-Side Mirror ($SL_i$, $P_i = L_i$)**: Exact mirror (`SingleLow` / `EqualLows`, immutable initial $P_1$).
- **Inducement Tagging (Strict Causal Index & `CHoCH` Reset Order — `DEC-7`)**:
  - Driven by `StructureShiftAnalysis` (`TrendState`, `ProtectedSwingBar`) using explicit `DirectionMode = Both`.
  - Step 2 evaluates **`t > 0`** state at **`t - 1`** (`priorTrend = TrendState[t - 1]`, `priorProtectedBar = ProtectedSwingBar[t - 1]`, and the `lastBosBarIndex` carried from `t - 1`) **BEFORE** Step 5 processes any `CHoCH` (which resets `lastBosBarIndex = -1`) or `BOS` (`lastBosBarIndex = t`) occurring at bar $t$.
  - In `Bullish` trend (`+1`) with `lastBosBarIndex >= 0`, `!inducementRegisteredForCurrentBos`, `protectedLowBar >= 0`: the **first** confirmed $SL_i$ with **`i > lastBosBarIndex`** AND **`t > lastBosBarIndex`** AND $L_i > \text{ctx}[\text{protectedLowBar}].\text{Low}$ is tagged `SmcLiquidityType.Inducement` and sets `inducementRegisteredForCurrentBos = true` (resets to `false` on next BOS or CHoCH).
  - In `Bearish` trend (`-1`): exact mirror ($SH_i$ with $H_i < \text{ctx}[\text{protectedHighBar}].\text{High}$).

## 3. Duration, Age & Capacity Guard
- **Pool Age Expiry (`ConfirmedAtIndex` Unified Clock)**: `t - pool.ConfirmedAtIndex > p.MaxPoolAgeBars` $\to$ `Expired` (terminal) uniformly for both `Active` and `PendingSweep` pools (`GetRequiredWarmupBars() = max(500, N_min)`). Under the default `500`-bar limit (`MaxPoolAgeBars = 500`), comparing charts with shorter vs. longer loaded history (e.g., 500 vs. 2,000 bars) can reflect whether a 400–500-bar-old pool remains active near convergence boundaries.
- **OHLC-Invalid Wait Termination**: If an OHLC-invalid bar occurs while a pool is in `PendingSweep`, the bar cannot recover cleanly and subsequent valid evaluation past `deadlineBar` transitions that pool to terminal `Consumed` without wedging subsequent evaluations.
- **Capacity Guard (`MaxActivePools`, default `50` per side)**: Evict `Expired`/`Consumed`/`Swept` first, then `Active`, then `PendingSweep`, in each pass selecting `(ConfirmedAtIndex, PoolId)` ascending.

## 4. Exhaustive `SmcLiquidityStatus` State Transition Table (Step 4a)
Evaluated strictly for pools with `ConfirmedAtIndex < t` when `ctx.IsValid(t)` is `true` (top-to-bottom priority):

| Current State | Condition (Sell-Side Pool $\to$ `BullishSweep = +1m`; Buy-Side Pool $\to$ `BearishSweep = -1m` mirrors $L_t < P, C_t \ge P$ to $H_t > P, C_t \le P$) | Next State | Signal Emitted |
| :--- | :--- | :--- | :--- |
| `Swept` / `Consumed` / `Expired` | Any | Unchanged (terminal) | None |
| `Active` / `PendingSweep` | `t - ConfirmedAtIndex > p.MaxPoolAgeBars` | `Expired` | None |
| `Active` | $L_t < P_{\text{liq}} \;\land\; C_t \ge P_{\text{liq}}$ | `Swept` | `BullishSweep` (`+1`) if pool type enabled |
| `Active` | $C_t < P_{\text{liq}} \;\land\; p.\text{MaxSweepLookbackBars} == 1$ | `Consumed` | None |
| `Active` | $C_t < P_{\text{liq}} \;\land\; p.\text{MaxSweepLookbackBars} > 1$ | `PendingSweep` (`PendingSinceIndex = t`) | None |
| `Active` | Otherwise ($L_t \ge P_{\text{liq}}$) | `Active` | None |
| `PendingSweep` | $C_t \ge P_{\text{liq}} \;\land\; t \le \text{PendingSinceIndex} + p.\text{MaxSweepLookbackBars} - 1$ | `Swept` | `BullishSweep` (`+1`) if pool type enabled |
| `PendingSweep` | $C_t < P_{\text{liq}} \;\land\; t \ge \text{PendingSinceIndex} + p.\text{MaxSweepLookbackBars} - 1$ | `Consumed` | None |
| `PendingSweep` | $C_t < P_{\text{liq}} \;\land\; t < \text{PendingSinceIndex} + p.\text{MaxSweepLookbackBars} - 1$ | `PendingSweep` | None |

## 5. Pool Type Filter & Simultaneous Outside-Bar Rule
- Pool type enablement gates: `IncludeSingleSwings` (`SingleHigh`/`SingleLow`), `IncludeEqualHighsLows` (`EqualHighs`/`EqualLows`), `IncludeInducement` (`Inducement`).
- On an outside bar sweeping both a Sell-Side and a Buy-Side pool, `BullishSweep = +1m` and `BearishSweep = -1m` both emit simultaneously, `Main = 1m`, and hidden `Direction` breaks ties via `PatternEventTimeline` spec 1.2.

## 6. Parameters & Boundary Contract (`CoreSmcLiquiditySweepParameter`)
| Property | Type | Default | Range | Unit |
| :--- | :--- | :--- | :--- | :--- |
| `DirectionMode` | `PatternDirectionMode` | `Both` | Defined enum | — |
| `ZigZagThresholdPercent` | `decimal` | `5.0m` | `[0.5, 30.0]` | % |
| `LeftBars` / `RightBars` | `int` | `3` / `3` | `[1, 50]` | bars |
| `AtrPeriod` | `int` | `14` | `[2, 200]` | bars |
| `MinSwingProminenceAtrRatio` | `decimal` | `0.0m` | `[0.0, 5.0]` | ATR multiple |
| `LiquidityAtrMultiplier` | `decimal` | `0.15m` | `[0.0, 5.0]` | ATR multiple |
| `LiquidityPercentTolerance` | `decimal` | `0.3m` | `[0.0, 5.0]` | % |
| `MinEqualSwingIntervalBars` | `int` | `5` | `[2, 30]` | bars |
| `MaxEqualSwingIntervalBars` | `int` | `60` | `[10, 200]` | bars |
| `MaxSweepLookbackBars` | `int` | `2` | `[1, 5]` | bars |
| `IncludeSingleSwings` / `IncludeEqualHighsLows` / `IncludeInducement` | `bool` | `true` | `bool` | — |
| `MaxPoolAgeBars` | `int` | `500` | `[20, 5000]` | bars |
| `MaxActivePools` | `int` | `50` | `[5, 200]` | pools/side |
| `SignalPersistenceBars` | `int` | `0` | `[0, 50]` | bars |
