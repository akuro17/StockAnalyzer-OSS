"""Offline extractor for EDINET CSV ZIPs and SEC EDGAR companyfacts JSON (Path B, no network).

Writes Path A UTF-8 JSON Lines to --output and optionally hands the file to import_fundamentals.py.
Never performs network I/O and never writes directly to the Parquet store.
"""

from __future__ import annotations

import argparse
import codecs
import csv
import datetime
from decimal import Decimal, InvalidOperation
import gzip
import io
import json
import os
from pathlib import Path
import re
import sys
from typing import Sequence
import zipfile

_SCRIPT_DIR = str(Path(__file__).resolve().parent)
if _SCRIPT_DIR not in sys.path:
    sys.path.insert(0, _SCRIPT_DIR)

from fundamentals_store import (  # noqa: E402
    DEFAULT_DATA_ROOT,
    ENTITY_ITEMS,
    ISO_4217_CURRENCIES,
    SCHEMA_VERSION,
    ItemDefinition,
    load_item_definitions,
)
import import_fundamentals  # noqa: E402
from symbol_validator import validate_and_canonicalize_ticker  # noqa: E402

MAPPING_CONFIG_PATH = Path(__file__).resolve().with_name("fundamentals_mapping.json")

MAX_EDINET_UNCOMPRESSED_BYTES = 200 * 1024 * 1024
REQUIRED_EDINET_HEADERS = frozenset({"要素ID", "コンテキストID", "ユニットID", "値"})
REQUIRED_MANIFEST_KEYS = frozenset(
    {
        "path",
        "symbol",
        "docId",
        "ordinanceCode",
        "docTypeCode",
        "formCode",
        "filedDate",
        "periodStart",
        "periodEnd",
    }
)

_EDINET_CONTEXT_RE = re.compile(
    r"^(CurrentYear|Prior1Year)(Duration|Instant)(_NonConsolidatedMember)?$",
    re.ASCII,
)
_ISO_DATE_RE = re.compile(r"^\d{4}-\d{2}-\d{2}$", re.ASCII)

_EDINET_STANDARD_MAP = {
    "Japan GAAP": ("JGAAP", "jgaap"),
    "IFRS": ("IFRS", "ifrs"),
    "US GAAP": ("USGAAP", "usgaap"),
}

_SEC_ANNUAL_FORMS = frozenset({"10-K", "10-K/A", "20-F", "20-F/A", "40-F", "40-F/A"})
_EMPTY_VALUE_TOKENS = frozenset({"", "－", "-", "–"})
_UNMAPPED_KEYWORDS = ("Debt", "Loans", "Bonds", "TemporaryEquity", "OperatingProfit")
_EDINET_UNMAPPED_KEYWORDS = _UNMAPPED_KEYWORDS + ("Revenue", "NetSales", "CompletedConstruction")
_EDINET_UNMAPPED_FIXED_PREFIXES = ("jppfs_cor", "jpigp_cor", "jpcrp_cor")
_EDINET_ASR_WILDCARD_PREFIX = "jpcrp030000-asr_*:"
_EDINET_ASR_NAMESPACE_RE = re.compile(r"^jpcrp030000-asr_E\d{5}-\d{3}$", re.ASCII)
_LOCAL_NAME_RE = re.compile(r"^[A-Za-z][A-Za-z0-9_]*$", re.ASCII)

_ELEMENT_DERIVED_GROSS_PROFIT = "derived:Revenue-CostOfRevenue"
_ELEMENT_DERIVED_JGAAP_EQUITY = "derived:NetAssets-SubscriptionRights-NCI"
_ELEMENT_DERIVED_JGAAP_CURRENT_LT_DEBT = "derived:CurrentLoans+CurrentBonds"
_ELEMENT_DERIVED_U26_LIABILITIES = "derived:Assets-Equity"


def load_mapping(mapping_path: Path | str = MAPPING_CONFIG_PATH) -> tuple[int, dict[str, dict[str, list[str]]]]:
    """Load fundamentals_mapping.json returning (mapping_version, items_mapping)."""
    path = Path(mapping_path)
    with path.open("r", encoding="utf-8") as handle:
        payload = json.load(handle)

    mapping_version = payload.get("mappingVersion")
    if not isinstance(mapping_version, int) or isinstance(mapping_version, bool) or mapping_version < 1:
        raise ValueError(f"Invalid mappingVersion in {path}: {mapping_version!r}")

    raw_items = payload.get("items")
    if not isinstance(raw_items, dict):
        raise ValueError(f"Invalid items mapping in {path}")

    normalized: dict[str, dict[str, list[str]]] = {}
    for key, std_map in raw_items.items():
        if not isinstance(std_map, dict):
            raise ValueError(f"Mapping entry for {key!r} must be an object")
        std_entry: dict[str, list[str]] = {}
        for std in ("usgaap", "jgaap", "ifrs"):
            tags = list(std_map.get(std, []))
            for tag in tags:
                if not isinstance(tag, str) or ":" not in tag or tag.strip() != tag:
                    raise ValueError(f"Invalid tag {tag!r} in {key}.{std}")
                if "*" in tag:
                    if std not in ("jgaap", "ifrs") or not tag.startswith(_EDINET_ASR_WILDCARD_PREFIX):
                        raise ValueError(f"Unsupported wildcard tag {tag!r} in {key}.{std}")
                    local_name = tag[len(_EDINET_ASR_WILDCARD_PREFIX) :]
                    if _LOCAL_NAME_RE.fullmatch(local_name) is None:
                        raise ValueError(f"Invalid wildcard local name in {tag!r} of {key}.{std}")
            std_entry[std] = tags
        normalized[key] = std_entry
    return mapping_version, normalized


def _parse_iso_date(raw: object) -> datetime.date | None:
    if not isinstance(raw, str) or not _ISO_DATE_RE.fullmatch(raw):
        return None
    try:
        return datetime.date.fromisoformat(raw)
    except ValueError:
        return None


def _parse_decimal(raw: object) -> Decimal | None:
    if isinstance(raw, bool):
        return None
    if isinstance(raw, Decimal):
        val = raw
    elif isinstance(raw, int):
        val = Decimal(raw)
    elif isinstance(raw, str):
        cleaned = raw.strip().replace(",", "")
        if cleaned in _EMPTY_VALUE_TOKENS:
            return None
        try:
            val = Decimal(cleaned)
        except InvalidOperation:
            return None
    else:
        return None

    if not val.is_finite():
        return None
    return Decimal("0") if val == 0 else val


