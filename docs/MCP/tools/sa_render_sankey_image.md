# `sa_render_sankey_image`

- **Mode**: Read-Only (`IsHeavy: false`, `IsReadOnly: true`, `OutputSchemaJson: null`)
- **Toolset Profile**: `technical-extended`
- **Resource URI**: `stockanalyzer://docs/tools/sa_render_sankey_image`

## Contract & Constraints

Renders a headless SkiaSharp lossless PNG Sankey flow diagram (`RGBA8888`, `Premul`) from explicit `nodes` and `links` numeric input. Returns an inline MCP response with two content blocks on success: `content[0]` (structured JSON text, also sent as `structuredContent`) and `content[1]` (`{ "type": "image", "data": "<Base64 PNG>", "mimeType": "image/png" }`). Failures return `isError: true` with no image block.

### Graph & Numeric Rules (`SankeyConstants`)
- **DAG only**: Cycles and self-loops (`source == target`) return `INVALID_ARGUMENT`.
- **Node count**: `2..512`. Less than `2` returns `INVALID_ARGUMENT`; greater than `512` returns `LIMIT_EXCEEDED`.
- **Link count**: `1..4096`. Less than `1` returns `INVALID_ARGUMENT`; greater than `4096` returns `LIMIT_EXCEEDED`.
- **No isolated nodes**: Every node declared in `nodes` MUST appear as `source` or `target` of at least one effective link. Any unused node returns `INVALID_ARGUMENT` naming the first isolated `id`.
- **Exact `decimal` weights**: Every `links[].value` must satisfy `0 < value <= 1_000_000_000_000` (`1e12`) and be an integer multiple of `0.000001` (`1e-6`). All reported flow totals (`totalSourceFlow`, `totalSinkFlow`, `incoming`, `outgoing`, `capacity`, `balance`, `value`) preserve exact `decimal` JSON numbers (never routed through `double`).
- **Duplicate `(source, target)` links** (`duplicateLinkPolicy`):
  - `"reject"` (default): returns `INVALID_ARGUMENT` naming the first duplicate pair.
  - `"sum"`: merges duplicates in input order via `checked` `decimal` addition (re-validated against `MaxWeight`, else `LIMIT_EXCEEDED`), adopts the **first non-null `color`** (`acc.ColorHex ??= next.ColorHex`), and emits warning `DUPLICATE_LINKS_SUMMED`.
  - `"keep"`: retains parallel edges as distinct internal `edgeId`s.
- **Skip-link dummy routing**: Multi-layer skip links (`target.Layer - source.Layer > 1`) are automatically subdivided using hidden zero-width dummy nodes (`dummyNodeCount`). Dense internal IDs (`0..N-1`, `0..E-1`) prevent edge-ID overflow. If dummy expansion exceeds `MaxNodes`/`MaxEdges` (`BufferTooSmall`), returns `LIMIT_EXCEEDED` explicitly (never falls back to unrouted decomposition).
- **Flow balancing note**: Interior nodes do **not** have to satisfy `incoming == outgoing` (unbalanced nodes are allowed; `balance = incoming - outgoing` and `capacity = max(incoming, outgoing)` are reported accurately). For standard conservation diagrams, ensure each interior node's inflow equals its outflow.

### Rendering Details
- **Unicode / CJK labels**: Both `AiRecognitionV1` and `UserSettings` always render node and header labels using a Sankey-local `UnicodeChartTextPolicy` + `SkiaSystemFontResolver` (honoring `AiIntegration:ChartImageFontFamily` when configured). Non-ASCII scripts (including Japanese, Chinese, and Korean) render intact without affecting `sa_render_chart_image`.
- **5-layer Z-order**: Background -> optional 52 px header (`UserSettings` with `includeHeader: true`) -> ribbon bands (alpha `0x66`, ascending `EdgeId`) -> pixel-snapped real node rectangles + 1 px border (dummy nodes hidden) -> real node labels.
- **Interior label backdrop**: Labels on interior layers (`0 < layer < layerCount - 1`) render over a subtle rounded-rect backdrop reusing `palette.LegendFill` (alpha `230`) so text stays legible over crossing ribbons (for example, terminal nodes ending before the final layer). Outer edge layers (`0` and `layerCount - 1`) sit inside dedicated side margins (`min(160, max(64, 0.16 * width))` px) with no backdrop.
- **Micro-band clamping**: `minVisibleBandWidthPx` (default `1.0`, range `0..8`) expands thin ribbons using `desired = min(max(w, minVisibleBandWidthPx), h(src), h(tgt))`, expanding downward first and remaining deficit upward strictly inside both endpoint nodes' `[y0, y1]` bounds (zero protrusion). Expansion emits warning `CLAMPED_MICRO_BANDS`.
- **Small node label omission**: Real nodes shorter than `12 px` omit their label and emit warning `LABELS_OMITTED_SMALL_HEIGHT` (counted in `omittedLabelCount`).
- **Determinism**: Repeated `AiRecognitionV1` calls with identical input produce byte-identical PNG output (`SHA-256`).
- **WCAG 2.1 contrast**: Node label color falls back to `#111111` or `#F5F5F5` if `palette.Text` contrast ratio against an opaque background is `< 4.5`.

