#nullable enable

using System;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Significance levels supported by the MacKinnon (2010) critical value tables.
/// </summary>
internal enum MacKinnonSignificanceLevel
{
    OnePercent = 1,
    FivePercent = 5,
    TenPercent = 10
}

/// <summary>
/// MacKinnon (1994, 2010) critical value and response-surface p-value tables
/// for constant ("c") and constant-plus-trend ("ct") unit-root (N = 1)
/// and two-variable cointegration (N = 2) tests.
/// </summary>
internal static class MacKinnonTables
{
    // MacKinnon (2010) tau_c_2010 response-surface coefficients:
    // cv(T) = beta_inf + beta_1 / T + beta_2 / T^2 + beta_3 / T^3.
    // N = 1, 5% row aligns with StationarityTestMath (-2.86154, -2.8903, -4.234, -40.040).
    private static ReadOnlySpan<double> TauC2010N1OnePercent => [-3.43035, -6.5393, -16.786, -79.433];
    private static ReadOnlySpan<double> TauC2010N1FivePercent => [-2.86154, -2.8903, -4.234, -40.040];
    private static ReadOnlySpan<double> TauC2010N1TenPercent => [-2.56677, -1.5384, -2.809, 0.0];

    // Matches statsmodels.tsa.adfvalues.tau_c_2010 (-33.527; WP 1227 Table 2 prints -22.527).
    private static ReadOnlySpan<double> TauC2010N2OnePercent => [-3.89644, -10.9519, -33.527, 0.0];
    private static ReadOnlySpan<double> TauC2010N2FivePercent => [-3.33613, -6.1101, -6.823, 0.0];
    private static ReadOnlySpan<double> TauC2010N2TenPercent => [-3.04445, -4.2412, -2.720, 0.0];

    // MacKinnon (2010) tau_ct_2010 response-surface coefficients (constant + linear trend).
    private static ReadOnlySpan<double> TauCt2010N1OnePercent => [-3.95877, -9.0531, -28.428, -134.155];
    private static ReadOnlySpan<double> TauCt2010N1FivePercent => [-3.41049, -4.3904, -9.036, -45.374];
    private static ReadOnlySpan<double> TauCt2010N1TenPercent => [-3.12705, -2.5856, -3.925, -22.380];

    private static ReadOnlySpan<double> TauCt2010N2OnePercent => [-4.32761, -15.4387, -36.770, 0.0];
    private static ReadOnlySpan<double> TauCt2010N2FivePercent => [-3.78057, -9.5106, -12.075, 0.0];
    private static ReadOnlySpan<double> TauCt2010N2TenPercent => [-3.49590, -7.2030, -4.010, 0.0];

    // MacKinnon (1994) response-surface p-value cutoffs and polynomials for regression = "c",
    // matching statsmodels.tsa.adfvalues.mackinnonp.
    private const double TauStarCN1 = -1.61;
    private const double TauMinCN1 = -18.83;
    private const double TauMaxCN1 = 2.74;

    private const double TauStarCN2 = -2.62;
    private const double TauMinCN2 = -18.86;
    private const double TauMaxCN2 = 0.92;

    // Small-p polynomials for "c" (tau <= tau_star): c0 + c1 * tau + c2 * tau^2.
    private static ReadOnlySpan<double> SmallPolyCN1 => [2.1659, 1.4412, 3.8269e-2];
    private static ReadOnlySpan<double> SmallPolyCN2 => [2.92, 1.5012, 3.9796e-2];

    // Large-p polynomials for "c" (tau > tau_star): c0 + c1 * tau + c2 * tau^2 + c3 * tau^3.
    private static ReadOnlySpan<double> LargePolyCN1 => [1.7339, 9.3202e-1, -1.2745e-1, -1.0368e-2];
    private static ReadOnlySpan<double> LargePolyCN2 => [2.1945, 6.4695e-1, -2.9198e-1, -4.2377e-2];

    // MacKinnon (1994) Table 3/4 response-surface p-value cutoffs and polynomials for regression = "ct",
    // matching statsmodels.tsa.adfvalues.mackinnonp(..., regression='ct').
    private const double TauStarCtN1 = -2.89;
    private const double TauMinCtN1 = -16.18;
    private const double TauMaxCtN1 = 0.70;

