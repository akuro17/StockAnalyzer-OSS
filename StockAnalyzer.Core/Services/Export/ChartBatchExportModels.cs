using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>Non-interactive file conflict handling policy for batch chart exports.</summary>
public enum ChartBatchConflictPolicy
{
    /// <summary>Skip targets whose output file already exists (overwrite: false, skipUnchanged: false).</summary>
    SkipExisting = 0,

    /// <summary>Skip targets unchanged since the previous manifest entry and merge updates into the manifest.</summary>
    SkipUnchangedMerge = 1,

    /// <summary>Overwrite existing output files unconditionally.</summary>
    Overwrite = 2,
}

/// <summary>Core error categories emitted during batch chart export validation or execution.</summary>
public enum ChartBatchErrorCode
{
    InvalidArgument,
    UnsupportedTimeFrame,
    TickerNotFound,
    AmbiguousSymbol,
    DataUnavailable,
    GroupNotFound,
    LimitExceeded,
    IncompatibleAxisKind,
    NoComparableSeries,
    InvalidIndicatorParameter,
    InsufficientMarketData,
    ValidationFailed,
    InternalError,
}

/// <summary>Structured Core exception for batch chart export failures.</summary>
public sealed class ChartBatchExportException : Exception
{
    public ChartBatchExportException(
        ChartBatchErrorCode errorCode,
        string message,
        string? parameter = null,
        string? hint = null,
        ChartDerivedFromEvidence? derivedFrom = null,
        string? missingReason = null,
        string? externalCode = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        Parameter = parameter;
        Hint = hint;
        DerivedFrom = derivedFrom;
        MissingReason = missingReason;
        ExternalCode = externalCode;
    }

    public ChartBatchErrorCode ErrorCode { get; }
    public string? Parameter { get; }
    public string? Hint { get; }
    public ChartDerivedFromEvidence? DerivedFrom { get; }
    public string? MissingReason { get; }
    public string? ExternalCode { get; }
    public ChartBatchExportResult? BatchEvidence { get; init; }
}

/// <summary>Batch PNG export bounds and resource admission constants (max 1920x1200, PNG-only).</summary>
public sealed record ChartBatchExportLimits
{
    public const int HardMaxWidth = 1920;
    public const int HardMaxHeight = 1200;
    public const int DefaultWidth = 1200;
    public const int DefaultHeight = 800;
    public const int DefaultBarCount = 120;
    public const int PresetHdWidth = 1280;
    public const int PresetHdHeight = 720;
    public const int PresetFullHdWidth = 1920;
    public const int PresetFullHdHeight = 1080;
    public const int MinStandardWidth = 200;
    public const int MinStandardHeight = 120;
    public const int MinCompactWidth = 64;
    public const int MinCompactHeight = 20;
    public const long MaxSingleImageBufferBytes = 67_108_864L; // 64 MiB defensive net
    public const long DefaultParallelWorkerBudgetBytes = 268_435_456L; // 256 MiB
    public const int DefaultMaxParallelism = 4;
    public const int MaxFailureSamples = 20;

