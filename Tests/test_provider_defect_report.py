"""Offline daily evidence tests. Fixtures are generated here, never copied from a live root."""

import csv
import hashlib
import json
import os
from datetime import date
from pathlib import Path
import sys

import polars as pl
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "StockAnalyzer.Python"))
import provider_defect_report as cli
import update_daily

SYMBOL = "9531-T"
DAY = date(2022, 5, 17)
BAD = (DAY, 2622, 2643, 2601, 2599, 1354000)
GOOD = (DAY, 2622, 2643, 2601, 2601, 0)
CHECK = "2026-12-30"
FOUR = [
    (date(2009, 7, 31), 636, 643, 631, 646, 1176846),
    (date(2009, 12, 30), 512, 514, 505, 504, 1422960),
    (date(2010, 2, 17), 545, 548, 537, 549, 1131834),
    (date(2011, 9, 13), 468, 469, 461, 470, 1030194),
]


def write(path, rows):
    pl.DataFrame(rows, schema=cli.EXPECTED_DAILY_DTYPES, orient="row").write_parquet(path)
    return path


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def capture(tmp_path, rows=(BAD,), fresh=None, symbol=SYMBOL, **overrides):
    daily = tmp_path / "one" / "Daily"
    daily.mkdir(parents=True)
    folder = tmp_path / "evidence"
    folder.mkdir()
    stored = write(daily / (symbol + ".parquet"), rows)
    fresh = rows if fresh is None else fresh
    write(folder / stored.name, fresh)
    summary = dict(symbol=symbol, check_date=CHECK, stored_rows=len(rows), stored_invalid=len(rows),
                   vendor_rows=len(fresh), vendor_invalid=len(fresh), same_invalid=len(rows), missing_dates=0,
                   admitted=False, error="", backup_rows=0, same_in_backup=0, original_sha256=digest(stored))
    summary.update(overrides)
    with (folder / "symbols.csv").open("w", newline="", encoding="utf8") as stream:
        writer = csv.DictWriter(stream, fieldnames=list(summary))
        writer.writeheader()
        writer.writerow(summary)
    with (folder / "violations.csv").open("w", newline="", encoding="utf8") as stream:
        writer = csv.DictWriter(stream, fieldnames=[*reversed(cli.DETAIL), "extra"])
        writer.writeheader()
        for day, _, high, _, close, _ in rows:
            writer.writerow(dict(symbol=symbol, date=day, check_date=CHECK,
                                 violation="HighBelowClose" if close > high else "LowAboveClose"))
    return daily, folder


def manifest(daily, symbol=SYMBOL, **changes):
    entry = cli.audit.inspect_daily_file_for_quarantine(symbol, daily / (symbol + ".parquet"))
    entry.update(changes)
    path = Path(cli.quarantine.manifest_path(daily))
    path.parent.mkdir(exist_ok=True)
    cli.quarantine.save_manifest(path, {symbol: entry})
    return path


def state(root):
    return {str(p.relative_to(root)): (p.stat().st_mtime_ns, digest(p) if p.is_file() else None)
            for p in root.rglob("*")}


@pytest.fixture
def check(tmp_path, capsys, monkeypatch):
    def forbidden(*args, **kwargs):
        pytest.fail("Mutating or network call during offline report")

    def invoke(daily, folder, expected, *args):
        before = state(tmp_path)
        with monkeypatch.context() as patch:
            for owner, methods in [
                (cli.quarantine, ("save_manifest", "reconcile_symbol")),
                (update_daily, ("fetch_vendor_frame", "publish_ticker", "StockDataProvider")),
                (os, ("replace", "remove", "unlink", "rename", "mkdir")),
                (pl.DataFrame, ("write_parquet", "write_csv")),
                (Path, ("write_bytes", "write_text", "touch")),
            ]:
                for method in methods:
                    patch.setattr(owner, method, forbidden)
            code = cli.main(["--daily-dir", str(daily), "--evidence-dir", str(folder), *args])
        assert before == state(tmp_path)
        out = capsys.readouterr().out
        assert str(tmp_path).replace("\\", "\\\\") not in out
        result = json.loads(out)
        assert code == expected, result
        assert result["complete"] is (code in (0, 1))
        assert result["schemaVersion"] == 1
        return result
    return invoke


def test_shared_bars_independent_manifests_and_stable_order(tmp_path, check):
    daily, folder = capture(tmp_path)
    second = tmp_path / "two" / "Daily"
    second.mkdir(parents=True)
    for p in daily.iterdir():
        os.link(p, second / p.name)
    manifest(daily)
    report = check(daily, folder, 1, "--daily-dir", str(second))
    assert report == check(daily, folder, 1, "--daily-dir", str(second))
    assert [r["rootIndex"] for r in report["roots"]] == [0, 1]
    items = [r["symbols"][0] for r in report["roots"]]
    assert [s["manifestState"] for s in items] == ["Match", "Missing"]
    for s in items:
        assert s["findings"] == [dict(date=DAY.isoformat(), reasons=["LowAboveClose"], comparison="Reproduced")]
        assert s["checkDate"] == CHECK and s["missingDateCount"] == 0


