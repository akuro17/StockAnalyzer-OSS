"""CLI importer for point-in-time fundamental facts (Path A: JSON Lines).

Validates every line strictly without network access, enforces per-symbol atomicity,
idempotent deduplication, conflict rejection, OS writer locking, and anomaly reporting.
"""

from __future__ import annotations

import argparse
from collections import defaultdict
import datetime
from decimal import Decimal, InvalidOperation
import json
import os
from pathlib import Path
import re
import sys
from typing import Iterable, Sequence

_SCRIPT_DIR = str(Path(__file__).resolve().parent)
if _SCRIPT_DIR not in sys.path:
    sys.path.insert(0, _SCRIPT_DIR)

from fundamentals_store import (  # noqa: E402
    DECIMAL_QUANTIZER,
    DEFAULT_DATA_ROOT,
    ENTITY_ITEMS,
    ISO_4217_CURRENCIES,
    MAX_DECIMAL_VALUE,
    SCHEMA_VERSION,
    StoreReadError,
    VALID_CONSOLIDATIONS,
    VALID_SOURCES,
    VALID_STANDARDS,
    WriterLockError,
    FactRecord,
    ItemDefinition,
    acquire_writer_lock,
    atomic_write_json,
    get_reports_dir,
    get_store_dir,
    load_item_definitions,
    read_symbol_facts,
    resolve_symbol_facts_path,
    write_symbol_facts_atomic,
)
from symbol_validator import validate_and_canonicalize_ticker  # noqa: E402

EXIT_OK = 0
EXIT_REJECTED = 1
EXIT_USAGE_OR_INPUT = 2
EXIT_LOCK_HELD = 3

REQUIRED_KEYS = frozenset(
    {
        "schemaVersion",
        "mappingVersion",
        "symbol",
        "item",
        "periodStart",
        "periodEnd",
        "splitBasisDate",
        "value",
        "unit",
        "consolidation",
        "standard",
        "source",
        "docId",
        "form",
        "element",
        "filedDate",
    }
)

_ISO_DATE_PATTERN = re.compile(r"^\d{4}-\d{2}-\d{2}$", re.ASCII)
_JST_TZ = datetime.timezone(datetime.timedelta(hours=9))
_DERIVED_U26_ELEMENT = "derived:Assets-Equity"
_BALANCE_MISMATCH_TOLERANCE = Decimal("0.005")
_JUMP_RATIO_LIMIT = Decimal("5")


def _emit_progress(percent: int) -> None:
    print(f"PROGRESS:{percent}", flush=True)


def _default_today() -> datetime.date:
    """Use max(local_today, jst_today) so neither early JST filings on UTC hosts nor US same-day filings fail."""
    local_today = datetime.date.today()
    jst_today = datetime.datetime.now(_JST_TZ).date()
    return max(local_today, jst_today)


def _parse_iso_date(raw: object) -> datetime.date | None:
    if not isinstance(raw, str) or not _ISO_DATE_PATTERN.fullmatch(raw):
        return None
    try:
        return datetime.date.fromisoformat(raw)
    except ValueError:
        return None


def _is_valid_unit(unit: object, unit_kind: str) -> bool:
    if not isinstance(unit, str):
        return False
    if unit_kind == "money":
        return unit in ISO_4217_CURRENCIES
    if unit_kind == "shares":
        return unit == "shares"
    if unit_kind == "perShare":
        currency, sep, suffix = unit.partition("/")
        return sep == "/" and suffix == "shares" and currency in ISO_4217_CURRENCIES
    return False


def _is_non_empty_str(val: object) -> bool:
    return isinstance(val, str) and bool(val.strip())


def _is_exact_int(val: object) -> bool:
    return isinstance(val, int) and not isinstance(val, bool)


