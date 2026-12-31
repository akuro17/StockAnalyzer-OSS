import os
import sys
import math
import datetime
import logging
import argparse
import polars as pl
from data_provider import StockDataProvider
from user_series_guard import is_user_series, read_registry_symbols, warn_protected
from symbol_validator import (
    canonicalize_ticker,
    is_plain_file_stem,
    is_well_formed_ticker,
    remove_legacy_alias_file,
    resolve_parquet_path,
    validate_and_canonicalize_ticker,
)

# Setup Logging
logging.basicConfig(
    level=logging.INFO,
    format='[%(levelname)s] %(asctime)s - %(message)s',
    datefmt='%Y-%m-%d %H:%M:%S'
)
logger = logging.getLogger(__name__)

# Configuration
DEFAULT_METADATA_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "Data", "Metadata"))

# Contract of ``metadata_last_updated``: a naive microsecond timestamp (Parquet INT64 Timestamp(microseconds, isAdjustedToUTC=false)), the type the C# provider
# writes (measured on 482 stored files). Python records the naive UTC fetch timestamp directly on refresh; normalize_metadata_last_updated coerces
# any legacy all-null Int32/Null column to pl.Datetime("us") without reinterpreting existing timestamps.
METADATA_LAST_UPDATED_COLUMN = "metadata_last_updated"
METADATA_LAST_UPDATED_DTYPE = pl.Datetime("us")

# Single Source of Truth for provider-managed metadata columns (overwritten on refresh).
# Every column outside this set (tag, notes, reminder, strategy prices/flags, and any future C# user columns) is dynamically preserved.
PROVIDER_METADATA_SCHEMA = {
    "short_name": pl.String,
    "long_name": pl.String,
    "region": pl.String,
    "sector": pl.String,
    "industry": pl.String,
    "currency": pl.String,
    "current_price": pl.Float64,
    "last_close": pl.Float64,

    # Fundamentals
    "return_on_equity": pl.Float64,
    "return_on_assets": pl.Float64,
    "gross_margins": pl.Float64,
    "operating_margins": pl.Float64,
    "profit_margins": pl.Float64,
    "current_ratio": pl.Float64,
    "debt_to_equity": pl.Float64,
    "ebitda": pl.Float64,
    "free_cashflow": pl.Float64,
    "operating_cashflow": pl.Float64,
    "trailing_pe": pl.Float64,
    "forward_pe": pl.Float64,
    "price_to_book": pl.Float64,
    "trailing_eps": pl.Float64,
    "forward_eps": pl.Float64,
    "book_value": pl.Float64,
    "shares_outstanding": pl.Float64,
    "float_shares": pl.Float64,
    "short_ratio": pl.Float64,
    "short_percent_of_float": pl.Float64,
    "held_percent_insiders": pl.Float64,
    "held_percent_institutions": pl.Float64,
    "long_business_summary": pl.String,
    "full_time_employees": pl.Int64,
    "fifty_two_week_high": pl.Float64,
    "fifty_two_week_low": pl.Float64,
    "revenue_growth": pl.Float64,
    "earnings_growth": pl.Float64,
    "enterprise_value": pl.Float64,
    "enterprise_to_ebitda": pl.Float64,
    "beta": pl.Float64,
    "payout_ratio": pl.Float64,
    "dividend_rate": pl.Float64,
    "dividend_yield": pl.Float64,
    "total_debt": pl.Float64,
    "total_cash": pl.Float64,
    "total_revenue": pl.Float64,
    "market_cap": pl.Float64,

    # Additional raw fields
    "price_to_sales_trailing_12_months": pl.Float64,
    "enterprise_to_revenue": pl.Float64,
    "ebitda_margins": pl.Float64,
    "quick_ratio": pl.Float64,
    "average_volume": pl.Float64,

    # Derived
    "pbr_calculated": pl.Float64,
    "dividend_yield_calculated": pl.Float64,
    "earnings_yield": pl.Float64,
    "fcf_yield": pl.Float64,
    "fcf_margin": pl.Float64,
    "net_debt": pl.Float64,
    "net_debt_to_ebitda": pl.Float64,
    "dividend_coverage": pl.Float64,
    "pct_from_fifty_two_week_high": pl.Float64,
    "float_ratio": pl.Float64,
    "market_cap_per_employee": pl.Float64,
    "peg_ratio": pl.Float64,
    "operating_cash_flow_yield": pl.Float64,
    "net_cash_ratio": pl.Float64,
    "price_to_cash_flow_ratio": pl.Float64,
    "net_debt_equity_ratio": pl.Float64,
    "fifty_two_week_range_position": pl.Float64,
    "daily_turnover_rate": pl.Int32,
    "average_turnover_rate": pl.Int32,
    "daily_float_turnover_ratio": pl.Int32,
    "average_float_turnover": pl.Int32,

    # New yfinance metadata fields
    "quote_type": pl.String,
    "exchange_timezone_name": pl.String,
    "gmt_offset_milliseconds": pl.Int64,
    "ex_dividend_date": pl.Int64,
    "last_fiscal_year_end": pl.Int64,
    "most_recent_quarter": pl.Int64,
    "target_high_price": pl.Float64,
    "target_low_price": pl.Float64,
    "target_mean_price": pl.Float64,
    "target_median_price": pl.Float64,
    "recommendation_key": pl.String,
    "recommendation_mean": pl.Float64,
    "number_of_analyst_opinions": pl.Int64,

    # Timestamp
    METADATA_LAST_UPDATED_COLUMN: METADATA_LAST_UPDATED_DTYPE,
}

