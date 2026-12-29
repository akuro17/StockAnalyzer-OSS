# Formula and Code Reference Policy and Resources

```yaml
id: formula_code_reference_policy
kind: workflow_rule_and_resource_collection
scope: reference_document_output
definition:
  objective: Keep formulas and code examples outside always-loaded reference documents.
  rule:
    formula_content: reference_only
    code_example_content: reference_only
    inline_definition: prohibited_in_reference_documents
    resource_sections: existing_formula_and_code_content
  reference_fields:
    - reference_id
    - path
    - symbol
    - section
    - purpose
  formula_section_resolution:
    applies_to: "Formulas subsections in the indicator formula specification"
    canonical_heading: "### Formulas"
    canonical_heading_rule: "Exact line '### Formulas' (H3, single ASCII space, no emoji, no suffix or parentheses, no leading or trailing whitespace) outside fenced code blocks"
    source_section_key: Formulas
    key_meaning: section_kind_not_global_identity
    identification_order: [source_document, stable_reference_id, owning_indicator_scope, section_kind]
    owner: "Use the resource link under its owning indicator, not the first repeated heading."
    cross_reference_link_title: "Cross-reference"
    cross_reference_use: "A resource link with this Markdown title supports reuse without declaring ownership."
    comparison: trim_and_case_insensitive
    historical_headings:
      - "Formulas (Rescaled Range Analysis)"
      - "Formulas (Ehlers)"
      - "Formulas (Blau)"
      - "Formulas (Expanded Pearson Correlation)"
      - "Formulas (Standard / Fibonacci / Woodie / Camarilla)"
      - "Formulas and Decision Criteria"
      - "Formulas and Missing Rules"
    unknown_suffix_or_missing_or_duplicate_owner: unresolved
    durable_links: stable_resource_id_not_generated_heading_ordinal
  loading:
    default: excluded
    on_demand: matching_reference_id_section_only
    policy_read: definition_and_validation_only
    full_collection_preload: prohibited
  preservation:
    existing_resource: reuse_when_available
    missing_resource: report_as_unresolved
    contract_change: prohibited
  output:
    reference_document: store_reference_id_or_path_only
    external_resource: preserve_original_format
    unresolved_reference: record_reference_id_or_path_and_reason
```

## Reference Record

```yaml
- reference_id: '<stable_identifier>'
  path: '<repository_relative_or_absolute_path>'
  symbol: '<optional_symbol_or_anchor>'
  section: '<optional_section_or_anchor>'
  purpose: '<short_usage_label>'
```

## Validation

```yaml
- check: inline_formula_or_code
  expected: absent_from_always_loaded_reference_section
- check: reference_target
  expected: existing_or_explicitly_unresolved
- check: resource_format
  expected: unchanged
- check: contract_semantics
  expected: preserved
```

## Resources

<a id="indicators_formulas_resource_001"></a>

### indicators_formulas_resource_001

```yaml
reference_id: indicators_formulas_resource_001
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Change = Close[latest] - Close[latest-1]
```

<a id="indicators_formulas_resource_002"></a>

### indicators_formulas_resource_002

```yaml
reference_id: indicators_formulas_resource_002
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
ChangePercent = (Change / Close[latest-1]) * 100
```

<a id="indicators_formulas_resource_003"></a>

### indicators_formulas_resource_003

```yaml
reference_id: indicators_formulas_resource_003
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$FastSC = \frac{2}{FastPeriod + 1}, \quad SlowSC = \frac{2}{SlowPeriod + 1}$$

<a id="indicators_formulas_resource_004"></a>

### indicators_formulas_resource_004

```yaml
reference_id: indicators_formulas_resource_004
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\Delta P_t = |P_t - P_{t-Period}|$$

<a id="indicators_formulas_resource_005"></a>

### indicators_formulas_resource_005

```yaml
reference_id: indicators_formulas_resource_005
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$Volatility_t = \sum_{j=0}^{Period-1} |P_{t-j} - P_{t-j-1}|$$

<a id="indicators_formulas_resource_006"></a>

### indicators_formulas_resource_006

```yaml
reference_id: indicators_formulas_resource_006
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ER_t = \begin{cases} \frac{\Delta P_t}{Volatility_t} & (Volatility_t > 0) \\ 0 & (Volatility_t = 0) \end{cases}$$

<a id="indicators_formulas_resource_007"></a>

### indicators_formulas_resource_007

```yaml
reference_id: indicators_formulas_resource_007
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$SC_t = \left[ ER_t \times (FastSC - SlowSC) + SlowSC \right]^2$$

<a id="indicators_formulas_resource_008"></a>

### indicators_formulas_resource_008

```yaml
reference_id: indicators_formulas_resource_008
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$KAMA_t = KAMA_{prev} + SC_t \times (P_t - KAMA_{prev})$$

<a id="indicators_formulas_resource_009"></a>

### indicators_formulas_resource_009

```yaml
reference_id: indicators_formulas_resource_009
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$Volatility_t = Volatility_{t-1} + |P_t - P_{t-1}| - |P_{t-Period} - P_{t-Period-1}|$$

<a id="indicators_formulas_resource_010"></a>

### indicators_formulas_resource_010

```yaml
reference_id: indicators_formulas_resource_010
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$FastSC = \frac{2}{FastPeriod + 1}, \quad SlowSC = \frac{2}{SlowPeriod + 1}$$

<a id="indicators_formulas_resource_011"></a>

### indicators_formulas_resource_011

```yaml
reference_id: indicators_formulas_resource_011
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\Delta P_t = |P_t - P_{t-Period}| \quad \text{(net price displacement)}$$

<a id="indicators_formulas_resource_012"></a>

### indicators_formulas_resource_012

```yaml
reference_id: indicators_formulas_resource_012
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$Volatility_t = \sum_{j=0}^{Period-1} |P_{t-j} - P_{t-j-1}| \quad \text{(path length: cumulative absolute change / Path Length)}$$

<a id="indicators_formulas_resource_013"></a>

### indicators_formulas_resource_013

```yaml
reference_id: indicators_formulas_resource_013
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ER_t = \begin{cases} \min\left(1.0, \frac{\Delta P_t}{Volatility_t}\right) & (Volatility_t > 10^{-12}) \\ 0 & (Volatility_t \le 10^{-12}) \end{cases}$$

<a id="indicators_formulas_resource_014"></a>

### indicators_formulas_resource_014

```yaml
reference_id: indicators_formulas_resource_014
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$SC_t = \left[ ER_t \times (FastSC - SlowSC) + SlowSC \right]^2$$

<a id="indicators_formulas_resource_015"></a>

### indicators_formulas_resource_015

```yaml
reference_id: indicators_formulas_resource_015
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$AMA_t = AMA_{prev} + SC_t \times (P_t - AMA_{prev})$$

<a id="indicators_formulas_resource_016"></a>

### indicators_formulas_resource_016

```yaml
reference_id: indicators_formulas_resource_016
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$Volatility_t = Volatility_{t-1} + |P_t - P_{t-1}| - |P_{t-Period} - P_{t-Period-1}|$$

<a id="indicators_formulas_resource_017"></a>

### indicators_formulas_resource_017

```yaml
reference_id: indicators_formulas_resource_017
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\Delta P_t = |P_t - P_{t-Period}|$$

<a id="indicators_formulas_resource_018"></a>

### indicators_formulas_resource_018

```yaml
reference_id: indicators_formulas_resource_018
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$Volatility_t = \sum_{j=0}^{Period-1} |P_{t-j} - P_{t-j-1}|$$

<a id="indicators_formulas_resource_019"></a>

### indicators_formulas_resource_019

```yaml
reference_id: indicators_formulas_resource_019
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ER_t = \begin{cases}
\text{Math.Clamp}\left(\frac{\Delta P_t}{Volatility_t}, 0.0, 1.0\right) & (Volatility_t > 0) \\
0.0 & (Volatility_t \le 0)
\end{cases}$$

<a id="indicators_formulas_resource_020"></a>

### indicators_formulas_resource_020

```yaml
reference_id: indicators_formulas_resource_020
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$Volatility_t = Volatility_{t-1} + |P_t - P_{t-1}| - |P_{t-Period} - P_{t-Period-1}|$$

<a id="indicators_formulas_resource_021"></a>

### indicators_formulas_resource_021

```yaml
reference_id: indicators_formulas_resource_021
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
SMA(n, i) = Σ(Close[i-j]) / n, where j = 0 to n-1
```

<a id="indicators_formulas_resource_022"></a>

### indicators_formulas_resource_022

```yaml
reference_id: indicators_formulas_resource_022
kind: formula
source: "docs/indicators_formulas.md"
source_section: "🧪 Test Cases"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Candles = [10, 20, 30, 40, 50]
Period = 3
```

<a id="indicators_formulas_resource_023"></a>

### indicators_formulas_resource_023

```yaml
reference_id: indicators_formulas_resource_023
kind: formula
source: "docs/indicators_formulas.md"
source_section: "🧪 Test Cases"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Values = [null, null, 20, 30, 40]
```

<a id="indicators_formulas_resource_024"></a>

### indicators_formulas_resource_024

```yaml
reference_id: indicators_formulas_resource_024
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
k = 2 / (Period + 1)
```

<a id="indicators_formulas_resource_025"></a>

### indicators_formulas_resource_025

```yaml
reference_id: indicators_formulas_resource_025
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
EMA[Period-1] = SMA(Period)
```

<a id="indicators_formulas_resource_026"></a>

### indicators_formulas_resource_026

```yaml
reference_id: indicators_formulas_resource_026
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
EMA[i] = (Close[i] - EMA[i-1]) × k + EMA[i-1]
       = Close[i] × k + EMA[i-1] × (1 - k)
Series start: the recursion starts at the first bar of the series passed to the indicator and runs bar by bar; no chunking or parallel splitting of one series is used.
EMA[i] depends only on bars 0..i; appending or removing later bars never changes it.
The series start matters only through the seed; the seed weight after n bars is (1 - k)^n = (1 - 2 / (Period + 1))^n.
```

<a id="indicators_formulas_resource_027"></a>

### indicators_formulas_resource_027

```yaml
reference_id: indicators_formulas_resource_027
kind: formula
source: "docs/indicators_formulas.md"
source_section: "🧪 Test Cases"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Candles = [100, 110, 120, 110, 100]
Period = 3
```

<a id="indicators_formulas_resource_028"></a>

### indicators_formulas_resource_028

```yaml
reference_id: indicators_formulas_resource_028
kind: formula
source: "docs/indicators_formulas.md"
source_section: "🧪 Test Cases"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Values = [null, null, 110, 110, 105]
```

<a id="indicators_formulas_resource_029"></a>

### indicators_formulas_resource_029

```yaml
reference_id: indicators_formulas_resource_029
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Period = 20
Deviation = 0.05 (5%)
MaType = SMA or EMA
```

<a id="indicators_formulas_resource_030"></a>

### indicators_formulas_resource_030

