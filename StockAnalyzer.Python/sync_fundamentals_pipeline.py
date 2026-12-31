"""Offline incremental fundamentals pipeline (Proposal D-05, zero network I/O).

Detects delta EDINET manifest entries, changed SEC companyfacts files, and changed Path A JSONL inputs
against Data/Fundamentals/_state/ingested_docs.json, executes extraction into temporary storage, bundles all
new/updated facts into a single import_fundamentals.run_import call under a strictly ordered two-level OS lock
(_state/.pipeline.lock outer -> .writer.lock inner), preserves fail-safe per-symbol state on partial failures,
and writes consolidated reports.
"""

from __future__ import annotations

import argparse
from contextlib import ExitStack, contextmanager, nullcontext
from dataclasses import dataclass, field
import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import tempfile
from typing import Sequence

_SCRIPT_DIR = str(Path(__file__).resolve().parent)
if _SCRIPT_DIR not in sys.path:
    sys.path.insert(0, _SCRIPT_DIR)

import extract_fundamentals  # noqa: E402
from fundamentals_store import (  # noqa: E402
    DEFAULT_DATA_ROOT,
    SCHEMA_VERSION,
    WriterLockError,
    acquire_pipeline_lock,
    atomic_write_json,
    get_reports_dir,
    get_state_dir,
    load_item_definitions,
)
import import_fundamentals  # noqa: E402
from symbol_validator import validate_and_canonicalize_ticker  # noqa: E402

STATE_FILE_NAME = "ingested_docs.json"
EXIT_PIPELINE_FAILURE = 4
_HASH_CHUNK_BYTES = 65536
_EDGAR_CIK_FILENAME_RE = re.compile(r"^CIK(\d{1,10})(?:_|\.)", re.ASCII | re.IGNORECASE)


class StateReadError(ValueError):
    """Raised when _state/ingested_docs.json is corrupt or violates contract schema."""


def _utc_iso_now() -> datetime.datetime:
    return datetime.datetime.now(datetime.timezone.utc).replace(microsecond=0)


def _format_utc_iso(ts: datetime.datetime) -> str:
    return ts.strftime("%Y-%m-%dT%H:%M:%SZ")


def _emit_progress(percent: int, enabled: bool) -> None:
    if enabled:
        print(f"PROGRESS:{percent}", flush=True)


def _empty_state() -> dict:
    return {
        "schemaVersion": SCHEMA_VERSION,
        "edinetDocs": {},
        "edgarFiles": {},
        "jsonlFiles": {},
    }


