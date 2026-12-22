"""One worker's Yahoo admission state. No network, waiting, persistence or reset API.

HTTP grammar: RFC 9110 sections 5.6.7 / 10.2.3, RFC 6585 section 4.
Unknown Retry-After is deliberately a worker-lifetime latch, not a guessed delay.
"""
from datetime import datetime, timedelta, timezone
import re
import threading
import time

NANOSECONDS_PER_SECOND = 1_000_000_000
NANOSECONDS_PER_MICROSECOND = 1_000
SECONDS_PER_DAY = 86_400
# Representation bound, never a clamp: unrepresentable deadlines latch forever.
MAX_DEADLINE_NS = (1 << 63) - 1
_MONTHS = "Jan Feb Mar Apr May Jun Jul Aug Sep Oct Nov Dec".split()
_DAYS = "Mon Tue Wed Thu Fri Sat Sun".split()
_LONG_DAYS = "Monday Tuesday Wednesday Thursday Friday Saturday Sunday".split()
_MONTH = "(?P<month>" + "|".join(_MONTHS) + ")"
_TIME = r"(?P<hour>[0-9]{2}):(?P<minute>[0-9]{2}):(?P<second>[0-9]{2})"
_DAY = r"(?P<day>[0-9]{2})"
_SHORT_DAY = "(?P<weekday>" + "|".join(_DAYS) + ")"
_IMF = re.compile(_SHORT_DAY + ", " + _DAY + " " + _MONTH + r" (?P<year>[0-9]{4}) " + _TIME + " GMT")
_RFC850 = re.compile("(?P<weekday>" + "|".join(_LONG_DAYS) + "), " + _DAY + "-" + _MONTH + r"-(?P<year>[0-9]{2}) " + _TIME + " GMT")
_ASCTIME = re.compile(_SHORT_DAY + " " + _MONTH + r" (?P<day>[0-9]{2}| [0-9]) " + _TIME + r" (?P<year>[0-9]{4})")
COOLDOWN_MESSAGE = "Yahoo cooldown active (HTTP 429); Retry-After deadline not reached."
LIFETIME_MESSAGE = "Yahoo cooldown blocked for worker lifetime (HTTP 429); Retry-After HEADER_UNAVAILABLE or invalid."
OBSERVED_MESSAGE = "Yahoo Finance rate limit (HTTP 429); exposed Retry-After recorded."


