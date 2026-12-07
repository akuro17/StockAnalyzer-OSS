"""Tests for Run 3 PIT fundamentals coverage measurement and Gate V-1."""

from __future__ import annotations

import ast
import datetime
import json
from pathlib import Path
import subprocess
import sys

import pyarrow as pa
import pyarrow.parquet as pq
import pytest

ROOT = Path(__file__).resolve().parents[1]
PYTHON_DIR = ROOT / "StockAnalyzer.Python"
if str(PYTHON_DIR) not in sys.path:
    sys.path.insert(0, str(PYTHON_DIR))

import import_fundamentals  # noqa: E402
import report_fundamentals_coverage as cov  # noqa: E402

FIXED_TODAY = datetime.date(2026, 7, 1)
FIXED_NOW = datetime.datetime(2026, 7, 1, 12, 0, 0)


def _write_meta_sector(meta_dir: Path, symbol: str, sector: str) -> None:
    meta_dir.mkdir(parents=True, exist_ok=True)
    table = pa.table({"sector": pa.array([sector], type=pa.string())})
    pq.write_table(table, meta_dir / f"{symbol}.meta.parquet")


def _fact(
    *,
    symbol: str,
    item: str,
    period_end: str,
    value: str,
    source: str = "EDGAR",
    standard: str = "USGAAP",
    unit: str = "USD",
    consolidation: str = "Consolidated",
    element: str = "us-gaap:Tag",
    period_start: str | None = None,
    filed_date: str | None = None,
    doc_id: str | None = None,
    form: str = "10-K",
) -> dict:
    f_date = filed_date or f"{int(period_end[:4]) + 1}-02-15"
    return {
        "schemaVersion": 1,
        "mappingVersion": 1,
        "symbol": symbol,
        "item": item,
        "periodStart": period_start,
        "periodEnd": period_end,
        "splitBasisDate": period_end,
        "value": value,
        "unit": unit,
        "consolidation": consolidation,
        "standard": standard,
        "source": source,
        "docId": doc_id or f"DOC_{symbol}_{period_end}",
        "form": form,
        "element": element,
        "filedDate": f_date,
    }