---

## Arguments (`inputSchema`)

All objects set `additionalProperties: false`.

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `nodes` | `object[]` | Yes | `minItems: 2`, max `512` | Unique node objects. Every node must be referenced by at least one link. |
| `nodes[].id` | `string` | Yes | `1..128` chars, trimmed, unique (`Ordinal`) | Node identifier (no leading/trailing whitespace). |
| `nodes[].label` | `string` | No | `<= 128` chars, default: `id` | Display label (full Unicode/CJK allowed). |
| `nodes[].color` | `string` | No | `#RRGGBB` or `#AARRGGBB` (`A != 0`) | Optional hex color. Applied in `UserSettings`; validated and ignored with warning in `AiRecognitionV1`. |
| `links` | `object[]` | Yes | `minItems: 1`, max `4096` | Directed positive-weight links. |
| `links[].source` | `string` | Yes | must exist in `nodes` | Source node `id`. |
| `links[].target` | `string` | Yes | must exist in `nodes`, `!= source` | Target node `id` (self-loops prohibited). |
| `links[].value` | `number` | Yes | `0 < value <= 1e12`, step `1e-6` | Exact `decimal` flow weight. |
| `links[].color` | `string` | No | `#RRGGBB` or `#AARRGGBB` (`A != 0`) | Optional link hex color. Applied in `UserSettings`; validated and ignored with warning in `AiRecognitionV1`. |
| `measure` | `object` | No | optional nested object | Semantic unit/provenance metadata echoed in JSON output. |
| `measure.kind` | `string` | No | enum: `Count`, `Volume`, `Amount` (default), `Ratio`, `Other` | Measure category. |
| `measure.unit` | `string` | No | `1..128` chars, default `"unit"` | Unit code (Unicode allowed, e.g., `"USD"`, `"JPY"`, `"M USD"`). |
| `measure.provenance` | `string` | No | enum: `Observed` (default), `Modelled` | Origin provenance. |
| `measure.definitionId` | `string` | No | `1..128` chars, default `"mcp_manual_v1"` | Caller-supplied measure definition ID. |
| `duplicateLinkPolicy` | `string` | No | enum: `"reject"` (default), `"sum"`, `"keep"` | Handling of duplicate `(source, target)` links. |
| `style` | `string` | No | enum: `"AiRecognitionV1"` (default), `"UserSettings"` | Rendering profile. Only `"UserSettings"` reads user appearance files (read-only). |
| `themeMode` | `string` | No | enum: `"Current"`, `"Dark"`, `"Light"` | `UserSettings` only. Mutually exclusive with opaque `background` (`"White"` / `"LightGray"`). |
| `background` | `string` | No | enum: `"White"`, `"LightGray"`, `"Transparent"` | `"Transparent"` requires `"UserSettings"`. Default in `AiRecognitionV1` is `"White"`. |
| `includeHeader` | `boolean` | No | `false` in `AiRecognitionV1`; default `true` in `UserSettings` | Show 52 px top header band (`true` rejected in `AiRecognitionV1`). |
| `title` | `string` | No | `<= 128` chars | Header title text (allowed **only** when effective `includeHeader` is `true`). |
| `width` | `integer` | No | default `1200`, min `320`, max `1920` (`McpLimits`) | Image width in pixels. |
| `height` | `integer` | No | default `800`, min `240`, max `1200` (`McpLimits`) | Image height in pixels. |
| `aspectRatioPer100` | `number` | No | range `10..1000` | Width `100` : Height `R` ratio (requires specifying **exactly one** of `width` or `height`). |
| `showValues` | `boolean` | No | default `true` | Append compact formatted node capacity (e.g., `(1.2K)`, `(700)`) to labels. |
| `includeCoordinates` | `boolean` | No | default `false` | Emit `nodes` and `links` coordinate/metric arrays in JSON output. |
| `nodeWidthPx` | `number` | No | default `20.0`, range `4.0..64.0` | Node rectangle width in pixels. |
| `nodePaddingPx` | `number` | No | default `8.0`, range `0.0..64.0` | Vertical spacing between nodes in the same layer in pixels. |
| `minVisibleBandWidthPx` | `number` | No | default `1.0`, range `0.0..8.0` | Clamped minimum ribbon thickness in pixels. |
| `linkColorMode` | `string` | No | enum: `"source"` (default), `"target"`, `"neutral"` | Default ribbon color when no `links[].color` override applies. |