def retry_after_duration_ns(value, observed_utc):
    """Return exact nonnegative ns, or None for unavailable/unsafe syntax.

    datetime validates the calendar after full grammar matching. Generic mail-date
    parsing is intentionally not used: it accepts offsets and a fixed year pivot.
    """
    if not isinstance(value, str) or not isinstance(observed_utc, datetime):
        return None
    if observed_utc.tzinfo is None or observed_utc.utcoffset() is None:
        return None
    try:
        observed_utc = observed_utc.astimezone(timezone.utc)
        text = value.strip(" \t")
        if re.fullmatch(r"[0-9]+", text):
            digits = text.lstrip("0") or "0"
            # Avoid arbitrary-int conversion limits without shortening huge values.
            if len(digits) > len(str(MAX_DEADLINE_NS // NANOSECONDS_PER_SECOND)):
                return None
            result = int(digits) * NANOSECONDS_PER_SECOND
            return result if result <= MAX_DEADLINE_NS else None
        match = _IMF.fullmatch(text)
        obsolete = False
        if match is None:
            match = _RFC850.fullmatch(text)
            obsolete = match is not None
        if match is None:
            match = _ASCTIME.fullmatch(text)
        if match is None:
            return None
        fields = match.groupdict()
        year = int(fields["year"])
        month = _MONTHS.index(fields["month"]) + 1
        day, hour, minute, second = (int(fields[k]) for k in ("day", "hour", "minute", "second"))
        if obsolete:
            # Use the next occurrence of the two-digit year, then roll back when
            # more than 50 calendar years ahead, including the exact time boundary.
            year += (observed_utc.year // 100) * 100
            if year < observed_utc.year:
                year += 100
            candidate = (year, month, day, hour, minute, second, 0)
            boundary = (observed_utc.year + 50, observed_utc.month, observed_utc.day,
                        observed_utc.hour, observed_utc.minute, observed_utc.second, observed_utc.microsecond)
            if candidate > boundary:
                year -= 100
        target = datetime(year, month, day, hour, minute, second, tzinfo=timezone.utc)
        if fields["weekday"] not in (_DAYS[target.weekday()], _LONG_DAYS[target.weekday()]):
            return None
        delta = target - observed_utc
        result = ((delta.days * SECONDS_PER_DAY + delta.seconds) * NANOSECONDS_PER_SECOND
                  + delta.microseconds * NANOSECONDS_PER_MICROSECOND)
        return max(0, result) if result <= MAX_DEADLINE_NS else None
    except (ValueError, OverflowError, TypeError):
        # Includes unsupported leap-second instants. Never normalize into an early date.
        return None


def _response_header(response):
    """Inspect only a 429 response's headers; never exception text or attributes."""
    try:
        if response.status_code != 429:
            return None
        headers = response.headers
        # Prefer lossless multi-value APIs (email/urllib3/curl_cffi respectively).
        for method in ("get_all", "getlist", "get_list"):
            getter = getattr(headers, method, None)
            if callable(getter):
                values = getter("Retry-After")
                return values[0] if isinstance(values, (list, tuple)) and len(values) == 1 else None
        values = [value for key, value in headers.items()
                  if isinstance(key, str) and key.lower() == "retry-after"]
        return values[0] if len(values) == 1 else None
    except Exception:
        return None


def exception_429_responses(error):
    """Actual response objects on the cause/context chain, with inaccessible entries noted."""
    seen = set()
    responses = {}
    while error is not None and id(error) not in seen:
        seen.add(id(error))
        try:
            response = getattr(error, "response", None)
            if response is not None and getattr(response, "status_code", None) == 429:
                responses[id(response)] = response
        except Exception:
            responses[id(None)] = None
        error = error.__cause__ if error.__cause__ is not None else error.__context__
    return tuple(responses.values())


class YahooCooldown:
    """Linearizable app-level admission; existing admitted requests may complete."""

    def __init__(self, *, utc_now=None, monotonic_ns=None):
        self._utc_now = utc_now or (lambda: datetime.now(timezone.utc))
        self._monotonic_ns = monotonic_ns or time.monotonic_ns
        self._lock = threading.Lock()
        self._deadline_ns = None
        self._resume_utc = None
        self._resume_anchor = None
        self._resume_clock_unsafe = False
        self._lifetime_blocked = False
        self._pending_observations = 0

    def blocked_reason(self):
        # This check is the admission point, not a reservation for later network I/O.
        with self._lock:
            if self._lifetime_blocked:
                return LIFETIME_MESSAGE
            if self._pending_observations:
                return COOLDOWN_MESSAGE
            if self._deadline_ns is not None:
                if self._monotonic_ns() < self._deadline_ns:
                    return COOLDOWN_MESSAGE
                self._deadline_ns = None
                self._resume_utc = None
            return None

    def observe_rate_limit(self, error=None):
        return self.observe_429_responses(exception_429_responses(error))

    def _begin_observation(self):
        # Called in capture-before-cooldown order. No callback is run under this lock.
        with self._lock:
            self._pending_observations += 1

    def _read_observation(self, responses):
        """Immutable first times/deadline; clock and header access occur outside locks."""
        observed_utc = observed_ns = None
        try:
            # Read UTC before monotonic: any sampling gap only lengthens the wait.
            observed_utc = self._utc_now()
            observed_ns = self._monotonic_ns()
            durations = [retry_after_duration_ns(_response_header(response), observed_utc)
                         for response in responses] or [None]
            unsafe = (type(observed_ns) is not int or observed_ns < 0 or
                      any(d is None or observed_ns + d > MAX_DEADLINE_NS for d in durations))
            deadline = None if unsafe else observed_ns + max(durations)
            return observed_utc, observed_ns, deadline
        except Exception:
            # A failed clock/observation cannot leave a pending reservation or admit work.
            return observed_utc, observed_ns, None

    @staticmethod
    def _resume_not_before(observation):
        # The diagnostic uses the original UTC/monotonic pair; never resample or move admission.
        if observation is None:
            return None
        observed_utc, observed_ns, deadline = observation
        if deadline is None or type(observed_utc) is not datetime or observed_utc.tzinfo is not timezone.utc:
            return None
        seconds, remainder = divmod(deadline - observed_ns, NANOSECONDS_PER_SECOND)
        try:
            # Round the complete UTC instant upward to a whole second, including its fractional UTC origin.
            instant = observed_utc + timedelta(seconds=seconds)
            if remainder or instant.microsecond:
                seconds_up, extra = divmod(instant.microsecond * NANOSECONDS_PER_MICROSECOND + remainder, NANOSECONDS_PER_SECOND)
                instant = instant.replace(microsecond=0) + timedelta(seconds=seconds_up + bool(extra))
            return instant
        except OverflowError:
            return None

    def resume_diagnostic(self):
        """Read only; no clock sampling or admission. This worker alone owns the recorded deadline."""
        with self._lock:
            if self._lifetime_blocked:
                return "workerLifetime", None
            if self._pending_observations or self._resume_utc is None:
                return "unknown", None
            return "until", self._resume_utc.isoformat(timespec="seconds").replace("+00:00", "Z")

    def _record_resume_observation(self, observation, deadline):
        # A diagnostic failure must not change the existing monotonic gate. An
        # unproven correlation cannot become safe merely because a finite deadline expired.
        if self._resume_clock_unsafe:
            return
        observed_utc, observed_ns, _ = observation
        if type(observed_utc) is not datetime or observed_utc.tzinfo is not timezone.utc:
            self._resume_utc = None
            self._resume_clock_unsafe = True
            return
        if self._resume_anchor is not None:
            anchor_utc, anchor_ns = self._resume_anchor
            if observed_ns < anchor_ns:
                earlier_utc, earlier_ns = observed_utc, observed_ns
                later_utc, later_ns = anchor_utc, anchor_ns
            else:
                earlier_utc, earlier_ns = anchor_utc, anchor_ns
                later_utc, later_ns = observed_utc, observed_ns
            delta = later_utc - earlier_utc
            elapsed_utc_ns = ((delta.days * SECONDS_PER_DAY + delta.seconds) * NANOSECONDS_PER_SECOND
                              + delta.microseconds * NANOSECONDS_PER_MICROSECOND)
            # No newer, weaker wall-clock estimate may stand in for the retained
            # monotonic deadline. Equal monotonic samples cannot order different UTC readings.
            if elapsed_utc_ns < later_ns - earlier_ns or (later_ns == earlier_ns and elapsed_utc_ns != 0):
                self._resume_utc = None
                self._resume_clock_unsafe = True
                return
            observed_utc, observed_ns = later_utc, later_ns
        self._resume_anchor = observed_utc, observed_ns
        self._resume_utc = self._resume_not_before((observed_utc, observed_ns, deadline))

    def _finish_observation(self, observation):
        with self._lock:
            try:
                deadline = observation[2] if observation is not None else None
                if deadline is None:
                    self._lifetime_blocked = True
                elif not self._lifetime_blocked:
                    deadline = max(self._deadline_ns or 0, deadline)
                    self._record_resume_observation(observation, deadline)
                    self._deadline_ns = deadline
                return LIFETIME_MESSAGE if self._lifetime_blocked else OBSERVED_MESSAGE
            finally:
                self._pending_observations -= 1

    def _block_for_worker_lifetime(self):
        # Response-less policy has no header or observation-time sampling.
        with self._lock:
            self._lifetime_blocked = True
            return LIFETIME_MESSAGE

    def observe_429_responses(self, responses):
        """Compose one caller observation; capture owns retained response identities."""
        self._begin_observation()
        observation = None
        try:
            observation = self._read_observation(responses)
        finally:
            reason = self._finish_observation(observation)
        return reason


# Production ownership is this module instance in this worker process only.
WORKER_YAHOO_COOLDOWN = YahooCooldown()
