"""Windows offline broker client for quarantine reconciliation.

Run with --daily-dir <Daily> [--backup-dir <archive>] for read-only preflight.
Add --apply <reviewed digest> [--ack-trip <same digest>] for authorized maintenance.
An absent archive can only produce a diagnostic. No CLI parameter selects the broker.

Transport: one local Windows message pipe, one UTF-8 JSON message per request/response.
See Session.request for the strict v1 envelope. The SCM-managed authority must authenticate
the client independently, resolve all aliases and verify the requested plan and archive.
Acquire holds a non-expiring offline window until Release or verified client termination.
A lost connection, timeout or service restart must never automatically unblock writers.
Preflight is observational and grants no authority. The client never starts a service.
"""

import sys

if __name__ == "__main__":
    sys.dont_write_bytecode = True

from contextlib import contextmanager, ExitStack
import ctypes
import json
import os
from pathlib import Path
from uuid import uuid4

import reconcile_quarantine as core
from provider_defect_report import Problem

SERVICE = "StockAnalyzerQuarantineMaintenance"
PIPE = "\\\\.\\pipe\\" + SERVICE + ".v1"
SCHEMA = "stockanalyzer.quarantine-maintenance.v1"
MAX_MESSAGE = 64 * 1024
IO_TIMEOUT_MS = 5000
FLAGS = ("allWritersExcluded", "storageWritable", "immutableArchive", "heldUntilRelease")
DENIALS = ("WritersActive", "ExclusionUnverified", "ReadOnlyStorage", "UnverifiedArchive",
           "PlanMismatch", "Unauthorized", "Busy", "NotOffline")


def service_pid():
    """Query SCM directly. A shared service process cannot identify this authority."""
    from ctypes import wintypes as w

    scm = ctypes.WinDLL("advapi32", use_last_error=True)
    scm.OpenSCManagerW.argtypes = (w.LPCWSTR, w.LPCWSTR, w.DWORD)
    scm.OpenSCManagerW.restype = w.HANDLE
    scm.OpenServiceW.argtypes = (w.HANDLE, w.LPCWSTR, w.DWORD)
    scm.OpenServiceW.restype = w.HANDLE
    scm.CloseServiceHandle.argtypes = (w.HANDLE,)
    scm.QueryServiceStatusEx.argtypes = (w.HANDLE, ctypes.c_int, w.LPVOID, w.DWORD, ctypes.POINTER(w.DWORD))
    scm.QueryServiceStatusEx.restype = w.BOOL
    sc_manager_connect, service_query_status = 0x1, 0x4
    own_process, running, process_info = 0x10, 4, 0
    error_service_does_not_exist = 1060

    class ServiceStatusProcess(ctypes.Structure):
        _fields_ = [(name, w.DWORD) for name in (
            "serviceType", "state", "controls", "win32Exit", "serviceExit",
            "checkpoint", "waitHint", "pid", "flags")]

    with ExitStack() as handles:
        manager = scm.OpenSCManagerW(None, None, sc_manager_connect)
        if not manager:
            raise Problem("ServiceQueryDenied")
        handles.callback(scm.CloseServiceHandle, manager)
        service = scm.OpenServiceW(manager, SERVICE, service_query_status)
        if not service:
            if ctypes.get_last_error() == error_service_does_not_exist:
                raise Problem("ServiceNotInstalled")
            raise Problem("ServiceQueryDenied")
        handles.callback(scm.CloseServiceHandle, service)
        status, needed = ServiceStatusProcess(), w.DWORD()
        if not scm.QueryServiceStatusEx(service, process_info, ctypes.byref(status),
                                        ctypes.sizeof(status), ctypes.byref(needed)):
            raise Problem("ServiceQueryDenied")
        if status.serviceType != own_process or status.state != running or not status.pid:
            raise Problem("ServiceNotReady")
        return status.pid