```yaml
reference_id: indicators_formulas_resource_030
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Upper = MA * (1 + Deviation)
Lower = MA * (1 - Deviation)
```

<a id="indicators_formulas_resource_031"></a>

### indicators_formulas_resource_031

```yaml
reference_id: indicators_formulas_resource_031
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Middle = SMA(Period)
```

<a id="indicators_formulas_resource_032"></a>

### indicators_formulas_resource_032

```yaml
reference_id: indicators_formulas_resource_032
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
σ = √(Σ(Price[i] - Middle)² / Period)
(Note: population standard deviation, Price is PriceSource, denominator is Period)
```

<a id="indicators_formulas_resource_033"></a>

### indicators_formulas_resource_033

```yaml
reference_id: indicators_formulas_resource_033
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
UpperBand = Middle + Sigma × σ
LowerBand = Middle - Sigma × σ
```

<a id="indicators_formulas_resource_034"></a>

### indicators_formulas_resource_034

```yaml
reference_id: indicators_formulas_resource_034
kind: formula
source: "docs/indicators_formulas.md"
source_section: "🧪 Test Cases"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Candles = [100, 100, 100, 100, 100]
Period = 3, Sigma = 2
```

<a id="indicators_formulas_resource_035"></a>

### indicators_formulas_resource_035

```yaml
reference_id: indicators_formulas_resource_035
kind: formula
source: "docs/indicators_formulas.md"
source_section: "🧪 Test Cases"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Middle = [null, null, 100, 100, 100]
Upper  = [null, null, 100, 100, 100]
Lower  = [null, null, 100, 100, 100]
```

<a id="indicators_formulas_resource_036"></a>

### indicators_formulas_resource_036

```yaml
reference_id: indicators_formulas_resource_036
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Z[i] = (Close[i] - SMA(Period)[i]) / StdDev(Period)[i]
```

<a id="indicators_formulas_resource_037"></a>

### indicators_formulas_resource_037

```yaml
reference_id: indicators_formulas_resource_037
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Z_clipped[i] = min(max(Z[i], -3.5), 3.5)
```

<a id="indicators_formulas_resource_038"></a>

### indicators_formulas_resource_038

```yaml
reference_id: indicators_formulas_resource_038
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Spread[i] = BasePrice[i] - TargetPrice[i]
```

<a id="indicators_formulas_resource_039"></a>

### indicators_formulas_resource_039

```yaml
reference_id: indicators_formulas_resource_039
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Relative[%] = ((Price[i] - StartPrice) / StartPrice) * 100
```

<a id="indicators_formulas_resource_040"></a>

### indicators_formulas_resource_040

```yaml
reference_id: indicators_formulas_resource_040
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
UpDays = number of days in the period on which the price rose (Close > PrevClose)
PL = (UpDays / Period) * 100
```

<a id="indicators_formulas_resource_041"></a>

### indicators_formulas_resource_041

```yaml
reference_id: indicators_formulas_resource_041
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Change[i] = Close[i] - Close[i-1]
Gain[i] = Change[i] > 0 ? Change[i] : 0
Loss[i] = Change[i] < 0 ? -Change[i] : 0
```

<a id="indicators_formulas_resource_042"></a>

### indicators_formulas_resource_042

```yaml
reference_id: indicators_formulas_resource_042
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
AvgGain = Σ(Gain[0..Period-1]) / Period
AvgLoss = Σ(Loss[0..Period-1]) / Period
```

<a id="indicators_formulas_resource_043"></a>

### indicators_formulas_resource_043

```yaml
reference_id: indicators_formulas_resource_043
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
AvgGain[i] = (AvgGain[i-1] × (Period-1) + Gain[i]) / Period
AvgLoss[i] = (AvgLoss[i-1] × (Period-1) + Loss[i]) / Period
```

<a id="indicators_formulas_resource_044"></a>

### indicators_formulas_resource_044

```yaml
reference_id: indicators_formulas_resource_044
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
RS = AvgGain / AvgLoss
RSI = 100 - (100 / (1 + RS))
Equivalent single-division SSoT:
RSI = (100 * AvgGain) / (AvgGain + AvgLoss)
```

<a id="indicators_formulas_resource_045"></a>

### indicators_formulas_resource_045

```yaml
reference_id: indicators_formulas_resource_045
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
AvgGain == 0 and AvgLoss == 0 → RSI = 50.0
AvgLoss == 0 and AvgGain > 0 → RSI = 100.0
AvgGain == 0 and AvgLoss > 0 → RSI = 0.0
The three conditions are mutually exclusive and compared exactly (decimal, no tolerance); the result does not depend on the price scale.
Otherwise RSI follows the formulas above (AvgGain + AvgLoss > 0 here, so the single-division form is defined).
Series start: the recursion starts at the first bar of the series passed to the indicator and runs bar by bar; no chunking or parallel splitting of one series is used.
RSI[i] depends only on bars 0..i; appending or removing later bars never changes it.
The series start matters only through the seed; the seed weight after n bars is (1 - 1 / Period)^n.
```

<a id="indicators_formulas_resource_046"></a>

### indicators_formulas_resource_046

```yaml
reference_id: indicators_formulas_resource_046
kind: formula
source: "docs/indicators_formulas.md"
source_section: "🧪 Test Cases"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Candles = [100, 102, 104, 103, 105, 104] (Period=3)
```

<a id="indicators_formulas_resource_047"></a>

### indicators_formulas_resource_047

```yaml
reference_id: indicators_formulas_resource_047
kind: formula
source: "docs/indicators_formulas.md"
source_section: "🧪 Test Cases"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
i=0: null
i=1: change=+2, gain=2, loss=0 (cumulative)
i=2: change=+2, gain=2, loss=0 (cumulative)
i=3: change=-1, gain=0, loss=1 (cumulative complete)
     AvgGain = 4/3 = 1.333, AvgLoss = 1/3 = 0.333
     RS = 1.333/0.333 = 4
     RSI = 100 - (100/5) = 80
```

<a id="indicators_formulas_resource_048"></a>

### indicators_formulas_resource_048

```yaml
reference_id: indicators_formulas_resource_048
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
ShortPeriod = 12
LongPeriod = 26
SignalPeriod = 9
```

<a id="indicators_formulas_resource_049"></a>

### indicators_formulas_resource_049

```yaml
reference_id: indicators_formulas_resource_049
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
MACD[i] = EMA(Close, 12)[i] - EMA(Close, 26)[i]
```

<a id="indicators_formulas_resource_050"></a>

### indicators_formulas_resource_050

```yaml
reference_id: indicators_formulas_resource_050
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Signal[i] = EMA(MACD, 9)[i]
Series start: the three averages run bar by bar from the first bar of the series passed to the indicator; no chunking or parallel splitting of one series is used.
MACD[i], Signal[i] and Histogram[i] depend only on bars 0..i; appending or removing later bars never changes them.
The series start matters only through the seeds (EMA seed weight (1 - 2 / (Period + 1))^n after n bars, see indicators_formulas_resource_026); the slow average and the signal line decay slowest.
```

<a id="indicators_formulas_resource_051"></a>

### indicators_formulas_resource_051

```yaml
reference_id: indicators_formulas_resource_051
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Histogram[i] = MACD[i] - Signal[i]
```

<a id="indicators_formulas_resource_052"></a>

### indicators_formulas_resource_052

```yaml
reference_id: indicators_formulas_resource_052
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
%B = (Close - LowerBand) / (UpperBand - LowerBand)
```

<a id="indicators_formulas_resource_053"></a>

### indicators_formulas_resource_053

```yaml
reference_id: indicators_formulas_resource_053
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
BandWidth = (UpperBand - LowerBand) / MiddleBand * 100
```

<a id="indicators_formulas_resource_054"></a>

### indicators_formulas_resource_054

```yaml
reference_id: indicators_formulas_resource_054
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
BOP = (Close - Open) / (High - Low)
```

<a id="indicators_formulas_resource_055"></a>

### indicators_formulas_resource_055

```yaml
reference_id: indicators_formulas_resource_055
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
TP = (High + Low + Close) / 3
```

<a id="indicators_formulas_resource_056"></a>

### indicators_formulas_resource_056

```yaml
reference_id: indicators_formulas_resource_056
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
SMA_TP = SMA(TP, Period)
```

<a id="indicators_formulas_resource_057"></a>

### indicators_formulas_resource_057

```yaml
reference_id: indicators_formulas_resource_057
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
MD = SMA(Abs(TP - SMA_TP), Period)
```

<a id="indicators_formulas_resource_058"></a>

### indicators_formulas_resource_058

```yaml
reference_id: indicators_formulas_resource_058
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
CCI = (TP - SMA_TP) / (0.015 * MD)
```

<a id="indicators_formulas_resource_059"></a>

### indicators_formulas_resource_059

```yaml
reference_id: indicators_formulas_resource_059
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Su = Sum(UpDay ? Change : 0, Period)
Sd = Sum(DownDay ? Abs(Change) : 0, Period)
CMO = 100 * (Su - Sd) / (Su + Sd)
```

<a id="indicators_formulas_resource_060"></a>

### indicators_formulas_resource_060

```yaml
reference_id: indicators_formulas_resource_060
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
ROC1 = ROC(Period1)
ROC2 = ROC(Period2)
Coppock = WMA(ROC1 + ROC2, SmoothingPeriod)
(Note: assumes a positive series. A bar whose ROC base price is 0 sets that ROC term to 0. A negative base price is outside the specification)
```

<a id="indicators_formulas_resource_061"></a>

### indicators_formulas_resource_061

```yaml
reference_id: indicators_formulas_resource_061
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
EMA = EMA(Close, Period)
```

<a id="indicators_formulas_resource_062"></a>

### indicators_formulas_resource_062

```yaml
reference_id: indicators_formulas_resource_062
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
BullPower = High - EMA
```

<a id="indicators_formulas_resource_063"></a>

### indicators_formulas_resource_063

```yaml
reference_id: indicators_formulas_resource_063
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
BearPower = Low - EMA
```

<a id="indicators_formulas_resource_064"></a>

### indicators_formulas_resource_064

```yaml
reference_id: indicators_formulas_resource_064
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ H = -\frac{1}{\ln(\text{BinCount})} \sum_{p_b > 0} p_b \ln(p_b) $$

<a id="indicators_formulas_resource_065"></a>

### indicators_formulas_resource_065

```yaml
reference_id: indicators_formulas_resource_065
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ E[R/S] = C \cdot N^H $$

<a id="indicators_formulas_resource_066"></a>

### indicators_formulas_resource_066

