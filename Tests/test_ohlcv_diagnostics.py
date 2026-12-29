import contextlib
import datetime
import io
import logging
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import pandas as pd
import polars as pl

PYTHON_ROOT = Path(__file__).resolve().parents[1] / "StockAnalyzer.Python"
if str(PYTHON_ROOT) not in sys.path:
    sys.path.insert(0, str(PYTHON_ROOT))

import data_provider  # noqa: E402
import update_daily  # noqa: E402
import verify_data  # noqa: E402


def _make_yfinance_frame(rows):
    index = pd.DatetimeIndex([r["date"] for r in rows], name="Date")
    data = {
        ("Open", "AAA"): [r["open"] for r in rows],
        ("High", "AAA"): [r["high"] for r in rows],
        ("Low", "AAA"): [r["low"] for r in rows],
        ("Close", "AAA"): [r["close"] for r in rows],
        ("Volume", "AAA"): [r["volume"] for r in rows],
        ("Adj Close", "AAA"): [r["close"] for r in rows],
        ("Dividends", "AAA"): [0.0 for _ in rows],
        ("Stock Splits", "AAA"): [0.0 for _ in rows],
    }
    frame = pd.DataFrame(data, index=index)
    frame.columns = pd.MultiIndex.from_tuples(frame.columns)
    return frame


class _FakeYf:
    def __init__(self, df):
        self._df = df

    def download(self, symbol, **kwargs):
        return self._df


class _ScriptedUpdateProvider:
    def __init__(self, df_pd):
        self._df_pd = df_pd

    def get_daily_data(self, symbol, start_ts=0, end_ts=None, delay=None, auto_adjust=False):
        return self._df_pd


OHLC_COLUMNS = ["open", "high", "low", "close"]
_NAN = float("nan")

# (provider row, expected stored open/high/low/close): open falls back to close, then a missing high/low takes the
# larger/smaller of open and close, the rule the C# Parquet readers apply.
IMPUTATION_CASES = [
    ({"date": "2025-01-02", "open": 105.0, "high": _NAN, "low": 99.0, "close": 100.0, "volume": 10.0},
     (105.0, 105.0, 99.0, 100.0)),
    ({"date": "2025-01-03", "open": 101.0, "high": 103.0, "low": _NAN, "close": 102.0, "volume": 10.0},
     (101.0, 103.0, 101.0, 102.0)),
    ({"date": "2025-01-06", "open": 100.0, "high": _NAN, "low": _NAN, "close": 110.0, "volume": 10.0},
     (100.0, 110.0, 100.0, 110.0)),
    ({"date": "2025-01-07", "open": _NAN, "high": _NAN, "low": _NAN, "close": 50.0, "volume": 10.0},
     (50.0, 50.0, 50.0, 50.0)),
]


