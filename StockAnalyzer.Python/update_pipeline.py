import os
import sys
import subprocess
import logging
import argparse
import threading
import tempfile
import uuid
import json
from sync_outcome import (add_report_arguments, read_report, write_report, result_entry, load_config_tickers,
                          VERSION, RECEIPT_VERSION, INCOMPLETE, UNKNOWN, report_exit_code,
                          market_roots, request_targets, split_sync_targets, validate_forced_metadata_scope, validate_stage_owner, STAGE_CHILD_PID)
from user_series_guard import split_user_series, warn_protected

# Setup Logging
logging.basicConfig(
    level=logging.INFO,
    format='%(asctime)s - [%(levelname)s] - %(message)s',
    handlers=[logging.StreamHandler(sys.stdout)]
)


def _terminate_process_tree(process):
    """Best-effort termination of a timed-out child process."""
    try:
        if process.poll() is None:
            process.kill()
    except OSError:
        pass


def run_script(script_name, start_progress, end_progress, ticker=None, extra_args=None, timeout_seconds=None, terminal=None,
               child_pid_path=None):
    """
    Runs a python script and reports progress based on the range provided.
    Enforces an optional wall-clock timeout across stdout streaming and process exit.
    """
    script_path = os.path.join(os.path.dirname(__file__), script_name)
    if not os.path.exists(script_path):
        logging.error(f"Script not found: {script_path}")
        return False

    logging.info(f"Starting {script_name}...")
    print(f"PROGRESS:{start_progress}")
    sys.stdout.flush()

    process = None
    timer = None
    timed_out = threading.Event()
    try:
        cmd = [sys.executable, script_path]
        if ticker:
            cmd.extend(["--ticker", ticker])
        if extra_args:
            cmd.extend(extra_args)

        # Use Popen to stream output line-by-line to avoid deadlocks and buffer issues
        # Redirect stderr to stdout so we only have to drain one pipe.
        process = subprocess.Popen(
            cmd,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            bufsize=1
        )

        if child_pid_path is not None:
            with open(child_pid_path, "x", encoding="ascii") as stream:
                stream.write(str(process.pid))

        if timeout_seconds is not None:
            def _on_timeout():
                timed_out.set()
                _terminate_process_tree(process)

            timer = threading.Timer(timeout_seconds, _on_timeout)
            timer.daemon = True
            timer.start()

        # Monitor stdout (which now includes stderr)
        if process.stdout:
            for line in process.stdout:
                if timed_out.is_set():
                    break
                line = line.strip()
                if line:
                    if line.startswith("SA_WARN:"):
                        # Preserve structured rate-limit/timeout warnings on stderr for C# log promotion.
                        print(line, file=sys.stderr, flush=True)
                    else:
                        # Logs from sub-scripts are forwarded to our own stdout
                        # which is then captured by the C# service.
                        print(f"[{script_name}] {line}")
                        sys.stdout.flush()

        # Wait for completion
        process.wait(timeout=timeout_seconds if timeout_seconds is not None and not timed_out.is_set() else 5)

        if timed_out.is_set():
            logging.error(f"Timeout running {script_name} after {timeout_seconds}s.")
            return False

        if terminal is not None:
            path, invocation, targets, *versions = terminal
            version = versions[0] if versions else VERSION
            document = read_report(path, invocation, targets, process.returncode, version)
            cases = {"Published", "NoUpdate", "Protected", "RejectedInvalidVendorData"}
            if version == RECEIPT_VERSION:
                cases.update((INCOMPLETE, UNKNOWN))
            if any(r["status"] not in cases for r in document["results"]):
                raise ValueError("Non-daily outcome from the daily child")
            if process.returncode == 0:
                print(f"PROGRESS:{end_progress}", flush=True)
            return document

        if process.returncode != 0:
            logging.error(f"Error running {script_name}. See logs above for details.")
            return False

        logging.info(f"Finished {script_name}.")
        print(f"PROGRESS:{end_progress}")
        sys.stdout.flush()
        return True
    except subprocess.TimeoutExpired:
        timed_out.set()
        if process is not None:
            _terminate_process_tree(process)
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                pass
        logging.error(f"Timeout waiting for {script_name} after {timeout_seconds}s.")
        return False
    except Exception as e:
        if process is not None:
            _terminate_process_tree(process)
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                pass
        logging.error(f"Execution failed for {script_name}: {e}")
        return False
    finally:
        if timer is not None:
            timer.cancel()
        if process is not None and process.stdout is not None:
            try:
                process.stdout.close()
            except OSError:
                pass