def _import_facts(tmp_path: Path, facts: list[dict], name: str = "in.jsonl") -> None:
    jsonl = tmp_path / name
    jsonl.write_text("\n".join(json.dumps(f) for f in facts) + "\n", encoding="utf-8")
    code, report = import_fundamentals.run_import(
        [jsonl], data_root=tmp_path, dry_run=False, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code == 0, f"Setup import failed: {report['errors']}"


def test_coverage_script_no_network_imports():
    forbidden = {
        "urllib",
        "urllib3",
        "http",
        "requests",
        "socket",
        "ssl",
        "ftplib",
        "httpx",
        "aiohttp",
        "yfinance",
        "curl_cffi",
        "websockets",
    }
    source = (PYTHON_DIR / "report_fundamentals_coverage.py").read_text(encoding="utf-8")
    tree = ast.parse(source, filename="report_fundamentals_coverage.py")
    for node in ast.walk(tree):
        if isinstance(node, ast.Import):
            for alias in node.names:
                assert alias.name.split(".")[0] not in forbidden
        elif isinstance(node, ast.ImportFrom) and node.module:
            assert node.module.split(".")[0] not in forbidden


def test_coverage_figures_and_debt_flow_exact_half_percent_boundary(tmp_path):
    meta_dir = tmp_path / "Metadata"
    _write_meta_sector(meta_dir, "FLAT-US", "Industrials")
    _write_meta_sector(meta_dir, "CHG-US", "Technology")
    _write_meta_sector(meta_dir, "UNK-US", "Technology")
    _write_meta_sector(meta_dir, "HASCF-US", "Industrials")
    _write_meta_sector(meta_dir, "BANK-US", "Financial Services")
    _write_meta_sector(meta_dir, "TEN-JP", "Industrials")

    facts: list[dict] = []

    # 1. FLAT-US: exact 0.5% boundary -> |105 - 100| = 5 == 0.005 * 1000 -> M_flat!
    # Also 3 consecutive FYs of TotalAssets (2025, 2024, 2023), has OperatingIncome & SharesIssued, and U-26 row
    for yr in (2025, 2024, 2023):
        facts.append(_fact(symbol="FLAT-US", item="TotalAssets", period_end=f"{yr}-12-31", value="1000"))
        facts.append(_fact(symbol="FLAT-US", item="TotalLiabilities", period_end=f"{yr}-12-31", value="500", element="derived:Assets-Equity"))
    facts.extend([
        _fact(symbol="FLAT-US", item="LongTermDebt", period_end="2025-12-31", value="105"),
        _fact(symbol="FLAT-US", item="LongTermDebt", period_end="2024-12-31", value="100"),
        _fact(symbol="FLAT-US", item="OperatingIncome", period_end="2025-12-31", period_start="2025-01-01", value="80"),
        _fact(symbol="FLAT-US", item="SharesIssued", period_end="2025-12-31", consolidation="Entity", unit="shares", value="1000"),
    ])

    # 2. CHG-US: just over 0.5% -> |105.0001 - 100| = 5.0001 > 0.005 * 1000 (5.0) -> M_changed!
    # Also missing OperatingIncome and missing SharesIssued
    facts.extend([
        _fact(symbol="CHG-US", item="TotalAssets", period_end="2025-12-31", value="1000"),
        _fact(symbol="CHG-US", item="TotalLiabilities", period_end="2025-12-31", value="400"),
        _fact(symbol="CHG-US", item="LongTermDebt", period_end="2025-12-31", value="105.0001"),
        _fact(symbol="CHG-US", item="TotalAssets", period_end="2024-12-31", value="1000"),
        _fact(symbol="CHG-US", item="TotalLiabilities", period_end="2024-12-31", value="400"),
        _fact(symbol="CHG-US", item="LongTermDebt", period_end="2024-12-31", value="100"),
    ])

    # 3. UNK-US: debt > 0 at t, no debt-flow at t, t1 unknown (gap > 380 days) -> M_changed!
    facts.extend([
        _fact(symbol="UNK-US", item="TotalAssets", period_end="2025-12-31", value="1000"),
        _fact(symbol="UNK-US", item="ShortTermDebt", period_end="2025-12-31", value="50"),
        _fact(symbol="UNK-US", item="TotalAssets", period_end="2023-12-31", value="1000"),
        _fact(symbol="UNK-US", item="OperatingIncome", period_end="2025-12-31", period_start="2025-01-01", value="10"),
        _fact(symbol="UNK-US", item="SharesIssued", period_end="2025-12-31", consolidation="Entity", unit="shares", value="500"),
    ])

    # 4. HASCF-US: debt > 0 at t, has debt-flow at t -> in P, NOT in M
    facts.extend([
        _fact(symbol="HASCF-US", item="TotalAssets", period_end="2025-12-31", value="1000"),
        _fact(symbol="HASCF-US", item="LongTermDebt", period_end="2025-12-31", value="200"),
        _fact(symbol="HASCF-US", item="LongTermDebtRepayments", period_end="2025-12-31", period_start="2025-01-01", value="20"),
        _fact(symbol="HASCF-US", item="OperatingIncome", period_end="2025-12-31", period_start="2025-01-01", value="40"),
        _fact(symbol="HASCF-US", item="SharesIssued", period_end="2025-12-31", consolidation="Entity", unit="shares", value="500"),
    ])

    # 5. BANK-US (Financial Services): excluded from nonFinancialCount, missingOperatingIncome, and P
    facts.extend([
        _fact(symbol="BANK-US", item="TotalAssets", period_end="2025-12-31", value="9000"),
        _fact(symbol="BANK-US", item="BondsPayable", period_end="2025-12-31", value="1000"),
        _fact(symbol="BANK-US", item="SharesIssued", period_end="2025-12-31", consolidation="Entity", unit="shares", value="800"),
    ])

    # 6. TEN-JP: 10 consecutive fiscal years of TotalAssets (2016..2025), EDINET, debt-free -> not in P
    for yr in range(2016, 2026):
        facts.append(
            _fact(
                symbol="TEN-JP",
                item="TotalAssets",
                period_end=f"{yr}-03-31",
                value="5000",
                source="EDINET",
                standard="JGAAP",
                unit="JPY",
                form="120",
                filed_date=f"{yr}-06-25",
            )
        )
    facts.append(
        _fact(
            symbol="TEN-JP",
            item="TotalLiabilities",
            period_end="2025-03-31",
            value="1000",
            source="EDINET",
            standard="JGAAP",
            unit="JPY",
            form="120",
            filed_date="2025-06-25",
        )
    )
    facts.append(
        _fact(
            symbol="TEN-JP",
            item="TotalLiabilities",
            period_end="2024-03-31",
            value="1000",
            source="EDINET",
            standard="JGAAP",
            unit="JPY",
            form="120",
            filed_date="2024-06-25",
        )
    )

    _import_facts(tmp_path, facts)
    report = cov.build_coverage_report(data_root=tmp_path)

    us = report["markets"]["US"]
    assert us["symbolCount"] == 5
    assert us["nonFinancialCount"] == 4
    assert us["missingOperatingIncomeLatest"] == {"count": 1, "symbols": ["CHG-US"]}
    assert us["missingSharesIssuedLatest"] == {"count": 1, "symbols": ["CHG-US"]}
    assert us["u26Derived"] == {"rowCount": 3, "symbolCount": 1, "symbols": ["FLAT-US"]}
    assert us["consecutiveTotalAssets"] == {
        "atLeast3YearsCount": 1,
        "atLeast10YearsCount": 0,
        "atLeast3YearsSymbols": ["FLAT-US"],
        "atLeast10YearsSymbols": [],
    }

    us_debt = us["debtFlowCoverage"]
    assert us_debt["pCount"] == 4
    assert us_debt["mCount"] == 3
    assert us_debt["mChangedCount"] == 2
    assert us_debt["mFlatCount"] == 1
    assert us_debt["mFlatSymbols"] == ["FLAT-US"]
    assert us_debt["mChangedSymbols"] == ["CHG-US", "UNK-US"]
    assert us_debt["mOverP"] == pytest.approx(0.75)
    assert us_debt["mChangedOverP"] == pytest.approx(0.50)

    jp = report["markets"]["JP"]
    assert jp["symbolCount"] == 1
    assert jp["nonFinancialCount"] == 1
    assert jp["consecutiveTotalAssets"]["atLeast3YearsCount"] == 1
    assert jp["consecutiveTotalAssets"]["atLeast10YearsCount"] == 1
    assert jp["debtFlowCoverage"]["pCount"] == 0

    assert report["gateV1"]["recommendSwitchToB"] is True
    assert report["gateV1"]["recommendedU11"] == "B"


def test_gate_v1_threshold_boundary_and_zero_p(tmp_path):
    # Empty store -> P = 0 -> no switch
    empty_report = cov.build_coverage_report(data_root=tmp_path)
    assert empty_report["gateV1"]["usPCount"] == 0
    assert empty_report["gateV1"]["recommendSwitchToB"] is False
    assert empty_report["gateV1"]["recommendedU11"] == "A"

    # Build 10 US non-financial symbols: 1 M_changed + 9 M_flat => 1/10 = 10% (not > 10%) => A
    facts: list[dict] = []
    for i in range(10):
        sym = f"SYM{i}-US"
        facts.extend([
            _fact(symbol=sym, item="TotalAssets", period_end="2025-12-31", value="1000"),
            _fact(symbol=sym, item="TotalAssets", period_end="2024-12-31", value="1000"),
            _fact(symbol=sym, item="LongTermDebt", period_end="2025-12-31", value="200" if i == 0 else "100"),
            _fact(symbol=sym, item="LongTermDebt", period_end="2024-12-31", value="100"),
        ])
    _import_facts(tmp_path, facts)

    rep_10pct = cov.build_coverage_report(data_root=tmp_path)
    assert rep_10pct["gateV1"]["usPCount"] == 10
    assert rep_10pct["gateV1"]["usMChangedCount"] == 1
    assert rep_10pct["gateV1"]["recommendSwitchToB"] is False
    assert rep_10pct["gateV1"]["recommendedU11"] == "A"


def test_coverage_cli_output_and_as_of_date(tmp_path):
    _import_facts(
        tmp_path,
        [
            _fact(symbol="AAPL", item="TotalAssets", period_end="2025-12-31", value="1000", filed_date="2026-02-15"),
            _fact(symbol="AAPL", item="TotalAssets", period_end="2024-12-31", value="900", filed_date="2025-02-15"),
            _fact(symbol="AAPL", item="OperatingIncome", period_end="2024-12-31", period_start="2024-01-01", value="100", filed_date="2025-02-15"),
        ],
    )
    out_json = tmp_path / "coverage.json"
    proc = subprocess.run(
        [
            sys.executable,
            str(PYTHON_DIR / "report_fundamentals_coverage.py"),
            "--data-root",
            str(tmp_path),
            "--as-of-date",
            "2025-12-31",
            "--output",
            str(out_json),
        ],
        cwd=str(tmp_path),
        capture_output=True,
        text=True,
        check=False,
    )
    assert proc.returncode == 0
    assert "PROGRESS:0" in proc.stdout
    assert "PROGRESS:100" in proc.stdout
    written = json.loads(out_json.read_text(encoding="utf-8"))
    # As of 2025-12-31, only 2024-12-31 (filed 2025-02-15) is visible -> OperatingIncome is present!
    assert written["markets"]["US"]["missingOperatingIncomeLatest"]["count"] == 0
