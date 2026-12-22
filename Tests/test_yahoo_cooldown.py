"""IP02 focused offline acceptance: real provider entrypoints, fake Yahoo only."""
import contextlib
from datetime import datetime, timedelta, timezone
from email.message import Message
import io
import os
from pathlib import Path
import sys
import threading
from types import SimpleNamespace
from unittest.mock import patch

import pandas as pd
import pytest

PYTHON_ROOT = Path(__file__).resolve().parents[1] / "StockAnalyzer.Python"
sys.path.insert(0, str(PYTHON_ROOT))
import data_provider
from yahoo_cooldown import (YahooCooldown, retry_after_duration_ns, MAX_DEADLINE_NS,
                            NANOSECONDS_PER_SECOND, LIFETIME_MESSAGE)

UTC = timezone.utc
OBSERVED = datetime(2026, 12, 20, 0, 0, 0, 123456, tzinfo=UTC)


class Clock:
    def __init__(self, utc=OBSERVED, mono=100):
        self.utc, self.mono = utc, mono
        self.gate = YahooCooldown(utc_now=lambda: self.utc, monotonic_ns=lambda: self.mono)


def error(value="10", status=429, headers=None):
    result = RuntimeError("429 private-token/header must never be emitted")
    result.response = SimpleNamespace(status_code=status, headers=headers if headers is not None else {"rEtRy-AfTeR": value})
    return result


@pytest.fixture(autouse=True)
def isolated_worker():
    clock = Clock()
    with patch.object(data_provider, "WORKER_YAHOO_COOLDOWN", clock.gate), \
         patch("data_provider.time.sleep", side_effect=AssertionError("Unexpected actual sleep")):
        yield clock


def make_provider(download=None, ticker=None):
    fake = SimpleNamespace(shared=SimpleNamespace(_ERRORS={}))
    fake.download = download or (lambda *a, **k: frame())
    fake.Ticker = ticker or (lambda *a, **k: SimpleNamespace(info={"shortName": "Test"}, fast_info={"last_price": 10, "regularMarketPreviousClose": 9}))
    with patch.object(data_provider, "yf", fake):
        return data_provider.StockDataProvider()


def frame():
    return pd.DataFrame({"Open": [10.0], "High": [11.0], "Low": [9.0], "Close": [10.0], "Volume": [100]}, index=pd.DatetimeIndex(["2025-01-02"], name="Date"))


@pytest.mark.parametrize("value,expected", [("0", 0), ("0001", 1_000_000_000), (" \t12\t ", 12_000_000_000), ("9223372036", 9223372036000000000)])
def test_ascii_seconds(value, expected):
    assert retry_after_duration_ns(value, OBSERVED) == expected


@pytest.mark.parametrize("value", [None, True, False, 10, b"1", "", " \t", "-1", "+1", "1.0", "1e2", "1, 2", "１", "١", "\n1", "1\r", "\u00a01", "1\u2003", "9223372037", "9" * 5000])
def test_invalid_seconds_and_overflow_latch(value):
    clock = Clock()
    clock.gate.observe_rate_limit(error(value))
    assert clock.gate.blocked_reason() == LIFETIME_MESSAGE
    clock.mono = MAX_DEADLINE_NS
    clock.gate.observe_rate_limit(error("0"))
    assert clock.gate.blocked_reason() == LIFETIME_MESSAGE


@pytest.mark.parametrize("value", ["Sun, 20 Dec 2026 00:00:01 GMT", "Sunday, 20-Dec-26 00:00:01 GMT", "Sun Dec 20 00:00:01 2026"])
def test_three_dates_exact_integer_delta(value):
    assert retry_after_duration_ns(value, OBSERVED) == 876_544_000


@pytest.mark.parametrize("value", ["Sun, 20 Dec 2026 00:00:01 +0000", "Sun, 20 Dec 2026 00:00:01 -0000", "Sun, 20 Dec 2026 00:00:01 UTC", "Sun, 20 Dec 2026 00:00:01 gmt", "Sun, 20 Dec 2026 00:00:01", "Sunday, 20-Dec-26 00:00:01", "Sun Dec 20 00:00:01 2026 GMT", "2026-12-20 00:00:01", "Sun, 20 Dec 2026 00:00:01 GMT extra", "Sun, 20 Dec 2026 00:00:01 GMT, 10", "Mon, 20 Dec 2026 00:00:01 GMT", "Sun, 31 Feb 2026 00:00:01 GMT", "Sun, 20 Dec 2026 24:00:00 GMT", "Sun, 20 Dec 2026 00:60:00 GMT", "Sun, 20 Dec 2026 23:59:60 GMT", "Sun, 20 Dec 0000 00:00:01 GMT", "Sun,  20 Dec 2026 00:00:01 GMT", "Sun, 20 Dec ２０２６ 00:00:01 GMT"])
def test_date_rejections(value):
    assert retry_after_duration_ns(value, OBSERVED) is None


def test_past_and_zero_still_fail_symbol_but_not_next_request(isolated_worker):
    count = []
    def download(*a, **k):
        count.append(a[0])
        if len(count) == 1:
            raise error("0")
        return frame()
    provider = make_provider(download)
    assert provider.get_daily_data("BRK-B", end_ts=1735862400) is None
    assert count == ["BRK.B"]
    assert provider.get_daily_data("MSFT", end_ts=1735862400) is not None
    assert retry_after_duration_ns("Sun, 06 Nov 1994 08:49:37 GMT", OBSERVED) == 0
    assert retry_after_duration_ns("Sun Nov  6 08:49:37 1994", OBSERVED) == 0


@pytest.mark.parametrize("zone", ["Asia/Tokyo", "America/Los_Angeles", "UTC"])
def test_asctime_never_depends_on_host_timezone(zone):
    with patch.dict(os.environ, {"TZ": zone}):
        assert retry_after_duration_ns("Sun Dec 20 00:00:01 2026", OBSERVED) == 876_544_000
        # Equivalent UTC instant expressed with nonzero tz offset in the clock.
        assert retry_after_duration_ns("Sun Dec 20 00:00:01 2026", OBSERVED.astimezone(timezone(timedelta(hours=9)))) == 876_544_000


def test_rfc850_sliding_year_boundary_and_calendar():
    now = datetime(2026, 1, 1, tzinfo=UTC)
    # Exactly 50 years is retained; one second over resolves to 1976.
    assert retry_after_duration_ns("Wednesday, 01-Jan-76 00:00:00 GMT", now) == (datetime(2076, 1, 1, tzinfo=UTC)-now).days * 86400 * NANOSECONDS_PER_SECOND
    assert retry_after_duration_ns("Thursday, 01-Jan-76 00:00:01 GMT", now) == 0
    assert retry_after_duration_ns("Saturday, 01-Jan-50 00:00:00 GMT", datetime(2090, 1, 1, tzinfo=UTC)) == 0
    assert retry_after_duration_ns("Monday, 29-Feb-28 00:00:00 GMT", now) is None  # actual weekday Tuesday
    assert retry_after_duration_ns("Tuesday, 29-Feb-28 00:00:00 GMT", now) is not None
    assert retry_after_duration_ns("Monday, 29-Feb-27 00:00:00 GMT", now) is None


def test_deadline_one_ns_before_equality_and_wall_clock_jumps():
    clock = Clock()
    clock.gate.observe_rate_limit(error("1"))
    clock.utc = datetime(1990, 1, 1, tzinfo=UTC)
    clock.mono = 1_000_000_099
    assert clock.gate.blocked_reason() is not None
    clock.utc = datetime(2100, 1, 1, tzinfo=UTC)
    assert clock.gate.blocked_reason() is not None
    clock.mono += 1
    assert clock.gate.blocked_reason() is None


def test_deadline_overflow_does_not_wrap_or_clamp():
    clock = Clock(mono=MAX_DEADLINE_NS-999_999_999)
    clock.gate.observe_rate_limit(error("1"))
    assert clock.gate.blocked_reason() == LIFETIME_MESSAGE
    assert retry_after_duration_ns("Fri, 31 Dec 9999 23:59:59 GMT", OBSERVED) is None


def test_concurrent_observations_keep_longest_and_unknown_is_terminal():
    clock = Clock()
    def run(values):
        barrier = threading.Barrier(len(values))
        def observe(value):
            barrier.wait(timeout=5)
            clock.gate.observe_rate_limit(error(value))
        threads = [threading.Thread(target=observe, args=(v,)) for v in values]
        for thread in threads: thread.start()
        for thread in threads:
            thread.join(timeout=5)
            assert not thread.is_alive()
    run(["1", "30", "3", "0"])
    clock.mono = 30_000_000_099
    assert clock.gate.blocked_reason() is not None
    clock.mono += 1
    assert clock.gate.blocked_reason() is None
    run(["60", None, "0"])
    clock.mono = MAX_DEADLINE_NS
    assert clock.gate.blocked_reason() == LIFETIME_MESSAGE


def test_header_case_duplicates_chain_and_no_text_parsing():
    clock = Clock()
    outer = RuntimeError("wrapped")
    outer.__cause__ = error("2")
    outer.__cause__.__context__ = outer  # cyclic chain remains bounded
    clock.gate.observe_rate_limit(outer)
    clock.mono += 2_000_000_000
    assert clock.gate.blocked_reason() is None
    for headers in [{"Retry-After": "1", "retry-after": "2"}, {"Retry-After": ["1", "2"]}, {"Retry-After": "1, 2"}]:
        gate = Clock().gate
        gate.observe_rate_limit(error(headers=headers))
        assert gate.blocked_reason() == LIFETIME_MESSAGE
    fields = Message()
    fields.add_header("Retry-After", "1")
    fields.add_header("Retry-After", "2")
    gate = Clock().gate
    gate.observe_rate_limit(error(headers=fields))
    assert gate.blocked_reason() == LIFETIME_MESSAGE
    gate = Clock().gate
    fake = RuntimeError("429 Retry-After: 0")
    fake.retry_after = "0"
    gate.observe_rate_limit(fake)
    assert gate.blocked_reason() == LIFETIME_MESSAGE
    gate = Clock().gate
    gate.observe_rate_limit(error("0", status=503))
    assert gate.blocked_reason() == LIFETIME_MESSAGE


def test_inaccessible_headers_latch():
    class Response:
        status_code = 429
        @property
        def headers(self):
            raise RuntimeError("private-access-error")
    exc = RuntimeError("429")
    exc.response = Response()
    gate = Clock().gate
    gate.observe_rate_limit(exc)
    assert gate.blocked_reason() == LIFETIME_MESSAGE


