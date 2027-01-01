"""L10-01 terminal transport fixtures. No real subprocess/vendor is started."""
import copy
import io
import json
import sys
from pathlib import Path
from unittest.mock import Mock
import pytest
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "StockAnalyzer.Python"))
import sync_outcome as o
import update_pipeline as pipeline

TARGETS = ["AAA", "BAD", "OLD", "BBB"]

def document():
    return {"schema": o.SCHEMA, "version": 1, "invocation": "test", "complete": True, "targets": TARGETS,
            "results": [o.result_entry("AAA", "Published"), o.result_entry("BAD", o.REJECTION, 2, ["NegativeVolume"]),
                        o.result_entry("OLD", "NoUpdate"), o.result_entry("BBB", "Published")]}


def test_daily_cli_terminal_keeps_reasons_from_unlogged_rows(tmp_path, monkeypatch):
    from datetime import date
    import update_daily as daily
    from test_update_daily_ohlc_check import _provider_frame

    root = tmp_path / "Daily"
    root.mkdir()
    path = tmp_path / "result.json"
    provider = Mock()
    rows = [(date(2026, 1, day), 10, 11, 9, 12, 1) for day in range(1, 6)]
    rows.append((date(2026, 1, 6), 10, 11, 9, 10, -1))
    provider.get_daily_data.return_value = _provider_frame(rows[::-1])
    monkeypatch.setattr(daily, "StockDataProvider", lambda: provider)
    monkeypatch.setattr(daily, "DATA_ROOT", str(root))
    monkeypatch.setattr(sys, "argv", ["daily", "--ticker", "BAD", "--result-path", str(path),
                                      "--invocation-id", "test"])
    with pytest.raises(SystemExit) as result:
        daily.main()
    assert result.value.code == 1
    assert o.read_report(path, "test", ["BAD"], 1)["results"] == [
        {"symbol": "BAD", "status": o.REJECTION, "invalidCount": 6, "reasons": ["HighBelowClose", "NegativeVolume"]}]
    assert list(root.iterdir()) == []


def test_complete_mixed_and_all_rejected_roundtrip(tmp_path):
    p = tmp_path / "report.json"
    d = document()
    o.write_report(p, "test", TARGETS, d["results"])
    assert o.read_report(p, "test", TARGETS, 1) == d
    assert list(tmp_path.iterdir()) == [p]
    rows = [o.result_entry(t, o.REJECTION, 1, ["NonPositivePrice"]) for t in TARGETS]
    o.write_report(p, "test", TARGETS, rows)
    assert all(r["status"] == o.REJECTION for r in o.read_report(p, "test", TARGETS, 1)["results"])


@pytest.mark.parametrize("fault", ["version", "schema", "stale", "incomplete", "targets", "duplicate", "unknown", "count", "reason", "exit", "truncated", "property", "oversized", "status", "wrongtype"])
def test_invalid_report_is_fatal(tmp_path, fault):
    p = tmp_path / "report.json"
    d = copy.deepcopy(document()); exitcode = 1
    if fault == "version": d["version"] = True
    if fault == "schema": d["schema"] = "other"
    if fault == "stale": d["invocation"] = "previous"
    if fault == "incomplete": d["results"].pop()
    if fault == "targets": d["targets"] = ["AAA"]
    if fault == "duplicate": d["results"][1] = d["results"][0]
    if fault == "unknown": d["results"][0]["symbol"] = "EVIL"
    if fault == "count": d["results"][1]["invalidCount"] = 0
    if fault == "reason": d["results"][1]["reasons"] = ["not a reason"]
    if fault == "status": d["results"][0]["status"] = "SuccessMaybe"
    if fault == "wrongtype": d["results"][1]["invalidCount"] = True
    if fault == "exit": exitcode = 0
    raw = json.dumps(d)
    if fault == "truncated": raw = raw[:-5]
    if fault == "property": raw = raw.replace('"version": 1', '"version": 1, "version": 1')
    if fault == "oversized": raw += " " * (o.REPORT_HEADER_BYTES + len(TARGETS) * o.REPORT_ENTRY_BYTES)
    p.write_text(raw)
    with pytest.raises((ValueError, TypeError)): o.read_report(p, "test", TARGETS, exitcode)


