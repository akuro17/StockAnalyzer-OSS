"""Tests for Run 1 PIT fundamentals item definitions, Parquet store, and JSONL importer."""

from __future__ import annotations

import ast
import datetime
from decimal import Decimal
import json
import os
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

import fundamentals_store  # noqa: E402
import import_fundamentals  # noqa: E402


FIXED_TODAY = datetime.date(2026, 7, 1)
FIXED_NOW = datetime.datetime(2026, 7, 1, 12, 0, 0)


def _base_fact(**overrides) -> dict:
    fact = {
        "schemaVersion": 1,
        "mappingVersion": 1,
        "symbol": "7203-T",
        "item": "TotalAssets",
        "periodStart": None,
        "periodEnd": "2026-03-31",
        "splitBasisDate": "2026-03-31",
        "value": "90000000000000",
        "unit": "JPY",
        "consolidation": "Consolidated",
        "standard": "IFRS",
        "source": "EDINET",
        "docId": "S100XXXX",
        "form": "120",
        "element": "jpigp_cor:AssetsIFRS",
        "filedDate": "2026-06-25",
    }
    fact.update(overrides)
    return fact


def _write_jsonl(path: Path, lines: list[object]) -> Path:
    encoded = []
    for line in lines:
        encoded.append(line if isinstance(line, str) else json.dumps(line))
    path.write_text("\n".join(encoded) + ("\n" if encoded else ""), encoding="utf-8")
    return path


def test_items_json_contract_completeness_and_invariants():
    items = fundamentals_store.load_item_definitions()
    assert len(items) == 40

    expected_signed_false = {
        "GrossProfit",
        "OperatingIncome",
        "PretaxIncome",
        "IncomeTaxExpense",
        "NetIncomeParent",
        "EpsBasic",
        "RetainedEarnings",
        "NoncontrollingInterests",
        "ShareholdersEquity",
        "TotalEquity",
        "OperatingCashFlow",
        "ShortTermDebtNetChange",
    }
    expected_outflow_positive = {
        "CapitalExpenditure",
        "LongTermDebtRepayments",
        "BondRepayments",
        "DividendsPaid",
        "TreasuryStockPurchase",
    }

    actual_false = {k for k, v in items.items() if not v.non_negative}
    actual_true = {k for k, v in items.items() if v.non_negative}
    actual_outflow = {k for k, v in items.items() if v.outflow_positive}

    assert actual_false == expected_signed_false
    assert len(actual_true) == 28
    assert actual_outflow == expected_outflow_positive
    for item_def in items.values():
        if item_def.outflow_positive:
            assert item_def.non_negative is True


