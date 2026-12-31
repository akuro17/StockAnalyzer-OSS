import sys
import json
import argparse
import signal
import stat
import tempfile
import time
import math
import os
import re
import threading
import pyarrow as pa

# Dynamic import for Windows-specific modules
IS_WINDOWS = sys.platform == 'win32'
if not IS_WINDOWS:
    import socket

# Protocol / lifecycle SSoT constants (mirrored by C# PythonIpcLimits)
IPC_PROTOCOL_VERSION = 1
MAX_UNIX_SOCKET_PATH_BYTES = 103
PARENT_POLL_INTERVAL_SECONDS = 0.5
ORPHAN_SHUTDOWN_GRACE_SECONDS = 3.0
ORPHAN_EXIT_CODE = 71

# Bytes requested per read() on the Windows byte-stream pipe.
PIPE_READ_CHUNK_SIZE = 65536
MAX_LINE_BYTES = 16 * 1024 * 1024       # 16 MiB
MAX_TRANSFER_BYTES = 256 * 1024 * 1024  # 256 MiB
MAX_TRANSFER_ROWS = 100000
MAX_TRANSFER_COLUMNS = 32

MIN_WINDOW_SIZE = 4
MAX_WINDOW_SIZE = 4096
MIN_TOP_K = 1
MAX_TOP_K = 100
MIN_FUTURE_STEPS = 1
MAX_FUTURE_STEPS = 500
MIN_QUERY_LENGTH = 2
MAX_QUERY_LENGTH = 1000
MIN_LOOKBACK = 0
MAX_LOOKBACK = 50000
MIN_WARPING_RADIUS = -1
MAX_WARPING_RADIUS = 500
MIN_THRESHOLD = 0.0
MAX_THRESHOLD = 1.0

_PIPE_NAME_PATTERN = re.compile(r"^[A-Za-z0-9_.-]{1,64}$")


def write_all(pipe, data):
    """Write every byte of data to an unbuffered binary stream, repeating on partial writes."""
    view = memoryview(data)
    offset = 0
    while offset < len(view):
        written = pipe.write(view[offset:])
        if not written:
            raise IOError("Pipe write made no progress (connection closed).")
        offset += written


def read_line(pipe, cursor):
    """Read one LF-terminated frame from a byte-stream pipe.

    cursor is a per-connection bytearray holding bytes already read past the previous frame.
    Returns the frame without its LF (and a preceding CR), or None on clean EOF with no pending bytes.
    Raises IOError if EOF arrives in the middle of a frame.
    """
    while True:
        newline_index = cursor.find(b'\n')
        if newline_index > MAX_LINE_BYTES or (newline_index < 0 and len(cursor) > MAX_LINE_BYTES):
            raise IOError(f"Frame exceeded maximum line limit ({MAX_LINE_BYTES} bytes)")
        if newline_index >= 0:
            line = bytes(cursor[:newline_index])
            del cursor[:newline_index + 1]
            if line.endswith(b'\r'):
                line = line[:-1]
            return line
        chunk = pipe.read(PIPE_READ_CHUNK_SIZE)
        if not chunk:
            if cursor:
                raise IOError("Incomplete frame received before end of stream.")
            return None
        cursor.extend(chunk)


def read_some(pipe, cursor, size):
    """Return up to size bytes, consuming bytes already held in cursor before reading the pipe."""
    if cursor:
        data = bytes(cursor[:size])
        del cursor[:size]
        return data
    data = pipe.read(size)
    if not data:
        raise IOError("Connection closed by peer.")
    return data


def read_line_uds(conn, cursor):
    """Read one LF-terminated frame from a Unix domain socket using chunk buffering."""
    while True:
        newline_index = cursor.find(b'\n')
        if newline_index > MAX_LINE_BYTES or (newline_index < 0 and len(cursor) > MAX_LINE_BYTES):
            raise IOError(f"Frame exceeded maximum line limit ({MAX_LINE_BYTES} bytes)")
        if newline_index >= 0:
            line = bytes(cursor[:newline_index])
            del cursor[:newline_index + 1]
            if line.endswith(b'\r'):
                line = line[:-1]
            return line
        try:
            chunk = conn.recv(PIPE_READ_CHUNK_SIZE)
        except Exception as e:
            if cursor:
                raise IOError(f"Socket read error with incomplete frame: {e}")
            return None
        if not chunk:
            if cursor:
                raise IOError("Incomplete frame received before end of stream.")
            return None
        cursor.extend(chunk)


def read_some_uds(conn, cursor, size):
    """Return up to size bytes, consuming bytes already held in cursor before reading socket."""
    if cursor:
        data = bytes(cursor[:size])
        del cursor[:size]
        return data
    data = conn.recv(size)
    if not data:
        raise IOError("Connection closed by peer.")
    return data


def validate_pipe_name(pipe_name):
    """Validate pipe name to prevent directory traversal and arbitrary file unlinking."""
    if not isinstance(pipe_name, str) or not _PIPE_NAME_PATTERN.fullmatch(pipe_name):
        raise ValueError(f"Invalid pipe name: {pipe_name!r}")
    if os.path.basename(pipe_name) != pipe_name or ".." in pipe_name or "/" in pipe_name or "\\" in pipe_name:
        raise ValueError(f"Pipe name contains path traversal segments: {pipe_name!r}")
    return pipe_name