# metadata_version MUST be included here: Python writes raw Version-1 ratios while C# writes 100x Version-2 percentages.
# Preserving metadata_version=2 on a Python-written file would silently under-scale percentage metrics by 100x.
PROVIDER_MANAGED_COLUMNS = frozenset(PROVIDER_METADATA_SCHEMA.keys()) | {"metadata_version"}

def to_float(val):
    if val is None or val == "" or val == "N/A" or val == "None":
        return None
    try:
        f = float(val)
        return None if math.isnan(f) or math.isinf(f) else f
    except (ValueError, TypeError):
        return None

def to_int(val):
    if val is None or val == "" or val == "N/A" or val == "None":
        return None
    try:
        return int(val)
    except (ValueError, TypeError):
        return None

def impute_missing_metadata(meta: dict) -> dict:
    """
    Impute and estimate missing financial metadata metrics from existing available metrics.
    Runs up to 3 passes to iteratively resolve chained metric dependencies.
    """
    if not isinstance(meta, dict):
        return meta

    m = dict(meta)

    def is_valid(val):
        if val is None:
            return False
        try:
            f = float(val)
            return not (math.isnan(f) or math.isinf(f))
        except (ValueError, TypeError):
            return False

    def get_f(key):
        val = m.get(key)
        return float(val) if is_valid(val) else None

    imputed_fields = []

    for _ in range(3):
        initial_count = len(imputed_fields)

        # 1. Price resolution
        price = get_f("currentPrice") or get_f("lastClose")
        if get_f("currentPrice") is None and price is not None:
            m["currentPrice"] = price
            imputed_fields.append("currentPrice")

        # 2. Market Cap & Shares Outstanding
        market_cap = get_f("marketCap")
        shares_out = get_f("sharesOutstanding")
        if market_cap is None and price and price > 0 and shares_out and shares_out > 0:
            m["marketCap"] = price * shares_out
            market_cap = m["marketCap"]
            imputed_fields.append("marketCap")
        if shares_out is None and market_cap and market_cap > 0 and price and price > 0:
            m["sharesOutstanding"] = market_cap / price
            shares_out = m["sharesOutstanding"]
            imputed_fields.append("sharesOutstanding")

        # 3. P/E and Trailing EPS
        pe = get_f("trailingPE")
        eps = get_f("trailingEps")
        if pe is None and price and price > 0 and eps and eps > 0:
            m["trailingPE"] = price / eps
            pe = m["trailingPE"]
            imputed_fields.append("trailingPE")
        if eps is None and price and price > 0 and pe and pe > 0:
            m["trailingEps"] = price / pe
            eps = m["trailingEps"]
            imputed_fields.append("trailingEps")

        # 4. P/B and Book Value (BPS)
        pb = get_f("priceToBook")
        bv = get_f("bookValue")
        if pb is None and price and price > 0 and bv and bv > 0:
            m["priceToBook"] = price / bv
            pb = m["priceToBook"]
            imputed_fields.append("priceToBook")
        if bv is None and price and price > 0 and pb and pb > 0:
            m["bookValue"] = price / pb
            bv = m["bookValue"]
            imputed_fields.append("bookValue")

        # 5. Dividend Rate & Yield & Payout Ratio
        div_rate = get_f("dividendRate")
        div_yield = get_f("dividendYield")
        payout = get_f("payoutRatio")
        if div_rate is None and div_yield and div_yield > 0 and price and price > 0:
            yield_frac = div_yield if div_yield <= 1.0 else div_yield / 100.0
            m["dividendRate"] = price * yield_frac
            div_rate = m["dividendRate"]
            imputed_fields.append("dividendRate")
        if div_yield is None and div_rate and div_rate > 0 and price and price > 0:
            m["dividendYield"] = div_rate / price
            div_yield = m["dividendYield"]
            imputed_fields.append("dividendYield")
        if payout is None and div_rate and div_rate > 0 and eps and eps > 0:
            m["payoutRatio"] = div_rate / eps
            imputed_fields.append("payoutRatio")

        # 6. Revenue & Price to Sales (PSR)
        rev = get_f("totalRevenue")
        ps = get_f("priceToSalesTrailing12Months")
        if ps is None and market_cap and market_cap > 0 and rev and rev > 0:
            m["priceToSalesTrailing12Months"] = market_cap / rev
            ps = m["priceToSalesTrailing12Months"]
            imputed_fields.append("priceToSalesTrailing12Months")
        if rev is None and market_cap and market_cap > 0 and ps and ps > 0:
            m["totalRevenue"] = market_cap / ps
            rev = m["totalRevenue"]
            imputed_fields.append("totalRevenue")

        # 7. Enterprise Value (EV) & EBITDA & Margins
        ev = get_f("enterpriseValue")
        debt = get_f("totalDebt") or 0.0
        cash = get_f("totalCash") or 0.0
        ebitda = get_f("ebitda")
        ebitda_margin = get_f("ebitdaMargins")
        if ev is None and market_cap and market_cap > 0:
            m["enterpriseValue"] = market_cap + debt - cash
            ev = m["enterpriseValue"]
            imputed_fields.append("enterpriseValue")
        if ebitda is None and rev and rev > 0 and ebitda_margin and ebitda_margin > 0:
            m["ebitda"] = rev * ebitda_margin
            ebitda = m["ebitda"]
            imputed_fields.append("ebitda")
        if ebitda_margin is None and ebitda and ebitda > 0 and rev and rev > 0:
            m["ebitdaMargins"] = ebitda / rev
            imputed_fields.append("ebitdaMargins")
        if get_f("enterpriseToEbitda") is None and ev and ev > 0 and ebitda and ebitda > 0:
            m["enterpriseToEbitda"] = ev / ebitda
            imputed_fields.append("enterpriseToEbitda")
        if get_f("enterpriseToRevenue") is None and ev and ev > 0 and rev and rev > 0:
            m["enterpriseToRevenue"] = ev / rev
            imputed_fields.append("enterpriseToRevenue")

        # 8. Debt to Equity (D/E)
        if get_f("debtToEquity") is None and debt > 0 and bv and bv > 0 and shares_out and shares_out > 0:
            equity = bv * shares_out
            if equity > 0:
                m["debtToEquity"] = (debt / equity) * 100.0
                imputed_fields.append("debtToEquity")

        # 9. PEG Ratio
        growth = get_f("earningsGrowth")
        if get_f("pegRatio") is None and pe and pe > 0 and growth and growth != 0:
            growth_pct = growth * 100.0 if abs(growth) < 2.0 else growth
            if growth_pct != 0:
                m["pegRatio"] = pe / growth_pct
                imputed_fields.append("pegRatio")

        # 10. Float Shares
        insider = get_f("heldPercentInsiders")
        if get_f("floatShares") is None and shares_out and shares_out > 0 and insider is not None:
            insider_frac = insider if insider <= 1.0 else insider / 100.0
            m["floatShares"] = shares_out * max(0.0, 1.0 - insider_frac)
            imputed_fields.append("floatShares")

        if len(imputed_fields) == initial_count:
            break

    if imputed_fields:
        logger.info(f"Imputed {len(imputed_fields)} missing metadata metrics: {', '.join(set(imputed_fields))}")

    return m

