"""Focused offline checks for the actual opt-in Daily update and its unverified evidence."""
import hashlib
import json
import os
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import pandas as pd
import polars as pl

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "StockAnalyzer.Python"))
import data_provider
import pair_daily_basis_evidence as pair_basis
import update_daily

SYMBOL = "ACME"


def _quotes(days, closes):
    return pd.DataFrame(
        {"Open": [float("nan")] * len(days), "High": [p + 1 for p in closes],
         "Low": [p - 1 for p in closes], "Close": closes, "Volume": [1000] * len(days)},
        index=pd.DatetimeIndex(days, name="Date"),
    )


class PairDailyBasisEvidenceTests(unittest.TestCase):
    def setUp(self):
        sandbox = tempfile.TemporaryDirectory(
            prefix="pair-basis-evidence-", dir=os.environ.get("SA_PAIR_BASIS_TEST_TEMP"),
        )
        self.addCleanup(sandbox.cleanup)
        self.workspace = Path(sandbox.name)

    def _run_daily(self, root, frame, enabled):
        fake_yf = SimpleNamespace(__version__="1.8.0", download=lambda *args, **kwargs: frame.copy())
        args = ["update_daily.py", "--ticker", SYMBOL]
        if enabled:
            args.append("--pair-basis-evidence")
        with patch.object(data_provider, "yf", fake_yf), patch.object(data_provider.time, "sleep"):
            with patch.object(update_daily, "DATA_ROOT", str(root)), patch.object(sys, "argv", args):
                update_daily.main()
        return root / f"{SYMBOL}.parquet"

    @staticmethod
    def _sidecar(parquet):
        return parquet.with_name(parquet.name + pair_basis.SIDECAR_SUFFIX)

    def test_cli_default_retains_legacy_outputs_and_does_not_write_evidence(self):
        frame = _quotes(["2024-06-03", "2024-06-04"], [100.0, 101.0])
        default_file = self._run_daily(self.workspace / "default", frame, enabled=False)
        opted_file = self._run_daily(self.workspace / "enabled", frame, enabled=True)
        default = pl.read_parquet(default_file)
        opted = pl.read_parquet(opted_file)
        self.assertEqual(default.schema, opted.schema)
        self.assertTrue(default.equals(opted))
        self.assertEqual(default.columns, list(data_provider.DAILY_COLUMNS))
        self.assertEqual(default["open"].to_list(), [100.0, 101.0])
        self.assertEqual(default["stock_splits"].to_list(), [0.0, 0.0])
        self.assertEqual(list(default_file.parent.iterdir()), [default_file])
        self.assertTrue(self._sidecar(opted_file).is_file())

    def test_opt_in_evidence_binds_exact_generation_but_never_certifies_zeros_or_imputed_open(self):
        parquet = self._run_daily(self.workspace / "Daily", _quotes(["2024-06-03", "2024-06-05"], [100., 101.]), enabled=True)
        payload = json.loads(self._sidecar(parquet).read_text(encoding="utf-8"))
        self.assertEqual((payload["schema_version"], payload["canonical_symbol"], payload["timeframe"]), (1, SYMBOL, "D1"))
        self.assertEqual(payload["generation"], {
            "sha256": hashlib.sha256(parquet.read_bytes()).hexdigest(), "byte_length": parquet.stat().st_size,
        })
        self.assertEqual(payload["source"], {
            "id": "yahoo_finance_via_yfinance", "client_version": "1.8.0",
            "scope": "update_adapter_only", "declared_price_basis": "split_adjusted_auto_adjust_false",
        })
        self.assertEqual(payload["coverage"], {
            "kind": "observed_range_only", "first_session": "2024-06-03",
            "last_session": "2024-06-05", "row_count": 2, "corporate_actions_complete": False,
        })
        self.assertEqual(payload["split_history"], {
            "status": "Unverified", "reason": "UPSTREAM_SPLIT_COVERAGE_UNPROVEN",
        })
        self.assertEqual(payload["price_observation"], {"open": "Unknown", "close": "Unknown"})
        self.assertEqual(sorted(p.name for p in parquet.parent.iterdir()),
                         sorted([parquet.name, self._sidecar(parquet).name]))

    def test_failed_daily_replace_does_not_publish_sidecar(self):
        root = self.workspace / "Daily"
        replace = os.replace

        def fail_daily(source, destination):
            if Path(destination).suffix == ".parquet":
                raise PermissionError("fixture daily publication denied")
            return replace(source, destination)

        with patch.object(os, "replace", side_effect=fail_daily):
            with self.assertRaises(SystemExit) as failure:
                self._run_daily(root, _quotes(["2024-06-03"], [100.]), enabled=True)
        self.assertEqual(failure.exception.code, 1)
        self.assertEqual(list(root.iterdir()), [])

    def test_failed_capture_retains_successful_daily_but_publishes_no_evidence(self):
        with patch.object(update_daily, "prepare_unverified_evidence", side_effect=OSError("fixture failure")):
            parquet = self._run_daily(self.workspace / "Daily", _quotes(["2024-06-03"], [100.]), enabled=True)
        self.assertTrue(parquet.is_file())
        self.assertFalse(self._sidecar(parquet).exists())
        self.assertEqual(list(parquet.parent.iterdir()), [parquet])

    def test_failed_sidecar_replace_leaves_previous_record_nonmatching_and_no_partial_stage(self):
        root = self.workspace / "Daily"
        parquet = self._run_daily(root, _quotes(["2024-06-03"], [100.]), enabled=True)
        path = self._sidecar(parquet)
        old_evidence = path.read_bytes()
        original_replace = os.replace

        def fail_sidecar(source, destination):
            if Path(destination).name.endswith(pair_basis.SIDECAR_SUFFIX):
                raise PermissionError("fixture evidence publication denied")
            return original_replace(source, destination)

        with patch.object(os, "replace", side_effect=fail_sidecar):
            self._run_daily(root, _quotes(["2024-06-04"], [150.0]), enabled=True)
        old_digest = json.loads(old_evidence)["generation"]["sha256"]
        self.assertEqual(path.read_bytes(), old_evidence)
        self.assertNotEqual(hashlib.sha256(parquet.read_bytes()).hexdigest(), old_digest)
        self.assertEqual(pl.read_parquet(parquet)["close"].to_list(), [100.0, 150.0])
        self.assertEqual(set(root.iterdir()), {parquet, path})

    def test_same_size_and_timestamp_do_not_imply_the_same_generation(self):
        first = self.workspace / "first.tmp"
        second = self.workspace / "second.tmp"
        first.write_bytes(b"first")
        second.write_bytes(b"other")
        observed = first.stat()
        os.utime(second, ns=(observed.st_atime_ns, observed.st_mtime_ns))
        self.assertEqual(first.stat().st_size, second.stat().st_size)
        self.assertEqual(first.stat().st_mtime_ns, second.stat().st_mtime_ns)
        a, b = [
            pair_basis.prepare_unverified_evidence(
                str(path), SYMBOL, None, None, 0, uses_yahoo_adapter=False, client_version=None,
            )
            for path in (first, second)
        ]
        self.assertEqual(a.generation.byte_length, b.generation.byte_length)
        self.assertNotEqual(a.generation.sha256, b.generation.sha256)


if __name__ == "__main__":
    unittest.main()
