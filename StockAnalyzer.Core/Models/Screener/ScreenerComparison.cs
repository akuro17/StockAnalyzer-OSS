namespace StockAnalyzer.Core.Models.Screener;

/// <summary>
/// The decision of a <see cref="ComparisonOperator"/> between two values, with the Screener's rule: an operator that is not one of the six value comparisons
/// (the cross operators belong to the backtest) is never met. Used by the evaluation that reads a bar set (<see cref="ScreenerIndicatorEntry.IsMetOnBars"/>).
/// </summary>
public static class ScreenerComparison
{
    public static bool Compare(ComparisonOperator op, decimal left, decimal right)
        => Compare(op, left, leftIsLowerBound: false, right, rightIsLowerBound: false);

    /// <summary>
    /// Compares <paramref name="left"/> and <paramref name="right"/> respecting open-ended lower-bound semantics:
    /// a lower bound <c>&gt;= L</c> can only satisfy <c>&gt;</c> / <c>&gt;=</c> against an exact value on the right,
    /// symmetrically <c>&lt;</c> / <c>&lt;=</c> when the lower bound is on the right, and two lower bounds cannot settle ordering.
    /// </summary>
    public static bool Compare(ComparisonOperator op, decimal left, bool leftIsLowerBound, decimal right, bool rightIsLowerBound)
    {
        if (leftIsLowerBound && rightIsLowerBound)
        {
            return false;
        }

        if (leftIsLowerBound)
        {
            return op switch
            {
                ComparisonOperator.GreaterThan => left > right,
                ComparisonOperator.GreaterThanOrEqual => left >= right,
                _ => false
            };
        }

        if (rightIsLowerBound)
        {
            return op switch
            {
                ComparisonOperator.LessThan => left < right,
                ComparisonOperator.LessThanOrEqual => left <= right,
                _ => false
            };
        }

        return op switch
        {
            ComparisonOperator.GreaterThan => left > right,
            ComparisonOperator.LessThan => left < right,
            ComparisonOperator.GreaterThanOrEqual => left >= right,
            ComparisonOperator.LessThanOrEqual => left <= right,
            ComparisonOperator.Equal => left == right,
            ComparisonOperator.NotEqual => left != right,
            _ => false
        };
    }
}