```yaml
reference_id: indicators_formulas_resource_066
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ H = \frac{\sum_k (x_k - \bar{x})(y_k - \bar{y})}{\sum_k (x_k - \bar{x})^2}, \quad x_k = \ln m_k, \; y_k = \ln (R/S)_{m_k} $$

<a id="indicators_formulas_resource_067"></a>

### indicators_formulas_resource_067

```yaml
reference_id: indicators_formulas_resource_067
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Price = (High + Low) / 2
Min = min(Low, Period), Max = max(High, Period)
When Max == Min, Value1 = 0
Value1 = 0.66 * ((Price - Min) / (Max - Min) - 0.5) + 0.67 * PrevValue1
(Value1 is clamped to [-0.999, 0.999])
```

<a id="indicators_formulas_resource_068"></a>

### indicators_formulas_resource_068

```yaml
reference_id: indicators_formulas_resource_068
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Fisher = 0.5 * ln((1 + Value1) / (1 - Value1)) + 0.5 * PrevFisher
Signal = PrevFisher
```

<a id="indicators_formulas_resource_069"></a>

### indicators_formulas_resource_069

```yaml
reference_id: indicators_formulas_resource_069
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Upper = |Jaw - Teeth|
```

<a id="indicators_formulas_resource_070"></a>

### indicators_formulas_resource_070

```yaml
reference_id: indicators_formulas_resource_070
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Lower = -|Teeth - Lips|  (normally displayed as a negative value)
```

<a id="indicators_formulas_resource_071"></a>

### indicators_formulas_resource_071

```yaml
reference_id: indicators_formulas_resource_071
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Deviation = ((Close - MA) / MA) * 100
```

<a id="indicators_formulas_resource_072"></a>

### indicators_formulas_resource_072

```yaml
reference_id: indicators_formulas_resource_072
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
McClellan = EMA(Up/Down, FastPeriod) - EMA(Up/Down, SlowPeriod)
```

<a id="indicators_formulas_resource_073"></a>

### indicators_formulas_resource_073

```yaml
reference_id: indicators_formulas_resource_073
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
PositiveFlow = Sum(Flow where TP > PrevTP, Period)
NegativeFlow = Sum(Flow where TP < PrevTP, Period)
MoneyRatio = PositiveFlow / NegativeFlow
```

<a id="indicators_formulas_resource_074"></a>

### indicators_formulas_resource_074

```yaml
reference_id: indicators_formulas_resource_074
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
MFI = 100 - (100 / (1 + MoneyRatio))
```

<a id="indicators_formulas_resource_075"></a>

### indicators_formulas_resource_075

```yaml
reference_id: indicators_formulas_resource_075
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Momentum = Close[i] - Close[i - Period]
```

<a id="indicators_formulas_resource_076"></a>

### indicators_formulas_resource_076

```yaml
reference_id: indicators_formulas_resource_076
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Diff = Close - Open
Qstick = MA(Diff, Period)  (SMA or EMA)
```

<a id="indicators_formulas_resource_077"></a>

### indicators_formulas_resource_077

```yaml
reference_id: indicators_formulas_resource_077
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
d = (date rank - price rank)
RCI = (1 - (6 * Σd²) / (N * (N² - 1))) * 100
```

<a id="indicators_formulas_resource_078"></a>

### indicators_formulas_resource_078

```yaml
reference_id: indicators_formulas_resource_078
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
ROC = ((Close[i] - Close[i - Period]) / Close[i - Period]) * 100
```

<a id="indicators_formulas_resource_079"></a>

### indicators_formulas_resource_079

```yaml
reference_id: indicators_formulas_resource_079
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
M = EMA(12) - EMA(26)
```

<a id="indicators_formulas_resource_080"></a>

### indicators_formulas_resource_080

```yaml
reference_id: indicators_formulas_resource_080
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
%K1 = (M - Lowest(M)) / (Highest(M) - Lowest(M)) * 100
PF1 = EMA(%K1, CyclePeriod/2)
```

<a id="indicators_formulas_resource_081"></a>

### indicators_formulas_resource_081

```yaml
reference_id: indicators_formulas_resource_081
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
%K2 = (PF1 - Lowest(PF1)) / (Highest(PF1) - Lowest(PF1)) * 100
STC = EMA(%K2, CyclePeriod/2)
```

<a id="indicators_formulas_resource_082"></a>

### indicators_formulas_resource_082

```yaml
reference_id: indicators_formulas_resource_082
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
CM = Close - (Highest + Lowest) / 2
HL = Highest - Lowest

// double smoothing
Diff = EMA(EMA(CM, Smooth1), Smooth2)
Range = EMA(EMA(HL, Smooth1), Smooth2)

SMI = 100 * Diff / (0.5 * Range)
```

<a id="indicators_formulas_resource_083"></a>

### indicators_formulas_resource_083

```yaml
reference_id: indicators_formulas_resource_083
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
rawK = (Close - LowestLow(KPeriod)) / (HighestHigh(KPeriod) - LowestLow(KPeriod)) * 100   (HighestHigh = LowestLow -> rawK = 50)
Slow %K = SMA(rawK, Smooth)
Slow %D = SMA(Slow %K, DPeriod)
```

<a id="indicators_formulas_resource_084"></a>

### indicators_formulas_resource_084

```yaml
reference_id: indicators_formulas_resource_084
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
EMA1 = EMA(Close, Period)
EMA2 = EMA(EMA1, Period)
EMA3 = EMA(EMA2, Period)

TRIX = (EMA3[i] - EMA3[i-1]) / EMA3[i-1] * 100
```

<a id="indicators_formulas_resource_085"></a>

### indicators_formulas_resource_085

```yaml
reference_id: indicators_formulas_resource_085
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
UO = 100 * (4*A7 + 2*A14 + A28) / (4+2+1)
```

<a id="indicators_formulas_resource_086"></a>

### indicators_formulas_resource_086

```yaml
reference_id: indicators_formulas_resource_086
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
%R = (HighestHigh - Close) / (HighestHigh - LowestLow) * -100
```

<a id="indicators_formulas_resource_087"></a>

### indicators_formulas_resource_087

```yaml
reference_id: indicators_formulas_resource_087
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

For DMI, bar indices are zero-based. Bar 0 uses its own range, clamped at zero. At later indices the preceding bar's close is available:

$$
TR_0=\max(0,H_0-L_0), \qquad
TR_i=\max\!\left(H_i-L_i,\lvert H_i-C_{i-1}\rvert,\lvert L_i-C_{i-1}\rvert\right)\quad(i>0).
$$

