# `sa_update_portfolio_transaction`

- **Mode**: Write, destructive (offered only with `--enable-portfolio-write`)

## Contract & Constraints

Updates one portfolio transaction in place and rebuilds the derived ledger atomically (after creating a pre-swap backup in `PortfolioBackups/`).

- `type` and `ticker` are immutable. Omitted fields keep their stored value; fields listed in `clearFields` are emptied (`notes`, `targetPrice`, `stopLoss`).
- Switching `currency` to `USD` drops `appliedRate`; switching `currency` to non-USD requires `exchangeRateToUsd`.
- By default, only transactions created through `sa_add_portfolio_transaction` may be updated. Set `AiIntegration:PortfolioWrite:AllowModifyAppTransactions = true` to unlock manually entered rows (this also reveals their `notes`, `targetPrice`, and `stopLoss` in `sa_get_portfolio_transaction`).
- `expectedRevision` must match the stored revision unchanged; if the row was modified meanwhile, `CONFLICT` is returned. Repeating an identical update already stored answers `"unchanged"`.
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

- `INVALID_ARGUMENT`: invalid field/range, nothing to change, conflicting set + `clearFields`, or resulting ledger invalid (`"The resulting ledger is not valid (not enough shares or cash, or a missing exchange rate)."`).
- `TRANSACTION_NOT_FOUND`: no transaction has this id.
- `CONFLICT`: stored revision differs from `expectedRevision`.
- `FORBIDDEN_OPERATION`: row was not created through MCP and `AllowModifyAppTransactions` is `false`.
- `EXECUTION_TIMEOUT`: the change may or may not have been saved. Read with `sa_get_portfolio_transaction` before retrying.
- `DATA_UNAVAILABLE`, `SERVER_BUSY`: protocol marker missing/incompatible (start StockAnalyzer once or run `StockAnalyzer.McpServer --init-portfolio` on a data folder with no saved portfolio) or `portfolio.lock` held by another writer.