    private const double TauStarCtN2 = -3.19;
    private const double TauMinCtN2 = -21.15;
    private const double TauMaxCtN2 = 0.63;

    // Small-p polynomials for "ct" (tau <= tau_star): c0 + c1 * tau + c2 * tau^2.
    private static ReadOnlySpan<double> SmallPolyCtN1 => [3.2512, 1.6047, 4.9588e-2];
    private static ReadOnlySpan<double> SmallPolyCtN2 => [3.6646, 1.5419, 3.6448e-2];

    // Large-p polynomials for "ct" (tau > tau_star): c0 + c1 * tau + c2 * tau^2 + c3 * tau^3.
    private static ReadOnlySpan<double> LargePolyCtN1 => [2.5261, 6.1654e-1, -3.7956e-1, -6.0285e-2];
    private static ReadOnlySpan<double> LargePolyCtN2 => [2.85, 5.272e-1, -3.6622e-1, -5.1695e-2];

    /// <summary>
    /// Computes the finite-sample MacKinnon (2010) tau_c critical value for N = 1 or N = 2.
    /// </summary>
    internal static double GetCriticalValue(int numVariables, MacKinnonSignificanceLevel level, int sampleSize)
    {
        return GetCriticalValue(numVariables, level, sampleSize, DeterministicTrendMode.Constant);
    }