def pipe_pid(handle):
    from ctypes import wintypes as w

    query = ctypes.WinDLL("kernel32", use_last_error=True).GetNamedPipeServerProcessId
    query.argtypes = (w.HANDLE, ctypes.POINTER(w.ULONG))
    query.restype = w.BOOL
    pid = w.ULONG()
    if not query(handle, ctypes.byref(pid)):
        raise Problem("UnknownPeer")
    return pid.value


def transfer(handle, payload=None):
    """Exactly one bounded overlapped I/O. Never retry a partial or uncertain operation."""
    import _winapi as win

    if payload is None:
        op, error = win.ReadFile(handle, MAX_MESSAGE, overlapped=True)
    else:
        op, error = win.WriteFile(handle, payload, overlapped=True)
    if error == win.ERROR_IO_PENDING:
        try:
            if win.WaitForSingleObject(op.event, IO_TIMEOUT_MS) != win.WAIT_OBJECT_0:
                raise Problem("BrokerTimeout")
        finally:
            if win.WaitForSingleObject(op.event, 0) != win.WAIT_OBJECT_0:
                op.cancel()
    size, error = op.GetOverlappedResult(True)
    if error or not size or (payload is not None and size != len(payload)):
        raise Problem("IncompleteMessage")
    if payload is None:
        return op.getbuffer()


@contextmanager
def connect():
    if sys.platform != "win32":
        raise Problem("UnsupportedHost")
    import _winapi as win

    pid = service_pid()
    with ExitStack() as handles:
        process = win.OpenProcess(win.SYNCHRONIZE, False, pid)
        handles.callback(win.CloseHandle, process)
        # Identify the client without granting the pipe server impersonation rights.
        security_sqos_present, security_identification = 0x100000, 0x10000
        pipe = win.CreateFile(PIPE, win.GENERIC_READ | win.GENERIC_WRITE, 0, win.NULL,
                              win.OPEN_EXISTING, win.FILE_FLAG_OVERLAPPED | security_sqos_present |
                              security_identification, win.NULL)
        handles.callback(win.CloseHandle, pipe)

        def verify():
            if (pipe_pid(pipe) != pid or service_pid() != pid
                    or win.WaitForSingleObject(process, 0) != win.WAIT_TIMEOUT):
                raise Problem("PeerChanged")

        verify()
        win.SetNamedPipeHandleState(pipe, win.PIPE_READMODE_MESSAGE, None, None)

        def exchange(payload):
            verify()
            transfer(pipe, payload)
            reply = transfer(pipe)
            verify()
            return reply

        yield exchange


