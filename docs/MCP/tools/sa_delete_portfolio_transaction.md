# `sa_delete_portfolio_transaction`

- **Mode**: Write, destructive (offered only with `--enable-portfolio-write`)

## Contract & Constraints

Deletes one portfolio transaction from the ledger after checking optimistic concurrency (`expectedRevision`), ownership (`createdByMcp` or `AiIntegration:PortfolioWrite:AllowModifyAppTransactions`), and resulting ledger validity (`PortfolioManager.RebuildPortfolio`).

- Takes a pre-swap backup in `PortfolioBackups/` and records the prior row snapshot in `external_changes.json`.
- Deletion is reflected in `Portfolios` (`transactions.parquet`, `positions.parquet`, `cash.parquet`, `cash_balances.parquet`).
- If an id created via `sa_add_portfolio_transaction` has already been deleted via MCP, repeating the delete with the same call answers `"alreadyDeleted"` with `revision: null`; calling `sa_get_portfolio_transaction` returns `TRANSACTION_NOT_FOUND`. Re-adding with that retired id returns `CONFLICT`.

Output: `{"status": "deleted" | "alreadyDeleted", "transactionId": string, "revision": null}`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `transactionId` | `string` | Yes | UUID, not all zeros | Id of the transaction. |
| `expectedRevision` | `string` | Yes | non-empty string | Revision from `sa_get_portfolio_transaction` or last write. |

## Example Call

```json
{
  "transactionId": "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b",
  "expectedRevision": "0123456789abcdef"
}
```

## Common Errors

- `INVALID_ARGUMENT`: invalid `transactionId` or empty `expectedRevision`, or deleting this transaction makes the resulting ledger invalid (`"The resulting ledger is not valid (not enough shares or cash, or a missing exchange rate)."`).
- `TRANSACTION_NOT_FOUND`: no transaction has this id (and it was not already deleted by MCP).
- `CONFLICT`: `expectedRevision` does not match the stored transaction.
- `FORBIDDEN_OPERATION`: row was not created through MCP and `AllowModifyAppTransactions` is `false`.
- `EXECUTION_TIMEOUT`: the transaction may or may not have been deleted. Read with `sa_get_portfolio_transaction` before retrying.
- `DATA_UNAVAILABLE`, `SERVER_BUSY`: protocol marker missing/incompatible (start StockAnalyzer once or run `StockAnalyzer.McpServer --init-portfolio` on a data folder with no saved portfolio) or `portfolio.lock` held by another writer.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/expectedRevision/description`: The revision from sa_get_portfolio_transaction or from the last write, unchanged.
