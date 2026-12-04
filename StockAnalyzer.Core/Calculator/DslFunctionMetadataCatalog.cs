using System;
using System.Collections.Frozen;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// Functional domain category of a built-in DSL function for catalog browsing and filtering.
/// </summary>
public enum DslFunctionCategory : byte
{
    All = 0,
    ElementaryAndBitwise = 1,
    TrigonometryAndComplex = 2,
    StatisticsAndProbability = 3,
    SpecialFunctions = 4,
    ArraysAndSeries = 5,
    MatricesAndLinearAlgebra = 6,
    Indicators = 7,
    FinanceAndRisk = 8,
    NumericalAndOptimization = 9,
    Geometry = 10,
    ActivationsAndConditionals = 11,
}

/// <summary>
/// Output value kind produced by a built-in DSL function.
/// </summary>
public enum DslFunctionReturnKind : byte
{
    Scalar = 0,
    Array = 1,
    ScalarOrArray = 2,
}

/// <summary>
/// Immutable catalog metadata describing a built-in <see cref="ExpressionCalculator"/> function.
/// </summary>
public sealed record DslFunctionMetadata(
    string Name,
    DslFunctionCategory Category,
    DslFunctionReturnKind ReturnKind,
    string Summary,
    string Example);

/// <summary>
/// Single source of truth metadata catalog covering every function in <see cref="ExpressionCalculator.Functions"/>.
/// Return kinds delegate directly to <see cref="ExpressionCalculator.GetFunctionReturnKind"/> (<see cref="CalculatorArrayFunctions.ReturnsArray"/>).
/// </summary>
public static class DslFunctionMetadataCatalog
{
    private static readonly FrozenDictionary<string, DslFunctionMetadata> ByName = BuildCatalog();

    /// <summary>Gets all cataloged function metadata entries keyed by function name.</summary>
    public static IReadOnlyDictionary<string, DslFunctionMetadata> Entries => ByName;

    /// <summary>Attempts to retrieve metadata for <paramref name="functionName"/>.</summary>
    public static bool TryGetMetadata(string? functionName, out DslFunctionMetadata metadata)
    {
        if (string.IsNullOrEmpty(functionName))
        {
            metadata = null!;
            return false;
        }

        return ByName.TryGetValue(functionName, out metadata!);
    }

