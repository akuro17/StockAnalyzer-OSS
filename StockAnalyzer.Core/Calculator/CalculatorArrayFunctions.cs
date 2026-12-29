using System;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Calculator;

internal readonly record struct DslValue(decimal Scalar, DslArrayHandle Array, bool IsArray)
{
    public static DslValue FromScalar(decimal value) => new(value == 0m ? 0m : value, default, false);

    public static DslValue FromArray(DslArrayHandle handle) => new(0m, handle, true);
}

internal readonly record struct DslEvalOutcome(DslValue Value, CalculatorError? Error)
{
    public static DslEvalOutcome Ok(decimal value) => new(DslValue.FromScalar(value), null);

    public static DslEvalOutcome OkArray(DslArrayHandle handle) => new(DslValue.FromArray(handle), null);

    public static DslEvalOutcome Fail(CalculatorErrorCode code, int position, string message, string? token = null)
        => new(default, new CalculatorError(code, position, message, token));

    public static DslEvalOutcome ArrayArenaExceeded(
        int position,
        string? functionName,
        int requested,
        in DslArrayArena arena)
    {
        string message;
        if (requested < 0 || requested > arena.EffectiveMaxArrayLength)
        {
            message = string.IsNullOrEmpty(functionName)
                ? FormattableString.Invariant(
                    $"Array arena budget exceeded (requested={requested}, maxArrayLength={arena.EffectiveMaxArrayLength}).")
                : FormattableString.Invariant(
                    $"Array arena budget exceeded in '{functionName}' (requested={requested}, maxArrayLength={arena.EffectiveMaxArrayLength}).");
        }
        else
        {
            message = string.IsNullOrEmpty(functionName)
                ? FormattableString.Invariant(
                    $"Array arena budget exceeded (used={arena.Cursor}, requested={requested}, limit={arena.Capacity}; shared across batch).")
                : FormattableString.Invariant(
                    $"Array arena budget exceeded in '{functionName}' (used={arena.Cursor}, requested={requested}, limit={arena.Capacity}; shared across batch).");
        }

        return Fail(CalculatorErrorCode.BudgetExceeded, position, message, functionName);
    }
}

/// <summary>
/// Evaluator dispatch for 1D array operations (<c>arr_len</c>, <c>arr_get</c>, <c>arr_slice</c>,
/// <c>arr_window</c>, <c>arr_zip_add</c>, <c>arr_zip_mul</c>), bit-flag inspection (<c>has_flag</c>),
/// and array-argument lowering for existing variadic and statistical functions.
/// </summary>
internal static partial class CalculatorArrayFunctions
{
    public static bool IsArrayOperation(string name) => name is
        "arr_len" or
        "arr_get" or
        "arr_slice" or
        "arr_window" or
        "arr_zip_add" or
        "arr_zip_mul" or
        "has_flag";