def _validate_unix_esc04b_directory(dir_path, euid, require_mode_0700=True, require_owner=True):
    """Validate an existing Unix directory under ESC-04 B (directory, non-symlink, UID, mode 0700)."""
    st = os.lstat(dir_path)
    if stat.S_ISLNK(st.st_mode):
        raise PermissionError(f"Unix IPC path must not traverse a symbolic link: {dir_path!r}")
    if not stat.S_ISDIR(st.st_mode):
        raise PermissionError(f"Unix IPC base path is not a directory: {dir_path!r}")
    if require_owner and st.st_uid != euid:
        raise PermissionError(f"Unix IPC directory is not owned by the current effective user: {dir_path!r}")
    if require_mode_0700 and stat.S_IMODE(st.st_mode) != 0o700:
        raise PermissionError(f"Unix IPC directory permissions must be exact mode 0700: {dir_path!r}")
    return st


def _is_valid_unix_abs_path(path):
    return (
        isinstance(path, str)
        and len(path) > 0
        and path == path.strip()
        and "\x00" not in path
        and "\\" not in path
        and path.startswith("/")
    )


def validate_unix_socket_path(socket_path, environ=None, euid=None, temp_dir=None):
    """Validate an explicit shared Unix domain socket path against ESC-04 B and length/ownership rules.

    Never assumes or infers a path from a named-pipe basename, never falls back when XDG_RUNTIME_DIR is
    present and invalid/malformed, and never deletes a pre-existing or foreign socket/file.
    """
    if IS_WINDOWS:
        raise RuntimeError("Unix domain socket validation is only supported on Unix platforms.")
    if euid is None:
        euid = os.geteuid()
    if environ is None:
        environ = os.environ

    if not _is_valid_unix_abs_path(socket_path):
        raise ValueError(f"Unix IPC socket path must be a trimmed absolute POSIX path: {socket_path!r}")
    if len(socket_path.encode("utf-8")) > MAX_UNIX_SOCKET_PATH_BYTES:
        raise ValueError(f"Unix IPC socket path exceeds {MAX_UNIX_SOCKET_PATH_BYTES} UTF-8 bytes.")

    parent_dir = os.path.dirname(socket_path)
    if not parent_dir or not os.path.lexists(parent_dir):
        raise PermissionError(f"Unix IPC socket directory does not exist: {parent_dir!r}")
    _validate_unix_esc04b_directory(parent_dir, euid, require_mode_0700=True, require_owner=True)

    # ESC-04 B: when XDG_RUNTIME_DIR is present, invalid/malformed/unverified MUST fail closed without OS temp fallback.
    if "XDG_RUNTIME_DIR" in environ:
        xdg_dir = environ["XDG_RUNTIME_DIR"]
        if not _is_valid_unix_abs_path(xdg_dir) or not os.path.lexists(xdg_dir):
            raise PermissionError("XDG_RUNTIME_DIR is present but empty, malformed, or missing.")
        _validate_unix_esc04b_directory(xdg_dir, euid, require_mode_0700=True, require_owner=True)
        real_xdg = os.path.realpath(xdg_dir)
        real_parent = os.path.realpath(parent_dir)
        if os.path.commonpath([real_parent, real_xdg]) != real_xdg:
            raise PermissionError("Unix IPC socket path must stay inside validated XDG_RUNTIME_DIR.")
    else:
        resolved_temp = temp_dir if temp_dir is not None else tempfile.gettempdir()
        if not _is_valid_unix_abs_path(resolved_temp) or not os.path.lexists(resolved_temp):
            raise PermissionError("OS temporary root is unavailable for Unix IPC fallback.")
        _validate_unix_esc04b_directory(resolved_temp, euid, require_mode_0700=False, require_owner=False)
        real_temp = os.path.realpath(resolved_temp)
        real_parent = os.path.realpath(parent_dir)
        if os.path.commonpath([real_parent, real_temp]) != real_temp or real_parent == real_temp:
            raise PermissionError("Unix IPC socket fallback requires a verified 0700 subdirectory under OS temp.")

    if os.path.lexists(socket_path):
        raise FileExistsError(f"Refusing to overwrite or unlink existing Unix IPC path: {socket_path!r}")

    return socket_path


def close_owned_unix_endpoint(conn, server_socket, socket_path, bound_dev_ino):
    """Close owned socket descriptors and unlink only the exact socket inode bound by this process."""
    for handle in (conn, server_socket):
        if handle is not None:
            try:
                handle.close()
            except Exception:
                pass
    if socket_path and bound_dev_ino is not None:
        try:
            st = os.lstat(socket_path)
            if (
                stat.S_ISSOCK(st.st_mode)
                and not stat.S_ISLNK(st.st_mode)
                and st.st_uid == os.geteuid()
                and (st.st_dev, st.st_ino) == bound_dev_ino
            ):
                os.unlink(socket_path)
        except FileNotFoundError:
            pass
        except Exception:
            pass


def get_uds_socket_path(pipe_name):
    """Deprecated pipe-to-socket inference is disabled under M04; Unix endpoints require explicit --socket."""
    raise PermissionError("Implicit named-pipe-to-Unix-socket inference is disabled; supply explicit --socket.")


