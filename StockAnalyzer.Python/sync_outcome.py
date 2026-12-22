"""Invocation-owned terminal sync reports. Not progress, not durable market-data sidecars."""
import argparse
import json
import logging
import os
import tempfile
import re
from contextlib import contextmanager
from datetime import datetime
from pathlib import Path
from symbol_validator import validate_and_canonicalize_ticker, MAX_TICKER_LENGTH
from user_series_guard import is_user_series, read_registry_symbols, registry_path

SCHEMA = "stockanalyzer.daily-sync"
VERSION = 1
RECEIPT_VERSION = 2
INCOMPLETE = "AcquisitionIncomplete"
UNKNOWN = "Unknown"
FAILED_STATUS = frozenset(("RejectedInvalidVendorData", INCOMPLETE, UNKNOWN))
RESUME_KINDS = frozenset(("until", "workerLifetime", "unknown"))
REJECTION = "RejectedInvalidVendorData"
STATUSES = frozenset(("Published", "NoUpdate", REJECTION, "Protected", "MetadataOnly", "NothingToDo"))
REASONS = frozenset(("HighBelowLow", "HighBelowOpen", "HighBelowClose", "LowAboveOpen", "LowAboveClose",
                     "NegativeVolume", "NonPositivePrice", "NonFiniteOrMissing", "MalformedColumns", "NormalizationFailed"))
# JSON escaping worst case, status/keys/count and the finite rejection-code vocabulary; scales with actual targets.
REPORT_HEADER_BYTES = 256
REPORT_ENTRY_BYTES = 512 + 12 * MAX_TICKER_LENGTH + sum(len(r) + 3 for r in REASONS)
UTC_WIRE_SAMPLE = "2000-01-01T00:00:00Z"
# Match PythonSyncOutcome: v1 bound + one fixed resume object per target (or the shorter null).
V2_RESUME_BYTES = len(',"rateLimit":{"kind":"","notBeforeUtc":""}') + max(map(len, RESUME_KINDS)) + len(UTC_WIRE_SAMPLE)


def canonical_targets(raw):
    return list(dict.fromkeys(t for value in raw if (t := validate_and_canonicalize_ticker(value, True)) is not None))


def add_report_arguments(parser):
    parser.add_argument("--result-path")
    parser.add_argument("--invocation-id")
    parser.add_argument("--targets-path")
    parser.add_argument("--result-version", type=int, choices=(VERSION, RECEIPT_VERSION), default=VERSION, help=argparse.SUPPRESS)
    parser.add_argument("--stage-reservation", help=argparse.SUPPRESS)




STAGE_RESERVATION = "stage.pending"
STAGE_ACTIVE = "stage.active"
STAGE_COMPLETE = "stage.complete"
STAGE_PID = "stage.pid"
STAGE_CHILD_PID = "stage.child.pid"


def validate_stage_owner(parser, args, *, child=False):
    if args.stage_reservation is None:
        return
    if not args.result_path or not args.targets_path or not re.fullmatch(r"[0-9a-f]{32}", args.invocation_id or ""):
        parser.error("Invocation-owned stages require a correlated report and target snapshot")
    report_dir = Path(args.result_path).resolve().parent
    expected = (report_dir.parent if child else report_dir) / STAGE_RESERVATION
    if Path(args.stage_reservation).resolve() != expected:
        parser.error("Stage reservation is outside the caller-owned invocation")


@contextmanager
def claim_owned_stages(reservation):
    if reservation is None:
        yield
        return
    pending = Path(reservation)
    active = pending.with_name(STAGE_ACTIVE)
    # C# cannot mistake an unregistered child for a stopped one: PID precedes the atomic claim.
    with pending.with_name(STAGE_PID).open("x", encoding="ascii") as stream:
        stream.write(str(os.getpid()))
    pending.rename(active)
    try:
        yield
    finally:
        active.rename(pending.with_name(STAGE_COMPLETE))


