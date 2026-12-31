"""Plan one logical Daily root, or reconcile it inside a trusted offline maintenance host.

Standalone: --daily-dir <Daily>
Hosted: main(argv, maintenance=host), with --apply <planSha256> --backup-dir <existing-dir>
and --ack-trip <planSha256> for a tripped plan. Never accept lock proof from argv or a file.
"""

import sys

if __name__ == "__main__":
    sys.dont_write_bytecode = True

import hashlib
import json
import os
import stat
from dataclasses import dataclass
from pathlib import Path
from typing import ContextManager, Protocol
from uuid import uuid4

import data_quality_audit as audit
import ohlc_quarantine as quarantine
import provider_defect_report as diagnostics
import user_series_guard as guard
from provider_defect_report import Problem
from symbol_validator import validate_and_canonicalize_ticker
from verify_data import resolve_daily_dir

ABSENT = "Absent"
CATEGORIES = ("add", "stale", "conflict", "remove", "match")
# Win32 GetDriveTypeW: exclude remote, unknown, missing and optical drives.
LOCAL_DRIVE_TYPES = {2, 3, 6}  # removable, fixed, RAM disk


def encode(value):
    return json.dumps(value, sort_keys=True, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")


def physical_path(path):
    try:
        return path.resolve(strict=True)
    except OSError as exc:
        # Some local Windows volumes expose file IDs but not GetFinalPathNameByHandle.
        if getattr(exc, "winerror", None) != 1:
            raise
        for part in (path, *path.parents):
            if part.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                raise Problem("UnresolvedRedirect") from None
        return path.absolute()


def local(path):
    """Reject network mounts and unknown filesystem types instead of assuming local storage."""
    if os.name == "nt":
        import ctypes
        for p in (path, physical_path(path)):
            if (not p.drive or p.drive.startswith("\\\\")
                    or ctypes.windll.kernel32.GetDriveTypeW(p.anchor) not in LOCAL_DRIVE_TYPES):
                raise Problem("NonlocalStorage")
    elif sys.platform == "linux":
        resolved = path.resolve(strict=True)
        mounts = []
        with open("/proc/self/mountinfo", encoding="utf-8") as stream:
            for line in stream:
                info, _, fs = line.partition(" - ")
                point = Path(info.split()[4].replace(r"\040", " "))
                if resolved.is_relative_to(point):
                    mounts.append((len(point.parts), fs.split()[0]))
        if not mounts or max(mounts)[1] not in {"ext2", "ext3", "ext4", "btrfs", "xfs", "tmpfs", "overlay", "zfs", "vfat", "ntfs3"}:
            raise Problem("NonlocalStorage")
    else:
        raise Problem("UnsupportedStorage")


def logical_daily(raw):
    path = diagnostics.directory(raw)
    if path.name.lower() != "daily":
        raise Problem("ExpectedDailyDirectory")
    daily = Path(resolve_daily_dir(str(path)))
    local(daily)
    local(daily.parent)
    return daily


def canonical(stem):
    key = validate_and_canonicalize_ticker(stem, auto_suffix_japanese_code=False)
    if key is None:
        raise Problem("InvalidSymbol")
    return key


def unique_object(pairs):
    obj = dict(pairs)
    if len(obj) != len(pairs):
        raise Problem("DuplicateKey")
    return obj


def optional_snapshot(path):
    if diagnostics.redirected(path.parent) or diagnostics.redirected(path):
        raise Problem("RedirectedFile")
    try:
        if path.stat().st_nlink != 1:
            raise Problem("LinkedFile")
        return diagnostics.snapshot(path)
    except FileNotFoundError:
        return None


def read_registry(daily):
    # The shared Python guard resolves Daily junctions. Also validate the logical host registry.
    physical = guard.registry_path(daily)
    logical = daily.parent / guard.REGISTRY_DIRECTORY / guard.REGISTRY_FILE_NAME
    ownership = {}
    for path in dict.fromkeys((logical, physical)):
        before = optional_snapshot(path)
        keys = set()
        if before:
            document = json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_object)
            if (not isinstance(document, dict) or type(document.get("schemaVersion")) is not int
                    or document["schemaVersion"] != 1 or not isinstance(document.get("series"), list)):
                raise Problem("InvalidRegistry")
            for entry in document["series"]:
                if not isinstance(entry, dict) or not isinstance(entry.get("symbol"), str):
                    raise Problem("InvalidRegistry")
                symbol = canonical(entry["symbol"])
                if symbol in keys:
                    raise Problem("InvalidRegistry")
                keys.add(symbol)
            diagnostics.unchanged(path, before)
        ownership[path] = (before, frozenset(keys))
    if ownership[physical][1] != guard.read_registry_symbols(daily):
        raise Problem("OwnershipChanged")
    if ownership[physical][1] != ownership[logical][1]:
        raise Problem("AmbiguousOwnership")
    return ownership