    public int MaxWidth { get; init; } = HardMaxWidth;
    public int MaxHeight { get; init; } = HardMaxHeight;
    public long ParallelWorkerBudgetBytes { get; init; } = DefaultParallelWorkerBudgetBytes;
    public int MaxChartExportParallelism { get; init; } = DefaultMaxParallelism;
    public int MaxChartExportSymbols { get; init; } = 50;
    public int MaxChartExportImages { get; init; } = 50;
    public int MaxCompactChartExportImages { get; init; } = 1500;
    public int MaxChartExportGroupMembers { get; init; } = 2000;
    public long MaxBatchTotalPixels { get; init; } = 115_200_000L;
    public int MaxCandlesPerRequest { get; init; } = 2000;
    public int MaxChartImageBars { get; init; } = 500;
    public int MinBarsToRenderNormalized { get; init; } = 2;
    public int MaxImageOverlays { get; init; } = 5;
    public int MaxImageSavedDrawings { get; init; } = 50;
    public int MaxImageHorizontalLines { get; init; } = 20;
    public string DefaultBaselineAboveColor { get; init; } = AiChartBaselineOptions.DefaultAboveColorHex;
    public string DefaultBaselineBelowColor { get; init; } = AiChartBaselineOptions.DefaultBelowColorHex;
    public string DefaultBaselineLineColor { get; init; } = AiChartBaselineOptions.DefaultLineColorHex;
    public decimal CompactVerticalPaddingPercent { get; init; } = AiChartLayoutOptions.DefaultCompactVerticalPaddingPercent;
    public decimal MinLineBarSpacingPx { get; init; } = AiChartLayoutOptions.DefaultMinLineBarSpacingPx;
    public int MinCompactImageWidthPx { get; init; } = MinCompactWidth;
    public int MinCompactImageHeightPx { get; init; } = MinCompactHeight;
    public int CompactChartMaxPixels { get; init; } = AiChartLayoutOptions.DefaultCompactChartMaxPixels;
    public string? ChartImageFontFamily { get; init; }
    public long? TypedReplyBudgetCeilingBytes { get; init; }

    public static ChartBatchExportLimits GuiDefaults { get; } = new();

    public int EffectiveMaxChartImageBars => Math.Min(MaxChartImageBars, MaxCandlesPerRequest);

    /// <summary>
    /// Computes the Phase-A calibrated working-memory reservation estimate E(width, height) for a PNG batch render.
    /// </summary>
    public static ChartImageResourceEstimate CreatePngBatchEstimate(int widthPx, int heightPx)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(widthPx);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightPx);

        long maxEncodedBytes = checked((long)widthPx * heightPx * 4L + (long)heightPx * 16L + 65_536L);
        long nativeWorkspaceBytes = Math.Max(4L * 1024 * 1024, checked((long)widthPx * heightPx * 2L));
        return new ChartImageResourceEstimate(
            widthPx: widthPx,
            heightPx: heightPx,
            surfaceCount: 1,
            pixelCopyCount: 1,
            maxEncodedBytes: maxEncodedBytes,
            nativeWorkspaceBytes: nativeWorkspaceBytes,
            sharedAssetBytes: 1L * 1024 * 1024,
            metadataWorkspaceBytes: 64L * 1024);
    }

    /// <summary>
    /// Computes worker parallelism bounded simultaneously by <see cref="ParallelWorkerBudgetBytes"/>,
    /// <see cref="IResourceBudgetCoordinator.EffectiveCeilingBytes"/>, <see cref="MaxChartExportParallelism"/>,
    /// and <see cref="Environment.ProcessorCount"/>.
    /// </summary>
    public int ComputeParallelism(
        int widthPx,
        int heightPx,
        IResourceBudgetCoordinator coordinator,
        int? maxParallelismOverride = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);

        ChartImageResourceEstimate estimate = CreatePngBatchEstimate(widthPx, heightPx);
        long effectiveBudget = Math.Max(1L, Math.Min(ParallelWorkerBudgetBytes, coordinator.EffectiveCeilingBytes));
        int cpuCap = Math.Min(Math.Max(1, MaxChartExportParallelism), Math.Max(1, Environment.ProcessorCount));
        int budgetCap = (int)Math.Clamp(effectiveBudget / estimate.TotalBytes, 1L, cpuCap);
        return maxParallelismOverride is int requested
            ? Math.Clamp(requested, 1, budgetCap)
            : budgetCap;
    }
}

/// <summary>Pre-bound indicator input for Core batch chart rendering.</summary>
public sealed record ChartBatchIndicatorInput(
    string Id,
    string IndicatorTypeName,
    CoreIndicatorSettings Settings,
    bool IsOverlay,
    string? ColorHexOverride = null,
    IReadOnlyDictionary<string, string>? SeriesColorOverrides = null,
    string? SourceId = null,
    string? SourceSeries = null,
    string? DynamicId = null,
    string? Path = null,
    IReadOnlyList<KeyValuePair<string, string>>? StyleHashParameters = null,
    string? TargetSymbol = null)
{
    public IReadOnlyList<KeyValuePair<string, string>> StyleHashParameters { get; init; } =
        StyleHashParameters ?? Array.Empty<KeyValuePair<string, string>>();

    public bool HasDisallowedVolumeInputOverrides { get; init; }
}