def _format_decimal_str(val: Decimal) -> str:
    if val == 0:
        return "0"
    text = format(val, "f")
    if "." in text:
        text = text.rstrip("0").rstrip(".")
    return text


def _normalize_edinet_unit(unit_id: str, unit_kind: str) -> str | None:
    if unit_kind == "money":
        return unit_id if unit_id in ISO_4217_CURRENCIES else None
    if unit_kind == "shares":
        return "shares" if unit_id == "shares" else None
    if unit_kind == "perShare":
        if unit_id.endswith("PerShares"):
            currency = unit_id[: -len("PerShares")]
            if currency in ISO_4217_CURRENCIES:
                return f"{currency}/shares"
        elif unit_id.endswith("/shares"):
            currency = unit_id[: -len("/shares")]
            if currency in ISO_4217_CURRENCIES:
                return unit_id
    return None


def _decode_csv_bytes_by_bom(raw_bytes: bytes) -> str:
    if raw_bytes.startswith(codecs.BOM_UTF16_LE):
        return raw_bytes[len(codecs.BOM_UTF16_LE) :].decode("utf-16-le")
    if raw_bytes.startswith(codecs.BOM_UTF16_BE):
        return raw_bytes[len(codecs.BOM_UTF16_BE) :].decode("utf-16-be")
    if raw_bytes.startswith(codecs.BOM_UTF8):
        return raw_bytes[len(codecs.BOM_UTF8) :].decode("utf-8")
    try:
        return raw_bytes.decode("utf-16")
    except UnicodeDecodeError:
        return raw_bytes.decode("utf-8")


def _should_flag_unmapped(
    element_id: str,
    prefixes: tuple[str, ...],
    *,
    keywords: tuple[str, ...] = _UNMAPPED_KEYWORDS,
    prefix_pattern: re.Pattern[str] | None = None,
) -> bool:
    if ":" not in element_id:
        return False
    prefix, local_name = element_id.split(":", 1)
    if local_name.endswith("TextBlock"):
        return False
    if prefix not in prefixes and (prefix_pattern is None or prefix_pattern.fullmatch(prefix) is None):
        return False
    return any(kw in local_name for kw in keywords)


def _resolve_edinet_candidate(
    facts_map: dict[str, tuple[Decimal, str]],
    cand_eid: str,
    unit_kind: str,
) -> tuple[str, Decimal, str] | None:
    """Resolve an exact mapping element or bounded EDINET ASR extension token deterministically."""
    if not cand_eid.startswith(_EDINET_ASR_WILDCARD_PREFIX):
        hit = facts_map.get(cand_eid)
        if hit is None:
            return None
        raw_val, raw_unit = hit
        norm_unit = _normalize_edinet_unit(raw_unit, unit_kind)
        return (cand_eid, raw_val, norm_unit) if norm_unit is not None else None

    local_target = cand_eid[len(_EDINET_ASR_WILDCARD_PREFIX) :]
    matches: list[str] = []
    for actual_eid, (_, raw_unit) in facts_map.items():
        if ":" not in actual_eid:
            continue
        ns, local = actual_eid.split(":", 1)
        if local != local_target or _EDINET_ASR_NAMESPACE_RE.fullmatch(ns) is None:
            continue
        if _normalize_edinet_unit(raw_unit, unit_kind) is None:
            continue
        matches.append(actual_eid)

    if not matches:
        return None
    matches.sort()
    chosen_eid = matches[0]
    chosen_val, chosen_raw_unit = facts_map[chosen_eid]
    chosen_unit = _normalize_edinet_unit(chosen_raw_unit, unit_kind)
    assert chosen_unit is not None
    return chosen_eid, chosen_val, chosen_unit


def _make_fact_dict(
    *,
    mapping_version: int,
    symbol: str,
    item: str,
    period_start: datetime.date | None,
    period_end: datetime.date,
    split_basis_date: datetime.date,
    value: Decimal,
    unit: str,
    consolidation: str,
    standard: str,
    source: str,
    doc_id: str,
    form: str,
    element: str,
    filed_date: datetime.date,
) -> dict:
    return {
        "schemaVersion": SCHEMA_VERSION,
        "mappingVersion": mapping_version,
        "symbol": symbol,
        "item": item,
        "periodStart": period_start.isoformat() if period_start is not None else None,
        "periodEnd": period_end.isoformat(),
        "splitBasisDate": split_basis_date.isoformat(),
        "value": _format_decimal_str(value),
        "unit": unit,
        "consolidation": consolidation,
        "standard": standard,
        "source": source,
        "docId": doc_id,
        "form": form,
        "element": element,
        "filedDate": filed_date.isoformat(),
    }


def _read_edinet_zip_rows(zip_path: Path) -> tuple[list[dict[str, str]], str | None]:
    """Read all CSV members in memory up to 200 MB uncompressed. Returns (rows, error_reason)."""
    if not zip_path.exists() or not zip_path.is_file():
        return [], f"ZIP file does not exist: {zip_path}"
    if not zipfile.is_zipfile(zip_path):
        return [], f"Not a valid ZIP file: {zip_path}"

    rows_out: list[dict[str, str]] = []
    try:
        with zipfile.ZipFile(zip_path, "r") as zf:
            infos = zf.infolist()
            declared_total = sum(info.file_size for info in infos)
            if declared_total > MAX_EDINET_UNCOMPRESSED_BYTES:
                return [], f"Uncompressed ZIP size {declared_total} exceeds 200 MB limit"

            actual_total = 0
            for info in infos:
                if info.is_dir() or not info.filename.lower().endswith(".csv"):
                    continue
                with zf.open(info, "r") as member:
                    chunks: list[bytes] = []
                    while True:
                        chunk = member.read(1024 * 1024)
                        if not chunk:
                            break
                        actual_total += len(chunk)
                        if actual_total > MAX_EDINET_UNCOMPRESSED_BYTES:
                            return [], "Uncompressed CSV content exceeds 200 MB limit"
                        chunks.append(chunk)
                    raw_bytes = b"".join(chunks)

                text = _decode_csv_bytes_by_bom(raw_bytes).lstrip("\ufeff")
                parsed_rows = list(csv.reader(io.StringIO(text), delimiter="\t"))
                if not parsed_rows:
                    continue
                headers = [h.strip("\ufeff").strip() for h in parsed_rows[0]]
                if not REQUIRED_EDINET_HEADERS.issubset(set(headers)):
                    return [], f"Missing required CSV headers in {info.filename}: {headers}"
                for row_vals in parsed_rows[1:]:
                    if len(row_vals) < len(headers):
                        row_vals = row_vals + [""] * (len(headers) - len(row_vals))
                    rows_out.append(dict(zip(headers, row_vals)))
    except (OSError, zipfile.BadZipFile, UnicodeDecodeError, csv.Error) as exc:
        return [], f"Failed to read EDINET ZIP {zip_path}: {exc}"

    return rows_out, None


