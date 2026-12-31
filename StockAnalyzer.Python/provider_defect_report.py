"""Offline, read-only comparison of captured daily bars and logical-root quarantine coverage."""

import sys

if __name__ == "__main__":
    sys.dont_write_bytecode = True

import argparse
import csv
import hashlib
import json
import os
import re
import stat
from contextlib import contextmanager
from dataclasses import dataclass
from datetime import date
from pathlib import Path

import polars as pl
import pyarrow.parquet as pq

import data_quality_audit as audit
import ohlc_quarantine as quarantine
from symbol_validator import validate_and_canonicalize_ticker
from update_daily import EXPECTED_DAILY_DTYPES, filter_invalid_bars, vendor_bar_violations

STORED_COUNTS = ("stored_rows", "stored_invalid", "backup_rows", "same_in_backup")
FETCH_COUNTS = ("vendor_rows", "vendor_invalid", "same_invalid", "missing_dates")
SUMMARY = ("symbol", "check_date", *STORED_COUNTS, *FETCH_COUNTS, "admitted", "error", "original_sha256")
VALUES = tuple(c for c in EXPECTED_DAILY_DTYPES if c != "date")
DETAIL = ("symbol", "date", "violation", "check_date", "comparison", "backup",
          *VALUES, *("vendor_" + c for c in VALUES))
READ_ERRORS = (OSError, ValueError, OverflowError, pl.exceptions.PolarsError)


class Problem(Exception):
    """One report-safe error code, never an OS path or provider response."""


class ChangedFile(Problem):
    def __init__(self, path):
        super().__init__("SourceChanged")
        self.path = path


class Parser(argparse.ArgumentParser):
    def error(self, message):
        raise Problem("InvalidInput")


def directory(raw):
    if not raw.strip() or raw.startswith(("//", "\\\\")) or "\x00" in raw:
        raise Problem("InvalidInput")
    path = Path(os.path.abspath(raw))
    if not path.is_dir():
        raise Problem("InvalidInput")
    return path


def redirected(path):
    return path.is_symlink() or (hasattr(path, "is_junction") and path.is_junction())


def snapshot(path):
    if redirected(path) or not stat.S_ISREG(path.stat().st_mode):
        raise Problem("Unreadable")
    fingerprint = quarantine.file_fingerprint(path)
    with path.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    return fingerprint, digest


def unchanged(path, before):
    try:
        if snapshot(path) == before:
            return
    except (OSError, Problem):
        pass
    raise ChangedFile(path)


def iso_day(value):
    if date.fromisoformat(value).isoformat() != value:
        raise Problem("InvalidInput")
    return value


@contextmanager
def stable_file(path):
    before = snapshot(path)
    try:
        yield before
    finally:
        unchanged(path, before)


def records(path, required):
    with path.open(encoding="utf-8", newline="") as stream:
        reader = csv.DictReader(stream, strict=True)
        fields = reader.fieldnames or []
        if (not set(required).issubset(fields) or len(fields) != len(set(fields))
                or any(not name.strip() for name in fields)):
            raise Problem("InvalidInput")
        for row in reader:
            if None in row or None in row.values():
                raise Problem("InvalidInput")
            symbol = row["symbol"]
            if validate_and_canonicalize_ticker(symbol, auto_suffix_japanese_code=False) != symbol:
                raise Problem("InvalidInput")
            iso_day(row["check_date"])
            yield symbol, row


def inventory(folder):
    summaries, details = {}, {}
    for symbol, row in records(folder / "symbols.csv", SUMMARY):
        if symbol in summaries or not re.fullmatch("[0-9a-f]{64}", row["original_sha256"]):
            raise Problem("InvalidInput")
        for key in STORED_COUNTS + FETCH_COUNTS:
            if key in FETCH_COUNTS and row["error"] and not row[key]:
                continue
            if not re.fullmatch("[0-9]+", row[key]):
                raise Problem("InvalidInput")
            row[key] = int(row[key])
        summaries[symbol] = row
        details[symbol] = {}
    for symbol, row in records(folder / "violations.csv", DETAIL):
        day = iso_day(row["date"])
        if (symbol not in summaries or summaries[symbol]["check_date"] != row["check_date"]
                or day in details[symbol]):
            raise Problem("InvalidInput")
        details[symbol][day] = set(row["violation"].split("|"))
    return summaries, details


@dataclass
class Bars:
    frame: pl.DataFrame
    invalid: dict[str, list[str]]
    normalized: bool


