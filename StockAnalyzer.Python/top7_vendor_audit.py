"""Offline Top7 vendor-admission audit. No network or data-root discovery.

Only the explicit mapped-frame interchange below is accepted; it is not an HTTP
body. Exclusive freeze copies its original bytes without reserializing them.
"""
import argparse
from collections import Counter
from contextlib import contextmanager, nullcontext
from datetime import date, datetime
from decimal import Decimal, InvalidOperation
from hashlib import sha256
import json
import logging
import math
import os
import subprocess
import tempfile
from types import SimpleNamespace
from pathlib import Path
import re
import struct
import sys
from time import monotonic

_STARTED_AT = monotonic()
from zoneinfo import ZoneInfo

import pandas as pd

from data_provider import BASE_COLUMNS, StockDataProvider, DailyVendorFetchStatus
from symbol_validator import validate_and_canonicalize_ticker, is_continuous_futures_format
from update_daily import (MAX_LOGGED_INVALID_BARS, InvalidVendorDataError, admit_vendor_frame,
                          normalize_vendor_frame, vendor_bar_violations, known_ohlc_invariants,
                          admit_split_resync_candidate)


class InputError(ValueError):
    """A missing/untrustworthy receipt cannot prove a comparison outcome."""


def require(ok, msg):
    if not ok:
        raise InputError(msg)


def scalar(v):
    # Bitwise IEEE representation distinguishes NaN, -0.0 and signed infinity.
    if v is pd.NaT:
        return ["nat"]
    if v is pd.NA:
        return ["na"]
    if v is None or type(v) in (bool, str, int):
        return v
    if type(v) is float:
        return ["f64", struct.pack(">d", v).hex()]
    if isinstance(v, pd.Timestamp):
        return ["ts", v.isoformat(), str(v.tz) if v.tz is not None else "", v.unit]
    if type(v) is datetime:
        return ["dt", v.isoformat(), getattr(v.tzinfo, "key", ""), v.fold]
    if type(v) is date:
        return ["day", v.isoformat()]
    if isinstance(v, Decimal):
        return ["dec", str(v)]
    raise InputError("unsupported raw scalar; cannot freeze losslessly")


def unscalar(v):
    if v is None or type(v) in (bool, str, int):
        return v
    require(isinstance(v, list) and v, "invalid typed cell")
    t = v[0]
    if v == ["nat"]:
        return pd.NaT
    if v == ["na"]:
        return pd.NA
    if t == "f64" and len(v) == 2:
        return struct.unpack(">d", bytes.fromhex(v[1]))[0]
    if t == "ts" and len(v) == 4:
        x = pd.Timestamp(v[1])
        return (x.tz_convert(v[2]) if v[2] else x).as_unit(v[3])
    if t == "dt" and len(v) == 4:
        x = datetime.fromisoformat(v[1])
        return (x.astimezone(ZoneInfo(v[2])) if v[2] else x).replace(fold=v[3])
    if t == "day" and len(v) == 2:
        return date.fromisoformat(v[1])
    if t == "dec" and len(v) == 2:
        return Decimal(v[1])
    raise InputError("unknown typed cell")


def encode_frame(frame):
    """Developer adapter for the first mapped, not yet cleaned provider frame."""
    require(all(type(c) is str for c in frame.columns), "unmapped columns")
    require(not isinstance(frame.index, pd.MultiIndex), "unsupported index")
    index_spec = (["range", frame.index.start, frame.index.stop, frame.index.step]
                  if type(frame.index) is pd.RangeIndex else [type(frame.index).__name__])
    require(index_spec[0] in ("range", "Index", "DatetimeIndex"), "unsupported index kind")
    return {"indexKind": index_spec, "columns": list(frame.columns), "types": [str(t) for t in frame.dtypes],
            "index": [frame.index.name, str(frame.index.dtype), [scalar(x) for x in frame.index.tolist()]],
            "rows": [[scalar(x) for x in row] for row in frame.itertuples(index=False, name=None)]}