def test_4307_four_dates(tmp_path, check):
    daily, folder = capture(tmp_path, FOUR, symbol="4307-T")
    item = check(daily, folder, 1)["roots"][0]["symbols"][0]
    assert [v["date"] for v in item["findings"]] == [r[0].isoformat() for r in FOUR]
    assert [v["reasons"][0] for v in item["findings"]] == [
        "HighBelowClose", "LowAboveClose", "HighBelowClose", "HighBelowClose"]
    assert all(v["comparison"] == "Reproduced" for v in item["findings"])


@pytest.mark.parametrize("fresh,count,missing,label", [
    ([(DAY, 2622, 2643, 2601, 2598, BAD[-1])], 1, 0, "ChangedInvalid"),
    ([GOOD], 0, 0, "ChangedValid"),
    ([FOUR[0]], 1, 1, "MissingDate"),
])
def test_date_and_value_comparison(tmp_path, check, fresh, count, missing, label):
    daily, folder = capture(tmp_path, fresh=fresh, same_invalid=0, vendor_invalid=count, missing_dates=missing)
    item = check(daily, folder, 1)["roots"][0]["symbols"][0]
    assert item["findings"][0]["comparison"] == label
    assert item["missingDateCount"] == missing
    assert item["additionalInvalidDates"] == (["2009-07-31"] if missing else [])


@pytest.mark.parametrize("updates,code", [
    ({"error": "timeout", "vendor_rows": ""}, "MissingEvidence"),
    ({"original_sha256": "0" * 64}, "SourceChanged"),
    ({"same_invalid": 0}, "EvidenceConflict"),
    ({"stored_rows": 2}, "EvidenceConflict"),
])
def test_inconsistent_evidence_does_not_hide_coverage(tmp_path, check, updates, code):
    daily, folder = capture(tmp_path, **updates)
    manifest(daily)
    item = check(daily, folder, 2)["roots"][0]["symbols"][0]
    assert item["errors"] == [code] and item["manifestState"] == "Match"
    assert item["findings"][0]["comparison"] == "Unverified"
    assert item["missingDateCount"] is None


def test_manifest_states_and_corrupt_root_isolation(tmp_path, check):
    daily, folder = capture(tmp_path)
    manifest(daily, invalidBarCount=2)
    assert check(daily, folder, 1)["roots"][0]["symbols"][0]["manifestState"] == "Conflict"
    path = manifest(daily, dailyLastWriteTimeUtcTicks=0)
    assert check(daily, folder, 1)["roots"][0]["symbols"][0]["manifestState"] == "Stale"
    path.write_text("{", encoding="utf8")
    second = tmp_path / "two" / "Daily"
    second.mkdir(parents=True)
    os.link(daily / "9531-T.parquet", second / "9531-T.parquet")
    first, other = check(daily, folder, 2, "--daily-dir", str(second))["roots"]
    assert first["errors"] == ["ManifestCorrupt"]
    assert first["symbols"][0]["manifestState"] == "Unverifiable"
    assert first["symbols"][0]["findings"][0]["comparison"] == "Reproduced"
    assert other["symbols"][0]["manifestState"] == "Missing"


@pytest.mark.parametrize("case", ["duplicate-root", "duplicate-header", "duplicate-date", "unsafe", "negative", "bad-date"])
def test_invalid_inventory(tmp_path, check, case):
    daily, folder = capture(tmp_path)
    extra = []
    path = folder / "violations.csv"
    text = path.read_text()
    if case == "duplicate-root":
        extra = ["--daily-dir", str(daily)]
    elif case == "duplicate-header":
        text = text.replace("extra", "date")
    elif case == "duplicate-date":
        text += text.splitlines()[1] + "\n"
    elif case == "unsafe":
        text = text.replace(SYMBOL, "../OTHER")
    elif case == "negative":
        path = folder / "symbols.csv"
        text = path.read_text().replace(",1,", ",-1,", 1)
    else:
        text = text.replace(CHECK, "2026-02-30")
    path.write_text(text)
    assert check(daily, folder, 2, *extra)["errors"] == ["InvalidInput"]


def test_clean_protected_signed_future_and_invalid_currency(tmp_path, check):
    daily, folder = capture(tmp_path, [])
    (daily / (SYMBOL + ".parquet")).unlink()
    for file in folder.glob("*.csv"):
        file.write_text(file.read_text().splitlines()[0] + "\n")
    write(daily / "USER.parquet", [GOOD])
    signed = [(DAY, -2, 0, -3, -1, 0)]
    write(daily / "CL=F.parquet", signed)
    assert check(daily, folder, 0)["roots"][0]["symbols"] == []
    write(daily / "EURUSD=X.parquet", signed)
    write(daily / "AAA.parquet", [BAD])
    root = check(daily, folder, 2)["roots"][0]
    assert [s["symbol"] for s in root["symbols"]] == ["AAA", "EURUSD=X"]
    assert root["symbols"][1]["findings"][0]["reasons"] == ["NonPositivePrice"]
    assert root["symbols"][1]["errors"] == ["MissingEvidence"]


