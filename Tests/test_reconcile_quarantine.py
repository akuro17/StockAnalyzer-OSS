"""Isolated, real Parquet fixtures for the per-root quarantine workflow."""

import hashlib
import json
import os
from datetime import date
from pathlib import Path
import sys

import polars as pl
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "StockAnalyzer.Python"))
import reconcile_quarantine as cli

A = "4307-T"
B = "4838-T"
BAD = (date(2003, 3, 27), 1475, 450, 440, 440, 40000)
CLEAN = (date(2022, 5, 17), 2622, 2643, 2601, 2601, 0)
FOUR = [
    (date(2009, 7, 31), 636, 643, 631, 646, 1176846),
    (date(2009, 12, 30), 512, 514, 505, 504, 1422960),
    (date(2010, 2, 17), 545, 548, 537, 549, 1131834),
    (date(2011, 9, 13), 468, 469, 461, 470, 1030194),
]
FIVE = [
    BAD,
    (date(2003, 3, 28), 1710, 450, 440, 450, 40000),
    (date(2003, 3, 31), 940, 447.5, 442.5, 442.5, 2800),
    (date(2003, 4, 1), 750, 425, 425, 425, 400),
    (date(2003, 8, 15), 1085, 1085, 1085, 1095, 17600),
]


@pytest.fixture
def daily(tmp_path):
    path = tmp_path / "host" / "Daily"
    path.mkdir(parents=True)
    return path


def write(daily, key, rows):
    path = daily / (key + ".parquet")
    pl.DataFrame(rows, schema=cli.diagnostics.EXPECTED_DAILY_DTYPES, orient="row").write_parquet(path)
    return path


def manifest(daily):
    return Path(cli.quarantine.manifest_path(daily))


def stored(daily, key):
    return cli.audit.inspect_daily_file_for_quarantine(key, daily / (key + ".parquet"))


def snapshot(root):
    return {str(p.relative_to(root)): (p.stat().st_mtime_ns, hashlib.sha256(p.read_bytes()).hexdigest() if p.is_file() else None)
            for p in root.rglob("*")}


@pytest.fixture
def plan(tmp_path, monkeypatch, capsys):
    def forbidden(*args, **kwargs):
        pytest.fail("Unexpected mutation during plan")

    def invoke(folder, expected="Planned", *args):
        before = snapshot(tmp_path)
        with monkeypatch.context() as patch:
            for module, names in [
                (cli.quarantine, ("save_manifest", "reconcile_symbol")),
                (os, ("remove", "unlink", "rename", "replace", "mkdir")),
                (Path, ("write_text", "write_bytes", "touch")),
                (pl.DataFrame, ("write_parquet",)),
            ]:
                for name in names:
                    patch.setattr(module, name, forbidden)
            code = cli.main(["--daily-dir", str(folder), *args])
        assert before == snapshot(tmp_path)
        result = json.loads(capsys.readouterr().out)
        assert result["status"] == expected, result
        assert code == {"Blocked": 2, "Cancelled": 130}.get(expected, 0)
        return result
    return invoke


def test_independent_roots_37_9_1(daily, tmp_path, plan):
    other = tmp_path / "peer" / "Daily"
    other.mkdir(parents=True)
    names = [A, B] + [f"S{i:02}" for i in range(37)]
    for key in names:
        path = write(daily, key, FOUR if key == A else FIVE if key == B else [BAD])
        os.link(path, other / path.name)
    original = {s: stored(daily, s) for s in (A, B)}
    cli.quarantine.save_manifest(manifest(daily), original)
    peer = {s: stored(other, s) for s in names[2:31]}
    peer[A] = dict(original[A], dailyLastWriteTimeUtcTicks=0)
    cli.quarantine.save_manifest(manifest(other), peer)

    first = plan(daily)
    second = plan(other)
    assert first == plan(daily)
    assert first["planSha256"] != second["planSha256"]
    assert first["add"] == names[2:] and first["match"] == [A, B]
    assert second["add"] == [B] + names[31:] and second["stale"] == [A]
    for report in (first, second):
        assert report["scannedCount"] == report["anomalousCount"] == 39
        assert report["breakerState"] == "trip"
        assert report["projectedOwnedBytes"] == "unknown"
        assert report["remove"] == report["conflict"] == []
    assert cli.make_plan(daily).entries[A] == original[A]
    assert cli.make_plan(other).entries[B]["invalidBarCount"] == 5


