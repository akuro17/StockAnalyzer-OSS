"""Dataset construction for ONNX trend-predictor training.

Every feature transform in this module is a deliberate mirror of the authoritative
C# implementation so that training-time and inference-time feature distributions
match exactly (no data drift):

    StockAnalyzer.Core/Services/MLDataProcessor.cs
        NormalizeCandles      -> normalize_ohlcv_minmax
        ComputeLogReturns     -> compute_log_returns
        ComputeZScore         -> zscore_standardized (per channel)
    StockAnalyzer.Core/Services/PredictionService.cs
        NormalizeZScoreOhlcv  -> zscore_standardized (channel interleave)

Where the WebAI review proposal and the shipped C# code disagree (e.g. the price
Min-Max uses the Low series for the minimum and the High series for the maximum,
not the min/max over all four OHLC series), the C# code is the source of truth
per the project's "specification authority = implementation" rule.

Class index order mirrors PredictionSettings.ClassLabels = ["Up", "Down", "Neutral"].

Run ``python dataset.py --selfcheck`` to verify the boundary math, or
``python dataset.py --data-dir Data/Daily --feature-mode ohlcv_minmax`` to build
a dataset from real parquet data and print its shape and class distribution.
"""

from __future__ import annotations

import argparse
import calendar
import dataclasses
import datetime
import fractions
import json
import math
import os
import re
import shutil
import sys
import tempfile
from pathlib import Path
from typing import Dict, Iterable, List, Tuple

import numpy as np
import polars as pl
import fixed_scaler

# --- Constants mirroring the C# single source of truth -----------------------

# mirrors IMLDataProcessor.Epsilon (1e-7f): boundary guard for degenerate ranges.
EPSILON: float = 1e-7
# mirrors IMLDataProcessor.SoftmaxSumTolerance (1e-4f): max |1 - sum(p)| before a
# re-softmax is forced. Single source of truth for downstream verification scripts.
SOFTMAX_SUM_TOLERANCE: float = 1e-4
# canonical window length: matches StockAnalyzer.Avalonia PredictionSettings.DefaultWindowSize
# (re-exposed as PredictionSettingsManager.DefaultWindowSize; both 60, kept equal by a test). Single source of truth for
# the default look-back; override per run with --window.
DEFAULT_WINDOW: int = 60
# default number of expanding-window folds; also the SSoT for the trainers' --wf-splits.
DEFAULT_WF_SPLITS: int = 5
# a bar gap flags a discontinuous history (halt / delist / months missing) only when it
# is BOTH this many times the typical step AND at least MIN_GAP_WARNING_DAYS wide, so
# routine long-weekend / national-holiday gaps stay silent. window and horizon are bar
# counts, so a genuine calendar hole silently distorts the look-back / horizon span.
MODAL_DATE_STEP_TOLERANCE: int = 5
MIN_GAP_WARNING_DAYS: int = 30
# a single bar whose |close / prev_close - 1| exceeds this is a suspected unadjusted
# corporate action (split / large special dividend). The dataset assumes adjusted OHLCV;
# an unadjusted split otherwise trains as a genuine crash / spike. 0.45 catches a clean
# 2:1 split (exactly -0.50) with margin; it will also flag the rare true >45% single-day
# move (VIX-style instruments, halted-then-resumed names) -- a warning to eyeball, not an error.
SUSPECTED_CORP_ACTION_RETURN: float = 0.45
# mirrors PredictionService: OhlcvMinMax/ZScoreStandardized -> 5 channels/bar, LogReturn -> 1.
FEATURES_OHLCV: int = 5
FEATURES_LOGRETURN: int = 1
# intrabar OHLC log-return mode: gap, high/open, low/open, close/open.
FEATURES_LOGRETURN_OHLC: int = 4
# mirrors PredictionSettings.ClassLabels index order ["Up", "Down", "Neutral"].
CLASS_UP: int = 0
CLASS_DOWN: int = 1
CLASS_NEUTRAL: int = 2
CLASS_LABELS: Tuple[str, str, str] = ("Up", "Down", "Neutral")

# --- Training-side only parameters (no C# equivalent) ------------------------

# forward horizon (bars) and neutral band half-width for label generation.
DEFAULT_HORIZON: int = 5
DEFAULT_THRESHOLD: float = 0.005

# exponent p of the class weights w_c = (N / (K * N_c)) ** p; 1 = inverse frequency ("balanced"), 0 = unweighted (class_weight_vector).
DEFAULT_CLASS_WEIGHT_POWER: float = 1.0

# triple-barrier labeling (label_triple_barrier). The anchor-time volatility scale is a
# Wilder-smoothed ATR over this many bars -- the same convention as C#
# CoreAtrIndicator / ChartConstants.DefaultAtrPeriod (TR = max(H-L, |H-Cprev|, |L-Cprev|),
# seeded by the SMA of the first `period` true ranges). The take-profit / stop-loss
# barriers sit k_tp / k_sl ATRs above / below the anchor close; a bar that touches both
# in the same session is resolved to the stop (conservative).
DEFAULT_TB_ATR_PERIOD: int = 14
DEFAULT_TB_K_TP: float = 2.0
DEFAULT_TB_K_SL: float = 2.0

# bars per window emitted by --emit-parity-vectors for the C#/Python parity test.
PARITY_VECTOR_WINDOW: int = 12
# real-symbol slices to include in that file, alongside the fixed synthetic edge cases.
PARITY_REAL_SLICES: int = 4

# parquet column order used for every ndarray in this module.
OHLCV_COLUMNS: Tuple[str, str, str, str, str] = ("open", "high", "low", "close", "volume")
# public channel indices into an OHLCV row (mirrors OHLCV_COLUMNS order) for downstream consumers.
OPEN, HIGH, LOW, CLOSE, VOLUME = 0, 1, 2, 3, 4
PRICE_SLICE: slice = slice(OPEN, CLOSE + 1)  # the O, H, L, C channels

# feature-mode wire string -> channels per bar. Single source of truth for the set of
# modes and their tensor width; mirrored on the C# side by
# PredictionModelMetadata.ParseFeatureMode / PredictionService.ResolvedFeaturesPerBar.
_MODE_CHANNELS: Dict[str, int] = {
    "ohlcv_minmax": FEATURES_OHLCV,
    "log_return": FEATURES_LOGRETURN,
    "zscore": FEATURES_OHLCV,
    "zscore_joint": FEATURES_OHLCV,
    "log_return_ohlc": FEATURES_LOGRETURN_OHLC,
}
FEATURE_MODES: Tuple[str, ...] = tuple(_MODE_CHANNELS)
# distinct tensor widths across all modes; consumed by verify_model.check_contract.
CHANNEL_COUNTS: Tuple[int, ...] = tuple(sorted(set(_MODE_CHANNELS.values())))

# Variable-width composed-feature mode (mirrors C# PredictionFeatureMode.ComposedFeatures /
# StockAnalyzer.Core.Models.Training.FeatureSpec). Deliberately kept OUT of _MODE_CHANNELS /
# FEATURE_MODES: those two stay the fixed-width SSoT for the 5 modes above; this mode's
# channel count depends on the caller-supplied feature_spec instead.
COMPOSED_FEATURES_MODE: str = "composed_features"
# Price types this release can compose (mirrors PriceDataHelper.ExtractPrice's non-Heikin-Ashi
# branch, plus true_high/true_low which need only a 1-bar lookback). The 4 Heikin-Ashi
# PriceType wire strings are intentionally excluded: PriceDataHelper's Heikin-Ashi recursion
# carries state across the *entire* candle history, which this module's per-window builder
# does not yet thread -- composing a Heikin-Ashi channel is deferred to a follow-up task and
# rejected with an explicit error rather than silently approximated.
COMPOSED_PRICE_TYPES: Tuple[str, ...] = (
    "open", "high", "low", "close", "median", "midpoint", "typical", "weighted", "average",
    "true_high", "true_low",
)
# mirrors C# ChannelNormalization wire strings (TrainingConfigJson.ChannelNormalizationJsonConverter).
COMPOSED_NORMALIZATIONS: Tuple[str, ...] = ("none", "window_min_max", "window_zscore")

# D03 resource bounds (StockAnalyzer/CLAUDE.md decision register), scoped to composed_features
# only: the other 5 fixed-width modes' small, constant channel counts cannot realistically
# approach these bounds, so they are left unguarded rather than widening this task's scope.
# Configuration-driven per the Change Policy's hardcoded-value prohibition: each reads an
# environment variable, falling back to the same default as its C# mirror if unset/invalid.
# MAX_COMPOSED_CHANNELS mirrors IStockAnalyzerSettings.PredictionMaxComposedChannels;
# MAX_COMPOSED_TENSOR_SIZE_MB mirrors PredictionMaxComposedTensorSizeMB (that C# guard applies
# to every mode; this one is composed_features-only, per the scope note above).
# MAX_COMPOSED_BATCH_SAMPLES has no C# mirror -- inference is always exactly one window, so no
# "batch" concept exists there; it is Python-only, hence env-var-only (no appsettings.json entry).
def _env_int(name: str, default: int, max_value: int | None = None) -> int:
    """Read a positive-int environment variable, clamped to *max_value* when set or *default* if unset/invalid."""
    raw = os.environ.get(name)
    if raw is None:
        return default
    if re.fullmatch(r"[+-]?[0-9]+", raw.strip()) is None:
        return default
    try:
        value = int(raw)
    except ValueError:
        return default
    if value <= 0:
        return default
    if max_value is not None and value > max_value:
        print(
            f"[dataset] warning: {name}={value} exceeds maximum {max_value}; clamping to {max_value}.",
            file=sys.stderr,
        )
        return max_value
    return value


MAX_COMPOSED_CHANNELS: int = _env_int("SA_MAX_COMPOSED_CHANNELS", 1024, max_value=1024)
# The supervised bounds have one definition, resource_bounds.json (a C# parity test holds TrainingResourceOverrides to it): the legacy
# values are the defaults; supervised training may name more. A tensor above the legacy value is accepted only under the managed
# contract, where C# has sized it against the machine's memory.
RESOURCE_BOUNDS_FILE: Path = Path(__file__).resolve().with_name("resource_bounds.json")
RESOURCE_BOUNDS_SCHEMA_VERSION: int = 1
_RESOURCE_BOUNDS = json.loads(RESOURCE_BOUNDS_FILE.read_text(encoding="utf-8"))
if _RESOURCE_BOUNDS.get("schema_version") != RESOURCE_BOUNDS_SCHEMA_VERSION:
    raise ValueError(f"{RESOURCE_BOUNDS_FILE.name}: schema_version must be {RESOURCE_BOUNDS_SCHEMA_VERSION}")
LEGACY_TENSOR_SIZE_MB: int = int(_RESOURCE_BOUNDS["legacy_tensor_size_mib"])
LEGACY_MAX_SAMPLES: int = int(_RESOURCE_BOUNDS["legacy_max_samples"])
ABSOLUTE_MAX_SAMPLES: int = int(_RESOURCE_BOUNDS["absolute_max_samples"])
ABSOLUTE_MAX_TENSOR_SIZE_MB: int = int(_RESOURCE_BOUNDS["absolute_max_tensor_size_mib"])


def _max_tensor_size_mb() -> int:
    return (ABSOLUTE_MAX_TENSOR_SIZE_MB if os.environ.get("SA_TRAINING_RESOURCE_CONTRACT_VERSION") is not None
            else LEGACY_TENSOR_SIZE_MB)


MAX_COMPOSED_TENSOR_SIZE_MB: int = _env_int("SA_MAX_COMPOSED_TENSOR_SIZE_MB", LEGACY_TENSOR_SIZE_MB, max_value=_max_tensor_size_mb())
MAX_COMPOSED_BATCH_SAMPLES: int = _env_int("SA_MAX_COMPOSED_BATCH_SAMPLES", LEGACY_MAX_SAMPLES, max_value=ABSOLUTE_MAX_SAMPLES)


def _resolve_composed_price(
    o: float, h: float, l: float, c: float, price_type: str, prev_close: float | None,
) -> float:
    """One-bar price selection; mirror of ``PriceDataHelper.ExtractPrice``'s non-Heikin-Ashi
    branch. ``prev_close`` is the previous bar's Close (``None`` only at the very first bar of
    the full series), used solely by ``true_high`` / ``true_low``.
    """
    if price_type == "open":
        return o
    if price_type == "high":
        return h
    if price_type == "low":
        return l
    if price_type == "close":
        return c
    if price_type == "median":
        return (h + l) / 2.0
    if price_type == "midpoint":
        return (o + c) / 2.0
    if price_type == "typical":
        return (h + l + c) / 3.0
    if price_type == "weighted":
        return (h + l + 2.0 * c) / 4.0
    if price_type == "average":
        return (o + h + l + c) / 4.0
    if price_type == "true_high":
        return h if prev_close is None else max(h, prev_close)
    if price_type == "true_low":
        return l if prev_close is None else min(l, prev_close)
    raise ValueError(
        f"Unsupported composed price_type {price_type!r}; expected one of {COMPOSED_PRICE_TYPES} "
        "(Heikin-Ashi price types are not yet supported for composed features)"
    )


def compose_price_channel_window(
    full_ohlcv: np.ndarray, start: int, window: int, price_type: str,
) -> np.ndarray:
    """Builds one channel's raw (unnormalized) ``(window,)`` float64 series for the bars
    ``[start, start + window)`` of *full_ohlcv* (the symbol's full array, not just the window
    slice -- ``true_high``/``true_low`` need the bar immediately before ``start`` when
    ``start > 0``, matching ``PriceDataHelper.ExtractPriceSeries``'s full-series ``i > 0`` rule).
    """
    if price_type not in COMPOSED_PRICE_TYPES:
        raise ValueError(
            f"Unsupported composed price_type {price_type!r}; expected one of {COMPOSED_PRICE_TYPES} "
            "(Heikin-Ashi price types are not yet supported for composed features)"
        )
    out = np.empty(window, dtype=np.float64)
    for i in range(window):
        row = start + i
        o, h, low_, c = (
            full_ohlcv[row, OPEN], full_ohlcv[row, HIGH], full_ohlcv[row, LOW], full_ohlcv[row, CLOSE],
        )
        prev_close = full_ohlcv[row - 1, CLOSE] if row > 0 else None
        out[i] = _resolve_composed_price(o, h, low_, c, price_type, prev_close)
    return out


def _apply_channel_normalization(raw: np.ndarray, normalization: str) -> np.ndarray:
    """Per-channel, per-window normalization for one composed-feature channel.

    ``window_min_max`` mirrors :func:`normalize_ohlcv_minmax`'s price-branch convention (flat
    range -> 0.5, else clipped ``(x-min)/(max-min)`` to ``[0,1]``). ``window_zscore`` is
    :func:`zscore_standardized`'s per-channel population Z-Score (``ddof=0``, flat -> 0.0),
    generalized to an arbitrary single channel instead of the fixed 5 OHLCV columns.
    """
    if normalization == "none":
        return raw
    if normalization == "window_min_max":
        lo, hi = raw.min(), raw.max()
        rng = hi - lo
        if rng <= EPSILON:
            return np.full_like(raw, 0.5)
        return np.clip((raw - lo) / rng, 0.0, 1.0)
    if normalization == "window_zscore":
        mu = raw.mean()
        sigma = np.sqrt(np.mean((raw - mu) ** 2))
        return np.zeros_like(raw) if sigma <= EPSILON else (raw - mu) / sigma
    raise ValueError(
        f"Unsupported channel normalization {normalization!r}; expected one of {COMPOSED_NORMALIZATIONS}"
    )


def compose_features_window(
    full_ohlcv: np.ndarray, start: int, window: int, channels: List[dict],
    indicator_columns: Dict[int, np.ndarray] | None = None,
    *, raw_float64: bool = False,
) -> np.ndarray:
    """Builds the ``(window, len(channels))`` float32 tensor for one window from a parsed
    ``feature_spec["channels"]`` list. Each entry is either ``{"kind": "price", "price":
    <price_type>, "normalization": <normalization>}`` or ``{"kind": "indicator", "indicator":
    <name>, "normalization": <normalization>}``.

    An Indicator-kind channel's raw (unnormalized) window comes from
    ``indicator_columns[index]`` (``index`` = the channel's position in *channels*, matching the
    ``channel_{index}`` parquet columns ``IndicatorChannelExporter.cs`` writes) -- this function
    only slices ``[start, start + window)`` out of it and applies the channel's normalization,
    exactly as a Price-kind channel does with :func:`compose_price_channel_window`. The caller
    (:func:`build_dataset`) is responsible for building *indicator_columns* once per symbol,
    already date-aligned against *full_ohlcv* (single formula source: C#'s ``ICoreIndicator``
    implementations compute the values; this function never re-derives indicator math). A missing
    ``indicator_columns`` entry for an Indicator-kind channel raises ``ValueError`` rather than
    silently defaulting to zero or skipping the channel.
    """
    tensor_bytes = window * len(channels) * 4  # float32
    max_bytes = MAX_COMPOSED_TENSOR_SIZE_MB * 1024 * 1024
    if tensor_bytes > max_bytes:
        raise ValueError(
            f"composed_features: window={window} x channels={len(channels)} "
            f"({tensor_bytes:,} bytes) exceeds the MaxTensorSizeMB bound of "
            f"{MAX_COMPOSED_TENSOR_SIZE_MB} MB"
        )

    cols: List[np.ndarray] = []
    for index, ch in enumerate(channels):
        kind = ch.get("kind")
        if kind == "price":
            raw = compose_price_channel_window(full_ohlcv, start, window, ch["price"])
        elif kind == "indicator":
            if indicator_columns is None or index not in indicator_columns:
                raise ValueError(
                    f"composed_features: indicator channel [{index}] has no matching "
                    "indicator_columns entry (missing or failed export alignment)"
                )
            raw = np.asarray(indicator_columns[index][start:start + window], dtype=np.float64)
            if raw.shape[0] != window:
                raise ValueError(
                    f"composed_features: indicator channel [{index}] has {raw.shape[0]} aligned "
                    f"value(s) for bars [{start}, {start + window}); expected {window}"
                )
        else:
            raise ValueError(f"composed_features: unsupported channel kind {kind!r}")
        cols.append(_apply_channel_normalization(raw, ch.get("normalization", "none")))
    return np.stack(cols, axis=1).astype(np.float64 if raw_float64 else np.float32)


def _build_indicator_columns(
    channels: List[dict], dates: np.ndarray | None, indicator_export_path: str | Path | None,
) -> Dict[int, np.ndarray] | None:
    """One-time, per-symbol date-aligned load of every Indicator-kind channel's exported values,
    keyed by the channel's position in *channels* (matching the ``channel_{index}`` columns
    ``IndicatorChannelExporter.cs`` writes). Called once by :func:`build_dataset` per symbol, not
    once per window -- ``compose_features_window`` only slices the result.

    Returns ``None`` when *channels* has no Indicator-kind entry (a Price-only composed_features
    run never touches the export parquet). Otherwise requires both *dates* (the requesting
    caller's own ``datetime64[D]`` date column -- the symbol's full OHLCV history for
    :func:`build_dataset`, but only a *subset* of it for ``run_training.py``'s ``evaluate_oos``,
    which scores a fixed OOS tail slice) and *indicator_export_path*; missing either, a missing
    export file, or any requested date absent from the export's ``date`` column all raise
    ``ValueError`` (fail closed -- never silently falls back to Price-only or zero-fills).

    Each requested date is looked up independently by value (not by row position), so *dates*
    need not equal the export's full row count or order -- it may be any subset, as long as every
    requested date is present exactly once in the export. This is a backward-compatible
    generalization of the original exact-row-count-and-order check: a caller whose *dates* is the
    export's full date range, in the export's own order, gets byte-identical results either way.
    """
    indicator_indices = [i for i, ch in enumerate(channels) if ch.get("kind") == "indicator"]
    if not indicator_indices:
        return None

    if dates is None or indicator_export_path is None:
        raise ValueError(
            "composed_features: an Indicator-kind channel requires both `dates` and "
            "`indicator_export_path` (TrainingJobConfig.IndicatorChannelExportPaths, set by "
            "TrainingOrchestrator before run_training.py starts)"
        )

    export_path = Path(indicator_export_path)
    if not export_path.exists():
        raise ValueError(f"composed_features: indicator export file not found: {export_path}")

    frame = pl.read_parquet(export_path)
    exported_dates = frame.get_column("date").to_numpy().astype("datetime64[D]")
    requested_dates = np.asarray(dates).astype("datetime64[D]").reshape(-1)

    date_to_row: Dict[np.datetime64, int] = {}
    for row, d in enumerate(exported_dates):
        if d in date_to_row:
            raise ValueError(
                f"composed_features: indicator export {export_path.name} has duplicate date "
                f"{d} (expected at most one row per date)"
            )
        date_to_row[d] = row

    row_indices = np.empty(requested_dates.shape[0], dtype=np.int64)
    for i, d in enumerate(requested_dates):
        row = date_to_row.get(d)
        if row is None:
            raise ValueError(
                f"composed_features: date {d} is missing from indicator export "
                f"{export_path.name}"
            )
        row_indices[i] = row

    indicator_columns: Dict[int, np.ndarray] = {}
    for index in indicator_indices:
        column_name = f"channel_{index}"
        if column_name not in frame.columns:
            raise ValueError(
                f"composed_features: indicator export {export_path.name} is missing column "
                f"{column_name!r} for channel [{index}]"
            )
        full_col = frame.get_column(column_name).to_numpy().astype(np.float64)
        indicator_columns[index] = full_col[row_indices]

    return indicator_columns


def _validate_feature_spec_channels(feature_spec: dict | None) -> List[dict]:
    """Structural guard shared by :func:`build_dataset` and its multi-symbol wrappers: a
    ``composed_features`` run must carry a non-empty channel list. Per-channel content (kind /
    price / normalization) is validated by :func:`compose_features_window` as each window is
    built, so a bad value fails on the first window rather than being silently coerced.
    """
    if not feature_spec or not feature_spec.get("channels"):
        raise ValueError("composed_features requires a non-empty feature_spec['channels']")
    channels = list(feature_spec["channels"])
    if len(channels) > MAX_COMPOSED_CHANNELS:
        raise ValueError(
            f"composed_features: {len(channels)} channels exceeds the MaxChannels bound of "
            f"{MAX_COMPOSED_CHANNELS}"
        )
    return channels

# ONNX metadata_props keys holding the training / validation calendar spans. Single
# source of truth: onnx_meta._DATE_RANGE_KEYS aliases this. train_val_date_ranges
# fills them from the dataset's own `date` column.
DATE_RANGE_KEYS: Tuple[str, str, str, str] = (
    "training_start",
    "training_end",
    "validation_start",
    "validation_end",
)

# repo root = .../i:/stock ; this file is .../StockAnalyzer.Python/training/dataset.py
_REPO_ROOT: Path = Path(__file__).resolve().parents[2]
DATA_ROOT: Path = _REPO_ROOT / "Data"
DEFAULT_DATA_DIR: Path = DATA_ROOT / "Daily"
# Training output root. The Training Wizard owns the "TW" sub-folder (its models, sidecars, ensemble manifests and native
# checkpoints); RL and RLPortfolio own sibling folders. C# never builds the TW path: it consumes the ARTIFACT: protocol lines.
TRAINING_ARTIFACTS_ROOT: Path = DATA_ROOT / "TrainingArtifacts"
TRAINING_WIZARD_ARTIFACTS_DIR: Path = TRAINING_ARTIFACTS_ROOT / "TW"

# timeframe wire string (mirrors C# StockAnalyzer.Core.Models.Training.TrainingTimeframe) ->
# the parquet subdirectory written by the C# TimeFrameParquetGenerator. Single source of truth for the
# Daily/Weekly/Monthly mapping on the Python side.
TIMEFRAME_DIRS: Dict[str, str] = {"daily": "Daily", "weekly": "Weekly", "monthly": "Monthly"}


def resolve_timeframe_dir(timeframe: str, data_root: Path | str | None = None) -> Path:
    """Map a timeframe wire string to its parquet directory.

    ``daily`` -> ``<repo>/Data/Daily``; ``weekly`` / ``monthly`` map to the directories
    written by the C# ``TimeFrameParquetGenerator``. The lookup is case-insensitive. Raises
    ``ValueError`` on an unrecognized value.
    """
    key = str(timeframe).strip().lower()
    if key not in TIMEFRAME_DIRS:
        raise ValueError(
            f"Unknown timeframe {timeframe!r}; expected one of {sorted(TIMEFRAME_DIRS)}"
        )
    root = Path(data_root) if data_root is not None else DATA_ROOT
    return root / TIMEFRAME_DIRS[key]