# Sakoe-Chiba radius meaning "unconstrained"; must match C# DtwMath.UnconstrainedRadius.
DTW_UNCONSTRAINED_RADIUS = -1


def _dtw_distance_1d(x, y, sakoe_chiba_radius=DTW_UNCONSTRAINED_RADIUS):
    """Pure-Python DTW distance between two 1-D sequences.

    Returns sqrt(D(m, n)) where D is the accumulated squared point distance along the optimal
    warping path (same definition as the C# DtwMath.Calculate). sakoe_chiba_radius == -1 means
    unconstrained, 0 means diagonal only; otherwise cells farther than the radius from the (scaled)
    diagonal are excluded. The shorter sequence is used as the column dimension (as in C#).
    x and y may be shaped (m,) or (m, 1).
    """
    import numpy as np

    xs = np.asarray(x, dtype=float).ravel().tolist()
    ys = np.asarray(y, dtype=float).ravel().tolist()
    if len(xs) == 0 or len(ys) == 0:
        raise ValueError("DTW input sequences must not be empty.")
    if sakoe_chiba_radius < DTW_UNCONSTRAINED_RADIUS:
        raise ValueError("sakoe_chiba_radius must be >= %d." % DTW_UNCONSTRAINED_RADIUS)
    if len(xs) < len(ys):
        xs, ys = ys, xs
    m, n = len(xs), len(ys)

    inf = float('inf')
    banded = sakoe_chiba_radius != DTW_UNCONSTRAINED_RADIUS

    prev = [inf] * n
    prev[0] = (xs[0] - ys[0]) ** 2
    for j in range(1, n):
        if banded and j > sakoe_chiba_radius:
            break
        prev[j] = prev[j - 1] + (xs[0] - ys[j]) ** 2

    for i in range(1, m):
        if banded:
            center = (i * (n - 1)) // max(m - 1, 1)
            j_start = max(0, center - sakoe_chiba_radius)
            j_end = min(n - 1, center + sakoe_chiba_radius)
        else:
            j_start = 0
            j_end = n - 1

        curr = [inf] * n
        xi = xs[i]
        for j in range(j_start, j_end + 1):
            best = prev[j]
            if j > 0:
                left = curr[j - 1]
                diag = prev[j - 1]
                if left < best:
                    best = left
                if diag < best:
                    best = diag
            curr[j] = (xi - ys[j]) ** 2 + best
        prev = curr

    return float(prev[n - 1] ** 0.5)


class OwnedChildHandle:
    """Wraps a child subprocess proven to be created/owned by this supervisor."""

    def __init__(self, proc, ownership_token):
        self._proc = proc
        self.ownership_token = ownership_token
        self._signaled = False

    def poll(self):
        return self._proc.poll()

    def signal_once(self):
        if self._signaled or self.poll() is not None:
            return False
        self._signaled = True
        self._proc.terminate()
        return True

    def kill_remaining(self):
        if self.poll() is not None:
            return False
        self._proc.kill()
        try:
            self._proc.wait(timeout=0.5)
        except Exception:
            pass
        return True


def _open_windows_parent_handle(parent_pid):
    import ctypes
    kernel32 = ctypes.windll.kernel32
    SYNCHRONIZE = 0x00100000
    handle = kernel32.OpenProcess(SYNCHRONIZE, False, int(parent_pid))
    return kernel32, handle