def read_manifest(path):
    before = optional_snapshot(path)
    if before is None:
        return {}, None
    try:
        doc = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=unique_object)
        if (not isinstance(doc, dict) or type(doc.get("schemaVersion")) is not int
                or set(doc) != {"schemaVersion", "entries"}):
            raise Problem("InvalidManifest")
        entries = quarantine.load_manifest(path)
    except (ValueError, quarantine.QuarantineManifestCorruptError):
        raise Problem("InvalidManifest") from None
    diagnostics.unchanged(path, before)
    return entries, before


def daily_identity(daily):
    info = daily.stat()
    if not stat.S_ISDIR(info.st_mode) or not info.st_ino:
        raise Problem("InvalidDailyIdentity")
    return (str(physical_path(daily)), info.st_dev, info.st_ino)


def inventory(daily):
    files = {}
    for path in daily.iterdir():
        if diagnostics.redirected(path) or not stat.S_ISREG(path.stat().st_mode):
            raise Problem("NonordinaryEntry")
        if path.suffix.lower() != ".parquet":
            continue
        key = canonical(path.stem)
        if key in files:
            raise Problem("DuplicateSymbol")
        files[key] = (path.name, *diagnostics.snapshot(path))
    if not files:
        raise Problem("EmptyInventory")
    return dict(sorted(files.items()))


@dataclass
class Plan:
    daily: Path
    identity: tuple
    files: dict
    registries: dict
    manifest: Path
    original: tuple | None
    entries: dict
    result: dict

    def recheck(self):
        if (daily_identity(self.daily) != self.identity or inventory(self.daily) != self.files
                or read_registry(self.daily) != self.registries or optional_snapshot(self.manifest) != self.original):
            raise Problem("SourceChanged")


def classify(files, existing, audited):
    delta = {category: [] for category in CATEGORIES}
    for key in sorted(existing.keys() | audited.keys()):
        if key not in existing:
            category = "add"
        elif key not in audited:
            category = "remove"
        else:
            category = diagnostics.coverage(existing[key], files[key][1], audited[key]).lower()
        delta[category].append(key)
    return delta


def make_plan(daily):
    identity = daily_identity(daily)
    path = Path(quarantine.manifest_path(daily))
    original_entries, original = read_manifest(path)
    registries = read_registry(daily)
    registry = next(iter(registries.values()))[1]
    files = inventory(daily)
    summary = audit.audit_all_daily(daily, diagnostic_dry_run=True, sync_quarantine=False)
    if (summary.get("incomplete", True) or summary.get("scanned_count") != len(files)
            or summary.get("breaker_state") not in ("trip", "clear")):
        raise Problem("EnumerationIncomplete")

    # audit_all_daily invokes inspect_daily_file_for_quarantine. Validate its file coverage
    # independently: an empty or malformed file must never qualify for manifest publication.
    audited = {entry["symbol"]: entry for entry in summary["entries"]}
    if not audited.keys() <= files.keys() or len(audited) != summary["anomalous_symbol_count"]:
        raise Problem("SourceChanged")
    for key, (filename, fingerprint, _) in files.items():
        bars = diagnostics.bars(daily / filename, key)
        if not bars.normalized:
            raise Problem("ConversionFailed")
        entry = audited.get(key)
        if bool(entry) != bool(bars.invalid):
            raise Problem("SourceChanged")
        if entry and ((entry["dailyFileSizeBytes"], entry["dailyLastWriteTimeUtcTicks"]) != fingerprint
                      or entry["invalidBarCount"] != len(bars.invalid) or entry["nonMonotonicBarCount"]
                      or entry["firstInvalidDate"] != next(iter(bars.invalid))
                      or set(entry["reasonCodes"]) != {c for codes in bars.invalid.values() for c in codes}):
            raise Problem("AuditDisagreement")

    delta = classify(files, original_entries, audited)
    protected = sorted(s for s in delta["add"] + delta["stale"] if guard.is_user_series(s, registry))
    blocked = bool(delta["remove"] or delta["conflict"] or protected)
    changes = delta["add"] + delta["stale"]
    merged = dict(original_entries)
    merged.update((s, audited[s]) for s in changes)
    report = dict(schemaVersion=1, mode="plan", status="Blocked" if blocked else "Planned" if changes else "NoOp",
                  breakerState=summary["breaker_state"], scannedCount=len(files), anomalousCount=len(audited),
                  physicalDailySha256=hashlib.sha256(encode(identity)).hexdigest(),
                  manifestSha256=original[1] if original else ABSENT, protected=protected,
                  projectedOwnedBytes=summary["projected_owned_bytes"], **delta)
    binding = dict(logicalRoot=str(daily), physicalDaily=identity, files=files, manifest=str(path),
                   original=original, registries={str(p): v[0] for p, v in registries.items()},
                   report=report, semantic={s: {k: v for k, v in entry.items() if k != "detectedAtUtc"}
                                              for s, entry in audited.items()})
    report["planSha256"] = hashlib.sha256(encode(binding)).hexdigest()
    plan = Plan(daily, identity, files, registries, path, original, merged, report)
    plan.recheck()
    return plan


