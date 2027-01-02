"""L10-01 synthetic vendor-admission boundaries; no vendor or production storage."""
import datetime as dt
import json
import sys
from pathlib import Path
from unittest.mock import Mock
import pandas as pd
import polars as pl
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "StockAnalyzer.Python"))
import update_daily as daily
import sync_outcome as outcome
import top7_vendor_audit as audit
from test_update_daily_ohlc_check import _provider_frame, _storage_frame
from test_split_resync import _provider_rows, OLD, SPLIT_DAY, FULL_NEW_SCALE, ScriptedProvider

LEGACY_VENDOR_GET_DAILY = daily.TypedVendorProvider.get_daily_data
D = dt.date
GOOD = (D(2026, 1, 3), 10, 12, 8, 11, 0)

@pytest.fixture(autouse=True)
def no_vendor(monkeypatch):
    # Each fixture represents a separate synthetic worker; never reuse its lifetime latch.
    import data_provider as provider_module
    from yahoo_cooldown import YahooCooldown
    monkeypatch.setattr(provider_module, "WORKER_YAHOO_COOLDOWN", YahooCooldown())
    monkeypatch.setattr(daily.StockDataProvider, "get_daily_data", Mock(side_effect=AssertionError("Vendor access forbidden")))
    monkeypatch.setattr(daily, "update_ticker_metadata", Mock(side_effect=AssertionError("Real metadata access forbidden")))

@pytest.fixture
def root(tmp_path, monkeypatch):
    root = tmp_path / "Daily"
    root.mkdir()
    monkeypatch.setattr(daily, "DATA_ROOT", str(root))
    return root


def snapshot(root):
    return {p.relative_to(root).as_posix(): p.read_bytes() for p in root.rglob("*") if p.is_file()}


def seed(root, symbol="AAA", rows=None):
    rows = rows or [(D(2026, 1, 1), 10, 12, 8, 11, 100), (D(2026, 1, 2), 11, 13, 10, 12, 100)]
    _storage_frame(rows).write_parquet(root / f"{symbol}.parquet")
    for folder, extension in (("Metadata", ".meta.parquet"), ("Weekly", ".parquet"), ("Monthly", ".parquet")):
        directory = root.parent / folder
        directory.mkdir(exist_ok=True)
        (directory / f"{symbol}{extension}").write_bytes(b"unchanged synthetic artifact")
    (root / f"{symbol}.pair-basis.json").write_bytes(b"synthetic evidence")


@pytest.mark.parametrize("symbol,values,accepted", [
    ("AAA", (0, 0, 0, 0, 0), False), ("AAA", (-2, -1, -3, -2, 0), False),
    ("EURUSD=X", (-2, -1, -3, -2, 0), False), ("CL=F", (-2, -1, -3, -2, 0), True),
    ("cl=f", (0, 0, 0, 0, 0), True), ("CL=F", (-2, -4, -3, -2, 0), False),
    ("CL=F", (-2, -1, -3, -2, -1), False), ("CL=F", (10, float("inf"), 8, 11, 0), False),
    ("A-=F", (-2, -1, -3, -2, 0), False), ("ＣＬ=F", (-2, -1, -3, -2, 0), False),
    ("AAA", (10, 12, 8, 11, 0), True), ("AAA", (10, 12, 8, 11, -1), False),
])
def test_vendor_symbol_rules_normalized(root, symbol, values, accepted):
    provider = ScriptedProvider(_provider_frame([(D(2026, 1, 3), *values)]))
    metadata = Mock()
    if accepted:
        assert daily._update_ticker_impl(provider, symbol, before_publish=metadata)[0]
        metadata.assert_called_once()
    else:
        before = snapshot(root.parent)
        with pytest.raises(daily.InvalidVendorDataError):
            daily._update_ticker_impl(provider, symbol, before_publish=metadata)
        assert snapshot(root.parent) == before
        metadata.assert_not_called()
    assert len(provider.start_ts) == 1


@pytest.mark.parametrize("mode", ["incremental", "force", "full"])
def test_rejection_has_zero_active_effects_even_with_trim_and_forced_metadata(root, mode):
    seed(root)
    before = snapshot(root.parent)
    provider = ScriptedProvider(_provider_frame([(D(2026, 1, 3), 10, 12, 8, 13, 100), GOOD]))
    metadata = Mock()
    with pytest.raises(daily.InvalidVendorDataError) as error:
        daily._update_ticker_impl(provider, "AAA", trim_latest_bars=1, before_publish=metadata,
                                 force_period=mode == "force", full_history=mode == "full")
    assert error.value.invalid_count == 1
    assert snapshot(root.parent) == before
    metadata.assert_not_called()
    assert len(provider.start_ts) == 1


@pytest.mark.parametrize("bad", ["missing_column", "bad_conversion", "empty_partial_schema", "infinite_close"])
def test_malformed_normalized_candidates_are_not_no_update(root, bad):
    seed(root)
    frame = _provider_frame([GOOD])
    if bad == "missing_column": frame = frame.drop(columns=["high"])
    if bad == "bad_conversion": frame["open"] = "not a price"
    if bad == "empty_partial_schema": frame = pd.DataFrame({"date": []})
    if bad == "infinite_close": frame["close"] = float("inf")
    before = snapshot(root.parent)
    with pytest.raises(daily.InvalidVendorDataError):
        daily._update_ticker_impl(ScriptedProvider(frame), "AAA", trim_latest_bars=1)
    assert before == snapshot(root.parent)


def test_normalization_keeps_existing_null_fill_and_drops_null_date_close(root):
    frame = _provider_frame([GOOD, GOOD, GOOD])
    frame.loc[0, ["open", "high", "low", "volume"]] = None
    frame.loc[1, "close"] = None
    frame.loc[2, "date"] = None
    assert daily._update_ticker_impl(ScriptedProvider(frame), "AAA")[0]
    stored = pl.read_parquet(root / "AAA.parquet")
    assert stored.height == 1
    assert [stored[c][0] for c in ("open", "high", "low", "close", "volume")] == [11, 11, 11, 11, 0]


HIGH_BELOW_CLOSE = (10, 11, 9, 12, 1)
NEGATIVE_VOLUME = (10, 11, 9, 10, -1)


