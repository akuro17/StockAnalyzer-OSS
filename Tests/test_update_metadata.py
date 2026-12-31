"""Tests for Python symbol canonicalization, Verify-Before-Canonicalize, dynamic user-column preservation, and legacy dot migration."""

import datetime
import os
import sys
from pathlib import Path

import pandas as pd
import polars as pl
import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "StockAnalyzer.Python"))

import symbol_validator  # noqa: E402
import update_daily  # noqa: E402
import update_metadata  # noqa: E402


class _FakeMetadataProvider:
    def __init__(self, short_name="Toyota Motor", sector="Consumer Cyclical", roe=0.08):
        self.short_name = short_name
        self.sector = sector
        self.roe = roe
        self.asked = []

    def get_ticker_metadata(self, symbol):
        self.asked.append(symbol)
        return {
            "status": "ok",
            "shortName": self.short_name,
            "longName": self.short_name + " Corp",
            "sector": self.sector,
            "industry": "Auto Manufacturers",
            "country": "Japan",
            "currency": "JPY",
            "currentPrice": 2500.0,
            "lastClose": 2480.0,
            "returnOnEquity": self.roe,
            "quoteType": "EQUITY",
            "exchangeTimezoneName": "Asia/Tokyo",
        }


@pytest.mark.parametrize(
    "raw,expected_predicate,expected_normalized",
    [
        ("7203", True, "7203-T"),
        ("285A", True, "285A-T"),
        ("285a", False, "285A-T"),
        ("AAPL", False, "AAPL"),
        ("0000", True, "0000-T"),
        ("285A-T", False, "285A-T"),
        ("285A.T", False, "285A-T"),
        ("\uff17\uff12\uff10\uff13", False, "\uff17\uff12\uff10\uff13"),
        ("\u0662\u0668\u0665A", False, "\u0662\u0668\u0665A"),
        ("12A", False, "12A"),
        ("12345", False, "12345"),
    ],
)
def test_p2_japanese_code_parity_boundary_matrix(raw, expected_predicate, expected_normalized):
    assert symbol_validator.is_japanese_stock_code(raw) is expected_predicate
    assert symbol_validator.canonicalize_ticker(raw, auto_suffix_japanese_code=True) == expected_normalized


@pytest.mark.parametrize("unsafe", ["victim.", " victim. ", "CON.T", "CON", "../victim", "a*b"])
def test_verify_before_canonicalize_rejects_unsafe_stems_in_metadata_and_daily(tmp_path, monkeypatch, unsafe):
    meta_dir = tmp_path / "Metadata"
    daily_dir = tmp_path / "Daily"
    meta_dir.mkdir()
    daily_dir.mkdir()
    monkeypatch.setattr(update_daily, "DATA_ROOT", str(daily_dir))

    assert symbol_validator.validate_and_canonicalize_ticker(unsafe, auto_suffix_japanese_code=True) is None
    assert update_metadata.update_ticker_metadata(unsafe, metadata_root=str(meta_dir)) is False
    updated, _ = update_daily._update_ticker_impl(object(), unsafe)
    assert updated is False
    assert list(meta_dir.iterdir()) == []
    assert list(daily_dir.iterdir()) == []


def test_provider_managed_columns_matches_schema_ssot():
    assert set(update_metadata.PROVIDER_METADATA_SCHEMA.keys()) | {"metadata_version"} == update_metadata.PROVIDER_MANAGED_COLUMNS