def _parse_date_bound(value: str | datetime.date | None) -> datetime.date | None:
    """Normalize a ``--start`` / ``--end`` bound to ``datetime.date`` (or ``None``)."""
    if value is None:
        return None
    if isinstance(value, datetime.datetime):
        return value.date()
    if isinstance(value, datetime.date):
        return value
    return datetime.date.fromisoformat(str(value).strip())


# --- Synthetic data marks (T20 writes them; the loaders below refuse them unless told otherwise) ----------------


SYNTHETIC_ORIGIN: str = "synthetic"
SYNTHETIC_ORIGIN_KEY: str = "sa.data_origin"          # parquet key-value metadata of every synthetic file
SYNTHETIC_MANIFEST: str = "synthetic_manifest.json"   # folder-level mark (``data_origin: synthetic``)
SA_METADATA_PREFIX: str = "sa."                       # parquet key-value metadata keys that survive a row-filtering rewrite


def _parquet_metadata_reader():
    """``pl.read_parquet_metadata`` or a ``ValueError``: without it a synthetic mark cannot be verified, so the caller must not guess (DF14 B)."""
    reader = getattr(pl, "read_parquet_metadata", None)
    if reader is None:
        raise ValueError(f"cannot verify the synthetic mark: polars {pl.__version__} has no read_parquet_metadata; "
                         "install the polars version declared in requirements.txt")
    return reader


def is_synthetic_parquet(path: Path | str) -> bool:
    """True when a parquet file carries ``sa.data_origin=synthetic``.

    A readable file without the mark is not synthetic; a file whose metadata cannot be read is "not marked" (the data read of the same file
    fails on its own). When polars lacks the metadata API the mark cannot be verified at all and ``ValueError`` is raised (DF14 B / WR4 B)."""
    reader = _parquet_metadata_reader()
    try:
        return reader(Path(path)).get(SYNTHETIC_ORIGIN_KEY) == SYNTHETIC_ORIGIN
    except Exception:
        return False


def is_synthetic_dir(path: Path | str) -> bool:
    """True when the folder holds a synthetic manifest (``data_origin == synthetic``).

    No manifest -> False (an observed folder). A manifest that EXISTS but cannot be read, is not a JSON object or has no string
    ``data_origin`` cannot be classified: ``ValueError`` naming the file (DF14 B / WR4 B). A readable manifest of another origin -> False."""
    manifest = Path(path) / SYNTHETIC_MANIFEST
    if not manifest.is_file():
        return False
    try:
        origin = json.loads(manifest.read_text(encoding="utf-8")).get("data_origin")
    except (OSError, ValueError, AttributeError) as exc:
        raise ValueError(f"{manifest}: cannot verify the synthetic mark ({exc.__class__.__name__}); the manifest exists but is unreadable "
                         "or not a JSON object") from exc
    if not isinstance(origin, str):
        raise ValueError(f"{manifest}: cannot verify the synthetic mark (data_origin is missing or not a string)")
    return origin == SYNTHETIC_ORIGIN


def _synthetic_refusal(where: Path | str, how: str) -> ValueError:
    return ValueError(f"{where}: synthetic data ({how}); observed-data pipelines refuse it. "
                      f"Pass allow_synthetic=True (or the tool's explicit --allow-synthetic) only for a deliberate use")


def _refuse_synthetic_dir(directory: Path, allow_synthetic: bool) -> None:
    if not allow_synthetic and is_synthetic_dir(directory):
        raise _synthetic_refusal(directory, f"{SYNTHETIC_MANIFEST}")


def _refuse_synthetic_file(path: Path, allow_synthetic: bool) -> None:
    if not allow_synthetic and is_synthetic_parquet(path):
        raise _synthetic_refusal(path, f"{SYNTHETIC_ORIGIN_KEY}={SYNTHETIC_ORIGIN}")


def _sa_file_metadata(path: Path) -> dict | None:
    """The ``sa.*`` key-value metadata of *path* (so a row-filtering rewrite keeps a synthetic mark), or ``None`` when there is none."""
    reader = _parquet_metadata_reader()  # no API -> a mark could be lost silently on a rewrite: refuse (DF14 B)
    try:
        found = {k: v for k, v in reader(path).items() if k.startswith(SA_METADATA_PREFIX)}
    except Exception:
        return None
    return found or None


# --- Parquet loading --------------------------------------------------------


def _date_gap_warning(symbol: str, dates: np.ndarray | None) -> str | None:
    """Return a warning string if *dates* has a bar gap far larger than the typical
    step, else ``None``.

    ``window`` and ``horizon`` are counted in bars (rows), so a trading halt,
    delisting gap or long holiday shrinks neither the effective look-back nor the
    label horizon in calendar terms -- this surfaces that instead of hiding it.
    """
    if dates is None or dates.shape[0] <= 2:
        return None
    steps = np.diff(dates).astype("timedelta64[D]").astype(np.int64)
    steps = steps[steps > 0]
    if steps.size == 0:
        return None
    modal = int(np.bincount(steps).argmax())
    worst = int(steps.max())
    if modal > 0 and worst > max(MODAL_DATE_STEP_TOLERANCE * modal, MIN_GAP_WARNING_DAYS):
        return (f"{symbol}: largest bar gap {worst}d vs typical {modal}d "
                f"(discontinuous history; window/horizon count bars, not days)")
    return None


def _corp_action_warning(symbol: str, close: np.ndarray) -> str | None:
    """Return a warning string if any consecutive-bar close return exceeds
    :data:`SUSPECTED_CORP_ACTION_RETURN`, else ``None``.

    The dataset assumes split- and dividend-adjusted OHLCV. An unadjusted split
    shows up here as a single ~-67% (1:3) or ~+100% (2:1) bar and, unflagged,
    trains as a genuine crash or spike.
    """
    close = np.asarray(close, dtype=np.float64)
    if close.shape[0] < 2:
        return None
    prev, curr = close[:-1], close[1:]
    valid = (prev > 0.0) & (curr > 0.0) & np.isfinite(prev) & np.isfinite(curr)
    if not np.any(valid):
        return None
    ret = np.abs(curr[valid] / prev[valid] - 1.0)
    worst = float(ret.max())
    if worst > SUSPECTED_CORP_ACTION_RETURN:
        row = int(np.flatnonzero(valid)[int(ret.argmax())] + 1)
        return (f"{symbol}: bar return {worst:.0%} at row {row} exceeds "
                f"{SUSPECTED_CORP_ACTION_RETURN:.0%} (suspected unadjusted split/dividend; "
                f"dataset expects adjusted OHLCV)")
    return None


def is_partial_period_bar(
    bar_date: datetime.date | datetime.datetime,
    timeframe: str,
    reference_date: datetime.date | datetime.datetime,
) -> bool:
    """Return True if bar_date belongs to an incomplete period relative to reference_date."""
    if isinstance(bar_date, datetime.datetime):
        bar_date = bar_date.date()
    if isinstance(reference_date, datetime.datetime):
        reference_date = reference_date.date()
    tf = timeframe.strip().lower()
    if tf == "weekly":
        period_end = bar_date + datetime.timedelta(days=6 - bar_date.weekday())
        return period_end > reference_date
    if tf == "monthly":
        last_day = calendar.monthrange(bar_date.year, bar_date.month)[1]
        period_end = datetime.date(bar_date.year, bar_date.month, last_day)
        return period_end > reference_date
    return False


def load_parquet_dir(
    data_dir: Path | str,
    *,
    strict_corp_actions: bool = False,
    return_dates: bool = False,
    symbols: Iterable[str] | None = None,
    start: str | datetime.date | None = None,
    end: str | datetime.date | None = None,
    allow_synthetic: bool = False,
    include_partial_bar: bool = True,
):
    """Load every ``*.parquet`` under *data_dir* into ``{symbol: ndarray(rows, 5)}``.

    Input OHLCV MUST be split- and dividend-adjusted. Columns are ordered per
    :data:`OHLCV_COLUMNS` and rows are sorted by ``date`` ascending so
    chronological order is guaranteed regardless of file layout. A symbol whose
    ``date`` column has a large discontinuity prints a one-line warning (see
    :func:`_date_gap_warning`); a symbol with a bar return that looks like an
    unadjusted corporate action prints a warning, or raises ``ValueError`` when
    *strict_corp_actions* is true (see :func:`_corp_action_warning`).

    When *return_dates* is true the return value is ``(symbols, dates)`` where
    ``dates[symbol]`` is a ``datetime64[D]`` array aligned row-for-row with
    ``symbols[symbol]``; a file with no ``date`` column then raises ``ValueError``.
    The default return is the ``{symbol: ndarray}`` mapping alone (unchanged).

    Optional filters (all default to "no filter", so existing callers are
    unaffected):

    * *symbols* -- restrict to these tickers (matched case-insensitively against
      the parquet file stem). An explicit but empty filter raises ``ValueError``
      rather than silently loading everything.
    * *start* / *end* -- inclusive calendar bounds (``date`` / ``YYYY-MM-DD``)
      applied to the ``date`` column before any window is built; a file with no
      ``date`` column raises ``ValueError`` when either bound is given.
    * *allow_synthetic* -- a folder with a synthetic manifest, or a file marked
      ``sa.data_origin=synthetic``, raises ``ValueError`` unless this is true (default false), so
      generated data cannot enter an observed-data pipeline by accident.
    """
    directory = Path(data_dir)
    if not directory.is_dir():
        raise FileNotFoundError(f"Data directory not found: {directory}")
    _refuse_synthetic_dir(directory, allow_synthetic)

    symbol_filter: set[str] | None = None
    if symbols is not None:
        symbol_filter = {str(s).strip().lower() for s in symbols if str(s).strip()}
        if not symbol_filter:
            raise ValueError(
                "load_parquet_dir: a symbols filter was given but contains no usable entries"
            )

    start_bound = _parse_date_bound(start)
    end_bound = _parse_date_bound(end)

    out: Dict[str, np.ndarray] = {}
    dates: Dict[str, np.ndarray] = {}
    for path in sorted(directory.glob("*.parquet")):
        if symbol_filter is not None and path.stem.lower() not in symbol_filter:
            continue
        _refuse_synthetic_file(path, allow_synthetic)
        frame = pl.read_parquet(path).sort("date")
        missing = [c for c in OHLCV_COLUMNS if c not in frame.columns]
        if missing:
            raise ValueError(f"{path.name}: missing columns {missing}")
        has_date = "date" in frame.columns
        if (start_bound is not None or end_bound is not None):
            if not has_date:
                raise ValueError(
                    f"{path.name}: 'date' column required when start/end is given"
                )
            date_expr = pl.col("date").cast(pl.Date)
            if start_bound is not None:
                frame = frame.filter(date_expr >= start_bound)
            if end_bound is not None:
                frame = frame.filter(date_expr <= end_bound)

        if not include_partial_bar and directory.name.lower() in ("weekly", "monthly") and has_date and frame.height > 0:
            daily_path = directory.parent / "Daily" / path.name
            daily_max = None
            if daily_path.is_file():
                daily_df = pl.read_parquet(daily_path, columns=["date", "close"])
                daily_max = (
                    daily_df.filter(pl.col("close").is_not_null())
                    .select(pl.col("date").cast(pl.Date).max())
                    .item()
                )
            if end_bound is not None and (daily_max is None or end_bound < daily_max):
                reference_date = end_bound
            else:
                reference_date = daily_max

            if reference_date is not None:
                while frame.height > 0:
                    last_bar_date = frame.get_column("date").cast(pl.Date)[-1]
                    if is_partial_period_bar(last_bar_date, directory.name.lower(), reference_date):
                        frame = frame.head(frame.height - 1)
                    else:
                        break

        if has_date:
            date_col = frame.get_column("date").to_numpy().astype("datetime64[D]")
            msg = _date_gap_warning(path.stem, date_col)
            if msg:
                print(f"warning: {msg}")
        elif return_dates:
            raise ValueError(f"{path.name}: 'date' column required when return_dates=True")
        arr = frame.select(OHLCV_COLUMNS).to_numpy().astype(np.float64)

        corp_msg = _corp_action_warning(path.stem, arr[:, CLOSE])
        if corp_msg is not None:
            if strict_corp_actions:
                raise ValueError(corp_msg)
            print(f"warning: {corp_msg}")

        if arr.shape[0] > 0:
            out[path.stem] = arr
            if has_date:
                dates[path.stem] = date_col.reshape(-1)

    if return_dates:
        return out, dates
    return out


def materialize_filtered_dir(
    src_dir: Path | str,
    dst_dir: Path | str,
    *,
    symbols: Iterable[str] | None = None,
    start: str | datetime.date | None = None,
    end: str | datetime.date | None = None,
    allow_synthetic: bool = False,
) -> Path:
    """Write the *symbols* / calendar subset of *src_dir*'s parquet files into *dst_dir*.

    Lets an unmodified trainer (which only takes ``--data-dir``) train on a scoped
    subset: point it at the returned directory. A file is copied byte-for-byte when
    no calendar bound is given, so every column -- including user-managed
    ``.meta``-style columns -- is preserved; a calendar bound triggers a row filter
    on the ``date`` column and rewrites the file. *dst_dir* is created if absent and
    is returned. The empty-symbols guard and the ``date``-column requirement match
    :func:`load_parquet_dir`. Synthetic sources are refused unless *allow_synthetic* (as in
    :func:`load_parquet_dir`); when allowed, a rewritten file keeps its ``sa.*`` metadata.
    """
    source = Path(src_dir)
    if not source.is_dir():
        raise FileNotFoundError(f"Data directory not found: {source}")
    _refuse_synthetic_dir(source, allow_synthetic)
    destination = Path(dst_dir)
    destination.mkdir(parents=True, exist_ok=True)

    symbol_filter: set[str] | None = None
    if symbols is not None:
        symbol_filter = {str(s).strip().lower() for s in symbols if str(s).strip()}
        if not symbol_filter:
            raise ValueError(
                "materialize_filtered_dir: a symbols filter was given but contains no usable entries"
            )

    start_bound = _parse_date_bound(start)
    end_bound = _parse_date_bound(end)
    has_bound = start_bound is not None or end_bound is not None

    for path in sorted(source.glob("*.parquet")):
        if symbol_filter is not None and path.stem.lower() not in symbol_filter:
            continue
        _refuse_synthetic_file(path, allow_synthetic)
        target = destination / path.name
        if not has_bound:
            shutil.copy2(path, target)
            continue
        frame = pl.read_parquet(path).sort("date")
        if "date" not in frame.columns:
            raise ValueError(f"{path.name}: 'date' column required when start/end is given")
        date_expr = pl.col("date").cast(pl.Date)
        if start_bound is not None:
            frame = frame.filter(date_expr >= start_bound)
        if end_bound is not None:
            frame = frame.filter(date_expr <= end_bound)
        if frame.height == 0:
            continue
        tmp = target.with_name(target.name + ".tmp")
        frame.write_parquet(tmp, metadata=_sa_file_metadata(path))
        tmp.replace(target)
    return destination


# --- Feature transforms (C#-equivalent) ------------------------------------


def normalize_ohlcv_minmax(window: np.ndarray) -> np.ndarray:
    """Mirror of ``MLDataProcessor.NormalizeCandles`` for one window.

    ``window`` shape ``(W, 5)`` -> returns ``(W, 5)`` float32, bar-interleaved
    O, H, L, C, V. Price min is taken from the Low series, price max from the
    High series; a flat price range yields 0.5, a flat volume range yields 0.0.
    """
    w = np.asarray(window, dtype=np.float64)
    out = np.empty((w.shape[0], FEATURES_OHLCV), dtype=np.float64)

    min_price = w[:, LOW].min()
    max_price = w[:, HIGH].max()
    price_range = max_price - min_price

    prices = w[:, PRICE_SLICE]
    if price_range <= EPSILON:
        out[:, PRICE_SLICE] = 0.5
    else:
        out[:, PRICE_SLICE] = np.clip((prices - min_price) / price_range, 0.0, 1.0)

    vol_log = np.log(1.0 + np.maximum(0.0, w[:, VOLUME]))
    vol_range = vol_log.max() - vol_log.min()
    if vol_range <= EPSILON:
        out[:, VOLUME] = 0.0
    else:
        out[:, VOLUME] = np.clip((vol_log - vol_log.min()) / vol_range, 0.0, 1.0)

    return out.astype(np.float32)


def compute_log_returns(window: np.ndarray) -> np.ndarray:
    """Mirror of ``MLDataProcessor.ComputeLogReturns`` for one window.

    ``window`` shape ``(W, 5)`` -> returns ``(W, 1)`` float32. The first bar of
    the window is 0.0; any bar whose current or previous Close is non-positive is
    0.0; otherwise ``ln(Close_i / Close_{i-1})``.
    """
    close = np.asarray(window, dtype=np.float64)[:, CLOSE]
    out = np.zeros((close.shape[0], FEATURES_LOGRETURN), dtype=np.float64)
    for i in range(1, close.shape[0]):
        prev, curr = close[i - 1], close[i]
        if prev <= 0.0 or curr <= 0.0:
            out[i, 0] = 0.0
        else:
            out[i, 0] = np.log(curr / prev)
    return out.astype(np.float32)


def zscore_standardized(window: np.ndarray) -> np.ndarray:
    """Mirror of ``ComputeZScore`` applied per channel, interleaved per
    ``NormalizeZScoreOhlcv``.

    ``window`` shape ``(W, 5)`` -> returns ``(W, 5)`` float32. Each of the 5
    OHLCV channels is population Z-Score standardized independently across the
    window; a channel whose standard deviation is <= EPSILON becomes all 0.0.
    """
    w = np.asarray(window, dtype=np.float64)
    out = np.empty((w.shape[0], FEATURES_OHLCV), dtype=np.float64)
    for c in range(FEATURES_OHLCV):
        col = w[:, c]
        mu = col.mean()
        sigma = np.sqrt(np.mean((col - mu) ** 2))  # population std (ddof=0)
        out[:, c] = 0.0 if sigma <= EPSILON else (col - mu) / sigma
    return out.astype(np.float32)


def zscore_joint_standardized(window: np.ndarray) -> np.ndarray:
    """Mirror of ``MLDataProcessor.ComputeJointZScoreOhlcv`` for one window.

    O/H/L/C are standardized against a single pooled mean/std taken over all four
    price channels in the window at once; Volume is standardized on its own. A
    pooled affine transform is monotonic, so unlike per-channel
    :func:`zscore_standardized` this preserves candle geometry (Z(High) stays
    above Z(Open) when High > Open).

    ``window`` shape ``(W, 5)`` -> ``(W, 5)`` float32, interleaved O, H, L, C, V.
    A pooled price std <= EPSILON, or a flat volume channel, yields 0.0 there.
    """
    w = np.asarray(window, dtype=np.float64)
    out = np.empty((w.shape[0], FEATURES_OHLCV), dtype=np.float64)

    prices = w[:, PRICE_SLICE]
    mu = prices.mean()
    sigma = np.sqrt(np.mean((prices - mu) ** 2))
    out[:, PRICE_SLICE] = 0.0 if sigma <= EPSILON else (prices - mu) / sigma

    vol = w[:, VOLUME]
    vmu = vol.mean()
    vsigma = np.sqrt(np.mean((vol - vmu) ** 2))
    out[:, VOLUME] = 0.0 if vsigma <= EPSILON else (vol - vmu) / vsigma

    return out.astype(np.float32)


def compute_log_returns_ohlc(window: np.ndarray) -> np.ndarray:
    """Mirror of ``MLDataProcessor.ComputeLogReturnsOhlc`` for one window.

    Four intrabar log-return channels per bar, all dimensionless and (for the
    gap) causal:

    * ``gap  = ln(Open_i / Close_{i-1})``  (0.0 on the first bar)
    * ``hi   = ln(High_i / Open_i)``       (upper reach / buying pressure)
    * ``lo   = ln(Low_i / Open_i)``        (lower reach / selling pressure)
    * ``cl   = ln(Close_i / Open_i)``      (bar body)

    Any channel whose numerator or denominator is non-positive yields 0.0.

    ``window`` shape ``(W, 5)`` -> ``(W, 4)`` float32, columns [gap, hi, lo, cl].
    """
    w = np.asarray(window, dtype=np.float64)
    n = w.shape[0]
    out = np.zeros((n, FEATURES_LOGRETURN_OHLC), dtype=np.float64)
    for i in range(n):
        o, h, low, c = w[i, OPEN], w[i, HIGH], w[i, LOW], w[i, CLOSE]
        if i > 0:
            prev_close = w[i - 1, CLOSE]
            if prev_close > 0.0 and o > 0.0:
                out[i, 0] = np.log(o / prev_close)
        if o > 0.0:
            if h > 0.0:
                out[i, 1] = np.log(h / o)
            if low > 0.0:
                out[i, 2] = np.log(low / o)
            if c > 0.0:
                out[i, 3] = np.log(c / o)
    return out.astype(np.float32)


_FEATURE_DISPATCH = {
    "ohlcv_minmax": normalize_ohlcv_minmax,
    "log_return": compute_log_returns,
    "zscore": zscore_standardized,
    "zscore_joint": zscore_joint_standardized,
    "log_return_ohlc": compute_log_returns_ohlc,
}


def get_transform(feature_mode: str):
    """Return the C#-equivalent per-window feature transform callable for *feature_mode*.

    Public accessor so downstream modules never reach into the private dispatch table.
    """
    if feature_mode not in _FEATURE_DISPATCH:
        raise ValueError(f"Unknown feature_mode {feature_mode!r}; expected one of {FEATURE_MODES}")
    return _FEATURE_DISPATCH[feature_mode]


def feature_channels(feature_mode: str, feature_spec: dict | None = None) -> int:
    """Channels-per-bar for *feature_mode* (matches the ONNX input tensor's last dim).

    ``feature_spec`` is required (and its channel count is authoritative) when
    *feature_mode* is :data:`COMPOSED_FEATURES_MODE`; ignored for every other mode.
    """
    if feature_mode == COMPOSED_FEATURES_MODE:
        return len(_validate_feature_spec_channels(feature_spec))
    try:
        return _MODE_CHANNELS[feature_mode]
    except KeyError:
        raise ValueError(
            f"Unknown feature_mode {feature_mode!r}; expected one of {FEATURE_MODES}"
        ) from None


# --- Labeling -------------------------------------------------------------------


def make_label(anchor_close: float, future_close: float, threshold: float) -> int:
    """3-class label from the forward return ``(future - anchor) / anchor``.

    ``r > threshold`` -> Up(0); ``r < -threshold`` -> Down(1); else Neutral(2).
    ``future_close`` is the Close ``horizon`` *bars* (rows) after the anchor, not
    ``horizon`` calendar days -- see :func:`build_dataset`.
    """
    r = (future_close - anchor_close) / anchor_close
    if r > threshold:
        return CLASS_UP
    if r < -threshold:
        return CLASS_DOWN
    return CLASS_NEUTRAL


def resolve_class_weight_power(value: float | None) -> float:
    """The class-weight exponent of a run: ``None`` (flag not given) is ``DEFAULT_CLASS_WEIGHT_POWER``; otherwise a finite value in [0, 1]."""
    if value is None:
        return DEFAULT_CLASS_WEIGHT_POWER
    if not math.isfinite(value) or not 0.0 <= value <= 1.0:
        raise ValueError("--class-weight-power must be in [0, 1]")
    return float(value)


def class_weight_vector(y: np.ndarray, power: float | None = None) -> np.ndarray:
    """Per-class training weights ``(N / (K * N_c)) ** power`` for the classes 0..K-1 (K = ``len(CLASS_LABELS)``).

    A class that does not occur counts as 1, as it always did. With the default power 1 the result is the inverse-frequency
    weight itself (no power is applied), so the default is bit-identical to the former per-trainer formulas.
    """
    classes = len(CLASS_LABELS)
    counts = np.array([(y == c).sum() for c in range(classes)], dtype=np.float64)
    counts[counts == 0] = 1.0
    weights = counts.sum() / (classes * counts)
    exponent = resolve_class_weight_power(power)
    return weights if exponent == 1.0 else weights ** exponent


def make_regression_target(anchor_close: float, future_close: float) -> float:
    """Forward log return target: ``y = ln(future_close / anchor_close)``.

    ``future_close`` is the Close ``horizon`` *bars* after the anchor (see
    :func:`build_dataset`). Both prices must be strictly positive -- callers
    apply that guard before calling this (see ``target_type == "regression"``
    branch of :func:`build_dataset`), so this function itself does not re-check.
    """
    return float(np.log(future_close / anchor_close))


