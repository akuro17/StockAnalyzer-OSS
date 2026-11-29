"""Tests for the read-only OHLCV diagnostics (data_quality_audit.py) and verify_data.py --json-diagnostics."""

import contextlib
import datetime
import hashlib
import io
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np
import polars as pl

ROOT = Path(__file__).resolve().parents[1]
PYTHON_DIR = ROOT / "StockAnalyzer.Python"
sys.path.insert(0, str(PYTHON_DIR))
import data_quality_audit as audit  # noqa: E402
import update_daily  # noqa: E402
import verify_data  # noqa: E402

dataset = audit._dataset
D0 = datetime.date(2024, 1, 1)


def day(offset):
    return D0 + datetime.timedelta(days=offset)


def bar(offset, close, volume=1000, spread=1.0):
    """One valid bar whose close is *close* (open = close, high/low spread around it)."""
    return (day(offset), close, close + spread, max(close - spread, 0.01), close, volume)


def frame(rows):
    columns = list(zip(*rows)) if rows else [[], [], [], [], [], []]
    return pl.DataFrame(
        {
            "date": pl.Series(columns[0], dtype=pl.Date),
            "open": pl.Series(columns[1], dtype=pl.Float32),
            "high": pl.Series(columns[2], dtype=pl.Float32),
            "low": pl.Series(columns[3], dtype=pl.Float32),
            "close": pl.Series(columns[4], dtype=pl.Float32),
            "volume": pl.Series(columns[5], dtype=pl.Int64),
        }
    )


def daily_rows(closes, start=0):
    return [bar(start + i, c) for i, c in enumerate(closes)]