def main():
    parser = argparse.ArgumentParser(description="Data Update Pipeline")
    parser.add_argument("--ticker", "-t", type=str, help="Specific ticker to update.")
    parser.add_argument("--force-metadata", action="store_true", help="Force refresh of ticker metadata.")
    parser.add_argument("--impute-missing", action="store_true", help="Enable estimation/imputation of missing metadata indicators.")
    parser.add_argument("--skip-daily", action="store_true", help="Skip daily data update subscript entirely.")
    parser.add_argument("--delay", type=float, default=None, help="Delay seconds between ticker updates.")
    parser.add_argument("--start-period", type=int, default=5, help="Lookback period in years if no existing data.")
    parser.add_argument("--full-history", action="store_true", help="Download max period if no existing data.")
    parser.add_argument("--force-period", action="store_true", help="Force download anew within lookback period range without incremental sync.")
    parser.add_argument("--timeout", type=float, default=None, help="Optional per-step timeout in seconds.")
    parser.add_argument("--trim-latest-bars", type=int, default=0)
    parser.add_argument("--candidate-output-dir", type=str, default=None,
                        help="Isolated directory for staged daily candidate Parquet output in broker-managed mode.")
    add_report_arguments(parser)
    args = parser.parse_args()
    version = args.result_version
    validate_stage_owner(parser, args)
    if bool(args.result_path) != bool(args.invocation_id):
        parser.error("result path and invocation ID must be paired")
    if args.trim_latest_bars < 0:
        parser.error("--trim-latest-bars must be non-negative")

    if args.timeout is not None and args.timeout <= 0:
        parser.error("--timeout must be positive.")

    try:
        config_path = os.path.join(os.path.dirname(__file__), "tickers.json")
        targets = request_targets(args.ticker, lambda: load_config_tickers(config_path), args.targets_path,
                                  args.result_path, args.invocation_id)
        daily_root, default_metadata_root = market_roots(__file__)
        if not args.skip_daily:
            kept, protected = split_sync_targets(targets, daily_root, default_metadata_root if args.force_metadata else None)
            if args.force_metadata:
                validate_forced_metadata_scope(args.ticker, kept)
    except (ValueError, OSError) as e:
        parser.error(str(e))

    if not args.skip_daily:
        warn_protected("update_pipeline.py", protected)
        if not kept:
            if args.result_path:
                write_report(args.result_path, args.invocation_id, targets, [result_entry(t, "Protected", version=version) for t in targets], version)
            print("PROGRESS:100", flush=True)
            return
        print("PROGRESS:0", flush=True)
        # If C# supplied an invocation-owned path, all child report stages live underneath it.
        caller_dir = os.path.dirname(os.path.abspath(args.result_path)) if args.result_path else None
        with tempfile.TemporaryDirectory(prefix="sa-daily-result-", dir=caller_dir) as private:
            child_path = os.path.join(private, "result.json")
            child_targets = os.path.join(private, "targets.json")
            child_scope = kept if args.ticker is not None else targets
            with open(child_targets, "w", encoding="utf-8") as stream:
                json.dump(child_scope, stream)
            invocation = args.invocation_id if args.stage_reservation else uuid.uuid4().hex
            daily_args = ["--result-path", child_path, "--invocation-id", invocation, "--targets-path", child_targets,
                          "--start-period", str(args.start_period), "--trim-latest-bars", str(args.trim_latest_bars)]
            if version == RECEIPT_VERSION:
                daily_args.extend(["--result-version", str(version)])
            for flag, enabled in (("--full-history", args.full_history), ("--force-period", args.force_period),
                                  ("--force-metadata", args.force_metadata), ("--impute-missing", args.impute_missing)):
                if enabled:
                    daily_args.append(flag)
            if args.delay is not None:
                daily_args.extend(["--delay", str(args.delay)])
            if args.stage_reservation:
                daily_args.extend(["--stage-reservation", args.stage_reservation])
            if args.candidate_output_dir:
                daily_args.extend(["--candidate-output-dir", args.candidate_output_dir])
            # Config stays an unbounded file snapshot. Only an explicit request is passed as ticker text.
            child_ticker = ",".join(kept) if args.ticker is not None else None
            ownership = {} if args.stage_reservation is None else {
                "child_pid_path": os.path.join(os.path.dirname(args.stage_reservation), STAGE_CHILD_PID)}
            child_terminal = (child_path, invocation, child_scope)
            if version == RECEIPT_VERSION:
                child_terminal += (version,)
            document = run_script("update_daily.py", 15, 100, child_ticker, daily_args, timeout_seconds=args.timeout,
                                  terminal=child_terminal, **ownership)
            if not isinstance(document, dict):
                raise SystemExit(1)
            by_symbol = {r["symbol"]: r for r in document["results"]}
            if args.ticker is not None:
                by_symbol.update((t, result_entry(t, "Protected", version=version)) for t in protected)
            results = [by_symbol[t] for t in targets]
            if args.result_path:
                write_report(args.result_path, args.invocation_id, targets, results, version)
            if report_exit_code(results):
                raise SystemExit(1)
            logging.info("Pipeline completed successfully.")
            print("PROGRESS:100", flush=True)
            return

    # Independent no-daily route retains its historical metadata/protection behavior.
    # An omitted --ticker was never expanded into the Daily config for the standalone metadata command.
    kept, protected = split_user_series(targets) if args.ticker is not None else (targets, [])
    warn_protected("update_pipeline.py", protected)
    if protected and not kept:
        if args.result_path:
            write_report(args.result_path, args.invocation_id, targets, [result_entry(t, "Protected", version=version) for t in targets], version)
        print("PROGRESS:100", flush=True)
        return
    if args.ticker:
        args.ticker = ",".join(kept)

    print("PROGRESS:0")
    sys.stdout.flush()

    # Step 1: Update Metadata (0% -> 10%) - Only if forced
    if args.force_metadata:
        metadata_extra_args = []
        if args.impute_missing:
            metadata_extra_args.append("--impute-missing")
        if not run_script("update_metadata.py", 5, 10, args.ticker, metadata_extra_args, timeout_seconds=args.timeout):
            logging.error("Pipeline failed at update_metadata.py")
            if version == RECEIPT_VERSION and args.result_path and targets:
                results = [result_entry(t, "Protected" if t in protected else UNKNOWN, version=version) for t in targets]
                write_report(args.result_path, args.invocation_id, targets, results, version)
            sys.exit(1)

    logging.info("Skipping update_daily.py as requested by --skip-daily")

    if args.result_path:
        write_report(args.result_path, args.invocation_id, targets,
                     [result_entry(t, "Protected" if t in protected else "MetadataOnly" if args.force_metadata else "NothingToDo",
                                   version=version) for t in targets], version)
    logging.info("Pipeline completed successfully.")
    print("PROGRESS:100")
    sys.stdout.flush()

if __name__ == "__main__":
    main()