def test_absent_report_exit_one_is_not_a_partial_success(tmp_path):
    with pytest.raises(FileNotFoundError): o.read_report(tmp_path / "none", "test", TARGETS, 1)


@pytest.mark.parametrize("status", ["Published", "NoUpdate", "Protected", "MetadataOnly", "NothingToDo"])
def test_nonpublication_and_success_statuses_are_explicit(tmp_path, status):
    p = tmp_path / "report.json"
    o.write_report(p, "test", ["AAA"], [o.result_entry("AAA", status)])
    assert o.read_report(p, "test", ["AAA"], 0)["results"][0]["status"] == status


class Process:
    def __init__(self, code, lines=()):
        self.returncode = code
        self.stdout = io.StringIO("\n".join(lines))
        self.killed = False
    def wait(self, timeout=None): return self.returncode
    def poll(self): return None if self.returncode is None else self.returncode
    def kill(self): self.killed = True; self.returncode = -9


def test_child_terminal_forwarding_preserves_mixed_failure_and_warnings(tmp_path, monkeypatch, capsys):
    path = tmp_path / "child.json"
    o.write_report(path, "test", TARGETS, document()["results"])
    process = Process(1, ["SA_WARN:YAHOO_TIMEOUT:AAA:test", "plain child log"])
    monkeypatch.setattr(pipeline.subprocess, "Popen", lambda *a, **kw: process)
    result = pipeline.run_script("update_daily.py", 15, 100, terminal=(path, "test", TARGETS))
    assert result == document()
    captured = capsys.readouterr()
    assert "SA_WARN:YAHOO_TIMEOUT:AAA:test" in captured.err
    assert "[update_daily.py] plain child log" in captured.out
    assert "PROGRESS:100" not in captured.out
    assert "stockanalyzer.daily-sync" not in captured.out


def test_child_uncertain_exit_has_no_forwardable_result(tmp_path, monkeypatch):
    monkeypatch.setattr(pipeline.subprocess, "Popen", lambda *a, **kw: Process(1))
    assert pipeline.run_script("update_daily.py", 15, 100, terminal=(tmp_path / "missing", "test", TARGETS)) is False


def test_child_timeout_never_accepts_even_complete_file(tmp_path, monkeypatch):
    path = tmp_path / "child.json"
    o.write_report(path, "test", TARGETS, document()["results"])
    process = Process(None)
    class Timer:
        def __init__(self, seconds, callback): self.callback = callback
        def start(self): self.callback()
        def cancel(self): pass
    monkeypatch.setattr(pipeline.subprocess, "Popen", lambda *a, **kw: process)
    monkeypatch.setattr(pipeline.threading, "Timer", Timer)
    assert pipeline.run_script("update_daily.py", 15, 100, timeout_seconds=1, terminal=(path, "test", TARGETS)) is False
    assert process.killed


def test_pipeline_forwards_exact_child_subject_not_log(tmp_path, monkeypatch, capsys):
    path = tmp_path / "parent.json"
    calls = []
    def runner(name, start, end, ticker, args, timeout_seconds, terminal):
        calls.append((name, args))
        assert o.read_targets(args[args.index("--targets-path") + 1]) == TARGETS
        return {**document(), "invocation": terminal[1]}
    monkeypatch.setattr(pipeline, "run_script", runner)
    monkeypatch.setattr(sys, "argv", ["pipeline", "--ticker", ",".join(TARGETS), "--result-path", str(path), "--invocation-id", "parent"])
    with pytest.raises(SystemExit) as result: pipeline.main()
    assert result.value.code == 1
    assert o.read_report(path, "parent", TARGETS, 1)["results"] == document()["results"]
    assert [c[0] for c in calls] == ["update_daily.py"]
    assert "PROGRESS:100" not in capsys.readouterr().out