def test_digest_binds_clean_files_manifest_and_logical_host(daily, tmp_path, plan):
    write(daily, B, FIVE)
    source = write(daily, "CLEAN", [CLEAN])
    before = plan(daily)
    assert before["manifestSha256"] == "Absent"
    times = source.stat()
    write(daily, "CLEAN", [(*CLEAN[:-1], 1)])
    os.utime(source, ns=(times.st_atime_ns, times.st_mtime_ns))
    after = plan(daily)
    assert after["planSha256"] != before["planSha256"]
    peer = tmp_path / "peer" / "Daily"
    peer.mkdir(parents=True)
    for path in daily.iterdir():
        os.link(path, peer / path.name)
    assert plan(peer)["planSha256"] != after["planSha256"]
    cli.quarantine.save_manifest(manifest(daily), {})
    assert plan(daily)["planSha256"] != after["planSha256"]


def test_conflict_and_remove_block_entire_root(daily, plan):
    write(daily, B, FIVE)
    write(daily, A, FOUR)
    entry = stored(daily, B)
    cli.quarantine.save_manifest(manifest(daily), {
        B: dict(entry, invalidBarCount=1), "OLD": dict(entry, symbol="OLD")})
    result = plan(daily, "Blocked")
    assert result["remove"] == ["OLD"] and result["conflict"] == [B]
    assert result["add"] == [A]


def test_match_ignores_order_and_preserves_original(daily, plan):
    write(daily, B, FIVE)
    entry = stored(daily, B)
    entry["reasonCodes"].reverse()
    entry["detectedAtUtc"] = "2020-01-01T00:00:00Z"
    cli.quarantine.save_manifest(manifest(daily), {B: entry})
    assert plan(daily, "NoOp")["match"] == [B]
    assert cli.make_plan(daily).entries == {B: entry}


def test_signed_futures_currency_and_zero_volume(daily, plan):
    for symbol in ("CL=F", "EURUSD=X"):
        write(daily, symbol, [(CLEAN[0], -1, 0, -3, -2, 0)])
    write(daily, "ZERO", [CLEAN])
    assert plan(daily)["add"] == ["EURUSD=X"]


@pytest.mark.parametrize("rows", [
    [], [BAD, BAD], [CLEAN, BAD], [(BAD[0], 1, 1, 1, None, 0)],
    [(BAD[0], 1, 1, 1, float("inf"), 0)],
])
def test_invalid_daily(daily, rows, plan):
    write(daily, B, rows)
    plan(daily, "Blocked")


@pytest.mark.parametrize("case", ["empty", "missing", "nonordinary", "alias", "malformed", "unreadable", "multiple"])
def test_invalid_inventory(daily, case, plan):
    if case == "missing":
        daily.rmdir()
    elif case == "nonordinary":
        (daily / "folder.parquet").mkdir()
    elif case == "alias":
        for key in ("BRK.B", "BRK-B"):
            write(daily, key, [BAD])
    elif case == "malformed":
        pl.DataFrame({"date": [BAD[0]]}).write_parquet(daily / "BAD.parquet")
    elif case == "unreadable":
        (daily / "BAD.parquet").write_bytes(b"invalid")
    elif case == "multiple":
        write(daily, A, FOUR)
        return_value = plan(daily, "Blocked", "--daily-dir", str(daily))
        assert return_value["reason"] == "InvalidInput"
        return
    plan(daily, "Blocked")


@pytest.mark.parametrize("text", ['{', '{}', '{"schemaVersion":2,"entries":{}}',
                                  '{"schemaVersion":1,"entries":{},"entries":{}}'])
def test_corrupt_manifest(daily, text, plan):
    write(daily, A, FOUR)
    path = manifest(daily)
    path.parent.mkdir()
    path.write_text(text)
    plan(daily, "Blocked")


def test_ownership(daily, plan):
    write(daily, "USR-PRIVATE", [BAD])
    write(daily, B, FIVE)
    path = cli.guard.registry_path(daily)
    path.parent.mkdir()
    path.write_text(json.dumps({"schemaVersion": 1, "series": [{"symbol": B}]}))
    assert plan(daily, "Blocked")["protected"] == [B, "USR-PRIVATE"]
    path.write_text("{")
    plan(daily, "Blocked")


def test_manifest_link_and_cancel(daily, plan, monkeypatch):
    write(daily, B, FIVE)
    path = manifest(daily)
    cli.quarantine.save_manifest(path, {})
    detect = cli.diagnostics.redirected
    monkeypatch.setattr(cli.diagnostics, "redirected", lambda p: p == path or detect(p))
    plan(daily, "Blocked")
    monkeypatch.setattr(cli.diagnostics, "redirected", detect)

    def cancel(*args, **kwargs):
        raise KeyboardInterrupt

    monkeypatch.setattr(cli.audit, "audit_all_daily", cancel)
    plan(daily, "Cancelled")