def owned_stage_path(folder, invocation, kind):
    # Mirror PythonSyncOutcome.OwnedStagePaths. The GUID never comes from a terminal outcome.
    if not re.fullmatch(r"[0-9a-f]{32}", invocation or "") or kind not in ("daily", "range", "forced"):
        raise ValueError("Invalid sync stage owner or role")
    return os.path.join(folder, f".sa-sync-{invocation}-{kind}.tmp")


def market_roots(script_file):
    data = Path(os.path.abspath(script_file)).parent.parent / "Data"
    return os.environ.get("SA_DATA_ROOT", str(data / "Daily")), str(data / "Metadata")


def request_targets(ticker, config_loader, targets_path, result_path, invocation):
    """The internal artifact attests the existing request; it never supplies a different scope."""
    if bool(result_path) != bool(invocation):
        raise ValueError("Result path and invocation ID must be paired")
    if ticker is not None:
        raw = ticker.split(",")
        if any(validate_and_canonicalize_ticker(t, True) is None for t in raw):
            raise ValueError("Invalid explicit ticker in --ticker")
    else:
        raw = config_loader()
    targets = canonical_targets(raw)
    if targets_path:
        snapshot = Path(targets_path).resolve()
        result = Path(result_path).resolve() if result_path else None
        if not invocation or result is None or snapshot == result or snapshot.parent != result.parent:
            raise ValueError("Target snapshot must be distinct and belong to the requested invocation")
        if read_targets(targets_path) != targets:
            raise ValueError("Target snapshot does not match the explicit or configured request")
    return targets


def split_sync_targets(targets, daily_root, forced_metadata_root=None):
    """Check every actual write root, keeping existing prefix/registry fallback behavior."""
    if not targets:
        return [], []
    roots = [daily_root]
    if forced_metadata_root is not None:
        metadata_daily_sibling = os.path.join(forced_metadata_root, "..", "Daily")
        if daily_root is None or registry_path(metadata_daily_sibling) != registry_path(daily_root):
            roots.append(metadata_daily_sibling)
    protected_symbols = frozenset().union(*(read_registry_symbols(root) for root in roots))
    kept, protected = [], []
    for symbol in targets:
        (protected if is_user_series(symbol, protected_symbols) else kept).append(symbol)
    return kept, protected


def validate_forced_metadata_scope(ticker, kept):
    if ticker is None or len(kept) > 1:
        raise ValueError("--force-metadata requires a single explicit non-protected ticker")


def read_targets(path):
    with open(path, encoding="utf-8") as stream:
        targets = json.load(stream)
    if not isinstance(targets, list) or any(not isinstance(t, str) for t in targets) or canonical_targets(targets) != targets:
        raise ValueError("Invalid canonical target snapshot")
    return targets


def result_entry(symbol, status, invalid_count=0, reasons=None, *, version=VERSION, resume=None):
    entry = {"symbol": symbol, "status": status, "invalidCount": invalid_count, "reasons": reasons or []}
    if version == RECEIPT_VERSION:
        entry["rateLimit"] = None if resume is None else {"kind": resume[0], "notBeforeUtc": resume[1]}
    return entry


def _validate_rate_limit(value):
    if value is None:
        return
    if not isinstance(value, dict) or set(value) != {"kind", "notBeforeUtc"} or value["kind"] not in RESUME_KINDS:
        raise ValueError("Invalid rate-limit diagnostic")
    stamp = value["notBeforeUtc"]
    if value["kind"] == "until":
        if not isinstance(stamp, str) or not re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z", stamp):
            raise ValueError("Invalid not-before timestamp")
        datetime.fromisoformat(stamp)
    elif stamp is not None:
        raise ValueError("Only a proven finite observation may include a timestamp")


def report_exit_code(results):
    return 1 if any(r["status"] in FAILED_STATUS for r in results) else 0


