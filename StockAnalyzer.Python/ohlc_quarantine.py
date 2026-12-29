"""Non-destructive, reversible OHLCV quarantine manifest helper (Data/Quarantine/ohlc_quarantine.json).

Mirrors C# StockAnalyzer.Core.Services.OhlcQuarantineStore:
- Canonical symbol keys via symbol_validator.validate_and_canonicalize_ticker
- Atomic write via sibling temp file + os.replace
- Missing manifest => 0 quarantined entries; existing corrupt manifest => QuarantineManifestCorruptError (fail-closed)
"""

from __future__ import annotations

import datetime
import json
import os
import tempfile
from pathlib import Path

from symbol_validator import validate_and_canonicalize_ticker

SCHEMA_VERSION = 1
QUARANTINE_FOLDER = "Quarantine"
MANIFEST_FILE = "ohlc_quarantine.json"
_DOTNET_EPOCH_TICKS = 621355968000000000


class QuarantineManifestCorruptError(Exception):
    """Raised when ohlc_quarantine.json exists (or is a directory) and fails schema/JSON validation."""


def manifest_path(data_root: str | Path) -> str:
    daily = os.path.abspath(os.fspath(data_root))
    data_dir = os.path.dirname(os.path.normpath(daily)) or daily
    return os.path.join(data_dir, QUARANTINE_FOLDER, MANIFEST_FILE)


def file_fingerprint(file_path: str | Path) -> tuple[int, int]:
    st = os.stat(file_path)
    ticks = (st.st_mtime_ns // 100) + _DOTNET_EPOCH_TICKS
    return int(st.st_size), int(ticks)


def load_manifest(path: str | Path) -> dict[str, dict]:
    p = Path(path)
    if p.is_dir():
        raise QuarantineManifestCorruptError(f"OHLC quarantine manifest path '{MANIFEST_FILE}' is a directory.")
    if not p.exists():
        return {}
    try:
        raw = p.read_text(encoding="utf-8")
        doc = json.loads(raw)
    except Exception as exc:
        raise QuarantineManifestCorruptError("OHLC quarantine manifest is unreadable or corrupt.") from exc

    if not isinstance(doc, dict) or doc.get("schemaVersion") != SCHEMA_VERSION or not isinstance(doc.get("entries"), dict):
        raise QuarantineManifestCorruptError("Unsupported or invalid OHLC quarantine manifest structure.")

    validated: dict[str, dict] = {}
    for key, entry in doc["entries"].items():
        if not isinstance(key, str):
            raise QuarantineManifestCorruptError("Invalid symbol key type in OHLC quarantine manifest.")
        canonical = validate_and_canonicalize_ticker(key, auto_suffix_japanese_code=False)
        if canonical is None or canonical != key:
            raise QuarantineManifestCorruptError(f"Non-canonical or invalid symbol key '{key}' in OHLC quarantine manifest.")
        if not isinstance(entry, dict) or entry.get("symbol") != canonical:
            raise QuarantineManifestCorruptError(f"Invalid entry payload for '{key}' in OHLC quarantine manifest.")
        size = entry.get("dailyFileSizeBytes")
        ticks = entry.get("dailyLastWriteTimeUtcTicks")
        inv = entry.get("invalidBarCount")
        non_mono = entry.get("nonMonotonicBarCount")
        reasons = entry.get("reasonCodes")
        detected = entry.get("detectedAtUtc")
        if (
            not isinstance(size, int) or isinstance(size, bool) or size < 0
            or not isinstance(ticks, int) or isinstance(ticks, bool) or ticks < 0
            or not isinstance(inv, int) or isinstance(inv, bool) or inv < 0
            or not isinstance(non_mono, int) or isinstance(non_mono, bool) or non_mono < 0
            or (inv + non_mono) <= 0
            or not isinstance(reasons, list) or not reasons or any(not isinstance(r, str) or not r.strip() for r in reasons)
            or not isinstance(detected, str) or not detected.strip()
        ):
            raise QuarantineManifestCorruptError(f"Entry '{key}' failed field validation in OHLC quarantine manifest.")
        validated[canonical] = entry
    return validated


def save_manifest(path: str | Path, entries: dict[str, dict]) -> None:
    target = Path(path)
    target.parent.mkdir(parents=True, exist_ok=True)
    ordered = {k: entries[k] for k in sorted(entries)}
    payload = {
        "schemaVersion": SCHEMA_VERSION,
        "entries": ordered,
    }
    text = json.dumps(payload, indent=2, ensure_ascii=False)
    fd, tmp_path = tempfile.mkstemp(dir=str(target.parent), prefix="ohlc_quarantine.", suffix=".tmp")
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
        os.replace(tmp_path, target)
    except BaseException:
        try:
            os.remove(tmp_path)
        except OSError:
            pass
        raise


def build_entry(
    canonical_symbol: str,
    daily_file_path: str | Path,
    invalid_bar_count: int,
    non_monotonic_bar_count: int,
    first_invalid_date: str | None,
    reason_codes: list[str],
) -> dict:
    size, ticks = file_fingerprint(daily_file_path)
    deduped = list(dict.fromkeys(reason_codes))
    return {
        "symbol": canonical_symbol,
        "dailyFileSizeBytes": size,
        "dailyLastWriteTimeUtcTicks": ticks,
        "invalidBarCount": int(invalid_bar_count),
        "nonMonotonicBarCount": int(non_monotonic_bar_count),
        "firstInvalidDate": first_invalid_date,
        "reasonCodes": deduped,
        "detectedAtUtc": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }


def reconcile_symbol(data_root: str | Path, symbol: str, *, inspect_fn) -> None:
    """Re-evaluate *symbol*'s daily Parquet and update or clear its quarantine entry if manifest is present/needed."""
    canonical = validate_and_canonicalize_ticker(symbol, auto_suffix_japanese_code=False)
    if canonical is None:
        return
    m_path = manifest_path(data_root)
    entries = load_manifest(m_path)

    daily_path = os.path.join(os.path.abspath(os.fspath(data_root)), f"{canonical}.parquet")
    if not os.path.isfile(daily_path):
        if canonical in entries:
            del entries[canonical]
            save_manifest(m_path, entries)
        return

    entry = inspect_fn(canonical, daily_path)
    if entry is None:
        if canonical in entries:
            del entries[canonical]
            save_manifest(m_path, entries)
    else:
        entries[canonical] = entry
        save_manifest(m_path, entries)
