import re
import logging
import math
import sys
import threading
import pandas as pd
import datetime
import time
import random
from dataclasses import dataclass
from enum import Enum

from symbol_validator import canonicalize_ticker

# Conditional Import for yfinance (Local/Desktop only)
try:
    import yfinance as yf
except ImportError:
    yf = None

try:
    from zoneinfo import ZoneInfo
except ImportError:
    ZoneInfo = None

# Daily file column contract. The first six columns are the canonical OHLCV columns every time frame shares;
# the three corporate-action columns are provider facts kept in the DAILY file only (weekly/monthly stay at six).
BASE_COLUMNS = ('date', 'open', 'high', 'low', 'close', 'volume')
PRICE_COLUMNS = ('open', 'high', 'low', 'close')
ADJ_CLOSE_COLUMN = 'adj_close'
DIVIDENDS_COLUMN = 'dividends'
STOCK_SPLITS_COLUMN = 'stock_splits'
CORPORATE_ACTION_COLUMNS = (ADJ_CLOSE_COLUMN, DIVIDENDS_COLUMN, STOCK_SPLITS_COLUMN)
DAILY_COLUMNS = BASE_COLUMNS + CORPORATE_ACTION_COLUMNS
# yfinance spellings (after lower-casing) that differ from the stored column names.
PROVIDER_COLUMN_RENAMES = {'adj close': ADJ_CLOSE_COLUMN, 'stock splits': STOCK_SPLITS_COLUMN}
# start_ts that asks for the whole history (yfinance period="max"); any other value is a start time in epoch seconds.
WHOLE_HISTORY_START_TS = 0
# Value of a "no event" corporate-action row (0.0 = no event; a missing column in a stored file is null = not fetched).
NO_EVENT_VALUE = 0.0
# Maximum number of imputed sample dates included in a single OHLCV imputation warning.
MAX_IMPUTATION_SAMPLE_DATES = 5
# Per-request HTTP timeout (seconds) forwarded to yfinance download and Ticker.history.
DEFAULT_REQUEST_TIMEOUT_SECONDS = 20.0
# Hard upper clamp (seconds) for caller-supplied request delay.
MAX_DELAY_SECONDS = 60.0
# Structured stderr warning channel parsed by update_pipeline.py -> PythonService.TryParseSaWarn.
SA_WARN_PREFIX = "SA_WARN:"
SA_WARN_MAX_MESSAGE_CHARS = 256
WARN_CODE_YAHOO_RATE_LIMIT = "YAHOO_RATE_LIMIT"
WARN_CODE_YAHOO_TIMEOUT = "YAHOO_TIMEOUT"
WARN_CODE_YAHOO_EMPTY_AFTER_RETRY = "YAHOO_EMPTY_AFTER_RETRY"
_RATE_LIMIT_TOKENS = ("429", "too many requests", "rate limit", "ratelimit")
_TIMEOUT_TOKENS = ("timed out", "timeout")


def _emit_sa_warn(code: str, symbol: str, message: str) -> None:
    """Emit a single-line SA_WARN record to stderr for C# SyncLog promotion."""
    safe_symbol = str(symbol).replace("\r", " ").replace("\n", " ").replace(":", "_").strip() or "UNKNOWN"
    clean_msg = str(message).replace("\r", " ").replace("\n", " ").strip()
    if len(clean_msg) > SA_WARN_MAX_MESSAGE_CHARS:
        clean_msg = clean_msg[:SA_WARN_MAX_MESSAGE_CHARS]
    sys.stderr.write(f"{SA_WARN_PREFIX}{code}:{safe_symbol}:{clean_msg}\n")
    sys.stderr.flush()


def _text_indicates_rate_limit(text: str) -> bool:
    lowered = text.lower()
    return any(tok in lowered for tok in _RATE_LIMIT_TOKENS)


def _text_indicates_timeout(text: str) -> bool:
    lowered = text.lower()
    return any(tok in lowered for tok in _TIMEOUT_TOKENS)


def _iter_exception_chain(exc: BaseException):
    seen = set()
    cur = exc
    while cur is not None and id(cur) not in seen:
        seen.add(id(cur))
        yield cur
        cur = cur.__cause__ if cur.__cause__ is not None else cur.__context__


def _is_rate_limit_exception(exc: BaseException) -> bool:
    for err in _iter_exception_chain(exc):
        if type(err).__name__ == "YFRateLimitError":
            return True
        resp = getattr(err, "response", None)
        if getattr(resp, "status_code", None) == 429:
            return True
        if _text_indicates_rate_limit(str(err)):
            return True
    return False


def _is_timeout_exception(exc: BaseException) -> bool:
    for err in _iter_exception_chain(exc):
        if isinstance(err, TimeoutError) or "Timeout" in type(err).__name__:
            return True
        if _text_indicates_timeout(str(err)):
            return True
    return False