### Misnamed Argument Hints
- `edges` -> use `links` (array of `{ source, target, value }`).
- `weight` -> use `value` on each link object.

---

## Style, Theme, Background, Header, Title & Color Conflict Matrix

| Parameter | `style: "AiRecognitionV1"` (default) | `style: "UserSettings"` |
|---|---|---|
| `themeMode` | **Error (`INVALID_ARGUMENT`)** if supplied | Allowed (`Current` / `Dark` / `Light`). **Mutually exclusive** with opaque `background` (`White` / `LightGray`); allowed with `Transparent`. |
| `background` | `"White"` (default) or `"LightGray"`. `"Transparent"` -> **`INVALID_ARGUMENT`**. | `"White"`, `"LightGray"`, `"Transparent"`. Opaque values conflict with `themeMode`. |
| `includeHeader` | `true` -> **`INVALID_ARGUMENT`** (effective `false`, 0 px) | `true` (default, 52 px) or `false` (0 px) |
| `title` | Non-empty -> **`INVALID_ARGUMENT`** (effective `includeHeader` is `false`) | Allowed (`<= 128` chars) when effective `includeHeader == true`; non-empty when `includeHeader == false` -> **`INVALID_ARGUMENT`** |
| `nodes[].color` / `links[].color` | Validated strictly (`#RRGGBB` / `#AARRGGBB`, `A != 0`); valid overrides **ignored** with warning `COLOR_OVERRIDES_IGNORED_IN_AI_STYLE` | Validated strictly and **applied** |
| JSON `background` field | `"White"` (default) or `"LightGray"` | Explicit value (`"White"` / `"LightGray"` / `"Transparent"`), or resolved `"Dark"` / `"Light"` / `"Transparent"` when omitted |

> **Color format restriction**: `#RGB` shorthand (e.g., `#F00`), CSS named colors (e.g., `"red"`), and fully transparent `#00RRGGBB` (`alpha == 0`) are all rejected with `INVALID_ARGUMENT`.

---

## Structured Output JSON

Always returned:
- `style`: `"AiRecognitionV1"` or `"UserSettings"`
- `mimeType`: `"image/png"`
- `widthPx`, `heightPx`: integer pixel dimensions
- `background`: `"White"`, `"LightGray"`, `"Dark"`, `"Light"`, or `"Transparent"`
- `measure`: `{ kind, unit, provenance, definitionId }`
- `nodeCount`, `linkCount`, `layerCount`, `dummyNodeCount`, `clampedBandCount`, `omittedLabelCount`
- `totalSourceFlow`, `totalSinkFlow`: exact `decimal` JSON numbers (sums over real source nodes `incoming == 0` and real sink nodes `outgoing == 0`)
- `warnings`: deduplicated array of warning codes

Returned **only when `includeCoordinates: true`** (omitted by default):
- `nodes`: `[{ id, label, layer, order, incoming, outgoing, capacity, balance, x0, y0, x1, y1, colorHex }]`
- `links`: `[{ source, target, value, widthPx, colorHex }]`