    public static bool TryEvaluate(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslArrayArena arena,
        out DslEvalOutcome outcome)
    {
        switch (name)
        {
            case "arr_len":
                outcome = EvaluateLength(position, args[0], in arena);
                return true;

            case "arr_get":
                outcome = EvaluateGet(position, args[0], args[1], in arena);
                return true;

            case "arr_slice":
                outcome = EvaluateSlice(position, args[0], args[1], args[2], ref arena);
                return true;

            case "arr_window":
                outcome = EvaluateWindow(position, args[0], args[1], ref arena);
                return true;

            case "arr_zip_add":
                outcome = EvaluateZip(position, name, args[0], args[1], isMultiply: false, ref arena);
                return true;

            case "arr_zip_mul":
                outcome = EvaluateZip(position, name, args[0], args[1], isMultiply: true, ref arena);
                return true;

            case "has_flag":
                outcome = EvaluateHasFlag(position, args[0], args[1]);
                return true;

            case "solve_cubic":
            case "solve_quartic":
                outcome = EvaluatePolynomialRoots(position, name, args, ref arena);
                return true;

            case "arr_zip_sub":
                outcome = EvaluateCheckedZip(position, name, args[0], args[1], divide: false, ref arena);
                return true;

            case "arr_zip_div":
                outcome = EvaluateCheckedZip(position, name, args[0], args[1], divide: true, ref arena);
                return true;

            case "arr_scale":
                outcome = EvaluateScale(position, name, args[0], args[1], ref arena);
                return true;

            case "arr_cumsum":
            case "arr_cumprod":
                outcome = EvaluateCumulative(position, name, args[0], product: name == "arr_cumprod", ref arena);
                return true;

            case "arr_sort":
            case "arr_rank":
                outcome = EvaluateSortOrRank(position, name, args, ref arena);
                return true;

            case "arr_argmax":
            case "arr_argmin":
                outcome = EvaluateArgExtreme(position, name, args[0], findMax: name == "arr_argmax", in arena);
                return true;

            case "linspace":
                outcome = EvaluateLinspace(position, name, args, ref arena);
                return true;

            case "arange":
                outcome = EvaluateArange(position, name, args, ref arena);
                return true;

            case "arr_zeros":
            case "arr_ones":
            case "arr_fill":
                outcome = EvaluateArrayFill(position, name, args, ref arena);
                return true;

            case "mat_eye":
                outcome = EvaluateMatEye(position, name, args[0], ref arena);
                return true;

            case "mat_diag":
                outcome = EvaluateMatDiag(position, name, args[0], ref arena);
                return true;

            case "arr_concat":
                outcome = EvaluateArrayConcat(position, name, args[0], args[1], ref arena);
                return true;

            case "arr_reverse":
                outcome = EvaluateArrayReverse(position, name, args[0], ref arena);
                return true;

            case "arr_unique":
                outcome = EvaluateArrayUnique(position, name, args[0], ref arena);
                return true;

            case "arr_clip":
                outcome = EvaluateArrayClip(position, name, args, ref arena);
                return true;

            case "arr_add_scalar":
                outcome = EvaluateArrayAddScalar(position, name, args[0], args[1], ref arena);
                return true;

            case "arr_set":
                outcome = EvaluateArraySet(position, args[0], args[1], args[2], ref arena);
                return true;

            case "arr_take":
                outcome = EvaluateArrayTake(position, args[0], args[1], ref arena);
                return true;

            case "arr_shift":
                outcome = EvaluateArrayShift(position, args[0], args[1], args[2], ref arena);
                return true;

            case "arr_where":
                outcome = EvaluateArrayWhere(position, args[0], args[1], args[2], ref arena);
                return true;

            default:
                outcome = default;
                return false;
        }
    }

    public static bool AcceptsSingleArrayArgument(string name) => name is
        "min" or
        "max" or
        "sum" or
        "avg" or
        "var_p" or
        "var_s" or
        "stdev_p" or
        "stdev_s" or
        "median" or
        "geomean" or
        "harmmean" or
        "skew" or
        "kurt" or
        "iqr" or
        "mad" or
        "softplus_lse";

    public static bool AcceptsScalarPlusArrayArgument(string name) => name is "quantile" or "zscore";