def test_gate_established_during_caller_delay_prevents_network(isolated_worker):
    calls = []
    provider = make_provider(lambda *a, **k: calls.append(a))
    with patch("data_provider.time.sleep", side_effect=lambda seconds: isolated_worker.gate.observe_rate_limit(error("1"))) as sleeper:
        result = provider.get_daily_data_for_vendor_write("AAPL", end_ts=1735862400, delay=3)
    assert calls == []
    assert sleeper.call_count == 1
    assert result.status == data_provider.DailyVendorFetchStatus.INCOMPLETE
    assert result.reason == "RateLimit"
    isolated_worker.mono += 1_000_000_000
    assert isolated_worker.gate.blocked_reason() is None  # refusal did not relatch unknown


def test_gate_before_retry_backoff_avoids_sleep(isolated_worker):
    calls = []
    def download(*a, **k):
        calls.append(a)
        isolated_worker.gate.observe_rate_limit(error("10"))  # different caller's observation
        raise TimeoutError("timeout")
    result = make_provider(download).get_daily_data("AAPL", end_ts=1735862400)
    assert result is None and len(calls) == 1


@pytest.mark.parametrize("stage", ["constructor", "info", "fast_info", "history"])
def test_metadata_all_operation_429_paths_latch(stage, isolated_worker):
    calls = []
    class Ticker:
        @property
        def info(self):
            calls.append("info")
            if stage == "info": raise error("1")
            return {"shortName": "Test"}
        @property
        def fast_info(self):
            calls.append("fast_info")
            if stage == "fast_info": raise error("1")
            return {}
        def history(self, **kwargs):
            calls.append("history")
            assert kwargs["timeout"] == 20
            raise error("1")
    def construct(symbol):
        calls.append("constructor")
        if stage == "constructor": raise error("1")
        return Ticker()
    provider = make_provider(ticker=construct)
    res = provider.get_ticker_metadata("AAPL")
    assert res["status"] == "error" and res["message"] == "Rate limited (HTTP 429)"
    count = len(calls)
    assert make_provider(ticker=construct).get_ticker_metadata("MSFT")["status"] == "error"
    assert len(calls) == count
    isolated_worker.mono += 1_000_000_000
    assert isolated_worker.gate.blocked_reason() is None


@pytest.mark.parametrize("stage", ["info", "fast_info", "history", "original", "index"])
def test_gate_between_metadata_operations_blocks_next_boundary(stage, isolated_worker):
    calls = []
    class Ticker:
        @property
        def info(self):
            calls.append("info")
            if stage in ("fast_info", "original", "index"):
                isolated_worker.gate.observe_rate_limit(error("1"))
            return {} if stage in ("original", "index") else {"shortName": "Test"}
        @property
        def fast_info(self):
            calls.append("fast_info")
            if stage == "history":
                # Gate only on the last lazy access so history's own admission is exercised.
                return self
            return {}
        def get(self, key): return None
        @property
        def regular_market_previous_close(self):
            isolated_worker.gate.observe_rate_limit(error("1"))
            return None
        def history(self, **kwargs):
            calls.append("history")
            raise AssertionError("history must be gated")
    def construct(symbol):
        calls.append("constructor:"+symbol)
        if stage == "info": isolated_worker.gate.observe_rate_limit(error("1"))
        return Ticker()
    res = make_provider(ticker=construct).get_ticker_metadata("BRK-B" if stage == "original" else "AAPL")
    assert res["status"] == "error"
    assert "history" not in calls
    assert sum(c.startswith("constructor:") for c in calls) == 1
    if stage == "info": assert "info" not in calls
    if stage == "fast_info": assert "fast_info" not in calls


@pytest.mark.parametrize("symbol", ["BRK-B", "AAPL"])
def test_download_fallback_final_admission(symbol, isolated_worker):
    calls = []
    def download(sym, **kwargs):
        calls.append(sym)
        if len(calls) == 3:
            isolated_worker.gate.observe_rate_limit(error("1"))
        return pd.DataFrame()
    with patch("data_provider.time.sleep") as sleeper:
        result = make_provider(download).get_daily_data(symbol, end_ts=1735862400)
    assert result is None and len(calls) == 3
    assert sleeper.call_count == 2


def test_already_admitted_call_can_complete_without_network_lock(isolated_worker):
    entered, finish = threading.Event(), threading.Event()
    results = []
    def download(*a, **k):
        entered.set()
        assert finish.wait(timeout=5)
        return frame()
    provider = make_provider(download)
    thread = threading.Thread(target=lambda: results.append(provider.get_daily_data("AAPL", end_ts=1735862400)))
    thread.start()
    assert entered.wait(timeout=5)
    isolated_worker.gate.observe_rate_limit(error("1"))
    finish.set()
    thread.join(timeout=5)
    assert not thread.is_alive() and results[0] is not None
    assert provider.get_daily_data("MSFT", end_ts=1735862400, delay=1) is None


def test_warning_sanitized_and_bounded(isolated_worker, caplog):
    def download(*a, **k): raise error("bad-private-header")
    provider = make_provider(download)
    stderr = io.StringIO()
    with contextlib.redirect_stderr(stderr):
        provider.get_daily_data("AAPL", end_ts=1735862400)
        provider.get_ticker_metadata("MSFT")
    text = stderr.getvalue()
    assert "HEADER_UNAVAILABLE" in text
    assert "private-token" not in text + caplog.text
    assert "bad-private-header" not in text + caplog.text
    for line in text.splitlines():
        assert line.startswith("SA_WARN:YAHOO_RATE_LIMIT:")
        assert len(line.split(":",3)[3]) <= 256


def test_non_yahoo_missing_module_behavior_unchanged(isolated_worker):
    isolated_worker.gate.observe_rate_limit()
    with patch.object(data_provider, "yf", None):
        provider = data_provider.StockDataProvider()
    assert provider.get_ticker_metadata("AAPL")["message"] == "yfinance module not installed."
    with pytest.raises(RuntimeError, match="yfinance module not installed"):
        provider.get_daily_data("AAPL")


def test_log_only_429_nonempty_payload_never_success(isolated_worker):
    import logging
    def download(*a, **k):
        logging.getLogger("yfinance").error("HTTP 429 private-response")
        return frame()
    result = make_provider(download).get_daily_data_for_vendor_write("AAPL", end_ts=1735862400)
    assert result.status == data_provider.DailyVendorFetchStatus.INCOMPLETE
    assert result.reason == "RateLimit"
    assert isolated_worker.gate.blocked_reason() == LIFETIME_MESSAGE


def test_actual_writer_rejects_blocked_provider_and_preserves_temp_files(tmp_path, isolated_worker):
    import polars as pl
    import update_daily
    daily_root = tmp_path / "daily"
    daily_root.mkdir()
    pl.DataFrame({"date": [datetime(2025,1,1).date(), datetime(2025,1,2).date()],
                  "open": [10.,10.], "high": [11.,11.], "low": [9.,9.],
                  "close": [10.,10.], "volume": [100,100]}).write_parquet(daily_root / "AAPL.parquet")
    (tmp_path / "AAPL.meta.parquet").write_bytes(b"synthetic-metadata-unchanged")
    before = {str(p.relative_to(tmp_path)): p.read_bytes() for p in tmp_path.rglob("*") if p.is_file()}
    isolated_worker.gate.observe_rate_limit(error("10"))
    calls = []
    provider = make_provider(lambda *a, **k: calls.append("download"))
    with patch.object(update_daily, "DATA_ROOT", str(daily_root)):
        with pytest.raises(RuntimeError, match=r"acquisition incomplete \(RateLimit\)"):
            update_daily._update_ticker_impl(provider, "AAPL", delay=5, trim_latest_bars=1,
                                            force_period=True, before_publish=lambda: calls.append("metadata"))
    after = {str(p.relative_to(tmp_path)): p.read_bytes() for p in tmp_path.rglob("*") if p.is_file()}
    assert calls == []
    assert after == before


def test_response_header_multi_value_apis_preserve_date_comma():
    from curl_cffi.requests.headers import Headers
    for headers in [Headers({"retry-after": "Sun, 20 Dec 2026 00:00:01 GMT"}),
                    {"Retry-After": "Sun, 20 Dec 2026 00:00:01 GMT"}]:
        clock = Clock()
        clock.gate.observe_rate_limit(error(headers=headers))
        clock.mono += 876_544_000 - 1
        assert clock.gate.blocked_reason() is not None
        clock.mono += 1
        assert clock.gate.blocked_reason() is None
    gate = Clock().gate
    gate.observe_rate_limit(error(headers=Headers([("retry-after", "1"), ("Retry-After", "2")])))
    assert gate.blocked_reason() == LIFETIME_MESSAGE


def test_separate_child_worker_does_not_inherit_in_memory_latch(isolated_worker):
    import subprocess
    isolated_worker.gate.observe_rate_limit()
    code = "import sys; sys.path.insert(0, sys.argv[1]); from yahoo_cooldown import WORKER_YAHOO_COOLDOWN; print(WORKER_YAHOO_COOLDOWN.blocked_reason())"
    child = subprocess.run([sys.executable, "-B", "-c", code, str(PYTHON_ROOT)],
                           capture_output=True, text=True, timeout=10, check=True)
    assert child.stdout.strip() == "None"
    assert isolated_worker.gate.blocked_reason() == LIFETIME_MESSAGE


def test_inaccessible_response_with_other_evidence_is_still_rate_limit(isolated_worker):
    class BrokenResponseError(Exception):
        @property
        def response(self): raise RuntimeError("inaccessible")
    def download(*a, **k): raise BrokenResponseError("HTTP 429")
    assert make_provider(download).get_daily_data("AAPL", end_ts=1735862400) is None
    assert isolated_worker.gate.blocked_reason() == LIFETIME_MESSAGE


def test_existing_ordinary_transient_backoff_remains_and_does_not_latch(isolated_worker):
    calls = []
    def download(*a, **k):
        calls.append(a[0])
        if len(calls) == 1: raise RuntimeError("temporary vendor failure")
        return frame()
    with patch("data_provider.time.sleep") as sleeper, patch("data_provider.random.uniform", return_value=1):
        assert make_provider(download).get_daily_data("AAPL", end_ts=1735862400) is not None
    assert calls == ["AAPL", "AAPL"]
    sleeper.assert_called_once_with(2.0)
    assert isolated_worker.gate.blocked_reason() is None


def test_utc_year_rollover_and_single_digit_asctime_day():
    now = datetime(2026, 12, 31, 23, 59, 59, 999999, tzinfo=UTC)
    for value in ["Fri, 01 Jan 2027 00:00:00 GMT", "Friday, 01-Jan-27 00:00:00 GMT", "Fri Jan  1 00:00:00 2027"]:
        assert retry_after_duration_ns(value, now) == 1000


