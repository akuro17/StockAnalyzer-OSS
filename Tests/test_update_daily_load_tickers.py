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


if __name__ == "__main__":
    unittest.main()
