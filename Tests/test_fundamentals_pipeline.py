"""Tests for Run B offline incremental fundamentals pipeline (Proposal D-05)."""

from __future__ import annotations

import ast
import datetime
from decimal import Decimal
import gzip
import io
import json
import os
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
import import_fundamentals  # noqa: E402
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

# IP08: characterize the existing offline contracts; do not unify source predicates.


def _ip08_source(tmp_path, source):
    """Hand-built offline sources with a known one- or two-row expected result."""
    if source == "EDINET":
        source_path = _make_edinet_csv_zip(
            tmp_path / "raw" / "ip08.zip",
            [("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
             ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "1000.1250")],
        )
        manifest = _write_manifest(tmp_path / "manifest.jsonl", [
            _manifest_entry(path="raw/ip08.zip", docId="IP08_DOC")])
        return ({"edinet_manifest": manifest}, source_path, "edinetDocs", "IP08_DOC",
                "7203-T", "IP08_DOC", {"TotalAssets": Decimal("1000.1250")})
    edgar_dir = tmp_path / "edgar"
    edgar_dir.mkdir()
    ticker_path = tmp_path / "company_tickers.json"
    ticker_path.write_text(json.dumps({"0": {"cik_str": 320193, "ticker": "AAPL"}}), encoding="utf-8")
    companyfacts = {"cik": 320193, "facts": {"us-gaap": {
        "Assets": {"units": {"USD": [
            {"end": "2025-12-31", "val": 5000.125, "accn": "IP08_ACCESSION",
             "form": "10-K", "filed": "2026-02-20"}]}},
        "Revenues": {"units": {"USD": [
            {"start": "2025-01-01", "end": "2025-12-31", "val": 3000.25,
             "accn": "IP08_ACCESSION", "form": "10-K", "filed": "2026-02-20"}]}}
    }}}
    source_path = edgar_dir / "CIK0000320193.json"
    source_path.write_text(json.dumps(companyfacts), encoding="utf-8")
    return ({"edgar_dir": edgar_dir, "edgar_tickers": ticker_path}, source_path,
            "edgarFiles", source_path.name, "AAPL", "IP08_ACCESSION",
            {"TotalAssets": Decimal("5000.1250"), "Revenue": Decimal("3000.2500")})


def _ip08_checkpoint(data_root, section, key, previous):
    state = {"schemaVersion": 1, "edinetDocs": {}, "edgarFiles": {}, "jsonlFiles": {}}
    if previous != "missing":
        state[section][key] = previous
    path = fundamentals_store.get_state_dir(data_root) / sync_fundamentals_pipeline.STATE_FILE_NAME
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(state), encoding="utf-8")
    return path


def _ip08_inventory(root):
    """Include directory names and file bytes, not just the files that still exist."""
    return {p.relative_to(root).as_posix(): None if p.is_dir() else p.read_bytes()
            for p in root.rglob("*")}


def _ip08_run(inputs, data_root, **options):
    code, report = sync_fundamentals_pipeline.run_pipeline(
        **inputs, data_root=data_root, emit_progress=False, **options)
    print("IP08_RAW " + json.dumps({"exit": code, "report": report}, sort_keys=True))
    return code, report


def _ip08_assert_rows(data_root, symbol, expected, mapping_version=2):
    rows = fundamentals_store.read_symbol_facts(
        fundamentals_store.resolve_symbol_facts_path(fundamentals_store.get_store_dir(data_root), symbol))
    actual = sorted((r.item, r.mapping_version, r.value) for r in rows)
    wanted = sorted((item, mapping_version, value) for item, value in expected.items())
    assert actual == wanted
    assert all(r.value.as_tuple().exponent == -4 for r in rows)
    print("IP08_EXACT " + json.dumps({"symbol": symbol, "expected": wanted,
                                       "actual": actual, "tolerance": 0}, default=str))
    return rows


