import os
import polars as pl
import argparse
from symbol_validator import is_well_formed_ticker
from update_daily import EXPECTED_DAILY_DTYPES, count_invalid_bars

def verify_parquet(file_path):
    print(f"Verifying: {file_path}")
    if not os.path.exists(file_path):
        print("Error: File not found.")
        return False
    
    try:
        # Read metadata for compression info
        df = pl.scan_parquet(file_path)
        schema = df.schema
        print(f"Schema: {schema}")
        
        # Check specific types
        for col, expected in EXPECTED_DAILY_DTYPES.items():
            actual = schema.get(col)
            if actual != expected:
                print(f"Warning: Column '{col}' type mismatch. Expected {expected}, got {actual}")
            else:
                print(f"OK: {col} is {actual}")

        # Check data range
        df_real = df.collect()
        print(f"Row count: {len(df_real)}")
        print(f"Date range: {df_real['date'].min()} to {df_real['date'].max()}")
        if all(c in df_real.columns for c in ("open", "high", "low", "close", "volume")):
            invalid_bars = count_invalid_bars(df_real)
            print(f"Invalid OHLCV bars: {invalid_bars}")
        else:
            print("Invalid OHLCV bars: N/A (missing OHLCV columns)")

        return True
    except Exception as e:
        print(f"Error during verification: {e}")
        return False

def resolve_daily_dir(data_dir: str | None = None) -> str:
    """Resolve the Data/Daily directory from --data-dir (accepting either Data or Data/Daily), SA_DATA_ROOT, or repo default."""
    if data_dir:
        root = os.path.abspath(data_dir)
        return root if os.path.basename(os.path.normpath(root)).lower() == "daily" else os.path.join(root, "Daily")
    return os.environ.get("SA_DATA_ROOT", os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "Data", "Daily")))


def daily_parquet_path(ticker, data_dir: str | None = None):
    """Path of the daily Parquet file of a well-formed *ticker*."""
    return os.path.join(resolve_daily_dir(data_dir), f"{ticker}.parquet")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("ticker", nargs="?", help="Ticker symbol to verify")
    parser.add_argument(
        "--json-diagnostics",
        action="store_true",
        help="Print one read-only JSON diagnostics object (schema_version 1) instead of the text report; exit code 1 on an error object.",
    )
    parser.add_argument(
        "--audit-all",
        action="store_true",
        help="Audit all daily Parquet files under Data/Daily (read-only unless --sync-quarantine is also passed).",
    )
    parser.add_argument(
        "--sync-quarantine",
        action="store_true",
        help="Update Data/Quarantine/ohlc_quarantine.json during --audit-all.",
    )
    parser.add_argument(
        "--diagnostic-dry-run",
        action="store_true",
        help="Run read-only diagnostic dry-run breaker evaluation during --audit-all without mutating files or manifests.",
    )
    parser.add_argument(
        "--data-dir",
        type=str,
        default=None,
        help="Override Data root (or Data/Daily directory) instead of SA_DATA_ROOT / default repository Data.",
    )
    args = parser.parse_args()

    if args.diagnostic_dry_run and not args.audit_all:
        parser.error("--diagnostic-dry-run requires --audit-all")
    if args.diagnostic_dry_run and args.sync_quarantine:
        parser.error("--diagnostic-dry-run cannot be combined with --sync-quarantine")

    if args.audit_all:
        import sys
        import data_quality_audit
        daily_dir = resolve_daily_dir(args.data_dir)
        try:
            report = data_quality_audit.audit_all_daily(
                daily_dir,
                sync_quarantine=args.sync_quarantine,
                diagnostic_dry_run=args.diagnostic_dry_run,
            )
        except Exception as exc:
            sys.stdout.write(data_quality_audit.render({"schema_version": data_quality_audit.SCHEMA_VERSION, "error": str(exc)}) + "\n")
            sys.exit(data_quality_audit.EXIT_ERROR)
        sys.stdout.write(data_quality_audit.render(report) + "\n")
        has_err = "error" in report or bool(report.get("incomplete"))
        sys.exit(data_quality_audit.EXIT_ERROR if has_err else data_quality_audit.EXIT_OK)

    if not args.ticker:
        parser.error("ticker is required unless --audit-all is specified")

    if args.json_diagnostics:
        import sys
        import data_quality_audit
        well_formed = is_well_formed_ticker(args.ticker)
        sys.exit(data_quality_audit.run_json_diagnostics(well_formed, daily_parquet_path(args.ticker, args.data_dir) if well_formed else ""))

    if not is_well_formed_ticker(args.ticker):
        print(f"Error: Invalid ticker symbol: {args.ticker!r}")
        import sys
        sys.exit(1)
    
    data_path = daily_parquet_path(args.ticker, args.data_dir)
    verify_parquet(data_path)
