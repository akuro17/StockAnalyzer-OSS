import math
import sys
import unittest
from pathlib import Path

PYTHON_ROOT = Path(__file__).resolve().parents[1] / "StockAnalyzer.Python"
if str(PYTHON_ROOT) not in sys.path:
    sys.path.insert(0, str(PYTHON_ROOT))

from indicators.RelativeStrengthIndex import calculate as calc_rsi
from indicators.SimpleMovingAverage import calculate as calc_sma


def _candles(closes):
    return [{"close": c} for c in closes]


class TestSimpleMovingAverage(unittest.TestCase):
    def test_empty_and_none_candles(self):
        self.assertEqual(calc_sma([], 3), [])
        self.assertEqual(calc_sma(None, 3), [])

    def test_invalid_period_raises(self):
        with self.assertRaises(ValueError):
            calc_sma(_candles([1.0, 2.0]), 0)

    def test_leading_interior_trailing_none_and_non_finite(self):
        closes = [None, 10.0, 20.0, float("nan"), 30.0, 40.0, 50.0, float("inf"), True, None]
        result = calc_sma(_candles(closes), 3)

        expected = [
            None,   # 0: warmup
            None,   # 1: warmup
            None,   # 2: [None, 10, 20] -> None
            None,   # 3: [10, 20, nan] -> None
            None,   # 4: [20, nan, 30] -> None
            None,   # 5: [nan, 30, 40] -> None
            40.0,   # 6: [30, 40, 50] -> 40.0
            None,   # 7: [40, 50, inf] -> None
            None,   # 8: [50, inf, True] -> None
            None,   # 9: [inf, True, None] -> None
        ]
        self.assertEqual(result, expected)

    def test_long_series_drift_resync(self):
        # 10,000 bars with non-dyadic decimals to verify periodic fsum resync prevents drift
        period = 20
        closes = [100.1 + (i % 7) * 0.13 for i in range(10000)]
        result = calc_sma(_candles(closes), period)

        self.assertEqual(len(result), len(closes))
        self.assertTrue(all(v is None for v in result[: period - 1]))

        # Check at resync boundary (idx = 1018 -> bars_since_resync=1000) and final bar
        for idx in (19, 1018, 5000, 9999):
            exact = math.fsum(closes[idx - period + 1 : idx + 1]) / period
            self.assertAlmostEqual(result[idx], exact, places=12)


class TestRelativeStrengthIndex(unittest.TestCase):
    def test_empty_and_single_candle(self):
        self.assertEqual(calc_rsi([], 3), [])
        self.assertEqual(calc_rsi(None, 3), [])
        self.assertEqual(calc_rsi(_candles([10.0]), 3), [None])

    def test_leading_none_resets_seed_window(self):
        # Leading None at index 0 -> index 1 has prev=None -> seed resets until 2 valid changes
        closes = [None, 10.0, 12.0, 14.0, 13.0]
        result = calc_rsi(_candles(closes), 2)

        self.assertIsNone(result[0])
        self.assertIsNone(result[1])
        self.assertIsNone(result[2])
        self.assertAlmostEqual(result[3], 100.0, places=9)
        self.assertIsNotNone(result[4])
        # After seed avg_gain = 2.0, avg_loss = 0.0 -> change=-1 -> avg_gain=1.0, avg_loss=0.5 -> RS=2 -> RSI=66.666...
        self.assertAlmostEqual(result[4], 200.0 / 3.0, places=9)

    def test_interior_none_and_non_finite_preserves_state_and_recovers(self):
        closes = [10.0, 12.0, 14.0, None, 16.0, 15.0, float("nan"), 18.0, float("-inf")]
        result = calc_rsi(_candles(closes), 2)

        self.assertIsNone(result[0])
        self.assertIsNone(result[1])
        self.assertAlmostEqual(result[2], 100.0, places=9)
        self.assertIsNone(result[3])  # curr is None
        self.assertIsNone(result[4])  # prev is None
        # At i=5: prev=16, curr=15 -> change=-1, smooth from seeded avg_gain=2.0, avg_loss=0.0 -> avg_gain=1.0, avg_loss=0.5 -> 66.666...
        self.assertAlmostEqual(result[5], 200.0 / 3.0, places=9)
        self.assertIsNone(result[6])  # nan
        self.assertIsNone(result[7])  # prev is nan
        self.assertIsNone(result[8])  # -inf

    def test_trailing_none(self):
        closes = [10.0, 11.0, 12.0, None]
        result = calc_rsi(_candles(closes), 2)
        self.assertEqual(result[:3], [None, None, 100.0])
        self.assertIsNone(result[3])

    # Zero rule (docs/SKILL/formula_code_reference_policy.md, indicators_formulas_resource_045; same as C# CoreRsiIndicator):
    # AvgGain == 0 and AvgLoss == 0 -> 50, AvgLoss == 0 and AvgGain > 0 -> 100, AvgGain == 0 and AvgLoss > 0 -> 0,
    # compared exactly: no tolerance, so the result does not depend on the price scale.
    def test_flat_series_is_neutral_fifty(self):
        result = calc_rsi(_candles([100.0] * 6), 3)
        self.assertEqual(result, [None, None, None, 50.0, 50.0, 50.0])

    def test_tiny_gains_only_give_exactly_hundred(self):
        # Every change is about +1e-13 (below the retired 1e-10 tolerance): AvgGain > 0, AvgLoss == 0 -> exactly 100.
        closes = [1.0 + k * 1e-13 for k in range(7)]
        result = calc_rsi(_candles(closes), 2)
        self.assertEqual(result[:2], [None, None])
        self.assertEqual(result[2:], [100.0] * 5)

    def test_tiny_losses_only_give_exactly_zero(self):
        # Every change is about -1e-13: AvgGain == 0, AvgLoss > 0 -> RS = 0 -> exactly 0.
        closes = [1.0 - k * 1e-13 for k in range(7)]
        result = calc_rsi(_candles(closes), 2)
        self.assertEqual(result[:2], [None, None])
        self.assertEqual(result[2:], [0.0] * 5)

    def test_smallest_subnormal_scale_stays_inside_zero_to_hundred(self):
        # Changes of 5e-324 (the smallest positive float): no exception, no overflow, exact 100 / 0.
        up = calc_rsi(_candles([k * 5e-324 for k in range(7)]), 2)
        down = calc_rsi(_candles([(6 - k) * 5e-324 for k in range(7)]), 2)
        self.assertEqual(up[2:], [100.0] * 5)
        self.assertEqual(down[2:], [0.0] * 5)

    def test_mixed_tiny_and_large_moves_stay_inside_zero_to_hundred(self):
        # One huge up move followed by tiny moves: RS becomes very large and later tiny; every value is a finite number in [0, 100].
        closes = [0.0, 1e300, 1e300 + 1e284, 1e300, 1e300 + 1e284, 1e300, 1e300 + 1e284, 1e300]
        result = calc_rsi(_candles(closes), 2)
        values = [v for v in result if v is not None]
        self.assertTrue(values)
        for v in values:
            self.assertTrue(math.isfinite(v))
            self.assertTrue(0.0 <= v <= 100.0)


if __name__ == "__main__":
    unittest.main()