def _validate_and_parse_line(
    raw_line: str,
    file_label: str,
    line_no: int,
    items: dict[str, ItemDefinition],
    effective_today: datetime.date,
    ingested_at: datetime.datetime,
) -> tuple[str | None, FactRecord | None, list[dict], list[dict]]:
    """Validate one JSONL line. Returns (canonical_symbol_or_none, record_or_none, errors, anomalies)."""
    try:
        obj = json.loads(raw_line)
    except json.JSONDecodeError as exc:
        return (
            None,
            None,
            [{"file": file_label, "line": line_no, "symbol": None, "code": "InvalidJson", "message": str(exc)}],
            [],
        )

    if not isinstance(obj, dict):
        return (
            None,
            None,
            [
                {
                    "file": file_label,
                    "line": line_no,
                    "symbol": None,
                    "code": "NotJsonObject",
                    "message": "Line must be a JSON object.",
                }
            ],
            [],
        )

    raw_symbol = obj.get("symbol")
    canonical_symbol: str | None = None
    if isinstance(raw_symbol, str):
        cand = validate_and_canonicalize_ticker(raw_symbol, auto_suffix_japanese_code=True)
        if cand is not None and cand == raw_symbol:
            canonical_symbol = cand

    errors: list[dict] = []
    anomalies: list[dict] = []

    def add_error(code: str, message: str) -> None:
        errors.append(
            {
                "file": file_label,
                "line": line_no,
                "symbol": canonical_symbol if canonical_symbol is not None else raw_symbol,
                "code": code,
                "message": message,
            }
        )

    if canonical_symbol is None:
        add_error("InvalidSymbol", f"Symbol is missing or not canonical: {raw_symbol!r}")

    missing_keys = sorted(REQUIRED_KEYS - obj.keys())
    if missing_keys:
        add_error("MissingKey", f"Missing required keys: {missing_keys}")

    unknown_keys = sorted(set(obj.keys()) - REQUIRED_KEYS)
    if unknown_keys:
        add_error("UnknownKey", f"Unknown keys: {unknown_keys}")

    schema_version = obj.get("schemaVersion")
    if not _is_exact_int(schema_version) or schema_version != SCHEMA_VERSION:
        add_error("InvalidSchemaVersion", f"schemaVersion must be {SCHEMA_VERSION}, got {schema_version!r}")

    mapping_version = obj.get("mappingVersion")
    if not _is_exact_int(mapping_version) or mapping_version < 1:
        add_error("InvalidMappingVersion", f"mappingVersion must be integer >= 1, got {mapping_version!r}")

    item_key = obj.get("item")
    item_def = items.get(item_key) if isinstance(item_key, str) else None
    if item_def is None:
        add_error("UnknownItem", f"Unknown item: {item_key!r}")

    consolidation = obj.get("consolidation")
    if not isinstance(consolidation, str) or consolidation not in VALID_CONSOLIDATIONS:
        add_error("InvalidConsolidation", f"Invalid consolidation: {consolidation!r}")
    elif item_def is not None:
        if item_def.key in ENTITY_ITEMS and consolidation != "Entity":
            add_error("InvalidEntityConsolidation", f"Entity item {item_def.key!r} requires consolidation 'Entity'")
        elif item_def.key not in ENTITY_ITEMS and consolidation == "Entity":
            add_error("InvalidEntityConsolidation", f"Non-entity item {item_def.key!r} cannot use consolidation 'Entity'")

    standard = obj.get("standard")
    if not isinstance(standard, str) or standard not in VALID_STANDARDS:
        add_error("InvalidStandard", f"Invalid standard: {standard!r}")

    source = obj.get("source")
    if not isinstance(source, str) or source not in VALID_SOURCES:
        add_error("InvalidSource", f"Invalid source: {source!r}")

    doc_id = obj.get("docId")
    if not _is_non_empty_str(doc_id):
        add_error("InvalidDocId", f"docId must be a non-empty string, got {doc_id!r}")

    form = obj.get("form")
    if not _is_non_empty_str(form):
        add_error("InvalidForm", f"form must be a non-empty string, got {form!r}")

    element = obj.get("element")
    if not _is_non_empty_str(element):
        add_error("InvalidElement", f"element must be a non-empty string, got {element!r}")

    unit = obj.get("unit")
    if item_def is not None and not _is_valid_unit(unit, item_def.unit_kind):
        add_error("InvalidUnit", f"Unit {unit!r} is invalid for unitKind {item_def.unit_kind!r}")

    raw_period_start = obj.get("periodStart")
    period_start: datetime.date | None = None
    if raw_period_start is not None:
        period_start = _parse_iso_date(raw_period_start)
        if period_start is None:
            add_error("InvalidDate", f"periodStart must be yyyy-MM-dd or null, got {raw_period_start!r}")

    period_end = _parse_iso_date(obj.get("periodEnd"))
    if period_end is None:
        add_error("InvalidDate", f"periodEnd must be yyyy-MM-dd, got {obj.get('periodEnd')!r}")

    split_basis_date = _parse_iso_date(obj.get("splitBasisDate"))
    if split_basis_date is None:
        add_error("InvalidDate", f"splitBasisDate must be yyyy-MM-dd, got {obj.get('splitBasisDate')!r}")

    filed_date = _parse_iso_date(obj.get("filedDate"))
    if filed_date is None:
        add_error("InvalidDate", f"filedDate must be yyyy-MM-dd, got {obj.get('filedDate')!r}")

    if filed_date is not None and filed_date > effective_today:
        add_error("FutureFiledDate", f"filedDate {filed_date.isoformat()} is after today {effective_today.isoformat()}")

    if period_end is not None and filed_date is not None and period_end > filed_date:
        add_error("PeriodEndAfterFiledDate", f"periodEnd {period_end.isoformat()} > filedDate {filed_date.isoformat()}")

    if split_basis_date is not None and filed_date is not None and split_basis_date > filed_date:
        add_error(
            "SplitBasisAfterFiledDate",
            f"splitBasisDate {split_basis_date.isoformat()} > filedDate {filed_date.isoformat()}",
        )

    if item_def is not None:
        if item_def.kind == "instant" and raw_period_start is not None:
            add_error("InstantWithPeriodStart", f"Instant item {item_def.key!r} must have periodStart=null")
        elif item_def.kind == "duration" and period_start is not None and period_end is not None:
            duration_days = (period_end - period_start).days + 1
            if duration_days < 350 or duration_days > 380:
                add_error(
                    "InvalidDurationLength",
                    f"Duration length {duration_days} days is outside 350..380 days",
                )

        if item_def.unit_kind == "perShare" and split_basis_date is not None and filed_date is not None:
            if split_basis_date != filed_date:
                add_error(
                    "PerShareSplitBasisMismatch",
                    f"perShare item {item_def.key!r} requires splitBasisDate == filedDate",
                )

    raw_value = obj.get("value")
    parsed_value: Decimal | None = None
    if not isinstance(raw_value, str) or not raw_value or raw_value.strip() != raw_value:
        add_error("InvalidValueType", f"value must be a non-empty trimmed string, got {raw_value!r}")
    else:
        try:
            dec = Decimal(raw_value)
        except InvalidOperation:
            add_error("InvalidDecimal", f"value is not a valid Decimal: {raw_value!r}")
            dec = None

        if dec is not None:
            if not dec.is_finite():
                add_error("NonFiniteValue", f"value must be finite: {raw_value!r}")
            else:
                out_of_range = abs(dec) > MAX_DECIMAL_VALUE
                quantized: Decimal | None = None
                if not out_of_range:
                    try:
                        quantized = dec.quantize(DECIMAL_QUANTIZER)
                        if quantized != dec:
                            out_of_range = True
                    except InvalidOperation:
                        out_of_range = True
                if out_of_range:
                    add_error("ValueOutOfRange", f"value {raw_value!r} exceeds decimal(28,4)")
                    anomalies.append(
                        {
                            "type": "OutOfRange",
                            "symbol": canonical_symbol if canonical_symbol is not None else raw_symbol,
                            "item": item_key,
                            "periodEnd": obj.get("periodEnd"),
                            "docId": doc_id,
                            "value": raw_value,
                            "file": file_label,
                            "line": line_no,
                        }
                    )
                else:
                    parsed_value = quantized

    if errors or canonical_symbol is None or item_def is None or parsed_value is None:
        return canonical_symbol, None, errors, anomalies

    assert period_end is not None and split_basis_date is not None and filed_date is not None
    assert isinstance(doc_id, str) and isinstance(form, str) and isinstance(element, str)
    assert isinstance(unit, str) and isinstance(consolidation, str) and isinstance(standard, str) and isinstance(source, str)
    assert _is_exact_int(schema_version) and _is_exact_int(mapping_version)

    record = FactRecord(
        schema_version=schema_version,
        mapping_version=mapping_version,
        symbol=canonical_symbol,
        item=item_def.key,
        period_start=period_start,
        period_end=period_end,
        split_basis_date=split_basis_date,
        value=parsed_value,
        unit=unit,
        consolidation=consolidation,
        standard=standard,
        source=source,
        doc_id=doc_id,
        form=form,
        element=element,
        filed_date=filed_date,
        ingested_at=ingested_at,
    )
    return canonical_symbol, record, [], []