@pytest.mark.parametrize("force", [False, True])
@pytest.mark.parametrize("previous,skip_without_force", [
    pytest.param("missing", False, id="missing"),
    pytest.param(None, False, id="null"),
    pytest.param([], False, id="not-dict"),
    pytest.param({}, False, id="missing-version"),
    pytest.param({"mappingVersion": None}, False, id="null-version"),
    pytest.param({"mappingVersion": "2"}, False, id="string-version"),
    pytest.param({"mappingVersion": True}, False, id="bool-true"),
    pytest.param({"mappingVersion": False}, False, id="bool-false"),
    pytest.param({"mappingVersion": 2.0}, False, id="float-equal"),
    pytest.param({"mappingVersion": 1}, False, id="lower"),
    pytest.param({"mappingVersion": 2}, True, id="equal"),
    pytest.param({"mappingVersion": 3}, True, id="higher"),
])
def test_ip08_edinet_skip_truth_table(tmp_path, force, previous, skip_without_force):
    inputs, _, section, key, symbol, _, expected = _ip08_source(tmp_path, "EDINET")
    data_root = tmp_path / "data"
    state_path = _ip08_checkpoint(data_root, section, key, previous)
    original_state = json.loads(state_path.read_text(encoding="utf-8"))
    code, report = _ip08_run(inputs, data_root, force_reextract=force)
    skip = skip_without_force and not force
    assert code == 0
    assert report["mappingVersion"] == 2
    assert report["edinet"] == {"documentsTotal": 1, "documentsSkipped": int(skip),
        "documentsProcessed": int(not skip), "documentsAccepted": int(not skip), "documentsRejected": 0}
    state = json.loads(state_path.read_text(encoding="utf-8"))
    if skip:
        assert report["importResult"] is None
        assert state == original_state
        assert not (fundamentals_store.get_store_dir(data_root) / f"{symbol}.facts.parquet").exists()
    else:
        assert report["importResult"]["summary"]["rowsAdded"] == 1
        _ip08_assert_rows(data_root, symbol, expected)
        assert state[section][key] == {"symbol": symbol, "mappingVersion": 2,
            "filedDate": "2026-06-25", "updatedAt": report["completedAt"]}


@pytest.mark.parametrize("force", [False, True])
@pytest.mark.parametrize("version", [1, 2, 3], ids=["lower", "equal", "higher"])
@pytest.mark.parametrize("changed", ["none", "size", "mtime", "both"])
def test_ip08_edgar_version_and_actual_file_stat_truth_table(tmp_path, force, version, changed):
    inputs, source_path, section, key, symbol, _, expected = _ip08_source(tmp_path, "EDGAR")
    original_stat = source_path.stat()
    previous = {"mappingVersion": version, "sizeBytes": original_stat.st_size,
                "mtimeNs": original_stat.st_mtime_ns, "symbol": symbol}
    data_root = tmp_path / "data"
    state_path = _ip08_checkpoint(data_root, section, key, previous)
    if changed in ("size", "both"):
        source_path.write_bytes(source_path.read_bytes() + b"\n")
    # Explicit ns timestamps avoid filesystem-clock resolution/sleep assumptions.
    new_mtime = original_stat.st_mtime_ns + (2_000_000_000 if changed in ("mtime", "both") else 0)
    os.utime(source_path, ns=(original_stat.st_atime_ns, new_mtime))
    stat = source_path.stat()
    assert (stat.st_size != original_stat.st_size) == (changed in ("size", "both"))
    assert (stat.st_mtime_ns != original_stat.st_mtime_ns) == (changed in ("mtime", "both"))
    code, report = _ip08_run(inputs, data_root, force_reextract=force)
    skip = version == 2 and changed == "none" and not force
    assert code == 0
    assert report["edgar"] == {"filesTotal": 1, "filesSkipped": int(skip),
        "filesProcessed": int(not skip), "documentsAccepted": int(not skip), "documentsRejected": 0}
    checkpoint = json.loads(state_path.read_text(encoding="utf-8"))[section][key]
    if skip:
        assert report["importResult"] is None
        assert checkpoint == previous
        assert not (fundamentals_store.get_store_dir(data_root) / f"{symbol}.facts.parquet").exists()
    else:
        assert report["importResult"]["summary"]["rowsAdded"] == 2
        _ip08_assert_rows(data_root, symbol, expected)
        assert checkpoint == {"symbol": symbol, "cik": 320193, "mappingVersion": 2,
            "sizeBytes": stat.st_size, "mtimeNs": stat.st_mtime_ns, "updatedAt": report["completedAt"]}