def _extract_edinet_manifest(
    manifest_path: Path,
    items: dict[str, ItemDefinition],
    mapping_version: int,
    mapping: dict[str, dict[str, list[str]]],
    ticker_filter: set[str] | None,
) -> tuple[list[dict], list[dict], dict[str, int], list[str]]:
    """Extract facts from EDINET manifest JSONL. Returns (facts, doc_reports, rows_per_item, unmapped_elements)."""
    raw_bytes = manifest_path.read_bytes()
    if raw_bytes.startswith(b"\xef\xbb\xbf"):
        raise ValueError(f"UTF-8 BOM is not permitted in manifest: {manifest_path}")
    lines = raw_bytes.decode("utf-8").splitlines()

    facts: list[dict] = []
    doc_reports: list[dict] = []
    rows_per_item: dict[str, int] = {}
    unmapped: set[str] = set()
    used_elements: set[str] = set()

    def record_fact(fact: dict) -> None:
        facts.append(fact)
        rows_per_item[fact["item"]] = rows_per_item.get(fact["item"], 0) + 1

    for line_no, raw_line in enumerate(lines, start=1):
        try:
            entry = json.loads(raw_line)
        except json.JSONDecodeError as exc:
            doc_reports.append({"source": "EDINET", "line": line_no, "status": "rejected", "reason": f"Invalid JSON: {exc}"})
            continue
        if not isinstance(entry, dict):
            doc_reports.append({"source": "EDINET", "line": line_no, "status": "rejected", "reason": "Manifest line is not a JSON object"})
            continue

        missing = sorted(REQUIRED_MANIFEST_KEYS - entry.keys())
        if missing:
            doc_reports.append({"source": "EDINET", "line": line_no, "docId": entry.get("docId"), "status": "rejected", "reason": f"Missing manifest keys: {missing}"})
            continue

        raw_symbol = entry.get("symbol")
        symbol = validate_and_canonicalize_ticker(raw_symbol, auto_suffix_japanese_code=True) if isinstance(raw_symbol, str) else None
        if symbol is None or symbol != raw_symbol:
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": raw_symbol, "docId": entry.get("docId"), "status": "rejected", "reason": f"Symbol is not canonical: {raw_symbol!r}"})
            continue

        if ticker_filter is not None and symbol not in ticker_filter:
            continue

        doc_id = entry.get("docId")
        if not isinstance(doc_id, str) or not doc_id.strip():
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "status": "rejected", "reason": "Missing or empty docId"})
            continue

        ordinance_code = entry.get("ordinanceCode")
        doc_type_code = entry.get("docTypeCode")
        form_code = entry.get("formCode")
        if ordinance_code != "010":
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "docId": doc_id, "status": "rejected", "reason": f"ordinanceCode must be '010', got {ordinance_code!r}"})
            continue
        if doc_type_code not in ("120", "130"):
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "docId": doc_id, "status": "rejected", "reason": f"docTypeCode must be '120' or '130', got {doc_type_code!r}"})
            continue
        if doc_type_code == "120" and form_code != "030000":
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "docId": doc_id, "status": "rejected", "reason": f"formCode must be '030000' for docTypeCode '120', got {form_code!r}"})
            continue

        filed_date = _parse_iso_date(entry.get("filedDate"))
        period_start = _parse_iso_date(entry.get("periodStart"))
        period_end = _parse_iso_date(entry.get("periodEnd"))
        if filed_date is None or period_start is None or period_end is None:
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "docId": doc_id, "status": "rejected", "reason": "filedDate, periodStart, and periodEnd must be valid yyyy-MM-dd dates"})
            continue
        if period_end > filed_date:
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "docId": doc_id, "status": "rejected", "reason": "periodEnd > filedDate"})
            continue
        duration_days = (period_end - period_start).days + 1
        if duration_days < 350 or duration_days > 380:
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "docId": doc_id, "status": "rejected", "reason": f"Annual period length {duration_days} outside 350..380 days"})
            continue

        raw_path = entry.get("path")
        if not isinstance(raw_path, str) or not raw_path.strip():
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "docId": doc_id, "status": "rejected", "reason": "Missing path"})
            continue
        zip_path = Path(raw_path) if os.path.isabs(raw_path) else (manifest_path.parent / raw_path)

        csv_rows, read_err = _read_edinet_zip_rows(zip_path)
        if read_err is not None:
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "docId": doc_id, "status": "rejected", "reason": read_err})
            continue

        dei_standards = {
            r["値"].strip()
            for r in csv_rows
            if r.get("要素ID") == "jpdei_cor:AccountingStandardsDEI" and r.get("値", "").strip() not in _EMPTY_VALUE_TOKENS
        }
        if len(dei_standards) != 1:
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "docId": doc_id, "status": "rejected", "reason": f"Missing or ambiguous AccountingStandardsDEI: {sorted(dei_standards)}"})
            continue
        dei_raw = next(iter(dei_standards))
        std_info = _EDINET_STANDARD_MAP.get(dei_raw)
        if std_info is None:
            doc_reports.append({"source": "EDINET", "line": line_no, "symbol": symbol, "docId": doc_id, "status": "rejected", "reason": f"Unsupported AccountingStandardsDEI: {dei_raw!r}"})
            continue
        standard, std_map_key = std_info

        # Index numeric facts in accepted contexts:
        # bucket[(period_tag, kind_tag, consolidation)][element_id] = (Decimal_value, raw_unit_id)
        bucket: dict[tuple[str, str, str], dict[str, tuple[Decimal, str]]] = {}
        candidate_unmapped: set[str] = set()
        for row in csv_rows:
            ctx = row.get("コンテキストID", "").strip()
            match = _EDINET_CONTEXT_RE.fullmatch(ctx)
            if match is None:
                continue
            period_tag, kind_tag, non_consol_suffix = match.groups()
            consolidation = "NonConsolidated" if non_consol_suffix else "Consolidated"
            eid = row.get("要素ID", "").strip()
            unit_id = row.get("ユニットID", "").strip()
            val = _parse_decimal(row.get("値"))
            if not eid or val is None:
                continue
            key = (period_tag, kind_tag, consolidation)
            bucket.setdefault(key, {}).setdefault(eid, (val, unit_id))
            if _should_flag_unmapped(
                eid,
                _EDINET_UNMAPPED_FIXED_PREFIXES,
                keywords=_EDINET_UNMAPPED_KEYWORDS,
                prefix_pattern=_EDINET_ASR_NAMESPACE_RE,
            ):
                candidate_unmapped.add(eid)

        prior_period_end = period_start - datetime.timedelta(days=1)
        doc_rows = 0

        # Non-entity items per (period_tag, consolidation)
        for period_tag in ("CurrentYear", "Prior1Year"):
            p_end = period_end if period_tag == "CurrentYear" else prior_period_end
            for consolidation in ("Consolidated", "NonConsolidated"):
                extracted_values: dict[str, tuple[Decimal, str]] = {}
                for item_key, item_def in items.items():
                    if item_key in ENTITY_ITEMS:
                        continue
                    kind_tag = "Duration" if item_def.kind == "duration" else "Instant"
                    p_start = period_start if (period_tag == "CurrentYear" and item_def.kind == "duration") else None
                    split_date = filed_date if item_def.unit_kind == "perShare" else p_end

                    facts_map = bucket.get((period_tag, kind_tag, consolidation), {})
                    for cand_eid in mapping.get(item_key, {}).get(std_map_key, []):
                        resolved = _resolve_edinet_candidate(facts_map, cand_eid, item_def.unit_kind)
                        if resolved is None:
                            continue
                        actual_eid, raw_val, norm_unit = resolved
                        final_val = -raw_val if item_def.outflow_positive else raw_val
                        if final_val == 0:
                            final_val = Decimal("0")
                        used_elements.add(actual_eid)
                        extracted_values[item_key] = (final_val, norm_unit)
                        record_fact(
                            _make_fact_dict(
                                mapping_version=mapping_version,
                                symbol=symbol,
                                item=item_key,
                                period_start=p_start,
                                period_end=p_end,
                                split_basis_date=split_date,
                                value=final_val,
                                unit=norm_unit,
                                consolidation=consolidation,
                                standard=standard,
                                source="EDINET",
                                doc_id=doc_id,
                                form=doc_type_code,
                                element=actual_eid,
                                filed_date=filed_date,
                            )
                        )
                        doc_rows += 1
                        break

                # Derivation: GrossProfit = Revenue - CostOfRevenue when GrossProfit absent
                if "GrossProfit" not in extracted_values and "Revenue" in extracted_values and "CostOfRevenue" in extracted_values:
                    rev_val, rev_unit = extracted_values["Revenue"]
                    cost_val, cost_unit = extracted_values["CostOfRevenue"]
                    if rev_unit == cost_unit:
                        gp_val = rev_val - cost_val
                        record_fact(
                            _make_fact_dict(
                                mapping_version=mapping_version,
                                symbol=symbol,
                                item="GrossProfit",
                                period_start=period_start if period_tag == "CurrentYear" else None,
                                period_end=p_end,
                                split_basis_date=p_end,
                                value=gp_val,
                                unit=rev_unit,
                                consolidation=consolidation,
                                standard=standard,
                                source="EDINET",
                                doc_id=doc_id,
                                form=doc_type_code,
                                element=_ELEMENT_DERIVED_GROSS_PROFIT,
                                filed_date=filed_date,
                            )
                        )
                        doc_rows += 1

                # J-GAAP derivations
                if standard == "JGAAP":
                    inst_map = bucket.get((period_tag, "Instant", consolidation), {})
                    if "ShareholdersEquity" not in extracted_values:
                        na_hit = inst_map.get("jppfs_cor:NetAssets")
                        if na_hit is not None:
                            na_val, na_unit = na_hit
                            norm_na_unit = _normalize_edinet_unit(na_unit, "money")
                            if norm_na_unit is not None:
                                sub_hit = inst_map.get("jppfs_cor:SubscriptionRightsToShares")
                                nci_hit = inst_map.get("jppfs_cor:NonControllingInterests")
                                sub_val = sub_hit[0] if sub_hit is not None and sub_hit[1] == na_unit else Decimal("0")
                                nci_val = nci_hit[0] if nci_hit is not None and nci_hit[1] == na_unit else Decimal("0")
                                if sub_hit is not None:
                                    used_elements.add("jppfs_cor:SubscriptionRightsToShares")
                                if nci_hit is not None:
                                    used_elements.add("jppfs_cor:NonControllingInterests")
                                used_elements.add("jppfs_cor:NetAssets")
                                eq_val = na_val - sub_val - nci_val
                                record_fact(
                                    _make_fact_dict(
                                        mapping_version=mapping_version,
                                        symbol=symbol,
                                        item="ShareholdersEquity",
                                        period_start=None,
                                        period_end=p_end,
                                        split_basis_date=p_end,
                                        value=eq_val,
                                        unit=norm_na_unit,
                                        consolidation=consolidation,
                                        standard=standard,
                                        source="EDINET",
                                        doc_id=doc_id,
                                        form=doc_type_code,
                                        element=_ELEMENT_DERIVED_JGAAP_EQUITY,
                                        filed_date=filed_date,
                                    )
                                )
                                doc_rows += 1

                    if "CurrentPortionLongTermDebt" not in extracted_values:
                        loans_hit = inst_map.get("jppfs_cor:CurrentPortionOfLongTermLoansPayable")
                        bonds_hit = inst_map.get("jppfs_cor:CurrentPortionOfBonds")
                        parts = [h for h in (loans_hit, bonds_hit) if h is not None]
                        if parts:
                            part_unit = parts[0][1]
                            norm_part_unit = _normalize_edinet_unit(part_unit, "money")
                            if norm_part_unit is not None and all(h[1] == part_unit for h in parts):
                                total_cltd = sum((h[0] for h in parts), Decimal("0"))
                                if loans_hit is not None:
                                    used_elements.add("jppfs_cor:CurrentPortionOfLongTermLoansPayable")
                                if bonds_hit is not None:
                                    used_elements.add("jppfs_cor:CurrentPortionOfBonds")
                                record_fact(
                                    _make_fact_dict(
                                        mapping_version=mapping_version,
                                        symbol=symbol,
                                        item="CurrentPortionLongTermDebt",
                                        period_start=None,
                                        period_end=p_end,
                                        split_basis_date=p_end,
                                        value=total_cltd,
                                        unit=norm_part_unit,
                                        consolidation=consolidation,
                                        standard=standard,
                                        source="EDINET",
                                        doc_id=doc_id,
                                        form=doc_type_code,
                                        element=_ELEMENT_DERIVED_JGAAP_CURRENT_LT_DEBT,
                                        filed_date=filed_date,
                                    )
                                )
                                doc_rows += 1

            # Entity share-count items: NonConsolidated first, stored as Entity
            for item_key in sorted(ENTITY_ITEMS):
                item_def = items[item_key]
                placed = False
                for consol_pref in ("NonConsolidated", "Consolidated"):
                    facts_map = bucket.get((period_tag, "Instant", consol_pref), {})
                    for cand_eid in mapping.get(item_key, {}).get(std_map_key, []):
                        resolved = _resolve_edinet_candidate(facts_map, cand_eid, item_def.unit_kind)
                        if resolved is None:
                            continue
                        actual_eid, raw_val, norm_unit = resolved
                        used_elements.add(actual_eid)
                        record_fact(
                            _make_fact_dict(
                                mapping_version=mapping_version,
                                symbol=symbol,
                                item=item_key,
                                period_start=None,
                                period_end=p_end,
                                split_basis_date=p_end,
                                value=raw_val,
                                unit=norm_unit,
                                consolidation="Entity",
                                standard=standard,
                                source="EDINET",
                                doc_id=doc_id,
                                form=doc_type_code,
                                element=actual_eid,
                                filed_date=filed_date,
                            )
                        )
                        doc_rows += 1
                        placed = True
                        break
                    if placed:
                        break

        unmapped.update(candidate_unmapped - used_elements)
        doc_reports.append(
            {
                "source": "EDINET",
                "line": line_no,
                "symbol": symbol,
                "docId": doc_id,
                "standard": standard,
                "status": "accepted",
                "rowsExtracted": doc_rows,
            }
        )

    return facts, doc_reports, rows_per_item, sorted(unmapped)


