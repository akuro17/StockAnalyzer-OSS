import contextlib
import io
import logging
import math
import os
import sys
import tempfile
import threading
import unittest
from pathlib import Path
from unittest import mock

import pandas as pd

PYTHON_ROOT = Path(__file__).resolve().parents[1]
if str(PYTHON_ROOT) not in sys.path:
    sys.path.insert(0, str(PYTHON_ROOT))

import data_provider  # noqa: E402
import update_pipeline  # noqa: E402


class _FakeRateLimitError(Exception):
    pass


_FakeRateLimitError.__name__ = "YFRateLimitError"


class _FakeHttpError(Exception):
    def __init__(self, status_code: int, message: str = "error"):
        super().__init__(message)

        class _Resp:
            def __init__(self, code: int):
                self.status_code = code

        self.response = _Resp(status_code)


class DataProviderRateLimitTests(unittest.TestCase):
    def setUp(self):
        from yahoo_cooldown import YahooCooldown
        self.cooldown = YahooCooldown()
        self.coordinator_patch = mock.patch.object(data_provider, "WORKER_YAHOO_COOLDOWN", self.cooldown)
        self.coordinator_patch.start()
        self.addCleanup(self.coordinator_patch.stop)

    def _make_provider(self, yf_stub):
        with mock.patch.object(data_provider, "yf", yf_stub):
            return data_provider.StockDataProvider()

    def test_shared_cooldown_blocks_second_instance_before_delay_and_metadata(self):
        calls = []

        class FakeYf:
            class shared:
                _ERRORS = {}

            @staticmethod
            def download(symbol, **kwargs):
                calls.append(symbol)
                raise _FakeRateLimitError("429 secret-cookie must not be logged")

            @staticmethod
            def Ticker(symbol):
                calls.append("metadata:" + symbol)
                raise _FakeRateLimitError("429")

        first = self._make_provider(FakeYf())
        second = self._make_provider(FakeYf())
        with mock.patch("time.sleep") as sleeper, contextlib.redirect_stderr(io.StringIO()):
            first.get_daily_data("AAPL", end_ts=1735862400)
            result = second.get_daily_data_for_vendor_write("MSFT", end_ts=1735862400, delay=5)
            metadata = second.get_ticker_metadata("NVDA")
        self.assertEqual(calls, ["AAPL"])
        sleeper.assert_not_called()
        self.assertEqual(result.status, data_provider.DailyVendorFetchStatus.INCOMPLETE)
        self.assertEqual(result.reason, "RateLimit")
        self.assertEqual(metadata["status"], "error")
        self.assertEqual(metadata["message"], "Rate limited (HTTP 429)")

    def test_download_passes_explicit_timeout_for_all_request_shapes(self):
        calls = []

        class FakeYf:
            class shared:
                _ERRORS = {}

            @staticmethod
            def download(symbol, **kwargs):
                calls.append((symbol, kwargs))
                return pd.DataFrame(
                    {
                        "Date": pd.to_datetime(["2025-01-02"]),
                        "Open": [100.0],
                        "High": [101.0],
                        "Low": [99.0],
                        "Close": [100.5],
                        "Volume": [1000],
                    }
                ).set_index("Date")

        provider = self._make_provider(FakeYf())
        provider.get_daily_data("AAPL", start_ts=0, end_ts=1735862400, delay=None)
        provider._get_from_yfinance("AAPL", start_ts=1735689600, end_ts=1735862400, is_latest=True)
        provider._get_from_yfinance("AAPL", start_ts=1735689600, end_ts=1735862400, is_latest=False)

        self.assertEqual(len(calls), 3)
        for _, kwargs in calls:
            self.assertEqual(kwargs.get("timeout"), data_provider.DEFAULT_REQUEST_TIMEOUT_SECONDS)

    def test_get_daily_data_429_exception_aborts_retries_and_blocks_fallbacks(self):
        download_symbols = []

        class FakeYf:
            class shared:
                _ERRORS = {}

            @staticmethod
            def download(symbol, **kwargs):
                download_symbols.append(symbol)
                raise _FakeRateLimitError("Too Many Requests")

        provider = self._make_provider(FakeYf())
        stderr = io.StringIO()
        with mock.patch("time.sleep") as sleep_mock, contextlib.redirect_stderr(stderr):
            result = provider.get_daily_data("BRK-B", start_ts=0, end_ts=1735862400)

        self.assertIsNone(result)
        # No retries, no original-spelling fallback, no ^BRK-B index fallback
        self.assertEqual(download_symbols, ["BRK.B"])
        sleep_mock.assert_not_called()
        self.assertIn("SA_WARN:YAHOO_RATE_LIMIT:BRK-B:", stderr.getvalue())

    def test_get_daily_data_429_via_log_or_shared_errors_on_empty_df_blocks_fallbacks(self):
        download_symbols = []

        class FakeYf:
            class shared:
                _ERRORS = {"AAPL": "Old stale 429 error before call"}

            @staticmethod
            def download(symbol, **kwargs):
                download_symbols.append(symbol)
                logging.getLogger("yfinance").error("429 Client Error: Too Many Requests for url")
                return pd.DataFrame()

        provider = self._make_provider(FakeYf())
        stderr = io.StringIO()
        with mock.patch("time.sleep") as sleep_mock, contextlib.redirect_stderr(stderr):
            result = provider.get_daily_data("AAPL", start_ts=0, end_ts=1735862400)

        self.assertIsNone(result)
        self.assertEqual(download_symbols, ["AAPL"])
        sleep_mock.assert_not_called()
        self.assertIn("SA_WARN:YAHOO_RATE_LIMIT:AAPL:", stderr.getvalue())

    def test_stale_shared_errors_cleared_and_other_thread_logs_ignored(self):
        class FakeYf:
            class shared:
                _ERRORS = {"MSFT": "429 Too Many Requests from prior call"}

            @staticmethod
            def download(symbol, **kwargs):
                # Emit a 429 log on another thread; capture must ignore foreign threads.
                t = threading.Thread(
                    target=lambda: logging.getLogger("yfinance").error("429 on unrelated thread")
                )
                t.start()
                t.join()
                return pd.DataFrame(
                    {
                        "Date": pd.to_datetime(["2025-01-02"]),
                        "Open": [100.0],
                        "High": [101.0],
                        "Low": [99.0],
                        "Close": [100.5],
                        "Volume": [1000],
                    }
                ).set_index("Date")

        provider = self._make_provider(FakeYf())
        stderr = io.StringIO()
        with contextlib.redirect_stderr(stderr):
            result = provider.get_daily_data("MSFT", start_ts=0, end_ts=1735862400)

        self.assertIsNotNone(result)
        self.assertEqual(stderr.getvalue(), "")

    def test_get_daily_data_timeout_retries_and_emits_sa_warn_timeout(self):
        calls = []

        class FakeYf:
            class shared:
                _ERRORS = {}

            @staticmethod
            def download(symbol, **kwargs):
                calls.append(symbol)
                raise TimeoutError("Read timed out")

        provider = self._make_provider(FakeYf())
        stderr = io.StringIO()
        with mock.patch("time.sleep") as sleep_mock, mock.patch("random.uniform", return_value=1.0):
            with contextlib.redirect_stderr(stderr):
                result = provider.get_daily_data("AAPL", start_ts=0, end_ts=1735862400)

        self.assertIsNone(result)
        self.assertEqual(calls, ["AAPL", "AAPL", "AAPL", "^AAPL"])
        self.assertEqual([c.args[0] for c in sleep_mock.call_args_list], [2.0, 4.0])
        self.assertIn("SA_WARN:YAHOO_TIMEOUT:AAPL:", stderr.getvalue())

    def test_get_daily_data_empty_after_retry_emits_empty_warn(self):
        class FakeYf:
            class shared:
                _ERRORS = {}

            @staticmethod
            def download(symbol, **kwargs):
                return pd.DataFrame()

        provider = self._make_provider(FakeYf())
        stderr = io.StringIO()
        with mock.patch("time.sleep"), contextlib.redirect_stderr(stderr):
            result = provider.get_daily_data("AAPL", start_ts=0, end_ts=1735862400)

        self.assertIsNone(result)
        self.assertIn("SA_WARN:YAHOO_EMPTY_AFTER_RETRY:AAPL:", stderr.getvalue())

    def test_get_ticker_metadata_429_blocks_all_fallbacks_and_passes_history_timeout(self):
        requested_tickers = []
        history_kwargs = []

        class FakeRateLimitedTicker:
            @property
            def info(self):
                raise _FakeHttpError(429, "HTTP 429 rate limited")

            @property
            def fast_info(self):
                raise AssertionError("fast_info fallback must be blocked after 429")

            def history(self, **kwargs):
                raise AssertionError("history fallback must be blocked after 429")

        class FakeYfRateLimited:
            class shared:
                _ERRORS = {}

            @staticmethod
            def Ticker(sym):
                requested_tickers.append(sym)
                return FakeRateLimitedTicker()

        provider = self._make_provider(FakeYfRateLimited())
        stderr = io.StringIO()
        with contextlib.redirect_stderr(stderr):
            res = provider.get_ticker_metadata("BRK-B")

        self.assertEqual(requested_tickers, ["BRK.B"])
        self.assertEqual(res["status"], "error")
        self.assertEqual(res["message"], "Rate limited (HTTP 429)")
        self.assertIn("SA_WARN:YAHOO_RATE_LIMIT:BRK-B:", stderr.getvalue())

        # Also verify history(period="5d") forwards explicit timeout when info lacks prices
        class FakeOkTicker:
            info = {"shortName": "Test Co", "currency": "USD"}
            fast_info = {}

            def history(self, **kwargs):
                history_kwargs.append(kwargs)
                return pd.DataFrame({"Close": [10.0, 11.0]})

        class FakeYfOk:
            class shared:
                _ERRORS = {}

            @staticmethod
            def Ticker(sym):
                return FakeOkTicker()

        # This independent healthy-call scenario represents a fresh worker.
        from yahoo_cooldown import YahooCooldown
        data_provider.WORKER_YAHOO_COOLDOWN = YahooCooldown()
        provider_ok = self._make_provider(FakeYfOk())
        ok_res = provider_ok.get_ticker_metadata("TEST")
        self.assertEqual(ok_res["status"], "ok")
        self.assertEqual(len(history_kwargs), 1)
        self.assertEqual(history_kwargs[0].get("timeout"), data_provider.DEFAULT_REQUEST_TIMEOUT_SECONDS)

    def test_delay_validation_handles_extremes(self):
        class FakeYf:
            class shared:
                _ERRORS = {}

            @staticmethod
            def download(symbol, **kwargs):
                return pd.DataFrame(
                    {
                        "Date": pd.to_datetime(["2025-01-02"]),
                        "Open": [10.0],
                        "High": [11.0],
                        "Low": [9.0],
                        "Close": [10.5],
                        "Volume": [100],
                    }
                ).set_index("Date")

        provider = self._make_provider(FakeYf())
        for invalid_or_zero in (None, 0, 0.0, -5.0, True, float("nan"), float("inf")):
            with mock.patch("time.sleep") as sleep_mock:
                provider.get_daily_data("AAPL", start_ts=0, end_ts=1735862400, delay=invalid_or_zero)
                sleep_mock.assert_not_called()

        with mock.patch("time.sleep") as sleep_mock:
            provider.get_daily_data("AAPL", start_ts=0, end_ts=1735862400, delay=120.0)
            sleep_mock.assert_called_once_with(data_provider.MAX_DELAY_SECONDS)

    def test_update_pipeline_run_script_routes_sa_warn_verbatim_to_stderr(self):
        with tempfile.TemporaryDirectory(dir=str(PYTHON_ROOT)) as tmpdir:
            rel_path = os.path.relpath(os.path.join(tmpdir, "emit_warn_child.py"), str(PYTHON_ROOT))
            child_script = PYTHON_ROOT / rel_path
            child_script.write_text(
                "import sys\n"
                "print('normal child stdout line', flush=True)\n"
                "sys.stderr.write('SA_WARN:YAHOO_RATE_LIMIT:AAPL:HTTP 429 rate limited\\n')\n"
                "sys.stderr.flush()\n",
                encoding="utf-8",
            )

            stdout = io.StringIO()
            stderr = io.StringIO()
            with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
                ok = update_pipeline.run_script(rel_path, 0, 100)

            self.assertTrue(ok)
            self.assertIn(f"[{rel_path}] normal child stdout line", stdout.getvalue())
            self.assertNotIn("SA_WARN:", stdout.getvalue())
            self.assertEqual(
                stderr.getvalue().strip(),
                "SA_WARN:YAHOO_RATE_LIMIT:AAPL:HTTP 429 rate limited",
            )


if __name__ == "__main__":
    unittest.main()