class TestOhlcvIngestionDiagnostics(unittest.TestCase):
    def test_missing_ohl_and_volume_imputation_emits_warning_with_counts_and_samples(self):
        nan = float("nan")
        yf_df = _make_yfinance_frame([
            {"date": "2025-01-02", "open": 100.0, "high": nan, "low": 98.0, "close": 101.0, "volume": 1000.0},
            {"date": "2025-01-03", "open": 101.0, "high": 103.0, "low": nan, "close": 102.0, "volume": nan},
            {"date": "2025-01-06", "open": 102.0, "high": 104.0, "low": 101.0, "close": 103.0, "volume": 1200.0},
        ])
        provider = data_provider.StockDataProvider()
        provider.yf = _FakeYf(yf_df)

        with mock.patch.object(data_provider.time, "sleep", lambda *_: None):
            with self.assertLogs(level="WARNING") as captured:
                result = provider.get_daily_data("AAA", start_ts=0)

        self.assertIsNotNone(result)
        self.assertEqual(len(result), 3)
        self.assertEqual(float(result.iloc[0]["high"]), 101.0)
        self.assertEqual(float(result.iloc[1]["low"]), 101.0)
        self.assertEqual(float(result.iloc[1]["volume"]), 0.0)

        msg = "\n".join(r.getMessage() for r in captured.records if r.levelno == logging.WARNING)
        self.assertIn("AAA", msg)
        self.assertIn("missing O/H/L imputed (open from close, high/low from max/min of open and close) in 2 row(s)", msg)
        self.assertIn("missing volume filled with 0 in 1 row(s)", msg)
        self.assertIn("2025-01-02", msg)
        self.assertIn("2025-01-03", msg)

    def test_provider_imputes_missing_high_low_from_the_open_close_body(self):
        provider = data_provider.StockDataProvider()
        provider.yf = _FakeYf(_make_yfinance_frame([row for row, _ in IMPUTATION_CASES]))

        with mock.patch.object(data_provider.time, "sleep", lambda *_: None):
            with self.assertLogs(level="WARNING"):
                result = provider.get_daily_data("AAA", start_ts=0)

        actual = [tuple(float(result.iloc[i][c]) for c in OHLC_COLUMNS) for i in range(len(result))]
        self.assertEqual(actual, [expected for _, expected in IMPUTATION_CASES])

    def test_normalize_downloaded_frame_imputes_the_same_values_and_yields_no_invalid_bar(self):
        provider_frame = pd.DataFrame([row for row, _ in IMPUTATION_CASES])
        provider_frame["date"] = pd.to_datetime(provider_frame["date"])

        frame = update_daily.normalize_downloaded_frame(provider_frame)

        self.assertEqual(frame.select(OHLC_COLUMNS).rows(), [expected for _, expected in IMPUTATION_CASES])
        self.assertTrue(update_daily.filter_invalid_bars(frame).is_empty())

    def test_warn_invalid_bars_returns_exact_count_and_validate_resync_warns_non_destructively(self):
        stored_dates = pl.Series("date", [datetime.date(2025, 1, 2), datetime.date(2025, 1, 3)], dtype=pl.Date)
        frame = (
            pl.DataFrame({
                "date": [datetime.date(2025, 1, 2), datetime.date(2025, 1, 3)],
                "open": [100.0, 100.0],
                "high": [105.0, 99.0],   # bar 2 violates High < Low and High < Open/Close
                "low": [95.0, 101.0],
                "close": [102.0, 100.0],
                "volume": [1000, -5],
                "adj_close": [102.0, 100.0],
                "dividends": [0.0, 0.0],
                "stock_splits": [0.0, 0.0],
            })
            .with_columns([pl.col(c).cast(pl.Float32) for c in ("open", "high", "low", "close")])
            .with_columns([pl.col("volume").cast(pl.Int64)] + [pl.col(c).cast(pl.Float64) for c in data_provider.CORPORATE_ACTION_COLUMNS])
        )

        with self.assertLogs(level="WARNING") as captured_warn:
            invalid_count = update_daily.warn_invalid_bars("AAA", frame)
        self.assertEqual(invalid_count, 1)
        self.assertEqual(len(captured_warn.records), 1)

        with tempfile.TemporaryDirectory() as tmpdir:
            parquet_path = Path(tmpdir) / "AAA.parquet"
            frame.write_parquet(parquet_path)

            problems = update_daily.validate_resync_file(str(parquet_path), stored_dates)

            self.assertEqual(len(problems), 1)
            self.assertIn("1 invalid OHLCV bar(s) present in resynced frame", problems[0])

    def test_verify_data_prints_invalid_ohlcv_bar_count(self):
        frame = (
            pl.DataFrame({
                "date": [datetime.date(2025, 1, 2), datetime.date(2025, 1, 3), datetime.date(2025, 1, 6)],
                "open": [100.0, 100.0, 100.0],
                "high": [105.0, 95.0, 102.0],  # bar 2: High < Open/Low/Close
                "low": [95.0, 98.0, 99.0],
                "close": [102.0, 100.0, -1.0],  # bar 3: non-positive close & Low > Close
                "volume": [1000, 500, 100],
            })
            .with_columns([pl.col(c).cast(pl.Float32) for c in ("open", "high", "low", "close")])
            .with_columns(pl.col("volume").cast(pl.Int64))
        )

        with tempfile.TemporaryDirectory() as tmpdir:
            parquet_path = Path(tmpdir) / "BAD.parquet"
            frame.write_parquet(parquet_path)

            stdout = io.StringIO()
            with contextlib.redirect_stdout(stdout):
                ok = verify_data.verify_parquet(str(parquet_path))

        self.assertTrue(ok)
        self.assertIn("Invalid OHLCV bars: 2", stdout.getvalue())

    def test_update_daily_main_logs_run_level_summary(self):
        with tempfile.TemporaryDirectory() as tmpdir:
            df_pd = pd.DataFrame({
                "date": pd.to_datetime(["2025-01-02", "2025-01-03"]),
                "open": [100.0, 100.0],
                "high": [105.0, 98.0],   # bar 2 invalid: High < Low/Open/Close
                "low": [95.0, 99.0],
                "close": [101.0, 100.0],
                "volume": [1000.0, 1000.0],
                "adj_close": [101.0, 100.0],
                "dividends": [0.0, 0.0],
                "stock_splits": [0.0, 0.0],
            })
            provider = _ScriptedUpdateProvider(df_pd)

            with mock.patch.object(update_daily, "DATA_ROOT", tmpdir), \
                 mock.patch.object(update_daily, "StockDataProvider", return_value=provider), \
                 mock.patch.object(sys, "argv", ["update_daily.py", "--ticker", "AAA"]):
                with self.assertLogs(level="INFO") as captured:
                    with self.assertRaises(SystemExit) as cm:
                        update_daily.main()

            self.assertEqual(cm.exception.code, 1)
            msgs = "\n".join(r.getMessage() for r in captured.records)
            self.assertIn("tickers_updated=0", msgs)
            self.assertIn("total_invalid_bars=1", msgs)
            self.assertIn("tickers_with_invalid_bars=1", msgs)
            self.assertIn("invalid candidates refused before publication", msgs)

    def test_write_paths_never_call_or_reference_warn_invalid_bars(self):
        import ast

        source_path = PYTHON_ROOT / "update_daily.py"
        tree = ast.parse(source_path.read_text(encoding="utf-8"))
        forbidden_callers = {
            "prepare_ticker",
            "fetch_split_resync_frame",
            "prepare_daily_stage",
            "publish_ticker",
            "_update_ticker_impl",
            "update_ticker",
            "run_daily_update",
        }
        refs_found = []
        for node in tree.body:
            if isinstance(node, ast.FunctionDef) and node.name in forbidden_callers:
                for child in ast.walk(node):
                    if isinstance(child, ast.Name) and child.id == "warn_invalid_bars":
                        refs_found.append(node.name)
        self.assertEqual(refs_found, [])

        with tempfile.TemporaryDirectory() as tmpdir:
            df_pd = pd.DataFrame({
                "date": pd.to_datetime(["2025-01-02", "2025-01-03"]),
                "open": [100.0, 100.0],
                "high": [105.0, 106.0],
                "low": [95.0, 99.0],
                "close": [101.0, 104.0],
                "volume": [1000.0, 1000.0],
                "adj_close": [101.0, 104.0],
                "dividends": [0.0, 0.0],
                "stock_splits": [0.0, 0.0],
            })
            provider = _ScriptedUpdateProvider(df_pd)

            def _forbid(*args, **kwargs):
                raise AssertionError("warn_invalid_bars must never be called by write paths")

            with mock.patch.object(update_daily, "DATA_ROOT", tmpdir), \
                 mock.patch.object(update_daily, "warn_invalid_bars", side_effect=_forbid):
                invalid_bars = update_daily.update_ticker(provider, "AAA")
            self.assertEqual(invalid_bars, 0)
            self.assertTrue((Path(tmpdir) / "AAA.parquet").is_file())

    def test_warn_invalid_bars_respects_continuous_futures_and_non_finite(self):
        futures_neg = (
            pl.DataFrame({
                "date": [datetime.date(2025, 1, 2)],
                "open": [-5.0],
                "high": [-1.0],
                "low": [-6.0],
                "close": [-2.0],
                "volume": [10],
            })
            .with_columns([pl.col(c).cast(pl.Float32) for c in ("open", "high", "low", "close")])
            .with_columns(pl.col("volume").cast(pl.Int64))
        )
        self.assertEqual(update_daily.warn_invalid_bars("CL=F", futures_neg), 0)

        futures_nan = (
            pl.DataFrame({
                "date": [datetime.date(2025, 1, 2)],
                "open": [-5.0],
                "high": [-1.0],
                "low": [-6.0],
                "close": [float("nan")],
                "volume": [10],
            })
            .with_columns([pl.col(c).cast(pl.Float32) for c in ("open", "high", "low", "close")])
            .with_columns(pl.col("volume").cast(pl.Int64))
        )
        with self.assertLogs(level="WARNING"):
            self.assertEqual(update_daily.warn_invalid_bars("CL=F", futures_nan), 1)

    def test_publish_ticker_reconciles_quarantine_and_fails_on_corrupt_manifest(self):
        import json
        import ohlc_quarantine

        with tempfile.TemporaryDirectory() as tmpdir:
            daily_dir = Path(tmpdir) / "Daily"
            quarantine_dir = Path(tmpdir) / "Quarantine"
            daily_dir.mkdir(parents=True)
            quarantine_dir.mkdir(parents=True)
            manifest = Path(ohlc_quarantine.manifest_path(daily_dir))
            ohlc_quarantine.save_manifest(
                manifest,
                {
                    "AAA": {
                        "symbol": "AAA",
                        "dailyFileSizeBytes": 1,
                        "dailyLastWriteTimeUtcTicks": 1,
                        "invalidBarCount": 1,
                        "nonMonotonicBarCount": 0,
                        "firstInvalidDate": None,
                        "reasonCodes": ["NonPositivePrice"],
                        "detectedAtUtc": "2026-12-29T00:00:00Z",
                    }
                },
            )
            df_pd = pd.DataFrame({
                "date": pd.to_datetime(["2025-01-02", "2025-01-03"]),
                "open": [100.0, 101.0],
                "high": [105.0, 106.0],
                "low": [95.0, 99.0],
                "close": [101.0, 104.0],
                "volume": [1000.0, 1000.0],
                "adj_close": [101.0, 104.0],
                "dividends": [0.0, 0.0],
                "stock_splits": [0.0, 0.0],
            })
            provider = _ScriptedUpdateProvider(df_pd)

            with mock.patch.object(update_daily, "DATA_ROOT", str(daily_dir)):
                invalid_bars = update_daily.update_ticker(provider, "AAA")
            self.assertEqual(invalid_bars, 0)
            self.assertEqual(ohlc_quarantine.load_manifest(manifest), {})

            manifest.write_text("{corrupt-json", encoding="utf-8")
            with mock.patch.object(update_daily, "DATA_ROOT", str(daily_dir)):
                with self.assertRaises(ohlc_quarantine.QuarantineManifestCorruptError):
                    update_daily.update_ticker(provider, "AAA")


if __name__ == "__main__":
    unittest.main()
