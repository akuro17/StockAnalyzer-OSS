# StockAnalyzer API Specification

```yaml
id: api_specification_0001
kind: api
scope: StockAnalyzer API Specification
definition:
  items:
  - subject: Version
    value: v4.6.0
  - subject: Version History
    value: 'v4.6.0: Added Section 43 (Point-in-Time Fundamentals & Periodic Rebalance Backtest SSoT Contract), 6 MCP tools (sa_get_fundamentals, sa_run_rebalance_backtest, sa_get_notes_status, sa_list_note_changes, sa_upsert_notes_bulk, sa_list_trashed_notes), and unified DataDirectoryLayout count to 38.'
  - subject: Versioning Policy
    value: 'SemVer specification versioning: bump minor (x.Y.0) for new sections, indicators, or public APIs; bump patch (x.y.Z) for wording clarifications or fixes without API additions.'
  - subject: DSL Built-in Functions
    value: '1051 total (787 native + 264 ind_* bridge; CalculatorVersion 11; see api_specification_0230)'
  - subject: Target
    value: Core Library Indicators, Pipeline, and Infrastructure
```

---

## 1. Overview & Architecture Reference

```yaml
id: api_specification_0002
kind: api
scope: 1. Overview & Architecture Reference
definition:
  items:
  - clauses:
    - subject: This document
      relation: defines
      value: core calculation engines, indicator parameters, and infrastructure contracts in StockAnalyzer.
  - subject: Design constraints and rendering standards are defined in
  - subject: Architecture SSoT
    value: 'SA_ARCHITECTURE_RULES.md (OCP, Type Safety, DI)'
  - subject: Performance SSoT
    value: 'SA_RENDERING_PERFORMANCE.md (ZeroAllocation, Coordinate Transforms)'
  - subject: IPC SSoT
    value: 'SA_PYTHON_IPC.md (Process Lifecycle, Named Pipes)'
```

### Core Interface Contract
[api_specification_resource_001](formula_code_reference_policy.md#api_specification_resource_001)

---

## 2. Indicator Catalog by Category

```yaml
id: api_specification_0003
kind: api
scope: 2. Indicator Catalog by Category
definition:
  items:
  - value: Indicator count SSoT is defined in `IndicatorType` enum.
```

| Category | Representative Indicators |
|---|---|
| Moving Averages | SMA, EMA, DEMA, TEMA, VWMA, KAMA, AMA, VIDYA, ClothoidMovingAverage, T3, McGinleyDynamic |
| Oscillators | RSI, MACD, Stoch, CCI, ROC, DPO, RVI, KST, PPO, HilbertSine, Autocorrelation, ER, ClothoidOscillator, Ratiocator, TSI, StochRSI |
| Trends | ADX, Aroon, SuperTrend, MESA, Donchian, Ichimoku, ParabolicSAR, Renko, Kagi, P&F, TLB, FFTTrendFilter, SSA, HilbertTrendline, ClassicPivotPoints, ChandelierExit |
| Volatility | BB, ATR, ChaikinVolatility, YangZhang, TrueHigh, TrueLow, TrueRange, ParkinsonVolatility, RogersSatchellVolatility |
| Volume | Volume, OBV, VPT, VWAP, RollingVWAP, CMF, CoreVolume, KVO |
| Chart (profile levels) | VolumeProfileLevels |
| Chart (block chart overlays, time-series; record `api_specification_block_chart_overlays`) | Renko, PointAndFigure, Kagi, ThreeLineBreak (the four `IndicatorType` values are also the non-time-series ChartTypes; the indicators are separate registrations) |
| Price Series | Price |
| Statistics / Econometrics | EGARCH, Cointegration, GARCH(1,1), HurstExponent, ShannonEntropy, HiddenMarkovModel, ARIMA, Correlation, CrossCorrelation, RollingBeta, RollingAlpha, RollingRSquared, PairRatio, PairSpread, CrossTickerDtw, PACF, RankCorrelation, MansfieldRS |
| Statistical Functions (window of returns or prices; definitions in `docs/indicators_formulas.md`, records 0593-0607) | SkewnessKurtosis, Skewness, Kurtosis, JarqueBera, LjungBoxQ, DownsideDeviation, BipowerVariation, ADFStationarity, VarianceRatio, QuantileBands, TheilSenRegression (Period 5-70), CornishFisherVaR |
| DSL Indicator Expansion (2026-11-27; definitions in `docs/indicators_formulas.md`, section DSL Indicator Expansion) | Statistics: KpssStationarity, TreynorRatio, InformationRatio, TrackingError, RollingCovariance, OneSampleTTest, TwoSampleTTest, KsTwoSampleTest, MannWhitneyUTest, KlDivergence. Risk: RollingSharpe, RollingMaxDrawdown. Moving average overlays: TrimmedMA, WinsorizedMA, HuberMA, BiweightMA, GeometricMA, HarmonicMA. Regression overlays: PolynomialRegression, NonlinearRegression |
| Pattern Recognition | BOS/CHoCH, Classical Candlesticks, ML Chart Patterns, DTW, Granville's Law, Harmonic, AutoElliottWave, HoughTrendStrength, HoughTrendAngle |
| Risk & Portfolio | VaR, CVaR, Variance, StdDev, Portfolio Manager |
| Mathematical & Signal Processing | Hilbert Transform, Hilbert Sine, Hilbert Trendline, Hilbert Trend vs Cycle Mode, Fourier Transform, FFT Cycle, IFFT Instantaneous Phase, IFFT Instantaneous Amplitude, IFFT Band-Pass Filter |

---

## 3. Moving Average Indicators

### SMA (Simple Moving Average)

```yaml
id: api_specification_0004
kind: api
scope: 3. Moving Average Indicators / SMA (Simple Moving Average)
definition:
  items:
  - subject: Class
    value: '`CoreSmaIndicator`'
  - subject: Target Window
    value: Main
  - subject: Parameters
    value: '`Period` (int, default: 25)'
  - subject: Formula
```

[api_specification_resource_002](formula_code_reference_policy.md#api_specification_resource_002)

### EMA (Exponential Moving Average)

```yaml
id: api_specification_0005
kind: api
scope: 3. Moving Average Indicators / EMA (Exponential Moving Average)
definition:
  items:
  - subject: Class
    value: '`CoreEmaIndicator`'
  - subject: Target Window
    value: Main
  - subject: Parameters
    value: '`Period` (int, default: 12)'
  - subject: Series Start
    value: 'Calculated in one sequential pass from the first bar of the series passed in (no chunking or parallel splitting; `CalculateParallelUsageGuardTests`); the value at bar i depends only on bars 0..i, and on the series start only through the decaying seed (`indicators_formulas_resource_026`).'
  - subject: Formula
```

[api_specification_resource_003](formula_code_reference_policy.md#api_specification_resource_003)
[api_specification_resource_004](formula_code_reference_policy.md#api_specification_resource_004)
[api_specification_resource_005](formula_code_reference_policy.md#api_specification_resource_005)

### DEMA (Double Exponential Moving Average)

```yaml
id: api_specification_0006
kind: api
scope: 3. Moving Average Indicators / DEMA (Double Exponential Moving Average)
definition:
  items:
  - subject: Class
    value: '`CoreDemaIndicator`'
  - subject: Target Window
    value: Main
  - subject: Parameters
    value: '`Period` (int, default: 20)'
  - subject: Formula
```

[api_specification_resource_006](formula_code_reference_policy.md#api_specification_resource_006)
[api_specification_resource_007](formula_code_reference_policy.md#api_specification_resource_007)
[api_specification_resource_008](formula_code_reference_policy.md#api_specification_resource_008)

### TEMA (Triple Exponential Moving Average)

```yaml
id: api_specification_0007
kind: api
scope: 3. Moving Average Indicators / TEMA (Triple Exponential Moving Average)
definition:
  items:
  - subject: Class
    value: '`CoreTemaIndicator`'
  - subject: Target Window
    value: Main
  - subject: Parameters
    value: '`Period` (int, default: 20)'
  - subject: Formula
```

[api_specification_resource_009](formula_code_reference_policy.md#api_specification_resource_009)
[api_specification_resource_010](formula_code_reference_policy.md#api_specification_resource_010)
[api_specification_resource_011](formula_code_reference_policy.md#api_specification_resource_011)
[api_specification_resource_012](formula_code_reference_policy.md#api_specification_resource_012)

### KAMA (Kaufman Adaptive Moving Average)

```yaml
id: api_specification_0008
kind: api
scope: 3. Moving Average Indicators / KAMA (Kaufman Adaptive Moving Average)
definition:
  items:
  - subject: Class
    value: '`CoreKamaIndicator`'
  - subject: Target Window
    value: 'Main (Overlay: `IsOverlay => true`)'
  - subject: Parameters
    value: '`Period` (int, default: 10, domain: [1, 10000]), `Fast` (int, default: 2, domain: [1, 1000]), `Slow` (int, default:
      30, domain: [1, 10000])'
  - subject: Mathematical Constraint
    clauses:
    - fact: $1 \le Fast < Slow$.
    - fact: Transient protection clamps $Fast' = \max(1, Slow - 1)$ during single-field UI settings commit cycles.
  - subject: Complexity Contract
    clauses:
    - fact: Time complexity $O(T)$, space complexity $O(N)$ via $(N+1)$ price buffer and $N$ diff buffer;
    - fact: zero heap reallocation via pre-allocated list capacity.
  - subject: State Machine Rules
    items:
    - subject: Null Input Bypass
      clauses:
      - conditional_rule: If $P_t$ is null, emit null;
      - fact: internal buffers, rolling sums, and valid count are not advanced.
    - subject: Warmup Boundary
      clauses:
      - fact: Indices $0 \dots Period-1$ emit null.
      - fact: At valid count equal to $Period$, initial SMA is recorded as internal state only and emits null.
      - fact: Recurrence evaluation begins at valid count $Period + 1$ (index $Period$ for contiguous data).
  - subject: Formula
```

[api_specification_resource_013](formula_code_reference_policy.md#api_specification_resource_013)
[api_specification_resource_014](formula_code_reference_policy.md#api_specification_resource_014)
[api_specification_resource_015](formula_code_reference_policy.md#api_specification_resource_015)
[api_specification_resource_016](formula_code_reference_policy.md#api_specification_resource_016)
[api_specification_resource_017](formula_code_reference_policy.md#api_specification_resource_017)

### AMA (Adaptive Moving Average)

```yaml
id: api_specification_0009
kind: api
scope: 3. Moving Average Indicators / AMA (Adaptive Moving Average)
definition:
  items:
  - subject: Class
    value: '`CoreAmaIndicator`'
  - subject: Target Window
    value: 'Main (Overlay: `IsOverlay => true`)'
  - subject: Parameters
    value: '`Period` (int, default: 10, domain: [2, 10000]), `Fast` (int, default: 2, domain: [1, 1000]), `Slow` (int, default:
      30, domain: [2, 10000])'
  - subject: Mathematical Constraint
    clauses:
    - fact: $1 \le Fast < Slow, Period \ge 2$.
    - fact: Parameter validation strictly enforces $Fast < Slow$ and $Period \ge 2$ in `CoreAmaParameter`.
    - fact: Transient protection clamps $Fast' = \max(1, Slow - 1)$ during single-field UI settings commit cycles.
  - subject: Complexity Contract
    clauses:
    - fact: Time complexity $O(T)$, space complexity $O(N)$ via $(N+1)$ price buffer and $N$ diff buffer;
    - fact: zero heap reallocation via pre-allocated list capacity.
  - subject: State Machine Rules
    items:
    - subject: Null Input Bypass
      clauses:
      - conditional_rule: If $P_t$ is null, emit null;
      - fact: internal buffers, rolling sums, and valid count are not advanced.
    - subject: Warmup Boundary
      clauses:
      - fact: Indices $0 \dots Period-1$ emit null.
      - fact: At valid count equal to $Period$, initial SMA is recorded as internal state only and emits null.
      - fact: Recurrence evaluation begins at valid count $Period + 1$ (index $Period$ for contiguous data).
  - subject: Formula
```

[api_specification_resource_018](formula_code_reference_policy.md#api_specification_resource_018)
[api_specification_resource_019](formula_code_reference_policy.md#api_specification_resource_019)
[api_specification_resource_020](formula_code_reference_policy.md#api_specification_resource_020)
[api_specification_resource_021](formula_code_reference_policy.md#api_specification_resource_021)
[api_specification_resource_022](formula_code_reference_policy.md#api_specification_resource_022)

### VIDYA (Variable Index Dynamic Average)

```yaml
id: api_specification_0010
kind: api
scope: 3. Moving Average Indicators / VIDYA (Variable Index Dynamic Average)
definition:
  items:
  - subject: Class
    value: '`CoreVidyaIndicator`'
  - subject: Target Window
    value: 'Main (Overlay: `IsOverlay => true`)'
  - subject: Reference
    value: Tushar Chande (1994/1995), *The New Technical Trader* (CMO-based Variant, distinct from the 1992 StdDev variant)
  - subject: Parameters
    value: '`SmoothPeriod` ($N$, int, default: 9, domain: [1, 10000], practical: [2, 500]), `CmoPeriod` ($M$, int, default:
      9, domain: [1, 10000], practical: [2, 500])'
  - subject: Mathematical Specification
    items:
    - clauses:
      - fact: Tushar Chande's momentum-adaptive moving average.
      - fact: Modulates the base exponential smoothing factor by the absolute value of the Chande Momentum Oscillator ($|CMO_t|$).
      - fact: During strong directional trends ($|CMO_t| \approx 1.0$), the smoothing factor reaches at most the responsiveness
          of a standard $N$-period EMA ($\alpha_t \le K$).
      - fact: During choppy, directionless periods ($|CMO_t| \approx 0$), the smoothing factor approaches zero, significantly
          suppressing noise and short-term fluctuations.
  - subject: Complexity Contract
    clauses:
    - fact: Time complexity $O(T)$ overall ($O(1)$ per bar), space complexity $O(M)$ rented via `ArrayPool<decimal>.Shared`;
    - fact: zero heap array allocation;
    - fact: zero heap reallocation via pre-allocated list capacity.
  - subject: State Machine Rules
    items:
    - subject: Null Input Bypass
      clauses:
      - conditional_rule: If $P_t$ is null, emit null;
      - fact: internal buffers, rolling sums, and valid count are not advanced.
    - subject: Warmup & Seed Boundary
      items:
      - value: Indices $0 \dots M-1$ emit null.
      - value: 'At index $M-1$ (valid count equal to $M$), the initial seed is computed from the first $M$ prices of the target
          series (`PriceSource`):'
```

[api_specification_resource_023](formula_code_reference_policy.md#api_specification_resource_023)

```yaml
id: api_specification_0011
kind: api
scope: 3. Moving Average Indicators / VIDYA (Variable Index Dynamic Average)
definition:
  items:
  - subject: Recurrence evaluation begins at index $M$ (valid count $M+1$, where $M$ differences have elapsed)
```

[api_specification_resource_024](formula_code_reference_policy.md#api_specification_resource_024)

```yaml
id: api_specification_0012
kind: api
scope: 3. Moving Average Indicators / VIDYA (Variable Index Dynamic Average)
definition:
  items:
  - subject: Zero-volatility Guard
    clauses:
    - conditional_rule: When $UpSum_t + DnSum_t = 0$ (all price changes across the $M$ window are 0), $CMO_t = 0 \implies
        \alpha_t = 0 \implies VIDYA_t = VIDYA_{t-1}$.
    - fact: In the complete absence of price movement, freezing the indicator at its previous value is mathematically and
        intuitively consistent.
  - subject: CMO Scale
    value: Evaluated directly as a ratio in $[-1.0, 1.0]$ (mathematically equivalent to standard percentage / 100).
  - subject: Formula
```

[api_specification_resource_025](formula_code_reference_policy.md#api_specification_resource_025)
[api_specification_resource_026](formula_code_reference_policy.md#api_specification_resource_026)
[api_specification_resource_027](formula_code_reference_policy.md#api_specification_resource_027)
[api_specification_resource_028](formula_code_reference_policy.md#api_specification_resource_028)
[api_specification_resource_029](formula_code_reference_policy.md#api_specification_resource_029)

### Rolling VWAP (Rolling Volume Weighted Average Price)

```yaml
id: api_specification_0013
kind: api
scope: 3. Moving Average Indicators / Rolling VWAP (Rolling Volume Weighted Average Price)
definition:
  items:
  - subject: Class
    value: '`CoreRollingVwapIndicator`'
  - subject: Target Window
    value: 'Main (Overlay: `IsOverlay => true`)'
  - subject: Category
    value: Volume
  - subject: Parameters
    value: '`Period` ($N$, int, default: 20, domain: [1, 10000]), `PriceSource` (`PriceType`, default: `PriceType.Typical`)'
  - subject: Mathematical Specification
    items:
    - clauses:
      - fact: Calculates the volume-weighted average price over a trailing sliding window of $N$ bars.
      - fact: Weights price by volume to reflect true market traded value over a finite lookback horizon.
  - subject: Complexity Contract
    clauses:
    - fact: Time complexity $O(T)$ overall ($O(1)$ per-bar sliding updates), space complexity $O(1)$ auxiliary memory;
    - fact: zero heap array allocation inside calculation loop.
  - subject: State Machine Rules
    items:
    - subject: Null Input Guard
      conditional_rule: If any price $P_{t-i}$ in the trailing window $[t-N+1, t]$ is null, emit null.
    - subject: Warmup Boundary
      clauses:
      - fact: Indices $0 \dots N-2$ emit null.
      - fact: Evaluation begins at index $N-1$.
    - subject: Zero-Volume Guard
      conditional_rule: If $\sum_{i=0}^{N-1} V_{t-i} = 0$, emit null (prevents division by zero).
    - subject: $N=1$ Identity
      conditional_rule: For $N=1$, $\text{Rolling VWAP}_t = P_t$ for all $V_t > 0$.
  - subject: Formula
```

[api_specification_resource_030](formula_code_reference_policy.md#api_specification_resource_030)
[api_specification_resource_031](formula_code_reference_policy.md#api_specification_resource_031)

### Clothoid Moving Average

```yaml
id: api_specification_clothoid_ma
kind: api
scope: 3. Moving Average Indicators / Clothoid Moving Average
definition:
  items:
  - subject: Class
    value: '`CoreClothoidMovingAverageIndicator`'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Parameters
    value: '`Period` (int, default: 20), `PriceSource` (PriceType, default: Close), `OffsetRatio` (double, default: 0.85), `SigmaBandwidth` (double, default: 2.0)'
  - subject: Output Series
    value: 'Main (Price), EffectiveLag (Diagnostic, Chart-Suppressed), EffectiveSampleSize (Diagnostic, Chart-Suppressed)'
```

---

## 4. Oscillator Indicators

### RSI (Relative Strength Index)

```yaml
id: api_specification_0014
kind: api
scope: 4. Oscillator Indicators / RSI (Relative Strength Index)
definition:
  items:
  - subject: Class
    value: '`CoreRsiIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`Period` (int, default: 14)'
  - subject: Output Range
    value: $[0, 100]$
  - subject: Series Start
    value: 'Calculated in one sequential pass from the first bar of the series passed in (no chunking or parallel splitting); the value at bar i depends only on bars 0..i, and on the series start only through the decaying seed (`indicators_formulas_resource_045`).'
  - subject: Zero Boundary
    value: 'Exact comparison, no tolerance, independent of the price scale: AvgGain and AvgLoss both 0 gives 50, only AvgLoss 0 gives 100, only AvgGain 0 gives 0 (`indicators_formulas_resource_045`; the Python reference `RelativeStrengthIndex.py` follows the same rule).'
  - subject: Formula
```

[api_specification_resource_032](formula_code_reference_policy.md#api_specification_resource_032)
[api_specification_resource_033](formula_code_reference_policy.md#api_specification_resource_033)
[api_specification_resource_034](formula_code_reference_policy.md#api_specification_resource_034)
[api_specification_resource_035](formula_code_reference_policy.md#api_specification_resource_035)

### MACD (Moving Average Convergence Divergence)

```yaml
id: api_specification_0015
kind: api
scope: 4. Oscillator Indicators / MACD (Moving Average Convergence Divergence)
definition:
  items:
  - subject: Class
    value: '`CoreMacdIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`FastPeriod` (int, default: 12), `SlowPeriod` (int, default: 26), `SignalPeriod` (int, default: 9)'
  - subject: Series Start
    value: 'Calculated in one sequential pass from the first bar of the series passed in (no chunking or parallel splitting); MACD, Signal and Histogram at bar i depend only on bars 0..i, and on the series start only through the decaying seeds (`indicators_formulas_resource_050`).'
  - subject: Formula
```

[api_specification_resource_036](formula_code_reference_policy.md#api_specification_resource_036)
[api_specification_resource_037](formula_code_reference_policy.md#api_specification_resource_037)
[api_specification_resource_038](formula_code_reference_policy.md#api_specification_resource_038)

### Stochastic Oscillator

```yaml
id: api_specification_0016
kind: api
scope: 4. Oscillator Indicators / Stochastic Oscillator
definition:
  items:
  - subject: Class
    value: '`CoreStochasticIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`KPeriod` (int, default: 14), `DPeriod` (int, default: 3), `Smooth` (int, default: 3)'
  - subject: Output Range
    value: $[0, 100]$
  - subject: Output Series
    value: '`Main` and `Slow %K` (`CoreStochasticIndicator.SlowKSeriesName`) carry Slow %K; `Slow %D` (`CoreStochasticIndicator.SlowDSeriesName`) carries Slow %D; `PercentK` and `PercentD` are aliases of the same values'
  - subject: Formula
```

[api_specification_resource_039](formula_code_reference_policy.md#api_specification_resource_039)
[api_specification_resource_040](formula_code_reference_policy.md#api_specification_resource_040)

### DPO (Detrended Price Oscillator)

```yaml
id: api_specification_0017
kind: api
scope: 4. Oscillator Indicators / DPO (Detrended Price Oscillator)
definition:
  items:
  - subject: Class
    value: '`CoreDpoIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`Period` (int, default: 20)'
  - subject: Formula
```

[api_specification_resource_041](formula_code_reference_policy.md#api_specification_resource_041)

### RVI (Relative Vigor Index)

```yaml
id: api_specification_0018
kind: api
scope: 4. Oscillator Indicators / RVI (Relative Vigor Index)
definition:
  items:
  - subject: Class
    value: '`CoreRviIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`Period` (int, default: 10)'
  - subject: Formula
```

[api_specification_resource_042](formula_code_reference_policy.md#api_specification_resource_042)
[api_specification_resource_043](formula_code_reference_policy.md#api_specification_resource_043)
[api_specification_resource_044](formula_code_reference_policy.md#api_specification_resource_044)

### Autocorrelation (Rolling Pearson Autocorrelation)

```yaml
id: api_specification_0019
kind: api
scope: 4. Oscillator Indicators / Autocorrelation (Rolling Pearson Autocorrelation)
definition:
  items:
  - subject: Class
    value: '`CoreAutocorrelationIndicator`'
  - subject: IndicatorType
    value: '`IndicatorType.Autocorrelation` (86)'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    items:
    - subject: '`Period` (int, default'
      value: '30, range: 10..500): Window size $W$'
    - subject: '`Lag` (int, default'
      value: '0, range: 0..200): Fixed lag $k$ (0 activates Auto Dominant Cycle Detection)'
    - subject: '`MinLag` (int, default'
      value: '5, range: 2..50): Minimum lag to search in Auto mode'
    - subject: '`MaxLag` (int, default'
      value: '50, range: 5..200): Maximum lag to search in Auto mode'
    - subject: '`Threshold` (double, default'
      value: '0.30, range: 0.0..1.0): Minimum correlation for valid cycle peak'
    - subject: '`MinProminence` (double, default'
      value: '0.01, range: 0.0..0.5): Minimum peak prominence over neighbors'
    - subject: '`SmoothingPeriod` (int, default'
      value: '5, range: 1..50): EMA smoothing period for detected cycle'
    - subject: '`FallbackPeriod` (int, default'
      value: '20, range: 2..200): Default fallback cycle period'
    - subject: '`SelectionMode` (`AutocorrelationPeakSelectionMode`, default'
      value: '`MaxCorrelation`)'
    - subject: '`FallbackPolicy` (`AutocorrelationFallbackPolicy`, default'
      value: '`HoldPrevious`)'
    - subject: '`MaxHoldBars` (int, default'
      value: '5, range: 1..50): Maximum bars to hold previous cycle'
    - subject: '`CalculationMode` (`CorrelationCalculationMode`, default'
      value: '`PriceLevel`)'
    - subject: '`PriceSource` (`PriceType`, default'
      value: '`Close`)'
  - subject: Output Series
    items:
    - subject: Main Series (`Autocorrelation` / `PeakCorrelation`)
      value: Rolling Pearson correlation $[-1.0, +1.0]$ (null on zero variance)
    - subject: '`Period` / `DominantPeriod`'
      value: Extracted cycle period in bars (Fractional/Smoothed, direct driver for Adaptive indicators)
    - subject: RawPeriod
      value: Discrete peak lag with parabolic sub-bin interpolation
  - subject: Formula
```

[api_specification_resource_045](formula_code_reference_policy.md#api_specification_resource_045)

### ER (Efficiency Ratio / Kaufman Efficiency Ratio)

```yaml
id: api_specification_0020
kind: api
scope: 4. Oscillator Indicators / ER (Efficiency Ratio / Kaufman Efficiency Ratio)
definition:
  items:
  - subject: Class
    value: '`CoreEfficiencyRatioIndicator`'
  - subject: IndicatorType
    value: '`IndicatorType.EfficiencyRatio` (87)'
  - subject: Target Window
    value: 'Sub (Oscillator: `IsOverlay => false`)'
  - subject: Parameters
    value: '`Period` (int, default: 10, domain: [2, 10000]), `PriceSource` (`PriceType`, default: `PriceType.Close`)'
  - subject: Mathematical Constraint
    clauses:
    - fact: $Period \ge 2$.
    - fact: Parameter validation strictly enforces $Period \ge 2$ in `CoreEfficiencyRatioParameter` to prevent degenerate
        binary flag behavior at $Period = 1$.
  - subject: Output Range
    clauses:
    - fact: Bounded in $[0.0, 1.0]$.
    - fact: Default sub-panel Y-axis limits are explicitly constrained to `MinValue = 0.0m`, `MaxValue = 1.0m`.
  - subject: Reference Thresholds
    value: Fast/Trending $\ge 0.60$, Choppy/Noise $\le 0.30$.
  - subject: Complexity Contract
    clauses:
    - fact: Time complexity $O(T)$ overall ($O(1)$ per-bar sliding ring buffer updates), space complexity $O(N)$ via ring
        buffers;
    - fact: zero heap allocation in loop.
  - subject: State Machine Rules
    items:
    - subject: Null Input Bypass
      clauses:
      - conditional_rule: If $P_t$ is null, emit null;
      - fact: internal ring buffers, rolling sum, and valid count are not advanced.
    - subject: Warmup Boundary
      clauses:
      - fact: Indices $0 \dots Period-1$ emit null.
      - fact: Evaluation begins at index $Period$ (valid count $Period + 1$).
    - subject: Zero-volatility Guard
      conditional_rule: If $Volatility_t = 0$ (all prices identical), emit $0.0m$ to prevent division by zero.
    - subject: Clamp Guard
      value: Evaluated as $\text{Math.Clamp}(\Delta P_t / Volatility_t, 0.0m, 1.0m)$ to strictly guarantee bounded output
        contract.
  - subject: Formula
```

[api_specification_resource_046](formula_code_reference_policy.md#api_specification_resource_046)
[api_specification_resource_047](formula_code_reference_policy.md#api_specification_resource_047)

### Clothoid Oscillator

```yaml
id: api_specification_clothoid_oscillator
kind: api
scope: 4. Oscillator Indicators / Clothoid Oscillator
definition:
  items:
  - subject: Class
    value: '`CoreClothoidOscillatorIndicator`'
  - subject: Target Window
    value: Sub (SubPanel)
  - subject: Parameters
    value: '`Period` (int, default: 20), `SignalPeriod` (int, default: 9), `PriceSource` (PriceType, default: Close), `DecayAlpha` (double, default: 1.5), `ScaleFactor` (double, default: 100.0)'
  - subject: Output Series
    value: 'Main (Curvature Rate Oscillator), Signal (EMA), Histogram (Main - Signal), RawCurvatureRate (Diagnostic, Chart-Suppressed)'
```

### Ratiocator (Relative Strength Ratio)

```yaml
id: api_specification_ratiocator
kind: api
scope: 4. Oscillator Indicators / Ratiocator (Relative Strength Ratio)
definition:
  items:
  - subject: Class
    value: '`CoreRatiocatorIndicator` (`ICrossTickerIndicator`)'
  - subject: Target Window
    value: Sub (SubPanel)
  - subject: Parameters
    value: '`ComparisonSymbol` (string, required), `ComparisonPriceSource` (PriceType, default: Close), `CalculationMode` (RatiocatorCalculationMode, default: RollingRatio), `LookbackPeriod` (int, default: 20), `SmoothingPeriod` (int, default: 10)'
  - subject: Output Series
    value: 'Main (Values: Rolling Ratio, Raw Ratio, or Normalized Ratio), Signal (EMA of Main)'
  - subject: Interfaces
    value: '`ICrossTickerIndicator`, `ICrossTickerParameter` (implemented by `CoreRatiocatorParameter`)'
  - subject: Alignment
    value: 'The comparison symbol''s bars are matched to the chart bars by calendar date (`PriceDataHelper.ExtractDateAlignedPriceSeries`, as PairRatio and PairSpread do): no look-ahead, no fill, a missing date gives no value. The chart and `sa_calculate_indicators` pass the output of `ComparisonDataAligner` (forward fill of at most 30 bars, outside the indicator), for which this is the same series as before. An explicit series (`_explicitSeriesB`, `CalculateSeriesCore`) has no dates and stays end-aligned by position. `NormalizedRatio` takes `R_0` from the first bar the indicator is given (the Screener reads the full stored history for it). Pinned by `CoreRatiocatorAlignmentTests`. Available in the Screener (api_specification_0210).'
```

---

## 5. Trend Indicators

### ADX (Average Directional Index)

```yaml
id: api_specification_0021
kind: api
scope: 5. Trend Indicators / ADX (Average Directional Index)
definition:
  items:
  - subject: Class
    value: '`CoreAdxIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`Period` (int, default: 14)'
  - subject: Formula
```

[api_specification_resource_048](formula_code_reference_policy.md#api_specification_resource_048)
[api_specification_resource_049](formula_code_reference_policy.md#api_specification_resource_049)
[api_specification_resource_050](formula_code_reference_policy.md#api_specification_resource_050)

### Aroon

```yaml
id: api_specification_0022
kind: api
scope: 5. Trend Indicators / Aroon
definition:
  items:
  - subject: Class
    value: '`CoreAroonIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`Period` (int, default: 25)'
  - subject: Formula
```

[api_specification_resource_051](formula_code_reference_policy.md#api_specification_resource_051)
[api_specification_resource_052](formula_code_reference_policy.md#api_specification_resource_052)

### Parabolic SAR

```yaml
id: api_specification_0023
kind: api
scope: 5. Trend Indicators / Parabolic SAR
definition:
  items:
  - subject: Class
    value: '`ParabolicSarIndicator` (Core: `CoreParabolicSarIndicator`)'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Parameters
    value: '`AccelerationStart` (decimal, default: 0.02), `AccelerationStep` (decimal, default: 0.02), `AccelerationMax` (decimal,
      default: 0.20)'
  - subject: Formula
```

[api_specification_resource_053](formula_code_reference_policy.md#api_specification_resource_053)

### MESA (MESA Adaptive Moving Average)

```yaml
id: api_specification_0024
kind: api
scope: 5. Trend Indicators / MESA (MESA Adaptive Moving Average)
definition:
  items:
  - subject: Class
    value: '`MesaIndicator` (Core: `CoreMesaIndicator`)'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Parameters
    value: '`FastLimit` (double, default: 0.5), `SlowLimit` (double, default: 0.05); constraint 0 < SlowLimit <= FastLimit <= 1 (violation fails the calculation)'
  - subject: Execution
    value: Python IPC via `CalculateAsync`.
  - subject: Output
    value: MAMA (MESA Adaptive Moving Average) and FAMA (Following Adaptive Moving Average).
```

### Three Line Break

```yaml
id: api_specification_0025
kind: api
scope: 5. Trend Indicators / Three Line Break
definition:
  items:
  - subject: Class
    value: '`ThreeLineBreakIndicator`'
  - subject: Target Window
    value: Main (Overlay / Custom Render)
  - subject: Parameters
    value: '`LineBreakCount` (int, default: 3), `ThreeLineBreakMinMove` (decimal, default: 0)'
```

### Area Chart

```yaml
id: api_specification_0026
kind: api
scope: 5. Trend Indicators / Area Chart
definition:
  items:
  - subject: Class
    value: '`AreaChartRenderer`'
  - subject: Target Window
    value: Main
  - subject: Features
    value: LOD Adaptive Fill (stops fill when bar width < 2px), Dynamic Alpha Scaling based on theme luminance, Fixed-Price
      Projection Line.
```

### Relative Comparison Chart

```yaml
id: api_specification_0027
kind: api
scope: 5. Trend Indicators / Relative Comparison Chart
definition:
  items:
  - subject: Class
    value: '`RelativePerformanceRenderer`'
  - subject: Target Window
    value: Main
  - subject: Features
    value: Dynamic Rebase at viewport `VisualStartIndex`, Snapshot SSoT via `ComparisonChartSnapshot`, Leader-Line Y-Axis
      labels.
```

### Spread Mode

```yaml
id: api_specification_0028
kind: api
scope: 5. Trend Indicators / Spread Mode
definition:
  items:
  - subject: Class
    value: '`SpreadRenderer`'
  - subject: Target Window
    value: Main
  - subject: Features
    value: 'Zero-Allocation string formatting, dynamic Y-axis auto-scaling, off-screen baseline badge (`Base: 0.00 ↑/↓`),
      8px safety margins, physical pixel snapping (`MathF.Floor(v) + 0.5f`).'
```

### Z-Score Comparison

```yaml
id: api_specification_0029
kind: api
scope: 5. Trend Indicators / Z-Score Comparison
definition:
  items:
  - subject: Class
    value: '`ZScoreComparisonRenderer`'
  - subject: Target Window
    value: Main
  - subject: Features
    value: Statistical clipping at $\pm 3.5\sigma$, baseline alignment to $0.0\sigma$, font weighting for readability.
```

### Renko

```yaml
id: api_specification_0030
kind: api
scope: 5. Trend Indicators / Renko
definition:
  items:
  - subject: Class
    value: '`RenkoIndicator`'
  - subject: Target Window
    value: Main (Overlay / Custom Render)
  - subject: Parameters
    value: '`BrickSize` (decimal, default: 10.0)'
  - subject: Optimization
    value: ZeroAllocation buffer pooling via `_renkoSeriesBufferPool`, index-based `for` iteration via `SeriesNamesList`.
```

### Kagi

```yaml
id: api_specification_0031
kind: api
scope: 5. Trend Indicators / Kagi
definition:
  items:
  - subject: Class
    value: '`KagiIndicator`'
  - subject: Target Window
    value: Main (Overlay / Custom Render)
  - subject: Parameters
    value: '`ReversalAmount` (decimal, default: 10.0)'
```

### Point & Figure (P&F)

```yaml
id: api_specification_0032
kind: api
scope: 5. Trend Indicators / Point & Figure (P&F)
definition:
  items:
  - subject: Class
    value: '`PointAndFigureIndicator`'
  - subject: Target Window
    value: Main (Overlay / Custom Render)
  - subject: Parameters
```

### Block Chart Overlays (Renko, Point & Figure, Kagi, Three Line Break as time-series indicators)

```yaml
id: api_specification_block_chart_overlays
kind: api
scope: 5. Trend Indicators / Block Chart Overlays (IndicatorType.Renko, PointAndFigure, Kagi, ThreeLineBreak registered as time-series overlay indicators); StockAnalyzer.Core/Models/Indicators/Chart
definition:
  items:
  - subject: Classes
    value: 'CoreRenkoChartIndicator, CorePointAndFigureChartIndicator, CoreKagiChartIndicator, CoreThreeLineBreakChartIndicator, each marked [StockAnalyzerIndicator(IndicatorType.X)] and derived from CoreBlockChartOverlayIndicatorBase (IsOverlay = true). Parameters: CoreRenkoChartParameter, CorePointAndFigureChartParameter, CoreKagiChartParameter, CoreThreeLineBreakChartParameter (the class names are persisted and never renamed). The legacy *Overlay indicator classes and the ZeroAllocation RenkoIndicator / KagiIndicator / PointAndFigureIndicator / ThreeLineBreakIndicator records above are unchanged and separate.'
  - subject: Registration
    value: 'Category Chart, Style Step, UseUpDownColors true (Up #00B050, Down #FF0000), IsEnabled false, IndicatorTimeframeSupport.NotApplicable (IndicatorTimeframePolicy), still refused by AiChartUndrawableTypes (no AI chart image drawing). Default settings: DefaultCoreIndicatorSettings; price-native in FeatureChannelNormalizationDefaults.'
  - subject: Calculate
    signature: 'IIndicatorResult Calculate(IReadOnlyList<CoreCandleData> candles)'
    inputs: 'candles in ascending time order; a null list fails as every indicator, an empty list gives an empty result.'
    outputs: 'series Main (public alias Close), Reversal, Update (Renko and Point and Figure only) and IsUpTrend, every one with exactly one entry per input candle (decimal?, price-native; IsUpTrend 1 or 0). CustomData is always null.'
    errors: 'Configure validates the parameter per field (ArgumentOutOfRangeException); a configuration for which no positive size can ever be resolved gives all null quietly.'
    preconditions: 'Settings independent of GlobalChartSettings; the size of Auto ATR and Percentage is fixed once at the anchor bar (definition: docs/indicators_formulas.md, Block Chart Overlays).'
    postconditions:
    - 'Causal and non-repainting: appending candles never changes an earlier output. Null before the first block.'
    - 'An invalid candle (Close, High or Low not above zero, or High below Low) gives null in every series including IsUpTrend and leaves the engine, the anchor and the size untouched.'
    - 'IsUpTrend is not a public property of the indicator, so it is not an output name or a feature channel; it is suppressed from the chart range and the Data tab (IndicatorChartSuppression).'
  - subject: Shared building blocks
    value: 'AutoBoxSizeCalculator.TryCalculateStrict (additive; Calculate is unchanged), BlockChartOverlayMapper.Map, BlockChartSizingSpec, IBlockChartBarEngine with RenkoBarEngine, PointAndFigureBarEngine, KagiBarEngine and ThreeLineBreakBarEngine, RenkoLevels.TryDescribe, PointAndFigureLevels.TryDescribeColumn, KagiLevels.ReversalPrice, BlockChartOverlayTypes (the one set of the four types: Contains, All, and IsHiddenOn(chartType, type) = the rule "not drawn and not part of the price axis on a non-time-series main chart", used by the renderer routing and both price-axis loops of ChartDataSnapshot; IndicatorTimeframePolicy.BlockIndicatorTypes is built from All), BlockChartBarState.UpTrendFlag / DownTrendFlag (the values of IsUpTrend) and BlockChartDirection (the engine direction values).'
  - subject: Drawing and Data tab
    value: 'BlockChartOverlayRenderer (docs/SA_UI_INTERACTION.md section 61). The setting DotSize (CoreIndicatorSettings, diameter in pixels, default 4.5, 2 to 20, visual only) sets the size of the Reversal and Update dots. The Data tab shows the generic indicator rows Close, Reversal and Update (DisplayFormat.Price); the Count, Date and Days rows of the non-time-series chart types are not part of the overlays.'
  - subject: Verification
    value: 'Tests/StockAnalyzer.Core.Tests/BlockChart (prefix differential tests against the existing calculators and the converter, contract, indicator and persistence tests), Tests/StockAnalyzer.Avalonia.Tests (BlockChartOverlayRendererTests, DataWindowBlockChartOverlayTests, BlockChartOverlayLocalizationTests), IndicatorRegistrationCatalogCharacterizationTests and ScreenerDefaultParameterCacheParityTests (owner-approved additive re-pins).'
```

### Trend Dates (Renko, Point & Figure, Kagi, Three Line Break)

```yaml
id: api_specification_0032_trend_dates
kind: api
scope: 5. Trend Indicators / Trend Dates (Data tab rows of Renko, Point & Figure, Kagi, Three Line Break)
definition:
  items:
  - subject: ElementDates
    signature: 'StockAnalyzer.Core.Models.ElementDates(DateTime Start, DateTime End)'
    value: 'readonly record struct. Start = date of the source candle that created the Kagi segment or Point and Figure column. End = date of the source candle that last extended it (equal to Start when never extended).'
  - subject: Producers
    value: 'KagiConverter.Convert(..., List<KagiCandleData> outputBuffer, List<ElementDates>? elementDatesBuffer = null) and PointAndFigureConverter.Convert(..., List<CoreCandleData> outputBuffer, ChartRoundingMode roundingMode = None, List<ElementDates>? elementDatesBuffer = null) fill the buffer in the order of the output; KagiCalculator and PointAndFigureCalculator pass the same pairs to ChartSegmentAdapter. Omitting the optional argument leaves every existing output unchanged.'
  - subject: ChartSegmentAdapter.ElementDates
    signature: 'ReadOnlyMemory<ElementDates> ElementDates { get; }'
    errors: 'Both constructors take a trailing optional ElementDates[]? elementDates and throw ArgumentException when its length differs from the other arrays. Empty when the producer supplied none.'
  - subject: ChartDataSnapshot.ElementDates
    signature: 'IReadOnlyList<ElementDates>? ElementDates { get; }'
    value: 'Immutable array in the order and count of AllCandles; non-null only for Kagi and Point and Figure snapshots whose producer supplied dates of the same count, null otherwise.'
  - subject: TrendDates.Describe
    signature: 'static TrendDateSpan Describe(IReadOnlyList<CoreCandleData>? series, IReadOnlyList<ElementDates>? dates, int index, ChartType chartType)'
    inputs: 'series = drawn series (ChartDataSnapshot.AllCandles); dates = ElementDates of the same count (required for PointAndFigure and Kagi); index = element position in series; chartType in {Renko, PointAndFigure, Kagi, ThreeLineBreak}.'
    outputs: 'TrendDateSpan(DateTime? ReversalDate, DateTime? UpdateDate, int? Days). TrendDateSpan.None when nothing is defined.'
    errors: 'Never throws. Returns None for a null or empty series, an index out of range, any other chart type, and PointAndFigure or Kagi without dates of the same count.'
    preconditions: 'Direction of an element is CoreCandleData.IsBullish (Close >= Open). Kagi columns come from KagiColumns.ColumnBounds.'
    postconditions:
    - 'Renko and ThreeLineBreak: UpdateDate = Timestamp of the element; ReversalDate = Timestamp of the first element of the run of the same direction, null for the first run.'
    - 'PointAndFigure: UpdateDate = dates[index].End; ReversalDate = dates[index].Start, null for index 0.'
    - 'Kagi: UpdateDate = End of the last segment of the column; ReversalDate = Start of the first segment of the column, null for the first column (the flat first segment is no run).'
    - 'Days = (UpdateDate.Date - ReversalDate.Date).Days, null when there is no ReversalDate or the result is negative. Dates are the stored DateTime values with no time zone conversion (the same calendar as the date of a time-series candle).'
  - subject: Display
    value: 'DisplayFormat.Date for both dates (yyyy-MM-dd) and DisplayFormat.Days for the days; the rows are DataWindowViewModel.TrendReversalDateText, TrendUpdateDateText and TrendDaysText.'
  - subject: Verification
    value: 'TrendDatesTests, KagiConverterVsCalculatorTest, PointAndFigureElementDatesTests, ChartDataCoordinatorElementDatesTests, DataWindowViewModelTrendDatesTests.'
```

### Reversal / Update Prices (Point & Figure, Kagi, Three Line Break)

```yaml
id: api_specification_0032_special_chart_levels
kind: api
scope: 5. Trend Indicators / Reversal and Update price rows of the Data tab (Point & Figure, Kagi, Three Line Break); StockAnalyzer.Core/Utilities/SpecialChartLevels.cs
definition:
  items:
  - subject: PointAndFigureLevels.TryDescribe
    signature: 'static bool TryDescribe(ReadOnlySpan<decimal> opens, ReadOnlySpan<decimal> highs, ReadOnlySpan<decimal> lows, ReadOnlySpan<decimal> closes, int index, decimal boxSize, int reversalAmount, out decimal reversalPrice, out decimal updatePrice)'
    inputs: 'the four spans are the columns of one chart (PointAndFigureCalculator: X column Open = bottom, Close = top; O column Open = top, Close = bottom); index = column; boxSize = EffectivePnfBoxSize; reversalAmount = PnfReversal (boxes of a reversal).'
    outputs: 'prices (decimal, price-native). X column: reversalPrice = High - reversalAmount x boxSize, updatePrice = High + boxSize. O column: reversalPrice = Low + reversalAmount x boxSize, updatePrice = Low - boxSize. Results below zero are not clamped.'
    errors: 'Never throws and never allocates. Returns false (both outputs 0) for spans of different length, an index outside the columns, boxSize <= 0, or reversalAmount < ChartConstants.MinPnfReversalAmount.'
    preconditions: 'Direction: Close above Open is X, Close below Open is O. A column of one box (Open == Close, possible with reversalAmount 1) takes the direction of the nearest earlier column that has one, flipped once per column between them (the calculator makes X and O columns alternate strictly); with no such column it is X.'
    postconditions:
    - 'reversalPrice is the boundary of the reversal condition of PointAndFigureCalculator (X: low <= top - boxSize x reversalAmount, O: high >= bottom + boxSize x reversalAmount, both inclusive), whatever ChartRoundingMode is.'
    - 'updatePrice is the nominal price of the next box, not the trigger of the extension rule of the calculator, which depends on ChartRoundingMode (equal with ChartRoundingMode.None). Owner decision D-2 = A, 2026-11-19.'
  - subject: KagiLevels.TryGetReversalPrice
    signature: 'static bool TryGetReversalPrice(IReadOnlyList<CoreCandleData>? segments, int index, decimal threshold, out decimal reversalPrice)'
    inputs: 'segments = Kagi segments in drawing order; index = a segment; threshold = EffectiveKagiReversalAmount (price-native). The column is KagiColumns.ColumnBounds(segments, index) and its last segment gives the extreme (Close) and the direction (IsBullish).'
    outputs: 'up column: reversalPrice = Close - threshold; down column: reversalPrice = Close + threshold; the price a close has to reach to reverse the column (inclusive, closes only, as KagiCalculator). Every column has its own value. Owner decision D-3 = A, 2026-11-19.'
    errors: 'Never throws. Returns false (output 0) for null segments, an index outside them, threshold <= 0, and the flat first segment (Open == Close, no direction).'
  - subject: ThreeLineBreakLevels.TryDescribe
    signature: 'static bool TryDescribe(ImmutableArray<ThreeLineBreakBlock> blocks, int index, int lineCount, out decimal reversalPrice, out int originIndex); static bool TryDescribe(IReadOnlyList<CoreCandleData> blocks, int index, int lineCount, out decimal reversalPrice, out int originIndex)'
    inputs: 'blocks = the converted Three Line Break blocks (the second overload takes them as the chart holds them: Open and Close are the block prices, High and Low their extremes); index = block k (0-based); lineCount = ThreeLineBreakLineCount.'
    outputs: 'prices (decimal, price-native). The window is the blocks max(0, k - lineCount + 1) .. k, block k included. Up block (Close at or above Open): reversalPrice = lowest Low of the window; down block: highest High of the window. originIndex = the block of the window that holds the level; with equal levels the largest index. Owner decision U-10 = B, 2026-11-29.'
    errors: 'Never throws and never allocates (generic struct sources). Returns false (reversalPrice 0, originIndex -1) for lineCount < 1, an index outside the blocks, and empty or default blocks.'
    postconditions:
    - 'reversalPrice is the level the next close has to break for a reversal; the strict comparison with the tolerance stays in StandardThreeLineBreakStrategy.ShouldReverse, which takes its threshold from ThreeLineBreakLevels.TryGetThreshold(IList<ThreeLineBreakBlock> blocks, int endIndex, bool isUp, int lineCount, out decimal threshold) (endIndex = the last block, isUp = the direction of the trend); converter behaviour is bit-identical to the former implementation.'
    - 'One definition for the converter, the block chart overlay series, the MCP sa_calculate_chart_series reversalPrice (the minimumMove widening of that tool stays in ChartSeriesCalculationService), the Data tab row and the chart line and axis label.'
  - subject: Display
    value: 'DataWindowViewModel.PointAndFigureReversalText and PointAndFigureUpdateText (grid rows 14 and 15, below the Count row), KagiReversalPriceText (grid row 9, below the Move row; shown only while ChartViewModel.KagiDataAdapter is not null, whose effective threshold it uses), ThreeLineBreakReversalText (grid row 9, the block under the pointer or the newest block); texts by DisplayFormat.Price (three decimals). KagiReversalText is the Move row. The Three Line Break renderer draws the dashed line and the axis label (0.00) for the newest block only, while it is inside the snapshot range. Owner-facing rules: docs/SA_UI_INTERACTION.md, Rows per chart type.'
  - subject: Verification
    value: 'SpecialChartLevelsTests, ThreeLineBreakLevelsTests and ThreeLineBreakReversalRuleParityTests (Core.Tests), DataWindowViewModelTests, DataWindowViewLocalizationTests and SpecialChartRendererTests (Avalonia.Tests).'
```

### Classic Pivot Points

```yaml
id: api_specification_0032_pivot
kind: api
scope: 5. Trend Indicators / Classic Pivot Points
definition:
  items:
  - subject: Class
    value: '`CoreClassicPivotPointsIndicator`'
  - subject: IndicatorType
    value: '`IndicatorType.ClassicPivotPoints`'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Parameters
    value: '`CoreClassicPivotPointsParameter` (`SourcePeriod`: `PivotSourcePeriod` `PreviousBar` (default, the previous bar) / `Week` (the last completed ISO week) / `Month` (the last completed calendar month); no yearly value). With `Week` or `Month` every bar of a period shows the levels of the previous period (null until one exists). Details: `docs/indicators_formulas.md` (Classic Pivot Points).'
  - subject: Multi-Series Outputs
    clauses:
    - fact: '`Pivot` (Main series): $P = (H + L + C) / 3$'
    - fact: '`R1`: $2P - L$'
    - fact: '`S1`: $2P - H$'
    - fact: '`R2`: $P + (H - L)$'
    - fact: '`S2`: $P - (H - L)$'
    - fact: '`R3`: $R1 + (H - L)$'
    - fact: '`S3`: $S1 - (H - L)$'
  - subject: Implementation Details
    clauses:
    - fact: Strict `decimal` precision arithmetic for all 7 levels.
    - fact: Pre-allocated list capacity matching candle count.
    - fact: Strict chronological causality using candle index $i - 1$.
    - fact: Default line colors defined in `IndicatorDefaultConstants.cs` and registered in `DefaultCoreIndicatorSettings.cs`.
```

---

## 6. Volatility Indicators

### Bollinger Bands

```yaml
id: api_specification_0033
kind: api
scope: 6. Volatility Indicators / Bollinger Bands
definition:
  items:
  - subject: Class
    value: '`CoreBollingerBandsIndicator`'
  - subject: Target Window
    value: Main
  - subject: Parameters
    value: '`Period` (int, default: 20), `Deviation` (double, default: 2.0)'
  - subject: Formula
```

[api_specification_resource_054](formula_code_reference_policy.md#api_specification_resource_054)
[api_specification_resource_055](formula_code_reference_policy.md#api_specification_resource_055)
[api_specification_resource_056](formula_code_reference_policy.md#api_specification_resource_056)
[api_specification_resource_057](formula_code_reference_policy.md#api_specification_resource_057)

### ATR (Average True Range)

```yaml
id: api_specification_0034
kind: api
scope: 6. Volatility Indicators / ATR (Average True Range)
definition:
  items:
  - subject: Class
    value: '`CoreAtrIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`Period` (int, default: 14)'
  - subject: Formula
```

[api_specification_resource_058](formula_code_reference_policy.md#api_specification_resource_058)
[api_specification_resource_059](formula_code_reference_policy.md#api_specification_resource_059)

### True High

```yaml
id: api_specification_0035
kind: api
scope: 6. Volatility Indicators / True High
definition:
  items:
  - subject: Class
    value: '`CoreTrueHighIndicator`'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Price Source
    value: '`PriceType.TrueHigh`'
  - subject: Parameters
    value: Parameterless
  - subject: Formula
```

[api_specification_resource_060](formula_code_reference_policy.md#api_specification_resource_060)
[api_specification_resource_061](formula_code_reference_policy.md#api_specification_resource_061)

### True Low

```yaml
id: api_specification_0036
kind: api
scope: 6. Volatility Indicators / True Low
definition:
  items:
  - subject: Class
    value: '`CoreTrueLowIndicator`'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Price Source
    value: '`PriceType.TrueLow`'
  - subject: Parameters
    value: Parameterless
  - subject: Formula
```

[api_specification_resource_062](formula_code_reference_policy.md#api_specification_resource_062)
[api_specification_resource_063](formula_code_reference_policy.md#api_specification_resource_063)

### True Range

```yaml
id: api_specification_0037
kind: api
scope: 6. Volatility Indicators / True Range
definition:
  items:
  - subject: Class
    value: '`CoreTrueRangeIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: Parameterless
  - subject: Formula
```

[api_specification_resource_064](formula_code_reference_policy.md#api_specification_resource_064)
[api_specification_resource_065](formula_code_reference_policy.md#api_specification_resource_065)

---

## 7. Volume Indicators

### Volume

```yaml
id: api_specification_0038
kind: api
scope: 7. Volume Indicators / Volume
definition:
  items:
  - subject: Class
    value: '`CoreVolumeIndicator`'
  - subject: Target Window
    value: Main (Sub-Panel)
  - subject: Output
    value: Raw volume sequence.
```

### VWAP (Volume Weighted Average Price)

```yaml
id: api_specification_0039
kind: api
scope: 7. Volume Indicators / VWAP (Volume Weighted Average Price)
definition:
  items:
  - subject: Class
    value: '`CoreVwapIndicator`'
  - subject: Target Window
    value: Main
  - subject: Parameters
    value: '`CoreVwapParameter`: `ResetPeriod` (`Cumulative` default / `Weekly` / `Monthly` / `Quarterly` / `Yearly`), `ShowBands` (default false), `StdDevMultiplier` (default 2.0, range [0.1, 10.0]). A bar whose price is null adds to neither the numerator nor the denominator in every mode (2026-11-13). With `ShowBands` the result also holds `UpperBand` and `LowerBand` (volume-weighted standard deviation within the period); without it the result is `Main` only, and the bands are not an output candidate of the screener, the backtest or the registration dialogs.'
  - subject: Formula
```

[api_specification_resource_066](formula_code_reference_policy.md#api_specification_resource_066)

### VPT (Volume Price Trend)

```yaml
id: api_specification_0040
kind: api
scope: 7. Volume Indicators / VPT (Volume Price Trend)
definition:
  items:
  - subject: Class
    value: '`CoreVptIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Formula
```

[api_specification_resource_067](formula_code_reference_policy.md#api_specification_resource_067)

### OBV (On-Balance Volume)

```yaml
id: api_specification_0041
kind: api
scope: 7. Volume Indicators / OBV (On-Balance Volume)
definition:
  items:
  - subject: Class
    value: '`CoreObvIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Formula
```

[api_specification_resource_068](formula_code_reference_policy.md#api_specification_resource_068)

### ADL (Accumulation/Distribution Line)

```yaml
id: api_specification_0042
kind: api
scope: 7. Volume Indicators / ADL (Accumulation/Distribution Line)
definition:
  items:
  - subject: Class
    value: '`CoreAdlIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Formula
```

[api_specification_resource_069](formula_code_reference_policy.md#api_specification_resource_069)
[api_specification_resource_070](formula_code_reference_policy.md#api_specification_resource_070)

### Rolling VWAP (Rolling Volume Weighted Average Price)

```yaml
id: api_specification_0043
kind: api
scope: 7. Volume Indicators / Rolling VWAP (Rolling Volume Weighted Average Price)
definition:
  items:
  - subject: Class
    value: '`CoreRollingVwapIndicator`'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Parameters
    value: '`Period` (int, default: 20), `PriceSource` (PriceType, default: `PriceType.Typical`)'
  - subject: Formula
```

[api_specification_resource_071](formula_code_reference_policy.md#api_specification_resource_071)

```yaml
id: api_specification_0044
kind: api
scope: 7. Volume Indicators / Rolling VWAP (Rolling Volume Weighted Average Price)
definition:
  items:
  - subject: Characteristics
    items:
    - value: $O(1)$ fast computation by sliding-window difference update (ZeroAllocation).
    - value: A negative volume is clamped to $0$ ($V < 0 \implies V = 0$).
    - value: During warm-up ($t < N - 1$), when the volume sum is 0, or when the window contains a missing value (null price), the output is strictly `null`.
    - value: A full re-summation (Re-summation) is performed on a 1,000-bar cycle to prevent cumulative loss of significant digits from recurring decimals.
```

---

## 8. Statistics & Econometrics Indicators

### GARCH(1,1)

```yaml
id: api_specification_0045
kind: api
scope: 8. Statistics & Econometrics Indicators / GARCH(1,1)
definition:
  items:
  - subject: Class
    value: '`CoreGarch11Indicator` (`IndicatorType.Garch11`, registered; estimation in `Garch11Math`)'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`CoreGarch11Parameter`: `Period` (int, default: 250, 50-2000, bars of the estimation window), `RefitInterval` (int, default: 20, 1-250), `MaxIterations` (int, default: 1000, 50-20000), `Annualize` (bool, default: false), `PeriodsPerYear` (int, default: 252, 1-366, used only when `Annualize` is true). `omega`, `alpha` and `beta` are estimated per window, not settings. Out-of-range values are rejected by `Validate()` (`ArgumentOutOfRangeException`); the indicator returns a failure result for them.'
  - subject: Execution
    value: 'Native C# causal rolling QMLE on percent log returns `r = 100 ln(P_k / P_(k-1))` with variance targeting (`omega = s^2 (1 - alpha - beta)`, `s^2` = window variance with divisor `Period`); only (`alpha`, `beta`) are optimised with `NelderMeadOptimizer` from (0.10, 0.85); a rejected optimizer result (outside the constraints, non-finite, not converged) uses (0.10, 0.85). First estimate at bar `Period`, then every `RefitInterval` bars; between estimates the variance is advanced with each new return; a window or return that is unusable gives null until the next clean estimate.'
  - subject: Output
    value: '`Main` = conditional standard deviation for the NEXT bar, `sqrt(sigma^2_(j+1))`, from returns up to bar j. Unit: percent per bar by default (the unit does not change with the chart time frame); annual percent when `Annualize` is true.'
  - subject: Constraint
    value: $\alpha \ge 0, \beta \ge 0, \alpha + \beta \le 0.999$
  - subject: Formula
```

[api_specification_resource_072](formula_code_reference_policy.md#api_specification_resource_072)
[api_specification_resource_073](formula_code_reference_policy.md#api_specification_resource_073)

### Johansen Cointegration Test

```yaml
id: api_specification_0046
kind: api
scope: 8. Statistics & Econometrics Indicators / Johansen Cointegration Test
definition:
  items:
  - subject: Class
    value: '`CoreJohansenCointegrationIndicator` (`ICrossTickerIndicator`, `StockAnalyzer.Core/Models/Indicators/Statistics/CoreJohansenCointegrationIndicator.cs`)'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`Period` (int, default: 100, range: [30, 500]), `UseLogPrices` (bool, default: true), `ComparisonSymbol` (string, required cross-ticker), `PriceSource` (PriceType, default: Close), `ComparisonPriceSource` (PriceType, default: Close)'
  - subject: Outputs
    value: '`Main` (Trace Statistic $-T \sum_{i=1}^2 \ln(1 - \lambda_i)$), `MaxEigenStat` ($-T \ln(1 - \lambda_1)$ — has its own CV table and does NOT share `CriticalValue95`), `CriticalValue95` (MacKinnon, Haug & Michelis 1999 Table II Case III `r=0` 5% CV for `TraceStat` only: `15.4947m`; distinct from MaxEigenStat and Osterwald-Lenum 1992 two-decimal 15.41), `CointegrationSpreadZScore` (chart-suppressed via `IndicatorChartSuppression` and removed from `DefaultCoreIndicatorSettings.SeriesColors` / `AutoHeal`; kept in `IndicatorResult`, DataWindow, and Screener)'
  - subject: Math Engine
    value: '`JohansenMath.Compute` (`StockAnalyzer.Core/MathUtils/JohansenMath.cs`, fixed bivariate lag-1 VECM, ridge $10^{-10}$, closed-form 2x2 eigenproblem; exact-Timestamp cross-ticker alignment when both series are intraday)'
```

### Bivariate Granger Causality & Engle DCC(1,1)

```yaml
id: api_specification_0224
kind: api
scope: 8. Statistics & Econometrics Indicators / Granger Causality & Engle DCC(1,1)
definition:
  items:
  - subject: Class
    value: '`CoreGrangerCausalityIndicator` (`ICrossTickerIndicator`, `StockAnalyzer.Core/Models/Indicators/Statistics/CoreGrangerCausalityIndicator.cs`)'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`Period` (int, default: 60, range: [30, 500]), `LagOrder` (int, default: 2, range: [1, 5], `df2 = (Period - LagOrder) - 2*LagOrder - 1 >= 5`), `ComparisonSymbol` (string), `PriceSource` / `ComparisonPriceSource` (PriceType)'
  - subject: Outputs
    value: '`Main` ($F_{\text{Comparison}\to\text{Primary}}$), `ReverseFStat` ($F_{\text{Primary}\to\text{Comparison}}$), `DirectionalDiff` ($F_{\text{fwd}} - F_{\text{rev}}$), `DccCorrelation` (1-step-ahead conditional correlation $Q_{t|t-1}$ given $\mathcal{F}_{t-1}$ in $[-1, 1]$, distinct from $Q_{t+1|t}$; chart-suppressed via `IndicatorChartSuppression` and removed from `DefaultCoreIndicatorSettings.SeriesColors` / `AutoHeal`)'
  - subject: Math Engine
    value: '`GrangerDccMath.Compute` (`StockAnalyzer.Core/MathUtils/GrangerDccMath.cs`: within-window Z-standardized OLS VAR($p$) returning 0 on flat windows `std <= 1e-12`, slope-only ridge $10^{-9}$ omitting intercept, fixed DCC(1,1) filter `lambda=0.94, alpha=0.05, beta=0.90, EwmaSeedBars=10`; exact-Timestamp alignment when both series are intraday)'
```

### EGARCH(p,q)

```yaml
id: api_specification_0047
kind: api
scope: 8. Statistics & Econometrics Indicators / EGARCH(p,q)
definition:
  items:
  - subject: Class
    value: '`CoreEgarchIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`P` (int, default: 1, 1-3), `Q` (int, default: 1, 1-3), `Period` (int, default: 250), `RefitInterval` (int, default: 20), `MaxIterations` (int, default: 1000), `MaxSigmaRatio` (decimal, default: 50, 2-100000), `MinSigmaRatio` (decimal, default: 0.01, 0-0.5); values outside these ranges are reported through `INotifyDataErrorInfo` (`[Range]`) and rejected by `Validate()`'
  - subject: Execution
    value: 'Native C# (`EgarchMath`): causal rolling QMLE, output = conditional standard deviation in percent per bar. A refit block whose fixed-coefficient filter reaches a variance guard (collapse / run-away of sigma) is empty from the first guarded bar to the end of the block (`LastUnstableRefitCount`); earlier bars keep their values. Independently, a bar whose sigma is outside [`MinSigmaRatio`, `MaxSigmaRatio`] x the window RMS return is empty on its own.'
```

### Hurst Exponent

```yaml
id: api_specification_0048
kind: api
scope: 8. Statistics & Econometrics Indicators / Hurst Exponent
definition:
  items:
  - subject: Class
    value: '`CoreHurstExponentIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`CoreHurstExponentParameter`: `Period` (int, default: 100, 32-2000; number of log returns in the window), `NeweyWestLag` (int, default: 0 = auto Schwert bandwidth $\lfloor 4(n/100)^{2/9} \rfloor$, range: [0, 100]), `VarianceRatioLag` (int, default: 5, range: [2, 50]).'
  - subject: Formula
    value: 'Classical R/S over halving sub-interval lengths ($m \ge 8$, clamped to $[0, 1]$); Lo Modified R/S (`ModifiedRescaledRangeExponent`) computes single-scale $\mathrm{clamp}(\ln(Q_n(q)) / \ln(n), 0, 1)$ on full window $n$ with Schwert bandwidth $\lfloor 4(n/100)^{2/9} \rfloor$ (Hurst-scale $[0, 1]$ ratio, not Lo unnormalized $V_n$ statistic); plus Lo-MacKinlay heteroskedasticity-robust Variance Ratio $VR(q)$/$Z^*(q)$ and DFA-1 scaling $\alpha \in [0, 2]$.'
  - subject: Output
    value: '`Main` = H in [0, 1] (fixed Y axis 0..1), companion series `ModifiedHurst`, `VarianceRatio`, `VarianceRatioZScore`, and `DfaAlpha`. Registered (`IndicatorType.HurstExponent`).'
```

### Shannon Entropy

```yaml
id: api_specification_0049
kind: api
scope: 8. Statistics & Econometrics Indicators / Shannon Entropy
definition:
  items:
  - subject: Class
    value: '`CoreEntropyIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`CoreEntropyParameter`: `Period` (int, default: 30, 5-1000), `BinCount` (int, default: 10, 2-100), `EmbeddingDimension` (int, default: 3, 3-5; `PermutationEntropy` requires `Period >= 27` for `d=4` or `Period >= 124` for `d=5`, else `null`), `SampleEntropyDimension` (int, default: 2, 1-3), `ToleranceMultiplier` (double, default: 0.2, 0.05-1.0)'
  - subject: Formula
    value: 'Normalized Shannon entropy $-\sum_{p_b > 0} p_b \ln(p_b) / \ln(\text{BinCount})$ on `Period` log returns; normalized Permutation Entropy $H / \ln(d!)$; Richman-Moorman Sample Entropy (`ln(2 * countB)` finite-sample continuity floor when `countB > 0 && countA == 0`, `null` when `countB == 0`).'
  - subject: Output
    value: '`Main` (Shannon Entropy [0, 1], fixed Y axis 0..1), companion series `PermutationEntropy`, `SampleEntropy`. Registered (`IndicatorType.Entropy`). Distinct from `SSAEntropy`.'
```

### Fourier Transform (Goertzel)

```yaml
id: api_specification_0050
kind: api
scope: 8. Statistics & Econometrics Indicators / Fourier Transform (Goertzel)
definition:
  items:
  - subject: Class
    value: '`CoreFourierTransformIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`TargetPeriod` (int, default: 20)'
  - subject: Execution
    value: Python single-bin DFT via `CalculateAsync`.
```

### FFT Cycle

```yaml
id: api_specification_0051
kind: api
scope: 8. Statistics & Econometrics Indicators / FFT Cycle
definition:
  items:
  - subject: Class
    value: '`CoreFFTCycleIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`WindowSize` (int, default: 64)'
  - subject: Outputs
    value: '`Main` (Dominant Cycle Period), `CycleStrength` (Signal-to-Noise Ratio), `Oscillator` (Cosine-Projected Phase).'
```

### FFT Trend Filter

```yaml
id: api_specification_0052
kind: api
scope: 8. Statistics & Econometrics Indicators / FFT Trend Filter
definition:
  items:
  - subject: Class
    value: '`CoreFFTTrendFilterIndicator`'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Parameters
    value: '`WindowSize` (int, default: 64), `NumHarmonics` (int, default: 4)'
  - subject: Execution
    clauses:
    - fact: Pure C# causal low-pass filter (`FftLowPassFilter.RollingCausalTrend`, equivalent to `rfft`/`irfft` with only
        the lowest `NumHarmonics` bins kept).
    - fact: No Python dependency.
    - fact: No repainting.
```

### IFFT Instantaneous Phase

```yaml
id: api_specification_0053
kind: api
scope: 8. Statistics & Econometrics Indicators / IFFT Instantaneous Phase
definition:
  items:
  - subject: Class
    value: '`CoreIfftInstantaneousPhaseIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`WindowSize` (int, default: 64), `LeadSineShiftDegrees` (double, default: 45, range: 0-180)'
  - subject: Outputs
    value: '`Main` (Phase, degrees 0-360; Screener alias `PhaseAngle`; not charted), `SineWave` ($\sin(Phase)$, [-1,1]), `LeadSine`
      ($\sin(Phase + LeadSineShiftDegrees)$, [-1,1]), `PhaseDelta` (wrapped bar-to-bar phase change, degrees), `LocalPeriod`
      ($360/PhaseDelta$ bars; null when `PhaseDelta` is null or non-positive), `PhaseStability` (population stddev of trailing
      `WindowSize` `PhaseDelta` values, degrees; raw diagnostic, not pre-thresholded)'
  - subject: Execution
    clauses:
    - fact: Pure C# causal rolling analytic-signal (Hilbert transform) via `FftAnalyticSignal.RollingCausalAnalyticSignal`.
    - fact: No Python dependency.
    - fact: 'PriceSource: Median.'
    - fact: No repainting.
```

### IFFT Instantaneous Amplitude

```yaml
id: api_specification_0054
kind: api
scope: 8. Statistics & Econometrics Indicators / IFFT Instantaneous Amplitude
definition:
  items:
  - subject: Class
    value: '`CoreIfftInstantaneousAmplitudeIndicator`'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Parameters
    value: '`WindowSize` (int, default: 64)'
  - subject: Outputs
    value: '`Main` (instantaneous amplitude $|z[n]|$, price scale, $\ge$ Median price)'
  - subject: Execution
    clauses:
    - fact: Pure C# via `FftAnalyticSignal.RollingCausalAnalyticSignal` (same analytic signal as IFFT Instantaneous Phase).
    - fact: No Python dependency.
    - fact: 'PriceSource: Median.'
    - fact: No repainting.
```

### IFFT Band-Pass Filter

```yaml
id: api_specification_0055
kind: api
scope: 8. Statistics & Econometrics Indicators / IFFT Band-Pass Filter
definition:
  items:
  - subject: Class
    value: '`CoreIfftBandPassFilterIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`WindowSize` (int, default: 64), `BandWidthBins` (int, default: 2, range: 0-128)'
  - subject: Outputs
    value: '`Main` (band-pass reconstructed waveform, price scale)'
  - subject: Execution
    clauses:
    - fact: Pure C# via `FftBandPassFilter.RollingCausalTrend` -- auto-detects the highest-magnitude non-DC bin per window
        and reconstructs only that bin +/- `BandWidthBins` (plus conjugate mirrors).
    - fact: No Python dependency.
    - fact: Distinct from `FFT Cycle`, which is Python-backed and outputs a scalar period rather than a reconstructed waveform.
    - fact: 'PriceSource: Median.'
    - fact: No repainting.
```

### SSA (Singular Spectrum Analysis)

```yaml
id: api_specification_0056
kind: api
scope: 8. Statistics & Econometrics Indicators / SSA (Singular Spectrum Analysis)
definition:
  items:
  - subject: Class
    value: '`CoreSSAIndicator`'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Parameters
    value: '`WindowSize` (int, default: 64, $W \ge 4$), `EmbeddingDimension` (int, default: 20, $2 \le L \le \lfloor W/2 \rfloor$),
      `NumComponents` (int, default: 2, $1 \le r \le \min(L, W-L+1)$), `PriceSource` (PriceType, default: `Close`)'
  - subject: Execution
    value: Pure C# causal rolling SVD decomposition via `SsaDecompositionEngine.ComputeCausalEndpoint`. $O(r)$ 1-vector dot-product
      endpoint reconstruction ($\hat{X}_{L-1, K-1} = \mathbf{u}_{L-1, :r} \cdot \mathbf{s}_{:r} \cdot \mathbf{v}^T_{:r, K-1}$)
      mathematically identical to diagonal averaging at $k=W-1$.
  - subject: Contract
    clauses:
    - fact: Strict causal non-repainting.
    - fact: Returns `IReadOnlyList<decimal?>` where uninitialized elements ($t < W-1$ or $N < W$) are `null`.
    - fact: Flat series fallback and non-finite float guards.
```

### SSA Residual Volatility Band

```yaml
id: api_specification_0057
kind: api
scope: 8. Statistics & Econometrics Indicators / SSA Residual Volatility Band
definition:
  items:
  - subject: Class
    value: '`CoreSSAResidualBandIndicator`'
  - subject: Target Window
    value: Main (Overlay)
  - subject: Parameters
    value: '`WindowSize` (int, default: 64), `EmbeddingDimension` (int, default: 20), `NumComponents` (int, default: 2), `Multiplier`
      (decimal, default: 2.0), `SigmaMode` (SsaResidualBandSigmaMode: `ExactDiagonalAverage` [0], `FastEigenEnergy` [1]),
      `PriceSource` (PriceType, default: `Close`)'
  - subject: Outputs
    value: '`Center` (or Main), `Upper`, `Lower`, `BandWidth` (property only, excluded from overlay dictionary to prevent
      Y-axis scale compression)'
  - subject: Execution
    value: Pure C# rolling SSA decomposition with exact diagonal averaging residual standard deviation ($\sigma_{\text{res}}$)
      or fast analytical eigenvalue energy mode.
```

### SSA Dominant Cycle Extractor

```yaml
id: api_specification_0058
kind: api
scope: 8. Statistics & Econometrics Indicators / SSA Dominant Cycle Extractor
definition:
  items:
  - subject: Class
    value: '`CoreSSACycleIndicator`'
  - subject: Target Window
    value: Sub (`IsOverlay = false`)
  - subject: Parameters
    value: '`WindowSize` (int, default: 64), `EmbeddingDimension` (int, default: 20), `DeltaPair` (double, default: 0.25),
      `PriceSource` (PriceType, default: `Close`)'
  - subject: Outputs
    value: '`Cycle` (or Main), `InPhase`, `Quadrature`, `Phase`, `DominantPeriod`'
  - subject: Execution
    value: Pure C# quadrature pair detection, 1D discrete Fourier power peak search with 3-point parabolic sub-bin peak interpolation
      for continuous period tracking, and amplitude norm zero-phase guard.
```

### SSA Spectral Concentration Entropy

```yaml
id: api_specification_0059
kind: api
scope: 8. Statistics & Econometrics Indicators / SSA Spectral Concentration Entropy
definition:
  items:
  - subject: Class
    value: '`CoreSSAEntropyIndicator`'
  - subject: Target Window
    value: Sub (`IsOverlay = false`)
  - subject: Parameters
    value: '`WindowSize` (int, default: 64), `EmbeddingDimension` (int, default: 20), `DetrendMode` (`SsaDetrendMode`, default
      `LeastSquaresLinear`), `PriceSource` (PriceType, default: `Close`)'
  - subject: Outputs
    value: '`Values` (normalized Shannon spectral entropy $\in [0.0, 1.0]$)'
  - subject: Execution
    value: Pure C# trajectory covariance eigensystem decomposition, normalized Shannon entropy $H(\mathbf{p}) / \ln L$, with
      flat series degenerate guard.
```

### SSA Squeeze

```yaml
id: api_specification_0060
kind: api
scope: 8. Statistics & Econometrics Indicators / SSA Squeeze
definition:
  items:
  - subject: Class
    value: '`CoreSSASqueezeIndicator`'
  - subject: Target Window
    value: Sub (`IsOverlay = false`)
  - subject: Parameters
    value: '`WindowSize` (int, default: 64), `EmbeddingDimension` (int, default: 20), `NumComponents` (int, default: 2), `SsaMultiplier`
      (decimal, default: 2.0), `AtrPeriod` (int, default: 20), `AtrMultiplier` (decimal, default: 1.5), `MomentumPeriod` (int,
      default: 12), `SqueezeThreshold` (decimal, default: 1.0)'
  - subject: Outputs
    value: '`Momentum` (main / histogram), `SqueezeStatus` (1.0 = Squeeze ON, 0.0 = Squeeze OFF), `SqueezeRatio`'
  - subject: Execution
    value: SSA residual standard deviation vs True Range channel ratio, with causal linear regression slope momentum.
```

### SSA Signal-to-Noise Ratio (SNR)

```yaml
id: api_specification_0061
kind: api
scope: 8. Statistics & Econometrics Indicators / SSA Signal-to-Noise Ratio (SNR)
definition:
  items:
  - subject: Class
    value: '`CoreSSASNRIndicator`'
  - subject: Target Window
    value: Sub (`IsOverlay = false`)
  - subject: Parameters
    value: '`WindowSize` (int, default: 64), `EmbeddingDimension` (int, default: 20), `NumComponents` (int, default: 2), `ThresholdHigh`
      (decimal, default: 10.0), `ThresholdLow` (decimal, default: 3.0)'
  - subject: Outputs
    value: '`SNR` (main, dB $\in [-20.0, 40.0]$), `SignalPurity` ($[0.0\%, 100.0\%]$), `ThresholdHigh`, `ThresholdLow`'
  - subject: Execution
    value: Signal subspace vs noise subspace eigenvalue energy decibel ratio with relative epsilon $\max(10^{-14}, S_{\text{total}}
      \times 10^{-12})$ singularity protection.
```

### Gaussian Hidden Markov Model (HMM)

```yaml
id: api_specification_0062
kind: api
scope: 8. Statistics & Econometrics Indicators / Gaussian Hidden Markov Model (HMM)
definition:
  items:
  - subject: Class
    value: '`CoreHmmIndicator`'
  - subject: Target Window
    value: Sub (`IsOverlay = false`)
  - subject: Parameters
    value: '`States` (int, default: 2, range [2, 3]), `Period` (int, default: 100, range [10, 1000]), `MaxIterations` (int,
      default: 30, range [1, 200]), `Tolerance` (double, default: 1e-4, range [1e-6, 1e-2]).'
  - subject: Formula
    value: Scaled Baum-Welch EM with causal forward filter probability $\hat{\alpha}_W(i_{\text{Bull}})$ output in percentage
      $[0.0000\%, 100.0000\%]$.
  - subject: Features
    value: Zero Allocation via `HmmWorkspace`, density floor $10^{-250}$, variance floor $10^{-6}$, invalid price window isolation
      (`null`), epsilon tie-breaking.
```

### Hilbert Transform

```yaml
id: api_specification_0063
kind: api
scope: 8. Statistics & Econometrics Indicators / Hilbert Transform
definition:
  items:
  - subject: Class
    value: '`CoreHilbertTransformIndicator`'
  - subject: Target Window
    value: Sub
  - subject: Parameters
    value: '`DefaultPeriod` (int, default: 14), `MinPeriod` (int, default: 6), `MaxPeriod` (int, default: 50), `SmoothBeta`
      (decimal, default: 0.1), `DeltaLimit` (decimal, default: 3.0), `DetrendMode` (`HilbertDetrendMode`, default: `FirDetrender`)'
  - subject: Outputs
    value: '`Main` (Dominant Cycle Period in bars), `InPhase`, `Quadrature` (visualization/debug)'
  - subject: Execution
    clauses:
    - fact: Ehlers Homodyne Discriminator.
    - fact: Period-native Dynamic Period Driver for SMA/EMA/RSI.
```

### Hidden Markov Model (HMM)

```yaml
id: api_specification_0064
kind: api
scope: 8. Statistics & Econometrics Indicators / Hidden Markov Model (HMM)
definition:
  items:
  - subject: Class
    value: '`CoreHmmIndicator`'
  - subject: Target Window
    value: Sub (Oscillator, 0–100%)
  - subject: Parameters
    value: '`States` (int, default: 2, range: 2–3), `Period` (int, default: 100, range: 10–1000), `MaxIterations` (int, default:
      30, range: 1–200), `Tolerance` (double, default: 1e-4, range: 1e-6–1e-2)'
  - subject: Outputs
    value: '`Main` (Bull Regime Probability in %, rounded to 4 decimals AwayFromZero)'
  - subject: Execution
    value: Causal rolling Baum-Welch EM with underflow floor ($10^{-250}$), variance floor ($10^{-6}$), and pre-allocated
      scratchpad workspace (`HmmWorkspace`, 0 heap allocations in rolling loop).
```

### FDI (Fractal Dimension Index)

```yaml
id: api_specification_0065
kind: api
scope: 8. Statistics & Econometrics Indicators / FDI (Fractal Dimension Index)
definition:
  items:
  - subject: Class
    value: '`CoreFDIIndicator`'
  - subject: IndicatorType
    value: '`IndicatorType.FDI`'
  - subject: Category
    value: '`CoreIndicatorCategory.Volatility`'
  - subject: Target Window
    value: Sub (`IsOverlay = false`)
  - subject: Parameters
    value: '`Period` (int, default: 30, domain: [2, 10000]), `SmoothingPeriod` (int, default: 0, domain: [0, 1000], 0 = disabled)'
  - subject: Output Range
    value: Bounded in $[1.0, 2.0]$ (explicit MinValue=1.0, MaxValue=2.0 registered in `DefaultCoreIndicatorSettings`)
  - subject: Reference
    value: Carlos Sevcik (1998), *A procedure to estimate the fractal dimension of waveforms*, Alex Matulich variant
  - subject: Mathematical Specification
    items:
    - value: Maps the rolling Close price time series into a normalized unit square $[0, 1] \times [0, 1]$.
    - subject: Computes the normalized Euclidean curve length $L$ via Pythagorean distance
```

[api_specification_resource_074](formula_code_reference_policy.md#api_specification_resource_074)
[api_specification_resource_075](formula_code_reference_policy.md#api_specification_resource_075)
[api_specification_resource_076](formula_code_reference_policy.md#api_specification_resource_076)

```yaml
id: api_specification_0066
kind: api
scope: 8. Statistics & Econometrics Indicators / FDI (Fractal Dimension Index)
definition:
  items:
  - subject: Characteristics
    items:
    - clauses:
      - fact: $\sqrt{\Delta x^2 + \Delta y^2} \ge \Delta x \implies L \ge 1.0 \implies \ln(L) \ge 0$ is mathematically guaranteed;
      - fact: negative logarithm divergence is structurally eliminated.
    - value: Scale invariant ($FDI(a P) = FDI(P)$ for $a > 0$), translation invariant ($FDI(P + c) = FDI(P)$), and direction
        symmetric ($FDI(\text{up}) = FDI(\text{down})$).
    - clauses:
      - fact: Smoothing option applies EMA with nulls when `SmoothingPeriod > 1`;
      - fact: bypasses smoothing when `SmoothingPeriod <= 1`.
    - clauses:
      - fact: Zero allocation in rolling loop;
      - fact: pre-allocated capacity list;
      - fact: causal execution.
```

### Reverse Watch

```yaml
id: api_specification_0067
kind: api
scope: 8. Statistics & Econometrics Indicators / Reverse Watch
definition:
  items:
  - subject: Class
    value: '`ReverseWatchAnalysisService` (`StockAnalyzer.Core.Services.Analysis`, interface `IReverseWatchAnalysisService`). The assignment of sectors to phases is done by the static class `ReverseWatchSectors`.'
  - subject: Target Window
    value: Main (XY Scatter Curve)
  - subject: Parameters
    value: '`period` (int, default: 25 = `ChartConstants.DefaultReverseWatchPeriod`; a single period used for both the price average and the volume average), `isMaBased` (bool, default: true), `isLogScaleVolume` (bool, default: false), `dataCount` (int, default 0 = all points. The chart default is `ChartConstants.DefaultReverseWatchDataCount` = 100)'
  - subject: Output
    value: '`ReverseWatchCurveData`(Points: date, PriceAverage, VolumeAverage, Phase; Bounds; Period; ScalingFactor)'
  - subject: Contract
    value: 'The window, the sectors, the phase mapping table and the units follow the "Reverse Watch" section of docs/indicators_formulas.md as the authority.'
  - subject: Migration note
    value: 'The former description naming `ReverseWatchIndicator`, `SmaPeriod` and `VolumeSmaPeriod` does not exist in the implementation.'
```

### Cross-Correlation Function (CCF)

```yaml
id: api_specification_0185
kind: api
scope: 8. Statistics & Econometrics Indicators / Cross-Correlation Function (CCF)
definition:
  items:
  - subject: IndicatorType.CrossCorrelation
    value: Registered in `IndicatorRegistry` via `[StockAnalyzerIndicator(IndicatorType.CrossCorrelation)]`.
  - value: '`CoreCrossCorrelationParameter` (`StockAnalyzer.Core.Models.Parameters`):'
    items:
    - subject: '`Period` (`int`, range 2-1000, default: 20)'
      value: Rolling calculation window for Pearson correlation.
    - subject: '`ComparisonSymbol` (`string`, auto-normalized via `Trim().ToUpperInvariant()`)'
      value: Target comparison ticker symbol. Empty string executes Price vs Volume mode.
    - subject: '`ComparisonPriceSource` (`PriceType`, default `Close`)'
      value: Price component extracted from comparison symbol candles.
    - subject: '`CalculationMode` (`CorrelationCalculationMode`, default `PriceLevel`)'
      value: '`PriceLevel` (raw price levels) or `LogReturn` (continuous log returns $R_t = \ln(P_t / P_{t-1})$).'
    - subject: '`Lag` (`int`, range -100..100, default: 0)'
      value: Static lag offset when `MinLag == MaxLag`.
    - subject: '`MinLag` / `MaxLag` (`int`, range -100..100, default: -5 / 5)'
      value: Dynamic lead-lag search bounds. When `MinLag < MaxLag`, searches for the lag maximizing correlation magnitude $|r| \ge \text{Threshold}$.
    - subject: '`Threshold` (`double`, range 0.0..1.0, default: 0.3)'
      value: Minimum correlation threshold for valid dynamic peak selection.
    - subject: '`LagSmoothingPeriod` (`int`, range 1..20, default: 1)'
      value: Exponential moving average smoothing period for optimal lag series (1 = no smoothing).
  - value: '`CoreCrossCorrelationIndicator` (`StockAnalyzer.Core.Models.Indicators.Statistics`):'
    items:
    - subject: Interface
      value: Implements `ICrossTickerIndicator`, providing `ComparisonSymbol` and `UpdateComparisonData(IReadOnlyList<CandleData>?)`.
    - subject: Output Series
      value: '`Main` (correlation coefficient $r(t) \in [-1.0, 1.0]$) and `OptimalLag` (best lag in bars, emitted when `MinLag < MaxLag`).'
    - subject: Chart & DataWindow Suppression
      value: '`IndicatorChartSuppression.IsSuppressed(IndicatorType.CrossCorrelation, "OptimalLag") == true` prevents plotting `OptimalLag` on the $[-1.0, 1.0]$ chart subpanel. `IndicatorChartSuppression.IsDataWindowSuppressed(IndicatorType.CrossCorrelation, "OptimalLag") == false` allows numerical inspection in `DataWindowViewModel`.'
    - subject: Execution Engine
      value: '`CrossCorrelationEngine` performs zero-allocation causal cross-correlation using `ArrayPool<double>` and `Span<double>`. Positive lag $k > 0$ models comparison leading primary with causal boundary indexing $i + k \le t$.'
```

### Rolling Beta

```yaml
id: api_specification_0186
kind: api
scope: 8. Statistics & Econometrics Indicators / Rolling Beta
definition:
  items:
  - subject: IndicatorType.RollingBeta
    value: Registered in `IndicatorFactory` via `[StockAnalyzerIndicator(IndicatorType.RollingBeta)]`.
  - value: '`CoreRollingBetaParameter` (`StockAnalyzer.Core.Models.Parameters`):'
    items:
    - subject: '`Period` (`int`, range 5-1000, default: 20)'
      value: Rolling calculation window for OLS regression.
    - subject: '`ComparisonSymbol` (`string`, DisplayName: "Benchmark Symbol", auto-normalized via `Trim().ToUpperInvariant()`)'
      value: Benchmark market ticker symbol (e.g., SPY, QQQ) implementing `ICrossTickerParameter`. When empty, indicator returns empty calculation series.
    - subject: '`ComparisonPriceSource` (`PriceType`, DisplayName: "Benchmark Price Type", default `Close`)'
      value: Price component extracted from benchmark symbol candles.
    - subject: '`CalculationMode` (`BetaCalculationMode`, DisplayName: "Calculation Mode", default `SimpleReturn`)'
      value: '`SimpleReturn` ($R_t = (P_t - P_{t-1}) / P_{t-1}$) or `LogReturn` ($R_t = \ln(P_t / P_{t-1})$).'
  - value: '`CoreRollingBetaIndicator` (`StockAnalyzer.Core.Models.Indicators.Statistics`):'
    items:
    - subject: Interface
      value: Implements `ICrossTickerIndicator`, providing `ComparisonSymbol` mapped to `BenchmarkSymbol` and `UpdateComparisonData(IReadOnlyList<CandleData>?)`.
    - subject: Output Series
      value: '`Main` (rolling beta $\beta(t) = \mathrm{Cov}(X, Y) / \mathrm{Var}(X)$) and `RollingCorrelation` (Pearson correlation coefficient $r(t) \in [-1.0, 1.0]$).'
    - subject: Numerical Invariant
      value: 'Computed via numerically stable 2-pass centered covariance and variance algorithm. If $\mathrm{Var}(X) < 10^{-12}$ (flat benchmark return), $\beta(t) = 0.0$ and $r(t) = 0.0$.'
    - subject: Alignment Invariant
      value: 'Preserves chronological order and right-aligns benchmark data to the primary series so that current bar dates strictly match.'
```

```yaml
id: api_specification_0187
kind: api
scope: 8. Statistics & Econometrics Indicators / Rolling Alpha
definition:
  items:
  - subject: IndicatorType.RollingAlpha
    value: Registered in `IndicatorRegistry` via `[StockAnalyzerIndicator(IndicatorType.RollingAlpha)]`.
  - value: '`CoreRollingAlphaParameter` (`StockAnalyzer.Core.Models.Parameters`):'
    items:
    - subject: '`Period` (`int`, range 5-1000, default: 60)'
      value: Rolling calculation window for market model regression intercept.
    - subject: '`ComparisonSymbol` (`string`, auto-normalized via `Trim().ToUpperInvariant()`)'
      value: Benchmark market ticker symbol (e.g., SPY, QQQ). When empty, indicator returns null calculation series.
    - subject: '`ComparisonPriceSource` (`PriceType`, default `Close`)'
      value: Price component extracted from benchmark symbol candles.
    - subject: '`CalculationMode` (`BetaCalculationMode`, default `SimpleReturn`)'
      value: '`SimpleReturn` ($R_t = (P_t - P_{t-1}) / P_{t-1}$) or `LogReturn` ($R_t = \ln(P_t / P_{t-1})$).'
    - subject: '`Annualize` (`bool`, default `true`)'
      value: 'When true, annualizes alpha via linear scaling ($\alpha \times \text{AnnualizationFactor}$) assuming $R_f = 0$.'
    - subject: '`AnnualizationFactor` (`int`, range 1-365, default: 252)'
      value: Annual trading days factor for scaling daily intercept to annualized alpha.
  - value: '`CoreRollingAlphaIndicator` (`StockAnalyzer.Core.Models.Indicators.Statistics`):'
    items:
    - subject: Interface
      value: Implements `ICrossTickerIndicator`, providing `ComparisonSymbol` and `SetSecondaryCandles(IReadOnlyList<CoreCandleData?>?)`.
    - subject: Output Series
      value: '`Main` (rolling alpha $\alpha(t) = \bar{R}_y - \beta \bar{R}_x$, optionally annualized; $R^2$ is decoupled to independent `RollingRSquared` indicator to prevent scale drowning).'
    - subject: Numerical Invariant
      value: 'Computed via 2-pass centered statistics (`CalculateRollingBetaStats`). If benchmark variance $S_{xx} < 10^{-12}$, returns null. Overflow protected via `checked` blocks returning null.'
    - subject: Alignment Invariant
      value: 'Preserves chronological order, tail-aligns secondary candles, with LOCF alignment upstream via `ComparisonDataAligner`.'
```

### Rolling R-Squared

```yaml
id: api_specification_0188
kind: api
scope: 8. Statistics & Econometrics Indicators / Rolling R-Squared
definition:
  items:
  - subject: IndicatorType.RollingRSquared
    value: Registered in `IndicatorRegistry` via `[StockAnalyzerIndicator(IndicatorType.RollingRSquared)]`.
  - value: '`CoreRollingRSquaredParameter` (`StockAnalyzer.Core.Models.Parameters`):'
    items:
    - subject: '`Period` (`int`, range 5-1000, default: 60)'
      value: Rolling calculation window for OLS sample coefficient of determination ($R^2$, variance explained ratio).
    - subject: '`ComparisonSymbol` (`string`, auto-normalized via `Trim().ToUpperInvariant()`)'
      value: Benchmark market ticker symbol (e.g., SPY, ^N225). When empty, indicator returns null calculation series.
    - subject: '`ComparisonPriceSource` (`PriceType`, default `Close`)'
      value: Price component extracted from benchmark symbol candles.
    - subject: '`PriceSource` (`PriceType`, default `Close`)'
      value: Price component extracted from target asset candles (ensures full configuration symmetry with benchmark).
    - subject: '`CalculationMode` (`BetaCalculationMode`, default `SimpleReturn`)'
      value: '`SimpleReturn` ($R_t = (P_t - P_{t-1}) / P_{t-1}$) or `LogReturn` ($R_t = \ln(P_t / P_{t-1})$).'
  - value: '`CoreRollingRSquaredIndicator` (`StockAnalyzer.Core.Models.Indicators.Statistics`):'
    items:
    - subject: Interface
      value: Implements `ICrossTickerIndicator`, providing `ComparisonSymbol` and `SetSecondaryCandles(IReadOnlyList<CoreCandleData?>?)`.
    - subject: Output Series
      value: '`Main` (coefficient of determination $R^2(t) = \text{Clamp}(r(t)^2, 0.0, 1.0) \in [0.0, 1.0]$) in an independent subpanel.'
    - subject: Numerical Invariant
      value: 'Computed via 2-pass centered statistics (`CalculateRollingBetaStats`). Returns null when $t < W$ (warm-up), $S_{xx} < 10^{-12}$ (benchmark variance degenerate), or $S_{yy} < 10^{-12}$ (target variance degenerate).'
    - subject: Alignment Invariant
      value: 'Preserves chronological order, tail-aligns secondary candles, with LOCF alignment upstream via `ComparisonDataAligner`.'
```

### Cointegration Spread

```yaml
id: api_specification_cointegration_spread_0001
kind: api
scope: 8. Statistics & Econometrics Indicators / Cointegration Spread
definition:
  items:
  - subject: IndicatorType.CointegrationSpread
    value: Registered in `IndicatorRegistry` via `[StockAnalyzerIndicator(IndicatorType.CointegrationSpread)]`.
  - value: '`CoreCointegrationSpreadParameter` (`StockAnalyzer.Core.Models.Parameters`):'
    items:
    - subject: '`Period` (`int`, range 5-1000, default: 60)'
      value: Rolling lookback window for dynamic OLS linear regression of asset Y against asset X, and ADF stationarity test regression (differences over Period bars).
    - subject: '`ZScorePeriod` (`int`, range 2-500, default: 20)'
      value: Rolling lookback window for sample mean and sample standard deviation of Spread Z-Score.
    - subject: '`ComparisonSymbol` (`string`, auto-normalized via `Trim().ToUpperInvariant()`, default: SPY)'
      value: Pair secondary asset ticker symbol. When secondary series is null or empty, indicator outputs null series.
    - subject: '`ComparisonPriceSource` (`PriceType`, default `Close`)'
      value: Price component extracted from comparison symbol candles.
    - subject: '`PriceSource` (`PriceType`, default `Close`)'
      value: Price component extracted from primary target symbol candles.
  - value: '`CoreCointegrationSpreadIndicator` (`StockAnalyzer.Core.Models.Indicators.Statistics`):'
    items:
    - subject: Interface
      value: Implements `ICrossTickerIndicator`, providing `ComparisonSymbol` and `SetSecondaryCandles(IReadOnlyList<CoreCandleData?>?)`.
    - subject: Output Series
      value: '`Values` (Spread $S_t = Y_t - (\alpha + \beta X_t)$), `ZScore` (Normalized Spread Z-Score), `HedgeRatio` (Slope $\beta$), `Intercept` (Intercept $\alpha$, suppressed from chart rendering via `IndicatorChartSuppression`), `AdfStatistic` (Augmented Dickey-Fuller test statistic $\tau$), `HalfLife` (Mean reversion half life in bars: $HL = -\frac{\ln(2)}{\ln(1+\rho)}$ for $-1 < \rho < 0$, suppressed from chart rendering via `IndicatorChartSuppression`).'
    - subject: Numerical Invariant
      value: 'All financial calculations use `decimal`. Double-layer defensive engineering: regression denominator guarded with $10^{-12}$, ADF residual sums enclosed in `try { checked { ... } } catch (OverflowException) { return null; }`.'
    - subject: Display Control
      value: 'Rendered in SubPanel. `Intercept` and `HalfLife` are suppressed from visual chart display to avoid vertical scale drowning.'
```

### Pair Ratio / Pair Spread

```yaml
id: api_specification_pair_ratio_spread_0001
kind: api
scope: 8. Statistics & Econometrics Indicators / Pair Ratio / Pair Spread
definition:
  items:
  - subject: IndicatorType.PairRatio, IndicatorType.PairSpread
    value: 'Registered via `[StockAnalyzerIndicator(IndicatorType.PairRatio)]` on `CorePairRatioIndicator` and `[StockAnalyzerIndicator(IndicatorType.PairSpread)]` on `CorePairSpreadIndicator` (`StockAnalyzer.Core.Models.Indicators.Statistics`, both derive from `CorePairIndicatorBase`). Descriptions: "Pair Ratio", "Pair Spread".'
  - value: '`CorePairParameterBase` (`StockAnalyzer.Core.Models.Parameters`, implements `ICrossTickerParameter`; concrete `CorePairRatioParameter`, `CorePairSpreadParameter`):'
    items:
    - subject: '`PriceSource` (`PriceType`, default `Close`)'
      value: Price component of the chart symbol (A).
    - subject: '`ComparisonSymbol` (`string`, auto-normalized via `Trim().ToUpperInvariant()`, default: empty)'
      value: Ticker symbol of B. When empty, or when the secondary candles are null or empty, every bar has no value (no fallback to another series).
    - subject: '`ComparisonPriceSource` (`PriceType`, default `Close`)'
      value: Price component of the comparison symbol (B).
    - subject: Period
      value: None. `Validate()` accepts every value; `GetRequiredWarmupBars()` is 0.
  - value: '`CorePairIndicatorBase`:'
    items:
    - subject: Interface
      value: Implements `ICrossTickerIndicator`, providing `ComparisonSymbol`, `ComparisonPriceSource` and `SetSecondaryCandles(IReadOnlyList<CoreCandleData?>?)`.
    - subject: Output Series
      value: 'One main series (`Values`), one entry per chart bar, in its own sub panel. PairRatio = A / B (unit: ratio). PairSpread = A - B (unit: price difference, no currency conversion).'
    - subject: Formula Invariant
      value: 'The two formulas are `ComparisonSeriesCalculator.RatioValue` and `SpreadValue` called with the roles (A, B); no copy exists. PairRatio has no value where B = 0; both have no value where A or B is missing or on a decimal overflow of that bar. Specification: `docs/indicators_formulas.md` (indicators_formulas_0538 to 0541).'
    - subject: Alignment Invariant
      value: 'B is matched to the chart bar by calendar date (`PriceDataHelper.ExtractDateAlignedPriceSeries`); no look-ahead; the indicator fills nothing. The chart and `sa_calculate_indicators` pass the output of `ComparisonDataAligner`, which on W1 and MN1 has already matched the comparison bar of the same ISO week or calendar month and re-dated it to the chart bar.'
    - subject: Display Name
      value: 'Built by `PairIndicatorLabel.Format` for both the parameter (`GetDisplayName`) and the indicator (`Name`): the type description, then (SYMBOL, A:price, B:price) with A: and B: only for a price type other than Close.'
    - subject: Availability
      value: 'Chart and `sa_calculate_indicators`. Both types are in `BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes`, so the Backtest, the scatter metrics and the Training Wizard feature picker do not offer them, and the training export (`IndicatorChannelExporter`) refuses them. The Screener (the tab and `sa_run_screener`) accepts both through `ScreenerIndicatorEligibility` and requires a comparison symbol (api_specification_0210).'
```

### Cross-Ticker DTW

```yaml
id: api_specification_cross_ticker_dtw_0001
kind: api
scope: 8. Statistics & Econometrics Indicators / Cross-Ticker DTW
definition:
  items:
  - subject: IndicatorType.CrossTickerDtw
    value: 'Registered via `[StockAnalyzerIndicator(IndicatorType.CrossTickerDtw)]` on `CoreCrossTickerDtwIndicator` (`StockAnalyzer.Core.Models.Indicators.Advanced`). Description: "Cross-Ticker DTW".'
  - value: '`CoreCrossTickerDtwParameter` (`StockAnalyzer.Core.Models.Parameters`, implements `ICrossTickerParameter`):'
    items:
    - subject: '`Period` (`int`, default 20, range [5, 200])'
      value: Rolling calculation window size.
    - subject: '`ComparisonSymbol` (`string`, default: empty)'
      value: Benchmark ticker symbol. Required for calculation (blank symbol produces null values).
    - subject: '`OutputMode` (`DtwOutputMode`, default `Distance`)'
      value: Output mode for main series (Distance = 0, Similarity = 1).
    - subject: '`WarpingRadius` (`int`, default 3, range [-1, 50])'
      value: Sakoe-Chiba constraint band width. -1 indicates unconstrained warping.
    - subject: '`PriceSource` (`PriceType`, default `Close`)'
      value: Price field of the primary chart symbol.
    - subject: '`ComparisonPriceSource` (`PriceType`, default `Close`)'
      value: Price field of the comparison benchmark symbol.
  - value: '`CoreCrossTickerDtwIndicator`:'
    items:
    - subject: Interface
      value: Implements `ICrossTickerIndicator`, providing `SetSecondaryCandles(IReadOnlyList<CoreCandleData?>?)`.
    - subject: Output Series
      value: Main series (`Values`), plus auxiliary series `NormalizedDistance` and `SimilarityScore`. Chart rendering suppresses auxiliary series via `IndicatorChartSuppression`.
    - subject: Availability
      value: 'Listed in `BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes`. Lifted in Screener via `ScreenerIndicatorEligibility`.'
```

### PACF (Partial Autocorrelation Function)

```yaml
id: api_specification_pacf_0001
kind: api
scope: 8. Statistics & Econometrics Indicators / PACF
definition:
  items:
  - subject: IndicatorType.PACF
    value: 'Registered via `[StockAnalyzerIndicator(IndicatorType.PACF)]` on `CorePacfIndicator` (`StockAnalyzer.Core.Models.Indicators.Advanced`). Description: "Partial Autocorrelation Function".'
  - value: '`CorePacfParameter` (`StockAnalyzer.Core.Models.Parameters`):'
    items:
    - subject: '`Period` (`int`, default 50, range [10, 500])'
      value: Rolling sample size N.
    - subject: '`Lag` (`int`, default 1, range [1, 50])'
      value: Autoregressive lag order k to evaluate. Must be strictly less than Period.
    - subject: '`CalculationMode` (`CorrelationCalculationMode`, default `PriceLevel`)'
      value: Transform mode applied to raw price series (PriceLevel, LogReturn, Difference).
    - subject: '`PriceSource` (`PriceType`, default `Close`)'
      value: Price field of the chart symbol.
  - value: '`CorePacfIndicator`:'
    items:
    - subject: Interface
      value: Implements `ICoreIndicator`. Pure single-ticker indicator.
    - subject: Output Series
      value: Main series (`Values`), plus Bartlett 95% confidence bands `UpperConfidenceBand` and `LowerConfidenceBand`.
    - subject: Availability
      value: Fully supported across Chart, Screener, and Backtest.
```

### Rank Correlation

```yaml
id: api_specification_rank_correlation_0001
kind: api
scope: 8. Statistics & Econometrics Indicators / Rank Correlation
definition:
  items:
  - subject: IndicatorType.RankCorrelation
    value: 'Registered via `[StockAnalyzerIndicator(IndicatorType.RankCorrelation)]` on `CoreRankCorrelationIndicator` (`StockAnalyzer.Core.Models.Indicators.Statistics`). Description: "Rank Correlation".'
  - value: '`CoreRankCorrelationParameter` (`StockAnalyzer.Core.Models.Parameters`, implements `ICrossTickerParameter`):'
    items:
    - subject: '`Period` (`int`, default 20, range [5, 200])'
      value: Rolling calculation window size.
    - subject: '`Method` (`RankCorrelationMethod`, default `Spearman`)'
      value: Non-parametric algorithm selection (Spearman = 0, Kendall = 1).
    - subject: '`ComparisonSymbol` (`string`, default: empty)'
      value: Benchmark ticker symbol. When blank, automatically falls back to primary Price vs Volume.
    - subject: '`PriceSource` (`PriceType`, default `Close`)'
      value: Price field of the chart symbol.
    - subject: '`ComparisonPriceSource` (`PriceType`, default `Close`)'
      value: Price field of the comparison benchmark symbol.
  - value: '`CoreRankCorrelationIndicator`:'
    items:
    - subject: Interface
      value: 'Implements `ICrossTickerIndicator`. Explicitly implements `ICrossTickerParameter.ComparisonSymbolOptional => true`.'
    - subject: Output Series
      value: One main series (`Values`) bounded strictly in [-1.0, 1.0]. Zero baseline enabled via `IncludeZeroBaseline = true`.
    - subject: Availability
      value: Fully supported across Chart, Screener, and Backtest.
```

### Mansfield RS (Mansfield Relative Strength)

```yaml
id: api_specification_mansfield_rs_0001
kind: api
scope: 8. Statistics & Econometrics Indicators / Mansfield RS
definition:
  items:
  - subject: IndicatorType.MansfieldRS
    value: 'Registered via `[StockAnalyzerIndicator(IndicatorType.MansfieldRS)]` on `CoreMansfieldRSIndicator` (`StockAnalyzer.Core.Models.Indicators.Statistics`, derives from `CorePairIndicatorBase`). Description: "Mansfield RS".'
  - value: '`CoreMansfieldRSParameter` (`StockAnalyzer.Core.Models.Parameters`, derives from `CorePairParameterBase`, implements `ICrossTickerParameter`):'
    items:
    - subject: '`Period` (`int`, default 52, range [1, 1000])'
      value: 'SMA baseline period in bars (`IndicatorDefaultConstants.MansfieldRsDefaultPeriod = 52`, matching Weinstein weekly usage; users may set e.g. 200 on daily charts).'
    - subject: '`ComparisonSymbol` (`string`, default: empty)'
      value: 'Benchmark ticker symbol. Required in Screener and `sa_calculate_indicators`; blank yields all null values.'
    - subject: '`PriceSource` (`PriceType`, default `Close`)'
      value: 'Price field of the primary chart symbol A.'
    - subject: '`ComparisonPriceSource` (`PriceType`, default `Close`)'
      value: 'Price field of the comparison benchmark symbol B.'
  - value: '`CoreMansfieldRSIndicator`:'
    items:
    - subject: Interface
      value: 'Implements `ICrossTickerIndicator` via `CorePairIndicatorBase` (`SetSecondaryCandles`).'
    - subject: Output Series
      value: 'One main series (`Values`), zero-centered percentage (`IncludeZeroBaseline = true`, `RsiColor`): `ratio_i = A_i / B_i`, `baseline_i = SMA(ratio, Period)`, `Main_i = (ratio_i / baseline_i - 1) * 100` in `decimal` precision. Null when `ratio_i` or any window bar is missing, `B_i == 0`, `baseline_i == 0`, or on `OverflowException`. `GetRequiredWarmupBars() = Period - 1`.'
    - subject: Availability
      value: 'Chart and `sa_calculate_indicators` (with `ComparisonDataAligner` external forward-fill); listed in `BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes`; lifted in Screener (`ScreenerIndicatorGroup` `"Math"`) via `ScreenerIndicatorEligibility` (`ComparisonSymbol` required, daily bars only). `FeatureChannelNormalizationDefaults` assigns `UnitStable`.'
```

### Universe Market Breadth Indicators (McClellanOscillator / MarketBreadth)

```yaml
id: api_specification_0223
kind: api
scope: 8. Statistics & Econometrics Indicators / Universe Market Breadth Indicators
definition:
  items:
  - subject: IndicatorTypes
    value: '`IndicatorType.McClellanOscillator` (`CoreMcClellanOscillatorIndicator` / `CoreMcClellanOscillatorParameter`, `"McClellan Oscillator"`) and `IndicatorType.MarketBreadth` (`CoreMarketBreadthIndicator` / `CoreMarketBreadthParameter`, `"Market Breadth"`) in `StockAnalyzer.Core.Models.Indicators.Statistics`.'
  - subject: IUniverseBreadthParameter & IUniverseBreadthIndicator
    value: '`StockAnalyzer.Core/Models/Indicators/IUniverseBreadthIndicator.cs`: `IUniverseBreadthParameter` defines `string UniverseGroupId { get; set; }`; `IUniverseBreadthIndicator` defines `string UniverseGroupId { get; set; }`, `MarketBreadthParameters BreadthParameters { get; }`, and `void SetUniverseBreadth(MarketBreadthResult? result, TimeFrame timeFrame)`.'
  - subject: Parameters
    items:
    - subject: Shared
      value: '`UniverseGroupId` (`[DisplayName("List / Filter")]`, `string`, default empty): workspace ticker group GUID (`""` emits all `null` at indicator level; invalid non-empty non-GUID throws `ArgumentOutOfRangeException`; `sa_calculate_indicators` and `sa_run_screener` refuse a missing, blank, `Guid.Empty` or non-GUID value with `INVALID_INDICATOR_PARAMETER` before calculation and never bind a group automatically). Uses the current group composition (`ITickerGroupResolver`); historical constituent changes are not reflected.'
    - subject: CoreMcClellanOscillatorParameter
      value: '`FastPeriod` (`int`, default 19, `[1, 500]`), `SlowPeriod` (`int`, default 39, `[2, 1000]`). Output series: `Main` (McClellan Oscillator, `IncludeZeroBaseline = true`), `SummationIndex`, `AdLine`. `IndicatorChartSuppression` suppresses `SummationIndex` and `AdLine` on charts while keeping them in DataWindow and Screener.'
    - subject: CoreMcClellanOscillatorParameter FastPeriod below SlowPeriod
      value: 'FastPeriod must be strictly less than SlowPeriod (equal periods give 0 on every bar, a larger fast period reverses the sign). MarketBreadthDateAligner.ValidateFastBelowSlow runs after both range checks in Validate() and in CalculateCore, throws ArgumentOutOfRangeException named FastPeriod, and Calculate reports it as a failure result. The same rule as sa_calculate_market_breadth (mcClellanFast < mcClellanSlow, INVALID_ARGUMENT).'
    - subject: CoreMarketBreadthParameter
      value: '`MetricMode` (`MarketBreadthMetricMode` with `[EnumDisplaySort]`: `AdRatio=0` `"Advance/Decline Ratio (%)"`, `PctAboveMa=1` `"Percentage Above Moving Average (%)"`, `AdLine=2` `"Advance-Decline Line"`, `NetNewHighs=3` `"Net New Highs"`, `Trin=4` `"Arms Index (Trading Index)"`, `Cvi=5` `"Cumulative Volume Index"`), `AdRatioBars` (default 20, `[1, 1000]`), `MaBars` (default 50, `[1, 1000]`), `HighLowBars` (default 20, `[1, 1000]`). `AdRatio` and `PctAboveMa` multiply `MarketBreadthCalculator` ratios by `100` (`IndicatorDefaultConstants.PercentScale`).'
    - subject: CoreMarketBreadthParameter display name
      value: 'One definition, CoreMarketBreadthParameter.FormatDisplayName, used by GetDisplayName and CoreMarketBreadthIndicator.Name: Type (Metric), with the one lookback of the mode appended as Type (Metric, bars) for AdRatio (AdRatioBars), PctAboveMa (MaBars) and NetNewHighs (HighLowBars), for example Market Breadth (Percentage Above Moving Average (%), 50). AdLine, Trin and Cvi have no lookback and keep Type (Metric).'
  - subject: Date alignment & provider injection
    items:
    - subject: MarketBreadthDateAligner
      value: '`StockAnalyzer.Core/Models/Indicators/Statistics/MarketBreadthDateAligner.cs`: aligns each candle `TimeFrameAggregator.PeriodMatchDate(Timestamp, timeFrame)` (`yyyy-MM-dd`) to `MarketBreadthResult.Series.Dates` via shared `PopulateAligned<T>` (`PopulateFromDoubles` with `double scale`, `PopulateFromInts`, `PopulateFromDecimals`); unaligned bars or non-finite values yield `null` (`IndicatorCalculationHelper.ToDecimalOrNull(scale == 1.0 ? value : value * scale)`).'
    - subject: IMarketBreadthSeriesProvider
      value: '`StockAnalyzer.Core/Services/Analysis/MarketBreadthSeriesProvider.cs`: resolves current members via `ITickerGroupResolver` (`DefaultMaxBreadthSymbols = 500`, `DefaultMaxFilterEvaluationSymbols = 1000`), executes `MarketBreadthCalculator.Calculate` on full stored history (`TimeFrame`), and caches by `MarketBreadthCacheKey` in a `BoundedLruCache` (`DefaultCacheCapacity = 8`, cleared by `TickerSyncService` after sync and by the Tickers-tab sync of `TickerListViewModel`, which also calls `ITimeFrameManager.InvalidateCache(symbol)`).'
    - subject: MarketBreadthCacheKey workspace version
      value: 'The key also holds IReadOnlyWorkspaceSource.GetVersion() (optional constructor argument of the provider; null keeps the former key). The version is read before the members are resolved, so a saved edit of a watchlist or of a filter rule misses the cache. The group resolver reads the saved workspace file, so an unsaved in-memory edit is not seen.'
    - subject: MarketBreadthSeriesProvider known limit
      value: 'A long-running MCP server process does not learn of data synchronized by the GUI: its cache is not dropped there (ClearCache is called only by the GUI). Separate plan B-5.'
    - subject: Chart / Pipeline Injection
      value: '`AnalysisPipelineService` accepts optional `IMarketBreadthSeriesProvider` and injects cached breadth via `InjectUniverseBreadthAsync` (`InferTimeFrame` for legacy overloads). In Avalonia UI, `ChartViewModel.ApplyDynamicUniverseGroupId` clones indicators whose `UniverseGroupId` is blank and binds the active workspace group clicked in the Tickers tab without mutating persisted settings.'
    - subject: Screener Prefetch & Eligibility
      value: 'Listed in `BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes` (refused by Backtest, Scatter plot, training export, prediction). `ScreenerIndicatorEligibility` (`IsUniverseBreadthType`) lifts `SynchronousCalculationUnsupported` for Screener (`ScreenerIndicatorGroup` `"Math"`, `api_specification_0191`). `ScreenerService` and `RunScreenerTool` pre-fetch distinct `UniverseBreadthKey` entries once per scan via `ScreenerUniverseBreadthInspector.Inspect` / `ComputeContextAsync` into `IScreenerEvaluationContext`, and `ScreenerValueExtractor` calls `SetUniverseBreadth` during extraction.'
```

---

## 9. Pattern Recognition & Market Structure

### Classical Candlestick Patterns

```yaml
id: api_specification_0068
kind: api
scope: 9. Pattern Recognition & Market Structure / Classical Candlestick Patterns
definition:
  items:
  - subject: Class
    value: '`CandlePatternDetector`'
  - subject: Usage
    value: Screener condition (`CandlePatternCondition`) or Chart markers.
  - subject: Supported Patterns (36 types)
    items:
    - subject: 1-Bar
      value: Marubozu, SpinningTop, Umbrella/Hammer, CrossDoji, DragonflyDoji, GravestoneDoji.
    - subject: 2-Bar
      value: Harami, Engulfing, TweezerBottom, TweezerTop, HomingPigeon.
    - subject: 3-Bar Reversal
      value: ThreeBlackCrows, ThreeWhiteSoldiers, MorningStar, EveningStar, AbandonedBaby, AdvanceBlock, Deliberation, StickSandwich.
    - subject: 3-Bar Continuation
      value: SideBySideWhiteLines, TasukiGap, GapThreeMethods.
    - subject: 4-Bar
      value: ThreeGapsUp, ThreeGapsDown, ThreeLineStrike.
    - subject: 5-Bar
      value: MatHold, Rising/FallingThreeMethods, LadderBottom, Breakaway.
  - subject: Architecture
    value: ZeroAllocation short-circuit evaluation ($5 \to 4 \to 3 \to 2 \to 1$ descending priority).
```

### ML-Based Chart Pattern Recognition (DTW)

```yaml
id: api_specification_0069
kind: api
scope: 9. Pattern Recognition & Market Structure / ML-Based Chart Pattern Recognition (DTW)
definition:
  items:
  - subject: Class
    value: '`PatternRecognitionService` (`IPatternRecognitionService`; native C#, no Python process)'
  - subject: Target Patterns (6 types)
    value: HeadAndShoulders, InverseHeadAndShoulders, DoubleTop, DoubleBottom, TripleTop, TripleBottom.
  - subject: Pipeline
    value: Z-normalized price window vs linearly stretched Z-normalized template; distance by `DtwMath.Calculate` (optional Sakoe-Chiba band).
  - subject: Parameters
    value: '`minWindow` (default 20), `maxWindow` (60), `windowStep` (5), `threshold` (0.5), `warpingRadius` (default 3; -1 = unconstrained, 0 = diagonal only), `shortSpanPenaltyAlpha` (0.5; 0 disables), `cancellationToken` (optional last parameter, default none).'
  - subject: Output
    value: 'Best window per pattern (`StartIndex`, `EndIndex`), sorted by `Probability` descending. `Probability` is a heuristic similarity score in (0, 1], not a statistical probability.'
  - subject: Errors
    value: 'Failure result when minWindow < 1, windowStep < 1, maxWindow < minWindow, warpingRadius < -1 or shortSpanPenaltyAlpha < 0.'
  - subject: Cancellation
    value: 'The token is checked once per window position; a cancelled scan throws OperationCanceledException to the caller and is NOT turned into a Failure result. Any other exception of the scan becomes a Failure result (the MCP tool sa_detect_chart_patterns reports it as a warning).'
  - subject: Settings
    value: '`appsettings` section `PatternRecognition` (`MinWindow` 20, `MaxWindow` 60, `WindowStep` 5, `DefaultThreshold` 0.5) is applied by `ScreenerViewModel` to `PatternMatchCondition`; fallback `ChartConstants.PatternRecognitionDefault*`.'
```

### Market Structure (BOS / CHoCH)

```yaml
id: api_specification_0070
kind: api
scope: 9. Pattern Recognition & Market Structure / Market Structure (BOS / CHoCH)
definition:
  items:
  - subject: Class
    value: '`MarketStructureDetector`'
  - subject: Events
    value: BOS (Break of Structure), CHoCH (Change of Character).
  - subject: Pipeline
    value: ZigZag Pivot sequence tracking.
```

### Harmonic Pattern Recognition

```yaml
id: api_specification_0071
kind: api
scope: 9. Pattern Recognition & Market Structure / Harmonic Pattern Recognition
definition:
  items:
  - subject: Class
    value: '`HarmonicPatternDetector`'
  - subject: Target Patterns
    value: Gartley, Bat, Butterfly, Crab (XABCD Fibonacci ratio evaluation within tolerance).
```

### Auto Elliott Wave

```yaml
id: api_specification_0072
kind: api
scope: 9. Pattern Recognition & Market Structure / Auto Elliott Wave
definition:
  items:
  - subject: Class
    value: '`ElliottWaveDetector`'
  - subject: Pipeline
    value: Theil-Sen regression and ZigZag pivot filtering for waves 1-5 and A-C.
```

### DTW Oscillator

```yaml
id: api_specification_0073
kind: api
scope: 9. Pattern Recognition & Market Structure / DTW Oscillator
definition:
  items:
  - subject: Class
    value: '`CoreStructuralDtwIndicator`'
  - subject: Parameters
    value: '`Period` (int, default: 14), `Lag` (int, default: 14), `WarpingRadius` (int, default: 3, range -1..50; -1 = unconstrained, 0 = diagonal only)'
  - subject: Output
    value: 'DTW distance (dimensionless, Z-normalized windows) between [i-Period+1..i] and [i-Period-Lag+1..i-Lag]; first value at index Period+Lag-1; 0 when both windows are flat; null when exactly one window is flat or a price is missing. No future bars, no Python process.'
```

### Granville's Law

```yaml
id: api_specification_0074
kind: api
scope: 9. Pattern Recognition & Market Structure / Granville's Law
definition:
  items:
  - subject: Class
    value: '`CoreGranvilleLawIndicator`'
  - subject: Parameters
    value: '`SmaPeriod` (int, default: 200)'
  - subject: Output
    value: 8 trading signals (Buy 1-4, Sell 1-4) as histogram.
```

---

## 10. AI & Infrastructure Services

### IPredictionService

```yaml
id: api_specification_0075
kind: api
scope: 10. AI & Infrastructure Services / IPredictionService
definition:
  items:
  - subject: Interface
    value: '`IPredictionService`'
  - subject: Implementation
    value: '`PredictionService` (Engine: Microsoft.ML.OnnxRuntime, package `Microsoft.ML.OnnxRuntime` 1.24.3)'
  - subject: Methods
    items:
    - subject: Task InitializeAsync()
      clauses:
      - fact: Loads ONNX model.
      - fact: Deferred, idempotent, semaphore-guarded.
      - fact: 'Permanent-failure short-circuit: a non-self-healing failure (model file absent, or contract validation failure)
          sets a flag and skips redundant `File.Exists`/`InferenceSession` construction on subsequent calls.'
    - subject: Task<PredictionResult> PredictAsync(IEnumerable<CandleData> candles)
      clauses:
      - fact: Executes inference through the resilience pipeline.
      - fact: Throws `ObjectDisposedException` when the service is disposed.
      - fact: Returns `PredictionResult.Empty` before entering the pipeline when the permanent-failure flag is set, when `candles`
          is null, or when `candles.Count < PredictionWindowSize`.
      - fact: A `Dispose()` racing an in-flight inference returns `PredictionResult.Empty` instead of calling into a freed
          session handle.
  - subject: Model File Resolution
    clauses:
    - fact: '`PathDiscovery.ResolvePredictionModelPath(PredictionModelPath)` resolves the ONNX file during load, in priority
        order: an absolute configured path is used verbatim;'
    - fact: else `<DataRoot>/Models/<filename>` when that file exists (the canonical runtime store — gitignored, operator-swappable,
        distinct from the `<DataRoot>/TrainingArtifacts/` training output);
    - fact: else `<AppContext.BaseDirectory>/<PredictionModelPath>` when that file exists (back-compat with a model shipped
        next to the executable and with test `Assets/*.onnx` fixtures);
    - fact: else `<DataRoot>/Models/<filename>` with the `Models` directory created so the not-found `FileNotFoundException`
        names the canonical location.
    - fact: Only the filename component feeds the `Models` directory, sanitized via `PathDiscovery.SanitizeFileName`, so a
        configured value containing `../` cannot escape it.
    - fact: 'When loading an unleased fallback model, `PredictionService` runs `VerifyFallbackModelIntegrity` before creating
        the ONNX `InferenceSession` (`PredictionSettings.ExpectedModelSha256` -> co-located `<model>.onnx.sha256` via
        `BoundedFileReader`; full verification rules in `docs/SA_ARCHITECTURE_RULES.md`).'
  - subject: Node Name Resolution
    clauses:
    - fact: '`PredictionService.ResolveNodeName(availableNames, configuredName)` (internal, static).'
    - fact: Configured name takes precedence.
    - fact: Single available node adopted directly.
    - fact: Multiple nodes resolved via `StringComparer.Ordinal` ascending sort, first key selected.
    - fact: Deterministic across runs.
  - subject: Model Contract Validation
    clauses:
    - fact: '`PredictionService.ValidateModelContract(...)` (internal, static, pure).'
    - fact: Runs during load after node resolution.
    - fact: A configured `InputNodeName`/`OutputNodeName` absent from the model throws `InvalidOperationException`.
    - fact: Non-tensor input or output rejected.
    - subject: Input rank
      modality: MUST
      action: be 3 (`[batch, WindowSize, FeaturesPerBar]`), output rank MUST be 2 (`[batch, ClassLabels.Count]`).
    - fact: Dimensions reported as `-1` are dynamic and accepted;
    - subject: fixed dimensions
      modality: MUST
      action: match `PredictionWindowSize`, `FeaturesPerBar` (`LogReturn` → 1, `LogReturnOhlc` → 4, otherwise 5), and `PredictionClassLabels.Count`.
    - fact: 'Any violation: dispose the session, set the permanent-failure flag, rethrow.'
    - fact: The resilience pipeline surfaces it as `PredictionResult.Empty`.
  - subject: Model Metadata Contract
    clauses:
    - fact: '`PredictionModelMetadata.Validate(session.ModelMetadata.CustomMetadataMap, ...)` (`StockAnalyzer.Core.Models`,
        static).'
    - fact: Runs during load immediately after `ValidateModelContract`, on the same fail path (dispose session, set permanent-failure
        flag, rethrow → `PredictionResult.Empty`).
    - fact: Reads the ONNX `metadata_props` embedded by the training tooling (`StockAnalyzer.Python/training/onnx_meta.py`).
    items:
    - subject: Validated keys
      clauses:
      - subject: '`feature_mode` (any wire string enumerated under `PredictionFeatureMode`, mapped by `PredictionModelMetadata.ParseFeatureMode`;
          an unrecognized value fails the load; a recognized value'
        modality: MUST
        action: equal `PredictionFeatureMode`), `window_size` (MUST parse as int and equal `PredictionWindowSize`), `feature_spec`
          (JSON of the training-side `FeatureSpec`; present only for a `ComposedFeatures` model; MUST be JSON-equivalent,
          whitespace-insensitive, to the running configuration's `FeatureSpec`; present on one side and absent on the other
          fails the load), `class_order` (comma-separated; MUST equal `PredictionClassLabels` in order, `Ordinal`; cross-check
          skipped when `target_type` is `regression`), `target_type` (absent, `classification`, or `regression`; any other
          value fails the load; `regression` suppresses the `class_order` cross-check).
    - subject: Informational keys (logged, not enforced)
      value: '`channels`, `channel_order`, `prediction_horizon`, `neutral_threshold`, `normalization`, `price_adjustment`,
        `model_contract_version`, `producer`, `created_utc`.'
    - subject: Provenance date keys (informational)
      clauses:
      - fact: '`training_start`/`training_end`/`validation_start`/`validation_end`, `YYYY-MM-DD`.'
      - fact: Populated by `dataset.train_val_date_ranges` from the dataset's own `date` column as the earliest/latest anchor-bar
          date of the chronological split's training and validation blocks, pooled over all symbols (`training_start`/`training_end`
          share the SSoT tuple `dataset.DATE_RANGE_KEYS` with `onnx_meta`).
      - fact: Because symbols cover unequal histories the pooled training span MAY overlap the pooled validation span;
      - fact: per-symbol chronological separation and the purge gap are unaffected.
      - fact: Empty strings only for models exported before this feature or for synthetic data with no `date` column;
      - fact: '`verify_model.py` VEC-7 asserts the four are all-populated-or-all-empty and each side ordered.'
      - fact: 'VEC-7 on a legacy contract: when `model_contract_version` is a number below the current one, the check of the full current key set is skipped with the visible line `legacy contract vN` (the key set of the older contract is not defined in Python and nothing is claimed about it); the keys the other checks read (`feature_mode`, `channels`, `window_size`, `class_order`) are still required, and a current-version model still fails on a missing key.'
    - clauses:
      - fact: A model with no `metadata_props` (empty/absent map) logs a warning and loads (backward compatibility with pre-contract
          models).
      - fact: A non-empty map that carries a known contract key (a wire string in `PredictionModelMetadata`'s public key-constant
          set, enumerated under `PredictionModelMetadata` below) but omits `feature_mode` is a partial/corrupt contract and
          fails the load;
      - fact: a metadata entry stamped by an unrelated tool (no known contract key) does not.
      - fact: Otherwise only a *present* key that disagrees fails the load.
  - subject: Disposal Safety
    clauses:
    - fact: the native `InferenceSession.Run` call and `Dispose()` share a monitor (`_inferenceGate`).
    - fact: '`Dispose()` sets a `volatile` disposed flag inside the lock before freeing the session.'
    - fact: The inference path re-checks the flag and `_session` non-null inside the lock and returns `PredictionResult.Empty`
        if either fails.
    - fact: Model-load publish of `_session` takes the same lock and disposes the freshly loaded session if `Dispose()` won
        the race.
    - fact: Concrete instance of the Disposal Race Guard rule (SA_ARCHITECTURE_RULES.md).
  - subject: Tensor Construction
    clauses:
    - fact: Zero-copy via `OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, buffer, shape)` wrapping an
        `ArrayPool<float>.Shared`-rented buffer.
    - fact: '`DenseTensor<float>`/`NamedOnnxValue` PROHIBITED in the inference call path.'
    - fact: '`InferenceSession.Run` receives a session-lifetime non-null `RunOptions` (constructed once, disposed with the
        session).'
    - fact: The input shape array and the input/output node-name arrays passed to `Run` are resolved once at load and cached,
        not re-allocated per inference.
    - fact: The per-inference `OrtValue` input and its one-element wrapper array are the only remaining per-call allocations
        besides `PredictionResult` and its `ClassScore[]`.
  - subject: Tensor Shape per `PredictionFeatureMode`
    clauses:
    - fact: '`OhlcvMinMax` → `[1, WindowSize, 5]`.'
    - fact: '`LogReturn` → `[1, WindowSize, 1]`.'
    - fact: '`ZScoreStandardized` → `[1, WindowSize, 5]`.'
    - fact: '`ZScoreOhlcvJoint` → `[1, WindowSize, 5]`.'
    - fact: '`LogReturnOhlc` → `[1, WindowSize, 4]`.'
    - fact: '`ComposedFeatures` → `[1, WindowSize, N]`, `N` = sum of the configured `FeatureSpec` channels'' output widths
        (data-defined, not fixed).'
  - subject: Composed-Feature D03 Resource Bounds
    clauses:
    - fact: '`IStockAnalyzerSettings.PredictionMaxComposedChannels` (default 1024, mirrors `FeatureSpec.MaxChannels`) bounds
        `FeatureSpec.Channels.Count`.'
    - fact: '`IStockAnalyzerSettings.PredictionMaxComposedTensorSizeMB` (default 256) bounds the `ComposedFeatures` input
        tensor byte size via `PredictionService.ComputeCheckedFeatureCount(windowSize, featuresPerBar, maxTensorBytes)` (internal,
        static; checked `long` arithmetic on `windowSize * featuresPerBar`; throws `InvalidOperationException` before any
        buffer is rented when the byte size exceeds the bound).'
    - fact: Both bounds sourced from configuration per the Change Policy's hardcoded-value prohibition;
    - fact: mirrored on the Python side by `StockAnalyzer.Python/training/dataset.py`'s `SA_MAX_COMPOSED_CHANNELS`/`SA_MAX_COMPOSED_TENSOR_SIZE_MB`
        environment variables.
  - subject: Output Dimension Guard
    clauses:
    - subject: inference output element count
      modality: MUST
      action: equal `PredictionClassLabels.Count`.
    - fact: A mismatch throws `InvalidOperationException` (fail closed, routed to Fallback).
    - fact: Clipping or truncating a wrong-width output PROHIBITED.
  - subject: Output Activation
    clauses:
    - fact: Softmax applied only when raw output is not already a probability distribution (`|1.0 - sum(rawOutput)| > SoftmaxSumTolerance`
        OR any negative value present).
    - fact: Otherwise raw output is used directly.
  - subject: Resilience Policy (`ResiliencePipeline<PredictionResult>`, outer to inner)
    clauses:
    - fact: Fallback (returns `PredictionResult.Empty` on any unhandled exception) → CircuitBreaker (`CircuitBreakerFailureRatio`/`CircuitBreakerMinimumThroughput`/`CircuitBreakerBreakDurationMs`/`CircuitBreakerSamplingDurationMs`,
        shared `IStockAnalyzerSettings` values also used by non-ML circuit breakers) → Retry (`PredictionRetryMaxAttempts`/`PredictionRetryBaseDelayMs`/`PredictionRetryMaxDelayMs`,
        exponential backoff with jitter).
    - fact: All three strategies handle exceptions broadly (`Handle<Exception>()`).
```

### PredictionResult

```yaml
id: api_specification_0076
kind: api
scope: 10. AI & Infrastructure Services / PredictionResult
definition:
  items:
  - subject: Type
    value: '`sealed record PredictionResult(string Label, float Probability, IReadOnlyList<ClassScore> Scores, float Confidence
      = 0f, float Entropy = 0f, bool IsFallback = false)`'
  - subject: PredictionResult.Empty
    clauses:
    - fact: static fallback instance.
    - fact: '`Label = "Unknown"`, `Probability = 0f`, `Scores = Array.Empty<ClassScore>()`, `IsFallback = true`.'
  - value: '`Label` set to `"Unknown"` when `Confidence < PredictionConfidenceThreshold`, otherwise set to the class label
      at the highest-probability index.'
```

### ClassScore

```yaml
id: api_specification_0077
kind: api
scope: 10. AI & Infrastructure Services / ClassScore
definition:
  items:
  - subject: Type
    value: '`readonly record struct ClassScore(string Label, float Score)`'
```

### PredictionFeatureMode

```yaml
id: api_specification_0078
kind: api
scope: 10. AI & Infrastructure Services / PredictionFeatureMode
definition:
  items:
  - subject: Type
    value: '`enum PredictionFeatureMode : byte { OhlcvMinMax = 0, LogReturn = 1, ZScoreStandardized = 2, ZScoreOhlcvJoint
      = 3, LogReturnOhlc = 4, ComposedFeatures = 5 }`'
  - subject: Location
    value: '`StockAnalyzer.Core.Models`'
  - value: Selected via `IStockAnalyzerSettings.PredictionFeatureMode` (bound from `PredictionSettings.FeatureMode`).
  - value: 'Wire strings (ONNX `metadata_props.feature_mode`, shared with `StockAnalyzer.Python/training` `dataset.FEATURE_MODES`):
      `ohlcv_minmax` → `OhlcvMinMax`, `log_return` → `LogReturn`, `zscore` → `ZScoreStandardized` (per-channel), `zscore_joint`
      → `ZScoreOhlcvJoint` (O/H/L/C pooled mean/std; geometry-preserving), `log_return_ohlc` → `LogReturnOhlc` (4 intrabar
      channels: gap, high/open, low/open, close/open), `composed_features` → `ComposedFeatures` (user-composed variable-width
      channel set, see `FeatureSpec` below).'
```

### PredictionModelMetadata

```yaml
id: api_specification_0079
kind: api
scope: 10. AI & Infrastructure Services / PredictionModelMetadata
definition:
  items:
  - subject: Type
    value: '`static class PredictionModelMetadata`'
  - subject: Location
    value: '`StockAnalyzer.Core.Models`'
  - subject: Public key constants
    clauses:
    - fact: '`FeatureModeKey` `WindowSizeKey` `ClassOrderKey` `TargetTypeKey` (validated; `TargetTypeKey` accepts absent/`classification`/`regression`,
        wire values `TargetTypeClassification`/`TargetTypeRegression`);'
    - fact: '`ContractVersionKey` `ProducerKey` `CreatedUtcKey` `TrainingStartKey` `TrainingEndKey` `ValidationStartKey` `ValidationEndKey`
        (informational, emitted in the load-success log line).'
    - fact: '`LagsKey` ("lags") and `ClipSigmaKey` ("clip_sigma") (feature scaling and lookback metadata keys).'
    - fact: String values equal the matching `onnx_meta.CONTRACT_KEYS` entries.
  - subject: PredictionFeatureMode? ParseFeatureMode(string?)
    clauses:
    - fact: wire string → enum, case/whitespace-insensitive;
    - fact: '`null` for unknown/empty.'
  - subject: void Validate(IReadOnlyDictionary<string,string>? metadata, PredictionFeatureMode expectedFeatureMode, int expectedWindowSize,
      IReadOnlyList<string> expectedClassLabels, ILogger logger, string? expectedFeatureSpec = null)
    clauses:
    - fact: see `IPredictionService` → Model Metadata Contract.
    - fact: Null/empty map → warn + return;
    - fact: a non-empty map with a known contract key but no `feature_mode`, a present-but-mismatched validated key, or an
        unrecognized `target_type` value → `InvalidOperationException`.
    - fact: '`target_type` `regression` skips the `class_order` cross-check.'
    - fact: '`expectedFeatureSpec` is canonical JSON of the configured `FeatureSpec` for a `ComposedFeatures` model;'
    - fact: a `feature_spec` metadata key with no matching `expectedFeatureSpec`, an `expectedFeatureSpec` with no matching
        metadata key, or a JSON-inequivalent pair all throw.
```

### PredictionSettings

```yaml
id: api_specification_0080
kind: api
scope: 10. AI & Infrastructure Services / PredictionSettings
definition:
  items:
  - subject: Location
    value: '`StockAnalyzer.Core.Models.Settings.PredictionSettings`'
  - subject: Properties
    value: '`ModelPath` (string), `WindowSize` (int), `FeatureMode` (`PredictionFeatureMode`), `ConfidenceThreshold` (float,
      0.0-1.0), `InputNodeName`/`OutputNodeName` (string?, null triggers auto-resolution), `ClassLabels` (string[]), `RetryMaxAttempts`
      (int, minimum 1), `RetryBaseDelayMs`/`RetryMaxDelayMs` (int).'
  - subject: Validate()
    value: Enforces non-empty `ModelPath`, positive `WindowSize`, `ConfidenceThreshold` within [0.0, 1.0], non-empty `ClassLabels`,
      `RetryMaxAttempts >= 1` (Polly `RetryStrategyOptions` constraint), positive `RetryBaseDelayMs`, `RetryMaxDelayMs >=
      RetryBaseDelayMs`.
```

### IPredictionSettingsManager

```yaml
id: api_specification_0081
kind: api
scope: 10. AI & Infrastructure Services / IPredictionSettingsManager
definition:
  items:
  - subject: Interface
    value: '`IPredictionSettingsManager` (StockAnalyzer.Core.Services)'
  - subject: Implementation
    value: '`PredictionSettingsManager` (Singleton via DI)'
  - subject: Persistence
    value: Atomic JSON write via `AtomicJsonFile` at `Data/Config/ai_prediction_settings.json`.
  - subject: Properties
    value: '`WindowSize` (int, default: 60, clamped [10, 500]).'
  - subject: Methods
    value: '`SetWindowSize(int value)`, `Task LoadAsync()`, `Task SaveAsync()`.'
```

### IModelMetadataAnnotationService

```yaml
id: api_specification_0081_annotation
kind: api
scope: 10. AI & Infrastructure Services / IModelMetadataAnnotationService
definition:
  items:
  - subject: Interface
    value: '`IModelMetadataAnnotationService` (StockAnalyzer.Core.Services)'
  - subject: Implementation
    value: '`ModelMetadataAnnotationService` (Singleton via DI)'
  - subject: Persistence
    value: 'Atomic JSON write via `AtomicJsonFile.SaveAsync(..., preserveBackup: true)` with `SerializedPathGate.AcquireAsync` at `Data/Models/model_annotations.json`.'
  - subject: Quarantine Fallback
    value: 'If deserialization fails due to corruption, invalid file is quarantined to `Data/Models/model_annotations.corrupted.<timestamp>.json`, and any `.bak` backup is restored automatically.'
  - subject: Core Types
    items:
    - clauses:
      - fact: '`ModelArtifactKind`: enum (`Prediction`, `ReinforcementLearning`, `PortfolioReinforcementLearning`).'
      - fact: '`ModelMetadataKey`: readonly record struct (`ModelArtifactKind Kind, string ModelId`).'
      - fact: '`ModelUpdateHistoryEntry`: record (`long Sequence, DateTimeOffset TimestampUtc, string FieldName, string? OldValue, string? NewValue, string? Reason = null`).'
      - fact: '`ModelMetadataAnnotation`: record (`ModelMetadataKey Key, string? CustomDisplayName, DateTimeOffset AnnotationCreatedUtc, DateTimeOffset UpdatedUtc, ImmutableList<ModelUpdateHistoryEntry> History`).'
      - fact: '`ModelMetadataStore`: record (`int SchemaVersion, long Revision, ImmutableList<ModelMetadataAnnotation> Entries`). SchemaVersion is 1.'
  - subject: Methods
    items:
    - subject: Task InitializeAsync(CancellationToken cancellationToken = default)
      clauses:
      - fact: 'Asynchronously loads annotations from disk under lock. If the file does not exist, marks initialized with an empty store.'
    - subject: ModelMetadataAnnotation? GetAnnotation(ModelMetadataKey key)
      clauses:
      - fact: 'Retrieves current annotation from in-memory volatile snapshot. Triggers EnsureSynchronouslyLoadedIfPresent if uninitialized.'
    - subject: string ResolveDisplayName(ModelMetadataKey key, string fallbackName)
      clauses:
      - fact: 'Returns CustomDisplayName if present and non-empty; otherwise returns fallbackName.'
    - subject: Task<ModelMetadataAnnotation> SetCustomDisplayNameAsync(ModelMetadataKey key, string newDisplayName, string? reason = null, CancellationToken cancellationToken = default)
      clauses:
      - fact: 'Validates string length <= 128 characters and rejects control characters.'
      - fact: 'Performs no-op return if normalized value matches existing display name.'
      - fact: 'Appends ModelUpdateHistoryEntry (Sequence monotonically increasing, trimmed to max 100 entries per model) and atomically persists to disk.'
    - subject: Task<ModelMetadataAnnotation> ClearCustomDisplayNameAsync(ModelMetadataKey key, string? reason = null, CancellationToken cancellationToken = default)
      clauses:
      - fact: 'Clears CustomDisplayName (sets to null) while preserving update history entry with FieldName "CustomDisplayName".'
```

### IMLDataProcessor

```yaml
id: api_specification_0082
kind: api
scope: 10. AI & Infrastructure Services / IMLDataProcessor
definition:
  items:
  - subject: Interface
    value: '`IMLDataProcessor`'
  - subject: Implementation
    value: '`MLDataProcessor`'
  - subject: Shared Constants
    value: '`Epsilon` (1e-7f, boundary-guard threshold for all formulas below), `SoftmaxSumTolerance` (1e-4f), `MaxStackAllocWindowSize`
      (256, stackalloc-vs-heap threshold shared with `PredictionService`).'
  - subject: Methods
    items:
    - clauses:
      - fact: '`float[] NormalizeCandles(IReadOnlyList<CandleData> candles)` / `void NormalizeCandles(..., Span<float> destination)`
          / `void NormalizeCandles(..., int startIndex, int count, Span<float> destination)`: OHLC Min-Max normalization.'
      - fact: Price range `<= Epsilon` (flatline) yields `0.5f`.
      - fact: Volume normalized via Log-Min-Max (`Math.Log(1.0 + max(0, Volume))`);
      - fact: zero range yields `0.0f`.
    - subject: void ComputeLogReturns(candles, startIndex, count, destination)
      clauses:
      - fact: '`Log(Close_t / Close_{t-1})`.'
      - fact: First bar in range and any non-positive Close yield `0.0f`.
    - subject: void ComputeLogReturnsOhlc(candles, startIndex, count, destination)
      clauses:
      - fact: four intrabar channels per bar, bar-major `[gap, high/open, low/open, close/open]` = `Log(Open_t/Close_{t-1})`
          (first bar `0.0f`), `Log(High_t/Open_t)`, `Log(Low_t/Open_t)`, `Log(Close_t/Open_t)`.
      - fact: Any non-positive numerator/denominator yields `0.0f`.
      - fact: Backs `PredictionFeatureMode.LogReturnOhlc`.
    - subject: void ComputeZScore(ReadOnlySpan<float> values, Span<float> destination)
      clauses:
      - fact: Population Z-Score.
      - fact: Standard deviation `<= Epsilon` yields `0.0f` for all outputs.
    - subject: void NormalizeZScoreOhlcv(candles, startIndex, count, destination)
      clauses:
      - fact: each OHLCV channel independently population Z-Score standardized across the window;
      - fact: writes 5 interleaved channels per bar.
      - fact: A channel standard deviation `<= Epsilon` yields `0.0f` for that channel.
      - fact: Per-channel scaling is not monotonic across channels, so candle geometry is not preserved (unlike `ComputeJointZScoreOhlcv`).
      - fact: Backs `PredictionFeatureMode.ZScoreStandardized`.
    - subject: void ComputeJointZScoreOhlcv(candles, startIndex, count, destination)
      clauses:
      - fact: O/H/L/C standardized against one pooled mean/std over all four price channels in the window (Volume standardized
          separately);
      - fact: writes 5 interleaved channels per bar.
      - fact: Pooled price std or Volume std `<= Epsilon` yields `0.0f` for that block.
      - fact: Monotonic, so candle geometry is preserved.
      - fact: Backs `PredictionFeatureMode.ZScoreOhlcvJoint`.
    - subject: void ComputeSoftmax(ReadOnlySpan<float> logits, Span<float> probabilities)
      clauses:
      - fact: Numerically stable (max-subtraction).
      - fact: Falls back to uniform distribution (`1/K`) when the exponential sum is `<= Epsilon` or `NaN`.
    - subject: (float Confidence, float Entropy) ComputeConfidenceAndEntropy(ReadOnlySpan<float> probabilities)
      clauses:
      - fact: '`Confidence = max(p)`.'
      - fact: Shannon entropy excludes `p <= Epsilon` terms from the sum.
  - subject: Numeric Contract
    clauses:
    - fact: feature-window statistics (min, max, mean, standard deviation, pooled O/H/L/C mean/std) are accumulated in `double`.
    - fact: Only the value written to the `Span<float>` destination is narrowed to `float`.
    - fact: '`CandleData` `decimal` OHLC/Volume is converted to `double` at this ML-feature boundary.'
    - fact: 'This is the one sanctioned exception to the `decimal`-only price-calculation invariant: the ONNX input tensor
        is `float32` and the model is trained on the `StockAnalyzer.Python/training/dataset.py` `float64` pipeline, so `decimal`
        does not reach the model.'
    - fact: The transforms mirror `dataset.py` (`normalize_ohlcv_minmax`, `zscore_standardized`, `zscore_joint_standardized`,
        `compute_log_returns`, `compute_log_returns_ohlc`) statement-for-statement.
    - fact: C#/Python equality is verified by `MLDataProcessorParityTests` against `Tests/StockAnalyzer.Core.Tests/Assets/feature_parity_vectors.json`
        within `1e-4` absolute (`ONNX_ATOL`; residual is float32-vs-float64 rounding).
    - fact: The parity vector set includes a high-nominal-price window that fails at `float32` accumulation.
  - subject: Zero-Allocation
    clauses:
    - fact: All methods operate on caller-supplied `Span<T>`/`ReadOnlySpan<T>` buffers.
    - fact: No heap allocation inside the calculation loops.
    - fact: Internal `double` scratch buffers follow the same `MaxStackAllocWindowSize` stackalloc-vs-heap rule.
```

### TrainingJobConfig

```yaml
id: api_specification_0083
kind: api
scope: 10. AI & Infrastructure Services / TrainingJobConfig
definition:
  items:
  - subject: Type
    value: '`sealed record TrainingJobConfig` (`StockAnalyzer.Core.Models.Training`)'
  - clauses:
    - fact: The single hand-off contract for a model-training run.
    - fact: Shared by the Avalonia training wizard, `run_training.py --config <job.json>`, and the ONNX `metadata_props` stamped
        onto the produced model.
    - fact: Wire shape fixed by `TrainingConfigJson` below.
  - subject: Properties
    clauses:
    - subject: '`Symbols` (`string[]`, required, non-empty, no blank entries), `StartDate`/`EndDate` (`DateOnly?`, inclusive
        parquet `date` bounds, `null` = unbounded), `Timeframe` (`TrainingTimeframe`, default `Daily`), `Framework` (`TrainingFramework`,
        default `PyTorch`), `Architecture` (`string`, required, free-form; trainer validates the concrete value, e.g. `lstm`/`gru`/`cnn`/`gbdt`),
        `FeatureMode` (`PredictionFeatureMode`, default `OhlcvMinMax`; `OhlcvMinMax` and `ComposedFeatures` supported this
        release), `FeatureSpec` (`Training.FeatureSpec?`, the ordered composed channel set; required and non-empty when `FeatureMode`
        is `ComposedFeatures`,'
      modality: MUST
      action: be `null` for every other mode; echoed into the ONNX `metadata_props["feature_spec"]`), `WindowSize`/`Horizon`
        (`int`, required, positive), `TargetType` (`TargetType`, default `Classification`; `Regression` selects a single-value
        forward-log-return head), `NSplits` (`int`, default `WalkForwardDataRequirement.DefaultSplitCount`; walk-forward fold
        count passed to the trainer as `--wf-splits`; MUST be at least 2), `Gap` (`int?`, purge margin in bars between each
        fold's train and test blocks; `null` → Python default `WindowSize + Horizon - 1`; non-negative when set), `OosTailDays`
        (`int?`, calendar-day length of a fixed out-of-sample tail withheld from training and cross-validation and scored
        once; `null` disables the holdout; non-negative when set), `Hyperparameters` (`IReadOnlyDictionary<string,string>`,
        default empty), `OutputName` (`string?`, optional artifact base name; `null`/blank → orchestrator derives `{scope}_{timeframe}_{task}_{arch}_{feattag}_{RunId}`),
        `RunId` (`string?`, orchestrator-assigned; set by `TrainingOrchestrator` immediately before serialization, never by
        the wizard UI; threaded through to `run_training.py` so both sides share one identifier for the experiment-log folder,
        the trainer's `run_id=` log line, and the derived artifact filename stem), `IndicatorChannelExportPaths` (`IReadOnlyDictionary<string,string>?`,
        symbol → parquet-file-path map; `null` for every `OhlcvMinMax` run and every Price-only `ComposedFeatures` run; populated
        by `TrainingOrchestrator` via Daily `ExportAsync` or finalized-source `ExportPreparedAsync` before serialization when an Indicator-kind channel
        is present, so `run_training.py` reads the C#-computed indicator values instead of re-deriving indicator formulas
        in Python).
    - fact: '`SourceManifestPath` is required for Weekly/Monthly `ComposedFeatures` containing Indicator channels. `PreparedInputDir`
        is assigned after source validation and is the only Python OHLCV directory for that run. `SourceProvenance` records
        provider ID, dataset revision, as-of UTC and each copied source SHA-256 in the experiment config and result.'
    - fact: '`FixedZScore` enables training-fitted, frozen mean and standard deviation; `ClipSigma` is an optional finite positive clipping threshold and `Lags` are distinct positive bar offsets. Clipping and lags require fixed z-score. Composed-feature lags belong to `FeatureSpec.Lags`; the top-level `Lags` must be empty. A fixed z-score composed feature cannot also request per-window channel normalization. Expanded channels and the float32 window tensor are checked against the training resource limits.'
    - fact: '`Calibration` (`bool`, default false; opt-in temperature calibration, see api_specification_t12_model_calibration), `EnsembleMethod` (`TrainingEnsembleMethod`, default `None`), `EnsembleMembers` (`int`, default 5; the Bagging member count, ignored for other methods), `StackingBases` (`IReadOnlyList<string>`, default empty; each entry `framework[:architecture]`), `StackingWeightSource` (`StackingWeightSource`, default `PastOutOfFold`; where the Stacking mixture weights are fitted, Stacking only), `Pretraining` (`TrainingPretraining`, default `None`), `Cpcv` (`bool`, default false), `CpcvGroups` (`int`, default 6) and `CpcvTestGroups` (`int`, default 2). Contracts of these values: api_specification_t13_ensemble_training, api_specification_t13_ssl_pretraining, api_specification_t14_cpcv_evaluation.'
    - fact: 'Checkpoint initialization controls (contract: api_specification_t08_training_checkpoint): `InitializationMode` (`TrainingInitializationMode` = `Fresh` | `FineTune` | `Resume`, default `Fresh`), `CheckpointPath` (`string?`, a native checkpoint JSON: the `best.json` of a parent fold for FineTune, the run manifest `run.json` for Resume), `ParentModelId` (`string?`, 64 lowercase hex characters, FineTune only), `ParentModelHash` (`string?`, resolved by the orchestrator from the verified generation registry before launch and never typed by the user) and `FreezePaths` (`IReadOnlyList<string>`, default empty; normalized module names, PyTorch FineTune only).'
    - fact: '`ResourceLimits` is the Core-resolved, versioned per-run resource contract, and `RemainingRunBudgetSeconds` is the positive budget remaining after source preparation. The orchestrator supplies both before child launch; Python rejects missing or inconsistent contracts.'
  - subject: void Validate()
    clauses:
    - fact: throws `InvalidOperationException` for empty/blank `Symbols`, blank `Architecture`, non-positive `WindowSize`/`Horizon`,
        `NSplits` outside 2..10, negative `Gap`, negative `OosTailDays`, `StartDate > EndDate`, `FeatureMode` not one of `OhlcvMinMax`/`ComposedFeatures`,
        a `ComposedFeatures` config with a null or invalid `FeatureSpec`, a non-`ComposedFeatures` config with a non-null
        `FeatureSpec`, a missing source manifest for Weekly/Monthly composed Indicator training, null `Hyperparameters`,
        or an `OutputName` containing `Path.GetInvalidFileNameChars()`.
    - fact: 'Validate additionally throws `InvalidOperationException` for: `Calibration` with a regression target or a finalized-manifest source; an undefined `EnsembleMethod`; an `EnsembleMethod` other than `None` with a regression target, with calibration, pretraining, FineTune or Resume; Bagging with `EnsembleMembers` outside 2..`TrainingResourceOverrides.MaximumEnsembleMembers`; Stacking with a `StackingBases` count outside the same range, an entry rejected by `TrainingEnsembleContract.TryParseBase` or a duplicate entry; `StackingBases` set for any other method; an undefined `StackingWeightSource`, or a `StackingWeightSource` other than `PastOutOfFold` with any method but Stacking; an undefined `Pretraining`, or `Pretraining` with a non-PyTorch framework or FineTune; `Cpcv` with a shape rejected by `TrainingCpcvContract.CombinationCount` (1 <= test groups < groups <= 20 and at most 45 combinations), or with an ensemble, FineTune or Resume. The CPCV shape is checked only while `Cpcv` is true.'
    - fact: 'Validate throws `InvalidOperationException` for the checkpoint initialization controls: an undefined `InitializationMode`; `Fresh` with any of `CheckpointPath`, `ParentModelId`, `ParentModelHash` or a non-empty `FreezePaths`; FineTune or Resume with the TensorFlow framework, and Resume with any framework except PyTorch; a missing `CheckpointPath` or one whose extension is not `.json` (an ONNX never restores training); Resume with `ParentModelId`, `ParentModelHash` or `FreezePaths` (a resumed run restores its original lineage and freeze paths); FineTune whose `ParentModelId` is not 64 lowercase hex characters or whose `ParentModelHash`, when given, is not; a non-empty `FreezePaths` with a framework other than PyTorch; `FreezePaths` that repeat or are not normalized module names (`TrainingCheckpointContract.IsModulePath`). A regression target with a framework other than PyTorch is rejected as well.'
    - fact: Checks cardinality/range only;
    - fact: no file-system access.
```

### TrainingRunResult

```yaml
id: api_specification_0084
kind: api
scope: 10. AI & Infrastructure Services / TrainingRunResult
definition:
  items:
  - subject: Type
    value: '`sealed record TrainingRunResult` (`StockAnalyzer.Core.Models.Training`)'
  - clauses:
    - fact: Outcome of a completed (or failed) training run.
    - fact: Returned by `ITrainingOrchestrator` and recorded by `IExperimentLogService` alongside the originating `TrainingJobConfig`.
  - subject: Properties
    value: '`RunId` (`string`, required, `yyyyMMdd-HHmmssfff-{8-hex-char GUID suffix}`; generated exactly once by `TrainingOrchestrator`
      and passed to `run_training.py` via `TrainingJobConfig.RunId` so both sides use the same identifier; also the experiment-log
      folder name and the ONNX artifact filename stem), `Success` (`bool`, required, `true` when the trainer exited 0 and
      produced an ONNX artifact), `ExitCode` (`int`), `OnnxArtifactPath`/`MetricsArtifactPath` (`string?`, absolute paths
      under `<DataRoot>/TrainingArtifacts/`, `null` on failure/absence), `CheckpointManifestPath` (`string?`, absolute path of the native run manifest `run.json` that the trainer announced with `ARTIFACT:checkpoint` before it fitted anything, `null` when none was announced; the manifest of a failed or cancelled run stays valid for Resume, see api_specification_t08_training_checkpoint), `EnsembleManifestPath` (`string?`, absolute path of the `.ensemble.json` of a Bagging/Stacking run, `null` for a single model; `OnnxArtifactPath` then names member 1 so single-model consumers keep working), `Metrics` (`IReadOnlyDictionary<string,double>`,
      default empty; the final aggregated report — accuracy/majority baseline/macro-F1/log-loss/…; per-fold and out-of-sample
      breakdowns stream live via `TrainingProgress.Metric` and are not retained here), `Message` (`string?`, failure reason
      or short completion summary), `StartedUtc`/`CompletedUtc` (`DateTimeOffset`), `ResourceLimits` (the effective per-run snapshot).'
```

### TrainingProgress

```yaml
id: api_specification_0085
kind: api
scope: 10. AI & Infrastructure Services / TrainingProgress
definition:
  items:
  - subject: Type
    value: '`sealed record TrainingProgress` (`StockAnalyzer.Core.Models.Training`)'
  - value: One progress update streamed from a running job, parsed from the trainer's stdout protocol (`STAGE:<name>`, `PROGRESS:<0-100>`,
      `METRIC:<json>`).
  - subject: Properties
    value: '`Stage` (`string?`, e.g. `load`/`build_dataset`/`fold 2/5`/`export`/`verify`), `Percent` (`int`, 0-100), `Metric`
      (`IReadOnlyDictionary<string,double>?`, latest `METRIC:` payload or `null`), `CheckpointManifestPath` (`string?`, the run manifest path once the trainer has announced it with `ARTIFACT:checkpoint`; every later update carries it, it is durable from before the first fit and remains available after cancellation).'
  - subject: '`METRIC:` cadence'
    clauses:
    - fact: Each outer fold trains and scores its own model against a purged validation interval; a fold result is emitted only after independent score evidence is available.
    - fact: The final independently scored fold is the release candidate. Optional out-of-sample metrics and the final aggregate follow the fold rows; an evaluation failure prevents release publication.
    - fact: An older trainer's `METRIC:` line omitting `fold_is_holdout` is read as `0.0` by `FoldMetricRow.FromMetric`.
    - fact: '`TrainingOrchestrator` keeps the last `METRIC:` as `TrainingRunResult.Metrics`.'
    - fact: 'CPCV evaluation (api_specification_t14_cpcv_evaluation) runs in stage `cpcv` (progress 85-91) and emits one `METRIC:` line per combination with `cpcv_`-prefixed keys (`cpcv_combination`, `cpcv_combinations`, `cpcv_n_train`, `cpcv_n_test` and the combination scores) and no `fold` key, so a consumer never reads them as outer-fold rows. The final flat metric adds `cpcv_combination_count` and `cpcv_<metric>_mean` / `cpcv_<metric>_std`.'
    - fact: 'Artifact lines are `ARTIFACT:<kind>:<path>`. A single-model run prints `onnx`, `metrics`, `analysis`, optionally `calibration`, `explain`, `scaler` and a native `checkpoint` manifest. A Bagging/Stacking run prints `ensemble_checkpoints` (the directory that holds the member checkpoint directories `<run id>-mNN`) before the first member starts, `ensemble_member` as soon as each member is published, `ensemble` (the manifest) as soon as it is written, and `onnx` naming member 1. `TrainingOrchestrator` keeps `onnx`, `metrics`, `checkpoint` and `ensemble`, plus `ensemble_member` and `ensemble_checkpoints` for the rollback of a run that does not succeed; the other kinds are for the Python publish step and are not stored in `TrainingRunResult`.'
```

### TrainingTimeframe / TrainingFramework

```yaml
id: api_specification_0086
kind: api
scope: 10. AI & Infrastructure Services / TrainingTimeframe / TrainingFramework
definition:
  items:
  - subject: enum TrainingTimeframe { Daily = 0, Weekly = 1, Monthly = 2 }
    clauses:
    - fact: bar-aggregation level;
    - fact: selects the source parquet directory (`Data/Daily`/`Data/Weekly`/`Data/Monthly`) written by the C# `TimeFrameParquetGenerator`.
    - fact: '`WindowSize`/`Horizon` are counted in bars, so calendar span changes with this selection (75 daily bars vs 75
        weekly bars are not comparable).'
  - subject: enum TrainingFramework { PyTorch = 0, LightGBM = 1, TensorFlow = 2 }
    value: Python trainer a job dispatches to (`train_pytorch.py`/`train_lightgbm.py`/`train_tensorflow.py`).
  - subject: Wire strings
    value: see `TrainingConfigJson` below.
```

### TrainingConfigJson

```yaml
id: api_specification_0087
kind: api
scope: 10. AI & Infrastructure Services / TrainingConfigJson
definition:
  items:
  - subject: Type
    value: '`static class TrainingConfigJson` (`StockAnalyzer.Core.Models.Training`)'
  - clauses:
    - fact: Single source of truth for `TrainingJobConfig`/`TrainingRunResult` JSON serialization.
    - fact: '`Options`: snake_case property names, lower-case enum wire strings, indented, nulls omitted (`DefaultIgnoreCondition.WhenWritingNull`).'
  - subject: Utf8NoBom
    clauses:
    - fact: '`new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)`.'
    - fact: REQUIRED for every write of this contract to a file read by Python's `Path.read_text(encoding="utf-8")`, which
        does not strip a BOM;
    - fact: the static `Encoding.UTF8` instance emits one and breaks `json.loads`.
  - subject: '`Serialize(TrainingJobConfig)` / `DeserializeConfig(string)`'
    value: round-trip helpers using `Options`.
  - subject: Enum wire strings
    clauses:
    - fact: '`TrainingTimeframe` → `daily`/`weekly`/`monthly`.'
    - fact: '`TrainingFramework` → `pytorch`/`lightgbm`/`tensorflow`.'
    - fact: '`PredictionFeatureMode` → `ohlcv_minmax`/`log_return`/`zscore`/`zscore_joint`/`log_return_ohlc`/`composed_features`
        (shared with `PredictionModelMetadata.ParseFeatureMode`).'
    - fact: '`TargetType` → `classification`/`regression` (`TrainingTargetTypeJsonConverter`).'
    - fact: '`TrainingEnsembleMethod` → `none`/`bagging`/`stacking` (mirror of `ensemble.METHODS`); `TrainingPretraining` → `none`/`masked_reconstruction` (mirror of `onnx_meta.PRETRAINING_METHODS`); `StackingWeightSource` → `past_out_of_fold`/`release_meta_segment` (mirror of `ensemble.WEIGHT_SOURCES`); `TrainingInitializationMode` → `fresh`/`fine_tune`/`resume` (mirror of `checkpoints.MODES`). All of them reject integer values.'
    - fact: An unrecognized wire string throws `JsonException`.
  - subject: Plain fields
    clauses:
    - fact: '`n_splits` (int), `gap` (int?, omitted when null), `oos_tail_days` (int?, omitted when null);'
    - fact: '`calibration` (bool), `ensemble_method`, `ensemble_members` (int), `stacking_bases` (string list), `stacking_weight_source`, `pretraining`, `cpcv` (bool), `cpcv_groups` (int), `cpcv_test_groups` (int): each is written only while its value differs from the default the Python `JobConfig` assumes for an absent key (a modifier on the type info decides this, because `JsonIgnoreCondition.WhenWritingDefault` cannot express it for integers and lists), so a job that uses none of them stays readable by an older training package, which rejects unknown keys; a config that omits them is read with their defaults. `run_training.py` drops them from its resume job contract when unused (the ensemble keys always, because an ensemble never resumes). The error for an unknown config key says that the training package may be older than the application that wrote the config. The checkpoint initialization keys follow the ordinary rules: `initialization_mode` and `freeze_paths` are always written, `checkpoint_path`, `parent_model_id` and `parent_model_hash` are omitted when null.'
    - fact: all snake_case, mirrored by `run_training.py`'s `JobConfig` dataclass.
```

### WalkForwardDataRequirement

```yaml
id: api_specification_0088
kind: api
scope: 10. AI & Infrastructure Services / WalkForwardDataRequirement
definition:
  items:
  - subject: Type
    value: '`static class WalkForwardDataRequirement` (`StockAnalyzer.Core.Models.Training`)'
  - subject: int MinimumRawBars(int windowSize, int horizon, int splitCount = DefaultSplitCount, int? gap = null)
    clauses:
    - subject: minimum raw (unwindowed) bar count a symbol's filtered date range
      modality: must
      action: contain for `dataset.walk_forward_split` to form at least one non-empty train/validation fold.
    - fact: '`gap` `null` → the Python default purge gap `windowSize + horizon - 1`;'
    - fact: an explicit value is the caller-supplied `TrainingJobConfig.Gap`.
    - fact: Throws `ArgumentOutOfRangeException` for non-positive `windowSize`/`horizon`/`splitCount` or negative `gap`.
  - subject: int ResolveGap(int windowSize, int horizon, int? gap = null)
    value: 'The purge gap a run uses: `gap` when given, else `windowSize + horizon - 1` (checked arithmetic). The single definition behind `MinimumRawBars` / `MinimumRawBarsForTraining` and the Training Wizard sufficiency warnings (`TrainingDataSufficiency`).'
  - subject: DefaultSplitCount = 5
    value: mirrors Python `dataset.DEFAULT_WF_SPLITS`.
  - subject: DefaultHorizon = 5
    value: mirrors Python `dataset.DEFAULT_HORIZON` (verified by `HyperparameterDomainParityTests`).
  - clauses:
    - fact: Closed-form derivation of the expanding-window split.
    - fact: 'Two distinct quantities: the raw-vs-windowed-sample offset is always `windowSize + horizon - 1`;'
    - fact: the purge gap is `gap` (equal to the offset only at the default).
    - fact: Cross-checked against direct calls to `dataset.walk_forward_split` across 55 window/horizon combinations.
    - fact: '`MinimumRawBars` only guarantees that the LAST outer fold is not empty. It is NOT what a training run needs (see `MinimumRawBarsForTraining`).'
    - fact: Never invokes Python.
  - subject: int MinimumRawBarsForTraining(int windowSize, int horizon, int splitCount = DefaultSplitCount, int? gap = null, int maxLag = 0, bool calibrationSegment = false)
    clauses:
    - fact: 'The raw bar count one symbol needs for a whole run as `run_training.py` validates it before any trainer starts: EVERY outer fold `0 .. splitCount - 1` exists with a purged train side, and each outer train side is carved again into fit and inner validation parts by the same split rule (`dataset.independent_fold_data(inner=True)`); the release fold carves one more segment when `calibrationSegment` is set (calibration, or the stacking meta segment).'
    - fact: 'The result is the smallest count that succeeds together with every larger count (feasibility is saw-tooth near the boundary). It is a lower bound for ONE symbol with an unbroken history: several symbols are purged against the earliest start of any of them, and a True High/Low channel reads one more bar.'
    - fact: 'Example: window 75, horizon 5, 5 splits needs 2929 bars; the monthly AAPL history (551 bars) and the weekly one (2392) stop with "no usable inner validation fold" although `MinimumRawBars(75, 5)` = 534.'
    - fact: 'Throws `ArgumentOutOfRangeException` for non-positive `windowSize` / `horizon`, `splitCount` outside 1..`TrainingResourceOverrides.MaximumEvaluationFolds`, negative `gap` or `maxLag`; `OverflowException` when the requirement exceeds `int.MaxValue` (checked through `MinimumRawBars` before the search).'
    - fact: 'Verified against the real Python function by `Tests/TrainingRequirementParity.json` (written by `Tests/StockAnalyzer.Core.Tests/Assets/generate_training_requirement_parity.py`: boundary from an index simulation, confirmed by calling `dataset.independent_fold_data` over a band around it and a coarse sample above).'
    - fact: Consumed by the Avalonia wizard to show the required bar count next to Window Size/Horizon (reflecting Splits, Gap, the largest lag and a calibration / stacking meta segment) before the user clicks Start; never invokes Python.
    - fact: 'The Python messages `selected symbol ... has no usable original fold` / `... inner validation fold` now state the number of windows, the splits and the purge gap and name the remedies.'
```

### Finalized Training Source Manifest

```yaml
id: api_specification_m04_finalized_training_source
kind: api
scope: 10. AI & Infrastructure Services / Finalized training source
definition:
  items:
  - subject: Manifest version 1
    value: 'JSON fields: schema_version=1, provider_id, dataset_revision, as_of_utc, timeframe (weekly/monthly), symbols. Each symbol has symbol, relative path, sha256, row_count and bar_evidence. Each evidence row has date, period_start_utc, period_end_utc, available_at_utc and is_final.'
  - subject: Validation
    clauses:
    - fact: Provider/revision/symbols/evidence are nonempty. Requested symbols must exist without duplicates. Paths resolve
        inside the manifest directory and cannot use links or traversal. After copying into a run-owned directory,
        SHA-256 must match before reading. UTC offsets are zero; each period starts before it ends, ends no later than
        availability, availability no later than as-of, and as-of no later than job start. Dates are ordered and unique,
        periods do not overlap, all bars are final, and each Parquet date matches its evidence row in order. Symbols that
        would create reserved Windows device filenames are rejected before snapshot directories are created.
    - fact: Required Parquet columns are date DATE; open/high/low/close FLOAT, DOUBLE or DECIMAL finite and decimal-convertible;
        volume nonnegative BIGINT. Extra columns are ignored. C# indicators use decimal prices and Int64 volume; the
        Python projection uses Float64 prices and Int64 volume from those same checked values.
    - fact: Finality is the provider's declaration. The application checks internal consistency and source hashes but
        does not independently establish a market finality calendar or recreate earlier dataset revisions.
  - subject: Prepared-source acceptance evidence (I01)
    value: Tests/StockAnalyzer.Core.Tests/Services/PreparedSourcePipelineParityTests.cs and its Python asset run schema-1 Weekly/Monthly DECIMAL Parquet through the real snapshot provider, copied-file hash check, registry-backed indicator export, prepared-input resolver, OOS staging, composed pre-fit dataset/split, and C# BuildComposedTensor on the same candles. They compare Float64 projection and float32 W/C/channel order within the existing parity tolerance, nondefault SMA/EMA parameters, None/min-max/z-score including flat windows, classification/regression labels, Neutral equality, actual retained-anchor default-gap separation, accepted smaller-gap overlap, and earlier-window invariance after a future source mutation. This certifies these fixture paths and pre-fit semantics; it does not certify prediction accuracy, independent market calendars or historical vintages, or arbitrary model-loader compatibility.
```

### Prediction Monitoring & Retraining Operations

```yaml
id: api_specification_m05a_prediction_monitoring
kind: api
scope: 10. AI & Infrastructure Services / Prediction monitoring (forecast audit, model health, decay notification, weekly retraining)
source:
- 'StockAnalyzer.Core/Models/PredictionMonitoring.cs'
- 'StockAnalyzer.Core/Services/PredictionLogService.cs'
- 'StockAnalyzer.Core/Services/PredictionMonitoringReducer.cs'
- 'StockAnalyzer.Core/Services/MonitoredPredictionFactory.cs'
- 'StockAnalyzer.Core/Services/SqlitePredictionLogService.cs'
- 'StockAnalyzer.Core/Services/SqliteMonitoringStore.cs'
- 'StockAnalyzer.Core/Services/PredictionMonitoringBackendFactory.cs'
- 'StockAnalyzer.Core/Services/PredictionMonitoringMigrator.cs'
- 'StockAnalyzer.Core/Services/MonitoringNotificationOutbox.cs'
- 'StockAnalyzer.Core/Services/RetrainingScheduler.cs'
- 'StockAnalyzer.Core/Services/SchedulerFileLease.cs'
- 'StockAnalyzer.Core/Models/Training/RetrainingSchedule.cs'
- 'StockAnalyzer.Core/Models/Settings/PredictionMonitoringSettings.cs'
definition:
  items:
  - subject: Contracts
    clauses:
    - fact: '`IPredictionLogService`: `RecordAsync(PredictionResult, string symbol, TimeframeType, IReadOnlyList<CandleData> inputs, ct)` returns the forecast id or null (not monitorable); `RefreshAsync(string symbol, TimeframeType, MonitoringObservation, ct)`; `MarkUnavailableAsync(string predictionId, string terminalError, ct)`; `GetSnapshotsAsync(string modelId, ct)` (cached read of the stored health); `ReadAuditAsync(string predictionId, ct)`; events `Changed` and `Decayed(ModelDecayAlert)`. Events are raised only after the write is durable.'
    - fact: '`ICurrentPredictionHealthService.EvaluateCurrentAsync(string? modelId = null, ct)` evaluates every model group at ONE UTC instant captured after the monitor gate is held, persists the result and returns the groups of modelId (all when null). A non-SHA256 modelId throws ArgumentException before any I/O. `Changed` is raised only when something other than the evaluation instant differs.'
    - fact: 'Records: `MonitoredPrediction`, `PredictionOutcomeRevision(Revision, SourceRevision, State, ObservedUtc, LabelEndUtc?, ActualLabel?, Error?, DatasetRevision?, PendingReason?)`, `PredictionAuditRecord(SchemaVersion, Prediction, Outcomes)`, `ModelMonitoringSnapshot(ModelId, TargetContractHash, MaturedCount, CorrectCount, Accuracy?, State, EvaluatedUtc, LastAlertId?)`, `ModelDecayAlert(AlertId, Snapshot)`, `MonitoringObservation(SourceRevision, ObservedUtc, Candles, FinalBars)`. Enums `PredictionOutcomeState` {Pending, Matured, Unavailable} and `ModelHealthState` {InsufficientData, Healthy, Decayed}; numeric values are persisted and never renumbered.'
    - fact: '`MarkUnavailableAsync` has no caller in the application today; Unavailable is reached only by an explicit terminal source error and is final.'
  - subject: Forecast recording
    clauses:
    - fact: 'Only a non-fallback classification result with the ClassProbabilities output contract of the requested timeframe and either a model generation id or an ensemble (`PredictionResult.Ensemble`, no generation id; see the ensemble forecast fact below) is monitored; regression, fallback and other results return null, and so does a result whose label is "Unknown" (`PredictionResult.UnknownLabel`: the confidence stayed below `PredictionConfidenceThreshold`, no class decision exists, nothing to vote on; it is not an error and writes no warning). Any other label than Up, Down or Neutral is still an InvalidDataException. The anchor is the last input bar (UTC) and must not lie in the future. Inputs must have positive closes and strictly increasing, non-Local timestamps.'
    - fact: 'PredictionId = SHA256 of model id, symbol, timeframe, anchor, feature-contract hash and target-contract hash (invariant culture). A replay of the same identity validates and leaves the original forecast untouched: one vote per identity, even when the source is later corrected. The target-contract hash binds output semantic, target formula, timeframe, horizon and the model neutral_threshold.'
    - fact: 'Both backends build the forecast through `MonitoredPredictionFactory.CreateAsync`: a result with `PredictionResult.Ensemble` goes to `CreateEnsembleAsync`, every other result to `PredictionMonitoringReducer.PrepareAsync` (unchanged). The identity formulas live once in `PredictionMonitoringReducer` (`TargetContractHash(output, threshold)` = SHA256 of `Semantic|TargetFormula|Timeframe|HorizonBars|threshold`; `ForecastId(modelId, symbol, timeframe, anchor, feature, target)` = SHA256 of `modelId|symbol|timeframe|anchor:O|feature|target`; `TryReadNeutralThreshold(metadata)` = invariant `decimal`, present and not negative), pinned by `PredictionMonitoringFormulaTests`.'
    - fact: 'Ensemble forecast: the group id is `MonitoringId()` (extension method of `EnsembleSpec`, class `EnsembleMonitoringIdentity`) = lower-case hexadecimal SHA256 of `EnsembleMonitoringIdentity.MonitoringIdDomain` ("ensemble-monitoring:v1"), a line feed and `Fingerprint()` (64 hex characters, as the stores require of a model id; domain-separated from every model file hash, so it does not carry the "ensemble:" prefix guarantee of `Fingerprint()`). It follows every change of member, weight or order: a changed ensemble is a new group that starts at N = 0 (InsufficientData); the old group stays and its votes expire by the 30-day window. ModelId = `MonitoringId()`; ModelHash = SHA256 of the member manifest ModelHash values joined by a line feed in `Ensemble.Members` order; FeatureContractHash = SHA256 of the member `FixedScaler.ComputeContractHash` values joined the same way; TargetContractHash = `TargetContractHash(mergedContract, threshold)` with `mergedContract` = `EnsemblePredictionService.MergeOutputContract` of the members'' ONNX output contracts and `threshold` = the common member neutral_threshold (decimal); PredictionId = `ForecastId(MonitoringId(), ...)`; HorizonBars from the merged contract; PredictedLabel = the ensemble label. Member generations receive no vote from an ensemble forecast, and an ensemble forecast is not also recorded for a member.'
    - fact: 'Ensemble preparation returns null (nothing written) for: a fallback, a regression result, a result without `Ensemble` or with a generation id, no inputs, a missing or non-ClassProbabilities contract, a contract timeframe different from the requested one, and the label "Unknown" (confidence below the threshold: no class decision; the single-model path returns null for it as well). It throws, writing nothing, for non-chronological inputs or an anchor after the clock (InvalidDataException), a blank symbol (ArgumentException), an invalid `EnsembleSpec` (InvalidOperationException), a canceled token (OperationCanceledException), a member generation or manifest that is unavailable, a negative or unreadable member threshold, members whose merged contract differs from `result.OutputContract` or whose thresholds differ, and a label other than Up, Down or Neutral (InvalidDataException). Cost: up to `EnsembleSpec.MaximumMembers` (8) ONNX sessions are opened one after another per call to read the metadata.'
    - fact: 'The first outcome revision (0) is Pending. Revisions are append-only; the latest revision is the current state.'
  - subject: Maturity and label
    clauses:
    - fact: 'A refresh appends a Matured revision only when the anchor row exists, anchor+HorizonBars lies inside the observation, EVERY bar anchor..anchor+HorizonBars is final, the target bar is not later than ObservedUtc and the observation is not older than the latest revision; identical already-matured content appends nothing. Unknown finality never revokes and an absent observation changes nothing.'
    - fact: 'ActualLabel = (target close - anchor close) / anchor close in decimal: above +NeutralThreshold is Up, below -NeutralThreshold is Down, otherwise Neutral (boundaries are Neutral). Nonpositive closes or a negative threshold are rejected.'
    - fact: 'Legacy observation: `IDataService.LoadMonitoringObservationAsync(symbol, TimeFrame, ct)` (D1/W1/MN1 only) reads the optional BOOLEAN column `is_final`; absent, null or false is Unknown. `ParquetDataService.FinalityColumn` owns the name. The chart accepts the observation only when `MonitoringAlignment.Matches(chartBars, observation.Candles)` holds; otherwise every bar is treated as not final.'
  - subject: Votes and health
    clauses:
    - fact: 'A forecast votes when its LATEST revision is Matured and now - 30 calendar days < LabelEnd <= now (the window slides with time even without new data). Correct means PredictedLabel equals ActualLabel. Constants: PredictionMonitoringPolicy.LookbackCalendarDays = 30, MinimumMaturedCount = 30, DecayThreshold = 0.50, SchedulePeriodDays = 7, SchemaVersion = 1.'
    - fact: 'Accuracy = K/N as decimal division (null when N = 0). State: N < 30 InsufficientData; otherwise accuracy < 0.50 Decayed; accuracy >= 0.50 Healthy (equality is Healthy). Counts must satisfy 0 <= K <= N; a stored state that disagrees with f(N, K) is never a usable predecessor.'
    - fact: 'The only alerting edge is Healthy to Decayed. Alert id = SHA256 of a versioned, length-prefixed encoding of (ModelId, TargetContractHash, HealthRevision, the transition name). The health revision moves only when counts, accuracy, state or the represented votes move, never for the evaluation instant alone. InsufficientData never alerts and Decayed to Decayed never alerts again.'
    - fact: 'The same pure functions (`PredictionMonitoringReducer`, `PredictionMonitoringPolicy`) back both storage backends, so label, window and health rules exist once.'
  - subject: Backend selection
    clauses:
    - fact: '`PredictionMonitoringBackendFactory` selects the backend once at startup and caches the result, including a failure (every consumer sees the same outcome); `Log`, `Health` and `Outbox` are one facade per backend. A completed monitoring.db import marker selects SQLite whatever `Backend` says (a warning is logged when Backend is Json); there is no automatic fallback to JSON. Without a marker, Backend=Sqlite runs the quiescent JSON import first and a failed import throws; Backend=Json (the default) keeps the per-forecast JSON files and health.json. `InitializeAsync(CancellationToken ct = default)` starts that selection (including a due import) on a pool thread and returns a task that completes when it is finished or faults with the cached failure; the token stops only the wait, never a started import. The application awaits it before it resolves any monitoring consumer so that the window is shown while a long import runs; the properties still work without it by blocking on the same resolution.'
    - fact: 'Runtime location: `Data\PredictionMonitoring\` (`PredictionMonitoringSettings.DataFolderName`): `predictions\<id>.json` and `health.json` (JSON backend), `monitoring.db` (SQLite), `attested\` (attestation working copies).'
  - subject: SQLite store (monitoring.db)
    clauses:
    - fact: 'One non-pooled connection per operation; every connection verifies journal_mode=WAL (a filesystem that cannot provide it raises PredictionMonitoringStorageException), synchronous=FULL, foreign_keys=ON and applies the busy timeout. Writers use BEGIN IMMEDIATE, so lock contention surfaces as `PredictionMonitoringBusyException` and nothing is committed. Decimals are invariant TEXT, instants are UTC ticks, user_version = 1; a newer format fails instead of opening.'
    - fact: 'Tables: StoreMetadata (keys Version, ImportComplete, ImportManifestDigest), Predictions, Outcomes (PRIMARY KEY PredictionId, Revision), Health, Alerts, Outbox; attestation tables are listed in the next section. Every public operation is ONE writer transaction: new outcome revisions, health rows, the transition event and its outbox row commit or roll back together; Changed and Decayed fire only after a successful commit.'
    - fact: 'Import (`PredictionMonitoringMigrator`) is quiescent and verified: the JSON files are read, validated and recomputed (health must equal the recomputation), written in one transaction with a manifest digest and then marked complete; the JSON files are never modified.'
  - subject: Notification outbox
    clauses:
    - fact: '`IMonitoringNotificationOutbox` { bool IsActive; TimeSpan PollInterval; Task<int> DispatchPendingAsync(Func<ModelDecayAlert, CancellationToken, Task> sink, ct) }. Delivery is AT LEAST ONCE: events are passed in order of committed group revision then alert id; only after the sink returns is the event acknowledged in its own transaction; a failing sink records the attempt count and last error and the event stays pending; cancellation leaves events pending. The call returns the number acknowledged and 0 when another dispatcher holds the store dispatch lease. A crash between presentation and acknowledgement may present the same alert id again after restart.'
    - fact: 'The JSON backend uses `NoMonitoringNotificationOutbox` (IsActive false): the in-process `Decayed` event remains the toast source.'
  - subject: Weekly retraining scheduler
    clauses:
    - fact: '`IRetrainingScheduler` { event Changed; RetrainingSchedule? Current; InitializeAsync(); SaveConfigurationAsync(TrainingJobConfig); SetEnabledAsync(bool); ProcessDueAsync(ct); RunAsync(ct); RunWithRecoveryAsync(ct); CancelCurrent() }. Occurrences are weekly UTC instants (`RetrainingScheduler.LatestOccurrence`: the Sunday 00:00 UTC on or before now). Each occurrence is claimed durably once, runs ONE candidate training, has no retries and never activates a model.'
    - fact: '`RunAsync` fails fast on an invalid startup state. `RunWithRecoveryAsync` (used by the application lifetime) reports a failed state load or save and retries after one poll interval; a retry only loads state and never re-executes a consumed occurrence. A corrupt schedule file is kept and never rewritten as a Disabled schedule.'
    - fact: 'Files under `Data\TrainingArtifacts\retraining\`: `schedule.json`, `schedule.lock` (root mutation lease) and `occurrences\<jobId>\<yyyyMMdd>.claim|.json|.owner`. `SchedulerFileLease` leases are exclusive (FileShare.None) handles: ownership is the live handle, never file existence, a timestamp or a process id; acquisition is one immediate attempt and never blocks. A busy root lease raises `RetrainingScheduleBusyException` (nothing changed); a terminal result that must be persisted retries the root lease after LeaseRetryInterval. After a run, or when a consumed occurrence is reconciled, unheld `.owner` files whose `.claim` exists are removed (a held file or one without a claim stays; claims and journals are permanent). Mixed-version safety with lease-unaware writers is not provided.'
  - subject: Settings (section PredictionMonitoring)
    clauses:
    - fact: 'Key and default: Backend Json, {Json, Sqlite}; BusyTimeoutSeconds 5; OutboxPollIntervalSeconds 60; SchedulerPollIntervalSeconds 60; LeaseRetryIntervalMilliseconds 250; HealthEvaluationIntervalSeconds 60; AttestedManifestMaxBytes 67108864; AttestedWorkingCopyRetentionMinutes 60; AttestedSources [] (see the attested evidence section). `PredictionMonitoringSettings` holds these operational values only: it has no bounds and no validation.'
    - fact: 'The accepted bands are the system contract `PredictionMonitoringLimits` (code, never configuration; a configuration file cannot widen them), compared with the values by `PredictionMonitoringSettingsValidator` at startup in three tiers. Hard band (outside it the runtime cannot execute the value): the startup stops with an ArgumentOutOfRangeException naming the key, with no fallback. Standard band: the value runs without a message. Between the two the application runs and logs one warning per key. Hard / standard bands: SchedulerPollIntervalSeconds, HealthEvaluationIntervalSeconds and OutboxPollIntervalSeconds 1..4294967 s (the longest timer delay) / 10..3600; LeaseRetryIntervalMilliseconds 1..60000 (shutdown waits for an in-flight retry) / 10..10000; BusyTimeoutSeconds 1..2147483 (an Int32 millisecond count) / 1..60; AttestedWorkingCopyRetentionMinutes 1..525600 (one year) / 1..1440; AttestedManifestMaxBytes 1..2147483591 (the longest array) / 1..268435456. Structural rules (a defined Backend; every attested source has a symbol, provider, instrument and a daily, weekly or monthly timeframe; one source per symbol and timeframe) are always fatal. `Validate` runs in `PredictionMonitoringBackendFactory` (which logs the warnings) and in `SqliteMonitoringStore`; the scheduler and the operations lifetime, which can be built without the factory, call `ValidateIntervals` (hard limits of the three cadences only).'
  - subject: Application lifetime
    clauses:
    - fact: 'Background work is owned by `IMonitoringWorkOwner` (Avalonia layer, singleton): `Run(Func<CancellationToken, Task> work, CancellationToken)` tracks a task until it completes; once stopping, or when the token is already canceled, it returns a canceled task and schedules nothing; `StopAsync()` rejects new work, cancels the registered work and completes when every registered task has finished (a task stays registered until the task returned to its caller has itself completed, so every task returned by `Run` is complete once `StopAsync` completes), with no timeout (a worker that never ends keeps shutdown pending because releasing its resources early would be unsafe); every call returns the same task.'
    - fact: '`PredictionOperationsLifetime` starts, through the owner, the scheduler runner (`RunWithRecoveryAsync`), the current-health loop (evaluate at once, then every HealthEvaluationInterval; never overlaps itself; a failed evaluation is logged and never reported as healthy; only when `ICurrentPredictionHealthService` exists) and the outbox delivery loop (a pass at once after a commit, then every PollInterval; only when the outbox IsActive). Start after StopAsync is a no-op. Presentation waits on the UI dispatcher are bounded by the shutdown token.'
    - fact: 'The chart records an accepted prediction and refreshes observations through the same owner when one is provided; without one (design time, plain tests) the work runs as before.'
related_ids: [api_specification_m05_attested_monitoring_evidence]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/PredictionLogServiceTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/PredictionMonitoringFormulaTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/EnsembleMonitoringRecordTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/ChartPredictionMonitoringTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/SqliteMonitoringServiceTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/SqliteMonitoringOutboxTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/PredictionMonitoringMigrationTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/RetrainingSchedulerTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/RetrainingSchedulerOwnershipTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/PredictionMonitoringPresentationTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Services/MonitoringWorkOwnerTests.cs'
```

### Attested Monitoring Evidence (Manifest v2)

```yaml
id: api_specification_m05_attested_monitoring_evidence
kind: api
scope: 10. AI & Infrastructure Services / Producer-attested monitoring evidence
definition:
  items:
  - subject: Status
    value: 'Dormant by default. Active only when PredictionMonitoring:AttestedSources lists an explicit enrollment (Symbol, Timeframe, ProviderId, InstrumentId) AND the SQLite monitoring backend is selected. No producer ships with the application; the legacy observation path is unchanged for every forecast that is not bound to a producer stream.'
  - subject: Capabilities
    clauses:
    - fact: '`IAttestedMonitoringDataSource.LoadAttestedObservationAsync(string instrumentId, TimeFrame timeframe, CancellationToken ct = default)` returns `AttestedMonitoringSnapshot?` (null = no attestation for this instrument). `ParquetDataService` implements it for D1/W1/MN1; other timeframes return null. A blank id throws ArgumentException; an id that is not a plain file-name stem is rejected.'
    - fact: '`IAttestedPredictionMonitoring.RefreshAttestedAsync(AttestedMonitoringSnapshot snapshot, CancellationToken ct = default)` is provided by the SQLite backend only (`PredictionMonitoringBackendFactory.Attested` is null with the JSON backend). Null throws ArgumentNullException, a blank instrument ArgumentException, any structural fault InvalidDataException before any write. `IAttestedEvidenceDiagnostics.GetConflictedStreamsAsync` lists streams whose current sequence holds two contents.'
    - fact: '`IDataService.LoadMonitoringObservationAsync`, `MonitoringObservation` and `IPredictionLogService.RefreshAsync` keep their legacy meaning; Unknown or false finality never revokes.'
  - subject: Sidecar file
    value: '`<instrument_id>.attest.json` in the Daily/Weekly/Monthly Parquet folder resolved by MarketDataSettings/PathDiscovery. JSON fields: schema_version=2, provider_id, instrument_id, timeframe (daily/weekly/monthly), revision_epoch (integer >= 0), provider_sequence (unsigned 64-bit integer), as_of_utc, source {path, sha256, row_count}, bar_evidence [{date, period_start_utc, period_end_utc, available_at_utc, finality}], tombstones [{anchor_utc, available_at_utc, reason?}]. finality is exactly "final", "revoked" or "unknown" (case-sensitive). Bar evidence covers every Parquet row in order; a bar absent from the Parquet is declared only by a tombstone. Manifest v1 (training source) is a different, unchanged contract.'
  - subject: Validation
    clauses:
    - fact: Every instant spells its UTC offset (Z or +00:00). start < end <= available <= as_of <= the application clock; equality of end, available and as_of is accepted. Evidence is aligned with the bars and chronologically non-overlapping. Tombstones are strictly ordered, never repeat an evidence anchor and are available by as_of. The instrument id and source.path are plain file names that are Unicode NFC and whose stem (text before the first dot) is not a Windows device name (CON, PRN, AUX, NUL, COM1-9, LPT1-9) on any OS. Every instant is exactly ISO 8601 `yyyy-MM-ddTHH:mm:ss` with an optional fraction of one to seven digits and then Z or +00:00 (no other culture-dependent spelling). A JSON key repeated within one object is rejected even with an equal value. Every bar must satisfy `CandleData.IsValid` (High >= Low, Open and Close within them, Volume >= 0) and have a positive Close. Unequal lengths, default arrays, an unknown finality string or any other violation fail before a write.
    - fact: 'source.path (and the instrument id) is a plain file name in the manifest folder: no path separator or other Windows-reserved character (checked on every operating system, not only on Windows), no control character, no trailing space or period, Unicode NFC, and a stem that is not a Windows device name (CON, PRN, AUX, NUL, COM1 to COM9 and LPT1 to LPT9 including their superscript-digit forms, also followed by an extension); no link. The manifest and the Parquet are opened with read sharing that never blocks the producer (a producer may replace either file atomically while it is being read); the Parquet is copied once into a private working copy under `Data\PredictionMonitoring\attested`, the SHA-256 is taken from that copy and compared with source.sha256, and only the copy is read, so the verified bytes are the bytes read; a mismatch is a source-integrity fault with one attempt and no retry. The copy is deleted after the read; a copy a crash left behind is removed at the first load of a service instance once it is older than PredictionMonitoring:AttestedWorkingCopyRetentionMinutes (by last write; best effort). The manifest size is bounded by PredictionMonitoring:AttestedManifestMaxBytes.'
  - subject: Authority and ordering
    clauses:
    - fact: 'The authority key is (ProviderId, InstrumentId, Timeframe, RevisionEpoch). A stream (provider, instrument, timeframe) has one head ordered by (epoch, sequence). Within an epoch the sequence must increase; a higher epoch is the only allowed sequence reset; a lower epoch or lower sequence is ignored and recorded as an ordering diagnostic. The same sequence with the same content is a no-op; with different content it is a conflict: every current vote of the stream is withdrawn (Pending, reason EvidenceConflict), no content is chosen, and only a higher sequence resolves it.'
    - fact: 'A higher delivery decides each enrolled forecast: all bars anchor..anchor+h Final and available by as_of matures it (Pending/conflict to Matured; Matured to Matured when the applicable content changed, label recomputed with the unchanged label function); an explicit revocation or tombstone inside the used window turns Matured into Pending (reason ProviderFinalityRevoked) with all history kept; Unknown, absent, short or empty evidence changes nothing; the audit row of the delivery records the reason (`HeadEpoch=n`, `HeadSequence=n`, `SameSequenceDifferentContent`, or `EvidenceGap:UnknownBars=n`) and the same fact is logged. Every higher delivery advances the head even when no outcome changes. Unavailable is terminal and never revived.'
    - fact: A forecast is bound to its stream at the first applied delivery after enrollment (earlier history untouched). Bound forecasts are excluded from the legacy refresh. A forecast bound to another authority is never merged.
  - subject: Storage
    value: 'Companion tables AttestedStreams, AttestedEvidence and AttestedBindings in monitoring.db, created on first use inside the writer transaction. Stream head, audit row, bindings, outcome revisions, health and outbox rows commit or roll back together. The outcome revision carries an optional PendingReason (ProviderFinalityRevoked, EvidenceConflict); core outcome state numbers are unchanged. A stored timeframe number that is not a defined TimeframeType is a corrupt row (InvalidDataException) wherever it is read.'
  - subject: Authenticity limit (mandatory statement)
    clauses:
    - fact: The application verifies integrity and logical consistency only (SHA-256 of the source bytes, ordering, epoch/sequence, UTC chronology). It does NOT verify who produced the file; there is no signature or trusted-source policy. Finality is the producer's declaration, and the application does not establish a market calendar or recreate earlier dataset revisions.
```

### ITrainingOrchestrator / IExperimentLogService / IModelDeploymentService

```yaml
id: api_specification_0089
kind: api
scope: 10. AI & Infrastructure Services / ITrainingOrchestrator / IExperimentLogService / IModelDeploymentService
definition:
  items:
  - clauses:
    - fact: '`ITrainingOrchestrator` (`StockAnalyzer.Core.Services`, implementation `TrainingOrchestrator`): `Task<TrainingRunResult>
        StartTrainingAsync(TrainingJobConfig config, IProgress<TrainingProgress>? progress = null, CancellationToken ct =
        default)`.'
    - conditional_rule: For Daily `ComposedFeatures` jobs with an Indicator-kind channel, calls the constructor-injected
        `IndicatorChannelExporter.ExportAsync` and stores the result into `config.IndicatorChannelExportPaths` before Python starts, and deletes exactly those exported files in its final block once the run is over (best effort; the finalized-source exports live in the run-owned directory instead).
    - conditional_rule: For Weekly/Monthly composed Indicator jobs, use `ITrainingSourceSnapshotProvider.PrepareAsync` and
        `IndicatorChannelExporter.ExportPreparedAsync` instead of the daily exporter. Finish validation, copying, calculation
        and export for every requested symbol before starting Python. Report Validating, Snapshotting, Computing, Exporting,
        Ready, Training and a terminal Completed/Failed/Cancelled stage. Cancellation suppresses later ordinary stages and
        progress. An already-started child is terminated and awaited before its run-owned files are removed. Delete only
        this run's prepared directory; a cleanup error is logged without replacing the run error. Python uses
        `prepared_input_dir` only when specified and otherwise
        retains the original timeframe resolver and date/OOS/evaluation processing.
    - fact: Serializes `config` via `TrainingConfigJson`/`Utf8NoBom` to a temp file, runs `run_training.py --config <temp>`,
        parses the stdout protocol into `progress`.
    - fact: Resolves and validates one resource snapshot before the first await; starts the whole-run deadline before source preparation, then passes the remaining budget and all effective limits to the child. Timeout terminates and awaits the child, cleans run-owned preparation, and throws `TimeoutException`.
    - fact: Python trains and independently scores each outer fold with its own model, selects the final scored fold as release candidate, and publishes the ONNX, metrics, and required scaler sidecar together only after score evidence and artifact consistency pass.
    - fact: 'With `EnsembleMethod` Bagging or Stacking, Python runs the single-model pipeline once per member (each member is an ordinarily published, independently scored model) and then writes one `.ensemble.json` manifest (api_specification_t13_ensemble_training). The orchestrator stores the `ARTIFACT:ensemble` path in `TrainingRunResult.EnsembleManifestPath`; the one-model-per-run result contract is otherwise unchanged.'
    - fact: 'A run that does not succeed (trainer failure, cancellation or deadline) leaves none of its ensemble files. The host, not Python, deletes the announced members and their sidecars, the ensemble manifest and the member checkpoint directories, so the rollback also works when the trainer was killed. The announced paths come from the trainer text protocol, so a delete is confined to what the run owns (`TrainingEnsembleArtifactLayout`): a member is a fully qualified `<stem>_m<digits>.onnx`; the artifact directory is that of the first such member; the manifest (`.ensemble.json`) and every further member must be files of that directory; the checkpoint root must be its `checkpoints` subdirectory (`TrainingCheckpointContract.DirectoryName`), and only directories named exactly `<run id>-m<digits>` in it are removed (never another run, never a reparse point). `<onnx>.*` sidecars are removed per accepted member. Everything else that was announced is skipped and logged as a warning, and nothing is removed when no announced member is a valid member file. A deletion that fails is logged and never replaces the run outcome; a successful run keeps everything.'
    - fact: 'Checkpoint initialization: for `Resume` the run identity is read from the manifest (`TrainingCheckpointContract.ReadResumeRunId`: schema_version 1, kind `training_run`, a run_id of letters, digits, underscore and hyphen) instead of being generated; for `FineTune` the orchestrator acquires a lease on the parent generation (`ParentModelId`) and sets `ParentModelHash` from its verified manifest before serialization, and an unavailable parent fails the run (api_specification_t08_training_checkpoint).'
    - fact: Returns a `TrainingRunResult` (success or trainer failure alike) for any ordinary completion;
    - fact: cancelling `ct` kills the trainer process tree and the awaited task ends with `OperationCanceledException` instead.
  - clauses:
    - fact: '`IExperimentLogService` (`StockAnalyzer.Core.Services`, implementation `ExperimentLogService`): `Task RecordAsync(TrainingJobConfig
        config, TrainingRunResult result, CancellationToken ct = default)` and `Task AppendAsync(TrainingJobConfig config, TrainingRunResult result, CancellationToken ct = default)`.'
    - fact: Writes `config.json`/`metrics.json` under `<DataRoot>/Experiments/<result.RunId>/` via `AtomicJsonFile.SaveAsync`
        (atomic, BOM-free), protected by a thread-safe `SemaphoreSlim` write gate with exponential backoff retry to guarantee serialized concurrent logging.
  - clauses:
    - fact: '`IModelDeploymentService` (`StockAnalyzer.Core.Services`, implementation `ModelDeploymentService`): `Task<string>
        DeployAsync(string onnxSourcePath, string? metricsSourcePath = null, CancellationToken ct = default)`.'
    - fact: '`DeployAsync` retains the legacy atomic copy into `<DataRoot>/Models/` with the source filename, writes co-located
        `<model>.onnx.sha256` atomically (64-character lowercase hex UTF-8 without BOM; removes stale sidecar if writing
        it fails), and returns that ONNX path.'
    - fact: '`PromoteTempRunToTrainingArtifactsAsync(TrainingRunResult tempResult, string? targetArtifactsDirectory = null, CancellationToken cancellationToken = default)` atomically promotes an ephemeral/temporary training run''s artifacts to `<DataRoot>/TrainingArtifacts/TW/<RunId>/` (when target is null/empty) or specified target directory. Promotes files via a 2-phase copy (`.tmp_<guid>` and `.bak_<guid>`) with rollback restoration on failure, strictly preserving the ONNX filename and scaler/calibration reference contract (`NAME-04`), strictly filtering `.ensemble.json` / `.checkpoints.json` / member sidecars, and returning the updated `TrainingRunResult`.'
    - fact: '`RegisterGenerationAsync` registers ONNX and mandatory independent evaluation metrics as one verified, content-addressed generation, including a required scaler sidecar when demanded by the model contract. It attempts automatic activation and returns the manifest; a non-improving candidate remains registered, and so does a candidate that `ModelAutoActivationGate` stops (below).'
    - fact: '`ModelDeploymentService(ILogger? logger = null, IModelGenerationRegistry? registry = null, IStockAnalyzerSettings? settings = null)`; `settings` gives `PredictionConfidenceThreshold` for the gate (without it only the log-loss condition applies).'
    - fact: '`ModelAutoActivationGate.Evaluate(metricsPath | ModelEvaluationSummary, classOrder, float? confidenceThreshold)` -> `ModelAutoActivationDecision(ReachIsZero, NotBetterThanUniform, Stopped = either)`. `RegisterGenerationAsync` asks it AFTER registering and BEFORE `ActivateAsync` (the registry and its score rule are unchanged); Stopped = the generation stays registered, the active generation is untouched and never deactivated. ReachIsZero = the UPPER bound of the held-out confidence reach at the threshold is exactly 0. NotBetterThanUniform = held-out `fold_multi_logloss` >= ln K. Unknown (no file or key, damaged value, regression, no threshold) never stops. Only the automatic activation is gated: `ActivateAsync(manual: true)` and rollback are never refused for these reasons (owner decision D4, 2026-10-17).'
    - fact: '`ModelEvaluationSummary.Read(metricsPath | manifest + registry lease)` reads `.onnx.metrics.json` once into `LogLoss` (finite `fold_multi_logloss`) and `Reach` (`ConfidenceHistogram(Bins, Total, Counts)` from `confidence_reach`: `bins` 1..1000, `n` > 0, `max_probability_histogram` of length `bins`, non-negative integers summing to `n`); each part is null when absent or damaged and independent of the other; `Unknown` when the file is missing, unreadable or not an object. `ConfidenceHistogram.ShareAtOrAbove(threshold)` = windows in the bins from ceil(threshold x bins) (a LOWER bound), `ShareUpperBound(threshold)` = windows in the bins from floor(threshold x bins), at most the last bin (an UPPER bound; equal for a multiple of 1/bins); null for a threshold outside (0, 1]. `ModelQualityCheck.IsNotBetterThanUniform` and `ModelConfidenceReach.ShareAtOrAbove` / `ShareUpperBound` keep their path / manifest overloads as views of the summary. The Python writer is `metrics.confidence_histogram` (100 bins; bin b = [b/100, (b+1)/100), 1.0 in the last bin) and `run_training` (`release_report["confidence_reach"]`, `fold_multi_logloss`); `MetricsContractKeysTests` pins the key names to that source.'
    - fact: 'Evaluation Neutral band (D0): the `threshold` hyperparameter reaches the trainer unchanged; `run_training.JobConfig.neutral_threshold` (last spelling of the key wins, finite and >= 0, default `dataset.DEFAULT_THRESHOLD`, validated in `JobConfig.validate`) is the value the outer evaluation (`evaluate_folds`), `_evaluation_revision`, `model_analysis`, `calibration` and `explain` label with, so training and scoring use one definition; the default run keeps its evaluation revision.'
    - fact: 'Class weights (D1): the hyperparameter `class-weight-power` p in [0, 1] (default 1, every framework; argparse default None = 1; refused outside [0, 1] or when not finite) gives the training class weights (N / (K x N_c)) ** p (`dataset.class_weight_vector`, the one owner; a class that does not occur counts as 1). p = 1 is the former inverse-frequency weighting and bit-identical to it (PyTorch loss weights incl. the early-stopping validation loss, TensorFlow `class_weight`, LightGBM `"balanced"`), p = 0 is unweighted. `checkpoints.OPTIONAL_RECIPE_KEYS` keeps an unset key out of the checkpoint training config. Not written into the ONNX metadata; regression ignores it.'
    - fact: '`RegisterEnsembleAsync(string ensembleManifestPath, CancellationToken ct = default)` returns `EnsembleRegistration(TrainingEnsembleMethod Method, EnsembleSpec Spec, IReadOnlyList<ModelGenerationManifest> Generations)`. It loads the manifest through the fail-closed `TrainingEnsembleManifest.Load`, first verifies every member (`IModelGenerationRegistry.VerifyCandidateAsync`: the registration checks without publishing), so one invalid member leaves nothing registered, then registers every member as its own generation WITHOUT activating any, builds the `EnsembleSpec` from the manifest weights and validates it with `EnsembleSettingsManager.ValidateGenerations`, so a registration that cannot be used as an ensemble fails here and not at prediction time. It never changes the active generation or the saved ensemble; the caller saves the returned spec (`IEnsembleSettingsManager.SaveAsync`) to make it active. The interface default implementation throws `NotSupportedException`.'
```

### Model generations and ensemble prediction

```yaml
id: api_specification_0199
kind: api
scope: 10. AI & Infrastructure Services / Model generations and ensemble prediction
definition:
  items:
  - subject: IModelGenerationRegistry
    clauses:
    - fact: '`RegisterAsync` admits only independently evaluated ONNX bundles with valid metrics, executable float32 tensor and metadata contracts, and required scaler sidecars; manifest schema 2 binds content hashes and the execution contract to a stable model ID. Target contract must be `regression` or `classification` (`TargetDefinition.TryParse`); reinforcement learning models (`rl_portfolio`, `reinforcement_learning_q`) lack supervised evaluation contracts and are rejected with `InvalidDataException` (verified by `ModelGenerationRegistryTests.RegisterCandidateAsync_RejectsPortfolioRlModel`).'
    - fact: '`VerifyCandidateAsync(onnxPath, metricsPath?, ct)` runs exactly the registration checks in the staging area and publishes nothing; it returns the manifest the registration would produce. The interface default throws `NotSupportedException`, so a registry that cannot verify refuses explicitly. Registration is content-addressed and idempotent. The staging directory is removed on a best-effort basis after every outcome (a leftover `.stage_*` directory is ignored when the store is read) and the registry mutation lock is always released, so a failure while cleaning up never blocks later registrations or disposal. An explanation sidecar that is carried into an already registered generation is copied under a temporary name and moved into place, so a concurrent reader never sees a half-written file.'
    - fact: 'A scanner that briefly holds the staging directory makes the publishing move retry a bounded number of times (api_specification_t08_training_checkpoint, subject Transient file lock retry); a lock that never clears fails the registration with the lock error and leaves no generation. The deletion of the staging directory retries the same way (after a registration of a generation that already exists, and as the cleanup of a failed registration).'
    - fact: 'Identity strings and file names have one definition each in `StockAnalyzer.Core.Common`: `ContentHash.IsLowerHex64` (exactly 64 lower-case hexadecimal characters), `ContentHash.OfFile` (SHA-256 of the file bytes, lower-case hexadecimal) and `PlainFileName.IsValid` (one non-empty path segment, neither `.` nor `..`, no directory separator of either operating system, no invalid file-name character). The sidecar contracts (analysis, calibration, explanation, ensemble manifest, checkpoint, monitoring) and the registry use them. The registry manifest-id check `IsHash` keeps accepting upper-case hexadecimal on purpose, so manifests that were stored before the helper existed stay readable.'
    - fact: 'Required sidecar kinds are `metrics` (always), `scaler` (when the feature contract demands a fixed scaler), `analysis` (when the ONNX declares an analysis reference; api_specification_t09_model_analysis) and `calibration` (when the ONNX declares `com.stockanalyzer.calibration.ref`); each kind occurs at most once and a manifest holds 1..4 entries. A declared calibration reference requires `<model>.onnx.calibration.json`: a missing, unverifiable or class-order-mismatched file fails registration, and verification of a stored generation fails when the declared and registered calibration disagree. The optional `<model>.onnx.explain.json` is copied beside the generation but is neither a required sidecar nor part of the model identity (api_specification_t11_model_explanation).'
    - fact: '`ActivateAsync` changes the atomic active pointer only for a compatible generation. Automatic activation requires an improved macro-F1 for classification or lower RMSE for regression. Manual non-improving activation raises `ModelActivationConfirmationRequiredException`; `ConfirmActivationAsync` uses the candidate ID and expected active ID to reject stale confirmation. `RollbackAsync` uses the same guard.'
    - fact: '`AcquireActive` and `Acquire` return disposable leases. Prediction retains a lease and its runtime bundle through feature preparation and ONNX inference; disposal waits for in-flight use before releasing native resources.'
    - fact: '`DeactivateAsync(ct)` (interface default member: `NotSupportedException`) clears the active pointer (same mutation lock, store transaction and atomic pointer write as activation) and returns false when nothing is active. Nothing is deleted: the deactivated generation moves to the front of the bounded history (so `PreviousId` / `RollbackAsync` bring it back), leases in flight keep their files, and `AcquireActive` returns null, so prediction uses the configured legacy model (`PredictionModelPath`) exactly as before any generation existed. A pointer with no active id and a non-empty history is a valid store. Activation with nothing active compares no scores. The wizard deployment (`RegisterGenerationAsync`) and the retraining scheduler still activate a new candidate when nothing is active.'
    - fact: '`ReplaceActiveAsync(modelId, expectedActiveId, ct)` (interface default member: deactivate, then activate, and put the expected generation back when the activation fails; the activation failure is the exception thrown, and a failed put-back is kept in its `Data` under `IModelGenerationRegistry.ReplaceRestoreFailureKey`, which the settings view model logs) replaces the active generation by one the owner has confirmed to replace it, even when the two cannot be compared (another evaluation revision, horizon, class order). `ModelGenerationRegistry` overrides it with ONE pointer write under the same mutation lock and store transaction: the previous active id moves to the front of the bounded history and the candidate becomes active in the same `active.json` replacement, so no state without an active generation exists between the two; the in-memory pointer changes only after the write succeeded. It throws `ModelActivationContextChangedException` when the active id is not `expectedActiveId`, `KeyNotFoundException` / `InvalidDataException` for an unknown / corrupt candidate and `PredictionWindowMismatchException` for a window that differs from Window Size; it does NOT apply the comparison (`ModelActivationIncompatibleException`) or the score check. It returns false when the candidate is already active.'
    - fact: 'Folders named `.removed_*` that a failed delete in `RemoveAsync` left behind are deleted, best effort, when the registry is constructed (store lock held; an IO or access error leaves the folder for the next start and is recorded as store failure evidence, operation `purge_retired`). A generation folder (64 lower-case hexadecimal characters) never matches the pattern.'
    - fact: 'The check box of a Model Generations row is the one activation control (the separate Activate / Deactivate button was removed): `ToggleGenerationRowActivationCommand` selects the row and runs `ToggleGenerationActivationCommand`, which runs `DeactivateGenerationCommand` when the row is the active generation (`IsSelectedGenerationActive`) and the unchanged `ActivateGenerationCommand` otherwise. Messages: `Settings_ModelGenerations_Deactivated` (names the legacy model) and `_AlreadyInactive`.'
  - subject: Prediction window mismatch (typed failure)
    clauses:
    - fact: 'A model trained with another window than `PredictionWindowSize` fails with `PredictionWindowMismatchException` (an `InvalidOperationException`; `ModelWindow`, `ConfiguredWindow`; the message text is unchanged for the metadata check). It is thrown by `PredictionModelMetadata.Validate` (metadata `window_size`) and by `PredictionService.ValidateModelContract` (the static sequence length of the ONNX input, the check that fires first for a model exported with a fixed window).'
    - fact: 'Activation validates the candidate against the configured window (`ValidateConfiguredPredictionContract`), so a manual Activate is refused with the typed exception and the settings screen shows `Settings_ModelGenerations_Error_WindowMismatch` with both windows.'
    - fact: '`IPredictionService.LoadIssue` (default null) is that exception while the recorded load failure applies (same active generation and same configured window), else null. `PredictionService` records a permanent load failure under the configured window, so correcting Window Size retries the load without a restart or a model change; any other failure is unchanged (permanent for the generation, no `LoadIssue`). `EnsemblePredictionService` forwards it only while no ensemble is selected.'
    - fact: 'A recorded load failure applies only while the active generation, the window, the feature mode, the feature spec (composed mode) and the class labels are the same as when it was recorded (`PredictionContractFingerprint.Compute` v1: lower-case hexadecimal SHA-256 of the UTF-8 text `v1`, window, mode, spec JSON or empty, labels joined by a comma, separated by line feeds). The fingerprint is computed only while a failure is recorded. The single-model attention context cache of `AttentionService` is keyed by the generation id plus the same fingerprint, so a changed feature mode or spec never reuses a stale context; the ensemble member context key (`member:` + id) is read from the model metadata only and is unchanged.'
    - fact: 'The chart text of a prediction is made by `PredictionDisplayFormatter.Format` (Avalonia layer; display stage only, the Core result is not changed): regression = `100 * (exp(PredictedLogReturn) - 1)` percent, 2 decimals, half-even, `Chart_PredictedForwardReturn`; classification = label plus, when `ConfidenceType` is `ClassProbability` / `CalibratedProbability` and `ConfidenceValue` is finite within 0..1, the probability percent (1 decimal, half-even, `Chart_PredictedClassWithProbability`), else the label alone (`Chart_PredictedClass`). It returns null for a fallback, a missing `OutputContract`, a time frame different from the chart, a missing template (the chart passes a `LocalizationManager.TryGet` lookup, so an unknown key is missing), or a non-finite / inconsistent result. `PredictionResult.SimpleReturnPercent` is a legacy field and stays NaN. Full presentation rules: sa_ui_interaction scope 48 (Prediction text on the chart).'
    - fact: 'The chart shows `ChartViewModel.PredictionNotice` (`Prediction_Notice_WindowMismatch`, both windows, error brush, tooltip) beside the prediction text when the prediction is a fallback and `LoadIssue` is set; a fallback carries no model id, so the notice is applied before the generation check. It is cleared with the model analysis (symbol, timeframe or reload).'
  - subject: EnsembleSpec and IEnsembleSettingsManager
    clauses:
    - fact: 'An ensemble has 1..8 distinct generation IDs and finite nonnegative weights summing to 1 within 1e-4. `Equal` assigns 1/N. `AccuracyProportional` uses independent final-outer classification accuracy divided by its positive total and requires a common evaluation revision.'
    - fact: 'Save and load validate executable generation contracts before atomically persisting the immutable member snapshot. Members must agree on target definition, timeframe, horizon and class-name set; label order may differ. The accuracy-proportional preset additionally requires a common evaluation revision.'
    - fact: 'The compatibility key of a generation (`EnsembleSettingsManager.Describe`, built by the pure `BuildCompatibility`) is read from the ONNX metadata once and kept in a bounded least-recently-used cache of at most `EnsembleLimits.MaxCachedCompatibilities` (1024, a code contract in `Models/EnsembleLimits.cs`) generations; the capacity exceeds the number of listed generations so a list rebuild does not re-open ONNX files. A generation whose metadata lacks `neutral_threshold` (`PredictionModelMetadata.NeutralThresholdKey`) or `price_adjustment` (`PriceAdjustmentKey`), or has them blank, is not an ensemble candidate: `ValidateGenerations` rejects it as `IncompatibleContract` and the model list shows it under `Cannot be in an ensemble`. The Python trainers always write both keys (`onnx_meta.CONTRACT_KEYS`).'
  - subject: EnsemblePredictionService
    clauses:
    - fact: 'Uses the ordinary single-model predictor when no ensemble is selected. Otherwise it holds member generation leases, preprocesses the same chronological candle snapshot under each member contract, checks actual ONNX output shape before canonical label reordering, combines class probabilities by member weight, then applies the configured confidence threshold. A failed member or contract returns an empty prediction.'
    - fact: 'The result of an active ensemble carries `OutputContract` = `MergeOutputContract(member contracts)` (each read by `PredictionModelMetadata.ReadOutputContract`; semantic must be `ClassProbabilities`; unit, horizon, time frame and target formula must be equal, else `InvalidDataException` and the usual fallback), with `ConfidenceType` `ClassProbability` (also on the result) and `ConfidenceValue` = the mixed top probability. `Combine` without a contract argument returns the result without these fields. `ModelId` stays null (the result carries no single generation id); prediction monitoring records it under the ensemble group `MonitoringId()` of the ensemble instead (api_specification_m05a_prediction_monitoring, "Ensemble forecast"). The chart accepts an ensemble result only while `IEnsembleSettingsManager.Current.Fingerprint()` equals that of `PredictionResult.Ensemble`.'
    - fact: 'A member that declares calibration is calibrated in its own class order, right after its output has been read and before the canonical label reordering and the linear mixture; the mixture is then renormalised by its total. A calibration whose class order disagrees with its generation fails that member. The single-model predictor applies the same calibration after the softmax output is validated and before confidence and entropy are derived (api_specification_t12_model_calibration).'
```

### Native Training Checkpoints and Initialization (Fresh, FineTune, Resume)

```yaml
id: api_specification_t08_training_checkpoint
kind: api
scope: 10. AI & Infrastructure Services / Native training checkpoints and initialization
source:
- 'StockAnalyzer.Core/Models/Training/TrainingJobConfig.cs'
- 'StockAnalyzer.Core/Models/Training/TrainingCheckpointContract.cs'
- 'StockAnalyzer.Core/Models/Training/TrainingLineage.cs'
- 'StockAnalyzer.Core/Services/TrainingOrchestrator.cs'
- 'StockAnalyzer.Core/Services/ModelGenerationRegistry.cs'
- 'StockAnalyzer.Core/Models/Settings/FileReplaceRetrySettings.cs'
- 'StockAnalyzer.Core/Common/TransientFileLockRetry.cs'
- 'StockAnalyzer.Python/training/checkpoints.py'
- 'StockAnalyzer.Python/training/run_training.py'
definition:
  items:
  - subject: Scope
    clauses:
    - fact: 'Native training state is separate from inference: inference never reads it and an ONNX file is never restorable training state (a CheckpointPath that is not a .json file is rejected). The controls are the TrainingJobConfig fields InitializationMode, CheckpointPath, ParentModelId, ParentModelHash and FreezePaths (api_specification_0083, validation rules there); the trainer flags are `--initialization-mode`, `--init-from`, `--checkpoint-dir`, `--run-id`, `--parent-model-id`, `--parent-model-hash`, `--freeze-paths` and `--preflight`.'
  - subject: Modes
    clauses:
    - fact: 'Fresh: a new run with random initialization; it carries no transfer control.'
    - fact: 'FineTune: weights-only transfer into a NEW run (new run id, new checkpoints). The source is the `best` slot of a parent fold whose `exported_model_sha256` equals the registered parent ONNX hash. PyTorch (optionally with `FreezePaths`; a frozen path must name a module that has parameters and at least one parameter must stay trainable) and LightGBM (GBDT continuation); TensorFlow is not supported. The parent and the child must agree on framework, architecture, window, horizon, timeframe, threshold, target type, feature mode, fixed z-score, clip sigma, ordered channel identities, class order and runtime; the child data must start after the parent `data_end` (otherwise the independent evaluation of the child would overlap the parent training period).'
    - fact: 'Resume: exact recovery of the SAME run, PyTorch only. The source is the run manifest; every started fold continues from its `last` slot in the original checkpoint directory. The training config, the source data revision, the run id, the fold and the freeze paths must equal the recorded ones; a resumed run restores its original lineage and takes no ParentModelId, ParentModelHash or FreezePaths.'
  - subject: Run manifest `run.json`
    clauses:
    - fact: 'Written atomically before the first fit to `<DataRoot>/TrainingArtifacts/checkpoints/<run_id>/run.json` (canonical JSON; a single-model run announces it with `ARTIFACT:checkpoint:<path>`, which the orchestrator stores as `TrainingRunResult.CheckpointManifestPath` and streams as `TrainingProgress.CheckpointManifestPath`). Fields: schema_version=1, kind=training_run, run_id, job_contract, data_revision, initialization {mode, checkpoint_path, parent_model_id, parent_model_hash, freeze_paths}, started_folds (the journal of folds already started).'
    - fact: '`job_contract` is the job config without the keys that may legitimately change between a run and its resume (initialization controls, run_id, remaining budget, resource limits, prepared input directory, source manifest path, indicator export paths, output name, the epoch count, the as-of time of the source provenance) and without unused optional keys (calibration when false, the ensemble keys always, pretraining when none, the CPCV keys). New training refuses an existing manifest (new training cannot overwrite an existing run; use Resume). Resume rejects a different job contract or data revision, a fold journal that is missing, repeated or out of range, a started fold without `last.json`, and any state pointer that fails verification.'
  - subject: Fold state
    clauses:
    - fact: 'Each fold owns `<checkpoint root>/fold_<k>/`: immutable content-addressed blobs `<sha256><extension>` and atomic logical pointers `last.json` and `best.json` (schema_version=1, slot, blob, sha256, context {framework, contract, training_config, data_revision, run_id, fold, runtime, freeze_paths, data_end, lineage, scaler}, plus a summary; `exported_model_sha256` is added when the model is exported), and `ssl_pretrain.json` for the self-supervised encoder. A blob is written and fsynced before its pointer; a pointer whose blob is missing or whose hash differs is invalid. A new run refuses a directory that already holds `last.json` or `best.json`. A per-run OS lock (`.lock`, released on process exit) prevents two trainers from sharing a run root; TensorFlow runs use no native checkpoints.'
    - fact: 'Before fitting, the orchestrating run invokes every fold trainer with `--preflight` (non-TensorFlow), which validates the transfer controls, data and state without fitting or exporting; a failure fails the run before any fit. The members of an ensemble keep their checkpoints in `<root>/<run id>-mNN` and are never resumed (api_specification_t13_ensemble_training).'
  - subject: Transient file lock retry
    clauses:
    - fact: 'Windows can briefly deny renaming or replacing a file or directory that a scanner or watcher has just opened (Win32 error 5 access denied, 32 sharing violation). Both runtimes retry such a publication a bounded number of times with a fixed pause and no backoff; every other failure, including the same codes on another platform, is raised at once.'
    - fact: 'Python: `checkpoints.replace_with_retry` performs every `os.replace` of the training publication: the blob and the pointer or manifest files (`atomic_json`: `last.json`, `best.json`, `run.json` and the analysis, calibration and explanation sidecar JSON files), the file moves that place the ONNX, metrics, scaler and sidecar files and their rollback (`run_training.py`, `composed_training.py`) and the self-supervised encoder blob (`ssl_pretrain.py`). Only a Windows `PermissionError` whose `winerror` is 5 or 32 is retried. The first denial writes one warning to stderr; after the last attempt the error is raised again as a PermissionError whose message ends with `gave up after N attempts`, with the original error as its cause. The temporary files of `dataset.py` and `rl_dependencies.py` still call `os.replace` directly and are not retried.'
    - fact: 'Python settings are the environment variables `SA_CHECKPOINT_REPLACE_ATTEMPTS` (attempts, the first included) and `SA_CHECKPOINT_REPLACE_DELAY_MS` (pause). Unset means the default. A non-integer value or a value outside the hard band raises ValueError naming the key when `checkpoints` is imported; a value outside the standard band runs and writes one warning to stderr; attempts x delay may not exceed `REPLACE_TOTAL_WAIT_MAX_MS` (a code contract), because the save runs inside the training loop.'
    - fact: 'C#: `TransientFileLockRetry.Run` retries an operation that throws an IOException or UnauthorizedAccessException whose HResult is the Win32 facility with code 5 or 32, only on Windows and only while the optional `canRetry` precondition holds; after the last attempt it rethrows the last error unchanged. `ModelGenerationRegistry.RegisterAsync` publishes the staged generation with it (the `Directory.Move` of the staging directory to `<root>/<model id>`), retrying only while the staging directory still exists and the destination does not; the wait happens inside the registry gate, so it is bounded by the total-wait contract. The deletion of a staging directory (`DeleteStagingDirectory`: the cleanup after a registration of a generation that already exists and the cleanup of a failed registration) uses the same policy; the deletion is idempotent, so a directory that an earlier attempt already removed counts as deleted and never raises `DirectoryNotFoundException`. The purge of retired folders at construction and the other registry operations are not retried.'
    - fact: 'C# settings: `FileReplaceRetrySettings` (configuration section `FileReplaceRetry`; `Attempts`, `DelayMilliseconds`; operational values only) with the contract `FileReplaceRetryLimits` and the startup check `FileReplaceRetrySettingsValidator.Validate` (hard violation throws ArgumentOutOfRangeException naming the key, outside the standard band returns one warning per key). `ModelGenerationRegistry.ConfigureFileReplaceRetry` validates and applies the policy; the DI registration binds the section, logs the warnings and calls it. A registry that is never configured uses the defaults. The C# and Python settings are independent: the C# values are not passed to the trainer process.'
    constraints:
      attempts: {csharp_key: 'FileReplaceRetry:Attempts', python_env: SA_CHECKPOINT_REPLACE_ATTEMPTS, default: 10, standard_band: '1..20', hard_band: '1..50'}
      delay_ms: {csharp_key: 'FileReplaceRetry:DelayMilliseconds', python_env: SA_CHECKPOINT_REPLACE_DELAY_MS, default: 100, standard_band: '10..500', hard_band: '1..1000'}
      total_wait_ms_max: 10000
  - subject: Lineage
    clauses:
    - fact: 'The ONNX metadata key `com.stockanalyzer.training.lineage` (`TrainingCheckpointContract.LineageKey`) holds the canonical JSON {mode, parent_model_id, parent_checkpoint_sha256, parent_model_sha256, run_id}; metrics.json carries the same record as `training_lineage`. `TrainingLineage.Read` accepts mode `fresh` (no parent field) or `fine_tune` (all three parent fields are 64 lowercase hex characters) and a nonblank run id.'
    - fact: 'The generation registry rejects a candidate whose ONNX lineage and metrics lineage disagree, and a FineTune candidate whose parent generation is unknown, unverifiable or has a different model hash; verification of a stored generation fails when the lineage no longer matches the registered one.'
related_ids: [api_specification_0083, api_specification_0085, api_specification_0084, api_specification_0089, api_specification_0199, api_specification_t13_ensemble_training, sa_ui_interaction_t13_t14_wizard_extended_learning]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Models/Training/NativeCheckpointContractTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/NativeCheckpointIntegrationTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/TrainingOrchestratorTests.cs'
- 'StockAnalyzer.Python/training/run_training.py --selfcheck'
- 'StockAnalyzer.Python/training/train_pytorch.py --selfcheck'
- 'Tests/StockAnalyzer.Core.Tests/Common/TransientFileLockRetryTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/ModelGenerationRegistryTests.cs'
- 'Tests/test_native_checkpoints.py'
```

### Model Analysis (regimes and channel importance, `.analysis.json`)

```yaml
id: api_specification_t09_model_analysis
kind: api
scope: 10. AI & Infrastructure Services / Model analysis
source:
- 'StockAnalyzer.Core/Models/Training/ModelAnalysis.cs'
- 'StockAnalyzer.Core/Services/ModelAnalysisService.cs'
- 'StockAnalyzer.Python/training/model_analysis.py'
- 'StockAnalyzer.Avalonia/ViewModels/ChartViewModel.ModelAnalysis.cs'
- 'StockAnalyzer.Avalonia/ViewModels/Dialogs/PredictionModelsViewModel.ModelAnalysis.cs'
definition:
  items:
  - subject: Scope and binding
    clauses:
    - fact: 'An offline, generation-bound sidecar `<model>.onnx.analysis.json` (schema_version 1), produced by `model_analysis.build` after the release model is selected and before the release bundle is published; nothing is fitted at inference or rendering time. The ONNX metadata key `com.stockanalyzer.analysis.ref` (`ModelAnalysisContract.ReferenceKey`) must name the sidecar of its own generation, and the registry then requires it as the `analysis` sidecar (api_specification_0199). Analysis runs for every single-model run and every ensemble member; the Shapley explanation (api_specification_t11_model_explanation) is a different, optional sidecar.'
    - fact: 'Python mirrors the constants of `ModelAnalysisContract` (regime count, volatility bars, seed, initializations, iteration cap, tolerance, permutation repeats); they are algorithm constants, not configuration.'
  - subject: Populations (periods)
    clauses:
    - fact: 'Fit populations are sample anchors of the release fold (windows whose anchor row is a sample), never repeated bars of overlapping windows. `periods` lists per symbol the `train` (fit) and `validation` (early stopping) spans and, when `OosTailDays` is set, an `oos` span, each {symbol, kind, anchor_start, anchor_end, sample_count, anchor_revision}; `anchor_revision` is the SHA-256 of the anchor dates. When a calibration or meta segment is carved, the populations are the ones the model really used. Per symbol the validator requires 2 or 3 periods in the order train, validation, oos with strictly increasing, non-overlapping spans.'
  - subject: Regimes
    clauses:
    - fact: 'k-means with k=3, k-means++ initialization, 10 initializations, seed 42, at most 300 iterations, tolerance 1e-4, solver lloyd (scikit-learn). Observation per anchor: (one-bar log return at the anchor, realized volatility 20 = population standard deviation, ddof 0, of the last 20 one-bar log returns), in `feature_order` [one_bar_log_return, realized_volatility_20]. The one-bar return passes the float32 ML boundary like the C# processor. An anchor is retained only when it has at least 20 earlier bars and the 21 closes are finite and positive.'
    - fact: 'The fit population is the retained training anchors of all symbols (`fit_periods`, `fit_sample_count`, `fit_data_revision`). Observations are standardized with their mean and population standard deviation (a constant axis gets std 0 and divisor 1); centroids are stored standardized and unscaled and ordered by (unscaled return, unscaled volatility, original index), `original_components` records the original cluster numbers. `status` is `available`, or `insufficient_training_observations` when there are fewer than 3 observations or fewer than 3 distinct points (no mean, std or centroids then).'
    - fact: 'Measured (WP-G2): the stored centroid numbers are reproducible only to about 1e-16 relative between processes (last-bit differences of the clustering), so byte equality of the sidecar is not guaranteed; assignments are not affected.'
  - subject: Regime assignment at inference
    clauses:
    - fact: '`IModelAnalysisService.Assign(snapshot, candles, timeframe)` returns null unless the analysis timeframe equals the requested one, the status is `available`, the series has more than 20 bars, and the last 21 closes are positive with strictly increasing timestamps. It computes the last one-bar return with `IMLDataProcessor.ComputeLogReturns` and the population standard deviation of the last 20 returns, standardizes with the stored mean and std (std 0 uses divisor 1) and returns the nearest stored centroid (lowest index on a tie) as `RegimeAssignment(Id, Anchor)`; a nonfinite coordinate or distance returns null.'
  - subject: Channel importance
    clauses:
    - fact: 'The unit is the base channel: every window position and every lag copy of a channel are grouped. LightGBM classification: `method` = `split_gain`, unit `relative_gain_percent`, population `training`, `selected_iteration` > 0 (the best iteration the model was exported from), status `available` or `zero_total_gain` (no values); values are nonnegative, in [0,100] and sum to 100. PyTorch and TensorFlow classification: `method` = `grouped_permutation`, unit `accuracy_percentage_points`, population `inner_validation`, metric `classification_accuracy`, repeats 10 grouped permutations with seed 42, `baseline_accuracy` in [0,1], values in [-100,100] with negative values retained; it is not out-of-sample importance. Regression: method `unavailable`, status `regression_metric_not_adopted`, unit and population `none`.'
  - subject: Load, validation and service
    clauses:
    - fact: '`ModelAnalysis.Load` fails closed (`InvalidDataException`; unknown members are rejected) on the reference key, schema, model hash, data revision (supplied by the registry and the service from metrics.json), feature-contract hash, timeframe, window size, ordered and base channels (rebuilt from the ONNX metadata and its lags), the period rules above, every regime constant, the regime and importance shapes of the methods above, and centroids whose unscaled form differs from standardized x std + mean by more than 1e-8.'
    - fact: '`IModelAnalysisService.LoadAsync(modelId)` runs off the UI thread and returns the `ModelAnalysisSnapshot`, or null when the generation has no `analysis` sidecar in its manifest; verified snapshots are kept in a least-recently-used cache bounded by `ModelExplanationLimits.MaxCachedGenerations` (the same bound as the explanation and calibration caches); the least recently used snapshot is dropped beyond it and loaded and verified again on the next request. The registry check runs before every cache lookup, so a tampered generation is still rejected while its snapshot is cached.'
  - subject: Presentation
    clauses:
    - fact: 'The chart shows the train, validation and out-of-sample sample-anchor spans of the displayed symbol as period tooltips (`ModelAnalysis_PeriodTooltip`: anchors, sample count, data revision) and the current regime as `ModelAnalysis_Regime` (Regime n) only for the active model of the displayed prediction and a matching timeframe. The Tools > Model Execution > Prediction Models window shows the importance rows of the selected generation with a method-specific title, description and unit (`ModelAnalysis_GainUnit` %, `ModelAnalysis_PermutationUnit` pp) or the status text of an unavailable importance (rules: sa_ui_interaction_t11_t12_explainability_panel for the sibling panel).'
related_ids: [api_specification_0199, api_specification_t11_model_explanation, api_specification_t08_training_checkpoint]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/ModelAnalysisTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ModelAnalysisPresentationTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ModelAnalysisViewsTests.cs'
- 'StockAnalyzer.Python/training/run_training.py --selfcheck'
```
### Model Explanation (Shapley contributions and partial dependence)

```yaml
id: api_specification_t11_model_explanation
kind: api
scope: 10. AI & Infrastructure Services / Model explanation
source:
- 'StockAnalyzer.Core/Models/Training/ModelExplanation.cs'
- 'StockAnalyzer.Core/Services/ModelExplainabilityService.cs'
- 'StockAnalyzer.Python/training/explain.py'
definition:
  items:
  - subject: Scope
    clauses:
    - fact: 'The explanation is offline and optional. It is produced at the end of a training run, in the same stage as the model analysis, and is never computed inside prediction, rendering or any view model. Classification models only; a regression model gets the status `regression_not_adopted`.'
    - fact: 'Producing it never fails a run: an exception other than the run deadline leaves the sidecar out and the model still publishes. A missing sidecar means not generated, never a prediction failure. An ensemble member skips it.'
  - subject: Definition
    clauses:
    - fact: 'Output space is the deployed ONNX probability ([batch,3], class order Up, Down, Neutral); every class is explained. Feature unit is a base channel: all window bars of the channel and all of its lag copies, never the individual W*C cells.'
    - fact: 'Algorithm is Shapley permutation sampling with interventional baselines and no extra dependency. Permutation p is paired with the p-th background window, so each class satisfies f(x) = base + sum(phi) exactly with base = mean over p of f(background_p); a window cell is replaced by the background value in the ONNX input space.'
    - fact: 'Background: `BackgroundSize` = 100 windows drawn without replacement, seeded (`ModelAnalysisContract.Seed`), uniformly from the model''s fit population (`background` = train). The explained samples come from the early-stopping validation population (`explained` = inner_validation) as representative cases: 2 per class with the highest probability of that class plus the 2 most recent anchors, de-duplicated; each record carries its reasons (`top_<class>`, `latest`). The out-of-sample tail and the calibration segment are never read.'
    - fact: 'Display order (`ExplanationOutput.Top`, default 5): absolute contribution descending, ties by channel index ascending, sign kept; fewer channels than requested returns all of them. A current prediction has no sample identity, so the panel labels the cases as representative.'
  - subject: Reliability, randomness and meaning
    clauses:
    - fact: 'Each contribution carries `standard_error`: the sample standard deviation (ddof 1) of the per-permutation contributions divided by sqrt(P). Each record carries `stability_half_delta`: the largest absolute difference, over classes and channels, between the mean of the first P//2 permutations and the mean of all P. The top level carries `stability` {permutations_used, max_standard_error, max_half_delta} over every record. The standard error includes the spread of the backgrounds because permutation p is paired with background p. With fewer than 2 permutations none of the three is written. They are informational: no threshold decides anything and nothing is pass or fail.'
    - fact: 'The background draw and every explained case use their own `numpy.random.SeedSequence(seed, spawn_key=...)`: background `(0,)`, case `(1, anchor_row, crc32(symbol as UTF-8))`. The contributions of a case therefore do not depend on which other cases are explained or in what order; the sidecar records `rng_policy` = `per_case_seed_sequence`.'
    - fact: '`explanation_type` = `grouped_interventional_permutation_shapley` states what the values are: grouped by base channel and interventional (a channel is swapped independently against training backgrounds), so input correlations and market feasibility are not preserved. The panel says so (Explainability_ShapNote).'
  - subject: Partial dependence
    clauses:
    - fact: 'Grid of 11 points: quantile levels linspace(0.05, 0.95, 11) of the channel group''s cell values in the fit population; offset = quantile - median. The value is the mean class probability over the background while the channel group is shifted by that constant offset in the ONNX input (post-scaler) space.'
    - fact: 'The shift does not keep OHLC geometry consistent; the sidecar states this as `pdp.semantics` = `input_space_constant_offset_not_ohlc_consistent` and the UI must not present the offsets as price units.'
    - fact: '`out_of_support_rate` (one share per channel and grid point) is the part of the shifted background cells whose value leaves the [min, max] of that channel group in the fit population (post-scaler input space, bounds inclusive); the unshifted background is always inside. The UI names the block an input-shift response, not a conditional dependence on real market data, and shows the largest share of each channel.'
  - subject: Sidecar `<model>.onnx.explain.json` (schema_version 1)
    clauses:
    - fact: 'Fields: schema_version, model_sha256, data_revision, feature_contract_hash, target_contract_hash, timeframe, window_size, base_channels, ordered_channels, status, and for `available`: output_space=probability, method=shapley_permutation_sampling, explanation_type (optional), rng_policy (optional), seed, permutations, background_size, model_calls, classes, population {background, explained, validation_sample_count}, records [sample {symbol, anchor_date, anchor_row}, reasons, stability_half_delta (optional), outputs [output_id, base_value, prediction, contributions [channel, value, standard_error (optional)]]], stability (optional) {permutations_used, max_standard_error, max_half_delta}, pdp {grid_points, quantile_levels, semantics, channels [channel, offsets, values per class, out_of_support_rate (optional)]}. Every optional member is absent from a sidecar written by an older trainer; unknown members are rejected.'
    - fact: 'Status values: `available`, `regression_not_adopted`, `no_background`, `no_validation`, `call_budget_exceeded`. Any other status than `available` carries no records and no pdp.'
    - fact: 'An explanation that raised while the run was trained (it is optional, so the model is still published) leaves no sidecar and is recorded in the generation metrics.json as `explanation` = {`status`: `failed` (`ModelExplanationContract.GenerationFailedStatus`, mirror of `run_training.EXPLANATION_FAILED_STATUS`), `error`: the exception type name}; the block is absent otherwise (also for an ensemble member whose explanation was not requested), and `ModelExplanationContract.MetricsKey` names it.'
    - fact: 'The reasons a case was explained are `latest` (`ModelExplanationContract.ReasonLatest`) and `top_<class>` (`ReasonTopPrefix` + the class name); they mirror `explain.REASON_LATEST` / `REASON_TOP_PREFIX` and are verified by `reason_latest` / `reason_top_prefix` of `Tests/ModelExplanationParity.json`.'
    - fact: '`target_contract_hash` is the SHA-256 of the canonical JSON of the target-defining metadata keys class_order, com.stockanalyzer.output.target_formula, neutral_threshold, prediction_horizon and target_type (`ModelExplanation.ComputeTargetContractHash`, mirror of `explain.target_contract_hash`).'
  - subject: Load and validation
    clauses:
    - fact: '`ModelExplanation.Load` returns null when the file is absent and throws `InvalidDataException` when it exists but violates the contract: schema, model hash, feature-contract hash, target-contract hash, timeframe, classes equal to the ONNX class order, contributions listed in base-channel order, base value and prediction within [0,1], base + sum(phi) = prediction within 1e-6 (JSON/float round trip only), record count at most classes*2+2, pdp shape; when present, finite nonnegative `standard_error`, `stability_half_delta` and stability values (`permutations_used` between 1 and the background size), `explanation_type` and `rng_policy` equal to the contract constants, and one `out_of_support_rate` share in [0,1] per grid point.'
    - fact: '`IModelExplainabilityService.LoadExplanationAsync(modelId)` runs off the UI thread and returns `ExplanationAvailability` `NotGenerated` (no sidecar and nothing recorded), `Failed` (no sidecar and the generation metrics.json records `explanation.status` = `failed`), `Invalid` or `Available` with the explanation; available results are cached per model id in a least-recently-used cache bounded by `ModelExplanationLimits.MaxCachedGenerations` (the calibration has its own cache with the same bound), and concurrent requests for one generation share one load that runs to completion even when a caller stops waiting (cancellation releases only that caller). An empty, invalid or failed result is not cached and is read again by the next request. It never computes anything.'
  - subject: Limits (code contract, not configuration)
    clauses:
    - fact: '`ModelExplanationLimits.MaxModelCalls` = 2,000,000 ONNX calls per explanation; a run that would exceed it records `call_budget_exceeded`. `ModelExplanationLimits.MaxCachedGenerations` = 32 generations per cache (approved value; a memory bound while browsing many generations, not derived from a measurement). `BackgroundSize`, the representative counts and the grid size are algorithm constants. `Tests/ModelExplanationParity.json` (produced by the Python code) keeps the constants and the identity checks identical on both sides.'
related_ids: [api_specification_t12_model_calibration, api_specification_0199, api_specification_t09_model_analysis, sa_ui_interaction_t11_t12_explainability_panel]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/ModelExplainCalibrationTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ModelExplainabilityPresentationTests.cs'
- 'Tests/ModelExplanationParity.json'
- 'Tests/StockAnalyzer.Core.Tests/Assets/generate_explain_calibration_fixture.py'
- 'StockAnalyzer.Python/training/explain.py --selfcheck'
```

### Model Calibration (temperature scaling)

```yaml
id: api_specification_t12_model_calibration
kind: api
scope: 10. AI & Infrastructure Services / Model calibration
source:
- 'StockAnalyzer.Core/Models/Training/ModelCalibration.cs'
- 'StockAnalyzer.Core/Services/ModelExplainabilityService.cs'
- 'StockAnalyzer.Core/Services/PredictionService.cs'
- 'StockAnalyzer.Core/Services/EnsemblePredictionService.cs'
- 'StockAnalyzer.Python/training/calibration.py'
definition:
  items:
  - subject: Request and scope
    clauses:
    - fact: 'Opt-in per run through `TrainingJobConfig.Calibration` (trainer flag `--calibration`). Classification only and not for a source prepared from a finalized manifest; otherwise config validation fails. Without it the split, the ONNX and the prediction path are exactly the legacy ones.'
    - fact: 'The ONNX output stays the model''s own softmax probability ([batch,3], class order Up, Down, Neutral). Calibration is a generation-bound sidecar applied by the C# runtime and is never baked into the graph.'
  - subject: Definition
    clauses:
    - fact: 's_j = log(max(p_j, epsilon)) with epsilon = 1e-15 (`ModelCalibrationContract.Epsilon`); q = softmax(s / T) with one temperature T > 0 shared by all classes; T minimises the NLL of q on the calibration segment (golden-section search on beta = 1/T, which is convex). T > 0 keeps the transform monotone in every probability, so the predicted class never changes.'
    - fact: '`ModelCalibration.Apply` accepts only a valid probability row (finite, each value in [0,1], sum within the shared softmax tolerance) and raises `InvalidDataException` otherwise; the exponent is max-subtracted so evaluation cannot overflow.'
  - subject: Fit population (leak boundary)
    clauses:
    - fact: 'The calibration segment is a dedicated time-ordered tail of the RELEASE (last outer) fold''s train side, carved before the inner fit/validation split by `dataset.independent_fold_data(calibration=True)`. It is disjoint from the model fit and early-stopping samples, from the outer test and from the out-of-sample tail. Earlier outer folds are evaluation-only and keep the legacy split.'
    - fact: 'Fewer than `ModelCalibrationLimits.MinimumSamples` (100) calibration samples: the run records status `insufficient_samples` in metrics.json `calibration`, enables no calibration, stamps no ONNX reference and still publishes the model.'
    - fact: 'A fit whose optimum lies on the hard-band boundary (no interior optimum, for example perfectly separated data) does not fail the run: `calibration.fit_temperature` returns `(T, at_boundary)` with T inside the hard band, the sidecar keeps its normal form (fit and evaluation computed at that temperature) with `status` = `temperature_at_boundary`, metrics.json `calibration.status` records it and the model still publishes. The runtime never applies a boundary calibration: the ONNX already carries the reference key and the evidence hash covers its bytes, so the key cannot be removed after the fit.'
  - subject: Sidecar `<model>.onnx.calibration.json` (schema_version 1)
    clauses:
    - fact: 'Fields: schema_version, model_sha256, data_revision, feature_contract_hash, class_order, method=temperature, score=log_probability, epsilon, temperature, status (`available` or `temperature_at_boundary`), nll_definition (optional, `probability_clamped_epsilon`), evaluation_population (optional, `release_outer_test`: evaluation only, never used to redesign the calibration), evaluation_is_oos (optional, true), fit {population=calibration, sample_count, periods [symbol, kind, anchor_start, anchor_end, sample_count, anchor_revision], fit_data_revision, ece_bins=10}, evaluation {calibration_set, outer_test}, each {sample_count, before, after, reliability (optional) {before, after}}; scores are {nll, brier, ece, ece_equal_mass (optional)}; a reliability list has ece_bins equal-width confidence bins {count, mean_confidence, accuracy}, the two values null for an empty bin. Unknown members are rejected.'
    - fact: 'The ONNX metadata key `com.stockanalyzer.calibration.ref` (`ModelCalibrationContract.ReferenceKey`) names the sidecar and is the only switch: a same-named file without the key is ignored and the key without a valid file fails the load. `ModelCalibration.Load` fails closed (`InvalidDataException`, `FileNotFoundException`) on schema, model hash, feature-contract hash, class order, data revision (checked when supplied), temperature outside the hard band, sample count below the minimum, period counts that do not add up and invalid scores. A status other than `available` or `temperature_at_boundary` is rejected, and optional diagnostics are range-checked (equal-mass ECE in [0,1]; ten reliability bins per direction whose counts add up to the sample count, empty bins without values; `nll_definition` and `evaluation_population` equal to the contract constants and `evaluation_is_oos` true when present). `ModelCalibration.IsEnabled` is true only for `available`. There is no silent fallback to uncalibrated probabilities: a boundary status is a declared, displayed state.'
  - subject: Limits (code contract, not configuration)
    clauses:
    - fact: 'Temperature hard band [0.01, 100] (`ModelCalibrationLimits`); standard band [0.25, 4] (outside it the panel shows a warning and the value stays valid); minimum calibration samples 100. ECE uses 10 equal-width bins and is a reporting metric only. The equal-mass ECE uses the same bin count (approved value, the shared algorithm constant `ECE_BINS`): the samples ordered by top-label confidence (stable sort, ties by position) are cut like `numpy.array_split` into 10 equal-count bins (N // 10 each, the first N % 10 bins one more). The Python fit and every metric reject a probability row whose sum differs from 1 by more than 1e-4 (`SUM_TOLERANCE`, the shared softmax tolerance, parity-checked). `Tests/ModelCalibrationParity.json` (produced by the Python code) keeps the constants and the formula identical on both sides.'
  - subject: Prediction use
    clauses:
    - fact: '`PredictionService` applies the calibration after the softmax output has been validated and before confidence and entropy are derived, so label, confidence and class scores are on the calibrated distribution and `PredictionResult.ConfidenceType` is `CalibratedProbability` (`ClassProbability` for an uncalibrated model; the enum value pre-exists). A declared calibration on a non-classification model, or with a class order that disagrees with the configured labels, fails the load. The ensemble path calibrates each member before the mixture (api_specification_0199).'
    - fact: 'A calibration whose status is `temperature_at_boundary` is loaded and verified but never applied, in the single-model and in the ensemble path: probabilities stay raw and `ConfidenceType` stays `ClassProbability`.'
    - fact: '`IModelExplainabilityService.LoadCalibrationAsync(modelId)` returns `CalibrationAvailability` `None` (never requested), `Unavailable` (requested; metrics.json `calibration.status` carries the reason), `Disabled` (a verified sidecar with status `temperature_at_boundary`; `Reason` carries the status and the calibration is returned for display, also when it is served from the cache) or `Active` with the verified `ModelCalibration`. `LoadFailed` is never returned by the service: the presentation uses it when the load throws (a declared calibration that cannot be read), so the panel does not show "no calibration".'
related_ids: [api_specification_t11_model_explanation, api_specification_0199, sa_ui_interaction_t11_t12_explainability_panel]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/ModelExplainCalibrationTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/TrainingWizardCalibrationTests.cs'
- 'Tests/ModelCalibrationParity.json'
- 'StockAnalyzer.Python/training/calibration.py --selfcheck'
```

### Ensemble Training (Bagging and Stacking)

```yaml
id: api_specification_t13_ensemble_training
kind: api
scope: 10. AI & Infrastructure Services / Ensemble training
source:
- 'StockAnalyzer.Core/Models/Training/TrainingEnsembleMethod.cs'
- 'StockAnalyzer.Core/Models/Training/TrainingEnsembleManifest.cs'
- 'StockAnalyzer.Core/Services/ModelDeploymentService.cs'
- 'StockAnalyzer.Python/training/ensemble.py'
- 'StockAnalyzer.Python/training/dataset.py'
- 'StockAnalyzer.Python/training/run_training.py'
definition:
  items:
  - subject: Request
    clauses:
    - fact: 'Opt-in through `TrainingJobConfig.EnsembleMethod` (`bagging`, `stacking`). Classification only. Members are fresh models, so an ensemble cannot be combined with calibration, pretraining, FineTune, Resume or CPCV. The member count of Bagging (`EnsembleMembers`, default 5) and the base count of Stacking are 2..`TrainingResourceOverrides.MaximumEnsembleMembers` (the existing ensemble bound, 8; the trainer enforces the effective limit again).'
    - fact: 'A Stacking base is `framework[:architecture]` (`TrainingEnsembleContract.TryParseBase`, mirror of `ensemble.parse_base`): `lightgbm` takes no architecture, `pytorch` and `tensorflow` require one; entries are distinct.'
  - subject: Bagging tunables
    clauses:
    - fact: 'Job-level hyperparameters (strings, matched with `-` or `_`): `bag_fraction` in (0, 1], default `dataset.BAGGING_FRACTION` = 0.8, and `bag_block_length`, an integer >= 1 in samples, default window + horizon - 1. They are read by `ensemble.split_bagging_options`, removed from the members own hyperparameters and handed to every member trainer (`--bag-fraction`, `--bag-block-length`, reserved flag names). A bad value fails before anything runs; they apply to Bagging only (Stacking rejects them). The manifest `bagging` block records the values in use with `block_length_source` and `fraction_source` (`default` or `hyperparameter`).'
  - subject: Inference contract
    clauses:
    - fact: 'No new ONNX or inference contract. Every member is an independent, independently evaluated classification ONNX produced by the ordinary single-model pipeline (its own outer folds, scoring and publication) and becomes an ordinary generation. The mixture is the existing linear rule of `EnsemblePredictionService`: p = sum(w_m * p_m) renormalised by its total, weights nonnegative and summing to 1 within `EnsembleSpec.SumTolerance` (1e-4).'
  - subject: Bagging
    clauses:
    - fact: 'Member i fits a time-series block bootstrap of its own train side (`dataset.bagging_block_bootstrap`). Blocks are consecutive runs of `W + H - 1` samples (the span of one window plus its forward label, the resolved purge gap); `ceil(0.8 * block count)` blocks are drawn with replacement (exact rational ceil, `dataset.BAGGING_FRACTION`) and ordered by block position. Only indices already inside the train side can be returned, so validation, calibration and test rows never pass through the bootstrap.'
    - fact: 'The bootstrap generator is `SeedSequence(run_seed, spawn_key=(member, fold, symbol_rank))`, so a stream does not depend on iteration order; the member''s trainer seed is derived from `SeedSequence(run_seed, spawn_key=(member,))`. The run seed defaults to the trainer default (42). Weights are equal (1/M).'
  - subject: Stacking
    clauses:
    - fact: 'Out-of-fold rows of fold k are the test predictions of the independent outer-fold models of fold k (purged, expanding window, past only). Fold k is evaluated with weights fitted only on folds 0..k-1; the release weights come from folds 0..n-2; the release fold is scored and never used to fit.'
    - fact: 'Weights minimise the mixture NLL over the simplex (w >= 0, sum w = 1) by the monotone EM fixed point w_m <- mean_i[w_m p_m(y_i) / sum_j w_j p_j(y_i)]. A release fit with fewer than `MIN_META_SAMPLES` (100) out-of-fold rows fails the run; there is no silent fallback to equal weights. Fold 0 has status `no_past_fold`.'
    - fact: 'Leakage proof: the manifest records the SHA-256 of the sorted fit-row keys and asserts an overlap of 0 between the fit rows and the release rows.'
  - subject: Stacking weight source (D2) and diagnostics
    clauses:
    - fact: '`TrainingJobConfig.StackingWeightSource` (wire `stacking_weight_source`): `past_out_of_fold` (default, the rule above) or `release_meta_segment`. With the meta segment the release members are trained WITHOUT a time-ordered tail carved from the release fold train side (the identical carve of the calibration segment, trainer flag `--meta-segment`, no calibration reference is stamped; the earlier folds are untouched). After the release fold is scored, each published release model scores the meta segment, and the release weights are fitted by the same EM on those pooled rows and evaluated on the outer test, which is never fitted on (row-key intersection check and the SHA-256 of the release rows). The published members therefore lose that tail from their training data.'
    - fact: 'Meta segment rules: fewer than `MIN_META_SAMPLES` (100) rows fail the run before any member is trained (the check also adds the meta rows to the evaluation peak estimate); a release fold with too little past history no longer fails, because the past weights are then only a comparison. `weights_fit` gains `population` = `release_meta_segment`, `fit_folds` = [], `fit_samples`, `fit_rows_sha256` (the meta rows), the EM diagnostics, `past_oof` {status, fit_folds, fit_samples, fit_rows_sha256, weights, EM diagnostics, release_metrics} (the conventional weights scored on the same release test, `status` = `unavailable` with a reason when too few earlier rows exist) and `weight_shift_l1`, the L1 distance between the meta and the past weights (null when the past fit is unavailable), a measured distribution shift.'
    - fact: 'EM diagnostics in `weights_fit`: converged (the last L1 weight change fell below 1e-12), iterations, final_delta, initial_nll (equal weights), final_nll and kkt_violation (the largest residual of the simplex optimality conditions; 0 at the optimum). Reaching 10,000 iterations is `converged=false` with a log warning, never an error and never a fallback: the objective is convex and EM lowers it monotonically, so the weights are an improving approximation.'
  - subject: Captured probabilities and memory
    clauses:
    - fact: 'The out-of-fold probabilities of every member and outer fold are captured as float32 (the ONNX output is float32, so this is lossless; pooling for the mixture and the EM converts to float64). The limit is on the working-set PEAK of the evaluation phase (`ensemble.evaluate`: the captured probabilities plus its own working copies), not on the captured bytes. Before the first member trains, the peak is estimated as (`EVALUATION_PEAK_FACTOR` = 4 x members x classes x 8 bytes + `EVALUATION_ROW_OVERHEAD_BYTES` = 256) x test windows (every outer fold plus the meta rows) and compared with the code limit `ensemble.MAX_EVALUATION_PEAK_BYTES` = 4 GiB; above it the run fails explicitly and never samples rows, because sampling would change the fitted weights. The error names the estimate, the captured bytes and the most windows this member and class count allows.'
    - fact: 'The capture that is allowed is derived from the peak limit, not fixed: `max_capture_rows(members, classes)` = limit / bytes per window and `max_capture_bytes(members, classes)` = those windows x members x classes x 4 bytes (about 0.26 GiB for 2 members and 0.43 GiB for 8 members with 3 classes). `MAX_EVALUATION_PEAK_BYTES` (4 GiB) and the estimate constants (factor 4, 256 bytes per window) are approved values, fixed in code; the budget is deliberately not derived from the free memory of the machine, so a job is accepted or refused identically everywhere. It replaces the earlier limit on captured bytes (1 GiB), which allowed a peak of about 6 to 7 times that amount.'
    - fact: 'Measured (tracemalloc, synthetic captures, one machine; the selfcheck repeats it): the evaluation peak, captured probabilities included, is 1.8 to 3.5 float64 copies of all probabilities plus 130 to 160 bytes per test window; the estimate stayed 1.3 to 2.2 times above every measured peak (bagging, stacking, meta segment, one dominating fold). Example from WP-G2: 8 members x 5 folds x 200,000 rows hold 96 MB and peak at about 594 MiB beyond the capture; evaluation time grows with folds x EM iterations (47 s for 8 x 10 x 50,000). Reports: the internal measurement report of the WebAI review (G2) and the internal improvement plan for the capture peak and the analysis cache.'
  - subject: Artifact layout contract
    clauses:
    - fact: '`TrainingEnsembleArtifactLayout` is the one C# definition of where an ensemble run puts its files: a member model is `<group stem>_m<digits>.onnx` (`MemberStemMarker` `_m`), a member checkpoint directory is `<run id>-m<digits>` (`MemberRunIdMarker` `-m`), the manifest suffix is `TrainingEnsembleManifest.FileSuffix` (`.ensemble.json`), the checkpoint directory name is `TrainingCheckpointContract.DirectoryName` (`checkpoints`) and the LightGBM base architecture is `TrainingEnsembleContract.LightGbmArchitecture` (`gbdt`). Python mirrors them (`ensemble.MEMBER_STEM_MARKER`, `MEMBER_RUN_ID_MARKER`, `ENSEMBLE_FILE_SUFFIX`, `LIGHTGBM_ARCHITECTURE`, `checkpoints.DIRECTORY_NAME`) and `Tests/EnsembleMixtureParity.json` carries them in its `layout` section; the host rollback of a failed run recognizes exactly these names (api_specification_0089).'
  - subject: Boosting
    clauses:
    - fact: 'Decision 13-9=A: no separate Boosting code exists. The existing multiclass LightGBM trainer is the Boosting method of the extended-learning requirement and may be a Bagging member (`framework=lightgbm`) or a Stacking base (`lightgbm`).'
  - subject: Manifest `<stem>.ensemble.json` (schema ensemble_manifest, schema_version 1)
    clauses:
    - fact: 'Fields: schema_version, kind=ensemble_manifest, method, run_id, target_type=classification, timeframe, horizon, class_order, mixture=linear_normalized, members [index, file, metrics_file, sha256, weight, framework, architecture], weights, weights_fit, folds, bagging, max_ensemble_members and, for Stacking, weight_source, weight_fit_population, deployment_population and (past source only) weight_transfer_warning. Past source: weight_fit_population=previous_outer_oof, deployment_population=release_fold_models, weight_transfer_warning=true (weights fitted on earlier folds with shorter training windows are applied to the release-fold models; the size of the shift is not measured). Meta source: weight_fit_population=release_meta_segment, no transfer warning (the weights are fitted on the deployed models themselves). `bagging` {members, resample, block_length, block_length_source, fraction, fraction_source, rounding, seed, early_stopping}. Written by `ensemble.build_manifest` after `ensemble.validate_manifest`, which rejects an inconsistent audit record; an older manifest without the audit keys stays valid. The C# loader reads only what deployment needs and ignores the audit keys.'
    - fact: '`TrainingEnsembleManifest.Load` fails closed (`InvalidDataException`, `FileNotFoundException`) on schema and kind, method, classification and mixture rule, class order, member count 2..8, member file names that are not plain names ending `.onnx` with `<file>.metrics.json` beside them, member file hashes that differ from the scored file, duplicate or out-of-order members, and weights that are not finite nonnegative, do not sum to 1 or disagree with the weight list.'
  - subject: Artifacts and registration
    clauses:
    - fact: 'The run prints `ARTIFACT:ensemble_checkpoints:<dir>` before the first member, `ARTIFACT:ensemble_member:<path>` as soon as each member is published, `ARTIFACT:ensemble:<manifest>` as soon as the manifest is written and `ARTIFACT:onnx` naming member 1; `TrainingRunResult.EnsembleManifestPath` carries the manifest path. A run that does not succeed is rolled back by the host (api_specification_0089). `IModelDeploymentService.RegisterEnsembleAsync` verifies every member first, then registers every member without activating it (api_specification_0089); the active ensemble changes only when the returned `EnsembleSpec` is saved.'
related_ids: [api_specification_0083, api_specification_0089, api_specification_0199, api_specification_t08_training_checkpoint, sa_ui_interaction_t13_t14_wizard_extended_learning]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/TrainingEnsembleTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/TrainingOrchestratorTests.cs'
- 'Tests/EnsembleMixtureParity.json'
- 'Tests/StockAnalyzer.Core.Tests/Assets/generate_ensemble_fixture.py'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/TrainingWizardExtendedLearningTests.cs'
- 'StockAnalyzer.Python/training/ensemble.py --selfcheck'
```

### Self-Supervised Pretraining (masked reconstruction)

```yaml
id: api_specification_t13_ssl_pretraining
kind: api
scope: 10. AI & Infrastructure Services / Self-supervised pretraining
source:
- 'StockAnalyzer.Core/Models/Training/TrainingEnsembleMethod.cs'
- 'StockAnalyzer.Python/training/ssl_pretrain.py'
- 'StockAnalyzer.Python/training/train_pytorch.py'
- 'StockAnalyzer.Python/training/onnx_meta.py'
definition:
  items:
  - subject: Request
    clauses:
    - fact: 'Opt-in through `TrainingJobConfig.Pretraining` = `masked_reconstruction` (trainer flag `--pretrain`, epochs `--ssl-epochs` or hyperparameter `ssl_epochs`, default 5; mask rate `--ssl-mask-rate` or hyperparameter `ssl_mask_rate`, a number in (0, 1), default `ssl_pretrain.DEFAULT_MASK_RATE` = 0.30, rejected without `--pretrain`). PyTorch only (the LSTM and CNN models expose `encode_sequence`); Keras and LightGBM do not support it. It is rejected with FineTune and with an ensemble; it applies to a fresh or resumed run.'
  - subject: Definition
    clauses:
    - fact: 'For every training window x of shape [W, C] in the model''s own input space (after its preprocessing): M = ceil(rate * W) distinct bars chosen uniformly at random without replacement (rate 0.30 by default; exact rational arithmetic, at least 1 and at most W - 1); the bars in M are set to 0.0 (the mask token); a per-bar linear decoder reconstructs the window from the encoder output; loss = mean squared error over the masked bars and all channels. The decoder is discarded afterwards.'
    - fact: 'Dropout (the LSTM inter-layer dropout and every `nn.Dropout`) is disabled during pretraining and restored afterwards. The report records `mask_rate`, `mask_count`, `dropout_during_pretraining` = false and the encoder receptive field `encoder_context`: `causal` (unidirectional LSTM, `encoder_radius_bars` 0) or `local_bidirectional` (convolutional stack, `encoder_radius_bars` 2). For a CNN a masked bar can be inferred from the bars after it; that is a property of the pretext task inside the training windows and does not reach labels or evaluation rows.'
    - fact: 'The unlabeled windows are the fit population of the fold (the train side the supervised stage fits on); inner validation, calibration and outer test rows are never read.'
  - subject: Transfer and contract
    clauses:
    - fact: 'The encoder `state_dict` (every parameter outside `head.`) is written as an immutable hashed blob with a verified pointer `ssl_pretrain.json` in the fold checkpoint directory and loaded back strictly before the supervised stage; the classification or regression head starts from fresh initialisation. The ONNX output contract, `CONTRACT_KEYS` and `model_contract_version` are unchanged, and the ONNX is not restorable training state.'
    - fact: 'Provenance is read from the release fold pointer into metrics.json `pretraining` (the SSL report plus `checkpoint_sha256`); a requested pretraining without a verified encoder checkpoint fails the run.'
related_ids: [api_specification_0083, sa_ui_interaction_t13_t14_wizard_extended_learning]
verification:
- 'StockAnalyzer.Python/training/ssl_pretrain.py --selfcheck'
- 'Tests/StockAnalyzer.Core.Tests/Services/TrainingEnsembleTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/TrainingWizardExtendedLearningTests.cs'
```

### CPCV Evaluation (evaluation only) and Multi-Head Decision

```yaml
id: api_specification_t14_cpcv_evaluation
kind: api
scope: 10. AI & Infrastructure Services / Combinatorial purged cross-validation
source:
- 'StockAnalyzer.Core/Models/Training/TrainingCpcvContract.cs'
- 'StockAnalyzer.Python/training/dataset.py'
- 'StockAnalyzer.Python/training/run_training.py'
definition:
  items:
  - subject: Request and limits
    clauses:
    - fact: 'Opt-in through `TrainingJobConfig.Cpcv`, `CpcvGroups` (N, default 6) and `CpcvTestGroups` (k, default 2): C(6,2) = 15 combinations by default. Valid shapes are 1 <= k < N <= 20 with at most 45 combinations (`TrainingCpcvContract.MaxGroups`, `MaxCombinations`; code limits, not configuration). The running count is compared with the cap after every step, so a request over the cap fails explicitly before any training starts and is never shrunk.'
    - fact: 'CPCV evaluates a fresh single-model recipe: no ensemble, FineTune or Resume. The fits of the combinations are never calibrated or bagged. Every combination is one extra full fit, so the cost is the combination count times one fit, bounded by the existing run duration limit.'
  - subject: Groups
    clauses:
    - fact: 'The common calendar (sorted union of the dates of all selected symbols) is cut once into N consecutive groups: q = n // N dates each and the remainder r = n % N goes to the FIRST r groups. A window belongs to the group of its anchor date; a symbol without windows in a group is absent from it. Combinations are the k-subsets of groups in lexicographic order (`TrainingCpcvContract.Combination`, mirror of `dataset.cpcv_combination`).'
  - subject: Purge and embargo
    clauses:
    - fact: 'The span of a test group is [earliest feature date, latest label-end date] over its windows of all symbols. A train window whose information interval [feature start, anchor + horizon] intersects any test span is dropped. The embargo is `horizon` bars of the symbol''s own history after each test span.'
    - fact: 'Train windows come from both sides of a test group. The past-only rule of the expanding split is deliberately not applied; `walk_forward_split*` and the outer folds are unchanged.'
    - fact: 'The train side of a combination is split into fit and validation by the same tail rule as the other inner splits; a symbol that cannot supply both blocks is left out of that fit. A combination with no train or no test window left after purge and embargo fails the run.'
  - subject: Result (metrics.json block `cpcv`)
    clauses:
    - fact: 'Fields: method=combinatorial_purged_cv, evaluation_only=true, groups, test_groups, combination_count, paths=not_constructed, group_assignment, group_bounds, group_window_counts, evaluation_protocol, training_temporality, deployment_interpretation, distribution_semantics, purge, embargo {unit=bars, length=horizon}, released_model=not_a_cpcv_member, combinations [combination, test_groups (0-based), n_test, n_train and the scores of that combination], summary per metric {count, mean, std (population), min, max}. The released ONNX is the ordinary outer-fold model and is not a CPCV member.'
    - fact: 'Labels of the block: `evaluation_protocol` = `cpcv_combinatorial`, `training_temporality` = `bidirectional_excluding_test` (train windows lie on both sides of the test groups), `deployment_interpretation` = `robustness_diagnostic` (the scores are not an estimate of deployed performance) and `distribution_semantics` = `dependent_split_scores` (mean and std describe dependent splits). `group_window_counts` lists, per calendar group, `{group, windows, symbol_windows {symbol: windows}}` before purge and embargo; a symbol without windows in a group is absent. Existing keys are never renamed. The wizard shows the block under the heading `TrainingWizard_CpcvResults_Header` (a CPCV diagnostic, not an estimate of deployed performance).'
    - fact: 'Decision 13-17=B: no backtest path is constructed and no path formula exists. Only each combination''s own scores are reported, the combination count is never called a number of paths, and the summary statistics are descriptive: the combinations share training data and are not independent samples.'
  - subject: Multi-head output (not implemented)
    clauses:
    - fact: 'Decision 13-13=A: no multi-head output exists. The ONNX contract keeps one float32 `output`; `CONTRACT_KEYS` and `model_contract_version` are unchanged and the strict single-output diagnostic still rejects a two-output model (`ModelGenerationRegistryTests`).'
related_ids: [api_specification_0083, api_specification_0085, api_specification_0182, sa_ui_interaction_t13_t14_wizard_extended_learning]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Models/Training/TrainingCpcvTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/TrainingWizardCpcvTests.cs'
- 'Tests/CpcvParity.json'
- 'Tests/StockAnalyzer.Core.Tests/Assets/generate_cpcv_parity.py'
- 'StockAnalyzer.Python/training/dataset.py --selfcheck'
- 'StockAnalyzer.Python/training/run_training.py --selfcheck'
```

### Dynamic Quantization Comparison (offline, derived artifact)

```yaml
id: api_specification_t17_model_quantization
kind: api
scope: 10. AI & Infrastructure Services / ONNX dynamic quantization
source:
- 'StockAnalyzer.Python/training/verify_model.py'
definition:
  items:
  - subject: Scope and status of the result
    clauses:
    - fact: 'Opt-in CLI `verify_model.py --quantize` (decisions Q01..Q22, C01..C19 of 2026-10-10). It runs INSTEAD of the boundary-vector suite, reads the source ONNX only and writes `<DataRoot>/TrainingArtifacts/Quantized/<runId>/<stem>.quant.onnx` plus `<stem>.quant.onnx.quantization.json` (runId = `yyyyMMddTHHmmssZ_<first 8 of config sha256>`; the folder is built as `<runId>.incoming` and renamed once, an existing folder is never reused). The quantized model is a derived evaluation artifact: it is never written to `Data/Models`, never activated and never registered as a model generation (`ModelGenerationRegistry` is unchanged).'
    - fact: 'Method: `onnxruntime.quantization.quantize_dynamic`, weight type QInt8 (`--quantize-weight-type`), per-tensor (`--quantize-per-channel` opt-in), ops `MatMul, Gemm, LSTM` (`--quantize-ops`, a distinct subset), CPUExecutionProvider. The converter stages the model through the temp directory as external data, so the run points it at a scratch folder of the output root (a RAM-disk temp directory fails with "Incorrect function").'
  - subject: Population and sample
    clauses:
    - fact: 'Both models run on the SAME seeded sample (`--quantize-samples`, default 2048, at most `dataset.MAX_COMPOSED_BATCH_SAMPLES`; tensor at most `MAX_COMPOSED_TENSOR_SIZE_MB`) of the VALIDATION population, rebuilt with `dataset.split_symbols_chronological` from the model metadata (`feature_mode`, `window_size`, `prediction_horizon`, `neutral_threshold`, `com.stockanalyzer.training.purge_gap`, `lags`, `feature_spec`, fixed scaler sidecar) and the CLI split arguments the metadata does not hold: `--symbols`, `--wf-splits`, `--outer-fold-index`, `--calibration-segment`, `--data-start`, `--indicator-channel-export-paths`. The training run''s symbols and settings are in `Data/Experiments/<runId>/config.json`.'
    - fact: 'The out-of-sample tail is never used: each symbol is clipped to the last row with date <= the metadata `validation_end` plus `horizon` label rows. `--data-end` is only for a model without `validation_end` and is refused when it is later. The rebuilt validation span must lie inside the metadata span, otherwise the run ends with exit code 3 (the split arguments or the symbols do not match). The report records `oos_consumed` (false, or "unverified" for a model without validation_end).'
  - subject: Judgement
    clauses:
    - fact: 'Every window is run with batch size 1 for both models (dynamic quantization derives the activation scale per call, so a batch result can differ; the difference is reported under `batch_reference` and never judged). Classification gates, all required: argmax agreement >= 0.98 (`--quantize-min-agreement`), max |p_float - p_quant| <= 0.05 (`--quantize-max-prob-delta`), accuracy_float - accuracy_quant <= 0.01 (`--quantize-max-accuracy-drop`). Regression: max |y_float - y_quant| <= 0.01 (`--quantize-max-regression-delta`). These starting values have no empirical basis; the measurement of each run is in the report.'
    - fact: 'Failure reasons (`failure_reason`): `quantization_error`, `no_quantized_nodes` (no MatMulInteger / DynamicQuantizeLSTM / ConvInteger / QLinearMatMul / QLinearConv node), `contract_mismatch` (input/output names, element types, shapes, default-domain opset, metadata_props), `non_finite_output`, `timeout` (the comparison exceeded `--quantize-max-seconds`; the quantizer call itself is not time-bounded), `tolerance_exceeded`, `source_modified` (sha256 before != after). A failed run deletes the quantized file, keeps the report (status=failed) and exits 1; a missing prerequisite (including a missing or synthetic `--data-dir`) exits 3 and publishes nothing; invalid arguments exit 2. K2 (WR12 A / DF29 A; added keys, `schema_version` stays 1): the report states `thresholds_basis` (`planning_default_uncalibrated` while every gate equals its planning default, `user_supplied` once one was overridden - the defaults themselves have no empirical basis) and `population_verification: period_only` with a note: the rebuilt validation span is checked against the model''s `validation_start..validation_end`, `--data-end` may not pass it and the data revision is recorded, but the NUMBER of validation windows is not verified (the model metadata has no count key). The console summary repeats both.'
  - subject: Metadata of the derived file
    clauses:
    - fact: 'The derived ONNX carries the source `metadata_props` except the keys that name a sidecar of the SOURCE file (`scaler_ref`, `com.stockanalyzer.analysis.ref`, `com.stockanalyzer.calibration.ref`); they are listed in `quantization.removed_ref_keys`. No quantization key is added, so `onnx_meta.CONTRACT_KEYS` and `model_contract_version` are unchanged. The shipped C# `PredictionService` (ORT 1.24.3) loads and runs both a quantized MatMul model and a quantized LSTM model (committed fixtures `trend_predictor_goodmeta_quantized.onnx` and `trend_predictor_lstm_quantized.onnx`, the latter containing the `com.microsoft` contrib op DynamicQuantizeLSTM, covered by `QuantizedModelLoadTests`).'
    - fact: 'Argmax fixture (FX1 A / FX2 A, 2026-10-10): the committed pair `trend_predictor_lstm_sharp.onnx` / `trend_predictor_lstm_sharp_quantized.onnx` (+ `.quantization.json`) is a SEPARATE pair next to the unchanged LSTM pair: the same seeded LSTM with the LSTM input weights x32, the head bias centered on the 200 measurement windows (otherwise every window falls into one class and an agreement of 1.0 proves nothing) and the head x16, chosen as the first combination of the table in `generate_quantized_fixture.py` (`--sharp-only`, never the full regeneration, which changes the committed bytes) that meets: median top probability >= 0.6, Python float-vs-quantized argmax agreement >= 0.98 (batch 1, 200 closed-form windows), and at least 2 of the 3 classes are the top class of >= 20% of the windows (the thresholds are planning values without an empirical basis; the measured table of all 24 combinations is in the report). `QuantizedModelLoadTests` reads the first 40 candle series from `trend_predictor_lstm_sharp.candles.json` (written by the generator, the single owner of the closed-form formulas; `--candles-only` rewrites only that file) and requires the quantized model to keep the float model''s top class in >= 95% of them, on windows where >= 2 classes reach 20%; the probability tolerance of the other pairs is deliberately not applied to this pair (a sharp head amplifies probability differences). The margin is thin: Python 0.98 on 200 windows, C# 38/40.'
related_ids: [api_specification_0182, api_specification_t11_model_explanation, api_specification_0199]
verification:
- 'StockAnalyzer.Python/training/verify_model.py --selfcheck'
- 'Tests/StockAnalyzer.Core.Tests/Services/QuantizedModelLoadTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Assets/generate_quantized_fixture.py'
```

### Causal-style Effect Analysis (offline report, no ONNX)

```yaml
id: api_specification_t18_causal_analysis
kind: api
scope: 10. AI & Infrastructure Services / Cross-fitted partially linear effect estimate
source:
- 'StockAnalyzer.Python/training/causal_analysis.py'
definition:
  items:
  - subject: Scope and wording
    clauses:
    - fact: 'Standalone CLI `causal_analysis.py` (decisions 18-1, K01..K20, C01..C19 of 2026-10-10; no new package: scikit-learn only). It never reads or writes an ONNX model and nothing is computed in prediction, rendering or a view model. The result is `estimated_effect_under_assumptions`, the parameter theta of `Y = theta*T + g(X) + e` per +1 SD of the treatment, identified only under the listed assumptions; JSON keys never use the word `causal_effect`, every report carries `notices` = [`not_proven_causal`, `assumptions_untestable`] and the `assumptions` list (conditional_ignorability, no_interference and partial_linearity are marked untestable; overlap and temporal_order carry a diagnostic or a construction rule).'
  - subject: Variables
    clauses:
    - fact: 'Outcome: `dataset.make_regression_target` over `--horizon` bars (default `DEFAULT_HORIZON`). Treatment (one per run): `log_return_1|5|20`, `realized_volatility_20` (population std, ddof 0, of the last 20 one-bar log returns, the `model_analysis` definition) or `external` = per-symbol parquet `<dir>/<symbol>.parquet` with `date` and one column (`--treatment-column`, default `channel_0`; the layout of the C# indicator export read by `dataset._build_indicator_columns`). An external indicator formula is the shipped C# one; the file is trusted to use rows up to the anchor.'
    - fact: 'Confounders: the other registry features (`log_return_1|5|20`, `realized_volatility_20`, `log_volume_change_1` = ln(V_t/V_{t-1}) for positive volumes), measured with rows <= the anchor row. Every bar is an anchor; an anchor whose input is undefined is dropped and counted per reason (`warmup`, `missing_future`, `undefined_feature`, `undefined_treatment`, `undefined_outcome`), never filled.'
  - subject: Data range and sample bounds
    clauses:
    - fact: '`--oos-tail-days` is required: N > 0 removes the out-of-sample tail with `dataset.common_end_date` / `oos_split` (the training run rule) before any anchor or label is built (`data.oos_rows_used = false`); 0 uses every row (`not_excluded`). Anchors above `dataset.MAX_COMPOSED_BATCH_SAMPLES` or a sample matrix above `MAX_COMPOSED_TENSOR_SIZE_MB` end the run (exit 3); the run duration is bounded by `SA_CAUSAL_MAX_SECONDS` (hard 1..86400, standard 60..7200, default 3600); exceeding it prints one line to stderr, publishes nothing and exits 1. A symbol whose dates are duplicated or out of order (`dataset.common_end_date`) is a prerequisite failure (exit 3). A constant treatment (SD <= `dataset.EPSILON`) gives a NaN `naive_unadjusted_effect_per_sd` without a warning (listed in `omitted_non_finite`).'
  - subject: Estimator
    clauses:
    - fact: 'Cross-fitting: per symbol, `--folds` (2..20, default 5) time-contiguous blocks of nearly equal anchor count; the training side of a block drops every row within `dataset.resolve_purge_gap(LOOKBACK_BARS + 1, horizon)` rows of the block (LOOKBACK_BARS = 20), so no training information interval [t-20, t+horizon] meets an evaluation one. Treatment and outcome are centered with the TRAINING symbol means and the treatment is divided by the training SD; nuisance models `GradientBoostingRegressor` (`NUISANCE_PARAMS`: 100 trees, depth 3, learning rate 0.1; no empirical basis) predict E[Y|X] and E[T|X]; theta = sum(Tr*Yr)/sum(Tr^2) over the pooled out-of-fold residuals.'
    - fact: 'Uncertainty: cluster-robust influence-function SE, clusters = (symbol, calendar quarter), normal CI at 0.90 / 0.95 (default) / 0.99; with fewer than `--min-clusters` clusters (default 30, band 2..1000, env `SA_CAUSAL_MIN_CLUSTERS`; a rule of thumb for cluster-robust inference, no empirical basis in this repository) the result is `status = insufficient_clusters`: the point estimate is kept, no SE and no interval are computed. The rule is judged separately for the pooled estimate, every per-symbol estimate and every placebo by its own cluster count (a single symbol has only its own quarters, about 4 per year); a pooled shortfall adds the notice `insufficient_clusters_no_interval`, publishes the report and exits 3. The per-symbol estimates have their own minimum `--min-clusters-per-symbol` (default 30, same band 2..1000, env `SA_CAUSAL_MIN_CLUSTERS_PER_SYMBOL`), so a user can lower it to obtain intervals for a short history. Whenever an interval (pooled, per symbol or placebo) rests on fewer than 30 clusters (`CLUSTER_WARNING_THRESHOLD`, fixed) the estimate itself carries `notices: [{code: few_clusters_interval_may_be_optimistic, message, n_clusters, threshold}]` - the message states that the standard error and the confidence interval may be underestimated (optimistic); an estimate from 30 or more clusters has `notices: []`, and an estimate without an interval has no `notices`. The console prints the same warning and names the estimates. The earlier `uncertainty_status` key no longer exists. Fewer than `--min-samples` (1000) anchors, or fewer than `--min-fold-train` (200) training rows in a fold, give `status = insufficient_data` and no estimate; a constant treatment gives `degenerate_treatment`. Both exit 3 with the report published.'
    - fact: 'Reported beside the pooled estimate: per-symbol estimates (same rule), a placebo with the treatment shuffled inside each (symbol, quarter) and a placebo using the treatment at `t + horizon`; none is judged. `naive_unadjusted_effect_per_sd` is the unadjusted slope per +1 SD, a contrast for the reader.'
    - fact: 'H1 additions (2026-10-10, WR1 A / WR3 A / WR2 A part, DF07..DF13; every one is an added key, no headline number, CSV column or default changes, `schema_version` stays 1 and a reader ignores unknown keys): (1) beside the headline CR0 + normal interval every `ok` estimate carries `small_sample_interval = {method: "CR1_t", se = se * sqrt(G / (G - 1)), df = G - 1, t_quantile, ci_level, ci_low, ci_high}` (t quantile from `scipy.stats.t.ppf`, `scipy` declared in `requirements.txt`); it appears only where the headline interval exists. (2) `treatment_scale_by_fold` and `scale_ratio_max_min` record the fold-training SD of the treatment (no threshold); the estimate is "per +1 fold-training SD" and the folds are pooled by their sum of squared scaled treatment residuals (about 1 / sigma_k^2); the report key `estimate_scale` states this and `interpretation` is unchanged. (3) `fold_diagnostics` lists per fold the first / last anchor date of each symbol''s evaluation block and `cross_symbol_training_overlap` = the share of the OTHER symbols'' training rows that lie inside an evaluating symbol''s block span widened by `purge_bars`, counted in bars of the union of all anchor dates (informational; `null` for one symbol; `cross_symbol_training_overlap` of an estimate is the unweighted mean over its folds). (4) `--nuisance-estimators` (default 100, band 10..1000, env `SA_CAUSAL_NUISANCE_ESTIMATORS`) and `--nuisance-depth` (default 3, band 1..8, env `SA_CAUSAL_NUISANCE_DEPTH`) replace two entries of the nuisance table and are part of `config.nuisance` (the config hash is unchanged at the defaults); the bands are planning values with no empirical basis. (5) `--coverage-study` (no market data; `--oos-tail-days` not needed) simulates panels with a known effect (theta 0.1, 63 bars per cluster, G = 20 / 30 / 50, DGPs iid / within-symbol AR(1) rho 0.5 / half of the variance common to all symbols; planning values, no empirical basis) and writes `coverage_<runId>.json` with the empirical coverage of both intervals, the Monte Carlo SE sqrt(p (1 - p) / reps), the mean bias and the mean SEs per cell (`--reps` default 200, band 1..10000; no pass / fail; "valid for these data-generating processes only"). (6) `--purge-scope {symbol,global}` (I1, WR2 B / DF16..DF18; default `symbol` = the scheme above, byte-identical): `global` forms the folds from the sorted unique anchor dates of all symbols (the union axis) as `--folds` consecutive intervals of nearly equal day count, and the training side drops EVERY symbol''s rows whose union-axis position lies inside an evaluation interval widened by `purge_bars` bars (a symbol with no evaluation row in the fold loses its rows in that span as well), so no training row of any symbol sits near an evaluation interval and `cross_symbol_training_overlap` is 0. `config.purge_scope` is written (and enters the config hash) only when it is not the default; `split.purge_scope` and `split.scheme` (`union_date_axis_contiguous_blocks`) are always written. With identical, gap-free histories the two scopes build the same blocks and purge (the selfcheck end-to-end estimates were identical).'
    - fact: 'CL additions (2026-10-10, CL1 A / CL2 A / CL3 A; added keys only, the headline interval, the CSV, the defaults and the config hash do not change): every `ok` estimate also carries `time_clustered_interval` = the same estimating function clustered by CALENDAR QUARTER ALONE (all symbols of a quarter form one cluster, so a shock common to the symbols falls into one cluster), `{status, cluster: "calendar_quarter", n_clusters, se_cr0, se (CR1 = se_cr0 * sqrt(G / (G - 1))), se_ratio_to_headline, method: "CR1_t", df = G - 1, t_quantile, ci_level, ci_low, ci_high, notices, note}`. It is a side check, never the headline: the `min_clusters` rule is NOT applied to it (the headline decides whether an interval exists; where the headline has none, this one is absent too), the few-clusters notice is always attached when G < 30 (usual, since G counts quarters) together with `n_clusters`, and fewer than two quarters gives `status: "insufficient_time_clusters"` without numbers. Per-symbol estimates carry it too and equal their `small_sample_interval` (one symbol: quarter = headline cluster). `--coverage-study` cells gain `time_clustered_cr1_t` (coverage, Monte Carlo SE, mean SE, `clusters` = quarters, `reps_ok`) and the study config lists `cluster_definitions`; no pass / fail. Measured 2026-10-10 (200 repetitions per cell, planning-value DGPs only, nominal 95%): with a market shock common to all symbols the headline CR0 + normal interval covered 0.855 / 0.755 / 0.810 (G = 20 / 30 / 50) and this interval 0.940 / 0.940 / 0.915 (5 / 6 / 10 quarters); under iid and within-symbol AR(1) it covered 0.925..0.980 (the headline 0.895..0.960). The Monte Carlo SE is about 0.02 and the DGPs have no empirical basis; with 5..10 quarters the interval is still a few-clusters one.'
  - subject: Output
    clauses:
    - fact: '`<DataRoot>/TrainingArtifacts/Causal/<runId>/report.json` (written last, the manifest) and `report.csv` (columns `estimand, treatment, outcome, horizon, n, theta, se, ci_low, ci_high, ci_level, folds, status, notices` where `notices` lists the codes of the row, `;`-separated; `estimand` is `plr_effect_pooled`, `plr_effect_symbol:<S>`, `placebo_shuffled_treatment` or `placebo_future_treatment`). The folder is built as `<runId>.incoming` and renamed once; an existing run folder is never reused. Non-finite numbers are omitted and listed under `omitted_non_finite`, never written as 0. Exit codes: 0 ok, 2 invalid argument, 3 prerequisite / insufficient data.'
related_ids: [api_specification_t17_model_quantization, api_specification_t11_model_explanation]
verification:
- 'StockAnalyzer.Python/training/causal_analysis.py --selfcheck'
```

### Semi-supervised Pseudo-label Training (opt-in, no inference contract)

```yaml
id: api_specification_t19_semi_supervised_training
kind: api
scope: 10. AI & Infrastructure Services / Pseudo-label training of the PyTorch trainer
source:
- 'StockAnalyzer.Python/training/semi_supervised.py'
- 'StockAnalyzer.Python/training/train_pytorch.py'
definition:
  items:
  - subject: Request (decisions P01..P22, C01..C19 of 2026-10-10)
    clauses:
    - fact: 'Opt-in CLI of `train_pytorch.py`: `--semi-supervised`, `--unlabeled-symbols` (required), `--pseudo-threshold` (default 0.90, in (1/3, 1]), `--pseudo-rounds` (default 1, 1..5), `--pseudo-weight` (default 0.5, in (0, 1]) and `--pseudo-class-cap` (default 3, 1..10). The sub-options without the flag, a regression target, CPCV, bagging, a calibration / meta segment and any non-fresh initialization (resume, fine-tune) are refused before data is read. The options are excluded from the checkpoint `training_config` (`checkpoints.Session`), so a run without them keeps its context, weights and report byte for byte. There is no `TrainingJobConfig`, wizard or `run_training.py` surface.'
  - subject: Isolation
    clauses:
    - fact: 'The unlabeled symbols are removed from the labeled set before any split, so they never reach the fit, the early-stopping validation, the scaler fit or a metric; their labels are not read (the label array of `dataset.build_dataset` is discarded). Validation and out-of-sample sets are exactly those of the supervised run. An unlabeled window is usable only if its information interval (anchor row .. anchor row + horizon) ends `dataset.resolve_purge_gap` rows before the row of the earliest labeled validation date (`train_val_date_ranges.validation_start`); the trainer sees the main block only, so the out-of-sample tail is never in the pool.'
  - subject: Procedure
    clauses:
    - fact: 'Round 0 is the ordinary supervised run (the teacher, best validation weights). Each round scores the pool with the previous model: hard label = argmax (the lowest class index wins an exact tie), confidence = max softmax probability, accept when confidence >= threshold, then cap every class at `--pseudo-class-cap` times the MEDIAN accepted class count over the classes that have any accepted window (seeded thinning, stream `PSEUDO_STREAM`; the cap is floor(N x median), at least 1; an even number of classes uses the mean of the middle two). Before 2026-10-10 the smallest accepted class count was used (N03 B replaced it). The student starts from a fresh initialization, trains on labeled + accepted windows (pseudo windows weighted by `--pseudo-weight` through `semi_supervised.weighted_cross_entropy`, which equals `CrossEntropyLoss(mean)` for unit weights) and is validated on the labeled validation windows only. The final model is the last student. An empty selection stops the rounds; with nothing accepted in round 1 the status is `no_pseudo_labels` and the supervised model is exported.'
    - fact: 'Limit of the class cap: with fewer than three classes holding accepted windows the median is the single count or the mean of two, so a very small second class still lowers the cap (two classes with 4 and 40 give a cap of 3 x 22); a class with no accepted window is ignored. The sidecar config records `class_cap_basis: median_accepted_class_count` and lists the counts per class and the removals.'
  - subject: Record
    clauses:
    - fact: 'Sidecar `<model>.onnx.pseudolabels.json` (`SIDECAR_SUFFIX`, schema_version 1; an optional offline artifact, not a registry sidecar, no ONNX metadata key): config, isolation flags, teacher validation metrics (`n_samples, accuracy, macro_f1, multi_logloss, auc_ovr, brier`), pool counts (candidates, excluded after the border, kept, per symbol, purge rows, validation_start, anchor period), per round the counts (considered, below_threshold, class_cap_removed, accepted per class, confidence min / mean), the student validation metrics and their difference to the supervised-only ones, and the accepted ids `{symbol, anchor_date, anchor_row}` of the final round. Non-finite numbers are omitted. The exported ONNX and its `.metrics.json` are those of the final model.'
    - fact: 'I2 diagnostics (2026-10-10, WR5 A / WR6 A / DF19..DF21; added keys only, `schema_version` stays 1, `train_model` still trains exactly as before - it only hands its validation probabilities over when `semi_supervised.run` asks, a read-only hook checked by an unchanged before / after hash of the trained weights, report and checkpoint config): `teacher.reliability` = ten equal-width bins of the max softmax probability over the validation windows (`n, mean_confidence, accuracy`, the last bin includes 1.0), the standard top-label `ece = sum_b (n_b / n) |acc_b - conf_b|`, and `at_or_above_threshold` (the measured accuracy of the windows the selection rule would accept); `comparable_validation_loss` for the teacher (`teacher`) and every student (`rounds[]`) = `labeled_weights` (cross entropy weighted by the class weights of the LABELED training windows only, the trainer''s own `_class_weights`) and `unweighted`, both computed from that model''s final validation probabilities so the rounds are comparable (the early-stopping loss of a student, weighted by the pseudo-labeled windows too, is not); `rounds[].accepted_ids` (every round''s ids; the top-level `accepted_ids` is still the final round) and `rounds[].removed_by_cap_per_class` (windows the class cap removed, per class). The teacher-only model is not exported when students follow, which is why the teacher''s numbers are taken in memory.'
related_ids: [api_specification_t17_model_quantization, api_specification_t18_causal_analysis, api_specification_t13_ssl_pretraining]
verification:
- 'StockAnalyzer.Python/training/semi_supervised.py --selfcheck'
- 'StockAnalyzer.Python/training/train_pytorch.py --selfcheck'
```

### Synthetic OHLCV Generator (standalone, marked synthetic data)

```yaml
id: api_specification_t20_synthetic_ohlcv
kind: api
scope: 10. AI & Infrastructure Services / Synthetic OHLCV generation
source:
- 'StockAnalyzer.Python/training/generate_synthetic.py'
definition:
  items:
  - subject: Request (decisions G01..G20, C01..C19 of 2026-10-10)
    clauses:
    - fact: 'Standalone CLI `generate_synthetic.py` (no trainer, orchestrator, wizard or C# surface). Required: `--oos-tail-days` (>= 1; the out-of-sample tail is never used and using every row is not allowed) and `--start-date` (YYYY-MM-DD, a Monday-Friday; a weekend is refused, not rolled; the source gives no default). Defaults from the named table `TRAINING_DEFAULTS`: `--window-bars` 75 (`dataset.DEFAULT_WINDOW`), `--latent-dim` 32, `--hidden` 64, `--n-critic` 5, `--gp-lambda` 10, `--lr` 1e-4, Adam betas 0.5 / 0.9, `--batch-size` 64, `--steps` 10000 (limit `SA_SYNTH_MAX_STEPS`, default 100000), `--count` 10, `--bars` = `--window-bars`, `--max-retries` 5, `--seed` 42, `--max-seconds` 3600 (`SA_SYNTH_MAX_SECONDS`). `--min-windows` (200) and `--stride` (1) are plan values that were not starred. Every band is validated before data is read (exit 2).'
    - fact: 'Bounds reuse the existing ones (C10 A): training windows, and `--count` x `--bars` rows, are each limited to `dataset.MAX_COMPOSED_BATCH_SAMPLES` and `dataset.MAX_COMPOSED_TENSOR_SIZE_MB`, with the products computed as wide integers before any allocation.'
  - subject: Method
    clauses:
    - fact: 'Unconditional WGAN-GP on CPU (a deliberate extension of the plain GAN wording of the source requirement, G01 = B): a small MLP generator (latent -> hidden -> hidden -> window x 5) and critic, Wasserstein loss with gradient penalty, `n_critic` critic steps per generator step. The training data are windows of bar features of the main block (`dataset.oos_split`); a window needs window + 1 rows and is dropped, with the reason counted, when a price or the volume is non-positive or the bar breaks `H >= max(O,C)` / `L <= min(O,C)`. Nothing is filled.'
    - fact: 'Per bar the features are r = log(C_t / C_{t-1}), g = log(O_t / C_{t-1}), u = log(H_t / max(O,C)), d = log(min(O,C) / L_t), v = log(V_t); the generator output goes through softplus for u and d so they are >= 0 by construction, and a series is rebuilt as `C_t = C_{t-1} e^r, O_t = C_{t-1} e^g, H_t = max(O,C) e^u, L_t = min(O,C) e^-d, V_t = round(e^v)` in float64 without rounding. The start price is drawn (seeded) from the anchor closes of the training windows; dates are consecutive business days (Mon-Fri) from `--start-date`; a series is one generated window (never concatenated), so `--bars <= --window-bars`.'
  - subject: Validation and failure
    clauses:
    - fact: 'Every series is checked: finite values, prices > 0, `H >= max(O,C)`, `L <= min(O,C)`, `V >= 0`, `V` an integer within 2^53, dates strictly increasing and business days (boundary values equal to the limit are valid). An invalid series is regenerated up to `--max-retries` times; beyond that the run fails (exit 1) and writes nothing. A diverging loss or the run time bound also fails the run (exit 1). Fewer than `--min-windows` windows is `insufficient_data` (exit 3, nothing written). Only these structural invariants are judged: no claim is made about the realism of the series.'
  - subject: Output and isolation
    clauses:
    - fact: '`<DataRoot>/Synthetic/<runId>/SYN_<first 8 hex digits of the config hash>_<nnnn>.parquet` (columns `date` Date, `open, high, low, close` Float64, `volume` Int64) and `synthetic_manifest.json` (written last; `data_origin: "synthetic"`, run id, seed, config hash, source data revision, generator and training settings, dropped-window counts, attempts, per-file rows and sha256, notices `synthetic_not_observed_data`, `quality_not_measured`; J1 (WR10 A / DF22..DF25 / Q2 A / Q4 A) adds the block `diagnostics`: descriptive statistics of the generated series beside the real training pool of the same run - log-return mean / SD / skewness / excess kurtosis (population moments), autocorrelation of r and r^2 at lags 1 and 5 (biased, mean removed), the two-sample KS statistic of r (statistic only), `ln(1+V)` mean / SD / quantiles, path diversity (mean pairwise distance of the standardized return paths divided by that of an equal number of evenly spaced real windows; `null` for one series) and the sampled loss curve (`LOSS_CURVE_POINTS` = 100 equally spaced steps) - per series up to 200 series and as an aggregate; no threshold, no pass / fail, "not a quality claim"; computed after generation without a random draw, so series and the config hash are unchanged). Every parquet also carries the key-value metadata `sa.data_origin=synthetic`. The folder is built as `<runId>.incoming` and renamed once; an existing run folder is never reused. The prefix is the config-hash part of the runId, so runs with different settings never share a symbol name; two runs of an identical configuration share names and, with the same seed, content.'
    - fact: 'Isolation (G16 A): the tool refuses to write under `Data/Daily|Weekly|Monthly` or under the source directory, refuses a source directory that already holds synthetic data, and offers `is_synthetic_dir(path)` and `is_synthetic_parquet(path)`. The marks have one owner, `dataset` (`SYNTHETIC_ORIGIN`, `SYNTHETIC_ORIGIN_KEY`, `SYNTHETIC_MANIFEST`, `is_synthetic_dir`, `is_synthetic_parquet`), and since R4 (S01 B, S02 A, S03 A) `dataset.load_parquet_dir`, `materialize_filtered_dir` and `materialize_main_dir` refuse a folder with a synthetic manifest or a file marked `sa.data_origin=synthetic` (ValueError) unless `allow_synthetic=True` (default False). Only the files that are loaded or copied are inspected. Fail closed (H2, WR4 B / DF14 B): a manifest that EXISTS but is unreadable, not a JSON object or has no string `data_origin` makes `is_synthetic_dir` raise `ValueError` naming the file, and a polars without `read_parquet_metadata` makes `is_synthetic_parquet` / `_sa_file_metadata` raise (the mark cannot be verified); a folder without a manifest and a readable file without the mark behave as before, and `allow_synthetic=True` still skips the check. The training `requirements.txt` therefore declares `polars>=1.30.0`: measured in a temporary venv (WR13 A / DF15 A), every release from 0.20.22 to 1.29.0 lacks `read_parquet_metadata` and `write_parquet(metadata=)`, and 1.30.0 is the first with both (dataset selfcheck 37 groups OK on 1.30.0). With the flag, a verbatim copy keeps the mark and a row-filtering rewrite keeps the `sa.*` parquet metadata, so a mark cannot be washed out by materializing. Trainers, `run_training.py` and the orchestrator pass no flag, so they refuse synthetic data; `causal_analysis.py --allow-synthetic` is the only explicit opt-in and its report then carries `data.synthetic: true` and the notice `synthetic_data_not_observed`. Using the series to augment training (S04) is not part of this feature.'
related_ids: [api_specification_t18_causal_analysis, api_specification_t19_semi_supervised_training]
verification:
- 'StockAnalyzer.Python/training/generate_synthetic.py --selfcheck'
```

### Counterfactual Sensitivity of One Validation Window (standalone, optional offline artifact)

```yaml
id: api_specification_t21_counterfactual
kind: api
scope: 10. AI & Infrastructure Services / Counterfactual sensitivity
source:
- 'StockAnalyzer.Python/training/counterfactual.py'
definition:
  items:
  - subject: Request (decisions F01..F19, C01..C19 of 2026-10-10)
    clauses:
    - fact: 'Standalone CLI `counterfactual.py` (no trainer, orchestrator, wizard or C# surface): `--model`, `--symbol` and `--anchor-date` (required; the window must be an anchor of the validation population), plus the split arguments of `verify_model.py --quantize` (`--symbols`, `--data-start`, `--wf-splits`, `--outer-fold-index`, `--calibration-segment`, `--data-end`, `--indicator-channel-export-paths`), which are not stored in the metadata. One window per run; the document holds a list of windows keyed by (symbol, anchor date): a run adds its window to an existing document made under the same model, data revision and settings, never drops another window, replaces the same window only with `--overwrite`, and refuses (leaving the file untouched) a document made under a different model, data or setting, a file that is not a counterfactual document or one that cannot be read. The population is rebuilt by `verify_model.reconstruct_validation_population` (validation only, the out-of-sample tail is never read) and each window is identified per symbol; the pooled windows must equal that population exactly, otherwise the run is refused. Classification models only; a regression model is refused (exit 3). A missing or synthetic `--data-dir` is a prerequisite failure (exit 3, no document written); exceeding `--max-seconds` prints one line to stderr and exits 1. J2 (2026-10-10, WR7 A / DF26 A): the document is read as bytes and its SHA-256 is kept; right before the atomic replacement it is read again, and a different hash (or a file that was absent when read and exists now) ends the run with `concurrent_update` on stderr, exit 1, the other writer''s file untouched. This narrows the race window; it does not close it (no lock; the check and the replacement are not one atomic step). Every scanned direction also carries `grid_spacing` = `search_limit / (grid_points - 1)`: a class change that appears and disappears between two grid points is not seen, and a `bracket` narrower than `grid_spacing` only localises the first change found (notice `interval_narrower_than_grid_spacing_is_local`).'
    - fact: 'Defaults (candidates in the options file): `--max-shift` 3.0, `--grid-points` 61, `--tolerance` 1e-3, `--max-iter` 60, `--max-seconds` 3600 (`SA_CF_MAX_SECONDS`); every band is validated before data is read (exit 2). The model-row count (`1 + channels x 2 x (grid + max-iter)`) is bounded by `explain.MAX_MODEL_CALLS`.'
  - subject: Question answered
    clauses:
    - fact: 'Per base channel (every bar of the window and all lag copies, `explain.groups`) and per direction (positive, negative, reported separately): the smallest constant offset added in the ONNX input space (after the fixed scaler) after which another class becomes the argmax. The unit is fixed-scaler standard deviations when the model has a fixed scaler, otherwise model input units. The shift does not keep OHLC geometry consistent (`explain.PDP_SEMANTICS`) and is not a price scenario; no price-unit conversion is provided.'
    - fact: 'Search: a grid from 0 to the limit (`--grid-points`), the first flipping interval is bisected to `--tolerance`. The limit of a direction is `min(--max-shift, distance of the channel group cells to the [min, max] of the fit population of that group)`; the reason (`max_shift` or `support`) is stored. Ties go to the lowest class index (numpy argmax); the C# tie rule is not verified. The overall figure is named `smallest_found_shift` (among the searched single-channel shifts); the words global minimum are not used: nothing is claimed about several channels together or other regions.'
    - fact: 'Limit that matters: for `ohlcv_minmax` models every window is min-max scaled to [0, 1], so the group cells of every window already touch the edge of the fit range and most directions have a zero or very small feasible range (`not_found` / `no_feasible_range`). Opt-in `--allow-out-of-support` (W01 B): a direction that found nothing inside the support is searched again up to `--max-shift`, and the result is stored apart under `extrapolated` with `out_of_support` and `out_of_support_rate_at_boundary`; it is never used for `status`, `smallest_abs_shift` or `smallest_found_shift` (a separate `smallest_extrapolated_shift` exists) and the document carries the notice `out_of_support_results_are_extrapolation`. The flag is part of the settings hash and doubles the model-row bound.'
  - subject: Result states and record
    clauses:
    - fact: 'Per direction `found` (abs_shift, signed shift, bracket, iterations, probabilities just below and at the boundary, class reached), `not_found` (`no_flip_in_range`, `no_feasible_range`) or `failed` (`non_finite`, `max_iterations`); per group the best of its directions; `grid_sign_changes` counts class-change transitions on the grid and `monotonic_assumed` is false. A non-finite model output is never turned into a success.'
    - fact: 'Output `<model>.onnx.counterfactual.json` beside the model (`SIDECAR_SUFFIX`; an optional offline artifact: not a registry sidecar, not part of the generation identity, no ONNX metadata key). Header from `explain.make_header`, config hash, perturbation / objective / search / population / sample blocks, per-window sample / base class / per-group results / summary, notices. The model file is hashed before and after and must not change. Exit codes: 0 ok, 2 invalid argument, 3 prerequisite, 1 run failure.'
related_ids: [api_specification_t11_model_explanation, api_specification_t17_model_quantization]
verification:
- 'StockAnalyzer.Python/training/counterfactual.py --selfcheck'
- 'StockAnalyzer.Python/training/verify_model.py --selfcheck'
```

### Event-Window Evaluation on User-Supplied Events (standalone, optional offline artifact)

```yaml
id: api_specification_t22_event_window_evaluation
kind: api
scope: 10. AI & Infrastructure Services / Event-window evaluation
source:
- 'StockAnalyzer.Python/training/event_eval.py'
definition:
  items:
  - subject: Request and data source (R1 lifted, V01 A, R1b A, V02..V19 star; 2026-10-10)
    clauses:
    - fact: 'Standalone CLI `event_eval.py` with two commands and no C# surface. The only event source is a user-supplied CSV (V01 A): there is no network access, no vendor feed and no built-in calendar. Where the dates come from, and the right to use them, is the user responsibility (`source_note`); the tool cannot verify an event date. R1b A: the importer, the evaluator and `--selfcheck` on synthetic events exist; no real event set has been evaluated, so every report carries `verification.real_event_evaluation: unverified` and `calendar_quality: user_supplied_not_verified_by_tool`.'
    - fact: 'CSV (V03): the header is exactly `event_id, event_type, symbol_scope, timezone, announced_at, effective_at, revision, source_note` in any order. `symbol_scope` is `*` or a comma list of symbols; `timezone` is an IANA name (the `tzdata` package supplies the database on Windows); `announced_at` / `effective_at` are ISO-8601 with a UTC offset (a date or a local time alone is refused); `effective_at` may be empty and then equals `announced_at`; `revision` is an integer >= 1; every other cell is required and must not carry leading or trailing whitespace. A duplicate `event_id`, an unknown or repeated column, a wrong cell count, a control character, a non-UTF-8 file, more than `SA_EV_MAX_EVENTS` (100000) events or 16 MiB is refused with the line numbers; nothing is repaired or guessed. `event_type` is a free string (V02 A, no built-in list).'
  - subject: Immutable event set (V11 / V12 / V13)
    clauses:
    - fact: '`event_eval.py import --csv FILE --set-id ID` validates the CSV and stores the original bytes as `<DataRoot>/Events/<set_id>/events.csv` with `manifest.json` (SHA-256, byte size, event count, revision range, event types, timezones, import time, `calendar_quality`) by writing `<set_id>.incoming` and renaming it. An existing `set_id` is never replaced and a refused import leaves nothing behind; a revision of a calendar is a new `set_id`. `--events-root` overrides the folder. Evaluation re-hashes `events.csv` against the manifest and refuses a mismatch (hindsight protection); the report echoes the CSV and manifest hashes, so the events that were evaluated are fixed by the manifest alone.'
  - subject: Evaluation
    clauses:
    - fact: '`event_eval.py evaluate --model M.onnx --event-set ID` rebuilds the validation population of the model exactly as `counterfactual.py` does (`verify_model.reconstruct_validation_population`, plus the split arguments `--symbols`, `--data-start`, `--wf-splits`, `--outer-fold-index`, `--calibration-segment`, `--data-end`, `--indicator-channel-export-paths`); the per-symbol anchors come from `verify_model.validation_folds` (the fold rebuild that `counterfactual.locate_sample` used to hold inline, moved without a behavior change) and the pooled windows must equal the population, otherwise the run is refused. Only validation anchors are read (V07 A); fit rows and the out-of-sample tail never are. Classification models only (V18 A, a regression model is refused with exit 3). Daily models only: the event bar rule needs a daily bar, so a model whose output timeframe is weekly or monthly is refused before any data is read (`timeframe_not_supported`, exit 3). The population arguments (`--data-dir`, `--max-symbols`, `--symbols`, `--wf-splits`, `--outer-fold-index`, `--calibration-segment`, `--indicator-channel-export-paths`, `--data-start`, `--data-end`) and their rules have one owner, `verify_model.add_population_arguments` / `validate_population_arguments`, shared by `verify_model.py --quantize`, `counterfactual.py` and `event_eval.py`.'
    - fact: 'Event bar (V04 A / V10 A): the first row of the symbol whose date is on or after the local date of `effective_at` in `timezone`; a non-trading day maps to the next bar (`mapped_to_next_bar`), no bar is invented. An event before the first or after the last row of the rebuilt data is skipped (`before_data_start`, `after_data_end`); a scope that names no symbol of the population is skipped (`no_population_symbol`). Events reach symbols only through `symbol_scope` (V09 A). Window (V05 A / V06 A): rows `event bar - n_pre .. event bar + n_post` of the symbol own rows (defaults 2 / 5 bars, `--n-pre`, `--n-post`, 0..250), clipped at the data edges (`window_clipped_start` / `window_clipped_end`); an anchor row inside it is a window sample. Overlap (V08 A): an anchor inside several windows is counted once, for the earliest event bar of that symbol (ties: the smaller `event_id`); each event records `anchors_in_window`, `anchors_attributed` and `overlap_dropped`.'
    - fact: 'Metrics (V14 A / V02 A / V15 A / V16 A / V17 A): `metrics.classification_report_dict` for the in-window samples, for the complement and for the in-window samples per `event_type`. A group with fewer than `--min-window-samples` (default 30, a star value without empirical basis) is `insufficient_data` without metric keys, an empty group is `no_samples`, an undefined metric is `null`; no value is filled with zero. Top-level `status`: `available`, `no_events` (no usable event), `no_samples` (usable events but no in-window anchor), `insufficient_data`. No confidence interval is computed. The result is a descriptive comparison of two groups of validation windows, not a causal statement about events and not advice.'
  - subject: Output and exit codes (V19 A)
    clauses:
    - fact: 'Output `<model>.onnx.events.json` beside the model (an optional offline artifact: not a registry sidecar, not part of the generation identity); an existing file is replaced only with `--overwrite`. Header from `explain.make_header`, `config` and its hash, `event_set`, `window`, `population`, `counts` (events total / usable / skipped by reason, anchors total / in window / outside, window memberships, `overlap_dropped_total`), `events` (one row per event with per-symbol bars and counts), `metrics`, `verification`, `notices`. The model file is hashed before and after and must not change. Exit codes: 0 ok (also for the non-`available` statuses, which are stated in `status`), 1 run failure (timeout `--max-seconds` / `SA_EV_MAX_SECONDS`, non-finite model output), 2 invalid argument, 3 prerequisite (unusable CSV or event set, hash mismatch, missing model or data, synthetic data folder, existing output).'
related_ids: [api_specification_t21_counterfactual, api_specification_t17_model_quantization]
verification:
- 'StockAnalyzer.Python/training/event_eval.py --selfcheck'
- 'StockAnalyzer.Python/training/counterfactual.py --selfcheck'
- 'StockAnalyzer.Python/training/verify_model.py --selfcheck'
```

### Meta-learning over per-symbol tasks (standalone, optional offline artifact)

```yaml
id: api_specification_t23_meta_learning
kind: api
scope: 10. AI & Infrastructure Services / Meta-learning (Reptile, MAML)
source:
- 'StockAnalyzer.Python/training/train_meta.py'
definition:
  items:
  - subject: Request and scope (decisions C1..C5, M1..M9, S1..S8 of 2026-10-11)
    clauses:
    - fact: 'Standalone CLI `train_meta.py` with `train` and `adapt` and no trainer, orchestrator, wizard or C# surface. `train` learns a meta-initialization over per-symbol tasks (`--symbols`, one symbol is one task) and publishes it; `adapt` adapts a published meta-initialization to ONE new symbol and may export the adapted model as an ordinary single-output ONNX (`--export-onnx`, never registered or activated). It does not use the FineTune path (that path needs a registered parent ONNX and child data later than the parent data end) and changes no other trainer, the registry or any prediction path. No new dependency: the second-order step uses `torch.func.functional_call`.'
    - fact: 'Algorithms (M1/M2): `--algorithm reptile` (default) runs `inner_steps` full-batch SGD steps on the support block and moves the initialization by `theta + epsilon * mean(adapted - theta)` over a meta-batch (no query gradient, no second derivative); `--algorithm maml` differentiates the query loss after the inner steps and updates with Adam. MAML is first order unless `--second-order` (the exact meta-gradient; the probe of 2026-10-11 differentiated a 2-layer `nn.LSTM` twice on CPU). `--second-order`, `--meta-lr` and `--reptile-epsilon` are refused for the algorithm they do not belong to. The model is `train_pytorch.build_model` (lstm / cnn) with 3 classes and the labels of `dataset.make_label`; only per-window feature modes (no fitted scaler) are accepted.'
    - fact: 'First-order MAML (FOMAML) approximates the Jacobian dphi/dtheta = I - alpha*H of the inner update by the identity; the exact Jacobian is used only with --second-order.'
    - fact: 'Several evaluation episodes (DEC-7): `train --eval-episodes E` (default 1, at most `Limits.MAX_EVAL_EPISODES` = 100) scores each held-out symbol on E chronological episodes. With `stride = shots + gap + eval_query` samples, episode k takes its support from sample `k * stride` (`shots` samples) and its query by the rule of `eval_split` from there (after the purge gap, at most `eval_query` samples); it is valid when the support fits and the query has at least `--min-query-samples` samples, otherwise `insufficient_data` and left out of the summary. Episode 0 keeps today''s seed keys; episode k >= 1 appends k as the last spawn-key element of the torch-episode and random-init seeds. With E = 1 the `meta_test` block, the config and the config hash are exactly those of before. With E > 1 the block gains `episodes` (per episode: `index`, `status`, `support_dates`, `query_dates`, `n_support`, `n_query`, `conditions`) and `summary` (per condition and per metric `accuracy`, `macro_f1`, `accuracy_over_baseline`, `multi_logloss`: `mean`, `std` = sample standard deviation with divisor n - 1 or null below two values, `n_valid`, over the valid episodes with a non-null metric); the block keeps the fields of episode 0 so an older reader still works, `status` is `available` when at least one episode is valid, and `config` gains `eval_episodes`.'
    - fact: 'Time overlap notice (DEC-8): `NOTICES` lists `meta_train_episodes_may_postdate_meta_test_period` in every meta and adapt document. Meta-train episodes are drawn from any date of the meta-train symbols, while the meta-test episodes of a held-out symbol use that symbol''s earliest samples; the evaluation therefore does not separate the two in time.'
    - fact: 'Meta-learning options (DEC-7): `train --inner-class-weights {none,inverse_frequency}` (default none). `inverse_frequency` makes the INNER (support) loss `cross_entropy(logits, labels, weight=w)` with `w_c = 1 / N_c` over the support labels of the episode (`0` for a class that does not occur; the weighted mean divides by the sum of the target weights, so every class that occurs counts equally); it applies to the Reptile and MAML inner steps and to both adaptations of the held-out evaluation (`adapt_and_score(inner_class_weights=...)`), while the query (meta) loss and all scores stay plain cross-entropy. `train --task-sampling {with_replacement,without_replacement}` (default with replacement): `without_replacement` draws `permutation(len(tasks))[:meta_batch_tasks]` from the generator `(seed, STREAM_TASK_CHOICE, iteration)` when there are at least `meta_batch_tasks` tasks and the with-replacement draw otherwise. `config` gains `inner_class_weights` / `task_sampling` only when they differ from the default, and any of the three new options set to a non-default value makes `thresholds_basis` `user_supplied`; a default run keeps its weights, config hash and document (apart from the new notice). `adapt` takes `inner_class_weights` from the `config` of the meta run it adapts (like `adapt_steps`, `inner_lr` and `shots`; absent means `none`), has no option of its own for it, and records it in its own `config` only when it is not `none`, so adapting a default run keeps its config hash; `eval_episodes` and `task_sampling` do not apply to `adapt`.'
  - subject: Tasks, independence and the out-of-sample tail (M3..M5, S8)
    clauses:
    - fact: 'Inside a task the samples are chronological: a support block, a purge gap of `dataset.resolve_purge_gap` bars, then a query block; the first query sample is the first whose anchor row is at least `gap + 1` rows after the last support anchor, so for the default gap the information intervals `[anchor - window + 1, anchor + horizon]` of support and query are disjoint. Held-out (`--meta-test-symbols`) and adaptation symbols must not be meta-train symbols (`adapt` exits 3 otherwise). `--oos-tail-days` (>= 1) is mandatory: rows after `dataset.resolve_oos_cutoff` are removed before any window or label is built; the report states `oos_consumed: false`. Synthetic data folders or files are refused (exit 3). Only the daily timeframe is accepted (exit 3 otherwise). The symbols are contemporaneous and the cross-symbol time overlap is not purged (`notices`).'
    - fact: 'A task with fewer than `--min-task-samples` (16) samples or one that cannot form a support + gap + query episode is skipped and listed with `below_min_task_samples` / `episode_does_not_fit` / `no_main_block`; no usable task fails the run (exit 3, nothing published); one task trains and the document says `single_task: true`.'
  - subject: Numbers, randomness and reproducibility (S2, S3, S7, C5)
    clauses:
    - fact: 'Job hyperparameters are command-line options with named defaults that have NO empirical basis (inner steps 5, inner lr 0.01, MAML meta lr 0.001, Reptile epsilon 0.1, meta batch 4 tasks, support 32, query 64, 200 meta-iterations, shots 32, held-out query at most 2048, minimum query 30, dropout 0.0); they are validated to their mathematical range and recorded in the document (`config`, `thresholds_basis`: `planning_default_uncalibrated` while every one is a default, `user_supplied` once one was changed). Safety bounds are the code class `Limits` (tasks 10000, iterations 100000, inner steps 100, episode samples 10000, tensor bytes 512 MiB per task or episode and 2 GiB in total); the run duration is `--max-seconds` / `SA_MT_MAX_SECONDS` (hard 1..86400, standard 60..7200).'
    - fact: 'Sampling uses `numpy.random.SeedSequence(seed, spawn_key=...)` per meta-iteration, slot and symbol (`rng_policy` = `per_task_seed_sequence`), and dropout uses a forked torch generator seeded from the same key, so an episode depends on (seed, iteration, slot, symbol) only. The same seed in the same environment gives bit-identical weights (checked for Reptile, first-order MAML and second-order MAML); a different seed does not.'
  - subject: Result and publication (S5, S6, M8)
    clauses:
    - fact: 'Output `<DataRoot>/TrainingArtifacts/Meta/<runId>/` (`meta_init.pt` = tensors only, loaded with `weights_only=True`, and `meta.json` schema_version 1 with config and its SHA-256, runtime, model block, blob SHA-256, data revision, tasks, skipped tasks, independence block, training curve, held-out results, notices, `verification.real_world_validation: unverified`); `adapt` writes `<DataRoot>/TrainingArtifacts/MetaAdapt/<runId>/adapt.json` (+ `adapted.onnx`). runId = `yyyyMMddTHHmmssZ_<first 8 of the config SHA-256>`; the folder is built as `<runId>.incoming` and renamed once, an existing folder is never reused, a failing run leaves nothing. Loading a run re-hashes the blob and refuses a mismatch.'
    - fact: 'The held-out block compares three conditions on the query block (meta-init unadapted, meta-init adapted, random-init adapted with the same steps): accuracy, macro-F1, majority-baseline accuracy, the difference, and multi-class log loss (a non-finite value is null). A held-out symbol with too few samples is `insufficient_data` without metric keys; nothing is filled with zero. There is no pass or fail threshold; the result is a descriptive comparison, not advice. Exit codes: 0 ok, 1 run failure (time bound, non-finite value), 2 invalid argument, 3 prerequisite.'
related_ids: [api_specification_t21_counterfactual, api_specification_t22_event_window_evaluation, api_specification_t08_training_checkpoint]
verification:
- 'StockAnalyzer.Python/training/train_meta.py --selfcheck'
```

### Attention-capable architecture and its attention sidecar (T24a, Python side)

```yaml
id: api_specification_t24_attention_heatmap
kind: api
scope: 10. AI & Infrastructure Services / Attention architecture, sidecar and consumer
source:
- 'StockAnalyzer.Python/training/attention_export.py'
- 'StockAnalyzer.Python/training/train_pytorch.py'
- 'StockAnalyzer.Python/training/checkpoints.py'
- 'StockAnalyzer.Core/Models/Training/AttentionContract.cs'
- 'StockAnalyzer.Core/Services/AttentionService.cs'
- 'StockAnalyzer.Core/Services/ModelGenerationRegistry.cs'
- 'StockAnalyzer.Python/training/run_training.py'
- 'StockAnalyzer.Core/Models/Training/TrainingJobConfig.cs'
- 'StockAnalyzer.Avalonia/ViewModels/Dialogs/TrainingWizardViewModel.cs'
- 'Tests/StockAnalyzer.Core.Tests/Assets/generate_attention_fixture.py'
definition:
  items:
  - subject: Architecture (decisions A0, A1, A3 of 2026-10-11)
    clauses:
    - fact: '`train_pytorch.py --arch attn_lstm` (opt-in; the default stays `lstm`, and `lstm` / `cnn` are unchanged, proved by identical weights, graph operators, metadata and report of fixed-seed runs before and after) is an LSTM, ONE causal multi-head self-attention layer (`--heads`, default 4, 1..16, must divide `--hidden`; refused for any other architecture) and a Linear head on the context vector of the LAST bar. The attention layer is written out (query / key / value / output projections, scaled dot product, causal mask, softmax) so the graph is plain MatMul / Softmax / Where / Trilu. `--pretrain` is refused for it. `heads` joins the native checkpoint contract and training config only when set (`checkpoints.OPTIONAL_ARCH_KEYS`), so every older contract compares byte-identically and a Resume or FineTune with another head count is refused.'
    - fact: 'The production ONNX keeps ONE float32 `output` and its metadata is unchanged (Decision 13-13=A; `onnx_meta.CONTRACT_KEYS` and `model_contract_version` do not change): it passes `verify_model_strict.py`. The attention weights are never a second output. `run_training.py` and the C# wizard do not offer the architecture yet; it is reachable through `train_pytorch.py` only.'
  - subject: Attention sidecar `<model>.onnx.attention.onnx` (A2, S9)
    clauses:
    - fact: 'An optional derived artifact beside the production file, written after the production file is final: input `input` (the same post-preprocessing tensor `[batch, window, channels]`), output `attention` float32 `[batch, heads, window, window]` (batch dynamic). It is not a registry sidecar, not part of the generation identity and has no key in the production metadata; it is rejected as a model by the strict diagnostic. Layout = query rows x key columns; the mask is the causal lower triangle (a future key has weight exactly 0), every row is a softmax (sum 1), the unit is "attention weight" (dimensionless, not a price and not a probability of the prediction). The display row of the consumer is the LAST query (the anchor) and the heads are averaged there (T24b).'
    - fact: 'Metadata (`com.stockanalyzer.attention.*`): schema_version (1), parent_sha256, window_size, heads, feature_contract_hash (`fixed_scaler.contract_hash` of the production metadata), layout (`batch_head_query_key`), mask (`causal_lower_triangular`), unit (`attention_weight`). `attention_export.check_binding` refuses a sidecar whose name is not `<model>.attention.onnx`, whose parent SHA-256 differs from the file beside it, or whose schema, layout, mask or unit is unknown; a consumer treats a missing or refused sidecar as "unsupported", never as an error. The file is built as `<name>.incoming` and renamed once; a failing export keeps an existing sidecar and leaves no temporary file. `train_pytorch.py` verifies it right after writing (torch vs onnxruntime delta below 1e-4, finite, rows sum to 1, zero above the diagonal, batch 1 and 3).'
    - fact: 'Training entry points (2026-10-11, follow-up of T24a): `attn_lstm` is selectable in the Training Wizard (PyTorch architecture list, `AttentionContract.Architecture`, a C# mirror of `attention_export.ARCH` that a test compares with the Python value and with `train_pytorch.ARCHES`) and runs through `run_training.py` unchanged apart from the sidecar: `_publish_release_bundle` publishes `<model>.onnx.attention.onnx` beside the release model exactly like the optional `.explain.json` (staged copy, `attention_export.check_binding` = name + parent SHA-256 + schema, backup and rollback, a stale sidecar of an earlier run with the same output name is retired, a sidecar bound to other model bytes is refused) and emits `ARTIFACT:attention:<path>` (ignored by the orchestrator; the registry finds the file by path). The head count is the job hyperparameter `heads` (Hyperparameters table of the wizard, default 4, must divide `hidden`). `TrainingJobConfig.Validate` and the wizard refuse `attn_lstm` with self-supervised pretraining (the trainer refuses `--pretrain` for it); no other combination is special-cased (a mixed stacking list with a `heads` hyperparameter fails at the other base trainer, which rejects `--heads`).'
    - fact: 'Registry carriage (decision A of 2026-10-11, revising S5/S9 for this one point): `ModelGenerationRegistry.StageAsync` copies `<model>.onnx.attention.onnx` into the generation folder when it exists beside the source model, exactly like the optional `.explain.json`: it is not a required sidecar, not part of the model id or the contract hash, never verified by the registry and never blocks a registration (an existing generation receives a missing file on a repeated registration). A consumer therefore reaches it as `ModelGenerationLease.ModelPath + AttentionContract.SidecarSuffix`. Proved by tests: the same model id with and without the file, the required sidecar kinds are equal, and a repeated registration adds the file.'
    - fact: 'Consumer `IAttentionService` / `AttentionService` (`IDisposable`, Core, T24b): for a request key (model id, symbol, timeframe, anchor = newest bar, data revision) it acquires the generation lease, refuses as UNSUPPORTED (never an error) an unknown generation (`no_model`), a manifest timeframe other than the request (`timeframe`), a missing sidecar or a refused one (`no_sidecar`: metadata keys not exactly `com.stockanalyzer.attention.*`, unknown schema / layout / mask / unit, `parent_sha256` not the manifest model hash, window not the model and configured window, `feature_contract_hash` not `FixedScaler.ComputeContractHash` of the production metadata, input / output name, rank, dtype or static dimension off the contract, heads outside 1..16). The input tensor is built exactly as the prediction builds it (the same read-only `internal static` builders and the same settings) from the last `window` bars; the output `[1, heads, window, window]` must be finite, every row must sum to 1 within 1e-4 and every future key must be exactly 0, otherwise the result is FAILED (present but unusable). The displayed row is the LAST query; heads are averaged; `Relative = w / max(w)`. Both the validated production context (scaler, channels, feature hash) and the sidecar ONNX `InferenceSession` runtime (`OnnxSessionOptionsFactory.CreateInferenceOptions`) are cached off the UI thread in ref-counted bounded LRU caches of `ModelExplanationLimits.MaxCachedGenerations` generations (`DisposableSessionCache<string, AttentionRuntime>`, keyed by `"{ModelId}|{ModelHash}|{sidecarPath}|{LastWriteTimeUtc.Ticks}|{Length}"`), deferring native session disposal until active callers exit. The result is an immutable `AttentionSnapshot` with the key and the window bar timestamps.'
    - fact: 'Verification: `Tests/AttentionParity.json` and `Assets/attention_fixture.onnx` (+ its sidecar) are written by `generate_attention_fixture.py` from the production Python code (`train_pytorch.export_onnx`, `attention_export.export_sidecar`); the C# service reproduces the per-head last row, the head mean and the relative values (1e-4) for three histories, through the real registry, and reads only the last window. The fixture model has seeded random weights with enlarged query / key projections (a default-initialised model attends almost uniformly).'
related_ids: [api_specification_0182, api_specification_t14_cpcv_evaluation, api_specification_t17_model_quantization, api_specification_t08_training_checkpoint]
verification:
- 'StockAnalyzer.Python/training/attention_export.py --selfcheck'
- 'StockAnalyzer.Python/training/train_pytorch.py --selfcheck'
- 'Tests/StockAnalyzer.Core.Tests/Services/AttentionServiceTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Models/Training/AttentionContractTests.cs'
```

### Multi-symbol graph model and its independent consumer (T25)

```yaml
id: api_specification_t25_graph_prediction
kind: api
scope: 10. AI & Infrastructure Services / Graph neural network over a symbol set
source:
- 'StockAnalyzer.Python/training/train_gnn.py'
- 'StockAnalyzer.Core/Models/Training/GraphContract.cs'
- 'StockAnalyzer.Core/Services/IGraphPredictionService.cs'
- 'StockAnalyzer.Core/Services/GraphPredictionService.cs'
- 'StockAnalyzer.Core/Services/GraphInputBuilder.cs'
- 'Tests/StockAnalyzer.Core.Tests/Assets/generate_graph_fixture.py'
definition:
  items:
  - subject: Request, scope and separation (decisions C1..C5, G1..G11, S1..S8, S19..S23 of 2026-10-11)
    clauses:
    - fact: 'Standalone CLI `train_gnn.py train` (torch only, no new dependency) learns ONE graph per date over a fixed symbol set (`--symbols`; the node order is the ascending sort of the names, `node_order`) and publishes a derived artifact; the C# consumer `IGraphPredictionService` / `GraphPredictionService` (Core) reads it. There is no trainer, orchestrator, wizard, ViewModel or screen (G10). The consumer shares no base class, state or helper with `IPredictionService` / `PredictionService` / `EnsemblePredictionService` and does not read their `internal static` helpers (NFR-02); it reuses only `IMLDataProcessor` (the feature transforms) and `IndicatorCalculationHelper.CalculateRollingPearsonCorrelation` (the Pearson definition). The small duplicated piece is the mode-to-processor dispatch and the channel width per mode (`GraphContract.ChannelsOf`, parity-checked).'
    - fact: 'Decision time is the close of the anchor date: the return dated t uses Close[t] and Close[t-1]; the label uses Close[t+horizon].'
    - fact: 'The graph model is not a single-symbol prediction model and cannot enter that path: its input has rank 4, its output rank 3 and its metadata lives in `com.stockanalyzer.graph.*`, so `PredictionService.ValidateModelContract` and `PredictionModelMetadata.ReadOutputContract` refuse it (fixed by a test). It carries no key of `onnx_meta.CONTRACT_KEYS`, is never registered in the model generation registry and `ModelGenerationRegistry` is unchanged. DI: one line `AddSingleton<IGraphPredictionService, GraphPredictionService>()` next to the prediction services.'
  - subject: Graph definition (G2..G6, S19, S20)
    clauses:
    - fact: 'Sample = a calendar date t that is a date of at least one node and at which at least `min_nodes` (2) nodes are valid; the calendar is the union of the node dates (a date is never invented). A node is valid at t when it has a row dated t, `window` finite rows end there and the anchor close is positive; otherwise `node_mask` is 0, its features are 0, it has no edge and it is left out of the loss. Features are the per-window transform of the single-symbol trainer (`dataset.get_transform`, proved equal to `dataset.build_dataset` for every mode of `FEATURE_MODES`; composed features are not supported); labels are `dataset.make_label` per node (a node without a future close has label -1 and is left out of the loss). Only rows dated at or before t are read (proved by changing every later price).'
    - fact: 'Edges (S19/S20): the return of a node is `ln(close[row] / close[row - 1])` of ITS OWN two consecutive rows, dated by the later row; a calendar date the node does not have, a first row, or a non-positive close is a missing value, and nothing is carried forward (the 30-day carry of `ComparisonDataAligner` is a display rule and is not used). For a pair, the Pearson correlation of the two return columns over the last `corr_window` (60) calendar dates ending at t has the semantics of `CalculateRollingPearsonCorrelation`: ONE missing value in the window, a constant column (zero variance) or a window that starts before the calendar gives no edge. An edge exists when `|rho| >= edge_threshold` (0.5) and weighs `|rho|` (float32, symmetric, zero diagonal); the sign is dropped so degrees stay positive. The returns are computed in double and handed to the existing decimal function.'
  - subject: Model and training (G5, G7, G11)
    clauses:
    - fact: 'Model: the shared `LstmClassifier.encode_sequence` last hidden state per node (hidden 32, 2 layers), two dense GCN layers (ReLU, dropout 0.1) over `D^-1/2 (A + I) D^-1/2`, a per-node Linear(3); softmax at export. The normalization is inside the model: the raw adjacency is masked to valid pairs, its diagonal is replaced by the self loop (1 for a valid node), a masked node has an all-zero row and column, so it neither sends nor receives (proved: changing a masked node does not change the valid outputs). Loss = cross entropy over the labeled valid positions (no class weights, no label-free batch).'
    - fact: 'Split (G7): the last fold of `dataset.walk_forward_split_indexed` over the sample dates, then the purge gap enforced in calendar positions: every validation date is more than `gap` positions after the last training date. The gap is `dataset.resolve_purge_gap(max(window, corr_window + 1), horizon)`: the longest lookback of a sample (the correlation reads `corr_window + 1` prices) replaces the single-symbol window in the existing rule, so the information intervals stay disjoint; `--gap` overrides it and the document records `gap_basis`. AdamW, 30 epochs, 16 dates per batch, lr 0.001, weight decay 0.0001, seed 42; the weights of the LAST epoch are kept (no selection on the validation data). Shuffling uses `SeedSequence(seed, spawn_key=(0, epoch))`; the same seed in the same environment gives identical weights.'
    - fact: 'Numbers (S2/S3): the hyperparameters are command-line options with named defaults that have NO empirical basis (`thresholds_basis`: `planning_default_uncalibrated`, `user_supplied` once one is changed). Safety bounds are `train_gnn.Limits` and the C# `GraphLimits` (nodes 64, window and correlation window 1024, tensor bytes 512 MiB); training-only caps (epochs, batch, hidden) exist in Python only. The run duration is `--max-seconds` / `SA_GN_MAX_SECONDS` (hard 1..86400, standard 60..7200). `--oos-tail-days` (>= 1) is mandatory and the tail is never read; synthetic data and non-daily timeframes are refused (exit 3). Exit codes: 0 ok, 1 run failure, 2 invalid argument, 3 prerequisite.'
    - fact: 'Epoch selection (DEC-3): `--select-best {last,val_loss}`, default `val_loss`. `val_loss` loads the weights of the epoch with the smallest finite validation loss (`select_best_epoch`: strictly smaller, a tie keeps the earlier epoch) after the last epoch; `last` keeps the weights of the final epoch. When `val_loss` is requested but no epoch has a finite validation loss, the last epoch is kept and `training.selection_fallback` is `no_validation_loss`. `graph.json` records under `training`: `selection_metric` (`val_loss` or `last_epoch`), `best_epoch` (1-based, null when no epoch had a loss), `final_epoch` (= `epochs`), `validation_used_for_selection` (true only when the best weights were loaded), and `config.select_best`. The `validation` report is evaluated AFTER the selected weights are loaded; the validation metrics of a run with `validation_used_for_selection = true` are optimistic (the same dates chose the epoch), and that run lists the notice `validation_metrics_used_for_selection`. `GraphContract`, the ONNX metadata and `Tests/GraphParity.json` are unchanged (the weights differ, the contract does not).'
  - subject: Artifact and ONNX contract (G8, S5, S6, S22)
    clauses:
    - fact: 'Output `<DataRoot>/TrainingArtifacts/Graph/<runId>/graph.onnx` + `graph.json` (schema_version 1, kind `Graph`, `model.sha256`, `contract` = the ONNX metadata, `node_order`, config and its SHA-256, data revision, split, curve, validation report with the majority-class accuracy, `oos_consumed: false`, `verification.real_world_validation: unverified`), built as `<runId>.incoming` and renamed once; a failing run leaves nothing. ONNX: inputs `node_features [B,N,W,C]`, `adjacency [B,N,N]`, `node_mask [B,N]` (float32), output `output [B,N,3]` (softmax probabilities, class order Up, Down, Neutral); batch dynamic, N fixed. Metadata `com.stockanalyzer.graph.*`: contract_version (1), node_order (JSON array), window, horizon, corr_window, edge_threshold, min_nodes, feature_mode, channels, class_order, timeframe.'
  - subject: Consumer behavior (S21..S23)
    clauses:
    - fact: '`LoadAsync(runDirectory)` reads an explicit folder (nothing is stored in settings) and refuses (InvalidDataException) a model whose SHA-256 differs from `graph.json`, whose graph metadata keys are not exactly the contract or differ from `graph.json`, whose node order is not strictly ascending, whose values are out of range, whose input / output names, rank, dtype or static dimensions differ from the contract, or whose tensor would exceed `GraphLimits.MaxTensorBytes`; a missing file is a FileNotFoundException. A refused replacement leaves the loaded model serving.'
    - fact: '`PredictAsync(histories, asOf)` takes symbol -> daily `CandleData` (decimal, strictly increasing dates). A symbol that is not a node (exact, case-sensitive) is refused; a node without data, without a row on the as-of date or without a full window is masked; fewer valid nodes than `min_nodes`, a non-chronological history, no data, an as-of date no node has, a model not loaded, or a non-distribution output is an `Unavailable` result with a stable reason (`GraphUnavailableReason`), never a zero prediction. Cancellation throws and a late success after cancellation is not delivered. `Dispose` retires the model; a running inference finishes first and releases the native session last. Input history lists are copied before use.'
    - fact: 'Verification: `Tests/GraphParity.json` and `Tests/StockAnalyzer.Core.Tests/Assets/graph_fixture/` are written by `generate_graph_fixture.py` from the production Python code. The C# builder reproduces the Python mask, adjacency (1e-6) and features (1e-5, all five modes) for 11 histories (missing date, zero close, constant window, short history, absent node, no row on the as-of date, independent node, short calendar, a date no node has), and the service reproduces the model output (1e-4). The fixture model is a seeded random model (a model trained on random walks collapses to a constant and would make the parity check blind); no edge weight of any case lies within 1e-3 of the threshold.'
related_ids: [api_specification_t23_meta_learning, api_specification_t14_cpcv_evaluation, api_specification_0104, api_specification_0199]
verification:
- 'StockAnalyzer.Python/training/train_gnn.py --selfcheck'
- 'Tests/StockAnalyzer.Core.Tests/Models/Training/GraphContractTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/GraphPredictionServiceTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ServiceCollectionExtensionsTests.cs'
```

### Strict ONNX training diagnostic

```yaml
id: api_specification_0182
kind: api
scope: 10. AI & Infrastructure Services / Strict ONNX training diagnostic
definition:
  - subject: StockAnalyzer.Python/training/verify_model_strict.py
    value: Additive command; the older verify_model.py entry point and behavior remain unchanged.
  - subject: CLI and result
    value: --model and --data-dir are required. A valid diagnostic exits 0, contract/data/runtime failure exits 1, and CLI syntax failure exits 2.
  - subject: Graph and metadata
    value: Exactly one float32 input named input, rank 3 [batch,W,C], and one float32 output named output, rank 2 [batch,3] for classification or [batch,1] for regression. Batch is dynamic or fixed 1; W and C are positive static integers. All onnx_meta.CONTRACT_KEYS and the current model_contract_version are required. Metadata-free older models fail this strict diagnostic.
  - subject: Composed FeatureSpec
    value: --feature-spec is an independent expected JSON value and is required for composed_features; Indicator channels additionally require --indicator-channel-export-paths for every loaded symbol. These flags are rejected for fixed modes. The embedded and expected specs must agree when only insignificant JSON whitespace is ignored; object member order, channel-array order, and token spelling remain significant. Graph C, metadata channels, and spec channel count must agree.
  - subject: Indicator enum distribution
    value: IndicatorType.cs is the canonical name set and is linked into the published Python training/contracts directory by the Avalonia project. Strict FeatureSpec validation reads this packaged resource in deployed layouts and the canonical Core source in development. All enum members, including a final member without a trailing comma, are accepted by name; unknown names fail.
  - subject: Data and inference
    value: Build actual samples through dataset.load_parquet_dir(return_dates=True) and dataset.build_dataset_multi using embedded W, horizon, mode, target and any indicator export paths. Zero samples and nonfinite float32 inputs or outputs fail. Classification output uses dataset.CLASS_LABELS order, probability bounds with EQUIV_ATOL, and row-sum absolute error at most SOFTMAX_SUM_TOL. Regression output is a finite dimensionless forward log-return and receives no probability checks. Dynamic batch compares the first min(32,N) samples in a batch and singly, requiring maximum absolute difference below EQUIV_ATOL; fixed batch=1 reports N/A.
  - subject: Scope
    value: A PASS establishes checked structural and runtime consistency only; prediction accuracy, market causality and C# loader success are outside this diagnostic.
```

### Composed-feature LightGBM / TensorFlow classification training

```yaml
id: api_specification_0183
kind: api
scope: 10. AI & Infrastructure Services / Composed-feature classification training
definition:
  - subject: Entry points
    value: StockAnalyzer.Python/training/train_lightgbm.py and train_tensorflow.py accept composed_features with --feature-spec and optional --indicator-channel-export-paths. The latter is required when the spec contains an Indicator channel. Both trainers remain classification-only; --target-type regression is rejected by their CLI. The fixed five modes retain their original training/export path and do not stamp feature_spec metadata.
  - subject: Shared composed input
    value: composed_training.prepare validates the FeatureSpec through feature_spec_strict, loads one symbol/date set with dataset.load_parquet_dir(return_dates=True), and passes that same set, spec, export map, W/H, threshold, splits and gap to dataset.split_symbols_chronological and train_val_date_ranges. Price-only, Indicator-only and mixed specs preserve channel order. Indicator export date, file and column checks and warmup exclusion are owned by dataset; missing values are not filled. Each symbol's candidate samples and the cumulative retained last-fold train plus validation samples are checked against MaxSamples before pooling or fitting; no truncation occurs.
  - subject: Tensor and model contract
    value: X is float32 [N,W,C] with C from dataset.feature_channels(composed_features,spec). LightGBM flattens in bar-major order to [N,W*C] internally and restores the ONNX external input [N,W,C] through its Reshape wrapper. TensorFlow receives [N,W,C] directly. Both export classification output [N,3] in Up,Down,Neutral order, stamp the supplied FeatureSpec JSON only for composed mode, and retain their existing classification model/loss/seed/opset defaults.
  - subject: Validation and publication
    value: Empty train or validation splits and nonfinite composed tensors fail before export. A composed model and metrics are staged beside the requested output; graph/metadata/probabilities and native-versus-ONNX Runtime predictions on validation samples must pass before final files are replaced. The maximum absolute native/ORT difference must be below the trainer's ONNX_ATOL. Failure before publication preserves an existing final model. --no-verify is unavailable for composed mode.
```

### Reinforcement Learning Model Archive Service (IRlModelArchiveService)

```yaml
id: api_specification_0202
kind: api
scope: 10. AI & Infrastructure Services / Reinforcement Learning Model Archive Service
definition:
  - subject: Service Contract
    value: 'IRlModelArchiveService and RlModelArchiveService are declared in StockAnalyzer.Core/Services/ReinforcementLearning/RlModelArchiveService.cs (there is no separate interface file). The service defines ExportCheckpointArchiveAsync(checkpointDirectory, destinationZipPath, ct), ExportGenerationArchiveAsync(generationDirectory, destinationZipPath, ct) and ImportArchiveAsync(sourceZipPath, destinationDirectory, ct) returning RlArchiveImportResult(Success, ArchiveKind, Id, TargetDirectory, FileCount, Error, Reason = None, ReasonArgument = null). Error is the technical English text (logs, tool output); Reason (RlArchiveImportFailure: None, Other, NotFound, InvalidManifestId, PathEscape, MissingFileHashes, EntryNotListed, ManifestEntryMissing, EntryCollision, HashMismatch, TooManyEntries, EntryTooLarge) and ReasonArgument (the entry key, the manifest Id or the entry limit) let a caller show the refusal in its own language; the RL window maps them to the locale keys Rl.Archive.Failure.<Reason>. The archive kinds are the public constants RlModelArchiveService.CheckpointKind ("Checkpoint") and RlModelArchiveService.GenerationKind ("Generation").'
  - subject: Archive Manifest & Structure
    value: 'Archive root contains archive_manifest.json (RlArchiveManifest: SchemaVersion = 1, ArchiveKind, Id = directory name of the archived folder, CreatedUtc, Metadata, FileHashes) and every file of the archived directory as an entry named by its relative path with "/" separators (no checkpoints/ wrapper). Export records the SHA-256 (lower-case hex, ContentHash.OfFile) of every archived file in FileHashes. A checkpoint archive holds the files of checkpoints/<checkpointId> only (a backup, not the run folder needed to resume); a generation archive holds every file of the registered generation directory (the required RL artifact files and manifest.json), with Id = the model id.'
  - subject: Security & Integrity Constraints
    value: 'Zip Slip Prevention: extraction destination paths are strictly validated against directory traversal (CWE-22). The extraction directory prefix enforces a trailing directory separator (safeTargetPrefix = fullTargetDir.EndsWith(Path.DirectorySeparatorChar) ? fullTargetDir : fullTargetDir + Path.DirectorySeparatorChar) before testing destPath.StartsWith(safeTargetPrefix), preventing adjacent directory attacks. The manifest Id must be a plain file name (PlainFileName.IsValid) and stay inside the destination. Atomic Export: Export writes to a temporary file (<dest>.<guid>.tmp) first, completely flushing the zip archive before committing via File.Move(tempPath, destPath, overwrite: true).'
  - subject: Import Verification
    value: 'ImportArchiveAsync checks in this order: (1) Zip Slip and manifest Id validation; (2) an archive without archive_manifest.json is imported as ArchiveKind "Generic" with no checksum verification, but its entries go through the same entry-path checks, collision check (6a), staged publish with rollback (7) and cleanup (8) as a verified archive (steps (3)-(5) and the SHA-256 comparison of (6) do not apply, since nothing is listed; two entries naming the same file fail with reason EntryCollision); (3) a manifest with FileHashes null fails with "Archive manifest has no file hashes."; (4) a payload entry not listed in FileHashes fails with "Archive entry ''<key>'' is not listed in the manifest."; (5) a FileHashes key without an entry fails with "Archive manifest lists ''<key>'' but the archive does not contain it."; (6) each entry is extracted into a private staging folder <targetDir>/.import-<guid> and its ContentHash.OfFile must equal FileHashes[key] (hex compared ignoring case), else "Archive entry ''<key>'' failed SHA-256 verification."; (6a) two entries that resolve to the same file (the same name twice, or names that differ only by case on a case-insensitive file system) fail with "Archive entry ''<key>'' collides with another entry of the archive." before anything is extracted; (7) only when every entry matches, the staged files are published: an existing file is replaced with File.Replace (backup kept in the staging folder), a new one is moved, and a failure part-way restores every file already published (replaced files get their previous content back, new files are deleted); (8) on any failure the staging folder is deleted, no new file is left in the target directory and FileCount = 0; cancellation propagates after the same cleanup. The entry key is FullName with "\" replaced by "/", compared ordinally. An empty archive with empty FileHashes succeeds with FileCount = 0. A failure is returned as Success = false with Error text (it is not thrown). The manifest travels inside the same zip, so this verification detects corruption and accidental damage, not deliberate tampering (an attacker who edits a file can edit its hash).'
  - subject: Extraction Limits
    value: 'Before anything is extracted (with or without a manifest) the payload entries (everything except archive_manifest.json) are checked against RlArchiveLimits (RlModelArchiveService constructor argument; code constants, not settings): at most MaxEntries entries ("Archive holds more than <n> entries.", reason TooManyEntries) and each entry at most MaxEntryBytes uncompressed ("Archive entry ''<key>'' exceeds the size limit of <n> bytes.", reason EntryTooLarge). RlArchiveLimits.Default is MaxEntryBytes = RlContract.BufferByteLimit (the largest file an RL run captures) and MaxEntries = ModelGenerationRegistry.MaxRlGenerationFileCount + 1 (every file a generation can have plus its manifest.json); the total therefore cannot exceed MaxEntries x MaxEntryBytes. The bytes actually written are counted too (the declared size of a zip can be false) and a partly written file is deleted. The limits apply to every archive kind, and to the unverified "Generic" import.'
  - subject: Model Registration from an Archive (GUI)
    value: 'The Reinforcement Learning window exports the selected generation (Export Model: the files of the registered generation directory read under an AcquireRl lease) and imports a generation archive (Import Model: ImportArchiveAsync into a temporary extraction folder, accepted only for ArchiveKind "Generation", then IRlModelGenerationRegistry.RegisterRlAsync(extractedDirectory); the temporary folder is always deleted). Registration never activates the model; the registry applies its own checks (a continuous generation whose frozen direction dependency is not in the registry is rejected and the registry message is shown). The window has no checkpoint import: a checkpoint archive is a backup only, because resuming needs the run folder, the registry root recorded in owned_run.json and the matching dependency identity.'
related_ids: [sa_architecture_rules_0004]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/RlModelArchiveAndMetricsTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/RlArchiveAndMetricsUiTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/RlGenerationArchiveUiTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/RlGuiWiringSourceGuardTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/RlGenerationArchiveRoundTripTests.cs'
```

### Reinforcement Learning Model Removal and Run Expiry (IRlModelGenerationRegistry)

```yaml
id: api_specification_0209
kind: api
scope: 10. AI & Infrastructure Services / Reinforcement Learning Model Removal and Run Expiry
definition:
  - subject: Work-folder query
    value: '`IRlModelGenerationRegistry.RlModelIdsWithoutWorkFolder()` returns an `IReadOnlySet<string>` of registered model ids whose work folder (`<Data>/TrainingArtifacts/RL/<run_id>`, the run id read from its own `job.json`, format N) no longer exists. A registered generation is a self-contained copy and stays usable. An id is never listed without evidence: the set is empty when the RL artifact roots are not configured, and an id whose job file is unreadable or has no run id is omitted. The interface default member returns an empty set. The lists of the RL window and of Tools > Model Execution > Reinforcement Learning Playback mark a listed id with `Rl.Ui.NoWorkFolder` (`RlUiDisplay.ModelLabel`).'
  - subject: Owner removal
    value: '`RemoveRlGenerationAsync(modelId, ct)` returns `RlGenerationRemoval(bool Removed, ImmutableArray<string> Reasons)`; it removes one registered generation whose work folder is gone and deletes nothing otherwise. Refused with the retention reason names in `Reasons`: an unknown id (`UnknownOwner`); any reason other than the overridden ones (for example `Dependency` for a direction referenced by a continuous-policy model, `Lease` for a model in use, `UnverifiedPointers`); `WorkFolderPresent` when the work folder exists or cannot be determined (the retention cleanup deletes those). The overridden reasons are the retention policy (`Newest`, `NotExpired`, `SettingsIncomplete`) and the pointer references (`Active`, `Rollback`, `Backup`), because the owner decides the removal.'
  - subject: Pointer handling of the removal
    value: 'Before the folder is retired, every reference to the generation is released: the current pointer (an active reference becomes no active model) and its recovery copy `.bak`, so that no pointer names a missing generation at any time. The restore action is captured before the first write. When the removal fails before the generation folder is moved (for example an open file blocks the move), the current pointer and the recovery copy are written back as they were; once the folder is moved the removal stands. The folder is retired by same-volume rename behind an external deletion ticket, the routine the reviewed cleanup uses (`RetireAndDeleteArtifact`).'
  - subject: Expiry of a run without a terminal state
    value: 'A run folder whose descriptor state is `Running` and that has neither `Lease` nor `Resumable` protection is classified as a failed run. It carries `NotExpired` while `now - newest file write time in the folder <= FailedRetentionDays`, then becomes a candidate (`ExpiredFailure`) of the reviewed cleanup (`PreviewRlArtifacts`, `CleanupRlArtifactsAsync`); nothing is deleted without that review. `RlArtifactRetentionReason.Interrupted` stays in the enum as a public member and is no longer produced. `WorkFolderPresent` is the reason added for the owner removal.'
  - subject: Run phases
    value: '`RlTrainingPhases` (`Source`, `Environment`, `Baselines`) are the `RlTrainingProgress.State` values `RlTrainingService` reports before the worker states: `Environment` before the execution environment is recorded and, for a resumable run, again before the trainer starts ("Verifying the recorded execution environment"). The RL window shows `Rl.State.<phase>` for them (the `Environment` wording says it can take a few minutes) and the raw message for any other state. Portfolio RL reports `Scaler`, `Dependencies` and `Evaluating` with English messages; its environment record is not strict and takes well under a second.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/RlArtifactManagementTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/RlModelWithoutWorkFolderTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/RlProgressPhaseTests.cs'
```

### Reinforcement Learning Result Header (measured values)

```yaml
id: api_specification_0203
kind: api
scope: 10. AI & Infrastructure Services / Reinforcement Learning Result Header
definition:
  - subject: Removed contract
    value: 'RlRiskMetrics (record and Compute, with a proxy Sharpe Ratio and Profit Factor) was removed on 2026-10-14 (owner decision Q5): the RL window header no longer shows simulated or proxy numbers (owner decision D1), and nothing in the product called it. A future caller that has measured per-trade PnL must define its own contract and specification; none exists now. Sharpe Ratio and Profit Factor are not shown anywhere in the RL window.'
  - subject: Presentation Integration
    value: 'RlTrainingDialogViewModel shows two pills and one scope text in the header of RlTrainingWindow.axaml, only MEASURED values of the selected generation (nothing is shown during training, before a generation is selected, or before its saved evaluation is read). The values come from RlMeasuredEvaluation (StockAnalyzer.Core/Services/ReinforcementLearning/RlMeasuredEvaluation.cs), which RlDialogDataService.LoadBlocksAsync builds from the saved evaluation file: the episodes of oos_episodes (the final evaluation, never used for selection) or, when that list is empty, of validation_episodes. MeanReturn is mean_return and WorstMaximumDrawdown is worst_maximum_drawdown of RlEvaluation.Aggregate over those episodes (mean of the per-episode terminal_return; maximum of the per-episode maximum_drawdown); MinReturn is the lowest per-episode terminal_return and PositiveEpisodes the number of episodes with terminal_return > 0 (a return of exactly 0 is not positive); no other formula. Pills: Rl.RiskMetrics.Return (label "Mean return") formatted {0:+0.00%;-0.00%;0.00%} and Rl.RiskMetrics.MaxDrawdown (label "Worst-episode MaxDD") formatted {0:0.00%} (invariant culture); the scope text Rl.RiskMetrics.Scope ("{0}, {1} episodes ({2} positive, worst episode {3})") names the partition (Rl.RiskMetrics.Scope.Final or Rl.RiskMetrics.Scope.Validation), the episode count, the positive-episode count and the lowest episode return (same format as the mean return pill). No median, standard deviation, percentile, geometric mean or annualised figure is shown. HasRiskMetrics is true exactly when RlTrainingDialogViewModel.Measured is not null; selecting another generation clears it until that generation''s evaluation is read.'
related_ids: [sa_architecture_rules_0001]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/RlMeasuredEvaluationTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/RlExternalReplayTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/RlMeasuredMetricsTests.cs'
```

### Reinforcement Learning Replay on Another Ticker or Date (external replay)

```yaml
id: api_specification_0204
kind: api
scope: 10. AI & Infrastructure Services / Reinforcement Learning External Replay
definition:
  - subject: Entry points
    value: 'IQValueService.ReplayExternalAsync(RlExternalReplayRequest(ModelId, Symbol, AnchorDate, DecisionCount, PolicyId), ct) returns RlExternalReplayResult(Snapshot, RequestedAnchorDate, ResolvedAnchorDate) (StockAnalyzer.Core/Services/ReinforcementLearning/QValueService.cs). The interface member has a default implementation that throws NotSupportedException, so existing implementers compile unchanged. RlDialogDataService adds ReplayExternalAsync, GetAnchorRangeAsync(modelId, symbol, ct) -> RlAnchorRange(EarliestAnchor, LatestAnchor) and LoadSourceInfoAsync(modelId, ct) -> RlSourceInfo(Symbol, PeriodStartInclusive, PeriodEndExclusive, FirstBar, LastBar). The existing Replay and Infer are unchanged.'
  - subject: Episode and anchor
    value: 'The replay runs a 192-bar episode (RlContract.SupportLength = WindowLength 64 + EpisodeHorizon 128) cut from the ticker''s stored Daily bars. The anchor date is the date of the 64th bar (the last bar the agent sees at decision 0); DecisionCount (0 to 127) is the number of decisions already taken from a flat account with the generation''s saved costs, exactly like a training episode. The anchor date is resolved with ChartAnchorDateResolver (exact trading day, else the nearest earlier day, else the nearest later day); the result always carries both the requested and the resolved date.'
  - subject: Limits
    value: 'Only completed bars are used (strictly before the current exchange date). The earliest anchor is the 64th stored bar and the latest anchor is the bar 128 bars before the last completed bar, so the newest 128 completed days of a ticker can never be an anchor. Rejections are RlExternalReplayException with Reason NotEnoughHistory (fewer than 192 bars), NotEnoughBarsBefore (EarliestAnchor), NotEnoughBarsAfter (LatestAnchor), NoLocalData, ContinuousNotSupported, PolicyNotAvailable or SourceUnavailable (not an equity, unreadable or inconsistent stored bars). The trading calendar is read without the training row ceiling (no price is read for it).'
  - subject: Policies
    value: 'RlReplayPolicies.For(generation) (the generation target, Hold, BuyHold, Sma, Random); continuous (PPO) generations are rejected with ContinuousNotSupported. The SMA signals are computed from the 192 bars of the window (RlBaselinePolicies.CreateSmaSignals(ImmutableArray<CandleData>)); they equal the full-history signals because the signal at bar j reads only the closes j-60..j and 63 bars precede the first decision bar.'
  - subject: Scope and range labels
    value: 'RlQSnapshot gains ReplayScope (RlReplayScope; TrainingSource for every segment replay) and ScalerFindings (RlScalerRangeFinding per channel whose raw rows leave the minimum/maximum stored in the generation''s FixedScaler; no invented threshold). Range rule per policy: for the generation''s own target the rows are every bar the agent observed from decision 0 to the shown decision (episode bars [0, DecisionCount + 64), because its account path depends on all of those windows); for Hold, BuyHold, Sma and Random only the shown window is checked (their account path does not depend on the model). RlScalerRangeCheck.Find accepts one window or any whole number of rows of at least one window. RlReplayScopeClassifier.Classify compares the symbol (trimmed, case-insensitive) and the episode dates with the generation''s source period [PeriodStartInclusive, PeriodEndExclusive), which contains the training, validation and final-evaluation partitions; the same-ticker labels name this source period, not "training data". RlQSnapshot.OverlappingParts (RlSourceParts flags Train, Validation, FinalEvaluation; None for another ticker or a window outside the source period) names which parts of the source period the window overlaps: RlReplayScopeClassifier.OverlappingParts with Train = [source start, validation start), Validation = [validation start, final-evaluation start) including the 64 history bars of its first block, FinalEvaluation = [final-evaluation start, source end), where the two starts are the dates of bars floor(3N/5) and floor(4N/5) of the agent''s N source bars (RlPartitionCuts.Ratio, the single owner of that formula, also used by RlSourceSnapshot.BuildCatalog and RlPanelCatalogBuilder); a part is overlapped when any date of the 192-bar episode lies inside it. The Disclosure of an external snapshot ends with " ExternalWindow=true.". ReplayExternalAsync additionally rejects a generation whose ContractHash differs from RlContract.ContractHash (InvalidDataException, before any file is read; defence in depth, the registry already filters such generations).'
  - subject: Data continuity findings
    value: 'RlQSnapshot.ContinuityFindings (RlContinuityFinding(Kind, Observed, TrainedMaximum, Date); empty for every segment replay) reports bars the replay has shown that are unlike the agent''s own training bars, with no invented threshold: RlDataContinuity.Measure gives the largest calendar-day gap between consecutive bars (CalendarGap) and the largest absolute close-to-close change as a fraction of the previous close (CloseChange; a previous close that is not positive contributes none), each with the date of the later bar. The agent''s reference is its train part [0, floor(3N/5)) of the verified source bars; the shown bars are episode bars [0, DecisionCount + 64), i.e. only what the account has seen up to the shown decision, never a later bar of the episode. A finding exists for a kind only when the shown value is strictly larger than the trained value (same principle as the scaler range). The stored local bars carry no verified corporate-action or missing-day information, so the text says "unlike the agent''s training data" and never "split" or "missing day".'
  - subject: Phase timings
    value: 'QValueService.ReplayExternalAsync measures its phases with RlReplayTimings (internal; Stopwatch timestamps) and logs ONE Debug entry through the injected ILogger: "RL external replay timings: rows, rawBytes, captureMs, calendarMs, episodeMs, modelLoadMs, steppingMs, steps, inferenceMs, totalMs, scope, findings". The calendar row count and the size of the captured raw.parquet come from RlExternalEpisodeFactory.PrepareAsync. No ticker text is logged, there is no setting and no telemetry; a logger that throws is ignored and never changes or fails a replay. Purpose: numbers for a later cache decision and for a benchmark on very long histories.'
  - subject: One capture per call
    value: 'RlExternalEpisodeFactory.PrepareAsync captures the ticker''s Daily and Metadata files ONCE (RlLocalSourceFiles.CaptureAsync, hash-verified) into the call''s private episode folder. The calendar, the resolved anchor, the exchange date (taken from the instant immediately before the capture) and the episode bars are all read from that one copy through RlLocalSnapshotFactory.WriteSourceFilesFromCaptureAsync, so a stored file that changes during the call cannot make them disagree. ReadAnchorRangeAsync captures once into its own folder. WriteSourceFilesAsync (training and panel snapshots) keeps its behaviour: it captures and then calls the same method.'
  - subject: Temporary files
    value: 'Each call uses a private directory Data\RlReplay\<guid> that holds a .lock file open without sharing and is deleted when the call ends (a failed delete is logged, never thrown). The first use of a data root sweeps directories whose lock can be opened exclusively; a directory still locked by another running instance is skipped. A directory WITHOUT a .lock file is removed only when its creation time is older than RlReplayWorkspaceLimits.LocklessFolderMinimumAge (24 hours; a code contract, not a setting and not part of RlContract); a younger one is never removed.'
related_ids: [api_specification_0203]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/RlExternalReplayTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/RlExternalEpisodeFactoryTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/RlExternalWindowEquivalenceTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/RlReplayScopeClassifierTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/RlScalerRangeCheckTests.cs'
```

### Sandboxed Ephemeral Execution and Delayed Artifact Promotion

```yaml
id: api_specification_0220
kind: api
scope: 10. AI & Infrastructure Services / Sandboxed Ephemeral Execution and Delayed Artifact Promotion
definition:
  items:
  - subject: ISandboxedExecutionGateway
    clauses:
    - fact: '`ISandboxedExecutionGateway` (`StockAnalyzer.Core.Execution`, implementation `SandboxedExecutionGateway`): Provides sandboxed execution of supervised training, single-asset RL smoke runs, and multi-asset portfolio RL smoke runs under isolated security, execution policy, and resource controls.'
    - fact: 'Methods: `StartTrainingAsync`, `StartRlTrainingAsync`, `StartPortfolioRlTrainingAsync`, `GetStatus`, `ListJobs`, `Cancel`, `FindArtifact`, `LeaseArtifact`, `LeaseRegisteredModel`.'
    - fact: '`ListJobs`: returns `IReadOnlyList<TrainingJobSummary>` of all session-tracked jobs sorted newest first, bounded to `ExecutionLimits.MaxTrackedJobs` (64), without exposing model internals or request bodies.'
    - fact: '`StartPortfolioRlTrainingAsync`: initiates discrete smoke run of Portfolio RL across 2 to 100 tickers with pure decimal multi-block compound returns (PolicyCompoundReturn, CashCompoundReturn, EqualBuyHoldCompoundReturn, EqualDailyRebalancedCompoundReturn).'
  - subject: EphemeralExecutionPolicy
    clauses:
    - fact: '`EphemeralExecutionPolicy` (`StockAnalyzer.Core.Execution`): Decouples MCP fixed contracts from GUI sandboxed execution.'
    - fact: '`GuiEquivalent`: permissive full-capability policy (`EnforceMcpFixedValues = false`, `AllowFixedScaler = true`, `AllowCalibration = true`, `AllowCpcv = true`, `AllowEnsemble = true`, `AllowNonFreshInitialization = true`, no timeframe/feature mode restrictions) allowing direct alignment with GUI Training Wizard parameters and chart features.'
    - fact: '`McpFixed`: baseline MCP profile enforcing `EphemeralFixedValues.Current` while permitting opt-in scaling (`AllowFixedScaler = true`), calibration (`AllowCalibration = true`), and CPCV (`AllowCpcv = true`).'
  - subject: OnnxArtifactStorageMode
    clauses:
    - fact: '`OnnxArtifactStorageMode` (`StockAnalyzer.Core.Models.Training`): `Artifacts` (persisted directly to `<DataRoot>/TrainingArtifacts/` for TW, RL, and RLPortfolio, and recorded/registered) vs `Temp` (ephemeral output in private sandbox directory, omitted from persistent model registration and candidate sets until explicitly deployed).'
  - subject: EphemeralPredictionModel Dynamic Parameter Warmup
    clauses:
    - fact: '`EphemeralPredictionModel.Open`: dynamically extracts indicator warmup and lag requirements directly from `FeatureSpec` channels using `FeatureChannelConverter.ResolveParameterObject` and `CoreIndicatorParameterBase.GetRequiredWarmupBars()` (fallback to reflection `WarmupBars`/`Period` properties or registry default instances).'
related_ids: [sa_architecture_rules_0001, project_structure_root]
verification:
- 'Tests/StockAnalyzer.Core.Tests/Execution/EphemeralPredictionModelTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Execution/EphemeralPredictionModelGuiEquivalentTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/ModelDeploymentServiceTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/ExperimentLogServiceTests.cs'
```

### Domain Models

```yaml
id: api_specification_0090
kind: api
scope: 11. Portfolio Management / Domain Models
definition:
  items:
  - subject: Transaction
    value: Trade record (Symbol, Qty, Price, Type, Time).
  - subject: Position
    value: Holding status (Symbol, Qty, AverageCost, Valuation).
  - subject: Position cost basis
    clauses:
    - fact: '`Position.GetCostBasis()` returns `Quantity` x `AverageCostPerUnit` (decimal, in the currency of `AverageCost`). It is a method, not a property, so the serialized shape of the record is unchanged.'
  - subject: ClosedPosition
    clauses:
    - fact: '`ClosedPosition` (`StockAnalyzer.Core.Models.Portfolio`) carries optional trailing `Guid? EntryTransactionId` and `Guid? ExitTransactionId` (default `null`). `PortfolioManager.ProcessTransactions` assigns deterministic `Id = SHA-256(exitId || entryId || k)[0..16]` (`NextClosedPositionId`, `k` counting prior closed positions emitted for the same `(exitId, entryId)` pair in the rebuild, 36-byte little-endian input via `stackalloc`), so repeated rebuilds of the same ledger yield identical ids.'
  - subject: Portfolio
    value: Aggregated net worth, PnL, cash balance.
  - subject: Transaction classification and display helpers
    clauses:
    - fact: '`TransactionTypeExtensions.IsCashFlow(this TransactionType)` (`StockAnalyzer.Core.Models.Portfolio`): true for `Deposit` and `Withdrawal`, false for every trade type and for a value that is no member of the enum. It is the one definition of "cash flow" used by the portfolio view model and the transaction dialog.'
    - fact: '`TransactionCashEffect.GetSettlementAmount(Transaction)` returns the signed cash effect in the currency of `Transaction.Price`, mirroring `PortfolioManager.ProcessTransactions` (Deposit +CashAmount; Withdrawal -CashAmount; Long and ExitShort -(Quantity x Price + Commission); ExitLong and Short +(Quantity x Price - Commission)); null for an undefined type, never throws for a transaction (null argument throws `ArgumentNullException`). Display use only; the engine does not call it.'
    - fact: '`PortfolioInputLimits` (`StockAnalyzer.Core.Models.Portfolio`) is the safety-bound contract of the transaction dialog: `MinTradeQuantity` 0.000001, `MinCashAmount` 0.01, `MinExchangeRate` 0.000001, `MinNonNegativeAmount` 0 (decimal constants). Behavior and display are owned by SA_UI_INTERACTION section 63.'
```

### Persistence Engine

```yaml
id: api_specification_0091
kind: api
scope: 11. Portfolio Management / Persistence Engine
definition:
  items:
  - subject: IPortfolioManager
    clauses:
    - fact: 'Position average cost is a weighted average over the buys. An exit books realized PnL from the FIFO lots (an exit that names `RelatedTransactionId` takes that lot first). What the average cost of the quantity that stays open becomes depends on `CostBasisMethod` (`StockAnalyzer.Core.Models.Portfolio`): `LegacyAveragePreserve` = 0 keeps the average from before the exit; `FifoRemainingLots` = 1 recalculates it as sum(remaining quantity x lot `Price.Amount`) / sum(remaining quantity) over the lots still open (commission excluded, owner decision D-7=A), in the currency of the existing position average. The numbers are not persisted.'
    - fact: '`RebuildPortfolio(decimal, IReadOnlyList<Transaction>)` is the legacy method (pinned by tests). `RebuildPortfolio(decimal, IReadOnlyList<Transaction>, CostBasisMethod)` takes the method as a REQUIRED parameter (an optional parameter would break the expression trees of mock setups) and throws `ArgumentOutOfRangeException` (parameter `costBasisMethod`) for a value that is no member of the enum. Cash, `TotalRealizedPnL`, `RealizedPnLByCurrency` and `ClosedPositions` do not depend on the method; only the average cost and the unrealized PnL of a partly exited position do.'
    - fact: '`PortfolioAccountingDefaults.CostBasis` (const, `FifoRemainingLots`, owner decision D-1=A, 2026-11-26) is the one definition the application uses: every `RebuildPortfolio` call of `PortfolioSummaryViewModel` and the one of `FileReadOnlyPortfolioSource` (read-only MCP source) pass it, so the same history gives the same positions in the portfolio screen and in the MCP tools (`ReadOnlyPortfolioSourceTests`). `ApplyTransaction` has no caller in the application and keeps `LegacyAveragePreserve`. Tests: `PortfolioCostBasisMethodTests`.'
  - subject: Portfolio valuation types
    clauses:
    - fact: '`Portfolio` carries an optional `IReadOnlyDictionary<CurrencyCode, decimal>? RealizedPnLByCurrency` (constructor parameter `realizedPnLByCurrency`, default null): the realized PnL per exit-transaction currency in its own units, filled by `PortfolioManager.RebuildPortfolio` and `ApplyTransaction`; null for a portfolio loaded by `IUserPortfolioRepository` (then only the USD book value `TotalRealizedPnL` is known).'
    - fact: '`PortfolioEvaluationResult(Metrics, PositionValues, PositionPLs, UnconvertedCurrencies = null)`: `UnconvertedCurrencies` is an `IReadOnlyList<CurrencyCode>?` (null when empty, ordered by code) filled only by the rate overload `Evaluate(portfolio, prices, rates, targetBaseCurrency)`; `GetMetrics` with rates does not report it.'
    - fact: 'The rate overloads convert in the order same currency, direct rate (BaseCurrency = amount currency, QuoteCurrency = target), cross through USD, otherwise not convertible; the 1x fallback no longer exists. Behavior, display and owner decisions are owned by SA_UI_INTERACTION section 56.'
    - fact: '`PortfolioManager.CurrenciesNeedingUsdRate(Portfolio, CurrencyCode baseCurrency)` collects `CollectHeldCurrencies(portfolio) U {baseCurrency}` (non-zero cash, open-position cost currencies, non-zero realized PnL); returns an empty list when fewer than 2 distinct currencies exist, otherwise `(S \ {USD})` sorted ordinal ascending.'
    - fact: '`PortfolioExchangeRates.ApplyMarketRates(transactionRates, marketRatesToUsd)` overlays non-USD-to-USD market rates (unique non-USD base, quote `USD`, else `ArgumentException`) onto a copy of `transactionRates` without mutating inputs, and removes key `USD` if its `QuoteCurrency` was overridden so USD crosses through the fresh market rate instead.'
    - fact: '`PortfolioLedgerInitializer.InitializeAsync(PortfoliosLocation, ct)` (`StockAnalyzer.Core.Services`) returns `PortfolioInitializeStatus` (`Initialized`, `AlreadyInitialized`, `DataRootMissing`, `LedgerExists`, `MarkerUnsupported`, `Busy`, `Unavailable`): acquires `portfolio.lock` (`ExternalLockTimeout`), checks existing `portfolio.protocol.json` via `PortfolioExternalWriteService.CheckProtocolMarkerAsync` (never overwriting), checks the 6 ledger files (`positions.parquet`, `transactions.parquet`, `cash.parquet`, `cash_balances.parquet`, `external_changes.json`, `portfolio.swap`), and atomically writes `portfolio.protocol.json` (`{"protocol":1}`) via `AtomicJsonFile.SaveAsync(..., preserveBackup: true)` without creating `Portfolios/` or any ledger file.'
  - subject: Performance heatmap period return (`PortfolioManager.GetPerformanceHeatmapAsync`)
    clauses:
    - fact: 'The reference date of MonthToDate, YearToDate and OneYear is taken from the stored data, never from the clock: the newest bar date (`Timestamp.Date` of the last bar) over all held symbols that have data; no series with data gives `DateTime.MinValue` and every symbol returns a start price of 0 (return NaN). It is computed once per call and is common to all symbols (owner decision D-12 A, 2026-11-13).'
    - fact: 'Boundary date from the reference date: MonthToDate = the first day of its month, YearToDate = 1 January of its year, OneYear = the same day one year earlier. The start price of a symbol is the close of the newest bar of that symbol strictly BEFORE the boundary date (a symbol whose data ends before the boundary uses its own last close). OneDay (previous bar) and FiveDays (five bars back) do not depend on the date. Before this change the boundary came from `DateTime.Now`, so the result changed with the day the code ran. If the symbol has no bar strictly before the boundary date (its first bar is on or after it), MonthToDate, YearToDate and OneYear give a start price of 0 (return NaN); OneDay and FiveDays still use the first bar when the series is shorter than 2 or 6 bars (owner decision D-1 B, 2026-11-15). Tests: `PortfolioPerformanceReferenceDateTests`.'
  - subject: IPortfolioLedgerStore
    value: Atomic cross-process read-modify-rebuild-write contract (`UpdateHistoryAsync(change, initialCash, ct) -> LedgerUpdateResult(Written, Portfolio)`). Implemented by `UserPortfolioRepository` and forwarded as the same singleton instance in Avalonia DI (`AddViewModels`).
  - subject: IUserPortfolioRepository
    value: Persistence abstraction.
  - subject: UserPortfolioRepository
    clauses:
    - fact: Thread-safe per instance (`SemaphoreSlim` `_ioLock`) and cross-process via exclusive file handle lease (`SchedulerFileLease.TryAcquire`, `FileShare.None`) on `<dataRoot>/portfolio.lock` (50 ms poll; `ApplicationLockTimeout = 30,000 ms`; read-only storage bypasses the file lock for `LoadPortfolioAsync` while preserving existing read-only behavior).
    - fact: Stores the portfolio as four parquet files (`positions`, `transactions`, `cash`, `cash_balances` optional legacy compat) in `<dataRoot>/Portfolios` (`PortfoliosLocation`), written together under `<dataRoot>/Portfolios/portfolio.swap`; when `external_changes.json` is listed in `portfolio.swap` (external writer's 5th swap member), recovery restores/removes it alongside the 4 parquets, whereas recovering an application save leaves `external_changes.json` untouched.
    - fact: Writes `<dataRoot>/portfolio.protocol.json` (`{"protocol":1}`) atomically via `AtomicJsonFile` inside the lock during writable `LoadPortfolioAsync`/`SavePortfolioAsync`/`UpdateHistoryAsync` when missing (external writer never writes it).
    - fact: Transaction rows are inserted with the DuckDB appender; optional values use explicit nulls.
    - fact: 'UTC timestamp contract: writer appends `ExecutedAt.UtcDateTime` and reader restores `new DateTimeOffset(reader.GetDateTime(0), TimeSpan.Zero)` truncated to microseconds (`PortfolioTransactionRules.TruncateToMicrosecondsUtc`).'
    - fact: 'Every numeric column of the four files (cash, cash balance, quantity, average cost, price, fee, cash amount, target price, stop loss, commission, applied rate) is stored as `DECIMAL(28,10)`; earlier versions stored `DOUBLE`. The precision and the scale are the constants `DecimalPrecision` = 28 and `DecimalScale` = 10 of `UserPortfolioRepository`.'
    - fact: 'Write rule (storage layer only; the calculation side keeps full `decimal` precision): `ToStoredDecimal` rounds to ten decimals with `Math.Round(value, 10, MidpointRounding.AwayFromZero)` and throws `OverflowException` when the rounded magnitude is 10^18 or more (integer part limited to 18 digits). The rule runs in C# before the DuckDB parameter path and before the appender; a failing save changes none of the four files.'
    - fact: 'Read rule: `ReadStoredDecimal` applies `Convert.ToDecimal(value, CultureInfo.InvariantCulture)` and rounds to ten decimals. A `DECIMAL` value is unchanged. A legacy `DOUBLE` value is converted to 15 significant digits first, so a legacy file reads exactly as it will after its first save; the first save in the new format converts all four files. Known effect: a legacy value below 1 keeps fewer significant digits (`0.006666666666666667` reads as `0.0066666667`). A version that predates this change reads the `DECIMAL` files unchanged.'
    - fact: 'A save writes four `.tmp` files, then swaps them in under the `portfolio.swap` marker (the commit point) with `File.Replace(temp, target, target + ".bak")`; a failed swap restores the previous state.'
    - fact: 'Recovery runs before every load and save: with a marker the `.bak` files are restored and targets that did not exist are deleted; `.bak` files without a marker are deleted.'
    - fact: 'A load that fails returns an empty portfolio (the read contract is unchanged). When the three core files exist but cannot be read, the repository remembers the read error; until the next load succeeds, `SavePortfolioAsync` throws `IOException` (inner exception = the read error) before any file is touched, so a caller that built its state on the empty result cannot replace the stored portfolio. A first run with no files is not a failure and saves normally. Tests: `UserPortfolioRepositoryLoadFailureTests`.'
    - fact: 'Layout selection: the positions and the transactions file are each read in the layout their column names announce (`DESCRIBE SELECT * FROM read_parquet(...)`, names compared case-insensitively). A file that has every newer column (positions: `AverageCostAmount`, `AverageCostCurrency`; transactions: `PriceAmount`, `PriceCurrency`, `CommissionAmount`, `CommissionCurrency`, `AppliedRateRate`, `AppliedRateBase`, `AppliedRateQuote`) is read in the current layout; any other file is read in the legacy layout, which has no currency columns. The read is never retried in another layout after an error: a row that cannot be converted fails the whole read, so no newer column is dropped silently and no row is returned twice.'
    - fact: 'Failed-read cases (the load answers an empty portfolio and `SavePortfolioAsync` is blocked until a later load succeeds): a core file that cannot be read or converted; a partial core-file set (at least one but not all of `positions`, `transactions`, `cash` exist; the error is `FileNotFoundException` naming the missing files); a read cancelled through its `CancellationToken`; a stored `Type` number that names no member of `TransactionType` (`ReadTransactionType` throws `InvalidDataException` naming the number, in the current and the legacy layout alike). Tests: `UserPortfolioRepositoryLoadFailureTests` (damaged file, locked file, damaged row, partial set, unknown type in both layouts, legacy-layout characterization), `TransactionTypeWireContractTests` (the stored numbers are append-only).'
  - subject: NullUserPortfolioRepository
    value: Null Object fallback for CLI and testing.
  - subject: PortfolioSummaryViewModel
    clauses:
    - fact: Singleton.
    - fact: Restores state on startup, evaluates every 1000ms.
```

---

## 12. Settings & Theme Infrastructure

### Unified Settings Shell

```yaml
id: api_specification_0092
kind: api
scope: 12. Settings & Theme Infrastructure / Unified Settings Shell
definition:
  items:
  - subject: Core Views
    value: '`SettingsWindow`, `ISettingsPageViewModel`.'
  - subject: Principles
    value: Lazy Loading from DI container, transactional state aggregation (`IsModified`), explicit mapping in `ViewLocator._explicitMappings`.
  - subject: Implemented Pages
    value: '`PythonSettingsViewModel`, `AIPredictionsSettingsViewModel`, `AboutSettingsViewModel`, `ChartSettingsViewModel`,
      `DrawingSettingsViewModel`, `ThemeSettingsViewModel`, per-chart-type settings VMs.'
```

### Training Wizard Resource Overrides

```yaml
id: api_specification_0184
kind: api
scope: 12. Settings & Theme Infrastructure / Training Wizard resource overrides
definition:
  - subject: Training-only setting
    value: TrainingResourceOverrides has nullable MaxChannels, MaxTensorSizeMiB and MaxSamples. Null means no explicit override. Core defines the valid editor ranges 1..1024, 1..AbsoluteMaximumTensorSizeMiB (1,048,576) and 1..AbsoluteMaximumSamples (1,048,576); LegacyTensorSizeMiB (256) and LegacyCap (10,000) are the defaults. TrainingJobConfig keeps the per-window bound LegacyTensorSizeMiB; ModelAnalysis accepts a period SampleCount up to AbsoluteMaximumSamples. PredictionSettingsManager, AI inference and WindowSize persistence are separate.
  - subject: Persistence and preview
    value: ITrainingResourceSettings is a singleton. TrainingResourceSettings reads PathDiscovery.ResolveConfigPath("user_training_resource_settings.json") and saves with AtomicJsonFile. schema_version=1 is required when the file exists; missing/null limit properties inherit. Unknown version, wrong types and out-of-range values fail loading. A corrupt file is not overwritten; saving fails with a diagnostic. One settings page owns the live preview. Save success updates the saved immutable snapshot; release or cancel restores it.
  - subject: Job start and child process
    value: 'TrainingOrchestrator captures one immutable preview snapshot before its first await. With ITrainingLimitSource it refuses on the snapshot LoadError and takes limits from TrainingResourceGuard.ResolveForJob(config, snapshot) (config.Validate, then PreviewForJob); without one TrainingResourceGuard.Resolve(overrides, profileResources) applies and never exceeds the legacy limits. Validate checks 4*WindowSize*expanded_channel_count bytes. The versioned TrainingResourceLimits snapshot is written to job JSON and result evidence, and all seven effective limits and the contract version are sent to the child environment as invariant integers via PythonChildEnvironment (ApplyTrainingWorkerThreadCaps bounds BLAS/OpenMP up to min(cores, 32) and POLARS_MAX_THREADS to clamp(requested/2, 1, min(cores, 16)); RlWorkerProcess remains pinned at RlContract.CpuThreads=1); the parent environment is unchanged. The orchestrator takes the optional TrainingBudgetCoordinator reservation, then the shared one, reports TrainingProgress.Stage = WaitingForTrainingStage when the training reservation is not immediate (never for a wait on the shared coordinator) and then StartingStage once it is admitted, and starts the run deadline after both. Later edits do not change an active run.'
  - subject: Effective-limit diagnostics and settings help
    value: 'The training settings page describes null as inheriting the active Performance profile (or parent-process environment / automatic value), shows inheritance status and ResetToInheritedCommand via optional IPerformanceProfileService? + IDispatcherService? marshaling, shows the sample guide through optional ITrainingLimitSource?, and distinguishes the tensor MiB limit from total RSS. Exceeded candidate or retained-sample caps fail training without automatic downsampling.'
  - subject: Settings interaction
    value: The Training Wizard settings page appears immediately before Tickers (which is immediately before Notes) with three enable switches and bounded NumericUpDown inputs. Invalid empty or fractional enabled values show an error and keep the previous preview. Reset clears all overrides. An optional ITransactionalSettingsPage contract prevents Save-and-Close on failure, prevents close during saving and restores the last saved preview after Save then Edit then Close. Other settings pages retain their existing path; a multi-page save is not a cross-file atomic transaction.
```

### Python Interpreter Resolution And Type-Name Main Series

```yaml
id: api_specification_python_resolution_and_main_alias
kind: api
scope: Sandboxed execution Python resolution and indicator output series names
definition:
  - subject: IPythonExecutableResolver (StockAnalyzer.Core.Execution)
    value: 'bool TryResolve(out string executablePath), never an exception; bool UsesConfiguredPath (default false) is true when the interpreter named by the settings is the only candidate. EmbeddedPythonExecutableResolver locates the embedded interpreter. ConfiguredPythonExecutableResolver(IOptions<PythonSettings>, fallback) uses Python:PythonPath when it is not blank (a full path of an existing file without surrounding spaces, otherwise false and no fallback) and the fallback while it is blank. The sandbox registration uses it.'
  - subject: PythonEnvironmentMissingException(bool configuredPath = false)
    value: 'ConfiguredPath distinguishes a set Python path that cannot be used from a missing embedded interpreter.'
  - subject: TrainingScriptsMissingException()
    value: 'InvalidOperationException thrown by the three start methods of ISandboxedExecutionGateway when the trainer script the start needs is not installed; no job is created. sa_ai_integration_0007 owns the client-facing form (PYTHON_ENV_MISSING).'
  - subject: IndicatorOutputSeriesResolver type-name main alias
    value: 'For the 37 types whose main values equal none of their series properties, the type name is listed first among the output series names and normalizes to Main; a stored series name keeps selecting the series it named.'
```

### Supervised Training Limit Policy

```yaml
id: api_specification_supervised_training_limits
kind: api
scope: 12. Settings & Theme Infrastructure / Supervised training limit policy
definition:
  - subject: TrainingCapPolicy (StockAnalyzer.Core.Services, static, pure)
    value: 'IsMeasuredShape(TrainingJobConfig) -> bool; Decide(TrainingCapRequest) -> TrainingCapDecision(MaxSamples, MaxTensorSizeMiB, Extended, AutomaticCap, HardCap, LargestUserSampleLimit, TrainingReservationBytes, SharedReservationBytes, Notices), where LargestUserSampleLimit is HardCap or, when a set tensor limit holds the sample limit down, the smaller value; ReferenceGuide(budgetBytes, hardBudgetBytes) -> TrainingCapGuide(AutomaticCap, HardCap, LimitedByMeasuredCeiling, BudgetBytes). Estimate = Base + K100/100 x samples x window x channels x element bytes (4; 8 with fixed z-score); the automatic value fits 80% of min(budget, hard budget), the hard cap fits the hard budget. Not extended (samples <= 10,000 and no tensor above 256 MiB) = the previous tensor value and reservation.'
  - subject: TrainingCapNotices (flags)
    value: [ClampedToHardCap, TensorReducedToHardBudget, ReducedForTensor, ExceedsProfileBudget, MayRunOutOfMemory, UnmeasuredConfiguration, BeyondMeasuredRange, SampleFloorAboveTensor]
  - subject: TrainingResourceGuard
    value: 'ResolveForJob(config, snapshot) -> TrainingJobLimits(Limits, Decision), validating the config; PreviewForJob(config, snapshot) is the same decision without validation (the wizard preview only).'
  - subject: Limit source
    value: 'TrainingLimitSnapshot(Overrides, LoadError, ProfileResources, BudgetBytes, HardBudgetBytes); ITrainingLimitSource { Capture(); ResourceSettings }; ProfileTrainingLimitSource (live settings and profile, registered by the application); ReadOnlyFileTrainingLimitSource(settingsPath, profilePath) / ForApplicationData() (read once, writes nothing, fixed load-error text); TrainingBudgetCoordinator(IResourceBudgetCoordinator), IDisposable: it owns and disposes its coordinator.'
  - subject: Supporting members
    value: 'ResourceBudgetCoordinator.CeilingFor(workingBudgetBytes); PerformanceProfileService.CreateForReadOnlyHost(path) and PerformanceProfileStartupReader.TryLoadStore(..., backUpCorruptFile) (false = no backup copy); optional constructor parameters ITrainingLimitSource on SandboxedExecutionGateway, McpServerComposition.Create(trainingLimitSource) and TrainingWizardViewModel(trainingLimitSource); EphemeralRlRunner(resourceSettings) applies lowered values only.'
```

### ITickersSettingsManager (Settings > Tickers)

```yaml
id: api_specification_0189
kind: api
scope: 12. Settings & Theme Infrastructure / ITickersSettingsManager
definition:
  items:
  - subject: Interface
    value: '`ITickersSettingsManager : INotifyPropertyChanged` (StockAnalyzer.Core.Services.Tickers); implementation `TickersSettingsManager` (StockAnalyzer.Avalonia.Services, Singleton via DI).'
  - subject: Properties
    value: '`AutoPlayStopAtListEnd` (bool), `AutoPlayStopOnListChange` (bool), `AutoPlayIntervalSeconds` (int, whole seconds), `ColumnSelectionScope` (`TickerColumnSelectionScope`: `PerList` = 0 default, `Shared` = 1), read-only bounds `AutoPlayMinIntervalSeconds` and `AutoPlayMaxIntervalSeconds`, and the configured defaults `AutoPlayDefaultStopAtListEnd`, `AutoPlayDefaultStopOnListChange`, `AutoPlayDefaultIntervalSeconds`.'
  - subject: Configuration
    value: '`Tickers` section of appsettings.json bound to `TickersSettings` (StockAnalyzer.Avalonia.Common): `AutoPlayDefaultIntervalSeconds` (5), `AutoPlayMaxIntervalSeconds` (3600), `AutoPlayDefaultStopAtListEnd` (true), `AutoPlayDefaultStopOnListChange` (true). The property initializers are the single default of each key; `TickersSettings.MinAutoPlayIntervalSeconds` (1) is an invariant code constant. `TickersSettings.Validate()` runs in the manager constructor and throws `InvalidOperationException` for a max below the minimum or a default outside [minimum, maximum].'
  - subject: Methods
    value: '`bool SetAutoPlayStopAtListEnd(bool)`, `bool SetAutoPlayStopOnListChange(bool)`, `bool SetAutoPlayIntervalSeconds(int)`, `bool SetColumnSelectionScope(TickerColumnSelectionScope)`, `Task SaveAsync()`, `Task LoadAsync()`. A `Set*` returns true when the value is applied (or equal) and false when it is rejected (interval outside [minimum, maximum] or an undefined enum value); a rejected value never changes state and is never clamped. `PropertyChanged` is raised once per real change.'
  - subject: Persistence
    value: 'Atomic JSON write via `AtomicJsonFile` at `Data/Config/user_tickers_settings.json` (`PathDiscovery.ResolveConfigPath`); nullable fields so an absent key keeps its default; `TickerColumnSelectionScope` is stored as its integer ordinal. `SaveAsync` takes an owned snapshot before its first await and runs one save at a time. A missing file keeps the defaults. A file with an out-of-range interval or an undefined scope is rejected as a whole (defaults kept, error logged, file untouched).'
  - subject: Consumers
    value: '`TickersSettingsViewModel` (settings page, live preview), `TickerListViewModel` (Auto Play behavior through `TickerAutoPlayController`, column selection scope through `TickerColumnTemplateSelectorViewModel.SetScope`). The shared column template selection persists in `WorkspaceSettings.TickerListSharedColumnTemplateId`, independent of `TickerListColumnTemplateByList`.'
```

### INotesSettingsManager (Settings > Notes)

```yaml
id: api_specification_0201
kind: api
scope: 12. Settings & Theme Infrastructure / INotesSettingsManager
definition:
  items:
  - subject: Interface
    value: '`INotesSettingsManager : INotifyPropertyChanged` (`StockAnalyzer.Core.Services.Notes`); implementation `NotesSettingsManager` (`StockAnalyzer.Avalonia.Services`, Singleton via DI).'
  - subject: Properties
    value: '`ThumbnailSizePixels` (double, [24.0, 200.0], default 48.0), `ImageDisplayMode` (`NoteImageDisplayMode`: `AttachmentList` default, `Inline`), `MaxRenderedThumbnails` (int, [1, 10], default 3), `ReadMoreMaxCharacters` (int, default 150), `ReadMoreMaxLines` (int, default 5), `ThreadCollapseThreshold` (int, default 3), `TailVisibleCount` (int, default 2), `ConnectorLineLength` (double, default 60.0), `DashLength` (double, default 8.0), `TimelinePageSize` (int, default 10), `UpcomingCatalystsLimit` (int, [1, 100], default 7), `UpcomingCatalystsPastDaysRetention` (int, [-365, 365], default -1), `BodyFontSize` (double, [12.0, 24.0], default 16.0), `BodyTextColor` (`IndicatorColor`), `BodyBackgroundColor` (`IndicatorColor`), `UrlColor` (`IndicatorColor`), `HashtagColor` (`IndicatorColor`), `HighlightColor` (`IndicatorColor`, selection background of the Note body; default Dark `0xFF264F78`, Light `0xFFB3D4FF`). Default interface members (existing implementers compile unchanged; `NotesSettingsManager` overrides them): `HighlightColor`, `DefaultHighlightColor` (built-in highlight of the theme in effect), `DefaultBodyBackgroundColor` (Settings > Theme > "App Background", i.e. `ThemeColors.ShellBackground`, of the theme in effect), `DefaultBodyTextColor` (`ThemeColors.ShellText` of the theme in effect; also the default of `UrlColor` and `HashtagColor`).'
  - subject: Configuration & Constants
    value: 'SSoT constants declared in `NotesSettingsConstants` (`StockAnalyzer.Core.Models.Settings`). Clamping ranges: `MinUpcomingCatalystsLimit` (1), `MaxUpcomingCatalystsLimit` (100), `MinUpcomingCatalystsPastDaysRetention` (-365), `MaxUpcomingCatalystsPastDaysRetention` (365). Appearance colors (`BodyTextColor`, `BodyBackgroundColor`, `UrlColor`, `HashtagColor`, `HighlightColor`; `NotesColorKey` enum) are derived, not stored as one value: each is the pick made for the Light/Dark mode in effect (`ModeColorPicks`, `(IndicatorColor? Dark, IndicatorColor? Light)`) when one exists, otherwise the default of the theme in effect (text colors `ThemeColors.*.ShellText`, background `DefaultBodyBackgroundColor`, highlight `DefaultHighlightColor`), so it follows a Light/Dark switch and a Settings > Theme edit. A pick belongs only to the mode it was made in, and setting a color equal to the theme default clears that mode''s pick (owner decision D-3). `NotesSettingsConstants.FallbackBodyBackgroundColor` (read from `ThemeColors.Dark.ShellBackground`, not a copy; `FallbackBodyTextColor` likewise from `ThemeColors.Dark.ShellText`, default text color per theme `GetDefaultBodyTextColor(bool)` from `ThemeColors.*.ShellText`) is used only where no theme manager is available. `GetColorPicks(NotesColorKey)` / `SetColorPicks(NotesColorKey, ModeColorPicks)` (default interface members) read and restore both modes of one color at once. `PropertyChanged` for a color is raised when its effective value changes, including on a theme change.'
  - subject: Methods
    value: '`SetThumbnailSizePixels(double)`, `SetImageDisplayMode(NoteImageDisplayMode)`, `SetMaxRenderedThumbnails(int)`, `SetReadMoreMaxCharacters(int)`, `SetReadMoreMaxLines(int)`, `SetThreadCollapseThreshold(int)`, `SetTailVisibleCount(int)`, `SetConnectorLineLength(double)`, `SetDashLength(double)`, `SetTimelinePageSize(int)`, `SetUpcomingCatalystsLimit(int)`, `SetUpcomingCatalystsPastDaysRetention(int)`, `SetBodyFontSize(double)`, `SetBodyTextColor(IndicatorColor)`, `SetBodyBackgroundColor(IndicatorColor)`, `GetColorPicks(NotesColorKey)`, `SetColorPicks(NotesColorKey, ModeColorPicks)`, `SetUrlColor(IndicatorColor)`, `SetHashtagColor(IndicatorColor)`, `SetHighlightColor(IndicatorColor)`, `Task SaveAsync()`, `Task LoadAsync()`. Out-of-range numeric values passed to a setter that declares a range are ignored (the previous value is kept), not clamped, in `NotesSettingsManager`. `PropertyChanged` is raised for applied changes.'
  - subject: Persistence
    value: 'Atomic JSON serialization via `AtomicJsonFile` at `Data/Config/user_notes_settings.json` (`PathDiscovery.ResolveConfigPath`). Deserialization safely falls back to defaults for missing or invalid keys. Colors are stored as `#AARRGGBB`. Color keys, one pair per color, nullable (null = the default of that theme): `BodyTextColorDark` / `BodyTextColorLight`, `BodyBackgroundColorDark` / `BodyBackgroundColorLight`, `UrlColorDark` / `UrlColorLight`, `HashtagColorDark` / `HashtagColorLight`, `HighlightColorDark` / `HighlightColorLight`. The former single-color keys (`BodyTextColor`, `BodyBackgroundColor`, `UrlColor`, `HashtagColor`, `HighlightColor`) are neither read nor written (owner decisions D-2 and D-3: no migration); a file that still contains them is treated as having no pick, so both modes show the theme defaults until a color is picked and saved under the per-mode keys.'
  - subject: Consumers
    value: '`NotesSettingsViewModel` / `NotesSettingsView` (Settings dialog UI), `NoteTimelineViewModel` (infinite scroll pagination, upcoming catalysts filtering and sidebar stream, font and card theme colors), `NoteCardView` / `NoteDetailView` (rendering thumbnails, inline images, markdown typography, thread collapsing, body selection highlight through `HighlightColor`; see `SA_UI_INTERACTION.md` section 30). `NotesSettingsViewModel` implements `IDisposable` and subscribes to the manager so an open settings page adopts theme-driven color changes; `ResetToDefault` uses `DefaultBodyTextColor`, `DefaultBodyBackgroundColor` and `DefaultHighlightColor` of the theme in effect and clears the picks of both modes of every color; its saved-state baseline for every color is the `ModeColorPicks` pair, so `IsModified` and `RevertChanges` cover both modes.'
```

### Theme Management

```yaml
id: api_specification_0093
kind: api
scope: 12. Settings & Theme Infrastructure / Theme Management
definition:
  items:
  - subject: Interface
    value: '`IThemeManager` (StockAnalyzer.Core)'
  - subject: Modes
    value: '`AppThemeMode` (System, Light, Dark).'
  - subject: Colors
    value: '`ThemeColors GetCurrentColors()` (cached in `_colorsCache`, ZeroAllocation).'
  - subject: Dispatch
    value: '`IThemeVariantDispatcher` for 16ms frame-rate theme updates.'
  - subject: Theme Keys
    value: '`Background`, `Foreground`, `Grid`, `UpCandle`, `DownCandle`, `UpVolume`, `DownVolume`.'
  - subject: Custom Control Memory Safety
    clauses:
    - subject: '`OnDetachedFromVisualTree` overrides'
      modality: MUST
      action: explicitly `Dispose()` cached `SKPaint` instances.
```

---

## 13. Parameter & Metadata Infrastructure

### Parameter Metadata Attributes

```yaml
id: api_specification_0094
kind: api
scope: 13. Parameter & Metadata Infrastructure / Parameter Metadata Attributes
definition:
  items:
  - value: 'All indicator parameter classes (`StockAnalyzer.Core/Models/Parameters/Core*Parameter.cs`, deriving `CoreIndicatorParameterBase`)
      implement declarative metadata for reflection-driven UI generation:'
  - subject: '[CoreParameterRange(min, max, step, defaultValue)]'
    value: SSoT numeric bounds and step size.
  - subject: '[Range(min, max)]'
    value: System.ComponentModel validation attribute.
  - subject: '[DisplayName("...")]'
    value: Localized key or human-readable parameter title.
  - subject: '[Description("...")]'
    value: Parameter explanation tooltip.
  - subject: '[Category("...")]'
    value: Grouping section (e.g. `Periods`, `Shifting`, `Multiplier`, `GARCH Coefficients`).
```

### Indicator Parameter Virtual Members

```yaml
id: api_specification_0190
kind: api
scope: 13. Parameter & Metadata Infrastructure / Indicator Parameter Virtual Members
definition:
  items:
  - subject: GetRequiredWarmupBars()
    value: '`virtual int`, default `0`; backward warm-up requirement in bars. Defined in the Extended Lookback record of this document.'
  - subject: GetFutureProjectionBars()
    clauses:
    - fact: '`CoreIndicatorParameterBase.GetFutureProjectionBars()` (`virtual int`, default `0`): bars the indicator output extends beyond the last candle (unit: bars, `>= 0`).'
    - fact: '`CoreIchimokuParameter` overrides it as `Max(0, Offset)` (Displacement; the Senkou spans are stored Displacement bars past the last candle).'
    - fact: '`ChartViewModel.RecalculateFutureOffset` reserves `GetFutureProjectionBars() + ChartConstants.FutureProjectionBuffer` (5) bars of right-hand space for the largest projection among the chart indicators, and nothing for an indicator that does not project (`0`). The generic `CoreIndicatorSettings.Offset` (`Offset + 1`) is a separate, user-set plot offset.'
```

### Default Settings & `ParameterObject` Resolution

```yaml
id: api_specification_0095
kind: api
scope: 13. Parameter & Metadata Infrastructure / Default Settings & `ParameterObject` Resolution
definition:
  items:
  - clauses:
    - fact: '`CoreIndicatorSettings.ParameterObject` (`CoreIndicatorParameterBase?`) drives the reflection-generated settings
        panel.'
    - fact: Null renders "No parameters", `Configure()` is never invoked, and the indicator keeps its class-field defaults.
  - value: '`CoreIndicatorBase.GetDefaultSettings()` resolves `ParameterObject` in order:'
    items:
    - step: '1.'
      value: Explicit `DefaultCoreIndicatorSettings.GetDefault()` entry for the `IndicatorType`.
    - step: '2.'
      subject: Naming-convention reflection
      value: '`CoreXxxIndicator` maps to `CoreXxxParameter` (a `CoreIndicatorParameterBase` subtype with a parameterless constructor).'
    - step: '3.'
      subject: Last-resort fallback
      value: a writable public `int Period` greater than 0 attaches `new CoreSmaParameter { Period = <current value> }`.
  - clauses:
    - fact: An indicator whose `Configure()` consumes a multi-field parameter (period pair, period plus multiplier, period
        plus confidence level) REQUIRES a convention-named `CoreXxxParameter` OR an explicit `DefaultCoreIndicatorSettings`
        entry.
    - fact: The single-field fallback cannot serve it.
  - value: Explicit `DefaultCoreIndicatorSettings.GetDefault()` entries exist for `BandWidth`, `BollingerBandsRatio`, `PriceOscillator`,
      `VaR` and `Keltner` (multi-field parameters not resolvable by convention).
  - clauses:
    - fact: 'Where the naming rule finds no class (`Keltner` uses `CoreKeltnerParameter`; `BandWidth` and `BollingerBandsRatio` use `CoreBollingerBandsParameter`; `PriceOscillator` uses `CorePpoParameter`; `VaR` uses `CoreCVarParameter`), the indicator overrides `GetDefaultSettings()` and returns the same parameter type and the same initial values (the same `IndicatorDefaultConstants`) as its registry entry. Both paths, the registry (`DefaultCoreIndicatorSettings.GetDefault()`) and the instance (`IndicatorFactory.CreateStatic(type).GetDefaultSettings()`), must return the same parameter type; `EveryRegisteredDefault_InstancePathReturnsSameParameterType` pins it for every registry entry that has a parameter object. The values are pinned by `EveryRegisteredDefault_InstancePathHasSamePropertyValues_ExceptKnownDivergences` (simple-typed properties of the registry parameter object against the instance path; the differing pairs must equal `KnownDefaultDivergences`, today TMA, VAMA and LSMA `Period`: registry 20 against the class 14, 14 and 25). The procedure for changing a default is owned by `docs/SA_ARCHITECTURE_RULES.md`. An indicator without a registry entry has its default pinned by its own test: `YangZhangVolatility` has `Period` 20 (`IndicatorDefaultConstants.RangeVolatilityDefaultPeriod`, through the `CoreSmaParameter` fallback of `CoreIndicatorBase.GetDefaultSettings`).'
    - fact: '`PivotPointsAdvanced` has the convention-named `CorePivotPointsAdvancedParameter` (PivotType) and nine output series; R4 and S4 carry `IndicatorResultIgnore` (chart drawing and result only, not an output candidate of the screener, the backtest or the registration dialogs). Details: `docs/indicators_formulas.md` (Pivot Points Advanced).'
    - fact: 'The registration-dialog characterization (`IndicatorRegistrationCatalogCharacterizationTests`) was re-captured with owner approval on 2026-11-13 (1540 to 1552 lines: Keltner now Volatility with its parameters in the preview name; PivotPointsAdvanced with the pivot type and the outputs Pivot, R1 to R3, S1 to S3). A third re-capture (plan 02 T1, 1552 to 1554 lines): KST is now registered with a parameter object and a `Signal` output (category Oscillator; the output `KST` is kept as the alias of the main series through the public property `KST`). A fourth (plan 02 T5, still 1554 lines): AnchoredVWAP has a static default and so the category Volume instead of Other. A fifth (plan 03 T9, 1554 to 1626 lines, one re-capture after the last Run): the seven new indicator types ChandelierExit, T3, McGinleyDynamic, TSI, StochRSI, KVO and VolumeProfileLevels add 72 lines; compared with the item index number removed, no old line changed (only the itemN numbers of later items shifted). A sixth (plan 04, 2026-11-14, owner decision Q3 = A, 1626 to 1666 lines, one re-capture after the last Run): the five plan-04 indicator types ParkinsonVolatility, RogersSatchellVolatility, Garch11, HurstExponent and Entropy add 40 lines (Garch11, HurstExponent and Entropy were absent before because they were unregistered placeholders); compared with the item index number removed, no old line changed or disappeared (260 itemN numbers of later items shifted). On 2026-12-02 (indicator default period review, owner decisions U-4 and U-5) four `YangZhangVolatility` preview lines changed from `(10)` to `(20)` and four `StandardDeviation` preview lines from `(20, Sample)` to `(20, Pop)`; the line count is unchanged and no other line moved.'
    - fact: 'An output that exists only while a switch is on (the VWAP and Anchored VWAP bands with `ShowBands`) is not a public series property: output-name discovery lists public series properties, and every listed output must be emitted by a default-parameter calculation (`L2_IndicatorCausalityTests`). Such a series is put into the result dictionary only while the switch is on.'
    - fact: 'Plan 02 (WebAiExpansion) opt-in parameters, defaults reproduce the previous output: KST `SignalPeriod` 9 and `ShowSignal` false (the `Signal` series is always calculated; `ShowSignal` only hides its chart line, its cross markers and its share of the sub-panel range, in the chart and in the AI chart image, through `IndicatorChartSuppression.IsSuppressed(type, seriesName, parameters)`); ClassicPivotPoints and PivotPointsAdvanced `SourcePeriod`; VWAP `ResetPeriod`, `ShowBands`, `StdDevMultiplier`; Anchored VWAP `AnchorDate`, `ShowBands`, `StdDevMultiplier`; Garman-Klass `Period` 1, `Annualize` false, `PeriodsPerYear` 252 (a screener Period now reaches Garman-Klass; the screener parity fingerprint was re-pinned on 2026-11-13 for it). Details: `docs/indicators_formulas.md`.'
    - fact: 'Plan 03 (WebAiExpansion) new indicators, each with a convention-named parameter class and a Main alias output: ChandelierExit (`CoreChandelierExitParameter` Period 22, Multiplier 3; outputs Main = LongStop and ShortStop, no ratchet), T3 (`CoreT3Parameter` Period 5, VolumeFactor 0.7), McGinleyDynamic (`CoreMcGinleyDynamicParameter` Period 14, Constant 0.6; the formula follows the published equation, so MD stops following a sustained rally and a lower Constant follows it again), TSI (`CoreTsiParameter` LongPeriod 25, ShortPeriod 13, SignalPeriod 7; Main = TSI, Signal, Histogram, unit percent in [-100, 100]), StochRSI (`CoreStochRsiParameter` 14/14/3/3; Main = PercentK, PercentD, unit 0 to 100, clamped to the range, see formula block 0567), KVO (`CoreKvoParameter` 34/55/13; Main = KVO, Signal, Histogram, unit volume force), VolumeProfileLevels (`CoreVolumeProfileLevelsParameter` Period 200, RowCount 50, ValueAreaPercentage 0.70; Main = POC, VAH, VAL, each bar from its own trailing Period bars, price-native). Cost of VolumeProfileLevels is O(bars x Period): defaults 5000 bars about 0.6 s, Period 1000 and RowCount 200 about 3 s for 5000 bars. Details and first-value bar indices: `docs/indicators_formulas.md` blocks 0559 to 0572; registration rules: `docs/SA_ARCHITECTURE_RULES.md`.'
  - clauses:
    - subject: '`Configure()`'
      modality: MUST
      action: accept the same parameter type `GetDefaultSettings()` produces.
    - fact: '`CoreMacdIndicator.Configure()` binds `CoreMacdParameter`;'
    - fact: binding an unrelated parameter type produces a mislabeled or non-functional panel.
  - value: Default numeric values for these entries are centralized in `IndicatorDefaultConstants` (e.g. `BandWidthPeriod`,
      `PriceOscillatorFastPeriod`, `VarConfidenceLevel`), referenced by both the indicator class field initializers and the
      `DefaultCoreIndicatorSettings` entries.
  - subject: Design constraint
    value: '`SA_ARCHITECTURE_RULES.md` §1 "Indicator Configurable-Parameter Exposure via `ParameterObject`".'
```

### PriceDataHelper (Market Data SSoT)

```yaml
id: api_specification_0096
kind: api
scope: 13. Parameter & Metadata Infrastructure / PriceDataHelper (Market Data SSoT)
definition:
  items:
  - subject: Standardized sequence
    value: '`Open`, `High`, `Low`, `Close`, `Median`, `Midpoint`, `Typical`, `Weighted`, `Average`, `HeikinAshiOpen`, `HeikinAshiHigh`,
      `HeikinAshiLow`, `HeikinAshiClose`, `TrueHigh`, `TrueLow`.'
  - subject: Properties & Methods
    items:
    - subject: PriceDataHelper.PriceTypeOptions
      value: Readonly collection in OHLC-first sequence (15 options).
    - subject: PriceDataHelper.DefaultPriceType
      value: Default selection (`Close`).
    - subject: PriceDataHelper.FormatPriceTypeLabel(PriceType)
      value: SSoT label formatter across Training Wizard, Indicator Manager, and Screener.
    - subject: PriceDataHelper.GetDefaultPriceType(IndicatorType?)
      value: Per-indicator default resolver.
    - subject: PriceDataHelper.ExtractPrice(in CoreCandleData candle, PriceType priceType, decimal? previousClose = null,
        decimal? previousHaOpen = null, decimal? previousHaClose = null)
      value: Extracts price with optional previous close and Heikin-Ashi context.
      constraints:
      - 'For the four HeikinAshi price types `previousHaOpen` and `previousHaClose` MUST be the recursive Heikin-Ashi (Open, Close) of the preceding bar, obtained from `HeikinAshiConverter.GetStateAt(candles, index - 1)`; rebuilding them from the raw preceding bar is non-compliant.'
      - 'Both null selects the first-bar seed (`(O+C)/2`, `(O+H+L+C)/4`) and is valid only for the first bar of the series.'
      - 'A caller that passes no Heikin-Ashi state for a bar other than the first receives the per-bar seed formula (non-recursive). Code that needs the price of several bars of one series MUST use `ExtractPriceSeries` or `FillPrices` instead of looping over this method.'
    - subject: PriceDataHelper.ExtractPriceSeries(IReadOnlyList<CoreCandleData>? candles, PriceType priceType)
      value: Extracts series with previous close and Heikin-Ashi context.
      constraints:
      - 'Heikin-Ashi types are recursive from the first element; result equals `HeikinAshiConverter.Convert` per bar (test `ExtractPriceSeries_HeikinAshi_MatchesHeikinAshiConverter`).'
    - subject: PriceDataHelper.IsHeikinAshi(PriceType priceType)
      value: True for `HeikinAshiOpen`, `HeikinAshiHigh`, `HeikinAshiLow`, `HeikinAshiClose`; the single definition of the predicate (PriceDataHelper, PredictionService, ScreenerValueExtractor and DotChartRenderer call it).
    - subject: PriceDataHelper.FillPrices(IReadOnlyList<CoreCandleData> candles, int startIndex, Span<decimal> destination, PriceType priceType)
      value: 'Fills `destination[k]` with the price of `candles[startIndex + k]` for a window of one series.'
      unit: price-native (decimal)
      preconditions: '`0 <= startIndex` and `startIndex + destination.Length <= candles.Count`; otherwise `ArgumentOutOfRangeException` (`ArgumentNullException` for null candles); an empty destination is a no-op.'
      postconditions:
      - 'Every value equals the series value of `ExtractPriceSeries` for the same bar: `TrueHigh` / `TrueLow` use the close of the previous bar (also for the first bar of a window with `startIndex > 0`; the very first bar of the list has none), and the other non-Heikin-Ashi types equal the single-bar `ExtractPrice`.'
      - 'Heikin-Ashi types follow the recursion of indicators_formulas_0466 from `candles[0]` (`GetStateAt(candles, startIndex - 1)` once, then one step per bar), so they equal `HeikinAshiConverter.Convert(candles)` per bar even when `startIndex > 0`.'
      - 'Cost for Heikin-Ashi types is O(startIndex + destination.Length) once per call; other types are O(destination.Length).'
      consumers:
      - 'Core: `ArimaProjectionAnalysis`, `FrechetDistanceAnalysis` (whole range once per call), `VolumeAnalysis.CalculateAnchoredVwap`, `VolumeAnalysis.CalculateAnchoredVwapWithDeviation`, `TimeAtPriceAnalysis.CalculateProfile` (candle overload).'
      - 'Drawing: `FftSpectrumObject`, `FftProjectionObject`, `HmmProjectionObject`, `PearsonProjectionObject`, `SsaProjectionObject`, `SsaSupportResistanceObject` (and its subclasses `SsaDynamicEnvelopesObject`, `SsaProjectedTargetsObject`, `SsaStructuralPivotsObject`), `SsaAnomalyHighlightObject`, `AutoTimeCycleObject`, `FrechetProjectionObject`, `RangeSplineObject`, `ClothoidCurveProjectionObject`, `SsaMultiComponentObject` (every price type; the former own switch that mapped Midpoint, Average, True High, True Low and Heikin-Ashi to Close is removed).'
      - 'Input lists: during a drag `ChartInteractionController` passes the visible slice (`snapshot.Candles`) to the drawing recalculation and the full list is passed on release, so a Heikin-Ashi drawing value recurses from the slice start while dragging and from `candles[0]` afterwards (the difference halves every bar). The slice is deliberate: relative cost per `Recalculate` on 20000 bars (Debug build, full list vs 300-bar slice) is 2.3 s vs 10 ms for `FrechetProjectionObject`, 17.6 ms vs 0.16 ms for `PearsonProjectionObject`, 2.8-4.5 ms vs 0.1-1.6 ms for the other projection tools (`KalmanFilterProjectionObject` 0.26 ms vs 0.07 ms), which would stutter the drag. `RangeSplineObject` and `FftSpectrumObject` assume chronological candles (binary search / contiguous block; a plain enumerable is materialised once and gives the same result as the list, covered by tests for the Heikin-Ashi sources).'
      - 'Slice-only analyses (`CalculateAnchoredVwap`, `CalculateAnchoredVwapWithDeviation`, `TimeAtPriceAnalysis.CalculateProfile`, and `TimeAtPriceViewportCalculator`, which passes one slice per segment) recurse from the first candle they receive: exact when the slice starts at the chart start, otherwise within the warm-up convergence of `GetStateAt`.'
      - '`CoreCointegrationSpreadIndicator` resolves both price series through `ExtractPriceSeries` in the date-aligned branch (comparison values looked up by calendar date), as the explicit-series branches already did.'
    - subject: HeikinAshiConverter.NextState(CoreCandleData candle, decimal prevHaOpen, decimal prevHaClose)
      value: One recursion step of indicators_formulas_0466; returns the value tuple `(haOpen, haClose)` of `candle`.
      postconditions:
      - 'Allocation-free; `ConvertSingle`, `GetStateAt` and `PriceDataHelper.FillPrices` share it (the only place of the HA Open/Close step).'
    - subject: HeikinAshiConverter.GetStateAt(IReadOnlyList<CoreCandleData> candles, int index, int seedIndex, out (decimal haOpen, decimal haClose)? previousState)
      value: 'Same as the three-argument overload and returns the state of bar `index - 1` from the same pass in `previousState` (null when `index == seedIndex`).'
    - subject: HeikinAshiConverter.GetStateAt(IReadOnlyList<CoreCandleData> candles, int index, int seedIndex = 0)
      value: Returns `(haOpen, haClose)` of bar `index` by the recursion of indicators_formulas_0466, treating bar `seedIndex` as the seed bar (`CalculateInitialValues`).
      unit: price-native (decimal)
      preconditions: '`0 <= seedIndex <= index < candles.Count`; otherwise `ArgumentOutOfRangeException` (`ArgumentNullException` for null candles).'
      postconditions:
      - '`seedIndex = 0` equals the series value of `HeikinAshiConverter.Convert(candles)[index]` (Open and Close).'
      - 'A later `seedIndex` is a warm-up: the seed error halves every bar, so 50 bars leave a negligible difference.'
      - 'Reads bars `seedIndex..index` only (causal) and does not allocate.'
      consumers:
      - 'ScreenerValueExtractor (`IndicatorType.Price` with HeikinAshi types): `GetStateAt(candles, targetIdx - 1)`; the window starts at the first candle supplied.'
      - 'DotChartRenderer (HeikinAshi `DotPriceType`, `StartIndex > 0`): one allocation-free `GetStateAt(AllCandles, StartIndex - 1, warmupStart, out previous)` pass with a 50-bar warm-up per render; `previous` is the state used for the preceding bar own price, null seeds the warm-up bar.'
```

### Price (Direct Price Overlay Indicator)

```yaml
id: api_specification_0097
kind: api
scope: 13. Parameter & Metadata Infrastructure / Price (Direct Price Overlay Indicator)
definition:
  items:
  - subject: Class
    value: '`CorePriceIndicator` (`StockAnalyzer.Core.Models.Indicators`)'
  - subject: IndicatorType
    value: '`IndicatorType.Price` (Registered via `[StockAnalyzerIndicator(IndicatorType.Price)]`)'
  - subject: Target Window
    value: Main (`IsOverlay = true`)
  - subject: Property
    value: '`PriceSource` (`PriceType`, default: `Close`)'
  - subject: Formula
    value: Directly extracts the requested price series via `PriceDataHelper.ExtractPriceSeries(candles, PriceSource)` across
      all 15 price types.
```

### PriceSource Contract (`CoreIndicatorBase`)

```yaml
id: api_specification_0098
kind: api
scope: 13. Parameter & Metadata Infrastructure / PriceSource Contract (`CoreIndicatorBase`)
definition:
  items:
  - subject: Property
    clauses:
    - fact: '`PriceSource` (`PriceType`, default `Close`, `virtual`).'
    - fact: Overridable per indicator (e.g. `CoreHighestIndicator`/`CoreLowestIndicator` default `High`/`Low`, `CoreHilbertTransformIndicator`
        defaults `Typical`).
  - value: Default `CalculateCore` implementation extracts the input series via `PriceDataHelper.ExtractPriceSeries(candles,
      PriceSource)` before delegating to `CalculateSeriesCore`.
  - clauses:
    - subject: Indicators overriding `CalculateCore` directly
      modality: MUST
      action: source their price series through `PriceDataHelper.ExtractPriceSeries` to honor `PriceSource`.
  - clauses:
    - subject: Indicators constructing another `CoreIndicatorBase` instance internally
      modality: MUST
      action: copy `PriceSource` onto that child instance.
    - fact: Omitting the copy silently pins the child to `Close` regardless of the parent's configured value.
  - subject: Out of Scope
    value: Indicators requiring multiple OHLC fields as an inherent part of their definition (`ATR`, `ADX`, `Stochastic` family,
      `Donchian Channel`) do not honor `PriceSource`.
  - subject: Deprecated
    clauses:
    - fact: '`IndicatorType.HighLowBand` removed from `IndicatorFactory` registration (enum member retained `[Obsolete]` for
        ordinal stability).'
    - fact: Replaced by `Highest`/`Lowest` (single-series, `PriceSource`-driven, default `High`/`Low`).
```

### Compound Indicator Chaining & Warmup (Lookback) Offset Contract

```yaml
id: api_specification_0099
kind: api
scope: 13. Parameter & Metadata Infrastructure / Compound Indicator Chaining & Warmup (Lookback) Offset Contract
definition:
  items:
  - value: In nested/chained calculations (Indicator on Indicator via `CalculateSeries`), upstream indicators produce an initial
      contiguous prefix of `null` values corresponding to their lookback warmup periods.
  - clauses:
    - subject: Downstream indicators
      modality: MUST NOT
      action: treat input `null` values as `0m`.
    - fact: Converting `null` to `0m` corrupts running averages toward zero.
  - value: '`CoreSmaIndicator`, `CoreEmaIndicator`, `CoreRsiIndicator`, and `AdaptiveSmoothingHelper` detect `firstValidIdx`,
      preserve leading `null` values, and only start window accumulation when a complete sequence of valid non-null inputs
      is present.'
  - conditional_rule: If upstream values return to `null`, downstream running sums invalidate and reset their warmup tracking.
```

### Extended Lookback for Chart Display Range (Settings > Chart)

```yaml
id: api_specification_0100
kind: api
scope: 13. Parameter & Metadata Infrastructure / Extended Lookback for Chart Display Range (Settings > Chart)
definition:
  items:
  - subject: Setting
    value: '`EnableExtendedLookbackForIndicators` (`ChartGeneralSettingsViewModel`), Settings > Chart, default `false`.'
  - subject: Purpose
    value: supplies indicator calculations with candle data preceding the visible chart display range, without rendering the
      extra candles, so an indicator's leading displayed bars are not `null` due to its own warmup requirement.
  - subject: Contract
    clauses:
    - fact: '`CoreIndicatorParameterBase.GetRequiredWarmupBars()` (`virtual int`, default `0`).'
    - fact: Each parameter class overrides it to declare its own indicator's backward warmup requirement in bars.
  - subject: ExtendedLookbackHelper.CalculateRequiredLookback(IEnumerable<CoreIndicatorSettings>)
    value: max of every enabled indicator's `GetRequiredWarmupBars()`, or its plain `Period` property value when no override
      exists.
  - subject: ExtendedLookbackHelper.CalculateRequiredLookback(IEnumerable<CoreIndicatorSettings>, TimeFrame chartFrame, bool applyTimeframeScaling = true)
    value: as the one-argument overload, and for an indicator calculated on a coarser frame than the chart (`CoreIndicatorSettings.Timeframe`) `(max(0, base warm-up) + 2) x chart bars per higher-frame bar` (D1 to W1 5, D1 to MN1 21, and no other step, because a Monthly indicator on a Weekly chart and an indicator on an intraday chart frame are refused by the analysis pipeline and keep the unscaled warm-up; an indicator that is part of an indicator chain is not scaled either); the formula and the constants are in `SA_RENDERING_PERFORMANCE.md` section "Higher-Frame Indicator Warmup".
  - subject: ExtendedLookbackHelper.IsEligibleChartType(ChartType)
    clauses:
    - fact: '`true` for Candlestick, OHLC Bar, Line, Area, Dot, Heikin-Ashi, Three Line Break.'
    - fact: '`false` for Renko, Kagi, Point & Figure, Reverse Watch, Relative Performance, Invisible.'
  - subject: ExtendedLookbackHelper.CalculateRetainedCount(IIndicatorResult, baseDisplayCount, calculatedCandleCount)
    clauses:
    - fact: retained window size after trimming the warm-up prefix back off.
    - fact: Equal to `baseDisplayCount` when every named series in the result aligns 1:1 with `calculatedCandleCount`.
    - fact: Extended by the surplus length for an indicator with a longer series (Ichimoku's forward-projected `SenkouSpanA`/`SenkouSpanB`).
  - subject: Indicators with a non-zero `GetRequiredWarmupBars()`
    value: '`CoreMacdParameter`, `CoreStochasticParameter`, `CoreSchaffTrendCycleParameter`,
      `CoreCoppockCurveParameter`, `CoreSmiParameter`, `CoreTrixParameter`, `CoreIchimokuParameter`,
      `CoreEmaParameter`, `CoreRsiParameter`, `CoreAtrParameter`, `CoreAdxParameter`, `CoreAdxrParameter`, `CoreDmiParameter`, `CoreKstParameter`.'
  - subject: Design constraint
    value: '`SA_RENDERING_PERFORMANCE.md` §7 "Chart Indicator Extended-Lookback Warmup".'
```

### Indicator Timeframe (`CoreIndicatorSettings.Timeframe`)

```yaml
id: api_specification_indicator_timeframe
kind: api
scope: 13. Parameter & Metadata Infrastructure / Indicator Timeframe (CoreIndicatorSettings.Timeframe)
definition:
  items:
  - subject: IndicatorTimeframe
    signature: 'enum IndicatorTimeframe { SameAsChart = 0, Weekly = 1, Monthly = 2 } and IndicatorTimeframe.ToTimeFrame(TimeFrame chartFrame) (SameAsChart gives the chart frame, Weekly W1, Monthly MN1)'
    clauses:
    - fact: 'Persisted as an integer; a workspace saved before the setting has no key and reads as SameAsChart; numerically equal to PivotSourcePeriod (guard IndicatorTimeframeTests).'
  - subject: CoreIndicatorSettings.Timeframe
    signature: 'IndicatorTimeframe Timeframe { get; set; } (default SameAsChart)'
    postconditions:
    - 'A change increments MathematicalVersion once and regenerates DisplayName and ShortDisplayName (suffix " [W1]" / " [MN1]" from ScreenerIndicatorSideConfig.FrameLabel; none for SameAsChart or where the setting does not apply). Series names and output names are unchanged.'
  - subject: IndicatorTimeframePolicy
    signature: 'static class in StockAnalyzer.Core.Models.Indicators'
    clauses:
    - fact: 'IsApplicable(ChartType) is true for time-based chart types that accept indicators.'
    - fact: 'Resolve(IndicatorType, CoreIndicatorParameterBase?) returns Supported (including all 18 ICrossTickerIndicator two-ticker types), SelfHandled (the two Pivot Points) or NotApplicable (Price, AnchoredVWAP, the block-chart indicators, BacktestIndicatorEligibility.NonCausalIndicatorTypes, and universe-breadth types); SupportsIndicatorTimeframe is Resolve == Supported.'
    - fact: 'HasOwnChainInput(settings) is true when SourceIndicatorId or DynamicPeriodIndicatorId is set; IsReferencedByOther(settings, all) is true when another indicator of the list reads it; ForceSameAsChart(settings) is the one reset used by the user defaults and the registered Source Indicator and Dynamic Period Driver lists.'
  - subject: IndicatorTimeframePlan.Classify(setting, chartFrame, chainParticipants)
    inputs: 'CoreIndicatorSettings, the chart TimeFrame, the ids from IndicatorTimeframePlan.CollectChainParticipants over the complete list'
    outputs: 'IndicatorTimeframePlan(Mode, EffectiveFrame); Mode is None, Aligned, FinerThanChart, InChainForcedSame, SelfHandledFiner, NotApplicable, MonthlyRequiresDailyChart or UnsupportedChartFrame'
    clauses:
    - fact: 'Order of the rules is policy, Same as Chart, chain, chart frame outside DataServiceTimeFrames.Supported, finer than the chart, equal to the chart, chart W1 with effective MN1, then Aligned.'
    - fact: 'IsRefused is true for FinerThanChart, SelfHandledFiner, MonthlyRequiresDailyChart and UnsupportedChartFrame; RefusalMessage(chartFrame) is the fixed English text of the failure.'
    errors:
    - 'IndicatorResult.Failure with IndicatorTimeframeMessages.FinerThanChart(effective, chart), MonthlyRequiresDailyChart or UnsupportedChartFrame; InsufficientAggregatedBars when at most one period remains after the leading one is dropped; MissingRawSecondaryCandles when an Aligned cross-ticker indicator with non-blank ComparisonSymbol receives null rawSecondaryCandlesBySymbol or lacks the symbol key.'
  - subject: ICrossTickerTimeFrameCalculation
    signature: 'interface in StockAnalyzer.Core.Services.Analysis (CalculateIndicatorsAsync accepting secondaryCandlesBySymbol, rawSecondaryCandlesBySymbol, timeFrame, endDate, cancellationToken)'
    clauses:
    - fact: 'Additive capability implemented by AnalysisPipelineService and forwarded by ReadOnlyStockAnalyzerGateway without altering IAnalysisPipelineService, ICancellableIndicatorCalculation, ITimeFrameAwareIndicatorCalculation, or IReadOnlyStockAnalyzerGateway.'
  - subject: AnalysisPipelineService (synchronous, asynchronous, chained, diagnostics, and cross-ticker MTF branches)
    preconditions:
    - 'NeedsPlan(setting) is true (a Timeframe other than SameAsChart, or a parameter object that is ISelfTimeframeParameter); otherwise the unchanged path runs and nothing is allocated.'
    - 'When IPerformanceProfileService is active, CreateIndicatorForSetting falls back to IProfileAwareIndicator.ConfigureUnchecked on static range rejection across SameAsChart, Aligned multi-timeframe (IndicatorTimeframeCalculator.CalculateAsync), and chained paths (CalculateChainedIndicatorAsync / CalculateSeriesWithProfile), acquiring FIFO reservations from optional IResourceBudgetCoordinator (0.80 * MaxWorkingMemoryBudgetBytes ceiling) without blocking async ThreadPool workers, while logging non-blocking soft warnings and aggregating runtime slow warnings (>= 500 ms) via CalculateIndicatorsWithDiagnosticsAsync (6-arg and additive 7-arg rawSecondaryCandlesBySymbol overloads) and IndicatorWorkloadEstimator.'
    postconditions:
    - 'An Aligned indicator is calculated on the completed higher-frame bars (leading period dropped) and every named series is carried onto the chart bars with TimeframeAlignment.Align, so the value at a chart bar is that of the last closed period; the result is TimeframeAlignedIndicatorResult (CustomData and SignalProvider null; a series longer than the bars, such as the Ichimoku projection, is cut).'
    - 'For Aligned cross-ticker indicators with non-blank ComparisonSymbol, IndicatorTimeframeFrameCache.GetSecondary causally cuts raw daily comparison bars at primaryEndDate.Date, aggregates via TimeFrameAggregator.AggregateToPeriodStart without forward-fill, drops the leading period, and injects the result (or empty array when <= 1 period exists) via the additive 8-arg IndicatorTimeframeCalculator.CalculateAsync, overriding any D1 secondaryCandlesBySymbol entry and matching by PeriodStart (PriceDataHelper.ExtractDateAlignedPriceSeries).'
  - subject: Persistence and normalisation
    clauses:
    - fact: 'DefaultCoreIndicatorSettings.AutoHeal resets Timeframe to SameAsChart for an undefined value, a type the setting does not apply to, or an indicator that reads another indicator; WorkspaceSettingsNormalizer resets the indicators that are read (one Cosmetic warning per reset, with its reason); IndicatorUserDefaultService and IndicatorListStore always store and return SameAsChart.'
  - subject: GetActiveWorkspaceTool (sa_get_active_workspace)
    clauses:
    - fact: 'request.indicators[].timeFrame is written for Aligned indicators (including named cross-ticker indicators); an indicator with IsRefused on the workspace frame or an enabled cross-ticker indicator with an empty ComparisonSymbol is left out of request with a note and stays in activeIndicators.'
related_ids: [api_specification_0100]
source:
- StockAnalyzer.Core/Models/IndicatorTimeframe.cs
- StockAnalyzer.Core/Models/Indicators/IndicatorTimeframePolicy.cs
- StockAnalyzer.Core/Services/Analysis/ICrossTickerTimeFrameCalculation.cs
- StockAnalyzer.Core/Services/Analysis/IndicatorTimeframePlan.cs
- StockAnalyzer.Core/Services/Analysis/IndicatorTimeframeCalculator.cs
- StockAnalyzer.Core/Services/Analysis/AnalysisPipelineService.cs
- StockAnalyzer.Core/ReadOnly/ReadOnlyStockAnalyzerGateway.cs
verification:
- Tests/StockAnalyzer.Core.Tests/Services/IndicatorTimeframeCalculatorTests.cs
- Tests/StockAnalyzer.Core.Tests/Services/IndicatorTimeframeDifferentialTests.cs
- Tests/StockAnalyzer.Avalonia.Tests/ViewModels/ChartViewModelIndicatorTimeframeTests.cs
```

### Source Indicator Infrastructure

```yaml
id: api_specification_0101
kind: api
scope: 13. Parameter & Metadata Infrastructure / Source Indicator Infrastructure
definition:
  items:
  - subject: Contract
    value: '`ISourceIndicatorService` (`StockAnalyzer.Core.Interfaces`) manages and persists registered off-chart source indicators
      (`CoreIndicatorSettings`) used as chained calculation inputs.'
  - subject: UI display label
    clauses:
    - fact: '"Base Indicator".'
    - fact: C# type and member names unchanged (`ISourceIndicatorService`, `SourceIndicatorRegistrationViewModel`, `CoreIndicatorSettings.SourceIndicatorId`).
  - subject: Persistence
    value: Persisted through `AtomicJsonFile.SaveAsync` to `Data/SourceIndicators/source_indicators.json` (`PathDiscovery.ResolveSourceIndicatorsPath`); `SourceIndicatorService` and `DynamicPeriodDriverService` (`dynamic_period_drivers.json`) forward to one internal `IndicatorListStore`, which owns the load and save rule.
  - subject: Load failure contract
    clauses:
    - fact: 'A file that cannot be read for a transient reason (`IOException`, `UnauthorizedAccessException`) leaves the store Unloaded: readers answer the empty cache without failing, and a save or delete throws `IOException` (inner exception = the read error) without changing the cache or the file; a later read that succeeds makes the store Loaded.'
    - fact: 'A file that is read but cannot be interpreted is copied to `<file>.corrupted` (`CorruptedFile.PathFor`, an older copy is overwritten) and the store starts empty.'
    - fact: 'Tests: `SourceIndicatorServiceLoadFailureTests`, `DynamicPeriodDriverServiceLoadFailureTests`.'
  - subject: Reactive Propagation
    value: Parameter mutations bump `MathematicalVersion++`, auto-save to disk, and broadcast `SingleIndicatorSettingsChangedMessage`.
  - subject: Reactive Propagation
    value: Deletion of a registered source indicator also broadcasts `SingleIndicatorSettingsChangedMessage`.
  - value: Top-level coordinators (`MainWindowViewModel`) resolve the dependency graph via transitive closure across both
      `ISourceIndicatorService.GetSourceIndicators()` and `IDynamicPeriodDriverService.GetDynamicPeriodDrivers()`.
  - value: Transitive closure resolution invalidates all active downstream chart indicators.
  - subject: Fallback Contract
    value: An unresolved `SourceIndicatorId` (deleted registration) falls back to the `Price` series.
  - subject: Fallback Contract
    value: A resolved `SourceIndicatorId` reference producing an empty series falls back to the `Price` series.
  - subject: Chained Input Contract
    value: An indicator that does not override `CoreIndicatorBase.CalculateSeriesCore` receives synthetic candles (Open = High = Low = Close = the input value, Volume = 0, one day apart) when it is fed by another indicator through `SourceIndicatorId`, so an indicator that needs real High, Low or Volume (for example ATR, KVO, VWAP, AnchoredVWAP, VolumeProfileLevels) returns a constant, zero or null series. Nothing prevents the choice and no warning is written (owner decision D-8 A, 2026-11-15; a warning in `ChainWarnings` is a possible later feature).
  - subject: Fallback Contract
    value: A fallback sets `CoreIndicatorSettings.ErrorMessage` to a non-null warning describing the substitution.
  - subject: Fallback Contract
    value: The existing per-row warning icon UI (`IndicatorSettingsWindow.axaml`, `ToolTip.Tip`) surfaces `ErrorMessage` with
      no new UI element.
  - subject: Fallback Contract
    value: A successful resolution clears `ErrorMessage` back to `null`.
  - subject: Template Storage
    value: Reusable batches are persisted as `SourceIndicatorTemplate` (`TemplateType.SourceIndicator = 8`) under `Data/Templates/SourceIndicator/`.
  - subject: Price Source Editing
    value: '`SourceIndicatorRegistrationViewModel.PriceTypeOptions` (`PriceDataHelper.PriceTypeOptions`) drives an editable
      `PriceSource` selector bound to the registered indicator''s `CoreIndicatorSettings.PriceSource`.'
  - value: Price Source Editing changes are synced and persisted through the same Reactive Propagation path.
  - subject: Library catalog
    clauses:
    - fact: 'The Library catalog of `SourceIndicatorRegistrationViewModel` and `DynamicPeriodDriverRegistrationViewModel` is built by `IndicatorRegistrationCatalog.BuildItems` (`StockAnalyzer.Avalonia.ViewModels.Dialogs`, internal): every registered `IndicatorType` except `Price`, each with the category of its static default setting (`Other` when it has none).'
    - fact: 'Order: `ShortName` (the `IndicatorType` name) with `StringComparer.Ordinal`, independent of the current culture; upper-case acronyms (`ADL`, `ADX`) precede PascalCase names (`AccelerationOscillator`). Before 2026-11-11 the order followed the current culture.'
    - fact: 'The preview name of the edited indicator is built by `IndicatorRegistrationCatalog.FormatPreviewName` (long name, or short name without the space before the parenthesis; the selected output in parentheses for a multi-output indicator unless it is the main series or the first output); both dialogs use the same rule.'
    - fact: 'Not part of the shared contract: the trimming of the search text, the automatic selection after filtering and the creation of the default settings of a selected catalog item differ between the two dialogs (recorded in `docs/ja/Future_Improvements.md`, 2026-11-11).'
    - fact: 'Tests: `IndicatorRegistrationCatalogTests`, `IndicatorRegistrationCatalogCharacterizationTests`.'
```

### Dynamic Period Driver Infrastructure

```yaml
id: api_specification_0102
kind: api
scope: 13. Parameter & Metadata Infrastructure / Dynamic Period Driver Infrastructure
definition:
  items:
  - subject: DynamicPeriodDriverHelper.GetSupportsDynamicPeriod(parameterObject)
    value: Evaluates dynamic period eligibility across single-period and multi-period parameter models.
  - subject: UI display label
    clauses:
    - fact: '"Adaptive Period".'
    - fact: C# type and member names unchanged (`IDynamicPeriodDriverService`, `DynamicPeriodDriverRegistrationViewModel`,
        `CoreIndicatorSettings.DynamicPeriodIndicatorId`).
  - subject: ParameterViewBuilder.Build(object, IReadOnlyCollection<string> hiddenTags)
    value: '`hiddenTags` receives an empty collection at every call site (`DynamicPeriodDriverHelper.GetHiddenParameterTags`).'
  - clauses:
    - fact: '`hiddenTags` is retained as a general extensibility point.'
    - fact: No parameter row is currently hidden by tag.
  - value: '`Period` stays visible and user-editable while a Dynamic Period Driver is active.'
  - value: '`AdaptiveSmoothingHelper.CalculateAdaptiveSma` uses the static `Period` value as `defaultPeriod` fallback for
      bars preceding the driver''s own warm-up completion.'
  - subject: Reactive Propagation
    value: Deletion of a registered dynamic period driver broadcasts `SingleIndicatorSettingsChangedMessage`, matching Source
      Indicator deletion behavior.
  - subject: Fallback Contract
    value: An unresolved `DynamicPeriodIndicatorId` (deleted registration) falls back to the static `Period` value, using
      the same `ErrorMessage` mechanism as the Source Indicator Fallback Contract above.
  - subject: Fallback Contract
    value: A resolved `DynamicPeriodIndicatorId` reference producing an empty series falls back to the static `Period` value,
      using the same `ErrorMessage` mechanism.
  - subject: Effective Period Exposure
    value: 'Section 37 (`IIndicatorResult.EffectiveDynamicPeriods`, `EffectiveDynamicPeriodDisplay`).'
  - subject: Price Source Editing
    value: '`DynamicPeriodDriverRegistrationViewModel.PriceTypeOptions` (`PriceDataHelper.PriceTypeOptions`) drives an editable
      `PriceSource` selector bound to the registered driver indicator''s `CoreIndicatorSettings.PriceSource`.'
  - subject: Library catalog
    value: 'The same catalog and ordering contract as `Source Indicator Infrastructure` (`api_specification_0101`, Library catalog), built by `IndicatorRegistrationCatalog.BuildItems`.'
  - subject: Design constraint
    value: '`SA_ARCHITECTURE_RULES.md` §3 "MemberwiseClone()-Based Clone()/Snapshot() Silently Inherits PropertyChanged Subscribers"
      governs both Price Source Editing subscriptions above (`SourceIndicatorRegistrationViewModel`/`DynamicPeriodDriverRegistrationViewModel`).'
```

### Chained Reference Resolution (`AnalysisPipelineService`)

```yaml
id: api_specification_0103
kind: api
scope: 13. Parameter & Metadata Infrastructure / Chained Reference Resolution (`AnalysisPipelineService`)
definition:
  items:
  - subject: '`ResolveChainedInputs` (private)'
    value: shared resolution path consumed by both `CalculateIndicators` (sync) and `CalculateIndicatorsAsync`.
  - value: 'Resolves `SourceIndicatorId` and `DynamicPeriodIndicatorId` references per edge: `SourceOutputSeriesName` / `DynamicPeriodOutputSeriesName` on the consumer `CoreIndicatorSettings` takes precedence when non-empty (both increment `MathematicalVersion` on change), falling back to the upstream setting''s `OutputSeriesName` when null or empty (preserving single-edge GUI workspace behavior and causality/autocorrelation checks on the resolved `dynSeriesName`), and applying the Fallback Contracts above.'
  - value: Returns the resolved input series, the resolved dynamic period series, and any fallback warnings, for both entry
      points from one code path.
  - subject: Chained Input Warmup Contract (D-6=A)
    clauses:
    - fact: 'Parent Series Slicing: Let $F$ be the index of the first non-null (valid) element in the parent input series. For $t < F$, the child indicator outputs null. For $t \ge F$, calculation executes on the valid slice `series[F..]` with standard child warm-up semantics, padded with $F$ leading null elements.'
    - fact: 'Mid-Series Nulls (D-6b=A): Null values appearing after $F$ within the parent series are substituted with the first valid value (known limitation).'
    - fact: 'Auxiliary Data Retained Legacy Path (D-6c=A): Indicators producing position-bound auxiliary structures (`CustomData` or `SignalProvider`: `MarketStructureShift`, `PrimeNumberOscillator`, `VolumeProfile`) bypass slicing and calculate across the full padded series to prevent index misalignment.'
```

### Pearson Correlation & Multi-Timeframe Alignment Infrastructure

```yaml
id: api_specification_0104
kind: api
scope: 13. Parameter & Metadata Infrastructure / Pearson Correlation & Multi-Timeframe Alignment Infrastructure
definition:
  items:
  - subject: IndicatorType.Correlation
    value: Registered in `IndicatorFactory` via `[StockAnalyzerIndicator(IndicatorType.Correlation)]`.
  - value: '`CoreCorrelationParameter` (`StockAnalyzer.Core.Models.Parameters`):'
    items:
    - subject: '`Period` (`int`, range'
      value: '2-1000, default: 20).'
    - clauses:
      - fact: '`ComparisonSymbol` (`string`, setter auto-normalizes via `Trim().ToUpperInvariant()`).'
      - fact: Empty string selects Price vs Volume mode.
    - value: '`ComparisonPriceSource` (`PriceType`, default `Close`).'
    - subject: '`CalculationMode` (`CorrelationCalculationMode` enum'
      value: '`PriceLevel = 0`, `LogReturn = 1`).'
  - value: '`CoreCorrelationIndicator` (`StockAnalyzer.Core.Models.Indicators.Statistics`):'
    items:
    - value: Sub-window oscillator with fixed range $[-1.0, 1.0]$ and zero baseline ($0.00$).
    - value: Evaluates rolling Pearson correlation on raw series or log returns ($R_t = \ln(P_t / P_{t-1})$).
    - value: Emits `null` on zero variance ($\text{denom} \le 0$) or window nulls without throwing exceptions.
  - value: '`ComparisonDataAligner` (`StockAnalyzer.Core.Services`):'
    items:
    - value: Polly exponential-backoff retry pipeline.
    - clauses:
      - fact: Forward-fills a missing comparison bar with the previous close for at most `ForwardFillLimit` consecutive bars (LOCF; volume 0), 30 by default (`DefaultForwardFillLimit`). The count is in bars of the requested time frame, not calendar days.
      - fact: '`ForwardFillLimit` is init-only. `ComparisonDataAligner.CreateStrict(dataService, logger)` is the one aligner with limit 0 (no fill, a bar exists only where every series has one); `SyntheticSymbolDataService` is built with it at every creation site, the shared chart aligner keeps 30.'
      - fact: Emits `null` beyond `ForwardFillLimit` bars or before the first valid bar.
    - clauses:
      - fact: 'For `TimeFrame.W1` and `TimeFrame.MN1` (`TimeFrameAggregator.IsPeriodFrame`) a comparison bar is matched to the primary bar of the same ISO week or calendar month (`TimeFrameAggregator.GetPeriodKey`) and re-dated to that primary bar timestamp (prices and volume unchanged; `AlignSeriesByPeriod`, then the unchanged `AlignSeries`). Every other time frame matches by the exact timestamp.'
      - fact: 'The Screener two-symbol indicators do not use this class and match by exact date; since every W1 and MN1 bar is dated by the period start, the same ISO week or calendar month has the same date for both symbols and the Screener matches the same periods (commit c85ad1ef9); see `SA_AI_INTEGRATION.md` sa_ai_integration_0010.'
    - value: Normalizes caret (`^`) and dot/hyphen (`.`/`-`) ticker aliases automatically.
    - value: Directly binds `snapshotCandles` on identical symbol comparisons, ensuring $r \equiv 1.0$ across all timeframes
        (D1, W1, MN1).
```

### Synthetic Symbol Data Services (Virtual Custom Formula Symbols)

```yaml
id: api_specification_0106
kind: api
scope: 10. AI & Infrastructure Services / Synthetic Symbol Data Services
definition:
  items:
  - subject: SyntheticSymbolParser (StockAnalyzer.Core.Helpers)
    value: Parses and canonicalizes binary custom formula expressions (+, -, /; * rejected). Disambiguates hyphen-delimited Japanese 4-digit spreads and ticker suffixes, and slash-delimited division formulas from relative path traversal segments (requiring whitespace or valid ticker pairs; rejecting single-character or path-like strings such as 'a/b').
  - subject: SyntheticCandleCalculator (StockAnalyzer.Core.Services)
    value: Evaluates synthetic OHLCV candles from aligned series. Implements rigorous interval arithmetic bounds for Subtraction (H = max(H_A - L_B, max(O, C)), L = min(L_A - H_B, min(O, C))) and Division (H = max(H_A / L_B, max(O, C)), L = min(L_A / H_B, min(O, C))) to eliminate wick collapse. Preserves non-negative leg liquidity volume.
  - subject: SyntheticSymbolDataService (StockAnalyzer.Core.Services)
    value: Decorator over IDataService and IDataReadStatusSource. Transparently intercepts synthetic expressions without disk persistence. Implements adaptive daily fetch counts for W1 (count * 7 + 14) and MN1 (count * 25 + 35) with max bounds clamping.
  - subject: Synthetic symbol alignment (ComparisonDataAligner.CreateStrict)
    value: 'A synthetic bar exists only on a date on which both legs have a stored bar (strict inner join of the legs). The legs are aligned by an aligner with ForwardFillLimit 0, so a day on which one market was closed is never filled with the carried-over close of that leg, and the timestamps of A op B equal those of B op A. The aligner is created by ComparisonDataAligner.CreateStrict at every place that builds a SyntheticSymbolDataService (the default of the constructor, the read-only/MCP composition and the application composition); the shared IComparisonDataAligner of the chart keeps ForwardFillLimit 30 (DefaultForwardFillLimit) for the comparison charts. W1 and MN1 are built from the synthetic daily bars, so a day of one market only never enters a week or month. A leg that is excluded from the alignment by the 50 percent missing-data gate falls back to the reverse alignment, which is strict as well and returns the overlap of the two legs; when both directions are excluded the result is empty (unchanged).'
  - subject: AggregatedPeriodBar (StockAnalyzer.Core.Models)
    value: Readonly record struct encapsulating PeriodStart-anchored Candle alongside FirstTradingDay and LastTradingDay metadata for W1/MN1 aggregation.
```

### FilterTemplate (Template Engine Extension)

```yaml
id: api_specification_0105
kind: api
scope: 13. Parameter & Metadata Infrastructure / FilterTemplate (Template Engine Extension)
definition:
  items:
  - subject: Model
    value: '`FilterTemplate` inherits `TemplateBase`.'
  - subject: Purpose
    value: Encapsulates nested tag filtering rules, comparison operators, and criteria presets.
  - subject: Storage
    value: '`Data/Templates/Filter/{guid}.json` via `ITemplateService`, keyed by `TemplateType.Filter`.'
  - subject: UI Entry Point
    clauses:
    - fact: '`FilterTemplatePickerDialogViewModel`.'
    - fact: Opened per individual `FilterNode`/`TickerGroupNode`, not as a bulk import.
  - subject: Dual Mode (`IsExistingNodeMode`)
    clauses:
    - fact: Constructor `node` parameter typed `FilterNode` enables Save/Load(Replace)/Append/Delete on that node's own subtree.
    - fact: Non-`FilterNode` `node` (AllTickers/Watchlist/Portfolio root) restricts to Load only, creating a new child `FilterNode`.
  - subject: Owner Operations (`TickerListViewModel`)
    items:
    - subject: BuildFilterTemplateFromNode(FilterNode, string name)
      value: Serializes a node's rules and nested children subtree into a `FilterTemplate`.
    - subject: ApplyFilterTemplateAsReplace(FilterNode, FilterTemplate)
      value: Overwrites the target node's subtree.
    - subject: ApplyFilterTemplateAsAppend(FilterNode, FilterTemplate)
      value: Adds the template's rules alongside the target node's existing subtree.
    - subject: CreateFilterNodeFromTemplate(TickerGroupNode parent, FilterTemplate)
      value: Instantiates a new `FilterNode` under a non-Filter parent node.
  - subject: Validation
    clauses:
    - fact: '`ITemplateService.ValidateAsync` REQUIRED before Save/Load/Append.'
    - fact: Invalid templates block the operation and surface a toast notification via `IToastNotificationService`.
```

### FeatureChannel / FeatureSpec (`ComposedFeatures` Channel Model)

```yaml
id: api_specification_0106
kind: api
scope: 13. Parameter & Metadata Infrastructure / FeatureChannel / FeatureSpec (`ComposedFeatures` Channel Model)
definition:
  items:
  - subject: Location
    value: '`StockAnalyzer.Core.Models.Training`.'
  - subject: 'enum PriceField : byte { Open = 0, High = 1, Low = 2, Close = 3 }'
    clauses:
    - fact: '`[Obsolete]`.'
    - fact: Replaced by `StockAnalyzer.Core.Models.PriceType`.
    - fact: Retained for backward compatibility only.
  - subject: 'enum ChannelNormalization : byte { None = 0, WindowMinMax = 1, WindowZScore = 2 }'
    clauses:
    - fact: per-channel normalization chosen independently for each channel.
    - fact: Numeric definitions realized by the feature exporter / `ComposeFeatures`, out of scope for this DTO.
  - subject: 'enum FeatureChannelKind : byte { Price = 0, Indicator = 1 }'
    value: discriminates the two `FeatureChannel` shapes for JSON round-tripping.
  - subject: sealed record FeatureChannel
    clauses:
    - fact: one ordered input channel.
    - fact: '`Kind` (required) selects which of `Price` (`PriceType?`) / `Indicator` (`IndicatorType?`) is meaningful;'
    - subject: the other
      modality: MUST
      action: be `null`.
    - fact: '`Params` (`IReadOnlyDictionary<string,string>`, default empty) carries non-default indicator settings as string
        key/value pairs, ignored for a `Price` channel.'
    - fact: '`Normalization` (`ChannelNormalization`, default `None`).'
    items:
    - subject: bool IsValid(out string? error)
      clauses:
      - fact: discriminator/payload consistency and enum-definedness only;
      - fact: does not consult the indicator registry (the exporter performs the registry-backed existence check).
  - subject: sealed record FeatureSpec
    clauses:
    - fact: the ordered channel set for one `ComposedFeatures` model.
    - fact: '`SchemaVersion` (`int`, default `CurrentSchemaVersion = 1`, informational, not compared on load).'
    - fact: '`Channels` (`IReadOnlyList<FeatureChannel>`, required, non-empty).'
    - fact: '`MaxChannels` (`const int`, 1024): compiled fallback channel-count bound, used only by the parameterless `IsValid`
        overload.'
    items:
    - subject: bool IsValid(out string? error)
      clauses:
      - fact: non-empty `Channels`, count within the compiled `MaxChannels` bound, and every channel `IsValid`.
      - conditional_rule: For a caller with no DI context only.
    - subject: bool IsValid(out string? error, int maxChannels)
      clauses:
      - fact: same check against a caller-supplied bound.
      - fact: Preferred overload when `IStockAnalyzerSettings.PredictionMaxComposedChannels` (D03 resource bound, default
          1024, mirrored on the Python side by `StockAnalyzer.Python/training/dataset.py`'s `SA_MAX_COMPOSED_CHANNELS` environment
          variable) is available.
      - fact: Used by `PredictionService.ValidateComposedFeatureSpec`.
    - clauses:
      - fact: Wire form echoed verbatim into the ONNX `metadata_props["feature_spec"]`;
      - fact: cross-checked at inference time by `PredictionModelMetadata.Validate` (tensor-shape validation alone cannot
          distinguish one channel composition from another of equal width).
```

### FeatureChannelConverter

```yaml
id: api_specification_0107
kind: api
scope: 13. Parameter & Metadata Infrastructure / FeatureChannelConverter
definition:
  items:
  - subject: Type
    value: '`static class FeatureChannelConverter` (`StockAnalyzer.Core.Models.Training`).'
  - subject: Purpose
    clauses:
    - fact: 'the single conversion point between a `FeatureChannel`''s string-keyed `Params` and a live `CoreIndicatorParameterBase`,
        shared by the training-wizard feature picker and the offline feature exporter (the project rules: duplicate shared definitions
        across layers prohibited).'
    - fact: Only scalar parameters (`string`/`bool`/integer/floating-point/`decimal`/enum, plus `Nullable<T>` forms) are marshalled;
    - fact: all parsing/formatting uses `CultureInfo.InvariantCulture`.
  - subject: CoreIndicatorSettings BuildIndicatorSettings(FeatureChannel channel, IIndicatorFactory factory, out IReadOnlyList<string>
      warnings)
    clauses:
    - fact: registry default for the channel's indicator type with `Params` applied over it.
    - fact: Throws `ArgumentException` for a non-indicator channel, `InvalidOperationException` for an unregistered type or
        an unassignable param value.
  - subject: CoreIndicatorParameterBase? ResolveParameterObject(FeatureChannel channel, IIndicatorFactory factory, out IReadOnlyList<string>
      warnings)
    clauses:
    - fact: thin wrapper over `BuildIndicatorSettings` returning only `ParameterObject`.
    - fact: The single point `IndicatorChannelExporter` (training-side) and `PredictionService.BuildComposedTensor`/`ValidateComposedFeatureSpec`
        (inference-side) resolve an Indicator-kind channel's live parameter object from, including for a channel with empty
        `Params` (safe since `CoreIndicatorBase.GetDefaultSettings`'s registry-default baseline agrees with every indicator's
        own hardcoded default; verified registry-wide by `IndicatorParameterDefaultParityTests`).
    - fact: Ensures both sides compute identical indicator values from one `FeatureSpec`.
    - fact: Both sides also refuse an Indicator-kind channel through `BacktestIndicatorEligibility.ThrowIfRefused(type)`
        (`InvalidOperationException` with the `Describe` message); `PredictionService.ValidateComposedFeatureSpec` therefore
        rejects a `FeatureSpec` that holds such a channel, and a model whose metadata carries one is not accepted by the
        model registry (no carry-over of models trained before the guard); the registration error `InvalidDataException` appends the
        `Describe` message, whereas the check that re-verifies an already registered generation only reports it as not usable.
  - subject: IReadOnlyDictionary<string,string> ExtractParams(CoreIndicatorSettings configured, IIndicatorFactory factory)
    clauses:
    - fact: parameters differing from the registry default, as an invariant-culture string map (diff-only, for the wire form).
    - fact: A `null`-valued nullable scalar property is skipped entirely (no reachable case today).
  - subject: IReadOnlyList<string> ApplyParams(CoreIndicatorParameterBase? target, IReadOnlyDictionary<string,string>? values)
    clauses:
    - fact: applies `values` onto `target` by case-insensitive property name.
    - fact: An unassignable value throws `InvalidOperationException`;
    - fact: an unknown/read-only name is skipped and returned as a warning message (forward-compatible with a `FeatureChannel`
        saved by a newer build).
  - subject: string BuildIndicatorLabel(string shortName, CoreIndicatorParameterBase? parameterObject)
    clauses:
    - fact: the single "ShortName (v1, v2, ...)" label-formatting rule shared by the Add flow, the in-place "Selected" edit,
        and template reload/preview.
    - fact: Unlike `ExtractParams`, always lists the CURRENT value of every numeric scalar parameter (a channel still at its
        registry default reads identically to an edited one).
    - fact: Non-numeric parameters (bool/enum/string) are omitted.
    - fact: Returns `shortName` unchanged when `parameterObject` is `null` or has no numeric scalar property.
```

### IndicatorChannelExporter

```yaml
id: api_specification_0108
kind: api
scope: 13. Parameter & Metadata Infrastructure / IndicatorChannelExporter
definition:
  items:
  - subject: Type
    clauses:
    - fact: '`sealed class IndicatorChannelExporter` (`StockAnalyzer.Core.Services`).'
    - fact: 'Registered by concrete type (no interface), constructor DI: `IMarketDataProvider`, `IIndicatorFactory`, `ILogger<IndicatorChannelExporter>?`.'
  - subject: Purpose
    value: precomputes every `FeatureChannelKind.Indicator` channel of a `ComposedFeatures` `FeatureSpec` for the training
      pipeline, using the same `IIndicatorFactory`/`ICoreIndicator` formulas as the Avalonia UI and live inference (single
      formula source; `run_training.py` never reimplements indicator math).
  - subject: Task<IReadOnlyDictionary<string,string>> ExportAsync(FeatureSpec spec, IReadOnlyList<string> symbols, TrainingTimeframe
      timeframe, string runId, CancellationToken ct = default)
    clauses:
    - fact: returns a symbol → parquet-file-path map.
    - fact: 'Each file is `Path.GetTempPath()/sa_indicator_channels_{runId}_{symbol}.parquet`. The caller owns the files: `TrainingOrchestrator` deletes them in its final block (success, trainer failure, cancellation, timeout).'
    - fact: Returns an empty map (no files written) when `spec` has no Indicator-kind channel.
    - fact: Throws `ArgumentException` (parameter `symbols`) when a symbol is not a plain file name (`AttestedFileNames.IsPlain`); checked after the Daily and no-Indicator-channel checks and before any market data is read or file written.
    - fact: When a later symbol fails (any exception, including cancellation), the files already written by the same call are deleted before the exception propagates, because the caller never receives the map; a partly written file of the failing symbol is deleted too (best effort).
    - fact: Throws `InvalidOperationException` when `timeframe` is not `TrainingTimeframe.Daily` and an Indicator-kind channel
        is present (`IMarketDataProvider.GetTickersDataAsync` only supports `TimeFrame.D1` this release), when an Indicator-kind
        channel is refused by `BacktestIndicatorEligibility.Check(type, null)` (checked before any market data is read; the
        message comes from `BacktestIndicatorEligibility.Describe`), when an indicator type is unregistered, when a symbol has
        no candle data, or when an indicator's `MainValues` count does not match the candle count.
  - subject: ExportPreparedAsync(FeatureSpec spec, PreparedTrainingInput input, IProgress<string>? stage, CancellationToken ct)
    clauses:
    - fact: Uses the copied validated candles rather than `GetTickersDataAsync`. Rejects any Indicator whose
        `BacktestIndicatorEligibility.Check(type, null)` is not `None`, resolves parameters through the existing converter,
        computes `MainValues` off the UI thread and checks cancellation between synchronous calculations.
    - fact: Writes each original `spec.Channels` index as `channel_i` in this run's export directory. The Daily-only restriction
        and the output paths of `ExportAsync` remain unchanged; both export methods refuse an ineligible type through one
        private helper that calls `BacktestIndicatorEligibility.Check(type, null)`.
    - fact: The Training Wizard feature picker (`FeatureChannelPickerViewModel.IndicatorCatalogSection`) offers only registered
        types for which `BacktestIndicatorEligibility.IsAllowed(type)` is true, which are the types both export methods accept.
  - value: Each channel's `CoreIndicatorParameterBase?` is resolved once per `ExportAsync` call (not once per symbol) via
      `FeatureChannelConverter.ResolveParameterObject`, then reused across every symbol (`IIndicator.Configure` only reads
      from it).
  - subject: Output parquet shape
    clauses:
    - fact: one `date` column plus one `channel_{index}` column per exported channel (`index` = the channel's position in
        `spec.Channels`), ordered by `date` ascending.
    - fact: Written via a private in-memory DuckDB connection and `COPY (...) TO ... (FORMAT PARQUET)`, distinct from the
        shared `DuckDBConnectionManager` (this write does not contend for that store's single global lock during a training
        run).
    - fact: The destination path is formatted via `ParquetMarketDataProvider.FormatDuckDbPath` (using single-quote SQL escaping via `IndicatorChannelExporter.EscapeSqlString`) before being embedded in the
        `COPY` SQL string.
  - subject: Consumer
    value: '`TrainingOrchestrator.StartTrainingAsync` stores the selected export path map in
      `TrainingJobConfig.IndicatorChannelExportPaths` before serializing the job config for `run_training.py`.
      The Daily versus finalized-source exporter selection is defined by `api_specification_0089`.'
```

### FeatureSpecTemplate (Template Engine Extension)

```yaml
id: api_specification_0109
kind: api
scope: 13. Parameter & Metadata Infrastructure / FeatureSpecTemplate (Template Engine Extension)
definition:
  items:
  - subject: Model
    clauses:
    - fact: '`FeatureSpecTemplate` inherits `TemplateBase`.'
    - fact: '`TemplateType` = `TemplateType.Feature`.'
    - fact: Holds one `FeatureSpec` (`Spec` property), matching the wizard's composition model where Price/Selected/Indicator
        rows are all just entries of one ordered channel list.
  - subject: Purpose
    value: saves/restores a composed `ComposedFeatures` channel set for reuse across training runs.
  - subject: Storage
    value: '`Data/Templates/Feature/{guid}.json` via `ITemplateService`, keyed by `TemplateType.Feature`.'
  - subject: UI Entry Point
    clauses:
    - fact: '`FeatureChannelPickerViewModel` (`StockAnalyzer.Avalonia.ViewModels.Dialogs`), embedded in the training wizard''s
        feature-composition step.'
    - fact: 'Four mutually exclusive nav entries (`FeaturePickerMode`: `Category`, `Price`, `Selected`, `Templates`) drive
        the catalog(middle)/detail(right) columns;'
    - fact: '`Category`/`Price` reuse the shared indicator-library catalog and `DynamicIndicatorSettingsView` parameter editor
        rather than the full Indicator Settings dialog.'
  - subject: Operations
    clauses:
    - fact: Save/Load(Replace)/Append/Delete, the same convention as `FilterTemplate` and `IndicatorSettingsDialogViewModel`'s
        Library-mode templates.
    - fact: '`LoadTemplateAsync` clears `Channels` first;'
    - fact: '`AppendTemplateAsync` adds non-destructively, skipping a Price channel whose field is already included (the `IncludeOpen`/`IncludeHigh`/`IncludeLow`/`IncludeClose`
        flags are the single-flag-per-field existence SSoT for Price channels) while an Indicator channel may duplicate freely.'
  - subject: FeatureChannelRowViewModel
    clauses:
    - fact: one row of the composed list.
    - fact: '`ToChannel()` materializes a wire `FeatureChannel`;'
    - fact: '`FromChannel(FeatureChannel, IIndicatorFactory)` rebuilds a row (template load/append/preview), formatting `Label`
        via `FeatureChannelConverter.BuildIndicatorLabel` so a loaded row looks identical to one added interactively.'
  - subject: BuildFeatureSpec()
    value: composes the current rows into a `FeatureSpec` in list order, `null` when no channels are selected.
  - subject: Validation
    clauses:
    - fact: '`ITemplateService.ValidateAsync` REQUIRED before Save/Load/Append.'
    - fact: Invalid templates block the operation and surface a toast notification via `IToastNotificationService`.
```

### Backtest Condition Template Infrastructure

```yaml
id: api_specification_0109_backtest_condition_template
kind: api_data
scope: 13. Parameter & Metadata Infrastructure / Backtest Condition Template Infrastructure
definition:
  items:
  - subject: Model
    clauses:
    - fact: '`BacktestConditionTemplate` inherits `TemplateBase`.'
    - fact: '`TemplateType` = `TemplateType.BacktestCondition`.'
    - fact: Holds `BacktestConditionTreeDto` (`ConditionTree` property) and optional `BacktestRiskManagementSettingsDto` (`RiskManagement` property).
  - subject: Purpose
    value: Persists and restores reusable backtest signal conditions and risk management parameters for strategy backtesting.
  - subject: Storage
    value: '`Data/Templates/BacktestConditions/{guid}.json` via `ITemplateService`, keyed by `TemplateType.BacktestCondition`.'
  - subject: UI Entry Point
    clauses:
    - fact: '`BacktestIndicatorSelectionViewModel` (`StockAnalyzer.Avalonia.ViewModels.Backtest`), accessible via "Templates" under "Volume" in the Indicator Selection tab.'
    - fact: 'Provides Save, Load, Append, and Delete operations mediated by `TemplateCrudHelper<BacktestConditionTemplate>`.'
  - subject: Operations
    clauses:
    - fact: '`SaveTemplateAsync` creates or updates a template using the active condition tree DTO and risk settings DTO.'
    - fact: '`LoadTemplateAsync` clears and replaces the active condition tree with the template conditions.'
    - fact: '`AppendTemplateAsync` non-destructively merges template conditions into active canonical root groups while checking `ConditionTree.MaxNodes` limit.'
    - fact: '`DeleteTemplateAsync` deletes the template from storage and collection, updating active selection.'
  - subject: Preview
    clauses:
    - fact: '`SelectedTemplateConditionPreviewSections` generates a structured preview card showing localized section titles (`Backtest_Template_Root_{RootName}`) and formatted comparison expressions.'
```

### Chart Image Export Infrastructure

```yaml
id: api_specification_0110
kind: api
scope: 13. Parameter & Metadata Infrastructure / Chart Image Export Infrastructure
definition:
  items:
  - subject: Contracts
    items:
    - subject: IChartImageExportService
      value: '`StockAnalyzer.Avalonia.Services.Export.IChartImageExportService` (`RenderChartImageAsync`, `RenderChartPreviewAsync`, `ExportToFileAsync`, `CopyToClipboardAsync`).'
    - subject: ILayeredChartImageExportService
      value: '`StockAnalyzer.Avalonia.Services.Export.ILayeredChartImageExportService` (`RenderLayeredChartImageAsync`, `RenderLayeredChartPreviewAsync` drawing via `LayeredDrawingScene`; null scene yields legacy output).'
  - subject: Models
    items:
    - subject: ChartImageExportLimits
      value: 'SSoT constants in `StockAnalyzer.Core.Models.Export` owning bounds and presets (`MinCustomDimension = 100`, `MaxDimensionLimit = 8192`, `MinServiceDimension = 1`, `MinQuality = 10`, `MaxQuality = 100`, `DefaultQuality = 90`, `HeaderBannerHeight = 52f`, `FallbackBaseWidth = 800.0`, `FallbackBaseHeight = 600.0`, HD `1280x720` / FHD `1920x1080` / 4K `3840x2160` targets).'
    - subject: ImageExportFormat
      value: Enum `Png`, `Jpeg`, `Webp`.
    - subject: ChartExportSizeMode
      value: Enum `CurrentWindow`, `Preset1280x720`, `Preset1920x1080`, `Preset3840x2160`, `Custom`.
    - subject: ExportCrosshairAnchor
      value: 'Readonly record struct `(DateTime? Timestamp, decimal Price, int CandleIndex, double NormalizedX, double NormalizedY)` in `StockAnalyzer.Core.Models.Export` for resolution-independent crosshair re-projection.'
    - subject: ChartImageExportOptions
      value: 'DTO specifying `Format`, `Scale`, `SizeMode`, `Quality` (`ChartImageExportLimits.DefaultQuality = 90`; `1-100` in service, `10-100` in UI), `ThemeMode`, `OverrideThemeColors`, visual header banner toggles, `EmbedFileMetadata`, `IncludeCrosshair`, `CustomWidth`/`CustomHeight` (direct pixel canvas dimensions with `Scale = 1.0f` and automatic layout/transform reflow; `MaxDimensionLimit = 8192`), and optional `CrosshairAnchor`.'
    - subject: ChartImageMetadata
      value: 'DTO holding `Symbol`, `CompanyName`, `Timeframe`, `StartDate`, `EndDate`, `IndicatorsSummary`, `GeneratedAt` (OS-local `DateTime.Now`, rendered with explicit `(zzz)` offset in header watermark), `ApplicationName`, `Version`, and `DetailedJson`.'
  - subject: Core Services & Encoders (`StockAnalyzer.Core.Services.Export`)
    items:
    - subject: ChartImageMetadataFormatter
      value: 'SSoT normalizing/trimming `ChartImageMetadata` text fields (`TrimOrEmpty`, `FormatDateRange`, `FormatSoftware`, `BuildEntries`) with `CultureInfo.InvariantCulture` formatting shared across PNG, JPEG, and header rendering.'
    - subject: PngMetadataEncoder
      value: 'Pure-C# PNG `iTXt` (UTF-8) chunk injector (`InjectMetadata`) inserting normalized metadata before `IEND`.'
    - subject: JpegMetadataEncoder
      value: 'Pure-C# JPEG `APP1` EXIF injector (`InjectMetadata`) writing Little-Endian TIFF IFD0 (`ImageDescription`, `Software`, `DateTime`, `ExifIfdPointer`) and Exif Sub-IFD (`DateTimeOriginal`, `UserComment` with `"UNICODE\0"` + UTF-16LE JSON via `JavaScriptEncoder.UnsafeRelaxedJsonEscaping`) using `CultureInfo.InvariantCulture` dates and `ChartImageMetadataFormatter` helpers, enforcing `65,533`-byte `APP1` payload limit with UTF-16 surrogate-pair-safe truncation.'
    - subject: ChartExportFileNameGenerator
      value: 'Sanitized file name builder (`{Ticker}-{Company}-{Date}.{ext}` using `CultureInfo.InvariantCulture`) and default folder resolver (`MyPictures` -> `UserProfile` -> `Directory.GetCurrentDirectory()`), avoiding `Data/Notes/Attachments`.'
```

---

## 14. Formula Notation & Numerical Stability Conventions

### Symbol Conventions

```yaml
id: api_specification_0111
kind: api
scope: 14. Formula Notation & Numerical Stability Conventions / Symbol Conventions
definition:
  items:
  - subject: Price[i]
    value: Close price at index $i$.
  - subject: '`High[i]`, `Low[i]`, `Volume[i]`'
    value: High, Low, Volume at index $i$.
  - subject: '`SMA(X, N)`, `EMA(X, N)`'
    value: Simple and Exponential Moving Averages of $X$ over $N$ periods.
  - subject: StdDev(X, N)
    value: Standard Deviation of $X$ over $N$ periods.
```

### Numerical Stability Guard Patterns
[api_specification_resource_077](formula_code_reference_policy.md#api_specification_resource_077)

---

## 15. Rendering Pipeline & Invalidation Flags

### RenderReason (Bit-flags Enum)

```yaml
id: api_specification_0112
kind: api
scope: 15. Rendering Pipeline & Invalidation Flags / RenderReason (Bit-flags Enum)
definition:
  items:
  - subject: StockAnalyzer.Core.Models.RenderReason
  - subject: DataChanged
    clauses:
    - fact: Data structure/value changed.
    - fact: Requires indicator recalculation and path reconstruction.
  - subject: ViewportChanged
    clauses:
    - fact: Zoom or pan changed.
    - fact: Requires coordinate transform recalculation.
  - subject: VisualChanged
    clauses:
    - fact: Color, thickness, or visibility changed.
    - fact: Redraws existing paths without recalculation.
  - subject: SelectionChanged
    clauses:
    - fact: Selection state changed.
    - fact: Redraws markers.
  - subject: ForceRedraw
    value: Invalidates all caches and performs full redraw.
```

### Request API
[api_specification_resource_078](formula_code_reference_policy.md#api_specification_resource_078)

---

## 16. Drawing Tool Data Structures & Inspection API

### DrawingCalculatedValue

```yaml
id: api_specification_0113
kind: api
scope: 16. Drawing Tool Data Structures & Inspection API / DrawingCalculatedValue
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.DrawingCalculatedValue` (readonly record struct; moved from StockAnalyzer.Avalonia.Drawing on 2026-11-12 so that StockAnalyzer.McpServer can return it; the definition is unchanged):'
  - subject: Key
    value: string (unique identifier for metric, e.g. "Entry", "Target", "Stop", "RiskReward", "ATR_Entry", "VWAP", "POC")
  - subject: Label
    value: string (UI display label)
  - subject: NumericValue
    value: decimal? (raw numerical value for calculations)
  - subject: FormattedText
    value: string (formatted value with units/deltas for display)
  - subject: Color
    value: IndicatorColor (visual badge color matching drawing tool part)
```

### IDrawingCalculatedValuesProvider

```yaml
id: api_specification_0114
kind: api
scope: 16. Drawing Tool Data Structures & Inspection API / IDrawingCalculatedValuesProvider
definition:
  items:
  - subject: StockAnalyzer.Avalonia.Drawing.IDrawingCalculatedValuesProvider
```

[api_specification_resource_079](formula_code_reference_policy.md#api_specification_resource_079)

### DrawingCalculationContext

```yaml
id: api_specification_0115
kind: api
scope: 16. Drawing Tool Data Structures & Inspection API / DrawingCalculationContext
definition:
  items:
  - value: '`StockAnalyzer.Avalonia.Drawing.DrawingCalculationContext` (readonly record struct):'
  - subject: Candles
    value: '`IReadOnlyList<CoreCandleData>?`'
  - subject: IndicatorResults
    value: '`IReadOnlyDictionary<string, IIndicatorResult>?`'
  - subject: IndicatorSettings
    value: '`IReadOnlyList<CoreIndicatorSettings>?`'
  - subject: Symbol
    value: '`string`'
  - subject: HasCandles
    value: bool
  - subject: HasIndicators
    value: bool
  - subject: TryGetIndicatorResult(string indicatorId, out IIndicatorResult? result)
    value: bool
  - subject: TryGetFirstIndicatorResultByType(string typeName, out IIndicatorResult? result, out CoreIndicatorSettings? settings)
    value: bool
```

### DrawingMath

```yaml
id: api_specification_0164
kind: api
scope: 16. Drawing Tool Data Structures & Inspection API / DrawingMath
definition:
  items:
  - value: '`StockAnalyzer.Avalonia.Drawing.DrawingMath` (static class; the four pure members below keep their signatures and forward to `StockAnalyzer.Core.Drawing.DrawingValueMath`, the single definition, see api_specification_0222; `GetScreenXFromOffsetDays` needs ICoordinateTransform and stays here):'
  - subject: InterpolatePrice(ChartPoint p1, ChartPoint p2, DateTime timestamp)
    value: 'decimal (linearly interpolates or extrapolates price at timestamp with dt < 1e-4 safety guard)'
  - subject: InterpolatePrice(DateTime t1, decimal p1, DateTime t2, decimal p2, DateTime timestamp)
    value: 'decimal (linearly interpolates or extrapolates price between two time-price coordinates)'
  - subject: CalculateSlopePerDay(ChartPoint p1, ChartPoint p2)
    value: 'decimal? (returns price change per 24 hours, or null if duration is near zero)'
  - subject: CalculateSlopePerDay(DateTime t1, decimal p1, DateTime t2, decimal p2)
    value: 'decimal? (returns price change per 24 hours between two time-price coordinates)'
  - subject: CalculatePercentageChange(decimal startPrice, decimal endPrice)
    value: 'decimal (percentage change with 0m divisor guard)'
  - subject: SafeAddSeconds(DateTime time, double seconds)
    value: 'DateTime (safely adds seconds clamped to DateTime.MinValue / DateTime.MaxValue, immune to ArgumentOutOfRangeException, NaN, or Infinity)'
```

### DrawingValueCatalog (Core)

```yaml
id: api_specification_0222
kind: api
scope: 16. Drawing Tool Data Structures & Inspection API / DrawingValueCatalog (Core)
definition:
  items:
  - subject: namespace StockAnalyzer.Core.Drawing (StockAnalyzer.Core/Drawing)
    value: 'UI-free calculation of the Data-tab values of drawing tools; used by the GUI drawing objects (GetCalculatedValues delegates) and by the MCP tools sa_calculate_drawing_values and sa_get_chart_drawings'
  - subject: DrawingAnchor
    value: 'readonly record struct (DateTime Time, decimal Price): a control point in chart coordinates, never a screen coordinate'
  - subject: DrawingValueOptions
    value: 'readonly record struct; every omitted argument is the GUI default (default(DrawingValueOptions) is all zero and is not used). Properties: ShowExtensions (FibonacciRetracement: the extension level table), PitchforkKind (Pitchfork), StdDevMultiplier (RegressionTrend band, default RegressionTrendValues.DefaultStdDevMultiplier 2.0), ExtendRight (RegressionTrend), PriceSource (AnchoredVWAP, default Typical), ShowBand1 and Band1Multiplier (default 1.0), ShowBand2 and Band2Multiplier (default IndicatorDefaultConstants.VwapStdDevMultiplier 2.0) (AnchoredVWAP), PivotPeriod (default Day) and PivotExtendMode (default None) (ClassicPivotPoints), IndicatorValueAtEntry (LongPosition and ShortPosition: the ATR the stop was bound to, adds the ATR item; null for none), ProjectionTargets (TargetPriceProjection: which of the five projections are shown; null shows all five), DistributionDataMode (default LogReturn), DistributionPriceSource (default PriceType.Close), DistributionBinningRule (default FreedmanDiaconis), DistributionFixedBinCount (default 20, range [5, 100]), DistributionReferenceDistribution (default Normal), DistributionOverrideStudentTDegreesOfFreedom (default false), DistributionStudentTDegreesOfFreedom (default 5.0, range [2.1, 1000]), DistributionGevShapeParameter (default 0, range [-0.5, 0.45]), DistributionBandwidthMultiplier (default 1.0, range [0.25, 4.0]), GarchForecastBars (GarchVolatilityCone: default GarchVolatilityConeValues.DefaultHorizon 20, range [5, 100]), RegimeCardPeriodsPerYear (RangeRegimeDiagnosticCard: default RangeRegimeDiagnosticCardValues.DefaultPeriodsPerYear), GarchPriceSource (GarchVolatilityCone: default PriceType.Close, independent of PriceSource; stored key priceSource). DrawingStoredOptions.Read gives the options of a saved object'
  - subject: DrawingValueRequest
    value: 'readonly record struct (IReadOnlyList<DrawingAnchor> Points, DateTime Timestamp, decimal? CurrentPrice, IndicatorColor Color, DrawingValueOptions Options, IReadOnlyList<CoreCandleData>? Candles = null); Points.Count equals the descriptor PointCount, guaranteed by the caller; Candles (oldest first) is read only by the tools whose descriptor has RequiresCandles, and such a tool given null returns no values'
  - subject: DrawingValueDescriptor
    value: 'sealed record (string Name, int PointCount, Func<DrawingValueRequest, IReadOnlyList<DrawingCalculatedValue>> Calculate, string StoredTypeName, bool RequiresCandles = false); Name equals the ChartObjectType member name; StoredTypeName is the class name of the chart object that a saved drawing document stores as its TypeName (AngleTool is AngleObject, AnchoredVWAP is AnchoredVwapObject, LongPosition and ShortPosition are both LongShortPositionObject), pinned to the real classes by a guard test in StockAnalyzer.Avalonia.Tests; RequiresCandles is true for RegressionTrend, AnchoredVWAP, ClassicPivotPoints, DatePriceRange, DistributionRange, GarchVolatilityCone and RangeRegimeDiagnosticCard'
  - subject: DrawingValueCatalog
    value: 'static class: All (IReadOnlyList<DrawingValueDescriptor>, 29 tools in the fixed order TrendLine, Ray, HorizontalLine, VerticalLine, Arrow, PriceLabel, FibonacciRetracement, FibonacciFan, FibonacciExpansion, FibonacciChannel, ParallelChannel, GannFan, GannBox, SineLine, TimeCycles, Pitchfork (3 points; appended 2026-11-15, owner decision D-9 A), AngleTool (2), GannSquareOfNine (1), TargetPriceProjection (3), LongPosition (3), ShortPosition (3), RegressionTrend (2), AnchoredVWAP (1), ClassicPivotPoints (1), CrossLine (1), DatePriceRange (2, RequiresCandles), DistributionRange (2, RequiresCandles), GarchVolatilityCone (2, RequiresCandles, StoredTypeName GarchVolatilityConeObject), RangeRegimeDiagnosticCard (2, RequiresCandles, StoredTypeName RangeRegimeDiagnosticCardObject); the eight after Pitchfork were appended by the phases 2 and 3 of the headless drawing values, CrossLine and DatePriceRange on 2026-11-19, owner decision D-7 A of the WebAI gap review, DistributionRange on 2026-11-26, GarchVolatilityCone and RangeRegimeDiagnosticCard on 2026-11-27), bool TryGet(string? name, out DrawingValueDescriptor descriptor) (ordinal, case-sensitive; null or unknown name returns false), bool TryGetStored(string? storedTypeName, string? savedToolName, out DrawingValueDescriptor descriptor) (finds the tool of a saved object by its StoredTypeName; LongShortPositionObject serves two tools and is told apart by the saved tool name; false for an unknown type name or for a shared class whose saved tool name names none), and the name constants TrendLineName, RayName, HorizontalLineName, VerticalLineName, ParallelChannelName, LongPositionName and ShortPositionName (the only definitions of those names for the layers that branch on them)'
  - subject: StockAnalyzer.Core.Drawing.Values.{Tool}Values.Calculate
    value: 'static per-tool calculator, the single definition of the values of that tool; parameters are the anchors, then the timestamp, the current price, the colour and the options the tool reads; the level tables (for example FibonacciRetracementValues.DefaultLevels) are read-only spans the GUI object copies for drawing; an empty list means the control points cannot define the tool (equal times for fan, channel and Gann fan, a period under 1 second for sine line and time cycles)'
  - subject: StockAnalyzer.Core.Drawing.Values.PitchforkValues and PitchforkKind (the sixteenth DrawingValueCatalog tool)
    value: 'PitchforkKind enum (Andrews = 0, Schiff = 1, ModifiedSchiff = 2; same members and numbers as the GUI PitchforkType, pinned by a test). static GetAnchor(kind, DrawingAnchor p1, DrawingAnchor p2), GetMedianPoint(DrawingAnchor p2, DrawingAnchor p3), and GetParallelAnchor(DrawingAnchor p2, DrawingAnchor median, decimal factor) (M + f*(P2 - M) in ticks/decimal) define the geometry in chart coordinates (mid time = first time plus half the calendar seconds, mid price = mean of the two prices, decimal); the GUI projects the anchor, the median point and the base point Q(f) with ICoordinateTransform for Render and HitTest. static Calculate(kind, p1, p2, p3, DateTime timestamp, IndicatorColor color) returns UpperLine, MedianLine, LowerLine (price at the timestamp: with Med(x) = the straight line through the anchor and the median point, offset2 = p2 - Med(t2) and offset3 = p3 - Med(t3) measured at the time of each control point, UpperLine = Med(t) + Math.Max(offset2, offset3), LowerLine = Med(t) + Math.Min(offset2, offset3), so the two outer values are the prices of the lines through P2 and P3 parallel to the median line and UpperLine >= LowerLine; owner decision D-1 A, 2026-11-16) and ForkType (text, null number); the texts use DrawingValueFormat.Culture. The tool is in DrawingValueCatalog (name Pitchfork, 3 points, kind from DrawingValueOptions.PitchforkKind), so sa_calculate_drawing_values offers it with the argument pitchforkKind. The GUI additional lines use the screen vector of the median line as direction (DRAWING_TOOLS_SPEC, decision D-3 B); the former Core function OffsetByMedianVector (origin + (M - A) in chart coordinates) was removed because nothing used it'
  - subject: Core calculators of the eight tools appended to DrawingValueCatalog (StockAnalyzer.Core.Drawing.Values)
    value: 'AngleToolValues.Calculate(p1, p2, timestamp, color) (LinePrice, PriceDelta). GannSquareOfNineValues.Calculate(start, color) (Base, then Res_{label} and Sup_{label} for the factors 0.25 to 2.0 in steps of 0.25, labels 45 to 360 degrees, published as Factors and Labels; the level is (Sqrt(price) +/- factor) squared evaluated in double and each result is narrowed once through IndicatorCalculationHelper.ToDecimalOrNull, so a level the decimal range cannot hold is omitted and the call never throws; a negative base price gives no values; a support exists only while Sqrt(price) - factor is positive). TargetPriceProjectionValues (Targets(points, selection), Calculate(points, currentPrice, color, ProjectionTargetSelection); keys Target_V, Target_N, Target_%, Target_E, Target_NT; MaxTargets 5). LongShortPositionValues.Calculate(entry, stop, target, entryColor, targetColor, stopColor, indicatorValueAtEntry) (Entry, Target, Stop, RiskReward; it never refuses a point order, IsOrdered(entry, stop, target, isLong) reports the valid order Stop < Entry < Target for a long and Target < Entry < Stop for a short and the caller decides). RegressionTrendValues (Fit(candles, time1, time2), Calculate(fit, timestamp, stdDevMultiplier, extendRight, color); keys include RegressionCenter, RegressionUpper2, RegressionLower2, Slope, StdDev). AnchoredVwapValues (Calculate from bars: the curve starts at the first bar at or after the anchor time and no such bar gives no values; MatchedIndex returns the latest curve point when no point is at or before the time, as the GUI always did, so a causal caller passes only the bars up to the evaluation time and an anchor after the last bar passed gives no values; MinBandMultiplier and MaxBandMultiplier are IndicatorDefaultConstants.VwapMinStdDevMultiplierDecimal and VwapMaxStdDevMultiplierDecimal, from which the double forms used in attributes are derived). ClassicPivotPointsValues (GetPeriodBoundaries, TryCompute, Calculate; the levels HBOP, R2, R1, Pivot, S1, S2, LBOP, then Period and ExtendLines). Item keys, labels and order are those of the Data tab'
  - subject: StockAnalyzer.Core.Drawing.DrawingStoredOptions, LineExtendMode and DrawingContextNames.Standard
    value: 'DrawingStoredOptions (static) reads the options of a saved drawing object from its style and parameters dictionary without Avalonia, with the keys the Avalonia codec writes (including type, showExtensions, pitchforkType, stdDevMultiplier, extendRight, priceSource, showBand1..2, period, extendMode, channelMode, isVisible, indicatorValueAtEntry, projection flags, and DistributionRange keys dataMode, binningRule, fixedBinCount, referenceDistribution, overrideStudentTDegreesOfFreedom, studentTDegreesOfFreedom, gevShapeParameter, bandwidthMultiplier): Read(parameters) gives the DrawingValueOptions (a missing or unreadable key keeps the GUI default; DistributionPriceSource defaults to PriceType.Close independently of AnchoredVWAP PriceSource), ReadTool gives the saved tool name of a LongShortPositionObject, IsVisible (default true), ReadLineExtendMode (default None) and ReadChannelMode (default Parallel); a round-trip test in StockAnalyzer.Avalonia.Tests saves real objects and reads them back. LineExtendMode (None 0, Right 1, Left 2, Both 3) is defined in StockAnalyzer.Core/Drawing/LineExtendMode.cs (moved from StockAnalyzer.Avalonia on 2026-11-17, members and numbers unchanged) and is the saved extend mode of a TrendLine. DrawingContextNames.Standard (StockAnalyzer.Core.Models.Drawing) names the drawing context of the candle, bar and Heikin-Ashi charts and is the default context of the MCP tools'
  - subject: DrawingValueMath
    value: 'static class: InterpolatePrice, CalculateSlopePerDay, CalculatePercentageChange, SafeAddSeconds (same contracts as DrawingMath, api_specification_0164); internal const MinTimeDeltaSeconds = 1e-4 (seconds: interpolation and the two-point fan, channel and parallel-channel calculators) and MinSlopeTimeDeltaDays = 1e-4 (days = 8.64 s: slope) and MinPeriodSeconds = 1.0 (seconds: the period of the time cycles and the sine line) and SecondsPerDay = 86400.0, the only definitions of the thresholds and of the day length'
  - subject: DrawingValueFormat.CultureName and DrawingValueFormat.Culture
    value: 'CultureName is "en-US", the culture the GUI formats the value texts with; Culture is the static readonly CultureInfo of that name, passed by every {Tool}Values.Calculate to each text, key and label conversion, so a caller never sets the thread culture (InvariantCulture is not used: its percent pattern differs)'
  - subject: TimeCyclesValues.Calculate NextCycle
    value: 'k = floor(elapsedSeconds / intervalSeconds) + 1, NextCycle = SafeAddSeconds(p1.Time, k * intervalSeconds): the first cycle boundary strictly after the time (a time on a boundary starts a new cycle); intervals under 1 second give no values'
  - subject: Core Drawing Calculators outside DrawingValueCatalog (`DisjointChannelValues`, `ElliottWaveValues`; `CrossLineValues` and `DatePriceRangeValues` are catalog tools since 2026-11-19)
    value: '`CrossLineValues`, `DisjointChannelValues`, `DatePriceRangeValues` (fixed 10-item `DrawingCalculatedValue[]`: `PriceDelta`, `PriceChangePercent`, `BarCount`, `CalendarDays`, `TotalVolume`, `AverageVolume` formatted via `DrawingValueFormat.Culture` with fixed 2-decimal delta/percent and `N0` volume, then `HighestHigh` and `LowestLow` (`F3`), `MaxDrawdown` (close-based fall from the running peak close, positive `{v:F2}%`) and `Volatility` (sample standard deviation of the close-to-close log returns, percent per bar, not annualised, defined from 3 bars, `{v:F2}%`), each `null` with the text `-` when not defined; computed by `RangeRiskMath.Compute` in one allocation-free pass that never throws, a fall that does not fit a decimal gives `null`; the array positions are published as `DatePriceRangeValues.BaseValueCount`, `HighestHighIndex`, `LowestLowIndex`, `MaxDrawdownIndex`, `VolatilityIndex`, `ValueCount`), and `ElliottWaveValues` (`ValidateImpulse` returning `ElliottWaveValidationResult`, and `Calculate` returning a fixed 4-item `DrawingCalculatedValue[]`: `Wave2Retracement`, `Wave3ToWave1Ratio`, `Wave4Retracement`, `RuleStatus`) run headlessly in `StockAnalyzer.Core.Drawing.Values` for GUI DataWindow delegation; `DisjointChannelValues.GetCenterLine(p1, p2, p3, p4)` additionally returns the two end points of the drawn centre line as `(DrawingAnchor Start, DrawingAnchor End)` (time = integer tick mean of P1/P3 and of P2/P4, price = `Mid` at that time, so the line lies on the `Mid` value; owner decision D-2 B, 2026-11-16); `DisjointChannelValues` and `ElliottWaveValues` are not in `DrawingValueCatalog` (`sa_calculate_drawing_values` does not offer them); `CrossLineValues` and `DatePriceRangeValues` are the catalog tools 25 and 26 since 2026-11-19 (owner decision D-7 A of the WebAI gap review, which replaced U-17 A for these two).'
  - subject: StockAnalyzer.Core.Analysis.DistributionRangeCalculator and StockAnalyzer.Core.Drawing.Values.DistributionRangeValues (27th catalog tool)
    value: '`DistributionRangeCalculator.Calculate` (`StockAnalyzer.Core/Analysis/DistributionRangeCalculator.cs`) computes closed-range empirical statistics (`SampleCount`, `Mean`, `StdDev`, `Median`, `Iqr`, `Skewness`, `ExcessKurtosis`), density-normalized histogram bins (`FreedmanDiaconis` with `Sturges` fallback when `IQR <= 0`, `Sturges`, `Scott`, `FixedCount`, clamped `[5, 100]`), 128-point Gaussian KDE over `[min(x), max(x)]`, and 12 continuous reference PDFs from `DslProbabilityDistributionsMath` (`Normal`, `StudentT`, `Laplace`, `Logistic`, `Cauchy`, `Gev` with `xi` in `[-0.5, 0.45]`, `Uniform`, and positive-domain `LogNormal`, `Gamma`, `Weibull`, `Exponential`, `Pareto` guarding `DomainViolation` and Pareto left-endpoint `xm`). Chronological `WindowMoments` always runs before copying to `orderScratch` for destructive `OrderStatisticsMath` calls; uses `MathBufferLimits.StackAllocThreshold` (512) / `ArrayPool<double>.Shared` and `IndicatorCalculationHelper.ToDecimalOrNull`. `DistributionRangeValues.Calculate` / `FromResult` exports the fixed 9-item `DrawingCalculatedValue[]` (`SampleCount`, `Mean`, `StdDev`, `Median`, `IQR`, `Skewness`, `ExcessKurtosis`, `ReferenceDistribution`, `BinCount`) in `DrawingValueFormat.Culture`.'
  - subject: StockAnalyzer.Core.Drawing.ChannelMode and ParallelChannelValues.Calculate
    value: 'enum ChannelMode { Parallel = 0, FlatOpposite = 1 } (StockAnalyzer.Core/Drawing/ChannelMode.cs); ParallelChannelValues.Calculate takes it as an optional trailing argument (default Parallel, so the existing characterization golden is unchanged). In FlatOpposite the opposite edge is horizontal at the price of the third anchor, so the parallel price is that price and Channel Width is the absolute difference between it and the base line price at the queried time (it changes with the time). LineExtendMode is defined in Core (see DrawingStoredOptions); TrendLineValues does not read it and always returns the straight-line extrapolated price.'
```

### IIconDrawingService

```yaml
id: api_specification_0116
kind: api
scope: 16. Drawing Tool Data Structures & Inspection API / IIconDrawingService
definition:
  items:
  - subject: StockAnalyzer.Avalonia.Services.Drawing.IIconDrawingService
  - value: Interface contract for discovering, grouping, decoding, and caching chart icons from `Data/Drawings/Icon`.
  - subject: Supported file formats
    value: '`.ico`, `.icns`, `.png`, `.svg`.'
  - subject: IReadOnlyList<IconGroupInfo> GetGroups()
    value: Returns discovered icon group metadata list.
  - subject: IReadOnlyList<IconItemInfo> GetIcons(string? groupKey = null)
    value: Returns discovered icons filtered by group key (null or "ALL" returns all icons).
  - subject: IconItemInfo? ActiveIcon { get; set; }
    value: Currently active icon selected for placement via `IconBehavior`.
  - subject: SKBitmap? GetSkiaBitmap(string relativeOrFullPath)
    value: Returns cached 256x256 SkiaSharp bitmap for chart canvas rendering.
  - subject: Bitmap? GetAvaloniaBitmap(string relativeOrFullPath)
    value: Returns cached Avalonia bitmap for UI palette and layer panel thumbnails.
  - subject: void Refresh()
    value: Re-scans filesystem, clears caches, and updates icon collections.
```

### IconGroupInfo & IconItemInfo

```yaml
id: api_specification_0117
kind: api
scope: 16. Drawing Tool Data Structures & Inspection API / IconGroupInfo & IconItemInfo
definition:
  items:
  - value: '`StockAnalyzer.Avalonia.Services.Drawing.IconGroupInfo` (`sealed record`):'
  - subject: Key
    value: string (group identifier or subfolder name; "ALL" for root group).
  - subject: DisplayName
    value: string (localized group title).
  - subject: IsAll
    value: bool (true for root all-inclusive group).
  - value: '`StockAnalyzer.Avalonia.Services.Drawing.IconItemInfo` (`sealed record`):'
  - subject: RelativePath
    value: string (relative path from icon root directory).
  - subject: FullPath
    value: string (absolute filesystem path).
  - subject: Name
    value: string (icon display name derived from file name without extension).
  - subject: GroupKey
    value: string (associated group key).
```

### Icon Decoders

```yaml
id: api_specification_0118
kind: api
scope: 16. Drawing Tool Data Structures & Inspection API / Icon Decoders
definition:
  items:
  - value: '`StockAnalyzer.Avalonia.Services.Drawing.IcnsDecoder` (`static class`):'
  - value: Lightweight parser for Apple Icon Image (`.icns`) files without external dependencies.
  - subject: byte[]? ExtractLargestPng(string filePath)
    value: Reads file bytes and extracts highest-resolution embedded PNG chunk.
  - subject: byte[]? ExtractLargestPng(byte[] icnsBytes)
    value: Evaluates chunk magic headers (`ic07`, `ic08`, `ic09`, `ic10`, `icp4`), extracts largest PNG byte payload.
  - value: '`StockAnalyzer.Avalonia.Services.Drawing.SvgIconDecoder` (`static class`):'
  - value: Lightweight SVG vector parser and 256x256 SkiaSharp rasterizer.
  - subject: SKBitmap? RenderToSkBitmap(string filePath)
    value: Loads SVG file and rasterizes combined `<path>` elements.
  - subject: SKBitmap? RenderToSkBitmapFromXml(string svgXml)
    value: Parses SVG XML, combines path data (`SKPath.ParseSvgPathData`), scales to fit $256 \times 256$ bounds with deterministic
      native Skia disposal.
```

### IconObject

```yaml
id: api_specification_0119
kind: api
scope: 16. Drawing Tool Data Structures & Inspection API / IconObject
definition:
  items:
  - value: '`StockAnalyzer.Avalonia.Drawing.IconObject` (`IChartObject`, `IDisposable`):'
  - subject: Type
    value: '`ChartObjectType.Icon`.'
  - subject: CustomName
    value: string? (custom display label or file name stem fallback).
  - subject: Points
    value: '`List<ChartPoint>` (single coordinate anchor point at `Points[0]`).'
  - subject: IconPath
    value: string (relative or absolute icon path).
  - subject: FontSize
    value: double (rendered icon display size, default from `DrawingThemeContext.DrawingIconFontSize`, range 8.0–500.0).
  - subject: FontColor
    value: Color (color tint applied via `SKBlendMode.SrcIn` filter, synchronized to `Color`).
  - subject: FontOpacity
    value: double (opacity percentage, range 0.0–100.0, mapped to alpha channel $0 \dots 255$).
  - subject: Thickness
    value: double (implements `IChartObject`, default 1.0).
  - subject: IsSelected
    value: bool (renders dashed bounding box `_selectedBorderPaint` around icon bounds; selection handles suppressed for `Points[0]`).
  - subject: IsVisible
    value: bool (controls Skia canvas rendering and hit-testing).
  - subject: IsLocked
    value: bool (protects object from deletion).
  - subject: ZIndex
    value: int (render layering priority).
  - subject: MoveAxisMode
    value: '`DrawingMoveAxisMode` (`XY`, `X`, `Y`).'
  - subject: IsMoveAxisModeExplicit
    value: bool.
  - subject: AnchorPointIndex
    value: int.
  - subject: SkiaColor
    value: '`SKColor` (derived from `FontColor` and `FontOpacity`).'
  - subject: Render(SKCanvas canvas, ICoordinateTransform transform)
    value: ZeroAllocation Skia rendering using cached 256x256 `SKBitmap` resolved via `DrawingThemeContext.IconDrawingService`.
  - subject: HitTest(Point screenPoint, ICoordinateTransform transform, double tolerance)
    value: Rectangular hit-testing centered on `Points[0]` with tolerance.
  - subject: Translate(TimeSpan timeDelta, decimal priceDelta)
    value: Shifts anchor `Points[0]`.
  - subject: Dispose()
    value: Disposes cached `SKPaint` and `SKPathEffect` resources.
```

---

## 17. Spectral & Frequency Analysis Engine

### FftSpectrumAnalysis

```yaml
id: api_specification_0120
kind: api
scope: 17. Spectral & Frequency Analysis Engine / FftSpectrumAnalysis
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.FftSpectrumAnalysis` (pure C# static calculation engine):'
  - subject: MinSampleCount
    value: '4'
  - subject: CalculateSpectrum(IReadOnlyList<double> samples, bool applyDetrend = true, bool applyHanningWindow = true, double
      minPeriod = 2.0, double maxPeriod = double.MaxValue)
    value: '`FftSpectrumResult`'
  - subject: CalculateSpectrum(IEnumerable<CoreCandleData> candles, Func<CoreCandleData, double> priceSelector, bool applyDetrend
      = true, bool applyHanningWindow = true, double minPeriod = 2.0, double maxPeriod = double.MaxValue)
    value: '`FftSpectrumResult`'
  - subject: Amplitude scale of a bin
    value: 'Magnitude = scale * sqrt(re^2 + im^2) and Power = Magnitude^2. scale = 2/n for a one-sided bin (the mirrored bin carries the other half); the Nyquist bin of an even n (k = n/2, period 2 bars) has no mirrored partner and uses 1/n, as in FftProjectionAnalysis (owner decision 2026-11-04, D-9). Hann gain correction is not applied.'
```

### Data Structures

```yaml
id: api_specification_0121
kind: api
scope: 17. Spectral & Frequency Analysis Engine / Data Structures
definition:
  items:
  - subject: '`FftSpectrumBin` (sealed record)'
    value: '`BinIndex` (int), `Frequency` (double), `Period` (double), `Magnitude` (double), `Power` (double), `NormalizedPower`
      (double), `Phase` (double), `IsDominant` (bool)'
  - subject: '`FftSpectrumResult` (sealed class)'
    value: '`Bins` (`IReadOnlyList<FftSpectrumBin>`), `DominantBin` (`FftSpectrumBin?`), `DominantPeriod` (double), `DominantPower`
      (double), `SampleCount` (int)'
```

---

## 18. Discrete Fréchet Distance & Trajectory Projection Engine

### FrechetMath

```yaml
id: api_specification_0122
kind: api
scope: 18. Discrete Fréchet Distance & Trajectory Projection Engine / FrechetMath
definition:
  items:
  - value: '`StockAnalyzer.Core.MathUtils.FrechetMath` (pure C# static zero-allocation dynamic programming engine):'
  - subject: CalculateDiscreteFrechetDistance(ReadOnlySpan<double> p, ReadOnlySpan<double> q)
    value: '`double`'
    items:
    - value: Allocates 0 Bytes on GC heap for $\min(p.\text{Length}, q.\text{Length}) \le 512$ via `stackalloc double[M]`.
    - value: Fallback to `ArrayPool<double>.Shared.Rent` for $M > 512$.
  - subject: CalculateDiscreteFrechetDistance2D(ReadOnlySpan<(double T, double P)> p, ReadOnlySpan<(double T, double P)> q)
    value: '`double`'
```

### FrechetDistanceAnalysis

```yaml
id: api_specification_0123
kind: api
scope: 18. Discrete Fréchet Distance & Trajectory Projection Engine / FrechetDistanceAnalysis
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.FrechetDistanceAnalysis` (pure C# static pattern matching and trajectory projection
      engine):'
  - subject: MinSampleCount
    value: '3'
  - subject: EpsilonVariance
    value: '`1e-12`'
  - subject: EpsilonDenominator
    value: '`1e-6`'
  - subject: MinVolatilityScale
    value: '`0.2`'
  - subject: MaxVolatilityScale
    value: '`5.0`'
  - subject: MinRelativeReturn
    value: '`-0.9999m`'
  - subject: MaxRelativeReturn
    value: '`10.0m`'
  - subject: PredictionBandMultiplier
    value: '`1.96`'
  - subject: CalculateProjection(IReadOnlyList<CoreCandleData> candles, int queryStartIndex, int queryEndIndex, int horizon,
      PriceType priceType = PriceType.Close, TimeSpan timeframeSpan = default)
    value: '`FrechetProjectionResult?`'
    items:
    - subject: Strict no-lookahead condition
      value: $s \le \text{queryStartIndex} - \text{length} - \text{horizon}$.
    - subject: Flat query rejection
      value: returns `null` when $\sigma_{\text{query}} \le 10^{-12}$.
    - value: Returns `FrechetProjectionResult` containing `MatchedStartIndex`, `MatchedEndIndex`, `Distance`, and `Projections`
        (`IReadOnlyList<FrechetProjectionPoint>`).
```

### CoreFrechetOscillatorIndicator

```yaml
id: api_specification_0124
kind: api
scope: 18. Discrete Fréchet Distance & Trajectory Projection Engine / CoreFrechetOscillatorIndicator
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.Indicators.Advanced.CoreFrechetOscillatorIndicator` (`CoreIndicatorBase`):'
  - subject: IndicatorType
    value: '`IndicatorType.FrechetOscillator`'
  - subject: Parameters
    value: '`CoreFrechetOscillatorParameter` (`Period`: int, default 20; `Lag`: int, default 10; `PriceSource`: `PriceType`,
      default `Close`)'
  - subject: Flat Series Handling
    value: Both windows flat $\implies 0.0\text{m}$, single window flat $\implies \text{null}$.
```

### CoreArimaIndicator

```yaml
id: api_specification_0125
kind: api
scope: 18. Discrete Fréchet Distance & Trajectory Projection Engine / CoreArimaIndicator
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.Indicators.Advanced.CoreArimaIndicator` (`CoreIndicatorBase`):'
  - subject: IndicatorType
    value: '`IndicatorType.ARIMA`'
  - subject: Overlay
    value: '`true` (Main Chart Predictive Overlay)'
  - subject: Parameters
    value: '`CoreArimaParameter` (`P`: int [0, 5], default 1; `D`: int [0, 2], default 1; `Q`: int [0, 5], default 1; `Period`:
      int [10, 500], default 30; `PriceSource`: `PriceType`, default `Close`)'
  - subject: Mathematical Engine
    value: '`StockAnalyzer.Core.MathUtils.ArimaMath`'
  - subject: Autocovariance
    value: Biased sample autocovariance $\gamma_k = \frac{1}{N} \sum_{i=0}^{N-k-1} \tilde{Y}_i \tilde{Y}_{i+k}$ (positive
      semi-definiteness guaranteed).
  - subject: Estimation
    clauses:
    - fact: Levinson-Durbin recursion for AR(p);
    - fact: Hannan-Rissanen 2-stage regression with Gaussian elimination (pivot tolerance $10^{-12}$) for MA(q) with regression
        start index $t_0 = \max(p, m + q)$; `SelectBestArimaOrder` uses single-pass auxiliary AR($m^*$), unified common evaluation
        window $[t_{\text{start}}^* .. n - 1]$ (`nEff*`), and Schur-Cohn MA invertibility check (`|k_m| < 0.99`).
  - subject: ZeroAllocation
    value: '`ArrayPool<double>.Shared` buffer management in rolling hot path with `stackalloc` for matrix systems.'
  - subject: Fallback
    conditional_rule: On scale-invariant flat series ($\max(W) - \min(W) \le 10^{-9}$ or relative range $\le 10^{-9}$), degrees-of-freedom
      deficit ($N - t_0 \le p + q$), matrix singularity ($|diag| \le 10^{-12}$), or non-finite values, deterministically returns
      the last observed price $x_t$.
  - subject: Engine Distinction
    clauses:
    - fact: '1-step forecast (`CoreArimaIndicator` via `EstimateArimaForecast`): clamps coefficients to $\pm 2.0$ and uses auxiliary-AR residuals; matrix singularity and degrees-of-freedom deficit ($N - t_0 \le p + q$) return failure (`false`), falling back to $x_t$.'
    - fact: 'Multi-step forecast (`ProjectPricePath` / projection tools via `EstimateArimaMultiStepForecast`): routes standard sized `p + q >= 1` windows (`w >= ComputeMinimumStabilizedWindow`) through the shared stabilized `TryEstimateStabilizedArimaCore` kernel (maxAbs scaling, Householder QR OLS, Schur-Cohn root contraction `< 0.98`), while preserving outer compatibility (`p = 0, q = 0`, short windows `w < minWindow`, step cap `100`, `1e15` psi-variance clamp, and deterministic `false` return with fallback clear).'
    - fact: 'The $h=1$ forecast values of the two engines are not guaranteed to be identical.'
```

---

## 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine

### SsaDecompositionEngine

```yaml
id: api_specification_0126
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / SsaDecompositionEngine
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.SsaDecompositionEngine` (pure C# static SSA decomposition engine, SSoT):'
  - subject: MinSampleCount
    value: '4'
  - subject: MaxJacobiSweeps
    value: '50'
  - subject: JacobiConvergenceTolerance
    value: 1e-12
  - subject: DegenerateSeriesEpsilon
    value: 1e-10
  - subject: Decompose(ReadOnlySpan<double> input, int embeddingDimension, SsaDetrendMode mode)
    value: '`SsaDecompositionResult`'
  - subject: ComputeCausalEndpoint(ReadOnlySpan<double> input, int embeddingDimension, int numComponents, SsaDetrendMode detrendMode)
    value: '`double`'
  - subject: Scratch buffers (Decompose, ComputeCausalEndpoint, SsaProjectionAnalysis, SsaSupportResistanceEngine, SsaAnomalyDetectionEngine)
    value: 'The detrended series (n doubles) and the w-correlation matrix (r * r doubles) use `stackalloc` only up to `MathBufferLimits.StackAllocThreshold` (512 doubles) and `ArrayPool<double>.Shared` above it, returned in `finally`; the output is bit-identical on both paths. A rented array is sliced to the exact length and fully written before it is read.'
  - subject: Detrend(ReadOnlySpan<double> input, Span<double> destination, SsaDetrendMode mode, out double slope, out double
      intercept)
    value: Closed-form OLS linear regression / endpoint / none detrending.
  - subject: BuildLagCovarianceMatrix(ReadOnlySpan<double> input, int l, int k, double[,] destination)
    value: $L \times L$ trajectory covariance matrix $S = X X^T$.
  - subject: ComputeJacobiEigensystem(double[,] a, int n, double[] d, double[,] v)
    value: Cyclic Jacobi eigensystem with non-negative eigenvalue clamping ($\max(0.0, d[i])$) and deterministic eigenvector
      sign normalization ($V[0, j] \ge 0$).
  - subject: ReconstructGroup(ReadOnlySpan<double> input, int l, int k, ReadOnlySpan<int> componentIndices, double[,] eigenvectors,
      Span<double> destination)
    value: Anti-diagonal Hankelization (diagonal averaging).
  - subject: '`SsaDecompositionResult` (sealed record)'
    value: '`Eigenvalues` (`double[]`), `SingularValues` (`double[]`), `Eigenvectors` (`double[,]`), `ComponentEnergies` (`double[]`),
      `SortedIndices` (`int[]`), `EffectiveRank` (`int`), `Slope` (`double`), `Intercept` (`double`), `IsDegenerate` (`bool`).'
```

### ArimaProjectionAnalysis

```yaml
id: api_specification_0127
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / ArimaProjectionAnalysis
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.ArimaProjectionAnalysis` (pure C# ARIMA multi-step trajectory projection and Box-Jenkins
      forecast error variance cone engine):'
  - subject: CalculateProjection(IReadOnlyList<CoreCandleData> candles, int startIndex, int endIndex, int p = 1, int d = 1,
      int q = 1, PriceType priceSource = PriceType.Close, int futureSteps = 20, TimeSpan timeframeSpan = default, bool showConfidenceBand
      = true, decimal confidenceMultiplier = 2.0m, bool autoSelectOrder = false, int maxAutoP = 3, int maxAutoQ = 3)
    value: '`ArimaProjectionResult`'
    items:
    - value: Zero-allocation price extraction via `PriceDataHelper.ExtractPrice` with `ArrayPool<double>.Shared`.
    - value: Optional Auto-ARIMA order selection via `ArimaMath.SelectBestArimaOrder` (`maxAutoP`, `maxAutoQ`) followed by multi-step recursive forecasting via `ArimaMath.EstimateArimaMultiStepForecast`.
    - subject: Box-Jenkins $\psi$-weight prediction error variance cone
      value: $\sigma^2(h) = \hat{\sigma}_\epsilon^2 \sum_{j=0}^{h-1} \psi_j^2$, with uncertainty band $\pm M \sigma(h)$ and
        non-negative lower bound display clamp.
    - value: C0 seamless continuity blending connecting $h=0$ to the last candle close of the selection range.
    - value: Fail-safe return of `ArimaProjectionResult.Empty` on insufficient degrees of freedom, sample size ($N \le d$),
        singular matrices, or non-invertible MA filters.
```

### Data Structures

```yaml
id: api_specification_0128
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / Data Structures
definition:
  items:
  - subject: '`ArimaProjectionResult` (sealed class)'
    value: '`ProjectedPoints` (`IReadOnlyList<Point>`), `UpperBandPoints` (`IReadOnlyList<Point>`), `LowerBandPoints` (`IReadOnlyList<Point>`),
      `P` (`int`), `D` (`int`), `Q` (`int`), `InnovationVariance` (`double`), `ResidualStdDev` (`double`), `TargetPrice` (`double`),
      `SampleCount` (`int`), `IsLowerBandClamped` (`bool`).'
```

### SsaProjectionAnalysis

```yaml
id: api_specification_0129
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / SsaProjectionAnalysis
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.SsaProjectionAnalysis` (pure C# static decomposition and recurrent/vector forecasting
      engine):'
  - subject: MinSampleCount
    value: '4'
  - subject: SsaDetrendMode
    value: '`LeastSquaresLinear` (0), `EndpointLinear` (1), `None` (2)'
  - subject: SsaForecastMode
    value: '`Recurrent` (0), `Vector` (1)'
  - subject: CalculateProjection(IReadOnlyList<double> samples, IReadOnlyList<DateTime> timestamps, int futureSteps = 20,
      TimeSpan timeframeSpan = default, int embeddingDimension = 10, int numComponents = 2, SsaDetrendMode detrendMode = SsaDetrendMode.LeastSquaresLinear,
      bool showConfidenceBand = true, decimal confidenceMultiplier = 2.0m, SsaForecastMode forecastMode = SsaForecastMode.Recurrent)
    value: '`SsaProjectionResult`'
    items:
    - value: Zero-allocation analytical OLS linear regression detrending (`LeastSquaresLinear`).
    - value: Pure C# cyclic Jacobi eigensystem decomposition via `SsaDecompositionEngine.Decompose`.
    - subject: 0-based indexing
      value: Input $x[0 \dots N-1]$ (latest $x[N-1]$), initial state $\mathbf{Z}_0 = [y_{N-L}, \dots, y_{N-1}]^T$, forecasts
        $\hat{x}_{N-1+h}$ ($h = 1 \dots H$).
    - value: Recurrent forecasting (LRR) and Vector SSA subspace projection extrapolation modes.
    - value: Tikhonov Ridge-regularized Linear Recurrence Relation with stability guard ($\nu^2 = \min(\nu^2, 0.99999)$, $\text{denom}
        = \max(1-\nu^2, 10^{-4}) + 10^{-6}$).
    - subject: Time-scaled prediction uncertainty diffusion band
      value: $W_h = \text{stdDev} \times \sqrt{1 + h/L} \times M$ (applied identically to both Recurrent and Vector modes).
```

### Data Structures

```yaml
id: api_specification_0130
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / Data Structures
definition:
  items:
  - subject: '`SsaComponentInfo` (sealed record)'
    value: '`ComponentIndex` (int), `SingularValue` (double), `VarianceRatio` (double)'
  - subject: '`SsaProjectionResult` (sealed class)'
    value: '`ProjectedPoints` (`IReadOnlyList<Point>`), `UpperBandPoints` (`IReadOnlyList<Point>`), `LowerBandPoints` (`IReadOnlyList<Point>`),
      `ReconstructedPoints` (`IReadOnlyList<Point>`), `Components` (`IReadOnlyList<SsaComponentInfo>`), `ResidualStdDev` (double),
      `Slope` (double), `Intercept` (double), `SampleCount` (int), `FutureSteps` (int), `EmbeddingDimension` (int), `CumulativeVarianceRatio`
      (double), `NuSquared` (double), `IsStable` (bool)'
```

### SsaRankSelector

```yaml
id: api_specification_0131
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / SsaRankSelector
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.SsaRankSelector` (adaptive rank selection engine):'
  - subject: SsaRankSelectionMethod
    value: '`KaiserGuttman` (0), `ScreeMaxCurvature` (1), `CumulativeEnergy` (2)'
  - subject: DefaultTargetEnergy
    value: '`double` const `0.90` (default `targetEnergy` of both overloads; the drawing tools and `CoreSSAIndicator` pass this constant).'
  - subject: EstimateSignalRank(ReadOnlySpan<double> eigenvalues, SsaRankSelectionMethod method, double targetEnergy = 0.90,
      int maxRank = int.MaxValue)
    value: '`int`. `eigenvalues` MUST be in descending order.'
  - subject: EstimateSignalRank(SsaDecompositionResult decomposition, SsaRankSelectionMethod method, int maxRank, double targetEnergy = DefaultTargetEnergy)
    value: '`int`. Delegates to the (eigenvalues, sortedIndices) overload below. `SsaDecompositionResult.Eigenvalues` is in raw Jacobi order, so this overload reads the eigenvalues in descending order through `SsaDecompositionResult.SortedIndices` before selecting the rank.'
  - subject: EstimateSignalRank(double[] eigenvalues, int[] sortedIndices, SsaRankSelectionMethod method, int maxRank, double targetEnergy = DefaultTargetEnergy)
    value: '`int`. The single definition of "read the raw-order eigenvalues in descending order through `sortedIndices`" (owner decision R-11 = A); `SsaMultiComponentObject`, which builds its own lag matrix, calls it. Null arguments throw `ArgumentNullException`.'
  - subject: SsaDecompositionEngine.ClampEmbeddingDimension(int embeddingDimension, int sampleCount)
    value: '`int`. `Math.Clamp(embeddingDimension, MinEmbeddingDimension (2), Math.Max(MinEmbeddingDimension, sampleCount / 2))`; single definition used by every SSA engine, indicator (`CoreSSAIndicator`, `CoreSSAAnomalyIndicator`, `CoreSSACycleIndicator`, `CoreSSAEntropyIndicator`, `CoreSSASNRIndicator`, `CoreSSASqueezeIndicator`, `CoreSSAResidualBandIndicator`) and drawing (`SsaMultiComponentObject`, `SsaProjectionObject`); no copy of the formula remains (owner decision R-12 = A, completed 2026-11-17).'
```

### CoreSSAResidualBandIndicator

```yaml
id: api_specification_0132
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / CoreSSAResidualBandIndicator
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.Indicators.Volatility.CoreSSAResidualBandIndicator` (`CoreIndicatorBase`):'
  - subject: IndicatorType
    value: '`IndicatorType.SSAResidualBand`'
  - subject: IsOverlay
    value: '`true`'
  - subject: Parameters
    value: '`CoreSSAResidualBandParameter` (`WindowSize`: int, default 64; `EmbeddingDimension`: int, default 20; `NumComponents`:
      int, default 2; `Multiplier`: decimal, default 2.0; `SigmaMode`: `SsaResidualBandSigmaMode`, default `ExactDiagonalAverage`;
      `PriceSource`: `PriceType`, default `Close`)'
  - subject: Series
    value: '`Center` (main), `Upper`, `Lower`. The result is built by `CreateAutomaticResult`, so it also serves `BandWidth`
      (percentage), and the aliases `CenterBand`, `UpperBand`, `LowerBand`, `Center` (same values as Main / Upper / Lower),
      which the screener resolves by name. `IndicatorChartSuppression` keeps `BandWidth` and the four aliases off the price
      panel (`IsSuppressed`), and the four aliases out of the DataWindow (`IsDataWindowSuppressed`); `BandWidth` stays
      visible in the DataWindow. Drawn series: `Main`, `Upper`, `Lower`.'
```

### CoreSSACycleIndicator

```yaml
id: api_specification_0133
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / CoreSSACycleIndicator
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.Indicators.Oscillators.CoreSSACycleIndicator` (`CoreIndicatorBase`):'
  - subject: IndicatorType
    value: '`IndicatorType.SSACycle`'
  - subject: IsOverlay
    value: '`false`'
  - subject: Parameters
    value: '`CoreSSACycleParameter` (`WindowSize`: int, default 64; `EmbeddingDimension`: int, default 20; `DeltaPair`: double,
      default 0.25; `PriceSource`: `PriceType`, default `Close`)'
  - subject: Series
    value: '`Cycle` (main), `InPhase`, `Quadrature`, `Phase` (with sub-bin parabolic peak interpolation and amplitude norm
      zero guard)'
```

### CoreSSAEntropyIndicator

```yaml
id: api_specification_0134
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / CoreSSAEntropyIndicator
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.Indicators.Oscillators.CoreSSAEntropyIndicator` (`CoreIndicatorBase`):'
  - subject: IndicatorType
    value: '`IndicatorType.SSAEntropy`'
  - subject: IsOverlay
    value: '`false`'
  - subject: Parameters
    value: '`CoreSSAEntropyParameter` (`WindowSize`: int, default 64; `EmbeddingDimension`: int, default 20; `DetrendMode`:
      `SsaDetrendMode`, default `LeastSquaresLinear`; `PriceSource`: `PriceType`, default `Close`)'
  - subject: Series
    value: '`Values` (normalized Shannon spectral entropy $\in [0.0, 1.0]$)'
```

### CoreSSASqueezeIndicator

```yaml
id: api_specification_0135
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / CoreSSASqueezeIndicator
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.Indicators.Oscillators.CoreSSASqueezeIndicator` (`CoreIndicatorBase`):'
  - subject: IndicatorType
    value: '`IndicatorType.SSASqueeze`'
  - subject: IsOverlay
    value: '`false`'
  - subject: Parameters
    value: '`CoreSSASqueezeParameter` (`WindowSize`: int, default 64; `EmbeddingDimension`: int, default 20; `NumComponents`:
      int, default 2; `SsaMultiplier`: decimal, default 2.0; `AtrPeriod`: int, default 20; `AtrMultiplier`: decimal, default
      1.5; `MomentumPeriod`: int, default 12; `SqueezeThreshold`: decimal, default 1.0)'
  - subject: Series
    value: '`Momentum` (main / histogram), `SqueezeStatus` (1.0 = Squeeze ON, 0.0 = Squeeze OFF), `SqueezeRatio`'
  - subject: Numerical Narrowing & Null Handling
    value: 'Narrows double-precision `SqueezeRatio` and `Momentum` outputs once through `IndicatorCalculationHelper.ToDecimalOrNull` (non-finite or decimal-overflow inputs produce `null` for that bar, with `SqueezeStatus` likewise `null` when ratio is `null`).'
```

### CoreSSASNRIndicator

```yaml
id: api_specification_0136
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / CoreSSASNRIndicator
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.Indicators.Oscillators.CoreSSASNRIndicator` (`CoreIndicatorBase`):'
  - subject: IndicatorType
    value: '`IndicatorType.SSASNR`'
  - subject: IsOverlay
    value: '`false`'
  - subject: Parameters
    value: '`CoreSSASNRParameter` (`WindowSize`: int, default 64; `EmbeddingDimension`: int, default 20; `NumComponents`:
      int, default 2; `ThresholdHigh`: decimal, default 10.0; `ThresholdLow`: decimal, default 3.0)'
  - subject: Series
    value: '`SNR` (main, dB $\in [-20.0, 40.0]$), `SignalPurity` ($[0.0\%, 100.0\%]$), `ThresholdHigh`, `ThresholdLow`'
```

### SsaMultiComponentObject

```yaml
id: api_specification_0137
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / SsaMultiComponentObject
definition:
  items:
  - value: '`StockAnalyzer.Avalonia.Drawing.Objects.SsaMultiComponentObject` (`IChartObject`, `IDrawingCalculatedValuesProvider`):'
  - subject: ChartObjectType
    value: '`ChartObjectType.SsaMultiComponent`'
  - subject: DrawingTool
    value: '`DrawingTool.SsaMultiComponent`'
  - subject: Behavior
    value: '`SsaMultiComponentBehavior` (`TwoClickBehavior<SsaMultiComponentObject>`)'
  - subject: Properties
    value: '`EmbeddingDimension` (int, default 20), `NumComponents` (int, default 2), `AutoRank` (bool, default false), `RankMethod`
      (`SsaRankSelectionMethod`, default `CumulativeEnergy`; used only with `AutoRank`), `DetrendMethod` (`SsaDetrendMode`, default
      `LeastSquaresLinear`), `PriceSource` (`PriceType`, default `Median`), `ShowTrendLayer` (bool, default true), `ShowPrimaryCycleLayer`
      (bool, default true), `ShowCompositeLayer` (bool, default true), `ShowNoiseBand` (bool, default true), `NoiseMultiplier`
      (decimal, default 2.0)'
  - subject: Decomposition Paths
    value: '`TrendPath` (Layer 1), `PrimaryCyclePath` (Layer 2), `CompositePath` (Layer 3), `UpperNoiseBandPath` / `LowerNoiseBandPath`
      (Layer 4)'
  - subject: Renderer
    value: '`SsaMultiComponentRenderer` (Z-Order: Layer 4 Noise Envelope $\to$ Layer 3 Composite $\to$ Layer 2 Primary Cycle
      $\to$ Layer 1 Trend $\to$ Selection Handles)'
  - subject: DataWindow
    value: Exposes `Samples`, `Embedding Dimension`, `Components (r)`, `Variance Ratio`, `Residual StdDev`, `Noise Multiplier`,
      `Dominant Period`, `SNR (dB)`, `Signal Purity` via `IDrawingCalculatedValuesProvider`
```

### SsaDiagnostics

```yaml
id: api_specification_0138
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / SsaDiagnostics
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.SsaDiagnostics` (SSA diagnostic and separability engine):'
  - subject: CorrelationEpsilon
    value: 1e-12
  - subject: ComputeWCorrelationMatrix(ReadOnlySpan<double> reconstructedComponentsFlat, int componentCount, int windowSize,
      int embeddingDimension, Span<double> destinationMatrixFlat)
    value: Normalized weighted correlation (w-correlation) matrix with $W \le 256$ stackalloc / `ArrayPool` fallback.
  - subject: ComputeSeparabilityScore(ReadOnlySpan<double> wCorrMatrixFlat, int componentCount)
    value: '`double` (Separability score $\in [0.0, 100.0]$, returns $100.0$ for $r \le 1$)'
  - subject: GetSeparabilityGrade(double score)
    value: '`string` (Half-open intervals: $\ge 90.0 \to$ `"Excellent"`, $[75.0, 90.0) \to$ `"Good"`, $[60.0, 75.0) \to$ `"Moderate"`,
      $< 60.0 \to$ `"Poor"`)'
```

### SsaSupportResistanceEngine

```yaml
id: api_specification_0139
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / SsaSupportResistanceEngine
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.SsaSupportResistanceEngine` (SSA 3-mode Support & Resistance calculation engine):'
  - subject: SsaSupportResistanceMode
    value: '`StructuralPivots` (0), `DynamicEnvelopes` (1), `ProjectedTargets` (2)'
  - subject: '`SsaSupportResistanceLevel` (sealed record)'
    value: '`Price` (double), `Hits` (int), `StrengthScore` (double), `LatestIndex` (int), `TargetTime` (DateTime?), `IsResistance`
      (bool), `Label` (string)'
  - subject: '`SsaSupportResistanceResult` (sealed class)'
    value: '`IsEmpty` (bool), `Mode` (`SsaSupportResistanceMode`), `ResistanceLevels` (`IReadOnlyList<SsaSupportResistanceLevel>`),
      `SupportLevels` (`IReadOnlyList<SsaSupportResistanceLevel>`), `CenterBand` (`IReadOnlyList<Point>`), `UpperBand` (`IReadOnlyList<Point>`),
      `LowerBand` (`IReadOnlyList<Point>`), `ProjectedPath` (`IReadOnlyList<Point>`), `ResidualStdDev` (double), `ActiveResistance`
      (double?), `ActiveSupport` (double?), `SeparabilityScore` (double), `Slope` (double), `Intercept` (double), `SampleCount`
      (int), `EmbeddingDimension` (int), `NumComponents` (int), `CumulativeVarianceRatio` (double), `NuSquared` (double),
      `IsStable` (bool)'
  - subject: Calculate(...)
    value: Executes Mode 1 (extrema plateau tracking & 1D clustering), Mode 2 (dynamic envelope bands), or Mode 3 (future
      projection earliest extrema turning points) with reference price Active S/R resolution.
  - subject: EffectiveClusterTolerance(double clusterToleranceMultiplier, double residualStdDev)
    value: '`double` = max(MinClusterToleranceEpsilon (1e-8), multiplier * residualStdDev): the price distance within which Mode 1 merges extrema into one level (single linkage on the price-sorted extrema). `clusterTolerance` of `Calculate` is this multiplier, not a price. The single definition, also reported by the MCP tool sa_find_support_resistance.'
```

### SsaSupportResistanceObject & Derived Specialized Tools

```yaml
id: api_specification_0140
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / SsaSupportResistanceObject & Derived Specialized
  Tools
definition:
  items:
  - value: '`StockAnalyzer.Avalonia.Drawing.Objects.SsaSupportResistanceObject` (`IChartObject`, `IDrawingCalculatedValuesProvider`):
      Base 3-mode drawing object.'
  - subject: StockAnalyzer.Avalonia.Drawing.Objects.SsaStructuralPivotsObject
    value: '`ChartObjectType.SsaStructuralPivots`, `DrawingTool.SsaStructuralPivots`, `SsaStructuralPivotsBehavior` (Mode
      1: Structural Pivots).'
  - subject: StockAnalyzer.Avalonia.Drawing.Objects.SsaDynamicEnvelopesObject
    value: '`ChartObjectType.SsaDynamicEnvelopes`, `DrawingTool.SsaDynamicEnvelopes`, `SsaDynamicEnvelopesBehavior` (Mode
      2: Dynamic Envelopes).'
  - subject: StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectedTargetsObject
    value: '`ChartObjectType.SsaProjectedTargets`, `DrawingTool.SsaProjectedTargets`, `SsaProjectedTargetsBehavior` (Mode
      3: Projected Targets).'
  - subject: Renderer
    value: '`SsaSupportResistanceRenderer` (ZeroAllocation cached paints and paths, on-chart numerical labels dynamically
      synced to `DrawingThemeContext.FontSize` / `Settings/Fonts` `DetailFontSize`).'
  - subject: DataWindow
    value: Exposes `SSA S/R Mode`, `SSA Active Resistance`, `SSA Active Support`, `SSA S/R Spread`, `SSA Residual Noise (σ)`,
      `SSA Separability` via `IDrawingCalculatedValuesProvider`.
```

### SsaAnomalyDetectionEngine & SsaAnomalyHighlightObject

```yaml
id: api_specification_0141
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / SsaAnomalyDetectionEngine & SsaAnomalyHighlightObject
definition:
  items:
  - subject: StockAnalyzer.Core.Analysis.SsaAnomalyDetectionEngine
    value: Pure C# ZeroAllocation structural anomaly detection engine.
    items:
    - subject: SsaAnomalyState
      value: '`Normal` (0), `Bullish` (1), `Bearish` (2)'
    - subject: SsaAnomalyDirection
      value: '`Bullish` (0), `Bearish` (1)'
    - subject: '`SsaAnomalyInterval` (sealed class)'
      value: '`StartIndex`, `EndIndex`, `StartTime`, `EndTime`, `Direction`, `PeakZ`, `RawPeakZScore`, `BadgeText`, `PeakIndex`,
        `PeakTime`, `MaxPriceDeviation`, `PercentDeviation`, `DurationBars`'
    - subject: '`SsaAnomalyResult` (sealed class)'
      value: '`IsEmpty`, `Intervals`, `ReconstructedPoints`, `UpperBandPoints`, `LowerBandPoints`, `ResidualStdDev`, `EnterThreshold`,
        `ExitThreshold`, `Separability`'
    - subject: CalculateAnomaly(...)
      value: OLS/Endpoint/None linear detrending, SSA subspace reconstruction, relative epsilon scale protection ($\epsilon_\sigma
        = \max(10^{-12}, \bar{x}\times 10^{-6})$), residual RMS $\sigma_{\text{res}} = \sqrt{\frac{1}{N}\sum e_t^2}$, clamped
        Z-scores ($[-100, 100]$), unclamped `RawPeakZScore` recording, and hysteresis state machine ($k_{\text{enter}}, k_{\text{exit}}$,
        $M_{\text{cool}}$ Exit Confirmation Bars) with direct reversal.
  - subject: StockAnalyzer.Avalonia.Drawing.Objects.SsaAnomalyHighlightObject
    value: '`ChartObjectType.SsaAnomalyHighlight`, `DrawingTool.SsaAnomalyHighlight`, `SsaAnomalyHighlightBehavior` (`TwoClickBehavior`).'
    items:
    - subject: Renderer
      value: '`SsaAnomalyHighlightRenderer` (ZeroAllocation cached paints, paths, round rects, and pre-computed `BadgeText`;
        semi-transparent anomalous intervals fill, normal structural line, boundary bands, peak deviation badges dynamically
        synced to `DrawingThemeContext.FontSize` / `Settings/Fonts` `DetailFontSize`).'
    - subject: DataWindow
      value: Exposes `SSA Anomaly Intervals`, `SSA Max Anomaly Z`, `SSA Peak Price Deviation`, `SSA Latest State`, `SSA Residual
        Noise (σ)`, `SSA Separability` via `IDrawingCalculatedValuesProvider`.
  - subject: StockAnalyzer.Core.Models.Indicators.Oscillators.CoreSSAAnomalyIndicator
    clauses:
    - fact: '`IndicatorType.SSAAnomaly`, `CoreSSAAnomalyParameter`.'
    - fact: Strictly causal rolling SSA anomaly oscillator tracking endpoint residuals, rolling causal $\sigma_{\text{res}}$,
        scale-invariant Z-scores, and causal hysteresis state machine.
    - fact: 'Series: `Main`/`ZScore`, `AnomalyState`, `EnterThreshold`, `ExitThreshold`.'
```

### HoughTransformEngine & Hough Indicators

```yaml
id: api_specification_0142
kind: api
scope: 19. Singular Spectrum Analysis (SSA) & Trajectory Projection Engine / HoughTransformEngine & Hough Indicators
definition:
  items:
  - subject: StockAnalyzer.Core.Analysis.HoughTransformEngine
    value: Pure C# ZeroAllocation geometric line and parallel channel extraction engine.
    items:
    - subject: HoughNormalizationMode
      value: '`Raw` (0), `Relative` (1), `Log` (2), `MinMax` (3), `ZScore` (4)'
    - subject: HoughLineType
      value: '`Neutral` (0), `Support` (1), `Resistance` (2), `TrendUp` (3), `TrendDown` (4)'
    - subject: '`HoughPoint` (readonly record struct)'
      value: '`BarIndex` (int), `Price` (decimal), `Weight` (double, default 1.0)'
    - subject: '`HoughDetectedLine` (readonly record struct)'
      clauses:
      - fact: '`Rho` (double), `Theta` (double), `Votes` (int), `Slope` (double), `NormalizedSlope` (double), `StartBar` (int),
          `EndBar` (int), `StartPrice` (decimal), `EndPrice` (decimal), `Strength` (double), `TouchCount` (int), `LineType`
          (`HoughLineType`), `IsVertical` (bool), `Span` (int), `RSquared` (double).'
      - fact: Includes `GetPriceAt(int barIndex)` with `IsVertical` safe fallback.
    - subject: '`HoughChannel` (readonly record struct)'
      value: '`UpperLine` (`HoughDetectedLine`), `LowerLine` (`HoughDetectedLine`), `Width` (decimal), `Slope` (double), `RelativePosition`
        (double; the channel quality score in [0, 1], not a price position)'
    - subject: '`HoughChannel.GetWidthAt(int barIndex)` / `GetPricePositionPercent(int barIndex, decimal price)`'
      value: '`GetWidthAt` returns `max(0, upper - lower)` at the bar (decimal, price-native). `GetPricePositionPercent` returns `(price - lower) / width * 100` (percent, `decimal`) clamped to +-`MaxPositionPercentMagnitude` (999.9), and `NeutralPositionPercent` (50) when the width is at or below `MinMeasurableWidth` (`1e-9`, price units).'
    - subject: '`HoughTransformResult` (sealed record)'
      clauses:
      - fact: '`Lines` (`IReadOnlyList<HoughDetectedLine>`), `Channels` (`IReadOnlyList<HoughChannel>`), `TotalCandidatePoints`
          (int), `AccumulatorRows` (int), `AccumulatorCols` (int).'
      - fact: Exposes static `Empty`.
    - subject: DetectLinesFromCandles(...)
      value: Extracts fractal pivots, enforces causality by filtering unconfirmed pivots (`Index <= count - 1 - pivotWindow`),
        detects lines via Hough accumulator, refines lines with Inlier Ordinary Least Squares (`LinearRegression`) within
        $\pm 0.15 \times ATR$, derives saturated touch-span strength, and identifies parallel channels.
    - subject: DetectLines(...)
      value: Core Hough transform voting with static 180-step trigonometric LUT, bounded rho space $[-\sqrt{2}, \sqrt{2}]$,
        flat-market center-mapping ($P_{\max} == P_{\min} \to y=0.5$), vertical line safe tagging ($|\sin\theta| < 10^{-4}$),
        and $3 \times 3$ Non-Maximum Suppression (NMS).
  - subject: StockAnalyzer.Core.Models.Indicators.Advanced.CoreHoughTrendStrengthIndicator
    clauses:
    - fact: '`IndicatorType.HoughTrendStrength`, `CoreHoughTrendStrengthParameter`.'
    - fact: Saturated touch ($Touches \in [2, 6] \to [0, 100]$) and span coverage ($Span / (0.5 \times Lookback)$) composite
        oscillator ($0 \sim 100$).
    - fact: '`CoreHoughParameter.UseVolumeWeight` (bool, default false; part of `Equals` / `GetHashCode`) is passed to the Hough engine as `useVolumeWeight` by this indicator and by `CoreHoughTrendAngleIndicator`.'
    - fact: Pre-allocated rolling buffer with $O(1)$ heap allocation.
  - subject: StockAnalyzer.Core.Models.Indicators.Advanced.CoreHoughTrendAngleIndicator
    clauses:
    - fact: '`IndicatorType.HoughTrendAngle`, `CoreHoughTrendAngleParameter`.'
    - fact: ATR-normalized dominant trend angle in degrees ($-90.0 \sim +90.0$).
    - fact: Guarded against vertical lines ($\pm 90^\circ$), $ATR < 10^{-9}$, and NaN slopes.
    - fact: Pre-allocated rolling buffer with $O(1)$ heap allocation.
```

---

## 20. Hilbert Transform Suite & Decomposition Engine

### HilbertDecompositionEngine

```yaml
id: api_specification_0143
kind: api
scope: 20. Hilbert Transform Suite & Decomposition Engine / HilbertDecompositionEngine
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.HilbertDecompositionEngine` (pure C# ZeroAllocation analytic signal decomposition
      engine):'
  - clauses:
    - fact: Implements John F.
    - fact: Ehlers' Canonical Homodyne Discriminator algorithm.
  - subject: Decompose(ReadOnlySpan<decimal> prices, HilbertDecompositionParameters? parameters = null)
    value: '`HilbertDecompositionResult`.'
  - subject: Scratch buffer pooling
    value: '8 internal buffers rented from `ArrayPool<decimal>.Shared.Rent(n * 8)` with `try ... finally { ArrayPool.Return(pool,
      clearArray: false); }`.'
  - subject: Sliding window allocation
    value: '`Span<double> deltaHistory = stabilityWindow <= 64 ? stackalloc double[stabilityWindow] : new double[stabilityWindow];`
      guarantees zero heap allocation.'
  - value: Price and financial value calculations use `decimal`.
  - value: Native trigonometric and square root calculations use `double` with local conversion.
  - value: Time-series calculations preserve chronological order.
  - value: Future bar references PROHIBITED.
  - subject: Mathematical steps
    items:
    - step: '1.'
      subject: 4-bar WMA Price Smoother
      value: $S_t = (4 P_t + 3 P_{t-1} + 2 P_{t-2} + P_{t-3}) / 10$.
    - step: '2.'
      value: 7-tap FIR Detrender with adaptive amplitude correction factor ($0.075 \times \text{Period} + 0.54$).
    - step: '3.'
      value: Hilbert Quadrature Filter ($Q_1$) and In-Phase alignment ($I_1$).
    - step: '4.'
      subject: 90-degree phase advancement ($jI, jQ$) and phase cancellation
      value: $I_2 = I_1 - jQ$, $Q_2 = Q_1 + jI$.
    - step: '5.'
      subject: Homodyne Discriminator
      value: Complex conjugate multiplication $\text{Re} = I_{1,t} I_{2,t-1} + Q_{1,t} Q_{2,t-1}$, $\text{Im} = I_{1,t} Q_{2,t-1}
        - Q_{1,t} I_{2,t-1}$.
    - step: '6.'
      value: Phase unwrapping, phase delta standard deviation rolling stability analysis, and Trend vs Cycle mode classification.
```

### Domain Types & Parameters

```yaml
id: api_specification_0144
kind: api
scope: 20. Hilbert Transform Suite & Decomposition Engine / Domain Types & Parameters
definition:
  items:
  - subject: StockAnalyzer.Core.Analysis.HilbertTypes
  - subject: HilbertDetrendMode
    value: '`Wma4` (0), `FirDetrender` (1), `HighPass` (2). `HilbertDecompositionEngine` switches on `HilbertDecompositionParameters.DetrendMode` (default `FirDetrender`, whose result is unchanged).'
  - subject: HilbertDetrendMode behaviour
    clauses:
    - fact: '`Wma4`: `detrender[t] = prices[t] - smooth[t]` from bar 3; the FIR amplitude correction is not applied.'
    - fact: 'HighPass: Ehlers 2-pole high-pass of the price with cutoff period `DefaultPeriod` (`HighPassDampingFactor` 0.707, `HighPassMinCutoffPeriod` 4, `HighPassDegenerateCosine` 1e-9, `HighPassFallbackAlpha` 0.07); the coefficients are computed once in `double` (trigonometric functions of a dimensionless parameter, the double exception of the project rules) and narrowed through `IndicatorCalculationHelper.ToDecimalOrNull`; a null result, a non-finite alpha or `|cos| < HighPassDegenerateCosine` uses `HighPassFallbackAlpha` (0.07, about a 61-bar cutoff, an unreachable defensive guard because the cutoff is at least 4) with the same coefficient formulas evaluated in `decimal`; the filter starts at bar 2; the FIR amplitude correction is not applied. Definitions: `docs/indicators_formulas.md` (Hilbert Transform / Detrender Mode).'
    - fact: 'All three modes are causal. `CoreHilbertSineIndicator`, `CoreHilbertTransformIndicator`, `CoreHilbertTrendModeIndicator` and `CoreHilbertTrendlineIndicator` expose `DetrendMode` through their parameter classes (`Detrend Mode`, default `FirDetrender`) and forward it to `HilbertDecompositionParameters`.'
  - subject: '`HilbertDecompositionParameters` (sealed record)'
    value: '`DefaultPeriod` (14), `MinPeriod` (6), `MaxPeriod` (50), `SmoothBeta` (0.1m), `DeltaLimit` (3.0m), `WarmupBars`
      (50), `StabilityWindow` (10), `StabilityThresholdDegrees` (15.0), `MicroAmplitudeThreshold` (1e-10m), `DetrendMode`
      (`FirDetrender`), `MinimumCyclePeriod` (2, bars; validation `2 <= MinimumCyclePeriod <= MaxPeriod`; it gates the Polar `IsFrequencyValid`
      only, and the Hilbert engine does not reference it).'
  - subject: '`HilbertSampleResult` (readonly record struct)'
    value: '`InPhase`, `Quadrature`, `Amplitude`, `Power`, `NormalizedInPhase`, `NormalizedQuadrature`, `PhaseRad`, `PhaseDeg`,
      `UnwrappedPhaseDeg`, `PhaseDeltaDeg`, `RawPeriod`, `DominantCycle`, `CycleStability`, `TrendMode`, `IsValid`, `IsWarmup`.'
  - subject: '`HilbertDecompositionResult` (sealed class)'
    value: '`Samples` (`IReadOnlyList<HilbertSampleResult>`), `WarmupBars` (int), `Parameters` (`HilbertDecompositionParameters`),
      indexer `this[int index]`.'
```

### CoreHilbertSineIndicator

```yaml
id: api_specification_0145
kind: api
scope: 20. Hilbert Transform Suite & Decomposition Engine / CoreHilbertSineIndicator
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.Indicators.Advanced.CoreHilbertSineIndicator` (`CoreIndicatorBase`):'
  - subject: IndicatorType
    value: '`IndicatorType.HilbertSine`'
  - subject: Target Window
    value: Sub (`IsOverlay = false`)
  - subject: Parameters
    value: '`CoreHilbertSineParameter` (`DefaultPeriod`: 14, `MinPeriod`: 6, `MaxPeriod`: 50, `SmoothBeta`: 0.1m, `DeltaLimit`:
      3.0m, `DetrendMode`: `HilbertDetrendMode`, default `FirDetrender`)'
  - subject: PriceSource
    value: '`PriceType.Typical`'
  - subject: Y-Axis Range
    value: Fixed `MinValue = -1.0m`, `MaxValue = 1.0m` (`IndicatorDefaultConstants.HilbertSineMinValue`/`MaxValue`).
  - subject: Series
    value: '`Sine` (main: $\sin(\text{PhaseRad})$), `LeadSine` ($\sin(\text{PhaseRad} + \pi/4)$).'
  - subject: ZeroAllocation
    value: Input price series rented from `ArrayPool<decimal>.Shared.Rent(count)` with `try ... finally` return.
```

### CoreHilbertTrendlineIndicator

```yaml
id: api_specification_0146
kind: api
scope: 20. Hilbert Transform Suite & Decomposition Engine / CoreHilbertTrendlineIndicator
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.Indicators.Trend.CoreHilbertTrendlineIndicator` (`CoreIndicatorBase`):'
  - subject: IndicatorType
    value: '`IndicatorType.HilbertTrendline`'
  - subject: Target Window
    value: Main (`IsOverlay = true`)
  - subject: Parameters
    value: '`CoreHilbertTrendlineParameter` (`DefaultPeriod`: 14, `MinPeriod`: 6, `MaxPeriod`: 50, `SmoothBeta`: 0.1m, `DeltaLimit`:
      3.0m, `DetrendMode`: `HilbertDetrendMode`, default `FirDetrender`)'
  - subject: PriceSource
    value: '`PriceType.Typical`'
  - subject: Series
    clauses:
    - fact: '`Trendline` (main).'
    - fact: 'Weighted average of prices over dominant cycle length: $\sum_{k=0}^{L-1} (L - k) P_{t-k} / \sum_{k=0}^{L-1} (L
        - k)$.'
  - subject: ZeroAllocation
    value: Input price series rented from `ArrayPool<decimal>.Shared.Rent(count)` with `try ... finally` return.
```

### CoreHilbertTrendModeIndicator

```yaml
id: api_specification_0147
kind: api
scope: 20. Hilbert Transform Suite & Decomposition Engine / CoreHilbertTrendModeIndicator
definition:
  items:
  - value: '`StockAnalyzer.Core.Models.Indicators.Advanced.CoreHilbertTrendModeIndicator` (`CoreIndicatorBase`):'
  - subject: IndicatorType
    value: '`IndicatorType.HilbertTrendMode`'
  - subject: Target Window
    value: Sub (`IsOverlay = false`)
  - subject: Parameters
    value: '`CoreHilbertTrendModeParameter` (`DefaultPeriod`: 14, `MinPeriod`: 6, `MaxPeriod`: 50, `SmoothBeta`: 0.1m, `DeltaLimit`:
      3.0m, `StabilityWindow`: 10, `StabilityThreshold`: 15.0, `DetrendMode`: `HilbertDetrendMode`, default `FirDetrender`)'
  - subject: PriceSource
    value: '`PriceType.Typical`'
  - subject: Y-Axis Range
    value: Fixed `MinValue = 0.0m`, `MaxValue = 1.0m` (`IndicatorDefaultConstants.HilbertTrendModeMinValue`/`MaxValue`).
  - subject: Series
    clauses:
    - fact: '`Mode` (main).'
    - fact: 'Binary output: $1.0\text{m}$ (Trend Mode) when phase variance exceeds `StabilityThresholdDegrees` or dominant
        cycle reaches `MaxPeriod - 1`;'
    - fact: $0.0\text{m}$ (Cycle Mode) otherwise.
  - subject: ZeroAllocation
    value: Input price series rented from `ArrayPool<decimal>.Shared.Rent(count)` with `try ... finally` return.
```

### PolarCoordinateDecompositionEngine

```yaml
id: api_specification_0148
kind: api
scope: 20. Hilbert Transform Suite & Decomposition Engine / PolarCoordinateDecompositionEngine
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.PolarCoordinateDecompositionEngine` (pure C# façade decomposition engine, single
      analytic signal, per-bar ZeroAllocation):'
  - clauses:
    - fact: Conversion and decomposition of Cartesian coordinates $(I, Q)$ into polar coordinates $(\text{amplitude}, \text{phase})$.
    - fact: The signal source is `HilbertDecompositionEngine` (Ehlers / IIR fixed).
  - subject: Decompose(ReadOnlySpan<decimal> prices, HilbertDecompositionParameters? parameters = null)
    value: '`PolarDecompositionResult`.'
  - subject: Decompose(HilbertDecompositionResult hilbert)
    value: A core overload that returns the same `PolarDecompositionResult` without recomputing the analytic signal.
  - clauses:
    - fact: Reuses the existing `HilbertDecompositionEngine` / `HilbertSampleResult` / `FftAnalyticSignal` **without changing them**.
    - fact: The only heap allocation is 1 result array `PolarSampleResult[n]`; zero allocation per bar.
  - subject: Phase sign convention
    clauses:
    - fact: $\theta_t = \arg(z_t)$ (analytic signal $z_t = I_t - jQ_t$) $= \operatorname{atan2}(-Q_t, I_t)$.
    - fact: $-Q$ follows from the analytic signal definition and is not an arbitrary choice of the implementer (Ehlers phase-advance convention; the rotation direction is opposite to the textbook $z = I + jQ$).
    - fact: '`HilbertDecompositionEngine` passes through verbatim and the Polar layer does not recompute it (`SA_ARCHITECTURE_RULES.md` section 1: duplication across layers is prohibited).'
    - fact: 'Phase output unit: degrees $[0, 360)$.'
    - fact: 'Engine amplitude output unit: price-native.'
    - fact: 'Period unit: bars.'
  - clauses:
    - fact: Unwrapped phase `UnwrappedPhaseDegrees` $\Phi^{\circ}_t$ and the bar-to-bar difference `PhaseDeltaDeg` $\Delta\Phi_t = \Phi^{\circ}_t - \Phi^{\circ}_{t-1}$ ($t
        \ge 1$), $\Delta\Phi_0 = 0$.
    - fact: The difference of the unwrapped phase, not of the raw $\theta_t$ (it becomes a small value across the $\pm 180^\circ$ crossing).
    - fact: Both pass through verbatim from `HilbertSampleResult`.
  - clauses:
    - fact: Cycle-derived angular frequency `CycleAngularFrequency` $\omega_t = 2\pi / \text{InstantaneousPeriod}$ (derived from the Homodyne Discriminator.
    - fact: It does not use absolute phase differences of the arctangent, so wrap-around discontinuities cannot occur in principle.
    - fact: Distinguish it from the instantaneous angular velocity obtained from phase differences; the two agree only when the cycle is stationary.
    - fact: '`NaN` when `InstantaneousPeriod` $\le 0$).'
  - clauses:
    - fact: Phase-difference angular velocity `PhaseAngularVelocity` $\omega_{\phi,t} = \Delta\Phi_t \cdot \pi / 180$ (rad/bar, `HilbertSampleResult.PhaseDeltaDeg`
        converted verbatim and passed through) and the divergence diagnostic `PhaseFrequencyError` $\varepsilon_{\omega,t} = \lvert \omega_t - \omega_{\phi,t} \rvert$ (rad/bar, $\omega_t$
        or $\omega_{\phi,t}$ is non-finite, `NaN`.
    - fact: increases with regime change, micro amplitude, $I/Q$ noise, warm-up transients and cycle jitter) is added additively.
    - fact: Both are diagnostic quantities, not validity flags.
  - value: '`InstantaneousPeriod` (rate-limited raw value, `[MinPeriod,MaxPeriod]` clamp + `DeltaLimit` step cap) and `DominantCyclePeriod` (its two-stage
      EMA-smoothed version) are not duplicates; they are in a raw value / smoothed value relationship.'
  - subject: Usage guide
    value: Period estimation → `InstantaneousPeriod`/`DominantCyclePeriod`, cycle-rate prediction → `CycleAngularFrequency`, measured phase advance → `PhaseAngularVelocity`, consistency diagnostic
      → `PhaseFrequencyError`.
  - clauses:
    - fact: It does not accept the ATR series or the normalized ratio.
    - fact: ATR normalization is the responsibility of `CorePolarAmplitudeRatioIndicator`.
  - value: '`MicroAmplitudeThreshold` (a `HilbertDecompositionParameters` field, `decimal`, default $10^{-10}$, price-native, overridable) acts as a gate for `IsPhaseValid`
      only and does not affect `IsAmplitudeValid`.'
  - clauses:
    - fact: Prices, amplitude carriers (`InPhase`, `Quadrature`, `Amplitude`, `Power`) and `InstantaneousPeriod` are `decimal` and do not represent NaN/Infinity (the guard is a value test
        $> 0$ / $\ge$ threshold, not a finiteness test).
    - fact: Only `CycleAngularFrequency`/`PhaseAngularVelocity`/`PhaseFrequencyError`, which derive from trigonometric functions, may be NaN in `double` (no `decimal`
        from-convenience conversion).
  - subject: CorePolarAmplitudeRatioIndicator
    clauses:
    - fact: '`CoreAtrIndicator` period $L$ (default 14) is combined with the Polar price-native `Amplitude`, and $\text{AmplitudeRatio}=\text{Amplitude}/\text{ATR}_L$
        is published as `decimal?`.'
    - fact: '`AmplitudeRatioEpsilon` (public const, $10^{-10}\text{m}$, `decimal`, price-native) is the divisor guard: division happens only when ATR is strictly greater than it, and the result is `null` for an unestablished ATR, during warm-up, or when `IsValid
        == false`.'
    - fact: The engine itself does not depend on ATR.
  - clauses:
    - fact: '`PolarAmplitudeRatio` and `PolarPhase` have `IsEnabled = false` in the system default of `DefaultCoreIndicatorSettings`.'
    - fact: They are enabled only when explicitly added from the catalog or when a user-saved default is selected.
    - fact: The enabled state of existing workspaces, templates and user defaults is not changed.
```

### Polar Domain Types

```yaml
id: api_specification_0149
kind: api
scope: 20. Hilbert Transform Suite & Decomposition Engine / Polar Domain Types
definition:
  items:
  - subject: StockAnalyzer.Core.Analysis.PolarTypes
  - subject: '`PolarSampleResult` (readonly record struct, symbol correspondence)'
    clauses:
    - fact: '`InPhase` $I_t$ (decimal), `Quadrature` $Q_t$ (decimal), `Amplitude` $r_t$ (decimal, price-native envelope), `Power`
        $r_t^2$ (decimal), `NormalizedInPhase` $\hat{I}_t$ (decimal, $[-1,1]$), `NormalizedQuadrature` $\hat{Q}_t$ (decimal,
        $[-1,1]$), `PhaseRadians` $\theta_t$ (double, $(-\pi, \pi]$), `PhaseDegrees` $\theta^{\circ}_t$ (double, $[0, 360)$),
        `UnwrappedPhaseDegrees` $\Phi^{\circ}_t$ (double, degrees), `CycleAngularFrequency` $\omega_t$ (double, rad/bar), `PhaseAngularVelocity`
        $\omega_{\phi,t}$ (double, rad/bar, phase-difference angular velocity), `PhaseFrequencyError` $\varepsilon_{\omega,t}$ (double, rad/bar, $\lvert
        \omega_t - \omega_{\phi,t} \rvert$), `InstantaneousPeriod` $L_{\text{inst}}(t)$ (decimal, bars), `DominantCyclePeriod`
        $L_{\text{dom}}(t)$ (decimal, bars), `PhaseStability` $\sigma_\phi(t)$ (double, degrees), `IsWarmup` (bool), `IsPhaseValid`
        (bool), `IsAmplitudeValid` (bool), `IsFrequencyValid` (bool), `IsCycleFrequencyValid` (bool).'
    - fact: '`IsValid` (bool) is a computed property that returns `IsPhaseValid` (not a stored field; a backward-compatible name).'
  - subject: '`PolarDecompositionResult` (sealed record)'
    value: '`Samples` (`PolarSampleResult[]`), `WarmupBars` (int), `Parameters` (`HilbertDecompositionParameters`), indexer
      `this[int index]`, `Count`, `AsSpan()`.'
  - clauses:
    - fact: All fields pass through the values of the corresponding `HilbertSampleResult`.
    - fact: '`PhaseDegrees` / `CycleAngularFrequency` / `PhaseAngularVelocity` / `PhaseFrequencyError` / `IsPhaseValid` /
        `IsAmplitudeValid` / `IsFrequencyValid` / `IsCycleFrequencyValid` are the only values newly computed by this engine (`PhaseAngularVelocity` is the conversion of `PhaseDeltaDeg`
        from deg to rad/bar, and `PhaseFrequencyError` is the absolute value of the difference of those 2 values).'
  - subject: Split validity flags
    clauses:
    - fact: '`IsAmplitudeValid` = `!IsWarmup` (a micro amplitude is also a valid low-energy observation).'
    - fact: '`IsPhaseValid` = `!IsWarmup && Amplitude >= MicroAmplitudeThreshold` (below the threshold the phase is latched).'
    - fact: '`IsCycleFrequencyValid` = `IsPhaseValid && InstantaneousPeriod > 0`(regardless of trend mode, `InstantaneousPeriod > 0` is equivalent to `CycleAngularFrequency`
        being finite).'
    - fact: '`IsFrequencyValid` = `IsCycleFrequencyValid && !TrendMode && InstantaneousPeriod >= MinimumCyclePeriod`(adds the effective Nyquist lower bound.'
    - fact: Redundant NaN checks are removed).
    - fact: '`IsValid` is a computed property that returns `IsPhaseValid` (backward compatible; by definition always identical).'
```

---

## 21. Seasonality Chart Engine & Overlay

```yaml
id: api_specification_0150
kind: api
scope: 21. Seasonality Chart Engine & Overlay
definition:
  items:
  - subject: Behavioral specification, data flow, and rendering rules
    clauses:
    - fact: 'SEASONALITY_CHART_SPEC.md.'
    - fact: This section is the type / constant / DI contract only.
```

### SeasonalityChartEngine

```yaml
id: api_specification_0151
kind: api
scope: 21. Seasonality Chart Engine & Overlay / SeasonalityChartEngine
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.SeasonalityChartEngine` (pure static, no data fetch, two-pass):'
  - subject: Pass 1
    clauses:
    - fact: per-year grouping, base value / year statistics, per-sample $\rho$, year selection, global $\rho$ min/max.
    - fact: 'Pass 2: $K$ / $R_0$ from the global $\rho$ range, radius mapping, mean path.'
    - fact: Two passes because $K$ / $R_0$ need every selected year's $\rho$.
  - subject: '`series` is a list'
    clauses:
    - fact: each `SeasonalitySeriesInput` is normalized independently by its own `RadiusMode`.
    - fact: The current UI supplies one series (series 0);
    - fact: multi-series is an additive extension, not an engine change.
  - value: '`SeasonalityChartResult Analyze(IReadOnlyList<SeasonalitySeriesInput> series, SeasonalityChartParameters parameters)`.'
  - subject: Angle
    clauses:
    - fact: '`SeasonalityCalendar` folds every date onto one 366-slot canonical ring — $d = \text{CanonicalDayIndex(Timestamp)}
        \in [0, 365]$ (`DayOfYear - 1`, then `+1` for every non-leap-year day from 1 March on);'
    - fact: $u = d / \text{CanonicalDaysPerYear}\ (366) \in [0, 1)$;
    - fact: $\theta = \text{PlotAngleRadians}(u) = \pi/2 - 2\pi u$ (clockwise, 1 January at 12 o'clock).
    - fact: Same calendar date → same angle in every overlaid year.
    - fact: Shared by per-sample, mean path and the polar month spokes.
  - subject: Radius per `SeasonalityRadiusMode`
    clauses:
    - fact: '`PercentVsYearStart` $\rho = (V - V_{\text{base}}) / V_{\text{base}}$, $V_{\text{base}}$ = first year point with
        `Value > 0` by forward search;'
    - fact: '`SignedUnitFromBounds` $\rho = (V - (lo+hi)/2) / ((hi-lo)/2)$;'
    - fact: '`ZScoreWithinYear` $\rho = (V - \mu_{\text{year}}) / \sigma_{\text{year}}$ (population statistics, denominator
        $N$ not $N-1$; $\sigma$ via `DecimalSquareRoot` Newton iteration that returns on the first exact fixed point or once
        the step $\le$ `RateOfChangeEpsilon`, capped at 64; too few valid values → `InsufficientSamples`, $\sigma^2 \le \varepsilon$
        → `ZeroVariance`). $\rho$ stays `decimal`.'
    - fact: '`ZScoreWithinYear` is retrospective: the current year''s earlier $\rho$ shift as new bars extend $\mu$ / $\sigma$.'
  - subject: Pass 2
    clauses:
    - fact: global $\rho$ min/max over the selected years with $0$ always included ($\rho_{\min} \le 0 \le \rho_{\max}$);
    - fact: span floored to `RateOfChangeEpsilon`;
    - fact: $K = \text{ManualScaleFactor} \; ?? \; \text{TargetRadialSpan}/\text{span}$;
    - fact: $R_0 = \text{ManualBaseRadius} \; ?? \; \text{InnerMarginRadius} - K\rho_{\min}$;
    - fact: $r = (\text{double})(R_0 + K\rho)$, the only decimal→double boundary besides the trig angle.
    - fact: '`OverflowException` / non-finite / negative $r$ → `RadiusUnderflow`, `Radius = NaN`, polyline breaks.'
  - subject: SelectRecentYears
    clauses:
    - fact: most recent `YearsToOverlay` calendar years present, ascending.
    - fact: Output traces sorted by `(SeriesId, CalendarYear)`.
  - clauses:
    - fact: Mean path built only when `IncludeMeanPath` and $\ge$ `MinYearsForMeanPath` overlaid years;
    - fact: per canonical day-of-year bin (`SeasonalityCalendar.CanonicalDaysPerYear` = 366 bins, keyed by `CanonicalDayIndex`)
        the mean of every selected year's valid $\rho$;
    - fact: a bin from fewer than `MinYearsForMeanPath` years is skipped;
    - fact: angle on the same canonical 366 basis as the traces (bin 365 = 31 December, $u = 365/366$, does not fold onto
        the apex);
    - fact: same $K$ / $R_0$;
    - fact: never widens `MinRadius` / `MaxRadius`.
    - fact: Retrospective, year-internal, non-predictive.
  - subject: Guards
    clauses:
    - fact: strictly-ascending `Timestamp` per series else `ArgumentException`;
    - fact: null `series` → `ArgumentNullException`;
    - fact: null entry → `ArgumentException`;
    - fact: '`SignedUnitFromBounds` needs `BoundsLow < BoundsHigh` else `ArgumentException`.'
```

### Seasonality Domain Types

```yaml
id: api_specification_0152
kind: api
scope: 21. Seasonality Chart Engine & Overlay / Seasonality Domain Types
definition:
  items:
  - subject: StockAnalyzer.Core.Analysis.SeasonalityChartTypes
  - value: '`enum SeasonalityRadiusMode { PercentVsYearStart, SignedUnitFromBounds, ZScoreWithinYear }`.'
  - clauses:
    - fact: '`enum SeasonalitySampleStatus { Valid, NonPositiveBase, RadiusUnderflow, InsufficientData, InsufficientSamples,
        ZeroVariance }`.'
    - fact: '`InsufficientData` = missing source value / mode not applicable;'
    - fact: '`InsufficientSamples` = `ZScoreWithinYear` with fewer than `MinValidSamplesForZScore` valid values in the year;'
    - fact: '`ZeroVariance` = `ZScoreWithinYear` with enough values but year variance $\le$ `RateOfChangeEpsilon` (constant
        year or overflow).'
    - fact: Non-`Valid` members are added at the end;
    - fact: renderers only branch on `Valid`.
  - clauses:
    - fact: '`enum SeasonalityDisplayMode { PolarClock, LinearYearOverlay, MonthlyReturnsTable }` — View-layer renderer selector;'
    - fact: engine output identical for every mode;
    - fact: switching never re-runs analysis.
  - value: '`readonly record struct SeasonalityPoint(DateTime Timestamp, decimal? Value)`.'
  - subject: sealed class SeasonalitySeriesInput
    value: '`SeriesId` (int), `Label` (string), `RadiusMode`, `Points` (`IReadOnlyList<SeasonalityPoint>`, strictly ascending),
      `BoundsLow` / `BoundsHigh` (`decimal?`, `SignedUnitFromBounds` only).'
  - clauses:
    - fact: '`readonly record struct SeasonalityChartParameters(uint YearsToOverlay, decimal? ManualBaseRadius = null, decimal?
        ManualScaleFactor = null, bool IncludeMeanPath = false)`.'
    - fact: '`Validate()`: `YearsToOverlay` in `[MinYearsToOverlay, MaxYearsToOverlay]`, `ManualBaseRadius` $\ge 0$, `ManualScaleFactor`
        $> 0$;'
    - fact: else `ArgumentOutOfRangeException`.
  - clauses:
    - fact: '`readonly record struct SeasonalitySample(DateTime Timestamp, int CanonicalDayIndex, double YearFraction, double
        PlotAngleRadians, SeasonalitySampleStatus Status, decimal? Value, decimal? RateOfChange, double Radius)`.'
    - fact: '`CanonicalDayIndex` in `[0, 365]` (`SeasonalityCalendar`);'
    - fact: '`YearFraction` = `CanonicalDayIndex / 366`.'
    - fact: '`Radius` = `NaN` when not drawable.'
  - subject: sealed class SeasonalityYearTrace
    clauses:
    - fact: '`SeriesId`, `SeriesLabel`, `CalendarYear`, `RadiusMode`, `Samples` (`IReadOnlyList<SeasonalitySample>`).'
    - fact: 'One polyline: one series over one calendar year.'
  - clauses:
    - fact: '`readonly record struct SeasonalityMeanPathSample(int CanonicalDayIndex, double YearFraction, double PlotAngleRadians,
        SeasonalitySampleStatus Status, decimal? RateOfChange, double Radius, int SampleCount)`.'
    - fact: Distinct from `SeasonalitySample` — a mean-path bin has no source bar, so no `Timestamp` / `Value`.
    - fact: '`SampleCount` = overlaid years averaged into the bin, always $\ge$ `MinYearsForMeanPath`;'
    - fact: the polar renderer maps it to per-segment mean-path opacity (linear from a floor at `MinYearsForMeanPath` supporting
        years to opaque at the overlay depth — see SEASONALITY_CHART_SPEC.md §6.6).
  - subject: sealed class SeasonalityMeanPath
    value: '`SeriesId`, `SeriesLabel`, `RadiusMode`, `Samples` (`IReadOnlyList<SeasonalityMeanPathSample>`, ascending by `CanonicalDayIndex`).'
  - subject: sealed class SeasonalityChartResult
    value: '`Parameters`, `Traces` (`IReadOnlyList<SeasonalityYearTrace>`, ordered `(SeriesId, CalendarYear)`), `BaseRadius`
      ($R_0$, double), `ScaleFactor` ($K$, double), `MinRadius` / `MaxRadius` (double, 0 when none drawable), `CalendarYears`
      (`IReadOnlyList<int>`, ascending), `MeanPaths` (`IReadOnlyList<SeasonalityMeanPath>`, empty unless opted in and $\ge$
      `MinYearsForMeanPath` years).'
  - subject: static class SeasonalityChartConstants
    value: '`MinYearsToOverlay` = 1, `MaxYearsToOverlay` = 100, `SeasonalityBasePaletteSize` = 10, `InnerMarginRadius` = 10m,
      `TargetRadialSpan` = 100m, `RateOfChangeEpsilon` = 1e-10m, `MinValidSamplesForZScore` = 2, `MinYearsForMeanPath` = 2,
      `MonthlyReturnColorEpsilon` = 0m.'
  - clauses:
    - fact: '`static class SeasonalityCalendar` (`StockAnalyzer.Core.Analysis`): `const int CanonicalDaysPerYear = 366` (SSoT
        for the value 366 — per-sample / spoke divisor and mean-path bin count; replaces the former `MeanPathDayBinCount`
        366 and `CanonicalYearDays` 365);'
    - fact: '`int CanonicalDayIndex(DateTime)` → `[0, 365]`;'
    - fact: '`double SeasonalPosition(DateTime)` = `CanonicalDayIndex / CanonicalDaysPerYear`;'
    - fact: '`double PlotAngleRadians(double u)` = `pi/2 - 2*pi*u` (the one plot-angle definition, shared by the engine and
        the polar layout builder).'
```

### SeasonalityMonthlyReturnsEngine

```yaml
id: api_specification_0153
kind: api
scope: 21. Seasonality Chart Engine & Overlay / SeasonalityMonthlyReturnsEngine
definition:
  items:
  - value: '`StockAnalyzer.Core.Analysis.SeasonalityMonthlyReturnsEngine` (pure static, `decimal` domain, separate aggregation
      — engine unchanged):'
  - clauses:
    - fact: '`SeasonalityMonthlyReturnsTable Build(SeasonalityChartResult result, DateTime? referenceDate = null)` and `DateTime? ResolveLatestBaseSampleDate(SeasonalityChartResult result)`.'
    - fact: Reads series 0 only.
    - fact: No base trace or no years → `SeasonalityMonthlyReturnsTable.Empty`.
    - conditional_rule: When `referenceDate` is supplied, uses `ResolveLatestBaseSampleDate(result)` and `TimeFrameAggregator.IsPartialPeriod(lastBarTs, TimeFrame.MN1, referenceDate.Value)` to flag both that month cell and its cycle Annual cell with `IsPartial = true` (consumed by both `SeasonalityChartViewModel` and MCP `GetSeasonalityTool`). When `referenceDate` is `null`, every cell keeps `IsPartial = false`.
  - clauses:
    - fact: '`decimal? AnnualReturn(SeasonalityYearTrace trace)` (independent static method): the last `Valid` sample''s $\rho$
        (`RateOfChange`), scanning from the end, or `null`.'
    - conditional_rule: For `PercentVsYearStart` this equals $V_{\text{last}} / V_{\text{base}} - 1$ (start/end simple return,
        not the compound of the monthly-returns column).
    - fact: Single source of truth for the plot legend's annual figure and the table's annual row.
  - subject: Cell (definition D-C)
    clauses:
    - fact: year base close = first sample `Value > 0`;
    - fact: per month the last available close;
    - fact: previous reference = nearest earlier month with a close, falling back to the year base close;
    - fact: return $= (\text{monthClose} / \text{previousClose}) - 1$;
    - fact: a month with no close is `null` (not zero);
    - fact: a zero previous close is skipped.
  - subject: sealed class SeasonalityMonthlyReturnsTable
    clauses:
    - fact: '`AnnualRowIndex` = 12, `RowCount` = 13 (Jan..Dec + annual);'
    - fact: '`Years` (ascending, mirrors `SeasonalityChartResult.CalendarYears`);'
    - fact: '`RowAverages` (`IReadOnlyList<decimal?>`, length `RowCount`, arithmetic mean of each row''s defined cells including partial cells — never compounded, confirmation Q2);'
    - fact: '`CompletedRowAverages` (`IReadOnlyList<decimal?>`, length `RowCount`, arithmetic mean of each row''s defined non-partial cells; `null` when a row has zero completed defined cells, equal to `RowAverages` when built without `referenceDate`);'
    - fact: '`Cell(rowIndex, yearIndex)`, `Row(rowIndex)`;'
    - fact: '`Empty` (all-undefined, no years).'
  - value: '`readonly record struct SeasonalityMonthlyReturnCell(decimal? Return, bool IsPartial = false)`, `IsDefined`.'
```

### ISeasonalityChartDataSource

```yaml
id: api_specification_0154
kind: api
scope: 21. Seasonality Chart Engine & Overlay / ISeasonalityChartDataSource
definition:
  items:
  - value: Interface `ISeasonalityChartDataSource` (`StockAnalyzer.Avalonia.Services`), implementation `SeasonalityChartDataSource`,
      DI `AddSingleton` (one shared instance across every Seasonality Chart tab and detached window).
  - value: '`SeasonalityChartResult? Current`, `string? ActiveSymbol`, `bool HasActiveSymbol`, `IReadOnlyDictionary<int, SeasonalityRadiusMode>
      RadiusModeOverrides`, `event EventHandler? Changed`.'
  - subject: void SetActiveSymbol(string?)
    clauses:
    - fact: trim;
    - fact: null/whitespace → null;
    - fact: no-op when equal to `ActiveSymbol` (`OrdinalIgnoreCase`);
    - fact: else set `ActiveSymbol`, clear `Current`, raise `Changed`.
  - subject: void SetRadiusModeOverrides(IReadOnlyDictionary<int, SeasonalityRadiusMode>?)
    clauses:
    - fact: stores a copy;
    - fact: does not analyse or raise `Changed`.
    - fact: A `SignedUnitFromBounds` override is dropped for series 0.
  - subject: Task AnalyzeAsync(SeasonalityChartParameters parameters, CancellationToken ct = default)
    clauses:
    - fact: validates;
    - fact: '`InvalidOperationException` when no active symbol;'
    - fact: fetches `IDataService.LoadCandlesAsync(symbol, TimeFrame.D1, requiredBars)` with `requiredBars` = `YearsToOverlay`
        × `TradingDaysPerYearEstimate` (260) + `FetchMarginBars` (40);
    - fact: per-symbol cache (`OrdinalIgnoreCase`) reused at equal/shallower depth, refetched deeper;
    - fact: daily feed collapsed to one candle per calendar day (last wins), strictly ascending;
    - fact: runs the engine on `Task.Run`;
    - fact: sets `Current`;
    - fact: raises `Changed`.
    - fact: '`Current` write and `Changed` fan-out resume on the caller''s context (`ConfigureAwait(true)`);'
    - fact: the fetch IO keeps `ConfigureAwait(false)`.
```

### SeasonalityChartViewModel

```yaml
id: api_specification_0155
kind: api
scope: 21. Seasonality Chart Engine & Overlay / SeasonalityChartViewModel
definition:
  items:
  - clauses:
    - fact: '`StockAnalyzer.Avalonia.ViewModels.SeasonalityChartViewModel`, DI `AddTransient`, `IDisposable`.'
    - fact: Ctor `(ISeasonalityChartDataSource dataSource, IChartSettingsManager? chartSettingsManager = null)`.
  - value: Constructor calls `UpdateFromDataSource()`, then schedules an analysis when `HasActiveSymbol && Current is null
      && !IsAnalyzing` (recovers the missed one-shot `Changed` for a tab created after the symbol was set).
  - clauses:
    - fact: Re-analysis debounced by `ReanalyzeDebounceInterval` (`DefaultReanalyzeDebounce` = 350 ms, generation-token superseded).
    - fact: 'Triggers: `YearsToOverlay` (default `DefaultSeasonalityYearsToOverlay` = 10; two-way bound to `GlobalChartSettings.SeasonalityYearsToOverlay`,
        loop-guarded), `ManualBaseRadius`, `ManualScaleFactor`, `ShowMeanPath`, a `SeasonalitySeriesRow.RadiusMode` change.'
    - fact: 'Non-triggers (pure render): `GridOpacityPercent` (default 60), `GridDashed`, `UseVisibleRangeOrigin`, `DisplayMode`,
        a `SeasonalityYearRow` visibility toggle or line-thickness override (republishes `YearDrawStates` only).'
  - subject: StatusText
    clauses:
    - fact: '`"Overlaid N year(s) for {symbol}."` / `"No seasonality data was available for this symbol."` / empty (active
        symbol, no result — analysis already scheduled) / `"Load a chart to overlay its seasonality."`;'
    - fact: '`"Analyzing {symbol} seasonality..."` while running;'
    - fact: exception message or `"Could not analyze {symbol} seasonality ({ExceptionType})."` on failure (every path clears
        `IsAnalyzing`).
  - clauses:
    - fact: '`HasDrawnResult` = result with $\ge 1$ trace.'
    - fact: '`HasStatusText` = `!HasDrawnResult && StatusText` non-empty (the on-chart status line binds this).'
  - subject: SeriesRows
    clauses:
    - fact: at most one row (series 0).
    - fact: '`RadiusModes` exposed to the picker = `PercentVsYearStart`, `ZScoreWithinYear` (`SignedUnitFromBounds` omitted).'
  - clauses:
    - fact: '`OpenSettingsGroup` is one of `Basic` / `Display` / `Series` / `Years` / null.'
    - fact: '`YearRows` (`ObservableCollection<SeasonalityYearRow>`, newest first) exposes per-year `IsVisible`, a colour
        swatch, and `LineThicknessOverride` (`float?`, blank inherits `GlobalChartSettings.SeasonalityLineThickness`);'
    - fact: '`EffectiveLineThickness` = override ?? common.'
    - fact: A row edit records a session-only per-symbol state and republishes `YearDrawStates` (`IReadOnlyList<SeasonalityYearDrawState>`);
    - fact: it never re-analyses.
    - fact: The state map clears on an `ActiveSymbol` change.
  - subject: Settings-derived
    clauses:
    - fact: '`YearPalette` (10 `Color`), `LegendFontSize`, `AxisFontSize`, `MonthlyTableFontSize`, `MonthlyReturnsStyle`,
        `ReturnPositiveColor` / `ReturnNegativeColor` / `ReturnNeutralColor` (`Color`, from `SeasonalityMonthlyUpColor` /
        `DownColor` / `NeutralColor`), `MonthlyReturns` (built via `SeasonalityMonthlyReturnsEngine.Build(result, ResolveLatestBaseSampleDate(result))`), `YearRows` — recomputed on construction and every `IChartSettingsManager.SettingsChanged`.'
    - fact: '`BrushFromHex` delegates to a shared `ColorFromHex`.'
```

### Seasonality Plot Controls

```yaml
id: api_specification_0156
kind: api
scope: 21. Seasonality Chart Engine & Overlay / Seasonality Plot Controls
definition:
  items:
  - clauses:
    - fact: '`SeasonalityPolarPlotControl` / `SeasonalityLinearPlotControl` (`StockAnalyzer.Avalonia.Views.Controls`).'
    - fact: '`StyledProperty`: `Result`, `YearPalette`, `YearDrawStates`, `LegendFontSize`, `AxisFontSize`, `ReturnPositiveColor`,
        `ReturnNegativeColor`, `ReturnNeutralColor`, `GridRhoStep`, `GridOpacityPercent`, `GridDashed`, `UseVisibleRangeOrigin`,
        `EndpointMarkerRadius` (polar only for the last two).'
  - clauses:
    - fact: Draw through a custom draw operation derived from `SkiaLeaseDrawOperation` (`StockAnalyzer.Avalonia.Views.Controls`,
        shared base owning the Skia lease and the `ICustomDrawOperation` contract);
    - fact: each control adds only snapshot fields and a `RenderCore(SKCanvas, Rect)` override forwarding to `RenderSkia`.
    - fact: '`Render(DrawingContext)` (UI thread) constructs a fresh operation per paint (`context.Custom(new ...)`) and snapshots
        into it: `YearPalette` (as `SKColor[]`), the `YearDrawStates` lookup, `AxisFontSize`, `LegendFontSize`, `EndpointMarkerRadius`,
        the legend scroll offset, and `ReturnPositive/Negative/NeutralColor` as a `SeasonalityLegendSignColors`;'
    - fact: palette and lookup conversions are cached against the source list instance.
    - fact: '`Equals(ICustomDrawOperation)` is always `false` (custom-draw-operation lifetime rule, SA_RENDERING_PERFORMANCE.md
        section 1).'
    - fact: '`RenderCore` / `RenderSkia` (render thread) read only the snapshot;'
    - fact: reading a `StyledProperty` there calls `AvaloniaObject.VerifyAccess()` and throws.
    - fact: The render-thread snapshot discipline mirrors `SpiralPhasePlotControl`;
    - fact: the shared base and per-paint operation do not.
    - fact: The theme is resolved via DI (`IThemeManager`), not a `StyledProperty`.
  - subject: Screen projection (data coordinates → pixels; internal, shared with layout tests)
    clauses:
    - fact: '`TryProjectPoint(radius, angleRadians, centerX, centerY, scale, displayBaseRadius)` → $x = C_x + (r - R_\text{disp})\cos\theta
        \cdot \text{scale}$, $y = C_y - (r - R_\text{disp})\sin\theta \cdot \text{scale}$ ($y$ subtracted; rejected when $r$/$\theta$/$R_\text{disp}$
        non-finite, $R_\text{disp} < 0$, $r < R_\text{disp}$, or out of `float` range).'
    - fact: '`TryProjectLinearPoint(yearFraction, rho, plotLeft, plotBottom, plotWidth, rhoMin, yScale)` → $x = \text{plotLeft}
        + u \cdot \text{plotWidth}$, $y = \text{plotBottom} - (\rho - \rho_{\min}) \cdot \text{yScale}$.'
    - fact: With $\theta = \pi/2 - 2\pi u$ the polar projection runs $u = 0$ up, $0.25$ right, $0.5$ down, $0.75$ left (clockwise).
  - subject: '`SeasonalityPolarPlotControl` internal helpers (shared with layout tests)'
    clauses:
    - fact: '`ResolvePolarOuterRadius(shorterEdge, reserve)` = `min(shorterEdge × RadialFillFraction, shorterEdge/2 − reserve)`
        with `RadialFillFraction = 0.48d` (`SeasonalityPolarPlotLayoutConstants`);'
    - fact: '`ResolvePolarRingReserve(shorterEdge, radialSpan, maxGridDisplayRadius)` = the font-independent rho-tick overhang
        past `radialSpan` plus one `MonthLabelGap`.'
    - fact: '`ResolveFontConstrainedOuterRadius(outerRadius, shorterEdge, gridOverhangFactor, axisTextSize)` = `min(outerRadius,
        maxAllowedSpokeOuter / gridOverhangFactor)` with `maxAllowedSpokeOuter = (shorterEdge / 2) - (MonthLabelGap + (axisTextSize
        * FontLineHeightMultiplier) + MonthLabelSafetyPadding)` (`FontLineHeightMultiplier = 1.35f`, `MonthLabelSafetyPadding
        = 2f`);'
    - fact: production `RenderSkia` and the layout tests both call this single function, so the two never diverge.
    - fact: Spoke month labels at 12 o'clock apex and 6 o'clock base are guaranteed unclipped across all `StartMonth` offsets
        (1..12).
  - subject: Zero-Allocation circular trace clipping
    clauses:
    - fact: '`SeasonalityPolarPlotControl` maintains a reusable cached `_traceClipPath` (`SKPath`), reset and populated via
        `AddCircle` per paint.'
    - fact: Trace lines and mean paths are clipped to the outer ring boundary, preventing visual overflow.
    - fact: In-progress year endpoint marker (`DrawEndpointMarker`) is rendered unclipped on top with background-colored halo
        ring and solid color dot at `EndpointMarkerRadius`.
  - subject: '`SeasonalitySharedAxisFormatting` (internal, single source of truth for both renderers)'
    clauses:
    - fact: month spokes on the canonical 366-slot basis via `SeasonalityCalendar` respecting `StartMonth` offset;
    - fact: '`CalculateNiceStep` 1/2/5 × $10^n$ grid ticks capped at `MaximumGridCircleCount` (8), or a positive manual step
        (`GridRhoStep`, public API, not UI-bound);'
    - fact: the outermost tick is guaranteed to reach or exceed $\rho_{\max}$ within the cap — a manual step too fine to do
        so within `MaximumGridCircleCount` ticks has its last permitted tick force-snapped exactly to $\rho_{\max}$, sacrificing
        its "nice number" label only in that case;
    - fact: signed-percent label `"+0.#%;-0.#%;0%"`;
    - fact: legend one row per year newest-first (row index = recency rank = palette slot).
    - fact: '`readonly record struct SeasonalityLegendEntry(int CalendarYear, string Label, string AnnualReturnLabel = "",
        SeasonalityMonthlyReturnSign Sign = Neutral)`;'
    - fact: '`readonly record struct SeasonalityLegendSignColors(SKColor Positive, Negative, Neutral)` with `IsUnset` / `ForSign`;'
    - fact: '`public readonly record struct SeasonalityYearDrawState(int CalendarYear, bool IsVisible, float EffectiveLineThickness)`.'
    - fact: '`ResolveYearColor(recencyIndex, overridePalette, theme)` prefers the settings `YearPalette` (`SeasonalityBasePaletteSize`
        = 10 slots);'
    - fact: a rank past the palette length keeps its base slot's hue/alpha and shifts value/saturation via `DeriveYearShade(baseColor,
        rank / length)`.
```

### SeasonalityMonthlyReturnsPresentation

```yaml
id: api_specification_0157
kind: api
scope: 21. Seasonality Chart Engine & Overlay / SeasonalityMonthlyReturnsPresentation
definition:
  items:
  - clauses:
    - fact: '`StockAnalyzer.Avalonia.Views.Controls.SeasonalityMonthlyReturnsPresentation.Create(table, annualRowLabel, averageColumnLabel[,
        style])`.'
    - instruction: Always `InvariantCulture` English text;
    - fact: cell format `"+0.0%;-0.0%;0.0%"`;
    - fact: undefined cell `"—"`.
    - fact: Exposes `Frame` (a `SeasonalityMonthlyReturnsFrame`).
    - fact: 'Supports `SeasonalityMonthlyTableOrientation`: `MonthsAsRows` (Columns = Years + Avg, Rows = Months (12) + Annual) and
        `MonthsAsColumns` (Columns = Months (12) + Annual, Rows = Years + Avg).'
  - clauses:
    - fact: '`enum SeasonalityMonthlyReturnSign { Neutral, Positive, Negative }`.'
    - fact: '`static SeasonalityMonthlyReturnSign SeasonalityMonthlyReturnsPresentation.ClassifyReturnSign(decimal amount)`:
        `Positive` when amount $>$ `MonthlyReturnColorEpsilon` (0), `Negative` when $<$ its negation, else `Neutral`.'
    - fact: The single rule shared by the table cells and the plot legend's annual-return colour.
  - clauses:
    - fact: '`readonly record struct SeasonalityMonthlyReturnsStyle(IBrush Positive/Negative/NeutralBackground, IBrush Positive/Negative/NeutralForeground,
        double FontSize)` — pre-resolved from the Seasonality settings page.'
    - fact: '`Default` from `ChartSettingsConstants`.'
  - value: '`readonly record struct SeasonalityMonthlyReturnsFrame(double CellWidth, double CellHeight, double RowHeaderWidth,
      double FrameWidth, double FrameHeight)`.'
  - subject: static class SeasonalityMonthlyReturnsMetrics
    clauses:
    - fact: base geometry authored at `BaselineFontSize` (`DefaultSeasonalityFontSize` = 14) — `CellWidth` = 68 (sized for
        a four-digit signed percent `-1234.5%` plus margin), `CellHeight` = 22, `RowHeaderWidth` = 62, `HeaderRowCount` =
        1.
    - fact: '`FontScale(fontSize)` = 1 at/below the baseline (or non-finite) else `fontSize / 14`.'
    - fact: '`Resolve(tableFontSize, columnCount, rowCount)` → `SeasonalityMonthlyReturnsFrame`: each dimension `Ceiling(base
        × FontScale)`;'
    - fact: '`FrameWidth` = `RowHeaderWidth` + `columnCount` × `CellWidth`;'
    - fact: '`FrameHeight` = (`HeaderRowCount` + `rowCount`) × `CellHeight`.'
```

### Seasonality Settings

```yaml
id: api_specification_0158
kind: api
scope: 21. Seasonality Chart Engine & Overlay / Seasonality Settings
definition:
  items:
  - subject: '`GlobalChartSettings` fields'
    clauses:
    - fact: '`SeasonalityYearsToOverlay` (uint, default `ChartSettingsConstants.DefaultSeasonalityYearsToOverlay` = 10, `Validate`
        clamps `MinYearsToOverlay` (1)..`MaxYearsToOverlay` (100));'
    - fact: '`SeasonalityStartMonth` (int, default `DefaultSeasonalityStartMonth` = 1, `Validate` clamps `MinSeasonalityStartMonth`
        (1)..`MaxSeasonalityStartMonth` (12));'
    - fact: '`SeasonalityEndpointMarkerRadius` (float, default `DefaultSeasonalityEndpointMarkerRadius` = 4.5f, `Validate`
        clamps `MinSeasonalityEndpointMarkerRadius` (1.0f)..`MaxSeasonalityEndpointMarkerRadius` (15.0f); step `SeasonalityEndpointMarkerRadiusStep`
        = 0.5f);'
    - fact: '`SeasonalityTableOrientation` (`SeasonalityMonthlyTableOrientation` enum, default `MonthsAsRows`);'
    - fact: '`SeasonalityLineThickness` (float, default `DefaultSeasonalityLineThickness` = 1.0f, `Validate` clamps `MinSeasonalityLineThickness`
        (0.5f)..`MaxSeasonalityLineThickness` (5.0f); step `SeasonalityLineThicknessStep` = 0.5f);'
    - fact: '`SeasonalityLegendFontSize`, `SeasonalityAxisFontSize`, `SeasonalityMonthlyTableFontSize` (default `DefaultSeasonalityFontSize`
        = 14f, `Validate` clamps `MinDrawingFontSize`..`MaxDrawingFontSize`);'
    - fact: '`SeasonalityMonthlyUpColor` / `DownColor` / `NeutralColor` (default `#FF4CAF50` / `#FFF44336` / `#FF787B86`,
        invalid hex reset to default);'
    - fact: '`SeasonalityYearColor1`..`10` (a fixed hue-separated sequence defined independently of the reverse-watch phase
        palette, filling to `SeasonalityBasePaletteSize` = 10: `#00AA00`, `#EE0000`, `#B366FF`, `#005500`, `#E6B800`, `#FF3399`,
        `#88CC00`, `#607D8B`, `#E65C5C`, `#00BFFF`; no same-family hue on adjacent recency slots, wrap included).'
  - clauses:
    - fact: '`SeasonalitySettingsViewModel` (`AddTransient`), a top-level Settings category above "Chart";'
    - fact: binds `StartMonth`, `EndpointMarkerRadius`, and `TableOrientation` to `ChartSettingsConstants` SSoT properties;
    - fact: '`IsModified` compares font sizes with `FontEpsilon` = 0.01f and all numeric bounds, enums, and palette slots
        against the snapshot.'
```

### ChartViewModel wiring

```yaml
id: api_specification_0159
kind: api
scope: 21. Seasonality Chart Engine & Overlay / ChartViewModel wiring
definition:
  items:
  - value: Ctor trailing optional parameter `ISeasonalityChartDataSource? seasonalityChartDataSource = null`.
  - clauses:
    - fact: '`OnSymbolChanged` (validated symbol) calls `_seasonalityChartDataSource?.SetActiveSymbol(value)`.'
    - fact: '`OnCandlesChanged` never touches the seasonality source, so the startup default-symbol auto-load (which fires
        `OnCandlesChanged` but not `OnSymbolChanged`) leaves a freshly opened Seasonality Chart idle until a symbol is actually
        chosen.'
```

---

## 22. Backtest Simulation Engine (P1)

### Core Interface Contract

```yaml
id: api_specification_0160
kind: api
scope: 22. Backtest Simulation Engine (P1) / Core Interface Contract
definition:
  items:
  - subject: Namespace
    value: '`StockAnalyzer.Core.Services.Backtest.Engine` (Services), `StockAnalyzer.Core.Models.Backtest.Engine` (Models)
      - deliberately separate from the legacy `StockAnalyzer.Core.Models.Backtest` namespace root (`Trade.cs`, `BacktestStatistics.cs`),
      which is untouched and out of scope.'
  - subject: IBacktestEngine
    signature: '`BacktestResult Run(BacktestInput input, BacktestConfiguration configuration, IBacktestStrategy strategy,
      CancellationToken cancellationToken = default)`'
    clauses:
    - fact: Deterministic, next-bar-fill simulation (a strategy signal on bar `i` can only fill from bar `i+1` onward).
    - fact: 'Sole implementation `BacktestEngine` (constructor: `IIndicatorFactory` (required), `ILogger<BacktestEngine>?
        logger = null`).'
    - fact: '`cancellationToken` defaults to `CancellationToken.None` (P3 Hardening Task 5, safe extension - every prior
        3-argument call keeps its exact behavior). Legacy null/configuration validation runs first; cancellation is then
        checked before the zero-bar return, at the top of the bar loop, once per request inside indicator batch-preparation
        (Gate G2), and immediately before a normal return. A requested cancellation throws `OperationCanceledException`.'
    - fact: 'DI (Avalonia composition root): `IBacktestEngine` -> `BacktestEngine` singleton; `IBacktestDiagnosticEngine` (`RunWithDiagnostics`, see Run diagnostics) resolves to the SAME instance, never a
        second registration (owner decision 2026-09-20, G3). No ViewModel uses `IBacktestDiagnosticEngine` yet - UI adoption is deferred; `BacktestWindowViewModel` still calls `IBacktestEngine.Run`.'
  - subject: IBacktestStrategy
    clauses:
    - fact: '`string Name { get; }`'
    - fact: '`IReadOnlyList<StrategyIndicatorRequest> GetRequiredIndicators()` - declared once per run, batch-computed before
        the bar loop (Gate G2), never per-bar.'
    - fact: '`StrategyOrderRequest? Evaluate(StrategyContext context)` - called at most once per bar, only while `BarIndex
        >= TradingStartIndex` and `Equity > 0`; returns null for "no action this bar".'
    - fact: '`StrategyOrderRequest? EvaluateExit(StrategyContext context)` - optional second signal for the same bar (default interface
        implementation returns null). Only an Exit-type request (`LongExit`/`ShortExit`) is honored; it accompanies an Entry-type
        request of `Evaluate` as the close of a same-bar reversal. The engine keeps up to one Entry-type and, independently, one
        Exit-type pending order (two slots); a still-pending order of the same type is never overwritten.'
  - subject: StrategyContext
    clauses:
    - fact: 'Deliberately narrow read-only struct exposed to a strategy: `BarIndex`, `Bar` (`CandleData`), `PositionSide` (`TradeSide?`, null while Flat), `Snapshot` (`EquityPoint`), `PendingOrderId` (`long?`), `PendingEntryOrderId` / `PendingExitOrderId` (`long?`, additive: the id pending in each slot, used to name an order for cancellation), `Indicators` (`IndicatorSeriesSet`), `EntryPrice` (`decimal?`).'
    - fact: '`PendingOrderId` is the Exit-type pending order''s id when both order slots are occupied, else the Entry-type order''s id, else null.'
    - fact: '`EntryPrice` is null while Flat and the open position''s entry price while holding one. It is an approved part of the contract (user decision 2026-09-20), not an exception: a strategy cannot express entry-price-relative Stop-Loss, Take-Profit or trailing stops without knowing its own entry price, so providing it read-only is legitimate trading context and does not break the engine''s encapsulation.'
    - fact: No other engine internals (Cash, HeldMargin) are reachable from a strategy.
  - subject: IndicatorSeriesSet
    value: '`decimal? ValueAt(string key, int barIndex)` - index-based lookup only, so a strategy can read the current and
      previous bar''s indicator value but can never reach past the engine-supplied index. The series themselves are
      precomputed over the whole range, so look-ahead through a series value is prevented by the Indicator Causality Guard
      (next record), not by this API alone.'
  - subject: Built-in strategies
    clauses:
    - fact: '`NoOpBacktestStrategy` (`Name` = "NoOp"): requests the caller''s selected indicators for precomputation and never trades (`Evaluate` returns null), so every run completes with zero trades. Used when the configuration has no condition entry.'
    - fact: '`ConditionBasedBacktestStrategy` (`Name` = "ConditionBased"): signal-generating strategy driven by user-defined comparison conditions (Condition-Based Strategy record); selected instead of `NoOpBacktestStrategy` when at least one condition entry exists.'
    - fact: A built-in SMA Cross strategy was scoped, then explicitly cancelled by user decision (see `docs/ja/Future_Improvements.md` 2026-09-16 entry).
  - subject: StrategyIndicatorRequest output selection
    value: '`StrictOutputName` is an optional trailing `bool` (default `false`). Legacy requests retain the existing
      missing-name-to-Main fallback. ConditionBased requests opt in with `true`: blank/Main and the Price indicator''s
      matching `PriceSource` alias, the catalog''s primary display alias (for example `SMA`), and catalog aliases backed by
      the primary values normalize to `Main`; any other name must match an emitted series with ordinal equality
      or the run fails.'
```

### Indicator Causality Guard

```yaml
id: api_specification_0191
kind: api
scope: 22. Backtest Simulation Engine (P1) / Indicator Causality Guard
definition:
  items:
  - subject: Rule
    value: An indicator output may be used in a backtest only if its value at bar `t` depends solely on bars `<= t`. The plot
      position is irrelevant; what matters is when the information could be known.
  - subject: SSoT
    clauses:
    - fact: '`BacktestIndicatorEligibility` (`StockAnalyzer.Core.Services.Backtest.Engine`) is the only list of refused outputs.'
    - fact: '`NonCausalIndicatorTypes` = `MarketStructureShift`, `TimeAtPrice`, `VolumeProfile`, `ZigZag` (whole-range distributions / repainting pivots; every series). `MarketStructureShift` paints its shift lines back to a pivot that later bars confirm.'
    - fact: '`NonCausalSeries` = `Ichimoku` / `CoreIchimokuIndicator.ChikouSpanSeriesName` (single series; the rest of the indicator is causal).'
    - fact: '`SynchronousCalculationUnsupportedTypes` = `CointegrationSpread`, `CrossTickerDtw`, `MansfieldRS`, `MarketBreadth`, `McClellanOscillator`, `PairRatio`, `PairSpread`, `Ratiocator`, `RollingAlpha`, `RollingBeta`, `RollingRSquared` (no usable synchronous calculation result on default parameters: the two-symbol indicators and the universe-breadth indicators, which have no value without a comparison symbol or precomputed universe breadth and are therefore not evaluable by the L2 causality test; Python/async-only or placeholder-only types belong here too). `Entropy`, `Garch11` and `HurstExponent` were placeholders that returned only nulls; WebAiExpansion plan 04 implemented them (2026-11-14) and removed them from the list.'
    - fact: 'The L2 causality test (`L2_IndicatorCausalityTests`) fails when an entry of either type-level list no longer matches the indicator (a listed indicator that is now causal or now computes synchronously must be removed from the list), so a list cannot go stale unnoticed. `ThreeLineBreakSignal` was removed from `SynchronousCalculationUnsupportedTypes` once it computed synchronously.'
    - fact: '`ScreenerIndicatorEligibility` (`StockAnalyzer.Core.Services.Screener`) is the one eligibility entry of the Screener (the tab, `sa_run_screener`, the MCP side resolver and template advisor, `sa_get_capabilities` `screenerEligibility`). Its rule is the Backtest rule with one exception: the `SynchronousCalculationUnsupported` and `CrossTickerUnsupported` reasons are lifted for `ICrossTickerIndicator` and `IUniverseBreadthIndicator` types (`IsScreenerPrecomputedExternalType`, cached per type), and the series-level `NonCausal` rule still applies; `BacktestIndicatorEligibility`, the Backtest, L2, training and inference refuse `CrossTickerUnsupportedTypes` (`Correlation`, `CrossCorrelation`, `RankCorrelation`); the Scatter rules and registration use `CheckForScatter` / `IsTypeBlockedForScatter` (the Ticker Dashboard signals use the Screener rule), which lift only `CrossTickerUnsupported` (`IScreenerCatalogProvider.GetCatalogItems` therefore lists the three and the Backtest selection filters them out itself). The two-symbol exception is backed by `L2_TwoTickerIndicatorCausalityTests` (the primary and the comparison bars are poisoned separately for all two-ticker types), while `L2_IndicatorCausalityTests` still exercises blank-symbol Price-vs-Volume causality.'
    - fact: '`Check(type, outputName)` returns `BacktestIndicatorViolationReason{None, NonCausal, SynchronousCalculationUnsupported, CrossTickerUnsupported}`; series names compare case-insensitively; a blank output name is the main series and is never blocked at series level. Helpers: `IsAllowed`, `IsTypeBlocked`, `Describe`, `IsNonCausalSeries(type, outputName)` (the series-level rule alone; also used by the analysis pipeline for a dynamic-period driver, where a Chikou driver falls back to Close).'
    - fact: 'The three lists are immutable at runtime (`FrozenSet` / `ImmutableArray` behind `IReadOnlyCollection`). Ichimoku series names are constants on `CoreIchimokuIndicator` (`TenkanSenSeriesName`, `KijunSenSeriesName`, `SenkouSpanASeriesName`, `SenkouSpanBSeriesName`, `ChikouSpanSeriesName`).'
  - subject: Ichimoku
    value: 'Senkou spans are stored at their plot position (`SenkouSpanA[t]` is the cloud drawn at bar `t`) and are allowed. `ChikouSpan[t]` carries
      `Close[t + Displacement]` (a future bar) and is refused; use the Price indicator with an Offset instead (Close vs Close at Offset N).'
  - subject: Enforcement points
    clauses:
    - fact: '`BacktestEngine.Run` (indicator batch preparation) throws `InvalidOperationException` for a refused request before anything is calculated, for both the same-frame and the foreign-frame path.'
    - fact: '`BacktestConfigurationManager.ValidateDeserializedConfiguration` returns `Error` for a refused `SelectedIndicators` entry or condition side; a Right side is checked only when `TargetMode` is `Indicator`.'
    - fact: The backtest indicator selection UI hides refused indicators from the catalog and refused series from the output picker (the shared Screener catalog is unchanged).
    - fact: 'sa_render_chart_image (MCP) applies the same list as a refusal, not as a backtest check: an indicator whose catalogue entry lists a non-causal series (IndicatorCatalogEntry.NonCausalSeries, derived from BacktestIndicatorEligibility.Check), or whose sourceIndicatorId / dynamicPeriodIndicatorId input does (IndicatorChainPlan.NonCausalCauseOf, the chain rule of sa_calculate_indicators), is INVALID_ARGUMENT with the param of the key that carries the cause. The tool keeps no list of its own (SA_AI_INTEGRATION.md, sa_ai_integration_0010 render_chart_image, look_ahead).'
  - subject: Condition Offset rule
    clauses:
    - fact: '`BacktestConditionOffsetRule` is the single definition of the Offset bounds: Offset is a lag in bars before the current bar. Lower bound `MinOffset = 0` (a causality invariant, a code constant; `IsValid`, `Describe`). Upper bound: the configured `Backtest:MaxConditionOffset` (appsettings.json section `Backtest`, `BacktestSettings`, exposed as `IStockAnalyzerSettings.BacktestMaxConditionOffset`; `IsWithinLimit`, `DescribeAboveLimit`).'
    - fact: '`ConditionBasedBacktestStrategy` construction throws `ArgumentOutOfRangeException` for a negative Left Offset (and Right Offset in Indicator mode); it does not enforce the upper bound (an Offset beyond the data length only yields null values).'
    - fact: 'Saved configurations load as `Error` for a negative Offset and for an Offset above the configured limit (nothing is silently clamped). The backtest indicator selection UI takes both bounds of its Offset input boxes from the same two definitions (through the ViewModel: `MinConditionOffset`, `MaxConditionOffset`).'
  - subject: Calculation failure
    value: An unsuccessful `IIndicatorResult` (`IsSuccessful == false`) makes the engine throw `InvalidOperationException` ("calculation failed") instead of being consumed as an empty series that silently evaluates every condition to false.
  - subject: Foreign-timeframe series length
    value: A series may hold more values than candles (Ichimoku's Senkou spans hold `count + Displacement`, the tail being the projection past the last candle). For a foreign-frame request the engine keeps only the first `foreignBars.Length` values before `TimeframeAlignment.Align` (which requires one value per foreign bar); the projected tail is unknowable to a backtest and is dropped.
```

### Higher-Timeframe Signal Timing

```yaml
id: api_specification_0221
kind: api
scope: 22. Backtest Simulation Engine (P1) / Higher-Timeframe Signal Timing
definition:
  items:
  - subject: Applicability
    clauses:
    - fact: 'A StrategyIndicatorRequest or condition side whose `Frame` is non-null and differs from `BacktestInput.Frame` (the run frame; for example W1 or MN1 requested on a D1 run) is computed on `AdditionalTimeframeBars[Frame]` and aligned onto the run bars (`ConditionSeriesEvaluator.PrepareIndicators`, called from `BacktestEngine.PrepareIndicators`).'
    - fact: 'By default (`BacktestOffsetUnit.BaseBar` / `HigherTimeframeClosureRule.StrictNextPeriodStart`, `ForeignPeriodOffset == 0`), alignment calls `TimeframeAlignment.Align` (Rule 1 below). When a condition side opts into `BacktestOffsetUnit.SideFrameBar` (or a request specifies `ForeignPeriodOffset != 0` or `HigherTimeframeClosureRule.CalendarPeriodEnd`), alignment calls `TimeframeAlignment.AlignWithPeriodOffset(baseBars, higherTimeframeBars, higherTimeframeValues, baseFrame, higherFrame, periodOffset, closureRule)`.'
    - fact: 'A null or equal `Frame` is never aligned (same-frame path); for `SideFrameBar`, `Frame == primaryFrame` with `Offset == 0` continues as same-frame, whereas `Offset > 0` throws `InvalidOperationException` naming `request.Key` (fail-fast, never silently ignored).'
  - subject: Higher-timeframe bar stamp
    clauses:
    - fact: 'The W1 and MN1 bars of a backtest are read by `ParquetDataService` from the Weekly and Monthly Parquet files, whose bars are dated by the start of the period (the start of the window), not by the first trading day. `TimeFrameAggregator.AggregateToPeriodStart` output carries the same label (the first and last trading day are metadata of `AggregatedPeriodBar`); only the legacy `TimeFrameAggregator.Aggregate` dates a bar by the first trading day.'
    - fact: 'Rule 1 needs only that the stamp of a period is not later than any trading day of that period and is later than every trading day of the previous period; both stamps satisfy it. A row with `Timestamp <= T` can therefore be a period that is still forming at `T`.'
  - subject: Rule 1 - closure rules (`HigherTimeframeClosureRule`) and period offset
    clauses:
    - fact: '`StrictNextPeriodStart = 0` (legacy `TimeframeAlignment.Align` and `BacktestOffsetUnit.BaseBar`): for run bar `T`, `P` is the index of the last higher-timeframe bar with `Timestamp <= T` (the period containing `T`). The closed period index is `c = P - 1` (`-1` if `P < 0`). The value of the period containing `T` is never visible until the next period starts, and `Side.Offset` shifts backward in BASE-bar space (`barIndex - Offset`).'
    - fact: '`CalendarPeriodEnd = 1` (opt-in `TimeframeAlignment.AlignWithPeriodOffset` and `BacktestOffsetUnit.SideFrameBar`, matching Screener `TimeFrameAggregator.IsPartialPeriod`): `referenceDate = TimeFrameAggregator.PeriodEnd(B[i].Timestamp, baseFrame)` (D1/W1/MN1 supported as `baseFrame`; `higherFrame` must be W1 or MN1 and strictly coarser than `baseFrame`). If `!TimeFrameAggregator.IsPartialPeriod(H[P].Timestamp, higherFrame, referenceDate)` then `c = P` (so a higher period whose calendar end reaches `referenceDate` — e.g. a month-end trading day for MN1 — is visible immediately, even at `Offset == 0`), else `c = P - 1`. Target period index is `t = c - periodOffset` (non-negative `periodOffset` in higher-frame periods; `null` when `c < periodOffset`). Single `decimal?[baseBars.Length]` allocation via `ImmutableCollectionsMarshal.AsImmutableArray`.'
    - fact: 'The aligned value is null when `c < periodOffset` (no closed period yet) and when the indicator value at `t` is null (warm-up). No setting alters `TimeframeAlignment.Align` itself (shared by charts and `sa_calculate_indicators`).'
  - subject: Rule 2 - visibility and execution timing
    clauses:
    - fact: 'Under `StrictNextPeriodStart`, the value of a closed period first becomes visible on the first run bar of the following period. Under `CalendarPeriodEnd`, a period whose calendar end falls on or before the base bar''s period end becomes visible on that base bar (e.g. a month-end trading day for MN1). The strategy reads it at that bar''s Close (see api_specification_0163, step 7) and the submitted order has `EarliestFillBar = i+1`.'
    - fact: 'A Market order therefore fills at the Open of the second run bar of the following period (or the day after the month-end trading day under `CalendarPeriodEnd` for MN1).'
    - fact: 'Example, D1 run with a W1 side: week 1 ends on its last trading day (Friday); its ISO week ends Sunday, so under both rules the first trading day of week 2 sees the week 1 value at its Close and the order fills at the Open of the second trading day of week 2.'
    - fact: 'Example, D1 run with an MN1 side: under `StrictNextPeriodStart` (`BaseBar`), the first trading day of month M+1 sees month M; under `CalendarPeriodEnd` (`SideFrameBar`), a trading day falling on the last calendar day of month M sees month M immediately at its Close.'
  - subject: Rule 3 - fill price source
    clauses:
    - fact: 'Order fills, slippage, commission, margin and equity are computed only from the run frame bars (`BacktestInput.Bars`). Higher-timeframe bars are read only as indicator inputs, never by fill logic.'
    - fact: 'The fill price of a signal produced by a W1 or MN1 side is therefore the run frame price per the fill price table in api_specification_0163 (a Market order fills at the Open of bar `i+1`).'
  - subject: Evidence
    value: 'Tests: `TimeframeAlignmentTests`, `TimeframeAlignmentPeriodOffsetTests`, `BacktestEngineCrossTimeframeTests`, `BacktestOffsetUnitEngineTests`, and `ScreenerBacktestParityTests`.'
```

### Condition-Based Strategy

```yaml
id: api_specification_0192
kind: api
scope: 22. Backtest Simulation Engine (P1) / Condition-Based Strategy
definition:
  items:
  - subject: ConditionBasedBacktestStrategy
    value: '`StockAnalyzer.Core.Services.Backtest.Engine`; constructor `(IReadOnlyList<BacktestConditionEntry> entries, BacktestRiskManagementSettings? riskManagement = null)`.
      `Name` = "ConditionBased". Construction validates every condition Offset (Indicator Causality Guard record).'
  - subject: BacktestConditionEntry
    clauses:
    - fact: '`Left` / `Right` (`BacktestConditionSide`), `Operator` (`ComparisonOperator`, default `GreaterThan`), `TargetMode` (`RightHandTargetMode`, default `NumericValue`), `RightNumericValue` (`decimal`), `LogicalOperator` (default `And`), `Role` (default `Both`), `Position` (`TradeSide`, default `Long`).'
    - fact: 'Supported operators: `GreaterThan`, `GreaterThanOrEqual`, `LessThan`, `LessThanOrEqual`, `Equal`, `NotEqual`; construction rejects any other value.'
    - fact: 'Supported target modes: `NumericValue` (compare with `RightNumericValue`) and `Indicator` (compare with `Right`; a null `Right` is rejected); construction rejects any other mode. A stale Right in NumericValue mode is structurally preserved but is not requested, calculated, frame-loaded, offset-validated, or causality-checked.'
    - fact: '`Position` is the direction an entry contribution opens; an `ExitOnly` entry closes whichever side is held and ignores `Position`.'
  - subject: BacktestConditionSide
    value: '`IndicatorType`, `Parameters`, `OutputName` (default `Main`), `Offset` (bars before the evaluated bar, 0 = current bar), `Frame` (null = the run frame; non-null triggers cross-timeframe alignment), `PriceSource` (`PriceType?`, meaningful only for `IndicatorType.Price`, e.g. High/Low), `OffsetUnit` (`BacktestOffsetUnit { BaseBar = 0, SideFrameBar = 1 }`, default `BaseBar`; `SideFrameBar` selects higher-frame period-unit offset AND `CalendarPeriodEnd` closure, so even `Offset == 0` differs from `BaseBar` on period-end base bars and must never be optimized to `BaseBar`; `ValidateSide` requires `Frame != null` when `SideFrameBar` and defined enum values).
      Sides are deduplicated by content (type, parameters, `OutputName`, `Frame`, `PriceSource`, `ForeignPeriodOffset`, `ClosureRule`) into one `StrategyIndicatorRequest` (`ConditionSeriesEvaluator.RegisterSide`).'
  - subject: BacktestConditionEvaluator
    clauses:
    - fact: 'Pure per-bar evaluator; reads a side at `barIndex - shift` through `IndicatorSeriesSet.ValueAt` (`shift = side.OffsetUnit == BacktestOffsetUnit.SideFrameBar ? 0 : side.Offset` so `SideFrameBar` offsets are applied once in higher-frame space), never a later index.'
    - fact: A side whose value is null (warm-up / no aligned value) makes its entry false.
    - fact: 'Entries chain left to right as booleans: entry `k`''s `LogicalOperator` combines the running result with entry `k+1` (no operator precedence). An empty list is false.'
  - subject: ConditionSeriesEvaluator
    clauses:
    - fact: '`ConditionSeriesEvaluator` (`StockAnalyzer.Core.Services.Backtest.Engine`): Pure helper unifying indicator extraction (`BuildIndicatorRequests`), indicator preparation with causality eligibility checking and `Align`/`AlignWithPeriodOffset` dispatch (`PrepareIndicators`), multi-bar series truth evaluation (`EvaluateSeries`), and leaf comparison extraction (`EvaluateLeaves`, matching `BacktestConditionEvaluator.ReadSide` shift logic via `ReadSideValue`).'
    - fact: 'Consumed as SSoT by `ConditionBasedBacktestStrategy`, `BacktestEngine`, and `StockAnalyzer.McpServer.Tools.ExtractSignalEventsTool` to eliminate duplicated calculation logic.'
  - subject: BacktestConditionExecutionPaths
    value: '`Create(IReadOnlyList<BacktestConditionEntry>)` is the shared immutable partition used by the strategy and Results audit display. It preserves saved order within LongEntry (`Role != ExitOnly`, Long), ShortEntry (`Role != ExitOnly`, Short), Exit (`ExitOnly` or `Both`), ReverseLong (`Reversal`, Long), and ReverseShort (`Reversal`, Short). Logical connectors apply only between adjacent entries after each partition is filtered; no connector crosses paths.'
  - subject: BacktestConditionTree (AND/OR condition tree)
    clauses:
    - fact: '`BacktestConditionTree` (immutable) has six fixed roots in canonical order EntryLong, EntryShort, ExitLong, ExitShort, ReverseLong, ReverseShort (`CanonicalRoots`, `RootName`). A root is a `BacktestConditionGroup` (`Operator` And/Or, `Children`, optional display-only `Name`); a child is a group or a `BacktestConditionLeaf` wrapping one `BacktestConditionEntry` (its `Role`, `Position` and `LogicalOperator` stay at their defaults: the location defines them). `HasAnyLeaf` selects the strategy: a tree with a leaf runs `ConditionBasedBacktestStrategy.FromTree`, otherwise the run is a NoOp (or the legacy list path when no tree is supplied).'
    - fact: 'Evaluation: a leaf compares as in the flat rule (an unavailable value makes the comparison false, also for `NotEqual`); an And group is true when every child is true, an Or group when at least one is; a group without children is false and an empty root means an inactive path. Every child is evaluated (no short circuit). Flat: EntryLong, then EntryShort. Holding: risk breach, then the opposite-side Reverse root, then the Exit root of the held side. The Name affects neither evaluation, the run fingerprint (manifest v3 for tree strategies) nor the results.'
    - fact: 'Limits (`BacktestConditionTreeRule`): depth counts the root group as 1 (leaves add no depth); the node count is per root, root and leaves included; both come from `Backtest:MaxConditionTreeDepth` / `Backtest:MaxConditionTreeNodes`; the group name is trimmed (blank = no name) and limited by `Backtest:MaxConditionGroupNameLength` (a root has no name). The run, the save and the load of a version 2 file reject anything above a limit and an empty non-root group; nothing is truncated. A tree migrated from version 1 is exempt from the depth/node limits at load only.'
    - fact: 'Migration (`BacktestConditionTreeMigrator.Migrate`): the flat list is split by `BacktestConditionExecutionPaths` and folded left to right without precedence (a run of the same operator becomes one group); the Exit path is copied to both ExitLong and ExitShort.'
  - subject: BacktestConditionTreeViewModel (editor view-model, StockAnalyzer.Avalonia)
    clauses:
    - fact: 'Constructed with `maxDepth`, `maxNodes`, an optional `limitReason`, `maxNameLength` (null = `Backtest:MaxConditionGroupNameLength`), `groupEditor`, `staleEditReason` and `dragStartDistance` (null = `Backtest:ConditionDragStartDistance`, default 4 DIP, minimum `BacktestConditionTreeRule.MinBound`); it holds the six root `BacktestConditionGroupViewModel`s and never a flat list. `Build()` returns the immutable `BacktestConditionTree`, `Load(tree)` replaces the content atomically.'
    - fact: 'Edits validate before they mutate: `TryAddGroup`, `UpdateGroup` and `Delete` throw `ArgumentException` for a node that is not attached to this tree, `ArgumentOutOfRangeException` for an undefined `LogicalOperator`, `ArgumentException` for a name above `MaxNameLength`. `Revision` counts every change; a dialog result is applied only while `Revision` is unchanged and the group is attached, otherwise `EditRejected` is raised with the localized reason and the tree is unchanged.'
    - fact: '`EvaluateMove(leaf, target, placement)` returns `ConditionMoveResult{Moved, Unchanged, Rejected}` without changing anything; `MoveLeaf` performs it as one edit. Only a comparison moves, only inside its own fixed root; `ConditionDropPlacement{Before, After, Inside}` (Inside appends to a group). A non-root group emptied by a move or delete is removed upwards; the destination is opened and the moved comparison stays selected.'
    - fact: '`BacktestConditionGroupViewModel.Children` is a `ReadOnlyObservableCollection`; only the tree view-model writes it (internal `MutableChildren`).'
    - fact: '`IStockAnalyzerSettings.BacktestConditionDragStartDistance` is a default interface member (`new BacktestSettings().ConditionDragStartDistance`); `BacktestSettings.Validate` rejects a value below `MinBound`.'
  - subject: BacktestConditionRole
    clauses:
    - fact: '`EntryOnly` gates a new position; `ExitOnly` gates closing the held position; `Both` (default) is side-agnostic - it contributes to both the entry chain of its `Position` and the generic exit chain.'
    - fact: '`Reversal` never joins the generic exit chain. While flat or holding its own `Position` side it behaves like `EntryOnly`; while holding the OPPOSITE side it opens its own `Position` direction and closes the held side in the same bar.'
  - subject: Evaluation order per bar
    clauses:
    - fact: 'Flat: the Long entry chain (entries with `Role != ExitOnly` and `Position == Long`) is evaluated first, then the Short entry chain; a true chain returns `LongEntry` / `ShortEntry` as a Market order (GTC).'
    - fact: 'Holding, in this order: (1) risk-management breach, (2) reversal, (3) generic exit chain (`ExitOnly` + `Both`), returning `LongExit` / `ShortExit` matching the held side as a Market order; otherwise null.'
    - fact: 'Reversal while holding Long with a true Reversal-Short chain: `Evaluate` returns `ShortEntry`, `EvaluateExit` returns `LongExit` (mirrored for Short held with a Reversal-Long chain).'
  - subject: BacktestRiskManagementSettings
    clauses:
    - fact: '`StopLossPercent` / `TakeProfitPercent` (`decimal?` ratios, 0.05 = 5%); null = disabled, otherwise `0 <= ratio < 1`; `DynamicExits` (`DynamicExitConfiguration?`, default null); `IsEnabled` is true when at least one is set (`StopLossPercent.HasValue || TakeProfitPercent.HasValue || (DynamicExits != null && DynamicExits.IsEnabled)`). Evaluated only while holding a position and `StrategyContext.EntryPrice` is non-null.'
    - fact: 'Long: stop = `EntryPrice*(1-StopLossPercent)`, breached when `Bar.Low <= stop`, returned as an `OrderType.Stop` exit; take-profit = `EntryPrice*(1+TakeProfitPercent)`, breached when `Bar.High >= limit`, returned as an `OrderType.Limit` exit. Short is the mirror image (`High >= stop`, `Low <= limit`).'
    - fact: 'A same-bar double breach always resolves as Stop-Loss (checked first). A breach takes priority over the reversal check and the generic exit chain.'
    - fact: 'Dynamic exits co-exist with fixed `StopLossPercent` / `TakeProfitPercent`. Loss exits (fixed Stop-Loss, ATR Stop, Trailing Stop) unconditionally take precedence over profit exits (fixed Take-Profit, ATR Target) on same-bar double breaches. If multiple loss stops trigger simultaneously, the tightest stop price (highest price for Long, lowest price for Short) defines the execution fill price. A gap through the stop at Open fills at Open per the existing SL gap rule.'
    - fact: 'Stale breach order (owner decision D-1 = A, 2026-11-04, `BacktestExecutionSemantics.Version` 4): a breach found at Close of bar `t` is submitted as a GTC Stop/Limit Exit order (earliest fill bar `t+1`) only when the Exit slot is free at that Close; `ConditionBasedBacktestStrategy` remembers it (bar, type, level, side). It implements `IBacktestOrderCancellationStrategy`: at Close of bar `t+1` it names the order for cancellation when it is still pending and bar `t+1` did NOT touch its level (touch rule = `FillPathScanner.TryFindTouchPosition`, inclusive: a sell Stop is touched downward, a sell Limit upward, a buy Stop upward, a buy Limit downward; a Long position exits by a sell order, a Short by a buy order). A bar that touched the level but did not fill the order (volume participation, `PriceLimitFillMode.RejectIfAtLimitPrice`) does not cancel it. Before version 4 the unfilled order stayed pending and the single Exit slot dropped every later exit signal (stop, take-profit, time stop, reversal, exit chain).'
    - fact: 'Timing consequence of the cancellation rule above: the cancellation named at Close `t+1` is applied at Step 1 of bar `t+2`, and the slot stays occupied during Close `t+1`, so a breach still present at Close `t+1` is not submitted until Close `t+2` (fills from bar `t+3`): a ONE-BAR DELAY compared with an order that would have rested from `t+1`. If bar `t+2` does not reach the level there is no exit in either model. The trailing-stop ratchet runs on the breach bar as well when the order is later cancelled. A run without any bounce has identical orders, fills and trades; every run fingerprint changed because the version is part of the hash (golden fingerprints re-pinned).'
    - fact: 'Diagnostic count of the cancellation rule (2026-12-03): each stale cancellation adds one engine warning `WarningCode.StaleBreachOrderCancelled` (value 7, append-only) at the bar whose Close names it (breach bar `t+1`), text `Stale {Stop|Limit} breach order at level {level} was not reached by bar {barIndex} ({yyyy-MM-dd}); it is cancelled at the close of this bar and the breach is evaluated again from the next bar.`. It changes no order, fill, trade, `ReproducibilityHash` or run fingerprint (warnings are not hashed) and no `BacktestExecutionSemantics.Version`. The MCP result counts it in `engineWarnings.byCode`; its `items` list the other warnings first and let these items fill the remaining `MaxReturnedWarnings` slots; the Backtest window banner does not list it.'
    - fact: 'Zero-regression fingerprint preservation: when `DynamicExits` is null, `BacktestRunFingerprintBuilder` writes nothing additional, guaranteeing exact byte-for-byte identity of `runFingerprint` and `reproducibilityHash` for pre-existing runs.'
  - subject: DynamicExitConfiguration (D-12a through D-12d)
    clauses:
    - fact: '`MaxHoldingBars` (`int?`, >= 1): Time stop (D-12d). Entry fill bar is `e`, held bar count at closed bar `t` (`t >= e`) is `t - e` (entry bar itself is 0). When `t - e >= MaxHoldingBars`, exit signal is emitted at bar `t` Close, executed at bar `t+1` Open via `OrderType.Market` (`exitReason` = "Time Stop"). Counting sentence: the value counts bars after the entry bar, so `MaxHoldingBars` = 1 holds the position through two bar closes (bar `e` and bar `e+1`) and exits at the Open of bar `e+2`; pinned by `TimeStop_FillsAtOpen_AfterMaxHoldingBars`.'
    - fact: '`AtrStop` (`AtrExitParameters?` with `Period` >= 1, `Multiple` > 0): ATR-based stop (D-12c). Stop price = Long `EntryPrice - Multiple * ATR_signal`, Short `EntryPrice + Multiple * ATR_signal`. `ATR_signal` is ATR(period) at signal bar `i` Close, fixed throughout trade lifetime without intra-trade recalculation. Breached when `Bar.Low <= stopPrice` (Long) or `Bar.High >= stopPrice` (Short). Order reason = "ATR Stop".'
    - fact: '`AtrTarget` (`AtrExitParameters?` with `Period` >= 1, `Multiple` > 0): ATR-based target (D-12c). Target price = Long `EntryPrice + Multiple * ATR_signal`, Short `EntryPrice - Multiple * ATR_signal`. Breached when `Bar.High >= targetPrice` (Long) or `Bar.Low <= targetPrice` (Short). Order reason = "ATR Target".'
    - fact: '`TrailingStop` (`TrailingExitParameters?` with `Mode` "AtrMultiple" | "Ratio"): Ratcheting trailing stop (D-12b). Long level `L_t = max(L_{t-1}, H_t - offset)` updated at bar `t` Close (`H_t` = highest high since entry; `offset = Multiple * ATR_signal` in AtrMultiple mode or `Ratio * H_t` in Ratio mode, 0 < Ratio < 1, so a Long stop in Ratio mode is `H_t * (1 - Ratio)` and a Short stop `S_t * (1 + Ratio)` with `S_t` the lowest low; initial `L_entry = EntryPrice - offset`). Effective strictly starting bar `t+1` (no intra-bar update on bar `t`). Level ratchets tighter only. Short is symmetric with lowest low `min(S_{t-1}, L_t + offset)`. Order reason = "Trailing Stop".'
    - fact: 'ATR calculation fallback: if `ATR_signal` cannot be calculated (insufficient warm-up or non-positive value), dynamic ATR stops are omitted for that trade and counted under warning `DYNAMIC_EXIT_ATR_UNAVAILABLE` (`WarningCode.DynamicExitAtrUnavailable` = 4; trade entry is not aborted).'
    - fact: 'Non-positive level warning (2026-11-04): when `ATR_signal` is positive but the raw ATR level is not above zero (Long `AtrStop`: `EntryPrice - Multiple * ATR_signal` <= 0; Short `AtrTarget`: `EntryPrice - Multiple * ATR_signal` <= 0), the threshold is dropped for that trade (as before) and `WarningCode.DynamicExitLevelNonPositive` (value 5, append-only) is recorded once per entry bar. The single formula `AtrLevel` serves the thresholds and the warning. Warnings are not part of the run fingerprint. The other two ATR levels (a Long target and a Short stop) lie above the entry and are always positive.'
    - fact: 'Allocation (2026-11-04): the distinct ATR periods and their indicator keys are built once in the strategy constructor (`DistinctAtrPeriods`, also the source of the indicator requests), so a held bar allocates no set and no key string; measured on 5000 bars with ATR stop, target and trailing stop: 9,454,288 bytes before, 6,765,032 after, identical trades.'
    - fact: 'Output enrichment: trade `exitReason` vocabulary expanded to include "Time Stop", "ATR Stop", "ATR Target", and "Trailing Stop"; `stopLevelAtExit` (`decimal?`) added to trades exited via a stop threshold; `BacktestTrade.ExitLevel` (`decimal?`, `[JsonIgnore]`, diagnostic only, not part of the run fingerprint or `ReproducibilityHash`) holds the trigger level of the Stop (its stop price) or Limit (its limit price) order that closed the trade and is null for a Market exit, a reversal exit and a forced liquidation; the six reason texts are defined once in `BacktestExitReasons` (Core, `StopLoss`, `TakeProfit`, `AtrStop`, `AtrTarget`, `TrailingStop`, `TimeStop`); bound settings reflected in `effectiveSettings.riskManagement.dynamicExits`.'
```

### Backtest Configuration Persistence

```yaml
id: api_specification_0193
kind: api
scope: 22. Backtest Simulation Engine (P1) / Backtest Configuration Persistence
definition:
  items:
  - subject: IBacktestConfigurationManager
    value: '`Task<BacktestConfigurationLoadResult> LoadAsync()`, `Task SaveAsync(BacktestConfigurationDto configuration)`; implementation `BacktestConfigurationManager`
      (`StockAnalyzer.Core.Services.Backtest.Configuration`), constructed with `IStockAnalyzerSettings` and an optional file path
      (the Offset upper bound is read from settings; omitting the path uses the production location).'
  - subject: Storage
    clauses:
    - fact: 'File `PathDiscovery.ResolveConfigPath("backtest_configuration.json")`; every read and write is serialized by one `SemaphoreSlim`; writes go through `AtomicJsonFile` (temp file, then replace).'
    - fact: 'JSON options: indented, `IncludeFields`, case-insensitive property names, named floating-point literals allowed, polymorphic parameter resolver (`WorkspacePolymorphicResolver`) for `CoreIndicatorParameterBase`.'
    - fact: '`SaveAsync` creates `BacktestConfigurationSnapshot` before validation or the asynchronous file-I/O boundary. It owns every mutable nested collection, parameter object, condition side, and risk DTO, so a caller edit racing the save cannot alter the persisted configuration.'
  - subject: BacktestConfigurationLoadResult
    value: '`Status` (`BacktestConfigurationLoadStatus{Loaded, NoFileDefaultsApplied, Error}`), `Configuration` (`BacktestConfigurationDto?`), `ErrorMessage` (`string?`). No file = `NoFileDefaultsApplied` (caller applies its defaults).
      `Error` (corrupt file, JSON null, unknown `SchemaVersion`, undefined enum value, refused indicator, or an Offset below `MinOffset` or above the configured `Backtest:MaxConditionOffset`) means: the caller shows the error and leaves the UI and the original file untouched; the manager never overwrites it.'
  - subject: Version 1 backup
    value: 'The first version 2 save over a stored version 1 file copies it once to `<file>.v1.bak` (an existing backup is never overwritten). When the stored file''s version cannot be determined (unreadable, unparsable, empty) or the copy fails, `SaveAsync` throws `IOException` and leaves the file untouched. The copy is written to `<file>.v1.bak.tmp` and moved into place without overwrite (a stale temporary file is overwritten, and the temporary file is removed on failure), so a torn backup never exists under the final name.'
  - subject: BacktestConfigurationDto
    clauses:
    - fact: '`CurrentSchemaVersion = 1` (flat `ConditionEntries`) and `ConditionTreeSchemaVersion = 2` (`ConditionTree`, an AND/OR tree of `BacktestConditionNodeDto`: `Kind`, `Operator`, `Children`, `Comparison`, `Name`; `ConditionEntries` is empty). Load accepts 1 and 2 (version 1 is migrated to a tree in memory, never rewritten by a load); any other value is an `Error`. The Backtest window saves version 2.'
    - fact: 'Group A `Symbol`, `Frame`, `EvaluationStartUtc`, `EvaluationEndUtc`; Group B `InitialCapital`, `CommissionFlat`, `CommissionPerUnit`, `SlippageRatio`, `SizingModel`, `SizingParameter`; Group C `InitialMarginRatio`, `MaintenanceMarginRatio`, `LiquidationPenaltyRatio`; Group D `BootstrapSeed` (default 42), `BootstrapIterations` (default 2000).'
    - fact: 'Tab 2 `SelectedIndicators` (`BacktestSelectedIndicatorDto`: `Key`, `Type`, `Frame`, `Parameters`), `ConditionEntries` (`BacktestConditionEntryDto`, same fields as `BacktestConditionEntry` with `BacktestConditionSideDto` sides carrying optional `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]` `OffsetUnit`), `RiskManagement` (`BacktestRiskManagementSettingsDto?`: `StopLossPercent`, `TakeProfitPercent`). Legacy JSON without `OffsetUnit` deserializes to `BaseBar`; `BacktestConfigurationSnapshot` and `BacktestConditionTreeDtoMapper` preserve `OffsetUnit`.'
  - subject: Post-deserialization validation (ValidateDeserializedConfiguration)
    clauses:
    - fact: 'Version 2 additionally requires `ConditionTree`, rejects a leaf with a `Name`, a named root, a name above `Backtest:MaxConditionGroupNameLength`, and a tree above `Backtest:MaxConditionTreeDepth` / `Backtest:MaxConditionTreeNodes` (`BacktestConditionTreeDtoMapper.ResolveTree`); the run applies the same limits (`BacktestConditionValidator.SnapshotTree`), including the cross-validation invariant that depth must not exceed nodes.'
    - fact: 'Rejects null, an unknown `SchemaVersion`, undefined enums, non-UTC or reversed evaluation bounds, null collections/elements/Left, invalid configuration/risk/bootstrap domains, unsupported comparison operators/target modes, or an Indicator target with no Right. `SaveAsync` applies the same validation before any file I/O.'
    - fact: 'Each selected indicator and active condition side validates type/frame/price source, `Offset` (including the configured upper bound), and `BacktestIndicatorEligibility`.'
    - fact: 'The Left side is always evaluated; the Right side is evaluated only when `TargetMode` is `Indicator` (an unused Right side is checked only structurally).'
```

### Domain Models

```yaml
id: api_specification_0161
kind: api
scope: 22. Backtest Simulation Engine (P1) / Domain Models
definition:
  items:
  - subject: BacktestConfiguration
    value: 'Sealed class, `init`-only properties. Core parameters: `InitialCapital` (>0), `CommissionFlat`/`CommissionPerUnit` (>=0), `SlippageRatio` (`[0,1)`), `TradingDaysPerYear` (`[1,365]`, default 252), `SizingModel` (`PositionSizingModel`), `SizingParameter`, `InitialMarginRatio` (`(0,1]`, default 0.30), `MaintenanceMarginRatio` (`>0`, default 0.20), `LiquidationPenaltyRatio` (`[0,1)`, default 0.005). Advanced execution & constraint modes: `ExecutionModel` (`ExecutionModel`, default Legacy), `ShortBorrowAnnualRate` (`[0,1]`, default 0), `VolumeConstraintMode` (`VolumeConstraintMode`, default RejectIfExceeds), `CorporateActionHandlingMode` (`CorporateActionHandlingMode`, default WarnOnly), `BorrowFeeBasisMode` (`BorrowFeeBasisMode`, default EntryPriceFixed), `PricePathConflictMode` (`PricePathConflictMode`, default Conservative), `MarginLiquidationDeficitMode` (`MarginLiquidationDeficitMode`, default CapAtZero), `PriceLimitFillMode` (`PriceLimitFillMode`, default AlwaysFill), `MaxVolumeParticipationRatio` (`(0,1]`, nullable decimal, default null), `IntrabarPathMode` (`IntrabarPathMode`, default DeterministicCandleShape). Cross-property bounds (`MaintenanceMarginRatio < InitialMarginRatio`, sizing-parameter-vs-model consistency, defined enum validation for all 8 mode enums) are checked by `Validate()`, called once by `BacktestEngine.Run`. `BacktestDefaults` owns the shared initial and maintenance margin defaults. `BacktestConfigurationBounds` owns the representable decimal endpoints for ratio fields; domain validation and the configuration ViewModel use that same owner, and XAML binds the ViewModel endpoints rather than duplicating numeric bounds.'
  - subject: BacktestInput
    value: 'Sealed class, constructor-validated (order enforced, not property-initializer order): `Bars` (`ImmutableArray<CandleData>`),
      `Symbol` (NFC-normalized), `Frame` (`TimeFrame`), `DataVersion` (must equal `BacktestInput.CurrentDataVersion` =
      1), `EvaluationStartUtc`/`EvaluationEndUtc` (Kind=Utc), `HistoryStartIndex` (`[0,Count]`), `TradingStartIndex` (`[HistoryStartIndex,Count]`).
      Rejects null/blank symbol, undefined `TimeFrame`, non-Utc/non-chronological/duplicate bar timestamps, `CandleData.IsValid()`
      failures, and any bar with Open/High/Low/Close `<= 0` (`CandleData.IsValid()` alone does not check positivity).
      `AdditionalTimeframeBars` is null or an owned `ImmutableDictionary<TimeFrame, ImmutableArray<CandleData>>`; every key
      and series receives the same UTC/strict-order/valid-positive-bar validation. Empty series are allowed, while default
      ImmutableArray values are rejected; null versus an empty map remains distinguishable.'
  - subject: BacktestResult
    value: 'Sealed class - `Orders`/`Fills`/`Trades`/`EquityPoints`/`Signals` (`ImmutableArray<T>`), `Configuration`, `Status`
      (`RunStatus`), `StrategyName`, `ReproducibilityHash` (a defensive copy is made on construction and returned on every read; legacy SHA-256, byte-for-byte unchanged and NOT a complete identity: it covers Symbol, Frame, DataVersion, bar
      COUNT, strategy name, the configuration, a subset of the Order/Fill/Trade/EquityPoint fields and each Signal''s Type/BarIndex - never the bar prices,
      timestamps, TimeInForce, terminal reasons, fill times or MarketValue; identical input+config+strategy always hashes identically; the complete versioned
      identity is `BacktestRunFingerprint`, see Run fingerprint), `IsInsufficientData` (true only for `CreateEmpty`''s zero-bar path). `RunStatus.Failed` is
      only produced by `RunWithDiagnostics` (see Run diagnostics); its first caller is the opt-in `EvaluateCapturingArithmeticFailures` of the evaluation service
      (used by the MCP portfolio tool).'
  - subject: BacktestOrder
    value: 'Readonly record struct: `OrderId`, `Side` (`OrderSide`), `Type` (`OrderType`), `Quantity`, `LimitPrice`/`StopPrice`
      (`decimal?`), `Status` (`OrderStatus`), `TimeInForce`, `SubmittedBar`, `EarliestFillBar` (always `SubmittedBar+1`),
      `StopActivated`, `ExpiredReason?`, `RejectedReason?`.'
  - subject: BacktestFill / BacktestTrade / BacktestSignal / EquityPoint
    value: 'Readonly record structs. `BacktestTrade` carries `IsForcedLiquidation` (margin-account amendment). `EquityPoint`
      carries `HeldMargin` alongside `Equity`/`Cash`/`MarketValue` so `Equity = Cash + HeldMargin + UnrealizedPnL` is reconcilable
      from output alone.'
  - subject: Enums
    value: '`OrderSide{Buy,Sell}`, `OrderType{Market,MarketOnClose,Limit,Stop,StopLimit}`, `OrderStatus{Submitted,Filled,Cancelled,Expired,Rejected}`,
      `TradeSide{Long,Short}` (both executable), `SignalType{None,LongEntry,LongExit,ShortEntry,ShortExit}`, `PositionSizingModel{FixedQuantity,PercentOfEquity}`,
      `ExecutionModel{Legacy=0,StrictEvidence=1,YFinanceApproximate=2}`, `RunStatus{Completed=0,Cancelled=1,Failed=2,Insolvent=3}`,
      `ExpiredReason{EndOfData,Insolvency,GTDExpired}`, `RejectedReason{InsufficientFunds,PositionConflict,InvalidQuantity,QuantityCapExceeded,InsufficientVolume}`,
      `VolumeConstraintMode{RejectIfExceeds=0,ClampAndCancelRemainder=1,ClampAndCarryOverRemainder=2}`,
      `CorporateActionHandlingMode{WarnOnly=0,AbortOnDetection=1,AutoAdjustHistorical=2}`,
      `BorrowFeeBasisMode{EntryPriceFixed=0,MarkToMarketDaily=1}`,
      `PricePathConflictMode{Conservative=0,CanonicalOHLC=1}`,
      `MarginLiquidationDeficitMode{CapAtZero=0,AllowNegativeEquity=1}`,
      `PriceLimitFillMode{AlwaysFill=0,RejectIfAtLimitPrice=1}`,
      `IntrabarPathMode{CanonicalOHLC=0,DeterministicCandleShape=1}`.'
  - subject: TimeInForce
    value: '`readonly record struct(bool IsGoodTilCancelled, int ExpiryBar)`. GTC = `(true, -1)`. GTD order expires strictly
      when `i > ExpiryBar` (the expiry bar itself may still fill).'
  - subject: IDs
    value: 'OrderId/FillId/TradeId are sequential `long`, 1..N within one run (never `Guid`).'
```

### Margin Account Model (Long/Short Symmetric)

```yaml
id: api_specification_0162
kind: api
scope: 22. Backtest Simulation Engine (P1) / Margin Account Model (Long/Short Symmetric)
definition:
  items:
  - subject: Account state
    value: '`Cash` (unencumbered), `HeldMargin` (locked for the single open position, one position at a time), `q` (signed
      quantity: Long>0/Short<0/Flat=0), `EntryPrice`.'
  - subject: Entry
    formula: 'notional = Q*P; InitialMarginRequired = notional*InitialMarginRatio; funds check InitialMarginRequired+Fee<=Cash
      else Rejected(InsufficientFunds); on fill: Cash''=Cash-InitialMarginRequired-Fee, HeldMargin''=InitialMarginRequired.
      Short sale proceeds are NOT added to Cash - only the margin requirement moves.'
  - subject: Exit (full close only, never funds-rejected)
    formula: 'RealizedPnL = q*(P-EntryPrice); Cash''=Cash+HeldMargin+RealizedPnL-ExitFee.'
  - subject: Mark-to-market & Short borrow fee
    formula: 'UnrealizedPnL = q*(Close-EntryPrice); Equity = Cash+HeldMargin+UnrealizedPnL. Setting InitialMarginRatio=1
      degenerates to the original full-cash-outlay model (no leverage). Short borrow fee: when holding a short position (q < 0, entry bar < i) and ShortBorrowAnnualRate > 0, daily borrow fee F_t = |q| * P_basis * ShortBorrowAnnualRate * (deltaDays / 365) is deducted from Cash and accumulated into TotalBorrowFeeAccum at Step 5. P_basis depends on BorrowFeeBasisMode: EntryPrice for EntryPriceFixed (default), or bar Close for MarkToMarketDaily.'
  - subject: Trade ClosedNet and short borrow fee accounting (current behavior, owner decision D2 = keep, 2026-10-16)
    clauses:
    - fact: '`BacktestTrade.ClosedNet = RealizedPnL - entry commission - exit commission` (`BacktestEngine.ClosePosition`: `realizedPnL - s.EntryFeeAccum - commission`). Short borrow fees reduce Cash and Equity only; they are accumulated in `TotalBorrowFeeAccum`, which no result, report or export exposes.'
    - fact: 'Consequence while `ShortBorrowAnnualRate > 0`: the sum of `ClosedNet` over short trades exceeds the Equity-based `TotalPnL` (E[m]-E[0]) by the total borrow fee. At the default `ShortBorrowAnnualRate = 0` the two agree.'
    - fact: 'The borrow fee is charged at Step 5 of a bar only when q < 0 after that bar''s fills. The interval ending on the bar at which a short is closed (Step 2 or Step 4) is therefore not charged, and a short opened and closed on consecutive bars pays no fee.'
    - fact: 'Changing either rule is an owner decision (the trade statistics, the RL parity check `RlContinuousParity` ClosedNet = gross - entry commission - exit commission, and `BacktestExecutionSemantics.Version` depend on it); it is not changed by this entry.'
  - subject: Forced liquidation threshold P_liq
    formula: 'Long: P_liq = (Q*EntryPrice-Cash-HeldMargin) / (Q*(1-MaintenanceMarginRatio)), breach when Low<=P_liq. Short:
      P_liq = (Cash+HeldMargin+Q*EntryPrice) / (Q*(1+MaintenanceMarginRatio)), breach when High>=P_liq. Derived by solving
      Equity(P)=MaintenanceRequirement(P)=|q|*P*MaintenanceMarginRatio.'
  - subject: Forced liquidation fill
    formula: 'Long forced SELL: FillPrice=P_liq*(1-LiquidationPenaltyRatio). Short forced BUY: FillPrice=P_liq*(1+LiquidationPenaltyRatio).
      Gap rule (owner decision 2026-09-20, BacktestExecutionSemantics.Version 2): P_liq in the formula is replaced by the Open (or, for a new position,
      the market price at its fill point) when the threshold is ALREADY at/through that price where the position becomes live - a gap is executed at the price
      the market actually opened at, never at the better threshold. Normal commission applies on top. Position always closes FULLY - "partial" in the continuation rule below refers to
      the account retaining part of its capital, never a partial-quantity close.'
  - subject: Run continuation after a forced liquidation
    clauses:
    - fact: Recompute Equity immediately after the forced closure.
    - fact: 'Equity > 0: partial capital loss, `BacktestTrade.IsForcedLiquidation=true`, run continues; any pending order superseded by the force-close -> `Cancelled`.'
    - fact: 'Equity <= 0: `RunStatus.Insolvent`, run stops at this bar; any other open order -> `Expired(Insolvency)`. Deficit accounting (`MarginLiquidationDeficitMode`): `CapAtZero` (default) clamps Cash and final Equity to 0m at insolvency; `AllowNegativeEquity` preserves negative Cash and Equity without clamping to record the true debt/deficit balance.'
  - subject: Precedence vs. a pending exit order (same bar, same open position)
    value: Whichever of the pending order's ACTUAL FILL position or the margin-liquidation threshold is reached FIRST along
      the fixed Open->High->Low->Close path wins (`ExitPrecedenceResolver.Resolve`); an exact tie (both already true at
      Open) resolves to margin liquidation. For Market/Limit/Stop the fill position is the touch position. For a StopLimit
      that is not yet activated it is the first Limit point at or after the Stop trigger (`OrderFillEvaluator.TryFindFillPosition`);
      a Stop trigger alone never protects the position, and a Limit point before the trigger is never eligible. A trigger that
      is followed by a Limit fill AFTER the liquidation point is therefore superseded (order Cancelled, position force-closed).
      If the pending order has no actual fill this bar (e.g. a StopLimit that only activates), a same-bar margin breach still
      fires as a fallback; without a breach `StopActivated` is persisted. Owner decision 2026-09-20, replaces the earlier
      trigger-position rule (see owner decision G1).
  - subject: Intrabar SL/TP conflict resolution (PricePathConflictMode)
    clauses:
    - fact: 'When an open position''s bar satisfies both StopLoss (Low <= stopPrice for Long, High >= stopPrice for Short) and TakeProfit (High >= limitPrice for Long, Low <= limitPrice for Short), `ExitPrecedenceResolver.ResolveIntrabarSlTp` resolves which exit executes first.'
    - fact: '`Conservative` (default): Always prioritizes StopLoss (worst-case assumption).'
    - fact: '`CanonicalOHLC`: Evaluates arrival order by candle direction. Long: Bullish (Close > Open) visits Low first -> StopLoss wins; Bearish (Close < Open) visits High first -> TakeProfit wins; Open <= stopPrice -> StopLoss; Open >= limitPrice -> TakeProfit; Doji (Close == Open) falls back to Conservative StopLoss. Short: Bullish visits Low first -> TakeProfit wins; Bearish visits High first -> StopLoss wins; Open >= stopPrice -> StopLoss; Open <= limitPrice -> TakeProfit; Doji falls back to StopLoss.'
  - subject: New-position lifetime and reversal chronology (owner decision 2026-09-20, G2 = A)
    clauses:
    - fact: 'A position is live from its ACTUAL entry fill point through Close. After an Entry fills, the new position''s own maintenance-margin
        threshold (post-entry Cash/HeldMargin/EntryPrice, same P_liq formulas) is scanned on the residual path from that fill point only, never on
        extrema that precede the fill; a breach force-closes it the same bar at the usual threshold-based forced fill (HoldingBars 0, run-continuation
        and terminal-status rules unchanged).'
    - fact: 'A MarketOnClose Entry opens at Close and has no earlier path exposure; only its Close state is assessed (owner decision G2-1). The daily-OHLC
        model observes no executable price after Close, so when that Close is at/through the new position''s P_liq the position is NOT liquidated on that
        bar: it becomes LiquidationPending and is force-closed at the NEXT bar''s Open. RawFillPrice is that Open (a gap is never replaced by the threshold
        or any better price), with the usual forced-liquidation cost (Long Open*(1-LiquidationPenaltyRatio), Short Open*(1+LiquidationPenaltyRatio)) and
        commission; it is evaluated before every other Step 2 event and supersedes both pending slots under the G6 terminal-status rules. On the final bar
        there is no next Open, so the position simply stays open (marked at Close).'
    - fact: 'Time never reverses (owner decision G2-2): a reversal Entry is never evaluated on extrema that may precede the Exit. When the Exit fills at
        the Open the whole bar is after it and the Entry is scanned as if the account had been Flat. When the Exit fills later in the bar, the Entry is a
        marketable-limit approximation with the Exit''s raw fill price as ReferencePrice: only a Limit already marketable there (Sell Limit <= Ref, Buy Limit
        >= Ref) fills the same bar, at Ref through the usual slippage/commission model and the limit clamp (Sell fill >= limit, Buy fill <= limit);
        a non-marketable Limit, Stop, StopLimit and Market Entry stay pending for a later bar (a StopLimit is not activated by the earlier path).'
    - fact: 'Per-bar maxima with this rule: 3 fills (Exit, Entry, liquidation of the new position) and 2 trades.'
  - subject: Order cancellation (optional strategy capability; owner decision 2026-09-20, G4 = A)
    clauses:
    - fact: 'A strategy MAY implement `IBacktestOrderCancellationStrategy`; one that does not runs exactly as before (IBacktestStrategy, Evaluate/EvaluateExit
        signatures and their invocation counts are unchanged). At Close of bar i, in Step 7 under the same conditions as Evaluate and BEFORE the signal
        submissions, the engine calls it once and QUEUES the intent (at most two order ids; ids are not new Orders). Only orders pending in a slot at that
        Close can be named: an unknown, duplicate, already-terminal or not-yet-submitted id changes nothing.'
    - fact: 'The queue is applied at Step 1 of bar i+1, before the GTD expiry check and any fill: a named pending order becomes Cancelled and never fills
        (cancellation before expiry wins, so Cancelled not Expired(GTDExpired)). The slot is NOT freed during Close i''s own submissions, so a same-type
        request at Close i still no-ops; the replacement is submitted at Close i+1 and fills from bar i+2. There is no immediate replacement, queue, OCO or
        bracket facility. A cancellation queued at the final Close is never applied (EndOfData cleanup still expires the order). The Run CancellationToken is
        an unrelated contract.'
    - fact: 'First production user (2026-11-04, D-1 = A): `ConditionBasedBacktestStrategy` implements the capability to withdraw an unfilled stop-loss / take-profit breach order (see BacktestRiskManagementSettings, "Stale breach order"). `CheckRunBoundary` clears the remembered order, so a reused strategy instance starts a run clean.'
  - subject: Trade excursions MAE / MFE (owner decisions D-2 = A and D-3 = A, 2026-11-04; single definition `TradeExcursionBounds.ExtendByExitBar`, Core)
    clauses:
    - fact: 'Definition: `MfePrice` / `MaePrice` are the maximum favourable / adverse distance from `EntryPrice` (the actual, slippage-applied fill price) over the bars held, in price units, never negative; commissions are not included. The entry bar counts the fill price and the whole bar for a Market entry (every Legacy entry is a Market order at the next Open). `MfePrice` / `MaePrice` and the percent forms are not part of the run fingerprint.'
    - fact: 'Exit bar, rule "certain post-exit prices are not counted", boundary = the ACTUAL exit fill price (exit slippage or liquidation penalty applied): Market exit and any exit filled AT the bar Open (a gap through the level, or a liquidation pending from the previous bar) count the fill price only; Stop exit and forced liquidation (mid-bar) clip the adverse side at the fill price (Long: low side, Short: high side) and keep the bar extreme on the other side; Limit exit clips the favourable side at the fill price (Long: high side, Short: low side) and keeps the bar extreme on the other side; every other order type (MarketOnClose) counts the whole bar. Example: Long entry 100, stop 95, exit bar (98, 99, 80, 82) gives `MaePrice` 5, not 20. The order of the favourable extreme inside the bar is unknown (documented bar-resolution approximation).'
    - fact: '"At the Open" is decided from the RAW (pre-slippage) price: the fill point (`PathPoint.Position` at the Open) for orders and `rawFillPrice == bar.Open` for a liquidation; comparing the slipped fill with the Open would be wrong because slippage makes them differ.'
    - fact: 'Shared consumers: `BacktestEngine.ClosePosition` and the RL trade-ledger verification `RlContinuousParity.RequireTradeLedger` both call `TradeExcursionBounds`; a second copy of the rule is prohibited (the RL check failed when it kept its own copy).'
    - verification: '`TradeExcursionPostExitTests` (Stop, Limit, Short mirror, gap at Open, Market unchanged, slippage, mid-bar liquidation, liquidation at Open).'
  - subject: Run diagnostics (additive entry point; owner decision 2026-09-20, G3 = A)
    clauses:
    - fact: '`IBacktestDiagnosticEngine.RunWithDiagnostics` returns `BacktestDiagnosedRun(Result, Diagnostic?)` from the SAME simulation as `Run`, which keeps its
        signature and throws every original exception. An OverflowException raised by the engine''s own decimal arithmetic becomes `Result.Status = Failed` with a
        `BacktestRunDiagnostic` (Code ArithmeticOverflow; Phase Preparation with BarIndex null, or Bar with the exact bar; Operation when known). Argument errors,
        strategy exceptions (including a strategy''s own OverflowException), cancellation and unknown exceptions stay exceptions. This UI-free API is not an
        adoption by any UI.'
    - fact: 'Atomicity: each bar is staged against a snapshot of the account, ID counters, pending slots, queued cancellations and output lengths; a failing bar is
        rolled back completely and the result exposes only the committed prefix [0, i). Orders submitted on committed bars stay as history (no invented Failed order
        status). No retry and no strategy re-evaluation. A successful run has Diagnostic = null and a Result identical to `Run`.'
    - fact: 'Bar timestamp (owner decision D-8 = C, 2026-11-04): `BacktestRunDiagnostic` has the optional last parameter `DateTime? BarTimestamp = null`, the
        timestamp of the failing bar (`input.Bars[BarIndex]`), set by the engine for Phase Bar and null for Phase Preparation. It is for the reader of the
        diagnostic only and is NOT part of the run fingerprint encoding, so no fingerprint or golden changed.'
    - fact: 'First adopter (owner decision D-8 = C): `IBacktestEvaluationService.EvaluateCapturingArithmeticFailures(...)` is a default interface method that
        falls back to `Evaluate(...)`, so existing implementations and doubles are unchanged. `BacktestEvaluationService` implements both through one private core;
        with the capture on and an engine that implements `IBacktestDiagnosticEngine` it calls `RunWithDiagnostics`, seals the result with the diagnostic
        (`Seal(result, diagnostic)`) and puts it on the artifact (`BacktestEvaluationArtifact.RunDiagnostic`, null for every other run; not archived and not part of
        the audit schema). With the capture off, or an engine without the interface, the path is exactly the former `Run`. A cancellation is never captured.'
    - fact: 'The option is `BacktestRunSnapshot.CaptureArithmeticFailures` (bool, default false, last parameter), registered as INTERNAL in `McpBacktestSettingsExposure` (no MCP key). Only `sa_run_portfolio_backtest` sets it; `sa_run_backtest`, the sweeps and the GUI keep the exception, which the tools map to `BACKTEST_ARITHMETIC_OVERFLOW`. A Failed run that has a diagnostic gets `Report=null`, partial drawdown markers and a bootstrap status `NotComputedPartial` like any non-Completed run.'
    - fact: 'Batch index tag: `ReadOnlyStockAnalyzerGateway.RunBacktestBatchAsync` still rethrows the failure of the LOWEST failing index (deterministic, independent of the thread count); before rethrowing it sets `Exception.Data["BacktestBatchItemIndex"]` to that index (`BacktestBatchFailure.Tag` internal, `BacktestBatchFailure.ItemIndexOf(exception)` public), so a caller can name the failing item without a new exception type. A batch item that returns a Failed result with a diagnostic is a normal result, not a failure of the batch.'
    - fact: 'Consequence for the callers (owner decision D-10 = A, 2026-11-04): because a strategy''s own OverflowException stays an exception (G3 = A), `EvaluateCapturingArithmeticFailures` converts only the engine''s arithmetic. In `sa_run_portfolio_backtest` an OverflowException from the strategy of ONE symbol (the checked stop-loss / take-profit price, or `EnsurePositiveThreshold` when that price is at or below zero) therefore ends the whole call with BACKTEST_ARITHMETIC_OVERFLOW; the failing symbol is named only when the batch index tag reached the tool. Report metrics are isolated one by one (ArithmeticOverflow reason), so the report phase does not raise it.'
    - verification: '`BacktestArithmeticFailureTests` (timestamp of the failing bar, null for the preparation phase), `RunBacktestBatchTests` (capture gives Failed + diagnostic; without capture the exception stays and an ordinary run is unchanged; the lowest-index tag with 1 and 4 threads), `RunPortfolioBacktestToolTests`, `OptimizeBacktestToolTests`, `RunWalkForwardToolTests` (real engine, prices 1e27 with FixedQuantity 100000).'
  - subject: Run fingerprint (additive, versioned; owner decision 2026-09-20, G5 = A)
    clauses:
    - fact: '`BacktestRunFingerprintBuilder.Freeze(input, configuration, strategy)` encodes the input identity before the run and `Seal(result, diagnostic)` adds the
        output: H = SHA256(domain tag, schema version, execution-semantics version (`BacktestExecutionSemantics.Version`), every bar, evaluation bounds and start
        indices, the foreign-frame map sorted by frame, every `BacktestConfiguration` property (SchemaVersion 2, below), the strategy manifest, all Order/Fill/Trade/EquityPoint/Signal fields, run status,
        InsufficientData flag and the diagnostic). Fixed field order, little-endian integers, null markers and counts, length-prefixed UTF-8, UTC ticks, decimals
        via decimal.GetBits (scale is part of the encoding; no semantic normalization). The hash fields themselves are excluded and the legacy ReproducibilityHash
        and its Golden fixtures are unchanged.'
    - fact: '`BacktestRunFingerprintBuilder.SchemaVersion = 2` (owner decision D3 = E1, 2026-10-16). The configuration block encodes all 20 `BacktestConfiguration` properties in this fixed order: InitialCapital, CommissionFlat, CommissionPerUnit, SlippageRatio, TradingDaysPerYear, SizingModel, SizingParameter, InitialMarginRatio, MaintenanceMarginRatio, LiquidationPenaltyRatio, ExecutionModel, ShortBorrowAnnualRate, BorrowFeeBasisMode, VolumeConstraintMode, MaxVolumeParticipationRatio (nullable), CorporateActionHandlingMode, PricePathConflictMode, MarginLiquidationDeficitMode, PriceLimitFillMode, IntrabarPathMode. Enums are encoded as their int value. SchemaVersion 1 encoded only the first ten (ExecutionModel only through the YFinanceApproximate domain tag), so a SchemaVersion 1 fingerprint is not comparable with a SchemaVersion 2 one; a stored artifact keeps the SchemaVersion it was produced with. A new `BacktestConfiguration` property requires a layout extension and a SchemaVersion bump (guard test `EveryBacktestConfigurationProperty_IsListedAsFingerprintCovered`).'
    - fact: '`Seal` is a compatibility guard, not full provenance verification: the result''s `Configuration` must encode to the same bytes as the frozen configuration
        (an equal copy is accepted) and its `StrategyName` must equal the frozen strategy''s `Name` (the zero-bar `CreateEmpty` result, which records no strategy name,
        is accepted with an empty name). Otherwise `ArgumentException` (parameter `result`) - also for an unavailable fingerprint. Because `BacktestResult` does not carry
        the originating bars, `Seal` cannot prove that an arbitrary result was produced from the frozen input; the owned evaluation service is the boundary that prevents
        result substitution. The compatibility entry point and its existing behavior remain unchanged.'
    - fact: 'A complete fingerprint needs an explicit manifest: the built-ins ConditionBasedBacktestStrategy (entries, roles, operators, offsets, parameters with a type
        discriminator and ordinally sorted JSON properties, risk management) and NoOpBacktestStrategy (its requested indicators, including `StrictOutputName`, read from its `RequiredIndicators` property - the fingerprint never calls `GetRequiredIndicators`) have one. Legacy strategy-manifest versions are 2 (ConditionBased list, NoOp) and 3 (ConditionBased tree). When any side across all encoded entries/roots (including a non-null `Right` in `NumericValue` mode) has `OffsetUnit != BaseBar`, or any NoOp request has `ForeignPeriodOffset != 0 || ClosureRule != StrictNextPeriodStart`, the WHOLE manifest switches to version 4 (ConditionBased list) / 5 (ConditionBased tree) writing `Enum(OffsetUnit)` on every side, or version 3 (NoOp) writing `Int32(ForeignPeriodOffset)` and `Enum(ClosureRule)` on every request; otherwise legacy manifest bytes remain unchanged. Any other strategy yields
        an unavailable fingerprint with an explicit reason; its Name is never substituted. Bump `BacktestExecutionSemantics.Version` whenever a change alters the
        outcome of an existing input.'
    - fact: '`BacktestExecutionSemantics.Version` history: 1 = P1 correctness set; 2 = liquidation gap rule; 3 = strict condition-output resolution; 4 (2026-11-04, owner decision D-1 = A) = stale Stop/Limit breach orders of `ConditionBasedBacktestStrategy` are cancelled when the first eligible bar did not reach their price (see BacktestRiskManagementSettings "Stale breach order"). Version 4 changed EVERY run fingerprint (the version is hashed); of the five golden runs only the two with a stop-loss on a bouncing series changed behaviour (verified by running once with version 3: one stale-stop exit became a condition exit, one exit moved by one bar), the other three differ by the version only. The MAE/MFE rule, the warning code 5 and `NotRequested` do not change a fingerprint.'
  - subject: Evaluation evidence (Legacy/YFinance additive entry point)
    clauses:
    - fact: '`BacktestEvaluationService.Evaluate` owns `Freeze -> Run -> status gate -> qualified report -> drawdown episodes -> immutable artifact` for built-in
        `NoOp` and `ConditionBased` strategy specifications. It accepts no caller-supplied `BacktestResult`. Completed runs generate and seal once; non-Completed
        runs have `Report=null`, partial DD markers, and one service-side seal. Cancellation propagates without an artifact.'
    - fact: '`SamplingEvidence` becomes `Verified` only after DI trust approval, structural/context validation, completeness, and exact timestamp-series equality.
        The production default supplies no approved evidence, so qualified annualized metrics and evaluation-coverage-dependent CAGR/Calmar are N/A while bar metrics
        remain available. Existing `BacktestReportGenerator.Generate` remains ungated and behavior-compatible.'
    - fact: '`BacktestEvaluationArtifact` audit schema 1 carries run/report identities, requested and processed boundaries, report parameters, runtime/build identity,
        sampling qualification, bootstrap diagnostics, independent ratio/amount maximum-drawdown episodes, and the existing result/report. Report identity is a
        canonical SHA-256 (schema 1, or schema 2 when the report carries extended metrics; see the schema-2 fact below) only when run identity is available. The evaluation JSON uses the explicit `LegacyEvaluationEvidence` wrapper; legacy report-only
        export remains unchanged.'
    - fact: 'Evaluation report identity schema 1 encodes each drawdown episode duration block as three nullable tick values (decline, recovery, underwater) followed by the three reason strings. Qualified CAGR resolves in the order ZeroPeriod, NegativeFinalEquity, coverage not Verified (EvaluationCoverageUnverified, no power evaluation), Verified zero final equity (-1), then the unchanged power-law formula; Calmar propagates that status first. The ungated Generate path keeps the original CAGR order.'
    - fact: 'Evaluation report identity schema 2 (used whenever the report carries at least one extended metric, which every generated report does) has the schema-1 layout with the schema-version field set to 2 and an extended-metric block inserted directly after SqnWarning (before the two drawdown blocks): Int32(count of present extended metrics); per metric in the canonical `EnumerateExtendedMetrics` order String(name), then Status, Unit and Reason as Int32 and the nullable decimal (the same metric encoding as the other report metrics); then the two drawdown right-censoring flags (MaxDepthDrawdownDurationRightCensored, LongestDrawdownDurationRightCensored) as Bool(hasValue) followed by Bool(value) when present. A report without extended metrics still hashes as schema 1, byte-for-byte unchanged. Metric names and the wire integers of the metric enums are part of the hash, so both are append-only. Golden hashes of both schemas are pinned by tests.'
    - fact: 'Drawdown episodes validate the whole selected timeline before any calculation, including the zero-drawdown return: every timestamp must be UTC and observed bars strictly ascending; the initial-capital time may equal the first bar. Any violation gives Unavailable/InvalidInput for both episodes. After validation the ratio and amount episodes fail independently. `BacktestEvaluationService.Evaluate` rejects with ArgumentException an input whose first evaluated bar (`Bars[HistoryStartIndex]`) is earlier than `EvaluationStartUtc`; an empty evaluated window (HistoryStartIndex equal to the bar count) is accepted. BacktestResult.ReproducibilityHash is copied on construction and on every read, so the artifact result cannot be mutated through it.'
    - fact: 'A typed internal archive reader (BacktestEvaluationArchiveReader) restores the exported audit facts (identities, metadata, sampling, bootstrap, both drawdown wrappers, report) with exact types for verification. It also checks structural invariants and rejects an inconsistent document with InvalidDataException: drawdown status versus episode presence and run status, episode index/bar-count/timestamp order and unit, duration value-versus-reason exclusivity, identity availability versus a 64-character upper-case hexadecimal SHA-256, report presence versus run status, matching report and artifact run fingerprints, metadata ranges and UTC, and sampling status versus reason. It does not recompute the report identity, so a successful read proves neither origin nor content integrity. It is not a public import feature and never recreates an owned execution artifact.'
    - fact: 'StrictEvidence uses a separate future artifact and identity contract. Until the P3 provider canonical-byte schema and immutable accounting-to-report mapping
        are normatively fixed, this Legacy/YFinance artifact must not claim Strict execution evidence or reuse its identities.'
  - subject: Sizing
    formula: 'PercentOfEquity: B=Equity*SizingParameter (frozen at the signal bar''s Close); Q=floor((B-CommissionFlat)/(EntryPrice*InitialMarginRatio+CommissionPerUnit));
      B<=CommissionFlat or Q<1 -> Rejected(InvalidQuantity). FixedQuantity: Q=SizingParameter as-is, never auto-shrunk for
      insufficient funds. Both re-check funds against the ACTUAL fill price at commit time, which can still reject an already-sized
      order.'
```

### Bar Processing Order & Fill Price Rules

```yaml
id: api_specification_0163
kind: api
scope: 22. Backtest Simulation Engine (P1) / Bar Processing Order & Fill Price Rules
definition:
  items:
  - subject: Per-bar steps (i = 0..N-1)
    items:
    - step: '1.'
      value: Apply the cancellation queued at the previous Close (see Order cancellation), then the GTD expiry check (`i > ExpiryBar` strictly - the expiry bar itself may still fill).
    - step: '2.'
      value: Evaluate the pending Market/Limit/Stop/StopLimit order and the margin-liquidation threshold on the intrabar path
        governed by `IntrabarPathMode` (subject to `PriceLimitFillMode` trading halt checks, `VolumeConstraintMode` participation
        caps, and the Margin Account Model precedence rule).
    - step: '3.'
      value: Funds check and commit (entry) or unconditional commit (exit).
    - step: '4.'
      value: Evaluate MarketOnClose at Close (subject to `PriceLimitFillMode` halt checks; an Entry only while Flat, so a MOC Entry
        waits behind an open position; a MOC Entry that opens and is already breached at that Close is liquidated at the next Open,
        see the new-position lifetime subject).
    - step: '5.'
      value: Mark to market at Close, build the `EquityPoint` snapshot fields.
    - step: '6.'
      value: Indicators were already precomputed in full before the loop (Gate G2) - nothing computed per-bar.
    - step: '7.'
      value: Strategy evaluation (the optional cancellation capability once, then `Evaluate` at most once, plus the optional Exit-type `EvaluateExit`, only while `i>=TradingStartIndex`
        and `Equity>0`); a submitted order's `EarliestFillBar = i+1` always. At most one Entry-type and one Exit-type order is
        pending at a time; an Exit-type order resolves before the Entry-type order (same-bar reversal).
    - step: '8.'
      value: Record the `EquityPoint`.
    - step: '9.'
      value: 'If `Equity<=0`: `RunStatus.Insolvent`, stop, remaining order -> `Expired(Insolvency)`. If the loop instead
        reaches the last bar normally: a still-pending order -> `Expired(EndOfData)`; the open position (if any) is left
        untouched in both cases - it is never force-closed merely because of expiry/end-of-data.'
  - subject: Fill price table (Buy / Sell)
    value: 'Market: P0=Open / P0=Open. MarketOnClose: P0=Close (unconditional) / same. Limit L: Open<=L->Open else first
      path point <=L / mirrored (>=L). Stop S: Open>=S->Open else first path point >=S, then Market / mirrored (<=S). StopLimit
      (S,L): after S triggers, scan for L starting from the trigger point onward only - bar extremes seen before the trigger
      point are never reused.'
  - subject: Slippage / commission
    formula: 'Buy price = P0*(1+SlippageRatio); Sell price = P0*(1-SlippageRatio). Limit/StopLimit clamp post-slippage:
      Buy -> min(price,L), Sell -> max(price,L). Fee = CommissionFlat + CommissionPerUnit*Quantity. `SlippageAmount` on
      `BacktestFill` is informational only, never deducted again from cash.'
  - subject: Capacity preallocation (before the loop, N = bar count)
    value: 'Initial reservations (not bounds): Orders/Fills/Signals = N, Trades = N/2, EquityPoints = N+1; the order-dependent bar records (`Ambiguities`) start empty because they are rare events and may grow. A bar can add up to 3 fills and 2 trades (Exit, reversal Entry,
      liquidation of the new position), so a list may grow beyond its reservation; a checked capacity/ID arithmetic model (former T4) was deliberately not adopted (owner
      decision 2026-09-20). Inside the bar loop no engine code uses a new collection, LINQ, string formatting, boxing, `Task` or `ArrayPool.Rent`; the per-bar snapshot is a value type.'
  - subject: Corporate action preprocessing (CorporateActionHandlingMode)
    clauses:
    - fact: 'Before the bar loop, `CorporateActionDetector.DetectPotentialSplits(bars, bool includeLowConfidenceWithoutVolumeSurge = false)` inspects the input series for unadjusted splits against standard split/reverse-split multipliers (`TargetRatios`: `1.5m`, `2.0m`, `3.0m`, `4.0m`, `5.0m`, `10.0m`, `2.0m/3.0m`, `0.5m`, `1.0m/3.0m`, `0.25m`, `0.2m`, `0.1m`) using multi-factor heuristics (price change ratio >= 25%, volume surge >= 2.5x median, +/-5% tolerance for confirmed volume-surge detections).'
    - fact: '`WarnOnly` (default): Enables `includeLowConfidenceWithoutVolumeSurge: true` and emits `BacktestWarning` records with code `PotentialUnadjustedSplit` (volume-confirmed) or `PotentialUnadjustedSplitLowConfidence` (6; auxiliary notification when `currBar.Volume > 0` and ratio tolerance `<= 1%` without confirmed volume surge), leaving bars unadjusted.'
    - fact: '`AbortOnDetection`: Throws `DataIntegrityException` and halts the backtest when `PotentialUnadjustedSplit` warnings are detected (never triggers on `PotentialUnadjustedSplitLowConfidence`).'
    - fact: '`AutoAdjustHistorical`: Retroactively adjusts historical bars prior to `PotentialUnadjustedSplit` events via `CorporateActionDetector.AdjustSplits` (OHLC divided by split ratio, volume multiplied by ratio) before indicator computation and simulation (`PotentialUnadjustedSplitLowConfidence` is never emitted or adjusted).'
    - fact: 'The detector reads prices and volume only. It does not read the `stock_splits` column that a stored Daily file may carry (rule owner SA_PYTHON_IPC.md, id sa_python_ipc_0006): the stored Close is already split-adjusted at fetch time, so dividing it again by a recorded ratio would adjust twice (plan 08 T4 not adopted, owner decision 2026-11-13). The detector remains the warning for stored files that never recorded a split; dividends are not applied by the engine.'
  - subject: Price limit and trading halt rules (PriceLimitFillMode)
    clauses:
    - fact: '`AlwaysFill` (default): Fills occur according to standard OHLC path logic regardless of daily price limits.'
    - fact: '`RejectIfAtLimitPrice`: Prevents order fills under market halt or limit lock conditions. Fills are rejected/blocked when: (1) trading halt with flat candle (`High == Low`), (2) Buy order locked at limit ceiling (`Close == High` and raw fill price >= High), or (3) Sell order locked at limit floor (`Close == Low` and raw fill price <= Low). Blocked orders stay pending or carry over.'
  - subject: Volume participation & constraint model (VolumeConstraintMode)
    clauses:
    - fact: 'When `MaxVolumeParticipationRatio` in (0, 1] is configured, the available fill quantity per bar is capped to `floor(bar.Volume * MaxVolumeParticipationRatio)`.'
    - fact: '`RejectIfExceeds` (default): If requested order quantity exceeds available volume, the entire order is rejected with `RejectedReason.QuantityCapExceeded` (or `RejectedReason.InsufficientVolume` when bar volume is zero).'
    - fact: '`ClampAndCancelRemainder`: Fills up to available volume; the unfilled portion of the order is cancelled.'
    - fact: '`ClampAndCarryOverRemainder`: Fills up to available volume; the unfilled remainder is carried over into the next bar''s pending slot until fully executed, cancelled, or expired. Under the single open position invariant (`s.Q == 0m`), a carried-over entry order waits until the account is Flat before executing, strictly preventing scaling into an open position.'
  - subject: Intrabar path traversal (IntrabarPathMode)
    clauses:
    - fact: '`CanonicalOHLC`: Fixed 3-leg piecewise linear path Open (pos 0) -> High (pos 1) -> Low (pos 2) -> Close (pos 3).'
    - fact: '`DeterministicCandleShape` (default): Uses candle body shape to determine the leg sequence. Bullish (`Close > Open`): Open -> High -> Low -> Close. Bearish (`Close < Open`): Open -> Low -> High -> Close. Doji (`Close == Open`): held Long or Flat: Open -> Low -> High -> Close; held Short: Open -> High -> Low -> Close (the adverse extreme of the held side is visited first). Implemented by `FillPathScanner.IsBearishVertexPath` and pinned by `DeterministicPathTests`. Owner decision D1 = B (2026-10-16): the implementation is authoritative; an earlier revision of this sentence stated the opposite order for the bullish and bearish cases and was incorrect.'
  - subject: Intra-bar path conventions (three rules, two enums)
    clauses:
    - fact: 'Three different intra-bar rules exist. Their names are part of the public API and are not renamed. `IntrabarPathMode.CanonicalOHLC`: fixed Open -> High -> Low -> Close for every bar, used by `FillPathScanner` for order fills and margin-liquidation scans. `IntrabarPathMode.DeterministicCandleShape` (default): the candle-shape order of the subject above, used by `FillPathScanner`. `PricePathConflictMode.CanonicalOHLC`: a tie-break used only when one bar reached BOTH the Stop-Loss and the Take-Profit of a held position (strategy risk management); a gap at Open decides first, otherwise a bullish bar (`Close > Open`) visits Low first, a bearish bar (`Close < Open`) visits High first, a doji resolves to Stop-Loss.'
    - fact: 'The two members named `CanonicalOHLC` are different rules: `IntrabarPathMode.CanonicalOHLC` is the fixed Open -> High -> Low -> Close path; `PricePathConflictMode.CanonicalOHLC` is the candle-direction tie-break in which a bullish bar visits Low first. `PricePathConflictMode.Conservative` (default) resolves a bar that reached both thresholds to Stop-Loss regardless of Open. `PricePathConflictMode` is independent of `IntrabarPathMode`.'
    - fact: 'Neither enum is exposed by the Backtest window or by the configuration DTOs (`BacktestConfigurationDto`, `BacktestDefaultSettings`); both are selected through `BacktestConfiguration` (API, tests, RL). Both are part of the run fingerprint (SchemaVersion 2).'
  - subject: Order-dependent bars (implemented 2026-10-16, owner decisions G1-G3)
    clauses:
    - fact: 'Reach: a bar b reaches an upward threshold T when `b.High >= T` and a downward threshold T when `b.Low <= T`. A threshold already satisfied at Open (`b.Open >= T` upward, `b.Open <= T` downward) is decided at path position 0 under every path order and is never order-dependent.'
    - fact: 'AB-1 (risk tie): evaluated at Step 7 of bar i while a position is held and both StopLossPercent and TakeProfitPercent exist. Long: stop = Entry * (1 - SL), limit = Entry * (1 + TP), tie when `Low <= stop` and `High >= limit`. Short: stop = Entry * (1 + SL), limit = Entry * (1 - TP), tie when `High >= stop` and `Low <= limit`. The record holds the bar index, the side, the resolved outcome (StopLoss or TakeProfit) and whether Open decided the order.'
    - fact: 'AB-2 (exit order versus margin liquidation): on a bar that starts with a position, has an eligible pending Exit order (not MarketOnClose, earliest fill bar reached) and a margin-liquidation threshold, the bar is order-dependent when the `ExitWinner` returned by `ExitPrecedenceResolver.Resolve` (after the `PriceLimitFillMode` check of the exit fill) differs between the orders Open -> High -> Low -> Close and Open -> Low -> High -> Close. The recorded outcome is the winner under the order the configured `IntrabarPathMode` actually used (PendingOrder, MarginLiquidation or None); it is the ranking winner, so a later volume-constrained fill (`MaxVolumeParticipationRatio`) can still turn a PendingOrder winner into a liquidation. A bar that starts with the liquidation already pending, or where no liquidation point exists under both orders, is not order-dependent. Entry-side effects of a position opened on the bar are not classified by AB-2.'
    - fact: 'Recording: each order-dependent bar becomes exactly one `BacktestWarning`. Code `AmbiguousIntrabarOrder` (value 2) marks a bar that was detected only; code `AmbiguousIntrabarOrderAffectsOutcome` (value 3) marks a detected bar whose result the configured convention decided. Both are appended to `WarningCode`. Affecting means: AB-1 - the decision was actually submitted (no Exit order was pending at that Close) and at least one other defined `PricePathConflictMode` would resolve the bar to the other threshold (with the two current members: the one that is not configured); AB-2 - always (the bar is recorded only when the two vertex orders give different winners). The condition `no Exit order pending at that Close` is inactive under the default settings: the Stop-Loss / Take-Profit order the strategy submits is filled on the bar that reaches its price, so a pending Exit order and a tie do not share a bar. It becomes active when a deferral keeps the order pending, by one of two independent routes, and the tie is then detected but not affecting. (1) A volume deferral: `MaxVolumeParticipationRatio` with `VolumeConstraintMode.ClampAndCarryOverRemainder` (reproduced by `Engine_TieBarWithAPendingExitOrderCausedByAVolumeDeferral_IsDetectedButNotAffecting`). (2) A price-limit lock under the non-default `PriceLimitFillMode.RejectIfAtLimitPrice` (reproduced by `Engine_TieBarWithAPendingExitOrderCausedByAPriceLimitLock_IsDetectedButNotAffecting`; the same bars under the default `AlwaysFill` fill the exit at once). On a Long tie bar (`Low <= stop < limit <= High`) only a pending Stop-Loss (Sell Stop) order can be locked, and only on two exact bar shapes: Low equal to the stop and Close equal to Low (the stop is touched inside a leg and the bar closes at its low), or Open, Low and Close all equal with the stop at or above them (the Open already lies through the stop). The first shape is the one on which `PricePathConflictMode.CanonicalOHLC` would resolve the bar to Take-Profit, so the convention differs; on the second both conventions say Stop-Loss. A pending Take-Profit (Sell Limit) order can never be locked on a tie bar, because its fill price lies above the bar Low. Short is the mirror image (Buy orders, Close equal to High). Both routes need a non-default setting, and neither changes any order, fill or trade. An RL session (`CreateRlSession`) shares the bar loop and its warnings are identical to a shared run over the same actions, but it records no order-dependent bar: it has no Stop-Loss / Take-Profit detector and its exits are Market or Stop orders of a long-only account, which lie on the same downward leg as the liquidation threshold. `OrderDependentBarCounts.Count` is the single place that turns the warnings into the counts (detected = codes 2 and 3, affecting = code 3, plus the split by kind AB-1 / AB-2) and owns the two message subjects the engine writes. The Results tab shows these bars as counts only: `HasWarnings` / `WarningSummaryText` ignore order-dependent warnings. The records are a pure function of the hashed input, configuration and strategy; `BacktestResult.Warnings` is not part of the run fingerprint, so detection never changes a fingerprint, a trade, an order or a fill. The detector is an optional strategy capability (`IBacktestRiskTieDetector`) and `IBacktestStrategy` is unchanged. The Results tab shows the two counts of the evaluated window as two Evaluation Audit rows (`Backtest_Audit_OrderDependentBars` = detected and `Backtest_Audit_OrderDependentBarsAffecting` = affecting, text `{k} of {n} bars`; owner decisions G2 and H3); a count of 0 is displayed. The count is not part of the exported evaluation archive. `IntrabarPathMode.AdversePath` is not implemented (see the decision fact below) and the modes are not exposed in the UI or the configuration DTO (G3).'
    - fact: 'Messages (built after the bar loop, invariant culture): `Intrabar order ambiguity at bar {i} ({yyyy-MM-dd}): Stop-Loss and Take-Profit were both reached; PricePathConflictMode={mode} resolved to {StopLoss|TakeProfit}[; Open decided the order].` for AB-1 and `Intrabar order ambiguity at bar {i} ({yyyy-MM-dd}): the pending exit order and the margin liquidation are order-dependent; IntrabarPathMode={mode} resolved to {PendingOrder|MarginLiquidation|None}.` for AB-2. The records are rolled back with the bar by the atomic-bar snapshot. The explicit-order functions `FillPathScanner.TryFindTouchPositionOnOrder`, `OrderFillEvaluator.EvaluateFromOnOrder` and `MarginLiquidationCalculator.TryFindBreachPositionOnOrder` take the vertex order directly; the mode-derived functions are unchanged and delegate to the same core.'
    - fact: 'Decision on a conservative vertex order (owner decision H2 / T4 = 1, 2026-10-16): `IntrabarPathMode.AdversePath` (adverse extreme of the position held at bar start first) is NOT implemented and no member is reserved for it. Basis: a measurement on 126 stored daily series (3 Stop-Loss / Take-Profit presets, 3 account settings, 3402 runs, default conventions against `PricePathConflictMode.CanonicalOHLC` and `IntrabarPathMode.CanonicalOHLC`) found no AB-2 bar under the application defaults and 4 AB-2 bars under a 10x stress setting, and `IntrabarPathMode.CanonicalOHLC` changed the result of 2 runs, both under that stress setting; the measurable sensitivity was in AB-1 (`PricePathConflictMode`). Unchanged by this decision: the default behavior, the run fingerprint (SchemaVersion 2, which already encodes `IntrabarPathMode` as an integer) and `BacktestExecutionSemantics.Version`. The measurement is the opt-in test `BacktestOrderDependentMeasurementTests` (environment variable `SA_BACKTEST_MEASURE`); its numbers depend on the illustrative strategy presets and are not a statement about any user strategy.'
    - fact: 'Re-evaluation: `AdversePath` is reconsidered when a measurement shows that order-dependent bars move the total result, the trade count or the maximum drawdown of a realistic configuration by more than the owner accepts, in particular a non-zero AB-2 count under the application defaults. The ingredients exist: `IntrabarPathMode` is append-only (the next free value is 2), the explicit-order functions `...OnOrder` take the vertex order directly, and a new member needs no fingerprint layout change. Exposing `PricePathConflictMode` (the setting that did move results) in the Backtest window or the configuration DTO is a separate decision (G3, parked), because it changes a file format version.'
```

### StrictEvidence Execution Model (D03)

```yaml
id: api_specification_0181
kind: api
scope: 22. Backtest Simulation Engine (P1) / StrictEvidence Execution Model
definition:
  items:
  - subject: Compatibility boundary
    clauses:
    - fact: '`ExecutionModel` is `Legacy = 0`, `StrictEvidence = 1`, or `YFinanceApproximate = 2`. Missing persisted values remain Legacy; undefined values are rejected. The additive YFinanceApproximate mode has its own contract below and does not alter StrictEvidence requirements.'
    - fact: '`IBacktestEngine`, `BacktestEngine`, `CandleData`, Legacy order/fill models, and the fixed OHLC execution path retain their existing contract. `BacktestEngine` rejects an explicitly selected `StrictEvidence` configuration and never falls back to Legacy.'
    - fact: '`IStrictBacktestEngine` and its Strict models form an additive, separate contract. A Strict result is never cast or converted into `BacktestResult` to imply Legacy success.'
  - subject: Provider and owned input contract
    clauses:
    - fact: '`StrictEvidenceProviderContract` identifies the provider and contract version, declares supported sequence/PIT/auction capabilities and the maximum event count, and owns the set of resolvable evidence IDs.'
    - fact: '`StrictMarketEvent` carries SourceId, DataVersion, EventId, EventTimeUtc, AvailableTimeUtc, optional SourceSequence and KnowledgeTimeUtc, decimal Price, long Quantity, CoverageId, optional RevisionOf, event kind, executable order side, liquidity evidence ID, and complete-coverage flag.'
    - fact: 'Input validation rejects non-UTC clocks, blank IDs, price <= 0, quantity < 0, AvailableTime before EventTime, duplicate EventId, duplicate provider sequence at one event time, and over-capacity input. It never sorts array order into an asserted market order.'
    - fact: 'Malformed market input is retained only as a bounded validation snapshot and terminates from Validating as Failed(InvalidInput); it is never passed to matching. Reusing one LiquidityEvidenceId with contradictory source/version, clock, sequence, quantity, coverage, kind, side, or completeness metadata is InvalidInput.'
    - fact: 'Corporate-action, external cash-transfer, or borrow/locate requirements are unsupported in v1 and terminate as Unsupported rather than being fabricated as fills.'
  - subject: Causality and strategy view
    clauses:
    - fact: 'A strategy view contains only events with AvailableTimeUtc <= the decision time and, when KnowledgeTimeUtc exists, KnowledgeTimeUtc <= the decision time. Revisions are not visible before their knowledge time.'
    - fact: 'Warm-up ends at the explicit inclusive TradingStartUtc. The Strict strategy is not called before that boundary.'
    - fact: 'Every order names its immutable decision-data EventIds. The engine derives InformationTime from those records and enforces InformationTime <= DecisionTime <= CreationTime <= EligibleFrom <= FillTime. A late publication of a past event cannot create a retroactive fill.'
    - fact: 'Matching may retain future events privately, but they are never exposed through `StrictStrategyContext`.'
    - fact: '`StrictStrategyContext.VisibleEvents` is an immutable prefix view over one run-owned, availability-ordered event array. Creating a context does not copy the complete visible history, and retaining an earlier context cannot expose events from a later availability boundary.'
  - subject: Three-valued matching
    clauses:
    - fact: 'Active, Reachable, LiquidityAvailable, CapitalAvailable, and MarginSatisfied are each True, False, or Unknown. All True is required for a fill. Any False yields no fill; with no False, any Unknown terminates EvidenceMissing. Unknown is never converted to bool.'
    - fact: 'Market and limit orders require direction-specific executable price evidence. Stop and StopLimit require a later event after trigger activation. MarketOnClose requires explicit close-auction evidence. Bar Close is not auction evidence.'
    - fact: 'Complete-coverage quantity zero or quantity below the full order size is False. Incomplete coverage, missing/unresolved liquidity evidence, or non-directional bar volume is Unknown. V1 never invents a partial fill or reuses consumed evidence quantity.'
    - fact: 'When multiple outcomes can consume unsequenced evidence and their order changes the result, the run terminates Ambiguous before any competing fill is committed.'
    - fact: 'A Stop or StopLimit trigger is accepted only while the order is Active. A fill after a trigger, liquidation requirement, or parent entry must have a later EventTime, or a greater provider SourceSequence when EventTime is equal. Missing same-time sequence proof is Ambiguous; engine processing order and EventId order are not evidence.'
    - fact: 'Ambiguity is evaluated against the current committed prefix at each EventTime boundary. A uniquely earlier fill commits before later unsequenced events are considered, while dynamically created protective orders are rechecked against their parent-fill evidence.'
  - subject: Accounting and atomic commit
    clauses:
    - fact: 'Strict money, prices, and rates are decimal; quantity and signed position are long. Fee f = FlatCommission + PerUnitCommission * Q.'
    - fact: 'Strict and Legacy commission arithmetic use the shared `FillPricing.ComputeCommission` owner. Their common initial and maintenance margin defaults use `BacktestDefaults`; execution-model-specific validation and accounting contracts remain separate.'
    - fact: 'Entry: M = Q*P*IMR; require C >= M+f; tentative C''=C-M-f, H''=M, q''=side*Q, E''=P; require C''+H'' >= Q*P*MMR.'
    - fact: 'Full reduce-only exit is capital/margin admissible and produces C''=C+H+q*(P-E)-f, H''=0, q''=0, E''=0. Cash is not clamped.'
    - fact: 'Account state is `Reduce(S0, committed fills)`. Candidate verdicts, reducer preview, evidence trace, liquidity consumption, protective children, and OCO cancellation are committed as one unit; an exception leaves the prior prefix unchanged.'
    - fact: 'Liquidation threshold is a requirement to submit a reduce-only order, not a fill price. Strict execution adds no Legacy slippage or liquidation penalty to evidence prices.'
  - subject: Protective execution and trace
    clauses:
    - fact: 'Protective children activate only after the actual entry fill, use that fill price, cover the entire position, and cannot reuse the parent execution event. SL/TP ratios are null or 0 <= ratio < 1.'
    - fact: 'Only a proven first protective fill commits; its OCO sibling is cancelled atomically. Missing sequence for competing protective outcomes terminates Ambiguous.'
    - fact: 'Every `StrictFill` owns `WhyWasThisFillPossible`: schema version, observed source/version pairs, decision-data refs, the full time chain, pre-fill account state, immutable order context, five condition proofs, execution event/evidence IDs, allocated quantity, and remaining evidence quantity.'
    - fact: 'Audit schema version 2 records ProviderContractVersion and immutable causal event references. OrderContext retains activation and Stop-trigger IDs, source/data versions, EventTime, AvailableTime, effective availability, and SourceSequence, so post-trigger and parent-before-child claims can be inspected without mutable engine state.'
  - subject: Terminal result and UI gate
    clauses:
    - fact: 'Strict terminal statuses are Completed, Cancelled, Ambiguous, EvidenceMissing, Failed, Insolvent, or Unsupported; state transitions also record Created, Validating, and Running. Ambiguous/EvidenceMissing preserve only the committed prefix.'
    - fact: 'Independent unsupported and missing-evidence reasons are accumulated, deduplicated, and returned in StrictRunIssueCode numeric order. A recoverable strategy ArgumentException, InvalidOperationException, or NotSupportedException terminates as Failed(StrategyFailure) while preserving the committed prefix.'
    - fact: 'The current Avalonia CandleData/OHLC source has no approved Strict evidence adapter. The mode is persisted and explained, but selecting StrictEvidence fails closed before Legacy data loading/execution. No live-provider conformance is claimed until an actual provider contract and adapter are approved.'
```

### YFinance-Only Approximate Execution Model

```yaml
id: api_specification_yfinance_approximate_20260924
kind: api
scope: 22. Backtest Simulation Engine (P1) / YFinance-Only Approximate Execution Model
definition:
  items:
  - subject: Numerical and source contract
    clauses:
    - fact: '`YFinanceApproximate = 2` is an additive, explicitly selected non-evidence mode. It executes exactly the existing Legacy fixed-OHLC algorithm without numerical formula, fill-precedence, or report-metric changes; `StrictEvidence` remains a separate fail-closed engine contract.'
    - fact: 'The initial YFinanceApproximate run accepts only D1 bars from the resolved `Data/Daily` directory and no foreign-timeframe indicator series. Legacy retains its existing frame and configured-data-path behavior.'
    - fact: '`MarketDataSettings.DefaultDailyDataPath` is the `Data/Daily` default-path SSoT used by `ParquetDataService` and `ParquetMarketDataProvider`; configured Legacy paths remain supported.'
    - fact: 'The existing `Data/Daily` files have no embedded acquisition provenance. Per the user decision, their yfinance origin is user-declared, not independently verified. The UI and exported artifact must state the approximation and unverified-source limitation; selecting this mode never implies proven order fills or P3 evidence conformance.'
    - fact: 'External acquisition, if performed, uses only Python `yfinance`; local market data remain under `Data/`. No live trading, broker order integration, synthetic order book, or fabricated Strict evidence is introduced.'
  - subject: Identity and compatibility
    clauses:
    - fact: 'The missing or pre-existing persisted ExecutionModel value stays Legacy=0. Explicit YFinanceApproximate=2 round-trips; undefined values are rejected. Explicit StrictEvidence=1 still fails before Legacy loading/execution.'
    - fact: 'A YFinanceApproximate run keeps a distinct mode identity in its result/report export and run fingerprint. At the time YFinanceApproximate was added, existing Legacy fingerprint preimages, digests, schema version, calculations, and default report serialization were byte-for-byte unchanged; run-fingerprint SchemaVersion 2 (2026-10-16, see Run fingerprint) later changed every Legacy digest, while calculations and default report serialization are unchanged. The new-mode fingerprint uses a distinct domain tag and cannot seal a Legacy result or vice versa.'
    - fact: 'A new-mode report exports ExecutionModel=2 and ExecutionDisclosure stating fixed-OHLC approximation, user-declared/unverified yfinance origin, and lack of fill evidence. Old Legacy reports omit both fields and preserve their existing JSON field set. A displayed or exported metric remains an estimate under the fixed-OHLC path, not an execution-evidence verification.'
```

## 23. Backtest Report Calculator (P2)

### Core Interface Contract

```yaml
id: api_specification_0168
kind: api
scope: 23. Backtest Report Calculator (P2) / Core Interface Contract
definition:
  items:
  - subject: Namespace
    value: '`StockAnalyzer.Core.Services.Backtest.Reporting` - consumes `BacktestResult`/`BacktestTrade` from `StockAnalyzer.Core.Models.Backtest.Engine`
      (P1) but adds no members to that namespace.'
  - subject: IBacktestReportGenerator
    signature: '`BacktestReport Generate(BacktestResult result, BacktestReportOptions options)`'
    clauses:
    - fact: Sole implementation `BacktestReportGenerator`. Pure/synchronous - no I/O; its only dependency is the optional trailing `ILogger<BacktestReportGenerator>?` (null object when absent; debug logs carry counts and status only, never report content).
    - fact: 'Exposes `public const int MinReturnSamplesForRatioMetrics = 20;` as the SSoT threshold referenced by `RiskAdjustedMetricsCalculator` and `McpLimits.BacktestMinBarsForRatioMetrics` for ratio metrics reliability.'
    - fact: Throws `ArgumentNullException` for either null argument.
    - fact: 'Throws `ArgumentException` (parameter `result`, message names the offending `Trades[i]`) when `result.Trades` violates the engine order contract: `EntryBar <= ExitBar` for every trade and `ExitBar` non-decreasing across the list. The check runs before any metric is computed. The list is never sorted or repaired, because the streak metrics consume it in the given order.'
  - subject: IBacktestReportExporter
    signature: '`Task ExportAsync(BacktestReport report, string fileName)`, `Task ExportAsync(BacktestReport report, string directoryPath, string fileName)`, `Task ExportEvaluationAsync(BacktestEvaluationArtifact artifact, string fileName)`, `Task ExportEvaluationAsync(BacktestEvaluationArtifact artifact, string directoryPath, string fileName)`, `Task ExportTradesCsvAsync(IReadOnlyList<BacktestTrade> trades, string fileName)`, `Task ExportTradesCsvAsync(IReadOnlyList<BacktestTrade> trades, string directoryPath, string fileName)`'
    clauses:
    - fact: Sole implementation `BacktestReportExporter`. Writes JSON or evaluation evidence wrapper to `Data/Backtest/Reports/<fileName>` or a user-selected `directoryPath` via `AtomicJsonFile.SaveAsync` (SA_ARCHITECTURE_RULES.md §3 shared helper). Caller supplies the file name explicitly - no auto-naming/timestamp convention exists.
    - fact: '`ExportTradesCsvAsync` writes Trade History records (`TradeId,Side,EntryTime,EntryPrice,ExitTime,ExitPrice,Quantity,ClosedNet,IsForcedLiquidation`) in invariant culture, UTF-8 without BOM, via atomic temporary file swap (`.tmp.guid` -> `File.Move(..., overwrite: true)`).'
    - fact: Throws `ArgumentNullException` for null payloads, `ArgumentException` for blank `directoryPath` or unsafe `fileName` (validated via `PathDiscovery` / safe leaf checks). Thread access is serialized with `SemaphoreSlim(1, 1)`. The only dependency is optional trailing `ILogger<BacktestReportExporter>?` (null object when absent; debug logs carry the file name and payload type only).
  - subject: IBacktestReportSettingsManager
    signature: '`Task<BacktestReportDefaults> LoadAsync()`, `Task<BacktestReportSettingsLoadResult> LoadWithStatusAsync()`, `Task SaveAsync(BacktestReportDefaults defaults)`'
    clauses:
    - fact: Sole implementation `BacktestReportSettingsManager`. Persists to `Data/Backtest/backtest_report_settings.json`.
    - fact: '`LoadAsync` falls back to a validated owned snapshot of `BacktestReportDefaults.BuiltIn` (D1=252, W1=52, MN1=12, rates=0)
        when the file is missing, invalid JSON/null/domain data, or its `SchemaVersion` is unknown. Permission and other I/O
        failures propagate. `LoadWithStatusAsync` additionally reports `Loaded` or `BuiltInFallback` so Restore can disclose
        fallback to the user. `SaveAsync` validates and snapshots before file I/O.'
  - subject: IBacktestDefaultSettingsManager
    signature: '`Task<BacktestDefaultSettingsLoadResult> LoadAsync()`, `Task SaveAsync(BacktestDefaultSettings settings)`'
    clauses:
    - fact: Sole implementation `BacktestDefaultSettingsManager`. Persists the Settings > Backtest defaults (Configuration groups B/C/D) to `Data/Backtest/backtest_default_settings.json` (`DefaultFileName`) via `AtomicJsonFile`.
    - fact: '`LoadAsync` returns `Loaded` or `BuiltInFallback` (`BacktestDefaultSettings.BuiltIn`) when the file is missing, invalid JSON/null/domain data, or its `SchemaVersion` is not `CurrentSchemaVersion`; permission and other I/O failures propagate. `SaveAsync` validates and snapshots first, so an invalid value throws `ArgumentException` and leaves the file untouched.'
    - fact: '`BacktestDefaultSettings.FindErrors` reports every rejected item keyed by property name (`AnnualPeriodsErrorKey` for the periods) using the domain validators (`BacktestConfiguration`, `BacktestReportOptions`, `BacktestReportDefaults`); `ValueEquals` compares all settings. Factory values come from `BacktestDefaults` and `BacktestReportDefaults.BuiltIn`. `DefaultTimeFrame` is valid only when it is in `DataServiceTimeFrames.Supported` (D1, W1, MN1): `FindErrors` reports it, `SnapshotValidated` throws `ArgumentOutOfRangeException`, a saved file holding any other time frame falls back as a whole to `BuiltIn`, and `ResolveTargetDataAndPeriod` uses D1.'
    - fact: 'Precedence in `BacktestWindowViewModel`: a saved window configuration or report-settings file wins; the Settings values replace only the built-in fallback and are snapshotted when the window opens.'
  - subject: IBacktestColumnSettingsManager
    signature: '`Task<BacktestColumnSettings?> LoadAsync()`, `BacktestColumnSettings? Load()`, `Task SaveAsync(BacktestColumnSettings settings)`, `Task SaveColumnsAsync(IEnumerable<string>? tradeColumns, IEnumerable<string>? metricNames)`'
    clauses:
    - fact: Sole implementation `BacktestColumnSettingsManager`. Persists user-customized active column IDs and ordering for Backtest Trade History and Metrics to `Data/Backtest/backtest_column_settings.json` (`DefaultFileName`) via `AtomicJsonFile`.
    - fact: '`LoadAsync`/`Load` returns `BacktestColumnSettings` or `null` when missing/corrupted/unreadable (logs warning, graceful defaults fallback). `SaveAsync` writes via `AtomicJsonFile.SaveAsync` serialized with `SemaphoreSlim(1, 1)`. `SaveColumnsAsync` updates and merges active column/metric lists.'
  - subject: DI / UI status
    value: '`IBacktestReportGenerator`, `IBacktestReportSettingsManager`, `IBacktestDefaultSettingsManager`, `IBacktestColumnSettingsManager`, `IBacktestRunPreparationService`, and
      `IBacktestSettingsCoordinator` are registered in `ServiceCollectionExtensions`. `BacktestWindowViewModel` captures
      an owned button-time snapshot before its first await; preparation, engine, fingerprint, report, and commit use that
      snapshot. Settings save/restore is serialized by the coordinator; configuration is saved before report defaults and
      a second-file failure is reported as partial success (the two files are not transactionally atomic).'
```

### BacktestReportOptions (Report-Time Inputs)

```yaml
id: api_specification_0169
kind: api
scope: 23. Backtest Report Calculator (P2) / BacktestReportOptions (Report-Time Inputs)
definition:
  items:
  - subject: Purpose
    value: Supplies the report-time inputs `BacktestResult`/`BacktestConfiguration` do not themselves carry (Frame, per-Frame
      annualization period count, annual risk-free/MAR rates, the warmup-bar cutoff, the CAGR evaluation window, and the
      Sortino bootstrap knobs). Constructor-validated, `init`-only properties.
  - subject: Frame
    value: '`TimeFrame`, must be `Enum.IsDefined` (constructor-validated).'
  - subject: HistoryStartIndex
    value: 'int, `>= 0` (constructor-validated). Same value as the `BacktestInput.HistoryStartIndex` used to produce the
      `BacktestResult` being reported on. With `s = HistoryStartIndex` and `n = EquityPoints.Length`, equity/return-based
      statistics exclude indices `< s` and include the point at index `s` when `s < n`; `s >= n` yields an empty sample
      (`m = max(0, n - s)`). D02-1 approved 2026-09-24.'
  - subject: TradingStartIndex (optional; owner-approved gate D1/D2)
    value: 'int?, default null (= `HistoryStartIndex`), must be `>= HistoryStartIndex` (`init`-validated and re-checked at generation; `ArgumentOutOfRangeException`). The `BacktestInput.TradingStartIndex` of the run: the first bar on which the strategy is evaluated, so no position can exist before it. Only `TimeInMarket` and `Exposure` use it (population `points[max(HistoryStartIndex, TradingStartIndex)..]`); every other statistic keeps the `HistoryStartIndex` sample. `EffectiveTradingStartIndex` is the value, or `HistoryStartIndex` when null. `BacktestEvaluationService` rejects a supplied value that differs from its input (`ArgumentException`) and always passes the input''s own value into the options it owns. `IBacktestReportGenerator.Generate` keeps its signature.'
  - subject: EvaluationStartUtc / EvaluationEndUtc
    value: '`DateTime`, `Kind` must be `Utc` (constructor-validated). CAGR''s period-length anchor: `Y = (EndUtc.Ticks -
      StartUtc.Ticks) / TicksPerDay / 365.2425`.'
  - subject: AnnualPeriods
    value: 'int, domain `[1, 366]` (`init`-validated, throws `ArgumentOutOfRangeException` outside range). Never auto-derived
      from another Frame''s value.'
  - subject: AnnualRiskFreeRate / AnnualMAR
    value: 'decimal, domain `> -1` each (`init`-validated). Simple annual rates; negative values are allowed.'
  - subject: BootstrapSeed
    value: 'int, default `42`, no validation (any value is a valid RNG seed). Seeds the deterministic `System.Random` driving
      `RiskAdjustedMetricsCalculator.ComputeAnnualizedSortinoAutocorrelationAdjusted`''s circular block bootstrap.'
  - subject: BootstrapIterations
    value: 'int, default `2000`, domain `[1000, int.MaxValue]` (`init`-validated, throws `ArgumentOutOfRangeException` below
      1000). Bootstrap resample count for the same method as `BootstrapSeed`.'
  - subject: RunFingerprintBuilder (optional; owner decision 2026-09-20, G5)
    value: '`BacktestRunFingerprintBuilder?`, default null. The run identity frozen BEFORE the run (`BacktestRunFingerprintBuilder.Freeze` from the very
      input/configuration/strategy the engine received). `BacktestReportGenerator.Generate` seals it with the result (which checks the configuration and strategy name and throws
      `ArgumentException` on a mismatch, but cannot verify the source bars) and reports it as `BacktestReport.RunFingerprint`; null = the report carries no fingerprint item. `IBacktestReportGenerator.Generate`
      keeps its signature.'
```

### Output Value Types: MetricValue, ConfidenceInterval

```yaml
id: api_specification_0170
kind: api
scope: '23. Backtest Report Calculator (P2) / Output Value Types: MetricValue, ConfidenceInterval'
definition:
  items:
  - subject: MetricValue
    value: '`readonly record struct`. `Value` (`decimal?`), `Status` (`MetricStatus`), `Unit` (`MetricUnit`), `Reason`
      (`MetricReason`). `[JsonConstructor]`-attributed constructor (SA_ARCHITECTURE_RULES.md §3) enforces Rule DT-4: `Value`
      is non-null if and only if `Status == MetricStatus.Valid` - throws `ArgumentException` otherwise.'
  - subject: MetricStatus
    value: '`Valid`, `InsufficientData`, `NotApplicable`, `Undefined`, `PositiveInfinity`, `NumericFailure`. `PositiveInfinity`
      (e.g. ProfitFactor with a zero-loss denominator and a positive numerator) still carries `Value == null` per DT-4 -
      infinity is never represented as a finite decimal.'
  - subject: MetricUnit
    value: '`ReturnRatio`, `DrawdownRatio`, `WinRateRatio`, `Dimensionless`, `Currency`, `Bars`, `PercentPoints` (UlcerIndex
      only - its formula scales by 100 before squaring, so its native unit is percentage points, not a ratio), `Count` (a
      dimensionless whole-number count of events, e.g. consecutive winning trades), `ExposureRatio` (share of sample bars
      spent in the market, a raw 0..1 ratio). Ratio units are stored raw (0.08 = 8%); the x100 display conversion is a UI
      concern, never applied in Core.'
  - subject: MetricReason
    value: '`None`, `EmptyInput`, `SingleElement`, `NoClosedTrades`, `ZeroDivisor`, `NegativeEquityInPeriod`, `ZeroPeriod`,
      `NegativeFinalEquity`, `RiskDataMissing`, `AllBreakeven`, `DownsideZero`, `SampleTooSmall`, `ArithmeticOverflow`,
      `NonFiniteResult`, `UnexpectedZeroDivisor`, `SamplingUnverified`, `SamplingRejected`, `EvaluationCoverageUnverified`,
      `NoWinningTrades` (a win-side average/largest metric with no closed trade of ClosedNet > 0), `NoLosingTrades` (the
      loss-side counterpart), `NotRequested` (20; the report was generated with `BacktestReportOptions.ComputeAdjustedSortinoBootstrap = false`, so
      the adjusted Sortino was never computed: status `NotApplicable`, interval null, bootstrap diagnostics reason `NotRequested`; owner decision D-6 = A,
      2026-11-04) (appended without renumbering existing values).'
  - subject: Sweep bootstrap switch (owner decision D-6 = A, 2026-11-04)
    clauses:
    - fact: 'Optional sweep switch (D-6 = A): `BacktestRunSnapshot.ComputeAdjustedSortinoBootstrap` (default true, internal, not an MCP argument) is passed by the preparation service to `BacktestReportOptions.ComputeAdjustedSortinoBootstrap` (copied by `WithRunFingerprintBuilder`). `sa_optimize_backtest` and `sa_run_walk_forward_analysis` set it to false unless the objective is `AnnualizedSortinoAutocorrelationAdjusted` (`OptimizationObjectives.NeedsAdjustedSortinoBootstrap`). Only the report identity of those internal runs differs; trades, fills, `ReproducibilityHash`, the run fingerprint and every other metric are equal. Measured: 87.1 ms to 14.3 ms per run (20 runs on one symbol, 2556 daily bars, 1 thread), the bootstrap being 83 percent of a run; the allocation per run (8.4 MB) is unchanged.'
  - subject: Persisted enum wire values
    clauses:
    - fact: 'These enums carry explicit integer values, are persisted as integers in JSON and in the evaluation identity hash, and are append-only (never renumber or reuse a value): `MetricStatus` Valid=0, InsufficientData=1, NotApplicable=2, Undefined=3, PositiveInfinity=4, NumericFailure=5; `MetricUnit` ReturnRatio=0 .. PercentPoints=6, Count=7, ExposureRatio=8 (in the order listed above); `MetricReason` None=0 .. EvaluationCoverageUnverified=17, NoWinningTrades=18, NoLosingTrades=19, NotRequested=20 (in the order listed above); `RunStatus` Completed=0, Cancelled=1, Failed=2, Insolvent=3; `TimeFrame` M1=0, M5=1, M15=2, M30=3, H1=4, H4=5, D1=6, W1=7, MN1=8.'
    - verification: '`EnumWireContractTests` pins the name-to-number tables, the golden metric-segment bytes and the golden report hashes.'
  - subject: ConfidenceInterval
    value: '`readonly record struct`. `Lower`/`Upper` (`decimal`). `[JsonConstructor]`-attributed constructor throws `ArgumentException`
      if `Lower > Upper`. Paired only with `BacktestReport.AnnualizedSortinoAutocorrelationAdjustedConfidenceInterval` as
      of this entry; reusable for any future bootstrap-based metric.'
```

### BacktestReport (Output Metric Catalog)

```yaml
id: api_specification_0171
kind: api
scope: 23. Backtest Report Calculator (P2) / BacktestReport (Output Metric Catalog)
definition:
  items:
  - subject: Scope note
    value: Sealed class, `init`-only properties, populated only by `BacktestReportGenerator.Generate`. Fields below are
      the spec §5.5 set (the internal P2 report-calculator specification) plus the user-approved supplemental
      additions explicitly called out below (autocorrelation-adjusted Sharpe and Sortino; the extended trade, drawdown-duration and exposure metrics).
  - subject: Currency metrics (MetricUnit.Currency)
    value: '`TotalPnL` (= E[m]-E[0]), `MaxDrawdownAmount` (= max(H[j]-E[j])), `ExpectedPayoff` (= sum(ClosedNet)/K).'
  - subject: Ratio/statistic metrics
    value: '`TotalReturn`, `CAGR`, `WinRate`, `ProfitFactor`, `MaxDrawdown`, `UlcerIndex` (PercentPoints), `BarSharpe`,
      `AnnualizedSharpe` (= BarSharpe*sqrt(AnnualPeriods)), `BarSortino`, `AnnualizedSortino` (= BarSortino*sqrt(AnnualPeriods)),
      `CalmarFullPeriod` (= CAGR/MaxDrawdown), `SQN` (always `NotApplicable(RiskDataMissing)` - P1''s `BacktestTrade` has
      no `InitialRiskAmount` field), `RecoveryFactor` (= TotalPnL/MaxDrawdownAmount).'
  - subject: Per-trade statistics (TradeStatistics & BasicMetricsCalculator)
    value: 'Retired legacy `BacktestStatisticsCalculator` (TASK-BT-06); consolidated onto pure `decimal` SSoT (`TradeStatistics` & `BasicMetricsCalculator`).
      Breakevens (`ClosedNet == 0`) are tracked separately and do not distort win/loss streaks.'
  - subject: 'Supplemental: AnnualizedSharpeAutocorrelationAdjusted'
    value: 'Not in spec §5.5. Newey-West (1994) HAC-adjusted generalization of `AnnualizedSharpe`: `mean(x)*sqrt(AnnualPeriods)/sqrt(NeweyWestLongRunVariance(x))`,
      x = r-rf, automatic bandwidth `L = clamp(floor(4*(m/100)^(2/9)), 0, m-1)`. Reduces exactly to `AnnualizedSharpe` when
      the sample has no serial correlation. See the internal implementation plan for the autocorrelation-adjusted Sharpe ratio.'
  - subject: 'Supplemental: AnnualizedSortinoAutocorrelationAdjusted + AnnualizedSortinoAutocorrelationAdjustedConfidenceInterval'
    value: 'Not in spec §5.5. Bias-corrected annualized Sortino via a Politis-White (2004/2009) automatic-block-length circular
      block bootstrap on y = r-mar (no closed-form HAC correction exists for Sortino''s nonlinear min(y,0)^2 truncation,
      unlike Sharpe''s). Point = `2*thetaHat - mean(bootstrap replicates)` (Efron & Tibshirani bias correction); interval
      = linear-interpolation 2.5th/97.5th percentiles of the replicates, `null` iff the point''s `Status != Valid`. See
      the internal implementation plan for the autocorrelation-adjusted Sortino bootstrap.'
  - subject: 'Supplemental: extended trade metrics (GrossProfit, GrossLoss, AverageWin, AverageLoss, PayoffRatio, LargestWin, LargestLoss, AverageHoldingPeriod, MaxConsecutiveWins, MaxConsecutiveLosses)'
    value: 'Not in spec §5.5. W/L = number of closed trades with ClosedNet > 0 / < 0, K = Trades.Length; loss-side values are non-negative magnitudes. GrossProfit = sum of ClosedNet over wins (0 when none); GrossLoss = sum of -ClosedNet over losses (0 when none); AverageWin = GrossProfit/W; AverageLoss = GrossLoss/L; PayoffRatio = AverageWin/AverageLoss; LargestWin / LargestLoss = max ClosedNet over wins / max -ClosedNet over losses (Currency); AverageHoldingPeriod = mean of raw `ExitBar - EntryBar` over all K trades (Bars; a trade opened and closed on the same bar contributes 0); MaxConsecutiveWins / MaxConsecutiveLosses = longest run of ClosedNet > 0 / < 0 in list order (unit Count; a breakeven trade resets both). Non-Valid: K == 0 -> InsufficientData(NoClosedTrades) for all ten; no wins -> AverageWin and LargestWin Undefined(NoWinningTrades); no losses -> AverageLoss and LargestLoss Undefined(NoLosingTrades); PayoffRatio precedence W == 0 and L == 0 -> Undefined(AllBreakeven), then L == 0 -> PositiveInfinity(ZeroDivisor, Value null), then W == 0 -> Undefined(NoWinningTrades); streak metrics with no qualifying trade -> Valid(0); GrossProfit / GrossLoss with none -> Valid(0). All ten use one single pass over the trades (`TradeStatistics`). A decimal overflow of the gross sums fails GrossProfit, GrossLoss, AverageWin, AverageLoss, PayoffRatio, LargestWin, LargestLoss and ProfitFactor with NumericFailure(ArithmeticOverflow); an overflow of the net sum fails only ExpectedPayoff; WinRate, AverageHoldingPeriod and the streaks cannot fail that way.'
  - subject: 'Supplemental: MaxDepthDrawdownDuration, LongestDrawdownDuration and their right-censoring flags'
    value: 'Not in spec §5.5. Durations are in bars (index differences on the equity path E[0..m]), unit Bars. An episode runs from its peak to the first later bar with E >= peak, or to E[m] when it never recovers (right-censored: the true length is at least the value). MaxDepthDrawdownDuration = length of the episode behind MaxDrawdown (ratio basis): first maximal trough (strict comparison on the double ratio series, so differences below double precision count as ties), peak = latest equal peak before it; no drawdown -> Valid(0); an amount-basis deepest episode can be a different one and no amount-basis duration exists. LongestDrawdownDuration = longest episode over all episodes (not necessarily the deepest), always >= MaxDepthDrawdownDuration. m < 1 -> InsufficientData(EmptyInput); a failed ratio series gives MaxDepthDrawdownDuration the series failure reason. `MaxDepthDrawdownDurationRightCensored` (bool?) is true iff the maximum-depth episode never regains its peak; `LongestDrawdownDurationRightCensored` (bool?) is true iff an unrecovered episode exists and its length equals the returned value (conservatively also true when a completed episode ties with it). Each flag is present if and only if its duration metric is present and Valid (never a Valid metric with a Reason), otherwise null and omitted from JSON.'
  - subject: 'Supplemental: TimeInMarket, Exposure, ExposureAdjustedCAGR'
    value: 'Not in spec §5.5. m = max(0, EquityPoints.Length - max(HistoryStartIndex, TradingStartIndex)). A bar of that population is in the market when its Close snapshot shows an open position (`MarketValue != 0` or `HeldMargin != 0`; the public `ExposureMetricsCalculator.IsInMarket(EquityPoint)` is the one definition, also used by the MCP open-position output) or a trade was opened and closed on that very bar (`EntryBar == ExitBar`, for example a forced liquidation on the entry bar); each bar counts once. TimeInMarket = number of in-market bars (Bars); Exposure = TimeInMarket/m (unit ExposureRatio, raw 0..1; x100 is a UI concern); m < 1 -> both InsufficientData(EmptyInput). ExposureAdjustedCAGR = CAGR/Exposure (ReturnRatio), a linear scaling and NOT a compounded always-invested CAGR; precedence: a non-Valid CAGR propagates first (including the coverage-qualified NotApplicable), then a non-Valid Exposure, then Exposure == 0 -> Undefined(ZeroDivisor).'
  - subject: 'Extended metrics: nullability, canonical order, validation'
    clauses:
    - fact: 'The fifteen extended metrics are `MetricValue?` and the two flags `bool?`: null on a report persisted before they existed (omitted from JSON when null, so such reports still load and validate); a report produced by `BacktestReportGenerator` always carries all of them. `BacktestReport.EnumerateExtendedMetrics()` yields the present ones in a fixed canonical order (GrossProfit, GrossLoss, AverageWin, AverageLoss, PayoffRatio, LargestWin, LargestLoss, AverageHoldingPeriod, MaxConsecutiveWins, MaxConsecutiveLosses, MaxDepthDrawdownDuration, LongestDrawdownDuration, TimeInMarket, Exposure, ExposureAdjustedCAGR); it is also the identity encoding order and is append-only.'
    - fact: 'The evaluation-artifact type `DrawdownDuration` (decline/recovery/underwater ticks of a drawdown episode) is unrelated to the `MaxDepthDrawdownDuration` and `LongestDrawdownDuration` metric properties; the two must not be conflated.'
    - fact: 'BacktestReportValidator validates every present extended metric for status/unit, and the value-domain contracts only for present and Valid metrics: GrossProfit and GrossLoss >= 0; AverageWin, AverageLoss, PayoffRatio, LargestWin, LargestLoss > 0; AverageHoldingPeriod >= 0; the two streaks are whole numbers, >= 0 and not above WinTrades / LossTrades; both durations and TimeInMarket are non-negative whole numbers and LongestDrawdownDuration >= MaxDepthDrawdownDuration; Exposure within [0, 1] and zero if and only if TimeInMarket is zero; AverageWin <= LargestWin <= GrossProfit and AverageLoss <= LargestLoss <= GrossLoss; each right-censoring flag present if and only if its metric is present and Valid. Violations throw `ArgumentException` (parameter `report`).'
  - subject: Non-Valid precedence (D02-2 approved 2026-09-24)
    value: 'Preconditions are ordered by the individual formula, not by a global MetricStatus ranking. For return-dependent
      statistics, a non-positive prior equity period takes precedence over return-construction arithmetic failure; those
      failures are checked before the sample-size test. Derived metrics propagate Status/Reason from an invalid input
      while retaining their own fixed Unit; if both inputs are invalid, the left input wins. CAGR checks `Y <= 0`, then
      final equity `== 0`, then final equity `< 0`; ProfitFactor checks `K == 0`, then `G == L == 0`, then `L == 0` with
      positive gains. Normal numeric failures are isolated to dependent metrics.'
  - subject: Non-Valid precondition order (BarSharpe/AnnualizedSharpe(AutocorrelationAdjusted))
    value: '`HasNegativeEquityPeriod` -> `Undefined(NegativeEquityInPeriod)`; return-construction failure -> `NumericFailure`;
      `m<2` -> `InsufficientData(SampleTooSmall)`;
      variance/long-run-variance `<=0` -> `Undefined(ZeroDivisor)`.'
  - subject: Non-Valid precondition order (BarSortino/AnnualizedSortino(AutocorrelationAdjusted))
    value: '`HasNegativeEquityPeriod` -> `Undefined(NegativeEquityInPeriod)`; return-construction failure -> `NumericFailure`;
      `m<2` -> `InsufficientData(SampleTooSmall)`;
      original-sample downside variance `==0` -> `Undefined(DownsideZero)`; (bootstrap variant only) `m<20` -> `InsufficientData(SampleTooSmall)`
      (the block-length algorithm''s lag-search loop needs this margin); (bootstrap variant only) fewer than half of `BootstrapIterations`
      replicates non-degenerate -> `Undefined(DownsideZero)`.'
  - subject: Counts and metadata
    value: '`TotalTrades`/`WinTrades`/`LossTrades`/`BreakevenTrades` (int), `SqnWarning` (bool, true when `TotalTrades<30`, the constant `BacktestReport.SqnWarningMinTrades`
      - display-only, never affects `SQN.Status`), `FormulaVersion` (int, currently 1), `AnnualPeriods`/`AnnualRiskFreeRate`/`AnnualMAR`/`Frame`
      (echoed from the input `BacktestReportOptions`).'
  - subject: RunFingerprint (additive; owner decision 2026-09-20, G5)
    value: '`BacktestReportRunFingerprint?` - `IsAvailable`, `Sha256` (64-character upper-case hex, null when unavailable), `SchemaVersion`, `ExecutionSemanticsVersion`,
      `UnavailableReason` (null when available). A strategy without a stable manifest exports the reason and no hash - never an empty or partial digest. Null only when
      `BacktestReportOptions.RunFingerprintBuilder` was not supplied. It is a separate serialization type because `BacktestRunFingerprint` only hands out its digest
      through methods; the JSON export gains this one property (additive). The Results tab shows the run identity as the first row (`Backtest_Audit_RunIdentity`) of the Evaluation Audit section
      (`Backtest_Results_EvaluationAudit`, visible when an evaluation artifact exists) as a selectable line with the full SHA-256. The Evaluation Audit also appends `Backtest_Audit_ExecutionAssumptions` (`Backtest_Audit_ExecutionAssumptions_ZeroFriction` / `ExplicitCosts` paired with `AlwaysFill` / `RejectAtLimit`), `Backtest_Audit_ReturnBasis` (split-adjusted price return excluding cash dividends), and `Backtest_Audit_UniverseScope` (local Parquet symbols only; delisted symbols removed from disk are excluded), while `Backtest_Results_WarningsBanner` renders non-order-dependent engine warnings (`HasWarnings` / `WarningSummaryText`), leaving all backtest metrics and `ReproducibilityHash` unchanged. It is not part of the metrics table and there is no `Backtest_Results_Fingerprint` or `Backtest_Results_ModeDescription` element: both were removed by the 2026-10-03 Results redesign (owner decision 2026-10-15: the current implementation is authoritative; `BacktestResultsViewModel.RunFingerprintText` / `ExecutionModeDescription` are still built but no view binds them); `BacktestWindowViewModel` freezes the identity before the run.'
  - subject: 'Results tab: grouped metrics table, trade history, and result summary (BacktestMetricGroupBuilder)'
    clauses:
    - fact: 'Owner: `StockAnalyzer.Avalonia.ViewModels.Backtest`. `BacktestMetricCatalog` (internal) is the single definition table of every metric the Results tab shows (34 rows: the 18 fixed metrics, the 15 extended metrics, `ClosedTrades`): display order, group, value source (`Func<BacktestReport, MetricValue?>`), value format, color rule, optional definition text, right-censoring flag, confidence-interval flag and `SummaryOrder`. The order of the table is the display order and is unrelated to the identity-hash order of `BacktestReport.EnumerateExtendedMetrics()`, which is never changed. A metric name that is not in the table (`BacktestMetricCatalog.Get`) throws `ArgumentOutOfRangeException` (closed world); `Build` also fails for an extended metric the table does not know. The table is validated once when the catalog is built (`BacktestMetricCatalog.Validate`): every `BacktestMetricGroup` value is listed in `Groups` exactly once, every definition belongs to a listed group, metric names are unique (ordinal), `SummaryOrder` values form an unbroken sequence from 1, a metric in the summary is always present on every report (`IsAlwaysPresent`: the fixed metrics and `ClosedTrades`; an extended metric may be absent on a legacy report), a formatted definition text has its arguments, fallback format and definition tooltip together, and every format and color rule is a defined kind. A violation throws (`InvalidOperationException`; `ArgumentOutOfRangeException` for an undefined format or rule), so a row can never silently vanish from the screen.'
    - fact: 'Groups and rows in display order: Performance (TotalPnL, TotalReturn, CAGR, GrossProfit, GrossLoss); Drawdown (MaxDrawdown, MaxDrawdownAmount, UlcerIndex, MaxDepthDrawdownDuration, LongestDrawdownDuration); RiskAdjusted (AnnualizedSharpe, AnnualizedSharpeAutocorrelationAdjusted, AnnualizedSortino, AnnualizedSortinoAutocorrelationAdjusted, CalmarFullPeriod, RecoveryFactor); TradeStatistics (ClosedTrades, WinRate, ProfitFactor, ExpectedPayoff, PayoffRatio, AverageWin, AverageLoss, LargestWin, LargestLoss); TradeBehavior (AverageHoldingPeriod, MaxConsecutiveWins, MaxConsecutiveLosses, TimeInMarket, Exposure); RiskEfficiency (BarSharpe, BarSortino, ExposureAdjustedCAGR, SQN). Every group is shown seamlessly without collapsible expanders. The 18 fixed rows and ClosedTrades always exist; an extended row exists only when the report carries it, and a group without rows is not produced (a report persisted before the extended metrics existed shows 19 rows and no TradeBehavior group).'
    - fact: 'Types: `BacktestMetricDisplayRow` (public sealed record: `LabelKey` = `Backtest_Metric_{Name}`, `ValueText`, `TooltipText?` (null = no tooltip), `Status`, `Semantic`, `IsLowerBound`, `ConfidenceIntervalText?`), `BacktestMetricGroupPresentation` (`GroupKey` = `Backtest_MetricGroup_{Group}`, `Rows`). `BacktestMetricGroupBuilder.Build(BacktestReport, ILocalizationService)` (internal static, pure) returns `ImmutableArray<BacktestMetricGroupPresentation>`; a null argument throws `ArgumentNullException`. It formats computed values only and never recomputes a metric. `BacktestMetricRow`, `BacktestExtendedMetricRow` and the former separate builders were removed.'
    - fact: 'Value format by metric (current culture): F4 = TotalPnL, MaxDrawdownAmount, ExpectedPayoff, ProfitFactor, UlcerIndex, BarSharpe, AnnualizedSharpe, AnnualizedSharpeAutocorrelationAdjusted, BarSortino, AnnualizedSortino, AnnualizedSortinoAutocorrelationAdjusted, CalmarFullPeriod, SQN, RecoveryFactor, GrossProfit, GrossLoss, AverageWin, AverageLoss, LargestWin, LargestLoss, PayoffRatio; percentage via `BacktestMetricFormatter.FormatPercentage` (raw ratio x100 exactly once) = TotalReturn, CAGR, WinRate, MaxDrawdown, Exposure, ExposureAdjustedCAGR; F2 = AverageHoldingPeriod; F0 = MaxConsecutiveWins, MaxConsecutiveLosses, MaxDepthDrawdownDuration, LongestDrawdownDuration, TimeInMarket, ClosedTrades. Units are carried by the label text (bars / trades); the loss-side labels state ''magnitude''.'
    - fact: 'Color (Semantic) of a Valid value by rule: Sign (`BacktestMetricGroupBuilder.ResolveBySign`, the single sign rule of the tab, also used by the trade and equity colors of `BacktestResultsViewModel`: > 0 Plus, < 0 Minus, = 0 Neutral) = TotalPnL, TotalReturn, CAGR, ExpectedPayoff, ExposureAdjustedCAGR, BarSharpe, AnnualizedSharpe, AnnualizedSharpeAutocorrelationAdjusted, BarSortino, AnnualizedSortino, AnnualizedSortinoAutocorrelationAdjusted, CalmarFullPeriod, RecoveryFactor; GainMagnitude (> 0 Plus else Neutral) = GrossProfit, AverageWin, LargestWin; LossMagnitude (> 0 Minus else Neutral; a non-negative magnitude colored by meaning) = GrossLoss, AverageLoss, LargestLoss, MaxDrawdown, MaxDrawdownAmount; Neutral = UlcerIndex, WinRate, ProfitFactor, PayoffRatio, SQN, ClosedTrades, AverageHoldingPeriod, MaxConsecutiveWins, MaxConsecutiveLosses, MaxDepthDrawdownDuration, LongestDrawdownDuration, TimeInMarket, Exposure. Every non-Valid row is Neutral. No threshold-based grading is applied (a value is never judged good or bad). No new color key is defined; the equity-line color (TotalPnL sign) is unchanged. Decision: owner option A of 2026-10-01 (color by meaning); the P3 section 9.2 wording does not cover the magnitude metrics.'
    - fact: 'Non-Valid row (every status including PositiveInfinity, so PayoffRatio with wins and no losses and ProfitFactor are shown alike): `ValueText` = `Backtest_Metric_NotAvailable`; `TooltipText` = definition text (when the row has one) + a line break + status name (`Backtest_Metric_Status_{MetricStatus}`), or, when `Reason` is not None, `Backtest_Metric_Tooltip_NonValid` formatted with the status name and the reason name (`Backtest_Metric_Reason_{MetricReason}`). Definition texts (`Backtest_Metric_Tooltip_{Name}`) exist for the 15 extended metrics and ClosedTrades; the 18 fixed rows have none.'
    - fact: 'Lower bound: `IsLowerBound` is true for MaxDepthDrawdownDuration / LongestDrawdownDuration when the matching `...RightCensored` flag is true. A Valid lower-bound row shows `Backtest_Metric_LowerBoundTemplate` (en ''≥ {0}'', ja the value in ja.json) around the F0 text and appends `Backtest_Metric_Tooltip_LowerBound` to the tooltip.'
    - fact: 'ClosedTrades: value = `BacktestReport.TotalTrades` (present on every report), Neutral; the tooltip (`Backtest_Metric_Tooltip_ClosedTrades`) carries `WinTrades` / `LossTrades` / `BreakevenTrades`. AnnualizedSortinoAutocorrelationAdjusted appends its 95% confidence interval inline in `ValueText` (e.g. ''1.2345 [95% CI: [0.9000, 1.5000]]'') or displays value only when unavailable; separate confidence interval column is omitted.'
    - fact: 'Result summary: the metrics with a `SummaryOrder` in `BacktestMetricCatalog` (TotalReturn, CAGR, MaxDrawdown, AnnualizedSharpe, ClosedTrades, in that order). `BacktestMetricGroupBuilder.BuildSummary(groups)` returns the very row objects of the table (no second formatting); a summary name without a table row throws `InvalidOperationException`.'
    - fact: 'Wiring: `BacktestResultPresentation.MetricGroups` and `Summary` (optional init properties, default `Empty`) are built once per `Update` / `TryUpdate` with the localization service of that moment (tooltips and ''N/A'' keep the language of that update; labels and headings follow the language through their keys). `BacktestResultsViewModel.MetricGroups` / `HasMetricGroups` / `Summary` / `HasSummary` are raised by `Publish`.'
    - fact: 'View (`BacktestResultsView.axaml`): at the top of the tab a `SectionCard` Border (visible when `HasSummary`) with an `ItemsControl` (AutomationId `Backtest_Results_Summary`, one-row `UniformGrid`: label in `Brush.Text.Secondary`, value with the `SectionTitle` class colored by `Semantic`, tooltip = `TooltipText`). Below the equity chart, a unified side-by-side details card (`Border.ResultsDetails`, AutomationId `Backtest_Results_DetailsBlock`) hosts two sections separated by a vertical border (`Backtest_Results_DetailsSeparator`): Metrics on the left (`ResultsMetricsColumnWidth` = 2*) and Trade History on the right (`ResultsTradesColumnWidth` = 3*). Metrics table has no collapsible expanders; columns `MetricName` and `MetricValue` dynamically resize via `Thumb Classes="ColumnResizer"` dragging anchored to `MetricsHeaderGrid` and minimum widths (`ResultsMetricNameMinWidth` = 260, `ResultsMetricValueMinWidth` = 120), with double-click reset to minimum width. Top border directly spans above `Total P&L`. The run identity is not a metrics group; it is the first row of the Evaluation Audit section at the bottom of the tab (`Backtest_Results_EvaluationAudit`). Trade History table has 9 columns resizable via `Thumb` and double-click reset to minimum widths, and sortable by clicking column headers (`SortTradesCommand`, cycling None -> Ascending -> Descending -> None with deterministic `TradeId` tie-break and SSoT validation against `KnownColumns`). Pagination is exposed via `PagedTrades` (slice of trades for active page, leaving `Trades` as the full run collection for backwards compatibility), `TradePaginationTokens`, `CurrentTradePage`, `TotalTradePages`, `CanPreviousTradePage`/`CanNextTradePage`, navigation commands (`GoToTradePageCommand`, `PreviousTradePageCommand`, `NextTradePageCommand`), page size dropdown options `TradePageSizeOptions` (5, 10, 20, 50, 100 per page) and `SelectedTradePageSize`, and bottom info text `TradePaginationInfoText` (`Backtest_TradeList_Pagination_Info`). `BacktestResultsViewModel` implements `IDisposable` to manage `LocaleChanged` dynamic text updates. Both Metrics and Trade History tables feature ContextMenu column customization (`Backtest_TradeList_ContextMenu_CustomizeColumns`) opening `BacktestMetricsColumnChooserWindow` and `BacktestTradeHistoryColumnChooserWindow` (sub-window standard compliant), supporting drag-and-drop column reordering, Category filtering (Active / All), instant application via `vm.Apply()`, defensive deduplication, and single-active item lower invariant (`ActiveCount >= 1`). Column visibility and custom ordering are rendered dynamically via `TradeRowGrid` and `BacktestMetricGroupBuilder.FilterGroups` with pixel-perfect `SharedSizeGroup = colId` synchronization, and persisted across sessions in `Data/Backtest/backtest_column_settings.json` via `IBacktestColumnSettingsManager`. The tooltip of a metric row and of a summary item is a transparent hover host (`MetricTipHostTemplate`: a Border over the label and value cells, visible only when `TooltipText` is not null, so a row without text has no tooltip) whose Tip content is a wrapping `TextBlock` with FontSize = `TooltipFontSize` and Foreground = `Brush.Text.Primary` set on the content itself (SA_UI_INTERACTION section 12). No new color or font key is defined. The view carries no literal visible text: every label and title uses `{l:Localize}`.'
    - fact: 'Locale (en.json and ja.json): labels `Backtest_Metric_{Name}` (15 extended + `Backtest_Metric_ClosedTrades`), shortened labels `AnnualizedSharpeAutocorrelationAdjusted` (en ''Annualized Sharpe (Adj)'', ja the value in ja.json) and `AnnualizedSortinoAutocorrelationAdjusted` (en ''Annualized Sortino (Adj, 95% CI)'', ja the value in ja.json) with full names in tooltips, definitions `Backtest_Metric_Tooltip_{Name}` (15 + ClosedTrades), `Backtest_Metric_Status_*` (every `MetricStatus`), `Backtest_Metric_Reason_*` (every `MetricReason`), `Backtest_Metric_LowerBoundTemplate`, `Backtest_Metric_Tooltip_LowerBound`, `Backtest_Metric_Tooltip_NonValid`, `Backtest_MetricGroup_{Performance|Drawdown|RiskAdjusted|TradeStatistics|TradeBehavior|RiskEfficiency|Identity}`. Tests enumerate the two enums, so a new enum value without a key fails.'
    - fact: 'Verification: `Tests/StockAnalyzer.Tests/Backtest/BacktestMetricGroupBuilderTests.cs` (groups, order, every metric once, ClosedTrades, legacy report, closed world, view-model integration, locale keys, catalog validation), `BacktestMetricRowFormattingTests.cs` (formats under en-US / ja-JP, interval text, lower bound, non-Valid, PositiveInfinity, locale coverage), `BacktestMetricSemanticTests.cs` (color rules for all 34 rows), `BacktestResultsSummaryTests.cs` (summary), the headless `BacktestResultsViewInteractionTests` (34 grouped rows, six headings and no Expander inside the metrics list, the five-item summary, dynamic column resizing and reset), `BacktestResultsViewTooltipTests` (a visible tooltip host exists exactly for each row with text, and the opened popup shows the text at `TooltipFontSize`, not `HelperFontSize`), and `BacktestResultsViewPaginationTests` (empty, single, multiple page slices, navigation commands, tri-state header sort, tie-breaking, token generation, and dynamic locale switching). All view test classes belong to the `LocalizationSharedState` collection and pin the culture to en, because the headings and texts read the process-wide `LocalizationManager`.'
```

### Backtest Equity Curve Color (Results Equity Chart)

```yaml
id: api_specification_0200
kind: api
scope: 23. Backtest Report Calculator (P2) / Backtest Equity Curve Color (Results Equity Chart)
definition:
  items:
  - subject: Settings (`GlobalChartSettings`, `user_chart_settings.json`; `SchemaVersion` stays 1)
    clauses:
    - fact: '`BacktestEquityColorMode` (enum `StockAnalyzer.Core.Models.Backtest.Configuration.BacktestEquityColorMode`: `Single` = 0, `PreviousBar` = 1, `Drawdown` = 2; persisted as a number, the numbers are never renumbered; default `ChartSettingsConstants.DefaultBacktestEquityColorMode` = `Drawdown`; `Validate` replaces an undefined value with the default).'
    - fact: '`BacktestEquityLineColor` (default `DefaultBacktestEquityLineColor` = `#FF2962FF`), `BacktestEquityUpColor` (`DefaultBacktestEquityUpColor` = `#FF4CAF50`), `BacktestEquityDownColor` (`DefaultBacktestEquityDownColor` = `#FFF44336`); an invalid hex is reset to the default by `Validate`. A file written before these keys existed loads with the defaults (the other values are unchanged).'
    - fact: '`BacktestEquityLineStyle` (sealed record in `StockAnalyzer.Core.Models.Settings`: `LineColor`, `Mode`, `UpColor`, `DownColor` as `IndicatorColor`) is built by `FromSettings(GlobalChartSettings)` (null throws `ArgumentNullException`); `ResolveHsv(html, defaultHtml)` is the single "stored hex to color" definition (unparsable value resolves to the parsed default), also used by the settings page.'
  - subject: Segment color rule (`EquityLineSegmentRule`, `Views/Backtest/Rendering`, pure and allocation-free)
    clauses:
    - fact: 'Segment k (1 <= k <= N-1) joins drawn points k-1 and k. `Single`: one line in `LineColor`. `PreviousBar`: up when `Equity[k] >= Equity[k-1]` (equal is up), otherwise down (decimal comparison). `Drawdown`: up when point k is not in drawdown, down when it is (the segment that returns to the running high is up).'
    - fact: 'One drawn point: a dot in `LineColor` in every mode. `Drawdown` with flags that are default or not one per point degrades to the `Single` line (no exception). `IsSegmented(mode, pointCount, flags)` is the single decision for that degradation.'
    - fact: 'Up and down segments are drawn as two geometries (one figure per maximal run of same-class segments), up first, then down; pen width `BacktestUiConstants.EquityLineWidth`. `EquityCurveControl.LineStyle == null` keeps the previous single color derived from `LineSemantic`.'
  - subject: Drawdown flags (`EquityDrawdownClassifier.ComputeUnderwaterFlags(initialCapital, points)`, `StockAnalyzer.Core.Services.Backtest.Reporting`)
    clauses:
    - fact: 'One flag per drawn point j: `H[j+1] - E[j+1] > 0` on the full series `E[0]` = initial capital, `E[j+1]` = `points[j].Equity`; the running high and the amount are delegated to `DrawdownSeriesCalculator.ComputeDrawdownAmountSeries` (spec section 5.4). A point equal to the high is not in drawdown. Empty input gives an empty array; a decimal `OverflowException` gives the default (unavailable) array.'
    - fact: '`BacktestResultPresentation.EquityUnderwaterFlags` (optional init property, default `Empty`) is computed once in `BuildPresentation` from the sliced equity series; `BacktestResultsViewModel.EquityUnderwaterFlags` raises its notification after `EquityPoints` and before `ResultRevision`; `EquityCurveControl.UnderwaterFlags` is bound in `BacktestResultsView.axaml`.'
  - subject: Control wiring (`EquityCurveControl`)
    clauses:
    - fact: 'On attach it reads `IChartSettingsManager.Current` into `LineStyle` and subscribes `SettingsChanged` (unsubscribed on detach); the handler posts to the UI thread and sets `LineStyle` only when `BacktestEquityLineStyle.FromSettings(Current)` differs. `CurveCacheKey` contains `LineStyle`; `UnderwaterFlags` follows `ResultRevision`.'
    - fact: '`EquityPlotArea(Left, Top, Right, Bottom)` (`Views/Backtest/Rendering`) is the single projection from a normalized point (`EquityCurveNormalizedPoint`) to screen X/Y (`ToScreen`: X = Left + XFraction * Width, Y = Bottom - YFraction * Height), plus `IsDrawable` and `Contains(x, y)` (edges included; the hit area of every pointer gesture). It is not an `ICoordinateTransform` (the equity chart has a plot margin and no time/price transform).'
    - fact: 'A series with one point draws one X label; the label list is built with `ToImmutable()`.'
  - subject: Settings page (Settings > Backtest, Group E)
    clauses:
    - fact: '`BacktestSettingsViewModel(IBacktestDefaultSettingsManager manager, IChartSettingsManager? chartSettingsManager = null)`; Group E (`EquityColorMode`, `EquityLineColor`, `EquityUpColor`, `EquityDownColor`, derived `IsEquityColorModeSingle` / `PreviousBar` / `Drawdown`) is stored in `GlobalChartSettings`, not in `BacktestDefaultSettings`; without a chart settings manager it is inert (never modified, never saved).'
    - fact: '`SaveChangesAsync` saves the defaults first, then, only when Group E changed, writes `Current with { four properties }` through `IChartSettingsManager.UpdateAsync` (a read-modify-write on the latest settings) and re-reads `Current`. `UpdateAsync` reports no I/O failure (the settings then stay in memory), so none is detected. `IsModified` includes Group E; `IsValid` and the per-item errors are unchanged. `RevertChanges` restores the loaded Group E, `ResetToDefault` uses a fresh `GlobalChartSettings`.'
    - fact: 'View: one mode ComboBox (`Enum_BacktestEquityColorMode_{Single,PreviousBar,Drawdown}`), one line color picker, and one up and one down picker (hidden in `Single`) whose label follows the mode (`Label_UpColor` / `Label_DownColor` in `PreviousBar`, `Backtest_Field_EquityHighWaterColor` / `Backtest_Field_EquityDrawdownColor` in `Drawdown`); pickers use the `SettingColor` style; AutomationIds `BacktestSettings_Equity{ColorMode,LineColor,UpColor,DownColor}`.'
  - subject: Verification
    value: '`Tests/StockAnalyzer.Core.Tests/Models/GlobalChartSettingsEquityColorTests.cs`, `Tests/StockAnalyzer.Core.Tests/Backtest/Reporting/EquityDrawdownClassifierTests.cs`, `Tests/StockAnalyzer.Avalonia.Tests/Views/Backtest/{EquityLineSegmentRuleTests,EquityCurveControlLineStyleTests}.cs`, `Tests/StockAnalyzer.Avalonia.Tests/ViewModels/BacktestSettingsViewModelEquityColorTests.cs`, `Tests/StockAnalyzer.Avalonia.Tests/Views/BacktestSettingsViewTests.cs`, `Tests/StockAnalyzer.Tests/Backtest/{BacktestEquityUnderwaterFlagsPresentationTests,EquityPlotAreaTests}.cs`.'
```

### Backtest Equity Chart Interaction (Results Equity Chart)

```yaml
id: api_specification_0213
kind: api
scope: 23. Backtest Report Calculator (P2) / Backtest Equity Chart Interaction (Results Equity Chart)
definition:
  items:
  - subject: Viewport (`EquityViewportBinder`, `EquityDataBounds`; one `ViewportManager` per `EquityCurveControl`, independent of the main chart)
    clauses:
    - fact: 'Units are DateTime ticks (double inside the manager, exact long through `ResolveVisibleTicks`, which snaps a bound equal to the double image of the first or last instant to that instant, so the full range is bit-identical to `EquityCurveLayout.Build(points)`; a non-finite or empty range falls back to the whole series).'
    - fact: '`TryResolveDataBounds(points, out bounds)` is false for fewer than two points or a series that breaks `EquitySeriesRule` (every timestamp UTC, strictly increasing; the one definition shared by the layout, the markers and the viewport). Such a series has nothing to zoom: no gesture acts and the layout reports Unavailable. `EquityDataBounds.Interval` is the smallest spacing of two neighbouring points; the minimum zoom is two spacings.'
    - fact: '`Reset(viewport, bounds, plotBounds)` feeds the manager in a fixed order: ResetScale, SetDataBounds, SetFutureOffset(0), SetDataInterval, ScreenBounds, ForceVisibleRange(first, last). `ShowAll` forces the whole range again; `Resize` keeps the visible range and changes the scale (the manager''s own rule keeps the scale and would show other times).'
    - fact: 'A new `EquityPoints` or `ResultRevision` value resets the view to the whole series and cancels a drag; pan and zoom of the previous result never carry over. `VisibleStartUnit` / `VisibleEndUnit` are elements of `CurveCacheKey`, so only pan, zoom and resize (besides the existing key elements) rebuild the snapshot.'
    - fact: 'Pan and zoom only mark the snapshot dirty (`ViewportChanged`); the next paint rebuilds it once (`SnapshotBuildCount` +1 per paint, never inside the pointer event). `EquityCurveLayout.BuildValidated` (internal) skips the O(n) series validation because `TryResolveDataBounds` proved the series valid for the current result; the drawn slice is found by two binary searches (`EquityNearestPoint.FirstIndexAtOrAfter`, `FirstIndexAfter`).'
  - subject: Gestures (`EquityCurveControl` pointer handlers; every gesture needs data bounds and a pointer inside `EquityPlotArea.Contains`; the axis margins are inert)
    clauses:
    - fact: 'Wheel: factor `EquityViewportBinder.ZoomFactor(deltaY)` = `BacktestUiConstants.EquityZoomInFactor` (1.1) for a positive delta, its reciprocal (0.909, so one notch in and one out cancel) for a negative one, 1 for zero (no action); `ViewportManager.Zoom(factor, pointerX)` keeps the time under the pointer fixed. `e.Handled` is true only when the visible range changed (a wheel step at the whole-series limit is left to the page scrolling).'
    - fact: 'Pan: a left-button press inside the plot starts a drag with pointer capture; each move pans by the X delta (`ViewportManager.Pan`) and is handled; release or capture loss ends the drag. No hover is shown while dragging.'
    - fact: 'Reset: a left-button press with `ClickCount >= 2` ends any drag and calls `ShowAll` (whole series).'
  - subject: Layout of a visible range (`EquityCurveLayout.Build(points, visibleStartTicks, visibleEndTicks)`)
    clauses:
    - fact: 'Drawn points are the points inside the range plus the one bracketing neighbour on each side (`FirstIndex` = index of the first drawn point in the series; a range between two points draws that pair). `XFraction` is relative to the visible range (neighbours lie outside [0,1]); the curve is clipped to the plot widened by max(`EquityLineWidth`, `EquityPointRadius`). The segment color rule reads the absolute index `FirstIndex + k`, so colors do not change with zoom.'
    - fact: 'The Y range is fitted over the drawn slice only (neighbours included), `decimal` throughout, in currency units at every zoom; a constant slice gets a +-1 band; a decimal overflow of the slice gives Unavailable; a range outside the data draws no point and fits Y over the whole series. `Normalize(point, startTicks, endTicks, yMin, yMax)` is the single projection for the line, the crosshair and the markers (then `EquityPlotArea.ToScreen`).'
  - subject: Axes (`EquityAxisTicks`, `EquityAxisLabels`, `EquityTextFit`, `EquityLabelFormats`)
    clauses:
    - fact: 'Plot margins (`BacktestUiConstants`, DIP): Left 16 (gutter), Right 64, Top 16, Bottom 32. The Y labels are drawn in the right margin, left-aligned at plot.Right + `ChartLabelGap` (owner decision 2026-10-01; recorded in the class doc). A label wider than the room is cut with `EquityTextFit.Truncate` (prefix + "..."; the ellipsis alone when not even one character fits).'
    - fact: '`YTicks(yMin, yMax, maxCount)`: round `decimal` ticks (steps 1, 2 or 5 times a power of ten) inside the range, at most `maxCount` (from the label height plus `EquityAxisLabelMinGap` = 8 DIP); label decimals follow the step; empty for an invalid range, `maxCount` < 1 or overflow. Each tick is a horizontal grid line across the plot.'
    - fact: '`XTicks(startTicks, endTicks, plotWidth, measureLabelWidth, minGap)`: calendar-aligned UTC instants; month steps (1, 2, 3, 6) then year steps (1, 2, 5, 10, 20, 50, ... 1000) are tried first and need at least two ticks in view; only otherwise the day, hour, minute, second steps are used; the smallest step whose measured labels keep `minGap` wins. Each tick is a vertical grid line; the label is centered on it and clamped so it never reaches plot.Right (the Y label column).'
    - fact: 'X label formats follow the main chart date axis: month step `MMM` (Jan, Feb, ...), January and year steps `yyyy`, day step `MM/dd`, clock steps `HH:mm` / `HH:mm:ss` (a clock step on midnight shows `MM/dd`). When no calendar tick fits, or for a one-point or non-zoomable series, `EquityAxisLabels.AddEdgeLabels` draws `ViewportStartLabel` / `ViewportEndLabel` (a single centered label for one instant).'
    - fact: '`EquityLabelFormats` is the one definition of the label formats and of the culture: `Culture` = `InvariantCulture` (no OS culture changes separators or the calendar year), `Instant` = `yyyy-MM-dd HH:mm`, `Decimal` = `F4`, `MonthDay`, `Year`, `MonthName`, `ClockMinutes`, `ClockSeconds`. Only localized prose (panel captions, empty and unavailable messages) uses the UI culture.'
    - fact: 'Placement lives in `EquityAxisLabels` (`AddYAxis`, `AddXAxis`, `AddEdgeLabels`; results `EquityGridLine` and `EquityTextPlacement`, one `EquityLabelStyle` of typeface, size and brush); the control only draws the snapshot.'
  - subject: Hover (crosshair and value panel; overlay state, never an element of `CurveCacheKey`)
    clauses:
    - fact: 'Recomputed on pointer move, snapshot rebuild and pointer exit; none while dragging, with the pointer outside the plot, or without a snapshot. A marker within `BacktestUiConstants.EquityMarkerHitTolerance` (8 DIP) of the pointer wins (`EquityTradeMarkers.FindNearest`: nearest center; among equally near placements the later, drawn on top, wins); otherwise the equity point nearest in time.'
    - fact: 'Point lookup: pointer X to time through `ViewportManager.ScreenXToUnit` only; `EquityNearestPoint.FindIndex(points, ticks, toleranceTicks)` (binary search; the earlier point on a tie; -1 outside [first, last] by more than the tolerance, which is one pixel of ticks). A snapped point outside the plot horizontally (a bracketing neighbour) gives no hover.'
    - fact: 'Look of a point hover: a dashed vertical and a dashed horizontal line through the snapped point across the plot (pen `EquityHairlineWidth`, dash and gap `EquityCrosshairDashLength`, theme `CrosshairLineAlpha`), a boxed time label under the plot (`EquityHoverText.AxisTime`, kept left of the Y label column) and a boxed Equity label in the right margin (`AxisEquity`, cut to the margin), then the value panel. When `ShowHoverTooltip` is true, the floating value panel is drawn; when false, the floating panel is suppressed (hovered point is exposed via `HoveredPoint` StyledProperty for hosting views to display, e.g., in a dedicated right-side collapsible panel). A marker hover draws a ring (radius `EquityMarkerRadius` + `EquityHairlineWidth`) round the marker and the trade panel, with no crosshair. Boxes and panel: `EquityHoverCornerRadius`, panel padding `EquityHoverPadding`; the panel sits `EquityHoverPointerOffset` to the lower right of the anchor, flips to the other side where it would leave the control, is clamped inside the control, and a line wider than the control is cut with an ellipsis. Colors: theme `ChartBackground` (box), `CrosshairText` (text, box border). Panel font size: application resource `TooltipFontSize` (fallback `FontDefaults.Tooltip`), axis boxes `LabelFontSize`.'
    - fact: 'Panel text of a point (`EquityHoverText.PointLines`): date, equity, cash, market value, held margin as `label: value` with `Backtest_EquityHover_{Date,Equity,Cash,MarketValue,HeldMargin}`; numbers `Decimal` (F4), dates `Instant`, both invariant. Brushes, pens, texts, label origins and panel rectangle are built once per hover change (and again on a size or font-size change), never per paint.'
  - subject: Trade markers (`EquityTradeMarkers`, `EquityMarkerLayer`, input `EquityCurveControl.Trades`)
    clauses:
    - fact: '`Trades` (`ImmutableArray<BacktestTradeRow>`) is bound to the view model `Trades` in `BacktestResultsView.axaml`; its snapshot follows `ResultRevision`. The logic reads `BacktestTradeRow.SideKind` (`TradeSide`); `Side` is only the display string derived from it.'
    - fact: '`EquityTradeMarkers.Build(points, trades)`: an entry marker and an exit marker for every trade whose entry or exit time equals exactly a time of the equity series (otherwise no marker: e.g. a trade before the evaluation start), in trade order with the entry first; `IsForcedLiquidation` only on an exit; empty for a series that breaks `EquitySeriesRule`; a trade whose side is not a defined `TradeSide` has no marker.'
    - fact: 'A marker sits on the Equity value of the point at the event time (never the trade price: the Y axis is account equity), through the same projection as the line; markers outside the visible range (XFraction outside [0,1]) are not drawn or hoverable. `EquityMarkerPlacement(MarkerIndex, X, Y)` is the unit of hit testing.'
    - fact: 'Look: entry = triangle in the trade direction (long up, short down), exit = diamond, long in theme `Bullish`, short in `Bearish`; a forced liquidation exit = cross in `SemanticMinus` whatever the side. Radius `EquityMarkerRadius` (5), outline in `ChartBackground` with `EquityHairlineWidth`, clipped to the plot widened by the radius; five geometries by look, drawn long exit, short exit, long entry, short entry, forced.'
    - fact: 'Marker panel (`EquityHoverText.MarkerLines`): first line trade id, side (`Btn_PositionLong` / `Btn_PositionShort`) and `Backtest_EquityMarker_{Entry,Exit}`, then time and price of that event, quantity and closed net (the `Backtest_TradeList_Header_*` keys of the trade list), and `Backtest_TradeList_ForcedLiquidation_Badge` for a forced liquidation.'
    - fact: 'Locale: seven new keys in en.json and ja.json (`Backtest_EquityHover_{Date,Equity,Cash,MarketValue,HeldMargin}`, `Backtest_EquityMarker_{Entry,Exit}`); a headless test records the keys the text builders really request and resolves each in en and ja.'
  - subject: Constants (`BacktestUiConstants`; kept there by owner decision 2026-10-01)
    clauses:
    - fact: '`EquityZoomInFactor` 1.1, `EquityAxisLabelMinGap` 8, `EquityHairlineWidth` 1 (the one thickness of grid lines, crosshair lines and marker outlines), `EquityCrosshairDashLength` 4, `EquityHoverPadding` 6, `EquityHoverPointerOffset` 12, `EquityHoverCornerRadius` 3, `EquityMarkerRadius` 5, `EquityMarkerHitTolerance` 8; the plot margins above.'
  - subject: Verification
    value: '`Tests/StockAnalyzer.Tests/Backtest/{EquityCurveVisibleLayoutTests,EquityAxisTicksTests,EquityViewportBinderTests,EquityHoverAndMarkerTests,EquitySeriesRuleAndTextFitTests,EquityCurveLayoutBoundaryTests,EquityPlotAreaTests}.cs`, `Tests/StockAnalyzer.Avalonia.Tests/Views/Backtest/{EquityChartTestHost,EquityCurveControlViewportTests,EquityCurveControlHoverTests,EquityCurveControlAxisTests,EquityCurveResultsBindingTests,EquityHoverLocalizationTests}.cs` (headless pointer tests drive the real control; `EquityChartTestHost` is the shared host).'
```

### Backtest Diagnostics Pure Functions (Equity Curve, Drawdown Episodes, Periodic Returns)

```yaml
id: api_specification_backtest_diagnostics_20261030
kind: api
scope: 23. Backtest Report Calculator (P2) / Backtest Diagnostics Pure Functions (Equity Curve, Drawdown Episodes, Periodic Returns)
definition:
  items:
  - subject: Common contract (namespace `StockAnalyzer.Core.Services.Backtest.Reporting`, public static, no side effects, no dependency on internal types)
    clauses:
    - fact: 'Input is the EVALUATED points only (`ImmutableArray<EquityPoint>` with the warm-up removed, i.e. `BacktestResult.EquityPoints` from `BacktestEvaluationMetadata.HistoryStartIndex` on, chronological) and the initial capital (`E[0]`, positive, decimal). An empty or default array gives an empty result. All money and ratios are `decimal`; no value is narrowed to double in an output.'
    - fact: 'A decimal overflow propagates as `OverflowException` (an `ArithmeticException` as such); the caller reports the part as unavailable with `BacktestDiagnosticReasons.ArithmeticOverflow` or `NonFiniteResult` (the public re-export of `DrawdownReasonCodes`). Frozen and reused, not changed: `BacktestEngine`, `EquitySample`, `DrawdownEpisodeCalculator`, `DrawdownSeriesCalculator`, `TimeFrameAggregator`.'
  - subject: 'Equity curve (`EquityCurveSampler.Sample(initialCapital, points, EquityCurveResolution)`; `Bar` = every point, `Weekly` / `Monthly` = the last point of each period by `TimeFrameAggregator.GetPeriodKey` W1 / MN1)'
    clauses:
    - fact: 'Result `EquityCurvePoint(BarIndex, Timestamp, Equity, DrawdownRatio?, DrawdownReason?)`. `DrawdownRatio = (E[k] - P[k]) / P[k]` as a unitless ratio at most 0 (-0.12 = 12 percent below the high); `P[k]` = max(E[0..k]) over EVERY evaluated bar before thinning; `null` with `NonPositivePeakReason` ("NonPositivePeak") when `P[k]` is not positive. An unknown resolution value throws `ArgumentOutOfRangeException`.'
  - subject: 'Drawdown episodes (`DrawdownEpisodeEnumerator.Enumerate(initialCapital, initialTimestamp, points, maxEpisodes)`; `initialCapital` <= 0 or `maxEpisodes` < 0 throws `ArgumentOutOfRangeException`; 0 returns none, `int.MaxValue` all)'
    clauses:
    - fact: 'Same definition as the report maximum drawdown (spec 5.4), applied to every episode on the series `E[0..m]` (index 0 = initial capital, dated `initialTimestamp`): peak = the latest bar whose equity is at least every earlier equity; trough = the FIRST index of the maximal depth inside the episode; recovery = the first later bar with equity at least the peak (null while underwater at the last bar). Episodes of zero depth are not listed.'
    - fact: 'Result `RankedDrawdownEpisode(Rank, PeakIndex, TroughIndex, RecoveryIndex?, PeakUtc, TroughUtc, RecoveryUtc?, PeakEquity, TroughEquity, DepthRatio, DeclineBars, RecoveryBars?, UnderwaterBars?)`; `DepthRatio = (PeakEquity - TroughEquity) / PeakEquity` (decimal, unitless, may exceed 1 for a short position); bars are index differences. Ranking is exact in decimal (2026-11-04): the trough is the first index of the lowest DECIMAL equity inside the episode, episodes are sorted by decimal `DepthRatio` descending, equal decimal depths by the earlier peak, so the printed depths are never out of order (a counterexample with depths differing below 1e-16 was inverted by the earlier double ranking). `DrawdownSeriesCalculator.ComputeDrawdownRatioSeries` is still called once for its non-finite check (`ArithmeticException`, mapped to the diagnostics reason `NonFiniteResult`). The report maximum drawdown and `BacktestEvaluationArtifact.RatioDrawdown.Episode` stay on the double series, so rank 1 equals that episode on PeakIndex, TroughIndex and RecoveryIndex except when two depths differ by less than double resolution (verified on 300 seeded random paths).'
    - fact: 'Portfolio use (`PortfolioEquityComposer.Compose`): an `OverflowException` / `ArithmeticException` raised by the enumeration no longer ends the call; `CompositePortfolioResult.DrawdownUnavailableReason` (additive, default null; `ArithmeticOverflow` or `NonFiniteResult`) is set and the equity, final equity and pooled statistics are kept. An insolvent sleeve (`RunStatus.Insolvent`) stays in the composition at its final equity; only a sleeve with `IsSuccess = false` is held as flat cash.'
  - subject: 'Periodic returns (`PeriodicReturnsCalculator.Calculate(initialCapital, points, evaluationStart, evaluationEnd)`)'
    clauses:
    - fact: 'Result `PeriodicReturns(Monthly, Yearly)` of `PeriodicReturn(Year, Month?, ReturnRatio?, Reason?, IsPartial)`. `ReturnRatio = E_end / E_start - 1` (decimal, unitless): `E_end` = equity of the last evaluated bar of the calendar month (`GetPeriodKey` MN1) or year; `E_start` = the `E_end` of the previous listed period, for the first period the initial capital; a period without an evaluated bar is not listed; `null` with `NonPositiveStartEquityReason` when `E_start` is not positive.'
    - fact: '`IsPartial` follows the REQUESTED dates: the period containing `evaluationStart` is partial when `evaluationStart` is after the period first day, and the period containing `evaluationEnd` when `evaluationEnd` is before its last day. Valid for D1 and MN1 bars only: a W1 bar is dated by the Monday of its week (SA_AI_INTEGRATION 0008) and closes on the last trading day of the week, so month and year returns from W1 are refused by the MCP tool (owner decision 2026-10-30), never computed.'
  - subject: Verification
    value: '`Tests/StockAnalyzer.Core.Tests/Backtest/Reporting/{EquityCurveSamplerTests,DrawdownEpisodeEnumeratorTests,PeriodicReturnsCalculatorTests}.cs` (rank 1 equals the artifact episode on 300 seeded random paths; thinned curve equals the bar curve; monthly returns compound to the yearly return); MCP use: SA_AI_INTEGRATION 0010 (`sa_run_backtest` diagnostics).'
```

### Backtest Parameter Sweep (Batch Gateway, Walk-Forward Planner, Efficiency, Ranking, Window Selector)

```yaml
id: api_specification_backtest_sweep_20261030
kind: api
scope: 23. Backtest Report Calculator (P2) / Backtest Parameter Sweep (Batch Gateway, Walk-Forward Planner, Efficiency, Ranking, Window Selector)
definition:
  items:
  - subject: 'Batch run (`IReadOnlyStockAnalyzerGateway.RunBacktestBatchAsync(snapshots, degreeOfParallelism, ct)` returning artifacts, and the generic `RunBacktestBatchAsync<TResult>(snapshots, degreeOfParallelism, project, ct)`)'
    clauses:
    - fact: 'Each result equals the one a single `RunBacktestAsync` returns (down to the run fingerprint) and is returned in the order of `snapshots`; results do not depend on `degreeOfParallelism`. The stored bars of each (symbol, time frame) are read once per batch through `BacktestBarCache.GetOrLoadAsync` (a failed load stays failed for its key). `project` hands each artifact to the caller as soon as its run ends and only the projection is kept; it may run on several threads and must not modify the artifact.'
    - fact: 'Errors: `degreeOfParallelism` < 1 throws `ArgumentOutOfRangeException`; an empty list returns an empty result; the failure with the LOWEST input index is rethrown with its original type (runs above a failed index may be skipped); cancellation throws and returns no partial result. The interface default implementation runs the snapshots one after another.'
  - subject: 'Walk-forward windows (`WalkForwardWindowPlanner.Plan(barCount, WalkForwardMode, inSampleBars, outOfSampleBars, stepBars)`, namespace `StockAnalyzer.Core.Services.Backtest.Optimization`, pure, long arithmetic)'
    clauses:
    - fact: 'Lengths are in bars of the planned series, never calendar time. Window k (from 0): Rolling in-sample [k*step, k*step + inSample - 1]; Anchored in-sample [0, inSample - 1 + k*step]; the out-of-sample part is the next `outOfSampleBars` bars (inclusive indices). A window whose out-of-sample part would run past the last bar is not made. A length or step below 1, or a negative `barCount`, throws `ArgumentOutOfRangeException`.'
  - subject: 'Walk-forward efficiency (`WalkForwardEfficiency.Compute(IEnumerable<(decimal? InSample, decimal? OutOfSample)>)`, owner decisions D-04c = A and D-04f = A)'
    clauses:
    - fact: 'Value = mean OOS BarSharpe / mean IS BarSharpe (decimal, unitless, simple means) over the windows in which BOTH BarSharpe values are Valid; a window with only one of them Valid is used for neither mean. `Value` is null with `Reason` `NoWindowWithValidInSampleAndOutOfSampleBarSharpe` (no such window) or `InSampleBarSharpeMeanNotPositive` (IS mean not greater than 0); no threshold on the denominator; nothing is annualised.'
  - subject: 'Ranking and mean (`OptimizationRanking.Rank(IReadOnlyList<decimal?>, minimize)` and `OptimizationRanking.Mean(IReadOnlyCollection<decimal>)`)'
    clauses:
    - fact: 'Rank returns the indices of the entries that have a value, best first (highest, or lowest with `minimize`); equal values keep the lower index first; an entry without a value is not ranked. Mean is the sum over the count (decimal) or null when empty.'
  - subject: 'Best in-sample combination of a window (`WalkForwardWindowSelector.Select(IReadOnlyList<InSampleOutcome>, minimize, minInSampleTrades)` returning `WalkForwardWindowSelection(Status, BestIndex, BestObjective)`; owner decision 2026-10-30)'
    clauses:
    - fact: '`InSampleOutcome(NoEvaluatedBars, TotalTrades?, ValidObjective?)`. Only a combination with `TotalTrades >= minInSampleTrades` is eligible (null `TotalTrades` = no report = not eligible); the best eligible Valid objective wins, equal values by lower index. Status `Evaluated` with a best index; otherwise `NoInSampleBars` (every run evaluated no bar), `NoInSampleTrades` (none eligible) or `NoValidInSampleObjective` (some eligible, none Valid) with `BestIndex` -1. `NoOutOfSampleBars` is set by the caller when the best combination has no out-of-sample bar. The enum names are the status texts of `sa_run_walk_forward_analysis`.'
  - subject: Verification
    value: '`Tests/StockAnalyzer.Core.Tests/ReadOnly/RunBacktestBatchTests.cs`, `Tests/StockAnalyzer.Core.Tests/Backtest/Optimization/{WalkForwardWindowPlannerTests,WalkForwardEfficiencyTests,OptimizationRankingTests,WalkForwardWindowSelectorTests}.cs`; MCP use: SA_AI_INTEGRATION 0010 (`sa_optimize_backtest`, `sa_run_walk_forward_analysis`) and docs/MCP_SERVER_COMMAND_REFERENCE.md 6.17 and 6.18.'
```

---

## 24. Chart Profile Analysis Engines

### TimeAtPriceAnalysis

```yaml
id: api_specification_0172
kind: api
scope: 24. Chart Profile Analysis Engines / TimeAtPriceAnalysis
definition:
  items:
  - subject: Class
    value: '`TimeAtPriceAnalysis` (Static Class, `StockAnalyzer.Core.Analysis`)'
  - subject: Purpose
    value: Calculates price residence time distributions (bar counts per price bin) across candle ranges or arbitrary decimal series with zero-range degeneracy protection and tie-breaking determinism.
  - subject: API Methods
    items:
    - subject: 'CalculateProfile(IEnumerable<CoreCandleData> candles, int rowSize = 50, PriceType priceType = Close)'
      value: Bins residence time for candlestick ranges by extracting the specified `PriceType`. Up/Down volume breakdown uses `Close >= Open`. Returns `List<VolumeBin>`.
    - subject: 'CalculateProfile(IReadOnlyList<decimal?> series, int rowSize, IReadOnlyList<CoreCandleData>? candles = null)'
      value: Bins residence time for an arbitrary series (e.g. from Base Indicator). Uses candle color if candles are present; otherwise bar-to-bar delta ($V_i > V_{i-1}$ Buy, $V_i < V_{i-1}$ Sell, $V_i == V_{i-1} \lor i=0$ Neutral).
    - subject: 'CalculateValueArea(List<VolumeBin> bins, double valueAreaPercent = 0.70)'
      value: Delegates to `VolumeAnalysis.CalculateValueArea`. Returns `(decimal VAH, decimal VAL)`.
    - subject: 'VolumeAnalysis.FindPointOfControlIndex(IReadOnlyList<VolumeBin>? bins) / FindPointOfControl(IReadOnlyList<VolumeBin>? bins)'
      value: The single definition of the Point of Control used by `VolumeAnalysis.CalculateValueArea`, `FixedRangeVolumeProfileObject` and `TimeAtPriceObject`. Returns the index of the bin with the greatest `TotalVolume` (`long`), or -1 for null or empty input (`FindPointOfControl` returns the bin, or null). One pass, no allocation. On a tie the FIRST (lowest-index) bin is returned, the same result as the stable `OrderByDescending(b => b.TotalVolume).FirstOrDefault()` the drawing objects used before (pinned by `VolumeAnalysisPointOfControlTests`).
  - subject: Mathematical Invariants
    clauses:
    - fact: Single-bin degeneracy when $Max == Min$ ($WidthPercent = 1.0$, $TotalVolume = N$).
    - fact: 'Conservation invariant: $\sum TotalVolume = N_{valid}$.'
    - fact: 'Tie-break rule: lower-priced bin (lowest index) is chosen as POC when maximum bar counts tie (`VolumeAnalysis.FindPointOfControlIndex`).'
```

### VolumeProfileRanking and PointOfControlSelector

```yaml
id: api_specification_profile_ranking_20261122
kind: api
scope: 24. Chart Profile Analysis Engines / VolumeProfileRanking and PointOfControlSelector
definition:
  items:
  - subject: Classes
    value: '`VolumeProfileRanking`, `VolumeBinRank` (readonly record struct) and `PointOfControlSelector` (static classes in `StockAnalyzer.Core.Analysis`, new files). No existing function of `VolumeAnalysis`, `TimeAtPriceAnalysis` or `ProfileViewportCalculationTemplate` was changed.'
  - subject: 'VolumeProfileRanking.Rank(IReadOnlyList<VolumeBin>? bins, int? limit = null) -> IReadOnlyList<VolumeBinRank>'
    clauses:
    - fact: 'Ranks the price bins of a Volume Profile or a Time at Price profile by `TotalVolume` (volume; the bar count for Time at Price) in descending order. Equal weights keep ascending bin index (the lower price first), the tie rule of `VolumeAnalysis.FindPointOfControlIndex`, so row 1 is the Point of Control whenever any bin has weight. The order is a total order, so the result does not depend on the stability of the sort.'
    - fact: 'Row `VolumeBinRank(Rank, BinIndex, LowerBound, UpperBound, Price, Volume, Share, CumulativeShare)`. `Rank` is an ordinal 1..M, unique (no shared ranks). `BinIndex` is the 0-based index in the source list (0 = lowest price). Bounds and `Price` are price-native decimals; `Volume` is `long`.'
    - fact: 'Total = decimal sum of the weights of ALL bins, including rows cut off by `limit`. `Share` = weight / Total and `CumulativeShare` = (exact sum of the weights of rows 1..k) / Total, both unitless decimal ratios in (0, 1]. Nothing is rounded here and no rounded value is ever summed, so the last row of the whole ranking is exactly 1m; with a `limit` below the row count the last returned row is below 1. A weight sum above `long.MaxValue` (Full mode) is exact because the sum is decimal.'
    - fact: 'Boundaries: a null or empty list gives an empty result; a Total of 0 gives an empty result; a bin of weight 0 is never ranked; `limit` below 1 throws `ArgumentOutOfRangeException` (checked first, even for empty input); a `limit` above the row count returns all rows; a negative weight throws `ArgumentException`. The input is never modified.'
    - fact: 'Surfaces: the MCP tool `sa_calculate_volume_profile` writes the rows with `includeRanking` and `rankingLimit` (SA_AI_INTEGRATION 0010; `share` and `cumulativeShare` rounded to 6 decimal places only at write time). No GUI shows the ranking.'
  - subject: 'PointOfControlSelector.FindDrawableIndex(IReadOnlyList<VolumeBin>? bins) -> int'
    clauses:
    - fact: 'The single rule for which bin a renderer paints as the Point of Control: `VolumeAnalysis.FindPointOfControlIndex(bins)` when that bin has a weight above 0, otherwise -1 (null, empty or all-zero input). `FindPointOfControlIndex` itself returns 0 for an all-zero profile; the selector keeps that index from being coloured.'
    - fact: 'Used by `VolumeProfileRenderer.RenderViewport` (Volume Profile and Time at Price indicators), `FixedRangeVolumeProfileObject.Render` and `TimeAtPriceObject.Render`. One pass, no allocation.'
  - subject: Verification
    value: '`Tests/StockAnalyzer.Core.Tests/Analysis/{VolumeProfileRankingTests,PointOfControlSelectorTests}.cs` (row 1 equals `FindPointOfControlIndex` and the viewport segment POC on seeded random profiles; shares and boundaries); `Tests/McpServer/CalculateVolumeProfileToolTests.cs`.'
```

---

## 25. Cornu Spiral (Clothoid Curve) & Fresnel Math Engines

### FresnelMath

```yaml
id: api_specification_0173
kind: api
scope: 25. Cornu Spiral (Clothoid Curve) & Fresnel Math Engines / FresnelMath
definition:
  items:
  - subject: Class
    value: '`StockAnalyzer.Core.MathUtils.FresnelMath` (Static Class)'
  - subject: Purpose
    value: High-precision, zero-allocation numerical evaluator for Fresnel Cosine $C(u) = \int_0^u \cos(\frac{\pi}{2} t^2) dt$ and Sine $S(u) = \int_0^u \sin(\frac{\pi}{2} t^2) dt$ integrals. Production callers - none (the Clothoid engines use composite Simpson quadrature).
  - subject: Accuracy
    value: Measured against a 28-digit decimal Taylor oracle (grid step 0.01, $|u| \le 5$, `FresnelMathAccuracyTests`) - maximum absolute error $7.2 \times 10^{-8}$ on the Taylor branch and $4.7 \times 10^{-8}$ on the asymptotic branch. Larger $|u|$ is not measured; no $10^{-12}$ guarantee exists.
  - subject: API Methods
    items:
    - subject: 'Evaluate(double u) -> (double C, double S)'
      value: Evaluates both $C(u)$ and $S(u)$ simultaneously. Odd function symmetry ($C(-u) = -C(u), S(-u) = -S(u)$). Taylor recurrence series for $|u| \le 4.0$; asymptotic rational approximation for $|u| > 4.0$. NaN returns (NaN, NaN); $u = \pm\infty$ returns the limits $(\pm 0.5, \pm 0.5)$. Zero heap allocation.
    - subject: 'CosineIntegral(double u) -> double'
      value: Returns $C(u)$ via `Evaluate(u).C`.
    - subject: 'SineIntegral(double u) -> double'
      value: Returns $S(u)$ via `Evaluate(u).S`.
```

### ClothoidMath

```yaml
id: api_specification_0174
kind: api
scope: 25. Cornu Spiral (Clothoid Curve) & Fresnel Math Engines / ClothoidMath
definition:
  items:
  - subject: Class
    value: '`StockAnalyzer.Core.MathUtils.ClothoidMath` (Static Class)'
  - subject: Purpose
    value: Pure C# Cornu spiral (Euler / Clothoid curve) future price trajectory projection engine with WLS curvature estimation, smooth tanh damping, and safe curvature bounds.
  - subject: Types
    value: '`ClothoidState` (readonly record struct: `double BasePrice`, `double VolatilityScale`, `double InitialAngle`, `double InitialCurvature`, `double CurvatureRate`)'
  - subject: API Methods
    items:
    - subject: 'DampAngle(double rawAngle) -> double'
      value: Applies analytic smooth damping $\theta_{\text{max}} \tanh(\theta / \theta_{\text{max}})$ with $\theta_{\text{max}} = \frac{\pi}{2} - 0.05 \approx 87.1^\circ$ to prevent abrupt angular clipping kinks and guarantee monotonic time progress ($\cos\theta > 0$).
    - subject: 'EstimateInitialState(ReadOnlySpan<decimal> prices, double curvatureRate = 0.05) -> ClothoidState'
      value: Scale-invariant initial state estimation using exponentially weighted ($\lambda = 0.90$) 2nd-order polynomial regression (WLS), initial curvature clamp ($|\kappa_0| \le 1.5$), and 30% macro trend linear regression velocity blending ($v_0 = 0.7 v_{\text{local}} + 0.3 v_{\text{macro}}$).
    - subject: 'EvaluateClothoidPoint(ClothoidState state, double s, out double x, out double y)'
      value: Closed-form Fresnel integral coordinate evaluation along arc length $s$. Straight-line kinematic fallback when $|c| < 10^{-12}$.
    - subject: 'GenerateTrajectory(ClothoidState state, int steps, Span<double> outPrices, Span<double> outUpperBand, Span<double> outLowerBand, double confidenceMultiplier = 2.0)'
      value: Evaluates future trajectory and confidence bands over $K$ forward steps using Newton-Raphson arc-length inversion, safe curvature scaling $|c_{\text{safe}}| \le \min(|c|, \frac{2(\text{MaxAngle} - |\theta_0|)}{K^2})$, and non-negative price floor ($P \ge 0$). Zero heap allocation.
```

### ClothoidCurveProjectionObject

```yaml
id: api_specification_0175
kind: api
scope: 25. Cornu Spiral (Clothoid Curve) & Fresnel Math Engines / ClothoidCurveProjectionObject
definition:
  items:
  - value: '`StockAnalyzer.Avalonia.Drawing.Objects.ClothoidCurveProjectionObject` (`IChartObject`, `IDrawingCalculatedValuesProvider`):'
  - subject: ChartObjectType
    value: '`ChartObjectType.ClothoidCurveProjection`'
  - subject: DrawingTool
    value: '`DrawingTool.ClothoidCurveProjection`'
  - subject: Behavior
    value: '`ClothoidCurveProjectionBehavior` (`TwoClickBehavior`)'
  - subject: Settings Panel
    value: '`ClothoidCurveProjectionSettingsPanelDefinition` (`IDrawingSettingsPanelDefinition`)'
  - subject: Properties
    value: '`FutureSteps` (int, default 20), `CurvatureRate` (decimal, default 0.05m), `AutoPolarity` (bool, default true), `PriceSource` (`PriceType`, default Close), `ShowConfidenceBand` (bool, default true), `ConfidenceMultiplier` (decimal, default 2.0m), `FillColor` (Color), `FillOpacity` (int, default 10)'
  - subject: Renderer
    value: '`ClothoidCurveProjectionRenderer` (ZeroAllocation cached paints and paths)'
  - subject: DataWindow
    value: Exposes Steps, Curvature Rate, and Confidence Multiplier via `IDrawingCalculatedValuesProvider`
```

---

## 26. Sankey Flow Decomposition & Rendering Engine

### SankeyDecompositionEngine

```yaml
id: api_specification_0176
kind: api
scope: 26. Sankey Flow Decomposition & Rendering Engine / SankeyDecompositionEngine
definition:
  items:
  - subject: Class
    value: '`StockAnalyzer.Core.Analysis.Sankey.SankeyDecompositionEngine` (Static Class)'
  - subject: Purpose
    value: Deterministic topological layering, flow aggregation, and Kirchhoff conservation validation for financial flow decomposition graphs.
  - subject: API Methods
    items:
    - subject: 'Decompose(ReadOnlySpan<SankeyFlow> flows, SankeyWorkspace workspace) -> SankeyDecompositionResult'
      clauses:
      - fact: Executes Kahn topological sort to assign node layers (sources at Layer 0, intermediate layers, sinks at Layer N).
      - fact: Strict Kirchhoff flow conservation (\sum \text{In} = \sum \text{Out}) validated in decimal arithmetic with tolerance \epsilon \le 0.0001m.
      - fact: Detects circular cycles and returns SankeyError.CycleDetected without thrown exceptions.
      - fact: Zero heap allocation via caller-supplied SankeyWorkspace ArrayPool rental buffers.
```

### SankeySkipLinkRouter

```yaml
id: api_specification_0177
kind: api
scope: 26. Sankey Flow Decomposition & Rendering Engine / SankeySkipLinkRouter
definition:
  items:
  - subject: Class
    value: '`StockAnalyzer.Core.Analysis.Sankey.SankeySkipLinkRouter` (Static Class)'
  - subject: Purpose
    value: Non-adjacent layer skip-link subdivision (Extension E06) subdividing long-span edges via zero-width virtual dummy nodes to maintain uniform single-layer spans.
  - subject: API Methods
    items:
    - subject: 'Route(in SankeyDecompositionResult input, SankeyWorkspace workspace) -> SankeyDecompositionResult'
      clauses:
      - fact: Detects edges where TargetLayer - SourceLayer > 1.
      - fact: Generates synthetic zero-width intermediate dummy nodes (node.IsVirtual = true) across each intermediate layer.
      - fact: Encodes virtual node IDs using bitwise masks (SankeyConstants.VirtualNodeMask) and decodes original logical source/target edge pairs.
      - fact: Allocates from rented scratchpad buffers in SankeyWorkspace with deterministic return on completion.
```

### SankeyLayoutEngine

```yaml
id: api_specification_0178
kind: api
scope: 26. Sankey Flow Decomposition & Rendering Engine / SankeyLayoutEngine
definition:
  items:
  - subject: Class
    value: '`StockAnalyzer.Avalonia.Views.Controls.SankeyLayoutEngine` (Static Class)'
  - subject: Purpose
    value: Framework-neutral DIP layout engine computing node rectangles, vertical flow packing, and cubic Bézier ribbon bands with minimum visible band width guarantees.
  - subject: API Methods
    items:
    - subject: 'ComputeLayout(in SankeySnapshot snapshot, in SankeyViewport viewport, SankeyLayoutWorkspace workspace) -> (ReadOnlySpan<SankeyNodeGeometry> Nodes, ReadOnlySpan<SankeyBandGeometry> Bands)'
      clauses:
      - fact: Calculates column X positions and node Y bounds using viewport dimensions, node width, and layer spacing.
      - fact: Guaranteed minimum visible band width (W_{\min} = 1.0 DIP) via Extension E07 to prevent rendering clipping of micro-flows.
      - fact: Evaluates cubic Bézier control points (C_1 = (X_0 + \Delta X / 2, Y_0), C_2 = (X_1 - \Delta X / 2, Y_1)) for smooth S-curve ribbon transitions.
      - fact: Operates entirely in double precision DIP coordinates without modifying underlying decimal flow models.
      - fact: Rents pre-allocated arrays from SankeyLayoutWorkspace without heap allocations.
```

### ISankeyDataSource

```yaml
id: api_specification_0179
kind: api
scope: 26. Sankey Flow Decomposition & Rendering Engine / ISankeyDataSource
definition:
  items:
  - subject: Interface
    value: '`StockAnalyzer.Avalonia.Services.ISankeyDataSource`'
  - subject: Implementation
    value: '`StockAnalyzer.Avalonia.Services.SankeyDataSource` (Singleton DI)'
  - subject: Purpose
    value: Asynchronous data provider resolving cash flow, revenue/expense breakdowns, and financial time-series into immutable Sankey flow snapshots.
  - subject: API Methods
    items:
    - subject: 'GetSnapshotAsync(string ticker, CancellationToken ct) -> Task<SankeySnapshot>'
      clauses:
      - fact: Resolves financial breakdown flows for the specified ticker.
      - fact: Invokes SankeyDecompositionEngine and SankeySkipLinkRouter using thread-safe pooled workspaces.
      - fact: Returns an immutable SankeySnapshot isolating background calculation state from UI rendering.
```

### SankeyPlotControl

```yaml
id: api_specification_0180
kind: api
scope: 26. Sankey Flow Decomposition & Rendering Engine / SankeyPlotControl
definition:
  items:
  - subject: Class
    value: '`StockAnalyzer.Avalonia.Views.Controls.SankeyPlotControl` (Avalonia Control)'
  - subject: Purpose
    value: High-performance SkiaSharp rendering canvas for interactive Sankey flow visualization with hit-testing, keyboard accessibility, and theme palette adaptation.
  - subject: Key Features
    items:
    - subject: SkiaSharp Render Loop
      value: Direct SKCanvas drawing with cached SKPaint resources and lazy SKPath allocation for ribbon bands.
    - subject: Hit-Testing & Hover
      value: Tolerant point-in-polygon ribbon band testing and node rectangle selection. Virtual dummy nodes strictly excluded.
    - subject: Keyboard Navigation
      value: Focus traversal (Tab, Arrow keys) automatically skipping virtual dummy nodes (node.IsVirtual) and focusing only actionable financial nodes.
    - subject: SSoT Label Cache
      value: Centralized formatted text cache using CultureInfo.InvariantCulture and SankeyConstants.NodeLabelPadding layout metrics.
```

---

## 27. Watchlist Backtest Metrics & Dynamic Columns API

### BacktestMetricColumnRegistry

```yaml
id: api_specification_0214
kind: api
scope: 27. Watchlist Backtest Metrics & Dynamic Columns API / BacktestMetricColumnRegistry
definition:
  items:
  - subject: Class
    value: '`StockAnalyzer.Avalonia.ViewModels.TickerList.BacktestMetricColumnRegistry` (Static Class)'
  - subject: Purpose
    value: Single Source of Truth (SSoT) registry defining dynamic backtest metric columns available in the Ticker tab column customization.
  - subject: Properties & Methods
    items:
    - subject: Columns
      value: '`IReadOnlyList<BacktestMetricColumnDefinition>`: Ordered list of dynamic metric column definitions.'
    - subject: TryGetColumn(string columnId, out BacktestMetricColumnDefinition definition) -> bool
      value: Resolves definition by column identifier in O(1).
    - subject: DefaultMetricColumnWidth
      value: 'GridLength / string constant ("90") defining default column width.'
    - subject: BacktestMetricColumnDefinition
      value: '`readonly record struct` (Id, HeaderKey, Width, Alignment, FormatValue).'
```

### WatchlistItemViewModel Dynamic Metrics Contract

```yaml
id: api_specification_0215
kind: api
scope: 27. Watchlist Backtest Metrics & Dynamic Columns API / WatchlistItemViewModel Dynamic Metrics Contract
definition:
  items:
  - subject: Class
    value: '`StockAnalyzer.Avalonia.ViewModels.Watchlist.WatchlistItemViewModel`'
  - subject: Purpose
    value: Watchlist row view model exposing dynamic string indexer and batch update methods for dynamic backtest metric columns.
  - subject: API Members
    items:
    - subject: this[string memberName] -> string?
      clauses:
      - fact: Dynamic string indexer bound via Avalonia reflection binding in TreeDataGridExtensions.CreateMetricColumn.
      - fact: Returns formatted metric value if present, or null if uncalculated/missing.
      - fact: Evaluates TargetNullValue = "-" and FallbackValue = "-" in Avalonia binding to display "-" for missing values.
    - subject: SetMetricValues(IReadOnlyDictionary<string, string> values)
      clauses:
      - fact: Bulk-updates metric dictionary and fires a single OnPropertyChanged(string.Empty) notification to avoid UI notification storms.
    - subject: SetMetricValue(string key, string? value)
      clauses:
      - fact: Updates a single metric key and fires OnPropertyChanged(string.Empty).
    - subject: ClearMetricValues()
      clauses:
      - fact: Clears all dynamic metrics and fires OnPropertyChanged(string.Empty).
```

### TickerBacktestTemplateSelectorViewModel

```yaml
id: api_specification_0216
kind: api
scope: 27. Watchlist Backtest Metrics & Dynamic Columns API / TickerBacktestTemplateSelectorViewModel
definition:
  items:
  - subject: Class
    value: '`StockAnalyzer.Avalonia.ViewModels.TickerList.TickerBacktestTemplateSelectorViewModel` : ObservableObject, IDisposable'
  - subject: Purpose
    value: Child ViewModel managing the Backtest Template dropdown selector located beside Active Columns on the Ticker tab.
  - subject: Features
    items:
    - subject: Sentinel Entry
      value: 'Topmost item is null (represented by localized header "Backtest Template"). Selecting it clears backtest results on all watchlist items back to "-".'
    - subject: Async Evaluation & Guard
      value: Applies selected template asynchronously via injected delegate with CancellationToken and IsEvaluating busy indicator.
    - subject: Decoupling
      value: 'Constructed via delegates (Func<Task<IReadOnlyList<BacktestConditionTemplate>>>, Func<BacktestConditionTemplate?, CancellationToken, Task>, IDispatcherService) with zero direct reference to TickerListViewModel.'
```

---

## 28. Drawing Tools & Stroke Style API

### DrawingStrokeStyleExtensions

```yaml
id: api_specification_0217
kind: api
scope: 28. Drawing Tools & Stroke Style API / DrawingStrokeStyleExtensions
definition:
  items:
  - subject: Type
    value: '`public static class DrawingStrokeStyleExtensions` (`StockAnalyzer.Avalonia.Drawing`)'
  - subject: Purpose
    value: Single Source of Truth (SSoT) mapping DrawingStrokeStyle enum to SkiaSharp SKPathEffect with zero allocations.
  - subject: API Members
    items:
    - subject: ToSkPathEffect(this DrawingStrokeStyle style) -> SKPathEffect?
      clauses:
      - fact: Solid returns null (solid path).
      - fact: Dash returns cached DashPathEffect singleton (8px dash, 4px gap).
      - fact: Dot returns cached DotPathEffect singleton (2px dash, 3px gap).
```

### HighlighterObject API Contract

```yaml
id: api_specification_0218
kind: api
scope: 28. Drawing Tools & Stroke Style API / HighlighterObject
definition:
  items:
  - subject: Type
    value: '`public class HighlighterObject : RelativeGeometricRenderer, IAabbDeformableObject`'
  - subject: Purpose
    value: Translucent freehand marker preserving background contrast across light and dark chart themes.
  - subject: Key Members
    items:
    - subject: byte Alpha
      value: Range-constrained [20, 200] with default 100.
    - subject: DrawingStrokeStyle StrokeStyle
      value: Inherited from RelativeGeometricRenderer; applied to SKPaint.PathEffect in DrawGeometry.
    - subject: TransformAabb(DateTime minTime, DateTime maxTime, decimal minPrice, decimal maxPrice)
      value: IAabbDeformableObject 8-point interactive deformation implementation.
```

---

## 29. Scatter Analysis & Uniform Grid Heatmap Engine

### ScatterAnalysisEngine & ScatterAnalysisResult

```yaml
id: api_specification_0205
kind: api
scope: 29. Scatter Analysis & Uniform Grid Heatmap Engine / ScatterAnalysisEngine
definition:
  items:
  - subject: Type
    value: '`public static class ScatterAnalysisEngine` (`StockAnalyzer.Core.Analysis`)'
  - subject: Purpose
    value: Pure, Zero-Allocation statistical analysis engine calculating OLS linear regression, Pearson correlation, and 2D uniform grid binning for scatter plots and heatmaps.
  - subject: API Members
    items:
    - subject: Analyze(ScatterDataset dataset, int gridRows = 10, int gridCols = 10) -> ScatterAnalysisResult
      clauses:
      - fact: Computes min/max bounds across X and Y metrics with defensive padding when min == max.
      - fact: Calculates Ordinary Least Squares (OLS) linear regression slope, intercept, and R-squared coefficient of determination.
      - fact: Calculates sample Pearson correlation coefficient with standard zero-variance guards.
      - fact: Bins points into a uniform grid (gridRows x gridCols), normalizing frequencies by maximum cell count into HeatmapColorScheme palettes.
    - subject: ScatterAnalysisResult
      clauses:
      - fact: Immutable record holding Dataset, HeatmapItems, Slope, Intercept, RSquared, Correlation, SampleCount, XMin, XMax, YMin, YMax.
verification:
- 'Tests/StockAnalyzer.Tests/Analysis/ScatterAnalysisEngineTests.cs'
```

### Scatter Registered Metrics Contract (Registry, Evaluator, Rules)

```yaml
id: api_specification_0206
kind: api
scope: 29. Scatter Analysis & Uniform Grid Heatmap Engine / Registered metrics (replaces IScatterMetricProvider)
definition:
  items:
  - subject: Replaced contract
    clauses:
    - fact: 'The former IScatterMetricProvider (GetMetricsAsync / ComputeMetricsAsync, built-in metrics Return, Volatility, RSI, P/E, Volume, MarketCap), DuckDbScatterMetricProvider, SyntheticScatterMetricProvider, ScatterMetricItem and ScatterMetricResult are removed (2026-10-21). The scatter has no built-in metric: X and Y are chosen from the metrics the user registered.'
    - fact: 'The earlier recorded discrepancy (GetMetricsAsync with Return20D / Volatility20D versus ComputeMetricsAsync with a 1-bar Return) is closed by the removal; no member of that contract remains.'
  - subject: ScatterMetricDefinition (StockAnalyzer.Core.Models.Analysis)
    value: 'sealed class, JSON-serializable: `Guid Id` (new Guid at creation, then fixed), `ScreenerIndicatorSideConfig Source` (the Screener side configuration, unchanged), computed `Label` (column header title; then " [W1]" or " [MN1]" when the source has a custom display name (a Column or Price item) and its time frame is not D1, because an Indicator title already carries the time frame through GetColumnHeaderTitle; then " [-n]" when Offset > 0, where Offset counts bars of the time frame of the metric; a D1 label is unchanged) and `ContentKey` (not serialized, excludes Id; category, indicator type, display name, output name, Offset, time frame, then the parameters in ordinal key order with normalized value text: integers and decimals keep their own digits (never converted through double; a decimal is written with G29 so 2.5 and 2.50 are one value), float and double use the round-trip text, a bool is true or false, an enum is its underlying number; the key is the same before and after a JSON round trip), `Clone()`.'
  - subject: ScatterMetricTimeFrames (StockAnalyzer.Core.Models.Analysis, static)
    clauses:
    - fact: 'Supported is the read-only list [D1, W1, MN1] in display order (Day, Week, Month), the same list instance as `DataServiceTimeFrames.Supported` (StockAnalyzer.Core.Models; also `ReadOnlyGatewayContract.SupportedTimeFrames` / `SupportedBacktestTimeFrames`, the Settings/Backtest and Backtest window time-frame lists; guard `TimeFrameSupportDefinitionTests`); IsSupported(TimeFrame) is true for exactly those. It has no other member: the bars of a Week or Month metric are the ones the data service reads for that time frame, so no count of bars is converted between time frames and no calendar constant exists (added 2026-10-22, owner decision O1 = B).'
  - subject: ScatterMetricRules.Validate(definition, maxOffset, indicatorFactory) -> ScatterMetricInvalidReason
    clauses:
    - fact: 'The single validity rule shared by the registration window draft, the registry (save and first read) and the evaluator. Checks run in the order of the enum: Missing (null definition or source, empty Id), UnsupportedCategory (only Indicator and Column), TimeFrameNotDaily, OffsetOutOfRange (below 0 or above maxOffset), TextColumn, ColumnNameMissing, ColumnWithoutValue (the 14 Columns of ScatterMetricEligibility.ColumnsWithoutAValue, including RsRating), TimeFrameNotApplicable, UnknownIndicator, NotAllowedIndicator (look-ahead or no synchronous output, via ScreenerIndicatorEligibility.CheckForScatter: the Backtest rule with only CrossTickerUnsupported lifted), TwoTickerNeedsDay (appended last, value 11: TimeFrame is not D1 and ScreenerComparisonSymbols.NeedsDailyComparisonBars(source) holds, that is an indicator that compares two symbols and either needs a comparison symbol or names one; today Correlation, CrossCorrelation and RankCorrelation with a ComparisonSymbol, because the comparison symbol''s bars are daily; a blank symbol on Week or Month stays valid; no earlier member changed its number or its place in the order). Every D1 result is the same as before the Week / Month extension.'
    - fact: 'TimeFrameNotDaily is a legacy name that was kept on purpose (owner decision O14 = B: a public member is not renamed without an explicit requirement); it now means "the time frame is not one of ScatterMetricTimeFrames.Supported" (M1, M5, M15, M30, H1, H4), for an Indicator and for a Column alike. TimeFrameNotApplicable follows ColumnWithoutValue: a Column that is not a bar value (AllowsTimeFrameChoice is false, for example the market cap) on a time frame other than D1. The enum is never persisted; references are by name only.'
    - fact: 'ScatterMetricRules.DiffersInIdOrContent(a, b) is the one change test (Id order or ContentKey) used by the window (IsModified) and the registry (no write when nothing changed).'
  - subject: ScatterMetricEligibility (static)
    clauses:
    - fact: 'IsEligible(ScreenerCatalogItem): Indicator items (Price included) and Columns that are not text and not in ColumnsWithoutAValue; Criteria are never eligible. IsExcludedColumn(side) answers the same for a stored side configuration. ColumnsWithoutAValue lists the 14 Columns that returned no value for a single-ticker metadata record with every field filled (13 metadata/flag columns measured 2026-10-24, plus cross-sectional RsRating added in WebAiExpansion plan 09); the list is a fact about extraction, not about the data source.'
    - fact: 'AllowsTimeFrameChoice(side) is true for an Indicator (Price included; the two-ticker exception is stated at the end of this fact) and for a Column that names a bar value (Open, High, Low, Close, Volume, Change, Change %; ScreenerValueExtractor.IsCandleValueColumn, public: the one decision of the scatter rules, the Screener tab and, through the same answer, the MCP catalog probe `ScreenerCatalog.ReadsFromBars`; guard test: the two agree for every Column), false for a fundamental Column, a Criteria and null. The registration window enables the time frame box by it and ScatterMetricRules refuses a stored fundamental Column on Week or Month with TimeFrameNotApplicable. An Indicator for which ScreenerComparisonSymbols.NeedsDailyComparisonBars(side) holds (a two-ticker type that needs a comparison symbol or names one) is false too: Day only, and ScatterMetricRules refuses it on Week or Month with TwoTickerNeedsDay; ScreenerComparisonSymbols.IsComparisonSymbolOptional(type) is the one definition of "optional" (ICrossTickerParameter.ComparisonSymbolOptional of the default parameter object, an EXPLICIT interface implementation of CoreCorrelationParameter and CoreCrossCorrelationParameter, never a public property).'
  - subject: IScatterMetricRegistry (StockAnalyzer.Core.Services.Analysis)
    clauses:
    - fact: 'Holds committed state only. Snapshot() returns independent copies in Active order (empty until Loaded completes). Task Loaded (never faults). int TakeLoadDroppedCount() (count of entries the first read dropped, returned once). Task<ScatterMetricRegistryResult> ReplaceAllAsync(IReadOnlyList<ScatterMetricDefinition>) is the only mutator. event EventHandler Changed.'
    - fact: 'ReplaceAllAsync waits for Loaded, then checks: more entries than ScatterMetrics:MaxRegisteredMetrics -> LimitReached; an entry failing ScatterMetricRules.Validate or a repeated Id -> Invalid; the write (AtomicJsonFile.SaveAsync) -> PersistFailed on error with the memory unchanged; otherwise Ok. The same Id order and ContentKeys are Ok without a write or a Changed event. Entries with equal ContentKey are accepted.'
    - fact: 'First read: no file = empty; broken JSON or FormatVersion above 1 = empty and logged, the file is not rewritten; invalid entries are dropped with a warning; entries above the limit are dropped; Changed is raised once when at least one metric was read. Changed is raised outside every lock; a subscriber that attaches after Loaded reads Snapshot itself.'
    - fact: 'Storage: `<Data>/Config/scatter_metrics.json` (PathDiscovery.ResolveConfigPath, like every user state file), `ScatterMetricFile { FormatVersion = 1, Metrics }`. Parameter values lose their CLR types in JSON; ScatterMetricParameterNormalizer re-types them by the property types of the default parameter object on load.'
    - fact: 'Week and Month metrics are stored in the same format: FormatVersion stays 1 and TimeFrame is written as the number of the enum (W1 = 7, MN1 = 8). An entry whose time frame is not supported (for example H1) is dropped alone on the first read and counted by TakeLoadDroppedCount. A build from before the extension accepts D1 only, so it drops every W1 and MN1 entry on its first read, and the next OK of that build writes the list without them. AtomicJsonFile keeps exactly one previous generation, `scatter_metrics.json.bak` (the content before the last save); a second save by the old build replaces it. Recovery is to copy `scatter_metrics.json.bak` over `scatter_metrics.json` before that second save.'
  - subject: IScatterMetricEvaluator.ComputeAsync(tickers, x, y, ct) -> Task<ScatterEvaluationResult>
    clauses:
    - fact: 'ScatterEvaluationResult { Items (ScatterEvaluationItem(Ticker, X, Y), same order and count as tickers, NaN = no value), TotalCount, ValidCount (X and Y finite), FailedCount, XFixedRange, YFixedRange (AxisRange?), MissingComparisonSymbols (IReadOnlyList<string>, init, default empty: the comparison symbols of a Day two-ticker metric for which no daily bars are stored; that metric has no value for any ticker, the evaluation goes on) }. The result has no text: the scatter view model builds the localized status line from the counts (keys Scatter_Status_Evaluated, Scatter_Status_EvaluatedWithFailures, Scatter_Status_NoTickers).'
    - fact: 'An x or y that fails ScatterMetricRules.Validate throws ArgumentException. Per ticker (Parallel.ForEachAsync, ScatterMetrics:MaxParallelism): one IDataService.LoadCandlesAsync(ticker, time frame, count) per time frame of the two metrics. The count of a metric is ScreenerHistoryRequirements.GetRequiredCandleCount, in bars of its own time frame (0 = all history). Two metrics on the same time frame share one load of the larger count (all history when either needs it) and read the very same list; metrics on different time frames load separately, each with its own count, so the value of a D1 metric never depends on a partner on another time frame, and D1 with D1 is exactly the former single daily load. Metadata is read only when a side is a Column. IScreenerValueExtractor.ExtractValueNullable is called for X and Y without an await between them; the extractor fails closed on a time frame other than D1, so a Week or Month metric is read through a copy of its Source whose TimeFrame is D1, made once per call, over the bars of its own time frame (the metric keeps W1 or MN1). The evaluator never aggregates bars. The decimal to double conversion happens once, in the evaluator. A metric whose time frame has no candles for a ticker (no file) is NaN and not a failure; a ticker with no candles on either time frame is skipped before the metadata read; any other exception is a Warning log, NaN for both values and FailedCount + 1; cancellation propagates. The status text names no time frame.'
    - fact: 'Comparison symbols (two-ticker metrics): the sources of the metrics whose TimeFrame is D1 go to ScreenerComparisonSymbols.Inspect(IEnumerable<ScreenerIndicatorSideConfig>) (the same judgement as for a Screener condition); when it names a symbol, ONE ScreenerSecondaryCandles.LoadForSpellingsAsync(dataService, spellings, D1, count, ct) runs per ComputeAsync call, after the empty-ticker return and before the ticker loop, never cached between calls; count is the larger RequiredCount of the two Day metrics (0 = all history when either asks for it, the rule of the shared load); two spellings of one instrument (7203.T and 7203-T) share one load. The 4-argument ExtractValueNullable(source, candles, metadata, secondary) is called only for a metric whose original TimeFrame is D1 and for which NeedsDailyComparisonBars holds; every other call stays the 3-argument call, so a Week or Month metric never receives daily comparison bars (the weekly stamp date would be matched against daily bars and give a wrong value silently; ScatterMetricRules refuses such a metric first and this is the second guard) and a metric that does not compare two symbols is unchanged. A group without stored bars is listed in MissingComparisonSymbols (one spelling per instrument, upper case, first-seen order). A failure of the shared load propagates out of ComputeAsync (the per-ticker catch does not cover it); the scatter view model catches it and shows Scatter_Status_EvaluationFailed. The status line appends Scatter_Status_ComparisonSymbolMissing when MissingComparisonSymbols is not empty. Pinned by ScatterMetricEvaluatorTests and ScreenerComparisonSymbolsInspectTests.'
  - subject: Week and Month data read by the scatter (facts measured 2026-10-22, 127 tickers)
    clauses:
    - fact: 'Source of the bars: Day = Data/Daily, Week = Data/Weekly, Month = Data/Monthly Parquet files (canonical 6 columns that every time frame has: date, open, high, low, close as Float32, volume as Int64; SMA_20 and RSI_14 removed; the Daily file may also hold the 3 provider columns adj_close, dividends, stock_splits as Float64, which this reader never reads, and a 6-column Daily file stays valid - the rule owner is SA_PYTHON_IPC.md, id sa_python_ipc_0006; the Weekly and Monthly files hold exactly the 6), through ParquetDataService (decimal conversion with Convert.ToDecimal). The Weekly and Monthly files are made authoritatively by C# TimeFrameParquetGenerator (ITimeFrameParquetGenerator, invoked via PythonService.RunUpdatePipelineAsync right after daily sync); the prediction monitoring reads the same Weekly and Monthly files through ParquetDataService (MonitoringTimeframes, ParquetMonitoringObservationTests).'
    - fact: 'The date of a Week bar is the Monday that opens its window and the date of a Month bar is the 1st of the month; the chart aggregation (`TimeFrameAggregator.AggregateToPeriodStart`) dates a period by the same period start; the legacy `TimeFrameAggregator.Aggregate` dated it by the first trading day, and the measurement below was made against that legacy aggregation (the opt-in test ScatterTimeFrameMeasurementTests now compares with `AggregateToPeriodStart`, where the date difference is expected to be 0; the figures were not repeated), where only the date differed: Open, High, Low, Close and Volume of every period common to both are identical (0 mismatches in 152,594 weekly and 35,173 monthly periods over 127 tickers, the gate M-2 of the plan, pinned by the opt-in test ScatterTimeFrameMeasurementTests). Incomplete trailing periods are handled via TimeFrameAggregator.IsPartialPeriod and the optional includePartialBar parameter in ParquetDataService.LoadCandlesAsync.'
    - fact: 'Freshness has no read-side guard and none is wanted (owner decision 2026-10-24; earlier OP-1 = A): a time-series Sync of a ticker regenerates its Weekly and Monthly files, the user decides when to sync, and the Ticker tab column LastUpdate shows the last update. The write side is authoritatively guarded: TimeFrameParquetGenerator writes unique temp files, reads them back and verifies against daily bars with relative+absolute tolerance, and performs atomic replacement with .bak rollback and retry. A failed generation (failed tickers or an exception) after the daily update makes the sync end in Error with a message that names the failed count and says the daily data were updated (PythonService.GenerateTimeFramesAsync, owner decision 2026-10-31); a user cancellation is not a failure.'
    - fact: 'Duplicate legacy names: the Weekly and Monthly folders hold 7203.T, 7267.T and 8306.T (made 2026-06-06) next to the hyphen names of the daily folder, and the daily folder holds 5334.T. ParquetDataService.ResolveFilePath tries the symbol exactly as written first, then the variant with or without the leading caret, then the dot / hyphen variants, so a symbol written with a dot reads the legacy file. The code does not handle this (owner decision OP-2); cleaning the data folders is the remedy.'
    - fact: 'Equal to the chart only for equal history: the value of a metric is computed over the rows requested for it (at least 500 or the Screener requirement), the chart over the rows it loaded. Measured difference between the 500-row and the whole-file value: RSI(14) on Week up to 0.42 points (1.1 percent relative) for one ticker, medians at rounding level, Month at rounding level; a Month SMA(200) has a value for only 53 of 127 tickers because most Month files have fewer than 200 rows.'
    - fact: 'Units of annualized indicators are unchanged (owner decision O20 = A, formulas untouched): HistoricalVolatility always multiplies by the square root of 252 and RollingAlpha uses AnnualizationFactor (default 252) whatever the time frame, so on Week or Month the word annual does not hold. A Scatter value equals the chart value of the same indicator on the same time frame by definition, not a yearly figure.'
  - subject: ScatterAxisRangeResolver (static)
    clauses:
    - fact: 'TryResolve(definition, catalogProvider, indicatorFactory, out AxisRange): true only for an Indicator (not Price) whose default settings have both MinValue and MaxValue with Min < Max and whose output is not in OutputsOutsideTheirRange. MinValue / MaxValue of CoreIndicatorSettings is the single source of the fixed range; the user changing parameters does not change it.'
    - fact: 'OutputsOutsideTheirRange holds the 16 output pairs whose values leave the default [Min, Max] (Autocorrelation DominantPeriod and RawPeriod, CrossCorrelation OptimalLag, GranvilleBuySignal RuleCode, GranvilleLaw MA, GranvilleSellSignal RuleCode, IFFTInstantaneousPhase PhaseAngle / PhaseDelta / LocalPeriod / PhaseStability, PolarPhase PolarPhaseAngle / PhaseStability, SSAAnomaly ZScore, SSASNR SignalPurity, JarqueBera JBStatistic, LjungBoxQ QStatistic): those pairs get an automatic axis (owner decision F-27 = A, 2026-10-21; completed with IFFTInstantaneousPhase.PhaseStability and SSAAnomaly.ZScore by owner decision 2026-10-22, option (b), plus statistical tests and ChartPatterns56 Granville RuleCode outputs). The table is one definition for every time frame: TryResolve has no time-frame input, so a metric on D1, W1 or MN1 gets the same fixed range or the same automatic axis. The range is a chart display range of the whole indicator, not a mathematical bound. The test T-FR1 (OnWeeklyAndMonthlySeries_EveryOutputOutsideItsRange_IsInTheTable) pins that no fixed-range indicator leaves its range on a Week or Month series except through the table.'
  - subject: ScatterDataset fixed ranges
    clauses:
    - fact: 'ScatterDataset.XFixedRange / YFixedRange (AxisRange?) are set from the evaluation result. A fixed axis is exactly [Min, Max] (no padding, no outlier suppression), always linear (log is disabled), points outside are not drawn and are counted in the status text; the statistics still include them.'
  - subject: Settings
    value: 'ScatterMetrics section (ScatterMetricSettings; bands in ScatterMetricLimits, checked by ScatterMetricSettingsValidator at startup): MaxRegisteredMetrics 32 (hard 1 to 128, standard 1 to 32), MaxOffset 500 (the Screener band 0 to 2500 / 0 to 500), MaxParallelism 10 (1 to 64 / 1 to 16), InputDebounceMilliseconds 300 (0 to 2000 / 100 to 1000). IStockAnalyzerSettings exposes them as ScatterMaxRegisteredMetrics, ScatterMaxMetricOffset, ScatterMaxParallelism, ScatterInputDebounceMilliseconds.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/ScatterMetricRegistryTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/ScatterMetricEvaluatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/ScatterMetricRulesTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/ScatterMetricEligibilityTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/ScatterMetricColumnAvailabilityTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/ScatterMetricParameterRoundTripTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/ScatterAxisRangeResolverTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/ScatterMetricTimeFramesTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/ScatterMetricDefinitionTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/ScatterTimeFrameMeasurementTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Models/ScatterMetricSettingsValidatorTests.cs'
```

### ScatterCoordinateTransform API Contract

```yaml
id: api_specification_0207
kind: api
scope: 29. Scatter Analysis & Uniform Grid Heatmap Engine / ScatterCoordinateTransform
definition:
  items:
  - subject: Type
    value: '`public class ScatterCoordinateTransform` (`StockAnalyzer.Avalonia.Drawing`)'
  - subject: Purpose
    value: High-performance coordinate transformation mapping financial metric values (X, Y) to Avalonia DIP / Skia pixel coordinates.
  - subject: Key Members
    items:
    - subject: ValueToScreen(double xVal, double yVal) -> Point
      value: Maps (xVal, yVal) to canvas coordinates with Y-axis inversion (higher values at top).
    - subject: ScreenToValue(Point pt) -> (double X, double Y)
      value: Maps pixel coordinates back to metric data space for hover hit-testing and nearest-point search.
verification:
- 'Tests/StockAnalyzer.Tests/Drawing/ScatterCoordinateTransformTests.cs'
```

### IHeatmapReturnProvider & Heatmap Return Pipeline

```yaml
id: api_specification_0211
kind: api
scope: 29. Scatter Analysis & Uniform Grid Heatmap Engine / IHeatmapReturnProvider
definition:
  items:
  - subject: Types
    items:
    - subject: IHeatmapReturnProvider (StockAnalyzer.Core.Services.Analysis)
      value: 'Asynchronous abstraction for retrieving multi-ticker 1-day returns for the uniform grid heatmap, completely decoupled from the registered scatter metrics: `ComputeAsync(IReadOnlyList<string> tickers, int offset, CancellationToken ct = default) -> Task<HeatmapReturnResult>`.'
    - subject: DuckDbHeatmapReturnProvider (StockAnalyzer.Core.Services.Analysis)
      value: 'Production DuckDB provider querying Daily Parquet files. Executes SQL aggregation under process-wide semaphore lock `DuckDbHeatmapReturnBatch` (1 worker at a time). Uses `DuckDbSymbolSql.SymbolFromFilenameExpression` for symbol parsing. Falls back to `SyntheticHeatmapReturnProvider` on database failure.'
    - subject: SyntheticHeatmapReturnProvider (StockAnalyzer.Core.Services.Analysis)
      value: 'In-memory test and fallback provider. At offset = 0, returns a deterministic pseudo-random 1-bar return per ticker generated inside the provider (`GetStableHash32`, the 32-bit FNV-1a hash over the low and high byte of each UTF-16 unit; return = (hash % 1000) / 1000 * 0.16 - 0.08, so -0.08 to +0.08); at offset > 0, returns null TargetDate and NaN returns. The values are pinned by SyntheticHeatmapReturnProviderTests.'
    - subject: HeatmapReturnResult (StockAnalyzer.Core.Models.Analysis)
      value: 'Immutable result DTO: `(IReadOnlyList<UniformHeatmapItem> Items, DateOnly? TargetDate, bool IsLiveMarketData, string ProviderId, string StatusMessage)`. Exposes `HeatmapReturnResult.Empty` static sentinel.'
    - subject: HeatmapOffsetLimits (StockAnalyzer.Core.Models.Analysis)
      value: 'Code contract bounds for trading day offset: `Min = 0` (latest trading date), `Max = 9999`. Pure `Math.Clamp(value, Min, Max)` enforcement.'
  - subject: Semantics (Decision D-1 Option A)
    clauses:
    - fact: 'Single Target Date: Evaluated as the (offset + 1)-th most recent distinct trading date across the union of daily bars for all requested tickers.'
    - fact: 'Missing Ticker Bar: If a ticker lacks a bar on the target date, or if prev_close is null or <= 0, its return is NaN (hatched "—" tile).'
    - fact: 'Offset Beyond History: If offset exceeds the available union calendar dates, TargetDate is null and all ticker returns are NaN.'
verification:
- 'Tests/StockAnalyzer.Tests/Services/HeatmapReturnProviderTests.cs'
- 'Tests/StockAnalyzer.Tests/Services/SyntheticHeatmapReturnProviderTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Views/ScatterPlotViewHeatmapToolbarTests.cs'
```

### HeatmapColorMapper & HeatmapPalette Settings Contract

```yaml
id: api_specification_0212
kind: api
scope: 29. Scatter Analysis & Uniform Grid Heatmap Engine / HeatmapColorMapper & HeatmapPalette
definition:
  items:
  - subject: Types
    items:
    - subject: HeatmapColorMapper (StockAnalyzer.Core.Models.Analysis)
      value: 'Pure, static, allocation-free classification engine for heatmap tiles: `ResolveThresholdRatio(double thresholdPercent, double multiplier) -> double` and `Classify(double returnRatio, double thresholdRatio, int stepCount) -> HeatmapColorSample`.'
    - subject: HeatmapColorSample & HeatmapColorKind (StockAnalyzer.Core.Models.Analysis)
      value: '`readonly record struct HeatmapColorSample(HeatmapColorKind Kind, double Factor)` where `HeatmapColorKind` is `NoData`, `Neutral`, `Up`, or `Down`. Factor in [0, 1] represents color intensity.'
    - subject: HeatmapPalette (StockAnalyzer.Core.Models.Analysis)
      value: 'Immutable palette record: `(IndicatorColor Up, IndicatorColor Neutral, IndicatorColor Down, double ThresholdRatio, int StepCount, double FontSize, IndicatorColor TextColor, HeatmapTextAlignment TextAlignment)`. Built via `HeatmapPalette.Default` or `HeatmapPalette.FromSettings(GlobalChartSettings)`.'
    - subject: HeatmapTextAlignment (StockAnalyzer.Core.Models.Analysis)
      value: 'Horizontal text alignment enum for heatmap tiles: `Left`, `Center`, `Right`.'
    - subject: OklabColor (StockAnalyzer.Core.Models.Analysis, HeatmapColorSpace.cs)
      value: '`readonly record struct OklabColor(double L, double A, double B)` (Ottosson 2020) with `FromRgb`, `FromIndicatorColor`, `Lerp`, `DeltaE` and `ToIndicatorColorInGamut(byte alpha = 255)`. Platform-agnostic; the only Oklab definition.'
    - subject: HeatmapColorRamp (StockAnalyzer.Core.Models.Analysis, HeatmapColorSpace.cs)
      value: 'Static: `OnsetAnchorFraction = 0.20`, `LutEntryCount = 513`, `InterpolateStep(neutral, peak, factor) -> IndicatorColor` and `BuildLut(neutral, peak, Span<IndicatorColor> destination)` (destination length must equal `LutEntryCount`; no heap allocation).'
    - subject: WcagColorContrast (StockAnalyzer.Core.Models.Analysis, HeatmapColorSpace.cs)
      value: 'Static: `MinimumAaNormalTextRatio = 4.5`, `DarkContrastFallback = #FF050608`, `LightContrastFallback = #FFFFFFFF`, `RelativeLuminance`, `ContrastRatio` and `ResolveAccessibleTextColor(background, preferredText, minimumRatio) -> (TextColor, IsLightTextOnDarkerBackground)`.'
  - subject: Classification Rules (Evaluated In Strict Order)
    items:
    - subject: 1. NaN -> NoData
      value: '`double.IsNaN(returnRatio)` yields `(HeatmapColorKind.NoData, 0.0)`.'
    - subject: 2. Zero Separation (Pre-gradient)
      value: 'If `Math.Abs(returnRatio) < NeutralBandRatio` (named const `0.00005` = 0.005%, matching `0.00%` display format), returns `(HeatmapColorKind.Neutral, 0.0)` immediately. The boundary `0.00005` itself is not neutral.'
    - subject: 3. Normalized Move & Direction
      value: '`r = Math.Min(Math.Abs(returnRatio), thresholdRatio) / thresholdRatio` (clamps +/- infinity to 1.0). Direction by sign: `Up` if `returnRatio > 0` else `Down`.'
    - subject: 4. Stepped Quantisation
      value: 'If `stepCount <= 0` (continuous gradient), `Factor = r`. Otherwise `level = Math.Clamp((int)Math.Ceiling(r * stepCount - 1e-9), 1, stepCount)` and `Factor = stepCount > 1 ? (level - 1) / (double)(stepCount - 1) : 0.0` (Level 1 maps to Factor 0.0, Level N maps to Factor 1.0; Factor 0.0 is the first coloured level and is not the Neutral colour, see Oklab Interpolation).'
    - subject: 5. Oklab Interpolation
      items:
      - subject: Ramp definition
        value: '`UniformHeatmapControl.GetPaletteColor` returns the Neutral colour for Neutral, and for Up or Down the colour at ramp position `t = 0.20 + 0.80 * Factor` between Neutral (t = 0) and the configured Up or Down colour (t = 1, the peak at the threshold), interpolated linearly in Oklab (`HeatmapColorRamp`, `OnsetAnchorFraction = 0.20`). The ramp is cached as a 513-entry LUT per palette instance (index `round(Factor * 512)`).'
      - subject: Single step
        value: 'With `StepCount == 1` every Up or Down tile uses `Factor = 1.0` (the full configured colour); `HeatmapColorMapper.Classify` still returns 0.0.'
      - subject: Gamut mapping
        value: 'An interpolated colour outside the sRGB cube is mapped back by scaling chroma toward `(L, 0, 0)` (16-step binary search) so lightness and hue are kept; in-gamut colours are encoded directly. Non-finite input or `L <= 0` gives black and `L >= 1` gives white.'
      - subject: Tile ink
        value: '`GetPaletteRenderColors` returns the tile fill, the ink and a shadow flag. The ink is `HeatmapPalette.TextColor` when its WCAG 2.1 contrast ratio against the tile is at least 4.5; otherwise the better of `#FF050608` and `#FFFFFFFF`. The text shadow is drawn only for light ink on a darker tile. The same rule covers the Neutral tile and the NoData tile.'
  - subject: GlobalChartSettings & Scatter Analysis Settings Page
    items:
    - subject: Settings Fields
      value: '`ScatterHeatmapUpColor` (default `#FF00704A`, the peak colour at +threshold), `ScatterHeatmapNeutralColor` (default `#FF2B2F3A`), `ScatterHeatmapDownColor` (default `#FFB23510`, the peak colour at -threshold), `ScatterHeatmapThresholdPercent` (default 5.0, range [0.1, 100.0], step 0.5), `ScatterHeatmapMultiplier` (default 1.0, range [0.1, 10.0], step 0.1), `ScatterHeatmapStepCount` (default 10, range [0, 50], 0 = continuous), `ScatterHeatmapFontSize` (default 16.0, range [8.0, 32.0], step 1.0), `ScatterHeatmapTextColor` (default `#FFE0E0E0`, Main Text), `ScatterHeatmapTextAlignment` (default `Center`).'
    - subject: Former Default Palette Migration
      value: '`GlobalChartSettings.Validate()` replaces the three colours by the current defaults only when all three equal one former default palette (`#00C853`/`#2B2F3A`/`#D50000` or `#0062A8`/`#2B2F3A`/`#B23510`; 6 or 8 digit hex, case-insensitive; frozen `ChartSettingsConstants.LegacyScatterHeatmap*`). A palette that differs in any colour is kept. A user who deliberately picks a former default palette is replaced on the next load.'
    - subject: Effective Threshold Formula
      value: '`ResolveThresholdRatio = Math.Clamp(thresholdPercent / 100.0 * multiplier, 0.001, 1.0)` with fallback to 0.05 (5%) on non-finite input.'
    - subject: Navigation & Page Lifecycle
      value: 'Settings category "Scatter Analysis" (`SettingsConstants.Keys.ScatterAnalysis`, title key `Tab_ScatterAnalysis`, icon `SettingsChartIcon`) listed directly below Seasonality Chart and above Chart. Implemented by `ScatterAnalysisSettingsViewModel` (inheriting `BaseChartSettingsViewModel`, Rx-debounced preview, Save/Revert/ResetToDefault) and `ScatterAnalysisSettingsView.axaml` (2-column card layout with ColorPicker and NumericUpDown).'
    - subject: Render-Thread Safety Rule
      value: '`UniformHeatmapControl.Render` snapshots the immutable `HeatmapPalette` on the UI thread and passes it into `UniformHeatmapDrawOperation`. `RenderSkia` reads zero `StyledProperty` values on the compositor thread.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Models/HeatmapColorMapperTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Models/HeatmapColorSpaceTests.cs'
- 'Tests/StockAnalyzer.Tests/Drawing/UniformHeatmapColormapTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Views/Controls/ScatterPlotRenderThreadingTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/Dialogs/ScatterAnalysisSettingsViewModelTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Views/Dialogs/ScatterAnalysisSettingsViewTests.cs'
```



## 30. Stored Period Proposal (pre-filled start and end dates)

```yaml
id: api_specification_0208
kind: api
scope: 30. Stored Period Proposal / IStoredPeriodAdvisor, StoredPeriodAdvisor, StoredPeriodMath, StoredPeriodLimits
definition:
  items:
  - subject: Purpose
    value: Proposes the pre-filled start and end date of the Training Wizard, the RL window and the Portfolio RL window from the stored bar dates. Writes no file and creates no directory (resolves paths via `PathDiscovery.ResolveDataPathWithoutCreating`); only the `date` column is read (`RlLocalParquetSession.ReadDates`, the single definition behind `RlLocalParquetReader.ReadDates`), never a price; the files are read one after another over one shared in-memory DuckDB connection, and a file that cannot be read is skipped.
  - subject: Types
    items:
    - subject: IStoredPeriodAdvisor (StockAnalyzer.Core.Services.StoredPeriod)
      value: 'ProposeForRlAsync(symbol, requiredBars, endBoundInclusive, ct, folders = null) (daily folder + metadata, equity only, final bars only; accepts optional RlLocalSourceFolders), LatestFinalizedDateAsync(symbols, ct, folders = null) -> DateOnly? (newest final date, null for no usable symbol or more symbols than the cap), ProposeForTrainingAsync(symbols, timeframe, requiredBars, endBoundInclusive, ct) (configured folder of the timeframe, every stored bar counts), ReadSymbolBarsForTrainingAsync(symbols, timeframe, requiredBars, start, end, ct) -> IReadOnlyList<SymbolBarInfo> (the stored bars of each symbol against the period; interface default member returns an empty list; one shared connection; an empty list also for more symbols than the symbol cap of StoredPeriodLimits or requiredBars <= 0; a symbol without a stored file or with an unreadable file is skipped).'
    - subject: StoredPeriodProposal / StoredPeriodStatus (StockAnalyzer.Core.Models.StoredPeriod)
      value: 'Status (Found, InsufficientHistory, NoData, TooMany, NoProposal), Start, Latest, RequiredBars, AvailableBars, ShortSymbols.'
    - subject: SymbolBarInfo / StoredPeriodBarCounts (StockAnalyzer.Core.Models.StoredPeriod / Services.StoredPeriod)
      value: 'SymbolBarInfo(Symbol, BarsInRange = bars with start <= date <= end, BarsUpToEnd = bars with date <= end, RequiredStart = date of the required-th bar counted back from the last bar on or before the end (null below the requirement), BarsFromMinimumStart = bars from the earliest RequiredStart over all symbols). StoredPeriodBarCounts is the pure arithmetic over sorted date arrays (Count, Build); no I/O.'
    - subject: TrainingDataSufficiency (StockAnalyzer.Core.Services)
      value: 'Pure verdict over SymbolBarInfo for the Training Wizard warnings. EstimateSamples(bars, window, horizon, maxLag, splits, retained): S = max(0, bars - window - horizon + 1 - maxLag); retained (composed features or fixed z-score) E = S, otherwise E = splits x floor(S / (splits + 1)). The estimate is an UPPER BOUND of the samples the trainer counts (proved against the real Python functions by Tests/TrainingPopulationParity.json; at most 24% above near the minimum bar count). Evaluate(infos, requiredBars, window, horizon, maxLag, splits, retained, sampleCap) -> TrainingSufficiencyResult(ShortSymbols, Unreachable, MinimumStart, OverLimit = total estimate strictly above the cap, TotalEstimate, TotalAtMinimumStart, EstimateAtRequiredBars, MaxTickers = cap / estimate at the required bars, TickerCount).'
    - subject: StoredPeriodMath.Propose(calendars, requiredBars)
      value: Pure arithmetic over already finalized calendars; no I/O and no clock.
    - subject: StoredPeriodLimits / StoredPeriodTiming (StockAnalyzer.Core.Models.Settings)
      value: 'Symbol cap (hard band [1, 20000], standard 10,000: every symbol of a large ticker table fits; owner decision 2026-10-14) and the debounce (400 ms). Code contracts, not settings. Measured on the real Data/Daily files copied under distinct names (median of three, warm cache): one connection per file 8 to 9 ms per file (7,086 files 63.6 s); one shared connection about 1.3 ms per file (200 files 0.27 s, 1,000 files 1.48 s, 3,000 files 4.50 s, 7,086 files 9.24 s). The work runs in the background and any input change cancels it; a symbol without a stored file costs a file-name probe only.'
    - subject: MarketDataSettings default folders (StockAnalyzer.Core.Models)
      value: 'DefaultWeeklyDataPath = "Data/Weekly" and DefaultMonthlyDataPath = "Data/Monthly" join DefaultDailyDataPath and DefaultMetadataDataPath as the default-path constants; the WeeklyDataPath / MonthlyDataPath property initializers use them (values unchanged), and the Training Wizard family of the proposal resolves its folder from them. DefaultTickerListPath = "StockAnalyzer.Python/tickers.json" and SmartScreenerSettings.DefaultScreeningDataPath = "Data/Screening/latest_screening_data.json" provide SSoT path defaults.'
    - subject: Fresh-install Data layout and default ticker list (StockAnalyzer.Core.Common / FreshInstallLayout.targets)
      value: 'DataDirectoryLayout defines the 38 persistent relative directories under Data/ and EnsureAllDirectories (invoked in App.axaml.cs only when dataStorage.IsWritable is true; StockAnalyzer.McpServer and read-only startup perform zero directory creation). TickerListDefaults holds the shared immutable default ticker list ["^GSPC"] used by ParquetMarketDataProvider (only when tickers.json does not exist and storage is writable, never overwriting existing files) and update_daily.py (in-memory fallback when tickers.json is missing). StockAnalyzer.Core/FreshInstallLayout.targets provisions all 38 Data/ folders (and appsettings.json) in build/publish outputs while explicitly excluding StockAnalyzer.Python/tickers.json so overwrite upgrades preserve user ticker lists; StockAnalyzer.Python/tickers.example.json ships as the reference template.'
    - subject: RlLocalParquetSession (StockAnalyzer.Core.Services.ReinforcementLearning, internal)
      value: 'One open in-memory DuckDB connection (threads and memory limit as in the single-file reader) with ReadDates(path, endExclusive, ct) and ReadMetadata(path); RlLocalParquetReader.ReadDates opens one session per call, so its behaviour is unchanged. A file that fails throws from that call only; the session stays usable. Not thread-safe. RlLocalParquetReader.CurrencyKey / QuoteTypeKey / ExchangeTimezoneKey / EquityQuoteType / MetadataFileSuffix (internal constants) name the three metadata columns, the equity quote type and the metadata file suffix for the new readers; ReadMetadata(DuckDBConnection, path) is the one definition of the metadata read.'
  - subject: Definitions
    items:
    - subject: Finalized dates
      value: 'RL / Portfolio RL family: stored daily dates before the exchange date of now (time zone of the symbol, injected TimeProvider) and not after the optional inclusive end bound; a symbol without equity metadata or with an unreadable file is skipped. A bar that is not final is dropped; the symbol stays. Training Wizard family: every stored date of the timeframe folder not after the end bound.'
    - subject: Latest and Start
      value: 'Latest = newest finalized date over the usable symbols. Per symbol with at least N dates: start = its N-th date from the end (exactly N bars in [start, last]); a shorter symbol starts at its first date and is short. Start = the earliest per-symbol start (a symbol that stopped trading early is included).'
    - subject: Status order
      value: 'TooMany (symbol count above the cap, before any file is read), NoProposal (N not positive, or Latest = DateOnly.MaxValue), NoData, InsufficientHistory (any short symbol), Found. ShortSymbols are ordered by their bar count, then by ordinal name; AvailableBars = bars of the first short symbol, else the smallest count.'
    - subject: Required bars N
      value: 'Never a literal: Training Wizard = WalkForwardDataRequirement.MinimumRawBarsForTraining with the current inputs; RL = RlPanelCatalogBuilder.MinimumCalendarLength(mode). The single-symbol RL catalog is feasible exactly from MinimumCalendarLength (Standard 5,118; ShortHistory 1,278) and for every larger length (cross-check test).'
    - subject: Equality
      value: StoredPeriodProposal compares ShortSymbols element by element (value equality), not by list reference.
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/StoredPeriodTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/StoredPeriodBarCountsTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/TrainingDataSufficiencyTests.cs'
```


## 31. Screener Evaluation Contract (condition values, missing data, history, text conditions)

```yaml
id: api_specification_0210
kind: api
scope: 31. Screener Evaluation Contract / ScreenerValueExtractor, ScreenerIndicatorEntry, ScreenerHistoryRequirements, ScreenerService, ScreenerTextFields
definition:
  items:
  - subject: Purpose
    value: 'States what the Screener computes for one symbol and one condition after the review work of 2026-10-16 (tasks T1 to T12 of the Screener Web-AI review). Every rule below is what the code does; the tests in the verification list pin it.'
  - subject: Evaluation frame
    items:
    - subject: Side frame
      value: 'The frame is a property of each condition SIDE (`ScreenerIndicatorSideConfig.TimeFrame`, with its own `Offset` counted in bars of that frame); the scan has no frame of its own (the tab-wide Source choice was removed). A side READS BARS, and so has a frame, when it is an Indicator (Price included), a Criteria, or a Column that names a bar value (`ScreenerValueExtractor.IsCandleValueColumn`: Open, High, Low, Close, Volume, Change, Change %); a fundamental Column (and the current-snapshot `RS Rating` column and the relative columns) has none and reads D1 (`ScreenerSideFrames.ReadsBars` / `FrameOf` / `Collect` / `UsesNonDailyBars`, the one definition behind loading, scan routing and template routing). The Screener tab offers Day, Week and Month on each side (`IndicatorRegistrationViewModel.UseSideTimeFrames(DataServiceTimeFrames.Supported)`, the single definition, `Enum_TimeFrame_*` names; default Day). The Ticker Dashboard offers the same frames and evaluates them (api_specification_0234).'
    - subject: Scan routing
      value: 'A condition in which no enabled side reads a frame other than D1 is the plain scan, unchanged: `IScreenerService.ScreenAsync(symbols, condition, TimeFrame.D1, ...)` over one list of daily candles per symbol (a service that implements only that member keeps working). Any other condition calls `IScreenerService.ScreenWithSideFramesAsync(symbols, condition, new ScreenerBarSelection(asOf, CompleteBarsOnly), progress, ct)` (default interface member: `NotSupportedException`). Inside it: a frame outside `DataServiceTimeFrames.Supported` is refused with `ArgumentOutOfRangeException` before anything is read; `EnforceConditionContract` (Offset limit, tree validation; shared with `ScreenAsync`) runs first; a condition whose only frame is D1 and whose selection has no date is routed to the plain scan; otherwise one `IScreenerBarSet` is built per symbol (`ScreenerBarsDataService.LoadBarSetAsync`) and `condition.IsMetOnBarsAsync(barSet, metadata)` evaluates each side on the list of its own frame (`ScreenerIndicatorEntry.IsMetOnBars`, `ScreenerConditionTreeEvaluator.EvaluateOnBars`: the same fold as the daily evaluation). The tab (`ScreenerViewModel.ScanAsync`) and the MCP `sa_run_screener` (sa_ai_integration_0010) both call it.'
    - subject: Bars of a Week or Month side
      value: 'The weekly or monthly bars are built from the stored DAILY history the way the chart builds them (`AsOfCandleWindow` and `TimeFrameAggregator.AggregateToPeriodStart`; a bar is dated by the start of its period, the Monday or the 1st), in this order: cut the daily list at the as-of date (when there is one), aggregate, apply the partial-period rule of the frame, truncate to `ScreenerHistoryRequirements.GetRequiredCandleCount(condition)` bars (the D1 list is cut to the same count, so a daily side gives the answer of the plain scan). They are NOT read from the stored weekly or monthly files that `ParquetDataService` serves for `ScreenAsync(..., W1, ...)`. `ScreenerBarSelection.CompleteBarsOnly` (check box "Complete bars only", default `ScreenerBarSelection.DefaultCompleteBarsOnly` = true, which the MCP argument shares, tab-wide, not saved) leaves out a last period that has not ended: a period is partial when `TimeFrameAggregator.IsPartialPeriod(lastBarTimestamp, frame, reference date)` where the reference date is `TimeFrameAggregator.ReferenceDate(last stored daily timestamp of that symbol, as-of date)` (the as-of date, never later than the last stored daily date; that date when there is no as-of date; the one definition shared with sa_get_candles and sa_calculate_indicators); false evaluates it. There is no look-ahead: a single point is evaluated per symbol and no bar of any frame holds a day after the as-of date. The tab has no as-of date (`AsOfDate` is null). The one definition of these bars is `ScreenerBarsDataService` (the rule is shared by `LoadCandlesAsync` and `LoadBarSetAsync` through `ApplyPartialPeriodRule`); the MCP `sa_run_screener` uses the same.'
    - subject: Answer
      value: '`ScreenWithSideFramesAsync` returns `ScreenerSideFramesResult(Matched, SymbolsWithoutDailyBars, Frames)`: the matches in input order, the scanned symbols with no daily bar in the selection (not evaluated), and one `ScreenerFrameReport(Frame, SymbolsWithoutBars, PartialLastBarPeriodStarts, SkippedPartialBarCount)` per weekly or monthly frame the condition reads (empty for a daily-only condition), restricted to the scanned symbols (`ScreenerBarsDataService.ToSideFramesResult`). A symbol whose list in a frame is empty gets no value for the sides on that frame (the entry is false; the latest bar is never substituted). The status line appends the `Screener_Scan_FrameNote*` texts per frame. `ScreenOnBarsAsync` / `ScreenerBarsResult` (one frame for the whole scan) remain for the MCP scan on the tool-level frame. The types live in `StockAnalyzer.Core.Services.Screener`, `AsOfCandleWindow` in `StockAnalyzer.Core.Services` (`Build`, whose two halves `CutAt` and `BuildFromCut` let `LoadBarSetAsync` cut the daily history once per symbol and build each frame from that cut; the read-only gateway depends on them, not the other way round). A service that does not implement `ScreenWithSideFramesAsync`, `ScreenOnBarsAsync` or `LoadScreenerBarsAsync` throws `NotSupportedException` (default interface members); the scan then ends with the existing "Error:" status and never scans other bars.'
    - subject: Result columns
      value: 'The columns of the registered conditions read the bars the scan evaluated: the header is `ScreenerIndicatorSideConfig.GetColumnHeaderTitle()` (it carries " [W1]" or " [MN1]"; `FrameLabel` is the one definition), the member key is `Indicator_{index}_{header}`, so the same indicator on two frames is two columns. A side on D1 reads the daily list as before. A side on W1 or MN1 (and a Criteria on it) reads `IScreenerService.LoadScreenerBarsAsync(symbol, frame, selection, count, ct)` once per symbol and frame (cached for the symbol), through a copy of the side with `TimeFrame = D1` (the list is already of that frame). A Column that names a bar value is evaluated on the bars of its side''s frame (offset included), except the D1 form, which keeps the daily snapshot and ignores the Offset (existing behaviour); a fundamental Column keeps the stored value and an unmarked title (a frame stored by an older entry is ignored: `ColumnTitle` strips the label). Open, High, Low, Close, Volume, Change and Change % of the list are always the latest DAILY snapshot (owner decision 2026-10-29), so a value of the list never changes its unit with the side frame.'
    - subject: Extractor
      value: '`ScreenerValueExtractor.ExtractValueNullable(config, candles, metadata, secondary)` is unchanged: an indicator side whose own frame is not D1 is MISSING (fail-closed, logged; pinned by `ScreenerSprint1Tests`). `ExtractValueNullableOnSideFrame(config, candlesOfSideFrame, metadata, secondary)` is the entry point for a list that is already of the side''s frame (the daily-only rule is not applied) and returns MISSING with a logged fault for AnchoredVWAP on a frame other than D1 (its anchor is a day, owner default Q-2) and for an indicator that compares two symbols on a frame other than D1 (the comparison symbol''s bars are daily, owner decision D-e). `ScreenerComparison.Compare(op, left, right)` is the shared six-operator comparison of the new evaluation.'
    - subject: Saved templates
      value: '`ScreenerIndicatorTemplate.CurrentSchemaVersion` is 2 (a new template is written as 2). When a file with `SchemaVersion` < 2 is read and ANY of its entries (enabled or not) has a bar-reading side on a frame other than D1 (`ScreenerSideFrames.UsesNonDailyBars(entry)`), the WHOLE template is discarded (owner decision Q-1, 2026-10-29): `TemplateBase.IsDiscardedLegacy` is true (set in `IJsonOnDeserialized.OnDeserialized`) and the readers `TemplateService.GetAsync` / `GetAllAsync` and `ReadOnlyTemplateFolder` (MCP: counted as an unreadable file, not found by id) skip it with a warning log; the file on disk is never changed or deleted. Any other v1 template is read as v2. A file without a schema number reads as current. The Tickers-tab template filter runs a template whose enabled entries read a frame other than D1 through `IScreenerTemplateEvaluator.EvaluateWithSideFramesAsync` (the same fold as `EvaluateAsync`, each entry through `ScreenWithSideFramesAsync`; `EvaluateWithSideFramesReportAsync` returns the merged per-frame reports) with `ScreenerBarSelection(null, ScreenerBarSelection.DefaultCompleteBarsOnly)`: the filter has no complete-bars check box, so it always leaves out an unfinished last week or month, whatever the Screener tab''s check box says; a daily-only template keeps the unchanged `EvaluateAsync(..., D1, ...)`.'
    - subject: Not in the tab
      value: 'No as-of date. Comparison-symbol bars are daily only: every two-symbol (`ICrossTickerIndicator`) type with a named ComparisonSymbol are evaluated in the tab on the stored daily bars of that symbol, read once before the scan (`ScreenerComparisonSymbols.Inspect`, `IScreenerService.LoadComparisonCandlesAsync`, the 6-argument `ScreenAsync`), the same way as `sa_run_screener`; the tab refuses a scan whose two-ticker side is on a frame other than D1, or that names a comparison symbol together with any weekly or monthly side, or that names more than `WatchlistConstants.MaxRelativePerformanceTargets` different instruments, and stops when a named symbol has no stored daily bars (the previous results are kept in each case); a blank ComparisonSymbol keeps the chart behaviour (Price vs Volume) for `Correlation`, `CrossCorrelation` and `RankCorrelation` only (`ICrossTickerParameter.ComparisonSymbolOptional`); for every other two-symbol type the tab refuses the scan before it starts (`Screener_Status_TwoTickerNeedsSymbol`, the previous results are kept). On a weekly or monthly side the extractor still has no definition (owner decision D-e; the tab refuses it before the scan). The other two-symbol types stay in `BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes` and `Correlation`, `CrossCorrelation`, `RankCorrelation` are in `BacktestIndicatorEligibility.CrossTickerUnsupportedTypes`, so all two-symbol types are refused by the Backtest, the training export, the prediction validation and `sa_detect_divergences` (while retaining MTF support); `ScatterMetricRules` refuses all of them except these three; `ScreenerIndicatorEligibility` (the one eligibility entry of the Screener) lifts both reasons for the two-symbol types only, and the registration dialog lists them in the group Math through `IScreenerCatalogProvider.GetCatalogItemsForScreener` (`GetCatalogItems`, used by the Scatter registration, lists only `Correlation`, `CrossCorrelation` and `RankCorrelation` of them; the Backtest selection also reads it and filters those three out). A date the comparison symbol lacks gives no value in the Screener (no fill; the chart forward-fills before the indicator, so symbols with different holidays can differ). The complete-bars choice is not saved with templates (the frames are: each side stores its own).'
  - subject: Target bar (rule 1)
    items:
    - subject: Definition
      value: 'Let `n` = number of candles and `Offset` the side Offset (bars BEFORE the evaluated bar). The target bar index is `k = n - 1 - Offset`. The bar exists iff `n >= 1`, `Offset >= BacktestConditionOffsetRule.MinOffset` (0, the causality invariant: a negative Offset would read a future bar) and `k >= 0`. Otherwise the value is MISSING. The latest bar is never substituted for a bar that does not exist (`ScreenerValueExtractor.TryResolveBarIndex`).'
    - subject: Scope
      value: 'Applies to every value read from the bar series: `IndicatorType.Price`, the other indicators, the candle Columns (`Open`, `High`, `Low`, `Close`, `Volume`, `Change`, `Change %` / `ChangePercent` / `Ratio`) and Criteria. It does NOT apply to Columns read from the ticker metadata (fundamentals, signal flags): they ignore the Offset and are MISSING exactly when the metadata value is null. `RS Rating` (`RsRating`) is a current daily snapshot column evaluated from an injected `IScreenerEvaluationContext` across the scanned universe when `Offset == 0` and `asOfDate` is null (`Offset > 0` returns null in `ScreenerValueExtractor` and `INVALID_ARGUMENT` in `ScreenerConditionBinder`; when `asOfDate` is specified, `ScreenerRsRatingInspector.ComputeContextAsync` skips precomputation to prevent future-rank leakage so Core returns null, and `ScreenerAsOfColumnGuard` rejects it in MCP with `INVALID_ARGUMENT`). The relative columns of "Relative (cross-sectional) columns" follow the same snapshot rule as `RS Rating`. A signal flag (`IsLong`, `IsTPLong`, `IsSLLong`, `IsShort`, `IsTPShort`, `IsSLShort`) is 1 when true, 0 when false and MISSING when its state is unknown (null), so a condition such as `IsLong == 0` does not match a symbol whose signal state was not loaded.'
  - subject: Missing data (rule 2)
    items:
    - subject: Sources of a MISSING value
      value: 'ExtractValueNullable returns null when: the side or the candle list is null or empty; the target bar does not exist (rule 1); the indicator cannot be created; its result is null or not successful; the selected series is null or shorter than `k + 1`; the series value at `k` is null (warm-up); an exception is thrown while the indicator or a Criteria detector runs. The best-effort configuration of indicator parameters keeps its own catch (a failure there falls back to the indicator defaults).'
    - subject: Not missing
      value: 'Price values on the first bar (previous-close fallbacks of `PriceDataHelper.ExtractPrice`), `Change` / `Change %` on the first bar (0), a Criteria pattern that is absent (0), a Criteria with fewer bars than its detector needs (the detector answers false, so 0), a Criteria name that matches no known pattern (0). The existing rule that an `OutputName` which is not a series of the indicator selects the main series is unchanged.'
    - subject: API
      value: '`decimal? ExtractValueNullable(...)` (CandleData and CoreCandleData overloads) is the one core; `decimal ExtractValue(...)` (all overloads) equals `ExtractValueNullable(...) ?? 0m`. A configuration that is both `IndicatorType.Price` and `CategoryType.Column` is treated as a Column in every overload. `IScreenerValueExtractor` gains `string? ExtractStringValue(config, metadata)` as a default interface member returning null, so existing implementers are unchanged. The name that selects a Column metric or a Criteria pattern is the single definition `ScreenerIndicatorSideConfig.ResolveLookupName()` (the first of `CustomDisplayName`, `OutputName`, `DisplayName` that is not blank and not the default of an unnamed side, `SMA` / `Main`; null when none is): the Column extraction and the Screener result columns fall back to `DisplayName`, the Criteria extraction and the history sizing to the empty name.'
    - subject: Visible effect
      value: 'A missing value is shown blank (not `0.00`) in the Screener result columns, because `ScreenerViewModel` already stores `decimal?` for indicator columns; a Criteria column shows `-` for 0 and `Match` for a value above 0.'
  - subject: Entry comparison (rule 3, ScreenerIndicatorEntry.IsMet)
    items:
    - subject: Numeric
      value: 'No candles: false. Left value missing: false. Right side: `NumericValue` uses `RightNumericValue`; `Indicator` uses the nullable extraction of `RightHand`, and a missing value is false. The six operators `>`, `>=`, `<`, `<=`, `==`, `!=` compare `decimal` values; any other operator (the text operators) in a numeric comparison is false (it no longer falls back to `>`). Both sides are therefore compared only when both values exist.'
    - subject: Text
      value: 'Rule 6. Placed before the numeric branches: `TargetMode == StringValue` never reads a number.'
  - subject: Tree evaluation (rule 4, ScreenerConditionTreeEvaluator, unchanged)
    value: 'An enabled leaf evaluates its entry; a disabled leaf is ABSENT. A group folds its non-absent children in order with `&` (And) or `|` (Or), with no short-circuit; a group without a non-absent child is ABSENT; the root maps ABSENT to false. `ScreenerService` evaluates one `ScreenerConditionTreeCondition` per symbol.'
  - subject: Criteria window (rule 5)
    value: 'A Criteria is evaluated on the bars up to the target bar `k` (so `Offset` shifts the evaluated bar). The window is the last `min(k + 1, CriteriaWindowBars)` bars (100, `ScreenerHistoryRequirements.CriteriaWindowBars`), except Granville: `min(k + 1, GranvilleLawCondition.RequiredCandleCount())` (both through the single definition `ScreenerHistoryRequirements.GetCriteriaWindowBars(name)`, which the history sizing uses too) with `RequiredCandleCount(parameters = null) = MaPeriod + SlopePeriod + 1` (206 for the defaults), the smallest window in which `CoreGranvilleLawIndicator` has a signal on its last bar (its signal series is null before index `MaPeriod + SlopePeriod`; 0 means no signal). With the former fixed 100-bar window the Granville criteria could never be 1. An unknown Criteria name is 0; a detector that throws is MISSING.'
  - subject: Text conditions (rule 6, ScreenerTextFields)
    items:
    - subject: Fields
      value: 'Sector, Industry, Region read `TickerMetadata.Sector`, `.Industry`, `.Region`; Name reads `TickerMetadata.LongName` (the full company name); Tag reads `TickerMetadata.Tag`. The ticker symbol is not a text field and is not offered as a condition Column (`ScreenerCatalogProvider` skips it; `IndicatorRegistrationViewModel.StringColumnNames` is built from `ScreenerTextFields.Names`). The field is resolved from `CustomDisplayName`, then `OutputName`, then `DisplayName`, by exact name (ignoring case); the first that names a text field wins.'
    - subject: Decision
      value: 'A field value that is null or only spaces is false for EVERY operator, including `!=` and "does not contain" (fail-closed; unlike `WatchlistFilterEngine`, where an empty, non-null text satisfies the negative operators, while a null value is false there as well). The typed text is trimmed; empty is false. Contains: `value.Contains(text, OrdinalIgnoreCase)`; DoesNotContain: its negation; Equal: `value.Trim()` equals the text, ignoring case; NotEqual: its negation. For Tag, Contains and DoesNotContain match WHOLE tokens of the comma- or semicolon-separated list (`TagMatcher.Contains` in Core is the one algorithm: `WatchlistFilterEngine.ContainsTag` delegates to it, and one vector table is run through both entry points): `Tag Contains "tech"` is true for "Growth, Tech;Value", `"ech"` is false. Any other operator is false.'
  - subject: History requirement (rule 7, ScreenerHistoryRequirements)
    value: 'Candles loaded per symbol: 0 (all available) when any side of any enabled or disabled leaf needs the full history (AnchoredVWAP, OBV, ADL, ZigZag, a VWAP that never restarts (no `ResetPeriod`, `Cumulative`, or a value that is not a defined member), a Ratiocator in `NormalizedRatio` mode (the `CalculationMode` value in any saved form: enum value, member name in any case, JSON string, or number), or a `CustomDisplayName` containing AllTime / ATH / ATL, ignoring case). The key of those two parameters is matched by its exact name, as `ScreenerValueExtractor` applies it: the exact key alone decides whatever case variants stand beside it; a key that differs only in case (for example `resetperiod`) is never applied by the extractor, is not trusted and gives the whole history for both indicators; no key at all means the default of the indicator (VWAP `Cumulative`: whole history; Ratiocator `RollingRatio`: the ordinary count); otherwise `max(DefaultStandardCandleCount, 5 * Pmax + OffsetMax + HistoryMarginBars)` (500 and 100 bars), where 5 is `IndicatorDefaultConstants.EmaConvergenceMultiplier` (the warm-up multiplier of the recursive indicators), `Pmax` is resolved via `ResolveIndicatorWarmupBars(type, parameters)` with multi-stage composite formulas (Ichimoku: `max(SenkouBSample, KijunSample) + Offset`, MassIndex: `2 * EmaPeriod + Period`, SchaffTrendCycle: `max(ShortPeriod, LongPeriod) + 2 * CyclePeriod`, MACD/PPO/PriceOscillator: `LongPeriod + SignalPeriod`, Stoch: `KPeriod + Smooth + DPeriod`) and falls back to `DefaultIndicatorPeriod` (20) or the largest integer parameter value `v` with `20 < v < PeriodParameterExclusiveUpperBound` (10000) (a CLR int, long, short, byte, or a JSON number from a loaded template; any other type is ignored; the right side counts only for indicator comparisons) and `OffsetMax` the largest side Offset (both sides, regardless of mode). A condition that is neither an entry, a bundle nor a tree counts as Pmax `UnknownConditionPeriod` (200); a bundle or tree without a leaf as 0. All of these are named code constants of `ScreenerHistoryRequirements` (algorithm constants, deliberately not settings); `HistoryMarginBars` equals `CriteriaWindowBars` (the window of an ordinary Criteria pattern). It does not cover a longer window, so every Criteria side also contributes its own reach, `Offset + GetCriteriaWindowBars(name)` (Granville: `Offset + 206`), and the result is the largest of the formula above and these reaches; a right side counts only for an indicator comparison, the only mode in which it is evaluated. Before this, a Granville Criteria with an Offset of 295 or more had a window cut short and was silently 0.'
  - subject: Offset range (Screener:MaxConditionOffset)
    items:
    - subject: Setting
      value: '`Screener:MaxConditionOffset` (default 500, the former fixed limit; the single definition is `ScreenerConditionOffsetLimits.DefaultMaxConditionOffset`, used by the settings class default, the interface default member and the end of the standard band) is the upper bound of both Offset input boxes (`NumericUpDown` bound to `IndicatorRegistrationViewModel.MaxConditionOffset`, lower bound `MinConditionOffset` = 0, `ClipValueToMinMax`). `IStockAnalyzerSettings.ScreenerMaxConditionOffset` is a default interface member.'
    - subject: Contract
      value: '`ScreenerConditionOffsetLimits.MaxConditionOffset` (code, not configuration): hard band 0 to 2500 (the upper value is the owner decision of 2026-10-16, not a measurement), standard band 0 to 500. `ScreenerSettingsValidator.Validate` (the startup validation phase, called by `StockAnalyzerSettings`) throws `ArgumentOutOfRangeException` naming `Screener:MaxConditionOffset` outside the hard band and returns one warning between the bands (every symbol then loads that many more bars); the settings class `ScreenerSettings` holds the value only.'
    - subject: Filters tree size
      value: '`Screener:MaxFilterTreeNodes` (default 64) and `Screener:MaxFilterTreeDepth` (default 8) are tunables of `ScreenerSettings`; their defaults are `ScreenerFilterTreeLimits.DefaultMaxFilterTreeNodes` / `DefaultMaxFilterTreeDepth`. The code contract `ScreenerFilterTreeLimits` (owner decision 2026-10-16) gives the hard bands nodes 2 to 256 and depth 1 to 16 (the standard bands equal them: no warning zone). `ScreenerSettingsValidator.ValidateFilterTree` throws `ArgumentOutOfRangeException` naming the key outside a band, and also when the depth exceeds the node count.'
    - subject: Saved templates
      value: 'Loading or appending a template whose left or right Offset (both sides, in every comparison mode, exactly as the history sizing counts them) is outside `0..MaxConditionOffset` applies NOTHING and tells the user which condition is wrong (`Screener_Template_LeftOffsetOutOfRange` / `Screener_Template_RightOffsetOutOfRange`); it is never clamped silently.'
    - subject: Enforcement at the scan
      value: '`ScreenerService.ScreenAsync(symbols, condition, ...)` compares `ScreenerHistoryRequirements.GetMaxConditionOffset(condition)` (the largest Offset of any side of any leaf, the figure the history sizing uses) with `IStockAnalyzerSettings.ScreenerMaxConditionOffset` before anything is loaded and throws `ArgumentOutOfRangeException` naming `Screener:MaxConditionOffset` when it is exceeded, for every caller (the Screener tab and the Tickers-tab template filter). For a `ScreenerConditionTreeCondition`, `ScreenerConditionTreeValidator.Validate` enforces tree depth <= ScreenerMaxFilterTreeDepth, node count <= ScreenerMaxFilterTreeNodes, offset bounds, and depth <= nodes; if `!ScreenerConditionTreeEvaluator.HasActiveLeaf(treeCondition.Root)`, `ScreenAsync` returns an empty list and 100% progress without downloading candle data. A negative Offset needs no check there: it is MISSING (rule 1).'
  - subject: Relative (cross-sectional) columns (Percentile, Quartile, Sector Z)
    items:
    - subject: Definition table (SSoT)
      value: '`ScreenerCrossSectionalColumns` (`StockAnalyzer.Core/Models/Screener/ScreenerCrossSectionalColumns.cs`) is the one table behind the catalog, the value extractor, the evaluation-context inspector and the MCP binder; no column name is written anywhere else. `MetricMembers` (canonical `WatchlistColumnRegistry` member names, the property names of `TickerMetadata`) are `TrailingPE`, `ForwardPE`, `PriceToBook`, `EnterpriseToEbitda`, `ReturnOnEquity`, `OperatingMargins`, `RevenueGrowth`, `EarningsGrowth`, `DividendYield` and `MarketCap`; each has three columns (`CrossSectionalColumnKind` Percentile, Quartile, SectorZ), 30 in all (`All`, metric by metric). Catalog name = registry short name of the metric + " Percentile" / " Quartile" / " Sector Z" (for example `Trailing P/E Percentile`); internal key = member + `Percentile` / `Quartile` / `SectorZ` (`TrailingPEPercentile`), never a property of a row type. `TryResolve(side)` finds the column a Column side names by any of `CustomDisplayName`, `OutputName`, `DisplayName` (catalog name or internal key, trimmed, ignoring case).'
    - subject: Exposure
      value: 'Cross-sectional columns exist only in `ScreenerCatalogProvider.GetCatalogItemsForScreener` (private builder flag `includeCrossSectionalColumns`; group `GroupOfCategory`). Point-in-time filed fundamental columns (`ScreenerFiledColumns`) are controlled by `GetCatalogItemsForScreener(..., includeFiledColumns)` which defaults to `false` (exposed to MCP/explicit callers; UI watchlist/screener registration panels keep `false`). Cross-sectional and filed-fundamental columns are not in `WatchlistColumnRegistry` or `GetCatalogItems` (Backtest, Scatter), so registry/catalog parity tests are unaffected.'
    - subject: Values
      value: '`Percentile` = `CrossSectionalScore.Percentile` (0 to 100, mid-rank; a high value means a high metric value, not a better one), `Quartile` = `CrossSectionalScore.Quartile` (1 to 4, 4 = highest values), `SectorZ` = `CrossSectionalScore.SectorRobustZ` (null when undefined). The definitions are in "CrossSectionalMetricCalculator" of the market statistics section. Unit: Percentile and Sector Z dimensionless, Quartile a bucket number. `CrossSectionalColumnDefinition.Select(score)` is null without a score.'
    - subject: Population and metric read
      value: 'The population is the scanned symbols (each distinct symbol once, first spelling wins). The metric of a symbol is read by `ScreenerValueExtractor.ExtractMetadataColumnValue(metadata, member)`, the same read a plain Column condition does, so a derived column ranks exactly the value the metric column shows; a null metric is left out of that metric population (no filter on the sign: a negative value is a value) and the symbol gets no score. The sector is `TickerMetadata.Sector`.'
    - subject: Two-pass evaluation
      value: 'Pass 1: `ScreenerCrossSectionalInspector.ComputeContextAsync(symbols, metrics, loadMetadata, inner, ct)` reads the metadata of each distinct symbol once and runs `CrossSectionalMetricCalculator.Calculate` once per referenced metric (`ReferencedMetrics(condition)` or of the enabled entries: the enabled sides of the condition, the right side only in Indicator mode; a metric that is not referenced is not computed; an empty metric or symbol list returns `inner` or `ScreenerEvaluationContext.Empty` without reading). Pass 2: the per-symbol evaluation reads `IScreenerEvaluationContext.GetCrossSectionalScore(symbol, metricMember)`. Both members are default interface members (`GetCrossSectionalScore` returns null, `HasCrossSectionalMetric` returns false), so existing implementers are unchanged; `ScreenerEvaluationContext.WithCrossSectional(inner, scores)` chains the scores onto an existing context (RS Rating, universe breadth, scan frame and as-of date stay answered by `inner`); the existing public constructors and factories are unchanged (the new constructor parameter is optional).'
    - subject: Snapshot rule
      value: 'The columns are today''s snapshot over the scanned symbols. They are null with an as-of date (the context blocks them whichever context of the chain carries the date, and `ScreenerService` does not compute them when the effective as-of date is set), with `Offset > 0` (`ScreenerValueExtractor`), without an evaluation context, and in a backtest (they are not in its catalog). A failure while computing them is logged at `Warning` and the columns read as missing; cancellation is rethrown.'
    - subject: Callers and computing once
      value: '`ScreenerService.ScreenAsync` computes the metrics that no context has scored yet (`HasCrossSectionalMetric`), so a caller that needs the values itself scores them first and the scan does not score them again. The scoring is one default interface member of `IScreenerService`, `ScoreCrossSectionalColumnsAsync(symbols, metrics, baseContext, ct)` (default: returns `baseContext`; `ScreenerService` implements it, returns `baseContext` for no metric or a context of an as-of date, logs a failure at `Warning` and returns `baseContext`, rethrows cancellation), and the scan block calls it. `ScreenerTemplateEvaluator` (both `EvaluateAsync` and `EvaluateWithSideFramesReportAsync`) calls it once for the enabled entries of the template (`ReferencedMetrics(entries)`, the metrics the shared context does not hold yet, never with an as-of date) and chains the result onto the shared context, so a template of N entries reads the metadata of each symbol N + 1 times (one scoring pass plus one evaluation per entry), not 2N times; the population is the symbol list the evaluator was given. The service builds the RS Rating context only for a scan that is given NO context, so a caller that makes a relative-only context while RS Rating is used and no RS Rating context exists (no provider of its own) would hide RS Rating from the scans: the evaluator and `ScreenerViewModel` then pass no context and the scans score the relative columns themselves (same answer, one more metadata read per entry). `ScreenerViewModel` scores before the scan when an `IMarketDataProvider` is present (the provider read failing for a symbol gives empty metadata), so the result-grid value cells, which are read through the extractor with that context (the generic metadata-cell branch is skipped for a relative column), show the figure; without a provider the scan scores them and the cells stay empty. `RunScreenerTool` calls `IReadOnlyStockAnalyzerGateway.EvaluateCrossSectionalContextAsync(symbols, metrics, baseContext, ct)` after the RS Rating context when no as-of date is set, so `includeMatchedValues` carries the values (the default interface member returns `baseContext`; `ReadOnlyStockAnalyzerGateway` canonicalises the symbols, reads the stored metadata through `GetStoredTickerMetadataAsync` and returns `baseContext` unchanged for no metric, no symbol or a context with an as-of date).'
    - subject: MCP contract
      value: 'No tool schema or description changed (the `tools/list` golden hashes are unchanged); the columns are listed by the screener catalog of `sa_get_capabilities` (`includeScreenerCatalog`) because it is built from `GetCatalogItemsForScreener`. `ScreenerCatalog.EvaluableColumns` probes a relative column with a probe score (rank 7, percentile 83, quartile 4, sector median 5, sector Z 2.5) and keeps it when the extractor returns its own figure. `ScreenerConditionBinder`: `offset > 0` on a relative column is `INVALID_ARGUMENT` at `<path>.offset` with the hint to omit offset; `sortBy` on a relative column is `INVALID_ARGUMENT` at `<path>.column` with the hint to filter with the relative column in `conditionTree` and to sort by the metric column it is derived from (`CrossSectionalColumnDefinition.MetricName`); with `asOfDate` the existing `ScreenerAsOfColumnGuard` refuses them (they are not read from the bars).'
  - subject: Result order and cost
    items:
    - subject: Order
      value: '`IScreenerService.ScreenAsync(symbols, condition, ...)` returns the matching symbols in the order of the input list, one entry per matching input occurrence (duplicates are kept), whatever the thread scheduling. Cancellation throws `OperationCanceledException`; empty input returns an empty list and reports 100 %.'
    - subject: Indicator instances
      value: '`ScreenerValueExtractor` keeps one indicator instance per (indicator type, thread). A condition WITHOUT parameters starts from a fresh instance (class defaults) so it never inherits the settings an earlier condition applied to the cached instance; a condition with parameters configures the instance from the indicator default settings with its own parameters applied, so a partial parameter set does not inherit values of an earlier condition either (both pinned by tests). The cache lives as long as the extractor and is bounded by the distinct thread ids ever seen x the indicator types used (the runtime recycles thread ids); measured 2026-10-16: about 20 KB per entry with 500 bars, so a scan of 5 types on 8 workers holds about 0.8 MB and all 167 registered types on 13 ids about 44 MB. It is a bounded cache, not a leak, and its lifecycle is not changed. The default parameter object a condition with parameters starts from is a copy (`CoreIndicatorParameterBase.Clone`, a shallow copy) of a per-indicator-type prototype that each extractor builds once from a FRESH, never configured instance (`IndicatorFactory.CreateStatic(type).GetDefaultSettings().ParameterObject`; building it from a cached instance would carry the Period an earlier condition applied, because `GetDefaultSettings` seeds the Period from the instance). The prototype is never handed out or modified. A parameter type that holds anything but values, strings and delegates in its fields is not copied: each evaluation then builds its default from a fresh instance as before (none of the 151 parameter types has such a field, 2026-11-12). A failure while building a prototype is not cached. The `PropertyInfo` lookup for a parameter name is cached per parameter TYPE (a table of the public instance property names of the type, built once from `GetProperties()`), so a name that is not a property of the type (condition entries and MCP arguments are external input) adds no entry and the cache is bounded by the number of parameter types; a type with two properties of one name (not the case for any registered type) is not tabled and uses `GetProperty(name)` as before, with its behaviour and exception; names stay case-sensitive. Pinned by `ScreenerParameterPropertyLookupTests`. Measured 2026-11-12 (60 bars, Period 14, mean of 10,000 calls): SMA 86,800 B and 276 us to 4,192 B and 17 us per condition; RSI 33,480 B and 126 us to 5,248 B and 51 us; the values of all 193 indicator types under 5 parameter variants are unchanged (SHA-256 pinned in `ScreenerDefaultParameterCacheParityTests`).'
    - subject: Candle conversion
      value: 'The CandleData list is converted to `CoreCandleData` once per symbol and thread: the conversion of the previous call is reused when it is for the same list object with the same count and the same first and last bar. Measured (2,000 symbols x 5 indicator-versus-indicator conditions x 500 bars, 8 threads): 3.42 GB to 2.41 GB allocated (-29.7 %), generation 1 collections about 430 to about 180, wall time 1,773 ms to 1,559 ms, identical matches. The extractor still allocates (indicator calculation, Criteria copies); the earlier description "zero-allocation" was inaccurate. Limitation: a list edited in place in a middle bar with an unchanged count and unchanged first and last bar is not noticed; the Screener candle lists are loaded per scan and not edited. Verifying the whole content instead was measured (500 bars x 20,000 comparisons = 889 ms on one thread, about 7 % of the CPU time of the scan above) and not adopted, because it would cancel about half of the saving. The memo keeps the last list of each thread alive until the thread converts another list.'
  - subject: Window and selection behaviour
    items:
    - subject: Closing the window
      value: '`ScreenerWindow.OnClosed` disposes the `ScreenerViewModel` (one per window): a running scan is cancelled, the watchlist subscription is released, and a scan that ends after the disposal finishes cleanly.'
    - subject: Target symbols
      value: '`UpdateTargetSymbolsAsync(source, cancellationToken = default)` collects the symbols and publishes them once; selecting another source (or disposing) cancels the load still running, so a slow earlier load cannot overwrite the list.'
    - subject: Condition tree limit
      value: 'The Register command is disabled while the Filters tree cannot take one more leaf (`Screener:MaxFilterTreeNodes`), so `RegisteredEntries` and the tree leaves never diverge; a template Load or Append adds entries only while they fit and then shows the existing limit text.'
  - subject: PriceType formulas (reference for Price conditions)
    value: 'Open, High, Low, Close; Median (H+L)/2; Midpoint (O+C)/2; Typical (H+L+C)/3; Weighted (H+L+2C)/4; Average (O+H+L+C)/4; TrueHigh max(H, previous close) (H on the first bar); TrueLow min(L, previous close) (L on the first bar); the Heikin-Ashi types follow the recursion of `PriceDataHelper` / `HeikinAshiConverter.GetStateAt` and start at the first candle supplied (the seed error halves every bar). All in `decimal`, price-native.'
  - subject: Known limitations
    items:
    - subject: ScreenerTemplateEvaluator (legacy chain)
      value: 'The Tickers tab "Screener Templates" filter (`TickerListViewModel` through `IScreenerTemplateEvaluator`) still combines the enabled entries of a template as a flat chain: each entry is screened on its own and its result set is united (preceding entry LogicalOperator Or) or intersected (otherwise) with the running set. It does not use the condition tree, so a template saved from a tree is evaluated as that flat chain. Rules 1 to 3 and 6 and the Offset contract of `ScreenAsync` apply to each entry; rule 4 does not.'
    - subject: Frames
      value: 'See "Evaluation frame" (Side frame, Scan routing): each side reads its own frame. A two-symbol indicator or AnchoredVWAP on a weekly or monthly side has no value (logged). The AsOf cut copies the daily list once per frame (not measured).'
    - subject: Metadata
      value: '`ScreenerService` reads the metadata from the first registered `IMarketDataProvider`; a failure is swallowed and the condition then sees an empty `TickerMetadata` (text and fundamental conditions are false, indicator conditions are unaffected).'
    - subject: Criteria UI retirement and MCP migration hints (Run V2-12, U-W02, U-W10)
      value: 'The registration UI (`IndicatorRegistrationViewModel`) no longer exposes Section 4 ("Chart Patterns (Criteria)") or `ScreenerItemCategoryType.Criteria` catalog items (neither in group browsing nor in "All Filters"); new pattern conditions use the 63 pattern flag `IndicatorType` entries (57 original entries plus 6 causal SMC entries under `"Market Structure"`) under the `"Indicator"` groups (`ScreenerIndicatorGroup.GetDefaultGroups()` omits `"Criteria"` groups; includes `MarketStructureLlLh` added in U-W10 as the bearish mirror of `MarketStructureHhHl`). Saved templates containing `Criteria` sides continue to evaluate via `ScreenerValueExtractor` / `ScreenerCatalogProvider.AddCriteriaCatalogItems`. In MCP, `sa_get_capabilities` (`includeScreenerCatalog: true`) and `stockanalyzer://catalog/screener` emit optional `suggestedIndicator` on the 56 `screener.criteria[]` entries (`LegacyCriteriaNameMap`, omitted on `columns`, `prices`, and v2-native `MarketStructureLlLh` / SMC entries), and `sa_run_screener` emits optional top-level `legacyCriteria` (`[{ "name", "suggestedIndicator" }]` in first-use order, omitted when unused) while keeping `warnings` unchanged. `sortBy.criteria` is rejected with `INVALID_ARGUMENT`; when `LegacyCriteriaNameMap.TryResolve` matches the criteria name, the error hint guides callers to `conditionTree` with `indicator: "<suggested>"` and to numeric indicators/prices/columns or `Direction`/`RuleCode` for `sortBy`, falling back to `"Sort by an indicator, a price or a numeric column."` when unresolved (`ScreenerConditionBinder.BindSortSide`).'
    - subject: ScreenerBacktestConditionBridge (StockAnalyzer.Core.Services.Screener, Phase 1 Core-only)
      value: 'Pure Strict converter `Convert(IScreenerConditionNode? root, TimeFrame primaryFrame, BacktestConditionSection section, TradeSide side, BacktestSettings limits)` -> `ScreenerToBacktestConversionResult(Success, Tree, Issues)`. Validates `limits.Validate()` first (propagating `InvalidOperationException` unchanged), checks `primaryFrame` in `DataServiceTimeFrames.Supported` (D1, W1, MN1; `UnsupportedPrimaryFrame` otherwise), maps `null` -> `NullInput`, wraps a bare leaf in an And group, drops disabled leaves (`IsEnabled == false`) immediately as ABSENT (preserving sibling source indices) and collapses empty nested groups (`EmptyResultingTree` when root collapses). Per enabled leaf: enforces numeric target mode (`UnsupportedTargetMode`) and comparison operator (`UnsupportedOperator`), throws `ArgumentException` on null `LeftHand` (or null `RightHand` when `TargetMode == Indicator`), checks Left (and Right in `Indicator` mode) for `Indicator` category only (`UnsupportedCategory`; no Column OHLC mapping in Phase 1), throws `ArgumentOutOfRangeException` on undefined `IndicatorType`, checks `frame >= primaryFrame` in `Supported` (`UnsupportedTimeframe` / `FinerTimeframeThanPrimary`), `BacktestIndicatorEligibility.Check` (`IneligibleIndicatorNonCausal` / `IneligibleIndicatorSynchronousUnsupported`), `BacktestConditionOffsetRule` against `limits.MaxConditionOffset` (`InvalidOffsetNegative` / `OffsetExceedsLimit`), and if all pass binds parameters via `ScreenerValueExtractor.Default.CreateConfiguredParameterObject` + `Validate()` (`ParameterBindingFailed`, ignoring unknown keys/nulls as Screener does). Normalizes `OutputName` via `IndicatorOutputSeriesResolver.Normalize` (`IndicatorResult.MainSeriesName` for `IndicatorType.Price` using `ScreenerValueExtractor.ResolveSidePriceType`), sets `Frame = (frame == primaryFrame ? null : frame)` and `OffsetUnit = (frame > primaryFrame ? SideFrameBar : BaseBar)`, and validates the assembled `BacktestConditionTree` with `BacktestConditionValidator.SnapshotTree` (`TreeLimitExceeded` on `ArgumentException`). Complete Screener-parity guarantee (`ScreenerBacktestParityTests`) applies ONLY when `primaryFrame == D1` and `CompleteBarsOnly == true`; intentionally has zero production callers in Phase 1 (groundwork for backlog B-2).'
verification:
- 'Tests/StockAnalyzer.Core.Tests/ScreenerValueExtractorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerDefaultParameterCacheParityTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerConditionEntryTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Screener/ScreenerBacktestConditionBridgeTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Backtest/ScreenerBacktestParityTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerHistoryRequirementsTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerSideLookupNameTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerServiceTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerCatalogProviderTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/ScreenerChangeColumnTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/ScreenerSettingsValidatorTests.cs'
- 'Tests/Services/WatchlistFilterEngineTests.cs'
- 'Tests/ViewModels/ScreenerViewModelTests.cs'
- 'Tests/ViewModels/IndicatorRegistrationViewModelTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerSideFramesTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerValueExtractorSideFrameTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerIndicatorEntryOnBarsTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerConditionTreeOnBarsTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerServiceSideFramesTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerIndicatorTemplateSchemaTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerTemplateEvaluatorSideFramesTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Views/ScreenerWindowCloseTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Views/ScreenerWindowTimeFrameTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerServiceOnBarsTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/IndicatorRegistrationTreeLimitTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/IndicatorRegistrationOffsetLimitTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Services/SettingsExternalizationTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Screener/ScreenerCrossSectionalColumnsTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Screener/ScreenerCrossSectionalScanTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Screener/ScreenerTemplateEvaluatorCrossSectionalTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Screener/ScreenerCatalogForScreenerTests.cs'
- 'Tests/McpServer/RunScreenerToolTests.cs'
```

---

## 32. Ticker Groups, Resolver, and Watchlist Filter Contracts

```yaml
id: api_specification_0211
kind: api
scope: 32. Ticker Groups, Resolver, and Watchlist Filter Contracts / TickerGroupIds, TickerGroupTree, TickerGroupKind, TickerGroupNodeInfo, IReadOnlyWorkspaceSource, ITickerGroupResolver, TickerGroupResolver, GroupMembers, TickerFilterEvaluator, FilterRuleEvaluator, FilterRuleExtendedEvaluator, FilterRuleValidator, FilterOperatorCatalog, TickerRowCalculator, TickerRow
definition:
  items:
  - subject: Overview
    value: 'Defines the Core types and contracts for read-only workspace ticker groups, node hierarchy traversal, filter rule evaluation, and ticker row metric calculations. Shared across GUI (WatchlistFilterEngine, TickerListViewModel) and MCP Server tools (sa_list_ticker_groups, sa_list_tickers, sa_run_screener, sa_filter_tickers).'
  - subject: TickerGroupIds
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Constants/TickerGroupIds.cs'
    - subject: Constants
      value: 'Deterministic fixed root Guids: AllTickers (00000000-0000-0000-0000-000000000001), Watchlists (00000000-0000-0000-0000-000000000002), Portfolios (00000000-0000-0000-0000-000000000003). Category names: AllTickersName ("All Tickers"), WatchlistsName ("Watchlists"), PortfoliosName ("Portfolios").'
  - subject: TickerGroupTree and Nodes
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/ReadOnly/TickerGroupTree.cs'
    - subject: TickerGroupKind
      value: 'Enum: AllTickers, WatchlistCategory, Watchlist, PortfolioCategory, Portfolio, CustomCategory, ListFolder, Filter.'
    - subject: TickerGroupNodeInfo
      value: 'Sealed record: Id (Guid), ParentId (Guid?), Kind (TickerGroupKind), Name (string), Depth (int), Members (IReadOnlyList<string>?, canonical uppercase, de-duplicated, null for Filter), Rules (IReadOnlyList<FilterRule>?, null unless Filter).'
    - subject: TickerGroupTree
      value: 'Sealed record: Nodes (pre-order depth-first IReadOnlyList<TickerGroupNodeInfo>), WorkspaceFound (bool), DroppedFilterCount (int), TruncatedAtDepth (bool). Static pure builder Build(WorkspaceSettings? settings, IReadOnlyList<string> registry, int maxDepth = DefaultMaxDepth) parses workspace nodes without side effects or disk I/O.'
  - subject: Workspace Source Contracts
    items:
    - subject: IReadOnlyWorkspaceSource
      value: 'StockAnalyzer.Core/ReadOnly/IReadOnlyWorkspaceSource.cs: Task<WorkspaceSettings?> LoadAsync(CancellationToken cancellationToken = default);'
    - subject: FileReadOnlyWorkspaceSource
      value: 'StockAnalyzer.Core/ReadOnly/FileReadOnlyWorkspaceSource.cs: Read-only implementation loading JSON workspace file without creating folders or writing files.'
    - subject: IReadOnlyWorkspaceSource.GetVersion
      value: 'Default interface member string? GetVersion() => null: a token that changes whenever the saved workspace changes, obtained without reading the content, so that a cache computed from the workspace (the breadth of a group) can be keyed with it; null when the source cannot tell, and existing implementers need no change. FileReadOnlyWorkspaceSource returns the last write time (UTC ticks) and the length of the file as ticks:length, and null when the file does not exist or its attributes cannot be read at that moment.'
  - subject: App Filter Rows
    items:
    - subject: ITickerStateStore.LoadFilterRowsAsync
      value: 'StockAnalyzer.Avalonia/Services/ITickerStateStore.cs: Task<bool> LoadFilterRowsAsync(TickerGroupNode? node, CancellationToken cancellationToken = default), default implementation returns false. TickerListViewModel reads the daily bars that the rules of a FilterNode and of its parent filters need and no row holds yet; true when something was read; false for every other node. Await it before GetTickersForNode for a complete membership.'
    - subject: WatchlistItemViewModel.ApplyStoredMetadata
      value: 'StockAnalyzer.Avalonia/ViewModels/Watchlist/WatchlistItemViewModel.cs: internal void ApplyStoredMetadata(TickerMetadata meta). Sets IsMetadataLoaded and copies every metadata column and the columns derived from it from TickerRowCalculator.Compute(Symbol, meta, a one-bar list built from the row when its Close is not 0); the metadata tag replaces the row tag unless it is empty; Close, Change and ChangePercent are taken from the result only while the row has no Close; a strategy value is overwritten only by a stored one. Used by TickerListViewModel.ApplyMetadataToItem, TickerSourceResolver and the Screener saved-filter source.'
    - subject: WatchlistFilterEngine.WithDailyBarsAsync
      value: 'StockAnalyzer.Avalonia/Services/WatchlistFilterEngine.cs: static Task<IFilterableSymbol> WithDailyBarsAsync(IFilterableSymbol row, TickerMetadata metadata, IMarketDataProvider provider, IReadOnlyList<FilterRule>? rules). Returns row unchanged when TickerFilterEvaluator.NeedsCandles(rules) is false, when no bar is stored or when the read fails; otherwise a row whose columns with TickerRow.RequiresCandles come from TickerRowCalculator.Compute and whose other columns come from row. The bars are read off the calling thread.'
  - subject: Ticker Group Resolver
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/ReadOnly/TickerGroupResolver.cs'
    - subject: GroupMembers
      value: 'Sealed record: Symbols (IReadOnlyList<string>, registered symbols in ascending ordinal), UnregisteredCount (int), UnknownRuleFields (IReadOnlyList<string>, distinct case-insensitive non-matching field names), Kind (TickerGroupKind).'
    - subject: ITickerGroupResolver and TickerGroupResolver
      value: 'Task<GroupMembers> ResolveAsync(Guid groupId, int maxFilterEvaluationSymbols, CancellationToken cancellationToken = default). Resolves group members recursively. Static groups intersect members with registry. Filter nodes evaluate ancestor and node rules through one TickerFilterEvaluator per resolve call (rows are hydrated and cached once per symbol across stacked filter nodes); exceeding maxFilterEvaluationSymbols throws FilterEvaluationLimitException; unknown groupId throws GroupNotFoundException.'
  - subject: Ticker Filter Evaluator
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/ReadOnly/TickerFilterEvaluator.cs'
    - subject: TickerFilterEvaluator
      value: 'Public sealed class over IReadOnlyStockAnalyzerGateway; one instance is one evaluation session (not thread-safe) and caches stored metadata and rows per symbol (case-insensitive). static bool NeedsCandles(IReadOnlyList<FilterRule>?): true when a rule field, or a compare-to-field value, is candle-dependent. Task<TickerRow> GetRowAsync(string symbol, bool needsCandles, CancellationToken): metadata-only row unless candles are needed, then the last 2 daily bars; a row that already holds candles is reused; ArgumentException from the bar read means no bars, DataUnavailableException propagates. Task<bool> HasStoredBarsAsync(string symbol, CancellationToken): true when at least one daily bar is stored; shares the bar read of GetRowAsync. Task<IReadOnlyList<string>> FilterAsync(symbols, rules, CancellationToken): symbols for which every rule holds (AND), ordinal ascending; cancellation is checked before each symbol. Used by TickerGroupResolver and by sa_filter_tickers.'
  - subject: Filter Rule Model
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Models/Settings/FilterSettings.cs'
    - subject: FilterRule
      value: 'Properties Field, Operator, Value, IsCompareToField, CompareMode (strings and one bool) and string? SecondaryValue: the inclusive upper bound of Between and NotBetween, whose lower bound is Value; null for every other operator. SecondaryValue is omitted from JSON when null, and JSON without it reads as null. FilterRule Clone() returns a shallow copy carrying every property; every copy of a rule (the dialog snapshot and template loading, the Tickers-tab edit restore and filter templates) goes through it.'
  - subject: Filter Rule Evaluation
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Services/Watchlist/FilterRuleEvaluator.cs'
    - subject: Pure static evaluator
      value: 'bool Evaluate(IFilterableSymbol item, FilterSettings? settings) and bool EvaluateRule(IFilterableSymbol item, FilterRule? rule). EvaluateRule first calls FilterRuleExtendedEvaluator.TryEvaluate and returns its result when the operator is an extended one (below); the rules in this record apply to every other spelling. Lenient by design (saved filters): Numeric fields (decimal, double, float, int, long, and decimal-parsable strings) accept == = Equals Equal != NotEquals NotEqual > GreaterThan >= GreaterThanOrEqual < LessThan <= LessThanOrEqual and an unknown operator matches nothing; Text fields (including flags and date-times, compared as text; non-finite double/float return false) accept *= Contains !*= NotContains !Contains DoesNotContain == = Equals Equal != NotEquals NotEqual and an unknown operator falls back to Contains; the Tag field adds ContainsTag and compares tokens through TagMatcher. Null asymmetry: for non-Tag nullable fields, a null left or right (IsCompareToField) value returns false for ALL comparison operators including != and !*= (the unary operators of FilterRuleExtendedEvaluator test for absence instead); only Tag treats null item.Tag as empty string "" (so !*= evaluates true when target is non-empty, and == matches empty target). FilterRule.CompareMode is ignored. Delegates from GUI WatchlistFilterEngine for single SSoT evaluation. object? GetPropertyValue(IFilterableSymbol item, string? propertyName) is the value a rule compares (item.GetPropertyValue, then a property of the same name); it returns null for a price column that was never filled: a zero Open, High, Low or Close, and a zero Volume, Change or ChangePercent when Open, High and Low are all zero (names and aliases resolved by TickerRow). Item properties, grid display and sorting are unaffected.'
    - subject: HasPriceBar
      value: 'public static bool HasPriceBar(IFilterableSymbol item): false only when Open, High and Low each read as zero (decimal 0m, long 0 or double 0); a missing (null) price counts as present. The single definition of "the row has a daily bar", used by GetPropertyValue (a zero Volume, Change or ChangePercent is no value when this is false) and by WatchlistItemViewModel.AreBarsRead.'
    - subject: ToFilterText
      value: 'internal static string ToFilterText(object? value): null is empty text; an IFormattable value is written with DrawingValueFormat.Culture (en-US) so the text never depends on the culture of the calling thread; any other value uses ToString(). Used by every text operator, the Tag compare target and the compare-to-field text in FilterRuleEvaluator and FilterRuleExtendedEvaluator.'
  - subject: Extended Filter Rule Evaluation
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Services/Watchlist/FilterRuleExtendedEvaluator.cs'
    - subject: TryEvaluate
      value: 'Public static class; bool TryEvaluate(IFilterableSymbol? item, FilterRule? rule, out bool result). Returns false (not handled, result false) for a null item or rule and for every operator for which FilterOperatorCatalog.IsExtendedOperator(rule.Operator, kind) is false; otherwise true with the outcome in result. kind comes from FilterRuleValidator.TryGetFieldKind; an unknown field is treated as Numeric by a range operator and as Text by every other. The left value is item.Tag for the Tag kind and FilterRuleEvaluator.GetPropertyValue otherwise.'
    - subject: IsEmpty and IsNotEmpty
      value: 'Empty: null, a non-finite double or float, null or whitespace-only text, and any other type whose ToString() is blank. Not empty: every decimal, int, long, bool, DateTime and DateTimeOffset value that reaches the operator, including 0 and false. IsNotEmpty is the negation. rule.Value is ignored; IsCompareToField true gives false for both operators. A field unknown to FilterRuleValidator.TryGetFieldKind for which the item also has no value matches neither operator. A price column that was never filled reads as null through FilterRuleEvaluator.GetPropertyValue (above), so it is empty; a zero volume or change of a row with a bar is not.'
    - subject: StartsWith and EndsWith
      value: 'Text and Tag only, OrdinalIgnoreCase. The pattern is rule.Value, or with IsCompareToField the text of the field it names. A null or non-finite left value, or a null or whitespace-only pattern, gives false. Text: the pattern is used as typed (surrounding spaces count). Tag: the pattern is trimmed and tested against each trimmed, non-empty comma- or semicolon-separated token; true when any token matches. A Numeric field does not offer them: the spelling falls to FilterRuleEvaluator as an unknown operator and matches nothing.'
    - subject: Between and NotBetween
      value: 'Numeric only. Value and SecondaryValue parse as decimal (NumberStyles.Any, invariant culture); Between is lower <= x <= upper, NotBetween its negation. Both return false when the field has no number (null, non-finite), when a bound does not parse, when lower > upper, or when IsCompareToField is true.'
    - subject: In and NotIn
      value: 'Text and Tag only, OrdinalIgnoreCase. Value is split at comma and semicolon, entries trimmed and empty ones dropped; an empty list or IsCompareToField true gives false for both. Tag is decided first: true for In when TagMatcher.Contains matches any entry, with a missing Tag read as an empty tag list (so NotIn is true for it). Text: a null or non-finite value gives false for both; otherwise the whole field text must equal an entry.'
  - subject: Filter Rule Validation
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Services/Watchlist/FilterRuleValidator.cs'
    - subject: FilterRuleValidator
      value: 'Strict check for rules typed in by a caller (the evaluator stays lenient). Enums FilterFieldKind (Numeric, Text, Tag) and FilterRuleProblemPart (Field, Operator, Value); FilterRuleProblemReason (UnknownField, OperatorNotValid, ValueNotNumber, TargetFieldUnknown, TargetFieldKindMismatch, EmptyPattern, UnaryCompareNotAllowed, UnaryValueMustBeEmpty, BetweenCompareNotAllowed, BetweenBoundsInvalid, InCompareNotAllowed, InListEmpty); record FilterRuleProblem(Part, Message, FilterRuleProblemReason? Reason = null); Validate sets Reason on every problem it returns. OperatorsFor(FilterFieldKind) returns the read-only spelling lists above (case-insensitive, surrounding spaces ignored, including Equal, NotEqual, and DoesNotContain; Numeric has 23 spellings, Text 25, Tag 26: the comparison spellings above (15, 13, 14), the 6 unary spellings on every kind, the 2 range spellings on Numeric, and the 4 prefix and suffix and 2 list spellings on Text and Tag). NormalizeOperator(string?) canonicalizes aliases and delegates ComparisonOperator enum names (guarded by char.IsLetter against numeric strings "0"/"1") to ComparisonOperatorExtensions.ToSymbolString(). TryGetFieldKind(string?, out FilterFieldKind) is false for an unknown field or alias. FilterRuleProblem? Validate(FilterRule) checks in order: known field; operator valid for the field kind; for a unary operator, IsCompareToField is refused (UnaryCompareNotAllowed) and a Value that is not null or whitespace is refused (UnaryValueMustBeEmpty), and nothing else is checked; for a range operator, IsCompareToField is refused (BetweenCompareNotAllowed) and both bounds must parse with lower <= upper (BetweenBoundsInvalid); for a list operator, IsCompareToField is refused (InCompareNotAllowed) and the list must hold at least one entry (InListEmpty); for IsCompareToField a known field of the same kind (a Tag field may be compared with any field); for StartsWith and EndsWith a Value that is not blank (EmptyPattern); for a Numeric field a number (decimal, NumberStyles.Any, invariant culture). A blank Value stays valid for the Text and Tag comparison operators. FilterRuleValidatorTests pins every spelling to the evaluator behaviour.'
  - subject: Filter Operator Catalog (Editor SSoT)
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Services/Watchlist/FilterOperatorCatalog.cs'
    - subject: FilterOperatorCatalog
      value: 'Single source of truth for watchlist filter operator spellings, canonical editor operator lists, and alias-to-symbol normalization shared by FilterRuleValidator.OperatorsFor (via AcceptedSpellingsFor(FilterFieldKind)) and rule editors. EditorOperatorsFor(FilterFieldKind) returns static Array.AsReadOnly symbol lists: Numeric ["==", "!=", ">", ">=", "<", "<=", "IsEmpty", "IsNotEmpty", "Between", "NotBetween"], Text and Tag ["*=", "!*=", "==", "!=", "StartsWith", "EndsWith", "IsEmpty", "IsNotEmpty", "In", "NotIn"] (throws ArgumentOutOfRangeException for undefined enum values). BinaryEditorOperatorsFor(FilterFieldKind) returns the cached subset for which SupportsFieldComparison is true, in the same order (neither unary, range nor list operators). bool SupportsFieldComparison(string?): arity Binary and not a list operator. bool IsListOperator(string?): In or NotIn. Aliases: IsEmpty = Empty, IsNull; IsNotEmpty = NotEmpty, IsNotNull; StartsWith = ^=; EndsWith = $=. Enum FilterOperatorArity (Unary, Binary, Range) and FilterOperatorArity GetArity(string?): the unary spellings are Unary, Between and NotBetween are Range, everything else including unrecognized text is Binary. bool IsExtendedOperator(string?, FilterFieldKind): true for the unary spellings on every kind, the range spellings on Numeric, and the prefix, suffix and list spellings on Text and Tag; false for every comparison spelling. ToEditorOperator(string? op, FilterFieldKind kind) trims op (null/whitespace -> ""), maps every accepted spelling of AcceptedSpellingsFor(kind) (case-insensitive) onto its canonical symbol with identical FilterRuleEvaluator outcome (surjective onto EditorOperatorsFor(kind)), and returns unrecognized spellings trimmed verbatim rather than substituting another operator.'
  - subject: Ticker Row Metrics Calculator and Model
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Services/Watchlist/TickerRowCalculator.cs and TickerRow.cs'
    - subject: TickerRow
      value: 'Sealed immutable record implementing IFilterableSymbol. Holds symbol, price metrics (CurrentPrice, Change, ChangePercent, DayRange, Volume), and fundamental metrics (TrailingPE, ForwardPE, MarketCap, Sector, Industry, etc.) with exact type and nullability parity to WatchlistItemViewModel. Field catalog: static IReadOnlyList<string> KnownFieldNames (property names and aliases, ordinal ascending; spellings that match only after normalisation are not listed) and static bool TryGetFieldType(string?, out Type) (the underlying type for a nullable property; false for an unknown name); IsKnownField and RequiresCandles are the existing predicates.'
    - subject: TickerRowCalculator
      value: 'Pure calculation static class: TickerRow Compute(string symbol, TickerMetadata? metadata, IReadOnlyList<CandleData> lastBarsAscending). Computes market metrics from the last 2 daily bars and projects fundamental fields from stored metadata, delegating price-dependent derived metrics to FundamentalsCalculator SSoT.'
    - subject: WatchlistColumnRegistry and RS Rating (IBD-style approximation)
      value: 'WatchlistColumnRegistry (`StockAnalyzer.Core/Models/Watchlist/WatchlistColumnRegistry.cs`) defines `Col_RsRating` (MemberName `"RsRating"`, Priority `108`, Title `"RS Rating"`, Category `"PriceVolume"`). Formula (`StockAnalyzer.Core/Analysis/RsRatingCalculator.cs`, IBD-style approximation because IBD official weights are unpublished): over the latest 253 non-null daily closes `(C0, C63, C126, C189, C252)` read in one DuckDB batch query (`IRsRatingClosesProvider` / `DuckDbHeatmapReturnProvider.GetRsRatingClosesAsync`, fallback `EmptyRsRatingClosesProvider`), compute `raw = 0.4 * (C0/C63 - 1) + 0.2 * (C0/C126 - 1) + 0.2 * (C0/C189 - 1) + 0.2 * (C0/C252 - 1)` in `decimal` precision. Symbols with fewer than 253 non-null daily closes, any non-positive close, or decimal overflow are excluded (value `null`, rendered `"-"`, empty map when `M == 0`). For eligible symbols `M`: if `M == 1`, rating = `50`; if `M >= 2`, `rank = (# strictly smaller raw) + 1` and `rating = round(1 + 98 * (rank - 1) / (M - 1))` (`MidpointRounding.AwayFromZero`, range `[1, 99]`; owner decision U-20=A and D-2=A keep this competition rank, so tied symbols share the lower rank and, when every one of `M >= 2` symbols has the same raw score, all of them get `1`, while `M == 1` gets `50`). Universe rule: Tickers tab (`TickerListViewModel`) clears stale cached ratings via `IsSameRsUniverse` upon watchlist switches, computes `RsRating` once after batch hydration using pre-filter `rsUniverseSymbols` (`ComputeRsRatingsAsync` / `PopulateRsRatingsForItemsAsync`), settles pending batches before `ExportColumnData`, and isolates background `ExportGroupColumnData` via `rsRatingOverrides` without mutating displayed `_viewModelCache` rows; Screener (`ScreenerService`, `ScreenerTemplateEvaluator`, `ScreenerViewModel`, `RunScreenerTool`, `IReadOnlyStockAnalyzerGateway.EvaluateScreenerContextAsync`) inspects conditions/templates/`sortBy`/active columns via `ScreenerRsRatingInspector` and computes `IScreenerEvaluationContext` on demand once per scan across the scanned `symbols`, passing `(symbol, evaluationContext)` to `IScreenerValueExtractor` (6-arg overload) and honoring `Offset == 0` in both Core and `ScreenerViewModel` dynamic result columns (LeftHand and RightHand symmetrically), rejecting `offset > 0` or explicit `timeFrame` in `ScreenerConditionBinder` with `INVALID_ARGUMENT`, and returning `null` (`ScreenerEvaluationContext.Empty`) when `asOfDate` is specified to prevent future-rank leakage.'
    - subject: RS Rating reference date and stale exclusion
      value: 'Every consumer (watchlist, screener, MCP) reads through `DuckDbHeatmapReturnProvider.GetRsRatingClosesAsync`, so the rule exists once. The reference date is the latest bar date among the symbols that have all five closes. A symbol whose latest bar is more than `MarketDataSettings.RsRatingMaxStaleCalendarDays` calendar days older than it (a lag equal to the setting is kept) is left out like a symbol with too few closes: value `null`, not counted in `M`, and the ranking of the others is the one they would have without it. The exclusion is logged at `Debug` (counts and reference date, no symbol names).'
    - subject: RS Rating reference date warning
      value: 'A `Warning` is logged when the newest date belongs to one symbol alone and is more than the tolerance above the next newest latest bar (every other symbol was left out because of it): one abnormal future-dated bar looks like this, and so does a single freshly synchronised symbol among stale ones.'
    - subject: RS Rating settings (MarketDataSettings)
      value: 'RsRatingMaxStaleCalendarDays (default 10, hard band 0..366, standard band 3..31) and RsRatingRefreshDebounceMilliseconds (default 500, hard band 0..5000, standard band 100..2000). The default is the POCO initializer (`RsRatingLimits.DefaultMaxStaleCalendarDays`, `RsRatingLimits.DefaultRefreshDebounceMilliseconds`); an absent key keeps it. The bands are the code contract `RsRatingLimits`, compared at startup by `RsRatingSettingsValidator` (through `SettingBandValidation`) from the `StockAnalyzerSettings` constructor: outside the hard band an `ArgumentOutOfRangeException` names the key, between the bands one warning is logged. `IStockAnalyzerSettings.RsRatingRefreshDebounceMilliseconds` is a default interface member that follows the POCO default; `DuckDbHeatmapReturnProvider` reads the stale-days value from `IOptions<MarketDataSettings>` like its data paths and calls `RsRatingSettingsValidator.ValidateMaxStaleCalendarDays` in its constructor, so a value outside the hard band (for example a negative one, which would leave out every symbol) stops it even when it is built before the facade is resolved.'
    - subject: RS Rating refresh in the Tickers grid
      value: 'After a `TickerDataRefreshedMessage` for a symbol of the current RS universe (a sync, or the notes editor which sends the same message), `TickerListViewModel` recomputes the ratings of the cached rows of that universe once after the debounce without a further message (`Task.Delay` on an injectable `TimeProvider`, default `TimeProvider.System`). The old values stay until the new ones arrive. Whoever takes the run''s `CancellationTokenSource` out of the field (the next message, Dispose, or the run itself when it is still the newest) cancels and disposes it, so the two calls never overlap. Every message increments a generation counter; a result that reaches the UI thread after a newer message is dropped. The universe membership test of a message uses a case-insensitive set. The debounce comes from `IStockAnalyzerSettings.RsRatingRefreshDebounceMilliseconds` (null settings: the POCO default).'
    - subject: WatchlistColumnRegistry RS Rating description
      value: 'The column description states the approximation, the pre-filter universe of the selected watchlist and when the cell is blank (fewer than 253 closes, or latest bar older than the allowed days).'
verification:
- 'Tests/StockAnalyzer.Core.Tests/ReadOnly/TickerGroupTreeTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ReadOnly/TickerGroupResolverTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ReadOnly/TickerGroupResolverTimingTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ReadOnly/TickerGroupResolverCharacterizationTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ReadOnly/TickerFilterEvaluatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Watchlist/FilterRuleEvaluatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Watchlist/FilterRuleExtendedEvaluatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Watchlist/FilterRuleValidatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Watchlist/FilterOperatorCatalogTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Watchlist/TickerRowFieldTypeTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Watchlist/TickerRowCalculatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/RsRatingCalculatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/ScreenerServiceRsRatingTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/TickerRowParityTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/TickerGroupParityTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/TickerListViewModelRsRatingTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/TickerListViewModelEditFilterTests.cs'
- 'Tests/McpServer/ListTickerGroupsToolTests.cs'
- 'Tests/McpServer/ListTickersToolGroupIdTests.cs'
- 'Tests/McpServer/RunScreenerToolGroupIdTests.cs'
- 'Tests/McpServer/FilterTickersToolTests.cs'
- 'Tests/McpServer/GroupMembersLookupTests.cs'
- 'Tests/McpServer/ExtractSignalEventsToolTests.cs'
- 'Tests/McpServer/DetectDivergencesToolTests.cs'
- 'Tests/McpServer/ScreenerRsRatingMcpTests.cs'
```

---

## 33. Fundamentals Derived Calculation & Safe Arithmetic SSoT Contract

```yaml
id: api_specification_0219
kind: api
scope: 33. Fundamentals Derived Calculation & Safe Arithmetic SSoT Contract / FundamentalsCalculator, Safe Arithmetic, Domain Metric SSoT
definition:
  items:
  - subject: Overview
    value: 'Defines the single source of truth (SSoT) for financial derived metrics and safe decimal arithmetic operations. Consolidates calculations across FundamentalsCalculator, TickerRowCalculator, and ScreenerValueExtractor to eliminate duplication and prevent numeric overflow.'
  - subject: Safe Arithmetic Primitives
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Services/FundamentalsCalculator.cs'
    - subject: TryMultiply
      value: 'decimal? TryMultiply(decimal? a, decimal? b): Returns null on null input or OverflowException; otherwise returns a * b.'
    - subject: TryDivide
      value: 'decimal? TryDivide(decimal? numerator, decimal? denominator): Returns null on null input, zero denominator, or OverflowException; otherwise returns numerator / denominator.'
    - subject: TryDividePercent
      value: 'decimal? TryDividePercent(decimal? numerator, decimal? denominator): Returns null on null input, zero denominator, or OverflowException; computes (numerator / denominator) * 100m.'
  - subject: Domain Metric SSoT Methods
    items:
    - subject: FiftyTwoWeekHighLow
      value: '(decimal? High, decimal? Low) ComputeFiftyTwoWeekHighLow(IReadOnlyList<CandleData>? candles, decimal? metaHigh, decimal? metaLow)'
    - subject: MarketCap
      value: 'decimal? ComputeMarketCap(decimal? price, decimal? sharesOutstanding, decimal? fallbackMarketCap = null, bool requireNonZeroShares = false)'
    - subject: Valuation Ratios
      value: 'ComputePbr(price, bookValue), ComputePeRatio(price, eps), ComputePegRatio(trailingPe, earningsGrowthRate), ComputePriceToCashFlowRatio(marketCap, operatingCashFlow)'
    - subject: Yields & Margins
      value: 'ComputeDividendYield(price, dividendRate), ComputeEarningsYield(price, trailingEps), ComputeFcfYield(freeCashFlow, marketCap), ComputeFcfMargin(freeCashFlow, totalRevenue), ComputeOperatingCashFlowYield(operatingCashFlow, marketCap)'
    - subject: Debt & Cash Metrics
      value: 'ComputeNetDebt(totalDebt, totalCash), ComputeNetDebtToEbitda(netDebt, ebitda, requirePositiveEbitda = false), ComputeDebtToEquityRatio(totalDebt, totalEquity), ComputeNetDebtEquityRatio(netDebt, totalEquity), ComputeNetCashRatio(totalCash, totalDebt, marketCap) [unified 100x percent scale]'
    - subject: Position & Turnovers
      value: 'ComputePctFromFiftyTwoWeekHigh(currentPrice, fiftyTwoWeekHigh), ComputeFiftyTwoWeekRangePosition(price, low, high), ComputeFloatRatio(floatShares, sharesOutstanding), ComputeMarketCapPerEmployee(marketCap, employees), ComputeTurnoverRate(volume, shares)'
  - subject: Delegation Consumers
    items:
    - subject: FundamentalsCalculator.CalculateDerived
      value: 'Delegates derived metrics calculation to atomic SSoT methods.'
    - subject: TickerRowCalculator.Compute
      value: 'Delegates daily turnovers and 13 price-dependent metrics to atomic SSoT methods, using unified 100x percent scale for NetCashRatio.'
    - subject: ScreenerValueExtractor.GetMetadataValue
      value: 'Delegates fallback derived metrics (PbrCalculated, NetDebtEquityRatio, DebtToEquity, NetDebtToEbitda, FiftyTwoWeekRangePosition, PctFromFiftyTwoWeekHigh, MarketCapPerEmployee) to atomic SSoT methods.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/FundamentalsCalculatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Watchlist/TickerRowCalculatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ScreenerServiceTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/TickerRowParityTests.cs'
```

---

## 34. Multi-Asset Return Statistics & Market Breadth Analysis SSoT Contract

```yaml
id: api_specification_0220
kind: api
scope: 34. Multi-Asset Return Statistics & Market Breadth Analysis SSoT Contract / ReturnStatistics, MarketBreadthCalculator, CrossSectionalMetricCalculator, CrossTabulationCalculator
definition:
  items:
  - subject: Overview
    value: 'Defines Core pure mathematical and statistical calculation engines for multi-asset return statistics and universe market breadth indicators.'
  - subject: ReturnStatistics
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/MathUtils/ReturnStatistics.cs'
    - subject: Methods
      value: 'Calculate(symbolCandles, benchmarkSymbol = null, includeCovariance = false, returnBasis = SimpleReturn, benchmarkCandles = null, timeFrame = D1, holdingPeriodMode = IncludeAll): Computes correlation matrix, sample covariance matrix (N-1 Bessel correction), and benchmark OLS Beta/Alpha/R2 regressions in decimal precision across aligned common trading days without universe benchmark pollution. D1 joins the series on the exact bar date; W1 and MN1 join them on TimeFrameAggregator.PeriodMatchDate (the calendar period start), and the result dates are those period starts.'
    - subject: MultiBarReturnCount
      value: 'CrossAssetStatsResult.MultiBarReturnCount: the number of common dates c_j for which some series own previous-bar date differs from the previous common date c_(j-1) (j = 0: the previous-bar dates of the series are not all equal; W1/MN1 use the period start as the date). Counted on the common dates before the mode is applied; with IncludeAll it is diagnostic only and the statistics are unchanged, a note is added to the result when it is above 0.'
    - subject: HoldingPeriodAlignmentMode
      value: 'StockAnalyzer.Core/MathUtils/HoldingPeriodAlignmentMode.cs: IncludeAll (0, the standard) or StrictEqualHoldingPeriod (1). StrictEqualHoldingPeriod leaves out the common dates marked by ReturnStatistics.FindMultiBarDates (the one definition that also gives MultiBarReturnCount; evaluated once on the common dates before any is left out, so the first common date and the dates after an excluded one are judged on the original sequence) and calculates mean, covariance, correlation, beta, alpha and the aligned returns on the rest. CrossAssetStatsResult.CommonDateCount, StartDate, EndDate, CommonDates, AlignedReturns and BenchmarkAlignedReturns are those of the remaining dates; MultiBarReturnCount stays the count before the mode; ExcludedMultiBarDateCount is the number left out (0 with IncludeAll); HoldingPeriodMode names the mode. With fewer than MinCommonDates remaining the result has no matrices and the MCP tool answers INSUFFICIENT_MARKET_DATA with the number left out. PortfolioRiskCalculator calls the default mode only (owner decisions U-2a to U-2e, 2026-11-18).'
  - subject: MarketBreadthCalculator
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Analysis/MarketBreadthCalculator.cs'
    - subject: Methods
      value: 'Calculate(universeCandles, parameters): Computes Advance/Decline counts, A/D Line, A/D Ratio, McClellan Oscillator (Fast 19 / Slow 39), Summation Index, % Above SMA, New Highs/Lows, TRIN, and CVI across trading day unions with previous bar comparisons. MarketBreadthParameters.TimeFrame (default D1) selects the date axis: the exact bar date for D1, TimeFrameAggregator.PeriodMatchDate (the calendar period start) for W1 and MN1. A window whose maximum close equals its minimum close counts as neither a new high nor a new low (owner decision 2026-11-04, D-10); in any other window a close equal to the extreme still counts. See also api_specification_0223 for chart and Screener precomputed breadth injection (`IMarketBreadthSeriesProvider`, `CoreMcClellanOscillatorIndicator`, `CoreMarketBreadthIndicator`).'
  - subject: CrossSectionalMetricCalculator
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Analysis/CrossSectionalMetricCalculator.cs (pure, `decimal`, no I/O; it uses `OrderStatisticsMath` and never changes it)'
    - subject: Methods
      value: '`Calculate(IReadOnlyList<CrossSectionalObservation>? observations)` returns `IReadOnlyDictionary<string, CrossSectionalScore>` keyed by the trimmed symbol, ignoring case; empty for null, empty or unusable input; nothing throws for data-dependent input. `CrossSectionalObservation(Symbol, Sector, Value)`; `CrossSectionalScore(RankDescending, Percentile, Quartile, SectorMedian, SectorRobustZ)`. Not `RsRatingCalculator` (a 1 to 99 rating with its own rank direction) and not `SeriesSummary.PercentileRankOfLatest` (a time-series rank).'
    - subject: Input order
      value: 'Observations with a blank symbol or a null value are dropped first; over the rest, in input order, the first occurrence of each symbol (trimmed, ignoring case) wins. A blank or white-space sector means no sector; sector labels are trimmed and compared ignoring case. N is the number of kept observations.'
    - subject: Percentile
      value: 'Mid-rank, `decimal`, not rounded: `(less + 0.5 * (equal - 1)) * 100 / (N - 1)` with `less` = number of values strictly smaller and `equal` = number of values equal (the symbol included); N = 1 gives 50 and N equal values give 50. Range [0, 100].'
    - subject: Quartile
      value: 'Bucket of the percentile with half-open bands `[0, 25) -> 1`, `[25, 50) -> 2`, `[50, 75) -> 3`, `[75, 100] -> 4` (constants `QuartileLowerPercentile` 25, `QuartileMiddlePercentile` 50, `QuartileUpperPercentile` 75): a percentile of exactly 25, 50 or 75 belongs to the upper bucket. N = 1 and a universe of equal values give 3; N = 5 distinct values give 1, 2, 3, 4, 4.'
    - subject: RankDescending
      value: 'Competition rank, the largest value is 1: `1 + (number of strictly larger values)`; equal values share the smallest rank of their group.'
    - subject: Sector statistics
      value: '`SectorMedian` = type 7 median of the values of the sector (the symbol included), null without a sector. `SectorRobustZ = (Value - SectorMedian) / (MAD * 1.4826...)` with the raw median absolute deviation (`OrderStatisticsMath.MedianAbsoluteDeviation`, the factor `OrderStatisticsMath.MadToSigmaDecimal`); null without a sector, with fewer than `MinSectorPopulationForRobustZ` (3) valued sector members, for MAD = 0, and on decimal overflow. Every order-statistics call gets its own copy of the sector values because those functions permute their input.'
  - subject: CrossTabulationCalculator
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Analysis/CrossTabulationCalculator.cs (pure; no consumer in a tool or the UI yet; the MCP cross-tabulation tool is deferred)'
    - subject: Methods
      value: '`Calculate(IReadOnlyList<CrossTabItem>? items)` returns `CrossTabResult(RowKeys, ColumnKeys, NonEmptyCells, TotalCount)`; `CrossTabItem(RowKey, ColumnKey, Value)`; `CrossTabCell(RowKey, ColumnKey, Count, Sum, ShareOfTotal)`. Null or empty input gives an empty result; the result is null only when a decimal sum overflows. The tabulation is sparse: a dense matrix is the lookup of `NonEmptyCells` with zero for a missing cell.'
    - subject: Keys
      value: 'A key is trimmed and merged ignoring case; a null or blank key and an explicit "unknown" label (`UnknownKey` = "Unknown") land in the same bucket, labelled with the spelling that occurs first in the input. Row and column keys are sorted ignoring case with an ordinal tie-break; the cells are sorted by row key, then column key.'
    - subject: Cell figures
      value: '`Count` = number of records, `Sum` = exact decimal sum of the values in the unit of the values, `ShareOfTotal = Count / TotalCount` (COUNT-based, in [0, 1], not a share of the sum, not rounded).'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Analysis/CrossSectionalMetricCalculatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/CrossTabulationCalculatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/MathUtils/ReturnStatisticsTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/MarketBreadthCalculatorTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/MathUtils/ReturnStatisticsPeriodAlignmentTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/MathUtils/HoldingPeriodAlignmentModeTests.cs'
- 'Tests/McpServer/HoldingPeriodModeToolTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/MarketBreadthPeriodAlignmentTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Analysis/MarketBreadthFlatWindowTests.cs'
- 'Tests/McpServer/CalculateCrossAssetStatsToolTests.cs'
- 'Tests/McpServer/CalculateMarketBreadthToolTests.cs'
- 'Tests/McpServer/PeriodAlignmentToolTests.cs'
```

---

## 35. Symbol Coverage & Auxiliary Read-Only Gateway SSoT Contract

```yaml
id: api_specification_0221
kind: api
scope: 35. Symbol Coverage & Auxiliary Read-Only Gateway SSoT Contract / SymbolCoverage, TimeFrameCoverage, IReadOnlyStockAnalyzerGateway.GetCoverageAsync
definition:
  items:
  - subject: Overview
    value: 'Defines data models and gateway contracts for non-fetching, read-only inspection of time-series data coverage (bar counts, earliest/latest timestamps per time frame) and metadata presence. The daily file of a symbol is read once per call (W1/MN1 are aggregated from the same bars) and only counts and timestamps are returned; a stored file that cannot be read is reported, not hidden as no data.'
  - subject: SymbolCoverage Model
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/ReadOnly/SymbolCoverage.cs'
    - subject: TimeFrameCoverage
      value: 'Sealed record: TimeFrame (TimeFrame), BarCount (int), EarliestTimestamp (DateTime), LatestTimestamp (DateTime), InvalidBarCount (int, default 0), FirstInvalidBarTimestamp (DateTime?, default null) evaluated via CandleInvariant.IsValidBar.'
    - subject: CandleInvariant Contract
      value: 'StockAnalyzer.Core/Models/CandleInvariant.cs defines CandleViolationCode (HighBelowLow, HighBelowOpen, HighBelowClose, LowAboveOpen, LowAboveClose, NegativeVolume, NonPositivePrice), IsValidBar (CandleData.IsValid() and strictly positive OHLC), Describe, and FormatViolationDetail without repairing stored bars.'
    - subject: SymbolCoverage
      value: 'Sealed record: Symbol (string, canonical), Found (bool), HasMetadata (bool), TimeSeriesLastUpdated (DateTimeOffset?), TimeFrames (IReadOnlyList<TimeFrameCoverage>); init property UnreadableTimeFrames (IReadOnlyList<TimeFrame>, default empty).'
  - subject: Gateway Contract
    items:
    - subject: Interface
      value: 'Task<SymbolCoverage> GetCoverageAsync(string symbol, CancellationToken cancellationToken = default) and GetTimeSeriesLastUpdatedAsync(string? symbol, CancellationToken) (latest stored bar timestamp, e.g. DuckDB MAX(date)) on IReadOnlyStockAnalyzerGateway.'
    - subject: Preconditions and Invariants
      value: 'Validates canonical symbol via RequireCanonical(symbol) throwing ArgumentException on malformed strings or unsupported formula operators (e.g. ''*''). Synthetic custom formula expressions (+, -, /) return dynamic coverage across D1/W1/MN1 via TimeFrameManager with found: false and hasMetadata: false. Pure read-only inspection: queries stored Parquet/DuckDB without disk writes, directory creation, or network fetch. OperationCanceledException propagates.'
  - subject: Unreadable Stored Data
    items:
    - subject: SymbolCoverage.UnreadableTimeFrames
      value: 'The time frames whose stored bars could not be read. They are absent from TimeFrames, so "nothing stored" (absent from both lists) differs from "stored but unreadable" (listed here). Carries no exception text.'
    - subject: Daily file read once
      value: 'When the data service implements IDataReadStatusSource, GetCoverageAsync asks it once for the full D1 history. FileMissing: no time frame is read and both lists stay empty. Unreadable: every supported time frame (D1, W1, MN1) is added to UnreadableTimeFrames and nothing else is read. Read: W1/MN1 are aggregated by TimeFrameManager from those same bars (no second read); a file with the columns and no usable row is Read with no bar, not unreadable. Without the interface each time frame is read as before and a failure other than cancellation lists that time frame as unreadable.'
  - subject: Data Read Status Contract
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Services/IDataReadStatusSource.cs (namespace StockAnalyzer.Core.Services).'
    - subject: Types
      value: 'enum DataReadStatus { FileMissing, Read, Unreadable }; readonly record struct DataReadResult(DataReadStatus Status, IReadOnlyList<CandleData> Candles, int InvalidBarCount = 0, int NonMonotonicBarCount = 0, DateTime? FirstInvalidTimestamp = null); interface IDataReadStatusSource { Task<DataReadResult> LoadCandlesWithStatusAsync(string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken = default); } (count 0 = the whole stored history). Non-destructive bar diagnostics (`InvalidBarCount`, `NonMonotonicBarCount`, `FirstInvalidTimestamp`) are populated via `CandleInvariant.DiagnoseSeries` (continuous futures `=F` exempt from non-positive price warnings).'
    - subject: Implementation and invariants
      value: 'Implemented by ParquetDataService only; IDataService is unchanged and a wrapping data service does not inherit the interface. A failure other than cancellation is logged once and reported as Unreadable; OperationCanceledException is rethrown. The plain LoadCandlesAsync(symbol, timeFrame, count, includePartialBar, ct) keeps its behaviour: the same bars, the same error log, an empty list for a cancelled call, and NotSupportedException for an unsupported time frame before any file is touched.'
  - subject: Cancellable Indicator Calculation Contract
    items:
    - subject: Location
      value: 'StockAnalyzer.Core/Services/Analysis/ICancellableIndicatorCalculation.cs.'
    - subject: Signature
      value: 'Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(IReadOnlyList<CoreCandleData> candles, IEnumerable<CoreIndicatorSettings> settings, IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol, CancellationToken cancellationToken); every parameter is required, so a call with fewer arguments can only mean the plain method.'
    - subject: Implementations
      value: 'AnalysisPipelineService (its plain CalculateIndicatorsAsync delegates with CancellationToken.None) and ReadOnlyStockAnalyzerGateway (forwards the token to a pipeline that implements the interface; any other pipeline is called plain and the token is ignored). IAnalysisPipelineService and IReadOnlyStockAnalyzerGateway are unchanged.'
    - subject: Cancellation points
      value: 'ThrowIfCancellationRequested at the head of the call (also for an empty input) and at the head of each indicator iteration, outside the per-indicator try blocks, so a cancellation never becomes a failed indicator result. An indicator that is already running is not interrupted.'
    - subject: Consumer
      value: 'sa_calculate_indicators passes its token when the gateway implements the interface and checks it between time frames and before it writes the answer.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/ReadOnly/ReadOnlyGatewayTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/ParquetDataServiceLoadCharacterizationTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/ParquetDataServiceReadStatusTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/AnalysisPipelineCancellationTests.cs'
- 'Tests/McpServer/CalculateIndicatorsCancellationBetweenIndicatorsTests.cs'
- 'Tests/McpServer/GetSymbolCoverageToolTests.cs'
- 'Tests/McpServer/ValidateConditionTreeToolTests.cs'
- 'Tests/McpServer/GetTemplateDetailToolTests.cs'
```

---

## 36. Causal Left Matrix Profile & Petitjean DBA Ensemble SSoT Contract

```yaml
id: api_specification_0225
kind: api
scope: 36. Causal Left Matrix Profile & Petitjean DBA Ensemble SSoT Contract / MatrixProfileMath, DtwBarycenterMath, MarketStructureService
definition:
  items:
  - subject: Overview
    value: 'Native C# causal pattern matching and DBA ensemble projection fan without Python IPC when UseDbaEnsemble is enabled.'
  - subject: Math Engines
    items:
    - subject: MatrixProfileMath
      value: 'StockAnalyzer.Core/MathUtils/MatrixProfileMath.cs: ComputeCausalLeftDistanceProfile and FindTopKMatches with exclusion zone ez = max(1, queryLength / 4), causal boundary queryStart - (j + queryLength) >= horizon, and cooperative CancellationToken support.'
    - subject: DtwBarycenterMath
      value: 'StockAnalyzer.Core/MathUtils/DtwBarycenterMath.cs: ComputeEnsemble computes inverse-distance weighted medoid, 5-iteration Sakoe-Chiba DBA barycenter, and weighted 15% / 85% historical analog empirical quantile envelope (not a parametric prediction confidence interval), with CancellationToken support.'
  - subject: Service & Model Contract
    items:
    - subject: SearchSimilarPatternsAsync
      value: 'StockAnalyzer.Core/Services/MarketStructureService.cs: safely extended with optional parameters bool useDbaEnsemble = false, int topKMatches = 5, CancellationToken cancellationToken = default (preserving legacy Python IPC path when false and propagating cancellation cleanly).'
    - subject: PatternOverlayResult
      value: 'StockAnalyzer.Core/Models/MarketStructure/PatternOverlayResult.cs: extended with DbaBarycenterPercentChange, DbaLowerBandPercentChange, DbaUpperBandPercentChange and SuccessWithEnsemble(...).'
  - subject: Drawing & Renderer Contract
    items:
    - subject: DtwProjectionObject & DtwProjectionRenderer
      value: 'DtwProjectionObject adds UseDbaEnsemble (default false), TopKMatches (default 5), UpperBandPath, LowerBandPath exposed via DtwProjectionSettingsPanelDefinition (`DrawingSettingsDialog`) with cancellation-aware `ChartViewModel.ExecuteDtwSearchAsync`; DtwProjectionRenderer uses [ThreadStatic] ProjectionRenderScratch for zero-allocation shaded fan rendering.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/MathUtils/MatrixProfileDbaTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Drawing/DtwProjectionDbaRendererTests.cs'
```

---

## 37. Kalman Projection Engine & Effective Dynamic Period Display

```yaml
id: api_specification_0226
kind: api
scope: 37. Kalman Projection Engine & Effective Dynamic Period Display / KalmanProjectionAnalysis
definition:
  items:
  - subject: '`StockAnalyzer.Core.Analysis.KalmanProjectionAnalysis.CalculateProjection(ReadOnlySpan<decimal> closes, int forecastHorizon, decimal processNoise, decimal measurementNoise, decimal confidenceMultiplier)`'
    value: '`KalmanProjectionResult`. 2nd-order kinematic Kalman filter, state `[price, velocity]`, `F = [[1, 1], [0, 1]]`, extracted unchanged from `KalmanFilterProjectionObject` so the filter and the band math have one home. Price, velocity, gains and variances are `decimal`; the band scale uses `Math.Sqrt` in `double` and `InnovationScale` returns through `IndicatorCalculationHelper.ToDecimalOrNull`.'
  - subject: Constants
    value: '`MinNoise` = `0.00001m` (floor of process and measurement noise), `MinForecastHorizon` = 1, `MaxForecastHorizon` = 100 (the horizon is clamped).'
  - subject: Empty and degenerate input
    value: 'Empty (`IsEmpty`, `SampleCount == 0`) only for 0 closes; one close projects flat without a measurement update; a negative `confidenceMultiplier` is treated as 0. Owner decision D-E = A (2026-11-17): a band or scale value that `IndicatorCalculationHelper.ToDecimalOrNull` rejects (non-finite) makes the engine return `Empty` instead of throwing, and the drawing clears all of its paths. Input domain: prices below about 1e14 (the `decimal` product `y * y`).'
  - subject: '`KalmanProjectedStep` (readonly record struct)'
    value: '`StepOffset` (int, 1-based bars ahead), `ProjectedPrice`, `UpperBand`, `LowerBand` (decimal, price-native).'
  - subject: '`KalmanProjectionResult` (sealed class)'
    value: '`Steps`, `TerminalPosition`, `TerminalVelocity` (price per bar), `TerminalGainPosition` (K0), `TerminalGainVelocity` (K1), `InnovationScale`, `PositionVariance` (P00), `VelocityVariance` (P11), `SampleCount`, `IsEmpty`, static `Empty`.'
  - subject: InnovationScale
    value: 'Price units (owner decision D-C = A'', 2026-11-17). The effective band scale `max(minScale, sqrt(mean(y^2 / S)))` that multiplies `sqrt(P00)` of the propagated covariance. `Q`, `R` (defaults 0.01 / 0.1, editable 0.0001..1.0), `P` and `S` are unit-free (normalised), `y` is in price units, so `sqrt(mean(y^2 / S))` and `minScale = max(0.01, 0.005 * |lastClose|)` are both in price units; the band is proportional to the price level. Data Window row name: `Kalman Band Scale`. The property name `InnovationScale` is unchanged (public API). Band-width calibration by `Q` / `R` is a separate plan.'
  - subject: Consumers
    value: '`KalmanFilterProjectionObject` (`CalculatedResult`, `[JsonIgnore]`; Data Window rows in DRAWING_TOOLS_SPEC.md).'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Analysis/UiExposureBatch2Tests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Drawing/UiExposureBatch2DrawingTests.cs'
```

```yaml
id: api_specification_0227
kind: api
scope: 37. Kalman Projection Engine & Effective Dynamic Period Display / EffectiveDynamicPeriods
definition:
  items:
  - subject: '`IIndicatorResult.EffectiveDynamicPeriods`'
    value: '`IReadOnlyList<decimal?>?`, default interface member returning `null`. The per-bar period series (bars) that drove an indicator through `DynamicPeriodIndicatorId`; `null` when the indicator is not driven. It is a property of the result, not of `ICoreIndicator` (the L2 causality and Screener reflection guards read `ICoreIndicator` properties).'
  - subject: '`IndicatorResult.SetEffectiveDynamicPeriods(IReadOnlyList<decimal?>?)`'
    value: 'Called by `AnalysisPipelineService` (synchronous and asynchronous path) with `chained.DynamicPeriods` after the series is calculated; only the driven indicator receives the periods.'
  - subject: Wrappers
    value: '`SlicedIndicatorResult` (`VirtualSlicedList`) and `ChartDataCoordinator.IndexAlignedIndicatorResult` (`VirtualAlignedList`) forward the periods with the same slicing / alignment as the series.'
  - subject: '`StockAnalyzer.Core.Models.Indicators.EffectiveDynamicPeriodDisplay`'
    value: 'SSoT of the NUMBER only (calculation layer, no UI text). `UnavailableText` = `-`; `Resolve(dynamicPeriodIndicatorId, result)` returns the periods or null; `GetEffectivePeriod(periods, index)` rounds half away from zero and clamps to 1..`int.MaxValue` (null when the value is missing).'
  - subject: '`StockAnalyzer.Avalonia.Common.EffectivePeriodText` (internal)'
    value: 'Localised text (owner decision R-9 = A, 2026-11-17): `Label(localize)` = locale key `DataWindow_Row_EffectivePeriod` (en `Effective Period`, ja the value in ja.json); `Format(periods, index, localize)` = `{N} {unit}` with the unit word from `DataWindow_Unit_Bars` (en `bars`, ja the value in ja.json) or `-`; `N` is formatted with `InvariantCulture`.'
  - subject: Consumers
    value: '`DataWindowViewModel` (folder child, single-series sibling row `{indicator} {label}`, grouped child; localiser = `ILocalizationService`) and `ChartInformationDataProvider.AddEffectivePeriodItem` (localiser = `LocalizationManager.Instance`).'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Analysis/UiExposureBatch2Tests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Drawing/UiExposureBatch2DrawingTests.cs'
```

---

## 38. Series Primitive Rendering Pipeline & Contract API

```yaml
id: api_specification_0228
kind: api
scope: 38. Series Primitive Rendering Pipeline & Contract API / SeriesPrimitiveDescriptor & Primitive Renderers
definition:
  items:
  - subject: '`StockAnalyzer.Core.Models.CoreLineStyle` & `StockAnalyzer.Core.Models.Rendering` Wire Enums'
    value: 'Explicit integer wire values pinned by `SeriesPrimitiveEnumWireContractTests`: `CoreLineStyle` (`Solid = 0..Step = 4`), `SeriesPrimitiveType` (`Line = 0..DynamicStyling = 18`), `AreaBaselineMode`, `StepAlignmentMode`, `VectorInputMode`, `BubbleSizeScaleMode`, `ColorStripScaleMode`, `ColorStripAnchor`, `MarkerSymbolShape`, `StackingSignMode`, `StackingNullMode`, `DynamicStyleMetric`, `NullGapPolicy`, `WaterfallBarKind`.'
  - subject: '`StockAnalyzer.Core.Models.Rendering.SeriesPrimitiveDescriptor` (sealed class)'
    value: 'Visual-only init-property descriptor configuring series mapping (`PrimarySeriesName`, `SecondarySeriesName`, `TertiarySeriesName`, `StackedSeriesNames`), style/alignment (`LineStyle`, `StepAlignment`, `BaselineMode`, `BaselineValue`, `NullPolicy`), scaling (`ScaleDomainMin`, `ScaleDomainMax`, `SegmentWidthRatio`, `FillAlpha`, `DrawBorderStroke`), primitive-specific options (`Vector*`, `Bubble*`, `Strip*`, `Marker*`, `Waterfall*`, `MinStrokeWidthPx`/`MaxStrokeWidthPx`/`MinDynamicAlpha`/`MaxDynamicAlpha`), and `ZOrderOffset`.'
  - subject: '`StockAnalyzer.Core.Models.Indicators.IPrimitiveAwareIndicatorResult`'
    value: 'Interface extending `IIndicatorResult` with default member `IReadOnlyList<SeriesPrimitiveDescriptor>? PrimitiveDescriptors => null`. Forwarded transparently by `SlicedIndicatorResult`, `ChartDataCoordinator.IndexAlignedIndicatorResult`, and `TimeframeAlignedIndicatorResult`.'
  - subject: '`StockAnalyzer.Core.Models.Rendering.SeriesPrimitiveValueRangeHelper.AccumulateRange`'
    value: 'SSoT Y-axis extrema accumulator `(IIndicatorResult result, IReadOnlyList<SeriesPrimitiveDescriptor> descriptors, CoreIndicatorSettings setting, int maxSampleCount, PriceScaleType priceScale, ref decimal minVal, ref decimal maxVal, ref bool hasValue, int offset = 0)`. Excludes `ColorStrip` and auxiliary non-Y channels; evaluates `StackedArea` cumulative totals using `StackingSignMode` and `StackingNullMode`.'
  - subject: '`StockAnalyzer.Avalonia.Views.Chart.Renderers.SeriesPrimitiveRendererRegistry` & `ISeriesPrimitiveRenderer`'
    value: '19 primitive types (`0..18`) across 18 eagerly constructed `IDisposable` renderer instances invoked via `SeriesPrimitiveRenderContext` (carrying `decimal? EffectiveBaselineOverride`): `LinePrimitiveRenderer` (`Line`, `DashedLine`), `AreaPrimitiveRenderer`, `StepLinePrimitiveRenderer`, `HistogramPrimitiveRenderer`, `DotPrimitiveRenderer`, `SplinePrimitiveRenderer`, `HorizontalSegmentRenderer`, `LollipopRenderer`, `BandCloudPrimitiveRenderer`, `FloatingBarRenderer`, `StackedAreaRenderer`, `MarkerSymbolRenderer`, `BubbleRenderer`, `VectorRenderer`, `WaterfallRenderer`, `PositiveNegativeAreaRenderer`, `ColorStripRenderer`, `DynamicStyleLineRenderer`.'
  - subject: '`StockAnalyzer.Core.Models.Rendering.SeriesRenderStyleCatalog` & Visual-Only Style Override Settings'
    value: 'Static SSoT exposing `SelectablePrimitives` (12 user-selectable primitive types in alphabetical display range `Area`..`StepLine`, excluding `ColorStrip` and internal primitives), `NormalizeSeriesName` (`TenkanSen` -> `Main`), `AreSeriesNamesEquivalent`, `FindSeriesConfig` (`OrdinalIgnoreCase`), `NormalizePrimitiveOverride` (restores legacy default selections back to `null` for specialized renderers such as `Volume` and `ParabolicSAR`), `ResolveExplicitPrimitive`, `IsSeriesVisible`, `IsZeroBaselinePrimitive`, `RequiresZeroBaselineInYRange`, and `ShouldExcludeFromYRange`. Paired with visual-only settings on `CoreIndicatorSettings` (`IsMainSeriesVisible`, `MainRenderPrimitive`), `SeriesColorConfig` (`IsVisible`, `RenderPrimitive`, `Duplicate()`), and shared dialog adapter `SeriesStyleEditorAdapter` (`ActiveSeriesStyleRow`, language-cached sorted `GetSortedSelectablePrimitives`).'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Models/SeriesPrimitiveEnumWireContractTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Models/SeriesRenderStyleCatalogTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Views/Chart/Renderers/SeriesPrimitiveRenderersTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/Views/IndicatorSettingsColorStyleUiTests.cs'
```

---

## 39. Smart Money Concepts (SMC) Indicators & Pattern Engine Contract

```yaml
id: api_specification_0229
kind: api
scope: 39. Smart Money Concepts (SMC) Indicators & Pattern Engine Contract / Causal SMC Suite
definition:
  items:
  - subject: Registered `IndicatorType` Entries (`PatternFlagIndicatorCatalog`)
    value: 'Six causal Model P flag indicators (`CorePatternEngineIndicatorBase` subclasses under `StockAnalyzer.Core/Models/Indicators/PatternFlags/Smc/`) registered under `CoreIndicatorCategory.MarketStructure`: `SmcMarketStructureShift` (`BullishMss`/`BearishMss`), `SmcLiquiditySweep` (`BullishSweep`/`BearishSweep`), `SmcOrderBlock` (`DemandOb`/`SupplyOb`), `SmcBreakerBlock` (`BullishBreaker`/`BearishBreaker`), `SmcFairValueGap` (`BullishFvg`/`BearishFvg`), and `SmcInversionFvg` (`BullishIfvg`/`BearishIfvg`). Each exposes hidden `Main` (`{null, 0m, 1m}`) and `Direction` (`{null, -1m, 0m, +1m}`) helper series.'
  - subject: Parameter Hierarchy & Persisted Discriminators (`CoreSmc*Parameter`)
    value: 'Six concrete persisted parameter classes (`CoreSmcMssParameter`, `CoreSmcLiquiditySweepParameter`, `CoreSmcOrderBlockParameter`, `CoreSmcBreakerBlockParameter`, `CoreSmcFvgParameter`, `CoreSmcInversionFvgParameter`) plus two abstract shared bases (`CoreSmcOrderBlockParameterBase`, `CoreSmcFvgParameterBase`). `CoreSmcLiquiditySweepParameter.Validate()` enforces `MinEqualSwingIntervalBars <= MaxEqualSwingIntervalBars` via `ArgumentOutOfRangeException`. Every public `SmcAnalysisEngine.Run*` entrypoint validates parameters fail-fast before scanning.'
  - subject: Causal Pipeline & Buffer Contracts (`SmcAnalysisEngine`)
    value: '`PatternSpecConstants.SmcMinBars = 21` (`GetRequiredWarmupBars() = max(500, ComputeRuntimeMinBars())`). Unilateral EQH/EQL clustering pins `pool.Price = P_1`, orders ties deterministically by `(|diff| min, ConfirmedAtIndex max, PoolId max)`, unifies pool expiry to `ConfirmedAtIndex`, and skips clustering on `LiquidityAtrMultiplier > 0m` without positive context ATR (`DEC-W7`). `SmcOrderBlock` omits internal sweep/displacement/Breaker promotion, `SmcInversionFvg` ignores `FillMode` wick fill prior to closing break, and zone buffers immediately remove terminal entries in reverse scan via `RemoveAtSwapLast` with `(EffectiveAgeAnchor, ZoneId)` capacity eviction.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Indicators/PatternFlag/SmcContractAndBoundaryTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Indicators/PatternFlag/SmcMssAndSweepTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Indicators/PatternFlag/SmcZoneAndImbalanceTests.cs'
- 'Tests/StockAnalyzer.Benchmarks/PatternFlagPerformanceMeasurementTests.cs'
```

---

## 40. Scalable DSL Execution & Workbench Services

```yaml
id: api_specification_0230
kind: api
scope: 40. Scalable DSL Execution & Workbench Services
definition:
  items:
  - subject: 'Dual-Path Contract (`DslExpansionMode` / `CalculatorLimits`)'
    value: '`StandardContract` (default and MCP `sa_evaluate_expressions`) pins `MaxArrayLength = 512`, `MaxArenaElements = 4_096`, `MaxExecutionOps = 10_000`, `MaxMatrixDim = 16`, and `MaxSamples = 2_048`. `ProfileExpanded` (`CalculatorLimits.CreateFromResources`) honors `IPerformanceProfileService` resources up to `500x500` matrices, `MaxArrayLength = 524_288`, `MaxArenaElements = 4_194_304`, `MaxExecutionOps = 10_000_000`, and `MaxNestingDepth <= 256`, backed by `LargeBufferPool<T>` and `DslExecutionBudget.TryConsumeOps(long)`.'
  - subject: '`DslLargeLinearAlgebraMath` & New DSL Functions (`mat_cov_cols`, `mat_corr_cols`)'
    value: 'Delegates `N <= 16` bit-identically to `DslLinearAlgebraMath`; evaluates `N > 16` dense linear algebra, decompositions, `mat_nearest_corr`, and multivariate regression/portfolio/diagnostics under `LargeBufferPool<double>` with `try/finally` return and per-sweep cancellation checks (`ConvergenceFailure` on non-convergence). `mat_cov_cols(X, rows, cols[, ddof])` (`ddof` in `{0, 1}`, default `1`) and `mat_corr_cols(X, rows, cols)` (`rows >= 2`) enforce pre-allocation dimension and `O(rows * cols^2 / 2)` op-budget checks (raising `ExpressionCalculator.Functions` to 796 entries).'
  - subject: '`IDslExecutionService` / `DslExecutionService`'
    signature: 'GetActiveLimits(), EvaluateBatch(DslExecutionRequest, CancellationToken), EvaluateBatchAsync(DslExecutionRequest, CancellationToken)'
    inputs: 'ScalarVariables, ArrayVariables, Expressions, optional SymbolBindings (D1/W1/MN1 via DataServiceTimeFrames.Supported), optional OverrideLimits'
    outputs: 'DslExecutionResult(EffectiveLimits, Results)'
    preconditions: 'EvaluateBatch throws InvalidOperationException when SymbolBindings is non-empty; EvaluateBatchAsync loads chronological OHLCV arrays via IDataService and reserves working memory (LargeMatrixScratchBufferFactor = 3L under ProfileExpanded) via IResourceBudgetCoordinator'
  - subject: '`IDslWorkbenchFileService` / `DslWorkbenchFileService`'
    signature: 'ImportArraysAsync(filePath, maxImportBytes, limits, existingElementCounts, ct), ExportResultsAsync(filePath, rows, expansionMode, ct), static TryParseStrictDecimal'
    constraints: 'Rejects files exceeding maxImportBytes (MaxWorkingMemoryBudgetBytes / 4) before full read, enforces per-array MaxArrayLength and cumulative MaxArenaElements with 1-based line diagnostics, and exports atomically via AtomicFileWriter.WriteStreamAsync (BOM-free UTF-8 LF CSV or indented JSON)'
  - subject: '`DslArraySummary` & `DslArraySummaryResult`'
    signature: 'static DslArraySummary.Calculate(IReadOnlyList<decimal>? values) -> DslArraySummaryResult(Count, Min, Max, Mean, Latest, MeanOverflowed)'
    constraints: 'Single-pass checked decimal calculation without double conversion; returns Count=0 and null extrema/mean on null or empty inputs, and sets MeanOverflowed=true (Mean=null) when checked summation or division overflows decimal.'
  - subject: '`DslFunctionMetadataCatalog`, `DslFunctionCategory`, `DslFunctionReturnKind` & Return Kind Lookup'
    signature: 'DslFunctionMetadataCatalog.Entries, DslFunctionMetadataCatalog.TryGetMetadata(string? functionName, out DslFunctionMetadata metadata), static ExpressionCalculator.GetFunctionReturnKind(string functionName), CalculatorFunctionInfo.ReturnKind'
    constraints: 'Provides SSoT metadata bijection covering every entry in ExpressionCalculator.Functions (1051 entries; with ReturnKind delegating to ExpressionCalculator.GetFunctionReturnKind / CalculatorArrayFunctions.ReturnsArray and "if_gt"/"if_ge"/"if_eq" classified as ScalarOrArray).'
  - subject: '`DslIndicatorBindingCatalog` 2-Partition Registration (Wave-1..Wave-7B, 264 / 290 Target Indicators) & `CoreNatrIndicator` 1-Bar Guard'
    signature: 'DslIndicatorBindingCatalog.Wave1FunctionInfos ([785..793], 9 rows), DslIndicatorBindingCatalog.ExtendedFunctionInfos ([796..1050], 255 rows), DslIndicatorInputRole, DslIndicatorPriceSourceMode, DslIndicatorParameterKind, DslIndicatorUnit, DslIndicatorCostClass'
    constraints: 'Disjoint ExpressionCalculator.Functions index partition: [0..784] (785 frozen v1..v10) + [785..793] (9 Wave1FunctionInfos ind_*) + [794..795] (2 mat_cov_cols/mat_corr_cols) + [796..1050] (255 ExtendedFunctionInfos Wave-2..Wave-7B ind_*, covering W2A/2B and W3-1..W7B-4) = 1051 total DSL functions (787 native + 264 bridged single-ticker date-free indicators out of 290 registered; all 1051 functions callable via sa_evaluate_expressions and DslWorkbench; intermediate Wave-2A/2B milestone [0..803] was 804 prior to Wave-3..Wave-7B adding 247 entries at [804..1050]). Extends DslIndicatorInputRole with Open (CandleData.IsValid pre-check), DslIndicatorPriceSourceMode (ForceClose vs PreserveEngineDefault), DslIndicatorParameterKind (Int, Decimal, Bool, Enum, Double), DslIndicatorUnit (Percent, PercentMinus100To0, IndexPoints, BooleanFlag, SignalFlag), and DslIndicatorCostClass (Light=8, Medium=64, Heavy=256, VeryHeavy=512). Auxiliary high-arity settings follow <= 8-argument curation pinned to Screener defaults, documented in docs/MCP/tools/sa_evaluate_expressions.md. CoreNatrIndicator guards i >= atr.Values.Count so N = 1 yields [null] (resolved as [fill] via SeriesLengthResolution.Exact) without affecting N >= 2.'
  - subject: '`IDialogService.ShowDslWorkbenchAsync`'
    signature: 'Task ShowDslWorkbenchAsync(string? initialSymbol = null)'
    constraints: 'Opens DslWorkbenchWindow modelessly and calls DslWorkbenchViewModel.InitializeInitialSymbol(initialSymbol) with optional default null preserving caller compatibility.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Calculator/DslDualPathExpansionTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/DslScalableT2Tests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/DslScalableT3Tests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/DslScalableT4Tests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/DslArraySummaryTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/DslFunctionMetadataCatalogTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/CalculatorIndicatorBindingCatalogTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/CalculatorIndicatorBridgeTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/CalculatorIndicatorPreCheckTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/CalculatorIndicatorBoundaryTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/CalculatorIndicatorGoldenTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Calculator/CalculatorIndicatorSmallInputTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/DslExecutionServiceTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/DslWorkbenchViewModelTests.cs'
```

## 41. Ticker Note External Write Path

```yaml
id: api_specification_0231
kind: api
scope: 41. Ticker Note External Write Path
definition:
  items:
  - subject: '`INoteExternalWriteService` / `INoteBulkWriteService` / `NoteExternalWriteService` (`StockAnalyzer.Core.Services.Notes`)'
    signature: 'CreateAsync(NoteCreateRequest, string? clientName, ct), UpdateAsync(NoteUpdateRequest, string? clientName, ct), SoftDeleteAsync(Guid id, string expectedRevision, string? clientName, ct) -> NoteWriteResult; IsExternallyCreatedAsync(Guid id, ct) -> bool; INoteBulkWriteService.UpsertAsync(NoteBulkRequest, string? clientName, ct) -> NoteBulkResult'
    inputs: 'NoteCreateRequest(NoteId?, Body, RelatedTicker?, CatalystDate?, ChartAnchorDate?, ChartTimeframe?); NoteUpdateRequest(NoteId, ExpectedRevision, Body?, RelatedTicker?, CatalystDate?, ChartAnchorDate?, ChartTimeframe?, ClearFields); NoteBulkRequest(Items, Mode=Atomic, DryRun=false, AllowOverwriteWithoutRevision=false); NoteClearFields names; NoteWriteSettings(AllowModifyAppNotes = false), section AiIntegration:NotesWrite'
    outputs: 'NoteWriteStatus: Created, AlreadyExists, Updated, Unchanged, Deleted, AlreadyDeleted (Note set); NotFound, InTrash, Conflict, Forbidden, ImageTokenViolation, SchemaNotReady, Busy, Unavailable (Note null); NoteBulkResult(ServiceStatus, DryRun, Mode, Committed, Summary, Results[NoteBulkItemResult with Status Created|Updated|Unchanged|RolledBack|Conflict|Forbidden|Failed, Reason?, Revision?, UpdatedAt?, ContentSha256?, ErrorCode?])'
    errors: 'writes return a status for a locked database (Busy), a constraint violation (Conflict) and I/O, access, format or JSON faults (Unavailable); no exception message or path leaves the service; IsExternallyCreatedAsync throws DataUnavailableException when the database cannot be read and answers false when it is absent or older than schema 4'
    preconditions: 'the database exists and PRAGMA user_version equals the current version (4), otherwise SchemaNotReady and nothing is created (dryRun evaluates NoteBulkPlanner on a read-only connection under the same version == 4 check without taking a write lock)'
    postconditions: 'a successful single or bulk change and its journal rows (one create/update row per Created/Updated item) are committed together via RunInTransactionAsync<T>; atomic bulk rolls back all writes when any item is rejected and emits RolledBack for would-write items while preserving Unchanged metadata; cancellation is observed only before the commit; DefaultTimeout is ConnectionBusyTimeoutMs / 1000, for the opening too; user_version is first read on a read-only connection, so a refused database is not switched to WAL, and read again inside the write transaction (SchemaNotReady and nothing written when it changed meanwhile); CreateAsync with a caller noteId that no note has but a create row names is Conflict and writes nothing; pure 11-step NoteBulkPlanner.Decide enforces single-tool image-token parity (Step 2/6), InTrash, Forbidden, Unchanged, RevisionMismatch, and RevisionRequired identically for live execution and dryRun'
  - subject: 'Notes schema version 4 (`NoteSchemaInitializer`)'
    value: 'adds table NoteExternalChanges(Seq, NoteId, Operation create|update|delete, ClientName, ChangedAt, TickerBefore, TickerAfter, RowBeforeJson, IsApplied) with indexes on NoteId and on pending Seq; Notes and Attachments are unchanged; RowBeforeJson holds the replaced note for update and delete'
  - subject: '`NoteRepository` additions and `NoteRevision`'
    signature: 'static bool HasSameContent(Note stored, Note baseline); Task<Note?> UpdateIfUnchangedAsync(Note note, Note baseline, ct); Task SetPinnedAsync(Guid id, bool isPinned, ct); static string NoteRevision.Of(Note note)'
    constraints: 'HasSameContent compares body, related ticker, chart anchor date, chart time frame, catalyst date (date only) and attachment ids of a note that is not trashed; pin state and UpdatedAt are not compared; UpdateIfUnchangedAsync returns null without writing on a difference and never writes IsPinned; NoteRevision.Of hashes the canonical 11-element UTF-8 JSON array [Id, UpdatedAt, Body, RelatedTicker, CatalystDate(.Date), ChartAnchorDate, ChartTimeframe, IsPinned, IsDeleted, QuotedNoteId, ParentNoteId] to 64 lowercase SHA-256 hex characters, compared ordinally (signature unchanged; UpdateAsync and UpdateNoteKeepingPinAsync unchanged); permanent delete also shapes the journal (next item)'
  - subject: 'Journal of a permanently deleted note'
    value: 'permanent delete, and ExternalNoteChangeApplier when it finishes rows of a note that no longer exists, clear RowBeforeJson of the id, delete its applied update and delete rows, and clear ClientName, TickerBefore and TickerAfter of its applied rows; the create row that stays retires the id; pending rows keep ClientName and their tickers until applied'
  - subject: '`NoteDatabaseConnectionManager` constructor'
    signature: '(ILogger<NoteDatabaseConnectionManager>? logger = null, string? notesDirectoryOverride = null, IDataStorageState? dataStorageState = null, bool pooling = true, int? defaultTimeoutSeconds = null)'
    value: 'pooling and defaultTimeoutSeconds change the connection string only when given; without notesDirectoryOverride the folder is that of NotesDatabaseLocation.Default(), created only while the storage is writable'
  - subject: '`NoteDerivedFields.Apply(Note)`'
    value: 'the one rule for derived values of a saved note (hashtags and links from the body, catalyst date cut to the date); used by the editor and the external writer'
  - subject: '`AttachmentRepository.DeleteIfUnreferencedAsync(IReadOnlyList<Guid>, ct)`'
    value: 'removes file and row of each listed attachment that no note, trashed ones included, refers to'
  - subject: '`NotesDatabaseLocation`'
    signature: 'record(DatabasePath); static FromDirectory(string), Default(); static DefaultDirectoryOverride (test isolation only)'
  - subject: '`ExternalNoteChangeApplier`'
    signature: 'ctor(NoteDatabaseConnectionManager, TickerMetadataNotesCacheSynchronizer, logger?, maxApplyAttempts = DefaultMaxApplyAttempts [12]); Task<long> ApplyPendingAsync(ct)'
    outputs: highest pending Seq read, 0 when nothing is pending
    constraints: 'maxApplyAttempts below MinApplyAttempts (2) throws ArgumentOutOfRangeException; singleton (attempt counts are per instance); a change that needs a cache write takes two passes; the last pass of a row only verifies; nothing is judged while no market data provider is set; reads of the active notes per pass: none when no ticker needs a check, one shared by all checks, and one more per ticker written (a write never uses the copy of the checks, because an edit in the application leaves no journal row); completed rows are marked IsApplied = 1 via UPDATE and retained permanently without row cap or TTL purge (monotonic notes.db growth from RowBeforeJson, except ScrubExternalChangesAsync on permanent delete); per-pass target tickers are deduplicated via Distinct() so cache writes are <= distinct modified tickers while reading active notes per modified ticker (O(|K| * |A_active|); 215 tickers measured at 3,459 ms, full-universe backlog unmeasured); ParquetMarketDataProvider.SaveMetadataToDiskAsync preserves unknown external columns fail-closed outside KnownMetadataColumns (105 columns incl. ColMetadataVersion = 2L) via ReadUnknownColumnNamesAsync/BuildMetadataCopySql (ParquetMetadataUnknownColumnPreservationTests)'
  - subject: 'Cache by canonical ticker'
    signature: 'TickerMetadataNotesCacheSynchronizer.IsNotesCacheCurrentForKeyAsync(string key, ct), RecalculateNotesCacheForKeyAsync(string key, ct); static UserStrategyMetadataRepository.CanStoreNotes(string? ticker)'
    value: 'one selection rule for every cache path (RecalculateNotesCacheAsync, RecalculateAllNotesCachesAsync and the two ForKey methods): the latest CreatedAt among the active notes of every spelling of the canonical ticker; the conversion of all caches writes under the spelling of the selected note'
  - subject: 'Read-only Note diagnostics, journal and trash (`INoteStatusSource` / `INoteJournalSource` / `INoteTrashSource`, `StockAnalyzer.Core.ReadOnly`)'
    signature: 'INoteStatusSource.GetStatusAsync(ct) -> NoteDatabaseStatus; INoteJournalSource.ListChangesAsync(long afterSeq, int limit, bool onlyPending = false, string? ticker = null, ct) -> NoteJournalPage; INoteTrashSource.ListTrashedAsync(int offset, int limit, string? ticker = null, ct) -> NoteTrashPage(TotalMatched, Notes[TrashedNoteRecord], HasMore)'
    value: 'SqliteNoteStatusSource, SqliteNoteJournalSource and SqliteNoteTrashSource share non-pooled read-only connections and ExecuteLongScalarAsync (CultureInfo.InvariantCulture) via SqliteNoteReadOnlyHelper without creating/migrating notes.db and without selecting Body or RowBeforeJson; SqliteNoteJournalSource and SqliteNoteTrashSource return empty pages on missing DB, throw DataUnavailableException(isSchemaUnsupported: true) on schema < 4, and match tickers via SqliteNoteReadOnlyHelper.CanonicalTickerEqualsSql (TickerSymbol.Canonicalize parity: replace(upper(trim(...)), ''.'', ''-'')); SqliteReadOnlyNoteSource maps SQLite Busy/Locked (5/6) via SqliteNoteReadOnlyHelper.IsBusyError to isBusy=true -> SERVER_BUSY while IReadOnlyNoteSource stays unchanged'
  - subject: 'Registration'
    value: 'AddStockAnalyzerNoteWriting() adds NotesDatabaseLocation, NoteWriteSettings, concrete NoteExternalWriteService singleton and both INoteExternalWriteService and INoteBulkWriteService via TryAddSingleton; AddStockAnalyzerReadOnlyCore adds NotesDatabaseLocation, IReadOnlyNoteSource, INoteStatusSource, INoteJournalSource, and INoteTrashSource'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/Notes/NoteExternalWriteServiceTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Notes/NoteExternalWriteServiceBulkTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Notes/NoteBulkPlannerTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Notes/NoteRevisionTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Notes/ExternalNoteChangeApplierTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Notes/NotesCacheForKeyTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/ReadOnly/NoteDiagnosticsSourceTests.cs'
- 'Tests/ReadOnly/NotesDatabaseLocationCompositionTests.cs'
```

## 42. Portfolio External Write Path

```yaml
id: api_specification_0232
kind: api
scope: 42. Portfolio External Write Path
definition:
  items:
  - subject: '`IPortfolioExternalWriteService` / `PortfolioExternalWriteService` (`StockAnalyzer.Core.Services`)'
    signature: 'AddAsync(PortfolioAddRequest, string? clientName, ct), UpdateAsync(PortfolioUpdateRequest, string? clientName, ct), DeleteAsync(Guid id, string expectedRevision, string? clientName, ct) -> PortfolioWriteResult(PortfolioWriteStatus Status, Guid Id, string? Revision, string? ErrorField = null, string? ErrorMessage = null); GetAsync(Guid id, ct) -> PortfolioGetResult(PortfolioWriteStatus Status, PortfolioReadItem? Item)'
    inputs: 'PortfolioAddRequest(Id?, Type, ExecutedAt, Ticker?, Currency, Quantity?, PricePerUnit?, Fee?, CashAmount?, ExchangeRateToUsd?, Notes?, TargetPrice?, StopLoss?); PortfolioUpdateRequest(Id, ExpectedRevision, ExecutedAt?, Currency?, Quantity?, PricePerUnit?, Fee?, CashAmount?, ExchangeRateToUsd?, Notes?, TargetPrice?, StopLoss?, ClearFields); PortfolioClearFields (Notes, TargetPrice, StopLoss, All); PortfolioWriteSettings(AllowModifyAppTransactions = false), section AiIntegration:PortfolioWrite'
    outputs: 'PortfolioWriteStatus: Added, AlreadyExists, Updated, Unchanged, Deleted, AlreadyDeleted, Found, NotFound, Conflict, Forbidden, LedgerInvalid, InvalidArgument, SymbolNotFound, NotReady, Busy, Unavailable; PortfolioReadItem(Transaction Row, string Revision, bool CreatedExternally)'
    preconditions: '<dataRoot>/portfolio.protocol.json exists with {"protocol":1} (created by UserPortfolioRepository or human-run `StockAnalyzer.McpServer --init-portfolio`, never by AI tools), otherwise NotReady without creating Portfolios/ or touching parquet files; note that `<dataRoot>/portfolio.lock` is acquired/created (`ExternalLockTimeout = 5,000 ms -> Busy`) before `CheckProtocolMarkerAsync` checks the marker'
    postconditions: 'Successful mutations rebuild with PortfolioManager.RebuildPortfolio(0m, nextHistory, PortfolioAccountingDefaults.CostBasis), take a pre-swap backup via PortfolioBackupManager (D-10), write external_changes.json as the 5th swap target, and prune to latest 20 numeric backups on commit (deleting partial backup on copy or post-swap failure). Add with retired MCP-deleted id returns Conflict; same values and MCP-created id returns AlreadyExists. Type and ticker are immutable on Update (D-11).'
  - subject: '`PortfolioTransactionRules` (`StockAnalyzer.Core.Services`)'
    signature: 'SupportedCurrencies (USD, JPY, EUR), SupportedTransactionTypes, TryParseExecutedAtWithOffset(text, out executedAt), TruncateToMicrosecondsUtc(value), RoundStored(value), BuildTransaction(...), ValidateNotes(notes), NormalizeAndValidate(PortfolioTransactionInput, DateTimeOffset nowUtc)'
    constraints: 'Single SSoT for currency list, timestamp offset parsing (yyyy-MM-ddTHH:mm:ss[.f{1,7}](Z|+hh:mm|-hh:mm), non-future), 10-decimal rounding (ToStoredDecimal), StorableTextValidator check on Notes, Invariant I1 (PricePerUnit == Price.Amount, Fee == Commission.Amount), and cross-field trade vs cash-flow rules. Shared between EditTransactionDialogViewModel and PortfolioExternalWriteService.'
  - subject: '`PortfolioRevision` and `PortfolioExternalChangeJournal`'
    signature: 'PortfolioRevision.Of(Transaction) -> lowercase hex SHA-256 of canonical UTF-8 JSON array; PortfolioRevision.HasSameValues(left, right) -> excludes id and relatedTransactionId'
    value: 'Portfolios/external_changes.json schema v1 {"version":1,"entries":[{"seq":long,"transactionId":guid,"operation":"add"|"update"|"delete","clientName":string|null,"changedAtUtc":string,"before":row|null}]}; entries stay even if the application later removes rows (D-14), deciding MCP ownership (createdExternally) and retired ids.'
  - subject: 'Spelling Resolution & Unregistered Exit Exception'
    constraints: 'Ticker validated with TickerSymbol.TryCanonicalizeNonSynthetic (canonical lowercase/dot -> uppercase/hyphen; synthetic formulas rejected); open same-side positions with matching canonical symbol win spelling (multiple spellings -> Conflict "ambiguous ticker spelling"), else latest history spelling, else canonical. Unregistered ticker is rejected with SymbolNotFound EXCEPT ExitLong/ExitShort exiting an open position on that side (D-6; SymbolResolver itself is unchanged).'
  - subject: '`PortfoliosLocation` & `PortfolioBackupManager`'
    signature: 'PortfoliosLocation(PortfolioDirectory): FromDirectory(string), Default(), DefaultDirectoryOverride; PortfolioBackups/<n:D8>_<yyyyMMddTHHmmssfffZ>/ retaining top 20 numeric n'
  - subject: 'Registration'
    value: 'AddStockAnalyzerPortfolioWriting() registers PortfoliosLocation, PortfolioWriteSettings, and IPortfolioExternalWriteService with TryAdd; ReadOnlyCore registers only PortfoliosLocation and FileReadOnlyPortfolioSource.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Models/PortfolioTransactionRulesTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/PortfolioExternalWriteServiceTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/PortfolioExternalWriteBackupTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/UserPortfolioRepositoryLockAndLedgerStoreTests.cs'
- 'Tests/ReadOnly/PortfoliosLocationCompositionTests.cs'
```

---

## 43. Point-in-Time Fundamentals & Periodic Rebalance Backtest SSoT Contract

```yaml
id: api_specification_0233
kind: api
scope: Point-in-Time (PIT) fundamentals storage/resolution, filed screener columns, periodic rebalance backtest, and MCP exposure
definition:
  rule: 'PIT fundamentals and periodic rebalance backtests resolve statements strictly by filing-date visibility (`filing_date <= as_of_date`, never future-dated restatements) and preserve raw corporate-action nulls.'
  storage_and_layout:
    - subject: DataDirectoryLayout & FreshInstallLayout
      value: '`PathDiscovery.FundamentalsFolderName` ("Fundamentals") and `DataDirectoryLayout.PersistentDirectoryNames` are synchronized with `StockAnalyzer.Core/FreshInstallLayout.targets` (38 persistent `Data/` subdirectories); Python-owned PIT Parquet stores reside under `Data/Fundamentals/` (such as `{canonicalSymbol}.facts.parquet`).'
    - subject: Read-Only Parquet Sources
      value: '`IReadOnlyFundamentalsSource` (`ParquetFundamentalsSource`) and `ISplitDividendSource` (`ParquetSplitDividendSource`) read `Data/Fundamentals/` and daily price Parquet stores via `DuckDbParquetReadHelper`; `ParquetFundamentalsSource.ReadFactsAsync` fails closed (`FundamentalsReadResult.Unreadable`) if any row has `schema_version != FundamentalItemsCatalog.ExpectedSchemaVersion`, and corporate-action null fields MUST remain `null` and MUST NOT be coerced to `0`.'
    - subject: Offline Python Pipeline & Mapping v2
      value: '`sync_fundamentals_pipeline.py` orchestrates offline Path B extraction (`extract_fundamentals.py`, `mappingVersion: 2`, controlled ASR pattern `^jpcrp030000-asr_E\d{5}-\d{3}$`, `jpcrp_cor:RevenueIFRSSummaryOfBusinessResults` ordered before `jpigp_cor:NetSalesIFRS`, construction `...CNS` 3 tags, and `jpcrp_cor:OperatingRevenue1SummaryOfBusinessResults` fallback) and Path A import (`import_fundamentals.py`) under ordered locks (`Data/Fundamentals/_state/.pipeline.lock` outer -> `.writer.lock` inner), checkpointing accepted filings in `_state/ingested_docs.json`, honoring strict `--dry-run` no-write isolation, and supporting `--ticker` scoping across EDINET and SEC `CIK<digits>` fast pre-filtering.'
  resolution_and_metrics:
    - subject: Point-in-Time Resolution & Derived Metrics
      value: '`PointInTimeResolver` selects the latest filing snapshot on or before `asOfDate` and adjusts share/per-share figures using uncoerced split factors; `FiledMetricsCalculator` computes derived fundamentals strictly in `decimal` (`FiledShareholderYield` unified across all markets; financial-sector rules respected; price-based derived metrics fail closed with `FiledReason.MissingMetadataCurrency` when metadata or `Currency` is absent while pure financial metrics require consistent fact currencies without false `CurrencyMismatch`; `EvaluateMetric` bounds `fiscalOffset` by `MaxFiscalOffset = 100`; `ComputeConsecutiveDividendYears` returns `FiledReason.DividendHistoryIncomplete` at `count == 0` truncation and marks truncated positive dividend/profit counts with `FiledValue.IsLowerBound = true`, compared symmetrically via `ScreenerComparison` and emitted conditionally as `"isLowerBound": true` in `GetFundamentalsTool`).'
    - subject: Screener PIT Columns & FiscalOffset
      value: '`ScreenerFiledColumns`, `ScreenerFiledInspector`, `ScreenerTemplateEvaluator`, and `FiscalOffset` support point-in-time screener filtering and bar-level historical screening via `IScreenerService.ScreenOnBarsAsync`; `IScreenerCatalogProvider.GetCatalogItemsForScreener(includeFiledColumns: false)` defaults filed columns off for GUI stability while enabling them for MCP/evaluation callers.'
  rebalance_and_mcp:
    - subject: Periodic Rebalance Backtest Engine
      value: '`IRebalanceBacktestService` (`StockAnalyzer.Core/Services/Backtest/Rebalance/`) executes schedule-driven multi-asset rebalance simulations using `IScreenerService.ScreenOnBarsAsync`, separates delisting from temporary trading halts, defers sell execution on non-positive fill prices (`fillPrice <= 0m` increments `NoExecutionBarSellDeferredCount`), and leaves existing single-symbol/portfolio backtests unchanged.'
    - subject: MCP Server Exposure
      value: '`GetFundamentalsTool` (`sa_get_fundamentals`, `core` profile: 11->12) and `RunRebalanceBacktestTool` (`sa_run_rebalance_backtest`, `backtest` profile: 5->6) expose PIT fundamentals and rebalance backtesting read-only through `IReadOnlyStockAnalyzerGateway` (50 read-only tools total, 80 active domain tools with all opt-in write/execution/discussion flags), enforced by `McpLimits` and `tools/list` size contracts.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Common/DataDirectoryLayoutTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Backtest/RebalanceBacktestTests.cs'
- 'Tests/McpServer/GetFundamentalsToolTests.cs'
- 'Tests/McpServer/RunRebalanceBacktestToolTests.cs'
- 'Tests/McpServer/RunScreenerToolTests.cs'
- 'Tests/test_fundamentals_pipeline.py'
- 'Tests/test_fundamentals_extract.py'
- 'Tests/test_fundamentals_import.py'
- 'Tests/test_fundamentals_coverage.py'
```

## 44. Ticker Dashboard Signal Conditions

```yaml
id: api_specification_0234
kind: api
scope: Signal conditions of the Ticker Dashboard (`EditTickerNotesDialog`), their evaluation and their saved status
source:
- 'StockAnalyzer.Core/Services/Screener/SignalBundleEvaluator.cs'
- 'StockAnalyzer.Core/Services/Screener/ScreenerScanRules.cs'
- 'StockAnalyzer.Core/Models/Screener/SignalConditionNode.cs'
- 'StockAnalyzer.Core/Models/Screener/BundledSignalCondition.cs'
- 'StockAnalyzer.Avalonia/ViewModels/Dialogs/EditTickerNotesDialogViewModel.cs'
- 'StockAnalyzer.Avalonia/Common/ScreenerUnavailableText.cs'
definition:
  rule: 'A signal condition is a Screener condition and is evaluated by the Screener (`ISignalBundleEvaluator` over `IScreenerService`): same catalog, side time frames, comparison symbols, ranked columns, universe breadth, bar history and answers.'
  terms:
    - subject: Bundle
      value: '`BundledSignalCondition`: an AND/OR tree of `ScreenerIndicatorEntry` conditions (the Screener Filters tree and its rules: a disabled condition is absent), with one target (Long, ExitLong, StopLossLong, Short, ExitShort, StopLossShort). A bundle without an enabled condition is never met (`SignalBundleConditions.From`).'
    - subject: Saved structure
      value: '`Conditions` is the only store of the entries (depth-first order of the leaves). `Structure` (`SignalConditionNode`: `Operator` 0 = And / 1 = Or, optional `Name`, and either `Entry` = index into `Conditions` or `Children`) is written only when the tree is more than a root AND of conditions, so a plain bundle and a file written before this property are the same. It is valid only when the root is a group, every node is either a leaf or a group, the operator is defined and every index is named exactly once (`SignalBundleStructure.ToTree`). An invalid structure is never replaced by the AND of the entries: the bundle is ConditionLimit and the file is not changed by reading it. A version without this property reads the AND of all entries: for a tree this version can evaluate it can miss a hit but never reports one the tree would not. A set that is ConditionLimit here (an empty nested group, an unreadable structure) can read True there, and saving the sets there drops `Structure` for good.'
    - subject: Draft editing
      value: 'The draft on the Dashboard is `ScreenerConditionTreeViewModel` shown by `ScreenerConditionTreeView`, with the configured tree limits. Save Signal does nothing while the draft has no enabled condition; otherwise it stores the tree and empties the draft. Editing a registered set moves its whole tree back to the draft (`IndicatorRegistrationViewModel.LoadConditionTree`); a set whose structure cannot be read or exceeds the limits stays registered, the draft is unchanged and a notification says why.'
    - subject: Target flag
      value: 'For a target with at least one bundle: true when any of its bundles is met. A target without a bundle keeps the value chosen by the user. After an evaluation the first met target, in the order Long, ExitLong, StopLossLong, Short, ExitShort, StopLossShort, is selected without changing the other flags (no met target: the selection stays); a selection made by the user sets that flag and clears the other five.'
  signature:
    - subject: Evaluator
      value: '`ISignalBundleEvaluator.EvaluateAsync(string symbol, IReadOnlyList<IScreeningCondition> conditions, CancellationToken ct)` returns one `SignalOutcome(bool IsHit, ScreenerUnavailableReason? Unavailable, string? Argument)` per condition, in the same order. An empty list returns an empty result without reading anything. `Unavailable` null: evaluated, `IsHit` is the answer. Otherwise `IsHit` is false and `Argument` fills the placeholder of the message.'
    - subject: Conditions
      value: '`SignalBundleConditions.From(bundle)` returns the `IScreeningCondition` of a bundle over copies of its entries.'
    - subject: Scan faults
      value: '`IScreenerService ReportingSymbolFaults(Action<string, Exception> onSymbolFault)` returns a screener whose scans (side frames included) call the callback, possibly on a scan thread, for each symbol whose evaluation threw; the scan still counts that symbol as not met and returns the same lists. The default implementation throws `NotSupportedException`. The evaluator scans through it.'
    - subject: Registration
      value: 'Singleton in `StockAnalyzer.Avalonia/ServiceCollectionExtensions.cs`; constructor takes `IScreenerService`, `IMarketDataProvider`, `IStockAnalyzerSettings`, optional `IRsRatingClosesProvider` and logger. Nothing is cached between calls.'
    - subject: Errors
      value: 'Cancellation propagates as `OperationCanceledException`. A failed read or inspection of one condition, and a scan in which the symbol''s evaluation threw (see Scan faults), is EvaluationFailed for that condition (logged), never "False"; if the call itself throws, the Dashboard marks every bundle EvaluationFailed. A fault already absorbed inside the calculation is not seen here: `ScreenerValueExtractor` gives no value, a failed metadata read gives empty metadata, and a failed precompute of the filed (point-in-time) columns leaves them without a value (`ScreenerService.EvaluateFiledColumnsAsync`), so the condition is not met, as in the Screener. The Dashboard catalog does not offer filed columns; only a loaded template can bring one.'
  evaluation:
    - subject: Per bundle
      value: 'One scan of the one symbol. Daily-only conditions use `ScreenAsync` with the comparison bars of `LoadComparisonCandlesAsync`; conditions with a weekly or monthly side use `ScreenWithSideFramesAsync` with `ScreenerBarSelection.DefaultCompleteBarsOnly` (an unfinished last period is left out).'
    - subject: Ranked values (RS Rating, relative columns)
      value: 'Ranked among every ticker of `IMarketDataProvider.GetAvailableTickersAsync` plus the evaluated symbol, never among the symbol alone: an empty or unreadable ticker list, no RS Rating closes provider, a failed RS Rating computation or a metric that could not be scored is UniverseUnavailable. The RS Rating column of the Tickers tab ranks the selected watchlist, so the two numbers may differ.'
    - subject: History length
      value: '`ScreenerHistoryRequirements.GetRequiredCandleCount` of the condition, as in the Screener (not the whole stored history).'
    - subject: When it runs
      value: 'Only while the Dashboard is open: after the bars of the symbol are loaded and after a bundle is added, edited or removed. A newer evaluation cancels the older one, whose result is discarded. Save and Apply store the fields at once and store the evaluated statuses when the running evaluation ends. The Tickers grid shows the saved values.'
    - subject: Stored strategy before Save
      value: 'Save and Apply are disabled (`IsStrategyLoaded` false) until the stored strategy of the shown symbol has been read with `UserStrategyMetadataRepository.GetStrategyAsync`, on opening and after every symbol change; the read of a replaced symbol is not applied. The stored values fill only what is still empty (a value handed over by the opening row or typed meanwhile stays), and showing stored flags clears none of them. When the stored data cannot be read, Save and Apply stay disabled and the footer says so (`Dashboard_StrategyLoadFailed`).'
    - subject: What Save writes, and the Tickers rows
      value: 'The Dashboard is the only writer of its result: Save and Apply write the ticker it shows, which can differ from the row that opened it (typed symbol, or Sync). That row writes nothing: `IDialogService.ShowEditTickerNotesDialogAsync` takes a parameterless `onSave`, called after each Save or Apply, and the row re-reads its own ticker (`WatchlistItemViewModel.ReloadStrategyMetadata`: prices, flags, Notes, Reminder, tooltips). Every row is also re-read when `UserStrategyMetadataRepository.StrategyChanged` names its ticker; the name has `.` replaced by `-`, so rows are matched with `UserStrategyMetadataRepository.IsChangedTicker(symbol, changedTicker)`, ignoring case and with `.` equal to `-` (`7203.T` and `7203-T` are both re-read).'
  status:
    - subject: StatusText and IsHit (saved)
      value: '"True", "False", or "-" when the bundle could not be evaluated (IsHit false). `StatusReason` holds the localized reason of "-" and is not saved.'
    - subject: Reasons (`ScreenerUnavailableReason`, first match wins)
      value: 'NoDailyBars; ConditionLimit (Offset, tree depth or node limit, an empty nested group, or an unreadable saved structure); TwoTickerOffDaily; ComparisonSymbolRequired; ComparisonWithOtherFrames; TooManyComparisonSymbols (these four are `ScreenerScanRules.FirstViolation`, shared with the Screener tab); ComparisonSymbolMissing; UniverseUnavailable; EvaluationFailed. A side without a value for another reason (warm-up, breadth group not set, missing metadata, or a window of dates the comparison symbol does not cover) is simply not met, as in the Screener.'
    - subject: Detection and messages
      value: 'NoDailyBars: the symbol is blank or its one-bar D1 read is empty (all bundles). Order of the checks: daily bars, limits and structure, `ScreenerScanRules.FirstViolation`, ranked values, then comparison bars at the scan. The localization key of each reason is `ScreenerUnavailableText.KeyOf`.'
verification:
- 'Tests/StockAnalyzer.Core.Tests/Services/Screener/SignalBundleEvaluatorTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/EditTickerNotesDialogSignalTests.cs'
- 'Tests/StockAnalyzer.Core.Tests/Services/Screener/SignalConditionNodeTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/EditTickerNotesDialogConditionTreeTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/TickerListViewModelTests.cs'
- 'Tests/StockAnalyzer.Avalonia.Tests/ViewModels/EditTickerNotesDialogStrategyLoadTests.cs'
```