### Warning Codes
| Code | Meaning |
|---|---|
| `COLOR_OVERRIDES_IGNORED_IN_AI_STYLE` | Valid `nodes[].color` or `links[].color` was passed under `AiRecognitionV1` and ignored to preserve the fixed AI palette. |
| `DUPLICATE_LINKS_SUMMED` | One or more duplicate `(source, target)` links were summed under `duplicateLinkPolicy: "sum"`. |
| `CLAMPED_MICRO_BANDS` | At least one ribbon required clamped micro-band expansion inside endpoint node bounds. |
| `LABELS_OMITTED_SMALL_HEIGHT` | One or more real nodes were shorter than `12 px`, so their labels were omitted. |
| `INDICATOR_DEFAULTS_MISSING_USING_DEFAULTS` | Under `UserSettings`, `user_indicator_defaults.json` was absent and in-memory defaults were used. |

---

## Example Call

### Example 1: Minimal Breakdown (`AiRecognitionV1`, default `includeCoordinates: false`)
```json
{
  "nodes": [
    { "id": "rev", "label": "Revenue" },
    { "id": "profit", "label": "Operating Profit" },
    { "id": "sga", "label": "SG&A" }
  ],
  "links": [
    { "source": "rev", "target": "profit", "value": 600.123456 },
    { "source": "rev", "target": "sga", "value": 399.876544 }
  ],
  "width": 640,
  "height": 400
}
```
*Note: Non-ASCII Unicode labels (e.g., CJK scripts) can be used directly in `label`, `title`, and `measure.unit` without extra flags.*

### Example 2: Both-Ends Multi-Node Corporate Cash Flow with Skip-Links (3 Sources -> 4 Sinks, 4 Layers)
```json
{
  "nodes": [
    { "id": "op_cf", "label": "Operating CF" },
    { "id": "asset_sale", "label": "Asset Sales" },
    { "id": "bond", "label": "Bond Issuance" },
    { "id": "pool", "label": "Cash Pool" },
    { "id": "growth_pool", "label": "Growth Budget" },
    { "id": "fin_pool", "label": "Finance & Return" },
    { "id": "capex", "label": "CapEx" },
    { "id": "ma_rd", "label": "M&A and R&D" },
    { "id": "shareholder", "label": "Dividends & Buybacks" },
    { "id": "debt_cash", "label": "Debt Repay & Cash" }
  ],
  "links": [
    { "source": "op_cf", "target": "pool", "value": 1000 },
    { "source": "op_cf", "target": "debt_cash", "value": 200 },
    { "source": "asset_sale", "target": "pool", "value": 300 },
    { "source": "bond", "target": "pool", "value": 300 },
    { "source": "bond", "target": "fin_pool", "value": 200 },
    { "source": "pool", "target": "growth_pool", "value": 1000 },
    { "source": "pool", "target": "fin_pool", "value": 600 },
    { "source": "growth_pool", "target": "capex", "value": 700 },
    { "source": "growth_pool", "target": "ma_rd", "value": 300 },
    { "source": "fin_pool", "target": "ma_rd", "value": 100 },
    { "source": "fin_pool", "target": "shareholder", "value": 500 },
    { "source": "fin_pool", "target": "debt_cash", "value": 200 }
  ],
  "measure": { "kind": "Amount", "unit": "M USD", "provenance": "Observed", "definitionId": "cf_sample_v1" },
  "width": 1200,
  "height": 760,
  "nodePaddingPx": 16
}
```
*Note: `op_cf -> debt_cash` and `bond -> fin_pool` automatically insert 3 hidden skip-link dummy nodes (`totalSourceFlow == totalSinkFlow == 2000`).*