class AuditFrameTests(unittest.TestCase):
    def test_empty_frame(self):
        report = audit.audit_frame(frame([]), "x.parquet")
        self.assertEqual(report["schema_version"], 1)
        self.assertEqual(report["row_count"], 0)
        self.assertIsNone(report["date_min"])
        self.assertIsNone(report["date_max"])
        self.assertEqual(report["duplicate_date_count"], 0)
        self.assertTrue(report["is_strictly_monotonic_increasing"])
        self.assertEqual(report["invalid_bar_count"], 0)
        self.assertEqual(report["suspected_corp_action"]["count"], 0)
        self.assertEqual(report["calendar_gap"], {"modal_step_days": None, "max_gap_days": None, "flagged": False})

    def test_single_row(self):
        report = audit.audit_frame(frame([bar(0, 10.0)]), "x.parquet")
        self.assertEqual(report["row_count"], 1)
        self.assertEqual(report["date_min"], report["date_max"])
        self.assertTrue(report["is_strictly_monotonic_increasing"])
        self.assertEqual(report["non_positive_close_pairs"], 0)
        self.assertFalse(report["calendar_gap"]["flagged"])
        self.assertIsNone(report["calendar_gap"]["modal_step_days"])

    def test_all_flat_close_has_no_flags(self):
        report = audit.audit_frame(frame([(day(i), 5.0, 5.0, 5.0, 5.0, 10) for i in range(30)]), "x.parquet")
        self.assertEqual(report["invalid_bar_count"], 0)
        self.assertEqual(report["suspected_corp_action"]["count"], 0)
        self.assertFalse(report["calendar_gap"]["flagged"])
        self.assertEqual(report["calendar_gap"]["modal_step_days"], 1)

    def test_non_positive_close_is_invalid_and_pairs_skipped(self):
        rows = daily_rows([10.0, 10.0, 10.0])
        rows[1] = (day(1), 10.0, 11.0, 9.0, -1.0, 1000)
        report = audit.audit_frame(frame(rows), "x.parquet")
        self.assertEqual(report["invalid_bar_count"], 1)
        self.assertEqual(report["non_positive_close_pairs"], 2)  # (10,-1) and (-1,10)
        self.assertEqual(report["suspected_corp_action"]["count"], 0)  # a skipped pair never flags

    def test_duplicate_dates(self):
        rows = daily_rows([10.0, 10.0, 10.0])
        rows[2] = (day(1),) + rows[2][1:]
        report = audit.audit_frame(frame(rows), "x.parquet")
        self.assertEqual(report["duplicate_date_count"], 1)
        self.assertFalse(report["is_strictly_monotonic_increasing"])

    def test_unsorted_dates_are_not_monotonic_without_duplicates(self):
        rows = [bar(2, 10.0), bar(1, 10.0), bar(3, 10.0)]
        report = audit.audit_frame(frame(rows), "x.parquet")
        self.assertEqual(report["duplicate_date_count"], 0)
        self.assertFalse(report["is_strictly_monotonic_increasing"])

    def test_null_date_is_not_monotonic(self):
        data = frame(daily_rows([10.0, 10.0, 10.0])).with_columns(
            pl.when(pl.int_range(pl.len()) == 1).then(None).otherwise(pl.col("date")).alias("date"))
        report = audit.audit_frame(data, "x.parquet")
        self.assertFalse(report["is_strictly_monotonic_increasing"])
        self.assertEqual(report["columns"]["date"]["null_count"], 1)
        self.assertIsNone(report["columns"]["date"]["nan_count"])

    def test_nan_in_float_column_is_counted_and_invalid(self):
        rows = daily_rows([10.0, 10.0, 10.0])
        rows[1] = (day(1), 10.0, 11.0, 9.0, float("nan"), 1000)
        report = audit.audit_frame(frame(rows), "x.parquet")
        self.assertEqual(report["columns"]["close"]["nan_count"], 1)
        self.assertEqual(report["columns"]["close"]["null_count"], 0)
        self.assertEqual(report["invalid_bar_count"], 1)
        self.assertIsNone(report["columns"]["volume"]["nan_count"])
        self.assertEqual(report["non_positive_close_pairs"], 2)

    def test_split_threshold_boundary(self):
        below = audit.audit_frame(frame(daily_rows([100.0, 144.0, 144.0])), "x")
        above = audit.audit_frame(frame(daily_rows([100.0, 146.0, 146.0])), "x")
        self.assertEqual(below["suspected_corp_action"]["count"], 0)
        self.assertEqual(above["suspected_corp_action"]["count"], 1)
        self.assertEqual(above["suspected_corp_action"]["threshold"], dataset.SUSPECTED_CORP_ACTION_RETURN)
        self.assertEqual(above["suspected_corp_action"]["rows"][0]["date"], day(1).isoformat())
        self.assertAlmostEqual(above["suspected_corp_action"]["rows"][0]["return"], 0.46, places=6)

    def test_split_rows_are_capped_but_count_is_full(self):
        closes = [100.0, 200.0] * 6  # 11 transitions, every one beyond +-45%
        report = audit.audit_frame(frame(daily_rows(closes)), "x")
        corp = report["suspected_corp_action"]
        self.assertEqual(corp["count"], 11)
        self.assertEqual(len(corp["rows"]), update_daily.MAX_LOGGED_INVALID_BARS)
        self.assertGreater(corp["count"], len(corp["rows"]))
        self.assertEqual(corp["rows"][0]["date"], day(1).isoformat())  # first flagged bar, file order

    def test_gap_boundary_uses_dataset_rule(self):
        def with_hole(hole_days):
            rows = daily_rows([10.0] * 10) + daily_rows([10.0] * 10, start=9 + hole_days)
            return audit.audit_frame(frame(rows), "x")

        at_limit = with_hole(dataset.MIN_GAP_WARNING_DAYS)
        over_limit = with_hole(dataset.MIN_GAP_WARNING_DAYS + 1)
        self.assertEqual(at_limit["calendar_gap"]["max_gap_days"], dataset.MIN_GAP_WARNING_DAYS)
        self.assertFalse(at_limit["calendar_gap"]["flagged"])
        self.assertEqual(over_limit["calendar_gap"]["max_gap_days"], dataset.MIN_GAP_WARNING_DAYS + 1)
        self.assertTrue(over_limit["calendar_gap"]["flagged"])
        self.assertEqual(over_limit["calendar_gap"]["modal_step_days"], 1)

    def test_a_ten_day_closure_is_not_flagged(self):
        rows = daily_rows([10.0] * 10) + daily_rows([10.0] * 10, start=9 + 10)
        self.assertFalse(audit.audit_frame(frame(rows), "x")["calendar_gap"]["flagged"])

    def test_flags_agree_with_dataset_warning_functions(self):
        cases = [
            daily_rows([100.0, 100.0, 100.0]),
            daily_rows([100.0, 146.0, 146.0]),
            daily_rows([100.0, 50.0, 50.0]),
            daily_rows([100.0, 200.0, 100.0, 200.0]),
            daily_rows([10.0] * 10) + daily_rows([10.0] * 10, start=9 + 40),
            daily_rows([10.0] * 10) + daily_rows([10.0] * 10, start=9 + 30),
            daily_rows([10.0, 10.0]),
        ]
        for rows in cases:
            data = frame(rows)
            report = audit.audit_frame(data, "x")
            close = data["close"].cast(pl.Float64).to_numpy()
            dates = data["date"].to_numpy()
            self.assertEqual(report["suspected_corp_action"]["count"] > 0, dataset._corp_action_warning("T", close) is not None, rows)
            self.assertEqual(report["calendar_gap"]["flagged"], dataset._date_gap_warning("T", dates) is not None, rows)

    def test_invalid_bar_count_matches_update_daily(self):
        rows = daily_rows([10.0, 10.0, 10.0])
        rows[0] = (day(0), 10.0, 9.0, 11.0, 10.0, 1000)  # high < low
        data = frame(rows)
        self.assertEqual(audit.audit_frame(data, "x")["invalid_bar_count"], update_daily.count_invalid_bars(data))

    def test_missing_ohlcv_columns_give_null_invalid_count(self):
        data = frame(daily_rows([10.0, 10.0])).drop("volume")
        report = audit.audit_frame(data, "x")
        self.assertIsNone(report["invalid_bar_count"])
        self.assertNotIn("volume", report["columns"])

    def test_missing_date_column(self):
        data = frame(daily_rows([10.0, 10.0])).drop("date")
        report = audit.audit_frame(data, "x")
        self.assertIsNone(report["duplicate_date_count"])
        self.assertIsNone(report["is_strictly_monotonic_increasing"])
        self.assertFalse(report["calendar_gap"]["flagged"])

    def test_report_is_strict_json(self):
        text = audit.render(audit.audit_frame(frame(daily_rows([100.0, 200.0, 100.0])), "x"))
        self.assertEqual(json.loads(text)["schema_version"], 1)
        self.assertNotIn("\n", text)


class AuditFileTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.dir = Path(self._tmp.name)

    def tearDown(self):
        self._tmp.cleanup()

    def _write(self, rows, name="T.parquet"):
        path = self.dir / name
        frame(rows).write_parquet(path)
        return path

    @staticmethod
    def _sha(path):
        return hashlib.sha256(path.read_bytes()).hexdigest()

    def test_parquet_is_not_modified(self):
        path = self._write(daily_rows([100.0, 200.0, 100.0, 200.0]))
        before = self._sha(path)
        mtime = path.stat().st_mtime_ns
        audit.audit_parquet(path)
        self.assertEqual(self._sha(path), before)
        self.assertEqual(path.stat().st_mtime_ns, mtime)
        self.assertEqual(sorted(p.name for p in self.dir.iterdir()), ["T.parquet"])

    def test_report_names_the_file_not_the_directory(self):
        report = audit.audit_parquet(self._write(daily_rows([10.0, 10.0])))
        self.assertEqual(report["path"], "T.parquet")

    def test_missing_file(self):
        self.assertEqual(audit.audit_parquet(self.dir / "none.parquet"), {"schema_version": 1, "error": "file_not_found"})

    def test_unreadable_file(self):
        path = self.dir / "bad.parquet"
        path.write_bytes(b"not a parquet file")
        self.assertEqual(audit.audit_parquet(path), {"schema_version": 1, "error": "read_failed"})

    def test_run_json_diagnostics_writes_exactly_one_json_line(self):
        out = io.StringIO()
        code = audit.run_json_diagnostics(True, self._write(daily_rows([10.0, 10.0])), out)
        lines = out.getvalue().splitlines()
        self.assertEqual(code, 0)
        self.assertEqual(len(lines), 1)
        self.assertEqual(json.loads(lines[0])["row_count"], 2)

    def test_run_json_diagnostics_error_exit_codes(self):
        out = io.StringIO()
        self.assertEqual(audit.run_json_diagnostics(True, self.dir / "none.parquet", out), 1)
        self.assertEqual(json.loads(out.getvalue()), {"schema_version": 1, "error": "file_not_found"})
        out = io.StringIO()
        self.assertEqual(audit.run_json_diagnostics(False, "", out), 1)
        self.assertEqual(json.loads(out.getvalue()), {"schema_version": 1, "error": "invalid_ticker"})


class VerifyDataCliTests(unittest.TestCase):
    @staticmethod
    def _run(*args):
        return subprocess.run([sys.executable, str(PYTHON_DIR / "verify_data.py"), *args], capture_output=True, text=True, encoding="utf-8", timeout=120)

    def test_default_mode_invalid_ticker_output_and_exit_code_unchanged(self):
        result = self._run("bad/ticker")
        self.assertEqual(result.returncode, 1)
        self.assertEqual(result.stdout, "Error: Invalid ticker symbol: 'bad/ticker'\n")

    def test_default_mode_missing_file_output_unchanged(self):
        result = self._run("ZZZNOFILEZZZ")
        self.assertEqual(result.returncode, 0)  # legacy: only an invalid ticker exits with 1
        self.assertTrue(result.stdout.startswith("Verifying: "))
        self.assertTrue(result.stdout.endswith("Error: File not found.\n"))
        self.assertNotIn("schema_version", result.stdout)

    def test_json_mode_invalid_ticker(self):
        result = self._run("bad/ticker", "--json-diagnostics")
        self.assertEqual(result.returncode, 1)
        self.assertEqual(result.stdout, '{"schema_version":1,"error":"invalid_ticker"}\n')

    def test_json_mode_missing_file_prints_only_json(self):
        result = self._run("ZZZNOFILEZZZ", "--json-diagnostics")
        self.assertEqual(result.returncode, 1)
        self.assertEqual(result.stdout, '{"schema_version":1,"error":"file_not_found"}\n')

    def test_default_mode_text_report_for_a_file_has_no_json(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "T.parquet"
            frame(daily_rows([10.0, 11.0])).write_parquet(path)
            buffer = io.StringIO()
            with contextlib.redirect_stdout(buffer):
                self.assertTrue(verify_data.verify_parquet(str(path)))
        text = buffer.getvalue()
        self.assertTrue(text.startswith("Verifying: "))
        self.assertIn("Row count: 2", text)
        self.assertIn("Invalid OHLCV bars: 0", text)
        self.assertNotIn("schema_version", text)

    def test_daily_parquet_path_formula(self):
        expected = (ROOT / "Data" / "Daily" / "AAPL.parquet").resolve()
        self.assertEqual(Path(verify_data.daily_parquet_path("AAPL")).resolve(), expected)


if __name__ == "__main__":
    unittest.main()