def test_metadata_original_and_index_fallback_429_stops_after_failure(isolated_worker):
    for symbol, fail_symbol in [("BRK-B", "BRK-B"), ("AAPL", "^AAPL")]:
        clock = Clock()
        calls = []
        class Ticker:
            def __init__(self, symbol): self.symbol = symbol
            @property
            def info(self):
                calls.append(self.symbol)
                if self.symbol == fail_symbol: raise error("0")
                return {}
        with patch.object(data_provider, "WORKER_YAHOO_COOLDOWN", clock.gate):
            result = make_provider(ticker=Ticker).get_ticker_metadata(symbol)
        assert result["status"] == "error"
        assert calls == (["BRK.B", "BRK-B"] if symbol == "BRK-B" else ["AAPL", "^AAPL"])


def test_download_original_429_never_reaches_index(isolated_worker):
    calls = []
    def download(symbol, **kwargs):
        calls.append(symbol)
        if symbol == "BRK-B": raise error("0")
        return pd.DataFrame()
    with patch("data_provider.time.sleep"):
        result = make_provider(download).get_daily_data_for_vendor_write("BRK-B", end_ts=1735862400)
    assert calls == ["BRK.B", "BRK.B", "BRK.B", "BRK-B"]
    assert result.reason == "RateLimit"
    assert isolated_worker.gate.blocked_reason() is None


def test_incidental_429_timeout_does_not_latch_and_retains_retry(isolated_worker):
    calls = []
    def download(symbol, **kwargs):
        calls.append(symbol)
        if len(calls) == 1:
            raise TimeoutError("timed out after 429 ms")
        return frame()
    with patch("data_provider.time.sleep") as sleeper, patch("data_provider.random.uniform", return_value=1):
        result = make_provider(download).get_daily_data("AAPL", end_ts=1735862400)
    assert result is not None
    assert calls == ["AAPL", "AAPL"]
    sleeper.assert_called_once_with(2.0)
    assert isolated_worker.gate.blocked_reason() is None


@pytest.mark.parametrize("message", ["HTTP 429 rejected", "429 Client Error: Too Many Requests", "YFRateLimitError('rate limited')", "HTTP/1.1 429"])
def test_contextual_text_429_still_fails_fast(message, isolated_worker):
    calls = []
    def download(symbol, **kwargs):
        calls.append(symbol)
        raise RuntimeError(message)
    assert make_provider(download).get_daily_data("BRK-B", end_ts=1735862400) is None
    assert calls == ["BRK.B"]
    assert isolated_worker.gate.blocked_reason() == LIFETIME_MESSAGE


def test_concurrent_same_symbol_capture_preserves_swallowed_429(isolated_worker):
    published, release = threading.Event(), threading.Event()
    outcomes = []
    calls = []
    def download(symbol, **kwargs):
        calls.append(symbol)
        if len(calls) == 1:
            provider.yf.shared._ERRORS[symbol] = "HTTP 429 swallowed"
            published.set()
            assert release.wait(timeout=5)
        else:
            # Simulate the installed vendor resetting its shared map on a new download.
            provider.yf.shared._ERRORS = {}
        return frame()
    provider = make_provider(download)
    thread = threading.Thread(target=lambda: outcomes.append(provider.get_daily_data_for_vendor_write("AAPL", end_ts=1735862400)))
    thread.start()
    try:
        assert published.wait(timeout=5)
        provider.get_daily_data("AAPL", end_ts=1735862400)
    finally:
        release.set()
        thread.join(timeout=5)
    assert not thread.is_alive() and calls == ["AAPL", "AAPL"]
    assert len(outcomes) == 1 and outcomes[0].reason == "RateLimit"
    assert isolated_worker.gate.blocked_reason() == LIFETIME_MESSAGE


def test_blocked_metadata_does_not_clear_admitted_download_shared_signal(isolated_worker):
    published, release = threading.Event(), threading.Event()
    outcomes = []
    def download(symbol, **kwargs):
        provider.yf.shared._ERRORS[symbol] = "HTTP 429 swallowed"
        published.set()
        assert release.wait(timeout=5)
        return frame()
    provider = make_provider(download, lambda _: pytest.fail("blocked metadata constructed a ticker"))
    thread = threading.Thread(target=lambda: outcomes.append(provider.get_daily_data_for_vendor_write("AAPL", end_ts=1735862400)))
    thread.start()
    try:
        assert published.wait(timeout=5)
        isolated_worker.gate.observe_rate_limit(error("1"))
        assert provider.get_ticker_metadata("AAPL")["status"] == "error"
        assert provider.yf.shared._ERRORS == {"AAPL": "HTTP 429 swallowed"}
    finally:
        release.set()
        thread.join(timeout=5)
    assert not thread.is_alive()
    assert len(outcomes) == 1 and outcomes[0].reason == "RateLimit"
    isolated_worker.mono += 1_000_000_000
    assert isolated_worker.gate.blocked_reason() == LIFETIME_MESSAGE


@pytest.mark.parametrize("logger_name", ["yfinance", "yfinance.fake_child"])
def test_log_only_429_sanitized_before_local_and_propagating_public_sinks(logger_name, isolated_worker):
    import logging
    logger = logging.getLogger(logger_name)
    root = logging.getLogger()
    local_text, stdout, stderr = io.StringIO(), io.StringIO(), io.StringIO()
    local, public = logging.StreamHandler(local_text), logging.StreamHandler(stdout)
    logger.addHandler(local)
    root.addHandler(public)
    factory_before = logging.getLogRecordFactory()
    def download(*a, **k):
        logger.warning("unrelated vendor warning remains")
        try:
            raise RuntimeError("sentinel-traceback-secret")
        except RuntimeError:
            logger.exception("HTTP %d private raw sentinel-header-secret", 429, stack_info=True)
        return frame()
    try:
        with contextlib.redirect_stderr(stderr):
            result = make_provider(download).get_daily_data_for_vendor_write("AAPL", end_ts=1735862400)
    finally:
        logger.removeHandler(local)
        root.removeHandler(public)
    assert result.reason == "RateLimit"
    assert "SA_WARN:YAHOO_RATE_LIMIT:AAPL:" in stderr.getvalue()
    for sink in (stdout, local_text):
        assert "sentinel" not in sink.getvalue()
        assert "unrelated vendor warning remains" in sink.getvalue()
    assert logging.getLogRecordFactory() is factory_before


@pytest.mark.parametrize("run_in_child", [False, True])
def test_explicit_http_error_429_redacted_and_observed_including_vendor_thread(run_in_child, isolated_worker):
    import logging
    logs = io.StringIO()
    handler = logging.StreamHandler(logs)
    root = logging.getLogger()
    root.addHandler(handler)
    completed = []
    def log_vendor():
        logging.getLogger("other.vendor").warning("HTTP Error 429 unrelated namespace")
        logging.getLogger("yfinance.internal").warning("timed out after 429 ms, preserved vendor warning")
        try:
            raise RuntimeError("private-vendor-trace-marker")
        except RuntimeError:
            logging.getLogger("yfinance.internal").exception("HTTP Error %d: private-vendor-header-marker", 429)
        completed.append(True)
    def download(*a, **k):
        if run_in_child:
            worker = threading.Thread(target=log_vendor)
            worker.start()
            worker.join(timeout=5)
            assert not worker.is_alive()
            # Admission is checked while the first vendor operation is still running.
            follow = make_provider(download=lambda *a, **k: pytest.fail("child 429 did not block a new call"))
            assert follow.get_daily_data("MSFT", end_ts=1735862400) is None
        else:
            log_vendor()
        return frame()
    try:
        result = make_provider(download).get_daily_data_for_vendor_write("AAPL", end_ts=1735862400)
    finally:
        root.removeHandler(handler)
    assert completed == [True]
    assert result.reason == "RateLimit"
    assert isolated_worker.gate.blocked_reason() == LIFETIME_MESSAGE
    captured = logs.getvalue()
    assert "private-vendor-" not in captured
    assert "HTTP Error 429 unrelated namespace" in captured
    assert "429 ms, preserved vendor warning" in captured


@pytest.mark.parametrize("run_in_child", [False, True])
def test_genuine_429_on_logrecord_retains_exposed_response(run_in_child, isolated_worker):
    import logging
    calls = []
    def emit():
        try:
            raise error("1")
        except RuntimeError:
            logging.getLogger("yfinance").exception("caught HTTP Error 429 with response")
    def download(*a, **k):
        calls.append(a[0])
        if len(calls) == 1:
            if run_in_child:
                worker = threading.Thread(target=emit)
                worker.start()
                worker.join(timeout=5)
                assert not worker.is_alive()
            else:
                emit()
        return frame()
    provider = make_provider(download)
    assert provider.get_daily_data_for_vendor_write("AAPL", end_ts=1735862400).reason == "RateLimit"
    isolated_worker.mono += 999_999_999
    assert provider.get_daily_data("MSFT", end_ts=1735862400) is None
    isolated_worker.mono += 1
    assert provider.get_daily_data("MSFT", end_ts=1735862400) is not None
    assert calls == ["AAPL", "MSFT"]


def test_stale_delegating_log_factory_inert_when_capture_is_reentered(isolated_worker):
    import logging
    logger = logging.getLogger("yfinance.factory_test")
    original = logging.getLogRecordFactory()
    external_calls = []
    saved = []
    def first_download(*a, **k):
        installed = logging.getLogRecordFactory()
        def external_factory(*args, **kwargs):
            record = installed(*args, **kwargs)
            external_calls.append(record.getMessage())
            return record
        saved.append(external_factory)
        logging.setLogRecordFactory(external_factory)
        return frame()
    try:
        assert make_provider(first_download).get_daily_data("AAPL", end_ts=1735862400) is not None
        assert logging.getLogRecordFactory() is saved[0]
        outside = logging.getLogRecordFactory()(logger.name, logging.ERROR, __file__, 1, "HTTP Error 429 outside idle capture", (), None)
        assert outside.getMessage() == "HTTP Error 429 outside idle capture"
        assert isolated_worker.gate.blocked_reason() is None
        # New capture wraps the external factory, which still delegates through the stale wrapper.
        def second_download(*a, **k):
            try:
                raise error("1")
            except RuntimeError:
                logger.exception("HTTP Error 429 inside active capture")
            return frame()
        assert make_provider(second_download).get_daily_data("MSFT", end_ts=1735862400) is None
        assert logging.getLogRecordFactory() is saved[0]
        isolated_worker.mono += 1_000_000_000
        assert isolated_worker.gate.blocked_reason() is None
        # The externally retained old wrapper left the new record intact;
        # only the newly installed outer capture owns its redaction.
        assert "HTTP Error 429 inside active capture" in external_calls
    finally:
        logging.setLogRecordFactory(original)


