using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// OHLCV field selector for binding repository candle series into local DSL array variables.
/// </summary>
public enum DslSymbolSeriesField : byte
{
    Close = 0,
    Open = 1,
    High = 2,
    Low = 3,
    Volume = 4,
}

/// <summary>
/// Declares a local candle series binding that populates an array variable prior to batch evaluation.
/// </summary>
public sealed record DslSymbolSeriesBinding(
    string VariableName,
    string Symbol,
    TimeFrame TimeFrame = TimeFrame.D1,
    int BarCount = 500,
    DslSymbolSeriesField Field = DslSymbolSeriesField.Close,
    bool IncludePartialBar = false);

/// <summary>
/// Execution request for <see cref="IDslExecutionService"/> local DSL batch evaluation.
/// </summary>
public sealed record DslExecutionRequest(
    IReadOnlyDictionary<string, decimal> ScalarVariables,
    IReadOnlyDictionary<string, IReadOnlyList<decimal>>? ArrayVariables,
    IReadOnlyList<ExpressionCalculator.CalculatorBatchItem> Expressions,
    IReadOnlyList<DslSymbolSeriesBinding>? SymbolBindings = null,
    CalculatorLimits? OverrideLimits = null);

/// <summary>
/// Result of a local DSL batch evaluation paired with the effective <see cref="CalculatorLimits"/> applied.
/// </summary>
public sealed record DslExecutionResult(
    CalculatorLimits EffectiveLimits,
    IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> Results);

/// <summary>
/// Executes local StockAnalyzer DSL expression batches using the active performance profile without MCP transport constraints.
/// </summary>
public interface IDslExecutionService
{
    /// <summary>
    /// Resolves the active <see cref="CalculatorLimits"/> from the configured performance profile, falling back to <see cref="CalculatorLimits.Default"/>.
    /// </summary>
    CalculatorLimits GetActiveLimits();

    /// <summary>
    /// Executes a synchronous DSL batch directly on the calling thread.
    /// Throws <see cref="InvalidOperationException"/> when <see cref="DslExecutionRequest.SymbolBindings"/> is non-empty.
    /// </summary>
    DslExecutionResult EvaluateBatch(
        DslExecutionRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads any requested symbol series asynchronously, reserves working-memory budget when expanded,
    /// and executes the DSL batch on a background thread pool worker.
    /// </summary>
    Task<DslExecutionResult> EvaluateBatchAsync(
        DslExecutionRequest request,
        CancellationToken cancellationToken = default);
}