def _load_state(state_path: Path) -> dict:
    if not state_path.exists():
        return _empty_state()
    try:
        raw_bytes = state_path.read_bytes()
    except OSError as exc:
        raise StateReadError(f"Failed to read state file {state_path}: {exc}") from exc
    if raw_bytes.startswith(b"\xef\xbb\xbf"):
        raise StateReadError(f"UTF-8 BOM is not permitted in state file: {state_path}")
    try:
        payload = json.loads(raw_bytes.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise StateReadError(f"Corrupt JSON in state file {state_path}: {exc}") from exc
    if not isinstance(payload, dict):
        raise StateReadError(f"State file root must be a JSON object: {state_path}")
    if payload.get("schemaVersion") != SCHEMA_VERSION or isinstance(payload.get("schemaVersion"), bool):
        raise StateReadError(f"Unsupported state schemaVersion in {state_path}: {payload.get('schemaVersion')!r}")
    for key in ("edinetDocs", "edgarFiles", "jsonlFiles"):
        if not isinstance(payload.get(key), dict):
            raise StateReadError(f"State field {key!r} must be an object in {state_path}")
    return {
        "schemaVersion": SCHEMA_VERSION,
        "edinetDocs": dict(payload["edinetDocs"]),
        "edgarFiles": dict(payload["edgarFiles"]),
        "jsonlFiles": dict(payload["jsonlFiles"]),
    }


def _normalize_path_key(path: Path) -> str:
    return os.path.normcase(os.path.abspath(str(path)))


def _hash_and_scan_jsonl(path: Path) -> tuple[int, str, set[str]]:
    raw_bytes = path.read_bytes()
    if raw_bytes.startswith(b"\xef\xbb\xbf"):
        raise ValueError(f"UTF-8 BOM is not permitted in JSONL input: {path}")
    size_bytes = len(raw_bytes)
    hasher = hashlib.sha256()
    for offset in range(0, size_bytes, _HASH_CHUNK_BYTES):
        hasher.update(raw_bytes[offset : offset + _HASH_CHUNK_BYTES])
    digest = hasher.hexdigest()

    symbols: set[str] = set()
    for line in raw_bytes.decode("utf-8").splitlines():
        if not line.strip():
            continue
        try:
            obj = json.loads(line)
        except json.JSONDecodeError:
            continue
        if isinstance(obj, dict) and isinstance(obj.get("symbol"), str):
            canon = validate_and_canonicalize_ticker(obj["symbol"], auto_suffix_japanese_code=True)
            if canon is not None and canon == obj["symbol"]:
                symbols.add(canon)
    return size_bytes, digest, symbols


def _prepare_edinet_delta_manifest(
    manifest_path: Path,
    delta_manifest_path: Path,
    edinet_docs_state: dict,
    current_mapping_version: int,
    ticker_filter: set[str] | None,
    force_reextract: bool,
) -> tuple[int, int, int, bool]:
    """Filter EDINET manifest lines into delta_manifest_path with resolved ZIP paths.

    Returns (total_eligible, skipped_count, processed_count, has_lines_to_extract).
    """
    raw_bytes = manifest_path.read_bytes()
    if raw_bytes.startswith(b"\xef\xbb\xbf"):
        raise ValueError(f"UTF-8 BOM is not permitted in manifest: {manifest_path}")
    lines = raw_bytes.decode("utf-8").splitlines()

    total = 0
    skipped = 0
    delta_lines: list[str] = []

    for raw_line in lines:
        try:
            entry = json.loads(raw_line)
        except json.JSONDecodeError:
            total += 1
            delta_lines.append(raw_line)
            continue

        if not isinstance(entry, dict):
            total += 1
            delta_lines.append(raw_line)
            continue

        raw_symbol = entry.get("symbol")
        canon_sym = (
            validate_and_canonicalize_ticker(raw_symbol, auto_suffix_japanese_code=True)
            if isinstance(raw_symbol, str)
            else None
        )
        if ticker_filter is not None and canon_sym is not None and canon_sym == raw_symbol and canon_sym not in ticker_filter:
            continue

        total += 1
        doc_id = entry.get("docId")
        prev = edinet_docs_state.get(doc_id) if isinstance(doc_id, str) and doc_id.strip() else None
        # EDINET checkpoints identify accepted documents/versions, not ZIP bytes or stats.
        # A higher recorded integer version also skips after a mapping downgrade.
        # Keep the bool exclusion: EDGAR below deliberately uses different equality.
        if (
            not force_reextract
            and isinstance(prev, dict)
            and isinstance(prev.get("mappingVersion"), int)
            and not isinstance(prev.get("mappingVersion"), bool)
            and prev["mappingVersion"] >= current_mapping_version
        ):
            skipped += 1
            continue

        raw_path = entry.get("path")
        if isinstance(raw_path, str) and raw_path.strip() and not os.path.isabs(raw_path):
            entry = dict(entry)
            entry["path"] = str((manifest_path.parent / raw_path).resolve())
            delta_lines.append(json.dumps(entry, ensure_ascii=False))
        else:
            delta_lines.append(raw_line)

    if delta_lines:
        delta_manifest_path.write_text("\n".join(delta_lines) + "\n", encoding="utf-8")

    return total, skipped, len(delta_lines), bool(delta_lines)


def _unique_report_path(reports_dir: Path, utc_ts: datetime.datetime) -> Path:
    stem = f"pipeline-{utc_ts.strftime('%Y%m%dT%H%M%SZ')}"
    candidate = reports_dir / f"{stem}.json"
    if not candidate.exists():
        return candidate
    seq = 1
    while True:
        candidate = reports_dir / f"{stem}-{seq}.json"
        if not candidate.exists():
            return candidate
        seq += 1


@dataclass
class _PipelineRun:
    started_at: datetime.datetime
    stage: str = "initial_progress"
    state_write: str = "not_started"
    report_write: str = "not_started"
    primary: tuple[str, str, datetime.datetime] | None = None
    failure: dict = field(default_factory=dict)

    @contextmanager
    def workspace(self):
        # ExitStack normally propagates a cleanup-only failure. On all other exits,
        # finish cleanup here so its error cannot replace the active exception or return.
        with ExitStack() as stack:
            folder = stack.enter_context(tempfile.TemporaryDirectory(prefix="sa_fund_pipeline_"))
            try:
                yield folder
            except Exception as primary:
                self.primary = (self.stage, type(primary).__name__, _utc_iso_now())
                raise
            finally:
                if self.stage != "cleanup":
                    try:
                        stack.close()
                    except Exception as secondary:
                        _note_secondary(secondary)


def _note_secondary(error: Exception) -> None:
    try:
        print(type(error).__name__, file=sys.stderr)
    except Exception:
        pass  # Diagnostic output must not replace the primary outcome.


@contextmanager
def _record_pipeline_failure(reports_dir: Path, dry_run: bool):
    run = _PipelineRun(_utc_iso_now())
    try:
        yield run
    except WriterLockError:
        raise
    except Exception as primary:
        stage, error_type, failed_at = run.primary or (run.stage, type(primary).__name__, _utc_iso_now())
        run.failure = {
            "schemaVersion": SCHEMA_VERSION,
            "status": "failed",
            "startedAt": _format_utc_iso(run.started_at),
            "completedAt": _format_utc_iso(failed_at),
            "dryRun": dry_run,
            "stage": stage,
            "errorType": error_type,
            "stateWrite": run.state_write,
            "reportWrite": run.report_write,
            "failureReportSaved": not dry_run,
        }
        if not dry_run:
            try:
                atomic_write_json(_unique_report_path(reports_dir, failed_at), run.failure)
            except Exception as secondary:
                run.failure["failureReportSaved"] = False
                _note_secondary(secondary)


def run_pipeline(
    *,
    edinet_manifest: str | Path | None = None,
    edgar_dir: str | Path | None = None,
    edgar_tickers: str | Path | None = None,
    jsonl_inputs: Sequence[str | Path] | None = None,
    jsonl_dir: str | Path | None = None,
    tickers: Sequence[str] | None = None,
    data_root: str | Path = DEFAULT_DATA_ROOT,
    force_reextract: bool = False,
    dry_run: bool = False,
    emit_progress: bool = True,
) -> tuple[int, dict]:
    """Execute offline incremental fundamentals extraction & import. Returns (exit_code, report_dict)."""
    jsonl_list = [Path(p) for p in (jsonl_inputs or ())]
    jsonl_dir_path = Path(jsonl_dir) if jsonl_dir is not None else None

    if edinet_manifest is None and edgar_dir is None and not jsonl_list and jsonl_dir_path is None:
        return import_fundamentals.EXIT_USAGE_OR_INPUT, {
            "error": "At least one of --edinet-manifest, --edgar-dir, --jsonl-input, or --jsonl-dir is required."
        }
    if (edgar_dir is None) != (edgar_tickers is None):
        return import_fundamentals.EXIT_USAGE_OR_INPUT, {
            "error": "--edgar-dir and --edgar-tickers must be provided together."
        }

    if tickers is not None and (jsonl_list or jsonl_dir_path is not None):
        return import_fundamentals.EXIT_USAGE_OR_INPUT, {
            "error": "--ticker filters Path B EDINET/EDGAR sources only and cannot be combined with --jsonl-input or --jsonl-dir."
        }

    ticker_filter: set[str] | None = None
    if tickers is not None:
        ticker_filter = set()
        for raw_t in tickers:
            canon = validate_and_canonicalize_ticker(raw_t, auto_suffix_japanese_code=True)
            if canon is None:
                return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": f"Invalid ticker in --ticker: {raw_t!r}"}
            ticker_filter.add(canon)

    manifest_path: Path | None = None
    if edinet_manifest is not None:
        manifest_path = Path(edinet_manifest)
        if not manifest_path.exists() or not manifest_path.is_file():
            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": f"EDINET manifest not found: {manifest_path}"}

    edgar_dir_path: Path | None = None
    edgar_tickers_path: Path | None = None
    if edgar_dir is not None and edgar_tickers is not None:
        edgar_dir_path = Path(edgar_dir)
        edgar_tickers_path = Path(edgar_tickers)
        if not edgar_dir_path.exists() or not edgar_dir_path.is_dir():
            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": f"EDGAR directory not found: {edgar_dir_path}"}
        if not edgar_tickers_path.exists() or not edgar_tickers_path.is_file():
            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": f"EDGAR tickers file not found: {edgar_tickers_path}"}

    resolved_jsonl_inputs: list[Path] = []
    seen_jsonl_keys: set[str] = set()
    for jp in jsonl_list:
        if not jp.exists() or not jp.is_file():
            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": f"JSONL input not found: {jp}"}
        nk = _normalize_path_key(jp)
        if nk not in seen_jsonl_keys:
            seen_jsonl_keys.add(nk)
            resolved_jsonl_inputs.append(jp)

    if jsonl_dir_path is not None:
        if not jsonl_dir_path.exists() or not jsonl_dir_path.is_dir():
            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": f"JSONL directory not found: {jsonl_dir_path}"}
        for jp in sorted((p for p in jsonl_dir_path.iterdir() if p.is_file() and p.name.lower().endswith(".jsonl")), key=lambda p: p.name):
            nk = _normalize_path_key(jp)
            if nk not in seen_jsonl_keys:
                seen_jsonl_keys.add(nk)
                resolved_jsonl_inputs.append(jp)

    state_dir = get_state_dir(data_root)
    state_path = state_dir / STATE_FILE_NAME
    reports_dir = get_reports_dir(data_root)

    lock_cm = nullcontext() if dry_run else acquire_pipeline_lock(state_dir)
    try:
        with lock_cm, _record_pipeline_failure(reports_dir, dry_run) as run:
            _emit_progress(0, emit_progress)

            run.stage = "state_read"
            try:
                state = _load_state(state_path)
            except StateReadError as exc:
                return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": str(exc)}

            run.stage = "definitions"
            items = load_item_definitions()
            mapping_version, mapping = extract_fundamentals.load_mapping()

            extracted_facts: list[dict] = []
            edinet_docs_reports: list[dict] = []
            edgar_docs_reports: list[dict] = []
            unmapped_all: set[str] = set()
            doc_filed_dates: dict[str, str] = {}

            edinet_stats = {
                "documentsTotal": 0,
                "documentsSkipped": 0,
                "documentsProcessed": 0,
                "documentsAccepted": 0,
                "documentsRejected": 0,
            }
            edgar_stats = {
                "filesTotal": 0,
                "filesSkipped": 0,
                "filesProcessed": 0,
                "documentsAccepted": 0,
                "documentsRejected": 0,
            }
            jsonl_stats = {
                "filesTotal": len(resolved_jsonl_inputs),
                "filesSkipped": 0,
                "filesProcessed": 0,
            }

            run.stage = "temp_create"
            with run.workspace() as tmp_dir_str:
                tmp_dir = Path(tmp_dir_str)

                # 1. EDINET delta extraction
                if manifest_path is not None:
                    run.stage = "edinet"
                    delta_manifest_path = tmp_dir / "edinet_delta_manifest.jsonl"
                    try:
                        total_e, skipped_e, processed_e, has_e = _prepare_edinet_delta_manifest(
                            manifest_path,
                            delta_manifest_path,
                            state["edinetDocs"],
                            mapping_version,
                            ticker_filter,
                            force_reextract,
                        )
                    except (OSError, UnicodeDecodeError, ValueError) as exc:
                        return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": str(exc)}

                    edinet_stats["documentsTotal"] = total_e
                    edinet_stats["documentsSkipped"] = skipped_e
                    edinet_stats["documentsProcessed"] = processed_e

                    if has_e:
                        for raw_dl in delta_manifest_path.read_text(encoding="utf-8").splitlines():
                            try:
                                ent = json.loads(raw_dl)
                                if isinstance(ent, dict) and isinstance(ent.get("docId"), str) and isinstance(ent.get("filedDate"), str):
                                    doc_filed_dates[ent["docId"]] = ent["filedDate"]
                            except json.JSONDecodeError:
                                pass

                        e_facts, e_docs, _e_counts, e_unmapped = extract_fundamentals._extract_edinet_manifest(
                            delta_manifest_path, items, mapping_version, mapping, ticker_filter
                        )
                        extracted_facts.extend(e_facts)
                        edinet_docs_reports.extend(e_docs)
                        unmapped_all.update(e_unmapped)
                        edinet_stats["documentsAccepted"] = sum(1 for d in e_docs if d["status"] == "accepted")
                        edinet_stats["documentsRejected"] = sum(1 for d in e_docs if d["status"] == "rejected")

                _emit_progress(20, emit_progress)

                # 2. SEC EDGAR delta extraction
                edgar_file_stats_by_name: dict[str, tuple[int, int]] = {}
                if edgar_dir_path is not None and edgar_tickers_path is not None:
                    run.stage = "edgar"
                    cik_map: dict[int, str] | None = None
                    target_ciks: set[int] | None = None
                    if ticker_filter is not None:
                        try:
                            cik_map = extract_fundamentals._load_company_tickers(edgar_tickers_path)
                        except (OSError, UnicodeDecodeError, ValueError, json.JSONDecodeError) as exc:
                            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": str(exc)}
                        target_ciks = {cik for cik, sym in cik_map.items() if sym in ticker_filter}

                    all_edgar_files = sorted(
                        [
                            p
                            for p in edgar_dir_path.iterdir()
                            if p.is_file()
                            and (p.name.lower().endswith(".json") or p.name.lower().endswith(".json.gz"))
                            and p.resolve() != edgar_tickers_path.resolve()
                        ],
                        key=lambda p: p.name,
                    )
                    edgar_delta_files: list[Path] = []
                    for cf in all_edgar_files:
                        st = cf.stat()
                        edgar_file_stats_by_name[cf.name] = (st.st_size, st.st_mtime_ns)
                        prev = state["edgarFiles"].get(cf.name)
                        if ticker_filter is not None:
                            if isinstance(prev, dict) and isinstance(prev.get("symbol"), str):
                                if prev["symbol"] not in ticker_filter:
                                    continue
                            elif cik_map is not None and target_ciks is not None:
                                cik_match = _EDGAR_CIK_FILENAME_RE.match(cf.name)
                                if cik_match is not None:
                                    cik_int = int(cik_match.group(1))
                                    if cik_int in cik_map and cik_int not in target_ciks:
                                        continue
                        edgar_stats["filesTotal"] += 1
                        # Companyfacts files are mutable; compare version AND size/mtime.
                        # Preserve Python equality (e.g. 2.0 == 2), without EDINET type guards.
                        # Equal stats are not proof of byte identity. Force bypasses only skip.
                        if (
                            not force_reextract
                            and isinstance(prev, dict)
                            and prev.get("mappingVersion") == mapping_version
                            and prev.get("sizeBytes") == st.st_size
                            and prev.get("mtimeNs") == st.st_mtime_ns
                        ):
                            edgar_stats["filesSkipped"] += 1
                            continue
                        edgar_delta_files.append(cf)

                    edgar_stats["filesProcessed"] = len(edgar_delta_files)
                    if edgar_delta_files:
                        try:
                            s_facts, s_docs, _s_counts, s_unmapped = extract_fundamentals._extract_edgar_dir(
                                edgar_dir_path,
                                edgar_tickers_path,
                                items,
                                mapping_version,
                                mapping,
                                ticker_filter,
                                files_override=edgar_delta_files,
                            )
                        except (OSError, UnicodeDecodeError, ValueError, json.JSONDecodeError) as exc:
                            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": str(exc)}

                        extracted_facts.extend(s_facts)
                        edgar_docs_reports.extend(s_docs)
                        unmapped_all.update(s_unmapped)
                        edgar_stats["documentsAccepted"] = sum(1 for d in s_docs if d["status"] == "accepted")
                        edgar_stats["documentsRejected"] = sum(1 for d in s_docs if d["status"] == "rejected")

                _emit_progress(50, emit_progress)

                # 3. Path A JSONL delta scan & sha256 check
                delta_jsonl_entries: list[tuple[Path, str, int, str, set[str]]] = []
                for jp in resolved_jsonl_inputs:
                    run.stage = "jsonl"
                    try:
                        size_bytes, digest, jp_symbols = _hash_and_scan_jsonl(jp)
                    except (OSError, UnicodeDecodeError, ValueError) as exc:
                        return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": str(exc)}
                    norm_key = _normalize_path_key(jp)
                    prev = state["jsonlFiles"].get(norm_key)
                    if (
                        not force_reextract
                        and isinstance(prev, dict)
                        and prev.get("sizeBytes") == size_bytes
                        and prev.get("sha256") == digest
                    ):
                        jsonl_stats["filesSkipped"] += 1
                        continue
                    jsonl_stats["filesProcessed"] += 1
                    delta_jsonl_entries.append((jp, norm_key, size_bytes, digest, jp_symbols))

                # 4. Bundled import execution (single run_import call under inner .writer.lock)
                import_inputs: list[Path] = []
                tmp_extracted_path: Path | None = None
                if extracted_facts:
                    run.stage = "extract_write"
                    tmp_extracted_path = tmp_dir / "extracted_delta.jsonl"
                    extract_fundamentals._atomic_write_jsonl(tmp_extracted_path, extracted_facts)
                    import_inputs.append(tmp_extracted_path)
                import_inputs.extend(entry[0] for entry in delta_jsonl_entries)

                imp_report: dict | None = None
                imp_exit = import_fundamentals.EXIT_OK
                if import_inputs:
                    run.stage = "import"
                    imp_exit, imp_report = import_fundamentals.run_import(
                        import_inputs,
                        data_root=data_root,
                        dry_run=dry_run,
                        emit_progress=False,
                    )
                    if imp_exit == import_fundamentals.EXIT_LOCK_HELD:
                        return import_fundamentals.EXIT_LOCK_HELD, {
                            "error": imp_report.get("error", "Writer lock held during import.")
                        }
                    if imp_exit == import_fundamentals.EXIT_USAGE_OR_INPUT:
                        return import_fundamentals.EXIT_USAGE_OR_INPUT, imp_report

                _emit_progress(80, emit_progress)

                # Re-extraction appends/deduplicates through the importer; it does not remove
                # higher mapping versions. Effective rows remain highest-version per doc_id.
                # 5. Collect extraction/import failures & advance checkpoints safely
                run.stage = "aggregate"
                failed_symbols: set[str] = set()
                error_files: set[str] = set()
                aggregated_errors: list[dict] = []

                for doc in edinet_docs_reports + edgar_docs_reports:
                    if doc.get("status") == "rejected":
                        aggregated_errors.append(
                            {
                                "stage": "extract",
                                "source": doc.get("source"),
                                "symbol": doc.get("symbol"),
                                "docId": doc.get("docId"),
                                "file": doc.get("file"),
                                "reason": doc.get("reason"),
                            }
                        )

                if imp_report is not None:
                    symbols_map = imp_report.get("symbols", {})
                    for sym, sym_info in symbols_map.items():
                        if sym_info.get("status") != "accepted":
                            failed_symbols.add(sym)
                    for err in imp_report.get("errors", []):
                        aggregated_errors.append(err)
                        if err.get("file"):
                            error_files.add(_normalize_path_key(Path(str(err["file"]))))
                        err_sym = err.get("symbol")
                        if isinstance(err_sym, str) and err_sym in symbols_map and symbols_map[err_sym].get("status") != "accepted":
                            failed_symbols.add(err_sym)

                completed_at = _utc_iso_now()
                completed_iso = _format_utc_iso(completed_at)

                if not dry_run:
                    for doc in edinet_docs_reports:
                        if doc.get("status") == "accepted" and doc.get("symbol") not in failed_symbols:
                            d_id = doc["docId"]
                            state["edinetDocs"][d_id] = {
                                "symbol": doc["symbol"],
                                "mappingVersion": mapping_version,
                                "filedDate": doc_filed_dates.get(d_id, ""),
                                "updatedAt": completed_iso,
                            }

                    for doc in edgar_docs_reports:
                        if doc.get("status") == "accepted" and doc.get("symbol") not in failed_symbols:
                            f_name = Path(str(doc["file"])).name
                            f_size, f_mtime_ns = edgar_file_stats_by_name[f_name]
                            state["edgarFiles"][f_name] = {
                                "symbol": doc["symbol"],
                                "cik": doc["cik"],
                                "mappingVersion": mapping_version,
                                "sizeBytes": f_size,
                                "mtimeNs": f_mtime_ns,
                                "updatedAt": completed_iso,
                            }

                    for jp, norm_key, size_bytes, digest, jp_symbols in delta_jsonl_entries:
                        jp_norm_file = _normalize_path_key(jp)
                        if jp_norm_file in error_files:
                            continue
                        if any(sym in failed_symbols for sym in jp_symbols):
                            continue
                        state["jsonlFiles"][norm_key] = {
                            "sha256": digest,
                            "sizeBytes": size_bytes,
                            "updatedAt": completed_iso,
                        }

                    run.stage = "state_write"
                    run.state_write = "attempted"
                    atomic_write_json(state_path, state)
                    run.state_write = "committed"

                run.stage = "report_build"
                has_rejections = bool(aggregated_errors) or imp_exit != import_fundamentals.EXIT_OK
                anomalies_count = imp_report["summary"]["anomalyCount"] if imp_report is not None else 0
                report = {
                    "schemaVersion": SCHEMA_VERSION,
                    "mappingVersion": mapping_version,
                    "dryRun": dry_run,
                    "startedAt": _format_utc_iso(run.started_at),
                    "completedAt": completed_iso,
                    "status": "partial_failure" if has_rejections else "ok",
                    "edinet": edinet_stats,
                    "edgar": edgar_stats,
                    "jsonl": jsonl_stats,
                    "importResult": imp_report,
                    "unmappedElements": sorted(unmapped_all),
                    "errors": aggregated_errors,
                    "anomaliesCount": anomalies_count,
                }

                if not dry_run:
                    run.stage = "report_write"
                    report_path = _unique_report_path(reports_dir, completed_at)
                    run.report_write = "attempted"
                    atomic_write_json(report_path, report)
                    run.report_write = "committed"

                run.stage = "final_progress"
                _emit_progress(100, emit_progress)
                result = (import_fundamentals.EXIT_REJECTED if has_rejections else import_fundamentals.EXIT_OK), report
                run.stage = "cleanup"
                return result
        return EXIT_PIPELINE_FAILURE, run.failure

    except WriterLockError as exc:
        return import_fundamentals.EXIT_LOCK_HELD, {"error": str(exc)}


def _build_arg_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Offline incremental fundamentals sync pipeline (Proposal D-05, zero network I/O)."
    )
    parser.add_argument("--edinet-manifest", default=None, help="Path to EDINET manifest JSONL.")
    parser.add_argument("--edgar-dir", default=None, help="Directory containing SEC companyfacts JSON/JSON.GZ.")
    parser.add_argument("--edgar-tickers", default=None, help="Path to SEC company_tickers.json.")
    parser.add_argument("--jsonl-input", dest="jsonl_inputs", action="append", default=None, help="Repeatable Path A JSONL input file.")
    parser.add_argument("--jsonl-dir", default=None, help="Directory containing Path A *.jsonl files.")
    parser.add_argument("--ticker", default=None, help="Optional comma-separated ticker filter for Path B (cannot combine with --jsonl-*).")
    parser.add_argument("--data-root", default=DEFAULT_DATA_ROOT, help="Base Data directory (defaults to repository Data/).")
    parser.add_argument("--force-reextract", action="store_true", help="Ignore prior delta checkpoints and re-process inputs.")
    parser.add_argument("--dry-run", action="store_true", help="Run checks without acquiring .pipeline.lock or creating/writing files under Fundamentals/.")
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    parser = _build_arg_parser()
    args = parser.parse_args(argv)
    tickers = [t.strip() for t in args.ticker.split(",") if t.strip()] if args.ticker else None
    exit_code, report = run_pipeline(
        edinet_manifest=args.edinet_manifest,
        edgar_dir=args.edgar_dir,
        edgar_tickers=args.edgar_tickers,
        jsonl_inputs=args.jsonl_inputs,
        jsonl_dir=args.jsonl_dir,
        tickers=tickers,
        data_root=args.data_root,
        force_reextract=args.force_reextract,
        dry_run=args.dry_run,
        emit_progress=True,
    )
    print(json.dumps(report, ensure_ascii=False, indent=2), flush=True)
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