### Example 3: Portfolio Allocation with Dark Theme, Header Title & Custom Node Colors (4 Sources -> 5 Sinks)
```json
{
  "style": "UserSettings",
  "themeMode": "Dark",
  "includeHeader": true,
  "title": "Portfolio Allocation & Rebalance (USD k)",
  "linkColorMode": "source",
  "width": 1280,
  "height": 760,
  "nodePaddingPx": 16,
  "measure": { "kind": "Amount", "unit": "k USD", "provenance": "Modelled", "definitionId": "portfolio_rebal_v1" },
  "nodes": [
    { "id": "jp_eq", "label": "Japan Equities", "color": "#4FC3F7" },
    { "id": "us_eq", "label": "US Equities", "color": "#7986CB" },
    { "id": "bond_in", "label": "Bonds", "color": "#81C784" },
    { "id": "cash_in", "label": "Cash", "color": "#B0BEC5" },
    { "id": "core", "label": "Core Sleeve", "color": "#29B6F6" },
    { "id": "sat", "label": "Satellite Sleeve", "color": "#FF8A65" },
    { "id": "def", "label": "Defensive Reserve", "color": "#AED581" },
    { "id": "global_etf", "label": "Global ETF", "color": "#5C6BC0" },
    { "id": "high_div", "label": "High Dividend", "color": "#FFD54F" },
    { "id": "ai_semi", "label": "AI & Semis", "color": "#F06292" },
    { "id": "gov_bond", "label": "Sovereign/Corp Bonds", "color": "#66BB6A" },
    { "id": "cash_out", "label": "Cash Reserve", "color": "#90A4AE" }
  ],
  "links": [
    { "source": "jp_eq", "target": "core", "value": 2000 },
    { "source": "jp_eq", "target": "sat", "value": 1500 },
    { "source": "us_eq", "target": "core", "value": 3200 },
    { "source": "us_eq", "target": "sat", "value": 1300 },
    { "source": "bond_in", "target": "def", "value": 1200 },
    { "source": "cash_in", "target": "def", "value": 600 },
    { "source": "cash_in", "target": "core", "value": 200 },
    { "source": "core", "target": "global_etf", "value": 3800 },
    { "source": "core", "target": "high_div", "value": 1200 },
    { "source": "core", "target": "gov_bond", "value": 400 },
    { "source": "sat", "target": "high_div", "value": 800 },
    { "source": "sat", "target": "ai_semi", "value": 1800 },
    { "source": "sat", "target": "cash_out", "value": 200 },
    { "source": "def", "target": "gov_bond", "value": 1000 },
    { "source": "def", "target": "cash_out", "value": 800 }
  ]
}
```

### Example 4: Consolidated P/L Flow with Target-Colored Ribbons & Decimals (5 Layers)
```json
{
  "style": "UserSettings",
  "themeMode": "Light",
  "includeHeader": true,
  "title": "Consolidated P/L Flow (M USD)",
  "linkColorMode": "target",
  "width": 1360,
  "height": 780,
  "nodePaddingPx": 18,
  "measure": { "kind": "Amount", "unit": "M USD", "provenance": "Observed", "definitionId": "pl_flow_v1" },
  "nodes": [
    { "id": "dom", "label": "Domestic Product", "color": "#1565C0" },
    { "id": "intl", "label": "Intl Product", "color": "#1E88E5" },
    { "id": "svc", "label": "Services", "color": "#26A69A" },
    { "id": "rev", "label": "Total Revenue", "color": "#0D47A1" },
    { "id": "cogs", "label": "COGS", "color": "#C62828" },
    { "id": "gp", "label": "Gross Profit", "color": "#2E7D32" },
    { "id": "mfg", "label": "Materials & Mfg", "color": "#B71C1C" },
    { "id": "logi", "label": "Logistics", "color": "#E53935" },
    { "id": "sga", "label": "SG&A", "color": "#EF6C00" },
    { "id": "rd", "label": "R&D", "color": "#8E24AA" },
    { "id": "op", "label": "Operating Profit", "color": "#1B5E20" },
    { "id": "tax", "label": "Income Tax", "color": "#6D4C41" },
    { "id": "div", "label": "Dividends", "color": "#F9A825" },
    { "id": "ret", "label": "Retained Earnings", "color": "#43A047" }
  ],
  "links": [
    { "source": "dom", "target": "rev", "value": 620.5 },
    { "source": "intl", "target": "rev", "value": 480.25 },
    { "source": "svc", "target": "rev", "value": 299.25 },
    { "source": "rev", "target": "cogs", "value": 640 },
    { "source": "rev", "target": "gp", "value": 760 },
    { "source": "cogs", "target": "mfg", "value": 490 },
    { "source": "cogs", "target": "logi", "value": 150 },
    { "source": "gp", "target": "sga", "value": 340 },
    { "source": "gp", "target": "rd", "value": 140 },
    { "source": "gp", "target": "op", "value": 280 },
    { "source": "op", "target": "tax", "value": 84 },
    { "source": "op", "target": "div", "value": 76 },
    { "source": "op", "target": "ret", "value": 120 }
  ]
}
```
*Tip: Use `linkColorMode: "target"` in P/L diagrams so ribbons flowing into cost nodes take the cost color and profit flows take the profit color.*

