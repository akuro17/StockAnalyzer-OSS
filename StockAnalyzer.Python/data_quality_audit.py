"""Read-only OHLCV data-quality diagnostics for one daily Parquet file (``verify_data.py --json-diagnostics``).

Nothing here writes, repairs or filters data. The OHLCV invariant check, the suspected-corporate-action threshold and the calendar-gap rule are the ones the rest
of the pipeline already uses (``update_daily.count_invalid_bars`` and ``training/dataset.py``); this module only reports them as one machine-readable object.

Report (``schema_version`` 1), all keys always present on success:

* ``columns[<name>]``: ``null_count`` and, for float columns only, ``nan_count`` (otherwise ``null``).
* ``duplicate_date_count`` = rows - distinct dates; ``is_strictly_monotonic_increasing`` is false when any date is null.
* ``invalid_bar_count``: bars violating the OHLCV invariants; ``null`` when an OHLCV column is missing.
* ``non_positive_close_pairs``: consecutive close pairs skipped because a close is non-finite or not positive.
* ``suspected_corp_action``: ``count`` is the FULL number of bars with ``|close / prev_close - 1| > threshold`` in file row order; ``rows`` is the excerpt of
  the first ``MAX_LOGGED_INVALID_BARS`` of them.
* ``calendar_gap``: ``modal_step_days`` / ``max_gap_days`` over positive date steps; ``flagged`` uses the ``dataset.py`` rule.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

import numpy as np
import polars as pl

from update_daily import MAX_LOGGED_INVALID_BARS, count_invalid_bars

SCHEMA_VERSION = 1
ERROR_FILE_NOT_FOUND = "file_not_found"
ERROR_INVALID_TICKER = "invalid_ticker"
ERROR_READ_FAILED = "read_failed"
EXIT_OK = 0
EXIT_ERROR = 1
OHLCV_COLUMNS = ("open", "high", "low", "close", "volume")
_FLOAT_DTYPES = (pl.Float32, pl.Float64)
_TRAINING_DIR = Path(__file__).resolve().parent / "training"


def _import_dataset():
    """Import ``training/dataset.py`` (SSoT of the split and gap thresholds). Its own flat ``import fixed_scaler`` needs the training directory on ``sys.path``
    only while it is imported, so the entry is removed again; the module pulls in only the standard library, numpy and polars."""
    entry = str(_TRAINING_DIR)
    added = entry not in sys.path
    if added:
        sys.path.insert(0, entry)
    try:
        import dataset  # noqa: E402
    finally:
        if added:
            sys.path.remove(entry)
    return dataset


_dataset = _import_dataset()


def _error(code: str) -> dict:
    return {"schema_version": SCHEMA_VERSION, "error": code}


def _iso(value) -> str | None:
    return None if value is None else value.isoformat()


def _column_stats(frame: pl.DataFrame) -> dict:
    stats = {}
    for name in frame.columns:
        series = frame[name]
        nan_count = int(series.is_nan().sum() or 0) if series.dtype in _FLOAT_DTYPES else None
        stats[name] = {"null_count": int(series.null_count()), "nan_count": nan_count}
    return stats


def _date_section(frame: pl.DataFrame) -> tuple[dict, np.ndarray | None]:
    """Date-based fields and the non-null dates (datetime64[D]) used by the gap rule; empty-frame and no-date-column cases give neutral values."""
    if "date" not in frame.columns:
        return {"date_min": None, "date_max": None, "duplicate_date_count": None, "is_strictly_monotonic_increasing": None}, None
    dates = frame["date"]
    non_null = dates.drop_nulls()
    if dates.null_count() > 0:
        monotonic = False
    else:
        # diff of 0 or 1 dates is empty, and all() of an empty sequence is true: such a column is trivially strictly increasing.
        monotonic = bool((dates.diff().drop_nulls().dt.total_days() > 0).all())
    section = {
        "date_min": _iso(non_null.min()) if non_null.len() else None,
        "date_max": _iso(non_null.max()) if non_null.len() else None,
        "duplicate_date_count": int(frame.height - dates.n_unique()),
        "is_strictly_monotonic_increasing": monotonic,
    }
    return section, non_null.to_numpy()


def _corp_action_section(frame: pl.DataFrame) -> tuple[dict, int | None]:
    threshold = float(_dataset.SUSPECTED_CORP_ACTION_RETURN)
    empty = {"threshold": threshold, "count": 0, "rows": []}
    if "close" not in frame.columns or frame.height < 2:
        return empty, (0 if "close" in frame.columns else None)
    close = frame["close"].cast(pl.Float64).to_numpy()  # stored as Float32; nulls become NaN
    prev, curr = close[:-1], close[1:]
    valid = (prev > 0.0) & (curr > 0.0) & np.isfinite(prev) & np.isfinite(curr)
    skipped = int((~valid).sum())
    returns = np.zeros_like(curr)
    returns[valid] = curr[valid] / prev[valid] - 1.0
    flagged = np.flatnonzero(valid & (np.abs(returns) > threshold))
    dates = frame["date"] if "date" in frame.columns else None
    rows = []
    for position in flagged[:MAX_LOGGED_INVALID_BARS]:
        bar = int(position) + 1
        rows.append({"date": _iso(dates[bar]) if dates is not None else None, "return": float(returns[position])})
    return {"threshold": threshold, "count": int(flagged.size), "rows": rows}, skipped


def _gap_section(dates: np.ndarray | None) -> dict:
    result = {"modal_step_days": None, "max_gap_days": None, "flagged": False}
    if dates is None or dates.shape[0] < 2:
        return result
    steps = np.diff(dates).astype("timedelta64[D]").astype(np.int64)
    steps = steps[steps > 0]
    if steps.size == 0:
        return result
    modal = int(np.bincount(steps).argmax())
    worst = int(steps.max())
    result["modal_step_days"] = modal
    result["max_gap_days"] = worst
    # Same rule as dataset._date_gap_warning (which stays silent for 2 or fewer dates).
    result["flagged"] = bool(
        dates.shape[0] > 2 and modal > 0
        and worst > max(_dataset.MODAL_DATE_STEP_TOLERANCE * modal, _dataset.MIN_GAP_WARNING_DAYS)
    )
    return result


def audit_frame(frame: pl.DataFrame, name: str) -> dict:
    """Diagnostics of an already loaded frame (never modifies it)."""
    date_section, dates = _date_section(frame)
    corp_action, skipped = _corp_action_section(frame)
    has_ohlcv = all(column in frame.columns for column in OHLCV_COLUMNS)
    return {
        "schema_version": SCHEMA_VERSION,
        "path": name,
        "row_count": int(frame.height),
        "date_min": date_section["date_min"],
        "date_max": date_section["date_max"],
        "columns": _column_stats(frame),
        "duplicate_date_count": date_section["duplicate_date_count"],
        "is_strictly_monotonic_increasing": date_section["is_strictly_monotonic_increasing"],
        "invalid_bar_count": int(count_invalid_bars(frame)) if has_ohlcv else None,
        "non_positive_close_pairs": skipped,
        "suspected_corp_action": corp_action,
        "calendar_gap": _gap_section(dates),
    }


def audit_parquet(file_path: str | Path) -> dict:
    """Diagnostics of one Parquet file, or ``{"schema_version": 1, "error": <code>}``. Opens the file read-only."""
    path = Path(file_path)
    if not path.is_file():
        return _error(ERROR_FILE_NOT_FOUND)
    try:
        frame = pl.read_parquet(path)
    except Exception:
        return _error(ERROR_READ_FAILED)
    return audit_frame(frame, path.name)


def render(report: dict) -> str:
    """The single-line ASCII JSON text of *report* (no NaN or Infinity can occur)."""
    return json.dumps(report, allow_nan=False, separators=(",", ":"))


def run_json_diagnostics(ticker_is_well_formed: bool, file_path: str | Path, out=None) -> int:
    """Writes exactly one JSON object plus a newline to *out* (default stdout); returns the process exit code."""
    stream = out if out is not None else sys.stdout
    report = audit_parquet(file_path) if ticker_is_well_formed else _error(ERROR_INVALID_TICKER)
    stream.write(render(report) + "\n")
    return EXIT_ERROR if "error" in report else EXIT_OK
