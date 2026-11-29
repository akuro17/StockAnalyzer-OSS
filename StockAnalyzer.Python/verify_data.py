import os
import polars as pl
import argparse
from symbol_validator import is_well_formed_ticker
from update_daily import count_invalid_bars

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
        expected_types = {
            "date": pl.Date,
            "open": pl.Float32,
            "high": pl.Float32,
            "low": pl.Float32,
            "close": pl.Float32,
            "volume": pl.Int64
        }
        
        for col, expected in expected_types.items():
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

def daily_parquet_path(ticker):
    """Path of the daily Parquet file of a well-formed *ticker*."""
    return os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "Data", "Daily", f"{ticker}.parquet"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("ticker", help="Ticker symbol to verify")
    parser.add_argument(
        "--json-diagnostics",
        action="store_true",
        help="Print one read-only JSON diagnostics object (schema_version 1) instead of the text report; exit code 1 on an error object.",
    )
    args = parser.parse_args()

    if args.json_diagnostics:
        import sys
        import data_quality_audit
        well_formed = is_well_formed_ticker(args.ticker)
        sys.exit(data_quality_audit.run_json_diagnostics(well_formed, daily_parquet_path(args.ticker) if well_formed else ""))

    if not is_well_formed_ticker(args.ticker):
        print(f"Error: Invalid ticker symbol: {args.ticker!r}")
        import sys
        sys.exit(1)
    
    data_path = daily_parquet_path(args.ticker)
    verify_parquet(data_path)
