# `sa_project_price_path`

- **Mode**: Read-Only

## Contract & Constraints

Generates multi-step mathematical price projection trajectories (ARIMA, FFT, SSA, HMM, Kalman) with lower/upper bands (the projected value plus or minus confidenceMultiplier model standard deviations; a model-based band, not a statistical confidence interval of the price). These numbers are model outputs for research, not advice. Causal as of endDate: a projection is computed only from bars dated on or before endDate, so later bars never change it; when requested endDate exceeds the latest stored bar, the latest stored bar is intentionally used as asOfDate. Future dates of D1 are intentionally consecutive calendar days from asOfDate; for W1 and MN1 they are calendar period starts (Monday of each week, 1st of each month). With timeFrame W1 or MN1 the dates of the projected points are calendar period starts (the Monday of the ISO week, the 1st of the month), so that holidays of future periods do not change them. asOfDate is the label of the last stored bar, which is dated by the start of its period as well, so consecutive dates are exactly 7 days (W1) or one calendar month (MN1) apart. When isEmpty is true, reasonCode (`INSUFFICIENT_BARS` vs method MinSampleCount / arimaD, or `PROJECTION_UNAVAILABLE`) and reason are included; both are omitted when isEmpty is false. decimalPlaces (0 to 10, optional) rounds the written value, lower and upper of every point (away from zero at the midpoint); the projection and its bands are calculated unrounded.

Successful payloads always include diagnostics. isCausal=true. isWarmup uses the request-specific sample threshold; isDegenerate means no path or the defined method-specific degeneracy; isValid=!isWarmup&&!isDegenerate; isConverged requires validity and actual method completion. fallbackUsed marks actual substitute paths only. For ARIMA and FFT, flatness means population variance <= 1e-12 in squared price units. For SSA, the decomposition degeneracy rule is retained and warmup requires at least twice the requested embedding dimension. SSA stability is independent of convergence: legacy damping remains and is marked when used; bounded SSA refuses the whole forecast on the existing divergence guard, not merely when nuSquared >= 0.95. Kalman begins at offset 1, requires at least two bars and returns empty on arithmetic overflow. Additional method diagnostics are nullable when unavailable, and coefficients are never serialized.

SSA is bounded only when either mode is explicitly supplied (including its default) or requested L > 100. Legacy default/max lookback is the configured MaxCandlesPerRequest (factory 10000); bounded default/max is min(MaxCandlesPerRequest,2500). Explicit bounded lookback values above that limit or L > 256 are LIMIT_EXCEEDED before I/O. Only omitted bounded lookback with configured limit > 2500 probes 2501 target-frame bars; when the extra bar is present the oldest is excluded and truncated=true. Otherwise truncated=false. Bounded requests are heavy only when L>128 or resolved lookback>1000; explicit modes must not be null. Existing response byte and token limits apply to all methods without slicing.