/// <summary>Normalized comparison series member requested for same-axis batch export.</summary>
public sealed record ChartBatchComparisonSeriesItem(string RawSymbol, ChartType ChartType, string? Color = null, bool Visible = true);

/// <summary>Extended chart rendering options in Core domain types.</summary>
public sealed record ChartBatchExtensionOptions(
    AiChartPreset? Preset = null,
    AiChartPrimarySeriesType SeriesType = AiChartPrimarySeriesType.Candlestick,
    bool ExplicitSeriesType = false,
    ChartNormalizationMode Normalization = ChartNormalizationMode.None,
    bool ExplicitNormalization = false,
    int MinBarsToRender = AiChartLayoutOptions.DefaultMinBarsToRender,
    bool ExplicitMinBarsToRender = false,
    AiChartBaselineOptions? Baseline = null,
    bool ExplicitBaseline = false,
    AiChartMinimalOptions? Minimal = null,
    bool ExplicitMinimal = false,
    AiChartYAxisScaleMode? YAxisScaleMode = null,
    decimal? CompactVerticalPaddingPercent = null,
    AiChartBackground? ExplicitBackground = null,
    ChartBackgroundSpec? ExplicitBackgroundSpec = null,
    ChartType? ChartType = null,
    ChartTypeParameterOverrides? TypedParameters = null)
{
    public bool HasNonLegacyExtension
        => ChartType.HasValue
           || Preset.HasValue
           || SeriesType != AiChartPrimarySeriesType.Candlestick
           || Normalization != ChartNormalizationMode.None
           || ExplicitMinBarsToRender
           || (Baseline is not null && Baseline.Mode != AiChartBaselineMode.Off)
           || Minimal is not null
           || YAxisScaleMode.HasValue
           || CompactVerticalPaddingPercent.HasValue
           || ExplicitBackground == AiChartBackground.Transparent
           || ExplicitBackgroundSpec?.IsCustomOpaqueHex == true;
}

/// <summary>Batch chart export specification shared by GUI, MCP, and CLI entry points.</summary>
public sealed record ChartBatchExportRequest
{
    public IReadOnlyList<string>? Symbols { get; init; }
    public Guid? GroupId { get; init; }
    public int Offset { get; init; }
    public int Limit { get; init; } = 50;
    public required IReadOnlyList<TimeFrame> TimeFrames { get; init; }
    public DateOnly? StartDate { get; init; }
    public DateOnly? EndDate { get; init; }
    public bool CompleteBarsOnly { get; init; }
    public int BarCount { get; init; } = 120;
    public int? RequestedBarCount { get; init; }
    public int LookbackBars { get; init; } = 120;
    public bool ExplicitLookback { get; init; }
    public int Width { get; init; } = 1200;
    public int Height { get; init; } = 800;
    public bool IsUserSettings { get; init; } = true;
    public ChartAppearanceThemeRequest ThemeRequest { get; init; } = ChartAppearanceThemeRequest.Current;
    public bool IncludeHeader { get; init; } = true;
    public bool IncludeVolume { get; init; } = true;
    public bool IncludeHistogram { get; init; } = true;
    public bool IncludeSavedDrawings { get; init; }
    public string? SavedDrawingsTargetSymbol { get; init; }
    public bool AllowUnregistered { get; init; }
    public ChartBatchConflictPolicy ConflictPolicy { get; init; } = ChartBatchConflictPolicy.SkipExisting;
    public ChartExportManifestMode ManifestMode { get; init; } = ChartExportManifestMode.Unique;
    public string? ExportSubdir { get; init; }
    public string? FileNameSuffix { get; init; }
    public bool ExportIndicatorsSeparately { get; init; }
    public bool IsCompact { get; init; }
    public bool EnforceBatchLimits { get; init; } = true;
    public int? MaxParallelismOverride { get; init; }
    public AiChartBackground? ExplicitBackground { get; init; }
    public ChartBackgroundSpec? ExplicitBackgroundSpec { get; init; }
    public ChartBatchExtensionOptions? ExtensionOptions { get; init; }
    public int OverlayCount { get; init; }
    public IReadOnlyList<ChartBatchIndicatorInput> Indicators { get; init; } = Array.Empty<ChartBatchIndicatorInput>();
    public IReadOnlyDictionary<TimeFrame, IReadOnlyList<ChartBatchIndicatorInput>>? IndicatorsByTimeFrame { get; init; }
    public IReadOnlyList<ChartBatchComparisonSeriesItem>? ComparisonSeries { get; init; }
    public ChartBatchExportLimits Limits { get; init; } = ChartBatchExportLimits.GuiDefaults;
    public Func<string, string, string, ChartImageSeriesMetadata, string>? TypedRowSerializer { get; init; }
    public IReadOnlyList<AiChartHorizontalLine>? HorizontalLines { get; init; }
    public bool OverlayVolumeMA { get; init; }
}