def wilder_atr(ohlcv: np.ndarray, period: int = DEFAULT_TB_ATR_PERIOD) -> np.ndarray:
    """Wilder-smoothed Average True Range, row-aligned with ``ohlcv``.

    Matches C# ``CoreAtrIndicator``: ``TR[i] = max(H[i]-L[i], |H[i]-C[i-1]|,
    |L[i]-C[i-1]|)`` for ``i >= 1``; ``ATR[period]`` is the simple mean of
    ``TR[1..period]`` and every later bar is ``(ATR[i-1]*(period-1) + TR[i]) /
    period``. Bars with no defined value (``i < period``) are ``nan``. Uses only
    bars at or before each index -- no look-ahead.
    """
    if period <= 0:
        raise ValueError("period must be positive")
    arr = np.asarray(ohlcv, dtype=np.float64)
    n = arr.shape[0]
    atr = np.full(n, np.nan, dtype=np.float64)
    if n < period + 1:
        return atr

    high, low, close = arr[:, HIGH], arr[:, LOW], arr[:, CLOSE]
    prev_close = close[:-1]
    tr = np.maximum.reduce([
        high[1:] - low[1:],
        np.abs(high[1:] - prev_close),
        np.abs(low[1:] - prev_close),
    ])  # tr[k] is the true range of bar k+1 (k = 0 .. n-2)

    atr[period] = tr[:period].mean()  # mean of TR[1..period]
    for i in range(period + 1, n):
        atr[i] = (atr[i - 1] * (period - 1) + tr[i - 1]) / period
    return atr


def label_triple_barrier(
    highs: np.ndarray,
    lows: np.ndarray,
    *,
    anchor: int,
    tp_price: float,
    sl_price: float,
    max_horizon: int,
) -> int:
    """3-class triple-barrier label for the anchor at index ``anchor``.

    Scans the ``max_horizon`` bars strictly after ``anchor`` (never the anchor bar
    itself and never a bar before it -- no look-ahead) using each bar's intraday
    high / low:

    * high reaches ``tp_price`` first  -> Up(0)   (take-profit)
    * low reaches ``sl_price`` first   -> Down(1) (stop-loss)
    * a single bar touches both        -> Down(1) (stop takes precedence)
    * neither barrier is touched in the window -> Neutral(2) (time-out)

    Returns ``CLASS_NEUTRAL`` when the barriers are not usable (non-finite, or
    ``tp_price <= sl_price``), so a caller with a degenerate ATR still gets a
    label rather than an exception.
    """
    if max_horizon <= 0:
        raise ValueError("max_horizon must be positive")
    if not (np.isfinite(tp_price) and np.isfinite(sl_price)) or tp_price <= sl_price:
        return CLASS_NEUTRAL

    last = min(anchor + max_horizon, highs.shape[0] - 1)
    for j in range(anchor + 1, last + 1):
        sl_hit = lows[j] <= sl_price
        tp_hit = highs[j] >= tp_price
        if sl_hit:
            return CLASS_DOWN
        if tp_hit:
            return CLASS_UP
    return CLASS_NEUTRAL


# --- Dataset assembly --------------------------------------------------------


def _effective_lags(feature_mode: str, feature_spec: dict | None,
                    lags: list[int] | tuple[int, ...] | None) -> tuple[int, ...]:
    """Use the same ordered lag contract for window construction and fold purging."""
    return fixed_scaler.validate_lags(
        feature_spec.get("lags", []) if feature_mode == COMPOSED_FEATURES_MODE and feature_spec
        else ([] if lags is None else list(lags))
    )


def build_dataset(
    ohlcv: np.ndarray,
    feature_mode: str,
    window: int = DEFAULT_WINDOW,
    horizon: int = DEFAULT_HORIZON,
    threshold: float = DEFAULT_THRESHOLD,
    *,
    feature_spec: dict | None = None,
    target_type: str = "classification",
    return_anchor_rows: bool = False,
    dates: np.ndarray | None = None,
    indicator_export_path: str | Path | None = None,
    fixed_zscore: bool = False,
    lags: list[int] | tuple[int, ...] | None = None,
):
    """Slide a *window* over one symbol's ``(rows, 5)`` OHLCV array.

    The prediction anchor is the window's last bar (index ``t + window - 1``);
    its label compares that Close against the Close *horizon* bars later. The
    window itself never references a bar beyond ``t + window - 1`` (no look-ahead).

    ``window`` and ``horizon`` are counts of bars (rows), never calendar days: a
    row missing from a trading halt or holiday shortens neither span. Use
    :func:`_date_gap_warning` output to spot histories where that matters.

    When ``feature_mode`` is :data:`COMPOSED_FEATURES_MODE`, *feature_spec* (a parsed
    ``{"channels": [...]}`` dict, mirroring C# ``Training.FeatureSpec``) selects the channels
    via :func:`compose_features_window` instead of a fixed transform; every other mode ignores
    *feature_spec* and behaves exactly as before. When *feature_spec* contains an Indicator-kind
    channel, *dates* (this symbol's full ``datetime64[D]`` OHLCV date column) and
    *indicator_export_path* (``TrainingJobConfig.IndicatorChannelExportPaths[symbol]``) are
    required and used once, up front, to build a date-aligned ``indicator_columns`` map via
    :func:`_build_indicator_columns` (see FR-04); every other mode/spec ignores both. A window
    whose Indicator-kind channel value is not yet available (warmup, i.e. ``NaN``) is skipped like
    any other not-yet-finite window (see FR-05) -- never zero-filled or forward-filled.

    ``target_type`` selects the learning objective (mirrors C# ``Training.TargetType`` /
    ``onnx_meta.TARGET_TYPES``): ``"classification"`` (default) keeps the existing 3-class
    :func:`make_label` behavior byte-for-byte. ``"regression"`` labels each window with the
    forward log return :func:`make_regression_target` and additionally excludes a window
    whose ``future`` Close is not strictly positive (ln() is undefined there; the existing
    non-finite/non-positive-anchor guard below still applies to both).

    Returns ``(X, y)`` with ``X`` shape ``(N, window, C)`` float32. For classification ``y``
    is shape ``(N,)`` int64 (class ids); for regression ``y`` is shape ``(N, 1)`` float32
    (log-return values), matching the ONNX trainer's ``[N, 1]`` target/output contract. When
    *return_anchor_rows* is true a third array is returned: ``anchor_rows`` int64 shape
    ``(N,)``, holding the source row index ``t + window - 1`` of each kept sample (skipped
    windows are absent, so this is not a fixed offset from the row).
    """
    if window <= 0 or horizon <= 0:
        raise ValueError("window and horizon must be positive")
    if target_type not in ("classification", "regression"):
        raise ValueError(
            f"target_type: unknown {target_type!r}; expected 'classification' or 'regression'"
        )

    effective_lags = _effective_lags(feature_mode, feature_spec, lags)
    if not fixed_zscore and effective_lags:
        raise ValueError("causal lags require fixed z-score")
    if fixed_zscore and feature_mode not in ("ohlcv_minmax", COMPOSED_FEATURES_MODE):
        raise ValueError("fixed z-score supports raw OHLCV or composed features")

    if feature_mode == COMPOSED_FEATURES_MODE:
        channels_spec = _validate_feature_spec_channels(feature_spec)
        if fixed_zscore and any(ch.get("normalization", "none") != "none" for ch in channels_spec):
            raise ValueError("fixed z-score cannot follow a per-window channel normalization")
        channels = len(channels_spec) * (1 + len(effective_lags))
        transform = None
        indicator_columns = _build_indicator_columns(channels_spec, dates, indicator_export_path)
    else:
        transform = get_transform(feature_mode)  # also validates feature_mode
        channels = feature_channels(feature_mode) * (1 + len(effective_lags))
        indicator_columns = None
    if (fixed_zscore or feature_mode == COMPOSED_FEATURES_MODE) and (
        channels > MAX_COMPOSED_CHANNELS or window * channels * 4 > MAX_COMPOSED_TENSOR_SIZE_MB * 1024 * 1024
    ):
        raise ValueError("expanded fixed feature tensor exceeds resource bounds")
    data = np.asarray(ohlcv, dtype=np.float64)
    n = data.shape[0]

    features: List[np.ndarray] = []
    labels: List[int] = []
    anchor_rows: List[int] = []
    last_start = n - window - horizon
    if (feature_mode == COMPOSED_FEATURES_MODE or fixed_zscore) and last_start + 1 > MAX_COMPOSED_BATCH_SAMPLES:
        raise ValueError(
            f"composed_features: {last_start + 1} candidate samples exceeds the MaxBatchSize "
            f"bound of {MAX_COMPOSED_BATCH_SAMPLES}"
        )
    for t in range(0, last_start + 1):
        if effective_lags and t < max(effective_lags):
            continue
        w = data[t:t + window]
        if not np.all(np.isfinite(w)):
            continue
        starts = (t, *(t - lag for lag in effective_lags))
        if indicator_columns is not None and any(
            not np.all(np.isfinite(values[start:start + window]))
            for start in starts for values in indicator_columns.values()
        ):
            # FR-05: at least one Indicator-kind channel has no value yet (warmup) somewhere in
            # this window -- exclude the sample, exactly like the raw-OHLCV finiteness check
            # above, rather than zero-filling or forward-filling it.
            continue
        anchor = data[t + window - 1, CLOSE]
        future = data[t + window - 1 + horizon, CLOSE]
        if anchor <= 0.0 or not np.isfinite(future):
            continue
        if target_type == "regression" and future <= 0.0:
            continue
        if fixed_zscore:
            parts = [
                compose_features_window(data, start, window, channels_spec, indicator_columns,
                                        raw_float64=True) if transform is None
                else data[start:start + window]
                for start in starts
            ]
            expanded = np.concatenate(parts, axis=1)
            if not np.isfinite(expanded).all():
                continue
            features.append(expanded)
        elif transform is None:
            features.append(compose_features_window(data, t, window, channels_spec, indicator_columns))
        else:
            features.append(transform(w))
        if target_type == "regression":
            labels.append(make_regression_target(anchor, future))
        else:
            labels.append(make_label(anchor, future, threshold))
        anchor_rows.append(t + window - 1)

    if not features:
        x = np.empty((0, window, channels), dtype=np.float64 if fixed_zscore else np.float32)
        y = (
            np.empty((0, 1), dtype=np.float32)
            if target_type == "regression"
            else np.empty((0,), dtype=np.int64)
        )
        if return_anchor_rows:
            return x, y, np.empty((0,), dtype=np.int64)
        return x, y

    x = np.stack(features).astype(np.float64 if fixed_zscore else np.float32)
    y = (
        np.asarray(labels, dtype=np.float32).reshape(-1, 1)
        if target_type == "regression"
        else np.asarray(labels, dtype=np.int64)
    )
    if return_anchor_rows:
        return x, y, np.asarray(anchor_rows, dtype=np.int64)
    return x, y


def _checked_cumulative_samples(total: int, added: int, feature_mode: str,
                                fixed_zscore: bool = False) -> int:
    """Apply the composed multi-symbol cap before appending another retained sample block."""
    total += added
    if (feature_mode == COMPOSED_FEATURES_MODE or fixed_zscore) and total > MAX_COMPOSED_BATCH_SAMPLES:
        raise ValueError(
            f"composed_features: cumulative sample count {total} across symbols "
            f"exceeds the MaxBatchSize bound of {MAX_COMPOSED_BATCH_SAMPLES}"
        )
    return total


def build_dataset_multi(
    symbols: Dict[str, np.ndarray],
    feature_mode: str,
    window: int = DEFAULT_WINDOW,
    horizon: int = DEFAULT_HORIZON,
    threshold: float = DEFAULT_THRESHOLD,
    *,
    feature_spec: dict | None = None,
    target_type: str = "classification",
    dates: Dict[str, np.ndarray] | None = None,
    indicator_export_paths: Dict[str, str] | None = None,
    fixed_zscore: bool = False,
    lags: list[int] | tuple[int, ...] | None = None,
) -> Tuple[np.ndarray, np.ndarray]:
    """Concatenate :func:`build_dataset` over many symbols (per-symbol windows only).

    For ``feature_mode == COMPOSED_FEATURES_MODE``, the cumulative sample count across all
    symbols is checked against :data:`MAX_COMPOSED_BATCH_SAMPLES` as each symbol is appended --
    a per-symbol-only check (already applied inside :func:`build_dataset`) cannot catch a
    multi-symbol aggregate that overflows the bound even though no single symbol does.

    ``target_type`` is forwarded to :func:`build_dataset` unchanged (default
    ``"classification"``; see that function for the ``"regression"`` shape/label change).

    ``dates``/``indicator_export_paths`` (both keyed by symbol, mirroring
    ``TrainingJobConfig.IndicatorChannelExportPaths``) are forwarded per-symbol to
    :func:`build_dataset`; a symbol missing from either map when *feature_spec* has an
    Indicator-kind channel surfaces as that symbol's own ``ValueError`` from
    :func:`_build_indicator_columns`, not a silent skip.
    """
    xs: List[np.ndarray] = []
    ys: List[np.ndarray] = []
    total_samples = 0
    for symbol, arr in symbols.items():
        x, y = build_dataset(
            arr, feature_mode, window, horizon, threshold,
            feature_spec=feature_spec, target_type=target_type,
            dates=dates.get(symbol) if dates is not None else None,
            indicator_export_path=(
                indicator_export_paths.get(symbol) if indicator_export_paths is not None else None
            ),
            fixed_zscore=fixed_zscore, lags=lags,
        )
        if x.shape[0] > 0:
            total_samples = _checked_cumulative_samples(total_samples, x.shape[0], feature_mode, fixed_zscore)
            xs.append(x)
            ys.append(y)
    channels = (
        len(_validate_feature_spec_channels(feature_spec))
        if feature_mode == COMPOSED_FEATURES_MODE
        else feature_channels(feature_mode)
    ) * (1 + len(feature_spec.get("lags", []) if feature_mode == COMPOSED_FEATURES_MODE and feature_spec else (lags or [])))
    if not xs:
        empty_y = (
            np.empty((0, 1), dtype=np.float32)
            if target_type == "regression"
            else np.empty((0,), dtype=np.int64)
        )
        return np.empty((0, window, channels), dtype=np.float64 if fixed_zscore else np.float32), empty_y
    return np.concatenate(xs, axis=0), np.concatenate(ys, axis=0)


def walk_forward_split(
    n_samples: int, n_splits: int = DEFAULT_WF_SPLITS, gap: int = 0
) -> List[Tuple[np.ndarray, np.ndarray]]:
    """Expanding-window time-series splits with an optional purge *gap*.

    Fold ``k`` trains on ``[0, end_k)`` and tests on the block that follows after
    ``gap`` samples are dropped, so every test index is at least ``gap + 1`` ahead
    of the last training index of the same fold. No shuffling.

    Sliding windows overlap: two samples that start ``d`` bars apart share
    ``window - d`` bars, and each label looks ``horizon`` bars ahead, so a naive
    train/test boundary leaks up to ``window + horizon - 1`` samples' worth of
    shared bars and future returns. Pass ``gap = window + horizon - 1`` to purge
    that overlap. A fold whose test block would be empty after the gap is dropped.
    """
    return [(train, test) for _, train, test in walk_forward_split_indexed(n_samples, n_splits, gap)]


def walk_forward_split_indexed(
    n_samples: int, n_splits: int = DEFAULT_WF_SPLITS, gap: int = 0
) -> List[Tuple[int, np.ndarray, np.ndarray]]:
    """The existing expanding split with its original fold number retained."""
    if n_samples <= 0 or n_splits <= 0:
        return []
    if gap < 0:
        raise ValueError("gap must be non-negative")
    fold_size = n_samples // (n_splits + 1)
    if fold_size == 0:
        return []

    splits: List[Tuple[int, np.ndarray, np.ndarray]] = []
    for k in range(n_splits):
        train_end = fold_size * (k + 1)
        test_start = train_end + gap
        test_end = n_samples if k == n_splits - 1 else train_end + fold_size
        if test_start >= test_end:
            continue
        train_idx = np.arange(0, train_end, dtype=np.int64)
        test_idx = np.arange(test_start, test_end, dtype=np.int64)
        splits.append((k, train_idx, test_idx))
    return splits


# --- T13 Bagging (decisions 13-1=B, 13-2): time-series block bootstrap of the FIT indices ----------

# Share of a symbol's contiguous blocks drawn (with replacement) for one bagging member.
BAGGING_FRACTION: float = 0.8


@dataclasses.dataclass(frozen=True)
class BaggingSpec:
    """One bagging member: which member of how many, the run seed, and the drawn block share."""
    index: int
    count: int
    seed: int
    fraction: float = BAGGING_FRACTION
    # Bootstrap block length in samples; ``None`` resolves to ``bagging_block_length(window, horizon)``.
    block_length: int | None = None

    def validate(self) -> None:
        if self.count < 1 or not 0 <= self.index < self.count:
            raise ValueError("bagging member index must lie within the member count")
        if type(self.seed) is not int or self.seed < 0:
            raise ValueError("bagging seed must be a non-negative integer")
        if not math.isfinite(self.fraction) or not 0 < self.fraction <= 1:
            raise ValueError("bagging fraction must lie in (0, 1]")
        if self.block_length is not None and (type(self.block_length) is not int or self.block_length < 1):
            raise ValueError("bagging block length must be a positive integer")

    def resolved_block_length(self, window: int, horizon: int) -> int:
        return bagging_block_length(window, horizon) if self.block_length is None else self.block_length


def bagging_block_length(window: int, horizon: int) -> int:
    """Bootstrap block length in samples: ``window + horizon - 1`` -- the span one sliding window plus
    its forward label covers (the same quantity :func:`resolve_purge_gap` resolves ``None`` to), so a
    block is the shortest unit that does not split a window/label dependency chain."""
    return resolve_purge_gap(window, horizon, None)