def _load_company_tickers(tickers_path: Path) -> dict[int, str]:
    """Load SEC company_tickers.json into {cik_int: canonical_symbol}, keeping first entry per CIK (e.g., BRK-B)."""
    payload = json.loads(tickers_path.read_text(encoding="utf-8"))
    entries = payload.values() if isinstance(payload, dict) else payload
    if not isinstance(entries, (list, type({}.values()))):
        raise ValueError(f"Unsupported company_tickers.json structure in {tickers_path}")

    cik_to_symbol: dict[int, str] = {}
    for entry in entries:
        if not isinstance(entry, dict):
            continue
        raw_cik = entry.get("cik_str")
        raw_ticker = entry.get("ticker")
        if not isinstance(raw_cik, int) or not isinstance(raw_ticker, str):
            continue
        canonical = validate_and_canonicalize_ticker(raw_ticker, auto_suffix_japanese_code=False)
        if canonical is None:
            continue
        cik_to_symbol.setdefault(raw_cik, canonical)
    return cik_to_symbol


def _read_companyfacts_json(path: Path) -> dict:
    if path.name.lower().endswith(".json.gz"):
        with gzip.open(path, "rt", encoding="utf-8") as handle:
            return json.load(handle, parse_float=Decimal)
    return json.loads(path.read_text(encoding="utf-8"), parse_float=Decimal)