def _normalize_tag_series(series: pl.Series) -> pl.Series:
    raw_val = series[0] if len(series) > 0 else None
    clean_tag = str(raw_val).strip() if raw_val is not None and str(raw_val).strip() else None
    return pl.Series("tag", [clean_tag], dtype=pl.String)


def _validate_existing_metadata_version(df: pl.DataFrame, source_path: str | None = None) -> None:
    """Reject writes over existing metadata files that declare an unsupported metadata_version."""
    if "metadata_version" not in df.columns or df.height == 0:
        return
    version_val = df.get_column("metadata_version")[0]
    if version_val is None:
        return
    if isinstance(version_val, bool) or not isinstance(version_val, int) or version_val not in (1, 2):
        raise ValueError(f"Unsupported metadata_version {version_val!r} in {source_path or '<frame>'}; refusing write.")


def preserve_user_columns(df: pl.DataFrame, existing_path: str | None, *, strict: bool = True) -> pl.DataFrame:
    """Preserve all non-provider user/strategy columns from ``existing_path`` while guaranteeing ``tag: pl.String``."""
    if existing_path and os.path.exists(existing_path):
        try:
            existing_df = pl.read_parquet(existing_path)
            _validate_existing_metadata_version(existing_df, existing_path)
            if existing_df.height > 0:
                user_cols = [c for c in existing_df.columns if c not in PROVIDER_MANAGED_COLUMNS]
                for col_name in user_cols:
                    series = existing_df.get_column(col_name).head(1)
                    if col_name == "tag":
                        series = _normalize_tag_series(series)
                    df = df.with_columns(series.alias(col_name))
        except Exception as e:
            if strict:
                logger.error(f"Aborting metadata write because existing user columns could not be read from {existing_path}: {e}")
                raise
            logger.warning(f"Could not preserve existing user columns from {existing_path}: {e}")

    if "tag" not in df.columns:
        df = df.with_columns(pl.lit(None).cast(pl.String).alias("tag"))
    return df


