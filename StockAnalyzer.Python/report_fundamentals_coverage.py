"""Coverage measurement report for the PIT fundamentals Parquet store (Section 4.3, Gate V-1).

Reads Data/Fundamentals/*.facts.parquet (and optionally Data/Metadata/*.meta.parquet for sector)
without network access and without modifying the store.
"""

from __future__ import annotations

import argparse
from collections import defaultdict
import datetime
from decimal import Decimal
import json
from pathlib import Path
import sys
from typing import Sequence

import pyarrow.parquet as pq

_SCRIPT_DIR = str(Path(__file__).resolve().parent)
if _SCRIPT_DIR not in sys.path:
    sys.path.insert(0, _SCRIPT_DIR)

from fundamentals_store import (  # noqa: E402
    DEFAULT_DATA_ROOT,
    FACTS_SUFFIX,
    SCHEMA_VERSION,
    FactRecord,
    atomic_write_json,
    get_store_dir,
    read_symbol_facts,
)
from symbol_validator import resolve_parquet_path  # noqa: E402

DEBT_ITEMS = ("ShortTermDebt", "CurrentPortionLongTermDebt", "LongTermDebt", "BondsPayable")
DEBT_FLOW_ITEMS = (
    "ShortTermDebtNetChange",
    "LongTermDebtProceeds",
    "LongTermDebtRepayments",
    "BondProceeds",
    "BondRepayments",
)
U26_DERIVED_ELEMENT = "derived:Assets-Equity"
DEBT_CHANGE_TOLERANCE = Decimal("0.005")
V1_US_SWITCH_THRESHOLD = Decimal("0.10")


def _read_sector(metadata_dir: Path, symbol: str) -> str | None:
    if not metadata_dir.is_dir():
        return None
    meta_path = resolve_parquet_path(str(metadata_dir), symbol, ".meta.parquet")
    if meta_path is None:
        return None
    try:
        table = pq.read_table(meta_path, columns=["sector"])
    except Exception:
        return None
    if table.num_rows == 0 or "sector" not in table.column_names:
        return None
    val = table.column("sector")[0].as_py()
    return val.strip() if isinstance(val, str) and val.strip() else None


def _is_financial_sector(sector: str | None) -> bool:
    return sector is not None and sector.strip().lower() == "financial services"


def _classify_market(symbol: str, effective_records: Sequence[FactRecord]) -> str:
    sources = {r.source for r in effective_records}
    if "EDINET" in sources and "EDGAR" not in sources:
        return "JP"
    if "EDGAR" in sources and "EDINET" not in sources:
        return "US"
    if effective_records:
        latest = max(effective_records, key=lambda r: (r.filed_date, r.period_end, r.ingested_at))
        if latest.source == "EDINET":
            return "JP"
        if latest.source == "EDGAR":
            return "US"
    if symbol.endswith("-T"):
        return "JP"
    return "OTHER"


def _effective_facts(records: Sequence[FactRecord], as_of_date: datetime.date | None) -> list[FactRecord]:
    """Keep filed_date <= as_of_date (if given) and highest mapping_version per doc_id."""
    visible = [r for r in records if as_of_date is None or r.filed_date <= as_of_date]
    max_mv_by_doc: dict[str, int] = {}
    for rec in visible:
        prev = max_mv_by_doc.get(rec.doc_id)
        if prev is None or rec.mapping_version > prev:
            max_mv_by_doc[rec.doc_id] = rec.mapping_version
    return [rec for rec in visible if rec.mapping_version == max_mv_by_doc[rec.doc_id]]


def _resolve_period_items(effective: Sequence[FactRecord], period_end: datetime.date) -> dict[str, FactRecord]:
    """Apply Section 5 Steps 6-7 to pick one winning FactRecord per item at period_end."""
    at_period = [r for r in effective if r.period_end == period_end]
    has_consolidated = any(r.consolidation == "Consolidated" for r in at_period)
    preferred_scope = "Consolidated" if has_consolidated else "NonConsolidated"

    winners: dict[str, FactRecord] = {}
    for rec in at_period:
        if rec.consolidation != preferred_scope and rec.consolidation != "Entity":
            continue
        prev = winners.get(rec.item)
        if prev is None or (rec.filed_date, rec.doc_id, rec.ingested_at) > (
            prev.filed_date,
            prev.doc_id,
            prev.ingested_at,
        ):
            winners[rec.item] = rec
    return winners


def _consecutive_fy_count(fy_ends_desc: Sequence[datetime.date]) -> int:
    """Count consecutive annual period_ends starting from FY[0] using 350..380 day gaps."""
    if not fy_ends_desc:
        return 0
    count = 1
    for prev_end, next_end in zip(fy_ends_desc, fy_ends_desc[1:]):
        gap = (prev_end - next_end).days
        if 350 <= gap <= 380:
            count += 1
        else:
            break
    return count