Here $H_i$, $L_i$, and $C_i$ are high, low, and close in price units. This DMI convention is shared by ADX and ADXR. The [ATR true range](#indicators_formulas_resource_112) starts at index 1 instead.

<a id="indicators_formulas_resource_088"></a>

### indicators_formulas_resource_088

```yaml
reference_id: indicators_formulas_resource_088
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ ADXR = \frac{ADX_i + ADX_{i-gap}}{2} $$

<a id="indicators_formulas_resource_089"></a>

### indicators_formulas_resource_089

```yaml
reference_id: indicators_formulas_resource_089
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Jaw = SMMA(MedianPrice, 13) \to Shift(8) $$

<a id="indicators_formulas_resource_090"></a>

### indicators_formulas_resource_090

```yaml
reference_id: indicators_formulas_resource_090
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Teeth = SMMA(MedianPrice, 8) \to Shift(5) $$

<a id="indicators_formulas_resource_091"></a>

### indicators_formulas_resource_091

```yaml
reference_id: indicators_formulas_resource_091
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Lips = SMMA(MedianPrice, 5) \to Shift(3) $$

<a id="indicators_formulas_resource_092"></a>

### indicators_formulas_resource_092

```yaml
reference_id: indicators_formulas_resource_092
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \frac{Period - (\text{Days since Period High})}{Period} \times 100 $$

<a id="indicators_formulas_resource_093"></a>

### indicators_formulas_resource_093

```yaml
reference_id: indicators_formulas_resource_093
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \frac{Period - (\text{Days since Period Low})}{Period} \times 100 $$

<a id="indicators_formulas_resource_094"></a>

### indicators_formulas_resource_094

```yaml
reference_id: indicators_formulas_resource_094
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Aroon Up - Aroon Down $$

<a id="indicators_formulas_resource_095"></a>

### indicators_formulas_resource_095

```yaml
reference_id: indicators_formulas_resource_095
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Choppiness = 100 \times \frac{\log_{10}(\frac{\sum_{j=1}^{N} TR_j}{\max(High_N) - \min(Low_N)})}{\log_{10}(N)} $$

<a id="indicators_formulas_resource_096"></a>

### indicators_formulas_resource_096

```yaml
reference_id: indicators_formulas_resource_096
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{numerator} = N \sum X Y - \left(\sum X\right)\left(\sum Y\right) $$

<a id="indicators_formulas_resource_097"></a>

### indicators_formulas_resource_097

```yaml
reference_id: indicators_formulas_resource_097
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{denom}_X = N \sum X^2 - \left(\sum X\right)^2 $$

<a id="indicators_formulas_resource_098"></a>

### indicators_formulas_resource_098

```yaml
reference_id: indicators_formulas_resource_098
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{denom}_Y = N \sum Y^2 - \left(\sum Y\right)^2 $$

<a id="indicators_formulas_resource_099"></a>

### indicators_formulas_resource_099

```yaml
reference_id: indicators_formulas_resource_099
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ r_t = \begin{cases} \text{null} & (\text{denom}_X \le 0 \lor \text{denom}_Y \le 0 \lor \text{missing } \text{null} \text{ exists in the window}) \\ \text{Clamp}\left(\frac{\text{numerator}}{\sqrt{\text{denom}_X \times \text{denom}_Y}}, -1.0, 1.0\right) & (\text{otherwise}) \end{cases} $$

<a id="indicators_formulas_resource_100"></a>

### indicators_formulas_resource_100

```yaml
reference_id: indicators_formulas_resource_100
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Cycle = \frac{WindowSize}{k} $$

<a id="indicators_formulas_resource_101"></a>

### indicators_formulas_resource_101

```yaml
reference_id: indicators_formulas_resource_101
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Strength = \frac{|X_k|}{\text{mean}(|X_{i \neq 0}|)} $$

<a id="indicators_formulas_resource_102"></a>

### indicators_formulas_resource_102

```yaml
reference_id: indicators_formulas_resource_102
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Phase = \operatorname{atan2}(\operatorname{Im}(z), \operatorname{Re}(z)) $$

<a id="indicators_formulas_resource_103"></a>

### indicators_formulas_resource_103

```yaml
reference_id: indicators_formulas_resource_103
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Amplitude = |z[n]| = \sqrt{\operatorname{Re}(z)^2 + \operatorname{Im}(z)^2} $$

<a id="indicators_formulas_resource_104"></a>

### indicators_formulas_resource_104

```yaml
reference_id: indicators_formulas_resource_104
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: current_behavior_reference_v1
```

$$ \Delta Phase_t = \text{atan2}(SmoothIm_t, SmoothRe_t) $$

#### Hilbert Main/IQ compatibility reference v1 (IR01, 2026-12-19)

This reference specifies the existing `CoreHilbertTransformIndicator` projection at
development baseline `fe505ef14df1ede1bfaf94dcb3019ff904df4985`. It does not select a
different Ehlers convention or define FFT-based library Hilbert transforms as equivalent.
Resources 104-106 together define Main/InPhase/Quadrature; 107-108 retain the separate
phase/unwrapping definition. The test-only independent reference is
`Tests/StockAnalyzer.Core.Tests/CoreHilbertTransformSpecificationParityTests.cs`.

**Input and state.** Indices are zero-based and chronological. Candle input uses the
selected `PriceSource`; Typical, `(High + Low + Close) / 3`, is only the default.
`CalculateSeries` consumes its supplied prices directly and ignores `dynamicPeriods`.
For each maximal non-null segment, restart local `t=0`, clear all buffers, and seed
`Period = SmoothPeriod = PrevPeriod = clamp(DefaultPeriod, MinPeriod, MaxPeriod)`.
`I2Prev = Q2Prev = SmoothRe = SmoothIm = 0`. Never substitute zero for a null price.
All recurrences and constants below are C# `decimal` unless explicitly marked double;
keep left-to-right evaluation and the indicated parentheses, not algebraic reassociation.

```text
Smooth[t] = (4*P[t] + 3*P[t-1] + 2*P[t-2] + P[t-3]) / 10   (t >= 3)
Smooth[t] = P[t]                                          (t < 3)
F(x,t) = 0.0962*x[t] + 0.5769*x[t-2] - 0.5769*x[t-4] - 0.0962*x[t-6]
F(x,t) = 0                                                (t < 6)
AmpCorr = 0.075*PrevPeriod + 0.54

FirDetrender: D[t] = F(Smooth,t)*AmpCorr                    (t >= 6; else 0)
Wma4:         D[t] = P[t] - Smooth[t]                       (t >= 3; else 0)
HighPass:     D[t] = c0*(P[t] - 2*P[t-1] + P[t-2]) + c1*D[t-1] - c2*D[t-2]
                                                            (t >= 2; else 0)
Q1[t] = F(D,t)*AmpCorr                                    (t >= 6; else 0)
I1[t] = D[t-3]                                           (t >= 3; else 0)
jI[t] = F(I1,t)*AmpCorr                                   (t >= 6; else 0)
jQ[t] = F(Q1,t)*AmpCorr                                   (t >= 6; else 0)
I2 = 0.2*(I1[t] - jQ[t]) + 0.8*I2Prev
Q2 = 0.2*(Q1[t] + jI[t]) + 0.8*Q2Prev
Re = I2*I2Prev + Q2*Q2Prev
Im = I2*Q2Prev - Q2*I2Prev
I2Prev = I2; Q2Prev = Q2                                  (after Re/Im)
SmoothRe = 0.2*Re + 0.8*oldSmoothRe
SmoothIm = 0.2*Im + 0.8*oldSmoothIm
```

**HighPass coefficients.** Once per segment, use the clamped seed, not an evolving
period: double `cutoff = max(4, seed)`, `theta = 0.707 * (2.0 * Math.PI) / cutoff`,
`c = Math.Cos(theta)`. If `abs(c) < 1e-9`, alpha is decimal `0.07`; otherwise narrow
double `(c + Math.Sin(theta) - 1.0) / c` once with
`IndicatorCalculationHelper.ToDecimalOrNull`, using `0.07` only if it returns null.
Then in decimal: `half = 1 - alpha/2`, `oneMinus = 1-alpha`,
`c0=half*half`, `c1=2*oneMinus`, `c2=oneMinus*oneMinus`.
Neither Wma4 nor HighPass multiplies its Detrender by AmpCorr. Subsequent Q1/jI/jQ
still do. The defensive cosine fallback is unreachable for the valid cutoff range.

**Guard and raw estimate.** First evaluate
`SmoothRe*SmoothRe + SmoothIm*SmoothIm` in decimal, then convert that sum to double.
Only if it is strictly greater than double-converted decimal `1e-10` calculate
`angle = Math.Atan2((double)SmoothIm, (double)SmoothRe)`. For `angle > 0.001`,
calculate double `(2.0 * Math.PI) / angle` and narrow a finite result to decimal;
otherwise retain PrevPeriod. A false magnitude guard or non-finite period also
retains PrevPeriod. Do not square after conversion, use `atan(Im/Re)`, take an
absolute angle, or replace this discriminator angle with `atan2(-Q2,I2)`.

**Compatibility boundary.** The engine still directly casts its finite period and
sqrt amplitude to decimal. Those legacy conversions are an adjacent rule-compliance
concern, not approved remediation or a new non-finite/overflow fallback in IR01.
For segments of at least two values, all engine intermediate stages still execute,
even when the facade later masks a bar. The engine's one-value fast path skips
those recurrences and returns its fixed warmup sample; the facade masks it to null.

<a id="indicators_formulas_resource_105"></a>

### indicators_formulas_resource_105

```yaml
reference_id: indicators_formulas_resource_105
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: current_behavior_reference_v1
```

$$ Period_t = SmoothBeta \cdot RawPeriod_t + (1-SmoothBeta) \cdot Period_{t-1} $$

Continue resource 104 in this exact order, before this EMA:

```text
if raw > 1.5*PrevPeriod: raw = 1.5*PrevPeriod
if raw < 0.67*PrevPeriod: raw = 0.67*PrevPeriod
safeDelta = max(DeltaLimit, 0.0000000001)
raw = clamp(raw, PrevPeriod-safeDelta, PrevPeriod+safeDelta)
raw = clamp(raw, MinPeriod, MaxPeriod)
Period = SmoothBeta*raw + (1-SmoothBeta)*oldPeriod
```

Facade defaults are seed 14, MinPeriod 6, MaxPeriod 50, SmoothBeta 0.1,
DeltaLimit 3.0, FirDetrender. The facade floors DeltaLimit and clamps the seed
before constructing engine parameters; it does not call the separate UI parameter
`Validate` method. The engine validates before calculation, including empty engine
input: seed in bounds, MinPeriod >= 2, MaxPeriod > MinPeriod, beta in (0,1],
positive DeltaLimit, WarmupBars >= 7, StabilityWindow >= 2, stability threshold
in (0,90], positive MicroAmplitudeThreshold, and MinimumCyclePeriod in [2,MaxPeriod].
The latter quality settings are fixed at their existing defaults for this facade.
An all-null nonempty facade input constructs parameters but never calls the engine;
thus only facade preparation (including invalid clamp bounds) runs in that case.
An undefined DetrendMode currently takes the FirDetrender branch; no new enum
validation is introduced here.

<a id="indicators_formulas_resource_106"></a>

### indicators_formulas_resource_106

```yaml
reference_id: indicators_formulas_resource_106
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: current_behavior_reference_v1
```

$$ SmoothPeriod_t = 0.33 \cdot Period_t + 0.67 \cdot SmoothPeriod_{t-1} $$

After the EMA in resource 105, evaluate this second EMA in decimal, then assign
`PrevPeriod = Period` (not SmoothPeriod). Output `Main = clamp(SmoothPeriod,
MinPeriod, MaxPeriod)`, `InPhase = I2`, `Quadrature = Q2`. Main is in bars, I/Q
in price-native units. They are not normalized; changing timeframe does not
change those meanings. Additional engine phase/quality fields are not facade series.

The facade masks local segment indices 0..49 to null in all three series, including
every new segment after a null gap; local index 50 is the first possible value.
A missing input itself is null in all three. A one-value segment gives one null
in each series, including the engine's one-value fast path. No previous state is
carried across gaps. Empty public `CalculateSeries` input returns successful empty
MainValues **with no named series**: `CoreIndicatorBase.CalculateSeries` returns
`IndicatorResult.Empty` before dispatch. The internal Hilbert empty branch instead
has a Main-only success shape; it is not the public empty-series route. Null public
input returns failure. Errors from nonempty calculation, including engine validation
or decimal overflow, become the existing failed IndicatorResult through the base
wrapper; direct engine calls still throw. Do not fabricate numeric fallback values
or assume that validation runs on public empty input.

Acceptance for the in-process independent reference is exact decimal equality
(maximum absolute difference 0) and identical null masks for all three public
series. Fixed invariant-culture decimal input strings, input SHA256, configuration,
runtime and reference version must accompany evidence. This does not establish
equality to other Hilbert algorithms or reproduce an unprovided historical snapshot.

<a id="indicators_formulas_resource_107"></a>

### indicators_formulas_resource_107

```yaml
reference_id: indicators_formulas_resource_107
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ d\phi = \phi_t - \phi_{t-1}, \quad \text{offset} \mathrel{-}= 2\pi \; (d\phi > \pi), \quad \text{offset} \mathrel{+}= 2\pi \; (d\phi < -\pi) $$

<a id="indicators_formulas_resource_108"></a>

### indicators_formulas_resource_108

```yaml
reference_id: indicators_formulas_resource_108
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \Phi^{\circ}_t = (\phi_t + \text{offset}) \cdot \frac{180}{\pi}, \qquad \Delta\Phi_t = \begin{cases} 0 & (t = 0) \\ \Phi^{\circ}_t - \Phi^{\circ}_{t-1} & (t \ge 1) \end{cases} $$

<a id="indicators_formulas_resource_109"></a>

### indicators_formulas_resource_109

```yaml
reference_id: indicators_formulas_resource_109
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Value = |\text{Correlation}| \times 100 $$

<a id="indicators_formulas_resource_110"></a>

### indicators_formulas_resource_110

```yaml
reference_id: indicators_formulas_resource_110
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \sigma^2 = \frac{1}{N} \sum (x_i - \mu)^2 $$

<a id="indicators_formulas_resource_111"></a>

### indicators_formulas_resource_111

```yaml
reference_id: indicators_formulas_resource_111
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Z = \frac{Close - SMA}{\sigma} $$

<a id="indicators_formulas_resource_112"></a>

### indicators_formulas_resource_112

```yaml
reference_id: indicators_formulas_resource_112
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ TR_i = \max(High_i - Low_i, |High_i - Close_{i-1}|, |Low_i - Close_{i-1}|) $$

<a id="indicators_formulas_resource_113"></a>

### indicators_formulas_resource_113

```yaml
reference_id: indicators_formulas_resource_113
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ ATR_i = \frac{ATR_{i-1} \times (Period - 1) + TR_i}{Period} $$

<a id="indicators_formulas_resource_114"></a>

### indicators_formulas_resource_114

```yaml
reference_id: indicators_formulas_resource_114
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{TrueHigh}_0 = High_0 $$

<a id="indicators_formulas_resource_115"></a>

### indicators_formulas_resource_115

```yaml
reference_id: indicators_formulas_resource_115
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{TrueHigh}_i = \max(High_i, Close_{i-1}) $$

<a id="indicators_formulas_resource_116"></a>

### indicators_formulas_resource_116

```yaml
reference_id: indicators_formulas_resource_116
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{TrueLow}_0 = Low_0 $$

<a id="indicators_formulas_resource_117"></a>

### indicators_formulas_resource_117

```yaml
reference_id: indicators_formulas_resource_117
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{TrueLow}_i = \min(Low_i, Close_{i-1}) $$

<a id="indicators_formulas_resource_118"></a>

### indicators_formulas_resource_118

```yaml
reference_id: indicators_formulas_resource_118
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{TrueRange}_i = \text{TrueHigh}_i - \text{TrueLow}_i $$

<a id="indicators_formulas_resource_119"></a>

### indicators_formulas_resource_119

```yaml
reference_id: indicators_formulas_resource_119
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{TrueRange}_0 = High_0 - Low_0 $$

<a id="indicators_formulas_resource_120"></a>

### indicators_formulas_resource_120

```yaml
reference_id: indicators_formulas_resource_120
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{TrueRange}_i = \max(High_i, Close_{i-1}) - \min(Low_i, Close_{i-1}) $$

<a id="indicators_formulas_resource_121"></a>

### indicators_formulas_resource_121

```yaml
reference_id: indicators_formulas_resource_121
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \frac{EMA_i - EMA_{i-period}}{EMA_{i-period}} \times 100 $$

<a id="indicators_formulas_resource_122"></a>

### indicators_formulas_resource_122

```yaml
reference_id: indicators_formulas_resource_122
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \ln(\sigma_t^2) = \omega + \alpha |\frac{\epsilon_{t-1}}{\sigma_{t-1}}| + \gamma \frac{\epsilon_{t-1}}{\sigma_{t-1}} + \beta \ln(\sigma_{t-1}^2) $$

<a id="indicators_formulas_resource_123"></a>

### indicators_formulas_resource_123

```yaml
reference_id: indicators_formulas_resource_123
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{ExpectedMove}_t = \text{ATR}(\text{Period})_t \times \text{Multiplier} \quad (\text{unit: price range}) $$

<a id="indicators_formulas_resource_124"></a>

### indicators_formulas_resource_124

```yaml
reference_id: indicators_formulas_resource_124
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \sigma_t^2 = \omega + \alpha \epsilon_{t-1}^2 + \beta \sigma_{t-1}^2 $$

<a id="indicators_formulas_resource_125"></a>

### indicators_formulas_resource_125

```yaml
reference_id: indicators_formulas_resource_125
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \sigma^2 = 0.5 \ln(\frac{High}{Low})^2 - (2\ln2 - 1) \ln(\frac{Close}{Open})^2 $$

<a id="indicators_formulas_resource_126"></a>

### indicators_formulas_resource_126

```yaml
reference_id: indicators_formulas_resource_126
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Highest_i = \max(PriceSource_{i-Period+1}, \dots, PriceSource_i) $$

<a id="indicators_formulas_resource_127"></a>

### indicators_formulas_resource_127

```yaml
reference_id: indicators_formulas_resource_127
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ Lowest_i = \min(PriceSource_{i-Period+1}, \dots, PriceSource_i) $$

<a id="indicators_formulas_resource_128"></a>

### indicators_formulas_resource_128

```yaml
reference_id: indicators_formulas_resource_128
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ SAR_{i} = SAR_{i-1} + AF \times (EP - SAR_{i-1}) $$

<a id="indicators_formulas_resource_129"></a>

### indicators_formulas_resource_129

```yaml
reference_id: indicators_formulas_resource_129
kind: formula
status: historical_sample_variant_see_indicators_formulas_resource_164
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \sigma = \sqrt{\frac{\sum (Close - \text{Avg})^2}{Period - 1}} $$

<a id="indicators_formulas_resource_130"></a>

### indicators_formulas_resource_130

```yaml
reference_id: indicators_formulas_resource_130
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{Illiq}_t = \begin{cases} \frac{|P_t / P_{t-1} - 1|}{\text{Volume}_t} & (\text{Volume}_t > 0 \land P_t > 0 \land P_{t-1} > 0) \\ \text{null} & (\text{otherwise, excluded from mean}) \end{cases} $$
$$ \text{Output}_t = \begin{cases} \frac{1}{|V_t|} \sum_{j \in V_t} \text{Illiq}_j & (|V_t| > 0,\; V_t = \{j \in [t-\text{Period}+1, t] \mid \text{Illiq}_j \ne \text{null}\}) \\ \text{null} & (|V_t| = 0) \end{cases} \quad (\text{unit: rate of change per 1 share}) $$

<a id="indicators_formulas_resource_131"></a>

### indicators_formulas_resource_131

```yaml
reference_id: indicators_formulas_resource_131
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ VWAP = \frac{\sum (\text{Typical Price} \times \text{Volume})}{\sum \text{Volume}} $$

<a id="indicators_formulas_resource_132"></a>

### indicators_formulas_resource_132

```yaml
reference_id: indicators_formulas_resource_132
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ CMF = \frac{\sum_{i=1}^{n} \text{MF Volume}}{\sum_{i=1}^{n} \text{Volume}} $$

<a id="indicators_formulas_resource_133"></a>

### indicators_formulas_resource_133

```yaml
reference_id: indicators_formulas_resource_133
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ NVI = NVI_{prev} + NVI_{prev} \times \frac{Close - Close_{prev}}{Close_{prev}} $$

<a id="indicators_formulas_resource_134"></a>

### indicators_formulas_resource_134

```yaml
reference_id: indicators_formulas_resource_134
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ PVT = PVT_{prev} + Volume \times \frac{Close - Close_{prev}}{Close_{prev}} $$

<a id="indicators_formulas_resource_135"></a>

### indicators_formulas_resource_135

```yaml
reference_id: indicators_formulas_resource_135
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ PVI = PVI_{prev} + PVI_{prev} \times \frac{Close - Close_{prev}}{Close_{prev}} $$

<a id="indicators_formulas_resource_136"></a>

### indicators_formulas_resource_136

```yaml
reference_id: indicators_formulas_resource_136
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ VWAP = \frac{\sum (Price_{typ} \times Volume)}{\sum Volume} $$

<a id="indicators_formulas_resource_137"></a>

### indicators_formulas_resource_137

```yaml
reference_id: indicators_formulas_resource_137
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ VIX = \frac{\text{Highest}(Close, N) - Low}{\text{Highest}(Close, N)} \times 100 $$

<a id="indicators_formulas_resource_138"></a>

### indicators_formulas_resource_138

```yaml
reference_id: indicators_formulas_resource_138
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \sigma^2 = \sigma^2_{overnight} + k \cdot \sigma^2_{open-close} + (1-k) \cdot \sigma^2_{RS} $$

<a id="indicators_formulas_resource_139"></a>

### indicators_formulas_resource_139

```yaml
reference_id: indicators_formulas_resource_139
kind: code_example
source: "docs/indicators_formulas.md"
source_section: "Data Structure"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```csharp
public interface IIndicator
{
    string Name { get; }           // display name
    Color Color { get; }           // color
    double Thickness { get; }      // line thickness
    List<decimal?> Values { get; } // calculation result
    bool IsOverlay { get; }        // whether it is overlaid on the main chart
    void Calculate(IEnumerable<CandleData> candles); // run the calculation
}
```

<a id="indicators_formulas_resource_140"></a>

### indicators_formulas_resource_140

```yaml
reference_id: indicators_formulas_resource_140
kind: code_example
source: "docs/indicators_formulas.md"
source_section: "Unit Test Examples"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```csharp
[Fact]
public void SMA_Period3_ReturnsCorrectValues()
{
    // Arrange
    var candles = new List<CandleData>
    {
        new CandleData { Close = 10 },
        new CandleData { Close = 20 },
        new CandleData { Close = 30 },
        new CandleData { Close = 40 },
        new CandleData { Close = 50 }
    };
    var sma = new SmaIndicator(period: 3, color: Colors.Blue);

    // Act
    sma.Calculate(candles);

    // Assert
    Assert.Equal(new decimal?[] { null, null, 20, 30, 40 }, sma.Values);
}
```

<a id="indicators_formulas_resource_141"></a>

### indicators_formulas_resource_141

```yaml
reference_id: indicators_formulas_resource_141
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
SAR[t] = SAR[t-1] + AF * (EP - SAR[t-1])
```

<a id="indicators_formulas_resource_142"></a>

### indicators_formulas_resource_142

```yaml
reference_id: indicators_formulas_resource_142
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
1. MA = simple moving average (SMA) over the past N periods
2. Shift period looking back = N / 2 + 1
3. DPO = close (Close) of the current day - MA from (N/2 + 1) days ago
```

<a id="indicators_formulas_resource_143"></a>

### indicators_formulas_resource_143

```yaml
reference_id: indicators_formulas_resource_143
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Numerator = (Close - Open) + 2*(Close_1 - Open_1) + 2*(Close_2 - Open_2) + (Close_3 - Open_3) / 6
Denominator = (High - Low) + 2*(High_1 - Low_1) + 2*(High_2 - Low_2) + (High_3 - Low_3) / 6
RVI = SMA(Numerator, Period) / SMA(Denominator, Period)
Signal = (RVI + 2*RVI_1 + 2*RVI_2 + RVI_3) / 6
```

<a id="indicators_formulas_resource_144"></a>

### indicators_formulas_resource_144

```yaml
reference_id: indicators_formulas_resource_144
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Volume = Candle.Volume
```

<a id="indicators_formulas_resource_145"></a>

### indicators_formulas_resource_145

```yaml
reference_id: indicators_formulas_resource_145
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
TP = (High + Low + Close) / 3   (Typical Price)
VWAP = Cumulative(TP * Volume) / Cumulative(Volume)
Cumulative = the sums since the last reset (ResetPeriod; Cumulative mode = since the first bar); a bar with a null price adds to neither sum
Band = VWAP +/- StdDevMultiplier * sqrt(max(0, Sum(V * (P - VWAP)^2) / Sum(V)))   (only while ShowBands is on)
```

<a id="indicators_formulas_resource_146"></a>

### indicators_formulas_resource_146

```yaml
reference_id: indicators_formulas_resource_146
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
RateOfChange = (Close - PrevClose) / PrevClose
VPT = PrevVPT + Volume * RateOfChange
```

<a id="indicators_formulas_resource_147"></a>

### indicators_formulas_resource_147

```yaml
reference_id: indicators_formulas_resource_147
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
σ²[t] = ω + α × ε²[t-1] + β × σ²[t-1]
```

<a id="indicators_formulas_resource_148"></a>

### indicators_formulas_resource_148

```yaml
reference_id: indicators_formulas_resource_148
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
ln(σ²[t]) = ω + α(|ε[t-1]|/σ[t-1] - √(2/π)) + γ(ε[t-1]/σ[t-1]) + β ln(σ²[t-1])
```

<a id="indicators_formulas_resource_149"></a>

### indicators_formulas_resource_149

```yaml
reference_id: indicators_formulas_resource_149
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
Trace statistic = -T × Σ ln(1 - λᵢ)
```

<a id="indicators_formulas_resource_150"></a>

### indicators_formulas_resource_150

```yaml
reference_id: indicators_formulas_resource_150
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\gamma_k = \frac{1}{N} \sum_{\tau=0}^{N-1-k} \tilde{Y}_\tau \tilde{Y}_{\tau+k} \quad (k \ge 0)$$

<a id="indicators_formulas_resource_151"></a>

### indicators_formulas_resource_151

```yaml
reference_id: indicators_formulas_resource_151
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\hat{Y}_{N} = \mu + \sum_{i=1}^p \phi_i \tilde{Y}_{N-i} + \sum_{j=1}^q \theta_j \hat{\varepsilon}_{N-j}$$

<a id="indicators_formulas_resource_152"></a>

### indicators_formulas_resource_152

```yaml
reference_id: indicators_formulas_resource_152
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```
d(i, j) = (x_i - y_j)^2
D(i, j) = d(i, j) + min(D(i-1, j-1), D(i-1, j), D(i, j-1))    (D(1, 1) = d(1, 1), +∞ outside the range)
DTW distance = sqrt(D(M, N))
```

<a id="indicators_formulas_resource_153"></a>

### indicators_formulas_resource_153

```yaml
reference_id: indicators_formulas_resource_153
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$
\bar{u} = \frac{1}{W} \sum_{j=0}^{W-1} u_j, \quad \bar{v} = \frac{1}{W} \sum_{j=0}^{W-1} v_j
$$

<a id="indicators_formulas_resource_154"></a>

### indicators_formulas_resource_154

```yaml
reference_id: indicators_formulas_resource_154
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$
R_t(k) = \frac{\sum_{j=0}^{W-1} (u_j - \bar{u})(v_j - \bar{v})}{\sqrt{\sum_{j=0}^{W-1} (u_j - \bar{u})^2 \cdot \sum_{j=0}^{W-1} (v_j - \bar{v})^2}}
$$

<a id="indicators_formulas_resource_155"></a>

### indicators_formulas_resource_155

```yaml
reference_id: indicators_formulas_resource_155
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$
C_t = \{ k \mid R(k) > R(k-1) \land R(k) \ge R(k+1) \land R(k) \ge \text{Threshold} \land (R(k) - \max(R(k-1), R(k+1))) \ge \text{MinProminence} \}
$$

<a id="indicators_formulas_resource_156"></a>

### indicators_formulas_resource_156

```yaml
reference_id: indicators_formulas_resource_156
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$
\delta = \operatorname{Clamp}\left(\frac{R(k^*+1) - R(k^*-1)}{2(2R(k^*) - R(k^*-1) - R(k^*+1))}, -0.5, 0.5\right)
$$

<a id="indicators_formulas_resource_157"></a>

### indicators_formulas_resource_157

```yaml
reference_id: indicators_formulas_resource_157
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$
k_{\text{continuous}}^* = k_t^* + \delta
$$

<a id="indicators_formulas_resource_158"></a>

### indicators_formulas_resource_158

```yaml
reference_id: indicators_formulas_resource_158
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$
S_t = \alpha \cdot k_{\text{continuous}}^* + (1 - \alpha) S_{t-1}, \quad \alpha = \frac{2}{\text{SmoothingPeriod} + 1}
$$

<a id="indicators_formulas_resource_159"></a>

### indicators_formulas_resource_159

```yaml
reference_id: indicators_formulas_resource_159
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \text{Range} = \max_{j=0}^{N-1}(C_{t-j}) - \min_{j=0}^{N-1}(C_{t-j}) $$

<a id="indicators_formulas_resource_160"></a>

### indicators_formulas_resource_160

```yaml
reference_id: indicators_formulas_resource_160
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \Delta x = \frac{1}{N - 1} $$

<a id="indicators_formulas_resource_161"></a>

### indicators_formulas_resource_161

```yaml
reference_id: indicators_formulas_resource_161
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ L = \sum_{k=0}^{N-2} \sqrt{(\Delta x)^2 + \left(\frac{C_{t-k} - C_{t-k-1}}{\text{Range}}\right)^2} $$

<a id="indicators_formulas_resource_162"></a>

### indicators_formulas_resource_162

```yaml
reference_id: indicators_formulas_resource_162
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ L = 1.0 \quad (\Delta y = 0) $$

<a id="indicators_formulas_resource_163"></a>

### indicators_formulas_resource_163

```yaml
reference_id: indicators_formulas_resource_163
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ D = \operatorname{Clamp}\left(1.0 + \frac{\ln(L) + \ln(2)}{\ln(2 \times (N - 1))}, 1.0, 2.0\right) $$

<a id="indicators_formulas_resource_164"></a>

### indicators_formulas_resource_164

```yaml
reference_id: indicators_formulas_resource_164
kind: formula
source: "docs/indicators_formulas.md"
source_section: "Formulas"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ \mu[i] = \frac{1}{n} \sum_{j=0}^{n-1} P_{i-j}, \qquad \sigma_{\mathrm{pop}}[i] = \sqrt{\frac{1}{n} \sum_{j=0}^{n-1} \left(P_{i-j} - \mu[i]\right)^2}, \qquad \sigma_{\mathrm{sample}}[i] = \sqrt{\frac{1}{n-1} \sum_{j=0}^{n-1} \left(P_{i-j} - \mu[i]\right)^2}, \qquad n = \mathrm{Period} $$

<a id="sa_debug_logging_spec_resource_001"></a>

### sa_debug_logging_spec_resource_001

```yaml
reference_id: sa_debug_logging_spec_resource_001
kind: code_example
source: "docs/ja/SA_DEBUG_LOGGING_SPEC.md"
source_section: "6. Implementation Examples"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```csharp
// Structured Logging (passing objects directly)
_logger.LogInformation("Stock {Ticker} data loaded in {Elapsed}ms", ticker, stopwatch.ElapsedMilliseconds);

// Hot Path Debug Logging
#if DEBUG
    if (_enableVerboseTrace)
    {
        _logger.LogTrace("Rendering segment index: {Index}", currentIndex);
    }
#endif
```

<a id="api_specification_resource_001"></a>

### api_specification_resource_001

```yaml
reference_id: api_specification_resource_001
kind: code_example
source: "docs/API_SPECIFICATION.md"
source_section: "Core Interface Contract"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```csharp
public interface ICoreIndicator
{
    string Name { get; }
    IReadOnlyList<decimal?> Values { get; }
    IIndicatorResult Calculate(IReadOnlyList<CoreCandleData> candles);
    Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context);
}
```

<a id="api_specification_resource_002"></a>

### api_specification_resource_002

```yaml
reference_id: api_specification_resource_002
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "SMA (Simple Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{SMA}[i] = \frac{1}{\text{Period}} \sum_{k=0}^{\text{Period}-1} \text{Price}[i-k]$$