class OrphanShutdownSupervisor:
    """Monitors parent identity (500 ms) and unexpected EOF to execute one idempotent orphan shutdown -> exit 71."""

    def __init__(
        self,
        expected_parent_pid,
        *,
        poll_interval_seconds=PARENT_POLL_INTERVAL_SECONDS,
        grace_seconds=ORPHAN_SHUTDOWN_GRACE_SECONDS,
        getppid_fn=None,
        monotonic_fn=None,
        sleep_fn=None,
        exit_fn=None,
        is_windows=IS_WINDOWS,
        windows_probe=None,
    ):
        self.expected_parent_pid = int(expected_parent_pid)
        self.poll_interval_seconds = float(poll_interval_seconds)
        self.grace_seconds = float(grace_seconds)
        self._getppid = getppid_fn or os.getppid
        self._monotonic = monotonic_fn or time.monotonic
        self._sleep = sleep_fn or time.sleep
        self._exit = exit_fn or os._exit
        self._is_windows = is_windows
        self._windows_probe = windows_probe

        self._lock = threading.Lock()
        self._stop_event = threading.Event()
        self._ownership_token = object()
        self._owned_children = []
        self._endpoint_closers = []
        self._accepting_jobs = True
        self._normal_close = False
        self._transition_started = False
        self._signal_requested = False
        self._initial_verified = False

        self._win_kernel32 = None
        self._win_parent_handle = None
        self._win_open_attempted = False

    @property
    def accepting_jobs(self):
        return self._accepting_jobs

    @property
    def normal_close(self):
        return self._normal_close

    @property
    def transition_started(self):
        return self._transition_started

    def register_owned_child(self, proc):
        """Register an owned Popen-like process with proof token bound to this supervisor instance."""
        handle = OwnedChildHandle(proc, self._ownership_token)
        with self._lock:
            self._owned_children.append(handle)
        return handle

    def register_endpoint_closer(self, closer):
        with self._lock:
            self._endpoint_closers.append(closer)

    def stop_monitoring(self):
        self._stop_event.set()
        self._close_windows_handle()

    def _close_windows_handle(self):
        if self._win_parent_handle:
            try:
                self._win_kernel32.CloseHandle(self._win_parent_handle)
            except Exception:
                pass
            self._win_parent_handle = None

    def is_parent_alive(self):
        if self.expected_parent_pid <= 0:
            return False
        if not self._is_windows:
            return int(self._getppid()) == self.expected_parent_pid
        if self._windows_probe is not None:
            return bool(self._windows_probe(self.expected_parent_pid))
        if not self._win_open_attempted:
            self._win_open_attempted = True
            self._win_kernel32, self._win_parent_handle = _open_windows_parent_handle(self.expected_parent_pid)
        if not self._win_parent_handle:
            return False
        status = self._win_kernel32.WaitForSingleObject(self._win_parent_handle, 0)
        return status == 258  # WAIT_TIMEOUT (still running)

    def verify_initial_parent(self):
        if self._initial_verified:
            return True
        if not self.is_parent_alive():
            self.trigger_orphan_shutdown("initial_parent_mismatch")
            return False
        self._initial_verified = True
        return True

    def mark_normal_close(self):
        """Transition into normal negotiated close unless orphan shutdown has already started."""
        with self._lock:
            if self._transition_started:
                return False
            self._normal_close = True
            self._accepting_jobs = False
            self._stop_event.set()
            return True

    def request_signal_shutdown(self):
        """Signal-handler safe entry point: marks shutdown requested without acquiring locks."""
        self._signal_requested = True
        self._stop_event.set()

    def trigger_orphan_shutdown(self, reason="unexpected_eof"):
        """Execute at most one fail-closed shutdown sequence and exit with code 71."""
        with self._lock:
            if self._normal_close or self._transition_started:
                return False
            self._transition_started = True
            self._accepting_jobs = False
            self._stop_event.set()
            owned = [c for c in self._owned_children if c.ownership_token is self._ownership_token]
            closers = list(self._endpoint_closers)

        for child in owned:
            try:
                child.signal_once()
            except Exception:
                pass

        deadline = self._monotonic() + self.grace_seconds
        while any(child.poll() is None for child in owned):
            remaining = deadline - self._monotonic()
            if remaining <= 0:
                break
            self._sleep(min(0.05, remaining))

        for child in owned:
            if child.poll() is None:
                try:
                    child.kill_remaining()
                except Exception:
                    pass

        for closer in closers:
            try:
                closer()
            except Exception:
                pass

        for stream in (sys.stdout, sys.stderr):
            try:
                if stream is not None:
                    stream.flush()
            except Exception:
                pass

        self._close_windows_handle()
        self._exit(ORPHAN_EXIT_CODE)
        return True

    def shutdown_children_gracefully_for_normal_close(self):
        """Clean up any owned children when closing normally via negotiated shutdown."""
        with self._lock:
            owned = [c for c in self._owned_children if c.ownership_token is self._ownership_token]
        for child in owned:
            if child.poll() is None:
                try:
                    child.signal_once()
                except Exception:
                    pass
        deadline = self._monotonic() + self.grace_seconds
        while any(child.poll() is None for child in owned):
            remaining = deadline - self._monotonic()
            if remaining <= 0:
                break
            self._sleep(min(0.05, remaining))
        for child in owned:
            if child.poll() is None:
                try:
                    child.kill_remaining()
                except Exception:
                    pass

    def monitor_once(self):
        if self._normal_close or self._transition_started:
            return False
        if self._signal_requested:
            return self.trigger_orphan_shutdown("signal")
        if not self.is_parent_alive():
            return self.trigger_orphan_shutdown("parent_changed")
        return False

    def monitor_loop(self):
        if not self.verify_initial_parent():
            return
        while not self._stop_event.is_set():
            self._stop_event.wait(self.poll_interval_seconds)
            if self._normal_close or self._transition_started:
                break
            if self.monitor_once():
                break


def parent_monitor_loop(parent_pid, socket_path=None):
    """Compatibility wrapper running OrphanShutdownSupervisor at 500 ms cadence."""
    if int(parent_pid) <= 0:
        return
    supervisor = OrphanShutdownSupervisor(parent_pid)
    supervisor.monitor_loop()

def _require_int_in_range(args, key, default, min_val, max_val):
    value = args.get(key, default)
    if not isinstance(value, int) or isinstance(value, bool):
        raise ValueError(f"Parameter '{key}' must be an integer.")
    if value < min_val or value > max_val:
        raise ValueError(f"Parameter '{key}' must be between {min_val} and {max_val}.")
    return value


def _require_finite_float_in_range(args, key, default, min_val, max_val):
    value = args.get(key, default)
    if not isinstance(value, (int, float)) or isinstance(value, bool):
        raise ValueError(f"Parameter '{key}' must be a finite number.")
    result = float(value)
    if not math.isfinite(result) or result < min_val or result > max_val:
        raise ValueError(f"Parameter '{key}' must be finite and between {min_val} and {max_val}.")
    return result


