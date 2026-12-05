#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using static StockAnalyzer.Core.Tests.Calculator.CalculatorIndicatorTestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>
/// The two checks that run before the budget and the arena: High/Low/Close consistency of the rows that read all three, and the
/// <c>ShortPeriod &lt; LongPeriod</c> order of MACD judged on the default-completed parameters.
/// </summary>
public sealed class CalculatorIndicatorPreCheckTests
{
    private const int BarCount = 20;

    public static IEnumerable<object[]> HighLowCloseRowIds()
        => DslIndicatorBindingCatalog.Rows.Where(row => row.HasHighLowCloseInputs).Select(row => new object[] { row.Id });

    public static IEnumerable<object[]> OpenHighLowCloseRowIds()
        => DslIndicatorBindingCatalog.Rows.Where(row => row.HasOpenHighLowCloseInputs).Select(row => new object[] { row.Id });

    /// <summary>Bars (h, l, c) by name: each is a complete, valid-or-invalid bar that replaces one bar of a valid series.</summary>
    public static IEnumerable<object[]> InvalidBars()
    {
        yield return new object[] { "high-below-low", 10m, 11m, 10.5m };
        yield return new object[] { "close-below-low", 12m, 10m, 9.5m };
        yield return new object[] { "close-above-high", 12m, 10m, 12.5m };
        yield return new object[] { "negative-high-below-low", -3m, -1m, -2m };
        yield return new object[] { "negative-close-above-high", -1m, -3m, -0.5m };
    }

    /// <summary>Valid bars that a positive-price rule would wrongly reject (or that sit exactly on a boundary).</summary>
    public static IEnumerable<object[]> ValidBars()
    {
        yield return new object[] { "high-equals-low-equals-close", 10m, 10m, 10m };
        yield return new object[] { "close-on-low", 12m, 10m, 10m };
        yield return new object[] { "close-on-high", 12m, 10m, 12m };
        yield return new object[] { "negative-bar", -1m, -3m, -2m };
        yield return new object[] { "zero-bar", 0m, 0m, 0m };
        yield return new object[] { "bar-spanning-zero", 2m, -2m, 0m };
    }

    private static string FullCall(DslIndicatorBinding row, string fill)
    {
        var args = new List<string>();
        foreach (DslIndicatorInputRole role in row.Inputs)
        {
            args.Add(role switch
            {
                DslIndicatorInputRole.Open => "o",
                DslIndicatorInputRole.High => "h",
                DslIndicatorInputRole.Low => "l",
                DslIndicatorInputRole.Close => "c",
                DslIndicatorInputRole.Volume => "v",
                _ => "c",
            });
        }

        args.Add(fill);
        return $"{row.FunctionName}({string.Join(", ", args)})";
    }