def test_inventory_change_before_report(daily, plan, monkeypatch):
    write(daily, B, FIVE)
    read = cli.inventory
    calls = 0

    def changed(path):
        nonlocal calls
        result = read(path)
        calls += 1
        if calls == 2:
            result.pop(B)
        return result

    monkeypatch.setattr(cli, "inventory", changed)
    assert plan(daily, "Blocked")["reason"] == "SourceChanged"


class FixtureWindow:
    """Only for the private pytest tree. Never authorize a path outside that fixture."""

    def __init__(self, daily):
        self.daily = daily
        self.active = False
        self.writable = True
        self.excluded = True
        self.archive = True

    def exclusive(self, folder, path, digest):
        assert folder == self.daily and path == manifest(self.daily)
        assert len(digest) == 64 and not self.active
        return self

    def __enter__(self):
        self.active = True
        return self

    def __exit__(self, *args):
        self.active = False

    def storage_writable(self, root):
        return self.active and self.writable and root == self.daily.parent

    def immutable_archive(self, folder):
        return self.active and self.archive and folder == self.daily.parent.parent / "backups"

    def writers_excluded(self, logical_daily, physical_daily, path):
        return (self.active and self.excluded and logical_daily == self.daily
                and physical_daily == cli.physical_path(self.daily) and path == manifest(self.daily))


@pytest.fixture
def backups(tmp_path):
    folder = tmp_path / "backups"
    folder.mkdir()
    return folder


def apply_cli(daily, folder, digest, capsys, window=None, ack=False, code=2):
    args = ["--daily-dir", str(daily), "--apply", digest, "--backup-dir", str(folder)]
    if ack:
        args += ["--ack-trip", digest]
    rc = cli.main(args, maintenance=window)
    report = json.loads(capsys.readouterr().out)
    assert report["mode"] == "apply"
    assert rc == code, report
    if window:
        assert not window.active
    return report


@pytest.mark.parametrize("existing", [False, True])
def test_apply_preserves_original_and_noop(daily, backups, capsys, plan, existing):
    write(daily, A, FOUR)
    write(daily, B, FIVE)
    write(daily, "REFRESH", [BAD])
    protected = [daily]
    for name in ("Weekly", "Monthly", "Metadata"):
        folder = daily.parent / name
        folder.mkdir()
        write(folder, A, [CLEAN])
        protected.append(folder)
    keep = stored(daily, A)
    keep["detectedAtUtc"] = "2025-01-01T00:00:00Z"
    if existing:
        stale = dict(stored(daily, "REFRESH"), dailyFileSizeBytes=0)
        cli.quarantine.save_manifest(manifest(daily), {A: keep, "REFRESH": stale})
        original = manifest(daily).read_bytes()
    before = [snapshot(p) for p in protected]
    review = plan(daily)
    window = FixtureWindow(daily)
    done = apply_cli(daily, backups, review["planSha256"], capsys, window, code=0)
    assert done["status"] == "Applied"
    assert done["publishedSha256"] == hashlib.sha256(manifest(daily).read_bytes()).hexdigest()
    backup = backups / done["backupName"]
    assert done["backupSha256"] == hashlib.sha256(backup.read_bytes()).hexdigest()
    final = cli.quarantine.load_manifest(manifest(daily))
    assert set(final) == {A, B, "REFRESH"}
    assert final[B]["invalidBarCount"] == 5
    if existing:
        assert backup.read_bytes() == original
        assert final[A] == keep
    else:
        assert json.loads(backup.read_bytes())["original"] == "Absent"
    assert before == [snapshot(p) for p in protected]
    no_op = plan(daily, "NoOp")
    assert no_op["match"] == sorted(final)
    state = snapshot(daily.parent.parent)
    assert apply_cli(daily, backups, no_op["planSha256"], capsys, window, code=0)["status"] == "NoOp"
    assert snapshot(daily.parent.parent) == state