def normalize_metadata_last_updated(df: pl.DataFrame) -> pl.DataFrame:
    """Cast an all-null ``metadata_last_updated`` column of another type (Int32 or Null) to the contract type; nothing else is converted.

    A column that already has the contract type, that holds a value, or that is absent is returned unchanged, so no stored timestamp is ever reinterpreted.
    """
    if METADATA_LAST_UPDATED_COLUMN not in df.columns:
        return df
    column = df.get_column(METADATA_LAST_UPDATED_COLUMN)
    if column.dtype == METADATA_LAST_UPDATED_DTYPE or column.null_count() != df.height:
        return df
    return df.with_columns(pl.col(METADATA_LAST_UPDATED_COLUMN).cast(METADATA_LAST_UPDATED_DTYPE))


def _atomic_write_parquet(df: pl.DataFrame, output_path: str, *, stage_owner=None) -> None:
    if stage_owner is None:
        tmp_path = f"{output_path}.tmp"
    else:
        from sync_outcome import owned_stage_path
        tmp_path = owned_stage_path(os.path.dirname(output_path), stage_owner, "forced")
        # Reserve the exact same-volume name exclusively; never overwrite or clean a pre-existing stage.
        with open(tmp_path, "xb"):
            pass
    try:
        df.write_parquet(tmp_path)
        os.replace(tmp_path, output_path)
    finally:
        if os.path.exists(tmp_path):
            try:
                os.remove(tmp_path)
            except OSError:
                pass


