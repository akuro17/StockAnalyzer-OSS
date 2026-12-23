# `sa_update_portfolio_transaction`

- **Mode**: Write, destructive (offered only with `--enable-portfolio-write`)

## Contract & Constraints

Updates one portfolio transaction in place. A committed update rebuilds the derived ledger atomically after taking a pre-swap backup in `PortfolioBackups/`.

- `type` and `ticker` are immutable. Omitted fields keep their stored value; fields listed in `clearFields` are emptied (`notes`, `targetPrice`, `stopLoss`).
- Switching `currency` to `USD` drops `appliedRate`; switching `currency` to non-USD requires `exchangeRateToUsd`.
- By default, only transactions created through `sa_add_portfolio_transaction` may be updated. Set `AiIntegration:PortfolioWrite:AllowModifyAppTransactions = true` to unlock manually entered rows (this also reveals their `notes`, `targetPrice`, and `stopLoss` in `sa_get_portfolio_transaction`).
- **Decision order** ([Core contract](../../API_SPECIFICATION.md#42-portfolio-external-write-path)):

| Order | Check | Result |
|---|---|---|
| 1 | Validate argument syntax and require a non-blank `expectedRevision`, find the row, check update permission, then validate the fields allowed for its transaction type and the normalized merged values, including currency. | `INVALID_ARGUMENT`, `TRANSACTION_NOT_FOUND`, or `FORBIDDEN_OPERATION` as applicable; none is converted to `unchanged`. |
| 2 | The normalized merged values equal the stored row. | `unchanged` with the current stored `revision`, even if the supplied revision is stale. |
| 3 | The normalized values differ and `expectedRevision` does not match the current revision. | `CONFLICT`. |
| 4 | The normalized values differ and `expectedRevision` matches the current revision. | After successful resulting-ledger validation and commit, `updated` with the new `revision`. |

- `unchanged` and `CONFLICT` do not write the ledger, append to the journal, or create a backup for the requested update. Existing locking and recovery of any prior incomplete swap still apply.
- **Scope**: Update only. Deleting an existing row still requires a matching revision; this rule does not apply to GUI local edits, Add, or Notes Bulk.
- Note on application rows: rows entered in the application with only a calendar date may carry local midnight of that date and sort before timed rows of the same day; JPY edits must keep final JPY cash non-negative.

Output: `{"status": "updated" | "unchanged", "transactionId": string, "revision": string}`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `transactionId` | `string` | Yes | UUID, not all zeros | Id of the transaction. |
| `expectedRevision` | `string` | Yes | non-empty string | Revision from `sa_get_portfolio_transaction` or last write. |
| `executedAt` | `string` | No | `yyyy-MM-ddTHH:mm:ss[.f{1,7}](Z\|+hh:mm\|-hh:mm)`, not future | Updated execution timestamp with timezone offset. |
| `currency` | `string` | No | `USD`, `JPY`, `EUR` | Updated currency. |
| `quantity` | `number` | No | finite decimal >= `MinTradeQuantity` | Updated trade quantity. |
| `pricePerUnit` | `number` | No | finite decimal >= `MinNonNegativeAmount` | Updated trade price per unit. |
| `fee` | `number` | No | finite decimal >= `MinNonNegativeAmount` | Updated trade fee. |
| `cashAmount` | `number` | No | finite decimal >= `MinCashAmount` | Updated cash flow amount (`Deposit`/`Withdrawal` only). |
| `exchangeRateToUsd` | `number` | No | finite decimal >= `MinExchangeRate` | Updated currency-to-USD rate (must not be set with `USD`). |
| `notes` | `string` | No | non-empty, no U+0000 or unpaired surrogates | Updated note text. |
| `targetPrice` | `number` | No | finite decimal >= `MinNonNegativeAmount` | Updated target price. |
| `stopLoss` | `number` | No | finite decimal >= `MinNonNegativeAmount` | Updated stop loss price. |
| `clearFields` | `array of string` | No | `notes`, `targetPrice`, `stopLoss` | Annotation fields to clear (cannot both set and clear a field). |
| `includeFailureDetails` | `boolean` | No | Default `false` | Request the typed diagnostics for a classified failure. See [Common Errors](#common-errors). |

At least one updatable field or `clearFields` entry is required.

## Example Call

```json
{
  "transactionId": "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b",
  "expectedRevision": "0123456789abcdef",
  "notes": "Updated thesis"
}
```

## Common Errors

With `includeFailureDetails: true`, a classified failure adds both `reason` and `retryPolicy` beside the error code, or returns `LIMIT_EXCEEDED` if the diagnostic response cannot fit. See the [Core contract](../../API_SPECIFICATION.md#42-portfolio-external-write-path) for the mapping. This option does not retry, and a timeout remains an unknown outcome.

- `INVALID_ARGUMENT`: invalid field/range, nothing to change, conflicting set + `clearFields`, or resulting ledger invalid (`"The resulting ledger is not valid (not enough shares or cash, or a missing exchange rate)."`).
- `TRANSACTION_NOT_FOUND`: no transaction has this id.
- `CONFLICT`: normalized merged values differ from the stored row and its revision differs from `expectedRevision`.
- `FORBIDDEN_OPERATION`: row was not created through MCP and `AllowModifyAppTransactions` is `false`.
- `EXECUTION_TIMEOUT`: the change may or may not have been saved. Read with `sa_get_portfolio_transaction` before retrying.
- `DATA_UNAVAILABLE`: missing or unsupported protocol marker, malformed marker, or failed ledger access. Check the reason before acting; never initialize on malformed or unreadable data.
- `SERVER_BUSY`: another writer holds `portfolio.lock`.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/expectedRevision/description`: The revision from sa_get_portfolio_transaction or from the last write, unchanged.