def test_no_daily_keeps_independent_metadata_route(tmp_path, monkeypatch):
    path = tmp_path / "result.json"
    runner = Mock(return_value=True)
    monkeypatch.setattr(pipeline, "run_script", runner)
    monkeypatch.setattr(sys, "argv", ["pipeline", "--ticker", "AAA", "--skip-daily", "--force-metadata", "--result-path", str(path), "--invocation-id", "test"])
    pipeline.main()
    assert runner.call_count == 1
    assert runner.call_args.args[0] == "update_metadata.py"
    assert o.read_report(path, "test", ["AAA"], 0)["results"][0]["status"] == "MetadataOnly"


def test_force_metadata_does_not_add_batch_forms(monkeypatch):
    runner = Mock(side_effect=AssertionError("must not start child"))
    monkeypatch.setattr(pipeline, "run_script", runner)
    monkeypatch.setattr(sys, "argv", ["pipeline", "--ticker", "AAA,BBB", "--force-metadata"])
    with pytest.raises(SystemExit) as result: pipeline.main()
    assert result.value.code == 2
    runner.assert_not_called()


@pytest.mark.parametrize("mixed", [False, True])
def test_pipeline_never_launches_protected_only_and_mixed_force_uses_effective_singleton(tmp_path, monkeypatch, mixed):
    daily = tmp_path / "override" / "Daily"
    metadata = tmp_path / "default" / "Metadata"
    daily.mkdir(parents=True)
    metadata.mkdir(parents=True)
    monkeypatch.setattr(pipeline, "market_roots", lambda _: (daily, metadata))
    path = tmp_path / "result.json"
    calls = []
    def runner(name, start, end, ticker, args, timeout_seconds, terminal):
        calls.append(name)
        assert ticker == "AAA"
        assert "--force-metadata" in args
        child_path, invocation, targets = terminal
        assert Path(child_path).parent.parent == path.parent
        assert o.read_targets(args[args.index("--targets-path") + 1]) == targets == ["AAA"]
        return {"results": [o.result_entry("AAA", "Published")]}
    monkeypatch.setattr(pipeline, "run_script", runner)
    ticker = "AAA,USR-X" if mixed else "USR-X"
    monkeypatch.setattr(sys, "argv", ["pipeline", "--ticker", ticker, "--force-metadata", "--result-path", str(path),
                                      "--invocation-id", "parent"])
    pipeline.main()
    targets = ticker.split(",")
    assert [r["status"] for r in o.read_report(path, "parent", targets, 0)["results"]] == (
        ["Published", "Protected"] if mixed else ["Protected"])
    assert calls == (["update_daily.py"] if mixed else [])


def test_writer_claim_records_pid_before_work_and_finalizes_on_error(tmp_path):
    path = tmp_path / o.STAGE_RESERVATION
    path.touch()
    with pytest.raises(RuntimeError, match="owned work"):
        with o.claim_owned_stages(path):
            assert not path.exists()
            assert (tmp_path / o.STAGE_ACTIVE).exists()
            assert int((tmp_path / o.STAGE_PID).read_text()) == o.os.getpid()
            raise RuntimeError("owned work")
    assert (tmp_path / o.STAGE_COMPLETE).exists()
    assert not (tmp_path / o.STAGE_ACTIVE).exists()


def test_fenced_pending_reservation_cannot_be_recreated_by_delayed_child(tmp_path):
    path = tmp_path / o.STAGE_RESERVATION
    path.touch()
    path.rename(tmp_path / "stage.closed")
    with pytest.raises(FileNotFoundError):
        with o.claim_owned_stages(path):
            pytest.fail("Writer started after cleanup fenced reservation")
    assert not (tmp_path / o.STAGE_ACTIVE).exists()
    assert not (tmp_path / o.STAGE_COMPLETE).exists()


@pytest.mark.parametrize("explicit", [False, True])
def test_skip_daily_force_preserves_legacy_omitted_ticker_failure_and_explicit_protected_skip(tmp_path, monkeypatch, explicit):
    path = tmp_path / "result.json"
    runner = Mock(return_value=False)
    monkeypatch.setattr(pipeline, "load_config_tickers", lambda _: ["USR-X"])
    monkeypatch.setattr(pipeline, "run_script", runner)
    args = ["pipeline", "--skip-daily", "--force-metadata", "--result-path", str(path), "--invocation-id", "test"]
    if explicit: args.extend(["--ticker", "USR-X"])
    monkeypatch.setattr(sys, "argv", args)
    if explicit:
        pipeline.main()
        runner.assert_not_called()
        assert o.read_report(path, "test", ["USR-X"], 0)["results"][0]["status"] == "Protected"
    else:
        with pytest.raises(SystemExit) as result: pipeline.main()
        assert result.value.code == 1
        runner.assert_called_once_with("update_metadata.py", 5, 10, None, [], timeout_seconds=None)
        assert not path.exists()