### Example 5: Dense Multi-Layer Cross-Flow (5 Regions x 3 Channels x 3 Products x 2 Segments x 5 Uses)
```json
{
  "background": "LightGray",
  "width": 1400,
  "height": 820,
  "nodePaddingPx": 14,
  "nodes": [
    { "id": "rA", "label": "Region A" }, { "id": "rB", "label": "Region B" },
    { "id": "rC", "label": "Region C" }, { "id": "rD", "label": "Region D" },
    { "id": "rE", "label": "Region E" },
    { "id": "direct", "label": "Direct Sales" }, { "id": "partner", "label": "Partners" },
    { "id": "ec", "label": "E-Commerce" },
    { "id": "hw", "label": "Hardware" }, { "id": "saas", "label": "SaaS" },
    { "id": "maint", "label": "Maintenance" },
    { "id": "ent", "label": "Enterprise" }, { "id": "cons", "label": "Consumer" },
    { "id": "profit", "label": "Operating Profit" }, { "id": "labor", "label": "Payroll" },
    { "id": "ads", "label": "Marketing" }, { "id": "infra", "label": "Infrastructure" },
    { "id": "capex", "label": "CapEx" }
  ],
  "links": [
    { "source": "rA", "target": "direct", "value": 160 }, { "source": "rA", "target": "partner", "value": 80 }, { "source": "rA", "target": "ec", "value": 60 },
    { "source": "rB", "target": "direct", "value": 100 }, { "source": "rB", "target": "partner", "value": 100 }, { "source": "rB", "target": "ec", "value": 50 },
    { "source": "rC", "target": "direct", "value": 60 }, { "source": "rC", "target": "partner", "value": 70 }, { "source": "rC", "target": "ec", "value": 70 },
    { "source": "rD", "target": "direct", "value": 40 }, { "source": "rD", "target": "partner", "value": 50 }, { "source": "rD", "target": "ec", "value": 60 },
    { "source": "rE", "target": "direct", "value": 20 }, { "source": "rE", "target": "partner", "value": 30 }, { "source": "rE", "target": "ec", "value": 50 },
    { "source": "direct", "target": "hw", "value": 150 }, { "source": "direct", "target": "saas", "value": 150 }, { "source": "direct", "target": "maint", "value": 80 },
    { "source": "partner", "target": "hw", "value": 140 }, { "source": "partner", "target": "saas", "value": 110 }, { "source": "partner", "target": "maint", "value": 80 },
    { "source": "ec", "target": "hw", "value": 80 }, { "source": "ec", "target": "saas", "value": 130 }, { "source": "ec", "target": "maint", "value": 40 }, { "source": "ec", "target": "cons", "value": 40 },
    { "source": "hw", "target": "ent", "value": 250 }, { "source": "hw", "target": "cons", "value": 120 },
    { "source": "saas", "target": "ent", "value": 260 }, { "source": "saas", "target": "cons", "value": 130 },
    { "source": "maint", "target": "ent", "value": 150 }, { "source": "maint", "target": "cons", "value": 50 },
    { "source": "ent", "target": "profit", "value": 160 }, { "source": "ent", "target": "labor", "value": 200 }, { "source": "ent", "target": "ads", "value": 80 }, { "source": "ent", "target": "infra", "value": 110 }, { "source": "ent", "target": "capex", "value": 110 },
    { "source": "cons", "target": "profit", "value": 60 }, { "source": "cons", "target": "labor", "value": 80 }, { "source": "cons", "target": "ads", "value": 100 }, { "source": "cons", "target": "infra", "value": 60 }, { "source": "cons", "target": "capex", "value": 40 }
  ]
}
```

### Example 6: Summing Duplicate Links + Transparent Background + Returning Coordinates
```json
{
  "style": "UserSettings",
  "themeMode": "Dark",
  "background": "Transparent",
  "duplicateLinkPolicy": "sum",
  "includeCoordinates": true,
  "nodes": [{ "id": "a", "label": "Inflow" }, { "id": "b", "label": "Allocation" }],
  "links": [
    { "source": "a", "target": "b", "value": 10 },
    { "source": "a", "target": "b", "value": 5, "color": "#00FF00" },
    { "source": "a", "target": "b", "value": 2.5, "color": "#0000FF" }
  ]
}
```
*Result: single merged link (`value: 17.5`, `colorHex: "#00FF00"` -- first non-null color wins), warning `DUPLICATE_LINKS_SUMMED`, transparent PNG canvas, and `nodes`/`links` coordinate arrays included.*

