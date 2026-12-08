"""Tests for Run B offline incremental fundamentals pipeline (Proposal D-05)."""

from __future__ import annotations

import ast
import datetime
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
import sync_fundamentals_pipeline  # noqa: E402


def _make_edinet_csv_zip(zip_path: Path, rows: list[tuple[str, str, str, str]]) -> Path:
    zip_path.parent.mkdir(parents=True, exist_ok=True)
    hdr = ["要素ID", "項目名", "コンテキストID", "相対年度", "連結・個別", "期間・時点", "ユニットID", "単位", "値"]
    buf = io.StringIO()
    buf.write("\t".join(hdr) + "\n")
    for eid, ctx, unit, val in rows:
        buf.write("\t".join([eid, "name", ctx, "rel", "scope", "kind", unit, "u", val]) + "\n")
    encoded = b"\xff\xfe" + buf.getvalue().encode("utf-16-le")
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("XBRL_TO_CSV/jpaud_dummy.csv", encoded)
    return zip_path


def _write_manifest(path: Path, entries: list[dict]) -> Path:
    path.write_text("\n".join(json.dumps(e) for e in entries) + "\n", encoding="utf-8")
    return path


def _manifest_entry(**overrides) -> dict:
    entry = {
        "path": "raw/sample.zip",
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


def _path_a_fact(**overrides) -> dict:
    row = {
        "schemaVersion": 1,
        "mappingVersion": 1,
        "symbol": "7203-T",
        "item": "TotalAssets",
        "periodStart": None,
        "periodEnd": "2024-03-31",
        "splitBasisDate": "2024-03-31",
        "value": "90000000000000",
        "unit": "JPY",
        "consolidation": "Consolidated",
        "standard": "IFRS",
        "source": "EDINET",
        "docId": "S100HIST2024",
        "form": "120",
        "element": "summary:TA",
        "filedDate": "2024-06-25",
    }
    row.update(overrides)
    return row


def test_pipeline_and_store_no_network_imports():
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
    for filename in ("sync_fundamentals_pipeline.py", "fundamentals_store.py"):
        source = (PYTHON_DIR / filename).read_text(encoding="utf-8")
        tree = ast.parse(source, filename=filename)
        for node in ast.walk(tree):
            if isinstance(node, ast.Import):
                for alias in node.names:
                    assert alias.name.split(".")[0] not in forbidden
            elif isinstance(node, ast.ImportFrom) and node.module:
                assert node.module.split(".")[0] not in forbidden


def test_dry_run_creates_zero_files_and_validates_corrupt_state(tmp_path):
    zip_ok = _make_edinet_csv_zip(
        tmp_path / "raw" / "ok.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "1000"),
            ("jpcrp030000-asr_E02144-000:TotalNetRevenuesIFRS", "CurrentYearDuration", "JPY", "500"),
        ],
    )
    manifest = _write_manifest(tmp_path / "manifest.jsonl", [_manifest_entry(path="raw/ok.zip")])
    data_root = tmp_path / "data_clean"
    data_root.mkdir()

    code, report = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        data_root=data_root,
        dry_run=True,
        emit_progress=False,
    )
    assert code == 0
    assert report["dryRun"] is True
    assert report["edinet"]["documentsProcessed"] == 1
    assert report["importResult"]["summary"]["rowsAdded"] == 2
    assert not (data_root / "Fundamentals").exists()

    # Corrupt existing _state/ingested_docs.json -> dry-run returns exit 2 cleanly without overwriting it
    state_dir = fundamentals_store.get_state_dir(data_root)
    state_dir.mkdir(parents=True, exist_ok=True)
    state_path = state_dir / sync_fundamentals_pipeline.STATE_FILE_NAME
    state_path.write_text("{corrupt json", encoding="utf-8")

    code_bad, bad_report = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        data_root=data_root,
        dry_run=True,
        emit_progress=False,
    )
    assert code_bad == 2
    assert "Corrupt JSON" in bad_report["error"]