def update_ticker_metadata(symbol, metadata_root=DEFAULT_METADATA_ROOT, impute_missing=False, *, stage_owner=None):
    """Fetch metadata for a ticker and save it atomically as a canonical ``{symbol}.meta.parquet`` file."""
    canonical_symbol = validate_and_canonicalize_ticker(symbol, auto_suffix_japanese_code=True)
    if canonical_symbol is None:
        logger.error(f"Invalid ticker symbol: {symbol!r}")
        return False
    os.makedirs(metadata_root, exist_ok=True)

    logger.info(f"Fetching metadata for {canonical_symbol} (impute_missing={impute_missing})...")
    provider = StockDataProvider()
    metadata = provider.get_ticker_metadata(canonical_symbol)

    if metadata.get("status") == "ok":
        if impute_missing:
            metadata = impute_missing_metadata(metadata)
        # Check if local daily parquet exists (canonical first, dot/caret fallback) to compute accurate 52-week high/low
        daily_dir = os.path.abspath(os.path.join(metadata_root, "..", "Daily"))
        daily_parquet = resolve_parquet_path(daily_dir, canonical_symbol, ".parquet")
        if daily_parquet is not None:
            try:
                df_daily = pl.read_parquet(daily_parquet)
                if not df_daily.is_empty() and "date" in df_daily.columns:
                    max_date = df_daily["date"].max()
                    cutoff = max_date - datetime.timedelta(days=365)
                    df_year = df_daily.filter(pl.col("date") >= cutoff)
                    if not df_year.is_empty():
                        metadata["fiftyTwoWeekHigh"] = float(df_year["high"].max())
                        metadata["fiftyTwoWeekLow"] = float(df_year["low"].min())
            except Exception as e:
                logger.warning(f"Could not compute 52-week high/low from daily parquet for {canonical_symbol}: {e}")

        # Prepare data for Parquet (Strict schema compliance with C# ParquetMarketDataProvider)
        data = {
            "short_name": [metadata.get("shortName", "")],
            "long_name": [metadata.get("longName", "")],
            "region": [metadata.get("country", "")],
            "sector": [metadata.get("sector", "")],
            "industry": [metadata.get("industry", "")],
            "currency": [metadata.get("currency", "")],
            "current_price": [to_float(metadata.get("currentPrice"))],
            "last_close": [to_float(metadata.get("lastClose"))],
            
            # Fundamentals
            "return_on_equity": [to_float(metadata.get("returnOnEquity"))],
            "return_on_assets": [to_float(metadata.get("returnOnAssets"))],
            "gross_margins": [to_float(metadata.get("grossMargins"))],
            "operating_margins": [to_float(metadata.get("operatingMargins"))],
            "profit_margins": [to_float(metadata.get("profitMargins"))],
            "current_ratio": [to_float(metadata.get("currentRatio"))],
            "debt_to_equity": [to_float(metadata.get("debtToEquity"))],
            "ebitda": [to_float(metadata.get("ebitda"))],
            "free_cashflow": [to_float(metadata.get("freeCashflow"))],
            "operating_cashflow": [to_float(metadata.get("operatingCashflow"))],
            "trailing_pe": [to_float(metadata.get("trailingPE"))],
            "forward_pe": [to_float(metadata.get("forwardPE"))],
            "price_to_book": [to_float(metadata.get("priceToBook"))],
            "trailing_eps": [to_float(metadata.get("trailingEps"))],
            "forward_eps": [to_float(metadata.get("forwardEps"))],
            "book_value": [to_float(metadata.get("bookValue"))],
            "shares_outstanding": [to_float(metadata.get("sharesOutstanding"))],
            "float_shares": [to_float(metadata.get("floatShares"))],
            "short_ratio": [to_float(metadata.get("shortRatio"))],
            "short_percent_of_float": [to_float(metadata.get("shortPercentOfFloat"))],
            "held_percent_insiders": [to_float(metadata.get("heldPercentInsiders"))],
            "held_percent_institutions": [to_float(metadata.get("heldPercentInstitutions"))],
            "long_business_summary": [metadata.get("longBusinessSummary", None)],
            "full_time_employees": [to_int(metadata.get("fullTimeEmployees"))],
            "fifty_two_week_high": [to_float(metadata.get("fiftyTwoWeekHigh"))],
            "fifty_two_week_low": [to_float(metadata.get("fiftyTwoWeekLow"))],
            "revenue_growth": [to_float(metadata.get("revenueGrowth"))],
            "earnings_growth": [to_float(metadata.get("earningsGrowth"))],
            "enterprise_value": [to_float(metadata.get("enterpriseValue"))],
            "enterprise_to_ebitda": [to_float(metadata.get("enterpriseToEbitda"))],
            "beta": [to_float(metadata.get("beta"))],
            "payout_ratio": [to_float(metadata.get("payoutRatio"))],
            "dividend_rate": [to_float(metadata.get("dividendRate"))],
            "dividend_yield": [to_float(metadata.get("dividendYield"))],
            "total_debt": [to_float(metadata.get("totalDebt"))],
            "total_cash": [to_float(metadata.get("totalCash"))],
            "total_revenue": [to_float(metadata.get("totalRevenue"))],
            "market_cap": [to_float(metadata.get("marketCap"))],
            
            # Additional raw fields
            "price_to_sales_trailing_12_months": [to_float(metadata.get("priceToSalesTrailing12Months"))],
            "enterprise_to_revenue": [to_float(metadata.get("enterpriseToRevenue"))],
            "ebitda_margins": [to_float(metadata.get("ebitdaMargins"))],
            "quick_ratio": [to_float(metadata.get("quickRatio"))],
            "average_volume": [to_float(metadata.get("averageVolume"))],

            # Derived (Python writes null, C# calculates and updates dynamically on load or sync)
            "pbr_calculated": [None],
            "dividend_yield_calculated": [None],
            "earnings_yield": [None],
            "fcf_yield": [None],
            "fcf_margin": [None],
            "net_debt": [None],
            "net_debt_to_ebitda": [None],
            "dividend_coverage": [None],
            "pct_from_fifty_two_week_high": [None],
            "float_ratio": [None],
            "market_cap_per_employee": [None],
            "peg_ratio": [to_float(metadata.get("pegRatio"))],
            "operating_cash_flow_yield": [None],
            "net_cash_ratio": [None],
            "price_to_cash_flow_ratio": [None],
            "net_debt_equity_ratio": [None],
            "fifty_two_week_range_position": [None],
            "daily_turnover_rate": [None],
            "average_turnover_rate": [None],
            "daily_float_turnover_ratio": [None],
            "average_float_turnover": [None],
            
            # New yfinance metadata fields
            "quote_type": [metadata.get("quoteType", "N/A")],
            "exchange_timezone_name": [metadata.get("exchangeTimezoneName", "N/A")],
            "gmt_offset_milliseconds": [to_int(metadata.get("gmtOffSetMilliseconds"))],
            "ex_dividend_date": [to_int(metadata.get("exDividendDate"))],
            "last_fiscal_year_end": [to_int(metadata.get("lastFiscalYearEnd"))],
            "most_recent_quarter": [to_int(metadata.get("mostRecentQuarter"))],
            "target_high_price": [to_float(metadata.get("targetHighPrice"))],
            "target_low_price": [to_float(metadata.get("targetLowPrice"))],
            "target_mean_price": [to_float(metadata.get("targetMeanPrice"))],
            "target_median_price": [to_float(metadata.get("targetMedianPrice"))],
            "recommendation_key": [metadata.get("recommendationKey", "N/A")],
            "recommendation_mean": [to_float(metadata.get("recommendationMean"))],
            "number_of_analyst_opinions": [to_int(metadata.get("numberOfAnalystOpinions"))],

            # Naive UTC timestamp matching DuckDB TIMESTAMP (isAdjustedToUTC=false)
            "metadata_last_updated": [datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)]
        }
        
        df = pl.DataFrame(data, schema=PROVIDER_METADATA_SCHEMA)

        # Preserve all user-managed columns from canonical file first, or legacy dot-alias fallback
        output_path = os.path.join(metadata_root, f"{canonical_symbol}.meta.parquet")
        existing_meta_path = resolve_parquet_path(metadata_root, canonical_symbol, ".meta.parquet")
        try:
            df = preserve_user_columns(df, existing_meta_path, strict=True)
        except Exception:
            return False

        # Atomic Safe Write (write .tmp then os.replace directly; remove legacy dot file only post-commit)
        if stage_owner is None:
            _atomic_write_parquet(df, output_path)
        else:
            _atomic_write_parquet(df, output_path, stage_owner=stage_owner)
        remove_legacy_alias_file(existing_meta_path, output_path, logger)

        logger.info(f"Saved metadata for {canonical_symbol} to {output_path}")
        return True
    else:
        logger.error(f"Failed to fetch metadata for {canonical_symbol}: {metadata.get('message', 'Unknown error')}")
        return False