def exact_tree(a, b):
    """JSON structural equality that never equates Boolean and integer cells."""
    if type(a) is not type(b):
        return False
    if isinstance(a, list):
        return len(a) == len(b) and all(exact_tree(x, y) for x, y in zip(a, b))
    if isinstance(a, dict):
        return a.keys() == b.keys() and all(exact_tree(v, b[k]) for k, v in a.items())
    return a == b


def decode_frame(encoded, tick=lambda: None):
    tick()
    cols, types, (name, itype, index), rows = (encoded[k] for k in ("columns", "types", "index", "rows"))
    require(isinstance(cols, list) and len(cols) == len(types) <= 64 and len(index) == len(rows)
            and all(isinstance(row, list) and len(row) == len(cols) for row in rows), "frame shape")
    def series(values, dtype):
        require(type(dtype) is str and re.fullmatch(
            r"object|str|string|bool|boolean|(?:float|u?int|Float|U?Int)(?:8|16|32|64)|datetime64\[(?:s|ms|us|ns)(?:, [a-zA-Z0-9/_+:.-]+)?\]", dtype), "unsupported dtype")
        return pd.Series([unscalar(x) for x in values], dtype=dtype)
    columns = []
    for j, t in enumerate(types):
        tick()
        columns.append(series([row[j] for row in rows], t))
    frame = pd.concat(columns, axis=1) if columns else pd.DataFrame(index=range(len(rows)))
    frame.columns = cols
    kind = encoded["indexKind"]
    if isinstance(kind, list) and len(kind) == 4 and kind[0] == "range":
        require(all(type(i) is int for i in kind[1:]) and kind[3] != 0
                and len(range(*kind[1:])) == len(index), "invalid range index")
        frame.index = pd.RangeIndex(*kind[1:], name=name)
    else:
        frame.index = pd.Index(series(index, itype), name=name)
    require(exact_tree(encode_frame(frame), encoded), "lossy typed frame")
    tick()
    return frame


def legacy(symbol, frame, oldest=None):
    """Call the actual production cleanup, writer conversion and normalized barrier, without I/O."""
    try:
        result = StockDataProvider.clean_mapped_daily(symbol, frame, vendor_write=True)
        if result.status is not DailyVendorFetchStatus.COMPLETE:
            if result.reason == "MalformedColumns":
                return "rejected", [result.reason], max(1, len(frame))
            return "incomplete", [result.reason], 0
        if oldest is not None:
            normalized = admit_split_resync_candidate(symbol, result.frame, oldest)
            if normalized.is_empty() or normalized["date"].min() > oldest:
                return "incomplete", ["SplitSpanUnavailable"], 0
        else:
            normalized = normalize_vendor_frame(symbol, result.frame)
            admit_vendor_frame(symbol, normalized)
        return "accepted", [], 0
    except InvalidVendorDataError as e:
        return "rejected", e.reasons, e.invalid_count
    except (ValueError, TypeError, OverflowError, ArithmeticError, RuntimeError) as e:
        # A cleaning exception is not a successful legacy admission.
        return "incomplete", [type(e).__name__], 0


def missing(v):
    return v is None or v is pd.NA or v is pd.NaT or (type(v) is float and math.isnan(v)) or (isinstance(v, Decimal) and v.is_nan())


def date_key(v):
    if missing(v) or (type(v) is float and not math.isfinite(v)) or (isinstance(v, Decimal) and not v.is_finite()):
        return None, "NonFiniteOrMissing"
    if not isinstance(v, (str, date, pd.Timestamp)):
        return None, "NormalizationFailed"
    try:
        ts = pd.Timestamp(v)
        if pd.isna(ts):
            return None, "NormalizationFailed"
        return ts.date().isoformat(), None
    except (ValueError, OverflowError, TypeError):
        return None, "NormalizationFailed"


