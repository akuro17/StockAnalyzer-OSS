using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// Summary metrics of a non-nullable 1D <see cref="decimal"/> DSL array result.
/// </summary>
public sealed record DslArraySummaryResult(
    int Count,
    decimal? Min,
    decimal? Max,
    decimal? Mean,
    decimal? Latest,
    bool MeanOverflowed);

/// <summary>
/// Pure <see cref="decimal"/> single-pass summary calculator for DSL array outputs.
/// </summary>
public static class DslArraySummary
{
    /// <summary>
    /// Computes Count, Min, Max, Mean, and Latest over <paramref name="values"/> in a single pass.
    /// Returns null extrema/mean for null or empty inputs, and sets <see cref="DslArraySummaryResult.MeanOverflowed"/>
    /// when summation exceeds <see cref="decimal"/> range without converting to <see cref="double"/>.
    /// </summary>
    public static DslArraySummaryResult Calculate(IReadOnlyList<decimal>? values)
    {
        if (values is null || values.Count == 0)
        {
            return new DslArraySummaryResult(0, null, null, null, null, false);
        }

        int count = values.Count;
        if (count == 1)
        {
            decimal only = values[0];
            return new DslArraySummaryResult(1, only, only, only, only, false);
        }

        decimal min = values[0];
        decimal max = values[0];
        decimal sum = values[0];
        bool overflowed = false;

        for (int i = 1; i < count; i++)
        {
            decimal value = values[i];
            if (value < min)
            {
                min = value;
            }

            if (value > max)
            {
                max = value;
            }

            if (!overflowed)
            {
                try
                {
                    sum = checked(sum + value);
                }
                catch (OverflowException)
                {
                    overflowed = true;
                }
            }
        }

        decimal? mean = null;
        if (!overflowed)
        {
            try
            {
                mean = sum / count;
            }
            catch (OverflowException)
            {
                overflowed = true;
            }
        }

        return new DslArraySummaryResult(count, min, max, mean, values[count - 1], overflowed);
    }
}