---

## Common Errors

| Symptom / Error | Cause | Fix |
|---|---|---|
| `INVALID_ARGUMENT` naming `ORPHAN_C` | A node in `nodes` never appears in any link's `source` or `target`. | Remove unused nodes or connect them with positive-weight links. |
| `INVALID_ARGUMENT` on `themeMode` / `includeHeader` / `title` / `Transparent` | Default `style` is `"AiRecognitionV1"`, which forbids theme/header/title/transparency. | Set `"style": "UserSettings"`, or omit those options. |
| `INVALID_ARGUMENT`: `background` and `themeMode` mutually exclusive | Under `UserSettings`, opaque `"White"` / `"LightGray"` cannot be combined with `themeMode`. | Provide only one, or use `"background": "Transparent"` with `themeMode`. |
| `INVALID_ARGUMENT` on `title` under `UserSettings` | `includeHeader: false` was passed together with a non-empty `title`. | Set `"includeHeader": true` (or omit it) when passing `title`. |
| Custom colors did not appear (`COLOR_OVERRIDES_IGNORED_IN_AI_STYLE`) | `style` remained `"AiRecognitionV1"`. | Switch to `"style": "UserSettings"`. |
| `INVALID_ARGUMENT` on `color` | Passed `#RGB`, CSS name (`"red"`), or transparent `#00RRGGBB`. | Use opaque/translucent `#RRGGBB` or `#AARRGGBB` (`AA != 00`). |
| `INVALID_ARGUMENT` on duplicate `(source, target)` | Default `duplicateLinkPolicy` is `"reject"`. | Pre-aggregate links, or pass `"duplicateLinkPolicy": "sum"` / `"keep"`. |
| `INVALID_ARGUMENT` on `value` | `value <= 0` or finer than `0.000001` (e.g., `0.0000001`). | Ensure `value > 0` and round to at most 6 decimal places. |
| `INVALID_ARGUMENT`: directed cycle | Links contain a loop (e.g., `A -> B` and `B -> A`). | Model back-flows as separate stage nodes (DAG only). |
| `LIMIT_EXCEEDED`: skip-link dummy expansion | Long skip-links pushed total nodes (`real + dummy`) past `512` or edges past `4096`. | Reduce graph depth or long-span skip links. |
| `INVALID_ARGUMENT`: insufficient plot width | Too many layers for the requested `width` and `nodeWidthPx`. | Increase `width` (up to `1920`) or reduce `nodeWidthPx` / layer count. |
| Truncated labels on outer edges | Label + value exceeded side margin (`min(160, max(64, 0.16 * width))` px). | Increase `width`, shorten `label`, or pass `"showValues": false`. |
| `LIMIT_EXCEEDED` on response size | Large PNG + `includeCoordinates: true` exceeded `MaxResponseBytes` / `maxResponseTokens`. | Pass `"includeCoordinates": false` (default) or smaller `width`/`height`. |
| Unknown parameter `edges` or `weight` | Schema uses `links` and `value`. | Rename to `links` / `value`. |

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/nodes/items/properties/label/description`: Optional display label (Unicode/CJK allowed, <=128 chars; defaults to id).
- `/inputSchema/properties/nodes/items/properties/color/description`: Optional hex color (#RRGGBB or #AARRGGBB, alpha != 0). Ignored with warning in AiRecognitionV1.
- `/inputSchema/properties/links/items/properties/color/description`: Optional hex color (#RRGGBB or #AARRGGBB, alpha != 0). Ignored with warning in AiRecognitionV1.
- `/inputSchema/properties/measure/description`: Optional flow unit and provenance metadata.
- `/inputSchema/properties/title/description`: Optional header title (<=128 chars; allowed only when effective includeHeader is true).
- `/inputSchema/properties/aspectRatioPer100/description`: Optional Width 100 : Height R aspect ratio (specify exactly one of width or height).
- `/inputSchema/properties/minVisibleBandWidthPx/description`: Minimum visual thickness for micro-flow bands clamped inside node bounds (default 1, range 0..8).