@pytest.mark.parametrize("count", [0, 1, 5, 6, 7])
def test_admission_reasons_cover_all_rows_but_detail_warnings_stop_at_five(count, caplog):
    rows = [(D(2026, 1, day), *(HIGH_BELOW_CLOSE if day <= 5 else NEGATIVE_VOLUME))
            for day in range(1, count + 1)]
    # Keep the Date schema for the empty candidate, and reverse only the nonempty input.
    frame = _storage_frame(rows[::-1]) if rows else _storage_frame([GOOD]).clear()
    if not count:
        assert daily.admit_vendor_frame("AAA", frame) is None
        assert caplog.messages == []
        return
    with pytest.raises(daily.InvalidVendorDataError) as error:
        daily.admit_vendor_frame("AAA", frame)
    assert error.value.invalid_count == count
    assert error.value.reasons == (["HighBelowClose", "NegativeVolume"] if count > 5 else ["HighBelowClose"])
    expected = [f"AAA: invalid vendor bar {date} (Close 12 > High 11); candidate refused"
                for date, *_ in rows[:5]]
    if count > 5:
        expected.append(f"AAA: {count - 5} more invalid bar(s) omitted (total {count}); candidate refused")
    assert caplog.messages == expected


@pytest.mark.parametrize("earlier", [0, 4])
@pytest.mark.parametrize("volume_first", [False, True])
def test_admission_equal_date_rows_keep_source_order(earlier, volume_first, caplog):
    tied = (NEGATIVE_VOLUME, HIGH_BELOW_CLOSE) if volume_first else (HIGH_BELOW_CLOSE, NEGATIVE_VOLUME)
    rows = [(D(2026, 1, 5), *bar) for bar in tied]
    rows += [(D(2026, 1, day), *HIGH_BELOW_CLOSE) for day in range(earlier, 0, -1)]
    with pytest.raises(daily.InvalidVendorDataError) as error:
        daily.admit_vendor_frame("AAA", _storage_frame(rows))
    assert error.value.invalid_count == earlier + 2
    assert error.value.reasons == (["NegativeVolume", "HighBelowClose"] if volume_first and not earlier
                                   else ["HighBelowClose", "NegativeVolume"])
    text = "Volume -1 < 0" if volume_first else "Close 12 > High 11"
    assert caplog.messages[earlier] == f"AAA: invalid vendor bar 2026-01-05 ({text}); candidate refused"
    if earlier:
        assert len(caplog.messages) == 6
        assert caplog.messages[-1] == "AAA: 1 more invalid bar(s) omitted (total 6); candidate refused"


def test_admission_multiple_new_codes_on_one_row_count_once():
    rows = [(D(2026, 1, 1), 10, 11, 9, 12, -1)]
    with pytest.raises(daily.InvalidVendorDataError) as error:
        daily.admit_vendor_frame("AAA", _storage_frame(rows))
    assert error.value.invalid_count == 1
    assert error.value.reasons == ["HighBelowClose", "NegativeVolume"]


@pytest.mark.parametrize("count", [0, 2])
def test_admission_malformed_columns_keep_candidate_count(count):
    frame = _storage_frame([GOOD] * count).drop("open")
    with pytest.raises(daily.InvalidVendorDataError) as error:
        daily.admit_vendor_frame("AAA", frame)
    assert error.value.invalid_count == max(1, count)
    assert error.value.reasons == ["MalformedColumns"]


@pytest.mark.parametrize("symbol", ["AAA", "CL=F"])
@pytest.mark.parametrize("price", [float("nan"), float("inf"), float("-inf"), None])
def test_nonrepresentable_normalized_prices_never_exempt(root, symbol, price):
    frame = _storage_frame([GOOD]).with_columns(pl.lit(price).cast(pl.Float32).alias("high"))
    with pytest.raises(daily.InvalidVendorDataError) as error:
        daily.admit_vendor_frame(symbol, frame)
    assert error.value.reasons == ["NonFiniteOrMissing"]


@pytest.mark.parametrize("count,expected", [(1, [D(2026, 1, 1)]), (2, []), (5, [])])
def test_trim_only_publishes_same_cutoff_after_admission(root, count, expected):
    seed(root)
    before = (root / "AAA.parquet").read_bytes()
    metadata = Mock()
    metadata.side_effect = lambda: None if (root / "AAA.parquet").read_bytes() == before else pytest.fail("pre-admission trim")
    provider = ScriptedProvider(pd.DataFrame())
    assert daily._update_ticker_impl(provider, "AAA", trim_latest_bars=count, before_publish=metadata) == (True, 0)
    assert pl.read_parquet(root / "AAA.parquet")["date"].to_list() == expected
    metadata.assert_called_once()


def test_duplicate_newest_dates_use_cutoff_not_unique_count(root):
    row = (D(2026, 1, 1), 10, 12, 8, 11, 100)
    seed(root, rows=[row, GOOD, GOOD])
    assert daily._update_ticker_impl(ScriptedProvider(pd.DataFrame()), "AAA", trim_latest_bars=1)[0]
    assert pl.read_parquet(root / "AAA.parquet")["date"].to_list() == [D(2026, 1, 1)]


def test_trim_no_canonical_file_does_not_trim_legacy_alias(root):
    seed(root, "^AAA")
    before = snapshot(root.parent)
    assert daily._update_ticker_impl(ScriptedProvider(pd.DataFrame()), "AAA", trim_latest_bars=1) == (False, 0)
    assert snapshot(root.parent) == before


def test_no_data_existing_metadata_request_is_distinct_and_initial_fails(root):
    seed(root)
    metadata = Mock()
    assert daily._update_ticker_impl(ScriptedProvider(pd.DataFrame()), "AAA", before_publish=metadata) == (False, 0)
    metadata.assert_called_once()
    with pytest.raises(ValueError): daily._update_ticker_impl(ScriptedProvider(pd.DataFrame()), "NEW")
    assert not (root / "NEW.parquet").exists()


def test_split_replacement_invalid_rejects_before_metadata(root):
    from test_split_resync import _frame
    _frame(OLD).write_parquet(root / "AAA.parquet")
    full = _provider_rows(FULL_NEW_SCALE)
    full.loc[1, "high"] = -1
    provider = ScriptedProvider(_provider_rows(SPLIT_DAY), full)
    metadata = Mock()
    before = snapshot(root.parent)
    with pytest.raises(daily.InvalidVendorDataError): daily._update_ticker_impl(provider, "AAA", before_publish=metadata)
    assert snapshot(root.parent) == before
    metadata.assert_not_called()
    assert len(provider.start_ts) == 2


def test_split_final_readback_invalid_refuses_before_metadata(root, monkeypatch):
    from test_split_resync import _frame
    _frame(OLD).write_parquet(root / "AAA.parquet")
    original = daily.validate_resync_file
    def corrupt_stage(path, dates, symbol=None):
        frame = pl.read_parquet(path).with_columns(pl.lit(-1).cast(pl.Int64).alias("volume"))
        frame.write_parquet(path)
        return original(path, dates, symbol)
    monkeypatch.setattr(daily, "validate_resync_file", corrupt_stage)
    before = snapshot(root.parent)
    metadata = Mock()
    with pytest.raises(daily.InvalidVendorDataError):
        daily._update_ticker_impl(ScriptedProvider(_provider_rows(SPLIT_DAY), _provider_rows(FULL_NEW_SCALE)), "AAA", before_publish=metadata)
    assert snapshot(root.parent) == before
    metadata.assert_not_called()