class OfflineLease(Protocol):
    """Host must keep all publishers quiescent until context exit, even during verification."""

    def writers_excluded(self, logical_daily: Path, physical_daily: Path, manifest: Path) -> bool:
        """Verify live exclusion across every alias, GUI, MCP, scheduler and external writer."""
        ...

    def storage_writable(self, data_root: Path) -> bool:
        """Check host storage policy, not just the current user's filesystem permissions."""
        ...

    def immutable_archive(self, folder: Path) -> bool:
        """Confirm a create-only archive outside every active root with enforced retention."""
        ...


class MaintenanceHost(Protocol):
    def exclusive(self, daily: Path, manifest: Path, plan_sha256: str) -> ContextManager[OfflineLease]:
        """Enter an independently verified offline window or refuse without starting a writer."""
        ...


def check_access(plan, lease):
    if lease is None or lease.writers_excluded(plan.daily, Path(plan.identity[0]), plan.manifest) is not True:
        raise Problem("ExclusionUnverified")
    root = plan.daily.parent
    parent = plan.manifest.parent
    if (lease.storage_writable(root) is not True or not os.access(root, os.W_OK)
            or (parent.exists() and (not parent.is_dir() or not os.access(parent, os.W_OK)))
            or (plan.original and not os.access(plan.manifest, os.W_OK))):
        raise Problem("ReadOnlyStorage")


def protected_files(root):
    # Include names, timestamps and content. Never create a missing sibling directory.
    result = {}
    for name in ("Weekly", "Monthly", "Metadata"):
        folder = root / name
        try:
            folder.lstat()
        except FileNotFoundError:
            result[name] = None
            continue
        local(folder)
        result[name] = (daily_identity(folder), {p.name: diagnostics.snapshot(p) for p in folder.iterdir()})
    return result


def backup_directory(plan, raw):
    folder = diagnostics.directory(raw)
    local(folder)
    if any(diagnostics.redirected(p) for p in (folder, *folder.parents)):
        raise Problem("RedirectedBackup")
    root = plan.daily.parent
    active = [root, plan.daily, root / "Weekly", root / "Monthly", root / "Metadata", plan.manifest.parent]
    destination = physical_path(folder)
    if any(destination.is_relative_to(physical_path(p)) for p in active if p.exists()):
        raise Problem("BackupInsideData")
    return folder


def preserve(plan, folder):
    # One create-only artifact per attempt. Never reuse, mutate, or delete a previous backup.
    if plan.original:
        payload = plan.manifest.read_bytes()
        expected = plan.original[1]
        if hashlib.sha256(payload).hexdigest() != expected:
            raise Problem("SourceChanged")
        kind = "original"
    else:
        payload = encode(dict(original=ABSENT, manifest=str(plan.manifest), planSha256=plan.result["planSha256"]))
        expected = hashlib.sha256(payload).hexdigest()
        kind = "absent"
    path = folder / f"{plan.result['planSha256']}.{uuid4().hex}.{kind}.json"
    with path.open("xb") as stream:
        stream.write(payload)
        stream.flush()
        os.fsync(stream.fileno())
    if diagnostics.snapshot(path)[1] != expected:
        raise Problem("BackupVerificationFailed")
    return path, expected


def verify_publication(plan, siblings, backup, expected):
    verified = make_plan(plan.daily)
    if (verified.result["status"] != "NoOp" or verified.entries != plan.entries
            or verified.identity != plan.identity or verified.files != plan.files
            or verified.registries != plan.registries or protected_files(plan.daily.parent) != siblings
            or diagnostics.snapshot(backup)[1] != expected):
        raise Problem("VerificationFailed")
    verified.recheck()
    return verified.result["manifestSha256"]


