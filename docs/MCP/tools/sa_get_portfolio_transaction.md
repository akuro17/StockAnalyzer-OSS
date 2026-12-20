# `sa_get_portfolio_transaction`

- **Mode**: Read-Only (offered only with `--enable-portfolio-write`)

## Contract & Constraints

Returns one portfolio transaction by id, in the shape of `sa_get_portfolio_summary` (`includeTransactions`), plus `revision` and `createdByMcp`. `revision` is an opaque lowercase SHA-256 hex string required unchanged by `sa_update_portfolio_transaction` and `sa_delete_portfolio_transaction`.

- `createdByMcp` is `true` when the transaction was created through `sa_add_portfolio_transaction`, and `false` for rows entered in the application or before external change tracking.
- By default, `notes`, `targetPrice`, and `stopLoss` are returned only when `createdByMcp` is `true`. Turning on `AiIntegration:PortfolioWrite:AllowModifyAppTransactions` (`true`) lets the client read `notes`, `targetPrice`, and `stopLoss` of manually entered rows as well (and permits updating/deleting them).
- Note on application date rows: rows entered in the application with only a calendar date may carry local midnight of that date and therefore sort before timed rows of the same calendar day.

Output by default: `{"revision": string, "createdByMcp": bool, "transaction": {...}}`.

With `includeAnnotationStatus: true`, an `annotationStatus` object follows `transaction`, with exactly `included` (boolean) and `reason` (string). `included` means annotation fields are eligible for serialization, not that any are populated. Eligible null annotations remain omitted. Reason precedence is `mcpOwned` when `createdByMcp` is true, otherwise `appPermission` when `AllowModifyAppTransactions` is true, otherwise `withheldByPolicy` (`included: false`). No annotation values or presence flags are disclosed when withheld. Omitted/false preserves the existing output byte-for-byte; failures never add this status. This option does not change access permissions or write any transaction.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `transactionId` | `string` | Yes | UUID, not all zeros | Id of the transaction, for example from `sa_get_portfolio_summary` (`includeTransactions: true`). |
| `includeAnnotationStatus` | `boolean` | No | Default `false` | Include annotation eligibility and policy reason, without revealing withheld values or presence. |

An omitted argument or JSON null means "not set"; an empty string is `INVALID_ARGUMENT`.

## Example Call

```json
{
  "transactionId": "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b"
}
```

## Common Errors

- `INVALID_ARGUMENT`: `transactionId` is missing, empty, or not a non-zero UUID.
- `TRANSACTION_NOT_FOUND`: no transaction in the ledger has this id.
- `DATA_UNAVAILABLE`: `portfolio.protocol.json` is missing/incompatible (start StockAnalyzer once or run `StockAnalyzer.McpServer --init-portfolio` on a data folder with no saved portfolio) or the portfolio ledger cannot be read.
- `SERVER_BUSY`: another writer holds `portfolio.lock`.