def _read_transfer_buffer(read_pipe, size):
    """Read an exact byte payload directly into one preallocated bytearray without chunk concatenation copies."""
    buf = bytearray(size)
    mv = memoryview(buf)
    received = 0
    try:
        while received < size:
            to_read = min(PIPE_READ_CHUNK_SIZE, size - received)
            data_chunk = read_pipe(to_read)
            chunk_len = len(data_chunk)
            if chunk_len <= 0:
                raise IOError("Connection closed while reading Arrow transfer payload.")
            if chunk_len > size - received:
                raise IOError("Received more bytes than declared transfer size.")
            mv[received:received + chunk_len] = data_chunk
            received += chunk_len
    finally:
        mv.release()
    return buf


def _load_arrow_dataframe(buf):
    """Decode an Arrow IPC stream with strict column/row limits and zero-extra-copy buffer view."""
    reader = pa.ipc.open_stream(pa.py_buffer(buf))
    if len(reader.schema) > MAX_TRANSFER_COLUMNS:
        raise ValueError(f"Arrow table exceeds maximum column limit ({MAX_TRANSFER_COLUMNS}).")
    batches = []
    total_rows = 0
    for batch in reader:
        total_rows += batch.num_rows
        if total_rows > MAX_TRANSFER_ROWS:
            raise ValueError(f"Arrow table exceeds maximum row limit ({MAX_TRANSFER_ROWS}).")
        batches.append(batch)
    table = pa.Table.from_batches(batches, schema=reader.schema)
    del batches
    df = table.to_pandas()
    del table
    if 'Close' not in df.columns:
        raise ValueError("DataFrame must contain 'Close' column")
    return df