def test_candidate_is_prepared_once_before_metadata_and_publication(root):
    seed(root)
    before = (root / "AAA.parquet").read_bytes()
    provider = ScriptedProvider(_provider_frame([GOOD]))
    def metadata():
        assert len(provider.start_ts) == 1
        assert (root / "AAA.parquet").read_bytes() == before
    assert daily._update_ticker_impl(provider, "AAA", trim_latest_bars=1, before_publish=metadata)[0]
    assert len(provider.start_ts) == 1
    assert pl.read_parquet(root / "AAA.parquet")["date"].to_list() == [D(2026, 1, 1), D(2026, 1, 3)]


def test_shared_admission_fixture():
    fixture = json.loads((Path(daily.__file__).parent / "candle_invariant_contract.json").read_text(encoding="utf-8"))
    for case in fixture["vendor_cases"]:
        frame = _storage_frame([(D.fromisoformat(case["date"]), *(case[c] for c in ("open", "high", "low", "close", "volume")))])
        codes = [code for code, _ in daily.vendor_bar_violations(case["symbol"], frame.row(0, named=True))]
        assert codes == case["expected_vendor_codes"], case["name"]


def test_cli_mixed_results_are_terminal_partial_failure(root, tmp_path, monkeypatch):
    seed(root, "OLD")
    responses = {"AAA": _provider_frame([GOOD]), "BBB": _provider_frame([GOOD]),
                 "BAD": _provider_frame([(D(2026, 1, 3), 10, 12, 8, 13, 100)]), "OLD": pd.DataFrame()}
    provider = Mock()
    provider.get_daily_data.side_effect = lambda symbol, **kw: responses[symbol]
    monkeypatch.setattr(daily, "StockDataProvider", lambda: provider)
    path = tmp_path / "terminal.json"
    monkeypatch.setattr(sys, "argv", ["update_daily", "--ticker", "AAA,AAA,BAD,OLD,BBB", "--result-path", str(path), "--invocation-id", "test"])
    with pytest.raises(SystemExit) as exit_: daily.main()
    assert exit_.value.code == 1
    result = outcome.read_report(path, "test", ["AAA", "BAD", "OLD", "BBB"], 1)
    assert [r["status"] for r in result["results"]] == ["Published", "RejectedInvalidVendorData", "NoUpdate", "Published"]
    assert provider.get_daily_data.call_count == 4
    assert not (root / "BAD.parquet").exists()


def test_cli_unclassified_failure_writes_no_terminal_even_after_publish(root, tmp_path, monkeypatch):
    provider = Mock()
    provider.get_daily_data.side_effect = [_provider_frame([GOOD]), RuntimeError("synthetic transport")]
    monkeypatch.setattr(daily, "StockDataProvider", lambda: provider)
    path = tmp_path / "terminal.json"
    monkeypatch.setattr(sys, "argv", ["update_daily", "--ticker", "AAA,BBB", "--result-path", str(path), "--invocation-id", "test"])
    with pytest.raises(SystemExit): daily.main()
    assert (root / "AAA.parquet").exists()
    assert not path.exists()

@pytest.mark.parametrize("rejected", [False, True])
def test_actual_daily_cli_forced_metadata_follows_admission(root, tmp_path, monkeypatch, rejected):
    seed(root)
    before = snapshot(root.parent)
    provider = Mock()
    provider.get_daily_data.return_value = _provider_frame([(D(2026, 1, 3), 10, 12, 8, 13 if rejected else 11, 100)])
    monkeypatch.setattr(daily, "StockDataProvider", lambda: provider)
    metadata = Mock(side_effect=lambda *a, **kw: (root / "AAA.parquet").read_bytes() == before["Daily/AAA.parquet"])
    monkeypatch.setattr(daily, "update_ticker_metadata", metadata)
    path = tmp_path / "forced.json"
    monkeypatch.setattr(sys, "argv", ["daily", "--ticker", "AAA", "--trim-latest-bars", "1", "--force-metadata",
                                     "--result-path", str(path), "--invocation-id", "forced"])
    if rejected:
        with pytest.raises(SystemExit) as result: daily.main()
        assert result.value.code == 1
        metadata.assert_not_called()
        assert snapshot(root.parent) == {**before, "forced.json": path.read_bytes()}
    else:
        daily.main()
        metadata.assert_called_once_with("AAA", metadata_root=daily.DEFAULT_METADATA_ROOT, impute_missing=False)
    report = outcome.read_report(path, "forced", ["AAA"], 1 if rejected else 0)
    assert report["results"][0]["status"] == outcome.REJECTION if rejected else report["results"][0]["status"] == "Published"
    assert provider.get_daily_data.call_count == 1


def test_invalid_alias_input_preserves_legacy_alias_and_all_active_files(root):
    seed(root, "^AAA")
    before = snapshot(root.parent)
    with pytest.raises(daily.InvalidVendorDataError):
        daily._update_ticker_impl(ScriptedProvider(_provider_frame([(D(2026, 1, 3), 0, 0, 0, 0, 0)])), "AAA", trim_latest_bars=1)
    assert snapshot(root.parent) == before


def test_forced_period_preserves_pre_cutoff_and_replaces_newer_period(root):
    year = daily.datetime.datetime.now(daily.datetime.timezone.utc).year
    old = (D(year - 2, 12, 31), 10, 12, 8, 11, 100)
    removed = (D(year - 1, 1, 2), 11, 13, 10, 12, 100)
    fresh = (D(year, 1, 3), 20, 22, 18, 21, 100)
    _storage_frame([old, removed]).write_parquet(root / "AAA.parquet")
    provider = ScriptedProvider(_provider_frame([fresh]))
    assert daily._update_ticker_impl(provider, "AAA", force_period=True, start_period=1)[0]
    result = pl.read_parquet(root / "AAA.parquet")
    assert result["date"].to_list() == [old[0], fresh[0]]
    assert result["close"].to_list() == [11, 21]
    assert len(provider.start_ts) == 1