    /// <summary>
    /// Computes the finite-sample MacKinnon (2010) tau_c or tau_ct critical value for N = 1 or N = 2.
    /// </summary>
    internal static double GetCriticalValue(
        int numVariables,
        MacKinnonSignificanceLevel level,
        int sampleSize,
        DeterministicTrendMode trendMode)
    {
        if (sampleSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleSize), sampleSize, "Sample size must be positive.");
        }

        ReadOnlySpan<double> coeffs = GetCriticalValueCoefficients(numVariables, level, trendMode);
        double invT = 1.0 / sampleSize;
        double invT2 = invT * invT;
        double invT3 = invT2 * invT;
        return coeffs[0] + (coeffs[1] * invT) + (coeffs[2] * invT2) + (coeffs[3] * invT3);
    }

    /// <summary>
    /// Returns the asymptotic (T = infinity) MacKinnon (2010) tau_c critical value for N = 1 or N = 2.
    /// </summary>
    internal static double GetAsymptoticCriticalValue(int numVariables, MacKinnonSignificanceLevel level)
    {
        return GetAsymptoticCriticalValue(numVariables, level, DeterministicTrendMode.Constant);
    }

    /// <summary>
    /// Returns the asymptotic (T = infinity) MacKinnon (2010) tau_c or tau_ct critical value for N = 1 or N = 2.
    /// </summary>
    internal static double GetAsymptoticCriticalValue(
        int numVariables,
        MacKinnonSignificanceLevel level,
        DeterministicTrendMode trendMode)
    {
        ReadOnlySpan<double> coeffs = GetCriticalValueCoefficients(numVariables, level, trendMode);
        return coeffs[0];
    }

    /// <summary>
    /// Computes the MacKinnon (1994) asymptotic response-surface p-value for regression = "c"
    /// and N = 1 (univariate ADF) or N = 2 (Engle-Granger two-variable cointegration).
    /// Returns NaN if <paramref name="tauStatistic"/> is not finite.
    /// </summary>
    internal static double GetPValue(double tauStatistic, int numVariables)
    {
        return GetPValue(tauStatistic, numVariables, DeterministicTrendMode.Constant);
    }

    /// <summary>
    /// Computes the MacKinnon (1994) asymptotic response-surface p-value for regression = "c" or "ct"
    /// and N = 1 (univariate ADF) or N = 2 (Engle-Granger two-variable cointegration).
    /// Returns NaN if <paramref name="tauStatistic"/> is not finite.
    /// </summary>
    internal static double GetPValue(double tauStatistic, int numVariables, DeterministicTrendMode trendMode)
    {
        ValidateNumVariables(numVariables);
        ValidateTrendMode(trendMode);

        if (!double.IsFinite(tauStatistic))
        {
            return double.NaN;
        }

        double tauStar;
        double tauMin;
        double tauMax;
        if (trendMode == DeterministicTrendMode.Constant)
        {
            tauStar = numVariables == 1 ? TauStarCN1 : TauStarCN2;
            tauMin = numVariables == 1 ? TauMinCN1 : TauMinCN2;
            tauMax = numVariables == 1 ? TauMaxCN1 : TauMaxCN2;
        }
        else
        {
            tauStar = numVariables == 1 ? TauStarCtN1 : TauStarCtN2;
            tauMin = numVariables == 1 ? TauMinCtN1 : TauMinCtN2;
            tauMax = numVariables == 1 ? TauMaxCtN1 : TauMaxCtN2;
        }

        if (tauStatistic > tauMax)
        {
            return 1.0;
        }

        if (tauStatistic < tauMin)
        {
            return 0.0;
        }

        double z;
        if (tauStatistic <= tauStar)
        {
            ReadOnlySpan<double> poly = trendMode == DeterministicTrendMode.Constant
                ? (numVariables == 1 ? SmallPolyCN1 : SmallPolyCN2)
                : (numVariables == 1 ? SmallPolyCtN1 : SmallPolyCtN2);
            z = poly[0] + (tauStatistic * (poly[1] + (tauStatistic * poly[2])));
        }
        else
        {
            ReadOnlySpan<double> poly = trendMode == DeterministicTrendMode.Constant
                ? (numVariables == 1 ? LargePolyCN1 : LargePolyCN2)
                : (numVariables == 1 ? LargePolyCtN1 : LargePolyCtN2);
            z = poly[0] + (tauStatistic * (poly[1] + (tauStatistic * (poly[2] + (tauStatistic * poly[3])))));
        }

        double pValue = SpecialFunctionsMath.NormalCdf(z);
        return double.IsFinite(pValue) ? Math.Clamp(pValue, 0.0, 1.0) : double.NaN;
    }

    private static ReadOnlySpan<double> GetCriticalValueCoefficients(
        int numVariables,
        MacKinnonSignificanceLevel level,
        DeterministicTrendMode trendMode)
    {
        ValidateNumVariables(numVariables);
        ValidateTrendMode(trendMode);

        if (trendMode == DeterministicTrendMode.Constant)
        {
            return (numVariables, level) switch
            {
                (1, MacKinnonSignificanceLevel.OnePercent) => TauC2010N1OnePercent,
                (1, MacKinnonSignificanceLevel.FivePercent) => TauC2010N1FivePercent,
                (1, MacKinnonSignificanceLevel.TenPercent) => TauC2010N1TenPercent,
                (2, MacKinnonSignificanceLevel.OnePercent) => TauC2010N2OnePercent,
                (2, MacKinnonSignificanceLevel.FivePercent) => TauC2010N2FivePercent,
                (2, MacKinnonSignificanceLevel.TenPercent) => TauC2010N2TenPercent,
                _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unsupported MacKinnon significance level.")
            };
        }

        return (numVariables, level) switch
        {
            (1, MacKinnonSignificanceLevel.OnePercent) => TauCt2010N1OnePercent,
            (1, MacKinnonSignificanceLevel.FivePercent) => TauCt2010N1FivePercent,
            (1, MacKinnonSignificanceLevel.TenPercent) => TauCt2010N1TenPercent,
            (2, MacKinnonSignificanceLevel.OnePercent) => TauCt2010N2OnePercent,
            (2, MacKinnonSignificanceLevel.FivePercent) => TauCt2010N2FivePercent,
            (2, MacKinnonSignificanceLevel.TenPercent) => TauCt2010N2TenPercent,
            _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unsupported MacKinnon significance level.")
        };
    }

    private static void ValidateNumVariables(int numVariables)
    {
        if (numVariables is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(numVariables), numVariables, "MacKinnonTables supports only N = 1 or N = 2.");
        }
    }

    private static void ValidateTrendMode(DeterministicTrendMode trendMode)
    {
        if (!Enum.IsDefined(trendMode))
        {
            throw new ArgumentOutOfRangeException(nameof(trendMode), trendMode, "Unsupported deterministic trend mode.");
        }
    }
}