def test_child_429_with_multiple_admitted_operations_blocks_future_without_guessing_owner(isolated_worker):
    import logging
    release = threading.Event()
    both_admitted = threading.Barrier(3)
    results = []
    def download(*a, **k):
        both_admitted.wait(timeout=5)
        assert release.wait(timeout=5)
        return frame()
    provider = make_provider(download)
    threads = [threading.Thread(target=lambda s=s: results.append(provider.get_daily_data(s, end_ts=1735862400)))
               for s in ("AAPL", "MSFT")]
    for thread in threads:
        thread.start()
    try:
        both_admitted.wait(timeout=5)
        logging.getLogger("yfinance.internal").error("HTTP Error 429 unattributed to either active request")
        blocked = make_provider(download=lambda *a, **k: pytest.fail("gate missed unambiguous Yahoo 429"))
        assert blocked.get_daily_data("NVDA", end_ts=1735862400) is None
    finally:
        release.set()
        for thread in threads:
            thread.join(timeout=5)
            assert not thread.is_alive()
    assert len(results) == 2 and all(result is not None for result in results)
    assert isolated_worker.gate.blocked_reason() == LIFETIME_MESSAGE


@pytest.mark.parametrize("exposed_header", [False, True])
def test_same_thread_429_log_gates_new_admission_before_vendor_returns(exposed_header, isolated_worker):
    import logging
    logged, release = threading.Event(), threading.Event()
    first_results = []
    second_calls = []
    header_reads = []
    class Headers(dict):
        def items(self):
            header_reads.append(isolated_worker.mono)
            return super().items()
    first_error = error(headers=Headers({"Retry-After": "1"})) if exposed_header else RuntimeError("HTTP Error 429")
    def first_download(*a, **k):
        try:
            raise first_error
        except RuntimeError:
            logging.getLogger("yfinance.internal").exception("HTTP Error 429 local in-flight")
        logged.set()
        assert release.wait(timeout=5)
        # Real exception may be logged and then re-raised wrapped after time advances.
        if exposed_header:
            logging.getLogger("yfinance.internal").warning("HTTP Error 429 same operation summary")
            raise RuntimeError("vendor wrapped failure") from first_error
        return frame()
    def second_download(symbol, **kwargs):
        second_calls.append(symbol)
        return frame()
    first = make_provider(first_download)
    second = make_provider(second_download)
    thread = threading.Thread(target=lambda: first_results.append(first.get_daily_data_for_vendor_write("AAPL", end_ts=1735862400)))
    thread.start()
    try:
        assert logged.wait(timeout=5)
        assert thread.is_alive()
        with patch("data_provider.time.sleep") as sleeper:
            assert second.get_daily_data("MSFT", end_ts=1735862400, delay=5) is None
        sleeper.assert_not_called()
        assert second_calls == []
        if exposed_header:
            isolated_worker.mono += 999_999_999
            assert second.get_daily_data("MSFT", end_ts=1735862400) is None
            assert second_calls == []
            isolated_worker.mono += 1
            assert second.get_daily_data("MSFT", end_ts=1735862400) is not None
    finally:
        release.set()
        thread.join(timeout=5)
    assert not thread.is_alive()
    assert len(first_results) == 1
    assert first_results[0].status is data_provider.DailyVendorFetchStatus.INCOMPLETE
    assert first_results[0].reason == "RateLimit"
    if exposed_header:
        assert second.get_daily_data("NVDA", end_ts=1735862400) is not None
        assert second_calls == ["MSFT", "NVDA"]
        assert header_reads == [100]  # No second header read at wrapped completion.
    else:
        assert isolated_worker.gate.blocked_reason() == LIFETIME_MESSAGE

# Standalone IP02-F01: fresh evidence, not reconstruction of historical raw.
def _f01_foreign_log(exc):
    import logging
    failures = []
    done = threading.Event()
    def emit():
        try:
            logging.getLogger("yfinance.f01").error("HTTP 429 fake-only", exc_info=(type(exc), exc, None))
        except BaseException as failure:
            failures.append(failure)
        finally:
            done.set()
    worker = threading.Thread(target=emit)
    worker.start()
    try:
        assert done.wait(timeout=5)
    finally:
        worker.join(timeout=5)
    assert not worker.is_alive() and not failures


def _f01_counterexample(clock, text_policy):
    import json
    import logging
    reads, calls, events = [], [], []
    class Headers(dict):
        def items(self):
            reads.append(clock.mono)
            return super().items()
    exc = error(headers=Headers({"Retry-After": "1"}))
    def snapshot(stage):
        events.append({"stage": stage, "M": clock.mono, "U": clock.utc.isoformat(),
                       "active": len(data_provider._YfinanceFailureCapture._active),
                       "gate": clock.gate.blocked_reason(), "header_reads": len(reads)})
    def download(symbol, **kwargs):
        calls.append(symbol)
        if symbol == "AAPL":
            snapshot("admitted-before-first")
            _f01_foreign_log(exc)
            snapshot("child-concrete-first-committed")
            clock.mono = 600
            if text_policy:
                logging.getLogger("yfinance.f01").error("HTTP 429 parent summary without response")
            else:
                _f01_foreign_log(exc)
            snapshot("parent-text" if text_policy else "same-concrete-replayed")
        return frame()
    provider = make_provider(download)
    with patch("data_provider.time.sleep", side_effect=AssertionError("sleep forbidden")) as sleeper:
        first = provider.get_daily_data_for_vendor_write("AAPL", end_ts=1735862400)
        snapshot("owner-cleaned")
        clock.mono = 1_000_000_099
        before = provider.get_daily_data("MSFT", end_ts=1735862400)
        snapshot("D-minus-one")
        clock.mono = 1_000_000_100
        at = provider.get_daily_data("MSFT", end_ts=1735862400)
        snapshot("D-equality")
    actual = {"case": "R1-text-only" if text_policy else "R2-same-concrete-only",
              "events": events, "same_response_object": True, "concrete_log_count": 1 if text_policy else 2,
              "response_less_signal_count": 1 if text_policy else 0,
              "expected_D": 1_000_000_100, "header_read_M": reads, "network": calls,
              "fallback": 0, "sleep": sleeper.call_count, "first_status": first.status.value,
              "first_reason": first.reason, "rows_before_D": 0 if before is None else len(before),
              "rows_at_D": 0 if at is None else len(at)}
    print("F01_RAW=" + json.dumps(actual, sort_keys=True), flush=True)
    assert first.status == data_provider.DailyVendorFetchStatus.INCOMPLETE and first.reason == "RateLimit"
    assert before is None
    assert at is not None and len(at) == 1
    assert calls == ["AAPL", "MSFT"] and reads == [100] and sleeper.call_count == 0


def test_f01_r1_sole_live_child_finite_then_parent_text(isolated_worker):
    _f01_counterexample(isolated_worker, text_policy=True)


def test_f01_r2_same_foreign_response_observed_once(isolated_worker):
    _f01_counterexample(isolated_worker, text_policy=False)


def _f01_log(exc=None):
    import logging
    logging.getLogger("yfinance.f01").error("HTTP 429 fake-only secret-marker", exc_info=(type(exc), exc, None) if exc else None)


def _f01_join(threads):
    for thread in threads:
        thread.join(timeout=5)
        assert not thread.is_alive()


@pytest.mark.parametrize("value", ["0", "Sun, 20 Dec 2026 00:00:00 GMT", "Sunday, 20-Dec-26 00:00:00 GMT", "Sun Dec 20 00:00:00 2026"])
@pytest.mark.parametrize("signal", ["local", "child", "shared", "exception"])
def test_f01_zero_past_full_a_on_real_provider(value, signal, isolated_worker):
    clock = isolated_worker
    calls, samples = [], []
    class Headers(dict):
        def items(self):
            samples.append(clock.mono)
            return super().items()
    first = error(headers=Headers({"Retry-After": value}))
    def download(symbol, **kwargs):
        calls.append(symbol)
        if len(calls) == 1:
            _f01_foreign_log(first)
            if signal == "local": _f01_log()
            elif signal == "child": _f01_foreign_log(RuntimeError("HTTP 429"))
            elif signal == "shared": provider.yf.shared._ERRORS[symbol] = "HTTP 429 shared summary"
            else: raise RuntimeError("HTTP 429 direct summary")
        return frame()
    provider = make_provider(download)
    failed = provider.get_daily_data_for_vendor_write("AAPL", end_ts=1735862400)
    assert failed.reason == "RateLimit"
    assert clock.mono == 100 and clock.gate.blocked_reason() is None
    assert len(provider.get_daily_data("MSFT", end_ts=1735862400)) == 1
    assert calls == ["AAPL", "MSFT"] and samples == [100]


@pytest.mark.parametrize("finite", ["0", "1", "Sun Dec 20 00:00:00 2026"])
@pytest.mark.parametrize("kind", ["missing", "invalid", "unsafe", "headers-raise", "mixed-inaccessible"])
def test_f01_distinct_unknown_never_gets_a(finite, kind, isolated_worker):
    clock = isolated_worker
    if kind == "headers-raise":
        class Response:
            status_code = 429
            @property
            def headers(self): raise RuntimeError("private headers")
        bad = error(); bad.response = Response()
    elif kind == "mixed-inaccessible":
        class Inaccessible(RuntimeError):
            @property
            def response(self): raise RuntimeError("private response")
        bad = error("1"); bad.__cause__ = Inaccessible("HTTP 429")
    else:
        bad = error({"missing": None, "invalid": "bad", "unsafe": str(MAX_DEADLINE_NS)}[kind])
    def download(*args, **kwargs):
        _f01_log(error(finite))
        clock.mono = 2_000_000_100  # owner stays live after finite expiry
        _f01_log(bad)
        return frame()
    assert make_provider(download).get_daily_data_for_vendor_write("AAPL", end_ts=1735862400).reason == "RateLimit"
    assert clock.gate.blocked_reason() == LIFETIME_MESSAGE
    assert make_provider(lambda *a, **k: pytest.fail("unknown must gate")).get_daily_data("MSFT", end_ts=1735862400) is None


