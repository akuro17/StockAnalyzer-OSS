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


def test_mapping_v2_wildcard_validation_and_edinet_ifrs_revenue_resolution(tmp_path):
    mapping_version, _ = extract_fundamentals.load_mapping()
    assert mapping_version == 2
    assert "OperatingRevenues" not in extract_fundamentals._EDINET_UNMAPPED_KEYWORDS
    assert "CompletedConstruction" in extract_fundamentals._EDINET_UNMAPPED_KEYWORDS

    bad_map_us = tmp_path / "bad_us.json"
    bad_map_us.write_text(
        json.dumps({"mappingVersion": 2, "items": {"Revenue": {"usgaap": ["jpcrp030000-asr_*:TotalNetRevenuesIFRS"], "jgaap": [], "ifrs": []}}}),
        encoding="utf-8",
    )
    with pytest.raises(ValueError, match="Unsupported wildcard tag"):
        extract_fundamentals.load_mapping(bad_map_us)

    bad_map_ext = tmp_path / "bad_ext.json"
    bad_map_ext.write_text(
        json.dumps({"mappingVersion": 2, "items": {"Revenue": {"usgaap": [], "jgaap": [], "ifrs": ["ext_company_*:TotalNetRevenuesIFRS"]}}}),
        encoding="utf-8",
    )
    with pytest.raises(ValueError, match="Unsupported wildcard tag"):
        extract_fundamentals.load_mapping(bad_map_ext)

    # 7203-T (company-specific ASR Revenue + CostOfSales -> derived GrossProfit; segment excluded)
    zip_7203 = _make_edinet_csv_zip(
        tmp_path / "7203.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "105522331000000"),
            ("jpcrp030000-asr_E02144-000:OperatingRevenuesIFRSKeyFinancialData", "CurrentYearDuration", "JPY", "50684952000000"),
            ("jpcrp030000-asr_E02144-000:TotalNetRevenuesIFRS", "CurrentYearDuration", "JPY", "50684952000000"),
            ("jpcrp030000-asr_E02144-000:TotalNetRevenuesIFRS", "CurrentYearDuration_AutomotiveReportableSegmentMember", "JPY", "45201924000000"),
            ("jpigp_cor:CostOfSalesIFRS", "CurrentYearDuration", "JPY", "39141418000000"),
            # Unextracted unmapped items to validate _should_flag_edinet_unmapped vs ext_company
            ("jpcrp_cor:OtherRevenueSummaryOfBusinessResults", "CurrentYearDuration", "JPY", "100"),
            ("jppfs_cor:NetSalesOfCompletedConstructionContracts", "CurrentYearDuration", "JPY", "200"),
            ("jpcrp030000-asr_E02144-000:ExtraUnmappedRevenue", "CurrentYearDuration", "JPY", "300"),
            ("ext_company:CustomRevenue", "CurrentYearDuration", "JPY", "400"),
        ],
    )
    # 6758-T (SalesAndFinancialServicesRevenueIFRSKeyFinancialData) + lexical tie-break E00001-000 vs E01777-000
    zip_6758 = _make_edinet_csv_zip(
        tmp_path / "6758.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "30000000000000"),
            ("jpcrp030000-asr_E01777-000:SalesAndFinancialServicesRevenueIFRSKeyFinancialData", "CurrentYearDuration", "JPY", "12479620000000"),
            ("jpcrp030000-asr_E00001-000:SalesAndFinancialServicesRevenueIFRSKeyFinancialData", "CurrentYearDuration", "JPY", "9999"),
        ],
    )
    # 5016-T (generic jpigp_cor:NetSalesIFRS)
    zip_5016 = _make_edinet_csv_zip(
        tmp_path / "5016.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "2000000000000"),
            ("jpigp_cor:NetSalesIFRS", "CurrentYearDuration", "JPY", "884638000000"),
            ("jpigp_cor:CostOfSalesIFRS", "CurrentYearDuration", "JPY", "682987000000"),
        ],
    )
    manifest = _write_manifest(
        tmp_path / "manifest.jsonl",
        [
            _manifest_entry(path=zip_7203.name, symbol="7203-T", docId="DOC7203"),
            _manifest_entry(path=zip_6758.name, symbol="6758-T", docId="DOC6758"),
            _manifest_entry(path=zip_5016.name, symbol="5016-T", docId="DOC5016"),
        ],
    )
    out_jsonl = tmp_path / "ifrs_rev.jsonl"
    code, report = extract_fundamentals.run_extraction(
        output_path=out_jsonl,
        edinet_manifest=manifest,
        do_import=True,
        dry_run=False,
        data_root=tmp_path,
        emit_progress=False,
    )
    assert code == 0
    assert report["mappingVersion"] == 2
    assert report["importResult"]["summary"]["errorCount"] == 0

    rows = [json.loads(l) for l in out_jsonl.read_text(encoding="utf-8").splitlines()]
    by_sym_item = {(r["symbol"], r["item"]): r for r in rows}

    rev_7203 = by_sym_item[("7203-T", "Revenue")]
    assert rev_7203["value"] == "50684952000000"
    assert rev_7203["element"] == "jpcrp030000-asr_E02144-000:TotalNetRevenuesIFRS"
    assert "*" not in rev_7203["element"]
    assert by_sym_item[("7203-T", "GrossProfit")]["value"] == "11543534000000"
    assert by_sym_item[("7203-T", "GrossProfit")]["element"] == "derived:Revenue-CostOfRevenue"

    # Lexical tie-break picks E00001-000 over E01777-000 deterministically and ignores wildcard literal
    rev_6758 = by_sym_item[("6758-T", "Revenue")]
    assert rev_6758["element"] == "jpcrp030000-asr_E00001-000:SalesAndFinancialServicesRevenueIFRSKeyFinancialData"
    assert rev_6758["value"] == "9999"

    rev_5016 = by_sym_item[("5016-T", "Revenue")]
    assert rev_5016["element"] == "jpigp_cor:NetSalesIFRS"
    assert rev_5016["value"] == "884638000000"
    assert by_sym_item[("5016-T", "GrossProfit")]["value"] == "201651000000"

    assert "jpcrp_cor:OtherRevenueSummaryOfBusinessResults" in report["unmappedElements"]
    assert "jppfs_cor:NetSalesOfCompletedConstructionContracts" in report["unmappedElements"]
    assert "jpcrp030000-asr_E02144-000:ExtraUnmappedRevenue" in report["unmappedElements"]
    assert "ext_company:CustomRevenue" not in report["unmappedElements"]