class Session:
    """A grant belongs to this pipe, this request context and this session only."""

    def __init__(self, exchange, plan, archive):
        self.exchange = exchange
        self.plan = plan
        self.archive = archive
        self.session = uuid4().hex
        self.active = False
        self.archive_identity = core.daily_identity(archive) if archive is not None else None
        self.context = dict(logicalDaily=str(plan.daily), physicalDaily=plan.identity[0],
                            physicalDailySha256=plan.result["physicalDailySha256"],
                            manifest=str(plan.manifest), planSha256=plan.result["planSha256"],
                            archive=str(archive) if archive else None, archiveIdentity=self.archive_identity,
                            clientPid=os.getpid())

    def request(self, operation):
        request = dict(schema=SCHEMA, operation=operation, session=self.session,
                       requestId=uuid4().hex, context=self.context)
        payload = core.encode(request)
        if len(payload) > MAX_MESSAGE:
            raise Problem("RequestTooLarge")
        raw = self.exchange(payload)
        if not raw or len(raw) > MAX_MESSAGE:
            raise Problem("InvalidReply")
        try:
            reply = json.loads(raw.decode("utf-8"), object_pairs_hook=core.unique_object)
        except (ValueError, RecursionError, Problem):
            raise Problem("InvalidReply") from None
        if not isinstance(reply, dict) or set(reply) != {"request", "status", "assurances"}:
            raise Problem("InvalidReply")
        try:
            matches = core.encode(reply["request"]) == payload
        except (ValueError, RecursionError):
            raise Problem("InvalidReply") from None
        if not matches:
            raise Problem("ReplyMismatch")
        status = reply["status"]
        if status in DENIALS:
            raise Problem(status)
        if status != "OK":
            raise Problem("InvalidReply")
        flags = reply["assurances"]
        if not isinstance(flags, dict) or set(flags) != set(FLAGS) or any(type(f) is not bool for f in flags.values()):
            raise Problem("InvalidReply")
        return flags

    def verify(self):
        if not self.active:
            raise Problem("LeaseInactive")
        self.require(self.request("Verify"))

    @staticmethod
    def require(flags):
        if not flags["allWritersExcluded"] or not flags["heldUntilRelease"]:
            raise Problem("ExclusionUnverified")
        if not flags["storageWritable"]:
            raise Problem("ReadOnlyStorage")
        if not flags["immutableArchive"]:
            raise Problem("UnverifiedArchive")

    def writers_excluded(self, logical_daily, physical_daily, manifest):
        if (logical_daily, str(physical_daily), manifest) != (
                self.plan.daily, self.plan.identity[0], self.plan.manifest):
            return False
        self.verify()
        return True

    def storage_writable(self, data_root):
        if data_root != self.plan.daily.parent:
            return False
        self.verify()
        return True

    def immutable_archive(self, folder):
        if folder != self.archive or folder is None or core.daily_identity(folder) != self.archive_identity:
            return False
        self.verify()
        return True


class WindowsMaintenanceHost:
    def __init__(self, plan, archive):
        self.plan = plan
        self.archive = archive

    @contextmanager
    def exclusive(self, daily, manifest, plan_sha256):
        if (daily, manifest, plan_sha256) != (
                self.plan.daily, self.plan.manifest, self.plan.result["planSha256"]):
            raise Problem("PlanMismatch")
        if self.archive is None:
            raise Problem("ArchiveRequired")
        with connect() as exchange:
            session = Session(exchange, self.plan, self.archive)
            flags = session.request("Acquire")
            try:
                session.require(flags)
                session.active = True
                yield session
            finally:
                session.active = False
                session.request("Release")

    def preflight(self):
        with connect() as exchange:
            session = Session(exchange, self.plan, self.archive)
            flags = session.request("Preflight")
        if self.archive is None:
            raise Problem("ArchiveRequired")
        Session.require(flags)
        self.plan.recheck()
        if core.daily_identity(self.archive) != session.archive_identity:
            raise Problem("ArchiveChanged")


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    mode = "apply" if any(a == "--apply" or a.startswith("--apply=") for a in argv) else "preflight"
    report = dict(schemaVersion=1, mode=mode, status="Blocked")
    try:
        args = core.parse_args(argv, allow_preflight=True)
        plan = core.make_plan(args.daily_dir)
        report.update(plan.result, mode=mode)
        if plan.result["status"] == "Blocked":
            raise Problem("ReviewRequired")
        if plan.result["status"] != "NoOp":
            archive = core.backup_directory(plan, args.backup_dir) if args.backup_dir else None
            host = WindowsMaintenanceHost(plan, archive)
            if args.apply:
                report = core.apply(plan, args, host)
            else:
                host.preflight()
                report["status"] = "ReadyForReview"
        elif args.apply:
            report = core.apply(plan, args, None)
    except KeyboardInterrupt:
        report["status"] = "Cancelled"
    except Problem as exc:
        report.update(status="Blocked", reason=str(exc))
    except (RuntimeError, *core.diagnostics.READ_ERRORS):
        report.update(status="Blocked", reason="MaintenanceUnavailable")
    print(core.encode(report).decode("utf-8"))
    return {"Blocked": 2, "Unverified": 3, "Cancelled": 130}.get(report["status"], 0)


if __name__ == "__main__":
    sys.exit(main())