def test_incremental_skip_mapping_version_bump_and_force_reextract(tmp_path):
    zip_a = _make_edinet_csv_zip(
        tmp_path / "raw" / "a.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "Japan GAAP"),
            ("jppfs_cor:Assets", "CurrentYearInstant", "JPY", "2000"),
        ],
    )
    manifest = _write_manifest(
        tmp_path / "manifest.jsonl",
        [_manifest_entry(path="raw/a.zip", symbol="1332-T", docId="DOC_A")],
    )
    edgar_dir = tmp_path / "edgar"
    edgar_dir.mkdir()
    tickers_path = tmp_path / "company_tickers.json"
    tickers_path.write_text(json.dumps({"0": {"cik_str": 320193, "ticker": "AAPL"}}), encoding="utf-8")
    companyfacts = {
        "cik": 320193,
        "facts": {
            "us-gaap": {
                "Assets": {
                    "units": {
                        "USD": [
                            {"end": "2025-12-31", "val": 5000, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                        ]
                    }
                },
                "Revenues": {
                    "units": {
                        "USD": [
                            {"start": "2025-01-01", "end": "2025-12-31", "val": 3000, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
                        ]
                    }
                },
            }
        },
    }
    with gzip.open(edgar_dir / "CIK0000320193.json.gz", "wt", encoding="utf-8") as h:
        json.dump(companyfacts, h)

    data_root = tmp_path / "data"
    code1, rep1 = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        edgar_dir=edgar_dir,
        edgar_tickers=tickers_path,
        data_root=data_root,
        emit_progress=False,
    )
    assert code1 == 0
    assert rep1["edinet"]["documentsProcessed"] == 1
    assert rep1["edgar"]["filesProcessed"] == 1
    assert rep1["importResult"]["summary"]["symbolsAccepted"] == 2

    # Second run skips everything with zero work
    code2, rep2 = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        edgar_dir=edgar_dir,
        edgar_tickers=tickers_path,
        data_root=data_root,
        emit_progress=False,
    )
    assert code2 == 0
    assert rep2["edinet"]["documentsSkipped"] == 1
    assert rep2["edinet"]["documentsProcessed"] == 0
    assert rep2["edgar"]["filesSkipped"] == 1
    assert rep2["edgar"]["filesProcessed"] == 0
    assert rep2["importResult"] is None

    # Simulate older mappingVersion=1 recorded on DOC_A -> auto triggers re-extract of DOC_A only
    state_path = fundamentals_store.get_state_dir(data_root) / sync_fundamentals_pipeline.STATE_FILE_NAME
    state = json.loads(state_path.read_text(encoding="utf-8"))
    state["edinetDocs"]["DOC_A"]["mappingVersion"] = 1
    state_path.write_text(json.dumps(state), encoding="utf-8")

    code3, rep3 = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        edgar_dir=edgar_dir,
        edgar_tickers=tickers_path,
        data_root=data_root,
        emit_progress=False,
    )
    assert code3 == 0
    assert rep3["edinet"]["documentsProcessed"] == 1
    assert rep3["edgar"]["filesSkipped"] == 1

    # --force-reextract re-processes both cleanly
    code4, rep4 = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        edgar_dir=edgar_dir,
        edgar_tickers=tickers_path,
        data_root=data_root,
        force_reextract=True,
        emit_progress=False,
    )
    assert code4 == 0
    assert rep4["edinet"]["documentsProcessed"] == 1
    assert rep4["edgar"]["filesProcessed"] == 1


def test_ticker_filter_isolation_and_jsonl_combination_rejection(tmp_path):
    zip_a = _make_edinet_csv_zip(
        tmp_path / "raw" / "t1.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "100"),
        ],
    )
    zip_b = _make_edinet_csv_zip(
        tmp_path / "raw" / "t2.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "200"),
        ],
    )
    manifest = _write_manifest(
        tmp_path / "manifest.jsonl",
        [
            _manifest_entry(path="raw/t1.zip", symbol="7203-T", docId="DOC7203"),
            _manifest_entry(path="raw/t2.zip", symbol="1332-T", docId="DOC1332"),
        ],
    )
    path_a = tmp_path / "hist.jsonl"
    path_a.write_text(json.dumps(_path_a_fact()) + "\n", encoding="utf-8")

    # --ticker cannot combine with --jsonl-input
    code_err, _ = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        jsonl_inputs=[path_a],
        tickers=["7203-T"],
        data_root=tmp_path / "data_err",
        emit_progress=False,
    )
    assert code_err == 2

    data_root = tmp_path / "data_ok"
    code_ok, rep_ok = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        tickers=["7203"],
        data_root=data_root,
        emit_progress=False,
    )
    assert code_ok == 0
    assert rep_ok["edinet"]["documentsTotal"] == 1
    assert rep_ok["edinet"]["documentsProcessed"] == 1
    store_dir = fundamentals_store.get_store_dir(data_root)
    assert (store_dir / "7203-T.facts.parquet").exists()
    assert not (store_dir / "1332-T.facts.parquet").exists()
    state = json.loads((fundamentals_store.get_state_dir(data_root) / sync_fundamentals_pipeline.STATE_FILE_NAME).read_text(encoding="utf-8"))
    assert "DOC7203" in state["edinetDocs"]
    assert "DOC1332" not in state["edinetDocs"]


