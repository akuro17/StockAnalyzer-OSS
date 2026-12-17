"""Versioned, non-authoritative provenance for Daily Parquet produced by the update adapter.

The active adapter cannot distinguish an absent split/open from an imputed value.
This module intentionally has no writer for Verified evidence. A matching sidecar
binds these observations to one file generation; it does not attest market data.
"""
from dataclasses import dataclass
from datetime import date
import hashlib
import json
import os
from pathlib import Path
import tempfile

SCHEMA_VERSION = 1
SIDECAR_SUFFIX = ".pair-basis.v1.json"
_HASH_CHUNK_BYTES = 1024 * 1024


@dataclass(frozen=True)
class _Generation:
    sha256: str
    byte_length: int


@dataclass(frozen=True)
class _ObservedRange:
    first_session: str | None
    last_session: str | None
    row_count: int


@dataclass(frozen=True)
class DailyPairBasisEvidence:
    canonical_symbol: str
    generation: _Generation
    source_id: str
    client_version: str | None
    declared_price_basis: str
    observed_range: _ObservedRange


def create_daily_parquet_stage(target: str) -> str:
    """Reserve a private staging name on the target volume without changing its data."""
    path = Path(target)
    fd, name = tempfile.mkstemp(prefix=f".{path.name}.", suffix=".tmp", dir=path.parent)
    os.close(fd)
    return name


def prepare_unverified_evidence(
    staged_parquet: str,
    canonical_symbol: str,
    first_session: date | None,
    last_session: date | None,
    row_count: int,
    *,
    uses_yahoo_adapter: bool,
    client_version: str | None,
) -> DailyPairBasisEvidence:
    """Bind source and observed bounds to the exact private stage, never to a path reopened after publication."""
    if row_count < 0 or (
        row_count == 0 and (first_session is not None or last_session is not None)
    ) or (
        row_count > 0 and (
            type(first_session) is not date or type(last_session) is not date or first_session > last_session
        )
    ):
        raise ValueError("Daily pair evidence requires ordered dates or an explicitly empty observation range.")

    digest = hashlib.sha256()
    byte_count = 0
    with open(staged_parquet, "rb") as source:
        while block := source.read(_HASH_CHUNK_BYTES):
            digest.update(block)
            byte_count += len(block)
    if byte_count == 0:
        raise ValueError("Daily pair evidence cannot describe an empty Parquet file.")

    return DailyPairBasisEvidence(
        canonical_symbol=canonical_symbol,
        generation=_Generation(digest.hexdigest(), byte_count),
        source_id="yahoo_finance_via_yfinance" if uses_yahoo_adapter else "unknown",
        client_version=client_version[:64] if uses_yahoo_adapter and isinstance(client_version, str) else None,
        declared_price_basis="split_adjusted_auto_adjust_false" if uses_yahoo_adapter else "unknown",
        observed_range=_ObservedRange(
            first_session.isoformat() if first_session is not None else None,
            last_session.isoformat() if last_session is not None else None,
            row_count,
        ),
    )


def publish_unverified_evidence(target_parquet: str, evidence: DailyPairBasisEvidence) -> None:
    """Publish only after the data swap. A reader must independently match the resulting generation.

    The two replaces are not one transaction. An old, missing, concurrently replaced or
    Unverified sidecar must never authorize strict execution.
    """
    parquet = Path(target_parquet)
    if parquet.suffix != ".parquet" or parquet.stem != evidence.canonical_symbol:
        raise ValueError("Daily pair evidence symbol does not match its Parquet target.")
    target = parquet.with_name(parquet.name + SIDECAR_SUFFIX)
    dates = evidence.observed_range
    payload = {
        "schema_version": SCHEMA_VERSION,
        "canonical_symbol": evidence.canonical_symbol,
        "timeframe": "D1",
        "generation": {
            "sha256": evidence.generation.sha256,
            "byte_length": evidence.generation.byte_length,
        },
        "source": {
            "id": evidence.source_id,
            "client_version": evidence.client_version,
            "scope": "update_adapter_only",
            "declared_price_basis": evidence.declared_price_basis,
        },
        "coverage": {
            "kind": "observed_range_only",
            "first_session": dates.first_session,
            "last_session": dates.last_session,
            "row_count": dates.row_count,
            "corporate_actions_complete": False,
        },
        "split_history": {
            "status": "Unverified",
            "reason": "UPSTREAM_SPLIT_COVERAGE_UNPROVEN",
        },
        "price_observation": {
            "open": "Unknown",
            "close": "Unknown",
        },
    }

    stage = None
    try:
        with tempfile.NamedTemporaryFile(
            mode="w", encoding="utf-8", newline="\n",
            prefix=f".{target.name}.", suffix=".tmp", dir=target.parent, delete=False,
        ) as stream:
            stage = Path(stream.name)
            json.dump(payload, stream, ensure_ascii=True, separators=(",", ":"))
            stream.write("\n")
        os.replace(stage, target)
    finally:
        if stage is not None:
            stage.unlink(missing_ok=True)