    public static bool ReturnsArray(string name) => name is
        "arr_slice" or
        "arr_window" or
        "arr_zip_add" or
        "arr_zip_mul" or
        "mat_nearest_corr" or
        "mat_cov_to_corr" or
        "mat_cov_cols" or
        "mat_corr_cols" or
        "ols_fit" or
        "ridge_fit" or
        "pca_project" or
        "acf_series" or
        "pacf_series" or
        "p_adjust" or
        "boot_ci" or
        "diff_lag_series" or
        "fd_pde_1d" or
        "vec_normalize" or
        "cross3d" or
        "mat_transpose" or
        "mat_mul" or
        "mat_solve" or
        "mat_inv" or
        "mat_lstsq" or
        "mat_chol" or
        "mat_qr_q" or
        "mat_qr_r" or
        "mat_eig_sym_vals" or
        "mat_eig_sym_vecs" or
        "mat_svd_s" or
        "mat_svd_u" or
        "mat_svd_vt" or
        "mat_rot2d" or
        "ode_rk4" or
        "ode_rk45" or
        "solve_cubic" or
        "solve_quartic" or
        "opt_nelder_mead" or
        "opt_bfgs" or
        "arr_zip_sub" or
        "arr_zip_div" or
        "arr_scale" or
        "arr_cumsum" or
        "arr_cumprod" or
        "arr_sort" or
        "arr_rank" or
        "ttest_1samp" or
        "ttest_2samp" or
        "jb_test" or
        "ljung_box" or
        "ks_2samp" or
        "dft_mag" or
        "arr_map" or
        "arr_filter" or
        "linspace" or
        "arange" or
        "arr_zeros" or
        "arr_ones" or
        "arr_fill" or
        "mat_eye" or
        "mat_diag" or
        "arr_concat" or
        "arr_reverse" or
        "arr_unique" or
        "arr_clip" or
        "arr_add_scalar" or
        "fft_re" or
        "fft_im" or
        "fft_phase" or
        "ifft_re" or
        "ifft_im" or
        "convolve" or
        "window_hann" or
        "window_hamming" or
        "ema_series" or
        "mat_lu_l" or
        "mat_lu_u" or
        "mat_lu_p" or
        "mat_eig_re" or
        "mat_eig_im" or
        "mat_pinv" or
        "mat_expm" or
        "mat_kron" or
        "opt_qp" or
        "opt_lbfgsb" or
        "fsolve" or
        "poly_roots_re" or
        "poly_roots_im" or
        "ode_bdf2" or
        "rand_unif" or
        "rand_norm" or
        "rand_int" or
        "arr_shuffle" or
        "anova_1way" or
        "chi2_gof" or
        "mann_whitney_u" or
        "ols_stats" or
        "adf_test" or
        "garch11_fit" or
        "wls_fit" or
        "wls_stats" or
        "reg_exp_fit" or
        "reg_log_fit" or
        "reg_pow_fit" or
        "reg_logistic_fit" or
        "loan_equal_principal_pmt" or
        "port_mrc" or
        "port_crc" or
        "port_min_var_weights" or
        "tri_equilateral" or
        "tri_right_isosceles" or
        "tri_right" or
        "tri_isosceles" or
        "tri_scalene" or
        "trapezoid_4sides" or
        "trapezoid_3sides_h" or
        "circle_inscribed_reg_poly" or
        "circle_circumscribed_reg_poly" or
        "rt_tri_from_angle_base_deg" or
        "rt_tri_from_angle_height_deg" or
        "rt_tri_from_angle_hyp_deg" or
        "rt_tri_from_base_height_deg" or
        "rt_tri_from_base_hyp_deg" or
        "rt_tri_from_height_hyp_deg" or
        "tri_angles_sss_deg" or
        "line2d_2pts" or
        "line2d_intercepts" or
        "line2d_intersect" or
        "rot2d_pt" or
        "rot2d_axis" or
        "cart_to_polar" or
        "polar_to_cart" or
        "plane3d_3pts" or
        "cart_to_sph" or
        "cart_to_cyl" or
        "sph_to_cart" or
        "sph_to_cyl" or
        "cyl_to_cart" or
        "cyl_to_sph" or
        "mat_rot3d" or
        "rot3d_pt" or
        "mat_row" or
        "mat_col" or
        "mat_diag_extract" or
        "mat_submatrix" or
        "mat_hstack" or
        "mat_set" or
        "mat_transpose_rect" or
        "mat_add" or
        "mat_sub" or
        "mat_scale" or
        "arr_set" or
        "arr_take" or
        "arr_shift" or
        "arr_scan" or
        "arr_zip_map" or
        "arr_scan_state" or
        "arr_reduce_state" or
        "arr_rolling_map" or
        "arr_where" or
        "mat_vstack" or
        "opt_lp" or
        "opt_qp_eq" or
        "kalman_1d_filter" or
        "granger_test" or
        "johansen_test" or
        "arima_fit" or
        "arima_forecast" or
        "arr_argwhere" or
        "arr_bars_since" or
        "arr_value_when" or
        "arr_ffill" or
        "cross_over" or
        "cross_under" or
        "arr_rolling_max" or
        "arr_rolling_min" or
        "arr_rolling_bars_since_max" or
        "arr_rolling_bars_since_min" or
        "arr_rolling_corr" or
        "arr_zip_rolling_map" or
        "align_asof" or
        "arr_session_range" or
        "pivot_high_causal" or
        "pivot_low_causal" or
        "zigzag_causal" or
        "rdp_simplify" or
        "pip_extract" or
        "vp_bins" or
        "cusum_filter" or
        "arr_interp_at" or
        "vp_value_area" or
        "mat_cov_shrink_lw" or
        "mat_sqrtm" or
        "mat_logm" or
        "mat_geig_sym_vals" or
        "calc_grad_nd" or
        "calc_hessian_nd" or
        "calc_arr_cumtrapz" or
        "calc_savgol" or
        "stat_matrix_profile" or
        "reg_lasso_fit" or
        "opt_qp_ineq" or
        "opt_nlls" or
        "port_risk_parity" or
        "port_max_sharpe" or
        "graph_mst_edges" or
        "graph_shortest_path" or
        "graph_components" or
        "dm_ext_gcd" or
        "dm_crt" or
        "idx_cap_weights" or
        "idx_weight_drift_return" or
        "idx_total_return_points" or
        "idx_total_return_yield" or
        "arr_rank_eq" or
        "mat_geig_sym_vecs" or
        "stat_arch_lm" or
        "stat_shapiro_wilk" or
        "stat_wilcoxon_signed" or
        "stat_dsr" or
        "ts_var_coef" or
        "ts_var_ic" or
        "ts_eg_coint" or
        "ssm_kalman_1d_smooth" or
        "rob_quantile_reg" ||
        DslIndicatorBindingCatalog.IsIndicatorFunction(name);