def _has_non_empty_value(val) -> bool:
    if val is None:
        return False
    if isinstance(val, str):
        return bool(val.strip())
    return True


def _extract_metadata_updated_epoch_ns(df: pl.DataFrame) -> int | None:
    if df.height == 0 or "metadata_last_updated" not in df.columns:
        return None
    val = df["metadata_last_updated"][0]
    if val is None:
        return None
    if isinstance(val, datetime.datetime):
        dt = val if val.tzinfo is not None else val.replace(tzinfo=datetime.timezone.utc)
        return int(dt.timestamp() * 1_000_000_000)
    if isinstance(val, datetime.date):
        dt = datetime.datetime(val.year, val.month, val.day, tzinfo=datetime.timezone.utc)
        return int(dt.timestamp() * 1_000_000_000)
    if isinstance(val, (int, float)):
        return int(val)
    return None


def _merge_metadata_frames(source_df: pl.DataFrame, source_path: str, target_df: pl.DataFrame, target_path: str) -> pl.DataFrame:
    _validate_existing_metadata_version(source_df, source_path)
    _validate_existing_metadata_version(target_df, target_path)
    src_updated = _extract_metadata_updated_epoch_ns(source_df)
    tgt_updated = _extract_metadata_updated_epoch_ns(target_df)
    src_mtime = os.stat(source_path).st_mtime_ns
    tgt_mtime = os.stat(target_path).st_mtime_ns

    if src_updated is not None and tgt_updated is not None:
        source_newer = (src_updated, src_mtime) > (tgt_updated, tgt_mtime)
    else:
        source_newer = src_mtime > tgt_mtime

    winner_df, loser_df = (source_df, target_df) if source_newer else (target_df, source_df)

    winner_short = winner_df["short_name"][0] if winner_df.height > 0 and "short_name" in winner_df.columns else None
    loser_short = loser_df["short_name"][0] if loser_df.height > 0 and "short_name" in loser_df.columns else None
    market_df = loser_df if (not _has_non_empty_value(winner_short) and _has_non_empty_value(loser_short)) else winner_df

    merged_columns: list[pl.Series] = []
    for col in market_df.columns:
        if col in PROVIDER_MANAGED_COLUMNS:
            merged_columns.append(market_df.get_column(col).head(1))

    all_user_cols: list[str] = []
    for col in list(winner_df.columns) + list(loser_df.columns):
        if col not in PROVIDER_MANAGED_COLUMNS and col not in all_user_cols:
            all_user_cols.append(col)

    for col in all_user_cols:
        w_series = winner_df.get_column(col).head(1) if col in winner_df.columns and winner_df.height > 0 else None
        l_series = loser_df.get_column(col).head(1) if col in loser_df.columns and loser_df.height > 0 else None
        w_val = w_series[0] if w_series is not None and len(w_series) > 0 else None
        chosen = w_series if (_has_non_empty_value(w_val) or l_series is None) else l_series
        if chosen is None:
            continue
        if col == "tag":
            chosen = _normalize_tag_series(chosen)
        merged_columns.append(chosen.alias(col))

    if "tag" not in [s.name for s in merged_columns]:
        merged_columns.append(pl.Series("tag", [None], dtype=pl.String))

    return normalize_metadata_last_updated(pl.DataFrame(merged_columns))