@pytest.mark.parametrize("force", [False, True])
@pytest.mark.parametrize("case,skip_without_force", [
    ("missing", False), ("null", False), ("list", False), ("empty", False),
    ("no-version", False), ("null-version", False), ("string-version", False),
    ("bool-true", False), ("bool-false", False), ("float-equal", True),
    ("no-size", False), ("no-mtime", False),
])
def test_ip08_edgar_checkpoint_python_equality_is_not_edinet_type_check(tmp_path, force, case, skip_without_force):
    inputs, source_path, section, key, symbol, _, expected = _ip08_source(tmp_path, "EDGAR")
    stat = source_path.stat()
    previous = {"mappingVersion": 2, "sizeBytes": stat.st_size, "mtimeNs": stat.st_mtime_ns}
    if case in ("missing", "null", "list", "empty"):
        previous = {"missing": "missing", "null": None, "list": [], "empty": {}}[case]
    elif case in ("no-version", "no-size", "no-mtime"):
        previous.pop({"no-version": "mappingVersion", "no-size": "sizeBytes", "no-mtime": "mtimeNs"}[case])
    else:
        previous["mappingVersion"] = {"null-version": None, "string-version": "2",
            "bool-true": True, "bool-false": False, "float-equal": 2.0}[case]
    data_root = tmp_path / "data"
    state_path = _ip08_checkpoint(data_root, section, key, previous)
    code, report = _ip08_run(inputs, data_root, force_reextract=force)
    skip = skip_without_force and not force
    assert code == 0
    assert report["mappingVersion"] == 2  # True != current 2; this is not a new accepted-input policy.
    assert report["edgar"]["filesSkipped"] == int(skip)
    assert report["edgar"]["filesProcessed"] == int(not skip)
    checkpoint = json.loads(state_path.read_text(encoding="utf-8"))[section][key]
    if skip:
        assert report["importResult"] is None
        assert checkpoint == previous
        assert type(checkpoint["mappingVersion"]) is float
    else:
        _ip08_assert_rows(data_root, symbol, expected)
        assert type(checkpoint["mappingVersion"]) is int
        assert checkpoint["mappingVersion"] == 2


@pytest.mark.parametrize("source", ["EDINET", "EDGAR"])
@pytest.mark.parametrize("force", [False, True])
def test_ip08_ticker_filter_precedes_skip_and_bad_source_read(tmp_path, source, force):
    inputs, source_path, section, key, symbol, _, _ = _ip08_source(tmp_path, source)
    source_path.write_bytes(b"INVALID SOURCE MUST NOT BE READ")
    stat = source_path.stat()
    previous = {"symbol": symbol, "mappingVersion": 2,
                "sizeBytes": stat.st_size, "mtimeNs": stat.st_mtime_ns}
    data_root = tmp_path / "data"
    state_path = _ip08_checkpoint(data_root, section, key, previous)
    original_state = json.loads(state_path.read_text(encoding="utf-8"))
    code, report = _ip08_run(inputs, data_root, force_reextract=force, tickers=["MSFT"])
    assert code == 0
    assert all(value == 0 for value in report[source.lower()].values())
    assert report["importResult"] is None
    assert json.loads(state_path.read_text(encoding="utf-8")) == original_state
    assert not list(fundamentals_store.get_store_dir(data_root).glob("*.facts.parquet"))


