"""Read-only OHLCV data-quality diagnostics for one daily Parquet file (``verify_data.py --json-diagnostics``).

Nothing here writes, repairs or filters data. The OHLCV invariant check, the suspected-corporate-action threshold and the calendar-gap rule are the ones the rest
of the pipeline already uses (``update_daily.count_invalid_bars`` and ``training/dataset.py``); this module only reports them as one machine-readable object.

Report (``schema_version`` 1), all keys always present on success:

* ``columns[<name>]``: ``null_count``; ``nan_count`` for float columns only (otherwise ``null``); ``dtype`` (``str`` of the stored Polars dtype); ``type_ok``
  (``true`` / ``false`` against ``update_daily.EXPECTED_DAILY_DTYPES`` for date/open/high/low/close/volume, ``null`` for any other column).
* ``schema_ok``: ``true`` only when EVERY expected column exists with exactly its expected dtype. A missing column is NOT listed in ``columns``; it makes
  ``schema_ok`` false.
* ``duplicate_date_count`` = rows - distinct dates (any date dtype); ``is_strictly_monotonic_increasing`` is false when any date is null.
* ``invalid_bar_count``: bars violating the OHLCV invariants; ``null`` when an OHLCV column is missing or is not numeric.
* ``non_positive_close_pairs``: consecutive close pairs skipped because a close is non-finite or not positive; an integer, or ``null`` when ``close`` is missing
  or is not numeric.
* ``suspected_corp_action``: ``count`` is the FULL number of bars with ``|close / prev_close - 1| > threshold`` in file row order; ``rows`` is the excerpt of
  the first ``MAX_LOGGED_INVALID_BARS`` of them (``date`` is ``null`` when the date column is not a Date/Datetime). With a missing or non-numeric ``close`` it is
  ``{"threshold": ..., "count": 0, "rows": []}``.
* ``calendar_gap``: ``modal_step_days`` / ``max_gap_days`` over positive date steps; ``flagged`` uses the ``dataset.py`` rule. With a missing or non-Date/Datetime
  ``date`` column it is ``{"modal_step_days": null, "max_gap_days": null, "flagged": false}``, and ``date_min`` / ``date_max`` /
  ``is_strictly_monotonic_increasing`` are ``null``.

Compatibility: keys may be ADDED without raising ``schema_version``; a consumer ignores keys it does not know. An unexpected dtype never raises: the values that
cannot be computed from it are ``null`` (see above) and ``type_ok`` / ``schema_ok`` are false. Only the dtype checks below decide this (``_NUMERIC_DTYPES``,
``_TEMPORAL_DTYPES``); an error inside a computation on a numeric or temporal column is a bug and is not caught. The exit code stays 0 when ``schema_ok`` is false.
"""

from __future__ import annotations

import json
import os
import sys
from pathlib import Path

import numpy as np
import polars as pl

from update_daily import (
    EXPECTED_DAILY_DTYPES,
    MAX_LOGGED_INVALID_BARS,
    check_ohlc_invariants,
    count_invalid_bars,
    filter_invalid_bars,
    vendor_bar_violations,
)
import ohlc_quarantine

SCHEMA_VERSION = 1
ERROR_FILE_NOT_FOUND = "file_not_found"
ERROR_INVALID_TICKER = "invalid_ticker"
ERROR_READ_FAILED = "read_failed"
EXIT_OK = 0
EXIT_ERROR = 1

DIAGNOSTIC_BREAKER_MIN_N = 20
DIAGNOSTIC_BREAKER_RATIO_FACTOR = 20
DIAGNOSTIC_BREAKER_MAX_ANOMALOUS = 50
DIAGNOSTIC_BREAKER_MAX_OWNED_BYTES = 100 * 1024 * 1024
PROJECTION_UNKNOWN = "unknown"
_FLOAT_DTYPES = (pl.Float32, pl.Float64)
# Explicit dtype classes decide which sections can be computed (no version-dependent Polars helper, no catch-all).
_NUMERIC_DTYPES = _FLOAT_DTYPES + (pl.Int8, pl.Int16, pl.Int32, pl.Int64, pl.UInt8, pl.UInt16, pl.UInt32, pl.UInt64)
_TEMPORAL_DTYPES = (pl.Date, pl.Datetime)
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
OHLCV_COLUMNS = _dataset.OHLCV_COLUMNS  # one definition (training/dataset.py); the name stays for existing readers


