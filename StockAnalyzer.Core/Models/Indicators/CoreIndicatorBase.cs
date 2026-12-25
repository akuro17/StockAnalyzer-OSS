using StockAnalyzer.Core.Optimization;
using System.Linq;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Constants;
using System;
using System.Diagnostics;
using System.Reflection;
using StockAnalyzer.Core.Models.DivergenceCross;
using StockAnalyzer.Core.Models.Confluence;
using StockAnalyzer.Core.Services.Analysis;
using System.Collections.Concurrent;
using System.Threading;

namespace StockAnalyzer.Core.Models.Indicators;

/// <summary>
/// Base class for all indicators.
/// Subclasses should override CalculateSeriesCore (for price series) or CalculateCore (for OHLCV candles).
/// </summary>
public abstract class CoreIndicatorBase : ICoreIndicator
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> _propertyCache = new();

    public abstract string Name { get; }
    protected List<decimal?> _values = new();
    public IReadOnlyList<decimal?> Values => _values;

    /// <summary>
    /// Specifies the price type to extract from candles when calculating from OHLCV data.
    /// Default is PriceType.Close.
    /// </summary>
    public virtual PriceType PriceSource { get; set; } = PriceType.Close;

    /// <summary>
    /// Reusable signal provider for indicators that follow the standard naming convention
    /// for signal series (e.g., BullishSignals, BearishSignals).
    /// </summary>
    protected StandardConfluenceSignalProvider? _signalProvider;

    /// <summary>
    /// Context used for the current calculation execution.
    /// Used to pass optimization parameters (e.g. parallelism threshold) to internal methods.
    /// This state is transient and valid only during Calculate execution.
    /// </summary>
    protected OptimizationContext? _executionOptimizationContext;

    /// <summary>
    /// Gets a value indicating whether this indicator should be drawn as an overlay on the main chart (true)
    /// or in a separate panel (false).
    /// Defaults to true.
    /// </summary>
    public virtual bool IsOverlay => true;

    /// <summary>
    /// Configures the indicator with the given parameters.
    /// Default implementation does nothing. Override in derived classes to accept specific parameter types.
    /// </summary>
    public virtual void Configure(CoreIndicatorParameterBase parameters)
    {
        parameters?.Validate();
    }

    /// <summary>
    /// Gets the default settings for this indicator. 
    /// This uses reflection to infer the IndicatorType and the default parameter object based on naming conventions.
    /// Override in derived classes for custom default settings.
    /// </summary>
    public virtual CoreIndicatorSettings GetDefaultSettings()
    {
        var settings = new CoreIndicatorSettings
        {
            TypeEnum = null,
            IsEnabled = false,
            Category = CoreIndicatorCategory.Other,
            Color = IndicatorDefaultConstants.Gray, // Default gray
            Thickness = IndicatorDefaultConstants.DefaultOverlayThickness,
            Style = CoreLineStyle.Solid,
            IsOverlay = this.IsOverlay,
            ParameterObject = null,
            PriceSource = this.PriceSource
        };

        // 1. Auto-discover Category and IsOverlay based on namespace
        var ns = GetType().Namespace ?? string.Empty;
        if (ns.EndsWith(".Oscillators"))
        {
            settings.Category = CoreIndicatorCategory.Oscillator;
            settings.IsOverlay = false;
        }
        else if (ns.EndsWith(".Volume"))
        {
            settings.Category = CoreIndicatorCategory.Volume;
            settings.IsOverlay = false;
        }
        else if (ns.EndsWith(".Volatility"))
        {
            settings.Category = CoreIndicatorCategory.Volatility;
            settings.IsOverlay = false;
        }
        else if (ns.EndsWith(".Trend") || ns.EndsWith(".MovingAverages"))
        {
            settings.Category = CoreIndicatorCategory.Trend;
            settings.IsOverlay = true;
        }
        else if (ns.EndsWith(".Chart"))
        {
            settings.Category = CoreIndicatorCategory.Chart;
            settings.IsOverlay = true;
        }
        else if (ns.EndsWith(".Mathematical"))
        {
            settings.Category = CoreIndicatorCategory.Math;
            settings.IsOverlay = true;
        }
        else if (ns.EndsWith(".Advanced"))
        {
            settings.Category = CoreIndicatorCategory.Other;
            settings.IsOverlay = false;
        }

        // If the specific indicator explicitly overrode IsOverlay, respect it over the namespace default
        bool isOverlayOverridden = GetType().GetProperty(nameof(IsOverlay))?.DeclaringType != typeof(CoreIndicatorBase);
        if (isOverlayOverridden)
        {
            settings.IsOverlay = this.IsOverlay;
        }
        else
        {
            // 2. Auto-discover IsOverlay via Mock Calculation
            try
            {
                var mockCandles = GetMockCandles();
                var testInst = (CoreIndicatorBase)Activator.CreateInstance(GetType())!;

                // 3. Try to auto-discover parameters via naming convention
                string expectedParamName = GetType().Name.Replace("Indicator", "Parameter");
                var paramType = GetType().Assembly.GetTypes()
                    .FirstOrDefault(t => t.Name == expectedParamName && typeof(CoreIndicatorParameterBase).IsAssignableFrom(t));

                if (paramType != null)
                {
                    settings.ParameterObject = (CoreIndicatorParameterBase?)Activator.CreateInstance(paramType);
                    SeedPeriodFromIndicatorDefault(settings.ParameterObject);
                    if (settings.ParameterObject != null)
                    {
                        testInst.Configure(settings.ParameterObject);
                    }
                }

                var result = testInst.Calculate(mockCandles);
                if (result.IsSuccessful && testInst.Values.Any(v => v.HasValue))
                {
                    var validValues = testInst.Values.Where(v => v.HasValue).Select(v => Math.Abs(v!.Value)).ToList();
                    if (validValues.Count > 0)
                    {
                        decimal avg = validValues.Average();
                        // 10000m is the mock base price. 
                        // If average is > 2000 and < 50000, it tracks price scale (meaning it's an overlay)
                        if (avg > 2000m && avg < 50000m)
                        {
                            settings.IsOverlay = true;
                        }
                        else
                        {
                            settings.IsOverlay = false;
                        }
                    }
                }
            }
            catch
            {
                // Ignore calculation errors and fall back to namespace defaults
            }
        }

        // 4. Try to determine TypeEnum from attribute
        var attr = (StockAnalyzerIndicatorAttribute?)Attribute.GetCustomAttribute(GetType(), typeof(StockAnalyzerIndicatorAttribute));
        if (attr != null)
        {
            settings.TypeEnum = attr.IndicatorType;
        }

        // Parameter discovery was moved up to testInst configuration
        if (settings.ParameterObject == null)
        {
            string expectedParamName = GetType().Name.Replace("Indicator", "Parameter");
            var paramType = GetType().Assembly.GetTypes()
                .FirstOrDefault(t => t.Name == expectedParamName && typeof(CoreIndicatorParameterBase).IsAssignableFrom(t));

            if (paramType != null)
            {
                try
                {
                    settings.ParameterObject = (CoreIndicatorParameterBase?)Activator.CreateInstance(paramType);
                    SeedPeriodFromIndicatorDefault(settings.ParameterObject);
                }
                catch { }
            }
        }

        // 5. Last-resort fallback: an indicator that exposes a writable public int Period but has
        // neither a naming-convention parameter class nor a DefaultCoreIndicatorSettings entry would
        // otherwise render as "No parameters" in every settings dialog, leaving its period effectively
        // fixed. Attach a CoreSmaParameter seeded with the indicator's own current default so the period
        // becomes editable and Configure(CoreSmaParameter) is invoked. This consolidates the identical
        // guard previously duplicated in ScreenerCatalogProvider and IndicatorRegistrationViewModel.
        if (settings.ParameterObject == null)
        {
            try
            {
                var periodProp = GetType().GetProperty("Period", BindingFlags.Public | BindingFlags.Instance);
                if (periodProp != null && periodProp.CanWrite && periodProp.PropertyType == typeof(int))
                {
                    int currentPeriod = (int)(periodProp.GetValue(this) ?? 0);
                    if (currentPeriod > 0)
                    {
                        settings.ParameterObject = new CoreSmaParameter { Period = currentPeriod };
                    }
                }
            }
            catch (AmbiguousMatchException)
            {
                // GetProperty("Period") matched more than one property (a derived `new` shadowing a
                // base member). Cannot pick one safely - leave ParameterObject null.
            }
        }

        // Assign category-appropriate default color instead of gray fallback.
        // This ensures indicators without explicit DefaultCoreIndicatorSettings entries
        // get visually meaningful colors instead of #808080.
        settings.Color = settings.Category switch
        {
            CoreIndicatorCategory.Trend => IndicatorDefaultConstants.SmaColor,          // DodgerBlue #1E90FF
            CoreIndicatorCategory.Oscillator => IndicatorDefaultConstants.RsiColor,      // Purple #AB47BC
            CoreIndicatorCategory.Volume => IndicatorDefaultConstants.Cyan,       // Cyan #00ACC1
            CoreIndicatorCategory.Volatility => IndicatorDefaultConstants.RsiColor,     // Purple #AB47BC
            CoreIndicatorCategory.Chart => IndicatorDefaultConstants.SmaColor,          // DodgerBlue #1E90FF
            CoreIndicatorCategory.Math => IndicatorDefaultConstants.SmaColor,           // DodgerBlue #1E90FF
            _ => IndicatorDefaultConstants.RsiColor                                     // Purple #AB47BC (Advanced/Other → sub-window)
        };

        // Also set appropriate thickness for sub-panel indicators
        if (!settings.IsOverlay)
        {
            settings.Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness;
        }

        return settings;
    }

    /// <summary>
    /// Overwrites <paramref name="parameterObject"/>'s writable public <c>int Period</c> property
    /// (if it has one) with this indicator's own current <c>Period</c> value (if it has one), when
    /// both exist. Fixes a naming-convention-discovered parameter class (e.g.
    /// <see cref="Parameters.CoreSmaParameter"/> for <see cref="MovingAverages.CoreSmaIndicator"/>)
    /// whose own hardcoded default can drift out of sync with the indicator class's own hardcoded
    /// default -- as found for SMA and EMA (indicator default 20, parameter class default 14,
    /// inherited by <see cref="Parameters.CoreEmaParameter"/>) -- without touching either class's
    /// own default field value, since <see cref="Parameters.CoreSmaParameter"/>'s bare default is
    /// separately relied upon elsewhere (e.g. <c>IndicatorRegistrationViewModel.BindToSide</c>'s
    /// generic screener-catalog fallback) where no such drift exists to correct. A no-op for every
    /// indicator whose two defaults already agree (the vast majority).
    /// </summary>
    private void SeedPeriodFromIndicatorDefault(CoreIndicatorParameterBase? parameterObject)
    {
        if (parameterObject is null)
        {
            return;
        }

        try
        {
            var indicatorPeriod = GetType().GetProperty("Period", BindingFlags.Public | BindingFlags.Instance);
            var paramPeriod = parameterObject.GetType().GetProperty("Period", BindingFlags.Public | BindingFlags.Instance);
            if (indicatorPeriod is null || indicatorPeriod.PropertyType != typeof(int)
                || paramPeriod is null || paramPeriod.PropertyType != typeof(int) || !paramPeriod.CanWrite)
            {
                return;
            }

            var currentPeriod = (int)(indicatorPeriod.GetValue(this) ?? 0);
            if (currentPeriod > 0)
            {
                paramPeriod.SetValue(parameterObject, currentPeriod);
            }
        }
        catch (AmbiguousMatchException)
        {
            // GetProperty("Period") matched more than one property (a derived `new` shadowing a
            // base member). Cannot pick one safely - leave the parameter object's Period as-is.
        }
    }

    private static List<CoreCandleData>? _mockCandles;
    private static List<CoreCandleData> GetMockCandles()
    {
        if (_mockCandles != null) return _mockCandles;

        var mockCandles = new List<CoreCandleData>();
        decimal currentPrice = 10000m; // Base price for mock calculation (to distinguish from 0-100 oscillators)
        var random = new Random(12345); // Deterministic random seed
        var startDate = new DateTime(2020, 1, 1);

        for (int i = 0; i < 500; i++)
        {
            decimal change = (decimal)(random.NextDouble() * 100 - 50); // +/- 50 price change
            currentPrice += change;
            mockCandles.Add(new CoreCandleData(
                Timestamp: startDate.AddDays(i),
                Open: currentPrice - 20,
                High: currentPrice + 50,
                Low: currentPrice - 50,
                Close: currentPrice,
                Volume: (long)(1000000 + random.NextDouble() * 500000)
            ));
        }

        return _mockCandles = mockCandles;
    }

    /// <summary>
    /// Calculates the indicator with a specific optimization context.
    /// </summary>
    public IIndicatorResult Calculate(IReadOnlyList<CoreCandleData> candles, OptimizationContext context)
    {
        _executionOptimizationContext = context;
        try
        {
            return Calculate(candles);
        }
        finally
        {
            _executionOptimizationContext = null;
        }
    }

    /// <summary>
    /// Calculates the indicator and returns the result.
    /// Wraps CalculateCore with error handling.
    /// </summary>
    public IIndicatorResult Calculate(IReadOnlyList<CoreCandleData> candles)
        => CalculateGuarded(candles, CancellationToken.None);

    /// <summary>
    /// The one definition of the guards and the error handling around <see cref="CalculateCore(IReadOnlyList{CoreCandleData}, CancellationToken)"/>: null and empty input, and a
    /// failure result for an exception. An <see cref="OperationCanceledException"/> is the one exception that is NOT turned into a failure result, and only when
    /// <paramref name="cancellationToken"/> can be cancelled (a call that cannot be cancelled behaves exactly as before). The token belongs to the call, never to the instance.
    /// </summary>
    protected IIndicatorResult CalculateGuarded(IReadOnlyList<CoreCandleData> candles, CancellationToken cancellationToken)
    {
        _values.Clear();
        if (this is ICanonicalDailyIndicatorOutputs dailyOutputs) dailyOutputs.ResetDailyOutputs();
        else if (candles is CanonicalDailyIndicatorInput<CoreCandleData> proof) candles = proof.Window;

        if (candles == null)
        {
            return IndicatorResult.Failure("Candles data is null.");
        }

        if (candles.Count == 0)
        {
            return IndicatorResult.Empty();
        }

        try
        {
            return CalculateCore(candles, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.CanBeCanceled)
        {
            throw;
        }
        catch (Exception ex)
        {
            return IndicatorResult.Failure($"Calculation error: {ex.Message}");
        }
    }

    /// <summary>
    /// Shared null/empty/cancellation wrapper for profile-aware calculations that bypass low static period caps,
    /// recording slow-execution telemetry when elapsed time meets <see cref="IndicatorWorkloadEstimator.SlowIndicatorWarningElapsedMs"/>.
    /// </summary>
    protected IIndicatorResult CalculateGuardedWithProfile(
        IReadOnlyList<CoreCandleData> candles,
        Func<IReadOnlyList<CoreCandleData>, CancellationToken, IIndicatorResult> body,
        CancellationToken cancellationToken,
        ICollection<string>? warnings = null)
    {
        _values.Clear();

        if (candles == null)
        {
            return IndicatorResult.Failure("Candles data is null.");
        }

        if (candles.Count == 0)
        {
            return IndicatorResult.Empty();
        }

        long startTimestamp = Stopwatch.GetTimestamp();
        try
        {
            var result = body(candles, cancellationToken);
            if (warnings is not null)
            {
                double elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
                if (elapsedMs >= IndicatorWorkloadEstimator.SlowIndicatorWarningElapsedMs)
                {
                    warnings.Add(
                        $"{Name} execution time ({elapsedMs:F0} ms) exceeded {IndicatorWorkloadEstimator.SlowIndicatorWarningElapsedMs} ms.");
                }
            }
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.CanBeCanceled)
        {
            throw;
        }
        catch (Exception ex)
        {
            return IndicatorResult.Failure($"Calculation error: {ex.Message}");
        }
    }

    /// <summary>
    /// Calculates the indicator directly from an input series with an optional dynamic periods series.
    /// Default implementation wraps CalculateSeriesCore with error handling.
    /// </summary>
    public virtual IIndicatorResult CalculateSeries(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
    {
        _values.Clear();
        if (this is ICanonicalDailyIndicatorOutputs dailyOutputs) dailyOutputs.ResetDailyOutputs();

        if (series == null)
        {
            return IndicatorResult.Failure("Series data is null.");
        }

        if (series.Count == 0)
        {
            return IndicatorResult.Empty();
        }

        try
        {
            return CalculateSeriesCore(series, dynamicPeriods);
        }
        catch (Exception ex)
        {
            return IndicatorResult.Failure($"Series calculation error: {ex.Message}");
        }
    }

    /// <summary>
    /// Calculates the indicator values asynchronously using the provided execution context.
    /// Base implementation wraps the synchronous Calculate method.
    /// Override this in subclasses that require true async execution.
    /// </summary>
    public virtual Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
    {
        // Default to synchronous calculation
        return Task.FromResult(Calculate(candles));
    }

    /// <summary>
    /// Override in derived classes to perform the actual candle-based calculation.
    /// Default implementation extracts the PriceSource series and calls CalculateSeriesCore.
    /// </summary>
    protected virtual IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
    {
        var series = PriceDataHelper.ExtractPriceSeries(candles, PriceSource);
        return CalculateSeriesCore(series, null);
    }

    /// <summary>
    /// The candle-based calculation of a call that may carry a cancellation token. The default ignores the token and calls <see cref="CalculateCore(IReadOnlyList{CoreCandleData})"/>;
    /// an indicator with a long-running loop overrides it and checks the token inside the loop.
    /// </summary>
    protected virtual IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken cancellationToken)
        => CalculateCore(candles);

    /// <summary>
    /// Override in derived classes to perform the actual series-based calculation.
    /// Default implementation creates synthetic candles and delegates to CalculateCore.
    /// </summary>
    protected virtual IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => ExecuteSeriesOnCandles(series, CalculateCore);

    /// <summary>
    /// Shared profile-aware series entry point that validates inputs, slices past leading nulls, executes
    /// <paramref name="candleRunner"/> on synthetic OHLCV candles, restores leading nulls, and preserves cancellation.
    /// </summary>
    protected IIndicatorResult CalculateSeriesViaCandleRunner(
        IReadOnlyList<decimal?> series,
        Func<IReadOnlyList<CoreCandleData>, IIndicatorResult> candleRunner)
    {
        ArgumentNullException.ThrowIfNull(candleRunner);
        _values.Clear();

        if (series == null)
        {
            return IndicatorResult.Failure("Series data is null.");
        }

        if (series.Count == 0)
        {
            return IndicatorResult.Empty();
        }

        try
        {
            return ExecuteSeriesOnCandles(series, candleRunner);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return IndicatorResult.Failure($"Series calculation error: {ex.Message}");
        }
    }

    private IIndicatorResult ExecuteSeriesOnCandles(
        IReadOnlyList<decimal?> series,
        Func<IReadOnlyList<CoreCandleData>, IIndicatorResult> candleRunner)
    {
        int firstValidIdx = -1;
        for (int i = 0; i < series.Count; i++)
        {
            if (series[i].HasValue)
            {
                firstValidIdx = i;
                break;
            }
        }

        if (firstValidIdx < 0)
        {
            return IndicatorResult.Empty();
        }

        int n = series.Count;
        decimal baselineVal = series[firstValidIdx]!.Value;

        // Legacy full-length fill path
        IIndicatorResult ExecuteLegacyPath()
        {
            ClearInstanceSeriesProperties();

            var fullSynthetic = new List<CoreCandleData>(n);
            var baseTime = DateTime.Today;
            for (int i = 0; i < n; i++)
            {
                decimal val = series[i] ?? baselineVal;
                fullSynthetic.Add(new CoreCandleData(baseTime.AddDays(i), val, val, val, val, 0));
            }

            var legacyResult = candleRunner(fullSynthetic);
            if (firstValidIdx > 0 && legacyResult.IsSuccessful)
            {
                var sanitizedSeries = new Dictionary<string, IReadOnlyList<decimal?>>(StringComparer.OrdinalIgnoreCase);
                foreach (var seriesName in legacyResult.SeriesNamesList)
                {
                    var originalList = legacyResult.GetSeries(seriesName);
                    var sList = new List<decimal?>(originalList.Count);
                    for (int i = 0; i < originalList.Count; i++)
                    {
                        sList.Add(i < firstValidIdx ? null : originalList[i]);
                    }
                    sanitizedSeries[seriesName] = sList;
                }

                SyncInstanceSeriesProperties(sanitizedSeries);

                return IndicatorResult.Success(sanitizedSeries, legacyResult.CustomData, legacyResult.SignalProvider);
            }

            return legacyResult;
        }

        // F == 0: Execute legacy path directly (100% backward equivalence)
        if (firstValidIdx == 0)
        {
            return ExecuteLegacyPath();
        }

        // F > 0: Valid-slice path
        int sliceLength = n - firstValidIdx;
        var syntheticCandles = new List<CoreCandleData>(sliceLength);
        var today = DateTime.Today;

        for (int k = 0; k < sliceLength; k++)
        {
            int originalIdx = firstValidIdx + k;
            decimal val = series[originalIdx] ?? baselineVal;
            syntheticCandles.Add(new CoreCandleData(today.AddDays(originalIdx), val, val, val, val, 0));
        }

        var result = candleRunner(syntheticCandles);
        if (!result.IsSuccessful)
        {
            ClearInstanceSeriesProperties();
            return result;
        }

        // Fallback to legacy path if CustomData or SignalProvider is present (index-aligned payloads must not shift)
        if (result.CustomData != null || result.SignalProvider != null)
        {
            return ExecuteLegacyPath();
        }

        // Defensive check: verify all series match sliceLength
        foreach (var seriesName in result.SeriesNamesList)
        {
            var originalList = result.GetSeries(seriesName);
            if (originalList == null || originalList.Count != sliceLength)
            {
                return ExecuteLegacyPath();
            }
        }

        // Pad each series with F nulls to restore full length n
        var paddedSeries = new Dictionary<string, IReadOnlyList<decimal?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var seriesName in result.SeriesNamesList)
        {
            var originalList = result.GetSeries(seriesName);
            var paddedList = new List<decimal?>(n);
            for (int i = 0; i < firstValidIdx; i++)
            {
                paddedList.Add(null);
            }
            paddedList.AddRange(originalList);
            paddedSeries[seriesName] = paddedList;
        }

        SyncInstanceSeriesProperties(paddedSeries);

        return IndicatorResult.Success(paddedSeries, null, null);
    }

    private PropertyInfo[] GetCachedProperties()
    {
        var type = GetType();
        if (!_propertyCache.TryGetValue(type, out var properties))
        {
            properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            _propertyCache.TryAdd(type, properties);
        }
        return properties;
    }

    private void ClearInstanceSeriesProperties()
    {
        _values.Clear();
        var properties = GetCachedProperties();
        foreach (var prop in properties)
        {
            if (prop.Name != nameof(Values) &&
                prop.GetValue(this) is List<decimal?> list)
            {
                list.Clear();
            }
        }
    }

    private void SyncInstanceSeriesProperties(IReadOnlyDictionary<string, IReadOnlyList<decimal?>> seriesMap)
    {
        if (seriesMap.TryGetValue(IndicatorResult.MainSeriesName, out var mainPadded))
        {
            _values.Clear();
            _values.AddRange(mainPadded);
        }

        var properties = GetCachedProperties();
        foreach (var prop in properties)
        {
            if (prop.Name == nameof(Values))
            {
                continue;
            }

            if (seriesMap.TryGetValue(prop.Name, out var paddedList) &&
                prop.GetValue(this) is List<decimal?> list)
            {
                list.Clear();
                list.AddRange(paddedList);
            }
        }
    }

    /// <summary>
    /// Calculates the indicator values/objects in parallel by partitioning the candle data indices.
    /// Only for non-recursive indicators whose value at a bar is a function of a fixed window of the input (SMA, Bollinger Bands).
    /// A recursive indicator (one that carries its previous result: EMA, Wilder smoothing, RSI, MACD, ...) must not use it: splitting such a series
    /// changes the values (see docs/SA_ARCHITECTURE_RULES.md, parallel splitting rule).
    /// </summary>
    protected IReadOnlyList<TResult> CalculateParallel<TResult>(
        IReadOnlyList<CoreCandleData> candles,
        Func<IReadOnlyList<CoreCandleData>, int, int, List<TResult>> calculateSegment,
        OptimizationContext? context = null)
    {
        if (candles == null || candles.Count == 0)
        {
            return new List<TResult>();
        }

        var ctx = context ?? _executionOptimizationContext ?? new OptimizationContext();

        if (candles.Count < ctx.ParallelizationThreshold)
        {
            return calculateSegment(candles, 0, candles.Count);
        }

        try
        {
            return CalculateParallelAsync(candles, calculateSegment, ctx).GetAwaiter().GetResult();
        }
        catch (AggregateException ae)
        {
            throw ae.InnerException ?? ae;
        }
    }

    /// <summary>
    /// Asynchronous version of CalculateParallel for candles.
    /// Only for non-recursive fixed-window indicators (SMA, Bollinger Bands); a recursive indicator must not use it
    /// (see docs/SA_ARCHITECTURE_RULES.md, parallel splitting rule).
    /// </summary>
    protected async Task<IReadOnlyList<TResult>> CalculateParallelAsync<TResult>(
        IReadOnlyList<CoreCandleData> candles,
        Func<IReadOnlyList<CoreCandleData>, int, int, List<TResult>> calculateSegment,
        OptimizationContext context)
    {
        var indices = Enumerable.Range(0, candles.Count).ToList();

        var taggedResults = await WorkloadPartitioner.ExecuteParallelAsync(
            indices,
            context,
            (chunkIndices) =>
            {
                if (chunkIndices.Count == 0) return Enumerable.Empty<(int StartIndex, List<TResult> Values)>();

                int start = chunkIndices[0];
                int count = chunkIndices.Count;
                int end = start + count;

                var segmentResults = calculateSegment(candles, start, end);

                return new[] { (StartIndex: start, Values: segmentResults) };
            }
        ).ConfigureAwait(false);

        var finalResults = taggedResults
            .OrderBy(x => x.StartIndex)
            .SelectMany(x => x.Values)
            .ToList();

        return finalResults;
    }

    /// <summary>
    /// Calculates the indicator values/objects in parallel by partitioning price series indices.
    /// Only for non-recursive indicators whose value at a bar is a function of a fixed window of the input (SMA, Bollinger Bands).
    /// A recursive indicator (one that carries its previous result: EMA, Wilder smoothing, RSI, MACD, ...) must not use it: splitting such a series
    /// changes the values (see docs/SA_ARCHITECTURE_RULES.md, parallel splitting rule).
    /// </summary>
    protected IReadOnlyList<TResult> CalculateParallel<TResult>(
        IReadOnlyList<decimal?> series,
        Func<IReadOnlyList<decimal?>, int, int, List<TResult>> calculateSegment,
        OptimizationContext? context = null)
    {
        if (series == null || series.Count == 0)
        {
            return new List<TResult>();
        }

        var ctx = context ?? _executionOptimizationContext ?? new OptimizationContext();

        if (series.Count < ctx.ParallelizationThreshold)
        {
            return calculateSegment(series, 0, series.Count);
        }

        try
        {
            return CalculateParallelAsync(series, calculateSegment, ctx).GetAwaiter().GetResult();
        }
        catch (AggregateException ae)
        {
            throw ae.InnerException ?? ae;
        }
    }

    /// <summary>
    /// Asynchronous version of CalculateParallel for price series.
    /// Only for non-recursive fixed-window indicators (SMA, Bollinger Bands); a recursive indicator must not use it
    /// (see docs/SA_ARCHITECTURE_RULES.md, parallel splitting rule).
    /// </summary>
    protected async Task<IReadOnlyList<TResult>> CalculateParallelAsync<TResult>(
        IReadOnlyList<decimal?> series,
        Func<IReadOnlyList<decimal?>, int, int, List<TResult>> calculateSegment,
        OptimizationContext context)
    {
        var indices = Enumerable.Range(0, series.Count).ToList();

        var taggedResults = await WorkloadPartitioner.ExecuteParallelAsync(
            indices,
            context,
            (chunkIndices) =>
            {
                if (chunkIndices.Count == 0) return Enumerable.Empty<(int StartIndex, List<TResult> Values)>();

                int start = chunkIndices[0];
                int count = chunkIndices.Count;
                int end = start + count;

                var segmentResults = calculateSegment(series, start, end);

                return new[] { (StartIndex: start, Values: segmentResults) };
            }
        ).ConfigureAwait(false);

        var finalResults = taggedResults
            .OrderBy(x => x.StartIndex)
            .SelectMany(x => x.Values)
            .ToList();

        return finalResults;
    }

    /// <summary>
    /// Automatically creates an IIndicatorResult by reflectively discovering public properties
    /// that are of type IEnumerable<decimal?>.
    /// </summary>
    /// <returns>IIndicatorResult with all discovered series.</returns>
    protected IIndicatorResult CreateAutomaticResult()
    {
        var series = new Dictionary<string, IReadOnlyList<decimal?>>();

        if (_values != null)
        {
            series[IndicatorResult.MainSeriesName] = _values;
        }

        var properties = GetCachedProperties();

        foreach (var prop in properties)
        {
            if (Attribute.IsDefined(prop, typeof(StockAnalyzer.Core.Models.Attributes.IndicatorResultIgnoreAttribute)))
            {
                continue;
            }

            if (prop.Name == nameof(Values))
            {
                continue;
            }

            if (typeof(IEnumerable<decimal?>).IsAssignableFrom(prop.PropertyType))
            {
                var value = prop.GetValue(this) as IEnumerable<decimal?>;
                if (value != null)
                {
                    var list = value as IReadOnlyList<decimal?> ?? value.ToList();
                    series[prop.Name] = list;
                }
            }

            if (_signalProvider == null || _signalProvider.SeriesCount == 0)
            {
                if (prop.Name == "BullishSignals" || prop.Name == "BuySignals")
                {
                    _signalProvider ??= new StandardConfluenceSignalProvider();
                    _signalProvider.MapSeries(prop.Name, SignalType.GenericBullish, SignalDirection.Bullish);
                }
                else if (prop.Name == "BearishSignals" || prop.Name == "SellSignals")
                {
                    _signalProvider ??= new StandardConfluenceSignalProvider();
                    _signalProvider.MapSeries(prop.Name, SignalType.GenericBearish, SignalDirection.Bearish);
                }
            }
        }

        return IndicatorResult.Success(series, signalProvider: _signalProvider);
    }
}