def migrate_legacy_dots(
    metadata_root: str = DEFAULT_METADATA_ROOT,
    apply: bool = False,
    merge_conflicts: bool = False,
    exclude: set[str] | None = None,
    keep_legacy_dots: bool = False,
) -> dict:
    """Scan ``metadata_root`` for legacy dotted ``.meta.parquet`` files and migrate/merge them to canonical stems."""
    summary = {
        "apply": apply,
        "migrated": 0,
        "merged": 0,
        "skipped_protected": 0,
        "skipped_excluded": 0,
        "errors": 0,
        "actions": [],
    }
    if not os.path.isdir(metadata_root):
        return summary

    exclude_set: set[str] = set()
    for item in (exclude or set()):
        cleaned = item.strip()
        if not cleaned:
            continue
        norm = canonicalize_ticker(cleaned)
        exclude_set.add(norm)
        exclude_set.add(cleaned.upper())

    suffix = ".meta.parquet"
    for filename in sorted(os.listdir(metadata_root)):
        if not filename.endswith(suffix):
            continue
        source_path = os.path.join(metadata_root, filename)
        if not os.path.isfile(source_path):
            continue
        stem = filename[: -len(suffix)]
        if "." not in stem:
            continue
        canonical = validate_and_canonicalize_ticker(stem, auto_suffix_japanese_code=False)
        if canonical is None or canonical == stem:
            continue

        if canonical in exclude_set or stem.upper() in exclude_set:
            summary["skipped_excluded"] += 1
            summary["actions"].append(("SKIP-EXCLUDED", filename, f"{canonical}{suffix}"))
            logger.info(f"[SKIP-EXCLUDED] {filename}")
            continue

        target_name = f"{canonical}{suffix}"
        target_path = os.path.join(metadata_root, target_name)
        has_conflict = os.path.exists(target_path) and os.path.normcase(os.path.abspath(target_path)) != os.path.normcase(os.path.abspath(source_path))

        if has_conflict and not merge_conflicts:
            summary["skipped_protected"] += 1
            summary["actions"].append(("SKIP-PROTECTED", filename, target_name))
            logger.info(f"[SKIP-PROTECTED] {filename} -> {target_name} (existing target protected)")
            continue

        try:
            if has_conflict:
                if apply:
                    source_df = pl.read_parquet(source_path)
                    target_df = pl.read_parquet(target_path)
                    merged_df = _merge_metadata_frames(source_df, source_path, target_df, target_path)
                    _atomic_write_parquet(merged_df, target_path)
                    if not keep_legacy_dots:
                        remove_legacy_alias_file(source_path, target_path, logger)
                summary["merged"] += 1
                summary["actions"].append(("MERGE", filename, target_name))
                logger.info(f"[MERGE{' (dry-run)' if not apply else ''}] {filename} -> {target_name}")
            else:
                if apply:
                    source_df = normalize_metadata_last_updated(pl.read_parquet(source_path))
                    if "tag" in source_df.columns and source_df.height > 0:
                        source_df = source_df.with_columns(_normalize_tag_series(source_df.get_column("tag").head(1)))
                    _atomic_write_parquet(source_df, target_path)
                    if not keep_legacy_dots:
                        remove_legacy_alias_file(source_path, target_path, logger)
                summary["migrated"] += 1
                summary["actions"].append(("MIGRATE", filename, target_name))
                logger.info(f"[MIGRATE{' (dry-run)' if not apply else ''}] {filename} -> {target_name}")
        except Exception as e:
            summary["errors"] += 1
            summary["actions"].append(("ERROR", filename, str(e)))
            logger.error(f"[ERROR] {filename}: {e}")

    return summary