def test_update_ticker_metadata_writes_canonical_stem_and_dynamically_preserves_user_columns_and_resets_version(tmp_path, monkeypatch):
    meta_dir = tmp_path / "Metadata"
    daily_dir = tmp_path / "Daily"
    meta_dir.mkdir()
    daily_dir.mkdir()

    # Seed legacy dotted metadata file with all-null tag (pl.Null dtype), strategy/notes/reminder, future custom column, and metadata_version=2
    legacy_path = meta_dir / "7203.T.meta.parquet"
    pl.DataFrame({
        "short_name": ["Old Name"],
        "return_on_equity": [8.0],
        "metadata_version": [2],
        "tag": pl.Series("tag", [None], dtype=pl.Null),
        "notes": ["legacy note"],
        "reminder": ["check dividend"],
        "long_price": [2400.0],
        "is_long": [True],
        "custom_rating": ["A+"],
    }).write_parquet(legacy_path)

    # Seed canonical daily file so 52-week high/low resolves
    pl.DataFrame({
        "date": [datetime.date(2026, 11, 20), datetime.date(2026, 11, 21)],
        "open": [2450.0, 2490.0],
        "high": [2600.0, 2550.0],
        "low": [2300.0, 2400.0],
        "close": [2500.0, 2520.0],
        "volume": [1000, 1200],
    }).write_parquet(daily_dir / "7203-T.parquet")

    fake_provider = _FakeMetadataProvider(short_name="Toyota Motor", sector="Consumer Cyclical", roe=0.08)
    monkeypatch.setattr(update_metadata, "StockDataProvider", lambda: fake_provider)

    assert update_metadata.update_ticker_metadata("7203.T", metadata_root=str(meta_dir)) is True

    canonical_path = meta_dir / "7203-T.meta.parquet"
    assert canonical_path.exists()
    assert not legacy_path.exists()
    assert fake_provider.asked == ["7203-T"]

    written = pl.read_parquet(canonical_path)
    assert written["short_name"][0] == "Toyota Motor"
    assert written["fifty_two_week_high"][0] == 2600.0
    assert written["fifty_two_week_low"][0] == 2300.0
    assert written.schema["tag"] == pl.String
    assert written["tag"][0] is None
    assert written["notes"][0] == "legacy note"
    assert written["reminder"][0] == "check dividend"
    assert written["long_price"][0] == 2400.0
    assert written["is_long"][0] is True
    assert written["custom_rating"][0] == "A+"
    # Critical: metadata_version=2 MUST NOT leak onto Python's Version-1 ratio output
    assert "metadata_version" not in written.columns
    assert written["return_on_equity"][0] == pytest.approx(0.08)


def test_update_ticker_metadata_preserves_legacy_dot_file_when_atomic_replace_fails(tmp_path, monkeypatch):
    meta_dir = tmp_path / "Metadata"
    meta_dir.mkdir()
    legacy_path = meta_dir / "7203.T.meta.parquet"
    pl.DataFrame({"short_name": ["Old"], "tag": ["keep"]}).write_parquet(legacy_path)

    monkeypatch.setattr(update_metadata, "StockDataProvider", lambda: _FakeMetadataProvider())
    monkeypatch.setattr(update_metadata.os, "replace", lambda src, dst: (_ for _ in ()).throw(PermissionError("locked")))

    with pytest.raises(PermissionError):
        update_metadata.update_ticker_metadata("7203.T", metadata_root=str(meta_dir))

    assert legacy_path.exists()
    assert not (meta_dir / "7203-T.meta.parquet").exists()
    assert not (meta_dir / "7203-T.meta.parquet.tmp").exists()


def test_update_ticker_metadata_canonicalizes_285a_lowercase(tmp_path, monkeypatch):
    meta_dir = tmp_path / "Metadata"
    meta_dir.mkdir()
    fake = _FakeMetadataProvider(short_name="Kioxia")
    monkeypatch.setattr(update_metadata, "StockDataProvider", lambda: fake)

    assert update_metadata.update_ticker_metadata(" 285a ", metadata_root=str(meta_dir)) is True
    assert (meta_dir / "285A-T.meta.parquet").exists()


