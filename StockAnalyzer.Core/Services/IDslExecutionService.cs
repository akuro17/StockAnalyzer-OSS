using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly.Search;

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
    DateSerial = 5,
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

/// <summary>Only standalone evaluation is authorized; the explicit historical contexts always fail closed.</summary>
public enum DslEffectiveDatePurpose
{
    StandaloneWorkbench = 0,
    HistoricalBacktest = 1,
    StrategySimulation = 2,
    HistoricalFeatureGeneration = 3,
}

public sealed record DslEffectiveDateScalarBinding(
    string VariableName,
    ExternalSearchDatasetLookupRequest Lookup);

public sealed record DslEffectiveDateExecutionRequest(
    DslExecutionRequest Calculator,
    IReadOnlyList<DslEffectiveDateScalarBinding> Bindings,
    int MaxCalculatorVariables = CalculatorLimits.DefaultMaxInputVariables,
    DslEffectiveDatePurpose Purpose = DslEffectiveDatePurpose.StandaloneWorkbench);

public sealed record DslEffectiveDateBindingMetadata(
    string VariableName,
    string DatasetName,
    string FieldName,
    string CanonicalSymbol,
    decimal NumericValue,
    string UnitOrCurrency,
    DateOnly RequestedEffectiveDate,
    DateOnly? SelectedEffectiveDate)
{
    public const string Classification = "Effective-Date PIT";
    public const string AvailabilityCaveat = "AsOf is an effective date; UpdatedAtUtc is an ingestion/update time, not a publication time. An item effective March 31 but published May 15 was not necessarily knowable April 1. Do not use this binding for historical trading, backtests, or then-known features.";
}

public sealed record DslEffectiveDateExecutionResult(
    DslExecutionResult Evaluation,
    IReadOnlyList<DslEffectiveDateBindingMetadata> Bindings)
{
    public string Classification => DslEffectiveDateBindingMetadata.Classification;
    public string AvailabilityCaveat => DslEffectiveDateBindingMetadata.AvailabilityCaveat;
}

public enum DslEffectiveDateBindingError
{
    InvalidArgument,
    LimitExceeded,
    UnknownDatasetOrField,
    NonDecimalValue,
    UnregisteredSymbol,
    NoStore,
    NoDataAsOf,
    DataSourceUnreadable,
    InvalidSourceEvidence,
    HistoricalUseNotSupported,
}

public sealed class DslEffectiveDateBindingException(
    DslEffectiveDateBindingError code,
    string message,
    string? variableName = null) : Exception(message)
{
    public DslEffectiveDateBindingError Code { get; } = code;
    public string? VariableName { get; } = variableName;
}

/// <summary>Optional local standalone API; not referenced by the pure calculator or the MCP execution surface.</summary>
public interface IDslEffectiveDateExecutionService
{
    Task<DslEffectiveDateExecutionResult> EvaluateWithEffectiveDateAsync(
        DslEffectiveDateExecutionRequest request,
        CancellationToken cancellationToken = default);
}