@pytest.mark.parametrize("rows,code", [
    ([], "Empty"), ([BAD, BAD], "NonMonotonic"), ([BAD, FOUR[0]], "NonMonotonic"),
    ([(DAY, 1, 2, 1, None, 0)], "ConversionFailed"),
    ([(DAY, 1, 2, 1, float("inf"), 0)], "ConversionFailed"),
])
def test_unusable_daily(tmp_path, check, rows, code):
    daily, folder = capture(tmp_path)
    write(daily / "9531-T.parquet", rows)
    item = check(daily, folder, 2)["roots"][0]["symbols"][0]
    assert item["storedState"] == "Unverifiable" and item["errors"] == [code]


def test_no_narrowing_or_malformed_candidate(tmp_path, check):
    daily, folder = capture(tmp_path)
    path = folder / "9531-T.parquet"
    pl.read_parquet(path).with_columns(pl.col("close").cast(pl.Float64)).write_parquet(path)
    assert check(daily, folder, 2)["roots"][0]["symbols"][0]["errors"] == ["ConversionFailed"]
    pl.DataFrame({"date": [DAY]}).write_parquet(path)
    assert check(daily, folder, 2)["roots"][0]["symbols"][0]["errors"] == ["Malformed"]


@pytest.mark.parametrize("target", ["stored", "fresh", "manifest"])
def test_snapshot_change(tmp_path, check, monkeypatch, target):
    daily, folder = capture(tmp_path)
    path = dict(stored=daily / "9531-T.parquet", fresh=folder / "9531-T.parquet", manifest=manifest(daily))[target]
    real = cli.snapshot
    seen = 0

    def changed(p):
        nonlocal seen
        value = real(p)
        if p == path:
            seen += 1
            if seen > 1:
                return value[0], "0" * 64
        return value

    monkeypatch.setattr(cli, "snapshot", changed)
    root = check(daily, folder, 2)["roots"][0]
    item = root["symbols"][0]
    assert "SourceChanged" in root["errors"] + item["errors"]
    if target == "manifest":
        assert item["manifestState"] == "Unverifiable"
    else:
        assert item["findings"][0]["comparison"] == "Unverified"


def test_cancel(tmp_path, check, monkeypatch):
    daily, folder = capture(tmp_path)

    def cancel(*args, **kwargs):
        raise KeyboardInterrupt

    monkeypatch.setattr(cli.audit, "audit_all_daily", cancel)
    assert check(daily, folder, 130)["errors"] == ["Cancelled"]


def test_no_files_and_manifest_only_symbol(tmp_path, check):
    daily, folder = capture(tmp_path)
    write(daily / "OTHER.parquet", [BAD])
    manifest(daily, "OTHER")
    for p in daily.iterdir():
        p.unlink()
    root = check(daily, folder, 2)["roots"][0]
    assert root["breakerState"] == "skipped"
    assert root["errors"] == ["EnumerationIncomplete"]
    assert [item["symbol"] for item in root["symbols"]] == [SYMBOL, "OTHER"]
    assert all(item["storedState"] == "Unverifiable" for item in root["symbols"])


def test_missing_or_redirected_candidate(tmp_path, check, monkeypatch):
    daily, folder = capture(tmp_path)
    path = folder / "9531-T.parquet"
    detect = cli.redirected
    monkeypatch.setattr(cli, "redirected", lambda p: p == path or detect(p))
    assert check(daily, folder, 2)["roots"][0]["symbols"][0]["errors"] == ["Unreadable"]
    monkeypatch.setattr(cli, "redirected", detect)
    path.unlink()
    assert check(daily, folder, 2)["roots"][0]["symbols"][0]["errors"] == ["MissingEvidence"]


def test_reason_conflict_and_invalid_date_coverage(tmp_path, check):
    daily, folder = capture(tmp_path)
    path = folder / "violations.csv"
    original = path.read_text()
    for text in (original.replace("LowAboveClose", "HighBelowClose"),
                 original.replace(DAY.isoformat(), "2022-05-18")):
        path.write_text(text)
        item = check(daily, folder, 2)["roots"][0]["symbols"][0]
        assert item["errors"] == ["EvidenceConflict"]
        assert item["findings"][0]["comparison"] == "Unverified"


def test_source_change_between_inventory_and_comparison(tmp_path, check, monkeypatch):
    daily, folder = capture(tmp_path)
    original = cli.audit.audit_all_daily

    def stale(*args, **kwargs):
        report = original(*args, **kwargs)
        report["entries"][0]["dailyFileSizeBytes"] += 1
        return report

    monkeypatch.setattr(cli.audit, "audit_all_daily", stale)
    item = check(daily, folder, 2)["roots"][0]["symbols"][0]
    assert item["storedState"] == "Unverifiable" and item["errors"] == ["SourceChanged"]