<a id="api_specification_resource_003"></a>

### api_specification_resource_003

```yaml
reference_id: api_specification_resource_003
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "EMA (Exponential Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\alpha = \frac{2}{\text{Period} + 1}$$

<a id="api_specification_resource_004"></a>

### api_specification_resource_004

```yaml
reference_id: api_specification_resource_004
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "EMA (Exponential Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{EMA}[0] = \text{Price}[0]$$

<a id="api_specification_resource_005"></a>

### api_specification_resource_005

```yaml
reference_id: api_specification_resource_005
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "EMA (Exponential Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{EMA}[i] = \alpha \times \text{Price}[i] + (1 - \alpha) \times \text{EMA}[i-1]$$

<a id="api_specification_resource_006"></a>

### api_specification_resource_006

```yaml
reference_id: api_specification_resource_006
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "DEMA (Double Exponential Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{EMA}_1 = \text{EMA}(\text{Price}, \text{Period})$$

<a id="api_specification_resource_007"></a>

### api_specification_resource_007

```yaml
reference_id: api_specification_resource_007
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "DEMA (Double Exponential Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{EMA}_2 = \text{EMA}(\text{EMA}_1, \text{Period})$$

<a id="api_specification_resource_008"></a>

### api_specification_resource_008

```yaml
reference_id: api_specification_resource_008
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "DEMA (Double Exponential Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{DEMA} = 2 \times \text{EMA}_1 - \text{EMA}_2$$