@pytest.mark.parametrize("values", [("1", "1"), ("1", "3"), ("3", "1"), ("1", "0")])
def test_f01_distinct_finite_compose_first_deadlines(values, isolated_worker):
    clock = isolated_worker
    reads = []
    class Headers(dict):
        def items(self): reads.append(clock.mono); return super().items()
    errors = [error(headers=Headers({"Retry-After": value})) for value in values]
    assert errors[0].response is not errors[1].response
    def download(*a, **k):
        _f01_foreign_log(errors[0]); clock.mono = 600
        _f01_log(errors[1]); _f01_foreign_log(errors[0])
        return frame()
    assert make_provider(download).get_daily_data_for_vendor_write("AAPL", end_ts=1735862400).reason == "RateLimit"
    expected = max(100+int(values[0])*1_000_000_000,600+int(values[1])*1_000_000_000)
    calls = []
    follow = make_provider(lambda *a, **k: calls.append(a[0]) or frame())
    clock.mono = expected-1
    assert follow.get_daily_data("MSFT", end_ts=1735862400) is None
    clock.mono = expected
    assert len(follow.get_daily_data("MSFT", end_ts=1735862400)) == 1
    assert reads == [100,600] and calls == ["MSFT"]


@pytest.mark.parametrize("signal", ["local", "foreign", "exception", "shared"])
@pytest.mark.parametrize("finite", [False, True])
def test_f01_parallel_unproven_text_always_terminal(signal, finite, isolated_worker):
    clock = isolated_worker
    entered_a, entered_b, accept, accepted, leave_a, leave_b = [threading.Event() for _ in range(6)]
    results, calls, observed = {}, [], []
    def download(symbol, **kwargs):
        calls.append(symbol)
        if symbol == "AAPL":
            entered_a.set(); assert accept.wait(timeout=5)
            if finite: _f01_log(error("0"))
            if signal == "local": _f01_log()
            elif signal == "foreign": _f01_foreign_log(RuntimeError("HTTP 429"))
            elif signal == "shared":
                provider.yf.shared._ERRORS[symbol] = "HTTP 429 shared at N2"
                # Existing inspect seam accepts while both callbacks are still live.
                data_provider._YfinanceFailureCapture._thread.stack[-1].inspect()
            else:
                accepted.set()
                raise RuntimeError("HTTP 429 direct at N2")
            observed.append((len(data_provider._YfinanceFailureCapture._active),clock.gate.blocked_reason()))
            accepted.set(); assert leave_a.wait(timeout=5)
        else:
            entered_b.set(); assert leave_b.wait(timeout=5)
        return frame()
    provider = make_provider(download)
    threads=[threading.Thread(target=lambda s=s: results.__setitem__(s, provider.get_daily_data(s,end_ts=1735862400))) for s in ("AAPL","MSFT")]
    threads[0].start()
    try:
        assert entered_a.wait(timeout=5)
        threads[1].start(); assert entered_b.wait(timeout=5)
        accept.set(); assert accepted.wait(timeout=5)
        if signal == "exception": threads[0].join(timeout=5); assert not threads[0].is_alive()
        assert clock.gate.blocked_reason() == LIFETIME_MESSAGE
        assert make_provider(lambda *a, **k: pytest.fail("N2 unknown gate missed")).get_daily_data("NVDA",end_ts=1735862400) is None
        leave_b.set(); threads[1].join(timeout=5); assert not threads[1].is_alive()
        # Accepted N2 evidence cannot gain a later N1 exemption at completion.
    finally:
        accept.set(); leave_a.set(); leave_b.set(); _f01_join([t for t in threads if t.ident is not None])
    assert results["MSFT"] is not None
    assert (results["AAPL"] is None) == (finite or signal != "foreign")
    assert calls == ["AAPL","MSFT"]
    assert signal == "exception" or observed == [(2,LIFETIME_MESSAGE)]


@pytest.mark.parametrize("mode", ["same", "distinct"])
def test_f01_parallel_concrete_replay_or_distinct_is_not_unknown(mode, isolated_worker):
    entered, release = threading.Event(), threading.Event()
    results, reads = [], []
    class Headers(dict):
        def items(self): reads.append(isolated_worker.mono); return super().items()
    first = error(headers=Headers({"Retry-After":"1"}))
    second = first if mode == "same" else error(headers=Headers({"Retry-After":"2"}))
    def hold(*a, **k): entered.set(); assert release.wait(timeout=5); return frame()
    worker=threading.Thread(target=lambda: results.append(make_provider(hold).get_daily_data("MSFT",end_ts=1735862400)))
    worker.start()
    try:
        assert entered.wait(timeout=5)
        def download(*a, **k):
            _f01_log(first); isolated_worker.mono=600; _f01_foreign_log(second)
            return frame()
        assert make_provider(download).get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason == "RateLimit"
    finally:
        release.set(); _f01_join([worker])
    assert results[0] is not None
    deadline = 1_000_000_100 if mode == "same" else 2_000_000_600
    isolated_worker.mono=deadline-1; assert isolated_worker.gate.blocked_reason() is not None
    isolated_worker.mono=deadline; assert isolated_worker.gate.blocked_reason() is None
    assert reads == ([100] if mode == "same" else [100,600])


@pytest.mark.parametrize("close_owner", [False, True])
@pytest.mark.parametrize("broken", [False, True])
def test_f01_pending_identity_replay_admission_and_child_drain(close_owner, broken, isolated_worker):
    clock=isolated_worker
    reading, finish_read, callback_done, let_owner_finish = [threading.Event() for _ in range(4)]
    reads, children, outcomes, events = [], [], [], []
    class Response:
        status_code=429
        @property
        def headers(self):
            reads.append(clock.mono)
            events.append("header-begin"); reading.set()
            assert finish_read.wait(timeout=5)
            events.append("header-end")
            if broken: raise RuntimeError("fake header failure")
            return {"Retry-After":"1"}
    exc=error(); exc.response=Response()
    def download(*a, **k):
        child=threading.Thread(target=lambda: _f01_log(exc)); children.append(child); child.start()
        assert reading.wait(timeout=5)
        # Same pending response from owner must neither wait nor read again.
        _f01_log(exc); events.append("pending-replay-returned")
        callback_done.set()
        if not close_owner: assert let_owner_finish.wait(timeout=5)
        return frame()
    provider=make_provider(download)
    provider.yf.shared._ERRORS["UNRELATED"]="unchanged"
    owner=threading.Thread(target=lambda: outcomes.append(provider.get_daily_data_for_vendor_write("AAPL",end_ts=1735862400)))
    owner.start()
    try:
        assert callback_done.wait(timeout=5)
        if close_owner: owner.join(timeout=5); assert not owner.is_alive()
        blocked=make_provider(lambda *a, **k: pytest.fail("pending admitted"))
        sentinel={"MSFT":"stale HTTP 429", "UNRELATED":"keep"}; blocked.yf.shared._ERRORS=sentinel.copy()
        import logging
        before=logging.getLogRecordFactory()
        assert blocked.get_daily_data("MSFT",end_ts=1735862400,delay=5) is None
        assert blocked.get_ticker_metadata("MSFT")["status"]=="error"
        assert blocked.yf.shared._ERRORS==sentinel and logging.getLogRecordFactory() is before
    finally:
        finish_read.set(); let_owner_finish.set(); _f01_join(children+[owner])
    assert reads==[100] and outcomes[0].reason=="RateLimit"
    clock.mono=1_000_000_100
    assert clock.gate.blocked_reason()==(LIFETIME_MESSAGE if broken else None)
    assert events==["header-begin","pending-replay-returned","header-end"]
    assert not data_provider._YfinanceFailureCapture._observations


def test_f01_reentrant_header_log_does_not_observe_or_wait_twice(isolated_worker):
    reads=[]
    class Response:
        status_code=429
        @property
        def headers(self):
            reads.append(isolated_worker.mono); _f01_log(exc)
            assert make_provider(lambda *a, **k: pytest.fail("pending missed")).get_daily_data("MSFT",end_ts=1735862400) is None
            return {"Retry-After":"0"}
    exc=error(); exc.response=Response()
    def download(*a,**k): _f01_log(exc); return frame()
    assert make_provider(download).get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    assert reads==[100] and isolated_worker.gate.blocked_reason() is None


@pytest.mark.parametrize("path", ["cause","context","shared"])
def test_f01_rethrows_and_shared_response_reuse_identity(path, isolated_worker):
    reads=[]
    class Headers(dict):
        def items(self): reads.append(isolated_worker.mono); return super().items()
    first=error(headers=Headers({"Retry-After":"1"}))
    def download(symbol,**kwargs):
        _f01_foreign_log(first); isolated_worker.mono=600
        if path=="shared": provider.yf.shared._ERRORS[symbol]=first
        else:
            wrapper=RuntimeError("HTTP 429 wrapper")
            if path=="cause": wrapper.__cause__=first
            else: wrapper.__context__=first
            raise wrapper
        return frame()
    provider=make_provider(download)
    assert provider.get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    isolated_worker.mono=1_000_000_100
    assert isolated_worker.gate.blocked_reason() is None and reads==[100]


@pytest.mark.parametrize("fresh_symbol", ["AAPL","MSFT"])
@pytest.mark.parametrize("fresh_failure", [False,True])
def test_f01_stale_shared_isolated_but_fresh_unknown_terminal(fresh_symbol,fresh_failure,isolated_worker):
    calls=[]
    def download(symbol,**kwargs):
        calls.append(symbol)
        if len(calls)==1:
            _f01_log(error("0")); provider.yf.shared._ERRORS[symbol]="HTTP 429 old summary"
        elif fresh_failure:
            provider.yf.shared._ERRORS[symbol]="HTTP 429 genuinely fresh failure"
        return frame()
    provider=make_provider(download); provider.yf.shared._ERRORS["UNRELATED"]="keep"
    assert provider.get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    result=provider.get_daily_data(fresh_symbol,end_ts=1735862400)
    assert (result is None)==fresh_failure
    assert isolated_worker.gate.blocked_reason()==(LIFETIME_MESSAGE if fresh_failure else None)
    assert provider.yf.shared._ERRORS["UNRELATED"]=="keep"
    assert calls==["AAPL",fresh_symbol]


def test_f01_expired_finite_owner_keeps_full_a_without_extending(isolated_worker):
    def download(*a,**k):
        _f01_log(error("1")); isolated_worker.mono=2_000_000_100
        assert isolated_worker.gate.blocked_reason() is None
        _f01_log(); return frame()
    assert make_provider(download).get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    assert isolated_worker.gate.blocked_reason() is None
    assert make_provider().get_daily_data("MSFT",end_ts=1735862400) is not None


@pytest.mark.parametrize("fault", [False,True])
def test_f01_cleanup_releases_owned_references_and_factory(fault,isolated_worker):
    import gc,weakref,logging
    refs=[]; original=logging.getLogRecordFactory()
    for index in range(8):
        def download(*a,**k):
            class Response:
                status_code=429
                headers={"Retry-After":"0"}
            exc=error(); exc.response=Response()
            capture=data_provider._YfinanceFailureCapture._thread.stack[-1]
            refs.extend([weakref.ref(exc.response),weakref.ref(capture)])
            _f01_log(exc); return frame()
        provider=make_provider(download)
        if fault:
            with patch.object(data_provider._YfinanceFailureCapture,"inspect",side_effect=RuntimeError("completion fault")):
                with pytest.raises(RuntimeError,match="completion fault"):
                    provider._yahoo_operation("AAPL",lambda:download())
        else:
            assert provider.get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
        assert logging.getLogRecordFactory() is original
    gc.collect()
    assert all(ref() is None for ref in refs)
    assert make_provider().get_daily_data("MSFT",end_ts=1735862400) is not None
    assert not data_provider._YfinanceFailureCapture._observations