def bars(path, symbol):
    try:
        frame = pl.read_parquet(path, glob=False)
    except READ_ERRORS:
        raise Problem("Unreadable") from None
    if frame.is_empty():
        raise Problem("Empty")
    if not set(EXPECTED_DAILY_DTYPES).issubset(frame.columns):
        raise Problem("Malformed")
    frame = frame.select(list(EXPECTED_DAILY_DTYPES))
    if frame["date"].dtype != pl.Date or any(not frame[c].dtype.is_numeric() for c in VALUES):
        raise Problem("Malformed")
    if any(frame[c].null_count() for c in frame.columns):
        raise Problem("ConversionFailed")
    if any(frame[c].dtype.is_float() and not frame[c].is_finite().all() for c in VALUES):
        raise Problem("ConversionFailed")
    dates = frame["date"]
    if not dates.is_sorted() or dates.n_unique() != frame.height:
        raise Problem("NonMonotonic")
    invalid = {}
    for row in filter_invalid_bars(frame).iter_rows(named=True):
        reasons = [code for code, _ in vendor_bar_violations(symbol, row)]
        if reasons:
            invalid[row["date"].isoformat()] = reasons
    return Bars(frame, invalid, all(frame[c].dtype == t for c, t in EXPECTED_DAILY_DTYPES.items()))


def rows_by_day(frame):
    return {day.isoformat(): values for day, *values in frame.iter_rows()}


def compare(symbol, stored, folder, summary, details, digest):
    if not summary:
        raise Problem("MissingEvidence")
    if digest != summary["original_sha256"]:
        raise Problem("SourceChanged")
    if (len(stored.frame) != summary["stored_rows"] or len(stored.invalid) != summary["stored_invalid"]
            or {day: set(codes) for day, codes in stored.invalid.items()} != details):
        raise Problem("EvidenceConflict")
    if summary["error"]:
        raise Problem("MissingEvidence")
    candidate = folder / (symbol + ".parquet")
    try:
        with stable_file(candidate):
            fresh = bars(candidate, symbol)
    except FileNotFoundError:
        raise Problem("MissingEvidence") from None
    if not stored.normalized or not fresh.normalized:
        raise Problem("ConversionFailed")
    original = rows_by_day(stored.frame)
    fetched = rows_by_day(fresh.frame)
    missing = len(original.keys() - fetched.keys())
    comparisons = {}
    for day in stored.invalid:
        if day not in fetched:
            result = "MissingDate"
        elif original[day] == fetched[day]:
            result = "Reproduced"
        elif day in fresh.invalid:
            result = "ChangedInvalid"
        else:
            result = "ChangedValid"
        comparisons[day] = result
    same = sum(c == "Reproduced" for c in comparisons.values())
    if (len(fetched), len(fresh.invalid), same, missing) != tuple(summary[k] for k in FETCH_COUNTS):
        raise Problem("EvidenceConflict")
    return comparisons, sorted(fresh.invalid.keys() - stored.invalid.keys()), missing


def coverage(entry, fingerprint, measured):
    if not entry:
        return "Missing"
    if (entry["dailyFileSizeBytes"], entry["dailyLastWriteTimeUtcTicks"]) != fingerprint:
        return "Stale"
    if (not measured or any(entry[k] != measured[k] for k in
                           ("invalidBarCount", "nonMonotonicBarCount", "firstInvalidDate"))
            or set(entry["reasonCodes"]) != set(measured["reasonCodes"])):
        return "Conflict"
    return "Match"


def inspect_symbol(symbol, path, manifest, folder, summary, details, initial):
    result = dict(symbol=symbol, storedState="Unverifiable", manifestState="Unverifiable",
                  checkDate=summary["check_date"] if summary else None, findings=[],
                  additionalInvalidDates=None, missingDateCount=None, errors=[])
    if path is None:
        result["errors"].append("Unreadable")
        return result
    try:
        with stable_file(path) as (fingerprint, digest):
            if initial and (initial["dailyFileSizeBytes"], initial["dailyLastWriteTimeUtcTicks"]) != fingerprint:
                raise Problem("SourceChanged")
            stored = bars(path, symbol)
            measured = audit.inspect_daily_file_for_quarantine(symbol, path)
            if manifest is not None:
                result["manifestState"] = coverage(manifest.get(symbol), fingerprint, measured)
            result["storedState"] = "Invalid" if stored.invalid else "Clean"
            result["findings"] = [dict(date=d, reasons=c, comparison="Unverified") for d, c in stored.invalid.items()]
            if summary or stored.invalid:
                comparisons, extra, missing = compare(symbol, stored, folder, summary, details, digest)
            else:
                comparisons, extra, missing = {}, None, None
        result.update(additionalInvalidDates=extra, missingDateCount=missing)
        for finding in result["findings"]:
            finding["comparison"] = comparisons[finding["date"]]
    except Problem as exc:
        if isinstance(exc, ChangedFile) and exc.path == path:
            result.update(storedState="Unverifiable", manifestState="Unverifiable")
        result["errors"].append(str(exc))
    except READ_ERRORS:
        result["errors"].append("Unreadable")
    return result