def decimal_number(v):
    if missing(v):
        return None, "NonFiniteOrMissing"
    try:
        if type(v) is bool:
            raise ValueError()
        # Avoid rounding raw signed/subnormal values before testing the boundary.
        n = Decimal.from_float(v) if type(v) is float else Decimal(str(v))
        if not n.is_finite():
            return None, "NonFiniteOrMissing"
        return n, None
    except (TypeError, ValueError, InvalidOperation):
        return None, "NormalizationFailed"


def inspect_raw(symbol, frame, tick):
    bad, suffix, categories = [], 0, Counter()
    structure = any(list(frame.columns).count(k) != 1 for k in BASE_COLUMNS)
    if structure:
        return dict(rows=len(frame), badRows=0, structuralEvents=1, ipcInvalidCount=max(1, len(frame)),
                    reasonCounts={"MalformedColumns": 1}, reasons=["MalformedColumns"], samples=[],
                    firstBadDate=None, lastBadDate=None, categories={}, trailingBlank=0)
    for ordinal, (d, *values) in enumerate(frame[list(BASE_COLUMNS)].itertuples(index=False, name=None)):
        tick()
        day, error = date_key(d)
        codes = [error] if error else []
        numbers = {}
        all_missing = all(missing(v) for v in values)
        suffix = suffix + 1 if all_missing else 0
        for col, val in zip(BASE_COLUMNS[1:], values):
            n, issue = decimal_number(val)
            if issue and issue not in codes:
                codes.append(issue)
            numbers[col] = n
        if all(n is not None for n in numbers.values()):
            codes.extend(code for code, _ in vendor_bar_violations(symbol, numbers))
        else:
            codes.extend(code for code, _ in known_ohlc_invariants(numbers)
                         if code != "NonPositivePrice" or not is_continuous_futures_format(symbol))
        if codes:
            category = ("blank" if all_missing else "partialMissing" if any(missing(v) for v in values)
                        else "dateOnly" if error and codes == [error] and all(v is not None for v in numbers.values())
                        else "other")
            categories[category] += 1
            bad.append((day, ordinal, codes))
    tick()
    bad.sort(key=lambda item: (item[0] is None, item[0] or "", item[1]))
    tick()
    counts = Counter(code for _, _, codes in bad for code in codes)
    dated = [day for day, _, _ in bad if day is not None]
    categories["interiorBlank"] = categories.pop("blank", 0) - suffix
    return dict(rows=len(frame), badRows=len(bad), structuralEvents=0, ipcInvalidCount=len(bad),
                reasonCounts=dict(counts), reasons=list(counts),
                samples=[{"ordinal": i, "date": d, "reasons": c} for d,i,c in bad[:MAX_LOGGED_INVALID_BARS]],
                firstBadDate=dated[0] if dated else None, lastBadDate=dated[-1] if dated else None,
                categories=dict(categories), trailingBlank=suffix)


def compare_candidate(symbol, encoded, tick, oldest=None):
    frame = decode_frame(encoded, tick)
    raw = inspect_raw(symbol, frame, tick)
    if raw["structuralEvents"] and frame.columns.has_duplicates:
        old = ("incomplete", ["AmbiguousMappedColumns"], 0)
    else:
        old = legacy(symbol, frame.copy(), oldest)
    tick()
    rejected = raw["badRows"] or raw["structuralEvents"]
    new = ("rejected", raw["reasons"], raw["ipcInvalidCount"]) if rejected else old
    suffix = raw["trailingBlank"]
    hypothetical = None
    if suffix:
        prefix = frame.iloc[:-suffix]
        if len(prefix):
            prefix_raw = inspect_raw(symbol, prefix, tick)
            hypothetical = (not prefix_raw["badRows"] and not prefix_raw["structuralEvents"]
                            and legacy(symbol, prefix.copy(), oldest)[0] == "accepted")
        else:
            hypothetical = False  # An empty slice is not evidence of a clean transport empty.
    tick()
    return {"candidateStage":"split-replacement" if oldest is not None else "incremental",
            "storedOldestDate":oldest.isoformat() if oldest is not None else None,
            "old": old[0], "new": new[0], "oldReasons": old[1], "newReasons": new[1],
            "oldIpcInvalidCount": old[2], "newIpcInvalidCount": new[2],
            "bothAcceptIgnoringSuffix": hypothetical, **raw}