def apply(plan, args, maintenance):
    result = dict(plan.result, mode="apply", status="Blocked")
    if args.apply != result["planSha256"]:
        return dict(result, reason="PlanMismatch")
    if plan.result["status"] == "Blocked":
        return dict(result, reason="ReviewRequired")
    if plan.result["status"] == "NoOp":
        return dict(result, status="NoOp")
    if result["breakerState"] == "trip" and args.ack_trip != args.apply:
        return dict(result, reason="TripAcknowledgementRequired")
    if maintenance is None:
        return dict(result, reason="ExclusionUnverified")

    publishing = False
    try:
        with maintenance.exclusive(plan.daily, plan.manifest, args.apply) as lease:
            check_access(plan, lease)
            folder = backup_directory(plan, args.backup_dir)
            if lease.immutable_archive(folder) is not True:
                raise Problem("UnverifiedArchive")
            plan.recheck()
            siblings = protected_files(plan.daily.parent)
            backup, expected = preserve(plan, folder)
            result.update(backupName=backup.name, backupSha256=expected)
            plan.recheck()
            if (backup_directory(plan, args.backup_dir) != folder
                    or lease.immutable_archive(folder) is not True
                    or diagnostics.snapshot(backup)[1] != expected):
                raise Problem("BackupVerificationFailed")
            check_access(plan, lease)
            publishing = True
            quarantine.save_manifest(plan.manifest, plan.entries)
            check_access(plan, lease)
            result["publishedSha256"] = verify_publication(plan, siblings, backup, expected)
            if lease.immutable_archive(folder) is not True:
                raise Problem("UnverifiedArchive")
            check_access(plan, lease)
        if "publishedSha256" not in result:
            raise Problem("MaintenanceInterrupted")
        result["status"] = "Applied"
    except (KeyboardInterrupt, Problem, RuntimeError, *diagnostics.READ_ERRORS) as exc:
        # An interrupted replace can have committed. Never replay or restore over another writer.
        if publishing:
            result.update(status="Unverified", reason="PublicationUnverified")
        elif isinstance(exc, KeyboardInterrupt):
            result.update(status="Cancelled", reason="Cancelled")
        else:
            result["reason"] = str(exc) if isinstance(exc, Problem) else "MaintenanceUnavailable"
    return result


def parse_args(argv, *, allow_preflight=False):
    parser = diagnostics.Parser(add_help=False, allow_abbrev=False)
    parser.add_argument("--daily-dir", action="append", required=True)
    parser.add_argument("--apply", action="append")
    parser.add_argument("--backup-dir", action="append")
    parser.add_argument("--ack-trip", action="append")
    args = parser.parse_args(argv)
    if (len(args.daily_dir) != 1 or any(len(v) > 1 for v in (args.apply, args.backup_dir, args.ack_trip) if v)
            or (args.apply and not args.backup_dir)
            or (args.backup_dir and not args.apply and not allow_preflight)
            or (args.ack_trip and args.ack_trip != args.apply)):
        raise Problem("InvalidInput")
    args.daily_dir = logical_daily(args.daily_dir[0])
    args.apply = args.apply[0] if args.apply else None
    args.backup_dir = args.backup_dir[0] if args.backup_dir else None
    args.ack_trip = args.ack_trip[0] if args.ack_trip else None
    if args.apply is not None and (len(args.apply) != hashlib.sha256().digest_size * 2
                                   or any(c not in "0123456789abcdef" for c in args.apply)):
        raise Problem("InvalidInput")
    return args


def run(argv, maintenance=None):
    args = parse_args(argv)
    plan = make_plan(args.daily_dir)
    return apply(plan, args, maintenance) if args.apply else plan.result


def main(argv=None, *, maintenance=None):
    argv = sys.argv[1:] if argv is None else argv
    mode = "apply" if any(a == "--apply" or a.startswith("--apply=") for a in argv) else "plan"
    try:
        report = run(argv, maintenance)
        code = {"Blocked": 2, "Unverified": 3, "Cancelled": 130}.get(report["status"], 0)
    except KeyboardInterrupt:
        report, code = dict(schemaVersion=1, mode=mode, status="Cancelled"), 130
    except (Problem, *diagnostics.READ_ERRORS) as exc:
        report = dict(schemaVersion=1, mode=mode, status="Blocked",
                      reason=str(exc) if isinstance(exc, Problem) else "Unreadable")
        code = 2
    print(encode(report).decode("utf-8"))
    return code


if __name__ == "__main__":
    sys.exit(main())
