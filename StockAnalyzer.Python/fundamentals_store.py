"""Point-in-time fundamentals Parquet store, item schema SSoT loader, and OS writer lock."""

from __future__ import annotations

from contextlib import contextmanager
from dataclasses import dataclass
import datetime
from decimal import Decimal
import json
import os
from pathlib import Path
import sys
from typing import Iterator, Sequence

import pyarrow as pa
import pyarrow.parquet as pq

_SCRIPT_DIR = str(Path(__file__).resolve().parent)
if _SCRIPT_DIR not in sys.path:
    sys.path.insert(0, _SCRIPT_DIR)

from symbol_validator import validate_and_canonicalize_ticker  # noqa: E402

if os.name == "nt":
    import msvcrt
else:
    import fcntl

DEFAULT_DATA_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "Data"))
ITEMS_CONFIG_PATH = Path(__file__).resolve().with_name("fundamentals_items.json")

FUNDAMENTALS_FOLDER = "Fundamentals"
REPORTS_FOLDER = "_reports"
STATE_FOLDER = "_state"
LOCK_FILE_NAME = ".writer.lock"
PIPELINE_LOCK_FILE_NAME = ".pipeline.lock"
FACTS_SUFFIX = ".facts.parquet"

SCHEMA_VERSION = 1
DECIMAL_PRECISION = 28
DECIMAL_SCALE = 4
DECIMAL_QUANTIZER = Decimal("0.0001")
MAX_DECIMAL_VALUE = Decimal("999999999999999999999999.9999")

VALID_KINDS = frozenset({"instant", "duration"})
VALID_UNIT_KINDS = frozenset({"money", "shares", "perShare"})
VALID_CONSOLIDATIONS = frozenset({"Consolidated", "NonConsolidated", "Entity"})
VALID_STANDARDS = frozenset({"JGAAP", "IFRS", "USGAAP"})
VALID_SOURCES = frozenset({"EDINET", "EDGAR"})
ENTITY_ITEMS = frozenset({"SharesIssued", "TreasuryShares"})
ISO_4217_CURRENCIES = frozenset(
    {
        "AED", "AFN", "ALL", "AMD", "ANG", "AOA", "ARS", "AUD", "AWG", "AZN",
        "BAM", "BBD", "BDT", "BGN", "BHD", "BIF", "BMD", "BND", "BOB", "BOV",
        "BRL", "BSD", "BTN", "BWP", "BYN", "BZD", "CAD", "CDF", "CHE", "CHF",
        "CHW", "CLF", "CLP", "CNY", "COP", "COU", "CRC", "CUP", "CVE", "CZK",
        "DJF", "DKK", "DOP", "DZD", "EGP", "ERN", "ETB", "EUR", "FJD", "FKP",
        "GBP", "GEL", "GHS", "GIP", "GMD", "GNF", "GTQ", "GYD", "HKD", "HNL",
        "HTG", "HUF", "IDR", "ILS", "INR", "IQD", "IRR", "ISK", "JMD", "JOD",
        "JPY", "KES", "KGS", "KHR", "KMF", "KPW", "KRW", "KWD", "KYD", "KZT",
        "LAK", "LBP", "LKR", "LRD", "LSL", "LYD", "MAD", "MDL", "MGA", "MKD",
        "MMK", "MNT", "MOP", "MRU", "MUR", "MVR", "MWK", "MXN", "MXV", "MYR",
        "MZN", "NAD", "NGN", "NIO", "NOK", "NPR", "NZD", "OMR", "PAB", "PEN",
        "PGK", "PHP", "PKR", "PLN", "PYG", "QAR", "RON", "RSD", "RUB", "RWF",
        "SAR", "SBD", "SCR", "SDG", "SEK", "SGD", "SHP", "SLE", "SOS", "SRD",
        "SSP", "STN", "SVC", "SYP", "SZL", "THB", "TJS", "TMT", "TND", "TOP",
        "TRY", "TTD", "TWD", "TZS", "UAH", "UGX", "USD", "USN", "UYI", "UYU",
        "UYW", "UZS", "VED", "VES", "VND", "VUV", "WST", "XAF", "XCD", "XCG",
        "XDR", "XOF", "XPF", "YER", "ZAR", "ZMW", "ZWG", "ZWL",
    }
)