def unique_json(pairs):
    result = {}
    for k, v in pairs:
        require(k not in result, "duplicate receipt key")
        result[k] = v
    return result


def symbol_set(names):
    require(isinstance(names, list), "symbol list missing")
    normalized = [validate_and_canonicalize_ticker(s, True) for s in names]
    require(all(normalized), "invalid symbol")
    return set(normalized)


def audit(doc, capture_id, max_requests, tick, *, freeze_only=False):
    def candidate(symbol, att):
        stage = att.get("candidateStage")
        require(stage in ("incremental", "split-replacement"), "missing candidate stage")
        oldest = None
        if stage == "split-replacement":
            oldest = date.fromisoformat(att["storedOldestDate"])
            require(oldest.isoformat() == att["storedOldestDate"], "noncanonical stored boundary")
        else:
            require("storedOldestDate" not in att, "unexpected split boundary")
        if freeze_only:
            decode_frame(att["frame"], tick)  # Verify the typed snapshot before any policy runs.
            return {}
        return compare_candidate(symbol, att["frame"], tick, oldest)

    require(type(capture_id) is str and re.fullmatch(r"[a-zA-Z0-9_-]{1,80}", capture_id), "invalid capture ID")
    require(doc["schema"] == "top7.vendor.mapped/1" and doc["captureId"] == capture_id,
            "stale or unsupported capture")
    require(doc["autoAdjust"] is False and doc["basis"] == "unadjusted-ohlcv", "unknown price basis")
    require(all(type(doc[k]) is str and doc[k].strip() for k in
                ("source", "sourceVersion", "runtime", "timezone", "start", "end", "interval", "acquiredAt")), "missing provenance")
    require(date.fromisoformat(doc["start"]) <= date.fromisoformat(doc["end"])
            and datetime.fromisoformat(doc["acquiredAt"]).utcoffset() is not None
            and doc["interval"] == "1d", "invalid acquisition window")
    ZoneInfo(doc["timezone"])
    require(doc["kind"] in ("synthetic", "authorized-isolated-capture"), "unidentified capture type")
    tick()
    requested, required, registered = (symbol_set(doc[k]) for k in ("requested","required","registered"))
    require(required <= requested and len(doc["requested"]) <= max_requests
            and len(doc["attempts"]) <= max_requests and isinstance(doc["attempts"], list), "request bounds")
    details, seen, unusable = {}, set(), {}
    groups = {k: set() for k in ("nonempty","empty","failure","unknown")}
    for att in doc["attempts"]:
        tick()
        s = validate_and_canonicalize_ticker(att["symbol"], True)
        require(s in requested and s not in seen, "duplicate or unexpected attempt")
        seen.add(s)
        state = att["status"]
        require(state in groups, "attempt status")
        if state == "nonempty":
            if not att["frame"]["rows"]:
                # An empty malformed response is never a successful nonempty acquisition.
                state = "unknown"
                unusable[s] = "UnprovedAcquisition"
                if not all(c in att["frame"]["columns"] for c in BASE_COLUMNS):
                    details[s] = candidate(s, att)
            else:
                details[s] = candidate(s, att)
        elif state == "empty":
            f = decode_frame(att["frame"], tick)
            if (len(f) == 0 and not f.columns.has_duplicates and set(BASE_COLUMNS) <= set(f.columns)
                    and att.get("cleanTransport") is True):
                details[s] = {"old":"empty", "new":"empty"}
            else:
                state = "unknown"
                unusable[s] = "UnprovedEmpty"
        else:
            require("frame" not in att and type(att.get("reason")) is str and att["reason"], "unverified transport status")
            unusable[s] = att["reason"] if att["reason"] in ("Timeout","RateLimit","ProviderOutcomeUncertain") else state
        groups[state].add(s)
    groups["unknown"].update(requested - seen)
    require(set.union(*groups.values()) == requested and sum(map(len, groups.values())) == len(requested), "coverage")
    if freeze_only:
        return {"requestCount":len(doc["requested"]), "receiptCount":len(seen)}
    comparable = (groups["nonempty"] | groups["empty"]) - {s for s,r in details.items() if "incomplete" in (r["old"], r["new"])}
    changed = {s for s,r in details.items() if r["old"] != r["new"]}
    incr = {s for s in changed if details[s]["old"] == "accepted" and details[s]["new"] == "rejected"}
    blocked = {s for s in required if details.get(s,{}).get("new") == "rejected"}
    incomparable = {s for s,r in details.items() if "incomplete" in (r["old"],r["new"])}
    q = symbol_set(doc["storedQuarantine"]) if "storedQuarantine" in doc else None
    prior = symbol_set(doc["previousAdditionalRejected"]) if "previousAdditionalRejected" in doc else None
    now = {s for s,r in details.items() if r["new"] == "rejected"}
    row_counts, categories, totals = Counter(), Counter(), Counter()
    for r in details.values():
        row_counts.update(r.get("reasonCounts", {}))
        categories.update(r.get("categories", {}))
        for key in ("badRows", "structuralEvents", "trailingBlank", "newIpcInvalidCount"):
            totals[key] += r.get(key, 0)
    verdict = ("FAIL" if blocked else "UNKNOWN" if not requested or groups["failure"] or groups["unknown"] or incr or incomparable else "PASS")
    return {"captureId":capture_id, "kind":doc["kind"], "comparisonVerdict":verdict, "activation":"HOLD",
            "requestCount":len(doc["requested"]), "requested":sorted(requested), "required":sorted(required),
            "registered":sorted(registered),
            "totals":dict(totals), "reasonCounts":dict(row_counts), "categories":dict(categories),
            "bothAcceptIgnoringSuffix":sorted(s for s,r in details.items() if r.get("bothAcceptIgnoringSuffix")),
            "coverage":{k:sorted(v) for k,v in groups.items()},
            "receiptCount":len(seen), "requestedDistinctCount":len(requested), "comparableCount":len(comparable),
            "uncompared":sorted(requested-comparable), "transportReasons":unusable, "changed":sorted(changed),
            "additionalRejected":sorted(incr),"blockedRequired":sorted(blocked),
            "storedQuarantine":None if q is None else sorted(q), "overlap":None if q is None else sorted(now&q),
            "onlyQuarantined":None if q is None else sorted(q-now), "onlyCandidateRejected":None if q is None else sorted(now-q),
            "historicalStatus":"UNKNOWN" if prior is None else "compared",
            "historicalDelta":None if prior is None else {"added":sorted(incr-prior),"removed":sorted(prior-incr)},
            "details":details}