def test_f01_nonweak_response_identity_never_uses_vendor_equality(isolated_worker):
    class Response:
        __slots__=()
        status_code=429
        headers={"Retry-After":"0"}
        def __eq__(self,other): raise AssertionError("vendor equality forbidden")
        def __hash__(self): raise AssertionError("vendor hash forbidden")
    exc=error();exc.response=Response()
    def download(*a,**k): _f01_log(exc); _f01_foreign_log(exc); return frame()
    assert make_provider(download).get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    assert make_provider().get_daily_data("MSFT",end_ts=1735862400) is not None
    assert not data_provider._YfinanceFailureCapture._observations


def test_f01_overlap_same_symbol_old_shared_does_not_transfer_rights_or_failure(isolated_worker):
    published, leave_old, new_entered, leave_new = [threading.Event() for _ in range(4)]
    calls=[]; results={}
    old_text="HTTP 429 accepted old summary"
    def download(*a,**k):
        calls.append(1)
        if len(calls)==1:
            _f01_log(error("0")); provider.yf.shared._ERRORS["AAPL"]=old_text
            data_provider._YfinanceFailureCapture._thread.stack[-1].inspect()
            published.set(); assert leave_old.wait(timeout=5)
        else:
            new_entered.set(); assert leave_new.wait(timeout=5)
        return frame()
    provider=make_provider(download)
    old=threading.Thread(target=lambda:results.__setitem__("old",provider.get_daily_data("AAPL",end_ts=1735862400)))
    new=threading.Thread(target=lambda:results.__setitem__("new",provider.get_daily_data("AAPL",end_ts=1735862400)))
    old.start()
    try:
        assert published.wait(timeout=5); new.start(); assert new_entered.wait(timeout=5)
        leave_old.set(); old.join(timeout=5); assert not old.is_alive()
        # The initial same-map/same-value sample is known older-generation data.
    finally:
        leave_old.set(); leave_new.set(); _f01_join([t for t in (old,new) if t.ident is not None])
    assert results["old"] is None and results["new"] is not None
    assert isolated_worker.gate.blocked_reason() is None and len(calls)==2


def test_f01_replaced_shared_map_same_text_is_fresh_evidence(isolated_worker):
    admitted, release=threading.Event(),threading.Event(); results=[]
    summary="HTTP 429 reused text instance"
    def download(symbol,**kwargs):
        _f01_log(error("0")); provider.yf.shared._ERRORS[symbol]=summary
        data_provider._YfinanceFailureCapture._thread.stack[-1].inspect()
        def hold(*a,**k): admitted.set(); assert release.wait(timeout=5); return frame()
        other=threading.Thread(target=lambda:results.append(make_provider(hold).get_daily_data("MSFT",end_ts=1735862400)))
        other.start()
        try:
            assert admitted.wait(timeout=5)
            provider.yf.shared._ERRORS={symbol:summary}
            data_provider._YfinanceFailureCapture._thread.stack[-1].inspect()
            assert isolated_worker.gate.blocked_reason()==LIFETIME_MESSAGE
        finally:
            release.set(); _f01_join([other])
        return frame()
    provider=make_provider(download)
    assert provider.get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    assert results[0] is not None


def test_f01_clock_order_once_before_header_and_response_replay(isolated_worker):
    events=[]
    def utc(): events.append(("UTC",OBSERVED.isoformat())); return OBSERVED
    def mono(): events.append(("M",isolated_worker.mono)); return isolated_worker.mono
    isolated_worker.gate._utc_now=utc; isolated_worker.gate._monotonic_ns=mono
    class Response:
        status_code=429
        @property
        def headers(self): events.append(("header",isolated_worker.mono)); return {"Retry-After":"1"}
    exc=error(); exc.response=Response()
    def download(*a,**k):
        _f01_log(exc); isolated_worker.mono=600; _f01_foreign_log(exc); return frame()
    assert make_provider(download).get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    assert events==[("UTC",OBSERVED.isoformat()),("M",100),("header",100)]
    isolated_worker.mono=1_000_000_100
    assert make_provider().get_daily_data("MSFT",end_ts=1735862400) is not None


def test_f01_pending_concrete_is_not_finite_for_unproven_text(isolated_worker):
    reading,finish=threading.Event(),threading.Event(); threads=[]; reads=[]
    class Response:
        status_code=429
        @property
        def headers(self):
            reads.append(1); reading.set(); assert finish.wait(timeout=5)
            return {"Retry-After":"0"}
    exc=error();exc.response=Response()
    def download(*a,**k):
        worker=threading.Thread(target=lambda:_f01_log(exc)); threads.append(worker);worker.start()
        try:
            assert reading.wait(timeout=5); _f01_log()
            assert isolated_worker.gate.blocked_reason()==LIFETIME_MESSAGE
        finally:
            finish.set();_f01_join(threads)
        return frame()
    assert make_provider(download).get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    assert reads==[1] and isolated_worker.gate.blocked_reason()==LIFETIME_MESSAGE


def test_f01_replayed_records_redacted_in_root_and_vendor_handlers(isolated_worker):
    import logging
    root=logging.getLogger();logger=logging.getLogger("yfinance.f01")
    root_out,vendor_out=io.StringIO(),io.StringIO()
    root_handler,vendor_handler=logging.StreamHandler(root_out),logging.StreamHandler(vendor_out)
    root.addHandler(root_handler);logger.addHandler(vendor_handler)
    exc=error("0")
    def download(*a,**k):
        _f01_log(exc);_f01_foreign_log(exc);_f01_log();return frame()
    try:
        assert make_provider(download).get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    finally:
        root.removeHandler(root_handler);logger.removeHandler(vendor_handler)
    for output in (root_out.getvalue(),vendor_out.getvalue()):
        assert "secret-marker" not in output and "private-token" not in output
        assert output.count("vendor log details suppressed") == 3


def test_f01_unattributed_record_not_pinned_by_later_turnover(isolated_worker):
    import gc,weakref
    first_entered,second_entered,third_entered,release_first,release_second,release_third=[threading.Event() for _ in range(6)]
    results=[]
    def hold(entered,release):
        def download(*a,**k): entered.set();assert release.wait(timeout=5);return frame()
        return lambda:results.append(make_provider(download).get_daily_data("AAPL",end_ts=1735862400))
    threads=[threading.Thread(target=hold(e,r)) for e,r in [(first_entered,release_first),(second_entered,release_second),(third_entered,release_third)]]
    threads[0].start();threads[1].start()
    try:
        assert first_entered.wait(timeout=5) and second_entered.wait(timeout=5)
        class Response:
            status_code=429;headers={"Retry-After":"0"}
        exc=error();exc.response=Response();ref=weakref.ref(exc.response)
        _f01_log(exc) # foreign/unattributed N2
        threads[2].start();assert third_entered.wait(timeout=5)
        _f01_log(exc) # replay cannot make unrelated newcomer a retention owner
        del exc
        release_first.set();release_second.set();_f01_join(threads[:2]);gc.collect()
        assert ref() is None and threads[2].is_alive()
    finally:
        release_first.set();release_second.set();release_third.set();_f01_join([t for t in threads if t.ident is not None])
    assert len(results)==3 and all(result is not None for result in results)


@pytest.mark.parametrize("stage", ["constructor","info","fast_info","history"])
def test_f01_metadata_child_then_text_same_contract(stage,isolated_worker):
    seen=[]
    def fail(): _f01_foreign_log(error("0"));_f01_log()
    class Ticker:
        @property
        def info(self):
            seen.append("info")
            if stage=="info": fail()
            return {"shortName":"Test"}
        @property
        def fast_info(self):
            seen.append("fast_info")
            if stage=="fast_info":fail()
            return {}
        def history(self,**kwargs):
            seen.append("history");fail();return frame()
    def construct(symbol):
        seen.append("constructor")
        if stage=="constructor":fail()
        return Ticker()
    result=make_provider(ticker=construct).get_ticker_metadata("AAPL")
    assert result["status"]=="error" and result["message"]=="Rate limited (HTTP 429)"
    assert seen[-1]==stage and isolated_worker.gate.blocked_reason() is None
    assert make_provider().get_daily_data("MSFT",end_ts=1735862400) is not None


def test_f01_removed_second_owner_allows_only_now_sole_live_text(isolated_worker):
    entered,release=threading.Event(),threading.Event();other_result=[]
    def hold(*a,**k):entered.set();assert release.wait(timeout=5);return frame()
    other=threading.Thread(target=lambda:other_result.append(make_provider(hold).get_daily_data("MSFT",end_ts=1735862400)))
    other.start()
    try:
        assert entered.wait(timeout=5)
        def download(*a,**k):
            _f01_log(error("0"))
            release.set();_f01_join([other])
            _f01_log()
            return frame()
        assert make_provider(download).get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    finally:
        release.set();_f01_join([other])
    assert other_result[0] is not None and isolated_worker.gate.blocked_reason() is None


def test_f01_two_finite_owners_still_cannot_exempt_unknown(isolated_worker):
    entered,release=threading.Event(),threading.Event();results=[]
    def hold(*a,**k):_f01_log(error("0"));entered.set();assert release.wait(timeout=5);return frame()
    other=threading.Thread(target=lambda:results.append(make_provider(hold).get_daily_data("MSFT",end_ts=1735862400)))
    other.start()
    try:
        assert entered.wait(timeout=5)
        def download(*a,**k):_f01_log(error("0"));_f01_log();return frame()
        assert make_provider(download).get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
        assert isolated_worker.gate.blocked_reason()==LIFETIME_MESSAGE
    finally:
        release.set();_f01_join([other])
    assert results==[None]


def test_f01_fully_drained_response_is_not_permanent_history(isolated_worker):
    reads=[]
    class Headers(dict):
        def items(self):reads.append(isolated_worker.mono);return super().items()
    exc=error(headers=Headers({"Retry-After":"1"}))
    def download(*a,**k):_f01_log(exc);return frame()
    provider=make_provider(download)
    assert provider.get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    isolated_worker.mono=1_000_000_100
    assert provider.get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    isolated_worker.mono=2_000_000_099
    assert make_provider().get_daily_data("MSFT",end_ts=1735862400) is None
    isolated_worker.mono+=1
    assert make_provider().get_daily_data("MSFT",end_ts=1735862400) is not None
    assert reads==[100,1_000_000_100]


