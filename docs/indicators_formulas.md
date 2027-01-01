# Technical Indicator Formula Reference

```yaml
id: indicators_formulas_0001
kind: formula
scope: Technical Indicator Formula Reference
definition:
  items:
  - subject: Last Updated
    value: '2026-12-03'
  - subject: Target
    value: StockAnalyzer.Core/Models/Indicators/ (every type registered in the IndicatorType enum)
  - subject: Purpose
    value: Document the formulas of all technical indicators in detail
```

```yaml
id: indicators_formulas_0001_main_key
kind: formula
scope: Technical Indicator Formula Reference / Series Naming Convention
definition:
  items:
  - subject: Internal Key vs Public MCP Alias
    value: '`"Main"` is an internal series key (`IndicatorResult.MainSeriesName`). Multi-series and block-chart indicators expose public MCP `outputSeriesName` identifiers (`docs/ReferenceManual/09_indicator_catalog.md` / `sa_get_capabilities`), noted parenthetically in their sections below.'
```

---

## 📊 Implemented Indicators

| Indicator Name | English Name | Category | Display Location |
|:---|:---|:---|:---|
| SMA | Simple Moving Average | Trend | Main chart |
| EMA | Exponential Moving Average | Trend | Main chart |
| KAMA | Kaufman Adaptive Moving Average | Trend | Main chart (Overlay) |
| AMA | Adaptive Moving Average | Trend | Main chart (Overlay) |
| ER | Kaufman Efficiency Ratio | Oscillator | Sub-chart |
| BB | Bollinger Bands | Volatility | Main chart |
| Envelope | Envelope | Volatility | Main chart (Overlay) |
| Psych | Psychological Line | Oscillator | Sub-chart |
| RSI | Relative Strength Index | Oscillator | Sub-chart |
| MACD | Moving Average Convergence Divergence | Momentum | Sub-chart |
| SAR | Parabolic SAR | Trend | Main chart (Overlay) |
| TLB | Three Line Break | Trend (non-time-series) | Main chart |
| Renko | Renko Chart | Trend (non-time-series) | Main chart |
| Kagi | Kagi Chart | Trend (non-time-series) | Main chart |
| P&F | Point & Figure | Trend (non-time-series) | Main chart |
| ReverseWatch | Reverse Watch | Cycle (XY curve) | Main chart |
| Volume | Volume | Volume | Main chart |
| CoreVolume | Core Volume | Volume | Main chart (Sub-Panel integration) |
| DPO | Detrended Price Oscillator | Oscillator | Sub-chart |
| RVI | Relative Vigor Index | Oscillator | Sub-chart |
| MESA | MESA Adaptive Moving Average | Trend | Main chart |
| BOS/CHoCH | Market Structure | Pattern recognition | Main chart (Overlay) |
| Granville | Granville's Law | Oscillator/Signal | Sub-chart |
| Entropy | Shannon Entropy | Volatility/Chaos | Sub-chart |
| Hurst | Hurst Exponent | Statistical mechanics | Sub-chart |
| Garch11 | GARCH(1,1) | Volatility/Statistics | Sub-chart |
| ParkinsonVolatility | Parkinson Volatility | Volatility | Sub-chart |
| RogersSatchellVolatility | Rogers-Satchell Volatility | Volatility | Sub-chart |
| SkewnessKurtosis | Skewness / Excess Kurtosis | Statistics | Sub-chart (hidden in add UI, backward compatibility maintained) |
| Skewness | Sample Skewness (G1) | Statistics | Sub-chart |
| Kurtosis | Sample Excess Kurtosis (G2) | Statistics | Sub-chart |
| JarqueBera | Jarque-Bera Normality Test | Statistics | Sub-chart (fixed 0..1) |
| LjungBoxQ | Ljung-Box Autocorrelation Test | Statistics | Sub-chart (fixed 0..1) |
| ADFStationarity | Augmented Dickey-Fuller Test | Statistics/Econometrics | Sub-chart |
| VarianceRatio | Lo-MacKinlay Variance Ratio | Statistics | Sub-chart |
| DownsideDeviation | Downside Deviation | Volatility | Sub-chart |
| BipowerVariation | Bipower Variation / Jump | Volatility | Sub-chart |
| CornishFisherVaR | Cornish-Fisher VaR | Volatility/Statistics | Sub-chart |
| QuantileBands | Quantile Bands | Trend | Main chart (Overlay) |
| TheilSenRegression | Theil-Sen / Siegel Regression | Trend | Main chart (Overlay) |
| Fourier | Fourier Transform | Signal processing | Sub-chart |
| FFTCycle | Dominant Cycle | Signal processing | Sub-chart |
| FFTTrendFilter | FFT Trend Filter | Trend | Main chart (Overlay) |
| IFFTInstantaneousPhase | IFFT Instantaneous Phase | Signal processing | Sub-chart |
| IFFTInstantaneousAmplitude | IFFT Instantaneous Amplitude | Signal processing | Main chart (Overlay) |
| IFFTBandPassFilter | IFFT Band-Pass Filter | Signal processing | Sub-chart |
| SSA | Singular Spectrum Analysis | Trend | Main chart (Overlay) |
| SSAResidualBand | SSA Residual Volatility Band | Volatility | Main chart (Overlay) |
| SSACycle | SSA Dominant Cycle Extractor | Oscillator | Sub-chart |
| SSAEntropy | SSA Spectral Concentration Entropy | Oscillator | Sub-chart |
| Hilbert | Hilbert Transform | Signal processing | Sub-chart |
| True High | True High | Volatility | Main chart (Overlay) |
| True Low | True Low | Volatility | Main chart (Overlay) |
| True Range | True Range | Volatility | Sub-chart |
| ARIMA | Autoregressive Integrated Moving Average | Statistics/Econometrics | Main chart (Overlay) |
| HoughTrendStrength | Hough Transform Trend Strength | Geometry/Oscillator | Sub-chart |
| HoughTrendAngle | Hough Transform Trend Angle | Geometry/Trend angle | Sub-chart |
| Price | Price Line Overlay | Price series | Main chart (Overlay) |
| VIDYA | Variable Index Dynamic Average | Trend | Main chart (Overlay) |
| Rolling VWAP | Rolling Volume Weighted Average Price | Volume/Trend | Main chart (Overlay) |
| Watchlist | Advanced Watchlist Columns | Portfolio | Sub-panel/List |
| Autocorrelation | Rolling Pearson Autocorrelation | Oscillator/Cycle | Sub-chart |
| ClothoidOscillator | Clothoid Oscillator | Oscillator | Sub-chart |
| ClothoidMovingAverage | Clothoid Moving Average | Trend | Main chart (Overlay) |
| CrossCorrelation | Cross-Correlation Function | Statistics/Econometrics | Sub-chart |
| RollingBeta | Rolling Beta | Statistics/Econometrics | Sub-chart |
| RollingAlpha | Rolling Alpha | Statistics/Econometrics | Sub-chart |
| RollingRSquared | Rolling R-Squared | Statistics/Econometrics | Sub-chart |
| Ratiocator | Ratiocator (Relative Strength Ratio) | Oscillator | Sub-chart |
| CointegrationSpread | Cointegration Spread | Statistics/Econometrics | Sub-chart |
| PairRatio | Pair Ratio (A/B) | Statistics/Econometrics | Sub-chart |
| PairSpread | Pair Spread (A-B) | Statistics/Econometrics | Sub-chart |
| CrossTickerDtw | Cross-Ticker DTW (2-symbol comparison DTW) | Statistics/Econometrics | Sub-chart |
| PACF | Partial Autocorrelation Function | Statistics/Econometrics | Sub-chart |
| RankCorrelation | Rank Correlation | Statistics/Econometrics | Sub-chart |
| MansfieldRS | Mansfield RS (Mansfield Relative Strength) | Statistics/Econometrics | Sub-chart |
| McClellanOscillator | McClellan Oscillator (Universe Breadth) | Statistics/Econometrics | Sub-chart |
| MarketBreadth | Market Breadth (Universe Market Breadth) | Statistics/Econometrics | Sub-chart |
| ThrustContinuity | Thrust Continuity | Trend | Sub-chart; BodyRatio in Data Window |
| WilliamsFractal | Williams Fractal | Pattern recognition | Sub-chart (directional flags) |
| RsiFailureSwing | RSI Failure Swing | Pattern recognition | Sub-chart (directional flags) |
| GapRecovery | Gap Recovery | Trend | Sub-chart; NewestFillAge, MaturedHit and Probability in Data Window |
| BreakoutPersistence | Breakout Persistence | Trend | Sub-chart (HighRate and LowRate); AdverseRatio in Data Window |
| ConfirmedLegs | Confirmed Legs | Trend | Main chart (confirmed price dots); other series in Data Window |
| OscillatorConfirmation | Oscillator Confirmation | Oscillator | Sub-chart |
| ResidualChannel | Residual Channel | Trend | Main chart (Fit, Upper and Lower) |
| ReturnHistogram | Return Histogram | Math | Sub-chart (Count); Frequency and CurrentBin in Data Window |
| CausalHaar | Causal Undecimated Haar (One-Sided) | Math | Main chart (Approximation); Detail in Data Window |
| CalendarReturns | Calendar Returns | Math | Sub-chart (Samples); Mean and WinRate in Data Window |
| SwingChannel | Swing Channel | Trend | Main chart (Support and Upper); Break in Data Window |
| FibonacciMap | Fibonacci Map | Trend | Main chart (Retrace and Extension); TimeHit in Data Window |
| GannMap | Gann Map | Trend | Main chart (Ray, SquareUp and SquareDown); Balance and Cross in Data Window |
| LiquidityMap | Liquidity Map | Volume | Price overlay (BuyLevel, SellLevel); five named outputs in Data Window |
| RangeImpulse | Range Impulse | Trend | Main chart (Equilibrium); Position, PremiumSide and Impulse in Data Window |
| SpreadVolume | Spread Volume | Pattern recognition | Sub-chart (directional flags) |
| TripleReversal | Triple Reversal | Pattern recognition | Sub-chart (directional flags) |
| BoundaryBreakout | Boundary Breakout | Trend | Sub-chart (seven individual shape histograms; hidden in add UI, backward compatibility maintained); Shape and Break retained in Data Window |
| Rectangle | Rectangle | Pattern recognition | Sub-chart (2-color Breakout Signal histogram, [-1.2, 1.2], zero baseline); Formation retained in Data Window |
| RisingWedge | Rising Wedge | Pattern recognition | Sub-chart (2-color Breakout Signal histogram, [-1.2, 1.2], zero baseline); Formation retained in Data Window |
| FallingWedge | Falling Wedge | Pattern recognition | Sub-chart (2-color Breakout Signal histogram, [-1.2, 1.2], zero baseline); Formation retained in Data Window |
| AscendingTriangle | Ascending Triangle | Pattern recognition | Sub-chart (2-color Breakout Signal histogram, [-1.2, 1.2], zero baseline); Formation retained in Data Window |
| DescendingTriangle | Descending Triangle | Pattern recognition | Sub-chart (2-color Breakout Signal histogram, [-1.2, 1.2], zero baseline); Formation retained in Data Window |
| SymmetricTriangle | Symmetric Triangle | Pattern recognition | Sub-chart (2-color Breakout Signal histogram, [-1.2, 1.2], zero baseline); Formation retained in Data Window |
| Pennant | Pennant | Pattern recognition | Sub-chart (2-color Breakout Signal histogram, [-1.2, 1.2], zero baseline); Formation retained in Data Window |

---

## Advanced Watchlist Columns

### 📋 Overview

```yaml
id: indicators_formulas_0002
kind: formula
scope: Advanced Watchlist Columns / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Displays key performance indicators computed from the latest candle (Parquet data) of each individual symbol.
```

### Formulas

```yaml
id: indicators_formulas_0003
kind: formula
scope: Advanced Watchlist Columns / 🧮 Formulas
definition:
  items:
  - subject: 1. Price Change (Day-over-Day Change)
  - subject: Previous bar (latest-1)
    value: The 1 bar immediately preceding the latest bar on the daily bars (TimeFrame.D1, ascending time order) of the same symbol. Weekends and holidays have no bars and are skipped.
  - subject: Unit
    value: Change is in price units (the currency of the symbol), and ChangePercent is in percent. Computation uses decimal.
  - subject: When there is no previous bar
    value: Change = 0, ChangePercent = 0 (displayed as "-" on screen).
  - subject: When the close of the previous bar is 0
    value: 'Change = latest close − 0, ChangePercent = 0. When the close of the previous bar is negative, divide directly (for example, a change from −40 to −20 yields Change = +20, ChangePercent = −50). Set ChangePercent = 0 only when 0 (owner decision on 2026-10-14).'
  - subject: Open
    value: Not used. Changed from "Close - Open" to change from previous close on 2026-10-14 (aligned with the same definition as the Data tab and screening checks).
  - subject: Target
    value: Change / Change % columns of the Tickers tab, Screener results table, screening checks (Change / Change % in the column category), day-over-day change in the Data tab (time-series charts), and Chg in the chart info object. The single definition is StockAnalyzer.Core.Utilities.PriceChange (FromCloses / FromPreviousClose). The Data tab for Renko, Point and Figure, Kagi, and Three Line Break computes the difference from the element 1 step prior in the drawing series using the same formula (FromCloses).
```

[indicators_formulas_resource_001](formula_code_reference_policy.md#indicators_formulas_resource_001)

```yaml
id: indicators_formulas_0004
kind: formula
scope: Advanced Watchlist Columns / 🧮 Formulas
definition:
  items:
  - subject: Close[latest]
    value: Close of the latest Parquet candle
  - subject: Close[latest-1]
    value: Close of the immediately preceding candle
  - subject: 2. Price Change Percent (Day-over-Day Change Percentage)
```

[indicators_formulas_resource_002](formula_code_reference_policy.md#indicators_formulas_resource_002)

```yaml
id: indicators_formulas_0005
kind: formula
scope: Advanced Watchlist Columns / 🧮 Formulas
definition:
  items:
  - subject: 3. OHLCV
  - value: Displays the candle data value as-is.
```

---

## Reverse Watch

### 📋 Overview

```yaml
id: indicators_formulas_0533
kind: formula
scope: Reverse Watch / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Curve of price average and volume average on the XY plane (drawn on the main chart). Indicates which of 8 sectors of 45 degrees each point falls into (phases Phase1~Phase8).
  - subject: Computation Location
    value: StockAnalyzer.Core/Services/Analysis/ReverseWatchAnalysisService.cs (curve), ReverseWatchSectors.cs (mapping from sector to phase). The drawing side only handles angle calculation (angle from screen coordinates).
  - subject: Causality
    value: Each point uses only the past period bars up to that day (does not reference future bars).
```

### Formulas

```yaml
id: indicators_formulas_0534
kind: formula
scope: Reverse Watch / 🧮 Formulas
definition:
  items:
  - subject: Input
    value: Candlesticks in chronological order (strictly increasing dates), period (number of bars, positive integer, default 25 = ChartConstants.DefaultReverseWatchPeriod), isMaBased (default true), isLogScaleVolume (default false), dataCount (all points if less than or equal to 0, trailing dataCount points if positive).
  - subject: Price Average PriceAverage
    value: 'If isMaBased = true, simple moving average of the close of the most recent period bars; if false, close of the current bar (unit - price, price unit of the symbol).'
  - subject: Volume Average VolumeAverage
    value: 'If isMaBased = true, the simple moving average of volume over the most recent period bars; if false, the volume of the bar. When isLogScaleVolume = true, apply log10(max(1, value)) (unit - order of magnitude of share count, dimensionless). Price and volume use the same period (they do not have separate periods).'
  - subject: Point Range
    value: The first point is the bar at index = period − 1. No points are created from less than period bars. Point count = bar count − period + 1.
  - subject: Bounds and Center
    value: Bounds are constructed from the minimum and maximum of price average and volume average over the target window (the last dataCount points, or all points if dataCount ≤ 0). When minimum equals maximum, expand using the minimum range coefficient of ChartConstants. Add BoundsPaddingPercent margin to the bounds. Center = (minimum + maximum) / 2, radius r = (maximum − minimum) / 2 (when 0, use 1).
  - subject: Angle
    value: 'normPrice = (PriceAverage − center price) / radius price, normVol = (VolumeAverage − center volume) / radius volume, convert θ = atan2(normPrice, normVol) to degrees, and add 360 if negative (0 = East (high volume), 90 = North (high price), counterclockwise).'
  - subject: Sectors and Phases
    value: 'Sector width is 45 degrees, the East sector is [337.5, 22.5), proceeding counterclockwise in 45-degree increments thereafter. ReverseWatchSectors.PhaseAtAngle(θ) is the sole definition.'
  - subject: Phase Mapping Table
    value: 'East [337.5, 22.5) = Phase2, Northeast [22.5, 67.5) = Phase3, North [67.5, 112.5) = Phase4, Northwest [112.5, 157.5) = Phase5, West [157.5, 202.5) = Phase6, Southwest [202.5, 247.5) = Phase7, South [247.5, 292.5) = Phase8, Southeast [292.5, 337.5) = Phase1.'
  - subject: Position Labels (MCP pricePosition / volumePosition)
    value: 'Phase1 = price low and volume high, Phase2 = price mid and volume high, Phase3 = price high and volume high, Phase4 = price high and volume mid, Phase5 = price high and volume low, Phase6 = price mid and volume low, Phase7 = price low and volume low, Phase8 = price low and volume mid.'
  - subject: Output
    value: 'ReverseWatchCurveData (Points, Bounds, Period, ScalingFactor = radius price / radius volume). Because Calculate assigns a phase to every point, it does not return Phase None.'
  - subject: Note
    value: 'Meaning labels (such as buy and sell) are not defined for phases. Because in-app descriptions contradict each other, meaning assignment is deferred until the specification is finalized.'
```

---

## MESA (MESA Adaptive Moving Average)

### 📋 Overview

```yaml
id: indicators_formulas_0006
kind: formula
scope: MESA (MESA Adaptive Moving Average) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: A method that draws 2 moving average lines (MAMA, FAMA) dynamically adapting to changes in market cycle, capturing trend turning points and trend continuation.
```

### Formulas

```yaml
id: indicators_formulas_0007
kind: formula
scope: MESA (MESA Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - value: 'Cycle estimation - Fit to the most recent 32 bars (selected `PriceSource`, default median price (High+Low)/2, with window average removed) a 10th-order Burg method (maximum entropy method) AR model, evaluate over [0, π) at 256 points the AR spectrum 1/|A(e^{jω})|², and from the frequency where it is at its maximum (search starts at minimum bin 5 = at least 2% of 256 points), obtain cycle = 2·256/bin.'
  - value: 'Smoothing constant - alpha = clamp(2/(cycle+1), SlowLimit, FastLimit). MAMA = alpha·price + (1−alpha)·MAMA, FAMA = 0.5·alpha·MAMA + (1−0.5·alpha)·FAMA. The initial value is the price of the final bar of the first complete window. Bars before the first complete window (32 bars) use the price itself.'
  - value: 'Note - Unlike the original Ehlers MESA using the Hilbert transform (phase difference), this estimates the cycle from the Burg spectrum. Window 32, order 10, 256 points, and minimum bin 5 are compatibility constants ported from the legacy Python implementation (numerical agreement with the Python implementation is verified), and the indicator name remains MESA for compatibility. When the Burg denominator is 0, the reflection coefficient is set to 0. The window uses only past bars (causal).'
  - subject: MAMA (Mesa Adaptive Moving Average)
    value: Adaptive EMA that quickly tracks price
  - subject: FAMA (Following AMA)
    value: Line with additional lag relative to MAMA
  - value: When MAMA crosses above FAMA it serves as a buy signal, and when it crosses below FAMA it serves as a sell signal.
  - value: 'Parameter constraint - 0 < SlowLimit ≤ FastLimit ≤ 1. If violated, computation fails (error message) and does not silently adjust.'
  - value: 'Native C# implementation (`MesaMath`, no Python required). Price is converted from decimal to double only 1 time at the input boundary (`PriceDataHelper.ExtractDoubleSeries`) and passed to the numerical engine (statistical computations such as FFT, Burg, and QMLE), and the result is converted back to decimal. Do not use double for financial value calculations such as trade amounts and profit or loss.'
```

---

## KAMA (Kaufman Adaptive Moving Average)

### 📋 Overview

```yaml
id: indicators_formulas_0008
kind: formula
scope: KAMA (Kaufman Adaptive Moving Average) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: 'An adaptive moving average line that dynamically adjusts its smoothing constant according to the market Efficiency Ratio (Efficiency Ratio - ER), minimizing lag to increase responsiveness in trending markets and strengthening smoothing to suppress high-frequency noise in ranging or high-noise markets.'
  - subject: Use Cases
  - value: Adaptive tracking of price trends (detection of regime phase transitions accompanying volatility surges)
  - value: Noise filter (suppression of false signal decisions through line smoothing and slope flattening in low-ER intervals)
  - value: Breakout decision via price crosses and slope changes
```

### Formulas

```yaml
id: indicators_formulas_0009
kind: formula
scope: KAMA (Kaufman Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - step: '1.'
    subject: Computation of Boundary Smoothing Constants
```

[indicators_formulas_resource_003](formula_code_reference_policy.md#indicators_formulas_resource_003)

```yaml
id: indicators_formulas_0010
kind: formula
scope: KAMA (Kaufman Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - subject: Parameter Constraints
    value: $FastPeriod \ge 1$, $SlowPeriod \ge 1$ (for transient state protection, when $FastPeriod \ge SlowPeriod$, clamp the effective value of $FastSC$ to the equivalent of $SlowPeriod -
      1$).
  - subject: Default Values
    value: $FastPeriod = 2$ ($FastSC = 2/3 \approx 0.6667$), $SlowPeriod = 30$ ($SlowSC = 2/31 \approx 0.0645$)
  - step: '2.'
    subject: 'Computation of Efficiency Ratio (Efficiency Ratio - ER)'
```

[indicators_formulas_resource_004](formula_code_reference_policy.md#indicators_formulas_resource_004)
[indicators_formulas_resource_005](formula_code_reference_policy.md#indicators_formulas_resource_005)
[indicators_formulas_resource_006](formula_code_reference_policy.md#indicators_formulas_resource_006)

```yaml
id: indicators_formulas_0011
kind: formula
scope: KAMA (Kaufman Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - value: '$ER_t \in [0.0, 1.0]$ - Range from 0.0 (complete back-and-forth movement and zero price change) to 1.0 (monotonic strong trend).'
  - step: '3.'
    subject: 'Computation of Dynamic Smoothing Constant (Smoothing Constant - SC)'
```

[indicators_formulas_resource_007](formula_code_reference_policy.md#indicators_formulas_resource_007)

```yaml
id: indicators_formulas_0012
kind: formula
scope: KAMA (Kaufman Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - value: Through squaring, in noisy markets ($ER \to 0$), it decays rapidly toward $SC \approx SlowSC^2$, maximizing filtering strength (increasing lag and flattening).
  - step: '4.'
    subject: Sequential Update Formula (Recurrence Relation) and State Transitions
```

[indicators_formulas_resource_008](formula_code_reference_policy.md#indicators_formulas_resource_008)

```yaml
id: indicators_formulas_0013
kind: formula
scope: KAMA (Kaufman Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - subject: Initialization Boundary (Warmup Boundary)
    items:
    - subject: Valid data count $k < Period$
      value: 'Output `null`.'
    - subject: Valid data count $k = Period$ (index $Period - 1$ for contiguous data)
      value: Compute the simple moving average (SMA) of the past $Period$ bars as the initial state of $KAMA_{prev}$, and output `null`.
    - subject: Valid data count $k = Period + 1$ (index $Period$ for contiguous data)
      clauses:
      - fact: Compute and output the first KAMA value.
      - fact: Thereafter, apply the recurrence relation for each valid price.
  - subject: Missing Value Bypass (Null-Bypass State Machine)
    items:
    - clauses:
      - fact: When $P_t = \text{null}$, output $KAMA_t = \text{null}$.
      - fact: Internal state ($KAMA_{prev}$, buffers) is frozen and maintained, resuming state transitions when the next valid price arrives (preventing missing values from being computed as 0).
  - step: '5.'
    subject: Complexity and Rolling Update Contract
    items:
    - subject: Incremental sliding update using a price ring buffer of length $Period + 1$ and a difference ring buffer $|P_t - P_{t-1}|$ of length $Period$
```

[indicators_formulas_resource_009](formula_code_reference_policy.md#indicators_formulas_resource_009)

```yaml
id: indicators_formulas_0014
kind: formula
scope: KAMA (Kaufman Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - subject: Step Complexity
    value: '$O(1)$, full-series complexity - $O(T)$, space complexity - $O(Period)$.'
```

---

## AMA (Adaptive Moving Average)

### 📋 Overview

```yaml
id: indicators_formulas_0015
kind: formula
scope: AMA (Adaptive Moving Average) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: 'An adaptive moving average line that dynamically adjusts its smoothing constant according to the market Efficiency Ratio (Efficiency Ratio - ER) and volatility.'
  - subject: Use Cases
  - value: Adaptive tracking of price trends (detection of regime phase transitions accompanying volatility surges)
  - value: Noise filter (suppression of whipsaws through line smoothing and flattening in low-ER intervals)
  - value: Breakout decision via price crosses and slope changes
```

### Formulas

```yaml
id: indicators_formulas_0016
kind: formula
scope: AMA (Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - step: '1.'
    subject: Computation of Boundary Smoothing Constants
```

[indicators_formulas_resource_010](formula_code_reference_policy.md#indicators_formulas_resource_010)

```yaml
id: indicators_formulas_0017
kind: formula
scope: AMA (Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - subject: Parameter Constraints
    value: $Period \ge 2$, $1 \le FastPeriod < SlowPeriod$ (for transient state protection, when $FastPeriod \ge SlowPeriod$, clamp the effective value of $FastSC$ to the equivalent of $SlowPeriod
      - 1$).
  - subject: Default Values
    value: $Period = 10$, $FastPeriod = 2$ ($FastSC = 2/3 \approx 0.6667$), $SlowPeriod = 30$ ($SlowSC = 2/31 \approx 0.0645$)
  - step: '2.'
    subject: 'Computation of Efficiency Ratio (Efficiency Ratio - ER)'
```

[indicators_formulas_resource_011](formula_code_reference_policy.md#indicators_formulas_resource_011)
[indicators_formulas_resource_012](formula_code_reference_policy.md#indicators_formulas_resource_012)
[indicators_formulas_resource_013](formula_code_reference_policy.md#indicators_formulas_resource_013)

```yaml
id: indicators_formulas_0018
kind: formula
scope: AMA (Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - clauses:
    - fact: '$ER_t \in [0.0, 1.0]$ - Range from 0.0 (complete back-and-forth movement and zero price change) to 1.0 (monotonic strong trend).'
    - fact: Apply a safety threshold of $\epsilon = 10^{-12}$ for near-zero volatility checks.
  - step: '3.'
    subject: 'Computation of Dynamic Smoothing Constant (Smoothing Constant - SC)'
```

[indicators_formulas_resource_014](formula_code_reference_policy.md#indicators_formulas_resource_014)

```yaml
id: indicators_formulas_0019
kind: formula
scope: AMA (Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - value: Through squaring, in noisy markets ($ER \to 0$), it decays rapidly toward $SC \approx SlowSC^2$, maximizing filtering strength (increasing lag and flattening).
  - step: '4.'
    subject: Sequential Update Formula (Recurrence Relation) and State Transitions
```

[indicators_formulas_resource_015](formula_code_reference_policy.md#indicators_formulas_resource_015)

```yaml
id: indicators_formulas_0020
kind: formula
scope: AMA (Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - subject: Initialization Boundary (Warmup Boundary)
    items:
    - subject: Valid data count $k < Period$
      value: 'Output `null`.'
    - subject: Valid data count $k = Period$ (index $Period - 1$ for contiguous data)
      value: Compute the simple moving average (SMA) of the past $Period$ bars as the initial state of $AMA_{prev}$, and output `null`.
    - subject: Valid data count $k = Period + 1$ (index $Period$ for contiguous data)
      clauses:
      - fact: Compute and output the first AMA value.
      - fact: Thereafter, apply the recurrence relation for each valid price.
  - subject: Missing Value Bypass (Null-Bypass State Machine)
    items:
    - clauses:
      - fact: When $P_t = \text{null}$, output $AMA_t = \text{null}$.
      - fact: Internal state ($AMA_{prev}$, buffers) is frozen and maintained, resuming state transitions when the next valid price arrives.
  - step: '5.'
    subject: Complexity and Rolling Update Contract
    items:
    - subject: Incremental sliding update using a price ring buffer of length $Period + 1$ and a difference ring buffer $|P_t - P_{t-1}|$ of length $Period$
```

[indicators_formulas_resource_016](formula_code_reference_policy.md#indicators_formulas_resource_016)

```yaml
id: indicators_formulas_0021
kind: formula
scope: AMA (Adaptive Moving Average) / 🧮 Formulas
definition:
  items:
  - subject: Step Complexity
    value: '$O(1)$, full-series complexity - $O(T)$, space complexity - $O(Period)$, in-loop heap allocations - 0 (Zero-Allocation).'
```

---

## ER (Kaufman Efficiency Ratio)

### 📋 Overview

```yaml
id: indicators_formulas_0022
kind: formula
scope: ER (Kaufman Efficiency Ratio) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: A sub-panel oscillator that computes the ratio of net price displacement to total path length (volatility) and measures market "trend efficiency (directional persistence)" within the bounded range $0.0 \sim 1.0$.
  - subject: Use Cases
  - value: Quantitative decision of trend efficiency and market regime (trending market vs random walk or noisy market)
  - value: Noise filter (whipsaw avoidance and signal suppression for trend-following strategies in low-ER regions)
  - value: Early breakout detection (detection of phase transitions via sharp ER surges)
  - subject: Interpretation Guidelines (Rules of Thumb and Reference Guidelines)
  - value: '$ER < 0.30$ - Consolidation and noise-dominant regime (region with frequent back-and-forth movement where whipsaws easily occur in trend-following strategies).'
  - value: '$0.30 \le ER \le 0.60$ - Intermediate region (transitional state).'
  - clauses:
    - fact: '$ER > 0.60$ - Directional and trend-dominant regime (efficient unidirectional movement.'
    - fact: Region where trend-following entry reliability increases).
  - subject: Note
    clauses:
    - fact: The above figures are reference guidelines based on Perry Kaufman heuristics, and optimal values vary by market, symbol, and timeframe.
    - fact: In addition, because ER has no upward or downward direction (even a monotonic decline yields $ER=1.0$), determining trend direction requires combining it with price change or the slope of a moving average.
```

### Formulas

```yaml
id: indicators_formulas_0023
kind: formula
scope: ER (Kaufman Efficiency Ratio) / 🧮 Formulas
definition:
  items:
  - step: '1.'
    subject: Computation of Net Distance (Direction / Net Change)
```

[indicators_formulas_resource_017](formula_code_reference_policy.md#indicators_formulas_resource_017)

```yaml
id: indicators_formulas_0024
kind: formula
scope: ER (Kaufman Efficiency Ratio) / 🧮 Formulas
definition:
  items:
  - step: '2.'
    subject: Computation of Total Path Length (Volatility / Total Path Length)
```

[indicators_formulas_resource_018](formula_code_reference_policy.md#indicators_formulas_resource_018)

```yaml
id: indicators_formulas_0025
kind: formula
scope: ER (Kaufman Efficiency Ratio) / 🧮 Formulas
definition:
  items:
  - step: '3.'
    subject: 'Computation of Efficiency Ratio (ER)'
```

[indicators_formulas_resource_019](formula_code_reference_policy.md#indicators_formulas_resource_019)

```yaml
id: indicators_formulas_0026
kind: formula
scope: ER (Kaufman Efficiency Ratio) / 🧮 Formulas
definition:
  items:
  - subject: Parameter Constraints
    clauses:
    - fact: '$Period \in [2, 10000]$ (default - 10).'
    - fact: $Period=1$ is excluded because it mathematically degenerates into a binary flag.
  - value: Theoretically, $ER \le 1.0$ holds by $\Delta P_t \le Volatility_t$ (triangle inequality), but as a defensive output contract against floating-point and subtraction residuals, the value is clamped to $[0.0, 1.0]$.
  - step: '4.'
    subject: Warm-up Boundary and State Transitions
    items:
    - subject: Valid data count $k \le Period$
      value: 'Outputs `null`.'
    - subject: Valid data count $k = Period + 1$ (index $Period$ for contiguous data)
      value: Computes and outputs the first ER value.
    - subject: Missing Value Bypass (Null-Bypass State Machine)
      items:
      - clauses:
        - fact: When $P_t = \text{null}$, outputs $ER_t = \text{null}$.
        - fact: Internal state (ring buffer, cumulative volatility value, valid counter) is frozen and preserved, and state transitions resume upon arrival of the next valid price.
  - step: '5.'
    subject: Complexity and Rolling Update Contract
    items:
    - subject: Differential sliding update using a price ring buffer of length $Period + 1$ and a difference ring buffer of length $Period$
```

[indicators_formulas_resource_020](formula_code_reference_policy.md#indicators_formulas_resource_020)

```yaml
id: indicators_formulas_0027
kind: formula
scope: ER (Kaufman Efficiency Ratio) / 🧮 Formulas
definition:
  items:
  - subject: Step Complexity
    value: '$O(1)$, full-series complexity - $O(T)$, space complexity - $O(Period)$, in-loop heap allocation - 0 (Zero-Allocation).'
```

---

## 1. SMA

### 📋 Overview

```yaml
id: indicators_formulas_0028
kind: formula
scope: 1. SMA / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Computes the arithmetic average of the close over n periods to display the price trend smoothly
  - subject: Applications
  - value: Confirming trend direction
  - value: Determining support/resistance levels
  - value: Base calculation for other indicators
```

### Formulas

```yaml
id: indicators_formulas_0029
kind: formula
scope: 1. SMA / 🧮 Formulas
definition:
  items:
  - subject: Mathematical Definition
```

[indicators_formulas_resource_021](formula_code_reference_policy.md#indicators_formulas_resource_021)

```yaml
id: indicators_formulas_0030
kind: formula
scope: 1. SMA / 🧮 Formulas
definition:
  items:
  - subject: Verbal Explanation
  - value: Divide the sum of the close over the most recent n periods by n (arithmetic average)
```

### 🔄 Calculation Flow

```mermaid
flowchart TD
    Start((Start)) --> Input[Input - Candles, Period]
    Input --> Loop{Process all Candles}
    Loop -->|i < Period-1| Null[Values[i] = null]
    Loop -->|i >= Period-1| Sum[Sum the most recent Period closes]
    Sum --> Calc[SMA = sum / Period]
    Calc --> Add[Values[i] = SMA]
    Null --> Loop
    Add --> Loop
    Loop -->|Done| End((End))
```

### ⚙️ Boundary Conditions

| Condition | Handling | Reason |
|:---|:---|:---|
| `i < Period - 1` | Output `null` | Insufficient data (at least n items required) |
| `Period < 2` | Error | Invalid period |
| `candles.Count == 0` | Return immediately | No data |

### 🧪 Test Cases

```yaml
id: indicators_formulas_0031
kind: formula
scope: 1. SMA / 🧪 Test Cases
definition:
  items:
  - subject: Input
```

[indicators_formulas_resource_022](formula_code_reference_policy.md#indicators_formulas_resource_022)

```yaml
id: indicators_formulas_0032
kind: formula
scope: 1. SMA / 🧪 Test Cases
definition:
  items:
  - subject: Expected Output
```

[indicators_formulas_resource_023](formula_code_reference_policy.md#indicators_formulas_resource_023)

```yaml
id: indicators_formulas_0033
kind: formula
scope: 1. SMA / 🧪 Test Cases
definition:
  items:
  - subject: Calculation Steps
  - subject: i=0
    value: Insufficient data → `null`
  - subject: i=1
    value: Insufficient data → `null`
  - subject: i=2
    value: '`(10 + 20 + 30) / 3 = 20`'
  - subject: i=3
    value: '`(20 + 30 + 40) / 3 = 30`'
  - subject: i=4
    value: '`(30 + 40 + 50) / 3 = 40`'
```

---

## 2. EMA

### 📋 Overview

```yaml
id: indicators_formulas_0034
kind: formula
scope: 2. EMA / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Moving average that places greater weight on the most recent prices
  - subject: Differences from SMA
  - value: Responds quickly to the most recent price changes
  - value: Influence of older data decays exponentially
```

### Formulas

```yaml
id: indicators_formulas_0035
kind: formula
scope: 2. EMA / 🧮 Formulas
definition:
  items:
  - subject: Multiplier k
```

[indicators_formulas_resource_024](formula_code_reference_policy.md#indicators_formulas_resource_024)

```yaml
id: indicators_formulas_0036
kind: formula
scope: 2. EMA / 🧮 Formulas
definition:
  items:
  - subject: Initial Value (using SMA)
```

[indicators_formulas_resource_025](formula_code_reference_policy.md#indicators_formulas_resource_025)

```yaml
id: indicators_formulas_0037
kind: formula
scope: 2. EMA / 🧮 Formulas
definition:
  items:
  - subject: Subsequent EMA
```

[indicators_formulas_resource_026](formula_code_reference_policy.md#indicators_formulas_resource_026)

### 🔄 Calculation Flow

```mermaid
flowchart TD
    Start((Start)) --> Init[k = 2/(Period+1)]
    Init --> Loop{Process each Candle}
    Loop -->|i < Period-1| Null[null]
    Loop -->|i == Period-1| SMA[Initial value = SMA calculation]
    Loop -->|i > Period-1| EMA[EMA calculation]

    SMA --> Update1[prevEma = initial value]
    EMA --> Calc[EMA = Change×k + prevEma]
    Calc --> Update2[prevEma = EMA]

    Null --> Loop
    Update1 --> Loop
    Update2 --> Loop
    Loop -->|Done| End((End))
```

### 🧪 Test Cases

```yaml
id: indicators_formulas_0038
kind: formula
scope: 2. EMA / 🧪 Test Cases
definition:
  items:
  - subject: Input
```

[indicators_formulas_resource_027](formula_code_reference_policy.md#indicators_formulas_resource_027)

```yaml
id: indicators_formulas_0039
kind: formula
scope: 2. EMA / 🧪 Test Cases
definition:
  items:
  - subject: Calculation
  - value: '`k = 2/(3+1) = 0.5`'
  - subject: i=0,1
    value: '`null`'
  - subject: i=2
    value: Initial value = `(100+110+120)/3 = 110`
  - subject: i=3
    value: '`EMA = (110-110)×0.5 + 110 = 110`'
  - subject: i=4
    value: '`EMA = (100-110)×0.5 + 110 = 105`'
  - subject: Expected Output
```

[indicators_formulas_resource_028](formula_code_reference_policy.md#indicators_formulas_resource_028)

---

## 3. Envelope

### 📋 Overview

```yaml
id: indicators_formulas_0040
kind: formula
scope: 3. Envelope / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Displays bands with a fixed deviation width (%) from a moving average to judge price overextension
  - subject: Components
  - subject: Center Line
    value: MA (SMA or EMA)
  - subject: Upper Band
    value: MA * (1 + Deviation)
  - subject: Lower Band
    value: MA * (1 - Deviation)
  - subject: Warmup
    value: Period - 1 (MA calculation waiting period)
```

### Formulas

```yaml
id: indicators_formulas_0041
kind: formula
scope: 3. Envelope / 🧮 Formulas
definition:
  items:
  - subject: Parameters
```

[indicators_formulas_resource_029](formula_code_reference_policy.md#indicators_formulas_resource_029)

```yaml
id: indicators_formulas_0042
kind: formula
scope: 3. Envelope / 🧮 Formulas
definition:
  items:
  - subject: Bands
```

[indicators_formulas_resource_030](formula_code_reference_policy.md#indicators_formulas_resource_030)

```yaml
id: indicators_formulas_0043
kind: formula
scope: 3. Envelope / 🧮 Formulas
definition:
  items:
  - subject: Implementation Notes
  - value: 'When `count < Period`, outputs `null` for all data'
  - value: 'When `i < Period - 1`, outputs `null` while awaiting initialization (Warmup)'
```

---

## 4. BB

### 📋 Overview

```yaml
id: indicators_formulas_0044
kind: formula
scope: 4. BB / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Statistically measures price volatility and visualizes movement within bands
  - subject: Components
  - subject: Center Line
    value: SMA(Period)
  - subject: Upper Band
    value: Center line + σ × standard deviation
  - subject: Lower Band
    value: Center line - σ × standard deviation
```

### Formulas

```yaml
id: indicators_formulas_0045
kind: formula
scope: 4. BB / 🧮 Formulas
definition:
  items:
  - subject: 1. Center Line (SMA)
```

[indicators_formulas_resource_031](formula_code_reference_policy.md#indicators_formulas_resource_031)

```yaml
id: indicators_formulas_0046
kind: formula
scope: 4. BB / 🧮 Formulas
definition:
  items:
  - subject: 2. Standard Deviation
```

[indicators_formulas_resource_032](formula_code_reference_policy.md#indicators_formulas_resource_032)

```yaml
id: indicators_formulas_0047
kind: formula
scope: 4. BB / 🧮 Formulas
definition:
  items:
  - value: Note - The implementation uses population standard deviation (Population StdDev, denominator N). PriceSource (default Close) is reflected in the calculation of the center line and bands.
  - subject: 3. Bands
```

[indicators_formulas_resource_033](formula_code_reference_policy.md#indicators_formulas_resource_033)

### 🔄 Calculation Flow

```mermaid
flowchart TD
    Start((Start)) --> Loop{Each Candle}
    Loop -->|i < Period-1| Null[null×3]
    Loop -->|i >= Period-1| SMA[① SMA Calculation]
    SMA --> StdDev[② Standard Deviation Calculation]
    StdDev --> Band[③ Band Calculation]
    Band --> Add[Add to 3 Values arrays]
    Null --> Loop
    Add --> Loop
    Loop -->|Complete| End((End))
```

### 🧪 Test Cases

```yaml
id: indicators_formulas_0048
kind: formula
scope: 4. BB (Bollinger Bands) / 🧪 Test Cases
definition:
  items:
  - subject: Input
```

[indicators_formulas_resource_034](formula_code_reference_policy.md#indicators_formulas_resource_034)

```yaml
id: indicators_formulas_0049
kind: formula
scope: 4. BB (Bollinger Bands) / 🧪 Test Cases
definition:
  items:
  - subject: Calculation
  - value: SMA = 100
  - value: Standard deviation = 0 (all identical values)
  - value: Upper = 100 + 2×0 = 100
  - value: Lower = 100 - 2×0 = 100
  - subject: Expected Output
```

[indicators_formulas_resource_035](formula_code_reference_policy.md#indicators_formulas_resource_035)

---

## Z-Score (Statistical Comparison Mode)

### 📋 Overview

```yaml
id: indicators_formulas_0050
kind: formula
scope: Z-Score (Statistical Comparison Mode) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Compares price movements of at least 2 symbols based on statistical standard deviation (Z-Score) to visualize relative "undervaluation and overvaluation".
  - subject: Use Cases
  - value: Detection of decoupling (divergence) between symbols
  - value: Decision criteria for Mean Reversion trading
```

### Formulas

```yaml
id: indicators_formulas_0051
kind: formula
scope: Z-Score (Statistical Comparison Mode) / 🧮 Formulas
definition:
  items:
  - subject: 1. Z-Score Computation
```

[indicators_formulas_resource_036](formula_code_reference_policy.md#indicators_formulas_resource_036)

```yaml
id: indicators_formulas_0052
kind: formula
scope: Z-Score (Statistical Comparison Mode) / 🧮 Formulas
definition:
  items:
  - subject: SMA(Period)
    value: Simple moving average over the reference period (default 20)
  - subject: StdDev(Period)
    value: Standard deviation over the reference period (uses population standard deviation. Denominator is n)
  - subject: StdDev Decision Record
    value: '2026-10-28 owner approval (Decision B1). Previously "unbiased standard deviation (n-1)". Changed to "population standard deviation (n)". The reason is that all implementations computing Z-Score (ComparisonPriceRangeCalculator.ComputeZScore, CoreZScoreIndicator) and the Bollinger family are consistent with denominator n, and the previous description has never been implemented.'
  - subject: 2. Outlier Clipping (Statistical Clipping)
```

[indicators_formulas_resource_037](formula_code_reference_policy.md#indicators_formulas_resource_037)

```yaml
id: indicators_formulas_0053
kind: formula
scope: Z-Score (Statistical Comparison Mode) / 🧮 Formulas
definition:
  items:
  - value: Suppresses extreme spikes in drawing and fixes ±3.5σ as the range limit.
  - subject: 3. Visual Effects
  - subject: Clipping Indicators
    value: 'When `Z[i] > 3.5` or `Z[i] < -3.5`, draws an arrow (↑/↓) at the endpoint.'
```

### 🔄 Calculation Flow

```mermaid
flowchart TD
    Start((Start)) --> Input[Input - RelativePriceSeries, Period=20]
    Input --> Metrics[SMA & StdDev Calculation]
    Metrics --> ZCalc[Z = (Price - SMA) / StdDev]
    ZCalc --> Clip{abs(Z) > 3.5?}
    Clip -->|Yes| SetClip[Value = 3.5 or -3.5]
    Clip -->|No| Store[Value = Z]
    SetClip --> Marker[Set arrow marker flag]
    Store --> End((End))
    Marker --> End
```

---

## Spread Mode

### 📋 Overview

```yaml
id: indicators_formulas_0054
kind: formula
scope: Spread Mode / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Computes the price difference (Spread) between 2 symbols and visualizes divergence and convergence trends.
```

### Formulas

```yaml
id: indicators_formulas_0055
kind: formula
scope: Spread Mode / 🧮 Formulas
definition:
  items:
  - subject: 1. Price Difference Computation
```

[indicators_formulas_resource_038](formula_code_reference_policy.md#indicators_formulas_resource_038)

```yaml
id: indicators_formulas_0056
kind: formula
scope: Spread Mode / 🧮 Formulas
definition:
  items:
  - subject: BasePrice
    value: Price of the base symbol (the symbol labeled (Base))
  - subject: TargetPrice
    value: Price of the 2nd symbol to compare
  - subject: 2. Visual Effects (Phase 5 Refinements)
  - subject: Off-screen Baseline Indicator
    value: 'When the median (0.0) is outside the drawing area, displays the `Base: 0.00 ↑/↓` badge.'
  - subject: Safe Boundary Clamping
    value: Reserves an 8px safety margin from the range edges to avoid axis label clipping.
```

---

## Relative Comparison Mode (Relative Performance Chart)

### 📋 Overview

```yaml
id: indicators_formulas_0057
kind: formula
scope: Relative Comparison Mode (Relative Performance Chart) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Compares the "rate of change (%)" of multiple symbols on the same chart to evaluate relative performance.
```

### Formulas

```yaml
id: indicators_formulas_0058
kind: formula
scope: Relative Comparison Mode (Relative Performance Chart) / 🧮 Formulas
definition:
  items:
  - subject: 1. Rebased Rate of Change Computation
```

[indicators_formulas_resource_039](formula_code_reference_policy.md#indicators_formulas_resource_039)

```yaml
id: indicators_formulas_0059
kind: formula
scope: Relative Comparison Mode (Relative Performance Chart) / 🧮 Formulas
definition:
  items:
  - subject: StartPrice
    clauses:
    - fact: Always the price at the left edge of the current viewport (`VisualStartIndex`).
    - fact: Dynamically rebased according to panning and zooming.
  - subject: 2. High-Precision Drawing Standard
  - subject: Unified Snapping
    value: 'Applies `MathF.Floor(y) + 0.5f` to all plot coordinates.'
  - subject: Wait Time Marker Sync
    value: Uses physical coordinate computation via `ICoordinateTransform` as the single source of truth to prevent marker floating during zooming/scrolling.
```

```yaml
id: indicators_formulas_0535
kind: formula
scope: Relative Comparison Mode (Relative Performance Chart) / Values by Comparison Mode (Performance, Ratio, Spread, ZScore)
definition:
  source: 'StockAnalyzer.Core/Models/ComparisonSeriesCalculator.cs (ComparisonSeriesCalculator.Calculate); the chart plots the same formulas (ChartDataCoordinator.CreateRelativePerformanceSnapshot); MCP tool sa_calculate_relative_performance returns them'
  notation:
    i: index in the aligned timeline of the primary symbol (bars, oldest first)
    w: index of the first bar of the window (the viewport's left edge in the chart; the first returned bar in the MCP tool)
    C_s[i]: close of symbol s at bar i, or missing
    P: the primary symbol
  modes:
    Performance:
      expression: 'value_s[i] = (C_s[i] - base_s) / base_s * 100'
      unit: percent
      base_s: 'C_s[b_s] with b_s = w when C_s[w] exists; otherwise the nearest earlier bar with a close (w-1, w-2, ..., 0); otherwise the nearest later bar with a close (w+1, ...); no bar gives no base'
      undefined_when: 'C_s[i] is missing, no base exists, or base_s = 0'
      causality: 'uses bars from the base bar on; the later-bar base search applies only when the symbol has no close at or before w'
      primary_symbol: has its own base (0 % at the base bar)
    Ratio:
      expression: 'value_s[i] = C_s[i] / C_P[i]'
      unit: ratio
      undefined_when: 'C_s[i] or C_P[i] is missing, or C_P[i] = 0'
      primary_symbol: the constant 1 where defined
    Spread:
      expression: 'value_s[i] = C_s[i] - C_P[i]'
      unit: price-difference (price units of the two symbols; no currency conversion)
      undefined_when: 'C_s[i] or C_P[i] is missing'
      primary_symbol: the constant 0 where defined
    ZScore:
      expression: 'value_s[i] = (C_s[i] - mean) / sd; mean = sum(C_s[i-n+1..i]) / n; sd = sqrt(sum((C_s[k] - mean)^2) / n)'
      parameters: {n: 'window in bars; settings default 20 (ComparisonSeriesDefaults.DefaultZScorePeriod), settings dialog range 1..500'}
      unit: sigma
      standard_deviation: population (divisor n; decision record in indicators_formulas_0052)
      warmup: 'undefined for i < n-1'
      undefined_when: 'n <= 1, any of the n closes is missing, or sd < ComparisonSeriesDefaults.FlatWindowDeviationEpsilon (1e-10, absolute and in price units, not relative to the price level)'
      numeric_type: 'double inside the calculation per Rule DT-2 (SA_ARCHITECTURE_RULES.md); decimal at the output (ComparisonPriceRangeCalculator.ComputeZScore)'
  timeframe_invariance: 'all values are per bar; the unit of a mode does not change with the time frame'
  test_cases:
    - {mode: Performance, closes: [100, 110, 121], window_start: 0, values: [0, 10, 21]}
    - {mode: Ratio, primary: [100, 200], symbol: [50, 50], values: [0.5, 0.25]}
    - {mode: Spread, primary: [100, 105], symbol: [90, 92], values: [-10, -13]}
    - {mode: ZScore, closes: [1, 2, 3], n: 3, value_at_index_2: 'sqrt(1.5) = 1.2247449'}
  verification: Tests/StockAnalyzer.Core.Tests/Models/ComparisonSeriesCalculatorTests.cs
```

```yaml
id: indicators_formulas_0536
kind: formula
scope: Relative Comparison Mode (Relative Performance Chart) / Symbol Alignment
definition:
  source: 'StockAnalyzer.Core/Services/ComparisonDataAligner.cs'
  applies_to: 'the Relative Performance comparison lines (chart and sa_calculate_relative_performance) and, with limit 0, synthetic symbols. Indicators that compare two symbols do not use it (indicators_formulas_0611)'
  timeline: the bars of the primary symbol, oldest first; every other symbol is matched to it by the exact bar timestamp (W1 and MN1 by ISO week or calendar month, see weekly_monthly_note)
  gap_fill: 'a missing bar repeats the previous close (open = high = low = close, volume 0) for at most 30 consecutive bars; beyond that the bar stays missing'
  exclusion: 'a comparison symbol with more than 50 % missing bars over the whole timeline is left out and a warning is returned'
  symbol_count: 'the primary symbol is not counted; ComparisonDataAligner.MaxComparisonSymbols (default WatchlistConstants.MaxRelativePerformanceTargets = 10, the most the settings dialog accepts) comparison symbols are aligned and the others are dropped; sa_calculate_relative_performance refuses more than McpLimits.MaxComparisonTargets (default 10) instead of dropping'
  symbol_count_decision_record:
    decided: '2026-10-28, owner (option M2-a): the default of ComparisonDataAligner.MaxComparisonSymbols was 5 and is now WatchlistConstants.MaxRelativePerformanceTargets (10)'
    reason: 'the settings dialog lets a user register 10 comparison symbols, but the chart aligned only the first 5 and dropped the rest without a message; the standard value now equals what the dialog allows, and sa_calculate_relative_performance (MaxComparisonTargets) uses the same number'
    affected_callers: 'ChartViewModel Relative Performance alignment (targets 6 to 10 are now drawn) and ChartViewModel secondary-symbol alignment for cross-ticker indicators (up to 10 external symbols instead of 5; since 2026-12-10 that path no longer aligns, it loads raw bars of up to the same 10 symbols, indicators_formulas_0611); both used the default. sa_calculate_indicators sets its own limit (McpLimits.MaxSecondarySymbolsPerCall) and is not affected'
    unchanged: 'the alignment rules above (matching, 30-bar carry, 50 % exclusion) and the order of the symbols kept (first MaxComparisonSymbols distinct ones)'
    pinned_by: 'Tests/StockAnalyzer.Core.Tests/Services/ComparisonDataAlignerTests.cs (AlignAsync_StandardLimit_IsWhatTheSettingsDialogAllows; the older limit test now sets 5 explicitly) and Tests/McpServer/EndDateAwareDataServiceTests.cs (MaxComparisonTargets equals the aligner default)'
  weekly_monthly_note: 'W1 and MN1 bars are dated by the period start (the Monday, the 1st) since 2026-11-08, so markets with different holidays date the same period alike; a source that dates a bar by its first trading day (the legacy aggregation) would date it differently. For these two frames a comparison bar is matched to the primary bar of the same ISO week or calendar month (TimeFrameAggregator.GetPeriodKey) and re-dated to that primary bar timestamp (prices and volume unchanged; no change for bars of the period start label); gap_fill and exclusion above apply unchanged. Other frames still match by the exact timestamp. Bars read from the weekly and monthly Parquet files are dated by the period start on every market and are not changed by this rule'
  weekly_monthly_decision_record: '2026-11-01, owner decision: the two labels stay (chart and MCP: first trading day; Parquet: period start); the Screener two-symbol path keeps the exact-date match (sa_ai_integration_0010 weekly_monthly, W-2 = A); only the matching of comparison symbols on W1 and MN1 changed from the exact timestamp to the period. Pair values of markets with different holidays on W1 and MN1 change; pairs whose labels were equal and all D1 values do not. Superseded in part: since 2026-11-08 (commit c85ad1ef9; owner decision U-1 = A, 2026-11-18) every W1 and MN1 bar, chart and MCP included, is dated by the period start, and the Screener exact-date match (W-2) matches the same periods as the chart'
  verification: Tests/McpServer/EndDateAwareDataServiceTests.cs and CalculateRelativePerformanceToolTests.cs
```

```yaml
id: indicators_formulas_0611
kind: formula
scope: Indicators That Compare Two Symbols / Common-Date Calculation
definition:
  source: 'StockAnalyzer.Core/Services/Analysis/CrossTickerCommonDateCalculator.cs'
  applies_to:
    indicators: [Correlation, CrossCorrelation, RankCorrelation, PairRatio, PairSpread, Ratiocator, MansfieldRS, RollingBeta, RollingAlpha, RollingRSquared, RollingCovariance, TreynorRatio, InformationRatio, TrackingError, CointegrationSpread, JohansenCointegration, GrangerCausality, CrossTickerDtw]
    consumers: 'chart (including an indicator with a coarser time frame of its own), sa_calculate_indicators and sa_calculate_indicators_batch, Screener and Dashboard, Scatter, Backtest, sa_extract_signal_events'
    not_applied: 'Relative Performance comparison lines (indicators_formulas_0536); a blank ComparisonSymbol (Price vs Volume of Correlation, CrossCorrelation, RankCorrelation); a chained input (CalculateSeries), which reads no comparison bars'
  rules:
    shared_date: 'the calculation uses only the bars of the chart symbol A whose date also has a bar of the comparison symbol B'
    match_key: 'W1 and MN1: ISO week or calendar month; both series intraday: exact timestamp; otherwise calendar date'
    duplicate_comparison_bar: 'the first bar of a key is used'
    unmatched_bar_of_a: 'no value in every output; nothing is carried forward'
    no_shared_bar: 'every output has no value'
    equal_calendars: 'the result is the indicator calculation on the two series, unchanged'
    period_unit: 'Period, lags, warm-up and recursive smoothing count shared bars (not chart bars, not calendar days)'
    previous_bar_price_types: 'HeikinAshiOpen/High/Low/Close, TrueHigh and TrueLow read the previous shared bar'
    gap_restart: 'more than MaxGapBars consecutive bars of A without a bar of B split the shared bars there; the calculation, warm-up included, starts again in each segment'
    ratiocator_normalized_ratio: 'the base is the first valid ratio of the first segment of the loaded range, and a new base is taken at each segment start'
  max_gap_bars:
    key: 'CrossTickerAlignment:MaxGapBars'
    default: 30
    range: '[1, 10000]; a value outside it is replaced by 30 and logged once'
    unit: bars of A
    file: 'appsettings.json next to each executable (the application and the MCP server each read the file next to themselves)'
  causality: 'the value at bar t depends only on bars of A and of B dated at or before bar t'
  test_cases:
  - {id: V1, a_close: [10, 11, 12, 13, 15], b_close: [20, 22, null, 26, 30], b_close_null_means: 'B has no bar on that date', pair_spread: [-10, -11, null, -13, -15], correlation_period_3_price_level: [null, null, null, 1, 1]}
  - {id: V2, setup: '40 bars of A; Correlation Period 3; MaxGapBars 30', b_present: 'bar indexes 0..4 and 35..39 (30 bars without B)', result: 'a value at index 35'}
  - {id: V3, setup: 'as V2', b_present: 'bar indexes 0..3 and 35..39 (31 bars without B)', result: 'no value at indexes 35 and 36; a value at index 37'}
  decision_record: '2026-12-10, owner: whether a stored series is complete cannot be determined and exchange calendars are not fetched, so a gap is not refused; the calculation uses shared dates only (D-4 to D-7, U-2, U-3, U-4, U-6). Before this, the chart and sa_calculate_indicators carried the previous close forward with ComparisonDataAligner and the Screener passed raw bars'
  verification: 'Tests/StockAnalyzer.Core.Tests/Services/Analysis/CrossTickerCommonDateCalculatorTests.cs'
```

---

## 5. Psychological Line

### 📋 Overview

```yaml
id: indicators_formulas_0060
kind: formula
scope: 5. Psychological Line / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Quantifies investor sentiment (bullish and bearish) to assess market overheating
  - subject: Decision Criteria
  - subject: Greater than or equal to 75%
    value: Sell signal (overheated)
  - subject: Less than or equal to 25%
    value: Buy signal (bottom zone)
```

### Formulas

```yaml
id: indicators_formulas_0061
kind: formula
scope: 5. Psychological Line / 🧮 Formulas
definition:
  items:
  - subject: Definition
```

[indicators_formulas_resource_040](formula_code_reference_policy.md#indicators_formulas_resource_040)

---

## 6. RSI

### 📋 Overview

```yaml
id: indicators_formulas_0062
kind: formula
scope: 6. RSI (Relative Strength Index) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Displays overbought and oversold conditions within a range of 0-100
  - subject: Decision Criteria
  - subject: RSI > 70
    value: Overbought
  - subject: RSI < 30
    value: Oversold
  - subject: RSI = 50
    value: Neutral
```

### Formulas

```yaml
id: indicators_formulas_0063
kind: formula
scope: 6. RSI (Relative Strength Index) / 🧮 Formulas
definition:
  items:
  - subject: Change
```

[indicators_formulas_resource_041](formula_code_reference_policy.md#indicators_formulas_resource_041)

```yaml
id: indicators_formulas_0064
kind: formula
scope: 6. RSI (Relative Strength Index) / 🧮 Formulas
definition:
  items:
  - subject: Initial Average (Simple Average)
```

[indicators_formulas_resource_042](formula_code_reference_policy.md#indicators_formulas_resource_042)

```yaml
id: indicators_formulas_0065
kind: formula
scope: 6. RSI (Relative Strength Index) / 🧮 Formulas
definition:
  items:
  - subject: Subsequent (Modified Moving Average)
```

[indicators_formulas_resource_043](formula_code_reference_policy.md#indicators_formulas_resource_043)

```yaml
id: indicators_formulas_0066
kind: formula
scope: 6. RSI (Relative Strength Index) / 🧮 Formulas
definition:
  items:
  - subject: RSI
```

[indicators_formulas_resource_044](formula_code_reference_policy.md#indicators_formulas_resource_044)

```yaml
id: indicators_formulas_0067
kind: formula
scope: 6. RSI (Relative Strength Index) / 🧮 Formulas
definition:
  items:
  - subject: Special Cases
```

[indicators_formulas_resource_045](formula_code_reference_policy.md#indicators_formulas_resource_045)

### 🔄 Calculation Flow

```mermaid
flowchart TD
    Start((Start)) --> Loop{Each Candle}
    Loop -->|i==0| Null1[null]
    Loop -->|i<Period| Accumulate[Gain/Loss Accumulation]
    Loop -->|i==Period| First[Initial RSI - Simple Average]
    Loop -->|i>Period| Next[RSI - Modified Average]

    Null1 --> Loop
    Accumulate --> Loop
    First --> CalcRSI1[RS, RSI Calculation]
    Next --> CalcRSI2[RS, RSI Calculation]
    CalcRSI1 --> Loop
    CalcRSI2 --> Loop
    Loop -->|Complete| End((End))
```

### 🧪 Test Cases

```yaml
id: indicators_formulas_0068
kind: formula
scope: 6. RSI (Relative Strength Index) / 🧪 Test Cases
definition:
  items:
  - subject: Input
```

[indicators_formulas_resource_046](formula_code_reference_policy.md#indicators_formulas_resource_046)

```yaml
id: indicators_formulas_0069
kind: formula
scope: 6. RSI (Relative Strength Index) / 🧪 Test Cases
definition:
  items:
  - subject: Calculation Steps
```

[indicators_formulas_resource_047](formula_code_reference_policy.md#indicators_formulas_resource_047)

---

## 7. MACD

### 📋 Overview

```yaml
id: indicators_formulas_0070
kind: formula
scope: 7. MACD (Moving Average Convergence Divergence) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Detects trend reversals from the difference between 2 moving averages
  - subject: Components
  - subject: MACD Line (public alias `MacdLine`)
    value: Short-term EMA - Long-term EMA
  - subject: Signal Line (public alias `Signal`)
    value: EMA of the MACD Line
  - subject: Histogram (public alias `Histogram`)
    value: MACD Line - Signal Line
```

### Formulas

```yaml
id: indicators_formulas_0071
kind: formula
scope: 7. MACD (Moving Average Convergence Divergence) / 🧮 Formulas
definition:
  items:
  - subject: Default parameters
```

[indicators_formulas_resource_048](formula_code_reference_policy.md#indicators_formulas_resource_048)

```yaml
id: indicators_formulas_0072
kind: formula
scope: 7. MACD (Moving Average Convergence Divergence) / 🧮 Formulas
definition:
  items:
  - subject: 'Step 1 - MACD Line'
```

[indicators_formulas_resource_049](formula_code_reference_policy.md#indicators_formulas_resource_049)

```yaml
id: indicators_formulas_0073
kind: formula
scope: 7. MACD (Moving Average Convergence Divergence) / 🧮 Formulas
definition:
  items:
  - subject: 'Step 2 - Signal Line'
```

[indicators_formulas_resource_050](formula_code_reference_policy.md#indicators_formulas_resource_050)

```yaml
id: indicators_formulas_0074
kind: formula
scope: 7. MACD (Moving Average Convergence Divergence) / 🧮 Formulas
definition:
  items:
  - subject: 'Step 3 - Histogram'
```

[indicators_formulas_resource_051](formula_code_reference_policy.md#indicators_formulas_resource_051)

### 🔄 Calculation Flow

```mermaid
flowchart TD
    Start((Start)) --> EMA12[①Short-term EMA calculation n=12]
    EMA12 --> EMA26[②Long-term EMA calculation n=26]
    EMA26 --> MACD[③MACD = EMA12 - EMA26]
    MACD --> Signal[④Signal = EMA of MACD n=9]
    Signal --> Hist[⑤Histogram = MACD - Signal]
    Hist --> End((End))
```

### ⚙️ Important Implementation Notes

```yaml
id: indicators_formulas_0075
kind: formula
scope: 7. MACD (Moving Average Convergence Divergence) / ⚙️ Important Implementation Notes
definition:
  items:
  - subject: Counting valid MACD data
  - value: Count only points where the MACD line is not `null`
  - value: Signal line calculation starts after MACD becomes valid
  - subject: Handling of initial value
  - value: The initial value of the signal line is the simple average (SMA) of MACD
  - value: Subsequently transitions to EMA calculation
```

### 🧪 Interpretation Guide

```yaml
id: indicators_formulas_0076
kind: formula
scope: 7. MACD (Moving Average Convergence Divergence) / 🧪 Interpretation Guide
definition:
  items:
  - subject: Signals
  - value: MACD line **crosses above** the signal line → Buy signal
  - value: MACD line **crosses below** the signal line → Sell signal
  - value: Histogram is **above 0** → Uptrend
  - value: Histogram is **below 0** → Downtrend
```

---

## 8. BB Derived Indicators (%B, BandWidth)

### 📋 Overview

```yaml
id: indicators_formulas_0077
kind: formula
scope: 8. BB Derived Indicators (%B, BandWidth) / 📋 Overview
definition:
  items:
  - subject: '%B'
    value: Displays where the price lies within the band as a ratio (1.0=Upper, 0.0=Lower)
  - subject: BandWidth
    value: Displays the width of the band (volatility) as a ratio
```

### Formulas

```yaml
id: indicators_formulas_0078
kind: formula
scope: 8. BB Derived Indicators (%B, BandWidth) / 🧮 Formulas
definition:
  items:
  - subject: '%B'
```

[indicators_formulas_resource_052](formula_code_reference_policy.md#indicators_formulas_resource_052)

```yaml
id: indicators_formulas_0079
kind: formula
scope: 8. BB Derived Indicators (%B, BandWidth) / 🧮 Formulas
definition:
  items:
  - subject: BandWidth
```

[indicators_formulas_resource_053](formula_code_reference_policy.md#indicators_formulas_resource_053)

---

## 9. Balance of Power (BOP)

### 📋 Overview

```yaml
id: indicators_formulas_0080
kind: formula
scope: 9. Balance of Power (BOP) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Evaluates the balance of power between buyers and sellers
```

### Formulas
[indicators_formulas_resource_054](formula_code_reference_policy.md#indicators_formulas_resource_054)

```yaml
id: indicators_formulas_0081
kind: formula
scope: 9. Balance of Power (BOP) / 🧮 Formulas
definition:
  items:
  - subject: Boundary condition (High == Low)
    value: "Outputs 0 when High == Low under strict decimal equality (a neutral value where buying and selling are balanced. Not null). When the range is a tiny value that is not 0, returns a finite value using the regular formula."
  - subject: Value range
    value: "For a normal OHLC bar (Low <= Open, Close <= High), because |Close - Open| <= High - Low, the result is in [-1, +1]. Because abnormal OHLC bars are not removed upon loading (non-destructive loading policy), the value in such cases can exceed [-1, +1]."
  - subject: Parameters
    value: "None. Raw value (unsmoothed). Smoothing is a separate proposal as a future optional parameter (the default retains no smoothing)."
  - subject: Implementation and fixed specification
    value: "StockAnalyzer.Core/Models/Indicators/Volume/CoreBopIndicator.cs. High == Low → 0 is fixed by CoreBopIndicatorTests.Calculate_WithZeroRange_ReturnsZero. By the 2026-12-02 owner decision (indicator default review U-9=a), the former description null when close to 0 is revised to match the implementation."
```

---

## 10. Commodity Channel Index (CCI)

### 📋 Overview

```yaml
id: indicators_formulas_0082
kind: formula
scope: 10. Commodity Channel Index (CCI) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Measures the deviation of price from its statistical mean deviation
```

### Formulas

```yaml
id: indicators_formulas_0083
kind: formula
scope: 10. Commodity Channel Index (CCI) / 🧮 Formulas
definition:
  items:
  - subject: 1. Typical Price (TP)
```

[indicators_formulas_resource_055](formula_code_reference_policy.md#indicators_formulas_resource_055)

```yaml
id: indicators_formulas_0084
kind: formula
scope: 10. Commodity Channel Index (CCI) / 🧮 Formulas
definition:
  items:
  - subject: 2. SMA of TP
```

[indicators_formulas_resource_056](formula_code_reference_policy.md#indicators_formulas_resource_056)

```yaml
id: indicators_formulas_0085
kind: formula
scope: 10. Commodity Channel Index (CCI) / 🧮 Formulas
definition:
  items:
  - subject: 3. Mean Deviation (MD)
```

[indicators_formulas_resource_057](formula_code_reference_policy.md#indicators_formulas_resource_057)

```yaml
id: indicators_formulas_0086
kind: formula
scope: 10. Commodity Channel Index (CCI) / 🧮 Formulas
definition:
  items:
  - subject: 4. CCI
```

[indicators_formulas_resource_058](formula_code_reference_policy.md#indicators_formulas_resource_058)

---

## 11. Chande Momentum Oscillator (CMO)

### 📋 Overview

```yaml
id: indicators_formulas_0087
kind: formula
scope: 11. Chande Momentum Oscillator (CMO) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Momentum indicator using the difference between upward and downward price changes over the period
```

### Formulas
[indicators_formulas_resource_059](formula_code_reference_policy.md#indicators_formulas_resource_059)

---

## 12. Coppock Curve

### 📋 Overview

```yaml
id: indicators_formulas_0088
kind: formula
scope: 12. Coppock Curve / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Momentum indicator for detecting long-term buying opportunity signals
```

### Formulas
[indicators_formulas_resource_060](formula_code_reference_policy.md#indicators_formulas_resource_060)

```yaml
id: indicators_formulas_0089
kind: formula
scope: 12. Coppock Curve / 🧮 Formulas
definition:
  items:
  - subject: Standard parameters
    value: Period1=14, Period2=11, Smoothing=10
  - subject: Calculation assumptions and zero-base convention
    value: Assumes a positive price series. For any bar where the ROC base price (past price) is 0, the corresponding ROC term is set to 0 (same convention as CoreRocIndicator). Sign inversion caused by a negative base price is out of specification.
```

---

## 13. Elder Ray Index (Bull/Bear Power)

### 📋 Overview

```yaml
id: indicators_formulas_0090
kind: formula
scope: 13. Elder Ray Index (Bull/Bear Power) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Measures the underlying bullish and bearish pressure in the market
```

### Formulas

```yaml
id: indicators_formulas_0091
kind: formula
scope: 13. Elder Ray Index (Bull/Bear Power) / 🧮 Formulas
definition:
  items:
  - subject: EMA
```

[indicators_formulas_resource_061](formula_code_reference_policy.md#indicators_formulas_resource_061)

```yaml
id: indicators_formulas_0092
kind: formula
scope: 13. Elder Ray Index (Bull/Bear Power) / 🧮 Formulas
definition:
  items:
  - subject: Bull Power
```

[indicators_formulas_resource_062](formula_code_reference_policy.md#indicators_formulas_resource_062)

```yaml
id: indicators_formulas_0093
kind: formula
scope: 13. Elder Ray Index (Bull/Bear Power) / 🧮 Formulas
definition:
  items:
  - subject: Bear Power
```

[indicators_formulas_resource_063](formula_code_reference_policy.md#indicators_formulas_resource_063)

---

## 14. FFT Cycle (Dominant Cycle) & Fourier Transform

### 📋 Overview

```yaml
id: indicators_formulas_0094
kind: formula
scope: 15. FFT Cycle (Dominant Cycle) & Fourier Transform / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Extracts the dominant cycle of price fluctuations using Fast Fourier Transform (FFT) or Discrete Fourier Transform (DFT)
```

### Formulas

```yaml
id: indicators_formulas_0095
kind: formula
scope: 15. FFT Cycle (Dominant Cycle) & Fourier Transform / 🧮 Formulas
definition:
  items:
  - subject: Preprocessing
  - step: '1.'
    value: Adjusts the input period (Period) to the nearest power of 2 (for FFT)
  - step: '2.'
    value: Removes the DC component (average) (Detrend)
  - step: '3.'
    value: Applies a window function such as Hanning Window to reduce noise at both ends
  - subject: Analysis processing
  - step: '1.'
    value: Computes the frequency spectrum
  - step: '2.'
    value: Identifies the frequency component (k) with the maximum amplitude (Magnitude)
  - step: '3.'
    value: Outputs the cycle `Cycle = WindowSize / k`
```

---

## 15. Shannon Entropy

### 📋 Overview

```yaml
id: indicators_formulas_0096
kind: formula
scope: 16. Shannon Entropy / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Measures the "randomness" and "disorder" of price fluctuations using information-theoretic entropy, capturing changes in market state from a different perspective than volatility.
  - subject: Implementation status
    value: "Implemented (IndicatorType.Entropy, CoreEntropyIndicator, registered in IndicatorFactory, WebAiExpansion plan 04 T5). Detailed definitions, parameters, and missing rules are held in the Entropy section (indicators_formulas_0178 to 0180)."
  - subject: Difference from SSAEntropy
    value: "A separate indicator. Entropy is the entropy of the distribution of log return values (count proportions in equal-width bins), and the ordering inside the window does not affect the result. SSAEntropy is the entropy of the eigenvalue spectrum of the price trajectory covariance matrix, and reflects temporal order (lag structure)."
```

### Formulas

```yaml
id: indicators_formulas_0097
kind: formula
scope: 16. Shannon Entropy / 🧮 Formulas
definition:
  items:
  - subject: Definition owner
    value: "Only the Entropy section (indicators_formulas_0179 and 0180) holds the procedure, parameters, and missing rules. Only the formula display (resource below) is placed here."
  - subject: Formula
    value: "Main = -Σ(p_b > 0) p_b × ln(p_b) / ln(BinCount). p_b is the count proportion when dividing log returns inside the window into BinCount equal-width bins. It is a ratio (dimensionless) with a value range from 0 to 1."
```

[indicators_formulas_resource_064](formula_code_reference_policy.md#indicators_formulas_resource_064)

---

## 16. Hurst Exponent

### 📋 Overview

```yaml
id: indicators_formulas_0098
kind: formula
scope: 17. Hurst Exponent / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Measures the "long-term memory" and "fractality" of time-series data to mathematically determine whether the market is trending or mean-reverting.
  - subject: Implementation status
    value: "Implemented (IndicatorType.HurstExponent, CoreHurstExponentIndicator, registered in IndicatorFactory, WebAiExpansion plan 04 T4). Detailed definitions, parameters, and missing rules are held in the Hurst Exponent section (indicators_formulas_0220 to 0222)."
```

<a id="formulas-rescaled-range-analysis"></a>

### Formulas
**Scope:** Rescaled Range Analysis.

```yaml
id: indicators_formulas_0099
kind: formula
scope: 17. Hurst Exponent / 🧮 Formulas (Rescaled Range Analysis)
definition:
  items:
  - step: '1.'
    value: "Window = most recent Period log returns (n = Period). The set of interval lengths is m_0 = n, m_(j+1) = floor(m_j / 2), adopted only while m is greater than or equal to 8."
  - step: '2.'
    value: "For each m, take floor(n / m) non-overlapping intervals (of length m) from the end of the window, and for each interval compute the average μ, cumulative deviation Y_j = Σ(t=1..j)(x_t - μ) (j = 1..m), Range R = max Y_j - min Y_j, and standard deviation S = sqrt(Σ(x_t - μ)^2 / m). Exclude intervals where S = 0."
  - step: '3.'
    value: "Let (R/S)_m be the average of R/S over the remaining intervals. Exclude any m with fewer than 1 remaining interval, or any m where (R/S)_m is less than or equal to 0. If the number of remaining m values is less than 2, return null."
  - step: '4.'
    value: "The Hurst exponent H is the slope of the least-squares line through the points (ln m, ln (R/S)_m). The result is clamped to [0, 1]. No correction (such as Anis-Lloyd) is applied."
```

[indicators_formulas_resource_065](formula_code_reference_policy.md#indicators_formulas_resource_065)
[indicators_formulas_resource_066](formula_code_reference_policy.md#indicators_formulas_resource_066)

---

## 17. Market Structure (BOS / CHoCH)
 

```yaml
id: indicators_formulas_0100
kind: formula
scope: 18. Market Structure (BOS / CHoCH)
definition:
  items:
  - value: '### 📋 Overview'
  - subject: Purpose
    value: Tracks the high and low update process to identify trend continuation (BOS) and reversal (CHoCH).
  - value: '### 🧮 Calculation Logic'
  - step: '1.'
    subject: Pivot Extraction
    value: Extracts swing highs (SH) and swing lows (SL) using the ZigZag algorithm (percentage threshold, default 5.0%). Causal checks use only confirmed Pivots (ConfirmedAtIndex > Index) where a reversal is established on a subsequent bar.
  - step: '2.'
    subject: 'Structure Check (Causal Check - DetectCausal)'
    items:
    - subject: Break Decision Criteria
      value: Decisions are based on confirmed close (Close) breaks (temporary penetrations by high/low wicks are not adopted).
    - subject: Trend Initialization
      value: In the initial state (Trend = 0), the first break determines only the direction (+1 or -1) and does not generate a signal.
    - subject: 'BOS (Uptrend - Trend = +1)'
      value: Occurs when the close breaks above the immediately preceding unconsumed confirmed SH (uptrend continuation).
    - subject: 'CHoCH (Uptrend - Trend = +1)'
      value: Occurs when the close breaks below the immediately preceding unconsumed confirmed SL, reversing the trend (Trend = -1).
    - subject: 'BOS (Downtrend - Trend = -1)'
      value: Occurs when the close breaks below the immediately preceding unconsumed confirmed SL (downtrend continuation).
    - subject: 'CHoCH (Downtrend - Trend = -1)'
      value: Occurs when the close breaks above the immediately preceding unconsumed confirmed SH, reversing the trend (Trend = +1).
    - subject: Pivot Consumption Rule
      value: A broken Pivot becomes consumed (Consumed), preventing duplicate signal generation on the same Pivot.
  - step: '3.'
    subject: Backtest Usage Restriction (Non-Causality Guard)
    value: The drawing Indicator (MarketStructureShift) draws retroactively to unconfirmed subsequent Pivots, making it non-causal (Non-Causal) and unavailable for backtest use (registered in BacktestIndicatorEligibility.NonCausalIndicatorTypes).
```

 ---
 

```yaml
id: indicators_formulas_0101
kind: formula
scope: 18. Market Structure (BOS / CHoCH)
definition:
  items:
  - clauses:
    - fact: '## 16.'
    - fact: Harmonic Pattern
  - value: '### 📋 Overview'
  - subject: Purpose
    value: Detects specific geometric structures (5 points X, A, B, C, D) based on Fibonacci ratios and identifies high-probability reversal zones (PRZ).
  - value: '### 🧮 Calculation Logic'
  - step: '1.'
    subject: Pivot Extraction
    value: 'Identifies wave vertices X, A, B, C, D using multi-scale windows ({2, 3, 5, 8}) of Local Extrema and a per-Leg minimum swing threshold (default 2.0% - DefaultHarmonicMinLegSwingPercent). Retains Legacy mode (rounded integer window) for compatibility.'
  - step: '2.'
    subject: Leg Calculation and Direction Consistency
    value: Calculates the price difference of each wave and validates the alternating directionality of X-A-B-C-D (IsDirectionConsistent).
    items:
    - value: XA = |A - X|
    - value: AB = |B - A|
    - value: BC = |C - B|
    - value: CD = |D - C|
  - step: '3.'
    subject: 'Fibonacci Ratio Decision Rules (SSoT - ChartConstants)'
    items:
    - subject: Gartley
      items:
      - value: 'AB / XA ≒ 0.618 (fixed tolerance - ±0.15)'
      - value: 'BC / AB ≒ 0.382 ~ 0.886 (range tolerance - ±0.10)'
      - value: 'CD / BC ≒ 1.272 ~ 1.618 (range tolerance - ±0.10)'
      - value: 'AD / XA ≒ 0.786 (fixed tolerance - ±0.15)'
    - subject: Bat
      items:
      - value: 'AB / XA ≒ 0.382 ~ 0.500 (range tolerance - ±0.10)'
      - value: 'BC / AB ≒ 0.382 ~ 0.886 (range tolerance - ±0.10)'
      - value: 'CD / BC ≒ 1.618 ~ 2.618 (range tolerance - ±0.10)'
      - value: 'AD / XA ≒ 0.886 (fixed tolerance - ±0.15)'
    - subject: Swan Pattern Direction Separation
      value: Detects WhiteSwan only as a bullish reversal (isBullish=true) and BlackSwan only as a bearish reversal (isBullish=false) to enforce strict direction.
  - step: '4.'
    subject: Confirmation Delay and Screener Conditions
    value: Patterns within 5 bars (inclusive) (PatternMaxBarsSinceConfirmation = 5) of vertex D confirmation (ConfirmedAtIndex = D.Index + window width) are eligible for Screener evaluation.
```

 ---
 

```yaml
id: indicators_formulas_0102
kind: formula
scope: 18. Market Structure (BOS / CHoCH)
definition:
  items:
  - clauses:
    - fact: '## 17.'
    - fact: Auto Elliott Wave
  - value: '### 📋 Overview'
  - subject: Purpose
    value: Applies the absolute rules of Elliott Wave Theory to automatically identify and score motive wave (waves 1-5) and corrective wave (waves A-C) setups.
  - value: '### 🧮 Calculation Logic'
  - step: '1.'
    subject: Segment Extraction
    value: Obtains wave segment candidates from noise-filtered Pivot points.
  - step: '2.'
    subject: Validation of the 3 Absolute Rules (Motive Wave 1-5)
    items:
    - subject: Rule 1
      clauses:
      - fact: Wave 2 must not retrace beyond the starting point of Wave 1.
      - fact: (Wave2.End > Wave1.Start)
    - subject: Rule 2
      clauses:
      - fact: Wave 3 must not be the shortest among Waves 1, 3, and 5.
      - fact: (Length(3) > Min(Length(1), Length(5)))
    - subject: Rule 3
      clauses:
      - fact: Wave 4 must not overlap with the end point (peak) of Wave 1. However, accounting for real market noise, an overlap tolerance of up to a maximum of 5% of Wave 1 length (ElliottOverlapTolerance = 0.05) is applied.
      - fact: (Wave4.End >= Wave1.End - Length(1) * 0.05)
  - step: '3.'
    subject: Corrective Wave A-C Validation
    value: Wave C scoring (ScoreCorrectiveWave) requires both Fibonacci ratios (s1, s2) to be valid (non-conforming 0.0 when s1 == 0 || s2 == 0).
  - step: '4.'
    subject: Wave 5 Divergence Detection
    value: Uses 5-bar ROC (close momentum comparison) to detect momentum decay from Wave 3 to Wave 5.
  - step: '5.'
    subject: Theil-Sen Estimator Application
    value: Applies a regression algorithm in parallel to robustly draw the core trendline of each wave without being misled by extreme peak or bottom wicks.
```

 ---
 

```yaml
id: indicators_formulas_0103
kind: formula
scope: 18. Market Structure (BOS / CHoCH)
definition:
  items:
  - clauses:
    - fact: '## 18.'
    - fact: Robust Linear Regression (Theil-Sen Estimator)
  - value: '### 📋 Overview'
  - subject: Purpose
    value: Minimizes the impact of outliers (such as abnormal wicks) to compute true trendlines and channels.
  - value: '### 🧮 Formulas'
  - step: '1.'
    value: Computes the slope mᵢⱼ for all combinations of 2 points (Pᵢ, Pⱼ).
  - step: '2.'
    value: Takes the **median (Median)** of the set of all slopes M = {mᵢⱼ} as the final slope m_robust.
  - step: '3.'
    value: Uses the median slope and takes the median of the intercepts passing through each point as the final intercept b_robust.
  - step: '4.'
    subject: Robust Coefficient of Determination (R²) and ATR Normalization Floor
    value: To prevent the issue where R² is evaluated as 0 when total variation (SStot) is tiny such as on a horizontal line, applies an ATR normalization floor max(SStot, n * ATR²) to the denominator to evaluate goodness of fit (CalculateRobustFit).
```

---

## 18. Fisher Transform

```yaml
id: indicators_formulas_0104
kind: formula
scope: 19. Fisher Transform
definition:
  items:
  - subject: Indicator Name
    value: Fisher Transform
```

### 📋 Overview

```yaml
id: indicators_formulas_0105
kind: formula
scope: 19. Fisher Transform / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Brings the price distribution closer to a normal distribution to identify clear turning points
```

<a id="formulas-ehlers"></a>

### Formulas
**Scope:** Ehlers.

```yaml
id: indicators_formulas_0106
kind: formula
scope: 19. Fisher Transform / 🧮 Formulas (Ehlers)
definition:
  items:
  - subject: 1. Normalization (-1.0 to 1.0)
    clauses:
    - fact: '$\text{Price} = (\text{High} + \text{Low}) / 2$'
    - fact: '$\text{Min} = \min(\text{Low}, \text{Period}), \quad \text{Max} = \max(\text{High}, \text{Period})$'
    - fact: 'When $\text{Max} = \text{Min}$, $\text{Value1} = 0$'
    - fact: '$\text{Value1} = 0.66 \times \left(\frac{\text{Price} - \text{Min}}{\text{Max} - \text{Min}} - 0.5\right) + 0.67 \times \text{Value1}_{\text{prev}}$'
    - fact: 'Clips $\text{Value1}$ to $[-0.999, 0.999]$'
```

[indicators_formulas_resource_067](formula_code_reference_policy.md#indicators_formulas_resource_067)

```yaml
id: indicators_formulas_0107
kind: formula
scope: 19. Fisher Transform / 🧮 Formulas (Ehlers)
definition:
  items:
  - subject: 2. Fisher Transform
    clauses:
    - fact: '$\text{Fisher} = 0.5 \times \ln\left(\frac{1 + \text{Value1}}{1 - \text{Value1}}\right) + 0.5 \times \text{Fisher}_{\text{prev}}$'
    - fact: '$\text{Signal} = \text{Fisher}_{\text{prev}}$'
```

[indicators_formulas_resource_068](formula_code_reference_policy.md#indicators_formulas_resource_068)

---

## 19. Gator Oscillator

### 📋 Overview

```yaml
id: indicators_formulas_0108
kind: formula
scope: 16. Gator Oscillator / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Displays the divergence (expansion and convergence) of the 3 lines of the Alligator indicator
```

### Formulas

```yaml
id: indicators_formulas_0109
kind: formula
scope: 16. Gator Oscillator / 🧮 Formulas
definition:
  items:
  - subject: Upper Bar (Green/Red)
```

[indicators_formulas_resource_069](formula_code_reference_policy.md#indicators_formulas_resource_069)

```yaml
id: indicators_formulas_0110
kind: formula
scope: 16. Gator Oscillator / 🧮 Formulas
definition:
  items:
  - subject: Lower Bar (Green/Red)
```

[indicators_formulas_resource_070](formula_code_reference_policy.md#indicators_formulas_resource_070)

---

## 20. MA Deviation Rate

### 📋 Overview

```yaml
id: indicators_formulas_0111
kind: formula
scope: 17. MA Deviation Rate / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Displays how far the current price is from the moving average as a %
```

### Formulas
[indicators_formulas_resource_071](formula_code_reference_policy.md#indicators_formulas_resource_071)

```yaml
id: indicators_formulas_0112
kind: formula
scope: 17. MA Deviation Rate / 🧮 Formulas
definition:
  items:
  - subject: Baseline type
    value: 'MaType selects a member of MovingAverageType (13 choices, default SMA); Period defaults to 25 bars.'
  - subject: Missing values
    value: 'Null if the input or baseline is missing, the baseline is zero, or the history is insufficient.'
```

---

## 21. McClellan Oscillator (Single Stock Approx)

### 📋 Overview

```yaml
id: indicators_formulas_0113
kind: formula
scope: 18. McClellan Oscillator (Single Stock Approx) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Momentum approximation based on Close/Open of a single symbol rather than market breadth (Advance/Decline)
  - subject: Implementation Status
    value: "This single-symbol approximation concept is not implemented as a standalone indicator. The registered IndicatorType.McClellanOscillator is implemented as a universe market advance/decline indicator (CoreMcClellanOscillatorIndicator), and the canonical definition is in the McClellanOscillator section (indicators_formulas_0581 to 0584)."
```

### Formulas

```yaml
id: indicators_formulas_0114
kind: formula
scope: 18. McClellan Oscillator (Single Stock Approx) / 🧮 Formulas
definition:
  items:
  - subject: Definition
  - subject: Up
    value: Close >= Open
  - subject: Down
    value: Close < Open
  - subject: Calculation
```

[indicators_formulas_resource_072](formula_code_reference_policy.md#indicators_formulas_resource_072)

---

## 22. Money Flow Index (MFI)

### 📋 Overview

```yaml
id: indicators_formulas_0115
kind: formula
scope: 19. Money Flow Index (MFI) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: RSI that accounts for volume (Volume-weighted RSI)
```

### Formulas

```yaml
id: indicators_formulas_0116
kind: formula
scope: 19. Money Flow Index (MFI) / 🧮 Formulas
definition:
  items:
  - subject: 1. Typical Price (TP)
    value: '`(H+L+C)/3`'
  - subject: 2. Raw Money Flow
    value: '`TP * Volume`'
  - subject: 3. Ratio
```

[indicators_formulas_resource_073](formula_code_reference_policy.md#indicators_formulas_resource_073)

```yaml
id: indicators_formulas_0117
kind: formula
scope: 19. Money Flow Index (MFI) / 🧮 Formulas
definition:
  items:
  - subject: 4. MFI
  - subject: Boundary (No Volume Flow)
    value: 50 when both positive money flow and negative money flow within the period are 0 (same neutral value as RSI avgGain = avgLoss = 0). 100 when only negative flow is 0 and positive flow is non-0. Owner decision D-3=A, 2026-10-30.
```

[indicators_formulas_resource_074](formula_code_reference_policy.md#indicators_formulas_resource_074)

---

## 23. Momentum

### 📋 Overview

```yaml
id: indicators_formulas_0118
kind: formula
scope: 20. Momentum / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Measures the rate of change of price
```

### Formulas
[indicators_formulas_resource_075](formula_code_reference_policy.md#indicators_formulas_resource_075)

---

## 24. Qstick

### 📋 Overview

```yaml
id: indicators_formulas_0119
kind: formula
scope: 21. Qstick / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Analyzes open and close trends using the average of candlestick bodies
```

### Formulas
[indicators_formulas_resource_076](formula_code_reference_policy.md#indicators_formulas_resource_076)

---

## 25. Rank Correlation Index (RCI)

### 📋 Overview

```yaml
id: indicators_formulas_0120
kind: formula
scope: 22. Rank Correlation Index (RCI) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Correlation between "date rank" and "price rank" (Spearman rank correlation coefficient)
```

### Formulas
[indicators_formulas_resource_077](formula_code_reference_policy.md#indicators_formulas_resource_077)

```yaml
id: indicators_formulas_0121
kind: formula
scope: 22. Rank Correlation Index (RCI) / 🧮 Formulas
definition:
  items:
  - subject: '+100'
    value: Perfect uptrend (price rises as dates progress)
  - subject: '-100'
    value: Perfect downtrend
```

---

## 26. Rate of Change (ROC)

### 📋 Overview

```yaml
id: indicators_formulas_0122
kind: formula
scope: 23. Rate of Change (ROC) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Price rate of change per period (%)
```

### Formulas
[indicators_formulas_resource_078](formula_code_reference_policy.md#indicators_formulas_resource_078)

---

## 27. Schaff Trend Cycle (STC)

### 📋 Overview

```yaml
id: indicators_formulas_0123
kind: formula
scope: 24. Schaff Trend Cycle (STC) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Applies double stochastic calculation to MACD to clarify trend cycles
```

### Formulas

```yaml
id: indicators_formulas_0124
kind: formula
scope: 24. Schaff Trend Cycle (STC) / 🧮 Formulas
definition:
  items:
  - subject: 1. MACD
```

[indicators_formulas_resource_079](formula_code_reference_policy.md#indicators_formulas_resource_079)

```yaml
id: indicators_formulas_0125
kind: formula
scope: 24. Schaff Trend Cycle (STC) / 🧮 Formulas
definition:
  items:
  - subject: 2. Stochastic of MACD (Cycle 1)
```

[indicators_formulas_resource_080](formula_code_reference_policy.md#indicators_formulas_resource_080)

```yaml
id: indicators_formulas_0126
kind: formula
scope: 24. Schaff Trend Cycle (STC) / 🧮 Formulas
definition:
  items:
  - subject: 3. Stochastic of PF1 (Cycle 2)
```

[indicators_formulas_resource_081](formula_code_reference_policy.md#indicators_formulas_resource_081)

```yaml
id: indicators_formulas_0127
kind: formula
scope: 24. Schaff Trend Cycle (STC) / 🧮 Formulas
definition:
  items:
  - value: Note - the actual implementation uses StochasticHelper
```

---

## 28. Stochastic Momentum Index (SMI)

### 📋 Overview

```yaml
id: indicators_formulas_0128
kind: formula
scope: 25. Stochastic Momentum Index (SMI) / 📋 Overview
definition:
  items:
  - subject: Purpose
    clauses:
    - fact: Extended version of Stochastic.
    - fact: Displays how far the current close is from the midpoint of the high-low range
  - subject: Boundary Conditions and Value Range (`L-02`)
    clauses:
    - fact: 'When `0.5 * Range == 0m` (smoothed range is zero), outputs the neutral midpoint `0m` (`CoreSmiIndicator`).'
    - fact: 'Following the original Blau definition, `100m * (Diff / (0.5m * Range))` is not clamped to `[-100, 100]` (retains EMA overshoot).'
  - subject: Warm-up (`CoreSmiIndicator`, 0-based bar index)
    clauses:
    - fact: 'First SMI value at index `Period + Smooth1 + Smooth2 - 3` (19 with the defaults 14, 5, 3).'
    - fact: 'A series shorter than `Period + Smooth1 + Smooth2 - 2` bars (20 with the defaults) has no value; a longer series is not held back further, so the value of a bar does not depend on how many bars follow it.'
    - fact: 'Signal line = EMA of SMI over `SignalPeriod`; first value at index `Period + Smooth1 + Smooth2 + SignalPeriod - 4` (23 with the defaults, `SignalPeriod` 5). `SignalPeriod` is not part of the minimum series length.'
```

<a id="formulas-blau"></a>

### Formulas
**Scope:** Blau.

[indicators_formulas_resource_082](formula_code_reference_policy.md#indicators_formulas_resource_082)

---

## 29. Stochastic Oscillator

### 📋 Overview

```yaml
id: indicators_formulas_0129
kind: formula
scope: 26. Stochastic Oscillator / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Position of the current price within the past range (%)
```

### Formulas
[indicators_formulas_resource_083](formula_code_reference_policy.md#indicators_formulas_resource_083)

```yaml
id: indicators_formulas_0130
kind: formula
scope: 26. Stochastic Oscillator / 🧮 Formulas
definition:
  items:
  - value: Outputs Slow %K as the primary series (Main). Outputs Slow %K, Slow %D as additional series. Parameters are KPeriod, DPeriod, Smooth.
```

---

## 30. TRIX

### 📋 Overview

```yaml
id: indicators_formulas_0131
kind: formula
scope: 27. TRIX / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Oscillator using the rate of change of a 3-times smoothed EMA
```

### Formulas
[indicators_formulas_resource_084](formula_code_reference_policy.md#indicators_formulas_resource_084)
<!-- slide -->

---

## 31. Ultimate Oscillator

### 📋 Overview

```yaml
id: indicators_formulas_0132
kind: formula
scope: 28. Ultimate Oscillator / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Oscillator using the weighted average of 3 different periods (short-term, medium-term, long-term)
```

### Formulas

```yaml
id: indicators_formulas_0133
kind: formula
scope: 28. Ultimate Oscillator / 🧮 Formulas
definition:
  items:
  - step: '1.'
    subject: Buy Pressure (BP)
    value: '`Close - Min(Low, PrevClose)`'
  - step: '2.'
    subject: True Range (TR)
    value: '`Max(High, PrevClose) - Min(Low, PrevClose)`'
  - step: '3.'
    subject: Average (A)
    value: '`Sum(BP, Period) / Sum(TR, Period)`'
  - subject: Final Calculation
```

[indicators_formulas_resource_085](formula_code_reference_policy.md#indicators_formulas_resource_085)

---

## 32. Williams %R

### 📋 Overview

```yaml
id: indicators_formulas_0134
kind: formula
scope: 29. Williams %R / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Contrarian oscillator similar to Stochastic (displayed from 0~-100)
```

### Formulas
[indicators_formulas_resource_086](formula_code_reference_policy.md#indicators_formulas_resource_086)


---

## Adx (Average Directional Index)

```yaml
id: indicators_formulas_0135
kind: formula
scope: Adx (Average Directional Index)
definition:
  items:
  - clauses:
    - fact: Indicator that measures trend strength.
    - fact: Does not indicate direction, only trend strength.
```

### Formulas

```yaml
id: indicators_formulas_0136
kind: formula
scope: Adx (Average Directional Index) / Formulas
definition:
  items:
  - step: '1.'
    subject: TR (True Range)
```

[indicators_formulas_resource_087](formula_code_reference_policy.md#indicators_formulas_resource_087)

```yaml
id: indicators_formulas_0137
kind: formula
scope: Adx (Average Directional Index) / Formulas
definition:
  items:
  - step: '2.'
    subject: Directional Movement (DM)
    value: 'Use the DMI directional-move selection in the linked Wilder resource.'
  - step: '3.'
    subject: Smoothed TR/DM (Wilder's Smoothing)
    value: 'DMI smooths sums. The linked Wilder resource distinguishes those sums from their scaled means.'
  - step: '4.'
    subject: DI (Directional Indicator)
    value: 'Use the DI ratios and their zero guard in the linked Wilder resource.'
  - step: '5.'
    subject: DX
    value: 'Use the linked DX ratio and zero guard.'
  - step: '6.'
    subject: ADX
    value: 'Use the linked ADX seed, recurrence and null-tail rules.'
```

[Wilder directional movement, smoothed sums and DI (api_specification_resource_049)](formula_code_reference_policy.md#api_specification_resource_049)
[DX and ADX (api_specification_resource_050)](formula_code_reference_policy.md#api_specification_resource_050)

### Parameters

```yaml
id: indicators_formulas_0138
kind: formula
scope: Adx (Average Directional Index) / Parameters
definition:
  items:
  - subject: Period
    value: 'Calculation period (default - 14)'
```

---

## Adxr (Average Directional Movement Index Rating)

```yaml
id: indicators_formulas_0139
kind: formula
scope: Adxr (Average Directional Movement Index Rating)
definition:
  items:
  - value: Indicator representing a smoothed version of ADX or the momentum of ADX.
```

### Formulas
[indicators_formulas_resource_088](formula_code_reference_policy.md#indicators_formulas_resource_088)

### Parameters

```yaml
id: indicators_formulas_0140
kind: formula
scope: Adxr (Average Directional Movement Index Rating) / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period for ADX
  - subject: AdxrPeriod
    value: Past period for comparison (gap)
```

---

## Alligator

```yaml
id: indicators_formulas_0141
kind: formula
scope: Alligator
definition:
  items:
  - value: Trend indicator devised by Bill Williams using 3 shifted moving average lines (SMMA).
```

### Formulas

```yaml
id: indicators_formulas_0142
kind: formula
scope: Alligator / Formulas
definition:
  items:
  - step: '1.'
    subject: Jaw (blue line)
    value: 13-period SMMA, shifted forward by 8 periods
```

[indicators_formulas_resource_089](formula_code_reference_policy.md#indicators_formulas_resource_089)

```yaml
id: indicators_formulas_0143
kind: formula
scope: Alligator / Formulas
definition:
  items:
  - step: '2.'
    subject: Teeth (red line)
    value: 8-period SMMA, shifted forward by 5 periods
```

[indicators_formulas_resource_090](formula_code_reference_policy.md#indicators_formulas_resource_090)

```yaml
id: indicators_formulas_0144
kind: formula
scope: Alligator / Formulas
definition:
  items:
  - step: '3.'
    subject: Lips (green line)
    value: 5-period SMMA, shifted forward by 3 periods
```

[indicators_formulas_resource_091](formula_code_reference_policy.md#indicators_formulas_resource_091)
   

```yaml
id: indicators_formulas_0145
kind: formula
scope: Alligator / Formulas
definition:
  items:
  - value: ※ MedianPrice = (High + Low) / 2
```

### Parameters

```yaml
id: indicators_formulas_0146
kind: formula
scope: Alligator / Parameters
definition:
  items:
  - subject: JawPeriod/Offset
    value: 'Jaw period/shift (default - 13/8)'
  - subject: TeethPeriod/Offset
    value: 'Teeth period/shift (default - 8/5)'
  - subject: LipsPeriod/Offset
    value: 'Lips period/shift (default - 5/3)'
```

---

## Aroon

```yaml
id: indicators_formulas_0147
kind: formula
scope: Aroon
definition:
  items:
  - clauses:
    - fact: Indicator that measures trend direction and strength.
    - fact: Based on the number of days elapsed since the most recent high and low.
```

### Formulas

```yaml
id: indicators_formulas_0148
kind: formula
scope: Aroon / Formulas
definition:
  items:
  - subject: Aroon Up
```

[indicators_formulas_resource_092](formula_code_reference_policy.md#indicators_formulas_resource_092)

```yaml
id: indicators_formulas_0149
kind: formula
scope: Aroon / Formulas
definition:
  items:
  - subject: Aroon Down
```

[indicators_formulas_resource_093](formula_code_reference_policy.md#indicators_formulas_resource_093)

```yaml
id: indicators_formulas_0150
kind: formula
scope: Aroon / Formulas
definition:
  items:
  - subject: Aroon Oscillator
```

[indicators_formulas_resource_094](formula_code_reference_policy.md#indicators_formulas_resource_094)

### Parameters

```yaml
id: indicators_formulas_0151
kind: formula
scope: Aroon / Parameters
definition:
  items:
  - subject: Period
    value: 'Calculation period (default - 25)'
```

---

## Choppiness Index

```yaml
id: indicators_formulas_0152
kind: formula
scope: Choppiness Index
definition:
  items:
  - value: Indicator that determines whether the market is in a trending state or a ranging (choppy) state.
```

### Formulas
[indicators_formulas_resource_095](formula_code_reference_policy.md#indicators_formulas_resource_095)

```yaml
id: indicators_formulas_0153
kind: formula
scope: Choppiness Index / Formulas
definition:
  items:
  - value: Closer to 0 indicates a trend, and closer to 100 indicates a range.
  - value: Generally, greater than or equal to 61.8 is considered ranging, and less than or equal to 38.2 is considered trending.
  - subject: Boundary Conditions (`H-03`)
    value: 'When `Period < 2` (to prevent division by zero from $\log_{10}(1) = 0$) or `candles.Count < Period + 1`, returns `null` for all series (`CoreChoppinessIndexIndicator`).'
```

### Parameters

```yaml
id: indicators_formulas_0154
kind: formula
scope: Choppiness Index / Parameters
definition:
  items:
  - subject: Period
    value: 'Calculation period (default - 14)'
```

---

## Classic Pivot Points

```yaml
id: indicators_formulas_0155
kind: formula
scope: Classic Pivot Points
definition:
  items:
  - value: Leading indicator that calculates support and resistance lines based on the high, low, and close of the reference period (SourcePeriod). The default is the immediately preceding bar, which has the same meaning as "previous day price" on a daily chart. The unit is price (price-native).
  - subject: How Values Are Determined for Each Reference Period
    value: PreviousBar (default) computes bar i from the H, L, C of bar i-1 (bar 0 is null for all series). Week and Month determine the period from the bar timestamp via TimeFrameAggregator.GetPeriodKey (W1 = ISO week starting Monday, MN1 = calendar month) and retain the maximum high, minimum low, and last close of the period being scanned. When the period key of bar i differs from bar i-1, the period being scanned becomes the finalized previous period. While there is no finalized previous period, all series are null; once available, all bars in the same period receive the same values computed from the H, L, C of the previous period. Even if the first bar of the week is Tuesday due to a holiday, it is treated as the same week. Bars after the current period are not used.
  - subject: Parity with Drawing Tool
    value: Matches the values at the same point in time of ClassicPivotPointsObject (PivotPeriod.Week is 7 days starting Monday, Month is calendar month) (verified in Tests/StockAnalyzer.Avalonia.Tests/Drawing/ClassicPivotPointsIndicatorParityTests). The drawing tool side is not modified.
```

### Formulas

```yaml
id: indicators_formulas_0156
kind: formula
scope: Classic Pivot Points / Formulas
definition:
  items:
  - value: '**Pivot (P)** = (High + Low + Close) / 3'
  - value: '**R1** = 2 × P - Low'
  - value: '**S1** = 2 × P - High'
  - value: '**R2** = P + (High - Low)'
  - value: '**S2** = P - (High - Low)'
  - value: '**R3** = High + 2 × (P - Low)'
  - value: '**S3** = Low - 2 × (High - P)'
```

### Parameters

```yaml
id: indicators_formulas_0157
kind: formula
scope: Classic Pivot Points / Parameters
definition:
  items:
  - subject: SourcePeriod
    value: Only the 3 values of PivotSourcePeriod. PreviousBar (default, immediately preceding bar), Week (immediately preceding completed ISO week), Month (immediately preceding completed calendar month). Annual is not implemented (decision U-04=A). The parameter class is CoreClassicPivotPointsParameter. For Week and Month, the display name appends the period as in ClassicPivotPoints (Week). The previously documented SourceTimeframe (specifying a timeframe) did not exist in the implementation and was replaced with SourcePeriod
```

---

## Correlation

```yaml
id: indicators_formulas_0158
kind: formula
scope: Correlation
definition:
  items:
  - value: Statistical indicator based on the Pearson Correlation Coefficient that computes rolling correlation of "price vs volume" for a single symbol or "price vs price" between 2 symbols.
```

### Calculation Mode (Dual Mode & Rate of Return Mode)

```yaml
id: indicators_formulas_0159
kind: formula
scope: Correlation / Calculation Mode (Dual Mode & Rate of Return Mode)
definition:
  items:
  - step: '1.'
    subject: Dual Mode Switching
    items:
    - subject: '**Price vs Volume Mode** (when `ComparisonSymbol` is unspecified / empty)'
      value: Computes the correlation between the primary price series $X$ and the volume series $Y = \text{Volume}$.
    - subject: '**Cross-Ticker Mode** (when `ComparisonSymbol` is specified)'
      value: Computes the correlation between the primary price series $X$ and the comparison symbol price series $Y$ on the dates both symbols have (indicators_formulas_0611).
  - step: '2.'
    subject: '**Rate of Return Conversion Mode** (`CorrelationCalculationMode`)'
    items:
    - subject: '**PriceLevel** (default)'
      value: Uses the raw price and volume level series as is.
    - subject: LogReturn
      value: Converts to continuous log rate of return $R_t = \ln(P_t / P_{t-1})$ before computing the correlation (eliminates spurious correlation caused by trends).
```

<a id="formulas-expanded-pearson-correlation"></a>

### Formulas
**Scope:** Expanded Pearson Correlation.

```yaml
id: indicators_formulas_0160
kind: formula
scope: Correlation / Formulas (Expanded Pearson Correlation)
definition:
  items:
  - subject: For rolling period $N = \text{Period}$, scans the sum of products within the valid sample window at each time $t$
```

[indicators_formulas_resource_096](formula_code_reference_policy.md#indicators_formulas_resource_096)
[indicators_formulas_resource_097](formula_code_reference_policy.md#indicators_formulas_resource_097)
[indicators_formulas_resource_098](formula_code_reference_policy.md#indicators_formulas_resource_098)

[indicators_formulas_resource_099](formula_code_reference_policy.md#indicators_formulas_resource_099)

```yaml
id: indicators_formulas_0161
kind: formula
scope: Correlation / Formulas (Expanded Pearson Correlation)
definition:
  items:
  - subject: Value range
    value: $-1.0 \le r_t \le 1.0$ (fixed sub-window $Y$ axis $[-1.0, 1.0]$, baseline $0.00$)
  - subject: Autocorrelation guarantee
    value: When the base symbol and the comparison symbol are the same symbol, $r_t \equiv 1.0$
```

### Parameters

```yaml
id: indicators_formulas_0162
kind: formula
scope: Correlation / Parameters
definition:
  items:
  - subject: Period
    value: 'Rolling calculation period (number of bars, default - 20, range - 2~1000)'
  - subject: ComparisonSymbol
    value: Comparison ticker symbol (Price vs Volume mode when blank)
  - subject: ComparisonPriceSource
    value: 'Price source for the comparison symbol (default - `Close`)'
  - subject: CalculationMode
    value: Calculation basis (`PriceLevel` [raw price level] or `LogReturn` [log rate of return])
```

---

## Darvas Box

```yaml
id: indicators_formulas_0163
kind: formula
scope: Darvas Box
definition:
  items:
  - clauses:
    - fact: Trend-following indicator based on the Box Theory of Nicolas Darvas.
    - fact: Forms a new box when updating to a new high.
```

### Logic

```yaml
id: indicators_formulas_0164
kind: formula
scope: Darvas Box / Logic
definition:
  items:
  - step: '1.'
    value: Sets the upper limit (Top) of the box based on a new high.
  - step: '2.'
    value: Waits until subsequent price does not exceed Top and the low over a fixed period confirms the lower limit (Bottom).
  - step: '3.'
    clauses:
    - fact: Starts a new box when breaking above Top.
    - fact: Generates a stop-loss signal when breaking below Bottom.
```

### Parameters

```yaml
id: indicators_formulas_0165
kind: formula
scope: Darvas Box / Parameters
definition:
  items:
  - subject: Period
    value: Period required for box confirmation
```

---

## Darvas Box Signal

```yaml
id: indicators_formulas_0166
kind: formula
scope: Darvas Box Signal
definition:
  items:
  - value: Detects breakout signals of Darvas Box.
```

### Output

```yaml
id: indicators_formulas_0167
kind: formula
scope: Darvas Box Signal / Output
definition:
  items:
  - subject: Buy
    value: 1 on upper limit breakout
  - subject: Sell
    value: -1 on lower limit breakout
  - subject: Neutral
    value: '0'
```

### Parameters

```yaml
id: indicators_formulas_0168
kind: formula
scope: Darvas Box Signal / Parameters
definition:
  items:
  - subject: Period
    value: Box period
```

---

## Dmi (Directional Movement Index)

```yaml
id: indicators_formulas_0169
kind: formula
scope: Dmi (Directional Movement Index)
definition:
  items:
  - value: Indicator that displays +DI and -DI, the two directional components used by ADX; both share the same Wilder DMI initialization.
```

### Formulas

```yaml
id: indicators_formulas_0170
kind: formula
scope: Dmi (Directional Movement Index) / Formulas
definition:
  items:
  - subject: +DI
    value: Upward directional strength (see the ADX section)
  - subject: -DI
    value: Downward directional strength (see the ADX section)
```

[DMI first-bar true range (indicators_formulas_resource_087)](formula_code_reference_policy.md#indicators_formulas_resource_087 "Cross-reference")
[DMI movement, seed, units and nulls (api_specification_resource_049)](formula_code_reference_policy.md#api_specification_resource_049)

### Parameters

```yaml
id: indicators_formulas_0171
kind: formula
scope: Dmi (Directional Movement Index) / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
```

---

## Elder Impulse System

```yaml
id: indicators_formulas_0172
kind: formula
scope: Elder Impulse System
definition:
  items:
  - value: Trend decision system using MACD and EMA devised by Dr. Alexander Elder.
```

### Logic

```yaml
id: indicators_formulas_0173
kind: formula
scope: Elder Impulse System / Logic
definition:
  items:
  - subject: Green (Buy)
    value: EMA rises and MACD histogram rises
  - subject: Red (Sell)
    value: EMA falls and MACD histogram falls
  - subject: Blue (Neutral)
    value: All other cases
```

### Parameters

```yaml
id: indicators_formulas_0174
kind: formula
scope: Elder Impulse System / Parameters
definition:
  items:
  - subject: Period
    value: 'EMA period (standard - 13)'
  - subject: AdxPeriod/MacdPeriod
    value: (Fixed or variable depending on implementation)
```

---

## Engle-Granger Test

```yaml
id: indicators_formulas_0175
kind: formula
scope: Engle-Granger Test
definition:
  items:
  - subject: Implementation status
    value: "Unimplemented (Obsolete) - IndicatorType.EngleGrangerTest is retained to preserve the ordinal of the enum and is marked with [Obsolete], but the class is not registered in IndicatorFactory and is not listed in the Screener group. The following definition is not calculated."
  - clauses:
    - fact: Statistical indicator that tests the cointegration relationship between 2 time series (here Close and Open).
    - fact: Performs a unit root test on the residual error.
```

### Formulas

```yaml
id: indicators_formulas_0176
kind: formula
scope: Engle-Granger Test / Formulas
definition:
  items:
  - step: '1.'
    value: Performs the regression $Close = \alpha + \beta \times Open + \epsilon$.
  - step: '2.'
    value: Applies an ADF test (a simplified version) to the residual $\epsilon$ and evaluates stationarity.
  - step: '3.'
    value: Outputs the t-statistic as the score.
```

### Parameters

```yaml
id: indicators_formulas_0177
kind: formula
scope: Engle-Granger Test / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
```

---

## Entropy

```yaml
id: indicators_formulas_0178
kind: formula
scope: Entropy
definition:
  items:
  - value: Measures the randomness (uncertainty) of price fluctuations using information-theoretic entropy.
  - subject: Implementation status
    value: "Implemented (IndicatorType.Entropy, CoreEntropyIndicator, registered in IndicatorFactory, WebAiExpansion plan 04 T5)."
  - subject: Output unit
    value: "Ratio (dimensionless), value range 0 to 1 (1 when uniformly distributed across BinCount bins, 0 when all values are identical). Sub-panel, Y axis fixed from 0 to 1."
  - subject: Difference from previous specification
    value: "The previous specification uses unnormalized -Σ p log p. This implementation divides by ln(BinCount) to scale from 0 to 1 (decision D-20=A')."
  - subject: Difference from SSAEntropy
    value: "SSAEntropy (SSA Spectral Concentration Entropy) is the entropy of the eigenvalue spectrum of the price trajectory covariance matrix. Entropy is the entropy of the value distribution of log returns and does not use time order."
```

### Formulas

```yaml
id: indicators_formulas_0179
kind: formula
scope: Entropy / Formulas
definition:
  items:
  - step: '1.'
    value: "Window for bar i (i greater than or equal to Period) = Period log returns from r_(i-Period+1) to r_i. r_k = ln(P_k / P_(k-1)), where P is the price from PriceSource (default Close)."
  - step: '2.'
    value: "lo = minimum of the window, hi = maximum of the window. When hi = lo, output is 0."
  - step: '3.'
    value: "Bin index b = min(BinCount - 1, floor((r - lo) / (hi - lo) × BinCount)) (equal width). p_b = count of bin b / Period."
  - step: '4.'
    value: $$ Entropy = - \sum_{p_b > 0} p_b \ln(p_b) / \ln(BinCount) $$
```

### Parameters

```yaml
id: indicators_formulas_0180
kind: formula
scope: Entropy / Parameters
definition:
  items:
  - subject: Period
    value: "int, default 30, range [5, 1000], unit is bar (number of log returns inside the window). For d=4, PermutationEntropy requires Period >= 27, and for d=5, it requires Period >= 124; when insufficient, only PermutationEntropy is null."
  - subject: BinCount
    value: "int, default 10, range [2, 100]. Number of bins dividing the interval between the window minimum and maximum into equal widths."
  - subject: EmbeddingDimension
    value: "int, default 3, range [3, 5]. Embedding dimension d of normalized permutation entropy (PermutationEntropy) (for d=4, Period >= 27 is required; for d=5, Period >= 124 is required)."
  - subject: SampleEntropyDimension
    value: "int, default 2, range [1, 3]. Template length m of sample entropy (SampleEntropy, Richman-Moorman 2000)."
  - subject: ToleranceMultiplier
    value: "double, default 0.2, range [0.05, 1.0]. Tolerance multiplier r of sample entropy (tolerance = r × sample_stddev). When countB > 0 && countA == 0, uses continuity floor ln(2 * countB); when countB == 0, returns null."
  - subject: Output series
    value: "Main (normalized Shannon entropy [0, 1]), PermutationEntropy (normalized permutation entropy hNats / ln(d!) [0, 1]), SampleEntropy (sample entropy >= 0). Parameter class is CoreEntropyParameter."
  - subject: Missing rule
    value: "The first Period bars (bar index 0 to Period - 1) are null. Returns null if there is any price that is null or less than or equal to 0 producing even 1 invalid return inside the window. Output length is the same as the number of candlesticks. Values outside the range (other than 0 to 1) are not clamped."
  - subject: Causality
    value: "The value at bar t is computed only from bars up to and including t."
  - subject: Default settings and registration
    value: "Adds an item to DefaultCoreIndicatorSettings (category Other, sub-panel, Main = RsiColor, MinValue 0, MaxValue 1). Screener is Math group. Training Wizard normalization default is None (bounded dimensionless). Not included in the backtest eligibility list (single symbol and causal)."
  - subject: Warm-up
    value: "GetRequiredWarmupBars = Period."
```

---

## FFT Cycle (Dominant Cycle)

```yaml
id: indicators_formulas_0181
kind: formula
scope: FFT Cycle (Dominant Cycle)
definition:
  items:
  - value: Indicator that applies a Hanning window to a rolling window to perform a Fast Fourier Transform (FFT) and extracts the dominant cycle (Dominant Cycle) along with its strength and phase.
```

### Formulas

```yaml
id: indicators_formulas_0182
kind: formula
scope: FFT Cycle (Dominant Cycle) / Formulas
definition:
  items:
  - step: '1.'
    value: Removes the DC component (average) from the most recent `WindowSize` prices (detrending). Window width W rounds the requested value to the nearest power of 2 (exact midpoint rounds down; e.g., 100→128, 96→64, lower limit 4; actual window width is shown in the tooltip). Bars with fewer than W bars in the window are missing. Zero padding is not performed.
  - step: '2.'
    value: Applies a symmetric Hanning window w_n = 0.5 − 0.5·cos(2πn/(W−1)) and computes the spectrum with the existing Radix-2 FFT (`FourierTransform`, unchanged). Does not apply window amplitude correction (unnecessary for Cycle Strength because it is a ratio; Oscillator is normalized by W/2).
  - step: '3.'
    value: Excluding the DC component (k=0), selects the bin $k$ with the maximum amplitude in k = 1..W/2 as the dominant frequency (first bin on a tie). Cycle = W / k (no interpolation; cycle W for k=1 is also allowed).
```

[indicators_formulas_resource_100](formula_code_reference_policy.md#indicators_formulas_resource_100)

```yaml
id: indicators_formulas_0183
kind: formula
scope: FFT Cycle (Dominant Cycle) / Formulas
definition:
  items:
  - step: '4.'
    subject: Cycle Strength
    value: Ratio of the dominant bin amplitude |X[k]| divided by the average amplitude mean(|X[1..W/2]|) over k = 1..W/2 (missing when the average is 0). Average of the entire k=1..W/2 rather than "the remainder".
```

[indicators_formulas_resource_101](formula_code_reference_policy.md#indicators_formulas_resource_101)

```yaml
id: indicators_formulas_0184
kind: formula
scope: FFT Cycle (Dominant Cycle) / Formulas
definition:
  items:
  - step: '5.'
    subject: Oscillator
    value: Oscillator = Re(X[k]) / (W/2) (real part of the complex spectrum of the dominant bin normalized by W/2). Unit is the detrended price unit. Because Hanning window amplitude correction is not performed, the window coefficient (sum W/2) remains, and a single sine wave of amplitude A yields at most A/2 (consequence of the formula).
```

### Parameters

```yaml
id: indicators_formulas_0185
kind: formula
scope: FFT Cycle (Dominant Cycle) / Parameters
definition:
  items:
  - subject: WindowSize
    value: FFT window size (default 64. Rounded to a power of 2)
```

### Output Series

```yaml
id: indicators_formulas_0186
kind: formula
scope: FFT Cycle (Dominant Cycle) / Output Series
definition:
  items:
  - subject: Main
    value: Period of the dominant cycle (number of bars)
  - subject: CycleStrength
    value: Clarity of the cycle
  - subject: Oscillator
    value: Oscillator based on cycle phase
```

---

## Fourier Transform (Goertzel)

```yaml
id: indicators_formulas_0187
kind: formula
scope: Fourier Transform (Goertzel)
definition:
  items:
  - value: Indicator that uses the Goertzel algorithm to extract the strength of a cycle component of a specific period.
```

### Formulas

```yaml
id: indicators_formulas_0188
kind: formula
scope: Fourier Transform (Goertzel) / Formulas
definition:
  items:
  - value: 'Uses the specified period P (P < 2 is rounded to 2; rounding is performed silently) as the cycle, removes the average of the most recent P bars (rectangular window, no window function), and computes the single-bin DFT of bin k=1 (frequency 1/P) via the Goertzel recurrence relation q0 = 2cos(2π/P)·q1 − q2 + x.'
  - value: 'Output is amplitude A = c·√((q1 − q2·cosω)² + (q2·sinω)²) / P, ω = 2π/P, c = 2 (when P = 2, the 1st bin is the Nyquist component and has no mirror image, so c = 1) (price scale. A pure sine wave of period P returns approximately its amplitude. For P = 2, an alternating series of ±a returns a). DC (k=0) is removed by average subtraction. Bars with fewer than P bars are missing. Because the window length equals the cycle, components that do not match the window produce leakage. Causal (bar t uses only t−P+1..t).'
```

### Parameters

```yaml
id: indicators_formulas_0189
kind: formula
scope: Fourier Transform (Goertzel) / Parameters
definition:
  items:
  - subject: Period
    value: Target cycle
  - subject: PriceSource
    value: PriceType (default Median, (High+Low)/2)
```

---

## FFT Trend Filter

```yaml
id: indicators_formulas_0190
kind: formula
scope: FFT Trend Filter
definition:
  items:
  - clauses:
    - fact: Causal (does not reference future data) low-pass filter that retains only low-frequency components from the FFT spectrum of a rolling window and performs an inverse transform.
    - fact: Functions as an overlay trend line.
```

### Formulas

```yaml
id: indicators_formulas_0191
kind: formula
scope: FFT Trend Filter / Formulas
definition:
  items:
  - step: '1.'
    value: Transforms the most recent `WindowSize` bars of price (without applying a window function or detrending) using a real FFT (`rfft`).
  - step: '2.'
    value: Retains only the lowest `NumHarmonics` bins (including the DC component) and sets all other bins to 0.
  - step: '3.'
    value: Performs an inverse transform (`irfft`) and outputs only the last 1 point of the reconstructed window as the value for that bar (ensuring causality).
```

### Parameters

```yaml
id: indicators_formulas_0192
kind: formula
scope: FFT Trend Filter / Parameters
definition:
  items:
  - subject: WindowSize
    value: Reconstruction window size (default 64)
  - subject: NumHarmonics
    value: Number of low-frequency bins to retain (default 4)
  - subject: PriceSource
    value: PriceType (default Median, (High+Low)/2)
```

---

## IFFT Instantaneous Phase

```yaml
id: indicators_formulas_0193
kind: formula
scope: IFFT Instantaneous Phase
definition:
  items:
  - clauses:
    - fact: Pure C#, causal (does not reference future data) indicator that applies an analytic signal (Hilbert transform) to a rolling window to extract instantaneous phase.
    - fact: Does not apply a window function or detrending.
```

### Formulas

```yaml
id: indicators_formulas_0194
kind: formula
scope: IFFT Instantaneous Phase / Formulas
definition:
  items:
  - step: '1.'
    value: Computes the complex spectrum of the window from the most recent `WindowSize` bars of Median price ((High+Low)/2).
  - step: '2.'
    value: Applies a Hilbert mask that retains the DC component (k=0), multiplies positive frequency components by 2, and sets negative frequency components to 0 (when the window is even, retains the Nyquist bin as real; when the window is odd, also multiplies the highest positive frequency bin by 2).
  - step: '3.'
    value: Computes the instantaneous phase from the last 1 point of the complex sequence $z[n]$ obtained by inverse transform.
```

[indicators_formulas_resource_102](formula_code_reference_policy.md#indicators_formulas_resource_102)

```yaml
id: indicators_formulas_0195
kind: formula
scope: IFFT Instantaneous Phase / Formulas
definition:
  items:
  - step: '4.'
    value: Converts to degrees (0-360) and outputs the result (ensuring causality).
  - step: '5.'
    value: 'Computes `SineWave = \sin(Phase)` and `LeadSine = \sin(Phase + LeadSineShiftDegrees)`.'
  - step: '6.'
    subject: PhaseDelta
    value: Computes the phase difference from the immediately preceding bar wrapped to $(-180°, 180°]$.
  - step: '7.'
    value: '`LocalPeriod = 360 / PhaseDelta` (null if `PhaseDelta` is less than or equal to 0 or missing).'
  - step: '8.'
    subject: PhaseStability
    clauses:
    - fact: Population standard deviation (degrees) of `PhaseDelta` over the most recent `WindowSize` bars.
    - fact: Null until warm-up completes.
```

### Parameters

```yaml
id: indicators_formulas_0196
kind: formula
scope: IFFT Instantaneous Phase / Parameters
definition:
  items:
  - subject: WindowSize
    value: FFT window size (default 64)
  - subject: LeadSineShiftDegrees
    value: Phase shift angle of LeadSine (degrees, default 45, range 0-180)
```

### Output Series

```yaml
id: indicators_formulas_0197
kind: formula
scope: IFFT Instantaneous Phase / Output Series
definition:
  items:
  - subject: Main
    value: Instantaneous phase (degrees, 0-360. Screener display name is "PhaseAngle". Not drawn on the chart because the 0-360 scale compresses the SineWave/LeadSine axis)
  - subject: SineWave
    value: $\sin(Phase)$ ($[-1, 1]$)
  - subject: LeadSine
    value: $\sin(Phase + LeadSineShiftDegrees)$ ($[-1, 1]$)
  - subject: PhaseDelta
    value: Phase change per bar (degrees)
  - subject: LocalPeriod
    value: Estimated local cycle (number of bars)
  - subject: PhaseStability
    value: Diagnostic statistic for cycle stability (degrees, raw standard deviation value. No thresholding is applied, and the user defines decision criteria in Screener)
```

---

## IFFT Instantaneous Amplitude

```yaml
id: indicators_formulas_0198
kind: formula
scope: IFFT Instantaneous Amplitude
definition:
  items:
  - value: Pure C#, causal indicator that extracts instantaneous amplitude from the same analytic signal as IFFT Instantaneous Phase and displays it as an overlay on the main chart.
```

### Formulas

```yaml
id: indicators_formulas_0199
kind: formula
scope: IFFT Instantaneous Amplitude / Formulas
definition:
  items:
  - step: '1.'
    value: Computes the analytic signal $z[n]$ using the same procedure as IFFT Instantaneous Phase.
  - step: '2.'
    value: Outputs the instantaneous amplitude of the last 1 point (ensuring causality).
```

[indicators_formulas_resource_103](formula_code_reference_policy.md#indicators_formulas_resource_103)

### Parameters

```yaml
id: indicators_formulas_0200
kind: formula
scope: IFFT Instantaneous Amplitude / Parameters
definition:
  items:
  - subject: WindowSize
    value: FFT window size (default 64)
```

### Output Series

```yaml
id: indicators_formulas_0201
kind: formula
scope: IFFT Instantaneous Amplitude / Output Series
definition:
  items:
  - subject: Main
    value: Instantaneous amplitude (price scale. Because $\operatorname{Re}(z[n])$ equals the input Median price, it always takes a value greater than or equal to the Median price)
```

---

## IFFT Band-Pass Filter

```yaml
id: indicators_formulas_0202
kind: formula
scope: IFFT Band-Pass Filter
definition:
  items:
  - clauses:
    - fact: Auto-tracking, pure C#, causal band-pass filter that retains only the band around the automatically detected dominant non-DC frequency bin from the FFT spectrum of a rolling window and performs an inverse transform.
    - fact: Displayed as a reconstructed waveform on the sub-chart.
    - fact: Unlike the identically named "FFT Cycle (Dominant Cycle)" (C# native, outputs a scalar cycle value), outputs a reconstructed price-scale waveform.
```

### Formulas

```yaml
id: indicators_formulas_0203
kind: formula
scope: IFFT Band-Pass Filter / Formulas
definition:
  items:
  - step: '1.'
    value: Computes the complex spectrum of the window from the most recent `WindowSize` bars of Median price.
  - step: '2.'
    value: Automatically detects the bin with the maximum amplitude $|X_k|$ among bins $k = 1 .. \lfloor WindowSize/2 \rfloor$ excluding the DC component (k=0) as the dominant bin.
  - step: '3.'
    value: Retains only $[peak - BandWidthBins,\ peak + BandWidthBins]$ around the dominant bin (including the conjugate mirror, excluding DC) and sets all other bins to 0.
  - step: '4.'
    value: Performs an inverse transform and outputs the last 1 point of the reconstructed window as the value for that bar (ensuring causality).
```

### Parameters

```yaml
id: indicators_formulas_0204
kind: formula
scope: IFFT Band-Pass Filter / Parameters
definition:
  items:
  - subject: WindowSize
    value: Reconstruction window size (default 64)
  - subject: BandWidthBins
    value: Number of bins to retain on each side of the dominant bin (default 2, 0 retains only a single bin)
```

### Output Series

```yaml
id: indicators_formulas_0205
kind: formula
scope: IFFT Band-Pass Filter / Output Series
definition:
  items:
  - subject: Main
    value: Band-pass reconstructed waveform (price scale)
```

---

## Frama (Fractal Adaptive Moving Average)

```yaml
id: indicators_formulas_0206
kind: formula
scope: Frama (Fractal Adaptive Moving Average)
definition:
  items:
  - value: Adaptive moving average that dynamically adjusts the smoothing coefficient using the fractal dimension.
```

### Formulas

```yaml
id: indicators_formulas_0207
kind: formula
scope: Frama (Fractal Adaptive Moving Average) / Formulas
definition:
  items:
  - step: '1.'
    value: Splits the period into 2 intervals and calculates the fractal dimension $D$ from the high and low of each interval and the full interval.
  - step: '2.'
    value: $$ D = \frac{\log(N1+N2) - \log(N3)}{\log(2)} $$
  - step: '3.'
    value: $\alpha = \exp(-4.6 \times (D - 1))$
  - step: '4.'
    value: $FRAMA_i = \alpha \times Price + (1 - \alpha) \times FRAMA_{i-1}$
```

### Parameters

```yaml
id: indicators_formulas_0208
kind: formula
scope: Frama (Fractal Adaptive Moving Average) / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period (even number recommended)
```

---

## Greeks (Options)

```yaml
id: indicators_formulas_0209
kind: formula
scope: Greeks (Options)
definition:
  items:
  - subject: Implementation status
    value: "Not implemented (Obsolete) - IndicatorType.Greeks is retained to preserve the enum ordinal and is marked [Obsolete], but the class is not registered in IndicatorFactory. The following definitions are not calculated."
  - value: Calculates hypothetical option risk indicators (Greeks) from the underlying asset price based on the Black-Scholes equation.
```

### Output

```yaml
id: indicators_formulas_0210
kind: formula
scope: Greeks (Options) / Output
definition:
  items:
  - subject: Delta
    value: Rate of change of the premium with respect to changes in the underlying asset price
  - subject: Gamma
    value: Rate of change of delta
  - subject: Theta
    value: Decrease in the premium over time
  - subject: Vega
    value: Sensitivity to changes in volatility
```

### Parameters

```yaml
id: indicators_formulas_0211
kind: formula
scope: Greeks (Options) / Parameters
definition:
  items:
  - subject: Period
    value: Days to expiration (treated as Period for convenience)
  - subject: InterestRate/RiskFree
    value: Retained internally as a fixed parameter
```

---

## Hilbert Transform

Main/InPhase/Quadrature compatibility reference: **v1 (IR01, 2026-12-19)**.
The exact current-behavior recurrence, numerical operation order, initial conditions,
guards and public API boundaries are in existing resources
[104](formula_code_reference_policy.md#indicators_formulas_resource_104),
[105](formula_code_reference_policy.md#indicators_formulas_resource_105), and
[106](formula_code_reference_policy.md#indicators_formulas_resource_106).
This documents the existing algorithm, not a replacement by another Hilbert variant.

```yaml
id: indicators_formulas_0212
kind: formula
scope: Hilbert Transform
definition:
  items:
  - clauses:
    - fact: Indicator that extracts the dominant cycle period (number of bars) from the instantaneous phase of price fluctuations using the Ehlers Canonical Homodyne Discriminator algorithm.
    - fact: Also functions as a Dynamic Period Driver supplying a dynamic period to SMA/EMA/RSI.
```

### Formulas

```yaml
id: indicators_formulas_0213
kind: formula
scope: Hilbert Transform / Formulas
definition:
  items:
  - step: '1.'
    subject: Select the configured PriceSource (Typical is the default, not a fixed input).
    value: Apply the four-bar smoother with the segment-start conditions in resource 104.
  - step: '2.'
    value: Compute adaptive amplitude correction from the previous first-stage period.
  - step: '3.'
    value: Compute the selected Detrender and the exact FIR taps and I1 delay in resource 104.
  - step: '4.'
    value: Compute the analytic signal with the specified front-end smoothing.
  - step: '5.'
    value: Compute Re/Im using the previous I/Q before assignment, then smooth Re/Im.
```

[indicators_formulas_resource_104](formula_code_reference_policy.md#indicators_formulas_resource_104)

```yaml
id: indicators_formulas_0214
kind: formula
scope: Hilbert Transform / Formulas
definition:
  items:
  - step: '6.'
    value: Apply the magnitude guard and positive atan2-angle test in resource 104, retaining the previous period when guarded.
  - step: '7.'
    value: Apply ratio, absolute DeltaLimit and MinPeriod/MaxPeriod clamps in the exact order in resource 105.
  - step: '8.'
    value: Apply the two EMA stages and update PrevPeriod from the first stage, as specified in resources 105-106.
```

[indicators_formulas_resource_105](formula_code_reference_policy.md#indicators_formulas_resource_105)
[indicators_formulas_resource_106](formula_code_reference_policy.md#indicators_formulas_resource_106)

```yaml
id: indicators_formulas_0215
kind: formula
scope: Hilbert Transform / Formulas
definition:
  items:
  - step: '9.'
    clauses:
    - fact: Instantaneous phase $\phi_t = \operatorname{atan2}(-Q2_t, I2_t) \in (-\pi, \pi]$ (latches to the previous bar value during the `atan2(0,0)` guard).
    - fact: Unwraps this along the shortest angular path to obtain the cumulative phase $\Phi^{\circ}_t$ (degrees).
```

[indicators_formulas_resource_107](formula_code_reference_policy.md#indicators_formulas_resource_107)
[indicators_formulas_resource_108](formula_code_reference_policy.md#indicators_formulas_resource_108)

```yaml
id: indicators_formulas_0216
kind: formula
scope: Hilbert Transform / Formulas
definition:
  items:
  - clauses:
    - fact: Initial warm-up state is $\text{offset} = 0$.
    - fact: '`HilbertSampleResult` outputs these $\phi_t$ (`PhaseRad`), $\Phi^{\circ}_t$ (`UnwrappedPhaseDeg`), and $\Delta\Phi_t$ (`PhaseDeltaDeg`).'
  - step: '10.'
    clauses:
    - fact: Phase stability $\sigma_\phi(t) = \sqrt{\dfrac{1}{W}\sum_{k} (\Delta\Phi_{t-k} - \overline{\Delta\Phi})^2}$ (for the most recent $W = \text{StabilityWindow}$
        bars, population standard deviation of $\Delta\Phi$, degrees).
    - fact: When $\sigma_\phi(t) > \text{StabilityThresholdDegrees}$ or $L_{\text{dom}}(t) \ge \text{MaxPeriod} - 1$, `TrendMode
        = true`.
```

### Detrender Mode

```yaml
id: indicators_formulas_0592
kind: formula
scope: Hilbert Transform / Detrender Mode
definition:
  items:
  - subject: DetrendMode
    clauses:
    - fact: 'Enum `HilbertDetrendMode` that selects the Detrender ($Detrender_t$) in step 3. Default is `FirDetrender` (step 3 above, results identical to conventional). All 3 modes are causal (use only past bars).'
  - subject: FirDetrender
    value: The default FIR detrender uses the amplitude correction; exact taps and initial zeros are in resource 104.
  - subject: Wma4
    clauses:
    - fact: Uses price minus the four-bar smoother, with initial zeros as defined in resource 104.
    - fact: Does not apply amplitude correction at the detrender stage.
  - subject: HighPass
    clauses:
    - fact: Uses the raw selected price and a fixed cutoff from the clamped seed, with no detrender amplitude correction.
    - fact: Resource 104 specifies coefficient calculation, decimal narrowing, initial zeros and the defensive fallback. Subsequent FIR/IQ stages are shared by all modes.
  - subject: Output scale
    clauses:
    - fact: 'Main is derived from phase correlation, but the absolute magnitude guard and decimal rounding prevent a universal promise of exact amplitude or offset invariance. Each transformed input must be evaluated against the same reference independently.'
    - fact: 'Public InPhase/Quadrature are price-native, not normalized, and their scale differs by DetrendMode. Do not compare their amplitudes across modes.'
  - subject: Warm-up
    value: Validity is determined by `WarmupBars` (default 50) regardless of DetrendMode. The initial transient of HighPass decays to approximately 1.2% of the initial value after 50 bars even at a cutoff period of 50.
```

### Parameters

```yaml
id: indicators_formulas_0217
kind: formula
scope: Hilbert Transform / Parameters
definition:
  items:
  - subject: DefaultPeriod
    value: Initial seed (default 14), clamped by the facade. A guarded estimate retains the previous first-stage Period rather than resetting to this seed.
  - subject: MinPeriod
    value: Lower output clamp (default 6, Ehlers recommended value)
  - subject: MaxPeriod
    value: Upper output clamp (default 50, Ehlers recommended value)
  - subject: SmoothBeta
    clauses:
    - fact: Smoothing coefficient of the first cycle EMA (default 0.1). The second and final EMA uses the fixed coefficient specified in resource 106.
    - fact: Smaller values produce a slower and smoother response.
  - subject: DeltaLimit
    clauses:
    - fact: Absolute upper limit of cycle change per 1 bar (default 3.0).
    - fact: Suppresses sudden jumps (noise spikes) in cycle estimates.
  - subject: DetrendMode
    value: 'Detrender method `HilbertDetrendMode` (`Wma4` / `FirDetrender` / `HighPass`, default `FirDetrender`). See "Detrender Mode" for definitions.'
  - subject: WarmupBars
    value: Warm-up period during which output is `null` (default 50)
  - subject: StabilityWindow
    value: Moving window length for phase stability $\sigma_\phi$ (default 10).
  - subject: StabilityThresholdDegrees
    value: '$\sigma_\phi$ threshold for `TrendMode` check (degrees, default 15.0).'
  - subject: MicroAmplitudeThreshold
    clauses:
    - fact: Amplitude lower limit for phase validity (price-native, `decimal`, default $10^{-10}$).
    - fact: Latches the phase to the previous bar when $r_t <$ this value.
```

### Output Series

For nonempty input, all three output series share the exact input length. Each null
is preserved and resets recurrence state and the 50-position null warmup. Local
index 50 of each non-null segment is the first possible output. DynamicPeriods
supplied to this facade is ignored. Main remains in bars on every timeframe.
The public empty-series result has empty MainValues and no named series; the
internal empty helper branch has a different Main-only shape. Public null input
fails. Parameter validation, facade seed/delta adjustments and failure propagation
are specified in resources 105-106; no exceptional-value fallback is newly promised.

```yaml
id: indicators_formulas_0218
kind: formula
scope: Hilbert Transform / Output Series
definition:
  items:
  - subject: Main
    value: Dominant cycle period (in bars)
  - subject: InPhase
    value: In-phase component (for visualization and debugging. Amplitude in price units, with scale varying by DetrendMode)
  - subject: Quadrature
    value: Quadrature component (for visualization and debugging. Amplitude in price units, with scale varying by DetrendMode)
```

### Role as a Dynamic Period Driver

```yaml
id: indicators_formulas_0219
kind: formula
scope: Hilbert Transform / Role as a Dynamic Period Driver
definition:
  items:
  - value: 'The `Main` series is already a period in bars and can serve as a native dynamic-period driver. The series and fallback rules for explicit runtime opt-in are defined in [API_SPECIFICATION.md](API_SPECIFICATION.md#dynamic-period-driver-infrastructure); `InPhase`, `Quadrature` and Close substitutes do not gain native period semantics.'
```

---

## Hurst Exponent

```yaml
id: indicators_formulas_0220
kind: formula
scope: Hurst Exponent
definition:
  items:
  - value: An indicator that measures the long-term memory (persistence) of a time series.
  - subject: Implementation status
    value: "Implemented (IndicatorType.HurstExponent, CoreHurstExponentIndicator, registered in IndicatorFactory, WebAiExpansion Plan 04 T4)."
  - subject: Owner of the estimation method
    value: "Only the formulas of 17. Hurst Exponent (indicators_formulas_0099 and the regression formula in its resource) hold the R/S analysis procedure (halving interval lengths, regression, no correction). Do not place it here."
  - subject: Output unit
    value: "Ratio (dimensionless), value range 0 to 1. Sub-panel, Y-axis fixed from 0 to 1."
  - subject: Difference from the previous specification
    value: "The previous specification uses a single-window log(R/S) / log(N). This implementation uses regression against interval length, and the lower limit of Period is 32 (decision D-20=A')."
```

### Interpretation

```yaml
id: indicators_formulas_0221
kind: formula
scope: Hurst Exponent / Interpretation
definition:
  items:
  - value: '$H = 0.5$ - Random walk (Brownian motion)'
  - value: '$0.5 < H < 1.0$ - Trend persistence (past increases and decreases continue into the future)'
  - value: '$0 < H < 0.5$ - Mean reversion (tends to zigzag)'
  - subject: Uncorrected results
    value: "Because no correction is applied, H is not necessarily exactly 0.5 even for independent returns. Verification uses 2000 independent normal returns with a fixed random seed (Period = 2000) yielding 0.35 < H < 0.75, and a series with 50 consecutive bars of the same sign yields H greater than that of the independent series."
  - subject: Baseline value for an independent random walk (owner decision D-4 A, 2026-11-16)
    value: "Due to small sample size, the average H of independent normal returns is greater than 0.5. In a simple experiment (outside the repository) computing windows of independent normal returns 3000 times each according to this specification, the average is approximately 0.567 at Period = 60, approximately 0.560 at Period = 100 (default), and approximately 0.551 at Period = 250, approaching 0.5 as Period increases. Therefore, when reading H > 0.5 as trend persistence at the default value, the baseline is not 0.5 but approximately 0.56, and the Screener condition is set to a value greater than 0.5. No correction (correction by the Anis-Lloyd expected value) is applied (Plan 04 D-20 A'). Adding a correction option involves a choice of methodology and is a separate decision (Future_Improvements 2026-11-16)."
```

### Parameters

```yaml
id: indicators_formulas_0222
kind: formula
scope: Hurst Exponent / Parameters
definition:
  items:
  - subject: Period
    value: "int, default 100, range [32, 2000], unit is bars (number of log returns inside the window). The lower limit of 32 guarantees at least 3 interval lengths of 32, 16, and 8, ensuring regression holds. For values less than 32, Validate() throws ArgumentOutOfRangeException."
  - subject: NeweyWestLag
    value: "int, default 0 (automatic Schwert bandwidth floor(4 * (n / 100)^(2/9))), range [0, 100]. Newey-West truncation lag q for Lo (1991) modified R/S."
  - subject: VarianceRatioLag
    value: "int, default 5, range [2, 50]. Aggregation horizon for Lo-MacKinlay variance ratio VR(q) and Z*(q)."
  - subject: ModifiedHurst_definition
    value: "HurstMath.ModifiedRescaledRangeExponent computes clamp(ln(Q_n(q)) / ln(n), 0, 1) from single-scale Lo Q_n(q) using Newey-West Bartlett long-run variance (Schwert bandwidth floor(4 * (n / 100)^(2/9))) over full window length n (a Hurst-scale normalized ratio in [0, 1], not the unnormalized Lo V_n test statistic)."
  - subject: Output series
    value: "Main (classical R/S Hurst exponent), ModifiedHurst (Lo modified R/S single-scale ratio), VarianceRatio (Lo-MacKinlay VR), VarianceRatioZScore (heteroskedasticity-robust Z*), DfaAlpha (DFA-1 scaling exponent [0, 2]). The parameter class is CoreHurstExponentParameter."
  - subject: Missing value rules
    value: "The first Period bars (bar index 0 to Period - 1) are null. Returns null if there is even 1 invalid return inside the window with a null price or a price less than or equal to 0. Also returns null when the number of remaining interval lengths is less than 2, the regression denominator is 0, or the result is not finite. The output length equals the number of candlesticks."
  - subject: Causality
    value: "The value at bar t is computed only from bars up to and including t."
  - subject: Default settings and registration
    value: "An item is added to DefaultCoreIndicatorSettings (category Other, sub-panel, Main = RsiColor, MinValue 0, MaxValue 1). Screener uses the Math group. Training Wizard normalization default is None (bounded and dimensionless). Excluded from the backtest eligibility list (single symbol and causal)."
  - subject: Warm-up
    value: "GetRequiredWarmupBars = Period."
```

---

## Correlation Proxy (Formerly Johansen)

```yaml
id: indicators_formulas_0223
kind: formula
scope: Correlation Proxy (Formerly Johansen)
definition:
  items:
  - subject: Implementation status
    value: "Not implemented (Obsolete) - IndicatorType.CorrelationProxy is retained to preserve enum ordinals and marked with [Obsolete], but the class is not registered in IndicatorFactory and is not listed in any Screener group. The following definition is not computed."
  - clauses:
    - fact: An indicator showing the strength of the relationship using the correlation between the returns of 2 time series (Close and Open).
    - fact: The name originally came from the Johansen cointegration test, but it is renamed because the implementation is a correlation-based proxy.
```

### Formulas

```yaml
id: indicators_formulas_0224
kind: formula
scope: Correlation Proxy (Formerly Johansen) / Formulas
definition:
  items:
  - value: Computes the rolling correlation between Close returns and Open returns and scales the absolute value.
```

[indicators_formulas_resource_109](formula_code_reference_policy.md#indicators_formulas_resource_109)

### Parameters

```yaml
id: indicators_formulas_0225
kind: formula
scope: Correlation Proxy (Formerly Johansen) / Parameters
definition:
  items:
  - subject: Period
    value: Correlation calculation period
```

---

## Kalman Filter

```yaml
id: indicators_formulas_0226
kind: formula
scope: Kalman Filter
definition:
  items:
  - value: A filtering method that removes noise from time-series data and estimates the true state (trend).
```

### Formulas

```yaml
id: indicators_formulas_0227
kind: formula
scope: Kalman Filter / Formulas
definition:
  items:
  - value: Smooths values by repeating prediction (Predict) and update (Update) based on a state-space model.
  - value: Response speed is determined by the ratio of observation noise $R$ to process noise $Q$.
```

### Parameters

```yaml
id: indicators_formulas_0228
kind: formula
scope: Kalman Filter / Parameters
definition:
  items:
  - subject: Period
    value: (for initialization and range)
  - subject: Q
    value: Process noise variance
  - subject: R
    value: Observation noise variance
```

---

## Linear Regression

```yaml
id: indicators_formulas_0229
kind: formula
scope: Linear Regression
definition:
  items:
  - clauses:
    - fact: An indicator that draws (the endpoint of) a linear regression line computed by least squares.
    - fact: Synonymous with LRMA (Linear Regression Moving Average).
```

### Formulas

```yaml
id: indicators_formulas_0230
kind: formula
scope: Linear Regression / Formulas
definition:
  items:
  - value: The value at the latest point on the price-fitting line $y = ax + b$ over the period.
```

### Parameters

```yaml
id: indicators_formulas_0231
kind: formula
scope: Linear Regression / Parameters
definition:
  items:
  - subject: Period
    value: Regression period
```

### Relationship with LSMA

```yaml
id: indicators_formulas_0551
kind: formula
scope: Linear Regression / Relationship with LSMA
definition:
  items:
  - subject: LSMA (Least Squares Moving Average)
    clauses:
    - fact: 'LSMA performs the exact same calculation as Linear Regression (LRMA). See indicators_formulas_0230 for the formulas, which are not repeated here.'
    - fact: 'The code is split into 2 files, StockAnalyzer.Core/Models/Indicators/MovingAverages/CoreLrmaIndicator.cs and CoreLsmaIndicator.cs, and registered separately as IndicatorType.LRMA and IndicatorType.LSMA.'
    - fact: 'The only differences between the 2 are the indicator type, the display name prefix (LRMA / LSMA), and the initial value of the Period property on the class (14 for LRMA, 25 for LSMA).'
    - fact: 'In the default settings at registration (DefaultCoreIndicatorSettings), LSMA uses IndicatorDefaultConstants.SmaPeriod (20) for Period of CoreSmaParameter.'
```

---

## Regression Slope

```yaml
id: indicators_formulas_0232
kind: formula
scope: Regression Slope
definition:
  items:
  - clauses:
    - fact: An indicator that displays the "slope" of a linear regression line.
    - fact: Represents trend momentum.
```

### Formulas

```yaml
id: indicators_formulas_0233
kind: formula
scope: Regression Slope / Formulas
definition:
  items:
  - clauses:
    - fact: The coefficient $a$ in the linear regression $y = ax + b$.
    - fact: May also be normalized.
```

### Parameters

```yaml
id: indicators_formulas_0234
kind: formula
scope: Regression Slope / Parameters
definition:
  items:
  - subject: Period
    value: Regression period
```

---

## Variance

```yaml
id: indicators_formulas_0235
kind: formula
scope: Variance
definition:
  items:
  - value: Computes the variance (Variance) of price fluctuations over a given period.
```

### Formulas
[indicators_formulas_resource_110](formula_code_reference_policy.md#indicators_formulas_resource_110)

```yaml
id: indicators_formulas_0236
kind: formula
scope: Variance / Formulas
definition:
  items:
  - value: Equal to the square of the sample standard deviation (`CoreVarianceIndicator.cs` hardcodes `IsSampleVariance = true` with divisor `Period - 1`; `CoreSmaParameter` exposes no population toggle).
```

### Parameters

```yaml
id: indicators_formulas_0237
kind: formula
scope: Variance / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
```

---

## Z-Score

```yaml
id: indicators_formulas_0238
kind: formula
scope: Z-Score
definition:
  items:
  - value: A statistical indicator showing how many standard deviations the current price is from the moving average.
```

### Formulas
[indicators_formulas_resource_111](formula_code_reference_policy.md#indicators_formulas_resource_111)

```yaml
id: indicators_formulas_0239
kind: formula
scope: Z-Score / Formulas
definition:
  items:
  - subject: $\sigma$
    value: 'Population standard deviation over Period values. A complete zero-deviation window returns 0; a window with insufficient history, missing input or unrepresentable deviation returns null.'
  - value: A concept similar to Bollinger Bands %B or standard score.
```

### Parameters

```yaml
id: indicators_formulas_0240
kind: formula
scope: Z-Score / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period for the average and standard deviation
```

---



---

## Atr (Average True Range)

```yaml
id: indicators_formulas_0241
kind: formula
scope: Atr (Average True Range)
definition:
  items:
  - value: An indicator that measures the magnitude of price fluctuations (volatility).
```

### Formulas

```yaml
id: indicators_formulas_0242
kind: formula
scope: Atr (Average True Range) / Formulas
definition:
  items:
  - step: '1.'
    subject: TR (True Range)
```

[indicators_formulas_resource_112](formula_code_reference_policy.md#indicators_formulas_resource_112)

```yaml
id: indicators_formulas_0243
kind: formula
scope: Atr (Average True Range) / Formulas
definition:
  items:
  - step: '2.'
    subject: ATR
```

[indicators_formulas_resource_113](formula_code_reference_policy.md#indicators_formulas_resource_113)

```yaml
id: indicators_formulas_0244
kind: formula
scope: Atr (Average True Range) / Formulas
definition:
  items:
  - subject: Initial value
    value: 'At zero-based index Period, seed ATR with the mean of TR[1..Period]. ATR uses previous-close true ranges beginning at index 1, so unlike DMI its seed excludes bar 0. Earlier indices are null; fewer than two bars produce an empty series.'
```

### Parameters

```yaml
id: indicators_formulas_0245
kind: formula
scope: Atr (Average True Range) / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
```

---

## True High

```yaml
id: indicators_formulas_0246
kind: formula
scope: True High
definition:
  items:
  - value: A price overlay indicator that plots the higher price of the current day high and the previous close.
```

### Formulas

```yaml
id: indicators_formulas_0247
kind: formula
scope: True High / Formulas
definition:
  items:
  - subject: $i = 0$ (first bar)
```

[indicators_formulas_resource_114](formula_code_reference_policy.md#indicators_formulas_resource_114)

```yaml
id: indicators_formulas_0248
kind: formula
scope: True High / Formulas
definition:
  items:
  - subject: $i \ge 1$
```

[indicators_formulas_resource_115](formula_code_reference_policy.md#indicators_formulas_resource_115)

### Parameters

```yaml
id: indicators_formulas_0249
kind: formula
scope: True High / Parameters
definition:
  items:
  - value: None (price overlay indicator)
```

---

## True Low

```yaml
id: indicators_formulas_0250
kind: formula
scope: True Low
definition:
  items:
  - value: A price overlay indicator that plots the lower of the current day low and the previous close.
```

### Formulas

```yaml
id: indicators_formulas_0251
kind: formula
scope: True Low / Formulas
definition:
  items:
  - subject: $i = 0$ (initial bar)
```

[indicators_formulas_resource_116](formula_code_reference_policy.md#indicators_formulas_resource_116)

```yaml
id: indicators_formulas_0252
kind: formula
scope: True Low / Formulas
definition:
  items:
  - subject: $i \ge 1$
```

[indicators_formulas_resource_117](formula_code_reference_policy.md#indicators_formulas_resource_117)

### Parameters

```yaml
id: indicators_formulas_0253
kind: formula
scope: True Low / Parameters
definition:
  items:
  - value: None (price overlay indicator)
```

---

## True Range

```yaml
id: indicators_formulas_0254
kind: formula
scope: True Range
definition:
  items:
  - value: A volatility indicator that measures the difference between True High and True Low (true range).
```

### Formulas
[indicators_formulas_resource_118](formula_code_reference_policy.md#indicators_formulas_resource_118)

```yaml
id: indicators_formulas_0255
kind: formula
scope: True Range / Formulas
definition:
  items:
  - subject: $i = 0$ (initial bar)
```

[indicators_formulas_resource_119](formula_code_reference_policy.md#indicators_formulas_resource_119)

```yaml
id: indicators_formulas_0256
kind: formula
scope: True Range / Formulas
definition:
  items:
  - subject: $i \ge 1$
```

[indicators_formulas_resource_120](formula_code_reference_policy.md#indicators_formulas_resource_120)

### Parameters

```yaml
id: indicators_formulas_0257
kind: formula
scope: True Range / Parameters
definition:
  items:
  - value: None (sub-window panel indicator)
```

---

## Bollinger Bands

```yaml
id: indicators_formulas_0258
kind: formula
scope: Bollinger Bands
definition:
  items:
  - value: A volatility band using standard deviation.
  - subject: Implementation notes
    value: Uses population standard deviation (denominator N). Uses PriceSource (default Close) for center line and band calculation.
```

---

## Chaikin Volatility

```yaml
id: indicators_formulas_0259
kind: formula
scope: Chaikin Volatility
definition:
  items:
  - value: An indicator that calculates the rate of change of the high-to-low width (Range).
```

### Formulas

```yaml
id: indicators_formulas_0260
kind: formula
scope: Chaikin Volatility / Formulas
definition:
  items:
  - step: '1.'
    subject: Range
    value: $High - Low$
  - step: '2.'
    subject: EMA
    value: Calculates the EMA of Range (period Period)
  - step: '3.'
    subject: Volatility
```

[indicators_formulas_resource_121](formula_code_reference_policy.md#indicators_formulas_resource_121)

### Parameters

```yaml
id: indicators_formulas_0261
kind: formula
scope: Chaikin Volatility / Parameters
definition:
  items:
  - subject: Period
    value: EMA period and comparison period
```

---

## Donchian Channel

```yaml
id: indicators_formulas_0262
kind: formula
scope: Donchian Channel
definition:
  items:
  - value: A trend indicator that displays the high and low over a fixed period as a band.
  - value: The Data Window dates and ages each boundary independently by its latest matching source bar. Position is unchanged; no close-deviation rows are added.
```

### Formulas

```yaml
id: indicators_formulas_0263
kind: formula
scope: Donchian Channel / Formulas
definition:
  items:
  - subject: Upper
    value: High over the past N periods
  - subject: Lower
    value: Low over the past N periods
  - subject: Middle
    value: (Upper + Lower) / 2
  - clauses:
    - fact: Upper/Lower always uses the actual High/Low.
    - fact: Excluded from Price Source changes.
```

### Parameters

```yaml
id: indicators_formulas_0264
kind: formula
scope: Donchian Channel / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
```

---

## Egarch (Exponential GARCH)

```yaml
id: indicators_formulas_0265
kind: formula
scope: Egarch (Exponential GARCH)
definition:
  items:
  - value: A GARCH model that accounts for volatility asymmetry (such as expanded variation during declines).
```

### Formulas

```yaml
id: indicators_formulas_0266
kind: formula
scope: Egarch (Exponential GARCH) / Formulas
definition:
  items:
  - value: 'Model name - EGARCH(P, O, Q) (Nelson 1991). This implementation fixes the order of the asymmetric term to O = P (the only configurable items are P and Q). Corresponds to arch_model(vol="EGARCH", p=P, o=P, q=Q, dist="Normal", rescale=False) in arch.'
  - value: 'Rate of return - log return (percentage) r_t = 100·ln(P_t / P_{t-1}). If the price is not a positive finite value, it is missing (cannot be estimated). The mean equation has a constant term only - r_t = μ + ε_t (μ is estimated simultaneously with the other parameters. No AR term). Assumes ε_t = σ_t·z_t, z_t ~ N(0,1).'
  - value: 'Variance equation - ln σ²_t = ω + Σ_{i=1..P} α_i(|z_{t-i}| − √(2/π)) + Σ_{i=1..P} γ_i·z_{t-i} + Σ_{j=1..Q} β_j·ln σ²_{t-j}. The sign of γ is +γ·z_{t-i} (same as arch 8.0.0. If γ<0, volatility expands after a decline).'
  - value: 'Parameter order - θ = [μ, ω, α_1..α_P, γ_1..γ_P, β_1..β_Q] (count 2 + 2P + Q).'
  - value: 'Objective function (maximization) - quasi-log-likelihood L = Σ_t −½[ln(2π) + ln σ²_t + ε_t²/σ²_t] (including the constant term). For numerical protection, σ²_t is clamped to [average ε²/10⁸, 10⁷·(1+maximum ε²)], and ln σ² is capped at ln(DBL_MAX)−0.1 (same as arch). If the recursion becomes non-finite, the likelihood is −∞ (rejected).'
  - value: 'Initialization (conforming to arch 8.0.0) - pre-sample innovation terms contribute 0. Pre-sample ln σ² is ln(backcast). backcast is the exponentially weighted average of the first min(75, window length) values of ε² (ε = r − sample average) in each estimation window (weight 0.94^k, where k=0 is the oldest observation in the window, normalized by the sum of weights). Computed from the first element of each re-estimation window rather than the start of the entire dataset.'
  - value: 'Constraints - β_j ≥ 0, Σβ_j ≤ 1 (same as bounds/constraints in arch. Σβ = 1 is permitted), and ω is in the range ln(average ε²) ± ln 10⁴. Points violating constraints are rejected by returning +∞ from the objective function (not a penalty function, and no variable transformation is performed).'
  - value: 'Optimization - (1) Evaluates the likelihood on the arch starting-value grid (48 points of α ∈ {0.01, 0.05, 0.1, 0.2} × γ ∈ {−0.1, 0, 0.1} × β ∈ {0.5, 0.7, 0.9, 0.98}. α and γ are divided equally by P, β is divided equally by Q, ω = (1−β)·ln(average ε²), μ = sample average), and uses the best feasible point as the starting point (does not optimize each of the 48 points). (2) Minimizes from that point using the Nelder–Mead method (standard coefficients, initial simplex is 5% per coordinate, or 0.00025 if 0). (3) The convergence check requires the simplex objective difference ≤ 1e-10 and each coordinate difference from the best point ≤ 1e-8, with an iteration cap of MaxIterations per 1 run. Restarts from the previous optimum up to a maximum of 2 times as long as the improvement is greater than 1e-10. Uses no random numbers, and the same input always returns the same result (ties adopt the earlier point in grid scan order).'
  - value: 'Behavior on estimation failure - If there is no feasible starting point, the variance is 0 (constant price), or non-finite values are present, all bars in that block are set to missing (null). Previous coefficients are not carried over (to avoid history dependence). If the iteration cap is reached but a finite optimum is obtained, that best point is adopted (only the convergence flag is false). Counts can be referenced via CoreEgarchIndicator.LastRefitCount / LastFailedRefitCount / LastNonConvergedRefitCount / LastUnstableRefitCount.'
  - value: 'Handling of diverged intervals (variance guard) - If the first bar g where σ²_t computed forward with fixed coefficients is clamped due to being less than or equal to the numerical protection lower bound (average ε²/10⁸) or greater than the upper bound (10⁷·(1+maximum ε²)) falls within the interval, that bar and subsequent bars (through the end of the interval) are set to missing (null). Bars before g retain their values. Because g is determined solely by returns before g, causality is preserved (values up to and including g do not change on subsequent bars).'
  - value: 'Valid range (Max Sigma Ratio / Min Sigma Ratio, indicator parameters) - If σ_t of a bar falls outside [MinSigmaRatio, MaxSigmaRatio] times the root-mean-square return of the estimation window (√(average ε²)), only that bar is set to missing (null) (unlike a guard hit, the rest of the interval is not set to missing. Because σ_t is determined solely by σ_t itself and past returns, it is causal). The default values are MaxSigmaRatio = 50, MinSigmaRatio = 0.01. Setting MaxSigmaRatio to the maximum (100000) and MinSigmaRatio to 0 makes each limit invalid (the guard hit check is always valid). The configurable range is MaxSigmaRatio 2~100000, MinSigmaRatio 0~0.5.'
  - value: 'Cause and rationale of divergence - Maximum likelihood estimation per estimation window has no sign constraints on α or γ (same as arch), and for solutions near α < 0 < γ, consecutive negative shocks cause ln σ² to plunge and crush σ to the lower bound (displayed as 0.000), after which z on the next shock reaches several thousand and the variance sticks to the upper clamp (e.g., 56553.466 on 2025-09-03 and 49466.274 on 2023-03-03 for 2681-T daily bar are upper guard values). Because coefficients are fixed within the interval, this state continues until the next re-estimation. Because σ in an interval that hits the guard cannot be used as an estimate, no numerical value is displayed.'
  - value: 'Investigation results (all-symbol study via Python port, 34,762 daily bar intervals and 6,121 weekly bar intervals, Period 250 / RefitInterval 20, close rounded to 7 significant digits) - Guard hits occur in 4.78% (1,956 intervals, daily bar 4.96% and weekly bar 3.79%). All hit intervals have α < 0, and 91% fail to converge at the iteration cap. Among hit intervals, 0 cases have σ/window standard deviation within a valid range (maximum < 5 and minimum > 0.05), confirming no false detections. For non-hit intervals, σ/window standard deviation has a median of the maximum of 1.17 and a 99.9th percentile of 13.9. However, a small number of anomalies remain that guard hits alone cannot capture, with 10 intervals having a maximum ratio greater than 100 (maximum 14,563) and 168 intervals having a minimum ratio less than 0.005. Rationale for valid range defaults - The upper bound of 50 is well above the 99.9th percentile (13.9) of non-hit intervals and captures 13 intervals. The lower bound of 0.01 is based on the investigation result that all 227 intervals below it (0.58% of all intervals) have α < 0 (collapse type) (even among the 578 intervals less than 0.05, α < 0 is 100%). With the default (50 / 0.01), in addition to guard hits, 238 intervals (0.58% of all intervals) have some bars blank, and only the corresponding bars inside the interval become blank.'
  - value: 'Re-estimation schedule (bar indices are 0-based price bars, and rate of return r_s is constructed from price bars s and s−1) - The first estimation bar is F = Period + 1. Thereafter, re-estimation runs at F + k·RefitInterval (k = 0, 1, 2, …). The window for estimation bar f consists of rates of return r_{f−Period} … r_{f−1} (Period items, excluding the rate of return of bar f itself). These coefficients are fixed and used up to the bar immediately preceding the next estimation bar (block f … f + RefitInterval − 1). For bar s in the block, σ_s is computed by filtering (with fixed coefficients) from the first element of the window through r_{s−1}. Bars before F are missing. If the data length is less than or equal to F, all bars are missing (at length F+1, the first 1 bar is output).'
  - value: 'Causality - The value of bar s depends only on returns up to and including r_{s−1} and coefficients from estimation bars ≤ s, and does not depend on the price of bar s itself or prices after s. Having a period where coefficients are fixed does not constitute using future information (leakage), because those coefficients are estimated solely from information up to and including bar s. To increase estimation frequency, set RefitInterval=1 (re-estimates on every bar. Computation time increases).'
  - value: 'Output unit - % per 1 bar (equivalent to 1 bar of the chart timeframe). Not annualized (HistoricalVolatility annualizes, so the unit differs).'
  - value: 'Parity verification against arch (Tests/StockAnalyzer.Core.Tests/MathUtils/EgarchMathTests.cs, arch 8.0.0, 1500-bar synthetic series, comparing σ at 10 points) - Likelihood is equal to or greater than arch within 1e-3 (inclusive) across all scenarios. Relative error (average/maximum) — high persistence (1,1) - 0.0004% / 0.0008%, low persistence (1,1) - 0.0012% / 0.0030%, with jumps (1,1) - 0.0001% / 0.0003%, (2,1) - 0.0009% / 0.0019%, (1,2) - 0.0005% / 0.0015%. The test tolerance is a maximum relative error of 0.1%. On a short 250-bar window, the likelihood becomes flat and the path does not match arch (likelihood is equal to or greater than arch).'
  - value: 'Computation cost (measured, 5000 bars, default Period=250, Parallel.For on 12 cores) - Approximately 1.5 seconds for (P,Q)=(1,1), RefitInterval=20 (238 re-estimations), approximately 3.4 seconds for (2,2) and (3,3), and approximately 26 seconds for (1,1) with RefitInterval=1 (4749 re-estimations). Indicator calculation runs in the background (Task.Run) and does not block the UI thread. At higher orders (P,Q ≥ 2) or on short windows, many re-estimations hit the iteration cap (almost all for (3,3) on synthetic random series), and estimation can become unstable.'
```

[indicators_formulas_resource_122](formula_code_reference_policy.md#indicators_formulas_resource_122)

### Parameters

```yaml
id: indicators_formulas_0267
kind: formula
scope: Egarch (Exponential GARCH) / Parameters
definition:
  items:
  - subject: Period
    value: Estimation window (number of bars, default 250, range 50-2000)
  - subject: RefitInterval
    value: Re-estimation interval (number of bars, default 20, range 1-250)
  - subject: P / Q
    value: Number of shock lags (applied to both magnitude term α and asymmetric term γ, O = P) / number of log-variance lags (default 1, range 1-3). Higher orders require a longer Period
  - subject: MaxIterations
    value: Optimization iteration cap (per 1 Nelder–Mead run, default 1000, range 50-20000)
```

---

## Envelope

```yaml
id: indicators_formulas_0268
kind: formula
scope: Envelope
definition:
  items:
  - value: Draws bands at a fixed deviation width (%) away from the moving average line.
```

### Formulas

```yaml
id: indicators_formulas_0269
kind: formula
scope: Envelope / Formulas
definition:
  items:
  - subject: Upper
    value: $MA \times (1 + Deviation)$
  - subject: Lower
    value: $MA \times (1 - Deviation)$
  - subject: Middle
    value: $MA$ (SMA or EMA)
```

### Parameters

```yaml
id: indicators_formulas_0270
kind: formula
scope: Envelope / Parameters
definition:
  items:
  - subject: Period
    value: MA period
  - subject: Deviation
    value: Deviation rate (0.05 = 5%)
  - subject: MaType
    value: MA type
```

---

## Expected Move

```yaml
id: indicators_formulas_0271
kind: formula
scope: Expected Move
definition:
  items:
  - value: An expected move band indicator based on ATR (Note - not an IV/HV-type expected move from option theory).
```

### Formulas
[indicators_formulas_resource_123](formula_code_reference_policy.md#indicators_formulas_resource_123)

```yaml
id: indicators_formulas_0272
kind: formula
scope: Expected Move / Formulas
definition:
  items:
  - subject: Expected Move
    value: '$\text{ExpectedMove}_t = \text{ATR}(\text{Period})_t \times \text{Multiplier}$ (unit - price range)'
```

### Parameters

```yaml
id: indicators_formulas_0273
kind: formula
scope: Expected Move / Parameters
definition:
  items:
  - subject: Period
    value: ATR calculation period (number of bars, range 1~1000, default 14)
  - subject: Multiplier
    value: Multiplier applied to ATR (range 0.1~10.0, default 1.0)
```

---

## Garch11

```yaml
id: indicators_formulas_0274
kind: formula
scope: Garch11
definition:
  items:
  - value: Volatility estimation using a standard GARCH(1,1) model.
  - subject: Implementation status
    value: "Implemented (registered in IndicatorType.Garch11, CoreGarch11Indicator, Garch11Math, and IndicatorFactory, WebAiExpansion plan 04 T3)."
  - subject: Output unit
    value: "Main = conditional standard deviation for the next bar. Default is percentage per 1 bar (meaning does not change even when changing the timeframe. Same unit as EGARCH). Annualized percentage when Annualize is true. Sub-panel."
  - subject: Output timing
    value: "The value at bar j is the forecast sqrt(σ²_(j+1)) for bar j+1 computed from returns up to bar j. The information timing is 1 bar earlier than EGARCH (where the value at bar s is σ of bar s itself computed from returns up to bar s-1)."
```

### Formulas
[indicators_formulas_resource_124](formula_code_reference_policy.md#indicators_formulas_resource_124)

```yaml
id: indicators_formulas_0275
kind: formula
scope: Garch11 / Formulas
definition:
  items:
  - subject: Returns
    value: "r_k = 100 × ln(P_k / P_(k-1)) (percentage, k is greater than or equal to 1). Returns where the price is null or less than or equal to 0 are invalid (EgarchMath.PercentLogReturn). P is the PriceSource price (default Close)."
  - subject: Model
    value: "ε_t = r_t - μ, σ²_(t+1) = ω + α × ε_t² + β × σ²_t."
  - subject: Estimation (bar b, window = Period items from r_(b-Period+1) to r_b)
    value: "No estimation if even 1 invalid value exists in the window. μ = window average, s² = window variance (divisor Period), and no estimation if s² is less than or equal to 0. With variance targeting ω = s² × (1 - α - β), there are 2 variables to optimize, (α, β)."
  - subject: Objective function
    value: "Negative log-likelihood Σ 0.5 × (ln(2π) + ln σ²_t + ε_t² / σ²_t). Initial value of recursion σ²_(first element of window) = s². Points outside the constraints α ≥ 0, β ≥ 0, α + β ≤ 0.999, as well as points where σ²_t becomes less than or equal to 0 or non-finite midway, return double.MaxValue."
  - subject: Optimization
    value: "NelderMeadOptimizer.Minimize, initial point (α, β) = (0.10, 0.85), iteration cap MaxIterations. Uses (0.10, 0.85) when the result does not satisfy the constraints, is not finite, or does not converge. 0.999 and the initial point are named constants in Garch11Math."
  - subject: Estimation bars
    value: "First is b0 = Period (the first bar where Period values of r are available). Thereafter, bars where (b - b0) % RefitInterval = 0. Runs the recursion over the entire window with the estimated coefficients and retains σ²_(b+1) as the state."
  - subject: Bars j between estimations
    value: "If r_j is invalid, outputs null and skips estimation until the next estimation bar. If valid, σ²_(j+1) = ω + α × (r_j - μ)² + β × σ²_j (coefficients and μ remain from the most recent estimation). Also sets to no estimation if the state becomes less than or equal to 0 or non-finite."
  - subject: Output
    value: "null during no-estimation periods and before b0. Otherwise, Main_j = sqrt(σ²_(j+1)) × (Annualize ? sqrt(PeriodsPerYear) : 1). Does not multiply by ×100 because r is a percentage."
  - subject: Causality
    value: "The value at bar t is computed solely from bars up to and including t."
```

### Parameters

```yaml
id: indicators_formulas_0276
kind: formula
scope: Garch11 / Parameters
definition:
  items:
  - subject: Period
    value: "int, default 250, range [50, 2000], unit is bar (number of returns in the estimation window)."
  - subject: RefitInterval
    value: "int, default 20, range [1, 250], unit is bar (re-estimation interval)."
  - subject: MaxIterations
    value: "int, default 1000, range [50, 20000] (optimization iteration cap per 1 estimation)."
  - subject: Annualize
    value: "bool, default false. Multiplies the output by sqrt(PeriodsPerYear) when true."
  - subject: PeriodsPerYear
    value: "int, default 252, range [1, 366]. Used only when Annualize is true (the user selects daily bar 252, weekly bar 52, or monthly bar 12)."
  - subject: Estimated coefficients
    value: "α, β, and ω are per-window estimation results rather than configurable items (Alpha, Beta, and Omega from the legacy specification are not configurable items)."
  - subject: Range definition source
    value: "For default and range of Period, RefitInterval, and MaxIterations, Garch11* references the same constants as EGARCH (IndicatorDefaultConstants.Egarch*)."
  - subject: Output series and default settings
    value: "Main only. The parameter class is CoreGarch11Parameter. Adds an item to DefaultCoreIndicatorSettings (category Volatility, sub-panel, Main = RsiColor). Screener is in the Math group (same as EGARCH). Training Wizard normalization default is WindowZScore (decision Q1=B). Excluded from the backtest eligibility list (single symbol, causal)."
```

---

## Garman Klass Volatility

```yaml
id: indicators_formulas_0277
kind: formula
scope: Garman Klass Volatility
definition:
  items:
  - value: A volatility estimator that accounts for intraday variation using the 4 OHLC values (open, high, low, and close).
  - subject: Output unit
    value: Default (Period = 1, Annualize = false) is the per-1-bar estimate σ = √variance (ratio. Not a percentage. Yang Zhang output is a ×100 percentage, so the unit differs). No smoothing or moving average is performed. Even when Period and Annualize are specified, the unit remains a ratio and is not multiplied by ×100.
  - subject: Missing conditions
    value: By default, any bar where Open, High, Low, or Close is less than or equal to 0, or where the variance is non-finite or negative, has only that bar missing (the entire series is not lost).
  - subject: When Period is greater than or equal to 2, or Annualize is set
    value: Square root of the average of the most recent Period bars of per-bar variance v = 0.5 × ln(H/L)^2 - (2 ln2 - 1) × ln(C/O)^2, given by σ = √max(0, Σv / Period). Not the simple average of standard deviations (not adopted due to downward bias. Decision D-03=A'). If even 1 bar inside the window has a price less than or equal to 0 or a non-finite v, the value for that window is null. Negative v is used as a valid input inside the window. The first Period-1 bars are null. Multiplies σ by √PeriodsPerYear only when Annualize is true.
```

### Formulas
[indicators_formulas_resource_125](formula_code_reference_policy.md#indicators_formulas_resource_125)

### Parameters

```yaml
id: indicators_formulas_0278
kind: formula
scope: Garman Klass Volatility / Parameters
definition:
  items:
  - subject: Period
    value: Default 1 (range [1, 1000]). When 1 (if Annualize is false), outputs the per-1-bar value as conventional. When greater than or equal to 2, outputs the square root of the Period-bar average of each bar variance. Because the legacy description "smoothing period" disagreed with the conventional implementation, it was corrected to "unused" on 2026-10-30 (owner decision D-1=A). Added as an optional parameter on 2026-11-13 (decision D-03=A'). The parameter class is CoreGarmanKlassVolatilityParameter
  - subject: Annualize
    value: Default false (decision U-02=A'). When false, the output is a ratio per 1 bar, and its meaning does not change even if the chart timeframe changes. Multiplies by √PeriodsPerYear only when true
  - subject: PeriodsPerYear
    value: Default 252 (range [1, 366]). Used only when Annualize is true. For annualization, the user changes it to 252 for daily bars, 52 for weekly bars, and 12 for monthly bars
```

---

## Highest

```yaml
id: indicators_formulas_0279
kind: formula
scope: Highest
definition:
  items:
  - value: Rolling maximum of the specified Price Source series (default High) over the period.
  - value: The Data Window reports the last matching bar of the active inclusive window, elapsed source bars (current bar zero), and signed percent change from the maximum to the evaluation bar close. Only proven price levels are comparable. Missing windows have no evidence; a zero denominator, incompatible unit or unrepresentable arithmetic suppresses only the percentage.
```

### Formulas
[indicators_formulas_resource_126](formula_code_reference_policy.md#indicators_formulas_resource_126)

### Parameters

```yaml
id: indicators_formulas_0280
kind: formula
scope: Highest / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
  - subject: PriceSource
    value: Target price series (default High, configurable)
```

---

## Lowest

```yaml
id: indicators_formulas_0281
kind: formula
scope: Lowest
definition:
  items:
  - value: Rolling minimum of the specified Price Source series (default Low) over the period.
  - value: The Data Window follows the same latest-hit, elapsed-source-bar and signed close-deviation rules as Highest, using the rolling minimum as its denominator.
```

### Formulas
[indicators_formulas_resource_127](formula_code_reference_policy.md#indicators_formulas_resource_127)

### Parameters

```yaml
id: indicators_formulas_0282
kind: formula
scope: Lowest / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
  - subject: PriceSource
    value: Target price series (default Low, configurable)
```

---

## Historical Volatility (HV)

```yaml
id: indicators_formulas_0283
kind: formula
scope: Historical Volatility (HV)
definition:
  items:
  - value: Annualized volatility of the underlying asset (standard deviation of log rates of return).
  - subject: Unit on Weekly and Monthly Bars
    value: 'The annualization coefficient is always fixed at the square root of 252 regardless of timeframe, so applying it to weekly or monthly bar series does not yield an annualized 1-year value (the formula is not changed). HV registered in Scatter Analysis on weekly or monthly bars is "a value with the same definition as HV on the same chart timeframe" and must not be read as annualized volatility (API_SPECIFICATION Chapter 29, owner decision O20 = A).'
  - subject: Relationship with Period Volatility of the DatePriceRange Drawing Tool
    value: 'Volatility of DatePriceRange (DatePriceRangeValues, RangeRiskMath) is the sample standard deviation (n - 1) of log rates of return ln(C_t / C_(t-1)) of adjacent closes within the period multiplied by 100, using the same core formula as HV. However, because it is in % per 1 bar and is not annualized (not multiplied by the square root of 252), its unit differs from HV and cannot be compared directly. It does not use the immediately preceding bar of the period, is valid for at least 3 bars (2 rates of return), and is undefined (displayed as -) if any close is less than or equal to 0. Computation of the HistoricalVolatility indicator is unchanged.'
```

### Formulas

```yaml
id: indicators_formulas_0284
kind: formula
scope: Historical Volatility (HV) / Formulas
definition:
  items:
  - step: '1.'
    subject: LogReturn
    value: $\ln(Close_i / Close_{i-1})$
  - step: '2.'
    subject: StdDev
    value: Standard deviation of LogReturn
  - step: '3.'
    subject: HV
    value: $StdDev \times \sqrt{252} \times 100$
  - subject: Boundary Conditions and Exclusion Rules (`H-04`)
    value: 'Bars where `Period < 2`, `series.Count < Period + 1`, or where the window contains `null`, non-positive price (`P_t <= 0` or `P_{t-1} <= 0`), or non-finite log rate of return output `null` (`CoreHistoricalVolatilityIndicator`).'
```

### Parameters

```yaml
id: indicators_formulas_0285
kind: formula
scope: Historical Volatility (HV) / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
  - subject: Annualized
    value: Whether to annualize
```

---

## Ichimoku

```yaml
id: indicators_formulas_0286
kind: formula
scope: Ichimoku (Ichimoku Kinko Hyo)
definition:
  items:
  - value: A comprehensive trend analysis method originating in Japan.
```

### Formulas

```yaml
id: indicators_formulas_0287
kind: formula
scope: Ichimoku (Ichimoku Kinko Hyo) / Formulas
definition:
  items:
  - subject: Tenkan-sen (public alias `TenkanSen`)
    value: (high + low of the past 9 bars) / 2
  - subject: Kijun-sen (public alias `KijunSen`)
    value: (high + low of the past 26 bars) / 2
  - subject: Senkou Span 1 (public alias `SenkouSpanA`)
    value: (Tenkan-sen + Kijun-sen) / 2 displayed Displacement bars ahead (default 26)
  - subject: Senkou Span 2 (public alias `SenkouSpanB`)
    value: (high + low of the past 52 bars) / 2 displayed Displacement bars ahead (default 26)
  - subject: Chikou Span (public alias `ChikouSpan`, non-causal)
    value: Current close displayed Displacement bars behind (default 26). The value at position i is Close[i + Displacement], and positions with no corresponding bar are missing
  - subject: Causality
    value: Chikou Span is a non-causal series that references future closes (cannot be used in backtest). Tenkan-sen, Kijun-sen, and Senkou Span 1/2 are causal
```

### Parameters

```yaml
id: indicators_formulas_0288
kind: formula
scope: Ichimoku (Ichimoku Kinko Hyo) / Parameters
definition:
  items:
  - subject: TenkanSample
    value: Tenkan-sen period (9). UI display name is Tenkan-sen
  - subject: KijunSample
    value: Kijun-sen period (26). UI display name is Kijun-sen
  - subject: SenkouBSample
    value: Senkou Span 2 period (52). UI display name is Senkou Span B
  - subject: Offset
    value: Shared display shift amount for Chikou Span and Senkou Span 1/2 (unit is bars, default 26, valid range 0~100). UI display name is Displacement. Negative values are disallowed because Senkou Span would be drawn on the past side and reference the future. The parameter (Offset) is clamped to 0 upon assignment of a negative value via any path (loading saved settings, UI, or code) and is not retained. Only when a negative value is passed directly to the indicator core (Displacement) does computation return a failure result. Independent of the Kijun-sen period
  - subject: Basis for Naming
    value: subject is the member name of CoreIchimokuParameter, which is the authoritative name for settings and persistence. TenkanPeriod / KijunPeriod / SenkouPeriod / Displacement inside CoreIchimokuIndicator are internal implementation names with identical values
```

---

## Keltner Channel

```yaml
id: indicators_formulas_0289
kind: formula
scope: Keltner Channel
definition:
  items:
  - value: A volatility band using ATR.
```

### Formulas

```yaml
id: indicators_formulas_0290
kind: formula
scope: Keltner Channel / Formulas
definition:
  items:
  - subject: Middle
    value: EMA(PriceSource, EmaPeriod)
  - subject: Upper
    value: Middle + Multiplier × ATR(AtrPeriod)
  - subject: Lower
    value: Middle - Multiplier × ATR(AtrPeriod)
  - clauses:
    - fact: Middle is initialized with the SMA at index EmaPeriod-1, while Upper/Lower and the overall indicator display remain null until both ATR and Middle are available.
    - fact: Width computation (ATR) of Upper/Lower always uses actual High/Low/Close.
    - fact: Only Middle is subject to Price Source changes.
```

### Parameters

```yaml
id: indicators_formulas_0291
kind: formula
scope: Keltner Channel / Parameters
definition:
  items:
  - subject: EmaPeriod
    value: Calculation period of center line EMA (default 20, range [1, 1000], bars)
  - subject: AtrPeriod
    value: Calculation period of band width ATR (default 10, range [1, 1000], bars)
  - subject: Multiplier
    value: ATR multiplier (default 2.0, range [0.1, 10.0]. Range constants are IndicatorDefaultConstants.KeltnerMinMultiplier and KeltnerMaxMultiplier)
  - subject: Validation (2026-11-15, plan 12 T7, decision D-5=A)
    value: CoreKeltnerParameter.Validate() checks the 3 ranges above (inclusive of both endpoints) and throws ArgumentOutOfRangeException (property name) if out of range. The ranges use the same constants as the CoreParameterRange attribute. CoreKeltnerChannelIndicator.Configure does not call Validate(), and Name is unchanged.
  - subject: GetRequiredWarmupBars (2026-11-15, plan 12 T7, decision D-2=A)
    value: max(EmaPeriod - 1, AtrPeriod) (default 19). Because the center line (SMA seed) produces values starting at index EmaPeriod - 1 and ATR starts at index AtrPeriod, this is the first index where the channel becomes non-null. It is not the length until convergence (refer to SA_RENDERING_PERFORMANCE.md for the meaning of extended lookback declarations).
  - subject: PriceSource
    value: Price series used for Middle computation (default Close, configurable)
  - subject: Default Parameter Object
    value: The default parameter object received by the settings dialog, registration dialog, and Screener is CoreKeltnerParameter (EmaPeriod, AtrPeriod, Multiplier). Because CoreKeltnerChannelParameter found by naming convention lookup does not exist, the indicator class overrides GetDefaultSettings() to return CoreKeltnerParameter, matching the type and initial values of the registered item in DefaultCoreIndicatorSettings (disabled, overlay, category Volatility). Existing saved settings that have a parameter object are not modified
  - subject: Output Series
    value: Main (center line), UpperBand, LowerBand. Unit is price (price-native)
```

---

## Mass Index

```yaml
id: indicators_formulas_0292
kind: formula
scope: Mass Index
definition:
  items:
  - value: An indicator that predicts trend reversals from the expansion and contraction of the high-low range (Range).
```

### Formulas

```yaml
id: indicators_formulas_0293
kind: formula
scope: Mass Index / Formulas
definition:
  items:
  - step: '1.'
    subject: EMA1
    value: EMA(Range, 9)
  - step: '2.'
    subject: EMA2
    value: EMA(EMA1, 9)
  - step: '3.'
    subject: Ratio
    value: EMA1 / EMA2
  - step: '4.'
    subject: Mass Index
    value: Sum(Ratio, 25)
```

### Parameters

```yaml
id: indicators_formulas_0294
kind: formula
scope: Mass Index / Parameters
definition:
  items:
  - subject: EmaPeriod
    value: EMA period (9)
  - subject: SumPeriod
    value: Sum period (25)
```

---

## MTF Lagged EMA

```yaml
id: indicators_formulas_0295
kind: formula
scope: MTF Lagged EMA
definition:
  items:
  - clauses:
    - fact: An indicator that displays the EMA of a higher timeframe (Multi Time Frame) in a stepped manner.
    - fact: No repainting.
```

### Logic

```yaml
id: indicators_formulas_0296
kind: formula
scope: MTF Lagged EMA / Logic
definition:
  items:
  - value: Displays the finalized EMA value of the higher timeframe as a constant value across the corresponding lower-timeframe period.
```

### Parameters

```yaml
id: indicators_formulas_0297
kind: formula
scope: MTF Lagged EMA / Parameters
definition:
  items:
  - subject: Period
    value: EMA period
  - subject: TimeframeRatio
    value: 'Multiplier relative to the higher timeframe (example - 12 when displaying 1-hour bars on a 5-minute bar chart)'
```

---

## Murrey Math Lines

```yaml
id: indicators_formulas_0298
kind: formula
scope: Murrey Math Lines
definition:
  items:
  - value: Support and resistance lines dividing the price movement range into 8 parts based on Gann theory.
```

### Logic

```yaml
id: indicators_formulas_0299
kind: formula
scope: Murrey Math Lines / Logic
definition:
  items:
  - value: Computes an "octave" from the high and low over a fixed period and divides the price space into 1/8 units to draw lines.
```

### Parameters

```yaml
id: indicators_formulas_0300
kind: formula
scope: Murrey Math Lines / Parameters
definition:
  items:
  - subject: Period
    value: Observation period (typically 64)
```

---

## Parabolic SAR

```yaml
id: indicators_formulas_0301
kind: formula
scope: Parabolic SAR
definition:
  items:
  - value: A trend-following and reversal indicator premised on always holding a position.
```

### Formulas
[indicators_formulas_resource_128](formula_code_reference_policy.md#indicators_formulas_resource_128)

```yaml
id: indicators_formulas_0302
kind: formula
scope: Parabolic SAR / Formulas
definition:
  items:
  - subject: AF (Acceleration Factor)
    clauses:
    - fact: Acceleration factor.
    - fact: Increases upon each extreme point update.
  - subject: EP (Extreme Point)
    value: Extreme point during the trend.
```

### Parameters

```yaml
id: indicators_formulas_0303
kind: formula
scope: Parabolic SAR / Parameters
definition:
  items:
  - subject: Step
    value: AF increment (0.02)
  - subject: Max
    value: AF maximum (0.2)
```

---

## Pivot Points Advanced

```yaml
id: indicators_formulas_0304
kind: formula
scope: Pivot Points Advanced
definition:
  items:
  - value: A leading indicator that calculates pivots and support and resistance for each bar from the high H, low L, and close C of the reference period (SourcePeriod). The default (PreviousBar) is the immediately preceding bar (1 bar prior on the chart timeframe). Bar 0 has all series null because there is no immediately preceding bar. Unit is price (price-native).
```

<a id="formulas-standard--fibonacci--woodie--camarilla"></a>

### Formulas
**Scope:** Standard / Fibonacci / Woodie / Camarilla.

```yaml
id: indicators_formulas_0305
kind: formula
scope: Pivot Points Advanced / Formulas (Standard / Fibonacci / Woodie / Camarilla)
definition:
  items:
  - subject: Common
    value: The value of bar i is obtained from H, L, C of bar i-1. D = H - L. Output series are Main (P), R1, R2, R3, R4, S1, S2, S3, S4 (type is decimal?)
  - subject: Standard
    value: $P = (H + L + C) / 3$, $R1 = 2P - L$, $S1 = 2P - H$, $R2 = P + D$, $S2 = P - D$, $R3 = R1 + D$, $S3 = S1 - D$. R4 and S4 are null
  - subject: Fibonacci
    value: $P = (H + L + C) / 3$, R1 = P + 0.382D, R2 = P + 0.618D, R3 = P + 1.000D, S1 = P - 0.382D, S2 = P - 0.618D, S3 = P - 1.000D. R4 and S4 are null
  - subject: Woodie
    value: $P = (H + L + 2C) / 4$ (counts the close of the immediately preceding bar 2 times. Decision D-08=A), $R1 = 2P - L$, $S1 = 2P - H$, $R2 = P + D$, $S2 = P - D$, $R3 = H + 2(P - L)$, $S3 = L - 2(H - P)$. R4 and S4 are null
  - subject: Camarilla
    value: $P = (H + L + C) / 3$, R1 = C + D × 1.1/12, R2 = C + D × 1.1/6, R3 = C + D × 1.1/4, R4 = C + D × 1.1/2, S1~S4 are the same widths below C. The coefficients are 4 fixed values and not a closed-form formula in k
  - subject: Correction of Legacy Behavior
    value: The previous implementation returned only P for Standard / Fibonacci / Camarilla, and Woodie used the open of the immediately preceding bar. Woodie Main changed to use the close of the immediately preceding bar
```

### Parameters and Output Series

```yaml
id: indicators_formulas_0306
kind: formula
scope: Pivot Points Advanced / Parameters and Output Series
definition:
  items:
  - subject: PivotType
    value: Standard (default), Fibonacci, Woodie, Camarilla. The parameter class is CorePivotPointsAdvancedParameter. Does not include DeMark (decision D-09=A)
  - subject: SourcePeriod
    value: Only 3 values of PivotSourcePeriod. PreviousBar (default, immediately preceding bar. Same meaning as "previous day" on a daily bar chart), Week (immediately preceding completed ISO week), Month (immediately preceding completed calendar month). Annual is not created (decision U-04=A). Traversal rules for Week and Month are shared with ClassicPivotPoints - all bars in the same period take the same value computed from H, L, C of the previous period, and all series are null while there is no finalized previous period. For Week and Month as well, Woodie uses the close C of the previous period with P = (H + L + 2C) / 4 (does not use the open of the current period. Decision D-08=A). Display names for Week and Month list type and period together, such as PivotPointsAdvanced (Camarilla, Month)
  - subject: Handling of R4 and S4
    value: R4 and S4 are chart-drawing-only series annotated with IndicatorResultIgnore. They are included in the result series and chart drawing (SeriesColors), but do not appear as output candidates in Screener, backtest, or the registration dialog. This is because they are null on all bars except Camarilla. Camarilla R4/S4 are non-null and reference only the immediately preceding bar (verified in CorePivotPointsAdvancedIndicatorTests)
  - subject: Default Colors
    value: Uses the color constants of ClassicPivotPoints, with R4 using the same color as R3 and S4 using the same color as S3
```

---

## Renko (Overlay)

```yaml
id: indicators_formulas_0307
kind: formula
scope: Renko (Overlay)
definition:
  items:
  - value: An overlay on a time-series chart of the Renko concept, which draws a block only when price moves by a fixed amount (BoxSize).
```

### Logic

```yaml
id: indicators_formulas_0308
kind: formula
scope: Renko (Overlay) / Logic
definition:
  items:
  - value: Updates the level only when price exceeds the previous block reference value ± BoxSize.
```

### Parameters

```yaml
id: indicators_formulas_0309
kind: formula
scope: Renko (Overlay) / Parameters
definition:
  items:
  - subject: BoxSize
    value: Price width of a block
```

---

## Block Chart Overlays (Time-Series Indicators for Renko / Point and Figure / Kagi / Three Line Break)

```yaml
id: indicators_formulas_block_chart_overlay_0001
kind: formula
scope: Block Chart Overlays / Overview and Common Contract
source:
- "StockAnalyzer.Core/Models/Indicators/Chart/BlockChartOverlayMapper.cs"
- "StockAnalyzer.Core/Models/Indicators/Chart/CoreBlockChartOverlayIndicatorBase.cs"
- "StockAnalyzer.Core/Models/Indicators/Chart/BlockChartSizingSpec.cs"
definition:
  items:
  - subject: Target
    value: "IndicatorType.Renko / PointAndFigure / Kagi / ThreeLineBreak. 4 independent time-series indicators registered via Indicator Manager, separate from non-time-series chart (ChartType) computation (category Chart, overlay, disabled by default). Distinct from legacy *Overlay types (unregistered placeholders)."
  - subject: Output Meaning
    value: "Value at bar i = final state reached by the existing ChartType calculator when passed bars 0..i (locked by tests to match across every prefix from the first bar through bar i. BlockChartParity)."
  - subject: Output Unit
    value: "price-native (same unit as price). Only IsUpTrend is a 1/0 direction flag and not a price."
  - subject: Causality
    value: "Output at bar i depends only on bars 0..i and the size fixed at the anchor point. Appending bars does not alter past outputs (no repaint)."
  - subject: Length
    value: "Same as the input bar count across all series. All series output null until the first block forms. 0 bars produce an empty result, and 1 bar produces 1 null element across all series."
  - subject: Numeric Type
    value: "decimal only (no double conversion)."
  - subject: CustomData
    value: "Always null. Because ChartDataCoordinator treats results whose CustomData is PnfAnalysisResult as non-time-series chart analysis, attaching it would mix in analysis from a different box size."
  - subject: Timeframe
    value: "IndicatorTimeframePolicy treats all 4 types as NotApplicable. Switching timeframes does not change their meaning."
  - subject: Settings Independence
    value: "Settings are not shared with GlobalChartSettings (non-time-series chart settings). Default values match only as initial values upon creation, with no runtime synchronization. Does not include Breakout Patterns, Multi-Wave, or Ghost items."
```

```yaml
id: indicators_formulas_block_chart_overlay_0002
kind: formula
scope: Block Chart Overlays / Output Series
source:
- "StockAnalyzer.Core/Models/Indicators/Chart/CoreBlockChartOverlayIndicatorBase.cs"
- "StockAnalyzer.Core/Models/Indicators/IndicatorChartSuppression.cs"
definition:
  items:
  - subject: Main (public alias Close, display name Close)
    value: "Currently confirmed level. Renko = top edge of an up brick / bottom edge of a down brick. P&F = tip of an up column (highest side) / tip of a down column (lowest side). Kagi = endpoint of the current segment (per KagiBarEngine.cs). TLB = close of the most recent block."
  - subject: Reversal
    value: "Price that triggers a reversal. Renko up = brick bottom edge - R x S, down = brick top edge + R x S. P&F up column = column tip - R x S, down column = tip + R x S (R = reversal box count). Kagi up = current value - S, down = current value + S (S = reversal amount. Not the shoulder or waist of yang/yin transitions). TLB = minimum Low (up) / maximum High (down) of the most recent min(block count, lineCount) bars."
  - subject: Update
    value: "Price of the next 1 step in the same direction. Renko up = brick top edge + S, down = brick bottom edge - S. P&F up column = tip + S, down column = tip - S. Kagi (KagiBarEngine.cs) and TLB do not generate an Update series (neither an Update key in the result dictionary nor a public property); requesting outputSeriesName Update or internal key Main on Kagi/TLB via MCP raises INVALID_OUTPUT_SERIES."
  - subject: IsUpTrend
    value: "1 = up, 0 = down, and null on bars where Close is null. Auxiliary series for color coding; because it is not a public property, it is not eligible as an output name or feature channel and is not normalized as a price. Suppressed from the chart range and Data tab by IndicatorChartSuppression."
```

```yaml
id: indicators_formulas_block_chart_overlay_0003
kind: formula
scope: Block Chart Overlays / Anchor-Fixed Box Size and Invalid Bars
source:
- "StockAnalyzer.Core/Models/Indicators/Chart/BlockChartOverlayMapper.cs"
- "StockAnalyzer.Core/Models/Indicators/Chart/BlockChartSizingSpec.cs"
- "StockAnalyzer.Core/Utilities/AutoBoxSizeCalculator.cs"
definition:
  items:
  - subject: Anchor
    value: "Box size S is determined only 1 time, at anchor bar K. K = first bar whose valid-bar sequence index is greater than or equal to FirstAnchorCandidate (Auto ATR = AtrPeriod, otherwise = 0) and where AutoBoxSizeCalculator.TryCalculateStrict succeeds. The engine is instantiated with S, fed valid bars 0..K in order (bars less than K output null), and fed 1 bar at a time thereafter."
  - subject: TryCalculateStrict
    value: "Same calculation and post-rounding processing as Calculate. The only difference is returning failure instead of substituting DefaultBoxSize when the result is less than or equal to 0. An ATR of 0 is not a failure (the fallback size is positive). It fails only when rounding produces 0, then tries the next bar. If no K succeeds, all series output null (finishes silently)."
  - subject: Description Text (Fixed English Wording)
    value: "In Auto ATR and Percentage modes the box size is fixed once, at the anchor bar (the first valid bar for which a positive size can be resolved: the bar after the ATR period for Auto ATR, the first bar for Percentage), so that values of past bars never change. It can therefore differ from the box size of the corresponding non-time-series chart, which is derived from the whole series."
  - subject: Invalid Bars
    value: "Any of Close <= 0, High <= 0, Low <= 0, or High < Low. Never passed to the engine, anchor, or sizing (including ATR), and all series output null for that bar (including IsUpTrend). Internal state remains unchanged, and the next valid bar continues from the immediately preceding state. Invalid bars before the anchor are also ignored at entry. The Close step line breaks at that bar."
  - subject: Stagnation
    value: "Valid bars with neither block addition nor reversal retain the immediately preceding state (forward fill)."
  - subject: Size Difference Between Time-Series Overlays and Non-Time-Series Charts
    value: "Because non-time-series charts determine size using full-period ATR and similar metrics, it may differ from the anchor-fixed size of overlays. This difference is by specification; in Fixed mode with the same size configured (rounding None or NiceNumbers), they match ChartType. Price-dependent rounding (such as Floor) does not guarantee a match."
```

```yaml
id: indicators_formulas_block_chart_overlay_0004
kind: formula
scope: Block Chart Overlays / Boundary Operators (Exact Match with Existing Calculators)
source:
- "StockAnalyzer.Core/Models/Indicators/Chart/RenkoBarEngine.cs"
- "StockAnalyzer.Core/Models/Indicators/Chart/PointAndFigureBarEngine.cs"
- "StockAnalyzer.Core/Models/Indicators/Chart/KagiBarEngine.cs"
- "StockAnalyzer.Core/Models/Indicators/Chart/ThreeLineBreakBarEngine.cs"
definition:
  items:
  - subject: Renko (close only, H = top edge of most recent brick, L = bottom edge)
    value: "Continuation uses an inclusive comparison - up close >= H + S, down close <= L - S. Reversal uses an inclusive comparison - while rising close <= L - R x S, while falling close >= H + R x S. Continuation is checked first, and further continuation at the same close after a reversal brick is also processed. When multiple bricks form on 1 bar, only the final state at bar end is adopted; up to MaxIteratedRenkoBricksPerBar (1000) bricks are accumulated via the same addition as the calculator, and excess differences are added in closed form. The first bar only aligns to the grid and creates no brick."
  - subject: Point and Figure (uses High and Low)
    value: "The first bar sets only the baseline (QuantizeDown(close)). Column start checks up high >= baseline + S first, then down low <= baseline - S. Column extension uses strict comparison on quantized values (up QuantizeDown(high) > tip, down QuantizeUp(low) < tip). Reversal uses inclusive comparison on raw values (up column low <= tip - R x S, down column high >= tip + R x S). Extension is checked first. Reversal starts a new column 1 box beyond the previous tip. Column direction is held in engine state and not judged from Open/Close (a 1-box column has Open == Close)."
  - subject: Kagi (close only)
    value: "The first bar sets only the starting price. The initial direction is decided by |price - cur| >= S (inclusive), and both Close and Reversal remain null until then. Continuation is strict (up price > cur, down price < cur), and reversal is inclusive (up price <= cur - S, down price >= cur + S). Continuation is checked first. Yang/yin (shoulder and waist) state is not tracked because it affects neither price nor direction and is not observable from the output."
  - subject: Three Line Break (close only, tol = ChartConstants.ThreeLineBreakTrendThreshold = 0.0001)
    value: "The first block requires |close - first close| > tol (strict). Thereafter, bars with minMove > 0 and |close - most recent block close| < minMove are ignored (equal values pass). Continuation is strict (up close > last.Close + tol, down close < last.Close - tol), and reversal occurs when breaking the extremum of the most recent min(block count, lineCount) bars by greater than tol (strict). Continuation is checked first. Calls and reuses the existing ThreeLineBreakConverter and StandardThreeLineBreakStrategy rules without duplicating them."
  - subject: Three Line Break Reversal Price (Single Definition, Owner Decision 2026-11-29 U-10 = B)
    value: "The Reversal price of block k (0-indexed) is the extremum across blocks max(0, k - lineCount + 1) .. k, including block k itself (min(k + 1, lineCount) bars). Up blocks use the minimum Low inside the window, and down blocks use the maximum High inside the window. When extrema tie, the starting point block is the one with the largest index. Undefined when lineCount is less than 1 or when the block is out of range. The single definition resides in StockAnalyzer.Core.Utilities.ThreeLineBreakLevels (TryDescribe, TryGetThreshold). StandardThreeLineBreakStrategy.ShouldReverse (converter), overlay Reversal, MCP sa_calculate_chart_series reversalPrice (excluding MinimumMove expansion), the Data tab Reversal row, and chart dashed lines and axis labels all share the same value. The reversal comparison (strict inequality exceeding tol) remains in ShouldReverse, and this definition provides only the level. Example (lineCount 3, 4 up blocks with Low values 10, 11, 12, 13) - block 0 = 10, block 1 = 10, block 2 = 10, block 3 = 11."
  - subject: Change History (Three Line Break Data Tab Formula)
    value: "Prior to 2026-11-29, the Data tab Reversal row used blocks target - lineCount through target - 1 and excluded the hovered block itself (10 at block 3 in the example above). The discrepancy with the converter rule (legacy backlog F-5) was resolved with explicit owner approval by updating the Data tab display value to the definition above. For 0 < k < lineCount - 1, this changes from the legacy display (own block Low or High) to the extremum of the truncated window."
```

```yaml
id: indicators_formulas_block_chart_overlay_0005
kind: formula
scope: Block Chart Overlays / Parameters and Defaults
source:
- "StockAnalyzer.Core/Models/Parameters/CoreBlockChartSizingParameterBase.cs"
- "StockAnalyzer.Core/Models/IndicatorDefaultConstants.cs"
definition:
  items:
  - subject: Size Items (Shared by Renko, Point and Figure, and Kagi)
    value: "SizingMode (default AutoAtr), ManualSize (default 1.0, 0.0001~1e9), Percentage (default 1.0, 0.01~100), AtrPeriod (default 14, 1~500), AtrMultiplier (default 1.0, 0.1~10), RoundingMode (default None), FallbackMode (default Percentage). Values match existing ChartType defaults and are locked by drift tests."
  - subject: Reversal Items
    value: "Renko ReversalBricks (default 2, 1~10), Point and Figure ReversalBoxes (default 3, 1~10), Three Line Break NumberOfLines (default 3, 1~100) and MinimumMove (default 0, greater than or equal to 0). Kagi has no dedicated item because reversal amount = S."
  - subject: Persistence Names
    value: "Parameter class names (CoreRenkoChartParameter, CorePointAndFigureChartParameter, CoreKagiChartParameter, CoreThreeLineBreakChartParameter) are saved by WorkspacePolymorphicResolver using type.Name, so they are not renamed after release."
  - subject: Display Names
    value: "Renko (ATR14 x1, R2), Renko (Fixed 5, R2), Renko (1%, R2), Point and Figure (..., R3), Kagi (...), Three Line Break (3). Appends a suffix such as Three Line Break (3, min 0.5) only when MinimumMove is greater than 0."
```

```yaml
id: indicators_formulas_block_chart_overlay_0006
kind: formula
scope: Block Chart Overlays / Test Cases
source:
- "Tests/StockAnalyzer.Core.Tests/BlockChart"
- "Tests/StockAnalyzer.Avalonia.Tests/Views/Chart/Renderers/BlockChartOverlayRendererTests.cs"
- "Tests/StockAnalyzer.Avalonia.Tests/ViewModels/DataWindowBlockChartOverlayTests.cs"
definition:
  items:
  - subject: Prefix Parity
    value: "Overlay = final state of the existing calculator across every prefix (Renko, P&F, Kagi, TLB). Guarded by at least 20 comparison bars and both upward and downward moves."
  - subject: No Look-Ahead
    value: "Appending bars does not alter past outputs (TC-09)."
  - subject: Invalid Bars
    value: "Invalid bars output null across all series, retain state, and the next valid bar continues from the immediately preceding state. Invalid bars before the anchor do not enter ATR."
  - subject: Drawing and Data Tab
    value: "Up-color and down-color step lines, Reversal and Update dots, no Update shown for Kagi and TLB, 1-bar breaks, and nothing drawn and no vertical-axis change on non-time-series charts (TC-15, TC-16). Close, Reversal, and Update rows in the Data tab match series values and existing calculator state with DisplayFormat.Price (TC-10)."
```

---

## Standard Deviation (Deprecated Redirect Stub)

```yaml
id: indicators_formulas_0310
kind: formula
status: deprecated_redirect_stub
scope: Standard Deviation
definition:
  items:
  - clauses:
    - fact: Deprecated duplicate entry. Canonical definition is in "Standard Deviation (StdDev)" (`indicators_formulas_resource_164`).
    - fact: Retained solely for historical reference ID compatibility.
```

### Formulas
[indicators_formulas_resource_129](formula_code_reference_policy.md#indicators_formulas_resource_129)

```yaml
id: indicators_formulas_0311
kind: formula
status: deprecated_redirect_stub
scope: Standard Deviation / Formulas
definition:
  items:
  - value: Historical sample-variance form (`indicators_formulas_resource_129`, divisor `Period - 1`); see `indicators_formulas_resource_164` for the canonical `CoreStandardDeviationIndicator` (`IsPopulation`) contract.
```

### Parameters

```yaml
id: indicators_formulas_0312
kind: formula
status: deprecated_redirect_stub
scope: Standard Deviation / Parameters
definition:
  items:
  - subject: Period
    value: Redirected to "Standard Deviation (StdDev)" (`Period`, `IsPopulation`).
```

---

## Three Line Break

```yaml
id: indicators_formulas_0313
kind: formula
scope: Three Line Break
definition:
  items:
  - value: Non-time-series chart (logic) on a close basis that transitions bars only when updating the high/low of the most recent N bars.
```

### Logic

```yaml
id: indicators_formulas_0314
kind: formula
scope: Three Line Break / Logic
definition:
  items:
  - subject: Upward Reversal
    value: When breaking above the most recent bearish bar (or decline range)
  - subject: Downward Reversal
    value: When breaking below the most recent bullish bar (or advance range)
  - value: For a 3-bar break, a move that negates the most recent 3 bars is required.
```

### Parameters

```yaml
id: indicators_formulas_0315
kind: formula
scope: Three Line Break / Parameters
definition:
  items:
  - subject: LinesToKeep
    value: Number of break lines (3)
```

---

## Vortex Indicator

```yaml
id: indicators_formulas_0319
kind: formula
scope: Vortex Indicator
definition:
  items:
  - value: Indicator that captures trend direction and strength as vortex motion.
```

### Formulas

```yaml
id: indicators_formulas_0320
kind: formula
scope: Vortex Indicator / Formulas
definition:
  items:
  - subject: +VM
    value: $|High_i - Low_{i-1}|$
  - subject: -VM
    value: $|Low_i - High_{i-1}|$
  - subject: +VI
    value: Sum(+VM, Period) / Sum(TR, Period)
  - subject: -VI
    value: Sum(-VM, Period) / Sum(TR, Period)
```

### Parameters

```yaml
id: indicators_formulas_0321
kind: formula
scope: Vortex Indicator / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
```

---

## Vortex Signal

```yaml
id: indicators_formulas_0322
kind: formula
scope: Vortex Signal
definition:
  items:
  - value: Crossover signal of Vortex Indicator.
```

### Output

```yaml
id: indicators_formulas_0323
kind: formula
scope: Vortex Signal / Output
definition:
  items:
  - subject: '1'
    value: +VI crosses above -VI (golden cross)
  - subject: '-1'
    value: +VI crosses below -VI (dead cross)
  - subject: '0'
    value: None
```

### Parameters

```yaml
id: indicators_formulas_0324
kind: formula
scope: Vortex Signal / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
```

---

## ZigZag

```yaml
id: indicators_formulas_0325
kind: formula
scope: ZigZag
definition:
  items:
  - clauses:
    - fact: Indicator that draws trend lines only when a price reversal of at least a specified percentage occurs.
    - fact: Filters out noise and draws major waves.
```

### Logic

```yaml
id: indicators_formulas_0326
kind: formula
scope: ZigZag / Logic
definition:
  items:
  - value: Treats a reversal (close basis) of at least `Threshold` % from the close of the most recent pivot as a turn.
  - value: 'In addition to confirmed pivots, connects the latest ongoing extremum as a provisional pivot. Because a more extreme close removes the previous provisional pivot, pivot positions can change on later bars (repaints).'
  - value: Non-causal indicator that depends on subsequent bars and cannot be used in backtest, training data output, or predictive feature validation (BacktestIndicatorEligibility). Also not drawn on AI chart images (sa_render_chart_image).
```

### Parameters

```yaml
id: indicators_formulas_0327
kind: formula
scope: ZigZag / Parameters
definition:
  items:
  - subject: Threshold
    value: Rate of change (%) required for a reversal. Default 5.0, range 0.1~100.0.
```

---


---

## Adl (Accumulation/Distribution Line)

```yaml
id: indicators_formulas_0328
kind: formula
scope: Adl (Accumulation/Distribution Line)
definition:
  items:
  - value: Indicator that measures capital inflows and outflows from the relationship between price and volume.
```

### Formulas

```yaml
id: indicators_formulas_0329
kind: formula
scope: Adl (Accumulation/Distribution Line) / Formulas
definition:
  items:
  - step: '1.'
    subject: MF Multiplier
    value: $((Close - Low) - (High - Close)) / (High - Low)$
  - step: '2.'
    subject: MF Volume
    value: $MF Multiplier \times Volume$
  - step: '3.'
    subject: ADL
    value: $Previous ADL + MF Volume$
```

### Parameters

```yaml
id: indicators_formulas_0330
kind: formula
scope: Adl (Accumulation/Distribution Line) / Parameters
definition:
  items:
  - value: None
```

---

## Amihud Illiquidity

```yaml
id: indicators_formulas_0331
kind: formula
scope: Amihud Illiquidity
definition:
  items:
  - clauses:
    - fact: Indicator that measures market illiquidity (ease of price movement).
    - fact: Larger values indicate lower liquidity.
```

### Formulas
[indicators_formulas_resource_130](formula_code_reference_policy.md#indicators_formulas_resource_130)

```yaml
id: indicators_formulas_0332
kind: formula
scope: Amihud Illiquidity / Formulas
definition:
  items:
  - clauses:
    - fact: '$\text{Illiq}_t = \frac{|P_t / P_{t-1} - 1|}{\text{Volume}_t}$ ($P$ is PriceSource).'
    - fact: 'Bars where $\text{Volume}_t \le 0$, $P_{t-1} \le 0$, $P_t \le 0$, or $P_t$ / $P_{t-1}$ is `null` are `null` (excluded from the moving average denominator; D-05 / M-09 approved).'
    - fact: 'Output is the arithmetic average of only non-`null` valid values among the most recent `Period` bars (if the entire period is `null`, outputs `null`; if `Period < 1` or bar count $< 2$, the entire series is `null`). Unit is "rate of change per 1 share". There is no scale coefficient, and it cannot be used for cross-symbol comparison.'
```

### Parameters

```yaml
id: indicators_formulas_0333
kind: formula
scope: Amihud Illiquidity / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period (default 20)
  - subject: PriceSource
    value: Price source used for calculation (default Close)
```

---

## Anchored Vwap

```yaml
id: indicators_formulas_0334
kind: formula
scope: Anchored Vwap
definition:
  items:
  - clauses:
    - fact: Volume-weighted average price from a specific starting point (anchor).
    - fact: Cumulative computation from the anchor; AnchorIndex is used only when AnchorDate is empty. See indicators_formulas_0557 for date precedence, missing values and the anchor rules.
```

### Formulas
[indicators_formulas_resource_131](formula_code_reference_policy.md#indicators_formulas_resource_131)

```yaml
id: indicators_formulas_0335
kind: formula
scope: Anchored Vwap / Formulas
definition:
  items:
  - subject: Typical Price
    value: $(High + Low + Close) / 3$
```

### Parameters

```yaml
id: indicators_formulas_0336
kind: formula
scope: Anchored Vwap / Parameters
definition:
  items:
  - subject: AnchorIndex
    value: Anchor starting position (0-based index, default 0)
```

---

## Chaikin Money Flow (CMF)

```yaml
id: indicators_formulas_0337
kind: formula
scope: Chaikin Money Flow (CMF)
definition:
  items:
  - value: Turns the concept of ADL into an oscillator over a fixed period.
```

### Formulas
[indicators_formulas_resource_132](formula_code_reference_policy.md#indicators_formulas_resource_132)

```yaml
id: indicators_formulas_0338
kind: formula
scope: Chaikin Money Flow (CMF) / Formulas
definition:
  items:
  - subject: MF Volume
    value: See ADL
```

### Parameters

```yaml
id: indicators_formulas_0339
kind: formula
scope: Chaikin Money Flow (CMF) / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
```

---

## Ease Of Movement (EOM)

```yaml
id: indicators_formulas_0340
kind: formula
scope: Ease Of Movement (EOM)
definition:
  items:
  - value: Indicator that measures the ease of price movement.
```

### Formulas

```yaml
id: indicators_formulas_0341
kind: formula
scope: Ease Of Movement (EOM) / Formulas
definition:
  items:
  - step: '1.'
    subject: Distance Moved
    value: $((H + L) / 2 - (H_{prev} + L_{prev}) / 2)$
  - step: '2.'
    subject: Box Ratio
    value: $(Volume / \text{Divisor}) / (High - Low)$
  - step: '3.'
    subject: EOM
    value: SMA of $Distance Moved / Box Ratio$
```

### Parameters

```yaml
id: indicators_formulas_0342
kind: formula
scope: Ease Of Movement (EOM) / Parameters
definition:
  items:
  - subject: Period
    value: SMA period
  - subject: Divisor
    value: For volume unit adjustment
```

---

## Elder Force Index

```yaml
id: indicators_formulas_0343
kind: formula
scope: Elder Force Index
definition:
  items:
  - clauses:
    - fact: Indicator that multiplies price change by volume to measure market force (bull/bear).
    - fact: Devised by Dr. Elder.
```

### Formulas

```yaml
id: indicators_formulas_0344
kind: formula
scope: Elder Force Index / Formulas
definition:
  items:
  - step: '1.'
    subject: Raw Force Index
    value: $Volume \times (Close - Close_{prev})$
  - step: '2.'
    subject: Force Index
    value: EMA of Raw Force Index
```

### Parameters

```yaml
id: indicators_formulas_0345
kind: formula
scope: Elder Force Index / Parameters
definition:
  items:
  - subject: Period
    value: EMA period
```

---

## Force Index

```yaml
id: indicators_formulas_0346
kind: formula
scope: Force Index
definition:
  items:
  - subject: Formulas
    value: Raw value of Force Index = Volume × (Close - Close_prev). Not smoothed. No parameters.
  - subject: Difference from Elder Force Index
    value: Elder Force Index is this raw value smoothed with EMA (Period default 13), and is a separate indicator. On 2026-11-13, the previous description "synonymous with Elder Force Index" was corrected (the implementation has conventionally used the raw value, and the code has not changed. Decision D-06=A).
  - subject: Unit
    value: Volume × price difference (price × volume).
```

---

## Kyles Lambda

```yaml
id: indicators_formulas_0347
kind: formula
scope: Kyles Lambda
definition:
  items:
  - clauses:
    - fact: Indicator that estimates market depth and price impact (liquidity cost).
    - fact: Based on the Kyle model.
```

### Formulas

```yaml
id: indicators_formulas_0348
kind: formula
scope: Kyles Lambda / Formulas
definition:
  items:
  - value: The sum of absolute price differences $|P_t - P_{t-1}|$ (Price Source series) over the period divided by the sum of Volume and multiplied by 1,000,000 (simplified version, not regression slope). Unit is price difference/volume ×10^6, not log return.
  - subject: Boundary
    value: The first Period bars are missing. When the sum of Volume is 0, outputs 0. Corrected because the previous description (sum of $|\ln(\text{Return})|$) did not match the implementation. Owner decision D-4=A, 2026-10-30.
```

### Parameters

```yaml
id: indicators_formulas_0349
kind: formula
scope: Kyles Lambda / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
```

---

## Negative Volume Index (NVI)

```yaml
id: indicators_formulas_0350
kind: formula
scope: Negative Volume Index (NVI)
definition:
  items:
  - clauses:
    - fact: Indicator that accumulates only price changes on days when volume decreases.
    - fact: Considered to indicate the movement of "smart money".
```

### Formulas

```yaml
id: indicators_formulas_0351
kind: formula
scope: Negative Volume Index (NVI) / Formulas
definition:
  items:
  - subject: When $Volume < Volume_{prev}$
```

[indicators_formulas_resource_133](formula_code_reference_policy.md#indicators_formulas_resource_133)

```yaml
id: indicators_formulas_0352
kind: formula
scope: Negative Volume Index (NVI) / Formulas
definition:
  items:
  - subject: Otherwise
    value: $NVI = NVI_{prev}$
  - subject: Initial Value
    value: '1000'
```

### Parameters

```yaml
id: indicators_formulas_0353
kind: formula
scope: Negative Volume Index (NVI) / Parameters
definition:
  items:
  - value: None
```

---

## Obv (On Balance Volume)

```yaml
id: indicators_formulas_0354
kind: formula
scope: Obv (On Balance Volume)
definition:
  items:
  - clauses:
    - fact: Cumulative indicator of volume.
    - fact: Adds volume on price increase days and subtracts volume on price decrease days.
```

### Formulas

```yaml
id: indicators_formulas_0355
kind: formula
scope: Obv (On Balance Volume) / Formulas
definition:
  items:
  - subject: $Close > Close_{prev}$
    value: $OBV = OBV_{prev} + Volume$
  - subject: $Close < Close_{prev}$
    value: $OBV = OBV_{prev} - Volume$
  - subject: $Close = Close_{prev}$
    value: $OBV = OBV_{prev}$
  - subject: Initial Value
    value: $OBV_0 = 0$ (no addition or subtraction on the first bar because there is no previous close)
```

### Parameters

```yaml
id: indicators_formulas_0356
kind: formula
scope: Obv (On Balance Volume) / Parameters
definition:
  items:
  - value: None
```

---

## Price Volume Trend (PVT)

```yaml
id: indicators_formulas_0357
kind: formula
scope: Price Volume Trend (PVT)
definition:
  items:
  - value: Indicator that incorporates the rate of price change into OBV.
```

### Formulas
[indicators_formulas_resource_134](formula_code_reference_policy.md#indicators_formulas_resource_134)

### Parameters

```yaml
id: indicators_formulas_0358
kind: formula
scope: Price Volume Trend (PVT) / Parameters
definition:
  items:
  - value: None
```

---

## Pvi (Positive Volume Index)

```yaml
id: indicators_formulas_0359
kind: formula
scope: Pvi (Positive Volume Index)
definition:
  items:
  - clauses:
    - fact: Indicator that accumulates only price changes on days when volume increases.
    - fact: Considered to indicate the movement of the "crowd".
```

### Formulas

```yaml
id: indicators_formulas_0360
kind: formula
scope: Pvi (Positive Volume Index) / Formulas
definition:
  items:
  - subject: When $Volume > Volume_{prev}$
```

[indicators_formulas_resource_135](formula_code_reference_policy.md#indicators_formulas_resource_135)

```yaml
id: indicators_formulas_0361
kind: formula
scope: Pvi (Positive Volume Index) / Formulas
definition:
  items:
  - subject: Otherwise
    value: $PVI = PVI_{prev}$
  - subject: Initial Value
    value: '1000'
```

### Parameters

```yaml
id: indicators_formulas_0362
kind: formula
scope: Pvi (Positive Volume Index) / Parameters
definition:
  items:
  - value: None
```

---

## Super Trend

```yaml
id: indicators_formulas_0363
kind: formula
scope: Super Trend
definition:
  items:
  - value: Trailing-stop type Trend indicator using ATR.
```

### Formulas

```yaml
id: indicators_formulas_0364
kind: formula
scope: Super Trend / Formulas
definition:
  items:
  - step: '1.'
    subject: Basic Bands
    value: $(High + Low) / 2 \pm Multiplier \times ATR$
  - step: '2.'
    subject: Final Bands
    value: Updates the band only in the narrowing direction according to the Trend direction.
  - step: '3.'
    subject: SuperTrend
    value: Trend reversal occurs when the price breaks the band.
```

### Parameters

```yaml
id: indicators_formulas_0365
kind: formula
scope: Super Trend / Parameters
definition:
  items:
  - subject: Period
    value: ATR period
  - subject: Multiplier
    value: Band width multiplier
```

---

## Volume MA

```yaml
id: indicators_formulas_0366
kind: formula
scope: Volume MA
definition:
  items:
  - value: Moving average line of volume.
```

### Formulas

```yaml
id: indicators_formulas_0367
kind: formula
scope: Volume MA / Formulas
definition:
  items:
  - value: SMA of Volume.
```

### Parameters

```yaml
id: indicators_formulas_0368
kind: formula
scope: Volume MA / Parameters
definition:
  items:
  - subject: Period
    value: Calculation period
```

---

## Volume Profile

```yaml
id: indicators_formulas_0369
kind: formula
scope: Volume Profile
definition:
  items:
  - value: Displays volume distribution (histogram) by price level.
  - subject: When a Time Series Is Needed
    value: "Because Main POC computes only 1 value from the displayed range window and copies it to all bars, it is treated as lookahead (non-causal) in backtest. When a time series of POC, VAH, and VAL computed solely from the window as of each bar is needed, use VolumeProfileLevels (indicators_formulas_0571)."
```

### Logic

```yaml
id: indicators_formulas_0370
kind: formula
scope: Volume Profile / Logic
definition:
  items:
  - step: '1.'
    value: Retrieves time-series data for Period bars (or all bars within the displayed area if Period=0) starting from the first bar of the screen display area (visibleStartIndex).
  - step: '2.'
    value: Identifies the high and low of the target bar range.
  - step: '3.'
    value: Aggregates volume for each price level (RowCount) (Proportional or Full mode).
  - step: '4.'
    subject: POC (Point of Control)
    value: "The price level with the highest volume. When maximum volume is tied, selects the lowest-price side (minimum index) bin (VolumeAnalysis.FindPointOfControlIndex). When volume is 0 for all bins, drawing does not fill the POC bin (PointOfControlSelector)."
  - step: '5.'
    subject: Value Area (VA)
    clauses:
    - fact: 'Price level range accounting for 70% of total volume (VAH - Value Area High, VAL - Value Area Low).'
    - fact: Expands from POC as the starting point by comparing upper and lower volume until reaching 70%.
  - step: '6.'
    subject: Ranking (VolumeProfileRanking.Rank)
    clauses:
    - fact: "Sorts price levels (bins) in descending order of volume. Ties place the lower-price side first, and ranks are sequential from 1 without duplicates. Bins with 0 volume are excluded from ranking. Rank 1 is the POC bin."
    - fact: "share = bin volume / sum of all bin volumes, cumulativeShare = sum of volumes up to the top k ranks / sum of all bin volumes (both are ratios greater than 0 and less than or equal to 1, decimal). Core does not round and does not use the sum of rounded shares. When limit is omitted, the final row is strictly 1."
    - fact: "In MCP, retrieved via includeRanking and rankingLimit of sa_calculate_volume_profile (SA_AI_INTEGRATION 0010). share and cumulativeShare are rounded to 6 decimal places only on output. There is no screen display."
```

### Parameters

```yaml
id: indicators_formulas_0371
kind: formula
scope: Volume Profile / Parameters
definition:
  items:
  - subject: Period
    clauses:
    - fact: 'Number of bars to aggregate (0 = all displayed bars, 1~10000, default - 200).'
    - fact: Computed starting from the time-series data at the first bar of the displayed area.
  - subject: RowCount
    value: 'Number of bucket divisions for the vertical histogram (5~200, default - 50)'
  - subject: Opacity
    value: 'Transparency of histogram bars (0.1~1.0, default - 0.3)'
  - subject: Mode
    value: 'Volume distribution mode (`Proportional` - equal distribution across the bar range, `Full` - adds full volume to each bucket)'
  - subject: Side
    value: Display Location (`Left`, `Right`, `Both`)
  - subject: ValueAreaColor
    value: Individual drawing color for Value Area (70% volume area) (yellow #FFEB3B when unspecified, same upon explicit null restoration)
  - subject: PocColor
    value: "Drawing color for POC (bin with maximum volume) (IndicatorColor?, display name POC Color). Default is red #FF0000 (IndicatorDefaultConstants.VolumeProfilePocColor is the sole definition). Unspecified (null) and older files without this setting resolve to the default red via EffectivePocColor. Priority is POC bin > Value Area > base color. Not filled when the volume of all bins is 0."
```

---

## Vpt (Volume Price Trend)

```yaml
id: indicators_formulas_0372
kind: formula
scope: Vpt (Volume Price Trend)
definition:
  items:
  - value: (Synonymous with Price Volume Trend)
```

---

## Vwap (Volume Weighted Average Price)

```yaml
id: indicators_formulas_0373
kind: formula
scope: Vwap (Volume Weighted Average Price)
definition:
  items:
  - clauses:
    - fact: Volume-weighted average price.
    - fact: By default, computed as a cumulative value over the entire supplied period (ResetPeriod = Cumulative, no daily reset). Bars with cumulative volume of 0 are null.
    - fact: Added ResetPeriod (Weekly / Monthly / Quarterly / Yearly) and optional bands (ShowBands, default false) on 2026-11-13. Bars with null price are not added to either the numerator or denominator in all modes. Refer to "45. VWAP" (indicators_formulas_0393) for details.
```

### Formulas
[indicators_formulas_resource_136](formula_code_reference_policy.md#indicators_formulas_resource_136)

### Parameters

```yaml
id: indicators_formulas_0374
kind: formula
scope: Vwap (Volume Weighted Average Price) / Parameters
definition:
  items:
  - subject: PriceSource
    value: Default is Typical Price.
  - subject: ResetPeriod
    value: Cumulative (default, cumulative over entire period) / Weekly / Monthly / Quarterly / Yearly. The parameter class is CoreVwapParameter.
  - subject: ShowBands and StdDevMultiplier
    value: ShowBands defaults to false (computes UpperBand and LowerBand only when true). StdDevMultiplier defaults to 2.0 (range [0.1, 10.0]). Band width is the volume-weighted standard deviation.
```

---

## Williams Vix Fix

```yaml
id: indicators_formulas_0375
kind: formula
scope: Williams Vix Fix
definition:
  items:
  - clauses:
    - fact: The "Synthetic VIX" indicator by Williams.
    - fact: Mimics the fear index based on the rate of decline from the past high.
```

### Formulas
[indicators_formulas_resource_137](formula_code_reference_policy.md#indicators_formulas_resource_137)

### Parameters

```yaml
id: indicators_formulas_0376
kind: formula
scope: Williams Vix Fix / Parameters
definition:
  items:
  - subject: Period
    value: Past N periods
```

---

## Yang Zhang Volatility

```yaml
id: indicators_formulas_0377
kind: formula
scope: Yang Zhang Volatility
definition:
  items:
  - value: The most efficient historical volatility estimator accounting for both overnight and intraday fluctuations.
  - subject: Output unit
    value: Percentage (√variance × 100). The unit differs from the output of Garman Klass (ratio).
  - subject: First bar
    value: The first bar is invalid because there is no previous close and the overnight return is undefined. The first output is at index = Period (the output count remains equal to the input count). Owner decision D-2=B, 2026-10-30.
  - subject: Missing conditions
    value: Missing if the window contains a bar where Open, High, Low, or Close is less than or equal to 0, or a bar whose immediately preceding close is less than or equal to 0.
```

### Formulas
[indicators_formulas_resource_138](formula_code_reference_policy.md#indicators_formulas_resource_138)

```yaml
id: indicators_formulas_0378
kind: formula
scope: Yang Zhang Volatility / Formulas
definition:
  items:
  - value: Combines Rogers-Satchell variance and GKYZ variance.
```

### Parameters

```yaml
id: indicators_formulas_0379
kind: formula
scope: Yang Zhang Volatility / Parameters
definition:
  items:
  - subject: Period
    value: "Computation period (number of bars). Default 20 (IndicatorDefaultConstants.RangeVolatilityDefaultPeriod. Same as the default for Parkinson and Rogers-Satchell). Range [1, 1000] (CoreSmaParameter). When Period is less than 2, all bars are null."
  - subject: Default change log
    value: "2026-12-02 owner approval (indicator default review Run 1, decision U-5=a). Changes the default from 10 (hardcoded in the indicator class) to 20. Settings with an explicit Period and Period specifications in the UI and Screener remain unchanged."
```

## Standard Deviation (StdDev)

```yaml
id: indicators_formulas_0608
kind: formula
scope: Standard Deviation (StdDev) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: "Rolling standard deviation of the most recent Period bars of the price series (PriceSource, default Close). Unit is price (same as PriceSource). Sub-panel."
  - subject: Implementation
    value: "StockAnalyzer.Core/Models/Indicators/Volatility/CoreStandardDeviationIndicator.cs. Parameter is CoreStandardDeviationParameter. IndicatorType.StandardDeviation."
  - subject: Default change log
    value: "2026-12-02 owner approval (indicator default review Run 2, decision U-4=a). Changes the default of IsPopulation from false (sample, denominator n-1) to true (population, denominator n). The reason is that Bollinger Bands and Z-Score (decision B1 2026-10-28) with the same Period use denominator n, causing standard deviation values for Period = 20 to differ by approximately 2.6% (see the reference in the Formulas section for the formula)."
  - subject: Compatibility with saved settings
    value: "Settings saved with an explicit IsPopulation remain unchanged. Saves without the IsPopulation key (saved prior to the key introduction date 2026-10-05) are read as the new default (population). This loading behavior is fixed by a characterization test in CoreStandardDeviationIndicatorTests."
```

### Formulas
[indicators_formulas_resource_164](formula_code_reference_policy.md#indicators_formulas_resource_164)

```yaml
id: indicators_formulas_0609
kind: formula
scope: Standard Deviation (StdDev) / 🧮 Formulas
definition:
  items:
  - subject: Window
    value: "The value at bar i is computed from the PriceSource prices in the window [i - Period + 1, i]."
  - subject: Population and sample
    value: "IsPopulation = true (default) uses denominator n = Period, and false uses denominator n - 1. See the reference above for the formula."
  - subject: Square root calculation
    value: "Variance is computed in decimal, only the square root is computed in double, and it is converted back to decimal via IndicatorCalculationHelper.ToDecimalOrNull (non-finite becomes null)."
```

```yaml
id: indicators_formulas_0610
kind: formula
scope: Standard Deviation (StdDev) / 📋 Parameters and Boundary Conditions
definition:
  items:
  - subject: Parameters
    value: "Period (int, default 20, range [1, 10000], bars. The indicator Period setter sets values less than 1 to 1), IsPopulation (bool, default true)."
  - subject: Output series
    value: "Main only."
  - subject: Warm-up
    value: "The first Period - 1 bars are null. The first value is at index = Period - 1."
  - subject: Insufficient bar count
    value: "When Period is less than or equal to 0, or the number of bars is less than Period, all bars are null."
  - subject: Missing
    value: "If even 1 null price exists inside the window, that bar is null."
  - subject: Period is 1
    value: "Variance is set to 0, and the value is 0 (not null)."
  - subject: Causality
    value: "The value at bar t is computed only from bars up to and including t."
  - subject: Relationship with other indicators
    value: "RviVolatility has no specification section. The implementation explicitly sets IsPopulation = false internally and maintains the behavior prior to 2026-12-02 (sample, denominator n-1) (unaffected by this default change. CoreRviVolatilityIndicatorTests.Calculate_DefaultIndicator_IsUnchangedByTheStandardDeviationDefault fixes the output). Whether to specify the form of standard deviation for RviVolatility is an open owner decision. Bollinger Bands is always population (denominator Period)."
  - subject: Verification
    value: "CoreStandardDeviationIndicatorTests (default is population, exact match with Bollinger Bands σ, loading when IsPopulation key is missing), ScreenerDefaultParameterCacheParityTests (26th re-pin, OnlyTheLinesOfStandardDeviationMovedSinceTheTwentyFifthPin)."
```

---

## 📚 Common Specifications

### Data Structure

```yaml
id: indicators_formulas_0380
kind: formula
scope: 📚 Common Specifications / Data Structure
definition:
  items:
  - subject: All indicators implement the `IIndicator` interface
```

[indicators_formulas_resource_139](formula_code_reference_policy.md#indicators_formulas_resource_139)

### Handling of Null Values

```yaml
id: indicators_formulas_0381
kind: formula
scope: 📚 Common Specifications / Handling of Null Values
definition:
  items:
  - value: Outputs `null` during periods of insufficient data
  - value: '`null` is skipped during drawing'
  - value: Consistent rule across all indicators
```

### Performance Considerations

```yaml
id: indicators_formulas_0382
kind: formula
scope: 📚 Common Specifications / Performance Considerations
definition:
  items:
  - value: Computation is O(n) or O(n×Period)
  - value: Fast operation even with large datasets
  - value: Values are cached and require no recalculation
```

---

## 🔍 Verification Methods

### Unit Test Examples

[indicators_formulas_resource_140](formula_code_reference_policy.md#indicators_formulas_resource_140)

---

## 📖 References

### Standard Definitions

```yaml
id: indicators_formulas_0383
kind: formula
scope: 📖 References / Standard Definitions
definition:
  items:
  - value: '[Investopedia - SMA](https://www.investopedia.com/terms/s/sma.asp)'
  - value: '[Investopedia - EMA](https://www.investopedia.com/terms/e/ema.asp)'
  - value: '[Investopedia - Bollinger Bands](https://www.investopedia.com/terms/b/bollingerbands.asp)'
  - value: '[Investopedia - RSI](https://www.investopedia.com/terms/r/rsi.asp)'
  - value: '[Investopedia - MACD](https://www.investopedia.com/terms/m/macd.asp)'
```

### Implementation Files

```yaml
id: indicators_formulas_0384
kind: formula
scope: 📖 References / Implementation Files
definition:
  items:
  - value: '`StockAnalyzer/Models/Indicators.cs` (458 lines)'
```

---

```yaml
id: indicators_formulas_0385
kind: formula
scope: 📖 References / Implementation Files
definition:
  items:
  - subject: Last Updated
    value: '2026-02-17'
```

---

## 33. Parabolic SAR

### 📋 Overview

```yaml
id: indicators_formulas_0386
kind: formula
scope: 30. Parabolic SAR / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Tracks trend continuation and reversal points (Stop And Reverse) across both time and price
```

### Formulas

```yaml
id: indicators_formulas_0387
kind: formula
scope: 30. Parabolic SAR / 🧮 Formulas
definition:
  items:
  - subject: SAR update
```

[indicators_formulas_resource_141](formula_code_reference_policy.md#indicators_formulas_resource_141)

```yaml
id: indicators_formulas_0388
kind: formula
scope: 30. Parabolic SAR / 🧮 Formulas
definition:
  items:
  - subject: Definitions
  - subject: SAR
    value: Stop And Reverse point
  - subject: AF (Acceleration Factor)
    value: Acceleration factor
    items:
    - subject: Initial value
      value: '`AccelerationStart` (typically 0.02)'
    - subject: Update
      value: Increases by `AccelerationStep` (0.02) each time a new extreme point (EP) is updated
    - subject: Upper limit
      value: '`AccelerationMax` (typically 0.20)'
  - subject: EP (Extreme Point)
    value: Extreme point
    items:
    - subject: During uptrend
      value: Highest high during the period (High)
    - subject: During downtrend
      value: Lowest low during the period (Low)
  - subject: Trend reversal rules
  - value: Price (Low) falls below SAR during an uptrend → Downtrend reversal
    items:
    - value: New SAR = immediately preceding EP (high)
    - value: Initialize AF
  - value: Price (High) rises above SAR during a downtrend → Uptrend reversal
    items:
    - value: New SAR = immediately preceding EP (low)
    - value: Initialize AF
```

---

## 34. DPO (Detrended Price Oscillator)

### 📋 Overview

```yaml
id: indicators_formulas_0389
kind: formula
scope: 42. DPO (Detrended Price Oscillator) / 📋 Overview
definition:
  items:
  - subject: Purpose
    clauses:
    - fact: Removes the trend component of price (Detrend) to clarify periodic bottom-to-top cycles (cycle periods).
    - fact: Used to observe pure oscillation while ignoring long-term trend noise.
```

### Formulas
[indicators_formulas_resource_142](formula_code_reference_policy.md#indicators_formulas_resource_142)

---

## 35. RVI (Relative Vigor Index)

### 📋 Overview

```yaml
id: indicators_formulas_0390
kind: formula
scope: 43. RVI (Relative Vigor Index) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Measures momentum (Vigor) by using the property that during strong trends, the close tends to finish near the high (uptrend) or near the low (downtrend).
  - value: Similar to Stochastic, but differs by smoothing the ratio of the daily "close and open range" to the "high and low range".
```

### Formulas
[indicators_formulas_resource_143](formula_code_reference_policy.md#indicators_formulas_resource_143)

```yaml
id: indicators_formulas_0391
kind: formula
scope: 43. RVI (Relative Vigor Index) / 🧮 Formulas
definition:
  items:
  - value: '*(The standard algorithm applies 4-period linear weighted moving average (WMA)-like smoothing to both the numerator and denominator, then smooths with SMA)*'
```

---

## 36. Volume & CoreVolume

### 📋 Overview

```yaml
id: indicators_formulas_0392
kind: formula
scope: 44. Volume & CoreVolume / 📋 Overview
definition:
  items:
  - subject: Purpose
    clauses:
    - fact: Displays the trading volume for the specified period as a bar chart.
    - fact: Confirms the reliability of price movement.
```

### Formulas
[indicators_formulas_resource_144](formula_code_reference_policy.md#indicators_formulas_resource_144)

---

## 37. VWAP (Volume Weighted Average Price)

### 📋 Overview

```yaml
id: indicators_formulas_0393
kind: formula
scope: 45. VWAP (Volume Weighted Average Price) / 📋 Overview
definition:
  items:
  - subject: Purpose
    clauses:
    - fact: Volume-weighted average price.
    - fact: An algorithm frequently used in day trading as a benchmark for the average execution price of institutional investors within 1 day.
  - subject: Unit
    value: price-native (same unit as price).
  - subject: Handling of Missing Values (fixed on 2026-11-13, decision U-05=C)
    value: Bars where price is null are not added to either the numerator (Σ P×V) or the denominator (Σ V) in all modes. Previously, it "treated price as 0 and added only volume to the denominator" (since price is never null on normal candlesticks, a difference appears only in the leading null interval when the output of another indicator is used as input). While the cumulative denominator is 0, the output is null. A bar whose price is null still produces a value from the cumulative totals up to that point using the same formula.
  - subject: Negative Volume (2026-11-15, plan 12 T2, decision D-6=B)
    value: Bars with volume less than 0 are treated as having volume 0 (max(0, V) in all of the numerator, denominator, and sum of 2nd powers). Because saved data loading (ParquetDataService, ParquetMarketDataProvider) does not reject negative volume, the indicator side enforces this rule. Outputs do not change for inputs where all volumes are greater than or equal to 0. VolumeAnalysis.CalculateAnchoredVwap and CalculateAnchoredVwapWithDeviation on the drawing tool side are unchanged (negative volume is not clamped).
  - subject: Screener Loaded Bar Count (2026-11-15, plan 12 T1)
    value: When ResetPeriod is Cumulative, unspecified, or a value that cannot be interpreted as a defined member, ScreenerHistoryRequirements requests the full history (count 0) (because cumulative calculation starts from the first loaded bar, changing the bar count under other conditions changes the value). For Weekly / Monthly / Quarterly / Yearly, it requests the normal count (at least 500 bars). The scatter plot and MCP Screener use the same function.
  - subject: Reset Cycle (ResetPeriod, default Cumulative)
    value: Cumulative (no reset, conventional behavior), Weekly (ISO week key, starting Monday), Monthly (calendar month key), Quarterly (key = year × 10 + quarter 1 to 4), Yearly (key = year). When the key of bar i (i greater than or equal to 1) differs from bar i-1, resets the cumulative values to 0 before adding bar i. The key is determined from the bar timestamp and does not depend on the bar count of the chart timeframe.
  - subject: Band (ShowBands, default false)
    value: Computes and includes UpperBand and LowerBand in the results only when ShowBands is true. When false, the result contains only Main. UpperBand = VWAP + StdDevMultiplier × σ, LowerBand = VWAP - StdDevMultiplier × σ. σ is the volume-weighted standard deviation, σ = √max(0, Σ V×(P - VWAP)^2 / Σ V) (the sum is within the period since reset, and VWAP is the value at that bar). The implementation incrementally updates the algebraically equivalent Σ P^2×V / Σ V - VWAP^2 and sets it to 0 if negative. StdDevMultiplier has default 2.0 (range [0.1, 10.0]). When VWAP is null on a bar, or when the sum of squares overflows, the bands remain null until the next reset of that period (without affecting the VWAP line). Because bands are series not output by VWAP when ShowBands is false, they do not appear as output candidates in the Screener, backtest, or registration dialog (chart and result series only).
  - subject: Parameter Class
    value: CoreVwapParameter (ResetPeriod, ShowBands, StdDevMultiplier). The default SeriesColors are Main = Cyan, and UpperBand and LowerBand = the same colors as the upper and lower bands of Bollinger Bands.
```

### Formulas
[indicators_formulas_resource_145](formula_code_reference_policy.md#indicators_formulas_resource_145)

---

## 38. VPT (Volume Price Trend)

### 📋 Overview

```yaml
id: indicators_formulas_0394
kind: formula
scope: 46. VPT (Volume Price Trend) / 📋 Overview
definition:
  items:
  - subject: Purpose
    clauses:
    - fact: Indicator that accumulates the product of volume and price rate of change.
    - fact: Similar to OBV (On Balance Volume), but because it multiplies volume by the "percentage (%)" of close change, it has the effect of lowering the volume weight on days when price changes only slightly.
```

### Formulas
[indicators_formulas_resource_146](formula_code_reference_policy.md#indicators_formulas_resource_146)

---

## 39. GARCH(1,1) (Generalized Autoregressive Conditional Heteroskedasticity)

### 📋 Overview

```yaml
id: indicators_formulas_0395
kind: formula
scope: 47. GARCH(1,1) (Generalized Autoregressive Conditional Heteroskedasticity) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: An econometrics model that models the "volatility clustering (large changes tend to be followed by large changes)" phenomenon in financial time series and estimates future volatility.
  - subject: Implementation Status
    value: "Implemented (IndicatorType.Garch11, CoreGarch11Indicator, WebAiExpansion plan 04 T3). The estimation method, unit, parameters, and missing rules are in the Garch11 section (indicators_formulas_0274 to 0276)."
```

### Formulas
[indicators_formulas_resource_147](formula_code_reference_policy.md#indicators_formulas_resource_147)

```yaml
id: indicators_formulas_0396
kind: formula
scope: 47. GARCH(1,1) (Generalized Autoregressive Conditional Heteroskedasticity) / 🧮 Formulas
definition:
  items:
  - subject: ω
    value: Constant term
  - subject: α
    value: Coefficient of the most recent shock (residual^2)
  - subject: β
    value: Coefficient of the previous estimated volatility
```

---

## 40. EGARCH(p,q) (Exponential GARCH)

### 📋 Overview

```yaml
id: indicators_formulas_0397
kind: formula
scope: 48. EGARCH(p,q) (Exponential GARCH) / 📋 Overview
definition:
  items:
  - subject: Purpose
    clauses:
    - fact: A GARCH extension model for capturing the "leverage effect (asymmetry)" in which negative shocks (crashes) increase volatility more than positive shocks (surges).
    - fact: Computed natively in C# (`EgarchMath` / `NelderMeadOptimizer`). Formulas and initialization match arch 8.0.0 definitions (Python not required).
```

### Formulas
[indicators_formulas_resource_148](formula_code_reference_policy.md#indicators_formulas_resource_148)

```yaml
id: indicators_formulas_0398
kind: formula
scope: 48. EGARCH(p,q) (Exponential GARCH) / 🧮 Formulas
definition:
  items:
  - value: Because it uses log variance `ln(σ²)`, no constraint is needed to ensure variance is always positive.
  - value: 'Models the sign (asymmetry) of shocks via the `γ` term.'
```

---

## 41. Johansen Cointegration

### 📋 Overview

```yaml
id: indicators_formulas_0399
kind: formula
scope: 49. Johansen Cointegration / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: A method that statistically tests whether a long-term equilibrium relationship (cointegration relationship) exists among 2 or more non-stationary price series (such as pair trading).
```

### Formulas

```yaml
id: indicators_formulas_0400
kind: formula
scope: 49. Johansen Cointegration / 🧮 Formulas
definition:
  items:
  - subject: From maximum likelihood estimation based on a Vector Autoregression (VAR) model
```

[indicators_formulas_resource_149](formula_code_reference_policy.md#indicators_formulas_resource_149)

```yaml
id: indicators_formulas_0401
kind: formula
scope: 49. Johansen Cointegration / 🧮 Formulas
definition:
  items:
  - subject: λᵢ
    value: Eigenvalues of the matrix
  - subject: T
    value: Sample size
  - subject: Trace statistic at critical value (such as 5% significance level
    value: approximately 15.41) when exceeded rejects the null hypothesis (no cointegration).
```

---

## 49-2. ARIMA(p,d,q) (Autoregressive Integrated Moving Average)

### 📋 Overview

```yaml
id: indicators_formulas_0402
kind: formula
scope: 49-2. ARIMA(p,d,q) (Autoregressive Integrated Moving Average) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Adaptively overlays 1-step-ahead price forecasts on the main chart while maintaining time-series causality using a Box-Jenkins model that integrates autocorrelation of past observed prices (AR component), stationarization via differencing (I component), and past shocks and forecast residuals (MA component).
```

### Formulas

```yaml
id: indicators_formulas_0403
kind: formula
scope: 49-2. ARIMA(p,d,q) (Autoregressive Integrated Moving Average) / 🧮 Formulas
definition:
  items:
  - step: '1.'
    subject: Differencing Operation ($d \in \{0, 1, 2\}$)
    items:
    - subject: $d = 0$
      value: $Y_t = X_t$
    - subject: $d = 1$
      value: $Y_t = X_{t+1} - X_t$
    - subject: $d = 2$
      value: $Y_t = X_{t+2} - 2X_{t+1} + X_t$
  - step: '2.'
    subject: Stationary ARMA(p, q) Estimation
    items:
    - subject: Centering
      value: $\mu = \frac{1}{N} \sum_{\tau=0}^{N-1} Y_\tau$, $\tilde{Y}_\tau = Y_\tau - \mu$
    - subject: Autocovariance (Biased Estimator)
```

[indicators_formulas_resource_150](formula_code_reference_policy.md#indicators_formulas_resource_150)

```yaml
id: indicators_formulas_0404
kind: formula
scope: 49-2. ARIMA(p,d,q) (Autoregressive Integrated Moving Average) / 🧮 Formulas
definition:
  items:
  - value: Mathematically guarantees positive semi-definiteness of the Toeplitz matrix by always using $N$ as the denominator.
  - subject: Pure AR ($q = 0$)
    items:
    - value: Directly identifies $\phi_1 \dots \phi_p$ by solving the Yule-Walker equations via Levinson-Durbin recursion ($O(p^2)$).
  - subject: With MA ($q > 0$)
    items:
    - subject: Hannan-Rissanen 2-Stage Regression
    - step: '1.'
      value: Solves an auxiliary AR model of auxiliary order $m = \min(\lfloor N / 4 \rfloor, \max(p + q + 2, 8))$ with Levinson-Durbin and estimates the residuals $\hat{\varepsilon}_\tau
        = \tilde{Y}_\tau - \sum_{k=1}^m \phi^{\text{aux}}_k \tilde{Y}_{\tau-k}$ ($\tau \ge m$, and $0$ for earlier indices).
    - step: '2.'
      value: Solves the multiple regression $(Z^T Z)\beta = Z^T Y$ from the valid residual start point $t_0 = \max(p, m + q)$ using Gaussian elimination with partial pivoting (pivot threshold $10^{-12}$).
  - step: '3.'
    subject: 1-Step-Ahead Forecast (Differenced Space)
```

[indicators_formulas_resource_151](formula_code_reference_policy.md#indicators_formulas_resource_151)

```yaml
id: indicators_formulas_0405
kind: formula
scope: 49-2. ARIMA(p,d,q) (Autoregressive Integrated Moving Average) / 🧮 Formulas
definition:
  items:
  - step: '4.'
    subject: Price Scale Restoration (Inverse Differencing)
    items:
    - subject: $d = 0$
      value: $\hat{X}_{N} = \hat{Y}_{N}$
    - subject: $d = 1$
      value: $\hat{X}_{N} = X_{N-1} + \hat{Y}_{N}$
    - subject: $d = 2$
      value: $\hat{X}_{N} = 2 X_{N-1} - X_{N-2} + \hat{Y}_{N} \quad (= X_{N-1} + (X_{N-1} - X_{N-2}) + \hat{Y}_{N})$
  - step: '5.'
    subject: Deterministic Fallback and Engine Specification
    items:
    - value: For scale-invariant flat series (absolute range $\le 10^{-9}$ or relative range $\le 10^{-9}$), insufficient sample degrees of freedom ($N - t_0 \le p + q$), singular matrices, or non-finite values, outputs the most recent confirmed observed price $X_{N-1}$ (random walk forecast).
    - value: '1-step forecast (CoreArimaIndicator) limits coefficients to $\pm 2.0$ and uses auxiliary AR residuals. On matrix singularity or insufficient sample degrees of freedom, returns failure (false) and falls back to the most recent price. Multi-step forecast (ProjectPricePath / EstimateArimaMultiStepForecast) is integrated into the shared stabilization core TryEstimateStabilizedArimaCore (Householder QR OLS + Schur-Cohn stabilization $< 0.98$) for standard windows and $p+q \ge 1$, maintaining the compatibility path only for compatibility boundaries ($p=q=0$, short window `w < minWindow`, horizon upper limit 100, and $\psi^2, \sum\psi^2 \le 10^{15}$ clamp). The $h=1$ values of the two engines are not guaranteed to match.'
    - value: 'Automatic order selection (SelectBestArimaOrder / AutoOrderSelection) determines d* in [0, 2] using the KPSS unit root test, then evaluates all candidates (p, q) in [0..effMaxP] × [0..effMaxQ] by AICc over the same common observation interval [tStart* .. n - 1] (common sample length nEff*) using single-pass auxiliary AR(m*) residuals, and excludes non-invertible MA candidates via Schur-Cohn step-down invertibility verification (IsMaPolynomialInvertible, |k_m| < 0.99).'
```

---

## 50. Classical Candlestick Patterns

### 📋 Overview

```yaml
id: indicators_formulas_0406
kind: formula
scope: 50. Classical Candlestick Patterns / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Mathematically and relatively defines traditional Japanese Sakata Five Methods and classical candlestick patterns (reversal and continuation types) to detect trend reversals and strong trend continuation signals.
```

<a id="formulas-and-decision-criteria"></a>

### Formulas
**Also covers:** Decision Criteria.

```yaml
id: indicators_formulas_0407
kind: formula
scope: 50. Classical Candlestick Patterns / 🧮 Formulas and Decision Criteria
definition:
  items:
  - value: Based on a volatility indicator (most recent 14-bar average real body `avgBody` or `ATR`), range width \(R = High - Low\), and real body length \(B = |Open - Close|\), decides via a total-order decision tree (5-bar
      → 4-bar → 3-bar → 2-bar → 1-bar).
  - subject: Reference (ChartPatterns 63-indicator suite v2.0/v3.0 strict definitions)
    value: 'The pre-separated context (`e = t - k`) and the causal decision formulas of the 63 registered standalone pattern flag indicators (`PatternFlagIndicatorCatalog`: 43 candlestick, 3 formation, 4 market structure, 6 SMC, 3 harmonic, 2 wave, 2 Granville) are authoritatively defined by the Chart Patterns documentation, docs/ChartPatterns/02_Market_Structure (SMC 05..10) and docs/ReferenceManual/09_indicator_catalog.md.'
  - subject: 1. Basic Bar Check
  - subject: Large Bar (IsLarge)
    value: \(B \ge \max(1.5 \times \text{avgBody}, 0.5 \times \text{ATR}) \land B \ge 0.6 \times R\)
  - subject: Small Bar (IsSmall)
    value: \(B \le 0.5 \times \text{avgBody} \land B \le 0.5 \times R\) (completely flat bar \(R \le 0\) is also treated as a small bar)
  - subject: 2. Continuation Patterns
  - subject: Mat Hold (5-bar)
    items:
    - value: \(C_1\) is a large bullish bar, \(C_2\) is a gap-up small bar (\(C_2.Open > C_1.Close\)), \(C_3, C_4\) are small-bar pullbacks (at least 1 bearish bar), range holds (\(\min(C_2..C_4.Low)
        \ge C_1.Open \land \min(C_2..C_4.Close) > \text{Mid}(C_1)\)), and \(C_5\) is a breakout bullish bar (\(C_5.Close > \max(C_1..C_4.High)\)).
  - subject: Rising Three Methods (5-bar)
    items:
    - value: \(C_1\) is a large bullish bar, \(C_2, C_3, C_4\) are small bearish pullback bars within the \(C_1\) range (\(\min Low \ge C_1.Low \land \max High \le C_1.High\)), and \(C_5\)
        is a close-breakout large bullish bar (\(C_5.Close > C_1.Close\)).
  - subject: Falling Three Methods (5-bar)
    items:
    - value: \(C_1\) is a large bearish bar, \(C_2, C_3, C_4\) are small bullish bounce bars within the \(C_1\) range (\(\max High \le C_1.High \land \min Low \ge C_1.Low\)), and \(C_5\)
        is a close-breakdown large bearish bar (\(C_5.Close < C_1.Close\)).
  - subject: Bullish Three-Line Strike (4-bar)
    items:
    - value: \(C_1, C_2, C_3\) form a Three White Soldiers structure (consecutive rising bullish bars, each bar opening within the real body), and \(C_4\) is a massive strike bearish bar (\(C_4.Open \ge C_3.Close \land C_4.Close < C_1.Open
        \land B(C_4) \ge 0.85 \sum B(C_1..C_3)\)).
  - subject: Bearish Three-Line Strike (4-bar)
    items:
    - value: \(C_1, C_2, C_3\) form a Three Black Crows structure (consecutive falling bearish bars, each bar opening within the real body), and \(C_4\) is a massive strike bullish bar (\(C_4.Open \le C_3.Close \land C_4.Close > C_1.Open
        \land B(C_4) \ge 0.85 \sum B(C_1..C_3)\)).
  - subject: Bullish Side-by-Side White Lines (3-bar)
    items:
    - value: \(C_1\) is a bullish candle, \(C_2\) is an upward-gapping bullish candle (\(C_2.Open > C_1.Close\)), and \(C_3\) is a side-by-side bullish candle of similar size to \(C_2\) (\(|C_3.Open - C_2.Open|
        \le 0.15 \times \text{avgBody} \land |B(C_3) - B(C_2)| \le 0.20 \times B(C_2)\)).
  - subject: Bearish Side-by-Side White Lines (3 bars)
    items:
    - value: \(C_1\) is a bearish candle, \(C_2\) is a downward-gapping bullish candle (\(C_2.Close < C_1.Close\)), and \(C_3\) is a side-by-side bullish candle of similar size to \(C_2\) (downtrend continues after failing to fill the gap).
  - subject: 3. Exotic & Minor Patterns
  - subject: Marubozu (IsMarubozu)
    items:
    - value: \(B \ge \max(1.5 \times \text{avgBody}, 0.5 \times \text{ATR}) \land B \ge 0.6 \times R \land \text{UpperShadow}
        \le 0.05 \times R \land \text{LowerShadow} \le 0.05 \times R \land R > 0\)
  - subject: Bullish Kicking (2 bars)
    items:
    - value: \(C_1\) is a bearish Marubozu, \(C_2\) is a bullish Marubozu, and \(C_2.Low - C_1.High \ge \max(0.20 \times \text{avgBody}, 0.50 \times \text{ATR})\).
  - subject: Bearish Kicking (2 bars)
    items:
    - value: \(C_1\) is a bullish Marubozu, \(C_2\) is a bearish Marubozu, and \(C_1.Low - C_2.High \ge \max(0.20 \times \text{avgBody}, 0.50 \times \text{ATR})\).
  - subject: Concealing Baby Swallow (4 bars)
    items:
    - value: \(C_1, C_2\) are consecutive declining large bearish Marubozu candles (\(C_2.Open \le C_1.Open \land C_2.Close < C_1.Close\)), \(C_3\) gaps down (\(C_3.Open \le
        C_2.Close - 0.10 \times \text{avgBody}\)) with a long upper shadow (\(\text{UpperShadow} \ge 0.80 \times B(C_3) \land C_3.High > C_2.Close\)), and \(C_4\)
        is a large bearish candle completely engulfing the entire range of \(C_3\) including shadows (\(C_4.Open > C_3.High \land C_4.Close < C_3.Low \land B(C_4) \ge 0.50 \times \text{avgBody}\)).
  - subject: Identical Three Crows (3 bars)
    items:
    - value: \(C_1, C_2, C_3\) are consecutive declining bearish candles (\(C_1.Close > C_2.Close > C_3.Close\)), each bar opens at the same price level as the previous close (\(|C_i.Open - C_{i-1}.Close|
        \le \max(0.05 \times \text{avgBody}, 0.002 \times C_{i-1}.Close)\)), each bar has a short lower shadow (\(\text{LowerShadow} \le 0.15 \times
        B(C_i)\)), and body size requirement (\(B(C_i) \ge 0.50 \times \text{avgBody}\)).
```

---

## 51. ML-Based Chart Pattern Recognition (DTW)

### 📋 Overview

```yaml
id: indicators_formulas_0408
kind: formula
scope: 51. ML-Based Chart Pattern Recognition (DTW) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Uses a C# native implementation (`DtwMath`, no Python required) of the DTW (Dynamic Time Warping) algorithm to detect classical chart patterns such as "Head & Shoulders" and "Double Top" via template matching while tolerating time-axis shifts and distortions.
```

### Formulas
[indicators_formulas_resource_152](formula_code_reference_policy.md#indicators_formulas_resource_152)

```yaml
id: indicators_formulas_0409
kind: formula
scope: 51. ML-Based Chart Pattern Recognition (DTW) / 🧮 Formulas
definition:
  items:
  - subject: X
    value: Current price window (Z-score normalized per window using population standard deviation. Flat windows are excluded from matching)
  - subject: Y
    value: 'Ideal pattern waveform template (example - [0, 1, 0.3, 1.5, 0.3, 1, 0] for H&S) stretched to the window length via linear interpolation and Z-score normalized'
  - subject: Distance
    value: Square root of the value of the path with the minimum cumulative squared difference (can be constrained by a Sakoe-Chiba band. Radius -1 = unconstrained, 0 = diagonal only)
  - subject: Similarity Score
    value: Negative exponential of RMSE, obtained by dividing the distance by the square root of the window length. When the window length is less than the maximum window length, multiplies by the short-window penalty coefficient (default 0.5, 0 to disable). Not a statistical probability.
  - subject: Qualifying Condition
    value: Similarity score is greater than or equal to the threshold (default 0.5). Adopts 1 window with the maximum score per pattern.
```

---

---

## 60. Kagi - Rendering Resolution

### 📋 Overview

```yaml
id: indicators_formulas_0410
kind: formula
scope: 60. Kagi - Rendering Resolution / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Guarantees consistency between drawing precision and user operations (zoom and scroll) on non-time-series charts.
```

### 🧮 Drawing Architecture (Revised 2026-04-07)

```yaml
id: indicators_formulas_0411
kind: formula
scope: 60. Kagi - Rendering Resolution / 🧮 Drawing Architecture (Revised 2026-04-07)
definition:
  items:
  - subject: 1. Viewport vs. Data Decoupling
  - subject: Cause of Defect
    value: Common processing for time-series charts (`AdjustSpecialChartView`) misidentified the column count and data segment count as 1:1 and forcibly reset the drawing range.
  - subject: Solution
    clauses:
    - fact: Completely decouples the viewport X-axis span (logical "column" count) from the data source index.
    - fact: Implements Kagi-specific `Viewport.ForceVisibleRange` control to accurately maintain the right-edge margin (Offset).
  - subject: 2. Unified Projection Standard
  - value: Uses `ICoordinateTransform.ChartToScreen()` as the sole reference source for all X-coordinate calculations.
  - value: Prohibits ad-hoc pixel calculations (`translateX`, etc.) inside the renderer, ensuring full synchronization between the crosshair and drawing objects.
  - subject: 3. Interaction Gating (Guard Pattern)
  - subject: Cause of Defect
    value: '`ForceVisibleRange` was called unconditionally inside `UpdateLoop`, overwriting user zoom/pan operations.'
  - subject: Solution
    clauses:
    - fact: 'Implements a guard using the `_isTransition` flag or `_needsViewAdaptation` flag.'
    - fact: Does not automatically modify viewport state except on initial load or symbol switching.
```

---

## 61. Hidden Markov Model (HMM)

### 📋 Overview

```yaml
id: indicators_formulas_0412
kind: formula
scope: 61. Hidden Markov Model (HMM) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Uses a Gaussian Hidden Markov Model (Gaussian HMM) to causally and deterministically estimate and output probabilities of latent market regimes (bullish and bearish regimes, etc.) from log return series within a past rolling window.
  - subject: Characteristics
  - subject: Zero Allocation
    value: Uses a pre-allocated scratchpad (`HmmWorkspace`) to completely eliminate heap allocations inside the rolling loop.
  - subject: Numerical Stability
    value: Continuously applies underflow-prevention scaling (minimum floor \(10^{-250}\)), variance lower bound (\(\ge 10^{-6}\)), M-Step zero occupancy probability guard (retaining parameters when \(\sum\gamma < 10^{-12}\)), and degenerate scaling protection.
  - subject: Strict Causality
    value: Completely eliminates future data reference and outputs only the forward filter probability \(P(S_t = \text{Bull} \mid r_{1:t})\) at the final time step \(t\).
  - subject: Data Integrity
    value: When the window contains \(P \le 10^{-12}\) or non-finite values (NaN/Inf), treats the output for that window as invalid (`null`) to prevent variance distortion from artificial zero-return contamination.
```

### Formulas

```yaml
id: indicators_formulas_0413
kind: formula
scope: 61. Hidden Markov Model (HMM) / 🧮 Formulas
definition:
  items:
  - step: '1.'
    subject: Log Return Computation and Window Validation
    items:
    - value: Validates that all prices in the window \(m \in [1, W]\) satisfy \(P_{t-W+m} > 10^{-12}\) and are finite.
    - value: If any price is invalid, sets \(\text{Output}[t] = \text{null}\) and moves to the next bar.
    - subject: When Valid
      value: \(x_m = \ln\left(\frac{P_{t-W+m}}{P_{t-W+m-1}}\right)\)
  - step: '2.'
    subject: Deterministic Parameter Initialization
    items:
    - value: \(\mu_G = \frac{1}{W}\sum_{m=1}^W x_m, \quad \sigma_G^2 = \max\left(\frac{1}{W}\sum_{m=1}^W (x_m - \mu_G)^2,
        \; 10^{-6}\right)\)
    - subject: Initial Prior Probability
      value: \(\pi_i = \frac{1}{K}\)
    - subject: Initial Transition Matrix
      value: \(a_{ii} = 0.8, \quad a_{ij} = \frac{0.2}{K - 1} \; (i \neq j)\)
    - subject: Initial Mean and Variance
      value: \(\mu_i = \mu_G + \sqrt{\sigma_G^2} \times \left(\frac{2i}{K - 1} - 1\right), \quad \sigma_i^2 = \sigma_G^2\)
  - step: '3.'
    subject: Underflow-Protected Gaussian Emission Probability Density
    items:
    - value: \[ b_j(x_m) = \max\left( \frac{1}{\sqrt{2\pi \sigma_j^2}} \exp\left( -\frac{(x_m - \mu_j)^2}{2\sigma_j^2} \right),
        \; 10^{-250} \right) \]
  - step: '4.'
    subject: Scaled Baum-Welch EM Algorithm
    items:
    - subject: Forward Pass
      value: \(\alpha'_m(j) = \left[\sum_i \hat{\alpha}_{m-1}(i) a_{ij}\right] b_j(x_m)\)
      items:
      - subject: When \(S_m = \sum_j \alpha'_m(j) > 10^{-250}\)
        value: \(c_m = \frac{1}{S_m}, \quad \hat{\alpha}_m(j) = \alpha'_m(j) \cdot c_m\)
      - subject: When \(S_m \le 10^{-250}\) (Degenerate Protection)
        value: \(c_m = 1.0, \quad \hat{\alpha}_m(j) = \frac{1}{K}\)
    - subject: Backward Pass
      value: \(\hat{\beta}_W(i) = c_W, \quad \hat{\beta}_m(i) = c_m \sum_j a_{ij} b_j(x_{m+1}) \hat{\beta}_{m+1}(j)\)
    - subject: E-Step & M-Step
      value: Computes \(\gamma_m(i)\), \(\xi_m(i, j)\).
      items:
      - subject: When \(\sum_{m=1}^W \gamma_m(i) > 10^{-12}\)
        value: \(\hat{\mu}_i = \frac{\sum \gamma_m(i) x_m}{\sum \gamma_m(i)}, \quad \hat{\sigma}_i^2 = \max\left(\frac{\sum
          \gamma_m(i)(x_m - \hat{\mu}_i)^2}{\sum \gamma_m(i)}, \; 10^{-6}\right)\)
      - subject: When \(\sum_{m=1}^W \gamma_m(i) \le 10^{-12}\)
        value: Retains \(\mu_i\) from the previous iteration, \(\sigma_i^2 = \max(\sigma_G^2, 10^{-6})\)
    - subject: Convergence Check
      value: Terminates early when absolute log-likelihood difference \(|\Delta \ln L| = |\ln L^{(iter)} - \ln L^{(iter-1)}| \le \text{Tolerance}\).
  - step: '5.'
    subject: Bullish State Decision and Causal Output
    items:
    - subject: Bullish State Identification (Epsilon \(10^{-12}\) Tie-Break)
      items:
      - value: \[
      - subject: i_{\text{Bull}}
        value: \mu_i > \mu_{\text{Bull}} + 10^{-12} \implies i, \quad |\mu_i - \mu_{\text{Bull}}| \le 10^{-12} \land \sigma_i^2
          < \sigma_{\text{Bull}}^2 - 10^{-12} \implies i
      - value: \]
    - subject: Output Value (Bullish Regime Probability %)
      items:
      - value: \[ \text{Output}[t] = \operatorname{Clamp}\left(\operatorname{Round}\left(\hat{\alpha}_W(i_{\text{Bull}}) \times
          100, \; 4, \; \text{AwayFromZero}\right), \; 0.0000, \; 100.0000\right) \] (Note - `null` when non-finite)
```

---

## Fréchet Distance Oscillator

```yaml
id: indicators_formulas_0414
kind: formula
scope: Fréchet Distance Oscillator
definition:
  items:
  - value: Oscillator indicator based on Discrete Fréchet Distance that measures the geometric bottleneck shape divergence between the most recent price waveform (length \(M = \text{Period}\)) and a past reference waveform (\(\text{Lag}\) bars ago, length \(M\)).
```

### 1. Z-Score Shape Standardization

```yaml
id: indicators_formulas_0415
kind: formula
scope: Fréchet Distance Oscillator / 1. Z-Score Shape Standardization
definition:
  items:
  - value: Computes the average and standard deviation for the most recent window \(W_1 = [t - M + 1 \dots t]\) and lag window \(W_2 = [t - M - \text{Lag} + 1 \dots t - \text{Lag}]\) as follows
      \[ \mu = \frac{1}{M}\sum_{i=0}^{M-1} P_i, \quad \sigma = \sqrt{\max\left(0.0, \; \frac{1}{M}\sum_{i=0}^{M-1} (P_i -
      \mu)^2\right)} \] \[ z_i = \frac{P_i - \mu}{\sigma} \quad (\sigma > 10^{-12}) \]
  - subject: Flat Series Check
    clauses:
    - fact: When \(\sigma_1 \le 10^{-12} \land \sigma_2 \le 10^{-12}\), \(\text{Output}[t] = 0.0\text{m}\).
    - fact: When only one is flat, treated as incomparable and \(\text{Output}[t] = \text{null}\).
```

### 2. Discrete Fréchet Distance Dynamic Programming (DP)

```yaml
id: indicators_formulas_0416
kind: formula
scope: Fréchet Distance Oscillator / 2. Discrete Fréchet Distance Dynamic Programming (DP)
definition:
  items:
  - value: Computes the coupling distance (Leash Length) between 2 standardized series \(P = (p_0, \dots, p_{M-1})\), \(Q = (q_0, \dots, q_{M-1})\) using row-buffer DP - \[ D(0,
      0) = |p_0 - q_0| \] \[ D(i, 0) = \max\left(D(i-1, 0), \; |p_i - q_0|\right) \] \[ D(0, j) = \max\left(D(0, j-1), \;
      |p_0 - q_j|\right) \] \[ D(i, j) = \max\left(\min(D(i-1, j), \; D(i, j-1), \; D(i-1, j-1)), \; |p_i - q_j|\right) \]
  - value: Outputs the final coupling distance \(d_F(P, Q) = D(M-1, M-1)\) as the oscillator value (\(\ge 0.0\)).
```

### 3. Parameters

```yaml
id: indicators_formulas_0417
kind: formula
scope: Fréchet Distance Oscillator / 3. Parameters
definition:
  items:
  - subject: Period
    value: 'Waveform window length (default - 20, range - 3~500)'
  - subject: Lag
    value: 'Comparison past shift width (default - 10, range - 1~500)'
  - subject: PriceSource
    value: 'Extracted price source (default - `Close`)'
```

---

## Singular Spectrum Analysis (SSA)

```yaml
id: indicators_formulas_0418
kind: formula
scope: Singular Spectrum Analysis (SSA)
definition:
  items:
  - value: 'Data-driven filter indicator based on Singular Spectrum Analysis that applies Singular Value Decomposition (SVD) to the local trajectory matrix (Hankel matrix) of a time series to compute a top-$r$ Low-Rank
      Reconstruction series from the principal singular components, extracting it non-repainting with minimum phase lag (UI category - Trend).'
```

### 1. Trajectory Matrix Construction (Hankelization)

```yaml
id: indicators_formulas_0419
kind: formula
scope: Singular Spectrum Analysis (SSA) / 1. Trajectory Matrix Construction (Hankelization)
definition:
  items:
  - value: For the price series $\mathbf{x} = [x_0, x_1, \dots, x_{W-1}]^T$ in the most recent window $W = \text{WindowSize}$, with embedding dimension $L = \text{EmbeddingDimension}$ and column count
      $K = W - L + 1$, generates the Hankel trajectory matrix $\mathbf{X} \in \mathbb{R}^{L \times K}$ - \[ \mathbf{X} = \begin{bmatrix} x_0 & x_1
      & \cdots & x_{K-1} \\ x_1 & x_2 & \cdots & x_K \\ \vdots & \vdots & \ddots & \vdots \\ x_{L-1} & x_L & \cdots & x_{W-1}
      \end{bmatrix}, \quad X_{i, j} = x_{i + j} \quad (0 \le i < L, \; 0 \le j < K) \]
```

### 2. Singular Value Decomposition (SVD) and Principal Component Extraction

```yaml
id: indicators_formulas_0420
kind: formula
scope: Singular Spectrum Analysis (SSA) / 2. Singular Value Decomposition (SVD) and Principal Component Extraction
definition:
  items:
  - value: Applies Reduced SVD (`numpy.linalg.svd(X, full_matrices=False)`) to $\mathbf{X}$ - \[ \mathbf{X} = \mathbf{U} \mathbf{\Sigma}
      \mathbf{V}^T = \sum_{m=0}^{\min(L, K)-1} \sigma_m \mathbf{u}_m \mathbf{v}_m^T, \quad \sigma_0 \ge \sigma_1 \ge \dots
      \ge 0 \]
  - subject: The outer-product reconstruction matrix $\hat{\mathbf{X}}$ using the top $r = \text{NumComponents}$ principal singular components is defined as follows
  - value: \[ \hat{\mathbf{X}} = \sum_{m=0}^{r-1} \sigma_m \mathbf{u}_m \mathbf{v}_m^T \]
```

### 3. Mathematical Equivalence of Causal Trailing Element Extraction and Diagonal Averaging ($O(r)$ Zero Matrix Allocation)

```yaml
id: indicators_formulas_0421
kind: formula
scope: Singular Spectrum Analysis (SSA) / 3. Mathematical Equivalence of Causal Trailing Element Extraction and Diagonal Averaging ($O(r)$ Zero Matrix Allocation)
definition:
  items:
  - value: In standard SSA, reconstructing the time series $\tilde{\mathbf{x}}$ from the reconstruction matrix $\hat{\mathbf{X}}$ is defined by averaging along anti-diagonals (Hankelization / Diagonal
      Averaging) - \[ \tilde{x}_k = \frac{1}{|\mathcal{A}_k|} \sum_{(i, j) \in \mathcal{A}_k} \hat{X}_{i, j}, \quad
      \mathcal{A}_k = \{(i, j) \mid 0 \le i < L, \; 0 \le j < K, \; i+j=k\} \] At the final element $k = W-1$ corresponding to the current point in time (bar $t$), the index set on the anti-diagonal
      $\mathcal{A}_{W-1}$ consists of only the single element $(L-1, K-1)$ because $(L-1) + (K-1) = L + K - 2 = W - 1$ ($|\mathcal{A}_{W-1}| = 1$).
  - subject: Therefore, the final value of diagonal averaging and the bottom-right element match with mathematical exactness
  - value: \[ \text{Output}[t] = \tilde{x}_{W-1} = \hat{X}_{L-1, K-1} = \sum_{m=0}^{r-1} U[L-1, m] \cdot \sigma_m \cdot V^T[m,
      K-1] = \mathbf{u}_{L-1, :r} \cdot \operatorname{diag}(\mathbf{s}[:r]) \cdot \mathbf{v}^T_{:r, K-1} \] Thus, without allocating the full matrix $\hat{\mathbf{X}}
      \in \mathbb{R}^{L \times K}$ on the heap, computes the exact causal SSA output with only 1 $O(r)$ vector inner product operation.
  - subject: Constant Series Degenerate Protection
    value: When the series inside the window is flat ($\max(\mathbf{x}) = \min(\mathbf{x})$), the trajectory matrix has rank 1, so SVD computation is skipped and the latest price $x_{W-1}$ is returned directly.
  - subject: SVD Non-Convergence Protection
    value: 'Returns `null` on numerical instability such as `LinAlgError`.'
  - subject: Type Conversion and Rounding
    clauses:
    - fact: Valid values are rounded using `decimal.Round(val, 8, AwayFromZero)`.
    - fact: Safely returns `null` on non-finite values (NaN/Infinity) and extreme overflow.
```

### 4. Parameters and Price Source

```yaml
id: indicators_formulas_0422
kind: formula
scope: Singular Spectrum Analysis (SSA) / 4. Parameters and Price Source
definition:
  items:
  - subject: WindowSize (W)
    value: 'Rolling analysis window length (default - 64, constraint - $W \ge 4$)'
  - subject: EmbeddingDimension (L)
    value: 'Embedding dimension (default - 20, constraint - $2 \le L \le \lfloor W/2 \rfloor$)'
  - subject: NumComponents (r)
    value: 'Number of principal components adopted (default - 2, constraint - $1 \le r \le \min(L, W-L+1)$)'
  - subject: PriceSource
    value: 'Extracted price source (default - `Close`)'
    items:
    - subject: Close
      value: $P_t = \text{Close}_t$
    - subject: Typical
      value: $P_t = (\text{High}_t + \text{Low}_t + \text{Close}_t) / 3$
    - subject: Weighted
      value: $P_t = (\text{High}_t + \text{Low}_t + 2 \cdot \text{Close}_t) / 4$
    - subject: Median
      value: $P_t = (\text{High}_t + \text{Low}_t) / 2$
```

---

## SSA Residual Volatility Band (SSAResidualBand)

```yaml
id: indicators_formulas_0423
kind: formula
scope: SSA Residual Volatility Band (SSAResidualBand)
definition:
  items:
  - value: 'Nonlinear adaptive volatility band indicator using a trend center line from SSA low-rank reconstruction and the standard deviation (\(\sigma_{\text{res}}\)) of time-series residuals from exact diagonal averaging (Hankelization) (UI category -
      Volatility, overlaid on main chart).'
```

### 1. OLS Detrending and Covariance Eigenvalue Decomposition

```yaml
id: indicators_formulas_0424
kind: formula
scope: SSA Residual Volatility Band (SSAResidualBand) / 1. OLS Detrending and Covariance Eigenvalue Decomposition
definition:
  items:
  - value: Applies OLS linear regression detrending to the price series in the most recent window \(W\) and performs eigenvalue decomposition of the lag covariance matrix \(\mathbf{S} \in \mathbb{R}^{L \times L}\) via the Jacobi method as follows
      \[ \lambda_0 \ge \lambda_1 \ge \dots \ge \lambda_{L-1} \ge 0, \quad \mathbf{u}_m \in \mathbb{R}^L \]
```

### 2. Center Line and Residual Standard Deviation

```yaml
id: indicators_formulas_0425
kind: formula
scope: SSA Residual Volatility Band (SSAResidualBand) / 2. Center Line and Residual Standard Deviation
definition:
  items:
  - subject: Center line (SSA causal endpoint value)
    items:
    - value: \[ q_m = \sum_{i=0}^{L-1} y_{i+K-1} u_m[i], \quad \text{Center}[t] = \sum_{m=0}^{r-1} u_m[L-1] \cdot q_m + (\alpha
        + \beta (W - 1)) \]
  - subject: Residual standard deviation (2 calculation modes)
    items:
    - subject: ExactDiagonalAverage (exact diagonal averaging)
      items:
      - value: \[ \tilde{x}_\tau = \tilde{y}_\tau + \alpha + \beta \tau, \quad \sigma_{\text{res}} = \sqrt{\frac{1}{W} \sum_{\tau=0}^{W-1}
          (x_\tau - \tilde{x}_\tau)^2} \]
    - subject: FastEigenEnergy (fast eigen-energy approximation)
      items:
      - value: \[ \sigma_{\text{res}} = \sqrt{\max\left(0.0, \; \frac{1}{L(W-L+1)} \sum_{m=r}^{L-1} \lambda_m \right)} \]
      - value: Note - Fast is an approximation of Exact. Residual variance estimate using the number of elements $L \times (W-L+1)$ of the trajectory matrix. The empirically measured average log error is approximately 0.066.
  - subject: Output band series
    items:
    - value: \[ \text{Upper}[t] = \text{Center}[t] + M \cdot \sigma_{\text{res}}, \quad \text{Lower}[t] = \text{Center}[t]
        - M \cdot \sigma_{\text{res}} \] \[ \text{BandWidth}[t] = \frac{\text{Upper}[t] - \text{Lower}[t]}{|\text{Center}[t]|}
        \times 100 \quad (|\text{Center}| > 10^{-12}) \]
```

### 3. Parameters

```yaml
id: indicators_formulas_0426
kind: formula
scope: SSA Residual Volatility Band (SSAResidualBand) / 3. Parameters
definition:
  items:
  - subject: WindowSize (W)
    value: 'Rolling analysis window length (default - 64, constraint - $W \ge 4$)'
  - subject: EmbeddingDimension (L)
    value: 'Embedding dimension (default - 20, constraint - $2 \le L \le \lfloor W/2 \rfloor$)'
  - subject: NumComponents (r)
    value: 'Number of adopted principal components (default - 2, constraint - $1 \le r \le \min(L, W-L+1)$)'
  - subject: Multiplier (M)
    value: 'Residual standard deviation multiplier (default - 2.0, range - 0.1~10.0)'
  - subject: SigmaMode
    value: Residual volatility computation method (`ExactDiagonalAverage` [default], `FastEigenEnergy`)
```

---

## SSA Dominant Cycle Extractor (SSACycle)

```yaml
id: indicators_formulas_0427
kind: formula
scope: SSA Dominant Cycle Extractor (SSACycle)
definition:
  items:
  - value: 'Spectral extraction indicator that detects orthogonal near-degenerate eigenvalue pairs (Quadrature Pairs) in the SSA trajectory covariance space, identifies the continuous dominant period (Dominant
      Period) with high precision via discrete Fourier power peak search and log-parabolic sub-bin interpolation (Log-Parabolic Sub-bin Interpolation), and outputs quadrature oscillators (In-Phase, Quadrature, Cycle, Phase) (UI category - Oscillator, sub-window display).'
```

### 1. Quadrature Phase Pair Detection Decision

```yaml
id: indicators_formulas_0428
kind: formula
scope: SSA Dominant Cycle Extractor (SSACycle) / 1. Quadrature Phase Pair Detection Decision
definition:
  items:
  - subject: For adjacent eigenvalue pairs \((m, m+1)\), evaluates the following 3 conditions
  - step: '1.'
    subject: Eigenvalue positivity
    value: \(\lambda_m > 10^{-12}\)
  - step: '2.'
    subject: Degeneracy ratio (Degeneracy Ratio)
    value: \(\frac{\lambda_{m+1}}{\lambda_m} \ge 1.0 - \delta_{\text{pair}}\) (default \(\delta_{\text{pair}} = 0.25\))
  - step: '3.'
    subject: Lag-1 quadrature phase difference inner product
    items:
    - value: \[ \Psi_m = \sum_{j=0}^{L-2} (u_m[j] u_{m+1}[j+1] - u_{m+1}[j] u_m[j+1]), \quad |\Psi_m| \ge 0.05 \] Among candidates, selects the pair with the maximum sum energy
        \(\lambda_m + \lambda_{m+1}\) as \((m^*, m^*+1)\).
```

### 2. Continuous 1D DFT Search for Dominant Period \(T_{\text{dominant}}\) (Sub-bin Parabolic Interpolation)

```yaml
id: indicators_formulas_0429
kind: formula
scope: SSA Dominant Cycle Extractor (SSACycle) / 2. Continuous 1D DFT Search for Dominant Period \(T_{\text{dominant}}\) (Sub-bin Parabolic Interpolation)
definition:
  items:
  - subject: For frequency bin \(k = 1, \dots, \lfloor L/2 \rfloor\), \(\omega_k = \frac{2\pi k}{L}\)
  - value: \[ P(k) = \left( \sum_{j=0}^{L-1} u_{m^*}[j] \cos(\omega_k j) \right)^2 + \left( \sum_{j=0}^{L-1} u_{m^*}[j] \sin(\omega_k
      j) \right)^2 \] \[ k^* = \arg\max_{1 \le k \le \lfloor L/2 \rfloor} P(k) \]
  - subject: 3-point parabolic interpolation near the peak (\(1 \le k^* < \lfloor L/2 \rfloor\))
  - value: \[ \delta k = \operatorname{Clamp}\left( \frac{P(k^*+1) - P(k^*-1)}{2(2 P(k^*) - P(k^*-1) - P(k^*+1) + 10^{-20})},
      \; -0.5, \; 0.5 \right) \] \[ k_{\text{continuous}} = \max(0.5, \; k^* + \delta k), \quad T_{\text{dominant}} = \frac{L}{k_{\text{continuous}}}
      \text{(in bars)} \]
```

### 3. Oscillator Output

```yaml
id: indicators_formulas_0430
kind: formula
scope: SSA Dominant Cycle Extractor (SSACycle) / 3. Oscillator Output
definition:
  items:
  - value: \[ I[t] = u_{m^*}[L-1] \cdot q_{m^*}, \quad Q[t] = u_{m^*+1}[L-1] \cdot q_{m^*+1} \] \[ \text{Cycle}[t] = I[t]
      + Q[t] \] \[ \text{Phase}[t] = \begin{cases} \text{null} & (I[t]^2 + Q[t]^2 \le 10^{-24}) \\ \operatorname{atan2}(Q[t],
      I[t]) \in [-\pi, \pi] & (\text{otherwise}) \end{cases} \]
```

### 4. Parameters

```yaml
id: indicators_formulas_0431
kind: formula
scope: SSA Dominant Cycle Extractor (SSACycle) / 4. Parameters
definition:
  items:
  - subject: WindowSize (W)
    value: 'Rolling analysis window length (default - 64, constraint - $W \ge 4$)'
  - subject: EmbeddingDimension (L)
    value: 'Embedding dimension (default - 20, constraint - $2 \le L \le \lfloor W/2 \rfloor$)'
  - subject: DeltaPair
    value: 'Degeneracy ratio tolerance delta (default - 0.25, range - 0.01~0.50)'
```

---

## SSA Spectral Concentration Entropy (SSAEntropy)

```yaml
id: indicators_formulas_0432
kind: formula
scope: SSA Spectral Concentration Entropy (SSAEntropy)
definition:
  items:
  - value: 'Oscillator indicator that computes normalized Shannon spectral entropy (Normalized Shannon Spectral Entropy) from the eigenvalue spectrum distribution of the SSA covariance matrix and quantifies spectral energy concentration (UI category -
      Oscillator, sub-window display, output range - \([0.0, 1.0]\)).'
```

### 1. Computation of Spectral Probability Distribution

```yaml
id: indicators_formulas_0433
kind: formula
scope: SSA Spectral Concentration Entropy (SSAEntropy) / 1. Computation of Spectral Probability Distribution
definition:
  items:
  - value: For non-negative eigenvalues \(\lambda_0 \ge \lambda_1 \ge \dots \ge \lambda_{L-1} \ge 0\) of covariance matrix \(\mathbf{S}\), the total eigenvalue sum is \(S_\lambda
      = \sum_{j=0}^{L-1} \lambda_j\).
  - subject: When \(S_\lambda \le 10^{-12}\) (constant series)
    value: \(\text{Entropy}[t] = 0.0\)
  - subject: Energy share of each component
    items:
    - value: \[ p_m = \frac{\lambda_m}{S_\lambda} \quad (0 \le m < L), \quad \sum_{m=0}^{L-1} p_m = 1.0 \]
```

### 2. Normalized Spectral Shannon Entropy

```yaml
id: indicators_formulas_0434
kind: formula
scope: SSA Spectral Concentration Entropy (SSAEntropy) / 2. Normalized Spectral Shannon Entropy
definition:
  items:
  - value: \[ H(\mathbf{p}) = -\sum_{m=0}^{L-1} p_m \ln(\max(p_m, 10^{-12})) \] \[ \text{Entropy}[t] = \operatorname{Clamp}\left(
      \frac{H(\mathbf{p})}{\ln L}, \; 0.0, \; 1.0 \right) \]
  - subject: Near 0.0
    value: Energy is concentrated in a few principal components (deterministic trend or clear single harmonic wave).
  - subject: Near 1.0
    value: Energy is evenly distributed across all eigenvalues (random walk or white noise).
```

### 3. Parameters

```yaml
id: indicators_formulas_0435
kind: formula
scope: SSA Spectral Concentration Entropy (SSAEntropy) / 3. Parameters
definition:
  items:
  - subject: WindowSize (W)
    value: 'Rolling window length (default - 64, range - 4~512)'
  - subject: EmbeddingDimension (L)
    value: 'Embedding dimension (default - 20, constraint - \(2 \le L \le \lfloor W/2 \rfloor\))'
  - subject: DetrendMode
    value: Detrending method (`LeastSquaresLinear` [default], `EndpointLinear`, `None`)
```

---

## SSA Forecast Mode: Vector SSA Extrapolation (Subspace Projection)

```yaml
id: indicators_formulas_0436
kind: formula
scope: 'SSA Forecast Mode: Vector SSA Extrapolation (Subspace Projection)'
definition:
  items:
  - value: Iterative state evolution extrapolation mode using the signal subspace orthogonal projection operator \(\mathbf{P} = \mathbf{U}_r
      \mathbf{U}_r^T\), selectable in addition to linear regression extrapolation (Recurrent SSA / LRR) in the SSA drawing object (`SsaProjectionObject`).
  - subject: Usage scope and causality constraint (`L-03`)
    value: 'Vector SSA is available in `SsaProjectionObject` and the bounded SSA mode of `sa_project_price_path`. Fitting over the chosen interval is not a causal value for historical bars inside that interval and remains excluded from backtest indicator eligibility. The indicator side, `CoreSSAIndicator`, uses causal detrending within each rolling window. The two forecast entry points and their divergence behavior are defined in [API_SPECIFICATION.md](API_SPECIFICATION.md#ssaprojectionanalysis).'
```

### 1. State Evolution Step (\(h = 1, \dots, H\))

```yaml
id: indicators_formulas_0437
kind: formula
scope: 'SSA Forecast Mode - Vector SSA Extrapolation (Subspace Projection) / 1. State Evolution Step (\(h = 1, \dots, H\))'
definition:
  items:
  - value: For input observation time series \(x[0 \dots N-1]\) (length \(N\)), sets the most recent \(L\) points of the detrended series \(y[0 \dots N-1]\) as the initial state vector \(\mathbf{Z}_0 = [y_{N-L},
      \dots, y_{N-1}]^T\).
  - subject: At each extrapolation step \(h\), orthogonally projects the current state vector \(\mathbf{Z} \in \mathbb{R}^L\) onto the principal singular subspace
    items:
    - value: \[ \hat{\mathbf{Z}} = \mathbf{P} \mathbf{Z} = \sum_{m=0}^{r-1} (\mathbf{Z} \cdot \mathbf{u}_m) \mathbf{u}_m \]
  - value: Computes the new endpoint forecast point \(y_{\text{next}}\) from the projected vector \(\hat{\mathbf{Z}}\) (precomputed constants \(\nu^2 = \min(0.99999, \sum_{m=0}^{r-1} u_m[L-1]^2)\),
      \(d = 1.0 - \nu^2\)) -
    items:
    - value: \[ y_{\text{next}} = \frac{1}{\max(d, 10^{-4}) + 10^{-6}} \sum_{m=0}^{r-1} u_m[L-1] \left( \sum_{j=0}^{L-2} u_m[j]
        \hat{Z}[j+1] \right) \]
  - value: Shifts and updates the state vector - \(\mathbf{Z}_{h}[j] = \hat{Z}[j+1] \; (0 \le j < L-1), \quad \mathbf{Z}_{h}[L-1] = y_{\text{next}}\).
  - subject: Trend restoration (0-based time \(N-1+h\))
    items:
    - value: \[ \hat{x}_{N-1+h} = y_{\text{next}} + (\alpha + \beta (N - 1 + h)) \]
```

### 2. Uncertainty Diffusion Fan Band (Prediction Confidence Band)

```yaml
id: indicators_formulas_0438
kind: formula
scope: 'SSA Forecast Mode - Vector SSA Extrapolation (Subspace Projection) / 2. Uncertainty Diffusion Fan Band (Prediction Confidence Band)'
definition:
  items:
  - value: Computes the upper and lower lines based on the in-sample residual standard deviation \(\sigma_{\text{res}} = \sqrt{\frac{1}{N}\sum_{i=0}^{N-1} (x_i - \tilde{x}_i)^2}\) and time diffusion multiplier -
      \[ W_h = \sigma_{\text{res}} \times \sqrt{1 + \frac{h}{L}} \times M \] \[ \text{Upper}_h = \hat{x}_{N-1+h} + W_h, \quad
      \text{Lower}_h = \hat{x}_{N-1+h} - W_h \]
```

---

## SSA Reconstructed Separability Score

```yaml
id: indicators_formulas_0439
kind: formula
scope: SSA Reconstructed Separability Score
definition:
  items:
  - value: From the W-correlation matrix \(\mathbf{R}^{(w)} \in [-1, 1]^{r \times r}\), evaluates the correlation separability (Separability Score) between reconstructed components on \([0.0\%, 100.0\%]\) -
      \[ \bar{\rho}_{\text{off}} = \frac{2}{r(r-1)} \sum_{0 \le i < j < r} |\rho_{i,j}^{(w)}| \quad (r \ge 2) \] \[ \text{SeparabilityScore}
      = \begin{cases} 100.0\% & (r \le 1 \text{ - no comparison components, separation loss 0}) \\ \operatorname{Clamp}\left( (1.0 - \bar{\rho}_{\text{off}})
      \times 100.0, \; 0.0, \; 100.0 \right) & (r \ge 2) \end{cases} \]
```

### Decision Grades (Half-Open Interval Definition):

```yaml
id: indicators_formulas_0440
kind: formula
scope: 'SSA Reconstructed Separability Score / Decision Grades (Half-Open Interval Definition):'
definition:
  items:
  - value: '\(\text{Score} \ge 90.0\%\): `Excellent`'
  - value: '\(75.0\% \le \text{Score} < 90.0\%\): `Good`'
  - value: '\(60.0\% \le \text{Score} < 75.0\%\): `Moderate`'
  - value: '\(\text{Score} < 60.0\%\): `Poor`'
```

---

## SSA Squeeze (SSASqueeze)

```yaml
id: indicators_formulas_0441
kind: formula
scope: SSA Squeeze (SSASqueeze)
definition:
  items:
  - value: 'Integrated oscillator indicator that compares the residual standard deviation band width from low-rank reconstruction of rolling Singular Spectrum Analysis (SSA) with prior OLS linear detrending against the True Range smoothed (ATR) channel width to detect volatility contraction (Squeeze) states, and computes causal linear regression momentum over the past
      \(K_{\text{mom}}\) bars of the SSA causal center line series (UI category - Oscillator).'
```

### 1. Squeeze Compression Ratio (Squeeze Ratio)

```yaml
id: indicators_formulas_0442
kind: formula
scope: SSA Squeeze (SSASqueeze) / 1. Squeeze Compression Ratio (Squeeze Ratio)
definition:
  items:
  - value: At each bar \(t\), computes the SSA causal residual standard deviation \(\sigma_{\text{res}}[t]\) on the OLS detrended residual series of the most recent window \(W\) and True Range smoothed \(\text{ATR}_{K}[t]\)
      as follows - \[ \text{BandWidth}_{\text{SSA}}[t] = 2 \cdot M_{\text{SSA}} \cdot \sigma_{\text{res}}[t] \] \[ \text{ChannelWidth}_{\text{ATR}}[t]
      = 2 \cdot M_{\text{ATR}} \cdot \text{ATR}_{K}[t] \] \[ \text{SqueezeRatio}[t] = \frac{\text{BandWidth}_{\text{SSA}}[t]}{\max(\text{ChannelWidth}_{\text{ATR}}[t],
      \max(10^{-12}, |\text{Close}[t]| \times 10^{-6}))} \]
  - subject: Squeeze state decision
    items:
    - value: \[ \text{SqueezeStatus}[t] = \begin{cases} 1.0 & (\text{SqueezeRatio}[t] < \text{SqueezeThreshold}) \quad \text{[Squeeze
        ON / Contraction]} \\ 0.0 & (\text{SqueezeRatio}[t] \ge \text{SqueezeThreshold}) \quad \text{[Squeeze OFF / Expansion]} \end{cases}
        \]
```

### 2. Causal Momentum Histogram

```yaml
id: indicators_formulas_0443
kind: formula
scope: SSA Squeeze (SSASqueeze) / 2. Causal Momentum Histogram
definition:
  items:
  - value: Causal OLS linear regression slope for the past \(K_{\text{mom}}\) bars of the SSA causal center line series \(\mathbf{C} = [\text{Center}[t - K_{\text{mom}} + 1], \dots, \text{Center}[t]]^T\)
      as follows - \[ \text{Slope}_{\text{mom}} = \frac{K_{\text{mom}} \sum_{i=0}^{K_{\text{mom}}-1} i \cdot C[i]
      - \frac{K_{\text{mom}}(K_{\text{mom}}-1)}{2} \sum_{i=0}^{K_{\text{mom}}-1} C[i]}{\frac{K_{\text{mom}}^2(K_{\text{mom}}^2-1)}{12}}
      \] \[ \text{Momentum}[t] = \text{Slope}_{\text{mom}} \times K_{\text{mom}} \]
```

### 3. Parameters

```yaml
id: indicators_formulas_0444
kind: formula
scope: SSA Squeeze (SSASqueeze) / 3. Parameters
definition:
  items:
  - subject: WindowSize (W)
    value: 'Rolling window length (default - 64, range - 4~2048)'
  - subject: EmbeddingDimension (L)
    value: 'Embedding dimension (default - 20, constraint - \(2 \le L \le \lfloor W/2 \rfloor\))'
  - subject: NumComponents (r)
    value: 'Number of adopted principal components (default - 2, constraint - \(1 \le r \le \min(L, W-L+1)\))'
  - subject: SsaMultiplier (M_SSA)
    value: 'SSA residual band multiplier (default - 2.0, range - 0.1~10.0)'
  - subject: AtrPeriod (K_ATR)
    value: 'ATR smoothing period (default - 20, range - 2~100)'
  - subject: AtrMultiplier (M_ATR)
    value: 'ATR channel multiplier (default - 1.5, range - 0.1~10.0)'
  - subject: MomentumPeriod (K_mom)
    value: 'Number of momentum regression bars (default - 12, range - 2~50)'
  - subject: SqueezeThreshold
    value: 'Squeeze decision threshold (default - 1.0, range - 0.1~5.0)'
```

---

## SSA Signal-to-Noise Ratio (SSASNR)

```yaml
id: indicators_formulas_0445
kind: formula
scope: SSA Signal-to-Noise Ratio (SSASNR)
definition:
  items:
  - value: 'Oscillator indicator that computes the ratio of signal subspace eigenvalue energy to noise subspace eigenvalue energy of the SSA covariance matrix \(\mathbf{S}\) after prior OLS linear detrending, and computes S/N ratio in decibel (dB) units with regularization epsilon protection and percentage
      Signal Purity (UI category - Oscillator).'
```

### 1. Signal Energy and Noise Energy

```yaml
id: indicators_formulas_0446
kind: formula
scope: SSA Signal-to-Noise Ratio (SSASNR) / 1. Signal Energy and Noise Energy
definition:
  items:
  - subject: For descending eigenvalues \(\lambda_0 \ge \dots \ge \lambda_{L-1} \ge 0\) of covariance matrix \(\mathbf{S}\) for the OLS detrended series
  - value: \[ S_{\text{signal}}[t] = \sum_{m=0}^{r-1} \max(0.0, \lambda_m), \quad S_{\text{noise}}[t] = \sum_{m=r}^{L-1} \max(0.0,
      \lambda_m), \quad S_{\text{total}}[t] = S_{\text{signal}}[t] + S_{\text{noise}}[t] \]
  - subject: Regularization epsilon
    value: \(\epsilon = \max(10^{-14}, S_{\text{total}}[t] \times 10^{-12})\).
```

### 2. SNR Calculation via Continuous Clamp Formula

```yaml
id: indicators_formulas_0447
kind: formula
scope: SSA Signal-to-Noise Ratio (SSASNR) / 2. SNR Calculation via Continuous Clamp Formula
definition:
  items:
  - value: \[ \text{SNR}_{\text{dB}}[t] = \begin{cases} 0.0 & (S_{\text{total}}[t] \le 10^{-12}) \\ \operatorname{Clamp}\left(
      10 \log_{10}\left( \frac{S_{\text{signal}}[t] + \epsilon}{S_{\text{noise}}[t] + \epsilon} \right), \; -20.0, \; 40.0
      \right) & (\text{otherwise}) \end{cases} \] \[ \text{SignalPurity}[t] = \begin{cases} 0.0 & (S_{\text{total}}[t] \le
      10^{-12}) \\ \operatorname{Clamp}\left( \frac{S_{\text{signal}}[t]}{S_{\text{total}}[t]} \times 100.0, \; 0.0, \; 100.0
      \right) & (\text{otherwise}) \end{cases} \]
```

### 3. Parameters

```yaml
id: indicators_formulas_0448
kind: formula
scope: SSA Signal-to-Noise Ratio (SSASNR) / 3. Parameters
definition:
  items:
  - subject: WindowSize (W)
    value: 'Rolling window length (default - 64, range - 4~2048)'
  - subject: EmbeddingDimension (L)
    value: 'Embedding dimension (default - 20, constraint - \(2 \le L \le \lfloor W/2 \rfloor\))'
  - subject: NumComponents (r)
    value: 'Number of signal components (default - 2, constraint - \(1 \le r \le \min(L, W-L+1)\))'
  - subject: ThresholdHigh
    value: 'High SNR baseline (default - 10.0 dB, range - -20.0~40.0)'
  - subject: ThresholdLow
    value: 'Low SNR baseline (default - 3.0 dB, range - -20.0~40.0)'
```

---

## SSA Structural Anomaly Indicator (SSAAnomaly)

```yaml
id: indicators_formulas_0449
kind: formula
scope: SSA Structural Anomaly Indicator (SSAAnomaly)
definition:
  items:
  - value: 'Oscillator indicator that reconstructs the normal structural component \(\tilde{x}_t\) via singular value decomposition (SSA) over a rolling causal window \(W\), and tracks causal
      Z-score \(Z_t\) using structural residual RMS \(\sigma_{\text{res}}\) with relative scale protection and anomaly states (Bullish / Bearish / Normal) via hysteresis state transitions (UI category - Oscillator).'
```

### 1. Detrending Method (Detrending)

```yaml
id: indicators_formulas_0450
kind: formula
scope: SSA Structural Anomaly Indicator (SSAAnomaly) / 1. Detrending Method (Detrending)
definition:
  items:
  - subject: Separates the trend component \(\hat{y}_t\) from the original series \(x_t\) and generates the residual series \(d_t = x_t - \hat{y}_t\)
  - subject: OLS Linear
    value: \(\hat{y}_t = \alpha + \beta t \quad \left(\beta = \frac{\sum(t - \bar{t})(x_t - \bar{x})}{\sum(t - \bar{t})^2},
      \; \alpha = \bar{x} - \beta\bar{t}\right)\)
  - subject: Endpoint Linear
    value: \(\hat{y}_t = x_0 + \frac{x_{W-1} - x_0}{W - 1} t \quad (W \ge 2)\)
  - subject: None
    value: \(\hat{y}_t = 0\)
```

### 2. Causal Structural Component Reconstruction and Residual RMS

```yaml
id: indicators_formulas_0451
kind: formula
scope: SSA Structural Anomaly Indicator (SSAAnomaly) / 2. Causal Structural Component Reconstruction and Residual RMS
definition:
  items:
  - value: For the past \(W\) bars window \([x_{t-W+1}, \dots, x_t]\) at bar \(t\), reconstructs the causal endpoint structural component \(\tilde{x}_t\) via \(O(r \cdot L)\) dot product
      as follows - \[ e_t^{\text{causal}} = x_t - \tilde{x}_t \]
  - subject: Residual RMS (Root Mean Square) for the past \(W\) bars of the causal residual series \(\{e_j^{\text{causal}}\}_{j=t-W+1}^t\)
  - value: \[ \epsilon_\sigma = \max\left( 10^{-12}, \; \bar{x}_t \times 10^{-6} \right), \quad \sigma_{\text{res}}[t] = \sqrt{\frac{1}{W}
      \sum_{j=t-W+1}^t (e_j^{\text{causal}})^2} \] Note - \(k_{\text{enter}}\) is an empirical residual RMS multiplier and does not guarantee statistical 95% significance of a normal distribution.
```

### 3. Residual Standardized Z-Score (Residual Z-Score)

```yaml
id: indicators_formulas_0452
kind: formula
scope: SSA Structural Anomaly Indicator (SSAAnomaly) / 3. Residual Standardized Z-Score (Residual Z-Score)
definition:
  items:
  - value: \[ Z_t = \begin{cases} 0.0 & (\sigma_{\text{res}}[t] \le \epsilon_\sigma) \\ \operatorname{Clamp}\left( \frac{x_t
      - \tilde{x}_t}{\sigma_{\text{res}}[t]}, \; -100.0, \; 100.0 \right) & (\text{otherwise}) \end{cases} \]
```

### 4. Hysteresis State Transitions

```yaml
id: indicators_formulas_0453
kind: formula
scope: SSA Structural Anomaly Indicator (SSAAnomaly) / 4. Hysteresis State Transitions
definition:
  items:
  - subject: Normal
    value: \(Z_t \ge +k_{\text{enter}} \implies \text{Bullish} (+1)\), \(Z_t \le -k_{\text{enter}} \implies \text{Bearish}
      (-1)\)
  - subject: Bullish
    value: \(Z_t \le -k_{\text{enter}} \implies \text{Bearish} (-1)\) (direct reversal priority), \(Z_t < k_{\text{exit}}\) continues for \(M_{\text{cool}}\)
      bars \(\implies \text{Normal} (0)\)
  - subject: Bearish
    value: \(Z_t \ge +k_{\text{enter}} \implies \text{Bullish} (+1)\) (direct reversal priority), \(Z_t > -k_{\text{exit}}\) continues for \(M_{\text{cool}}\)
      bars \(\implies \text{Normal} (0)\)
```

### 5. Parameters

```yaml
id: indicators_formulas_0454
kind: formula
scope: SSA Structural Anomaly Indicator (SSAAnomaly) / 5. Parameters
definition:
  items:
  - subject: WindowSize (W)
    value: 'Rolling window length (default - 40, range - 4~2048)'
  - subject: EmbeddingDimension (L)
    value: 'Embedding dimension (default - 15, constraint - \(2 \le L \le \lfloor W/2 \rfloor\))'
  - subject: NumComponents (r)
    value: 'Number of structural components (default - 2, constraint - \(1 \le r \le \min(L, W-L+1)\))'
  - subject: AutoRank
    value: 'Automatic estimation of principal component count (default - true, cumulative energy 90%)'
  - subject: EnterThreshold (k_enter)
    value: 'Anomaly entry threshold (default - 2.0, range - 0.1~10.0)'
  - subject: ExitThreshold (k_exit)
    value: 'Anomaly recovery threshold (default - 1.0, range - 0.1~5.0, \(k_{\text{exit}} < k_{\text{enter}}\))'
  - subject: CoolDownPeriod (M_cool)
    value: 'Exit confirmation bar count (Exit Confirmation Bars, default - 3, range - 1~20)'
  - subject: MinDuration
    value: 'Minimum anomaly duration bars (default - 2, range - 1~20)'
  - subject: PriceSource
    value: Input price category (Close, Open, High, Low, Typical, Median, HL2, OHLC4)
```

---

## Hough Trend Strength & Hough Trend Angle

### 📋 Overview

```yaml
id: indicators_formulas_0455
kind: formula
scope: Hough Trend Strength & Hough Trend Angle / 📋 Overview
definition:
  items:
  - subject: Purpose
    clauses:
    - fact: Applies the Hough Transform to fractal pivot point clouds to extract global linear geometric structures.
    - fact: 'Through ordinary least squares (OLS) regression refinement on inlier points, computes trend support and resistance line confidence (strength oscillator - 0~100) and ATR-normalized geometric angle (-90°~+90°).'
```

### 🧮 Calculation Steps

#### 1. Causal Fractal Pivot Extraction (Causal Fractal Pivot)

```yaml
id: indicators_formulas_0456
kind: formula
scope: Hough Trend Strength & Hough Trend Angle / 🧮 Calculation Steps / 1. Causal Fractal Pivot Extraction (Causal Fractal Pivot)
definition:
  items:
  - subject: After extracting local extrema with symmetric left-right width \(w\) (`PivotWindow`), strictly excludes the most recent unconfirmed bars
  - value: \[ \text{Index}_i \le \text{Count} - 1 - w \]
```

#### 2. Coordinate Normalization

```yaml
id: indicators_formulas_0457
kind: formula
scope: Hough Trend Strength & Hough Trend Angle / 🧮 Calculation Steps / 2. Coordinate Normalization
definition:
  items:
  - subject: For MinMax only, normalizes bar index and price into the \([0, 1] \times [0, 1]\) geometric space
  - value: \[ x_i = \frac{\text{Index}_i}{N - 1}, \quad y_i = \begin{cases} 0.5 & (P_{\max} - P_{\min} < 10^{-9}) \\ \frac{P_i
      - P_{\min}}{P_{\max} - P_{\min}} & (\text{otherwise}) \end{cases} \]
  - value: 'For Raw, Relative, Log and ZScore, see [the Hough engine contract](API_SPECIFICATION.md#houghtransformengine--hough-indicators). The MinMax equation is not applied to those modes.'
```

#### 3. Hough Transform Voting (Hough Accumulator Voting)

```yaml
id: indicators_formulas_0458
kind: formula
scope: Hough Trend Strength & Hough Trend Angle / 🧮 Calculation Steps / 3. Hough Transform Voting (Hough Accumulator Voting)
definition:
  items:
  - subject: Polar coordinate line equation
  - value: \[ \rho = x_i \cos\theta + y_i \sin\theta, \quad \theta \in [0, \pi) \] Using a precomputed LUT, votes into accumulator
      \(A[\rho, \theta]\). The fixed rho range \([-\sqrt{2}, \sqrt{2}]\) applies only to MinMax.
```

#### 4. Peak Detection and Non-Maximum Suppression (NMS)

```yaml
id: indicators_formulas_0459
kind: formula
scope: Hough Trend Strength & Hough Trend Angle / 🧮 Calculation Steps / 4. Peak Detection and Non-Maximum Suppression (NMS)
definition:
  items:
  - value: After \(3 \times 3\) local maximum detection, suppresses duplicate peaks within the suppression radius \((\Delta\rho \le 0.08, \Delta\theta \le 10^\circ)\) and extracts top-voted line candidates.
```

#### 5. Inlier Least Squares Refinement (Inlier OLS Refinement)

```yaml
id: indicators_formulas_0460
kind: formula
scope: Hough Trend Strength & Hough Trend Angle / 🧮 Calculation Steps / 5. Inlier Least Squares Refinement (Inlier OLS Refinement)
definition:
  items:
  - clauses:
    - fact: Collects pivot points (Inliers) whose deviation from the detected line is within tolerance band \(d \le 0.15 \times \max(ATR, 0.01)\) (inclusive).
    - fact: When the number of inliers is at least 2 points, applies linear regression to eliminate quantization noise - \[ Slope = \frac{n \sum x_i y_i - \sum x_i \sum y_i}{n \sum x_i^2 - (\sum x_i)^2},
        \quad Span = \max(\text{Index}_i) - \min(\text{Index}_i) \]
```

#### 6. HoughTrendStrength (Trend Strength Oscillator) Formula

```yaml
id: indicators_formulas_0461
kind: formula
scope: Hough Trend Strength & Hough Trend Angle / 🧮 Calculation Steps / 6. HoughTrendStrength (Trend Strength Oscillator) Formula
definition:
  items:
  - subject: Composite score of the saturating utility function of touch count \(S_{\text{touch}}\) and the temporal span ratio \(S_{\text{span}}\)
  - value: \[ S_{\text{touch}} = \operatorname{Clamp}\left(\frac{\text{Touches} - 2}{4}, \; 0.0, \; 1.0\right) \times 100
      \] \[ S_{\text{span}} = \operatorname{Clamp}\left(\frac{Span}{Lookback \times 0.5}, \; 0.1, \; 1.0\right) \] \[ \text{HoughTrendStrength}
      = \operatorname{Round}(S_{\text{touch}} \times S_{\text{span}}, \; 2) \quad [0.0 \sim 100.0] \]
```

#### 7. HoughTrendAngle (Trend Geometric Angle) Formula

```yaml
id: indicators_formulas_0462
kind: formula
scope: Hough Trend Strength & Hough Trend Angle / 🧮 Calculation Steps / 7. HoughTrendAngle (Trend Geometric Angle) Formula
definition:
  items:
  - subject: Derives angle (in degrees) from the ATR-normalized slope
  - value: \[ \text{NormalizedSlope} = \frac{Slope}{ATR} \] \[ \text{HoughTrendAngle} = \begin{cases} \pm 90.0 & (\text{IsVertical}
      \lor \text{NormalizedSlope} = \pm\infty) \\ 0.0 & (\text{NormalizedSlope is NaN}) \\ \operatorname{Round}\left(\operatorname{Clamp}\left(\frac{\arctan(\text{NormalizedSlope})
      \times 180}{\pi}, \; -90.0, \; 90.0\right), \; 2\right) & (\text{otherwise}) \end{cases} \]
```

### 📋 Parameters

```yaml
id: indicators_formulas_0463
kind: formula
scope: Hough Trend Strength & Hough Trend Angle / 📋 Parameters
definition:
  items:
  - subject: Lookback
    value: 'Number of past bars analyzed (default - 100, range - 20~500)'
  - subject: PivotWindow
    value: 'Fractal pivot detection window width (default - 3, range - 1~15)'
  - subject: VoteThreshold
    value: 'Minimum votes for line selection (default - 3, range - 2~20)'
  - subject: MaxLines
    value: 'Maximum number of extracted lines (default - 5, range - 1~10)'
  - subject: Normalization
    value: Coordinate normalization method (MinMax, Log, Relative, ZScore, Raw)
```

---

## 📈 Price

### Overview

```yaml
id: indicators_formulas_0464
kind: formula
scope: 📈 Price / Overview
definition:
  items:
  - value: Overlay indicator that directly extracts a specified price category (15 types total) from candlestick data and draws and screens it as a single line on the main chart.
```

### 📐 Formula Definitions (15 Types)

```yaml
id: indicators_formulas_0465
kind: formula
scope: 📈 Price / 📐 Formula Definitions (15 Types)
definition:
  items:
  - step: '1.'
    subject: Open
    value: Open \( P_t = O_t \)
  - step: '2.'
    subject: High
    value: High \( P_t = H_t \)
  - step: '3.'
    subject: Low
    value: Low \( P_t = L_t \)
  - step: '4.'
    subject: Close
    value: Close \( P_t = C_t \)
  - step: '5.'
    subject: Median
    value: Median \( P_t = \frac{H_t + L_t}{2} \)
  - step: '6.'
    subject: Midpoint
    value: Midpoint \( P_t = \frac{O_t + C_t}{2} \)
  - step: '7.'
    subject: Typical
    value: Typical \( P_t = \frac{H_t + L_t + C_t}{3} \)
  - step: '8.'
    subject: Weighted
    value: Weighted close \( P_t = \frac{H_t + L_t + 2 C_t}{4} \)
  - step: '9.'
    subject: Average
    value: 4-price average \( P_t = \frac{O_t + H_t + L_t + C_t}{4} \)
  - step: '10.'
    subject: Heikin-Ashi Close
    value: Heikin Ashi close
    items:
    - value: \[ HA\_Close_t = \frac{O_t + H_t + L_t + C_t}{4} \]
  - step: '11.'
    subject: Heikin-Ashi Open
    value: Heikin Ashi open
    items:
    - value: \[ HA\_Open_t = \begin{cases} \frac{O_0 + C_0}{2} & (t = 0) \\ \frac{HA\_Open_{t-1} + HA\_Close_{t-1}}{2} & (t
        > 0) \end{cases} \]
  - step: '12.'
    subject: Heikin-Ashi High
    value: Heikin Ashi high
    items:
    - value: \[ HA\_High_t = \max(H_t, HA\_Open_t, HA\_Close_t) \]
  - step: '13.'
    subject: Heikin-Ashi Low
    value: Heikin Ashi low
    items:
    - value: \[ HA\_Low_t = \min(L_t, HA\_Open_t, HA\_Close_t) \]
  - step: '14.'
    subject: True High
    value: True high
    items:
    - value: \[ TH_t = \begin{cases} H_0 & (t = 0) \\ \max(H_t, C_{t-1}) & (t > 0) \end{cases} \]
  - step: '15.'
    subject: True Low
    value: True low
    items:
    - value: \[ TL_t = \begin{cases} L_0 & (t = 0) \\ \min(L_t, C_{t-1}) & (t > 0) \end{cases} \]
```

### 📋 Parameters

```yaml
id: indicators_formulas_0466
kind: formula
scope: 📈 Price / 📋 Parameters
definition:
  items:
  - subject: PriceSource
    value: 'Target stock price data category (`PriceType` enum, default - `Close`)'
```

---

## VIDYA (Variable Index Dynamic Average)

```yaml
id: indicators_formulas_0467
kind: formula
scope: VIDYA (Variable Index Dynamic Average)
definition:
  items:
  - clauses:
    - fact: CMO-based adaptive moving average formulated in *The New Technical Trader* (1994/1995) by Tushar Chande (distinguished from the 1992 standard deviation ratio version).
    - fact: Dynamically scales the EMA smoothing coefficient using the absolute value $|CMO_t|$ of the Chande Momentum Oscillator (CMO), tracking at up to standard EMA speed during strong unidirectional trends while driving the smoothing coefficient toward 0 in directionless ranging and noisy markets to strongly suppress tracking of short-term fluctuations and noise.
```

### Formulas

```yaml
id: indicators_formulas_0468
kind: formula
scope: VIDYA (Variable Index Dynamic Average) / 📐 Formulas
definition:
  items:
  - step: '1.'
    subject: Price difference and upward/downward separation
    items:
    - value: \[ D_t = P_t - P_{t-1} \quad (t \ge 1) \] \[ Up_t = \max(D_t, 0), \quad Dn_t = \max(-D_t, 0) \]
  - step: '2.'
    subject: Rolling sum over period $M$
    items:
    - value: \[ UpSum_t = \sum_{k=0}^{M-1} Up_{t-k}, \quad DnSum_t = \sum_{k=0}^{M-1} Dn_{t-k} \]
  - step: '3.'
    subject: Computation of CMO (ratio representation)
    items:
    - clauses:
      - fact: This implementation directly uses the ratio in $[-1.0, 1.0]$ obtained by dividing the original percentage ($-100 \sim +100$) by 100 (mathematically completely equivalent).
      - fact: \[ CMO_t = \begin{cases} \frac{UpSum_t - DnSum_t}{UpSum_t + DnSum_t} & (UpSum_t + DnSum_t > 0) \\[6pt] 0 & (UpSum_t
          + DnSum_t = 0) \end{cases} \]
    - subject: Note - Rationale for preventing division by zero
      value: When there is no price change at all over the past $M$ periods, no directional momentum exists, so $\alpha_t = 0$, and maintaining the previous bar value ($VIDYA_t = VIDYA_{t-1}$) is both mathematically and intuitively consistent.
  - step: '4.'
    subject: Computation of dynamic smoothing coefficient $\alpha_t$
    items:
    - value: \[ K = \frac{2}{N + 1}, \quad \alpha_t = K \times |CMO_t| \quad (0.0 \le \alpha_t \le K \le 1.0) \]
  - step: '5.'
    subject: Warm-up boundary and VIDYA recursive calculation
    items:
    - subject: $0 \le t < M$
      value: 'Outputs `null`.'
    - subject: $t = M - 1$ (upon reaching $M$ valid data points)
      value: Retains the simple average (SMA) of the first $M$ bars of the applied price series (`PriceSource`) as an internal seed value (screen output is `null`) -
      items:
      - value: \[ VIDYA_{M-1} = \frac{1}{M} \sum_{k=0}^{M-1} P_k \]
    - subject: From $t \ge M$ (upon reaching $M+1$ valid data points, when $M$ differences are available) onward, outputs calculated values via the recursive formula
      items:
      - value: \[ VIDYA_t = \alpha_t \times P_t + (1 - \alpha_t) \times VIDYA_{t-1} \quad (t \ge M) \]
```

### 📋 Parameters

```yaml
id: indicators_formulas_0469
kind: formula
scope: VIDYA (Variable Index Dynamic Average) / 📋 Parameters
definition:
  items:
  - subject: '**SmoothPeriod** ($N$)'
    value: 'Calculation period of the base EMA smoothing coefficient (default - 9, internal range - 1~10000, practical recommendation - 2~500)'
  - subject: '**CmoPeriod** ($M$)'
    value: 'CMO momentum measurement period (default - 9, internal range - 1~10000, practical recommendation - 2~500)'
  - subject: PriceSource
    value: 'Applied price (default - `Close`)'
```

---

## Rolling VWAP (Rolling Volume Weighted Average Price)

```yaml
id: indicators_formulas_0470
kind: formula
scope: Rolling VWAP (Rolling Volume Weighted Average Price)
definition:
  items:
  - clauses:
    - fact: Indicator that computes the volume-weighted average price over a rolling window of the past $N$ periods (bars).
    - fact: Unlike cumulative VWAP (full period or intraday session) and Anchored VWAP (specified starting point), having a fixed lookback window (finite memory) accurately tracks medium-to-long-term swings and the most recent supply-demand equilibrium price.
```

### 📐 Mathematical Model and Definitions

```yaml
id: indicators_formulas_0471
kind: formula
scope: Rolling VWAP (Rolling Volume Weighted Average Price) / 📐 Mathematical Model and Definitions
definition:
  items:
  - step: '1.'
    subject: Basic formula
    items:
    - subject: For bar index $t \ge N - 1$
    - value: \[ \text{Rolling VWAP}_t = \frac{\sum_{i=0}^{N-1} (P_{t-i} \times V_{t-i})}{\sum_{i=0}^{N-1} V_{t-i}} \]
    - subject: $N$
      clauses:
      - fact: Lookback period (number of bars).
      - fact: 'Default - 20.'
    - subject: $P_{t-i}$
      clauses:
      - fact: Applied price (`PriceSource`).
      - fact: 'Default - `Typical` ($(High + Low + Close) / 3$).'
    - subject: $V_{t-i}$
      clauses:
      - fact: Trading volume (volume) of each bar.
      - fact: Negative volume is clamped to $0$ for robustness protection ($V < 0 \implies V = 0$).
  - step: '2.'
    subject: 'Definition scheme of applied price (PriceType) (SSoT - `PriceDataHelper.cs`)'
```

| PriceType | Definition Formula | Description |
|:---|:---|:---|
| `Close` | $C$ | Close |
| `Open` | $O$ | Open |
| `High` | $H$ | High |
| `Low` | $L$ | Low |
| `Median` | $(H + L) / 2$ | Median price |
| `Typical` | $(H + L + C) / 3$ | Typical price (Rolling VWAP default) |
| `Weighted` | $(H + L + 2C) / 4$ | Weighted close price |
| `Average` | $(O + H + L + C) / 4$ | 4-price average |
| `Midpoint` | $(O + C) / 2$ | Body midpoint price |
| `TrueHigh` | $\max(H_t, C_{t-1})$ | True high |
| `TrueLow` | $\min(L_t, C_{t-1})$ | True low |

```yaml
id: indicators_formulas_0472
kind: formula
scope: Rolling VWAP (Rolling Volume Weighted Average Price) / 📐 Mathematical Model and Definitions
definition:
  items:
  - step: '3.'
    subject: Boundary conditions and singularity protection
    items:
    - subject: Warm-up period
      clauses:
      - fact: Outputs `null` for $0 \le t < N - 1$.
      - fact: Complies with fixed semantics as a StockAnalyzer shared invariant.
    - subject: Division by zero prevention
      value: When the volume sum inside the window is $\sum V = 0$, outputs `null` (skipped as missing during chart drawing to prevent price scale distortion).
    - subject: Clamping of negative volume
      value: To protect against outliers and data inconsistencies, aggregates $V < 0$ as $0$.
    - subject: Missing value protection
      value: If even 1 `null` price exists inside the window, outputs `null` to prevent distortion of an unconfirmed weighted average.
    - subject: $N = 1$ identity
      value: When $N = 1$, $\text{Rolling VWAP}_t = P_t$ holds for all valid volume bars.
  - step: '4.'
    subject: Complexity, numerical soundness, and algorithm
    items:
    - value: Achieves $O(T)$ time complexity for total series length $T$ via $O(1)$ sliding-window incremental updates.
    - value: Eliminates rounding errors inherent to binary floating point (`double`) using 128-bit `decimal` arithmetic dedicated to financial calculations.
    - clauses:
      - fact: Retains complete calculation reproducibility for non-repeating decimals (such as `Close`).
      - fact: Even for repeating decimals (such as division by 3 in `Typical`), performs exact $O(N)$ re-summation (Re-summation) every 1,000 bars to completely eliminate cumulative cancellation error.
    - value: Completely eliminates heap array allocations inside the calculation loop (ZeroAllocation).
```

### 📋 Parameters

```yaml
id: indicators_formulas_0473
kind: formula
scope: Rolling VWAP (Rolling Volume Weighted Average Price) / 📋 Parameters
definition:
  items:
  - subject: '**Period** ($N$)'
    value: 'Rolling calculation period (default - 20, range - 1~10000)'
  - subject: PriceSource
    value: 'Applied price (default - `Typical`)'
```

---

## Polar Coordinate Transform Decomposition

### 📋 Overview

```yaml
id: indicators_formulas_0474
kind: formula
scope: Polar Coordinate Transform Decomposition / 📋 Overview
definition:
  items:
  - subject: Purpose
    clauses:
    - fact: A shared engine that constructs the analytic signal of a price series with the Ehlers Canonical Homodyne Discriminator (`HilbertDecompositionEngine`, IIR recursive, causal, ZeroAllocation) and transforms/decomposes Cartesian coordinates
        $(I, Q)$ into polar coordinates $(\text{amplitude } r, \text{phase } \theta)$.
    - fact: Targets only a single analytic signal (multi-band and multi-component decomposition are out of scope).
    - fact: Implemented as a façade that reuses the existing `HilbertDecompositionEngine` / `HilbertSampleResult` without modifying them at all.
```

### 🧮 Calculation Procedure

#### 1. Analytic Signal Construction (Cartesian Form)

```yaml
id: indicators_formulas_0475
kind: formula
scope: Polar Coordinate Transform Decomposition / 🧮 Calculation Procedure / 1. Analytic Signal Construction (Cartesian Form)
definition:
  items:
  - clauses:
    - fact: 'Obtains EMA-smoothed In-Phase $I_t$ (= $I2$) and Quadrature $Q_t$ (= $Q2$) via `HilbertDecompositionEngine.Decompose`.'
    - fact: The signature, input data, return value, and processing flow of the existing function are unchanged.
```

#### 2. Cartesian → Polar Coordinate Transform

```yaml
id: indicators_formulas_0476
kind: formula
scope: Polar Coordinate Transform Decomposition / 🧮 Calculation Procedure / 2. Cartesian → Polar Coordinate Transform
definition:
  items:
  - value: \[ r_t = \sqrt{I_t^2 + Q_t^2} \quad [\text{price-native}] \] \[ \theta_t = \operatorname{atan2}(-Q_t, \; I_t) \in
      (-\pi, \pi] \quad (\text{Ehlers sign convention}) \] \[ \theta^{\circ}_t = \left( \left( \frac{\theta_t \cdot 180}{\pi} \bmod 360
      \right) + 360 \right) \bmod 360 \in [0, 360) \] \[ \hat{I}_t = \operatorname{clamp}(I_t / r_t, -1, 1), \quad \hat{Q}_t
      = \operatorname{clamp}(Q_t / r_t, -1, 1) \quad (r_t < 10^{-10} \text{ gives } 0) \]
```

##### Rationale for Sign Convention $-Q_t$ (Important)

```yaml
id: indicators_formulas_0477
kind: formula
scope: Polar Coordinate Transform Decomposition / 🧮 Calculation Procedure / 2. Cartesian → Polar Coordinate Transform / Rationale for Sign Convention $-Q_t$ (Important)
definition:
  items:
  - clauses:
    - fact: Phase is defined as the argument of the analytic signal.
    - fact: Because the Ehlers Canonical Homodyne Discriminator takes the analytic signal as $z_t = I_t - jQ_t$, \[ \theta_t = \arg(z_t) = \operatorname{atan2}(\operatorname{Im}
        z_t, \; \operatorname{Re} z_t) = \operatorname{atan2}(-Q_t, \; I_t) \] Thus, $-Q_t$ is not an arbitrary implementer choice, but follows from the definition of the analytic signal.
    - fact: Inverting the imaginary part aligns the instantaneous phase with the "advancing direction (increasing over time)".
    - fact: This matches the sign of Homodyne frequency extraction in the same engine (the orientation that obtains $\Delta\phi > 0$ from the complex correlation $\operatorname{Im}(z_t \bar{z}_{t-1})$).
    - fact: Note that the rotation direction is opposite to the phase $\operatorname{atan2}(Q, I)$ of the standard analytic signal definition $z = I + jQ$.
  - clauses:
    - fact: This value $\theta_t$ is a **verbatim pass-through** from `HilbertDecompositionEngine.Decompose` (`Math.Atan2(-(double)q2, (double)i2)`), and `PolarCoordinateDecompositionEngine`
        does not recompute the phase (it only adds normalization to $[0, 360)$).
    - fact: Therefore, the Single Source of Truth for the sign convention resides in `HilbertDecompositionEngine`, and the Polar layer must not change it.
```

#### 3. Amplitude Normalization (Ratio)

```yaml
id: indicators_formulas_0478
kind: formula
scope: Polar Coordinate Transform Decomposition / 🧮 Calculation Procedure / 3. Amplitude Normalization (Ratio)
definition:
  items:
  - clauses:
    - fact: '`CorePolarAmplitudeRatioIndicator` combines the price-native amplitude $r_t$ returned by the ATR-independent `PolarCoordinateDecompositionEngine`
        with the ATR obtained from `CoreAtrIndicator` at the indicator layer to compute the following formula.'
    - fact: \[ \text{AmplitudeRatio}_t = \frac{r_t}{\text{ATR}_L(t)} \] $\text{ATR}_L$ is the Average True Range of period $L$ ($L$ default
        14).
    - fact: 'Returns `null` when the `CoreAtrIndicator` value is not yet established or $\text{ATR}_L(t) \le \varepsilon$.'
    - fact: Bars during warm-up or with `IsValid == false` are also `null` in the public indicator series.
    - fact: Using ATR as the denominator normalizes by the true range including price gaps, providing a cross-sectional comparison basis that absorbs price-level differences across symbols.
  - clauses:
    - fact: $\varepsilon = $ `CorePolarAmplitudeRatioIndicator.AmplitudeRatioEpsilon` $= 10^{-10}$ (`decimal`, price-native) is a division-by-zero floor, not a signal threshold.
    - fact: Because real stock price ATR is several orders of magnitude larger, this does not trigger on normal bars, and the guard $\text{ATR}_L(t) > \varepsilon$ effectively means $> 0$.
    - fact: Because $I, Q, r, \text{Period}, \text{ATR}$ are all `decimal` and cannot represent NaN / Infinity, the guard on them is a value check ($> 0$
        / $\ge$ threshold) rather than a finiteness check.
    - fact: '`double` NaN appears only in $\omega_t$ / $\omega_{\phi,t}$ / $\varepsilon_{\omega,t}$ derived from trigonometric functions.'
```

#### 4. Phase-Derived Decomposition Products

```yaml
id: indicators_formulas_0479
kind: formula
scope: Polar Coordinate Transform Decomposition / 🧮 Calculation Procedure / 4. Phase-Derived Decomposition Products
definition:
  items:
  - clauses:
    - fact: \[ \Phi^{\circ}_t = \Phi^{\circ}_{t-1} + \operatorname{wrap}(\theta_t - \theta_{t-1}) \cdot \frac{180}{\pi} \quad
        (\text{unwrapped phase, degrees; field name } \texttt{UnwrappedPhaseDegrees}) \] The unwrapping procedure is identical to Hilbert Transform section step 9 (crossing $\pm\pi$ by $d\phi$
        shifts offset by $\mp 2\pi$).
    - fact: $\texttt{UnwrappedPhaseDegrees}$ is a verbatim pass-through from `HilbertSampleResult.UnwrappedPhaseDeg` and the Polar layer does not recompute it.
    - fact: \[ \Delta\Phi_t = \Phi^{\circ}_t - \Phi^{\circ}_{t-1} \quad (t \ge 1), \qquad \Delta\Phi_0 = 0 \quad (\text{field name
        } \texttt{PhaseDeltaDeg}, \text{ degrees}) \] That is, $\Delta\Phi_t$ is the **bar-to-bar difference of unwrapped phase (degrees)**, and is 0 on the first bar.
    - fact: Note that this is the difference of $\Phi^{\circ}_t$ rather than raw $\theta_t$ (crossing $\pm 180^\circ$ yields a small value such as $+2^\circ$ instead of $-358^\circ$).
    - fact: \[ \omega_t = \frac{2\pi}{L_{\text{inst}}(t)} \quad [\text{rad/bar}] \quad (\text{field name } \texttt{CycleAngularFrequency})
        \] $L_{\text{inst}}$ is the instantaneous period derived from the Homodyne Discriminator (frequency extraction from complex correlation.
    - fact: Because it does not use differences of absolute phase angles, wrap-around discontinuities across $\pm 180^\circ$ cannot occur in principle).
    - fact: $\omega_t$ is the **period-derived angular velocity** and is distinguished from the phase-difference angular velocity obtained from unwrapped phase difference $\Delta\Phi_t$ (the two coincide only when the cycle is stationary).
    - fact: When $L_{\text{inst}}(t) \le 0$, $\omega_t = $ `NaN`.
    - fact: \[ \omega_{\phi,t} = \Delta\Phi_t \cdot \frac{\pi}{180} \quad [\text{rad/bar}] \quad (\text{field name } \texttt{PhaseAngularVelocity})
        \] \[ \varepsilon_{\omega,t} = \left| \omega_t - \omega_{\phi,t} \right| \quad [\text{rad/bar}] \quad (\text{field name
        } \texttt{PhaseFrequencyError}, \; \omega_t \text{ or } \omega_{\phi,t} \text{ is non-finite yields NaN}) \] $\omega_{\phi,t}$
        is the measured time derivative of the unwrapped phase (deg→rad/bar conversion of $\Delta\Phi_t$.
    - fact: 'It is a verbatim pass-through from `HilbertSampleResult.PhaseDeltaDeg` and the Polar layer does not recompute it).'
    - fact: Contains noise from $\operatorname{atan2}$ differencing and can take negative values or spikes under phase noise.
    - fact: $\varepsilon_{\omega,t}$ is a diagnostic quantity representing the discrepancy between period-derived angular velocity and measured phase progression, near 0 when the dominant cycle is stationary, and increasing during **regime shifts, micro-amplitudes, $I/Q$ noise, Hilbert warm-up transients, and cycle estimate jitter** (not a validity flag).
    - fact: \[ L_{\text{inst}}(t) \; [\text{bars}] \quad (\text{field name } \texttt{InstantaneousPeriod}; \; \text{rate-limited raw value},
        \; [\text{MinPeriod}, \text{MaxPeriod}] \text{ clamp} + \text{DeltaLimit step upper limit}) \] \[ L_{\text{dom}}(t) \; [\text{bars}]
        \quad (\text{field name } \texttt{DominantCyclePeriod}; \; L_{\text{inst}} \text{ two-stage exponentially smoothed version}) \] $L_{\text{inst}}$ and $L_{\text{dom}}$
        are not duplicates — the former is the rate-limited raw cycle estimate, and the latter is the dominant cycle smoothed with a two-stage EMA.
    - fact: \[ \sigma_\phi(t) = \text{most recent StabilityWindow bars phase difference } \Delta\Phi \text{ (degrees) population standard deviation} \quad (\text{field name } \texttt{PhaseStability})
        \]
```

##### How to Use Each Quantity (Usage Guide)
| Quantity | Field | Usage |
|---|---|---|
| $L_{\text{inst}}(t)$ / $L_{\text{dom}}(t)$ | `InstantaneousPeriod` / `DominantCyclePeriod` | Cycle estimate (raw value / smoothed value) |
| $\omega_t$ | `CycleAngularFrequency` | Input to cycle-rate prediction filters (no wrap-around discontinuities) |
| $\omega_{\phi,t}$ | `PhaseAngularVelocity` | Measured phase progression itself (raw progression rate including noise) |
| $\varepsilon_{\omega,t}$ | `PhaseFrequencyError` | Consistency diagnostic between period-derived rate and measured phase progression (confidence monitor) |

```yaml
id: indicators_formulas_0480
kind: formula
scope: Polar Coordinate Transform Decomposition / 🧮 Calculation Procedure / 4. Phase-Derived Decomposition Products / How to Use Each Quantity (Usage Guide)
definition:
  items:
  - value: 'Because the `PolarCycleAngularFrequency` sub-panel auto-ranges the 3 rad/bar series ($\omega_t$ / $\omega_{\phi,t}$ / $\varepsilon_{\omega,t}$) together, the scale of Main ($\omega_t$) can
      visually compress $\varepsilon_{\omega,t}$.'
```

#### 5. Output Units and Types

```yaml
id: indicators_formulas_0481
kind: formula
scope: Polar Coordinate Transform Decomposition / 🧮 Calculation Procedure / 5. Output Units and Types
definition:
  items:
  - subject: Engine amplitude
    clauses:
    - fact: '**price-native** envelope $r_t$.'
    - fact: 'Public value of `CorePolarAmplitudeRatioIndicator` - **ratio** (ATR-normalized and dimensionless).'
  - subject: Phase
    clauses:
    - fact: '**degrees $[0, 360)$** (eliminates negative values for circular monotonicity and stabilizes boundary checks).'
    - fact: Raw radians $(-\pi, \pi]$ are also retained.
  - subject: Cycle
    value: '**bars** (timeframe-independent).'
  - subject: Type boundaries
    clauses:
    - fact: Price-native carriers ($I, Q, r, \text{Power}$) are `decimal`.
    - fact: Trigonometric functions, angular velocities, unwrapped phase, and stability are internally `double`.
```

### 📋 Parameters

```yaml
id: indicators_formulas_0482
kind: formula
scope: Polar Coordinate Transform Decomposition / 📋 Parameters
definition:
  items:
  - subject: 'Reuses `HilbertDecompositionParameters` (no new class created)'
  - subject: DefaultPeriod
    value: '14 / **MinPeriod**: 6 / **MaxPeriod**: 50'
  - subject: SmoothBeta
    value: '0.1 / **DeltaLimit**: 3.0 / **WarmupBars**: 50'
  - subject: StabilityWindow
    value: '10 / **StabilityThresholdDegrees**: 15.0'
  - subject: MicroAmplitudeThreshold
    value: '$10^{-10}$ (`decimal`, price-native — same scale as input price and amplitude $r_t$) / **DetrendMode** - `FirDetrender`'
    items:
    - clauses:
      - fact: 'A field on `HilbertDecompositionParameters` that callers can override.'
      - fact: Gates only $\texttt{IsPhaseValid}$ and does not affect $\texttt{IsAmplitudeValid}$.
      - fact: When $r_t <$ this value, the phase is latched to the previous bar by the $\operatorname{atan2}(0,0)$ guard.
  - subject: MinimumCyclePeriod
    clauses:
    - fact: 2 (bars, effective Nyquist lower limit).
    - fact: 'A field on `HilbertDecompositionParameters` with validation range $2 \le \text{MinimumCyclePeriod} \le \text{MaxPeriod}$.'
    - fact: 'Gates only `IsFrequencyValid` and is not referenced by `HilbertDecompositionEngine` itself.'
  - value: '**ATR series** (period $L$, default 14) is obtained by `CorePolarAmplitudeRatioIndicator` from `CoreAtrIndicator` and is not passed to the Polar engine.'
```

### Boundary Conditions and Singularity Protection

```yaml
id: indicators_formulas_0483
kind: formula
scope: Polar Coordinate Transform Decomposition / Boundary Conditions and Singularity Protection
definition:
  items:
  - clauses:
    - fact: Empty input → empty result.
    - fact: Single element → 1 warm-up row (`IsWarmup = true`, `IsValid = false`).
  - subject: Warm-up period ($t < \text{WarmupBars}$)
    value: Numeric values propagate, but `IsWarmup` / `IsValid` flags signal invalidity (converted to `null` at the display layer).
  - value: No future bar lookahead (causal), ascending time order retained.
  - clauses:
    - fact: '`CorePolarAmplitudeRatioIndicator.AmplitudeRatioEpsilon` = $10^{-10}$ (`decimal`, price-native).'
    - fact: An ATR division-by-zero floor, not a signal threshold (see §3).
    - fact: Changing the value does not alter the meaning of the ratio.
```

#### Split Validity Flags

```yaml
id: indicators_formulas_0484
kind: formula
scope: Polar Coordinate Transform Decomposition / Boundary Conditions and Singularity Protection / Split Validity Flags
definition:
  items:
  - clauses:
    - fact: Adds 4 flags that check validity per component.
    - fact: '`IsValid` is a computed property returning `IsPhaseValid` (not a stored field.'
    - fact: Name retained for backward compatibility), and `IsWarmup` is a pass-through and unchanged.
  - value: $\texttt{IsAmplitudeValid} = \lnot\,\texttt{IsWarmup}$ — post-warm-up amplitude and power are always valid observations (micro-amplitude is a valid low-energy observation of "no cycle", not invalid).
  - clauses:
    - fact: $\texttt{IsPhaseValid} = \lnot\,\texttt{IsWarmup} \;\land\; r_t \ge \text{MicroAmplitudeThreshold}$ — invalid when less than the threshold because phase is latched to the previous bar value ($\operatorname{atan2}(0,0)$
        guard).
    - fact: 'Definitionally identical to `IsValid` of `HilbertDecompositionEngine` ($\lnot\,\texttt{IsWarmup} \land r_t \ge \text{MicroAmplitudeThreshold}$), so always
        $\texttt{IsValid} = \texttt{IsPhaseValid}$.'
  - clauses:
    - fact: $\texttt{IsCycleFrequencyValid} = \texttt{IsPhaseValid} \;\land\; L_{\text{inst}}(t) > 0$ — true regardless of trend mode whenever cycle angular frequency
        $\omega_t$ is finite ($L_{\text{inst}}(t) > 0$ is equivalent to $\omega_t$ being finite).
    - fact: Intended for callers that also want to display periods during trend-mode intervals.
    - fact: Does not apply the effective Nyquist lower limit.
  - clauses:
    - fact: $\texttt{IsFrequencyValid} = \texttt{IsCycleFrequencyValid} \;\land\; \lnot\,\texttt{TrendMode} \;\land\; L_{\text{inst}}(t)
        \ge \text{MinimumCyclePeriod}$ — true only when a real cycle exists (the Homodyne Discriminator is not pinning the cycle near $\text{MaxPeriod}$ in trend mode) and the cycle is greater than or equal to the effective Nyquist lower limit
        `MinimumCyclePeriod` (default 2 bars).
    - fact: '`TrendMode` is read from `HilbertSampleResult` (this engine has no decision formula).'
    - fact: With default parameters, $L_{\text{inst}}(t) \ge \text{MinPeriod} \ge 2 = \text{MinimumCyclePeriod}$ always holds, so this lower bound does not trigger unless `MinimumCyclePeriod`
        is set greater than `MinPeriod`.
```

---

## Autocorrelation

### 📋 Overview

```yaml
id: indicators_formulas_0485
kind: formula
scope: Autocorrelation / 📋 Overview
definition:
  items:
  - subject: Purpose
    clauses:
    - fact: Computes the Pearson product-moment correlation coefficient over a rolling interval defined by a specified past window (WindowSize = $W$) and delay lag (Lag = $k$), quantifying waveform self-similarity and oscillation cycles.
    - fact: Also extracts the dominant cycle from the lag with maximum correlation and supplies it as a dynamic period (Adaptive Driver) series.
```

### Formulas

```yaml
id: indicators_formulas_0486
kind: formula
scope: Autocorrelation / 🧮 Formulas
definition:
  items:
  - subject: 1. Rolling Pearson autocorrelation coefficient ($R_t(k)$)
  - subject: For the current window $u_j = X_{t - W + 1 + j}$ and delayed window $v_j = X_{t - k - W + 1 + j}$ ($j = 0, \dots, W-1$)
```

[indicators_formulas_resource_153](formula_code_reference_policy.md#indicators_formulas_resource_153)
[indicators_formulas_resource_154](formula_code_reference_policy.md#indicators_formulas_resource_154)

```yaml
id: indicators_formulas_0487
kind: formula
scope: Autocorrelation / 🧮 Formulas
definition:
  items:
  - subject: Output range
    value: $[-1.0, +1.0]$
  - subject: Zero-variance protection
    value: Returns `null` as non-computable when the denominator $\le 10^{-20}$ (when price is flat).
  - subject: Calculation mode
    items:
    - subject: PriceLevel
      value: Raw price series (visualizes waveform shape persistence).
    - subject: LogReturn
      clauses:
      - fact: $r_t = \ln(P_t / P_{t-1})$ (removes trend and extracts pure swing cycles.
      - fact: Recommended for cycle detection).
  - subject: 2. Dominant cycle extraction (automatic search mode when Lag = 0)
  - subject: Searches the range $k \in [\text{MinLag}, \text{MaxLag}]$ for the lag candidate set $C_t$ satisfying the following local maximum (Peak) and prominence conditions
```

[indicators_formulas_resource_155](formula_code_reference_policy.md#indicators_formulas_resource_155)

```yaml
id: indicators_formulas_0488
kind: formula
scope: Autocorrelation / 🧮 Formulas
definition:
  items:
  - subject: MaxCorrelation
    value: $k_t^* = \arg\max_{k \in C_t} R_t(k)$
  - subject: FirstPeak
    value: $k_t^* = \min C_t$
  - subject: Parabolic interpolation (sub-bin correction)
```

[indicators_formulas_resource_156](formula_code_reference_policy.md#indicators_formulas_resource_156)
[indicators_formulas_resource_157](formula_code_reference_policy.md#indicators_formulas_resource_157)

```yaml
id: indicators_formulas_0489
kind: formula
scope: Autocorrelation / 🧮 Formulas
definition:
  items:
  - subject: 3. Fallback policy and smoothing
  - subject: When no candidate exists
    items:
    - subject: HoldPrevious
      value: Retains the immediately preceding detected cycle for up to a maximum of `MaxHoldBars` bars.
    - subject: When hold limit is exceeded
      value: 'Switches to `FallbackPeriod` (default 20).'
  - subject: EMA smoothing
```

[indicators_formulas_resource_158](formula_code_reference_policy.md#indicators_formulas_resource_158)

### 📋 Parameters

```yaml
id: indicators_formulas_0490
kind: formula
scope: Autocorrelation / 📋 Parameters
definition:
  items:
  - subject: Period (WindowSize)
    value: 30 (range 10~500)
  - subject: Lag
    value: '0 (0 - automatic search, 1~200 - fixed lag correlation)'
  - subject: MinLag / MaxLag
    value: 5 / 50 (search range)
  - subject: Threshold
    value: 0.30 (correlation strength threshold)
  - subject: MinProminence
    value: 0.01 (minimum peak prominence)
  - subject: SmoothingPeriod
    value: 5 (cycle EMA period)
  - subject: FallbackPeriod
    value: 20 (fallback cycle)
  - subject: MaxHoldBars
    value: 5 (hold bar count)
  - subject: CalculationMode
    value: '`PriceLevel` / `LogReturn`'
  - subject: PriceSource
    value: '`Close` / `High` / `Low` / `Open`'
  - subject: Required warm-up data bars
    value: $\text{Period} + \text{MaxLag}$ ($+1$ for LogReturn)
```

---

## FDI (Fractal Dimension Index)

### 📋 Overview

```yaml
id: indicators_formulas_0491
kind: formula
scope: FDI (Fractal Dimension Index) / 📋 Overview
definition:
  items:
  - value: Based on the waveform fractal dimension estimation algorithm by Carlos Sevcik (1998), normalizes and maps the close time series onto the unit square $[0, 1] \times [0, 1]$ and uses the Euclidean curve length $L$ to measure the fractal dimension
      $D \in [1.0, 2.0]$ as a market regime oscillator.
```

### Formulas

```yaml
id: indicators_formulas_0492
kind: formula
scope: FDI (Fractal Dimension Index) / 🧮 Formulas
definition:
  items:
  - step: '1.'
    subject: Close normalization range
```

[indicators_formulas_resource_159](formula_code_reference_policy.md#indicators_formulas_resource_159)

```yaml
id: indicators_formulas_0493
kind: formula
scope: FDI (Fractal Dimension Index) / 🧮 Formulas
definition:
  items:
  - step: '2.'
    subject: Normalized Euclidean curve length $L$
```

[indicators_formulas_resource_160](formula_code_reference_policy.md#indicators_formulas_resource_160)

```yaml
id: indicators_formulas_0494
kind: formula
scope: FDI (Fractal Dimension Index) / 🧮 Formulas
definition:
  items:
  - subject: When $\text{Range} > 0$
```

[indicators_formulas_resource_161](formula_code_reference_policy.md#indicators_formulas_resource_161)

```yaml
id: indicators_formulas_0495
kind: formula
scope: FDI (Fractal Dimension Index) / 🧮 Formulas
definition:
  items:
  - subject: When $\text{Range} == 0$ (completely flat, zero variance)
```

[indicators_formulas_resource_162](formula_code_reference_policy.md#indicators_formulas_resource_162)

```yaml
id: indicators_formulas_0496
kind: formula
scope: FDI (Fractal Dimension Index) / 🧮 Formulas
definition:
  items:
  - step: '3.'
    subject: Fractal dimension $D$
```

[indicators_formulas_resource_163](formula_code_reference_policy.md#indicators_formulas_resource_163)

```yaml
id: indicators_formulas_0497
kind: formula
scope: FDI (Fractal Dimension Index) / 🧮 Formulas
definition:
  items:
  - step: '4.'
    subject: Smoothing (optional)
    items:
    - clauses:
      - fact: 'When `SmoothingPeriod > 1`, applies EMA to the valid series of $D$.'
      - fact: 'When `0` or `1`, outputs the unsmoothed raw series.'
```

### 📋 Parameters

```yaml
id: indicators_formulas_0498
kind: formula
scope: FDI (Fractal Dimension Index) / 📋 Parameters
definition:
  items:
  - subject: Period
    value: 30 (range 2~10000, recommended 30)
  - subject: SmoothingPeriod
    value: '0 (range 0~1000, 0 - no smoothing, at least 2 - EMA)'
  - subject: MinValue / MaxValue
    value: 1.0 / 2.0 (sub-panel bounded scale)
  - subject: Reference thresholds
    value: 1.40 (trend reference), 1.50 (Brownian motion reference), 1.70 (noise and chop reference)
```

---

---

## Time at Price

```yaml
id: indicators_formulas_0500
kind: formula
scope: Time at Price
definition:
  items:
  - value: Displays the residence time (number of bars) distribution (histogram) by price level. Reuses the same binning/Value Area
      algorithm as Volume Profile and aggregates "1 bar = 1 time unit" instead of the volume of each bar.
```

### Logic

```yaml
id: indicators_formulas_0501
kind: formula
scope: Time at Price / Logic
definition:
  items:
  - step: '1.'
    subject: Identifying the period range
    clauses:
    - fact: Starting from the end of the visible chart area (visibleEnd), traces backward by Period bars (or all bars in the visible area when Period=0) to obtain the target bar range (conforming to Anchor Reversal).
  - step: '2.'
    subject: Price level (bin) division and zero-range tolerance
    clauses:
    - fact: Identifies the high and low of the target bar range and divides it into RowCount equal-width price levels (bins).
    - fact: At the zero-range singularity where high and low are equal (Max == Min), prevents division by zero and degenerates to a single bin retaining all bars (WidthPercent = 1.0, VAH = VAL = Min).
  - step: '3.'
    subject: Bin aggregation and series input
    clauses:
    - fact: During direct candlestick aggregation, adds a fixed value of 1 (1 bar = 1 time unit) instead of volume to the bin containing the price indicated by PriceType (Open/High/Low/Close, etc.), and classifies the Buy/Sell breakdown by bullish (Close >= Open) or bearish candle.
    - fact: When linked to a parent indicator (SourceIndicatorId), accepts any single indicator series. Classifies Buy/Sell by candle color when candlestick data is referenced, and determines direction by previous-bar series difference ($V_i > V_{i-1}$ for Buy, $V_i < V_{i-1}$ for Sell, $V_i == V_{i-1} \lor i=0$ for Neutral) when bar data is missing.
  - step: '4.'
    subject: TPOC (Time Point of Control) and tie-breaking
    clauses:
    - fact: The price level with the longest residence time (number of bars).
    - fact: When multiple tied bins share the maximum residence time, selects the lower-index (lower-priced) bin with priority (Lower-priced bin wins).
  - step: '5.'
    subject: Value Area (VA)
    clauses:
    - fact: 'Price range accounting for 70% of total residence time (VAH - Value Area High, VAL - Value Area Low), reusing the `VolumeAnalysis.CalculateValueArea` algorithm shared with Volume Profile.'
    - fact: Starting from TPOC, greedily compares upper and lower residence times and expands until reaching 70%. Returns (UpperBound, LowerBound) as is for a single bin.
  - step: '6.'
    subject: Ranking (VolumeProfileRanking.Rank)
    clauses:
    - fact: "Uses the same function as Volume Profile to sort bins in descending order of residence time (number of bars). Ties place the lower-priced side first, and ranks are numbered sequentially starting from 1. Rank 1 is the TPOC bin. Definitions of share and cumulativeShare are the same as Volume Profile Logic 6 (indicators_formulas_0370)."
    - fact: "In MCP, retrieved via sa_calculate_volume_profile with basis TimeAtPrice and includeRanking (volume values represent bar counts). In drawing, the residence time of all bins is never 0 (each bar adds 1), and TPOC detection in drawing shares PointOfControlSelector."
```

### Parameters

```yaml
id: indicators_formulas_0502
kind: formula
scope: Time at Price / Parameters
definition:
  items:
  - subject: Period
    clauses:
    - fact: 'Number of target bars to aggregate (0 = all visible bars, 0~10000, default - 0).'
    - fact: Counts backward from the end of the visible area (latest bar).
  - subject: RowCount
    value: 'Number of vertical histogram buckets (5~200, default - 50)'
  - subject: PriceType / PriceSource
    value: 'Price source that determines the residence price of each bar (Open/High/Low/Close, etc., default - Close). Disabled when a parent indicator is specified because the parent indicator series values are used.'
  - subject: SourceIndicatorId
    value: 'Identifier of the parent indicator (Base Indicator) linked as the input series (uses candlestick PriceType when omitted)'
  - subject: Opacity
    value: 'Opacity of histogram bars (0.1~1.0, default - 0.3)'
  - subject: Side
    value: Display Location (`Left`, `Right`)
  - subject: ValueAreaColor
    value: 'Individual drawing color for Value Area (70% residence time region) (yellow #FFEB3B when unspecified, same upon explicit null restoration, default constant shared with Volume Profile)'
  - subject: PocColor
    value: "Drawing color for TPOC (bin with maximum residence time) (IndicatorColor?, display name TPOC Color). Default is red #FF0000 (IndicatorDefaultConstants.VolumeProfilePocColor, sole definition shared with Volume Profile). Unspecified (null) and legacy files without this setting resolve to the default red via EffectivePocColor. Priority is TPOC bin > Value Area > base color."
```

---

## Clothoid Oscillator

### 📋 Overview

```yaml
id: indicators_formulas_0503
kind: formula
scope: Clothoid Oscillator / 📋 Overview
definition:
  items:
  - subject: Indicator category
    value: 'Oscillator (displayed on sub-chart, `IndicatorType.ClothoidOscillator`)'
  - subject: Theoretical background
    value: 'An oscillator that analytically derives the curvature change rate $c = \frac{d\kappa}{ds}$ of a clothoid curve (Cornu spiral). Solves dimensionless kinematics (velocity $v$, acceleration $a$, jerk $j$) from the price series of the most recent $N$ bars using degree-3 time-decay weighted polynomial regression (WLS), and computes the curvature change rate in $O(1)$ with ZeroAllocation using closed-form formulas of differential geometry.'
  - subject: Component series
    value: 'Main (curvature change rate oscillator $c \times 100$), Signal (EMA-smoothed line), Histogram (Main - Signal), RawCurvatureRate (diagnostic raw curvature $d\kappa/ds$)'
```

### Formulas

```yaml
id: indicators_formulas_0504
kind: formula
scope: Clothoid Oscillator / 🧮 Formulas
definition:
  items:
  - step: '1.'
    subject: Volatility scale and price difference
    clauses:
    - fact: 'On the financial price series $P_0, \dots, P_{N-1}$ of the most recent $N$ bars (where the tail $P_{N-1}$ is the latest bar reference price), computes the population mean $\bar{P}$ and population variance $\sigma^2 = \frac{1}{N}\sum (P_i - \bar{P})^2$ (divisor $N$) strictly using `decimal` arithmetic (returns `null` when $N < 4$ or `decayAlpha` is non-finite).'
    - fact: 'Volatility scale $S = \max(\sigma, \max(0.0001, |P_{N-1}| \times 10^{-4}))$ (guards against division by zero; note that drawing tool `ClothoidMath.EstimateInitialState` uses `0.001` separately while oscillator/MA uses `0.0001`).'
    - fact: 'Normalized price of each bar $y_i = \frac{P_i - P_{N-1}}{S}$, time coordinate $t_i = i - (N - 1) \le 0$.'
  - step: '2.'
    subject: Kinematics derivation via degree-3 WLS polynomial regression
    clauses:
    - fact: 'Weights $w_i = \exp(\frac{\alpha \cdot t_i}{N})$ ($\alpha = 1.5$).'
    - fact: 'Solves the normal equations $(X^T W X) \beta = X^T W y$ via Gaussian elimination with partial pivoting to obtain the 4x1 coefficient vector $\beta = [\beta_0, \beta_1, \beta_2, \beta_3]^T$.'
    - fact: 'At the endpoint $t = 0$, velocity $v = \beta_1$, acceleration $a = 2\beta_2$, jerk $j = 6\beta_3$.'
  - step: '3.'
    subject: Closed-form differential geometry curvature change rate
    clauses:
    - fact: 'Arc-length derivative of curvature - $c = \frac{j(1 + v^2) - 3v a^2}{(1 + v^2)^3}$.'
    - fact: 'Oscillator output - $\text{Main} = \text{Clamp}(c \times 100, -100, 100)$.'
  - step: '4.'
    subject: Signal line and histogram
    clauses:
    - fact: '$\text{Signal} = \text{EMA}(\text{Main}, \text{SignalPeriod})$.'
    - fact: '$\text{Histogram} = \text{Main} - \text{Signal}$.'
```

### 📋 Parameters

```yaml
id: indicators_formulas_0505
kind: formula
scope: Clothoid Oscillator / 📋 Parameters
definition:
  items:
  - subject: Period
    value: 'Number of bars for regression computation (4~500, default - 20)'
  - subject: SignalPeriod
    value: 'Number of bars for signal smoothing (1~100, default - 9)'
  - subject: PriceSource
    value: 'Input price source (Close, Open, High, Low, HL2, HLC3, OHLC4, OC2, etc., default - Close)'
  - subject: DecayAlpha
    value: 'Time decay exponential coefficient (0.0~5.0, default - 1.5)'
  - subject: ScaleFactor
    value: 'Oscillator display multiplier (default - 100.0)'
```

---

## Clothoid Moving Average

### 📋 Overview

```yaml
id: indicators_formulas_0506
kind: formula
scope: Clothoid Moving Average / 📋 Overview
definition:
  items:
  - subject: Indicator Category
    value: 'Trend (main chart Overlay display, `IndicatorType.ClothoidMovingAverage`)'
  - subject: Theoretical Background
    value: 'An adaptive smoothing moving average that uses the local waveform of the Fresnel cosine function $C(u) = \int_0^u \cos(\frac{\pi}{2} t^2) dt$, which appears in the integral kernel of the clothoid curve (Euler spiral), as convolution weights. It sharply cuts off high-frequency noise while achieving responsiveness close to zero phase lag.'
  - subject: Component Series
    value: 'Main (moving average price), EffectiveLag (average lag bar count diagnostic series), EffectiveSampleSize (effective sample size diagnostic series)'
```

### Formulas

```yaml
id: indicators_formulas_0507
kind: formula
scope: Clothoid Moving Average / 🧮 Formulas
definition:
  items:
  - step: '1.'
    subject: Fresnel Cosine Convolution Weights
    clauses:
    - fact: 'Peak center $m = \text{Offset} \times (N - 1)$, normalization scale $s = \frac{N}{\sigma}$.'
    - fact: 'Normalized coordinate $u_j = \frac{j - m}{s}$ ($j = 0, \dots, N-1$).'
    - fact: 'When $u_j^2 \ge 1$, $w_j = 0$. When $u_j^2 < 1$, $w_j = \max(0, \cos(\frac{\pi}{2} u_j^2) \cdot \exp(-0.5 u_j^2))$.'
  - step: '2.'
    subject: Weight Normalization and Price Weighted Sum
    clauses:
    - fact: 'Total sum $W = \sum_{j=0}^{N-1} w_j$. When $W \le 10^{-12}$, treat as a degenerate kernel and output null for all bars (no fallback to SMA).'
    - fact: 'Normalized weight $q_j = \frac{w_j}{W}$.'
    - fact: '$\text{ClothoidMA}_t = \sum_{j=0}^{N-1} q_j \cdot P_{t - (N - 1 - j)}$.'
  - step: '3.'
    subject: Diagnostic Series
    clauses:
    - fact: 'Effective lag - $\text{EffectiveLag} = \sum_{j=0}^{N-1} q_j \cdot (N - 1 - j)$.'
    - fact: 'Effective sample size (Kish) - $\text{EffectiveSampleSize} = \frac{1}{\sum_{j=0}^{N-1} q_j^2}$.'
```

### 📋 Parameters

```yaml
id: indicators_formulas_0508
kind: formula
scope: Clothoid Moving Average / 📋 Parameters
definition:
  items:
  - subject: Period
    value: 'Smoothing window bar count (1~500, default - 20)'
  - subject: PriceSource
    value: 'Input price source (Close, Open, High, Low, HL2, HLC3, OHLC4, OC2, etc., default - Close)'
  - subject: OffsetRatio
    value: 'Weight peak position ratio (0.0~1.0, default - 0.85)'
  - subject: SigmaBandwidth
    value: 'Fresnel window bandwidth coefficient (0.1~10.0, default - 2.0)'
```

---

## CrossCorrelation

```yaml
id: indicators_formulas_0509
kind: formula
scope: CrossCorrelation (Cross-Correlation Function) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: 'A statistical indicator that computes the Pearson cross-correlation function (Cross-Correlation Function - CCF) accounting for time lag between the primary series (price or volume) and the comparison series (comparison symbol or volume), identifying lead-lag relationships and dynamic maximum correlation lag.'
  - subject: Operating Modes
    items:
    - subject: Static Lag Mode (`MinLag == MaxLag`)
      value: Computes the rolling correlation coefficient $r_k(t)$ at the specified fixed lag $k = \text{Lag}$.
    - subject: Dynamic Search Mode (`MinLag < MaxLag`)
      value: Dynamically extracts the optimal lag $k^*(t)$ maximizing absolute correlation $|r_k(t)| \ge \text{Threshold}$ within the lag search range $[k_{\min}, k_{\max}]$, along with its correlation coefficient.
```

### Formulas

```yaml
id: indicators_formulas_0510
kind: formula
scope: CrossCorrelation (Cross-Correlation Function) / 🧮 Formulas
definition:
  items:
  - subject: Sample Cross-Correlation Function (Sample Cross-Correlation)
    value: For rolling window width $N = \text{Period}$ and lag $k$ at time $t$, computes sample averages $\bar{X}, \bar{Y}$ and sample covariance and variance within the causal range ($i \le t$ and $i + k \le t$).
  - subject: Pearson Correlation Coefficient
    value: $r_k(t) = \frac{\sum_{i=t-N+1}^{t} (X_i - \bar{X})(Y_{i+k} - \bar{Y})}{\sqrt{\sum_{i=t-N+1}^{t} (X_i - \bar{X})^2 \sum_{i=t-N+1}^{t} (Y_{i+k} - \bar{Y})^2}}$
  - subject: Causality Constraint (Causality Constraint)
    value: To prevent referencing future values of the comparison series, for both positive lag $k > 0$ (comparison series leading) and negative lag $k < 0$ (comparison series lagging), the reference index $i + k$ is always constrained to be less than or equal to the current bar $t$.
  - subject: Optimal Lag Selection (Peak Selection)
    value: $k^*(t) = \arg\max_{k \in [k_{\min}, k_{\max}]} |r_k(t)|$ (subject to $\max |r_k(t)| \ge \text{Threshold}$; if not met, retains the immediately preceding lag or 0).
  - subject: Lag Smoothing (Lag Smoothing)
    value: When $\text{LagSmoothingPeriod} > 1$, applies an exponential moving average (EMA) to the optimal lag series to suppress jitter in lag progression.
```

### 📊 Output Series and Display Control

```yaml
id: indicators_formulas_0511
kind: formula
scope: CrossCorrelation (Cross-Correlation Function) / 📊 Output Series and Display Control
definition:
  items:
  - subject: Main (Correlation)
    value: Correlation coefficient series $[-1.0, 1.0]$. Plotted in a sub-panel (fixed Y-axis range $[-1.0, 1.0]$, baseline 0.00).
  - subject: OptimalLag
    value: 'Optimal lag series (unit - bar count). `IndicatorChartSuppression.IsSuppressed == true` prevents mixed drawing on the sub-panel chart. `IndicatorChartSuppression.IsDataWindowSuppressed == false` makes it visible only in the "Data" tab numeric display window.'
```

### 📋 Parameters

```yaml
id: indicators_formulas_0512
kind: formula
scope: CrossCorrelation (Cross-Correlation Function) / 📋 Parameters
definition:
  items:
  - subject: Period
    value: 'Rolling computation period (2~1000, default - 20)'
  - subject: ComparisonSymbol
    value: Comparison target ticker symbol (leave blank for Price vs Volume mode)
  - subject: ComparisonPriceSource
    value: 'Price source of the comparison symbol (Close, Open, High, Low, etc., default - Close)'
  - subject: CalculationMode
    value: Computation basis (PriceLevel [raw price level] or LogReturn [log rate of return])
  - subject: Lag
    value: 'Fixed lag (-100~100, default - 0)'
  - subject: MinLag / MaxLag
    value: 'Lag search range (-100~100, default - -5 / 5)'
  - subject: Threshold
    value: 'Valid correlation threshold (0.0~1.0, default - 0.3)'
  - subject: LagSmoothingPeriod
    value: 'Lag smoothing EMA period (1~20, default - 1)'
```

---

## Rolling Beta

### 📋 Overview

```yaml
id: indicators_formulas_0513
kind: formula
scope: Rolling Beta (Rolling Beta) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: 'A statistical indicator that computes the rolling sensitivity (beta coefficient $\beta$) and rolling correlation ($\rho$) between the rate of return of the primary series (individual symbol) and the rate of return of a benchmark series (such as a market index, example - SPY), identifying the dynamic progression of systematic risk relative to the market.'
  - subject: Features
    items:
    - subject: 2-Pass Centered Algorithm
      value: Prevents catastrophic cancellation and loss of significance from single-pass (difference of sums of squares) calculation, strictly maintaining the mathematical consistency of $\beta = \rho \frac{\sigma_y}{\sigma_x}$ via a deviation-centered algorithm.
    - subject: Rate of Return Mode Switching
      value: Allows selecting between simple rate of return (SimpleReturn, pure decimal arithmetic) suitable for equity price data and continuously compounded log rate of return (LogReturn).
    - subject: Right-Alignment
      value: Strictly enforces right-alignment (Right-Alignment) that aligns the latest bars and pads on the past side when pairing time series of different lengths, preventing loss of the most recent bar.
```

### Formulas

```yaml
id: indicators_formulas_0514
kind: formula
scope: Rolling Beta (Rolling Beta) / 🧮 Formulas
definition:
  items:
  - subject: Rate of Return Series $R_{y,t}, R_{x,t}$
    items:
    - subject: SimpleReturn (simple return)
      value: $R_t = (P_t - P_{t-1}) / P_{t-1} \quad (t \ge 1, P_{t-1} > 0)$
    - subject: LogReturn (log return)
      value: $R_t = \ln(P_t / P_{t-1}) \quad (t \ge 1, P_t > 0, P_{t-1} > 0)$
  - subject: Centered Rolling Statistics (Centered Rolling Window $[t-W+1, t]$)
    items:
    - subject: Sample Average
      value: $\bar{R}_y = \frac{1}{W} \sum_{i=t-W+1}^{t} R_{y,i}, \quad \bar{R}_x = \frac{1}{W} \sum_{i=t-W+1}^{t} R_{x,i}$
    - subject: Centered Sum of Squares and Sum of Cross-Products
      value: $S_{xx} = \sum_{i=t-W+1}^{t} (R_{x,i} - \bar{R}_x)^2, \quad S_{xy} = \sum_{i=t-W+1}^{t} (R_{x,i} - \bar{R}_x)(R_{y,i} - \bar{R}_y)$
  - subject: Rolling Beta
    value: $\beta = \frac{S_{xy}}{S_{xx}} \quad (\text{where } S_{xx} \ge 10^{-12} \text{, otherwise null})$
  - subject: Rolling Correlation
    value: $\rho = \frac{S_{xy}}{\sqrt{S_{xx} \cdot S_{yy}}} \quad (\text{where } S_{xx} \ge 10^{-12} \land S_{yy} \ge 10^{-12} \text{, }-1.0 \le \rho \le 1.0 \text{ clamped})$
```

### 📊 Output Series and Display Control

```yaml
id: indicators_formulas_0515
kind: formula
scope: Rolling Beta (Rolling Beta) / 📊 Output Series and Display Control
definition:
  items:
  - subject: Main (Values)
    value: Beta series $\beta$. Drawn in a sub-panel with dynamic autoscale (`IncludeZeroBaseline = true`).
  - subject: RollingCorrelation
    value: Correlation coefficient series $\rho \in [-1.0, 1.0]$. Can be drawn as an auxiliary line in the same sub-panel.
```

### 📋 Parameters

```yaml
id: indicators_formulas_0516
kind: formula
scope: Rolling Beta (Rolling Beta) / 📋 Parameters
definition:
  items:
  - subject: Period
    value: 'Rolling computation period (5~1000, default - 60)'
  - subject: ComparisonSymbol
    value: 'Benchmark ticker symbol (required, example - SPY)'
  - subject: ComparisonPriceSource
    value: 'Benchmark price source (Close, Open, High, Low, etc., default - Close)'
  - subject: CalculationMode
    value: Return computation method (SimpleReturn [default] or LogReturn)
```

---

## Rolling Alpha

### 📋 Overview

```yaml
id: indicators_formulas_0517
kind: formula
scope: Rolling Alpha (Rolling Alpha) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: 'A statistical indicator that computes the market model regression intercept (alpha coefficient $\alpha$) between the rate of return of the primary series (individual symbol) and the rate of return of a benchmark series (such as a market index, example - SPY), identifying the dynamic progression of excess return independent of market movement.'
  - subject: Features
    items:
    - subject: 2-Pass Centered Algorithm
      value: 'Uses the centered algorithm of `CalculateRollingBetaStats`, guaranteeing numerical stability and prevention of catastrophic cancellation.'
    - subject: Annualization Scaling
      value: 'Standard linear scaling with risk-free rate $R_f = 0$ ($\alpha_{\text{annual}} = \alpha_{\text{daily}} \times \text{Factor}$, default - 252) achieves stable annualization without daily volatility distortion.'
    - subject: Rate of Return Mode Switching
      value: Allows selecting between simple rate of return (SimpleReturn, pure decimal arithmetic) suitable for equity price data and continuously compounded log rate of return (LogReturn).
```

### Formulas

```yaml
id: indicators_formulas_0518
kind: formula
scope: Rolling Alpha (Rolling Alpha) / 🧮 Formulas
definition:
  items:
  - subject: Rate of Return Series $R_{y,t}, R_{x,t}$
    items:
    - subject: SimpleReturn (simple return)
      value: $R_t = (P_t - P_{t-1}) / P_{t-1} \quad (t \ge 1, P_{t-1} > 0)$
    - subject: LogReturn (log return)
      value: $R_t = \ln(P_t / P_{t-1}) \quad (t \ge 1, P_t > 0, P_{t-1} > 0)$
  - subject: Centered Rolling Statistics (Centered Rolling Window $[t-W+1, t]$)
    items:
    - subject: Sample Average
      value: $\bar{R}_y = \frac{1}{W} \sum_{i=t-W+1}^{t} R_{y,i}, \quad \bar{R}_x = \frac{1}{W} \sum_{i=t-W+1}^{t} R_{x,i}$
    - subject: Beta Coefficient $\beta$
      value: $\beta = \frac{S_{xy}}{S_{xx}} \quad (S_{xx} \ge 10^{-12} \text{, otherwise null})$
    - subject: Correlation Coefficient $\rho$
      value: $\rho = \frac{S_{xy}}{\sqrt{S_{xx} \cdot S_{yy}}} \quad (S_{xx} \ge 10^{-12} \land S_{yy} \ge 10^{-12} \text{, }-1.0 \le \rho \le 1.0 \text{ clamped})$
  - subject: Rolling Alpha (Daily Intercept)
    value: $\alpha_{\text{daily}} = \bar{R}_y - \beta \bar{R}_x \quad (\beta \text{ being null yields null})$
  - subject: Annualized Alpha
    value: $\alpha_{\text{annual}} = \alpha_{\text{daily}} \times \text{AnnualizationFactor} \quad (\text{when Annualize = true})$
```

### 📊 Output Series and Display Control

```yaml
id: indicators_formulas_0519
kind: formula
scope: Rolling Alpha / 📊 Output Series and Display Control
definition:
  items:
  - subject: Main (Values)
    value: Alpha series $\alpha$. Drawn on a sub-panel with dynamic auto-scaling (`IncludeZeroBaseline = true`).
```

### 📋 Parameters

```yaml
id: indicators_formulas_0520
kind: formula
scope: Rolling Alpha / 📋 Parameters
definition:
  items:
  - subject: Period
    value: 'Rolling calculation period (5~1000, default - 60)'
  - subject: ComparisonSymbol
    value: 'Benchmark ticker symbol (required, e.g. - SPY)'
  - subject: ComparisonPriceSource
    value: 'Benchmark price source (Close, Open, High, Low, etc., default - Close)'
  - subject: CalculationMode
    value: Return calculation method (SimpleReturn [default] or LogReturn)
  - subject: Annualize
    value: 'Annualization toggle (default - true)'
  - subject: AnnualizationFactor
    value: 'Annualization factor (1~365, default - 252). The factor remains the specified value regardless of timeframe, so on weekly or monthly bars multiplying alpha per 1 bar by 252 does not preserve the "annualized" meaning (the formula is not changed). RollingAlpha registered in Scatter Analysis on weekly or monthly bars also uses the same definition as the same timeframe on the chart (API_SPECIFICATION Chapter 29, owner decision O20 = A).'
```

---

## Rolling R-Squared

### 📋 Overview

```yaml
id: indicators_formulas_0525
kind: formula
scope: Rolling R-Squared / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: 'Indicator that computes the in-sample coefficient of determination ($R^2$, proportion of variance explained) from a market-model OLS linear regression between the rate of return of the primary series (individual symbol) and that of a benchmark series (market index, etc., e.g. - SPY) in an independent sub-panel, visualizing the statistical explanatory power of the market-linked model.'
  - subject: Characteristics
    items:
    - subject: Preventing Scale Conflict via Independent Sub-Panel Drawing
      value: Separating tiny daily alpha ($\alpha \approx 0.001$) from the $[0.0, 1.0]$ coefficient of determination into independent indicators fundamentally eliminates auto-scale compression and invisibility (Scale Drowning).
    - subject: Centered 2-Pass Algorithm
      value: 'Computes sample variance and covariance with high precision using the centered algorithm of `CalculateRollingBetaStats`.'
    - subject: Dual-Series Zero-Variance Guard
      value: When either benchmark variance $S_{xx} < 10^{-12}$ or target symbol variance $S_{yy} < 10^{-12}$ is detected, immediately outputs null to completely prevent division by zero and numerical breakdown.
    - subject: Symmetric Price Type Specification
      value: Both the target symbol price type (`PriceSource`) and the comparison symbol price type (`ComparisonPriceSource`) can be specified independently.
```

### Formulas

```yaml
id: indicators_formulas_0526
kind: formula
scope: Rolling R-Squared / 🧮 Formulas
definition:
  items:
  - subject: Rate of Return Series $R_{y,t}, R_{x,t}$
    items:
    - subject: SimpleReturn (Simple Return)
      value: $R_{y,t} = (P_{y,t} - P_{y,t-1}) / P_{y,t-1}, \quad R_{x,t} = (P_{x,t} - P_{x,t-1}) / P_{x,t-1} \quad (t \ge 1)$
    - subject: LogReturn (Log Return)
      value: $R_{y,t} = \ln(P_{y,t} / P_{y,t-1}), \quad R_{x,t} = \ln(P_{x,t} / P_{x,t-1}) \quad (t \ge 1)$
  - subject: Centered Rolling Statistics (Centered Rolling Window $[t-W+1, t]$)
    items:
    - subject: Sum of Squared Deviations and Sum of Cross-Products
      value: $S_{xx} = \sum_{i=t-W+1}^t (R_{x,i} - \bar{R}_x)^2, \quad S_{yy} = \sum_{i=t-W+1}^t (R_{y,i} - \bar{R}_y)^2, \quad S_{xy} = \sum_{i=t-W+1}^t (R_{x,i} - \bar{R}_x)(R_{y,i} - \bar{R}_y)$
    - subject: Pearson Correlation Coefficient $\rho$
      value: $\rho = \frac{S_{xy}}{\sqrt{S_{xx} \cdot S_{yy}}} \quad (S_{xx} \ge 10^{-12} \land S_{yy} \ge 10^{-12} \text{, }-1.0 \le \rho \le 1.0 \text{ clamped})$
  - subject: Coefficient of Determination $R^2$ (In-Sample Regression Explanatory Power)
    value: $R^2 = \text{Clamp}(\rho^2, 0.0, 1.0) \quad (\rho \text{ is null or } t < W \text{ yields null})$
```

### 📊 Output Series and Display Control

```yaml
id: indicators_formulas_0527
kind: formula
scope: Rolling R-Squared / 📊 Output Series and Display Control
definition:
  items:
  - subject: Main (Values)
    value: 'Coefficient of determination series $R^2 \in [0.0, 1.0]$. Drawn on a dedicated sub-panel (default color - Purple `#AB47BC`, `MinValue = 0.0`, `MaxValue = 1.0`, `IncludeZeroBaseline = true`).'
```

### 📋 Parameters

```yaml
id: indicators_formulas_0528
kind: formula
scope: Rolling R-Squared / 📋 Parameters
definition:
  items:
  - subject: Period
    value: 'Rolling calculation period (5~1000, default - 60, $W \ge 20$ recommended for daily bar statistical robustness)'
  - subject: ComparisonSymbol
    value: 'Benchmark ticker symbol (required, e.g. - SPY, ^N225)'
  - subject: ComparisonPriceSource
    value: 'Benchmark price source (Close, Open, High, Low, etc., default - Close)'
  - subject: PriceSource
    value: 'Target symbol price source (Close, Open, High, Low, etc., default - Close)'
  - subject: CalculationMode
    value: Return calculation method (SimpleReturn [default] or LogReturn)
```

---

## Ratiocator

### 📋 Overview

```yaml
id: indicators_formulas_0521
kind: formula
scope: Ratiocator / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Computes the ratio of the primary symbol price to the benchmark symbol price to measure relative performance and strength (outperformance/underperformance) against the market or sector.
  - subject: Characteristics
    value: Provides 2 calculation modes, Raw Ratio and Normalized Ratio anchored at 100 on the first bar, and supports cross checks against an EMA-smoothed signal line.
```

### Formulas

```yaml
id: indicators_formulas_0522
kind: formula
scope: Ratiocator / 🧮 Formulas
definition:
  items:
  - subject: Rolling Ratio [default]
    value: $RAT_t = \frac{P_{\text{primary}, t} / P_{\text{benchmark}, t}}{P_{\text{primary}, t-N} / P_{\text{benchmark}, t-N}} \times 100 \quad (t \ge N \land P_{\text{benchmark}, t-N} > 0 \land P_{\text{primary}, t-N} > 0 \text{, otherwise null})$
  - subject: Raw Ratio
    value: $R_t = \frac{P_{\text{primary}, t}}{P_{\text{benchmark}, t}} \times 100 \quad (P_{\text{benchmark}, t} > 0 \land P_{\text{primary}, t} \ge 0 \text{, otherwise null})$
  - subject: Normalized Ratio
    value: $N_t = \frac{R_t}{R_0} \times 100 \quad (R_0 \text{ is the first valid ratio, } R_0 \neq 0 \text{, otherwise null})$
  - subject: Alignment of the comparison symbol
    value: 'ComparisonSymbol bars are aligned to primary symbol bars by calendar date (PriceDataHelper.ExtractDateAlignedPriceSeries. Same convention as Pair family 0538). No look-ahead and no imputation of missing dates (B on that day is null, and the ratio is null). Every consumer calculates on the dates both symbols have (indicators_formulas_0611), so the chart, MCP, the Screener and the Backtest apply the same rule; a gap is never filled. Explicit series (_explicitSeriesB, CalculateSeriesCore) have no dates and remain position-aligned (tail-aligned) unchanged. R_0 for NormalizedRatio is the first valid ratio of the loaded range (the saved history for Screener), taken again after a restart (indicators_formulas_0611 ratiocator_normalized_ratio). Locked tests - CoreRatiocatorAlignmentTests (head, middle, tail, and non-overlapping dates).'
  - subject: Signal Line (Signal)
    value: $S_t = \text{EMA}(\text{Ratiocator}_t, \text{SmoothingPeriod}) \quad (\text{SmoothingPeriod} \ge 2 \text{, null when not met})$
```

### 📊 Output Series and Display Control

```yaml
id: indicators_formulas_0523
kind: formula
scope: Ratiocator / 📊 Output Series and Display Control
definition:
  items:
  - subject: Main (Values)
    value: Main Ratiocator series (dimensionless ratio). Drawn on a sub-panel (oscillator).
  - subject: Signal
    value: EMA-smoothed signal line of Ratiocator. Used for momentum reversal checks via golden cross and dead cross.
```

### 📋 Parameters

```yaml
id: indicators_formulas_0524
kind: formula
scope: Ratiocator / 📋 Parameters
definition:
  items:
  - subject: ComparisonSymbol
    value: 'Comparison benchmark ticker symbol (required, e.g. - SPY, ^N225)'
  - subject: ComparisonPriceSource
    value: 'Benchmark price source (Close, Open, High, Low, etc., default - Close)'
  - subject: CalculationMode
    value: 'Calculation mode (RollingRatio [default - ratio vs N days ago], RawRatio [raw ratio], NormalizedRatio [first valid bar = 100])'
  - subject: LookbackPeriod
    value: 'Comparison reference period (N days, 1~1000, default - 20. Used in RollingRatio mode)'
  - subject: SmoothingPeriod
    value: 'EMA smoothing period for the signal line (0~1000, default - 10, 0 disables smoothing)'
```

---

## Cointegration Spread

### 📋 Overview

```yaml
id: indicators_formulas_0529
kind: formula
scope: Cointegration Spread / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: Indicator based on the Engle-Granger 2-step method (dynamic OLS linear regression) that computes a stationary spread $S_t = Y_t - (\alpha + \beta X_t)$ and normalized Z-Score from the cointegration relationship (long-run equilibrium) between 2 price series (primary asset $Y$ and secondary asset $X$), visualizing mean-reversion opportunities and stationarity for statistical arbitrage (Pairs Trading).
  - subject: Characteristics
    items:
    - subject: Dynamic Hedge Ratio OLS Estimation
      value: Sequentially estimates hedge ratio $\beta$ and intercept $\alpha$ by ordinary least squares over the lookback window $[t - \text{Period} + 1, t]$ at each bar.
    - subject: Z-Score Normalized Oscillator
      value: Computes $Z_t = (S_t - \bar{S}) / \sigma_S$ from the sample average and unbiased standard deviation over the most recent $\text{ZScorePeriod}$ interval of the spread series, showing statistical deviation ($[-2, +2]$ bounds).
    - subject: ADF (Augmented Dickey-Fuller) Test Statistic and Half-Life
      value: 'Computes the stationarity test statistic $\tau = \hat{\rho} / \text{SE}(\hat{\rho})$ (5% critical value - -3.37) and mean-reversion half-life $t_{1/2} = -\ln(2) / \ln(1 + \hat{\rho})$ from the residual difference regression $\Delta S_k = \rho S_{k-1} + e_k$ (window - Period bars).'
    - subject: UI Scale Protection (Chart Suppression)
      value: Suppresses chart drawing (`IndicatorChartSuppression`) for intercept $\alpha$ (Intercept), which has an absolute level, and half-life (HalfLife), whose unit is bar count, to prevent vertical auto-scale distortion on the drawing panel and fully preserve visual distinguishability of the main spread, Z-Score, and hedge ratio.
```

### Formulas

```yaml
id: indicators_formulas_0530
kind: formula
scope: Cointegration Spread / 🧮 Formulas
definition:
  items:
  - subject: Engle-Granger Step 1 (Dynamic OLS Regression)
    items:
    - subject: Target Model
      value: $Y_i = \alpha + \beta X_i + \epsilon_i \quad (i \in [t - \text{Period} + 1, t])$
    - subject: Slope $\beta$ (Hedge Ratio)
      value: $\beta = \frac{N \sum X_i Y_i - \sum X_i \sum Y_i}{N \sum X_i^2 - (\sum X_i)^2} \quad (\text{denominator } > 10^{-12} \text{, otherwise null})$
    - subject: Intercept $\alpha$ (Intercept)
      value: $\alpha = \bar{Y} - \beta \bar{X} = \frac{\sum Y_i - \beta \sum X_i}{N}$
    - subject: Spread Series $S_t$ (Spread)
      value: $S_t = Y_t - (\alpha + \beta X_t)$
  - subject: Spread Z-Score Normalization (ZScorePeriod $M$)
    items:
    - subject: Sample Average $\bar{S}$ and Standard Deviation $\sigma_S$
      value: $\bar{S} = \frac{1}{M} \sum_{k=0}^{M-1} S_{t-k}, \quad \sigma_S = \sqrt{\frac{1}{M-1} \sum_{k=0}^{M-1} (S_{t-k} - \bar{S})^2}$
    - subject: Z-Score
      value: $Z_t = \frac{S_t - \bar{S}}{\sigma_S} \quad (\sigma_S \ge 10^{-12} \text{, otherwise null})$
  - subject: Engle-Granger Step 2 (ADF Test Statistic $\tau$ & Half-Life)
    items:
    - subject: AR(1) Difference Regression
      value: $\Delta S_k = \rho S_{k-1} + e_k \quad (k \in [t - \text{Period} + 2, t])$
    - subject: Estimated Parameter $\hat{\rho}$
      value: $\hat{\rho} = \frac{\sum S_{k-1} \Delta S_k}{\sum S_{k-1}^2} \quad (\sum S_{k-1}^2 \ge 10^{-12} \text{, otherwise null})$
    - subject: Residual Variance $s^2$ and Standard Error $\text{SE}(\hat{\rho})$
      value: $s^2 = \frac{1}{\text{Period}-2} \sum (\Delta S_k - \hat{\rho} S_{k-1})^2, \quad \text{SE}(\hat{\rho}) = \sqrt{\frac{s^2}{\sum S_{k-1}^2}}$
    - subject: ADF Statistic $\tau$
      value: $\tau = \frac{\hat{\rho}}{\text{SE}(\hat{\rho})} \quad (\text{SE}(\hat{\rho}) \ge 10^{-12} \text{, otherwise null})$
    - subject: Mean-Reversion Half-Life (Half-Life)
      value: '$t_{1/2} = -\frac{\ln(2)}{\ln(1 + \hat{\rho})} \quad (-1 < \hat{\rho} < 0 \text{ defined only during mean reversion, otherwise null. Unit - bars})$'
```

### 📊 Output Series and Display Control

```yaml
id: indicators_formulas_0531
kind: formula
scope: Cointegration Spread / 📊 Output Series and Display Control
definition:
  items:
  - subject: Main (Values)
    value: 'Spread series $S_t$. Drawn on an independent sub-panel (default color - Teal `#009688`).'
  - subject: ZScore
    value: 'Normalized Z-Score series $Z_t$. Drawn on the same sub-panel (default color - Orange `#FFA726`).'
  - subject: HedgeRatio
    value: 'Estimated slope $\beta$. Drawn on the same sub-panel (default color - Purple `#AB47BC`).'
  - subject: ADFStatistic
    value: 'ADF test statistic $\tau$. Drawn on the same sub-panel (default color - DodgerBlue `#1E90FF`).'
  - subject: Intercept
    value: Intercept $\alpha$. Hidden via chart drawing suppression (`IndicatorChartSuppression`). Accessible in backtest and calculation result DTOs.
  - subject: HalfLife
    value: Mean-reversion half-life (bar count). Hidden via chart drawing suppression (`IndicatorChartSuppression`). Accessible in calculation result DTOs.
```

### 📋 Parameters

```yaml
id: indicators_formulas_0532
kind: formula
scope: Cointegration Spread / 📋 Parameters
definition:
  items:
  - subject: Period
    value: 'OLS regression analysis period (5~1000, default - 60)'
  - subject: ZScorePeriod
    value: 'Z-Score and ADF test calculation period (2~500, default - 20)'
  - subject: ComparisonSymbol
    value: 'Comparison target ticker symbol for pair trading (required, default - SPY)'
  - subject: ComparisonPriceSource
    value: 'Price source of the comparison target symbol (Close, Open, High, Low, etc., default - Close)'
  - subject: PriceSource
    value: 'Price source of the primary symbol (Close, Open, High, Low, etc., default - Close)'
```

---

## Pair Ratio / Pair Spread

### 📋 Overview

```yaml
id: indicators_formulas_0537
kind: formula
scope: Pair Ratio / Pair Spread (Ratio and Difference of 2 Symbols) / 📋 Overview
definition:
  items:
  - subject: Purpose
    value: 'Compares the price of chart symbol A and comparison symbol B on the same bar. Pair Ratio is A / B (ratio), and Pair Spread is A - B (price difference). Has no period, smoothing, or coefficient (1 value per 1 bar).'
  - subject: Types and Implementation
    value: 'IndicatorType PairRatio and PairSpread. StockAnalyzer.Core/Models/Indicators/Statistics/CorePairRatioIndicator.cs, CorePairSpreadIndicator.cs (shared base CorePairIndicatorBase.cs). Parameters are in StockAnalyzer.Core/Models/Parameters/CorePairParameterBase.cs.'
  - subject: Distinction from Other Indicators
    items:
    - subject: Ratiocator
      value: 'Separate indicator. A / B x 100, no value when B <= 0 or A < 0, with an EMA Signal and 3 modes. This indicator has no coefficient.'
    - subject: CointegrationSpread
      value: 'Separate indicator. Regression residual Y - (alpha + beta X). Spread in this indicator is a simple A - B.'
    - subject: Relative Performance (indicators_formulas_0535)
      value: 'Shares the same formula, but the numerator and denominator symbols are reversed (table 0541 below).'
```

### Formulas

```yaml
id: indicators_formulas_0538
kind: formula
scope: Pair Ratio / Pair Spread (Ratio and Difference of 2 Symbols) / 🧮 Formulas
definition:
  source: 'StockAnalyzer.Core/Models/Indicators/Statistics/CorePairIndicatorBase.cs; the formulas are ComparisonSeriesCalculator.RatioValue and SpreadValue (StockAnalyzer.Core/Models/ComparisonSeriesCalculator.cs) called with the roles (A, B); the expressions are not copied'
  notation:
    i: 'index of the chart bar (bars, oldest first)'
    A: 'chart symbol price at PriceSource, A[i]'
    B: 'comparison symbol price at ComparisonPriceSource, matched to chart bar i by calendar date (PriceDataHelper.ExtractDateAlignedPriceSeries; no look-ahead, no fill), B[i]'
  modes:
    PairRatio:
      expression: 'value[i] = A[i] / B[i]'
      unit: 'ratio (dimensionless; 1 means A equals B)'
      undefined_when: 'A[i] or B[i] is missing, B[i] = 0, or the decimal division overflows'
    PairSpread:
      expression: 'value[i] = A[i] - B[i]'
      unit: 'price-difference (price units of the two symbols; no currency conversion)'
      undefined_when: 'A[i] or B[i] is missing, or the decimal subtraction overflows'
  numeric_type: 'decimal throughout; no double; no rounding'
  parameters_affecting_value: [PriceSource, ComparisonSymbol, ComparisonPriceSource]
  warmup: 'none (0 bars); a bar has a value as soon as A[i] and B[i] exist'
  future_projection_bars: 0
  causality: 'value[i] depends only on bar i of A and of B (B matched to the date of chart bar i); no later bar is read'
  timeframe_invariance: 'values are per chart bar; the unit does not change with the time frame; on W1 and MN1 bars are dated by the period start (the Monday, the 1st) and the comparison symbol is matched to the chart bar of the same ISO week or calendar month (indicators_formulas_0536 weekly_monthly_note), so markets with different holidays still give a value for every matched period'
  negative_values: 'allowed; computed as written (Ratiocator excludes B <= 0 and A < 0, this indicator does not)'
```

### 🧱 Boundary Conditions

```yaml
id: indicators_formulas_0539
kind: formula
scope: Pair Ratio / Pair Spread (Ratio and Difference of 2 Symbols) / 🧱 Boundary Conditions
definition:
  edge_cases:
  - {id: E1, input: 'candles is null', output: 'failure result with the message "Candles data is null." (inherited from CoreIndicatorBase.Calculate)'}
  - {id: E2, input: 'candles is empty', output: 'empty successful result (inherited)'}
  - {id: E3, input: 'one chart bar with both prices', output: 'one value'}
  - {id: E4, input: 'ComparisonSymbol is blank, with or without comparison candles', output: 'no value at any bar; there is no fallback to another series'}
  - {id: E5, input: 'ComparisonSymbol set, comparison candles null', output: 'no value at any bar'}
  - {id: E6, input: 'ComparisonSymbol set, comparison candles empty', output: 'no value at any bar'}
  - {id: E7, input: 'comparison dates cover only some chart dates', output: 'a value only at matched dates; nothing is filled by the indicator'}
  - {id: E8, input: 'a null element inside the comparison candles', output: 'no value at that bar'}
  - {id: E9, input: 'B[i] = 0', output: 'PairRatio has no value; PairSpread = A[i]'}
  - {id: E10, input: 'A[i] = 0 and B[i] != 0', output: 'PairRatio = 0; PairSpread = -B[i]'}
  - {id: E11, input: 'A[i] < 0 or B[i] < 0', output: 'computed normally'}
  - {id: E12, input: 'decimal overflow at one bar', output: 'no value at that bar only; neighbouring bars are unaffected'}
  - {id: E13, input: 'Calculate called twice on one instance', output: 'identical values; no accumulation'}
  - {id: E14, input: 'CalculateSeries (indicator on indicator), one input series', output: 'no value at any bar (there is no second series)'}
  - {id: E15, input: 'comparison candles equal the chart candles, same price types', output: 'PairRatio = 1 where A != 0; PairSpread = 0'}
  - {id: E16, input: 'PriceSource differs from ComparisonPriceSource', output: 'each side uses its own price type'}
  output_length: 'one entry per chart bar, chart order'
  upstream_alignment: 'every consumer gives the indicator the shared bars of both symbols (indicators_formulas_0611); a chart bar without a comparison bar has no value'
```

### 🧪 Test Cases

```yaml
id: indicators_formulas_0540
kind: formula
scope: Pair Ratio / Pair Spread (Ratio and Difference of 2 Symbols) / 🧪 Test Cases
definition:
  test_cases:
  - {id: V1, a_close: [100, 200, 150], b_close: [50, 50, 0], pair_ratio: [2, 4, null], pair_spread: [50, 150, 150]}
  - {id: V2, a_close: [100, 105], b_close: [90, 92], pair_spread: [10, 13], pair_ratio: ['100 / 90', '105 / 92']}
  - {id: V3_ratio, a_close: [100, 200], b_close: [50, 50], pair_ratio: [2, 4], relative_performance_ratio_of_b_over_a: [0.5, 0.25], relation: 'pair_ratio = 1 / relative_performance_ratio'}
  - {id: V3_spread, a_close: [100, 105], b_close: [90, 92], pair_spread: [10, 13], relative_performance_spread_of_b_over_a: [-10, -13], relation: 'pair_spread = -relative_performance_spread'}
  - {id: V13, a_close: [10], b_close: [-5], pair_ratio: [-2], pair_spread: [15]}
  - {id: V14, a_close: [0], b_close: [5], pair_ratio: [0], pair_spread: [-5]}
  - {id: V15, a_close: ['decimal.MaxValue', 1], pair_ratio_b_close: [0.5, 1], pair_ratio: [null, 1], pair_spread_b_close: [-1, 1], pair_spread: [null, 0]}
  - {id: V_name, blank_symbol: 'Pair Ratio', symbol_spy: 'Pair Ratio(SPY)', spread_high_low: 'Pair Spread(SPY, A:High, B:Low)'}
  verification: 'Tests/StockAnalyzer.Core.Tests/Indicators/CorePairIndicatorTests.cs; Tests/McpServer/CalculateIndicatorsToolTests.cs (PairRatio through sa_calculate_indicators)'
```

### 📋 Parameters, Output Series, and Relationship with Existing Features

```yaml
id: indicators_formulas_0541
kind: formula
scope: Pair Ratio / Pair Spread (Ratio and Difference of 2 Symbols) / 📋 Parameters, Output Series, and Relationship with Existing Features
definition:
  parameters:
  - {name: PriceSource, type: PriceType, default: Close, meaning: 'price type of the chart symbol (A)'}
  - {name: ComparisonSymbol, type: string, default: '', meaning: 'ticker symbol of B; stored trimmed and upper-case; required (no symbol gives no value)'}
  - {name: ComparisonPriceSource, type: PriceType, default: Close, meaning: 'price type of the comparison symbol (B)'}
  output_series: 'one main series (Values), drawn in its own sub panel; default colours PairRatio Cyan #00BCD4, PairSpread Deep Orange #FF7043; PairSpread draws the zero baseline (IncludeZeroBaseline), PairRatio does not'
  display_name: 'Pair Ratio, or Pair Ratio(SYMBOL[, A:price][, B:price]) where A: and B: appear only for a price type other than Close; same rule for Pair Spread (PairIndicatorLabel)'
  relation_to_relative_performance:
    comparison_symbol_role: 'Relative Performance (0535) uses the comparison symbol as numerator and minuend; Pair Ratio and Pair Spread use the chart symbol (A)'
    ratio: 'PairRatio = 1 / RelativePerformanceRatio for the same two symbols and the same bar'
    spread: 'PairSpread = -RelativePerformanceSpread for the same two symbols and the same bar'
    price_type: 'Relative Performance uses Close only; Pair indicators default to Close and allow other price types'
  availability:
    chart: 'yes (indicator list, category Other, disabled by default)'
    mcp_sa_calculate_indicators: 'yes; the ComparisonSymbol parameter is required (existing cross-ticker rule)'
    screener: 'offered in the Screener tab (group Math) and accepted by sa_run_screener since the Screener-only two-symbol types were enabled there (the seven of G-1 and CrossTickerDtw, added 2026-11-09; ScreenerIndicatorEligibility); a side must name a comparison symbol (a blank one is refused before the scan), daily bars only'
    backtest: 'offered in the Backtest window and the MCP backtest tools (BacktestRunIndicatorEligibility): daily bars only, a side must name a comparison symbol'
    scatter: 'not offered and refused: both types are in BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes'
    training_wizard: 'not offered in the feature picker and refused by the training export (IndicatorChannelExporter, Daily and prepared paths) through the same BacktestIndicatorEligibility rule'
  decision_record:
    decided: '2026-10-28, owner'
    D1: 'A is the chart symbol, B is the comparison symbol (option D1-a)'
    D2: 'names PairRatio and PairSpread (option D2-a)'
    D3: 'both types are listed in SynchronousCalculationUnsupportedTypes (the Backtest refused them until 2026-12-10, when BacktestRunIndicatorEligibility lifted the two-symbol types; the list itself is unchanged); enabling the Screener for all seven two-symbol types was a separate feature (option D3-a) and is done: the seven are RollingBeta, RollingAlpha, RollingRSquared, CointegrationSpread, PairRatio, PairSpread and Ratiocator; CrossTickerDtw (added 2026-11-09) is enabled by the same rule, which makes eight. Conditions that were met before enabling: the two-symbol L2 causality test (L2_TwoTickerIndicatorCausalityTests, primary and comparison poisoned separately), the Ratiocator date alignment (0522) and the full-history rule for NormalizedRatio'
    D3_w: 'the reason sentence of that list was reworded in API_SPECIFICATION.md and SA_AI_INTEGRATION.md (option D3-w-reword)'
    options_file: 'the internal decision options file of the pair ratio and spread work'
```

---

## CrossTickerDtw

### 📋 Overview

```yaml
id: indicators_formulas_0542
kind: formula
scope: CrossTickerDtw (2-Symbol Comparison DTW) / 📋 Overview
definition:
  name: "CrossTickerDtw"
  display_name: "Cross-Ticker DTW"
  category: "Statistics/Econometrics (Math)"
  panel: "sub-chart"
  description: "Indicator that nonlinearly time-aligns price waveforms between 2 symbols using Dynamic Time Warping and computes waveform similarity or normalized DTW distance."
```

### Formulas

```yaml
id: indicators_formulas_0543
kind: formula
scope: CrossTickerDtw (2-Symbol Comparison DTW) / 🧮 Formulas
definition:
  preprocessing:
    alignment: "Joins primary symbol A and secondary symbol B by exact calendar date match via PriceDataHelper.ExtractDateAlignedPriceSeries. The input it receives holds shared dates only (indicators_formulas_0611)."
    normalization: "Z-Score normalization (average 0, standard deviation 1) within each rolling window (size N = Period). Returns distance 0 and similarity 1.0 when both symbols have zero variance, and null when only one side has zero variance."
  dtw_algorithm:
    engine: "StockAnalyzer.Core.MathUtils.DtwMath.Calculate"
    cost_matrix: "d(i, j) = |z_A[i] - z_B[j]|"
    warping_window: "Sakoe-Chiba band (|i - j| <= WarpingRadius). Unconstrained when WarpingRadius = -1."
    dp_recursion: "D(i, j) = d(i, j) + min(D(i-1, j), D(i, j-1), D(i-1, j-1))"
    normalization_length: "L = 2 * N (or cumulative warping path length K)"
    distance: "NormalizedDistance = D(N, N) / L"
    similarity: "SimilarityScore = 1.0 / (1.0 + NormalizedDistance)"
```

### 📋 Parameters and Output Series

```yaml
id: indicators_formulas_0544
kind: formula
scope: CrossTickerDtw (2-Symbol Comparison DTW) / 📋 Parameters and Output Series
definition:
  parameters:
    - {name: Period, type: int, default: 20, range: "[5, 200]", meaning: "Rolling computation window size"}
    - {name: ComparisonSymbol, type: string, default: "", meaning: "Comparison target benchmark symbol code (required)"}
    - {name: OutputMode, type: DtwOutputMode, default: Distance, meaning: "Selection of main output series (0 - Distance, 1 - Similarity)"}
    - {name: WarpingRadius, type: int, default: 3, range: "[-1, 50]", meaning: "Sakoe-Chiba band width (-1 is unconstrained)"}
    - {name: PriceSource, type: PriceType, default: Close, meaning: "Price source of the primary symbol"}
    - {name: ComparisonPriceSource, type: PriceType, default: Close, meaning: "Price source of the comparison symbol"}
  output_series:
    - {name: Main, meaning: "Primary series according to OutputMode (distance or similarity)"}
    - {name: NormalizedDistance, meaning: "Normalized DTW distance [0.0, +inf)"}
    - {name: SimilarityScore, meaning: "Similarity score [0.0, 1.0]"}
  chart_suppression: "Suppresses simultaneous drawing of NormalizedDistance and SimilarityScore via IndicatorChartSuppression and draws only Main"
```

---

## PACF

### 📋 Overview

```yaml
id: indicators_formulas_0545
kind: formula
scope: PACF (Partial Autocorrelation Function) / 📋 Overview
definition:
  name: "PACF"
  display_name: "Partial Autocorrelation Function"
  category: "Statistics/Econometrics (Math)"
  panel: "sub-chart"
  description: "Econometrics indicator that computes pure lag k correlation with intermediate lag effects of a time series removed using Levinson-Durbin recursion."
```

### Formulas

```yaml
id: indicators_formulas_0546
kind: formula
scope: PACF (Partial Autocorrelation Function) / 🧮 Formulas
definition:
  sample_autocovariance:
    formula: "gamma[j] = (1 / N) * sum_{t=j}^{N-1} (x[t] - mu) * (x[t-j] - mu)"
  levinson_durbin_recursion:
    order_1: "phi_{1,1} = gamma[1] / gamma[0], v_1 = gamma[0] * (1 - phi_{1,1}^2)"
    order_m: "phi_{m,m} = (gamma[m] - sum_{j=1}^{m-1} phi_{m-1,j} * gamma[m-j]) / v_{m-1}"
    update: "phi_{m,j} = phi_{m-1,j} - phi_{m,m} * phi_{m-1,m-j}"
    variance_update: "v_m = v_{m-1} * (1 - phi_{m,m}^2)"
  pacf_at_lag: "alpha(k) = phi_{k,k}"
  confidence_bands:
    bartlett_constant: 1.959963984540054
    upper_band: "+1.959963984540054 / sqrt(N)"
    lower_band: "-1.959963984540054 / sqrt(N)"
  runtime_guards: "When gamma[0] <= 1e-12 or v <= 1e-12, returns 0.0 to avoid division by zero. Clamps the result to [-1.0, 1.0]."
```

### 📋 Parameters and Output Series

```yaml
id: indicators_formulas_0547
kind: formula
scope: PACF (Partial Autocorrelation Function) / 📋 Parameters and Output Series
definition:
  parameters:
    - {name: Period, type: int, default: 50, range: "[10, 500]", meaning: "Rolling sample size N"}
    - {name: Lag, type: int, default: 1, range: "[1, 50]", meaning: "Lag k at which to evaluate partial autocorrelation (k < Period)"}
    - {name: CalculationMode, type: CorrelationCalculationMode, default: PriceLevel, meaning: "Input series transformation mode (PriceLevel, LogReturn, Difference)"}
    - {name: PriceSource, type: PriceType, default: Close, meaning: "Price source"}
  output_series:
    - {name: Main, meaning: "Partial autocorrelation coefficient at lag k [-1.0, 1.0]"}
    - {name: UpperConfidenceBand, meaning: "Bartlett 95% upper confidence bound (+1.96 / sqrt(N))"}
    - {name: LowerConfidenceBand, meaning: "Bartlett 95% lower confidence bound (-1.96 / sqrt(N))"}
```

---

## RankCorrelation

### 📋 Overview

```yaml
id: indicators_formulas_0548
kind: formula
scope: RankCorrelation (Rank Correlation) / 📋 Overview
definition:
  name: "RankCorrelation"
  display_name: "Rank Correlation"
  category: "Statistics/Econometrics (Math)"
  panel: "sub-chart"
  description: "Nonparametric rank correlation indicator that evaluates nonlinear monotonic relationships between 2 series. Supports Spearman rho (rho) and Kendall tau-b (tau-b)."
```

### Formulas

```yaml
id: indicators_formulas_0549
kind: formula
scope: RankCorrelation (Rank Correlation) / 🧮 Formulas
definition:
  fractional_mid_ranks:
    method: "ComputeMidRanks"
    logic: "rank[k] = 1.0 + count(values[j] < values[k]) + 0.5 * count(values[j] == values[k], j != k)"
    tolerance: "IEEE 754 zero tolerance 1e-12"
  spearman_rho:
    formula: "r_s = Cov(R_X, R_Y) / sqrt(Var(R_X) * Var(R_Y))"
    tie_adjustment: "Fully auto-adjusted even with many ties because it is computed as a direct Pearson correlation on rank vectors."
  kendall_tau_b:
    formula: "tau_b = (P - Q) / sqrt((n0 - n1) * (n0 - n2))"
    concordance: "P = concordant pair count, Q = discordant pair count"
    ties: "n0 = n * (n - 1) / 2, n1 = sum(t_i * (t_i - 1) / 2), n2 = sum(u_j * (u_j - 1) / 2)"
```

### 📋 Parameters and Output Series

```yaml
id: indicators_formulas_0550
kind: formula
scope: RankCorrelation (Rank Correlation) / 📋 Parameters and Output Series
definition:
  parameters:
    - {name: Period, type: int, default: 20, range: "[5, 200]", meaning: "Rolling computation window size"}
    - {name: Method, type: RankCorrelationMethod, default: Spearman, meaning: "Rank correlation calculation method (0 - Spearman, 1 - Kendall)"}
    - {name: ComparisonSymbol, type: string, default: "", meaning: "Comparison target symbol code. When empty, falls back to price vs volume correlation of the same symbol"}
    - {name: PriceSource, type: PriceType, default: Close, meaning: "Price source of the primary symbol"}
    - {name: ComparisonPriceSource, type: PriceType, default: Close, meaning: "Price source of the comparison symbol"}
  output_series:
    - {name: Main, meaning: "Rank correlation coefficient [-1.0, 1.0]"}
  zero_baseline: "Draws a zero baseline at Y=0 via IncludeZeroBaseline = true"
```

---

## VaR / CVaR

### 📋 Overview

```yaml
id: indicators_formulas_0552
kind: formula
scope: VaR / CVaR (Value at Risk / Expected Shortfall) / 📋 Overview
definition:
  name: "VaR / CVaR"
  display_name: "VaR / CVaR"
  category: "Volatility"
  panel: "sub-chart"
  description: "Historical-method risk indicator. Rate of return at the lower (1 - ConfidenceLevel) point of the most recent Period simple rates of return (VaR) and the average of rates of return up to that point (CVaR). Unit is rate of return (decimal, -0.02 is -2%)."
```

<a id="formulas-and-missing-rules"></a>

### Formulas
**Also covers:** Missing Rules.

```yaml
id: indicators_formulas_0553
kind: formula
scope: VaR / CVaR (Value at Risk / Expected Shortfall) / 🧮 Formulas and Missing Rules
definition:
  return:
    formula: "r[k] = (P[k] - P[k-1]) / P[k-1]  (k = 1 .. Count-1)"
    missing_rule: "r[k] is null when the previous bar or current bar price is missing, or when the previous bar price is less than or equal to 0. Not treated as a 0% day (same rule for VaR and CVaR)."
  window:
    definition: "The window for bar i (i >= Period) consists of Period items r[i-Period+1] .. r[i]."
    null_rule: "If there is even 1 null rate of return inside the window, the output for that bar is null. Bars with i < Period are also null."
  var:
    formula: "Sorts the window in ascending order and takes the value at index = clamp(floor((1 - ConfidenceLevel) * Period), 0, Period - 1)"
  cvar:
    formula: "Using the same order and index, the average of the first index + 1 rates of return"
  history: "Previously, CVaR continued calculation by treating the rate of return as 0 when the previous bar price was 0 or null. Aligned to the same rule (null) as VaR."
```

### 📋 Parameters and Output Series

```yaml
id: indicators_formulas_0554
kind: formula
scope: VaR / CVaR (Value at Risk / Expected Shortfall) / 📋 Parameters and Output Series
definition:
  parameters:
    - {name: Period, type: int, default: 20, range: "[1, 1000]", meaning: "Number of rates of return in the window (bar count)"}
    - {name: ConfidenceLevel, type: double, default: 0.95, range: "(0, 1)", meaning: "Confidence level"}
    - {name: PriceSource, type: PriceType, default: Close, meaning: "Price source"}
  parameter_object: "VaR and CVaR use the same CoreCVarParameter. Because VaR does not match the naming rule, the indicator class overrides GetDefaultSettings() to return the same type and initial value as the registered item in DefaultCoreIndicatorSettings."
  output_series:
    - {name: Main, meaning: "VaR is the rate of return at the lower quantile of the window, and CVaR is its average (both in rate of return units)"}
  implementation: "On 2026-11-13, window reading and ascending sorting were consolidated into RollingTailMath. Uses 1 buffer per Calculate call (stack when Period is less than or equal to 256, and ArrayPool when greater). Output is unchanged from before (verified by comparing all values), and allocations for 5000 bars with Period 20 decreased from approximately 2.1 MB to approximately 0.24 MB for VaR and from approximately 11.5 MB to approximately 0.24 MB for CVaR."
```

---

## KST (Know Sure Thing)

```yaml
id: indicators_formulas_0555
kind: formula
scope: KST (Know Sure Thing) / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: Know Sure Thing by Pring. Momentum oscillator that smooths 4 rates of change (ROC) individually with simple moving averages and sums them with weights 1, 2, 3, 4.
  - subject: Output Unit
    value: oscillator (weighted sum of ROC, percentage-based).
  - subject: Main
    value: KST = SMA(ROC1, Sma1) + 2 × SMA(ROC2, Sma2) + 3 × SMA(ROC3, Sma3) + 4 × SMA(ROC4, Sma4). ROC = (P - P_n) / P_n × 100. Default is ROC 10, 15, 20, 30 and SMA 10, 10, 10, 15. If out of the 4, even 1 has no value, the bar is null.
  - subject: Signal
    value: Signal = simple moving average of KST (Main) over SignalPeriod bars (Pring). Default for SignalPeriod is 9 (range [1, 1000]). Windows where Main contains null are null. The result always includes 2 series, Main and Signal (Decision U-03=C).
```

```yaml
id: indicators_formulas_0556
kind: formula
scope: KST (Know Sure Thing) / 📋 Parameters and Output Series
definition:
  items:
  - subject: Parameters
    value: Roc1 through Roc4 and Sma1 through Sma4 (as conventionally defined), SignalPeriod (default 9), ShowSignal (default false). Parameter class is CoreKstParameter.
  - subject: ShowSignal
    value: Toggles only chart line drawing. When false (default), excludes the Signal line, crossover markers, and inclusion in the sub-panel vertical axis range from the chart and AI chart images. Does not exclude the Signal series from calculation results, and it remains usable in the data window, Screener, and backtest regardless of ShowSignal. The check is centralized in IndicatorChartSuppression.IsSuppressed(type, seriesName, parameter).
  - subject: Output Name
    value: Output names in the Screener, backtest, and registration dialog are KST (conventional alias for Main) and Signal. Saved output name KST continues to refer to Main as before.
  - subject: Default Color
    value: Main = RSI color constant, Signal = MACD signal line color constant (no new color constant is created. Decision U-01=A).
  - subject: Warm-up
    value: GetRequiredWarmupBars is the bar count for Main (maximum of Roc + Sma) plus the bar count for Signal (SignalPeriod - 1, lower bound 0), with a default of 45 + 8 = 53 bars. Using extended lookback (EnableExtendedLookbackForIndicators) prevents the first part of Signal from becoming null at the left edge of the displayed range. On 2026-11-13, revised the declaration that had previously been based only on Main (owner approval).
```

---

## Anchored VWAP

```yaml
id: indicators_formulas_0557
kind: formula
scope: Anchored VWAP / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: Volume-weighted average price accumulated from the anchor (starting point) bar.
  - subject: Output unit
    value: price-native (same unit as price). Price is fixed to Typical Price (High + Low + Close) / 3 (has no PriceSource so outputs of saved settings do not change). Because price is computed from candlesticks, it never becomes null, and the VWAP null-price rule (U-05) does not apply.
  - subject: Formulas
    value: VWAP = Σ (TP × V) / Σ V accumulated continuously from the anchor bar through the current bar with no session, daily, weekly, monthly, or yearly reset (`ResetPeriod` is not exposed). Returns null before the anchor and while cumulative volume is 0.
  - subject: Negative volume and difference from the drawing tool (2026-11-15, plan 12 T2, decision D-6=B)
    value: Bars with volume less than 0 are treated as volume 0 (in the numerator, denominator, and sum of 2nd powers, all using max(0, V)). Outputs do not change for inputs where all volumes are greater than or equal to 0. When the anchor bar has volume 0 (cumulative volume is 0), this indicator returns null. VolumeAnalysis.CalculateAnchoredVwap and CalculateAnchoredVwapWithDeviation used by the drawing tool AnchoredVwapObject return Typical Price while cumulative volume is 0 (to secure the starting point for drawing). This difference is intentional, and the drawing tool side does not clamp negative volume.
  - subject: Screener load count
    value: AnchoredVWAP is a full-history indicator in ScreenerHistoryRequirements (count 0).
  - subject: How the anchor is determined
    value: If AnchorDate (yyyy-MM-dd, default empty) is not empty, the first bar whose Timestamp date is greater than or equal to AnchorDate (binary search). Specifying a market holiday anchors to the next business day bar. A date after the final bar produces null for all bars. An invalid format causes Validate to throw ArgumentOutOfRangeException (AnchorDate). If AnchorDate is empty, uses AnchorIndex (bar index, default 0) as in the conventional behavior.
  - subject: Bands (ShowBands, default false)
    value: Computes and includes UpperBand and LowerBand in the result only when ShowBands is true. UpperBand = VWAP + StdDevMultiplier × σ, LowerBand = VWAP - StdDevMultiplier × σ, σ = √max(0, Σ V×(TP - VWAP)^2 / Σ V) (sum from the anchor bar through the current bar). Computed in the same sequential form as VWAP (Σ TP^2×V / Σ V - VWAP^2, or 0 if negative). StdDevMultiplier defaults to 2.0 (range [0.1, 10.0]). When ShowBands is false, the result contains Main only, and bands do not appear as output candidates in the Screener, backtest, or registration dialog.
```

```yaml
id: indicators_formulas_0558
kind: formula
scope: Anchored VWAP / 📋 Parameters and Registration
definition:
  items:
  - subject: Parameters
    value: AnchorIndex (default 0), AnchorDate (default empty), ShowBands (default false), StdDevMultiplier (default 2.0). The parameter class is CoreAnchoredVwapParameter. Because the casing of the class name does not match the naming convention, the indicator class overrides GetDefaultSettings() to return the same type.
  - subject: Display name
    value: "If AnchorDate is present, appends the date such as AnchoredVWAP (2026-09-16). If there is no date and AnchorIndex is 0 (anchor unspecified), nothing is appended (same for short name). If there is no date and AnchorIndex is greater than or equal to 1, appends `(Idx: n)`."
  - subject: Default settings
    value: Added an item to DefaultCoreIndicatorSettings (Volume, Overlay). SeriesColors sets Main = Cyan, and UpperBand and LowerBand = the same colors as the upper and lower bands of Bollinger Bands.
  - subject: Timeframe
    value: On the weekly and monthly side, the Screener outputs no value (same as conventional behavior).
```

---

## Chandelier Exit

```yaml
id: indicators_formulas_0559
kind: formula
scope: Chandelier Exit / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: "Chandelier Exit by Charles LeBeau. 2 trailing stops consisting of a line lowered by a multiple of ATR from the high inside the window (for longs) and a line raised by a multiple of ATR from the low inside the window (for shorts)."
  - subject: Output unit
    value: "price-native (same unit as price). Overlaid on the main chart."
  - subject: Main (long stop)
    value: "Main = HH - Multiplier × ATR. HH = maximum value of High over Period bars (including the current bar)."
  - subject: ShortStop (short stop)
    value: "ShortStop = LL + Multiplier × ATR. LL = minimum value of Low over Period bars (including the current bar)."
  - subject: ATR
    value: "Value computed by CoreAtrIndicator (Wilder method) over Period bars. The first value is at bar index Period."
  - subject: Direction retention and ratcheting
    value: "Not performed (decision D-13=A). The 2 lines move up and down directly following changes in window extremes and ATR. Versions that retain direction and ratchet are platform-specific script variants and are not defined here."
  - subject: Missing rules
    value: "For any bar where any of HH, LL, or ATR is null, both Main and ShortStop are null. Does not substitute 0. The bar index of the first value is Period. Output length equals the number of candlesticks."
  - subject: Causality
    value: "The value at bar t is computed only from bars up to and including t."
```

```yaml
id: indicators_formulas_0560
kind: formula
scope: Chandelier Exit / 📋 Parameters and Output Series
definition:
  items:
  - subject: Parameters
    value: "Period (int, default 22, range [1, 1000], unit is bars), Multiplier (decimal, default 3.0, range [0.1, 20.0]). The parameter class is CoreChandelierExitParameter."
  - subject: Output series and output names
    value: "Main (output name LongStop is an alias for Main) and ShortStop. The alias exists because automatic output name detection enumerates public properties, preventing the inability to select the long stop by name if only ShortStop were listed."
  - subject: Default settings
    value: "Added an item to DefaultCoreIndicatorSettings (Trend, Overlay). SeriesColors sets Main = SmaColor and ShortStop = StochDColor (decision U-01=A, no new color constants are created)."
  - subject: Registration
    value: "Screener is in the Trend group. Training Wizard normalization default is WindowMinMax (price-unit series). Not included in the backtest eligibility list (single symbol, causal)."
  - subject: Warm-up
    value: "GetRequiredWarmupBars = Period."
```

---

## T3 Moving Average (Tillson T3)

```yaml
id: indicators_formulas_0561
kind: formula
scope: T3 Moving Average / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: "T3 by Tim Tillson (1998). A moving average that combines 6 stages of exponential moving average (EMA) weighted by volume factor v, smoothing while suppressing lag."
  - subject: Output unit
    value: "price-native (same unit as price). Overlaid on the main chart."
  - subject: Formulas
    value: "e1 = EMA(P, Period), e2 = EMA(e1, Period), ... e6 = EMA(e5, Period). c1 = -v^3, c2 = 3v^2 + 3v^3, c3 = -6v^2 - 3v - 3v^3, c4 = 1 + 3v + v^3 + 3v^2. Main = c1 × e6 + c2 × e5 + c3 × e4 + c4 × e3. P is the PriceSource price (default Close)."
  - subject: EMA definition
    value: "Shared IndicatorCalculationHelper.CalculateEmaWithNulls. Seeds with the simple average of the first Period non-null inputs, with multiplier 2 / (Period + 1). A null input sets that bar to null while retaining state."
  - subject: Properties
    value: "c1 + c2 + c3 + c4 = 1 (independent of v). Therefore, a constant-value series produces the same value, and when Period = 1, Main = P. When v = 0, Main = e3 (3-stage EMA)."
  - subject: Missing rules
    value: "Bars where e6 is null are null. For an input without missing values, the bar index of the first value is 6 × (Period - 1). Output length equals the input length."
  - subject: Causality
    value: "The value at bar t is computed only from bars up to and including t. Can accept the output of another indicator as input (CalculateSeries)."
```

```yaml
id: indicators_formulas_0562
kind: formula
scope: T3 Moving Average / 📋 Parameters and Output Series
definition:
  items:
  - subject: Parameters
    value: "Period (int, default 5, range [1, 1000], unit is bars), VolumeFactor (decimal, default 0.7, range [0.0, 1.0]). The parameter class is CoreT3Parameter."
  - subject: Output series
    value: "Main only."
  - subject: Default settings
    value: "Added an item to DefaultCoreIndicatorSettings (Trend, Overlay). SeriesColors sets Main = SmaColor."
  - subject: Registration
    value: "Screener is in the Trend group. Training Wizard normalization default is WindowMinMax."
  - subject: Warm-up
    value: "GetRequiredWarmupBars = 6 × (Period - 1)."
```

---

## McGinley Dynamic

```yaml
id: indicators_formulas_0563
kind: formula
scope: McGinley Dynamic / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: "McGinley Dynamic by John R. McGinley. A moving average that automatically adjusts its tracking speed according to the deviation from price."
  - subject: Output unit
    value: "price-native (same unit as price). Overlaid on the main chart."
  - subject: Symbols
    value: "N = Period, k = Constant, P = PriceSource price (default Close), MD = internal output state."
  - subject: Initial value
    value: "At the first bar where N positive prices (not null and greater than 0) have accumulated, MD = average of those N values. Prior to that, null. Prices that are null or less than or equal to 0 are not counted, and the output at that bar is null (decision D-14=A+a')."
  - subject: Update (after initialization)
    value: "When P is null or less than or equal to 0, output is null and MD retains the previous value. When P is positive, r = P / MD_prev; if r is greater than 1,000,000, MD = MD_prev (to prevent decimal overflow. The increment is less than 1e-17 relative to MD_prev). Otherwise, den = k × N × r^4 (raising r to the power of 2 and then again to the power of 2); if den is less than 1, set it to 1, and MD = MD_prev + (P - MD_prev) / den."
  - subject: Defensive rules
    value: "If MD_prev is less than or equal to 0 (which normally does not occur because updates use only positive prices), output null, reset to uninitialized, and restart the procedure from the next bar."
  - subject: Missing rules
    value: "The bar index of the first value is Period - 1 for a series with only positive prices. Output length equals the input length."
  - subject: Causality
    value: "The value at bar t is computed only from bars up to and including t."
```

```yaml
id: indicators_formulas_0564
kind: formula
scope: McGinley Dynamic / 📋 Parameters, Output Series, and Characteristics
definition:
  items:
  - subject: Parameters
    value: "Period (int, default 14, range [1, 1000], unit is bars), Constant (decimal, default 0.6, range [0.1, 2.0]). The parameter class is CoreMcGinleyDynamicParameter."
  - subject: Output series
    value: "Main only."
  - subject: Characteristics (tracking during sharp rallies)
    value: "Because the denominator contains (P / MD)^4, if a sharp rally continues and the price moves far above MD, the denominator increases rapidly and MD stops tracking. To maintain tracking on volatile symbols, lower Constant (k) to around 0.3~0.1. The formula and default k = 0.6 are not changed (owner decision 2026-11-14, Option A). The parameter description in the UI (Description of Constant) states the same."
  - subject: Verification example
    value: "With Period = 14 and a series where price rises by 2.5 % per 1 bar for 160 bars (approximately 50 times), MD / price at bar 160 for Constant 0.6 is approximately 0.04, for 0.3 is approximately 0.80, and for 0.1 is approximately 0.98. Tests fix that Constant 0.6 is less than 0.1 and 0.3 is greater than 0.7."
  - subject: Default settings
    value: "Added an item to DefaultCoreIndicatorSettings (Trend, Overlay). SeriesColors sets Main = SmaColor."
  - subject: Registration
    value: "Screener is in the Trend group. Training Wizard normalization default is WindowMinMax."
  - subject: Warm-up
    value: "GetRequiredWarmupBars = Period - 1."
```

---

## TSI (True Strength Index)

```yaml
id: indicators_formulas_0565
kind: formula
scope: TSI (True Strength Index) / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: "True Strength Index by William Blau. The ratio of price change and its absolute value, each smoothed 2 times with EMA."
  - subject: Output unit
    value: "oscillator (range is -100 to 100). Displayed in a sub-panel with the vertical axis fixed from -100 to 100 and a zero reference line."
  - subject: Formulas
    value: "m[0] = null. For i >= 1, if both P[i] and P[i-1] are non-null, m[i] = P[i] - P[i-1]; otherwise null. a[i] = |m[i]|. PC = EMA(EMA(m, LongPeriod), ShortPeriod), APC = EMA(EMA(a, LongPeriod), ShortPeriod)."
  - subject: Main
    value: "Bars where PC or APC is null are null. Bars where APC = 0 are 0. Otherwise 100 × PC / APC."
  - subject: Signal and Histogram
    value: "Signal = EMA(Main, SignalPeriod). Histogram = Main - Signal (null if either is null). EMA uses shared CalculateEmaWithNulls (seeded with SMA)."
  - subject: Missing rules
    value: "For input with no missing values, the bar index of the first value of Main is 1 + (LongPeriod - 1) + (ShortPeriod - 1) (default 37). Signal and Histogram are delayed by SignalPeriod - 1 bars (default 43). Output length equals the number of candlesticks."
  - subject: Properties
    value: "A monotonically increasing series yields 100, a monotonically decreasing series yields -100, and a constant value yields 0."
  - subject: Value Range and Fixed Axis (2026-11-15, plan 12, decision D-4=A)
    value: "Main and Signal fall within [-100, 100]. The theoretical value range of Histogram = Main - Signal is [-200, 200]. The chart vertical axis is fixed at [-100, 100] and uses this range without inspecting data, so out-of-range Histogram bars are clipped (rare when periods are default 25, 13, 7). Scatter plot fixed axes are determined by ScatterAxisRangeResolver, and out-of-range outputs are registered in OutputsOutsideTheirRange to use an automatic axis. TSI Histogram did not exceed [-100, 100] on the ScatterAxisRangeResolverTests audit series (600 daily bars, 12000 weekly bars, step series) and is therefore not registered (14 green tests verified on 2026-11-15). Register it only if an audit detects an exceedance."
  - subject: Causality
    value: "The value at bar t is computed solely from bars up to and including t."
```

```yaml
id: indicators_formulas_0566
kind: formula
scope: TSI (True Strength Index) / 📋 Parameters and Output Series
definition:
  items:
  - subject: Parameters
    value: "LongPeriod (int, default 25), ShortPeriod (int, default 13), SignalPeriod (int, default 7). All have range [1, 1000] and unit bar. Parameter class is CoreTsiParameter."
  - subject: Output Series and Output Names
    value: "Main (output name TSI is an alias for Main), Signal, Histogram."
  - subject: Default Settings
    value: "Added item to DefaultCoreIndicatorSettings (Oscillator). SeriesColors are Main = RsiColor, Signal = MACD signal line color constant, and Histogram = MACD histogram color constant (up and down colors are also the same as MACD)."
  - subject: Registration
    value: "Screener is in the Oscillator group. Training Wizard normalization default is None (bounded oscillator)."
  - subject: Warm-Up
    value: "GetRequiredWarmupBars = 1 + (LongPeriod - 1) + (ShortPeriod - 1) + (SignalPeriod - 1)."
```

---

## Stochastic RSI

```yaml
id: indicators_formulas_0567
kind: formula
scope: Stochastic RSI / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: "Stochastic RSI by Tushar Chande and Stanley Kroll. Applies the Stochastic formula to RSI to show where RSI lies within its most recent high-low range."
  - subject: Output Unit
    value: "oscillator (range 0 to 100). The original definition is 0~1, and this implementation multiplies by 100 to express it as 0~100 (decision D-15=A). Displayed in a sub-panel with the vertical axis fixed from 0 to 100."
  - subject: RSI
    value: "Value computed by CoreRsiIndicator (Wilder method) over RsiPeriod bars using this indicator PriceSource (default Close). The first value is at bar index RsiPeriod."
  - subject: Raw Value
    value: "hi = maximum value of RSI over StochPeriod bars, lo = minimum value over the same window (null if the window contains null). raw = 100 × (RSI - lo) / (hi - lo). When hi = lo, uses the shared constant BoundedOscillatorNeutral (50). If any of RSI, hi, or lo is null, raw is null."
  - subject: Main (%K)
    value: "Main = KPeriod-bar simple moving average of raw."
  - subject: PercentD (%D)
    value: "PercentD = DPeriod-bar simple moving average of Main (series name is the same as existing Stochastic)."
  - subject: Missing Value Rules
    value: "The bar index of the first value of Main is RsiPeriod + (StochPeriod - 1) + (KPeriod - 1) (default 29), and PercentD is delayed by DPeriod - 1 bars (default 31). All bars are null for inputs with fewer than 2 bars. Output length equals the number of candlesticks."
  - subject: Properties
    value: "For constant prices, RSI is constant and hi = lo, so raw, Main, and PercentD are 50. On a bar where RSI is the maximum inside the window, raw = 100, and on the minimum bar, 0 (when smoothing is 1 bar)."
  - subject: Rounding Residual Removal
    value: "Although the average of values from 0 to 100 mathematically falls within 0 to 100, the shared simple moving average (rolling sum) can exceed the range by approximately 1e-26 due to decimal rounding (observed in the scatter plot axis audit series). To match the fixed-axis declaration, Main and PercentD clamp values less than 0 to 0 and values greater than 100 to 100. Values within range are unchanged."
  - subject: Causality
    value: "The value at bar t is computed solely from bars up to and including t."
```

```yaml
id: indicators_formulas_0568
kind: formula
scope: Stochastic RSI / 📋 Parameters and Output Series
definition:
  items:
  - subject: Parameters
    value: "RsiPeriod (default 14), StochPeriod (default 14), KPeriod (default 3), DPeriod (default 3). All are int, range [1, 1000], unit bar. Parameter class is CoreStochRsiParameter."
  - subject: Output Series and Output Names
    value: "Main (output name PercentK is an alias for Main, same as existing Stochastic), PercentD."
  - subject: Default Settings
    value: "Added item to DefaultCoreIndicatorSettings (Oscillator). The vertical axis is 0 to 100 using the same constants as Stochastic. SeriesColors are %K = StochKColor, %D = StochDColor (existing Stochastic 2-line definition. Because RsiColor and StochDColor are the same purple, the role colors from decision U-01=A are not used. Revised 2026-11-14)."
  - subject: Registration
    value: "Screener is in the Oscillator group. Training Wizard normalization default is None (bounded oscillator)."
  - subject: Warm-Up
    value: "GetRequiredWarmupBars = RsiPeriod + (StochPeriod - 1) + (KPeriod - 1) + (DPeriod - 1)."
```

---

## KVO (Klinger Volume Oscillator)

```yaml
id: indicators_formulas_0569
kind: formula
scope: KVO (Klinger Volume Oscillator) / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: "Klinger Volume Oscillator by Stephen Klinger. Difference between the short-term EMA and long-term EMA of Volume Force derived from price range and volume."
  - subject: Output Unit
    value: "volume force (dimension of volume × 100). Unbounded above and below, proportional to symbol volume. Displayed in a sub-panel with a zero reference line."
  - subject: Notation
    value: "hlc = H + L + C, dm = H - L."
  - subject: Trend T
    value: "For i >= 1, +1 if hlc[i] > hlc[i-1], otherwise -1. T[0] is undefined."
  - subject: Cumulative Value cm
    value: "cm[1] = dm[0] + dm[1]. For i >= 2, cm[i] = cm[i-1] + dm[i] if T[i] = T[i-1], otherwise cm[i] = dm[i-1] + dm[i]."
  - subject: Volume Force VF
    value: "VF[0] = null. For i >= 1, VF[i] = 0 if cm[i] = 0, otherwise VF[i] = V[i] × |2 × dm[i] / cm[i] - 1| × T[i] × 100 (decision D-16=A, 2026-11-13). Published formulas have 2 variants, |2 × (dm / cm) - 1| and 2 × ((dm / cm) - 1), and the former is adopted."
  - subject: Main
    value: "Main = EMA(VF, FastPeriod) - EMA(VF, SlowPeriod) (null if either is null). EMA uses the shared CalculateEmaWithNulls."
  - subject: Signal and Histogram
    value: "Signal = EMA(Main, SignalPeriod). Histogram = Main - Signal (null if either is null)."
  - subject: Missing Value Rules
    value: "Because VF starts at bar 1, the bar index of the first value of Main is max(FastPeriod, SlowPeriod) (default 55). Signal and Histogram are delayed by SignalPeriod - 1 bars (default 67). Relative ordering of FastPeriod and SlowPeriod is not validated. Output length equals the number of candlesticks."
  - subject: Causality
    value: "The value at bar t is computed solely from bars up to and including t."
```

```yaml
id: indicators_formulas_0570
kind: formula
scope: KVO (Klinger Volume Oscillator) / 📋 Parameters and Output Series
definition:
  items:
  - subject: Parameters
    value: "FastPeriod (default 34), SlowPeriod (default 55), SignalPeriod (default 13). All are int, range [1, 1000], unit bar. Parameter class is CoreKvoParameter."
  - subject: Output Series and Output Names
    value: "Main (output name KVO is an alias for Main), Signal, Histogram."
  - subject: Default Settings
    value: "Added item to DefaultCoreIndicatorSettings (Volume). SeriesColors are Main = Cyan, Signal = MACD signal line color constant, and Histogram = MACD histogram color constant (up and down colors are also the same as MACD)."
  - subject: Registration
    value: "Screener is in the Volume group. Training Wizard normalization default is WindowZScore (volume dimension with non-uniform units)."
  - subject: Warm-Up
    value: "GetRequiredWarmupBars = max(FastPeriod, SlowPeriod) + (SignalPeriod - 1)."
```

---

## Volume Profile Levels (Causal POC / VAH / VAL)

```yaml
id: indicators_formulas_0571
kind: formula
scope: Volume Profile Levels / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: "Time series of POC, VAH, and VAL computed solely from the window at each bar. Separate type from Volume Profile (for histogram display, treated as lookahead because 1 POC is copied to all bars), usable in Screener and backtest (decision D-04=A)."
  - subject: Output Unit
    value: "price-native (same unit as price). Overlaid on the main chart. Does not return CustomData (does not draw a histogram)."
  - subject: Window
    value: "The window at bar t (t >= Period - 1) consists of Period bars from t - Period + 1 to t. For t < Period - 1, all 3 series are null."
  - subject: Profile
    value: "Same rules as Volume Profile (VolumeAnalysis.CalculateProfile). Price range = low to high of the window, bin width = range / RowCount (MinBinSize if 0), and a candlestick touches all bins where UpperBound >= Low and LowerBound <= High. Proportional divides volume by the number of touched bins using integer division and adds to each bin; Full adds the entire volume to each bin."
  - subject: Main (POC)
    value: "Price of the bin with maximum volume (bin center). Ties go to the lowest bin."
  - subject: VAH and VAL
    value: "Upper and lower bounds of the Value Area. Starting from POC, adds the neighboring bin with higher volume (upper bin on ties) until the sum reaches target volume or both neighbors have volume 0. Target volume = (long)((long)totalVolume × ValueAreaPercentage) when total volume is less than or equal to long.MaxValue, and decimal.Truncate(totalVolume × ValueAreaPercentage) when it is greater than long.MaxValue (2026-11-15, plan 12 T3, decision D-14=A. Previously the latter threw OverflowException and failed the entire indicator. Results for inputs less than or equal to long.MaxValue are unchanged). VAH = upper bound of the highest bin, VAL = lower bound of the lowest bin."
  - subject: Missing Value Rules
    value: "When all bars in the window have the same price (low = high), all 3 series are null (when CalculateProfile returns no bins). A window where all volumes are 0 yields the price, upper bound, and lower bound of the lowest bin, same as CalculateProfile. Output length equals the number of candlesticks."
  - subject: Causality
    value: "The value at bar t is computed solely from bars up to and including t. Not added to the non-causal list in BacktestIndicatorEligibility (VolumeProfile and TimeAtPrice remain on the list as before). No time-series version of Time at Price is created (decision U-07=A)."
```

```yaml
id: indicators_formulas_0572
kind: formula
scope: Volume Profile Levels / 📋 Parameters, Output Series, and Implementation
definition:
  items:
  - subject: Parameters
    value: "Period (int, default 200, range [2, 1000], bars), RowCount (int, default 50, range [5, 200]), Mode (VolumeDistributionMode, default Proportional), ValueAreaPercentage (decimal, default 0.70, range [0.10, 0.99], default matches ChartConstants.DefaultValueAreaPercent). Parameter class is CoreVolumeProfileLevelsParameter."
  - subject: Output Series and Output Names
    value: "Main (output name POC is an alias for Main), VAH, VAL."
  - subject: Default Settings
    value: "Added item to DefaultCoreIndicatorSettings (Chart, Overlay). SeriesColors are Main = SmaColor, and VAH and VAL = the same colors as the upper and lower bands of Bollinger Bands (1 Bands item)."
  - subject: Registration
    value: "Screener is in the Chart group. Training Wizard normalization default is WindowMinMax (price level)."
  - subject: Implementation (Zero Allocation)
    value: "Added new array-writing functions FillProfile, FindPointOfControlIndexFromVolumes, and ComputeValueArea, plus bin-boundary helper functions BinLowerBound, BinUpperBound, and BinPrice to VolumeAnalysis. Existing CalculateProfile, FindPointOfControl, and CalculateValueArea are unchanged. 1 bin array per Calculate call (stack for RowCount less than or equal to 256, ArrayPool when greater). Zero allocations inside the bar loop."
  - subject: Parity with Existing Functions
    value: "Tests (VolumeAnalysisSpanTests) verify exact parity with existing functions for all bin volumes, bin boundaries and prices, POC, VAH, and VAL across all windows using 300 bars with a fixed random seed and 4 configurations. The only difference is abnormal input where volume exceeds long (existing throws with checked, while the new functions retain decimal and compute the Value Area target volume in decimal when the sum exceeds long; implementation aligned to specification on 2026-11-15). Proportional integer division (long volume / touched bin count, truncated) follows the same rule as existing CalculateProfile, so bars with volume less than the touched bin count are not allocated to any bin (decision D-13=A, unchanged)."
  - subject: Measurements
    value: "Approximately 0.6 seconds for 1 Calculate call on 5000 bars with default parameters. Allocations other than the result list are approximately 600 bytes."
  - subject: Warm-Up
    value: "GetRequiredWarmupBars = Period - 1."
```

---

## Parkinson Volatility

```yaml
id: indicators_formulas_0573
kind: formula
scope: Parkinson Volatility / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: "Volatility estimator by Parkinson (1980) based on the high and low range."
  - subject: Output Unit
    value: "Default is percentage per 1 bar (meaning does not change across timeframes; same unit as EGARCH). Annualized percentage when Annualize is true. Sub-panel. Unit differs from Garman Klass (unit is ratio)."
  - subject: Per-Bar Contribution
    value: "v_k = ln(H_k / L_k)^2 / (4 × ln 2). A bar is invalid if H_k is less than or equal to 0, L_k is less than or equal to 0, or v_k is not finite."
  - subject: Aggregation
    value: "RangeVolatilityMath.Rolling - null when i < Period - 1. Null if even 1 bar in window [i - Period + 1, i] is invalid. Otherwise σ = sqrt(max(0, Σv_k / Period)), output = σ × (sqrt(PeriodsPerYear) if Annualize else 1) × 100. Re-sums Period items on every bar for the window sum (avoids error accumulation from incremental updates)."
  - subject: Missing Value Rule
    value: "Bars where the result does not fit within the finite decimal range are also null. The output length equals the number of candlesticks (0 bars produces an empty success result)."
  - subject: Causality
    value: "The value at bar t is computed only from bars up to and including t."
```

```yaml
id: indicators_formulas_0574
kind: formula
scope: Parkinson Volatility / 📋 Parameters and Output Series
definition:
  items:
  - subject: Parameters
    value: "Period (int, default 20, range [2, 1000], bars), Annualize (bool, default false), PeriodsPerYear (int, default 252, range [1, 366], used only when Annualize is true. Users change this to 52 for weekly bars and 12 for monthly bars). The parameter class is CoreParkinsonVolatilityParameter (inherits from CoreRangeVolatilityParameterBase)."
  - subject: Output Series
    value: "Main only."
  - subject: Default Settings
    value: "Added an item to DefaultCoreIndicatorSettings (Volatility, sub-panel). SeriesColors uses Main = RsiColor (decision U-01=A)."
  - subject: Registration
    value: "Screener is in the Volatility group. Training Wizard normalization default is WindowZScore (decision Q1=B). Not added to the backtest eligibility list (single symbol, causal)."
  - subject: Relationship with Existing Indicators
    value: "Garman Klass and Yang Zhang are not modified. When a rolling estimator in the same unit is needed, use this indicator or Rogers-Satchell."
  - subject: Warm-up
    value: "GetRequiredWarmupBars = Period - 1."
```

---

## Rogers-Satchell Volatility

```yaml
id: indicators_formulas_0575
kind: formula
scope: Rogers-Satchell Volatility / 📋 Overview and Formulas
definition:
  items:
  - subject: Purpose
    value: "Volatility estimator by Rogers / Satchell (1991) using open, high, low, and close."
  - subject: Output Unit
    value: "Same as Parkinson. Default is percentage per 1 bar, or annualized percentage when Annualize is true. Sub-panel. Unit differs from Garman Klass (unit is ratio) (owner decision E-7 a, 2026-11-16 - unit is documented, and Garman Klass output is not changed)."
  - subject: Per-Bar Contribution
    value: "v_k = ln(H/C) × ln(H/O) + ln(L/C) × ln(L/O). A bar is invalid if any of O, H, L, C is less than or equal to 0, or if v_k is not finite. A negative v_k caused by inconsistent prices is used as a valid input in the window average."
  - subject: Aggregation
    value: "Same as Parkinson (RangeVolatilityMath.Rolling) - null if even 1 bar in the window is invalid, σ = sqrt(max(0, Σv_k / Period)), output = σ × (sqrt(PeriodsPerYear) if Annualize else 1) × 100."
  - subject: Working Arrays (owner decision E-8 a, 2026-11-16)
    value: "Parkinson and Rogers-Satchell rent working arrays for per-bar contribution (double) and valid flag (bool) from ArrayPool and write results directly to the caller list (ReadOnlySpan overload of RangeVolatilityMath.Rolling). Because rented arrays are not initialized to 0, only the valid flags are cleared with Array.Clear(valid, 0, count), and contributions are read only for valid bars. Output is identical to conventional behavior. Managed heap allocation for 1 computation of 5000 bars dropped from 165,720 bytes to 616 bytes."
  - subject: Missing Value Rule and Causality
    value: "Same as Parkinson. The bar index of the first value is Period - 1."
```

```yaml
id: indicators_formulas_0576
kind: formula
scope: Rogers-Satchell Volatility / 📋 Parameters and Output Series
definition:
  items:
  - subject: Parameters
    value: "Same as Parkinson (Period default 20 range [2, 1000], Annualize default false, PeriodsPerYear default 252 range [1, 366]). The parameter class is CoreRogersSatchellVolatilityParameter (inherits from CoreRangeVolatilityParameterBase)."
  - subject: Output Series
    value: "Main only."
  - subject: Default Settings and Registration
    value: "Added an item to DefaultCoreIndicatorSettings (Volatility, sub-panel, Main = RsiColor). Screener is in the Volatility group. Training Wizard normalization default is WindowZScore (decision Q1=B). Not added to the backtest eligibility list (single symbol, causal)."
  - subject: Warm-up
    value: "GetRequiredWarmupBars = Period - 1."
```

---

## MansfieldRS (Mansfield Relative Strength)

### 📋 Overview

```yaml
id: indicators_formulas_0577
kind: formula
scope: MansfieldRS (Mansfield Relative Strength) / 📋 Overview
definition:
  name: "MansfieldRS"
  display_name: "Mansfield RS"
  category: "Statistics/Econometrics (Math)"
  panel: "Sub-chart"
  unit: "Percentage (0-centered percentage deviation)"
  description: "Stan Weinstein-style relative strength indicator. Computes the deviation rate (%) of the date-matched price ratio (A / B) of primary symbol A and comparison symbol B from its simple moving average over the past Period bars."
  implementation: "StockAnalyzer.Core/Models/Indicators/Statistics/CoreMansfieldRSIndicator.cs (inherits from CorePairIndicatorBase); parameter CoreMansfieldRSParameter (inherits from CorePairParameterBase)."
```

### Formulas

```yaml
id: indicators_formulas_0578
kind: formula
scope: MansfieldRS (Mansfield Relative Strength) / 🧮 Formulas
definition:
  alignment:
    screener_and_core: "CorePairIndicatorBase references the bar of comparison symbol B matching each bar date of primary symbol A by calendar date (missing dates are null, no lookahead). Explicit series (_explicitSeriesB / CalculateSeriesCore) are tail-aligned."
    consumers: "Every consumer gives the indicator the shared bars of both symbols (indicators_formulas_0611); nothing is forward filled, and the chart, MCP, the Screener and the Backtest apply the same rule."
  formula:
    step1_ratio: "ratio_i = A_i / B_i (null when A_i or B_i is missing, or B_i == 0)"
    step2_baseline: "baseline_i = (1 / Period) * sum_{j = i - Period + 1}^{i} ratio_j (computed by direct summation per window rather than cumulative add/subtract to avoid history-length-dependent rounding error. null when i < Period - 1 or the window contains null)"
    step3_output: "Main_i = (ratio_i / baseline_i - 1) * 100 (null when baseline_i == 0 or on decimal OverflowException)"
  precision: "All decimal arithmetic. Output unit is percentage (above 0 indicates relative outperformance, and below it indicates relative underperformance)."
  causality: "Strictly causal (value at time t depends only on bars up to and including t, compliant with L2_TwoTickerIndicatorCausalityTests). Required warm-up bars GetRequiredWarmupBars = Period - 1."
```

### 🧱 Boundary Conditions

```yaml
id: indicators_formulas_0579
kind: formula
scope: MansfieldRS (Mansfield Relative Strength) / 🧱 Boundary Conditions
definition:
  edge_cases:
  - {id: E1, input: "ComparisonSymbol is empty (no comparison series)", output: "All bars null (also hidden on Chart; Screener / MCP rejects because comparison symbol is required)"}
  - {id: E2, input: "B_i == 0, or B_i is missing inside the input series", output: "ratio_i = null, and that bar plus subsequent bars containing that bar in [i - Period + 1 .. i] are null"}
  - {id: E2b, input: "a date on which comparison symbol B has no bar", output: "that bar has no value; it is not part of any window, because the input holds shared dates only (indicators_formulas_0611)"}
  - {id: E3, input: "baseline_i == 0", output: "Main_i = null (prevents division by zero)"}
  - {id: E4, input: "Comparing the same symbol and same PriceSource (A_i == B_i != 0)", output: "After warm-up completes, ratio_i = 1, baseline_i = 1, so Main_i = 0"}
  - {id: E5, input: "Bar count < Period", output: "All bars null (first valid value candidate is index Period - 1)"}
```

### 📋 Parameters, Output Series, and Eligibility

```yaml
id: indicators_formulas_0580
kind: formula
scope: MansfieldRS (Mansfield Relative Strength) / 📋 Parameters, Output Series, and Eligibility
definition:
  parameters:
    - {name: Period, type: int, default: 52, range: "[1, 1000]", meaning: "Moving average reference period for ratio A/B (bar count). Default matches Weinstein original weekly 52. Timeframe-independent; users change it to 200 or similar on daily charts."}
    - {name: ComparisonSymbol, type: string, default: '""', meaning: "Comparison benchmark symbol code (cannot be blank - Screener / sa_calculate_indicators)"}
    - {name: PriceSource, type: PriceType, default: Close, meaning: "Price type of primary symbol A"}
    - {name: ComparisonPriceSource, type: PriceType, default: Close, meaning: "Price type of comparison symbol B"}
  output_series:
    - {name: Main, meaning: "Mansfield RS (%). Drawn in sub-panel, IncludeZeroBaseline = true, default color RsiColor."}
  display_name: "Mansfield RS (Period[, COMPARISON][, A:PriceSource][, B:ComparisonPriceSource])"
  eligibility:
    backtest: "Allowed in the Backtest window and the MCP backtest tools via BacktestRunIndicatorEligibility (daily bar only, ComparisonSymbol required)."
    scatter_training: "Registered in BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes, so excluded from the scatter plot and the training feature picker."
    screener: "Allowed only in Screener via ScreenerIndicatorEligibility (ScreenerIndicatorGroup - Math, daily bar only, ComparisonSymbol required)."
```

---

## McClellanOscillator (Universe Breadth)

### 📋 Overview

```yaml
id: indicators_formulas_0581
kind: formula
scope: McClellanOscillator (Universe Breadth) / 📋 Overview
definition:
  name: "McClellanOscillator"
  display_name: "McClellan Oscillator"
  category: "Statistics/Econometrics (Math)"
  panel: "Sub-chart (Zero baseline enabled)"
  unit: "Symbol count dimension (Issue count)"
  universe_composition_note: "The universe (list/filter specified by UniverseGroupId) uses the current group composition (ITickerGroupResolver) and does not reflect historical constituent changes or delistings (caution for Survivorship Bias)."
  description: "Computes the McClellan Oscillator and Summation Index / A/D Line from market advance-decline counts (MarketBreadthCalculator) of symbols in a specified workspace group and aligns them to the bar dates of the displayed symbol."
  implementation: "StockAnalyzer.Core/Models/Indicators/Statistics/CoreMcClellanOscillatorIndicator.cs (implements IUniverseBreadthIndicator); parameter CoreMcClellanOscillatorParameter; date alignment and common validation MarketBreadthDateAligner; precomputation MarketBreadthSeriesProvider -> MarketBreadthCalculator."
```

### Formulas

```yaml
id: indicators_formulas_0582
kind: formula
scope: McClellanOscillator (Universe Breadth) / 🧮 Formulas
definition:
  breadth_basis:
    per_ticker_change: "Conforms to MarketBreadthCalculator.Calculate. Each symbol determines advance or decline by its own previous-bar change (Close_k vs Close_{k-1}) (the first bar k == 0 is excluded from aggregation). The union of trading dates across all symbols forms the date axis."
    date_axis_and_alignment: "The universe series normalizes TimeFrameAggregator.PeriodMatchDate(Timestamp, TimeFrame) to yyyy-MM-dd and retains it, mapping it by exact match to the PeriodMatchDate of each bar of the displayed symbol via MarketBreadthDateAligner.MapCandleIndices (unmatched dates are null)."
  formula:
    step1_net_advancers: "Net_t = A_t - D_t (number of advancing symbols minus declining symbols in the universe at time t)"
    step2_ema: "EMA_fast,t = IndicatorCalculationHelper.CalculateEma(Net, FastPeriod)_t, EMA_slow,t = IndicatorCalculationHelper.CalculateEma(Net, SlowPeriod)_t"
    step3_oscillator: "Main_t = EMA_fast,t - EMA_slow,t (has values only from the bar where both EMAs are valid onward)"
    step4_summation: "SummationIndex_t = Σ_{j <= t, Main_j != null} Main_j (cumulative sum starting from 0 at the first bar where Main is computed)"
    step5_adline: "AdLine_t = Σ_{j = 0}^{t} (A_j - D_j)"
  initial_seed:
    rule: "On the first universe date t = 0, all symbols have k == 0, so A_0 = D_0 = 0, and Net_0 = 0 enters the initial SMA seed of the EMA (by specification; conventional mode is not modified)."
    effect_on_constant_input: "For constant input Fast 19 / Slow 39 and Net = +100, the first output is approximately +1.92 rather than 0."
    effect_on_summation_index: "Due to cumulative summation starting from 0, a constant offset of approximately +44 remains under the same conditions."
    convergence: "The oscillator converges to less than 1 % in approximately 5 × SlowPeriod bars."
  precision: "EMA computation and final output series use decimal (conversion from double? turns non-finite values into null via IndicatorCalculationHelper.ToDecimalOrNull)."
  universe_source: "Computes full history for up to 500 symbols based on the current ITickerGroupResolver resolution result (DefaultMaxBreadthSymbols, filter evaluation limit DefaultMaxFilterEvaluationSymbols = 1000) in MarketBreadthSeriesProvider (LRU capacity 8) and injects it via SetUniverseBreadth through AnalysisPipelineService or ScreenerUniverseBreadthInspector."
  cache_key:
    version: "Includes IReadOnlyWorkspaceSource.GetVersion() (modification timestamp and size of the saved workspace file) in the cache key. Recomputes when watchlists or filter rules are saved."
    limit: "Because group resolution reads the saved file, unsaved in-memory edits are not reflected."
    data_sync: "Discarded via ClearCache() after data sync (GUI only)."
```

### 🧱 Boundary Conditions

```yaml
id: indicators_formulas_0583
kind: formula
scope: McClellanOscillator (Universe Breadth) / 🧱 Boundary Conditions
definition:
  edge_cases:
  - {id: E1, input: "UniverseGroupId is empty string, Guid.Empty, or _breadthResult is not injected", output: "All bars null for Main / SummationIndex / AdLine (ChartViewModel has a helper that dynamically binds the currently selected group in the Ticker tab when blank. This is standalone indicator behavior; MCP sa_calculate_indicators and sa_run_screener reject empty, whitespace, Guid.Empty, and non-GUID with INVALID_INDICATOR_PARAMETER before indicator calculation and do not auto-fill a group — call sa_list_ticker_groups to obtain valid workspace group GUIDs)"}
  - {id: E2, input: "UniverseGroupId is non-empty and not a valid GUID string", output: "CalculateCore throws ArgumentOutOfRangeException"}
  - {id: E3, input: "FastPeriod or SlowPeriod is out of range, or symbol bar date does not match any universe series date", output: "Out of range throws ArgumentOutOfRangeException; unmatched date bars are null"}
  - {id: E4, input: "Insufficient warm-up (Fast/Slow EMA not yet reached)", output: "Main and SummationIndex are null (AdLine holds cumulative integer values from the first universe date)"}
  - {id: E5, input: "FastPeriod >= SlowPeriod (each within its own range)", output: "Validate() and CalculateCore throw ArgumentOutOfRangeException for FastPeriod, and Calculate returns a failure result (equal values yield 0 for all bars, and a larger Fast inverts the sign. Values outside their own ranges fail with a range error first. Same rule as mcClellanFast < mcClellanSlow in MCP sa_calculate_market_breadth)"}
```

### 📋 Parameters, Output Series, and Eligibility

```yaml
id: indicators_formulas_0584
kind: formula
scope: McClellanOscillator (Universe Breadth) / 📋 Parameters, Output Series, and Eligibility
definition:
  parameters:
    - {name: UniverseGroupId, display_name: "List / Filter", type: string, default: '""', meaning: "Workspace group GUID of the target universe (obtainable via MCP sa_list_ticker_groups; all series null when empty string. Chart UI can dynamically inject the current group when blank)."}
    - {name: FastPeriod, type: int, default: 19, range: "[1, 500]", meaning: "Short-term EMA period (bar count, McClellanFastDefaultPeriod = 19). Must be strictly less than SlowPeriod (E5)."}
    - {name: SlowPeriod, type: int, default: 39, range: "[2, 1000]", meaning: "Long-term EMA period (bar count, McClellanSlowDefaultPeriod = 39)."}
  output_series:
    - {name: Main, meaning: "McClellan Oscillator (symbol count dimension). Drawn in sub-panel with zero baseline."}
    - {name: SummationIndex, meaning: "McClellan Summation Index (cumulative sum). Because the scale difference is large, chart drawing is suppressed by IndicatorChartSuppression and exposed only in DataWindow and Screener."}
    - {name: AdLine, meaning: "Advance-Decline Line (cumulative advance-decline difference). Same as above, chart drawing is suppressed by IndicatorChartSuppression and exposed only in DataWindow and Screener."}
  display_name: "McClellan Oscillator (FastPeriod, SlowPeriod)"
  eligibility:
    backtest_scatter: "Registered in BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes, so excluded from backtest, scatter plot, training feature picker, and forecast validation."
    screener: "Allowed only in Screener via ScreenerIndicatorEligibility (IsUniverseBreadthType) (ScreenerIndicatorGroup - Math). ScreenerService / RunScreenerTool pre-fetches via ScreenerUniverseBreadthInspector."
```

---

## MarketBreadth (Universe Market Breadth)

### 📋 Overview

```yaml
id: indicators_formulas_0585
kind: formula
scope: MarketBreadth (Universe Market Breadth) / 📋 Overview
definition:
  name: "MarketBreadth"
  display_name: "Market Breadth"
  category: "Statistics/Econometrics (Math)"
  panel: "Sub-chart"
  unit: "Varies by selected MetricMode (% / symbol count / ratio / cumulative volume difference)"
  universe_composition_note: "The universe (list/filter specified by UniverseGroupId) uses the current group composition (ITickerGroupResolver) and does not reflect historical constituent changes or delistings (caution for Survivorship Bias)."
  description: "Indicator that selects 1 series from major market breadth metrics (A/D ratio, ratio above MA, A/D line, net new highs, TRIN, CVI) for symbols in a specified workspace group to display and evaluate in a sub-panel."
  implementation: "StockAnalyzer.Core/Models/Indicators/Statistics/CoreMarketBreadthIndicator.cs (IUniverseBreadthIndicator implementation); parameter CoreMarketBreadthParameter / MarketBreadthMetricMode; common date alignment MarketBreadthDateAligner; precomputation MarketBreadthSeriesProvider -> MarketBreadthCalculator."
```

### Formulas

```yaml
id: indicators_formulas_0586
kind: formula
scope: MarketBreadth (Universe Market Breadth) / 🧮 Formulas
definition:
  alignment: "Maps by exact match to MarketBreadthResult.Series.Dates (yyyy-MM-dd from TimeFrameAggregator.PeriodMatchDate) via MarketBreadthDateAligner.MapCandleIndices; unmatched dates are null."
  modes:
    - mode: "AdRatio (0, Advance/Decline Ratio (%))"
      raw: "MarketBreadthCalculator.Series.AdRatio = (Σ_{i=t-AdRatioBars+1}^{t} A_i) / (Σ_{i=t-AdRatioBars+1}^{t} D_i) (null when t < AdRatioBars - 1 or ΣD_i == 0)"
      output: "Main_t = AdRatio_t * 100 (percentage % multiplied by IndicatorDefaultConstants.PercentScale)"
    - mode: "PctAboveMa (1, Percentage Above Moving Average (%))"
      raw: "MarketBreadthCalculator.Series.PctAboveMa = aboveSmaCount_t / validSmaCount_t (null when validSmaCount_t == 0; checked per symbol by Close > SMA(Close, MaBars))"
      output: "Main_t = PctAboveMa_t * 100 (percentage % in [0, 100])"
    - mode: "AdLine (2, Advance-Decline Line)"
      output: "Main_t = Σ_{j=0}^{t} (A_j - D_j) (integer cumulative, symbol-count dimension)"
    - mode: "NetNewHighs (3, Net New Highs)"
      raw: "For RollingMax / RollingMin over the past HighLowBars bars, under windowHigh > windowLow (flat window exclusion rule D-10), aggregates Close >= windowHigh as new highs and Close <= windowLow as new lows"
      output: "Main_t = newHighs_t - newLows_t (null when eligibleHighLowCount_t == 0, symbol-count dimension)"
    - mode: "Trin (4, Arms Index (Trading Index))"
      output: "Main_t = (A_t / D_t) / (UpVol_t / DownVol_t) (null when any of D_t == 0, DownVol_t == 0, UpVol_t == 0, dimensionless ratio)"
    - mode: "Cvi (5, Cumulative Volume Index)"
      output: "Main_t = Σ_{j=0}^{t} (UpVol_j - DownVol_j) (direct decimal addition, cumulative difference between advancing volume and declining volume)"
  precision: "Modes derived from double? (AdRatio, PctAboveMa, Trin) convert non-finite values to null and convert to decimal? via IndicatorCalculationHelper.ToDecimalOrNull, while integer/decimal modes store values preserving precision."
  universe_source: "As with McClellanOscillator, injects precomputed results from MarketBreadthSeriesProvider (maximum 500 symbols, LRU capacity 8) using the current ITickerGroupResolver group configuration."
```

### 🧱 Boundary Conditions

```yaml
id: indicators_formulas_0587
kind: formula
scope: MarketBreadth (Universe Market Breadth) / 🧱 Boundary Conditions
definition:
  edge_cases:
  - {id: E1, input: "UniverseGroupId is an empty string, Guid.Empty, or _breadthResult is not injected", output: "All bars null (standalone indicator behavior. MCP sa_calculate_indicators and sa_run_screener reject empty, whitespace, Guid.Empty, and non-GUID values with INVALID_INDICATOR_PARAMETER before computation and do not auto-fill the group — call sa_list_ticker_groups to obtain valid workspace group GUIDs)"}
  - {id: E2, input: "UniverseGroupId is an invalid non-GUID string, MetricMode is an undefined enum value, or AdRatioBars / MaBars / HighLowBars is outside range [1, 1000]", output: "Throws ArgumentOutOfRangeException"}
  - {id: E3, input: "Mismatch between universe date and displayed symbol date, zero denominator (AdRatio / PctAboveMa / Trin), or insufficient warm-up", output: "Only the corresponding bar is null"}
```

### 📋 Parameters, Output Series, and Eligibility

```yaml
id: indicators_formulas_0588
kind: formula
scope: MarketBreadth (Universe Market Breadth) / 📋 Parameters, Output Series, and Eligibility
definition:
  parameters:
    - {name: UniverseGroupId, display_name: "List / Filter", type: string, default: '""', meaning: "Workspace group GUID of the target universe (obtainable via MCP sa_list_ticker_groups; all bars null when empty string. Chart UI can dynamically inject the current group when blank)."}
    - {name: MetricMode, display_name: "Metric Mode", type: MarketBreadthMetricMode, default: "AdRatio (Advance/Decline Ratio (%))", meaning: "Selectable in ascending order of official name in the UI via [EnumDisplaySort]. Switches the meaning and unit of the output series."}
    - {name: AdRatioBars, type: int, default: 20, range: "[1, 1000]", meaning: "Rolling sum window length (number of bars) in AdRatio mode."}
    - {name: MaBars, type: int, default: 50, range: "[1, 1000]", meaning: "Moving average period (number of bars) in PctAboveMa mode."}
    - {name: HighLowBars, type: int, default: 20, range: "[1, 1000]", meaning: "New high and new low decision window length (number of bars) in NetNewHighs mode."}
  output_series:
    - {name: Main, meaning: "Market breadth series for the selected MetricMode. Drawn on a sub-panel."}
  display_name: "Market Breadth (<MetricMode official name>)"
  display_name_lookback:
    rule: "AdRatio / PctAboveMa / NetNewHighs also display the period used (AdRatioBars / MaBars / HighLowBars)."
    format: "Market Breadth (<MetricMode official name>, <period>)"
    example: "Market Breadth (Percentage Above Moving Average (%), 50)"
    no_lookback: "AdLine / Trin / Cvi have no period and remain Market Breadth (<MetricMode official name>)."
    definition_site: "Single location in CoreMarketBreadthParameter.FormatDisplayName (1 place)"
  eligibility:
    backtest_scatter: "Registered in BacktestIndicatorEligibility.SynchronousCalculationUnsupportedTypes and excluded from backtest, scatter plot, training feature picker, and forecast verification."
    screener: "Permitted only in Screener via ScreenerIndicatorEligibility (IsUniverseBreadthType) (ScreenerIndicatorGroup - Math). ScreenerService / RunScreenerTool prefetches via ScreenerUniverseBreadthInspector."
```

---

## GrangerCausality (Bivariate Granger Causality & Engle DCC(1,1))

### 📋 Overview

```yaml
id: indicators_formulas_0589
kind: formula
scope: GrangerCausality / 📋 Overview & 🧮 Formulas
definition:
  name: "GrangerCausality"
  display_name: "Granger Causality"
  category: "Statistics/Econometrics (Math)"
  panel: "Sub-chart"
  unit: "Main / ReverseFStat / DirectionalDiff - F-statistic (dimensionless); DccCorrelation - correlation coefficient [-1, 1]"
  implementation: "StockAnalyzer.Core/MathUtils/GrangerDccMath.cs; StockAnalyzer.Core/Models/Indicators/Statistics/CoreGrangerCausalityIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 60, range: "[30, 500]"}
    - {name: LagOrder, type: int, default: 2, range: "[1, 5]", constraint: "(Period - LagOrder) - 2*LagOrder - 1 >= 5"}
  formulas:
    log_return: "r_t = ln(P_t / P_{t-1}) (when both series include intraday bar timestamps, aligns by strict Timestamp match via PriceDataHelper.ExtractDateAlignedPriceSeries to prevent same-day lookahead)"
    f_stat: "F = ((RSS_r - RSS_u) / p) / (RSS_u / df2), RSS_u = max(RSS_u, 1e-24); VAR(p) OLS is constructed on Z-standardized returns inside the window (0.0 for flat window std <= 1e-12), adds ridge λ=1e-9 only to slope diagonal components i >= 1 to retain intercept unbiasedness, and solves via ArimaMath.SolveLinearSystem"
    dcc_11: "Uses a fixed-parameter filter (λ=0.94 EWMA variance, EwmaSeedBars=10, α=0.05, β=0.90) to output the 1-step-ahead conditional correlation Q_{t|t-1} = (1 - α - β) Q̄ + α ε_{t-1} ε_{t-1}^T + β Q_{t-1}, ρ_t = Q_{12,t|t-1} / sqrt(Q_{11,t|t-1} Q_{22,t|t-1}) for bar t from the information set F_{t-1} up to standardized innovation ε_{t-1} (distinct from the post-update filtered value Q_{t+1|t})"
  outputs: ["Main (Forward F - Comparison -> Primary)", "ReverseFStat", "DirectionalDiff", "DccCorrelation (Q_{t|t-1}; chart drawing suppressed by IndicatorChartSuppression, exposed only in DataWindow/Screener)"]
```

## JohansenCointegration (Bivariate Johansen VECM Cointegration)

### 📋 Overview

```yaml
id: indicators_formulas_0590
kind: formula
scope: JohansenCointegration / 📋 Overview & 🧮 Formulas
definition:
  name: "JohansenCointegration"
  display_name: "Johansen Cointegration"
  category: "Statistics/Econometrics (Math)"
  panel: "Sub-chart"
  unit: "Main / MaxEigenStat / CriticalValue95 - likelihood ratio statistic; CointegrationSpreadZScore - σ"
  implementation: "StockAnalyzer.Core/MathUtils/JohansenMath.cs; StockAnalyzer.Core/Models/Indicators/Statistics/CoreJohansenCointegrationIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 100, range: "[30, 500]"}
    - {name: UseLogPrices, type: bool, default: true}
  formulas:
    alignment: "Aligns by strict Timestamp match when both series include intraday bar timestamps"
    trace: "Computes Trace = -T * Σ_{i=1}^2 ln(1 - λ_i) via a fixed 2-variable lag-1 VECM (closed-form 2x2 generalized eigenvalue problem, ridge 1e-10, λ clamp upper bound 0.999999)"
    max_eigen: "MaxEigen = -T * ln(1 - λ_1) (has a critical value separate from CriticalValue95, so CriticalValue95 is exclusively for TraceStat)"
    critical_value_95: "15.4947m (MacKinnon, Haug & Michelis 1999, Table II, Case III, r=0, 5% — exclusively for TraceStat; distinct from the 2-digit rounded 15.41 of Osterwald-Lenum 1992 and from MaxEigenStat)"
    spread_z: "Equilibrium spread Z-score from the 1st eigenvector (1, -β) (OLS fallback on singularity)"
  outputs: ["Main (TraceStat)", "MaxEigenStat", "CriticalValue95 (TraceStat Case 1 CV)", "CointegrationSpreadZScore (chart drawing suppressed by IndicatorChartSuppression, exposed only in DataWindow/Screener)"]
```

## MatrixProfileMath & DtwBarycenterMath (Causal Pattern Ensemble)

### 📋 Overview

```yaml
id: indicators_formulas_0591
kind: formula
scope: MatrixProfileMath & DtwBarycenterMath / 📋 Overview & 🧮 Formulas
definition:
  name: "MatrixProfile & Petitjean DBA Ensemble"
  implementation: "StockAnalyzer.Core/MathUtils/MatrixProfileMath.cs; StockAnalyzer.Core/MathUtils/DtwBarycenterMath.cs; StockAnalyzer.Core/Services/MarketStructureService.cs"
  formulas:
    distance_profile: "Causal Left Matrix Profile - Z-normalized Euclidean distance using ZNormalization.TryNormalize with j <= queryStart - max(horizon, ez) and ez = max(1, m / 4) (supports cooperative cancellation via CancellationToken)"
    dba_ensemble: "5-iteration DBA barycenter with weights w_k ∝ 1 / (d_k + 1e-6) and Sakoe-Chiba band radius max(1, m/5), plus weighted 15% / 85% quantile envelope (empirical quantile range of historically similar trajectories rather than a parametric forecast confidence interval)"
```

## Statistical Functions

### 📋 Common Conventions and Numerical Foundation

```yaml
id: indicators_formulas_0593
kind: formula
scope: Statistical Functions / 📋 Common Conventions
definition:
  items:
  - subject: Target
    value: "12 indicators (SkewnessKurtosis, Skewness, Kurtosis, JarqueBera, LjungBoxQ, ADFStationarity, VarianceRatio, DownsideDeviation, BipowerVariation, CornishFisherVaR, QuantileBands, TheilSenRegression) and MCP distribution diagnostics (summaryDistribution in series summary, includeDistributionStats in cross-asset). Plan - Statistical Functions Plan (2026-11-17) and Skewness/Kurtosis split specification (2026-11-26, decision D-1=B). IndicatorType is appended at the end and disabled by default (IsEnabled=false). SkewnessKurtosis is hidden from the add-new UI only in IndicatorSettingsDialogViewModel.BuildCatalog(), while existing workspaces, Core, Screener, backtest, and MCP are maintained."
  - subject: Numeric types
    value: "Statistics in price units (QuantileBands, TheilSenRegression, series summary median/iqr/mad/robustTrendSlope, DownsideDeviation, conditional beta) use decimal. Dimensionless statistics (skewness, kurtosis, JB, Ljung-Box, ADF, VR, BPV, Cornish-Fisher) are computed in double and narrowed once via IndicatorCalculationHelper.ToDecimalOrNull (non-finite values become null). Raw (decimal) casts are not used."
  - subject: Window and warm-up
    value: "The window for bar i is [i - W + 1, i]. The first non-null for price inputs (QuantileBands, TheilSenRegression, ADFStationarity) is i = Period - 1. Return inputs (the other 7 indicators) use Period returns, so i = Period (the return at bar 0 is undefined). GetRequiredWarmupBars of the parameter class is Period."
  - subject: Missing rule
    value: "If the window contains even 1 null, non-finite, or unusable price (both current and previous greater than 0 for log returns; previous bar greater than 0 for simple returns), all series of that indicator are null at that bar. It is not treated as a 0 return."
  - subject: Flat window (G-RET)
    value: "Flat if the population variance M2/W of returns is less than or equal to ReturnStatistics.VarianceEpsilon (1e-14). Only statistics that divide by standard deviation (skewness, kurtosis, JB, ρ of Ljung-Box, PSR, Cornish-Fisher VaR) become null. Magnitudes themselves (the 3 series of BPV, σ-/σ+ of DownsideDeviation, GaussianVaR) output computed values (0 if all returns are 0). Quotients have individual denominator guards - JumpRatio is null when RV <= 1e-14, RollingSortino is null when σ- < 1e-10, and SemivarianceAsymmetry is null when σ+^2 + σ-^2 <= 1e-14 (decimal)."
  - subject: Flat series (G-SER)
    value: "A series in arbitrary units (skewness and kurtosis of series summary) is flat if its population standard deviation is less than ComparisonSeriesDefaults.FlatWindowDeviationEpsilon (1e-10, absolute value). Same rule as ZScore. In addition, it is also treated as flat if the population standard deviation is less than WindowMoments.SeriesRelativeFlatEpsilon (1e-12) × |average| (because for constants with fractional parts greater than 1e6, the average of identical doubles shifts by 1 ulp, making the two-pass deviation approximately 5e-10 and exceeding the absolute threshold). When the average is less than 100, 1e-10 is larger, matching conventional behavior. ZScore and Returns rules are unchanged (owner decision D-3 = A)."
  - subject: Population and sample
    value: "JB uses population skewness b1 and population excess kurtosis b2. Sample-adjusted G1 and G2 are used by SkewnessKurtosis, Skewness, Kurtosis, Cornish-Fisher, and series summary. μ and s in Cornish-Fisher are sample average and sample standard deviation (divisor n-1). DownsideDeviation, RV in BPV, and stdDev in series summary use divisor n."
  - subject: Reference lines (constant series)
    value: "SignificanceLevel (JB, Ljung-Box = Alpha), RandomWalkLine (VR = 1), and CriticalValue5Pct (ADF) hold constant values only on bars where Main is non-null. This prevents the all-null check (HasAnyValue in CalculateIndicatorsTool) from hiding insufficient data."
  - subject: Chart display
    value: "SeriesColors contains color items only for series that are drawn, and Main is always explicitly mapped. Diagnostic series with different scales (JBStatistic, QStatistic, Rho, HalfLife, ZStarStatistic, PValue, RollingSortino, SemivarianceAsymmetry, JumpRatio, ProbabilisticSharpeRatio) and non-price series (IQR, MAD, Slope, Intercept) are excluded from the chart via IndicatorChartSuppression. They remain accessible from DataWindow, MCP, and Screener. The axis for JarqueBera and LjungBoxQ is fixed at 0..1. Others use automatic axis scaling."
  - subject: Classification
    value: "Category - Trend = QuantileBands, TheilSenRegression. Oscillator = SkewnessKurtosis, Skewness, Kurtosis, JarqueBera, LjungBoxQ, ADFStationarity, VarianceRatio. Volatility = DownsideDeviation, BipowerVariation, CornishFisherVaR. Screener group - Math = SkewnessKurtosis, Skewness, Kurtosis, JarqueBera, LjungBoxQ, ADFStationarity, VarianceRatio, TheilSenRegression, CornishFisherVaR / Volatility = DownsideDeviation, BipowerVariation, QuantileBands. Normalization for training - None (p-value) for JarqueBera and LjungBoxQ, WindowMinMax (price unit) for QuantileBands and TheilSenRegression, and WindowZScore for others. All are causal, have Allowed eligibility for backtest and Screener, and support indicator timeframes."
  - subject: Relationship to existing calculations
    value: "Formulas and outputs of existing indicators (VarianceRatio series of Hurst, ADF of CointegrationSpread, Theil-Sen of GeometricPatternDetector, VaR, CVaR, etc.) are not changed. Because Main of the VarianceRatio indicator calls HurstMath.VarianceRatio, it is bit-identical to the VarianceRatio series of the Hurst indicator for the same Period and lag. ADF of CointegrationSpread is a regression without an intercept term, whereas ADFStationarity is a different test with an intercept term and lag differences."
```

```yaml
id: indicators_formulas_0594
kind: formula
scope: Statistical Functions / 📋 Numerical Foundation (MathUtils)
definition:
  items:
  - subject: SpecialFunctionsMath
    value: "Φ(z) = 0.5 erfc(-z / sqrt 2), where erfc uses the rational Chebyshev approximation of W. J. Cody (1969) (3 intervals). Two-sided p-value = erfc(|z| / sqrt 2). Φ^-1(p) uses the rational approximation of Acklam (relative error 1.15e-9) followed by 1 Halley step. Upper chi-square probability Q(df, x) = RegularizedGammaQ(df / 2, x / 2) - series for x < a + 1, and modified Lentz continued fraction otherwise (NaN if non-convergent). lnΓ uses BocpdMath.LogGamma."
  - subject: OrderStatisticsMath
    value: "Select uses Hoare partitioning with in-place selection using a 3-point median-of-medians pivot (both decimal and double). Quantiles use Hyndman-Fan type 7 - h = p (n - 1), k = floor(h), Q = (1 - γ) x(k) + γ x(k + 1). The median for an even count is the average of the 2 middle values. MAD = median(|x - median|) (raw value). MadToSigma = 1.482602218505602 (same 16-digit literal in double and decimal)."
  - subject: WindowMoments
    value: "2-pass computation that first takes the average and then computes centered power sums M2, M3, M4. b1 = (M3/n) / (M2/n)^1.5, b2 = (M4/n) / (M2/n)^2 - 3. G1 = sqrt(n (n - 1)) / (n - 2) × b1 (n >= 3), G2 = (n - 1) / ((n - 2)(n - 3)) × ((n + 1) b2 + 6) (n >= 4)."
  - subject: SmallMatrixMath
    value: "Applies Householder QR in place to a row-major rows × columns matrix (reflection H = I - 2 v v^T / v^T v). Rank-deficient when pivot |R_kk| < RankTolerance × ‖X‖_F (RankTolerance = 1e-12). [(X^T X)^-1]_jj = sum of squares of row j of R^-1 (forward substitution of R^T z = e_j)."
  - subject: RobustRegressionMath
    value: "Theil-Sen and Siegel lines (decimal). Pairwise slope s_ij = (y_j - y_i) / (j - i). Theil-Sen - slope m = median of all pairwise slopes. Siegel - m_i = median of s_ij for (j != i), m = median of m_i. Intercept b = median(y_i - m i) (value of the line at the first bar of the window). Endpoint value = b + m (W - 1). Residual e_i = y_i - (b + m i), ResidualSigma = 1.482602218505602 × median(|e_i - median(e)|). Static window is 2 to MaxWindowLength (30) (default upper limit of TryFit; used by MCP trendBars, DSL functions, and flag rails). Overload TryFit(window, siegel, scratch, maxWindowLength, out line) accepting max window shares the same body (private TryFitCore) and accepts up to HardMaxWindowLength (500) (out-of-range specification throws ArgumentOutOfRangeException; data-driven failure returns false as before). TheilSenRegression passes IndicatorDefaultConstants.TheilSenMaxPeriod (70) in static Calculate(), and the Robust Regression Trend drawing tool passes RobustRegressionTrendValues.MaxBars (500). TryTheilSenSlope computes the Theil-Sen slope for points with increasing positions (missing bars are gaps). Profile-aware dynamic budgets additionally route large Theil-Sen windows (UseSiegelMedian == false) through TryFitScalableTheilSen and TryTheilSenSlopeScalable in O(K * W log W) time (iteration guard K <= 128) and O(W) pooled ArrayPool memory, using origin-shifted integer x-offsets (long)offsets[i] - offsets[0], single-call binary search with cumulative (ltLo, leHi) rank bounds, exact midpoint tie resolution, on-demand pooled 65,536-element candidate extraction buffers in try/finally, and representative-pair verification for uniform >65,536 ties while returning false on degenerate dense >65,536 clusters (leaving only the affected bar null)."
  - subject: Rationale for static window bounds and profile-aware scaling
    value: "For quadratic pair enumeration W(W-1)/2, calculation time for 5,000 bars (ms, both modes; Release Theil-Sen/Siegel, Debug Theil-Sen/Siegel) - W=20 - 157/188, 181/298. W=30 - 318/382, 334/675. W=40 - 447/690, 560/1,097. W=50 - 454/1,118, 715/1,658. W=60 - 942/1,403, 1,163/2,353. W=120 - 2,556/5,190, 3,844/8,602. W=250 - 10,451/20,981, 15,779/34,652. The maximum that satisfies within 1,000 ms (inclusive) across both modes and both configurations is 30. MaxWindowLength (30) remains as the upper limit for MCP MaxRobustTrendBars, DSL functions, and flag rails. The static maximum Period of TheilSenRegression remains IndicatorDefaultConstants.TheilSenMaxPeriod = 70 (Debug 1,312/2,919 ms, Release 804/1,675 ms for 5,000 bars), while profile-aware execution (IProfileAwareIndicator.CalculateWithProfile) scales non-Siegel windows up to ResolvedPerformanceResources.MaxIndicatorPeriod via TryFitScalableTheilSen with bit-identical Hyndman-Fan type-7 median parity (verified across windows 2..70). Siegel mode (UseSiegelMedian == true) remains bounded to HardMaxWindowLength = 500 due to per-point row medians."
  - subject: Window upper limit 500 (drawing tool computing 1 window at a time)
    value: "Because the Robust Regression Trend drawing tool fits only 1 window in 1 recalculation, the window upper limit is the hard limit RobustRegressionMath.HardMaxWindowLength = 500 of the TryFit overload (owner decision 2026-11-27, measured). Time for 1 window (ms, Theil-Sen/Siegel; Debug, Release) - W=250 - 5.1/8.0, 2.3/5.3. W=500 - 15.6/29.9, 9.2/18.7. W=1000 - 52.9/96.4, 35.1/67.0. The Theil-Sen work array (decimal) is 0.48 MB at W=250, 1.9 MB at W=500 (large object), and 7.7 MB at W=1000. On time alone, 1,000 is also within 100 ms (inclusive), but 500 is chosen based on memory and the directive not to exceed 500. Work arrays for windows greater than 30 are rented from ArrayPool of decimal and returned in finally. Default Period remains the conventional 30 (RobustRegressionTrendValues.DefaultPeriod = MaxWindowLength). Results for less than or equal to 30 are bit-identical to the old TryFit (verified across 800 random windows)."
```

---

### SkewnessKurtosis

```yaml
id: indicators_formulas_0595
kind: formula
scope: SkewnessKurtosis
definition:
  name: "SkewnessKurtosis"
  category: "Oscillator"
  panel: "Sub-chart (auto axis)"
  description: "Sample skewness G1 and excess kurtosis G2 of the most recent Period returns (both 0 for a normal distribution). Dimensionless. Hidden from the add-new UI catalog by D-1=B (existing workspaces and Core/MCP are maintained)."
  implementation: "StockAnalyzer.Core/MathUtils/WindowMoments.cs; StockAnalyzer.Core/Models/Indicators/Advanced/CoreSkewnessKurtosisIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 30, range: "[10, 500]", meaning: "Number of returns in the window"}
    - {name: UseLogReturn, type: bool, default: true, meaning: "true for log return ln(P_k / P_(k-1)), false for simple return (P_k - P_(k-1)) / P_(k-1)"}
  formulas:
    g1: "G1 = sqrt(n (n - 1)) / (n - 2) × (M3/n) / (M2/n)^1.5"
    g2: "G2 = (n - 1) / ((n - 2)(n - 3)) × ((n + 1) b2 + 6),  b2 = (M4/n) / (M2/n)^2 - 3"
  outputs: ["Main (G1)", "ExcessKurtosis (G2)"]
  null_rule: "Both series are null when i < Period, when the window contains an unusable price, or on a flat window (G-RET)."
```

### Skewness

```yaml
id: indicators_formulas_0606
kind: formula
scope: Skewness
definition:
  name: "Skewness"
  category: "Oscillator"
  panel: "Sub-chart (auto axis, with zero baseline)"
  description: "Sample skewness G1 of the most recent Period returns (Fisher-adjusted, normal distribution = 0). Dimensionless. Shares CoreReturnMomentIndicatorBase and WindowMoments, matching SkewnessKurtosis.Main numerically under identical parameters."
  implementation: "StockAnalyzer.Core/MathUtils/WindowMoments.cs; StockAnalyzer.Core/Models/Indicators/Advanced/CoreSkewnessIndicator.cs; StockAnalyzer.Core/Models/Parameters/CoreSkewnessParameter.cs"
  parameters:
    - {name: Period, type: int, default: 30, range: "[10, 500]", meaning: "Number of returns in the window"}
    - {name: UseLogReturn, type: bool, default: true, meaning: "true for log return ln(P_k / P_(k-1)), false for simple return (P_k - P_(k-1)) / P_(k-1)"}
  formulas:
    g1: "G1 = sqrt(n (n - 1)) / (n - 2) × (M3/n) / (M2/n)^1.5"
  outputs: ["Main (G1)"]
  null_rule: "Null when i < Period, when the window contains an unusable price, or on a flat window (G-RET). Narrows double computation results via IndicatorCalculationHelper.ToDecimalOrNull."
```

### Kurtosis

```yaml
id: indicators_formulas_0607
kind: formula
scope: Kurtosis
definition:
  name: "Kurtosis"
  category: "Oscillator"
  panel: "Sub-chart (auto axis, with zero baseline)"
  description: "Sample excess kurtosis G2 of the most recent Period returns (normal distribution = 0). Dimensionless. Shares CoreReturnMomentIndicatorBase and WindowMoments, matching SkewnessKurtosis.ExcessKurtosis numerically under identical parameters."
  implementation: "StockAnalyzer.Core/MathUtils/WindowMoments.cs; StockAnalyzer.Core/Models/Indicators/Advanced/CoreKurtosisIndicator.cs; StockAnalyzer.Core/Models/Parameters/CoreKurtosisParameter.cs"
  parameters:
    - {name: Period, type: int, default: 30, range: "[10, 500]", meaning: "Number of returns in the window"}
    - {name: UseLogReturn, type: bool, default: true, meaning: "true for log return ln(P_k / P_(k-1)), false for simple return (P_k - P_(k-1)) / P_(k-1)"}
  formulas:
    g2: "G2 = (n - 1) / ((n - 2)(n - 3)) × ((n + 1) b2 + 6),  b2 = (M4/n) / (M2/n)^2 - 3"
  outputs: ["Main (G2)"]
  null_rule: "Null when i < Period, when the window contains an unusable price, or on a flat window (G-RET). Narrows double computation results via IndicatorCalculationHelper.ToDecimalOrNull."
```

### JarqueBera

```yaml
id: indicators_formulas_0596
kind: formula
scope: JarqueBera
definition:
  name: "JarqueBera"
  category: "Oscillator"
  panel: "Sub-chart (fixed axis 0..1)"
  description: "Normality test of the most recent Period returns. Main is the p-value (smaller means less normal)."
  implementation: "StockAnalyzer.Core/MathUtils/NormalityAndTailMath.cs; StockAnalyzer.Core/Models/Indicators/Advanced/CoreJarqueBeraIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 60, range: "[10, 1000]"}
    - {name: Alpha, type: double, default: 0.05, range: "[0.001, 0.20]", meaning: "Significance level of the reference line"}
    - {name: UseLogReturn, type: bool, default: true}
  formulas:
    statistic: "JB = n / 6 × (b1^2 + b2^2 / 4)  (population skewness b1, population excess kurtosis b2, n >= 8)"
    p_value: "p = exp(-JB / 2)  (closed form of upper probability of chi-square distribution with 2 degrees of freedom). Asymptotic p-value with no small-sample correction. Interpret p-values for Period less than 30 as reference values. Rolling p-values are strongly autocorrelated due to window overlap and have no multiple-testing correction."
  outputs: ["Main (p)", "SignificanceLevel (= Alpha, only on bars where Main exists)", "JBStatistic (hidden on the chart)"]
  null_rule: "All series are null when i < Period, when the window contains unusable prices, or for a flat window."
```

### LjungBoxQ

```yaml
id: indicators_formulas_0597
kind: formula
scope: LjungBoxQ
definition:
  name: "LjungBoxQ"
  category: "Oscillator"
  panel: "Sub-chart (fixed axis 0..1)"
  description: "Test of the null hypothesis that there is no autocorrelation in the most recent Period log returns. Main is the p-value."
  implementation: "StockAnalyzer.Core/MathUtils/SerialDependenceMath.cs; StockAnalyzer.Core/Models/Indicators/Advanced/CoreLjungBoxQIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 60, range: "[20, 500]"}
    - {name: MaxLag, type: int, default: 10, range: "[1, 30]"}
    - {name: Alpha, type: double, default: 0.05, range: "[0.001, 0.20]"}
  formulas:
    effective_lag: "m = min(MaxLag, floor(Period / 5)); m < 1 produces null (Validate does not reject the parameter pair)"
    autocovariance: "γ_k = (1 / n) Σ_{t=k}^{n-1} (x_t - mean)(x_(t-k) - mean),  ρ_k = γ_k / γ_0"
    statistic: "Q = n (n + 2) Σ_{k=1}^{m} ρ_k^2 / (n - k)"
    p_value: "p = ChiSquareUpperTail(m, Q)"
  outputs: ["Main (p)", "SignificanceLevel (= Alpha, only on bars where Main exists)", "QStatistic (hidden on the chart)"]
  null_rule: "All series are null when i < Period, when the window contains unusable prices, or when γ_0 <= 1e-14 (flat)."
```

### ADFStationarity

```yaml
id: indicators_formulas_0598
kind: formula
scope: ADFStationarity
definition:
  name: "ADFStationarity"
  category: "Oscillator"
  panel: "Sub-chart (auto axis)"
  description: "Unit root test (with constant term, no trend) on the most recent Period prices (log prices if UseLogPrice). Main is the test statistic τ (smaller, i.e., more negative, means stronger evidence of mean reversion). Does not output a p-value."
  implementation: "StockAnalyzer.Core/MathUtils/StationarityTestMath.cs; StockAnalyzer.Core/MathUtils/SmallMatrixMath.cs; StockAnalyzer.Core/Models/Indicators/Advanced/CoreAdfStationarityIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 60, range: "[20, 500]", meaning: "Number of prices in the window W"}
    - {name: LagOrder, type: int, default: 1, range: "[0, 10]", meaning: "Number of lagged differences p"}
    - {name: UseLogPrice, type: bool, default: true, meaning: "When true, prices less than or equal to 0 produce null"}
  formulas:
    regression: "Δy_t = c + ρ y_(t-1) + Σ_{i=1}^{p} φ_i Δy_(t-i) + e_t,  t = p + 1 .. W - 1 (0-based). Number of rows T = W - p - 1, number of parameters k = p + 2. Valid when T >= k + 2, that is W >= 2 p + 5 (otherwise all series are null)."
    solution: "Householder QR. Rank-deficient when pivot |R_kk| < 1e-12 × ‖X‖_F (all series are null)."
    tau: "τ = ρ / sqrt(σ^2 × c_ρ),  σ^2 = SSR / (T - k),  c_ρ = [(X^T X)^-1]_ρρ"
    perfect_fit: "When residual sum of squares SSR <= RankTolerance^2 × Σ(Δy)^2 (the floating-point form of SSR = 0), τ is null. Returns ρ and half-life."
    critical_value_5pct: "C(T) = -2.86154 - 2.8903 / T - 4.234 / T^2 - 40.040 / T^3  (MacKinnon 2010, N=1, constant term only. The 5% row of tau_c_2010 in statsmodels adfvalues.py. Does not include 1% or 10%). T = number of regression rows. Source check (2026-11-18) - matches the N=1, 5% row in 2 mirrors of statsmodels (the statsmodels package on gemfury and mackinnon.rs in the tradestats crate). Verification against the original table in Queen's Economics WP 1227 has not been performed."
    half_life: "HalfLife = -ln 2 / ln(1 + ρ). Defined only when -1 < ρ < 0. Null when |ln(1 + ρ)| <= 1e-12 (IndicatorDefaultConstants.HalfLifeLogEpsilon). Unit is bars. For LagOrder = 0, this is the exact AR(1) half-life. For LagOrder >= 1, this is an AR(1) approximation ignoring the lagged difference coefficients φ (for example, for p = 1, y_t = (1 + ρ + φ_1) y_(t-1) - φ_1 y_(t-2), so the decay speed is not determined by ρ alone)."
  invariance: "τ, ρ, and half-life are invariant under positive constant scaling and constant translation of the level (verified in tests - scale factors 1e-6 and 1e6 are within relative 1e-9 (inclusive), translations 1e3 and 1e6 are within relative 1e-6 (inclusive)). QR does not scale columns, and the pivot threshold 1e-12 × ‖X‖_F is triggered only for effectively constant windows whose spread is less than 1e-12 times the level. Results are bit-identical even with dirty (ArrayPool) working buffers."
  outputs: ["Main (τ)", "CriticalValue5Pct (constant line only on bars where Main exists)", "Rho (hidden on the chart)", "HalfLife (hidden on the chart)"]
  independence_rule: "Rho and HalfLife retain values even on bars where τ is null as long as the regression is full rank (CointegrationSpread also sets HalfLife to null when τ is null, and that behavior remains unchanged)."
  null_rule: "All series are null when i < Period - 1, when the window contains unusable prices, when Period < 2 LagOrder + 5, or when rank-deficient (including flat windows)."
```

### VarianceRatio

```yaml
id: indicators_formulas_0599
kind: formula
scope: VarianceRatio
definition:
  name: "VarianceRatio"
  category: "Oscillator"
  panel: "Sub-chart (auto axis)"
  description: 'Lo-MacKinlay variance ratio VR(q) of the most recent Period log returns. The null reference is 1; a ratio greater than 1 indicates persistence, and less than 1 indicates mean reversion. Equality to 1 or failure to reject does not establish a random walk.'
  diagnostic_boundary: 'VarianceRatio, ADF (unit-root null) and KPSS (level-stationarity null on the selected input) retain independent outputs; no joint verdict is provided.'
  implementation: "StockAnalyzer.Core/MathUtils/SerialDependenceMath.cs (calls HurstMath.VarianceRatio); StockAnalyzer.Core/Models/Indicators/Advanced/CoreVarianceRatioIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 60, range: "[20, 500]"}
    - {name: AggregationHorizon, type: int, default: 5, range: "[2, 30]", meaning: "q"}
  formulas:
    variance_ratio: "HurstMath.VarianceRatio (overlapping estimator, heteroskedasticity-robust Z*). Does not maintain a second formula."
    p_value: "p = erfc(|Z*| / sqrt 2)  (two-sided normal probability)"
  outputs: ["Main (VR)", "RandomWalkLine (= 1, only on bars where Main exists)", "ZStarStatistic (hidden on the chart)", "PValue (hidden on the chart)"]
  null_rule: "All series are null when i < Period, when the window contains unusable prices, when Period < 2 q + 2, or for a constant window."
  parity: "Main and ZStarStatistic are bit-identical to the VarianceRatio and VarianceRatioZScore series of CoreHurstExponentIndicator for the same Period and lag (pinned by tests)."
```

### DownsideDeviation

```yaml
id: indicators_formulas_0600
kind: formula
scope: DownsideDeviation
definition:
  name: "DownsideDeviation"
  category: "Volatility"
  panel: "Sub-chart (auto axis)"
  description: "Downside deviation σ- and upside deviation σ+ relative to the target return for the most recent Period simple returns. Ratio per bar (0.01 is 1%). Not annualized."
  implementation: "StockAnalyzer.Core/MathUtils/AsymmetricRiskMath.cs; StockAnalyzer.Core/Models/Indicators/Volatility/CoreDownsideDeviationIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 20, range: "[5, 250]"}
    - {name: TargetReturn, type: double, default: 0.0, range: "[-0.10, 0.10]", meaning: "Minimum acceptable return τ"}
  formulas:
    sigma_minus: "σ- = sqrt((1 / n) Σ min(0, r - τ)^2)"
    sigma_plus: "σ+ = sqrt((1 / n) Σ max(0, r - τ)^2)"
    sortino: "RollingSortino = (mean(r) - τ) / σ-  (null when σ- < 1e-10)"
    asymmetry: "SemivarianceAsymmetry = (σ+^2 - σ-^2) / (σ+^2 + σ-^2)  (range [-1, 1], null when denominator <= 1e-14)"
  outputs: ["Main (σ-)", "UpsideDeviation (σ+)", "RollingSortino (hidden on the chart)", "SemivarianceAsymmetry (hidden on the chart)"]
  numeric: "Computed in decimal, passing through double only for the square root and converting back via ToDecimalOrNull. Even in a window where all returns equal τ, σ- and σ+ are 0 (defined values)."
  null_rule: "All series are null when i < Period or when the window contains unusable prices."
```

### BipowerVariation

```yaml
id: indicators_formulas_0601
kind: formula
scope: BipowerVariation
definition:
  name: "BipowerVariation"
  category: "Volatility"
  panel: "Sub-chart (auto axis, jump component as bars)"
  description: "Decomposes realized variation of the most recent Period log returns into a continuous component (bipower) and a jump component. Unit is standard deviation of log returns per bar (ratio, not annualized)."
  implementation: "StockAnalyzer.Core/MathUtils/JumpVariationMath.cs; StockAnalyzer.Core/Models/Indicators/Volatility/CoreBipowerVariationIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 20, range: "[5, 250]"}
  formulas:
    rv: "RV = (1 / n) Σ r_i^2"
    bpv: "BPV = (π / 2) × (1 / (n - 1)) Σ_{i=2}^{n} |r_i| |r_(i-1)|"
    jump: "J = max(0, RV - BPV)"
    jump_ratio: "JumpRatio = J / RV  (null when RV <= 1e-14)"
    drift: "BPV theory assumes zero drift. In a window with the same positive return every bar, BPV = (π / 2) RV, so Main (sqrt BPV) exceeds TotalVolatility (sqrt RV) by up to sqrt(π / 2) = 1.2533 times and J = 0 (verified by a pinned test with +1 % per bar where Total = ln 1.01 and Main = sqrt(π / 2) ln 1.01). Uses the literature estimator as-is without correction or capping (owner decision D-2 = B)."
  outputs: ["Main (sqrt BPV)", "TotalVolatility (sqrt RV)", "JumpComponentHistogram (sqrt J. Contains Histogram in the name so it uses existing bar drawing)", "JumpRatio (hidden on the chart)"]
  null_rule: "All series are null when i < Period or when the window contains unusable prices. In a window where all returns are 0, the 3 magnitudes are 0 and only JumpRatio is null."
```

### CornishFisherVaR (Cornish-Fisher VaR)

```yaml
id: indicators_formulas_0602
kind: formula
scope: CornishFisherVaR
definition:
  name: "CornishFisherVaR"
  category: "Volatility"
  panel: "Sub-chart (auto axis)"
  description: "Lower-quantile return for 1-bar VaR of the most recent Period simple returns, adjusted for skewness and kurtosis. Losses are negative values (same sign as the VaR indicator)."
  implementation: "StockAnalyzer.Core/MathUtils/NormalityAndTailMath.cs; StockAnalyzer.Core/Models/Indicators/Volatility/CoreCornishFisherVarIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 30, range: "[10, 500]"}
    - {name: ConfidenceLevel, type: double, default: 0.95, range: "[0.50, 0.999]"}
  formulas:
    quantile: "z = Φ^-1(1 - c),  z_CF = z + (z^2 - 1) G1 / 6 + (z^3 - 3z) G2 / 24 - (2 z^3 - 5z) G1^2 / 36"
    var: "VaR_CF = μ + z_CF × s,  GaussianVaR = μ + z × s  (μ = sample mean, s = sample standard deviation (n - 1))"
    monotonicity: "Outputs VaR_CF only when the derivative q(u) = 1 + u G1 / 3 + (3 u^2 - 3) G2 / 24 - (6 u^2 - 5) G1^2 / 36 is positive for all u in the interval [z, 0] from the median u = 0 to the quantile z. Because q is a parabola a u^2 + b u + c (a = G2 / 8 - G1^2 / 6, b = G1 / 3, c = q(0) = 1 - G2 / 8 + 5 G1^2 / 36), it requires (1) both endpoints q(z) > 0 and c > 0, and (2) only when a > 0 (valley-shaped), computes the vertex -b / (2a) and requires q(vertex) > 0 if it lies between z and 0 (when a <= 0, the minimum is at an endpoint so (1) suffices and division is never reached). Otherwise VaR_CF is null (GaussianVaR is still output). Previously, only the 1 point z was checked, so windows where the expansion folds back between the median and the quantile (for example, G1 = 2.99, G2 = 17.68, 95 % - q(z) = +0.33, vertex -0.70 gives -0.31) still returned values. Strengthened to the full interval on 2026-11-18 (owner decision D-1 = A)."
    psr: "ProbabilisticSharpeRatio = Φ(SR sqrt(n - 1) / sqrt(1 - G1 SR + (G2 + 2) SR^2 / 4)),  SR = μ / s (per bar, risk-free rate 0, benchmark 0). Null when the radicand <= 1e-14. G1 and G2 are sample-adjusted (owner decision U-6 = A) and do not match the values in the original paper that uses population moments. Assumes observations are mutually independent; for series with autocorrelation or volatility clustering, the effective sample size is less than n."
  outputs: ["Main (VaR_CF)", "GaussianVaR", "ProbabilisticSharpeRatio (hidden on the chart)"]
  sign: "Return quantile itself (losses are negative). valueAtRisk in sa_analyze_portfolio_risk is a positive loss, with valueAtRisk = -returnQuantile."
  null_rule: "All series are null when i < Period or when the window contains unusable prices. In a flat window, Main and ProbabilisticSharpeRatio are null while GaussianVaR equals the mean (has a value because it is a level). In skewed series, many bars have null Main due to the monotonicity guard (by definition, not a bug)."
```

### QuantileBands

```yaml
id: indicators_formulas_0603
kind: formula
scope: QuantileBands
definition:
  name: "QuantileBands"
  category: "Trend"
  panel: "Main chart (Overlay)"
  description: "Median of the most recent Period prices and upper/lower bands at specified quantiles. Because the bands follow the price distribution, they become asymmetric in skewed windows. decimal."
  implementation: "StockAnalyzer.Core/MathUtils/OrderStatisticsMath.cs; StockAnalyzer.Core/Models/Indicators/Trend/CoreQuantileBandsIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 20, range: "[5, 500]"}
    - {name: UpperQuantile, type: double, default: 0.75, range: "[0.51, 0.99]"}
    - {name: LowerQuantile, type: double, default: 0.25, range: "[0.01, 0.49]"}
  formulas:
    quantile: "Type 7 - h = p (n - 1), k = floor(h), Q = (1 - γ) x(k) + γ x(k + 1)"
    iqr: "IQR = Q(0.75) - Q(0.25) (fixed independently of UpperQuantile and LowerQuantile)"
    mad: "MAD = median(|x - median|) (raw value, not multiplied by 1.4826)"
  outputs: ["Main (median)", "UpperBand", "LowerBand", "IQR (hidden on the chart)", "MAD (hidden on the chart)"]
  null_rule: "All series are null when i < Period - 1 or for a window containing missing prices."
```

### TheilSenRegression

```yaml
id: indicators_formulas_0604
kind: formula
scope: TheilSenRegression
definition:
  name: "TheilSenRegression"
  category: "Trend"
  panel: "Main chart (Overlay)"
  description: "Robust regression line (Theil-Sen or Siegel) fitted to the most recent Period prices. Resistant to outliers (up to approximately 29% for Theil-Sen and 50% for Siegel). decimal."
  implementation: "StockAnalyzer.Core/MathUtils/RobustRegressionMath.cs; StockAnalyzer.Core/Models/Indicators/Trend/CoreTheilSenRegressionIndicator.cs"
  parameters:
    - {name: Period, type: int, default: 20, range: "[5, 70] static / [5, ResolvedPerformanceResources.MaxIndicatorPeriod] via IProfileAwareIndicator.CalculateWithProfile (Siegel mode capped at HardMaxWindowLength = 500)", meaning: "Static Calculate() keeps IndicatorDefaultConstants.TheilSenMaxPeriod = 70 (rationale in 0594, DI-1 = A2). Profile-aware CalculateWithProfile and CalculateSeriesWithProfile (ResourceMetadata: LogLinear, BytesPerElement 72) route non-Siegel Theil-Sen windows above 70 through O(K * W log W) (K <= 128) / O(W)-memory RobustRegressionMath.TryFitScalableTheilSen with bit-identical decimal type-7 median parity, ArrayPool scratch, 65,536-candidate tie handling (representative verification for uniform ties; false leaving only the affected bar null for dense >65,536 clusters), CancellationToken, and non-blocking SettingBandValidation soft warnings above HeavyIndicatorSoftWarningPeriod."}
    - {name: BandMultiplier, type: double, default: 2.0, range: "[0, 10]"}
    - {name: UseSiegelMedian, type: bool, default: false}
  formulas:
    line: "RobustRegressionMath from 0594 (slope m, intercept b = value at the first bar of the window)"
    main: "Main = b + m (W - 1)  (value of the line at the latest bar of the window, in price units)"
    bands: "UpperBand = Main + BandMultiplier × ResidualSigma,  LowerBand = Main - BandMultiplier × ResidualSigma  (ResidualSigma = 1.4826 × MAD of residuals)"
  outputs: ["Main", "UpperBand", "LowerBand", "Slope (price/bar, hidden on the chart)", "Intercept (value at the first bar of the window, relative per window, hidden on the chart)"]
  null_rule: "All series are null when i < Period - 1 or for a window containing missing prices. When BandMultiplier = 0, the bands overlap the line."
  known_difference: "When the number of pairwise slopes is even, GeometricPatternDetector.CalculateTheilSen uses the value at index count / 2 of the sorted slopes (upper median) as the slope, differing from this definition (type 7, average of both middle values). They match when the count is odd. Pinned by StatisticalDuplicateAgreementTests, and whether to unify them awaits an owner decision (statistical functions item on 2026-11-18 in Future_Improvements.md)."
```

### DSL Indicator Expansion (2026-11-27, 20 indicators)

```yaml
id: indicators_formulas_dsl_indicator_expansion_20261127
kind: formula
scope: 20 indicators exposing DSL functions as indicators (appended at the end of IndicatorType, existing ordinals unchanged). The code is authoritative for the actual formulas, and this is a contract summary. Parameter ranges are defined in each Core*Parameter and IndicatorDefaultConstants (SSoT).
definition:
  items:
  - subject: Shared contract
    value: "The first non-null bar for window W is bar W-1 for price inputs and bar W for return inputs (returns require W+1 prices). Bar t uses only bars less than or equal to t (causal). If even 1 unusable price exists in the window, outputs null. Indicators in price units (6 moving averages and 2 regressions) compute in decimal; statistics compute in double and narrow 1 time via ToDecimalOrNull. Series with different scales such as p-values are hidden on the chart via IndicatorChartSuppression."
  - subject: KpssStationarity
    value: "KPSS level stationarity test on the most recent Period prices (log returns if UseReturns). Statistic eta = sum(S_t^2) / (n^2 sigma_LR^2) (ArimaMath.ComputeKpssStatistic, Bartlett / Newey-West long-run variance, lag floor(4 (n/100)^0.25)). Dimensionless and greater than or equal to 0; larger values provide stronger evidence of non-stationarity (opposite direction to ADF). CriticalValue5Pct (0.463) and CriticalValue1Pct (0.739) are reference lines only where Main exists. Null if the window is incomplete, observations are less than 8, or the window is flat."
  - subject: RollingSharpe
    value: "Sharpe ratio of the most recent Period returns (DslFinanceMath.SharpeRatio) = (mean - rf) / s x sqrt(F). rf = AnnualRiskFreeRate / PeriodsPerYear, s is the sample standard deviation (n - 1), and F = PeriodsPerYear when Annualize is true, otherwise 1. Returns are simple, or log when UseLogReturn is true. Dimensionless. Null for a flat window or when s is less than or equal to 1e-15."
  - subject: RollingMaxDrawdown
    value: "Maximum drawdown of the most recent Period prices max_t (M_t - P_t) / M_t (M_t is the running peak inside the window, DslQuantAndInfoMath.MaxDrawdown, decimal). Positive depth as a ratio in [0, 1], multiplied by 100 when AsPercent is true. Null for windows with non-positive prices."
  - subject: TreynorRatio
    value: "Treynor ratio of the most recent Period return pairs for the chart symbol and comparison symbol (DslFinanceMath.TreynorRatio) = (mean(r_a) - rf) x F / beta. beta = cov(r_a, r_b) / var(r_b) (OLS), and F is linear annualization (PeriodsPerYear when Annualize is true, otherwise 1). Null when the absolute value of beta is less than or equal to 1e-12 or when the benchmark has zero variance."
  - subject: InformationRatio
    value: "Mean / sample standard deviation (n - 1) of active returns r_a - r_b (DslFinanceMath.InfoRatio). Multiplied by sqrt(PeriodsPerYear) when Annualize is true. Dimensionless. Null when active returns are constant."
  - subject: TrackingError
    value: "Sample standard deviation (n - 1) of active returns r_a - r_b (DslFinanceMath.TrackingError). Multiplied by sqrt(PeriodsPerYear) when Annualize is true, and by 100 when AsPercent is true. Constant active returns yield 0 (a valid value, not null)."
  - subject: RollingCovariance
    value: "Covariance of returns of two symbols sum((r_a - mean_a)(r_b - mean_b)) / d (DslBivariateAndTestMath.Covariance). d = n - 1 (UseSampleCovariance, default) or n. Unit is return to the power of 2, raw value (neither annualized nor converted to percentage)."
  - subject: Window for the 4 indicators using a comparison symbol
    value: "TreynorRatio / InformationRatio / TrackingError / RollingCovariance follow the window rule of CoreCrossTickerReturnStatisticIndicatorBase and output null unless the most recent Period return pairs are complete. Not calculated if no comparison symbol is present."
  - subject: TrimmedMA
    value: "Average obtained by sorting the most recent Period prices in ascending order and trimming floor(Alpha x Period) values from each end (DecimalRobustLocationMath, decimal, same as trimmed_mean in DSL). Unit is price."
  - subject: WinsorizedMA
    value: "Average obtained by replacing floor(Alpha x Period) values at each end with the nearest retained value (DecimalRobustLocationMath, winsor_mean in DSL). Unit is price."
  - subject: HuberMA
    value: "Location by Huber M-estimation (DslRobustStatisticsMath.HuberLocation). Iteratively reweighted least squares starting from the median, scale is MAD x 1.4826, maximum 64 iterations, null for windows that do not converge. Iterates in double and narrows the result 1 time. Unit is price."
  - subject: BiweightMA
    value: "Location by Tukey biweight M-estimation (DslRobustStatisticsMath.BiweightLocation). Iteratively reweighted starting from the median, scale is MAD x 1.4826, prices exceeding the cutoff receive weight 0. Unit is price."
  - subject: GeometricMA
    value: "exp(mean(ln P)) (DslStatisticsMath.GeometricMean, decimal input and output). Null if the window contains any non-positive price. Unit is price."
  - subject: HarmonicMA
    value: "n / sum(1 / P) (DslStatisticsMath.HarmonicMean, decimal input and output). Null if the window contains any non-positive price. Unit is price."
  - subject: PolynomialRegression
    value: "Fits a least-squares polynomial of degree Degree to the most recent Period prices mapped to [-1, 1] (DslRegressionMath.PolyProject, QR), and evaluates the value ForecastHorizon bars after the latest bar (0 gives the fitted value at the latest bar). Main is a price and is drawn at the latest bar (not shifted into the future). All bars are null if Period is less than Degree + 2."
  - subject: NonlinearRegression
    value: "Fits a nonlinear curve over x = 1..Period inside the window to the most recent Period prices. ModelType - Exponential a exp(b x) and Power a x^b (fitted in log space, prices must be positive), Logarithmic a + b ln(x), Logistic (maps the window to [eps, 1 - eps] (eps = 1e-4), performs logistic regression, and maps back to price; no value if all prices in the window are identical). Main = fitted price at x = Period (latest bar). ParameterB = shape coefficient b. RSquared = 1 - SSE / SST measured in price scale (common to all models, not clamped to [0, 1] and can be negative, null if variance is zero). ParameterB and RSquared are hidden on the chart."
  - subject: OneSampleTTest
    value: "1-sample t-test of whether the mean of the most recent Period returns equals NullMean (DslBivariateAndTestMath.TTest1Samp). Main = (mean - NullMean) / (s / sqrt(n)), where s is the sample standard deviation (n - 1), dimensionless. PValue = two-sided p-value [0, 1] (hidden on the chart). Null if all returns in the window are identical."
  - subject: TwoSampleTTest
    value: "Welch 2-sample t-test between most recent returns and baseline returns (TTest2SampWelch). Main = Welch t for mean(recent) - mean(baseline) (positive when recent is higher). PValue = two-sided p-value (hidden on the chart)."
  - subject: KsTwoSampleTest
    value: "2-sample Kolmogorov-Smirnov test between most recent and baseline returns (Ks2Samp). Main = maximum distance D [0, 1] between the 2 empirical distribution functions. PValue = asymptotic p-value (hidden on the chart)."
  - subject: MannWhitneyUTest
    value: "Mann-Whitney U test between most recent and baseline returns (MannWhitneyU, with tie and continuity corrections). Main = smaller of the 2 U statistics (number of pairs from 0 to Period x BaselinePeriod / 2). PValue = two-sided p-value (hidden on the chart). The kernel supports up to 512 total items across both windows, which is guaranteed by the parameter ranges (200 + 300)."
  - subject: KlDivergence
    value: "Kullback-Leibler divergence D(P || Q) of the most recent return distribution P from the baseline return distribution Q (DslQuantAndInfoMath.KlDivergence). Divides the common range into BinCount equal-width bins and measures using Laplace-smoothed histograms (SmoothedHistogramMath). Unit is nat and greater than or equal to 0. Null if both windows contain only the same value (empty range) or contain unusable returns."
  - subject: Windows for the 5 test indicators
    value: "OneSampleTTest uses the most recent Period returns. TwoSampleTTest / KsTwoSampleTest / MannWhitneyUTest / KlDivergence compare 2 windows - the most recent Period returns (recent) and the immediately preceding BaselinePeriod returns (baseline). Null if either is incomplete. The first usable bar is Period + BaselinePeriod."
```

### MCP Distribution Diagnostics (Series Summary and cross-asset)

```yaml
id: indicators_formulas_0605
kind: formula
scope: Statistical Functions / 📋 MCP Distribution Diagnostics
definition:
  items:
  - subject: Series summary (summaryDistribution)
    value: "SeriesSummaryStatistics.CalculateDistribution. Without changing Calculate results, adds median (type 7), iqr, mad (raw), skewness (G1, at least 3 values), excessKurtosis (G2, at least 4 values), and robustTrendSlope using the same non-null values and window. Skewness and kurtosis are null for flat series under G-SER (computed in double and narrowed via ToDecimalOrNull)."
  - subject: robustTrendSlope
    value: "In the same window of the last trendBars bars as trendSlope, places non-null points at their respective bar positions (nulls leave gaps) and computes the Theil-Sen slope (RobustRegressionMath.TryTheilSenSlope). Null if fewer than 2 points. If the requested trendBars is outside the range from at least 2 to SeriesSummaryStatistics.MaxRobustTrendBars (= RobustRegressionMath.MaxWindowLength = 30) (greater than 30), returns null without calculating (protection against computational load; checked by the requested value rather than the count of non-null points; raises neither an error nor LIMIT_EXCEEDED)."
  - subject: cross-asset symbolStats (includeDistributionStats)
    value: "CrossAssetDistributionStatistics. From returns of the selected returnBasis aligned to common dates - mean, stdDev (sample, divisor N-1), downsideDeviation (target 0, divisor N), skewness G1 (at least 3 bars), excessKurtosis G2 (at least 4 bars), jarqueBeraStat (at least 8 bars), jarqueBeraPValue = exp(-JB / 2), cornishFisherVar95 (at least 4 bars, losses are negative, null for non-monotonic expansions and flat series). Undefined values are JSON null."
  - subject: Conditional beta (downsideBeta, upsideBeta)
    value: "Using only common dates where the benchmark return is strictly negative (downside) or strictly positive (upside), β = Σ (a - mean_a)(b - mean_b) / Σ (b - mean_b)^2 (means are taken within the subset). Days with 0 return are excluded from both. Null if the subset has less than 3 days or if the sample variance of the benchmark in the subset is less than or equal to 1e-14. This is a regression slope, not a lower partial moment beta. decimal."
```

---

---

## Causal OHLCV Expansion Indicators

<a id="indicators_formulas_ohlcv_method_index"></a>

### OHLCV source method index

| Field | Definition |
| --- | --- |
| Kind | Source-to-implementation reference for P07–P34. Each source ID identifies one original method. Shared tokens expose subsets of several methods. |
| Source | B and C retain their registry classes. Numbers 1–108 follow the method order in `ohlcv_108.html`. Numbers 112, 117 and 118 identify A4, B3 and B4 in `5_ohlcv.html`, respectively. |
| Evidence | Token links resolve to the formula record and its calculation owner. Packet links resolve to the implementation. Original headings may include qualifiers omitted from [search terms](../StockAnalyzer.Avalonia/ViewModels/IndicatorMethodDiscovery.cs). |
| F | [Verified full history at the effective timeframe](API_SPECIFICATION.md#api_specification_residual_channel_full_history) |
| D | [Canonical raw daily history at effective D1](API_SPECIFICATION.md#api_specification_canonical_daily_indicator_input) |
| P | [Pattern-flag readiness](#indicators_formulas_ohlcv_williams_fractal) |
| P25 | New library additions use the seven linked shape types. The combined [BoundaryBreakout](#indicators_formulas_ohlcv_boundary_breakout) remains registered for compatibility and hidden from new library additions. |

| Source ID | Original method | Packet | IndicatorType | Implemented subset | Input |
| --- | --- | --- | --- | --- | --- |
| B117 | Thrust continuity and body expansion (price momentum) | [P07](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/ThrustContinuityMath.cs) | [ThrustContinuity](#indicators_formulas_ohlcv_thrust_continuity) | Prior-bar thrust runs and median body comparison | F |
| B22 | Fractal analysis | [P08](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/WilliamsFractalMath.cs) | [WilliamsFractal](#indicators_formulas_ohlcv_williams_fractal) | Strict five-bar fractal emitted at confirmation | P |
| B8 | RSI failure swing | [P09](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/RsiFailureSwingMath.cs) | [RsiFailureSwing](#indicators_formulas_ohlcv_rsi_failure_swing) | RSI failure-swing confirmation | F |
| B101 | Gap fill analysis | [P10](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/GapRecoveryMath.cs) | [GapRecovery](#indicators_formulas_ohlcv_gap_recovery) | Opening-gap fills, age, active gaps and matured outcomes | D |
| B112 | High/low update frequency and pullback shallowness (structure persistence rate) | [P11](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/BreakoutPersistenceMath.cs) | [BreakoutPersistence](#indicators_formulas_ohlcv_breakout_persistence) | High and low renewal rates and close drawdown relative to net rise | D |
| B14 | Zigzag analysis | [P12](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/ConfirmedLegsMath.cs) | [ConfirmedLegs](#indicators_formulas_ohlcv_confirmed_legs) | Confirmed ZigZag pivot price and side | F |
| B19 | Swing analysis | [P12](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/ConfirmedLegsMath.cs) | [ConfirmedLegs](#indicators_formulas_ohlcv_confirmed_legs) | Price and duration comparisons between confirmed legs | F |
| B118 | Pullback depth and recovery speed (Retracement &amp; Recovery) | [P12](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/ConfirmedLegsMath.cs) | [ConfirmedLegs](#indicators_formulas_ohlcv_confirmed_legs) | Pullback depth and close-based recovery time | F |
| C47 | Time-price symmetry analysis | [P12](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/ConfirmedLegsMath.cs) | [ConfirmedLegs](#indicators_formulas_ohlcv_confirmed_legs) | Joint price and duration symmetry flag | F |
| B4 | Convergence | [P13](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/OscillatorConfirmationMath.cs) | [OscillatorConfirmation](#indicators_formulas_ohlcv_oscillator_confirmation) | Same-side pivot price and RSI agreement | F |
| B9 | Oscillator reversal analysis | [P13](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/OscillatorConfirmationMath.cs) | [OscillatorConfirmation](#indicators_formulas_ohlcv_oscillator_confirmation) | Independent signed RSI re-entry at the 20 and 80 thresholds | F |
| B64 | Regression channel | [P14](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/ResidualChannelMath.cs) | [ResidualChannel](#indicators_formulas_ohlcv_residual_channel) | Rolling 20-bar fit and residual bands | F |
| B74 | Histogram analysis | [P15](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/ReturnHistogramMath.cs) | [ReturnHistogram](#indicators_formulas_ohlcv_return_histogram) | Selected return-bin count and frequency plus current bin | F |
| C76 | Wavelet analysis | [P16](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/CausalHaarMath.cs) | [CausalHaar](#indicators_formulas_ohlcv_causal_haar) | One causal undecimated Haar level with approximation and detail | F |
| B46 | Seasonality analysis | [P17](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/CalendarReturnsMath.cs) | [CalendarReturns](#indicators_formulas_ohlcv_calendar_returns) and [CalendarMarginals](#indicators_formulas_ohlcv_calendar_marginals) | Prior daily observations by joint month-weekday and marginal month/weekday | D |
| B20 | Trendline analysis | [P18](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/SwingChannelMath.cs) | [SwingChannel](#indicators_formulas_ohlcv_swing_channel) | Support through two confirmed swing lows | F |
| B21 | Channel analysis | [P18](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/SwingChannelMath.cs) | [SwingChannel](#indicators_formulas_ohlcv_swing_channel) | Parallel upper boundary and signed close cross | F |
| B40 | Fibonacci analysis | [P19](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/FibonacciMapMath.cs) | [FibonacciMap](#indicators_formulas_ohlcv_fibonacci_map) | Confirmed ABC price levels and elapsed-bar hits | F |
| B41 | Fibonacci retracement | [P19](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/FibonacciMapMath.cs) | [FibonacciMap](#indicators_formulas_ohlcv_fibonacci_map) | Retrace level for the selected ratio | F |
| B42 | Fibonacci extension | [P19](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/FibonacciMapMath.cs) | [FibonacciMap](#indicators_formulas_ohlcv_fibonacci_map) | Extension level for the selected ratio | F |
| B43 | Fibonacci time zones | [P19](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/FibonacciMapMath.cs) | [FibonacciMap](#indicators_formulas_ohlcv_fibonacci_map) | Discrete time hits from the original C pivot | F |
| B36 | Gann theory | [P20](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/GannMapMath.cs) | [GannMap](#indicators_formulas_ohlcv_gann_map) | Single ray, balance, crossing and square levels | F |
| B37 | Gann angles | [P20](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/GannMapMath.cs) | [GannMap](#indicators_formulas_ohlcv_gann_map) | Price-per-bar ray and signed close crossing | F |
| B38 | Gann fan | [P20](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/GannMapMath.cs) | [GannMap](#indicators_formulas_ohlcv_gann_map) | One selected slope at a time | F |
| B39 | Gann square | [P20](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/GannMapMath.cs) | [GannMap](#indicators_formulas_ohlcv_gann_map) | Upper and lower square levels for one step setting | F |
| B35 | Liquidity analysis (estimated from price structure) | [P21](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/LiquidityMapMath.cs) | [LiquidityMap](#indicators_formulas_ohlcv_liquidity_map) | Price-derived pools, touch events and illiquidity | F |
| B86 | Buy-side liquidity | [P21](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/LiquidityMapMath.cs) | [LiquidityMap](#indicators_formulas_ohlcv_liquidity_map) | Nearest active high pool above the close | F |
| B87 | Sell-side liquidity | [P21](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/LiquidityMapMath.cs) | [LiquidityMap](#indicators_formulas_ohlcv_liquidity_map) | Nearest active low pool below the close | F |
| B88 | Equal highs | [P21](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/LiquidityMapMath.cs) | [LiquidityMap](#indicators_formulas_ohlcv_liquidity_map) | Confirmed increment of an equal-high cluster | F |
| B89 | Equal lows | [P21](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/LiquidityMapMath.cs) | [LiquidityMap](#indicators_formulas_ohlcv_liquidity_map) | Confirmed increment of an equal-low cluster | F |
| B92 | Displacement | [P22](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/RangeImpulseMath.cs) | [RangeImpulse](#indicators_formulas_ohlcv_range_impulse) | Signed impulse using prior ATR and gap conditions | F |
| B93 | Premium/discount | [P22](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/RangeImpulseMath.cs) | [RangeImpulse](#indicators_formulas_ohlcv_range_impulse) | Prior-range midpoint, unclipped position and side | F |
| B25 | VSA | [P23](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/SpreadVolumeMath.cs) | [SpreadVolume](#indicators_formulas_ohlcv_spread_volume) and [SpreadVolumeEvidence](#indicators_formulas_ohlcv_spread_volume_evidence) | No Supply and No Demand direction flags and diagnostic ratios only | D |
| B49 | Triple top/bottom | [P24](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/TripleReversalMath.cs) | [TripleReversal](#indicators_formulas_ohlcv_triple_reversal) | First neckline close cross after confirmed triple top or bottom | F |
| B52 | Triangle consolidation | [P25](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs) | [AscendingTriangle](#indicators_formulas_ohlcv_ascending_triangle), [DescendingTriangle](#indicators_formulas_ohlcv_descending_triangle), [SymmetricTriangle](#indicators_formulas_ohlcv_symmetric_triangle) | Triangle formation and first breakout | F |
| B54 | Pennant | [P25](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs) | [Pennant](#indicators_formulas_ohlcv_pennant) | Pennant formation and first breakout | F |
| B55 | Wedge | [P25](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs) | [RisingWedge](#indicators_formulas_ohlcv_rising_wedge), [FallingWedge](#indicators_formulas_ohlcv_falling_wedge) | Wedge formation and first breakout | F |
| B56 | Rectangle | [P25](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs) | [Rectangle](#indicators_formulas_ohlcv_rectangle) | Rectangle formation and first breakout | F |
| C57 | Cup with handle | [P26](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/CupHandleMath.cs) | [CupHandle](#indicators_formulas_ohlcv_cup_handle) | Archived pure-shape cup-with-handle completion flag (`[Obsolete]`; de-registered from factory and catalogs) | F |
| B91 | Mitigation block | [P27](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/FailedSwingZoneMath.cs) | [FailedSwingZone](#indicators_formulas_ohlcv_failed_swing_zone) and [SwingRetestLevels](#indicators_formulas_ohlcv_swing_retest_levels) | Failed-swing zone boundaries, first retest and retested edge levels | F |
| C94 | AMD model | [P28](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/DailyAmdMath.cs) | [DailyAmd](#indicators_formulas_ohlcv_daily_amd) and [DailyAmdRange](#indicators_formulas_ohlcv_daily_amd_range) | Daily bar approximation of phase, side, frozen ten-bar range and phase age without sessions | D |
| B44 | Cycle analysis | [P29](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/NominalCyclesMath.cs) | [NominalCycles](#indicators_formulas_ohlcv_nominal_cycles) | One automatic or fixed nominal period and phase | D |
| C45 | Hurst cycle theory | [P29](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/NominalCyclesMath.cs) | [NominalCycles](#indicators_formulas_ohlcv_nominal_cycles) | Single-period FLD, trend lines, signal and target | D |
| B102 | Ichimoku Kinko Hyo theory | [P30](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/IchimokuProjectionsMath.cs) | [IchimokuProjections](#indicators_formulas_ohlcv_ichimoku_projections) | N, V, E and NT price targets, wave and basic time hits | F |
| B82 | Smart Money Concepts (SMC) | [P31](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/StructureConfluenceMath.cs) | [StructureConfluence](#indicators_formulas_ohlcv_structure_confluence) and [OrderedStructureEvidence](#indicators_formulas_ohlcv_ordered_structure_evidence) | Same-bar agreement and ordered sweep-shift-imbalance progression of structure, liquidity and imbalance groups | F |
| B95 | Price action analysis | [P32](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/ReversalEvidenceMath.cs) | [ReversalEvidence](#indicators_formulas_ohlcv_reversal_evidence) | Normalized wicks and signed body | F |
| B100 | Contrarian analysis (price/volume estimation) | [P32](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/ReversalEvidenceMath.cs) | [ReversalEvidence](#indicators_formulas_ohlcv_reversal_evidence) and [ReversalContext](#indicators_formulas_ohlcv_reversal_context) | Volume-conditioned reversal setup and confirmation | F |
| B96 | Market cycle theory | [P33](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/MarketPhasesMath.cs) | [MarketPhases](#indicators_formulas_ohlcv_market_phases) and [MarketPhaseTransitions](#indicators_formulas_ohlcv_market_phase_transitions) | Range-based phase, duration and adjacent phase changes | F |
| B12 | Dow theory | [P34](../StockAnalyzer.Core/MathUtils/OhlcvExpansion/DowConfirmationMath.cs) | [DowConfirmation](#indicators_formulas_ohlcv_dow_confirmation) | Single-symbol swing trend and volume confirmation | F |

<a id="indicators_formulas_ohlcv_thrust_continuity"></a>

### Thrust Continuity

```yaml
id: indicators_formulas_ohlcv_thrust_continuity
kind: formula
scope: ThrustContinuity
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/ThrustContinuityMath.cs
    symbol: ThrustContinuityMath.Fill
  parameters:
    owner: CoreThrustContinuityParameter
    prior_body_bars: 20
  outputs:
    UpRun: PeriodCount
    DownRun: PeriodCount
    BodyRatio: Ratio
  main_alias: UpRun
  conditions:
    - The runs use the previous valid bar within the same uninterrupted segment; an equal threshold is not a breakout.
    - Both runs start at zero on the first valid bar. The median compares only the preceding bars, never the current body. The first eligible ratio is on the twenty-first valid bar of the segment.
    - Insufficient history or a zero median leaves BodyRatio null without invalidating the runs.
    - An invalid candle or decimal overflow leaves all values null at that bar and resets the segment without backfilling.
  history: Full screener history for the consecutive runs; the body window is not a cap on those runs.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  display: UpRun and DownRun in the sub-chart; BodyRatio in the Data Window.
```

<a id="indicators_formulas_ohlcv_williams_fractal"></a>

### Williams Fractal

```yaml
id: indicators_formulas_ohlcv_williams_fractal
kind: formula
scope: WilliamsFractal
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/WilliamsFractalMath.cs
    symbol: WilliamsFractalMath.StrictAt
  parameters:
    owner: CoreWilliamsFractalParameter
    window_bars: 5
    direction_mode_default: Both
  outputs:
    Main: BooleanFlag
    Direction: SignalFlag
    BullishWilliamsFractal: SignalFlag
    BearishWilliamsFractal: SignalFlag
  conditions:
    - The center is evaluated only on the fifth bar of the complete valid window; there is no retrospective signal on the center bar.
    - Comparisons are strict against both bars on each side. A tied high or low cannot satisfy the corresponding flag.
    - The center low is bullish and the center high is bearish. Direction filtering precedes aggregation. If both are retained, both side flags remain and Direction is positive.
    - Invalid candles restart readiness. Before readiness the series are null; a ready bar with neither enabled direction present yields zero.
  history: The existing pattern-flag warmup request of 500 bars is separate from the five-bar calculation minimum.
```

<a id="indicators_formulas_ohlcv_rsi_failure_swing"></a>

### RSI Failure Swing

```yaml
id: indicators_formulas_ohlcv_rsi_failure_swing
kind: formula
scope: RsiFailureSwing
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/RsiFailureSwingMath.cs
    symbol: RsiFailureSwingMath.State.Advance
  rsi_reference:
    path: StockAnalyzer.Core/Models/Indicators/Oscillators/CoreRsiIndicator.cs
    symbol: CoreRsiIndicator.AdvanceWilder
  parameters:
    owner: CoreRsiFailureSwingParameter
    rsi_period_bars: 14
    direction_mode_default: Both
    maximum_candidate_age_bars: 50
  outputs:
    Main: BooleanFlag
    Direction: SignalFlag
    BullishRsiFailureSwing: SignalFlag
    BearishRsiFailureSwing: SignalFlag
  conditions:
    - The top and mirrored bottom use independent candidates and strict entry beyond 70 and 30 respectively. Returning to the boundary or beyond in the return or confirmation state discards the old candidate before other guards.
    - A candidate is eligible through age 50; readiness starts on the eighteenth valid bar of a segment. Before readiness the series are null, not inactive zero flags.
    - After direction filtering, enabled flags emit on the confirmation bar only. Invalid candles and decimal overflow null the affected bar and reset the RSI seed and both candidates.
  history: Full screener history; the generic 500-bar flag warmup request and the 18-bar calculation minimum serve separate roles.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  compatibility: The existing RSI shares its fixed-period arithmetic without changing its public gap or overflow behavior.
```

<a id="indicators_formulas_ohlcv_gap_recovery"></a>

### Gap Recovery

```yaml
id: indicators_formulas_ohlcv_gap_recovery
kind: formula
scope: GapRecovery
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/GapRecoveryMath.cs
    symbol: GapRecoveryMath.Fill
  parameters:
    owner: CoreGapRecoveryParameter
    maximum_age_bars: 20
    configurable: false
  outputs:
    FilledCount: PeriodCount
    NewestFillAge: PeriodCount
    ActiveCount: PeriodCount
    MaturedHit: BooleanFlag
    Probability: Ratio
  main_alias: FilledCount
  conditions:
    - Opening gaps use the previous valid close within one uninterrupted segment; an unchanged open is not a gap.
    - An up gap is filled at or below its target and a down gap at or above its target. The origin bar is eligible; the twentieth subsequent bar is checked for a fill before expiry.
    - FilledCount counts all fills on the current bar. NewestFillAge is the age of the most recent origin filled on that bar, or null if none. ActiveCount excludes filled or expired gaps.
    - MaturedHit reports one or zero at maturity for a gap origin, and otherwise null. Probability uses only matured gaps in the current segment, is null before the first maturity, and is not backfilled.
    - An invalid candle or nonpositive low nulls that bar and resets the segment. Null candle entries or non-increasing timestamps reject the calculation.
  display: FilledCount and ActiveCount in the sub-chart; other series in the Data Window.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_canonical_daily_indicator_input
```

<a id="indicators_formulas_ohlcv_breakout_persistence"></a>

### Breakout Persistence

```yaml
id: indicators_formulas_ohlcv_breakout_persistence
kind: formula
scope: BreakoutPersistence
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/BreakoutPersistenceMath.cs
    symbol: BreakoutPersistenceMath.Fill
  parameters:
    owner: CoreBreakoutPersistenceParameter
    event_window_bars: 20
    comparison_lookback_bars: 20
    configurable: false
  outputs:
    HighRate: Ratio
    LowRate: Ratio
    AdverseRatio: Ratio
  main_alias: HighRate
  conditions:
    - HighRate and LowRate count strict highs and strict lows independently against each event bar's preceding lookback, then normalize by the event window. A tied threshold is not a breakout; no events yields zero when ready.
    - AdverseRatio uses the maximum peak-to-later-trough close drawdown over the interval from the event window's preceding bar through its last bar, inclusive. The denominator is the net close rise over that interval; a nonpositive rise makes only AdverseRatio null.
    - An invalid candle, nonpositive low or decimal overflow nulls all named outputs at the affected bar and restarts on the next valid bar without backfilling. Null candle entries or non-increasing timestamps reject the calculation.
  history:
    normal_warmup_bars: 40
    first_ready_index: 39
    public_request_bars: 0
    request_zero_means: Full history from the same origin through the cutoff; calculate before slicing, since clipping can hide a prior overflow reset.
    path: StockAnalyzer.Core/Services/ScreenerHistoryRequirements.cs
    symbol: ScreenerHistoryRequirements.RequiresFullHistory
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_canonical_daily_indicator_input
  display: HighRate and LowRate in the sub-chart; AdverseRatio in the Data Window. Main is not displayed twice.
```

<a id="indicators_formulas_ohlcv_confirmed_legs"></a>

### Confirmed Legs

```yaml
id: indicators_formulas_ohlcv_confirmed_legs
kind: formula
scope: ConfirmedLegs
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/ConfirmedLegsMath.cs
    symbol: ConfirmedLegsMath.LegState.Advance
  pivot_reference:
    path: StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
    symbol: CausalZigZag.State.Advance
  parameters:
    owner: CoreConfirmedLegsParameter
    reversal_threshold_percent: 5
    minimum_atr_multiplier: 0
    fractal_bars: 0
    symmetry_bounds_inclusive: [0.9, 1.1]
    maximum_recovery_age_bars: 250
  outputs:
    PivotPrice: PriceNative
    PivotSide: Dimensionless
    PriceRatio: Ratio
    TimeRatio: Ratio
    Symmetric: BooleanFlag
    Depth: Ratio
    RecoveryBars: PeriodCount
  main_alias: PivotPrice
  conditions:
    - PivotPrice and PivotSide appear only at confirmation, with positive side for highs and negative side for lows. Completed-leg ratios use original pivot positions.
    - Symmetry is unavailable if either ratio is missing. Recovery uses the first qualifying close after the original pullback pivot, not a wick, and is not published before the pivot is confirmed.
    - Publication age is counted from the original pullback pivot and must not exceed 250 bars; a timely close with late confirmation is not published.
    - Invalid candles and decimal overflow null all outputs on that bar and reset both pivot and leg state. Prior confirmed values are never backfilled or discarded.
  history: Full screener history.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  display: PivotPrice uses dots on the price chart; the other named series remain in the Data Window.
  compatibility: The public batch CausalZigZag.Extract retains its existing results and exceptions.
```

<a id="indicators_formulas_ohlcv_oscillator_confirmation"></a>

### Oscillator Confirmation

```yaml
id: indicators_formulas_ohlcv_oscillator_confirmation
kind: formula
scope: OscillatorConfirmation
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/OscillatorConfirmationMath.cs
    symbol: OscillatorConfirmationMath.Fill
  pivot_reference:
    path: StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
    symbol: CausalZigZag.State.Advance
  rsi_reference:
    path: StockAnalyzer.Core/Models/Indicators/Oscillators/CoreRsiIndicator.cs
    symbol: CoreRsiIndicator.AdvanceWilder
  parameters:
    owner: CoreOscillatorConfirmationParameter
    rsi_period_bars: 14
    lower_reentry_threshold: 20
    upper_reentry_threshold: 80
    pivot_settings_owner: CoreConfirmedLegsParameter
  outputs:
    Converges: BooleanFlag
    Reentry: SignalFlag
  main_alias: Converges
  conditions:
    - Converges is evaluated on a confirmed pivot against the immediately preceding pivot of the same side. The RSI samples are from the original pivot bars, not their confirmation bars.
    - Missing comparison data leaves Converges null. Equal prices or RSI and unlike valid directions are non-agreement, not missing data.
    - Reentry is independent of pivot availability. It uses consecutive RSI values and emits a signed crossing or zero when ready; missing RSI leaves Reentry null.
    - Invalid candles and decimal overflow null both named outputs on that bar and reset all dependent state without backfilling.
  history: Full screener history.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  display: The named series use the existing sub-chart; the Main alias is not duplicated in the chart or Data Window.
```

<a id="indicators_formulas_ohlcv_residual_channel"></a>

### Residual Channel

```yaml
id: indicators_formulas_ohlcv_residual_channel
kind: formula
scope: ResidualChannel
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/ResidualChannelMath.cs
    symbol: ResidualChannelMath.Fill
  parameters:
    owner: CoreResidualChannelParameter
    window_bars: 20
    deviation_multiplier: 2
    configurable: false
  outputs:
    Fit: PriceNative
    Upper: PriceNative
    Lower: PriceNative
  main_alias: Fit
  conditions:
    - The trailing close-only least-squares fit is evaluated at the current bar, without future inputs. The bands are the fit plus or minus the configured multiple of the population residual standard deviation; residual variance divides by the window length.
    - Preserve the existing regression operation order. Squares are evaluated in decimal and added in order in double, then the square root is narrowed once with IndicatorCalculationHelper.ToDecimalOrNull. This accumulation exception is specific to ResidualChannel compatibility, not a general permission to use double.
    - Invalid candles, nonpositive lows, arithmetic overflow and failed standard deviation narrowing null all three outputs on that bar and restart on the next valid bar without backfilling. Null entries or non-increasing timestamps reject the calculation.
  compatibility:
    drawing: Equivalent Fit and bands to RegressionTrendValues for the same valid 20 closes and multiplier; existing drawing behavior and exceptions remain unchanged.
    linear_regression: Equivalent endpoint Fit to CoreLinearRegressionIndicator for the same valid close window, not a new output on that indicator.
  history:
    normal_warmup_bars: 20
    first_ready_index: 19
    public_request_bars: 0
    request_zero_means: Full history from the same origin through the cutoff; not a 20-bar cap or an empty input.
    path: StockAnalyzer.Core/Services/ScreenerHistoryRequirements.cs
    symbol: ScreenerHistoryRequirements.RequiresFullHistory
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  display: Fit, Upper and Lower on the main chart, without duplicating Main.
```

<a id="indicators_formulas_ohlcv_return_histogram"></a>

### Return Histogram

```yaml
id: indicators_formulas_ohlcv_return_histogram
kind: formula
scope: ReturnHistogram
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/ReturnHistogramMath.cs
    symbols: [ReturnHistogramMath.Fill, ReturnHistogramMath.CountBins]
  indicator_reference:
    path: StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreReturnHistogramIndicator.cs
    symbol: CoreReturnHistogramIndicator
  parameters:
    path: StockAnalyzer.Core/Models/Parameters/CoreReturnHistogramParameter.cs
    owner: CoreReturnHistogramParameter
    return_count: 100
    bin_count: 10
    selected_bin: {name: SelectedBin, default: 0, min: 0, max: 9}
  outputs:
    Count: PeriodCount
    Frequency: Ratio
    CurrentBin: Dimensionless
  main_alias: Count
  conditions:
    - Uses the latest 100 simple close-to-close returns through the current bar, without volume weighting.
    - Decimal bins move with the current window from low to high; each bin includes its lower edge, and only the highest bin includes its upper edge.
    - A flat window places all returns in bin 0. Count and Frequency describe the selected bin; CurrentBin is the latest return's zero-based bin regardless of selection.
    - An invalid candle, nonpositive low, or decimal overflow leaves all outputs null on that bar and resets the segment. Null candle entries or non-increasing timestamps reject the calculation.
  history:
    normal_warmup_bars: 101
    screener: Full history; a truncated window can hide an earlier overflow reset.
    path: StockAnalyzer.Core/Services/ScreenerHistoryRequirements.cs
    symbol: ScreenerHistoryRequirements.RequiresFullHistory
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  display: The sub-chart renders Count only; Frequency and CurrentBin remain in the result and Data Window.
```

<a id="indicators_formulas_ohlcv_causal_haar"></a>

### Causal Undecimated Haar (One-Sided)

```yaml
id: indicators_formulas_ohlcv_causal_haar
kind: formula
scope: CausalHaar
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/CausalHaarMath.cs
    symbol: CausalHaarMath.FillChunk
  indicator_reference:
    path: StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreCausalHaarIndicator.cs
    symbol: CoreCausalHaarIndicator
  parameters:
    path: StockAnalyzer.Core/Models/Parameters/CoreCausalHaarParameter.cs
    owner: CoreCausalHaarParameter
    level: {name: Level, default: 2, min: 1, max: 8}
  outputs:
    Approximation: PriceNative
    Detail: PriceNative
  main_alias: Approximation
  comparison_units: {Approximation: PriceLevel, Detail: PriceDifference}
  conditions:
    - A causal undecimated Haar variant on close prices, not CWT. Each stage combines the current and an older approximation; detail uses the newest-minus-older sign.
    - No centering, padding, decimation or wraparound. Chunks of at most 10000 bars carry the same state on to the next chunk.
    - An invalid candle, nonpositive low or decimal overflow leaves both outputs null on that bar and restarts the segment. Null candle entries or non-increasing timestamps reject the calculation.
  history:
    normal_warmup_bars: '2^Level consecutive valid bars after reset'
    public_history: Same-origin full history; shorter windows can hide an overflow reset.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  display: Approximation on the main chart; Detail in the Data Window. Do not duplicate Main.
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/CausalHaarTests.cs
```

<a id="indicators_formulas_ohlcv_calendar_returns"></a>

### Calendar Returns

```yaml
id: indicators_formulas_ohlcv_calendar_returns
kind: formula
scope: CalendarReturns
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/CalendarReturnsMath.cs
    symbol: CalendarReturnsMath.Fill
  indicator_reference:
    path: StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreCalendarReturnsIndicator.cs
    symbol: CoreCalendarReturnsIndicator
  parameters:
    path: StockAnalyzer.Core/Models/Parameters/CoreCalendarReturnsParameter.cs
    owner: CoreCalendarReturnsParameter
    joint_buckets: 84
  outputs:
    Samples: PeriodCount
    Mean: Ratio
    WinRate: Ratio
  main_alias: Samples
  conditions:
    - Group simple one-bar close returns by the later bar's supplied trading-date month and weekday together; do not convert time zones or insert calendar bars.
    - Read the prior observations in the current bucket before adding the current return. Mean is the arithmetic mean; WinRate is the fraction strictly above zero. This is not the complete-month seasonality matrix.
    - The first valid bar and an unseen bucket give Samples 0 with Mean and WinRate null. An invalid candle, nonpositive low or decimal overflow leaves all outputs null on that bar and resets all buckets and the previous close. Null candle entries or non-increasing timestamps reject the calculation.
  history:
    normal_warmup_bars: 1
    published_history_request_bars: 0
    public_history: Full canonical D1 history from the same origin through the effective cutoff.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_canonical_daily_indicator_input
  display: Samples on the sub-chart; all three named series in the Data Window, without a duplicate Main.
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/CalendarReturnsTests.cs
```

<a id="indicators_formulas_ohlcv_calendar_marginals"></a>

### Month and weekday daily returns

```yaml
id: indicators_formulas_ohlcv_calendar_marginals
kind: formula
scope: CalendarMarginals
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/CalendarMarginalsMath.cs, symbol: CalendarMarginalsMath.Fill}
  indicator_reference: {path: StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreCalendarMarginalsIndicator.cs, symbol: CoreCalendarMarginalsIndicator}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreCalendarMarginalsParameter.cs, adjustable: false, month_buckets: 12, weekday_buckets: 7}
  joint_owner: indicators_formulas_ohlcv_calendar_returns
  outputs:
    MonthSamples: PeriodCount
    MonthMean: Ratio
    MonthWinRate: Ratio
    WeekdaySamples: PeriodCount
    WeekdayMean: Ratio
    WeekdayWinRate: Ratio
  main_alias: MonthSamples
  conditions:
    - Group simple one-bar close returns independently by the later bar's supplied trading-date Month - 1 (12 buckets) and DayOfWeek (7 buckets), without time-zone conversion, calendar padding or pooling month averages into weekdays.
    - On each valid bar (IsValid and Low > 0), publish each marginal bucket's prior Count, Sum / Count and Wins / Count before updating both buckets with the checked return; a zero prior count emits 0, null, null.
    - First valid bar seeds previous close only. Only strictly positive returns increment Wins; zero returns are non-wins.
    - Neither year boundaries nor ordinary non-trading gaps reset the buckets. An invalid bar or checked OverflowException in either bucket update resets all 19 buckets and previous close atomically, nulls all six outputs on the fault row, and restarts on the next valid bar.
  history:
    normal_warmup_bars: 1
    published_history_request_bars: 0
    public_history: Full canonical D1 history from the same origin through the effective cutoff.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_canonical_daily_indicator_input
  display: Only MonthSamples and WeekdaySamples as subpanel lines with automatic Y range; all six named series in the Data Window, Screener, Backtest and MCP without a duplicate Main or independent DSL selections.
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/CalendarMarginalsTests.cs
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/CalendarReturnsTests.cs
- Tests/McpServer/CalculateIndicatorsToolTests.cs
```

<a id="indicators_formulas_ohlcv_swing_channel"></a>

### Swing Channel

```yaml
id: indicators_formulas_ohlcv_swing_channel
kind: formula
scope: SwingChannel
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/SwingChannelMath.cs
    symbols: [SwingChannelMath.Fill, SwingChannelMath.Channel.Evaluate]
  indicator_reference:
    path: StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreSwingChannelIndicator.cs
    symbol: CoreSwingChannelIndicator
  parameters:
    path: StockAnalyzer.Core/Models/Parameters/CoreSwingChannelParameter.cs
    owner: CoreSwingChannelParameter
    max_older_anchor_age_bars: 250
  pivot_reference:
    path: StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
    symbol: CausalZigZag.State.Advance
    parameters: StockAnalyzer.Core/Models/Parameters/CoreConfirmedLegsParameter.cs
    settings: {threshold_percent: 5, min_atr_multiplier: 0, fractal_bars: 0}
  outputs:
    Support: PriceNative
    Upper: PriceNative
    Break: SignalFlag
  main_alias: Support
  conditions:
    - Project Support through the last two causal swing lows confirmed strictly before the output bar. Over their inclusive anchor interval, reject the pair if any low is below Support; the channel width is the maximum height of a high above Support on that interval.
    - Upper is Support plus that constant width. Use the same anchors and width to evaluate the previous and current bars. Break is +1 if the previous close was at or below its Upper and the current close is strictly above its Upper, -1 if the previous close was at or above its Support and the current close is strictly below its Support, otherwise 0.
    - All outputs are null if the anchors are unavailable or invalid, the width is not positive, or the current bar is more than 250 bars after the older pivot index. Cache width only for the same pair inside the calculation.
    - An invalid candle, nonpositive low or decimal overflow leaves all outputs null on that bar and resets both pivot and channel state. Null candle entries or non-increasing timestamps reject the calculation.
  history:
    public_history: Same-origin full history; two eligible confirmed lows are required and the 250-bar anchor age is not a finite input-history requirement.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  display: Support and Upper on the main chart; Break in the Data Window. Do not duplicate Main.
  training_default:
    path: StockAnalyzer.Core/Models/Training/FeatureChannelNormalizationDefaults.cs
    symbol: FeatureChannelNormalizationDefaults.ForIndicator
    scope: Newly selected SwingChannel type; default only, does not change Break or existing feature settings.
    normalization: WindowMinMax
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/SwingChannelTests.cs
- Tests/StockAnalyzer.Core.Tests/Models/FeatureChannelNormalizationDefaultsTests.cs
```

<a id="indicators_formulas_ohlcv_fibonacci_map"></a>

### Fibonacci Map

```yaml
id: indicators_formulas_ohlcv_fibonacci_map
kind: formula
scope: FibonacciMap
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/FibonacciMapMath.cs
    symbols: [FibonacciMapMath.Fill, FibonacciMapMath.IsTimeHit]
  indicator_reference:
    path: StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreFibonacciMapIndicator.cs
    symbol: CoreFibonacciMapIndicator
  parameters:
    path: StockAnalyzer.Core/Models/Parameters/CoreFibonacciMapParameter.cs
    owner: CoreFibonacciMapParameter
    retracement: {name: RetracementRatio, default: 0.618, allowed: [0.236, 0.382, 0.5, 0.618, 0.786]}
    extension: {name: ExtensionRatio, default: 1.618, allowed: [1, 1.272, 1.618, 2.618]}
  pivot_reference:
    path: StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
    symbol: CausalZigZag.State.Advance
    parameters: StockAnalyzer.Core/Models/Parameters/CoreConfirmedLegsParameter.cs
    settings: {threshold_percent: 5, min_atr_multiplier: 0, fractal_bars: 0}
  outputs: {Retrace: PriceNative, Extension: PriceNative, TimeHit: BooleanFlag}
  main_alias: Retrace
  conditions:
    - Use the latest confirmed alternating A, B, C pivots. Update the triple on its confirmation bar before evaluation. Retrace is measured from B over leg A to B; Extension projects that same signed leg from C.
    - TimeHit uses the calculation-bar age from the original C pivot, not the confirmation bar. Hit offsets are 1, 2, 3, 5, 8, 13, 21, 34, 55 and 89. Do not backfill hits before confirmation. After 89, TimeHit stays 0 and the price levels remain until replacement or reset.
    - Before the first triple all outputs are null. An invalid OHLCV candle, nonpositive low or decimal overflow leaves all outputs null on that bar and resets the segment. Null candle entries or non-increasing timestamps reject the calculation.
    - The drawing Time Zone spacing is independent and unchanged.
  history:
    published_history_request_bars: 0
    public_history: Same-origin full history through the effective cutoff.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  display: Retrace and Extension on the main chart; TimeHit in the Data Window. Do not duplicate Main.
  training_default:
    path: StockAnalyzer.Core/Models/Training/FeatureChannelNormalizationDefaults.cs
    symbol: FeatureChannelNormalizationDefaults.ForIndicator
    scope: New FibonacciMap type in PriceNative; default only, not a reclassification of TimeHit or a change to existing settings.
    normalization: WindowMinMax
source:
- StockAnalyzer.Core/Models/Indicators/IndicatorOutputUnitCatalog.cs
- StockAnalyzer.Core/Models/Indicators/IndicatorChartSuppression.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/FibonacciMapTests.cs
- Tests/StockAnalyzer.Core.Tests/Models/FeatureChannelNormalizationDefaultsTests.cs
```

<a id="indicators_formulas_ohlcv_gann_map"></a>

### Gann Map

```yaml
id: indicators_formulas_ohlcv_gann_map
kind: formula
scope: GannMap
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/GannMapMath.cs
    symbol: GannMapMath.Fill
  indicator_reference:
    path: StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreGannMapIndicator.cs
    symbol: CoreGannMapIndicator
  parameters:
    path: StockAnalyzer.Core/Models/Parameters/CoreGannMapParameter.cs
    owner: CoreGannMapParameter
    time_price: {names: [TimeRatio, PriceRatio], default: '1:1', pairs: ['1:8', '1:4', '1:3', '1:2', '1:1', '2:1', '3:1', '4:1', '8:1']}
    square_step: {name: SquareStep, default: 1, min: 1, max: 8, unit: 45 degrees per step}
  pivot_reference:
    path: StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
    symbol: CausalZigZag.State.Advance
    parameters: StockAnalyzer.Core/Models/Parameters/CoreConfirmedLegsParameter.cs
    settings: {threshold_percent: 5, min_atr_multiplier: 0, fractal_bars: 0}
  fan_ratio_reference:
    path: StockAnalyzer.Core/Drawing/Values/GannFanValues.cs
    symbol: GannFanValues.Ratios
  square_reference:
    path: StockAnalyzer.Core/Drawing/Values/GannSquareOfNineValues.cs
    symbol: GannSquareOfNineValues.SingleLevel
  outputs: {Ray: PriceNative, Balance: Ratio, Cross: SignalFlag, SquareUp: PriceNative, SquareDown: PriceNative}
  main_alias: Ray
  conditions:
    - Use the last pair confirmed strictly before the output bar. A pivot first affects the next bar. The ray slope is in price per calculation bar, not price per second or per pixel. Balance compares the absolute close distance from the newer pivot to its unscaled absolute projection distance; a zero denominator gives null.
    - Use the same ray for both bar comparisons. Cross is +1 when the previous close is at or below its ray and the current close is strictly above its ray, -1 for the opposite crossing, otherwise 0.
    - SquareUp and SquareDown use the existing drawing owner's 45-degree step factors at the newer pivot. A nonpositive downward root or a level the owner cannot represent gives null for that level. The old drawing output and renderer are unchanged.
    - Before the first eligible pair all outputs are null. An invalid OHLCV candle, nonpositive low or decimal overflow leaves all outputs null on that bar and resets the segment. Null candle entries or non-increasing timestamps reject the calculation.
  history:
    published_history_request_bars: 0
    public_history: Same-origin full history through the effective cutoff.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  display: Ray, SquareUp and SquareDown on the main chart; Balance and Cross in the Data Window. Do not duplicate Main.
  training_default:
    path: StockAnalyzer.Core/Models/Training/FeatureChannelNormalizationDefaults.cs
    symbol: FeatureChannelNormalizationDefaults.ForIndicator
    scope: New GannMap type in PriceNative; default only, not a reclassification of secondary outputs or a change to existing settings.
    normalization: WindowMinMax
source:
- StockAnalyzer.Core/Models/Indicators/IndicatorOutputUnitCatalog.cs
- StockAnalyzer.Core/Models/Indicators/IndicatorChartSuppression.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/GannMapTests.cs
- Tests/StockAnalyzer.Core.Tests/Models/FeatureChannelNormalizationDefaultsTests.cs
```

<a id="indicators_formulas_ohlcv_liquidity_map"></a>

### Liquidity Map

```yaml
id: indicators_formulas_ohlcv_liquidity_map
kind: formula
scope: LiquidityMap
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/LiquidityMapMath.cs, symbol: LiquidityMapMath.Fill}
  observation_reference: {path: StockAnalyzer.Core/Services/Analysis/PatternEngines/Smc/SmcAnalysisEngine.cs, symbol: SmcAnalysisEngine.LiquidityObserver}
  main_alias: BuyLevel
  outputs: {BuyLevel: price, SellLevel: price, EqualHigh: boolean, EqualLow: boolean, Illiquidity: inverse_traded_value}
  levels: After both sides are evaluated, select the nearest active SingleHigh/EqualHighs strictly above the close and SingleLow/EqualLows strictly below. If none exists on a side, that level alone is null. Exclude inducement and all non-active pools.
  touches: EqualHigh and EqualLow are independent 0/1 events at pivot confirmation, set only when the existing cluster increments its touch count; retain the event even if that pool loses eligibility on this bar. An outside bar can set both flags.
  illiquidity: "I[t] = abs((C[t] - C[t-1]) / C[t-1]) / (C[t] * V[t]). The first valid bar in a segment or zero volume gives null for I alone. A zero return with positive turnover gives 0. This is not the existing volume-based Amihud moving average."
  invalidity: Invalid OHLCV or an overflow in actual evaluation makes all five values null, discards the old segment and starts anew on the next valid bar. A disabled auxiliary prefix cache alone does not reset the segment. Null candle entries or non-increasing timestamps reject the input.
  history: Same-origin full history through the effective calculation cutoff (public requirement 0). The reference ATR at bar t uses the legacy calculation for the current valid segment ending at t, not later bars; a fixed suffix is not sufficient.
  display: One price overlay with BuyLevel and SellLevel only; the Data Window, screener, backtest, and MCP expose all five named series. Main is not an additional plotted series. InverseTradedValue is not implicitly invariant on a normalized comparison chart.
  training_default: PriceNative (WindowMinMax) for this indicator; not a reclassification of secondary series.
  api_contract: {path: docs/API_SPECIFICATION.md, section: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Services/Analysis/PatternEngines/PatternSeriesContext.cs
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreLiquidityMapIndicator.cs
- StockAnalyzer.Core/Models/Indicators/IndicatorOutputUnitCatalog.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/LiquidityMapTests.cs
- Tests/McpServer/CatalogToolsTests.cs
```

<a id="indicators_formulas_ohlcv_range_impulse"></a>

### Range Impulse

```yaml
id: indicators_formulas_ohlcv_range_impulse
kind: formula
scope: RangeImpulse
definition:
  calculation_reference:
    path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/RangeImpulseMath.cs
    symbol: RangeImpulseMath.Fill
  indicator_reference:
    path: StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreRangeImpulseIndicator.cs
    symbol: CoreRangeImpulseIndicator
  constants:
    path: StockAnalyzer.Core/Models/Parameters/CoreRangeImpulseParameter.cs
    owner: CoreRangeImpulseParameter
    prior_range_bars: 20
    atr_bars: 14
    atr_multiplier: 1
  atr_reference:
    path: StockAnalyzer.Core/Services/Analysis/PatternEngines/PatternMath.cs
    symbol: PatternMath.TryAtrCtx
  outputs: {Equilibrium: PriceNative, Position: Ratio, PremiumSide: Dimensionless, Impulse: SignalFlag}
  main_alias: Equilibrium
  conditions:
    - Use the preceding 20 valid consecutive bars, excluding the current bar. Equilibrium is the midpoint of their highest high and lowest low. Position measures the current close in their range without clipping. PremiumSide classifies the close relative to the midpoint as -1, 0 or +1.
    - A flat range retains Equilibrium but yields null for Position and PremiumSide. Impulse readiness is independent; unavailable or nonpositive prior ATR yields null for Impulse.
    - "Compare the absolute current body strictly above the ATR threshold ending at the prior bar. Require a strict same-direction price gap to the bar two bars back: current low above the prior high for an up event, or current high below the prior low for a down event. Do not inspect the middle bar's color. Return signed Impulse only when both tests pass, otherwise 0. This is not the existing SMC displacement or FVG detector."
    - An invalid candle or decimal overflow leaves all outputs null on that bar and resets the segment. Null candle entries or non-increasing timestamps reject the calculation.
  history:
    normal_range_warmup_bars: 21
    normal_impulse_minimum_bars: 16
    published_history_request_bars: 0
    public_history: Same-origin full history through the effective cutoff; a fixed range or ATR window does not reproduce overflow resets.
  api_contract:
    path: docs/API_SPECIFICATION.md
    section: api_specification_residual_channel_full_history
  display: Equilibrium on the main chart; Position, PremiumSide and Impulse in the Data Window. Do not duplicate Main.
  training_default:
    path: StockAnalyzer.Core/Models/Training/FeatureChannelNormalizationDefaults.cs
    symbol: FeatureChannelNormalizationDefaults.ForIndicator
    scope: New RangeImpulse type in PriceNative; default only, not a reclassification of secondary outputs or a change to existing settings.
    normalization: WindowMinMax
source:
- StockAnalyzer.Core/Models/Indicators/IndicatorOutputUnitCatalog.cs
- StockAnalyzer.Core/Models/Indicators/IndicatorChartSuppression.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/RangeImpulseTests.cs
- Tests/StockAnalyzer.Core.Tests/Models/FeatureChannelNormalizationDefaultsTests.cs
```

<a id="indicators_formulas_ohlcv_spread_volume"></a>

### Spread Volume

```yaml
id: indicators_formulas_ohlcv_spread_volume
kind: formula
scope: SpreadVolume
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/SpreadVolumeMath.cs, symbol: SpreadVolumeMath.At}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreSpreadVolumeParameter.cs}
  outputs: {Main: BooleanFlag, Direction: SignalFlag, BullishSpreadVolume: SignalFlag, BearishSpreadVolume: SignalFlag}
  readiness: First eligible on the 21st consecutive valid daily bar. Current zero spread or volume, or unavailable or zero prior mean spread or volume, yields null rather than a non-match.
  conditions:
    - Current high-low spread must be strictly below the preceding 20-bar mean spread. Current volume must be strictly below each of the preceding two volumes and the preceding 20-bar mean volume. Both means exclude the current bar.
    - A higher close than the preceding close, in the lower half of the current range including its midpoint, flags bearish no-demand. A lower close in the upper half including its midpoint flags bullish no-supply. An equal close is not a signal.
  result: Non-matches return zero. Main records presence after direction filtering (default Both); bullish is +1 and bearish is -1. These proxies do not infer institutional intent.
  reset: Invalid OHLCV or arithmetic overflow leaves all four outputs null and restarts the consecutive-bar warmup.
  display: Only the two named side flags appear on the sub-chart and in the Data Window; Main and Direction remain available to calculation consumers.
  history: {published_history_request_bars: 0, api_contract: api_specification_canonical_daily_indicator_input}
source:
- StockAnalyzer.Core/Models/Indicators/PatternFlags/Ohlcv/CoreSpreadVolumeIndicator.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/PatternMath.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/SpreadVolumeTests.cs
```

<a id="indicators_formulas_ohlcv_spread_volume_evidence"></a>

### VSA two-pattern evidence

```yaml
id: indicators_formulas_ohlcv_spread_volume_evidence
kind: formula
scope: SpreadVolumeEvidence
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/SpreadVolumeEvidenceMath.cs, symbol: SpreadVolumeEvidenceMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreSpreadVolumeEvidenceParameter.cs, adjustable: false}
  flag_owner: indicators_formulas_ohlcv_spread_volume
  inputs: [Direction]
  outputs:
    Direction: SignalFlag
    SpreadRatio: Ratio
    VolumeRatio: Ratio
    CloseLocation: Ratio
  main_alias: Direction
  conditions:
    - Invoke the registered default Both SpreadVolume source on canonical daily full history before slicing; emit all four outputs as null whenever SpreadVolume Direction is unavailable.
    - Otherwise compute SpreadRatio as current high-low spread divided by the chronological checked sum of the preceding 20 widths divided by 20, VolumeRatio as current volume divided by PatternMath.TryAverageVolume over the preceding 20 bars, and CloseLocation as the unclipped close-minus-low fraction of the current spread.
    - Stage all four values atomically; on a companion-only OverflowException, discard all four fields including Direction for that bar only without altering parent readiness or resetting subsequent bars.
  history: {published_history_request_bars: 0, api_contract: api_specification_canonical_daily_indicator_input}
  display: Direction as a split 2-color sub-chart histogram on a fixed [-1.2, +1.2] Y-axis with zero baseline; SpreadRatio, VolumeRatio and CloseLocation in the Data Window and analytical consumers only, without a duplicate Main.
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreSpreadVolumeEvidenceIndicator.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/PatternMath.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/SpreadVolumeEvidenceTests.cs
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/SpreadVolumeTests.cs
- Tests/McpServer/CalculateIndicatorsToolTests.cs
```

<a id="indicators_formulas_ohlcv_triple_reversal"></a>

### Triple Reversal

```yaml
id: indicators_formulas_ohlcv_triple_reversal
kind: formula
scope: TripleReversal
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/TripleReversalMath.cs, symbol: TripleReversalMath.State.Step}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreTripleReversalParameter.cs}
  formation_bars: Each side independently requires last pivot source index minus first pivot source index plus one to reach MinTripleTopFormationBars or MinTripleBottomFormationBars (integers 5..119, default 5). Confirmation and breakout waiting bars do not increase the span. A ready but short tuple emits zero without being consumed.
  outputs: {Main: BooleanFlag, Direction: SignalFlag, BullishTripleReversal: SignalFlag, BearishTripleReversal: SignalFlag}
  readiness: Require at least seven valid bars and five alternating previously confirmed CausalZigZag pivots. A pivot confirmed now can first participate on the next bar. Until ready all four outputs are null.
  conditions:
    - For a top, the three peaks must lie within 2% of the lowest peak, and both intervening troughs must be at or below 95% of that peak. The bearish event is a close crossing strictly below the lower trough from at or above it.
    - For a bottom, the three troughs must lie within 2% of the lowest trough, and both intervening peaks must be at or above 105% of the highest trough. The bullish event is a close crossing strictly above the higher peak from at or below it.
    - Only the first qualifying cross per tuple may fire. Age is measured from the first pivot's source bar; 120 bars is eligible, 121 is expired. Valid non-matches, consumed tuples and expired tuples emit zero. This is not TripleTopBreakout.
  reset: Invalid OHLCV or arithmetic overflow leaves all four outputs null and restarts pivot and event state on the next valid bar.
  display: Only the two named side flags (+1 bullish, -1 bearish) appear on the sub-chart and in the Data Window. Main records presence and Direction is signed after direction filtering (default Both).
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/PatternFlags/Formations/CoreTripleReversalIndicator.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/TripleReversalTests.cs
```

<a id="indicators_formulas_ohlcv_boundary_breakout"></a>

### Boundary Breakout

```yaml
id: indicators_formulas_ohlcv_boundary_breakout
kind: formula
scope: BoundaryBreakout
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs, symbol: BoundaryBreakoutMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreBoundaryBreakoutParameter.cs}
  outputs: {Shape: Dimensionless, Break: SignalFlag, Rectangle: BooleanFlag, RisingWedge: BooleanFlag, FallingWedge: BooleanFlag, AscendingTriangle: BooleanFlag, DescendingTriangle: BooleanFlag, SymmetricTriangle: BooleanFlag, Pennant: BooleanFlag}
  main_alias: Shape
  readiness: Use the last four alternating CausalZigZag pivots confirmed before the evaluated bar. Before four pivots, Shape, Break and all seven flags are null.
  conditions:
    - Join the two pivot highs and two pivot lows by bar index. Require a first-to-last span of 3 through 60 bars, first-pivot age at most 90 bars, and an upper rail strictly above the lower at the first pivot and current bar. Ineligible geometry or duration sets Shape, Break and all seven flags to zero.
    - Flatness uses the full first-to-last pivot change of each rail, not per-bar slope. An absolute change at or below 1% of the first pivot bar's close is flat. Two flat rails form a rectangle; the other shapes require narrowing width.
    - Upper/lower directions rising/rising denote rising wedge; falling/falling, falling wedge; flat/rising, ascending triangle; falling/flat, descending triangle; and falling/rising, symmetric triangle. Only a symmetric triangle becomes a pennant when the span is at most 15 bars and the absolute ten-bar close return ending at the first pivot is at least 10% within the same valid segment.
  minimum_formation_bars: Set Min{ShapeName}FormationBars separately for each final shape. Count last minus first source-pivot index plus one; default 4, range 4..61 (Pennant 4..16). Reject a short final shape without consuming the cross or falling back to another shape.
  shape_codes: {none: 0, rectangle: 1, rising_wedge: 2, falling_wedge: 3, ascending_triangle: 4, descending_triangle: 5, symmetric_triangle: 6, pennant: 7}
  breakout: Only the first strict close cross of a nonzero shape per tuple fires (+1 above upper, -1 below lower). Compare the previous close with its own previous rail, allowing equality there. A valid shape without a new cross keeps its code with Break zero.
  reset: Invalid OHLCV or arithmetic overflow leaves Shape, Break and all seven flags null and resets pivot, tuple and prior-pole history without rewriting earlier results.
  display: Seven independent sub-chart histograms reflect the final shape (1 for that shape, 0 for the others; all null when Shape is null). Hidden from the add-new UI catalog via DefaultCoreIndicatorSettings.HiddenLegacyIndicatorTypes in favor of the seven individual split indicators (existing workspaces, Core, Screener, Backtest and MCP compatibility maintained). The Data Window and all-series requests retain Shape and Break and add the seven flags. Main remains an alias of Shape. Existing explicit styles are respected.
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreBoundaryBreakoutIndicator.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/BoundaryBreakoutTests.cs
```

<a id="indicators_formulas_ohlcv_rectangle"></a>

### Rectangle

```yaml
id: indicators_formulas_ohlcv_rectangle
kind: formula
scope: Rectangle
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs, symbol: BoundaryBreakoutMath.FillSingleShape}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreBoundaryPatternParameterBase.cs, symbol: CoreRectangleParameter}
  outputs: {Breakout: SignalFlag, Formation: BooleanFlag}
  main_alias: Breakout
  shape_rule: "ShapeCode.Rectangle (1): both upper and lower rails flat within 1% of Close[first] across [first, last], span 3..60, age <= 90, u0 > d0 and u_t > d_t."
  minimum_formation_bars: {name: MinFormationBars, type: int, default: 4, range: "[4, 61]", rule: "last - first + 1 >= MinFormationBars; rejecting a short formation yields (0m, 0m) without consuming the first cross."}
  breakout: "First strict close cross per tuple while Formation == 1 (+1 above upper, -1 below lower, 0 otherwise; null when < 4 confirmed pivots or invalid segment)."
  display: "PatternRecognition sub-chart: 2-color Histogram of Breakout on [-1.2, 1.2] with zero baseline (UpColor for +1, DownColor for -1). Formation is chart-suppressed and visible in Data Window, Screener, Backtest and MCP; Main is Data-Window-suppressed."
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreBoundaryPatternIndicatorBase.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/BoundaryBreakoutSplitTests.cs
```

<a id="indicators_formulas_ohlcv_rising_wedge"></a>

### Rising Wedge

```yaml
id: indicators_formulas_ohlcv_rising_wedge
kind: formula
scope: RisingWedge
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs, symbol: BoundaryBreakoutMath.FillSingleShape}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreBoundaryPatternParameterBase.cs, symbol: CoreRisingWedgeParameter}
  outputs: {Breakout: SignalFlag, Formation: BooleanFlag}
  main_alias: Breakout
  shape_rule: "ShapeCode.RisingWedge (2): narrowing rails (upper slope < lower slope) with upperSign = +1 and lowerSign = +1, span 3..60, age <= 90."
  minimum_formation_bars: {name: MinFormationBars, type: int, default: 4, range: "[4, 61]", rule: "last - first + 1 >= MinFormationBars without consuming the first cross."}
  breakout: "First strict close cross per tuple while Formation == 1 (+1 above upper, -1 below lower, 0 otherwise; null before 4 pivots or on invalid segment)."
  display: "PatternRecognition sub-chart: 2-color Histogram of Breakout on [-1.2, 1.2] with zero baseline; Formation is chart-suppressed and visible in Data Window, Screener, Backtest and MCP."
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreBoundaryPatternIndicatorBase.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/BoundaryBreakoutSplitTests.cs
```

<a id="indicators_formulas_ohlcv_falling_wedge"></a>

### Falling Wedge

```yaml
id: indicators_formulas_ohlcv_falling_wedge
kind: formula
scope: FallingWedge
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs, symbol: BoundaryBreakoutMath.FillSingleShape}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreBoundaryPatternParameterBase.cs, symbol: CoreFallingWedgeParameter}
  outputs: {Breakout: SignalFlag, Formation: BooleanFlag}
  main_alias: Breakout
  shape_rule: "ShapeCode.FallingWedge (3): narrowing rails (upper slope < lower slope) with upperSign = -1 and lowerSign = -1, span 3..60, age <= 90."
  minimum_formation_bars: {name: MinFormationBars, type: int, default: 4, range: "[4, 61]", rule: "last - first + 1 >= MinFormationBars without consuming the first cross."}
  breakout: "First strict close cross per tuple while Formation == 1 (+1 above upper, -1 below lower, 0 otherwise; null before 4 pivots or on invalid segment)."
  display: "PatternRecognition sub-chart: 2-color Histogram of Breakout on [-1.2, 1.2] with zero baseline; Formation is chart-suppressed and visible in Data Window, Screener, Backtest and MCP."
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreBoundaryPatternIndicatorBase.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/BoundaryBreakoutSplitTests.cs
```

<a id="indicators_formulas_ohlcv_ascending_triangle"></a>

### Ascending Triangle

```yaml
id: indicators_formulas_ohlcv_ascending_triangle
kind: formula
scope: AscendingTriangle
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs, symbol: BoundaryBreakoutMath.FillSingleShape}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreBoundaryPatternParameterBase.cs, symbol: CoreAscendingTriangleParameter}
  outputs: {Breakout: SignalFlag, Formation: BooleanFlag}
  main_alias: Breakout
  shape_rule: "ShapeCode.AscendingTriangle (4): narrowing rails (upper slope < lower slope) with upperSign = 0 (flat within 1%) and lowerSign = +1, span 3..60, age <= 90."
  minimum_formation_bars: {name: MinFormationBars, type: int, default: 4, range: "[4, 61]", rule: "last - first + 1 >= MinFormationBars without consuming the first cross."}
  breakout: "First strict close cross per tuple while Formation == 1 (+1 above upper, -1 below lower, 0 otherwise; null before 4 pivots or on invalid segment)."
  display: "PatternRecognition sub-chart: 2-color Histogram of Breakout on [-1.2, 1.2] with zero baseline; Formation is chart-suppressed and visible in Data Window, Screener, Backtest and MCP."
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreBoundaryPatternIndicatorBase.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/BoundaryBreakoutSplitTests.cs
```

<a id="indicators_formulas_ohlcv_descending_triangle"></a>

### Descending Triangle

```yaml
id: indicators_formulas_ohlcv_descending_triangle
kind: formula
scope: DescendingTriangle
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs, symbol: BoundaryBreakoutMath.FillSingleShape}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreBoundaryPatternParameterBase.cs, symbol: CoreDescendingTriangleParameter}
  outputs: {Breakout: SignalFlag, Formation: BooleanFlag}
  main_alias: Breakout
  shape_rule: "ShapeCode.DescendingTriangle (5): narrowing rails (upper slope < lower slope) with upperSign = -1 and lowerSign = 0 (flat within 1%), span 3..60, age <= 90."
  minimum_formation_bars: {name: MinFormationBars, type: int, default: 4, range: "[4, 61]", rule: "last - first + 1 >= MinFormationBars without consuming the first cross."}
  breakout: "First strict close cross per tuple while Formation == 1 (+1 above upper, -1 below lower, 0 otherwise; null before 4 pivots or on invalid segment)."
  display: "PatternRecognition sub-chart: 2-color Histogram of Breakout on [-1.2, 1.2] with zero baseline; Formation is chart-suppressed and visible in Data Window, Screener, Backtest and MCP."
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreBoundaryPatternIndicatorBase.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/BoundaryBreakoutSplitTests.cs
```

<a id="indicators_formulas_ohlcv_symmetric_triangle"></a>

### Symmetric Triangle

```yaml
id: indicators_formulas_ohlcv_symmetric_triangle
kind: formula
scope: SymmetricTriangle
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs, symbol: BoundaryBreakoutMath.FillSingleShape}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreBoundaryPatternParameterBase.cs, symbol: CoreSymmetricTriangleParameter}
  outputs: {Breakout: SignalFlag, Formation: BooleanFlag}
  main_alias: Breakout
  shape_rule: "ShapeCode.SymmetricTriangle (6): narrowing rails (upper slope < lower slope) with upperSign = -1 and lowerSign = +1, span 3..60, age <= 90, excluding tuples promoted to Pennant (mutually exclusive with Pennant)."
  minimum_formation_bars: {name: MinFormationBars, type: int, default: 4, range: "[4, 61]", rule: "last - first + 1 >= MinFormationBars without consuming the first cross."}
  breakout: "First strict close cross per tuple while Formation == 1 (+1 above upper, -1 below lower, 0 otherwise; null before 4 pivots or on invalid segment)."
  display: "PatternRecognition sub-chart: 2-color Histogram of Breakout on [-1.2, 1.2] with zero baseline; Formation is chart-suppressed and visible in Data Window, Screener, Backtest and MCP."
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreBoundaryPatternIndicatorBase.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/BoundaryBreakoutSplitTests.cs
```

<a id="indicators_formulas_ohlcv_pennant"></a>

### Pennant

```yaml
id: indicators_formulas_ohlcv_pennant
kind: formula
scope: Pennant
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/BoundaryBreakoutMath.cs, symbol: BoundaryBreakoutMath.FillSingleShape}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreBoundaryPatternParameterBase.cs, symbol: CorePennantParameter}
  outputs: {Breakout: SignalFlag, Formation: BooleanFlag}
  main_alias: Breakout
  shape_rule: "ShapeCode.Pennant (7): SymmetricTriangle geometry with span <= 15, first - segmentStart >= 10, and |Close[first] / Close[first - 10] - 1| >= 0.10."
  minimum_formation_bars: {name: MinFormationBars, type: int, default: 4, range: "[4, 16]", rule: "last - first + 1 >= MinFormationBars without consuming the first cross."}
  breakout: "First strict close cross per tuple while Formation == 1 (+1 above upper, -1 below lower, 0 otherwise; null before 4 pivots or on invalid segment)."
  display: "PatternRecognition sub-chart: 2-color Histogram of Breakout on [-1.2, 1.2] with zero baseline; Formation is chart-suppressed and visible in Data Window, Screener, Backtest and MCP."
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreBoundaryPatternIndicatorBase.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/BoundaryBreakoutSplitTests.cs
```

<a id="indicators_formulas_ohlcv_cup_handle"></a>

### Cup With Handle

```yaml
id: indicators_formulas_ohlcv_cup_handle
kind: formula
scope: CupHandle (Archived / De-registered)
definition:
  status: Obsolete and de-registered from IndicatorFactory, PatternFlagIndicatorCatalog, UI, Screener, and MCP discovery; ordinal 329 retained for AutoHeal.
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/CupHandleMath.cs, symbol: CupHandleMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreCupHandleParameter.cs}
  parameter_defaults: {MinCupBars: 15 (range 10..325), MinHandleBars: 5 (range 2..25), RequireVolumeConfirmation: true, MaxHandleVolumePercent: 100 (range 10..200)}
  outputs: {Main: BooleanFlag}
  readiness: At least EffectiveMinCup + MinHandleBars + 1 consecutive valid trading bars (EffectiveMinCup = max(MinCupBars, MinHandleBars + 1)); 21 with defaults (15, 5), 351 covers the maximum span (325 + 25). Cup spans MinCupBars through 325 bars inclusive of its rims with Cup > Handle enforced; handle spans MinHandleBars through 25 bars excluding the breakout bar.
  conditions:
    - The left rim is a highest high in the cup and the right rim high is at least 95% of the left rim high (no prior +20% trend prerequisite). Measure depth from the left rim high to the earliest lowest low.
    - The bottom is in the middle 25% through 75% of the cup index span. Depth is 12% through 33% of the left rim high. At least one fifth of cup lows, rounded up, lie no more than 20% of cup depth above the bottom.
    - The handle does not exceed the right rim high or fall below the left rim high minus half the cup depth, and the last handle close is strictly below the right rim close.
    - Require a breakout close strictly above the right rim high (no 50-bar breakout volume surge requirement). When RequireVolumeConfirmation is true, zero-volume index series (cup volume == 0 and handle volume == 0) bypass volume filtering, one-sided zero volume fails, and non-zero series require mean handle volume strictly below (MaxHandleVolumePercent / 100) * mean cup volume.
  result: The first eligible match emits 1. Emit 0 only when at least one length-eligible (and volume-eligible when RequireVolumeConfirmation is true) candidate can be evaluated but none matches. Before readiness or with no eligible candidate emit null. No bearish counterpart or Direction series.
  reset: Invalid OHLCV or overflow at an evaluated bar leaves Main null and starts a new segment at the next bar.
  display: Archived PatternRecognition histogram and single Main value when constructed directly via CoreCupHandleIndicator; absent from IndicatorFactory, Screener, UI, and MCP catalogs.
  history: {published_history_request_bars: 0, note: 'Direct CoreCupHandleIndicator construction calculates on the supplied OHLCV candles without a completeness guarantee. With FullHistoryIndicatorInput, the window must be an exact suffix of History; calculation uses History and returns only the window slice. De-registered from IndicatorFactory, IndicatorTimeframePolicy, and ScreenerHistoryRequirements.'}
source:
- StockAnalyzer.Core/Models/Indicators/PatternFlags/Formations/CoreCupHandleIndicator.cs
- StockAnalyzer.Core/Models/Indicators/PatternFlags/Formations/FormationPatternFlagSpecs.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/CupHandleTests.cs
```

<a id="indicators_formulas_ohlcv_failed_swing_zone"></a>

### Failed Swing Zone

```yaml
id: indicators_formulas_ohlcv_failed_swing_zone
kind: formula
scope: FailedSwingZone
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/FailedSwingZoneMath.cs, symbol: FailedSwingZoneMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreFailedSwingZoneParameter.cs}
  outputs: {Top: PriceNative, Bottom: PriceNative, Retest: SignalFlag}
  main_alias: Top
  conditions:
    - Use the latest alternating CausalZigZag triple confirmed strictly before the evaluated bar. High, low, lower high with the first strict close cross below the middle pivot creates a bearish zone. Low, high, higher low with the first strict close cross above the middle pivot creates a bullish zone. Equality on the previous close is allowed.
    - Use the complete high-to-low range of the third pivot's source candle. There is one active zone and one creation per tuple. A new zone replaces the prior one.
    - For an existing zone, first expire age greater than 50 bars or cancel a bearish close above Top or a bullish close below Bottom. Otherwise the first inclusive wick overlap emits Retest equal to the zone side and removes that zone. Evaluate this before installing a new zone; a new zone cannot be retested on its creation bar.
  result: Top and Bottom are null without an active zone. Retest is null until a previously confirmed triple is available, then 0 for no retest or +1 bullish / -1 bearish for a retest.
  reset: Invalid OHLCV or overflow clears all outputs for the bar and resets pivot, zone and consumption state.
  display: Top and Bottom price overlays; all three named values in the Data Window, without the Main alias.
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreFailedSwingZoneIndicator.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/FailedSwingZoneTests.cs
```

<a id="indicators_formulas_ohlcv_swing_retest_levels"></a>

### Retested mitigation zone

```yaml
id: indicators_formulas_ohlcv_swing_retest_levels
kind: formula
scope: SwingRetestLevels
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/SwingRetestLevelsMath.cs, symbol: SwingRetestLevelsMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreSwingRetestLevelsParameter.cs, adjustable: false}
  zone_owner: indicators_formulas_ohlcv_failed_swing_zone
  inputs: [Top, Bottom, Retest]
  outputs: {Retest: SignalFlag, TestedTop: PriceNative, TestedBottom: PriceNative}
  main_alias: TestedTop
  conditions:
    - Run FailedSwingZone on full history before visible slicing and project Retest, TestedTop and TestedBottom chronologically.
    - When Retest is +1 or -1 at absolute bar t, require t > 0 and both predecessor zone edges Top[t - 1] and Bottom[t - 1]; copy those exact preceding bounds into TestedTop[t] and TestedBottom[t] even when a replacement zone starts at bar t.
    - When Retest is 0 or null, preserve the original Retest value and leave both TestedTop and TestedBottom null.
    - Any signed hit at absolute index 0 or missing either predecessor edge violates the source invariant and fails the whole result without partial series.
  display: TestedTop and TestedBottom as discrete price dots without connecting segments; Retest, TestedTop and TestedBottom in the Data Window, without the Main alias.
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreSwingRetestLevelsIndicator.cs
- StockAnalyzer.Core/Models/Rendering/SeriesRenderStyleCatalog.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/SwingRetestLevelsTests.cs
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/FailedSwingZoneTests.cs
- Tests/McpServer/CalculateIndicatorsToolTests.cs
```

<a id="indicators_formulas_ohlcv_daily_amd"></a>

### AMD D1_BAR_APPROX

```yaml
id: indicators_formulas_ohlcv_daily_amd
kind: formula
scope: DailyAmd
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/DailyAmdMath.cs, symbol: DailyAmdMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreDailyAmdParameter.cs}
  outputs: {Phase: Dimensionless, Side: Dimensionless}
  main_alias: Phase
  phase_codes: {idle: 0, accumulation: 1, manipulation: 2, distribution: 3}
  readiness: Both outputs are null until 10 consecutive valid bars.
  transitions:
    - Idle freezes the range of the last 10 bars including the current bar and enters accumulation when the positive width is at most 5% of the range low.
    - In accumulation or manipulation, age greater than 10 bars since phase entry or a strict breach of both edges resets to idle before any other test.
    - In accumulation, a single strict breach that closes inside the frozen range including its edges enters manipulation. Side is +1 for the lower breach or -1 for the upper breach. A breach that closes outside resets to idle.
    - In manipulation, a close strictly beyond the opposite edge enters distribution. Any other strict edge breach resets to idle. Distribution lasts one bar. No same-bar rearm; Side is zero outside phases 2 and 3.
  reset: Invalid OHLCV leaves both outputs null and restarts the 10-bar requirement. This daily proxy does not infer intraday order.
  display: Phase and Side on the Trend sub-chart and in the Data Window; no duplicate Main.
  history: {published_history_request_bars: 0, api_contract: api_specification_canonical_daily_indicator_input}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreDailyAmdIndicator.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/DailyAmdTests.cs
```

<a id="indicators_formulas_ohlcv_daily_amd_range"></a>

### AMD frozen range (daily proxy, no sessions)

```yaml
id: indicators_formulas_ohlcv_daily_amd_range
kind: formula
scope: DailyAmdRange
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/DailyAmdRangeMath.cs, symbol: DailyAmdRangeMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreDailyAmdRangeParameter.cs, adjustable: false}
  phase_owner: indicators_formulas_ohlcv_daily_amd
  inputs: [Phase]
  outputs: {RangeHigh: PriceNative, RangeLow: PriceNative, PhaseAge: PeriodCount}
  main_alias: RangeHigh
  conditions:
    - Run DailyAmdMath.Fill once over full uncut canonical daily history before visible slicing, and validate every chronological transition against the P28 phase graph.
    - On entry to Phase 1 (from start/null or Phase 0), freeze the highest high and lowest low of the 10 bars ending at bar t and set PhaseAge to 1.
    - Hold the frozen RangeHigh and RangeLow through Phases 1, 2 and 3. Set PhaseAge to 1 on phase changes (1 to 2, 2 to 3) and increment by 1 while staying in the same active phase.
    - Phase 0 or null (pre-readiness or invalid OHLCV) clears RangeHigh, RangeLow and PhaseAge to null. Unexpected numeric transitions, unknown codes, premature active rows, missing anchors or unexpected nulls on ready valid bars fail the calculation.
  reset: Invalid OHLCV clears all outputs for the bar, clears frozen state and restarts the 10-bar readiness counter. Daily bar approximation only; no session or intraday sequence is inferred.
  display: RangeHigh and RangeLow as price overlay lines; RangeHigh, RangeLow and PhaseAge in the Data Window, without the Main alias.
  history: {published_history_request_bars: 0, api_contract: api_specification_canonical_daily_indicator_input}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreDailyAmdRangeIndicator.cs
- StockAnalyzer.Core/MathUtils/OhlcvExpansion/DailyAmdMath.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/DailyAmdRangeTests.cs
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/DailyAmdTests.cs
- Tests/McpServer/CalculateIndicatorsToolTests.cs
```

<a id="indicators_formulas_ohlcv_nominal_cycles"></a>

### Nominal Cycles (daily proxy)

```yaml
id: indicators_formulas_ohlcv_nominal_cycles
kind: formula
scope: NominalCycles
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/NominalCyclesMath.cs, symbol: NominalCyclesMath.Evaluate}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreNominalCyclesParameter.cs}
  outputs: {ObservedPeriod: PeriodCount, Phase: Ratio, FLD: PriceNative, VtlLow: PriceNative, VtlHigh: PriceNative, Signal: SignalFlag, Target: PriceNative}
  main_alias: ObservedPeriod
  period_selection:
    - CyclePeriod defaults to Auto; fixed periods are 5, 10, 20, 40 and 80 trading bars. Use the last two lows and highs of each kind confirmed strictly before the evaluated bar, with both source indices inside the preceding 512 bars of the valid segment.
    - A pair is accepted within one fifth of the nominal period, inclusive. For Auto, the low gaps 4–6, 8–12, 16–24, 32–48 and 64–96 select the corresponding period. Any other low gap or no low pair leaves all seven outputs null. In fixed mode, FLD can exist without pivots once lagged input is available.
  conditions:
    - ObservedPeriod is the accepted low gap; Phase is the elapsed fraction of its repeating cycle since the last low, in [0, 1). FLD uses the high-low midpoint of the bar lagged by the integer half of the selected period.
    - VtlLow and VtlHigh independently join their accepted same-kind pivots. Signal is -1 for a strict close cross down through a rising low line, +1 for a strict close cross up through a falling high line, 0 for neither or both, and null if neither line is available.
    - With the corresponding accepted pivot, a strict FLD cross emits a price target by reflecting the last low or high about current FLD. Evaluate both cross endpoints with the current selected period. Non-events leave Target null.
  reset: Invalid OHLCV or overflow clears all outputs for the bar and resets the pivot and cycle state from the next bar.
  display: Three price lines (FLD, VtlLow, VtlHigh) and an event-only Target Dot, not a connected line. All seven named series are in the Data Window; no duplicate Main.
  history: {published_history_request_bars: 0, api_contract: api_specification_canonical_daily_indicator_input}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreNominalCyclesIndicator.cs
- StockAnalyzer.Core/Models/Rendering/SeriesRenderStyleCatalog.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/NominalCyclesTests.cs
```

<a id="indicators_formulas_ohlcv_ichimoku_projections"></a>

### Ichimoku Projections

```yaml
id: indicators_formulas_ohlcv_ichimoku_projections
kind: formula
scope: IchimokuProjections
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/IchimokuProjectionsMath.cs, symbol: IchimokuProjectionsMath.Fill}
  projection_reference: {path: StockAnalyzer.Core/Drawing/Values/TargetPriceProjectionValues.cs, symbol: TargetPriceProjectionValues.Targets}
  time_count_reference: {path: StockAnalyzer.Core/Drawing/Values/IchimokuTimeNumbers.cs, symbol: IchimokuTimeNumbers.BasicNumbers}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreIchimokuProjectionsParameter.cs}
  outputs: {Wave: Dimensionless, NTarget: PriceNative, VTarget: PriceNative, ETarget: PriceNative, NTTarget: PriceNative, TimeHit: BooleanFlag}
  main_alias: Wave
  conditions:
    - On confirmation of the latest alternating CausalZigZag A, B, C triple, require the C price strictly between A and B. Wave is the direction of A to B. Hold the targets until the next confirmed triple; an ineligible replacement clears them.
    - Use the shared drawing owner's decimal evaluation order, including its parenthesized differences, unchanged. Use only V, N, E and NT from the drawing calculation; no percent target.
    - TimeHit is 1 at inclusive trading-bar counts 9, 17 and 26 from the C source bar while that triple is active; it is 0 on other active bars and null without an active triple. No earlier bar is rewritten when C is confirmed.
  reset: Invalid OHLCV or overflow clears the six named outputs and Main on that bar and resets the anchors. The original Ichimoku indicator's five lines and offsets are separate and unchanged.
  display: Only NTarget, VTarget, ETarget and NTTarget are price lines; the Data Window has all six named series and no duplicate Main.
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreIchimokuProjectionsIndicator.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/IchimokuProjectionsTests.cs
```

<a id="indicators_formulas_ohlcv_structure_confluence"></a>

### Structure Confluence

```yaml
id: indicators_formulas_ohlcv_structure_confluence
kind: formula
scope: StructureConfluence
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/StructureConfluenceMath.cs, symbol: StructureConfluenceMath.Combine}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreStructureConfluenceParameter.cs}
  outputs: {Structure: SignalFlag, Liquidity: SignalFlag, Imbalance: SignalFlag, Agreement: SignalFlag}
  main_alias: Structure
  conditions:
    - Use the existing engines' current-bar default directions. Structure is the sign of the sum of BOS and CHoCH. Liquidity is the liquidity-sweep direction. Imbalance is the sign of the sum of FVG and order-block directions.
    - Agreement returns the common direction if all three groups agree, otherwise 0. A missing contributor makes its group and Agreement null, without forcing unrelated available groups to null. There is no lagged or ordered combination in this indicator.
  reset: An invalid bar or arithmetic overflow makes all four series and Main null on that bar, preserves preceding rows and resets participating state from the next bar. Legacy owner outputs remain separate.
  display: Four independent MarketStructure histograms in the same fixed [-1, +1] panel; all four named values in the Data Window, with Main hidden from both.
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreStructureConfluenceIndicator.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/StructureShiftEngine.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/Smc/SmcAnalysisEngine.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/StructureConfluenceTests.cs
```

<a id="indicators_formulas_ohlcv_ordered_structure_evidence"></a>

### Ordered SMC evidence

```yaml
id: indicators_formulas_ohlcv_ordered_structure_evidence
kind: formula
scope: OrderedStructureEvidence
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/OrderedStructureEvidenceMath.cs, symbol: OrderedStructureEvidenceMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreOrderedStructureEvidenceParameter.cs, adjustable: false, max_age_bars: 10}
  flag_owner: indicators_formulas_ohlcv_structure_confluence
  inputs: [Structure, Liquidity, Imbalance]
  outputs:
    Event: SignalFlag
    Stage: Dimensionless
  main_alias: Event
  conditions:
    - Run StructureConfluenceMath.Fill on full history before slicing so Structure, Liquidity and Imbalance match the five owner engines. If any of Liquidity, Structure or Imbalance is null or not in {-1, 0, +1} on bar t, emit Event = null and Stage = null and reset companion state to Idle (overrides coincident sweep).
    - If active setup (Stage != Idle) has elapsed bars t - SweepIndex > 10, reset companion state to Idle before applying bar t transitions.
    - Nonzero Liquidity (L != 0) restarts setup into Swept (Stage = 1) with Direction = L, SweepIndex = t and Event = 0 without same-bar Shift or Imbalance progression.
    - In active setup with L == 0, an opposite Structure shift (S == -Direction) resets to Idle (0, 0). From Swept (Stage = 1), S == Direction advances to Shifted (Stage = 2, Event = 0). From Shifted (Stage = 2), opposite Imbalance (I == -Direction) resets to Idle (0, 0), whereas I == Direction emits Event = Direction and resets to Idle (Stage = 0).
  reset: Invalid bar, arithmetic overflow, or missing/unknown group clears (Event, Stage) to (null, null) and resets companion state to Idle.
  display: Event as a split 2-color MarketStructure histogram on a fixed [-1.2, +1.2] Y-axis with zero baseline; Event and Stage in the Data Window without a duplicate Main.
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreOrderedStructureEvidenceIndicator.cs
- StockAnalyzer.Core/MathUtils/OhlcvExpansion/StructureConfluenceMath.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/OrderedStructureEvidenceTests.cs
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/StructureConfluenceTests.cs
- Tests/McpServer/CalculateIndicatorsToolTests.cs
```

<a id="indicators_formulas_ohlcv_reversal_evidence"></a>

### Reversal Evidence

```yaml
id: indicators_formulas_ohlcv_reversal_evidence
kind: formula
scope: ReversalEvidence
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/ReversalEvidenceMath.cs, symbol: ReversalEvidenceMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreReversalEvidenceParameter.cs}
  outputs: {LowerWick: Ratio, UpperWick: Ratio, Body: Ratio, Reversal: SignalFlag}
  main_alias: LowerWick
  conditions:
    - Divide each wick length and the signed close-minus-open body by the positive high-low range. Wicks are in [0, 1]; Body is in [-1, 1]. With zero range, the three ratios are null independently of Reversal.
    - Reversal requires 20 prior consecutive valid bars and positive current volume and prior mean volume. Require the previous bar's volume at least twice that mean.
    - After three strictly bearish bars, a previous close at or below 90% of the prior-window close mean and a bullish current close strictly above the prior high give +1. After three strictly bullish bars, a previous close at or above 110% of that mean and a bearish current close strictly below the prior low give -1. Valid non-matches are 0; unavailable volume or history makes Reversal null.
  reset: Invalid OHLCV or overflow clears all outputs on the affected bar and resets the segment.
  display: Three ratio lines in the fixed [-1, +1] Oscillator sub-chart. All four named series are in the Data Window; Reversal is not drawn and Main is hidden from both.
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreReversalEvidenceIndicator.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/PatternMath.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/ReversalEvidenceTests.cs
```

<a id="indicators_formulas_ohlcv_reversal_context"></a>

### Contrarian setup before confirmation

```yaml
id: indicators_formulas_ohlcv_reversal_context
kind: formula
scope: ReversalContext
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/ReversalContextMath.cs, symbol: ReversalContextMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreReversalContextParameter.cs, adjustable: false}
  flag_owner: indicators_formulas_ohlcv_reversal_evidence
  inputs: [Reversal]
  outputs:
    Setup: SignalFlag
    Reversal: SignalFlag
  main_alias: Setup
  conditions:
    - Run ReversalEvidenceMath.Fill on full history before slicing and preserve its segment boundaries, current-bar validity and positive current-volume mask. Whenever Reversal is null, emit both Setup and Reversal as null.
    - Evaluate prior-bar volume (>= 2 * PatternMath.TryAverageVolume over t - 20 .. t - 1) and strict 3-bar body run (all red Close < Open or all green Close > Open over t - 3 .. t - 1) before computing the checked close sum over t - 20 .. t - 1. If either prerequisite fails, emit Setup = 0 with the available Reversal.
    - When both prerequisites pass, compute chronological checked close mean m over t - 20 .. t - 1 and emit Setup = +1 for three red bars with prev.Close <= 0.9m, -1 for three green bars with prev.Close >= 1.1m, or 0 otherwise. No current close breakout is required for Setup; nonzero Reversal always implies same-sign Setup.
    - Under Alternative A, a companion-only OverflowException discards both Setup and Reversal (null, null) on bar t only without modifying parent readiness or retaining child state.
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
  display: Setup as a split 2-color Oscillator histogram on a fixed [-1.2, +1.2] Y-axis with zero baseline; Setup and Reversal in the Data Window without a duplicate Main.
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreReversalContextIndicator.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/PatternMath.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/ReversalContextTests.cs
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/ReversalEvidenceTests.cs
- Tests/McpServer/CalculateIndicatorsToolTests.cs
```

<a id="indicators_formulas_ohlcv_market_phases"></a>

### Market Phases

```yaml
id: indicators_formulas_ohlcv_market_phases
kind: formula
scope: MarketPhases
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/MarketPhasesMath.cs, symbol: MarketPhasesMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreMarketPhasesParameter.cs}
  outputs: {Phase: Dimensionless, BarsInState: PeriodCount}
  main_alias: Phase
  phase_codes: {unknown: 0, accumulation: 1, markup: 2, distribution: 3, markdown: 4}
  conditions:
    - Use the high and low of the preceding 20 consecutive valid bars, excluding the current bar. Both outputs are null before readiness. A strict close above or below that range sets markup or markdown, respectively.
    - Without a strict break, a range width at most 5% of its low converts markup to distribution or markdown to accumulation. Otherwise keep the state. A flat start remains unknown.
    - BarsInState begins at 1 on the first ready bar and each transition, then increments on every consecutive bar remaining in that state.
  reset: Invalid OHLCV leaves both outputs null and restores the initial unknown state and warmup.
  display: Only Phase in the fixed [0, 4] Trend sub-chart; Phase and BarsInState in the Data Window without Main.
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreMarketPhasesIndicator.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/MarketPhasesTests.cs
```

<a id="indicators_formulas_ohlcv_market_phase_transitions"></a>

### Market phase changes

```yaml
id: indicators_formulas_ohlcv_market_phase_transitions
kind: formula
scope: MarketPhaseTransitions
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/MarketPhaseTransitionsMath.cs, symbol: MarketPhaseTransitionsMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreMarketPhaseTransitionsParameter.cs, adjustable: false}
  phase_owner: indicators_formulas_ohlcv_market_phases
  inputs: [Phase, BarsInState]
  outputs: {Changed: BooleanFlag, FromPhase: Dimensionless, ToPhase: Dimensionless, PriorBars: PeriodCount}
  main_alias: Changed
  adjacency: "Consecutive calculation bars before display slicing. Unknown is a valid phase. A missing phase breaks adjacency."
  conditions:
    missing_predecessor_or_current: "All four outputs null."
    equal_phases: "Changed is zero. All event details are null."
    distinct_phases: "Changed is one. FromPhase and ToPhase identify the previous and current codes. PriorBars is the previous row's completed BarsInState, including both endpoints."
  readiness: "First comparison on the 22nd consecutive valid bar, including after a reset."
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreMarketPhaseTransitionsIndicator.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/MarketPhaseTransitionsTests.cs
- Tests/McpServer/CalculateIndicatorsToolTests.cs
```

<a id="indicators_formulas_ohlcv_dow_confirmation"></a>

### Single-Symbol Dow Structure

```yaml
id: indicators_formulas_ohlcv_dow_confirmation
kind: formula
scope: DowConfirmation
definition:
  calculation_reference: {path: StockAnalyzer.Core/MathUtils/OhlcvExpansion/DowConfirmationMath.cs, symbol: DowConfirmationMath.Fill}
  parameters: {path: StockAnalyzer.Core/Models/Parameters/CoreDowConfirmationParameter.cs}
  outputs: {Trend: Dimensionless, VolumeConfirmed: BooleanFlag}
  main_alias: Trend
  conditions:
    - Use the last two highs and last two lows of the confirmed CausalZigZag stream from one symbol. Trend is +1 if both pairs rise strictly, -1 if both fall strictly, 0 otherwise, or null until both pairs exist.
    - VolumeConfirmed requires Trend, 20 preceding consecutive valid bars, and positive current volume and prior mean volume. It is 1 only when the close changed in the nonzero Trend direction and current volume is strictly greater than the prior mean. Equal volume or other valid non-matches give 0; unavailable inputs remain null.
  reset: Invalid OHLCV or overflow leaves both outputs null and restarts from the next bar.
  display: Only Trend in the fixed [-1, +1] Trend sub-chart; Trend and VolumeConfirmed in the Data Window without Main. No cross-symbol confirmation.
  history: {published_history_request_bars: 0, api_contract: api_specification_residual_channel_full_history}
source:
- StockAnalyzer.Core/Models/Indicators/Ohlcv/CoreDowConfirmationIndicator.cs
- StockAnalyzer.Core/Services/Analysis/PatternEngines/CausalZigZag.cs
verification:
- Tests/StockAnalyzer.Core.Tests/OhlcvExpansion/DowConfirmationTests.cs
```

```yaml
id: indicators_formulas_0499
kind: formula
scope: FDI (Fractal Dimension Index) / 📋 Parameters
definition:
  items:
  - value: '**END OF DOCUMENT**'
```