    private static (decimal[] High, decimal[] Low, decimal[] Close) ValidSeries()
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(BarCount);
        return (bars.High, bars.Low, bars.Close);
    }

    private static ExpressionCalculator.CalculatorBatchResult Eval(
        string expression,
        decimal[] high,
        decimal[] low,
        decimal[] close,
        CalculatorLimits? limits = null,
        decimal[]? open = null)
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["o"] = open ?? close,
            ["h"] = high,
            ["l"] = low,
            ["c"] = close,
            ["v"] = Enumerable.Repeat(1000m, close.Length).ToArray(),
        };
        var items = new[] { new ExpressionCalculator.CalculatorBatchItem("r", expression) };
        return ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, limits ?? CalculatorLimits.Default)[0];
    }

    private static void AssertDomainError(ExpressionCalculator.CalculatorBatchResult result, string functionName)
    {
        Assert.False(result.IsOk, "The call unexpectedly succeeded.");
        Assert.Equal(CalculatorErrorCode.DomainError, result.Error!.Code);
        Assert.Equal(functionName, result.Error.Token);
    }

    [Theory]
    [MemberData(nameof(HighLowCloseRowIds))]
    public void AnInvalidBarAtAnyPositionIsADomainError(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        string call = FullCall(row, "0");

        foreach (object[] bar in InvalidBars())
        {
            foreach (int index in new[] { 0, BarCount / 2, BarCount - 1 })
            {
                (decimal[] high, decimal[] low, decimal[] close) = ValidSeries();
                high[index] = (decimal)bar[1];
                low[index] = (decimal)bar[2];
                close[index] = (decimal)bar[3];
                AssertDomainError(Eval(call, high, low, close), row.FunctionName);
            }
        }
    }

    [Theory]
    [MemberData(nameof(HighLowCloseRowIds))]
    public void ValidBoundaryBarsIncludingNegativeAndZeroAreAcceptedAndMatchTheBridge(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        string call = FullCall(row, DistinctiveFill.ToString(CultureInfo.InvariantCulture));

        foreach (object[] bar in ValidBars())
        {
            (decimal[] high, decimal[] low, decimal[] close) = ValidSeries();
            int index = BarCount / 2;
            high[index] = (decimal)bar[1];
            low[index] = (decimal)bar[2];
            close[index] = (decimal)bar[3];

            ExpressionCalculator.CalculatorBatchResult result = Eval(call, high, low, close);

            Assert.True(result.IsOk, $"{bar[0]}: {result.Error?.Code}");
            var bars = new IndicatorTestBars(close, high, low, close, Enumerable.Repeat(1000m, BarCount).ToArray());
            Assert.Equal(
                CalculatorIndicatorTestSupport.RunBridge(row, bars, Array.Empty<decimal>(), 0, DistinctiveFill),
                result.ArrayValues!.ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(HighLowCloseRowIds))]
    public void AnInvalidBarIsRejectedBeforeTheBudgetIsConsumed(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        (decimal[] high, decimal[] low, decimal[] close) = ValidSeries();
        high[BarCount - 1] = 1m;
        low[BarCount - 1] = 2m;
        close[BarCount - 1] = 1.5m;

        // A budget that cannot pay for the call (see the contract tests: 40 units reach the function): the validity answer must still win.
        var tinyBudget = new CalculatorLimits { MaxExecutionOps = 40 };
        AssertDomainError(Eval(FullCall(row, "0"), high, low, close, tinyBudget), row.FunctionName);
    }

    [Fact]
    public void TheBridgePredicateEqualsTheSharedCandleDefinitionOnAGrid()
    {
        decimal[] levels = { -3m, -1m, -0.5m, 0m, 0.5m, 1m, 3m };
        foreach (decimal high in levels)
        {
            foreach (decimal low in levels)
            {
                foreach (decimal close in levels)
                {
                    bool shared = new CandleData(DslIndicatorBridge.SyntheticTimestampOrigin, close, high, low, close, 0L).IsValid();
                    bool expected = high >= low && low <= close && close <= high;
                    Assert.Equal(expected, shared);
                    Assert.Equal(shared, DslIndicatorBridge.AreValidHighLowClose(new[] { high }, new[] { low }, new[] { close }));
                    Assert.Equal(shared, DslIndicatorBridge.AreValidOpenHighLowClose(new[] { close }, new[] { high }, new[] { low }, new[] { close }));
                }
            }
        }

        Assert.False(DslIndicatorBridge.AreValidOpenHighLowClose(new[] { 13m }, new[] { 12m }, new[] { 10m }, new[] { 11m }));
        Assert.False(DslIndicatorBridge.AreValidOpenHighLowClose(new[] { 9m }, new[] { 12m }, new[] { 10m }, new[] { 11m }));
        Assert.True(DslIndicatorBridge.AreValidOpenHighLowClose(new[] { 10m }, new[] { 12m }, new[] { 10m }, new[] { 12m }));
    }

    [Fact]
    public void StrictBoolEnumAndFiniteDoubleValidationHelpersEnforceDomainRules()
    {
        Assert.True(DslMathValidation.TryReadStrictBool(0m, out bool b0) && !b0);
        Assert.True(DslMathValidation.TryReadStrictBool(1m, out bool b1) && b1);
        Assert.False(DslMathValidation.TryReadStrictBool(-1m, out _));
        Assert.False(DslMathValidation.TryReadStrictBool(0.5m, out _));
        Assert.False(DslMathValidation.TryReadStrictBool(2m, out _));

        Assert.True(DslMathValidation.TryReadEnumInt((int)PriceType.Close, typeof(PriceType), out int enumVal) && enumVal == (int)PriceType.Close);
        Assert.False(DslMathValidation.TryReadEnumInt(9999m, typeof(PriceType), out _));
        Assert.False(DslMathValidation.TryReadEnumInt(1.5m, typeof(PriceType), out _));
        Assert.False(DslMathValidation.TryReadEnumInt(0m, typeof(int), out _));

        Assert.True(DslMathValidation.TryReadFiniteDoubleInRange(0.85m, 0.01, 1.0, out double dbl) && Math.Abs(dbl - 0.85) < 1e-12);
        Assert.False(DslMathValidation.TryReadFiniteDoubleInRange(0.0m, 0.01, 1.0, out _));
        Assert.False(DslMathValidation.TryReadFiniteDoubleInRange(1.5m, 0.01, 1.0, out _));
    }

    [Fact]
    public void OnlyRowsThatReadHighLowAndCloseCarryTheValidityCheck()
    {
        Assert.Equal(
            new[]
            {
                "acceleration_oscillator", "adl", "adx", "adxr", "anchored_vwap", "aroon", "atr",
                "awesome_oscillator", "bop",
                "candle_advance_block", "candle_bearish_abandoned_baby", "candle_bearish_breakaway", "candle_bearish_engulfing", "candle_bearish_gap_three_methods", "candle_bearish_harami", "candle_bearish_kicking",
                "candle_bearish_marubozu", "candle_bearish_side_by_side_white_lines", "candle_bearish_tasuki_gap", "candle_bearish_three_line_strike", "candle_bullish_abandoned_baby",
                "candle_bullish_breakaway", "candle_bullish_engulfing", "candle_bullish_gap_three_methods", "candle_bullish_harami", "candle_bullish_kicking",
                "candle_bullish_marubozu", "candle_bullish_side_by_side_white_lines", "candle_bullish_tasuki_gap", "candle_bullish_three_line_strike",
                "candle_concealing_baby_swallow", "candle_cross_doji", "candle_dark_cloud_cover", "candle_deliberation",
                "candle_dragonfly_doji", "candle_evening_star", "candle_falling_three_methods", "candle_gravestone_doji", "candle_hammer",
                "candle_hanging_man", "candle_homing_pigeon", "candle_identical_three_crows", "candle_inverted_hammer",
                "candle_ladder_bottom", "candle_mat_hold", "candle_morning_star", "candle_piercing_line", "candle_rising_three_methods",
                "candle_shooting_star", "candle_stick_sandwich", "candle_three_black_crows", "candle_three_white_soldiers",
                "cci", "chaikin_oscillator", "chaikin_volatility",
                "chandelier_exit", "choppiness_index", "classic_pivot_points", "cmf", "darvas_box_signal", "de_marker",
                "dmi", "donchian", "elder_ray", "elliott_wave_corrective", "elliott_wave_impulse", "eom", "expected_move", "fisher_transform",
                "frama", "garman_klass_volatility", "granville_buy_signal", "granville_law", "granville_sell_signal", "har_rv",
                "harmonic_bat", "harmonic_butterfly", "harmonic_gartley", "ichimoku", "kagi", "keltner", "kvo",
                "market_structure_bos", "market_structure_choch", "market_structure_hh_hl", "market_structure_ll_lh",
                "mass_index", "mfi", "murrey_math",
                "natr", "parabolic_sar", "parkinson_volatility", "pattern_double_top_bottom", "pattern_flag", "pattern_head_and_shoulders", "pivot_points_advanced", "point_and_figure", "polar_amplitude_ratio", "prime_number_bands",
                "prime_number_oscillator", "qstick", "renko", "rogers_satchell_volatility", "rolling_vwap", "rvi", "smc_breaker_block", "smc_fair_value_gap", "smc_inversion_fvg", "smc_liquidity_sweep", "smc_market_structure_shift", "smc_order_block", "smi", "ssa_squeeze", "stoch", "super_trend",
                "three_line_break", "true_high", "true_low", "true_range", "ultimate_oscillator", "volume_profile_levels", "vortex",
                "vortex_signal", "vwap", "williams_vix_fix", "willr", "yang_zhang_volatility",
            },
            DslIndicatorBindingCatalog.Rows.Where(row => row.HasHighLowCloseInputs).Select(row => row.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void OnlyRowsThatReadOpenHighLowAndCloseCarryTheOpenValidityCheck()
    {
        Assert.Equal(
            new[]
            {
                "bop",
                "candle_advance_block", "candle_bearish_abandoned_baby", "candle_bearish_breakaway", "candle_bearish_engulfing", "candle_bearish_gap_three_methods", "candle_bearish_harami", "candle_bearish_kicking",
                "candle_bearish_marubozu", "candle_bearish_side_by_side_white_lines", "candle_bearish_tasuki_gap", "candle_bearish_three_line_strike", "candle_bullish_abandoned_baby",
                "candle_bullish_breakaway", "candle_bullish_engulfing", "candle_bullish_gap_three_methods", "candle_bullish_harami", "candle_bullish_kicking",
                "candle_bullish_marubozu", "candle_bullish_side_by_side_white_lines", "candle_bullish_tasuki_gap", "candle_bullish_three_line_strike",
                "candle_concealing_baby_swallow", "candle_cross_doji", "candle_dark_cloud_cover", "candle_deliberation",
                "candle_dragonfly_doji", "candle_evening_star", "candle_falling_three_methods", "candle_gravestone_doji", "candle_hammer",
                "candle_hanging_man", "candle_homing_pigeon", "candle_identical_three_crows", "candle_inverted_hammer",
                "candle_ladder_bottom", "candle_mat_hold", "candle_morning_star", "candle_piercing_line", "candle_rising_three_methods",
                "candle_shooting_star", "candle_stick_sandwich", "candle_three_black_crows", "candle_three_white_soldiers",
                "elliott_wave_corrective", "elliott_wave_impulse",
                "garman_klass_volatility", "granville_buy_signal", "granville_sell_signal", "har_rv",
                "harmonic_bat", "harmonic_butterfly", "harmonic_gartley",
                "market_structure_bos", "market_structure_choch", "market_structure_hh_hl", "market_structure_ll_lh",
                "pattern_double_top_bottom", "pattern_flag", "pattern_head_and_shoulders",
                "qstick", "rogers_satchell_volatility", "rvi", "smc_breaker_block", "smc_fair_value_gap", "smc_inversion_fvg", "smc_liquidity_sweep", "smc_market_structure_shift", "smc_order_block", "yang_zhang_volatility",
            },
            DslIndicatorBindingCatalog.Rows.Where(row => row.HasOpenHighLowCloseInputs).Select(row => row.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [MemberData(nameof(OpenHighLowCloseRowIds))]
    public void AnInvalidOpenBarAtAnyPositionIsADomainErrorBeforeBudget(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        string call = FullCall(row, "0");
        (decimal Open, decimal High, decimal Low, decimal Close)[] invalidOpenBars =
        {
            (9.5m, 12m, 10m, 11m),
            (12.5m, 12m, 10m, 11m),
            (-3.5m, -1m, -3m, -2m),
            (-0.5m, -1m, -3m, -2m),
        };

        foreach ((decimal o, decimal h, decimal l, decimal c) in invalidOpenBars)
        {
            foreach (int index in new[] { 0, BarCount / 2, BarCount - 1 })
            {
                IndicatorTestBars valid = CalculatorIndicatorTestSupport.Generate(BarCount);
                decimal[] open = (decimal[])valid.Open.Clone();
                decimal[] high = (decimal[])valid.High.Clone();
                decimal[] low = (decimal[])valid.Low.Clone();
                decimal[] close = (decimal[])valid.Close.Clone();
                open[index] = o;
                high[index] = h;
                low[index] = l;
                close[index] = c;
                AssertDomainError(Eval(call, high, low, close, open: open), row.FunctionName);
            }
        }

        IndicatorTestBars budgetBars = CalculatorIndicatorTestSupport.Generate(BarCount);
        decimal[] budgetOpen = (decimal[])budgetBars.Open.Clone();
        budgetOpen[BarCount - 1] = budgetBars.High[BarCount - 1] + 1m;
        var tinyBudget = new CalculatorLimits { MaxExecutionOps = 40 };
        AssertDomainError(Eval(call, budgetBars.High, budgetBars.Low, budgetBars.Close, tinyBudget, budgetOpen), row.FunctionName);
    }

    [Theory]
    [MemberData(nameof(OpenHighLowCloseRowIds))]
    public void ValidOpenBoundaryBarsAreAcceptedAndMatchTheBridge(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        string call = FullCall(row, DistinctiveFill.ToString(CultureInfo.InvariantCulture));
        (decimal Open, decimal High, decimal Low, decimal Close)[] validOpenBars =
        {
            (10m, 12m, 10m, 11m),
            (12m, 12m, 10m, 11m),
            (-3m, -1m, -3m, -2m),
            (0m, 0m, 0m, 0m),
        };

        foreach ((decimal o, decimal h, decimal l, decimal c) in validOpenBars)
        {
            IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(BarCount);
            decimal[] open = (decimal[])bars.Open.Clone();
            decimal[] high = (decimal[])bars.High.Clone();
            decimal[] low = (decimal[])bars.Low.Clone();
            decimal[] close = (decimal[])bars.Close.Clone();
            int index = BarCount / 2;
            open[index] = o;
            high[index] = h;
            low[index] = l;
            close[index] = c;

            ExpressionCalculator.CalculatorBatchResult result = Eval(call, high, low, close, open: open);
            Assert.True(result.IsOk, $"{row.FunctionName} ({o},{h},{l},{c}): {result.Error?.Code}");
            var expectedBars = new IndicatorTestBars(open, high, low, close, Enumerable.Repeat(1000m, BarCount).ToArray());
            Assert.Equal(
                CalculatorIndicatorTestSupport.RunBridge(row, expectedBars, Array.Empty<decimal>(), 0, DistinctiveFill),
                result.ArrayValues!.ToArray());
        }
    }

    [Fact]
    public void Wave5BoolEnumAndDoublePreChecksAreEnforcedThroughDsl()
    {
        // Strict Bool (0/1 only).
        AssertDomainError(EvalSeries("ind_garman_klass_volatility(o, h, l, c, -1, 10, 2)"), "ind_garman_klass_volatility");
        AssertDomainError(EvalSeries("ind_garman_klass_volatility(o, h, l, c, -1, 10, 0.5)"), "ind_garman_klass_volatility");
        AssertDomainError(EvalSeries("ind_standard_deviation(c, -1, 10, -1)"), "ind_standard_deviation");
        Assert.True(EvalSeries("ind_garman_klass_volatility(o, h, l, c, -1, 10, 1, 252)").IsOk);

        // Enum MovingAverageType (0..12).
        AssertDomainError(EvalSeries("ind_ma_deviation_rate(c, -1, 10, -1)"), "ind_ma_deviation_rate");
        AssertDomainError(EvalSeries("ind_ma_deviation_rate(c, -1, 10, 13)"), "ind_ma_deviation_rate");
        AssertDomainError(EvalSeries("ind_ma_deviation_rate(c, -1, 10, 1.5)"), "ind_ma_deviation_rate");
        Assert.True(EvalSeries("ind_ma_deviation_rate(c, -1, 10, 0)").IsOk);
        Assert.True(EvalSeries("ind_ma_deviation_rate(c, -1, 10, 12)").IsOk);

        // Double range bounds.
        AssertDomainError(EvalSeries("ind_alma(c, -1, 9, 0, 6)"), "ind_alma");
        AssertDomainError(EvalSeries("ind_alma(c, -1, 9, 1.01, 6)"), "ind_alma");
        AssertDomainError(EvalSeries("ind_alma(c, -1, 9, 0.85, 0.99)"), "ind_alma");
        Assert.True(EvalSeries("ind_alma(c, -1, 9, 0.01, 1.0)").IsOk);

        // W5-3 & W5-4: ConfidenceLevel < 1 on cvar/var, DetrendMode (0..2) on hilbert_trendline, and Hilbert order constraints.
        AssertDomainError(EvalSeries("ind_cvar(c, -1, 20, 1.0)"), "ind_cvar");
        AssertDomainError(EvalSeries("ind_var(c, -1, 20, 1.0)"), "ind_var");
        Assert.True(EvalSeries("ind_cvar(c, -1, 20, 0.999)").IsOk);
        AssertDomainError(EvalSeries("ind_hilbert_trendline(c, -1, 14, 6, 50, 0.1, 3.0, 3)"), "ind_hilbert_trendline");
        Assert.True(EvalSeries("ind_hilbert_trendline(c, -1, 14, 6, 50, 0.1, 3.0, 2)").IsOk);
        AssertDomainError(EvalSeries("ind_hilbert_sine(c, -1, 14, 25, 25)"), "ind_hilbert_sine");
        AssertDomainError(EvalSeries("ind_hilbert_transform(c, -1, 14, 25, 25)"), "ind_hilbert_transform");
        AssertDomainError(EvalSeries("ind_hilbert_trendline(c, -1, 14, 25, 25)"), "ind_hilbert_trendline");
        AssertDomainError(EvalSeries("ind_hilbert_sine(c, -1, 5, 6, 50)"), "ind_hilbert_sine");
        Assert.True(EvalSeries("ind_hilbert_sine(c, -1, 14, 6, 50, 0.1, 3.0, 2)").IsOk);
        Assert.True(EvalSeries("ind_hilbert_transform(c, -1, 14, 6, 50, 0.1, 3.0, 2)").IsOk);

        // W6-1 & W6-2: AnchorIndex, PivotType enum (0..3), ChartSizingMode enum (0..2), ReversalBoxes/ReversalBricks, NumberOfLines.
        AssertDomainError(EvalSeries("ind_anchored_vwap(h, l, c, v, -1, -1)"), "ind_anchored_vwap");
        AssertDomainError(EvalSeries("ind_pivot_points_advanced(h, l, c, -1, 4)"), "ind_pivot_points_advanced");
        Assert.True(EvalSeries("ind_pivot_points_advanced(h, l, c, -1, 3, 6)").IsOk);
        AssertDomainError(EvalSeries("ind_kagi(h, l, c, -1, 3)"), "ind_kagi");
        AssertDomainError(EvalSeries("ind_point_and_figure(h, l, c, -1, 0, 0)"), "ind_point_and_figure");
        AssertDomainError(EvalSeries("ind_point_and_figure(h, l, c, -1, 0, 1, 11)"), "ind_point_and_figure");
        AssertDomainError(EvalSeries("ind_renko(h, l, c, -1, 0, 1, 0)"), "ind_renko");
        AssertDomainError(EvalSeries("ind_three_line_break(h, l, c, -1, 0)"), "ind_three_line_break");
        Assert.True(EvalSeries("ind_kagi(h, l, c, -1, 2, 1.0, 14, 1)").IsOk);
        Assert.True(EvalSeries("ind_three_line_break(h, l, c, -1, 3, 0, 1)").IsOk);

        // W6-3 & W6-4: LeadSineShiftDegrees range, SsaRankSelectionMethod/SsaDetrendMode/SsaResidualBandSigmaMode enums, and SSASNR threshold order.
        AssertDomainError(EvalSeries("ind_ifft_instantaneous_phase(c, -1, 64, 181)"), "ind_ifft_instantaneous_phase");
        AssertDomainError(EvalSeries("ind_ssa(c, -1, 64, 20, 2, 0, 3)"), "ind_ssa");
        AssertDomainError(EvalSeries("ind_ssa_entropy(c, -1, 64, 20, 3)"), "ind_ssa_entropy");
        AssertDomainError(EvalSeries("ind_ssa_residual_band(c, -1, 64, 20, 2, 2.0, 2)"), "ind_ssa_residual_band");
        AssertDomainError(EvalSeries("ind_ssa_snr(c, -1, 64, 20, 2, 10, 11)"), "ind_ssa_snr");
        Assert.True(EvalSeries("ind_ssa_snr(c, -1, 64, 20, 2, 10, 10, 3)").IsOk);

        // W6-5 & W6-6: AdaptiveRSI MinPeriod <= MaxPeriod, Autocorrelation MinLag < MaxLag + CalculationMode, HilbertTrendMode MinPeriod < MaxPeriod + DetrendMode, SSAAnomaly DetrendMethod, and Alpha/ToleranceMultiplier ranges.
        AssertDomainError(EvalSeries("ind_adaptive_rsi(c, -1, 64, 14, 30, 20)"), "ind_adaptive_rsi");
        Assert.True(EvalSeries("ind_adaptive_rsi(c, -1, 64, 14, 20, 20, 1)").IsOk);
        AssertDomainError(EvalSeries("ind_autocorrelation(c, -1, 30, 0, 20, 20)"), "ind_autocorrelation");
        AssertDomainError(EvalSeries("ind_autocorrelation(c, -1, 30, 0, 5, 50, 2)"), "ind_autocorrelation");
        Assert.True(EvalSeries("ind_autocorrelation(c, -1, 30, 2, 5, 50, 1, 0)").IsOk);
        AssertDomainError(EvalSeries("ind_hilbert_trend_mode(c, -1, 14, 25, 25)"), "ind_hilbert_trend_mode");
        AssertDomainError(EvalSeries("ind_hilbert_trend_mode(c, -1, 14, 6, 50, 10, 15, 3)"), "ind_hilbert_trend_mode");
        AssertDomainError(EvalSeries("ind_pacf(c, -1, 50, 1, 2)"), "ind_pacf");
        AssertDomainError(EvalSeries("ind_ssa_anomaly(c, -1, 40, 15, 2, 1, 3)"), "ind_ssa_anomaly");
        AssertDomainError(EvalSeries("ind_entropy(c, -1, 30, 10, 3, 2, 1.5)"), "ind_entropy");
        AssertDomainError(EvalSeries("ind_jarque_bera(c, -1, 60, 0.25, 1)"), "ind_jarque_bera");
        AssertDomainError(EvalSeries("ind_ljung_box_q(c, -1, 60, 10, 0.0005)"), "ind_ljung_box_q");
        AssertDomainError(EvalSeries("ind_kl_divergence(c, -1, 20, 60, 2)"), "ind_kl_divergence");
        AssertDomainError(EvalSeries("ind_kl_divergence(c, -1, 20, 60, 1, 3)"), "ind_kl_divergence");
        AssertDomainError(EvalSeries("ind_one_sample_t_test(c, -1, 30, 0, 1.5)"), "ind_one_sample_t_test");
        AssertDomainError(EvalSeries("ind_structural_dtw(c, -1, 14, 14, -2)"), "ind_structural_dtw");
        AssertDomainError(EvalSeries("ind_arima(c, -1, 6)"), "ind_arima");
        AssertDomainError(EvalSeries("ind_arima(c, -1, 5, 2, 2, 10)"), "ind_arima");
        AssertDomainError(EvalSeries("ind_bocpd(c, -1, 5.0)"), "ind_bocpd");
        AssertDomainError(EvalSeries("ind_egarch(c, -1, 250, 20, 4)"), "ind_egarch");
        AssertDomainError(EvalSeries("ind_garch11(c, -1, 250, 20, 1000, 2)"), "ind_garch11");
        AssertDomainError(EvalSeries("ind_har_rv(o, h, l, c, -1, 60, 3)"), "ind_har_rv");
        Assert.True(EvalSeries("ind_har_rv(o, h, l, c, -1, 60, 2, 1)").IsOk);
        AssertDomainError(EvalSeries("ind_hidden_markov_model(c, -1, 4)"), "ind_hidden_markov_model");
        AssertDomainError(EvalSeries("ind_hidden_markov_model(c, -1, 2, 100, 30, 0.1)"), "ind_hidden_markov_model");
        AssertDomainError(EvalSeries("ind_nonlinear_regression(c, -1, 30, 4)"), "ind_nonlinear_regression");
        AssertDomainError(EvalSeries("ind_polynomial_regression(c, -1, 30, 7)"), "ind_polynomial_regression");
        AssertDomainError(EvalSeries("ind_theil_sen_regression(c, -1, 20, -0.5)"), "ind_theil_sen_regression");
        AssertDomainError(EvalSeries("ind_theil_sen_regression(c, -1, 20, 2.0, 2)"), "ind_theil_sen_regression");
        AssertDomainError(EvalSeries("ind_kst(c, -1, 0)"), "ind_kst");
        AssertDomainError(EvalSeries("ind_granville_law(h, l, c, -1, 4)"), "ind_granville_law");
        AssertDomainError(EvalSeries("ind_granville_law(h, l, c, -1, 20, 5, 0.5)"), "ind_granville_law");
        AssertDomainError(EvalSeries("ind_volume_profile_levels(h, l, c, v, -1, 20, 4)"), "ind_volume_profile_levels");
        Assert.True(EvalSeries("ind_nonlinear_regression(c, -1, 15, 3, 2)").IsOk);
        Assert.True(EvalSeries("ind_volume_profile_levels(h, l, c, v, -1, 20, 10, 2)").IsOk);

        // W7B-1: GranvilleBuy/Sell & MarketStructure parameter range bounds.
        AssertDomainError(EvalSeries("ind_granville_buy_signal(o, h, l, c, -1, 4)"), "ind_granville_buy_signal");
        AssertDomainError(EvalSeries("ind_granville_sell_signal(o, h, l, c, -1, 20, 1)"), "ind_granville_sell_signal");
        Assert.True(EvalSeries("ind_granville_buy_signal(o, h, l, c, -1, 15, 3, 5)").IsOk);
        AssertDomainError(EvalSeries("ind_market_structure_bos(o, h, l, c, -1, 0.4)"), "ind_market_structure_bos");
        AssertDomainError(EvalSeries("ind_market_structure_choch(o, h, l, c, -1, 5.0, -0.1)"), "ind_market_structure_choch");
        Assert.True(EvalSeries("ind_market_structure_bos(o, h, l, c, -1, 5.0, 1.5, 3)").IsOk);
        AssertDomainError(EvalSeries("ind_market_structure_hh_hl(o, h, l, c, -1, 3.0, 1.5, 10.5)"), "ind_market_structure_hh_hl");
        AssertDomainError(EvalSeries("ind_market_structure_ll_lh(o, h, l, c, -1, 31.0)"), "ind_market_structure_ll_lh");
        Assert.True(EvalSeries("ind_market_structure_ll_lh(o, h, l, c, -1, 3.0, 0.0, 0.0)").IsOk);

        // W7B-2 & W7B-3: Formations, Elliott Waves, Harmonics & SMC parameter range bounds.
        AssertDomainError(EvalSeries("ind_pattern_double_top_bottom(o, h, l, c, v, -1, 0.4)"), "ind_pattern_double_top_bottom");
        AssertDomainError(EvalSeries("ind_pattern_double_top_bottom(o, h, l, c, v, -1, 20.5)"), "ind_pattern_double_top_bottom");
        AssertDomainError(EvalSeries("ind_pattern_flag(o, h, l, c, v, -1, 1.9)"), "ind_pattern_flag");
        AssertDomainError(EvalSeries("ind_pattern_flag(o, h, l, c, v, -1, 51.0)"), "ind_pattern_flag");
        AssertDomainError(EvalSeries("ind_pattern_head_and_shoulders(o, h, l, c, v, -1, 0.4)"), "ind_pattern_head_and_shoulders");
        AssertDomainError(EvalSeries("ind_elliott_wave_corrective(o, h, l, c, -1, 0.4)"), "ind_elliott_wave_corrective");
        AssertDomainError(EvalSeries("ind_elliott_wave_impulse(o, h, l, c, -1, 5.0, 5.5)"), "ind_elliott_wave_impulse");
        AssertDomainError(EvalSeries("ind_harmonic_bat(o, h, l, c, -1, 0.4)"), "ind_harmonic_bat");
        AssertDomainError(EvalSeries("ind_harmonic_butterfly(o, h, l, c, -1, 2.0, 3.1)"), "ind_harmonic_butterfly");
        AssertDomainError(EvalSeries("ind_harmonic_gartley(o, h, l, c, -1, 21.0)"), "ind_harmonic_gartley");
        AssertDomainError(EvalSeries("ind_smc_market_structure_shift(o, h, l, c, -1, 5.0, 0.4)"), "ind_smc_market_structure_shift");
        AssertDomainError(EvalSeries("ind_smc_market_structure_shift(o, h, l, c, -1, 31.0)"), "ind_smc_market_structure_shift");
        AssertDomainError(EvalSeries("ind_smc_liquidity_sweep(o, h, l, c, -1, 5.0, 0)"), "ind_smc_liquidity_sweep");
        AssertDomainError(EvalSeries("ind_smc_liquidity_sweep(o, h, l, c, -1, 5.0, 6)"), "ind_smc_liquidity_sweep");

        // W7B-4: SMC Zones parameter range bounds & enum code checks.
        AssertDomainError(EvalSeries("ind_smc_order_block(o, h, l, c, -1, 0.4)"), "ind_smc_order_block");
        AssertDomainError(EvalSeries("ind_smc_order_block(o, h, l, c, -1, 5.0, 2)"), "ind_smc_order_block");
        AssertDomainError(EvalSeries("ind_smc_breaker_block(o, h, l, c, -1, 31.0)"), "ind_smc_breaker_block");
        AssertDomainError(EvalSeries("ind_smc_breaker_block(o, h, l, c, -1, 5.0, 2)"), "ind_smc_breaker_block");
        AssertDomainError(EvalSeries("ind_smc_fair_value_gap(o, h, l, c, -1, -0.1)"), "ind_smc_fair_value_gap");
        AssertDomainError(EvalSeries("ind_smc_fair_value_gap(o, h, l, c, -1, 0.20, 2)"), "ind_smc_fair_value_gap");
        AssertDomainError(EvalSeries("ind_smc_inversion_fvg(o, h, l, c, -1, 5.5)"), "ind_smc_inversion_fvg");
        AssertDomainError(EvalSeries("ind_smc_inversion_fvg(o, h, l, c, -1, 0.20, -1)"), "ind_smc_inversion_fvg");
    }

    private static ExpressionCalculator.CalculatorBatchResult EvalSeries(string expression, CalculatorLimits? limits = null)
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        return Eval(expression, bars.High, bars.Low, bars.Close, limits, bars.Open);
    }

    [Fact]
    public void MacdRequiresShortBelowLongOnTheDefaultCompletedParameters()
    {
        DslIndicatorBinding macd = CalculatorIndicatorTestSupport.Row("macd");
        DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(macd);
        decimal defaultShort = compiled.DefaultParameterValues[0];
        decimal defaultLong = compiled.DefaultParameterValues[1];
        Assert.Equal(new[] { 12m, 26m, 9m }, compiled.DefaultParameterValues);

        string Call(params decimal[] parameters)
            => $"ind_macd(c, 0{string.Concat(parameters.Select(p => ", " + p.ToString(CultureInfo.InvariantCulture)))})";

        // Rejected: the short period equals or exceeds the (possibly defaulted) long period.
        foreach (string expression in new[]
        {
            Call(defaultLong),
            Call(defaultLong + 4m),
            Call(12m, 12m),
            Call(13m, 12m),
            Call(12m, 12m, 9m),
            Call(30m, 26m, 9m),
        })
        {
            AssertDomainError(EvalSeries(expression), "ind_macd");
        }

        // Accepted: strictly below, with and without the optional parameters and the output selector.
        foreach (string expression in new[]
        {
            Call(),
            Call(defaultShort),
            Call(5m),
            Call(defaultLong - 1m),
            Call(12m, 13m),
            Call(5m, 13m, 4m),
            Call(5m, 13m, 4m, 2m),
        })
        {
            Assert.True(EvalSeries(expression).IsOk, expression);
        }
    }

    [Fact]
    public void AnOrderViolationIsRejectedBeforeTheBudgetAndEveryOutputIsChecked()
    {
        var tinyBudget = new CalculatorLimits { MaxExecutionOps = 40 };
        AssertDomainError(EvalSeries("ind_macd(c, 0, 26)", tinyBudget), "ind_macd");

        for (int output = 0; output < 3; output++)
        {
            AssertDomainError(EvalSeries($"ind_macd(c, 0, 26, 26, 9, {output})"), "ind_macd");
        }
    }

    [Fact]
    public void SchaffTrendCycleRequiresShortBelowLong()
    {
        DslIndicatorBinding stc = CalculatorIndicatorTestSupport.Row("schaff_trend_cycle");
        DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(stc);
        Assert.Equal(new[] { 10m, 23m, 50m, 3m }, compiled.DefaultParameterValues);

        // Rejected when shortPeriod >= longPeriod (default longPeriod = 50).
        AssertDomainError(EvalSeries("ind_schaff_trend_cycle(c, -1, 10, 50)"), "ind_schaff_trend_cycle");
        AssertDomainError(EvalSeries("ind_schaff_trend_cycle(c, -1, 10, 55)"), "ind_schaff_trend_cycle");
        AssertDomainError(EvalSeries("ind_schaff_trend_cycle(c, -1, 10, 12, 12, 3)"), "ind_schaff_trend_cycle");
        AssertDomainError(EvalSeries("ind_schaff_trend_cycle(c, -1, 10, 15, 12, 3)"), "ind_schaff_trend_cycle");

        // Accepted when shortPeriod < longPeriod.
        Assert.True(EvalSeries("ind_schaff_trend_cycle(c, -1)").IsOk);
        Assert.True(EvalSeries("ind_schaff_trend_cycle(c, -1, 6, 5, 13, 4)").IsOk);
    }

    [Fact]
    public void MesaAndPolarOrderConstraintsAreEnforced()
    {
        // MESA: 0 < slowLimit <= fastLimit <= 1 (equality allowed).
        AssertDomainError(EvalSeries("ind_mesa(c, -1, 0.2, 0.25)"), "ind_mesa");
        AssertDomainError(EvalSeries("ind_mesa(c, -1, 0.04)"), "ind_mesa"); // 0.04 < default slowLimit 0.05
        Assert.True(EvalSeries("ind_mesa(c, -1, 0.2, 0.2)").IsOk);
        Assert.True(EvalSeries("ind_mesa(c, -1, 0.5, 0.05, 1)").IsOk);

        // Polar cycles & phase: minPeriod < maxPeriod (strict) and minPeriod <= defaultPeriod <= maxPeriod.
        AssertDomainError(EvalSeries("ind_polar_cycle_angular_frequency(c, -1, 20, 25, 25)"), "ind_polar_cycle_angular_frequency");
        AssertDomainError(EvalSeries("ind_polar_cycle_angular_frequency(c, -1, 20, 30, 20)"), "ind_polar_cycle_angular_frequency");
        AssertDomainError(EvalSeries("ind_polar_phase(c, -1, 20, 25, 25)"), "ind_polar_phase");
        AssertDomainError(EvalSeries("ind_polar_phase(c, -1, 5, 6, 50)"), "ind_polar_phase");
        Assert.True(EvalSeries("ind_polar_phase(c, -1, 14, 6, 50, 0.1, 3.0, 3)").IsOk);

        // PolarAmplitudeRatio: minPeriod < maxPeriod and minPeriod <= defaultPeriod <= maxPeriod.
        AssertDomainError(EvalSeries("ind_polar_amplitude_ratio(h, l, c, -1, 14, 20, 25, 25)"), "ind_polar_amplitude_ratio");
        AssertDomainError(EvalSeries("ind_polar_amplitude_ratio(h, l, c, -1, 14, 20, 30, 20)"), "ind_polar_amplitude_ratio");
        AssertDomainError(EvalSeries("ind_polar_amplitude_ratio(h, l, c, -1, 14, 5, 6, 50)"), "ind_polar_amplitude_ratio");
        Assert.True(EvalSeries("ind_polar_amplitude_ratio(h, l, c, -1, 7, 16, 8, 40)").IsOk);
    }

    [Fact]
    public void ParabolicSarRequiresStartAtMostMax()
    {
        // Q-B4: AccelerationStart <= AccelerationMax (equality allowed).
        AssertDomainError(EvalSeries("ind_parabolic_sar(h, l, c, -1, 0.25)"), "ind_parabolic_sar"); // 0.25 > default max 0.2
        AssertDomainError(EvalSeries("ind_parabolic_sar(h, l, c, -1, 0.15, 0.02, 0.1)"), "ind_parabolic_sar");
        Assert.True(EvalSeries("ind_parabolic_sar(h, l, c, -1, 0.1, 0.02, 0.1)").IsOk);
        Assert.True(EvalSeries("ind_parabolic_sar(h, l, c, -1, 0.1, 0.02, 0.1, 1)").IsOk);
    }

    [Fact]
    public void ExpectedRowsDeclareOrderConstraintsAndIndicesAreValid()
    {
        foreach (DslIndicatorBinding row in DslIndicatorBindingCatalog.Rows)
        {
            Assert.Null(DslIndicatorBridge.GetCompiled(row).Error);
            bool expectedOrderConstraint = row.Id is "macd" or "schaff_trend_cycle" or "mesa"
                or "polar_cycle_angular_frequency" or "polar_phase" or "polar_amplitude_ratio" or "parabolic_sar"
                or "hilbert_sine" or "hilbert_transform" or "hilbert_trendline" or "ssa_snr"
                or "adaptive_rsi" or "autocorrelation" or "hilbert_trend_mode";
            Assert.Equal(expectedOrderConstraint, row.OrderConstraint is not null);
        }

        DslIndicatorParameterOrder macdOrder = CalculatorIndicatorTestSupport.Row("macd").OrderConstraint!.Value;
        Assert.Equal("ShortPeriod", CalculatorIndicatorTestSupport.Row("macd").Parameters[macdOrder.LessIndex].PropertyName);
        Assert.Equal("LongPeriod", CalculatorIndicatorTestSupport.Row("macd").Parameters[macdOrder.GreaterIndex].PropertyName);

        DslIndicatorParameterOrder stcOrder = CalculatorIndicatorTestSupport.Row("schaff_trend_cycle").OrderConstraint!.Value;
        Assert.Equal("ShortPeriod", CalculatorIndicatorTestSupport.Row("schaff_trend_cycle").Parameters[stcOrder.LessIndex].PropertyName);
        Assert.Equal("LongPeriod", CalculatorIndicatorTestSupport.Row("schaff_trend_cycle").Parameters[stcOrder.GreaterIndex].PropertyName);

        DslIndicatorParameterOrder mesaOrder = CalculatorIndicatorTestSupport.Row("mesa").OrderConstraint!.Value;
        Assert.Equal("SlowLimit", CalculatorIndicatorTestSupport.Row("mesa").Parameters[mesaOrder.LessIndex].PropertyName);
        Assert.Equal("FastLimit", CalculatorIndicatorTestSupport.Row("mesa").Parameters[mesaOrder.GreaterIndex].PropertyName);
        Assert.True(mesaOrder.AllowEqual);

        DslIndicatorParameterOrder psarOrder = CalculatorIndicatorTestSupport.Row("parabolic_sar").OrderConstraint!.Value;
        Assert.Equal("AccelerationStart", CalculatorIndicatorTestSupport.Row("parabolic_sar").Parameters[psarOrder.LessIndex].PropertyName);
        Assert.Equal("AccelerationMax", CalculatorIndicatorTestSupport.Row("parabolic_sar").Parameters[psarOrder.GreaterIndex].PropertyName);
        Assert.True(psarOrder.AllowEqual);

        foreach (string polarId in new[] { "polar_cycle_angular_frequency", "polar_phase", "polar_amplitude_ratio", "hilbert_sine", "hilbert_transform", "hilbert_trendline", "hilbert_trend_mode" })
        {
            DslIndicatorParameterOrder polarOrder = CalculatorIndicatorTestSupport.Row(polarId).OrderConstraint!.Value;
            Assert.Equal("MinPeriod", CalculatorIndicatorTestSupport.Row(polarId).Parameters[polarOrder.LessIndex].PropertyName);
            Assert.Equal("MaxPeriod", CalculatorIndicatorTestSupport.Row(polarId).Parameters[polarOrder.GreaterIndex].PropertyName);
        }

        DslIndicatorParameterOrder arOrder = CalculatorIndicatorTestSupport.Row("adaptive_rsi").OrderConstraint!.Value;
        Assert.Equal("MinPeriod", CalculatorIndicatorTestSupport.Row("adaptive_rsi").Parameters[arOrder.LessIndex].PropertyName);
        Assert.Equal("MaxPeriod", CalculatorIndicatorTestSupport.Row("adaptive_rsi").Parameters[arOrder.GreaterIndex].PropertyName);
        Assert.True(arOrder.AllowEqual);

        DslIndicatorParameterOrder acfOrder = CalculatorIndicatorTestSupport.Row("autocorrelation").OrderConstraint!.Value;
        Assert.Equal("MinLag", CalculatorIndicatorTestSupport.Row("autocorrelation").Parameters[acfOrder.LessIndex].PropertyName);
        Assert.Equal("MaxLag", CalculatorIndicatorTestSupport.Row("autocorrelation").Parameters[acfOrder.GreaterIndex].PropertyName);
        Assert.False(acfOrder.AllowEqual);
    }

    [Fact]
    public void OtherRowsAreNeverRejectedByTheOrderCheck()
    {
        foreach (DslIndicatorBinding row in DslIndicatorBindingCatalog.Rows.Where(row => row.OrderConstraint is null))
        {
            Assert.True(DslIndicatorBridge.TryValidateParameterOrder(row, CalculatorIndicatorTestSupport.OverridesOf(row)));
            Assert.True(DslIndicatorBridge.TryValidateParameterOrder(row, ReadOnlySpan<decimal>.Empty));
        }
    }
}
