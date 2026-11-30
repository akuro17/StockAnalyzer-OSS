"""Yahoo spelling of share-class tickers (owner decision D-08-8d = C) and of vendor-suffixed symbols (continuous futures `=F`, currency pairs `=X`).

`7203-T` must be asked as `7203.T`, but `BRK-B` only exists at Yahoo with the hyphen. The provider rewrites a trailing "-X" to ".X",
so when that spelling returns nothing it retries ONCE with the original spelling (only when the two spellings differ).
No network: a scripted fake yf records every symbol asked.
A vendor-suffixed symbol (`CL=F`, `JPY=X`, `EURUSD=X`) is requested unchanged: no hyphen rewrite, no Japanese-code suffix, no retry when found.
"""

import datetime
import sys
from pathlib import Path

import pandas as pd
import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "StockAnalyzer.Python"))
import data_provider  # noqa: E402


def _frame(symbol):
    index = pd.DatetimeIndex(["2024-01-02", "2024-01-03"], name="Date")
    data = {(field, symbol): [1.0, 2.0] for field in ("Open", "High", "Low", "Close", "Volume")}
    frame = pd.DataFrame(data, index=index)
    frame.columns = pd.MultiIndex.from_tuples(frame.columns)
    return frame


class FakeYf:
    """Answers only for the symbols in `known`; every other symbol is an empty frame (Yahoo: No data found)."""

    def __init__(self, *known, failing=()):
        self.known = set(known)
        self.failing = set(failing)
        self.asked = []

    def download(self, symbol, **kwargs):
        self.asked.append(symbol)
        if symbol in self.failing:
            raise RuntimeError("network down")
        return _frame(symbol) if symbol in self.known else pd.DataFrame()


@pytest.fixture(autouse=True)
def _no_sleep(monkeypatch):
    monkeypatch.setattr(data_provider.time, "sleep", lambda *_: None)


def _fetch(yf, symbol, start_ts=0, end_ts=None):
    provider = data_provider.StockDataProvider()
    provider.yf = yf
    return provider.get_daily_data(symbol, start_ts=start_ts, end_ts=end_ts)


def test_share_class_ticker_is_found_with_the_original_hyphen_spelling_after_the_dot_spelling_is_empty():
    yf = FakeYf("BRK-B")
    df = _fetch(yf, "BRK-B")
    assert df is not None and len(df) == 2
    assert yf.asked == ["BRK.B", "BRK.B", "BRK.B", "BRK-B"]  # 3 attempts with the rewritten spelling, then ONE retry


def test_market_suffix_ticker_is_found_at_once_and_never_retried():
    yf = FakeYf("7203.T")
    assert _fetch(yf, "7203-T") is not None
    assert yf.asked == ["7203.T"]


def test_four_character_japanese_code_is_normalized_and_found_with_the_dot_spelling():
    yf = FakeYf("7203.T")
    assert _fetch(yf, "7203") is not None
    assert yf.asked == ["7203.T"]


def test_ticker_without_a_suffix_gets_no_original_spelling_retry():
    yf = FakeYf()  # nothing is known: AAPL -> 3 attempts, then the index retry only
    assert _fetch(yf, "AAPL") is None
    assert yf.asked == ["AAPL", "AAPL", "AAPL", "^AAPL"]


def test_nothing_found_in_either_spelling_ends_with_the_index_retry_and_none():
    yf = FakeYf()
    assert _fetch(yf, "ZZZ-B") is None
    assert yf.asked == ["ZZZ.B", "ZZZ.B", "ZZZ.B", "ZZZ-B", "^ZZZ.B"]  # exactly one original-spelling request


def test_a_failing_original_spelling_retry_does_not_stop_the_index_retry():
    yf = FakeYf("^ZZZ.B", failing=("ZZZ-B",))
    assert _fetch(yf, "ZZZ-B") is not None
    assert yf.asked[-2:] == ["ZZZ-B", "^ZZZ.B"]


@pytest.mark.parametrize("start_ts,end_ts", [
    (0, None),
    (int(datetime.datetime(2024, 1, 1, tzinfo=datetime.timezone.utc).timestamp()), None),
    (int(datetime.datetime(2024, 1, 1, tzinfo=datetime.timezone.utc).timestamp()),
     int(datetime.datetime(2024, 2, 1, tzinfo=datetime.timezone.utc).timestamp())),
])
def test_the_original_spelling_retry_works_in_every_request_shape(start_ts, end_ts):
    yf = FakeYf("BRK-A")
    assert _fetch(yf, "BRK-A", start_ts=start_ts, end_ts=end_ts) is not None
    assert yf.asked[-1] == "BRK-A"


# --- Vendor-suffixed symbols: continuous futures (=F) and currency pairs (=X) pass through unchanged ---

@pytest.mark.parametrize("symbol", ["CL=F", "GC=F", "HG=F", "JPY=X", "EURUSD=X", "USDJPY=X"])
def test_vendor_suffixed_symbol_is_requested_unchanged_and_found_at_once(symbol):
    yf = FakeYf(symbol)
    df = _fetch(yf, symbol)
    assert df is not None and len(df) == 2
    assert yf.asked == [symbol]  # no hyphen rewrite, no Japanese-code suffix, no retry


@pytest.mark.parametrize("symbol", ["CL=F", "GC=F", "HG=F", "JPY=X", "EURUSD=X", "USDJPY=X"])
def test_vendor_suffixed_symbol_passes_the_file_name_guard(symbol):
    from symbol_validator import is_well_formed_ticker
    assert is_well_formed_ticker(symbol)


def test_unknown_currency_pair_root_ends_with_the_index_retry_and_none():
    yf = FakeYf()  # nothing is known: three attempts with the symbol itself, then the index retry only (no original-spelling retry)
    assert _fetch(yf, "A=X") is None
    assert yf.asked == ["A=X", "A=X", "A=X", "^A=X"]


class _FakeMetaTicker:
    def __init__(self, info):
        self.info = info
        self.fast_info = {"last_price": 450.0, "regularMarketPreviousClose": 445.0}


class _FakeYfMetadata:
    def __init__(self, mapping):
        self._mapping = mapping
        self.asked = []

    def Ticker(self, symbol):
        self.asked.append(symbol)
        return self._mapping.get(symbol, _FakeMetaTicker({}))


def test_get_ticker_metadata_retries_original_hyphen_spelling_for_share_class():
    provider = data_provider.StockDataProvider()
    provider.yf = _FakeYfMetadata({
        "BRK-B": _FakeMetaTicker({
            "shortName": "Berkshire Hathaway Inc.",
            "longName": "Berkshire Hathaway Inc.",
            "sector": "Financial Services",
            "industry": "Insurance - Diversified",
            "country": "United States",
            "currency": "USD",
        }),
    })

    res = provider.get_ticker_metadata("BRK-B")

    assert res["status"] == "ok"
    assert res["shortName"] == "Berkshire Hathaway Inc."
    assert res["providerSymbol"] == "BRK-B"
    assert res["resolvedAsIndex"] is False
    assert provider.yf.asked == ["BRK.B", "BRK-B"]