<a id="api_specification_resource_009"></a>

### api_specification_resource_009

```yaml
reference_id: api_specification_resource_009
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "TEMA (Triple Exponential Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{EMA}_1 = \text{EMA}(\text{Price}, \text{Period})$$

<a id="api_specification_resource_010"></a>

### api_specification_resource_010

```yaml
reference_id: api_specification_resource_010
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "TEMA (Triple Exponential Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{EMA}_2 = \text{EMA}(\text{EMA}_1, \text{Period})$$

<a id="api_specification_resource_011"></a>

### api_specification_resource_011

```yaml
reference_id: api_specification_resource_011
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "TEMA (Triple Exponential Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{EMA}_3 = \text{EMA}(\text{EMA}_2, \text{Period})$$

<a id="api_specification_resource_012"></a>

### api_specification_resource_012

```yaml
reference_id: api_specification_resource_012
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "TEMA (Triple Exponential Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{TEMA} = 3 \times \text{EMA}_1 - 3 \times \text{EMA}_2 + \text{EMA}_3$$

<a id="api_specification_resource_013"></a>

### api_specification_resource_013

```yaml
reference_id: api_specification_resource_013
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "KAMA (Kaufman Adaptive Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$FastSC = \frac{2}{Fast + 1}, \quad SlowSC = \frac{2}{Slow + 1}$$

<a id="api_specification_resource_014"></a>

### api_specification_resource_014

```yaml
reference_id: api_specification_resource_014
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "KAMA (Kaufman Adaptive Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\Delta P_t = |P_t - P_{t-Period}|, \quad Volatility_t = \sum_{j=0}^{Period-1} |P_{t-j} - P_{t-j-1}|$$

<a id="api_specification_resource_015"></a>

### api_specification_resource_015

```yaml
reference_id: api_specification_resource_015
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "KAMA (Kaufman Adaptive Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ER_t = \begin{cases} \min\left(1.0, \frac{\Delta P_t}{Volatility_t}\right) & (Volatility_t > 0) \\ 0 & (Volatility_t = 0) \end{cases}$$

<a id="api_specification_resource_016"></a>

### api_specification_resource_016

```yaml
reference_id: api_specification_resource_016
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "KAMA (Kaufman Adaptive Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$SC_t = \left[ ER_t \times (FastSC - SlowSC) + SlowSC \right]^2$$

<a id="api_specification_resource_017"></a>

### api_specification_resource_017

```yaml
reference_id: api_specification_resource_017
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "KAMA (Kaufman Adaptive Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$KAMA_{t} = KAMA_{t-1} + SC_t \times (P_t - KAMA_{t-1})$$

<a id="api_specification_resource_018"></a>

### api_specification_resource_018

```yaml
reference_id: api_specification_resource_018
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "AMA (Adaptive Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$FastSC = \frac{2}{Fast + 1}, \quad SlowSC = \frac{2}{Slow + 1}$$

<a id="api_specification_resource_019"></a>

### api_specification_resource_019

