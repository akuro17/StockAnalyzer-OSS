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
from yahoo_cooldown import (WORKER_YAHOO_COOLDOWN, exception_429_responses,
                            OBSERVED_MESSAGE, LIFETIME_MESSAGE)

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
# A bare number can be a duration, price or identifier, not an HTTP status.
_RATE_LIMIT_TEXT = re.compile(
    r"\b(?:HTTP(?:/[0-9.]+)?\s+(?:Error\s+)?429|(?:status(?:[ _-]code)?|response[ _-]code)\s*[:=]?\s*429|"
    r"429\s+(?:client error|too many requests|rate[ _-]?limit(?:ed|ing)?)|"
    r"too many requests|rate[ _-]?limit(?:ed|ing)?|YFRateLimitError)\b",
    re.IGNORECASE,
)
_SANITIZED_VENDOR_RATE_LIMIT = "Yahoo Finance rate limit (HTTP 429); vendor log details suppressed."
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
    return _RATE_LIMIT_TEXT.search(text) is not None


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


class _YahooRateLimitFailure(Exception):
    """Sanitized observed rate limit or refused admission (never observe twice)."""


def _rate_limit_detail(error=None):
    if isinstance(error, _YahooRateLimitFailure):
        return str(error)
    return WORKER_YAHOO_COOLDOWN.observe_rate_limit(error)


def _require_yahoo_admission():
    reason = WORKER_YAHOO_COOLDOWN.blocked_reason()
    if reason is not None:
        raise _YahooRateLimitFailure(reason)


def _is_rate_limit_exception(exc: BaseException, responses=None) -> bool:
    if responses is None:
        responses = exception_429_responses(exc)
    return (isinstance(exc, _YahooRateLimitFailure) or any(response is not None for response in responses) or
            any(type(err).__name__ == "YFRateLimitError" or _text_indicates_rate_limit(str(err))
                for err in _iter_exception_chain(exc)))


def _is_timeout_exception(exc: BaseException) -> bool:
    for err in _iter_exception_chain(exc):
        if isinstance(err, TimeoutError) or "Timeout" in type(err).__name__:
            return True
        if _text_indicates_timeout(str(err)):
            return True
    return False


class _YahooObservation:
    """Private retained identity; outcome is assigned once after out-of-lock parsing."""

    def __init__(self, response, gate):
        self.response = response  # Keep id valid; never call vendor equality/hash.
        self.gate = gate
        self.owners = set()
        self.attributed = set()
        self.pending = True
        self.outcome = None
        self.reason = OBSERVED_MESSAGE


class _YahooSharedObservation:
    """Raw shared-slot provenance, not yet an actionable rate-limit observation."""

    def __init__(self, source, value, participants, gate):
        self.source, self.value = source, value
        self.participants = tuple(participants)
        self.owner = participants[0] if len(participants) == 1 else None
        self.gate = gate
        self.accepted = False

    def finish_acceptance(self):
        self.accepted = True
        # The capture's receipt retains only the source/value, not other owners.
        self.participants = ()
        self.owner = None


