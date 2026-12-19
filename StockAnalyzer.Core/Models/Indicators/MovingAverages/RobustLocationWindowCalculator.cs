using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Models.Indicators.MovingAverages;

/// <summary>
/// Shares only the decimal-window bridge to the existing robust-location kernels.
/// Profile routing, parameter validation and series behavior remain with the indicators and their base.
/// </summary>
internal static class RobustLocationWindowCalculator
{
    internal enum Kernel
    {
        Huber,
        Biweight
    }

    internal static decimal? Calculate(ReadOnlySpan<decimal> window, int maxExecutionOps, decimal tuning, Kernel kernel)
    {
        double[]? rented = window.Length > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(window.Length)
            : null;
        try
        {
            Span<double> values = rented is null ? stackalloc double[window.Length] : rented.AsSpan(0, window.Length);
            for (int i = 0; i < window.Length; i++)
            {
                values[i] = (double)window[i];
            }

            int effectiveOps = maxExecutionOps > 0 ? maxExecutionOps : CalculatorLimits.Default.MaxExecutionOps;
            var budget = DslExecutionBudget.Create(effectiveOps);
            MathResult<double> result = kernel switch
            {
                Kernel.Huber => DslRobustStatisticsMath.HuberLocation(values, ref budget, (double)tuning),
                Kernel.Biweight => DslRobustStatisticsMath.BiweightLocation(values, ref budget, (double)tuning),
                _ => throw new ArgumentOutOfRangeException(nameof(kernel), kernel, null)
            };
            return result.IsOk ? IndicatorCalculationHelper.ToDecimalOrNull(result.Value) : null;
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented, clearArray: false);
            }
        }
    }
}