```yaml
reference_id: api_specification_resource_019
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "AMA (Adaptive Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\Delta P_t = |P_t - P_{t-Period}|, \quad Volatility_t = \sum_{j=0}^{Period-1} |P_{t-j} - P_{t-j-1}|$$

<a id="api_specification_resource_020"></a>

### api_specification_resource_020

```yaml
reference_id: api_specification_resource_020
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "AMA (Adaptive Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ER_t = \begin{cases} \min\left(1.0, \frac{\Delta P_t}{Volatility_t}\right) & (Volatility_t > 10^{-12}) \\ 0 & (Volatility_t \le 10^{-12}) \end{cases}$$

<a id="api_specification_resource_021"></a>

### api_specification_resource_021

```yaml
reference_id: api_specification_resource_021
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "AMA (Adaptive Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$SC_t = \left[ ER_t \times (FastSC - SlowSC) + SlowSC \right]^2$$

<a id="api_specification_resource_022"></a>

### api_specification_resource_022

```yaml
reference_id: api_specification_resource_022
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "AMA (Adaptive Moving Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$AMA_{t} = AMA_{t-1} + SC_t \times (P_t - AMA_{t-1})$$

<a id="api_specification_resource_023"></a>

### api_specification_resource_023

```yaml
reference_id: api_specification_resource_023
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "VIDYA (Variable Index Dynamic Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$VIDYA_{M-1} = \frac{1}{M} \sum_{k=0}^{M-1} P_k \quad (\text{internal seed, emits null})$$

<a id="api_specification_resource_024"></a>

### api_specification_resource_024

```yaml
reference_id: api_specification_resource_024
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "VIDYA (Variable Index Dynamic Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$VIDYA_t = \alpha_t P_t + (1 - \alpha_t) VIDYA_{t-1} \quad (t \ge M)$$

<a id="api_specification_resource_025"></a>

### api_specification_resource_025

```yaml
reference_id: api_specification_resource_025
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "VIDYA (Variable Index Dynamic Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$D_t = P_t - P_{t-1}, \quad Up_t = \max(D_t, 0), \quad Dn_t = \max(-D_t, 0) \quad (t \ge 1)$$

<a id="api_specification_resource_026"></a>

### api_specification_resource_026

```yaml
reference_id: api_specification_resource_026
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "VIDYA (Variable Index Dynamic Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$UpSum_t = \sum_{k=0}^{M-1} Up_{t-k}, \quad DnSum_t = \sum_{k=0}^{M-1} Dn_{t-k}$$

<a id="api_specification_resource_027"></a>

### api_specification_resource_027

```yaml
reference_id: api_specification_resource_027
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "VIDYA (Variable Index Dynamic Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$CMO_t = \begin{cases} \frac{UpSum_t - DnSum_t}{UpSum_t + DnSum_t} & (UpSum_t + DnSum_t > 0) \\ 0 & (UpSum_t + DnSum_t = 0) \end{cases}$$

<a id="api_specification_resource_028"></a>

### api_specification_resource_028

```yaml
reference_id: api_specification_resource_028
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "VIDYA (Variable Index Dynamic Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$K = \frac{2}{N + 1}, \quad \alpha_t = K \times |CMO_t| \quad (0.0 \le \alpha_t \le K \le 1.0)$$

<a id="api_specification_resource_029"></a>

### api_specification_resource_029

```yaml
reference_id: api_specification_resource_029
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "VIDYA (Variable Index Dynamic Average)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$VIDYA_t = \alpha_t \times P_t + (1 - \alpha_t) \times VIDYA_{t-1} \quad (t \ge M)$$

<a id="api_specification_resource_030"></a>

### api_specification_resource_030

```yaml
reference_id: api_specification_resource_030
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Rolling VWAP (Rolling Volume Weighted Average Price)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{Rolling VWAP}_t = \frac{\sum_{i=0}^{N-1} (P_{t-i} \times V_{t-i})}{\sum_{i=0}^{N-1} V_{t-i}} \quad (t \ge N - 1)$$

<a id="api_specification_resource_031"></a>

### api_specification_resource_031

```yaml
reference_id: api_specification_resource_031
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Rolling VWAP (Rolling Volume Weighted Average Price)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$P_{Typical} = \frac{\text{High} + \text{Low} + \text{Close}}{3}$$

<a id="api_specification_resource_032"></a>

### api_specification_resource_032

```yaml
reference_id: api_specification_resource_032
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "RSI (Relative Strength Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{Gain}[i] = \max(\text{Price}[i] - \text{Price}[i-1], 0)$$

<a id="api_specification_resource_033"></a>

### api_specification_resource_033

```yaml
reference_id: api_specification_resource_033
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "RSI (Relative Strength Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{Loss}[i] = \max(\text{Price}[i-1] - \text{Price}[i], 0)$$

<a id="api_specification_resource_034"></a>

### api_specification_resource_034

```yaml
reference_id: api_specification_resource_034
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "RSI (Relative Strength Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{AvgGain} = \text{SMA}(\text{Gain}, \text{Period}), \quad \text{AvgLoss} = \text{SMA}(\text{Loss}, \text{Period})$$

<a id="api_specification_resource_035"></a>

### api_specification_resource_035

```yaml
reference_id: api_specification_resource_035
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "RSI (Relative Strength Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{RS} = \frac{\text{AvgGain}}{\text{AvgLoss}}, \quad \text{RSI} = 100 - \frac{100}{1 + \text{RS}}$$

<a id="api_specification_resource_036"></a>

### api_specification_resource_036

```yaml
reference_id: api_specification_resource_036
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "MACD (Moving Average Convergence Divergence)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{MACD} = \text{EMA}(\text{Price}, \text{FastPeriod}) - \text{EMA}(\text{Price}, \text{SlowPeriod})$$

<a id="api_specification_resource_037"></a>

### api_specification_resource_037

```yaml
reference_id: api_specification_resource_037
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "MACD (Moving Average Convergence Divergence)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{Signal} = \text{EMA}(\text{MACD}, \text{SignalPeriod})$$

<a id="api_specification_resource_038"></a>

### api_specification_resource_038

```yaml
reference_id: api_specification_resource_038
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "MACD (Moving Average Convergence Divergence)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{Histogram} = \text{MACD} - \text{Signal}$$

<a id="api_specification_resource_039"></a>

### api_specification_resource_039

```yaml
reference_id: api_specification_resource_039
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Stochastic Oscillator"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\%K = \frac{\text{Close} - \min(\text{Low}_{K})}{\max(\text{High}_{K}) - \min(\text{Low}_{K})} \times 100$$

<a id="api_specification_resource_040"></a>

### api_specification_resource_040

```yaml
reference_id: api_specification_resource_040
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Stochastic Oscillator"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\%D = \text{SMA}(\%K, \text{DPeriod})$$

<a id="api_specification_resource_041"></a>

### api_specification_resource_041

```yaml
reference_id: api_specification_resource_041
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "DPO (Detrended Price Oscillator)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{DPO} = \text{Close} - \text{SMA}\left(\text{Close}, \text{Period}\right)\left[\frac{\text{Period}}{2} + 1 \text{ bars ago}\right]$$

<a id="api_specification_resource_042"></a>

### api_specification_resource_042

```yaml
reference_id: api_specification_resource_042
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "RVI (Relative Vigor Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{Num} = (\text{Close} - \text{Open}) + 2(\text{Close}_{-1} - \text{Open}_{-1}) + 2(\text{Close}_{-2} - \text{Open}_{-2}) + (\text{Close}_{-3} - \text{Open}_{-3})$$

<a id="api_specification_resource_043"></a>

### api_specification_resource_043

```yaml
reference_id: api_specification_resource_043
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "RVI (Relative Vigor Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{Den} = (\text{High} - \text{Low}) + 2(\text{High}_{-1} - \text{Low}_{-1}) + 2(\text{High}_{-2} - \text{Low}_{-2}) + (\text{High}_{-3} - \text{Low}_{-3})$$

<a id="api_specification_resource_044"></a>

### api_specification_resource_044

```yaml
reference_id: api_specification_resource_044
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "RVI (Relative Vigor Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{RVI} = \frac{\text{SMA}(\text{Num}/6, \text{Period})}{\text{SMA}(\text{Den}/6, \text{Period})}$$

<a id="api_specification_resource_045"></a>

### api_specification_resource_045

```yaml
reference_id: api_specification_resource_045
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Autocorrelation (Rolling Pearson Autocorrelation)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$R_t(k) = \frac{\sum_{j=0}^{W-1} (u_j - \bar{u})(v_j - \bar{v})}{\sqrt{\sum_{j=0}^{W-1} (u_j - \bar{u})^2 \cdot \sum_{j=0}^{W-1} (v_j - \bar{v})^2}}$$

<a id="api_specification_resource_046"></a>

### api_specification_resource_046

```yaml
reference_id: api_specification_resource_046
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "ER (Efficiency Ratio / Kaufman Efficiency Ratio)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\Delta P_t = |P_t - P_{t-Period}|, \quad Volatility_t = \sum_{j=0}^{Period-1} |P_{t-j} - P_{t-j-1}|$$

<a id="api_specification_resource_047"></a>

### api_specification_resource_047

```yaml
reference_id: api_specification_resource_047
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "ER (Efficiency Ratio / Kaufman Efficiency Ratio)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$ER_t = \begin{cases} \text{Clamp}\left(\frac{\Delta P_t}{Volatility_t}, 0.0, 1.0\right) & (Volatility_t > 0) \\ 0.0 & (Volatility_t = 0) \end{cases} \quad (t \ge Period)$$

<a id="api_specification_resource_048"></a>

### api_specification_resource_048

```yaml
reference_id: api_specification_resource_048
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "ADX (Average Directional Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