def validate_report(document, invocation, targets, exit_code, version=VERSION):
    if version not in (VERSION, RECEIPT_VERSION):
        raise ValueError("Unsupported report version")
    if (not isinstance(document, dict) or set(document) != {"schema", "version", "invocation", "complete", "targets", "results"}
            or document["schema"] != SCHEMA or type(document["version"]) is not int or document["version"] != version
            or document["invocation"] != invocation or not invocation or document["complete"] is not True
            or document["targets"] != targets or canonical_targets(targets) != targets):
        raise ValueError("Invalid terminal sync envelope")
    results = document["results"]
    if not isinstance(results, list) or len(results) != len(targets):
        raise ValueError("Incomplete sync results")
    keys = {"symbol", "status", "invalidCount", "reasons"}
    allowed = STATUSES
    if version == RECEIPT_VERSION:
        keys.add("rateLimit")
        allowed = STATUSES | {INCOMPLETE, UNKNOWN}
    for target, result in zip(targets, results):
        if (not isinstance(result, dict) or set(result) != keys
                or result["symbol"] != target or result["status"] not in allowed
                or type(result["invalidCount"]) is not int or not 0 <= result["invalidCount"] <= 9223372036854775807
                or not isinstance(result["reasons"], list) or any(not isinstance(r, str) or r not in REASONS for r in result["reasons"])
                or len(set(result["reasons"])) != len(result["reasons"])):
            raise ValueError("Invalid per-symbol sync outcome")
        rejected = result["status"] == REJECTION
        if rejected != (result["invalidCount"] > 0) or rejected != bool(result["reasons"]):
            raise ValueError("Impossible rejection payload")
        if version == RECEIPT_VERSION:
            resume = result["rateLimit"]
            if resume is not None and result["status"] != INCOMPLETE:
                raise ValueError("Rate-limit diagnostics require confirmed incomplete acquisition")
            _validate_rate_limit(resume)
    if exit_code != report_exit_code(results):
        raise ValueError("Sync exit/result mismatch")
    return document


def _no_duplicate_keys(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("Duplicate JSON property")
        result[key] = value
    return result


def report_bound(target_count, version):
    return REPORT_HEADER_BYTES + target_count * (REPORT_ENTRY_BYTES + (V2_RESUME_BYTES if version == RECEIPT_VERSION else 0))


def read_report(path, invocation, targets, exit_code, version=VERSION):
    bound = report_bound(len(targets), version)
    with open(path, "rb") as stream:
        raw = stream.read(bound + 1)
    if len(raw) > bound:
        raise ValueError("Oversized sync result")
    return validate_report(json.loads(raw, object_pairs_hook=_no_duplicate_keys), invocation, targets, exit_code, version)


def write_report(path, invocation, targets, results, version=VERSION):
    document = {"schema": SCHEMA, "version": version, "invocation": invocation, "complete": True,
                "targets": targets, "results": results}
    validate_report(document, invocation, targets, report_exit_code(results), version)
    # The caller owns a fresh private directory. No path in a producer result controls publication.
    parent = Path(path).parent
    fd, stage = tempfile.mkstemp(prefix="report-", suffix=".tmp", dir=parent)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            json.dump(document, stream, ensure_ascii=True, separators=(",", ":"))
            if version == RECEIPT_VERSION and stream.tell() > report_bound(len(targets), version):
                raise ValueError("Oversized sync result")
        os.replace(stage, path)
    finally:
        try:
            os.remove(stage)
        except FileNotFoundError:
            pass


def load_config_tickers(config_path):
    if not os.path.exists(config_path):
        return ["^GSPC"]
    try:
        with open(config_path, 'r', encoding='utf-8-sig') as f:
            data = json.load(f)
    except (json.JSONDecodeError, OSError) as exc:
        logging.warning("Failed to read ticker config %s (%s); falling back to ['^GSPC'].", config_path, exc)
        return ["^GSPC"]
    if not isinstance(data, list):
        logging.warning("Ticker config %s does not contain a JSON array; falling back to ['^GSPC'].", config_path)
        return ["^GSPC"]
    return [item for item in data if isinstance(item, str) and item.strip()]