/// <summary>Structured per-item failure sample included in a batch summary.</summary>
public sealed record ChartBatchFailureSample(
    string Symbol,
    string TimeFrame,
    string Code,
    string Message,
    ChartBatchErrorCode ErrorCode = ChartBatchErrorCode.DataUnavailable);

/// <summary>Incremental batch progress report for GUI/CLI observers.</summary>
public readonly record struct ChartBatchProgress(
    int CompletedUnits,
    int TotalUnits,
    int Succeeded,
    int Skipped,
    int Failed,
    int Cancelled,
    string? CurrentSymbol,
    TimeFrame? CurrentTimeFrame);

/// <summary>Result summary returned after a batch chart export completes or cancels.</summary>
public sealed record ChartBatchExportResult(
    string? ManifestRelativeKey,
    int Requested,
    int Succeeded,
    int Skipped,
    int Failed,
    int Cancelled,
    bool Aborted,
    bool ManifestWritten,
    string Style,
    string? StyleHash,
    string? ResolvedFontFamily,
    int Parallelism,
    IReadOnlyList<ChartBatchFailureSample> Failures,
    bool FailuresTruncated,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string>? TypedImages = null)
{
    public IReadOnlyList<ChartExportExceptionTarget>? ExceptionTargets { get; init; }
}

/// <summary>Resolved symbol identity and registration status.</summary>
public sealed record ChartBatchResolvedSymbol(string Symbol, bool IsRegistered);

/// <summary>Classification outcome for a raw symbol within a single batch snapshot.</summary>
public readonly record struct ChartBatchSymbolClassification(string CanonicalSymbol, bool IsAmbiguous, bool IsSynthetic);

/// <summary>Point-in-time snapshot of known tickers for a single batch execution.</summary>
public interface IChartBatchSymbolSnapshot : IDisposable
{
    ChartBatchSymbolClassification Classify(string rawSymbol);
}

/// <summary>Resolves and validates target symbols for batch chart export.</summary>
public interface IChartBatchSymbolResolver
{
    Task<IChartBatchSymbolSnapshot> GetSnapshotAsync(CancellationToken cancellationToken);
    void ValidateShape(string rawSymbol, string parameterName);
    Task<ChartBatchResolvedSymbol> ResolveAsync(string rawSymbol, string parameterName, bool allowUnregistered, CancellationToken cancellationToken);
    string FormatOffListWarning(IReadOnlyList<string> unregisteredSymbols);
}

/// <summary>Result of loading and slicing a candle window via the 5-stage range pipeline.</summary>
public sealed record ChartBatchCandleWindow(
    List<CandleData> LoadedBars,
    int WindowStart,
    int DrawnCount,
    DateOnly SourceDailyAsOf,
    DateOnly EffectiveEndDate,
    bool DroppedPartialLastBar,
    ChartDerivedFromEvidence? DerivedFrom = null);