def bagging_block_bootstrap(train_idx: np.ndarray, block_length: int, fraction: float,
                            seed_key: Tuple[int, ...]) -> np.ndarray:
    """Time-series block bootstrap of one symbol's fit indices.

    ``train_idx`` is cut into consecutive blocks of ``block_length`` positions (the last may be
    shorter). ``ceil(fraction * n_blocks)`` blocks are drawn WITH replacement, ordered by block
    position so chronological order is preserved. Only indices already inside ``train_idx`` are
    ever returned, so no validation, calibration or test row can enter. The generator is
    ``SeedSequence(seed_key[0], spawn_key=seed_key[1:])`` (member, fold, symbol rank), so every
    stream is independent of iteration order. ``ceil`` is exact (rational arithmetic).
    """
    indices = np.asarray(train_idx, dtype=np.int64).reshape(-1)
    if block_length < 1:
        raise ValueError("bagging block length must be positive")
    if not math.isfinite(fraction) or not 0 < fraction <= 1:
        raise ValueError("bagging fraction must lie in (0, 1]")
    if len(seed_key) < 1 or any(type(k) is not int or k < 0 for k in seed_key):
        raise ValueError("bagging seed key must be non-negative integers")
    if indices.size == 0:
        return indices
    n_blocks = -(-indices.size // block_length)
    draws = max(1, math.ceil(fractions.Fraction(repr(float(fraction))) * n_blocks))
    rng = np.random.default_rng(np.random.SeedSequence(seed_key[0], spawn_key=tuple(seed_key[1:])))
    chosen = np.sort(rng.integers(0, n_blocks, size=draws))
    return np.concatenate([indices[b * block_length:(b + 1) * block_length] for b in chosen])


def bagging_member_seed(run_seed: int, member: int) -> int:
    """Per-member trainer seed (weight init / shuffling): ``SeedSequence(run_seed).spawn(M)[i]``."""
    if type(run_seed) is not int or run_seed < 0 or member < 0:
        raise ValueError("bagging seeds must be non-negative integers")
    return int(np.random.SeedSequence(run_seed, spawn_key=(member,)).generate_state(1)[0])


def add_bagging_arguments(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("--bag-index", type=int, default=None,
                        help="Bagging member index; fits on a time-series block bootstrap of its train side.")
    parser.add_argument("--bag-count", type=int, default=None, help="Bagging member count.")
    parser.add_argument("--bag-seed", type=int, default=None, help="Run seed the bootstrap streams derive from.")
    parser.add_argument("--bag-fraction", type=float, default=BAGGING_FRACTION,
                        help="Share of blocks drawn per symbol (ceil).")
    parser.add_argument("--bag-block-length", type=int, default=None,
                        help="Bootstrap block length in samples (default: window + horizon - 1).")


def add_meta_segment_argument(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("--meta-segment", action="store_true",
                        help="Carve the stacking meta segment (the same time-ordered tail as --calibration) out of the outer "
                             "train side without stamping a calibration reference (requires --outer-fold-index).")


def holdout_segment_requested(args: argparse.Namespace) -> bool:
    """Whether the fit/validation windows must exclude a dedicated tail segment: a calibration segment or a meta segment.

    Both use the identical carve (:func:`independent_fold_data` with ``calibration=True``); only ``--calibration`` stamps the
    calibration reference into the ONNX. getattr: hand-assembled namespaces never set either option."""
    return bool(getattr(args, "calibration", False) or getattr(args, "meta_segment", False))


def check_meta_segment(args: argparse.Namespace, target_type: str) -> None:
    """``--meta-segment`` needs an independent outer fold on a classification target and excludes ``--calibration``."""
    if getattr(args, "meta_segment", False) and (
            args.outer_fold_index is None or target_type != "classification" or getattr(args, "calibration", False)):
        raise SystemExit("--meta-segment requires --outer-fold-index and a classification target, and excludes --calibration")


def bagging_from_args(args: argparse.Namespace) -> BaggingSpec | None:
    """The bagging spec a trainer namespace asks for, or ``None``. Half-specified input is rejected."""
    # getattr: callers that assemble a Namespace by hand (integration checks) never set the bagging options
    given = (getattr(args, "bag_index", None), getattr(args, "bag_count", None), getattr(args, "bag_seed", None))
    if all(value is None for value in given):
        return None
    if any(value is None for value in given):
        raise ValueError("--bag-index, --bag-count and --bag-seed must be given together")
    spec = BaggingSpec(index=given[0], count=given[1], seed=given[2],
                       fraction=getattr(args, "bag_fraction", BAGGING_FRACTION),
                       block_length=getattr(args, "bag_block_length", None))
    spec.validate()
    return spec


def resolve_purge_gap(window: int, horizon: int, gap: int | None = None) -> int:
    """Purge margin in bars a walk-forward split drops between each fold's train
    and test blocks.

    ``None`` resolves to ``window + horizon - 1`` -- the overlap a sliding window
    plus its forward label spans, which is the smallest gap that fully purges
    boundary leakage (see :func:`walk_forward_split`). An explicit value passes
    through unchanged; non-negativity is enforced downstream by
    :func:`walk_forward_split` (``gap < 0`` -> ``ValueError``). Single source of
    truth for this default, mirrored on the C# side by
    ``WalkForwardDataRequirement.MinimumRawBars``'s ``windowOffset``.
    """
    return (window + horizon - 1) if gap is None else gap


def resolve_oos_cutoff(max_date: datetime.date, tail_days: int) -> datetime.date:
    """The boundary date that splits one symbol's rows into the main block and the
    fixed out-of-sample tail.

    ``cutoff = max_date - tail_days`` calendar days. Rows with ``date <= cutoff``
    are the main block (training + walk-forward cross-validation); rows with
    ``date > cutoff`` are the out-of-sample tail, scored exactly once. Single
    source of truth for this boundary, shared by :func:`oos_split` (NumPy,
    whole-array masking) and :func:`materialize_main_dir` (Polars, row filtering)
    so the date arithmetic and the ``<=`` / ``>`` convention cannot drift between
    the two. Callers own the ``tail_days <= 0`` passthrough short-circuit; this
    function always computes the offset.
    """
    return max_date - datetime.timedelta(days=int(tail_days))


def common_end_date(dates: Dict[str, np.ndarray]) -> datetime.date:
    """Last calendar date available to every selected symbol."""
    if not dates:
        raise ValueError("selected symbols have no dates")
    ends = []
    for sym, values in dates.items():
        d = np.asarray(values).astype("datetime64[D]").reshape(-1)
        if len(d) == 0 or np.any(d[1:] <= d[:-1]):
            raise ValueError(f"dates for {sym!r} must be strictly increasing and non-empty")
        ends.append(d[-1].astype(object))
    return min(ends)


def oos_split(
    ohlcv: np.ndarray, dates: np.ndarray, tail_days: int,
    common_end: datetime.date | None = None,
) -> Tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Carve a fixed out-of-sample tail off the end of one symbol's rows.

    Every row whose ``date`` lies within ``tail_days`` calendar days of
    ``common_end`` (or this symbol's last date when omitted) goes to the
    out-of-sample block; the rest is the main block used
    for training and walk-forward cross-validation. The tail is by construction
    the newest rows, so nothing in the main block sees it (no look-ahead), and it
    is meant to be scored exactly once. ``dates`` MUST be row-aligned with
    ``ohlcv``. ``tail_days <= 0`` returns the whole input as the main block and
    empty out-of-sample arrays.

    Returns ``(main_ohlcv, main_dates, oos_ohlcv, oos_dates)`` with chronological
    order preserved on both sides.
    """
    arr = np.asarray(ohlcv)
    d = np.asarray(dates).astype("datetime64[D]").reshape(-1)
    if d.shape[0] != arr.shape[0]:
        raise ValueError(
            f"oos_split: dates ({d.shape[0]}) and ohlcv ({arr.shape[0]}) rows disagree"
        )
    if common_end is not None:
        within_common_end = d <= np.datetime64(common_end)
        arr, d = arr[within_common_end], d[within_common_end]
    if tail_days <= 0 or arr.shape[0] == 0:
        empty_rows = arr[:0]
        return arr, d, empty_rows, d[:0]

    cutoff = np.datetime64(resolve_oos_cutoff(common_end or d.max().astype(object), tail_days))
    oos_mask = d > cutoff
    main_mask = ~oos_mask
    return arr[main_mask], d[main_mask], arr[oos_mask], d[oos_mask]


def materialize_main_dir(src_dir: Path | str, dst_dir: Path | str, *, oos_tail_days: int,
                         common_end: datetime.date | None = None, allow_synthetic: bool = False) -> Path:
    """Write only the "main" (non-out-of-sample) rows of every symbol in *src_dir*
    into *dst_dir*, using the same supplied common boundary :func:`oos_split` uses --
    both call :func:`resolve_oos_cutoff`, so this Polars row filter and that NumPy
    mask cannot diverge.

    Meant to run before a trainer (or fold evaluation) sees the directory, so the
    tail that :func:`oos_split` later carves off for a one-time out-of-sample score
    was never available for fitting, early stopping, or fold-wise validation in the
    first place. ``oos_tail_days <= 0`` copies every file through unchanged only
    when ``common_end`` is also omitted; otherwise later rows are truncated.
    A file with no ``date`` column raises ``ValueError`` (the same
    requirement :func:`oos_split` has for locating the boundary). Synthetic sources are refused
    unless *allow_synthetic*; when allowed, a rewritten file keeps its ``sa.*`` metadata.
    """
    source = Path(src_dir)
    if not source.is_dir():
        raise FileNotFoundError(f"Data directory not found: {source}")
    _refuse_synthetic_dir(source, allow_synthetic)
    destination = Path(dst_dir)
    destination.mkdir(parents=True, exist_ok=True)

    for path in sorted(source.glob("*.parquet")):
        _refuse_synthetic_file(path, allow_synthetic)
        target = destination / path.name
        if oos_tail_days <= 0 and common_end is None:
            shutil.copy2(path, target)
            continue
        frame = pl.read_parquet(path).sort("date")
        if "date" not in frame.columns:
            raise ValueError(f"{path.name}: 'date' column required to exclude an out-of-sample tail")
        if frame.height == 0:
            continue
        date_expr = pl.col("date").cast(pl.Date)
        d_max = frame.select(date_expr.max()).item()
        end = common_end or d_max
        cutoff = resolve_oos_cutoff(end, oos_tail_days) if oos_tail_days > 0 else end
        frame = frame.filter(date_expr <= cutoff)
        if frame.height == 0:
            continue
        tmp = target.with_name(target.name + ".tmp")
        frame.write_parquet(tmp, metadata=_sa_file_metadata(path))
        tmp.replace(target)
    return destination


def _last_fold(
    arr: np.ndarray,
    feature_mode: str,
    window: int,
    horizon: int,
    threshold: float,
    n_splits: int,
    resolved_gap: int,
    feature_spec: dict | None = None,
    target_type: str = "classification",
    dates: np.ndarray | None = None,
    indicator_export_path: str | Path | None = None,
    fixed_zscore: bool = False,
    lags: list[int] | tuple[int, ...] | None = None,
):
    """Windows for one symbol plus its final expanding-window fold.

    Shared by :func:`split_symbols_chronological` and :func:`train_val_date_ranges`
    so the "build windows, take the last walk-forward fold" rule has a single
    implementation. Returns ``(x, y, anchor_rows, train_idx, val_idx)``, or
    ``None`` when the symbol yields no windows or no usable fold.

    ``dates``/``indicator_export_path`` are forwarded to :func:`build_dataset` unchanged
    (only meaningful when *feature_spec* has an Indicator-kind channel).
    """
    x, y, anchor_rows = build_dataset(
        arr, feature_mode, window, horizon, threshold,
        feature_spec=feature_spec, target_type=target_type, return_anchor_rows=True,
        dates=dates, indicator_export_path=indicator_export_path,
        fixed_zscore=fixed_zscore, lags=lags,
    )
    if x.shape[0] == 0:
        return None
    folds = walk_forward_split(x.shape[0], n_splits=n_splits, gap=resolved_gap)
    if not folds:
        return None
    train_idx, val_idx = folds[-1]
    return x, y, anchor_rows, train_idx, val_idx


# Public name for offline tools that must identify single windows of the legacy last-fold split (counterfactual.py).
last_fold = _last_fold


def _feature_start_function(feature_mode: str, feature_spec: dict | None,
                            lags: list[int] | tuple[int, ...] | None, window: int):
    """``anchor_row -> first source row a window anchored there reads`` (also accepts an ndarray of anchors).

    Single owner of the rule: ``window - 1`` bars back, plus the deepest lag, plus one bar when a True High/Low
    channel reads the previous close at the window's first bar.
    """
    max_lag = max(_effective_lags(feature_mode, feature_spec, lags), default=0)
    previous_close = int(feature_mode == COMPOSED_FEATURES_MODE and feature_spec is not None
                         and any(ch.get("kind") == "price" and ch.get("price") in
                                 ("true_high", "true_low") for ch in feature_spec.get("channels", [])))

    def feature_start(anchor):
        return np.maximum(0, np.asarray(anchor) - window + 1 - max_lag - previous_close) \
            if isinstance(anchor, np.ndarray) else max(0, anchor - window + 1 - max_lag - previous_close)
    return feature_start


def independent_fold_data(
    symbols: Dict[str, np.ndarray], dates: Dict[str, np.ndarray],
    *, feature_mode: str, window: int, horizon: int, threshold: float,
    n_splits: int, gap: int | None, fold_index: int,
    feature_spec: dict | None = None, target_type: str = "classification",
    indicator_export_paths: Dict[str, str] | None = None, inner: bool = False,
    fixed_zscore: bool = False, lags: list[int] | tuple[int, ...] | None = None,
    calibration: bool = False, calibration_out: Dict[str, np.ndarray] | None = None,
) -> Dict[str, Tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray, np.ndarray]]:
    """Select one original outer fold, optionally splitting its train side for fitting.

    Each symbol keeps its original fold ID. Train labels must finish before the
    earliest test feature begins across *all* selected symbols. The same rule is
    applied to the inner validation boundary when ``inner`` is true.

    ``calibration`` (requires ``inner``) first carves a calibration segment from the tail of
    the outer train side by the same rule; the returned fit/validation pair is then taken from
    what precedes it. The segment's sample indices are written to ``calibration_out`` (keyed by
    symbol). With ``calibration`` false the result is exactly the legacy split.
    """
    if not symbols or fold_index < 0 or fold_index >= n_splits:
        raise ValueError("independent fold requires symbols and a valid original fold index")
    if calibration and not inner:
        raise ValueError("a calibration segment requires the inner fit/validation split")
    resolved_gap = resolve_purge_gap(window, horizon, gap)
    feature_start = _feature_start_function(feature_mode, feature_spec, lags, window)
    selected = {}
    outer_starts = []
    for sym, arr in symbols.items():
        if sym not in dates:
            raise ValueError(f"missing dates for selected symbol {sym!r}")
        d = np.asarray(dates[sym]).astype("datetime64[D]").reshape(-1)
        if len(d) != len(arr) or len(d) == 0 or np.any(d[1:] <= d[:-1]):
            raise ValueError(f"dates for {sym!r} must be non-empty, aligned and strictly increasing")
        x, y, anchors = build_dataset(
            arr, feature_mode, window, horizon, threshold,
            feature_spec=feature_spec, target_type=target_type, return_anchor_rows=True,
            dates=d, indicator_export_path=(
                indicator_export_paths.get(sym) if indicator_export_paths else None),
            fixed_zscore=fixed_zscore, lags=lags,
        )
        folds = {number: (train, test) for number, train, test in
                 walk_forward_split_indexed(len(x), n_splits, resolved_gap)}
        if fold_index not in folds:
            raise ValueError(
                f"selected symbol {sym!r} has no usable original fold {fold_index}: it has {len(x)} windows for "
                f"{n_splits} splits with a purge gap of {resolved_gap}; use a longer history or a finer timeframe, "
                "or a shorter window / horizon / gap, or fewer splits")
        train, test = folds[fold_index]
        outer_starts.append(d[feature_start(int(anchors[test[0]]))])
        selected[sym] = (x, y, anchors, train, test, d)

    earliest_outer_start = min(outer_starts)
    outer = {}
    for sym, (x, y, anchors, train, test, d) in selected.items():
        train = train[d[anchors[train] + horizon] < earliest_outer_start]
        if not len(train) or not len(test):
            raise ValueError(f"selected symbol {sym!r} has empty purged outer fold {fold_index}")
        outer[sym] = (x, y, anchors, train, test)
    if not inner:
        return outer

    sym_dates = {sym: parts[-1] for sym, parts in selected.items()}
    inner_source = {sym: (x, y, anchors, train) for sym, (x, y, anchors, train, _test) in outer.items()}
    if calibration:
        # A dedicated calibration segment is the time-ordered tail of the outer train side.
        # The fit/validation pair is then carved from what precedes it, so the calibrator never
        # sees data the model fitted or early-stopped on, and never sees the outer test.
        carved = _carve_tail(inner_source, sym_dates, feature_start, horizon, n_splits,
                             resolved_gap, "calibration", "calibration")
        if calibration_out is not None:
            calibration_out.update({sym: tail for sym, (_x, _y, _a, _head, tail) in carved.items()})
        inner_source = {sym: (x, y, anchors, head) for sym, (x, y, anchors, head, _tail) in carved.items()}
    return _carve_tail(inner_source, sym_dates, feature_start, horizon, n_splits,
                       resolved_gap, "inner validation", "inner")


def _carve_tail(items, sym_dates, feature_start, horizon: int, n_splits: int, gap: int,
                kind: str, short: str):
    """Split each symbol's ordered train indices into ``(head, tail)`` with the last
    walk-forward fold, then purge every head whose label ends at or after the earliest tail
    feature start across *all* symbols. Shared by the inner validation boundary and the
    calibration segment so both apply the identical rule."""
    candidates = {}
    starts = []
    for sym, (x, y, anchors, train) in items.items():
        folds = walk_forward_split_indexed(len(train), n_splits, gap)
        if not folds:
            raise ValueError(
                f"selected symbol {sym!r} has no usable {kind} fold: its train side has {len(train)} windows for "
                f"{n_splits} splits with a purge gap of {gap}; use a longer history or a finer timeframe, or a shorter "
                "window / horizon / gap, or fewer splits")
        _, head_index, tail_index = folds[-1]
        head, tail = train[head_index], train[tail_index]
        starts.append(sym_dates[sym][feature_start(int(anchors[tail[0]]))])
        candidates[sym] = (x, y, anchors, head, tail)
    earliest_start = min(starts)
    result = {}
    for sym, (x, y, anchors, head, tail) in candidates.items():
        d = sym_dates[sym]
        head = head[d[anchors[head] + horizon] < earliest_start]
        if not len(head) or not len(tail):
            raise ValueError(f"selected symbol {sym!r} has empty purged {short} fold")
        result[sym] = (x, y, anchors, head, tail)
    return result


# --- T14 CPCV (decisions 13-16 .. 13-22): combinatorial purged cross-validation, evaluation only -------
# A separate split strategy: it never changes ``walk_forward_split*`` or the expanding outer folds.

CPCV_DEFAULT_GROUPS: int = 6
CPCV_DEFAULT_TEST_GROUPS: int = 2
# Safety bounds (code Limits, mirrored by C# TrainingCpcvContract): the combination count is compared against
# the cap BEFORE it is formed, so an oversized request fails explicitly instead of being shrunk silently.
CPCV_MAX_GROUPS: int = 20
CPCV_MAX_COMBINATIONS: int = 45


def cpcv_combination_count(groups: int, test_groups: int, cap: int = CPCV_MAX_COMBINATIONS) -> int:
    """``C(groups, test_groups)`` with ``1 <= test_groups < groups``; raises once the running value would exceed ``cap``.

    The running value is compared with ``cap`` after every step, so it never exceeds ``cap`` before the next
    multiplication and every product stays below ``cap * groups`` (the C# mirror relies on this to stay inside ``long``).
    """
    if type(groups) is not int or type(test_groups) is not int:
        raise ValueError("CPCV group counts must be integers")
    if not 1 <= test_groups < groups:
        raise ValueError("CPCV requires 1 <= test groups < groups")
    if groups > CPCV_MAX_GROUPS:
        raise ValueError(f"CPCV groups must not exceed {CPCV_MAX_GROUPS}")
    k = min(test_groups, groups - test_groups)
    count = 1
    for i in range(1, k + 1):
        count = count * (groups - k + i) // i
        if count > cap:
            raise ValueError(f"CPCV would need more than {cap} combinations; reduce the groups or test groups")
    return count


def cpcv_combination(groups: int, test_groups: int, index: int) -> Tuple[int, ...]:
    """The ``index``-th test-group set in lexicographic order (0-based)."""
    total = cpcv_combination_count(groups, test_groups)
    if type(index) is not int or not 0 <= index < total:
        raise ValueError("CPCV combination index is out of range")
    chosen: List[int] = []
    remaining = index
    start = 0
    for position in range(test_groups):
        for candidate in range(start, groups):
            block = math.comb(groups - candidate - 1, test_groups - position - 1)
            if remaining < block:
                chosen.append(candidate)
                start = candidate + 1
                break
            remaining -= block
    return tuple(chosen)


@dataclasses.dataclass(frozen=True)
class CpcvSpec:
    """One CPCV combination: ``groups`` consecutive calendar groups, ``test_groups`` held out per combination."""
    groups: int
    test_groups: int
    combination: int

    def validate(self) -> None:
        cpcv_combination(self.groups, self.test_groups, self.combination)

    @property
    def test_set(self) -> Tuple[int, ...]:
        return cpcv_combination(self.groups, self.test_groups, self.combination)


def cpcv_group_bounds(all_dates, groups: int) -> List[Tuple[np.datetime64, np.datetime64]]:
    """Inclusive ``(first, last)`` calendar dates of ``groups`` consecutive groups over the common calendar.

    The calendar is the sorted union of every selected symbol's dates; with ``n`` dates, ``q = n // groups`` and
    ``r = n % groups``, the first ``r`` groups hold ``q + 1`` dates and the rest ``q`` (13-18=A: a different
    strategy from the walk-forward split, which gives the remainder to the final fold).
    """
    calendar = np.unique(np.asarray(all_dates).astype("datetime64[D]"))
    if calendar.size < groups:
        raise ValueError("the common calendar has fewer dates than CPCV groups")
    quotient, remainder = divmod(int(calendar.size), groups)
    sizes = [quotient + 1 if g < remainder else quotient for g in range(groups)]
    last = np.cumsum(sizes) - 1
    first = last - np.asarray(sizes) + 1
    return [(calendar[a], calendar[b]) for a, b in zip(first, last)]


def _cpcv_group_layout(
    symbols: Dict[str, np.ndarray], dates: Dict[str, np.ndarray], *, groups: int, feature_mode: str, window: int,
    horizon: int, threshold: float, feature_spec: dict | None, target_type: str,
    indicator_export_paths: Dict[str, str] | None, fixed_zscore: bool,
    lags: list[int] | tuple[int, ...] | None, feature_start,
):
    """Shared group layout of every CPCV combination: ``(sym_dates, bounds, built, group_of)``.

    ``built[sym]`` is ``(x, y, anchor_rows, feature_start_rows, anchor_dates, feature_dates, label_dates)`` and
    ``group_of[sym]`` the calendar group of each window's anchor date. It is independent of the combination, so
    :func:`cpcv_fold_data` and :func:`cpcv_group_window_counts` read the one definition.
    """
    if not symbols:
        raise ValueError("CPCV requires symbols")
    sym_dates: Dict[str, np.ndarray] = {}
    for sym in symbols:
        if sym not in dates:
            raise ValueError(f"missing dates for selected symbol {sym!r}")
        d = np.asarray(dates[sym]).astype("datetime64[D]").reshape(-1)
        if len(d) != len(symbols[sym]) or len(d) == 0 or np.any(d[1:] <= d[:-1]):
            raise ValueError(f"dates for {sym!r} must be non-empty, aligned and strictly increasing")
        sym_dates[sym] = d
    bounds = cpcv_group_bounds(np.concatenate(list(sym_dates.values())), groups)
    group_starts = np.array([first for first, _ in bounds], dtype="datetime64[D]")

    built = {}
    for sym, arr in symbols.items():
        d = sym_dates[sym]
        x, y, anchors = build_dataset(
            arr, feature_mode, window, horizon, threshold,
            feature_spec=feature_spec, target_type=target_type, return_anchor_rows=True,
            dates=d, indicator_export_path=(indicator_export_paths.get(sym) if indicator_export_paths else None),
            fixed_zscore=fixed_zscore, lags=lags,
        )
        anchors = np.asarray(anchors, dtype=np.int64)
        starts = np.asarray(feature_start(anchors), dtype=np.int64)
        built[sym] = (x, y, anchors, starts, d[anchors], d[starts], d[np.minimum(anchors + horizon, len(d) - 1)])

    group_of = {sym: np.searchsorted(group_starts, v[4], side="right") - 1 for sym, v in built.items()}
    return sym_dates, bounds, built, group_of


def cpcv_group_window_counts(
    symbols: Dict[str, np.ndarray], dates: Dict[str, np.ndarray], *,
    feature_mode: str, window: int, horizon: int, threshold: float, groups: int,
    feature_spec: dict | None = None, target_type: str = "classification",
    indicator_export_paths: Dict[str, str] | None = None,
    fixed_zscore: bool = False, lags: list[int] | tuple[int, ...] | None = None,
) -> List[Dict[str, object]]:
    """Windows per CPCV calendar group, per symbol (before purge and embargo).

    One entry per group ``{"group": g, "windows": n, "symbol_windows": {symbol: n}}``; a symbol without windows in a
    group is absent from ``symbol_windows`` (the same rule :func:`cpcv_fold_data` applies to its output).
    """
    feature_start = _feature_start_function(feature_mode, feature_spec, lags, window)
    _, _, _, group_of = _cpcv_group_layout(
        symbols, dates, groups=groups, feature_mode=feature_mode, window=window, horizon=horizon,
        threshold=threshold, feature_spec=feature_spec, target_type=target_type,
        indicator_export_paths=indicator_export_paths, fixed_zscore=fixed_zscore, lags=lags,
        feature_start=feature_start)
    counts: List[Dict[str, object]] = []
    for g in range(groups):
        per_symbol = {sym: int((assigned == g).sum()) for sym, assigned in group_of.items()}
        per_symbol = {sym: n for sym, n in per_symbol.items() if n > 0}
        counts.append({"group": g, "windows": sum(per_symbol.values()), "symbol_windows": per_symbol})
    return counts


def cpcv_fold_data(
    symbols: Dict[str, np.ndarray], dates: Dict[str, np.ndarray], *,
    feature_mode: str, window: int, horizon: int, threshold: float, n_splits: int, gap: int | None,
    spec: CpcvSpec, feature_spec: dict | None = None, target_type: str = "classification",
    indicator_export_paths: Dict[str, str] | None = None, inner: bool = False,
    fixed_zscore: bool = False, lags: list[int] | tuple[int, ...] | None = None,
) -> Dict[str, Tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray, np.ndarray]]:
    """One CPCV combination: per symbol ``(x, y, anchor_rows, train_idx, test_idx)``.

    * **Groups** (13-19=A): the common calendar is cut once, so every symbol shares the boundaries; a window
      belongs to the group of its anchor date; a symbol without windows in a group is simply absent from it.
    * **Purge** (13-20=A): each test group's *span* is ``[earliest feature date, latest label-end date]`` over
      its windows of all symbols; a train window whose information interval ``[feature start, anchor + horizon]``
      intersects any test span is dropped.
    * **Embargo** (13-20=A): in bars of the symbol's own history, ``horizon`` bars after each test span.
    * Train windows come from both sides of a test group (that is what CPCV is); the past-only rule of the
      expanding split is therefore deliberately NOT applied here (no silent exemption: this is a different strategy).

    With ``inner`` the train side is split into fit / validation with the same tail rule as the other inner splits;
    symbols that cannot supply a fit and a validation block are left out of that split. Raises when no train or no
    test window remains.
    """
    spec.validate()
    resolved_gap = resolve_purge_gap(window, horizon, gap)
    feature_start = _feature_start_function(feature_mode, feature_spec, lags, window)
    test_set = spec.test_set
    sym_dates, _, built, group_of = _cpcv_group_layout(
        symbols, dates, groups=spec.groups, feature_mode=feature_mode, window=window, horizon=horizon,
        threshold=threshold, feature_spec=feature_spec, target_type=target_type,
        indicator_export_paths=indicator_export_paths, fixed_zscore=fixed_zscore, lags=lags,
        feature_start=feature_start)
    spans = []
    for g in test_set:
        firsts = [v[5][group_of[sym] == g].min() for sym, v in built.items() if (group_of[sym] == g).any()]
        lasts = [v[6][group_of[sym] == g].max() for sym, v in built.items() if (group_of[sym] == g).any()]
        if not firsts:
            raise ValueError(f"CPCV group {g} has no windows")
        spans.append((min(firsts), max(lasts)))

    outer = {}
    for sym, (x, y, anchors, starts, _anchor_dates, feature_dates, label_dates) in built.items():
        d = sym_dates[sym]
        in_test = np.isin(group_of[sym], test_set)
        excluded = in_test.copy()
        for span_start, span_end in spans:
            excluded |= (feature_dates <= span_end) & (label_dates >= span_start)
            last_row = int(np.searchsorted(d, span_end, side="right")) - 1
            excluded |= (starts > last_row) & (starts <= last_row + horizon)
        train = np.flatnonzero(~excluded)
        test = np.flatnonzero(in_test)
        outer[sym] = (x, y, anchors, train, test)
    if not any(len(v[3]) for v in outer.values()) or not any(len(v[4]) for v in outer.values()):
        raise ValueError("CPCV combination leaves no train or no test window after purge and embargo")
    if not inner:
        return {sym: v for sym, v in outer.items() if len(v[4])}

    candidates = {sym: v for sym, v in outer.items() if len(v[3])}
    while candidates:
        items = {sym: (x, y, anchors, train) for sym, (x, y, anchors, train, _test) in candidates.items()}
        try:
            return _carve_tail(items, sym_dates, feature_start, horizon, n_splits, resolved_gap,
                               "CPCV inner validation", "CPCV inner")
        except ValueError as error:
            failing = [sym for sym in candidates if f"selected symbol {sym!r}" in str(error)]
            if not failing:
                raise
            for sym in failing:
                del candidates[sym]
    raise ValueError("CPCV train side is too short for an inner validation block")


def add_cpcv_arguments(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("--cpcv-groups", type=int, default=None,
                        help="CPCV: fit one combination (groups N); evaluation-only, never published.")
    parser.add_argument("--cpcv-test-groups", type=int, default=None, help="CPCV: test groups k per combination.")
    parser.add_argument("--cpcv-combination", type=int, default=None, help="CPCV: 0-based combination index.")


def cpcv_from_args(args: argparse.Namespace) -> CpcvSpec | None:
    given = (getattr(args, "cpcv_groups", None), getattr(args, "cpcv_test_groups", None),
             getattr(args, "cpcv_combination", None))
    if all(value is None for value in given):
        return None
    if any(value is None for value in given):
        raise ValueError("--cpcv-groups, --cpcv-test-groups and --cpcv-combination must be given together")
    spec = CpcvSpec(groups=given[0], test_groups=given[1], combination=given[2])
    spec.validate()
    return spec


def split_symbols_chronological(
    symbols: Dict[str, np.ndarray],
    feature_mode: str,
    window: int = DEFAULT_WINDOW,
    horizon: int = DEFAULT_HORIZON,
    threshold: float = DEFAULT_THRESHOLD,
    n_splits: int = DEFAULT_WF_SPLITS,
    gap: int | None = None,
    feature_spec: dict | None = None,
    target_type: str = "classification",
    dates: Dict[str, np.ndarray] | None = None,
    indicator_export_paths: Dict[str, str] | None = None,
    outer_fold_index: int | None = None,
    fixed_zscore: bool = False,
    lags: list[int] | tuple[int, ...] | None = None,
    calibration: bool = False,
    bagging: BaggingSpec | None = None,
    cpcv: CpcvSpec | None = None,
) -> Tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Per-symbol chronological train/validation split, then pool.

    ``bagging`` (T13) replaces each symbol's FIT indices by a time-series block bootstrap of
    themselves (:func:`bagging_block_bootstrap`); validation, calibration and test indices are
    untouched, so early stopping and every evaluation stay independent of the resample.

    ``cpcv`` (T14) selects one combinatorial-purged-CV combination (:func:`cpcv_fold_data`) instead of an outer
    fold; it excludes ``outer_fold_index`` / ``calibration`` / ``bagging`` and symbols with no usable window are
    left out of the fit.

    For each symbol the sliding windows from :func:`build_dataset` are split by
    :func:`walk_forward_split` (last fold), which places the validation block
    strictly after the training block of *that same symbol* with a purge ``gap``
    (default ``window + horizon - 1``) between them. Training parts are then
    concatenated, validation parts are concatenated.

    This replaces ``walk_forward_split`` applied to :func:`build_dataset_multi`
    output, where a positional split over a symbol-major concatenation puts whole
    symbols in train and other whole symbols in validation -- a symbol hold-out
    mislabelled as walk-forward, with no chronological separation inside a symbol.

    ``feature_spec`` is forwarded to :func:`build_dataset` unchanged (only meaningful
    when ``feature_mode`` is :data:`COMPOSED_FEATURES_MODE`). ``target_type`` is forwarded
    unchanged too (default ``"classification"``; see :func:`build_dataset` for the
    ``"regression"`` shape/label change). ``dates``/``indicator_export_paths`` (both keyed by
    symbol) are forwarded per-symbol to :func:`build_dataset` via :func:`_last_fold`; both
    default to ``None`` so an existing caller with no Indicator-kind channel (including
    ``train_lightgbm.py``/``train_tensorflow.py``, which never pass either) is unaffected.

    For composed features, each symbol's candidate bound is checked by
    :func:`build_dataset`. The cumulative count of retained last-fold train and
    validation samples is checked before their arrays are pooled.

    Returns ``(x_train, y_train, x_val, y_val)`` -- ``x`` float32 ``(N, window, C)``,
    ``y`` int64 ``(N,)`` for classification or float32 ``(N, 1)`` for regression.
    """
    resolved_gap = resolve_purge_gap(window, horizon, gap)
    channels = (
        len(_validate_feature_spec_channels(feature_spec))
        if feature_mode == COMPOSED_FEATURES_MODE
        else feature_channels(feature_mode)
    ) * (1 + len(feature_spec.get("lags", []) if feature_mode == COMPOSED_FEATURES_MODE and feature_spec else (lags or [])))

    xs_tr: List[np.ndarray] = []
    ys_tr: List[np.ndarray] = []
    xs_va: List[np.ndarray] = []
    ys_va: List[np.ndarray] = []
    total_samples = 0
    independent = None
    if outer_fold_index is not None:
        if dates is None:
            raise ValueError("independent evaluation requires dates for every symbol")
        independent = independent_fold_data(
            symbols, dates, feature_mode=feature_mode, window=window, horizon=horizon,
            threshold=threshold, n_splits=n_splits, gap=gap, fold_index=outer_fold_index,
            feature_spec=feature_spec, target_type=target_type,
            indicator_export_paths=indicator_export_paths, inner=True,
            fixed_zscore=fixed_zscore, lags=lags, calibration=calibration,
        )
    elif cpcv is not None:
        if calibration or bagging is not None:
            raise ValueError("CPCV cannot be combined with calibration or bagging")
        if dates is None:
            raise ValueError("CPCV requires dates for every symbol")
        independent = cpcv_fold_data(
            symbols, dates, feature_mode=feature_mode, window=window, horizon=horizon,
            threshold=threshold, n_splits=n_splits, gap=gap, spec=cpcv,
            feature_spec=feature_spec, target_type=target_type,
            indicator_export_paths=indicator_export_paths, inner=True,
            fixed_zscore=fixed_zscore, lags=lags,
        )
    elif calibration:
        raise ValueError("a calibration segment requires an independent outer fold")
    if cpcv is not None and outer_fold_index is not None:
        raise ValueError("CPCV cannot be combined with an outer fold")
    if bagging is not None:
        bagging.validate()
    symbol_rank = {sym: rank for rank, sym in enumerate(sorted(symbols))}
    for sym, arr in symbols.items():
        fold = independent.get(sym) if independent is not None else _last_fold(
            arr, feature_mode, window, horizon, threshold, n_splits, resolved_gap,
            feature_spec, target_type,
            dates=dates.get(sym) if dates is not None else None,
            indicator_export_path=(
                indicator_export_paths.get(sym) if indicator_export_paths is not None else None
            ),
            fixed_zscore=fixed_zscore, lags=lags,
        )
        if fold is None:
            continue
        x, y, _anchor_rows, train_idx, val_idx = fold
        if bagging is not None:
            train_idx = bagging_block_bootstrap(
                train_idx, bagging.resolved_block_length(window, horizon), bagging.fraction,
                (bagging.seed, bagging.index, outer_fold_index or 0, symbol_rank[sym]))
        total_samples = _checked_cumulative_samples(
            total_samples, len(train_idx) + len(val_idx), feature_mode, fixed_zscore,
        )
        xs_tr.append(x[train_idx])
        ys_tr.append(y[train_idx])
        xs_va.append(x[val_idx])
        ys_va.append(y[val_idx])

    def _cat(parts_x: List[np.ndarray], parts_y: List[np.ndarray]) -> Tuple[np.ndarray, np.ndarray]:
        if not parts_x:
            empty_y = (
                np.empty((0, 1), dtype=np.float32)
                if target_type == "regression"
                else np.empty((0,), dtype=np.int64)
            )
            return np.empty((0, window, channels), dtype=np.float64 if fixed_zscore else np.float32), empty_y
        return np.concatenate(parts_x, axis=0), np.concatenate(parts_y, axis=0)

    x_tr, y_tr = _cat(xs_tr, ys_tr)
    x_va, y_va = _cat(xs_va, ys_va)
    return x_tr, y_tr, x_va, y_va


def train_val_date_ranges(
    symbols: Dict[str, np.ndarray],
    dates: Dict[str, np.ndarray],
    *,
    feature_mode: str,
    window: int = DEFAULT_WINDOW,
    horizon: int = DEFAULT_HORIZON,
    threshold: float = DEFAULT_THRESHOLD,
    n_splits: int = DEFAULT_WF_SPLITS,
    gap: int | None = None,
    feature_spec: dict | None = None,
    target_type: str = "classification",
    indicator_export_paths: Dict[str, str] | None = None,
    outer_fold_index: int | None = None,
    fixed_zscore: bool = False,
    lags: list[int] | tuple[int, ...] | None = None,
    calibration: bool = False,
    cpcv: CpcvSpec | None = None,
) -> Dict[str, str]:
    """Calendar span of the training and validation blocks of the chronological split.

    Applies the same per-symbol last-fold rule as
    :func:`split_symbols_chronological` (:func:`_last_fold`), maps each fold's
    sample indices back to the window's anchor row and then to that row's
    ``date``, and reduces to a global min/max per side. ``dates[symbol]`` MUST be
    row-aligned with ``symbols[symbol]`` (as produced by
    ``load_parquet_dir(..., return_dates=True)``).

    ``feature_spec``/``target_type`` are forwarded to :func:`build_dataset` unchanged
    (``target_type="regression"`` excludes a few more windows via its extra label guard,
    which can shift these spans slightly versus the classification default).
    ``indicator_export_paths`` (keyed by symbol) is forwarded per-symbol to
    :func:`build_dataset` via :func:`_last_fold`, alongside ``dates[symbol]`` (already a
    required parameter here); defaults to ``None`` for a *feature_spec* with no
    Indicator-kind channel.

    Returns a mapping over :data:`DATE_RANGE_KEYS` with ``YYYY-MM-DD`` values; a
    side that received no samples yields an empty string. This is the source of
    the ONNX ``metadata_props`` training/validation date keys.
    """
    resolved_gap = resolve_purge_gap(window, horizon, gap)
    tr_min = tr_max = va_min = va_max = None
    independent = None
    if outer_fold_index is not None:
        independent = independent_fold_data(
            symbols, dates, feature_mode=feature_mode, window=window, horizon=horizon,
            threshold=threshold, n_splits=n_splits, gap=gap, fold_index=outer_fold_index,
            feature_spec=feature_spec, target_type=target_type,
            indicator_export_paths=indicator_export_paths, inner=True,
            fixed_zscore=fixed_zscore, lags=lags, calibration=calibration,
        )
    elif cpcv is not None:
        independent = cpcv_fold_data(
            symbols, dates, feature_mode=feature_mode, window=window, horizon=horizon,
            threshold=threshold, n_splits=n_splits, gap=gap, spec=cpcv,
            feature_spec=feature_spec, target_type=target_type,
            indicator_export_paths=indicator_export_paths, inner=True,
            fixed_zscore=fixed_zscore, lags=lags,
        )
    elif calibration:
        raise ValueError("a calibration segment requires an independent outer fold")

    for sym, arr in symbols.items():
        if sym not in dates:
            raise ValueError(f"train_val_date_ranges: no dates for symbol {sym!r}")
        if independent is not None and sym not in independent:
            continue
        fold = independent[sym] if independent is not None else _last_fold(
            arr, feature_mode, window, horizon, threshold, n_splits, resolved_gap,
            feature_spec, target_type,
            dates=np.asarray(dates[sym]).astype("datetime64[D]").reshape(-1),
            indicator_export_path=(
                indicator_export_paths.get(sym) if indicator_export_paths is not None else None
            ),
            fixed_zscore=fixed_zscore, lags=lags,
        )
        if fold is None:
            continue
        _x, _y, anchor_rows, train_idx, val_idx = fold
        d = np.asarray(dates[sym]).astype("datetime64[D]").reshape(-1)
        tr_rows = anchor_rows[train_idx]
        va_rows = anchor_rows[val_idx]
        if tr_rows.size and int(tr_rows.max()) < d.shape[0]:
            lo, hi = d[tr_rows].min(), d[tr_rows].max()
            tr_min = lo if tr_min is None else min(tr_min, lo)
            tr_max = hi if tr_max is None else max(tr_max, hi)
        if va_rows.size and int(va_rows.max()) < d.shape[0]:
            lo, hi = d[va_rows].min(), d[va_rows].max()
            va_min = lo if va_min is None else min(va_min, lo)
            va_max = hi if va_max is None else max(va_max, hi)

    def _iso(v) -> str:
        return "" if v is None else str(np.datetime64(v, "D"))

    spans = (tr_min, tr_max, va_min, va_max)
    return {key: _iso(value) for key, value in zip(DATE_RANGE_KEYS, spans)}


# --- C# / Python feature parity vectors ------------------------------------


def build_parity_vectors(
    data_dir: Path | str,
    window: int = PARITY_VECTOR_WINDOW,
    n_real: int = PARITY_REAL_SLICES,
) -> List[dict]:
    """Raw OHLCV windows plus their three feature transforms, for the C#/Python
    parity test (``MLDataProcessorParityTests``).

    Each entry carries the raw window (O/H/L/C as numbers, Volume as integers) and
    the ``ohlcv_minmax`` / ``log_return`` / ``zscore`` outputs flattened bar-major
    then channel-minor -- the exact layout ``MLDataProcessor`` writes into its
    destination span. The C# side rebuilds ``CandleData`` from ``raw`` and asserts
    its transforms match within a float32 tolerance (Python computes in float64).
    """
    out: List[dict] = []

    def add(name: str, raw: np.ndarray) -> None:
        raw = np.asarray(raw, dtype=np.float64).copy()
        # Volume is emitted as integers and the C# side rebuilds CandleData.Volume
        # (a long) from them, so the features must be computed from the same rounded
        # values or the Z-Score volume channel drifts past the parity tolerance.
        raw[:, VOLUME] = np.round(raw[:, VOLUME])
        out.append({
            "name": name,
            "window": int(raw.shape[0]),
            "open": [float(v) for v in raw[:, OPEN]],
            "high": [float(v) for v in raw[:, HIGH]],
            "low": [float(v) for v in raw[:, LOW]],
            "close": [float(v) for v in raw[:, CLOSE]],
            "volume": [int(round(v)) for v in raw[:, VOLUME]],
            "ohlcv_minmax": [float(v) for v in normalize_ohlcv_minmax(raw).reshape(-1)],
            "log_return": [float(v) for v in compute_log_returns(raw).reshape(-1)],
            "zscore": [float(v) for v in zscore_standardized(raw).reshape(-1)],
            "zscore_joint": [float(v) for v in zscore_joint_standardized(raw).reshape(-1)],
            "log_return_ohlc": [float(v) for v in compute_log_returns_ohlc(raw).reshape(-1)],
        })

    try:
        symbols = load_parquet_dir(data_dir)
    except FileNotFoundError:
        symbols = {}
    for sym, arr in list(sorted(symbols.items()))[:n_real]:
        if arr.shape[0] < window + DEFAULT_HORIZON:
            continue
        start = arr.shape[0] // 2
        raw = arr[start:start + window].copy()
        raw[:, OPEN:CLOSE + 1] = np.round(raw[:, OPEN:CLOSE + 1], 4)
        add(f"real_{sym}", raw)

    add("flat_price", np.tile([100.0, 100.0, 100.0, 100.0, 1000.0], (window, 1)))
    add("zero_volume", np.tile([10.0, 12.0, 9.0, 11.0, 0.0], (window, 1)))
    add("constant_open_channel", np.column_stack([
        np.full(window, 50.0),
        np.linspace(48.0, 55.0, window),
        np.linspace(47.0, 54.0, window),
        np.linspace(48.5, 54.5, window),
        np.linspace(1_000.0, 5_000.0, window),
    ]))

    rng = np.random.default_rng(20260828)
    big = np.empty((window, 5))
    big[:, CLOSE] = 100.0 + np.cumsum(rng.normal(0.0, 1.5, window))
    big[:, OPEN] = big[:, CLOSE] + rng.normal(0.0, 0.3, window)
    big[:, HIGH] = np.maximum(big[:, OPEN], big[:, CLOSE]) + np.abs(rng.normal(0.0, 0.5, window))
    big[:, LOW] = np.minimum(big[:, OPEN], big[:, CLOSE]) - np.abs(rng.normal(0.0, 0.5, window))
    big[:, VOLUME] = rng.integers(1_000_000, 5_000_000, window)
    big[:, OPEN:CLOSE + 1] = np.round(big[:, OPEN:CLOSE + 1], 4)
    add("synthetic_large_volume", big)

    nonpos = big.copy()
    nonpos[window // 2, CLOSE] = 0.0
    add("nonpositive_close", nonpos)

    # High nominal price with a small window range (~0.1%), e.g. a BRK.A-style quote.
    # Here (price - pooled_mean) is a small difference of large numbers: computing the
    # pooled/per-channel mean and std in float32 loses precision past the 1e-4 parity
    # budget, so this vector guards that MLDataProcessor keeps those statistics in double.
    hp = np.empty((window, 5))
    hp[:, CLOSE] = 550_000.0 + np.cumsum(rng.normal(0.0, 45.0, window))
    hp[:, OPEN] = hp[:, CLOSE] + rng.normal(0.0, 12.0, window)
    hp[:, HIGH] = np.maximum(hp[:, OPEN], hp[:, CLOSE]) + np.abs(rng.normal(0.0, 20.0, window))
    hp[:, LOW] = np.minimum(hp[:, OPEN], hp[:, CLOSE]) - np.abs(rng.normal(0.0, 20.0, window))
    hp[:, VOLUME] = rng.integers(200, 2_000, window)
    hp[:, OPEN:CLOSE + 1] = np.round(hp[:, OPEN:CLOSE + 1], 4)
    add("high_nominal_price", hp)

    return out


def _run_emit_parity(args: argparse.Namespace) -> None:
    vectors = build_parity_vectors(args.data_dir)
    path = Path(args.emit_parity_vectors)
    path.write_bytes(json.dumps(vectors, indent=2).encode("utf-8"))  # bytes: no CRLF translation on Windows
    names = ", ".join(v["name"] for v in vectors)
    print(f"wrote {path} ({len(vectors)} vectors: {names})")


# --- Self-verification -------------------------------------------------------


def _run_selfcheck() -> None:
    # (a) flat price window -> normalized prices are exactly 0.5
    flat = np.tile(np.array([[100.0, 100.0, 100.0, 100.0, 1000.0]]), (DEFAULT_WINDOW, 1))
    fn = normalize_ohlcv_minmax(flat)
    assert np.allclose(fn[:, PRICE_SLICE], 0.5), fn[:, PRICE_SLICE]

    # (b) zero / negative volume window -> normalized volume is exactly 0.0
    volw = np.tile(np.array([[10.0, 12.0, 9.0, 11.0, 0.0]]), (DEFAULT_WINDOW, 1))
    volw[3, VOLUME] = -5.0
    assert np.allclose(normalize_ohlcv_minmax(volw)[:, VOLUME], 0.0)

    # (b2) real price range -> monotonic min/max mapping to [0, 1]
    ramp = np.zeros((5, 5))
    ramp[:, LOW] = [10, 11, 12, 13, 14]
    ramp[:, HIGH] = [11, 12, 13, 14, 15]
    ramp[:, CLOSE] = [10.5, 11.5, 12.5, 13.5, 14.5]
    ramp[:, OPEN] = ramp[:, CLOSE]
    rn = normalize_ohlcv_minmax(ramp)
    assert abs(rn[:, LOW].min() - 0.0) < 1e-6 and abs(rn[:, HIGH].max() - 1.0) < 1e-6

    # (c) constant channel -> Z-Score column is exactly 0.0; varying channel -> mean 0 / std 1
    zw = np.column_stack([
        np.full(DEFAULT_WINDOW, 42.0),                 # open: constant
        np.arange(DEFAULT_WINDOW, dtype=np.float64),   # high: varying
        np.full(DEFAULT_WINDOW, 7.0),
        np.full(DEFAULT_WINDOW, 7.0),
        np.full(DEFAULT_WINDOW, 7.0),
    ])
    z = zscore_standardized(zw)
    assert np.allclose(z[:, OPEN], 0.0)
    assert abs(z[:, HIGH].mean()) < 1e-5 and abs(np.std(z[:, HIGH]) - 1.0) < 1e-5

    # (d) log return: first bar 0.0, known ratio matches np.log
    lrw = np.zeros((4, 5))
    lrw[:, CLOSE] = [100.0, 110.0, 99.0, 99.0]
    lr = compute_log_returns(lrw)
    assert lr.shape == (4, 1) and lr[0, 0] == 0.0
    assert abs(lr[1, 0] - np.log(110.0 / 100.0)) < 1e-6
    lrw[2, CLOSE] = 0.0
    assert compute_log_returns(lrw)[2, 0] == 0.0  # non-positive close guard

    # (e) build_dataset dtype / shape per mode
    rng = np.random.default_rng(0)
    synth = np.empty((200, 5))
    synth[:, CLOSE] = 100.0 + np.cumsum(rng.normal(0, 1, 200))
    synth[:, OPEN] = synth[:, CLOSE]
    synth[:, HIGH] = synth[:, CLOSE] + 1.0
    synth[:, LOW] = synth[:, CLOSE] - 1.0
    synth[:, VOLUME] = rng.integers(1_000, 10_000, 200)
    for mode, expected_c in (("ohlcv_minmax", 5), ("log_return", 1), ("zscore", 5), ("zscore_joint", 5), ("log_return_ohlc", 4)):
        x, y = build_dataset(synth, mode, window=DEFAULT_WINDOW, horizon=DEFAULT_HORIZON)
        assert x.dtype == np.float32 and y.dtype == np.int64, (mode, x.dtype, y.dtype)
        assert x.ndim == 3 and x.shape[1:] == (DEFAULT_WINDOW, expected_c), (mode, x.shape)
        assert x.shape[0] == y.shape[0] == 200 - DEFAULT_WINDOW - DEFAULT_HORIZON + 1
        assert set(np.unique(y)).issubset({CLASS_UP, CLASS_DOWN, CLASS_NEUTRAL})

    # (f) make_label boundaries
    assert make_label(100.0, 100.0 * (1 + DEFAULT_THRESHOLD + 1e-6), DEFAULT_THRESHOLD) == CLASS_UP
    assert make_label(100.0, 100.0 * (1 - DEFAULT_THRESHOLD - 1e-6), DEFAULT_THRESHOLD) == CLASS_DOWN
    assert make_label(100.0, 100.0, DEFAULT_THRESHOLD) == CLASS_NEUTRAL
    assert make_label(100.0, 100.0 * (1 + DEFAULT_THRESHOLD), DEFAULT_THRESHOLD) == CLASS_NEUTRAL  # not strictly greater

    # (g) walk-forward: every test index is future relative to its training block
    splits = walk_forward_split(120, n_splits=5)
    assert len(splits) == 5
    for train_idx, test_idx in splits:
        assert test_idx.min() > train_idx.max()
        assert train_idx.min() == 0
    assert splits[-1][1].max() == 119  # final fold covers the tail

    # (g2) purge gap: test block starts >= gap+1 past the last training index, and
    # the two index sets never intersect; a gap wider than a fold drops that fold.
    gapped = walk_forward_split(1200, n_splits=5, gap=79)
    assert gapped, "expected non-empty gapped splits for 1200 samples"
    for train_idx, test_idx in gapped:
        assert test_idx.min() >= train_idx.max() + 1 + 79
        assert np.intersect1d(train_idx, test_idx).size == 0
    assert walk_forward_split(120, n_splits=5, gap=1000) == []

    # (h) per-symbol chronological split: both parts non-empty, correct shape/dtype,
    # and (by construction of walk_forward_split) val is time-after-train per symbol.
    syn_rng = np.random.default_rng(1)
    multi: Dict[str, np.ndarray] = {}
    for name in ("A", "B", "C"):
        a = np.empty((600, 5))
        a[:, CLOSE] = 100.0 + np.cumsum(syn_rng.normal(0, 1, 600))
        a[:, OPEN] = a[:, CLOSE]
        a[:, HIGH] = a[:, CLOSE] + 1.0
        a[:, LOW] = a[:, CLOSE] - 1.0
        a[:, VOLUME] = syn_rng.integers(1_000, 5_000, 600)
        multi[name] = a
    for mode, expected_c in (("ohlcv_minmax", 5), ("log_return", 1), ("zscore", 5), ("zscore_joint", 5), ("log_return_ohlc", 4)):
        x_tr, y_tr, x_va, y_va = split_symbols_chronological(
            multi, mode, window=DEFAULT_WINDOW, horizon=DEFAULT_HORIZON
        )
        assert x_tr.shape[0] > 0 and x_va.shape[0] > 0, (mode, x_tr.shape, x_va.shape)
        assert x_tr.shape[1:] == (DEFAULT_WINDOW, expected_c), (mode, x_tr.shape)
        assert x_va.shape[1:] == (DEFAULT_WINDOW, expected_c), (mode, x_va.shape)
        assert x_tr.dtype == np.float32 and y_tr.dtype == np.int64
        assert x_tr.shape[0] == y_tr.shape[0] and x_va.shape[0] == y_va.shape[0]
    assert split_symbols_chronological({}, "ohlcv_minmax")[0].shape == (0, DEFAULT_WINDOW, 5)

    # (i) date-gap warning: contiguous daily history and routine holiday gaps are
    # silent; only a months-wide hole fires.
    d_ok = np.arange("2020-01-01", "2020-06-01", dtype="datetime64[D]")
    assert _date_gap_warning("OK", d_ok) is None
    d_holiday = np.array(["2020-01-01", "2020-01-02", "2020-01-09", "2020-01-10"], dtype="datetime64[D]")
    assert _date_gap_warning("HOLIDAY", d_holiday) is None  # 7d gap stays under the 30d floor
    d_gap = np.array(["2020-01-01", "2020-01-02", "2020-01-03", "2021-01-05"], dtype="datetime64[D]")
    assert _date_gap_warning("GAP", d_gap) is not None
    assert _date_gap_warning("SHORT", np.arange("2020-01-01", "2020-01-03", dtype="datetime64[D]")) is None

    # (j) unadjusted corporate-action guard: an adjusted ramp is silent; a raw 1:3
    # split (close 300 -> 100) fires; non-positive / <2 closes are silent.
    adj = np.linspace(100.0, 130.0, 40)
    assert _corp_action_warning("ADJ", adj) is None
    split = np.concatenate([np.full(10, 300.0), np.full(10, 100.0)])  # -67% single bar
    assert _corp_action_warning("SPLIT", split) is not None
    two_for_one = np.concatenate([np.full(5, 100.0), np.full(5, 50.0)])  # exactly -50%
    assert _corp_action_warning("2FOR1", two_for_one) is not None
    merge = np.concatenate([np.full(5, 50.0), np.full(5, 110.0)])  # +120% single bar
    assert _corp_action_warning("MERGE", merge) is not None
    volatile = np.array([100.0, 130.0, 105.0, 140.0])  # <=40% moves stay silent
    assert _corp_action_warning("VOL", volatile) is None
    assert _corp_action_warning("ONE", np.array([100.0])) is None
    assert _corp_action_warning("NONPOS", np.array([0.0, 0.0, 100.0])) is None

    # (k) zscore_joint: a pooled affine transform preserves candle geometry; flat price
    # -> 0.0 price channels; volume standardized separately.
    geo = np.column_stack([
        np.linspace(100.0, 108.0, DEFAULT_WINDOW),      # open
        np.linspace(102.0, 112.0, DEFAULT_WINDOW),      # high (always the max)
        np.linspace(98.0, 104.0, DEFAULT_WINDOW),       # low  (always the min)
        np.linspace(101.0, 110.0, DEFAULT_WINDOW),      # close
        np.linspace(1_000.0, 3_000.0, DEFAULT_WINDOW),  # volume
    ])
    zj = zscore_joint_standardized(geo)
    assert np.all(zj[:, HIGH] >= zj[:, OPEN]) and np.all(zj[:, HIGH] >= zj[:, CLOSE])
    assert np.all(zj[:, LOW] <= zj[:, OPEN]) and np.all(zj[:, LOW] <= zj[:, CLOSE])
    assert abs(zj[:, PRICE_SLICE].mean()) < 1e-5
    assert abs(np.std(zj[:, PRICE_SLICE].ravel()) - 1.0) < 1e-5
    flat_j = np.tile([50.0, 50.0, 50.0, 50.0, 500.0], (DEFAULT_WINDOW, 1))
    fj = zscore_joint_standardized(flat_j)
    assert np.allclose(fj[:, PRICE_SLICE], 0.0) and np.allclose(fj[:, VOLUME], 0.0)

    # (l) log_return_ohlc: 4 channels; bar 0 gap == 0; known ratios; non-positive guard.
    lro_w = np.zeros((3, 5))
    lro_w[:, OPEN] = [100.0, 110.0, 120.0]
    lro_w[:, HIGH] = [105.0, 121.0, 120.0]
    lro_w[:, LOW] = [95.0, 99.0, 108.0]
    lro_w[:, CLOSE] = [102.0, 108.0, 120.0]
    lro = compute_log_returns_ohlc(lro_w)
    assert lro.shape == (3, 4) and lro[0, 0] == 0.0
    assert abs(lro[1, 0] - np.log(110.0 / 102.0)) < 1e-6   # gap = Open_1 / Close_0
    assert abs(lro[0, 1] - np.log(105.0 / 100.0)) < 1e-6   # hi
    assert abs(lro[0, 2] - np.log(95.0 / 100.0)) < 1e-6    # lo
    assert abs(lro[2, 3] - 0.0) < 1e-12                    # Close_2 == Open_2 -> ln 1 == 0
    lro_w[1, CLOSE] = 0.0
    assert compute_log_returns_ohlc(lro_w)[2, 0] == 0.0    # prev close 0 -> gap 0

    # (m) train_val_date_ranges: keys, ISO format, chronological order, and
    # empty-input -> empty strings.
    n_rows = 700
    def _sym(base: float) -> np.ndarray:
        p = np.linspace(base, base + 60.0, n_rows)
        a = np.empty((n_rows, 5))
        a[:, OPEN] = p
        a[:, HIGH] = p + 1.0
        a[:, LOW] = p - 1.0
        a[:, CLOSE] = p
        a[:, VOLUME] = np.linspace(1_000_000.0, 2_000_000.0, n_rows)
        return a
    _days = np.arange(n_rows).astype("timedelta64[D]")
    d_a = np.datetime64("2015-01-01") + _days
    # same era: the pooled training block precedes the purged validation block.
    dr = train_val_date_ranges(
        {"A": _sym(100.0), "B": _sym(80.0)}, {"A": d_a, "B": d_a.copy()},
        feature_mode="ohlcv_minmax", window=DEFAULT_WINDOW, horizon=DEFAULT_HORIZON,
    )
    assert set(dr) == set(DATE_RANGE_KEYS), dr
    assert all(len(v) == 10 for v in dr.values()), dr
    assert dr["training_start"] <= dr["training_end"] < dr["validation_start"] <= dr["validation_end"], dr
    # first training anchor is row window-1 of the earliest-dated symbol (no skips).
    assert dr["training_start"] == str(
        np.datetime64("2015-01-01") + np.timedelta64(DEFAULT_WINDOW - 1, "D")
    ), dr
    # disjoint eras: each side stays internally ordered even though the pooled
    # min/max spans can overlap across symbols.
    d_late = np.datetime64("2019-01-01") + _days
    dr2 = train_val_date_ranges(
        {"A": _sym(100.0), "B": _sym(90.0)}, {"A": d_a, "B": d_late},
        feature_mode="ohlcv_minmax", window=DEFAULT_WINDOW, horizon=DEFAULT_HORIZON,
    )
    assert dr2["training_start"] <= dr2["training_end"], dr2
    assert dr2["validation_start"] <= dr2["validation_end"], dr2
    assert dr2["training_start"] == dr["training_start"], dr2
    assert train_val_date_ranges({}, {}, feature_mode="ohlcv_minmax") == {k: "" for k in DATE_RANGE_KEYS}
    try:
        train_val_date_ranges({"A": _sym(100.0)}, {}, feature_mode="ohlcv_minmax")
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("expected ValueError when a symbol has no dates")

    # (n) load_parquet_dir symbol / calendar filters and resolve_timeframe_dir mapping.
    with tempfile.TemporaryDirectory() as _tmp:
        _tmpdir = Path(_tmp)
        _dates = pl.date_range(
            datetime.date(2021, 1, 1), datetime.date(2021, 1, 10), interval="1d", eager=True
        )
        for _name in ("AAA", "BBB"):
            pl.DataFrame({
                "date": _dates,
                "open": np.arange(10, dtype=np.float64) + 100.0,
                "high": np.arange(10, dtype=np.float64) + 101.0,
                "low": np.arange(10, dtype=np.float64) + 99.0,
                "close": np.arange(10, dtype=np.float64) + 100.5,
                "volume": np.full(10, 1_000.0),
            }).write_parquet(_tmpdir / f"{_name}.parquet")
        assert set(load_parquet_dir(_tmpdir)) == {"AAA", "BBB"}
        assert set(load_parquet_dir(_tmpdir, symbols=["aaa"])) == {"AAA"}  # case-insensitive
        ranged = load_parquet_dir(_tmpdir, symbols=["AAA"], start="2021-01-04", end="2021-01-06")
        assert ranged["AAA"].shape[0] == 3, ranged["AAA"].shape  # Jan 4, 5, 6 inclusive
        assert load_parquet_dir(_tmpdir, start="2021-02-01") == {}  # whole range filtered out
        try:
            load_parquet_dir(_tmpdir, symbols=[])
        except ValueError:
            pass
        else:  # pragma: no cover
            raise AssertionError("expected ValueError for an empty symbols filter")
        # materialize_filtered_dir: verbatim copy for a symbol-only filter, row filter for a bound.
        _staged = _tmpdir / "staged_sym"
        materialize_filtered_dir(_tmpdir, _staged, symbols=["AAA"])
        assert (_staged / "AAA.parquet").is_file() and not (_staged / "BBB.parquet").exists()
        _staged2 = _tmpdir / "staged_range"
        materialize_filtered_dir(_tmpdir, _staged2, start="2021-01-05", end="2021-01-07")
        assert load_parquet_dir(_staged2)["AAA"].shape[0] == 3  # Jan 5, 6, 7 inclusive
    assert resolve_timeframe_dir("daily") == DEFAULT_DATA_DIR
    assert resolve_timeframe_dir("WEEKLY").name == "Weekly"  # case-insensitive
    assert resolve_timeframe_dir("monthly", data_root=Path("x")).parts[-2:] == ("x", "Monthly")
    try:
        resolve_timeframe_dir("hourly")
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("expected ValueError for an unknown timeframe")

    # (o) wilder_atr: matches a hand-computed Wilder ATR and never looks ahead.
    atr_bars = np.zeros((20, 5))
    atr_bars[:, CLOSE] = np.arange(20, dtype=np.float64) + 100.0
    atr_bars[:, OPEN] = atr_bars[:, CLOSE]
    atr_bars[:, HIGH] = atr_bars[:, CLOSE] + 2.0
    atr_bars[:, LOW] = atr_bars[:, CLOSE] - 1.0
    atr = wilder_atr(atr_bars, period=5)
    assert np.all(np.isnan(atr[:5])) and np.isfinite(atr[5])
    # TR is constant: H-L = 3 every bar, |H-Cprev| = 3, |L-Cprev| = 0 -> TR = 3.
    assert abs(atr[5] - 3.0) < 1e-9 and abs(atr[-1] - 3.0) < 1e-9, atr[-1]
    # truncating the history after the anchor never changes an earlier ATR value.
    assert abs(wilder_atr(atr_bars[:12], period=5)[10] - wilder_atr(atr_bars, period=5)[10]) < 1e-12
    assert np.all(np.isnan(wilder_atr(atr_bars[:3], period=5)))

    # (p) label_triple_barrier: TP hit, SL hit, time-out, same-bar double touch (-> stop),
    # and a degenerate (non-finite) barrier -> Neutral. Anchor bar is never inspected.
    hi = np.array([10, 10, 12, 10, 10, 10], dtype=np.float64)
    lo = np.array([10, 10, 10, 8, 10, 10], dtype=np.float64)
    assert label_triple_barrier(hi, lo, anchor=0, tp_price=11.0, sl_price=9.0, max_horizon=5) == CLASS_UP
    assert label_triple_barrier(hi, lo, anchor=2, tp_price=13.0, sl_price=9.0, max_horizon=3) == CLASS_DOWN
    assert label_triple_barrier(hi, lo, anchor=0, tp_price=99.0, sl_price=-99.0, max_horizon=5) == CLASS_NEUTRAL
    both = label_triple_barrier(
        np.array([10.0, 12.0]), np.array([10.0, 8.0]),
        anchor=0, tp_price=11.0, sl_price=9.0, max_horizon=1,
    )
    assert both == CLASS_DOWN  # stop-loss precedence on a simultaneous touch
    assert label_triple_barrier(hi, lo, anchor=0, tp_price=float("nan"), sl_price=9.0, max_horizon=5) == CLASS_NEUTRAL
    # an anchor whose own bar breaches a barrier is ignored; only later bars count.
    assert label_triple_barrier(
        np.array([50.0, 10.0, 10.0]), np.array([50.0, 10.0, 10.0]),
        anchor=0, tp_price=11.0, sl_price=9.0, max_horizon=2,
    ) == CLASS_NEUTRAL

    # (q) oos_split: the tail is the newest `tail_days`, the split is disjoint and
    # covers every row, order is preserved, and tail_days <= 0 keeps everything.
    _oos_days = (np.datetime64("2022-01-01") + np.arange(100).astype("timedelta64[D]"))
    _oos_arr = np.column_stack([np.arange(100, dtype=np.float64)] * 5)
    m_arr, m_d, o_arr, o_d = oos_split(_oos_arr, _oos_days, tail_days=10)
    assert m_arr.shape[0] + o_arr.shape[0] == 100
    assert o_d.min() > m_d.max() and o_d.max() == _oos_days.max()
    assert (o_d.max() - o_d.min()) <= np.timedelta64(10, "D")
    assert np.array_equal(np.concatenate([m_arr[:, 0], o_arr[:, 0]]), np.arange(100, dtype=np.float64))
    m2_arr, _m2_d, o2_arr, _o2_d = oos_split(_oos_arr, _oos_days, tail_days=0)
    assert m2_arr.shape[0] == 100 and o2_arr.shape[0] == 0
    try:
        oos_split(_oos_arr, _oos_days[:50], tail_days=10)
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("expected ValueError when dates and ohlcv rows disagree")

    # (r) resolve_purge_gap: None -> window + horizon - 1; an explicit value passes through.
    assert resolve_purge_gap(30, 5) == 34
    assert resolve_purge_gap(30, 5, None) == 34
    assert resolve_purge_gap(1, 1) == 1
    assert resolve_purge_gap(30, 5, 0) == 0
    assert resolve_purge_gap(30, 5, 12) == 12

    # (r2) resolve_oos_cutoff: single source of truth for the OOS boundary date.
    # `cutoff = max_date - tail_days` calendar days (leap day inclusive), and both
    # oos_split and materialize_main_dir must land on that same boundary.
    assert resolve_oos_cutoff(datetime.date(2022, 3, 1), 10) == datetime.date(2022, 2, 19)
    assert resolve_oos_cutoff(datetime.date(2020, 3, 1), 1) == datetime.date(2020, 2, 29)  # leap day
    _cut_days = np.datetime64("2022-01-01") + np.arange(60).astype("timedelta64[D]")
    _cut_arr = np.column_stack([np.arange(60, dtype=np.float64) + 100.0] * 5)
    _cm_arr, _cm_d, _co_arr, _co_d = oos_split(_cut_arr, _cut_days, tail_days=7)
    _cut = resolve_oos_cutoff(_cut_days.max().astype(object), 7)
    assert _cm_d.max() <= np.datetime64(_cut) < _co_d.min()  # oos_split honours the shared cutoff
    with tempfile.TemporaryDirectory() as _tmp_cut:
        _tmpdir_cut = Path(_tmp_cut)
        pl.DataFrame({
            "date": pl.Series(_cut_days).cast(pl.Date),
            "open": _cut_arr[:, 0], "high": _cut_arr[:, 1], "low": _cut_arr[:, 2],
            "close": _cut_arr[:, 3], "volume": _cut_arr[:, 4],
        }).write_parquet(_tmpdir_cut / "CUT.parquet")
        materialize_main_dir(_tmpdir_cut, _tmpdir_cut / "staged", oos_tail_days=7)
        _cut_main, _cut_main_d = load_parquet_dir(_tmpdir_cut / "staged", return_dates=True)
        assert np.array_equal(_cut_main_d["CUT"], _cm_d)  # same boundary as oos_split

    # (s) materialize_main_dir: keeps exactly the rows oos_split would call "main"
    # (same per-symbol boundary), drops the rest, and is a no-op for tail_days <= 0.
    with tempfile.TemporaryDirectory() as _tmp_main:
        _tmpdir_main = Path(_tmp_main)
        _dates100 = np.datetime64("2022-01-01") + np.arange(100).astype("timedelta64[D]")
        _dates100_pl = pl.Series(_dates100).cast(pl.Date)
        for _name in ("AAA", "BBB"):
            pl.DataFrame({
                "date": _dates100_pl,
                "open": np.arange(100, dtype=np.float64) + 100.0,
                "high": np.arange(100, dtype=np.float64) + 101.0,
                "low": np.arange(100, dtype=np.float64) + 99.0,
                "close": np.arange(100, dtype=np.float64) + 100.0,
                "volume": np.full(100, 1_000.0),
            }).write_parquet(_tmpdir_main / f"{_name}.parquet")
        _orig_arrs, _orig_dates = load_parquet_dir(_tmpdir_main, return_dates=True)
        _staged_main = _tmpdir_main / "staged_main"
        materialize_main_dir(_tmpdir_main, _staged_main, oos_tail_days=10)
        _main_loaded, _main_dates = load_parquet_dir(_staged_main, return_dates=True)
        assert set(_main_loaded) == {"AAA", "BBB"}
        for _name in ("AAA", "BBB"):
            _expect_main, _expect_main_d, _expect_oos, _expect_oos_d = oos_split(
                _orig_arrs[_name], _orig_dates[_name], tail_days=10,
            )
            assert _main_loaded[_name].shape[0] == _expect_main.shape[0]
            assert np.array_equal(_main_dates[_name], _expect_main_d)
        _staged_nop = _tmpdir_main / "staged_nop"
        materialize_main_dir(_tmpdir_main, _staged_nop, oos_tail_days=0)
        assert load_parquet_dir(_staged_nop)["AAA"].shape[0] == 100  # tail_days <= 0 keeps everything

    # (22) composed_features (Price-only): price selection + per-channel window normalization
    cf_data = np.array([
        [10.0, 12.0, 9.0, 11.0, 100.0],
        [11.0, 13.0, 10.0, 12.0, 100.0],
        [12.0, 14.0, 11.0, 13.0, 100.0],
        [13.0, 15.0, 12.0, 14.0, 100.0],
        [14.0, 16.0, 13.0, 15.0, 100.0],
        [15.0, 17.0, 14.0, 16.0, 100.0],
    ])
    cf_channels = [
        {"kind": "price", "price": "close", "normalization": "none"},
        {"kind": "price", "price": "high", "normalization": "window_min_max"},
    ]
    cf_win0 = compose_features_window(cf_data, 0, 4, cf_channels)
    assert np.allclose(cf_win0[:, 0], [11.0, 12.0, 13.0, 14.0]), cf_win0[:, 0]
    assert np.allclose(cf_win0[:, 1], [0.0, 1 / 3, 2 / 3, 1.0]), cf_win0[:, 1]

    # true_high / true_low: previous-close clamp, including the "no previous bar" first row.
    th_data = np.array([
        [10.0, 10.0, 10.0, 10.0, 0.0],
        [9.0, 9.5, 8.0, 9.0, 0.0],
        [8.0, 8.5, 7.0, 7.5, 0.0],
    ])
    assert np.allclose(compose_price_channel_window(th_data, 0, 3, "true_high"), [10.0, 10.0, 9.0])
    assert np.allclose(compose_price_channel_window(th_data, 0, 3, "true_low"), [10.0, 8.0, 7.0])

    # Heikin-Ashi price types are rejected, not approximated (still out of scope).
    try:
        compose_price_channel_window(cf_data, 0, 4, "heikin_ashi_close")
        raise AssertionError("expected ValueError for a Heikin-Ashi composed price_type")
    except ValueError as exc:
        assert "Heikin-Ashi" in str(exc)

    # Indicator-kind channels: an index missing from indicator_columns is rejected outright
    # (never silently defaulted to zero), but a *matching* index is accepted (Task4).
    try:
        compose_features_window(cf_data, 0, 4, [{"kind": "indicator", "indicator": "Rsi"}])
        raise AssertionError("expected ValueError for an Indicator-kind channel with no indicator_columns")
    except ValueError:
        pass

    ind_channels = [
        {"kind": "price", "price": "close", "normalization": "none"},
        {"kind": "indicator", "indicator": "Rsi", "normalization": "none"},
    ]
    # channel_1 (index 1, matching ind_channels[1]) supplied pre-aligned, one value per cf_data row.
    ind_columns = {1: np.array([50.0, 55.0, 60.0, 65.0, 70.0, 75.0])}
    ind_win = compose_features_window(cf_data, 0, 4, ind_channels, ind_columns)
    assert np.allclose(ind_win[:, 0], [11.0, 12.0, 13.0, 14.0]), ind_win[:, 0]
    assert np.allclose(ind_win[:, 1], [50.0, 55.0, 60.0, 65.0]), ind_win[:, 1]

    try:
        compose_features_window(cf_data, 0, 4, ind_channels, {0: ind_columns[1]})
        raise AssertionError("expected ValueError when indicator_columns lacks the channel's own index")
    except ValueError:
        pass

    # build_dataset(feature_mode=composed_features) with an Indicator-kind channel: a temp export
    # parquet stands in for IndicatorChannelExporter.cs's output, exercising the real
    # _build_indicator_columns date-alignment path (FR-04) end-to-end.
    ind_dates = np.array(["2024-01-01"], dtype="datetime64[D]") + np.arange(cf_data.shape[0])
    with tempfile.TemporaryDirectory() as _ind_tmpdir:
        ind_export_path = Path(_ind_tmpdir) / "sa_indicator_channels_test_S1.parquet"
        pl.DataFrame({
            "date": pl.Series(ind_dates).cast(pl.Date),
            "channel_1": ind_columns[1],
        }).write_parquet(ind_export_path)

        ind_x, ind_y = build_dataset(
            cf_data, COMPOSED_FEATURES_MODE, window=4, horizon=1,
            feature_spec={"channels": ind_channels}, dates=ind_dates, indicator_export_path=ind_export_path,
        )
        assert ind_x.shape == (2, 4, 2), ind_x.shape
        assert np.allclose(ind_x[0, :, 1], [50.0, 55.0, 60.0, 65.0])
        assert np.allclose(ind_x[1, :, 1], [55.0, 60.0, 65.0, 70.0])

        # FR-05: a warmup (NaN) indicator value excludes that window rather than raising or
        # zero-filling -- here row 0's indicator value is not yet available, so the first
        # candidate window [0,4) is skipped and only [1,5) remains.
        warmup_columns = np.array([np.nan, 55.0, 60.0, 65.0, 70.0, 75.0])
        pl.DataFrame({
            "date": pl.Series(ind_dates).cast(pl.Date),
            "channel_1": warmup_columns,
        }).write_parquet(ind_export_path)
        warm_x, warm_y = build_dataset(
            cf_data, COMPOSED_FEATURES_MODE, window=4, horizon=1,
            feature_spec={"channels": ind_channels}, dates=ind_dates, indicator_export_path=ind_export_path,
        )
        assert warm_x.shape == (1, 4, 2), warm_x.shape
        assert np.allclose(warm_x[0, :, 1], [55.0, 60.0, 65.0, 70.0])

        # FR-04: a requested date absent from the export parquet raises ValueError rather than
        # silently misaligning rows. Shifting the *last* date forward (rather than the first)
        # avoids colliding with an existing date and instead genuinely drops the original last
        # date from the export.
        mismatched_dates = ind_dates.copy()
        mismatched_dates[-1] = mismatched_dates[-1] + np.timedelta64(1, "D")
        pl.DataFrame({
            "date": pl.Series(mismatched_dates).cast(pl.Date),
            "channel_1": ind_columns[1],
        }).write_parquet(ind_export_path)
        try:
            build_dataset(
                cf_data, COMPOSED_FEATURES_MODE, window=4, horizon=1,
                feature_spec={"channels": ind_channels}, dates=ind_dates, indicator_export_path=ind_export_path,
            )
            raise AssertionError("expected ValueError for a date missing from the indicator export")
        except ValueError as exc:
            assert "missing from indicator export" in str(exc)

        # Task8: a duplicate date within the export raises ValueError (fail closed rather than
        # picking an arbitrary matching row).
        pl.DataFrame({
            "date": pl.Series(np.concatenate([ind_dates, ind_dates[-1:]])).cast(pl.Date),
            "channel_1": np.concatenate([ind_columns[1], ind_columns[1][-1:]]),
        }).write_parquet(ind_export_path)
        try:
            build_dataset(
                cf_data, COMPOSED_FEATURES_MODE, window=4, horizon=1,
                feature_spec={"channels": ind_channels}, dates=ind_dates, indicator_export_path=ind_export_path,
            )
            raise AssertionError("expected ValueError for a duplicate date in the indicator export")
        except ValueError as exc:
            assert "duplicate date" in str(exc)

        # Restore the well-formed export before the OOS-style partial-subset lookup below.
        pl.DataFrame({
            "date": pl.Series(ind_dates).cast(pl.Date),
            "channel_1": ind_columns[1],
        }).write_parquet(ind_export_path)

        # Task8: `_build_indicator_columns` must support a *subset* of the export's dates, not
        # just its full row count/order -- this is what run_training.py's `evaluate_oos` needs,
        # since it calls build_dataset on a sliced OOS tail (ds.oos_split's output) while the
        # export parquet still holds the symbol's full history.
        oos_dates = ind_dates[2:]  # a subset, and not starting at row 0 of the export
        oos_x, oos_y = build_dataset(
            cf_data[2:], COMPOSED_FEATURES_MODE, window=2, horizon=1,
            feature_spec={"channels": ind_channels}, dates=oos_dates, indicator_export_path=ind_export_path,
        )
        assert oos_x.shape == (2, 2, 2), oos_x.shape
        # ind_columns[1] = [50, 55, 60, 65, 70, 75]; oos slice starts at export row 2 (value 60.0).
        assert np.allclose(oos_x[0, :, 1], [60.0, 65.0])
        assert np.allclose(oos_x[1, :, 1], [65.0, 70.0])

        # A date the export doesn't have at all (not just out of order) still raises ValueError.
        unknown_date = np.array(["2099-01-01"], dtype="datetime64[D]")
        try:
            build_dataset(
                cf_data[:1], COMPOSED_FEATURES_MODE, window=1, horizon=1,
                feature_spec={"channels": ind_channels}, dates=unknown_date, indicator_export_path=ind_export_path,
            )
            raise AssertionError("expected ValueError for a wholly-unknown requested date")
        except ValueError as exc:
            assert "missing from indicator export" in str(exc)

    try:
        build_dataset(
            cf_data, COMPOSED_FEATURES_MODE, window=4, horizon=1,
            feature_spec={"channels": ind_channels}, dates=ind_dates,
            indicator_export_path=Path(tempfile.gettempdir()) / "sa_selfcheck_does_not_exist.parquet",
        )
        raise AssertionError("expected ValueError for a missing indicator export file")
    except ValueError as exc:
        assert "not found" in str(exc)

    try:
        build_dataset(
            cf_data, COMPOSED_FEATURES_MODE, window=4, horizon=1,
            feature_spec={"channels": ind_channels},
        )
        raise AssertionError("expected ValueError when an Indicator-kind channel has no dates/export path")
    except ValueError:
        pass

    # build_dataset(feature_mode=composed_features): shape/values match the hand-derived windows
    # above, and the classification label is unaffected by the feature composition.
    cf_x, cf_y = build_dataset(
        cf_data, COMPOSED_FEATURES_MODE, window=4, horizon=1,
        threshold=DEFAULT_THRESHOLD, feature_spec={"channels": cf_channels},
    )
    assert cf_x.shape == (2, 4, 2), cf_x.shape
    assert np.array_equal(cf_y, np.array([CLASS_UP, CLASS_UP], dtype=np.int64)), cf_y
    assert np.allclose(cf_x[0, :, 0], [11.0, 12.0, 13.0, 14.0])
    assert np.allclose(cf_x[1, :, 0], [12.0, 13.0, 14.0, 15.0])
    assert np.allclose(cf_x[0, :, 1], [0.0, 1 / 3, 2 / 3, 1.0])

    # composed_features requires a non-empty feature_spec; every other mode requires none.
    try:
        build_dataset(cf_data, COMPOSED_FEATURES_MODE, window=4, horizon=1)
        raise AssertionError("expected ValueError for composed_features with no feature_spec")
    except ValueError:
        pass

    # D03 resource bounds (composed_features only): MaxChannels / MaxTensorSizeMB / MaxBatchSize
    # are checked before any allocation. The module-level bounds are monkeypatched down to small
    # numbers for the duration of this block so the boundary logic itself is exercised without
    # needing real-world-sized channel lists, windows, or histories.
    global MAX_COMPOSED_CHANNELS, MAX_COMPOSED_TENSOR_SIZE_MB, MAX_COMPOSED_BATCH_SAMPLES
    _orig_max_channels, _orig_max_tensor_mb, _orig_max_batch = (
        MAX_COMPOSED_CHANNELS, MAX_COMPOSED_TENSOR_SIZE_MB, MAX_COMPOSED_BATCH_SAMPLES,
    )
    try:
        MAX_COMPOSED_CHANNELS = 2
        too_many_channels = [{"kind": "price", "price": "close", "normalization": "none"}] * 3
        try:
            _validate_feature_spec_channels({"channels": too_many_channels})
            raise AssertionError("expected ValueError for channel count over MaxChannels")
        except ValueError as exc:
            assert "MaxChannels" in str(exc)
        assert len(_validate_feature_spec_channels({"channels": too_many_channels[:2]})) == 2

        MAX_COMPOSED_TENSOR_SIZE_MB = 1
        oversized_channels = [{"kind": "price", "price": "close", "normalization": "none"}] * 300
        try:
            compose_features_window(cf_data, 0, 1000, oversized_channels)
            raise AssertionError("expected ValueError for tensor size over MaxTensorSizeMB")
        except ValueError as exc:
            assert "MaxTensorSizeMB" in str(exc)

        MAX_COMPOSED_BATCH_SAMPLES = 3
        bs_data = np.tile(cf_data[0], (10, 1))
        try:
            build_dataset(
                bs_data, COMPOSED_FEATURES_MODE, window=1, horizon=1,
                feature_spec={"channels": cf_channels},
            )
            raise AssertionError("expected ValueError for sample count over MaxBatchSize")
        except ValueError as exc:
            assert "MaxBatchSize" in str(exc)

        s1 = np.tile(cf_data[0], (4, 1))
        s2 = np.tile(cf_data[0], (4, 1))
        try:
            build_dataset_multi(
                {"S1": s1, "S2": s2}, COMPOSED_FEATURES_MODE, window=1, horizon=1,
                feature_spec={"channels": cf_channels},
            )
            raise AssertionError("expected ValueError for cumulative sample count over MaxBatchSize")
        except ValueError as exc:
            assert "MaxBatchSize" in str(exc)
    finally:
        MAX_COMPOSED_CHANNELS, MAX_COMPOSED_TENSOR_SIZE_MB, MAX_COMPOSED_BATCH_SAMPLES = (
            _orig_max_channels, _orig_max_tensor_mb, _orig_max_batch,
        )

    # the shared bounds file is ordered: a legacy value never exceeds the absolute one
    assert 0 < LEGACY_MAX_SAMPLES <= ABSOLUTE_MAX_SAMPLES
    assert 0 < LEGACY_TENSOR_SIZE_MB <= ABSOLUTE_MAX_TENSOR_SIZE_MB

    # the tensor ceiling is the legacy one without the managed contract and the absolute one with it
    _orig_contract = os.environ.pop("SA_TRAINING_RESOURCE_CONTRACT_VERSION", None)
    try:
        assert _max_tensor_size_mb() == LEGACY_TENSOR_SIZE_MB
        os.environ["SA_TRAINING_RESOURCE_CONTRACT_VERSION"] = "1"
        assert _max_tensor_size_mb() == ABSOLUTE_MAX_TENSOR_SIZE_MB
    finally:
        os.environ.pop("SA_TRAINING_RESOURCE_CONTRACT_VERSION", None)
        if _orig_contract is not None:
            os.environ["SA_TRAINING_RESOURCE_CONTRACT_VERSION"] = _orig_contract

    _orig_env_probe = os.environ.get("SA_TEST_ENV_CAP")
    try:
        os.environ["SA_TEST_ENV_CAP"] = "999999"
        assert _env_int("SA_TEST_ENV_CAP", 128, max_value=256) == 256
        os.environ["SA_TEST_ENV_CAP"] = "-5"
        assert _env_int("SA_TEST_ENV_CAP", 128, max_value=256) == 128
    finally:
        if _orig_env_probe is None:
            os.environ.pop("SA_TEST_ENV_CAP", None)
        else:
            os.environ["SA_TEST_ENV_CAP"] = _orig_env_probe

    # (24) target_type="regression" (T04): make_regression_target's forward log-return
    # formula, build_dataset's (N,1) float32 shape / extra future<=0 LabelGuard, and the
    # existing classification path staying byte-for-byte unchanged (regression guard).
    assert abs(make_regression_target(100.0, 105.0) - np.log(1.05)) < 1e-12
    assert abs(make_regression_target(50.0, 50.0)) < 1e-12  # flat -> ln(1) == 0

    closes = np.array([100.0, 101.0, 102.0, 103.0, 104.0, 105.0, 106.0, 107.0, 108.0, 109.0])
    reg_ohlcv = np.stack([closes, closes, closes, closes, np.full_like(closes, 1000.0)], axis=1)

    x_cls, y_cls = build_dataset(reg_ohlcv, "ohlcv_minmax", window=3, horizon=2)
    assert y_cls.dtype == np.int64 and y_cls.shape == (6,)  # unaffected by target_type default

    x_reg, y_reg = build_dataset(reg_ohlcv, "ohlcv_minmax", window=3, horizon=2, target_type="regression")
    assert y_reg.dtype == np.float32 and y_reg.shape == (6, 1)
    # anchor=data[2]=102, future=data[4]=104 for the first kept window (t=0)
    assert abs(float(y_reg[0, 0]) - np.log(104.0 / 102.0)) < 1e-5

    # future<=0 is excluded for regression only (ln() undefined there); classification keeps it
    # (its guard only requires future to be finite, not positive).
    # Row 9 is the last row: it is the "future" reference for t=5 only (future index =
    # t+window-1+horizon = 9) and is never an anchor or feature-window row for any valid t
    # (t max = 5, anchor index = t+2 <= 7), so corrupting it isolates the regression-only guard.
    neg_future = reg_ohlcv.copy()
    neg_future[9, CLOSE] = -5.0
    x_cls2, y_cls2 = build_dataset(neg_future, "ohlcv_minmax", window=3, horizon=2)
    assert y_cls2.shape == (6,)  # classification: no change, still 6 windows
    x_reg2, y_reg2 = build_dataset(neg_future, "ohlcv_minmax", window=3, horizon=2, target_type="regression")
    assert y_reg2.shape == (5, 1)  # regression: the t=5 window (future=-5) is dropped

    # empty-result shape stays target_type-specific too (too-short array -> no windows at all).
    tiny = reg_ohlcv[:2]
    _, y_empty_cls = build_dataset(tiny, "ohlcv_minmax", window=3, horizon=2)
    assert y_empty_cls.shape == (0,) and y_empty_cls.dtype == np.int64
    _, y_empty_reg = build_dataset(tiny, "ohlcv_minmax", window=3, horizon=2, target_type="regression")
    assert y_empty_reg.shape == (0, 1) and y_empty_reg.dtype == np.float32

    try:
        build_dataset(reg_ohlcv, "ohlcv_minmax", window=3, horizon=2, target_type="ranking")
        raise AssertionError("expected ValueError for unknown target_type")
    except ValueError as exc:
        assert "target_type" in str(exc)

    # split_symbols_chronological / train_val_date_ranges / build_dataset_multi forward
    # target_type through to build_dataset unchanged (plumbing-only regression guard).
    reg_dates = np.array(["2024-01-01"], dtype="datetime64[D]") + np.arange(len(closes))
    x_tr, y_tr, x_va, y_va = split_symbols_chronological(
        {"S1": reg_ohlcv}, "ohlcv_minmax", window=3, horizon=2, n_splits=2, target_type="regression",
    )
    assert y_tr.dtype == np.float32 and (y_tr.ndim == 1 or y_tr.shape[1] == 1)
    assert y_va.dtype == np.float32 and (y_va.ndim == 1 or y_va.shape[1] == 1)
    ranges_reg = train_val_date_ranges(
        {"S1": reg_ohlcv}, {"S1": reg_dates}, feature_mode="ohlcv_minmax",
        window=3, horizon=2, n_splits=2, target_type="regression",
    )
    assert set(ranges_reg.keys()) == set(DATE_RANGE_KEYS)
    x_multi, y_multi = build_dataset_multi(
        {"S1": reg_ohlcv}, "ohlcv_minmax", window=3, horizon=2, target_type="regression",
    )
    assert y_multi.dtype == np.float32 and y_multi.shape[1:] == (1,)

    # (25) calibration segment (T12): a time-ordered tail of the outer train side, disjoint from
    # fit / early-stopping validation / outer test, separated from each by the purge rule; the
    # legacy split is untouched when the flag is off.
    cal_rows = 900
    cal_rng = np.random.default_rng(7)
    def _walk(base: float) -> np.ndarray:
        p = base * np.exp(np.cumsum(cal_rng.normal(0.0, 0.01, cal_rows)))
        a = np.empty((cal_rows, 5))
        a[:, OPEN] = p; a[:, HIGH] = p * 1.01; a[:, LOW] = p * 0.99; a[:, CLOSE] = p
        a[:, VOLUME] = 1_000_000.0
        return a
    cal_days = np.datetime64("2016-01-01") + np.arange(cal_rows).astype("timedelta64[D]")
    cal_symbols = {"A": _walk(100.0), "B": _walk(60.0)}
    cal_dates = {"A": cal_days, "B": cal_days.copy()}
    cal_args = dict(feature_mode="ohlcv_minmax", window=10, horizon=3, threshold=0.005,
                    n_splits=4, gap=None, fold_index=3)
    legacy = independent_fold_data(cal_symbols, cal_dates, inner=True, **cal_args)
    cal_out: Dict[str, np.ndarray] = {}
    carved = independent_fold_data(cal_symbols, cal_dates, inner=True, calibration=True,
                                   calibration_out=cal_out, **cal_args)
    outer_only = independent_fold_data(cal_symbols, cal_dates, **cal_args)
    cal_gap = resolve_purge_gap(10, 3, None)
    for sym in cal_symbols:
        _x, _y, anchors, fit, validation = carved[sym]
        calib = cal_out[sym]
        test = outer_only[sym][4]
        assert len(fit) and len(validation) and len(calib) and len(test), sym
        sets = [set(fit.tolist()), set(validation.tolist()), set(calib.tolist()), set(test.tolist())]
        assert all(not (sets[i] & sets[j]) for i in range(4) for j in range(i + 1, 4)), sym
        assert fit.max() < validation.min() and validation.max() < calib.min() and calib.max() < test.min(), sym
        # label of the last fit/validation/calibration window ends before the next block's first feature.
        assert anchors[fit].max() + 3 < anchors[validation].min() - 10 + 1, sym
        assert anchors[validation].max() + 3 < anchors[calib].min() - 10 + 1, sym
        assert anchors[calib].max() + 3 < anchors[test].min() - 10 + 1, sym
        # the legacy inner split is unchanged and its validation reaches further than the carved one.
        assert legacy[sym][4].max() > validation.max(), sym
        assert np.array_equal(legacy[sym][3], independent_fold_data(
            cal_symbols, cal_dates, inner=True, **cal_args)[sym][3]), sym
    try:
        independent_fold_data(cal_symbols, cal_dates, calibration=True, **cal_args)
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("calibration without the inner split must be rejected")
    try:
        split_symbols_chronological(cal_symbols, "ohlcv_minmax", window=10, horizon=3,
                                    n_splits=4, dates=cal_dates, calibration=True)
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("calibration without an outer fold must be rejected")
    x_c, y_c, x_cv, y_cv = split_symbols_chronological(
        cal_symbols, "ohlcv_minmax", window=10, horizon=3, n_splits=4, dates=cal_dates,
        outer_fold_index=3, calibration=True)
    assert x_c.shape[0] == sum(len(carved[s][3]) for s in cal_symbols)
    assert x_cv.shape[0] == sum(len(carved[s][4]) for s in cal_symbols)

    # (26) bagging (T13, 13-1=B / 13-2): block bootstrap stays inside the fit indices, keeps
    # chronological order, draws ceil(0.8 * n_blocks) blocks, is deterministic per seed key and
    # independent between members; validation rows never change.
    fit_indices = np.arange(100, 100 + 97, dtype=np.int64)  # 97 samples, block length 12 -> 9 blocks
    block = bagging_block_length(10, 3)
    assert block == 12
    sample = bagging_block_bootstrap(fit_indices, block, BAGGING_FRACTION, (7, 0, 3, 0))
    assert set(sample.tolist()) <= set(fit_indices.tolist())
    n_blocks = -(-fit_indices.size // block)
    assert n_blocks == 9
    block_ids = (sample - 100) // block
    assert np.all(np.diff(block_ids) >= 0), "blocks are ordered by position"
    assert int(np.sum((sample - 100) % block == 0)) == math.ceil(0.8 * n_blocks), "one start per drawn block"
    assert np.array_equal(sample, bagging_block_bootstrap(fit_indices, block, BAGGING_FRACTION, (7, 0, 3, 0)))
    assert not np.array_equal(sample, bagging_block_bootstrap(fit_indices, block, BAGGING_FRACTION, (7, 1, 3, 0)))
    assert not np.array_equal(sample, bagging_block_bootstrap(fit_indices, block, BAGGING_FRACTION, (7, 0, 4, 0)))
    # exact ceil: 0.8 * 5 blocks is exactly 4 draws (a float product could overshoot to 5)
    five = np.arange(60, dtype=np.int64)
    assert len(bagging_block_bootstrap(five, 12, 0.8, (1, 0, 0, 0))) == 4 * 12
    assert len(bagging_block_bootstrap(five, 12, 1.0, (1, 0, 0, 0))) == 5 * 12
    assert bagging_block_bootstrap(np.empty(0, dtype=np.int64), 12, 0.8, (1,)).size == 0
    for bad in ((0, 0.8, (1,)), (12, 0.0, (1,)), (12, 1.5, (1,)), (12, 0.8, (-1,)), (12, 0.8, ())):
        try:
            bagging_block_bootstrap(fit_indices, *bad)
        except ValueError:
            pass
        else:  # pragma: no cover
            raise AssertionError(f"bagging input {bad} must be rejected")
    assert bagging_member_seed(42, 0) != bagging_member_seed(42, 1)
    assert bagging_member_seed(42, 2) == bagging_member_seed(42, 2)
    plain_tr, plain_ytr, plain_va, plain_yva = split_symbols_chronological(
        cal_symbols, "ohlcv_minmax", window=10, horizon=3, n_splits=4, dates=cal_dates, outer_fold_index=3)
    spec = BaggingSpec(index=1, count=3, seed=11)
    bag_tr, bag_ytr, bag_va, bag_yva = split_symbols_chronological(
        cal_symbols, "ohlcv_minmax", window=10, horizon=3, n_splits=4, dates=cal_dates, outer_fold_index=3,
        bagging=spec)
    assert np.array_equal(plain_va, bag_va) and np.array_equal(plain_yva, bag_yva)
    assert bag_tr.shape[1:] == plain_tr.shape[1:] and bag_tr.shape[0] != 0
    plain_rows = {row.tobytes() for row in plain_tr}
    assert all(row.tobytes() in plain_rows for row in bag_tr), "bootstrap rows come from the fit side only"
    again = split_symbols_chronological(
        cal_symbols, "ohlcv_minmax", window=10, horizon=3, n_splits=4, dates=cal_dates, outer_fold_index=3,
        bagging=spec)
    assert np.array_equal(bag_tr, again[0])
    ns = argparse.Namespace(bag_index=None, bag_count=None, bag_seed=None, bag_fraction=BAGGING_FRACTION)
    assert bagging_from_args(ns) is None
    ns.bag_index, ns.bag_count = 1, 3
    try:
        bagging_from_args(ns)
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("half-specified bagging must be rejected")
    ns.bag_seed = 5
    assert bagging_from_args(ns) == BaggingSpec(1, 3, 5, BAGGING_FRACTION)
    # tunable block length and fraction (default W+H-1 / 0.8 unchanged): validated, carried by the spec, and used by the split
    assert BaggingSpec(0, 2, 1).resolved_block_length(10, 3) == 12
    assert BaggingSpec(0, 2, 1, block_length=24).resolved_block_length(10, 3) == 24
    for bad_block in (0, -3, 1.5, True):
        try:
            BaggingSpec(0, 2, 1, block_length=bad_block).validate()
        except ValueError:
            pass
        else:  # pragma: no cover
            raise AssertionError(f"bagging block length {bad_block!r} must be rejected")
    ns.bag_block_length, ns.bag_fraction = 24, 0.5
    assert bagging_from_args(ns) == BaggingSpec(1, 3, 5, 0.5, 24)
    wide_tr = split_symbols_chronological(
        cal_symbols, "ohlcv_minmax", window=10, horizon=3, n_splits=4, dates=cal_dates, outer_fold_index=3,
        bagging=BaggingSpec(1, 3, 11, 0.8, 48))[0]
    assert wide_tr.shape[1:] == plain_tr.shape[1:] and not np.array_equal(wide_tr, bag_tr), "the block length reaches the split"
    half_tr = split_symbols_chronological(
        cal_symbols, "ohlcv_minmax", window=10, horizon=3, n_splits=4, dates=cal_dates, outer_fold_index=3,
        bagging=BaggingSpec(1, 3, 11, 0.5))[0]
    assert half_tr.shape[0] < bag_tr.shape[0], "a smaller fraction draws fewer blocks"

    # (27) CPCV counting (13-16 / 13-21): C(N, k) with the cap compared before the value forms; the
    # combination count is asserted separately from any path notion (none is constructed -- 13-17=B).
    import itertools
    assert [cpcv_combination_count(*nk) for nk in ((6, 2), (6, 3), (10, 2), (7, 2), (5, 1), (3, 2))] == [15, 20, 45, 21, 5, 3]
    for nk in ((10, 3), (12, 2), (20, 10), (CPCV_MAX_GROUPS + 1, 1)):
        try:
            cpcv_combination_count(*nk)
        except ValueError:
            pass
        else:  # pragma: no cover
            raise AssertionError(f"CPCV request {nk} must be rejected")
    for nk in ((6, 0), (6, 6), (6, 7), (6, -1), (1, 1), (0, 0), (6.0, 2), (6, True)):
        try:
            cpcv_combination_count(*nk)
        except ValueError:
            pass
        else:  # pragma: no cover
            raise AssertionError(f"CPCV request {nk} must be rejected")
    assert cpcv_combination_count(10, 3, cap=120) == 120
    try:
        cpcv_combination_count(10, 3, cap=119)
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("the cap boundary must reject one below the count")
    for groups, k in ((6, 2), (6, 3), (5, 1), (7, 2)):
        listed = list(itertools.combinations(range(groups), k))
        assert [cpcv_combination(groups, k, i) for i in range(len(listed))] == listed
        per_group = [sum(g in c for c in listed) for g in range(groups)]
        assert per_group == [math.comb(groups - 1, k - 1)] * groups  # every group is tested equally often
    for bad_index in (-1, 15, 1.5):
        try:
            cpcv_combination(6, 2, bad_index)
        except ValueError:
            pass
        else:  # pragma: no cover
            raise AssertionError("combination index out of range must be rejected")

    # (28) CPCV groups: common calendar, remainder to the FIRST groups (13-18=A), shared boundaries for every symbol
    union = np.datetime64("2020-01-01") + np.arange(10).astype("timedelta64[D]")
    spans = cpcv_group_bounds(union, 4)
    assert [int((b - a).astype(int)) + 1 for a, b in spans] == [3, 3, 2, 2]
    assert spans[0][0] == union[0] and spans[-1][1] == union[-1] and spans[1][0] == union[3]
    late = np.concatenate([union[:5], union[3:]])  # duplicates collapse: the calendar is a union
    assert cpcv_group_bounds(late, 4) == spans
    try:
        cpcv_group_bounds(union[:3], 4)
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("fewer calendar dates than groups must be rejected")

    # (29) CPCV purge + embargo + train on both sides of the test groups, on two symbols (B lists late)
    c_args = dict(feature_mode="ohlcv_minmax", window=10, horizon=3, threshold=0.005, n_splits=4, gap=None)
    late_symbols = {"A": cal_symbols["A"], "B": cal_symbols["B"][300:]}
    late_dates = {"A": cal_dates["A"], "B": cal_dates["B"][300:]}
    spec = CpcvSpec(groups=6, test_groups=2, combination=3)  # test groups (0, 4)
    assert spec.test_set == (0, 4)
    selection = cpcv_fold_data(late_symbols, late_dates, spec=spec, **c_args)
    boundaries = cpcv_group_bounds(np.concatenate(list(late_dates.values())), 6)
    first_starts = np.array([a for a, _ in boundaries], dtype="datetime64[D]")
    feature_start = _feature_start_function("ohlcv_minmax", None, None, 10)
    test_spans = []
    for g in spec.test_set:
        rows = []
        for sym in selection:
            _x, _y, anchors, _train, test = selection[sym]
            dd = np.asarray(late_dates[sym]).astype("datetime64[D]")
            gid = np.searchsorted(first_starts, dd[anchors[test]], side="right") - 1
            if (gid == g).any():
                rows.append((dd[feature_start(anchors[test][gid == g])].min(),
                             dd[np.minimum(anchors[test][gid == g] + 3, len(dd) - 1)].max()))
        test_spans.append((min(r[0] for r in rows), max(r[1] for r in rows)))
    for sym, (_x, _y, anchors, train, test) in selection.items():
        dd = np.asarray(late_dates[sym]).astype("datetime64[D]")
        assert not set(train.tolist()) & set(test.tolist()), sym
        gid_test = np.searchsorted(first_starts, dd[anchors[test]], side="right") - 1
        assert set(gid_test.tolist()) <= set(spec.test_set), sym
        gid_train = np.searchsorted(first_starts, dd[anchors[train]], side="right") - 1
        assert not set(gid_train.tolist()) & set(spec.test_set), sym
        for span_start, span_end in test_spans:
            f_dates = dd[feature_start(anchors[train])]
            l_dates = dd[np.minimum(anchors[train] + 3, len(dd) - 1)]
            assert not np.any((f_dates <= span_end) & (l_dates >= span_start)), "purge leaves no overlapping window"
            last_row = int(np.searchsorted(dd, span_end, side="right")) - 1
            fs = feature_start(anchors[train])
            assert not np.any((fs > last_row) & (fs <= last_row + 3)), "embargo of `horizon` bars after the test span"
    # train windows exist on both sides of the later test group (that is what CPCV is)
    gid_a = np.searchsorted(first_starts, np.asarray(late_dates["A"]).astype("datetime64[D]")[selection["A"][2][selection["A"][3]]],
                            side="right") - 1
    assert (gid_a > 4).any() and ((gid_a > 0) & (gid_a < 4)).any()
    # B lists late: it has windows only in the later groups, so it never tests in group 0 (13-19=A)
    gid_b_test = np.searchsorted(first_starts, np.asarray(late_dates["B"]).astype("datetime64[D]")[
        selection["B"][2][selection["B"][4]]], side="right") - 1
    assert set(gid_b_test.tolist()) == {4}
    # per-group window counts reuse the same group layout: they partition each symbol's windows, a symbol without
    # windows in a group is absent from it, and the test windows of a combination match the counted groups
    counts = cpcv_group_window_counts(
        late_symbols, late_dates, groups=6,
        **{k: v for k, v in c_args.items() if k in ("feature_mode", "window", "horizon", "threshold")})
    assert [c["group"] for c in counts] == list(range(6))
    for sym, arr in late_symbols.items():
        _x, _y, all_anchors = build_dataset(arr, "ohlcv_minmax", 10, 3, 0.005, return_anchor_rows=True,
                                            dates=late_dates[sym])
        assert sum(c["symbol_windows"].get(sym, 0) for c in counts) == len(all_anchors), sym
    assert all(c["windows"] == sum(c["symbol_windows"].values()) for c in counts)
    assert "B" not in counts[0]["symbol_windows"] and "A" in counts[0]["symbol_windows"]
    assert all(n > 0 for c in counts for n in c["symbol_windows"].values())
    for sym in selection:
        assert len(selection[sym][4]) == sum(counts[g]["symbol_windows"].get(sym, 0) for g in spec.test_set), sym

    # inner split: fit / validation are disjoint subsets of the train side, validation later than fit
    inner = cpcv_fold_data(cal_symbols, cal_dates, spec=CpcvSpec(6, 2, 7), inner=True, **c_args)
    outer = cpcv_fold_data(cal_symbols, cal_dates, spec=CpcvSpec(6, 2, 7), **c_args)
    for sym in cal_symbols:
        _x, _y, anchors, fit, validation = inner[sym]
        train = set(outer[sym][3].tolist())
        assert len(fit) and len(validation) and set(fit.tolist()) | set(validation.tolist()) <= train
        assert not set(fit.tolist()) & set(validation.tolist()) and fit.max() < validation.min()
        assert not set(validation.tolist()) & set(outer[sym][4].tolist())

    # (30) CPCV through the trainer split + argparse helpers; exclusivity is explicit
    x_f, y_f, x_v, y_v = split_symbols_chronological(
        cal_symbols, "ohlcv_minmax", window=10, horizon=3, n_splits=4, dates=cal_dates, cpcv=CpcvSpec(6, 2, 7))
    assert x_f.shape[0] == sum(len(inner[s][3]) for s in inner) and x_v.shape[0] == sum(len(inner[s][4]) for s in inner)
    ranges = train_val_date_ranges(cal_symbols, cal_dates, feature_mode="ohlcv_minmax", window=10, horizon=3,
                                   n_splits=4, cpcv=CpcvSpec(6, 2, 7))
    assert ranges[DATE_RANGE_KEYS[0]] and ranges[DATE_RANGE_KEYS[2]]
    for extra in (dict(outer_fold_index=3), dict(calibration=True), dict(bagging=BaggingSpec(0, 2, 1))):
        try:
            split_symbols_chronological(cal_symbols, "ohlcv_minmax", window=10, horizon=3, n_splits=4,
                                        dates=cal_dates, cpcv=CpcvSpec(6, 2, 7), **extra)
        except ValueError:
            pass
        else:  # pragma: no cover
            raise AssertionError(f"CPCV with {list(extra)} must be rejected")
    try:
        split_symbols_chronological(cal_symbols, "ohlcv_minmax", window=10, horizon=3, n_splits=4, cpcv=CpcvSpec(6, 2, 7))
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("CPCV needs dates")
    cp = argparse.Namespace(cpcv_groups=None, cpcv_test_groups=None, cpcv_combination=None)
    assert cpcv_from_args(cp) is None and cpcv_from_args(argparse.Namespace()) is None
    cp.cpcv_groups = 6
    try:
        cpcv_from_args(cp)
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("half-specified CPCV must be rejected")
    cp.cpcv_test_groups, cp.cpcv_combination = 2, 14
    assert cpcv_from_args(cp) == CpcvSpec(6, 2, 14)
    cp.cpcv_combination = 15
    try:
        cpcv_from_args(cp)
    except ValueError:
        pass
    else:  # pragma: no cover
        raise AssertionError("combination index beyond C(N, k) must be rejected")

    # (31) CPCV temporality property: on random irregular calendars of three symbols with different spans, EVERY combination
    # keeps every train window's information interval clear of every test span (purge), leaves `horizon` bars after each
    # span out (embargo), never lets a train window sit in a test group, and the test windows are exactly the counted ones.
    prop_horizon, prop_window = 4, 8
    prop_args = dict(feature_mode="ohlcv_minmax", window=prop_window, horizon=prop_horizon, threshold=0.005,
                     n_splits=4, gap=None)
    prop_feature_start = _feature_start_function("ohlcv_minmax", None, None, prop_window)
    checked, two_sided = 0, 0
    for prop_seed in range(6):
        prop_rng = np.random.default_rng(500 + prop_seed)
        prop_symbols, prop_dates = {}, {}
        for name in ("P", "Q", "R"):
            rows = int(prop_rng.integers(260, 420))
            steps = prop_rng.integers(1, 4, size=rows)  # irregular calendar: 1..3 days between bars
            start = np.datetime64("2018-01-01") + np.timedelta64(int(prop_rng.integers(0, 90)), "D")
            prop_dates[name] = start + np.cumsum(steps).astype("timedelta64[D]")
            walk = 50.0 * np.exp(np.cumsum(prop_rng.normal(0.0, 0.012, rows)))
            block = np.empty((rows, 5))
            block[:, OPEN] = walk; block[:, HIGH] = walk * 1.01; block[:, LOW] = walk * 0.99; block[:, CLOSE] = walk
            block[:, VOLUME] = 1_000_000.0
            prop_symbols[name] = block
        union = np.concatenate(list(prop_dates.values()))
        for groups_n, test_n in ((4, 1), (5, 2), (6, 2), (6, 3)):
            counts_all = cpcv_group_window_counts(
                prop_symbols, prop_dates, groups=groups_n,
                feature_mode="ohlcv_minmax", window=prop_window, horizon=prop_horizon, threshold=0.005)
            first_days = np.array([a for a, _ in cpcv_group_bounds(union, groups_n)], dtype="datetime64[D]")
            for combination in range(cpcv_combination_count(groups_n, test_n)):
                spec_i = CpcvSpec(groups_n, test_n, combination)
                try:
                    chosen = cpcv_fold_data(prop_symbols, prop_dates, spec=spec_i, **prop_args)
                except ValueError:
                    continue  # a combination may leave no train or no test window; that is an explicit failure, not a leak
                checked += 1
                test_set = spec_i.test_set
                spans = []
                for g in test_set:
                    firsts, lasts = [], []
                    for sym, (_x, _y, anchors, _train, test) in chosen.items():
                        d = np.asarray(prop_dates[sym]).astype("datetime64[D]")
                        group_ids = np.searchsorted(first_days, d[anchors[test]], side="right") - 1
                        in_group = anchors[test][group_ids == g]
                        if in_group.size:
                            firsts.append(d[prop_feature_start(in_group)].min())
                            lasts.append(d[np.minimum(in_group + prop_horizon, len(d) - 1)].max())
                    spans.append((min(firsts), max(lasts)))
                for sym, (_x, _y, anchors, train, test) in chosen.items():
                    d = np.asarray(prop_dates[sym]).astype("datetime64[D]")
                    assert not set(train.tolist()) & set(test.tolist())
                    train_groups = np.searchsorted(first_days, d[anchors[train]], side="right") - 1
                    assert not set(train_groups.tolist()) & set(test_set), "no train window sits inside a test group"
                    feature_dates = d[prop_feature_start(anchors[train])]
                    label_dates = d[np.minimum(anchors[train] + prop_horizon, len(d) - 1)]
                    starts = prop_feature_start(anchors[train])
                    for span_start, span_end in spans:
                        assert not np.any((feature_dates <= span_end) & (label_dates >= span_start)), "purge"
                        last_row = int(np.searchsorted(d, span_end, side="right")) - 1
                        assert not np.any((starts > last_row) & (starts <= last_row + prop_horizon)), "embargo"
                    if train.size and test.size and (train_groups.min() < min(test_set) < train_groups.max()
                                                     or train_groups.min() < max(test_set) < train_groups.max()):
                        two_sided += 1
                    assert len(test) == sum(counts_all[g]["symbol_windows"].get(sym, 0) for g in test_set), (sym, test_set)
    assert checked >= 100, checked  # the property was exercised on many combinations, not vacuously
    assert two_sided >= 1, "some combination trains on both sides of a test group (that is what CPCV is)"

    # (36) the stacking meta segment is the calibration carve: the flags select the same holdout, only --calibration stamps a ref
    def namespace(**kwargs):
        defaults = dict(calibration=False, meta_segment=False, outer_fold_index=2)
        return argparse.Namespace(**{**defaults, **kwargs})

    assert not holdout_segment_requested(namespace())
    assert holdout_segment_requested(namespace(calibration=True)) and holdout_segment_requested(namespace(meta_segment=True))
    assert not holdout_segment_requested(argparse.Namespace())  # a hand-assembled namespace sets neither option
    check_meta_segment(namespace(meta_segment=True), "classification")
    check_meta_segment(namespace(), "regression")  # nothing requested: nothing to check
    for bad_meta in (namespace(meta_segment=True, outer_fold_index=None), namespace(meta_segment=True, calibration=True)):
        try:
            check_meta_segment(bad_meta, "classification")
        except SystemExit:
            pass
        else:  # pragma: no cover
            raise AssertionError("an unsupported --meta-segment combination must be rejected")
    try:
        check_meta_segment(namespace(meta_segment=True), "regression")
    except SystemExit:
        pass
    else:  # pragma: no cover
        raise AssertionError("--meta-segment needs a classification target")
    meta_parser = argparse.ArgumentParser()
    add_meta_segment_argument(meta_parser)
    assert meta_parser.parse_args([]).meta_segment is False and meta_parser.parse_args(["--meta-segment"]).meta_segment is True
    # same carve as the calibration segment: the meta tail is disjoint from fit / validation and from the outer test
    meta_out: Dict[str, np.ndarray] = {}
    meta_selected = independent_fold_data(cal_symbols, cal_dates, inner=True, calibration=True, calibration_out=meta_out, **cal_args)
    for sym, (_x, _y, _a, fit_idx, val_idx) in meta_selected.items():
        assert not set(meta_out[sym].tolist()) & (set(fit_idx.tolist()) | set(val_idx.tolist())) and len(meta_out[sym])
    # (t) synthetic marks (R4 / S01 B, S02 A, S03 A): marked data is refused by default, an unmarked folder behaves as before
    with tempfile.TemporaryDirectory(prefix="sa_ds_synth_") as _syn_name:
        _syn_root = Path(_syn_name)
        _days = [datetime.date(2021, 1, 4) + datetime.timedelta(days=i) for i in range(10)]
        _frame = pl.DataFrame({"date": _days, "open": [10.0] * 10, "high": [11.0] * 10, "low": [9.0] * 10, "close": [10.5] * 10,
                               "volume": [100] * 10})
        _mixed = _syn_root / "mixed"
        _mixed.mkdir()
        _frame.write_parquet(_mixed / "REAL.parquet")
        _frame.write_parquet(_mixed / "SYN_1.parquet", metadata={SYNTHETIC_ORIGIN_KEY: SYNTHETIC_ORIGIN, "sa.synthetic_run_id": "r"})
        assert is_synthetic_parquet(_mixed / "SYN_1.parquet") and not is_synthetic_parquet(_mixed / "REAL.parquet")
        assert not is_synthetic_parquet(_syn_root / "missing.parquet") and not is_synthetic_dir(_mixed) and not is_synthetic_dir(_syn_root / "x")

        def _refused(call) -> str:
            try:
                call()
            except ValueError as exc:
                return str(exc)
            raise AssertionError("a synthetic source must be refused")

        assert "SYN_1.parquet" in _refused(lambda: load_parquet_dir(_mixed))                                # a marked file, no manifest (S02 A)
        assert set(load_parquet_dir(_mixed, symbols=["REAL"])) == {"REAL"}                                     # only loaded files are inspected
        assert set(load_parquet_dir(_mixed, allow_synthetic=True)) == {"REAL", "SYN_1"}
        assert "synthetic data" in _refused(lambda: materialize_filtered_dir(_mixed, _syn_root / "m1"))
        assert "synthetic data" in _refused(lambda: materialize_main_dir(_mixed, _syn_root / "m2", oos_tail_days=3))
        materialize_filtered_dir(_mixed, _syn_root / "m3", symbols=["REAL"])                                  # the unmarked file passes
        assert not is_synthetic_parquet(_syn_root / "m3" / "REAL.parquet")
        materialize_filtered_dir(_mixed, _syn_root / "m4", symbols=["SYN_1"], allow_synthetic=True)           # verbatim copy keeps the mark
        assert is_synthetic_parquet(_syn_root / "m4" / "SYN_1.parquet")
        materialize_filtered_dir(_mixed, _syn_root / "m5", symbols=["SYN_1"], start="2021-01-06", allow_synthetic=True)
        assert is_synthetic_parquet(_syn_root / "m5" / "SYN_1.parquet") and load_parquet_dir(_syn_root / "m5", allow_synthetic=True)["SYN_1"].shape[0] == 8
        materialize_main_dir(_mixed, _syn_root / "m6", oos_tail_days=3, allow_synthetic=True)                 # a row-filtering rewrite keeps the mark too
        assert is_synthetic_parquet(_syn_root / "m6" / "SYN_1.parquet") and not is_synthetic_parquet(_syn_root / "m6" / "REAL.parquet")
        _manifest_only = _syn_root / "manifest_only"
        _manifest_only.mkdir()
        _frame.write_parquet(_manifest_only / "AAA.parquet")
        (_manifest_only / SYNTHETIC_MANIFEST).write_text(json.dumps({"data_origin": SYNTHETIC_ORIGIN}), encoding="utf-8")
        assert is_synthetic_dir(_manifest_only) and "synthetic_manifest.json" in _refused(lambda: load_parquet_dir(_manifest_only))
        assert set(load_parquet_dir(_manifest_only, allow_synthetic=True)) == {"AAA"}
        # H2 / DF14 B: a manifest that EXISTS but cannot be classified is refused (fail closed), naming the file; allow_synthetic bypasses
        for _bad_manifest in ("not json", json.dumps(["data_origin"]), json.dumps({}), json.dumps({"data_origin": 5}), json.dumps({"data_origin": None})):
            (_manifest_only / SYNTHETIC_MANIFEST).write_text(_bad_manifest, encoding="utf-8")
            assert "synthetic_manifest.json" in _refused(lambda: is_synthetic_dir(_manifest_only)), _bad_manifest
            assert "cannot verify" in _refused(lambda: load_parquet_dir(_manifest_only)), _bad_manifest
            assert "cannot verify" in _refused(lambda: materialize_filtered_dir(_manifest_only, _syn_root / "m7"))
            assert set(load_parquet_dir(_manifest_only, allow_synthetic=True)) == {"AAA"}                     # the explicit opt-in is unchanged
        (_manifest_only / SYNTHETIC_MANIFEST).write_bytes(b"\xff\xfe\x00bad")                                 # not even UTF-8
        assert "cannot verify" in _refused(lambda: load_parquet_dir(_manifest_only))
        (_manifest_only / SYNTHETIC_MANIFEST).write_text(json.dumps({"data_origin": "observed"}), encoding="utf-8")
        assert not is_synthetic_dir(_manifest_only) and set(load_parquet_dir(_manifest_only)) == {"AAA"}     # readable, another origin: loads as before
        (_manifest_only / SYNTHETIC_MANIFEST).unlink()
        assert not is_synthetic_dir(_manifest_only) and set(load_parquet_dir(_manifest_only)) == {"AAA"}     # no manifest: an observed folder
        # no polars metadata API: the mark cannot be verified -> refuse, except under allow_synthetic (which never asks); a readable unmarked file loads
        from unittest import mock
        with mock.patch.object(pl, "read_parquet_metadata", None):
            assert "read_parquet_metadata" in _refused(lambda: is_synthetic_parquet(_mixed / "REAL.parquet"))
            assert "cannot verify" in _refused(lambda: load_parquet_dir(_mixed, symbols=["REAL"]))
            assert set(load_parquet_dir(_mixed, symbols=["REAL"], allow_synthetic=True)) == {"REAL"}
            assert "read_parquet_metadata" in _refused(lambda: materialize_filtered_dir(_mixed, _syn_root / "m8", symbols=["REAL"], start="2021-01-06",
                                                                                         allow_synthetic=True))
        assert not is_synthetic_parquet(_mixed / "REAL.parquet") and set(load_parquet_dir(_mixed, symbols=["REAL"])) == {"REAL"}
    # 38. class weights: the default is bit-identical to the former per-trainer inverse-frequency formula; power 0 is unweighted, 0.5 the square root.
    y_w = np.array([0] * 50 + [1] * 30 + [2] * 20 + [0] * 10)
    old_counts = np.array([(y_w == c).sum() for c in range(3)], dtype=np.float64)
    old_counts[old_counts == 0] = 1.0
    old_w = old_counts.sum() / (3 * old_counts)
    assert np.array_equal(class_weight_vector(y_w), old_w) and np.array_equal(class_weight_vector(y_w, 1.0), old_w)
    assert np.array_equal(class_weight_vector(y_w, 0.0), np.ones(3))
    assert np.allclose(class_weight_vector(y_w, 0.5), np.sqrt(old_w), rtol=0, atol=1e-15)
    absent = class_weight_vector(np.array([0, 0, 1, 1]))  # class 2 does not occur: counts [2, 2, 1] -> total 5
    assert np.allclose(absent, [5 / 6, 5 / 6, 5 / 3])
    assert resolve_class_weight_power(None) == DEFAULT_CLASS_WEIGHT_POWER == 1.0 and resolve_class_weight_power(0) == 0.0
    for bad in (-0.01, 1.01, float("nan"), float("inf")):
        try:
            resolve_class_weight_power(bad)
        except ValueError as exc:
            assert "--class-weight-power must be in [0, 1]" in str(exc)
        else:
            raise AssertionError(f"class-weight-power {bad} must be refused")
    print("dataset.py selfcheck: OK (38 groups passed)")


def _run_build(args: argparse.Namespace) -> None:
    data_dir = args.data_dir
    if args.timeframe is not None:
        data_dir = resolve_timeframe_dir(args.timeframe)
    want_dates = args.oos_tail_days is not None
    loaded = load_parquet_dir(
        data_dir,
        strict_corp_actions=args.strict_adjustment,
        symbols=args.symbols,
        start=args.start,
        end=args.end,
        return_dates=want_dates,
    )
    symbols, dates = loaded if want_dates else (loaded, None)
    if not symbols:
        print(f"No parquet files under {data_dir}")
        sys.exit(1)

    if want_dates:
        main_rows = oos_rows = 0
        for sym, arr in symbols.items():
            m_arr, _m_d, o_arr, _o_d = oos_split(arr, dates[sym], args.oos_tail_days)
            main_rows += m_arr.shape[0]
            oos_rows += o_arr.shape[0]
        print(
            f"oos_tail_days={args.oos_tail_days}: main rows={main_rows} "
            f"out-of-sample rows={oos_rows} (held out from training and CV)"
        )

    x, y = build_dataset_multi(
        symbols, args.feature_mode, window=args.window,
        horizon=args.horizon, threshold=args.threshold,
    )
    counts = {CLASS_LABELS[c]: int((y == c).sum()) for c in (CLASS_UP, CLASS_DOWN, CLASS_NEUTRAL)}
    print(f"symbols={len(symbols)} feature_mode={args.feature_mode}")
    print(f"X.shape={x.shape} dtype={x.dtype}")
    print(f"y.shape={y.shape} dtype={y.dtype}")
    print(f"class distribution={counts}")


def _parse_args(argv: List[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Build/verify the ONNX trend-predictor training dataset.")
    parser.add_argument("--data-dir", type=Path, default=DEFAULT_DATA_DIR)
    parser.add_argument(
        "--timeframe", choices=sorted(TIMEFRAME_DIRS), default=None,
        help="Resolve --data-dir from Data/{Daily,Weekly,Monthly} instead of passing a path.",
    )
    parser.add_argument("--feature-mode", choices=FEATURE_MODES, default="ohlcv_minmax")
    parser.add_argument("--window", type=int, default=DEFAULT_WINDOW)
    parser.add_argument("--horizon", type=int, default=DEFAULT_HORIZON)
    parser.add_argument("--threshold", type=float, default=DEFAULT_THRESHOLD)
    parser.add_argument(
        "--symbols", type=lambda s: [t.strip() for t in s.split(",") if t.strip()], default=None,
        metavar="SYM[,SYM...]", help="Restrict the build to these tickers (case-insensitive).",
    )
    parser.add_argument(
        "--start", type=str, default=None, metavar="YYYY-MM-DD",
        help="Inclusive lower bound on the date column.",
    )
    parser.add_argument(
        "--end", type=str, default=None, metavar="YYYY-MM-DD",
        help="Inclusive upper bound on the date column.",
    )
    parser.add_argument(
        "--oos-tail-days", type=int, default=None, metavar="N",
        help="Report how many rows the newest N calendar days (the fixed out-of-sample "
             "holdout, excluded from training and cross-validation) would carry.",
    )
    parser.add_argument("--selfcheck", action="store_true", help="Run boundary-math assertions and exit.")
    parser.add_argument(
        "--strict-adjustment", action="store_true",
        help="Raise (instead of warn) when a symbol has a bar return that looks like an unadjusted split/dividend.",
    )
    parser.add_argument(
        "--emit-parity-vectors", type=Path, default=None, metavar="PATH",
        help="Write raw windows + their feature transforms as JSON for the C#/Python parity test.",
    )
    return parser.parse_args(argv)


if __name__ == "__main__":
    ns = _parse_args(sys.argv[1:])
    if ns.selfcheck:
        _run_selfcheck()
    elif ns.emit_parity_vectors is not None:
        _run_emit_parity(ns)
    else:
        _run_build(ns)