    public static DslEvalOutcome EvaluateArrayLoweredVariadic(
        string name,
        int position,
        CalculatorFunctionInfo info,
        scoped ReadOnlySpan<DslValue> args,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (AcceptsScalarPlusArrayArgument(name))
        {
            if (args.Length != 2 || args[0].IsArray || !args[1].IsArray)
            {
                return DslEvalOutcome.Fail(
                    CalculatorErrorCode.WrongArgumentCount,
                    position,
                    $"Function '{name}' expects {info.MinArguments}..{info.MaxArguments} scalar arguments or (scalar, array).",
                    name);
            }

            ReadOnlySpan<decimal> sample = arena.GetSlice(args[1].Array);
            if (sample.Length < 2)
            {
                return DslEvalOutcome.Fail(
                    CalculatorErrorCode.DomainError,
                    position,
                    $"Function '{name}' requires an array of at least 2 elements.",
                    name);
            }

            MathResult<decimal> statRes = name == "quantile"
                ? DslStatisticsMath.Quantile(args[0].Scalar, sample)
                : DslStatisticsMath.ZScore(args[0].Scalar, sample);
            return ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(statRes, position, name));
        }

        if (args.Length != 1 || !args[0].IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.WrongArgumentCount,
                position,
                $"Function '{name}' expects {info.MinArguments}..{info.MaxArguments} scalar arguments or a single 1D array.",
                name);
        }

        ReadOnlySpan<decimal> values = arena.GetSlice(args[0].Array);
        int requiredLength = name is "min" or "max" or "sum" or "avg" ? 1 : info.MinArguments;
        if (values.Length < requiredLength)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"Function '{name}' requires an array of at least {requiredLength} element(s).",
                name);
        }

        CalculatorOutcome scalarOutcome = CalculatorEvaluator.EvaluateScalarSliceCall(name, position, values, limits, ref budget);
        return ToEvalOutcome(scalarOutcome);
    }

    internal static DslEvalOutcome ToEvalOutcome(CalculatorOutcome outcome)
        => outcome.Error is { } err
            ? new DslEvalOutcome(default, err)
            : DslEvalOutcome.Ok(outcome.Value!.Value);

    private static DslEvalOutcome EvaluateLength(int position, DslValue arrayArg, in DslArrayArena arena)
    {
        if (!arrayArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, "arr_len requires a 1D array argument.", "arr_len");
        }

        return DslEvalOutcome.Ok(arena.GetSlice(arrayArg.Array).Length);
    }

    private static DslEvalOutcome EvaluateGet(int position, DslValue arrayArg, DslValue indexArg, in DslArrayArena arena)
    {
        if (!arrayArg.IsArray || indexArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, "arr_get requires (array, index).", "arr_get");
        }

        ReadOnlySpan<decimal> slice = arena.GetSlice(arrayArg.Array);
        if (slice.Length == 0 || !DslMathValidation.TryReadInt32InRange(indexArg.Scalar, 0, slice.Length - 1, out int idx))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, "Array index out of bounds in 'arr_get'.", "arr_get");
        }

        return DslEvalOutcome.Ok(slice[idx]);
    }

    private static DslEvalOutcome EvaluateSlice(
        int position,
        DslValue arrayArg,
        DslValue startArg,
        DslValue lengthArg,
        ref DslArrayArena arena)
    {
        if (!arrayArg.IsArray || startArg.IsArray || lengthArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, "arr_slice requires (array, start, len).", "arr_slice");
        }

        int sourceLen = arrayArg.Array.Length;
        if (!DslMathValidation.TryReadInt32InRange(startArg.Scalar, 0, sourceLen, out int start) ||
            !DslMathValidation.TryReadInt32InRange(lengthArg.Scalar, 0, sourceLen - start, out int len))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, "Slice range out of bounds in 'arr_slice'.", "arr_slice");
        }

        if (!arena.TryAllocate(len, out DslArrayHandle outHandle, out Span<decimal> outSlice))
        {
            return DslEvalOutcome.ArrayArenaExceeded(position, "arr_slice", len, in arena);
        }

        arena.GetSlice(arrayArg.Array).Slice(start, len).CopyTo(outSlice);
        return DslEvalOutcome.OkArray(outHandle);
    }

    private static DslEvalOutcome EvaluateWindow(
        int position,
        DslValue seriesArg,
        DslValue periodArg,
        ref DslArrayArena arena)
    {
        if (!seriesArg.IsArray || periodArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, "arr_window requires (series, period).", "arr_window");
        }

        int sourceLen = seriesArg.Array.Length;
        if (sourceLen == 0 || !DslMathValidation.TryReadInt32InRange(periodArg.Scalar, 1, sourceLen, out int period))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, "Period out of bounds in 'arr_window'.", "arr_window");
        }

        if (!arena.TryAllocate(period, out DslArrayHandle outHandle, out Span<decimal> outSlice))
        {
            return DslEvalOutcome.ArrayArenaExceeded(position, "arr_window", period, in arena);
        }

        arena.GetSlice(seriesArg.Array).Slice(sourceLen - period, period).CopyTo(outSlice);
        return DslEvalOutcome.OkArray(outHandle);
    }

    private static DslEvalOutcome EvaluateZip(
        int position,
        string name,
        DslValue leftArg,
        DslValue rightArg,
        bool isMultiply,
        ref DslArrayArena arena)
    {
        if (!leftArg.IsArray || !rightArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires two 1D arrays.", name);
        }

        int lenA = leftArg.Array.Length;
        int lenB = rightArg.Array.Length;
        if (lenA == 0 || lenB == 0)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' does not accept empty arrays.", name);
        }

        if (lenA != lenB)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DimensionMismatch, position, $"Array length mismatch in '{name}' ({lenA} vs {lenB}).", name);
        }

        if (!arena.TryAllocate(lenA, out DslArrayHandle outHandle, out Span<decimal> outSlice))
        {
            return DslEvalOutcome.ArrayArenaExceeded(position, name, lenA, in arena);
        }

        ReadOnlySpan<decimal> a = arena.GetSlice(leftArg.Array);
        ReadOnlySpan<decimal> b = arena.GetSlice(rightArg.Array);
        try
        {
            for (int i = 0; i < lenA; i++)
            {
                decimal val = isMultiply ? checked(a[i] * b[i]) : checked(a[i] + b[i]);
                outSlice[i] = val == 0m ? 0m : val;
            }
        }
        catch (OverflowException)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.ArithmeticOverflow, position, $"Arithmetic overflow in '{name}'.");
        }

        return DslEvalOutcome.OkArray(outHandle);
    }

    private static DslEvalOutcome EvaluateHasFlag(int position, DslValue flagsArg, DslValue bitIndexArg)
    {
        if (flagsArg.IsArray || bitIndexArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, "has_flag requires scalar integer arguments.", "has_flag");
        }

        if (!DslMathValidation.TryReadInt32InRange(flagsArg.Scalar, 0, ushort.MaxValue, out int flags) ||
            !DslMathValidation.TryReadInt32InRange(bitIndexArg.Scalar, 0, 15, out int bitIndex))
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                "has_flag requires integer flags in [0, 65535] and bitIndex in [0, 15].",
                "has_flag");
        }

        return DslEvalOutcome.Ok((flags & (1 << bitIndex)) != 0 ? 1m : 0m);
    }
}