def test_protected_cli_target_has_no_fetch_metadata_trim_or_publication(root, tmp_path, monkeypatch):
    seed(root, "USR-TEST")
    before = snapshot(root.parent)
    provider = Mock()
    monkeypatch.setattr(daily, "StockDataProvider", lambda: provider)
    path = tmp_path / "protected.json"
    monkeypatch.setattr(sys, "argv", ["daily", "--ticker", "USR-TEST", "--force-metadata", "--trim-latest-bars", "1",
                                     "--result-path", str(path), "--invocation-id", "protected"])
    daily.main()
    assert snapshot(root.parent) == {**before, "protected.json": path.read_bytes()}
    provider.get_daily_data.assert_not_called()
    daily.update_ticker_metadata.assert_not_called()
    assert outcome.read_report(path, "protected", ["USR-TEST"], 0)["results"][0]["status"] == "Protected"


@pytest.mark.parametrize("bad_target", ["different", "duplicate", "device", "absent", "foreign_parent", "same_path"])
def test_force_metadata_cannot_widen_invocation_target(root, tmp_path, monkeypatch, bad_target):
    private = tmp_path / "private"
    private.mkdir()
    result = private / "result.json"
    targets = private / "targets.json"
    ticker, payload = "AAA", ["AAA"]
    if bad_target == "different": payload = ["BBB"]
    if bad_target == "duplicate": payload = ["AAA", "AAA"]
    if bad_target == "device": ticker, payload = "CON", ["CON"]
    if bad_target == "foreign_parent": targets = tmp_path / "targets.json"
    if bad_target == "same_path": targets = result
    if bad_target != "absent": targets.write_text(json.dumps(payload), encoding="utf-8")
    monkeypatch.setattr(daily, "StockDataProvider", Mock(side_effect=AssertionError("forbidden vendor construction")))
    monkeypatch.setattr(sys, "argv", ["daily", "--ticker", ticker, "--force-metadata", "--targets-path", str(targets),
                                     "--result-path", str(result), "--invocation-id", "bound"])
    before = snapshot(root.parent)
    with pytest.raises(SystemExit) as exit_: daily.main()
    assert exit_.value.code == 2
    assert snapshot(root.parent) == before
    daily.StockDataProvider.assert_not_called()
    daily.update_ticker_metadata.assert_not_called()


@pytest.mark.parametrize("protect_at", ["actual_daily", "default_metadata"])
def test_forced_metadata_never_writes_legacy_nonprefix_series_in_either_actual_root(root, tmp_path, monkeypatch, protect_at):
    from user_series_guard import registry_path
    default_metadata = tmp_path / "default-root" / "Metadata"
    default_metadata.mkdir(parents=True)
    (default_metadata / "LEGACY.meta.parquet").write_bytes(b"original default metadata")
    monkeypatch.setattr(daily, "DEFAULT_METADATA_ROOT", str(default_metadata))
    registry = registry_path(root if protect_at == "actual_daily" else default_metadata.parent / "Daily")
    registry.parent.mkdir()
    registry.write_text(json.dumps({"series": [{"symbol": "LEGACY"}]}), encoding="utf-8")
    seed(root, "LEGACY")
    before = snapshot(tmp_path)
    result = tmp_path / "result.json"
    monkeypatch.setattr(daily, "StockDataProvider", Mock(side_effect=AssertionError("forbidden vendor construction")))
    monkeypatch.setattr(sys, "argv", ["daily", "--ticker", "LEGACY", "--force-metadata", "--trim-latest-bars", "1",
                                     "--result-path", str(result), "--invocation-id", "bound"])
    daily.main()
    assert snapshot(tmp_path) == {**before, "result.json": result.read_bytes()}
    assert outcome.read_report(result, "bound", ["LEGACY"], 0)["results"][0]["status"] == "Protected"
    daily.StockDataProvider.assert_not_called()
    daily.update_ticker_metadata.assert_not_called()


def test_daily_stages_use_exact_owned_names_and_never_remove_neighbor(root):
    seed(root)
    invocation = "c" * 32
    unrelated = root / "unrelated.tmp"
    unrelated.write_bytes(b"not this invocation")
    report = root.parent / "result.json"
    provider = ScriptedProvider(_provider_frame([GOOD]))
    seen = []
    def metadata():
        seen.extend(sorted(p.name for p in root.glob("*.tmp")))
        raise RuntimeError("synthetic forced metadata error")
    with pytest.raises(RuntimeError, match="synthetic forced metadata error"):
        daily._update_ticker_impl(provider, "AAA", before_publish=metadata, invocation=invocation)
    assert seen == [f".sa-sync-{invocation}-daily.tmp", "unrelated.tmp"]
    assert list(root.glob("*.tmp")) == [unrelated]
    assert unrelated.read_bytes() == b"not this invocation"
    assert not report.exists()

@pytest.mark.parametrize("mode", ["rate_limit", "timeout", "absent", "structured_error", "ambiguous_empty", "clean_empty", "recovered"])
def test_actual_provider_discriminates_clean_empty_recovered_and_uncertain(monkeypatch, mode):
    from types import SimpleNamespace
    import data_provider as dp
    adapter = dp.StockDataProvider()
    shared = SimpleNamespace(_ERRORS={})
    adapter.yf = SimpleNamespace(shared=shared)
    monkeypatch.setattr(dp.time, "sleep", lambda _: None)
    attempts = []
    columns = ["Open", "High", "Low", "Close", "Volume"]
    clean_empty = pd.DataFrame(columns=columns, index=pd.DatetimeIndex([], name="Date"))
    good = pd.DataFrame([[10., 12., 8., 11., 42]], columns=columns,
                        index=pd.DatetimeIndex(["2026-01-03"], name="Date"))
    def fake(request, *a):
        attempts.append(request)
        if mode == "rate_limit":
            shared._ERRORS[request] = "HTTP 429"
            return None
        if mode == "timeout" or (mode == "recovered" and len(attempts) == 1):
            raise TimeoutError("synthetic timeout")
        if mode == "absent": return None
        if mode == "ambiguous_empty": return pd.DataFrame()
        if mode == "structured_error": shared._ERRORS[request] = "unclassified acquisition defect"
        return good if mode == "recovered" else clean_empty
    monkeypatch.setattr(adapter, "_download", fake)
    result = adapter.get_daily_data_for_vendor_write("AAA")
    expected = {"clean_empty": dp.DailyVendorFetchStatus.EMPTY, "recovered": dp.DailyVendorFetchStatus.COMPLETE}
    assert result.status is expected.get(mode, dp.DailyVendorFetchStatus.INCOMPLETE)
    if mode == "recovered":
        assert list(result.frame["close"]) == [11]
        assert len(attempts) == 2
    if mode == "rate_limit": assert attempts == ["AAA"]
    if mode != "recovered":
        # Established non-writing consumers still get legacy None on exhaustion/failure.
        assert LEGACY_VENDOR_GET_DAILY(adapter, "AAA") is None