class _ThreadScopedLogHandler(logging.Handler):
    """Captures log messages emitted on the owning thread only."""

    def __init__(self, thread_id: int):
        super().__init__(level=logging.DEBUG)
        self._thread_id = thread_id
        self.messages: list[str] = []

    def emit(self, record: logging.LogRecord) -> None:
        if record.thread == self._thread_id:
            try:
                self.messages.append(record.getMessage())
            except Exception:
                self.messages.append(str(record.msg))


class _YfinanceFailureCapture:
    """Context manager capturing thread-scoped yfinance log records and fresh yf.shared._ERRORS entries."""

    def __init__(self, yf_module, symbols):
        self._yf_module = yf_module
        self._symbols = [s for s in symbols if s]
        self._handler = None
        self._yf_logger = logging.getLogger("yfinance")

    def __enter__(self):
        shared = getattr(self._yf_module, "shared", None)
        shared_errors = getattr(shared, "_ERRORS", None)
        if isinstance(shared_errors, dict):
            for sym in self._symbols:
                shared_errors.pop(sym, None)

        self._handler = _ThreadScopedLogHandler(threading.get_ident())
        self._yf_logger.addHandler(self._handler)
        return self

    def __exit__(self, exc_type, exc_val, exc_tb):
        if self._handler is not None:
            self._yf_logger.removeHandler(self._handler)
        return False

    def has_provider_error(self) -> bool:
        shared = getattr(self._yf_module, "shared", None)
        errors = getattr(shared, "_ERRORS", None)
        return isinstance(errors, dict) and any(errors.get(symbol) is not None for symbol in self._symbols)

    def inspect(self) -> tuple[bool, bool, str]:
        candidates: list[str] = []
        if self._handler is not None:
            candidates.extend(self._handler.messages)

        shared = getattr(self._yf_module, "shared", None)
        shared_errors = getattr(shared, "_ERRORS", None)
        if isinstance(shared_errors, dict):
            for sym in self._symbols:
                if sym in shared_errors and shared_errors[sym] is not None:
                    candidates.append(str(shared_errors[sym]))

        for text in candidates:
            if _text_indicates_rate_limit(text):
                return True, False, text
        for text in candidates:
            if _text_indicates_timeout(text):
                return False, True, text
        return False, False, (candidates[0] if candidates else "")


def prepare_provider_symbols(symbol: str) -> tuple[str, str]:
    """Return ``(canonical_symbol, yf_symbol)`` for provider requests (e.g. ``('7203-T', '7203.T')``)."""
    canonical = canonicalize_ticker(symbol, auto_suffix_japanese_code=True)
    yf_symbol = re.sub(r"-([A-Z]{1,3})$", r".\1", canonical)
    return canonical, yf_symbol


def should_retry_original_spelling(canonical_symbol: str, yf_symbol: str) -> bool:
    """True when the provider request spelling differs from the original hyphenated symbol (e.g. ``BRK-B``)."""
    return yf_symbol != canonical_symbol


class DailyVendorFetchStatus(Enum):
    COMPLETE = "Complete"
    EMPTY = "Empty"
    INCOMPLETE = "Incomplete"


@dataclass(frozen=True)
class DailyVendorFetchResult:
    status: DailyVendorFetchStatus
    frame: pd.DataFrame | None = None
    reason: str = ""


