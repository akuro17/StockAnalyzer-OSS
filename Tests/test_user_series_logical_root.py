"""Tests logical-root registry lookup through symlinks/junctions and candidate-only update_daily staging."""
from __future__ import annotations

import datetime as dt
import json
import os
import subprocess
import sys
from pathlib import Path
from unittest.mock import Mock

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "StockAnalyzer.Python"))
import update_daily as daily
import user_series_guard as guard
from test_split_resync import ScriptedProvider
from test_update_daily_ohlc_check import _provider_frame, _storage_frame


def _snapshot(root: Path) -> dict[str, bytes]:
    return {p.relative_to(root).as_posix(): p.read_bytes() for p in root.rglob("*") if p.is_file()}


def _create_dir_link(link_path: Path, target_path: Path) -> None:
    if os.name == "nt":
        proc = subprocess.run(
            ["cmd", "/c", "mklink", "/J", str(link_path), str(target_path)],
            capture_output=True,
            text=True,
            check=False,
        )
        if proc.returncode != 0:
            pytest.skip(f"Unable to create NTFS junction in test sandbox: {proc.stderr or proc.stdout}")
    else:
        os.symlink(target_path, link_path, target_is_directory=True)


def test_registry_path_resolves_logical_root_without_dereferencing_junction(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.delenv("SA_DATA_ROOT_LOGICAL", raising=False)

    shared_physical_daily = tmp_path / "SharedPool" / "SharedDaily"
    shared_physical_daily.mkdir(parents=True)

    logical_data = tmp_path / "LogicalApp" / "Data"
    logical_config = logical_data / "Config"
    logical_config.mkdir(parents=True)
    registry_file = logical_config / guard.REGISTRY_FILE_NAME
    registry_file.write_text(json.dumps({"schemaVersion": 1, "series": [{"symbol": "LEGACYUSER"}]}), encoding="utf-8")

    logical_daily = logical_data / "Daily"
    _create_dir_link(logical_daily, shared_physical_daily)

    resolved = guard.registry_path(logical_daily)
    assert os.path.abspath(resolved) == os.path.abspath(registry_file)
    assert "LEGACYUSER" in guard.read_registry_symbols(logical_daily)

    # Also honor explicit SA_DATA_ROOT_LOGICAL even when a physical target path is passed directly.
    monkeypatch.setenv("SA_DATA_ROOT_LOGICAL", str(logical_data))
    assert os.path.abspath(guard.registry_path(shared_physical_daily)) == os.path.abspath(registry_file)
    assert "LEGACYUSER" in guard.read_registry_symbols(shared_physical_daily)


def test_update_daily_candidate_output_dir_leaves_live_data_root_untouched(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    import data_provider as provider_module
    from yahoo_cooldown import YahooCooldown

    monkeypatch.setattr(provider_module, "WORKER_YAHOO_COOLDOWN", YahooCooldown())
    monkeypatch.setattr(daily.StockDataProvider, "get_daily_data", Mock(side_effect=AssertionError("Live vendor access forbidden")))
    monkeypatch.setattr(daily, "update_ticker_metadata", Mock(side_effect=AssertionError("Live metadata mutation forbidden")))

    data_root = tmp_path / "ManagedData"
    daily_dir = data_root / "Daily"
    daily_dir.mkdir(parents=True)
    _storage_frame(
        [
            (dt.date(2026, 1, 2), 10, 12, 8, 11, 100),
            (dt.date(2026, 1, 3), 11, 13, 10, 12, 100),
        ]
    ).write_parquet(daily_dir / "AAA.parquet")

    candidate_dir = tmp_path / "CandidateOut"
    monkeypatch.setattr(daily, "DATA_ROOT", str(daily_dir))
    before = _snapshot(data_root)

    provider = ScriptedProvider(_provider_frame([(dt.date(2026, 1, 4), 12, 14, 11, 13, 200)]))
    published, invalid_bars = daily._update_ticker_impl(
        provider,
        "AAA",
        candidate_output_dir=str(candidate_dir),
    )

    assert published is True
    assert invalid_bars == 0
    assert (candidate_dir / "AAA.parquet").exists()
    assert _snapshot(data_root) == before