def test_migrate_legacy_dots_dry_run_protect_existing_and_merge_conflicts(tmp_path):
    meta_dir = tmp_path / "Metadata"
    meta_dir.mkdir()

    # 1. Pure legacy file (no conflict)
    pl.DataFrame({"short_name": ["Sony"], "tag": pl.Series("tag", [None], dtype=pl.Null)}).write_parquet(meta_dir / "6758.T.meta.parquet")

    # 2. Conflict pair (legacy older market data, canonical newer reminder/notes)
    dot_7203 = meta_dir / "7203.T.meta.parquet"
    canon_7203 = meta_dir / "7203-T.meta.parquet"
    pl.DataFrame({
        "short_name": ["Toyota"],
        "sector": ["Consumer Cyclical"],
        "tag": ["nikkei225"],
        "notes": [None],
        "reminder": [None],
    }).write_parquet(dot_7203)
    pl.DataFrame({
        "short_name": ["Toyota"],
        "sector": ["Consumer Cyclical"],
        "tag": [None],
        "notes": ["test note"],
        "reminder": ["test reminder"],
    }).write_parquet(canon_7203)
    os.utime(dot_7203, (1_700_000_000, 1_700_000_000))
    os.utime(canon_7203, (1_700_000_100, 1_700_000_100))

    # Dry-run: zero filesystem mutations
    dry = update_metadata.migrate_legacy_dots(metadata_root=str(meta_dir), apply=False)
    assert dry["migrated"] == 1
    assert dry["skipped_protected"] == 1
    assert (meta_dir / "6758.T.meta.parquet").exists()
    assert not (meta_dir / "6758-T.meta.parquet").exists()

    # Apply with default protect-existing: migrates 6758.T -> 6758-T, leaves 7203 conflict untouched
    applied_safe = update_metadata.migrate_legacy_dots(metadata_root=str(meta_dir), apply=True)
    assert applied_safe["migrated"] == 1
    assert applied_safe["skipped_protected"] == 1
    assert (meta_dir / "6758-T.meta.parquet").exists()
    assert not (meta_dir / "6758.T.meta.parquet").exists()
    assert dot_7203.exists() and canon_7203.exists()

    # Apply with --exclude on 7203-T: still skipped
    excluded = update_metadata.migrate_legacy_dots(metadata_root=str(meta_dir), apply=True, merge_conflicts=True, exclude={"7203-T"})
    assert excluded["skipped_excluded"] == 1
    assert dot_7203.exists()

    # Apply with merge_conflicts=True: newer reminder/notes kept, missing tag rescued from older file
    merged = update_metadata.migrate_legacy_dots(metadata_root=str(meta_dir), apply=True, merge_conflicts=True)
    assert merged["merged"] == 1
    assert not dot_7203.exists()
    final_7203 = pl.read_parquet(canon_7203)
    assert final_7203["notes"][0] == "test note"
    assert final_7203["reminder"][0] == "test reminder"
    assert final_7203["tag"][0] == "nikkei225"


def test_update_ticker_metadata_aborts_when_existing_metadata_read_fails(tmp_path, monkeypatch):
    meta_dir = tmp_path / "Metadata"
    meta_dir.mkdir()
    legacy_dot = meta_dir / "7203.T.meta.parquet"
    corrupt_bytes = b"NOT_A_VALID_PARQUET_FILE"
    legacy_dot.write_bytes(corrupt_bytes)

    monkeypatch.setattr(update_metadata, "StockDataProvider", _FakeMetadataProvider)
    ok = update_metadata.update_ticker_metadata("7203.T", metadata_root=str(meta_dir))
    assert ok is False
    assert legacy_dot.exists()
    assert legacy_dot.read_bytes() == corrupt_bytes
    assert not (meta_dir / "7203-T.meta.parquet").exists()


def test_migrate_legacy_dots_ignores_non_dotted_lowercase_files(tmp_path):
    meta_dir = tmp_path / "Metadata"
    meta_dir.mkdir()
    non_dotted = meta_dir / "aapl.meta.parquet"
    pl.DataFrame({"short_name": ["Apple"], "tag": ["core"]}).write_parquet(non_dotted)
    before_bytes = non_dotted.read_bytes()
    dotted = meta_dir / "6758.T.meta.parquet"
    pl.DataFrame({"short_name": ["Sony"], "tag": ["watch"]}).write_parquet(dotted)

    res = update_metadata.migrate_legacy_dots(metadata_root=str(meta_dir), apply=True)
    assert res["migrated"] == 1
    assert res["merged"] == 0
    assert res["errors"] == 0
    assert non_dotted.exists()
    assert non_dotted.read_bytes() == before_bytes
    assert (meta_dir / "6758-T.meta.parquet").exists()