def _extract_edgar_dir(
    edgar_dir: Path,
    tickers_path: Path,
    items: dict[str, ItemDefinition],
    mapping_version: int,
    mapping: dict[str, dict[str, list[str]]],
    ticker_filter: set[str] | None,
    files_override: Sequence[Path] | None = None,
) -> tuple[list[dict], list[dict], dict[str, int], list[str]]:
    """Extract facts from SEC companyfacts files. Returns (facts, doc_reports, rows_per_item, unmapped_elements)."""
    cik_map = _load_company_tickers(tickers_path)
    if files_override is not None:
        files = sorted(files_override, key=lambda p: p.name)
    else:
        files = sorted(
            [
                p
                for p in edgar_dir.iterdir()
                if p.is_file() and (p.name.lower().endswith(".json") or p.name.lower().endswith(".json.gz")) and p.resolve() != tickers_path.resolve()
            ],
            key=lambda p: p.name,
        )

    facts: list[dict] = []
    doc_reports: list[dict] = []
    rows_per_item: dict[str, int] = {}
    unmapped: set[str] = set()
    used_elements: set[str] = set()

    def record_fact(fact: dict) -> None:
        facts.append(fact)
        rows_per_item[fact["item"]] = rows_per_item.get(fact["item"], 0) + 1

    for cf_path in files:
        try:
            payload = _read_companyfacts_json(cf_path)
        except Exception as exc:
            doc_reports.append({"source": "EDGAR", "file": str(cf_path), "status": "rejected", "reason": f"Failed to read JSON: {exc}"})
            continue

        raw_cik = payload.get("cik")
        try:
            cik_int = int(raw_cik)
        except (TypeError, ValueError):
            doc_reports.append({"source": "EDGAR", "file": str(cf_path), "status": "rejected", "reason": f"Invalid cik: {raw_cik!r}"})
            continue

        symbol = cik_map.get(cik_int)
        if symbol is None:
            doc_reports.append({"source": "EDGAR", "file": str(cf_path), "cik": cik_int, "status": "rejected", "reason": f"CIK {cik_int} not found in company_tickers.json"})
            continue

        if ticker_filter is not None and symbol not in ticker_filter:
            continue

        facts_root = payload.get("facts")
        if not isinstance(facts_root, dict):
            doc_reports.append({"source": "EDGAR", "file": str(cf_path), "symbol": symbol, "status": "rejected", "reason": "Missing facts object"})
            continue

        us_gaap = facts_root.get("us-gaap", {})
        dei_ns = facts_root.get("dei", {})
        if not isinstance(us_gaap, dict):
            us_gaap = {}
        if not isinstance(dei_ns, dict):
            dei_ns = {}

        # Pass 1: discover annual duration period ends and per-accession fiscal year end (NEVER use fy/fp!)
        annual_ends: set[datetime.date] = set()
        accession_fy_end: dict[str, datetime.date] = {}
        duration_entries: dict[tuple[str, datetime.date, str], list[tuple[datetime.date, datetime.date, str, Decimal, str]]] = {}
        raw_instant_entries: list[tuple[str, str, datetime.date, str, datetime.date, str, Decimal]] = []
        candidate_unmapped: set[str] = set()

        for tag_name, tag_body in us_gaap.items():
            if not isinstance(tag_body, dict):
                continue
            eid = f"us-gaap:{tag_name}"
            units_map = tag_body.get("units", {})
            if not isinstance(units_map, dict):
                continue
            has_annual_entry = False
            for unit_name, entries in units_map.items():
                if not isinstance(entries, list):
                    continue
                for ent in entries:
                    if not isinstance(ent, dict):
                        continue
                    form = ent.get("form")
                    if form not in _SEC_ANNUAL_FORMS:
                        continue
                    accn = ent.get("accn")
                    filed_date = _parse_iso_date(ent.get("filed"))
                    end_date = _parse_iso_date(ent.get("end"))
                    val = _parse_decimal(ent.get("val"))
                    if not isinstance(accn, str) or not accn.strip() or filed_date is None or end_date is None or val is None:
                        continue
                    if end_date > filed_date:
                        continue
                    has_annual_entry = True
                    start_raw = ent.get("start")
                    if start_raw is not None:
                        start_date = _parse_iso_date(start_raw)
                        if start_date is None:
                            continue
                        dur_days = (end_date - start_date).days + 1
                        if 350 <= dur_days <= 380:
                            annual_ends.add(end_date)
                            prev_accn_end = accession_fy_end.get(accn)
                            if prev_accn_end is None or end_date > prev_accn_end:
                                accession_fy_end[accn] = end_date
                            duration_entries.setdefault((accn, end_date, eid), []).append(
                                (start_date, filed_date, form, val, unit_name)
                            )
                    else:
                        raw_instant_entries.append((accn, eid, end_date, unit_name, filed_date, form, val))
            if has_annual_entry and _should_flag_unmapped(eid, ("us-gaap",)):
                candidate_unmapped.add(eid)

        # Pass 2: index instant facts whose end matches an annual duration end
        instant_entries: dict[tuple[str, datetime.date, str], list[tuple[datetime.date, str, Decimal, str]]] = {}
        for accn, eid, end_date, unit_name, filed_date, form, val in raw_instant_entries:
            if end_date not in annual_ends:
                continue
            instant_entries.setdefault((accn, end_date, eid), []).append((filed_date, form, val, unit_name))

        # Index dei:EntityCommonStockSharesOutstanding by (accn, accession_fy_end[accn])
        dei_shares: dict[tuple[str, datetime.date], tuple[datetime.date, datetime.date, str, Decimal, str]] = {}
        dei_shares_body = dei_ns.get("EntityCommonStockSharesOutstanding", {})
        if isinstance(dei_shares_body, dict):
            for unit_name, entries in dei_shares_body.get("units", {}).items():
                if unit_name != "shares" or not isinstance(entries, list):
                    continue
                for ent in entries:
                    if not isinstance(ent, dict):
                        continue
                    form = ent.get("form")
                    if form not in _SEC_ANNUAL_FORMS:
                        continue
                    accn = ent.get("accn")
                    filed_date = _parse_iso_date(ent.get("filed"))
                    basis_date = _parse_iso_date(ent.get("end"))
                    val = _parse_decimal(ent.get("val"))
                    if not isinstance(accn, str) or filed_date is None or basis_date is None or val is None:
                        continue
                    if basis_date > filed_date:
                        continue
                    fy_end = accession_fy_end.get(accn)
                    if fy_end is None or fy_end > filed_date:
                        continue
                    prev = dei_shares.get((accn, fy_end))
                    if prev is None or basis_date > prev[0]:
                        dei_shares[(accn, fy_end)] = (basis_date, filed_date, form, val, unit_name)

        all_accn_periods = sorted(
            {(accn, p_end) for accn, p_end, _ in duration_entries}
            | {(accn, p_end) for accn, p_end, _ in instant_entries}
            | set(dei_shares.keys()),
            key=lambda x: (x[1], x[0]),
        )

        file_rows = 0
        for accn, p_end in all_accn_periods:
            extracted_values: dict[str, tuple[Decimal, str]] = {}
            sample_filed: datetime.date | None = None
            sample_form: str | None = None

            for item_key, item_def in items.items():
                if item_key == "SharesIssued":
                    dei_hit = dei_shares.get((accn, p_end))
                    if dei_hit is not None:
                        basis_date, f_date, form, val, unit_name = dei_hit
                        used_elements.add("dei:EntityCommonStockSharesOutstanding")
                        sample_filed = sample_filed or f_date
                        sample_form = sample_form or form
                        record_fact(
                            _make_fact_dict(
                                mapping_version=mapping_version,
                                symbol=symbol,
                                item="SharesIssued",
                                period_start=None,
                                period_end=p_end,
                                split_basis_date=basis_date,
                                value=val,
                                unit=unit_name,
                                consolidation="Entity",
                                standard="USGAAP",
                                source="EDGAR",
                                doc_id=accn,
                                form=form,
                                element="dei:EntityCommonStockSharesOutstanding",
                                filed_date=f_date,
                            )
                        )
                        file_rows += 1
                    continue

                if item_key in ENTITY_ITEMS:
                    continue

                for cand_eid in mapping.get(item_key, {}).get("usgaap", []):
                    matched_entry = None
                    if item_def.kind == "duration":
                        for d_hit in duration_entries.get((accn, p_end, cand_eid), []):
                            if import_fundamentals._is_valid_unit(d_hit[4], item_def.unit_kind):
                                p_start, f_date, form, val, unit_name = d_hit
                                split_date = f_date if item_def.unit_kind == "perShare" else p_end
                                matched_entry = (p_start, f_date, form, val, unit_name, split_date)
                                break
                    else:
                        for i_hit in instant_entries.get((accn, p_end, cand_eid), []):
                            if import_fundamentals._is_valid_unit(i_hit[3], item_def.unit_kind):
                                f_date, form, val, unit_name = i_hit
                                matched_entry = (None, f_date, form, val, unit_name, p_end)
                                break

                    if matched_entry is None:
                        continue
                    p_start, f_date, form, val, unit_name, split_date = matched_entry

                    used_elements.add(cand_eid)
                    sample_filed = sample_filed or f_date
                    sample_form = sample_form or form
                    extracted_values[item_key] = (val, unit_name)
                    record_fact(
                        _make_fact_dict(
                            mapping_version=mapping_version,
                            symbol=symbol,
                            item=item_key,
                            period_start=p_start,
                            period_end=p_end,
                            split_basis_date=split_date,
                            value=val,
                            unit=unit_name,
                            consolidation="Consolidated",
                            standard="USGAAP",
                            source="EDGAR",
                            doc_id=accn,
                            form=form,
                            element=cand_eid,
                            filed_date=f_date,
                        )
                    )
                    file_rows += 1
                    break

            # Derivation 1: GrossProfit = Revenue - CostOfRevenue when absent
            if (
                "GrossProfit" not in extracted_values
                and "Revenue" in extracted_values
                and "CostOfRevenue" in extracted_values
                and sample_filed is not None
                and sample_form is not None
            ):
                rev_val, rev_unit = extracted_values["Revenue"]
                cost_val, cost_unit = extracted_values["CostOfRevenue"]
                if rev_unit == cost_unit:
                    # Find a duration start date from Revenue or CostOfRevenue in this accession/period
                    rev_start = None
                    for cand_eid in mapping.get("Revenue", {}).get("usgaap", []):
                        for d_hit in duration_entries.get((accn, p_end, cand_eid), []):
                            if d_hit[4] == rev_unit:
                                rev_start = d_hit[0]
                                break
                        if rev_start is not None:
                            break
                    record_fact(
                        _make_fact_dict(
                            mapping_version=mapping_version,
                            symbol=symbol,
                            item="GrossProfit",
                            period_start=rev_start,
                            period_end=p_end,
                            split_basis_date=p_end,
                            value=rev_val - cost_val,
                            unit=rev_unit,
                            consolidation="Consolidated",
                            standard="USGAAP",
                            source="EDGAR",
                            doc_id=accn,
                            form=sample_form,
                            element=_ELEMENT_DERIVED_GROSS_PROFIT,
                            filed_date=sample_filed,
                        )
                    )
                    file_rows += 1

            # Derivation 2 (U-26): TotalLiabilities = Assets - TotalEquity - TemporaryEquity when Liabilities absent
            if "TotalLiabilities" not in extracted_values and "TotalAssets" in extracted_values:
                assets_val, assets_unit = extracted_values["TotalAssets"]

                def _first_instant(eid: str):
                    for hit in instant_entries.get((accn, p_end, eid), []):
                        if hit[3] == assets_unit:
                            return hit
                    return None

                incl_nci_hit = _first_instant("us-gaap:StockholdersEquityIncludingPortionAttributableToNoncontrollingInterest")
                total_equity_val: Decimal | None = None
                eq_filed: datetime.date | None = sample_filed
                eq_form: str | None = sample_form

                if incl_nci_hit is not None:
                    total_equity_val = incl_nci_hit[2]
                    eq_filed, eq_form = incl_nci_hit[0], incl_nci_hit[1]
                    used_elements.add("us-gaap:StockholdersEquityIncludingPortionAttributableToNoncontrollingInterest")
                else:
                    sh_hit = _first_instant("us-gaap:StockholdersEquity")
                    if sh_hit is not None:
                        nci_hit = _first_instant("us-gaap:MinorityInterest")
                        nci_val = nci_hit[2] if nci_hit is not None else Decimal("0")
                        if nci_hit is not None:
                            used_elements.add("us-gaap:MinorityInterest")
                        used_elements.add("us-gaap:StockholdersEquity")
                        total_equity_val = sh_hit[2] + nci_val
                        eq_filed, eq_form = sh_hit[0], sh_hit[1]

                if total_equity_val is not None and eq_filed is not None and eq_form is not None:
                    temp_all_hit = _first_instant(
                        "us-gaap:TemporaryEquityCarryingAmountIncludingPortionAttributableToNoncontrollingInterests"
                    )
                    if temp_all_hit is not None:
                        temp_equity_val = temp_all_hit[2]
                        used_elements.add(
                            "us-gaap:TemporaryEquityCarryingAmountIncludingPortionAttributableToNoncontrollingInterests"
                        )
                    else:
                        temp_parent = _first_instant("us-gaap:TemporaryEquityCarryingAmountAttributableToParent")
                        temp_nci = _first_instant("us-gaap:RedeemableNoncontrollingInterestEquityCarryingAmount")
                        temp_equity_val = Decimal("0")
                        if temp_parent is not None:
                            temp_equity_val += temp_parent[2]
                            used_elements.add("us-gaap:TemporaryEquityCarryingAmountAttributableToParent")
                        if temp_nci is not None:
                            temp_equity_val += temp_nci[2]
                            used_elements.add("us-gaap:RedeemableNoncontrollingInterestEquityCarryingAmount")

                    derived_liab = assets_val - total_equity_val - temp_equity_val
                    record_fact(
                        _make_fact_dict(
                            mapping_version=mapping_version,
                            symbol=symbol,
                            item="TotalLiabilities",
                            period_start=None,
                            period_end=p_end,
                            split_basis_date=p_end,
                            value=derived_liab,
                            unit=assets_unit,
                            consolidation="Consolidated",
                            standard="USGAAP",
                            source="EDGAR",
                            doc_id=accn,
                            form=eq_form,
                            element=_ELEMENT_DERIVED_U26_LIABILITIES,
                            filed_date=eq_filed,
                        )
                    )
                    file_rows += 1

        unmapped.update(candidate_unmapped - used_elements)
        doc_reports.append(
            {
                "source": "EDGAR",
                "file": str(cf_path),
                "symbol": symbol,
                "cik": cik_int,
                "status": "accepted",
                "rowsExtracted": file_rows,
            }
        )

    return facts, doc_reports, rows_per_item, sorted(unmapped)