class _YfinanceFailureCapture:
    """One admitted operation and the shared, bounded observation linearization boundary."""

    _lock = threading.Lock()
    _active = set()
    _observations = {}
    _thread = threading.local()
    _previous_factory = None
    _factory = None

    def __init__(self, yf_module, symbol):
        self._yf_module = yf_module
        self._symbol = symbol
        self._messages = []
        self._shared_messages = []
        self._shared_samples = []
        self._shared_faults = []
        self._inherited_shared = None
        self._records = {}
        self._reason = None
        self._finite_evidence = False

    def _mark_failed(self, reason):
        if self._reason != LIFETIME_MESSAGE:
            self._reason = reason

    @classmethod
    def _release_record(cls, record):
        if not record.pending and not record.owners:
            cls._observations.pop(id(record.response), None)

    @classmethod
    def _accept(cls, responses, owner=None, *, factory=None, shared=None):
        """Accept under one N/owner/evidence snapshot; parse concrete claims outside locks."""
        claims = []
        with cls._lock:
            receipt, text = shared if shared is not None else (None, None)
            if receipt is not None:
                if receipt.accepted:
                    return
                # Collection retained provenance only. This is the acceptance
                # point of a now recognized 429: use current N/live/evidence, not
                # the cardinality or finite rights before slow formatting.
                owner = receipt.owner if receipt.owner in cls._active else None
                active = tuple(cls._active)
                gate = receipt.gate
            else:
                if factory is not None and cls._factory is not factory:
                    return
                if not cls._active or (owner is not None and owner not in cls._active):
                    return
                active = tuple(cls._active)
                gate = WORKER_YAHOO_COOLDOWN
                if owner is None:
                    stack = getattr(cls._thread, "stack", ())
                    owner = stack[-1] if stack and stack[-1] in cls._active else None
            if owner is None:
                linked = set()
                for response in responses:
                    record = cls._observations.get(id(response))
                    if record is not None and record.response is response:
                        linked.update(record.attributed & cls._active)
                if receipt is not None:
                    linked.intersection_update(receipt.participants)
                if len(linked) == 1:
                    owner = next(iter(linked))
                elif receipt is None and len(active) == 1:
                    owner = active[0]
            live_owner = owner if owner in cls._active else None
            if receipt is not None and live_owner is not None:
                live_owner._shared_messages.append((receipt.source, receipt.value, text))
            # An inaccessible component is never eligible response-less text.
            if not responses or any(response is None for response in responses):
                eligible = (not responses and live_owner is not None and
                            len(active) == 1 and live_owner._finite_evidence)
                reason = OBSERVED_MESSAGE if eligible else gate._block_for_worker_lifetime()
                if live_owner is not None:
                    live_owner._mark_failed(reason)
            for response in responses:
                if response is None:
                    continue
                record = cls._observations.get(id(response))
                first_claim = record is None or record.response is not response
                if first_claim:
                    record = _YahooObservation(response, gate)
                    cls._observations[id(response)] = record
                    record.gate._begin_observation()
                    claims.append(record)
                    # Eligibility/retention is frozen at first acceptance. A
                    # later replay cannot graft a new capture onto this record.
                    retained = ((owner,) if owner is not None else
                                (receipt.participants if receipt is not None else active))
                    for capture in retained:
                        if capture in cls._active:
                            record.owners.add(capture)
                            capture._records[id(response)] = record
                if live_owner is not None:
                    # Actual linkage fails this operation even if it was admitted
                    # later, but cannot confer old evidence/A/retention rights.
                    live_owner._mark_failed(record.reason)
                    if live_owner in record.owners:
                        record.attributed.add(live_owner)
                        if record.outcome is not None and record.outcome[2] is not None:
                            live_owner._finite_evidence = True
            if receipt is not None:
                # Only recognized concrete claims reserve admission. Raw shared
                # data and ordinary formatting never create a cooldown barrier.
                receipt.finish_acceptance()
        try:
            for record in claims:
                outcome = None
                try:
                    outcome = record.gate._read_observation((record.response,))
                finally:
                    with cls._lock:
                        cls._publish(record, outcome)
        finally:
            with cls._lock:
                for record in claims:
                    if record.pending:
                        cls._publish(record, None)

    @classmethod
    def _publish(cls, record, outcome):
        record.outcome = outcome
        record.reason = record.gate._finish_observation(outcome)
        record.pending = False
        for capture in record.attributed & cls._active:
            capture._mark_failed(record.reason)
            if outcome is not None and outcome[2] is not None:
                capture._finite_evidence = True
        cls._release_record(record)

    @classmethod
    def _install_log_factory(cls):
        previous = logging.getLogRecordFactory()

        def factory(*args, **kwargs):
            # A callback already entered in this generation must still redact
            # its record if formatting finishes after cleanup. New stale calls
            # stay inert and cannot acquire a newer generation's policy rights.
            with cls._lock:
                entered_current = cls._factory is factory and bool(cls._active)
            record = previous(*args, **kwargs)
            if not entered_current or not (record.name == "yfinance" or record.name.startswith("yfinance.")):
                return record
            try:
                message = record.getMessage()
            except Exception:
                message = str(record.msg)
            error = record.exc_info[1] if record.exc_info else None
            responses = exception_429_responses(error)
            rate_limit = _text_indicates_rate_limit(message) or _is_rate_limit_exception(error, responses)
            if not rate_limit:
                with cls._lock:
                    stack = getattr(cls._thread, "stack", ())
                    if cls._factory is factory and stack and stack[-1] in cls._active:
                        stack[-1]._messages.append(message)
                return record
            # No handlers/header getters run while capture state is locked.
            # A delegated obsolete factory remains inert for later generations.
            record.msg, record.args = _SANITIZED_VENDOR_RATE_LIMIT, ()
            record.exc_info = record.exc_text = record.stack_info = None
            cls._accept(responses, factory=factory)
            return record

        cls._previous_factory, cls._factory = previous, factory
        logging.setLogRecordFactory(factory)

    def complete_rate_limit(self, error, responses, shared_rate_limit):
        prior_failure = str(error) if isinstance(error, _YahooRateLimitFailure) else None
        if prior_failure is None and _is_rate_limit_exception(error, responses):
            self._accept(responses, self)
        with self._lock:
            # Terminal decision and loss of attribution rights are one atomic
            # boundary. No child can fail a still-live owner after we chose success.
            reason = self._reason or prior_failure
            fault = self._shared_faults[0] if reason is None and self._shared_faults else None
            self._close_locked()
        if fault is not None:
            raise fault
        return reason

    def _shared_errors(self):
        errors = getattr(getattr(self._yf_module, "shared", None), "_ERRORS", None)
        return errors if isinstance(errors, dict) else None

    @classmethod
    def _collect_shared_locked(cls, source, captures):
        """Retain raw slots/provenance before unlocking; classification stays outside."""
        if source is None:
            return []
        groups = {}
        for capture in captures:
            value = source.get(capture._symbol)
            prior = capture._inherited_shared
            if value is not None and not (prior is not None and prior[0] is source and prior[1] is value):
                if capture._symbol not in groups:
                    groups[capture._symbol] = (value, [])
                groups[capture._symbol][1].append(capture)
        tasks = []
        for value, participants in groups.values():
            receipt = next((sample for capture in participants for sample in capture._shared_samples
                            if sample.source is source and sample.value is value), None)
            if receipt is None:
                receipt = _YahooSharedObservation(source, value, participants, WORKER_YAHOO_COOLDOWN)
                for capture in participants:
                    capture._shared_samples.append(receipt)
            if not receipt.accepted:
                tasks.append((participants[0], receipt))
        return tasks

    def _sample_shared(self, receipt):
        with self._lock:
            if receipt.accepted:
                return
        # Keep the canonical detector's cause/context semantics. If formatting
        # one member fails, a genuine signal on another member still counts.
        value = receipt.value
        responses = exception_429_responses(value) if isinstance(value, BaseException) else ()
        explicit_rate_limit = False
        if isinstance(value, BaseException):
            for error in _iter_exception_chain(value):
                try:
                    explicit_rate_limit = _is_rate_limit_exception(error, responses)
                    break  # A completed canonical scan already covered the remaining chain.
                except Exception:
                    continue  # Only unsafe formatting failed; examine the next real member.
        try:
            text = _SANITIZED_VENDOR_RATE_LIMIT if explicit_rate_limit else str(value)
        except Exception as fault:
            with self._lock:
                if not receipt.accepted:
                    # The sampler may be a different operation. Keep an ordinary
                    # formatting failure with the original slot participants only,
                    # never abort that unrelated sampler or invent a rate limit.
                    for capture in receipt.participants:
                        if capture in self._active:
                            capture._shared_faults.append(fault)
                    receipt.finish_acceptance()
            return
        is_rate_limit = explicit_rate_limit or _text_indicates_rate_limit(text)
        if is_rate_limit:
            self._accept(responses, shared=(receipt, text))
        else:
            with self._lock:
                if not receipt.accepted:
                    for capture in receipt.participants:
                        if capture in self._active:
                            capture._shared_messages.append((receipt.source, receipt.value, text))
                    receipt.finish_acceptance()

    def __enter__(self):
        with self._lock:
            _require_yahoo_admission()
            errors = self._shared_errors()
            earlier = [capture for capture in self._active if capture._yf_module is self._yf_module]
            overlapping = any(capture._symbol == self._symbol for capture in earlier)
            if errors is not None and overlapping:
                self._inherited_shared = (errors, errors.get(self._symbol))
            if errors is not None and not overlapping:
                errors.pop(self._symbol, None)
            if not self._active:
                self._install_log_factory()
            self._active.add(self)  # Start linearization; admitted work may finish.
            stack = getattr(self._thread, "stack", None)
            if stack is None:
                stack = self._thread.stack = []
            stack.append(self)
            # Evidence already visible for earlier captures is not made ambiguous
            # by this new same-symbol admission, nor lost on later map reset.
            samples = self._collect_shared_locked(errors, earlier)
        try:
            for capture, receipt in samples:
                capture._sample_shared(receipt)
        except BaseException:
            self.__exit__(*sys.exc_info())
            raise
        return self

    def _close_locked(self):
        cls = type(self)
        if self not in self._active:
            return
        self._thread.stack.pop()
        self._active.remove(self)
        for record in self._records.values():
            record.owners.discard(self)
            record.attributed.discard(self)
            cls._release_record(record)
        self._records.clear()
        self._shared_messages.clear()
        self._shared_samples.clear()
        self._shared_faults.clear()
        self._inherited_shared = None
        self._messages.clear()
        self._finite_evidence = False
        if not self._active:
            if logging.getLogRecordFactory() is cls._factory:
                logging.setLogRecordFactory(cls._previous_factory)
            cls._previous_factory = cls._factory = None

    def __exit__(self, exc_type, exc_val, exc_tb):
        with self._lock:
            self._close_locked()
        return False

    def inspect(self):
        with self._lock:
            errors = self._shared_errors()
            captures = [capture for capture in self._active if capture._yf_module is self._yf_module]
            samples = self._collect_shared_locked(errors, captures)
            seen = {id(receipt) for _, receipt in samples}
            samples.extend((self, receipt) for receipt in self._shared_samples
                           if not receipt.accepted and id(receipt) not in seen)
        for capture, receipt in samples:
            capture._sample_shared(receipt)
        with self._lock:
            shared_messages = tuple(text for _, _, text in self._shared_messages)
            candidates = self._messages + list(shared_messages)
            hit_rate_limit = self._reason is not None
            fault = self._shared_faults[0] if not hit_rate_limit and self._shared_faults else None
        if fault is not None:
            raise fault
        if hit_rate_limit:
            return True, False, _SANITIZED_VENDOR_RATE_LIMIT, bool(shared_messages)
        for text in candidates:
            if _text_indicates_timeout(text):
                return False, True, text, bool(shared_messages)
        return False, False, (candidates[0] if candidates else ""), bool(shared_messages)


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


    def _yahoo_operation(self, request_symbol, operation, *, details=False):
        """Admit and capture exactly one app-level vendor operation."""
        with _YfinanceFailureCapture(self.yf, request_symbol) as capture:
            result = error = None
            try:
                result = operation()
            except Exception as exc:
                error = exc
            hit_rate_limit, logged_timeout, detail, provider_error = capture.inspect()
            responses = exception_429_responses(error)
            reason = capture.complete_rate_limit(error, responses, hit_rate_limit)
            if reason is not None:
                raise _YahooRateLimitFailure(reason) from None
            if details:
                hit_timeout = logged_timeout or (error is not None and _is_timeout_exception(error))
                return result, error, hit_timeout, detail, provider_error
            if error is not None:
                raise error
            return result

    def _download(self, request_symbol, start_ts, start_date, end_date, is_latest, auto_adjust):
        """One admitted yfinance call in the request shape of the caller."""
        if start_ts == WHOLE_HISTORY_START_TS:
            date_args = {"period": "max"}
        elif is_latest:
            date_args = {"start": start_date}
        else:
            date_args = {"start": start_date, "end": end_date}
        return self.yf.download(
            request_symbol, progress=False, auto_adjust=auto_adjust, actions=True,
            timeout=DEFAULT_REQUEST_TIMEOUT_SECONDS, **date_args,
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

    def _run_download_attempt(self, request_symbol, start_ts, start_date, end_date, is_latest, auto_adjust):
        """Return (frame, is_rate_limit, is_timeout, detail, structured_provider_error)."""
        try:
            frame, error, hit_timeout, detail, provider_error = self._yahoo_operation(
                request_symbol,
                lambda: self._download(request_symbol, start_ts, start_date, end_date, is_latest, auto_adjust),
                details=True,
            )
        except _YahooRateLimitFailure as exc:
            return None, True, False, str(exc), True
        if hit_timeout and (error is not None or frame is None or frame.empty):
            return frame, False, True, str(error or "") or detail or "Request timed out", True
        if error is not None:
            raise error
        return frame, False, False, detail, provider_error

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

        blocked = WORKER_YAHOO_COOLDOWN.blocked_reason()
        if blocked is not None:
            _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, blocked)
            return DailyVendorFetchResult(DailyVendorFetchStatus.INCOMPLETE, reason="RateLimit") if vendor_write else None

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
                    yf_symbol, start_ts, start_date, end_date, is_latest, auto_adjust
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
                blocked = WORKER_YAHOO_COOLDOWN.blocked_reason()
                if blocked is not None:
                    _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, blocked)
                    return incomplete("RateLimit")
                backoff_seconds = min(10.0, 2.0 * (2 ** attempt) * random.uniform(0.8, 1.2))
                time.sleep(backoff_seconds)
        
        if (df_raw is None or df_raw.empty) and should_retry_original_spelling(symbol, yf_symbol):
            # A trailing "-X" is a market suffix for some tickers (7203-T -> 7203.T) but part of the name of a share class
            # (BRK-B), which Yahoo knows only with the hyphen. When the rewritten spelling returned nothing, retry once with
            # the original spelling.
            logging.info(f"Empty data for {yf_symbol}, retrying once with the original spelling: {symbol}")
            try:
                df_raw, hit_rate_limit, hit_timeout, detail, provider_error = self._run_download_attempt(
                    symbol, start_ts, start_date, end_date, is_latest, auto_adjust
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
                        index_symbol, start_ts, start_date, end_date, is_latest, auto_adjust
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

        return self.clean_mapped_daily(symbol, self.map_daily_columns(df_raw), vendor_write=vendor_write)

    @staticmethod
    def map_daily_columns(df_raw):
        # Handle MultiIndex columns in recent yfinance
        if isinstance(df_raw.columns, pd.MultiIndex):
            df_raw.columns = df_raw.columns.droplevel(1)

        # Reset index to get Date column
        df_raw = df_raw.reset_index()
        
        # Lowercase columns for consistency
        df_raw.columns = [PROVIDER_COLUMN_RENAMES.get(str(c).lower(), str(c).lower()) for c in df_raw.columns]

        return df_raw

    @staticmethod
    def clean_mapped_daily(symbol, df_raw, *, vendor_write=False):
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
                return DailyVendorFetchResult(DailyVendorFetchStatus.INCOMPLETE, reason="AllRowsRemovedDuringNormalization")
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
            ticker = self._yahoo_operation(yf_symbol, lambda: self.yf.Ticker(yf_symbol))

            # Fetch info first, then preserve the original spelling and index fallbacks.
            info, error, hit_timeout, detail, _ = self._yahoo_operation(yf_symbol, lambda: ticker.info, details=True)
            if hit_timeout and (error is not None or not info):
                _emit_sa_warn(WARN_CODE_YAHOO_TIMEOUT, symbol, str(error or "") or detail or "Metadata info timed out")
            if error is not None:
                logging.warning(f"Ticker info fetch failed for {symbol}: {error}")
            info = info or {}

            if not info.get("shortName") and should_retry_original_spelling(symbol, yf_symbol):
                logging.info(f"No shortName for {yf_symbol}, retrying once with the original spelling: {symbol}")
                orig_ticker = self._yahoo_operation(symbol, lambda: self.yf.Ticker(symbol))
                try:
                    orig_info = self._yahoo_operation(symbol, lambda: orig_ticker.info) or {}
                except _YahooRateLimitFailure:
                    raise
                except Exception as exc:
                    logging.warning(f"Original-spelling retry info fetch failed for {symbol}: {exc}")
                    orig_info = {}
                if orig_info.get("shortName"):
                    ticker = orig_ticker
                    info = orig_info
                    res["providerSymbol"] = symbol

            if not info.get("shortName") and not yf_symbol.startswith("^"):
                index_symbol = "^" + yf_symbol
                logging.info(f"No shortName for {symbol}, retrying as index: {index_symbol}")
                index_ticker = self._yahoo_operation(index_symbol, lambda: self.yf.Ticker(index_symbol))
                try:
                    index_info = self._yahoo_operation(index_symbol, lambda: index_ticker.info) or {}
                except _YahooRateLimitFailure:
                    raise
                except Exception as exc:
                    logging.warning(f"Index retry info fetch failed for {index_symbol}: {exc}")
                    index_info = {}
                if index_info.get("shortName"):
                    ticker = index_ticker
                    info = index_info
                    res["resolvedAsIndex"] = True
                    res["providerSymbol"] = index_symbol
                    logging.warning(f"Resolved {symbol} metadata via index fallback: using {index_symbol}")

            # Price snapshot: each lazy access can make its own vendor request.
            active_sym = res["providerSymbol"] or yf_symbol
            try:
                res["currentPrice"] = (
                    self._yahoo_operation(active_sym, lambda: ticker.fast_info.get("last_price"))
                    or self._yahoo_operation(active_sym, lambda: ticker.fast_info.get("lastPrice"))
                )
                res["lastClose"] = (
                    self._yahoo_operation(active_sym, lambda: ticker.fast_info.get("regularMarketPreviousClose"))
                    or self._yahoo_operation(active_sym, lambda: getattr(ticker.fast_info, "regular_market_previous_close", None))
                )
            except _YahooRateLimitFailure:
                raise
            except Exception as exc:
                logging.debug(f"fast_info fetch failed for {symbol}: {exc}")

            if res["currentPrice"] is None or res["lastClose"] is None:
                hit_timeout, detail = False, ""
                try:
                    hist, error, hit_timeout, detail, _ = self._yahoo_operation(
                        active_sym,
                        lambda: ticker.history(period="5d", auto_adjust=False, timeout=DEFAULT_REQUEST_TIMEOUT_SECONDS),
                        details=True,
                    )
                    if error is not None:
                        raise error
                    if hist is not None and not hist.empty:
                        if isinstance(hist.columns, pd.MultiIndex):
                            hist.columns = hist.columns.droplevel(1)
                        if res["currentPrice"] is None:
                            res["currentPrice"] = float(hist["Close"].iloc[-1])
                        if res["lastClose"] is None:
                            res["lastClose"] = float(hist["Close"].iloc[-2] if len(hist) > 1 else hist["Close"].iloc[-1])
                    elif hit_timeout:
                        _emit_sa_warn(WARN_CODE_YAHOO_TIMEOUT, symbol, detail or "Metadata history timed out")
                except _YahooRateLimitFailure:
                    raise
                except Exception as exc:
                    if _is_timeout_exception(exc) or hit_timeout:
                        _emit_sa_warn(WARN_CODE_YAHOO_TIMEOUT, symbol, str(exc) or detail or "Metadata history timed out")
                    logging.warning(f"History fallback failed for {symbol}: {exc}")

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
                detail = _rate_limit_detail(e)
                logging.warning(f"yfinance metadata rate limited for {symbol}: {detail}")
                _emit_sa_warn(WARN_CODE_YAHOO_RATE_LIMIT, symbol, detail)
                res["message"] = "Rate limited (HTTP 429)"
                return res
            msg = f"yfinance metadata fetch failed for {symbol}: {str(e)}"
            logging.error(msg)
            res["message"] = msg
            return res
