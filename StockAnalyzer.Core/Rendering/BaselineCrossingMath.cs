using System;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Pure decimal-precision math utilities for baseline range checks and linear segment-baseline crossing interpolation.
/// </summary>
public static class BaselineCrossingMath
{
    /// <summary>Maximum allowed absolute value for a user-supplied baseline guide value.</summary>
    public const decimal MaxAbsBaselineValue = 1_000_000_000_000_000m;

    internal const decimal HalfMax = (decimal.MaxValue - 1m) / 2m;

    /// <summary>
    /// Returns <c>true</c> when <paramref name="baseline"/> is within <c>[-MaxAbsBaselineValue, +MaxAbsBaselineValue]</c>.
    /// </summary>
    public static bool IsWithinBaselineRange(decimal baseline)
        => Math.Abs(baseline) <= MaxAbsBaselineValue;

    /// <summary>
    /// Computes the linear interpolation parameter <paramref name="t"/> in <c>[0, 1]</c> where the segment
    /// from <paramref name="v0"/> to <paramref name="v1"/> strictly crosses <paramref name="baseline"/>.
    /// Mathematically <paramref name="t"/> lies in <c>(0, 1)</c> for strict crossings, but extreme magnitude ratios
    /// may round to <c>0m</c> or <c>1m</c> under <c>decimal</c> precision while still returning <c>true</c>.
    /// Returns <c>false</c> when both endpoints are on the same side, either endpoint lies on the baseline,
    /// or an arithmetic overflow occurs.
    /// </summary>
    public static bool TryComputeCrossingT(decimal v0, decimal v1, decimal baseline, out decimal t)
    {
        t = 0m;

        try
        {
            checked
            {
                if (Math.Abs(v0) > HalfMax || Math.Abs(v1) > HalfMax || Math.Abs(baseline) > HalfMax)
                {
                    v0 /= 2m;
                    v1 /= 2m;
                    baseline /= 2m;
                }

                decimal d0 = v0 - baseline;
                decimal d1 = v1 - baseline;

                if (!((d0 > 0m && d1 < 0m) || (d0 < 0m && d1 > 0m)))
                {
                    return false;
                }

                if (Math.Abs(d0) > HalfMax || Math.Abs(d1) > HalfMax)
                {
                    d0 /= 2m;
                    d1 /= 2m;
                }

                decimal denom = d0 - d1;
                if (denom == 0m)
                {
                    return false;
                }

                t = d0 / denom;
                return true;
            }
        }
        catch (OverflowException)
        {
            t = 0m;
            return false;
        }
    }
}