    private static FrozenDictionary<string, DslFunctionMetadata> BuildCatalog()
    {
        var map = new Dictionary<string, DslFunctionMetadata>(796, StringComparer.Ordinal);

        void Add(string name, DslFunctionCategory cat, string summary, string example)
        {
            DslFunctionReturnKind returnKind = ExpressionCalculator.GetFunctionReturnKind(name);
            map.Add(name, new DslFunctionMetadata(name, cat, returnKind, summary, example));
        }

        // ---- 1. Elementary, Logarithmic, Number Theory, Bitwise & Combinatorics ----
        Add("abs", DslFunctionCategory.ElementaryAndBitwise, "Absolute value of x.", "abs(-12.5)");
        Add("sign", DslFunctionCategory.ElementaryAndBitwise, "Sign of x (-1, 0, or 1).", "sign(-4)");
        Add("min", DslFunctionCategory.ElementaryAndBitwise, "Minimum of arguments or array elements.", "min(3, 7, 2)");
        Add("max", DslFunctionCategory.ElementaryAndBitwise, "Maximum of arguments or array elements.", "max(3, 7, 2)");
        Add("clamp", DslFunctionCategory.ElementaryAndBitwise, "Clamps x into [lo, hi].", "clamp(15, 0, 10)");
        Add("floor", DslFunctionCategory.ElementaryAndBitwise, "Largest integer <= x.", "floor(3.8)");
        Add("ceil", DslFunctionCategory.ElementaryAndBitwise, "Smallest integer >= x.", "ceil(3.2)");
        Add("trunc", DslFunctionCategory.ElementaryAndBitwise, "Integer part of x toward zero.", "trunc(-3.8)");
        Add("round", DslFunctionCategory.ElementaryAndBitwise, "Rounds x away from zero to digits decimals (0..10).", "round(3.14159, 2)");
        Add("round_even", DslFunctionCategory.ElementaryAndBitwise, "Banker's rounding (half-to-even) to digits decimals.", "round_even(2.5, 0)");
        Add("change_ratio", DslFunctionCategory.ElementaryAndBitwise, "Relative change (to - from) / from.", "change_ratio(100, 112)");
        Add("mod", DslFunctionCategory.ElementaryAndBitwise, "Remainder a % b.", "mod(17, 5)");
        Add("sum", DslFunctionCategory.ElementaryAndBitwise, "Sum of arguments or array elements.", "sum([1, 2, 3, 4])");
        Add("avg", DslFunctionCategory.ElementaryAndBitwise, "Arithmetic mean of arguments or array elements.", "avg([10, 20, 30])");
        Add("frac", DslFunctionCategory.ElementaryAndBitwise, "Fractional part x - trunc(x).", "frac(3.75)");
        Add("sqrt", DslFunctionCategory.ElementaryAndBitwise, "Principal square root of x >= 0.", "sqrt(2)");
        Add("ln", DslFunctionCategory.ElementaryAndBitwise, "Natural logarithm ln(x) for x > 0.", "ln(e)");
        Add("exp", DslFunctionCategory.ElementaryAndBitwise, "Exponential e^x.", "exp(1)");
        Add("pow", DslFunctionCategory.ElementaryAndBitwise, "Power x^y.", "pow(2, 10)");
        Add("cbrt", DslFunctionCategory.ElementaryAndBitwise, "Real cube root of x.", "cbrt(27)");
        Add("log10", DslFunctionCategory.ElementaryAndBitwise, "Base-10 logarithm of x > 0.", "log10(1000)");
        Add("log2", DslFunctionCategory.ElementaryAndBitwise, "Base-2 logarithm of x > 0.", "log2(256)");
        Add("log", DslFunctionCategory.ElementaryAndBitwise, "Base-b logarithm log_b(x).", "log(2, 8)");
        Add("expm1", DslFunctionCategory.ElementaryAndBitwise, "Accurate e^x - 1 near x = 0.", "expm1(1e-6)");
        Add("log1p", DslFunctionCategory.ElementaryAndBitwise, "Accurate ln(1 + x) near x = 0.", "log1p(1e-6)");
        Add("gcd", DslFunctionCategory.ElementaryAndBitwise, "Greatest common divisor of integers a and b.", "gcd(48, 18)");
        Add("lcm", DslFunctionCategory.ElementaryAndBitwise, "Least common multiple of integers a and b.", "lcm(12, 18)");
        Add("is_prime", DslFunctionCategory.ElementaryAndBitwise, "Returns 1 if integer n is prime, else 0.", "is_prime(97)");
        Add("next_prime", DslFunctionCategory.ElementaryAndBitwise, "Smallest prime strictly greater than n.", "next_prime(100)");
        Add("mod_pow", DslFunctionCategory.ElementaryAndBitwise, "Modular exponentiation (base^exp) mod m.", "mod_pow(2, 10, 1000)");
        Add("mod_inv", DslFunctionCategory.ElementaryAndBitwise, "Modular multiplicative inverse of a mod m.", "mod_inv(3, 11)");
        Add("floor_div", DslFunctionCategory.ElementaryAndBitwise, "Floor integer division floor(a / b).", "floor_div(-7, 3)");
        Add("bit_and", DslFunctionCategory.ElementaryAndBitwise, "Bitwise AND on 64-bit integers.", "bit_and(12, 10)");
        Add("bit_or", DslFunctionCategory.ElementaryAndBitwise, "Bitwise OR on 64-bit integers.", "bit_or(12, 10)");
        Add("bit_xor", DslFunctionCategory.ElementaryAndBitwise, "Bitwise XOR on 64-bit integers.", "bit_xor(12, 10)");
        Add("bit_not", DslFunctionCategory.ElementaryAndBitwise, "Bitwise NOT on 64-bit integer.", "bit_not(0)");
        Add("bit_shl", DslFunctionCategory.ElementaryAndBitwise, "Bitwise left shift a << n.", "bit_shl(1, 5)");
        Add("bit_shr", DslFunctionCategory.ElementaryAndBitwise, "Arithmetic right shift a >> n.", "bit_shr(32, 2)");
        Add("popcount", DslFunctionCategory.ElementaryAndBitwise, "Count of set bits in integer a.", "popcount(255)");
        Add("sum_arith", DslFunctionCategory.ElementaryAndBitwise, "Arithmetic progression sum of n terms starting at a with step d.", "sum_arith(1, 1, 10)");
        Add("sum_geom", DslFunctionCategory.ElementaryAndBitwise, "Geometric progression sum of n terms starting at a with ratio r.", "sum_geom(1, 0.5, 5)");
        Add("sum_squares", DslFunctionCategory.ElementaryAndBitwise, "Sum of squares 1^2 + ... + n^2.", "sum_squares(10)");
        Add("sum_cubes", DslFunctionCategory.ElementaryAndBitwise, "Sum of cubes 1^3 + ... + n^3.", "sum_cubes(5)");
        Add("sum_consec_prod", DslFunctionCategory.ElementaryAndBitwise, "Sum of consecutive products sum_{k=1..n} k*(k+1).", "sum_consec_prod(5)");
        Add("sum_geom_inf", DslFunctionCategory.ElementaryAndBitwise, "Infinite geometric series sum a / (1 - r) for |r| < 1.", "sum_geom_inf(1, 0.5)");
        Add("fact", DslFunctionCategory.ElementaryAndBitwise, "Factorial n! (0 <= n <= 27).", "fact(6)");
        Add("double_fact", DslFunctionCategory.ElementaryAndBitwise, "Double factorial n!!.", "double_fact(7)");
        Add("perm", DslFunctionCategory.ElementaryAndBitwise, "Permutations P(n, k).", "perm(5, 2)");
        Add("comb", DslFunctionCategory.ElementaryAndBitwise, "Binomial combinations C(n, k).", "comb(10, 3)");
        Add("lcomb", DslFunctionCategory.ElementaryAndBitwise, "Natural log of C(n, k).", "lcomb(100, 20)");
        Add("comb_rep", DslFunctionCategory.ElementaryAndBitwise, "Combinations with repetition C(n + k - 1, k).", "comb_rep(4, 3)");
        Add("perm_rep", DslFunctionCategory.ElementaryAndBitwise, "Permutations with repetition n^k.", "perm_rep(3, 4)");
        Add("perm_circular", DslFunctionCategory.ElementaryAndBitwise, "Circular permutations (n - 1)!.", "perm_circular(5)");
        Add("perm_necklace", DslFunctionCategory.ElementaryAndBitwise, "Necklace symmetries (n - 1)! / 2 for n >= 3.", "perm_necklace(6)");
        Add("fib", DslFunctionCategory.ElementaryAndBitwise, "nth Fibonacci number (F_0 = 0, F_1 = 1).", "fib(10)");
        Add("lucas", DslFunctionCategory.ElementaryAndBitwise, "nth Lucas number (L_0 = 2, L_1 = 1).", "lucas(8)");

        // ---- 2. Trigonometry, Hyperbolic & Complex Numbers ----
        Add("sin", DslFunctionCategory.TrigonometryAndComplex, "Sine of angle x in radians.", "sin(pi / 6)");
        Add("cos", DslFunctionCategory.TrigonometryAndComplex, "Cosine of angle x in radians.", "cos(pi / 3)");
        Add("tan", DslFunctionCategory.TrigonometryAndComplex, "Tangent of angle x in radians.", "tan(pi / 4)");
        Add("sind", DslFunctionCategory.TrigonometryAndComplex, "Sine of angle in degrees.", "sind(30)");
        Add("cosd", DslFunctionCategory.TrigonometryAndComplex, "Cosine of angle in degrees.", "cosd(60)");
        Add("tand", DslFunctionCategory.TrigonometryAndComplex, "Tangent of angle in degrees.", "tand(45)");
        Add("asin", DslFunctionCategory.TrigonometryAndComplex, "Arcsine in radians on [-1, 1].", "asin(0.5)");
        Add("acos", DslFunctionCategory.TrigonometryAndComplex, "Arccosine in radians on [-1, 1].", "acos(0.5)");
        Add("atan", DslFunctionCategory.TrigonometryAndComplex, "Arctangent in radians.", "atan(1)");
        Add("atan2", DslFunctionCategory.TrigonometryAndComplex, "Two-argument arctangent atan2(y, x) in radians.", "atan2(1, 1)");
        Add("asind", DslFunctionCategory.TrigonometryAndComplex, "Arcsine in degrees on [-1, 1].", "asind(0.5)");
        Add("acosd", DslFunctionCategory.TrigonometryAndComplex, "Arccosine in degrees on [-1, 1].", "acosd(0.5)");
        Add("atand", DslFunctionCategory.TrigonometryAndComplex, "Arctangent in degrees.", "atand(1)");
        Add("atan2d", DslFunctionCategory.TrigonometryAndComplex, "Two-argument arctangent atan2(y, x) in degrees.", "atan2d(1, 1)");
        Add("sinh", DslFunctionCategory.TrigonometryAndComplex, "Hyperbolic sine.", "sinh(1)");
        Add("cosh", DslFunctionCategory.TrigonometryAndComplex, "Hyperbolic cosine.", "cosh(1)");
        Add("tanh", DslFunctionCategory.TrigonometryAndComplex, "Hyperbolic tangent.", "tanh(0.5)");
        Add("asinh", DslFunctionCategory.TrigonometryAndComplex, "Inverse hyperbolic sine.", "asinh(1)");
        Add("acosh", DslFunctionCategory.TrigonometryAndComplex, "Inverse hyperbolic cosine (x >= 1).", "acosh(2)");
        Add("atanh", DslFunctionCategory.TrigonometryAndComplex, "Inverse hyperbolic tangent (|x| < 1).", "atanh(0.5)");
        Add("c_abs", DslFunctionCategory.TrigonometryAndComplex, "Modulus |z| of complex number re + i*im.", "c_abs(3, 4)");
        Add("c_arg", DslFunctionCategory.TrigonometryAndComplex, "Principal argument arg(z) in (-pi, pi].", "c_arg(1, 1)");
        Add("c_exp_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of e^(re + i*im).", "c_exp_re(0, pi)");
        Add("c_exp_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of e^(re + i*im).", "c_exp_im(0, pi / 2)");
        Add("c_add_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of (a + b).", "c_add_re(1, 2, 3, 4)");
        Add("c_add_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of (a + b).", "c_add_im(1, 2, 3, 4)");
        Add("c_sub_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of (a - b).", "c_sub_re(5, 2, 1, 3)");
        Add("c_sub_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of (a - b).", "c_sub_im(5, 2, 1, 3)");
        Add("c_mul_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of complex product a * b.", "c_mul_re(1, 2, 3, 4)");
        Add("c_mul_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of complex product a * b.", "c_mul_im(1, 2, 3, 4)");
        Add("c_div_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of complex quotient a / b.", "c_div_re(1, 2, 3, 4)");
        Add("c_div_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of complex quotient a / b.", "c_div_im(1, 2, 3, 4)");
        Add("c_ln_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of principal complex logarithm ln(z).", "c_ln_re(0, 1)");
        Add("c_ln_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of principal complex logarithm ln(z).", "c_ln_im(0, 1)");
        Add("c_sqrt_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of principal complex square root.", "c_sqrt_re(-1, 0)");
        Add("c_sqrt_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of principal complex square root.", "c_sqrt_im(-1, 0)");
        Add("c_pow_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of principal complex power z^w.", "c_pow_re(0, 1, 2, 0)");
        Add("c_pow_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of principal complex power z^w.", "c_pow_im(0, 1, 2, 0)");
        Add("c_conj_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of complex conjugate a - i*b.", "c_conj_re(3, 4)");
        Add("c_conj_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of complex conjugate -b.", "c_conj_im(3, 4)");
        Add("c_sin_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of complex sin(a + i*b).", "c_sin_re(1, 0.5)");
        Add("c_sin_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of complex sin(a + i*b).", "c_sin_im(1, 0.5)");
        Add("c_cos_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of complex cos(a + i*b).", "c_cos_re(1, 0.5)");
        Add("c_cos_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of complex cos(a + i*b).", "c_cos_im(1, 0.5)");
        Add("c_tan_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of complex tan(a + i*b).", "c_tan_re(0.5, 0.5)");
        Add("c_tan_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of complex tan(a + i*b).", "c_tan_im(0.5, 0.5)");
        Add("c_sinh_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of complex sinh(a + i*b).", "c_sinh_re(1, 0.5)");
        Add("c_sinh_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of complex sinh(a + i*b).", "c_sinh_im(1, 0.5)");
        Add("c_cosh_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of complex cosh(a + i*b).", "c_cosh_re(1, 0.5)");
        Add("c_cosh_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of complex cosh(a + i*b).", "c_cosh_im(1, 0.5)");
        Add("c_tanh_re", DslFunctionCategory.TrigonometryAndComplex, "Real part of complex tanh(a + i*b).", "c_tanh_re(0.5, 0.5)");
        Add("c_tanh_im", DslFunctionCategory.TrigonometryAndComplex, "Imaginary part of complex tanh(a + i*b).", "c_tanh_im(0.5, 0.5)");

        // ---- 3. Statistics, Tests & Probability Distributions ----
        Add("var_p", DslFunctionCategory.StatisticsAndProbability, "Population variance (ddof = 0).", "var_p([10, 12, 14])");
        Add("var_s", DslFunctionCategory.StatisticsAndProbability, "Sample variance (ddof = 1).", "var_s([10, 12, 14])");
        Add("stdev_p", DslFunctionCategory.StatisticsAndProbability, "Population standard deviation (ddof = 0).", "stdev_p([10, 12, 14])");
        Add("stdev_s", DslFunctionCategory.StatisticsAndProbability, "Sample standard deviation (ddof = 1).", "stdev_s([10, 12, 14])");
        Add("median", DslFunctionCategory.StatisticsAndProbability, "Sample median.", "median([1, 5, 2, 9])");
        Add("geomean", DslFunctionCategory.StatisticsAndProbability, "Geometric mean of positive values.", "geomean([2, 8])");
        Add("harmmean", DslFunctionCategory.StatisticsAndProbability, "Harmonic mean of positive values.", "harmmean([2, 6])");
        Add("skew", DslFunctionCategory.StatisticsAndProbability, "Sample skewness.", "skew([1, 2, 3, 10])");
        Add("kurt", DslFunctionCategory.StatisticsAndProbability, "Sample excess kurtosis.", "kurt([1, 2, 3, 4, 10])");
        Add("quantile", DslFunctionCategory.StatisticsAndProbability, "Type-7 quantile at probability p in [0, 1].", "quantile(0.75, [10, 20, 30, 40])");
        Add("iqr", DslFunctionCategory.StatisticsAndProbability, "Interquartile range Q(0.75) - Q(0.25).", "iqr([10, 20, 30, 40])");
        Add("mad", DslFunctionCategory.StatisticsAndProbability, "Raw median absolute deviation median(|x - median(x)|).", "mad([1, 2, 3, 10])");
        Add("mad_scaled", DslFunctionCategory.StatisticsAndProbability, "Scaled MAD (default factor 1.4826 for normal consistency).", "mad_scaled([1, 2, 3, 10])");
        Add("zscore", DslFunctionCategory.StatisticsAndProbability, "Standardized z-score of x against population.", "zscore(15, [10, 12, 14, 16])");
        Add("weighted_mean", DslFunctionCategory.StatisticsAndProbability, "Weighted mean sum(w*x) / sum(w).", "weighted_mean([1, 2], [10, 20])");
        Add("weighted_var", DslFunctionCategory.StatisticsAndProbability, "Weighted variance using weights w.", "weighted_var([1, 2, 1], [10, 20, 30])");
        Add("trimmed_mean", DslFunctionCategory.StatisticsAndProbability, "Symmetric alpha-trimmed mean (0 <= alpha < 0.5).", "trimmed_mean([1, 2, 3, 4, 100], 0.2)");
        Add("winsor_mean", DslFunctionCategory.StatisticsAndProbability, "Symmetric alpha-Winsorized mean (0 <= alpha < 0.5).", "winsor_mean([1, 2, 3, 4, 100], 0.2)");
        Add("huber_loc", DslFunctionCategory.StatisticsAndProbability, "Huber M-estimator of location.", "huber_loc([1, 2, 3, 4, 100])");
        Add("biweight_loc", DslFunctionCategory.StatisticsAndProbability, "Tukey biweight M-estimator of location.", "biweight_loc([1, 2, 3, 4, 100])");
        Add("theil_sen", DslFunctionCategory.StatisticsAndProbability, "Robust Theil-Sen median slope.", "theil_sen([1, 2, 3, 4], [2, 4, 6, 8])");
        Add("siegel_slope", DslFunctionCategory.StatisticsAndProbability, "Siegel repeated-medians robust slope.", "siegel_slope([1, 2, 3, 4], [2, 4, 6, 8])");
        Add("cov_s", DslFunctionCategory.StatisticsAndProbability, "Sample covariance (ddof = 1) between x and y.", "cov_s([1, 2, 3], [2, 4, 6])");
        Add("cov_p", DslFunctionCategory.StatisticsAndProbability, "Population covariance (ddof = 0) between x and y.", "cov_p([1, 2, 3], [2, 4, 6])");
        Add("corr_pearson", DslFunctionCategory.StatisticsAndProbability, "Pearson linear correlation coefficient.", "corr_pearson([1, 2, 3], [2, 4, 7])");
        Add("corr_spearman", DslFunctionCategory.StatisticsAndProbability, "Spearman rank correlation coefficient.", "corr_spearman([1, 2, 3], [10, 30, 20])");
        Add("corr_kendall", DslFunctionCategory.StatisticsAndProbability, "Kendall tau-b rank correlation coefficient.", "corr_kendall([1, 2, 3], [10, 30, 20])");
        Add("ccf", DslFunctionCategory.StatisticsAndProbability, "Sample cross-correlation between x and y at lag.", "ccf([1, 2, 3, 4], [0, 1, 2, 3], 1)");
        Add("ttest_1samp", DslFunctionCategory.StatisticsAndProbability, "One-sample t-test [tStat, pValue] against mu0.", "ttest_1samp([1.1, 1.3, 0.9, 1.2], 1.0)");
        Add("ttest_2samp", DslFunctionCategory.StatisticsAndProbability, "Welch two-sample t-test [tStat, pValue].", "ttest_2samp([1, 2, 3], [4, 5, 6])");
        Add("jb_test", DslFunctionCategory.StatisticsAndProbability, "Jarque-Bera normality test [jbStat, pValue].", "jb_test([1, 2, 3, 4, 5, 6])");
        Add("ljung_box", DslFunctionCategory.StatisticsAndProbability, "Ljung-Box autocorrelation test [qStat, pValue].", "ljung_box([1, -1, 1, -1, 1, -1], 2)");
        Add("ks_2samp", DslFunctionCategory.StatisticsAndProbability, "Two-sample Kolmogorov-Smirnov test [dStat, pValue].", "ks_2samp([1, 2, 3], [2, 3, 4])");
        Add("anova_1way", DslFunctionCategory.StatisticsAndProbability, "One-way ANOVA [fStat, pValue] by integer groupIds.", "anova_1way([1, 2, 5, 6], [0, 0, 1, 1])");
        Add("chi2_gof", DslFunctionCategory.StatisticsAndProbability, "Chi-square goodness-of-fit [chi2Stat, pValue].", "chi2_gof([18, 22], [20, 20])");
        Add("mann_whitney_u", DslFunctionCategory.StatisticsAndProbability, "Mann-Whitney U rank-sum test [uStat, pValue].", "mann_whitney_u([1, 2, 3], [4, 5, 6])");
        Add("p_adjust", DslFunctionCategory.StatisticsAndProbability, "Multiple-testing p-value adjustment (0=Bonferroni, 1=Holm, 2=BH).", "p_adjust([0.01, 0.04, 0.2], 2)");
        Add("boot_ci", DslFunctionCategory.StatisticsAndProbability, "Bootstrap confidence interval [low, high].", "boot_ci([1, 2, 3, 4, 5], 0, 50, 1, 0.05, 42)");
        Add("rand_unif", DslFunctionCategory.StatisticsAndProbability, "Deterministic PRNG array of n Uniform[lo, hi) samples.", "rand_unif(5, 42, 0, 1)");
        Add("rand_norm", DslFunctionCategory.StatisticsAndProbability, "Deterministic PRNG array of n Normal(mu, sigma) samples.", "rand_norm(5, 42, 0, 1)");
        Add("rand_int", DslFunctionCategory.StatisticsAndProbability, "Deterministic PRNG array of n integers in [lo, hi].", "rand_int(5, 1, 10, 42)");
        Add("arr_shuffle", DslFunctionCategory.StatisticsAndProbability, "Deterministic seeded Fisher-Yates shuffle of array a.", "arr_shuffle([1, 2, 3, 4, 5], 42)");

        void AddDist5(string prefix, string distName, string xEx, string pEx, string argsSuffix)
        {
            string suffix = argsSuffix.Length > 0 ? ", " + argsSuffix : string.Empty;
            Add(prefix + "_pdf", DslFunctionCategory.StatisticsAndProbability, $"{distName} probability density function (PDF).", $"{prefix}_pdf({xEx}{suffix})");
            Add(prefix + "_logpdf", DslFunctionCategory.StatisticsAndProbability, $"{distName} natural log-PDF.", $"{prefix}_logpdf({xEx}{suffix})");
            Add(prefix + "_cdf", DslFunctionCategory.StatisticsAndProbability, $"{distName} cumulative distribution function (CDF).", $"{prefix}_cdf({xEx}{suffix})");
            Add(prefix + "_sf", DslFunctionCategory.StatisticsAndProbability, $"{distName} survival function (1 - CDF).", $"{prefix}_sf({xEx}{suffix})");
            Add(prefix + "_icdf", DslFunctionCategory.StatisticsAndProbability, $"{distName} inverse CDF (quantile function).", $"{prefix}_icdf({pEx}{suffix})");
        }

        AddDist5("norm", "Normal(mu, sigma)", "0", "0.975", "0, 1");
        AddDist5("lognorm", "Log-Normal(mu, sigma)", "1.5", "0.5", "0, 1");
        Add("bvnorm_pdf", DslFunctionCategory.StatisticsAndProbability, "Bivariate Normal PDF.", "bvnorm_pdf(0, 0, 0.5)");
        Add("bvnorm_logpdf", DslFunctionCategory.StatisticsAndProbability, "Bivariate Normal log-PDF.", "bvnorm_logpdf(0, 0, 0.5)");
        Add("bvnorm_cdf", DslFunctionCategory.StatisticsAndProbability, "Bivariate Normal joint CDF.", "bvnorm_cdf(0, 0, 0.5)");
        Add("bvnorm_sf", DslFunctionCategory.StatisticsAndProbability, "Bivariate Normal joint survival function.", "bvnorm_sf(0, 0, 0.5)");
        AddDist5("chi2", "Chi-Square(nu)", "3.84", "0.95", "1");
        AddDist5("t", "Student's t(nu)", "1.96", "0.975", "10");
        AddDist5("f", "Fisher F(d1, d2)", "2.5", "0.95", "3, 10");
        AddDist5("ncchi2", "Noncentral Chi-Square(nu, lambda)", "5", "0.95", "3, 1");
        AddDist5("nct", "Noncentral t(nu, delta)", "1.5", "0.95", "10, 0.5");
        AddDist5("ncf", "Noncentral F(d1, d2, lambda)", "2.5", "0.95", "3, 10, 1");
        AddDist5("expd", "Exponential(lambda)", "1", "0.5", "1");
        AddDist5("unif", "Continuous Uniform(a, b)", "0.5", "0.5", "0, 1");
        AddDist5("weibull", "Weibull(k, lambda)", "1", "0.5", "1.5, 1");
        AddDist5("gamma", "Gamma(alpha, beta_rate)", "2", "0.5", "2, 1");
        AddDist5("beta", "Beta(alpha, beta_param)", "0.5", "0.5", "2, 2");
        AddDist5("laplace", "Laplace(mu, b)", "0", "0.75", "0, 1");
        AddDist5("cauchy", "Cauchy(x0, gamma_scale)", "0", "0.75", "0, 1");
        AddDist5("logistic", "Logistic(mu, s)", "0", "0.75", "0, 1");
        AddDist5("vonmises", "Von Mises(mu, kappa)", "0", "0.5", "0, 1");
        AddDist5("pareto", "Pareto(xm, alpha)", "2", "0.5", "1, 2");
        AddDist5("levy", "Levy(mu, c)", "1", "0.5", "0, 1");
        Add("poisson_pmf", DslFunctionCategory.StatisticsAndProbability, "Poisson probability mass function (PMF).", "poisson_pmf(3, 2.5)");
        Add("poisson_logpmf", DslFunctionCategory.StatisticsAndProbability, "Poisson natural log-PMF.", "poisson_logpmf(3, 2.5)");
        Add("poisson_cdf", DslFunctionCategory.StatisticsAndProbability, "Poisson CDF.", "poisson_cdf(3, 2.5)");
        Add("poisson_sf", DslFunctionCategory.StatisticsAndProbability, "Poisson survival function.", "poisson_sf(3, 2.5)");
        Add("poisson_icdf", DslFunctionCategory.StatisticsAndProbability, "Poisson inverse CDF.", "poisson_icdf(0.5, 2.5)");
        Add("binom_pmf", DslFunctionCategory.StatisticsAndProbability, "Binomial PMF.", "binom_pmf(3, 10, 0.5)");
        Add("binom_logpmf", DslFunctionCategory.StatisticsAndProbability, "Binomial log-PMF.", "binom_logpmf(3, 10, 0.5)");
        Add("binom_cdf", DslFunctionCategory.StatisticsAndProbability, "Binomial CDF.", "binom_cdf(3, 10, 0.5)");
        Add("binom_sf", DslFunctionCategory.StatisticsAndProbability, "Binomial survival function.", "binom_sf(3, 10, 0.5)");
        Add("binom_icdf", DslFunctionCategory.StatisticsAndProbability, "Binomial inverse CDF.", "binom_icdf(0.5, 10, 0.5)");
        Add("nbinom_pmf", DslFunctionCategory.StatisticsAndProbability, "Negative Binomial PMF.", "nbinom_pmf(3, 5, 0.5)");
        Add("nbinom_logpmf", DslFunctionCategory.StatisticsAndProbability, "Negative Binomial log-PMF.", "nbinom_logpmf(3, 5, 0.5)");
        Add("nbinom_cdf", DslFunctionCategory.StatisticsAndProbability, "Negative Binomial CDF.", "nbinom_cdf(3, 5, 0.5)");
        Add("nbinom_sf", DslFunctionCategory.StatisticsAndProbability, "Negative Binomial survival function.", "nbinom_sf(3, 5, 0.5)");
        Add("nbinom_icdf", DslFunctionCategory.StatisticsAndProbability, "Negative Binomial inverse CDF.", "nbinom_icdf(0.5, 5, 0.5)");
        Add("geom_pmf", DslFunctionCategory.StatisticsAndProbability, "Geometric PMF.", "geom_pmf(3, 0.5)");
        Add("geom_logpmf", DslFunctionCategory.StatisticsAndProbability, "Geometric log-PMF.", "geom_logpmf(3, 0.5)");
        Add("geom_cdf", DslFunctionCategory.StatisticsAndProbability, "Geometric CDF.", "geom_cdf(3, 0.5)");
        Add("geom_sf", DslFunctionCategory.StatisticsAndProbability, "Geometric survival function.", "geom_sf(3, 0.5)");
        Add("geom_icdf", DslFunctionCategory.StatisticsAndProbability, "Geometric inverse CDF.", "geom_icdf(0.5, 0.5)");
        Add("hypergeom_pmf", DslFunctionCategory.StatisticsAndProbability, "Hypergeometric PMF.", "hypergeom_pmf(2, 20, 7, 5)");
        Add("hypergeom_logpmf", DslFunctionCategory.StatisticsAndProbability, "Hypergeometric log-PMF.", "hypergeom_logpmf(2, 20, 7, 5)");
        Add("hypergeom_cdf", DslFunctionCategory.StatisticsAndProbability, "Hypergeometric CDF.", "hypergeom_cdf(2, 20, 7, 5)");
        Add("hypergeom_sf", DslFunctionCategory.StatisticsAndProbability, "Hypergeometric survival function.", "hypergeom_sf(2, 20, 7, 5)");
        Add("hypergeom_icdf", DslFunctionCategory.StatisticsAndProbability, "Hypergeometric inverse CDF.", "hypergeom_icdf(0.5, 20, 7, 5)");
        AddDist5("tukey_q", "Studentized Range q(k_groups, nu)", "3.5", "0.95", "4, 12");
        Add("gev_pdf", DslFunctionCategory.StatisticsAndProbability, "Generalized Extreme Value PDF.", "gev_pdf(1, 0, 1, 0.1)");
        Add("gev_cdf", DslFunctionCategory.StatisticsAndProbability, "Generalized Extreme Value CDF.", "gev_cdf(1, 0, 1, 0.1)");
        Add("gev_icdf", DslFunctionCategory.StatisticsAndProbability, "Generalized Extreme Value inverse CDF.", "gev_icdf(0.95, 0, 1, 0.1)");

        // ---- 4. Special Mathematical Functions ----
        Add("gamma", DslFunctionCategory.SpecialFunctions, "Euler Gamma function Gamma(x).", "gamma(5)");
        Add("lgamma", DslFunctionCategory.SpecialFunctions, "Natural logarithm of |Gamma(x)|.", "lgamma(5)");
        Add("digamma", DslFunctionCategory.SpecialFunctions, "Digamma function d/dx ln(Gamma(x)).", "digamma(2)");
        Add("inc_gamma_p", DslFunctionCategory.SpecialFunctions, "Regularized lower incomplete gamma P(a, x).", "inc_gamma_p(2, 1)");
        Add("inc_gamma_q", DslFunctionCategory.SpecialFunctions, "Regularized upper incomplete gamma Q(a, x).", "inc_gamma_q(2, 1)");
        Add("beta", DslFunctionCategory.SpecialFunctions, "Euler Beta function B(a, b).", "beta(2, 3)");
        Add("lbeta", DslFunctionCategory.SpecialFunctions, "Natural logarithm of B(a, b).", "lbeta(2, 3)");
        Add("inc_beta", DslFunctionCategory.SpecialFunctions, "Regularized incomplete Beta I_x(a, b).", "inc_beta(0.5, 2, 3)");
        Add("zeta", DslFunctionCategory.SpecialFunctions, "Riemann zeta function zeta(s).", "zeta(2)");
        Add("hurwitz_zeta", DslFunctionCategory.SpecialFunctions, "Hurwitz zeta function zeta(s, q).", "hurwitz_zeta(2, 1)");
        Add("bessel_j", DslFunctionCategory.SpecialFunctions, "Bessel function of the first kind J_nu(x).", "bessel_j(0, 1)");
        Add("bessel_y", DslFunctionCategory.SpecialFunctions, "Bessel function of the second kind Y_nu(x).", "bessel_y(0, 1)");
        Add("bessel_i", DslFunctionCategory.SpecialFunctions, "Modified Bessel function of the first kind I_nu(x).", "bessel_i(0, 1)");
        Add("bessel_k", DslFunctionCategory.SpecialFunctions, "Modified Bessel function of the second kind K_nu(x).", "bessel_k(0, 1)");
        Add("bessel_ie", DslFunctionCategory.SpecialFunctions, "Exponentially scaled I_nu(x) * exp(-|x|).", "bessel_ie(0, 10)");
        Add("bessel_ke", DslFunctionCategory.SpecialFunctions, "Exponentially scaled K_nu(x) * exp(x).", "bessel_ke(0, 10)");
        Add("sph_bessel_j", DslFunctionCategory.SpecialFunctions, "Spherical Bessel function j_n(x).", "sph_bessel_j(0, 1)");
        Add("sph_bessel_y", DslFunctionCategory.SpecialFunctions, "Spherical Bessel function y_n(x).", "sph_bessel_y(0, 1)");
        Add("sph_bessel_i", DslFunctionCategory.SpecialFunctions, "Modified spherical Bessel function i_n(x).", "sph_bessel_i(0, 1)");
        Add("sph_bessel_k", DslFunctionCategory.SpecialFunctions, "Modified spherical Bessel function k_n(x).", "sph_bessel_k(0, 1)");
        Add("airy_ai", DslFunctionCategory.SpecialFunctions, "Airy function Ai(x).", "airy_ai(0)");
        Add("airy_bi", DslFunctionCategory.SpecialFunctions, "Airy function Bi(x).", "airy_bi(0)");
        Add("airy_aip", DslFunctionCategory.SpecialFunctions, "Airy derivative Ai'(x).", "airy_aip(0)");
        Add("airy_bip", DslFunctionCategory.SpecialFunctions, "Airy derivative Bi'(x).", "airy_bip(0)");
        Add("kelvin_ber", DslFunctionCategory.SpecialFunctions, "Kelvin function ber(x).", "kelvin_ber(1)");
        Add("kelvin_bei", DslFunctionCategory.SpecialFunctions, "Kelvin function bei(x).", "kelvin_bei(1)");
        Add("kelvin_ker", DslFunctionCategory.SpecialFunctions, "Kelvin function ker(x).", "kelvin_ker(1)");
        Add("kelvin_kei", DslFunctionCategory.SpecialFunctions, "Kelvin function kei(x).", "kelvin_kei(1)");
        Add("struve_h", DslFunctionCategory.SpecialFunctions, "Struve function H_nu(x).", "struve_h(0, 1)");
        Add("struve_l", DslFunctionCategory.SpecialFunctions, "Modified Struve function L_nu(x).", "struve_l(0, 1)");
        Add("erf", DslFunctionCategory.SpecialFunctions, "Gauss error function erf(x).", "erf(1)");
        Add("erfc", DslFunctionCategory.SpecialFunctions, "Complementary error function 1 - erf(x).", "erfc(1)");
        Add("erfcx", DslFunctionCategory.SpecialFunctions, "Scaled complementary error function exp(x^2)*erfc(x).", "erfcx(2)");
        Add("erfi", DslFunctionCategory.SpecialFunctions, "Imaginary error function -i*erf(i*x).", "erfi(1)");
        Add("erfinv", DslFunctionCategory.SpecialFunctions, "Inverse error function on (-1, 1).", "erfinv(0.5)");
        Add("erfcinv", DslFunctionCategory.SpecialFunctions, "Inverse complementary error function on (0, 2).", "erfcinv(0.5)");
        Add("legendre_p", DslFunctionCategory.SpecialFunctions, "Legendre polynomial P_l(x).", "legendre_p(2, 0.5)");
        Add("legendre_q", DslFunctionCategory.SpecialFunctions, "Legendre function of the second kind Q_l(x).", "legendre_q(1, 0.5)");
        Add("assoc_legendre", DslFunctionCategory.SpecialFunctions, "Associated Legendre polynomial P_l^m(x).", "assoc_legendre(2, 1, 0.5)");
        Add("bernoulli", DslFunctionCategory.SpecialFunctions, "nth Bernoulli number B_n.", "bernoulli(4)");
        Add("stirling1", DslFunctionCategory.SpecialFunctions, "Signed Stirling number of the first kind s(n, k).", "stirling1(4, 2)");
        Add("stirling2", DslFunctionCategory.SpecialFunctions, "Stirling number of the second kind S(n, k).", "stirling2(4, 2)");
        Add("pochhammer", DslFunctionCategory.SpecialFunctions, "Rising factorial (x)_n = Gamma(x + n) / Gamma(x).", "pochhammer(2, 3)");
        Add("brillouin", DslFunctionCategory.SpecialFunctions, "Brillouin function B_J(x).", "brillouin(1.5, 2)");
        Add("langevin", DslFunctionCategory.SpecialFunctions, "Langevin function coth(x) - 1/x.", "langevin(1)");
        Add("expint_ei", DslFunctionCategory.SpecialFunctions, "Exponential integral Ei(x).", "expint_ei(1)");
        Add("expint_e1", DslFunctionCategory.SpecialFunctions, "Exponential integral E_1(x).", "expint_e1(1)");
        Add("sinint_si", DslFunctionCategory.SpecialFunctions, "Sine integral Si(x).", "sinint_si(1)");
        Add("cosint_ci", DslFunctionCategory.SpecialFunctions, "Cosine integral Ci(x).", "cosint_ci(1)");
        Add("logint_li", DslFunctionCategory.SpecialFunctions, "Logarithmic integral li(x).", "logint_li(2)");
        Add("fresnel_s", DslFunctionCategory.SpecialFunctions, "Fresnel sine integral S(x).", "fresnel_s(1)");
        Add("fresnel_c", DslFunctionCategory.SpecialFunctions, "Fresnel cosine integral C(x).", "fresnel_c(1)");
        Add("ellip_k", DslFunctionCategory.SpecialFunctions, "Complete elliptic integral of the first kind K(k).", "ellip_k(0.5)");
        Add("ellip_e", DslFunctionCategory.SpecialFunctions, "Complete elliptic integral of the second kind E(k).", "ellip_e(0.5)");
        Add("ellip_f", DslFunctionCategory.SpecialFunctions, "Incomplete elliptic integral of the first kind F(phi, k).", "ellip_f(0.5, 0.5)");
        Add("ellip_e_inc", DslFunctionCategory.SpecialFunctions, "Incomplete elliptic integral of the second kind E(phi, k).", "ellip_e_inc(0.5, 0.5)");
        Add("ellip_pi", DslFunctionCategory.SpecialFunctions, "Incomplete elliptic integral of the third kind Pi(n, phi, k).", "ellip_pi(0.2, 0.5, 0.5)");
        Add("jacobi_sn", DslFunctionCategory.SpecialFunctions, "Jacobi elliptic function sn(u, m).", "jacobi_sn(0.5, 0.5)");
        Add("jacobi_cn", DslFunctionCategory.SpecialFunctions, "Jacobi elliptic function cn(u, m).", "jacobi_cn(0.5, 0.5)");
        Add("jacobi_dn", DslFunctionCategory.SpecialFunctions, "Jacobi elliptic function dn(u, m).", "jacobi_dn(0.5, 0.5)");
        Add("chebyshev_t", DslFunctionCategory.SpecialFunctions, "Chebyshev polynomial of the first kind T_n(x).", "chebyshev_t(3, 0.5)");
        Add("chebyshev_u", DslFunctionCategory.SpecialFunctions, "Chebyshev polynomial of the second kind U_n(x).", "chebyshev_u(3, 0.5)");
        Add("hermite_h", DslFunctionCategory.SpecialFunctions, "Physicists' Hermite polynomial H_n(x).", "hermite_h(3, 1)");
        Add("laguerre_l", DslFunctionCategory.SpecialFunctions, "Generalized Laguerre polynomial L_n^(alpha)(x).", "laguerre_l(2, 0, 1)");
        Add("jacobi_p", DslFunctionCategory.SpecialFunctions, "Jacobi polynomial P_n^(alpha, beta)(x).", "jacobi_p(2, 1, 1, 0.5)");
        Add("hyp0f1", DslFunctionCategory.SpecialFunctions, "Confluent hypergeometric limit function 0F1(; b; z).", "hyp0f1(1.5, 0.5)");
        Add("hyp1f1", DslFunctionCategory.SpecialFunctions, "Kummer confluent hypergeometric function 1F1(a; b; z).", "hyp1f1(1, 2, 0.5)");
        Add("hyp2f1", DslFunctionCategory.SpecialFunctions, "Gauss hypergeometric function 2F1(a, b; c; z).", "hyp2f1(1, 2, 3, 0.5)");

        // ---- 5. Arrays, Series, Rolling, Events & Econometric Time-Series ----
        Add("arr_len", DslFunctionCategory.ArraysAndSeries, "Number of elements in array a.", "arr_len([10, 20, 30])");
        Add("arr_get", DslFunctionCategory.ArraysAndSeries, "Element at 0-based index idx.", "arr_get([10, 20, 30], 1)");
        Add("arr_set", DslFunctionCategory.ArraysAndSeries, "Copy of array a with element idx replaced by val.", "arr_set([10, 20, 30], 1, 99)");
        Add("arr_slice", DslFunctionCategory.ArraysAndSeries, "Sub-array starting at start of length len.", "arr_slice([10, 20, 30, 40], 1, 2)");
        Add("arr_take", DslFunctionCategory.ArraysAndSeries, "Gathers elements from a at integer indices.", "arr_take([10, 20, 30], [2, 0])");
        Add("arr_window", DslFunctionCategory.ArraysAndSeries, "Trailing window slice of the last period elements.", "arr_window([10, 20, 30, 40], 2)");
        Add("arr_zip_add", DslFunctionCategory.ArraysAndSeries, "Element-wise sum a[i] + b[i].", "arr_zip_add([1, 2], [3, 4])");
        Add("arr_zip_sub", DslFunctionCategory.ArraysAndSeries, "Element-wise difference a[i] - b[i].", "arr_zip_sub([5, 7], [2, 3])");
        Add("arr_zip_mul", DslFunctionCategory.ArraysAndSeries, "Element-wise product a[i] * b[i].", "arr_zip_mul([2, 3], [4, 5])");
        Add("arr_zip_div", DslFunctionCategory.ArraysAndSeries, "Element-wise quotient a[i] / b[i].", "arr_zip_div([10, 20], [2, 5])");
        Add("arr_scale", DslFunctionCategory.ArraysAndSeries, "Multiplies every element of a by scalar c.", "arr_scale([1, 2, 3], 10)");
        Add("arr_add_scalar", DslFunctionCategory.ArraysAndSeries, "Adds scalar c to every element of a.", "arr_add_scalar([1, 2, 3], 5)");
        Add("arr_cumsum", DslFunctionCategory.ArraysAndSeries, "Cumulative sum of array a.", "arr_cumsum([1, 2, 3, 4])");
        Add("arr_cumprod", DslFunctionCategory.ArraysAndSeries, "Cumulative product of array a.", "arr_cumprod([1, 2, 3, 4])");
        Add("arr_sort", DslFunctionCategory.ArraysAndSeries, "Sorts array a (order >= 0 ascending, < 0 descending).", "arr_sort([3, 1, 2])");
        Add("arr_rank", DslFunctionCategory.ArraysAndSeries, "0-based rank indices of elements in a.", "arr_rank([30, 10, 20])");
        Add("arr_argmax", DslFunctionCategory.ArraysAndSeries, "0-based index of the first maximum element.", "arr_argmax([10, 50, 20])");
        Add("arr_argmin", DslFunctionCategory.ArraysAndSeries, "0-based index of the first minimum element.", "arr_argmin([10, 5, 20])");
        Add("linspace", DslFunctionCategory.ArraysAndSeries, "Generates n evenly spaced points from start to stop.", "linspace(0, 1, 5)");
        Add("arange", DslFunctionCategory.ArraysAndSeries, "Generates sequence in [start, stop) with step.", "arange(1, 6)");
        Add("arr_zeros", DslFunctionCategory.ArraysAndSeries, "Array of n zeros.", "arr_zeros(4)");
        Add("arr_ones", DslFunctionCategory.ArraysAndSeries, "Array of n ones.", "arr_ones(4)");
        Add("arr_fill", DslFunctionCategory.ArraysAndSeries, "Array of length n filled with val.", "arr_fill(4, 2.5)");
        Add("arr_concat", DslFunctionCategory.ArraysAndSeries, "Concatenates arrays a and b.", "arr_concat([1, 2], [3, 4])");
        Add("arr_reverse", DslFunctionCategory.ArraysAndSeries, "Reverses element order of array a.", "arr_reverse([1, 2, 3])");
        Add("arr_unique", DslFunctionCategory.ArraysAndSeries, "Sorted distinct values of array a.", "arr_unique([3, 1, 3, 2])");
        Add("arr_clip", DslFunctionCategory.ArraysAndSeries, "Element-wise clamp of array a into [lo, hi].", "arr_clip([-1, 5, 12], 0, 10)");
        Add("arr_shift", DslFunctionCategory.ArraysAndSeries, "Shifts a by k positions (k > 0 lag, k < 0 lead) using fill.", "arr_shift([10, 20, 30], 1, 0)");
        Add("arr_map", DslFunctionCategory.ArraysAndSeries, "Evaluates expr per element var in arr.", "arr_map(x * 2, x, [1, 2, 3])");
        Add("arr_filter", DslFunctionCategory.ArraysAndSeries, "Keeps elements where predExpr != 0.", "arr_filter(x > 2, x, [1, 2, 3, 4])");
        Add("arr_reduce", DslFunctionCategory.ArraysAndSeries, "Folds arr from left starting with init.", "arr_reduce(acc + x, acc, x, [1, 2, 3], 0)");
        Add("arr_scan", DslFunctionCategory.ArraysAndSeries, "Inclusive prefix scan emitting each accumulator state.", "arr_scan(acc + x, acc, x, [1, 2, 3], 0)");
        Add("arr_zip_map", DslFunctionCategory.ArraysAndSeries, "Evaluates expr pairwise over a and b.", "arr_zip_map(a + b, a, b, [1, 2], [3, 4])");
        Add("arr_scan_state", DslFunctionCategory.ArraysAndSeries, "Multi-state synchronous scan emitting outputIndex series.", "arr_scan_state([s0 + x, s1 + 1], [s0, s1], x, [1, 2, 3], [0, 0], 0)");
        Add("arr_reduce_state", DslFunctionCategory.ArraysAndSeries, "Multi-state synchronous fold returning final state vector.", "arr_reduce_state([s0 + x, s1 + 1], [s0, s1], x, [1, 2, 3], [0, 0])");
        Add("arr_rolling_map", DslFunctionCategory.ArraysAndSeries, "Evaluates expr over each trailing window of length w.", "arr_rolling_map(avg(w), w, [1, 2, 3, 4], 2)");
        Add("arr_where", DslFunctionCategory.ArraysAndSeries, "Element-wise select: condArr[i] != 0 ? trueArr[i] : falseArr[i].", "arr_where([1, 0, 1], [10, 20, 30], [0, 0, 0])");
        Add("arr_argwhere", DslFunctionCategory.ArraysAndSeries, "0-based indices where cond[i] != 0.", "arr_argwhere([0, 1, 0, 1])");
        Add("arr_bars_since", DslFunctionCategory.ArraysAndSeries, "Bars elapsed since last cond[i] != 0 (fill before first).", "arr_bars_since([0, 1, 0, 0], -1)");
        Add("arr_value_when", DslFunctionCategory.ArraysAndSeries, "Value of src at nth most recent cond != 0.", "arr_value_when([0, 1, 0, 1], [10, 20, 30, 40], 1, 0)");
        Add("arr_ffill", DslFunctionCategory.ArraysAndSeries, "Causal forward-fill where validMask != 0.", "arr_ffill([10, 0, 30, 0], [1, 0, 1, 0], 0)");
        Add("cross_over", DslFunctionCategory.ArraysAndSeries, "1 where a crosses strictly above b, else 0.", "cross_over([1, 3, 2], [2, 2, 2])");
        Add("cross_under", DslFunctionCategory.ArraysAndSeries, "1 where a crosses strictly below b, else 0.", "cross_under([3, 1, 2], [2, 2, 2])");
        Add("arr_rolling_max", DslFunctionCategory.ArraysAndSeries, "Causal rolling window maximum over w bars.", "arr_rolling_max([1, 5, 2, 4], 2, 0)");
        Add("arr_rolling_min", DslFunctionCategory.ArraysAndSeries, "Causal rolling window minimum over w bars.", "arr_rolling_min([5, 1, 4, 2], 2, 0)");
        Add("arr_rolling_bars_since_max", DslFunctionCategory.ArraysAndSeries, "Bars since rolling maximum within window w.", "arr_rolling_bars_since_max([1, 5, 2, 4], 3, -1)");
        Add("arr_rolling_bars_since_min", DslFunctionCategory.ArraysAndSeries, "Bars since rolling minimum within window w.", "arr_rolling_bars_since_min([5, 1, 4, 2], 3, -1)");
        Add("arr_rolling_corr", DslFunctionCategory.ArraysAndSeries, "Causal rolling Pearson correlation over window w.", "arr_rolling_corr([1, 2, 3, 4], [2, 4, 6, 8], 3, 0)");
        Add("arr_zip_rolling_map", DslFunctionCategory.ArraysAndSeries, "Multivariate causal rolling map across multiple arrays.", "arr_zip_rolling_map(avg(x) - avg(y), [x, y], [a, b], 3, 0)");
        Add("align_asof", DslFunctionCategory.ArraysAndSeries, "Backward-only as-of alignment from srcTimes onto targetTimes.", "align_asof([1, 3, 5], [1, 4], [10, 40], 0)");
        Add("arr_session_range", DslFunctionCategory.ArraysAndSeries, "Causal opening-range high/low/mid per sessionIds.", "arr_session_range([10, 12, 11], [9, 10, 10], [1, 1, 1], 2, 0, 0)");
        Add("pivot_high_causal", DslFunctionCategory.ArraysAndSeries, "Confirmed causal pivot-high values (lagged by right bars).", "pivot_high_causal([1, 3, 5, 2, 1], 1, 1, 0)");
        Add("pivot_low_causal", DslFunctionCategory.ArraysAndSeries, "Confirmed causal pivot-low values (lagged by right bars).", "pivot_low_causal([5, 3, 1, 2, 4], 1, 1, 0)");
        Add("zigzag_causal", DslFunctionCategory.ArraysAndSeries, "Causal ZigZag swings confirmed strictly after reversal.", "zigzag_causal(h, l, 5, 0)");
        Add("rdp_simplify", DslFunctionCategory.ArraysAndSeries, "Ramer-Douglas-Peucker polyline vertex mask/indices.", "rdp_simplify([1, 2, 1.1, 4, 1], 0.5)");
        Add("pip_extract", DslFunctionCategory.ArraysAndSeries, "Extracts k perceptually important points (PIPs).", "pip_extract([1, 5, 2, 8, 3], 3)");
        Add("vp_bins", DslFunctionCategory.ArraysAndSeries, "Volume-at-price histogram across nBins bins.", "vp_bins([10, 11, 12], [100, 200, 150], 3)");
        Add("vp_poc", DslFunctionCategory.ArraysAndSeries, "Point-of-control price from volume profile.", "vp_poc([10, 11, 12], [100, 300, 150], 3)");
        Add("vp_value_area", DslFunctionCategory.ArraysAndSeries, "Volume profile Value Area [VAL, POC, VAH].", "vp_value_area([10, 11, 12], [100, 300, 150], 3, 0.7)");
        Add("dtw_distance", DslFunctionCategory.ArraysAndSeries, "Dynamic Time Warping distance between series and template.", "dtw_distance([1, 2, 3, 2], [1, 2, 2])");
        Add("cusum_filter", DslFunctionCategory.ArraysAndSeries, "Symmetric CUSUM event flags (+1 / -1 / 0).", "cusum_filter([100, 105, 106, 98], 3)");
        Add("arr_interp_at", DslFunctionCategory.ArraysAndSeries, "Piecewise-linear interpolation between sparse integer indices.", "arr_interp_at([0, 3], [10, 40], 0)");
        Add("diff_lag", DslFunctionCategory.ArraysAndSeries, "Latest kth-lag difference of order (1 or 2).", "diff_lag([10, 12, 15], 1)");
        Add("diff_lag_series", DslFunctionCategory.ArraysAndSeries, "Full series of kth-lag differences.", "diff_lag_series([10, 12, 15], 1)");
        Add("diff_pct", DslFunctionCategory.ArraysAndSeries, "Latest kth-lag percentage return series.", "diff_pct([100, 105, 110], 1)");
        Add("acf", DslFunctionCategory.ArraysAndSeries, "Sample autocorrelation at lag.", "acf([1, 2, 3, 4, 5], 1)");
        Add("acf_series", DslFunctionCategory.ArraysAndSeries, "Autocorrelation values for lags 1..maxLag.", "acf_series([1, 2, 3, 4, 5], 2)");
        Add("pacf", DslFunctionCategory.ArraysAndSeries, "Partial autocorrelation at lag.", "pacf([1, 2, 3, 4, 5], 1)");
        Add("pacf_series", DslFunctionCategory.ArraysAndSeries, "Partial autocorrelations for lags 1..maxLag.", "pacf_series([1, 2, 3, 4, 5], 2)");
        Add("adf_test", DslFunctionCategory.ArraysAndSeries, "Augmented Dickey-Fuller unit-root test [tStat, pApprox].", "adf_test(series, 1)");
        Add("kpss_stat", DslFunctionCategory.ArraysAndSeries, "KPSS stationarity test statistic.", "kpss_stat(series)");
        Add("hurst_rs", DslFunctionCategory.ArraysAndSeries, "Rescaled-range (R/S) Hurst exponent estimate.", "hurst_rs(series)");
        Add("hurst_dfa", DslFunctionCategory.ArraysAndSeries, "Detrended Fluctuation Analysis (DFA) Hurst exponent.", "hurst_dfa(series)");
        Add("garch11_fit", DslFunctionCategory.ArraysAndSeries, "Fits GARCH(1,1) parameters [omega, alpha, beta, logLik].", "garch11_fit(returns)");
        Add("kalman_1d_filter", DslFunctionCategory.ArraysAndSeries, "1D scalar local-level Kalman filter state estimates.", "kalman_1d_filter([1, 2, 3, 4], 0.1, 1.0)");
        Add("granger_test", DslFunctionCategory.ArraysAndSeries, "Granger causality test x -> y [fStat, pValue].", "granger_test(x, y, 2)");
        Add("johansen_test", DslFunctionCategory.ArraysAndSeries, "Johansen cointegration test [traceStat, maxEigStat].", "johansen_test(x, y)");
        Add("arima_fit", DslFunctionCategory.ArraysAndSeries, "Fits ARIMA(p, d, q) returning AR/MA coeffs, sigma2, AIC.", "arima_fit(series, 1, 0, 0)");
        Add("arima_forecast", DslFunctionCategory.ArraysAndSeries, "Multi-step ARIMA(p, d, q) forecasts and SEs [yhat..., se...].", "arima_forecast(series, 1, 0, 0, 5)");

        // ---- 6. Matrices, Linear Algebra & Regression ----
        Add("det2", DslFunctionCategory.MatricesAndLinearAlgebra, "Determinant of a 2x2 matrix.", "det2(1, 2, 3, 4)");
        Add("det3", DslFunctionCategory.MatricesAndLinearAlgebra, "Determinant of a 3x3 matrix.", "det3(1, 0, 0, 0, 2, 0, 0, 0, 3)");
        Add("solve2_x", DslFunctionCategory.MatricesAndLinearAlgebra, "x solution of 2x2 linear system A*x = b.", "solve2_x(2, 1, 1, 3, 5, 5)");
        Add("solve2_y", DslFunctionCategory.MatricesAndLinearAlgebra, "y solution of 2x2 linear system A*x = b.", "solve2_y(2, 1, 1, 3, 5, 5)");
        Add("vec_dot", DslFunctionCategory.MatricesAndLinearAlgebra, "Dot product of vectors a and b.", "vec_dot([1, 2], [3, 4])");
        Add("vec_norm", DslFunctionCategory.MatricesAndLinearAlgebra, "Euclidean L2 norm of vector v.", "vec_norm([3, 4])");
        Add("vec_normalize", DslFunctionCategory.MatricesAndLinearAlgebra, "Unit vector v / ||v||_2.", "vec_normalize([3, 4])");
        Add("cross3d", DslFunctionCategory.MatricesAndLinearAlgebra, "3D cross product u x v.", "cross3d([1, 0, 0], [0, 1, 0])");
        Add("mat_eye", DslFunctionCategory.MatricesAndLinearAlgebra, "Row-major n x n identity matrix.", "mat_eye(3)");
        Add("mat_diag", DslFunctionCategory.MatricesAndLinearAlgebra, "Diagonal matrix constructed from vector v.", "mat_diag([1, 2, 3])");
        Add("mat_get", DslFunctionCategory.MatricesAndLinearAlgebra, "Reads element (r, c) from row-major matrix A.", "mat_get([1, 2, 3, 4], 2, 2, 1, 0)");
        Add("mat_set", DslFunctionCategory.MatricesAndLinearAlgebra, "Returns matrix A with (r, c) set to val.", "mat_set([1, 2, 3, 4], 2, 2, 0, 1, 9)");
        Add("mat_row", DslFunctionCategory.MatricesAndLinearAlgebra, "Extracts row r from row-major matrix A.", "mat_row([1, 2, 3, 4], 2, 2, 1)");
        Add("mat_col", DslFunctionCategory.MatricesAndLinearAlgebra, "Extracts column c from row-major matrix A.", "mat_col([1, 2, 3, 4], 2, 2, 0)");
        Add("mat_diag_extract", DslFunctionCategory.MatricesAndLinearAlgebra, "Extracts main diagonal of n x n matrix A.", "mat_diag_extract([1, 2, 3, 4], 2)");
        Add("mat_submatrix", DslFunctionCategory.MatricesAndLinearAlgebra, "Extracts rLen x cLen submatrix at (r0, c0).", "mat_submatrix(mat_eye(3), 3, 3, 0, 0, 2, 2)");
        Add("mat_hstack", DslFunctionCategory.MatricesAndLinearAlgebra, "Stacks equal-length columns into row-major matrix.", "mat_hstack([1, 2], [3, 4])");
        Add("mat_vstack", DslFunctionCategory.MatricesAndLinearAlgebra, "Stacks matrices A and B vertically with cols columns.", "mat_vstack([1, 2], [3, 4], 2)");
        Add("mat_transpose", DslFunctionCategory.MatricesAndLinearAlgebra, "Transpose of rows x cols matrix A.", "mat_transpose([1, 2, 3, 4, 5, 6], 2, 3)");
        Add("mat_transpose_rect", DslFunctionCategory.MatricesAndLinearAlgebra, "Transpose of rectangular rows x cols matrix A.", "mat_transpose_rect([1, 2, 3, 4, 5, 6], 2, 3)");
        Add("mat_add", DslFunctionCategory.MatricesAndLinearAlgebra, "Element-wise matrix sum A + B.", "mat_add([1, 2, 3, 4], [5, 6, 7, 8], 2, 2)");
        Add("mat_sub", DslFunctionCategory.MatricesAndLinearAlgebra, "Element-wise matrix difference A - B.", "mat_sub([5, 6, 7, 8], [1, 2, 3, 4], 2, 2)");
        Add("mat_scale", DslFunctionCategory.MatricesAndLinearAlgebra, "Multiplies matrix A by scalar c.", "mat_scale([1, 2, 3, 4], 2, 2, 3)");
        Add("mat_mul", DslFunctionCategory.MatricesAndLinearAlgebra, "Matrix product A * B.", "mat_mul([1, 2, 3, 4], 2, 2, [1, 0, 0, 1], 2, 2)");
        Add("mat_det", DslFunctionCategory.MatricesAndLinearAlgebra, "Determinant of n x n matrix A.", "mat_det([4, 7, 2, 6], 2)");
        Add("mat_trace", DslFunctionCategory.MatricesAndLinearAlgebra, "Trace (sum of diagonal) of n x n matrix A.", "mat_trace([1, 2, 3, 4], 2)");
        Add("mat_norm", DslFunctionCategory.MatricesAndLinearAlgebra, "Matrix norm (0=Frobenius, 1=L1, 2=Inf).", "mat_norm([1, 2, 3, 4], 2, 2, 0)");
        Add("mat_solve", DslFunctionCategory.MatricesAndLinearAlgebra, "Solves square linear system A*x = b.", "mat_solve([2, 1, 1, 3], 2, [5, 5])");
        Add("mat_inv", DslFunctionCategory.MatricesAndLinearAlgebra, "Inverse of nonsingular n x n matrix A.", "mat_inv([4, 7, 2, 6], 2)");
        Add("mat_pinv", DslFunctionCategory.MatricesAndLinearAlgebra, "Moore-Penrose pseudoinverse of matrix A.", "mat_pinv([1, 2, 3, 4, 5, 6], 3, 2)");
        Add("mat_rank", DslFunctionCategory.MatricesAndLinearAlgebra, "Numerical rank of matrix A via SVD.", "mat_rank([1, 0, 0, 1], 2, 2)");
        Add("mat_lstsq", DslFunctionCategory.MatricesAndLinearAlgebra, "Least-squares solution min ||A*x - b||_2.", "mat_lstsq([1, 1, 1, 2, 1, 3], 3, 2, [2, 3, 4])");
        Add("mat_chol", DslFunctionCategory.MatricesAndLinearAlgebra, "Lower Cholesky factor L of SPD matrix A = L*L^T.", "mat_chol([4, 2, 2, 3], 2)");
        Add("mat_qr_q", DslFunctionCategory.MatricesAndLinearAlgebra, "Orthogonal Q factor of QR decomposition.", "mat_qr_q([1, 1, 0, 1], 2, 2)");
        Add("mat_qr_r", DslFunctionCategory.MatricesAndLinearAlgebra, "Upper triangular R factor of QR decomposition.", "mat_qr_r([1, 1, 0, 1], 2, 2)");
        Add("mat_lu_l", DslFunctionCategory.MatricesAndLinearAlgebra, "Unit lower triangular L factor of LU decomposition.", "mat_lu_l([4, 3, 6, 3], 2)");
        Add("mat_lu_u", DslFunctionCategory.MatricesAndLinearAlgebra, "Upper triangular U factor of LU decomposition.", "mat_lu_u([4, 3, 6, 3], 2)");
        Add("mat_lu_p", DslFunctionCategory.MatricesAndLinearAlgebra, "Row permutation vector P of LU decomposition.", "mat_lu_p([4, 3, 6, 3], 2)");
        Add("mat_eig_sym_vals", DslFunctionCategory.MatricesAndLinearAlgebra, "Eigenvalues of symmetric n x n matrix A.", "mat_eig_sym_vals([2, 1, 1, 2], 2)");
        Add("mat_eig_sym_vecs", DslFunctionCategory.MatricesAndLinearAlgebra, "Orthonormal eigenvectors of symmetric matrix A.", "mat_eig_sym_vecs([2, 1, 1, 2], 2)");
        Add("mat_eig_re", DslFunctionCategory.MatricesAndLinearAlgebra, "Real parts of eigenvalues of general n x n matrix A.", "mat_eig_re([0, -1, 1, 0], 2)");
        Add("mat_eig_im", DslFunctionCategory.MatricesAndLinearAlgebra, "Imaginary parts of eigenvalues of general matrix A.", "mat_eig_im([0, -1, 1, 0], 2)");
        Add("mat_svd_s", DslFunctionCategory.MatricesAndLinearAlgebra, "Singular values of matrix A.", "mat_svd_s([1, 2, 3, 4], 2, 2)");
        Add("mat_svd_u", DslFunctionCategory.MatricesAndLinearAlgebra, "Left singular vectors U of matrix A.", "mat_svd_u([1, 2, 3, 4], 2, 2)");
        Add("mat_svd_vt", DslFunctionCategory.MatricesAndLinearAlgebra, "Transposed right singular vectors V^T of matrix A.", "mat_svd_vt([1, 2, 3, 4], 2, 2)");
        Add("mat_expm", DslFunctionCategory.MatricesAndLinearAlgebra, "Matrix exponential exp(A) of n x n matrix A.", "mat_expm([0, 1, -1, 0], 2)");
        Add("mat_kron", DslFunctionCategory.MatricesAndLinearAlgebra, "Kronecker tensor product A (x) B.", "mat_kron([1, 0, 0, 1], 2, 2, [1, 2, 3, 4], 2, 2)");
        Add("mat_rot2d", DslFunctionCategory.MatricesAndLinearAlgebra, "2x2 counter-clockwise rotation matrix for angleRad.", "mat_rot2d(pi / 4)");
        Add("mat_rot3d", DslFunctionCategory.MatricesAndLinearAlgebra, "3x3 Rodrigues rotation matrix around axis vector.", "mat_rot3d([0, 0, 1], pi / 2)");
        Add("mat_cond", DslFunctionCategory.MatricesAndLinearAlgebra, "Condition number of matrix A.", "mat_cond([1, 0, 0, 2], 2, 2)");
        Add("mat_rcond", DslFunctionCategory.MatricesAndLinearAlgebra, "Reciprocal condition number 1 / cond(A).", "mat_rcond([1, 0, 0, 2], 2, 2)");
        Add("mat_validate_corr", DslFunctionCategory.MatricesAndLinearAlgebra, "1 if R is a valid correlation matrix, else 0.", "mat_validate_corr([1, 0.5, 0.5, 1])");
        Add("mat_is_corr", DslFunctionCategory.MatricesAndLinearAlgebra, "Checks correlation matrix validity with optional PD check.", "mat_is_corr([1, 0.5, 0.5, 1])");
        Add("mat_nearest_corr", DslFunctionCategory.MatricesAndLinearAlgebra, "Projects symmetric matrix onto nearest correlation matrix.", "mat_nearest_corr([1, 1.2, 1.2, 1])");
        Add("mat_validate_cov", DslFunctionCategory.MatricesAndLinearAlgebra, "1 if S is a valid PSD/PD covariance matrix, else 0.", "mat_validate_cov([4, 1, 1, 4])");
        Add("mat_cov_to_corr", DslFunctionCategory.MatricesAndLinearAlgebra, "Converts covariance matrix S to correlation matrix.", "mat_cov_to_corr([4, 2, 2, 9])");
        Add("mat_cov_cols", DslFunctionCategory.MatricesAndLinearAlgebra, "Column-wise covariance matrix of rows x cols matrix X.", "mat_cov_cols([1, 2, 3, 4, 5, 6], 3, 2)");
        Add("mat_corr_cols", DslFunctionCategory.MatricesAndLinearAlgebra, "Column-wise correlation matrix of rows x cols matrix X.", "mat_corr_cols([1, 2, 3, 4, 5, 6], 3, 2)");
        Add("mahalanobis", DslFunctionCategory.MatricesAndLinearAlgebra, "Mahalanobis distance given inverse covariance covInv.", "mahalanobis([1, 2], [0, 0], [1, 0, 0, 1])");
        Add("ols_fit", DslFunctionCategory.MatricesAndLinearAlgebra, "Ordinary least squares coefficients beta for X and y.", "ols_fit([1, 1, 1, 2, 1, 3], [2, 4, 6])");
        Add("ols_predict", DslFunctionCategory.MatricesAndLinearAlgebra, "Predicts y for feature vector xNew using beta.", "ols_predict([1, 4], [0, 2])");
        Add("ols_stats", DslFunctionCategory.MatricesAndLinearAlgebra, "OLS diagnostics [r2, adjR2, rmse, fStat, pVal].", "ols_stats([1, 1, 1, 2, 1, 3, 1, 4], [2, 4, 5, 8])");
        Add("wls_fit", DslFunctionCategory.MatricesAndLinearAlgebra, "Weighted least squares coefficients using weights w.", "wls_fit([1, 1, 1, 2, 1, 3], [2, 4, 6], [1, 1, 1])");
        Add("wls_predict", DslFunctionCategory.MatricesAndLinearAlgebra, "Predicts y for xNew using WLS beta.", "wls_predict([1, 4], [0, 2])");
        Add("wls_stats", DslFunctionCategory.MatricesAndLinearAlgebra, "Weighted regression diagnostics [r2, adjR2, rmse, seReg, sse].", "wls_stats([1, 1, 1, 2, 1, 3], [2, 4, 6], [0, 2])");
        Add("ridge_fit", DslFunctionCategory.MatricesAndLinearAlgebra, "L2-regularized ridge regression coefficients.", "ridge_fit([1, 1, 1, 2, 1, 3], [2, 4, 6], 0.1)");
        Add("poly_project", DslFunctionCategory.MatricesAndLinearAlgebra, "Polynomial regression multi-step projection of series.", "poly_project([1, 4, 9, 16], 2, 2)");
        Add("pca_project", DslFunctionCategory.MatricesAndLinearAlgebra, "Projects X onto top k principal components.", "pca_project([1, 2, 3, 4, 5, 6], 3, 2, 1)");
        Add("reg_exp_fit", DslFunctionCategory.MatricesAndLinearAlgebra, "Fits exponential curve y = a * exp(b*x) [a, b, r2].", "reg_exp_fit([0, 1, 2], [1, 2.718, 7.389])");
        Add("reg_log_fit", DslFunctionCategory.MatricesAndLinearAlgebra, "Fits logarithmic curve y = a + b * ln(x) [a, b, r2].", "reg_log_fit([1, 2, 4], [0, 0.693, 1.386])");
        Add("reg_pow_fit", DslFunctionCategory.MatricesAndLinearAlgebra, "Fits power-law curve y = a * x^b [a, b, r2].", "reg_pow_fit([1, 2, 3], [1, 4, 9])");
        Add("reg_logistic_fit", DslFunctionCategory.MatricesAndLinearAlgebra, "Fits binary logistic regression [b0, b1, logLik].", "reg_logistic_fit([0, 1, 2, 3], [0, 0, 1, 1])");

        // ---- 7. Technical Indicator Bridge (ind_*) ----
        Add("ind_sma", DslFunctionCategory.Indicators, "Simple Moving Average (warm-up filled with fill).", "ind_sma(px, px[0], 20)");
        Add("ind_ema", DslFunctionCategory.Indicators, "Exponential Moving Average seeded by initial SMA.", "ind_ema(px, px[0], 12)");
        Add("ind_rsi", DslFunctionCategory.Indicators, "Relative Strength Index (0..100).", "ind_rsi(px, 50, 14)");
        Add("ind_macd", DslFunctionCategory.Indicators, "MACD (out: 0=MACD, 1=Signal, 2=Histogram).", "ind_macd(px, 0, 12, 26, 9, 0)");
        Add("ind_bb", DslFunctionCategory.Indicators, "Bollinger Bands (out: 0=Middle, 1=Upper, 2=Lower).", "ind_bb(px, px[0], 20, 2, 1)");
        Add("ind_atr", DslFunctionCategory.Indicators, "Average True Range over High/Low/Close arrays.", "ind_atr(h, l, c, 0, 14)");
        Add("ind_adx", DslFunctionCategory.Indicators, "ADX / +DI / -DI (out: 0=ADX, 1=+DI, 2=-DI).", "ind_adx(h, l, c, 0, 14, 0)");
        Add("ind_stoch", DslFunctionCategory.Indicators, "Stochastic Oscillator (out: 0=Slow%K, 1=Slow%D).", "ind_stoch(h, l, c, 50, 14, 3, 3, 0)");
        Add("ind_obv", DslFunctionCategory.Indicators, "On-Balance Volume cumulative flow.", "ind_obv(c, vol, 0)");

        // ---- 8. Quantitative Finance, Dates, Portfolio & Risk ----
        Add("bayes", DslFunctionCategory.FinanceAndRisk, "Bayes posterior P(A|B) = P(A)*P(B|A)/P(B).", "bayes(0.1, 0.8, 0.2)");
        Add("bs_price", DslFunctionCategory.FinanceAndRisk, "Black-Scholes-Merton European option price.", "bs_price(100, 100, 1, 0.05, 0.2, 1)");
        Add("bs_delta", DslFunctionCategory.FinanceAndRisk, "Black-Scholes option Delta.", "bs_delta(100, 100, 1, 0.05, 0.2, 1)");
        Add("bs_gamma", DslFunctionCategory.FinanceAndRisk, "Black-Scholes option Gamma.", "bs_gamma(100, 100, 1, 0.05, 0.2)");
        Add("bs_vega", DslFunctionCategory.FinanceAndRisk, "Black-Scholes option Vega.", "bs_vega(100, 100, 1, 0.05, 0.2)");
        Add("bs_theta", DslFunctionCategory.FinanceAndRisk, "Black-Scholes option Theta (per year).", "bs_theta(100, 100, 1, 0.05, 0.2, 1)");
        Add("bs_rho", DslFunctionCategory.FinanceAndRisk, "Black-Scholes option Rho.", "bs_rho(100, 100, 1, 0.05, 0.2, 1)");
        Add("bs_implied_vol", DslFunctionCategory.FinanceAndRisk, "Implied volatility from Black-Scholes option price.", "bs_implied_vol(10.45, 100, 100, 1, 0.05, 1)");
        Add("binomial_option_price", DslFunctionCategory.FinanceAndRisk, "CRR binomial tree price for European/American option.", "binomial_option_price(100, 100, 1, 0.05, 0.2, 1, 1, 50)");
        Add("binomial_option_price_div", DslFunctionCategory.FinanceAndRisk, "CRR binomial option price with continuous dividend yield q.", "binomial_option_price_div(100, 100, 1, 0.05, 0.02, 0.2, 50, 1)");
        Add("futures_fair_value", DslFunctionCategory.FinanceAndRisk, "Cost-of-carry futures fair value spot * exp((r - q)*T).", "futures_fair_value(100, 0.05, 0.02, 0.5)");
        Add("put_call_parity_put", DslFunctionCategory.FinanceAndRisk, "Implied put price from call via put-call parity.", "put_call_parity_put(10, 100, 100, 1, 0.05)");
        Add("put_call_parity_call", DslFunctionCategory.FinanceAndRisk, "Implied call price from put via put-call parity.", "put_call_parity_call(6, 100, 100, 1, 0.05)");
        Add("irs_fixed_rate", DslFunctionCategory.FinanceAndRisk, "Par fixed swap rate from discount factors and accruals.", "irs_fixed_rate([0.98, 0.96], [0.5, 0.5])");
        Add("npv", DslFunctionCategory.FinanceAndRisk, "Net present value of periodic cash flows cf at rate.", "npv(0.1, [-100, 60, 60])");
        Add("irr", DslFunctionCategory.FinanceAndRisk, "Internal rate of return of periodic cash flows cf.", "irr([-100, 60, 60])");
        Add("date_serial", DslFunctionCategory.FinanceAndRisk, "Days since 1970-01-01 for calendar date (yyyy, mm, dd).", "date_serial(2026, 1, 15)");
        Add("days_between", DslFunctionCategory.FinanceAndRisk, "Exact calendar days d2 - d1.", "days_between(date_serial(2026, 1, 1), date_serial(2026, 2, 1))");
        Add("yearfrac", DslFunctionCategory.FinanceAndRisk, "Day-count year fraction (basis 0..4).", "yearfrac(date_serial(2026, 1, 1), date_serial(2026, 7, 1), 1)");
        Add("xnpv", DslFunctionCategory.FinanceAndRisk, "Irregular-date net present value (ACT/365).", "xnpv(0.1, [-100, 115], [date_serial(2026, 1, 1), date_serial(2027, 1, 1)])");
        Add("xirr", DslFunctionCategory.FinanceAndRisk, "Irregular-date internal rate of return.", "xirr([-100, 115], [date_serial(2026, 1, 1), date_serial(2027, 1, 1)])");
        Add("max_drawdown", DslFunctionCategory.FinanceAndRisk, "Maximum peak-to-trough drawdown fraction of equity curve.", "max_drawdown([100, 120, 90, 110])");
        Add("cvar_emp", DslFunctionCategory.FinanceAndRisk, "Empirical Conditional VaR (Expected Shortfall) of returns.", "cvar_emp([-0.05, -0.02, 0.01, 0.03], 0.95)");
        Add("shannon_entropy", DslFunctionCategory.FinanceAndRisk, "Shannon entropy -sum(p * ln(p)) in nats.", "shannon_entropy([0.5, 0.5])");
        Add("kl_divergence", DslFunctionCategory.FinanceAndRisk, "Kullback-Leibler divergence D_KL(p || q) in nats.", "kl_divergence([0.5, 0.5], [0.25, 0.75])");
        Add("simple_interest", DslFunctionCategory.FinanceAndRisk, "Simple interest amount P * r * t.", "simple_interest(1000, 0.05, 3)");
        Add("compound_amount", DslFunctionCategory.FinanceAndRisk, "Future value with discrete compounding.", "compound_amount(1000, 0.05, 3, 12)");
        Add("compound_interest", DslFunctionCategory.FinanceAndRisk, "Compound interest earned (amount - principal).", "compound_interest(1000, 0.05, 3, 12)");
        Add("continuous_compound", DslFunctionCategory.FinanceAndRisk, "Continuous compounding P * exp(r * t).", "continuous_compound(1000, 0.05, 3)");
        Add("eff_rate", DslFunctionCategory.FinanceAndRisk, "Effective annual rate from nominal rate.", "eff_rate(0.06, 12)");
        Add("nom_rate", DslFunctionCategory.FinanceAndRisk, "Nominal annual rate from effective annual rate.", "nom_rate(0.0616778, 12)");
        Add("tvm_fv", DslFunctionCategory.FinanceAndRisk, "Time-value-of-money future value.", "tvm_fv(0.05, 10, -100, 0, 0)");
        Add("tvm_pv", DslFunctionCategory.FinanceAndRisk, "Time-value-of-money present value.", "tvm_pv(0.05, 10, -100, 0, 0)");
        Add("tvm_pmt", DslFunctionCategory.FinanceAndRisk, "Periodic level payment for loan/annuity.", "tvm_pmt(0.05, 10, 1000, 0, 0)");
        Add("tvm_nper", DslFunctionCategory.FinanceAndRisk, "Number of periods for TVM annuity.", "tvm_nper(0.05, -129.5, 1000, 0, 0)");
        Add("tvm_rate", DslFunctionCategory.FinanceAndRisk, "Solves periodic interest rate for TVM cash flows.", "tvm_rate(10, -129.5046, 1000)");
        Add("loan_ipmt", DslFunctionCategory.FinanceAndRisk, "Interest portion of payment at period per.", "loan_ipmt(0.05, 1, 10, 1000)");
        Add("loan_ppmt", DslFunctionCategory.FinanceAndRisk, "Principal portion of payment at period per.", "loan_ppmt(0.05, 1, 10, 1000)");
        Add("loan_balance", DslFunctionCategory.FinanceAndRisk, "Remaining loan balance after period per.", "loan_balance(0.05, 1, 10, 1000)");
        Add("loan_equal_principal_pmt", DslFunctionCategory.FinanceAndRisk, "Equal-principal schedule [totalPmt, principalPmt, interestPmt, balance].", "loan_equal_principal_pmt(1000, 0.05, 1, 10)");
        Add("per", DslFunctionCategory.FinanceAndRisk, "Price-to-Earnings ratio price / eps.", "per(150, 10)");
        Add("pbr", DslFunctionCategory.FinanceAndRisk, "Price-to-Book ratio price / bps.", "pbr(150, 75)");
        Add("roe", DslFunctionCategory.FinanceAndRisk, "Return on Equity netIncome / equity.", "roe(15, 100)");
        Add("roa", DslFunctionCategory.FinanceAndRisk, "Return on Assets netIncome / totalAssets.", "roa(15, 250)");
        Add("div_yield", DslFunctionCategory.FinanceAndRisk, "Dividend yield annualDividend / price.", "div_yield(3.5, 100)");
        Add("ddm_gordon", DslFunctionCategory.FinanceAndRisk, "Gordon Growth Model fair value D1 / (r - g).", "ddm_gordon(4, 0.08, 0.03)");
        Add("capm_er", DslFunctionCategory.FinanceAndRisk, "CAPM expected return rf + beta*(Rm - rf).", "capm_er(0.03, 1.2, 0.08)");
        Add("wacc", DslFunctionCategory.FinanceAndRisk, "Weighted Average Cost of Capital.", "wacc(600, 400, 0.09, 0.05, 0.25)");
        Add("cagr", DslFunctionCategory.FinanceAndRisk, "Compound Annual Growth Rate.", "cagr(100, 200, 5)");
        Add("sharpe_ratio", DslFunctionCategory.FinanceAndRisk, "Annualized Sharpe ratio of period returns.", "sharpe_ratio([0.01, 0.02, -0.005, 0.015], 0, 252)");
        Add("sortino_ratio", DslFunctionCategory.FinanceAndRisk, "Annualized Sortino ratio using downside deviation.", "sortino_ratio([0.01, 0.02, -0.005, 0.015], 0, 252)");
        Add("beta_ols", DslFunctionCategory.FinanceAndRisk, "OLS market beta Cov(asset, bench) / Var(bench).", "beta_ols([0.01, 0.02, -0.01], [0.008, 0.015, -0.005])");
        Add("treynor_ratio", DslFunctionCategory.FinanceAndRisk, "Treynor excess return per unit of beta.", "treynor_ratio([0.01, 0.02, -0.01], [0.008, 0.015, -0.005], 0, 252)");
        Add("info_ratio", DslFunctionCategory.FinanceAndRisk, "Information ratio of active returns over benchmark.", "info_ratio([0.01, 0.02, -0.01], [0.008, 0.015, -0.005], 252)");
        Add("alpha_jensen", DslFunctionCategory.FinanceAndRisk, "Annualized Jensen's alpha vs benchmark.", "alpha_jensen([0.01, 0.02, -0.01], [0.008, 0.015, -0.005], 0, 252)");
        Add("bond_price", DslFunctionCategory.FinanceAndRisk, "Clean fixed-coupon bond price per face value.", "bond_price(100, 0.05, 0.04, 5, 2)");
        Add("bond_price_dirty", DslFunctionCategory.FinanceAndRisk, "Dirty bond price including fractional accrued interest.", "bond_price_dirty(100, 0.05, 0.04, 45, 180, 10, 2)");
        Add("bond_ytm", DslFunctionCategory.FinanceAndRisk, "Yield to maturity from clean bond price.", "bond_ytm(104.49, 100, 0.05, 5, 2)");
        Add("bond_current_yield", DslFunctionCategory.FinanceAndRisk, "Annual coupon divided by bond price.", "bond_current_yield(100, 0.05, 95)");
        Add("bond_accrued_interest", DslFunctionCategory.FinanceAndRisk, "Accrued coupon interest over daysAccrued.", "bond_accrued_interest(100, 0.05, 45, 180, 2)");
        Add("bond_mac_duration", DslFunctionCategory.FinanceAndRisk, "Macaulay duration in years.", "bond_mac_duration(100, 0.05, 0.04, 5, 2)");
        Add("bond_mod_duration", DslFunctionCategory.FinanceAndRisk, "Modified duration (-dP/P per dY).", "bond_mod_duration(100, 0.05, 0.04, 5, 2)");
        Add("bond_convexity", DslFunctionCategory.FinanceAndRisk, "Bond price convexity.", "bond_convexity(100, 0.05, 0.04, 5, 2)");
        Add("bond_dv01", DslFunctionCategory.FinanceAndRisk, "Dollar value of 1 basis point (0.01% yield shift).", "bond_dv01(100, 0.05, 0.04, 5, 2)");
        Add("fx_cross_rate", DslFunctionCategory.FinanceAndRisk, "Cross exchange rate from two legs.", "fx_cross_rate(1.10, 150)");
        Add("fx_forward_rate", DslFunctionCategory.FinanceAndRisk, "Covered interest parity FX forward rate.", "fx_forward_rate(150, 0.005, 0.05, 90, 360)");
        Add("fx_swap_points", DslFunctionCategory.FinanceAndRisk, "FX forward swap points (forward - spot) / pipSize.", "fx_swap_points(150, 0.005, 0.05, 90, 360, 0.01)");
        Add("fx_pip_value", DslFunctionCategory.FinanceAndRisk, "Monetary value of 1 pip for lotUnits.", "fx_pip_value(0.01, 10000, 1)");
        Add("fx_required_margin", DslFunctionCategory.FinanceAndRisk, "Required initial margin notionalUnits * rate / leverage.", "fx_required_margin(10000, 150, 25)");
        Add("fx_effective_leverage", DslFunctionCategory.FinanceAndRisk, "Effective leverage positionValue / equity.", "fx_effective_leverage(1500000, 100000)");
        Add("fx_stopout_rate", DslFunctionCategory.FinanceAndRisk, "Exchange rate triggering margin stop-out.", "fx_stopout_rate(150, 100000, 10000, 1, 0.04, 0.5)");
        Add("port_return", DslFunctionCategory.FinanceAndRisk, "Portfolio expected return w^T * r.", "port_return([0.6, 0.4], [0.08, 0.04])");
        Add("port_variance", DslFunctionCategory.FinanceAndRisk, "Portfolio variance w^T * Cov * w.", "port_variance([0.5, 0.5], [0.04, 0.01, 0.01, 0.09])");
        Add("port_vol", DslFunctionCategory.FinanceAndRisk, "Portfolio volatility sqrt(w^T * Cov * w * periods).", "port_vol([0.5, 0.5], [0.04, 0.01, 0.01, 0.09])");
        Add("port_mrc", DslFunctionCategory.FinanceAndRisk, "Marginal risk contribution per asset.", "port_mrc([0.5, 0.5], [0.04, 0.01, 0.01, 0.09])");
        Add("port_crc", DslFunctionCategory.FinanceAndRisk, "Component risk contribution (sums to portfolio vol).", "port_crc([0.5, 0.5], [0.04, 0.01, 0.01, 0.09])");
        Add("tracking_error", DslFunctionCategory.FinanceAndRisk, "Annualized tracking error vs benchmark.", "tracking_error([0.01, 0.02, -0.01], [0.008, 0.015, -0.005], 252)");
        Add("kelly_fraction", DslFunctionCategory.FinanceAndRisk, "Optimal Kelly bet fraction p - (1 - p) / b.", "kelly_fraction(0.55, 1.5)");
        Add("port_min_var_weights", DslFunctionCategory.FinanceAndRisk, "Global minimum-variance portfolio weights.", "port_min_var_weights([0.04, 0.01, 0.01, 0.09])");
        Add("mvnorm_logpdf", DslFunctionCategory.FinanceAndRisk, "Multivariate Normal log-PDF at vector x.", "mvnorm_logpdf([0, 0], [0, 0], [1, 0, 0, 1])");
        Add("copula_gauss_cdf", DslFunctionCategory.FinanceAndRisk, "Bivariate Gaussian copula C(u, v; rho).", "copula_gauss_cdf(0.5, 0.5, 0.6)");

        // ---- 9. Numerical Analysis, Solvers, Quadrature, Optimization & Signal ----
        Add("solve_linear", DslFunctionCategory.NumericalAndOptimization, "Solves a*x + b = 0 (-b / a).", "solve_linear(2, -6)");
        Add("quad_discriminant", DslFunctionCategory.NumericalAndOptimization, "Quadratic discriminant b^2 - 4*a*c.", "quad_discriminant(1, -5, 6)");
        Add("quad_root_min", DslFunctionCategory.NumericalAndOptimization, "Smaller real root of a*x^2 + b*x + c = 0.", "quad_root_min(1, -5, 6)");
        Add("quad_root_max", DslFunctionCategory.NumericalAndOptimization, "Larger real root of a*x^2 + b*x + c = 0.", "quad_root_max(1, -5, 6)");
        Add("solve_cubic", DslFunctionCategory.NumericalAndOptimization, "Sorted real roots of cubic a*x^3 + b*x^2 + c*x + d = 0.", "solve_cubic(1, -6, 11, -6)");
        Add("solve_quartic", DslFunctionCategory.NumericalAndOptimization, "Sorted real roots of quartic equation.", "solve_quartic(1, 0, -5, 0, 4)");
        Add("polyval", DslFunctionCategory.NumericalAndOptimization, "Evaluates polynomial [c_n, ..., c_0] at x via Horner.", "polyval([1, -3, 2], 5)");
        Add("poly_roots_re", DslFunctionCategory.NumericalAndOptimization, "Real parts of all polynomial roots.", "poly_roots_re([1, 0, 1])");
        Add("poly_roots_im", DslFunctionCategory.NumericalAndOptimization, "Imaginary parts of all polynomial roots.", "poly_roots_im([1, 0, 1])");
        Add("diff_central", DslFunctionCategory.NumericalAndOptimization, "Central finite-difference derivative df/dx at x.", "diff_central(x^3, x, 2)");
        Add("fd_forward", DslFunctionCategory.NumericalAndOptimization, "Forward finite difference (f(x+h) - f(x)) / h.", "fd_forward(x^2, x, 3, 1e-4)");
        Add("fd_backward", DslFunctionCategory.NumericalAndOptimization, "Backward finite difference (f(x) - f(x-h)) / h.", "fd_backward(x^2, x, 3, 1e-4)");
        Add("fd_central", DslFunctionCategory.NumericalAndOptimization, "Central finite-difference derivative at x.", "fd_central(sin(x), x, 0, 1e-4)");
        Add("fd_second", DslFunctionCategory.NumericalAndOptimization, "Second derivative finite difference f''(x).", "fd_second(x^3, x, 2, 1e-3)");
        Add("fd_richardson", DslFunctionCategory.NumericalAndOptimization, "Richardson-extrapolated derivative estimate.", "fd_richardson(exp(x), x, 1, 0.01, 2)");
        Add("fd_pde_1d", DslFunctionCategory.NumericalAndOptimization, "1D heat/diffusion PDE time-stepping from u0.", "fd_pde_1d([0, 1, 0], 0.1, 0.5, 0.1, 5)");
        Add("root_brent", DslFunctionCategory.NumericalAndOptimization, "Brent root finder on bracket [a, b].", "root_brent(x^2 - 2, x, 1, 2)");
        Add("root_newton", DslFunctionCategory.NumericalAndOptimization, "Newton-Raphson root finder starting at x0.", "root_newton(x^2 - 2, x, 1.5)");
        Add("root_secant", DslFunctionCategory.NumericalAndOptimization, "Secant root finder starting from x0, x1.", "root_secant(x^2 - 2, x, 1, 2)");
        Add("inv_func", DslFunctionCategory.NumericalAndOptimization, "Solves expr(var) = yTarget on bracket [a, b].", "inv_func(exp(x), x, 5, 0, 3)");
        Add("fsolve", DslFunctionCategory.NumericalAndOptimization, "Multivariate nonlinear system solver F(vars) = 0.", "fsolve([x + y - 3, x - y - 1], [x, y], [0, 0])");
        Add("quad_trapz", DslFunctionCategory.NumericalAndOptimization, "Composite trapezoidal quadrature on [a, b] with n panels.", "quad_trapz(x^2, x, 0, 1, 100)");
        Add("quad_simpson", DslFunctionCategory.NumericalAndOptimization, "Composite Simpson quadrature on [a, b] with even n.", "quad_simpson(x^3, x, 0, 1, 50)");
        Add("quad_de", DslFunctionCategory.NumericalAndOptimization, "Double-exponential (tanh-sinh) adaptive quadrature.", "quad_de(1 / sqrt(x), x, 0, 1)");
        Add("quad_gauss_legendre", DslFunctionCategory.NumericalAndOptimization, "Gauss-Legendre quadrature (n in {4, 8, 16, 32, 64}).", "quad_gauss_legendre(cos(x), x, 0, 1, 16)");
        Add("quad_gk21", DslFunctionCategory.NumericalAndOptimization, "Adaptive Gauss-Kronrod 21-point quadrature.", "quad_gk21(exp(-x^2), x, 0, 1)");
        Add("quad_romberg", DslFunctionCategory.NumericalAndOptimization, "Romberg extrapolation quadrature on [a, b].", "quad_romberg(sin(x), x, 0, pi)");
        Add("quad_gauss_chebyshev", DslFunctionCategory.NumericalAndOptimization, "Gauss-Chebyshev quadrature (kind 1 or 2).", "quad_gauss_chebyshev(x^2, x, 1, 16)");
        Add("quad_gauss_laguerre", DslFunctionCategory.NumericalAndOptimization, "Gauss-Laguerre quadrature on [0, inf).", "quad_gauss_laguerre(x, x, 0, 16)");
        Add("quad_gauss_hermite", DslFunctionCategory.NumericalAndOptimization, "Gauss-Hermite quadrature with exp(-x^2) weight.", "quad_gauss_hermite(x^2, x, 16)");
        Add("quad_gauss_jacobi", DslFunctionCategory.NumericalAndOptimization, "Gauss-Jacobi quadrature on [-1, 1].", "quad_gauss_jacobi(x^2, x, 0.5, 0.5, 16)");
        Add("quad_gauss_lobatto", DslFunctionCategory.NumericalAndOptimization, "Gauss-Lobatto endpoint-including quadrature on [a, b].", "quad_gauss_lobatto(x^4, x, 0, 1, 16)");
        Add("quad2d_gk", DslFunctionCategory.NumericalAndOptimization, "2D adaptive Gauss-Kronrod double integral.", "quad2d_gk(x * y, x, y, 0, 1, 0, 1)");
        Add("mc_integrate", DslFunctionCategory.NumericalAndOptimization, "1D Monte Carlo / Quasi-MC integral estimate.", "mc_integrate(x^2, x, 0, 1, 200, 42)");
        Add("mc_integrate_se", DslFunctionCategory.NumericalAndOptimization, "Standard error of 1D Monte Carlo integral.", "mc_integrate_se(x^2, x, 0, 1, 200, 42)");
        Add("mc_integrate_nd", DslFunctionCategory.NumericalAndOptimization, "Multi-dimensional Monte Carlo integral over box.", "mc_integrate_nd(x * y, [x, y], [0, 0], [1, 1], 200, 42)");
        Add("mc_integrate_nd_se", DslFunctionCategory.NumericalAndOptimization, "Standard error of multi-dimensional MC integral.", "mc_integrate_nd_se(x * y, [x, y], [0, 0], [1, 1], 200, 42)");
        Add("ode_rk4", DslFunctionCategory.NumericalAndOptimization, "Fixed-step 4th-order Runge-Kutta ODE solver.", "ode_rk4([y], t, [y], 0, 1, [1], 10)");
        Add("ode_rk45", DslFunctionCategory.NumericalAndOptimization, "Adaptive Dormand-Prince RK45 ODE solver.", "ode_rk45([y], t, [y], 0, 1, [1])");
        Add("ode_bdf2", DslFunctionCategory.NumericalAndOptimization, "Implicit L-stable BDF-2 stiff ODE solver.", "ode_bdf2([-10 * y], t, [y], 0, 1, [1], 20)");
        Add("opt_brent", DslFunctionCategory.NumericalAndOptimization, "1D Brent minimization on [a, b].", "opt_brent((x - 3)^2, x, 0, 6)");
        Add("opt_golden", DslFunctionCategory.NumericalAndOptimization, "1D golden-section minimization on [a, b].", "opt_golden((x - 3)^2, x, 0, 6)");
        Add("opt_nelder_mead", DslFunctionCategory.NumericalAndOptimization, "Derivative-free Nelder-Mead simplex minimizer.", "opt_nelder_mead((x - 1)^2 + (y - 2)^2, [x, y], [0, 0])");
        Add("opt_bfgs", DslFunctionCategory.NumericalAndOptimization, "Unconstrained quasi-Newton BFGS minimizer.", "opt_bfgs((x - 1)^2 + (y - 2)^2, [x, y], [0, 0])");
        Add("opt_qp", DslFunctionCategory.NumericalAndOptimization, "Box-constrained convex quadratic program min 0.5*x^T H x + c^T x.", "opt_qp([2, 0, 0, 2], [-2, -4], 2, [0, 0], [5, 5])");
        Add("opt_lbfgsb", DslFunctionCategory.NumericalAndOptimization, "Box-constrained L-BFGS-B nonlinear minimizer.", "opt_lbfgsb((x - 3)^2, [x], [0], [0], [2])");
        Add("opt_lp", DslFunctionCategory.NumericalAndOptimization, "Simplex linear program min c^T x s.t. A x <= b, lb <= x <= ub.", "opt_lp([-1, -2], [1, 1], [4], [0, 0], [10, 10])");
        Add("opt_qp_eq", DslFunctionCategory.NumericalAndOptimization, "Equality- and box-constrained convex QP solver.", "opt_qp_eq([2, 0, 0, 2], [0, 0], [1, 1], [2], [0, 0], [5, 5])");
        Add("interp_linear", DslFunctionCategory.NumericalAndOptimization, "1D piecewise-linear interpolation at x.", "interp_linear([0, 1, 2], [0, 10, 30], 1.5)");
        Add("interp_cubic_spline", DslFunctionCategory.NumericalAndOptimization, "1D natural cubic spline interpolation at x.", "interp_cubic_spline([0, 1, 2, 3], [0, 1, 4, 9], 1.5)");
        Add("interp_pchip", DslFunctionCategory.NumericalAndOptimization, "Shape-preserving monotone PCHIP interpolation at x.", "interp_pchip([0, 1, 2, 3], [0, 1, 1, 2], 1.5)");
        Add("interp2d_bilinear", DslFunctionCategory.NumericalAndOptimization, "2D bilinear grid interpolation at (x, y).", "interp2d_bilinear([0, 1], [0, 1], [0, 1, 2, 3], 0.5, 0.5)");
        Add("interp2d_bicubic", DslFunctionCategory.NumericalAndOptimization, "2D smooth bicubic grid interpolation at (x, y).", "interp2d_bicubic([0, 1, 2], [0, 1, 2], [0, 1, 2, 1, 2, 3, 2, 3, 4], 1.2, 0.8)");
        Add("sigma", DslFunctionCategory.NumericalAndOptimization, "Bounded summation sum_{var=start..end} expr.", "sigma(k^2, k, 1, 5)");
        Add("prod_over", DslFunctionCategory.NumericalAndOptimization, "Bounded product prod_{var=start..end} expr.", "prod_over(k, k, 1, 5)");
        Add("goertzel", DslFunctionCategory.NumericalAndOptimization, "Single-frequency Goertzel DFT power at period.", "goertzel([1, 0, -1, 0, 1, 0, -1, 0], 4)");
        Add("dft_mag", DslFunctionCategory.NumericalAndOptimization, "Half-spectrum DFT magnitude array.", "dft_mag([1, 0, -1, 0])");
        Add("fft_re", DslFunctionCategory.NumericalAndOptimization, "Real part of radix-2/Bluestein FFT.", "fft_re([1, 0, -1, 0])");
        Add("fft_im", DslFunctionCategory.NumericalAndOptimization, "Imaginary part of FFT.", "fft_im([1, 0, -1, 0])");
        Add("fft_phase", DslFunctionCategory.NumericalAndOptimization, "Phase spectrum of FFT in radians.", "fft_phase([1, 0, -1, 0])");
        Add("ifft_re", DslFunctionCategory.NumericalAndOptimization, "Real part of inverse FFT from (re, im).", "ifft_re([0, 2, 0, 2], [0, 0, 0, 0])");
        Add("ifft_im", DslFunctionCategory.NumericalAndOptimization, "Imaginary part of inverse FFT from (re, im).", "ifft_im([0, 2, 0, 2], [0, 0, 0, 0])");
        Add("convolve", DslFunctionCategory.NumericalAndOptimization, "1D discrete convolution (mode: 0=full, 1=same, 2=valid).", "convolve([1, 2, 3], [0.5, 0.5], 2)");
        Add("window_hann", DslFunctionCategory.NumericalAndOptimization, "Hann taper window of length n.", "window_hann(8)");
        Add("window_hamming", DslFunctionCategory.NumericalAndOptimization, "Hamming taper window of length n.", "window_hamming(8)");
        Add("ema_series", DslFunctionCategory.NumericalAndOptimization, "Exponential smoothing seeded at x[0] with factor alpha.", "ema_series([10, 12, 11, 14], 0.5)");
        Add("diag_residual_norm", DslFunctionCategory.NumericalAndOptimization, "Residual norm ||A*x - b||_2.", "diag_residual_norm([1, 0, 0, 1], [1, 2], [1, 2])");
        Add("diag_rel_err", DslFunctionCategory.NumericalAndOptimization, "Relative error |approx - exact| / |exact|.", "diag_rel_err(3.14, 3.14159)");
        Add("diag_ulp_diff", DslFunctionCategory.NumericalAndOptimization, "Floating-point ULP distance between a and b.", "diag_ulp_diff(1.0, 1.0000001)");
        Add("diag_kahan_sum", DslFunctionCategory.NumericalAndOptimization, "Compensated Kahan summation of array arr.", "diag_kahan_sum([1e10, 1, -1e10])");
        Add("diag_kahan_err", DslFunctionCategory.NumericalAndOptimization, "Difference between Kahan sum and naive sum.", "diag_kahan_err([1e10, 1, -1e10])");
        Add("diag_cancellation_bits", DslFunctionCategory.NumericalAndOptimization, "Estimated precision bits lost in a - b.", "diag_cancellation_bits(1.0001, 1.0000)");

        // ---- 10. Geometry (2D, 3D, Mensuration & Coordinate Transforms) ----
        Add("hypot", DslFunctionCategory.Geometry, "Euclidean hypotenuse sqrt(x^2 + y^2).", "hypot(3, 4)");
        Add("dist2d", DslFunctionCategory.Geometry, "Euclidean distance between 2D points.", "dist2d(0, 0, 3, 4)");
        Add("dist3d", DslFunctionCategory.Geometry, "Euclidean distance between 3D points.", "dist3d(0, 0, 0, 1, 2, 2)");
        Add("dist3d_line_line", DslFunctionCategory.Geometry, "Shortest distance between two 3D lines.", "dist3d_line_line([0, 0, 0], [1, 0, 0], [0, 0, 5], [0, 1, 0])");
        Add("dist3d_pt_plane", DslFunctionCategory.Geometry, "Perpendicular distance from 3D point to plane [a,b,c,d].", "dist3d_pt_plane([0, 0, 5], [0, 0, 1, 0])");
        Add("tri_area_sss", DslFunctionCategory.Geometry, "Triangle area from three side lengths via Heron.", "tri_area_sss(3, 4, 5)");
        Add("tri_inradius", DslFunctionCategory.Geometry, "Triangle incircle radius.", "tri_inradius(3, 4, 5)");
        Add("tri_circumradius", DslFunctionCategory.Geometry, "Triangle circumcircle radius.", "tri_circumradius(3, 4, 5)");
        Add("tri_equilateral", DslFunctionCategory.Geometry, "Equilateral triangle [area, perimeter, height, rIn, R].", "tri_equilateral(6)");
        Add("tri_right_isosceles", DslFunctionCategory.Geometry, "Right isosceles triangle metrics from leg.", "tri_right_isosceles(4)");
        Add("tri_right", DslFunctionCategory.Geometry, "Right triangle [hyp, area, perim, alphaDeg, betaDeg].", "tri_right(3, 4)");
        Add("tri_isosceles", DslFunctionCategory.Geometry, "Isosceles triangle metrics from equalSide and baseLen.", "tri_isosceles(5, 6)");
        Add("tri_scalene", DslFunctionCategory.Geometry, "Scalene triangle [area, perim, angleA, angleB, angleC].", "tri_scalene(3, 4, 5)");
        Add("tri_area_equilateral", DslFunctionCategory.Geometry, "Area of equilateral triangle of side a.", "tri_area_equilateral(4)");
        Add("tri_area_bh", DslFunctionCategory.Geometry, "Triangle area 0.5 * b * h.", "tri_area_bh(6, 4)");
        Add("tri_area_sas", DslFunctionCategory.Geometry, "Triangle area 0.5 * a * b * sin(angleRad).", "tri_area_sas(3, 4, pi / 2)");
        Add("tri_area_asa", DslFunctionCategory.Geometry, "Triangle area from side a and adjacent angles (rad).", "tri_area_asa(5, pi / 4, pi / 4)");
        Add("tri_area_pts", DslFunctionCategory.Geometry, "Triangle area from 3 2D vertices.", "tri_area_pts(0, 0, 4, 0, 0, 3)");
        Add("tri_angles_sss_deg", DslFunctionCategory.Geometry, "Three interior angles [A, B, C] in degrees.", "tri_angles_sss_deg(3, 4, 5)");
        Add("rt_tri_from_angle_base_deg", DslFunctionCategory.Geometry, "Right triangle [base, height, hyp, area] from angleDeg & base.", "rt_tri_from_angle_base_deg(45, 4)");
        Add("rt_tri_from_angle_height_deg", DslFunctionCategory.Geometry, "Right triangle metrics from angleDeg and height.", "rt_tri_from_angle_height_deg(45, 4)");
        Add("rt_tri_from_angle_hyp_deg", DslFunctionCategory.Geometry, "Right triangle metrics from angleDeg and hypotenuse.", "rt_tri_from_angle_hyp_deg(30, 10)");
        Add("rt_tri_from_base_height_deg", DslFunctionCategory.Geometry, "Right triangle metrics from base and height.", "rt_tri_from_base_height_deg(3, 4)");
        Add("rt_tri_from_base_hyp_deg", DslFunctionCategory.Geometry, "Right triangle metrics from base and hypotenuse.", "rt_tri_from_base_hyp_deg(3, 5)");
        Add("rt_tri_from_height_hyp_deg", DslFunctionCategory.Geometry, "Right triangle metrics from height and hypotenuse.", "rt_tri_from_height_hyp_deg(4, 5)");
        Add("square_area", DslFunctionCategory.Geometry, "Area of square a^2.", "square_area(5)");
        Add("rect_area", DslFunctionCategory.Geometry, "Area of rectangle a * b.", "rect_area(4, 6)");
        Add("rect_circumradius", DslFunctionCategory.Geometry, "Circumradius 0.5 * sqrt(a^2 + b^2) of rectangle.", "rect_circumradius(3, 4)");
        Add("trapezoid_area", DslFunctionCategory.Geometry, "Trapezoid area 0.5 * (a + b) * h.", "trapezoid_area(4, 6, 5)");
        Add("trapezoid_4sides", DslFunctionCategory.Geometry, "Trapezoid metrics from 4 side lengths.", "trapezoid_4sides(4, 10, 5, 5)");
        Add("trapezoid_3sides_h", DslFunctionCategory.Geometry, "Trapezoid metrics from upper base, legs, height.", "trapezoid_3sides_h(4, 5, 5, 4)");
        Add("rhombus_area", DslFunctionCategory.Geometry, "Rhombus area 0.5 * d1 * d2.", "rhombus_area(6, 8)");
        Add("parallelogram_area_bh", DslFunctionCategory.Geometry, "Parallelogram area b * h.", "parallelogram_area_bh(5, 4)");
        Add("parallelogram_area_sas", DslFunctionCategory.Geometry, "Parallelogram area a * b * sin(angleRad).", "parallelogram_area_sas(5, 4, pi / 6)");
        Add("cyclic_quad_area", DslFunctionCategory.Geometry, "Brahmagupta cyclic quadrilateral area.", "cyclic_quad_area(3, 4, 5, 6)");
        Add("quad_area_bretschneider", DslFunctionCategory.Geometry, "General quadrilateral area via Bretschneider.", "quad_area_bretschneider(3, 4, 5, 6, pi)");
        Add("reg_poly_area", DslFunctionCategory.Geometry, "Area of regular n-gon with side length a.", "reg_poly_area(6, 2)");
        Add("reg_poly_side_from_area", DslFunctionCategory.Geometry, "Side length of regular n-gon from area.", "reg_poly_side_from_area(4, 25)");
        Add("reg_poly_inradius", DslFunctionCategory.Geometry, "Apothem / inradius of regular n-gon.", "reg_poly_inradius(6, 2)");
        Add("reg_poly_circumradius", DslFunctionCategory.Geometry, "Circumradius of regular n-gon.", "reg_poly_circumradius(6, 2)");
        Add("circle_area", DslFunctionCategory.Geometry, "Area of circle pi * r^2.", "circle_area(3)");
        Add("circle_radius_from_area", DslFunctionCategory.Geometry, "Radius sqrt(area / pi) from circle area.", "circle_radius_from_area(pi)");
        Add("circle_inscribed_reg_poly", DslFunctionCategory.Geometry, "Inscribed regular n-gon [side, apothem, area, perim] in radius R.", "circle_inscribed_reg_poly(6, 5)");
        Add("circle_circumscribed_reg_poly", DslFunctionCategory.Geometry, "Circumscribed regular n-gon metrics around radius r.", "circle_circumscribed_reg_poly(6, 5)");
        Add("sector_area", DslFunctionCategory.Geometry, "Circular sector area 0.5 * r^2 * angleRad.", "sector_area(4, pi / 2)");
        Add("segment_area_angle", DslFunctionCategory.Geometry, "Circular segment area from radius and central angle.", "segment_area_angle(4, pi / 2)");
        Add("segment_area_rh", DslFunctionCategory.Geometry, "Circular segment area from radius r and sagitta h.", "segment_area_rh(5, 2)");
        Add("segment_area_ch", DslFunctionCategory.Geometry, "Circular segment area from chord length and sagitta h.", "segment_area_ch(8, 2)");
        Add("ellipse_area", DslFunctionCategory.Geometry, "Ellipse area pi * a * b.", "ellipse_area(3, 2)");
        Add("ellipse_sector_area", DslFunctionCategory.Geometry, "Central ellipse sector area between theta1 and theta2.", "ellipse_sector_area(3, 2, 0, pi / 2)");
        Add("ellipse_segment_area", DslFunctionCategory.Geometry, "Ellipse segment area of cap depth h.", "ellipse_segment_area(3, 2, 1)");
        Add("parabola_segment_area", DslFunctionCategory.Geometry, "Archimedes parabolic segment area (2/3) * chord * h.", "parabola_segment_area(6, 3)");
        Add("hyperbola_segment_area", DslFunctionCategory.Geometry, "Hyperbolic segment area for x^2/a^2 - y^2/b^2 = 1.", "hyperbola_segment_area(1, 1, 2)");
        Add("hyperbola_sector_area", DslFunctionCategory.Geometry, "Hyperbolic sector area at x >= a.", "hyperbola_sector_area(1, 1, 2)");
        Add("poly_area_pts", DslFunctionCategory.Geometry, "Simple polygon area via Shoelace formula.", "poly_area_pts([0, 4, 4, 0], [0, 0, 3, 3])");
        Add("line2d_2pts", DslFunctionCategory.Geometry, "2D line [a, b, c] (a*x + b*y + c = 0) through 2 points.", "line2d_2pts(0, 0, 1, 1)");
        Add("line2d_intercepts", DslFunctionCategory.Geometry, "2D line [a, b, c] from x- and y-intercepts.", "line2d_intercepts(2, 3)");
        Add("line2d_intersect", DslFunctionCategory.Geometry, "Intersection [x, y] of two 2D lines.", "line2d_intersect(1, -1, 0, 1, 1, -2)");
        Add("rot2d_pt", DslFunctionCategory.Geometry, "Rotates 2D point (x, y) by angleRad counter-clockwise.", "rot2d_pt(1, 0, pi / 2)");
        Add("rot2d_axis", DslFunctionCategory.Geometry, "Coordinates of (x, y) in axes rotated by angleRad.", "rot2d_axis(1, 0, pi / 2)");
        Add("cart_to_polar", DslFunctionCategory.Geometry, "Converts Cartesian (x, y) to polar [r, thetaRad].", "cart_to_polar(1, 1)");
        Add("polar_to_cart", DslFunctionCategory.Geometry, "Converts polar (r, thetaRad) to Cartesian [x, y].", "polar_to_cart(2, pi / 4)");
        Add("plane3d_3pts", DslFunctionCategory.Geometry, "3D plane [a, b, c, d] through 3 non-collinear points.", "plane3d_3pts([0, 0, 0], [1, 0, 0], [0, 1, 0])");
        Add("tetra_vol_pts", DslFunctionCategory.Geometry, "Volume of 3D tetrahedron from 4 vertices.", "tetra_vol_pts([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1])");
        Add("cart_to_sph", DslFunctionCategory.Geometry, "Converts (x, y, z) to spherical [r, thetaRad, phiRad].", "cart_to_sph(0, 0, 2)");
        Add("cart_to_cyl", DslFunctionCategory.Geometry, "Converts (x, y, z) to cylindrical [rho, phiRad, z].", "cart_to_cyl(1, 1, 3)");
        Add("sph_to_cart", DslFunctionCategory.Geometry, "Converts spherical (r, thetaRad, phiRad) to [x, y, z].", "sph_to_cart(2, pi / 2, 0)");
        Add("sph_to_cyl", DslFunctionCategory.Geometry, "Converts spherical to cylindrical [rho, phiRad, z].", "sph_to_cyl(2, pi / 2, 0)");
        Add("cyl_to_cart", DslFunctionCategory.Geometry, "Converts cylindrical (rho, phiRad, z) to [x, y, z].", "cyl_to_cart(2, 0, 5)");
        Add("cyl_to_sph", DslFunctionCategory.Geometry, "Converts cylindrical to spherical [r, thetaRad, phiRad].", "cyl_to_sph(2, 0, 0)");
        Add("rot3d_pt", DslFunctionCategory.Geometry, "Rotates 3D point around axis by angleRad.", "rot3d_pt([1, 0, 0], [0, 0, 1], pi / 2)");
        Add("sphere_vol", DslFunctionCategory.Geometry, "Sphere volume (4/3)*pi*r^3.", "sphere_vol(3)");
        Add("sphere_area", DslFunctionCategory.Geometry, "Sphere surface area 4*pi*r^2.", "sphere_area(3)");
        Add("sphere_cap_vol", DslFunctionCategory.Geometry, "Spherical cap volume of height h.", "sphere_cap_vol(5, 2)");
        Add("sphere_zone_vol", DslFunctionCategory.Geometry, "Spherical zone volume between radii r1, r2 of height h.", "sphere_zone_vol(3, 4, 2)");
        Add("cone_vol", DslFunctionCategory.Geometry, "Right circular cone volume (1/3)*pi*r^2*h.", "cone_vol(3, 4)");
        Add("cone_area", DslFunctionCategory.Geometry, "Right circular cone total surface area.", "cone_area(3, 4)");
        Add("cone_oblique_cut_vol", DslFunctionCategory.Geometry, "Obliquely truncated cone remaining lower volume.", "cone_oblique_cut_vol(3, 6, 0.2, 3)");
        Add("cone_partial_vol", DslFunctionCategory.Geometry, "Conical volume clipped by plane at cutOffset.", "cone_partial_vol(3, 6, 1)");
        Add("cone_frustum_vol", DslFunctionCategory.Geometry, "Circular cone frustum volume.", "cone_frustum_vol(2, 4, 3)");
        Add("torus_vol", DslFunctionCategory.Geometry, "Torus volume 2 * pi^2 * R * r^2.", "torus_vol(5, 2)");
        Add("torus_area", DslFunctionCategory.Geometry, "Torus surface area 4 * pi^2 * R * r.", "torus_area(5, 2)");
        Add("cube_vol", DslFunctionCategory.Geometry, "Cube volume a^3.", "cube_vol(3)");
        Add("cube_side_from_vol", DslFunctionCategory.Geometry, "Cube side v^(1/3).", "cube_side_from_vol(27)");
        Add("cuboid_vol", DslFunctionCategory.Geometry, "Rectangular box volume a * b * c.", "cuboid_vol(2, 3, 4)");
        Add("cuboid_area", DslFunctionCategory.Geometry, "Rectangular box surface area 2*(ab + bc + ca).", "cuboid_area(2, 3, 4)");
        Add("tetra_vol", DslFunctionCategory.Geometry, "Pyramid/tetrahedron volume (1/3) * baseArea * h.", "tetra_vol(9, 4)");
        Add("reg_tetra_vol", DslFunctionCategory.Geometry, "Regular tetrahedron volume of edge a.", "reg_tetra_vol(2)");
        Add("reg_tetra_side_from_vol", DslFunctionCategory.Geometry, "Regular tetrahedron edge from volume.", "reg_tetra_side_from_vol(1)");
        Add("tri_prism_vol", DslFunctionCategory.Geometry, "Equilateral triangular prism volume.", "tri_prism_vol(2, 5)");
        Add("tri_prism_h_from_vol", DslFunctionCategory.Geometry, "Equilateral triangular prism height from volume.", "tri_prism_h_from_vol(2, 10)");
        Add("sq_prism_vol", DslFunctionCategory.Geometry, "Square prism volume a^2 * h.", "sq_prism_vol(3, 5)");
        Add("sq_prism_h_from_vol", DslFunctionCategory.Geometry, "Square prism height v / a^2.", "sq_prism_h_from_vol(3, 45)");
        Add("hex_prism_vol", DslFunctionCategory.Geometry, "Regular hexagonal prism volume.", "hex_prism_vol(2, 5)");
        Add("hex_prism_h_from_vol", DslFunctionCategory.Geometry, "Regular hexagonal prism height from volume.", "hex_prism_h_from_vol(2, 30)");
        Add("sq_pyramid_vol_bh", DslFunctionCategory.Geometry, "Square pyramid volume (1/3) * a^2 * h.", "sq_pyramid_vol_bh(3, 4)");
        Add("sq_pyramid_vol_be", DslFunctionCategory.Geometry, "Square pyramid volume from base side and lateralEdge.", "sq_pyramid_vol_be(3, 5)");
        Add("sq_frustum_vol", DslFunctionCategory.Geometry, "Square pyramid frustum volume.", "sq_frustum_vol(2, 4, 3)");
        Add("rect_frustum_vol", DslFunctionCategory.Geometry, "Rectangular frustum volume.", "rect_frustum_vol(2, 3, 4, 6, 5)");
        Add("wedge_vol", DslFunctionCategory.Geometry, "Triangular/rectangular wedge prismoidal volume.", "wedge_vol(4, 2, 6, 3)");
        Add("pyramid_frustum_vol", DslFunctionCategory.Geometry, "General frustum volume (h/3)*(s1 + s2 + sqrt(s1*s2)).", "pyramid_frustum_vol(4, 16, 3)");
        Add("pyramid_vol", DslFunctionCategory.Geometry, "Pyramid volume (1/3) * baseArea * h.", "pyramid_vol(12, 5)");
        Add("cyl_vol", DslFunctionCategory.Geometry, "Cylinder volume pi * r^2 * h.", "cyl_vol(2, 5)");
        Add("cyl_area", DslFunctionCategory.Geometry, "Cylinder total surface area 2*pi*r*(r + h).", "cyl_area(2, 5)");
        Add("cyl_partial_vol", DslFunctionCategory.Geometry, "Horizontal cylinder partially filled to depth.", "cyl_partial_vol(2, 5, 1)");
        Add("cyl_hollow_vol", DslFunctionCategory.Geometry, "Hollow cylindrical shell volume.", "cyl_hollow_vol(3, 2, 5)");
        Add("cyl_oblique_cut_vol", DslFunctionCategory.Geometry, "Obliquely truncated cylinder volume pi*r^2*(h1+h2)/2.", "cyl_oblique_cut_vol(2, 3, 5)");
        Add("ellip_cyl_vol", DslFunctionCategory.Geometry, "Elliptic cylinder volume pi * a * b * h.", "ellip_cyl_vol(2, 3, 5)");
        Add("ellip_cone_vol", DslFunctionCategory.Geometry, "Elliptic cone volume (1/3)*pi*a*b*h.", "ellip_cone_vol(2, 3, 6)");
        Add("ellip_frustum_vol", DslFunctionCategory.Geometry, "Elliptic frustum volume.", "ellip_frustum_vol(1, 2, 2, 4, 3)");
        Add("segment_rev_vol", DslFunctionCategory.Geometry, "Volume of revolution of circular segment.", "segment_rev_vol(4, 2)");
        Add("segment_rev_partial_vol", DslFunctionCategory.Geometry, "Partial volume of revolved circular segment.", "segment_rev_partial_vol(4, 2, 1)");
        Add("ellipsoid_vol", DslFunctionCategory.Geometry, "Ellipsoid volume (4/3)*pi*a*b*c.", "ellipsoid_vol(2, 3, 4)");
        Add("ellipsoid_cap_vol", DslFunctionCategory.Geometry, "Ellipsoid cap volume along c semi-axis.", "ellipsoid_cap_vol(2, 3, 4, 2)");
        Add("spheroid_cap_vol", DslFunctionCategory.Geometry, "Spheroid cap volume along polar semi-axis c.", "spheroid_cap_vol(2, 4, 2)");
        Add("platonic_vol", DslFunctionCategory.Geometry, "Volume of Platonic solid (faces in {4, 6, 8, 12, 20}).", "platonic_vol(6, 2)");
        Add("nball_vol", DslFunctionCategory.Geometry, "Volume of n-dimensional Euclidean ball of radius r.", "nball_vol(4, 1)");
        Add("log_nball_vol", DslFunctionCategory.Geometry, "Natural log volume of n-dimensional ball of radius r.", "log_nball_vol(100, 1)");

        // ---- 11. Activations, Conditionals & Flags ----
        Add("sigmoid", DslFunctionCategory.ActivationsAndConditionals, "Logistic sigmoid 1 / (1 + exp(-x)).", "sigmoid(0)");
        Add("relu", DslFunctionCategory.ActivationsAndConditionals, "Rectified linear unit max(0, x).", "relu(-2.5)");
        Add("leaky_relu", DslFunctionCategory.ActivationsAndConditionals, "Leaky ReLU: x if x >= 0 else alpha * x.", "leaky_relu(-2, 0.01)");
        Add("elu", DslFunctionCategory.ActivationsAndConditionals, "Exponential Linear Unit (ELU).", "elu(-1, 1)");
        Add("gelu", DslFunctionCategory.ActivationsAndConditionals, "Gaussian Error Linear Unit (GELU).", "gelu(1)");
        Add("silu", DslFunctionCategory.ActivationsAndConditionals, "Sigmoid Linear Unit x * sigmoid(x).", "silu(1)");
        Add("softplus", DslFunctionCategory.ActivationsAndConditionals, "Smooth ReLU ln(1 + exp(x)).", "softplus(1)");
        Add("swish", DslFunctionCategory.ActivationsAndConditionals, "Parametric Swish activation x * sigmoid(beta * x).", "swish(1, 1)");
        Add("softplus_lse", DslFunctionCategory.ActivationsAndConditionals, "Log-Sum-Exp smooth maximum ln(sum exp(x_i)).", "softplus_lse([1, 2, 3])");
        Add("log_sum_exp_weighted", DslFunctionCategory.ActivationsAndConditionals, "Weighted log-sum-exp ln(sum w_i * exp(x_i)).", "log_sum_exp_weighted([1, 2], [0.5, 0.5])");
        Add("if_gt", DslFunctionCategory.ActivationsAndConditionals, "Returns whenTrue if a > b else whenFalse (supports arrays).", "if_gt(5, 3, 1, 0)");
        Add("if_ge", DslFunctionCategory.ActivationsAndConditionals, "Returns whenTrue if a >= b else whenFalse (supports arrays).", "if_ge(5, 5, 1, 0)");
        Add("if_eq", DslFunctionCategory.ActivationsAndConditionals, "Returns whenTrue if a == b (within optional eps) else whenFalse.", "if_eq(1.001, 1.0, 1, 0, 0.01)");
        Add("step", DslFunctionCategory.ActivationsAndConditionals, "Heaviside step: 1 if x >= 0 else 0.", "step(0)");
        Add("has_flag", DslFunctionCategory.ActivationsAndConditionals, "1 if bitIndex is set in integer flags, else 0.", "has_flag(5, 2)");

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
