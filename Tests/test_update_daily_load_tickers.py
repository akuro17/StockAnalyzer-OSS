"""Tests for update_daily.load_tickers() fresh-install fallback behavior."""

import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "StockAnalyzer.Python"))

import update_daily  # noqa: E402


class LoadTickersTests(unittest.TestCase):
    def test_load_tickers_returns_sp500_when_config_missing(self):
        with tempfile.TemporaryDirectory() as tmp_dir:
            missing_config = Path(tmp_dir) / "tickers.json"
            with mock.patch.object(update_daily, "CONFIG_PATH", str(missing_config)):
                self.assertEqual(update_daily.load_tickers(), ["^GSPC"])
                self.assertFalse(missing_config.exists())

    def test_load_tickers_reads_existing_config(self):
        with tempfile.TemporaryDirectory() as tmp_dir:
            config_file = Path(tmp_dir) / "tickers.json"
            config_file.write_text(json.dumps(["^GSPC", "AAPL"]), encoding="utf-8")
            with mock.patch.object(update_daily, "CONFIG_PATH", str(config_file)):
                self.assertEqual(update_daily.load_tickers(), ["^GSPC", "AAPL"])

    def test_load_tickers_falls_back_on_corrupt_or_non_list_json(self):
        with tempfile.TemporaryDirectory() as tmp_dir:
            config_file = Path(tmp_dir) / "tickers.json"
            for bad_payload in ("{not valid json", json.dumps({"tickers": ["AAPL"]})):
                config_file.write_text(bad_payload, encoding="utf-8")
                with mock.patch.object(update_daily, "CONFIG_PATH", str(config_file)):
                    with self.assertLogs(level="WARNING"):
                        self.assertEqual(update_daily.load_tickers(), ["^GSPC"])
                    self.assertEqual(config_file.read_text(encoding="utf-8"), bad_payload)

    def test_main_with_ticker_arg_skips_load_tickers(self):
        with mock.patch.object(update_daily, "ensure_directories"), \
             mock.patch.object(update_daily, "StockDataProvider"), \
             mock.patch.object(update_daily, "load_tickers", side_effect=AssertionError("load_tickers should not run")), \
             mock.patch.object(update_daily, "_update_ticker_impl", return_value=(False, 0)) as update_mock, \
             mock.patch.object(sys, "argv", ["update_daily.py", "--ticker", "MSFT"]):
            update_daily.main()
        self.assertEqual(update_mock.call_count, 1)
        self.assertEqual(update_mock.call_args[0][1], "MSFT")


if __name__ == "__main__":
    unittest.main()