@pytest.mark.parametrize("scenario,reason", [
    ("standalone", "ExclusionUnverified"), ("busy", "ExclusionUnverified"),
    ("read-only", "ReadOnlyStorage"), ("changed", "PlanMismatch"),
    ("bad-backup", "BackupInsideData"), ("conflict", "ReviewRequired"),
    ("unprotected-backup", "UnverifiedArchive"),
    ("trip", "TripAcknowledgementRequired"),
])
def test_write_refused_without_mutation(daily, backups, capsys, plan, monkeypatch, scenario, reason):
    write(daily, A, FOUR)
    if scenario == "conflict":
        cli.quarantine.save_manifest(manifest(daily), {A: dict(stored(daily, A), invalidBarCount=1)})
    if scenario == "trip":
        for n in range(19):
            write(daily, f"S{n}", [BAD])
    review = plan(daily, "Blocked" if scenario == "conflict" else "Planned")
    if scenario == "changed":
        write(daily, B, FIVE)
    window = FixtureWindow(daily) if scenario != "standalone" else None
    if window:
        window.excluded = scenario != "busy"
        window.writable = scenario != "read-only"
        window.archive = scenario != "unprotected-backup"
    before = snapshot(daily.parent.parent)

    def forbidden(*args):
        pytest.fail("Refusal reached a write")

    monkeypatch.setattr(cli, "preserve", forbidden)
    monkeypatch.setattr(cli.quarantine, "save_manifest", forbidden)
    result = apply_cli(daily, daily if scenario == "bad-backup" else backups, review["planSha256"], capsys, window)
    assert result["status"] == "Blocked" and result["reason"] == reason
    assert before == snapshot(daily.parent.parent)


def test_trip_bound_to_review_and_only_one_root(daily, backups, capsys, plan, tmp_path):
    other = tmp_path / "peer" / "Daily"
    other.mkdir(parents=True)
    for n in range(20):
        path = write(daily, f"S{n}", [BAD])
        os.link(path, other / path.name)
    review = plan(daily)
    digest = review["planSha256"]
    assert review["breakerState"] == "trip"
    assert apply_cli(other, backups, digest, capsys, FixtureWindow(other), ack=True)["reason"] == "PlanMismatch"
    assert apply_cli(daily, backups, digest, capsys, FixtureWindow(daily), ack=True, code=0)["status"] == "Applied"
    assert not manifest(other).exists()
    assert plan(other)["add"] == review["add"]


@pytest.mark.parametrize("stage,code,status", [
    ("backup", 2, "Blocked"), ("cancel", 130, "Cancelled"), ("changed", 2, "Blocked"),
    ("replace", 3, "Unverified"), ("verification", 3, "Unverified"),
])
def test_failure_boundaries(daily, backups, capsys, plan, monkeypatch, stage, code, status):
    write(daily, A, FOUR)
    cli.quarantine.save_manifest(manifest(daily), {})
    original = manifest(daily).read_bytes()
    digest = plan(daily)["planSha256"]
    window = FixtureWindow(daily)
    save_backup = cli.preserve

    def prepare(*args):
        if stage == "backup":
            raise PermissionError
        if stage == "cancel":
            raise KeyboardInterrupt
        result = save_backup(*args)
        if stage == "changed":
            write(daily, B, FIVE)
        return result

    def fail(*args):
        raise OSError

    monkeypatch.setattr(cli, "preserve", prepare)
    if stage == "replace":
        monkeypatch.setattr(os, "replace", fail)
    if stage == "verification":
        monkeypatch.setattr(cli, "verify_publication", fail)
    result = apply_cli(daily, backups, digest, capsys, window, code=code)
    assert result["status"] == status
    if stage == "verification":
        assert A in cli.quarantine.load_manifest(manifest(daily))
    else:
        assert manifest(daily).read_bytes() == original
    if stage in ("replace", "verification", "changed"):
        assert (backups / result["backupName"]).read_bytes() == original
    assert not list(manifest(daily).parent.glob("*.tmp"))


def test_unexpected_sibling_change_after_swap_requires_review(daily, backups, capsys, plan, monkeypatch):
    write(daily, A, FOUR)
    weekly = daily.parent / "Weekly"
    weekly.mkdir()
    write(weekly, A, [CLEAN])
    digest = plan(daily)["planSha256"]
    real = cli.protected_files
    calls = 0

    def concurrent_change(root):
        nonlocal calls
        result = real(root)
        calls += 1
        if calls == 2:
            result["Weekly"] = None
        return result

    monkeypatch.setattr(cli, "protected_files", concurrent_change)
    result = apply_cli(daily, backups, digest, capsys, FixtureWindow(daily), code=3)
    assert result["status"] == "Unverified"
    assert (backups / result["backupName"]).exists()
    assert A in cli.quarantine.load_manifest(manifest(daily))


def test_lost_exclusion_before_swap(daily, backups, capsys, plan, monkeypatch):
    write(daily, A, FOUR)
    digest = plan(daily)["planSha256"]
    window = FixtureWindow(daily)
    preserve = cli.preserve

    def lose_lease(*args):
        saved = preserve(*args)
        window.excluded = False
        return saved

    monkeypatch.setattr(cli, "preserve", lose_lease)
    result = apply_cli(daily, backups, digest, capsys, window)
    assert result["reason"] == "ExclusionUnverified"
    assert not manifest(daily).exists()
    assert (backups / result["backupName"]).exists()
