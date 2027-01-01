"""Independent golden-value generator for the DSL indicator bridge (ind_*), plan Batch R1 / R1-4.

Every indicator is written from the textbook definition and the formulas of docs/indicators_formulas.md (and its reference entries in
docs/SKILL/formula_code_reference_policy.md) ONLY. It reads no StockAnalyzer source and shares no code with it. Standard library only.
Arithmetic is decimal.Decimal with 60 significant digits (the C# engines use System.Decimal, so a bit-for-bit match is not claimed:
the C# test compares with named tolerances).

Output
  indicator_golden_cases.json   committed; read by CalculatorIndicatorGoldenTests (C#)
  a convention report (markdown, path from --report) with the recorded differences between the documented StockAnalyzer conventions
  (the PRIMARY ones, which the C# result must match) and the reference convention RC-1 (recorded only, never a pass/fail input).

Run:  python compute_indicator_golden.py [--output PATH] [--report PATH]
      python compute_indicator_golden.py --check PATH        (full exact JSON-value comparison; never writes)
The random draws are seeded; the report is written only with --report in generation mode.
Windows: use `python` (python3 is the Store stub).

PRIMARY conventions (documented in docs/indicators_formulas.md unless marked "textbook"):
  SMA   window mean, first value at index P-1.
  EMA   k = 2/(P+1); EMA[P-1] = SMA(P) (documented seed); then EMA[i] = EMA[i-1] + k (x[i] - EMA[i-1]).
  RSI   change[i] = c[i]-c[i-1]; AvgGain/AvgLoss seeded by the simple mean of the first P changes (indices 1..P), then Wilder smoothing
        ((prev*(P-1)+x)/P); RSI = 100*AG/(AG+AL) (single-division SSoT); AG+AL = 0 -> 50 (textbook neutral value). First value at index P.
  MACD  MACD = EMA(F) - EMA(S) from index S-1 (both EMAs defined); Signal = EMA(MACD, Sg) seeded by the mean of the first Sg MACD values;
        Histogram = MACD - Signal.
  BB    Middle = SMA(P); population sigma (denominator N); Upper/Lower = Middle +- k*sigma. First value at index P-1.
  ATR   TR[i] = max(H-L, |H-Cprev|, |L-Cprev|) for i >= 1 (TR[0] has no previous close and is not used); ATR seeded at index P by the
        simple mean of TR[1..P], then Wilder ((prev*(P-1)+TR)/P). docs/indicators_formulas.md says only "initial value = simple average" and
        does not name the seed index: this is the textbook (Wilder) definition, and the C# result equals it. The alternative that mirrors the
        ADX document (TR[0] = H0-L0 included, seed at index P-1) is recorded as RC-1.
  ADX   documented: TR[0] = H0-L0 included; +DM/-DM per the documented rules with DM[0] = 0; smoothed TR/DM seeded by the simple mean of
        indices 0..P-1 (DI first at index P-1) then (prev*(P-1)+x)/P; DX = 100*|+DI - -DI|/(+DI + -DI) (0 when the sum is 0);
        ADX seeded at index 2P-2 by the mean of DX[P-1..2P-2], then (prev*(P-1)+DX)/P. Outputs: ADX, +DI, -DI.
  Stoch rawK = 100*(C-LL)/(HH-LL) over K bars (HH==LL -> 50, textbook neutral); Slow %K = SMA(rawK, Smooth); Slow %D = SMA(Slow %K, D).
  OBV   OBV[0] = 0; +volume when Close rises, -volume when it falls, unchanged when equal.

RC-1 (recorded only): ATR with TR[0] = H0-L0 included and the seed at index P-1; ADX with TR from t=1 (TR[0] excluded), Wilder sums seeded over indices 1..P (DI first at index P), ADX seeded at
index 2P-1 by the mean of DX[P..2P-1]; OBV with OBV[0] = volume[0] (a constant offset V0 against the primary).
"""
import argparse
import bisect
import hashlib
import json
import math
import os
import platform
import random
import statistics
import sys
import tempfile
from decimal import Decimal, ROUND_HALF_UP, getcontext
from pathlib import Path

getcontext().prec = 60

SEED = 20261129
BAR_COUNTS = (50, 200, 512)
NON_DEFAULT_BAR_COUNT = 200
TAIL_WINDOW = 100
PRICE_START_CENTS = 10_000
PRICE_STEP_CENTS = 300
PRICE_FLOOR_CENTS = 500
SHADOW_MAX_CENTS = 99
VOLUME_MIN = 1_000
VOLUME_MAX = 99_999
OUTPUT_DECIMALS = Decimal("1e-24")
GOLDEN_PATH = Path(__file__).with_name("indicator_golden_cases.json")

ZERO = Decimal(0)
ONE = Decimal(1)
HUNDRED = Decimal(100)
FIFTY = Decimal(50)
CENT = Decimal("0.01")

# row id -> (default parameter values, non-default parameter values); None = the row has no parameters.
PARAMETERS = {
    "sma": ([20], [7]),
    "ema": ([20], [7]),
    "rsi": ([14], [7]),
    "macd": ([12, 26, 9], [5, 13, 4]),
    "bb": ([20, "2.0"], [7, "1.5"]),
    "atr": ([14], [7]),
    "adx": ([14], [7]),
    "stoch": ([14, 3, 3], [9, 4, 2]),
    "obv": ([], []),
    "wma": ([20], [7]),
    "dema": ([20], [7]),
    "tema": ([20], [7]),
    "roc": ([12], [7]),
    "mom": ([10], [7]),
    "cci": ([20], [7]),
    "willr": ([14], [7]),
    "natr": ([14], [7]),
    "dma": ([20, 5], [7, 3]),
    "gma": ([], []),
    "geometric_ma": ([20], [7]),
    "harmonic_ma": ([20], [7]),
    "kama": ([10, 2, 30], [7, 3, 20]),
    "kalman_filter": (["0.01", "0.1"], ["0.05", "0.25"]),
    "lrma": ([14], [7]),
    "lsma": ([20], [7]),
    "mcginley_dynamic": ([14, "0.6"], [7, "0.3"]),
    "smma": ([20], [7]),
    "t3": ([5, "0.7"], [7, "0.5"]),
    "tma": ([20], [7]),
    "trimmed_ma": ([20, "0.10"], [7, "0.2"]),
    "vidya": ([9, 9], [7, 7]),
    "wilder_smoothing": ([14], [7]),
    "zlema": ([20], [7]),
    "mtf_lagged_ema": ([20, 4, 1], [7, 3, 2]),
    "highest": ([20], [7]),
    "lowest": ([20], [7]),
    "price": ([], []),
    "linear_regression": ([14], [7]),
    "regression_slope": ([14], [7]),
    "cmo": ([14], [7]),
    "connors_rsi": ([3, 2, 100], [5, 3, 20]),
    "coppock_curve": ([14, 11, 10], [10, 7, 6]),
    "dpo": ([20], [7]),
    "efficiency_ratio": ([10], [7]),
    "fdi": ([30, 0], [14, 4]),
    "ppo": ([12, 26], [5, 13]),
    "price_oscillator": ([10, 20], [5, 13]),
    "psychological_line": ([12], [7]),
    "rci": ([9], [7]),
    "schaff_trend_cycle": ([10, 23, 50, 3], [6, 5, 13, 4]),
    "envelope": ([20, "0.025"], [7, "0.05"]),
    "moving_average_cross": ([10, 20], [5, 13]),
    "elder_impulse": ([13, 12, 26, 9], [9, 5, 13, 4]),
    "trix": ([15], [7]),
    "variance": ([20], [7]),
    "tsi": ([25, 13, 7], [13, 5, 4]),
    "stoch_rsi": ([14, 14, 3, 3], [5, 9, 3, 2]),
    "band_width": ([20, "2.0"], [7, "1.5"]),
    "bollinger_bands_ratio": ([20, "2.0"], [7, "1.5"]),
    "bipower_variation": ([20], [7]),
    "biweight_ma": ([20, "4.685"], [7, "3.5"]),
    "historical_volatility": ([20], [7]),
    "huber_ma": ([20, "1.345"], [7, "1.5"]),
    "ulcer_index": ([14], [7]),
    "vama": ([20], [7]),
    "variance_ratio": ([60, 5], [25, 3]),
    "winsorized_ma": ([20, "0.10"], [7, "0.2"]),
    "zscore": ([20], [7]),
    "hma": ([20], [7]),
    "mesa": (["0.5", "0.05"], ["0.4", "0.08"]),
    "polar_cycle_angular_frequency": ([14, 6, 50, "0.1", "3.0"], [16, 8, 40, "0.2", "4.0"]),
    "polar_phase": ([14, 6, 50, "0.1", "3.0"], [16, 8, 40, "0.2", "4.0"]),
    "rvi_volatility": ([10], [7]),
    "volume": ([], []),
    "volume_ma": ([20], [7]),
    "volume_roc": ([14], [7]),
    "pvt": ([], []),
    "vpt": ([], []),
    "vwma": ([20], [7]),
    "force_index": ([], []),
    "elder_force_index": ([13], [7]),
    "negative_volume_index": ([], []),
    "pvi": ([], []),
    "adl": ([], []),
    "cmf": ([20], [7]),
    "eom": ([14], [7]),
    "mfi": ([14], [7]),
    "chaikin_oscillator": ([3, 10], [5, 13]),
    "kvo": ([34, 55], [13, 34]),
    "rolling_vwap": ([20], [7]),
    "amihud_illiquidity": ([20], [7]),
    "kyles_lambda": ([20], [7]),
    "chaikin_volatility": ([10, 10], [7, 5]),
    "choppiness_index": ([14], [7]),
    "de_marker": ([14], [7]),
    "fisher_transform": ([10], [7]),
    "mass_index": ([25, 9], [10, 5]),
    "true_high": ([], []),
    "true_low": ([], []),
    "true_range": ([], []),
    "ultimate_oscillator": ([7, 14, 28], [4, 8, 16]),
    "williams_vix_fix": ([22], [7]),
    "adxr": ([14, 14], [7, 7]),
    "acceleration_oscillator": ([5, 34, 5], [3, 13, 4]),
    "awesome_oscillator": ([5, 34], [3, 13]),
    "darvas_box_signal": ([20, 3], [7, 2]),
    "expected_move": ([14, "1.0"], [7, "1.5"]),
    "frama": ([16], [8]),
    "polar_amplitude_ratio": ([14, 14, 6, 50], [7, 16, 8, 40]),
    "smi": ([14, 5, 3], [7, 4, 2]),
    "super_trend": ([10, "3.0"], [7, "2.0"]),
    "vortex_signal": ([14], [7]),
    "aroon": ([25], [7]),
    "chandelier_exit": ([22, "3.0"], [7, "2.0"]),
    "dmi": ([14], [7]),
    "donchian": ([20], [7]),
    "elder_ray": ([13], [7]),
    "vortex": ([14], [7]),
    "ichimoku": ([9, 26, 52], [5, 13, 26]),
    "keltner": ([20, 10, "2.0"], [9, 7, "2.0"]),
    "murrey_math": ([64], [7]),
    "parabolic_sar": (["0.02", "0.02", "0.2"], ["0.03", "0.03", "0.3"]),
    "prime_number_bands": ([8, "10.0"], [7, "5.0"]),
    "prime_number_oscillator": (["10.0", 2, 5, "0.0"], ["5.0", 3, 7, "0.5"]),
    "bop": ([], []),
    "qstick": ([8], [7]),
    "rvi": ([10], [7]),
    "garman_klass_volatility": ([1, 0, 252], [7, 1, 52]),
    "rogers_satchell_volatility": ([20, 0, 252], [7, 1, 52]),
    "yang_zhang_volatility": ([20], [7]),
    "alma": ([9, "0.85", "6.0"], [7, "0.5", "4.0"]),
    "bsma": ([14, 3, "0.85", "6.0"], [7, 2, "0.5", "4.0"]),
    "clothoid_moving_average": ([20, "0.85", "6.0"], [7, "0.5", "4.0"]),
    "clothoid_oscillator": ([14, "1.5", 9], [7, "0.8", 4]),
    "jma": ([7, "0.0"], [7, "50.0"]),
    "ma_deviation_rate": ([25, 7], [7, 2]),
    "kurtosis": ([30, 1], [10, 0]),
    "skewness": ([30, 1], [10, 0]),
    "skewness_kurtosis": ([30, 1], [10, 0]),
    "standard_deviation": ([20, 1], [7, 0]),
    "cvar": ([20, "0.95"], [7, "0.90"]),
    "cornish_fisher_var": ([30, "0.95"], [10, "0.90"]),
    "downside_deviation": ([20, "0.0"], [7, "0.001"]),
    "parkinson_volatility": ([20, 0, 252], [7, 1, 52]),
    "rolling_max_drawdown": ([60, 1], [7, 0]),
    "rolling_sharpe": ([20, 0, 0, 252, "0.0"], [7, 1, 1, 52, "0.03"]),
    "var": ([20, "0.95"], [7, "0.90"]),
    "hilbert_sine": ([14, 6, 50, "0.1", "3.0"], [16, 8, 40, "0.2", "4.0"]),
    "hilbert_transform": ([14, 6, 50, "0.1", "3.0"], [16, 8, 40, "0.2", "4.0"]),
    "hilbert_trendline": ([14, 6, 50, "0.1", "3.0", 1], [16, 8, 40, "0.2", "4.0", 0]),
    "quantile_bands": ([20, "0.75", "0.25"], [7, "0.80", "0.20"]),
    "vwap": ([], []),
    "anchored_vwap": ([0], [10]),
    "classic_pivot_points": ([], []),
    "pivot_points_advanced": ([0], [3]),
    "kagi": ([1, "1.0", 14], [0, "2.0", 7]),
    "point_and_figure": ([1, "1.0", 3], [0, "2.0", 2]),
    "renko": ([1, "1.0", 2], [0, "2.0", 3]),
    "three_line_break": ([3, "0.0"], [2, "0.5"]),
    "fft_cycle": ([64], [20]),
    "fft_trend_filter": ([64, 4], [20, 3]),
    "fourier_transform": ([20], [10]),
    "ifft_band_pass_filter": ([64, 2], [20, 1]),
    "ifft_instantaneous_amplitude": ([64], [20]),
    "ifft_instantaneous_phase": ([64, "45.0"], [20, "90.0"]),
    "ssa": ([64, 20, 2, 0, 2], [20, 8, 3, 1, 0]),
    "ssa_cycle": ([64, 20, "0.25"], [20, 8, "0.35"]),
    "ssa_entropy": ([64, 20, 0], [20, 8, 1]),
    "ssa_residual_band": ([64, 20, 2, "2.0", 0], [20, 8, 3, "2.0", 1]),
    "ssa_snr": ([64, 20, 2, "10.0", "3.0"], [20, 8, 3, "15.0", "5.0"]),
    "adaptive_rsi": ([64, 14, 5, 50], [20, 16, 8, 40]),
    "autocorrelation": ([30, 0, 5, 50, 0], [10, 2, 4, 15, 1]),
    "hilbert_trend_mode": ([14, 6, 50, 10, "15.0", 1], [16, 8, 40, 12, "20.0", 0]),
    "pacf": ([50, 1, 0], [10, 2, 1]),
    "ssa_anomaly": ([40, 15, 2, 1, 0], [20, 8, 3, 1, 1]),
    "ssa_squeeze": ([64, 20, 2], [20, 8, 3]),
    "adf_stationarity": ([60, 1, 1], [20, 2, 0]),
    "entropy": ([30, 10, 3, 2, "0.2"], [28, 8, 4, 1, "0.25"]),
    "hurst_exponent": ([100, 0, 5], [32, 4, 4]),
    "jarque_bera": ([60, "0.05", 1], [10, "0.2", 0]),
    "kpss_stationarity": ([60, 0], [8, 1]),
    "ljung_box_q": ([60, 10, "0.05"], [20, 15, "0.2"]),
    "kl_divergence": ([20, 60, 1, 10], [7, 15, 0, 8]),
    "ks_two_sample_test": ([20, 60, 0], [7, 15, 1]),
    "mann_whitney_u_test": ([20, 60, 0], [7, 10, 1]),
    "one_sample_t_test": ([30, 0, "0"], [7, 1, "0.01"]),
    "two_sample_t_test": ([20, 60, 0], [7, 15, 1]),
    "frechet_oscillator": ([20, 10], [7, 2]),
    "structural_dtw": ([14, 14, 3], [7, 2, 1]),
    "arima": ([1, 1, 1, 30, 0, 20], [2, 0, 1, 16, 0, 10]),
    "bocpd": (["100.0", 150, 50, "0.5", "4.0"], ["50.0", 40, 25, "0.4", "3.0"]),
    "egarch": ([250, 20, 1, 1, 1000, "50.0"], [50, 10, 2, 2, 200, "25.0"]),
    "garch11": ([250, 20, 1000, 0, 0, 252], [50, 10, 200, 1, 1, 52]),
    "har_rv": ([60, 0], [20, 1]),
    "hidden_markov_model": ([2, 100, 30, "0.0001"], [3, 25, 20, "0.01"]),
    "nonlinear_regression": ([30, 0], [7, 1]),
    "polynomial_regression": ([30, 2, 0], [10, 3, 2]),
    "theil_sen_regression": ([20, "2.0", 0], [7, "1.5", 1]),
    "kst": ([10, 15, 20, 30, 9], [5, 7, 9, 11, 4]),
    "granville_law": ([200, 5, "10.0"], [15, 3, "5.0"]),
    "volume_profile_levels": ([200, 50], [7, 20]),
    "candle_advance_block": ([], []),
    "candle_bearish_abandoned_baby": ([], []),
    "candle_bearish_gap_three_methods": ([], []),
    "candle_bearish_harami": ([], []),
    "candle_bearish_kicking": ([], []),
    "candle_bearish_marubozu": ([], []),
    "candle_bearish_side_by_side_white_lines": ([], []),
    "candle_bearish_tasuki_gap": ([], []),
    "candle_bearish_three_line_strike": ([], []),
    "candle_bullish_abandoned_baby": ([], []),
    "candle_bullish_breakaway": ([], []),
    "candle_bullish_gap_three_methods": ([], []),
    "candle_bullish_harami": ([], []),
    "candle_bullish_kicking": ([], []),
    "candle_bullish_marubozu": ([], []),
    "candle_bullish_side_by_side_white_lines": ([], []),
    "candle_bullish_tasuki_gap": ([], []),
    "candle_bullish_three_line_strike": ([], []),
    "candle_concealing_baby_swallow": ([], []),
    "candle_cross_doji": ([], []),
    "candle_dark_cloud_cover": ([], []),
    "candle_deliberation": ([], []),
    "candle_dragonfly_doji": ([], []),
    "candle_evening_star": ([], []),
    "candle_gravestone_doji": ([], []),
    "candle_hammer": ([], []),
    "candle_hanging_man": ([], []),
    "candle_homing_pigeon": ([], []),
    "candle_identical_three_crows": ([], []),
    "candle_inverted_hammer": ([], []),
    "candle_ladder_bottom": ([], []),
    "candle_mat_hold": ([], []),
    "candle_morning_star": ([], []),
    "candle_piercing_line": ([], []),
    "candle_shooting_star": ([], []),
    "candle_stick_sandwich": ([], []),
    "candle_three_black_crows": ([], []),
    "candle_three_white_soldiers": ([], []),
    "candle_bearish_breakaway": ([], []),
    "candle_bearish_engulfing": ([], []),
    "candle_bullish_engulfing": ([], []),
    "candle_falling_three_methods": ([], []),
    "candle_rising_three_methods": ([], []),
    "granville_buy_signal": ([200, 5], [15, 3]),
    "granville_sell_signal": ([200, 5], [15, 3]),
    "market_structure_bos": (["5.0", "1.5"], ["2.0", "0.5"]),
    "market_structure_choch": (["5.0", "1.5"], ["2.0", "0.5"]),
    "market_structure_hh_hl": (["3.0", "1.5", "0.5"], ["2.0", "0.5", "0.2"]),
    "market_structure_ll_lh": (["3.0", "1.5", "0.5"], ["2.0", "0.5", "0.2"]),
    "pattern_double_top_bottom": (["3.0"], ["2.0"]),
    "pattern_flag": (["8.0"], ["4.0"]),
    "pattern_head_and_shoulders": (["3.0"], ["2.0"]),
    "elliott_wave_corrective": (["5.0", "1.5"], ["2.0", "0.5"]),
    "elliott_wave_impulse": (["5.0", "1.5"], ["2.0", "0.5"]),
    "harmonic_bat": (["2.0", "0.50"], ["1.5", "0.25"]),
    "harmonic_butterfly": (["2.0", "0.50"], ["1.5", "0.25"]),
    "harmonic_gartley": (["2.0", "0.50"], ["1.5", "0.25"]),
    "smc_market_structure_shift": (["5.0", "1.50"], ["2.0", "1.20"]),
    "smc_liquidity_sweep": (["5.0", 2], ["2.0", 3]),
    "smc_order_block": (["5.0", 0], ["2.0", 1]),
    "smc_breaker_block": (["5.0", 0], ["2.0", 1]),
    "smc_fair_value_gap": (["0.20", 0], ["0.50", 1]),
    "smc_inversion_fvg": (["0.20", 0], ["0.50", 1]),
}
OUTPUT_COUNTS = {
    "sma": 1,
    "ema": 1,
    "rsi": 1,
    "macd": 3,
    "bb": 3,
    "atr": 1,
    "adx": 3,
    "stoch": 2,
    "obv": 1,
    "wma": 1,
    "dema": 1,
    "tema": 1,
    "roc": 1,
    "mom": 1,
    "cci": 1,
    "willr": 1,
    "natr": 1,
    "dma": 1,
    "gma": 12,
    "geometric_ma": 1,
    "harmonic_ma": 1,
    "kama": 1,
    "kalman_filter": 1,
    "lrma": 1,
    "lsma": 1,
    "mcginley_dynamic": 1,
    "smma": 1,
    "t3": 1,
    "tma": 1,
    "trimmed_ma": 1,
    "vidya": 1,
    "wilder_smoothing": 1,
    "zlema": 1,
    "mtf_lagged_ema": 1,
    "highest": 1,
    "lowest": 1,
    "price": 1,
    "linear_regression": 1,
    "regression_slope": 1,
    "cmo": 1,
    "connors_rsi": 1,
    "coppock_curve": 1,
    "dpo": 1,
    "efficiency_ratio": 1,
    "fdi": 1,
    "ppo": 1,
    "price_oscillator": 1,
    "psychological_line": 1,
    "rci": 1,
    "schaff_trend_cycle": 1,
    "envelope": 3,
    "moving_average_cross": 2,
    "elder_impulse": 1,
    "trix": 1,
    "variance": 1,
    "tsi": 3,
    "stoch_rsi": 2,
    "band_width": 1,
    "bollinger_bands_ratio": 1,
    "bipower_variation": 4,
    "biweight_ma": 1,
    "historical_volatility": 1,
    "huber_ma": 1,
    "ulcer_index": 1,
    "vama": 1,
    "variance_ratio": 4,
    "winsorized_ma": 1,
    "zscore": 1,
    "hma": 1,
    "mesa": 2,
    "polar_cycle_angular_frequency": 3,
    "polar_phase": 4,
    "rvi_volatility": 1,
    "volume": 1,
    "volume_ma": 1,
    "volume_roc": 1,
    "pvt": 1,
    "vpt": 1,
    "vwma": 1,
    "force_index": 1,
    "elder_force_index": 1,
    "negative_volume_index": 1,
    "pvi": 1,
    "adl": 1,
    "cmf": 1,
    "eom": 1,
    "mfi": 1,
    "chaikin_oscillator": 1,
    "kvo": 3,
    "rolling_vwap": 1,
    "amihud_illiquidity": 1,
    "kyles_lambda": 1,
    "chaikin_volatility": 1,
    "choppiness_index": 1,
    "de_marker": 1,
    "fisher_transform": 2,
    "mass_index": 1,
    "true_high": 1,
    "true_low": 1,
    "true_range": 1,
    "ultimate_oscillator": 1,
    "williams_vix_fix": 1,
    "adxr": 1,
    "acceleration_oscillator": 1,
    "awesome_oscillator": 1,
    "darvas_box_signal": 1,
    "expected_move": 1,
    "frama": 1,
    "polar_amplitude_ratio": 1,
    "smi": 2,
    "super_trend": 1,
    "vortex_signal": 1,
    "aroon": 3,
    "chandelier_exit": 2,
    "dmi": 3,
    "donchian": 4,
    "elder_ray": 3,
    "vortex": 3,
    "ichimoku": 4,
    "keltner": 3,
    "murrey_math": 10,
    "parabolic_sar": 2,
    "prime_number_bands": 3,
    "prime_number_oscillator": 1,
    "bop": 1,
    "qstick": 1,
    "rvi": 2,
    "garman_klass_volatility": 1,
    "rogers_satchell_volatility": 1,
    "yang_zhang_volatility": 1,
    "alma": 1,
    "bsma": 1,
    "clothoid_moving_average": 3,
    "clothoid_oscillator": 4,
    "jma": 1,
    "ma_deviation_rate": 1,
    "kurtosis": 1,
    "skewness": 1,
    "skewness_kurtosis": 2,
    "standard_deviation": 1,
    "cvar": 1,
    "cornish_fisher_var": 3,
    "downside_deviation": 4,
    "parkinson_volatility": 1,
    "rolling_max_drawdown": 1,
    "rolling_sharpe": 1,
    "var": 1,
    "hilbert_sine": 3,
    "hilbert_transform": 3,
    "hilbert_trendline": 1,
    "quantile_bands": 5,
    "vwap": 1,
    "anchored_vwap": 1,
    "classic_pivot_points": 7,
    "pivot_points_advanced": 7,
    "kagi": 2,
    "point_and_figure": 3,
    "renko": 3,
    "three_line_break": 2,
    "fft_cycle": 3,
    "fft_trend_filter": 1,
    "fourier_transform": 1,
    "ifft_band_pass_filter": 1,
    "ifft_instantaneous_amplitude": 1,
    "ifft_instantaneous_phase": 6,
    "ssa": 1,
    "ssa_cycle": 5,
    "ssa_entropy": 1,
    "ssa_residual_band": 4,
    "ssa_snr": 4,
    "adaptive_rsi": 2,
    "autocorrelation": 3,
    "hilbert_trend_mode": 1,
    "pacf": 3,
    "ssa_anomaly": 4,
    "ssa_squeeze": 3,
    "adf_stationarity": 4,
    "entropy": 3,
    "hurst_exponent": 5,
    "jarque_bera": 3,
    "kpss_stationarity": 3,
    "ljung_box_q": 3,
    "kl_divergence": 1,
    "ks_two_sample_test": 2,
    "mann_whitney_u_test": 2,
    "one_sample_t_test": 2,
    "two_sample_t_test": 2,
    "frechet_oscillator": 1,
    "structural_dtw": 1,
    "arima": 1,
    "bocpd": 5,
    "egarch": 1,
    "garch11": 1,
    "har_rv": 4,
    "hidden_markov_model": 1,
    "nonlinear_regression": 3,
    "polynomial_regression": 1,
    "theil_sen_regression": 5,
    "kst": 2,
    "granville_law": 2,
    "volume_profile_levels": 3,
    "candle_advance_block": 1,
    "candle_bearish_abandoned_baby": 1,
    "candle_bearish_gap_three_methods": 1,
    "candle_bearish_harami": 1,
    "candle_bearish_kicking": 1,
    "candle_bearish_marubozu": 1,
    "candle_bearish_side_by_side_white_lines": 1,
    "candle_bearish_tasuki_gap": 1,
    "candle_bearish_three_line_strike": 1,
    "candle_bullish_abandoned_baby": 1,
    "candle_bullish_breakaway": 1,
    "candle_bullish_gap_three_methods": 1,
    "candle_bullish_harami": 1,
    "candle_bullish_kicking": 1,
    "candle_bullish_marubozu": 1,
    "candle_bullish_side_by_side_white_lines": 1,
    "candle_bullish_tasuki_gap": 1,
    "candle_bullish_three_line_strike": 1,
    "candle_concealing_baby_swallow": 1,
    "candle_cross_doji": 1,
    "candle_dark_cloud_cover": 1,
    "candle_deliberation": 1,
    "candle_dragonfly_doji": 1,
    "candle_evening_star": 1,
    "candle_gravestone_doji": 1,
    "candle_hammer": 1,
    "candle_hanging_man": 1,
    "candle_homing_pigeon": 1,
    "candle_identical_three_crows": 1,
    "candle_inverted_hammer": 1,
    "candle_ladder_bottom": 1,
    "candle_mat_hold": 1,
    "candle_morning_star": 1,
    "candle_piercing_line": 1,
    "candle_shooting_star": 1,
    "candle_stick_sandwich": 1,
    "candle_three_black_crows": 1,
    "candle_three_white_soldiers": 1,
    "candle_bearish_breakaway": 1,
    "candle_bearish_engulfing": 1,
    "candle_bullish_engulfing": 1,
    "candle_falling_three_methods": 1,
    "candle_rising_three_methods": 1,
    "granville_buy_signal": 6,
    "granville_sell_signal": 6,
    "market_structure_bos": 4,
    "market_structure_choch": 4,
    "market_structure_hh_hl": 1,
    "market_structure_ll_lh": 1,
    "pattern_double_top_bottom": 4,
    "pattern_flag": 4,
    "pattern_head_and_shoulders": 4,
    "elliott_wave_corrective": 4,
    "elliott_wave_impulse": 4,
    "harmonic_bat": 4,
    "harmonic_butterfly": 4,
    "harmonic_gartley": 4,
    "smc_market_structure_shift": 4,
    "smc_liquidity_sweep": 4,
    "smc_order_block": 4,
    "smc_breaker_block": 4,
    "smc_fair_value_gap": 4,
    "smc_inversion_fvg": 4,
}


def dec(value):
    return Decimal(str(value))


# ----------------------------------------------------------------------------------------------------------------- inputs
def make_inputs(count, rng):
    cents = PRICE_START_CENTS
    open_prices, close, high, low, volume = [], [], [], [], []
    for _ in range(count):
        opened = cents
        cents = max(PRICE_FLOOR_CENTS, cents + rng.randint(-PRICE_STEP_CENTS, PRICE_STEP_CENTS))
        high_cents = max(opened, cents) + rng.randint(0, SHADOW_MAX_CENTS)
        low_cents = max(PRICE_FLOOR_CENTS // 2, min(opened, cents) - rng.randint(0, SHADOW_MAX_CENTS))
        open_prices.append(Decimal(opened) * CENT)
        close.append(Decimal(cents) * CENT)
        high.append(Decimal(high_cents) * CENT)
        low.append(Decimal(low_cents) * CENT)
        volume.append(Decimal(rng.randint(VOLUME_MIN, VOLUME_MAX)))
    return {"open": open_prices, "close": close, "high": high, "low": low, "volume": volume}


# ------------------------------------------------------------------------------------------------------------ primitives
def sma_of(values, period):
    out = [None] * len(values)
    for i in range(period - 1, len(values)):
        window = values[i - period + 1 : i + 1]
        if any(v is None for v in window):
            continue
        out[i] = sum(window, ZERO) / period
    return out


def seeded_ema(values, period):
    """EMA over a series whose valid values start at the first non-None entry; seeded by the mean of the first `period` valid values."""
    out = [None] * len(values)
    first = next((i for i, v in enumerate(values) if v is not None), None)
    if first is None or first + period > len(values):
        return out
    k = Decimal(2) / (period + 1)
    seed_index = first + period - 1
    out[seed_index] = sum(values[first : seed_index + 1], ZERO) / period
    for i in range(seed_index + 1, len(values)):
        out[i] = out[i - 1] + k * (values[i] - out[i - 1])
    return out


def wilder(values, period, first_index):
    """Wilder smoothing seeded at first_index+period-1 by the mean of values[first_index .. first_index+period-1]."""
    out = [None] * len(values)
    seed_index = first_index + period - 1
    if seed_index >= len(values):
        return out
    out[seed_index] = sum(values[first_index : seed_index + 1], ZERO) / period
    for i in range(seed_index + 1, len(values)):
        out[i] = (out[i - 1] * (period - 1) + values[i]) / period
    return out


# -------------------------------------------------------------------------------------------------------------- indicators
def ind_sma(inp, period):
    return [sma_of(inp["close"], period)]


def ind_ema(inp, period):
    return [seeded_ema(inp["close"], period)]


def ind_rsi(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n <= period:
        return [out]
    gains = [ZERO] * n
    losses = [ZERO] * n
    for i in range(1, n):
        change = close[i] - close[i - 1]
        gains[i] = change if change > 0 else ZERO
        losses[i] = -change if change < 0 else ZERO
    avg_gain = wilder(gains, period, 1)
    avg_loss = wilder(losses, period, 1)
    for i in range(period, n):
        total = avg_gain[i] + avg_loss[i]
        out[i] = FIFTY if total == 0 else HUNDRED * avg_gain[i] / total
    return [out]


def ind_macd(inp, fast, slow, signal):
    close = inp["close"]
    ema_fast = seeded_ema(close, fast)
    ema_slow = seeded_ema(close, slow)
    macd = [None if (a is None or b is None) else a - b for a, b in zip(ema_fast, ema_slow)]
    sig = seeded_ema(macd, signal)
    hist = [None if (m is None or s is None) else m - s for m, s in zip(macd, sig)]
    return [macd, sig, hist]


def ind_bb(inp, period, multiplier):
    close = inp["close"]
    n = len(close)
    middle = sma_of(close, period)
    upper = [None] * n
    lower = [None] * n
    for i in range(period - 1, n):
        window = close[i - period + 1 : i + 1]
        variance = sum(((v - middle[i]) ** 2 for v in window), ZERO) / period
        sigma = variance.sqrt()
        upper[i] = middle[i] + multiplier * sigma
        lower[i] = middle[i] - multiplier * sigma
    return [middle, upper, lower]


def true_range(high, low, close, include_first):
    n = len(close)
    tr = [None] * n
    if include_first:
        tr[0] = high[0] - low[0]
    for i in range(1, n):
        tr[i] = max(high[i] - low[i], abs(high[i] - close[i - 1]), abs(low[i] - close[i - 1]))
    return tr


def ind_atr(inp, period):
    tr = true_range(inp["high"], inp["low"], inp["close"], False)
    return [wilder(tr, period, 1)]


def ind_atr_rc1(inp, period):
    tr = true_range(inp["high"], inp["low"], inp["close"], True)
    return [wilder(tr, period, 0)]


def directional_movement(high, low):
    n = len(high)
    plus = [ZERO] * n
    minus = [ZERO] * n
    for i in range(1, n):
        up = high[i] - high[i - 1]
        down = low[i - 1] - low[i]
        if up > down and up > 0:
            plus[i] = up
        if down > up and down > 0:
            minus[i] = down
    return plus, minus


def adx_from(tr, plus_dm, minus_dm, period, first_index):
    """DI seeded over tr[first_index..first_index+P-1]; ADX seeded P DX values later. Returns [ADX, +DI, -DI]."""
    n = len(tr)
    di_index = first_index + period - 1
    adx_index = di_index + period - 1
    adx = [None] * n
    pdi = [None] * n
    mdi = [None] * n
    if di_index >= n:
        return [adx, pdi, mdi]
    s_tr = wilder(tr, period, first_index)
    s_p = wilder(plus_dm, period, first_index)
    s_m = wilder(minus_dm, period, first_index)
    dx = [None] * n
    for i in range(di_index, n):
        pdi[i] = HUNDRED * s_p[i] / s_tr[i] if s_tr[i] != 0 else ZERO
        mdi[i] = HUNDRED * s_m[i] / s_tr[i] if s_tr[i] != 0 else ZERO
        total = pdi[i] + mdi[i]
        dx[i] = HUNDRED * abs(pdi[i] - mdi[i]) / total if total != 0 else ZERO
    if adx_index < n:
        adx[adx_index] = sum(dx[di_index : adx_index + 1], ZERO) / period
        for i in range(adx_index + 1, n):
            adx[i] = (adx[i - 1] * (period - 1) + dx[i]) / period
    return [adx, pdi, mdi]


def ind_adx(inp, period):
    plus_dm, minus_dm = directional_movement(inp["high"], inp["low"])
    tr = true_range(inp["high"], inp["low"], inp["close"], True)
    return adx_from(tr, plus_dm, minus_dm, period, 0)


def ind_adx_rc1(inp, period):
    plus_dm, minus_dm = directional_movement(inp["high"], inp["low"])
    tr = true_range(inp["high"], inp["low"], inp["close"], False)
    return adx_from(tr, plus_dm, minus_dm, period, 1)


def ind_stoch(inp, k_period, d_period, smooth):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    raw = [None] * n
    for i in range(k_period - 1, n):
        highest = max(high[i - k_period + 1 : i + 1])
        lowest = min(low[i - k_period + 1 : i + 1])
        raw[i] = FIFTY if highest == lowest else HUNDRED * (close[i] - lowest) / (highest - lowest)
    slow_k = sma_of(raw, smooth)
    slow_d = sma_of(slow_k, d_period)
    return [slow_k, slow_d]


def obv_series(inp, first_value):
    close, volume = inp["close"], inp["volume"]
    out = [first_value]
    for i in range(1, len(close)):
        if close[i] > close[i - 1]:
            out.append(out[-1] + volume[i])
        elif close[i] < close[i - 1]:
            out.append(out[-1] - volume[i])
        else:
            out.append(out[-1])
    return out


def ind_obv(inp):
    return [obv_series(inp, ZERO)]


def ind_obv_rc1(inp):
    return [obv_series(inp, inp["volume"][0])]


def ind_wma(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    weight_sum = Decimal(period * (period + 1) // 2)
    for i in range(period - 1, n):
        weighted = sum((close[i - j] * (period - j) for j in range(period)), ZERO)
        out[i] = weighted / weight_sum
    return [out]


def ind_dema(inp, period):
    close = inp["close"]
    ema1 = seeded_ema(close, period)
    ema2 = seeded_ema(ema1, period)
    return [[None if (a is None or b is None) else Decimal(2) * a - b for a, b in zip(ema1, ema2)]]


def ind_tema(inp, period):
    close = inp["close"]
    ema1 = seeded_ema(close, period)
    ema2 = seeded_ema(ema1, period)
    ema3 = seeded_ema(ema2, period)
    return [
        [
            None if (a is None or b is None or c is None) else Decimal(3) * a - Decimal(3) * b + c
            for a, b, c in zip(ema1, ema2, ema3)
        ]
    ]


def ind_roc(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    for i in range(period, n):
        prev = close[i - period]
        out[i] = ZERO if prev == ZERO else ((close[i] - prev) / prev) * HUNDRED
    return [out]


def ind_mom(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    for i in range(period, n):
        out[i] = close[i] - close[i - period]
    return [out]


def ind_cci(inp, period):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    tp = [(high[i] + low[i] + close[i]) / Decimal(3) for i in range(n)]
    out = [None] * n
    scale = Decimal("0.015")
    for i in range(period - 1, n):
        window = tp[i - period + 1 : i + 1]
        sma_tp = sum(window, ZERO) / period
        mean_dev = sum((abs(v - sma_tp) for v in window), ZERO) / period
        out[i] = ZERO if mean_dev == ZERO else (tp[i] - sma_tp) / (scale * mean_dev)
    return [out]


def ind_willr(inp, period):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    out = [None] * n
    for i in range(period - 1, n):
        hh = max(high[i - period + 1 : i + 1])
        ll = min(low[i - period + 1 : i + 1])
        out[i] = -FIFTY if hh == ll else ((hh - close[i]) / (hh - ll)) * (-HUNDRED)
    return [out]


def ind_natr(inp, period):
    close = inp["close"]
    atr = ind_atr(inp, period)[0]
    return [[None if (atr[i] is None or close[i] == ZERO) else (atr[i] / close[i]) * HUNDRED for i in range(len(close))]]


def ind_natr_rc1(inp, period):
    close = inp["close"]
    atr = ind_atr_rc1(inp, period)[0]
    return [[None if (atr[i] is None or close[i] == ZERO) else (atr[i] / close[i]) * HUNDRED for i in range(len(close))]]


def ind_dma(inp, period, displacement):
    sma = sma_of(inp["close"], period)
    n = len(sma)
    out = [None] * n
    for i in range(n):
        src = i - displacement
        if 0 <= src < n:
            out[i] = sma[src]
    return [out]


def ind_gma(inp):
    close = inp["close"]
    periods = (3, 5, 8, 10, 12, 15, 30, 35, 40, 45, 50, 60)
    return [seeded_ema(close, p) for p in periods]


def ind_geometric_ma(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    for i in range(period - 1, n):
        window = close[i - period + 1 : i + 1]
        if any(v <= ZERO for v in window):
            continue
        out[i] = (sum((v.ln() for v in window), ZERO) / Decimal(period)).exp()
    return [out]


def ind_harmonic_ma(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    for i in range(period - 1, n):
        window = close[i - period + 1 : i + 1]
        if any(v <= ZERO for v in window):
            continue
        out[i] = Decimal(period) / sum((ONE / v for v in window), ZERO)
    return [out]


def ind_kama(inp, period, fast_period, slow_period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n <= period:
        return [out]
    if fast_period >= slow_period:
        fast_period = max(1, slow_period - 1)
    fast_sc = Decimal(2) / Decimal(fast_period + 1)
    slow_sc = Decimal(2) / Decimal(slow_period + 1)
    prev_kama = sum(close[:period], ZERO) / Decimal(period)
    for i in range(period, n):
        volatility = sum((abs(close[k] - close[k - 1]) for k in range(i - period + 1, i + 1)), ZERO)
        change = abs(close[i] - close[i - period])
        er = ZERO if volatility <= ZERO else min(ONE, change / volatility)
        sc = er * (fast_sc - slow_sc) + slow_sc
        prev_kama = prev_kama + (sc * sc) * (close[i] - prev_kama)
        out[i] = prev_kama
    return [out]


def ind_kalman_filter(inp, q, r):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n == 0:
        return [out]
    x = close[0]
    p = ONE
    out[0] = x
    for i in range(1, n):
        p = p + q
        k = p / (p + r)
        x = x + k * (close[i] - x)
        p = (ONE - k) * p
        out[i] = x
    return [out]


def ind_lrma(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if period <= 1:
        return [out]
    for i in range(period - 1, n):
        sx = sy = sxy = sx2 = ZERO
        for j in range(period):
            x = Decimal(j)
            y = close[i - j]
            sx += x
            sy += y
            sxy += x * y
            sx2 += x * x
        p_dec = Decimal(period)
        denom = p_dec * sx2 - sx * sx
        if denom != ZERO:
            b = (p_dec * sxy - sx * sy) / denom
            out[i] = (sy - b * sx) / p_dec
    return [out]


def ind_mcginley_dynamic(inp, period, constant):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < period:
        return [out]
    md = sum(close[:period], ZERO) / Decimal(period)
    out[period - 1] = md
    for i in range(period, n):
        r = close[i] / md
        den = max(ONE, constant * Decimal(period) * (r ** 4))
        md = md + (close[i] - md) / den
        out[i] = md
    return [out]


def ind_smma(inp, period):
    close = inp["close"]
    return [wilder(close, period, 0)]


def ind_t3(inp, period, v):
    close = inp["close"]
    e1 = seeded_ema(close, period)
    e2 = seeded_ema(e1, period)
    e3 = seeded_ema(e2, period)
    e4 = seeded_ema(e3, period)
    e5 = seeded_ema(e4, period)
    e6 = seeded_ema(e5, period)
    v2 = v * v
    v3 = v2 * v
    c1 = -v3
    c2 = Decimal(3) * v2 + Decimal(3) * v3
    c3 = Decimal(-6) * v2 - Decimal(3) * v - Decimal(3) * v3
    c4 = ONE + Decimal(3) * v + v3 + Decimal(3) * v2
    out = [
        None if e6[i] is None else c1 * e6[i] + c2 * e5[i] + c3 * e4[i] + c4 * e3[i]
        for i in range(len(close))
    ]
    return [out]


def ind_tma(inp, period):
    close = inp["close"]
    n1 = period // 2 if period % 2 == 0 else (period + 1) // 2
    n2 = (period // 2) + 1
    sma1 = sma_of(close, n1)
    sma2 = sma_of(sma1, n2)
    return [sma2]


def ind_trimmed_ma(inp, period, alpha):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    trim = int((alpha * Decimal(period)).to_integral_value(rounding="ROUND_FLOOR"))
    kept = period - 2 * trim
    for i in range(period - 1, n):
        window = sorted(close[i - period + 1 : i + 1])
        out[i] = sum(window[trim : period - trim], ZERO) / Decimal(kept)
    return [out]


def ind_vidya(inp, smooth_period, cmo_period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n <= cmo_period:
        return [out]
    k = Decimal(2) / Decimal(smooth_period + 1)
    prev_vidya = sum(close[:cmo_period], ZERO) / Decimal(cmo_period)
    for i in range(cmo_period, n):
        up_sum = ZERO
        dn_sum = ZERO
        for j in range(i - cmo_period + 1, i + 1):
            chg = close[j] - close[j - 1]
            if chg > ZERO:
                up_sum += chg
            elif chg < ZERO:
                dn_sum += -chg
        denom = up_sum + dn_sum
        abs_cmo = ZERO if denom <= ZERO else min(ONE, abs((up_sum - dn_sum) / denom))
        alpha = k * abs_cmo
        prev_vidya = alpha * close[i] + (ONE - alpha) * prev_vidya
        out[i] = prev_vidya
    return [out]


def ind_zlema(inp, period):
    close = inp["close"]
    n = len(close)
    lag = (period - 1) // 2
    ema_data = [close[i] if i < lag else Decimal(2) * close[i] - close[i - lag] for i in range(n)]
    return [seeded_ema(ema_data, period)]


def ind_mtf_lagged_ema(inp, period, multiplier, lag):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < period * multiplier:
        return [out]
    htf = [close[j + multiplier - 1] for j in range(0, n - multiplier + 1, multiplier)]
    htf_ema = seeded_ema(htf, period)
    for i in range(n):
        idx = (i // multiplier) - lag
        if 0 <= idx < len(htf_ema):
            out[i] = htf_ema[idx]
    return [out]


def ind_highest(inp, period):
    close = inp["close"]
    n = len(close)
    return [[None if i < period - 1 else max(close[i - period + 1 : i + 1]) for i in range(n)]]


def ind_lowest(inp, period):
    close = inp["close"]
    n = len(close)
    return [[None if i < period - 1 else min(close[i - period + 1 : i + 1]) for i in range(n)]]


def ind_price(inp):
    return [list(inp["close"])]


def ind_linear_regression_and_slope(inp, period):
    close = inp["close"]
    n = len(close)
    endpoint = [None] * n
    slope_out = [None] * n
    if period <= 1 or n < period:
        return endpoint, slope_out
    sx = sum((Decimal(j) for j in range(period)), ZERO)
    sx2 = sum((Decimal(j * j) for j in range(period)), ZERO)
    p_dec = Decimal(period)
    denom = p_dec * sx2 - sx * sx
    for i in range(period - 1, n):
        start = i - period + 1
        sy = sum((close[start + j] for j in range(period)), ZERO)
        sxy = sum((Decimal(j) * close[start + j] for j in range(period)), ZERO)
        slope = (p_dec * sxy - sx * sy) / denom
        intercept = (sy - slope * sx) / p_dec
        slope_out[i] = slope
        endpoint[i] = slope * Decimal(period - 1) + intercept
    return endpoint, slope_out


def compute(row, inp, params):
    p = [Decimal(str(v)) for v in params]
    ints = [int(v) for v in p]
    if row == "sma":
        return ind_sma(inp, ints[0])
    if row == "ema":
        return ind_ema(inp, ints[0])
    if row == "rsi":
        return ind_rsi(inp, ints[0])
    if row == "macd":
        return ind_macd(inp, ints[0], ints[1], ints[2])
    if row == "bb":
        return ind_bb(inp, ints[0], p[1])
    if row == "atr":
        return ind_atr(inp, ints[0])
    if row == "adx":
        return ind_adx(inp, ints[0])
    if row == "stoch":
        return ind_stoch(inp, ints[0], ints[1], ints[2])
    if row == "obv":
        return ind_obv(inp)
    if row == "wma":
        return ind_wma(inp, ints[0])
    if row == "dema":
        return ind_dema(inp, ints[0])
    if row == "tema":
        return ind_tema(inp, ints[0])
    if row == "roc":
        return ind_roc(inp, ints[0])
    if row == "mom":
        return ind_mom(inp, ints[0])
    if row == "cci":
        return ind_cci(inp, ints[0])
    if row == "willr":
        return ind_willr(inp, ints[0])
    if row == "natr":
        return ind_natr(inp, ints[0])
    if row == "dma":
        return ind_dma(inp, ints[0], ints[1])
    if row == "gma":
        return ind_gma(inp)
    if row == "geometric_ma":
        return ind_geometric_ma(inp, ints[0])
    if row == "harmonic_ma":
        return ind_harmonic_ma(inp, ints[0])
    if row == "kama":
        return ind_kama(inp, ints[0], ints[1], ints[2])
    if row == "kalman_filter":
        return ind_kalman_filter(inp, p[0], p[1])
    if row in ("lrma", "lsma"):
        return ind_lrma(inp, ints[0])
    if row == "mcginley_dynamic":
        return ind_mcginley_dynamic(inp, ints[0], p[1])
    if row in ("smma", "wilder_smoothing"):
        return ind_smma(inp, ints[0])
    if row == "t3":
        return ind_t3(inp, ints[0], p[1])
    if row == "tma":
        return ind_tma(inp, ints[0])
    if row == "trimmed_ma":
        return ind_trimmed_ma(inp, ints[0], p[1])
    if row == "vidya":
        return ind_vidya(inp, ints[0], ints[1])
    if row == "zlema":
        return ind_zlema(inp, ints[0])
    if row == "mtf_lagged_ema":
        return ind_mtf_lagged_ema(inp, ints[0], ints[1], ints[2])
    if row == "highest":
        return ind_highest(inp, ints[0])
    if row == "lowest":
        return ind_lowest(inp, ints[0])
    if row == "price":
        return ind_price(inp)
    if row == "linear_regression":
        return [ind_linear_regression_and_slope(inp, ints[0])[0]]
    if row == "regression_slope":
        return [ind_linear_regression_and_slope(inp, ints[0])[1]]
    if row == "cmo":
        return ind_cmo(inp, ints[0])
    if row == "connors_rsi":
        return ind_connors_rsi(inp, ints[0], ints[1], ints[2])
    if row == "coppock_curve":
        return ind_coppock_curve(inp, ints[0], ints[1], ints[2])
    if row == "dpo":
        return ind_dpo(inp, ints[0])
    if row == "efficiency_ratio":
        return ind_efficiency_ratio(inp, ints[0])
    if row == "fdi":
        return ind_fdi(inp, ints[0], ints[1])
    if row == "ppo":
        return ind_ppo(inp, ints[0], ints[1])
    if row == "price_oscillator":
        return ind_price_oscillator(inp, ints[0], ints[1])
    if row == "psychological_line":
        return ind_psychological_line(inp, ints[0])
    if row == "rci":
        return ind_rci(inp, ints[0])
    if row == "schaff_trend_cycle":
        return ind_schaff_trend_cycle(inp, ints[0], ints[1], ints[2], ints[3])
    if row == "envelope":
        return ind_envelope(inp, ints[0], p[1])
    if row == "moving_average_cross":
        return ind_moving_average_cross(inp, ints[0], ints[1])
    if row == "elder_impulse":
        return ind_elder_impulse(inp, ints[0], ints[1], ints[2], ints[3])
    if row == "trix":
        return ind_trix(inp, ints[0])
    if row == "variance":
        return ind_variance(inp, ints[0])
    if row == "tsi":
        return ind_tsi(inp, ints[0], ints[1], ints[2])
    if row == "stoch_rsi":
        return ind_stoch_rsi(inp, ints[0], ints[1], ints[2], ints[3])
    if row == "band_width":
        return ind_band_width(inp, ints[0], p[1])
    if row == "bollinger_bands_ratio":
        return ind_bollinger_bands_ratio(inp, ints[0], p[1])
    if row == "bipower_variation":
        return ind_bipower_variation(inp, ints[0])
    if row == "biweight_ma":
        return ind_biweight_ma(inp, ints[0], p[1])
    if row == "historical_volatility":
        return ind_historical_volatility(inp, ints[0])
    if row == "huber_ma":
        return ind_huber_ma(inp, ints[0], p[1])
    if row == "ulcer_index":
        return ind_ulcer_index(inp, ints[0])
    if row == "vama":
        return ind_vama(inp, ints[0])
    if row == "variance_ratio":
        return ind_variance_ratio(inp, ints[0], ints[1])
    if row == "winsorized_ma":
        return ind_winsorized_ma(inp, ints[0], p[1])
    if row == "zscore":
        return ind_zscore(inp, ints[0])
    if row == "hma":
        return ind_hma(inp, ints[0])
    if row == "mesa":
        return ind_mesa(inp, p[0], p[1])
    if row == "polar_cycle_angular_frequency":
        return ind_polar_cycle_angular_frequency(inp, ints[0], ints[1], ints[2], p[3], p[4])
    if row == "polar_phase":
        return ind_polar_phase(inp, ints[0], ints[1], ints[2], p[3], p[4])
    if row == "rvi_volatility":
        return ind_rvi_volatility(inp, ints[0])
    if row == "volume":
        return [list(inp["volume"])]
    if row == "volume_ma":
        return ind_volume_ma(inp, ints[0])
    if row == "volume_roc":
        return ind_volume_roc(inp, ints[0])
    if row in ("pvt", "vpt"):
        return ind_vpt(inp)
    if row == "vwma":
        return ind_vwma(inp, ints[0])
    if row == "force_index":
        return ind_force_index(inp)
    if row == "elder_force_index":
        return ind_elder_force_index(inp, ints[0])
    if row == "negative_volume_index":
        return ind_nvi(inp)
    if row == "pvi":
        return ind_pvi(inp)
    if row == "adl":
        return ind_adl(inp)
    if row == "cmf":
        return ind_cmf(inp, ints[0])
    if row == "eom":
        return ind_eom(inp, ints[0])
    if row == "mfi":
        return ind_mfi(inp, ints[0])
    if row == "chaikin_oscillator":
        return ind_chaikin_oscillator(inp, ints[0], ints[1])
    if row == "kvo":
        return ind_kvo(inp, ints[0], ints[1], 13)
    if row == "rolling_vwap":
        return ind_rolling_vwap(inp, ints[0])
    if row == "amihud_illiquidity":
        return ind_amihud_illiquidity(inp, ints[0])
    if row == "kyles_lambda":
        return ind_kyles_lambda(inp, ints[0])
    if row == "chaikin_volatility":
        return ind_chaikin_volatility(inp, ints[0], ints[1])
    if row == "choppiness_index":
        return ind_choppiness_index(inp, ints[0])
    if row == "de_marker":
        return ind_de_marker(inp, ints[0])
    if row == "fisher_transform":
        return ind_fisher_transform(inp, ints[0])
    if row == "mass_index":
        return ind_mass_index(inp, ints[0], ints[1])
    if row == "true_high":
        return ind_true_high(inp)
    if row == "true_low":
        return ind_true_low(inp)
    if row == "true_range":
        return [true_range(inp["high"], inp["low"], inp["close"], True)]
    if row == "ultimate_oscillator":
        return ind_ultimate_oscillator(inp, ints[0], ints[1], ints[2])
    if row == "williams_vix_fix":
        return ind_williams_vix_fix(inp, ints[0])
    if row == "adxr":
        return ind_adxr(inp, ints[0], ints[1])
    if row == "acceleration_oscillator":
        return ind_acceleration_oscillator(inp, ints[0], ints[1], ints[2])
    if row == "awesome_oscillator":
        return ind_awesome_oscillator(inp, ints[0], ints[1])
    if row == "darvas_box_signal":
        return ind_darvas_box_signal(inp, ints[0], ints[1])
    if row == "expected_move":
        return ind_expected_move(inp, ints[0], p[1])
    if row == "frama":
        return ind_frama(inp, ints[0])
    if row == "polar_amplitude_ratio":
        return ind_polar_amplitude_ratio(inp, ints[0], ints[1], ints[2], ints[3])
    if row == "smi":
        return ind_smi(inp, ints[0], ints[1], ints[2], 5)
    if row == "super_trend":
        return ind_super_trend(inp, ints[0], p[1])
    if row == "vortex_signal":
        return ind_vortex_signal(inp, ints[0])
    if row == "aroon":
        return ind_aroon(inp, ints[0])
    if row == "chandelier_exit":
        return ind_chandelier_exit(inp, ints[0], p[1])
    if row == "dmi":
        return ind_dmi(inp, ints[0])
    if row == "donchian":
        return ind_donchian(inp, ints[0])
    if row == "elder_ray":
        return ind_elder_ray(inp, ints[0])
    if row == "vortex":
        return ind_vortex(inp, ints[0])
    if row == "ichimoku":
        return ind_ichimoku(inp, ints[0], ints[1], ints[2])
    if row == "keltner":
        return ind_keltner(inp, ints[0], ints[1], p[2])
    if row == "murrey_math":
        return ind_murrey_math(inp, ints[0])
    if row == "parabolic_sar":
        return ind_parabolic_sar(inp, p[0], p[1], p[2])
    if row == "prime_number_bands":
        return ind_prime_number_bands(inp, ints[0], p[1])
    if row == "prime_number_oscillator":
        return ind_prime_number_oscillator(inp, p[0], ints[1], ints[2], p[3])
    if row == "bop":
        return ind_bop(inp)
    if row == "qstick":
        return ind_qstick(inp, ints[0])
    if row == "rvi":
        return ind_rvi(inp, ints[0])
    if row == "garman_klass_volatility":
        return ind_garman_klass_volatility(inp, ints[0], ints[1] != 0, ints[2])
    if row == "rogers_satchell_volatility":
        return ind_rogers_satchell_volatility(inp, ints[0], ints[1] != 0, ints[2])
    if row == "yang_zhang_volatility":
        return ind_yang_zhang_volatility(inp, ints[0])
    if row == "alma":
        return ind_alma(inp, ints[0], float(p[1]), float(p[2]))
    if row == "bsma":
        return ind_bsma(inp, ints[0], ints[1], float(p[2]), float(p[3]))
    if row == "clothoid_moving_average":
        return ind_clothoid_moving_average(inp, ints[0], float(p[1]), float(p[2]))
    if row == "clothoid_oscillator":
        return ind_clothoid_oscillator(inp, ints[0], float(p[1]), ints[2])
    if row == "jma":
        return ind_jma(inp, ints[0], float(p[1]))
    if row == "ma_deviation_rate":
        return ind_ma_deviation_rate(inp, ints[0], ints[1])
    if row == "kurtosis":
        return [ind_skewness_kurtosis(inp, ints[0], ints[1] != 0)[1]]
    if row == "skewness":
        return [ind_skewness_kurtosis(inp, ints[0], ints[1] != 0)[0]]
    if row == "skewness_kurtosis":
        return ind_skewness_kurtosis(inp, ints[0], ints[1] != 0)
    if row == "standard_deviation":
        return ind_standard_deviation(inp, ints[0], ints[1] != 0)
    if row == "cvar":
        return ind_cvar(inp, ints[0], float(p[1]))
    if row == "cornish_fisher_var":
        return ind_cornish_fisher_var(inp, ints[0], float(p[1]))
    if row == "downside_deviation":
        return ind_downside_deviation(inp, ints[0], p[1])
    if row == "parkinson_volatility":
        return ind_parkinson_volatility(inp, ints[0], ints[1] != 0, ints[2])
    if row == "rolling_max_drawdown":
        return ind_rolling_max_drawdown(inp, ints[0], ints[1] != 0)
    if row == "rolling_sharpe":
        return ind_rolling_sharpe(inp, ints[0], ints[1] != 0, ints[2] != 0, ints[3], p[4])
    if row == "var":
        return ind_var(inp, ints[0], float(p[1]))
    if row == "hilbert_sine":
        return ind_hilbert_sine(inp, ints[0], ints[1], ints[2], p[3], p[4])
    if row == "hilbert_transform":
        return ind_hilbert_transform(inp, ints[0], ints[1], ints[2], p[3], p[4])
    if row == "hilbert_trendline":
        return ind_hilbert_trendline(inp, ints[0], ints[1], ints[2], p[3], p[4], ints[5])
    if row == "quantile_bands":
        return ind_quantile_bands(inp, ints[0], p[1], p[2])
    if row == "vwap":
        return ind_vwap(inp)
    if row == "anchored_vwap":
        return ind_anchored_vwap(inp, ints[0])
    if row == "classic_pivot_points":
        return ind_classic_pivot_points(inp)
    if row == "pivot_points_advanced":
        return ind_pivot_points_advanced(inp, ints[0])
    if row == "kagi":
        return ind_kagi(inp, ints[0], p[1], ints[2])
    if row == "point_and_figure":
        return ind_point_and_figure(inp, ints[0], p[1], ints[2])
    if row == "renko":
        return ind_renko(inp, ints[0], p[1], ints[2])
    if row == "three_line_break":
        return ind_three_line_break(inp, ints[0], p[1])
    if row == "fft_cycle":
        return ind_fft_cycle(inp, ints[0])
    if row == "fft_trend_filter":
        return ind_fft_trend_filter(inp, ints[0], ints[1])
    if row == "fourier_transform":
        return ind_fourier_transform(inp, ints[0])
    if row == "ifft_band_pass_filter":
        return ind_ifft_band_pass_filter(inp, ints[0], ints[1])
    if row == "ifft_instantaneous_amplitude":
        return ind_ifft_instantaneous_amplitude(inp, ints[0])
    if row == "ifft_instantaneous_phase":
        return ind_ifft_instantaneous_phase(inp, ints[0], float(p[1]))
    if row == "ssa":
        return ind_ssa(inp, ints[0], ints[1], ints[2], ints[3] != 0, ints[4])
    if row == "ssa_cycle":
        return ind_ssa_cycle(inp, ints[0], ints[1], float(p[2]))
    if row == "ssa_entropy":
        return ind_ssa_entropy(inp, ints[0], ints[1], ints[2])
    if row == "ssa_residual_band":
        return ind_ssa_residual_band(inp, ints[0], ints[1], ints[2], float(p[3]), ints[4])
    if row == "ssa_snr":
        return ind_ssa_snr(inp, ints[0], ints[1], ints[2], p[3], p[4])
    if row == "adaptive_rsi":
        return ind_adaptive_rsi(inp, ints[0], ints[1], ints[2], ints[3])
    if row == "autocorrelation":
        return ind_autocorrelation(inp, ints[0], ints[1], ints[2], ints[3], ints[4])
    if row == "hilbert_trend_mode":
        return ind_hilbert_trend_mode(inp, ints[0], ints[1], ints[2], ints[3], float(p[4]), ints[5])
    if row == "pacf":
        return ind_pacf(inp, ints[0], ints[1], ints[2])
    if row == "ssa_anomaly":
        return ind_ssa_anomaly(inp, ints[0], ints[1], ints[2], ints[3] != 0, ints[4])
    if row == "ssa_squeeze":
        return ind_ssa_squeeze(inp, ints[0], ints[1], ints[2])
    if row == "adf_stationarity":
        return ind_adf_stationarity(inp, ints[0], ints[1], ints[2] != 0)
    if row == "entropy":
        return ind_entropy(inp, ints[0], ints[1], ints[2], ints[3], float(p[4]))
    if row == "hurst_exponent":
        return ind_hurst_exponent(inp, ints[0], ints[1], ints[2])
    if row == "jarque_bera":
        return ind_jarque_bera(inp, ints[0], float(p[1]), ints[2] != 0)
    if row == "kpss_stationarity":
        return ind_kpss_stationarity(inp, ints[0], ints[1] != 0)
    if row == "ljung_box_q":
        return ind_ljung_box_q(inp, ints[0], ints[1], float(p[2]))
    if row == "kl_divergence":
        return ind_kl_divergence(inp, ints[0], ints[1], ints[2] != 0, ints[3])
    if row == "ks_two_sample_test":
        return ind_ks_two_sample_test(inp, ints[0], ints[1], ints[2] != 0)
    if row == "mann_whitney_u_test":
        return ind_mann_whitney_u_test(inp, ints[0], ints[1], ints[2] != 0)
    if row == "one_sample_t_test":
        return ind_one_sample_t_test(inp, ints[0], ints[1] != 0, float(p[2]))
    if row == "two_sample_t_test":
        return ind_two_sample_t_test(inp, ints[0], ints[1], ints[2] != 0)
    if row == "frechet_oscillator":
        return ind_frechet_oscillator(inp, ints[0], ints[1])
    if row == "structural_dtw":
        return ind_structural_dtw(inp, ints[0], ints[1], ints[2])
    if row == "arima":
        return ind_arima(inp, ints[0], ints[1], ints[2], ints[3], ints[4] != 0, ints[5])
    if row == "bocpd":
        return ind_bocpd(inp, float(p[0]), ints[1], ints[2], float(p[3]), float(p[4]))
    if row == "egarch":
        return ind_egarch(inp, ints[0], ints[1], ints[2], ints[3], ints[4], float(p[5]))
    if row == "garch11":
        return ind_garch11(inp, ints[0], ints[1], ints[2], ints[3] != 0, ints[4] != 0, ints[5])
    if row == "har_rv":
        return ind_har_rv(inp, ints[0], ints[1])
    if row == "hidden_markov_model":
        return ind_hidden_markov_model(inp, ints[0], ints[1], ints[2], float(p[3]))
    if row == "nonlinear_regression":
        return ind_nonlinear_regression(inp, ints[0], ints[1])
    if row == "polynomial_regression":
        return ind_polynomial_regression(inp, ints[0], ints[1], ints[2])
    if row == "theil_sen_regression":
        return ind_theil_sen_regression(inp, ints[0], p[1], ints[2] != 0)
    if row == "kst":
        return ind_kst(inp, ints[0], ints[1], ints[2], ints[3], ints[4])
    if row == "granville_law":
        return ind_granville_law(inp, ints[0], ints[1], dec(p[2]))
    if row == "volume_profile_levels":
        return ind_volume_profile_levels(inp, ints[0], ints[1])
    if row.startswith("candle_"):
        return ind_candle_pattern(inp, row)
    if row == "granville_buy_signal":
        return ind_granville_signal(inp, ints[0], ints[1], is_buy=True)
    if row == "granville_sell_signal":
        return ind_granville_signal(inp, ints[0], ints[1], is_buy=False)
    if row == "market_structure_bos":
        return ind_market_structure_shift(inp, p[0], p[1], want_kind="bos")
    if row == "market_structure_choch":
        return ind_market_structure_shift(inp, p[0], p[1], want_kind="choch")
    if row == "market_structure_hh_hl":
        return ind_market_structure_trend(inp, p[0], p[1], p[2], side=1)
    if row == "market_structure_ll_lh":
        return ind_market_structure_trend(inp, p[0], p[1], p[2], side=-1)
    if row == "pattern_double_top_bottom":
        return ind_pattern_double_top_bottom(inp, p[0])
    if row == "pattern_flag":
        return ind_pattern_flag(inp, p[0])
    if row == "pattern_head_and_shoulders":
        return ind_pattern_head_and_shoulders(inp, p[0])
    if row == "elliott_wave_corrective":
        return ind_elliott_wave(inp, p[0], p[1], is_impulse=False)
    if row == "elliott_wave_impulse":
        return ind_elliott_wave(inp, p[0], p[1], is_impulse=True)
    if row == "harmonic_bat":
        return ind_harmonic(inp, "bat", p[0], p[1])
    if row == "harmonic_butterfly":
        return ind_harmonic(inp, "butterfly", p[0], p[1])
    if row == "harmonic_gartley":
        return ind_harmonic(inp, "gartley", p[0], p[1])
    if row == "smc_market_structure_shift":
        return ind_smc_mss(inp, p[0], p[1])
    if row == "smc_liquidity_sweep":
        return ind_smc_liquidity_sweep(inp, p[0], ints[1])
    if row == "smc_order_block":
        return ind_smc_ob_breaker(inp, p[0], ints[1], target_breaker=False)
    if row == "smc_breaker_block":
        return ind_smc_ob_breaker(inp, p[0], ints[1], target_breaker=True)
    if row == "smc_fair_value_gap":
        return ind_smc_fvg_ifvg(inp, p[0], ints[1], target_ifvg=False)
    if row == "smc_inversion_fvg":
        return ind_smc_fvg_ifvg(inp, p[0], ints[1], target_ifvg=True)
    raise ValueError(row)


def rsi_series(values, period):
    n = len(values)
    if n < 2:
        return []
    out = []
    avg_gain = ZERO
    avg_loss = ZERO
    valid_changes = 0
    initialized = False
    for i in range(n):
        if i == 0 or values[i] is None or values[i - 1] is None:
            if not initialized:
                avg_gain = ZERO
                avg_loss = ZERO
                valid_changes = 0
            out.append(None)
            continue
        change = values[i] - values[i - 1]
        gain = change if change > 0 else ZERO
        loss = -change if change < 0 else ZERO
        cur = None
        if not initialized:
            avg_gain += gain
            avg_loss += loss
            valid_changes += 1
            if valid_changes == period:
                avg_gain /= period
                avg_loss /= period
                cur = FIFTY if avg_gain + avg_loss == 0 else HUNDRED * avg_gain / (avg_gain + avg_loss)
                initialized = True
        else:
            avg_gain = (avg_gain * (period - 1) + gain) / period
            avg_loss = (avg_loss * (period - 1) + loss) / period
            cur = FIFTY if avg_gain + avg_loss == 0 else HUNDRED * avg_gain / (avg_gain + avg_loss)
        out.append(cur)
    return out


def ind_cmo(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if period <= 0 or n <= period:
        return [out]
    for i in range(period, n):
        sum_up = ZERO
        sum_down = ZERO
        for j in range(period):
            diff = close[i - j] - close[i - j - 1]
            if diff > 0:
                sum_up += diff
            else:
                sum_down += abs(diff)
        denom = sum_up + sum_down
        out[i] = ZERO if denom == 0 else (sum_up - sum_down) / denom * HUNDRED
    return [out]


def ind_connors_rsi(inp, rsi_period, streak_period, pct_rank_period):
    close = inp["close"]
    n = len(close)
    streak = [None] * n
    if n > 0:
        streak[0] = ZERO
    for i in range(1, n):
        prev = int(streak[i - 1]) if streak[i - 1] is not None else 0
        if close[i] > close[i - 1]:
            streak[i] = Decimal(prev + 1 if prev >= 0 else 1)
        elif close[i] < close[i - 1]:
            streak[i] = Decimal(prev - 1 if prev <= 0 else -1)
        else:
            streak[i] = ZERO
    rsi_vals = rsi_series(close, rsi_period)
    streak_rsi = rsi_series(streak, streak_period)
    roc1 = [None] * n
    for i in range(1, n):
        roc1[i] = ZERO if close[i - 1] == 0 else (close[i] - close[i - 1]) / close[i - 1] * HUNDRED
    out = [None] * n
    if len(rsi_vals) != n or len(streak_rsi) != n:
        return [out]
    for i in range(pct_rank_period, n):
        if rsi_vals[i] is None or streak_rsi[i] is None or roc1[i] is None:
            continue
        cur_roc = roc1[i]
        less = sum(1 for j in range(i - pct_rank_period, i) if roc1[j] is not None and roc1[j] < cur_roc)
        pct_rank = Decimal(less) / pct_rank_period * HUNDRED
        out[i] = (rsi_vals[i] + streak_rsi[i] + pct_rank) / Decimal(3)
    return [out]


def ind_coppock_curve(inp, long_roc, short_roc, wma_period):
    close = inp["close"]
    n = len(close)
    max_roc = max(long_roc, short_roc)
    roc_sum = [None] * n
    for i in range(max_roc, n):
        lb = close[i - long_roc]
        sb = close[i - short_roc]
        cur = close[i]
        rl = ZERO if lb == 0 else (cur - lb) / lb * HUNDRED
        rs = ZERO if sb == 0 else (cur - sb) / sb * HUNDRED
        roc_sum[i] = rl + rs
    out = [None] * n
    denom = Decimal(wma_period * (wma_period + 1) // 2)
    for i in range(max_roc + wma_period - 1, n):
        num = sum(roc_sum[i - j] * (wma_period - j) for j in range(wma_period))
        out[i] = num / denom
    return [out]


def ind_dpo(inp, period):
    close = inp["close"]
    n = len(close)
    shift = (period // 2) + 1
    sma = sma_of(close, period)
    out = [None] * n
    for i in range(n):
        k = i - shift
        if k >= period - 1 and sma[k] is not None:
            out[i] = close[i] - sma[k]
    return [out]


def ind_efficiency_ratio(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    for i in range(period, n):
        change = abs(close[i] - close[i - period])
        volatility = sum((abs(close[j] - close[j - 1]) for j in range(i - period + 1, i + 1)), ZERO)
        out[i] = ZERO if volatility <= ZERO else min(ONE, max(ZERO, change / volatility))
    return [out]


def ind_fdi(inp, period, smoothing_period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    ln2 = Decimal(2).ln()
    ln2n = Decimal(2 * (period - 1)).ln()
    dx = ONE / (period - 1)
    dx_sq = dx * dx
    for i in range(period - 1, n):
        window = close[i - period + 1 : i + 1]
        hi = max(window)
        lo = min(window)
        price_range = hi - lo
        if price_range > ZERO:
            length = ZERO
            for j in range(period - 1):
                dy = (close[i - j] - close[i - j - 1]) / price_range
                length += (dx_sq + dy * dy).sqrt()
        else:
            length = ONE
        fdi_val = ONE + (length.ln() + ln2) / ln2n
        out[i] = min(Decimal(2), max(ONE, fdi_val))
    if smoothing_period > 1:
        return [seeded_ema(out, smoothing_period)]
    return [out]


def ind_ppo(inp, fast_period, slow_period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < slow_period:
        return [out]
    fast_ema = seeded_ema(close, fast_period)
    slow_ema = seeded_ema(close, slow_period)
    for i in range(n):
        if fast_ema[i] is not None and slow_ema[i] is not None and slow_ema[i] != ZERO:
            out[i] = (fast_ema[i] - slow_ema[i]) / slow_ema[i] * HUNDRED
    return [out]


def ind_price_oscillator(inp, fast_period, slow_period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < slow_period:
        return [out]
    fast_sma = sma_of(close, fast_period)
    slow_sma = sma_of(close, slow_period)
    for i in range(n):
        if fast_sma[i] is not None and slow_sma[i] is not None and slow_sma[i] != ZERO:
            out[i] = (fast_sma[i] - slow_sma[i]) / slow_sma[i] * HUNDRED
    return [out]


def ind_psychological_line(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < period:
        return [out]
    for i in range(period, n):
        up = sum(1 for j in range(i - period + 1, i + 1) if close[j] > close[j - 1])
        out[i] = HUNDRED * up / period
    return [out]


def ind_rci(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if period <= 1 or n < period:
        return [out]
    denom = Decimal(period) * Decimal(period * period - 1)
    for i in range(period - 1, n):
        win = close[i - period + 1 : i + 1]
        if all(x == win[0] for x in win):
            out[i] = ZERO
            continue
        d_sum = ZERO
        for j, v in enumerate(win):
            less = sum(1 for pk in win if pk < v)
            eq = sum(1 for pk in win if pk == v)
            price_rank = ONE + Decimal(less) + Decimal(eq - 1) * Decimal("0.5")
            diff = Decimal(j + 1) - price_rank
            d_sum += diff * diff
        rci = (ONE - (Decimal(6) * d_sum) / denom) * HUNDRED
        out[i] = min(HUNDRED, max(-HUNDRED, rci))
    return [out]


def ind_schaff_trend_cycle(inp, cycle_period, short_period, long_period, smooth_period):
    close = inp["close"]
    n = len(close)
    short_ema = seeded_ema(close, short_period)
    long_ema = seeded_ema(close, long_period)
    macd = [None if (a is None or b is None) else a - b for a, b in zip(short_ema, long_ema)]
    k = Decimal(2) / Decimal(smooth_period + 1)

    def stoch_over_cycle(src):
        res = [None] * n
        for i in range(n):
            if i < cycle_period - 1 or src[i] is None:
                continue
            vals = [src[j] for j in range(i - cycle_period + 1, i + 1) if src[j] is not None]
            hi = max(vals)
            lo = min(vals)
            res[i] = ZERO if hi == lo else (src[i] - lo) / (hi - lo) * HUNDRED
        return res

    def ema_smooth(src):
        res = [None] * n
        prev = None
        for i in range(n):
            if src[i] is None:
                continue
            prev = src[i] if prev is None else (src[i] - prev) * k + prev
            res[i] = prev
        return res

    pf1 = ema_smooth(stoch_over_cycle(macd))
    stc = ema_smooth(stoch_over_cycle(pf1))
    return [[None if v is None else min(HUNDRED, max(ZERO, v)) for v in stc]]


def ind_envelope(inp, period, deviation):
    sma = sma_of(inp["close"], period)
    upper = [None if v is None else v * (ONE + deviation) for v in sma]
    lower = [None if v is None else v * (ONE - deviation) for v in sma]
    return [sma, upper, lower]


def ind_moving_average_cross(inp, short_period, long_period):
    close = inp["close"]
    n = len(close)
    if n < long_period:
        empty = [None] * n
        return [empty, list(empty)]
    return [sma_of(close, short_period), sma_of(close, long_period)]


def ind_elder_impulse(inp, ema_period, fast_p, slow_p, sig_p):
    close = inp["close"]
    n = len(close)
    ema = seeded_ema(close, ema_period)
    hist = ind_macd(inp, fast_p, slow_p, sig_p)[2]
    out = [None] * n
    for i in range(1, n):
        if ema[i] is None or ema[i - 1] is None or hist[i] is None or hist[i - 1] is None:
            continue
        ema_up = ema[i] > ema[i - 1]
        hist_up = hist[i] > hist[i - 1]
        if ema_up and hist_up:
            out[i] = ONE
        elif (not ema_up) and (not hist_up):
            out[i] = -ONE
        else:
            out[i] = ZERO
    return [out]


def ind_trix(inp, period):
    close = inp["close"]
    n = len(close)
    ema1 = seeded_ema(close, period)
    ema2 = seeded_ema(ema1, period)
    ema3 = seeded_ema(ema2, period)
    out = [None] * n
    for i in range(1, n):
        if ema3[i] is None or ema3[i - 1] is None:
            continue
        prev = ema3[i - 1]
        out[i] = ZERO if prev == 0 else (ema3[i] - prev) / prev * HUNDRED
    return [out]


def ind_variance(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    divisor = Decimal(period - 1) if period > 1 else Decimal(period)
    for i in range(period - 1, n):
        win = close[i - period + 1 : i + 1]
        mean = sum(win, ZERO) / period
        sum_sq = sum(((v - mean) ** 2 for v in win), ZERO)
        out[i] = sum_sq / divisor
    return [out]


def ind_tsi(inp, long_period, short_period, signal_period):
    close = inp["close"]
    n = len(close)
    chg = [None] + [close[i] - close[i - 1] for i in range(1, n)]
    abs_chg = [None] + [abs(close[i] - close[i - 1]) for i in range(1, n)]
    pc = seeded_ema(seeded_ema(chg, long_period), short_period)
    apc = seeded_ema(seeded_ema(abs_chg, long_period), short_period)
    tsi = [None] * n
    for i in range(n):
        if pc[i] is None or apc[i] is None:
            continue
        tsi[i] = ZERO if apc[i] == 0 else HUNDRED * pc[i] / apc[i]
    sig = seeded_ema(tsi, signal_period)
    hist = [None if (a is None or b is None) else a - b for a, b in zip(tsi, sig)]
    return [tsi, sig, hist]


def ind_stoch_rsi(inp, rsi_period, stoch_period, k_period, d_period):
    close = inp["close"]
    n = len(close)
    rsi_vals = rsi_series(close, rsi_period)
    if len(rsi_vals) != n:
        empty = [None] * n
        return [empty, list(empty)]
    raw = [None] * n
    for i in range(stoch_period - 1, n):
        win = rsi_vals[i - stoch_period + 1 : i + 1]
        if any(v is None for v in win):
            continue
        hi = max(win)
        lo = min(win)
        raw[i] = FIFTY if hi == lo else HUNDRED * (rsi_vals[i] - lo) / (hi - lo)
    pct_k = [None if v is None else min(HUNDRED, max(ZERO, v)) for v in sma_of(raw, k_period)]
    pct_d = [None if v is None else min(HUNDRED, max(ZERO, v)) for v in sma_of(pct_k, d_period)]
    return [pct_k, pct_d]


def ind_band_width(inp, period, multiplier):
    middle, upper, lower = ind_bb(inp, period, multiplier)
    out = [None] * len(middle)
    for i in range(len(middle)):
        if middle[i] is not None and middle[i] != 0:
            out[i] = (upper[i] - lower[i]) / middle[i] * HUNDRED
    return [out]


def ind_bollinger_bands_ratio(inp, period, multiplier):
    close = inp["close"]
    middle, upper, lower = ind_bb(inp, period, multiplier)
    out = [None] * len(close)
    for i in range(len(close)):
        if middle[i] is None:
            continue
        rng = upper[i] - lower[i]
        out[i] = Decimal("0.5") if rng == 0 else (close[i] - lower[i]) / rng
    return [out]


def log_returns_of(close):
    n = len(close)
    out = [None] * n
    for i in range(1, n):
        if close[i] > ZERO and close[i - 1] > ZERO:
            out[i] = math.log(float(close[i] / close[i - 1]))
    return out


def ind_bipower_variation(inp, period):
    close = inp["close"]
    n = len(close)
    r = log_returns_of(close)
    bpv_out = [None] * n
    rv_out = [None] * n
    jump_out = [None] * n
    ratio_out = [None] * n
    scale = math.pi / 2.0
    for i in range(period, n):
        win = r[i - period + 1 : i + 1]
        if any(x is None or not math.isfinite(x) for x in win):
            continue
        squares = sum(x * x for x in win)
        products = sum(abs(win[k]) * abs(win[k - 1]) for k in range(1, period))
        rv = squares / period
        bpv = scale * products / (period - 1)
        jump = max(0.0, rv - bpv)
        bpv_out[i] = Decimal(repr(math.sqrt(bpv)))
        rv_out[i] = Decimal(repr(math.sqrt(rv)))
        jump_out[i] = Decimal(repr(math.sqrt(jump)))
        ratio_out[i] = Decimal(repr(jump / rv)) if rv > 1e-14 else None
    return [bpv_out, rv_out, jump_out, ratio_out]


def _median(sorted_vals):
    m = len(sorted_vals)
    mid = m // 2
    if m % 2 == 1:
        return sorted_vals[mid]
    return 0.5 * (sorted_vals[mid - 1] + sorted_vals[mid])


def _irls_location(win_floats, tuning, is_biweight):
    med = _median(sorted(win_floats))
    mad = _median(sorted(abs(v - med) for v in win_floats))
    sigma = mad * 1.482602218505602
    if not (sigma > 0.0) or (abs(med) > 0.0 and sigma <= 1e-12 * abs(med)):
        return med
    mu = med
    for _ in range(64):
        sum_w = 0.0
        sum_wx = 0.0
        for xi in win_floats:
            r = (xi - mu) / sigma
            if is_biweight:
                u = r / tuning
                if abs(u) >= 1.0:
                    w = 0.0
                else:
                    om = 1.0 - u * u
                    w = om * om
            else:
                ar = abs(r)
                w = 1.0 if ar <= tuning else tuning / ar
            sum_w += w
            sum_wx += w * xi
        if sum_w <= 1e-12:
            return mu
        mu_next = sum_wx / sum_w
        if abs(mu_next - mu) <= 1e-9 * max(sigma, abs(mu)):
            return mu_next
        mu = mu_next
    return None


def ind_biweight_ma(inp, period, tuning_c):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    c = float(tuning_c)
    for i in range(period - 1, n):
        res = _irls_location([float(v) for v in close[i - period + 1 : i + 1]], c, True)
        if res is not None:
            out[i] = Decimal(repr(res))
    return [out]


def ind_huber_ma(inp, period, tuning_k):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    k = float(tuning_k)
    for i in range(period - 1, n):
        res = _irls_location([float(v) for v in close[i - period + 1 : i + 1]], k, False)
        if res is not None:
            out[i] = Decimal(repr(res))
    return [out]


def ind_historical_volatility(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if period < 2 or n < period + 1:
        return [out]
    r = log_returns_of(close)
    ann = math.sqrt(252.0) * 100.0
    for i in range(period, n):
        win = r[i - period + 1 : i + 1]
        if any(x is None for x in win):
            continue
        mean = sum(win) / period
        var = sum((x - mean) ** 2 for x in win) / (period - 1)
        out[i] = Decimal(repr(math.sqrt(var) * ann))
    return [out]


def ind_ulcer_index(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    for i in range(period - 1, n):
        win = close[i - period + 1 : i + 1]
        max_c = max(ZERO, *win)
        if max_c == ZERO:
            out[i] = ZERO
            continue
        sum_sq = sum(((v - max_c) / max_c * HUNDRED) ** 2 for v in win)
        out[i] = (sum_sq / period).sqrt()
    return [out]


def ind_vama(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if period <= 0 or n < 2 * period - 1:
        return [out]
    stds = [None] * n
    for i in range(period - 1, n):
        win = close[i - period + 1 : i + 1]
        mean = sum(win, ZERO) / period
        sq = sum(((v - mean) ** 2 for v in win), ZERO)
        stds[i] = (sq / period).sqrt()
    sma_std = sma_of(stds, period)
    prev = None
    for i in range(n):
        if stds[i] is None or sma_std[i] is None or sma_std[i] == ZERO:
            continue
        if prev is None:
            prev = sum(close[i - period + 1 : i + 1], ZERO) / period
        vol_ratio = stds[i] / sma_std[i]
        alpha = Decimal(2) / (period * vol_ratio + ONE)
        cur = prev + alpha * (close[i] - prev)
        out[i] = cur
        prev = cur
    return [out]


def ind_variance_ratio(inp, period, q):
    close = inp["close"]
    n = len(close)
    r = log_returns_of(close)
    vr_out = [None] * n
    rw_out = [None] * n
    z_out = [None] * n
    p_out = [None] * n
    for i in range(period, n):
        win = r[i - period + 1 : i + 1]
        if q < 2 or len(win) < 2 * q + 2 or any(x is None or not math.isfinite(x) for x in win):
            continue
        if all(x == win[0] for x in win):
            continue
        w = len(win)
        mean = sum(win) / w
        d = [x - mean for x in win]
        sum_sq = sum(v * v for v in d)
        sigma_a2 = sum_sq / (w - 1)
        if not (sigma_a2 > 1e-30):
            continue
        m = q * (w - q + 1) * (1.0 - q / w)
        if not (m > 1e-12):
            continue
        q_sum = sum(d[:q])
        q_sum_sq = q_sum * q_sum
        for t in range(q, w):
            q_sum += d[t] - d[t - q]
            q_sum_sq += q_sum * q_sum
        vr = (q_sum_sq / m) / sigma_a2
        vr_out[i] = Decimal(repr(vr))
        rw_out[i] = ONE
        denom = sum_sq * sum_sq
        if denom > 1e-60:
            theta = 0.0
            for j in range(1, q):
                cross_sq = sum((d[t] * d[t]) * (d[t - j] * d[t - j]) for t in range(j, w))
                wt = 2.0 * (q - j) / q
                theta += wt * wt * (cross_sq / denom)
            if theta > 1e-30:
                z = (vr - 1.0) / math.sqrt(theta)
                z_out[i] = Decimal(repr(z))
                p_out[i] = Decimal(repr(math.erfc(abs(z) / math.sqrt(2.0))))
    return [vr_out, rw_out, z_out, p_out]


def ind_winsorized_ma(inp, period, alpha):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    trim = int((alpha * Decimal(period)).to_integral_value(rounding="ROUND_FLOOR"))
    for i in range(period - 1, n):
        win = sorted(close[i - period + 1 : i + 1])
        lo = win[trim]
        hi = win[period - 1 - trim]
        total = Decimal(trim) * (lo + hi) + sum(win[trim : period - trim], ZERO)
        out[i] = total / Decimal(period)
    return [out]


def ind_zscore(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    for i in range(period - 1, n):
        win = close[i - period + 1 : i + 1]
        mean = sum(win, ZERO) / period
        sum_sq = sum(((v - mean) ** 2 for v in win), ZERO)
        std = (sum_sq / period).sqrt()
        out[i] = ZERO if std == ZERO else (close[i] - mean) / std
    return [out]


def _wma_nullable(series, period):
    n = len(series)
    out = [None] * n
    w_sum = Decimal(period * (period + 1) // 2)
    for i in range(period - 1, n):
        win = series[i - period + 1 : i + 1]
        if any(v is None for v in win):
            continue
        out[i] = sum((win[period - 1 - j] * (period - j) for j in range(period)), ZERO) / w_sum
    return out


def ind_hma(inp, period):
    close = inp["close"]
    n = len(close)
    half_p = max(1, period // 2)
    sqrt_p = max(1, math.isqrt(period))
    wma1 = _wma_nullable(close, half_p)
    wma2 = _wma_nullable(close, period)
    diff = [None if (a is None or b is None) else Decimal(2) * a - b for a, b in zip(wma1, wma2)]
    return [_wma_nullable(diff, sqrt_p)]


def ind_mesa(inp, fast_limit, slow_limit):
    prices = [float(v) for v in inp["close"]]
    n = len(prices)
    fl = float(fast_limit)
    sl = float(slow_limit)
    if n < 32:
        vals = [Decimal(repr(x)) for x in prices]
        return [vals, list(vals)]
    out_mama = [Decimal(repr(x)) for x in prices[:31]] + [None] * (n - 31)
    out_fama = [Decimal(repr(x)) for x in prices[:31]] + [None] * (n - 31)
    mama = prices[31]
    fama = prices[31]
    burg = 10
    pts = 256
    min_bin = max(int(pts * 0.02), 1)
    cos_tbl = [[math.cos(p * math.pi * k / pts) for p in range(1, burg + 1)] for k in range(pts)]
    sin_tbl = [[math.sin(p * math.pi * k / pts) for p in range(1, burg + 1)] for k in range(pts)]
    for i in range(31, n):
        win = prices[i - 31 : i + 1]
        mean = sum(win) / 32.0
        fwd = [x - mean for x in win]
        bwd = list(fwd)
        prev_row = [0.0] * (burg + 1)
        for m in range(1, burg + 1):
            num = sum(fwd[j] * bwd[j - 1] for j in range(m, 32))
            den = sum(fwd[j] * fwd[j] + bwd[j - 1] * bwd[j - 1] for j in range(m, 32))
            refl = -2.0 * num / den if den != 0.0 else 0.0
            cur_row = [0.0] * (burg + 1)
            cur_row[m] = refl
            for k in range(1, m):
                cur_row[k] = prev_row[k] + refl * prev_row[m - k]
            new_fwd = list(fwd)
            new_bwd = list(bwd)
            for j in range(m, 32):
                new_fwd[j] = fwd[j] + refl * bwd[j - 1]
                new_bwd[j] = bwd[j - 1] + refl * fwd[j]
            fwd, bwd = new_fwd, new_bwd
            prev_row = cur_row
        peak_bin = min_bin
        min_power = math.inf
        for k in range(min_bin, pts):
            re = 1.0 + sum(prev_row[p] * cos_tbl[k][p - 1] for p in range(1, burg + 1))
            im = -sum(prev_row[p] * sin_tbl[k][p - 1] for p in range(1, burg + 1))
            pw = re * re + im * im
            if pw < min_power:
                min_power = pw
                peak_bin = k
        alpha = max(sl, min(fl, 2.0 / ((2.0 * pts / peak_bin) + 1.0)))
        mama = alpha * prices[i] + (1.0 - alpha) * mama
        fama = 0.5 * alpha * mama + (1.0 - 0.5 * alpha) * fama
        out_mama[i] = Decimal(repr(mama))
        out_fama[i] = Decimal(repr(fama))
    return [out_mama, out_fama]


def _hilbert_decompose_full(prices, default_p, min_p, max_p, smooth_beta, delta_limit, detrend_mode=1):
    n = len(prices)
    if n < 2:
        return []
    smooth = [
        (Decimal(4) * prices[t] + Decimal(3) * prices[t - 1] + Decimal(2) * prices[t - 2] + prices[t - 3]) / Decimal(10)
        if t >= 3 else prices[t]
        for t in range(n)
    ]
    a = Decimal("0.0962")
    b = Decimal("0.5769")
    eps = Decimal("1e-10")
    detrender = [ZERO] * n
    q1 = [ZERO] * n
    i1 = [ZERO] * n
    j_i = [ZERO] * n
    j_q = [ZERO] * n
    i2 = [ZERO] * n
    q2 = [ZERO] * n
    i2_prev = ZERO
    q2_prev = ZERO
    smooth_re = ZERO
    smooth_im = ZERO
    period = Decimal(default_p)
    smooth_period = Decimal(default_p)
    prev_period = Decimal(default_p)
    prev_phase_rad = 0.0
    unwrapped_offset = 0.0
    prev_unwrapped_deg = 0.0
    stability_win = 10
    delta_hist = [0.0] * stability_win
    delta_cnt = 0
    two_pi = 2.0 * math.pi
    rad_to_deg = 180.0 / math.pi
    deg_to_rad = math.pi / 180.0
    safe_delta = max(delta_limit, eps)
    hp_c0 = hp_c1 = hp_c2 = ZERO
    if detrend_mode == 2:
        cutoff = max(4, default_p)
        theta = 0.707 * two_pi / cutoff
        cos_t = math.cos(theta)
        alpha = Decimal("0.07") if abs(cos_t) < 1e-9 else Decimal(repr((cos_t + math.sin(theta) - 1.0) / cos_t))
        half_t = ONE - alpha / Decimal(2)
        one_m = ONE - alpha
        hp_c0 = half_t * half_t
        hp_c1 = Decimal(2) * one_m
        hp_c2 = one_m * one_m
    samples = []
    for t in range(n):
        amp_corr = Decimal("0.075") * prev_period + Decimal("0.54")
        if detrend_mode == 0:
            detrender[t] = prices[t] - smooth[t] if t >= 3 else ZERO
        elif detrend_mode == 2:
            detrender[t] = (hp_c0 * (prices[t] - Decimal(2) * prices[t - 1] + prices[t - 2]) + hp_c1 * detrender[t - 1] - hp_c2 * detrender[t - 2]) if t >= 2 else ZERO
        else:
            detrender[t] = (a * smooth[t] + b * smooth[t - 2] - b * smooth[t - 4] - a * smooth[t - 6]) * amp_corr if t >= 6 else ZERO
        q1[t] = (a * detrender[t] + b * detrender[t - 2] - b * detrender[t - 4] - a * detrender[t - 6]) * amp_corr if t >= 6 else ZERO
        i1[t] = detrender[t - 3] if t >= 3 else ZERO
        j_i[t] = (a * i1[t] + b * i1[t - 2] - b * i1[t - 4] - a * i1[t - 6]) * amp_corr if t >= 6 else ZERO
        j_q[t] = (a * q1[t] + b * q1[t - 2] - b * q1[t - 4] - a * q1[t - 6]) * amp_corr if t >= 6 else ZERO
        raw_i2 = i1[t] - j_q[t]
        raw_q2 = q1[t] + j_i[t]
        i2[t] = Decimal("0.2") * raw_i2 + Decimal("0.8") * i2_prev
        q2[t] = Decimal("0.2") * raw_q2 + Decimal("0.8") * q2_prev
        power = i2[t] * i2[t] + q2[t] * q2[t]
        amplitude = Decimal(repr(math.sqrt(float(power))))
        is_warmup = t < 50
        above = amplitude >= eps
        valid = above and not is_warmup
        norm_i = max(-ONE, min(ONE, i2[t] / amplitude)) if above else ZERO
        norm_q = max(-ONE, min(ONE, q2[t] / amplitude)) if above else ZERO
        phase_rad = math.atan2(-float(q2[t]), float(i2[t])) if above else prev_phase_rad
        phase_deg = (phase_rad * rad_to_deg) % 360.0
        if phase_deg < 0.0:
            phase_deg += 360.0
        d_phi = phase_rad - prev_phase_rad
        if d_phi > math.pi:
            unwrapped_offset -= two_pi
        elif d_phi < -math.pi:
            unwrapped_offset += two_pi
        unwrapped_deg = (phase_rad + unwrapped_offset) * rad_to_deg
        phase_delta_deg = 0.0 if t == 0 else unwrapped_deg - prev_unwrapped_deg
        re = i2[t] * i2_prev + q2[t] * q2_prev
        im = i2[t] * q2_prev - q2[t] * i2_prev
        i2_prev = i2[t]
        q2_prev = q2[t]
        smooth_re = Decimal("0.2") * re + Decimal("0.8") * smooth_re
        smooth_im = Decimal("0.2") * im + Decimal("0.8") * smooth_im
        mag_sq = float(smooth_re * smooth_re + smooth_im * smooth_im)
        if mag_sq > float(eps):
            delta_phase = math.atan2(float(smooth_im), float(smooth_re))
            if delta_phase > 0.001:
                pval = two_pi / delta_phase
                raw_period = Decimal(repr(pval)) if math.isfinite(pval) else prev_period
            else:
                raw_period = prev_period
        else:
            raw_period = prev_period
        if raw_period > Decimal("1.5") * prev_period:
            raw_period = Decimal("1.5") * prev_period
        if raw_period < Decimal("0.67") * prev_period:
            raw_period = Decimal("0.67") * prev_period
        raw_period = max(prev_period - safe_delta, min(prev_period + safe_delta, raw_period))
        raw_period = max(Decimal(min_p), min(Decimal(max_p), raw_period))
        period = smooth_beta * raw_period + (ONE - smooth_beta) * period
        smooth_period = Decimal("0.33") * period + Decimal("0.67") * smooth_period
        prev_period = period
        dominant_cycle = max(Decimal(min_p), min(Decimal(max_p), smooth_period))
        delta_hist[t % stability_win] = phase_delta_deg
        if delta_cnt < stability_win:
            delta_cnt += 1
        stability = math.nan
        if delta_cnt >= stability_win:
            m_d = sum(delta_hist) / stability_win
            stability = math.sqrt(sum((v - m_d) ** 2 for v in delta_hist) / stability_win)
        cycle_freq = two_pi / float(raw_period) if raw_period > ZERO else math.nan
        phase_vel = phase_delta_deg * deg_to_rad
        freq_err = abs(cycle_freq - phase_vel) if (math.isfinite(cycle_freq) and math.isfinite(phase_vel)) else math.nan
        samples.append((valid, cycle_freq, phase_vel, freq_err, phase_deg, norm_i, norm_q, stability, phase_rad, dominant_cycle, i2[t], q2[t]))
        prev_phase_rad = phase_rad
        prev_unwrapped_deg = unwrapped_deg
    return samples


def _polar_decompose(prices, default_p, min_p, max_p, smooth_beta, delta_limit):
    return [s[:8] for s in _hilbert_decompose_full(prices, default_p, min_p, max_p, smooth_beta, delta_limit, 1)]


def ind_polar_cycle_angular_frequency(inp, default_p, min_p, max_p, smooth_beta, delta_limit):
    n = len(inp["close"])
    s = _polar_decompose(inp["close"], default_p, min_p, max_p, smooth_beta, delta_limit)
    f_out, v_out, e_out = [None] * n, [None] * n, [None] * n
    for t, item in enumerate(s):
        if item[0] and math.isfinite(item[1]):
            f_out[t] = Decimal(repr(item[1]))
            v_out[t] = Decimal(repr(item[2])) if math.isfinite(item[2]) else None
            e_out[t] = Decimal(repr(item[3])) if math.isfinite(item[3]) else None
    return [f_out, v_out, e_out]


def ind_polar_phase(inp, default_p, min_p, max_p, smooth_beta, delta_limit):
    n = len(inp["close"])
    s = _polar_decompose(inp["close"], default_p, min_p, max_p, smooth_beta, delta_limit)
    deg_out, i_out, q_out, st_out = [None] * n, [None] * n, [None] * n, [None] * n
    for t, item in enumerate(s):
        if item[0] and math.isfinite(item[4]):
            deg_out[t] = Decimal(repr(item[4]))
            i_out[t] = item[5]
            q_out[t] = item[6]
            st_out[t] = Decimal(repr(item[7])) if math.isfinite(item[7]) else None
    return [deg_out, i_out, q_out, st_out]


def ind_rvi_volatility(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if period <= 0 or n < 2 * period - 1:
        return [out]
    stds = [None] * n
    for i in range(period - 1, n):
        win = close[i - period + 1 : i + 1]
        mean = sum(win, ZERO) / period
        sq = sum(((v - mean) ** 2 for v in win), ZERO)
        var = ZERO if period <= 1 else sq / Decimal(period - 1)
        stds[i] = Decimal(repr(math.sqrt(float(var))))
    up_std = [None] * n
    down_std = [None] * n
    for i in range(1, n):
        if i < period - 1 or stds[i] is None:
            continue
        diff = close[i] - close[i - 1]
        if diff > ZERO:
            up_std[i], down_std[i] = stds[i], ZERO
        elif diff < ZERO:
            up_std[i], down_std[i] = ZERO, stds[i]
        else:
            up_std[i], down_std[i] = ZERO, ZERO
    seed = 2 * period - 2
    avg_up = None
    avg_down = None
    for i in range(seed, n):
        if i == seed:
            if any(up_std[k] is None or down_std[k] is None for k in range(period - 1, seed + 1)):
                continue
            avg_up = sum(up_std[period - 1 : seed + 1], ZERO) / period
            avg_down = sum(down_std[period - 1 : seed + 1], ZERO) / period
        else:
            if avg_up is None or avg_down is None or up_std[i] is None or down_std[i] is None:
                continue
            avg_up = (avg_up * Decimal(period - 1) + up_std[i]) / period
            avg_down = (avg_down * Decimal(period - 1) + down_std[i]) / period
        total = avg_up + avg_down
        out[i] = FIFTY if total == ZERO else HUNDRED * (avg_up / total)
    return [out]


def ind_volume_ma(inp, period):
    vol = inp["volume"]
    n = len(vol)
    if n < period:
        return [[None] * n]
    return [sma_of(vol, period)]


def ind_volume_roc(inp, period):
    vol = inp["volume"]
    n = len(vol)
    out = [None] * n
    for i in range(period, n):
        if vol[i - period] != ZERO:
            out[i] = (vol[i] - vol[i - period]) / vol[i - period] * HUNDRED
    return [out]


def ind_vpt(inp):
    close, vol = inp["close"], inp["volume"]
    n = len(close)
    out = [ZERO]
    prev_vpt = ZERO
    for i in range(1, n):
        if close[i - 1] != ZERO:
            prev_vpt = prev_vpt + vol[i] * ((close[i] - close[i - 1]) / close[i - 1])
        out.append(prev_vpt)
    return [out]


def ind_vwma(inp, period):
    close, vol = inp["close"], inp["volume"]
    n = len(close)
    out = [None] * n
    for i in range(period - 1, n):
        sv = sum(vol[i - period + 1 : i + 1], ZERO)
        if sv != ZERO:
            spv = sum((close[j] * vol[j] for j in range(i - period + 1, i + 1)), ZERO)
            out[i] = spv / sv
    return [out]


def ind_force_index(inp):
    close, vol = inp["close"], inp["volume"]
    return [[None] + [(close[i] - close[i - 1]) * vol[i] for i in range(1, len(close))]]


def ind_elder_force_index(inp, period):
    if len(inp["close"]) < 2:
        return [[None] * len(inp["close"])]
    return [seeded_ema(ind_force_index(inp)[0], period)]


def ind_nvi(inp):
    close, vol = inp["close"], inp["volume"]
    val = Decimal(1000)
    out = [val]
    for i in range(1, len(close)):
        if vol[i - 1] > ZERO and vol[i] < vol[i - 1] and close[i - 1] != ZERO:
            val = val * (ONE + (close[i] - close[i - 1]) / close[i - 1])
        out.append(val)
    return [out]


def ind_pvi(inp):
    close, vol = inp["close"], inp["volume"]
    val = Decimal(1000)
    out = [val]
    for i in range(1, len(close)):
        if vol[i - 1] > ZERO and vol[i] > vol[i - 1] and close[i - 1] != ZERO:
            val = val * (ONE + (close[i] - close[i - 1]) / close[i - 1])
        out.append(val)
    return [out]


def ind_adl(inp):
    high, low, close, vol = inp["high"], inp["low"], inp["close"], inp["volume"]
    adl = ZERO
    out = []
    for h, l, c, v in zip(high, low, close, vol):
        rng = h - l
        mfm = ZERO if rng == ZERO else ((c - l) - (h - c)) / rng
        adl += mfm * v
        out.append(adl)
    return [out]


def ind_cmf(inp, period):
    high, low, close, vol = inp["high"], inp["low"], inp["close"], inp["volume"]
    n = len(close)
    if n < period:
        return [[None] * n]
    mfv = []
    for h, l, c, v in zip(high, low, close, vol):
        rng = h - l
        mfm = ZERO if rng == ZERO else ((c - l) - (h - c)) / rng
        mfv.append(mfm * v)
    out = [None] * n
    for i in range(period - 1, n):
        sv = sum(vol[i - period + 1 : i + 1], ZERO)
        out[i] = ZERO if sv == ZERO else sum(mfv[i - period + 1 : i + 1], ZERO) / sv
    return [out]


def ind_eom(inp, period):
    high, low, vol = inp["high"], inp["low"], inp["volume"]
    n = len(high)
    if n < 2:
        return [[None] * n]
    emv = [ZERO]
    scale = Decimal(10_000_000)
    for i in range(1, n):
        dm = (high[i] + low[i]) / Decimal(2) - (high[i - 1] + low[i - 1]) / Decimal(2)
        hl = high[i] - low[i]
        box = vol[i] / (ONE if hl == ZERO else hl)
        emv.append(ZERO if box == ZERO else dm / box * scale)
    out = [None] * n
    for i in range(period, n):
        out[i] = sum(emv[i - period + 1 : i + 1], ZERO) / period
    return [out]


def ind_mfi(inp, period):
    high, low, close, vol = inp["high"], inp["low"], inp["close"], inp["volume"]
    n = len(close)
    out = [None] * n
    if n < 2:
        return [out]
    tp = [(h + l + c) / Decimal(3) for h, l, c in zip(high, low, close)]
    for i in range(period, n):
        pos, neg = ZERO, ZERO
        for j in range(period):
            idx = i - j
            mf = tp[idx] * vol[idx]
            if tp[idx] > tp[idx - 1]:
                pos += mf
            elif tp[idx] < tp[idx - 1]:
                neg += mf
        out[i] = (FIFTY if pos == ZERO else HUNDRED) if neg == ZERO else HUNDRED - HUNDRED / (ONE + pos / neg)
    return [out]


def ind_chaikin_oscillator(inp, fast_p, slow_p):
    n = len(inp["close"])
    if n < max(fast_p, slow_p):
        return [[None] * n]
    adl = ind_adl(inp)[0]
    fast_ema = seeded_ema(adl, fast_p)
    slow_ema = seeded_ema(adl, slow_p)
    return [[None if (a is None or b is None) else a - b for a, b in zip(fast_ema, slow_ema)]]


def ind_kvo(inp, fast_p, slow_p, sig_p):
    high, low, close, vol = inp["high"], inp["low"], inp["close"], inp["volume"]
    n = len(close)
    vf = [None] * n
    prev_hlc = ZERO
    prev_dm = ZERO
    cm = ZERO
    prev_trend = 0
    for i in range(n):
        hlc = high[i] + low[i] + close[i]
        dm = high[i] - low[i]
        if i == 0:
            prev_hlc, prev_dm = hlc, dm
            continue
        trend = 1 if hlc > prev_hlc else -1
        if i == 1 or trend != prev_trend:
            cm = prev_dm + dm
        else:
            cm += dm
        vf[i] = ZERO if cm == ZERO else vol[i] * abs(Decimal(2) * dm / cm - ONE) * Decimal(trend) * HUNDRED
        prev_hlc, prev_dm, prev_trend = hlc, dm, trend
    fast = seeded_ema(vf, fast_p)
    slow = seeded_ema(vf, slow_p)
    kvo = [None if (a is None or b is None) else a - b for a, b in zip(fast, slow)]
    sig = seeded_ema(kvo, sig_p)
    hist = [None if (a is None or b is None) else a - b for a, b in zip(kvo, sig)]
    return [kvo, sig, hist]


def ind_rolling_vwap(inp, period):
    high, low, close, vol = inp["high"], inp["low"], inp["close"], inp["volume"]
    n = len(close)
    tp = [(h + l + c) / Decimal(3) for h, l, c in zip(high, low, close)]
    out = [None] * n
    for i in range(period - 1, n):
        sv = sum(vol[i - period + 1 : i + 1], ZERO)
        if sv != ZERO:
            out[i] = sum((tp[j] * vol[j] for j in range(i - period + 1, i + 1)), ZERO) / sv
    return [out]


def ind_amihud_illiquidity(inp, period):
    close, vol = inp["close"], inp["volume"]
    n = len(close)
    ill = [None] * n
    for i in range(1, n):
        if close[i] > ZERO and close[i - 1] > ZERO and vol[i] > ZERO:
            ill[i] = abs((close[i] - close[i - 1]) / close[i - 1]) / vol[i]
    out = [None] * n
    for i in range(period, n):
        vals = [ill[j] for j in range(i - period + 1, i + 1) if ill[j] is not None]
        if vals:
            out[i] = sum(vals, ZERO) / Decimal(len(vals))
    return [out]


def ind_kyles_lambda(inp, period):
    close, vol = inp["close"], inp["volume"]
    n = len(close)
    out = [None] * n
    scale = Decimal(1_000_000)
    for i in range(period, n):
        s_abs = sum((abs(close[i - j] - close[i - j - 1]) for j in range(period)), ZERO)
        sv = sum((vol[i - j] for j in range(period)), ZERO)
        out[i] = ZERO if sv == ZERO else s_abs / sv * scale
    return [out]


def ind_chaikin_volatility(inp, period, roc_p):
    high, low = inp["high"], inp["low"]
    n = len(high)
    if n < period + roc_p:
        return [[None] * n]
    spread = [h - l for h, l in zip(high, low)]
    ema = seeded_ema(spread, period)
    out = [None] * n
    for i in range(roc_p, n):
        if ema[i] is not None and ema[i - roc_p] is not None and ema[i - roc_p] != ZERO:
            out[i] = (ema[i] - ema[i - roc_p]) / ema[i - roc_p] * HUNDRED
    return [out]


def ind_choppiness_index(inp, period):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    out = [None] * n
    if period < 2 or n < period + 1:
        return [out]
    tr = true_range(high, low, close, True)
    log_p = math.log10(period)
    for i in range(period, n):
        atr_sum = sum(tr[i - period + 1 : i + 1], ZERO)
        hh = max(high[i - period + 1 : i + 1])
        ll = min(low[i - period + 1 : i + 1])
        rng = hh - ll
        if rng == ZERO or atr_sum == ZERO:
            out[i] = HUNDRED
        else:
            out[i] = Decimal(repr(100.0 * math.log10(float(atr_sum / rng)) / log_p))
    return [out]


def ind_de_marker(inp, period):
    high, low = inp["high"], inp["low"]
    n = len(high)
    out = [None] * n
    if n < 2:
        return [out]
    dmax = [ZERO] + [max(ZERO, high[i] - high[i - 1]) for i in range(1, n)]
    dmin = [ZERO] + [max(ZERO, low[i - 1] - low[i]) for i in range(1, n)]
    for i in range(period, n):
        sm = sum(dmax[i - period + 1 : i + 1], ZERO)
        sn = sum(dmin[i - period + 1 : i + 1], ZERO)
        tot = sm + sn
        out[i] = Decimal("0.5") if tot == ZERO else sm / tot
    return [out]


def ind_fisher_transform(inp, period):
    high, low = inp["high"], inp["low"]
    n = len(high)
    if n < period:
        return [[None] * n, [None] * n]
    main = [None] * n
    sig = [None] * n
    prev_v = ZERO
    prev_f = ZERO
    c_half = Decimal("0.5")
    for i in range(period - 1, n):
        hh = max(high[i - period + 1 : i + 1])
        ll = min(low[i - period + 1 : i + 1])
        mid = (high[i] + low[i]) / Decimal(2)
        rng = hh - ll
        v = ZERO if rng == ZERO else Decimal("0.66") * ((mid - ll) / rng - c_half) + Decimal("0.67") * prev_v
        v = max(Decimal("-0.999"), min(Decimal("0.999"), v))
        f = c_half * Decimal(repr(math.log(float((ONE + v) / (ONE - v))))) + c_half * prev_f
        main[i] = f
        sig[i] = prev_f
        prev_v, prev_f = v, f
    return [main, sig]


def ind_mass_index(inp, period, ema_p):
    high, low = inp["high"], inp["low"]
    n = len(high)
    if n < period:
        return [[None] * n]
    ranges = [h - l for h, l in zip(high, low)]
    e1 = seeded_ema(ranges, ema_p)
    e2 = seeded_ema(e1, ema_p)
    ratios = [None if (a is None or b is None or b == ZERO) else a / b for a, b in zip(e1, e2)]
    min_w = (2 * ema_p - 2) + (period - 1)
    out = [None] * n
    for i in range(min_w, n):
        win = ratios[i - period + 1 : i + 1]
        if all(x is not None for x in win):
            out[i] = sum(win, ZERO)
    return [out]


def ind_true_high(inp):
    high, close = inp["high"], inp["close"]
    return [[high[0]] + [max(high[i], close[i - 1]) for i in range(1, len(high))]]


def ind_true_low(inp):
    low, close = inp["low"], inp["close"]
    return [[low[0]] + [min(low[i], close[i - 1]) for i in range(1, len(low))]]


def ind_ultimate_oscillator(inp, p1, p2, p3):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    if n < 2:
        return [[None] * n]
    bp = []
    tr = []
    for i in range(1, n):
        lo = min(low[i], close[i - 1])
        hi = max(high[i], close[i - 1])
        bp.append(close[i] - lo)
        tr.append(hi - lo)
    out = [None]
    for i in range(len(bp)):
        if i < p3 - 2:
            out.append(None)
            continue
        s1b = sum(bp[max(0, i - p1 + 1) : i + 1], ZERO)
        s1t = sum(tr[max(0, i - p1 + 1) : i + 1], ZERO)
        s2b = sum(bp[max(0, i - p2 + 1) : i + 1], ZERO)
        s2t = sum(tr[max(0, i - p2 + 1) : i + 1], ZERO)
        s3b = sum(bp[max(0, i - p3 + 1) : i + 1], ZERO)
        s3t = sum(tr[max(0, i - p3 + 1) : i + 1], ZERO)
        if s1t == ZERO or s2t == ZERO or s3t == ZERO:
            out.append(None)
            continue
        avg1, avg2, avg3 = s1b / s1t, s2b / s2t, s3b / s3t
        out.append(HUNDRED * (Decimal(4) * avg1 + Decimal(2) * avg2 + avg3) / Decimal(7))
    return [out]


def ind_williams_vix_fix(inp, period):
    close, low = inp["close"], inp["low"]
    n = len(close)
    out = [None] * n
    if n < period:
        return [out]
    for i in range(period - 1, n):
        hc = max(close[i - period + 1 : i + 1])
        if hc != ZERO:
            out[i] = (hc - low[i]) / hc * HUNDRED
    return [out]


def ind_adxr(inp, period, adxr_p):
    n = len(inp["close"])
    adx = ind_adx(inp, period)[0]
    seed_idx = 2 * period - 2
    out = [None] * n
    for i in range(seed_idx + adxr_p, n):
        if adx[i] is not None and adx[i - adxr_p] is not None:
            out[i] = (adx[i] + adx[i - adxr_p]) / Decimal(2)
    return [out]


def ind_awesome_oscillator(inp, fast_p, slow_p):
    high, low = inp["high"], inp["low"]
    n = len(high)
    if n < slow_p:
        return [[None] * n]
    mp = [(h + l) / Decimal(2) for h, l in zip(high, low)]
    fast_sma = sma_of(mp, fast_p)
    slow_sma = sma_of(mp, slow_p)
    return [[None if (i < slow_p - 1 or fast_sma[i] is None or slow_sma[i] is None) else fast_sma[i] - slow_sma[i] for i in range(n)]]


def ind_acceleration_oscillator(inp, fast_p, slow_p, smooth_p):
    n = len(inp["close"])
    ao = ind_awesome_oscillator(inp, fast_p, slow_p)[0]
    out = [None] * n
    for i in range(slow_p + smooth_p - 2, n):
        if ao[i] is None:
            continue
        vals = [ao[i - j] for j in range(smooth_p) if ao[i - j] is not None]
        if vals:
            out[i] = ao[i] - sum(vals, ZERO) / Decimal(len(vals))
    return [out]


def ind_darvas_box_signal(inp, high_p, conf_p):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    if n < high_p:
        return [[None] * n]
    out = [None] * (high_p - 1)
    state = 0
    box_top = ZERO
    box_bottom = ZERO
    conf_days = 0
    for i in range(high_p - 1, n):
        period_high = max(high[i - high_p + 1 : i + 1])
        sig = None
        if state == 0:
            if high[i] >= period_high:
                box_top = high[i]
                box_bottom = low[i]
                conf_days = 0
                state = 1
        elif state == 1:
            if high[i] >= box_top:
                box_top = high[i]
                box_bottom = low[i]
                conf_days = 0
            else:
                conf_days += 1
                box_bottom = min(box_bottom, low[i])
                if conf_days >= conf_p:
                    state = 2
        else:
            if close[i] > box_top:
                sig = ONE
                state = 0
            elif close[i] < box_bottom:
                sig = -ONE
                state = 0
            else:
                sig = ZERO
        out.append(sig)
    return [out]


def ind_expected_move(inp, period, mult):
    atr = ind_atr(inp, period)[0]
    return [[None if v is None else v * mult for v in atr]]


def ind_frama(inp, period):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    out = [None] * n
    if n < period or period < 2:
        return [out]
    half = period // 2
    second = period - half
    frama = None
    ln2 = math.log(2.0)
    for i in range(period - 1, n):
        s0 = i - period + 1
        n1 = (max(high[s0 : s0 + half]) - min(low[s0 : s0 + half])) / half
        n2 = (max(high[s0 + half : s0 + period]) - min(low[s0 + half : s0 + period])) / second
        n3 = (max(high[s0 : s0 + period]) - min(low[s0 : s0 + period])) / period
        dimen = 1.0
        if n1 > ZERO and n2 > ZERO and n3 > ZERO:
            dimen = (math.log(float(n1 + n2)) - math.log(float(n3))) / ln2
        alpha_f = max(0.01, min(1.0, math.exp(-4.6 * (dimen - 1.0))))
        alpha = Decimal(repr(alpha_f))
        frama = close[i] if frama is None else alpha * close[i] + (ONE - alpha) * frama
        out[i] = frama
    return [out]


def ind_polar_amplitude_ratio(inp, atr_p, default_p, min_p, max_p):
    close = inp["close"]
    n = len(close)
    atr = ind_atr(inp, atr_p)[0]
    # Run the same Hilbert analytic-signal amplitude as _polar_decompose.
    if n < 2:
        return [[None] * n]
    smooth = [
        (Decimal(4) * close[t] + Decimal(3) * close[t - 1] + Decimal(2) * close[t - 2] + close[t - 3]) / Decimal(10)
        if t >= 3 else close[t]
        for t in range(n)
    ]
    a, b, eps = Decimal("0.0962"), Decimal("0.5769"), Decimal("1e-10")
    det, q1, i1, j_i, j_q = [ZERO] * n, [ZERO] * n, [ZERO] * n, [ZERO] * n, [ZERO] * n
    i2_prev = q2_prev = smooth_re = smooth_im = ZERO
    period = smooth_period = prev_period = Decimal(default_p)
    smooth_beta, safe_delta = Decimal("0.1"), Decimal("3.0")
    two_pi = 2.0 * math.pi
    out = [None] * n
    for t in range(n):
        amp_corr = Decimal("0.075") * prev_period + Decimal("0.54")
        det[t] = (a * smooth[t] + b * smooth[t - 2] - b * smooth[t - 4] - a * smooth[t - 6]) * amp_corr if t >= 6 else ZERO
        q1[t] = (a * det[t] + b * det[t - 2] - b * det[t - 4] - a * det[t - 6]) * amp_corr if t >= 6 else ZERO
        i1[t] = det[t - 3] if t >= 3 else ZERO
        j_i[t] = (a * i1[t] + b * i1[t - 2] - b * i1[t - 4] - a * i1[t - 6]) * amp_corr if t >= 6 else ZERO
        j_q[t] = (a * q1[t] + b * q1[t - 2] - b * q1[t - 4] - a * q1[t - 6]) * amp_corr if t >= 6 else ZERO
        i2_t = Decimal("0.2") * (i1[t] - j_q[t]) + Decimal("0.8") * i2_prev
        q2_t = Decimal("0.2") * (q1[t] + j_i[t]) + Decimal("0.8") * q2_prev
        amp = Decimal(repr(math.sqrt(float(i2_t * i2_t + q2_t * q2_t))))
        if t >= 50 and amp >= eps and atr[t] is not None and atr[t] > eps:
            out[t] = amp / atr[t]
        re = i2_t * i2_prev + q2_t * q2_prev
        im = i2_t * q2_prev - q2_t * i2_prev
        i2_prev, q2_prev = i2_t, q2_t
        smooth_re = Decimal("0.2") * re + Decimal("0.8") * smooth_re
        smooth_im = Decimal("0.2") * im + Decimal("0.8") * smooth_im
        mag_sq = float(smooth_re * smooth_re + smooth_im * smooth_im)
        raw_p = prev_period
        if mag_sq > float(eps):
            dp = math.atan2(float(smooth_im), float(smooth_re))
            if dp > 0.001:
                pv = two_pi / dp
                raw_p = Decimal(repr(pv)) if math.isfinite(pv) else prev_period
        raw_p = max(Decimal("0.67") * prev_period, min(Decimal("1.5") * prev_period, raw_p))
        raw_p = max(prev_period - safe_delta, min(prev_period + safe_delta, raw_p))
        raw_p = max(Decimal(min_p), min(Decimal(max_p), raw_p))
        period = smooth_beta * raw_p + (ONE - smooth_beta) * period
        smooth_period = Decimal("0.33") * period + Decimal("0.67") * smooth_period
        prev_period = period
    return [out]


def ind_smi(inp, period, s1, s2, sig_p):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    if n < period + s1 + s2 - 2:
        return [[None] * n, [None] * n]
    d_vals = [None] * n
    hl_vals = [None] * n
    for i in range(period - 1, n):
        hh = max(high[i - period + 1 : i + 1])
        ll = min(low[i - period + 1 : i + 1])
        d_vals[i] = close[i] - (hh + ll) / Decimal(2)
        hl_vals[i] = hh - ll
    e2_d = seeded_ema(seeded_ema(d_vals, s1), s2)
    e2_hl = seeded_ema(seeded_ema(hl_vals, s1), s2)
    main = [None] * n
    for i in range(n):
        if e2_d[i] is not None and e2_hl[i] is not None:
            half_hl = Decimal("0.5") * e2_hl[i]
            main[i] = ZERO if half_hl == ZERO else HUNDRED * (e2_d[i] / half_hl)
    sig = seeded_ema(main, sig_p)
    return [main, sig]


def ind_super_trend(inp, period, mult):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    atr = ind_atr(inp, period)[0]
    out = [None] * n
    upper = None
    lower = None
    is_up = True
    for i in range(1, n):
        if atr[i] is None:
            continue
        hl2 = (high[i] + low[i]) / Decimal(2)
        b_up = hl2 + mult * atr[i]
        b_lo = hl2 - mult * atr[i]
        prev_c = close[i - 1]
        if upper is None:
            upper, lower = b_up, b_lo
        else:
            upper = b_up if (b_up < upper or prev_c > upper) else upper
            lower = b_lo if (b_lo > lower or prev_c < lower) else lower
        if close[i] > upper:
            is_up = True
        elif close[i] < lower:
            is_up = False
        out[i] = lower if is_up else upper
    return [out]


def ind_vortex_signal(inp, period):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    out = [None] * n
    if n < period or period <= 0:
        return [out]
    tr = [max(high[i], close[i - 1]) - min(low[i], close[i - 1]) for i in range(1, n)]
    pvm = [abs(high[i] - low[i - 1]) for i in range(1, n)]
    nvm = [abs(low[i] - high[i - 1]) for i in range(1, n)]
    for i in range(period, n):
        s_tr = sum(tr[i - period : i], ZERO)
        if s_tr != ZERO:
            s_p = sum(pvm[i - period : i], ZERO)
            s_n = sum(nvm[i - period : i], ZERO)
            out[i] = ONE if (s_p / s_tr) > (s_n / s_tr) else -ONE
    return [out]


_PRIMES_MAX = 2_000_000
_PRIMES_CACHE = None


def _get_primes():
    global _PRIMES_CACHE
    if _PRIMES_CACHE is None:
        sieve = bytearray([1]) * (_PRIMES_MAX + 1)
        sieve[0] = sieve[1] = 0
        limit = math.isqrt(_PRIMES_MAX)
        for p in range(2, limit + 1):
            if sieve[p]:
                sieve[p * p :: p] = bytearray(len(range(p * p, _PRIMES_MAX + 1, p)))
        _PRIMES_CACHE = [i for i, v in enumerate(sieve) if v]
    return _PRIMES_CACHE


def _find_nearest_primes(val):
    primes = _get_primes()
    if val <= 2:
        return 2, 2
    if val >= primes[-1]:
        return primes[-1], primes[-1]
    idx = bisect.bisect_left(primes, val)
    if primes[idx] == val:
        return val, val
    return primes[idx - 1], primes[idx]


def ind_aroon(inp, period):
    high, low = inp["high"], inp["low"]
    n = len(high)
    osc, up, down = [None] * n, [None] * n, [None] * n
    for i in range(period, n):
        d_high, d_low = 0, 0
        hi_v = high[i]
        lo_v = low[i]
        for j in range(1, period + 1):
            if high[i - j] > hi_v:
                hi_v = high[i - j]
                d_high = j
            if low[i - j] < lo_v:
                lo_v = low[i - j]
                d_low = j
        u = (Decimal(period - d_high) / period) * HUNDRED
        d = (Decimal(period - d_low) / period) * HUNDRED
        up[i] = u
        down[i] = d
        osc[i] = u - d
    return [osc, up, down]


def ind_chandelier_exit(inp, period, mult):
    high, low = inp["high"], inp["low"]
    n = len(high)
    atr = ind_atr(inp, period)[0]
    long_stop, short_stop = [None] * n, [None] * n
    for i in range(period - 1, n):
        if i >= len(atr) or atr[i] is None:
            continue
        hh = max(high[i - period + 1 : i + 1])
        ll = min(low[i - period + 1 : i + 1])
        dist = mult * atr[i]
        long_stop[i] = hh - dist
        short_stop[i] = ll + dist
    return [long_stop, short_stop]


def ind_dmi(inp, period):
    _, pdi, mdi = ind_adx(inp, period)
    return [pdi, pdi, mdi]


def ind_donchian(inp, period):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    mid, upper, lower, pos = [None] * n, [None] * n, [None] * n, [None] * n
    for i in range(period - 1, n):
        u = max(high[i - period + 1 : i + 1])
        l = min(low[i - period + 1 : i + 1])
        upper[i] = u
        lower[i] = l
        mid[i] = (u + l) / Decimal(2)
        delta = u - l
        pos[i] = Decimal("0.5") if delta == ZERO else min(ONE, max(ZERO, (close[i] - l) / delta))
    return [mid, upper, lower, pos]


def ind_elder_ray(inp, period):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    ema = seeded_ema(close, period)
    main, bull, bear = [None] * n, [None] * n, [None] * n
    for i in range(n):
        if ema[i] is None:
            continue
        bu = high[i] - ema[i]
        be = low[i] - ema[i]
        bull[i] = bu
        bear[i] = be
        main[i] = bu + be
    return [main, bull, bear]


def ind_vortex(inp, period):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    main, vp, vm = [None] * n, [None] * n, [None] * n
    if n < 2:
        return [main, vp, vm]
    vm_p = [ZERO] + [abs(high[i] - low[i - 1]) for i in range(1, n)]
    vm_m = [ZERO] + [abs(low[i] - high[i - 1]) for i in range(1, n)]
    tr = [high[0] - low[0]] + [
        max(high[i] - low[i], max(abs(high[i] - close[i - 1]), abs(low[i] - close[i - 1])))
        for i in range(1, n)
    ]
    for i in range(period, n):
        s_vp = sum(vm_p[i - period + 1 : i + 1], ZERO)
        s_vm = sum(vm_m[i - period + 1 : i + 1], ZERO)
        s_tr = sum(tr[i - period + 1 : i + 1], ZERO)
        if s_tr != ZERO:
            vi_p = s_vp / s_tr
            vi_m = s_vm / s_tr
            vp[i] = vi_p
            vm[i] = vi_m
            main[i] = vi_p - vi_m
    return [main, vp, vm]


def ind_ichimoku(inp, tenkan_p, kijun_p, senkou_p):
    high, low = inp["high"], inp["low"]
    n = len(high)
    displacement = 26

    def midpoint(end_idx, p):
        hh = max(high[end_idx - p + 1 : end_idx + 1])
        ll = min(low[end_idx - p + 1 : end_idx + 1])
        return (hh + ll) / Decimal(2)

    tenkan = [None if i < tenkan_p - 1 else midpoint(i, tenkan_p) for i in range(n)]
    kijun = [None if i < kijun_p - 1 else midpoint(i, kijun_p) for i in range(n)]
    span_a = [None] * (n + displacement)
    span_b = [None] * (n + displacement)
    for i in range(n):
        if tenkan[i] is not None and kijun[i] is not None:
            span_a[i + displacement] = (tenkan[i] + kijun[i]) / Decimal(2)
        if i >= senkou_p - 1:
            span_b[i + displacement] = midpoint(i, senkou_p)
    return [tenkan, kijun, span_a[:n], span_b[:n]]


def ind_keltner(inp, ema_p, atr_p, mult):
    close = inp["close"]
    n = len(close)
    emas = seeded_ema(close, ema_p)
    atr = ind_atr(inp, atr_p)[0]
    mid, upper, lower = [None] * n, [None] * n, [None] * n
    for i in range(n):
        if emas[i] is None or i >= len(atr) or atr[i] is None:
            continue
        mid[i] = emas[i]
        upper[i] = emas[i] + mult * atr[i]
        lower[i] = emas[i] - mult * atr[i]
    return [mid, upper, lower]


def ind_murrey_math(inp, period):
    high, low = inp["high"], inp["low"]
    n = len(high)
    levels = [[None] * n for _ in range(9)]
    for i in range(period - 1, n):
        hh = max(high[i - period + 1 : i + 1])
        ll = min(low[i - period + 1 : i + 1])
        interval = (hh - ll) / Decimal(8)
        for k in range(8):
            levels[k][i] = ll + interval * k
        levels[8][i] = hh
    return [levels[4]] + levels


def ind_parabolic_sar(inp, accel_start, accel_step, accel_max):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    if n < 2:
        return [[None] * n, [None] * n]
    is_up = close[1] >= close[0]
    sar = low[0] if is_up else high[0]
    ep = high[0] if is_up else low[0]
    af = accel_start
    sars = [None] * n
    flags = [None] * n
    for i in range(1, n):
        prev_sar = sar
        sar = prev_sar + af * (ep - prev_sar)
        if is_up:
            if low[i] < sar:
                is_up = False
                sar = ep
                ep = low[i]
                af = accel_start
            else:
                if high[i] > ep:
                    ep = high[i]
                    af = min(af + accel_step, accel_max)
                sar = min(sar, min(low[i - 1], low[i - 2] if i >= 2 else low[i - 1]))
        else:
            if high[i] > sar:
                is_up = True
                sar = ep
                ep = high[i]
                af = accel_start
            else:
                if low[i] < ep:
                    ep = low[i]
                    af = min(af + accel_step, accel_max)
                sar = max(sar, max(high[i - 1], high[i - 2] if i >= 2 else high[i - 1]))
        sars[i] = sar
        flags[i] = ONE if is_up else ZERO
    return [sars, flags]


def ind_prime_number_bands(inp, period, scale_mult):
    high, low = inp["high"], inp["low"]
    n = len(high)
    mid, upper, lower = [None] * n, [None] * n, [None] * n
    for i in range(period - 1, n):
        hh = max(high[i - period + 1 : i + 1])
        ll = min(low[i - period + 1 : i + 1])
        raw_hi = int((hh * scale_mult).quantize(ONE, rounding=ROUND_HALF_UP))
        raw_lo = int((ll * scale_mult).quantize(ONE, rounding=ROUND_HALF_UP))
        s_hi = max(2, min(_PRIMES_MAX, raw_hi))
        s_lo = max(2, min(_PRIMES_MAX, raw_lo))
        _, up_p = _find_nearest_primes(s_hi)
        lo_p, _ = _find_nearest_primes(s_lo)
        ub = Decimal(up_p) / scale_mult
        lb = Decimal(lo_p) / scale_mult
        upper[i] = ub
        lower[i] = lb
        mid[i] = (ub + lb) / Decimal(2)
    return [mid, upper, lower]


def ind_prime_number_oscillator(inp, scale_mult, _consec, _lookback, _tol):
    close = inp["close"]
    out = []
    for price in close:
        if price <= ZERO:
            out.append(ZERO)
            continue
        raw = int((price * scale_mult).quantize(ONE, rounding=ROUND_HALF_UP))
        scaled = max(2, min(_PRIMES_MAX, raw))
        lo_p, up_p = _find_nearest_primes(scaled)
        du = Decimal(up_p - scaled)
        dl = Decimal(scaled - lo_p)
        if du < dl:
            out.append(du / scale_mult)
        elif dl < du:
            out.append(-dl / scale_mult)
        else:
            out.append(ZERO)
    return [out]


def ind_bop(inp):
    opened, high, low, close = inp["open"], inp["high"], inp["low"], inp["close"]
    out = []
    for o, h, l, c in zip(opened, high, low, close):
        rng = h - l
        out.append(ZERO if rng == ZERO else (c - o) / rng)
    return [out]


def ind_qstick(inp, period):
    diff = [c - o for o, c in zip(inp["open"], inp["close"])]
    return [sma_of(diff, period)]


def ind_rvi(inp, period):
    opened, high, low, close = inp["open"], inp["high"], inp["low"], inp["close"]
    n = len(close)
    if n < period + 3:
        return [[None] * n, [None] * n]
    six = Decimal(6)
    two = Decimal(2)
    num = [ZERO] * n
    den = [ZERO] * n
    for i in range(3, n):
        a = close[i] - opened[i]
        b = close[i - 1] - opened[i - 1]
        c = close[i - 2] - opened[i - 2]
        d = close[i - 3] - opened[i - 3]
        num[i] = (a + two * b + two * c + d) / six
        e = high[i] - low[i]
        f = high[i - 1] - low[i - 1]
        g = high[i - 2] - low[i - 2]
        h = high[i - 3] - low[i - 3]
        den[i] = (e + two * f + two * g + h) / six
    rvi = [None] * n
    sig = [None] * n
    valid_count = 0
    for i in range(period + 2, n):
        num_sum = sum(num[i - period + 1 : i + 1], ZERO)
        den_sum = sum(den[i - period + 1 : i + 1], ZERO)
        if den_sum == ZERO:
            val = ZERO if num_sum == ZERO else None
        else:
            val = num_sum / den_sum
        rvi[i] = val
        if val is not None:
            valid_count += 1
        if valid_count >= 4 and i >= 3 and all(rvi[i - k] is not None for k in range(4)):
            sig[i] = (rvi[i] + two * rvi[i - 1] + two * rvi[i - 2] + rvi[i - 3]) / six
    return [rvi, sig]


def ind_garman_klass_volatility(inp, period, annualize, periods_per_year):
    opened, high, low, close = inp["open"], inp["high"], inp["low"], inp["close"]
    n = len(close)
    c_o_w = 2.0 * math.log(2.0) - 1.0
    if period == 1 and not annualize:
        out = []
        for o, h, l, c in zip(opened, high, low, close):
            if o <= 0 or h <= 0 or l <= 0 or c <= 0:
                out.append(None)
                continue
            hl = math.log(float(h / l))
            co = math.log(float(c / o))
            var = 0.5 * hl * hl - c_o_w * co * co
            out.append(None if not math.isfinite(var) or var < 0.0 else Decimal.from_float(math.sqrt(var)))
        return [out]
    variances = [0.0] * n
    valid = [False] * n
    for k in range(n):
        o, h, l, c = opened[k], high[k], low[k], close[k]
        if o <= 0 or h <= 0 or l <= 0 or c <= 0:
            continue
        hl = math.log(float(h / l))
        co = math.log(float(c / o))
        var = 0.5 * hl * hl - c_o_w * co * co
        if math.isfinite(var):
            variances[k] = var
            valid[k] = True
    annual = math.sqrt(periods_per_year) if annualize else 1.0
    out = [None] * n
    for i in range(period - 1, n):
        if all(valid[i - period + 1 : i + 1]):
            mean_var = sum(variances[i - period + 1 : i + 1]) / period
            out[i] = Decimal.from_float(math.sqrt(max(0.0, mean_var)) * annual)
    return [out]


def ind_rogers_satchell_volatility(inp, period, annualize, periods_per_year):
    opened, high, low, close = inp["open"], inp["high"], inp["low"], inp["close"]
    n = len(close)
    contrib = [0.0] * n
    valid = [False] * n
    for k in range(n):
        o, h, l, c = float(opened[k]), float(high[k]), float(low[k]), float(close[k])
        if o <= 0.0 or h <= 0.0 or l <= 0.0 or c <= 0.0:
            continue
        v = math.log(h / c) * math.log(h / o) + math.log(l / c) * math.log(l / o)
        if math.isfinite(v):
            contrib[k] = v
            valid[k] = True
    annual = math.sqrt(periods_per_year) if annualize else 1.0
    out = [None] * n
    for i in range(period - 1, n):
        if all(valid[i - period + 1 : i + 1]):
            mean_v = sum(contrib[i - period + 1 : i + 1]) / period
            out[i] = Decimal.from_float(math.sqrt(max(0.0, mean_v)) * annual * 100.0)
    return [out]


def ind_yang_zhang_volatility(inp, period):
    opened, high, low, close = inp["open"], inp["high"], inp["low"], inp["close"]
    n = len(close)
    out = [None] * n
    if period < 2 or n < period:
        return [out]
    valid = [False] * n
    ov = [0.0] * n
    oc = [0.0] * n
    rs = [0.0] * n
    for m in range(1, n):
        o, h, l, c = float(opened[m]), float(high[m]), float(low[m]), float(close[m])
        pc = float(close[m - 1])
        if o <= 0.0 or h <= 0.0 or l <= 0.0 or c <= 0.0 or pc <= 0.0:
            continue
        valid[m] = True
        ov[m] = math.log(o / pc)
        cm = math.log(c / o)
        oc[m] = cm
        um = math.log(h / o)
        dm = math.log(l / o)
        rs[m] = um * (um - cm) + dm * (dm - cm)
    k = 0.34 / (1.34 + (period + 1.0) / (period - 1.0))
    for i in range(period - 1, n):
        start = i - period + 1
        if not all(valid[start : i + 1]):
            continue
        mean_o = sum(ov[start : i + 1]) / period
        mean_c = sum(oc[start : i + 1]) / period
        var_o = sum((ov[m] - mean_o) ** 2 for m in range(start, i + 1)) / (period - 1)
        var_c = sum((oc[m] - mean_c) ** 2 for m in range(start, i + 1)) / (period - 1)
        var_rs = sum(rs[start : i + 1]) / period
        yz_var = max(0.0, var_o + k * var_c + (1.0 - k) * var_rs)
        out[i] = Decimal.from_float(math.sqrt(yz_var) * 100.0)
    return [out]


def ind_alma(inp, period, offset, sigma):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < period or period <= 0 or sigma <= 0:
        return [out]
    m = offset * (period - 1)
    s = period / sigma
    two_ss = 2.0 * s * s
    weights = [Decimal.from_float(math.exp(-((j - m) ** 2) / two_ss)) for j in range(period)]
    w_sum = sum(weights, ZERO)
    for i in range(period - 1, n):
        window = close[i - period + 1 : i + 1]
        out[i] = sum((p * w for p, w in zip(window, weights)), ZERO) / w_sum
    return [out]


def _bspline_kernel(degree, z):
    az = abs(z)
    if degree == 1:
        return 1.0 - az if az < 1.0 else 0.0
    if degree == 2:
        if az < 0.5:
            return 0.75 - az * az
        if az < 1.5:
            d = 1.5 - az
            return 0.5 * d * d
        return 0.0
    if degree == 3:
        if az < 1.0:
            return (2.0 / 3.0) - az * az + 0.5 * az * az * az
        if az < 2.0:
            d = 2.0 - az
            return (1.0 / 6.0) * d * d * d
        return 0.0
    half_sup = (degree + 1) * 0.5
    if az >= half_sup:
        return 0.0
    total = 0.0
    n = degree + 1
    inv_fact = 1.0 / math.factorial(degree)
    for k in range(n + 1):
        base = z + half_sup - k
        if base > 0.0:
            term = (base ** degree) * math.comb(n, k)
            total += -term if (k & 1) else term
    return max(0.0, total * inv_fact)


def ind_bsma(inp, period, degree, offset, sigma):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < period:
        return [out]
    m = offset * (period - 1)
    s = period / sigma
    if s <= 1e-12:
        s = 1.0
    raw = [_bspline_kernel(degree, (j - m) / s) for j in range(period)]
    total = sum(raw)
    if total > 1e-12:
        weights = [Decimal.from_float(w / total) for w in raw]
    else:
        weights = [ZERO] * period
        weights[period - 1 if offset >= 0.5 else 0] = ONE
    for i in range(period - 1, n):
        window = close[i - period + 1 : i + 1]
        out[i] = sum((p * w for p, w in zip(window, weights)), ZERO)
    return [out]


def ind_clothoid_moving_average(inp, period, offset, sigma):
    close = inp["close"]
    n = len(close)
    ma = [None] * n
    lag_out = [None] * n
    neff_out = [None] * n
    period = max(2, period)
    m = min(1.0, max(0.0, offset)) * (period - 1)
    s = period / max(0.001, sigma)
    half_pi = math.pi * 0.5
    raw = []
    for j in range(period):
        u = (j - m) / s
        u2 = u * u
        if u2 >= 1.0:
            raw.append(0.0)
        else:
            raw.append(max(0.0, math.cos(half_pi * u2) * math.exp(-0.5 * u2)))
    sum_raw = sum(raw)
    if sum_raw <= 1e-12:
        return [ma, lag_out, neff_out]
    q = [Decimal.from_float(r / sum_raw) for r in raw]
    lag = sum((q[j] * Decimal(period - 1 - j) for j in range(period)), ZERO)
    sum_sq = sum((w * w for w in q), ZERO)
    n_eff = ONE / sum_sq if sum_sq > ZERO else ZERO
    for i in range(period - 1, n):
        window = close[i - period + 1 : i + 1]
        ma[i] = sum((p * w for p, w in zip(window, q)), ZERO)
        lag_out[i] = lag
        neff_out[i] = n_eff
    return [ma, lag_out, neff_out]


def ind_clothoid_oscillator(inp, period, decay_alpha, signal_period):
    close = inp["close"]
    n = len(close)
    period = max(4, period)
    signal_period = max(1, signal_period)
    main = [None] * n
    raw_c = [None] * n
    p_dec = Decimal(period)
    for i in range(period - 1, n):
        win = close[i - period + 1 : i + 1]
        base = win[-1]
        mean = sum(win, ZERO) / p_dec
        var = sum(((x - mean) * (x - mean) for x in win), ZERO) / p_dec
        scale = max(math.sqrt(float(var)), max(0.0001, float(abs(base)) * 1e-4))
        s = [0.0] * 7
        sy = [0.0] * 4
        alpha_n = decay_alpha / period
        for k in range(period):
            t = float(k - (period - 1))
            t2 = t * t
            t3 = t2 * t
            t4 = t2 * t2
            t5 = t3 * t2
            t6 = t3 * t3
            w = math.exp(alpha_n * t)
            y = float(win[k] - base) / scale
            s[0] += w
            s[1] += w * t
            s[2] += w * t2
            s[3] += w * t3
            s[4] += w * t4
            s[5] += w * t5
            s[6] += w * t6
            sy[0] += w * y
            sy[1] += w * y * t
            sy[2] += w * y * t2
            sy[3] += w * y * t3
        mat = [[s[r + c] for c in range(4)] + [sy[r]] for r in range(4)]
        ok = True
        for col in range(4):
            max_row = max(range(col, 4), key=lambda r: abs(mat[r][col]))
            if abs(mat[max_row][col]) < 1e-12:
                ok = False
                break
            mat[col], mat[max_row] = mat[max_row], mat[col]
            piv = mat[col][col]
            for r in range(col + 1, 4):
                fac = mat[r][col] / piv
                for c in range(col, 5):
                    mat[r][c] -= fac * mat[col][c]
        if not ok:
            continue
        x = [0.0] * 4
        for r in range(3, -1, -1):
            val = mat[r][4] - sum(mat[r][c] * x[c] for c in range(r + 1, 4))
            if abs(mat[r][r]) < 1e-12:
                ok = False
                break
            x[r] = val / mat[r][r]
        if not ok:
            continue
        v = min(10.0, max(-10.0, x[1]))
        a = min(10.0, max(-10.0, 2.0 * x[2]))
        j = min(20.0, max(-20.0, 6.0 * x[3]))
        one_v2 = 1.0 + v * v
        c_rate = (j * one_v2 - 3.0 * v * a * a) / (one_v2 ** 3)
        raw_c[i] = Decimal.from_float(c_rate)
        main[i] = Decimal.from_float(min(100.0, max(-100.0, c_rate * 100.0)))
    sig = [None] * n
    hist = [None] * n
    if signal_period <= 1:
        for i in range(n):
            if main[i] is not None:
                sig[i] = main[i]
                hist[i] = ZERO
    else:
        k_mult = Decimal(2) / Decimal(signal_period + 1)
        cur_sig = None
        seed = []
        for i in range(n):
            val = main[i]
            if val is None:
                seed.clear()
                cur_sig = None
                continue
            if cur_sig is None:
                seed.append(val)
                if len(seed) == signal_period:
                    cur_sig = sum(seed, ZERO) / Decimal(signal_period)
                    sig[i] = cur_sig
                    hist[i] = val - cur_sig
            else:
                cur_sig = (val - cur_sig) * k_mult + cur_sig
                sig[i] = cur_sig
                hist[i] = val - cur_sig
    return [main, sig, hist, raw_c]


def ind_jma(inp, period, phase):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < period or period <= 1:
        return [out]
    phase_ratio = 0.5 if phase < -100.0 else (2.5 if phase > 100.0 else phase / 100.0 + 1.5)
    beta = 0.45 * (period - 1) / (0.45 * (period - 1) + 2.0)
    kv = math.log(math.sqrt(period - 1)) / (math.log(2.0) * 2.0)
    power = max(math.floor(kv + 2.0), 2.0)
    alpha = beta ** power
    e0 = e1 = e2 = jma = 0.0
    for i in range(n):
        price = float(close[i])
        if i == 0:
            e0 = price
            jma = price
            continue
        e0 = (1.0 - alpha) * price + alpha * e0
        e1 = (price - e0) * (1.0 - beta) + beta * e1
        e2 = (e0 + phase_ratio * e1 - jma) * ((1.0 - alpha) ** 2) + (alpha ** 2) * e2
        jma += e2
        if i + 1 > period:
            out[i] = Decimal.from_float(jma)
    return [out]


def ind_ma_deviation_rate(inp, period, ma_type):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < period or period <= 0:
        return [out]
    ma = seeded_ema(close, period) if ma_type == 2 else sma_of(close, period)
    for i in range(n):
        if ma[i] is not None and ma[i] != ZERO:
            out[i] = ((close[i] - ma[i]) / ma[i]) * HUNDRED
    return [out]


def ind_skewness_kurtosis(inp, period, use_log_return):
    close = inp["close"]
    n = len(close)
    g1_out = [None] * n
    g2_out = [None] * n
    if n <= period or period < 4:
        return [g1_out, g2_out]
    rets = [None] * n
    for i in range(1, n):
        p0, p1 = float(close[i - 1]), float(close[i])
        if use_log_return:
            if p0 > 0.0 and p1 > 0.0:
                rets[i] = math.log(p1 / p0)
        else:
            if p0 > 0.0:
                rets[i] = (p1 - p0) / p0
    for i in range(period, n):
        win = rets[i - period + 1 : i + 1]
        if any(r is None for r in win):
            continue
        mean = sum(win) / period
        m2 = sum((r - mean) ** 2 for r in win)
        if not (m2 / period > 1e-14):
            continue
        m3 = sum((r - mean) ** 3 for r in win)
        m4 = sum((r - mean) ** 4 for r in win)
        b1 = (m3 / period) / ((m2 / period) ** 1.5)
        b2 = (m4 / period) / ((m2 / period) ** 2) - 3.0
        g1 = math.sqrt(period * (period - 1.0)) / (period - 2.0) * b1
        g2 = (period - 1.0) / ((period - 2.0) * (period - 3.0)) * ((period + 1.0) * b2 + 6.0)
        g1_out[i] = Decimal.from_float(g1)
        g2_out[i] = Decimal.from_float(g2)
    return [g1_out, g2_out]


def ind_standard_deviation(inp, period, is_population):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if period <= 0 or n < period:
        return [out]
    for i in range(period - 1, n):
        win = close[i - period + 1 : i + 1]
        mean = sum(win, ZERO) / Decimal(period)
        sum_sq = sum(((v - mean) * (v - mean) for v in win), ZERO)
        if period <= 1:
            var = ZERO
        else:
            var = sum_sq / Decimal(period if is_population else period - 1)
        out[i] = Decimal.from_float(math.sqrt(float(var)))
    return [out]


def _simple_returns_dec(close):
    return [((close[i] - close[i - 1]) / close[i - 1]) if close[i - 1] > ZERO else None for i in range(1, len(close))]


def ind_cvar(inp, period, confidence_level):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < 2 or period >= n:
        return [out]
    rets = _simple_returns_dec(close)
    var_idx = math.floor((1.0 - confidence_level) * period)
    tail_count = min(var_idx + 1, period)
    for i in range(n - 1):
        if i < period - 1:
            continue
        win = rets[i - period + 1 : i + 1]
        if any(r is None for r in win):
            continue
        win_sorted = sorted(win)
        out[i + 1] = sum(win_sorted[:tail_count], ZERO) / Decimal(tail_count)
    return [out]


def ind_var(inp, period, confidence_level):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n < period + 1 or period <= 0:
        return [out]
    rets = _simple_returns_dec(close)
    idx = max(0, min(period - 1, math.floor((1.0 - confidence_level) * period)))
    for i in range(period, n):
        win = rets[i - period : i]
        if any(r is None for r in win):
            continue
        out[i] = sorted(win)[idx]
    return [out]


def _cf_deriv(z, g1, g2):
    return 1.0 + z * g1 / 3.0 + ((3.0 * z * z - 3.0) * g2 / 24.0) - (((6.0 * z * z - 5.0) * g1 * g1) / 36.0)


def _cf_monotone_on_tail(z, g1, g2):
    if not (_cf_deriv(z, g1, g2) > 0.0 and _cf_deriv(0.0, g1, g2) > 0.0):
        return False
    a = g2 / 8.0 - g1 * g1 / 6.0
    if a > 0.0:
        vertex = -(g1 / 3.0) / (2.0 * a)
        if z < vertex < 0.0:
            return _cf_deriv(vertex, g1, g2) > 0.0
    return True


def ind_cornish_fisher_var(inp, period, confidence_level):
    close = inp["close"]
    n = len(close)
    cf_out, g_out, psr_out = [None] * n, [None] * n, [None] * n
    if n <= period or period < 4:
        return [cf_out, g_out, psr_out]
    rets = [((float(close[i]) - float(close[i - 1])) / float(close[i - 1])) if close[i - 1] > ZERO else None for i in range(1, n)]
    z = statistics.NormalDist().inv_cdf(1.0 - confidence_level)
    inv_sqrt2 = 1.0 / math.sqrt(2.0)
    for i in range(period, n):
        win = rets[i - period : i]
        if any(r is None for r in win):
            continue
        mean = sum(win) / period
        m2 = sum((r - mean) ** 2 for r in win)
        if not (m2 / period > 1e-14):
            continue
        m3 = sum((r - mean) ** 3 for r in win)
        m4 = sum((r - mean) ** 4 for r in win)
        s = math.sqrt(m2 / (period - 1))
        g_out[i] = Decimal.from_float(mean + z * s)
        b1 = (m3 / period) / ((m2 / period) ** 1.5)
        b2 = (m4 / period) / ((m2 / period) ** 2) - 3.0
        g1 = math.sqrt(period * (period - 1.0)) / (period - 2.0) * b1
        g2 = (period - 1.0) / ((period - 2.0) * (period - 3.0)) * ((period + 1.0) * b2 + 6.0)
        if _cf_monotone_on_tail(z, g1, g2):
            z_cf = z + ((z * z - 1.0) * g1 / 6.0) + ((z ** 3 - 3.0 * z) * g2 / 24.0) - (((2.0 * (z ** 3) - 5.0 * z) * g1 * g1) / 36.0)
            cf_out[i] = Decimal.from_float(mean + z_cf * s)
        sr = mean / s
        rad = 1.0 - g1 * sr + ((g2 + 2.0) / 4.0) * sr * sr
        if rad > 1e-14:
            stat = sr * math.sqrt(period - 1.0) / math.sqrt(rad)
            psr_out[i] = Decimal.from_float(0.5 * math.erfc(-stat * inv_sqrt2))
    return [cf_out, g_out, psr_out]


def ind_downside_deviation(inp, period, target_return):
    close = inp["close"]
    n = len(close)
    dn_out, up_out, sort_out, asym_out = [None] * n, [None] * n, [None] * n, [None] * n
    if n <= period:
        return [dn_out, up_out, sort_out, asym_out]
    rets = _simple_returns_dec(close)
    p_dec = Decimal(period)
    eps_dev = Decimal("1e-10")
    eps_var = Decimal("1e-14")
    for i in range(period, n):
        win = rets[i - period : i]
        if any(r is None for r in win):
            continue
        sum_r = sum(win, ZERO)
        down_sq = ZERO
        up_sq = ZERO
        for r in win:
            ex = r - target_return
            if ex < ZERO:
                down_sq += ex * ex
            else:
                up_sq += ex * ex
        dv = down_sq / p_dec
        uv = up_sq / p_dec
        sm = Decimal.from_float(math.sqrt(float(dv)))
        sp = Decimal.from_float(math.sqrt(float(uv)))
        dn_out[i] = sm
        up_out[i] = sp
        if sm >= eps_dev:
            sort_out[i] = ((sum_r / p_dec) - target_return) / sm
        tot_v = dv + uv
        if tot_v > eps_var:
            asym_out[i] = (uv - dv) / tot_v
    return [dn_out, up_out, sort_out, asym_out]


def ind_parkinson_volatility(inp, period, annualize, periods_per_year):
    high, low = inp["high"], inp["low"]
    n = len(high)
    denom = 4.0 * math.log(2.0)
    contrib = [0.0] * n
    valid = [False] * n
    for k in range(n):
        h, l = float(high[k]), float(low[k])
        if h <= 0.0 or l <= 0.0:
            continue
        lr = math.log(h / l)
        v = lr * lr / denom
        if math.isfinite(v):
            contrib[k] = v
            valid[k] = True
    annual = math.sqrt(periods_per_year) if annualize else 1.0
    out = [None] * n
    for i in range(period - 1, n):
        if all(valid[i - period + 1 : i + 1]):
            mean_v = sum(contrib[i - period + 1 : i + 1]) / period
            out[i] = Decimal.from_float(math.sqrt(max(0.0, mean_v)) * annual * 100.0)
    return [out]


def ind_rolling_max_drawdown(inp, period, as_percent):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    for i in range(period - 1, n):
        win = close[i - period + 1 : i + 1]
        if any(v <= ZERO for v in win):
            continue
        peak = ZERO
        worst = ZERO
        for v in win:
            if v > peak:
                peak = v
            dd = (peak - v) / peak
            if dd > worst:
                worst = dd
        out[i] = worst * HUNDRED if as_percent else worst
    return [out]


def ind_rolling_sharpe(inp, period, use_log_return, annualize, periods_per_year, annual_rf):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n <= period or period < 2:
        return [out]
    rets = [None] * (n - 1)
    for i in range(1, n):
        p0, p1 = float(close[i - 1]), float(close[i])
        if use_log_return:
            if p0 > 0.0 and p1 > 0.0:
                rets[i - 1] = math.log(p1 / p0)
        else:
            if p0 > 0.0:
                rets[i - 1] = (p1 - p0) / p0
    rf_bar = float(annual_rf / Decimal(periods_per_year))
    scale = math.sqrt(periods_per_year) if annualize else 1.0
    for i in range(period, n):
        win = rets[i - period : i]
        if any(r is None for r in win):
            continue
        mean = sum(win) / period
        m2 = sum((r - mean) ** 2 for r in win)
        if not (math.sqrt(m2 / period) >= max(1e-10, 1e-12 * abs(mean))):
            continue
        stdev = math.sqrt(m2 / (period - 1))
        if stdev <= 1e-15:
            continue
        out[i] = Decimal.from_float(((mean - rf_bar) / stdev) * scale)
    return [out]


def ind_hilbert_sine(inp, default_p, min_p, max_p, smooth_beta, delta_limit):
    n = len(inp["close"])
    s = _hilbert_decompose_full(inp["close"], default_p, min_p, max_p, smooth_beta, delta_limit, 1)
    sine_out, lead_out = [None] * n, [None] * n
    shift = math.pi / 4.0
    for t, item in enumerate(s):
        if item[0]:
            phase_rad = item[8]
            sine_out[t] = Decimal.from_float(math.sin(phase_rad))
            lead_out[t] = Decimal.from_float(math.sin(phase_rad + shift))
    return [sine_out, sine_out, lead_out]


def ind_hilbert_transform(inp, default_p, min_p, max_p, smooth_beta, delta_limit):
    n = len(inp["close"])
    s = _hilbert_decompose_full(inp["close"], default_p, min_p, max_p, smooth_beta, delta_limit, 1)
    dc_out, i_out, q_out = [None] * n, [None] * n, [None] * n
    for t in range(50, len(s)):
        dc_out[t] = s[t][9]
        i_out[t] = s[t][10]
        q_out[t] = s[t][11]
    return [dc_out, i_out, q_out]


def ind_hilbert_trendline(inp, default_p, min_p, max_p, smooth_beta, delta_limit, detrend_mode):
    close = inp["close"]
    n = len(close)
    s = _hilbert_decompose_full(close, default_p, min_p, max_p, smooth_beta, delta_limit, detrend_mode)
    out = [None] * n
    for t, item in enumerate(s):
        if item[0]:
            cyc = max(2, min(t + 1, int(item[9].quantize(ONE, rounding=ROUND_HALF_UP))))
            w_sum = ZERO
            wt = 0
            for m in range(cyc):
                w = cyc - m
                w_sum += Decimal(w) * close[t - m]
                wt += w
            out[t] = w_sum / Decimal(wt)
    return [out]


def _quantile_type7(sorted_vals, p):
    n = len(sorted_vals)
    h = p * Decimal(n - 1)
    k = int(h)
    gamma = h - Decimal(k)
    if gamma == ZERO or k + 1 >= n:
        return sorted_vals[k]
    return (ONE - gamma) * sorted_vals[k] + gamma * sorted_vals[k + 1]


def ind_quantile_bands(inp, period, upper_q, lower_q):
    close = inp["close"]
    n = len(close)
    med_out, up_out, lo_out, iqr_out, mad_out = [None] * n, [None] * n, [None] * n, [None] * n, [None] * n
    p_half = Decimal("0.5")
    p_25 = Decimal("0.25")
    p_75 = Decimal("0.75")
    for i in range(period - 1, n):
        win = sorted(close[i - period + 1 : i + 1])
        med = _quantile_type7(win, p_half)
        med_out[i] = med
        up_out[i] = _quantile_type7(win, upper_q)
        lo_out[i] = _quantile_type7(win, lower_q)
        iqr_out[i] = _quantile_type7(win, p_75) - _quantile_type7(win, p_25)
        devs = sorted(abs(x - med) for x in win)
        mad_out[i] = _quantile_type7(devs, p_half)
    return [med_out, up_out, lo_out, iqr_out, mad_out]


def ind_anchored_vwap(inp, anchor_index):
    high, low, close, volume = inp["high"], inp["low"], inp["close"], inp["volume"]
    n = len(close)
    out = [None] * n
    if anchor_index < 0 or anchor_index >= n:
        return [out]
    cum_pv = ZERO
    cum_v = ZERO
    three = Decimal(3)
    for i in range(anchor_index, n):
        tp = (high[i] + low[i] + close[i]) / three
        vol = volume[i] if volume[i] > ZERO else ZERO
        cum_pv += tp * vol
        cum_v += vol
        if cum_v > ZERO:
            out[i] = cum_pv / cum_v
    return [out]


def ind_vwap(inp):
    return ind_anchored_vwap(inp, 0)


def ind_classic_pivot_points(inp):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    p_out, r1_out, r2_out, r3_out = [None] * n, [None] * n, [None] * n, [None] * n
    s1_out, s2_out, s3_out = [None] * n, [None] * n, [None] * n
    two, three = Decimal(2), Decimal(3)
    for i in range(1, n):
        h, l, c = high[i - 1], low[i - 1], close[i - 1]
        p = (h + l + c) / three
        r1 = two * p - l
        s1 = two * p - h
        d = h - l
        p_out[i] = p
        r1_out[i], r2_out[i], r3_out[i] = r1, p + d, r1 + d
        s1_out[i], s2_out[i], s3_out[i] = s1, p - d, s1 - d
    return [p_out, r1_out, r2_out, r3_out, s1_out, s2_out, s3_out]


def ind_pivot_points_advanced(inp, pivot_type):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    outs = [[None] * n for _ in range(7)]
    two, three, four = Decimal(2), Decimal(3), Decimal(4)
    fib1, fib2 = Decimal("0.382"), Decimal("0.618")
    cam_f = Decimal("1.1")
    d12, d6, d4 = Decimal(12), Decimal(6), Decimal(4)
    for i in range(1, n):
        h, l, c = high[i - 1], low[i - 1], close[i - 1]
        d = h - l
        if pivot_type == 1:
            p = (h + l + c) / three
            vals = (p, p + fib1 * d, p + fib2 * d, p + d, p - fib1 * d, p - fib2 * d, p - d)
        elif pivot_type == 2:
            p = (h + l + two * c) / four
            r1 = two * p - l
            s1 = two * p - h
            vals = (p, r1, p + d, h + two * (p - l), s1, p - d, l - two * (h - p))
        elif pivot_type == 3:
            p = (h + l + c) / three
            u = d * cam_f
            vals = (p, c + u / d12, c + u / d6, c + u / d4, c - u / d12, c - u / d6, c - u / d4)
        else:
            p = (h + l + c) / three
            r1 = two * p - l
            s1 = two * p - h
            vals = (p, r1, p + d, r1 + d, s1, p - d, s1 - d)
        for j, v in enumerate(vals):
            outs[j][i] = v
    return outs


def _block_atr_simple(bars, period):
    length = len(bars)
    if length < period + 1:
        return bars[-1][2] * Decimal("0.01") if length > 0 else ZERO
    tr_sum = ZERO
    count = 0
    for idx in range(length - 1, 0, -1):
        if count >= period:
            break
        _, ch, cl, cc = bars[idx]
        pc = bars[idx - 1][3]
        tr = max(ch - cl if ch >= cl else ZERO, abs(ch - pc), abs(cl - pc))
        tr_sum += tr
        count += 1
    return tr_sum / Decimal(count) if count > 0 else ZERO


def _resolve_block_anchor(valid_bars, sizing_mode, manual_size, atr_period):
    vc = len(valid_bars)
    if vc == 0:
        return None, ZERO
    first_cand = max(0, atr_period) if sizing_mode == 1 else 0
    pct_factor = Decimal("0.01")
    for k in range(first_cand, vc):
        cur_close = valid_bars[k][3]
        if cur_close <= ZERO:
            continue
        if sizing_mode == 0:
            sz = manual_size if manual_size > ZERO else ONE
        elif sizing_mode == 2:
            sz = cur_close * pct_factor
        else:
            atr = _block_atr_simple(valid_bars[: k + 1], atr_period) if (k + 1) > atr_period else ZERO
            sz = atr if atr > ZERO else (cur_close * pct_factor)
        if sz > ZERO:
            return k, sz
    return None, ZERO


def _run_block_overlay(inp, sizing_mode, manual_size, atr_period, make_step, has_update):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    out_c, out_r = [None] * n, [None] * n
    out_u = [None] * n if has_update else None
    is_valid = [close[i] > ZERO and high[i] > ZERO and low[i] > ZERO and high[i] >= low[i] for i in range(n)]
    valid_bars = [(i, high[i], low[i], close[i]) for i in range(n) if is_valid[i]]
    if sizing_mode is None:
        if not valid_bars:
            return [out_c, out_r, out_u] if has_update else [out_c, out_r]
        anchor, size = 0, ZERO
    else:
        anchor, size = _resolve_block_anchor(valid_bars, sizing_mode, manual_size, atr_period)
        if anchor is None:
            return [out_c, out_r, out_u] if has_update else [out_c, out_r]
    step_fn = make_step(size)
    for k in range(anchor):
        step_fn(valid_bars[k])
    ordinal = 0
    for i in range(n):
        if not is_valid[i]:
            continue
        if ordinal < anchor:
            ordinal += 1
            continue
        st = step_fn(valid_bars[ordinal])
        ordinal += 1
        if st is not None:
            out_c[i], out_r[i] = st[0], st[1]
            if has_update:
                out_u[i] = st[2]
    return [out_c, out_r, out_u] if has_update else [out_c, out_r]


def ind_kagi(inp, sizing_mode, manual_size, atr_period):
    def make_engine(size):
        state = {"seeded": False, "dir": 0, "cur": ZERO}
        def step(bar):
            c = bar[3]
            if not state["seeded"]:
                state["cur"] = c
                state["dir"] = 0
                state["seeded"] = True
                return None
            d = state["dir"]
            cur = state["cur"]
            if d == 0:
                if abs(c - cur) >= size:
                    state["dir"] = 1 if c > cur else -1
                    state["cur"] = c
            elif (d == 1 and c > cur) or (d == -1 and c < cur):
                state["cur"] = c
            elif (d == 1 and c <= cur - size) or (d == -1 and c >= cur + size):
                state["dir"] = -d
                state["cur"] = c
            if state["dir"] == 0:
                return None
            rev = state["cur"] - size if state["dir"] > 0 else state["cur"] + size
            return (state["cur"], rev)
        return step
    return _run_block_overlay(inp, sizing_mode, manual_size, atr_period, make_engine, False)


def ind_point_and_figure(inp, sizing_mode, manual_size, reversal_boxes):
    rev_boxes = max(1, reversal_boxes)
    def make_engine(size):
        rev_val = size * Decimal(rev_boxes)
        state = {"seeded": False, "dir": 0, "base": ZERO, "hi": ZERO, "lo": ZERO}
        def q_down(val):
            return Decimal(math.floor(val / size)) * size
        def q_up(val):
            return Decimal(math.ceil(val / size)) * size
        def step(bar):
            _, h, l, c = bar
            if not state["seeded"]:
                b = q_down(c)
                state["base"] = b
                state["hi"] = b
                state["lo"] = b
                state["dir"] = 0
                state["seeded"] = True
                return None
            d = state["dir"]
            if d == 0:
                if h >= state["base"] + size:
                    state["dir"] = 1
                    state["lo"] = state["base"]
                    state["hi"] = q_down(h)
                elif l <= state["base"] - size:
                    state["dir"] = -1
                    state["hi"] = state["base"]
                    state["lo"] = q_up(l)
            elif d == 1:
                qh = q_down(h)
                if qh > state["hi"]:
                    state["hi"] = qh
                elif l <= state["hi"] - rev_val:
                    state["dir"] = -1
                    state["hi"] -= size
                    state["lo"] = q_up(l)
            else:
                ql = q_up(l)
                if ql < state["lo"]:
                    state["lo"] = ql
                elif h >= state["lo"] + rev_val:
                    state["dir"] = 1
                    state["lo"] += size
                    state["hi"] = q_down(h)
            if state["dir"] == 0:
                return None
            if state["dir"] > 0:
                end = state["hi"]
                return (end, end - rev_val, end + size)
            end = state["lo"]
            return (end, end + rev_val, end - size)
        return step
    return _run_block_overlay(inp, sizing_mode, manual_size, 14, make_engine, True)


def ind_renko(inp, sizing_mode, manual_size, reversal_bricks):
    rev_bricks = max(1, reversal_bricks)
    def make_engine(size):
        rev_dist = size * Decimal(rev_bricks)
        state = {"seeded": False, "dir": 0, "top": ZERO, "bot": ZERO}
        def count_boxes(dist):
            cnt = int(math.floor(dist / size))
            while cnt > 0 and dist < Decimal(cnt) * size:
                cnt -= 1
            while dist >= Decimal(cnt + 1) * size:
                cnt += 1
            return cnt
        def cont_up(c):
            cnt = count_boxes(c - state["top"])
            if cnt > 1000:
                state["top"] += Decimal(cnt) * size
                state["bot"] = state["top"] - size
                return
            for _ in range(cnt):
                state["bot"] = state["top"]
                state["top"] += size
        def cont_down(c):
            cnt = count_boxes(state["bot"] - c)
            if cnt > 1000:
                state["bot"] -= Decimal(cnt) * size
                state["top"] = state["bot"] + size
                return
            for _ in range(cnt):
                state["top"] = state["bot"]
                state["bot"] -= size
        def step(bar):
            c = bar[3]
            if not state["seeded"]:
                b = Decimal(math.floor(c / size)) * size
                state["bot"] = b
                state["top"] = b + size
                state["dir"] = 0
                state["seeded"] = True
            d = state["dir"]
            if d == 0:
                if c >= state["top"] + size:
                    state["dir"] = 1
                    cont_up(c)
                elif c <= state["bot"] - size:
                    state["dir"] = -1
                    cont_down(c)
            elif d == 1:
                if c >= state["top"] + size:
                    cont_up(c)
                elif c <= state["bot"] - rev_dist:
                    state["dir"] = -1
                    state["top"] = state["bot"]
                    state["bot"] -= size
                    if c <= state["bot"] - size:
                        cont_down(c)
            else:
                if c <= state["bot"] - size:
                    cont_down(c)
                elif c >= state["top"] + rev_dist:
                    state["dir"] = 1
                    state["bot"] = state["top"]
                    state["top"] += size
                    if c >= state["top"] + size:
                        cont_up(c)
            if state["dir"] == 0:
                return None
            if state["dir"] > 0:
                return (state["top"], state["bot"] - rev_dist, state["top"] + size)
            return (state["bot"], state["top"] + rev_dist, state["bot"] - size)
        return step
    return _run_block_overlay(inp, sizing_mode, manual_size, 14, make_engine, True)


def ind_three_line_break(inp, line_count, minimum_move):
    tol = Decimal("0.0001")
    def make_engine(_size):
        state = {"seeded": False, "seed_close": ZERO, "window": []}
        def add_block(op, cl, is_up):
            w = state["window"]
            w.append((op, cl, max(op, cl), min(op, cl), is_up))
            if len(w) > line_count:
                w.pop(0)
        def rev_threshold():
            w = state["window"]
            last = w[-1]
            if last[4]:
                return min(b[3] for b in w)
            return max(b[2] for b in w)
        def step(bar):
            c = bar[3]
            if not state["seeded"]:
                state["seed_close"] = c
                state["seeded"] = True
                return None
            w = state["window"]
            if not w:
                diff = c - state["seed_close"]
                if abs(diff) > tol:
                    add_block(state["seed_close"], c, diff > ZERO)
            elif not (minimum_move > ZERO and abs(c - w[-1][1]) < minimum_move):
                last = w[-1]
                up = last[4]
                cont = (c > last[1] + tol) if up else (c < last[1] - tol)
                if cont:
                    add_block(last[1], c, up)
                else:
                    thr = rev_threshold()
                    rev = (c < thr - tol) if up else (c > thr + tol)
                    if rev:
                        add_block(last[1], c, not up)
            if not state["window"]:
                return None
            return (state["window"][-1][1], rev_threshold())
        return step
    return _run_block_overlay(inp, None, ZERO, 0, make_engine, False)


def _fft_radix2(re, im):
    n = len(re)
    if n <= 1:
        return
    j = 0
    for i in range(1, n):
        bit = n >> 1
        while j & bit:
            j ^= bit
            bit >>= 1
        j ^= bit
        if i < j:
            re[i], re[j] = re[j], re[i]
            im[i], im[j] = im[j], im[i]
    size = 2
    while size <= n:
        half = size >> 1
        ang = -2.0 * math.pi / size
        wr_step, wi_step = math.cos(ang), math.sin(ang)
        for i in range(0, n, size):
            wr, wi = 1.0, 0.0
            for k in range(half):
                u_r, u_i = re[i + k], im[i + k]
                t_r = re[i + k + half] * wr - im[i + k + half] * wi
                t_i = re[i + k + half] * wi + im[i + k + half] * wr
                re[i + k], im[i + k] = u_r + t_r, u_i + t_i
                re[i + k + half], im[i + k + half] = u_r - t_r, u_i - t_i
                wr, wi = wr * wr_step - wi * wi_step, wr * wi_step + wi * wr_step
        size <<= 1


def _fft_bluestein(re, im):
    n = len(re)
    m = 1
    while m < 2 * n + 1:
        m <<= 1
    cos_t = [math.cos(math.pi * k * k / n) for k in range(n)]
    sin_t = [math.sin(math.pi * k * k / n) for k in range(n)]
    ar = [0.0] * m
    ai = [0.0] * m
    br = [0.0] * m
    bi = [0.0] * m
    for k in range(n):
        ar[k] = re[k] * cos_t[k] + im[k] * sin_t[k]
        ai[k] = im[k] * cos_t[k] - re[k] * sin_t[k]
    br[0], bi[0] = cos_t[0], sin_t[0]
    for k in range(1, n):
        br[k] = br[m - k] = cos_t[k]
        bi[k] = bi[m - k] = sin_t[k]
    _fft_radix2(ar, ai)
    _fft_radix2(br, bi)
    for k in range(m):
        cr = ar[k] * br[k] - ai[k] * bi[k]
        ci = ar[k] * bi[k] + ai[k] * br[k]
        ar[k], ai[k] = cr, -ci
    _fft_radix2(ar, ai)
    inv_m = 1.0 / m
    for k in range(n):
        cr = ar[k] * inv_m
        ci = -ai[k] * inv_m
        re[k] = cr * cos_t[k] + ci * sin_t[k]
        im[k] = ci * cos_t[k] - cr * sin_t[k]


def _dft_forward(sig):
    w = len(sig)
    re = list(sig)
    im = [0.0] * w
    if (w & (w - 1)) == 0:
        _fft_radix2(re, im)
    else:
        _fft_bluestein(re, im)
    return re, im


def _idft_last(filt_re, filt_im):
    w = len(filt_re)
    re = list(filt_re)
    im = [-x for x in filt_im]
    if (w & (w - 1)) == 0:
        _fft_radix2(re, im)
    else:
        _fft_bluestein(re, im)
    inv = 1.0 / w
    return re[w - 1] * inv, -im[w - 1] * inv


def ind_fft_cycle(inp, requested_window):
    close = [float(x) for x in inp["close"]]
    n = len(close)
    out_cyc, out_str, out_osc = [None] * n, [None] * n, [None] * n
    if requested_window < 1:
        w = 1
    else:
        lower = 1 << (requested_window.bit_length() - 1)
        upper = lower << 1
        w = lower if (requested_window - lower) <= (upper - requested_window) else upper
    if w < 4 or n < w:
        return [out_cyc, out_str, out_osc]
    hann = [0.5 - 0.5 * math.cos(2.0 * math.pi * j / (w - 1)) for j in range(w)]
    bins = w // 2 + 1
    half_w = w / 2.0
    for t in range(w - 1, n):
        seg = close[t - w + 1 : t + 1]
        mean = sum(seg) / w
        win = [(seg[j] - mean) * hann[j] for j in range(w)]
        re, im = _dft_forward(win)
        peak_k = 1
        peak_mag = -1.0
        mag_sum = 0.0
        for k in range(1, bins):
            m = math.hypot(re[k], im[k])
            mag_sum += m
            if m > peak_mag:
                peak_mag = m
                peak_k = k
        mean_mag = mag_sum / (bins - 1)
        out_cyc[t] = Decimal.from_float(w / peak_k)
        out_str[t] = Decimal.from_float(peak_mag / mean_mag) if mean_mag > 0.0 else None
        out_osc[t] = Decimal.from_float(re[peak_k] / half_w)
    return [out_cyc, out_str, out_osc]


def ind_fft_trend_filter(inp, window_size, num_harmonics):
    close = [float(x) for x in inp["close"]]
    n = len(close)
    out = [None] * n
    w = max(4, window_size)
    kept = max(1, min(w // 2 + 1, num_harmonics))
    if n < w:
        return [out]
    for i in range(w - 1, n):
        re, im = _dft_forward(close[i - w + 1 : i + 1])
        fre, fim = [0.0] * w, [0.0] * w
        fre[0] = re[0]
        for k in range(1, kept):
            mir = w - k
            if mir == k:
                fre[k] = re[k]
            else:
                fre[k], fim[k] = re[k], im[k]
                fre[mir], fim[mir] = re[k], -im[k]
        rec_re, _ = _idft_last(fre, fim)
        if math.isfinite(rec_re):
            out[i] = Decimal.from_float(rec_re)
    return [out]


def ind_fourier_transform(inp, target_period):
    close = [float(x) for x in inp["close"]]
    n = len(close)
    out = [None] * n
    p = max(2, target_period)
    omega = 2.0 * math.pi / p
    c, s = math.cos(omega), math.sin(omega)
    coeff = 2.0 * c
    factor = 1.0 if p == 2 else 2.0
    for t in range(p - 1, n):
        win = close[t - p + 1 : t + 1]
        mean = sum(win) / p
        q1 = q2 = 0.0
        for x in win:
            q0 = coeff * q1 - q2 + (x - mean)
            q2, q1 = q1, q0
        re = q1 - q2 * c
        im = q2 * s
        out[t] = Decimal.from_float(factor * math.hypot(re, im) / p)
    return [out]


def ind_ifft_band_pass_filter(inp, window_size, bw_bins):
    close = [float(x) for x in inp["close"]]
    n = len(close)
    out = [None] * n
    w = max(4, window_size)
    half = w // 2
    bw = max(0, min(half, bw_bins))
    if n < w:
        return [out]
    for i in range(w - 1, n):
        re, im = _dft_forward(close[i - w + 1 : i + 1])
        peak_k = 1
        peak_sq = re[1] * re[1] + im[1] * im[1]
        for k in range(2, half + 1):
            sq = re[k] * re[k] + im[k] * im[k]
            if sq > peak_sq:
                peak_sq = sq
                peak_k = k
        fre, fim = [0.0] * w, [0.0] * w
        for k in range(max(1, peak_k - bw), min(half, peak_k + bw) + 1):
            mir = w - k
            if mir == k:
                fre[k] = re[k]
            else:
                fre[k], fim[k] = re[k], im[k]
                fre[mir], fim[mir] = re[k], -im[k]
        rec_re, _ = _idft_last(fre, fim)
        if math.isfinite(rec_re):
            out[i] = Decimal.from_float(rec_re)
    return [out]


def _analytic_signal(close_f, window_size):
    n = len(close_f)
    w = max(4, window_size)
    phase = [math.nan] * n
    env = [math.nan] * n
    if n < w:
        return w, phase, env
    half = w // 2
    even_w = (w & 1) == 0
    last_dbl = half - 1 if even_w else half
    for i in range(w - 1, n):
        re, im = _dft_forward(close_f[i - w + 1 : i + 1])
        hre, him = [0.0] * w, [0.0] * w
        hre[0], him[0] = re[0], im[0]
        for k in range(1, last_dbl + 1):
            hre[k], him[k] = 2.0 * re[k], 2.0 * im[k]
        if even_w:
            hre[half], him[half] = re[half], im[half]
        zr, zi = _idft_last(hre, him)
        phase[i] = math.atan2(zi, zr)
        env[i] = math.hypot(zr, zi)
    return w, phase, env


def ind_ifft_instantaneous_amplitude(inp, window_size):
    close = [float(x) for x in inp["close"]]
    _, _, env = _analytic_signal(close, window_size)
    return [[Decimal.from_float(e) if math.isfinite(e) else None for e in env]]


def ind_ifft_instantaneous_phase(inp, window_size, lead_deg):
    close = [float(x) for x in inp["close"]]
    n = len(close)
    w, phase, _ = _analytic_signal(close, window_size)
    ang_out, sin_out, lead_out = [None] * n, [None] * n, [None] * n
    del_out, per_out, stab_out = [None] * n, [None] * n, [None] * n
    rad2deg = 180.0 / math.pi
    lead_rad = lead_deg * math.pi / 180.0
    for i in range(n):
        if math.isfinite(phase[i]):
            deg = (phase[i] * rad2deg) % 360.0
            if deg < 0.0:
                deg += 360.0
            ang_out[i] = Decimal.from_float(deg)
            sin_out[i] = Decimal.from_float(math.sin(phase[i]))
            lead_out[i] = Decimal.from_float(math.sin(phase[i] + lead_rad))
    stab_q = []
    for i in range(n):
        ddeg = None
        if i > 0 and math.isfinite(phase[i]) and math.isfinite(phase[i - 1]):
            d = phase[i] - phase[i - 1]
            while d <= -math.pi:
                d += 2.0 * math.pi
            while d > math.pi:
                d -= 2.0 * math.pi
            ddeg = d * rad2deg
        if ddeg is not None:
            del_out[i] = Decimal.from_float(ddeg)
            if ddeg > 0.0:
                per_out[i] = Decimal.from_float(360.0 / ddeg)
            stab_q.append(ddeg)
            if len(stab_q) > w:
                stab_q.pop(0)
        else:
            stab_q.clear()
        if len(stab_q) == w:
            mean = sum(stab_q) / w
            var = max(0.0, sum(v * v for v in stab_q) / w - mean * mean)
            stab_out[i] = Decimal.from_float(math.sqrt(var))
    return [ang_out, sin_out, lead_out, del_out, per_out, stab_out]


def _ssa_detrend(win, mode):
    w = len(win)
    proc = [0.0] * w
    slope = intercept = 0.0
    if mode == 0:
        sum_y = sum(win)
        sum_ti_yi = sum(i * win[i] for i in range(w))
        mean_i = (w - 1) * 0.5
        denom = w * (w * w - 1.0) / 12.0
        if denom > 1e-12:
            slope = (sum_ti_yi - mean_i * sum_y) / denom
            intercept = (sum_y / w) - slope * mean_i
        else:
            intercept = sum_y / w
        proc = [win[i] - (intercept + slope * i) for i in range(w)]
    elif mode == 1:
        slope = (win[w - 1] - win[0]) / (w - 1) if w > 1 else 0.0
        intercept = win[0]
        proc = [win[i] - (intercept + slope * i) for i in range(w)]
    else:
        intercept = sum(win) / w
        proc = [win[i] - intercept for i in range(w)]
    if max(proc) - min(proc) <= 1e-10:
        proc = [0.0] * w
    return proc, slope, intercept


def _ssa_jacobi_eigs(proc, l):
    k = len(proc) - l + 1
    mat = [[0.0] * l for _ in range(l)]
    for i in range(l):
        for j in range(i, l):
            s = sum(proc[i + c] * proc[j + c] for c in range(k))
            mat[i][j] = mat[j][i] = s
    v = [[1.0 if i == j else 0.0 for j in range(l)] for i in range(l)]
    d = [mat[i][i] for i in range(l)]
    tol = 1e-12
    for sweep in range(50):
        off = sum(abs(mat[i][j]) for i in range(l - 1) for j in range(i + 1, l))
        if off < tol:
            break
        thr = 0.2 * off / (l * l) if sweep < 3 else 0.0
        for p in range(l - 1):
            for q in range(p + 1, l):
                apq = mat[p][q]
                aapq = abs(apq)
                if sweep > 3 and aapq <= tol * abs(d[p]) and aapq <= tol * abs(d[q]):
                    mat[p][q] = mat[q][p] = 0.0
                    continue
                if aapq > thr:
                    h = d[q] - d[p]
                    if aapq <= tol * abs(h):
                        t = apq / h
                    else:
                        th = 0.5 * h / apq
                        t = 1.0 / (abs(th) + math.sqrt(1.0 + th * th))
                        if th < 0.0:
                            t = -t
                    c = 1.0 / math.sqrt(1.0 + t * t)
                    s = t * c
                    tau = s / (1.0 + c)
                    d[p] -= t * apq
                    d[q] += t * apq
                    mat[p][q] = mat[q][p] = 0.0
                    for j in range(p):
                        g, vh = mat[j][p], mat[j][q]
                        mat[j][p] = g - s * (vh + g * tau)
                        mat[j][q] = vh + s * (g - vh * tau)
                    for j in range(p + 1, q):
                        g, vh = mat[p][j], mat[j][q]
                        mat[p][j] = g - s * (vh + g * tau)
                        mat[j][q] = vh + s * (g - vh * tau)
                    for j in range(q + 1, l):
                        g, vh = mat[p][j], mat[q][j]
                        mat[p][j] = g - s * (vh + g * tau)
                        mat[q][j] = vh + s * (g - vh * tau)
                    for j in range(l):
                        g, vh = v[j][p], v[j][q]
                        v[j][p] = g - s * (vh + g * tau)
                        v[j][q] = vh + s * (g - vh * tau)
    d = [max(0.0, ev) for ev in d]
    for j in range(l):
        if v[0][j] < 0.0:
            for i in range(l):
                v[i][j] = -v[i][j]
    sorted_idx = sorted(range(l), key=lambda idx: (-d[idx], idx))
    return d, v, sorted_idx


def _ssa_clamp_l(emb, w):
    return max(2, min(max(2, w // 2), emb))


def _round_dec(val_f, digits):
    q = Decimal("1e-" + str(digits))
    return Decimal.from_float(val_f).quantize(q, rounding=ROUND_HALF_UP)


def ind_ssa(inp, window_size, emb_dim, num_comp, auto_rank, rank_method):
    close = [float(x) for x in inp["close"]]
    n = len(close)
    out = [None] * n
    w = max(4, window_size)
    if n < w:
        return [out]
    l = _ssa_clamp_l(emb_dim, w)
    k = w - l + 1
    for i in range(w - 1, n):
        win = close[i - w + 1 : i + 1]
        proc, slope, intercept = _ssa_detrend(win, 0)
        d, v, sidx = _ssa_jacobi_eigs(proc, l)
        if auto_rank:
            lam = [d[idx] for idx in sidx]
            sum_l = sum(lam)
            if sum_l <= 1e-12:
                r = 1
            elif rank_method == 0:
                mean_l = sum_l / l
                cnt = 0
                for lv in lam:
                    if lv >= mean_l:
                        cnt += 1
                    else:
                        break
                r = max(1, cnt)
            elif rank_method == 1:
                if l < 3:
                    r = 1
                else:
                    max_d2, best = 0.05, 1
                    for m in range(1, l - 1):
                        d2 = math.log(max(lam[m - 1], 1e-12)) - 2.0 * math.log(max(lam[m], 1e-12)) + math.log(max(lam[m + 1], 1e-12))
                        if d2 > max_d2:
                            max_d2, best = d2, m
                    r = best
            else:
                thr = sum_l * 0.90
                run = 0.0
                r = l
                for idx_m, lv in enumerate(lam):
                    run += lv
                    if run >= thr:
                        r = idx_m + 1
                        break
            r = max(1, min(min(l - 1, k), r))
        else:
            r = max(1, min(min(l - 1, k), num_comp))
        ep_det = 0.0
        for m in range(r):
            eidx = sidx[m]
            v_last = sum(proc[row + k - 1] * v[row][eidx] for row in range(l))
            ep_det += v[l - 1][eidx] * v_last
        out[i] = _round_dec(ep_det + intercept + slope * (w - 1), 8)
    return [out]


def ind_ssa_cycle(inp, window_size, emb_dim, delta_pair):
    close = [float(x) for x in inp["close"]]
    n = len(close)
    c_out, i_out, q_out, p_out, dp_out = [None] * n, [None] * n, [None] * n, [None] * n, [None] * n
    w = max(4, window_size)
    if n < w:
        return [c_out, i_out, q_out, p_out, dp_out]
    l = _ssa_clamp_l(emb_dim, w)
    k = w - l + 1
    max_k = l // 2
    for t in range(w - 1, n):
        proc, _, _ = _ssa_detrend(close[t - w + 1 : t + 1], 0)
        d, v, sidx = _ssa_jacobi_eigs(proc, l)
        best_m, max_pe = -1, -1.0
        for m in range(l - 1):
            idx1, idx2 = sidx[m], sidx[m + 1]
            l1, l2 = d[idx1], d[idx2]
            if l1 <= 1e-12 or l2 <= 1e-12 or (l2 / l1) < (1.0 - delta_pair):
                continue
            psi = sum(v[j][idx1] * v[j + 1][idx2] - v[j][idx2] * v[j + 1][idx1] for j in range(l - 1))
            if abs(psi) >= 0.05 and (l1 + l2) > max_pe:
                max_pe = l1 + l2
                best_m = m
        if best_m < 0:
            continue
        eig1, eig2 = sidx[best_m], sidx[best_m + 1]
        dft_p = [0.0] * (max_k + 1)
        dc = sum(v[j][eig1] for j in range(l))
        dft_p[0] = dc * dc
        best_k, max_de = 1, -1.0
        for bk in range(1, max_k + 1):
            om = 2.0 * math.pi * bk / l
            cs = sum(v[j][eig1] * math.cos(om * j) for j in range(l))
            sn = sum(v[j][eig1] * math.sin(om * j) for j in range(l))
            de = cs * cs + sn * sn
            dft_p[bk] = de
            if de > max_de:
                max_de, best_k = de, bk
        kc = float(best_k)
        if 1 <= best_k < max_k and max_de > 1e-12:
            denom = 2.0 * (2.0 * dft_p[best_k] - dft_p[best_k - 1] - dft_p[best_k + 1])
            if denom > 1e-20:
                dk = max(-0.5, min(0.5, (dft_p[best_k + 1] - dft_p[best_k - 1]) / denom))
                kc = max(0.5, best_k + dk)
        dp_val = l / kc if kc > 0.0 else float(l)
        q1 = sum(proc[r + k - 1] * v[r][eig1] for r in range(l))
        q2 = sum(proc[r + k - 1] * v[r][eig2] for r in range(l))
        iv, qv = v[l - 1][eig1] * q1, v[l - 1][eig2] * q2
        c_out[t] = _round_dec(iv + qv, 8)
        i_out[t] = _round_dec(iv, 8)
        q_out[t] = _round_dec(qv, 8)
        if (iv * iv + qv * qv) > 1e-24:
            p_out[t] = _round_dec(math.atan2(qv, iv), 8)
        dp_out[t] = _round_dec(dp_val, 8)
    return [c_out, i_out, q_out, p_out, dp_out]


def ind_ssa_entropy(inp, window_size, emb_dim, detrend_mode):
    close = [float(x) for x in inp["close"]]
    n = len(close)
    out = [None] * n
    w = max(4, window_size)
    if n < w:
        return [out]
    l = _ssa_clamp_l(emb_dim, w)
    k = w - l + 1
    ln_l = math.log(l)
    for i in range(w - 1, n):
        if l < 2 or k < 2:
            out[i] = ZERO
            continue
        proc, _, _ = _ssa_detrend(close[i - w + 1 : i + 1], detrend_mode)
        d, _, _ = _ssa_jacobi_eigs(proc, l)
        sum_ev = sum(d)
        if sum_ev <= 1e-12:
            out[i] = ZERO
            continue
        ent = -sum((ev / sum_ev) * math.log(ev / sum_ev) for ev in d if (ev / sum_ev) > 1e-12)
        norm_ent = max(0.0, min(1.0, ent / ln_l)) if ln_l > 1e-12 else 0.0
        out[i] = _round_dec(norm_ent, 4)
    return [out]


def ind_ssa_residual_band(inp, window_size, emb_dim, num_comp, mult, sigma_mode):
    close = [float(x) for x in inp["close"]]
    n = len(close)
    c_out, u_out, l_out, bw_out = [None] * n, [None] * n, [None] * n, [None] * n
    w = max(4, window_size)
    if n < w:
        return [c_out, u_out, l_out, bw_out]
    l = _ssa_clamp_l(emb_dim, w)
    k = w - l + 1
    r = max(1, min(min(l, k), num_comp))
    weights = [0.0] * w
    for row in range(l):
        for col in range(k):
            weights[row + col] += 1.0
    for t in range(w - 1, n):
        proc, slope, intercept = _ssa_detrend(close[t - w + 1 : t + 1], 0)
        d, v, sidx = _ssa_jacobi_eigs(proc, l)
        ep_det = 0.0
        for m in range(r):
            eidx = sidx[m]
            v_last = sum(proc[row + k - 1] * v[row][eidx] for row in range(l))
            ep_det += v[l - 1][eidx] * v_last
        center_f = ep_det + intercept + slope * (w - 1)
        if sigma_mode == 1:
            res_sum = sum(d[sidx[m]] for m in range(r, l))
            sigma_res = math.sqrt(max(0.0, res_sum / (l * k)))
        else:
            rec = [0.0] * w
            for m in range(r):
                eidx = sidx[m]
                fv = [sum(proc[row + col] * v[row][eidx] for row in range(l)) for col in range(k)]
                for row in range(l):
                    uv = v[row][eidx]
                    for col in range(k):
                        rec[row + col] += uv * fv[col]
            for tau in range(w):
                if weights[tau] > 0.0:
                    rec[tau] /= weights[tau]
            sigma_res = math.sqrt(max(0.0, sum((proc[tau] - rec[tau]) ** 2 for tau in range(w)) / w))
        cen = _round_dec(center_f, 8)
        upp = _round_dec(center_f + mult * sigma_res, 8)
        low = _round_dec(center_f - mult * sigma_res, 8)
        c_out[t], u_out[t], l_out[t] = cen, upp, low
        if abs(cen) > Decimal("1e-12"):
            bw_out[t] = (((upp - low) / abs(cen)) * HUNDRED).quantize(Decimal("1e-8"), rounding=ROUND_HALF_UP)
    return [c_out, u_out, l_out, bw_out]


def ind_ssa_snr(inp, window_size, emb_dim, num_comp, th_hi, th_lo):
    close = [float(x) for x in inp["close"]]
    n = len(close)
    s_out, p_out, hi_out, lo_out = [None] * n, [None] * n, [None] * n, [None] * n
    w = max(4, window_size)
    if n < w:
        return [s_out, p_out, hi_out, lo_out]
    l = _ssa_clamp_l(emb_dim, w)
    k = w - l + 1
    r = max(1, min(min(l, k), num_comp))
    for t in range(w - 1, n):
        proc, _, _ = _ssa_detrend(close[t - w + 1 : t + 1], 0)
        d, _, sidx = _ssa_jacobi_eigs(proc, l)
        evs = [d[idx] for idx in sidx]
        s_sig = sum(evs[:r])
        s_noi = sum(evs[r:])
        s_tot = s_sig + s_noi
        if s_tot <= 1e-12:
            snr_db = purity = 0.0
        else:
            rel_eps = s_tot * 1e-12
            snr_db = max(-20.0, min(40.0, 10.0 * math.log10(max(s_sig, rel_eps) / max(s_noi, rel_eps))))
            purity = max(0.0, min(100.0, (s_sig / s_tot) * 100.0))
        s_out[t] = _round_dec(snr_db, 4)
        p_out[t] = _round_dec(purity, 4)
        hi_out[t] = th_hi
        lo_out[t] = th_lo
    return [s_out, p_out, hi_out, lo_out]


def ind_adaptive_rsi(inp, window_size, default_p, min_p, max_p):
    close_dec = inp["close"]
    n = len(close_dec)
    dom_out = ind_fft_cycle(inp, window_size)[0]
    rsi_out = [None] * n
    if n <= default_p:
        return [rsi_out, dom_out]
    min_d, max_d, def_d = Decimal(min_p), Decimal(max_p), Decimal(default_p)
    avg_gain, avg_loss = ZERO, ZERO
    valid_changes = 0
    initialized = False
    for i in range(1, n):
        change = close_dec[i] - close_dec[i - 1]
        gain = change if change > ZERO else ZERO
        loss = -change if change < ZERO else ZERO
        if not initialized:
            avg_gain += gain
            avg_loss += loss
            valid_changes += 1
            if valid_changes == default_p:
                avg_gain /= def_d
                avg_loss /= def_d
                tot = avg_gain + avg_loss
                rsi_out[i] = Decimal(50) if tot == ZERO else (HUNDRED * avg_gain / tot)
                initialized = True
        else:
            cyc = dom_out[i]
            eff_p = max(min_d, min(max_d, def_d if (cyc is None or cyc <= ZERO) else cyc))
            alpha = ONE / eff_p if eff_p > ZERO else ONE / def_d
            avg_gain = (ONE - alpha) * avg_gain + alpha * gain
            avg_loss = (ONE - alpha) * avg_loss + alpha * loss
            tot = avg_gain + avg_loss
            rsi_out[i] = Decimal(50) if tot == ZERO else (HUNDRED * avg_gain / tot)
    return [rsi_out, dom_out]


def ind_autocorrelation(inp, period, lag, min_lag, max_lag, calc_mode):
    close_f = [float(x) for x in inp["close"]]
    n = len(close_f)
    dom_out, raw_out, peak_out = [None] * n, [None] * n, [None] * n
    if calc_mode == 1:
        calc_s = [None] * n
        for i in range(1, n):
            if close_f[i] > 0.0 and close_f[i - 1] > 0.0:
                calc_s[i] = math.log(close_f[i] / close_f[i - 1])
    else:
        calc_s = close_f
    eff_max = max(max_lag, lag) if lag > 0 else max_lag
    eff_min = min(min_lag, lag) if lag > 0 else min_lag
    req = period + eff_max
    if n <= req:
        return [peak_out, dom_out, raw_out]
    thresh, min_prom, sm_p, def_p, max_hold = 0.30, 0.01, 5, 20, 5
    alpha = 2.0 / (sm_p + 1.0)
    last_valid, miss_cnt, prev_sm = None, 0, None
    for t in range(req, n):
        u = calc_s[t - period + 1 : t + 1]
        if any(v is None or not math.isfinite(v) for v in u):
            if last_valid is not None and miss_cnt < max_hold:
                miss_cnt += 1
                pval = last_valid
            else:
                miss_cnt = max_hold + 1
                pval = float(def_p)
            sm = alpha * pval + (1.0 - alpha) * prev_sm if prev_sm is not None else pval
            prev_sm = sm
            dom_out[t] = _round_dec(sm, 8)
            continue
        mean_u = sum(u) / period
        sum_uu = sum((x - mean_u) ** 2 for x in u)
        if sum_uu <= 1e-20:
            if last_valid is not None and miss_cnt < max_hold:
                miss_cnt += 1
                pval = last_valid
            else:
                miss_cnt = max_hold + 1
                pval = float(def_p)
            sm = alpha * pval + (1.0 - alpha) * prev_sm if prev_sm is not None else pval
            prev_sm = sm
            dom_out[t] = _round_dec(sm, 8)
            continue
        c_start = max(1, eff_min - 1)
        c_end = eff_max + 1
        r_vals = {}
        for k in range(c_start, c_end + 1):
            v = calc_s[t - k - period + 1 : t - k + 1]
            if any(x is None or not math.isfinite(x) for x in v):
                r_vals[k] = math.nan
                continue
            mean_v = sum(v) / period
            sum_vv = sum((x - mean_v) ** 2 for x in v)
            if sum_vv <= 1e-20:
                r_vals[k] = math.nan
            else:
                sum_uv = sum((u[j] - mean_u) * (v[j] - mean_v) for j in range(period))
                r_vals[k] = max(-1.0, min(1.0, sum_uv / math.sqrt(sum_uu * sum_vv)))
        best_k, best_r = -1, -2.0
        for k in range(min_lag, max_lag + 1):
            rp, rc, rn = r_vals.get(k - 1, math.nan), r_vals.get(k, math.nan), r_vals.get(k + 1, math.nan)
            if math.isnan(rp) or math.isnan(rc) or math.isnan(rn):
                continue
            if rc > rp and rc >= rn and rc >= thresh and (rc - max(rp, rn)) >= min_prom:
                if rc > best_r + 1e-4:
                    best_r, best_k = rc, k
        if min_lag <= best_k <= max_lag:
            pp, pc, pn = r_vals[best_k - 1], r_vals[best_k], r_vals[best_k + 1]
            den = 2.0 * (2.0 * pc - pp - pn)
            delta = max(-0.5, min(0.5, (pn - pp) / den)) if den > 1e-12 else 0.0
            cont_k = best_k + delta
            last_valid, miss_cnt = cont_k, 0
            sm = alpha * cont_k + (1.0 - alpha) * prev_sm if prev_sm is not None else cont_k
            prev_sm = sm
            dom_out[t] = _round_dec(sm, 8)
            raw_out[t] = _round_dec(cont_k, 8)
            pk = r_vals.get(lag, math.nan) if lag > 0 else (best_r if best_r > -2.0 else math.nan)
            peak_out[t] = None if math.isnan(pk) else _round_dec(pk, 8)
        else:
            if last_valid is not None and miss_cnt < max_hold:
                miss_cnt += 1
                pval = last_valid
            else:
                miss_cnt = max_hold + 1
                pval = float(def_p)
            sm = alpha * pval + (1.0 - alpha) * prev_sm if prev_sm is not None else pval
            prev_sm = sm
            dom_out[t] = _round_dec(sm, 8)
            if lag > 0:
                rv = r_vals.get(lag, math.nan)
                peak_out[t] = None if math.isnan(rv) else _round_dec(rv, 8)
    return [peak_out, dom_out, raw_out]


def ind_hilbert_trend_mode(inp, default_p, min_p, max_p, stab_win, stab_thresh, detrend_mode):
    prices = inp["close"]
    n = len(prices)
    out = [None] * n
    if n < 2:
        return [out]
    s = _hilbert_decompose_full(prices, default_p, min_p, max_p, Decimal("0.1"), Decimal("3.0"), detrend_mode)
    # Recompute rolling phase-delta stdev over stab_win (note _hilbert_decompose_full used 10 internally).
    prev_unwrapped = 0.0
    unwrapped_off = 0.0
    prev_phase = 0.0
    two_pi = 2.0 * math.pi
    rad_to_deg = 180.0 / math.pi
    d_hist = [0.0] * stab_win
    d_cnt = 0
    for t, item in enumerate(s):
        phase_rad = item[8]
        d_phi = phase_rad - prev_phase
        if d_phi > math.pi:
            unwrapped_off -= two_pi
        elif d_phi < -math.pi:
            unwrapped_off += two_pi
        unwrapped_deg = (phase_rad + unwrapped_off) * rad_to_deg
        delta_deg = 0.0 if t == 0 else unwrapped_deg - prev_unwrapped
        d_hist[t % stab_win] = delta_deg
        if d_cnt < stab_win:
            d_cnt += 1
        stab = math.nan
        if d_cnt >= stab_win:
            m = sum(d_hist) / stab_win
            stab = math.sqrt(sum((v - m) ** 2 for v in d_hist) / stab_win)
        prev_phase = phase_rad
        prev_unwrapped = unwrapped_deg
        if item[0] and not math.isnan(stab):
            tmode = (stab > stab_thresh) or (item[9] >= Decimal(max_p - 1))
            out[t] = ONE if tmode else ZERO
    return [out]


def ind_pacf(inp, period, lag, calc_mode):
    close_f = [float(x) for x in inp["close"]]
    n = len(close_f)
    p_out, u_out, l_out = [None] * n, [None] * n, [None] * n
    eff_len = period - 1 if calc_mode == 1 else period
    if n < period or eff_len <= lag or eff_len < 2:
        return [p_out, u_out, l_out]
    bound = _round_dec(1.959963984540054 / math.sqrt(eff_len), 8)
    for i in range(period - 1, n):
        rw = close_f[i - period + 1 : i + 1]
        if calc_mode == 1:
            if any(not (x > 1e-12 and math.isfinite(x)) for x in rw):
                continue
            tw = [math.log(rw[t + 1] / rw[t]) for t in range(eff_len)]
        else:
            tw = rw
        m = sum(tw) / eff_len
        gamma = [sum((tw[t] - m) * (tw[t + j] - m) for t in range(eff_len - j)) / eff_len for j in range(lag + 1)]
        if not (gamma[0] > 1e-12):
            continue
        phi_prev = [0.0] * (lag + 1)
        phi_curr = [0.0] * (lag + 1)
        phi11 = max(-0.999999, min(0.999999, gamma[1] / gamma[0]))
        phi_prev[1] = phi11
        coeffs = [1.0, phi11] + [0.0] * max(0, lag - 1)
        v_var = gamma[0] * (1.0 - phi11 * phi11)
        for k in range(2, lag + 1):
            if not (v_var > 1e-12):
                break
            num = gamma[k] - sum(phi_prev[j] * gamma[k - j] for j in range(1, k))
            phikk = max(-0.999999, min(0.999999, num / v_var))
            phi_curr[k] = phikk
            for j in range(1, k):
                phi_curr[j] = phi_prev[j] - phikk * phi_prev[k - j]
            coeffs[k] = phikk
            v_var *= 1.0 - phikk * phikk
            for j in range(1, k + 1):
                phi_prev[j] = phi_curr[j]
        p_out[i] = _round_dec(coeffs[lag], 8)
        u_out[i] = bound
        l_out[i] = -bound
    return [p_out, u_out, l_out]


def ind_ssa_anomaly(inp, window_size, emb_dim, num_comp, auto_rank, detrend_mode):
    close_f = [float(x) for x in inp["close"]]
    n = len(close_f)
    z_out, st_out, ent_out, ex_out = [None] * n, [None] * n, [None] * n, [None] * n
    w = max(4, window_size)
    if n < w:
        return [z_out, st_out, ent_out, ex_out]
    l = _ssa_clamp_l(emb_dim, w)
    k = w - l + 1
    enter_t, exit_t, cool_p = Decimal("2.0"), Decimal("1.0"), 3
    ent_f, ex_f = 2.0, 1.0
    state, cool_cnt = 0, 0
    causal_res = [0.0] * n
    first_valid_out = w - 1
    for t in range(w - 1, n):
        proc, slope, intercept = _ssa_detrend(close_f[t - w + 1 : t + 1], detrend_mode)
        d, v, sidx = _ssa_jacobi_eigs(proc, l)
        if auto_rank:
            lam = [d[idx] for idx in sidx]
            sum_l = sum(lam)
            if sum_l <= 1e-12:
                r = 1
            else:
                thr = sum_l * 0.90
                run, r = 0.0, l
                for idx_m, lv in enumerate(lam):
                    run += lv
                    if run >= thr:
                        r = idx_m + 1
                        break
            r = max(1, min(l - 1, r))
        else:
            r = max(1, min(min(l - 1, k), num_comp))
        ep_det = 0.0
        for m in range(r):
            eidx = sidx[m]
            v_last = sum(proc[row + k - 1] * v[row][eidx] for row in range(l))
            ep_det += v[l - 1][eidx] * v_last
        rec_t = ep_det + intercept + slope * (w - 1)
        res = close_f[t] - rec_t
        causal_res[t] = res
        r_start = max(first_valid_out, t - w + 1)
        r_cnt = t - r_start + 1
        sigma_res = math.sqrt(sum(causal_res[j] ** 2 for j in range(r_start, t + 1)) / r_cnt)
        mean_p = sum(abs(close_f[j]) for j in range(r_start, t + 1)) / r_cnt
        eps_sig = max(1e-12, mean_p * 1e-6)
        z = 0.0 if sigma_res <= eps_sig else max(-100.0, min(100.0, res / sigma_res))
        if state == 0:
            if z >= ent_f:
                state, cool_cnt = 1, 0
            elif z <= -ent_f:
                state, cool_cnt = -1, 0
        elif state == 1:
            if z <= -ent_f:
                state, cool_cnt = -1, 0
            elif z < ex_f:
                cool_cnt += 1
                if cool_cnt >= cool_p:
                    state, cool_cnt = 0, 0
            else:
                cool_cnt = 0
        else:
            if z >= ent_f:
                state, cool_cnt = 1, 0
            elif z > -ex_f:
                cool_cnt += 1
                if cool_cnt >= cool_p:
                    state, cool_cnt = 0, 0
            else:
                cool_cnt = 0
        z_out[t] = Decimal.from_float(z)
        st_out[t] = Decimal(state)
        ent_out[t] = enter_t
        ex_out[t] = exit_t
    return [z_out, st_out, ent_out, ex_out]


def ind_ssa_squeeze(inp, window_size, emb_dim, num_comp):
    high_d, low_d, close_d = inp["high"], inp["low"], inp["close"]
    n = len(close_d)
    mom_out, sq_out, rat_out = [None] * n, [None] * n, [None] * n
    w = max(4, window_size)
    if n < w:
        return [mom_out, sq_out, rat_out]
    atr_p, mom_p, ssa_mult, atr_mult, sq_thresh = 20, 12, 2.0, 1.5, 1.0
    tr = [float(high_d[0] - low_d[0])] + [
        float(max(high_d[i] - low_d[i], max(abs(high_d[i] - close_d[i - 1]), abs(low_d[i] - close_d[i - 1]))))
        for i in range(1, n)
    ]
    atr = [0.0] * n
    run = 0.0
    for i in range(n):
        if i < atr_p:
            run += tr[i]
            if i == atr_p - 1:
                atr[i] = run / atr_p
        else:
            atr[i] = (atr[i - 1] * (atr_p - 1) + tr[i]) / atr_p
    close_f = [float(x) for x in close_d]
    l = _ssa_clamp_l(emb_dim, w)
    k = w - l + 1
    r = max(1, min(min(l, k), num_comp))
    weights = [0.0] * w
    for row in range(l):
        for col in range(k):
            weights[row + col] += 1.0
    centers = [0.0] * n
    sigma_res = [0.0] * n
    for t in range(w - 1, n):
        proc, slope, intercept = _ssa_detrend(close_f[t - w + 1 : t + 1], 0)
        d, v, sidx = _ssa_jacobi_eigs(proc, l)
        ep_det = 0.0
        rec = [0.0] * w
        for m in range(r):
            eidx = sidx[m]
            v_last = sum(proc[row + k - 1] * v[row][eidx] for row in range(l))
            ep_det += v[l - 1][eidx] * v_last
            fv = [sum(proc[row + col] * v[row][eidx] for row in range(l)) for col in range(k)]
            uvs = v
            for row in range(l):
                uv = uvs[row][eidx]
                for col in range(k):
                    rec[row + col] += uv * fv[col]
        for tau in range(w):
            rec[tau] /= weights[tau]
        centers[t] = ep_det + intercept + slope * (w - 1)
        sigma_res[t] = math.sqrt(max(0.0, sum((proc[tau] - rec[tau]) ** 2 for tau in range(w)) / w))
    mom_denom = mom_p * (mom_p * mom_p - 1.0) / 12.0
    mom_mean_i = (mom_p - 1) * 0.5
    for t in range(n):
        if t >= w - 1 and t >= atr_p - 1:
            bw_ssa = 2.0 * ssa_mult * sigma_res[t]
            safe_atr = max(2.0 * atr_mult * atr[t], max(1e-12, abs(close_f[t]) * 1e-6))
            rat = bw_ssa / safe_atr
            rat_out[t] = _round_dec(rat, 4)
            sq_out[t] = Decimal("1") if rat < sq_thresh else ZERO
        s_mom = t - mom_p + 1
        if s_mom >= w - 1 and t >= w - 1:
            seg = centers[s_mom : t + 1]
            slope_m = (sum(i * seg[i] for i in range(mom_p)) - mom_mean_i * sum(seg)) / mom_denom
            mom_out[t] = _round_dec(slope_m * mom_p, 6)
    return [mom_out, sq_out, rat_out]


def _chi2_upper_tail(df, x):
    if x < 0.0 or df <= 0.0:
        return math.nan
    if x == 0.0:
        return 1.0
    a, y = df / 2.0, x / 2.0
    log_pre = -y + a * math.log(y) - math.lgamma(a)
    if y < a + 1.0:
        term = 1.0 / a
        total = term
        for k in range(1, 201):
            term *= y / (a + k)
            total += term
            if abs(term) < abs(total) * 1e-15:
                return 1.0 - total * math.exp(log_pre)
        return math.nan
    tiny = 1e-300
    b = y + 1.0 - a
    c = 1.0 / tiny
    d = 1.0 / b
    h = d
    for i in range(1, 201):
        an = -i * (i - a)
        b += 2.0
        d = an * d + b
        if abs(d) < tiny:
            d = tiny
        c = b + an / c
        if abs(c) < tiny:
            c = tiny
        d = 1.0 / d
        delta = d * c
        h *= delta
        if abs(delta - 1.0) < 1e-15:
            return math.exp(log_pre) * h
    return math.nan


def ind_adf_stationarity(inp, period, lag_order, use_log_price):
    close_f = [float(x) for x in inp["close"]]
    n = len(close_f)
    tau_o, crit_o, hl_o, rho_o = [None] * n, [None] * n, [None] * n, [None] * n
    if lag_order < 0 or period < 2 * lag_order + 5 or n < period:
        return [tau_o, crit_o, hl_o, rho_o]
    levels = [math.log(p) if (use_log_price and p > 0.0) else (math.nan if use_log_price else p) for p in close_f]
    cols = lag_order + 2
    rows = period - lag_order - 1
    inv_rows = 1.0 / rows
    crit_val = -2.86154 + inv_rows * (-2.8903 + inv_rows * (-4.234 + inv_rows * (-40.040)))
    for i in range(period - 1, n):
        win = levels[i - period + 1 : i + 1]
        if any(not math.isfinite(x) for x in win):
            continue
        mat = [[0.0] * cols for _ in range(rows)]
        rhs = [0.0] * rows
        dep_sq = 0.0
        frob_sq = 0.0
        for r in range(rows):
            t = r + lag_order + 1
            dep = win[t] - win[t - 1]
            rhs[r] = dep
            dep_sq += dep * dep
            mat[r][0] = 1.0
            mat[r][1] = win[t - 1]
            for lg in range(1, lag_order + 1):
                mat[r][1 + lg] = win[t - lg] - win[t - lg - 1]
            for c in range(cols):
                v = mat[r][c]
                frob_sq += v * v
        piv_lim = 1e-12 * math.sqrt(frob_sq)
        ok = True
        for k in range(cols):
            nrm = 0.0
            for r in range(k, rows):
                v = mat[r][k]
                nrm += v * v
            nrm = math.sqrt(nrm)
            if not (nrm >= piv_lim and nrm > 0.0):
                ok = False
                break
            alpha = -nrm if mat[k][k] >= 0.0 else nrm
            head = mat[k][k] - alpha
            v_sq = head * head
            for r in range(k + 1, rows):
                v = mat[r][k]
                v_sq += v * v
            if v_sq > 0.0:
                for j in range(k + 1, cols):
                    dot = head * mat[k][j]
                    for r in range(k + 1, rows):
                        dot += mat[r][k] * mat[r][j]
                    fac = 2.0 * dot / v_sq
                    mat[k][j] -= fac * head
                    for r in range(k + 1, rows):
                        mat[r][j] -= fac * mat[r][k]
                rdot = head * rhs[k]
                for r in range(k + 1, rows):
                    rdot += mat[r][k] * rhs[r]
                rfac = 2.0 * rdot / v_sq
                rhs[k] -= rfac * head
                for r in range(k + 1, rows):
                    rhs[r] -= rfac * mat[r][k]
            mat[k][k] = alpha
            for r in range(k + 1, rows):
                mat[r][k] = 0.0
        if not ok:
            continue
        ssr = 0.0
        for r in range(cols, rows):
            v = rhs[r]
            ssr += v * v
        sol = [0.0] * cols
        for r in range(cols - 1, -1, -1):
            s_val = rhs[r]
            for j in range(r + 1, cols):
                s_val -= mat[r][j] * sol[j]
            sol[r] = s_val / mat[r][r]
        rho = sol[1]
        if not math.isfinite(rho):
            continue
        rho_o[i] = Decimal.from_float(rho)
        if -1.0 < rho < 0.0:
            lg = math.log(1.0 + rho)
            if math.isfinite(lg) and abs(lg) > 1e-12:
                hl_o[i] = Decimal.from_float(-math.log(2.0) / lg)
        if ssr > (1e-24 * dep_sq):
            var_e = ssr / (rows - cols)
            scr = [0.0] * cols
            c_rho = 0.0
            for k in range(1, cols):
                s_val = 1.0 if k == 1 else 0.0
                for r in range(1, k):
                    s_val -= mat[r][k] * scr[r]
                z_k = s_val / mat[k][k]
                scr[k] = z_k
                c_rho += z_k * z_k
            prod = var_e * c_rho
            if math.isfinite(prod) and prod > 0.0:
                tau = rho / math.sqrt(prod)
                if math.isfinite(tau):
                    tau_o[i] = Decimal.from_float(tau)
                    crit_o[i] = Decimal.from_float(crit_val)
    return [tau_o, crit_o, hl_o, rho_o]


def ind_entropy(inp, period, bin_count, emb_dim, samp_dim, tol_mult):
    close_f = [float(x) for x in inp["close"]]
    n = len(close_f)
    sh_o, pe_o, se_o = [None] * n, [None] * n, [None] * n
    rets = [math.log(close_f[i] / close_f[i - 1]) if (i > 0 and close_f[i] > 0.0 and close_f[i - 1] > 0.0) else math.nan for i in range(n)]
    log_b = math.log(bin_count)
    fact_map = {3: 6, 4: 24, 5: 120}
    for i in range(period, n):
        win = rets[i - period + 1 : i + 1]
        if any(not math.isfinite(v) for v in win):
            continue
        # Permutation entropy
        if emb_dim in fact_map:
            fac = fact_map[emb_dim]
            pat_cnt = period - emb_dim + 1
            if period >= emb_dim + 2 and pat_cnt >= fac:
                cnts = [0] * fac
                for t in range(pat_cnt):
                    idx = 0
                    for a_i in range(emb_dim):
                        sm = sum(1 for b_j in range(a_i + 1, emb_dim) if win[t + b_j] < win[t + a_i])
                        idx = idx * (emb_dim - a_i) + sm
                    cnts[idx] += 1
                h_n = -sum((c / pat_cnt) * math.log(c / pat_cnt) for c in cnts if c > 0)
                pe_o[i] = Decimal.from_float(max(0.0, min(1.0, h_n / math.log(fac))))
        # Sample entropy
        if 1 <= samp_dim <= 3 and period >= samp_dim + 4:
            lo_s, hi_s = min(win), max(win)
            if lo_s == hi_s:
                se_o[i] = ZERO
            else:
                m_s = sum(win) / period
                sd = math.sqrt(sum((x - m_s) ** 2 for x in win) / (period - 1))
                if not (sd > 1e-15):
                    se_o[i] = ZERO
                else:
                    tol = tol_mult * sd
                    tc = period - samp_dim
                    cb = ca = 0
                    for a_i in range(tc):
                        for b_j in range(a_i + 1, tc):
                            if all(abs(win[a_i + k] - win[b_j + k]) <= tol for k in range(samp_dim)):
                                cb += 1
                                if abs(win[a_i + samp_dim] - win[b_j + samp_dim]) <= tol:
                                    ca += 1
                    if cb > 0:
                        se_val = math.log(2.0 * cb) if ca == 0 else -math.log(ca / cb)
                        se_o[i] = Decimal.from_float(se_val)
        # Shannon entropy
        lo, hi = min(win), max(win)
        if hi == lo:
            sh_o[i] = ZERO
        else:
            bc = [0] * bin_count
            rng_v = hi - lo
            for x in win:
                bc[min(bin_count - 1, int(math.floor((x - lo) / rng_v * bin_count)))] += 1
            ent = -sum((c / period) * math.log(c / period) for c in bc if c > 0)
            sh_o[i] = Decimal.from_float(ent / log_b)
    return [sh_o, pe_o, se_o]


def ind_hurst_exponent(inp, period, nw_lag, vr_lag):
    close_f = [float(x) for x in inp["close"]]
    n = len(close_f)
    h_o, m_o, vr_o, z_o, dfa_o = [None] * n, [None] * n, [None] * n, [None] * n, [None] * n
    rets = [math.log(close_f[i] / close_f[i - 1]) if (i > 0 and close_f[i] > 0.0 and close_f[i - 1] > 0.0) else math.nan for i in range(n)]
    for i in range(period, n):
        win = rets[i - period + 1 : i + 1]
        if any(not math.isfinite(x) for x in win):
            continue
        # R/S Hurst
        lx, ly = [], []
        m_len = period
        while m_len >= 8:
            segs = period // m_len
            tot, used = 0.0, 0
            for s_idx in range(segs):
                end = period - s_idx * m_len
                seg = win[end - m_len : end]
                if min(seg) != max(seg):
                    mu = sum(seg) / m_len
                    cum, mx, mn, sq = 0.0, -math.inf, math.inf, 0.0
                    for v in seg:
                        dv = v - mu
                        cum += dv
                        mx = max(mx, cum)
                        mn = min(mn, cum)
                        sq += dv * dv
                    sd = math.sqrt(sq / m_len)
                    if sd > 0.0:
                        tot += (mx - mn) / sd
                        used += 1
            if used > 0 and (tot / used) > 0.0:
                lx.append(math.log(m_len))
                ly.append(math.log(tot / used))
            m_len //= 2
        if len(lx) >= 2:
            mx, my = sum(lx) / len(lx), sum(ly) / len(ly)
            cov = sum((lx[k] - mx) * (ly[k] - my) for k in range(len(lx)))
            var = sum((lx[k] - mx) ** 2 for k in range(len(lx)))
            if var > 0.0:
                h_o[i] = Decimal.from_float(max(0.0, min(1.0, cov / var)))
        # Lo Modified R/S
        lo_w, hi_w = min(win), max(win)
        if lo_w == hi_w:
            m_o[i] = Decimal("0.5")
        else:
            mean = sum(win) / period
            max_lg = period // 4
            q = max(1, min(int(math.floor(4.0 * ((period / 100.0) ** (2.0 / 9.0)))), max_lg)) if nw_lag <= 0 else min(nw_lag, max_lg)
            cum, mx_c, mn_c, ssq = 0.0, -math.inf, math.inf, 0.0
            for v in win:
                d = v - mean
                cum += d
                mx_c, mn_c = max(mx_c, cum), min(mn_c, cum)
                ssq += d * d
            rng_c, g0 = mx_c - mn_c, ssq / period
            if not (g0 > 1e-30 and rng_c > 0.0):
                m_o[i] = Decimal("0.5")
            else:
                lrv = g0
                for j in range(1, q + 1):
                    gj = sum((win[k] - mean) * (win[k - j] - mean) for k in range(j, period)) / period
                    lrv += 2.0 * (1.0 - j / (q + 1)) * gj
                if not (lrv > 1e-16 * g0 and math.isfinite(lrv)):
                    lrv = g0
                if not (lrv > 1e-30):
                    m_o[i] = Decimal("0.5")
                else:
                    q_st = rng_c / math.sqrt(lrv)
                    h_lo = math.log(q_st) / math.log(period) if q_st > 0.0 else 0.5
                    m_o[i] = Decimal.from_float(max(0.0, min(1.0, h_lo)))
        # Variance Ratio & ZStar
        if vr_lag >= 2 and period >= 2 * vr_lag + 2 and lo_w != hi_w:
            mean = sum(win) / period
            ssq = sum((v - mean) ** 2 for v in win)
            sig_a2 = ssq / (period - 1)
            m_vr = vr_lag * (period - vr_lag + 1) * (1.0 - vr_lag / period)
            if sig_a2 > 1e-30 and m_vr > 1e-12:
                q_s = sum(win[t] - mean for t in range(vr_lag))
                q_ssq = q_s * q_s
                for t in range(vr_lag, period):
                    q_s += (win[t] - mean) - (win[t - vr_lag] - mean)
                    q_ssq += q_s * q_s
                vr = (q_ssq / m_vr) / sig_a2
                vr_o[i] = Decimal.from_float(vr)
                denom_vr = ssq * ssq
                if denom_vr > 1e-60:
                    theta = 0.0
                    for j in range(1, vr_lag):
                        dj = sum(((win[t] - mean) ** 2) * ((win[t - j] - mean) ** 2) for t in range(j, period)) / denom_vr
                        w_j = 2.0 * (vr_lag - j) / vr_lag
                        theta += w_j * w_j * dj
                    if theta > 1e-30:
                        z_o[i] = Decimal.from_float((vr - 1.0) / math.sqrt(theta))
        # DFA-1
        if period >= 16:
            if lo_w == hi_w:
                dfa_o[i] = Decimal("0.5")
            else:
                mean = sum(win) / period
                prof = []
                cum = 0.0
                for v in win:
                    cum += v - mean
                    prof.append(cum)
                ls, lf = [], []
                s_len = period // 2
                while s_len >= 4:
                    n_seg = period // s_len
                    j_m = 0.5 * (s_len - 1)
                    sjj = s_len * (s_len * s_len - 1.0) / 12.0
                    tv = 0.0
                    for v_idx in range(n_seg):
                        off = v_idx * s_len
                        seg = prof[off : off + s_len]
                        ym = sum(seg) / s_len
                        sjy = sum((j - j_m) * (seg[j] - ym) for j in range(s_len))
                        sl = sjy / sjj
                        ic = ym - sl * j_m
                        tv += sum((seg[j] - (ic + sl * j)) ** 2 for j in range(s_len)) / s_len
                    f_val = math.sqrt(tv / n_seg)
                    if f_val > 0.0 and math.isfinite(f_val):
                        ls.append(math.log(s_len))
                        lf.append(math.log(f_val))
                    s_len //= 2
                if len(ls) < 3:
                    dfa_o[i] = Decimal("0.5")
                else:
                    mx, my = sum(ls) / len(ls), sum(lf) / len(lf)
                    var = sum((ls[k] - mx) ** 2 for k in range(len(ls)))
                    cov = sum((ls[k] - mx) * (lf[k] - my) for k in range(len(ls)))
                    if var > 0.0:
                        dfa_o[i] = Decimal.from_float(max(0.0, min(2.0, cov / var)))
    return [h_o, m_o, vr_o, z_o, dfa_o]


def ind_jarque_bera(inp, period, alpha, use_log_return):
    close_f = [float(x) for x in inp["close"]]
    n = len(close_f)
    p_o, a_o, jb_o = [None] * n, [None] * n, [None] * n
    rets = []
    for i in range(n):
        if i == 0:
            rets.append(math.nan)
        elif use_log_return:
            rets.append(math.log(close_f[i] / close_f[i - 1]) if (close_f[i] > 0.0 and close_f[i - 1] > 0.0) else math.nan)
        else:
            rets.append((close_f[i] - close_f[i - 1]) / close_f[i - 1] if close_f[i - 1] > 0.0 else math.nan)
    lvl = Decimal.from_float(alpha)
    for i in range(period, n):
        win = rets[i - period + 1 : i + 1]
        if period < 8 or any(not math.isfinite(x) for x in win):
            continue
        mean = sum(win) / period
        m2 = sum((x - mean) ** 2 for x in win)
        if not (m2 / period > 1e-14):
            continue
        m3 = sum((x - mean) ** 3 for x in win)
        m4 = sum((x - mean) ** 4 for x in win)
        b1 = (m3 / period) / ((m2 / period) ** 1.5)
        b2 = ((m4 / period) / ((m2 / period) ** 2)) - 3.0
        jb = period / 6.0 * (b1 * b1 + b2 * b2 / 4.0)
        p_o[i] = Decimal.from_float(math.exp(-jb / 2.0))
        a_o[i] = lvl
        jb_o[i] = Decimal.from_float(jb)
    return [p_o, a_o, jb_o]


def ind_kpss_stationarity(inp, period, use_returns):
    close_f = [float(x) for x in inp["close"]]
    n = len(close_f)
    eta_o, c5_o, c1_o = [None] * n, [None] * n, [None] * n
    if use_returns:
        obs = [math.log(close_f[i] / close_f[i - 1]) if (i > 0 and close_f[i] > 0.0 and close_f[i - 1] > 0.0) else math.nan for i in range(n)]
        first_bar = period
    else:
        obs = close_f
        first_bar = period - 1
    c5, c1 = Decimal("0.463"), Decimal("0.739")
    for i in range(first_bar, n):
        win = obs[i - period + 1 : i + 1]
        if period < 8 or any(not math.isfinite(x) for x in win):
            continue
        mean = sum(win) / period
        g0 = sum((x - mean) ** 2 for x in win) / period
        if use_returns:
            if not (g0 > 1e-14):
                continue
        else:
            if not (math.sqrt(g0) >= max(1e-10, 1e-12 * abs(mean))):
                continue
        if not (g0 > 1e-20):
            continue
        ps, sps = 0.0, 0.0
        for x in win:
            ps += x - mean
            sps += ps * ps
        lmax = max(1, int(math.floor(4.0 * ((period / 100.0) ** 0.25))))
        if lmax >= period:
            lmax = period - 1
        lrv = g0
        for lg in range(1, lmax + 1):
            cov = sum((win[t] - mean) * (win[t - lg] - mean) for t in range(lg, period)) / period
            lrv += 2.0 * (1.0 - lg / (lmax + 1)) * cov
        if not (lrv > 1e-16 * g0 and math.isfinite(lrv)):
            lrv = g0
        eta_o[i] = Decimal.from_float((sps / (period * period)) / lrv)
        c5_o[i] = c5
        c1_o[i] = c1
    return [eta_o, c5_o, c1_o]


def ind_ljung_box_q(inp, period, max_lag, alpha):
    close_f = [float(x) for x in inp["close"]]
    n = len(close_f)
    p_o, a_o, q_o = [None] * n, [None] * n, [None] * n
    lags = min(max_lag, period // 5)
    if lags < 1 or lags >= period:
        return [p_o, a_o, q_o]
    rets = [math.log(close_f[i] / close_f[i - 1]) if (i > 0 and close_f[i] > 0.0 and close_f[i - 1] > 0.0) else math.nan for i in range(n)]
    lvl = Decimal.from_float(alpha)
    for i in range(period, n):
        win = rets[i - period + 1 : i + 1]
        if any(not math.isfinite(x) for x in win):
            continue
        mean = sum(win) / period
        g0 = sum((x - mean) ** 2 for x in win) / period
        if not (g0 > 1e-14):
            continue
        wt = 0.0
        for k in range(1, lags + 1):
            cov = sum((win[t] - mean) * (win[t - k] - mean) for t in range(k, period))
            rho = (cov / period) / g0
            wt += (rho * rho) / (period - k)
        q_val = period * (period + 2.0) * wt
        p_val = _chi2_upper_tail(float(lags), q_val)
        if math.isfinite(p_val):
            p_o[i] = Decimal.from_float(p_val)
            a_o[i] = lvl
            q_o[i] = Decimal.from_float(q_val)
    return [p_o, a_o, q_o]


def _return_series_f(close_d, use_log):
    cf = [float(x) for x in close_d]
    n = len(cf)
    rets = [math.nan] * n
    for i in range(1, n):
        p0, p1 = cf[i - 1], cf[i]
        if use_log:
            if p0 > 0.0 and p1 > 0.0 and math.isfinite(p0) and math.isfinite(p1):
                rets[i] = math.log(p1 / p0)
        else:
            if abs(p0) > 1e-12 and math.isfinite(p0) and math.isfinite(p1):
                rets[i] = (p1 - p0) / p0
    return rets


def _beta_cf(a, b, x):
    tiny, eps = 1e-30, 1e-15
    qab, qap, qam = a + b, a + 1.0, a - 1.0
    c = 1.0
    d = 1.0 - qab * x / qap
    if abs(d) < tiny:
        d = tiny
    d = 1.0 / d
    h = d
    for m in range(1, 201):
        m2 = 2 * m
        aa = m * (b - m) * x / ((qam + m2) * (a + m2))
        d = 1.0 + aa * d
        if abs(d) < tiny:
            d = tiny
        c = 1.0 + aa / c
        if abs(c) < tiny:
            c = tiny
        d = 1.0 / d
        h *= d * c
        aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2))
        d = 1.0 + aa * d
        if abs(d) < tiny:
            d = tiny
        c = 1.0 + aa / c
        if abs(c) < tiny:
            c = tiny
        d = 1.0 / d
        delta = d * c
        h *= delta
        if abs(delta - 1.0) <= eps:
            return h
    return math.nan


def _inc_beta(x, a, b):
    if x <= 0.0:
        return 0.0
    if x >= 1.0:
        return 1.0
    bt = math.exp(math.lgamma(a + b) - math.lgamma(a) - math.lgamma(b) + a * math.log(x) + b * math.log(1.0 - x))
    if x < (a + 1.0) / (a + b + 2.0):
        return max(0.0, min(1.0, bt * _beta_cf(a, b, x) / a))
    return max(0.0, min(1.0, 1.0 - bt * _beta_cf(b, a, 1.0 - x) / b))


def _is_flat_window(vals):
    n = len(vals)
    if n == 0 or any(not math.isfinite(x) for x in vals):
        return True, 0.0, 0.0
    mean = sum(vals) / n
    m2 = sum((x - mean) ** 2 for x in vals)
    std = math.sqrt(m2 / n)
    return std < max(1e-10, 1e-12 * abs(mean)), mean, m2


def ind_kl_divergence(inp, period, baseline_period, use_log, bin_count):
    rets = _return_series_f(inp["close"], use_log)
    n = len(rets)
    out = [None] * n
    alpha = 1e-6
    for i in range(n):
        bf = i - period - baseline_period + 1
        if bf < 1:
            continue
        recent = rets[i - period + 1 : i + 1]
        base = rets[bf : i - period + 1]
        if any(not math.isfinite(x) for x in recent) or any(not math.isfinite(x) for x in base):
            continue
        lo = min(min(recent), min(base))
        hi = max(max(recent), max(base))
        rng = hi - lo
        if not (rng > 0.0 and math.isfinite(rng)):
            continue
        c1, c2 = [0.0] * bin_count, [0.0] * bin_count
        for v in recent:
            b = min(bin_count - 1, max(0, int(math.floor((v - lo) / rng * bin_count))))
            c1[b] += 1.0
        for v in base:
            b = min(bin_count - 1, max(0, int(math.floor((v - lo) / rng * bin_count))))
            c2[b] += 1.0
        d1 = period + bin_count * alpha
        d2 = baseline_period + bin_count * alpha
        s = 0.0
        for b in range(bin_count):
            pb = (c1[b] + alpha) / d1
            qb = (c2[b] + alpha) / d2
            if pb > 1e-12:
                s += pb * math.log(pb / qb)
        if math.isfinite(s):
            out[i] = Decimal.from_float(s)
    return [out]


def ind_ks_two_sample_test(inp, period, baseline_period, use_log):
    rets = _return_series_f(inp["close"], use_log)
    n = len(rets)
    d_o, p_o = [None] * n, [None] * n
    for idx in range(n):
        bf = idx - period - baseline_period + 1
        if bf < 1:
            continue
        x = rets[idx - period + 1 : idx + 1]
        y = rets[bf : idx - period + 1]
        if any(not math.isfinite(v) for v in x) or any(not math.isfinite(v) for v in y):
            continue
        a, b = sorted(x), sorted(y)
        nx, ny = len(a), len(b)
        i, j, d = 0, 0, 0.0
        while i < nx or j < ny:
            v = min(a[i], b[j]) if (i < nx and j < ny) else (a[i] if i < nx else b[j])
            while i < nx and a[i] == v:
                i += 1
            while j < ny and b[j] == v:
                j += 1
            d = max(d, abs((i / nx) - (j / ny)))
        ne = (nx * ny) / (nx + ny)
        sne = math.sqrt(ne)
        lam = (sne + 0.12 + 0.11 / sne) * d
        p = 1.0
        if lam > 0.0:
            total, sign = 0.0, 1.0
            for term in range(1, 101):
                total += sign * math.exp(-2.0 * term * term * lam * lam)
                sign = -sign
            p = max(0.0, min(1.0, 2.0 * total))
        if math.isfinite(d) and math.isfinite(p):
            d_o[idx] = Decimal.from_float(d)
            p_o[idx] = Decimal.from_float(p)
    return [d_o, p_o]


def ind_mann_whitney_u_test(inp, period, baseline_period, use_log):
    rets = _return_series_f(inp["close"], use_log)
    n_tot = len(rets)
    u_o, p_o = [None] * n_tot, [None] * n_tot
    for bar in range(n_tot):
        bf = bar - period - baseline_period + 1
        if bf < 1:
            continue
        x = rets[bar - period + 1 : bar + 1]
        y = rets[bf : bar - period + 1]
        if any(not math.isfinite(v) for v in x) or any(not math.isfinite(v) for v in y):
            continue
        n1, n2 = len(x), len(y)
        m = n1 + n2
        comb = x + y
        order = sorted(range(m), key=lambda k: comb[k])
        ranks = [0.0] * m
        tie_sum, has_tie, idx, all_tied = 0.0, False, 0, False
        while idx < m:
            end = idx
            val = comb[order[idx]]
            while end + 1 < m and comb[order[end + 1]] == val:
                end += 1
            run = end - idx + 1
            if run == m:
                all_tied = True
                break
            if run > 1:
                has_tie = True
                tie_sum += run ** 3 - run
            avg_r = 0.5 * ((idx + 1) + (end + 1))
            for k in range(idx, end + 1):
                ranks[order[k]] = avg_r
            idx = end + 1
        if all_tied:
            continue
        rs1 = sum(ranks[:n1])
        u1 = rs1 - 0.5 * n1 * (n1 + 1)
        u2 = n1 * n2 - u1
        u_min = min(u1, u2)
        if -1e-12 < u_min < 0.0:
            u_min = 0.0
        if not has_tie and m <= 20:
            u_target = min(max(0, int(round(u_min))), n1 * n2 - max(0, int(round(u_min))))
            width = u_target + 1
            dp = [0] * ((n1 + 1) * width)
            dp[0] = 1
            for pos in range(m):
                for c in range(min(pos, n1 - 1), -1, -1):
                    add_u = pos - c
                    if add_u > u_target:
                        continue
                    src, dst = c * width, (c + 1) * width
                    for u in range(u_target - add_u + 1):
                        dp[dst + u + add_u] += dp[src + u]
            tail = sum(dp[n1 * width : n1 * width + u_target + 1])
            p = min(1.0, (2.0 * tail) / math.comb(m, n1))
        else:
            su2 = (n1 * n2 / 12.0) * ((m + 1.0) - tie_sum / (m * (m - 1)))
            if not (su2 > 1e-14):
                continue
            mu_u = 0.5 * n1 * n2
            z = max(0.0, abs(u_min - mu_u) - 0.5) / math.sqrt(su2)
            p = max(0.0, min(1.0, math.erfc(z / math.sqrt(2.0))))
        if math.isfinite(u_min) and math.isfinite(p):
            u_o[bar] = Decimal.from_float(0.0 if u_min == 0.0 else u_min)
            p_o[bar] = Decimal.from_float(p)
    return [u_o, p_o]


def ind_one_sample_t_test(inp, period, use_log, null_mean):
    rets = _return_series_f(inp["close"], use_log)
    n = len(rets)
    t_o, p_o = [None] * n, [None] * n
    df = float(period - 1)
    for i in range(period, n):
        win = rets[i - period + 1 : i + 1]
        flat, mean, m2 = _is_flat_window(win)
        if flat:
            continue
        t = (mean - null_mean) / (math.sqrt(m2 / df) / math.sqrt(period))
        p = _inc_beta(df / (df + t * t), 0.5 * df, 0.5)
        if math.isfinite(t) and math.isfinite(p):
            t_o[i] = Decimal.from_float(t)
            p_o[i] = Decimal.from_float(max(0.0, min(1.0, p)))
    return [t_o, p_o]


def ind_two_sample_t_test(inp, period, baseline_period, use_log):
    rets = _return_series_f(inp["close"], use_log)
    n = len(rets)
    t_o, p_o = [None] * n, [None] * n
    for i in range(n):
        bf = i - period - baseline_period + 1
        if bf < 1:
            continue
        x = rets[i - period + 1 : i + 1]
        y = rets[bf : i - period + 1]
        fx, mx, m2x = _is_flat_window(x)
        fy, my, m2y = _is_flat_window(y)
        if any(not math.isfinite(v) for v in x) or any(not math.isfinite(v) for v in y) or (fx and fy):
            continue
        nx, ny = len(x), len(y)
        vx = 0.0 if fx else m2x / (nx - 1) / nx
        vy = 0.0 if fy else m2y / (ny - 1) / ny
        s = vx + vy
        t = (mx - my) / math.sqrt(s)
        df = (s * s) / ((vx * vx / (nx - 1)) + (vy * vy / (ny - 1)))
        p = _inc_beta(df / (df + t * t), 0.5 * df, 0.5)
        if math.isfinite(t) and math.isfinite(p):
            t_o[i] = Decimal.from_float(t)
            p_o[i] = Decimal.from_float(max(0.0, min(1.0, p)))
    return [t_o, p_o]


def _z_norm_1e12(win):
    m = len(win)
    mean = sum(win) / m
    std = math.sqrt(sum((x - mean) ** 2 for x in win) / m)
    if std <= 1e-12:
        return None
    return [(x - mean) / std for x in win]


def ind_frechet_oscillator(inp, period, lag):
    cf = [float(x) for x in inp["close"]]
    n = len(cf)
    out = [None] * n
    for i in range(period + lag - 1, n):
        z1 = _z_norm_1e12(cf[i - period + 1 : i + 1])
        z2 = _z_norm_1e12(cf[i - lag - period + 1 : i - lag + 1])
        if z1 is None and z2 is None:
            out[i] = ZERO
            continue
        if z1 is None or z2 is None:
            continue
        m = len(z1)
        prev = [0.0] * m
        prev[0] = abs(z1[0] - z2[0])
        for j in range(1, m):
            prev[j] = max(prev[j - 1], abs(z1[0] - z2[j]))
        for r in range(1, m):
            curr = [0.0] * m
            curr[0] = max(prev[0], abs(z1[r] - z2[0]))
            for j in range(1, m):
                curr[j] = max(min(curr[j - 1], prev[j], prev[j - 1]), abs(z1[r] - z2[j]))
            prev = curr
        out[i] = Decimal.from_float(prev[m - 1])
    return [out]


def ind_structural_dtw(inp, period, lag, radius):
    cf = [float(x) for x in inp["close"]]
    n = len(cf)
    out = [None] * n
    banded = radius != -1
    for i in range(period + lag - 1, n):
        z1 = _z_norm_1e12(cf[i - period + 1 : i + 1])
        z2 = _z_norm_1e12(cf[i - lag - period + 1 : i - lag + 1])
        if z1 is None and z2 is None:
            out[i] = ZERO
            continue
        if z1 is None or z2 is None:
            continue
        m = len(z1)
        if m == 1:
            out[i] = Decimal.from_float(abs(z1[0] - z2[0]))
            continue
        prev = [math.inf] * m
        prev[0] = (z1[0] - z2[0]) ** 2
        for j in range(1, m):
            if banded and j > radius:
                break
            d = z1[0] - z2[j]
            prev[j] = prev[j - 1] + d * d
        for r in range(1, m):
            j_s, j_e = (0, m - 1)
            if banded:
                j_s, j_e = max(0, r - radius), min(m - 1, r + radius)
            curr = [math.inf] * m
            for j in range(j_s, j_e + 1):
                d = z1[r] - z2[j]
                best = prev[j] if j == 0 else min(prev[j], prev[j - 1], curr[j - 1])
                curr[j] = d * d + best
            prev = curr
        val = math.sqrt(prev[m - 1])
        if math.isfinite(val):
            out[i] = Decimal.from_float(val)
    return [out]


def _levinson_durbin(acov, p):
    if p == 0:
        return [], True
    if len(acov) < p + 1 or acov[0] <= 1e-12 or not math.isfinite(acov[0]):
        return None, False
    phi = [0.0] * p
    k1 = acov[1] / acov[0]
    if not math.isfinite(k1):
        return None, False
    k1 = max(-0.999999, min(0.999999, k1))
    phi[0] = k1
    v = acov[0] * (1.0 - k1 * k1)
    for k in range(2, p + 1):
        old = phi[: k - 1]
        num = acov[k] - sum(old[j - 1] * acov[k - j] for j in range(1, k))
        if v <= 1e-12:
            return None, False
        kk = num / v
        if not math.isfinite(kk):
            return None, False
        kk = max(-0.999999, min(0.999999, kk))
        phi[k - 1] = kk
        for j in range(1, k):
            phi[j - 1] = old[j - 1] - kk * old[k - 1 - j]
        v *= 1.0 - kk * kk
    return phi, True


def _solve_linear(a_flat, b_vec, n):
    if n == 0:
        return [], True
    a = [list(a_flat[r * n : (r + 1) * n]) for r in range(n)]
    b = list(b_vec)
    for k in range(n):
        piv = max(range(k, n), key=lambda r: abs(a[r][k]))
        if abs(a[piv][k]) <= 1e-12:
            return None, False
        if piv != k:
            a[k], a[piv] = a[piv], a[k]
            b[k], b[piv] = b[piv], b[k]
        diag = a[k][k]
        for i in range(k + 1, n):
            fac = a[i][k] / diag
            a[i][k] = 0.0
            for j in range(k + 1, n):
                a[i][j] -= fac * a[k][j]
            b[i] -= fac * b[k]
    x = [0.0] * n
    for i in range(n - 1, -1, -1):
        s = b[i] - sum(a[i][j] * x[j] for j in range(i + 1, n))
        if abs(a[i][i]) <= 1e-12 or not math.isfinite(s / a[i][i]):
            return None, False
        x[i] = s / a[i][i]
    return x, True


def _undiff(df, win, d):
    if d == 0:
        return df
    if d == 1:
        return win[-1] + df
    return 2.0 * win[-1] - win[-2] + df


def ind_arima(inp, p, d, q, period, auto_sel, refit_int):
    close_d = inp["close"]
    cf = [float(x) for x in close_d]
    n_tot = len(cf)
    out = [None] * n_tot
    if n_tot < period or period < 2:
        return [out]
    for bar in range(period - 1, n_tot):
        win = cf[bar - period + 1 : bar + 1]
        lo, hi = min(win), max(win)
        rng = hi - lo
        if period < p + d + q + 2 or rng <= 1e-9 or (lo > 0.0 and rng / lo <= 1e-9):
            out[bar] = close_d[bar]
            continue
        nn = period - d
        if d == 0:
            diff = list(win)
        elif d == 1:
            diff = [win[t + 1] - win[t] for t in range(nn)]
        else:
            diff = [win[t + 2] - 2.0 * win[t + 1] + win[t] for t in range(nn)]
        mu = sum(diff) / nn
        yt = [x - mu for x in diff]
        forecast = None
        if p == 0 and q == 0:
            forecast = _undiff(mu, win, d)
        elif q == 0:
            gam = [sum(yt[i] * yt[i + k] for i in range(nn - k)) / nn for k in range(p + 1)]
            phi, ok = _levinson_durbin(gam, p)
            if ok:
                forecast = _undiff(mu + sum(phi[i] * yt[nn - 1 - i] for i in range(p)), win, d)
        else:
            m = min(nn // 4, max(p + q + 2, 8))
            if 1 <= m < nn - 1:
                ga = [sum(yt[i] * yt[i + k] for i in range(nn - k)) / nn for k in range(m + 1)]
                pa, ok1 = _levinson_durbin(ga, m)
                if ok1:
                    res = [0.0] * nn
                    for t in range(m, nn):
                        res[t] = yt[t] - sum(pa[k - 1] * yt[t - k] for k in range(1, m + 1))
                    kt = p + q
                    t0 = max(p, m + q)
                    if nn - t0 > kt:
                        ztz = [0.0] * (kt * kt)
                        zty = [0.0] * kt
                        for t in range(t0, nn):
                            zr = [yt[t - 1 - i] for i in range(p)] + [res[t - 1 - j] for j in range(q)]
                            yv = yt[t]
                            for r in range(kt):
                                zty[r] += zr[r] * yv
                                for c in range(kt):
                                    ztz[r * kt + c] += zr[r] * zr[c]
                        beta, ok2 = _solve_linear(ztz, zty, kt)
                        if ok2:
                            pf = mu
                            for i in range(p):
                                c = beta[i]
                                if abs(c) > 2.0:
                                    c = math.copysign(2.0, c)
                                pf += c * yt[nn - 1 - i]
                            for j in range(q):
                                c = beta[p + j]
                                if abs(c) > 2.0:
                                    c = math.copysign(2.0, c)
                                pf += c * res[nn - 1 - j]
                            forecast = _undiff(pf, win, d)
        out[bar] = Decimal.from_float(forecast) if (forecast is not None and math.isfinite(forecast)) else close_d[bar]
    return [out]


def ind_bocpd(inp, hazard_lambda, max_r, warmup, cusum_drift, cusum_thresh):
    rets = _return_series_f(inp["close"], True)
    n = len(rets)
    cp_o, erl_o, map_o, cu_o, cd_o = [None] * n, [None] * n, [None] * n, [None] * n, [None] * n
    hazard = 1.0 / hazard_lambda
    mu0, k0, a0, b0 = 0.0, 1.0, 1.0, 1.0
    p_run = [0.0] * (max_r + 1)
    mu = [0.0] * (max_r + 1)
    kap = [0.0] * (max_r + 1)
    alp = [0.0] * (max_r + 1)
    bet = [0.0] * (max_r + 1)

    def reset():
        for i in range(max_r + 1):
            p_run[i] = 0.0
        p_run[0] = 1.0
        mu[0], kap[0], alp[0], bet[0] = mu0, k0, a0, b0
        return 0

    active_max = reset()
    init_run = 0
    s_plus, s_minus = 0.0, 0.0
    for t in range(n):
        start = t - warmup + 1
        if t < warmup or start < 1 or any(not math.isfinite(v) for v in rets[start : t + 1]):
            active_max = reset()
            init_run, s_plus, s_minus = 0, 0.0, 0.0
            continue
        win = rets[start : t + 1]
        mw = sum(win) / warmup
        sw = math.sqrt(sum((v - mw) ** 2 for v in win) / (warmup - 1))
        x = 0.0 if not (sw > 1e-12) else (rets[t] - mw) / sw
        nxt_max = min(active_max + 1, max_r)
        nxt = [0.0] * (max_r + 1)
        gm = 0.0
        for r in range(active_max + 1):
            nu = 2.0 * alp[r]
            ssq = (bet[r] * (kap[r] + 1.0)) / (alp[r] * kap[r])
            diff = x - mu[r]
            z = (diff * diff) / (nu * ssq)
            lp = math.lgamma((nu + 1.0) * 0.5) - math.lgamma(nu * 0.5) - 0.5 * math.log(math.pi * nu * ssq) - ((nu + 1.0) * 0.5) * math.log(1.0 + z)
            pred = math.exp(lp)
            if not (math.isfinite(pred) and pred > 1e-300):
                pred = 1e-300
            wt = p_run[r] * pred
            dest = r + 1 if r < max_r else max_r
            nxt[dest] += wt * (1.0 - hazard)
            gm += wt * hazard
        nxt[0] = gm
        tot = sum(nxt[: nxt_max + 1])
        if not (tot > 1e-300 and math.isfinite(tot)):
            active_max = reset()
            init_run = 0
        else:
            for r in range(nxt_max + 1):
                p_run[r] = nxt[r] / tot
            for r in range(nxt_max, 0, -1):
                kp, mp = kap[r - 1], mu[r - 1]
                kn = kp + 1.0
                df = x - mp
                kap[r] = kn
                mu[r] = (kp * mp + x) / kn
                alp[r] = alp[r - 1] + 0.5
                bet[r] = bet[r - 1] + (kp * df * df) / (2.0 * kn)
            mu[0], kap[0], alp[0], bet[0] = mu0, k0, a0, b0
            active_max = nxt_max
            if init_run <= max_r:
                init_run += 1
        short_end = min(5, active_max)
        cp = sum(p_run[r] for r in range(short_end + 1) if not (r == init_run and init_run <= 5))
        cp = max(0.0, min(1.0, cp))
        erl, map_r, map_w = 0.0, 0, p_run[0]
        for r in range(active_max + 1):
            w_r = p_run[r]
            erl += r * w_r
            if w_r > map_w:
                map_w, map_r = w_r, r
        s_plus = max(0.0, s_plus + x - cusum_drift)
        s_minus = max(0.0, s_minus - x - cusum_drift)
        cp_o[t] = Decimal.from_float(cp)
        erl_o[t] = Decimal.from_float(erl)
        map_o[t] = Decimal(map_r)
        cu_o[t] = Decimal.from_float(s_plus)
        cd_o[t] = Decimal.from_float(s_minus)
        if s_plus > cusum_thresh:
            s_plus = 0.0
        if s_minus > cusum_thresh:
            s_minus = 0.0
    return [cp_o, erl_o, map_o, cu_o, cd_o]


def _nelder_mead_minimize(obj, x0, max_iter, f_tol=1e-10, p_tol=1e-8):
    n = len(x0)
    verts = [list(x0)]
    for i in range(n):
        v = list(x0)
        v[i] += 0.05 * abs(x0[i]) if x0[i] != 0.0 else 0.00025
        verts.append(v)

    def eval_pt(pt):
        val = obj(pt)
        return math.inf if math.isnan(val) else val

    vals = [eval_pt(v) for v in verts]

    def sort_v():
        for i in range(1, n + 1):
            j = i
            while j > 0 and vals[j] < vals[j - 1]:
                vals[j], vals[j - 1] = vals[j - 1], vals[j]
                verts[j], verts[j - 1] = verts[j - 1], verts[j]
                j -= 1

    def converged():
        best = vals[0]
        if math.isinf(best):
            return False
        for v_i in range(1, n + 1):
            if not (abs(vals[v_i] - best) <= f_tol):
                return False
            for d in range(n):
                if abs(verts[v_i][d] - verts[0][d]) > p_tol:
                    return False
        return True

    conv = False
    for _ in range(max_iter):
        sort_v()
        if converged():
            conv = True
            break
        cent = [sum(verts[v_i][d] for v_i in range(n)) / n for d in range(n)]
        worst = verts[n]
        w_val = vals[n]
        trial = [cent[d] + 1.0 * (cent[d] - worst[d]) for d in range(n)]
        ref = eval_pt(trial)
        if ref < vals[0]:
            trial2 = [cent[d] + 2.0 * (cent[d] - worst[d]) for d in range(n)]
            exp_v = eval_pt(trial2)
            if exp_v < ref:
                verts[n], vals[n] = trial2, exp_v
            else:
                verts[n], vals[n] = trial, ref
        elif ref < vals[n - 1]:
            verts[n], vals[n] = trial, ref
        else:
            outside = ref < w_val
            coef = 0.5 if outside else -0.5
            trial2 = [cent[d] + coef * (cent[d] - worst[d]) for d in range(n)]
            con_v = eval_pt(trial2)
            if con_v < (ref if outside else w_val):
                verts[n], vals[n] = trial2, con_v
            else:
                best_v = verts[0]
                for v_i in range(1, n + 1):
                    verts[v_i] = [best_v[d] + 0.5 * (verts[v_i][d] - best_v[d]) for d in range(n)]
                    vals[v_i] = eval_pt(verts[v_i])
    sort_v()
    return verts[0], vals[0], conv


def ind_egarch(inp, period, refit_int, p, q, max_iter, max_sigma_ratio):
    cf = [float(x) for x in inp["close"]]
    n = len(cf)
    rets = [math.nan] + [100.0 * math.log(cf[i] / cf[i - 1]) if (cf[i] > 0.0 and cf[i - 1] > 0.0) else math.nan for i in range(1, n)]
    vol = [None] * n
    first_fit = period + 1
    if n <= first_fit:
        return [vol]
    c_ll = -0.5 * math.log(2.0 * math.pi)
    e_abs_z = math.sqrt(2.0 / math.pi)
    log_v_ceil = math.log(1.7976931348623157e308) - 0.1
    omega_rng = math.log(10000.0)
    grid_a = (0.01, 0.05, 0.1, 0.2)
    grid_g = (-0.1, 0.0, 0.1)
    grid_b = (0.5, 0.7, 0.9, 0.98)
    beta_start = 2 + 2 * p
    gamma_start = 2 + p
    k_tot = 2 + 2 * p + q
    fit_count = (n - 1 - first_fit) // refit_int + 1
    for fk in range(fit_count):
        fit_bar = first_fit + fk * refit_int
        block_end = min(fit_bar + refit_int - 1, n - 1)
        ws = fit_bar - period
        win = rets[ws:fit_bar]
        if any(not math.isfinite(r) for r in win):
            continue
        mean = sum(win) / period
        sq = [(r - mean) ** 2 for r in win]
        ms = sum(sq) / period
        if not (ms > 0.0 and math.isfinite(ms)):
            continue
        tau = min(75, period)
        wt, wsum, wval = 1.0, 0.0, 0.0
        for t in range(tau):
            wval += wt * sq[t]
            wsum += wt
            wt *= 0.94
        back = wval / wsum
        if not (back > 0.0):
            continue
        log_back = math.log(back)
        log_ms = math.log(ms)
        min_var = ms / 1e8
        max_var = 1e7 * (1.0 + max(sq))
        om_lo, om_hi = log_ms - omega_rng, log_ms + omega_rng

        def recurse(data, theta, emit_sigma=False, check_from=10**9):
            mu, om = theta[0], theta[1]
            dn = len(data)
            steps = dn + 1 if emit_sigma else dn
            ln_s2 = [0.0] * steps
            zv = [0.0] * dn
            sigs = [0.0] * steps if emit_sigma else None
            ll = 0.0
            first_guard = -1
            for t in range(steps):
                ln = om
                for i in range(p):
                    if t - 1 - i >= 0:
                        zp = zv[t - 1 - i]
                        ln += theta[2 + i] * (abs(zp) - e_abs_z) + theta[gamma_start + i] * zp
                for j in range(q):
                    ln += theta[beta_start + j] * (log_back if t - 1 - j < 0 else ln_s2[t - 1 - j])
                ln = min(ln, log_v_ceil)
                var = math.exp(ln)
                if var <= min_var:
                    var = min_var
                    if first_guard < 0 and t >= check_from:
                        first_guard = t
                elif var > max_var:
                    var = max_var + math.log(var) - math.log(max_var)
                    if first_guard < 0 and t >= check_from:
                        first_guard = t
                ln = math.log(var)
                ln_s2[t] = ln
                if emit_sigma:
                    sigs[t] = math.sqrt(var)
                if t < dn:
                    res = data[t] - mu
                    zv[t] = res / math.sqrt(var)
                    ll += c_ll - 0.5 * (ln + res * res / var)
            return (ll if math.isfinite(ll) else -math.inf), sigs, first_guard

        def obj(x):
            if x[1] < om_lo or x[1] > om_hi:
                return math.inf
            bsum = 0.0
            for j in range(q):
                bj = x[beta_start + j]
                if not (bj >= 0.0) or bj > float(q):
                    return math.inf
                bsum += bj
            if bsum > 1.0:
                return math.inf
            ll, _, _ = recurse(win, x)
            return -ll if math.isfinite(ll) else math.inf

        best_grid, best_theta = -math.inf, [0.0] * k_tot
        for ga in grid_a:
            for gg in grid_g:
                for gb in grid_b:
                    cand = [mean, (1.0 - gb) * log_ms] + [ga / p] * p + [gg / p] * p + [gb / q] * q
                    val = obj(cand)
                    if -val > best_grid:
                        best_grid = -val
                        best_theta = cand
        if best_grid == -math.inf:
            continue
        theta, bval, _ = _nelder_mead_minimize(obj, best_theta, max_iter)
        for _ in range(2):
            before = bval
            theta, bval, _ = _nelder_mead_minimize(obj, theta, max_iter)
            if before - bval <= 1e-10:
                break
        if not math.isfinite(bval):
            continue
        _, sigs, f_guard = recurse(rets[ws:block_end], theta, emit_sigma=True, check_from=fit_bar - ws)
        fg_bar = ws + f_guard if f_guard >= 0 else 10**9
        rms = math.exp(0.5 * log_ms)
        for bar in range(fit_bar, block_end + 1):
            bs = sigs[bar - ws]
            if bar >= fg_bar or not (0.01 * rms <= bs <= max_sigma_ratio * rms):
                continue
            vol[bar] = Decimal.from_float(bs)
    return [vol]


def ind_garch11(inp, period, refit_int, max_iter, enable_gjr, annualize, periods_per_year):
    cf = [float(x) for x in inp["close"]]
    n = len(cf)
    rets = [math.nan] + [100.0 * math.log(cf[i] / cf[i - 1]) if (cf[i] > 0.0 and cf[i - 1] > 0.0) else math.nan for i in range(1, n)]
    out = [None] * n
    ann_fac = math.sqrt(periods_per_year) if annualize else 1.0
    log2pi = math.log(2.0 * math.pi)
    dmax = 1.7976931348623157e308
    has_est, fit_m, fit_om, fit_a, fit_b, fit_g, var = False, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0
    for j in range(period, n):
        if (j - period) % refit_int == 0:
            win = rets[j - period + 1 : j + 1]
            if any(not math.isfinite(r) for r in win):
                has_est = False
            else:
                mw = sum(win) / period
                s2 = sum((r - mw) ** 2 for r in win) / period
                if not (s2 > 0.0 and math.isfinite(s2)):
                    has_est = False
                elif not enable_gjr:
                    def nll(a, b):
                        if not (math.isfinite(a) and math.isfinite(b) and a >= 0.0 and b >= 0.0 and a + b <= 0.999):
                            return dmax, math.nan
                        om = s2 * (1.0 - a - b)
                        v, tot = s2, 0.0
                        for r in win:
                            if not (v > 0.0 and math.isfinite(v)):
                                return dmax, math.nan
                            res = r - mw
                            sq = res * res
                            tot += 0.5 * (log2pi + math.log(v) + sq / v)
                            v = om + a * sq + b * v
                        if not (v > 0.0 and math.isfinite(v) and math.isfinite(tot)):
                            return dmax, math.nan
                        return tot, v

                    x, fv, conv = _nelder_mead_minimize(lambda p: nll(p[0], p[1])[0], [0.10, 0.85], max_iter)
                    a, b = x
                    if (not conv) or (not math.isfinite(fv)) or fv >= dmax or not (a >= 0.0 and b >= 0.0 and a + b <= 0.999):
                        a, b = 0.10, 0.85
                    obj_v, nv = nll(a, b)
                    if obj_v >= dmax:
                        has_est = False
                    else:
                        has_est, fit_m, fit_om, fit_a, fit_b, var = True, mw, s2 * (1.0 - a - b), a, b, nv
                else:
                    def nll_gjr(a, b, g):
                        if not (math.isfinite(a) and math.isfinite(b) and math.isfinite(g) and a >= 1e-6 and b >= 1e-6 and g >= 0.0 and a + b + 0.5 * g <= 0.9999):
                            return dmax, math.nan
                        om = max(1e-12, s2 * (1.0 - a - b - 0.5 * g))
                        v, tot = s2, 0.0
                        for r in win:
                            if not (v > 0.0 and math.isfinite(v)):
                                return dmax, math.nan
                            res = r - mw
                            sq = res * res
                            tot += 0.5 * (log2pi + math.log(v) + sq / v)
                            lev = 1.0 if res < 0.0 else 0.0
                            v = om + (a + g * lev) * sq + b * v
                        if not (v > 0.0 and math.isfinite(v) and math.isfinite(tot)):
                            return dmax, math.nan
                        return tot, v

                    x, fv, conv = _nelder_mead_minimize(lambda p: nll_gjr(p[0], p[1], p[2])[0], [0.05, 0.85, 0.10], max_iter)
                    a, b, g = x
                    if (not conv) or (not math.isfinite(fv)) or fv >= dmax or not (a >= 1e-6 and b >= 1e-6 and g >= 0.0 and a + b + 0.5 * g <= 0.9999):
                        a, b, g = 0.05, 0.85, 0.10
                    obj_v, nv = nll_gjr(a, b, g)
                    if obj_v >= dmax:
                        has_est = False
                    else:
                        has_est, fit_m, fit_om, fit_a, fit_b, fit_g, var = True, mw, max(1e-12, s2 * (1.0 - a - b - 0.5 * g)), a, b, g, nv
        elif has_est:
            r = rets[j]
            if math.isfinite(r):
                res = r - fit_m
                if enable_gjr:
                    var = fit_om + (fit_a + fit_g * (1.0 if res < 0.0 else 0.0)) * res * res + fit_b * var
                else:
                    var = fit_om + fit_a * res * res + fit_b * var
                has_est = math.isfinite(var) and var > 0.0
            else:
                has_est = False
        if has_est:
            out[j] = Decimal.from_float(math.sqrt(var) * ann_fac)
    return [out]


def ind_har_rv(inp, est_win, base_est):
    opened, high, low, close = inp["open"], inp["high"], inp["low"], inp["close"]
    n = len(close)
    dv = [math.nan] * n
    if base_est == 0:
        for t in range(n):
            o, h, l, c = float(opened[t]), float(high[t]), float(low[t]), float(close[t])
            if o > 0.0 and h > 0.0 and l > 0.0 and c > 0.0:
                rs = math.log(h / c) * math.log(h / o) + math.log(l / c) * math.log(l / o)
                if math.isfinite(rs):
                    dv[t] = max(0.0, rs)
    elif base_est == 2:
        for t in range(1, n):
            pc, c = float(close[t - 1]), float(close[t])
            if pc > 0.0 and c > 0.0:
                r = math.log(c / pc)
                dv[t] = r * r
    else:
        inner = 5
        k_yz = 0.34 / (1.34 + (inner + 1.0) / (inner - 1.0))
        oret, cret, rs_s = [math.nan] * n, [math.nan] * n, [math.nan] * n
        for t in range(1, n):
            pc, o, h, l, c = float(close[t - 1]), float(opened[t]), float(high[t]), float(low[t]), float(close[t])
            if pc > 0.0 and o > 0.0 and h > 0.0 and l > 0.0 and c > 0.0:
                oret[t] = math.log(o / pc)
                cret[t] = math.log(c / o)
                rs_s[t] = math.log(h / c) * math.log(h / o) + math.log(l / c) * math.log(l / o)
            if t >= inner:
                st = t - inner + 1
                if all(math.isfinite(oret[j]) and math.isfinite(cret[j]) and math.isfinite(rs_s[j]) for j in range(st, t + 1)):
                    mo = sum(oret[st : t + 1]) / inner
                    mc = sum(cret[st : t + 1]) / inner
                    mrs = sum(rs_s[st : t + 1]) / inner
                    so2 = sum((oret[j] - mo) ** 2 for j in range(st, t + 1)) / (inner - 1)
                    sc2 = sum((cret[j] - mc) ** 2 for j in range(st, t + 1)) / (inner - 1)
                    dv[t] = max(0.0, so2 + k_yz * sc2 + (1.0 - k_yz) * mrs)

    def rmean(h):
        res = [math.nan] * n
        for t in range(h - 1, n):
            seg = dv[t - h + 1 : t + 1]
            if all(math.isfinite(v) for v in seg):
                res[t] = max(0.0, sum(seg) / h)
        return res

    rvs, rvm, rvl = rmean(1), rmean(5), rmean(22)
    scale = 100.0
    p_o = [None] * n
    s_o = [Decimal.from_float(math.sqrt(v) * scale) if (math.isfinite(v) and v >= 0.0) else None for v in rvs]
    m_o = [Decimal.from_float(math.sqrt(v) * scale) if (math.isfinite(v) and v >= 0.0) else None for v in rvm]
    l_o = [Decimal.from_float(math.sqrt(v) * scale) if (math.isfinite(v) and v >= 0.0) else None for v in rvl]

    for t in range(n):
        if not (math.isfinite(rvs[t]) and math.isfinite(rvm[t]) and math.isfinite(rvl[t])):
            continue
        start_s = t - est_win + 1
        if start_s < 1:
            continue
        mat = [0.0] * 16
        rhs = [0.0] * 4
        ok_w = True
        for s in range(start_s, t + 1):
            y, x1, x2, x3 = rvs[s], rvs[s - 1], rvm[s - 1], rvl[s - 1]
            if not (math.isfinite(y) and math.isfinite(x1) and math.isfinite(x2) and math.isfinite(x3)):
                ok_w = False
                break
            mat[0] += 1.0
            mat[1] += x1
            mat[2] += x2
            mat[3] += x3
            mat[5] += x1 * x1
            mat[6] += x1 * x2
            mat[7] += x1 * x3
            mat[10] += x2 * x2
            mat[11] += x2 * x3
            mat[15] += x3 * x3
            rhs[0] += y
            rhs[1] += x1 * y
            rhs[2] += x2 * y
            rhs[3] += x3 * y
        if not ok_w:
            continue
        for i in range(4):
            for j in range(i):
                mat[i * 4 + j] = mat[j * 4 + i]
        mean_v = rhs[0] / mat[0]
        if not math.isfinite(mean_v) or mean_v <= 1e-24:
            fc = 0.0
        else:
            inv_m = 1.0 / mean_v
            inv_m2 = inv_m * inv_m
            for i in range(1, 4):
                mat[i] *= inv_m
                mat[i * 4] = mat[i]
                rhs[i] *= inv_m2
                for j in range(1, 4):
                    mat[i * 4 + j] *= inv_m2
            rhs[0] *= inv_m
            mat[5] += 1e-8
            mat[10] += 1e-8
            mat[15] += 1e-8
            # Solve 4x4 with threshold 1e-14
            m4 = [list(mat[r * 4 : (r + 1) * 4]) for r in range(4)]
            r4 = list(rhs)
            solved = True
            for col in range(4):
                piv = max(range(col, 4), key=lambda rr: abs(m4[rr][col]))
                if not (abs(m4[piv][col]) > 1e-14 and math.isfinite(m4[piv][col])):
                    solved = False
                    break
                if piv != col:
                    m4[col], m4[piv] = m4[piv], m4[col]
                    r4[col], r4[piv] = r4[piv], r4[col]
                pv = m4[col][col]
                for row in range(col + 1, 4):
                    fac = m4[row][col] / pv
                    m4[row][col] = 0.0
                    for col2 in range(col + 1, 4):
                        m4[row][col2] -= fac * m4[col][col2]
                    r4[row] -= fac * r4[col]
            beta = [0.0] * 4
            if solved:
                for row in range(3, -1, -1):
                    sm = r4[row] - sum(m4[row][col] * beta[col] for col in range(row + 1, 4))
                    if not (abs(m4[row][row]) > 1e-14) or not math.isfinite(sm / m4[row][row]):
                        solved = False
                        break
                    beta[row] = sm / m4[row][row]
            fc = (beta[0] * mean_v + beta[1] * rvs[t] + beta[2] * rvm[t] + beta[3] * rvl[t]) if solved else math.nan
            if (not solved) or (not math.isfinite(fc)) or fc <= 0.0:
                fc = (rvs[t] + rvm[t] + rvl[t]) / 3.0
        if math.isfinite(fc) and fc >= 0.0:
            p_o[t] = Decimal.from_float(math.sqrt(fc) * scale)
    return [p_o, s_o, m_o, l_o]


def ind_hidden_markov_model(inp, states, period, max_iter, tol):
    cf = [float(x) for x in inp["close"]]
    n = len(cf)
    out = [None] * n
    if period <= 0 or states < 2 or n <= period:
        return [out]
    w, k = period, states

    def emit(xv, muv, ssqv):
        den = math.sqrt(2.0 * math.pi * ssqv)
        d = xv - muv
        dens = (1.0 / den) * math.exp(-(d * d) / (2.0 * ssqv))
        return 1e-250 if (math.isnan(dens) or dens < 1e-250) else dens

    for t in range(w, n):
        wx = []
        bad = False
        for m in range(w):
            pc, cc = cf[t - w + m], cf[t - w + 1 + m]
            if cc <= 1e-12 or pc <= 1e-12 or not (math.isfinite(cc) and math.isfinite(pc)):
                bad = True
                break
            wx.append(math.log(cc / pc))
        if bad:
            continue
        mu_g = sum(wx) / w
        sg2 = max(sum((x - mu_g) ** 2 for x in wx) / w, 1e-6)
        std_g = math.sqrt(sg2)
        pi = [1.0 / k] * k
        trans = [[0.8 if i == j else 0.2 / (k - 1) for j in range(k)] for i in range(k)]
        mu = [mu_g + std_g * ((2.0 * i) / (k - 1.0) - 1.0) for i in range(k)]
        ssq = [sg2] * k
        alpha = [[0.0] * k for _ in range(w)]
        beta = [[0.0] * k for _ in range(w)]
        gamma = [[0.0] * k for _ in range(w)]
        xi = [[[0.0] * k for _ in range(k)] for _ in range(w)]
        cscale = [0.0] * w
        prev_ll = -math.inf
        for it in range(max_iter):
            sa0 = 0.0
            for i in range(k):
                ap = pi[i] * emit(wx[0], mu[i], ssq[i])
                alpha[0][i] = ap
                sa0 += ap
            if sa0 > 1e-250 and math.isfinite(sa0):
                c0 = 1.0 / sa0
                cscale[0] = c0
                for i in range(k):
                    alpha[0][i] *= c0
            else:
                cscale[0] = 1.0
                for i in range(k):
                    alpha[0][i] = 1.0 / k
            for m in range(1, w):
                sam = 0.0
                for j in range(k):
                    ps = sum(alpha[m - 1][i] * trans[i][j] for i in range(k))
                    ap = ps * emit(wx[m], mu[j], ssq[j])
                    alpha[m][j] = ap
                    sam += ap
                if sam > 1e-250 and math.isfinite(sam):
                    cm = 1.0 / sam
                    cscale[m] = cm
                    for j in range(k):
                        alpha[m][j] *= cm
                else:
                    cscale[m] = 1.0
                    for j in range(k):
                        alpha[m][j] = 1.0 / k
            for i in range(k):
                beta[w - 1][i] = cscale[w - 1]
            for m in range(w - 2, -1, -1):
                for i in range(k):
                    st = sum(trans[i][j] * emit(wx[m + 1], mu[j], ssq[j]) * beta[m + 1][j] for j in range(k))
                    beta[m][i] = cscale[m] * st
            for m in range(w):
                dg = max(sum(alpha[m][l] * beta[m][l] for l in range(k)), 1e-250)
                for i in range(k):
                    gamma[m][i] = (alpha[m][i] * beta[m][i]) / dg
            for m in range(w - 1):
                dx = max(sum(alpha[m][l1] * trans[l1][l2] * emit(wx[m + 1], mu[l2], ssq[l2]) * beta[m + 1][l2] for l1 in range(k) for l2 in range(k)), 1e-250)
                for i in range(k):
                    for j in range(k):
                        xi[m][i][j] = (alpha[m][i] * trans[i][j] * emit(wx[m + 1], mu[j], ssq[j]) * beta[m + 1][j]) / dx
            for i in range(k):
                pi[i] = gamma[0][i]
            for i in range(k):
                sgi = sum(gamma[m][i] for m in range(w - 1))
                if sgi > 1e-12:
                    sra = 0.0
                    for j in range(k):
                        trans[i][j] = sum(xi[m][i][j] for m in range(w - 1)) / sgi
                        sra += trans[i][j]
                    nr = max(sra, 1e-12)
                    for j in range(k):
                        trans[i][j] /= nr
                else:
                    for j in range(k):
                        trans[i][j] = 0.8 if i == j else 0.2 / (k - 1)
            for i in range(k):
                sga = sum(gamma[m][i] for m in range(w))
                if sga > 1e-12:
                    nmu = sum(gamma[m][i] * wx[m] for m in range(w)) / sga
                    mu[i] = nmu
                    ssq[i] = max(sum(gamma[m][i] * ((wx[m] - nmu) ** 2) for m in range(w)) / sga, 1e-6)
                else:
                    ssq[i] = max(sg2, 1e-6)
            ll = -sum(math.log(cscale[m]) for m in range(w))
            if it >= 1 and abs(ll - prev_ll) <= tol:
                break
            prev_ll = ll
        fs0 = 0.0
        for i in range(k):
            ap = pi[i] * emit(wx[0], mu[i], ssq[i])
            alpha[0][i] = ap
            fs0 += ap
        if fs0 > 1e-250 and math.isfinite(fs0):
            fc0 = 1.0 / fs0
            for i in range(k):
                alpha[0][i] *= fc0
        else:
            for i in range(k):
                alpha[0][i] = 1.0 / k
        for m in range(1, w):
            fsm = 0.0
            for j in range(k):
                ps = sum(alpha[m - 1][i] * trans[i][j] for i in range(k))
                ap = ps * emit(wx[m], mu[j], ssq[j])
                alpha[m][j] = ap
                fsm += ap
            if fsm > 1e-250 and math.isfinite(fsm):
                fcm = 1.0 / fsm
                for j in range(k):
                    alpha[m][j] *= fcm
            else:
                for j in range(k):
                    alpha[m][j] = 1.0 / k
        bull = 0
        for i in range(1, k):
            dm = mu[i] - mu[bull]
            if dm > 1e-12:
                bull = i
            elif abs(dm) <= 1e-12 and (ssq[i] - ssq[bull]) < -1e-12:
                bull = i
        bp = alpha[w - 1][bull]
        if math.isfinite(bp):
            rnd = (Decimal.from_float(bp) * HUNDRED).quantize(Decimal("0.0001"), rounding=ROUND_HALF_UP)
            out[t] = max(Decimal("0.0000"), min(Decimal("100.0000"), rnd))
    return [out]


def ind_nonlinear_regression(inp, period, model_type):
    cf = [float(x) for x in inp["close"]]
    n = len(cf)
    main_o, b_o, r2_o = [None] * n, [None] * n, [None] * n
    xs = [float(j + 1) for j in range(period)]
    for i in range(period - 1, n):
        win = cf[i - period + 1 : i + 1]
        if any(not math.isfinite(v) for v in win):
            continue
        if model_type in (0, 2) and any(v <= 0.0 for v in win):
            continue
        if model_type == 0:
            x_tr, y_tr = xs, [math.log(v) for v in win]
        elif model_type == 1:
            x_tr, y_tr = [math.log(x) for x in xs], win
        elif model_type == 2:
            x_tr, y_tr = [math.log(x) for x in xs], [math.log(v) for v in win]
        else:
            continue
        mx = sum(x_tr) / period
        my = sum(y_tr) / period
        sxx = sum((xv - mx) ** 2 for xv in x_tr)
        if sxx <= 0.0:
            continue
        b = sum((xv - mx) * (yv - my) for xv, yv in zip(x_tr, y_tr)) / sxx
        a_lin = my - b * mx
        if model_type in (0, 2):
            a = math.exp(a_lin)
            fitted = [a * math.exp(b * x) if model_type == 0 else a * (x ** b) for x in xs]
        else:
            a = a_lin
            fitted = [a + b * math.log(x) for x in xs]
        if any(not math.isfinite(v) for v in fitted) or not math.isfinite(b):
            continue
        mean_y = sum(win) / period
        sse = sum((yv - fv) ** 2 for yv, fv in zip(win, fitted))
        sst = sum((yv - mean_y) ** 2 for yv in win)
        main_o[i] = Decimal.from_float(fitted[-1])
        b_o[i] = Decimal.from_float(b)
        if sst > 0.0:
            r2_o[i] = Decimal.from_float(1.0 - sse / sst)
    return [main_o, b_o, r2_o]


def ind_polynomial_regression(inp, period, degree, horizon):
    cf = [float(x) for x in inp["close"]]
    n = len(cf)
    out = [None] * n
    if n < period or period < degree + 2:
        return [out]
    cols = degree + 1
    inv_span = 2.0 / (period - 1)
    t_target = (period - 1 + horizon) * inv_span - 1.0
    for bar in range(period - 1, n):
        rhs = [cf[bar - period + 1 + r] for r in range(period)]
        mat = []
        frob_sq = 0.0
        for r in range(period):
            t_val = r * inv_span - 1.0
            row = []
            pw = 1.0
            for _ in range(cols):
                row.append(pw)
                frob_sq += pw * pw
                pw *= t_val
            mat.append(row)
        piv_lim = 1e-12 * math.sqrt(frob_sq)
        ok = True
        for k in range(cols):
            nrm = math.sqrt(sum(mat[r][k] ** 2 for r in range(k, period)))
            if not (nrm >= piv_lim and nrm > 0.0):
                ok = False
                break
            alpha = -nrm if mat[k][k] >= 0.0 else nrm
            head = mat[k][k] - alpha
            v_sq = head * head + sum(mat[r][k] ** 2 for r in range(k + 1, period))
            if v_sq > 0.0:
                for j in range(k + 1, cols):
                    dot = head * mat[k][j] + sum(mat[r][k] * mat[r][j] for r in range(k + 1, period))
                    fac = 2.0 * dot / v_sq
                    mat[k][j] -= fac * head
                    for r in range(k + 1, period):
                        mat[r][j] -= fac * mat[r][k]
                rdot = head * rhs[k] + sum(mat[r][k] * rhs[r] for r in range(k + 1, period))
                rfac = 2.0 * rdot / v_sq
                rhs[k] -= rfac * head
                for r in range(k + 1, period):
                    rhs[r] -= rfac * mat[r][k]
            mat[k][k] = alpha
            for r in range(k + 1, period):
                mat[r][k] = 0.0
        if not ok:
            continue
        coeffs = [0.0] * cols
        for r in range(cols - 1, -1, -1):
            s_val = rhs[r] - sum(mat[r][j] * coeffs[j] for j in range(r + 1, cols))
            coeffs[r] = s_val / mat[r][r]
        val = coeffs[degree]
        for d in range(degree - 1, -1, -1):
            val = val * t_target + coeffs[d]
        if math.isfinite(val):
            out[bar] = ZERO if val == 0.0 else Decimal.from_float(val)
    return [out]


def _median_dec_type7(vals):
    s = sorted(vals)
    m = len(s)
    h = Decimal("0.5") * Decimal(m - 1)
    k = int(h)
    gamma = h - Decimal(k)
    if gamma == ZERO or k + 1 >= m:
        return s[k]
    return (ONE - gamma) * s[k] + gamma * s[k + 1]


def ind_theil_sen_regression(inp, period, band_mult_raw, use_siegel):
    close_d = inp["close"]
    n = len(close_d)
    main_o, up_o, lo_o, sl_o, int_o = [None] * n, [None] * n, [None] * n, [None] * n, [None] * n
    mult = dec(band_mult_raw)
    mad_to_sigma = Decimal("1.482602218505602")
    for bar in range(period - 1, n):
        win = close_d[bar - period + 1 : bar + 1]
        if use_siegel:
            per_bar = []
            for i in range(period):
                row = [(win[j] - win[i]) / Decimal(j - i) for j in range(period) if j != i]
                per_bar.append(_median_dec_type7(row))
            slope = _median_dec_type7(per_bar)
        else:
            slopes = [(win[j] - win[i]) / Decimal(j - i) for i in range(period - 1) for j in range(i + 1, period)]
            slope = _median_dec_type7(slopes)
        intercept = _median_dec_type7([win[i] - slope * Decimal(i) for i in range(period)])
        mad = _median_dec_type7([abs(win[i] - (intercept + slope * Decimal(i))) for i in range(period)])
        fitted_last = intercept + slope * Decimal(period - 1)
        dist = mult * mad_to_sigma * mad
        main_o[bar] = fitted_last
        up_o[bar] = fitted_last + dist
        lo_o[bar] = fitted_last - dist
        sl_o[bar] = slope
        int_o[bar] = intercept
    return [main_o, up_o, lo_o, sl_o, int_o]


def _sma_with_nulls_dec(series, period):
    n = len(series)
    out = [None] * n
    for i in range(period - 1, n):
        seg = series[i - period + 1 : i + 1]
        if all(v is not None for v in seg):
            out[i] = sum(seg, ZERO) / Decimal(period)
    return out


def ind_kst(inp, r1, r2, r3, r4, sig_p):
    close_d = inp["close"]
    n = len(close_d)

    def roc_of(p):
        res = [None] * n
        for i in range(p, n):
            past = close_d[i - p]
            if past != ZERO:
                res[i] = ((close_d[i] - past) / past) * HUNDRED
        return res

    s1 = _sma_with_nulls_dec(roc_of(r1), 10)
    s2 = _sma_with_nulls_dec(roc_of(r2), 10)
    s3 = _sma_with_nulls_dec(roc_of(r3), 10)
    s4 = _sma_with_nulls_dec(roc_of(r4), 15)
    kst_o = [
        None if (s1[i] is None or s2[i] is None or s3[i] is None or s4[i] is None)
        else s1[i] + Decimal(2) * s2[i] + Decimal(3) * s3[i] + Decimal(4) * s4[i]
        for i in range(n)
    ]
    sig_o = _sma_with_nulls_dec(kst_o, sig_p)
    return [kst_o, sig_o]


def ind_granville_law(inp, ma_p, slope_p, dev_thresh):
    high_d, low_d, close_d = inp["high"], inp["low"], inp["close"]
    n = len(close_d)
    signals, ma_o = [None] * n, [None] * n
    min_bars = ma_p + slope_p
    if n < min_bars:
        return [signals, ma_o]
    sma = [ZERO] * n
    run = sum(close_d[:ma_p], ZERO)
    sma[ma_p - 1] = run / Decimal(ma_p)
    for i in range(ma_p, n):
        run += close_d[i] - close_d[i - ma_p]
        sma[i] = run / Decimal(ma_p)
    for i in range(ma_p - 1, n):
        if sma[i] != ZERO:
            ma_o[i] = sma[i]
    bounce_tol = Decimal("0.5")
    flat_thresh = Decimal("0.05")
    for i in range(min_bars, n):
        if sma[i] == ZERO or sma[i - 1] == ZERO:
            continue
        slope = sma[i] - sma[i - slope_p]
        rising = slope > ZERO and (abs(slope) / sma[i]) * HUNDRED > flat_thresh
        falling = slope < ZERO and (abs(slope) / sma[i]) * HUNDRED > flat_thresh
        flat = not rising and not falling
        p, pp = close_d[i], close_d[i - 1]
        ma_v, p_ma = sma[i], sma[i - 1]
        h, l = high_d[i], low_d[i]
        dev_rate = ((p - ma_v) / ma_v) * HUNDRED
        prox_lo = (abs(l - ma_v) / ma_v) * HUNDRED
        prox_hi = (abs(h - ma_v) / ma_v) * HUNDRED
        x_up = pp <= p_ma and p > ma_v
        x_dn = pp >= p_ma and p < ma_v
        above = p > ma_v
        sig = 0
        if falling and dev_rate < -dev_thresh:
            sig = 4
        elif (flat or rising) and x_up:
            sig = 1
        elif rising and x_dn:
            sig = 2
        elif rising and above and prox_lo <= bounce_tol and p > ma_v and p > l:
            sig = 3
        if sig == 0:
            if rising and dev_rate > dev_thresh:
                sig = -4
            elif (flat or falling) and x_dn:
                sig = -1
            elif falling and x_up:
                sig = -2
            elif falling and not above and prox_hi <= bounce_tol and p < ma_v and p < h:
                sig = -3
        signals[i] = Decimal(sig)
    return [signals, ma_o]


def ind_volume_profile_levels(inp, period, row_count):
    high_d, low_d, vol_d = inp["high"], inp["low"], inp["volume"]
    n = len(high_d)
    poc_o, vah_o, val_o = [None] * n, [None] * n, [None] * n
    for i in range(period - 1, n):
        lo = min(low_d[i - period + 1 : i + 1])
        hi = max(high_d[i - period + 1 : i + 1])
        if lo == hi:
            continue
        bin_sz = (hi - lo) / Decimal(row_count)
        if bin_sz == ZERO:
            bin_sz = Decimal("0.01")
        bins = [ZERO] * row_count
        for k in range(i - period + 1, i + 1):
            c_lo, c_hi, c_v = low_d[k], high_d[k], int(vol_d[k])
            first = max(0, min(row_count - 1, int((c_lo - lo) / bin_sz) - 1))
            while first > 0 and lo + Decimal(first) * bin_sz >= c_lo:
                first -= 1
            while first < row_count - 1 and lo + Decimal(first + 1) * bin_sz < c_lo:
                first += 1
            if lo + Decimal(first + 1) * bin_sz < c_lo:
                continue
            last = max(0, min(row_count - 1, int((c_hi - lo) / bin_sz) + 1))
            while last < row_count - 1 and lo + Decimal(last + 1) * bin_sz <= c_hi:
                last += 1
            while last >= 0 and lo + Decimal(last) * bin_sz > c_hi:
                last -= 1
            if last < first:
                continue
            share = Decimal(c_v // (last - first + 1))
            for b in range(first, last + 1):
                bins[b] += share
        poc_idx = 0
        max_v = Decimal(-1)
        for b in range(row_count):
            if bins[b] > max_v:
                max_v = bins[b]
                poc_idx = b
        tot_v = sum(bins, ZERO)
        tgt_v = Decimal(int(int(tot_v) * 0.70))
        cur_v = bins[poc_idx]
        ui, li = poc_idx, poc_idx
        while cur_v < tgt_v:
            uv = bins[ui + 1] if ui + 1 < row_count else ZERO
            lv = bins[li - 1] if li - 1 >= 0 else ZERO
            if uv == ZERO and lv == ZERO:
                break
            if uv >= lv:
                if ui + 1 < row_count:
                    ui += 1
                    cur_v += bins[ui]
            else:
                if li - 1 >= 0:
                    li -= 1
                    cur_v += bins[li]
        poc_o[i] = (lo + Decimal(poc_idx) * bin_sz + lo + Decimal(poc_idx + 1) * bin_sz) / Decimal(2)
        vah_o[i] = lo + Decimal(ui + 1) * bin_sz
        val_o[i] = lo + Decimal(li) * bin_sz
    return [poc_o, vah_o, val_o]


def ind_candle_pattern(inp, row_id):
    o_d, h_d, l_d, c_d, v_d = inp["open"], inp["high"], inp["low"], inp["close"], inp["volume"]
    n = len(c_d)
    out = [None] * n
    # Pattern configs matching CandlePatternFlagTable + CoreCandlePatternParameter.CreateFor
    cfg = {
        "candle_advance_block": (3, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_bearish_abandoned_baby": (3, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.25")),
        "candle_bearish_gap_three_methods": (3, "T4", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
        "candle_bearish_harami": (2, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_bearish_kicking": (2, "T0", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.30")),
        "candle_bearish_marubozu": (1, "T0", Decimal("1.5"), Decimal("0.25"), True, Decimal("1.20")),
        "candle_bearish_side_by_side_white_lines": (3, "T4", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
        "candle_bearish_tasuki_gap": (3, "T4", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
        "candle_bearish_three_line_strike": (4, "T4", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
        "candle_bullish_abandoned_baby": (3, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.25")),
        "candle_bullish_breakaway": (5, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_bullish_gap_three_methods": (3, "T3", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
        "candle_bullish_harami": (2, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_bullish_kicking": (2, "T0", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.30")),
        "candle_bullish_marubozu": (1, "T0", Decimal("1.5"), Decimal("0.25"), True, Decimal("1.20")),
        "candle_bullish_side_by_side_white_lines": (3, "T3", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
        "candle_bullish_tasuki_gap": (3, "T3", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
        "candle_bullish_three_line_strike": (4, "T3", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
        "candle_concealing_baby_swallow": (4, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_cross_doji": (1, "T5", Decimal("1.5"), Decimal("0.20"), False, Decimal("1.20")),
        "candle_dark_cloud_cover": (2, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.15")),
        "candle_deliberation": (3, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_dragonfly_doji": (1, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_evening_star": (3, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_gravestone_doji": (1, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_hammer": (1, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.15")),
        "candle_hanging_man": (1, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_homing_pigeon": (2, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_identical_three_crows": (3, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_inverted_hammer": (1, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_ladder_bottom": (5, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_mat_hold": (5, "T3", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
        "candle_morning_star": (3, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_piercing_line": (2, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.15")),
        "candle_shooting_star": (1, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_stick_sandwich": (3, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_three_black_crows": (3, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_three_white_soldiers": (3, "T6", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_bearish_breakaway": (5, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.20")),
        "candle_bearish_engulfing": (2, "T2", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.10")),
        "candle_bullish_engulfing": (2, "T1", Decimal("1.5"), Decimal("0.25"), False, Decimal("1.10")),
        "candle_falling_three_methods": (5, "T4", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
        "candle_rising_three_methods": (5, "T3", Decimal("1.0"), Decimal("0.40"), False, Decimal("1.20")),
    }
    length, tz, pt_mult, zone_th, req_vol, vol_mult = cfg[row_id]
    zone_bars = 60 if row_id == "candle_three_white_soldiers" else 20
    min_bars = length + max(20, zone_bars)
    if n < min_bars:
        return [out]
    valid = [o_d[i] > ZERO and h_d[i] > ZERO and l_d[i] > ZERO and c_d[i] > ZERO and v_d[i] >= ZERO and h_d[i] >= max(o_d[i], c_d[i]) and l_d[i] <= min(o_d[i], c_d[i]) and h_d[i] >= l_d[i] for i in range(n)]
    inv_pref = [0] * (n + 1)
    for i in range(n):
        inv_pref[i + 1] = inv_pref[i] + (0 if valid[i] else 1)

    def all_valid(a, b):
        return a >= 0 and b < n and a <= b and inv_pref[b + 1] - inv_pref[a] == 0

    ema10 = seeded_ema(c_d, 10)
    ema20 = seeded_ema(c_d, 20)

    def body(i):
        return abs(c_d[i] - o_d[i])

    def rng(i):
        return h_d[i] - l_d[i]

    def ushad(i):
        return h_d[i] - max(o_d[i], c_d[i])

    def lshad(i):
        return min(o_d[i], c_d[i]) - l_d[i]

    def bull(i):
        return c_d[i] > o_d[i]

    def bear(i):
        return c_d[i] < o_d[i]

    def rb_hi(i):
        return max(o_d[i], c_d[i])

    def rb_lo(i):
        return min(o_d[i], c_d[i])

    def is_large(i, avg_b, atr):
        r = rng(i)
        if r <= ZERO:
            return False
        b = body(i)
        return b >= max(Decimal("1.50") * avg_b, Decimal("0.60") * atr) and b / r >= Decimal("0.60")

    def is_small(i, avg_b, atr):
        r = rng(i)
        if r <= ZERO:
            return False
        b = body(i)
        return b <= Decimal("0.80") * avg_b and b / r <= Decimal("0.50")

    def is_marubozu(i, avg_b, atr):
        r = rng(i)
        if r <= ZERO:
            return False
        b = body(i)
        mb = max(Decimal("1.50") * avg_b, Decimal("0.80") * atr)
        mw = Decimal("0.05") * r
        return b >= mb and b / r >= Decimal("0.90") and ushad(i) <= mw and lshad(i) <= mw

    def pos(price, end_i, bars=20):
        st = end_i - bars + 1
        if not all_valid(st, end_i):
            return None
        hh = max(h_d[k] for k in range(st, end_i + 1))
        ll = min(l_d[k] for k in range(st, end_i + 1))
        if hh <= ll:
            return None
        return max(ZERO, min(ONE, (price - ll) / (hh - ll)))

    for t in range(min_bars - 1, n):
        s = t - length + 1
        e = s - 1
        if not all_valid(s, t) or e < 14 or not all_valid(e - 14, e):
            out[t] = ZERO
            continue
        sb, st_r = ZERO, ZERO
        for k in range(e - 13, e + 1):
            sb += body(k)
            tr = max(h_d[k] - l_d[k], abs(h_d[k] - c_d[k - 1]), abs(l_d[k] - c_d[k - 1]))
            st_r += tr
        avg_b = sb / Decimal(14)
        atr = st_r / Decimal(14)
        if not (avg_b > ZERO or atr > ZERO):
            out[t] = ZERO
            continue
        # Trend & zone
        tz_ok = True
        if tz in ("T1", "T2"):
            if e < 12 or not all_valid(e - 10, e) or not all_valid(e - 12, e):
                tz_ok = False
            else:
                e_cur, e_bef = ema10[e], ema10[e - 3]
                if e_cur is None or e_bef is None:
                    tz_ok = False
                else:
                    chg = c_d[e] - c_d[e - 10]
                    req = pt_mult * atr
                    tr_dir = 1 if (chg >= req and c_d[e] > e_cur and e_cur > e_bef) else (-1 if (-chg >= req and c_d[e] < e_cur and e_cur < e_bef) else 0)
                    want_d = -1 if tz == "T1" else 1
                    if tr_dir != want_d:
                        tz_ok = False
                    else:
                        ext = min(l_d[k] for k in range(s, t + 1)) if tz == "T1" else max(h_d[k] for k in range(s, t + 1))
                        pv = pos(ext, t)
                        if pv is None or (tz == "T1" and pv > zone_th) or (tz == "T2" and pv < ONE - zone_th):
                            tz_ok = False
        elif tz == "T3":
            if e < 19 or not all_valid(e - 10, e) or not all_valid(e - 19, e):
                tz_ok = False
            else:
                e10, e20 = ema10[e], ema20[e]
                if e10 is None or e20 is None:
                    tz_ok = False
                else:
                    chg = c_d[e] - c_d[e - 10]
                    if chg < pt_mult * atr or c_d[e] < e20 or (c_d[e] <= e10 and e10 <= e20):
                        tz_ok = False
                    else:
                        pv = pos(c_d[s], s)
                        if pv is None or pv < ONE - zone_th:
                            tz_ok = False
        elif tz == "T4":
            if e < 19 or not all_valid(e - 10, e) or not all_valid(e - 19, e):
                tz_ok = False
            else:
                e10, e20 = ema10[e], ema20[e]
                if e10 is None or e20 is None:
                    tz_ok = False
                else:
                    chg = c_d[e - 10] - c_d[e]
                    if chg < pt_mult * atr or c_d[e] > e20 or (c_d[e] >= e10 and e10 >= e20):
                        tz_ok = False
                    else:
                        pv = pos(c_d[s], s)
                        if pv is None or pv > zone_th:
                            tz_ok = False
        elif tz == "T5":
            if e < 10 or not all_valid(e - 10, e):
                tz_ok = False
            else:
                if abs(c_d[e] - c_d[e - 10]) < pt_mult * atr:
                    tz_ok = False
                else:
                    ph, pl = pos(h_d[t], t), pos(l_d[t], t)
                    in_hi = ph is not None and ph >= ONE - zone_th
                    in_lo = pl is not None and pl <= zone_th
                    if not in_hi and not in_lo:
                        tz_ok = False
        elif tz == "T6":
            trend_ok = False
            if e >= 12 and all_valid(e - 10, e) and all_valid(e - 12, e):
                e_cur, e_bef = ema10[e], ema10[e - 3]
                if e_cur is not None and e_bef is not None:
                    chg = c_d[e] - c_d[e - 10]
                    req = pt_mult * atr
                    if -chg >= req and c_d[e] < e_cur and e_cur < e_bef:
                        trend_ok = True
            ext = min(l_d[k] for k in range(s, t + 1))
            pv = pos(ext, t, zone_bars)
            zone_ok = pv is not None and pv <= zone_th
            tz_ok = trend_ok or zone_ok
        if not tz_ok:
            out[t] = ZERO
            continue
        # Volume check (BearishMarubozu)
        if req_vol:
            if not all_valid(e - 19, e):
                out[t] = ZERO
                continue
            avg_v = sum((v_d[k] for k in range(e - 19, e + 1)), ZERO) / Decimal(20)
            if avg_v > ZERO and not (v_d[t] > ZERO and v_d[t] >= vol_mult * avg_v):
                out[t] = ZERO
                continue
        # Shape check
        m = False
        if row_id == "candle_bearish_marubozu":
            m = bear(t) and is_marubozu(t, avg_b, atr)
        elif row_id == "candle_bearish_harami":
            c1, c2 = s, t
            m = bull(c1) and is_large(c1, avg_b, atr) and bear(c2) and is_small(c2, avg_b, atr) and body(c2) <= Decimal("0.50") * body(c1) and o_d[c1] < c_d[c2] and o_d[c2] < c_d[c1]
        elif row_id == "candle_bearish_kicking":
            c1, c2 = s, t
            min_gap = max(Decimal("0.20") * avg_b, Decimal("0.50") * atr)
            m = bull(c1) and is_marubozu(c1, avg_b, atr) and bear(c2) and is_marubozu(c2, avg_b, atr) and (l_d[c1] - h_d[c2] >= min_gap)
        elif row_id == "candle_advance_block":
            c1, c2, c3 = s, s + 1, t
            b1, b2, b3 = body(c1), body(c2), body(c3)
            u1, u2, u3 = ushad(c1), ushad(c2), ushad(c3)
            m = rng(c1) > ZERO and rng(c2) > ZERO and rng(c3) > ZERO and bull(c1) and bull(c2) and bull(c3) and c_d[c1] < c_d[c2] < c_d[c3] and h_d[c1] < h_d[c2] < h_d[c3] and o_d[c1] <= o_d[c2] <= c_d[c1] and o_d[c2] <= o_d[c3] <= c_d[c2] and b1 >= Decimal("0.50") * avg_b and b1 > b2 > b3 and b3 <= Decimal("0.85") * b1 and (u2 >= Decimal("0.50") * b2 or u3 >= Decimal("0.50") * b3) and u3 > u1
        elif row_id in ("candle_bearish_abandoned_baby", "candle_bullish_abandoned_baby"):
            c1, c2, c3 = s, s + 1, t
            doji2 = rng(c2) >= ZERO and (rng(c2) == ZERO or body(c2) <= Decimal("0.05") * rng(c2))
            mid1 = (o_d[c1] + c_d[c1]) / Decimal(2)
            if doji2:
                if row_id == "candle_bullish_abandoned_baby":
                    m = bear(c1) and is_large(c1, avg_b, atr) and bull(c3) and is_large(c3, avg_b, atr) and h_d[c2] < l_d[c1] and l_d[c3] > h_d[c2] and c_d[c3] > mid1
                else:
                    m = bull(c1) and is_large(c1, avg_b, atr) and bear(c3) and is_large(c3, avg_b, atr) and l_d[c2] > h_d[c1] and h_d[c3] < l_d[c2] and c_d[c3] < mid1
        elif row_id == "candle_bearish_side_by_side_white_lines":
            c1, c2, c3 = s, s + 1, t
            if rng(c1) > ZERO and rng(c2) > ZERO and rng(c3) > ZERO and body(c1) >= Decimal("0.80") * avg_b and bull(c2) and bull(c3):
                b2, b3 = body(c2), body(c3)
                sim = abs(o_d[c3] - o_d[c2]) <= Decimal("0.30") * max(avg_b, b2) and abs(b3 - b2) <= Decimal("0.30") * b2
                m = sim and bear(c1) and rb_hi(c2) < rb_lo(c1) - Decimal("0.10") * avg_b and c_d[c2] < c_d[c1] and c_d[c3] < c_d[c1]
        elif row_id in ("candle_bearish_tasuki_gap", "candle_bearish_gap_three_methods"):
            c1, c2, c3 = s, s + 1, t
            gf = row_id == "candle_bearish_gap_three_methods"
            if rng(c1) > ZERO and rng(c2) > ZERO and rng(c3) > ZERO and body(c1) >= Decimal("0.80") * avg_b:
                f2 = bear(c1) and bear(c2) and o_d[c2] < c_d[c1] - Decimal("0.10") * avg_b
                if f2 and bull(c3) and o_d[c3] >= c_d[c2] - Decimal("0.20") * avg_b and o_d[c3] <= o_d[c2]:
                    m = (c_d[c1] <= c_d[c3] <= o_d[c1]) if gf else (o_d[c2] < c_d[c3] < c_d[c1])
        elif row_id == "candle_bearish_three_line_strike":
            c1, c2, c3, c4 = s, s + 1, s + 2, t
            mb = Decimal("0.50") * avg_b
            if all(rng(k) > ZERO and bear(k) and body(k) >= mb for k in (c1, c2, c3)) and rng(c4) > ZERO:
                slk = Decimal("0.10") * avg_b
                b4 = body(c4)
                m = c_d[c1] > c_d[c2] > c_d[c3] and c_d[c1] <= o_d[c2] <= o_d[c1] and c_d[c2] <= o_d[c3] <= o_d[c2] and bull(c4) and o_d[c4] <= c_d[c3] + slk and c_d[c4] > o_d[c1] and b4 >= o_d[c1] - c_d[c3] and b4 >= Decimal("1.50") * avg_b
        elif row_id == "candle_bullish_breakaway":
            c1, c2, c3, c4, c5 = s, s + 1, s + 2, s + 3, t
            if rng(c2) > ZERO and rng(c5) > ZERO:
                c5_s = body(c5) >= Decimal("1.20") * avg_b or is_large(c5, avg_b, atr)
                if c5_s and is_small(c3, avg_b, atr) and is_small(c4, avg_b, atr):
                    gap_ok = o_d[c2] < c_d[c1] - Decimal("0.10") * avg_b
                    mid_ok = max(c_d[c3], c_d[c4]) < o_d[c2] and not (l_d[c4] > l_d[c3] and c_d[c4] > c_d[c2])
                    brk_t = max(rb_hi(c2), rb_hi(c3), rb_hi(c4))
                    m = bear(c1) and is_large(c1, avg_b, atr) and bear(c2) and gap_ok and mid_ok and bull(c5) and c_d[c5] > brk_t and o_d[c2] < c_d[c5] < c_d[c1]
        elif row_id == "candle_bullish_marubozu":
            m = bull(t) and is_marubozu(t, avg_b, atr)
        elif row_id == "candle_bullish_harami":
            c1, c2 = s, t
            m = bear(c1) and is_large(c1, avg_b, atr) and bull(c2) and is_small(c2, avg_b, atr) and body(c2) <= Decimal("0.50") * body(c1) and c_d[c1] < o_d[c2] and c_d[c2] < o_d[c1]
        elif row_id == "candle_bullish_kicking":
            c1, c2 = s, t
            min_gap = max(Decimal("0.20") * avg_b, Decimal("0.50") * atr)
            m = bear(c1) and is_marubozu(c1, avg_b, atr) and bull(c2) and is_marubozu(c2, avg_b, atr) and (l_d[c2] - h_d[c1] >= min_gap)
        elif row_id == "candle_bullish_side_by_side_white_lines":
            c1, c2, c3 = s, s + 1, t
            if rng(c1) > ZERO and rng(c2) > ZERO and rng(c3) > ZERO and body(c1) >= Decimal("0.80") * avg_b and bull(c2) and bull(c3):
                b2, b3 = body(c2), body(c3)
                sim = abs(o_d[c3] - o_d[c2]) <= Decimal("0.30") * max(avg_b, b2) and abs(b3 - b2) <= Decimal("0.30") * b2
                m = sim and bull(c1) and o_d[c2] > c_d[c1] + Decimal("0.10") * avg_b and o_d[c3] > c_d[c1]
        elif row_id in ("candle_bullish_tasuki_gap", "candle_bullish_gap_three_methods"):
            c1, c2, c3 = s, s + 1, t
            gf = row_id == "candle_bullish_gap_three_methods"
            if rng(c1) > ZERO and rng(c2) > ZERO and rng(c3) > ZERO and body(c1) >= Decimal("0.80") * avg_b:
                f2 = bull(c1) and bull(c2) and o_d[c2] > c_d[c1] + Decimal("0.10") * avg_b
                if f2 and bear(c3) and o_d[c3] >= o_d[c2] and o_d[c3] <= c_d[c2] + Decimal("0.20") * avg_b:
                    m = (o_d[c1] <= c_d[c3] <= c_d[c1]) if gf else (c_d[c1] < c_d[c3] < o_d[c2])
        elif row_id == "candle_bullish_three_line_strike":
            c1, c2, c3, c4 = s, s + 1, s + 2, t
            mb = Decimal("0.50") * avg_b
            if all(rng(k) > ZERO and bull(k) and body(k) >= mb for k in (c1, c2, c3)) and rng(c4) > ZERO:
                slk = Decimal("0.10") * avg_b
                b4 = body(c4)
                m = c_d[c1] < c_d[c2] < c_d[c3] and o_d[c1] <= o_d[c2] <= c_d[c1] and o_d[c2] <= o_d[c3] <= c_d[c2] and bear(c4) and o_d[c4] >= c_d[c3] - slk and c_d[c4] < o_d[c1] and b4 >= c_d[c3] - o_d[c1] and b4 >= Decimal("1.50") * avg_b
        elif row_id == "candle_concealing_baby_swallow":
            c1, c2, c3, c4 = s, s + 1, s + 2, t
            if bear(c1) and is_marubozu(c1, avg_b, atr) and bear(c2) and is_marubozu(c2, avg_b, atr) and o_d[c2] <= o_d[c1] and c_d[c2] < c_d[c1]:
                r3, b3, r4 = rng(c3), body(c3), rng(c4)
                if r3 > ZERO and r4 > ZERO and bear(c3) and b3 >= Decimal("0.20") * avg_b and o_d[c3] < c_d[c2] and lshad(c3) <= Decimal("0.10") * r3 and ushad(c3) >= Decimal("0.80") * b3 and h_d[c3] > c_d[c2]:
                    m = bear(c4) and body(c4) >= Decimal("0.50") * avg_b and o_d[c4] > h_d[c3] and c_d[c4] < l_d[c3]
        elif row_id == "candle_cross_doji":
            r = rng(t)
            m = r >= Decimal("0.50") * atr and body(t) <= Decimal("0.05") * r and ushad(t) > Decimal("0.15") * r and lshad(t) > Decimal("0.15") * r
        elif row_id == "candle_dark_cloud_cover":
            c1, c2 = s, t
            mid1 = (o_d[c1] + c_d[c1]) / Decimal(2)
            m = rng(c2) > ZERO and bull(c1) and is_large(c1, avg_b, atr) and bear(c2) and o_d[c2] > h_d[c1] and c_d[c2] > o_d[c1] and c_d[c2] < mid1
        elif row_id == "candle_deliberation":
            c1, c2, c3 = s, s + 1, t
            if rng(c1) > ZERO and rng(c2) > ZERO and rng(c3) > ZERO:
                mb12 = Decimal("0.70") * avg_b
                b1, b2, b3, r3 = body(c1), body(c2), body(c3), rng(c3)
                if bull(c1) and bull(c2) and b1 >= mb12 and b2 >= mb12 and c_d[c2] > c_d[c1] and o_d[c1] <= o_d[c2] <= c_d[c1]:
                    m = (c_d[c3] >= o_d[c3] or b3 <= Decimal("0.05") * r3) and b3 <= min(Decimal("0.40") * b2, Decimal("0.80") * avg_b) and o_d[c3] >= c_d[c2] - Decimal("0.15") * avg_b
        elif row_id in ("candle_dragonfly_doji", "candle_gravestone_doji"):
            r = rng(t)
            ll = row_id == "candle_dragonfly_doji"
            ls, ss = (lshad(t), ushad(t)) if ll else (ushad(t), lshad(t))
            m = r >= Decimal("0.80") * atr and body(t) <= Decimal("0.05") * r and ss <= Decimal("0.05") * r and ls >= Decimal("0.70") * r
        elif row_id in ("candle_evening_star", "candle_morning_star"):
            c1, c2, c3 = s, s + 1, t
            r2, b2, r3, b3 = rng(c2), body(c2), rng(c3), body(c3)
            c2_ok = b2 <= Decimal("0.80") * avg_b and (r2 == ZERO or b2 <= Decimal("0.50") * r2)
            c3_ok = r3 > ZERO and b3 >= Decimal("1.20") * avg_b and b3 / r3 >= Decimal("0.60")
            if c2_ok and c3_ok:
                mid1 = (o_d[c1] + c_d[c1]) / Decimal(2)
                if row_id == "candle_morning_star":
                    m = bear(c1) and is_large(c1, avg_b, atr) and rb_hi(c2) < c_d[c1] and bull(c3) and c_d[c3] > mid1
                else:
                    m = bull(c1) and is_large(c1, avg_b, atr) and rb_lo(c2) > c_d[c1] and bear(c3) and c_d[c3] < mid1
        elif row_id in ("candle_hammer", "candle_hanging_man", "candle_inverted_hammer", "candle_shooting_star"):
            r, b = rng(t), body(t)
            if r >= Decimal("0.80") * atr and Decimal("0.05") * r < b <= min(Decimal("0.40") * r, Decimal("0.80") * avg_b):
                ll = row_id in ("candle_hammer", "candle_hanging_man")
                ps, os = (lshad(t), ushad(t)) if ll else (ushad(t), lshad(t))
                m = ps >= Decimal("2.0") * b and os <= min(Decimal("0.10") * r, Decimal("0.50") * b)
        elif row_id == "candle_piercing_line":
            c1, c2 = s, t
            mid1 = (o_d[c1] + c_d[c1]) / Decimal(2)
            m = rng(c2) > ZERO and bear(c1) and is_large(c1, avg_b, atr) and bull(c2) and o_d[c2] < l_d[c1] and mid1 < c_d[c2] < o_d[c1]
        elif row_id == "candle_stick_sandwich":
            c1, c2, c3 = s, s + 1, t
            if rng(c1) > ZERO and rng(c2) > ZERO and rng(c3) > ZERO:
                tol = max(Decimal("0.05") * avg_b, Decimal("0.002") * c_d[c1])
                m = bear(c1) and body(c1) >= Decimal("0.50") * avg_b and bull(c2) and o_d[c2] > c_d[c1] and c_d[c2] > c_d[c1] and bear(c3) and o_d[c3] >= c_d[c2] - Decimal("0.10") * avg_b and c_d[c3] <= o_d[c2] and abs(c_d[c3] - c_d[c1]) <= tol
        elif row_id in ("candle_three_white_soldiers", "candle_three_black_crows"):
            c1, c2, c3 = s, s + 1, t
            is_bull_s = row_id == "candle_three_white_soldiers"
            mb = Decimal("0.70") * avg_b
            bars_ok = True
            for k in (c1, c2, c3):
                rk, bk = rng(k), body(k)
                sh_k = ushad(k) if is_bull_s else lshad(k)
                if rk <= ZERO or bk < mb or bk / rk < Decimal("0.55") or (not bull(k) if is_bull_s else not bear(k)) or sh_k > Decimal("0.30") * bk:
                    bars_ok = False
                    break
            if bars_ok:
                if is_bull_s:
                    m = c_d[c1] < c_d[c2] < c_d[c3] and h_d[c1] < h_d[c2] < h_d[c3] and o_d[c1] <= o_d[c2] <= c_d[c1] and o_d[c2] <= o_d[c3] <= c_d[c2]
                else:
                    m = c_d[c1] > c_d[c2] > c_d[c3] and l_d[c1] > l_d[c2] > l_d[c3] and c_d[c1] <= o_d[c2] <= o_d[c1] and c_d[c2] <= o_d[c3] <= o_d[c2]
        elif row_id == "candle_bearish_breakaway":
            c1, c2, c3, c4, c5 = s, s + 1, s + 2, s + 3, t
            if rng(c2) > ZERO and rng(c5) > ZERO:
                c5_s = body(c5) >= Decimal("1.20") * avg_b or is_large(c5, avg_b, atr)
                if c5_s and is_small(c3, avg_b, atr) and is_small(c4, avg_b, atr):
                    gap_ok = o_d[c2] > c_d[c1] + Decimal("0.10") * avg_b
                    mid_ok = min(c_d[c3], c_d[c4]) > o_d[c2] and not (h_d[c4] < h_d[c3] and c_d[c4] < c_d[c2])
                    brk_t = min(rb_lo(c2), rb_lo(c3), rb_lo(c4))
                    m = bull(c1) and is_large(c1, avg_b, atr) and bull(c2) and gap_ok and mid_ok and bear(c5) and c_d[c5] < brk_t and c_d[c1] < c_d[c5] < o_d[c2]
        elif row_id in ("candle_bullish_engulfing", "candle_bearish_engulfing"):
            c1, c2 = s, t
            if rng(c1) > ZERO and rng(c2) > ZERO:
                b1, b2 = body(c1), body(c2)
                if b1 >= Decimal("0.30") * avg_b and b2 >= avg_b and b2 > b1:
                    if row_id == "candle_bullish_engulfing":
                        m = bear(c1) and bull(c2) and o_d[c2] <= c_d[c1] and o_d[c1] <= c_d[c2]
                    else:
                        m = bull(c1) and bear(c2) and c_d[c2] <= o_d[c1] and c_d[c1] <= o_d[c2]
        elif row_id in ("candle_rising_three_methods", "candle_falling_three_methods"):
            c1, c2, c3, c4, c5 = s, s + 1, s + 2, s + 3, t
            is_bull_tm = row_id == "candle_rising_three_methods"
            c1_ok = (bull(c1) if is_bull_tm else bear(c1)) and is_large(c1, avg_b, atr)
            if c1_ok and is_small(c2, avg_b, atr) and is_small(c3, avg_b, atr) and is_small(c4, avg_b, atr):
                counter = 0
                mid_ok = True
                for mid_i in (c2, c3, c4):
                    if h_d[mid_i] > h_d[c1] or l_d[mid_i] < l_d[c1]:
                        mid_ok = False
                        break
                    if is_bull_tm:
                        if rb_lo(mid_i) < o_d[c1]:
                            mid_ok = False
                            break
                        if bear(mid_i):
                            counter += 1
                    else:
                        if rb_hi(mid_i) > o_d[c1]:
                            mid_ok = False
                            break
                        if bull(mid_i):
                            counter += 1
                if mid_ok and (counter >= 2 or (c_d[c4] < c_d[c2] if is_bull_tm else c_d[c4] > c_d[c2])) and rng(c5) > ZERO:
                    c5_s = body(c5) >= avg_b or is_large(c5, avg_b, atr)
                    if c5_s:
                        m = (bull(c5) and o_d[c5] >= c_d[c4] and c_d[c5] > h_d[c1]) if is_bull_tm else (bear(c5) and o_d[c5] <= c_d[c4] and c_d[c5] < l_d[c1])
        elif row_id == "candle_homing_pigeon":
            c1, c2 = s, t
            m = bear(c1) and is_large(c1, avg_b, atr) and bear(c2) and is_small(c2, avg_b, atr) and c_d[c1] < c_d[c2] < o_d[c2] < o_d[c1]
        elif row_id == "candle_identical_three_crows":
            c1, c2, c3 = s, s + 1, t
            if rng(c1) > ZERO and rng(c2) > ZERO and rng(c3) > ZERO and bear(c1) and bear(c2) and bear(c3):
                b1, b2, b3 = body(c1), body(c2), body(c3)
                mb = Decimal("0.50") * avg_b
                if b1 >= mb and b2 >= mb and b3 >= mb and c_d[c1] > c_d[c2] > c_d[c3]:
                    t12 = max(Decimal("0.05") * avg_b, Decimal("0.002") * c_d[c1])
                    t23 = max(Decimal("0.05") * avg_b, Decimal("0.002") * c_d[c2])
                    m = abs(o_d[c2] - c_d[c1]) <= t12 and abs(o_d[c3] - c_d[c2]) <= t23 and lshad(c1) <= Decimal("0.15") * b1 and lshad(c2) <= Decimal("0.15") * b2 and lshad(c3) <= Decimal("0.15") * b3
        elif row_id == "candle_ladder_bottom":
            c1, c2, c3, c4, c5 = s, s + 1, s + 2, s + 3, t
            mb = Decimal("0.50") * avg_b
            if all(rng(k) > ZERO and bear(k) and body(k) >= mb for k in (c1, c2, c3)) and rng(c4) > ZERO and rng(c5) > ZERO:
                sd = c_d[c1] > c_d[c2] > c_d[c3] and l_d[c1] > l_d[c2] > l_d[c3] and c_d[c1] <= o_d[c2] <= o_d[c1] and c_d[c2] <= o_d[c3] <= o_d[c2]
                b4 = body(c4)
                c4w = (o_d[c4] <= o_d[c3] or c_d[c4] <= o_d[c3]) and (b4 == ZERO or ushad(c4) >= b4 or lshad(c4) >= b4)
                m = sd and c4w and bull(c5) and o_d[c5] > rb_hi(c4) and c_d[c5] > h_d[c4] and body(c5) >= avg_b
        elif row_id == "candle_mat_hold":
            c1, c2, c3, c4, c5 = s, s + 1, s + 2, s + 3, t
            mid1 = (o_d[c1] + c_d[c1]) / Decimal(2)
            if bull(c1) and is_large(c1, avg_b, atr) and is_small(c2, avg_b, atr) and o_d[c2] > c_d[c1] + Decimal("0.10") * avg_b and is_small(c3, avg_b, atr) and is_small(c4, avg_b, atr):
                if (bear(c2) or bear(c3) or bear(c4)) and min(l_d[c2], l_d[c3], l_d[c4]) >= o_d[c1] and min(c_d[c2], c_d[c3], c_d[c4]) > mid1:
                    mh = max(h_d[c1], h_d[c2], h_d[c3], h_d[c4])
                    c5s = body(c5) >= avg_b or is_large(c5, avg_b, atr)
                    m = rng(c5) > ZERO and bull(c5) and c5s and o_d[c5] >= c_d[c4] and c_d[c5] > mh
        out[t] = ONE if m else ZERO
    return [out]


def ind_granville_signal(inp, ma_period, slope_period, is_buy):
    o_d, h_d, l_d, c_d = inp["open"], inp["high"], inp["low"], inp["close"]
    n = len(c_d)
    min_bars = ma_period + slope_period + 1
    main_s, code_s, r1_s, r2_s, r3_s, r4_s = ([None] * n for _ in range(6))
    if n < min_bars:
        return [main_s, code_s, r1_s, r2_s, r3_s, r4_s]
    sma = sma_of(c_d, ma_period)
    dev_th = Decimal("10.0")
    bounce_tol = Decimal("0.5")
    flat_th = Decimal("0.05")
    sign = 1 if is_buy else -1
    for t in range(min_bars - 1, n):
        sma_t = sma[t]
        sma_prev = sma[t - 1]
        sma_sb = sma[t - slope_period]
        if sma_t is None or sma_prev is None or sma_sb is None or sma_t <= ZERO or sma_prev <= ZERO:
            main_s[t] = ZERO
            code_s[t] = ZERO
            r1_s[t] = ZERO
            r2_s[t] = ZERO
            r3_s[t] = ZERO
            r4_s[t] = ZERO
            continue
        slope = sma_t - sma_sb
        slope_pct = abs(slope) / sma_t * HUNDRED
        rising = slope > ZERO and slope_pct > flat_th
        falling = slope < ZERO and slope_pct > flat_th
        flat = not rising and not falling
        close_t, prev_c, high_t, low_t = c_d[t], c_d[t - 1], h_d[t], l_d[t]
        dev = (close_t - sma_t) / sma_t * HUNDRED
        crossed_above = prev_c <= sma_prev and close_t > sma_t
        crossed_below = prev_c >= sma_prev and close_t < sma_t
        if is_buy:
            b1 = (flat or rising) and crossed_above
            b2 = rising and crossed_below
            prox_low = abs(low_t - sma_t) / sma_t * HUNDRED
            b3 = rising and prev_c > sma_prev and close_t > sma_t and prox_low <= bounce_tol and close_t > low_t
            b4 = falling and dev < -dev_th
        else:
            b1 = (flat or falling) and crossed_below
            b2 = falling and crossed_above
            prox_high = abs(high_t - sma_t) / sma_t * HUNDRED
            b3 = falling and prev_c < sma_prev and close_t < sma_t and prox_high <= bounce_tol and close_t < high_t
            b4 = rising and dev > dev_th
        rc = (4 * sign) if b4 else ((1 * sign) if b1 else ((2 * sign) if b2 else ((3 * sign) if b3 else 0)))
        main_s[t] = ONE if (b1 or b2 or b3 or b4) else ZERO
        code_s[t] = Decimal(rc)
        r1_s[t] = ONE if b1 else ZERO
        r2_s[t] = ONE if b2 else ZERO
        r3_s[t] = ONE if b3 else ZERO
        r4_s[t] = ONE if b4 else ZERO
    return [main_s, code_s, r1_s, r2_s, r3_s, r4_s]


def _causal_zigzag(h_d, l_d, c_d, pct_thresh, min_atr_mult):
    n = len(c_d)
    atr_cache = [None] * n
    for end in range(14, n):
        st = ZERO
        for k in range(end - 13, end + 1):
            st += max(h_d[k] - l_d[k], abs(h_d[k] - c_d[k - 1]), abs(l_d[k] - c_d[k - 1]))
        atr_cache[end] = st / Decimal(14)
    thresh = pct_thresh / HUNDRED
    pivots = []
    if n == 0:
        return pivots, atr_cache
    last_hi, last_lo = h_d[0], l_d[0]
    hi_idx, lo_idx = 0, 0
    direction = 0

    def amp_ok(bar, amp):
        if min_atr_mult == ZERO:
            return True
        a = atr_cache[bar - 1] if bar - 1 >= 0 else None
        return a is not None and amp >= min_atr_mult * a

    for i in range(1, n):
        hi, lo = h_d[i], l_d[i]
        if direction >= 0:
            if hi > last_hi:
                last_hi, hi_idx = hi, i
            if hi_idx < i and last_hi > ZERO and (last_hi - lo) / last_hi >= thresh and amp_ok(i, last_hi - lo):
                if direction != 0 or not pivots:
                    pivots.append((hi_idx, last_hi, True, i))
                direction = -1
                last_lo, lo_idx = lo, i
                continue
        if direction <= 0:
            if lo < last_lo:
                last_lo, lo_idx = lo, i
            if lo_idx < i and last_lo > ZERO and (hi - last_lo) / last_lo >= thresh and amp_ok(i, hi - last_lo):
                if direction != 0 or not pivots:
                    pivots.append((lo_idx, last_lo, False, i))
                direction = 1
                last_hi, hi_idx = hi, i
    return pivots, atr_cache


def ind_market_structure_shift(inp, zz_pct, min_atr_mult, want_kind):
    h_d, l_d, c_d = inp["high"], inp["low"], inp["close"]
    n = len(c_d)
    main_s, dir_s, bull_s, bear_s = ([None] * n for _ in range(4))
    pivots, atr_cache = _causal_zigzag(h_d, l_d, c_d, zz_pct, min_atr_mult)
    open_hi, open_lo = [], []
    known = 0
    prot = -1
    trend = 0
    max_pivot_age = 100
    events_by_bar = {}
    consumed_keys = set()

    def latest_known(want_hi):
        for k in range(known - 1, -1, -1):
            if pivots[k][2] == want_hi:
                return k
        return -1

    def prot_after(broken_k, side):
        best = -1
        broken_idx = pivots[broken_k][0]
        for k in range(known - 1, -1, -1):
            if pivots[k][0] <= broken_idx:
                break
            if pivots[k][2] == (side < 0):
                if best < 0 or side * (pivots[best][1] - pivots[k][1]) > ZERO:
                    best = k
        return best

    def consume(side, close_val):
        lst = open_hi if side > 0 else open_lo
        lst[:] = [idx for idx in lst if side * (close_val - pivots[idx][1]) <= ZERO]

    for t in range(n):
        while known < len(pivots) and pivots[known][3] < t:
            (open_hi if pivots[known][2] else open_lo).append(known)
            known += 1
        if trend == 0:
            for side in (1, -1):
                sw = open_hi if side > 0 else open_lo
                if not sw or side * (c_d[t] - pivots[sw[-1]][1]) <= ZERO:
                    continue
                p_idx = latest_known(side < 0)
                if p_idx < 0:
                    continue
                trend = side
                prot = p_idx
                consume(side, c_d[t])
                break
        else:
            # Try CHoCH
            side_c = -trend
            pr_p = pivots[prot]
            atr_v = atr_cache[t - 1] if t - 1 >= 0 else None
            width_ok = prot > 0 and atr_v is not None and abs(pivots[prot - 1][1] - pr_p[1]) >= Decimal("2.0") * atr_v
            if side_c * (c_d[t] - pr_p[1]) > ZERO and width_ok:
                broken = prot
                consume(side_c, c_d[t])
                trend = side_c
                nxt = prot_after(broken, side_c)
                prot = nxt if nxt >= 0 else latest_known(side_c < 0)
                key = (side_c, pr_p[0])
                if want_kind == "choch" and key not in consumed_keys:
                    consumed_keys.add(key)
                    events_by_bar.setdefault(t, []).append(side_c)
            else:
                # Try BOS
                sw = open_hi if trend > 0 else open_lo
                if sw:
                    ref_k = sw[-1]
                    ref_p = pivots[ref_k]
                    if t - ref_p[3] <= max_pivot_age and trend * (c_d[t] - ref_p[1]) > ZERO:
                        consume(trend, c_d[t])
                        nxt = prot_after(ref_k, trend)
                        if nxt >= 0:
                            prot = nxt
                        key = (trend, ref_p[0])
                        if want_kind == "bos" and key not in consumed_keys:
                            consumed_keys.add(key)
                            events_by_bar.setdefault(t, []).append(trend)
    for t in range(19, n):
        ev = events_by_bar.get(t, [])
        bull_f = 1 in ev
        bear_f = -1 in ev
        main_s[t] = ONE if (bull_f or bear_f) else ZERO
        dir_s[t] = Decimal(1 if bull_f else (-1 if bear_f else 0))
        bull_s[t] = ONE if bull_f else ZERO
        bear_s[t] = Decimal(-1) if bear_f else ZERO
    return [main_s, dir_s, bull_s, bear_s]


def ind_market_structure_trend(inp, zz_pct, min_atr_mult, min_step_pct, side):
    h_d, l_d, c_d = inp["high"], inp["low"], inp["close"]
    n = len(c_d)
    out = [None] * n
    if n < 20:
        return [out]
    pivots, atr_cache = _causal_zigzag(h_d, l_d, c_d, zz_pct, min_atr_mult)
    min_step_frac = min_step_pct / HUNDRED
    conf = 0

    def step_ok(earlier, later):
        if earlier[1] <= ZERO:
            return False
        diff = (later[1] - earlier[1]) if side > 0 else (earlier[1] - later[1])
        if diff <= ZERO or diff / earlier[1] < min_step_frac:
            return False
        a = atr_cache[later[0] - 1] if later[0] - 1 >= 0 else None
        return a is not None and diff >= Decimal("0.50") * a

    for t in range(n):
        while conf < len(pivots) and pivots[conf][3] <= t:
            conf += 1
        if t + 1 < 20:
            continue
        fired = False
        if conf >= 4:
            q0, q1, q2, q3 = pivots[conf - 4 : conf]
            if q0[2] and not q1[2] and q2[2] and not q3[2]:
                h1, l1, h2, l2 = q0, q1, q2, q3
            elif not q0[2] and q1[2] and not q2[2] and q3[2]:
                l1, h1, l2, h2 = q0, q1, q2, q3
            else:
                h1 = None
            if h1 is not None and h1[1] > ZERO and h2[1] > ZERO and l1[1] > ZERO and l2[1] > ZERO and h2[1] > l2[1]:
                span = q3[0] - q0[0]
                hi_int, lo_int = h2[0] - h1[0], l2[0] - l1[0]
                last_c = max(h2[3], l2[3])
                close_ok = (c_d[t] > l2[1]) if side > 0 else (c_d[t] < h2[1])
                if 10 <= span <= 120 and 4 <= hi_int <= 60 and 4 <= lo_int <= 60 and (t - last_c) <= 40 and close_ok:
                    fired = step_ok(h1, h2) and step_ok(l1, l2)
        out[t] = ONE if fired else ZERO
    return [out]


# -------------------------------------------------------------------------------------------------------- Wave 7B-2 & 7B-3 PatternFlags
class _PatternCtx:
    def __init__(self, inp):
        self.o = inp["open"]
        self.h = inp["high"]
        self.l = inp["low"]
        self.c = inp["close"]
        self.v = inp["volume"]
        self.n = len(self.c)
        self.valid = [
            self.o[i] > ZERO and self.h[i] > ZERO and self.l[i] > ZERO and self.c[i] > ZERO
            and self.v[i] >= ZERO
            and self.h[i] >= max(self.o[i], self.c[i])
            and self.l[i] <= min(self.o[i], self.c[i])
            and self.h[i] >= self.l[i]
            for i in range(self.n)
        ]
        self._inv_prefix = [0] * (self.n + 1)
        for i in range(self.n):
            self._inv_prefix[i + 1] = self._inv_prefix[i] + (0 if self.valid[i] else 1)
        self._atr14 = [None] * self.n
        for end in range(14, self.n):
            if self.all_valid(end - 14, end):
                st = ZERO
                for k in range(end - 13, end + 1):
                    st += max(self.h[k] - self.l[k], abs(self.h[k] - self.c[k - 1]), abs(self.l[k] - self.c[k - 1]))
                self._atr14[end] = st / Decimal(14)
        self._sma_cache = {}
        self._vol_prefix = [ZERO] * (self.n + 1)
        for i in range(self.n):
            self._vol_prefix[i + 1] = self._vol_prefix[i] + self.v[i]

    def is_valid(self, i):
        return 0 <= i < self.n and self.valid[i]

    def all_valid(self, s, e):
        if s < 0 or e >= self.n or e < s:
            return False
        return self._inv_prefix[e + 1] - self._inv_prefix[s] == 0

    def atr14(self, end):
        if end < 14 or end >= self.n:
            return None
        return self._atr14[end]

    def sma(self, period, idx):
        if idx < 0 or idx >= self.n:
            return None
        arr = self._sma_cache.get(period)
        if arr is None:
            arr = [None] * self.n
            for i in range(period - 1, self.n):
                if self.all_valid(i - period + 1, i):
                    arr[i] = sum(self.c[i - period + 1 : i + 1]) / Decimal(period)
            self._sma_cache[period] = arr
        return arr[idx]

    def pos(self, price, end, bars):
        start = end - bars + 1
        if bars <= 0 or start < 0 or not self.all_valid(start, end):
            return None
        hi = max(self.h[start : end + 1])
        lo = min(self.l[start : end + 1])
        if hi <= lo:
            return None
        v = (price - lo) / (hi - lo)
        return ZERO if v < ZERO else (ONE if v > ONE else v)

    def volume_confirmed(self, vol, avg_end, require_vol, mult, avg_bars=20):
        if not require_vol:
            return True
        if vol < ZERO or avg_bars <= 0 or avg_end - avg_bars + 1 < 0 or not self.all_valid(avg_end - avg_bars + 1, avg_end):
            return False
        avg = (self._vol_prefix[avg_end + 1] - self._vol_prefix[avg_end - avg_bars + 1]) / Decimal(avg_bars)
        if avg < ZERO:
            return False
        if avg == ZERO:
            return True
        return vol > ZERO and vol >= mult * avg

    def break_margin(self, margin_pct, atr_mult, level, bar):
        if margin_pct == ZERO:
            return ZERO
        atr = self.atr14(bar - 1)
        if atr is None:
            return None
        return max(margin_pct / HUNDRED * level, atr_mult * atr)

    def mid_term_trend(self, start_idx, ref_price, lookback, min_frac, atr_mult, confirmation, up):
        frm = start_idx - lookback
        last = start_idx - 1
        if lookback <= 0 or frm < 0 or not self.all_valid(frm, last):
            return False
        extreme = min(self.l[frm : last + 1]) if up else max(self.h[frm : last + 1])
        if extreme <= ZERO:
            return False
        move = (ref_price - extreme) if up else (extreme - ref_price)
        move_big = move / extreme >= min_frac
        if not move_big:
            atr = self.atr14(last)
            if atr is not None:
                move_big = move >= atr_mult * atr
        if not move_big:
            return False
        fast = self.sma(20, last)
        slow = self.sma(50, last)
        fast_before = self.sma(20, last - 10)
        against_slow = fast is not None and slow is not None and ((fast > slow) if up else (fast < slow))
        against_self = fast is not None and fast_before is not None and ((fast > fast_before) if up else (fast < fast_before))
        if confirmation == "slow":
            return against_slow
        if confirmation == "rising":
            return against_self
        return against_slow or against_self

    def neckline_depth_met(self, depth, ref_price, min_pct, atr_bar):
        if depth <= ZERO or ref_price <= ZERO:
            return False
        ratio = depth / ref_price
        if ratio >= min_pct / HUNDRED:
            return True
        if ratio < Decimal("0.02"):
            return False
        atr = self.atr14(atr_bar)
        return atr is not None and depth >= Decimal("2.5") * atr

    def causal_zigzag(self, pct_thresh, min_atr_mult, fractal_bars):
        pivots = []
        thresh = pct_thresh / HUNDRED
        started = False
        last_hi = ZERO
        last_lo = ZERO
        hi_idx = 0
        lo_idx = 0
        direction = 0

        def amp_ok(bar, amp):
            if min_atr_mult == ZERO:
                return True
            a = self.atr14(bar - 1)
            return a is not None and amp >= min_atr_mult * a

        for i in range(self.n):
            if not self.valid[i]:
                continue
            hi, lo = self.h[i], self.l[i]
            if not started:
                last_hi, last_lo = hi, lo
                hi_idx, lo_idx = i, i
                started = True
                continue
            if direction >= 0:
                if hi > last_hi:
                    last_hi, hi_idx = hi, i
                if hi_idx < i and last_hi > ZERO and (last_hi - lo) / last_hi >= thresh and amp_ok(i, last_hi - lo):
                    if direction != 0 or not pivots:
                        pivots.append((hi_idx, last_hi, True, max(i, hi_idx + fractal_bars)))
                    direction = -1
                    last_lo, lo_idx = lo, i
                    continue
            if direction <= 0:
                if lo < last_lo:
                    last_lo, lo_idx = lo, i
                if lo_idx < i and last_lo > ZERO and (hi - last_lo) / last_lo >= thresh and amp_ok(i, hi - last_lo):
                    if direction != 0 or not pivots:
                        pivots.append((lo_idx, last_lo, False, max(i, lo_idx + fractal_bars)))
                    direction = 1
                    last_hi, hi_idx = hi, i
        return pivots


class _PatternTimeline:
    def __init__(self, n):
        self.n = n
        self.consumed = set()
        self.events = []

    def is_consumed(self, key):
        return key in self.consumed

    def try_fire(self, key, direction, first_bar, persistence, score, conf_idx):
        if key in self.consumed:
            return None
        self.consumed.add(key)
        last_bar = min(self.n - 1, first_bar + persistence)
        eid = len(self.events)
        self.events.append([direction, first_bar, last_bar, score, conf_idx, 10**9])
        return eid

    def invalidate_from(self, eid, bar):
        if bar < self.events[eid][5]:
            self.events[eid][5] = bar

    def resolve(self, ctx, min_bars):
        bull = [None] * self.n
        bear = [None] * self.n

        def pick_better(cur, e_score, e_conf):
            if cur is None:
                return (e_score, e_conf)
            c_score, c_conf = cur
            cmp = 0
            if c_score is not None and e_score is not None:
                cmp = 1 if e_score > c_score else (-1 if e_score < c_score else 0)
            if cmp == 0:
                cmp = 1 if e_conf > c_conf else (-1 if e_conf < c_conf else 0)
            return (e_score, e_conf) if cmp > 0 else cur

        for d, fb, lb, sc, ci, inv in self.events:
            arr = bull if d > 0 else bear
            end = min(lb, inv - 1)
            for b in range(fb, end + 1):
                arr[b] = pick_better(arr[b], sc, ci)

        main_s = [None] * self.n
        dir_s = [None] * self.n
        bull_s = [None] * self.n
        bear_s = [None] * self.n
        for b in range(self.n):
            if b + 1 < min_bars:
                continue
            if not ctx.valid[b]:
                main_s[b] = dir_s[b] = bull_s[b] = bear_s[b] = ZERO
                continue
            u, d = bull[b], bear[b]
            if u is None and d is None:
                main_s[b] = dir_s[b] = bull_s[b] = bear_s[b] = ZERO
                continue
            if u is not None and d is None:
                winner_dir = 1
            elif u is None:
                winner_dir = -1
            else:
                cmp = 0
                if u[0] is not None and d[0] is not None:
                    cmp = 1 if u[0] > d[0] else (-1 if u[0] < d[0] else 0)
                if cmp == 0:
                    cmp = 1 if u[1] > d[1] else (-1 if u[1] < d[1] else 0)
                winner_dir = 1 if cmp >= 0 else -1
            main_s[b] = ONE
            dir_s[b] = Decimal(winner_dir)
            bull_s[b] = ONE if u is not None else ZERO
            bear_s[b] = Decimal(-1) if d is not None else ZERO
        return [main_s, dir_s, bull_s, bear_s]


def _fib_trapezoid(ratio, ideal_min, ideal_max, allowed_min, allowed_max):
    if ideal_min <= ratio <= ideal_max:
        return ONE
    if allowed_min < ratio < ideal_min and ideal_min > allowed_min:
        return (ratio - allowed_min) / (ideal_min - allowed_min)
    if ideal_max < ratio < allowed_max and allowed_max > ideal_max:
        return (allowed_max - ratio) / (allowed_max - ideal_max)
    return ZERO


def _dec_median_type7(vals):
    s = sorted(vals)
    k = len(s)
    m = k // 2
    if k % 2 == 1:
        return s[m]
    return (s[m - 1] + s[m]) / Decimal(2)


def _theil_sen_line(window):
    w = len(window)
    slopes = []
    for i in range(w - 1):
        for j in range(i + 1, w):
            slopes.append((window[j] - window[i]) / Decimal(j - i))
    slope = _dec_median_type7(slopes)
    intercept = _dec_median_type7([window[i] - slope * Decimal(i) for i in range(w)])
    return slope, intercept


def ind_pattern_double_top_bottom(inp, zz_pct):
    ctx = _PatternCtx(inp)
    tl = _PatternTimeline(ctx.n)
    pivots = ctx.causal_zigzag(zz_pct, Decimal("1.5"), 3)
    for k in range(2, len(pivots)):
        p1, val, p2 = pivots[k - 2], pivots[k - 1], pivots[k]
        top = p1[2]
        pr1, prv, pr2 = p1[1], val[1], p2[1]
        if pr1 <= ZERO or prv <= ZERO or pr2 <= ZERO:
            continue
        interval, leg1, leg2 = p2[0] - p1[0], val[0] - p1[0], p2[0] - val[0]
        if not (10 <= interval <= 65 and 3 <= leg1 <= 40 and 3 <= leg2 <= 40):
            continue
        atr2 = ctx.atr14(p2[0] - 1)
        if atr2 is None:
            continue
        peak_tol = max(Decimal("0.03") * max(pr1, pr2), Decimal("0.50") * atr2)
        if abs(pr1 - pr2) > peak_tol:
            continue
        depth = (min(pr1, pr2) - prv) if top else (prv - max(pr1, pr2))
        dref = min(pr1, pr2) if top else max(pr1, pr2)
        if not ctx.neckline_depth_met(depth, dref, Decimal("6.0"), val[0] - 1):
            continue
        pf_s, pf_e = p1[0] - 30, p1[0] - 1
        if not ctx.all_valid(pf_s, pf_e):
            continue
        ext = min(ctx.l[pf_s : pf_e + 1]) if top else max(ctx.h[pf_s : pf_e + 1])
        prior_w = (pr1 - ext) if top else (ext - pr1)
        if prior_w <= ZERO or depth > Decimal("0.65") * prior_w:
            continue
        hi_p, lo_p = max(pr1, pr2), min(pr1, pr2)
        if p2[0] - p1[0] >= 2:
            if not ctx.all_valid(p1[0] + 1, p2[0] - 1):
                continue
            if any((ctx.c[i] > hi_p) if top else (ctx.c[i] < lo_p) for i in range(p1[0] + 1, p2[0])):
                continue
        pos1 = ctx.pos(pr1, p1[0], 60)
        pos2 = ctx.pos(pr2, p2[0], 60)
        if pos1 is None or pos2 is None:
            continue
        if top:
            if pos1 < Decimal("0.85") or pos2 < Decimal("0.80"):
                continue
        else:
            if pos1 > Decimal("0.15") or pos2 > Decimal("0.20"):
                continue
        if not ctx.mid_term_trend(p1[0], pr1, 30, Decimal("0.10"), Decimal("3.0"), "rising", top):
            continue

        inv_lvl = max(pr1, pr2) * Decimal("1.01") if top else min(pr1, pr2) * Decimal("0.99")
        conf_at = p2[3]
        last_bar = min(ctx.n - 1, p2[0] + 25)
        for i in range(p2[0] + 1, last_bar + 1):
            if not ctx.valid[i]:
                break
            ci = ctx.c[i]
            if (ci > inv_lvl) if top else (ci < inv_lvl):
                break
            if i < conf_at:
                continue
            tot = i - p1[0]
            if tot > 90:
                break
            if tot < 12:
                continue
            margin = ctx.break_margin(Decimal("0.5"), Decimal("0.25"), prv, i)
            if margin is None or not ((ci < prv - margin) if top else (ci > prv + margin)):
                continue
            if not ctx.volume_confirmed(ctx.v[i], i - 1, True, Decimal("1.20")):
                continue
            eid = tl.try_fire((p1[0], val[0], p2[0]), -1 if top else 1, i, 5, None, conf_at)
            if eid is not None:
                for b in range(i + 1, min(ctx.n, i + 6)):
                    if ctx.valid[b] and ((ctx.c[b] > inv_lvl) if top else (ctx.c[b] < inv_lvl)):
                        tl.invalidate_from(eid, b)
                        break
            break
    return tl.resolve(ctx, 60)


def ind_pattern_head_and_shoulders(inp, zz_pct):
    ctx = _PatternCtx(inp)
    tl = _PatternTimeline(ctx.n)
    pivots = ctx.causal_zigzag(zz_pct, Decimal("1.5"), 3)

    def neck(v1, v2, idx):
        return v1[1] + (v2[1] - v1[1]) / Decimal(v2[0] - v1[0]) * Decimal(idx - v1[0])

    for k in range(4, len(pivots)):
        ls, v1, hd, v2, rs = pivots[k - 4 : k + 1]
        top = ls[2]
        side = 1 if top else -1
        pls, phd, prs = ls[1], hd[1], rs[1]
        if pls <= ZERO or prs <= ZERO or phd <= ZERO or v1[1] <= ZERO or v2[1] <= ZERO:
            continue
        lb, rb = hd[0] - ls[0], rs[0] - hd[0]
        if not (5 <= lb <= 60 and 5 <= rb <= 60):
            continue
        sym = Decimal(rb) / Decimal(lb)
        if sym < Decimal("0.40") or sym > Decimal("2.50"):
            continue
        sh_ext = max(pls, prs) if top else min(pls, prs)
        hb = side * (phd - sh_ext)
        pat_h = side * (phd - neck(v1, v2, hd[0]))
        if hb <= ZERO or pat_h <= ZERO or hb / pat_h < Decimal("0.15"):
            continue
        if side * (pls - neck(v1, v2, ls[0])) <= ZERO or side * (prs - neck(v1, v2, rs[0])) <= ZERO:
            continue
        atrrs = ctx.atr14(rs[0] - 1)
        if atrrs is None:
            continue
        sh_tol = max(Decimal("0.05") * max(pls, prs), Decimal("0.50") * atrrs)
        if abs(pls - prs) > sh_tol:
            continue
        if not ctx.neckline_depth_met(pat_h, phd, Decimal("5.0"), hd[0] - 1) or abs(v2[1] - v1[1]) / pat_h > Decimal("0.35"):
            continue
        pos_h = ctx.pos(phd, hd[0], 60)
        if pos_h is None or ((pos_h < Decimal("0.85")) if top else (pos_h > Decimal("0.15"))):
            continue
        if not ctx.mid_term_trend(ls[0], phd, 30, Decimal("0.15"), Decimal("4.0"), "slow", top):
            continue

        conf_at = rs[3]
        last_bar = min(ctx.n - 1, rs[0] + 30)
        for i in range(rs[0] + 1, last_bar + 1):
            if not ctx.valid[i]:
                break
            ci = ctx.c[i]
            if (ci > phd) if top else (ci < phd):
                break
            if i < conf_at:
                continue
            tot = i - ls[0]
            if tot > 180:
                break
            if tot < 20:
                continue
            nk = neck(v1, v2, i)
            if nk <= ZERO:
                continue
            margin = ctx.break_margin(Decimal("0.5"), Decimal("0.25"), nk, i)
            if margin is None or not ((ci < nk - margin) if top else (ci > nk + margin)):
                continue
            if not ctx.volume_confirmed(ctx.v[i], i - 1, True, Decimal("1.25")):
                continue
            eid = tl.try_fire((ls[0], v1[0], hd[0], v2[0], rs[0]), -1 if top else 1, i, 5, None, conf_at)
            if eid is not None:
                for b in range(i + 1, min(ctx.n, i + 6)):
                    if ctx.valid[b] and ((ctx.c[b] > phd) if top else (ctx.c[b] < phd)):
                        tl.invalidate_from(eid, b)
                        break
            break
    return tl.resolve(ctx, 60)


def ind_pattern_flag(inp, min_pole_move_pct):
    ctx = _PatternCtx(inp)
    tl = _PatternTimeline(ctx.n)
    min_move_frac = min_pole_move_pct / HUNDRED
    pole_cache = [{}, {}]  # idx 1=bull, 0=bear

    def get_pole(end, pole_bars, bull):
        key = (end, pole_bars)
        cache = pole_cache[1 if bull else 0]
        if key in cache:
            return cache[key]
        start = end - pole_bars + 1
        res = None
        if start >= 0 and ctx.all_valid(start, end):
            s_ext = ctx.l[start] if bull else ctx.h[start]
            e_ext = ctx.h[end] if bull else ctx.l[end]
            width = (e_ext - s_ext) if bull else (s_ext - e_ext)
            if s_ext > ZERO and width > ZERO and width / s_ext >= min_move_frac:
                directional = sum(1 for i in range(start, end + 1) if ((ctx.c[i] > ctx.o[i]) if bull else (ctx.c[i] < ctx.o[i])))
                if Decimal(directional) / Decimal(pole_bars) >= Decimal("0.60"):
                    atr_s = ctx.atr14(start - 1)
                    if atr_s is not None and width >= Decimal("3.5") * atr_s:
                        pz = ctx.pos(e_ext, end, 20)
                        if pz is not None and ((pz >= Decimal("0.90")) if bull else (pz <= Decimal("0.10"))):
                            mean_v = (ctx._vol_prefix[end + 1] - ctx._vol_prefix[start]) / Decimal(pole_bars)
                            res = (s_ext, e_ext, width, mean_v)
        cache[key] = res
        return res

    def norm_r2(vals, slope, intercept, atr):
        k = len(vals)
        mean = sum(vals) / Decimal(k)
        ss_res = ZERO
        ss_tot = ZERO
        for j, v in enumerate(vals):
            r = v - (intercept + slope * Decimal(j))
            ss_res += r * r
            d = v - mean
            ss_tot += d * d
        fl = Decimal("0.50") * atr
        denom = max(ss_tot, Decimal(k) * fl * fl)
        if denom <= ZERO:
            return ZERO
        val = ONE - ss_res / denom
        return ZERO if val < ZERO else val

    def touches(vals, slope, intercept, atr):
        cnt = 0
        prev = -10**9
        for j, v in enumerate(vals):
            rail = intercept + slope * Decimal(j)
            band = max(Decimal("0.01") * rail, Decimal("0.35") * atr)
            if abs(v - rail) <= band and j - prev >= 2:
                cnt += 1
                prev = j
        return cnt

    def rails_meet(t, end, flag_bars, width, bull):
        atr = ctx.atr14(end - 1)
        atr_b = ctx.atr14(t - 1)
        if atr is None or atr <= ZERO or atr_b is None:
            return None
        hi_w = ctx.h[end : end + flag_bars]
        lo_w = ctx.l[end : end + flag_bars]
        u_slope, u_int = _theil_sen_line(hi_w)
        l_slope, l_int = _theil_sen_line(lo_w)
        rail = (u_int + u_slope * Decimal(flag_bars)) if bull else (l_int + l_slope * Decimal(flag_bars))
        if rail <= ZERO:
            return None
        margin = max(Decimal("0.003") * rail, Decimal("0.20") * atr_b)
        ci = ctx.c[t]
        if (ci <= rail + margin) if bull else (ci >= rail - margin):
            return None
        if (u_slope / atr > Decimal("0.05")) if bull else (l_slope / atr < Decimal("-0.05")):
            return None
        if abs(u_slope - l_slope) / atr > Decimal("0.15"):
            return None
        w_sum = sum((u_int + u_slope * Decimal(j)) - (l_int + l_slope * Decimal(j)) for j in range(flag_bars))
        if w_sum / Decimal(flag_bars) > Decimal("0.35") * width:
            return None
        mean_r2 = (norm_r2(hi_w, u_slope, u_int, atr) + norm_r2(lo_w, l_slope, l_int, atr)) / Decimal(2)
        if mean_r2 < Decimal("0.70") or touches(hi_w, u_slope, u_int, atr) < 2 or touches(lo_w, l_slope, l_int, atr) < 2:
            return None
        return mean_r2

    for t in range(ctx.n):
        if not ctx.valid[t]:
            continue
        for bull in (True, False):
            if (ctx.c[t] <= ctx.o[t]) if bull else (ctx.c[t] >= ctx.o[t]):
                continue
            d_sign = 1 if bull else -1
            best = None
            run_lo = None
            run_hi = None
            for flag_bars in range(1, 26):
                end = t - flag_bars
                if end < 0 or not ctx.valid[end]:
                    break
                run_lo = ctx.l[end] if run_lo is None else min(run_lo, ctx.l[end])
                run_hi = ctx.h[end] if run_hi is None else max(run_hi, ctx.h[end])
                if flag_bars < 5:
                    continue
                for pole_bars in range(3, 16):
                    start = end - pole_bars + 1
                    tot = t - start
                    if start < 0 or tot < 8 or tot > 40 or Decimal(flag_bars) > Decimal("3.0") * Decimal(pole_bars):
                        continue
                    pole = get_pole(end, pole_bars, bull)
                    if pole is None or tl.is_consumed((d_sign, start, end)):
                        continue
                    s_ext, e_ext, width, mean_v = pole
                    if mean_v != ZERO:
                        flag_mean = (ctx._vol_prefix[t] - ctx._vol_prefix[end]) / Decimal(t - end)
                        if not (flag_mean < Decimal("0.85") * mean_v and ctx.v[t] > ZERO and ctx.v[t] >= Decimal("1.30") * flag_mean):
                            continue
                    depth = (e_ext - run_lo) if bull else (run_hi - e_ext)
                    retrace = depth / width
                    if retrace < Decimal("0.10") or retrace > Decimal("0.50"):
                        continue
                    sc = rails_meet(t, end, flag_bars, width, bull)
                    if sc is not None and (best is None or sc > best[0]):
                        best = (sc, start, end)
            if best is not None:
                tl.try_fire((d_sign, best[1], best[2]), d_sign, t, 5, best[0], t)
    return tl.resolve(ctx, 35)


def ind_elliott_wave(inp, zz_pct, min_atr_mult, is_impulse):
    ctx = _PatternCtx(inp)
    tl = _PatternTimeline(ctx.n)
    pivots = ctx.causal_zigzag(zz_pct, min_atr_mult, 0)
    tol = Decimal("0.20")

    def score_t(ratio, id_min, id_max):
        return _fib_trapezoid(ratio, id_min, id_max, max(ZERO, id_min - tol), id_max + tol)

    def origin_ok(bull, p0):
        pos = ctx.pos(p0[1], p0[0], 40)
        return pos is not None and ((pos <= Decimal("0.25")) if bull else (pos >= Decimal("0.75")))

    if is_impulse:
        for k in range(5, len(pivots)):
            p0, p1, p2, p3, p4, p5 = pivots[k - 5 : k + 1]
            bull = not p0[2]
            if any(p[1] <= ZERO for p in (p0, p1, p2, p3, p4, p5)):
                continue
            span = p5[0] - p0[0]
            ds = (p1[0] - p0[0], p2[0] - p1[0], p3[0] - p2[0], p4[0] - p3[0], p5[0] - p4[0])
            if not (15 <= span <= 200) or any(not (2 <= d <= 60) for d in ds):
                continue
            if Decimal(max(ds)) / max(Decimal("3.0"), Decimal(min(ds))) > Decimal("6.0"):
                continue
            w1, w2, w3, w4, w5 = (abs(b[1] - a[1]) for a, b in ((p0, p1), (p1, p2), (p2, p3), (p3, p4), (p4, p5)))
            if w1 <= ZERO or w3 <= ZERO:
                continue
            if (p2[1] <= p0[1]) if bull else (p2[1] >= p0[1]):
                continue
            if (w3 <= w1 and w3 <= w5) or ((p3[1] <= p1[1]) if bull else (p3[1] >= p1[1])):
                continue
            overlap = (p1[1] - p4[1]) if bull else (p4[1] - p1[1])
            if overlap / w1 > Decimal("0.05"):
                continue
            if (p5[1] <= p3[1]) if bull else (p5[1] >= p3[1]):
                continue
            if not ctx.all_valid(p0[0], p5[0]) or not origin_ok(bull, p0):
                continue
            s1 = score_t(w2 / w1, Decimal("0.382"), Decimal("0.618"))
            s2 = score_t(w3 / w1, Decimal("1.272"), Decimal("1.618"))
            s3 = score_t(w4 / w3, Decimal("0.236"), Decimal("0.500"))
            s4 = score_t(w5 / w1, Decimal("0.618"), Decimal("1.000"))
            if sum(1 for s in (s1, s2, s3, s4) if s <= ZERO) > 1:
                continue
            sc = s1 * Decimal("0.20") + s2 * Decimal("0.35") + s3 * Decimal("0.20") + s4 * Decimal("0.25")
            if sc < Decimal("0.35"):
                continue
            conf_at = p5[3]
            if conf_at < ctx.n and ctx.all_valid(p5[0], conf_at):
                tl.try_fire((p0[0], p1[0], p2[0], p3[0], p4[0], p5[0]), 1 if bull else -1, conf_at, 5, sc, conf_at)
    else:
        for k in range(3, len(pivots)):
            p0, p1, p2, p3 = pivots[k - 3 : k + 1]
            bull = not p0[2]
            if any(p[1] <= ZERO for p in (p0, p1, p2, p3)):
                continue
            span = p3[0] - p0[0]
            ds = (p1[0] - p0[0], p2[0] - p1[0], p3[0] - p2[0])
            if not (9 <= span <= 120) or any(not (2 <= d <= 50) for d in ds):
                continue
            if Decimal(max(ds)) / max(Decimal("3.0"), Decimal(min(ds))) > Decimal("6.0"):
                continue
            if (p2[1] <= p0[1]) if bull else (p2[1] >= p0[1]):
                continue
            if (p3[1] <= p1[1]) if bull else (p3[1] >= p1[1]):
                continue
            if not ctx.all_valid(p0[0], p3[0]) or not origin_ok(bull, p0):
                continue
            wa, wb, wc = abs(p1[1] - p0[1]), abs(p2[1] - p1[1]), abs(p3[1] - p2[1])
            if wa <= ZERO:
                continue
            sb = score_t(wb / wa, Decimal("0.382"), Decimal("0.786"))
            sc_r = score_t(wc / wa, Decimal("0.618"), Decimal("1.618"))
            if sb <= ZERO or sc_r <= ZERO:
                continue
            sc = sb * Decimal("0.40") + sc_r * Decimal("0.60")
            if sc < Decimal("0.35"):
                continue
            conf_at = p3[3]
            if conf_at < ctx.n and ctx.all_valid(p3[0], conf_at):
                tl.try_fire((p0[0], p1[0], p2[0], p3[0]), 1 if bull else -1, conf_at, 5, sc, conf_at)
    return tl.resolve(ctx, 40)


def ind_harmonic(inp, kind, min_leg_pct, min_leg_atr):
    ctx = _PatternCtx(inp)
    tl = _PatternTimeline(ctx.n)
    seen = set()
    min_leg_frac = min_leg_pct / HUNDRED

    specs = {
        "gartley": (
            (Decimal("0.618"), Decimal("0.618"), Decimal("0.55"), Decimal("0.68"), Decimal("0.30")),
            (Decimal("0.382"), Decimal("0.886"), Decimal("0.33"), Decimal("0.93"), Decimal("0.15")),
            (Decimal("1.272"), Decimal("1.618"), Decimal("1.15"), Decimal("1.75"), Decimal("0.15")),
            (Decimal("0.786"), Decimal("0.786"), Decimal("0.74"), Decimal("0.84"), Decimal("0.40")),
        ),
        "butterfly": (
            (Decimal("0.786"), Decimal("0.786"), Decimal("0.72"), Decimal("0.85"), Decimal("0.30")),
            (Decimal("0.382"), Decimal("0.886"), Decimal("0.33"), Decimal("0.93"), Decimal("0.15")),
            (Decimal("1.618"), Decimal("2.618"), Decimal("1.50"), Decimal("2.75"), Decimal("0.15")),
            (Decimal("1.272"), Decimal("1.618"), Decimal("1.20"), Decimal("1.68"), Decimal("0.40")),
        ),
        "bat": (
            (Decimal("0.382"), Decimal("0.500"), Decimal("0.33"), Decimal("0.55"), Decimal("0.30")),
            (Decimal("0.382"), Decimal("0.886"), Decimal("0.33"), Decimal("0.93"), Decimal("0.15")),
            (Decimal("1.618"), Decimal("2.618"), Decimal("1.50"), Decimal("2.75"), Decimal("0.15")),
            (Decimal("0.886"), Decimal("0.886"), Decimal("0.84"), Decimal("0.95"), Decimal("0.40")),
        ),
    }[kind]

    def leg_ok(s_idx, sp, ep):
        mv = abs(ep - sp)
        if mv / sp < min_leg_frac:
            return False
        if min_leg_atr == ZERO:
            return True
        atr = ctx.atr14(s_idx - 1)
        return atr is not None and mv >= min_leg_atr * atr

    def is_inv(bull, close, px, pa, xa):
        if kind == "butterfly":
            ad = (pa - close) if bull else (close - pa)
            return xa > ZERO and ad / xa > Decimal("1.75")
        return (close < px) if bull else (close > px)

    for w in (2, 3, 5, 8):
        raw = []
        last_center = ctx.n - 1 - w
        for i in range(w, last_center + 1):
            if not ctx.all_valid(i - w, i + w):
                continue
            ch, cl = ctx.h[i], ctx.l[i]
            is_hi = True
            is_lo = True
            for j in range(i - w, i):
                if ctx.h[j] > ch:
                    is_hi = False
                if ctx.l[j] < cl:
                    is_lo = False
                if not is_hi and not is_lo:
                    break
            if is_hi or is_lo:
                for j in range(i + 1, i + w + 1):
                    if ctx.h[j] >= ch:
                        is_hi = False
                    if ctx.l[j] <= cl:
                        is_lo = False
                    if not is_hi and not is_lo:
                        break
            conf_at = i + w
            if is_hi:
                raw.append((i, ch, True, conf_at))
            if is_lo:
                raw.append((i, cl, False, conf_at))

        alt = []
        for pv in raw:
            changed = False
            if not alt:
                alt.append(pv)
                changed = True
            elif alt[-1][2] != pv[2]:
                alt.append(pv)
                changed = True
            elif (pv[1] > alt[-1][1]) if pv[2] else (pv[1] < alt[-1][1]):
                alt[-1] = pv
                changed = True
            if changed and len(alt) >= 5:
                X, A, B, C, D = alt[-5:]
                key = (X[0], A[0], B[0], C[0], D[0])
                if key in seen:
                    continue
                seen.add(key)
                bull = not X[2]
                px, pa, pb, pc, pd = X[1], A[1], B[1], C[1], D[1]
                if any(v <= ZERO for v in (px, pa, pb, pc, pd)):
                    continue
                span = D[0] - X[0]
                d1, d2, d3, d4 = A[0] - X[0], B[0] - A[0], C[0] - B[0], D[0] - C[0]
                if not (12 <= span <= 120 and 2 <= d1 <= 45 and 2 <= d2 <= 45 and 2 <= d3 <= 45 and 2 <= d4 <= 45):
                    continue
                if Decimal(max(d1, d2, d3, d4)) / max(Decimal("3.0"), Decimal(min(d1, d2, d3, d4))) > Decimal("6.0"):
                    continue
                if kind == "gartley":
                    abcd = Decimal(d4) / Decimal(d2)
                    if abcd < Decimal("0.33") or abcd > Decimal("3.0"):
                        continue
                if kind == "butterfly":
                    struct_ok = (pd < px < pb < pc < pa) if bull else (pd > px > pb > pc > pa)
                else:
                    struct_ok = (px < pd < pb < pc < pa) if bull else (px > pd > pb > pc > pa)
                if not struct_ok or not ctx.all_valid(X[0], D[0]):
                    continue
                xa = abs(pa - px)
                atr_x = ctx.atr14(X[0] - 1)
                if xa / px < Decimal("0.03") or atr_x is None or xa < Decimal("2.5") * atr_x:
                    continue
                z_bar = D[0] if kind == "butterfly" else X[0]
                z_pr = pd if kind == "butterfly" else px
                z_th = Decimal("0.15") if kind == "butterfly" else Decimal("0.25")
                zp = ctx.pos(z_pr, z_bar, 40)
                if zp is None or not ((zp <= z_th) if bull else (zp >= ONE - z_th)):
                    continue
                if not (leg_ok(X[0], px, pa) and leg_ok(A[0], pa, pb) and leg_ok(B[0], pb, pc) and leg_ok(C[0], pc, pd)):
                    continue
                a_end = C[0] if kind == "butterfly" else D[0]
                x_end = B[0] if kind == "butterfly" else D[0]
                if any((ctx.h[bi] > pa) if bull else (ctx.l[bi] < pa) for bi in range(A[0] + 1, a_end)):
                    continue
                if any((ctx.l[bi] < px) if bull else (ctx.h[bi] > px) for bi in range(X[0] + 1, x_end)):
                    continue
                ab, bc, cd, ad = abs(pb - pa), abs(pc - pb), abs(pd - pc), abs(pd - pa)
                if xa <= ZERO or ab <= ZERO or bc <= ZERO:
                    continue
                ratios = (ab / xa, bc / ab, cd / bc, ad / xa)
                tot_sc = ZERO
                bad_ratio = False
                for r_val, (id_mn, id_mx, al_mn, al_mx, wt) in zip(ratios, specs):
                    c_mn = max(al_mn, min(al_mx, id_mn))
                    c_mx = max(c_mn, min(al_mx, id_mx))
                    rs = _fib_trapezoid(r_val, c_mn, c_mx, al_mn, al_mx)
                    if rs <= ZERO:
                        bad_ratio = True
                        break
                    tot_sc += rs * wt
                if bad_ratio or tot_sc < Decimal("0.50"):
                    continue

                conf_at = D[3]
                if any(not ctx.valid[b] or is_inv(bull, ctx.c[b], px, pa, xa) for b in range(D[0] + 1, conf_at)):
                    continue
                last_trig = min(ctx.n - 1, conf_at + 5)
                for b in range(conf_at, last_trig + 1):
                    if not ctx.valid[b] or is_inv(bull, ctx.c[b], px, pa, xa):
                        break
                    eid = tl.try_fire(key, 1 if bull else -1, b, 5, tot_sc, conf_at)
                    if eid is not None:
                        for hb in range(b + 1, min(ctx.n, b + 6)):
                            if ctx.valid[hb] and is_inv(bull, ctx.c[hb], px, pa, xa):
                                tl.invalidate_from(eid, hb)
                                break
                    break
    return tl.resolve(ctx, 40)


def _smc_analyze(ctx, zz_pct):
    pivots = ctx.causal_zigzag(zz_pct, Decimal("1.5"), 0)
    open_hi, open_lo = [], []
    known = 0
    prot = -1
    trend = 0
    events = []
    trend_state = [0] * ctx.n
    prot_bar_arr = [-1] * ctx.n

    def latest_known(want_hi):
        for k in range(known - 1, -1, -1):
            if pivots[k][2] == want_hi:
                return k
        return -1

    def prot_after(broken_k, side):
        best = -1
        broken_idx = pivots[broken_k][0]
        for k in range(known - 1, -1, -1):
            if pivots[k][0] <= broken_idx:
                break
            if pivots[k][2] == (side < 0):
                if best < 0 or side * (pivots[best][1] - pivots[k][1]) > ZERO:
                    best = k
        return best

    def consume(side, close_val):
        lst = open_hi if side > 0 else open_lo
        lst[:] = [idx for idx in lst if side * (close_val - pivots[idx][1]) <= ZERO]

    for t in range(ctx.n):
        while known < len(pivots) and pivots[known][3] < t:
            (open_hi if pivots[known][2] else open_lo).append(known)
            known += 1
        if ctx.valid[t]:
            if trend == 0:
                for side in (1, -1):
                    sw = open_hi if side > 0 else open_lo
                    if not sw or side * (ctx.c[t] - pivots[sw[-1]][1]) <= ZERO:
                        continue
                    p_idx = latest_known(side < 0)
                    if p_idx < 0:
                        continue
                    trend = side
                    prot = p_idx
                    consume(side, ctx.c[t])
                    break
            else:
                side_c = -trend
                pr_p = pivots[prot]
                atr_v = ctx.atr14(t - 1)
                width_ok = prot > 0 and atr_v is not None and abs(pivots[prot - 1][1] - pr_p[1]) >= Decimal("2.0") * atr_v
                if side_c * (ctx.c[t] - pr_p[1]) > ZERO and width_ok:
                    broken = prot
                    consume(side_c, ctx.c[t])
                    trend = side_c
                    nxt = prot_after(broken, side_c)
                    prot = nxt if nxt >= 0 else latest_known(side_c < 0)
                    events.append((t, "Choch", side_c, pr_p[0]))
                else:
                    sw = open_hi if trend > 0 else open_lo
                    if sw:
                        ref_k = sw[-1]
                        ref_p = pivots[ref_k]
                        if t - ref_p[3] <= 100 and trend * (ctx.c[t] - ref_p[1]) > ZERO:
                            consume(trend, ctx.c[t])
                            nxt = prot_after(ref_k, trend)
                            if nxt >= 0:
                                prot = nxt
                            events.append((t, "Bos", trend, ref_p[0]))
        trend_state[t] = trend
        prot_bar_arr[t] = pivots[prot][0] if prot >= 0 else -1
    return events, trend_state, prot_bar_arr


def ind_smc_mss(inp, zz_pct, disp_atr_mult):
    ctx = _PatternCtx(inp)
    if ctx.n == 0:
        return [[], [], [], []]
    events, _, _ = _smc_analyze(ctx, zz_pct)
    tl = _PatternTimeline(ctx.n)
    runtime_n_min = 21
    ev_idx = 0
    for t in range(ctx.n):
        while ev_idx < len(events) and events[ev_idx][0] < t:
            ev_idx += 1
        while ev_idx < len(events) and events[ev_idx][0] == t:
            _, _, ev_dir, sw_bar = events[ev_idx]
            ev_idx += 1
            if t + 1 < runtime_n_min or not ctx.valid[t] or ev_dir == 0:
                continue
            atr = ctx.atr14(t - 1)
            if atr is None or atr <= ZERO:
                continue
            body = abs(ctx.c[t] - ctx.o[t])
            rng = ctx.h[t] - ctx.l[t]
            if body < disp_atr_mult * atr or rng <= ZERO or body / rng < Decimal("0.65"):
                continue
            if (ev_dir > 0 and ctx.c[t] <= ctx.o[t]) or (ev_dir < 0 and ctx.c[t] >= ctx.o[t]):
                continue
            tl.try_fire((1, sw_bar, t), ev_dir, t, 0, None, t)
    return tl.resolve(ctx, runtime_n_min)


def ind_smc_liquidity_sweep(inp, zz_pct, max_sweep_lookback):
    ctx = _PatternCtx(inp)
    if ctx.n == 0:
        return [[], [], [], []]
    events, trend_state, prot_bar_arr = _smc_analyze(ctx, zz_pct)
    tl = _PatternTimeline(ctx.n)
    runtime_n_min = 21
    left_b, right_b = 3, 3
    max_pools = 50
    max_age = 500
    buy_pools = []
    sell_pools = []
    next_pid = 1
    ev_idx = 0
    last_bos_bar = -1
    inducement_reg = False

    def cluster_and_insert(pools, is_buy_side, price, pivot_idx, t, prior_tr, prior_prot):
        nonlocal next_pid, inducement_reg
        atr = ctx.atr14(t - 1)
        best_idx = -1
        if atr is not None and atr > ZERO:
            eps = max(Decimal("0.003") * price, Decimal("0.15") * atr)
            best_diff = None
            best_conf = -1
            best_pid = -1
            for idx, pl in enumerate(pools):
                if pl["status"] != "Active":
                    continue
                allowed_t = ("SingleHigh", "EqualHighs") if is_buy_side else ("SingleLow", "EqualLows")
                if pl["type"] not in allowed_t:
                    continue
                interval = pivot_idx - pl["last_pv"]
                if not (5 <= interval <= 60) or t - pl["conf"] > max_age:
                    continue
                diff = abs(price - pl["price"])
                if diff > eps:
                    continue
                if best_diff is None or diff < best_diff or (diff == best_diff and (pl["conf"] > best_conf or (pl["conf"] == best_conf and pl["pid"] > best_pid))):
                    best_diff = diff
                    best_conf = pl["conf"]
                    best_pid = pl["pid"]
                    best_idx = idx
        if best_idx >= 0:
            pools[best_idx]["type"] = "EqualHighs" if is_buy_side else "EqualLows"
            pools[best_idx]["touches"] += 1
            pools[best_idx]["last_pv"] = pivot_idx
            return
        ptype = "SingleHigh" if is_buy_side else "SingleLow"
        if not inducement_reg and last_bos_bar >= 0 and prior_prot >= 0 and pivot_idx > last_bos_bar and t > last_bos_bar:
            if not is_buy_side and prior_tr == 1 and price > ctx.l[prior_prot]:
                ptype = "Inducement"
                inducement_reg = True
            elif is_buy_side and prior_tr == -1 and price < ctx.h[prior_prot]:
                ptype = "Inducement"
                inducement_reg = True
        rec = {
            "pid": next_pid,
            "type": ptype,
            "status": "Active",
            "price": price,
            "last_pv": pivot_idx,
            "conf": t,
            "pending": -1,
            "touches": 1,
        }
        next_pid += 1
        if len(pools) < max_pools:
            pools.append(rec)
            return
        evict_idx = -1
        min_key = None
        for idx, pl in enumerate(pools):
            if pl["status"] in ("Expired", "Consumed", "Swept"):
                key = (pl["conf"], pl["pid"])
                if min_key is None or key < min_key:
                    min_key, evict_idx = key, idx
        if evict_idx < 0:
            for idx, pl in enumerate(pools):
                key = (pl["conf"], pl["pid"])
                if min_key is None or key < min_key:
                    min_key, evict_idx = key, idx
        pools[evict_idx] = rec

    def eval_pools(pools, t, is_sell_side):
        sw_dir = 1 if is_sell_side else -1
        for pl in pools:
            if pl["conf"] >= t or pl["status"] in ("Swept", "Consumed", "Expired"):
                continue
            if t - pl["conf"] > max_age:
                pl["status"] = "Expired"
                continue
            if pl["status"] == "Active":
                breached = (ctx.l[t] < pl["price"]) if is_sell_side else (ctx.h[t] > pl["price"])
                if not breached:
                    continue
                rec = (ctx.c[t] >= pl["price"]) if is_sell_side else (ctx.c[t] <= pl["price"])
                if rec:
                    pl["status"] = "Swept"
                    if t + 1 >= runtime_n_min:
                        tl.try_fire((2, pl["pid"], 0), sw_dir, t, 0, None, t)
                elif max_sweep_lookback <= 1:
                    pl["status"] = "Consumed"
                else:
                    pl["status"] = "PendingSweep"
                    pl["pending"] = t
            else:
                deadline = pl["pending"] + max_sweep_lookback - 1
                if t > deadline:
                    pl["status"] = "Consumed"
                    continue
                rec = (ctx.c[t] >= pl["price"]) if is_sell_side else (ctx.c[t] <= pl["price"])
                if rec:
                    pl["status"] = "Swept"
                    if t + 1 >= runtime_n_min:
                        tl.try_fire((2, pl["pid"], 0), sw_dir, t, 0, None, t)
                elif t >= deadline:
                    pl["status"] = "Consumed"

    for t in range(ctx.n):
        if ctx.valid[t] and t >= left_b + right_b:
            pv_idx = t - right_b
            if ctx.all_valid(pv_idx - left_b, pv_idx + right_b):
                pv_hi, pv_lo = ctx.h[pv_idx], ctx.l[pv_idx]
                is_hi, is_lo = True, True
                for k in range(1, left_b + 1):
                    if pv_hi <= ctx.h[pv_idx - k]:
                        is_hi = False
                    if pv_lo >= ctx.l[pv_idx - k]:
                        is_lo = False
                    if not is_hi and not is_lo:
                        break
                if is_hi or is_lo:
                    for k in range(1, right_b + 1):
                        if pv_hi < ctx.h[pv_idx + k]:
                            is_hi = False
                        if pv_lo > ctx.l[pv_idx + k]:
                            is_lo = False
                        if not is_hi and not is_lo:
                            break
                if is_hi or is_lo:
                    prior_tr = trend_state[t - 1] if t > 0 else 0
                    prior_prot = prot_bar_arr[t - 1] if t > 0 else -1
                    if is_hi:
                        cluster_and_insert(buy_pools, True, pv_hi, pv_idx, t, prior_tr, prior_prot)
                    if is_lo:
                        cluster_and_insert(sell_pools, False, pv_lo, pv_idx, t, prior_tr, prior_prot)
        if ctx.valid[t]:
            eval_pools(sell_pools, t, True)
            eval_pools(buy_pools, t, False)
        while ev_idx < len(events) and events[ev_idx][0] < t:
            ev_idx += 1
        while ev_idx < len(events) and events[ev_idx][0] == t:
            _, ev_kind, _, _ = events[ev_idx]
            ev_idx += 1
            if ev_kind == "Bos":
                last_bos_bar = t
                inducement_reg = False
            else:
                last_bos_bar = -1
                inducement_reg = False
    return tl.resolve(ctx, runtime_n_min)


def _smc_swap_remove(buf, idx):
    last = len(buf) - 1
    if idx < last:
        buf[idx] = buf[last]
    buf.pop()


def _smc_insert_zone(buf, max_zones, rec):
    if len(buf) < max_zones:
        buf.append(rec)
        return
    evict_idx = -1
    min_key = None
    for idx, z in enumerate(buf):
        if z["status"] in ("Expired", "Filled", "Invalidated"):
            anc = z["flipped"] if z["type"] in ("BreakerBlock", "InversionFvg") else z["conf"]
            k = (anc, z["zid"])
            if min_key is None or k < min_key:
                min_key, evict_idx = k, idx
    if evict_idx < 0:
        for idx, z in enumerate(buf):
            anc = z["flipped"] if z["type"] in ("BreakerBlock", "InversionFvg") else z["conf"]
            k = (anc, z["zid"])
            if min_key is None or k < min_key:
                min_key, evict_idx = k, idx
    buf[evict_idx] = rec


def _smc_cancel_hold(tl, z, t):
    eid = z["eid"]
    if eid >= 0:
        tl.invalidate_from(eid, t)
        z["eid"] = -1


def _smc_emit_hold(tl, key, d_sign, t, z):
    _smc_cancel_hold(tl, z, t)
    eid = tl.try_fire(key, d_sign, t, 0, None, t)
    if eid is not None:
        z["eid"] = eid


def ind_smc_ob_breaker(inp, zz_pct, mode, target_breaker):
    ctx = _PatternCtx(inp)
    if ctx.n == 0:
        return [[], [], [], []]
    events, trend_state, prot_bar_arr = _smc_analyze(ctx, zz_pct)
    tl = _PatternTimeline(ctx.n)
    runtime_n_min = 21
    max_zones = 50
    max_age = 500
    sweep_cap = 50
    bull_zones = []
    bear_zones = []
    buy_pools = []
    sell_pools = []
    next_pid = 1
    next_zid = 1
    ev_idx = 0
    last_bos_bar = -1
    inducement_reg = False
    last_bull_sweep = -1
    last_bear_sweep = -1

    def cluster_and_insert(pools, is_buy_side, price, pivot_idx, t, prior_tr, prior_prot):
        nonlocal next_pid, inducement_reg
        atr = ctx.atr14(t - 1)
        best_idx = -1
        if atr is not None and atr > ZERO:
            eps = max(Decimal("0.003") * price, Decimal("0.15") * atr)
            best_diff = None
            best_conf = -1
            best_pid = -1
            for idx, pl in enumerate(pools):
                if pl["status"] != "Active":
                    continue
                allowed_t = ("SingleHigh", "EqualHighs") if is_buy_side else ("SingleLow", "EqualLows")
                if pl["type"] not in allowed_t:
                    continue
                interval = pivot_idx - pl["last_pv"]
                if not (5 <= interval <= 60) or t - pl["conf"] > max_age:
                    continue
                diff = abs(price - pl["price"])
                if diff > eps:
                    continue
                if best_diff is None or diff < best_diff or (diff == best_diff and (pl["conf"] > best_conf or (pl["conf"] == best_conf and pl["pid"] > best_pid))):
                    best_diff, best_conf, best_pid, best_idx = diff, pl["conf"], pl["pid"], idx
        if best_idx >= 0:
            pools[best_idx]["type"] = "EqualHighs" if is_buy_side else "EqualLows"
            pools[best_idx]["touches"] += 1
            pools[best_idx]["last_pv"] = pivot_idx
            return
        ptype = "SingleHigh" if is_buy_side else "SingleLow"
        if not inducement_reg and last_bos_bar >= 0 and prior_prot >= 0 and pivot_idx > last_bos_bar and t > last_bos_bar:
            if not is_buy_side and prior_tr == 1 and price > ctx.l[prior_prot]:
                ptype, inducement_reg = "Inducement", True
            elif is_buy_side and prior_tr == -1 and price < ctx.h[prior_prot]:
                ptype, inducement_reg = "Inducement", True
        rec = {"pid": next_pid, "type": ptype, "status": "Active", "price": price, "last_pv": pivot_idx, "conf": t, "pending": -1, "touches": 1}
        next_pid += 1
        if len(pools) < sweep_cap:
            pools.append(rec)
            return
        ev_i, mk = -1, None
        for idx, pl in enumerate(pools):
            if pl["status"] in ("Expired", "Consumed", "Swept"):
                k = (pl["conf"], pl["pid"])
                if mk is None or k < mk:
                    mk, ev_i = k, idx
        if ev_i < 0:
            for idx, pl in enumerate(pools):
                k = (pl["conf"], pl["pid"])
                if mk is None or k < mk:
                    mk, ev_i = k, idx
        pools[ev_i] = rec

    def eval_pools(pools, t, is_sell_side):
        emitted = False
        for pl in pools:
            if pl["conf"] >= t or pl["status"] in ("Swept", "Consumed", "Expired"):
                continue
            if t - pl["conf"] > max_age:
                pl["status"] = "Expired"
                continue
            if pl["status"] == "Active":
                breached = (ctx.l[t] < pl["price"]) if is_sell_side else (ctx.h[t] > pl["price"])
                if not breached:
                    continue
                rec = (ctx.c[t] >= pl["price"]) if is_sell_side else (ctx.c[t] <= pl["price"])
                if rec:
                    pl["status"] = "Swept"
                    emitted = True
                else:
                    pl["status"] = "PendingSweep"
                    pl["pending"] = t
            else:
                deadline = pl["pending"] + 1
                if t > deadline:
                    pl["status"] = "Consumed"
                    continue
                rec = (ctx.c[t] >= pl["price"]) if is_sell_side else (ctx.c[t] <= pl["price"])
                if rec:
                    pl["status"] = "Swept"
                    emitted = True
                elif t >= deadline:
                    pl["status"] = "Consumed"
        return emitted

    def eval_buffer(buf, flipped_target, t):
        for idx in range(len(buf) - 1, -1, -1):
            z = buf[idx]
            if z["status"] in ("Expired", "Invalidated"):
                _smc_swap_remove(buf, idx)
                continue
            is_bull = z["dir"] == 1
            if z["type"] in ("DemandOrderBlock", "SupplyOrderBlock"):
                if t <= z["conf"]:
                    continue
                if t - z["conf"] > max_age:
                    if not target_breaker:
                        _smc_cancel_hold(tl, z, t)
                    z["status"] = "Expired"
                    _smc_swap_remove(buf, idx)
                    continue
                inv = (ctx.c[t] < z["orig_bot"]) if is_bull else (ctx.c[t] > z["orig_top"])
                if inv:
                    if not target_breaker:
                        _smc_cancel_hold(tl, z, t)
                        z["status"] = "Invalidated"
                        _smc_swap_remove(buf, idx)
                        continue
                    if z["preceded"]:
                        new_dir = -1 if is_bull else 1
                        z["type"] = "BreakerBlock"
                        z["status"] = "Breaker"
                        z["dir"] = new_dir
                        z["flipped"] = t
                        z["touches"] = 0
                        z["was_inside"] = False
                        z["eid"] = -1
                        if t + 1 >= runtime_n_min and mode == 1:
                            _smc_emit_hold(tl, (4, z["zid"], 0), new_dir, t, z)
                        flipped_target.append(z)
                        _smc_swap_remove(buf, idx)
                    else:
                        z["status"] = "Invalidated"
                        _smc_swap_remove(buf, idx)
                    continue
                if ctx.l[t] <= z["orig_top"] and ctx.h[t] >= z["orig_bot"]:
                    z["status"] = "Touched"
                    if not z["was_inside"]:
                        z["touches"] += 1
                        if not target_breaker and t + 1 >= runtime_n_min and mode == 0 and z["touches"] <= 1:
                            _smc_emit_hold(tl, (3, z["zid"], z["touches"]), z["dir"], t, z)
                        z["was_inside"] = True
                else:
                    z["was_inside"] = False
            elif z["type"] == "BreakerBlock":
                if t <= z["flipped"]:
                    continue
                if t - z["flipped"] > max_age:
                    if target_breaker:
                        _smc_cancel_hold(tl, z, t)
                    z["status"] = "Expired"
                    _smc_swap_remove(buf, idx)
                    continue
                inv = (ctx.c[t] < z["orig_bot"]) if is_bull else (ctx.c[t] > z["orig_top"])
                if inv:
                    if target_breaker:
                        _smc_cancel_hold(tl, z, t)
                    z["status"] = "Invalidated"
                    _smc_swap_remove(buf, idx)
                    continue
                if ctx.l[t] <= z["orig_top"] and ctx.h[t] >= z["orig_bot"]:
                    z["status"] = "Touched"
                    if not z["was_inside"]:
                        z["touches"] += 1
                        if target_breaker and t + 1 >= runtime_n_min and mode == 0 and z["touches"] <= 1:
                            _smc_emit_hold(tl, (4, z["zid"], z["touches"]), z["dir"], t, z)
                        z["was_inside"] = True
                else:
                    z["was_inside"] = False

    for t in range(ctx.n):
        valid_t = ctx.valid[t]
        if target_breaker and valid_t and t >= 6:
            pv_idx = t - 3
            if ctx.all_valid(pv_idx - 3, pv_idx + 3):
                pv_hi, pv_lo = ctx.h[pv_idx], ctx.l[pv_idx]
                is_hi, is_lo = True, True
                for k in range(1, 4):
                    if pv_hi <= ctx.h[pv_idx - k]:
                        is_hi = False
                    if pv_lo >= ctx.l[pv_idx - k]:
                        is_lo = False
                    if not is_hi and not is_lo:
                        break
                if is_hi or is_lo:
                    for k in range(1, 4):
                        if pv_hi < ctx.h[pv_idx + k]:
                            is_hi = False
                        if pv_lo > ctx.l[pv_idx + k]:
                            is_lo = False
                        if not is_hi and not is_lo:
                            break
                if is_hi or is_lo:
                    ptr = trend_state[t - 1] if t > 0 else 0
                    ppr = prot_bar_arr[t - 1] if t > 0 else -1
                    if is_hi:
                        cluster_and_insert(buy_pools, True, pv_hi, pv_idx, t, ptr, ppr)
                    if is_lo:
                        cluster_and_insert(sell_pools, False, pv_lo, pv_idx, t, ptr, ppr)

        if valid_t:
            to_bear = []
            to_bull = []
            eval_buffer(bull_zones, to_bear, t)
            eval_buffer(bear_zones, to_bull, t)
            if target_breaker:
                for rec in to_bear:
                    _smc_insert_zone(bear_zones, max_zones, rec)
                for rec in to_bull:
                    _smc_insert_zone(bull_zones, max_zones, rec)
                if eval_pools(sell_pools, t, True):
                    last_bull_sweep = t
                if eval_pools(buy_pools, t, False):
                    last_bear_sweep = t

        while ev_idx < len(events) and events[ev_idx][0] < t:
            ev_idx += 1
        ob_created = False
        while ev_idx < len(events) and events[ev_idx][0] == t:
            _, ev_kind, ev_dir, _ = events[ev_idx]
            ev_idx += 1
            if target_breaker:
                if ev_kind == "Bos":
                    last_bos_bar, inducement_reg = t, False
                else:
                    last_bos_bar, inducement_reg = -1, False
            if not valid_t or ob_created or t <= 0:
                continue
            pre_prot = prot_bar_arr[t - 1]
            scan_start = max(pre_prot, t - 20) if (0 <= pre_prot < t) else max(0, t - 20)
            is_bull = ev_dir > 0
            pri_idx, fb_idx = -1, -1
            fb_ext = None
            for k in range(t - 1, scan_start - 1, -1):
                if not ctx.valid[k]:
                    continue
                atr_k = ctx.atr14(k - 1)
                if atr_k is None or atr_k <= ZERO:
                    continue
                if is_bull:
                    if fb_ext is None or ctx.l[k] < fb_ext:
                        fb_ext, fb_idx = ctx.l[k], k
                    if ctx.c[k] < ctx.o[k] and abs(ctx.c[k] - ctx.o[k]) >= Decimal("0.20") * atr_k:
                        pri_idx = k
                        break
                else:
                    if fb_ext is None or ctx.h[k] > fb_ext:
                        fb_ext, fb_idx = ctx.h[k], k
                    if ctx.c[k] > ctx.o[k] and abs(ctx.c[k] - ctx.o[k]) >= Decimal("0.20") * atr_k:
                        pri_idx = k
                        break
            org_idx = pri_idx if pri_idx >= 0 else fb_idx
            if org_idx < 0:
                continue
            ob_created = True
            bot, top = ctx.l[org_idx], ctx.h[org_idx]
            preceded = False
            if target_breaker:
                has_sw = (last_bull_sweep >= 0 and last_bull_sweep >= t - 10) if is_bull else (last_bear_sweep >= 0 and last_bear_sweep >= t - 10)
                atr_t = ctx.atr14(t - 1)
                body_t = abs(ctx.c[t] - ctx.o[t])
                rng_t = ctx.h[t] - ctx.l[t]
                is_disp = (
                    atr_t is not None and atr_t > ZERO
                    and body_t >= Decimal("1.50") * atr_t
                    and rng_t > ZERO and body_t / rng_t >= Decimal("0.65")
                    and ((ctx.c[t] > ctx.o[t]) if is_bull else (ctx.c[t] < ctx.o[t]))
                )
                preceded = has_sw or (ev_kind == "Choch") or is_disp
            zrec = {
                "zid": next_zid,
                "type": "DemandOrderBlock" if is_bull else "SupplyOrderBlock",
                "status": "Active",
                "dir": 1 if is_bull else -1,
                "orig_top": top,
                "orig_bot": bot,
                "conf": t,
                "flipped": -1,
                "touches": 0,
                "was_inside": False,
                "preceded": preceded,
                "eid": -1,
            }
            next_zid += 1
            if not target_breaker and t + 1 >= runtime_n_min and mode == 1:
                _smc_emit_hold(tl, (3, zrec["zid"], 0), ev_dir, t, zrec)
            _smc_insert_zone(bull_zones if is_bull else bear_zones, max_zones, zrec)

    return tl.resolve(ctx, runtime_n_min)


def ind_smc_fvg_ifvg(inp, min_atr_mult, mode, target_ifvg):
    ctx = _PatternCtx(inp)
    if ctx.n == 0:
        return [[], [], [], []]
    tl = _PatternTimeline(ctx.n)
    runtime_n_min = 21
    max_zones = 50
    max_age = 500
    bull_zones = []
    bear_zones = []
    next_zid = 1

    def eval_buffer(buf, flipped_target, t):
        for idx in range(len(buf) - 1, -1, -1):
            z = buf[idx]
            if z["status"] in ("Filled", "Expired", "Invalidated"):
                _smc_swap_remove(buf, idx)
                continue
            is_bull = z["dir"] == 1
            if z["type"] == "FairValueGap":
                if t <= z["conf"]:
                    continue
                if t - z["conf"] > max_age:
                    if not target_ifvg:
                        _smc_cancel_hold(tl, z, t)
                    z["status"] = "Expired"
                    _smc_swap_remove(buf, idx)
                    continue
                inv = (ctx.c[t] < z["orig_bot"]) if is_bull else (ctx.c[t] > z["orig_top"])
                if inv:
                    if not target_ifvg:
                        _smc_cancel_hold(tl, z, t)
                        z["status"] = "Invalidated"
                        _smc_swap_remove(buf, idx)
                        continue
                    new_dir = -1 if is_bull else 1
                    z["type"] = "InversionFvg"
                    z["status"] = "Inverted"
                    z["dir"] = new_dir
                    z["eff_top"] = z["orig_top"]
                    z["eff_bot"] = z["orig_bot"]
                    z["flipped"] = t
                    z["touches"] = 0
                    z["was_inside"] = False
                    z["eid"] = -1
                    if t + 1 >= runtime_n_min and mode == 0:
                        _smc_emit_hold(tl, (6, z["zid"], 0), new_dir, t, z)
                    flipped_target.append(z)
                    _smc_swap_remove(buf, idx)
                    continue
                if target_ifvg:
                    continue
                entered = (ctx.l[t] <= z["eff_top"]) if is_bull else (ctx.h[t] >= z["eff_bot"])
                if entered:
                    touch_em = False
                    if not z["was_inside"]:
                        z["touches"] += 1
                        if t + 1 >= runtime_n_min and mode == 1 and z["touches"] <= 1:
                            _smc_emit_hold(tl, (5, z["zid"], z["touches"]), z["dir"], t, z)
                            touch_em = True
                        z["was_inside"] = True
                    if is_bull:
                        z["eff_top"] = min(z["eff_top"], ctx.l[t])
                        filled = z["eff_top"] <= z["orig_bot"]
                    else:
                        z["eff_bot"] = max(z["eff_bot"], ctx.h[t])
                        filled = z["eff_bot"] >= z["orig_top"]
                    z["status"] = "Filled" if filled else "PartialFill"
                    if filled:
                        eid = z["eid"]
                        if eid >= 0:
                            tl.invalidate_from(eid, t + 1 if touch_em else t)
                            z["eid"] = -1
                        _smc_swap_remove(buf, idx)
                else:
                    z["was_inside"] = False
            elif z["type"] == "InversionFvg":
                if t <= z["flipped"]:
                    continue
                if t - z["flipped"] > max_age:
                    if target_ifvg:
                        _smc_cancel_hold(tl, z, t)
                    z["status"] = "Expired"
                    _smc_swap_remove(buf, idx)
                    continue
                inv = (ctx.c[t] < z["orig_bot"]) if is_bull else (ctx.c[t] > z["orig_top"])
                if inv:
                    if target_ifvg:
                        _smc_cancel_hold(tl, z, t)
                    z["status"] = "Invalidated"
                    _smc_swap_remove(buf, idx)
                    continue
                if ctx.l[t] <= z["orig_top"] and ctx.h[t] >= z["orig_bot"]:
                    z["status"] = "Touched"
                    if not z["was_inside"]:
                        z["touches"] += 1
                        if target_ifvg and t + 1 >= runtime_n_min and mode == 1 and z["touches"] <= 1:
                            _smc_emit_hold(tl, (6, z["zid"], z["touches"]), z["dir"], t, z)
                        z["was_inside"] = True
                else:
                    z["was_inside"] = False

    for t in range(ctx.n):
        if not ctx.valid[t]:
            continue
        to_bear = []
        to_bull = []
        eval_buffer(bull_zones, to_bear, t)
        eval_buffer(bear_zones, to_bull, t)
        if target_ifvg:
            for rec in to_bear:
                _smc_insert_zone(bear_zones, max_zones, rec)
            for rec in to_bull:
                _smc_insert_zone(bull_zones, max_zones, rec)
        if t >= 2 and ctx.all_valid(t - 2, t):
            atr_t2 = ctx.atr14(t - 2)
            atr_term = (min_atr_mult * atr_t2) if (atr_t2 is not None and atr_t2 > ZERO) else ZERO
            min_gap = max(Decimal("0.001") * ctx.c[t - 1], atr_term)
            fvg_dir, fvg_bot, fvg_top = 0, ZERO, ZERO
            if ctx.l[t] > ctx.h[t - 2] and (ctx.l[t] - ctx.h[t - 2]) >= min_gap and ctx.c[t - 1] > ctx.o[t - 1]:
                fvg_dir, fvg_bot, fvg_top = 1, ctx.h[t - 2], ctx.l[t]
            elif ctx.h[t] < ctx.l[t - 2] and (ctx.l[t - 2] - ctx.h[t]) >= min_gap and ctx.c[t - 1] < ctx.o[t - 1]:
                fvg_dir, fvg_bot, fvg_top = -1, ctx.h[t], ctx.l[t - 2]
            if fvg_dir != 0:
                is_bull = fvg_dir > 0
                zrec = {
                    "zid": next_zid,
                    "type": "FairValueGap",
                    "status": "Active",
                    "dir": fvg_dir,
                    "orig_top": fvg_top,
                    "orig_bot": fvg_bot,
                    "eff_top": fvg_top,
                    "eff_bot": fvg_bot,
                    "conf": t,
                    "flipped": -1,
                    "touches": 0,
                    "was_inside": False,
                    "eid": -1,
                }
                next_zid += 1
                if not target_ifvg and t + 1 >= runtime_n_min and mode == 0:
                    _smc_emit_hold(tl, (5, zrec["zid"], 0), fvg_dir, t, zrec)
                _smc_insert_zone(bull_zones if is_bull else bear_zones, max_zones, zrec)

    return tl.resolve(ctx, runtime_n_min)


# -------------------------------------------------------------------------------------------------------- output / records
def text(value):
    if value is None:
        return None
    return format(value.quantize(OUTPUT_DECIMALS), "f")


def classify(diffs):
    """diffs: list of (index, Decimal diff) on common valid bars. Returns kind text."""
    if not diffs:
        return "no-common-bars"
    values = [d for _, d in diffs]
    if all(v == values[0] for v in values):
        return "constant-offset"
    head = max(abs(v) for v in values[: max(1, len(values) // 4)])
    tail = max(abs(v) for v in values[-max(1, len(values) // 4) :])
    return "converging" if tail < head else "persistent"


def convention_entry(row, output_name, n, primary, alternative, note):
    common = [(i, a - b) for i, (a, b) in enumerate(zip(primary, alternative)) if a is not None and b is not None]
    first_primary = next((i for i, v in enumerate(primary) if v is not None), None)
    first_alt = next((i for i, v in enumerate(alternative) if v is not None), None)
    tail_start = n - TAIL_WINDOW
    all_max = max((abs(d) for _, d in common), default=ZERO)
    tail_max = max((abs(d) for i, d in common if i >= tail_start), default=ZERO)
    return {
        "row": row,
        "output": output_name,
        "barCount": n,
        "kind": classify(common),
        "firstValidIndexPrimary": first_primary,
        "firstValidIndexReference": first_alt,
        "startOffset": None if first_primary is None or first_alt is None else first_alt - first_primary,
        "commonBars": len(common),
        "maxAbsDiffAllBars": format(all_max.quantize(OUTPUT_DECIMALS), "f"),
        "maxAbsDiffTailWindow": format(tail_max.quantize(OUTPUT_DECIMALS), "f"),
        "note": note,
    }


def build():
    rng = random.Random(SEED)
    datasets = {}
    for count in BAR_COUNTS:
        inp = make_inputs(count, rng)
        datasets[count] = inp

    cases = []
    for row, (defaults, others) in PARAMETERS.items():
        for count in BAR_COUNTS:
            cases.append(make_case(row, "default", count, defaults, datasets[count], omit=True))
        cases.append(make_case(row, "non-default", NON_DEFAULT_BAR_COUNT, others, datasets[NON_DEFAULT_BAR_COUNT], omit=False))

    records = []
    record_count = max(BAR_COUNTS)
    big = datasets[record_count]
    adx_primary = ind_adx(big, 14)
    adx_alt = ind_adx_rc1(big, 14)
    for name, a, b in zip(("Main", "PlusDI", "MinusDI"), adx_primary, adx_alt):
        records.append(
            convention_entry(
                "adx", name, record_count, a, b,
                "primary = documented (TR[0]=H0-L0 included, DI at P-1, ADX seeded at 2P-2); RC-1 = TR from t=1, DI at P, ADX seeded at 2P-1",
            )
        )
    records.append(
        convention_entry(
            "atr", "Main", record_count, ind_atr(big, 14)[0], ind_atr_rc1(big, 14)[0],
            "primary = textbook Wilder (TR from t=1, seed = mean of TR[1..P] at index P; the docs name no seed index); RC-1 = TR[0]=H0-L0 included, seed at P-1",
        )
    )
    records.append(
        convention_entry(
            "natr", "Main", record_count, ind_natr(big, 14)[0], ind_natr_rc1(big, 14)[0],
            "primary = 100 * ATR / Close using primary ATR (TR from t=1, seed at index P); RC-1 = 100 * ATR_RC1 / Close (TR[0]=H0-L0 included, seed at P-1)",
        )
    )
    obv_primary = ind_obv(big)[0]
    obv_alt = ind_obv_rc1(big)[0]
    records.append(
        convention_entry("obv", "Main", record_count, obv_primary, obv_alt, "primary = OBV[0]=0 (documented); RC-1 = OBV[0]=volume[0]; the difference is the constant V0")
    )
    return datasets, cases, records


def make_case(row, label, count, params, inp, omit):
    outputs = compute(row, inp, params)
    assert len(outputs) == OUTPUT_COUNTS[row], row
    return {
        "row": row,
        "label": label,
        "barCount": count,
        "parameters": [] if omit else [str(v) for v in params],
        "defaultParameters": [str(v) for v in params] if omit else None,
        "outputs": [[text(v) for v in series] for series in outputs],
    }


def write_report(path, records):
    lines = [
        "# Indicator golden reference - convention record (DSL indicator bridge, Batch R1 / R1-4)",
        "",
        "Generated by `Tests/StockAnalyzer.Core.Tests/Assets/IndicatorGolden/compute_indicator_golden.py` (seed %d). Informational only: no pass/fail input." % SEED,
        "",
        "Primary = the documented StockAnalyzer convention (the C# result must match it within the test tolerances).",
        "RC-1 = the reference convention recorded for a possible later decision D-3(B) (changing the shared engines needs a separate approval).",
        "Tail window = the last %d bars of the %d-bar case." % (TAIL_WINDOW, max(BAR_COUNTS)),
        "",
        "| row | output | kind | first valid (primary / RC-1) | start offset | common bars | max abs diff (all) | max abs diff (tail) |",
        "|---|---|---|---|---|---|---|---|",
    ]
    for r in records:
        lines.append(
            "| %s | %s | %s | %s / %s | %s | %d | %s | %s |"
            % (r["row"], r["output"], r["kind"], r["firstValidIndexPrimary"], r["firstValidIndexReference"], r["startOffset"], r["commonBars"], r["maxAbsDiffAllBars"], r["maxAbsDiffTailWindow"])
        )
    lines += ["", "Notes:"]
    for r in records:
        lines.append("- %s/%s: %s" % (r["row"], r["output"], r["note"]))
    lines += [
        "- Kinds: `start-offset` is the first-valid-index column; `converging` = the difference shrinks along the series (Wilder smoothing forgets the seed); `constant-offset` = the same difference on every common bar (never converges); `persistent` = neither.",
        "- Zero-denominator rules (RSI 50 when AG+AL = 0, Stochastic 50 when HH = LL, DX 0 when +DI + -DI = 0) are textbook neutral values: no second documented alternative exists, so none is computed.",
    ]
    atomic_write_text(Path(path), "\n".join(lines) + "\n")


def atomic_write_text(target: Path, content: str):
    target.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix=target.name + ".", suffix=".tmp", dir=str(target.parent))
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(content)
        os.replace(tmp_name, target)
    except Exception:
        if os.path.exists(tmp_name):
            os.unlink(tmp_name)
        raise


def normalized_script_sha256(source):
    """Hash the original bytes, treating each CRLF (and only CRLF) as LF."""
    return hashlib.sha256(source.replace(b"\r\n", b"\n")).hexdigest()


def build_document():
    """Construct the complete serializable snapshot and record its generator provenance."""
    datasets, cases, records = build()
    return {
        "generator": "compute_indicator_golden.py",
        "seed": SEED,
        "scriptSha256": normalized_script_sha256(Path(__file__).read_bytes()),
        "caseVersion": 1,
        "tailWindow": TAIL_WINDOW,
        "datasets": {
            str(count): {key: [format(v, "f") for v in values] for key, values in inp.items()} for count, inp in datasets.items()
        },
        "cases": cases,
        "conventionRecord": records,
    }


def _unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"duplicate JSON key: {key[:96]!r}")
        result[key] = value
    return result


def _reject_json_constant(token):
    raise ValueError(f"non-finite JSON token: {token}")


def parse_reference(raw):
    return json.loads(
        raw.decode("utf-8"),
        object_pairs_hook=_unique_object,
        parse_int=Decimal,
        parse_float=Decimal,
        parse_constant=_reject_json_constant,
    )


_MISSING = object()


def _json_kind(value):
    if value is _MISSING:
        return "missing"
    if value is None:
        return "null"
    if type(value) in (int, float, Decimal):
        return "number"
    return {bool: "boolean", str: "string", list: "array", dict: "object"}[type(value)]


def _number_value(value):
    # repr(float) is the same shortest round-trip decimal spelling used by the JSON writer.
    exact = Decimal(repr(value)) if type(value) is float else value
    if isinstance(exact, Decimal) and not exact.is_finite():
        raise ValueError("non-finite generated JSON number")
    return exact


def _describe(value):
    kind = _json_kind(value)
    if kind in ("null", "missing"):
        return {"kind": kind}
    if kind in ("array", "object"):
        return {"kind": kind, "length": len(value)}
    if kind == "boolean":
        return {"kind": kind, "value": value}
    text_value = value if kind == "string" else str(value)
    return {"kind": kind, "value": text_value[:96], "truncated": len(text_value) > 96}


def first_difference(expected, actual, path="$"):
    """Return the first ordinal mismatch, comparing values, not JSON formatting."""
    kind = _json_kind(expected)
    other_kind = _json_kind(actual)
    if kind == other_kind:
        if kind == "object":
            for key in sorted(expected.keys() | actual.keys()):
                result = first_difference(
                    expected.get(key, _MISSING), actual.get(key, _MISSING),
                    f"{path}[{json.dumps(key, ensure_ascii=True)}]",
                )
                if result is not None:
                    return result
            return None
        if kind == "array":
            for i in range(max(len(expected), len(actual))):
                result = first_difference(
                    expected[i] if i < len(expected) else _MISSING,
                    actual[i] if i < len(actual) else _MISSING,
                    f"{path}[{i}]",
                )
                if result is not None:
                    return result
            return None
        if kind == "number":
            if _number_value(expected) == _number_value(actual):
                return None
        elif expected == actual:
            return None
    return {
        "path": path[:1024],
        "pathTruncated": len(path) > 1024,
        "expected": _describe(expected),
        "actual": _describe(actual),
    }


def _diagnostic(outcome, reference_sha256=None, difference=None, error=None, document=None):
    try:
        generator_sha256 = hashlib.sha256(Path(__file__).read_bytes()).hexdigest()
    except OSError:
        generator_sha256 = None
    result = {
        "outcome": outcome,
        "pythonExecutable": sys.executable,
        "pythonVersion": sys.version,
        "platform": platform.platform(),
        "referenceSha256": reference_sha256,
        "generatorSha256": generator_sha256,
        "difference": difference,
    }
    if error is not None:
        result["error"] = error[:512]
    if document is not None:
        result["cases"] = len(document["cases"])
        result["datasets"] = len(document["datasets"])
        result["conventionRecords"] = len(document["conventionRecord"])
    return result


def check_reference(reference_path):
    """Read the supplied reference once, then compute and compare the full document without writes."""
    reference_sha256 = None
    try:
        raw = reference_path.read_bytes()
        reference_sha256 = hashlib.sha256(raw).hexdigest()
        expected = parse_reference(raw)
        document = build_document()
        difference = first_difference(expected, document)
    except (OSError, ValueError, ArithmeticError, RecursionError) as error:
        return 2, _diagnostic("CHECK_ERROR", reference_sha256, error=f"{type(error).__name__}: {error}")
    if difference is not None:
        return 1, _diagnostic("MISMATCH", reference_sha256, difference=difference, document=document)
    return 0, _diagnostic("MATCH", reference_sha256, document=document)


class GoldenArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.print_usage(sys.stderr)
        self.exit(2, json.dumps(_diagnostic("CHECK_ERROR", error=message), ensure_ascii=True) + "\n")


def main(argv=None):
    parser = GoldenArgumentParser()
    destinations = parser.add_mutually_exclusive_group()
    destinations.add_argument("--output", type=Path, help="write the generated golden to this path instead of its default location")
    destinations.add_argument("--check", type=Path, help="compare every generated JSON value with this reference without writing files")
    parser.add_argument("--report", default=None, help="write the convention report (markdown) to this path; no report is written without it")
    args = parser.parse_args(argv)
    if args.check is not None and args.report is not None:
        parser.error("--check cannot be combined with --report")
    if args.check is not None:
        status, diagnostic = check_reference(args.check)
        print(json.dumps(diagnostic, ensure_ascii=True))
        return status

    output = GOLDEN_PATH if args.output is None else args.output
    document = build_document()
    atomic_write_text(output, json.dumps(document, indent=1) + "\n")
    if args.report:
        write_report(args.report, document["conventionRecord"])
    print("cases:", len(document["cases"]), "records:", len(document["conventionRecord"]), "->", output)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