def test_update_daily_canonicalizes_symbol_and_updates_canonical_metadata(tmp_path, monkeypatch):
    daily_dir = tmp_path / "Daily"
    meta_dir = tmp_path / "Metadata"
    daily_dir.mkdir()
    meta_dir.mkdir()
    monkeypatch.setattr(update_daily, "DATA_ROOT", str(daily_dir))

    # Existing legacy metadata file
    pl.DataFrame({
        "short_name": ["Kioxia"],
        "fifty_two_week_high": [100.0],
        "fifty_two_week_low": [90.0],
    }).write_parquet(meta_dir / "285A.T.meta.parquet")

    class _FakeDailyProvider:
        def get_daily_data(self, symbol, start_ts=0, delay=None):
            assert symbol == "285A-T"
            return pd.DataFrame({
                "date": [pd.Timestamp("2026-11-20"), pd.Timestamp("2026-11-21")],
                "open": [1500.0, 1550.0],
                "high": [1650.0, 1700.0],
                "low": [1480.0, 1510.0],
                "close": [1600.0, 1680.0],
                "volume": [10000, 12000],
                "adj_close": [1600.0, 1680.0],
                "dividends": [0.0, 0.0],
                "stock_splits": [0.0, 0.0],
            })

    updated, invalid = update_daily._update_ticker_impl(_FakeDailyProvider(), " 285a ")
    assert updated is True
    assert invalid == 0
    assert (daily_dir / "285A-T.parquet").exists()
    assert (meta_dir / "285A-T.meta.parquet").exists()
    assert not (meta_dir / "285A.T.meta.parquet").exists()
    meta_df = pl.read_parquet(meta_dir / "285A-T.meta.parquet")
    assert meta_df["fifty_two_week_high"][0] == 1700.0
    assert meta_df["fifty_two_week_low"][0] == 1480.0


# ---- metadata_last_updated contract: a naive microsecond timestamp, the type the C# provider writes -------------------------------------------------------------

_LAST_UPDATED = "metadata_last_updated"


def _write_legacy_meta(path, dtype, short_name="Old"):
    """A stored file whose metadata_last_updated column is all null but not of the contract type (Int32 from the former schema, Null from a schema-less frame)."""
    pl.DataFrame({
        "short_name": [short_name],
        "tag": ["keep"],
        _LAST_UPDATED: pl.Series(_LAST_UPDATED, [None], dtype=dtype),
    }).write_parquet(path)


def test_metadata_last_updated_schema_is_the_naive_microsecond_timestamp():
    assert update_metadata.METADATA_LAST_UPDATED_DTYPE == pl.Datetime("us")
    assert update_metadata.PROVIDER_METADATA_SCHEMA[_LAST_UPDATED] == pl.Datetime("us")


def test_a_new_python_metadata_file_stores_a_microsecond_timestamp_without_utc_adjustment(tmp_path, monkeypatch):
    pq = pytest.importorskip("pyarrow.parquet")
    pa = pytest.importorskip("pyarrow")
    monkeypatch.setattr(update_metadata, "StockDataProvider", lambda: _FakeMetadataProvider())

    before = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)
    assert update_metadata.update_ticker_metadata("7203-T", metadata_root=str(tmp_path)) is True
    after = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)

    parquet_file = pq.ParquetFile(tmp_path / "7203-T.meta.parquet")
    assert parquet_file.schema_arrow.field(_LAST_UPDATED).type == pa.timestamp("us")  # no time zone: isAdjustedToUTC=false, as the C# files
    stored = pl.read_parquet(tmp_path / "7203-T.meta.parquet")[_LAST_UPDATED][0]
    assert isinstance(stored, datetime.datetime)
    assert stored.tzinfo is None
    assert before <= stored <= after


@pytest.mark.parametrize("old_dtype", [pl.Int32, pl.Null])
def test_update_ticker_metadata_rewrites_an_all_null_int32_or_null_column_as_the_timestamp_type(tmp_path, monkeypatch, old_dtype):
    meta_path = tmp_path / "7203-T.meta.parquet"
    _write_legacy_meta(meta_path, old_dtype)
    monkeypatch.setattr(update_metadata, "StockDataProvider", lambda: _FakeMetadataProvider())

    before = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)
    assert update_metadata.update_ticker_metadata("7203-T", metadata_root=str(tmp_path)) is True
    after = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)

    written = pl.read_parquet(meta_path)
    assert written.schema[_LAST_UPDATED] == pl.Datetime("us")
    stored = written[_LAST_UPDATED][0]
    assert isinstance(stored, datetime.datetime)
    assert stored.tzinfo is None
    assert before <= stored <= after
    assert written["tag"][0] == "keep"