@contextmanager
def quiet_provider():
    # The provider's routine warning text can include raw values; share only the bounded audit report.
    level = logging.root.manager.disable
    logging.disable(logging.CRITICAL)
    try:
        yield
    finally:
        logging.disable(level)


IO_CHUNK_BYTES = 64 * 1024


def fail(reason):
    print(json.dumps({"comparisonVerdict":"UNKNOWN", "activation":"HOLD", "reason":reason}))
    return 2


def worker(args, tick, stream):
    """Child only. No final path publication, no vendor call, no workspace discovery."""
    require(args.input.is_file() and args.input.stat().st_size <= args.max_bytes,
            "input budget exceeded or not a file")
    data = bytearray()
    with args.input.open("rb") as f:
        while True:
            tick()
            block = f.read(min(IO_CHUNK_BYTES, args.max_bytes - len(data) + 1))
            if not block:
                break
            require(len(data) + len(block) <= args.max_bytes, "input changed or over budget")
            data.extend(block)
    digest = sha256(data).hexdigest()
    tick()
    require(digest == args.sha256.lower(), "capture fingerprint mismatch")
    def parse_pairs(pairs):
        tick()
        return unique_json(pairs)
    doc = json.loads(data, object_pairs_hook=parse_pairs, parse_constant=lambda _:require(False,"untyped nonfinite"))
    tick()
    with quiet_provider():
        result = audit(doc, args.capture_id, args.max_requests, tick, freeze_only=args.mode=="freeze")
    tick()
    short = {"captureId":args.capture_id, "sha256":digest, "mode":args.mode, "bytes":len(data),
             "requestCount":result["requestCount"], "receiptCount":result["receiptCount"], "activation":"HOLD"}
    if args.mode == "compare":
        short.update(comparableCount=result["comparableCount"], comparisonVerdict=result["comparisonVerdict"],
                     additionalRejectedCount=len(result["additionalRejected"]))
    content = data if args.mode == "freeze" else json.dumps({**result,"sha256":digest},ensure_ascii=True,allow_nan=False).encode()
    require(len(content) <= args.max_bytes, "output byte budget exceeded")
    tick()
    if stream is not None:
        require(os.fstat(stream.fileno()).st_size == 0, "stage not empty")
        for i in range(0, len(content), IO_CHUNK_BYTES):
            tick()
            stream.write(content[i:i+IO_CHUNK_BYTES])
        stream.flush()
        os.fsync(stream.fileno())
    tick()
    print(json.dumps(short, ensure_ascii=True), flush=True)
    return 0