def _error(code: str) -> dict:
    return {"schema_version": SCHEMA_VERSION, "error": code}


def _iso(value) -> str | None:
    return None if value is None else value.isoformat()


def _column_stats(frame: pl.DataFrame) -> dict:
    stats = {}
    for name in frame.columns:
        series = frame[name]
        nan_count = int(series.is_nan().sum() or 0) if series.dtype in _FLOAT_DTYPES else None
        expected = EXPECTED_DAILY_DTYPES.get(name)
        type_ok = None if expected is None else bool(series.dtype == expected)
        stats[name] = {"null_count": int(series.null_count()), "nan_count": nan_count, "dtype": str(series.dtype), "type_ok": type_ok}
    return stats


def _schema_ok(frame: pl.DataFrame) -> bool:
    """True only when every expected daily column exists with exactly its expected dtype."""
    return all(name in frame.columns and frame.schema[name] == expected for name, expected in EXPECTED_DAILY_DTYPES.items())


def _date_section(frame: pl.DataFrame) -> tuple[dict, np.ndarray | None]:
    """Date-based fields and the non-null dates (datetime64[D]) used by the gap rule; empty-frame and no-date-column cases give neutral values."""
    if "date" not in frame.columns:
        return {"date_min": None, "date_max": None, "duplicate_date_count": None, "is_strictly_monotonic_increasing": None}, None
    dates = frame["date"]
    if dates.dtype not in _TEMPORAL_DTYPES:
        # A date column of another dtype cannot be ordered or measured; the distinct count does not depend on the dtype.
        return {"date_min": None, "date_max": None, "duplicate_date_count": int(frame.height - dates.n_unique()), "is_strictly_monotonic_increasing": None}, None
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
    if "close" in frame.columns and frame["close"].dtype not in _NUMERIC_DTYPES:
        return empty, None
    if "close" not in frame.columns or frame.height < 2:
        return empty, (0 if "close" in frame.columns else None)
    close = frame["close"].cast(pl.Float64).to_numpy()  # stored as Float32; nulls become NaN
    prev, curr = close[:-1], close[1:]
    valid = (prev > 0.0) & (curr > 0.0) & np.isfinite(prev) & np.isfinite(curr)
    skipped = int((~valid).sum())
    returns = np.zeros_like(curr)
    returns[valid] = curr[valid] / prev[valid] - 1.0
    flagged = np.flatnonzero(valid & (np.abs(returns) > threshold))
    dates = frame["date"] if "date" in frame.columns and frame["date"].dtype in _TEMPORAL_DTYPES else None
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
    has_ohlcv = all(column in frame.columns and frame[column].dtype in _NUMERIC_DTYPES for column in OHLCV_COLUMNS)
    return {
        "schema_version": SCHEMA_VERSION,
        "path": name,
        "row_count": int(frame.height),
        "date_min": date_section["date_min"],
        "date_max": date_section["date_max"],
        "columns": _column_stats(frame),
        "schema_ok": _schema_ok(frame),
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


def inspect_daily_file_for_quarantine(canonical_symbol: str, file_path: str | Path) -> dict | None:
    """Inspect one daily Parquet file using the canonical OHLCV + monotonicity contract; return a quarantine entry or None."""
    path = Path(file_path)
    if not path.is_file():
        return None
    try:
        frame = pl.read_parquet(path)
    except Exception:
        return ohlc_quarantine.build_entry(canonical_symbol, path, 1, 0, None, ["MalformedColumns"])

    if any(col not in frame.columns for col in OHLCV_COLUMNS) or "date" not in frame.columns:
        return ohlc_quarantine.build_entry(canonical_symbol, path, 1, 0, None, ["MalformedColumns"])

    if any(frame.schema[col] not in _NUMERIC_DTYPES for col in OHLCV_COLUMNS) or frame.schema["date"] not in _TEMPORAL_DTYPES:
        return ohlc_quarantine.build_entry(canonical_symbol, path, 1, 0, None, ["MalformedColumns"])

    date_section, _ = _date_section(frame)
    non_monotonic = 0 if date_section["is_strictly_monotonic_increasing"] else max(1, int(date_section["duplicate_date_count"] or 1))

    invalid_df = filter_invalid_bars(frame).sort("date")
    invalid_count = 0
    first_date: str | None = None
    reasons: list[str] = []
    if not invalid_df.is_empty():
        for row in invalid_df.iter_rows(named=True):
            codes = vendor_bar_violations(canonical_symbol, row)
            if not codes:
                continue
            invalid_count += 1
            if first_date is None and row.get("date") is not None:
                first_date = _iso(row["date"])[:10] if hasattr(row["date"], "isoformat") else str(row["date"])[:10]
            for code, _ in codes:
                if code not in reasons:
                    reasons.append(code)

    if non_monotonic > 0:
        if "NonMonotonicTimestamp" not in reasons:
            reasons.append("NonMonotonicTimestamp")

    if invalid_count == 0 and non_monotonic == 0:
        return None

    return ohlc_quarantine.build_entry(canonical_symbol, path, invalid_count, non_monotonic, first_date, reasons)


def evaluate_diagnostic_breaker(
    total_symbols: int,
    anomalous_symbols: int,
    projected_owned_bytes: int | None = None,
    *,
    incomplete: bool = False,
    incomplete_reasons: list[str] | None = None,
) -> dict:
    """Evaluate diagnostic dry-run candidate breaker thresholds without side effects or writes.

    For ``total_symbols == 0`` division is skipped cleanly. For ``total_symbols > 0`` (and complete enumeration),
    the breaker evaluates to ``"trip"`` iff ``A > 50`` or ``(N >= 20 and 20 * A > N)`` or
    ``projected_owned_bytes >= 100 MiB``. Unknown projections are reported explicitly as ``"unknown"`` (never ``0``).
    """
    if isinstance(total_symbols, bool) or not isinstance(total_symbols, int) or total_symbols < 0:
        raise ValueError(f"total_symbols must be a non-negative integer, got {total_symbols!r}.")
    if isinstance(anomalous_symbols, bool) or not isinstance(anomalous_symbols, int) or anomalous_symbols < 0:
        raise ValueError(f"anomalous_symbols must be a non-negative integer, got {anomalous_symbols!r}.")
    if anomalous_symbols > total_symbols:
        raise ValueError(f"anomalous_symbols ({anomalous_symbols}) cannot exceed total_symbols ({total_symbols}).")

    if projected_owned_bytes is None:
        projection_value: int | str = PROJECTION_UNKNOWN
        capacity_tripped = False
    else:
        if isinstance(projected_owned_bytes, bool) or not isinstance(projected_owned_bytes, int) or projected_owned_bytes < 0:
            raise ValueError(f"projected_owned_bytes must be a non-negative integer or None, got {projected_owned_bytes!r}.")
        projection_value = int(projected_owned_bytes)
        capacity_tripped = projection_value >= DIAGNOSTIC_BREAKER_MAX_OWNED_BYTES

    reasons = list(incomplete_reasons or [])
    if incomplete:
        return {
            "status": "incomplete",
            "incomplete": True,
            "incomplete_reasons": reasons,
            "canonical_symbol_count": total_symbols,
            "anomalous_symbol_count": anomalous_symbols,
            "projected_owned_bytes": projection_value,
            "owned_bytes_threshold": DIAGNOSTIC_BREAKER_MAX_OWNED_BYTES,
            "breaker_state": "incomplete",
            "tripped": False,
        }

    if total_symbols == 0:
        return {
            "status": "ok",
            "incomplete": False,
            "incomplete_reasons": [],
            "canonical_symbol_count": 0,
            "anomalous_symbol_count": 0,
            "anomalous_ratio": None,
            "projected_owned_bytes": projection_value,
            "owned_bytes_threshold": DIAGNOSTIC_BREAKER_MAX_OWNED_BYTES,
            "breaker_state": "skipped",
            "tripped": False,
        }

    count_tripped = anomalous_symbols > DIAGNOSTIC_BREAKER_MAX_ANOMALOUS
    ratio_tripped = (
        total_symbols >= DIAGNOSTIC_BREAKER_MIN_N
        and (DIAGNOSTIC_BREAKER_RATIO_FACTOR * anomalous_symbols) > total_symbols
    )
    tripped = bool(count_tripped or ratio_tripped or capacity_tripped)
    return {
        "status": "ok",
        "incomplete": False,
        "incomplete_reasons": [],
        "canonical_symbol_count": total_symbols,
        "anomalous_symbol_count": anomalous_symbols,
        "anomalous_ratio": float(anomalous_symbols / total_symbols),
        "projected_owned_bytes": projection_value,
        "owned_bytes_threshold": DIAGNOSTIC_BREAKER_MAX_OWNED_BYTES,
        "breaker_state": "trip" if tripped else "clear",
        "tripped": tripped,
    }


def audit_all_daily(
    data_root: str | Path,
    *,
    sync_quarantine: bool = False,
    diagnostic_dry_run: bool = False,
    projected_owned_bytes: int | None = None,
) -> dict:
    """Read-only batch audit across all *.parquet files under *data_root*.

    When ``diagnostic_dry_run`` is true, manifest writes are forbidden, enumeration is non-mutating and checks for
    conflicting duplicate canonical symbols, invalid stems, or non-ordinary entries before evaluating the breaker.
    """
    if diagnostic_dry_run and sync_quarantine:
        raise ValueError("diagnostic_dry_run cannot be combined with sync_quarantine.")

    root = Path(data_root)
    if not root.is_dir():
        return {"schema_version": SCHEMA_VERSION, "error": ERROR_FILE_NOT_FOUND}

    if diagnostic_dry_run:
        seen_canonical: set[str] = set()
        quarantined: dict[str, dict] = {}
        incomplete = False
        incomplete_reasons: list[str] = []

        try:
            dir_entries = sorted(os.scandir(root), key=lambda e: e.name.lower())
        except Exception:
            incomplete_reasons.append("enumeration_failed")
            summary = evaluate_diagnostic_breaker(0, 0, projected_owned_bytes=projected_owned_bytes, incomplete=True, incomplete_reasons=incomplete_reasons)
            return {
                "schema_version": SCHEMA_VERSION,
                "dry_run": True,
                "scanned_count": 0,
                "invalid_ticker_count": 0,
                "quarantine_synced": False,
                **summary,
                "entries": [],
            }

        for dir_entry in dir_entries:
            name = dir_entry.name
            if not name.lower().endswith(".parquet"):
                continue
            try:
                is_link = dir_entry.is_symlink()
                is_file = not is_link and dir_entry.is_file(follow_symlinks=False)
            except OSError:
                incomplete = True
                incomplete_reasons.append(f"stat_failed:{name}")
                continue
            if not is_file:
                incomplete = True
                incomplete_reasons.append(f"non_ordinary_entry:{name}")
                continue

            stem = name[:-len(".parquet")]
            canonical = ohlc_quarantine.validate_and_canonicalize_ticker(stem, auto_suffix_japanese_code=False)
            if canonical is None:
                incomplete = True
                incomplete_reasons.append(f"invalid_stem:{stem}")
                continue
            if canonical in seen_canonical:
                incomplete = True
                incomplete_reasons.append(f"conflicting_duplicate:{canonical}")
                continue

            seen_canonical.add(canonical)
            entry = inspect_daily_file_for_quarantine(canonical, dir_entry.path)
            if entry is not None:
                quarantined[canonical] = entry

        summary = evaluate_diagnostic_breaker(
            len(seen_canonical),
            len(quarantined),
            projected_owned_bytes=projected_owned_bytes,
            incomplete=incomplete,
            incomplete_reasons=incomplete_reasons,
        )
        return {
            "schema_version": SCHEMA_VERSION,
            "dry_run": True,
            "scanned_count": len(seen_canonical),
            "invalid_ticker_count": len(quarantined),
            "quarantine_synced": False,
            **summary,
            "entries": [quarantined[k] for k in sorted(quarantined)],
        }

    m_path = ohlc_quarantine.manifest_path(root)
    existing_entries = ohlc_quarantine.load_manifest(m_path) if sync_quarantine else None

    files = sorted(root.glob("*.parquet"), key=lambda p: p.name.lower())
    quarantined = {}
    scanned = 0
    for file_path in files:
        canonical = ohlc_quarantine.validate_and_canonicalize_ticker(file_path.stem, auto_suffix_japanese_code=False)
        if canonical is None:
            continue
        scanned += 1
        entry = inspect_daily_file_for_quarantine(canonical, file_path)
        if entry is not None:
            quarantined[canonical] = entry

    if sync_quarantine:
        assert existing_entries is not None
        if quarantined or Path(m_path).exists():
            ohlc_quarantine.save_manifest(m_path, quarantined)

    return {
        "schema_version": SCHEMA_VERSION,
        "scanned_count": scanned,
        "invalid_ticker_count": len(quarantined),
        "quarantine_synced": bool(sync_quarantine),
        "entries": [quarantined[k] for k in sorted(quarantined)],
    }