def _select_effective_rows(records: Sequence[FactRecord]) -> list[FactRecord]:
    """Keep highest mapping_version per doc_id, mirroring section 5 Step 2."""
    max_mv_by_doc: dict[str, int] = {}
    for rec in records:
        prev = max_mv_by_doc.get(rec.doc_id)
        if prev is None or rec.mapping_version > prev:
            max_mv_by_doc[rec.doc_id] = rec.mapping_version
    return [rec for rec in records if rec.mapping_version == max_mv_by_doc[rec.doc_id]]


def _detect_symbol_anomalies(
    symbol: str,
    merged_records: Sequence[FactRecord],
    added_records: Sequence[FactRecord],
    items: dict[str, ItemDefinition],
) -> list[dict]:
    """Detect report-only anomalies [U-21] on accepted rows for one symbol."""
    if not added_records:
        return []

    anomalies: list[dict] = []
    added_keys = {rec.row_key for rec in added_records}

    # 1. SignAnomaly on newly added rows
    for rec in added_records:
        item_def = items[rec.item]
        if (item_def.non_negative or item_def.outflow_positive) and rec.value < 0:
            anomalies.append(
                {
                    "type": "SignAnomaly",
                    "symbol": symbol,
                    "item": rec.item,
                    "consolidation": rec.consolidation,
                    "periodEnd": rec.period_end.isoformat(),
                    "docId": rec.doc_id,
                    "value": str(rec.value),
                }
            )

    # 2. BalanceMismatch on filing/period/consolidation groups touched by newly added rows
    by_filing_group: dict[tuple[datetime.date, str, str, int], dict[str, FactRecord]] = defaultdict(dict)
    for rec in merged_records:
        by_filing_group[(rec.period_end, rec.consolidation, rec.doc_id, rec.mapping_version)][rec.item] = rec

    for (period_end, consolidation, doc_id, mapping_version), group_items in sorted(by_filing_group.items()):
        if not any(rec.row_key in added_keys for rec in group_items.values()):
            continue
        assets = group_items.get("TotalAssets")
        liab = group_items.get("TotalLiabilities")
        equity = group_items.get("TotalEquity")
        if assets is None or liab is None or equity is None:
            continue
        if liab.element == _DERIVED_U26_ELEMENT:
            continue
        diff = abs(assets.value - (liab.value + equity.value))
        threshold = _BALANCE_MISMATCH_TOLERANCE * assets.value
        is_mismatch = diff > threshold if assets.value > 0 else diff > 0
        if is_mismatch:
            anomalies.append(
                {
                    "type": "BalanceMismatch",
                    "symbol": symbol,
                    "consolidation": consolidation,
                    "periodEnd": period_end.isoformat(),
                    "docId": doc_id,
                    "mappingVersion": mapping_version,
                    "totalAssets": str(assets.value),
                    "totalLiabilities": str(liab.value),
                    "totalEquity": str(equity.value),
                    "difference": str(diff),
                }
            )

    # 3. Jump, ElementChanged, StandardChanged across latest effective rows per period_end
    effective = _select_effective_rows(merged_records)
    latest_per_period: dict[tuple[str, str, datetime.date], FactRecord] = {}
    for rec in effective:
        key = (rec.item, rec.consolidation, rec.period_end)
        prev = latest_per_period.get(key)
        if prev is None or (rec.filed_date, rec.doc_id, rec.ingested_at) > (
            prev.filed_date,
            prev.doc_id,
            prev.ingested_at,
        ):
            latest_per_period[key] = rec

    series_by_item_consol: dict[tuple[str, str], list[FactRecord]] = defaultdict(list)
    for (item_key, consolidation, _period_end), rec in latest_per_period.items():
        series_by_item_consol[(item_key, consolidation)].append(rec)

    seen_standard_changes: set[tuple[str, str, str, str, str]] = set()
    for (item_key, consolidation), series in sorted(series_by_item_consol.items()):
        series.sort(key=lambda r: r.period_end)
        for prev_rec, curr_rec in zip(series, series[1:]):
            if prev_rec.row_key not in added_keys and curr_rec.row_key not in added_keys:
                continue

            day_gap = (curr_rec.period_end - prev_rec.period_end).days
            is_consecutive_fy = 350 <= day_gap <= 380

            if is_consecutive_fy and prev_rec.value != 0 and curr_rec.value != 0:
                abs_prev = abs(prev_rec.value)
                abs_curr = abs(curr_rec.value)
                if abs_curr > _JUMP_RATIO_LIMIT * abs_prev or abs_prev > _JUMP_RATIO_LIMIT * abs_curr:
                    anomalies.append(
                        {
                            "type": "Jump",
                            "symbol": symbol,
                            "item": item_key,
                            "consolidation": consolidation,
                            "prevPeriodEnd": prev_rec.period_end.isoformat(),
                            "currPeriodEnd": curr_rec.period_end.isoformat(),
                            "prevValue": str(prev_rec.value),
                            "currValue": str(curr_rec.value),
                        }
                    )

            if curr_rec.standard != prev_rec.standard:
                std_key = (
                    consolidation,
                    prev_rec.period_end.isoformat(),
                    curr_rec.period_end.isoformat(),
                    prev_rec.standard,
                    curr_rec.standard,
                )
                if std_key not in seen_standard_changes:
                    seen_standard_changes.add(std_key)
                    anomalies.append(
                        {
                            "type": "StandardChanged",
                            "symbol": symbol,
                            "consolidation": consolidation,
                            "prevPeriodEnd": prev_rec.period_end.isoformat(),
                            "currPeriodEnd": curr_rec.period_end.isoformat(),
                            "prevStandard": prev_rec.standard,
                            "currStandard": curr_rec.standard,
                        }
                    )

            if curr_rec.element != prev_rec.element:
                anomalies.append(
                    {
                        "type": "ElementChanged",
                        "symbol": symbol,
                        "item": item_key,
                        "consolidation": consolidation,
                        "prevPeriodEnd": prev_rec.period_end.isoformat(),
                        "currPeriodEnd": curr_rec.period_end.isoformat(),
                        "prevElement": prev_rec.element,
                        "currElement": curr_rec.element,
                    }
                )

    return anomalies