def _atomic_write_jsonl(output_path: Path, facts: Sequence[dict]) -> None:
    output_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = output_path.with_name(f"{output_path.name}.tmp")
    try:
        with tmp_path.open("w", encoding="utf-8", newline="\n") as handle:
            for fact in facts:
                handle.write(json.dumps(fact, ensure_ascii=False))
                handle.write("\n")
        os.replace(tmp_path, output_path)
    finally:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass


def run_extraction(
    *,
    output_path: str | Path,
    edinet_manifest: str | Path | None = None,
    edgar_dir: str | Path | None = None,
    edgar_tickers: str | Path | None = None,
    tickers: Sequence[str] | None = None,
    do_import: bool = False,
    dry_run: bool = False,
    data_root: str | Path = DEFAULT_DATA_ROOT,
    emit_progress: bool = True,
) -> tuple[int, dict]:
    """Run offline extraction and optional import. Returns (exit_code, report_dict)."""
    if edinet_manifest is None and edgar_dir is None:
        return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": "At least one of --edinet-manifest or --edgar-dir is required."}
    if (edgar_dir is None) != (edgar_tickers is None):
        return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": "--edgar-dir and --edgar-tickers must be provided together."}

    ticker_filter: set[str] | None = None
    if tickers is not None:
        ticker_filter = set()
        for raw_t in tickers:
            canon = validate_and_canonicalize_ticker(raw_t, auto_suffix_japanese_code=True)
            if canon is None:
                return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": f"Invalid ticker in --ticker: {raw_t!r}"}
            ticker_filter.add(canon)

    if edinet_manifest is not None:
        mp = Path(edinet_manifest)
        if not mp.exists() or not mp.is_file():
            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": f"EDINET manifest not found: {mp}"}
    if edgar_dir is not None:
        ed = Path(edgar_dir)
        et = Path(edgar_tickers)  # type: ignore[arg-type]
        if not ed.exists() or not ed.is_dir():
            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": f"EDGAR directory not found: {ed}"}
        if not et.exists() or not et.is_file():
            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": f"EDGAR tickers file not found: {et}"}

    if emit_progress:
        print("PROGRESS:0", flush=True)

    items = load_item_definitions()
    mapping_version, mapping = load_mapping()

    all_facts: list[dict] = []
    all_docs: list[dict] = []
    rows_per_item: dict[str, int] = {}
    unmapped_all: set[str] = set()

    if edinet_manifest is not None:
        try:
            e_facts, e_docs, e_counts, e_unmapped = _extract_edinet_manifest(
                Path(edinet_manifest), items, mapping_version, mapping, ticker_filter
            )
        except (OSError, UnicodeDecodeError, ValueError) as exc:
            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": str(exc)}
        all_facts.extend(e_facts)
        all_docs.extend(e_docs)
        for k, v in e_counts.items():
            rows_per_item[k] = rows_per_item.get(k, 0) + v
        unmapped_all.update(e_unmapped)

    if emit_progress:
        print("PROGRESS:50", flush=True)

    if edgar_dir is not None and edgar_tickers is not None:
        try:
            s_facts, s_docs, s_counts, s_unmapped = _extract_edgar_dir(
                Path(edgar_dir), Path(edgar_tickers), items, mapping_version, mapping, ticker_filter
            )
        except (OSError, UnicodeDecodeError, ValueError, json.JSONDecodeError) as exc:
            return import_fundamentals.EXIT_USAGE_OR_INPUT, {"error": str(exc)}
        all_facts.extend(s_facts)
        all_docs.extend(s_docs)
        for k, v in s_counts.items():
            rows_per_item[k] = rows_per_item.get(k, 0) + v
        unmapped_all.update(s_unmapped)

    out_path = Path(output_path)
    _atomic_write_jsonl(out_path, all_facts)

    report: dict = {
        "schemaVersion": SCHEMA_VERSION,
        "mappingVersion": mapping_version,
        "output": str(out_path),
        "summary": {
            "documentsAccepted": sum(1 for d in all_docs if d["status"] == "accepted"),
            "documentsRejected": sum(1 for d in all_docs if d["status"] == "rejected"),
            "rowsExtracted": len(all_facts),
        },
        "rowsPerItem": dict(sorted(rows_per_item.items())),
        "documents": all_docs,
        "unmappedElements": sorted(unmapped_all),
    }

    exit_code = import_fundamentals.EXIT_OK
    if do_import:
        imp_code, imp_report = import_fundamentals.run_import(
            [out_path],
            data_root=data_root,
            dry_run=dry_run,
            emit_progress=False,
        )
        report["importResult"] = imp_report
        exit_code = imp_code

    if emit_progress:
        print("PROGRESS:100", flush=True)

    return exit_code, report