def _worker_entry():
    """Private trusted IPC bootstrap, no CLI route and no output path."""
    try:
        # The parent sends only configuration and an actual inherited OS handle.
        wire = sys.stdin.buffer.read(IO_CHUNK_BYTES + 1)
        require(len(wire) <= IO_CHUNK_BYTES, "worker configuration too large")
        config = json.loads(wire)
        handle = config.pop("stageHandle")
        args = SimpleNamespace(**config)
        args.input = Path(args.input)
        def tick():
            require(monotonic() - _STARTED_AT < args.max_seconds, "elapsed budget exceeded")
        stream = None
        if handle is not None:
            if os.name == "nt":
                import msvcrt
                handle = msvcrt.open_osfhandle(handle, os.O_BINARY | os.O_WRONLY)
            stream = os.fdopen(handle, "wb", closefd=True)
        with stream if stream is not None else nullcontext():
            return worker(args, tick, stream)
    except (OSError,ValueError,TypeError,KeyError,IndexError,struct.error,OverflowError,ArithmeticError) as exc:
        return fail(str(exc) if type(exc) is InputError else type(exc).__name__)


def _run_supervised(args, fd, remaining):
    """Launch only a supervised child; transfer capability, never a stage filename."""
    options = {}
    handle = None
    restore_inheritable = None
    if fd is not None:
        if os.name == "nt":
            import msvcrt
            handle = msvcrt.get_osfhandle(fd)
            restore_inheritable = os.get_handle_inheritable(handle)
            os.set_handle_inheritable(handle, True)
            startup = subprocess.STARTUPINFO()
            startup.lpAttributeList = {"handle_list": [handle]}
            options["startupinfo"] = startup
        else:
            handle = fd
            options["pass_fds"] = (fd,)
    try:
        internal = {"mode":args.mode,"input":str(args.input),"capture_id":args.capture_id,
                    "sha256":args.sha256,"max_bytes":args.max_bytes,"max_requests":args.max_requests,
                    "max_seconds":args.max_seconds,"stageHandle":handle}
        wire = json.dumps(internal, ensure_ascii=True).encode()
        require(len(wire) <= IO_CHUNK_BYTES, "worker configuration too large")
        command = [sys.executable, "-B", "-c",
                   "import sys;sys.path.insert(0,sys.argv[1]);from top7_vendor_audit import _worker_entry;sys.exit(_worker_entry())",
                   str(Path(__file__).resolve().parent)]
        return subprocess.run(command, input=wire, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                              timeout=remaining(), check=False, close_fds=True,
                              env={**os.environ,"PYTHONDONTWRITEBYTECODE":"1"}, **options)
    finally:
        if restore_inheritable is not None:
            os.set_handle_inheritable(handle, restore_inheritable)