FACTS_SCHEMA = pa.schema(
    [
        pa.field("schema_version", pa.int32(), nullable=False),
        pa.field("mapping_version", pa.int32(), nullable=False),
        pa.field("symbol", pa.string(), nullable=False),
        pa.field("item", pa.string(), nullable=False),
        pa.field("period_start", pa.date32(), nullable=True),
        pa.field("period_end", pa.date32(), nullable=False),
        pa.field("split_basis_date", pa.date32(), nullable=False),
        pa.field("value", pa.decimal128(DECIMAL_PRECISION, DECIMAL_SCALE), nullable=False),
        pa.field("unit", pa.string(), nullable=False),
        pa.field("consolidation", pa.string(), nullable=False),
        pa.field("standard", pa.string(), nullable=False),
        pa.field("source", pa.string(), nullable=False),
        pa.field("doc_id", pa.string(), nullable=False),
        pa.field("form", pa.string(), nullable=False),
        pa.field("element", pa.string(), nullable=False),
        pa.field("filed_date", pa.date32(), nullable=False),
        pa.field("ingested_at", pa.timestamp("us", tz=None), nullable=False),
    ]
)

_NON_NULLABLE_COLUMNS = tuple(f.name for f in FACTS_SCHEMA if not f.nullable)


class WriterLockError(RuntimeError):
    """Raised when the store writer lock is currently held by another process."""


class StoreReadError(RuntimeError):
    """Raised when an existing symbol facts Parquet file cannot be safely read."""


@dataclass(frozen=True)
class ItemDefinition:
    """Canonical fundamental item definition loaded from fundamentals_items.json."""

    key: str
    kind: str
    unit_kind: str
    non_negative: bool
    outflow_positive: bool


@dataclass(frozen=True)
class FactRecord:
    """One normalized row in {symbol}.facts.parquet."""

    schema_version: int
    mapping_version: int
    symbol: str
    item: str
    period_start: datetime.date | None
    period_end: datetime.date
    split_basis_date: datetime.date
    value: Decimal
    unit: str
    consolidation: str
    standard: str
    source: str
    doc_id: str
    form: str
    element: str
    filed_date: datetime.date
    ingested_at: datetime.datetime

    @property
    def row_key(self) -> tuple[str, datetime.date, str, str, int]:
        return (
            self.item,
            self.period_end,
            self.consolidation,
            self.doc_id,
            self.mapping_version,
        )

    @property
    def content_signature(self) -> tuple:
        return (
            self.schema_version,
            self.symbol,
            self.period_start,
            self.split_basis_date,
            self.value.quantize(DECIMAL_QUANTIZER),
            self.unit,
            self.standard,
            self.source,
            self.form,
            self.element,
            self.filed_date,
        )

    def sort_key(self) -> tuple:
        return (
            self.period_end,
            self.item,
            self.consolidation,
            self.filed_date,
            self.doc_id,
            self.mapping_version,
        )


def load_item_definitions(items_path: Path | str = ITEMS_CONFIG_PATH) -> dict[str, ItemDefinition]:
    """Load canonical item definitions from JSON into a key-indexed mapping."""
    path = Path(items_path)
    with path.open("r", encoding="utf-8") as handle:
        payload = json.load(handle)

    if isinstance(payload, dict):
        raw_items = payload.get("items")
    elif isinstance(payload, list):
        raw_items = payload
    else:
        raise ValueError(f"Invalid fundamentals_items schema in {path}")

    if not isinstance(raw_items, list) or not raw_items:
        raise ValueError(f"Empty or missing items list in {path}")

    items: dict[str, ItemDefinition] = {}
    for entry in raw_items:
        if not isinstance(entry, dict):
            raise ValueError(f"Item entry must be an object in {path}")
        key = entry.get("key")
        kind = entry.get("kind")
        unit_kind = entry.get("unitKind")
        non_negative = entry.get("nonNegative")
        outflow_positive = entry.get("outflowPositive")

        if not isinstance(key, str) or not key:
            raise ValueError(f"Invalid item key in {path}: {key!r}")
        if key in items:
            raise ValueError(f"Duplicate item key in {path}: {key!r}")
        if kind not in VALID_KINDS:
            raise ValueError(f"Invalid kind for {key}: {kind!r}")
        if unit_kind not in VALID_UNIT_KINDS:
            raise ValueError(f"Invalid unitKind for {key}: {unit_kind!r}")
        if not isinstance(non_negative, bool) or not isinstance(outflow_positive, bool):
            raise ValueError(f"nonNegative and outflowPositive must be booleans for {key}")
        if outflow_positive and not non_negative:
            raise ValueError(f"Item {key} has outflowPositive=true without nonNegative=true")

        items[key] = ItemDefinition(
            key=key,
            kind=kind,
            unit_kind=unit_kind,
            non_negative=non_negative,
            outflow_positive=outflow_positive,
        )
    return items


