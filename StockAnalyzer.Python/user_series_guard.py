"""Protection of imported user series (symbols with the reserved prefix, or listed in the user-series registry) from the vendor sync scripts.

A user series is a time series the owner imported in the application. update_daily.py, update_metadata.py and update_pipeline.py must never fetch into, trim or
replace it, so an explicit ``--ticker USR-X`` run is refused here (a warning and nothing else: the exit code stays 0, the series is simply not a sync target).

The rules come from ``user_series_contract.json`` (next to this file), the shared machine-readable definition; the C# side is held to the same file with parity
tests. The registry (``<Data>/Config/user_series_registry.json``, written by the application) is read best-effort: an unreadable registry leaves the reserved prefix
as the only test, which is the same fail-closed fallback as the C# guard. Run ``python user_series_guard.py --selfcheck`` to evaluate the probes of the file.
"""

from __future__ import annotations

import json
import logging
import os
import sys
from pathlib import Path

from symbol_validator import canonicalize_ticker

CONTRACT_FILE: Path = Path(__file__).resolve().with_name("user_series_contract.json")


def _load_contract() -> dict:
    # A missing or unreadable contract must fail loudly at import: a guard with silently different rules would be worse than none.
    with CONTRACT_FILE.open(encoding="utf-8") as handle:
        return json.load(handle)


_CONTRACT = _load_contract()

RESERVED_PREFIX: str = str(_CONTRACT["reserved_prefix"])
REGISTRY_DIRECTORY: str = str(_CONTRACT["registry_directory"])
REGISTRY_FILE_NAME: str = str(_CONTRACT["registry_file_name"])


def registry_path(daily_root: str | os.PathLike[str]) -> Path:
    """Where the application writes the registry: ``<Data>/Config/...``, the Data folder being the parent of the logical daily folder ``daily_root``.

    Resolves relative segments via ``os.path.abspath`` without dereferencing symlinks/junctions so a shared physical ``Daily`` target
    never hides the logical root's own ``Config/user_series_registry.json``. Honors ``SA_DATA_ROOT_LOGICAL`` when set.
    """
    logical_root = os.environ.get("SA_DATA_ROOT_LOGICAL")
    if logical_root:
        return Path(os.path.abspath(logical_root)) / REGISTRY_DIRECTORY / REGISTRY_FILE_NAME
    return Path(os.path.abspath(os.fspath(daily_root))).parent / REGISTRY_DIRECTORY / REGISTRY_FILE_NAME


def read_registry_symbols(daily_root: str | os.PathLike[str] | None) -> frozenset[str]:
    """Canonical symbols listed in the registry. A missing file, or ``daily_root`` None, is an empty list; an unreadable or malformed file is reported and counts as empty (prefix only)."""
    if daily_root is None:
        return frozenset()
    path = registry_path(daily_root)
    if not path.exists():
        return frozenset()
    try:
        with path.open(encoding="utf-8-sig") as handle:
            document = json.load(handle)
        entries = document["series"]
        return frozenset(canonicalize_ticker(entry["symbol"]) for entry in entries)
    except (OSError, ValueError, KeyError, TypeError) as exc:
        logging.warning("The user-series registry %s is unreadable (%s); only the reserved prefix %s protects user series.", path, exc, RESERVED_PREFIX)
        return frozenset()


def has_reserved_prefix(symbol: object) -> bool:
    """True when the canonical form of ``symbol`` (trimmed, upper case, '.' becomes '-') starts with the reserved prefix. Reads nothing."""
    return isinstance(symbol, str) and canonicalize_ticker(symbol).startswith(RESERVED_PREFIX)


def is_user_series(symbol: object, registry: frozenset[str] = frozenset()) -> bool:
    """True when ``symbol`` has the reserved prefix or is listed in ``registry`` (the result of ``read_registry_symbols``; empty means the prefix is the only test)."""
    if not isinstance(symbol, str) or not symbol.strip():
        return False
    if has_reserved_prefix(symbol):
        return True
    return canonicalize_ticker(symbol) in registry


def split_user_series(symbols: list[str], daily_root: str | os.PathLike[str] | None = None) -> tuple[list[str], list[str]]:
    """Splits ``symbols`` into (sync targets, user series), keeping the order. The registry of ``daily_root`` is read once (None: the prefix is the only test)."""
    registry = read_registry_symbols(daily_root) if symbols else frozenset()
    kept: list[str] = []
    protected: list[str] = []
    for symbol in symbols:
        (protected if is_user_series(symbol, registry) else kept).append(symbol)
    return kept, protected


def warn_protected(script: str, protected: list[str]) -> None:
    """The one warning every script logs for a refused user series."""
    for symbol in protected:
        logging.warning("%s: %r is an imported user series; it is never synchronized, so it was skipped.", script, symbol)


def check_contract(contract: dict) -> list[str]:
    """Problems found when the prefix rule is evaluated on the probes of ``contract`` (empty = consistent). The registry is not consulted."""
    problems: list[str] = []
    if not contract.get("probes"):
        problems.append("no probes")
    for probe in contract.get("probes", []):
        got = has_reserved_prefix(probe["symbol"])
        if got != probe["user_series"]:
            problems.append(f"probe {probe['symbol']!r} expected {probe['user_series']} got {got}")
    return problems


def _run_selfcheck() -> None:
    problems = check_contract(_CONTRACT)
    assert not problems, problems
    assert not has_reserved_prefix(None), "a non-string is never a user series"
    broken = json.loads(json.dumps(_CONTRACT))
    broken["probes"].append({"symbol": "AAPL", "user_series": True})
    assert any("probe 'AAPL'" in p for p in check_contract(broken)), "a wrong probe must be reported"
    print(f"user_series_guard.py selfcheck: OK ({len(_CONTRACT['probes'])} probes)")


if __name__ == "__main__":
    if "--selfcheck" in sys.argv[1:]:
        _run_selfcheck()
    else:
        raise SystemExit("user_series_guard.py has no command line; use --selfcheck")
