"""Tests for Run 2 offline EDINET and SEC companyfacts extractor (Path B)."""

from __future__ import annotations

import ast
import datetime
from decimal import Decimal
import gzip
import io
import json
from pathlib import Path
import subprocess
import sys
import zipfile

import pytest

ROOT = Path(__file__).resolve().parents[1]
PYTHON_DIR = ROOT / "StockAnalyzer.Python"
if str(PYTHON_DIR) not in sys.path:
    sys.path.insert(0, str(PYTHON_DIR))

import extract_fundamentals  # noqa: E402
import fundamentals_store  # noqa: E402


def _make_edinet_csv_zip(zip_path: Path, rows: list[tuple[str, str, str, str]], headers: list[str] | None = None) -> Path:
    hdr = headers or ["要素ID", "項目名", "コンテキストID", "相対年度", "連結・個別", "期間・時点", "ユニットID", "単位", "値"]
    buf = io.StringIO()
    buf.write("\t".join(hdr) + "\n")
    for eid, ctx, unit, val in rows:
        if headers is None:
            buf.write("\t".join([eid, "name", ctx, "rel", "scope", "kind", unit, "u", val]) + "\n")
        else:
            buf.write("\t".join([eid, ctx, unit, val]) + "\n")
    encoded = b"\xff\xfe" + buf.getvalue().encode("utf-16-le")
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("XBRL_TO_CSV/jpaud_dummy.csv", encoded)
    return zip_path


def _write_manifest(path: Path, entries: list[dict]) -> Path:
    path.write_text("\n".join(json.dumps(e) for e in entries) + "\n", encoding="utf-8")
    return path


def _manifest_entry(**overrides) -> dict:
    entry = {
        "path": "sample.zip",
        "symbol": "7203-T",
        "docId": "S100TEST",
        "ordinanceCode": "010",
        "docTypeCode": "120",
        "formCode": "030000",
        "filedDate": "2026-06-25",
        "periodStart": "2025-04-01",
        "periodEnd": "2026-03-31",
    }
    entry.update(overrides)
    return entry


def test_extract_fundamentals_no_network_imports():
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
    source = (PYTHON_DIR / "extract_fundamentals.py").read_text(encoding="utf-8")
    tree = ast.parse(source, filename="extract_fundamentals.py")
    for node in ast.walk(tree):
        if isinstance(node, ast.Import):
            for alias in node.names:
                assert alias.name.split(".")[0] not in forbidden
        elif isinstance(node, ast.ImportFrom) and node.module:
            assert node.module.split(".")[0] not in forbidden


def test_mapping_json_covers_all_canonical_items():
    items = fundamentals_store.load_item_definitions()
    mapping_version, mapping = extract_fundamentals.load_mapping()
    assert mapping_version >= 1
    assert set(mapping.keys()) == set(items.keys())
    for key, stds in mapping.items():
        assert set(stds.keys()) == {"usgaap", "jgaap", "ifrs"}
        for std_name, tags in stds.items():
            for tag in tags:
                assert ":" in tag and tag.strip() == tag, f"Invalid tag {tag!r} in {key}.{std_name}"