def get_store_dir(data_root: str | Path = DEFAULT_DATA_ROOT) -> Path:
    """Return the Fundamentals store root directory under data_root."""
    return Path(data_root).resolve() / FUNDAMENTALS_FOLDER


def get_reports_dir(data_root: str | Path = DEFAULT_DATA_ROOT) -> Path:
    """Return the Fundamentals _reports directory under data_root."""
    return get_store_dir(data_root) / REPORTS_FOLDER


def get_state_dir(data_root: str | Path = DEFAULT_DATA_ROOT) -> Path:
    """Return the Fundamentals _state directory under data_root."""
    return get_store_dir(data_root) / STATE_FOLDER


def resolve_symbol_facts_path(store_dir: str | Path, symbol: str) -> Path:
    """Validate canonical symbol and return its {canonicalSymbol}.facts.parquet path."""
    canonical = validate_and_canonicalize_ticker(symbol, auto_suffix_japanese_code=True)
    if canonical is None or canonical != symbol:
        raise ValueError(f"Symbol is not canonical: {symbol!r}")
    return Path(store_dir) / f"{canonical}{FACTS_SUFFIX}"


@contextmanager
def _acquire_exclusive_lock(lock_dir: str | Path, lock_file_name: str, label: str) -> Iterator[Path]:
    """Acquire an exclusive non-blocking OS lock; never lock-by-existence."""
    dir_path = Path(lock_dir)
    dir_path.mkdir(parents=True, exist_ok=True)
    lock_path = dir_path / lock_file_name
    flags = os.O_CREAT | os.O_RDWR
    fd = os.open(lock_path, flags, 0o666)
    locked = False
    try:
        if os.name == "nt":
            os.lseek(fd, 0, os.SEEK_SET)
            try:
                msvcrt.locking(fd, msvcrt.LK_NBLCK, 1)
            except OSError as exc:
                raise WriterLockError(f"{label} lock is held at {lock_path}") from exc
        else:
            try:
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except OSError as exc:
                raise WriterLockError(f"{label} lock is held at {lock_path}") from exc
        locked = True
        yield lock_path
    finally:
        if locked:
            try:
                if os.name == "nt":
                    os.lseek(fd, 0, os.SEEK_SET)
                    msvcrt.locking(fd, msvcrt.LK_UNLCK, 1)
                else:
                    fcntl.flock(fd, fcntl.LOCK_UN)
            except OSError:
                pass
        try:
            os.close(fd)
        except OSError:
            pass


@contextmanager
def acquire_writer_lock(store_dir: str | Path) -> Iterator[Path]:
    """Acquire an exclusive non-blocking OS lock on .writer.lock; never lock-by-existence."""
    with _acquire_exclusive_lock(store_dir, LOCK_FILE_NAME, "Writer") as lock_path:
        yield lock_path


@contextmanager
def acquire_pipeline_lock(state_dir: str | Path) -> Iterator[Path]:
    """Acquire an exclusive non-blocking OS lock on .pipeline.lock (outer lock above .writer.lock)."""
    with _acquire_exclusive_lock(state_dir, PIPELINE_LOCK_FILE_NAME, "Pipeline") as lock_path:
        yield lock_path