@pytest.mark.parametrize("source", ["EDINET", "EDGAR"])
@pytest.mark.parametrize("force", [False, True])
def test_ip08_downgrade_reextraction_append_and_effective_highest_version(tmp_path, source, force):
    inputs, source_path, section, key, symbol, doc_id, expected = _ip08_source(tmp_path, source)
    data_root = tmp_path / "data"
    higher = _path_a_fact(mappingVersion=3, symbol=symbol, docId=doc_id,
        periodEnd="2026-03-31" if source == "EDINET" else "2025-12-31",
        splitBasisDate="2026-03-31" if source == "EDINET" else "2025-12-31",
        filedDate="2026-06-25" if source == "EDINET" else "2026-02-20",
        value="9000.7500", source=source, standard="IFRS" if source == "EDINET" else "USGAAP",
        unit="JPY" if source == "EDINET" else "USD", form="120" if source == "EDINET" else "10-K")
    seed = tmp_path / "seed_v3.jsonl"
    seed.write_text(json.dumps(higher) + "\n", encoding="utf-8")
    seed_code, seed_report = import_fundamentals.run_import([seed], data_root=data_root, emit_progress=False)
    assert seed_code == 0 and seed_report["summary"]["rowsAdded"] == 1
    stat = source_path.stat()
    previous = {"symbol": symbol, "mappingVersion": 3, "sizeBytes": stat.st_size, "mtimeNs": stat.st_mtime_ns}
    state_path = _ip08_checkpoint(data_root, section, key, previous)
    code, report = _ip08_run(inputs, data_root, force_reextract=force)
    reextracted = source == "EDGAR" or force
    assert code == 0
    count_key = "documentsProcessed" if source == "EDINET" else "filesProcessed"
    assert report[source.lower()][count_key] == int(reextracted)
    rows = fundamentals_store.read_symbol_facts(
        fundamentals_store.resolve_symbol_facts_path(fundamentals_store.get_store_dir(data_root), symbol))
    expected_rows = [("TotalAssets", 3, Decimal("9000.7500"))]
    if reextracted:
        expected_rows += [(item, 2, value) for item, value in expected.items()]
        assert report["importResult"]["summary"]["rowsAdded"] == len(expected)
    else:
        assert report["importResult"] is None
    actual_rows = [(r.item, r.mapping_version, r.value) for r in rows]
    assert sorted(actual_rows) == sorted(expected_rows)
    effective = import_fundamentals._select_effective_rows(rows)
    actual_effective = [(r.item, r.mapping_version, r.value) for r in effective]
    assert actual_effective == [("TotalAssets", 3, Decimal("9000.7500"))]
    checkpoint = json.loads(state_path.read_text(encoding="utf-8"))[section][key]
    assert checkpoint["mappingVersion"] == (2 if reextracted else 3)
    print("IP08_ROLLBACK_EXACT " + json.dumps({"source": source, "force": force,
        "stored_expected": sorted(expected_rows), "stored_actual": sorted(actual_rows),
        "effective_expected": [("TotalAssets", 3, "9000.7500")], "effective_actual": actual_effective,
        "checkpoint": checkpoint, "tolerance": 0}, default=str))
    # Force again: extraction is not a replacement; same lower-version rows deduplicate.
    code2, report2 = _ip08_run(inputs, data_root, force_reextract=True)
    assert code2 == 0
    assert report2["importResult"]["summary"]["rowsAdded"] == (0 if reextracted else len(expected))
    assert report2["importResult"]["summary"]["rowsSkipped"] == (len(expected) if reextracted else 0)


@pytest.mark.parametrize("source", ["EDINET", "EDGAR"])
@pytest.mark.parametrize("failure", ["corrupt-source", "rejected-document", "import-conflict"])
@pytest.mark.parametrize("dry_run", [False, True])
def test_ip08_failed_or_rejected_work_does_not_advance_checkpoint(tmp_path, source, failure, dry_run):
    inputs, source_path, section, key, symbol, _, _ = _ip08_source(tmp_path, source)
    data_root = tmp_path / "data"
    code, report = _ip08_run(inputs, data_root)
    assert code == 0
    state_path = fundamentals_store.get_state_dir(data_root) / sync_fundamentals_pipeline.STATE_FILE_NAME
    before_state = state_path.read_bytes()
    store_path = fundamentals_store.resolve_symbol_facts_path(fundamentals_store.get_store_dir(data_root), symbol)
    before_store = store_path.read_bytes()
    if failure == "corrupt-source":
        source_path.write_bytes(b"NOT A ZIP OR JSON")
    elif source == "EDINET":
        if failure == "rejected-document":
            _write_manifest(inputs["edinet_manifest"], [_manifest_entry(path="raw/ip08.zip", docId="IP08_DOC", ordinanceCode="999")])
        else:
            _make_edinet_csv_zip(source_path, [
                ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
                ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "1001.1250")])
    else:
        payload = json.loads(source_path.read_text(encoding="utf-8"))
        if failure == "rejected-document":
            payload.pop("facts")
        else:
            payload["facts"]["us-gaap"]["Assets"]["units"]["USD"][0]["val"] = 5001.125
        source_path.write_text(json.dumps(payload), encoding="utf-8")
    before = _ip08_inventory(tmp_path)
    code, report = _ip08_run(inputs, data_root, force_reextract=True, dry_run=dry_run)
    assert code == 1 and report["status"] == "partial_failure"
    assert state_path.read_bytes() == before_state
    assert store_path.read_bytes() == before_store
    if failure == "import-conflict":
        assert report[source.lower()]["documentsAccepted"] == 1
        assert report["importResult"]["summary"]["rowsAdded"] == 0
        assert report["importResult"]["summary"]["symbolsRejected"] == 1
        assert any(e.get("code") == "Conflict" for e in report["errors"])
    else:
        assert report[source.lower()]["documentsRejected"] == 1
        assert report["importResult"] is None
    if dry_run:
        assert _ip08_inventory(tmp_path) == before