**Validation order.** Direct calls and `sa_invoke_tool` first check the target schema (required fields, JSON types and enum strings). An invalid type or enum can therefore be reported before any range error. Once the arguments pass that check, bounded SSA checks symbol syntax before parsing the request. Among the competing fields, it checks supported timeframe, end date, lookback, horizon, then embedding dimension. For example, lookback 2501 with integer L=257 reports `LIMIT_EXCEEDED` on `lookbackBars` at the default profile; with L=3.5 it reports `INVALID_ARGUMENT` on `ssaEmbeddingDimension` instead. Bounded range failures do not read the ticker list or bars, even for a well-formed unregistered symbol. Explicit null modes are rejected when their checks are reached; null `horizonBars` and L use their defaults. Legacy requests keep symbol resolution before semantic ranges. A proxy reports the failing target parameter with the `arguments.` prefix.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbol` | `string` | Yes | - | Ticker symbol ('.' == '-', e.g. 7203-T). |
| `timeFrame` | `string` | Yes | enum: `["M1","M5","M15","M30","H1","H4","D1","W1","MN1"]` | Bar timeframe (D1, W1, MN1). |
| `endDate` | `string` | No | - | Inclusive end date (yyyy-MM-dd). |
| `lookbackBars` | `integer` | No | legacy default/max: configured limit (10000); bounded default/max: min(configured limit,2500); min: 1 | Stored bars loaded up to endDate. |
| `method` | `string` | Yes | enum: `["Arima","Fft","Ssa","Hmm","Kalman"]` | Extrapolation method. |
| `horizonBars` | `integer` | No | default: `20`, min: `1`, max: `100` | Forward bars to project (1..100). Default 20. |
| `confidenceMultiplier` | `number` | No | - | Band width in model std devs (0.0..5.0). Default 2.0. |
| `arimaP` | `integer` | No | default: `1`, min: `0`, max: `5` | ARIMA p order (0..5). Default 1. |
| `arimaD` | `integer` | No | default: `1`, min: `0`, max: `2` | ARIMA d differencing (0..2). Default 1. |
| `arimaQ` | `integer` | No | default: `1`, min: `0`, max: `5` | ARIMA q order (0..5). Default 1. |
| `fftHarmonics` | `integer` | No | default: `3`, min: `1`, max: `10` | FFT dominant harmonics (1..10). Default 3. |
| `ssaEmbeddingDimension` | `integer` | No | default: `20`, min: `2`, max: `256` | SSA lag dimension. Requested L>100 selects bounded SSA. |
| `ssaDetrendMode` | `string` | No | LeastSquaresLinear (default), EndpointLinear, None | Explicit presence selects bounded SSA. |
| `ssaForecastMode` | `string` | No | Recurrent (default), Vector | Explicit presence selects bounded SSA. |
| `kalmanProcessNoise` | `number` | No | decimal >= 0.00001; default 0.01 | Kalman process noise Q. |
| `kalmanMeasurementNoise` | `number` | No | decimal >= 0.00001; default 0.1 | Kalman measurement noise R. |
| `ssaNumComponents` | `integer` | No | default: `2`, min: `1`, max: `20` | SSA reconstructed components (1..20). Default 2. |
| `hmmStates` | `integer` | No | default: `2`, min: `2`, max: `3` | HMM state count (2..3). Default 2. |
| `allowUnregistered` | `boolean` | No | - | Allow unregistered symbol with stored bars. Default false. |
| `decimalPlaces` | `integer` | No | min: `0`, max: `10` | Round value/lower/upper (0..10, output only). Default: unrounded. |

## Output Schema (`outputSchema`)

```json
{"type":"object","properties":{"symbol":{"type":"string"},"timeFrame":{"type":"string"},"asOfDate":{"type":"string"},"method":{"type":"string"},"horizonBars":{"type":"integer"},"disclaimer":{"type":"string"},"isEmpty":{"type":"boolean"},"reasonCode":{"type":"string"},"reason":{"type":"string"},"projectedPath":{"type":"array","items":{"type":"object","properties":{"barOffset":{"type":"integer"},"date":{"type":"string"},"value":{"type":"number"},"lower":{"type":"number"},"upper":{"type":"number"}},"required":["barOffset","date","value"],"additionalProperties":false}},"diagnostics":{"type":"object","properties":{"isCausal":{"type":"boolean"},"isWarmup":{"type":"boolean"},"isDegenerate":{"type":"boolean"},"isValid":{"type":"boolean"},"isConverged":{"type":"boolean"},"fallbackUsed":{"type":"boolean"},"truncated":{"type":"boolean"},"sampleCount":{"type":"integer"},"effectiveRank":{"type":"integer"},"isStable":{"type":"boolean"},"terminalPosition":{"type":["number","null"]},"terminalVelocity":{"type":["number","null"]},"terminalGainPosition":{"type":["number","null"]},"terminalGainVelocity":{"type":["number","null"]},"innovationScale":{"type":["number","null"]},"positionVariance":{"type":["number","null"]},"velocityVariance":{"type":["number","null"]},"nuSquared":{"type":["number","null"]},"cumulativeVarianceRatio":{"type":["number","null"]},"residualStdDev":{"type":["number","null"]},"slope":{"type":["number","null"]},"intercept":{"type":["number","null"]}},"required":["isCausal","isWarmup","isDegenerate","isValid","isConverged","fallbackUsed","truncated"],"additionalProperties":false},"notes":{"type":"array","items":{"type":"string"}},"warnings":{"type":"array","items":{"type":"string"}}},"required":["symbol","timeFrame","asOfDate","method","horizonBars","disclaimer","isEmpty","projectedPath","diagnostics"],"additionalProperties":false}
```

## Example Call

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "method": "Arima",
  "horizonBars": 20
}
```

## Common Errors

- `INSUFFICIENT_MARKET_DATA`: Not enough stored bars or overlapping dates to compute the result.
- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `SYMBOL_NOT_FOUND`: Symbol has no stored market data (or is unregistered when allowUnregistered is false).

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/lookbackBars/description`: Default/max configured limit (10000); bounded SSA default/max min(configured limit,2500) when either mode is supplied or L>100.
- `/inputSchema/properties/horizonBars/description`: Forward bars to project (1..100). Default 20.
- `/inputSchema/properties/arimaP/description`: ARIMA p order (0..5). Default 1.
- `/inputSchema/properties/arimaD/description`: ARIMA d differencing (0..2). Default 1.
- `/inputSchema/properties/arimaQ/description`: ARIMA q order (0..5). Default 1.
- `/inputSchema/properties/fftHarmonics/description`: FFT dominant harmonics (1..10). Default 3.
- `/inputSchema/properties/ssaEmbeddingDimension/description`: SSA L (2..256 for bounded SSA); L>100 or either explicit mode selects bounded SSA. Default 20.
- `/inputSchema/properties/ssaNumComponents/description`: SSA reconstructed components (1..20). Default 2.
- `/inputSchema/properties/hmmStates/description`: HMM state count (2..3). Default 2.
- `/inputSchema/properties/decimalPlaces/description`: Round value/lower/upper (0..10, output only). Default: unrounded.