def test_edinet_manifest_rejections_and_header_dei_guards(tmp_path):
    valid_zip = _make_edinet_csv_zip(
        tmp_path / "valid.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "Japan GAAP"),
            ("jppfs_cor:Assets", "CurrentYearInstant", "JPY", "1000"),
        ],
    )
    bad_hdr_zip = _make_edinet_csv_zip(
        tmp_path / "bad_hdr.zip",
        [("a", "b", "c", "d")],
        headers=["Col1", "Col2", "Col3", "Col4"],
    )
    bad_dei_zip = _make_edinet_csv_zip(
        tmp_path / "bad_dei.zip",
        [("jppfs_cor:Assets", "CurrentYearInstant", "JPY", "1000")],
    )
    not_zip = tmp_path / "not_a_zip.zip"
    not_zip.write_text("not zip bytes", encoding="utf-8")

    # Huge uncompressed size entry (> 200 MB) without allocating 200 MB in memory
    big_zip = tmp_path / "big.zip"
    with zipfile.ZipFile(big_zip, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("XBRL_TO_CSV/big.csv", b"\x00" * 1024)
    # Monkeypatch MAX_EDINET_UNCOMPRESSED_BYTES via a tiny limit? Better test with 201 MB fake zip or patch in separate test;
    # here test all standard manifest rejections together:
    manifest = _write_manifest(
        tmp_path / "manifest.jsonl",
        [
            _manifest_entry(path=valid_zip.name, docId="DOC_OK"),
            _manifest_entry(path=valid_zip.name, docId="DOC_NON010", ordinanceCode="020"),
            _manifest_entry(path=valid_zip.name, docId="DOC_H1", docTypeCode="160"),
            _manifest_entry(path=valid_zip.name, docId="DOC_BADFORM", docTypeCode="120", formCode="040000"),
            _manifest_entry(path=valid_zip.name, docId="DOC_130_NULL", docTypeCode="130", formCode="030001", periodStart=None, periodEnd=None),
            _manifest_entry(path="missing.zip", docId="DOC_MISSING"),
            _manifest_entry(path=not_zip.name, docId="DOC_NOTZIP"),
            _manifest_entry(path=bad_hdr_zip.name, docId="DOC_BADHDR"),
            _manifest_entry(path=bad_dei_zip.name, docId="DOC_NODEI"),
        ],
    )

    out_jsonl = tmp_path / "out.jsonl"
    code, report = extract_fundamentals.run_extraction(
        output_path=out_jsonl, edinet_manifest=manifest, emit_progress=False
    )
    assert code == 0
    assert report["summary"]["documentsAccepted"] == 1
    assert report["summary"]["documentsRejected"] == 8
    by_doc = {d["docId"]: d for d in report["documents"]}
    assert by_doc["DOC_OK"]["status"] == "accepted"
    for bad_id in ("DOC_NON010", "DOC_H1", "DOC_BADFORM", "DOC_130_NULL", "DOC_MISSING", "DOC_NOTZIP", "DOC_BADHDR", "DOC_NODEI"):
        assert by_doc[bad_id]["status"] == "rejected"


def test_edinet_uncompressed_limit_rejected(tmp_path, monkeypatch):
    zip_path = _make_edinet_csv_zip(
        tmp_path / "limit.zip",
        [("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "Japan GAAP")],
    )
    manifest = _write_manifest(tmp_path / "manifest.jsonl", [_manifest_entry(path=zip_path.name)])
    monkeypatch.setattr(extract_fundamentals, "MAX_EDINET_UNCOMPRESSED_BYTES", 10)
    code, report = extract_fundamentals.run_extraction(
        output_path=tmp_path / "out.jsonl", edinet_manifest=manifest, emit_progress=False
    )
    assert code == 0
    assert report["summary"]["documentsRejected"] == 1
    assert "200 MB" in report["documents"][0]["reason"]


def test_edinet_context_filter_derivations_signs_shares_and_import_roundtrip(tmp_path):
    zip_path = _make_edinet_csv_zip(
        tmp_path / "jgaap.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "Japan GAAP"),
            # Revenue & CostOfRevenue without GrossProfit -> derived GrossProfit
            ("jppfs_cor:NetSales", "CurrentYearDuration", "JPY", "1000"),
            ("jppfs_cor:CostOfSales", "CurrentYearDuration", "JPY", "600"),
            ("jppfs_cor:NetSales", "Prior1YearDuration", "JPY", "900"),
            ("jppfs_cor:CostOfSales", "Prior1YearDuration", "JPY", "－"),  # dash skipped
            # EPS unit normalization & splitBasisDate == filedDate
            ("jpcrp_cor:BasicEarningsLossPerShareSummaryOfBusinessResults", "CurrentYearDuration", "JPYPerShares", "25.50"),
            # Outflow sign inversion & -0 normalization
            ("jppfs_cor:PurchaseOfPropertyPlantAndEquipmentInvCF", "CurrentYearDuration", "JPY", "-120"),
            ("jppfs_cor:CashDividendsPaidFinCF", "CurrentYearDuration", "JPY", "-0"),
            # J-GAAP ShareholdersEquity & CurrentPortionLongTermDebt derivations
            ("jppfs_cor:Assets", "CurrentYearInstant", "JPY", "2000"),
            ("jppfs_cor:NetAssets", "CurrentYearInstant", "JPY", "1200"),
            ("jppfs_cor:SubscriptionRightsToShares", "CurrentYearInstant", "JPY", "50"),
            ("jppfs_cor:NonControllingInterests", "CurrentYearInstant", "JPY", "150"),
            ("jppfs_cor:CurrentPortionOfLongTermLoansPayable", "CurrentYearInstant", "JPY", "80"),
            ("jppfs_cor:CurrentPortionOfBonds", "CurrentYearInstant", "JPY", "20"),
            # Entity share count: NonConsolidated preferred over Consolidated
            ("jpcrp_cor:TotalNumberOfIssuedSharesSummaryOfBusinessResults", "CurrentYearInstant_NonConsolidatedMember", "shares", "500000"),
            ("jpcrp_cor:NumberOfSharesIssuedSharesVotingRights", "CurrentYearInstant", "shares", "499000"),
            ("jpcrp_cor:TotalNumberOfSharesHeldTreasurySharesEtc", "CurrentYearInstant", "shares", "10000"),
            # Ignored contexts & unmapped Debt tag
            ("jppfs_cor:NetSales", "Prior2YearDuration", "JPY", "700"),
            ("jppfs_cor:NetSales", "CurrentYearDuration_SegmentMember", "JPY", "300"),
            ("jppfs_cor:OtherSubordinatedDebt", "CurrentYearInstant", "JPY", "40"),
            ("ext_company:CustomDebt", "CurrentYearInstant", "JPY", "99"),
        ],
    )
    manifest = _write_manifest(tmp_path / "manifest.jsonl", [_manifest_entry(path=zip_path.name)])
    out_jsonl = tmp_path / "extracted.jsonl"

    code, report = extract_fundamentals.run_extraction(
        output_path=out_jsonl,
        edinet_manifest=manifest,
        do_import=True,
        dry_run=False,
        data_root=tmp_path,
        emit_progress=False,
    )
    assert code == 0
    assert report["importResult"]["summary"]["symbolsAccepted"] == 1
    assert report["importResult"]["summary"]["errorCount"] == 0
    assert "jppfs_cor:OtherSubordinatedDebt" in report["unmappedElements"]
    assert "ext_company:CustomDebt" not in report["unmappedElements"]

    rows = [json.loads(line) for line in out_jsonl.read_text(encoding="utf-8").splitlines()]
    by_key = {(r["item"], r["periodEnd"], r["consolidation"]): r for r in rows}

    # Prior2Year & SegmentMember ignored; dash CostOfSales skipped
    assert ("Revenue", "2024-03-31", "Consolidated") not in by_key
    assert ("CostOfRevenue", "2025-03-31", "Consolidated") not in by_key
    assert all(r["periodEnd"] in ("2026-03-31", "2025-03-31") for r in rows)

    # Prior1Year duration has periodStart=null, periodEnd = 2025-03-31
    assert by_key[("Revenue", "2025-03-31", "Consolidated")]["periodStart"] is None

    # GrossProfit derived
    gp = by_key[("GrossProfit", "2026-03-31", "Consolidated")]
    assert gp["value"] == "400"
    assert gp["element"] == "derived:Revenue-CostOfRevenue"

    # EPS unit & splitBasisDate
    eps = by_key[("EpsBasic", "2026-03-31", "Consolidated")]
    assert eps["unit"] == "JPY/shares"
    assert eps["splitBasisDate"] == "2026-06-25"

    # Outflow sign inversion & -0 -> "0"
    assert by_key[("CapitalExpenditure", "2026-03-31", "Consolidated")]["value"] == "120"
    assert by_key[("DividendsPaid", "2026-03-31", "Consolidated")]["value"] == "0"

    # J-GAAP derivations
    sh_eq = by_key[("ShareholdersEquity", "2026-03-31", "Consolidated")]
    assert sh_eq["value"] == "1000"
    assert sh_eq["element"] == "derived:NetAssets-SubscriptionRights-NCI"
    cltd = by_key[("CurrentPortionLongTermDebt", "2026-03-31", "Consolidated")]
    assert cltd["value"] == "100"
    assert cltd["element"] == "derived:CurrentLoans+CurrentBonds"

    # SharesIssued picked NonConsolidated first and stored as Entity
    shares = by_key[("SharesIssued", "2026-03-31", "Entity")]
    assert shares["value"] == "500000"
    assert shares["element"] == "jpcrp_cor:TotalNumberOfIssuedSharesSummaryOfBusinessResults"


def test_sec_companyfacts_band_comparative_fy_trap_u26_and_import(tmp_path):
    edgar_dir = tmp_path / "edgar"
    edgar_dir.mkdir()
    tickers_path = tmp_path / "company_tickers.json"
    tickers_path.write_text(
        json.dumps(
            {
                "0": {"cik_str": 1067983, "ticker": "BRK.B", "title": "Berkshire Hathaway"},
                "1": {"cik_str": 1067983, "ticker": "BRK.A", "title": "Berkshire Hathaway"},
            }
        ),
        encoding="utf-8",
    )

    # Hand-made companyfacts testing:
    # - gzip support (.json.gz)
    # - comparative fy=2025 on 2024 duration fact (must use 2024-12-31, never fy=2025)
    # - duration band 350..380 (90d quarterly & 349d ignored)
    # - instant only on annual_ends (2025-06-30 ignored)
    # - 10-Q ignored
    # - U-26 TotalLiabilities with TemporaryEquity
    # - dei:EntityCommonStockSharesOutstanding -> periodEnd=2025-12-31, splitBasisDate=2026-01-30
    companyfacts = {
        "cik": 1067983,
        "entityName": "Berkshire Hathaway",
        "facts": {
            "dei": {
                "EntityCommonStockSharesOutstanding": {
                    "units": {
                        "shares": [
                            {"end": "2026-01-30", "val": 1400000000, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                        ]
                    }
                }
            },
            "us-gaap": {
                "Revenues": {
                    "units": {
                        "USD": [
                            {"start": "2025-01-01", "end": "2025-12-31", "val": 5000, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                            # Comparative prior year tagged with filing's fy=2025!
                            {"start": "2024-01-01", "end": "2024-12-31", "val": 4500, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                            # Quarterly & 349d & 10-Q must be ignored
                            {"start": "2025-07-01", "end": "2025-09-30", "val": 1200, "accn": "0001-26-000001", "fy": 2025, "fp": "Q3", "form": "10-K", "filed": "2026-02-20"},
                            {"start": "2025-01-17", "end": "2025-12-31", "val": 4999, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                            {"start": "2024-01-01", "end": "2024-12-31", "val": 9999, "accn": "0001-25-000009", "fy": 2024, "fp": "FY", "form": "10-Q", "filed": "2025-02-20"},
                        ]
                    }
                },
                "CostOfRevenue": {
                    "units": {
                        "USD": [
                            {"start": "2025-01-01", "end": "2025-12-31", "val": 3000, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                        ]
                    }
                },
                "EarningsPerShareBasic": {
                    "units": {
                        "USD/shares": [
                            {"start": "2025-01-01", "end": "2025-12-31", "val": 12.34, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                        ]
                    }
                },
                "Assets": {
                    "units": {
                        "USD": [
                            {"end": "2025-12-31", "val": 10000, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                            {"end": "2025-06-30", "val": 9500, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                        ]
                    }
                },
                "StockholdersEquity": {
                    "units": {
                        "USD": [
                            {"end": "2025-12-31", "val": 3500, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                        ]
                    }
                },
                "MinorityInterest": {
                    "units": {
                        "USD": [
                            {"end": "2025-12-31", "val": 300, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                        ]
                    }
                },
                "TemporaryEquityCarryingAmountAttributableToParent": {
                    "units": {
                        "USD": [
                            {"end": "2025-12-31", "val": 200, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                        ]
                    }
                },
                "UnmappedSeniorDebt": {
                    "units": {
                        "USD": [
                            {"end": "2025-12-31", "val": 111, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                        ]
                    }
                },
            },
        },
    }
    with gzip.open(edgar_dir / "CIK0001067983_companyfacts.json.gz", "wt", encoding="utf-8") as handle:
        json.dump(companyfacts, handle)

    out_jsonl = tmp_path / "sec_out.jsonl"
    code, report = extract_fundamentals.run_extraction(
        output_path=out_jsonl,
        edgar_dir=edgar_dir,
        edgar_tickers=tickers_path,
        do_import=True,
        dry_run=False,
        data_root=tmp_path,
        emit_progress=False,
    )
    assert code == 0
    assert report["summary"]["documentsAccepted"] == 1
    assert report["importResult"]["summary"]["symbolsAccepted"] == 1
    assert report["importResult"]["summary"]["errorCount"] == 0
    assert report["importResult"]["anomalies"] == []  # U-26 BalanceMismatch suppressed!
    assert "us-gaap:UnmappedSeniorDebt" in report["unmappedElements"]

    rows = [json.loads(line) for line in out_jsonl.read_text(encoding="utf-8").splitlines()]
    assert all(r["symbol"] == "BRK-B" for r in rows)
    by_key = {(r["item"], r["periodEnd"], r["consolidation"]): r for r in rows}

    assert by_key[("Revenue", "2025-12-31", "Consolidated")]["value"] == "5000"
    assert by_key[("Revenue", "2024-12-31", "Consolidated")]["value"] == "4500"
    assert ("TotalAssets", "2025-06-30", "Consolidated") not in by_key

    # U-26: 10000 - (3500 + 300) - 200 = 6000
    u26 = by_key[("TotalLiabilities", "2025-12-31", "Consolidated")]
    assert u26["value"] == "6000"
    assert u26["element"] == "derived:Assets-Equity"

    # GrossProfit derived
    assert by_key[("GrossProfit", "2025-12-31", "Consolidated")]["value"] == "2000"

    # DEI shares: periodEnd=2025-12-31, splitBasisDate=2026-01-30
    dei_sh = by_key[("SharesIssued", "2025-12-31", "Entity")]
    assert dei_sh["value"] == "1400000000"
    assert dei_sh["splitBasisDate"] == "2026-01-30"

    # EPS splitBasisDate == filedDate
    assert by_key[("EpsBasic", "2025-12-31", "Consolidated")]["splitBasisDate"] == "2026-02-20"
    assert by_key[("EpsBasic", "2025-12-31", "Consolidated")]["value"] == "12.34"


def test_extract_cli_progress_and_ticker_filter(tmp_path):
    zip_a = _make_edinet_csv_zip(
        tmp_path / "a.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "Japan GAAP"),
            ("jppfs_cor:Assets", "CurrentYearInstant", "JPY", "100"),
        ],
    )
    manifest = _write_manifest(
        tmp_path / "manifest.jsonl",
        [
            _manifest_entry(path=zip_a.name, symbol="7203-T", docId="D1"),
            _manifest_entry(path=zip_a.name, symbol="6758-T", docId="D2"),
        ],
    )
    out_jsonl = tmp_path / "cli.jsonl"
    proc = subprocess.run(
        [
            sys.executable,
            str(PYTHON_DIR / "extract_fundamentals.py"),
            "--edinet-manifest",
            str(manifest),
            "--ticker",
            "7203",
            "--output",
            str(out_jsonl),
        ],
        cwd=str(tmp_path),
        capture_output=True,
        text=True,
        check=False,
    )
    assert proc.returncode == 0
    assert "PROGRESS:0" in proc.stdout
    assert "PROGRESS:100" in proc.stdout
    lines = [json.loads(l) for l in out_jsonl.read_text(encoding="utf-8").splitlines()]
    assert len(lines) == 1
    assert lines[0]["symbol"] == "7203-T"