def _read_input_lines(input_paths: Sequence[Path]) -> list[tuple[str, list[str]]]:
    """Read all input files strictly as UTF-8 without BOM; raises OSError or ValueError on failure."""
    files_lines: list[tuple[str, list[str]]] = []
    for path in input_paths:
        if not path.exists() or not path.is_file():
            raise OSError(f"Input file not found or not a regular file: {path}")
        raw_bytes = path.read_bytes()
        if raw_bytes.startswith(b"\xef\xbb\xbf"):
            raise ValueError(f"UTF-8 BOM is not permitted in input file: {path}")
        text = raw_bytes.decode("utf-8")
        files_lines.append((str(path), text.splitlines()))
    return files_lines


def run_import(
    input_paths: Sequence[str | Path],
    data_root: str | Path = DEFAULT_DATA_ROOT,
    dry_run: bool = False,
    today: datetime.date | None = None,
    now_utc: datetime.datetime | None = None,
    emit_progress: bool = True,
) -> tuple[int, dict]:
    """Validate and import JSONL fundamental facts. Returns (exit_code, report_dict)."""
    if not input_paths:
        return EXIT_USAGE_OR_INPUT, {"error": "No input files specified."}

    resolved_inputs = [Path(p) for p in input_paths]
    try:
        files_lines = _read_input_lines(resolved_inputs)
    except (OSError, UnicodeDecodeError, ValueError) as exc:
        return EXIT_USAGE_OR_INPUT, {"error": str(exc)}

    items = load_item_definitions()
    effective_today = today if today is not None else _default_today()
    ingested_at = (
        now_utc.replace(tzinfo=None)
        if now_utc is not None
        else datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)
    )

    if emit_progress:
        _emit_progress(0)

    # Parse and validate all lines first, grouping errors & candidate records by canonical symbol
    symbol_records: dict[str, list[tuple[FactRecord, str, int]]] = defaultdict(list)
    symbol_errors: dict[str, list[dict]] = defaultdict(list)
    symbol_anomalies: dict[str, list[dict]] = defaultdict(list)
    unattributed_errors: list[dict] = []
    unattributed_anomalies: list[dict] = []
    seen_symbols: set[str] = set()

    for file_label, lines in files_lines:
        for line_no, raw_line in enumerate(lines, start=1):
            sym, rec, line_errors, line_anomalies = _validate_and_parse_line(
                raw_line=raw_line,
                file_label=file_label,
                line_no=line_no,
                items=items,
                effective_today=effective_today,
                ingested_at=ingested_at,
            )
            if sym is not None:
                seen_symbols.add(sym)
                if line_errors:
                    symbol_errors[sym].extend(line_errors)
                if line_anomalies:
                    symbol_anomalies[sym].extend(line_anomalies)
                if rec is not None:
                    symbol_records[sym].append((rec, file_label, line_no))
            else:
                unattributed_errors.extend(line_errors)
                unattributed_anomalies.extend(line_anomalies)

    store_dir = get_store_dir(data_root)
    reports_dir = get_reports_dir(data_root)

    def _process_symbols() -> dict:
        ordered_symbols = sorted(seen_symbols)
        total_symbols = len(ordered_symbols)
        symbol_summaries: dict[str, dict] = {}
        all_errors: list[dict] = list(unattributed_errors)
        all_anomalies: list[dict] = list(unattributed_anomalies)

        for idx, sym in enumerate(ordered_symbols, start=1):
            sym_errs = list(symbol_errors.get(sym, []))
            sym_anoms = list(symbol_anomalies.get(sym, []))

            if sym_errs:
                symbol_summaries[sym] = {
                    "status": "rejected",
                    "rowsAdded": 0,
                    "rowsSkipped": 0,
                    "errors": sym_errs,
                }
                all_errors.extend(sym_errs)
                all_anomalies.extend(sym_anoms)
                if emit_progress and total_symbols > 0:
                    _emit_progress(int(idx * 90 / total_symbols))
                continue

            parquet_path = resolve_symbol_facts_path(store_dir, sym)
            try:
                existing_records = read_symbol_facts(parquet_path)
            except StoreReadError as exc:
                read_err = {
                    "file": str(parquet_path),
                    "line": None,
                    "symbol": sym,
                    "code": "StoreReadError",
                    "message": str(exc),
                }
                symbol_summaries[sym] = {
                    "status": "rejected",
                    "rowsAdded": 0,
                    "rowsSkipped": 0,
                    "errors": [read_err],
                }
                all_errors.append(read_err)
                if emit_progress and total_symbols > 0:
                    _emit_progress(int(idx * 90 / total_symbols))
                continue

            known_by_key: dict[tuple[str, datetime.date, str, str, int], FactRecord] = {
                rec.row_key: rec for rec in existing_records
            }
            new_records: list[FactRecord] = []
            rows_skipped = 0
            conflict_errors: list[dict] = []

            for cand, cand_file, cand_line in symbol_records[sym]:
                existing = known_by_key.get(cand.row_key)
                if existing is not None:
                    if existing.content_signature == cand.content_signature:
                        rows_skipped += 1
                    else:
                        conflict_errors.append(
                            {
                                "file": cand_file,
                                "line": cand_line,
                                "symbol": sym,
                                "code": "Conflict",
                                "message": (
                                    f"Conflicting fact for key={cand.row_key}: "
                                    f"existing value={existing.value}, new value={cand.value}"
                                ),
                            }
                        )
                else:
                    known_by_key[cand.row_key] = cand
                    new_records.append(cand)

            if conflict_errors:
                symbol_summaries[sym] = {
                    "status": "rejected",
                    "rowsAdded": 0,
                    "rowsSkipped": 0,
                    "errors": conflict_errors,
                }
                all_errors.extend(conflict_errors)
                if emit_progress and total_symbols > 0:
                    _emit_progress(int(idx * 90 / total_symbols))
                continue

            merged_records = existing_records + new_records
            if new_records and not dry_run:
                write_symbol_facts_atomic(parquet_path, merged_records)

            sym_anoms.extend(_detect_symbol_anomalies(sym, merged_records, new_records, items))
            all_anomalies.extend(sym_anoms)

            symbol_summaries[sym] = {
                "status": "accepted",
                "rowsAdded": len(new_records),
                "rowsSkipped": rows_skipped,
                "errors": [],
            }
            if emit_progress and total_symbols > 0:
                _emit_progress(int(idx * 90 / total_symbols))

        accepted_count = sum(1 for v in symbol_summaries.values() if v["status"] == "accepted")
        rejected_count = sum(1 for v in symbol_summaries.values() if v["status"] == "rejected")
        rows_added = sum(v["rowsAdded"] for v in symbol_summaries.values())
        rows_skipped = sum(v["rowsSkipped"] for v in symbol_summaries.values())

        return {
            "schemaVersion": SCHEMA_VERSION,
            "dryRun": dry_run,
            "ingestedAt": ingested_at.strftime("%Y-%m-%dT%H:%M:%SZ"),
            "inputs": [str(p) for p in resolved_inputs],
            "summary": {
                "symbolsAccepted": accepted_count,
                "symbolsRejected": rejected_count,
                "rowsAdded": rows_added,
                "rowsSkipped": rows_skipped,
                "errorCount": len(all_errors),
                "anomalyCount": len(all_anomalies),
            },
            "symbols": symbol_summaries,
            "errors": all_errors,
            "anomalies": all_anomalies,
        }

    if dry_run:
        report = _process_symbols()
    else:
        try:
            with acquire_writer_lock(store_dir):
                report = _process_symbols()
                report_name = f"import-{ingested_at.strftime('%Y%m%dT%H%M%SZ')}.json"
                atomic_write_json(reports_dir / report_name, report)
        except WriterLockError as exc:
            return EXIT_LOCK_HELD, {"error": str(exc)}

    if emit_progress:
        _emit_progress(100)

    has_rejections = bool(report["errors"]) or report["summary"]["symbolsRejected"] > 0
    return (EXIT_REJECTED if has_rejections else EXIT_OK), report


def _build_arg_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Import point-in-time fundamental facts from JSON Lines into Data/Fundamentals."
    )
    parser.add_argument(
        "--input",
        dest="inputs",
        action="append",
        required=True,
        help="Path to an input UTF-8 JSON Lines file (without BOM). May be specified multiple times.",
    )
    parser.add_argument(
        "--data-root",
        default=DEFAULT_DATA_ROOT,
        help="Base Data directory containing Fundamentals/ (defaults to repository Data/).",
    )
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="Validate and compute anomalies without acquiring lock or writing under the store.",
    )
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    parser = _build_arg_parser()
    args = parser.parse_args(argv)
    exit_code, report = run_import(
        input_paths=args.inputs,
        data_root=args.data_root,
        dry_run=args.dry_run,
        emit_progress=True,
    )
    print(json.dumps(report, ensure_ascii=False, indent=2), flush=True)
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