def test_compound_path_a_and_b_bundling_and_partial_failure_retry_semantics(tmp_path):
    zip_ok = _make_edinet_csv_zip(
        tmp_path / "raw" / "ok.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "2000"),
            ("jpcrp030000-asr_E02144-000:TotalNetRevenuesIFRS", "CurrentYearDuration", "JPY", "1000"),
        ],
    )
    manifest = _write_manifest(
        tmp_path / "manifest.jsonl",
        [_manifest_entry(path="raw/ok.zip", symbol="7203-T", docId="DOC7203")],
    )
    # Path A contains one invalid row for 9999-T (negative TotalAssets is SignAnomaly, use future filedDate for rejection)
    path_a = tmp_path / "mixed.jsonl"
    valid_pa = _path_a_fact(symbol="7203-T", docId="S100HIST", periodEnd="2024-03-31", filedDate="2024-06-25")
    bad_pa = _path_a_fact(symbol="9999-T", docId="BAD1", filedDate="2099-01-01")
    path_a.write_text(json.dumps(valid_pa) + "\n" + json.dumps(bad_pa) + "\n", encoding="utf-8")

    data_root = tmp_path / "data"
    code1, rep1 = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        jsonl_inputs=[path_a],
        data_root=data_root,
        emit_progress=False,
    )
    assert code1 == 1
    assert rep1["status"] == "partial_failure"
    # 7203-T succeeded cleanly (both Path B and Path A facts persisted in one bundled import), 9999-T rejected cleanly
    assert rep1["importResult"]["summary"]["symbolsAccepted"] == 1
    assert rep1["importResult"]["summary"]["symbolsRejected"] == 1
    store_dir = fundamentals_store.get_store_dir(data_root)
    assert (store_dir / "7203-T.facts.parquet").exists()
    assert not (store_dir / "9999-T.facts.parquet").exists()

    # Checkpoints: EDINET DOC7203 succeeded -> skipped on retry; failed mixed.jsonl did NOT advance!
    state = json.loads((fundamentals_store.get_state_dir(data_root) / sync_fundamentals_pipeline.STATE_FILE_NAME).read_text(encoding="utf-8"))
    assert "DOC7203" in state["edinetDocs"]
    assert sync_fundamentals_pipeline._normalize_path_key(path_a) not in state["jsonlFiles"]

    # Fix bad line in mixed.jsonl and re-run -> 7203-T skipped idempotently, 9999-T imported, mixed.jsonl checkpointed!
    fixed_pa = _path_a_fact(symbol="9999-T", docId="GOOD1", filedDate="2024-06-25")
    path_a.write_text(json.dumps(valid_pa) + "\n" + json.dumps(fixed_pa) + "\n", encoding="utf-8")

    code2, rep2 = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        jsonl_inputs=[path_a],
        data_root=data_root,
        emit_progress=False,
    )
    assert code2 == 0
    assert rep2["edinet"]["documentsSkipped"] == 1
    assert rep2["jsonl"]["filesProcessed"] == 1
    assert (store_dir / "9999-T.facts.parquet").exists()

    # Third run skips both manifest and fixed mixed.jsonl (sha256 match)
    code3, rep3 = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        jsonl_inputs=[path_a],
        data_root=data_root,
        emit_progress=False,
    )
    assert code3 == 0
    assert rep3["jsonl"]["filesSkipped"] == 1
    assert rep3["importResult"] is None


def test_two_level_lock_contention_cli_progress_and_report_collision(tmp_path):
    jsonl_file = tmp_path / "pa.jsonl"
    jsonl_file.write_text(json.dumps(_path_a_fact()) + "\n", encoding="utf-8")
    data_root = tmp_path / "data"

    # Outer .pipeline.lock held -> exit 3 immediately
    with fundamentals_store.acquire_pipeline_lock(fundamentals_store.get_state_dir(data_root)):
        c_outer, r_outer = sync_fundamentals_pipeline.run_pipeline(
            jsonl_inputs=[jsonl_file],
            data_root=data_root,
            emit_progress=False,
        )
        assert c_outer == 3
        assert "Pipeline lock is held" in r_outer["error"]

    # Inner .writer.lock held while .pipeline.lock is free -> exit 3 with untouched state checkpoint
    with fundamentals_store.acquire_writer_lock(fundamentals_store.get_store_dir(data_root)):
        c_inner, r_inner = sync_fundamentals_pipeline.run_pipeline(
            jsonl_inputs=[jsonl_file],
            data_root=data_root,
            emit_progress=False,
        )
        assert c_inner == 3
        assert "Writer lock is held" in r_inner["error"]
    assert not (fundamentals_store.get_state_dir(data_root) / sync_fundamentals_pipeline.STATE_FILE_NAME).exists()

    # CLI execution outside repo cwd checks PROGRESS:0..100 + report uniqueness helper
    proc = subprocess.run(
        [
            sys.executable,
            str(PYTHON_DIR / "sync_fundamentals_pipeline.py"),
            "--jsonl-input",
            str(jsonl_file),
            "--data-root",
            str(data_root),
        ],
        cwd=str(tmp_path),
        capture_output=True,
        text=True,
        check=False,
    )
    assert proc.returncode == 0
    for pct in ("PROGRESS:0", "PROGRESS:20", "PROGRESS:50", "PROGRESS:80", "PROGRESS:100"):
        assert pct in proc.stdout

    reports_dir = fundamentals_store.get_reports_dir(data_root)
    ts = datetime.datetime(2026, 12, 7, 9, 0, 0, tzinfo=datetime.timezone.utc)
    p0 = sync_fundamentals_pipeline._unique_report_path(reports_dir, ts)
    p0.write_text("{}\n", encoding="utf-8")
    p1 = sync_fundamentals_pipeline._unique_report_path(reports_dir, ts)
    assert p1.name == "pipeline-20261207T090000Z-1.json"