def receipt_rows():
    return [
        o.result_entry("AAA", "Published", version=2),
        o.result_entry("BAD", o.INCOMPLETE, version=2, resume=("until", "2026-12-20T00:00:02Z")),
        o.result_entry("OLD", "NoUpdate", version=2),
        o.result_entry("BBB", "Protected", version=2),
    ]


def test_v2_pipeline_is_explicit_and_forwards_verified_progress_before_failure(tmp_path, monkeypatch, capsys):
    output = tmp_path / "result.json"
    calls = []
    def runner(name, start, end, ticker, args, timeout_seconds, terminal):
        calls.append(name)
        assert args[args.index("--result-version") + 1] == "2"
        assert terminal[2:] == (TARGETS, 2)
        o.write_report(terminal[0], terminal[1], TARGETS, receipt_rows(), 2)
        return o.read_report(terminal[0], terminal[1], TARGETS, 1, 2)
    monkeypatch.setattr(pipeline, "split_sync_targets", lambda targets, *_: (targets, []))
    monkeypatch.setattr(pipeline, "run_script", runner)
    monkeypatch.setattr(sys, "argv", ["pipeline", "--ticker", ",".join(TARGETS), "--result-path",
                                    str(output), "--invocation-id", "parent", "--result-version", "2"])
    with pytest.raises(SystemExit) as result:
        pipeline.main()
    assert result.value.code == 1 and calls == ["update_daily.py"]
    assert o.read_report(output, "parent", TARGETS, 1, 2)["results"] == receipt_rows()
    with pytest.raises(ValueError):
        o.read_report(output, "parent", TARGETS, 1)
    assert "PROGRESS:100" not in capsys.readouterr().out


@pytest.mark.parametrize("bad", ["id", "missing", "duplicate", "version", "rateLeak", "utc", "naive", "oversize", "exit"])
def test_v2_reader_refuses_lost_or_forged_attestations(tmp_path, bad):
    p = tmp_path / "v2.json"
    o.write_report(p, "new", TARGETS, receipt_rows(), 2)
    doc = json.loads(p.read_bytes())
    code = 1
    if bad == "id": doc["invocation"] = "old"
    if bad == "missing": doc["results"].pop()
    if bad == "duplicate": doc["results"][3] = doc["results"][0]
    if bad == "version": doc["version"] = 3
    if bad == "rateLeak": doc["results"][0]["rateLimit"] = doc["results"][1]["rateLimit"]
    if bad == "utc": doc["results"][1]["rateLimit"]["notBeforeUtc"] = "2026-02-30T00:00:00Z"
    if bad == "naive": doc["results"][1]["rateLimit"]["notBeforeUtc"] = "2026-12-20T00:00:00"
    if bad == "exit": code = 0
    raw = json.dumps(doc)
    if bad == "oversize": raw += " " * o.report_bound(len(TARGETS), 2)
    p.write_text(raw, encoding="utf-8")
    with pytest.raises(ValueError):
        o.read_report(p, "new", TARGETS, code, 2)


def test_v2_empty_and_metadata_only_do_not_need_new_worker_evidence(tmp_path):
    p = tmp_path / "terminal.json"
    for targets, rows in (([], []), (["AAA"], [o.result_entry("AAA", "MetadataOnly", version=2)])):
        o.write_report(p, "fixture", targets, rows, 2)
        assert o.read_report(p, "fixture", targets, 0, 2)["results"] == rows


def test_v2_producer_never_publishes_an_oversized_receipt(tmp_path):
    path = tmp_path / "result.json"
    with pytest.raises(ValueError):
        o.write_report(path, "x" * o.report_bound(len(TARGETS), 2), TARGETS, receipt_rows(), 2)
    assert not path.exists() and not list(tmp_path.iterdir())