@pytest.mark.parametrize("old_dtype", [pl.Int32, pl.Null])
def test_update_daily_52_week_rewrite_turns_an_all_null_int32_or_null_column_into_the_timestamp_type(tmp_path, monkeypatch, old_dtype):
    daily_dir = tmp_path / "Daily"
    meta_dir = tmp_path / "Metadata"
    daily_dir.mkdir()
    meta_dir.mkdir()
    monkeypatch.setattr(update_daily, "DATA_ROOT", str(daily_dir))
    _write_legacy_meta(meta_dir / "285A-T.meta.parquet", old_dtype, short_name="Kioxia")

    class _FakeDailyProvider:
        def get_daily_data(self, symbol, start_ts=0, delay=None):
            return pd.DataFrame({
                "date": [pd.Timestamp("2026-11-20"), pd.Timestamp("2026-11-21")],
                "open": [1500.0, 1550.0], "high": [1650.0, 1700.0], "low": [1480.0, 1510.0], "close": [1600.0, 1680.0], "volume": [10000, 12000],
                "adj_close": [1600.0, 1680.0], "dividends": [0.0, 0.0], "stock_splits": [0.0, 0.0],
            })

    updated, _ = update_daily._update_ticker_impl(_FakeDailyProvider(), "285A-T")

    assert updated is True
    meta_df = pl.read_parquet(meta_dir / "285A-T.meta.parquet")
    assert meta_df["fifty_two_week_high"][0] == 1700.0
    assert meta_df.schema[_LAST_UPDATED] == pl.Datetime("us")
    assert meta_df["short_name"][0] == "Kioxia"


@pytest.mark.parametrize("old_dtype", [pl.Int32, pl.Null])
def test_migrate_legacy_dots_writes_the_timestamp_type_for_a_moved_and_for_a_merged_file(tmp_path, old_dtype):
    _write_legacy_meta(tmp_path / "7203.T.meta.parquet", old_dtype, short_name="Moved")
    _write_legacy_meta(tmp_path / "6758.T.meta.parquet", old_dtype, short_name="Source")
    _write_legacy_meta(tmp_path / "6758-T.meta.parquet", pl.Int32, short_name="Target")

    summary = update_metadata.migrate_legacy_dots(str(tmp_path), apply=True, merge_conflicts=True)

    assert summary["errors"] == 0
    assert summary["migrated"] == 1
    assert summary["merged"] == 1
    assert pl.read_parquet(tmp_path / "7203-T.meta.parquet").schema[_LAST_UPDATED] == pl.Datetime("us")
    assert pl.read_parquet(tmp_path / "6758-T.meta.parquet").schema[_LAST_UPDATED] == pl.Datetime("us")


def test_normalize_metadata_last_updated_never_reinterprets_a_stored_value():
    stamped = pl.DataFrame({_LAST_UPDATED: pl.Series(_LAST_UPDATED, [datetime.datetime(2026, 11, 1, 12, 0, 0)], dtype=pl.Datetime("ms"))})
    numeric = pl.DataFrame({_LAST_UPDATED: pl.Series(_LAST_UPDATED, [5], dtype=pl.Int32)})
    absent = pl.DataFrame({"short_name": ["A"]})
    already = pl.DataFrame({_LAST_UPDATED: pl.Series(_LAST_UPDATED, [None], dtype=pl.Datetime("us"))})

    assert update_metadata.normalize_metadata_last_updated(stamped).schema[_LAST_UPDATED] == pl.Datetime("ms")
    assert update_metadata.normalize_metadata_last_updated(numeric).schema[_LAST_UPDATED] == pl.Int32
    assert update_metadata.normalize_metadata_last_updated(numeric)[_LAST_UPDATED][0] == 5
    assert update_metadata.normalize_metadata_last_updated(absent).columns == ["short_name"]
    assert update_metadata.normalize_metadata_last_updated(already).schema[_LAST_UPDATED] == pl.Datetime("us")


def test_unknown_metadata_version_blocks_write_and_preserves_bytes(tmp_path, monkeypatch):
    meta_dir = tmp_path / "Metadata"
    meta_dir.mkdir()
    target = meta_dir / "7203-T.meta.parquet"
    pl.DataFrame({
        "short_name": ["Future Schema"],
        "metadata_version": [3],
        "tag": ["keep"],
    }).write_parquet(target)
    before_bytes = target.read_bytes()

    monkeypatch.setattr(update_metadata, "StockDataProvider", lambda: _FakeMetadataProvider())
    ok = update_metadata.update_ticker_metadata("7203-T", metadata_root=str(meta_dir))
    assert ok is False
    assert target.read_bytes() == before_bytes
    assert not (meta_dir / "7203-T.meta.parquet.tmp").exists()