@pytest.mark.parametrize("which", ["utc","monotonic"])
def test_f01_clock_fault_releases_pending_into_lifetime(which,isolated_worker):
    def broken():raise RuntimeError("fake observation clock fault")
    if which=="utc":isolated_worker.gate._utc_now=broken
    else:isolated_worker.gate._monotonic_ns=broken
    def download(*a,**k):_f01_log(error("0"));return frame()
    assert make_provider(download).get_daily_data_for_vendor_write("AAPL",end_ts=1735862400).reason=="RateLimit"
    assert isolated_worker.gate.blocked_reason()==LIFETIME_MESSAGE
    assert not data_provider._YfinanceFailureCapture._observations


def test_f01_baseexception_during_first_claim_releases_all_components(isolated_worker):
    class StopObservation(BaseException):pass
    class Response:
        status_code=429
        @property
        def headers(self):raise StopObservation("fake interrupt")
    exc=error();exc.response=Response();exc.__cause__=error("0")
    def download():_f01_log(exc)
    with pytest.raises(StopObservation):make_provider()._yahoo_operation("AAPL",download)
    assert isolated_worker.gate.blocked_reason()==LIFETIME_MESSAGE
    assert not data_provider._YfinanceFailureCapture._observations
    assert not data_provider._YfinanceFailureCapture._active


def test_f01_audit1_terminal_decision_and_removal_are_one_boundary(isolated_worker):
    import json
    decided,finish=threading.Event(),threading.Event();outcomes=[];observed={}
    original=data_provider._YfinanceFailureCapture.complete_rate_limit
    def split(capture,*args):
        result=original(capture,*args)
        if capture._symbol=="AAPL":
            decided.set();assert finish.wait(timeout=5)
        return result
    provider=make_provider()
    thread=threading.Thread(target=lambda:outcomes.append(provider.get_daily_data("AAPL",end_ts=1735862400)))
    with patch.object(data_provider._YfinanceFailureCapture,"complete_rate_limit",split):
        thread.start()
        try:
            assert decided.wait(timeout=5)
            observed["active_after_terminal_decision"]=len(data_provider._YfinanceFailureCapture._active)
            _f01_log(error("0"))
        finally:
            finish.set();_f01_join([thread])
    observed["healthy_rows"]=0 if outcomes[0] is None else len(outcomes[0])
    print("AUDIT1_RAW="+json.dumps(observed),flush=True)
    assert not (observed["active_after_terminal_decision"] and observed["healthy_rows"])
    assert make_provider().get_daily_data("MSFT",end_ts=1735862400) is not None


def test_f01_audit2_ambiguous_same_symbol_shared_does_not_blame_either(isolated_worker):
    import json
    both=threading.Barrier(3);leave_a,leave_b,first_done=threading.Event(),threading.Event(),threading.Event();calls=[];outcomes={}
    def download(*a,**k):
        slot=len(calls);calls.append(slot);both.wait(timeout=5)
        assert (leave_a if slot==0 else leave_b).wait(timeout=5)
        return frame()
    provider=make_provider(download)
    def run(n):
        outcomes[n]=provider.get_daily_data("AAPL",end_ts=1735862400)
        first_done.set()
    threads=[threading.Thread(target=run,args=(n,)) for n in range(2)]
    for thread in threads:thread.start()
    try:
        both.wait(timeout=5)
        provider.yf.shared._ERRORS["AAPL"]="HTTP 429 ambiguous after both admitted"
        leave_a.set()
        assert first_done.wait(timeout=5)
        assert isolated_worker.gate.blocked_reason()==LIFETIME_MESSAGE
    finally:
        leave_a.set();leave_b.set();_f01_join(threads)
    observed={"rows":[0 if outcomes[n] is None else len(outcomes[n]) for n in range(2)],"gate":isolated_worker.gate.blocked_reason(),"calls":len(calls)}
    print("AUDIT2_RAW="+json.dumps(observed),flush=True)
    assert observed["rows"]==[1,1] and observed["gate"]==LIFETIME_MESSAGE


def test_f01_audit3_later_owner_cannot_graft_retained_identity(isolated_worker):
    import gc,json,weakref
    admitted_a,admitted_b,admitted_c,release_a,release_b,release_c,check_text=[threading.Event() for _ in range(7)]
    results=[];gate=[]
    def hold(entered,release):
        def download(*a,**k):entered.set();assert release.wait(timeout=5);return frame()
        return lambda:results.append(make_provider(download).get_daily_data("AAPL",end_ts=1735862400))
    a=threading.Thread(target=hold(admitted_a,release_a));b=threading.Thread(target=hold(admitted_b,release_b))
    a.start();b.start();c=None
    try:
        assert admitted_a.wait(timeout=5) and admitted_b.wait(timeout=5)
        class Response:
            status_code=429;headers={"Retry-After":"0"}
        exc=error();exc.response=Response();ref=weakref.ref(exc.response);box=[exc];del exc
        _f01_log(box[0])
        def later(*args,**kwargs):
            _f01_log(box[0]);admitted_c.set();assert check_text.wait(timeout=5)
            _f01_log();gate.append(isolated_worker.gate.blocked_reason())
            assert release_c.wait(timeout=5);return frame()
        c=threading.Thread(target=lambda:results.append(make_provider(later).get_daily_data("NVDA",end_ts=1735862400)))
        c.start();assert admitted_c.wait(timeout=5);box.clear()
        release_a.set();release_b.set();_f01_join([a,b]);gc.collect()
        collected=ref() is None
        check_text.set();release_c.set();_f01_join([c])
    finally:
        release_a.set();release_b.set();check_text.set();release_c.set();_f01_join([t for t in [a,b,c] if t is not None])
    print("AUDIT3_RAW="+json.dumps({"response_collected_while_C_live":collected,"C_text_gate":gate}),flush=True)
    assert collected and gate==[LIFETIME_MESSAGE]


def test_f01_audit4_collected_shared_survives_owner_cleanup_and_map_reset(isolated_worker):
    import json
    published,finish_old,handoff,resume,old_done=[threading.Event() for _ in range(5)]
    outcomes={};original=data_provider._YfinanceFailureCapture._sample_shared
    def paused(capture,*args):
        if threading.current_thread().name=="F01-new-admission" and capture._symbol=="AAPL":
            handoff.set();assert resume.wait(timeout=5)
        return original(capture,*args)
    def download(symbol,**kwargs):
        if symbol=="AAPL":
            provider.yf.shared._ERRORS[symbol]=error("1")
            published.set();assert finish_old.wait(timeout=5)
        return frame()
    provider=make_provider(download)
    def old_run():outcomes["A"]=provider.get_daily_data("AAPL",end_ts=1735862400);old_done.set()
    a=threading.Thread(target=old_run);b=threading.Thread(name="F01-new-admission",target=lambda:outcomes.__setitem__("B",provider.get_daily_data("MSFT",end_ts=1735862400)))
    with patch.object(data_provider._YfinanceFailureCapture,"_sample_shared",paused):
        a.start()
        try:
            assert published.wait(timeout=5);b.start();assert handoff.wait(timeout=5)
            provider.yf.shared._ERRORS={}
            finish_old.set();assert old_done.wait(timeout=5)
        finally:
            finish_old.set();resume.set();_f01_join([t for t in (a,b) if t.ident is not None])
    isolated_worker.mono=1_000_000_099;before=isolated_worker.gate.blocked_reason()
    isolated_worker.mono+=1;at=isolated_worker.gate.blocked_reason()
    print("AUDIT4_RAW="+json.dumps({"before_D":before,"at_D":at,"A_rows":0 if outcomes['A'] is None else len(outcomes['A'])}),flush=True)
    assert before is not None and before!=LIFETIME_MESSAGE and at is None


def test_f01_audit5_already_entered_log_sanitizes_after_generation_closes(isolated_worker):
    import logging,json
    formatting,resume=threading.Event(),threading.Event();children=[]
    sink=io.StringIO();handler=logging.StreamHandler(sink);logger=logging.getLogger("yfinance.f01.formatting");logger.addHandler(handler)
    class Message:
        def __str__(self):formatting.set();assert resume.wait(timeout=5);return "HTTP 429 secret-after-close"
    def download(*a,**k):
        child=threading.Thread(target=lambda:logger.error(Message()));children.append(child);child.start()
        assert formatting.wait(timeout=5);return frame()
    try:
        result=make_provider(download).get_daily_data("AAPL",end_ts=1735862400)
        assert result is not None
    finally:
        resume.set();_f01_join(children);logger.removeHandler(handler)
    observed={"secret_leaked":"secret-after-close" in sink.getvalue(),"gate":isolated_worker.gate.blocked_reason()}
    print("AUDIT5_RAW="+json.dumps(observed),flush=True)
    assert not observed["secret_leaked"] and observed["gate"] is None


@pytest.mark.parametrize("throws", [False,True])
def test_f01_audit6_unclassified_normal_shared_never_opens_cooldown(throws,isolated_worker):
    import json
    published,formatting,resume,finish_old=[threading.Event() for _ in range(4)];results={};faults=[]
    class Ordinary:
        def __str__(self):
            if threading.current_thread().name=="F01-ordinary-observer":
                formatting.set();assert resume.wait(timeout=5)
            if throws:raise RuntimeError("ordinary formatting failed")
            return "ordinary non-rate provider diagnostic"
    provider=make_provider()
    def old_callback():
        provider.yf.shared._ERRORS["AAPL"]=Ordinary();published.set();assert finish_old.wait(timeout=5);return frame()
    def run(name,symbol,callback):
        try:results[name]=provider._yahoo_operation(symbol,callback)
        except Exception as exc:faults.append(type(exc).__name__)
    a=threading.Thread(target=run,args=("A","AAPL",old_callback));b=threading.Thread(name="F01-ordinary-observer",target=run,args=("B","MSFT",frame))
    a.start()
    try:
        assert published.wait(timeout=5);b.start();assert formatting.wait(timeout=5)
        gate_during=isolated_worker.gate.blocked_reason()
        c=make_provider().get_daily_data("NVDA",end_ts=1735862400)
    finally:
        resume.set();finish_old.set();_f01_join([t for t in (a,b) if t.ident is not None])
    observed={"throws":throws,"gate_during_unclassified":gate_during,"gate_after":isolated_worker.gate.blocked_reason(),"C_rows":0 if c is None else len(c),"ordinary_faults":faults}
    print("AUDIT6_RAW="+json.dumps(observed),flush=True)
    assert observed["gate_during_unclassified"] is None and observed["gate_after"] is None and observed["C_rows"]==1


