# `sa_add_portfolio_transaction`

- **Mode**: Write (offered only with `--enable-portfolio-write`)

## Contract & Constraints

Adds one transaction to the portfolio ledger under `portfolio.lock` and records the mutation in `external_changes.json` (plus a pre-swap backup in `PortfolioBackups/`).

- **Pass your own `transactionId`** (a new UUID per transaction) so that a retry after `EXECUTION_TIMEOUT` cannot duplicate a saved row: repeating the exact call returns `"alreadyExists"` with its `revision`; repeating the same `transactionId` with different values (or an already deleted/retired MCP id) returns `CONFLICT`.
- **JPY purchases**: a JPY purchase needs enough JPY cash, so record the `Deposit` first (the final JPY cash balance must not be negative).
- **Tickers tab**: a transaction of a new ticker appears in the aggregate portfolio view of the application and is not added to the Watchlist/Tickers-tab portfolio profiles.
- **Currency rule**: trade rows (`Long`, `ExitLong`, `Short`, `ExitShort`) for the same stored ticker spelling and side (`Long`/`ExitLong` vs `Short`/`ExitShort`) across full history must use one currency.
- **Non-USD currency**: requires `exchangeRateToUsd` (> 0). `USD` transactions must omit `exchangeRateToUsd`.
- **Requires protocol marker**: `portfolio.protocol.json` must already exist in the data folder. The current StockAnalyzer application creates it when it loads or saves the portfolio (with the default panel layout the portfolio is loaded at startup; if your layout has no Portfolio tab, open one). For a data folder that has no saved portfolio, a person can instead run the MCP server with `--init-portfolio`. The MCP session and its tools never create it.

Output: `{"status": "added" | "alreadyExists", "transactionId": string, "revision": string}`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `type` | `string` | Yes | `Long`, `Short`, `ExitLong`, `ExitShort`, `Deposit`, `Withdrawal` | Transaction type. |
| `executedAt` | `string` | Yes | `yyyy-MM-ddTHH:mm:ss[.f{1,7}](Z\|+hh:mm\|-hh:mm)`, not future | Execution time with explicit timezone offset. |
| `currency` | `string` | Yes | `USD`, `JPY`, `EUR` | Transaction currency. |
| `transactionId` | `string` | No | UUID, not all zeros | Optional caller-supplied id for idempotent retries. |
| `ticker` | `string` | No | registered non-synthetic symbol (or open held symbol on exit) | Required for trades; forbidden on `Deposit`/`Withdrawal`. |
| `quantity` | `number` | No | finite decimal >= `MinTradeQuantity` | Required for trades; forbidden on cash flows. |
| `pricePerUnit` | `number` | No | finite decimal >= `MinNonNegativeAmount` | Required for trades; forbidden on cash flows. |
| `fee` | `number` | No | finite decimal >= `MinNonNegativeAmount` (default 0) | Optional commission/fee for trades. |
| `cashAmount` | `number` | No | finite decimal >= `MinCashAmount` | Required for `Deposit`/`Withdrawal`; forbidden on trades. |
| `exchangeRateToUsd` | `number` | No | finite decimal >= `MinExchangeRate` | Required when `currency != USD`; forbidden when `currency == USD`. |
| `notes` | `string` | No | non-empty, no U+0000 or unpaired surrogates | Optional transaction note text. |
| `targetPrice` | `number` | No | finite decimal >= `MinNonNegativeAmount` | Optional target price (trades only). |
| `stopLoss` | `number` | No | finite decimal >= `MinNonNegativeAmount` | Optional stop loss price (trades only). |
| `includeFailureDetails` | `boolean` | No | Default `false` | Request the typed diagnostics for a classified failure. See [Common Errors](#common-errors). |

An omitted argument or JSON null means "not set"; an empty string or non-JSON number is `INVALID_ARGUMENT`.

## Example Call

```json
{
  "transactionId": "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b",
  "type": "Long",
  "executedAt": "2026-12-01T10:15:30+09:00",
  "ticker": "7203-T",
  "currency": "JPY",
  "quantity": 100,
  "pricePerUnit": 2500,
  "fee": 500,
  "exchangeRateToUsd": 0.0065
}
```

## Common Errors

With `includeFailureDetails: true`, a classified failure adds both `reason` and `retryPolicy` beside the error code, or returns `LIMIT_EXCEEDED` if the diagnostic response cannot fit. See the [Core contract](../../API_SPECIFICATION.md#42-portfolio-external-write-path) for the mapping. This option does not retry, and a timeout remains an unknown outcome.

- `INVALID_ARGUMENT`: invalid field value/type, missing timezone offset, empty string, disallowed cross-type field, currency mismatch, or invalid resulting ledger balance/position (`"The resulting ledger is not valid (not enough shares or cash, or a missing exchange rate)."`).
- `SYMBOL_NOT_FOUND`: `ticker` is not registered (and is not an open position being exited).
- `CONFLICT`: `transactionId` was already used with different values, or multiple open spellings match on that side.
- `EXECUTION_TIMEOUT`: the transaction may or may not have been saved. Repeat with the same `transactionId`; without one check `includeTransactions` first.
- `DATA_UNAVAILABLE`: missing or unsupported protocol marker, malformed marker, or failed ledger access. Check the reason before acting; never initialize on malformed or unreadable data.
- `SERVER_BUSY`: another process holds `portfolio.lock`.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/transactionId/description`: Optional caller-chosen UUID so retries return alreadyExists.
- `/inputSchema/properties/fee/description`: Optional non-negative commission/fee for trades.
- `/inputSchema/properties/notes/description`: Optional non-empty note text.
- `/inputSchema/properties/targetPrice/description`: Optional non-negative target price for trades.
- `/inputSchema/properties/stopLoss/description`: Optional non-negative stop loss price for trades.