def read_symbol_facts(parquet_path: str | Path) -> list[FactRecord]:
    """Read an existing symbol facts Parquet file, raising StoreReadError on corruption or schema mismatch."""
    path = Path(parquet_path)
    if not path.exists():
        return []
    try:
        table = pq.read_table(path)
    except Exception as exc:
        raise StoreReadError(f"Failed to read {path}: {exc}") from exc

    if table.schema.names != FACTS_SCHEMA.names:
        raise StoreReadError(
            f"Schema column mismatch in {path}: expected {FACTS_SCHEMA.names}, got {table.schema.names}"
        )
    for idx, expected_field in enumerate(FACTS_SCHEMA):
        actual_field = table.schema.field(idx)
        if actual_field.type != expected_field.type:
            raise StoreReadError(
                f"Schema type mismatch for column {expected_field.name!r} in {path}: "
                f"expected {expected_field.type}, got {actual_field.type}"
            )
    for col_name in _NON_NULLABLE_COLUMNS:
        if table.column(col_name).null_count > 0:
            raise StoreReadError(f"Unexpected null values in non-nullable column {col_name!r} of {path}")

    cols = table.to_pydict()
    row_count = table.num_rows
    records: list[FactRecord] = []
    for i in range(row_count):
        val = cols["value"][i]
        if not isinstance(val, Decimal):
            val = Decimal(str(val))
        records.append(
            FactRecord(
                schema_version=int(cols["schema_version"][i]),
                mapping_version=int(cols["mapping_version"][i]),
                symbol=cols["symbol"][i],
                item=cols["item"][i],
                period_start=cols["period_start"][i],
                period_end=cols["period_end"][i],
                split_basis_date=cols["split_basis_date"][i],
                value=val.quantize(DECIMAL_QUANTIZER),
                unit=cols["unit"][i],
                consolidation=cols["consolidation"][i],
                standard=cols["standard"][i],
                source=cols["source"][i],
                doc_id=cols["doc_id"][i],
                form=cols["form"][i],
                element=cols["element"][i],
                filed_date=cols["filed_date"][i],
                ingested_at=cols["ingested_at"][i],
            )
        )
    return records


def records_to_arrow_table(records: Sequence[FactRecord]) -> pa.Table:
    """Convert FactRecord sequence to a PyArrow Table matching FACTS_SCHEMA."""
    ordered = sorted(records, key=lambda r: r.sort_key())
    data = {
        "schema_version": pa.array([r.schema_version for r in ordered], type=pa.int32()),
        "mapping_version": pa.array([r.mapping_version for r in ordered], type=pa.int32()),
        "symbol": pa.array([r.symbol for r in ordered], type=pa.string()),
        "item": pa.array([r.item for r in ordered], type=pa.string()),
        "period_start": pa.array([r.period_start for r in ordered], type=pa.date32()),
        "period_end": pa.array([r.period_end for r in ordered], type=pa.date32()),
        "split_basis_date": pa.array([r.split_basis_date for r in ordered], type=pa.date32()),
        "value": pa.array(
            [r.value.quantize(DECIMAL_QUANTIZER) for r in ordered],
            type=pa.decimal128(DECIMAL_PRECISION, DECIMAL_SCALE),
        ),
        "unit": pa.array([r.unit for r in ordered], type=pa.string()),
        "consolidation": pa.array([r.consolidation for r in ordered], type=pa.string()),
        "standard": pa.array([r.standard for r in ordered], type=pa.string()),
        "source": pa.array([r.source for r in ordered], type=pa.string()),
        "doc_id": pa.array([r.doc_id for r in ordered], type=pa.string()),
        "form": pa.array([r.form for r in ordered], type=pa.string()),
        "element": pa.array([r.element for r in ordered], type=pa.string()),
        "filed_date": pa.array([r.filed_date for r in ordered], type=pa.date32()),
        "ingested_at": pa.array([r.ingested_at for r in ordered], type=pa.timestamp("us", tz=None)),
    }
    return pa.Table.from_pydict(data, schema=FACTS_SCHEMA)


def write_symbol_facts_atomic(parquet_path: str | Path, records: Sequence[FactRecord]) -> None:
    """Atomically write all FactRecord rows to parquet_path via .tmp + os.replace."""
    target = Path(parquet_path)
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = target.with_name(f"{target.name}.tmp")
    table = records_to_arrow_table(records)
    try:
        pq.write_table(table, tmp_path)
        os.replace(tmp_path, target)
    finally:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass


def atomic_write_json(target_path: str | Path, payload: dict) -> None:
    """Atomically write UTF-8 JSON report via .tmp + os.replace."""
    target = Path(target_path)
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = target.with_name(f"{target.name}.tmp")
    try:
        with tmp_path.open("w", encoding="utf-8", newline="\n") as handle:
            json.dump(payload, handle, ensure_ascii=False, indent=2)
            handle.write("\n")
        os.replace(tmp_path, target)
    finally:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass
