# `sa_query_company_master`

- **Mode**: Read-Only

## Contract & Constraints

Queries the local shared-data company master CSV (`04_jpx-and-other/company-master.csv`) with AND filters (`symbol`, `market`, `sector33`, `sector17`, `fiscalMonth`, `accountingStandard`, `isStock`). Preserves `null` for missing values (including `listing_date` and `delisting_date`) and never falls back to `0`.

## Arguments (`inputSchema`)

- `symbol` (string, optional): Ticker or 4/5-digit TSE code.
- `market` (string, optional): Market segment filter (e.g. `Prime`).
- `sector33` (string, optional): 33-sector filter.
- `sector17` (string, optional): 17-sector filter.
- `fiscalMonth` (integer, optional): 1 to 12.
- `accountingStandard` (string, optional): e.g. `JGAAP`, `IFRS`, `USGAAP`.
- `isStock` (boolean, optional): Domestic stock flag.
- `limit` (integer, optional): 1 to 500 (default 100).
- `offset` (integer, optional): >= 0 (default 0).

## Example Call

```json
{"market":"Prime","fiscalMonth":3,"isStock":true,"limit":50,"offset":0}
```

## Common Errors

- `DATA_UNAVAILABLE`: Shared-data root or `04_jpx-and-other/company-master.csv` unavailable (sub-code prefix `[SHARED_DATA_ROOT_UNSET]`, `[SHARED_DATA_FILE_NOT_FOUND]`, or `[INVALID_PATH_OUT_OF_ROOT]`).
- `INVALID_ARGUMENT`: Malformed `symbol`, `fiscalMonth` outside 1..12, or invalid `limit`/`offset` lower bound.
- `LIMIT_EXCEEDED`: `limit` exceeds 500 or `offset` exceeds `int.MaxValue`.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/fiscalMonth/description`: Fiscal year-end month (1..12).
- `/inputSchema/properties/limit/description`: Maximum rows to return (1..500). Default 100.
- `/inputSchema/properties/offset/description`: 0-based paging offset. Default 0.