def test_run_c_nonfinancial_jgaap_construction_telecom_and_ifrs_duplicate_dedup(tmp_path):
    """Verify Run C mappings (1944-T CNS 3 tags + total priority over CNS, 2282-T duplicate context dedup + derived GP, 9436-T Option A summary)."""
    # 1. 1944-T pattern: JGAAP construction with CNS tags only
    zip_1944 = _make_edinet_csv_zip(
        tmp_path / "1944.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "Japan GAAP"),
            ("jppfs_cor:Assets", "CurrentYearInstant", "JPY", "600000000000"),
            ("jppfs_cor:Assets", "Prior1YearInstant", "JPY", "550000000000"),
            ("jppfs_cor:NetSalesOfCompletedConstructionContractsCNS", "CurrentYearDuration", "JPY", "750742000000"),
            ("jppfs_cor:CostOfSalesOfCompletedConstructionContractsCNS", "CurrentYearDuration", "JPY", "573831000000"),
            ("jppfs_cor:GrossProfitOnCompletedConstructionContractsCNS", "CurrentYearDuration", "JPY", "176911000000"),
            ("jppfs_cor:NetSalesOfCompletedConstructionContractsCNS", "Prior1YearDuration", "JPY", "705058000000"),
            ("jppfs_cor:CostOfSalesOfCompletedConstructionContractsCNS", "Prior1YearDuration", "JPY", "572255000000"),
            ("jppfs_cor:GrossProfitOnCompletedConstructionContractsCNS", "Prior1YearDuration", "JPY", "132803000000"),
        ],
    )
    # 2. Sideline-revenue general contractor: generic NetSales/CostOfSales/GrossProfit MUST beat CNS
    zip_sideline = _make_edinet_csv_zip(
        tmp_path / "sideline_cns.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "Japan GAAP"),
            ("jppfs_cor:Assets", "CurrentYearInstant", "JPY", "900000000000"),
            ("jppfs_cor:NetSales", "CurrentYearDuration", "JPY", "1200000000000"),
            ("jppfs_cor:NetSalesOfCompletedConstructionContractsCNS", "CurrentYearDuration", "JPY", "950000000000"),
            ("jppfs_cor:CostOfSales", "CurrentYearDuration", "JPY", "1000000000000"),
            ("jppfs_cor:CostOfSalesOfCompletedConstructionContractsCNS", "CurrentYearDuration", "JPY", "800000000000"),
            ("jppfs_cor:GrossProfit", "CurrentYearDuration", "JPY", "200000000000"),
            ("jppfs_cor:GrossProfitOnCompletedConstructionContractsCNS", "CurrentYearDuration", "JPY", "150000000000"),
        ],
    )
    # 3. 2282-T pattern: duplicate same-context jpigp_cor:NetSalesIFRS + segments + derived GrossProfit
    zip_2282 = _make_edinet_csv_zip(
        tmp_path / "2282.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "1000000000000"),
            ("jpigp_cor:AssetsIFRS", "Prior1YearInstant", "JPY", "950000000000"),
            ("jpigp_cor:NetSalesIFRS", "CurrentYearDuration", "JPY", "1457391000000"),
            ("jpigp_cor:NetSalesIFRS", "CurrentYearDuration", "JPY", "1457391000000"),  # duplicate identical row
            ("jpigp_cor:NetSalesIFRS", "Prior1YearDuration", "JPY", "1370553000000"),
            ("jpigp_cor:NetSalesIFRS", "Prior1YearDuration", "JPY", "1370553000000"),  # duplicate identical row
            ("jpigp_cor:NetSalesIFRS", "CurrentYearDuration_ReportableSegmentsMember", "JPY", "1595499000000"),
            ("jpigp_cor:CostOfSalesIFRS", "CurrentYearDuration", "JPY", "1206807000000"),
            ("jpigp_cor:CostOfSalesIFRS", "Prior1YearDuration", "JPY", "1150170000000"),
        ],
    )
    # 4. 9436-T pattern: Option A OperatingRevenue1SummaryOfBusinessResults fallback, no CostOfSales/GrossProfit
    zip_9436 = _make_edinet_csv_zip(
        tmp_path / "9436.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "Japan GAAP"),
            ("jppfs_cor:Assets", "CurrentYearInstant", "JPY", "120000000000"),
            ("jppfs_cor:Assets", "Prior1YearInstant", "JPY", "115000000000"),
            ("jpcrp_cor:OperatingRevenue1SummaryOfBusinessResults", "CurrentYearDuration", "JPY", "86348000000"),
            ("jpcrp_cor:OperatingRevenue1SummaryOfBusinessResults", "Prior1YearDuration", "JPY", "84314000000"),
            ("jpcrp_cor:OperatingRevenue1SummaryOfBusinessResults", "CurrentYearDuration_NonConsolidatedMember", "JPY", "82552000000"),
            ("jpcrp_cor:OperatingRevenue1SummaryOfBusinessResults", "Prior1YearDuration_NonConsolidatedMember", "JPY", "80061000000"),
            ("jppfs_cor:OperatingRevenueOILTelecommunications", "CurrentYearDuration", "JPY", "52291000000"),
            ("jppfs_cor:OperatingRevenueIncidentalELC", "CurrentYearDuration", "JPY", "34057000000"),
        ],
    )

    manifest = _write_manifest(
        tmp_path / "manifest.jsonl",
        [
            _manifest_entry(path=zip_1944.name, symbol="1944-T", docId="DOC1944"),
            _manifest_entry(path=zip_sideline.name, symbol="1801-T", docId="DOC1801"),
            _manifest_entry(path=zip_2282.name, symbol="2282-T", docId="DOC2282"),
            _manifest_entry(path=zip_9436.name, symbol="9436-T", docId="DOC9436"),
        ],
    )
    out_jsonl = tmp_path / "run_c.jsonl"
    code, report = extract_fundamentals.run_extraction(
        output_path=out_jsonl,
        edinet_manifest=manifest,
        do_import=True,
        dry_run=False,
        data_root=tmp_path,
        emit_progress=False,
    )
    assert code == 0
    assert report["mappingVersion"] == 2
    assert report["importResult"]["summary"]["errorCount"] == 0

    rows = [json.loads(l) for l in out_jsonl.read_text(encoding="utf-8").splitlines()]
    by_key = {(r["symbol"], r["item"], r["periodEnd"], r["consolidation"]): r for r in rows}

    # 1944-T CNS 3 tags (CY & PY)
    assert by_key[("1944-T", "Revenue", "2026-03-31", "Consolidated")]["value"] == "750742000000"
    assert by_key[("1944-T", "Revenue", "2026-03-31", "Consolidated")]["element"] == "jppfs_cor:NetSalesOfCompletedConstructionContractsCNS"
    assert by_key[("1944-T", "CostOfRevenue", "2026-03-31", "Consolidated")]["value"] == "573831000000"
    assert by_key[("1944-T", "GrossProfit", "2026-03-31", "Consolidated")]["value"] == "176911000000"
    assert by_key[("1944-T", "GrossProfit", "2025-03-31", "Consolidated")]["value"] == "132803000000"

    # Sideline contractor keeps total NetSales / CostOfSales / GrossProfit instead of CNS
    assert by_key[("1801-T", "Revenue", "2026-03-31", "Consolidated")]["value"] == "1200000000000"
    assert by_key[("1801-T", "Revenue", "2026-03-31", "Consolidated")]["element"] == "jppfs_cor:NetSales"
    assert by_key[("1801-T", "CostOfRevenue", "2026-03-31", "Consolidated")]["element"] == "jppfs_cor:CostOfSales"
    assert by_key[("1801-T", "GrossProfit", "2026-03-31", "Consolidated")]["value"] == "200000000000"

    # 2282-T duplicate context collapsed cleanly to 1 fact per period & GrossProfit auto-derived
    rev_2282_cy_rows = [r for r in rows if r["symbol"] == "2282-T" and r["item"] == "Revenue" and r["periodEnd"] == "2026-03-31"]
    assert len(rev_2282_cy_rows) == 1
    assert rev_2282_cy_rows[0]["value"] == "1457391000000"
    gp_2282_cy = by_key[("2282-T", "GrossProfit", "2026-03-31", "Consolidated")]
    assert gp_2282_cy["value"] == "250584000000"
    assert gp_2282_cy["element"] == "derived:Revenue-CostOfRevenue"
    gp_2282_py = by_key[("2282-T", "GrossProfit", "2025-03-31", "Consolidated")]
    assert gp_2282_py["value"] == "220383000000"

    # 9436-T Option A summary element & no CostOfRevenue / GrossProfit
    assert by_key[("9436-T", "Revenue", "2026-03-31", "Consolidated")]["value"] == "86348000000"
    assert by_key[("9436-T", "Revenue", "2026-03-31", "Consolidated")]["element"] == "jpcrp_cor:OperatingRevenue1SummaryOfBusinessResults"
    assert by_key[("9436-T", "Revenue", "2025-03-31", "Consolidated")]["value"] == "84314000000"
    assert by_key[("9436-T", "Revenue", "2026-03-31", "NonConsolidated")]["value"] == "82552000000"
    assert not any(r["symbol"] == "9436-T" and r["item"] in ("CostOfRevenue", "GrossProfit") for r in rows)