def read_manifest(path):
    try:
        before = snapshot(path)
    except FileNotFoundError:
        return {}, None
    entries = quarantine.load_manifest(path)
    unchanged(path, before)
    return entries, before


def scan(index, daily, folder, summaries, details):
    errors = set()
    try:
        report = audit.audit_all_daily(daily, diagnostic_dry_run=True, sync_quarantine=False)
    except READ_ERRORS:
        report = {}
    if report.get("incomplete") or not report.get("scanned_count"):
        errors.add("EnumerationIncomplete")
    initial = {e["symbol"]: e for e in report.get("entries", [])}
    targets = set(summaries) | initial.keys()
    manifest_path = Path(quarantine.manifest_path(daily))
    try:
        manifest, identity = read_manifest(manifest_path)
        targets.update(manifest)
    except quarantine.QuarantineManifestCorruptError:
        errors.add("ManifestCorrupt")
        manifest = None
    except Problem as exc:
        errors.add("ManifestCorrupt" if manifest_path.is_dir() else str(exc))
        manifest = None
    except READ_ERRORS:
        errors.add("Unreadable")
        manifest = None

    # Preserve logical roots and actual filenames, including canonicalized legacy aliases.
    paths = {}
    try:
        for path in daily.iterdir():
            if path.suffix.lower() != ".parquet" or redirected(path) or not path.is_file():
                continue
            symbol = validate_and_canonicalize_ticker(path.stem, auto_suffix_japanese_code=False)
            if symbol is None:
                continue
            if symbol in paths:
                errors.add("EnumerationIncomplete")
                paths[symbol] = None
                targets.add(symbol)
                continue
            paths[symbol] = path
            # The shared audit returns no quarantine entry for a zero-row file.
            if symbol not in targets:
                try:
                    if not pq.read_metadata(path).num_rows:
                        targets.add(symbol)
                except READ_ERRORS:
                    targets.add(symbol)
    except OSError:
        errors.add("EnumerationIncomplete")
    if len(paths) != report.get("scanned_count"):
        errors.add("EnumerationIncomplete")
    symbols = [inspect_symbol(s, paths.get(s), manifest, folder, summaries.get(s), details.get(s), initial.get(s))
               for s in sorted(targets)]
    if manifest is not None:
        try:
            if identity is None:
                if os.path.lexists(manifest_path):
                    raise Problem("SourceChanged")
            else:
                unchanged(manifest_path, identity)
        except Problem:
            errors.add("SourceChanged")
            for item in symbols:
                item["manifestState"] = "Unverifiable"
    return dict(rootIndex=index, breakerState=report.get("breaker_state", "incomplete"),
                symbols=symbols, errors=sorted(errors))


def run(argv):
    parser = Parser(add_help=False, allow_abbrev=False)
    parser.add_argument("--daily-dir", action="append", required=True)
    parser.add_argument("--evidence-dir", action="append", required=True)
    args = parser.parse_args(argv)
    roots = [directory(p) for p in args.daily_dir]
    if len(set(roots)) != len(roots) or len(args.evidence_dir) != 1:
        raise Problem("InvalidInput")
    folder = directory(args.evidence_dir[0])
    if any(redirected(p) for p in (folder, *folder.parents)):
        raise Problem("InvalidInput")
    with stable_file(folder / "symbols.csv"), stable_file(folder / "violations.csv"):
        summaries, details = inventory(folder)
        reports = [scan(i, root, folder, summaries, details) for i, root in enumerate(roots)]
    complete = all(not r["errors"] and all(not s["errors"] for s in r["symbols"]) for r in reports)
    findings = any(r["breakerState"] == "trip" or any(
        s["storedState"] == "Invalid" or s["manifestState"] != "Missing" or s["additionalInvalidDates"]
        or s["missingDateCount"] for s in r["symbols"]) for r in reports)
    return dict(schemaVersion=1, complete=complete, roots=reports, errors=[]), (2 if not complete else int(findings))


def main(argv=None):
    try:
        result, code = run(argv)
    except KeyboardInterrupt:
        result, code = dict(schemaVersion=1, complete=False, roots=[], errors=["Cancelled"]), 130
    except Problem as exc:
        code = 2
        error = "SourceChanged" if str(exc) == "SourceChanged" else "InvalidInput"
        result = dict(schemaVersion=1, complete=False, roots=[], errors=[error])
    except (csv.Error, *READ_ERRORS):
        result, code = dict(schemaVersion=1, complete=False, roots=[], errors=["InvalidInput"]), 2
    print(json.dumps(result, ensure_ascii=True, separators=(",", ":")))
    return code


if __name__ == "__main__":
    sys.exit(main())