@pytest.mark.parametrize("source", ["EDINET", "EDGAR"])
@pytest.mark.parametrize("existing", [False, True])
@pytest.mark.parametrize("force", [False, True])
def test_ip08_valid_dry_run_preserves_input_store_state_bytes_and_inventory(tmp_path, source, existing, force):
    inputs, _, _, _, symbol, _, expected = _ip08_source(tmp_path, source)
    data_root = tmp_path / "data"
    if existing:
        code, _ = _ip08_run(inputs, data_root)
        assert code == 0
    before = _ip08_inventory(tmp_path)
    code, report = _ip08_run(inputs, data_root, force_reextract=force, dry_run=True)
    assert code == 0 and report["dryRun"] is True
    assert _ip08_inventory(tmp_path) == before
    if not existing:
        assert report["importResult"]["summary"]["rowsAdded"] == len(expected)
        assert not data_root.exists()
    elif force:
        assert report["importResult"]["summary"]["rowsAdded"] == 0
        assert report["importResult"]["summary"]["rowsSkipped"] == len(expected)
        _ip08_assert_rows(data_root, symbol, expected)
    else:
        assert report["importResult"] is None


@pytest.mark.parametrize("previous,skip", [(1, True), (True, False), (False, False), (1.0, False)])
@pytest.mark.parametrize("force", [False, True])
def test_ip08_edinet_bool_exclusion_at_legacy_version_one(tmp_path, previous, skip, force):
    # Explicit helper argument, not a production catalog edit. At current 2, True >= 2
    # is already false, so only this legacy boundary detects removal of the bool guard.
    manifest = _write_manifest(tmp_path / "manifest.jsonl", [_manifest_entry()])
    delta = tmp_path / "delta.jsonl"
    before = manifest.read_bytes()
    actual = sync_fundamentals_pipeline._prepare_edinet_delta_manifest(
        manifest, delta, {"S100TEST": {"mappingVersion": previous}}, 1, None, force)
    expected_skip = skip and not force
    assert actual == (1, int(expected_skip), int(not expected_skip), not expected_skip)
    assert delta.exists() == (not expected_skip)
    assert manifest.read_bytes() == before


@pytest.mark.parametrize("force", [False, True])
@pytest.mark.parametrize("changed", ["path", "bytes", "mtime"])
def test_ip08_edinet_document_identity_does_not_compare_zip_path_or_stats(tmp_path, force, changed):
    inputs, source_path, section, key, symbol, _, expected = _ip08_source(tmp_path, "EDINET")
    data_root = tmp_path / "data"
    _ip08_checkpoint(data_root, section, key, {"mappingVersion": 2})
    if changed == "path":
        moved = source_path.with_name("other.zip")
        moved.write_bytes(source_path.read_bytes())
        _write_manifest(inputs["edinet_manifest"], [_manifest_entry(path="raw/other.zip", docId=key)])
    elif changed == "bytes":
        _make_edinet_csv_zip(source_path, [
            ("jpdei_cor:AccountingStandardsDEI", "FilingDateInstant", "－", "IFRS"),
            ("jpigp_cor:AssetsIFRS", "CurrentYearInstant", "JPY", "1001.1250")])
        expected = {"TotalAssets": Decimal("1001.1250")}
    else:
        stat = source_path.stat()
        os.utime(source_path, ns=(stat.st_atime_ns, stat.st_mtime_ns + 2_000_000_000))
    code, report = _ip08_run(inputs, data_root, force_reextract=force)
    assert code == 0
    assert report["edinet"]["documentsSkipped"] == int(not force)
    assert report["edinet"]["documentsProcessed"] == int(force)
    if force:
        _ip08_assert_rows(data_root, symbol, expected)
    else:
        assert report["importResult"] is None
        assert not (fundamentals_store.get_store_dir(data_root) / f"{symbol}.facts.parquet").exists()


def test_ip08_assertions_are_active():
    assert sys.flags.optimize == 0
    assert __debug__
