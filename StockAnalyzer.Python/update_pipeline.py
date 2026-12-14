import os
import sys
import subprocess
import logging
import argparse
import threading
from symbol_validator import is_well_formed_ticker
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


def run_script(script_name, start_progress, end_progress, ticker=None, extra_args=None, timeout_seconds=None):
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
    args = parser.parse_args()

    if args.timeout is not None and args.timeout <= 0:
        parser.error("--timeout must be positive.")

    if args.ticker:
        for t in args.ticker.split(","):
            if not is_well_formed_ticker(t):
                logging.error(f"Invalid ticker in --ticker: {t!r}")
                sys.exit(1)

        # An imported user series is never a sync target. When nothing else was asked for the pipeline has nothing to do and succeeds. The pipeline knows no data folder, so it judges by the reserved prefix (the registry lists only prefixed symbols); the scripts it starts read the registry themselves.
        kept, protected = split_user_series([t for t in args.ticker.split(",") if t.strip()])
        warn_protected("update_pipeline.py", protected)
        if protected:
            if not kept:
                print("PROGRESS:100")
                sys.stdout.flush()
                return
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
            sys.exit(1)

    # Step 2: Update Daily Data (10% -> 100%)
    # Weekly and monthly timeframes are generated authoritatively in C# (TimeFrameParquetGenerator).
    daily_failed = False
    if not args.skip_daily:
        daily_extra_args = []
        if args.delay is not None:
            daily_extra_args.extend(["--delay", str(args.delay)])
        if args.start_period:
            daily_extra_args.extend(["--start-period", str(args.start_period)])
        if args.full_history:
            daily_extra_args.append("--full-history")
        if args.force_period:
            daily_extra_args.append("--force-period")

        if not run_script("update_daily.py", 15, 100, args.ticker, daily_extra_args, timeout_seconds=args.timeout):
            logging.error("update_daily.py failed")
            daily_failed = True
    else:
        logging.info("Skipping update_daily.py as requested by --skip-daily")

    if daily_failed:
        logging.error("Pipeline failed at update_daily.py")
        sys.exit(1)

    logging.info("Pipeline completed successfully.")
    print("PROGRESS:100")
    sys.stdout.flush()

if __name__ == "__main__":
    main()
