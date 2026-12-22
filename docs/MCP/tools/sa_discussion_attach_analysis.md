# `sa_discussion_attach_analysis`

- **Mode**: Discussion (`--enable-discussion`)

## Contract & Constraints

Runs one read-only analysis tool on this server and stores its exact result in the discussion as a numbered context, so every participant discusses identical, hashed data. Use it for numbers instead of typing them from memory; other participants fetch the context with sa_discussion_get_analysis, and a post can refer to it with contextIds. The same tool, arguments and result are stored once (reused true). Execution tools, image tools, discussion tools and the note tools of --enable-notes-write are refused, and a result larger than maxContextBytes is refused, never cut. The call takes the single tool turn like any analysis and may take as long as a heavy tool; other participants can still read and post meanwhile.

If the attached tool used `storeResult: true` for a shared symbol result, its `resultId` is process-local and published only after the outer response is accepted. The exact Discussion snapshot and its hash can remain after a late outer response failure; the snapshot alone does not guarantee a live symbol handle.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `sessionId` | `string` | Yes | - | The discussion. |
| `participantToken` | `string` | Yes | - | Your token from sa_discussion_join. |
| `tool` | `string` | Yes | - | The analysis tool to run, for example sa_calculate_indicators. |
| `arguments` | `object` | No | - | The arguments of that tool, as described by the tool itself (default: none). |
| `analysisIntent` | `string` | No | - | [Recommended] Purpose or hypothesis of the analysis (e.g. TrendDetection, ReversalDetection, OverboughtOversold, MomentumAnalysis, DivergenceDetection, VolatilityAnalysis, SupportResistance, VolumeStructure, RelativeStrength, RegimeClassification, RiskAssessment). |
| `note` | `string` | No | - | A short remark shown with the context (at most 500 characters). |

## Example Call

```json
{
  "sessionId": "Sabcdef",
  "participantToken": "abcdef.AAAAAAAAAAAAAAAAAAAAAA",
  "tool": "sa_calculate_indicators",
  "arguments": {
    "symbol": "7203.T"
  },
  "analysisIntent": "TrendDetection",
  "note": "daily RSI"
}
```

## Common Errors

- `HUB_UNAVAILABLE`: Discussion hub is disabled or unavailable.
- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

### Purpose and usage

Runs one read-only analysis tool on this server and stores its exact result in the discussion as a numbered context, so every participant discusses identical, hashed data. Use it for numbers instead of typing them from memory; other participants fetch the context with sa_discussion_get_analysis, and a post can refer to it with contextIds. The same tool, arguments and result are stored once (reused true). Execution tools, image tools and discussion tools are refused, and a result larger than maxContextBytes is refused, never cut. The call takes the single tool turn like any analysis and may take as long as a heavy tool; other participants can still read and post meanwhile.

- `/inputSchema/properties/sessionId/description`: The discussion.
- `/inputSchema/properties/tool/description`: The analysis tool to run, for example sa_calculate_indicators.
- `/inputSchema/properties/arguments/description`: The arguments of that tool, as described by the tool itself (default: none).