def test_no_network_modules_imported_or_referenced():
    forbidden_modules = {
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
    for filename in ("fundamentals_store.py", "import_fundamentals.py"):
        source = (PYTHON_DIR / filename).read_text(encoding="utf-8")
        tree = ast.parse(source, filename=filename)
        for node in ast.walk(tree):
            if isinstance(node, ast.Import):
                for alias in node.names:
                    top = alias.name.split(".")[0]
                    assert top not in forbidden_modules, f"{filename} imports forbidden module {top}"
            elif isinstance(node, ast.ImportFrom) and node.module:
                top = node.module.split(".")[0]
                assert top not in forbidden_modules, f"{filename} imports from forbidden module {top}"


def test_valid_import_decimal_round_trip_and_report_written(tmp_path):
    jsonl = _write_jsonl(
        tmp_path / "valid.jsonl",
        [
            _base_fact(value="90000000000000.1234"),
            _base_fact(
                item="Revenue",
                periodStart="2025-04-01",
                periodEnd="2026-03-31",
                value="45123456789012.5",
            ),
            _base_fact(
                item="EpsBasic",
                periodStart="2025-04-01",
                periodEnd="2026-03-31",
                splitBasisDate="2026-06-25",
                unit="JPY/shares",
                value="-321.45",
            ),
            _base_fact(
                item="SharesIssued",
                periodStart=None,
                periodEnd="2026-03-31",
                splitBasisDate="2026-06-20",
                unit="shares",
                consolidation="Entity",
                value="16000000000",
            ),
        ],
    )

    code, report = import_fundamentals.run_import(
        [jsonl], data_root=tmp_path, dry_run=False, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code == 0
    assert report["summary"]["symbolsAccepted"] == 1
    assert report["summary"]["symbolsRejected"] == 0
    assert report["summary"]["rowsAdded"] == 4
    assert report["summary"]["rowsSkipped"] == 0

    parquet_path = tmp_path / "Fundamentals" / "7203-T.facts.parquet"
    assert parquet_path.exists()
    table = pq.read_table(parquet_path)
    assert table.schema.names == fundamentals_store.FACTS_SCHEMA.names
    assert table.schema.field("value").type == pa.decimal128(28, 4)
    assert table.schema.field("period_start").type == pa.date32()
    assert table.schema.field("period_end").type == pa.date32()
    assert table.schema.field("split_basis_date").type == pa.date32()
    assert table.schema.field("filed_date").type == pa.date32()
    assert table.schema.field("ingested_at").type == pa.timestamp("us", tz=None)

    rows_by_item = {r.item: r for r in fundamentals_store.read_symbol_facts(parquet_path)}
    assert rows_by_item["TotalAssets"].value == Decimal("90000000000000.1234")
    assert rows_by_item["Revenue"].value == Decimal("45123456789012.5000")
    assert rows_by_item["EpsBasic"].value == Decimal("-321.4500")
    assert rows_by_item["SharesIssued"].value == Decimal("16000000000.0000")
    assert rows_by_item["SharesIssued"].consolidation == "Entity"

    report_path = tmp_path / "Fundamentals" / "_reports" / "import-20260701T120000Z.json"
    assert report_path.exists()


@pytest.mark.parametrize(
    "case_name,bad_line",
    [
        ("not_json", "{broken json"),
        ("not_object", "[1, 2, 3]"),
        ("missing_key", {k: v for k, v in _base_fact().items() if k != "element"}),
        ("unknown_key", _base_fact(extra="bad")),
        ("schema_version_2", _base_fact(schemaVersion=2)),
        ("schema_version_bool", _base_fact(schemaVersion=True)),
        ("mapping_version_0", _base_fact(mappingVersion=0)),
        ("mapping_version_bool", _base_fact(mappingVersion=True)),
        ("non_canonical_dot", _base_fact(symbol="7203.T")),
        ("non_canonical_bare_jp", _base_fact(symbol="7203")),
        ("non_canonical_lowercase", _base_fact(symbol="aapl")),
        ("unknown_item", _base_fact(item="NotAnItem")),
        ("bad_consolidation", _base_fact(consolidation="ParentOnly")),
        ("bad_standard", _base_fact(standard="UKGAAP")),
        ("bad_source", _base_fact(source="YFINANCE")),
        ("empty_doc_id", _base_fact(docId="   ")),
        ("bad_unit_money", _base_fact(unit="YEN")),
        ("bad_unit_shares", _base_fact(item="SharesIssued", consolidation="Entity", unit="JPY")),
        ("bad_unit_pershare", _base_fact(item="EpsBasic", periodStart="2025-04-01", splitBasisDate="2026-06-25", unit="JPY")),
        ("entity_item_not_entity", _base_fact(item="SharesIssued", unit="shares", consolidation="Consolidated")),
        ("non_entity_item_with_entity", _base_fact(consolidation="Entity")),
        ("bad_date_format", _base_fact(periodEnd="2026/03/31")),
        ("bad_date_invalid_cal", _base_fact(periodEnd="2026-02-30")),
        ("period_end_after_filed", _base_fact(periodEnd="2026-06-26", filedDate="2026-06-25")),
        ("split_basis_after_filed_money", _base_fact(splitBasisDate="2026-06-26", filedDate="2026-06-25")),
        (
            "split_basis_after_filed_shares",
            _base_fact(
                item="SharesIssued",
                consolidation="Entity",
                unit="shares",
                splitBasisDate="2026-06-26",
                filedDate="2026-06-25",
            ),
        ),
        ("filed_date_after_today", _base_fact(filedDate="2026-07-02")),
        ("duration_too_short", _base_fact(item="Revenue", periodStart="2025-04-20", periodEnd="2026-03-31")),
        ("duration_too_long", _base_fact(item="Revenue", periodStart="2025-03-01", periodEnd="2026-03-31")),
        ("instant_with_period_start", _base_fact(periodStart="2025-04-01")),
        (
            "pershare_split_basis_mismatch",
            _base_fact(
                item="EpsBasic",
                periodStart="2025-04-01",
                periodEnd="2026-03-31",
                splitBasisDate="2026-03-31",
                filedDate="2026-06-25",
                unit="JPY/shares",
            ),
        ),
        ("value_json_number", _base_fact(value=1000)),
        ("value_nan", _base_fact(value="NaN")),
        ("value_infinity", _base_fact(value="Infinity")),
        ("value_too_large", _base_fact(value="1000000000000000000000000")),
        ("value_too_many_decimals", _base_fact(value="1.23456")),
    ],
)
def test_every_invalid_line_rule_rejects_and_writes_nothing(tmp_path, case_name, bad_line):
    jsonl = _write_jsonl(tmp_path / f"{case_name}.jsonl", [bad_line])
    code, report = import_fundamentals.run_import(
        [jsonl], data_root=tmp_path, dry_run=False, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code == 1, f"{case_name} unexpectedly passed: {report}"
    assert report["summary"]["rowsAdded"] == 0
    assert len(report["errors"]) >= 1
    assert report["errors"][0]["line"] == 1
    assert not list((tmp_path / "Fundamentals").glob("*.facts.parquet"))
    if case_name in ("value_too_large", "value_too_many_decimals"):
        assert any(a["type"] == "OutOfRange" for a in report["anomalies"])


def test_per_symbol_atomicity_and_unreadable_symbol_isolation(tmp_path):
    jsonl = _write_jsonl(
        tmp_path / "mixed.jsonl",
        [
            _base_fact(symbol="7203-T", item="TotalAssets", value="100"),
            _base_fact(symbol="7203-T", item="Revenue", periodStart="2025-04-01", value=999),  # invalid JSON number
            _base_fact(symbol="AAPL", standard="USGAAP", source="EDGAR", unit="USD", form="10-K", value="500"),
            "not valid json line",
            _base_fact(symbol="6758.T", value="200"),  # non-canonical symbol rejects only itself
        ],
    )

    code, report = import_fundamentals.run_import(
        [jsonl], data_root=tmp_path, dry_run=False, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code == 1
    assert report["symbols"]["7203-T"]["status"] == "rejected"
    assert report["symbols"]["AAPL"]["status"] == "accepted"
    assert not (tmp_path / "Fundamentals" / "7203-T.facts.parquet").exists()
    assert (tmp_path / "Fundamentals" / "AAPL.facts.parquet").exists()
    assert len(fundamentals_store.read_symbol_facts(tmp_path / "Fundamentals" / "AAPL.facts.parquet")) == 1


def test_idempotence_and_conflict_rejection_with_file_and_line(tmp_path):
    first = _write_jsonl(tmp_path / "first.jsonl", [_base_fact(value="1000")])
    code1, rep1 = import_fundamentals.run_import(
        [first], data_root=tmp_path, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code1 == 0
    assert rep1["summary"]["rowsAdded"] == 1

    # Re-import exact same row -> idempotent skip
    code2, rep2 = import_fundamentals.run_import(
        [first], data_root=tmp_path, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code2 == 0
    assert rep2["summary"]["rowsAdded"] == 0
    assert rep2["summary"]["rowsSkipped"] == 1

    # Same key, different value -> Conflict rejects symbol and preserves stored file
    conflict = _write_jsonl(
        tmp_path / "conflict.jsonl",
        [
            _base_fact(item="CashAndEquivalents", value="200"),
            _base_fact(value="1001"),
        ],
    )
    code3, rep3 = import_fundamentals.run_import(
        [conflict], data_root=tmp_path, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code3 == 1
    assert rep3["symbols"]["7203-T"]["status"] == "rejected"
    assert any(e["code"] == "Conflict" and e["line"] == 2 and str(conflict) == e["file"] for e in rep3["errors"])
    stored = fundamentals_store.read_symbol_facts(tmp_path / "Fundamentals" / "7203-T.facts.parquet")
    assert len(stored) == 1
    assert stored[0].value == Decimal("1000.0000")

    # Raising mappingVersion succeeds cleanly
    corrected = _write_jsonl(tmp_path / "corrected.jsonl", [_base_fact(mappingVersion=2, value="1001")])
    code4, rep4 = import_fundamentals.run_import(
        [corrected], data_root=tmp_path, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code4 == 0
    assert rep4["summary"]["rowsAdded"] == 1
    assert len(fundamentals_store.read_symbol_facts(tmp_path / "Fundamentals" / "7203-T.facts.parquet")) == 2


def test_dry_run_writes_nothing_under_store(tmp_path):
    jsonl = _write_jsonl(tmp_path / "dry.jsonl", [_base_fact()])
    code, report = import_fundamentals.run_import(
        [jsonl], data_root=tmp_path, dry_run=True, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code == 0
    assert report["dryRun"] is True
    assert report["summary"]["rowsAdded"] == 1
    assert not (tmp_path / "Fundamentals").exists()


def test_corrupt_existing_parquet_fails_only_that_symbol_without_touching_file(tmp_path):
    store_dir = tmp_path / "Fundamentals"
    store_dir.mkdir(parents=True)
    corrupt_path = store_dir / "7203-T.facts.parquet"
    corrupt_bytes = b"CORRUPT_PARQUET"
    corrupt_path.write_bytes(corrupt_bytes)

    jsonl = _write_jsonl(
        tmp_path / "mixed_corrupt.jsonl",
        [
            _base_fact(symbol="7203-T", value="100"),
            _base_fact(symbol="AAPL", standard="USGAAP", source="EDGAR", unit="USD", form="10-K", value="500"),
        ],
    )
    code, report = import_fundamentals.run_import(
        [jsonl], data_root=tmp_path, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code == 1
    assert report["symbols"]["7203-T"]["status"] == "rejected"
    assert report["symbols"]["AAPL"]["status"] == "accepted"
    assert corrupt_path.read_bytes() == corrupt_bytes
    assert (store_dir / "AAPL.facts.parquet").exists()


def test_writer_lock_contention_returns_exit_3(tmp_path):
    store_dir = tmp_path / "Fundamentals"
    jsonl = _write_jsonl(tmp_path / "lock.jsonl", [_base_fact()])

    with fundamentals_store.acquire_writer_lock(store_dir):
        proc = subprocess.run(
            [
                sys.executable,
                str(PYTHON_DIR / "import_fundamentals.py"),
                "--input",
                str(jsonl),
                "--data-root",
                str(tmp_path),
            ],
            capture_output=True,
            text=True,
            check=False,
        )
        assert proc.returncode == 3

    # Lock released automatically -> subsequent import succeeds
    code, _ = import_fundamentals.run_import(
        [jsonl], data_root=tmp_path, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code == 0


def test_anomalies_reported_only_and_u26_balance_mismatch_suppressed(tmp_path):
    jsonl = _write_jsonl(
        tmp_path / "anomalies.jsonl",
        [
            # Year 1 (2025-03-31)
            _base_fact(item="TotalAssets", periodEnd="2025-03-31", splitBasisDate="2025-03-31", filedDate="2025-06-25", docId="D1", standard="JGAAP", element="jppfs_cor:Assets", value="1000"),
            _base_fact(item="TotalLiabilities", periodEnd="2025-03-31", splitBasisDate="2025-03-31", filedDate="2025-06-25", docId="D1", standard="JGAAP", element="jppfs_cor:Liabilities", value="400"),
            _base_fact(item="TotalEquity", periodEnd="2025-03-31", splitBasisDate="2025-03-31", filedDate="2025-06-25", docId="D1", standard="JGAAP", element="jppfs_cor:NetAssets", value="500"),  # off by 10% -> BalanceMismatch
            # Year 2 (2026-03-31): Jump (>5x), StandardChanged, ElementChanged, SignAnomaly
            _base_fact(item="TotalAssets", periodEnd="2026-03-31", splitBasisDate="2026-03-31", filedDate="2026-06-25", docId="D2", standard="IFRS", element="jpigp_cor:AssetsIFRS", value="6000"),
            _base_fact(item="DividendsPaid", periodStart="2025-04-01", periodEnd="2026-03-31", splitBasisDate="2026-03-31", filedDate="2026-06-25", docId="D2", standard="IFRS", element="jpigp_cor:Dividends", value="-50"),
            # US U-26 derived TotalLiabilities with TemporaryEquity gap -> NO BalanceMismatch
            _base_fact(symbol="AAPL", standard="USGAAP", source="EDGAR", unit="USD", form="10-K", docId="US1", item="TotalAssets", periodEnd="2025-09-30", splitBasisDate="2025-09-30", filedDate="2025-11-01", element="us-gaap:Assets", value="1000"),
            _base_fact(symbol="AAPL", standard="USGAAP", source="EDGAR", unit="USD", form="10-K", docId="US1", item="TotalLiabilities", periodEnd="2025-09-30", splitBasisDate="2025-09-30", filedDate="2025-11-01", element="derived:Assets-Equity", value="600"),
            _base_fact(symbol="AAPL", standard="USGAAP", source="EDGAR", unit="USD", form="10-K", docId="US1", item="TotalEquity", periodEnd="2025-09-30", splitBasisDate="2025-09-30", filedDate="2025-11-01", element="us-gaap:StockholdersEquity", value="350"),
        ],
    )

    code, report = import_fundamentals.run_import(
        [jsonl], data_root=tmp_path, today=FIXED_TODAY, now_utc=FIXED_NOW, emit_progress=False
    )
    assert code == 0  # Anomalies never reject!
    anomaly_types = {(a["symbol"], a["type"]) for a in report["anomalies"]}
    assert ("7203-T", "BalanceMismatch") in anomaly_types
    assert ("7203-T", "Jump") in anomaly_types
    assert ("7203-T", "StandardChanged") in anomaly_types
    assert ("7203-T", "ElementChanged") in anomaly_types
    assert ("7203-T", "SignAnomaly") in anomaly_types
    assert ("AAPL", "BalanceMismatch") not in anomaly_types


def test_cli_exit_codes_progress_and_bom_rejection(tmp_path):
    bom_file = tmp_path / "bom.jsonl"
    bom_file.write_bytes(b"\xef\xbb\xbf" + json.dumps(_base_fact()).encode("utf-8"))

    proc_bom = subprocess.run(
        [
            sys.executable,
            str(PYTHON_DIR / "import_fundamentals.py"),
            "--input",
            str(bom_file),
            "--data-root",
            str(tmp_path),
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    assert proc_bom.returncode == 2

    proc_missing = subprocess.run(
        [
            sys.executable,
            str(PYTHON_DIR / "import_fundamentals.py"),
            "--input",
            str(tmp_path / "missing.jsonl"),
            "--data-root",
            str(tmp_path),
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    assert proc_missing.returncode == 2

    ok_file = _write_jsonl(tmp_path / "ok.jsonl", [_base_fact(filedDate="2025-06-25", periodEnd="2025-03-31", splitBasisDate="2025-03-31")])
    proc_ok = subprocess.run(
        [
            sys.executable,
            str(PYTHON_DIR / "import_fundamentals.py"),
            "--input",
            str(ok_file),
            "--data-root",
            str(tmp_path),
        ],
        cwd=str(tmp_path),  # verify script runs cleanly outside StockAnalyzer.Python cwd
        capture_output=True,
        text=True,
        check=False,
    )
    assert proc_ok.returncode == 0
    assert "PROGRESS:0" in proc_ok.stdout
    assert "PROGRESS:100" in proc_ok.stdout


def test_jp_10_year_path_a_plus_path_b_hybrid_and_mapping_version_bump(tmp_path):
    """Verify 8 historical Path A FYs (periodStart=None, TotalAssets anchor, historical docIds)
    coexist without loss or conflict when Path B adds recent FYs and bumps mappingVersion 1 -> 2."""
    path_a_rows = []
    for fy_year in range(2017, 2025):  # 8 historical FYs: 2017-03-31 .. 2024-03-31
        pe = f"{fy_year}-03-31"
        fd = f"{fy_year}-06-25"
        doc_id = f"S100HIST{fy_year}"
        for item, val, unit, kind in (
            ("TotalAssets", str(1000 + (fy_year - 2017) * 100), "JPY", "instant"),
            ("Revenue", str(500 + (fy_year - 2017) * 50), "JPY", "duration"),
            ("NetIncomeParent", "80", "JPY", "duration"),
            ("EpsBasic", "50", "JPY/shares", "duration"),
        ):
            path_a_rows.append(
                _base_fact(
                    symbol="7203-T",
                    mappingVersion=1,
                    item=item,
                    periodStart=None,
                    periodEnd=pe,
                    splitBasisDate=fd if unit == "JPY/shares" else pe,
                    value=val,
                    unit=unit,
                    consolidation="Consolidated",
                    standard="IFRS",
                    source="EDINET",
                    docId=doc_id,
                    form="120",
                    element=f"summary:{item}",
                    filedDate=fd,
                )
            )

    path_a_file = _write_jsonl(tmp_path / "path_a_hist.jsonl", path_a_rows)
    code_a, report_a = import_fundamentals.run_import([path_a_file], data_root=tmp_path, emit_progress=False)
    assert code_a == 0
    assert report_a["summary"]["errorCount"] == 0
    assert report_a["summary"]["rowsAdded"] == 32

    # Recent FY2025..2026 via distinct Path B docId at mappingVersion=1, then re-extracted at mappingVersion=2
    def make_latest_b(mv: int, include_rev: bool) -> list[dict]:
        rows = []
        for fy_year, ps in ((2025, None), (2026, "2025-04-01")):
            pe = f"{fy_year}-03-31"
            fd = "2026-06-10"
            items_b = [("TotalAssets", "2000", "JPY"), ("NetIncomeParent", "120", "JPY"), ("EpsBasic", "60", "JPY/shares")]
            if include_rev:
                items_b.append(("Revenue", "1200", "JPY"))
            for item, val, unit in items_b:
                rows.append(
                    _base_fact(
                        symbol="7203-T",
                        mappingVersion=mv,
                        item=item,
                        periodStart=None if item == "TotalAssets" else ps,
                        periodEnd=pe,
                        splitBasisDate=fd if unit == "JPY/shares" else pe,
                        value=val,
                        unit=unit,
                        consolidation="Consolidated",
                        standard="IFRS",
                        source="EDINET",
                        docId="S100Y8NY",
                        form="120",
                        element=f"jpcrp030000-asr_E02144-000:{item}",
                        filedDate=fd,
                    )
                )
        return rows

    file_b1 = _write_jsonl(tmp_path / "path_b_v1.jsonl", make_latest_b(1, include_rev=False))
    code_b1, report_b1 = import_fundamentals.run_import([file_b1], data_root=tmp_path, emit_progress=False)
    assert code_b1 == 0
    assert report_b1["summary"]["rowsAdded"] == 6

    file_b2 = _write_jsonl(tmp_path / "path_b_v2.jsonl", make_latest_b(2, include_rev=True))
    code_b2, report_b2 = import_fundamentals.run_import([file_b2], data_root=tmp_path, emit_progress=False)
    assert code_b2 == 0
    assert report_b2["summary"]["errorCount"] == 0
    assert report_b2["summary"]["rowsAdded"] == 8

    stored = fundamentals_store.read_symbol_facts(
        fundamentals_store.resolve_symbol_facts_path(fundamentals_store.get_store_dir(tmp_path), "7203-T")
    )
    ta_periods = sorted({r.period_end for r in stored if r.item == "TotalAssets"})
    assert len(ta_periods) == 10
    assert ta_periods[0] == datetime.date(2017, 3, 31)
    assert ta_periods[-1] == datetime.date(2026, 3, 31)
