"""Offline authority boundary. No application services, installation or live data required."""

from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from datetime import date
import json
import os
from pathlib import Path
import sys
from uuid import uuid4

import polars as pl
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "StockAnalyzer.Python"))
import quarantine_maintenance as host
import reconcile_quarantine as core


@pytest.fixture
def case(tmp_path):
    daily = tmp_path / "host" / "Daily"
    archive = tmp_path / "archive"
    daily.mkdir(parents=True)
    archive.mkdir()
    pl.DataFrame([(date(2003, 3, 27), 1475, 450, 440, 440, 40000)],
                 schema=core.diagnostics.EXPECTED_DAILY_DTYPES, orient="row").write_parquet(daily / "4838-T.parquet")
    return core.make_plan(daily), archive


def reply(request):
    return dict(request=request, status="OK", assurances={flag: True for flag in host.FLAGS})


@pytest.fixture
def broker(monkeypatch):
    operations = []
    handlers = {}

    @contextmanager
    def channel():
        def exchange(payload):
            request = json.loads(payload)
            assert request["schema"] == host.SCHEMA
            op = request["operation"]
            operations.append(op)
            data = handlers.get(op, reply)(request)
            return data if isinstance(data, bytes) else core.encode(data)
        yield exchange

    monkeypatch.setattr(host, "connect", channel)
    return operations, handlers


def cli(case, capsys, expected, *, apply=True, archive=True, digest=None):
    plan, folder = case
    args = ["--daily-dir", str(plan.daily)]
    if archive:
        args += ["--backup-dir", str(folder)]
    if apply:
        args += ["--apply", digest or plan.result["planSha256"]]
    code = host.main(args)
    report = json.loads(capsys.readouterr().out)
    assert code == expected, report
    assert report["mode"] == ("apply" if apply else "preflight")
    return report


def test_check_never_acquires_and_apply_verifies_and_releases(case, capsys, broker):
    plan, archive = case
    operations, _ = broker
    assert cli(case, capsys, 0, apply=False)["status"] == "ReadyForReview"
    assert operations == ["Preflight"]
    assert not plan.manifest.exists() and not list(archive.iterdir())
    result = cli(case, capsys, 0)
    assert result["status"] == "Applied"
    assert operations[1] == "Acquire" and operations[-1] == "Release"
    assert operations[2:-1] and set(operations[2:-1]) == {"Verify"}
    assert json.loads((archive / result["backupName"]).read_bytes())["original"] == "Absent"
    assert core.make_plan(plan.daily).result["status"] == "NoOp"


def test_missing_archive_and_stale_review(case, capsys, broker):
    ops, _ = broker
    assert cli(case, capsys, 2, apply=False, archive=False)["reason"] == "ArchiveRequired"
    assert cli(case, capsys, 2, digest="0" * 64)["reason"] == "PlanMismatch"
    assert ops == ["Preflight"]


@pytest.mark.parametrize("flag,expected", [
    ("allWritersExcluded", "ExclusionUnverified"), ("heldUntilRelease", "ExclusionUnverified"),
    ("storageWritable", "ReadOnlyStorage"), ("immutableArchive", "UnverifiedArchive"),
])
def test_authority_must_prove_all_conditions(case, capsys, broker, flag, expected):
    ops, handlers = broker

    def deny(request):
        response = reply(request)
        response["assurances"][flag] = False
        return response

    handlers["Acquire"] = deny
    assert cli(case, capsys, 2)["reason"] == expected
    assert ops == ["Acquire", "Release"]
    assert not case[0].manifest.exists() and not list(case[1].iterdir())


@pytest.mark.parametrize("fault", ["wrongRoot", "previousRequest", "wrongPlan", "badType", "invalidJson",
                                   "duplicate", "oversized", "busy", "disconnected", "missing"])
def test_invalid_or_stale_verification_never_writes(case, capsys, broker, fault):
    ops, handlers = broker

    def inject(request):
        response = reply(request)
        if fault == "wrongRoot":
            request["context"]["logicalDaily"] = "different"
        elif fault == "previousRequest":
            request["requestId"] = "old"
        elif fault == "wrongPlan":
            request["context"]["planSha256"] = "0" * 64
        elif fault == "badType":
            response["assurances"]["storageWritable"] = 1
        elif fault == "invalidJson":
            return b"{"
        elif fault == "duplicate":
            return b'{"status":"OK","status":"Busy"}'
        elif fault == "oversized":
            return b"x" * (host.MAX_MESSAGE + 1)
        elif fault == "busy":
            response["status"] = "WritersActive"
        elif fault == "disconnected":
            raise BrokenPipeError
        else:
            response.pop("assurances")
        return response

    handlers["Verify"] = inject
    assert cli(case, capsys, 2)["status"] == "Blocked"
    assert ops == ["Acquire", "Verify", "Release"]
    assert not case[0].manifest.exists() and not list(case[1].iterdir())


