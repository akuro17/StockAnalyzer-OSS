using System;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Raised when an operation's estimated working-memory footprint exceeds the active performance profile budget
/// or the <see cref="IResourceBudgetCoordinator"/> ceiling.
/// </summary>
public sealed class ResourceBudgetExceededException : InvalidOperationException
{
    public ResourceBudgetExceededException(string message, long estimatedBytes, long budgetBytes)
        : base(message)
    {
        EstimatedBytes = estimatedBytes;
        BudgetBytes = budgetBytes;
    }

    public ResourceBudgetExceededException(string message)
        : base(message)
    {
    }

    public ResourceBudgetExceededException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public long EstimatedBytes { get; }

    public long BudgetBytes { get; }
}