def test_phase1_noncanonical_error_attribution_and_fresh_edgar_ticker_prefilter(tmp_path):
    """Phase 1 fixes: (1) unattributed bare '7203' typo in Path A must not block accepted Path B 'DOC7203';
    (2) fresh-store --edgar-dir with --ticker skips unmatched CIK filenames before counting/decompressing."""
    zip_ok = _make_edinet_csv_zip(
        tmp_path / "raw" / "ok.zip",
        [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "2000"),
        ],
    )
    manifest = _write_manifest(
        tmp_path / "manifest.jsonl",
        [_manifest_entry(path="raw/ok.zip", symbol="7203-T", docId="DOC7203")],
    )
    bad_unattributed = tmp_path / "bad_bare.jsonl"
    bad_unattributed.write_text(json.dumps(_path_a_fact(symbol="7203", docId="D_BARE")) + "\n", encoding="utf-8")

    data_compound = tmp_path / "data_compound"
    code_cmp, rep_cmp = sync_fundamentals_pipeline.run_pipeline(
        edinet_manifest=manifest,
        jsonl_inputs=[bad_unattributed],
        data_root=data_compound,
        emit_progress=False,
    )
    assert code_cmp == 1
    assert rep_cmp["importResult"]["summary"]["symbolsAccepted"] == 1
    assert (fundamentals_store.get_store_dir(data_compound) / "7203-T.facts.parquet").exists()
    state_cmp = json.loads((fundamentals_store.get_state_dir(data_compound) / sync_fundamentals_pipeline.STATE_FILE_NAME).read_text(encoding="utf-8"))
    assert "DOC7203" in state_cmp["edinetDocs"]
    assert sync_fundamentals_pipeline._normalize_path_key(bad_unattributed) not in state_cmp["jsonlFiles"]

    # Fresh-store --edgar-dir + --ticker AAPL ignores corrupt unmatched CIK0001067983_companyfacts.json.gz completely
    edgar_dir = tmp_path / "edgar"
    edgar_dir.mkdir()
    tickers_path = tmp_path / "company_tickers.json"
    tickers_path.write_text(
        json.dumps({"0": {"cik_str": 320193, "ticker": "AAPL"}, "1": {"cik_str": 1067983, "ticker": "BRK.B"}}),
        encoding="utf-8",
    )
    companyfacts_aapl = {
        "cik": 320193,
        "facts": {
            "us-gaap": {
                "Assets": {
                    "units": {
                        "USD": [{"end": "2025-12-31", "val": 5000, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]
                    }
                },
                "Revenues": {
                    "units": {
                        "USD": [{"start": "2025-01-01", "end": "2025-12-31", "val": 3000, "accn": "0001-26-000001", "fy": 2025, "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]
                    }
                },
            }
        },
    }
    with gzip.open(edgar_dir / "CIK0000320193.json.gz", "wt", encoding="utf-8") as h:
        json.dump(companyfacts_aapl, h)
    # Write deliberately non-gzipped junk for BRK-B; pre-filter skips it before parsing!
    (edgar_dir / "CIK0001067983_companyfacts.json.gz").write_bytes(b"NOT_GZIP_CONTENT")

    data_edgar = tmp_path / "data_edgar"
    code_edg, rep_edg = sync_fundamentals_pipeline.run_pipeline(
        edgar_dir=edgar_dir,
        edgar_tickers=tickers_path,
        tickers=["AAPL"],
        data_root=data_edgar,
        emit_progress=False,
    )
    assert code_edg == 0
    assert rep_edg["edgar"]["filesTotal"] == 1
    assert rep_edg["edgar"]["filesProcessed"] == 1
    assert (fundamentals_store.get_store_dir(data_edgar) / "AAPL.facts.parquet").exists()