def test_ifrs_summary_takes_priority_over_net_sales_ifrs_preserving_4324_net_basis(tmp_path):
    """4324-T pattern: when both RevenueIFRSSummaryOfBusinessResults (net) and NetSalesIFRS (gross billings)
    exist, RevenueIFRSSummaryOfBusinessResults MUST win so series stays continuous with recent years."""
    zip_4324 = _make_edinet_csv_zip(
        tmp_path / "4324.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "3000000000000"),
            ("jpcrp_cor:RevenueIFRSSummaryOfBusinessResults", "CurrentYearDuration", "JPY", "1085592000000"),
            ("jpigp_cor:NetSalesIFRS", "CurrentYearDuration", "JPY", "5256492000000"),
            ("jpigp_cor:CostOfSalesIFRS", "CurrentYearDuration", "JPY", "109014000000"),
            ("jpigp_cor:GrossProfitIFRS", "CurrentYearDuration", "JPY", "976577000000"),
        ],
    )
    zip_5016 = _make_edinet_csv_zip(
        tmp_path / "5016.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "2000000000000"),
            ("jpigp_cor:NetSalesIFRS", "CurrentYearDuration", "JPY", "884638000000"),
        ],
    )
    manifest = _write_manifest(
        tmp_path / "manifest.jsonl",
        [
            _manifest_entry(path=zip_4324.name, symbol="4324-T", docId="DOC4324"),
            _manifest_entry(path=zip_5016.name, symbol="5016-T", docId="DOC5016"),
        ],
    )
    out_jsonl = tmp_path / "out.jsonl"
    code, report = extract_fundamentals.run_extraction(
        output_path=out_jsonl,
        edinet_manifest=manifest,
        do_import=True,
        dry_run=False,
        data_root=tmp_path,
        emit_progress=False,
    )
    assert code == 0
    assert report["importResult"]["summary"]["errorCount"] == 0
    rows = [json.loads(l) for l in out_jsonl.read_text(encoding="utf-8").splitlines()]
    rev_by_sym = {r["symbol"]: r for r in rows if r["item"] == "Revenue"}
    assert rev_by_sym["4324-T"]["value"] == "1085592000000"
    assert rev_by_sym["4324-T"]["element"] == "jpcrp_cor:RevenueIFRSSummaryOfBusinessResults"
    assert rev_by_sym["5016-T"]["value"] == "884638000000"
    assert rev_by_sym["5016-T"]["element"] == "jpigp_cor:NetSalesIFRS"