@pytest.mark.parametrize("recognize_before_close", [False,True])
def test_f01_audit7_late_shared_has_one_recognition_acceptance_boundary(recognize_before_close,isolated_worker):
    import json
    inspected,close_old,collected,classify,new_done=[threading.Event() for _ in range(5)]
    outcomes={};original_inspect=data_provider._YfinanceFailureCapture.inspect;original_sample=data_provider._YfinanceFailureCapture._sample_shared
    def after_inspect(capture):
        result=original_inspect(capture)
        if capture._symbol=="AAPL":inspected.set();assert close_old.wait(timeout=5)
        return result
    def before_classify(capture,*args):
        if threading.current_thread().name=="F01-late-observer":collected.set();assert classify.wait(timeout=5)
        return original_sample(capture,*args)
    provider=make_provider()
    def run_a():outcomes["A"]=provider.get_daily_data("AAPL",end_ts=1735862400)
    def run_b():outcomes["B"]=provider.get_daily_data("MSFT",end_ts=1735862400);new_done.set()
    a=threading.Thread(target=run_a);b=threading.Thread(name="F01-late-observer",target=run_b)
    with patch.object(data_provider._YfinanceFailureCapture,"inspect",after_inspect),patch.object(data_provider._YfinanceFailureCapture,"_sample_shared",before_classify):
        a.start()
        try:
            assert inspected.wait(timeout=5)
            provider.yf.shared._ERRORS["AAPL"]=error("1")
            b.start();assert collected.wait(timeout=5)
            unclassified=isolated_worker.gate.blocked_reason()
            provider.yf.shared._ERRORS={}
            if recognize_before_close:
                classify.set();assert new_done.wait(timeout=5);close_old.set()
            else:
                close_old.set();a.join(timeout=5);assert not a.is_alive();classify.set()
        finally:
            close_old.set();classify.set();_f01_join([t for t in (a,b) if t.ident is not None])
    isolated_worker.mono=1_000_000_099;before=isolated_worker.gate.blocked_reason()
    isolated_worker.mono+=1;at=isolated_worker.gate.blocked_reason()
    observed={"recognize_before_close":recognize_before_close,"unclassified_gate":unclassified,"A_rows":0 if outcomes['A'] is None else len(outcomes['A']),"before_D":before,"at_D":at}
    print("AUDIT7_RAW="+json.dumps(observed),flush=True)
    assert unclassified is None
    assert observed["A_rows"]==(0 if recognize_before_close else 1)
    assert before is not None and before!=LIFETIME_MESSAGE and at is None


@pytest.mark.parametrize("chain", ["cause","context"])
def test_f01_audit8_shared_generic_nested_rate_limit_preserves_canonical_chain(chain,isolated_worker):
    import json
    outer=RuntimeError("arbitrary outer wrapper")
    inner=RuntimeError("HTTP 429 Too Many Requests")
    if chain=="cause":outer.__cause__=inner
    else:outer.__context__=inner
    calls=[]
    def download(symbol,**kwargs):calls.append(symbol);provider.yf.shared._ERRORS[symbol]=outer;return frame()
    provider=make_provider(download)
    result=provider.get_daily_data("AAPL",end_ts=1735862400)
    observed={"chain":chain,"rows":0 if result is None else len(result),"gate":isolated_worker.gate.blocked_reason(),"calls":calls}
    print("AUDIT8_RAW="+json.dumps(observed),flush=True)
    assert observed["rows"]==0 and observed["gate"]==LIFETIME_MESSAGE and calls==["AAPL"]


def test_f01_audit9_throwing_owner_diagnostic_cannot_abort_unrelated_sampler(isolated_worker):
    import json
    published,finish_a=threading.Event(),threading.Event();calls=[];results={};faults={}
    class Ordinary:
        def __str__(self):raise RuntimeError("owner A ordinary formatting failure")
    provider=make_provider()
    def callback_a():provider.yf.shared._ERRORS["AAPL"]=Ordinary();published.set();assert finish_a.wait(timeout=5);return frame()
    def callback_b():calls.append("MSFT");return frame()
    def run(name,symbol,callback):
        try:results[name]=provider._yahoo_operation(symbol,callback)
        except Exception as exc:faults[name]=type(exc).__name__
    a=threading.Thread(target=run,args=("A","AAPL",callback_a));a.start()
    try:
        assert published.wait(timeout=5);run("B","MSFT",callback_b)
    finally:
        finish_a.set();_f01_join([a])
    observed={"calls":calls,"B_rows":len(results['B']) if 'B' in results else 0,"faults":faults,"gate":isolated_worker.gate.blocked_reason()}
    print("AUDIT9_RAW="+json.dumps(observed),flush=True)
    assert calls==["MSFT"] and observed["B_rows"]==1 and faults=={"A":"RuntimeError"} and observed["gate"] is None


@pytest.mark.parametrize("chain", ["cause","context"])
@pytest.mark.parametrize("finite", [False,True])
def test_f01_guarded_shared_formatter_cannot_hide_other_chain_evidence(chain,finite,isolated_worker):
    class BrokenOuter(RuntimeError):
        def __str__(self):raise RuntimeError("unformattable outer diagnostic")
    outer=BrokenOuter();inner=error("0") if finite else RuntimeError("HTTP 429 Too Many Requests")
    if chain=="cause":outer.__cause__=inner
    else:outer.__context__=inner
    calls=[]
    def download(symbol,**kwargs):calls.append(symbol);provider.yf.shared._ERRORS[symbol]=outer;return frame()
    provider=make_provider(download)
    result=provider.get_daily_data_for_vendor_write("AAPL",end_ts=1735862400)
    assert result.status==data_provider.DailyVendorFetchStatus.INCOMPLETE and result.reason=="RateLimit"
    assert calls==["AAPL"]
    assert isolated_worker.gate.blocked_reason()==(None if finite else LIFETIME_MESSAGE)
    following=make_provider().get_daily_data("MSFT",end_ts=1735862400)
    assert (following is not None)==finite

def test_receipt_uses_original_observation_and_never_adds_clock_reads_or_shortens_admission():
    clock = Clock()
    calls = []
    clock.gate._utc_now = lambda: (calls.append("utc"), clock.utc)[1]
    clock.gate._monotonic_ns = lambda: (calls.append("mono"), clock.mono)[1]
    clock.gate.observe_rate_limit(error("1"))
    assert calls == ["utc", "mono"]
    assert clock.gate.resume_diagnostic() == ("until", "2026-12-20T00:00:02Z")
    assert calls == ["utc", "mono"]
    clock.mono = 100 + NANOSECONDS_PER_SECOND - 1
    assert clock.gate.blocked_reason() is not None
    clock.mono += 1
    assert clock.gate.blocked_reason() is None


def test_receipt_distinguishes_pending_lifetime_and_an_unrepresentable_wall_clock():
    clock = Clock()
    clock.gate._begin_observation()
    assert clock.gate.resume_diagnostic() == ("unknown", None)
    clock.gate._finish_observation(None)
    assert clock.gate.resume_diagnostic() == ("workerLifetime", None)
    too_late = Clock(utc=datetime.max.replace(tzinfo=UTC))
    too_late.gate.observe_rate_limit(error("1"))
    assert too_late.gate.resume_diagnostic() == ("unknown", None)
    assert too_late.gate.blocked_reason() is not None


def test_receipt_gate_finite_retry_after_uses_real_nested_shared_error_capture(isolated_worker):
    calls = []
    class Unprintable(RuntimeError):
        def __str__(self):
            raise RuntimeError("Do not use formatted errors for the receipt")
    outer = Unprintable()
    outer.__context__ = error("1")
    def download(symbol, **kwargs):
        calls.append(symbol)
        provider.yf.shared._ERRORS[symbol] = outer
        return frame()
    provider = make_provider(download=download)
    result = provider.get_daily_data_for_vendor_write("AAPL", delay=0)
    assert result.reason == "RateLimit"
    assert isolated_worker.gate.resume_diagnostic() == ("until", "2026-12-20T00:00:02Z")
    assert calls == ["AAPL"]


@pytest.mark.parametrize("wall_advance_ms", [-30_000, 500])
def test_receipt_backward_clock_is_unknown_even_with_a_later_monotonic_deadline(wall_advance_ms):
    from yahoo_cooldown import COOLDOWN_MESSAGE, OBSERVED_MESSAGE

    clock = Clock()
    assert clock.gate.observe_rate_limit(error("10")) == OBSERVED_MESSAGE
    assert clock.gate.resume_diagnostic() == ("until", "2026-12-20T00:00:11Z")
    clock.utc += timedelta(milliseconds=wall_advance_ms)
    clock.mono += NANOSECONDS_PER_SECOND
    assert clock.gate.observe_rate_limit(error("12")) == OBSERVED_MESSAGE
    assert clock.gate.resume_diagnostic() == ("unknown", None)
    clock.mono = 100 + 13 * NANOSECONDS_PER_SECOND - 1
    assert clock.gate.blocked_reason() == COOLDOWN_MESSAGE
    clock.mono += 1
    assert clock.gate.blocked_reason() is None


def test_receipt_coherent_observations_use_the_retained_later_deadline_even_out_of_order():
    from yahoo_cooldown import COOLDOWN_MESSAGE

    clock = Clock()
    later_ns = clock.mono + NANOSECONDS_PER_SECOND
    clock.gate._begin_observation()
    older = (clock.utc, clock.mono, clock.mono + 10 * NANOSECONDS_PER_SECOND)
    clock.gate._begin_observation()
    clock.gate._finish_observation((clock.utc + timedelta(seconds=1), later_ns, later_ns))
    assert clock.gate.resume_diagnostic() == ("unknown", None)
    clock.gate._finish_observation(older)
    assert clock.gate.resume_diagnostic() == ("until", "2026-12-20T00:00:11Z")
    clock.mono = 100 + 10 * NANOSECONDS_PER_SECOND - 1
    assert clock.gate.blocked_reason() == COOLDOWN_MESSAGE
    clock.mono += 1
    assert clock.gate.blocked_reason() is None

def test_receipt_clock_anchor_survives_expiry_without_affecting_admission():
    clock = Clock()
    clock.gate.observe_rate_limit(error("0"))
    assert clock.gate.blocked_reason() is None
    clock.mono += NANOSECONDS_PER_SECOND
    clock.utc -= timedelta(seconds=30)
    clock.gate.observe_rate_limit(error("1"))
    assert clock.gate.resume_diagnostic() == ("unknown", None)
    clock.mono += NANOSECONDS_PER_SECOND - 1
    assert clock.gate.blocked_reason() is not None
    clock.mono += 1
    assert clock.gate.blocked_reason() is None
