using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.ReadOnly.Search;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Local DSL batch execution service backed by <see cref="ExpressionCalculator"/>,
/// <see cref="IPerformanceProfileService"/>, <see cref="IDataService"/>, and <see cref="IResourceBudgetCoordinator"/>.
/// </summary>
public sealed partial class DslExecutionService : IDslExecutionService, IDslEffectiveDateExecutionService
{
    private readonly IPerformanceProfileService? _performanceProfileService;
    private readonly IDataService? _dataService;
    private readonly IResourceBudgetCoordinator? _resourceBudgetCoordinator;
    private readonly IExternalSearchDatasetProvider? _externalDatasetProvider;
    private readonly IReadOnlyMarketDataSource? _registeredTickerSource;

    public DslExecutionService(
        IPerformanceProfileService? performanceProfileService = null,
        IDataService? dataService = null,
        IResourceBudgetCoordinator? resourceBudgetCoordinator = null,
        IExternalSearchDatasetProvider? externalDatasetProvider = null,
        IReadOnlyMarketDataSource? registeredTickerSource = null)
    {
        _performanceProfileService = performanceProfileService;
        _dataService = dataService;
        _resourceBudgetCoordinator = resourceBudgetCoordinator;
        _externalDatasetProvider = externalDatasetProvider;
        _registeredTickerSource = registeredTickerSource;
    }

    /// <inheritdoc />
    public CalculatorLimits GetActiveLimits()
    {
        if (_performanceProfileService is null)
        {
            return CalculatorLimits.Default;
        }

        ResolvedPerformanceResources resources = _performanceProfileService.ResolveEffectiveResources();
        return CalculatorLimits.CreateFromResources(resources);
    }

    /// <inheritdoc />
    public DslExecutionResult EvaluateBatch(
        DslExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);

        if (request.SymbolBindings is { Count: > 0 })
        {
            throw new InvalidOperationException("Use EvaluateBatchAsync when SymbolBindings are specified.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        CalculatorLimits effectiveLimits = ResolveEffectiveLimits(request);

        IDisposable? lease = null;
        if (effectiveLimits.ExpansionMode == DslExpansionMode.ProfileExpanded && _resourceBudgetCoordinator is not null)
        {
            long estimatedBytes = EstimateWorkingMemoryBytes(effectiveLimits);
            if (!_resourceBudgetCoordinator.TryAcquire(estimatedBytes, out lease))
            {
                throw new InvalidOperationException(
                    $"Resource budget admission denied for local DSL batch execution ({estimatedBytes} bytes requested).");
            }
        }

        try
        {
            IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(
                request.ScalarVariables,
                request.ArrayVariables,
                request.Expressions,
                effectiveLimits,
                cancellationToken);

            return new DslExecutionResult(effectiveLimits, results);
        }
        finally
        {
            lease?.Dispose();
        }
    }

    /// <inheritdoc />
    public async Task<DslExecutionResult> EvaluateBatchAsync(
        DslExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);
        cancellationToken.ThrowIfCancellationRequested();

        CalculatorLimits effectiveLimits = ResolveEffectiveLimits(request);
        IReadOnlyDictionary<string, IReadOnlyList<decimal>>? effectiveArrays = request.ArrayVariables;

        if (request.SymbolBindings is { Count: > 0 } bindings)
        {
            if (_dataService is null)
            {
                throw new InvalidOperationException("IDataService is required when SymbolBindings are specified.");
            }

            effectiveArrays = await ResolveSymbolBindingsAsync(
                request.ScalarVariables,
                request.ArrayVariables,
                bindings,
                effectiveLimits,
                cancellationToken).ConfigureAwait(false);
        }

        IDisposable? lease = null;
        if (effectiveLimits.ExpansionMode == DslExpansionMode.ProfileExpanded && _resourceBudgetCoordinator is not null)
        {
            long estimatedBytes = EstimateWorkingMemoryBytes(effectiveLimits);
            lease = await _resourceBudgetCoordinator.AcquireAsync(estimatedBytes, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = await Task.Run(
                () => ExpressionCalculator.EvaluateBatch(
                    request.ScalarVariables,
                    effectiveArrays,
                    request.Expressions,
                    effectiveLimits,
                    cancellationToken),
                cancellationToken).ConfigureAwait(false);

            return new DslExecutionResult(effectiveLimits, results);
        }
        finally
        {
            lease?.Dispose();
        }
    }

    private static void ValidateRequest(DslExecutionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.ScalarVariables);
        ArgumentNullException.ThrowIfNull(request.Expressions);
    }

    private CalculatorLimits ResolveEffectiveLimits(DslExecutionRequest request)
    {
        if (request.OverrideLimits is { } overrideLimits)
        {
            overrideLimits.Validate();
            return overrideLimits;
        }

        return GetActiveLimits();
    }

    // Pre-execution admission estimate after binding materialization, not a peak-memory bound.
    // The factor allows the equivalent of three max-length double buffers; it is not a measured
    // derivation or a guarantee of three concurrent rentals. Actual rented lengths, bucket
    // rounding, retained pool capacity, binding loads and materialized arrays are not measured
    // here; this is neither actual process memory usage nor guaranteed free memory.
    private const long LargeMatrixScratchBufferFactor = 3L;