def _compute_total_debt(period_items: dict[str, FactRecord]) -> Decimal | None:
    """Compute TotalDebt at one fiscal year using U-24 zero substitution when TotalLiabilities exists."""
    present_debt = [period_items[item].value for item in DEBT_ITEMS if item in period_items]
    if "TotalLiabilities" in period_items:
        return sum(present_debt, Decimal("0"))
    if present_debt:
        return sum(present_debt, Decimal("0"))
    return None


def _empty_market_bucket() -> dict:
    return {
        "symbolCount": 0,
        "nonFinancialCount": 0,
        "missingOperatingIncomeLatest": {"count": 0, "symbols": []},
        "missingSharesIssuedLatest": {"count": 0, "symbols": []},
        "debtFlowCoverage": {
            "pCount": 0,
            "mCount": 0,
            "mChangedCount": 0,
            "mFlatCount": 0,
            "mOverP": None,
            "mChangedOverP": None,
            "pSymbols": [],
            "mSymbols": [],
            "mChangedSymbols": [],
            "mFlatSymbols": [],
        },
        "u26Derived": {"rowCount": 0, "symbolCount": 0, "symbols": []},
        "consecutiveTotalAssets": {
            "atLeast3YearsCount": 0,
            "atLeast10YearsCount": 0,
            "atLeast3YearsSymbols": [],
            "atLeast10YearsSymbols": [],
        },
    }