@pytest.mark.parametrize("mode", ["append", "trim_and_force", "split"])
def test_uncertain_acquisition_never_writes_or_invokes_forced_metadata(root, mode):
    seed(root)
    before = snapshot(root.parent)
    provider = ScriptedProvider(_provider_rows(SPLIT_DAY), None) if mode == "split" else ScriptedProvider(None)
    metadata = Mock()
    with pytest.raises(RuntimeError, match="acquisition incomplete"):
        daily._update_ticker_impl(provider, "AAA", before_publish=metadata, trim_latest_bars=1 if mode == "trim_and_force" else 0,
                                 force_period=mode == "trim_and_force")
    assert snapshot(root.parent) == before
    metadata.assert_not_called()


def test_forced_metadata_writer_uses_owned_same_volume_stage_and_preserves_neighbor(root, monkeypatch):
    import update_metadata as metadata
    target = root.parent / "Metadata" / "AAA.meta.parquet"
    target.parent.mkdir()
    neighbor = target.with_suffix(".parquet.tmp")
    target.write_bytes(b"old")
    neighbor.write_bytes(b"not owned")
    invocation = "a" * 32
    replace = metadata.os.replace
    seen = []
    def capture(stage, output):
        seen.append((Path(stage), Path(output)))
        assert target.read_bytes() == b"old"
        replace(stage, output)
    monkeypatch.setattr(metadata.os, "replace", capture)
    metadata._atomic_write_parquet(pl.DataFrame({"v": [7]}), str(target), stage_owner=invocation)
    assert seen == [(target.parent / f".sa-sync-{invocation}-forced.tmp", target)]
    assert pl.read_parquet(target)["v"].to_list() == [7]
    assert neighbor.read_bytes() == b"not owned"
    assert not seen[0][0].exists()



def test_existing_daily_read_failure_is_not_empty_or_replaceable(root):
    (root / "AAA.parquet").write_bytes(b"unreadable synthetic daily")
    before = snapshot(root.parent)
    provider = ScriptedProvider(_provider_frame([GOOD]))
    metadata = Mock()
    with pytest.raises(RuntimeError, match="could not be prepared"):
        daily._update_ticker_impl(provider, "AAA", before_publish=metadata)
    assert snapshot(root.parent) == before
    assert not provider.start_ts
    metadata.assert_not_called()


def test_invalid_written_stage_schema_is_fatal_not_clean_no_update(root, monkeypatch):
    from test_split_resync import _frame
    _frame(OLD).write_parquet(root / "AAA.parquet")
    original = daily.validate_resync_file
    def corrupt_stage(path, dates, symbol=None):
        pl.read_parquet(path).drop("volume").write_parquet(path)
        return original(path, dates, symbol)
    monkeypatch.setattr(daily, "validate_resync_file", corrupt_stage)
    before = snapshot(root.parent)
    metadata = Mock()
    with pytest.raises(RuntimeError, match="stage column contract mismatch"):
        daily._update_ticker_impl(ScriptedProvider(_provider_rows(SPLIT_DAY), _provider_rows(FULL_NEW_SCALE)), "AAA", before_publish=metadata)
    assert snapshot(root.parent) == before
    metadata.assert_not_called()


@pytest.mark.parametrize("bad_field", ["date", "close"])
@pytest.mark.parametrize("backend", ["typed_yahoo", "injected_frame"])
@pytest.mark.parametrize("route", ["trim_force", "split"])
def test_nonempty_collapsed_payload_never_publishes_or_refreshes_metadata(root, monkeypatch, bad_field, backend, route):
    from types import SimpleNamespace
    seed(root)
    before = snapshot(root.parent)
    metadata = Mock()
    raw = _provider_frame([GOOD])
    raw.loc[0, bad_field] = None
    trigger = _provider_frame([GOOD]); trigger.loc[0, "stock_splits"] = 2.0
    responses = [trigger, raw] if route == "split" else [raw]
    if backend == "typed_yahoo":
        provider = daily.TypedVendorProvider()
        provider.yf = SimpleNamespace(shared=SimpleNamespace(_ERRORS={}))
        columns = {"open": "Open", "high": "High", "low": "Low", "close": "Close", "volume": "Volume", "stock_splits": "Stock Splits"}
        downloader = Mock(side_effect=[df.set_index("date").rename(columns=columns).rename_axis("Date") for df in responses])
        monkeypatch.setattr(provider, "_download", downloader)
    else:
        provider = ScriptedProvider(*responses)
    with pytest.raises(RuntimeError, match="acquisition incomplete"):
        daily._update_ticker_impl(provider, "AAA", trim_latest_bars=1, before_publish=metadata,
                                 force_period=route == "trim_force")
    assert snapshot(root.parent) == before
    metadata.assert_not_called()
    assert (downloader.call_count if backend == "typed_yahoo" else len(provider.start_ts)) == len(responses)


def test_genuine_explicit_empty_through_typed_provider_is_existing_no_update(root, monkeypatch):
    from types import SimpleNamespace
    import data_provider as dp
    seed(root)
    before = snapshot(root.parent)
    provider = daily.TypedVendorProvider()
    provider.yf = SimpleNamespace(shared=SimpleNamespace(_ERRORS={}))
    monkeypatch.setattr(dp.time, "sleep", lambda _: None)
    empty = pd.DataFrame(columns=["Open", "High", "Low", "Close", "Volume"], index=pd.DatetimeIndex([], name="Date"))
    monkeypatch.setattr(provider, "_download", Mock(return_value=empty))
    metadata = Mock()
    assert daily._update_ticker_impl(provider, "AAA", before_publish=metadata) == (False, 0)
    assert snapshot(root.parent) == before
    metadata.assert_called_once()


def test_legacy_untyped_read_still_returns_normalized_empty_dataframe(monkeypatch):
    from types import SimpleNamespace
    provider = daily.TypedVendorProvider()
    provider.yf = SimpleNamespace(shared=SimpleNamespace(_ERRORS={}))
    raw = pd.DataFrame({"Open": [10.], "High": [12.], "Low": [8.], "Close": [None], "Volume": [5.]},
                       index=pd.DatetimeIndex(["2026-01-03"], name="Date"))
    monkeypatch.setattr(provider, "_download", Mock(return_value=raw))
    typed = provider.get_daily_data_for_vendor_write("AAA")
    assert typed.status is daily.DailyVendorFetchStatus.INCOMPLETE
    assert typed.reason == "AllRowsRemovedDuringNormalization"
    legacy = LEGACY_VENDOR_GET_DAILY(provider, "AAA")
    assert isinstance(legacy, pd.DataFrame) and legacy.empty