[Use the DMI true-range definition, including the zero-based first bar](#indicators_formulas_resource_087). It applies to the DMI input of ADX and ADXR, not to ATR's previous-close initialization.

<a id="api_specification_resource_049"></a>

### api_specification_resource_049

```yaml
reference_id: api_specification_resource_049
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "ADX (Average Directional Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

Let $P\ge1$ be the period. At zero-based bar 0 both directional movements are zero. For $i>0$, the raw moves are $u_i=H_i-H_{i-1}$ and $d_i=L_{i-1}-L_i$. Use $+DM_i=u_i$ only if $u_i>d_i$ and $u_i>0$, otherwise zero. Use $-DM_i=d_i$ only if $d_i>u_i$ and $d_i>0$, otherwise zero. A tie sets both to zero.

For each input $x$ in $\{TR,+DM,-DM\}$, DMI stores Wilder's **smoothed sum** $S^x$:

$$
S^x_{P-1}=\sum_{k=0}^{P-1}x_k,\qquad
S^x_i=S^x_{i-1}-\frac{S^x_{i-1}}{P}+x_i\quad(i\ge P).
$$

In exact arithmetic the separately scaled mean $M^x_i=S^x_i/P$ has seed $M^x_{P-1}=\frac{1}{P}\sum_{k=0}^{P-1} x_k$ and recurrence $M^x_i=((P-1)M^x_{i-1}+x_i)/P$. This is not the update for the stored sum and does not imply identical intermediate decimal roundoff.

When $S^{TR}_i>0$, the two directional indicators are

$$
PDI_i=\frac{S^{+DM}_i}{S^{TR}_i}\times100,\qquad
MDI_i=\frac{S^{-DM}_i}{S^{TR}_i}\times100.
$$

Both are zero when $S^{TR}_i\le0$. TR and directional moves (and their smoothed sums) use price units; DI is a dimensionless ratio on the 100-point scale.

The first DI and DX values are at index $P-1$ (index 0 for $P=1$), and earlier positions are null. The DMI helper returns empty lists for null or empty candles and input-length null lists for a nonpositive period or fewer than $P$ bars. Decimal arithmetic overflow propagates from the helper; it neither saturates nor recovers.

<a id="api_specification_resource_050"></a>

### api_specification_resource_050

```yaml
reference_id: api_specification_resource_050
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "ADX (Average Directional Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

Write $D_i=PDI_i+MDI_i$. If $D_i>0$, $DX_i=(|PDI_i-MDI_i|/D_i)\times100$; otherwise DX is zero. DX and ADX are dimensionless, on the same 100-point scale as DI; ADX measures strength, not direction.

ADX uses Wilder's mean recursion. The initial ADX value is the simple mean of exactly $P$ consecutive DX values:

$$
ADX_{2P-2}=\frac{1}{P}\sum_{k=P-1}^{2P-2}DX_k,\qquad
ADX_i=\frac{(P-1)ADX_{i-1}+DX_i}{P}\quad(i>2P-2).
$$

Indices before $2P-2$ are null. For $P=1$, the same rule places the seed at index 0 and each defined later ADX equals its DX. The ADX helper returns an empty list for null DX, and input-length nulls for a nonpositive period or fewer than $2P-1$ DX entries. A null anywhere in the seed window leaves the seed and remaining tail null. A null after the seed makes that position and the remaining tail null; there is no restart. Decimal arithmetic overflow propagates from the helper without clamping or recovery.

<a id="api_specification_resource_051"></a>

### api_specification_resource_051

```yaml
reference_id: api_specification_resource_051
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Aroon"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{AroonUp} = \frac{\text{Period} - \text{BarsSinceHighestHigh}}{\text{Period}} \times 100$$

<a id="api_specification_resource_052"></a>

### api_specification_resource_052

```yaml
reference_id: api_specification_resource_052
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Aroon"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{AroonDown} = \frac{\text{Period} - \text{BarsSinceLowestLow}}{\text{Period}} \times 100$$

<a id="api_specification_resource_053"></a>

### api_specification_resource_053

```yaml
reference_id: api_specification_resource_053
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Parabolic SAR"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{SAR}_{t} = \text{SAR}_{t-1} + \text{AF} \times (\text{EP} - \text{SAR}_{t-1})$$

<a id="api_specification_resource_054"></a>

### api_specification_resource_054

```yaml
reference_id: api_specification_resource_054
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Bollinger Bands"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{MiddleBand} = \text{SMA}(\text{Price}, \text{Period})$$

<a id="api_specification_resource_055"></a>

### api_specification_resource_055

```yaml
reference_id: api_specification_resource_055
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Bollinger Bands"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\sigma = \text{StdDev}(\text{Price}, \text{Period})$$

<a id="api_specification_resource_056"></a>

### api_specification_resource_056

```yaml
reference_id: api_specification_resource_056
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Bollinger Bands"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{UpperBand} = \text{MiddleBand} + (\sigma \times \text{Deviation})$$

<a id="api_specification_resource_057"></a>

### api_specification_resource_057

```yaml
reference_id: api_specification_resource_057
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Bollinger Bands"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{LowerBand} = \text{MiddleBand} - (\sigma \times \text{Deviation})$$

<a id="api_specification_resource_058"></a>

### api_specification_resource_058

```yaml
reference_id: api_specification_resource_058
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "ATR (Average True Range)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{TR} = \max(\text{High} - \text{Low}, |\text{High} - \text{Close}_{-1}|, |\text{Low} - \text{Close}_{-1}|)$$

<a id="api_specification_resource_059"></a>

### api_specification_resource_059

```yaml
reference_id: api_specification_resource_059
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "ATR (Average True Range)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{ATR} = \text{WilderSmoothing}(\text{TR}, \text{Period})$$

<a id="api_specification_resource_060"></a>

### api_specification_resource_060

```yaml
reference_id: api_specification_resource_060
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "True High"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{TrueHigh}[0] = \text{High}[0]$$

<a id="api_specification_resource_061"></a>

### api_specification_resource_061

```yaml
reference_id: api_specification_resource_061
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "True High"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{TrueHigh}[i] = \max(\text{High}[i], \text{Close}[i-1]) \quad (i \ge 1)$$

<a id="api_specification_resource_062"></a>

### api_specification_resource_062

```yaml
reference_id: api_specification_resource_062
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "True Low"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{TrueLow}[0] = \text{Low}[0]$$

<a id="api_specification_resource_063"></a>

### api_specification_resource_063

```yaml
reference_id: api_specification_resource_063
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "True Low"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{TrueLow}[i] = \min(\text{Low}[i], \text{Close}[i-1]) \quad (i \ge 1)$$

<a id="api_specification_resource_064"></a>

### api_specification_resource_064

```yaml
reference_id: api_specification_resource_064
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "True Range"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{TrueRange}[0] = \text{High}[0] - \text{Low}[0]$$

<a id="api_specification_resource_065"></a>

### api_specification_resource_065

```yaml
reference_id: api_specification_resource_065
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "True Range"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{TrueRange}[i] = \text{TrueHigh}[i] - \text{TrueLow}[i] \quad (i \ge 1)$$

<a id="api_specification_resource_066"></a>

### api_specification_resource_066

```yaml
reference_id: api_specification_resource_066
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "VWAP (Volume Weighted Average Price)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{VWAP} = \frac{\sum (\text{Price} \times \text{Volume})}{\sum \text{Volume}}$$

<a id="api_specification_resource_067"></a>

### api_specification_resource_067

```yaml
reference_id: api_specification_resource_067
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "VPT (Volume Price Trend)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{VPT} = \text{PrevVPT} + \text{Volume} \times \frac{\text{Close} - \text{PrevClose}}{\text{PrevClose}}$$

<a id="api_specification_resource_068"></a>

### api_specification_resource_068

```yaml
reference_id: api_specification_resource_068
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "OBV (On-Balance Volume)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{OBV} = \begin{cases} \text{PrevOBV} + \text{Volume} & \text{if Close} > \text{PrevClose} \\ \text{PrevOBV} - \text{Volume} & \text{if Close} < \text{PrevClose} \\ \text{PrevOBV} & \text{if Close} = \text{PrevClose} \end{cases}$$

<a id="api_specification_resource_069"></a>

### api_specification_resource_069

```yaml
reference_id: api_specification_resource_069
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "ADL (Accumulation/Distribution Line)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{MFM} = \frac{(\text{Close} - \text{Low}) - (\text{High} - \text{Close})}{\text{High} - \text{Low}}$$

<a id="api_specification_resource_070"></a>

### api_specification_resource_070

```yaml
reference_id: api_specification_resource_070
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "ADL (Accumulation/Distribution Line)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{ADL} = \text{PrevADL} + (\text{MFM} \times \text{Volume})$$

<a id="api_specification_resource_071"></a>

### api_specification_resource_071

```yaml
reference_id: api_specification_resource_071
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "Rolling VWAP (Rolling Volume Weighted Average Price)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\text{Rolling VWAP}_t = \frac{\sum_{i=0}^{N-1} (P_{t-i} \times V_{t-i})}{\sum_{i=0}^{N-1} V_{t-i}} \quad (t \ge N - 1)$$

<a id="api_specification_resource_072"></a>

### api_specification_resource_072

```yaml
reference_id: api_specification_resource_072
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "GARCH(1,1)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$r_t = 100 \ln(\text{Price}_t / \text{Price}_{t-1}), \quad \epsilon_t = r_t - \mu$$

<a id="api_specification_resource_073"></a>

### api_specification_resource_073

```yaml
reference_id: api_specification_resource_073
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "GARCH(1,1)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\sigma_t^2 = \omega + \alpha \epsilon_{t-1}^2 + \beta \sigma_{t-1}^2$$

<a id="api_specification_resource_074"></a>

### api_specification_resource_074

```yaml
reference_id: api_specification_resource_074
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "FDI (Fractal Dimension Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$\Delta x = \frac{1}{N - 1}, \quad \text{Range} = \max_{k}(C_k) - \min_{k}(C_k)$$

<a id="api_specification_resource_075"></a>

### api_specification_resource_075

```yaml
reference_id: api_specification_resource_075
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "FDI (Fractal Dimension Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$L = \begin{cases} \sum_{k=1}^{N-1} \sqrt{(\Delta x)^2 + \left(\frac{C_k - C_{k-1}}{\text{Range}}\right)^2} & (\text{Range} > 0) \\ 1.0 & (\text{Range} = 0) \end{cases}$$

<a id="api_specification_resource_076"></a>

### api_specification_resource_076

```yaml
reference_id: api_specification_resource_076
kind: formula
source: "docs/API_SPECIFICATION.md"
source_section: "FDI (Fractal Dimension Index)"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

$$D = \operatorname{Clamp}\left(1.0 + \frac{\ln(L) + \ln(2)}{\ln(2(N - 1))}, 1.0, 2.0\right)$$

<a id="api_specification_resource_077"></a>

### api_specification_resource_077

```yaml
reference_id: api_specification_resource_077
kind: code_example
source: "docs/API_SPECIFICATION.md"
source_section: "Numerical Stability Guard Patterns"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```csharp
// Zero division protection
if (Math.Abs(denominator) < 1e-10)
{
    _values.Add(null);
    continue;
}

// NaN / Infinity guard
if (double.IsNaN(value) || double.IsInfinity(value))
{
    _values.Add(null);
}
```

<a id="api_specification_resource_078"></a>

### api_specification_resource_078

```yaml
reference_id: api_specification_resource_078
kind: code_example
source: "docs/API_SPECIFICATION.md"
source_section: "Request API"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```csharp
public void RequestRender(RenderReason reason);
public RenderReason ConsumeRenderReason();
```

<a id="api_specification_resource_079"></a>

### api_specification_resource_079

```yaml
reference_id: api_specification_resource_079
kind: code_example
source: "docs/API_SPECIFICATION.md"
source_section: "IDrawingCalculatedValuesProvider"
context: source_section_conditions_units_and_exceptions
content: preserved_verbatim
```

```csharp
public interface IDrawingCalculatedValuesProvider
{
    IReadOnlyList<DrawingCalculatedValue> GetCalculatedValues(DateTime timestamp, decimal? currentPrice = null);
}
```