/// <summary>Loads candle windows and latest daily dates for batch chart export.</summary>
public interface IChartBatchCandleLoader
{
    Task<DateOnly?> GetLatestDailyDateAsync(string symbol, CancellationToken cancellationToken);

    Task<ChartBatchCandleWindow> LoadInRangeAsync(
        string symbol,
        TimeFrame timeFrame,
        DateOnly? startDate,
        DateOnly? endDate,
        int? barCount,
        int loadCount,
        int effectiveMaxBars,
        bool explicitLookback,
        bool completeBarsOnly,
        CancellationToken cancellationToken,
        DateOnly? knownLatestDailyDate = null);
}

/// <summary>Loads and filters saved chart drawings for a symbol and timeframe window.</summary>
public interface IChartBatchDrawingProvider
{
    Task<IReadOnlyList<AiChartDrawing>> LoadDrawingsAsync(
        string symbol,
        TimeFrame timeFrame,
        IReadOnlyList<DateTime> loadedTimestamps,
        int windowStart,
        int maxDrawings,
        DateOnly? endDate,
        IList<string> warnings,
        CancellationToken cancellationToken);
}

/// <summary>Default Core implementation of <see cref="IChartBatchSymbolResolver"/> using <see cref="IReadOnlyStockAnalyzerGateway"/>.</summary>
public sealed class CoreChartBatchSymbolResolver : IChartBatchSymbolResolver
{
    private readonly IReadOnlyStockAnalyzerGateway _gateway;