def _build_arg_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Extract annual fundamental facts from local EDINET CSV ZIPs and SEC companyfacts JSON."
    )
    parser.add_argument("--edinet-manifest", default=None, help="Path to EDINET manifest JSONL.")
    parser.add_argument("--edgar-dir", default=None, help="Directory containing SEC companyfacts JSON/JSON.GZ files.")
    parser.add_argument("--edgar-tickers", default=None, help="Path to SEC company_tickers.json.")
    parser.add_argument("--ticker", default=None, help="Optional comma-separated ticker filter.")
    parser.add_argument("--output", required=True, help="Output JSONL path (Path A format).")
    parser.add_argument("--import", dest="do_import", action="store_true", help="Hand output JSONL to import_fundamentals.py.")
    parser.add_argument("--dry-run", action="store_true", help="Forwarded to import_fundamentals.py when --import is set.")
    parser.add_argument("--data-root", default=DEFAULT_DATA_ROOT, help="Base Data directory for --import.")
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    parser = _build_arg_parser()
    args = parser.parse_args(argv)
    tickers = [t.strip() for t in args.ticker.split(",") if t.strip()] if args.ticker else None
    exit_code, report = run_extraction(
        output_path=args.output,
        edinet_manifest=args.edinet_manifest,
        edgar_dir=args.edgar_dir,
        edgar_tickers=args.edgar_tickers,
        tickers=tickers,
        do_import=args.do_import,
        dry_run=args.dry_run,
        data_root=args.data_root,
        emit_progress=True,
    )
    print(json.dumps(report, ensure_ascii=False, indent=2), flush=True)
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