def test_v2_daily_reports_attested_mix_and_never_replays_or_changes_rejected_bytes(root, monkeypatch, tmp_path):
    from types import SimpleNamespace
    import data_provider as provider_module
    from data_provider import DailyVendorFetchResult, DailyVendorFetchStatus
    provider_module.WORKER_YAHOO_COOLDOWN.observe_429_responses(())
    seed(root, "BAD")
    bad_path = root / "BAD.parquet"
    before = bad_path.read_bytes()
    calls = []
    def update(_provider, symbol, **kwargs):
        calls.append(symbol)
        if symbol == "AAA":
            (root / "AAA.parquet").write_bytes(b"published by this fixture")
            return True, 0
        if symbol == "BAD":
            raise daily.InvalidVendorDataError(symbol, 1, ["NegativeVolume"])
        if symbol == "RATE":
            # Exercise classification on the real vendor-write adapter path.
            adapter = daily.TypedVendorProvider()
            adapter.get_daily_data_for_vendor_write = lambda *_args, **_kwargs: DailyVendorFetchResult(
                DailyVendorFetchStatus.INCOMPLETE, reason="RateLimit")
            daily.fetch_vendor_frame(adapter, symbol, 0)
        return False, 0
    monkeypatch.setattr(daily, "_update_ticker_impl", update)
    path = tmp_path / "report.json"
    args = SimpleNamespace(delay=0, start_period=5, full_history=False, force_period=False, pair_basis_evidence=False,
                           trim_latest_bars=0, force_metadata=False, result_path=path, invocation_id="v2",
                           stage_reservation=None, result_version=2)
    with pytest.raises(SystemExit) as err:
        daily.run_daily_update(args, ["AAA", "BAD", "RATE", "OLD", "SAFE"], ["AAA", "BAD", "RATE", "OLD"], ["SAFE"])
    assert err.value.code == 1
    doc = outcome.read_report(path, "v2", ["AAA", "BAD", "RATE", "OLD", "SAFE"], 1, 2)
    assert [r["status"] for r in doc["results"]] == ["Published", outcome.REJECTION, outcome.INCOMPLETE, "NoUpdate", "Protected"]
    assert doc["results"][2]["rateLimit"] == {"kind": "workerLifetime", "notBeforeUtc": None}
    assert calls == ["AAA", "BAD", "RATE", "OLD"] and bad_path.read_bytes() == before


def test_v2_daily_projects_final_same_worker_lifetime_only_for_confirmed_rate_rows(root, monkeypatch, tmp_path):
    import datetime as dt
    from types import SimpleNamespace
    import data_provider as provider_module
    from data_provider import DailyVendorFetchResult, DailyVendorFetchStatus
    from yahoo_cooldown import YahooCooldown

    now = dt.datetime(2026, 12, 20, 0, 0, 0, tzinfo=dt.timezone.utc)
    gate = YahooCooldown(utc_now=lambda: now, monotonic_ns=lambda: 100)
    monkeypatch.setattr(provider_module, "WORKER_YAHOO_COOLDOWN", gate)
    vendor_calls = []
    def update(provider, symbol, **kwargs):
        if symbol == "OTHER":
            # A different typed incomplete cause, not an observation of this gate.
            other = daily.TypedVendorProvider()
            other.get_daily_data_for_vendor_write = lambda *_args, **_kwargs: DailyVendorFetchResult(
                DailyVendorFetchStatus.INCOMPLETE, reason="NotReturned")
            daily.fetch_vendor_frame(other, symbol, 0)
        shared = SimpleNamespace(_ERRORS={})
        provider.yf = SimpleNamespace(shared=shared)
        def download(ticker, *args, **kwargs):
            vendor_calls.append(ticker)
            error = RuntimeError("opaque synthetic error")
            error.response = SimpleNamespace(status_code=429, headers={"Retry-After": "0"} if ticker == "AAA" else {})
            shared._ERRORS[ticker] = error
            return None
        provider._download = download
        daily.fetch_vendor_frame(provider, symbol, 0, delay=0)

    monkeypatch.setattr(daily, "_update_ticker_impl", update)
    path = tmp_path / "result.json"
    targets = ["AAA", "BBB", "OTHER"]
    args = SimpleNamespace(delay=0, start_period=5, full_history=False, force_period=False, pair_basis_evidence=False,
                           trim_latest_bars=0, force_metadata=False, result_path=path, invocation_id="v2",
                           stage_reservation=None, result_version=2)
    with pytest.raises(SystemExit) as err:
        daily.run_daily_update(args, targets, targets, [])
    assert err.value.code == 1
    doc = outcome.read_report(path, "v2", targets, 1, 2)
    assert vendor_calls == ["AAA", "BBB"]  # Zero expiry permits B; no replay or global 429 marker.
    assert [row["status"] for row in doc["results"]] == [outcome.INCOMPLETE] * 3
    lifetime = {"kind": "workerLifetime", "notBeforeUtc": None}
    assert [row["rateLimit"] for row in doc["results"]] == [lifetime, lifetime, None]


# Top7 B isolated developer audit. These are mapped synthetic rows, never vendor HTTP receipts.


def mapped(rows, **columns):
    m = pd.DataFrame(rows, columns=list(audit.BASE_COLUMNS))
    for k,v in columns.items():
        m[k] = v
    return audit.encode_frame(m)


def top7_doc():
    frame = mapped([GOOD, (GOOD[0], None, 12, 8, 11, 0)])
    return {"schema":"top7.vendor.mapped/1","kind":"synthetic","captureId":"fixture-B1",
            "source":"file-adapter","sourceVersion":"1","runtime":"fixture-runtime",
            "timezone":"Asia/Tokyo","start":"2026-01-01","end":"2026-01-31","interval":"1d",
            "acquiredAt":"2026-02-01T00:00:00+09:00","basis":"unadjusted-ohlcv","autoAdjust":False,
            "requested":["AAA","aaa","CL=F","NONE","TIMEOUT","GAP"],"registered":["AAA","CL=F"],
            "required":["AAA"],"storedQuarantine":["AAA","PREV"],"previousAdditionalRejected":[],
            "attempts":[{"symbol":"AAA","status":"nonempty","candidateStage":"incremental","frame":frame},
                        {"symbol":"CL=F","status":"nonempty","candidateStage":"incremental","frame":mapped([(GOOD[0],-2,-1,-3,-2,0)])},
                        {"symbol":"NONE","status":"empty","cleanTransport":True,"frame":mapped([])},
                        {"symbol":"TIMEOUT","status":"failure","reason":"Timeout"}]}


def inspect(frame, symbol="AAA"):
    return audit.compare_candidate(symbol,frame,lambda:None)