def main():
    parser = argparse.ArgumentParser(description="Update ticker metadata.")
    parser.add_argument("--ticker", "-t", type=str, required=False, help="Specific ticker to update.")
    parser.add_argument("--impute-missing", action="store_true", help="Enable estimation/imputation of missing metadata indicators.")
    parser.add_argument("--migrate-legacy-dots", action="store_true", help="Scan Data/Metadata for dotted filenames and migrate to canonical '-' stems (dry-run unless --apply).")
    parser.add_argument("--apply", action="store_true", help="Apply filesystem changes for --migrate-legacy-dots (default is dry-run).")
    parser.add_argument("--merge-conflicts", action="store_true", help="Merge when both dotted and canonical files exist (default skips existing canonical files).")
    parser.add_argument("--exclude", type=str, default="", help="Comma-separated ticker stems to exclude from --migrate-legacy-dots.")
    parser.add_argument("--keep-legacy-dots", action="store_true", help="Keep original dotted files after migrating/merging.")
    args = parser.parse_args()

    if args.migrate_legacy_dots:
        if args.ticker:
            parser.error("--ticker cannot be combined with --migrate-legacy-dots.")
        excludes = {s.strip() for s in args.exclude.split(",") if s.strip()}
        result = migrate_legacy_dots(
            apply=args.apply,
            merge_conflicts=args.merge_conflicts,
            exclude=excludes,
            keep_legacy_dots=args.keep_legacy_dots,
        )
        logger.info(
            f"Legacy dot migration summary (apply={result['apply']}): "
            f"migrated={result['migrated']}, merged={result['merged']}, "
            f"skipped_protected={result['skipped_protected']}, skipped_excluded={result['skipped_excluded']}, errors={result['errors']}"
        )
        if result["errors"] > 0:
            sys.exit(1)
        return

    if not args.ticker:
        parser.error("--ticker is required unless --migrate-legacy-dots is specified.")

    canonical_symbol = validate_and_canonicalize_ticker(args.ticker, auto_suffix_japanese_code=True)
    if canonical_symbol is None:
        logger.error(f"Invalid ticker symbol: {args.ticker!r}")
        sys.exit(1)

    # An imported user series keeps the metadata the owner imported; the vendor must not overwrite it. Refused with a warning and exit code 0.
    if is_user_series(canonical_symbol, read_registry_symbols(os.path.join(DEFAULT_METADATA_ROOT, "..", "Daily"))):
        warn_protected("update_metadata.py", [canonical_symbol])
        return

    success = update_ticker_metadata(canonical_symbol, impute_missing=args.impute_missing)
    if not success:
        sys.exit(1)

if __name__ == "__main__":
    main()