class StockDataProvider:
    """
    Unified interface for fetching stock data using yfinance.
    Adapted from IaI Web DataIngestion for StockAnalyzer Desktop.
    """

    def __init__(self):
        logging.info("StockDataProvider: Initialized for Desktop (yfinance).")
        self.yf = yf
        if not self.yf:
            logging.warning("StockDataProvider: yfinance module not installed.")

    def get_daily_data(self, symbol, start_ts=WHOLE_HISTORY_START_TS, end_ts=None, delay=None, auto_adjust=False):
        """
        Fetch daily OHLCV data.
        Returns a pandas DataFrame with columns DAILY_COLUMNS:
        ['date', 'open', 'high', 'low', 'close', 'volume', 'adj_close', 'dividends', 'stock_splits'].
        Prices are split-adjusted only (auto_adjust=False). 'adj_close' is the provider's value on the day of the
        download (it differs between download days); a missing or NaN corporate-action value is filled with
        adj_close = close, dividends = 0.0, stock_splits = 0.0.
        """
        is_latest = (end_ts is None)
        if end_ts is None:
            end_ts = int(datetime.datetime.now(datetime.timezone.utc).timestamp())

        return self._get_from_yfinance(symbol, start_ts, end_ts, delay, is_latest, auto_adjust=auto_adjust)

    def get_daily_data_for_vendor_write(self, symbol, start_ts=WHOLE_HISTORY_START_TS, end_ts=None, delay=None):
        """Vendor-persistence opt-in. The existing public reader method keeps DataFrame/None semantics."""
        is_latest = end_ts is None
        if is_latest:
            end_ts = int(datetime.datetime.now(datetime.timezone.utc).timestamp())
        return self._get_from_yfinance(symbol, start_ts, end_ts, delay, is_latest, vendor_write=True)


    def _download(self, request_symbol, start_ts, start_date, end_date, is_latest, auto_adjust):
        """One yfinance download in the request shape of the caller (full history, from a date, or a date window)."""
        if start_ts == WHOLE_HISTORY_START_TS:
            return self.yf.download(
                request_symbol,
                period="max",
                progress=False,
                auto_adjust=auto_adjust,
                actions=True,
                timeout=DEFAULT_REQUEST_TIMEOUT_SECONDS,
            )
        if is_latest:
            return self.yf.download(
                request_symbol,
                start=start_date,
                progress=False,
                auto_adjust=auto_adjust,
                actions=True,
                timeout=DEFAULT_REQUEST_TIMEOUT_SECONDS,
            )
        return self.yf.download(
            request_symbol,
            start=start_date,
            end=end_date,
            progress=False,
            auto_adjust=auto_adjust,
            actions=True,
            timeout=DEFAULT_REQUEST_TIMEOUT_SECONDS,
        )

    @staticmethod
    def _validate_request_delay(symbol, delay):
        """Validate caller delay into [0.0, MAX_DELAY_SECONDS]; invalid/negative falls back to 0.0."""
        if delay is None:
            return 0.0
        if isinstance(delay, bool) or not isinstance(delay, (int, float)):
            logging.warning(f"Invalid delay parameter {delay!r} for {symbol}; skipping internal delay.")
            return 0.0
        delay_val = float(delay)
        if not math.isfinite(delay_val):
            logging.warning(f"Non-finite delay parameter {delay!r} for {symbol}; skipping internal delay.")
            return 0.0
        if delay_val < 0.0:
            logging.warning(f"Negative delay parameter {delay_val} for {symbol}; clamping to 0.0s.")
            return 0.0
        if delay_val > MAX_DELAY_SECONDS:
            logging.warning(f"Delay parameter {delay_val:.2f}s exceeds max {MAX_DELAY_SECONDS:.1f}s for {symbol}; clamping.")
            return MAX_DELAY_SECONDS
        return delay_val

    def _run_download_attempt(self, symbol, request_symbol, start_ts, start_date, end_date, is_latest, auto_adjust):
        """Execute one _download under _YfinanceFailureCapture, returning (df, is_rate_limit, is_timeout, detail, structured_provider_error)."""
        with _YfinanceFailureCapture(self.yf, (request_symbol,)) as capture:
            try:
                df = self._download(request_symbol, start_ts, start_date, end_date, is_latest, auto_adjust)
            except Exception as e:
                cap_rl, cap_to, cap_detail = capture.inspect()
                if _is_rate_limit_exception(e) or cap_rl:
                    detail = str(e) or cap_detail or "HTTP 429 Too Many Requests"
                    return None, True, False, detail, True
                if _is_timeout_exception(e) or cap_to:
                    detail = str(e) or cap_detail or "Request timed out"
                    return None, False, True, detail, True
                raise

            cap_rl, cap_to, cap_detail = capture.inspect()
            if df is None or df.empty:
                if cap_rl:
                    return df, True, False, cap_detail or "HTTP 429 Too Many Requests", True
                if cap_to:
                    return df, False, True, cap_detail or "Request timed out", True
            return df, False, False, cap_detail, capture.has_provider_error()

    def _get_from_yfinance(self, symbol, start_ts, end_ts, delay=None, is_latest=False, auto_adjust=False, *, vendor_write=False):
        if not self.yf:
            raise RuntimeError("yfinance module not installed.")

        symbol, yf_symbol = prepare_provider_symbols(symbol)

        # Resolve market timezone dynamically
        market_tz = "America/New_York"
        if yf_symbol.endswith(".T"):
            market_tz = "Asia/Tokyo"
        elif yf_symbol.endswith(".SS") or yf_symbol.endswith(".SZ") or yf_symbol.endswith(".HK"):
            market_tz = "Asia/Shanghai"

        if ZoneInfo is not None:
            tz = ZoneInfo(market_tz)
        else:
            tz = datetime.timezone.utc

        # Convert timestamps using the local market timezone
        start_date = datetime.datetime.fromtimestamp(start_ts, tz=datetime.timezone.utc).astimezone(tz).strftime('%Y-%m-%d')
        end_date = datetime.datetime.fromtimestamp(end_ts, tz=datetime.timezone.utc).astimezone(tz).strftime('%Y-%m-%d')
        
        logging.info(f"Fetching data for {symbol} (Yahoo: {yf_symbol}) from {start_date} to {end_date} (TZ: {market_tz})...")

        # Validate caller delay before sleeping (0.0 or invalid skips sleep).
        sleep_time = self._validate_request_delay(symbol, delay)
        if sleep_time > 0.0:
            logging.info(f"Applying custom delay of {sleep_time:.2f} seconds before yfinance daily data request...")
            time.sleep(sleep_time)
        else:
            logging.info("Skipping internal delay as delay parameter is None or zero.")

        # yfinance download with bounded exponential backoff retry (abort immediately on HTTP 429)
        df_raw = None
        saw_timeout = False
        last_timeout_msg = ""
        saw_incomplete = False
        clean_empty = None
        final_provider_error = False

        def record_attempt(frame, hit_rate_limit, hit_timeout, provider_error):
            nonlocal saw_incomplete, clean_empty, final_provider_error
            if not vendor_write:
                return
            final_provider_error = hit_rate_limit or hit_timeout or provider_error
            if frame is None or not isinstance(frame, pd.DataFrame) or final_provider_error:
                saw_incomplete = True
            elif frame.empty:
                columns = frame.columns.get_level_values(0) if isinstance(frame.columns, pd.MultiIndex) else frame.columns
                names = {str(column).lower() for column in columns}
                if (len(frame.index) == 0 and set(BASE_COLUMNS[1:]).issubset(names)
                        and ("date" in names or isinstance(frame.index, pd.DatetimeIndex))):
                    clean_empty = frame
                else:
                    saw_incomplete = True

        def incomplete(reason):
            return DailyVendorFetchResult(DailyVendorFetchStatus.INCOMPLETE, reason=reason) if vendor_write else None

        for attempt in range(3):
            try:
                df_raw, hit_rate_limit, hit_timeout, detail, provider_error = self._run_download_attempt(
                    symbol, yf_symbol, start_ts, start_date, end_date, is_latest, auto_adjust
                )
                record_attempt(df_raw, hit_rate_limit, hit_timeout, provider_error)
                if hit_rate_limit:
                    logging.warning(f"yfinance HTTP 429 rate limit for {symbol} ({yf_symbol}): {detail}")
                    _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {detail}")
                    return incomplete("RateLimit")
                if hit_timeout:
                    saw_timeout = True
                    last_timeout_msg = detail
                if df_raw is not None and not df_raw.empty:
                    break
            except Exception as e:
                saw_incomplete = True
                logging.warning(f"yfinance download attempt {attempt + 1} failed for {symbol}: {e}")
            
            if attempt < 2:
                backoff_seconds = min(10.0, 2.0 * (2 ** attempt) * random.uniform(0.8, 1.2))
                time.sleep(backoff_seconds)
        
        if (df_raw is None or df_raw.empty) and should_retry_original_spelling(symbol, yf_symbol):
            # A trailing "-X" is a market suffix for some tickers (7203-T -> 7203.T) but part of the name of a share class
            # (BRK-B), which Yahoo knows only with the hyphen. When the rewritten spelling returned nothing, retry once with
            # the original spelling.
            logging.info(f"Empty data for {yf_symbol}, retrying once with the original spelling: {symbol}")
            try:
                df_raw, hit_rate_limit, hit_timeout, detail, provider_error = self._run_download_attempt(
                    symbol, symbol, start_ts, start_date, end_date, is_latest, auto_adjust
                )
                record_attempt(df_raw, hit_rate_limit, hit_timeout, provider_error)
                if hit_rate_limit:
                    logging.warning(f"Original-spelling retry hit HTTP 429 for {symbol}: {detail}")
                    _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {detail}")
                    return incomplete("RateLimit")
                if hit_timeout:
                    saw_timeout = True
                    last_timeout_msg = detail
            except Exception as e:
                saw_incomplete = True
                logging.warning(f"Original-spelling retry download failed for {symbol}: {e}")

        if df_raw is None or df_raw.empty:
            # Retry with ^ prefix for index symbols (e.g. GSPC -> ^GSPC)
            if not yf_symbol.startswith("^"):
                index_symbol = "^" + yf_symbol
                logging.info(f"Empty data for {symbol}, retrying as index: {index_symbol}")
                try:
                    df_raw, hit_rate_limit, hit_timeout, detail, provider_error = self._run_download_attempt(
                        symbol, index_symbol, start_ts, start_date, end_date, is_latest, auto_adjust
                    )
                    record_attempt(df_raw, hit_rate_limit, hit_timeout, provider_error)
                    if hit_rate_limit:
                        logging.warning(f"Index retry hit HTTP 429 for {index_symbol}: {detail}")
                        _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {detail}")
                        return incomplete("RateLimit")
                    if hit_timeout:
                        saw_timeout = True
                        last_timeout_msg = detail
                    if df_raw is not None and not df_raw.empty:
                        logging.warning(f"Resolved {symbol} daily data via index fallback: using {index_symbol}")
                except Exception as e:
                    saw_incomplete = True
                    logging.error(f"Index retry download failed for {index_symbol}: {e}")
            if df_raw is None or df_raw.empty:
                logging.warning(f"yfinance returned empty data for {symbol}")
                if saw_timeout:
                    _emit_sa_warn(
                        WARN_CODE_YAHOO_TIMEOUT,
                        symbol,
                        last_timeout_msg or f"Yahoo Finance request timed out after {DEFAULT_REQUEST_TIMEOUT_SECONDS:.0f}s",
                    )
                else:
                    _emit_sa_warn(
                        WARN_CODE_YAHOO_EMPTY_AFTER_RETRY,
                        symbol,
                        f"Yahoo Finance returned empty daily data after retries for {symbol}",
                    )
                if vendor_write and not saw_incomplete and clean_empty is not None:
                    return DailyVendorFetchResult(DailyVendorFetchStatus.EMPTY)
                return incomplete("Timeout" if saw_timeout else "ProviderOutcomeUncertain")

        if vendor_write and final_provider_error:
            return incomplete("ProviderOutcomeUncertain")

        # Handle MultiIndex columns in recent yfinance
        if isinstance(df_raw.columns, pd.MultiIndex):
            df_raw.columns = df_raw.columns.droplevel(1)

        # Reset index to get Date column
        df_raw = df_raw.reset_index()
        
        # Lowercase columns for consistency
        df_raw.columns = [PROVIDER_COLUMN_RENAMES.get(str(c).lower(), str(c).lower()) for c in df_raw.columns]

        # Extract required columns
        available_cols = [c for c in BASE_COLUMNS if c in df_raw.columns]
        
        df = df_raw[available_cols].copy()
        if vendor_write and len(available_cols) != len(BASE_COLUMNS):
            return DailyVendorFetchResult(DailyVendorFetchStatus.INCOMPLETE, df, "MalformedColumns")

        # Clean nulls: drop rows with missing date or close price
        if 'close' in df.columns and 'date' in df.columns:
            df = df.dropna(subset=['date', 'close'])

        ohl_cols = [c for c in ('open', 'high', 'low') if c in df.columns]
        missing_open_rows = int(df['open'].isna().sum()) if 'open' in df.columns else 0
        missing_high_rows = int(df['high'].isna().sum()) if 'high' in df.columns else 0
        missing_low_rows = int(df['low'].isna().sum()) if 'low' in df.columns else 0
        missing_ohl_mask = df[ohl_cols].isna().any(axis=1) if ohl_cols else pd.Series(False, index=df.index)
        missing_ohl_rows = int(missing_ohl_mask.sum())
        missing_vol_mask = df['volume'].isna() if 'volume' in df.columns else pd.Series(False, index=df.index)
        missing_vol_rows = int(missing_vol_mask.sum())

        if missing_ohl_rows > 0 or missing_vol_rows > 0:
            any_missing_mask = missing_ohl_mask | missing_vol_mask
            sample_dates = []
            if 'date' in df.columns:
                for date_val in df.loc[any_missing_mask, 'date'].head(MAX_IMPUTATION_SAMPLE_DATES):
                    sample_dates.append(date_val.strftime('%Y-%m-%d') if hasattr(date_val, 'strftime') else str(date_val)[:10])
            logging.warning(
                f"{symbol}: OHLCV imputation applied before writing 6-column Parquet contract: "
                f"missing O/H/L imputed (open from close, high/low from max/min of open and close) in {missing_ohl_rows} row(s) "
                f"(open={missing_open_rows}, high={missing_high_rows}, low={missing_low_rows}), "
                f"missing volume filled with 0 in {missing_vol_rows} row(s); "
                f"sample dates: {', '.join(sample_dates) if sample_dates else 'N/A'}"
            )

        if 'volume' in df.columns:
            df['volume'] = df['volume'].fillna(0)
        if 'open' in df.columns and 'close' in df.columns:
            df['open'] = df['open'].fillna(df['close'])
        # Runs after the open fill: a missing high/low takes the larger/smaller of open and close (the rule of the C#
        # Parquet readers), so the filled value never falls inside the bar's own body.
        body_cols = [c for c in ('open', 'close') if c in df.columns]
        if 'high' in df.columns and 'close' in df.columns:
            df['high'] = df['high'].fillna(df[body_cols].max(axis=1))
        if 'low' in df.columns and 'close' in df.columns:
            df['low'] = df['low'].fillna(df[body_cols].min(axis=1))

        # Corporate-action columns (aligned on the cleaned rows; absent or NaN values get the documented defaults).
        for column in CORPORATE_ACTION_COLUMNS:
            if column in df_raw.columns:
                values = pd.to_numeric(df_raw[column], errors='coerce').reindex(df.index)
            else:
                values = pd.Series(float('nan'), index=df.index)
            fallback = df['close'] if column == ADJ_CLOSE_COLUMN else NO_EVENT_VALUE
            df[column] = values.fillna(fallback).astype('float64')

        if vendor_write:
            # This branch started with actual rows; only an explicitly empty upstream response can be Empty.
            if df.empty:
                return incomplete("AllRowsRemovedDuringNormalization")
            return DailyVendorFetchResult(DailyVendorFetchStatus.COMPLETE, df)
        return df

    def get_ticker_metadata(self, symbol):
        """
        Fetch ticker metadata (shortName, sector, industry, etc.) and snapshot.
        Strictly follows the schema defined in Prompt 37-14.
        """
        res = {
            "status": "error",
            "shortName": None,
            "longName": None,
            "sector": "N/A",
            "industry": "N/A",
            "country": "N/A",
            "currency": "N/A",
            "currentPrice": None,
            "lastClose": None,
            "resolvedAsIndex": False,
            "providerSymbol": None,
            "message": ""
        }

        if not self.yf:
            res["message"] = "yfinance module not installed."
            return res
        
        try:
            # Normalize symbol
            symbol, yf_symbol = prepare_provider_symbols(symbol)
            res["providerSymbol"] = yf_symbol
            ticker = self.yf.Ticker(yf_symbol)

            # 1. Fetch info first (single round-trip).
            # If info is empty/missing shortName, retry original hyphen spelling once (D-08-8d = C), then ^ index fallback.
            # On HTTP 429 rate-limit anywhere in metadata lookup, block all fallbacks and return immediately.
            info = {}
            with _YfinanceFailureCapture(self.yf, (yf_symbol,)) as cap:
                try:
                    info = ticker.info or {}
                except Exception as e:
                    cap_rl, cap_to, cap_detail = cap.inspect()
                    if _is_rate_limit_exception(e) or cap_rl:
                        detail = str(e) or cap_detail or "HTTP 429"
                        logging.warning(f"Ticker info rate limited for {symbol}: {detail}")
                        _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {detail}")
                        res["message"] = "Rate limited (HTTP 429)"
                        return res
                    if _is_timeout_exception(e) or cap_to:
                        _emit_sa_warn(WARN_CODE_YAHOO_TIMEOUT, symbol, str(e) or cap_detail or "Metadata info timed out")
                    logging.warning(f"Ticker info fetch failed for {symbol}: {e}")
                else:
                    cap_rl, cap_to, cap_detail = cap.inspect()
                    if cap_rl:
                        logging.warning(f"Ticker info rate limited for {symbol}: {cap_detail}")
                        _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {cap_detail}")
                        res["message"] = "Rate limited (HTTP 429)"
                        return res
                    if cap_to and not info:
                        _emit_sa_warn(WARN_CODE_YAHOO_TIMEOUT, symbol, cap_detail or "Metadata info timed out")

            if not info.get("shortName") and should_retry_original_spelling(symbol, yf_symbol):
                logging.info(f"No shortName for {yf_symbol}, retrying once with the original spelling: {symbol}")
                _orig_ticker = self.yf.Ticker(symbol)
                _orig_info = {}
                with _YfinanceFailureCapture(self.yf, (symbol,)) as cap:
                    try:
                        _orig_info = _orig_ticker.info or {}
                    except Exception as e:
                        cap_rl, _, cap_detail = cap.inspect()
                        if _is_rate_limit_exception(e) or cap_rl:
                            detail = str(e) or cap_detail or "HTTP 429"
                            logging.warning(f"Original-spelling metadata rate limited for {symbol}: {detail}")
                            _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {detail}")
                            res["message"] = "Rate limited (HTTP 429)"
                            return res
                        logging.warning(f"Original-spelling retry info fetch failed for {symbol}: {e}")
                    else:
                        cap_rl, _, cap_detail = cap.inspect()
                        if cap_rl:
                            logging.warning(f"Original-spelling metadata rate limited for {symbol}: {cap_detail}")
                            _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {cap_detail}")
                            res["message"] = "Rate limited (HTTP 429)"
                            return res
                if _orig_info.get("shortName"):
                    ticker = _orig_ticker
                    info = _orig_info
                    res["providerSymbol"] = symbol

            if not info.get("shortName") and not yf_symbol.startswith("^"):
                _index_sym = "^" + yf_symbol
                logging.info(f"No shortName for {symbol}, retrying as index: {_index_sym}")
                _index_ticker = self.yf.Ticker(_index_sym)
                _index_info = {}
                with _YfinanceFailureCapture(self.yf, (_index_sym,)) as cap:
                    try:
                        _index_info = _index_ticker.info or {}
                    except Exception as e:
                        cap_rl, _, cap_detail = cap.inspect()
                        if _is_rate_limit_exception(e) or cap_rl:
                            detail = str(e) or cap_detail or "HTTP 429"
                            logging.warning(f"Index metadata rate limited for {_index_sym}: {detail}")
                            _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {detail}")
                            res["message"] = "Rate limited (HTTP 429)"
                            return res
                        logging.warning(f"Index retry info fetch failed for {_index_sym}: {e}")
                    else:
                        cap_rl, _, cap_detail = cap.inspect()
                        if cap_rl:
                            logging.warning(f"Index metadata rate limited for {_index_sym}: {cap_detail}")
                            _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {cap_detail}")
                            res["message"] = "Rate limited (HTTP 429)"
                            return res
                if _index_info.get("shortName"):
                    ticker = _index_ticker
                    info = _index_info
                    res["resolvedAsIndex"] = True
                    res["providerSymbol"] = _index_sym
                    logging.warning(f"Resolved {symbol} metadata via index fallback: using {_index_sym}")

            # 2. Fetch Price Snapshot (Priority: fast_info > info)
            active_sym = res["providerSymbol"] or yf_symbol
            with _YfinanceFailureCapture(self.yf, (active_sym,)) as cap:
                try:
                    res["currentPrice"] = ticker.fast_info.get("last_price") or ticker.fast_info.get("lastPrice")
                    res["lastClose"] = ticker.fast_info.get("regularMarketPreviousClose") or getattr(ticker.fast_info, "regular_market_previous_close", None)
                except Exception as e:
                    cap_rl, _, cap_detail = cap.inspect()
                    if _is_rate_limit_exception(e) or cap_rl:
                        detail = str(e) or cap_detail or "HTTP 429"
                        logging.warning(f"fast_info rate limited for {symbol}: {detail}")
                        _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {detail}")
                        res["message"] = "Rate limited (HTTP 429)"
                        return res
                    logging.debug(f"fast_info fetch failed for {symbol}: {e}")
                else:
                    cap_rl, _, cap_detail = cap.inspect()
                    if cap_rl:
                        logging.warning(f"fast_info rate limited for {symbol}: {cap_detail}")
                        _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {cap_detail}")
                        res["message"] = "Rate limited (HTTP 429)"
                        return res

            # Fallback to history if fast_info fails or returns None
            if res["currentPrice"] is None or res["lastClose"] is None:
                with _YfinanceFailureCapture(self.yf, (active_sym,)) as cap:
                    try:
                        hist = ticker.history(period="5d", auto_adjust=False, timeout=DEFAULT_REQUEST_TIMEOUT_SECONDS)
                        cap_rl, cap_to, cap_detail = cap.inspect()
                        if cap_rl:
                            logging.warning(f"History fallback rate limited for {symbol}: {cap_detail}")
                            _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {cap_detail}")
                            res["message"] = "Rate limited (HTTP 429)"
                            return res
                        if hist is not None and not hist.empty:
                            if isinstance(hist.columns, pd.MultiIndex):
                                hist.columns = hist.columns.droplevel(1)
                            if res["currentPrice"] is None:
                                res["currentPrice"] = float(hist["Close"].iloc[-1])
                            if res["lastClose"] is None:
                                res["lastClose"] = float(hist["Close"].iloc[-2] if len(hist) > 1 else hist["Close"].iloc[-1])
                        elif cap_to:
                            _emit_sa_warn(WARN_CODE_YAHOO_TIMEOUT, symbol, cap_detail or "Metadata history timed out")
                    except Exception as e:
                        cap_rl, cap_to, cap_detail = cap.inspect()
                        if _is_rate_limit_exception(e) or cap_rl:
                            detail = str(e) or cap_detail or "HTTP 429"
                            logging.warning(f"History fallback rate limited for {symbol}: {detail}")
                            _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {detail}")
                            res["message"] = "Rate limited (HTTP 429)"
                            return res
                        if _is_timeout_exception(e) or cap_to:
                            _emit_sa_warn(WARN_CODE_YAHOO_TIMEOUT, symbol, str(e) or cap_detail or "Metadata history timed out")
                        logging.warning(f"History fallback failed for {symbol}: {e}")


            # Map fields with fallback
            res["shortName"] = info.get("shortName") or info.get("longName") or symbol
            res["longName"] = info.get("longName") or symbol
            res["sector"] = info.get("sector") or "N/A"
            res["industry"] = info.get("industry") or "N/A"
            res["country"] = info.get("country") or info.get("region") or "N/A"
            res["currency"] = info.get("currency") or "USD"

            if res["currentPrice"] is None:
                res["currentPrice"] = info.get("currentPrice") or info.get("regularMarketPrice")

            if res["lastClose"] is None:
                res["lastClose"] = info.get("regularMarketPreviousClose") or info.get("previousClose")

            # Fundamental Metrics
            res["returnOnEquity"] = info.get("returnOnEquity")
            res["returnOnAssets"] = info.get("returnOnAssets")
            res["grossMargins"] = info.get("grossMargins")
            res["operatingMargins"] = info.get("operatingMargins")
            res["profitMargins"] = info.get("profitMargins")
            res["currentRatio"] = info.get("currentRatio")
            res["debtToEquity"] = info.get("debtToEquity")
            res["ebitda"] = info.get("ebitda")
            res["freeCashflow"] = info.get("freeCashflow")
            res["operatingCashflow"] = info.get("operatingCashflow")
            res["trailingPE"] = info.get("trailingPE")
            res["forwardPE"] = info.get("forwardPE")
            res["priceToBook"] = info.get("priceToBook")
            res["trailingEps"] = info.get("trailingEps")
            res["forwardEps"] = info.get("forwardEps")
            res["bookValue"] = info.get("bookValue")
            res["sharesOutstanding"] = info.get("sharesOutstanding")
            res["floatShares"] = info.get("floatShares")
            res["shortRatio"] = info.get("shortRatio")
            res["shortPercentOfFloat"] = info.get("shortPercentOfFloat")
            res["heldPercentInsiders"] = info.get("heldPercentInsiders")
            res["heldPercentInstitutions"] = info.get("heldPercentInstitutions")
            res["longBusinessSummary"] = info.get("longBusinessSummary")
            res["fullTimeEmployees"] = info.get("fullTimeEmployees")
            res["fiftyTwoWeekHigh"] = info.get("fiftyTwoWeekHigh")
            res["fiftyTwoWeekLow"] = info.get("fiftyTwoWeekLow")
            res["revenueGrowth"] = info.get("revenueGrowth")
            res["earningsGrowth"] = info.get("earningsGrowth")
            res["enterpriseValue"] = info.get("enterpriseValue")
            res["enterpriseToEbitda"] = info.get("enterpriseToEbitda")
            res["beta"] = info.get("beta")
            res["payoutRatio"] = info.get("payoutRatio")
            res["dividendRate"] = info.get("dividendRate")
            res["dividendYield"] = info.get("dividendYield")
            res["totalDebt"] = info.get("totalDebt")
            res["totalCash"] = info.get("totalCash")
            res["totalRevenue"] = info.get("totalRevenue")
            res["marketCap"] = info.get("marketCap")
            
            # New fields from docs/webai
            res["pegRatio"] = info.get("pegRatio")
            res["priceToSalesTrailing12Months"] = info.get("priceToSalesTrailing12Months")
            res["enterpriseToRevenue"] = info.get("enterpriseToRevenue")
            res["ebitdaMargins"] = info.get("ebitdaMargins")
            res["quickRatio"] = info.get("quickRatio")
            res["averageVolume"] = info.get("averageVolume") or info.get("averageVolume10days") or info.get("averageDailyVolume10Day")

            # Additional metadata fields
            res["quoteType"] = info.get("quoteType") or "N/A"
            res["exchangeTimezoneName"] = info.get("exchangeTimezoneName") or "N/A"
            res["region"] = info.get("region") or "N/A"
            res["gmtOffSetMilliseconds"] = info.get("gmtOffSetMilliseconds")
            res["exDividendDate"] = info.get("exDividendDate")
            res["lastFiscalYearEnd"] = info.get("lastFiscalYearEnd")
            res["mostRecentQuarter"] = info.get("mostRecentQuarter")
            res["targetHighPrice"] = info.get("targetHighPrice")
            res["targetLowPrice"] = info.get("targetLowPrice")
            res["targetMeanPrice"] = info.get("targetMeanPrice")
            res["targetMedianPrice"] = info.get("targetMedianPrice")
            res["recommendationKey"] = info.get("recommendationKey") or "N/A"
            res["recommendationMean"] = info.get("recommendationMean")
            res["numberOfAnalystOpinions"] = info.get("numberOfAnalystOpinions")

            res["status"] = "ok"
            return res

        except Exception as e:
            if _is_rate_limit_exception(e):
                logging.warning(f"yfinance metadata rate limited for {symbol}: {e}")
                _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, f"Yahoo Finance rate limit (HTTP 429): {e}")
                res["message"] = "Rate limited (HTTP 429)"
                return res
            msg = f"yfinance metadata fetch failed for {symbol}: {str(e)}"
            logging.error(msg)
            res["message"] = msg
            return res