def test_top7_same_raw_capture_members_and_fail_wins():
    result=audit.audit(top7_doc(),"fixture-B1",8,lambda:None)
    assert result["coverage"]=={"nonempty":["AAA","CL=F"],"empty":["NONE"],"failure":["TIMEOUT"],"unknown":["GAP"]}
    assert (result["requestCount"],result["receiptCount"],result["comparableCount"])==(6,4,3)
    assert result["additionalRejected"]==result["overlap"]==result["blockedRequired"]==["AAA"]
    r=result["details"]["AAA"]
    assert (r["old"],r["new"],r["badRows"],r["samples"][0]["ordinal"])==("accepted","rejected",1,1)
    assert result["details"]["CL=F"]["old"]==result["details"]["CL=F"]["new"]=="accepted"
    assert result["comparisonVerdict"]=="FAIL" and result["activation"]=="HOLD"


def test_top7_suffix_is_diagnostic_only():
    blank=(GOOD[0],)+(float("nan"),)*5
    a=inspect(mapped([GOOD,blank]))
    assert (a["old"],a["new"],a["trailingBlank"],a["bothAcceptIgnoringSuffix"])==("accepted","rejected",1,True)
    b=inspect(mapped([blank,blank]))
    assert (b["old"],b["new"],b["trailingBlank"],b["bothAcceptIgnoringSuffix"])==("incomplete","rejected",2,False)
    c=inspect(mapped([blank,GOOD,blank]))
    assert (c["categories"]["interiorBlank"],c["trailingBlank"],c["bothAcceptIgnoringSuffix"])==(1,1,False)


def test_top7_all_reason_counts_date_order_and_structural_event():
    rows=[("bad",10,12,8,11,0)]+[(GOOD[0],10,7,8,11,-1)]*6
    a=inspect(mapped(rows))
    assert a["badRows"]==7 and a["reasons"]==["HighBelowLow","HighBelowOpen","HighBelowClose","NegativeVolume","NormalizationFailed"]
    assert [x["ordinal"] for x in a["samples"]]==[1,2,3,4,5]
    assert a["reasonCounts"]["NegativeVolume"]==6 and a["categories"]["dateOnly"]==1
    assert a["firstBadDate"]==a["lastBadDate"]==GOOD[0].isoformat()
    a=inspect(audit.encode_frame(pd.DataFrame()))
    assert (a["badRows"],a["structuralEvents"],a["oldIpcInvalidCount"],a["newIpcInvalidCount"])==(0,1,1,1)


@pytest.mark.parametrize("symbol,nums,decision",[
    ("ZERO",(10,10,10,10,0),"accepted"),("CL=F",(-2,-1,-3,-2,0),"accepted"),
    ("CL=F",(-2,-3,-3,-2,0),"rejected"),("QQQ",(10,12,8,11,-0.2),"rejected"),
    ("QQQ",(10,float("inf"),8,11,0),"rejected"),("EURUSD=X",(0,0,0,0,0),"rejected")])
def test_top7_raw_invariants(symbol,nums,decision):
    assert inspect(mapped([(GOOD[0],*nums)]),symbol)["new"]==decision


def test_top7_preserves_mapped_types_and_split_prices(root):
    import hashlib
    seed(root)
    before={k:hashlib.sha256(v).hexdigest() for k,v in snapshot(root.parent).items()}
    source=pd.DataFrame({"Open":[10.,float("nan")],"High":[12.,12.],"Low":[8.,8.],
                         "Close":[11.,11.],"Volume":[0.,0.],"Stock Splits":[2.,2.],"Adj Close":[1000.,1000.]},
                        index=pd.DatetimeIndex(["2026-01-01","2026-01-01"],tz="Asia/Tokyo",name="Date"))
    m=daily.StockDataProvider.map_daily_columns(source.copy())
    encoded=audit.encode_frame(m)
    thaw=audit.decode_frame(encoded)
    pd.testing.assert_frame_equal(m,thaw,check_index_type="equiv")
    r=inspect(encoded)
    assert (r["old"],r["new"],r["badRows"])==("accepted","rejected",1)
    assert before=={k:hashlib.sha256(v).hexdigest() for k,v in snapshot(root.parent).items()}


def test_top7_no_comparison_for_missing_receipt():
    doc=top7_doc()
    doc["required"]=[]
    assert audit.audit(doc,"fixture-B1",7,lambda:None)["comparisonVerdict"]=="UNKNOWN"
    doc["attempts"].append(doc["attempts"][0])
    with pytest.raises(audit.InputError,match="duplicate"):
        audit.audit(doc,"fixture-B1",8,lambda:None)


def test_top7_freeze_cli_and_stale_corrupt_no_overwrite(tmp_path,capsys):
    import hashlib
    original=tmp_path/"input.json"; frozen=tmp_path/"frozen.json"; dest=tmp_path/"result.json"
    b=json.dumps(top7_doc()).encode()
    original.write_bytes(b); digest=hashlib.sha256(b).hexdigest()
    common=["--capture-id","fixture-B1","--sha256",digest,"--max-bytes","15000","--max-requests","6","--max-seconds","30"]
    assert audit.main(["freeze","--input",str(original),"--output",str(frozen),*common])==0
    assert frozen.read_bytes()==b
    assert audit.main(["freeze","--input",str(original),"--output",str(frozen),*common])==2
    assert audit.main(["compare","--input",str(frozen),"--output",str(dest),*common])==0
    assert json.loads(dest.read_bytes())["sha256"]==digest
    assert audit.main(["compare","--input",str(frozen),*common,"--capture-id","stale"])==2
    frozen.write_bytes(b+b" ")
    assert audit.main(["compare","--input",str(frozen),*common])==2
    assert "fingerprint mismatch" in capsys.readouterr().out


def test_top7_unknown_empty_does_not_hide_known_required_failure():
    doc = top7_doc()
    doc["attempts"][2]["cleanTransport"] = False
    measured = audit.audit(doc, "fixture-B1", 6, lambda: None)
    assert measured["coverage"]["unknown"] == ["GAP", "NONE"]
    assert measured["comparableCount"] == 2 and measured["comparisonVerdict"] == "FAIL"
    assert measured["transportReasons"]["TIMEOUT"] == "Timeout"
    assert measured["onlyQuarantined"] == ["PREV"]


def test_top7_jp_alias_normalizes_before_exact_set_reconciliation():
    doc = top7_doc()
    doc.update(requested=["7203", "7203.T"], required=[], registered=["7203-T"],
               attempts=[{"symbol":"7203.T", "status":"nonempty", "candidateStage":"incremental", "frame":mapped([GOOD])}])
    measured = audit.audit(doc, "fixture-B1", 2, lambda: None)
    assert (measured["requested"],measured["receiptCount"],measured["comparisonVerdict"]) == (["7203-T"],1,"PASS")

