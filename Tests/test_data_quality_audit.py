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

    def test_ohlcv_columns_is_the_dataset_definition(self):
        self.assertIs(audit.OHLCV_COLUMNS, dataset.OHLCV_COLUMNS)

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


NEUTRAL_GAP = {"modal_step_days": None, "max_gap_days": None, "flagged": False}


def jump_frame():
    """Four valid bars with one +46% close step (one suspected corporate action) so the sections that stay computable have non-trivial values."""
    return frame(daily_rows([100.0, 146.0, 146.0, 146.0]))


def corp_empty():
    return {"threshold": dataset.SUSPECTED_CORP_ACTION_RETURN, "count": 0, "rows": []}


class SchemaTypeTests(unittest.TestCase):
    """dtype / type_ok / schema_ok and the explicit dtype guards (plan WebaiSmcPyAuditReview1130 Run 2)."""

    def test_expected_dtypes_give_all_ok(self):
        data = jump_frame().with_columns(pl.lit(0.0).cast(pl.Float64).alias("adj_close"))
        report = audit.audit_frame(data, "x")
        self.assertTrue(report["schema_ok"])
        for name in update_daily.EXPECTED_DAILY_DTYPES:
            self.assertTrue(report["columns"][name]["type_ok"], name)
        self.assertEqual(report["columns"]["close"]["dtype"], "Float32")
        self.assertEqual(report["columns"]["date"]["dtype"], "Date")
        self.assertEqual(report["columns"]["volume"]["dtype"], "Int64")
        self.assertEqual(report["columns"]["adj_close"]["dtype"], "Float64")
        self.assertIsNone(report["columns"]["adj_close"]["type_ok"])  # no expected type: not checked
        self.assertEqual(list(report["columns"]["close"]), ["null_count", "nan_count", "dtype", "type_ok"])
        self.assertEqual(list(report).index("schema_ok"), list(report).index("columns") + 1)

    def test_float64_close_is_flagged_and_the_rest_is_still_computed(self):
        data = jump_frame().with_columns(pl.col("close").cast(pl.Float64))
        report = audit.audit_frame(data, "x")
        self.assertFalse(report["columns"]["close"]["type_ok"])
        self.assertTrue(all(report["columns"][n]["type_ok"] for n in update_daily.EXPECTED_DAILY_DTYPES if n != "close"))
        self.assertFalse(report["schema_ok"])
        self.assertEqual(report["invalid_bar_count"], 0)
        self.assertEqual(report["suspected_corp_action"]["count"], 1)

    def test_a_schema_mismatch_keeps_exit_code_zero(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "T.parquet"
            jump_frame().with_columns(pl.col("close").cast(pl.Float64)).write_parquet(path)
            out = io.StringIO()
            self.assertEqual(audit.run_json_diagnostics(True, path, out), 0)
            parsed = json.loads(out.getvalue())
        self.assertFalse(parsed["schema_ok"])
        self.assertFalse(parsed["columns"]["close"]["type_ok"])

    def test_int32_volume_is_flagged(self):
        report = audit.audit_frame(jump_frame().with_columns(pl.col("volume").cast(pl.Int32)), "x")
        self.assertFalse(report["columns"]["volume"]["type_ok"])
        self.assertFalse(report["schema_ok"])
        self.assertEqual(report["invalid_bar_count"], 0)

    def test_datetime_date_is_flagged_but_measured(self):
        report = audit.audit_frame(jump_frame().with_columns(pl.col("date").cast(pl.Datetime("us"))), "x")
        self.assertFalse(report["columns"]["date"]["type_ok"])
        self.assertFalse(report["schema_ok"])
        self.assertTrue(report["is_strictly_monotonic_increasing"])
        self.assertTrue(report["date_min"].startswith(day(0).isoformat()))

    def test_missing_expected_column_is_absent_from_columns_and_fails_the_schema(self):
        report = audit.audit_frame(jump_frame().drop("volume"), "x")
        self.assertNotIn("volume", report["columns"])
        self.assertFalse(report["schema_ok"])
        self.assertIsNone(report["invalid_bar_count"])

    def test_empty_frame_with_the_expected_dtypes_is_schema_ok(self):
        self.assertTrue(audit.audit_frame(frame([]), "x")["schema_ok"])

    def test_string_close_nulls_only_what_depends_on_it(self):
        report = audit.audit_frame(jump_frame().with_columns(pl.col("close").cast(pl.String)), "x")
        self.assertFalse(report["columns"]["close"]["type_ok"])
        self.assertFalse(report["schema_ok"])
        self.assertIsNone(report["invalid_bar_count"])
        self.assertIsNone(report["non_positive_close_pairs"])
        self.assertEqual(report["suspected_corp_action"], corp_empty())
        self.assertEqual(report["date_min"], day(0).isoformat())
        self.assertTrue(report["is_strictly_monotonic_increasing"])

    def test_string_open_high_low_volume_null_only_the_invalid_bar_count(self):
        for name in ("open", "high", "low", "volume"):
            with self.subTest(column=name):
                report = audit.audit_frame(jump_frame().with_columns(pl.col(name).cast(pl.String)), "x")
                self.assertFalse(report["columns"][name]["type_ok"])
                self.assertFalse(report["schema_ok"])
                self.assertIsNone(report["invalid_bar_count"])
                self.assertEqual(report["non_positive_close_pairs"], 0)
                self.assertEqual(report["suspected_corp_action"]["count"], 1)
                self.assertEqual(report["suspected_corp_action"]["rows"][0]["date"], day(1).isoformat())

    def test_non_date_date_column_is_neutral_but_counts_duplicates(self):
        for dtype in (pl.String, pl.Int64):
            with self.subTest(dtype=str(dtype)):
                report = audit.audit_frame(jump_frame().with_columns(pl.col("date").cast(dtype)), "x")
                self.assertFalse(report["columns"]["date"]["type_ok"])
                self.assertFalse(report["schema_ok"])
                self.assertIsNone(report["date_min"])
                self.assertIsNone(report["date_max"])
                self.assertEqual(report["duplicate_date_count"], 0)
                self.assertIsNone(report["is_strictly_monotonic_increasing"])
                self.assertEqual(report["calendar_gap"], NEUTRAL_GAP)
                self.assertEqual(report["invalid_bar_count"], 0)
                self.assertEqual(report["suspected_corp_action"]["count"], 1)
                self.assertIsNone(report["suspected_corp_action"]["rows"][0]["date"])
                json.loads(audit.render(report))

    def test_non_date_date_column_counts_duplicates(self):
        data = jump_frame().with_columns(pl.col("date").cast(pl.String))
        data = data.with_columns(pl.when(pl.int_range(pl.len()) == 3).then(pl.col("date").first()).otherwise(pl.col("date")).alias("date"))
        self.assertEqual(audit.audit_frame(data, "x")["duplicate_date_count"], 1)

    def test_numeric_but_unexpected_dtypes_are_not_guarded(self):
        """Float64 close, Int32 volume, Datetime date must compute exactly what the expected dtypes give (the guards never hide a numeric result)."""
        base = audit.audit_frame(jump_frame(), "x")
        other = audit.audit_frame(
            jump_frame().with_columns(pl.col("close").cast(pl.Float64), pl.col("volume").cast(pl.Int32), pl.col("date").cast(pl.Datetime("us"))), "x")
        for key in ("invalid_bar_count", "non_positive_close_pairs", "duplicate_date_count", "is_strictly_monotonic_increasing", "calendar_gap"):
            self.assertEqual(other[key], base[key], key)
        self.assertEqual(other["suspected_corp_action"]["count"], base["suspected_corp_action"]["count"])
        self.assertEqual(other["suspected_corp_action"]["rows"][0]["return"], base["suspected_corp_action"]["rows"][0]["return"])
        self.assertTrue(other["suspected_corp_action"]["rows"][0]["date"].startswith(day(1).isoformat()))
        self.assertEqual([n for n, c in other["columns"].items() if c["type_ok"] is False], ["date", "close", "volume"])

    def test_string_close_with_one_row_is_null_not_zero(self):
        """The dtype check runs before the row-count check: a single row with a non-numeric close is 'not computable' (null), never 0."""
        report = audit.audit_frame(frame([bar(0, 10.0)]).with_columns(pl.col("close").cast(pl.String)), "x")
        self.assertIsNone(report["non_positive_close_pairs"])
        self.assertEqual(report["suspected_corp_action"], corp_empty())
        self.assertEqual(audit.audit_frame(frame([bar(0, 10.0)]), "x")["non_positive_close_pairs"], 0)

    def test_unsigned_integer_volume_is_computed_not_guarded(self):
        report = audit.audit_frame(jump_frame().with_columns(pl.col("volume").cast(pl.UInt32)), "x")
        self.assertEqual(report["invalid_bar_count"], 0)
        self.assertFalse(report["columns"]["volume"]["type_ok"])

    def test_boolean_volume_is_guarded(self):
        report = audit.audit_frame(jump_frame().with_columns(pl.col("volume").cast(pl.Boolean)), "x")
        self.assertIsNone(report["invalid_bar_count"])
        self.assertFalse(report["columns"]["volume"]["type_ok"])
        self.assertEqual(report["suspected_corp_action"]["count"], 1)

    def test_time_zone_aware_datetime_date_is_measured(self):
        data = jump_frame().with_columns(pl.col("date").cast(pl.Datetime("us")).dt.replace_time_zone("UTC"))
        report = audit.audit_frame(data, "x")
        self.assertFalse(report["columns"]["date"]["type_ok"])
        self.assertTrue(report["is_strictly_monotonic_increasing"])
        self.assertEqual(report["calendar_gap"]["modal_step_days"], 1)
        json.loads(audit.render(report))

    def test_expected_dtype_table_is_immutable(self):
        with self.assertRaises(TypeError):
            update_daily.EXPECTED_DAILY_DTYPES["close"] = pl.Float64

    def test_writer_output_has_the_expected_dtypes(self):
        """Parity 1: the dtypes `normalize_downloaded_frame` writes are the ones EXPECTED_DAILY_DTYPES names."""
        import pandas as pd

        provider = pd.DataFrame({
            "date": pd.to_datetime([D0, day(1)]),
            "open": [10.0, 11.0], "high": [11.0, 12.0], "low": [9.0, 10.0], "close": [10.5, 11.5], "volume": [100.0, 200.0],
        })
        written = update_daily.normalize_downloaded_frame(provider)
        self.assertEqual({name: written.schema[name] for name in update_daily.EXPECTED_DAILY_DTYPES}, update_daily.EXPECTED_DAILY_DTYPES)

    def test_expected_dtype_keys_match_the_training_ohlcv_columns(self):
        """Parity 2: the OHLCV keys of the dtype table are exactly the training OHLCV columns (same names, same order), without importing training code into update_daily."""
        self.assertEqual(tuple(name for name in update_daily.EXPECTED_DAILY_DTYPES if name != "date"), dataset.OHLCV_COLUMNS)
        self.assertEqual(list(update_daily.EXPECTED_DAILY_DTYPES)[0], "date")

    def test_text_report_type_lines_are_unchanged(self):
        """The text report prints one line per expected column, in table order, with the wording it always had."""
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "T.parquet"
            jump_frame().with_columns(pl.col("close").cast(pl.Float64)).write_parquet(path)
            buffer = io.StringIO()
            with contextlib.redirect_stdout(buffer):
                self.assertTrue(verify_data.verify_parquet(str(path)))
        type_lines = [line for line in buffer.getvalue().splitlines() if line.startswith(("OK: ", "Warning: "))]
        self.assertEqual(type_lines, [
            "OK: date is Date",
            "OK: open is Float32",
            "OK: high is Float32",
            "OK: low is Float32",
            "Warning: Column 'close' type mismatch. Expected Float32, got Float64",
            "OK: volume is Int64",
        ])
        self.assertNotIn("schema_ok", buffer.getvalue())

    def test_report_with_the_new_keys_is_strict_single_line_json(self):
        text = audit.render(audit.audit_frame(jump_frame().with_columns(pl.col("close").cast(pl.String)), "x"))
        self.assertNotIn("\n", text)
        parsed = json.loads(text)
        self.assertEqual(parsed["schema_version"], 1)
        self.assertIs(parsed["schema_ok"], False)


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

    def test_audit_all_daily_dry_run_and_sync_quarantine(self):
        import ohlc_quarantine

        with tempfile.TemporaryDirectory() as tmp:
            daily_dir = Path(tmp) / "Daily"
            daily_dir.mkdir(parents=True)
            frame(daily_rows([10.0, 11.0])).write_parquet(daily_dir / "AAA.parquet")
            frame([(day(0), 10.0, 11.0, 9.0, -1.0, 100)]).write_parquet(daily_dir / "7203-T.parquet")
            frame([(day(0), -5.0, -1.0, -6.0, -2.0, 10)]).write_parquet(daily_dir / "CL=F.parquet")

            dry = audit.audit_all_daily(daily_dir, sync_quarantine=False)
            self.assertEqual(dry["scanned_count"], 3)
            self.assertEqual(dry["invalid_ticker_count"], 1)
            self.assertFalse(dry["quarantine_synced"])
            self.assertEqual([e["symbol"] for e in dry["entries"]], ["7203-T"])
            m_path = Path(ohlc_quarantine.manifest_path(daily_dir))
            self.assertFalse(m_path.exists())

            synced = audit.audit_all_daily(daily_dir, sync_quarantine=True)
            self.assertTrue(synced["quarantine_synced"])
            self.assertTrue(m_path.exists())
            self.assertIn("7203-T", ohlc_quarantine.load_manifest(m_path))

            frame(daily_rows([100.0, 101.0])).write_parquet(daily_dir / "7203-T.parquet")
            reconciled = audit.audit_all_daily(daily_dir, sync_quarantine=True)
            self.assertEqual(reconciled["invalid_ticker_count"], 0)
            self.assertEqual(ohlc_quarantine.load_manifest(m_path), {})

    def test_verify_data_audit_all_cli(self):
        import os

        with tempfile.TemporaryDirectory() as tmp:
            daily_dir = Path(tmp) / "Daily"
            daily_dir.mkdir(parents=True)
            frame(daily_rows([10.0, 11.0])).write_parquet(daily_dir / "AAA.parquet")
            frame([(day(0), 10.0, 11.0, 9.0, -1.0, 100)]).write_parquet(daily_dir / "BAD.parquet")

            env = dict(os.environ)
            env["SA_DATA_ROOT"] = str(daily_dir)
            result = subprocess.run(
                [sys.executable, str(PYTHON_DIR / "verify_data.py"), "--audit-all"],
                capture_output=True,
                text=True,
                encoding="utf-8",
                env=env,
                timeout=120,
            )
            self.assertEqual(result.returncode, 0, result.stderr)
            payload = json.loads(result.stdout)
            self.assertEqual(payload["scanned_count"], 2)
            self.assertEqual(payload["invalid_ticker_count"], 1)
            self.assertEqual(payload["entries"][0]["symbol"], "BAD")
            self.assertFalse((Path(tmp) / "Quarantine" / "ohlc_quarantine.json").exists())

    def test_quarantine_preserves_unsuffixed_numeric_symbol_key(self):
        import ohlc_quarantine

        with tempfile.TemporaryDirectory() as tmp:
            daily_dir = Path(tmp) / "Daily"
            daily_dir.mkdir(parents=True)
            frame([(day(0), 10.0, 11.0, 9.0, -1.0, 100)]).write_parquet(daily_dir / "7203.parquet")

            synced = audit.audit_all_daily(daily_dir, sync_quarantine=True)
            self.assertEqual([e["symbol"] for e in synced["entries"]], ["7203"])
            m_path = Path(ohlc_quarantine.manifest_path(daily_dir))
            entries = ohlc_quarantine.load_manifest(m_path)
            self.assertIn("7203", entries)
            self.assertNotIn("7203-T", entries)

    def test_verify_data_audit_all_with_data_dir_option(self):
        import os

        with tempfile.TemporaryDirectory() as tmp:
            daily_dir = Path(tmp) / "Daily"
            daily_dir.mkdir(parents=True)
            frame([(day(0), 10.0, 11.0, 9.0, -1.0, 100)]).write_parquet(daily_dir / "BAD.parquet")

            env = dict(os.environ)
            env.pop("SA_DATA_ROOT", None)
            result = subprocess.run(
                [sys.executable, str(PYTHON_DIR / "verify_data.py"), "--audit-all", "--data-dir", tmp],
                capture_output=True,
                text=True,
                encoding="utf-8",
                env=env,
                timeout=120,
            )
            self.assertEqual(result.returncode, 0, result.stderr)
            payload = json.loads(result.stdout)
            self.assertEqual(payload["invalid_ticker_count"], 1)
            self.assertEqual(payload["entries"][0]["symbol"], "BAD")

    def test_qr01_profiles_enforce_futures_only_exemption_and_empty_directory(self):
        with tempfile.TemporaryDirectory() as tmp:
            daily_dir = Path(tmp) / "Daily"
            daily_dir.mkdir(parents=True)

            empty = audit.audit_all_daily(daily_dir, diagnostic_dry_run=True)
            self.assertEqual(empty["status"], "ok")
            self.assertEqual(empty["canonical_symbol_count"], 0)
            self.assertEqual(empty["anomalous_symbol_count"], 0)
            self.assertEqual(empty["breaker_state"], "skipped")
            self.assertIsNone(empty["anomalous_ratio"])
            self.assertEqual(empty["projected_owned_bytes"], "unknown")
            self.assertFalse(empty["tripped"])

            frame([(day(0), -5.0, -1.0, -6.0, -2.0, 100)]).write_parquet(daily_dir / "CL=F.parquet")
            frame([(day(0), 10.0, 11.0, 9.0, -1.0, 100)]).write_parquet(daily_dir / "USDJPY=X.parquet")
            frame([(day(0), 10.0, 11.0, 9.0, -1.0, 100)]).write_parquet(daily_dir / "^GSPC.parquet")
            frame([(day(0), 10.0, 11.0, 9.0, -1.0, 100)]).write_parquet(daily_dir / "7203-T.parquet")
            frame([(day(0), 10.0, 11.0, 9.0, -1.0, 100)]).write_parquet(daily_dir / "CUSTOM.parquet")

            res = audit.audit_all_daily(daily_dir, diagnostic_dry_run=True)
            self.assertFalse(res["incomplete"])
            self.assertEqual(res["canonical_symbol_count"], 5)
            self.assertEqual(res["anomalous_symbol_count"], 4)
            self.assertEqual([e["symbol"] for e in res["entries"]], ["7203-T", "CUSTOM", "USDJPY=X", "^GSPC"])

    def test_qr02_diagnostic_breaker_exact_thresholds_unknown_projection_and_incomplete_enumeration(self):
        cases = [
            (19, 1, "clear", False),
            (20, 1, "clear", False),
            (20, 2, "trip", True),
            (1000, 50, "clear", False),
            (1020, 51, "trip", True),
            (0, 0, "skipped", False),
        ]
        for n, a, expected_state, expected_tripped in cases:
            with self.subTest(n=n, a=a):
                rep = audit.evaluate_diagnostic_breaker(n, a)
                self.assertEqual(rep["breaker_state"], expected_state)
                self.assertEqual(rep["tripped"], expected_tripped)
                self.assertEqual(rep["projected_owned_bytes"], "unknown")

        cap = 100 * 1024 * 1024
        self.assertEqual(audit.evaluate_diagnostic_breaker(1, 0, projected_owned_bytes=cap - 1)["breaker_state"], "clear")
        self.assertEqual(audit.evaluate_diagnostic_breaker(1, 0, projected_owned_bytes=cap)["breaker_state"], "trip")

        with self.assertRaises(ValueError):
            audit.evaluate_diagnostic_breaker(2, 3)
        with self.assertRaises(ValueError):
            audit.evaluate_diagnostic_breaker(-1, 0)
        with self.assertRaises(ValueError):
            audit.evaluate_diagnostic_breaker(1, 0, projected_owned_bytes=-5)

        with tempfile.TemporaryDirectory() as tmp:
            daily_dir = Path(tmp) / "Daily"
            daily_dir.mkdir(parents=True)
            frame(daily_rows([10.0, 11.0])).write_parquet(daily_dir / "7203-T.parquet")
            frame(daily_rows([10.0, 11.0])).write_parquet(daily_dir / "7203.T.parquet")
            frame(daily_rows([10.0, 11.0])).write_parquet(daily_dir / "CON.parquet")

            rep = audit.audit_all_daily(daily_dir, diagnostic_dry_run=True)
            self.assertTrue(rep["incomplete"])
            self.assertEqual(rep["breaker_state"], "incomplete")
            self.assertIn("conflicting_duplicate:7203-T", rep["incomplete_reasons"])
            self.assertIn("invalid_stem:CON", rep["incomplete_reasons"])

    def test_qr03_diagnostic_dry_run_preserves_bytes_names_timestamps_and_rejects_sync(self):
        import os

        with tempfile.TemporaryDirectory() as tmp:
            daily_dir = Path(tmp) / "Daily"
            daily_dir.mkdir(parents=True)
            (daily_dir / "AAA.parquet").write_bytes(b"corrupt_bytes_never_touched")
            frame([(day(0), 10.0, 11.0, 9.0, -1.0, 100)]).write_parquet(daily_dir / "BAD.parquet")

            with self.assertRaises(ValueError):
                audit.audit_all_daily(daily_dir, sync_quarantine=True, diagnostic_dry_run=True)

            before = {
                p.relative_to(tmp): (p.read_bytes(), p.stat().st_mtime_ns)
                for p in sorted(Path(tmp).rglob("*"))
                if p.is_file()
            }

            rep = audit.audit_all_daily(daily_dir, diagnostic_dry_run=True)
            self.assertFalse(rep["quarantine_synced"])
            self.assertEqual(rep["invalid_ticker_count"], 2)

            cli_bad_combo = subprocess.run(
                [sys.executable, str(PYTHON_DIR / "verify_data.py"), "--audit-all", "--diagnostic-dry-run", "--sync-quarantine", "--data-dir", tmp],
                capture_output=True, text=True, encoding="utf-8", timeout=60,
            )
            self.assertNotEqual(cli_bad_combo.returncode, 0)

            after = {
                p.relative_to(tmp): (p.read_bytes(), p.stat().st_mtime_ns)
                for p in sorted(Path(tmp).rglob("*"))
                if p.is_file()
            }
            self.assertEqual(before, after)
            self.assertFalse((Path(tmp) / "Quarantine").exists())


if __name__ == "__main__":
    unittest.main()