def _dispatch_command(method, args, global_df):
    """Validate and execute non-transfer JSON RPC methods cleanly without silent clamping."""
    response = {"status": "ok", "result": None}
    args_dict = {} if args is None else args
    if not isinstance(args_dict, dict):
        raise ValueError("Command 'args' must be a JSON object.")

    if method == "ping":
        response["result"] = "pong"
        return response

    if method == "calculate_fft_trend_filter":
        window_size = _require_int_in_range(args_dict, 'windowSize', 64, MIN_WINDOW_SIZE, MAX_WINDOW_SIZE)
        max_harmonics = window_size // 2 + 1
        num_harmonics = _require_int_in_range(args_dict, 'numHarmonics', 4, 1, max_harmonics)
        if global_df is None:
            response["status"] = "error"
            response["error"] = "No data available. Send data first."
            return response

        import numpy as np

        if 'High' in global_df.columns and 'Low' in global_df.columns:
            prices = (global_df['High'] + global_df['Low']) / 2.0
        else:
            prices = global_df['Close']
        prices = prices.values

        n = len(prices)
        trend = np.full(n, None, dtype=object)

        for i in range(window_size - 1, n):
            segment = prices[i - window_size + 1:i + 1]

            # No windowing, no detrend: unlike the FFT Cycle indicator, this
            # filter must retain the DC/trend component, and a Hanning
            # taper would suppress the very last sample we extract below.
            spectrum = np.fft.rfft(segment)
            filtered_spectrum = np.zeros_like(spectrum)
            filtered_spectrum[:num_harmonics] = spectrum[:num_harmonics]
            reconstructed = np.fft.irfft(filtered_spectrum, n=window_size)

            # Causal: only the last sample (this bar) is emitted, so no
            # future data leaks in and no repaint occurs as new bars
            # arrive -- the value at bar i depends only on prices up to i.
            trend[i] = float(reconstructed[-1])

        response["result"] = {
            "trend": [float(x) if x is not None else None for x in trend]
        }
        return response

    if method == "calculate_backtest_stats":
        import pandas as pd
        import numpy as np

        trades = args_dict.get('trades', [])
        if not trades:
            response["status"] = "error"
            response["error"] = "No trades provided."
            return response

        df_trades = pd.DataFrame(trades)
        if 'ProfitLoss' not in df_trades.columns:
            raise Exception("Trades must contain 'ProfitLoss' column")

        pnl = df_trades['ProfitLoss'].values
        cumulative_pnl = np.cumsum(pnl)
        peak = np.maximum.accumulate(cumulative_pnl)
        drawdown = peak - cumulative_pnl
        max_drawdown = float(np.max(drawdown)) if len(drawdown) > 0 else 0.0

        wins = df_trades[df_trades['ProfitLoss'] > 0]
        win_rate = float(len(wins) / len(df_trades)) if len(df_trades) > 0 else 0.0
        avg_profit = float(wins['ProfitLoss'].mean()) if len(wins) > 0 else 0.0
        losses = df_trades[df_trades['ProfitLoss'] <= 0]
        avg_loss = float(losses['ProfitLoss'].mean()) if len(losses) > 0 else 0.0
        profit_factor = float(abs(wins['ProfitLoss'].sum() / losses['ProfitLoss'].sum())) if len(losses) > 0 and losses['ProfitLoss'].sum() != 0 else float('inf')

        mean_pnl = np.mean(pnl)
        std_pnl = np.std(pnl)
        trade_sharpe = float(mean_pnl / std_pnl) if std_pnl != 0 else 0.0

        downside_pnl = pnl[pnl < 0]
        downside_std = np.std(downside_pnl) if len(downside_pnl) > 0 else 0.0
        trade_sortino = float(mean_pnl / downside_std) if downside_std != 0 else 0.0

        def safe_float(v):
            if pd.isna(v) or np.isinf(v):
                return None
            return float(v)

        response["result"] = {
            "TotalTrades": len(df_trades),
            "WinRate": safe_float(win_rate),
            "MaxDrawdown": safe_float(max_drawdown),
            "AverageProfit": safe_float(avg_profit),
            "AverageLoss": safe_float(avg_loss),
            "ProfitFactor": safe_float(profit_factor),
            "TradeSharpeRatio": safe_float(trade_sharpe),
            "TradeSortinoRatio": safe_float(trade_sortino),
            "TotalProfit": float(np.sum(pnl))
        }
        return response

    if method == "search_similar_patterns":
        lookback = _require_int_in_range(args_dict, 'lookback', 0, MIN_LOOKBACK, MAX_LOOKBACK)
        top_k = _require_int_in_range(args_dict, 'topK', 5, MIN_TOP_K, MAX_TOP_K)
        future_steps = _require_int_in_range(args_dict, 'futureSteps', 20, MIN_FUTURE_STEPS, MAX_FUTURE_STEPS)
        threshold = _require_finite_float_in_range(args_dict, 'threshold', 0.3, MIN_THRESHOLD, MAX_THRESHOLD)
        query_start_index = _require_int_in_range(args_dict, 'queryStartIndex', -1, -1, MAX_TRANSFER_ROWS)
        query_length = _require_int_in_range(args_dict, 'queryLength', 30, MIN_QUERY_LENGTH, MAX_QUERY_LENGTH)
        use_structural = args_dict.get('useStructural', False)
        if not isinstance(use_structural, bool):
            raise ValueError("Parameter 'useStructural' must be a boolean.")
        warping_radius = _require_int_in_range(
            args_dict,
            'warpingRadius',
            DTW_UNCONSTRAINED_RADIUS,
            MIN_WARPING_RADIUS,
            MAX_WARPING_RADIUS,
        )

        if global_df is None:
            response["status"] = "error"
            response["error"] = "No data available. Send data first."
            return response

        import numpy as np

        close = global_df['Close'].values.astype(float)
        n = len(close)

        if n < query_length + future_steps:
            response["status"] = "error"
            response["error"] = f"Insufficient data: need >= {query_length + future_steps} candles, got {n}"
            return response

        actual_q_start = query_start_index if query_start_index >= 0 else (n - query_length)
        actual_q_end = actual_q_start + query_length
        actual_q_start = max(0, min(actual_q_start, n - 1))
        actual_q_end = max(actual_q_start + 1, min(actual_q_end, n))
        query_length = actual_q_end - actual_q_start

        query = close[actual_q_start:actual_q_end]
        q_std = np.std(query)
        if q_std < 1e-10:
            q_std = 1.0
        query_z = ((query - np.mean(query)) / q_std).reshape(-1, 1)

        vol_full = None
        query_vol = 0.0
        if use_structural:
            supplied_vol = args_dict.get('volatility')
            if supplied_vol is not None and len(supplied_vol) == n:
                vol_full = np.asarray(supplied_vol, dtype=float)
                if np.all(np.isfinite(vol_full)):
                    query_vol = float(np.mean(vol_full[actual_q_start:actual_q_end]))
                else:
                    vol_full = None
            if vol_full is None:
                use_structural = False

        search_start = 0
        if lookback > 0:
            search_start = max(0, actual_q_start - lookback)
        search_end = actual_q_start - query_length

        if search_end <= search_start:
            response["result"] = {
                "patterns": [],
                "queryLength": query_length,
                "debug_info": f"q_s={actual_q_start} n={n} s={search_start} e={search_end} (No historical data before selection)",
            }
            return response

        candidates = []
        step = max(1, query_length // 4)
        for start in range(search_start, search_end, step):
            end = start + query_length
            segment = close[start:end]
            s_std = np.std(segment)
            if s_std < 1e-10:
                continue
            segment_z = ((segment - np.mean(segment)) / s_std).reshape(-1, 1)

            if warping_radius >= 0:
                dist = float(_dtw_distance_1d(query_z, segment_z, sakoe_chiba_radius=warping_radius))
            else:
                dist = float(_dtw_distance_1d(query_z, segment_z))
            rmse = dist / np.sqrt(query_length)

            if use_structural and vol_full is not None:
                seg_vol = float(np.mean(vol_full[start:end]))
                vol_ratio = max(query_vol, seg_vol) / max(min(query_vol, seg_vol), 1e-10)
                vol_penalty = np.log1p(vol_ratio - 1)
                rmse += vol_penalty * 0.1

            prob = float(np.exp(-rmse))
            if prob >= threshold or len(candidates) < top_k * 2:
                future_end = min(end + future_steps, n)
                future_raw = close[end:future_end].tolist()
                base_price = float(close[end - 1])
                future_pct = [round((p / base_price - 1.0) * 100, 4) for p in future_raw]

                candidates.append({
                    "distance": round(dist, 4),
                    "probability": round(prob, 4),
                    "startIndex": int(start),
                    "endIndex": int(end - 1),
                    "matchedPrices": [round(float(v), 4) for v in close[start:end]],
                    "futureRawPrices": [round(float(v), 4) for v in future_raw],
                    "futurePercentChange": future_pct
                })

        candidates.sort(key=lambda x: x["distance"])
        top_matches = candidates[:top_k]
        response["result"] = {
            "queryLength": query_length,
            "patterns": top_matches,
            "debug_info": f"scanned {len(candidates)} candidates. top matches: {len(top_matches)}"
        }
        return response

    response["status"] = "error"
    response["error"] = f"Unknown method: {method}"
    return response


def _verify_unix_peer_uid(conn, euid):
    """Best-effort peer UID check on accepted AF_UNIX connections (fails closed if credential mismatches)."""
    if hasattr(socket, "SO_PEERCRED"):
        import struct
        cred_size = struct.calcsize("3i")
        raw = conn.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, cred_size)
        _pid, peer_uid, _gid = struct.unpack("3i", raw)
        if peer_uid != euid:
            raise PermissionError(f"Rejected Unix IPC peer UID {peer_uid}; expected {euid}.")