def build_coverage_report(
    data_root: str | Path = DEFAULT_DATA_ROOT,
    metadata_root: str | Path | None = None,
    as_of_date: datetime.date | None = None,
) -> dict:
    """Compute per-market coverage metrics strictly from the stored Parquet files."""
    base_data_root = Path(data_root).resolve()
    store_dir = get_store_dir(base_data_root)
    meta_dir = Path(metadata_root).resolve() if metadata_root is not None else (base_data_root / "Metadata")

    markets: dict[str, dict] = defaultdict(_empty_market_bucket)
    parquet_files = sorted(store_dir.glob(f"*{FACTS_SUFFIX}")) if store_dir.is_dir() else []

    for pf in parquet_files:
        symbol = pf.name[: -len(FACTS_SUFFIX)]
        records = read_symbol_facts(pf)
        effective = _effective_facts(records, as_of_date)
        market = _classify_market(symbol, effective)
        bucket = markets[market]
        bucket["symbolCount"] += 1

        sector = _read_sector(meta_dir, symbol)
        is_financial = _is_financial_sector(sector)
        if not is_financial:
            bucket["nonFinancialCount"] += 1

        u26_rows = sum(1 for r in effective if r.element == U26_DERIVED_ELEMENT)
        if u26_rows > 0:
            bucket["u26Derived"]["rowCount"] += u26_rows
            bucket["u26Derived"]["symbolCount"] += 1
            bucket["u26Derived"]["symbols"].append(symbol)

        fy_ends = sorted(
            {r.period_end for r in effective if r.item == "TotalAssets"},
            reverse=True,
        )
        consec_years = _consecutive_fy_count(fy_ends)
        if consec_years >= 3:
            bucket["consecutiveTotalAssets"]["atLeast3YearsCount"] += 1
            bucket["consecutiveTotalAssets"]["atLeast3YearsSymbols"].append(symbol)
        if consec_years >= 10:
            bucket["consecutiveTotalAssets"]["atLeast10YearsCount"] += 1
            bucket["consecutiveTotalAssets"]["atLeast10YearsSymbols"].append(symbol)

        if not fy_ends:
            if not is_financial:
                bucket["missingOperatingIncomeLatest"]["count"] += 1
                bucket["missingOperatingIncomeLatest"]["symbols"].append(symbol)
            bucket["missingSharesIssuedLatest"]["count"] += 1
            bucket["missingSharesIssuedLatest"]["symbols"].append(symbol)
            continue

        t_items = _resolve_period_items(effective, fy_ends[0])
        if not is_financial and "OperatingIncome" not in t_items:
            bucket["missingOperatingIncomeLatest"]["count"] += 1
            bucket["missingOperatingIncomeLatest"]["symbols"].append(symbol)

        if "SharesIssued" not in t_items:
            bucket["missingSharesIssuedLatest"]["count"] += 1
            bucket["missingSharesIssuedLatest"]["symbols"].append(symbol)

        if is_financial:
            continue

        has_t1 = len(fy_ends) >= 2 and 350 <= (fy_ends[0] - fy_ends[1]).days <= 380
        t1_items = _resolve_period_items(effective, fy_ends[1]) if has_t1 else {}

        debt_t = _compute_total_debt(t_items)
        debt_t1 = _compute_total_debt(t1_items) if has_t1 else None

        in_p = (debt_t is not None and debt_t > 0) or (debt_t1 is not None and debt_t1 > 0)
        if not in_p:
            continue

        debt_cov = bucket["debtFlowCoverage"]
        debt_cov["pCount"] += 1
        debt_cov["pSymbols"].append(symbol)

        has_any_debt_flow = any(item in t_items for item in DEBT_FLOW_ITEMS)
        if has_any_debt_flow:
            continue

        debt_cov["mCount"] += 1
        debt_cov["mSymbols"].append(symbol)

        assets_t = t_items["TotalAssets"].value if "TotalAssets" in t_items else None
        if debt_t is None or debt_t1 is None or assets_t is None:
            is_changed = True
        else:
            diff = abs(debt_t - debt_t1)
            threshold = DEBT_CHANGE_TOLERANCE * assets_t
            is_changed = diff > threshold if assets_t > 0 else diff > 0

        if is_changed:
            debt_cov["mChangedCount"] += 1
            debt_cov["mChangedSymbols"].append(symbol)
        else:
            debt_cov["mFlatCount"] += 1
            debt_cov["mFlatSymbols"].append(symbol)

    # Finalize ratios
    for market_name, bucket in markets.items():
        debt_cov = bucket["debtFlowCoverage"]
        p_count = debt_cov["pCount"]
        if p_count > 0:
            debt_cov["mOverP"] = float(Decimal(debt_cov["mCount"]) / Decimal(p_count))
            debt_cov["mChangedOverP"] = float(Decimal(debt_cov["mChangedCount"]) / Decimal(p_count))

    us_debt = markets.get("US", _empty_market_bucket())["debtFlowCoverage"]
    us_p = us_debt["pCount"]
    us_m_changed = us_debt["mChangedCount"]
    recommend_b = us_p > 0 and (Decimal(us_m_changed) / Decimal(us_p)) > V1_US_SWITCH_THRESHOLD

    jp_debt = markets.get("JP", _empty_market_bucket())["debtFlowCoverage"]

    return {
        "schemaVersion": SCHEMA_VERSION,
        "asOfDate": as_of_date.isoformat() if as_of_date is not None else None,
        "storeDir": str(store_dir),
        "markets": {k: markets[k] for k in sorted(markets.keys())},
        "gateV1": {
            "usPCount": us_p,
            "usMChangedCount": us_m_changed,
            "usMChangedOverP": us_debt["mChangedOverP"],
            "threshold": float(V1_US_SWITCH_THRESHOLD),
            "recommendSwitchToB": recommend_b,
            "recommendedU11": "B" if recommend_b else "A",
            "jpReport": {
                "pCount": jp_debt["pCount"],
                "mCount": jp_debt["mCount"],
                "mChangedCount": jp_debt["mChangedCount"],
                "mChangedSymbols": jp_debt["mChangedSymbols"],
                "mFlatCount": jp_debt["mFlatCount"],
                "mFlatSymbols": jp_debt["mFlatSymbols"],
            },
        },
    }


def _build_arg_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Measure coverage metrics over Data/Fundamentals/*.facts.parquet (Gate V-1)."
    )
    parser.add_argument(
        "--data-root",
        default=DEFAULT_DATA_ROOT,
        help="Base Data directory containing Fundamentals/ and Metadata/ (defaults to repository Data/).",
    )
    parser.add_argument(
        "--metadata-root",
        default=None,
        help="Optional Metadata directory override (defaults to <data-root>/Metadata).",
    )
    parser.add_argument(
        "--as-of-date",
        default=None,
        help="Optional yyyy-MM-dd filing cutoff date.",
    )
    parser.add_argument(
        "--output",
        default=None,
        help="Optional output JSON file path.",
    )
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    parser = _build_arg_parser()
    args = parser.parse_args(argv)

    as_of: datetime.date | None = None
    if args.as_of_date is not None:
        try:
            as_of = datetime.date.fromisoformat(args.as_of_date)
        except ValueError:
            parser.error(f"Invalid --as-of-date: {args.as_of_date!r} (expected yyyy-MM-dd)")

    print("PROGRESS:0", flush=True)
    report = build_coverage_report(
        data_root=args.data_root,
        metadata_root=args.metadata_root,
        as_of_date=as_of,
    )
    if args.output:
        atomic_write_json(Path(args.output), report)
    print("PROGRESS:100", flush=True)
    print(json.dumps(report, ensure_ascii=False, indent=2), flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