def test_loss_after_backup_prevents_replace(case, capsys, broker):
    plan, archive = case
    _, handlers = broker

    def check(request):
        response = reply(request)
        if list(archive.iterdir()):
            response["assurances"]["allWritersExcluded"] = False
        return response

    handlers["Verify"] = check
    assert cli(case, capsys, 2)["status"] == "Blocked"
    assert len(list(archive.iterdir())) == 1 and not plan.manifest.exists()


def test_disconnect_during_release_never_replays_swap(case, capsys, broker):
    ops, handlers = broker

    def disconnect(request):
        raise BrokenPipeError

    handlers["Release"] = disconnect
    assert cli(case, capsys, 3)["status"] == "Unverified"
    assert case[0].manifest.exists()
    assert ops.count("Acquire") == ops.count("Release") == 1


def test_service_unavailable(case, capsys, monkeypatch):
    def missing():
        raise host.Problem("ServiceNotInstalled")
    monkeypatch.setattr(host, "service_pid", missing)
    result = cli(case, capsys, 2)
    assert result["reason"] in ("ServiceNotInstalled", "UnsupportedHost")
    assert not case[0].manifest.exists() and not list(case[1].iterdir())


@pytest.fixture
def server_pipe(monkeypatch):
    import _winapi as win
    from multiprocessing.connection import PipeConnection

    address = host.PIPE + "." + uuid4().hex
    monkeypatch.setattr(host, "PIPE", address)
    # Only SCM lookup is substituted. The server PID, process handle and pipe I/O are real.
    monkeypatch.setattr(host, "service_pid", os.getpid)
    server = win.CreateNamedPipe(address, win.PIPE_ACCESS_DUPLEX | win.FILE_FLAG_OVERLAPPED |
                                 win.FILE_FLAG_FIRST_PIPE_INSTANCE, win.PIPE_TYPE_MESSAGE |
                                 win.PIPE_READMODE_MESSAGE | win.PIPE_WAIT, 1,
                                 host.MAX_MESSAGE, host.MAX_MESSAGE, 0, win.NULL)
    with PipeConnection(server) as peer:
        ready = win.ConnectNamedPipe(server, overlapped=True)
        yield peer, ready
        ready.cancel()


@pytest.mark.skipif(sys.platform != "win32", reason="Windows named pipe transport")
@pytest.mark.parametrize("scenario", ["wrongPeer", "timeout"])
def test_windows_message_pipe(monkeypatch, scenario, server_pipe):
    _, ready = server_pipe
    if scenario == "wrongPeer":
        monkeypatch.setattr(host, "pipe_pid", lambda handle: os.getpid() + 1)
        with pytest.raises(host.Problem, match="PeerChanged"):
            with host.connect():
                pytest.fail("Wrong server accepted")
        return
    with host.connect() as exchange:
        assert ready.GetOverlappedResult(True)[1] == 0
        monkeypatch.setattr(host, "IO_TIMEOUT_MS", 50)
        with pytest.raises(host.Problem, match="BrokerTimeout"):
            exchange(b"ping")


@pytest.mark.skipif(sys.platform != "win32", reason="Windows named pipe transport")
@pytest.mark.parametrize("apply", [False, True])
def test_windows_host_session(case, capsys, server_pipe, apply):
    peer, ready = server_pipe
    plan, archive = case

    def serve():
        import _winapi as win
        assert win.WaitForSingleObject(ready.event, host.IO_TIMEOUT_MS) == win.WAIT_OBJECT_0
        assert ready.GetOverlappedResult(True)[1] == 0
        operations = []
        request_ids = set()
        session = None
        while True:
            assert peer.poll(5)
            message = json.loads(peer.recv_bytes(host.MAX_MESSAGE))
            assert message["context"]["planSha256"] == plan.result["planSha256"]
            assert message["context"]["archive"] == str(archive)
            assert message["context"]["logicalDaily"] == str(plan.daily)
            assert message["requestId"] not in request_ids
            request_ids.add(message["requestId"])
            session = session or message["session"]
            assert session == message["session"]
            operations.append(message["operation"])
            peer.send_bytes(core.encode(reply(message)))
            if operations[-1] in ("Release", "Preflight"):
                return operations

    with ThreadPoolExecutor(max_workers=1) as pool:
        future = pool.submit(serve)
        try:
            result = cli(case, capsys, 0, apply=apply)
        finally:
            ops = future.result(timeout=5)
    if apply:
        assert result["status"] == "Applied"
        assert ops[0] == "Acquire" and ops[-1] == "Release" and set(ops[1:-1]) == {"Verify"}
        assert core.make_plan(plan.daily).result["status"] == "NoOp"
    else:
        assert ops == ["Preflight"] and result["status"] == "ReadyForReview"
        assert not plan.manifest.exists() and not list(archive.iterdir())