    public CoreChartBatchSymbolResolver(IReadOnlyStockAnalyzerGateway gateway)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    }

    public async Task<IChartBatchSymbolSnapshot> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<string> available = await _gateway.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false);
        return new CoreSnapshot(new HashSet<string>(available, StringComparer.OrdinalIgnoreCase));
    }

    public void ValidateShape(string rawSymbol, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(rawSymbol) || !TickerSymbol.IsWellFormed(rawSymbol))
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                $"Invalid ticker symbol '{rawSymbol}'.",
                parameterName);
        }
    }

    public async Task<ChartBatchResolvedSymbol> ResolveAsync(
        string rawSymbol,
        string parameterName,
        bool allowUnregistered,
        CancellationToken cancellationToken)
    {
        ValidateShape(rawSymbol, parameterName);
        string canonical = TickerSymbol.Canonicalize(rawSymbol);
        IReadOnlyList<string> available = await _gateway.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false);
        bool isRegistered = available.Contains(canonical, StringComparer.OrdinalIgnoreCase);
        if (!isRegistered && !allowUnregistered)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.TickerNotFound,
                $"Ticker '{canonical}' is not in the registered universe.",
                parameterName);
        }

        return new ChartBatchResolvedSymbol(canonical, isRegistered);
    }

    public string FormatOffListWarning(IReadOnlyList<string> unregisteredSymbols)
        => $"Including unregistered symbol(s): {string.Join(", ", unregisteredSymbols)}";

    private sealed class CoreSnapshot(HashSet<string> available) : IChartBatchSymbolSnapshot
    {
        public ChartBatchSymbolClassification Classify(string rawSymbol)
        {
            string canonical = TickerSymbol.Canonicalize(rawSymbol);
            bool isSynthetic = !available.Contains(canonical) && SyntheticSymbolParser.TryParse(rawSymbol, out _);
            return new ChartBatchSymbolClassification(canonical, IsAmbiguous: false, IsSynthetic: isSynthetic);
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>Default Core 5-stage range loader backed by <see cref="IReadOnlyStockAnalyzerGateway"/>.</summary>
public sealed class CoreChartBatchCandleLoader : IChartBatchCandleLoader
{
    private const int DaysBeforePeriodStart = 1;
    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly bool _allowQuarantined;

    public CoreChartBatchCandleLoader(IReadOnlyStockAnalyzerGateway gateway, bool allowQuarantined = false)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _allowQuarantined = allowQuarantined;
    }

    private Task EnsureNotQuarantinedAsync(string symbol, CancellationToken cancellationToken)
    {
        if (_allowQuarantined || string.IsNullOrWhiteSpace(symbol) || _gateway is not ReadOnlyStockAnalyzerGateway concreteGateway)
        {
            return Task.CompletedTask;
        }

        return concreteGateway.ThrowIfQuarantinedAsync(symbol, cancellationToken);
    }

    public async Task<DateOnly?> GetLatestDailyDateAsync(string symbol, CancellationToken cancellationToken)
    {
        await EnsureNotQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<CandleData> latest = await _gateway.GetCandlesAsync(symbol, TimeFrame.D1, 1, cancellationToken).ConfigureAwait(false);
        if (latest.Count == 0 && SyntheticSymbolParser.TryParse(symbol, out _))
        {
            SyntheticCandleComputationResult? diagLatest = await _gateway
                .GetSyntheticDiagnosticsAsync(symbol, TimeFrame.D1, count: 0, endDate: null, cancellationToken)
                .ConfigureAwait(false);
            if (diagLatest is { Candles.Count: > 0 } nonEmpty)
            {
                latest = nonEmpty.Candles;
            }
        }

        return latest.Count == 0 ? null : DateOnly.FromDateTime(latest[^1].Timestamp);
    }

    public async Task<ChartBatchCandleWindow> LoadInRangeAsync(
        string symbol,
        TimeFrame timeFrame,
        DateOnly? startDate,
        DateOnly? endDate,
        int? barCount,
        int loadCount,
        int effectiveMaxBars,
        bool explicitLookback,
        bool completeBarsOnly,
        CancellationToken cancellationToken,
        DateOnly? knownLatestDailyDate = null)
    {
        if (startDate.HasValue && barCount.HasValue)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                "'startDate' and 'barCount' are mutually exclusive.",
                "startDate",
                "Provide either 'startDate' or 'barCount', not both.");
        }

        if (startDate.HasValue && endDate.HasValue && startDate.Value > endDate.Value)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                $"'startDate' ({startDate.Value:yyyy-MM-dd}) must be on or before 'endDate' ({endDate.Value:yyyy-MM-dd}).",
                "startDate");
        }

        await EnsureNotQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);

        DateOnly lastStoredDaily;
        DateTime latestDailyTimestamp;
        if (knownLatestDailyDate.HasValue)
        {
            lastStoredDaily = knownLatestDailyDate.Value;
            latestDailyTimestamp = lastStoredDaily.ToDateTime(TimeOnly.MinValue);
        }
        else
        {
            IReadOnlyList<CandleData> latestDaily = await _gateway.GetCandlesAsync(symbol, TimeFrame.D1, 1, cancellationToken).ConfigureAwait(false);
            if (latestDaily.Count == 0 && SyntheticSymbolParser.TryParse(symbol, out _))
            {
                SyntheticCandleComputationResult? diagLatest = await _gateway
                    .GetSyntheticDiagnosticsAsync(symbol, TimeFrame.D1, count: 0, endDate: null, cancellationToken)
                    .ConfigureAwait(false);
                if (diagLatest is { Candles.Count: > 0 } nonEmpty)
                {
                    latestDaily = nonEmpty.Candles;
                }
            }

            if (latestDaily.Count == 0)
            {
                throw await BuildInsufficientAsync(symbol, timeFrame, endDate, "symbol", $"No stored {timeFrame} bars exist for {symbol}.", hasAnyStoredDaily: false, cancellationToken).ConfigureAwait(false);
            }

            latestDailyTimestamp = latestDaily[^1].Timestamp;
            lastStoredDaily = DateOnly.FromDateTime(latestDailyTimestamp);
        }

        DateTime referenceDate = TimeFrameAggregator.ReferenceDate(latestDailyTimestamp, endDate);
        DateOnly effectiveEndDate = endDate ?? lastStoredDaily;

        if (startDate.HasValue && lastStoredDaily < startDate.Value)
        {
            throw await BuildInsufficientAsync(symbol, timeFrame, endDate, "startDate", $"No stored {timeFrame} bars exist on or after {startDate.Value:yyyy-MM-dd} for {symbol}.", hasAnyStoredDaily: true, cancellationToken).ConfigureAwait(false);
        }

        List<CandleData> loaded;
        if (startDate.HasValue)
        {
            CandleRangeLoadResult rangeResult = await _gateway.GetCandlesInRangeAsync(
                symbol,
                timeFrame,
                startDate.Value,
                effectiveEndDate,
                loadCount,
                cancellationToken).ConfigureAwait(false);
            loaded = rangeResult.Bars.ToList();
            if (loaded.Count == 0)
            {
                throw await BuildInsufficientAsync(symbol, timeFrame, endDate ?? effectiveEndDate, "startDate", $"No stored {timeFrame} bars exist between {startDate.Value:yyyy-MM-dd} and {effectiveEndDate:yyyy-MM-dd} for {symbol}.", hasAnyStoredDaily: true, cancellationToken).ConfigureAwait(false);
            }

            DateOnly startPeriod = DateOnly.FromDateTime(TimeFrameAggregator.PeriodStart(startDate.Value.ToDateTime(TimeOnly.MinValue), timeFrame));
            if (rangeResult.HasOlderBarsBeforeLookback && DateOnly.FromDateTime(loaded[0].Timestamp) > startPeriod)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.LimitExceeded,
                    $"Requested date range from {startDate.Value:yyyy-MM-dd} to {effectiveEndDate:yyyy-MM-dd} exceeds lookback limit ({loadCount} bars).",
                    "startDate");
            }
        }
        else
        {
            int fetchCount = completeBarsOnly && TimeFrameAggregator.IsPeriodFrame(timeFrame) && loadCount < int.MaxValue
                ? loadCount + 1
                : loadCount;
            if (endDate is { } asOf)
            {
                loaded = (await _gateway.GetCandlesUpToAsync(symbol, timeFrame, asOf, fetchCount, cancellationToken).ConfigureAwait(false)).ToList();
                if (loaded.Count == 0)
                {
                    throw await BuildInsufficientAsync(symbol, timeFrame, asOf, "endDate", $"No stored {timeFrame} bars exist on or before {asOf:yyyy-MM-dd} for {symbol}.", hasAnyStoredDaily: true, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                bool aggregated = TimeFrameAggregator.IsPeriodFrame(timeFrame);
                int reqCount = aggregated ? fetchCount + 1 : fetchCount;
                loaded = (await _gateway.GetCandlesAsync(symbol, timeFrame, reqCount, cancellationToken).ConfigureAwait(false)).ToList();
                if (loaded.Count > fetchCount)
                {
                    loaded = loaded.Skip(loaded.Count - fetchCount).ToList();
                }

                if (loaded.Count == 0)
                {
                    throw await BuildInsufficientAsync(symbol, timeFrame, endDate: null, "symbol", $"No stored {timeFrame} bars exist for {symbol}.", hasAnyStoredDaily: true, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        bool droppedPartial = false;
        if (completeBarsOnly && TimeFrameAggregator.IsPartialPeriod(loaded[^1].Timestamp, timeFrame, referenceDate))
        {
            loaded.RemoveAt(loaded.Count - 1);
            droppedPartial = true;
            if (loaded.Count == 0)
            {
                throw await BuildInsufficientAsync(symbol, timeFrame, effectiveEndDate, "completeBarsOnly", $"No complete {timeFrame} bars exist in the requested window for {symbol}.", hasAnyStoredDaily: true, cancellationToken).ConfigureAwait(false);
            }
        }

        if (!startDate.HasValue && loaded.Count > loadCount)
        {
            loaded = loaded.GetRange(loaded.Count - loadCount, loadCount);
        }

        int windowStart;
        int drawnCount;
        if (startDate.HasValue)
        {
            DateOnly start = startDate.Value;
            windowStart = -1;
            for (int i = 0; i < loaded.Count; i++)
            {
                DateOnly periodEnd = DateOnly.FromDateTime(TimeFrameAggregator.PeriodEnd(loaded[i].Timestamp, timeFrame));
                if (periodEnd >= start)
                {
                    windowStart = i;
                    break;
                }
            }

            if (windowStart < 0)
            {
                throw await BuildInsufficientAsync(symbol, timeFrame, effectiveEndDate, "startDate", $"No stored {timeFrame} bars overlap the range starting {start:yyyy-MM-dd} for {symbol}.", hasAnyStoredDaily: true, cancellationToken).ConfigureAwait(false);
            }

            drawnCount = loaded.Count - windowStart;
            if (drawnCount <= 0)
            {
                throw await BuildInsufficientAsync(symbol, timeFrame, effectiveEndDate, "startDate", $"No stored {timeFrame} bars exist in the requested range for {symbol}.", hasAnyStoredDaily: true, cancellationToken).ConfigureAwait(false);
            }

            if (drawnCount > effectiveMaxBars)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.LimitExceeded,
                    $"Requested date range contains {drawnCount} {timeFrame} bars, exceeding the limit {effectiveMaxBars}.",
                    "startDate");
            }

            if (explicitLookback && loadCount < drawnCount)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.InvalidArgument,
                    $"'lookbackBars' ({loadCount}) is smaller than the drawn bar count ({drawnCount}).",
                    "lookbackBars");
            }
        }
        else
        {
            int requestedBars = barCount ?? effectiveMaxBars;
            drawnCount = Math.Min(requestedBars, loaded.Count);
            windowStart = loaded.Count - drawnCount;
        }

        ChartDerivedFromEvidence? derivedFrom = null;
        if (SyntheticSymbolParser.TryParse(symbol, out SyntheticSymbolExpression expr))
        {
            SyntheticCandleComputationResult? diag = await _gateway
                .GetSyntheticDiagnosticsAsync(symbol, timeFrame, count: 0, endDate: effectiveEndDate, cancellationToken)
                .ConfigureAwait(false);
            derivedFrom = diag is null ? null : ChartDerivedFromEvidence.Create(expr, diag);
        }

        return new ChartBatchCandleWindow(loaded, windowStart, drawnCount, lastStoredDaily, effectiveEndDate, droppedPartial, derivedFrom);
    }

    private async Task<ChartBatchExportException> BuildInsufficientAsync(
        string symbol,
        TimeFrame timeFrame,
        DateOnly? endDate,
        string param,
        string message,
        bool hasAnyStoredDaily,
        CancellationToken cancellationToken)
    {
        ChartDerivedFromEvidence? derivedFrom = null;
        string? missingReason = null;

        if (SyntheticSymbolParser.TryParse(symbol, out SyntheticSymbolExpression expr))
        {
            SyntheticCandleComputationResult? diag = await _gateway
                .GetSyntheticDiagnosticsAsync(symbol, timeFrame, count: 0, endDate: endDate, cancellationToken)
                .ConfigureAwait(false);
            derivedFrom = ChartDerivedFromEvidence.Create(expr, diag);
            missingReason = ChartMissingReasonCodes.ResolveByPriority(
                diag?.ToMissingReasonCode(),
                hasAnyStoredDaily ? ChartMissingReasonCodes.AsOfNoBars : ChartMissingReasonCodes.ConstituentMissing);
        }
        else if (hasAnyStoredDaily)
        {
            missingReason = ChartMissingReasonCodes.AsOfNoBars;
        }
        else
        {
            SymbolCoverage coverage = await _gateway.GetCoverageAsync(symbol, cancellationToken).ConfigureAwait(false);
            if (coverage.UnreadableTimeFrames.Count > 0)
            {
                missingReason = ChartMissingReasonCodes.ConstituentUnreadable;
            }
            else if (coverage.TimeFrames.Count == 0)
            {
                missingReason = ChartMissingReasonCodes.ConstituentMissing;
            }
        }

        return new ChartBatchExportException(
            ChartBatchErrorCode.InsufficientMarketData,
            message,
            param,
            derivedFrom: derivedFrom,
            missingReason: missingReason);
    }
}