def test_top7_split_admission_before_cut_and_dedup(root):
    seed(root)
    before = snapshot(root.parent)
    oldest = D(2026, 1, 1)
    rows = [(D(2025,12,31),10,7,8,11,0), (oldest,10,7,8,11,0),
            (oldest,10,12,8,11,0), (D(2026,1,2),10,12,8,11,0)]
    captured = mapped(rows, stock_splits=[2.,2.,2.,2.])
    # Run the same pure candidate admission that the real full-history replacement calls.
    frame = audit.decode_frame(captured)
    cleaned = daily.StockDataProvider.clean_mapped_daily("AAA", frame, vendor_write=True).frame
    real = daily.admit_split_resync_candidate("AAA", cleaned, oldest)
    assert real["date"].to_list() == [oldest, D(2026,1,2)]
    assert real["high"].to_list() == [12.,12.]
    doc = top7_doc()
    doc.update(requested=["AAA"], registered=["AAA"], required=["AAA"],
               attempts=[{"symbol":"AAA","status":"nonempty","candidateStage":"split-replacement",
                          "storedOldestDate":oldest.isoformat(),"frame":captured}])
    r = audit.audit(doc, "fixture-B1", 1, lambda: None)
    assert r["additionalRejected"] == ["AAA"]
    assert r["details"]["AAA"]["badRows"] == 2 and r["details"]["AAA"]["candidateStage"] == "split-replacement"
    assert r["details"]["AAA"]["oldIpcInvalidCount"] == 0
    assert r["details"]["AAA"]["newIpcInvalidCount"] == 2
    assert audit.compare_candidate("AAA", captured, lambda:None)["old"] == "rejected"
    assert snapshot(root.parent) == before


def test_top7_missing_stage_and_coercion_not_lossless():
    doc = top7_doc()
    del doc["attempts"][0]["candidateStage"]
    with pytest.raises(audit.InputError, match="missing candidate stage"):
        audit.audit(doc, "fixture-B1", 6, lambda: None)
    encoded = mapped([GOOD])
    col = encoded["columns"].index("volume")
    encoded["rows"][0][col] = False
    assert encoded["types"][col] == "int64"
    with pytest.raises(audit.InputError, match="lossy typed frame"):
        audit.decode_frame(encoded)


def test_top7_counts_observed_violations_with_missing_volume():
    result = inspect(mapped([(GOOD[0],10,7,8,11,None)]))
    assert result["badRows"] == 1
    assert result["reasons"] == ["NonFiniteOrMissing","HighBelowLow","HighBelowOpen","HighBelowClose"]
    assert result["reasonCounts"] == dict.fromkeys(result["reasons"],1)
    assert result["newIpcInvalidCount"] == 1


def test_top7_nonpositive_future_exception_does_not_hide_known_structure():
    result = inspect(mapped([(GOOD[0],-2,-4,-3,-2,None)]), "CL=F")
    assert result["reasons"] == ["NonFiniteOrMissing","HighBelowLow","HighBelowOpen","HighBelowClose"]


def test_top7_supervisor_kills_only_child_and_cleans_partial_stage(tmp_path, monkeypatch, capsys):
    import hashlib
    import subprocess
    from time import monotonic
    source = tmp_path/"data.json"; output = tmp_path/"frozen.json"; neighbor = tmp_path/"neighbor"
    data = json.dumps(top7_doc()).encode()
    source.write_bytes(data); neighbor.write_bytes(b"immutable")
    original_run = subprocess.run
    seen = []
    def slow_child(command, **kw):
        # The actual wait/kill path is exercised with a child that writes its owned stage
        # then does not yield within the budget. No sleeps are added to application code.
        handle = json.loads(kw["input"])["stageHandle"]
        seen.append(handle)
        code = """import os,sys,time
fd=int(sys.argv[1])
if os.name == 'nt':
    import msvcrt
    fd=msvcrt.open_osfhandle(fd,os.O_BINARY|os.O_WRONLY)
os.write(fd,b'partial')
print("partial-written",flush=True)
time.sleep(10)
"""
        try:
            return original_run([sys.executable,"-B","-c",code,str(handle)],**kw)
        except subprocess.TimeoutExpired as exc:
            assert b"partial-written" in exc.output
            raise
    monkeypatch.setattr(audit.subprocess, "run", slow_child)
    start = monotonic()
    assert audit.main(["freeze","--input",str(source),"--output",str(output),
          "--capture-id","fixture-B1","--sha256",hashlib.sha256(data).hexdigest(),
          "--max-bytes","15000","--max-requests","6","--max-seconds","1"]) == 2
    assert monotonic()-start < 6  # Far ahead of the child's deliberate 10 second stall.
    assert seen and not list(tmp_path.glob(".frozen.json.*.tmp"))
    assert not output.exists() and neighbor.read_bytes() == b"immutable"
    assert "elapsed budget exceeded" in capsys.readouterr().out


def test_top7_expired_publication_and_existing_destination(tmp_path):
    stage = tmp_path/"own.tmp"; destination = tmp_path/"result"
    stage.write_bytes(b"complete")
    steps = iter([False, True])
    def tick():
        if next(steps):
            raise audit.InputError("elapsed budget exceeded")
    with pytest.raises(audit.InputError, match="elapsed budget exceeded"):
        audit.publish_new(stage, destination, tick)
    assert not destination.exists()
    if not stage.exists():
        stage.write_bytes(b"complete")
    destination.write_bytes(b"existing")
    with pytest.raises(FileExistsError):
        audit.publish_new(stage, destination, lambda:None)
    assert destination.read_bytes() == b"existing"

def test_top7_no_private_cli_mode_can_open_preexisting_empty_file(tmp_path):
    import hashlib
    import os
    import subprocess
    original=tmp_path/"capture.json"; victim=tmp_path/"not-owned.tmp"
    content=json.dumps(top7_doc()).encode()
    original.write_bytes(content)
    victim.write_bytes(b"")
    st=victim.stat()
    proc=subprocess.run([sys.executable, "-B", audit.__file__, "freeze", "--input", str(original),
                        "--capture-id","fixture-B1","--sha256",hashlib.sha256(content).hexdigest(),
                        "--max-bytes","15000","--max-requests","6","--max-seconds","30",
                        "--worker","--worker-stage",str(victim),"--worker-identity",f"{st.st_dev}:{st.st_ino}"],
                       capture_output=True, timeout=30)
    assert proc.returncode == 2 and b"unrecognized arguments" in proc.stderr
    assert victim.read_bytes() == b"" and original.read_bytes() == content
    assert os.stat(victim).st_ino == st.st_ino
