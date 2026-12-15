# Pattern Screening Guide

This guide describes the automated pattern detection categories available in StockAnalyzer's **Screener** (`Tools > Screener`), how criteria are evaluated, and how candlestick, geometric, harmonic, Elliott Wave, and market-structure patterns are combined with indicators.

> [!NOTE]
> All pattern detection and screening outputs are provided strictly for informational, educational, and research purposes — not financial or investment advice.

---

## 1. Detection System Overview

StockAnalyzer evaluates chart patterns across four categories:

1. **Classical Candlestick Patterns (`CandlePatternType`, 50 non-`None` enum values)**
   - Rule-based single- and multi-candle shape detection using ATR-normalized relative body and wick comparisons.
2. **Market Structure (`MarketStructureCondition` / `MarketStructureDetector.DetectCausal`)**
   - Strictly causal Break of Structure (`BOS`) and Change of Character (`CHoCH`) tracking based on confirmed ZigZag pivots (`ConfirmedAtIndex > Index`) and close-price breaks.
3. **Geometric & Wave Patterns (`GeometricPatternCondition`, Harmonic, Elliott Wave)**
   - Deterministic structural rules using confirmed pivots, robust Theil-Sen regression with ATR-normalized floor (`CalculateRobustFit`), multi-scale extrema selection, and flag/pennant pole promotion (`PromoteWithPole`).
4. **DTW Template Matching (`DtwMath` / `PatternMatchCondition`)**
   - Core Dynamic Time Warping similarity scoring is available in the engine; the screener catalog primarily evaluates deterministic geometric and structural rules.

### Screener Criteria Evaluation Rules

- **Key resolution (`ResolveCriteriaName`)**: Resolves `OutputName` → `CustomDisplayName` → `DisplayName` so pattern evaluation matches the exact criteria key rather than free-text descriptions.
- **Default comparison (`> 0m`)**: When a pattern criterion is placed on the left side of a screener condition, the operator defaults to `>` (`GreaterThan`) with right-hand value `0m` (`1` = match, `0` = no match).
- **Inclusive catalog items**: Catalog entries for `Double Top / Bottom` and `Head and Shoulders` match either top or bottom variants (`Top || Bottom`).

---

## 2. Classical Candlestick Patterns

Selected representative patterns from `CandlePatternType` (50 non-`None` values; detection supports context separation `excludePatternBarsFromContext` and optional prior-trend filtering `requireTrendContext`):

### Bullish Reversal Signals

| Pattern (`CandlePatternType`) | Shape Summary | Typical Use |
|---|---|---|
| `BullishMarubozu` | Large bullish body with little or no wicks | Strong buying pressure; reversal signal near lows |
| `BullishUmbrella` | Small body with long lower wick, minimal upper wick | Hammer / dip-buying rejection near support |
| `BullishEngulfing` | Bullish body fully engulfs prior bearish body | Strong shift from selling to buying control |
| `BullishHarami` | Small bullish body contained inside prior large bearish body | Decelerating downside momentum |
| `PiercingLine` | Bearish bar followed by bullish bar closing above prior midpoint | Two-bar bottom reversal structure |
| `MorningStar` | Bearish bar → gapped small bar → strong bullish bar | Three-bar bottom reversal structure |
| `ThreeWhiteSoldiers` | Three consecutive rising bullish bars with higher highs/lows | Sustained upward momentum off a base |

### Bearish Reversal Signals

| Pattern (`CandlePatternType`) | Shape Summary | Typical Use |
|---|---|---|
| `BearishMarubozu` | Large bearish body with little or no wicks | Strong selling pressure near highs |
| `BearishInvertedUmbrella` | Small body with long upper wick, minimal lower wick | Shooting star / rejection at resistance |
| `BearishEngulfing` | Bearish body fully engulfs prior bullish body | Strong shift from buying to selling control |
| `BearishHarami` | Small bearish body contained inside prior large bullish body | Slowing upside momentum |
| `DarkCloudCover` | Bullish bar followed by bearish bar closing below prior midpoint | Two-bar top reversal structure |
| `EveningStar` | Bullish bar → gapped small bar → strong bearish bar | Three-bar top reversal structure |
| `ThreeBlackCrows` | Three consecutive falling bearish bars | Sustained downward momentum |

### Neutral / Indecision Patterns

| Pattern (`CandlePatternType`) | Shape Summary | Typical Use |
|---|---|---|
| `BullishSpinningTop` / `BearishSpinningTop` | Small body with moderate/short wicks | Indecision and reduced directional momentum |
| `CrossDoji` | Open and close nearly equal with both wicks | Balance between buyers and sellers |
| `DragonflyDoji` | Open/close near high with long lower wick | Rejected intraday decline |
| `GravestoneDoji` | Open/close near low with long upper wick | Rejected intraday rally |
| `FourPriceDoji` | Open, high, low, and close all equal (zero range) | Extreme low-volatility / thin-trading bar |

### Additional Single-Candle Variants (6)

- `BullishClosingMarubozu`, `BullishOpeningMarubozu`, `BullishInvertedUmbrella`
- `BearishClosingMarubozu`, `BearishOpeningMarubozu`, `BearishUmbrella`