def publish_new(stage, destination, tick):
    # Namespace publication only after the supervised child has completed and synced
    # the entire stage. Windows rename fails on a preexisting destination. POSIX link
    # provides equivalent atomic no-overwrite semantics within the same directory.
    original = stage.stat()
    tick()
    if os.name == "nt":
        os.rename(stage, destination)
    else:
        os.link(stage, destination)
    try:
        tick()
    except InputError:
        # Roll back only this invocation's known file, never someone else's.
        now = destination.stat()
        if (original.st_dev, original.st_ino) == (now.st_dev, now.st_ino):
            destination.unlink()
        raise


def main(argv=None):
    start = _STARTED_AT if argv is None else monotonic()
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("mode", choices=("freeze","compare"))
    p.add_argument("--input", required=True, type=Path)
    p.add_argument("--output", type=Path, help="exclusive new private file; compare defaults to compact stdout")
    p.add_argument("--capture-id", required=True)
    p.add_argument("--sha256", required=True, help="independently supplied digest of the exact input bytes")
    for key in ("max-bytes", "max-requests", "max-seconds"):
        p.add_argument("--"+key, type=int, required=True)
    args = p.parse_args(argv)
    def remaining():
        value = args.max_seconds - (monotonic() - start)
        require(value > 0, "elapsed budget exceeded")
        return value
    stage = None
    stage_identity = None
    fd = None
    try:
        require(min(args.max_bytes,args.max_requests,args.max_seconds)>0, "invalid budget")
        require(args.output or args.mode=="compare", "freeze needs explicit destination")
        # No private CLI mode, no path or claimed inode passed to a writer.
        # Parent alone exclusively opens a stage, and supervises a child that can
        # only write the actual inherited handle. The child cannot publish it.
        if args.output:
            require(not args.output.exists(), "output already exists")
            remaining()
            fd, name = tempfile.mkstemp(prefix=f".{args.output.name}.", suffix=".tmp", dir=args.output.parent)
            stage = Path(name)
            st = os.fstat(fd)
            stage_identity = (st.st_dev, st.st_ino)
        try:
            proc = _run_supervised(args, fd, remaining)
        finally:
            if fd is not None:
                os.close(fd)
                fd = None
        remaining()
        require(proc.returncode in (0, 2) and len(proc.stdout) <= IO_CHUNK_BYTES, "worker failed")
        short = json.loads(proc.stdout)
        if proc.returncode == 2:
            print(json.dumps(short, ensure_ascii=True))
            return 2
        if stage is not None:
            st = stage.stat()
            require((st.st_dev, st.st_ino) == stage_identity and stage.is_file()
                    and 0 < st.st_size <= args.max_bytes, "missing, replaced or oversized stage")
            publish_new(stage, args.output, remaining)
        else:
            remaining()
        print(json.dumps(short, ensure_ascii=True))
        return 0
    except subprocess.TimeoutExpired:
        return fail("elapsed budget exceeded")
    except (OSError,ValueError,TypeError,KeyError,IndexError,struct.error,OverflowError,ArithmeticError) as exc:
        # Never print raw values, proprietary paths or copies of bad rows.
        return fail(str(exc) if type(exc) is InputError else type(exc).__name__)
    finally:
        if fd is not None:
            os.close(fd)
        if stage is not None:
            try:
                st = stage.stat()
                if (st.st_dev, st.st_ino) == stage_identity:
                    stage.unlink()  # Invocation-owned exclusive sibling only.
            except FileNotFoundError:
                pass


if __name__ == "__main__":
    sys.exit(main())
