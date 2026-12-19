"""Imported user series are never a sync target of the vendor scripts (update_daily.py, update_metadata.py, update_pipeline.py).

Runs the real scripts of StockAnalyzer.Python with ``--ticker`` naming a user series (reserved prefix; update_daily.py also the registry) in a temporary data folder
(SA_DATA_ROOT), and the pipeline next to stub sub-scripts. Nothing may be fetched, written or started for a user series, and the exit code stays 0.
"""
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

PYTHON_DIR = Path(__file__).resolve().parents[3] / "StockAnalyzer.Python"
sys.path.insert(0, str(PYTHON_DIR))

import user_series_guard as guard  # noqa: E402


def run(script_dir, script, args, env):
    process = subprocess.run([sys.executable, str(Path(script_dir) / script), *args], cwd=script_dir, env=env,
                             capture_output=True, text=True, encoding="utf-8", timeout=120)
    return process.returncode, process.stdout + process.stderr


def listing(folder):
    return sorted(str(p.relative_to(folder)) for p in Path(folder).rglob("*") if p.is_file())


def main():
    problems = guard.check_contract(guard._CONTRACT)
    assert not problems, problems

    work = Path(tempfile.mkdtemp(prefix="sa_us_guard_"))
    try:
        daily = work / "Data" / "Daily"
        config = work / "Data" / "Config"
        config.mkdir(parents=True)
        (config / guard.REGISTRY_FILE_NAME).write_text(
            json.dumps({"schemaVersion": 1, "series": [{"symbol": "LEGACYIDX"}]}), encoding="utf-8")
        env = dict(os.environ, SA_DATA_ROOT=str(daily), PYTHONDONTWRITEBYTECODE="1", PYTHONIOENCODING="utf-8")

        # 1. the guard itself: prefix, registry, canonical form, mixed lists in order
        registry = guard.read_registry_symbols(daily)
        assert guard.is_user_series("USR-A") and guard.is_user_series("usr.a") and guard.is_user_series("  usr-a ")
        assert guard.is_user_series("LEGACYIDX", registry) and guard.is_user_series("legacyidx", registry), "registry-listed symbol"
        assert not guard.is_user_series("LEGACYIDX"), "without a registry the prefix is the only test"
        assert not guard.is_user_series("AAPL") and not guard.is_user_series("USRX") and not guard.is_user_series("")
        assert guard.split_user_series(["AAPL", "USR-B", "legacyidx", "MSFT"], daily) == (["AAPL", "MSFT"], ["USR-B", "legacyidx"])

        # 2. an unreadable registry leaves the prefix as the only test (fail closed), and it is not an error
        (config / guard.REGISTRY_FILE_NAME).write_text("{ not json", encoding="utf-8")
        assert guard.is_user_series("USR-A") and not guard.is_user_series("LEGACYIDX", guard.read_registry_symbols(daily))
        (config / guard.REGISTRY_FILE_NAME).write_text(
            json.dumps({"schemaVersion": 1, "series": [{"symbol": "LEGACYIDX"}]}), encoding="utf-8")

        # 3. Real code and both default/override roots are isolated together.
        isolated_scripts = work / "StockAnalyzer.Python"
        isolated_scripts.mkdir()
        for name in ("update_daily.py", "update_metadata.py", "data_provider.py", "sync_outcome.py", "symbol_validator.py",
                     "symbol_contract.json", "user_series_guard.py", "user_series_contract.json", "pair_daily_basis_evidence.py"):
            shutil.copy(PYTHON_DIR / name, isolated_scripts / name)
        for script, ticker in (("update_daily.py", "USR-A"), ("update_daily.py", "LEGACYIDX"), ("update_daily.py", "usr.a,USR-B"),
                               ("update_metadata.py", "USR-A"), ("update_metadata.py", "usr.b")):
            before = listing(work)
            code, output = run(isolated_scripts, script, ["--ticker", ticker], env)
            assert code == 0, (script, ticker, code, output)
            assert "user series" in output, (script, ticker, output)
            assert listing(work) == before, (script, ticker, listing(work))

        # 4. update_pipeline.py next to stub sub-scripts: never starts a stub for a user series, passes only the others on
        stubs = work / "pipeline"
        stubs.mkdir()
        for name in ("update_pipeline.py", "symbol_validator.py", "symbol_contract.json", "user_series_guard.py", "user_series_contract.json", "sync_outcome.py"):
            shutil.copy(PYTHON_DIR / name, stubs / name)
        (stubs / "update_daily.py").write_text(
            "import argparse, sys\n"
            "from sync_outcome import add_report_arguments, read_targets, result_entry, write_report\n"
            "p=argparse.ArgumentParser(); p.add_argument('--ticker'); add_report_arguments(p)\n"
            "args, _ = p.parse_known_args(); targets = read_targets(args.targets_path)\n"
            "assert [args.ticker] == targets\n"
            "print(' '.join(sys.argv[1:]), file=open(sys.argv[0] + '.args', 'a'))\n"
            "write_report(args.result_path, args.invocation_id, targets, [result_entry(t, 'Published') for t in targets])\n",
            encoding="utf-8")
        (stubs / "update_metadata.py").write_text(
            "import sys\nprint(' '.join(sys.argv[1:]), file=open(sys.argv[0] + '.args', 'a'))\n", encoding="utf-8")

        code, output = run(stubs, "update_pipeline.py", ["--ticker", "USR-A", "--force-metadata"], env)
        assert code == 0, output
        assert "PROGRESS:100" in output, output
        assert not (stubs / "update_daily.py.args").exists() and not (stubs / "update_metadata.py.args").exists(), "no sub-script may start"

        code, output = run(stubs, "update_pipeline.py", ["--ticker", "AAPL,USR-A", "--force-metadata"], env)
        assert code == 0, output
        assert (stubs / "update_daily.py.args").read_text(encoding="utf-8").split()[:2] == ["--ticker", "AAPL"], output
        assert "--force-metadata" in (stubs / "update_daily.py.args").read_text(encoding="utf-8").split(), output
        assert not (stubs / "update_metadata.py.args").exists(), "metadata belongs to the admitted daily child"

        (stubs / "update_daily.py.args").unlink()
        code, output = run(stubs, "update_pipeline.py", ["--ticker", "MSFT"], env)
        assert code == 0 and (stubs / "update_daily.py.args").read_text(encoding="utf-8").split()[:2] == ["--ticker", "MSFT"], output
    finally:
        shutil.rmtree(work, ignore_errors=True)

    print("user series guard: PASS")


if __name__ == "__main__":
    main()