    private static long EstimateWorkingMemoryBytes(CalculatorLimits limits)
    {
        long scratchMultiplier = limits.ExpansionMode == DslExpansionMode.ProfileExpanded
            ? LargeMatrixScratchBufferFactor
            : 1L;
        return ((long)limits.MaxArenaElements * sizeof(decimal)) +
               ((long)limits.MaxArrayLength * sizeof(double) * scratchMultiplier);
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<decimal>>> ResolveSymbolBindingsAsync(
        IReadOnlyDictionary<string, decimal> scalarVariables,
        IReadOnlyDictionary<string, IReadOnlyList<decimal>>? arrayVariables,
        IReadOnlyList<DslSymbolSeriesBinding> bindings,
        CalculatorLimits effectiveLimits,
        CancellationToken cancellationToken)
    {
        var usedNames = new HashSet<string>(scalarVariables.Keys, StringComparer.Ordinal);
        var resolvedArrays = new Dictionary<string, IReadOnlyList<decimal>>(
            (arrayVariables?.Count ?? 0) + bindings.Count,
            StringComparer.Ordinal);

        if (arrayVariables is not null)
        {
            foreach (var kvp in arrayVariables)
            {
                if (!usedNames.Add(kvp.Key))
                {
                    throw new ArgumentException($"Duplicate DSL variable name '{kvp.Key}'.", nameof(arrayVariables));
                }

                resolvedArrays[kvp.Key] = kvp.Value;
            }
        }

        for (int i = 0; i < bindings.Count; i++)
        {
            DslSymbolSeriesBinding binding = bindings[i]
                ?? throw new ArgumentNullException(nameof(bindings), $"Binding at index {i} cannot be null.");

            if (string.IsNullOrWhiteSpace(binding.Symbol))
            {
                throw new ArgumentException($"Symbol binding at index {i} must specify a non-empty symbol.", nameof(bindings));
            }

            if (!ExpressionCalculator.TryValidateDeclaredIdentifier(
                    binding.VariableName,
                    allowFunctionNameVariables: false,
                    out ExpressionCalculator.DeclaredIdentifierValidationError identifierError))
            {
                throw new ArgumentException(
                    $"Invalid DSL variable identifier '{binding.VariableName}': {identifierError}.",
                    nameof(bindings));
            }

            if (binding.BarCount < 1 || binding.BarCount > effectiveLimits.MaxArrayLength)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(bindings),
                    binding.BarCount,
                    $"BarCount for '{binding.VariableName}' must be between 1 and {effectiveLimits.MaxArrayLength}.");
            }

            if (!usedNames.Add(binding.VariableName))
            {
                throw new ArgumentException($"Duplicate DSL variable name '{binding.VariableName}'.", nameof(bindings));
            }
        }

        for (int i = 0; i < bindings.Count; i++)
        {
            DslSymbolSeriesBinding binding = bindings[i];
            IReadOnlyList<CandleData> candles = await _dataService!.LoadCandlesAsync(
                binding.Symbol,
                binding.TimeFrame,
                binding.BarCount,
                binding.IncludePartialBar,
                cancellationToken).ConfigureAwait(false);

            resolvedArrays[binding.VariableName] = ExtractChronologicalSeries(candles, binding.BarCount, binding.Field);
        }

        return resolvedArrays;
    }

    internal static decimal[] ExtractChronologicalSeries(
        IReadOnlyList<CandleData> candles,
        int maxBars,
        DslSymbolSeriesField field)
    {
        if (candles.Count == 0 || maxBars <= 0)
        {
            return Array.Empty<decimal>();
        }

        int count = Math.Min(candles.Count, maxBars);
        int startIndex = candles.Count - count;
        var series = new decimal[count];

        if (field == DslSymbolSeriesField.DateSerial)
        {
            int cachedYear = 0;
            int cachedMonth = 0;
            int cachedDay = 0;
            decimal cachedSerial = 0m;
            bool hasCachedDate = false;

            for (int i = 0; i < count; i++)
            {
                DateTime ts = candles[startIndex + i].Timestamp;
                int year = ts.Year;
                int month = ts.Month;
                int day = ts.Day;
                if (!hasCachedDate || year != cachedYear || month != cachedMonth || day != cachedDay)
                {
                    MathResult<decimal> serialRes = DslQuantAndInfoMath.DateSerial(year, month, day);
                    if (!serialRes.IsOk)
                    {
                        throw new InvalidOperationException(
                            $"Failed to convert candle timestamp '{ts:yyyy-MM-dd}' to DSL serial date: {serialRes.Error}.");
                    }

                    cachedYear = year;
                    cachedMonth = month;
                    cachedDay = day;
                    cachedSerial = serialRes.Value;
                    hasCachedDate = true;
                }

                series[i] = cachedSerial;
            }

            return series;
        }

        for (int i = 0; i < count; i++)
        {
            CandleData candle = candles[startIndex + i];
            series[i] = field switch
            {
                DslSymbolSeriesField.Close => candle.Close,
                DslSymbolSeriesField.Open => candle.Open,
                DslSymbolSeriesField.High => candle.High,
                DslSymbolSeriesField.Low => candle.Low,
                DslSymbolSeriesField.Volume => candle.Volume,
                _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Unsupported OHLCV field."),
            };
        }

        return series;
    }
}