### Continuation Patterns (11)

- `MatHold`, `RisingThreeMethods`, `FallingThreeMethods`
- `BullishThreeLineStrike`, `BearishThreeLineStrike`
- `BullishSideBySideWhiteLines`, `BearishSideBySideWhiteLines`
- `BullishTasukiGap`, `BearishTasukiGap`
- `BullishGapThreeMethods`, `BearishGapThreeMethods`

### Advanced Reversal & Exotic Patterns (13)

- Reversal warnings: `BullishAbandonedBaby`, `BearishAbandonedBaby`, `AdvanceBlock`, `Deliberation`, `StickSandwich`, `LadderBottom`, `HomingPigeon`, `BullishBreakaway`, `BearishBreakaway`.
- Exotic / rare patterns: `BullishKicking`, `BearishKicking`, `ConcealingBabySwallow`, `IdenticalThreeCrows`.

---

## 3. Geometric Chart Patterns

Common structural formations evaluated via confirmed pivots and neckline/breakout geometry:

| Pattern | Structure | Interpretation |
|---|---|---|
| `HeadAndShoulders` / `InverseHeadAndShoulders` | Three peaks (or troughs) with middle extreme dominating | Trend reversal on neckline break |
| `DoubleTop` / `DoubleBottom` | Two peaks (or troughs) at similar levels (M / W shape) | Support/resistance reversal on neckline break |
| `TripleTop` / `TripleBottom` | Three peaks (or troughs) at similar levels | Stronger multi-test reversal structure |
| Bullish / Bearish Flag & Pennant | Channel or triangle preceded by a sharp pole (`PromoteWithPole`) | Continuation after brief consolidation |

Key robustness defaults in `ChartConstants`:
- `DefaultHarmonicMinLegSwingPercent = 2.0m` (minimum 2.0% swing per harmonic leg).
- `DefaultPatternMaxBarsSinceConfirmation = 5` (filters screener matches to recently confirmed patterns).
- `ElliottOverlapTolerance = 0.05m` (allows up to 5% overlap of Wave 1 range for Wave 4 in motive impulses).

---

## 4. Harmonic Patterns & Elliott Wave

- **Harmonic patterns** (`Gartley`, `Bat`, `Butterfly`, `Crab`, `WhiteSwan`, `BlackSwan`): Evaluated across X-A-B-C-D pivot ratios with alternating direction checks (`IsDirectionConsistent`) and confirmation-freshness filtering (`DefaultPatternMaxBarsSinceConfirmation = 5`).
- **Auto Elliott Wave**:
  - **Motive (1–5)**: Enforces Wave 2 not retracing past Wave 1 start, Wave 3 not being the shortest wave, and Wave 4 overlap bounded by `ElliottOverlapTolerance` (`0.05m`).
  - **Corrective (A–C)**: Scores C-wave Fibonacci alignment (`ScoreCorrectiveWave`) when both ratios are valid.

---

## 5. Market Structure (`BOS` & `CHoCH`)

`MarketStructureDetector.DetectCausal` enforces strict causality:

- Uses only **confirmed pivots** (`ConfirmedAtIndex > Index`) to avoid look-ahead bias.
- Evaluates breaks strictly on **closing prices** to filter intrabar wick noise.
- The first break from neutral state initializes trend direction without firing a signal; subsequent same-direction breaks fire `BOS` (continuation) and opposite-direction breaks fire `CHoCH` (reversal).
- Consumed pivots cannot trigger duplicate signals.

> [!WARNING]
> **Backtest Non-Causal Guard**: The visual indicator `MarketStructureShift` draws retroactive lines to unconfirmed pivots and is therefore listed in `BacktestIndicatorEligibility.NonCausalIndicatorTypes`. The backtest engine rejects non-causal indicators at load time to prevent look-ahead bias.

---

## 6. Screening Best Practices

1. **Combine trend filters with entry triggers**: Require price above a trend moving average (such as `SMA(200)`) before scanning for `BullishEngulfing` or `DoubleBottom`.
2. **Pair macro structure with candlestick timing**: Look for a structural setup (such as `DoubleBottom` or `BOS`) combined with a recent candlestick confirmation (`BullishMarubozu`, `BullishEngulfing`).
3. **Verify confirmation timing**: Because patterns require pivot confirmation, inspect the confirmation bar rather than assuming the extreme wick was tradable in real time.

---

## 7. Next Steps & Related References

- **Screener UI walkthrough**: [GUI Workflows Guide — Screening](ui-workflows-guide.md#4-screening-with-the-condition-tree).
- **Ticker & screener configuration**: [04. Ticker & Screener Settings](ReferenceManual/04_ticker_and_screener_settings.md).
- **Mathematical pattern definitions**: [Chart Patterns & Market Structure](ChartPatterns/README.md) and [Common Mathematical Definitions](ChartPatterns/00_COMMON_MATHEMATICAL_DEFINITIONS.md).
- **MCP detection tools**: [`sa_detect_candle_patterns`](MCP/tools/sa_detect_candle_patterns.md) and [`sa_detect_chart_patterns`](MCP/tools/sa_detect_chart_patterns.md).