def run_server(pipe_name=None, socket_path=None, expected_parent_pid=None, require_handshake=False):
    if IS_WINDOWS:
        if socket_path is not None:
            raise ValueError("--socket is only supported on Unix platforms.")
        if not pipe_name:
            raise ValueError("--pipe is required on Windows.")
        validate_pipe_name(pipe_name)
    else:
        if pipe_name is not None:
            raise ValueError("--pipe cannot be used on Unix; pass explicit --socket instead.")
        if not socket_path:
            raise ValueError("--socket is required on Unix platforms.")
        validate_unix_socket_path(socket_path)

    parent_pid = os.getppid() if expected_parent_pid is None else int(expected_parent_pid)
    supervisor = OrphanShutdownSupervisor(parent_pid)
    if not supervisor.verify_initial_parent():
        return

    if threading.current_thread() is threading.main_thread():
        def _on_signal(_signum, _frame):
            supervisor.request_signal_shutdown()

        for sig_name in ("SIGINT", "SIGTERM"):
            sig = getattr(signal, sig_name, None)
            if sig is not None:
                try:
                    signal.signal(sig, _on_signal)
                except Exception:
                    pass

    monitor_thread = threading.Thread(target=supervisor.monitor_loop, daemon=True)
    monitor_thread.start()

    print(f"Connecting to {'pipe: ' + pipe_name if IS_WINDOWS else 'socket: ' + socket_path}")

    # Global state to store the latest data
    global_df = None
    endpoint_lock = threading.Lock()
    endpoint_closed = False

    if IS_WINDOWS:
        full_pipe_name = f"\\\\.\\pipe\\{pipe_name}"
        try:
            # The .NET parent hosts a byte-mode NamedPipeServerStream; we connect as a plain file client.
            # Byte mode has no message boundaries: requests are LF-framed and binary payloads are size-prefixed
            # by the prepare_data_transfer request, so surplus bytes read past a frame stay in read_cursor.
            print(f"Connecting to {full_pipe_name}...")
            pipe_io = open(full_pipe_name, "r+b", buffering=0)
            read_cursor = bytearray()
            print("Connected!")

            def read_pipe(size):
                return read_some(pipe_io, read_cursor, size)

            def write_pipe(data):
                write_all(pipe_io, data)

            def close_pipe():
                nonlocal endpoint_closed
                with endpoint_lock:
                    if endpoint_closed:
                        return
                    endpoint_closed = True
                try:
                    pipe_io.close()
                except Exception:
                    pass

            supervisor.register_endpoint_closer(close_pipe)
        except Exception as e:
            print(f"Pipe error: {e}")
            supervisor.stop_monitoring()
            return
    else:
        server_socket = None
        conn = None
        bound_dev_ino = None
        euid = os.geteuid()

        def close_pipe():
            nonlocal endpoint_closed
            with endpoint_lock:
                if endpoint_closed:
                    return
                endpoint_closed = True
            close_owned_unix_endpoint(conn, server_socket, socket_path, bound_dev_ino)

        try:
            validate_unix_socket_path(socket_path, euid=euid)
            print(f"Binding private Unix domain socket at {socket_path}...")
            server_socket = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
            old_umask = os.umask(0o077) if hasattr(os, 'umask') else None
            try:
                server_socket.bind(socket_path)
            finally:
                if old_umask is not None:
                    os.umask(old_umask)
            st = os.lstat(socket_path)
            if not stat.S_ISSOCK(st.st_mode) or stat.S_ISLNK(st.st_mode) or st.st_uid != euid:
                raise PermissionError("Bound Unix IPC endpoint failed socket or ownership verification.")
            bound_dev_ino = (st.st_dev, st.st_ino)
            supervisor.register_endpoint_closer(close_pipe)

            server_socket.listen(1)
            conn, _addr = server_socket.accept()
            _verify_unix_peer_uid(conn, euid)
            read_cursor = bytearray()
            print("Connected via UDS!")

            def read_pipe(size):
                return read_some_uds(conn, read_cursor, size)

            def write_pipe(data):
                conn.sendall(data)
        except Exception as e:
            print(f"Socket error: {e}")
            supervisor.stop_monitoring()
            close_pipe()
            return

    handshake_ok = not require_handshake
    try:
        while supervisor.accepting_jobs:
            # Read request (readline equivalent for UDS / ReadFile for Windows NamedPipe)
            if IS_WINDOWS:
                try:
                    line = read_line(pipe_io, read_cursor)
                except Exception as e:
                    print(f"Exception reading pipe: {e}")
                    if not supervisor.normal_close:
                        supervisor.trigger_orphan_shutdown("pipe_read_error")
                    break
                if line is None:
                    print("Connection closed (EOF).")
                    if not supervisor.normal_close:
                        supervisor.trigger_orphan_shutdown("unexpected_eof")
                    break
                decoded_msg = line.decode('utf-8').strip()
            else:
                try:
                    line = read_line_uds(conn, read_cursor)
                except Exception as e:
                    print(f"Exception reading socket: {e}")
                    if not supervisor.normal_close:
                        supervisor.trigger_orphan_shutdown("socket_read_error")
                    break
                if line is None:
                    print("Connection closed (EOF).")
                    if not supervisor.normal_close:
                        supervisor.trigger_orphan_shutdown("unexpected_eof")
                    break
                decoded_msg = line.decode('utf-8').strip()

            if not decoded_msg:
                continue

            try:
                request = json.loads(decoded_msg)
                method = request.get('method')
                args = request.get('args')

                if method == "handshake":
                    args_dict = {} if args is None else args
                    version = args_dict.get("version") if isinstance(args_dict, dict) else None
                    if not isinstance(version, int) or isinstance(version, bool) or version != IPC_PROTOCOL_VERSION:
                        err_resp = {
                            "status": "error",
                            "error": f"IPC protocol version mismatch: expected {IPC_PROTOCOL_VERSION}."
                        }
                        write_pipe((json.dumps(err_resp) + "\n").encode('utf-8'))
                        supervisor.mark_normal_close()
                        break
                    handshake_ok = True
                    write_pipe((json.dumps({"status": "ok", "result": {"version": IPC_PROTOCOL_VERSION}}) + "\n").encode('utf-8'))
                    continue

                if method == "shutdown":
                    supervisor.mark_normal_close()
                    write_pipe((json.dumps({"status": "ok", "result": "shutting_down"}) + "\n").encode('utf-8'))
                    break

                if not supervisor.accepting_jobs:
                    err_resp = {"status": "error", "error": "Server is shutting down."}
                    write_pipe((json.dumps(err_resp) + "\n").encode('utf-8'))
                    break

                if not handshake_ok:
                    err_resp = {"status": "error", "error": "IPC protocol handshake required before executing commands."}
                    write_pipe((json.dumps(err_resp) + "\n").encode('utf-8'))
                    supervisor.mark_normal_close()
                    break

                if method == "prepare_data_transfer":
                    size = args.get('size', 0) if isinstance(args, dict) else 0
                    if not isinstance(size, int) or isinstance(size, bool) or size <= 0 or size > MAX_TRANSFER_BYTES:
                        err_resp = {
                            "status": "error",
                            "error": f"Invalid transfer size. Must be an integer between 1 and {MAX_TRANSFER_BYTES} bytes."
                        }
                        write_pipe((json.dumps(err_resp) + "\n").encode('utf-8'))
                    else:
                        write_pipe((json.dumps({"status": "ready", "result": None}) + "\n").encode('utf-8'))
                        try:
                            buf = _read_transfer_buffer(read_pipe, size)
                            global_df = _load_arrow_dataframe(buf)
                            del buf
                            final_response = {"status": "transfer_complete", "rows": len(global_df)}
                            write_pipe((json.dumps(final_response) + "\n").encode('utf-8'))
                        except Exception as e:
                            err_response = {"status": "error", "error": str(e)}
                            write_pipe((json.dumps(err_response) + "\n").encode('utf-8'))
                    continue

                try:
                    response = _dispatch_command(method, args, global_df)
                except ImportError as ie:
                    response = {"status": "error", "error": f"Required package not installed: {ie}"}
                except Exception as e:
                    response = {"status": "error", "error": str(e)}

                response_json = json.dumps(response) + "\n"
                write_pipe(response_json.encode('utf-8'))

            except json.JSONDecodeError as e:
                snippet = decoded_msg[:200] if decoded_msg else "empty"
                err_resp = json.dumps({"status": "error", "error": f"Invalid JSON: {e}. Snip: {snippet}"}) + "\n"
                write_pipe(err_resp.encode('utf-8'))

    except Exception as e:
        print(f"Server error: {e}")
    finally:
        supervisor.stop_monitoring()
        if supervisor.normal_close:
            supervisor.shutdown_children_gracefully_for_normal_close()
        close_pipe()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--pipe", help="Windows named pipe name")
    parser.add_argument("--socket", help="Explicit Unix domain socket path")
    parser.add_argument("--parent-pid", type=int, default=None, help="Expected startup parent PID")
    parser.add_argument("--ipc-protocol-version", type=int, default=None, help="Expected IPC protocol version")
    parser.add_argument("--require-handshake", action="store_true", help="Require handshake before work commands")
    cli_args = parser.parse_args()

    if cli_args.ipc_protocol_version is not None and cli_args.ipc_protocol_version != IPC_PROTOCOL_VERSION:
        print(f"IPC protocol version mismatch: expected {IPC_PROTOCOL_VERSION}, got {cli_args.ipc_protocol_version}", file=sys.stderr)
        sys.exit(2)

    run_server(
        pipe_name=cli_args.pipe,
        socket_path=cli_args.socket,
        expected_parent_pid=cli_args.parent_pid,
        require_handshake=cli_args.require_handshake,
    )
