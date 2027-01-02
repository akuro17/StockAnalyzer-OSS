using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Watchlist;
using CoreCandleData = StockAnalyzer.Core.Models.CoreCandleData;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Shared headless batch PNG chart export engine for GUI, MCP, and CLI entry points.
/// Enforces PNG-only max 1920x1200 bounds, shared working-memory leases via <see cref="IResourceBudgetCoordinator"/>,
/// atomic image and manifest persistence via <see cref="IChartExportWriteGateway"/>, and strict item accounting.
/// </summary>
public sealed class ChartBatchExportService
{
    private const string DateFormat = "yyyy-MM-dd";
    private const string DefaultResolvedFontFamily = "system-default";
    private const string HeaderBrand = "StockAnalyzer";
    private const string BackgroundTransparent = "Transparent";
    private const string CalculatorHint = "Use sa_calculate_indicators for this indicator.";

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly IChartExportWriteGateway _writeGateway;
    private readonly IResourceBudgetCoordinator _resourceBudget;
    private readonly IReadOnlyChartAppearanceSource? _appearanceSource;
    private readonly ITickerGroupResolver? _groupResolver;
    private readonly IChartBatchSymbolResolver _symbols;
    private readonly IChartBatchCandleLoader _loader;
    private readonly IChartBatchDrawingProvider? _drawings;
    private readonly Func<string, string> _sanitize;

    public ChartBatchExportService(
        IReadOnlyStockAnalyzerGateway gateway,
        IChartExportWriteGateway writeGateway,
        IResourceBudgetCoordinator resourceBudget,
        IReadOnlyChartAppearanceSource? appearanceSource = null,
        ITickerGroupResolver? groupResolver = null,
        IChartBatchSymbolResolver? symbolResolver = null,
        IChartBatchCandleLoader? candleLoader = null,
        IChartBatchDrawingProvider? drawingProvider = null,
        Func<string, string>? sanitizeMessage = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _writeGateway = writeGateway ?? throw new ArgumentNullException(nameof(writeGateway));
        _resourceBudget = resourceBudget ?? throw new ArgumentNullException(nameof(resourceBudget));
        _appearanceSource = appearanceSource;
        _groupResolver = groupResolver;
        _symbols = symbolResolver ?? new CoreChartBatchSymbolResolver(gateway);
        _loader = candleLoader ?? new CoreChartBatchCandleLoader(gateway);
        _drawings = drawingProvider;
        _sanitize = sanitizeMessage ?? (static m => m);
    }

    public async Task<ChartBatchExportResult> ExecuteAsync(
        ChartBatchExportRequest request,
        IProgress<ChartBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ChartBatchExportLimits limits = request.Limits ?? ChartBatchExportLimits.GuiDefaults;

        bool overwrite = request.ConflictPolicy == ChartBatchConflictPolicy.Overwrite;
        bool skipUnchanged = request.ConflictPolicy == ChartBatchConflictPolicy.SkipUnchangedMerge;
        ValidateBatchRequest(request, limits, skipUnchanged);

        ChartBatchExtensionOptions ext = request.ExtensionOptions ?? new ChartBatchExtensionOptions(
            ExplicitBackground: request.ExplicitBackground,
            ExplicitBackgroundSpec: request.ExplicitBackgroundSpec);
        if (!ext.ChartType.HasValue && ext.SeriesType == AiChartPrimarySeriesType.Candlestick)
        {
            if (ext.Normalization != ChartNormalizationMode.None && request.ComparisonSeries is not { Count: > 0 })
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.InvalidArgument,
                    "'normalize' is only supported for CloseLine and CloseArea series types (not Candlestick).",
                    "normalize");
            }

            if (ext.Baseline is { Mode: not AiChartBaselineMode.Off })
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.InvalidArgument,
                    "'baseline' is only supported for CloseLine and CloseArea series types (not Candlestick).",
                    "baseline");
            }
        }
        int? effectiveRequestedBarCount = request.StartDate.HasValue
            ? null
            : (request.RequestedBarCount ?? request.BarCount);

        var indicatorsByTimeFrame = BuildValidatedIndicatorsByTimeFrame(request);
        ValidateOverlayVolumeMARequest(request, ext, indicatorsByTimeFrame);
        IReadOnlyList<ChartBatchIndicatorInput> firstTfIndicators = indicatorsByTimeFrame[request.TimeFrames[0]];
        int oscCountForPrecheck = request.ExportIndicatorsSeparately
            ? 0
            : AiChartVolumeLinePolicy.CountPhysicalOscillators(firstTfIndicators, request.OverlayCount, request.OverlayVolumeMA);

        AiChartLayoutOptions? precheckLayoutOptions = BuildLayoutOptions(
            ext, request.IsUserSettings, request.IsCompact, snapshot: null, limits, effectiveRequestedBarCount, request.IncludeHeader);
        if (effectiveRequestedBarCount.HasValue && ext.SeriesType != AiChartPrimarySeriesType.None)
        {
            ValidateLayoutSize(request.Width, request.Height, effectiveRequestedBarCount.Value, request.IncludeVolume, oscCountForPrecheck, headerHeightPx: 0, precheckLayoutOptions);
        }

        (bool isComparisonMode, ChartNormalizationMode comparisonNorm) = ResolveAndValidateComparisonMode(request, ext, skipUnchanged);
        ValidateHorizontalLinesRequest(request, ext, limits);

        List<string> rawSymbols = isComparisonMode
            ? new List<string> { request.ComparisonSeries![0].RawSymbol }
            : await ResolveTargetSymbolsAsync(request, limits, cancellationToken).ConfigureAwait(false);

        string styleName = request.IsUserSettings ? ChartRenderProfile.UserSettingsStyleName : AiChartImageStyle.Name;
        string? resolvedFontFamily = request.IsUserSettings
            ? (string.IsNullOrWhiteSpace(limits.ChartImageFontFamily) ? DefaultResolvedFontFamily : limits.ChartImageFontFamily.Trim())
            : null;
        int parallelism = limits.ComputeParallelism(request.Width, request.Height, _resourceBudget, request.MaxParallelismOverride);

        if (rawSymbols.Count == 0)
        {
            return new ChartBatchExportResult(
                ManifestRelativeKey: null, Requested: 0, Succeeded: 0, Skipped: 0, Failed: 0, Cancelled: 0,
                Aborted: false, ManifestWritten: false, Style: styleName, StyleHash: null,
                ResolvedFontFamily: resolvedFontFamily, Parallelism: parallelism,
                Failures: Array.Empty<ChartBatchFailureSample>(), FailuresTruncated: false, Warnings: Array.Empty<string>());
        }

        // 2. Acquire single batch-scoped ticker snapshot, classify and deduplicate canonical symbols.
        using IChartBatchSymbolSnapshot batchSnapshot = await _symbols.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        rawSymbols = ValidateAndDeduplicateSymbols(request, isComparisonMode, rawSymbols, batchSnapshot);

        (bool includeMainChart, int requestedCount) = EnforceBatchLimitsAndComputeCount(
            request, limits, ext, rawSymbols.Count, indicatorsByTimeFrame);
        var workItems = BuildWorkItems(rawSymbols, request.TimeFrames);
        PlannedSlot[][] slots = BuildSlotPlan(workItems, request, ext, indicatorsByTimeFrame, requestedCount,
            includeMainChart, comparisonNorm, batchSnapshot);

        // 3. Load appearance snapshot ONCE before spawning workers.
        var warnings = new List<string>();
        (ChartAppearanceSnapshot? appearanceSnapshot, ChartBackgroundSpec effectiveBackgroundSpec, AiChartBackground effectiveBackground) =
            await LoadAppearanceAndPrecheckAsync(
                request, ext, effectiveRequestedBarCount, oscCountForPrecheck, limits, warnings, cancellationToken).ConfigureAwait(false);

        Dictionary<string, ChartExportManifestEntry>? existingManifestEntries = skipUnchanged
            ? await LoadExistingManifestEntriesAsync(request, cancellationToken).ConfigureAwait(false)
            : null;

        // 4. Build deterministic work queue and Phase-A resource estimate, then execute worker pool.
        BatchWorkerAggregate aggregate = await RunWorkerPoolAsync(
            workItems, slots, requestedCount, request, ext, isComparisonMode, comparisonNorm,
            effectiveBackground, effectiveBackgroundSpec, effectiveRequestedBarCount, includeMainChart,
            indicatorsByTimeFrame, appearanceSnapshot, limits, existingManifestEntries,
            styleName, parallelism, warnings, progress, cancellationToken).ConfigureAwait(false);

        return await FinalizeBatchManifestAsync(
            request, aggregate, requestedCount, styleName, resolvedFontFamily, parallelism, warnings,
            overwrite, skipUnchanged, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateBatchRequest(
        ChartBatchExportRequest request,
        ChartBatchExportLimits limits,
        bool skipUnchanged)
    {
        int effectiveMaxW = Math.Min(limits.MaxWidth, ChartBatchExportLimits.HardMaxWidth);
        int effectiveMaxH = Math.Min(limits.MaxHeight, ChartBatchExportLimits.HardMaxHeight);
        if (request.Width <= 0 || request.Height <= 0 || request.Width > effectiveMaxW || request.Height > effectiveMaxH)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.LimitExceeded,
                $"Batch PNG dimensions ({request.Width}x{request.Height}) must be within 1..{effectiveMaxW} x 1..{effectiveMaxH}.",
                request.Width <= 0 || request.Width > effectiveMaxW ? "width" : "height");
        }

        long singleImageBytes = (long)request.Width * request.Height * 4L;
        if (singleImageBytes > ChartBatchExportLimits.MaxSingleImageBufferBytes)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.LimitExceeded,
                $"Single image buffer ({singleImageBytes.ToString(CultureInfo.InvariantCulture)} bytes) exceeds the 64 MiB limit.",
                "width");
        }

        if (request.TimeFrames is null || request.TimeFrames.Count == 0)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                "At least one timeFrame is required.",
                "timeFrames");
        }

        if (skipUnchanged && request.ManifestMode == ChartExportManifestMode.Unique)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                "'skipUnchanged' requires 'manifestMode' 'Merge' or 'CliSingle'.",
                "manifestMode");
        }

        if (request.StartDate.HasValue && request.RequestedBarCount.HasValue)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                "'startDate' and 'barCount' are mutually exclusive.",
                "startDate");
        }

        if (request.StartDate.HasValue && request.EndDate.HasValue && request.StartDate.Value > request.EndDate.Value)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                "'startDate' must be on or before 'endDate'.",
                "startDate");
        }

        if (request.ExportSubdir is not null && !ChartExportPathValidator.TryValidateSubdir(request.ExportSubdir, out _, out string? subdirError))
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, subdirError ?? "Invalid exportSubdir.", "exportSubdir");
        }

        if (request.FileNameSuffix is not null)
        {
            try
            {
                _ = ChartExportPathValidator.SanitizeFileNameSuffix(request.FileNameSuffix);
            }
            catch (ArgumentException ex)
            {
                throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, ex.Message, "fileNameSuffix");
            }
        }
    }

    private static Dictionary<TimeFrame, IReadOnlyList<ChartBatchIndicatorInput>> BuildValidatedIndicatorsByTimeFrame(ChartBatchExportRequest request)
    {
        var indicatorsByTimeFrame = new Dictionary<TimeFrame, IReadOnlyList<ChartBatchIndicatorInput>>(request.TimeFrames.Count);
        for (int t = 0; t < request.TimeFrames.Count; t++)
        {
            TimeFrame tf = request.TimeFrames[t];
            IReadOnlyList<ChartBatchIndicatorInput> tfIndicators =
                request.IndicatorsByTimeFrame is not null && request.IndicatorsByTimeFrame.TryGetValue(tf, out var list)
                    ? list
                    : request.Indicators;
            for (int i = 0; i < tfIndicators.Count; i++)
            {
                CheckDrawable(tfIndicators[i]);
            }

            indicatorsByTimeFrame[tf] = tfIndicators;
        }

        return indicatorsByTimeFrame;
    }

    private static (bool IsComparisonMode, ChartNormalizationMode ComparisonNorm) ResolveAndValidateComparisonMode(
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        bool skipUnchanged)
    {
        bool isComparisonMode = request.ComparisonSeries is { Count: > 0 };
        if (request.SavedDrawingsTargetSymbol is not null && (!isComparisonMode || !request.IncludeSavedDrawings))
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, "savedDrawingsTargetSymbol requires comparison mode and includeSavedDrawings:true.", "savedDrawingsTargetSymbol");
        if (!isComparisonMode)
        {
            return (false, ChartNormalizationMode.None);
        }

        if (!request.IsUserSettings)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, "Comparison series mode requires style 'UserSettings'.", "style");
        }

        if (request.ExportIndicatorsSeparately)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, "'exportIndicatorsSeparately' cannot be true with comparison mode.", "exportIndicatorsSeparately");
        }

        if (skipUnchanged)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, "'skipUnchanged' cannot be true with comparison mode.", "skipUnchanged");
        }

        if (request.IncludeSavedDrawings && request.SavedDrawingsTargetSymbol is null)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, "'includeSavedDrawings' is not supported with comparison mode.", "includeSavedDrawings");
        }

        if (ext.ChartType.HasValue)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, "Top-level 'chartType' cannot be combined with comparison mode.", "chartType");
        }

        if (ext.ExplicitSeriesType)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, "Top-level 'seriesType' cannot be combined with comparison mode.", "seriesType");
        }

        ChartNormalizationMode comparisonNorm = ext.ExplicitNormalization
            ? (ext.Normalization == ChartNormalizationMode.None
                ? throw new ChartBatchExportException(
                    ChartBatchErrorCode.InvalidArgument,
                    "Same-axis comparison requires 'normalize' 'Index100' or 'PercentChange'.",
                    "normalize")
                : ext.Normalization)
            : ChartNormalizationMode.Index100;

        return (true, comparisonNorm);
    }

    private List<string> ValidateAndDeduplicateSymbols(
        ChartBatchExportRequest request,
        bool isComparisonMode,
        List<string> rawSymbols,
        IChartBatchSymbolSnapshot batchSnapshot)
    {
        var dedupedSymbols = new List<string>(rawSymbols.Count);
        var seenSymbols = new HashSet<string>(StringComparer.Ordinal);
        if (isComparisonMode)
        {
            for (int c = 0; c < request.ComparisonSeries!.Count; c++)
            {
                ChartBatchComparisonSeriesItem rawItem = request.ComparisonSeries[c];
                _symbols.ValidateShape(rawItem.RawSymbol, $"comparisonSeries[{c}].symbol");
                if (ChartTypeRenderContract.AxisKind(rawItem.ChartType) != ChartRenderAxisKind.Time
                    || rawItem.ChartType is not (ChartType.Candlestick or ChartType.OHLCBar or ChartType.HeikinAshi
                        or ChartType.Line or ChartType.Area or ChartType.Dot or ChartType.Invisible))
                {
                    throw new ChartBatchExportException(
                        ChartBatchErrorCode.IncompatibleAxisKind,
                        $"Comparison chartType '{rawItem.ChartType}' uses an incompatible axis kind for same-axis comparison.",
                        $"comparisonSeries[{c}].chartType");
                }
            }

            var seenCanon = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int c = 0; c < request.ComparisonSeries.Count; c++)
            {
                ChartBatchSymbolClassification classified = batchSnapshot.Classify(request.ComparisonSeries[c].RawSymbol);
                if (seenCanon.TryGetValue(classified.CanonicalSymbol, out int firstIndex))
                {
                    throw new ChartBatchExportException(
                        ChartBatchErrorCode.InvalidArgument,
                        $"Duplicate canonical symbol '{classified.CanonicalSymbol}' at 'comparisonSeries[{c}].symbol' (already present at index {firstIndex}).",
                        $"comparisonSeries[{c}].symbol");
                }

                seenCanon[classified.CanonicalSymbol] = c;
                if (c == 0)
                {
                    dedupedSymbols.Add(classified.CanonicalSymbol);
                }
            }
        }
        else if (request.Symbols is not null)
        {
            for (int i = 0; i < rawSymbols.Count; i++)
            {
                _symbols.ValidateShape(rawSymbols[i], $"symbols[{i}]");
                ChartBatchSymbolClassification classified = batchSnapshot.Classify(rawSymbols[i]);
                if (seenSymbols.Add(classified.CanonicalSymbol))
                {
                    dedupedSymbols.Add(classified.CanonicalSymbol);
                }
            }
        }
        else
        {
            for (int i = 0; i < rawSymbols.Count; i++)
            {
                if (seenSymbols.Add(rawSymbols[i]))
                {
                    dedupedSymbols.Add(rawSymbols[i]);
                }
            }
        }

        return dedupedSymbols;
    }

    private static (bool IncludeMainChart, int RequestedCount) EnforceBatchLimitsAndComputeCount(
        ChartBatchExportRequest request,
        ChartBatchExportLimits limits,
        ChartBatchExtensionOptions ext,
        int symbolCount,
        IReadOnlyDictionary<TimeFrame, IReadOnlyList<ChartBatchIndicatorInput>> indicatorsByTimeFrame)
    {
        int firstTfIndicatorsCount = indicatorsByTimeFrame[request.TimeFrames[0]].Count;
        bool includeMainChart = !request.ExportIndicatorsSeparately || ext.SeriesType != AiChartPrimarySeriesType.None;
        int imagesPerSymbolTimeFrame = request.ExportIndicatorsSeparately
            ? (ext.SeriesType == AiChartPrimarySeriesType.None ? firstTfIndicatorsCount : 1 + firstTfIndicatorsCount)
            : 1;
        long legacyCount = (long)symbolCount * request.TimeFrames.Count * imagesPerSymbolTimeFrame;
        long imageCountLong = 0;
        try
        {
            foreach (TimeFrame tf in request.TimeFrames)
            {
                long perUnit = request.ExportIndicatorsSeparately ? (includeMainChart ? 1L : 0L) + indicatorsByTimeFrame[tf].Count : 1L;
                imageCountLong = checked(imageCountLong + checked(symbolCount * perUnit));
            }
        }
        catch (OverflowException)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.LimitExceeded, "Expanded image count exceeds the supported range.", "timeFrames");
        }
        // Keep all previously enforced bounds; also reject an actual expansion greater than those bounds.
        long admissionCount = Math.Max(legacyCount, imageCountLong);

        if (request.EnforceBatchLimits)
        {
            int maxSymbols = request.IsCompact
                ? Math.Max(limits.MaxChartExportSymbols, limits.MaxCompactChartExportImages)
                : limits.MaxChartExportSymbols;
            if (symbolCount > maxSymbols)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.LimitExceeded,
                    $"Symbol count ({symbolCount}) exceeds limit ({maxSymbols}).",
                    request.GroupId is not null ? "limit" : "symbols");
            }

            int maxImages = request.IsCompact ? limits.MaxCompactChartExportImages : limits.MaxChartExportImages;
            if (admissionCount > maxImages)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.LimitExceeded,
                    $"Requested image count ({admissionCount.ToString(CultureInfo.InvariantCulture)}) exceeds limit ({maxImages}).",
                    "timeFrames");
            }

            long totalPixels;
            try
            {
                totalPixels = checked(admissionCount * request.Width * request.Height);
            }
            catch (OverflowException)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.LimitExceeded,
                    $"Total batch pixels exceeds the {limits.MaxBatchTotalPixels.ToString(CultureInfo.InvariantCulture)} pixel limit.",
                    "width");
            }

            if (totalPixels > limits.MaxBatchTotalPixels)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.LimitExceeded,
                    $"Total batch pixels ({totalPixels.ToString(CultureInfo.InvariantCulture)}) exceeds the {limits.MaxBatchTotalPixels.ToString(CultureInfo.InvariantCulture)} pixel limit.",
                    "width");
            }
        }

        int requestedCount;
        try
        {
            requestedCount = checked((int)imageCountLong);
        }
        catch (OverflowException)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.LimitExceeded,
                "Requested image count exceeds the maximum supported batch size.",
                "timeFrames");
        }

        return (includeMainChart, requestedCount);
    }

    private async Task<(ChartAppearanceSnapshot? Snapshot, ChartBackgroundSpec BackgroundSpec, AiChartBackground Background)> LoadAppearanceAndPrecheckAsync(
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        int? effectiveRequestedBarCount,
        int oscCountForPrecheck,
        ChartBatchExportLimits limits,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        ChartAppearanceSnapshot? appearanceSnapshot = null;
        if (request.IsUserSettings)
        {
            if (_appearanceSource is null)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.DataUnavailable,
                    "User chart appearance settings source is not available.",
                    hint: $"Use style '{AiChartImageStyle.Name}'.");
            }

            try
            {
                appearanceSnapshot = ext.ChartType is { } chartType
                    ? await _appearanceSource.LoadTypedSnapshotAsync(chartType, request.ThemeRequest, cancellationToken).ConfigureAwait(false)
                    : await _appearanceSource.LoadSnapshotAsync(request.ThemeRequest, cancellationToken).ConfigureAwait(false);
            }
            catch (DataUnavailableException)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.DataUnavailable,
                    "User chart appearance settings could not be read.",
                    hint: $"Check user chart appearance settings files, or use style '{AiChartImageStyle.Name}'.");
            }

            AddUniqueWarnings(warnings, appearanceSnapshot.Warnings, _sanitize);

            ChartBackgroundSpec probeBackgroundSpec = ResolveEffectiveBackgroundSpec(true, ext.ExplicitBackgroundSpec, appearanceSnapshot);
            using var probeProfile = ChartRenderProfile.CreateUserSettings(
                appearanceSnapshot,
                limits.ChartImageFontFamily,
                request.IncludeHeader,
                probeBackgroundSpec);

            if (probeProfile.HeaderHeightPx > 0 && effectiveRequestedBarCount.HasValue && ext.SeriesType != AiChartPrimarySeriesType.None)
            {
                AiChartLayoutOptions? probeLayout = BuildLayoutOptions(
                    ext, isUserSettings: true, request.IsCompact, appearanceSnapshot, limits, effectiveRequestedBarCount, request.IncludeHeader);
                ValidateLayoutSize(request.Width, request.Height, effectiveRequestedBarCount.Value, request.IncludeVolume, oscCountForPrecheck, probeProfile.HeaderHeightPx, probeLayout);
            }
        }

        ChartBackgroundSpec effectiveBackgroundSpec = ResolveEffectiveBackgroundSpec(
            request.IsUserSettings, ext.ExplicitBackgroundSpec, appearanceSnapshot);
        return (appearanceSnapshot, effectiveBackgroundSpec, effectiveBackgroundSpec.ToAiChartBackground());
    }

    private async Task<Dictionary<string, ChartExportManifestEntry>?> LoadExistingManifestEntriesAsync(
        ChartBatchExportRequest request,
        CancellationToken cancellationToken)
    {
        ChartExportManifestSnapshot manifestSnapshot = await _writeGateway
            .ReadManifestSnapshotAsync(request.ExportSubdir, manifestFileName: null, cancellationToken)
            .ConfigureAwait(false);

        if (manifestSnapshot.Status is ChartExportManifestReadStatus.Corrupt or ChartExportManifestReadStatus.SizeLimitExceeded)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.DataUnavailable,
                _sanitize(manifestSnapshot.ErrorMessage ?? "Existing manifest is corrupt or exceeds the size limit."),
                hint: "Repair the existing manifest or run with overwrite.");
        }

        if (manifestSnapshot.Status != ChartExportManifestReadStatus.Found || manifestSnapshot.Document is null)
        {
            return null;
        }

        var entries = new Dictionary<string, ChartExportManifestEntry>(StringComparer.Ordinal);
        for (int i = 0; i < manifestSnapshot.Document.Entries.Count; i++)
        {
            ChartExportManifestEntry entry = manifestSnapshot.Document.Entries[i];
            entries[entry.RelativeKey] = entry;
        }

        return entries;
    }

    private static List<(int UnitIndex, string RawSymbol, TimeFrame TimeFrame)> BuildWorkItems(
        IReadOnlyList<string> rawSymbols,
        IReadOnlyList<TimeFrame> timeFrames)
    {
        int unitCount;
        try
        {
            unitCount = checked(rawSymbols.Count * timeFrames.Count);
        }
        catch (OverflowException)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.LimitExceeded,
                "Requested symbol and timeFrame combinations exceed the maximum supported batch size.",
                "timeFrames");
        }

        var workItems = new List<(int UnitIndex, string RawSymbol, TimeFrame TimeFrame)>(unitCount);
        int unitIdx = 0;
        for (int s = 0; s < rawSymbols.Count; s++)
        {
            for (int t = 0; t < timeFrames.Count; t++)
            {
                workItems.Add((unitIdx++, rawSymbols[s], timeFrames[t]));
            }
        }

        return workItems;
    }

    private sealed record BatchWorkerAggregate(
        List<ChartExportManifestEntry>?[] EntriesByUnit,
        List<string>?[]? TypedRowsByUnit,
        List<ChartBatchFailureSample> Failures,
        int TotalFailures,
        int Succeeded,
        int Skipped,
        int Failed,
        int CancelledCount,
        IReadOnlyList<ChartExportExceptionTarget> Exceptions,
        bool IsAborted,
        string? AbortReason);

    private async Task<BatchWorkerAggregate> RunWorkerPoolAsync(
        List<(int UnitIndex, string RawSymbol, TimeFrame TimeFrame)> workItems,
        PlannedSlot[][] slots,
        int requestedCount,
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        bool isComparisonMode,
        ChartNormalizationMode comparisonNorm,
        AiChartBackground effectiveBackground,
        ChartBackgroundSpec effectiveBackgroundSpec,
        int? effectiveRequestedBarCount,
        bool includeMainChart,
        Dictionary<TimeFrame, IReadOnlyList<ChartBatchIndicatorInput>> indicatorsByTimeFrame,
        ChartAppearanceSnapshot? appearanceSnapshot,
        ChartBatchExportLimits limits,
        IReadOnlyDictionary<string, ChartExportManifestEntry>? existingManifestEntries,
        string styleName,
        int parallelism,
        List<string> warnings,
        IProgress<ChartBatchProgress>? progress,
        CancellationToken cancellationToken)
    {
        int unitCount = workItems.Count;
        ChartImageResourceEstimate batchEstimate = ChartBatchExportLimits.CreatePngBatchEstimate(request.Width, request.Height);
        var entriesByUnit = new List<ChartExportManifestEntry>?[unitCount];
        var typedRowsByUnit = ext.ChartType.HasValue ? new List<string>?[unitCount] : null;
        TypedReplyBudget? typedReplyBudget = ext.ChartType.HasValue && limits.TypedReplyBudgetCeilingBytes is { } ceiling
            ? new TypedReplyBudget(ceiling)
            : null;
        var warningsLock = new object();
        var failuresLock = new object();
        var failures = new List<ChartBatchFailureSample>();
        int totalFailures = 0;
        int succeeded = 0;
        int skipped = 0;
        int failed = 0;
        int completedUnits = 0;
        string? abortReason = null;
        using var batchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Cancellation callbacks execute LIFO. Record the external cause before propagation to workers.
        using var cancellationRegistration = cancellationToken.Register(() =>
            Interlocked.CompareExchange(ref abortReason, "Batch export was cancelled.", null));

        var queue = new ConcurrentQueue<(int UnitIndex, string RawSymbol, TimeFrame TimeFrame)>(workItems);
        int workerCount = Math.Min(parallelism, workItems.Count);

        Task[] workers = new Task[workerCount];
        for (int w = 0; w < workerCount; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                ChartRenderProfile? workerProfile = null;
                try
                {
                    workerProfile = request.IsUserSettings
                        ? ChartRenderProfile.CreateUserSettings(
                            appearanceSnapshot!,
                            limits.ChartImageFontFamily,
                            request.IncludeHeader,
                            effectiveBackgroundSpec)
                        : ChartRenderProfile.CreateAiRecognitionV1(effectiveBackground);

                    while (!batchCts.IsCancellationRequested && queue.TryDequeue(out var item))
                    {
                        var partialOutcomes = new List<WorkItemOutcome>();
                        int activeTarget = -1;
                        void PreservePartial()
                        {
                            if (partialOutcomes.Count > 0)
                                RecordUnitOutcomes(partialOutcomes, item.UnitIndex, item.RawSymbol, item.TimeFrame);
                        }
                        void FailOutstanding(string code, string message, ChartBatchErrorCode error,
                            ChartDerivedFromEvidence? derived = null, string? missingReason = null)
                        {
                            if (partialOutcomes.Count == 0)
                                RecordUnitException(item.UnitIndex, item.RawSymbol, item.TimeFrame, code, message, error, derived, missingReason);
                            else
                            {
                                PreservePartial();
                                RecordOutstandingFailures(item.UnitIndex, item.RawSymbol, item.TimeFrame, code, message,
                                    error, derived, missingReason, null);
                            }
                        }
                        try
                        {
                            List<WorkItemOutcome> outcomes = isComparisonMode
                                ? await ProcessComparisonTimeFrameAsync(
                                    item.TimeFrame, request, ext, comparisonNorm, effectiveBackground,
                                    effectiveBackgroundSpec, effectiveRequestedBarCount,
                                    indicatorsByTimeFrame[item.TimeFrame], appearanceSnapshot!,
                                    workerProfile!, batchEstimate, limits, styleName, batchCts.Token).ConfigureAwait(false)
                                : await ProcessSymbolTimeFrameAsync(
                                    item.RawSymbol, item.TimeFrame, request, ext, effectiveBackground,
                                    effectiveBackgroundSpec, effectiveRequestedBarCount, includeMainChart,
                                    indicatorsByTimeFrame[item.TimeFrame], appearanceSnapshot, workerProfile!,
                                    batchEstimate, limits, existingManifestEntries, styleName,
                                    typedReplyBudget, partialOutcomes, value => activeTarget = value, batchCts.Token).ConfigureAwait(false);

                            RecordUnitOutcomes(outcomes, item.UnitIndex, item.RawSymbol, item.TimeFrame);
                        }
                        catch (OperationCanceledException)
                        {
                            PreservePartial();
                            Interlocked.CompareExchange(ref abortReason, cancellationToken.IsCancellationRequested
                                ? "Batch export was cancelled." : "Batch export was aborted.", null);
                            batchCts.Cancel();
                            break;
                        }
                        catch (OhlcQuarantinedSymbolException ex)
                        {
                            FailOutstanding(OhlcQuarantinedSymbolException.ReasonCode, _sanitize(ex.Message), ChartBatchErrorCode.DataUnavailable);
                        }
                        catch (AiChartRenderException ex)
                        {
                            FailOutstanding(ex.ErrorCode, _sanitize(ex.Message), MapRenderErrorCode(ex.ErrorCode));
                        }
                        catch (ChartBatchExportException ex)
                        {
                            FailOutstanding(ex.ExternalCode ?? ex.ErrorCode.ToString(), _sanitize(ex.Message), ex.ErrorCode,
                                ex.DerivedFrom, ex.MissingReason);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                        {
                            string safeMessage = _sanitize(ex.Message);
                            Interlocked.CompareExchange(ref abortReason, cancellationToken.IsCancellationRequested
                                ? "Batch export was cancelled." : safeMessage, null);
                            PreservePartial();
                            // Only a specific attempted target has evidence of this fatal failure. A
                            // shared read cannot establish failure for each yet-unattempted variant.
                            int ordinal = activeTarget >= 0 ? activeTarget : slots[item.UnitIndex].Length == 1 ? 0 : -1;
                            if (ordinal >= 0)
                                RecordOutstandingFailures(item.UnitIndex, item.RawSymbol, item.TimeFrame,
                                    nameof(ChartBatchErrorCode.DataUnavailable), safeMessage, ChartBatchErrorCode.DataUnavailable,
                                    null, null, ordinal);
                            batchCts.Cancel();
                            break;
                        }
                        finally
                        {
                            int doneUnits = Interlocked.Increment(ref completedUnits);
                            ReportProgressSnapshot(progress, doneUnits, unitCount, requestedCount, item.RawSymbol, item.TimeFrame);
                        }
                    }
                }
                finally
                {
                    workerProfile?.Dispose();
                }

                void RecordUnitException(
                    int uIdx, string sym, TimeFrame tf, string reasonCode, string safeMessage,
                    ChartBatchErrorCode errCode, ChartDerivedFromEvidence? derivedFrom, string? missingReason)
                    => RecordOutstandingFailures(uIdx, sym, tf, reasonCode, safeMessage, errCode, derivedFrom, missingReason, null);

                void RecordOutstandingFailures(int uIdx, string sym, TimeFrame tf, string reasonCode, string safeMessage,
                    ChartBatchErrorCode errCode, ChartDerivedFromEvidence? derivedFrom, string? missingReason, int? onlyOrdinal)
                {
                    var candidates = BuildUnitFailureEntries(sym, tf, request, ext, indicatorsByTimeFrame[tf],
                        styleName, reasonCode, derivedFrom, missingReason);
                    var retained = entriesByUnit[uIdx] ??= new List<ChartExportManifestEntry>(candidates.Count);
                    for (int f = 0; f < candidates.Count; f++)
                    {
                        PlannedSlot slot = slots[uIdx][f];
                        if (slot.Terminal.HasValue || (onlyOrdinal is int ordinal && f != ordinal)) continue;
                        slot.Terminal = ChartExportWriteStatus.Failed;
                        slot.ReasonCode = reasonCode;
                        retained.Add(candidates[f] with { RelativeKey = slot.Key, Symbol = slot.Symbol });
                        Interlocked.Increment(ref failed);
                        RecordFailure(failures, failuresLock, ref totalFailures,
                            new ChartBatchFailureSample(sym, tf.ToString(), reasonCode, safeMessage, errCode));
                    }
                }

                void RecordUnitOutcomes(IReadOnlyList<WorkItemOutcome> outcomes, int uIdx, string sym, TimeFrame tf)
                {
                    var unitEntries = new List<ChartExportManifestEntry>(outcomes.Count);
                    List<string>? typedRows = typedRowsByUnit is null ? null : new List<string>();
                    for (int o = 0; o < outcomes.Count; o++)
                    {
                        WorkItemOutcome outcome = outcomes[o];
                        PlannedSlot? slot = Array.Find(slots[uIdx], s => string.Equals(s.Key, outcome.ManifestEntry.RelativeKey, StringComparison.Ordinal));
                        if (slot is null || slot.Terminal.HasValue)
                            throw new ArithmeticException("An output is absent from its plan or was finalized more than once.");
                        slot.Terminal = outcome.Status;
                        slot.ReasonCode = outcome.Status == ChartExportWriteStatus.Failed
                            ? outcome.Failure?.Code ?? outcome.ManifestEntry.Reason ?? nameof(ChartBatchErrorCode.InternalError) : null;
                        unitEntries.Add(outcome.ManifestEntry);
                        if (outcome.TypedRow is { } typedRow) typedRows!.Add(typedRow);

                        if (outcome.Warnings.Count > 0)
                        {
                            lock (warningsLock)
                            {
                                AddUniqueWarnings(warnings, outcome.Warnings, _sanitize);
                            }
                        }

                        if (outcome.Status == ChartExportWriteStatus.Succeeded)
                        {
                            Interlocked.Increment(ref succeeded);
                        }
                        else if (outcome.Status == ChartExportWriteStatus.Skipped)
                        {
                            Interlocked.Increment(ref skipped);
                        }
                        else
                        {
                            Interlocked.Increment(ref failed);
                            RecordFailure(
                                failures, failuresLock, ref totalFailures,
                                outcome.Failure ?? new ChartBatchFailureSample(
                                    sym, tf.ToString(), nameof(ChartBatchErrorCode.InternalError), "Export failed.", ChartBatchErrorCode.InternalError));
                        }
                    }

                    entriesByUnit[uIdx] = unitEntries;
                    if (typedRowsByUnit is not null) typedRowsByUnit[uIdx] = typedRows;
                }

                void ReportProgressSnapshot(IProgress<ChartBatchProgress>? reporter, int doneUnits, int totalU, int totalRequested, string sym, TimeFrame tf)
                {
                    if (reporter is null) return;
                    int s = Volatile.Read(ref succeeded);
                    int sk = Volatile.Read(ref skipped);
                    int f = Volatile.Read(ref failed);
                    int c = Math.Max(0, totalRequested - s - sk - f);
                    reporter.Report(new ChartBatchProgress(doneUnits, totalU, s, sk, f, c, sym, tf));
                }
            }, CancellationToken.None);
        }

        await Task.WhenAll(workers).ConfigureAwait(false);

        var exceptions = new List<ChartExportExceptionTarget>();
        int cancelledCount = 0;
        long successfulSlots = 0, skippedSlots = 0, failedSlots = 0;
        foreach (var unit in workItems)
        {
            var unitSlots = slots[unit.UnitIndex];
            for (int ordinal = 0; ordinal < unitSlots.Length; ordinal++)
            {
                PlannedSlot slot = unitSlots[ordinal];
                switch (slot.Terminal)
                {
                    case ChartExportWriteStatus.Succeeded: successfulSlots++; continue;
                    case ChartExportWriteStatus.Skipped: skippedSlots++; continue;
                    case ChartExportWriteStatus.Failed: failedSlots++; break;
                    case null: cancelledCount = checked(cancelledCount + 1); break;
                    default: throw new ChartBatchExportException(ChartBatchErrorCode.InternalError, "Invalid output status.");
                }
                exceptions.Add(new(slot.Key, slot.Symbol, unit.TimeFrame.ToString(), slot.Indicator, ordinal, unit.UnitIndex,
                    slot.Terminal.HasValue ? FileChartExportWriteGateway.StatusFailed : ChartExportExceptionTarget.Unprocessed, slot.ReasonCode));
            }
        }
        bool isAborted = abortReason is not null || cancellationToken.IsCancellationRequested;
        if (successfulSlots != succeeded || skippedSlots != skipped || failedSlots != failed ||
            checked(successfulSlots + skippedSlots + failedSlots + cancelledCount) != requestedCount || (cancelledCount > 0 && !isAborted))
            throw new ChartBatchExportException(ChartBatchErrorCode.InternalError, "Batch output accounting did not reconcile.");
        progress?.Report(new ChartBatchProgress(
            completedUnits, unitCount, succeeded, skipped, failed, cancelledCount, CurrentSymbol: null, CurrentTimeFrame: null));

        return new BatchWorkerAggregate(
            entriesByUnit, typedRowsByUnit, failures, totalFailures,
            succeeded, skipped, failed, cancelledCount, exceptions.AsReadOnly(), isAborted, abortReason);
    }

    private async Task<ChartBatchExportResult> FinalizeBatchManifestAsync(
        ChartBatchExportRequest request,
        BatchWorkerAggregate aggregate,
        int requestedCount,
        string styleName,
        string? resolvedFontFamily,
        int parallelism,
        List<string> warnings,
        bool overwrite,
        bool skipUnchanged,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? typedImages = aggregate.TypedRowsByUnit?.OfType<List<string>>().SelectMany(rows => rows).ToArray();
        var manifestEntries = new List<ChartExportManifestEntry>(requestedCount);
        string? batchStyleHash = null;
        for (int i = 0; i < aggregate.EntriesByUnit.Length; i++)
        {
            if (aggregate.EntriesByUnit[i] is not { } unitEntries) continue;
            for (int j = 0; j < unitEntries.Count; j++)
            {
                ChartExportManifestEntry entry = unitEntries[j];
                manifestEntries.Add(entry);
                if (batchStyleHash is null && !string.IsNullOrEmpty(entry.StyleHash))
                {
                    batchStyleHash = entry.StyleHash;
                }
            }
        }

        ChartExportManifestMode effectiveManifestMode = request.ManifestMode == ChartExportManifestMode.CliSingle && skipUnchanged
            ? ChartExportManifestMode.Merge
            : request.ManifestMode;
        bool rebuildOnCorrupt = !skipUnchanged && overwrite;

        if (aggregate.IsAborted)
        {
            return await WriteAbortedManifestResultAsync(
                request, aggregate, manifestEntries, requestedCount, styleName, batchStyleHash,
                resolvedFontFamily, parallelism, warnings, typedImages, effectiveManifestMode,
                rebuildOnCorrupt, aggregate.AbortReason ?? "Batch export was aborted.").ConfigureAwait(false);
        }

        var manifestRequest = new ChartExportManifestWriteRequest
        {
            Subdir = request.ExportSubdir,
            Mode = effectiveManifestMode,
            Entries = manifestEntries,
            LastRunExceptions = aggregate.Exceptions,
            Aborted = false,
            AbortReason = null,
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            RebuildOnCorrupt = rebuildOnCorrupt,
        };

        ChartExportManifestWriteResult manifestResult;
        try
        {
            manifestResult = await _writeGateway.WriteManifestAsync(manifestRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return await WriteAbortedManifestResultAsync(
                request, aggregate, manifestEntries, requestedCount, styleName, batchStyleHash,
                resolvedFontFamily, parallelism, warnings, typedImages, effectiveManifestMode,
                rebuildOnCorrupt, "Batch export was cancelled while writing the manifest.").ConfigureAwait(false);
        }
        catch (ChartExportManifestCorruptException ex)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.DataUnavailable,
                _sanitize(ex.Message),
                hint: "Use manifestMode 'Unique' or repair the existing manifest file.") { BatchEvidence = BuildResult(null) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.DataUnavailable, _sanitize(ex.Message)) { BatchEvidence = BuildResult(null) };
        }

        if (manifestResult.CorruptManifestRebuilt && !string.IsNullOrWhiteSpace(manifestResult.WarningCode))
        {
            AddUniqueWarnings(warnings, new[] { manifestResult.WarningCode }, _sanitize);
        }

        return BuildResult(manifestResult);

        ChartBatchExportResult BuildResult(ChartExportManifestWriteResult? committed) => new(
            ManifestRelativeKey: committed is { ManifestWritten: true } ? committed.RelativeKey : null,
            Requested: requestedCount,
            Succeeded: aggregate.Succeeded,
            Skipped: aggregate.Skipped,
            Failed: aggregate.Failed,
            Cancelled: aggregate.CancelledCount,
            Aborted: committed is null,
            ManifestWritten: committed?.ManifestWritten ?? false,
            Style: styleName,
            StyleHash: batchStyleHash,
            ResolvedFontFamily: resolvedFontFamily,
            Parallelism: parallelism,
            Failures: aggregate.Failures,
            FailuresTruncated: aggregate.TotalFailures > ChartBatchExportLimits.MaxFailureSamples,
            Warnings: warnings,
            TypedImages: typedImages) { ExceptionTargets = aggregate.Exceptions };
    }

    private async Task<ChartBatchExportResult> WriteAbortedManifestResultAsync(
        ChartBatchExportRequest request,
        BatchWorkerAggregate aggregate,
        List<ChartExportManifestEntry> manifestEntries,
        int requestedCount,
        string styleName,
        string? batchStyleHash,
        string? resolvedFontFamily,
        int parallelism,
        List<string> warnings,
        IReadOnlyList<string>? typedImages,
        ChartExportManifestMode effectiveManifestMode,
        bool rebuildOnCorrupt,
        string abortReason)
    {
        var abortedRequest = new ChartExportManifestWriteRequest
        {
            Subdir = request.ExportSubdir,
            Mode = effectiveManifestMode,
            Entries = manifestEntries,
            LastRunExceptions = aggregate.Exceptions,
            Aborted = true,
            AbortReason = abortReason,
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            RebuildOnCorrupt = rebuildOnCorrupt,
        };

        ChartExportManifestWriteResult abortedResult = await _writeGateway
            .TryWriteAbortedManifestAsync(abortedRequest, tempFilesToCleanup: null, ct: CancellationToken.None)
            .ConfigureAwait(false);

        return new ChartBatchExportResult(
            ManifestRelativeKey: abortedResult.ManifestWritten ? abortedResult.RelativeKey : null,
            Requested: requestedCount,
            Succeeded: aggregate.Succeeded,
            Skipped: aggregate.Skipped,
            Failed: aggregate.Failed,
            Cancelled: aggregate.CancelledCount,
            Aborted: true,
            ManifestWritten: abortedResult.ManifestWritten,
            Style: styleName,
            StyleHash: batchStyleHash,
            ResolvedFontFamily: resolvedFontFamily,
            Parallelism: parallelism,
            Failures: aggregate.Failures,
            FailuresTruncated: aggregate.TotalFailures > ChartBatchExportLimits.MaxFailureSamples,
            Warnings: warnings,
            TypedImages: typedImages) { ExceptionTargets = aggregate.Exceptions };
    }

    private async Task<List<string>> ResolveTargetSymbolsAsync(
        ChartBatchExportRequest request,
        ChartBatchExportLimits limits,
        CancellationToken cancellationToken)
    {
        if (request.Symbols is not null)
        {
            return new List<string>(request.Symbols);
        }

        if (request.GroupId is not { } groupId)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                "Provide either 'symbols', 'groupId', or 'comparisonSeries'.",
                "symbols");
        }

        if (_groupResolver is null)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.DataUnavailable,
                "Ticker group resolver is unavailable.",
                "groupId");
        }

        GroupMembers members;
        try
        {
            int maxEval = request.EnforceBatchLimits ? limits.MaxChartExportGroupMembers : int.MaxValue;
            members = await _groupResolver.ResolveSavedAsync(groupId, maxEval, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidSavedTickerGroupException ex)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, ex.Message, "groupId");
        }
        catch (GroupNotFoundException ex)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.GroupNotFound, ex.Message, "groupId");
        }
        catch (FilterEvaluationLimitException ex)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.LimitExceeded, ex.Message, "groupId");
        }
        catch (InvalidOperationException ex)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.LimitExceeded, ex.Message, "groupId");
        }

        var sorted = members.Symbols.OrderBy(s => s, StringComparer.Ordinal).ToList();
        if (request.Offset >= sorted.Count)
        {
            return new List<string>();
        }

        int count = Math.Min(Math.Max(0, request.Limit), sorted.Count - request.Offset);
        return sorted.GetRange(request.Offset, count);
    }

    private async Task<List<WorkItemOutcome>> ProcessComparisonTimeFrameAsync(
        TimeFrame timeFrame,
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        ChartNormalizationMode normalization,
        AiChartBackground effectiveBackground,
        ChartBackgroundSpec effectiveBackgroundSpec,
        int? effectiveRequestedBarCount,
        IReadOnlyList<ChartBatchIndicatorInput> indicators,
        ChartAppearanceSnapshot appearanceSnapshot,
        ChartRenderProfile workerProfile,
        ChartImageResourceEstimate batchEstimate,
        ChartBatchExportLimits limits,
        string styleName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        bool isSettingsMissing = appearanceSnapshot.Warnings.Contains(FileReadOnlyChartAppearanceSource.WarningChartSettingsMissing);
        IReadOnlyList<ChartBatchComparisonSeriesItem> rawItems = request.ComparisonSeries!;
        var resolvedItems = new List<ComparisonResolvedItem>(rawItems.Count);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < rawItems.Count; i++)
        {
            ChartBatchComparisonSeriesItem raw = rawItems[i];
            string symbolPath = $"comparisonSeries[{i}].symbol";
            _symbols.ValidateShape(raw.RawSymbol, symbolPath);
            ChartBatchResolvedSymbol resolved = await _symbols.ResolveAsync(raw.RawSymbol, symbolPath, request.AllowUnregistered, cancellationToken).ConfigureAwait(false);
            if (seen.TryGetValue(resolved.Symbol, out int firstIndex))
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.InvalidArgument,
                    $"Duplicate canonical symbol '{resolved.Symbol}' at '{symbolPath}' (already present at index {firstIndex}).",
                    symbolPath);
            }

            seen[resolved.Symbol] = i;
            ResolvedChartRenderSpec chartSpec = ChartTypeRenderContract.Resolve(raw.ChartType, null, appearanceSnapshot.ChartSettings, isSettingsMissing);
            resolvedItems.Add(new ComparisonResolvedItem(raw.RawSymbol, resolved.Symbol, raw.ChartType, chartSpec, resolved.IsRegistered, raw.Color, raw.Visible));
        }

        string primarySymbol = resolvedItems[0].CanonicalSymbol;
        var baseWarnings = new List<string>();
        var notes = new List<string>();
        var offListSymbols = resolvedItems.Where(item => !item.IsRegistered).Select(item => item.CanonicalSymbol).ToArray();
        if (offListSymbols.Length > 0)
        {
            baseWarnings.Add(_symbols.FormatOffListWarning(offListSymbols));
        }

        var rawMemberBars = new ImmutableArray<ComparisonObservation>[resolvedItems.Count];
        var currencies = new string[resolvedItems.Count];
        int loadCount = request.LookbackBars;
        int effectiveMaxBars = limits.EffectiveMaxChartImageBars;
        for (int i = 0; i < resolvedItems.Count; i++)
        {
            ComparisonResolvedItem item = resolvedItems[i];
            IReadOnlyList<CandleData> bars = await LoadComparisonMemberCandlesAsync(
                item.CanonicalSymbol,
                timeFrame,
                request.EndDate,
                loadCount,
                request.CompleteBarsOnly,
                cancellationToken).ConfigureAwait(false);

            var obsBuilder = ImmutableArray.CreateBuilder<ComparisonObservation>(bars.Count);
            for (int b = 0; b < bars.Count; b++)
            {
                obsBuilder.Add(new ComparisonObservation(DateOnly.FromDateTime(bars[b].Timestamp), bars[b]));
            }

            rawMemberBars[i] = obsBuilder.MoveToImmutable();

            TickerMetadata? tm = null;
            try
            {
                tm = await _gateway.GetStoredTickerMetadataAsync(item.CanonicalSymbol, cancellationToken).ConfigureAwait(false);
            }
            catch (DataUnavailableException)
            {
                // Native currency display degrades safely when ticker metadata is temporarily unreadable.
            }

            currencies[i] = tm?.Currency?.Trim() ?? string.Empty;
        }

        DateOnly? effectiveWindowStart = request.StartDate;
        DateOnly? effectiveWindowEnd = request.EndDate;
        if (!effectiveWindowStart.HasValue && effectiveRequestedBarCount is { } count)
        {
            ImmutableArray<ComparisonObservation> primaryObs = rawMemberBars[0];
            if (primaryObs.Length > 0)
            {
                int skip = Math.Max(0, primaryObs.Length - count);
                effectiveWindowStart = primaryObs[skip].SessionDate;
            }
            else
            {
                var unionDates = new SortedSet<DateOnly>();
                for (int i = 0; i < rawMemberBars.Length; i++)
                {
                    for (int j = 0; j < rawMemberBars[i].Length; j++)
                    {
                        unionDates.Add(rawMemberBars[i][j].SessionDate);
                    }
                }

                if (unionDates.Count > 0)
                {
                    int skip = Math.Max(0, unionDates.Count - count);
                    effectiveWindowStart = unionDates.Skip(skip).First();
                }
            }
        }

        if (!request.StartDate.HasValue && effectiveWindowStart.HasValue)
        {
            var unionWindow = new SortedSet<DateOnly>();
            for (int i = 0; i < rawMemberBars.Length; i++)
            {
                for (int j = 0; j < rawMemberBars[i].Length; j++)
                {
                    DateOnly d = rawMemberBars[i][j].SessionDate;
                    if (d >= effectiveWindowStart.Value && (!effectiveWindowEnd.HasValue || d <= effectiveWindowEnd.Value))
                    {
                        unionWindow.Add(d);
                    }
                }
            }

            if (unionWindow.Count > effectiveMaxBars)
            {
                effectiveWindowStart = unionWindow.Skip(unionWindow.Count - effectiveMaxBars).First();
            }
        }

        var sources = ImmutableArray.CreateBuilder<ComparisonRenderSource>(resolvedItems.Count);
        for (int i = 0; i < resolvedItems.Count; i++)
        {
            sources.Add(new ComparisonRenderSource(
                resolvedItems[i].CanonicalSymbol,
                resolvedItems[i].ChartSpec,
                currencies[i],
                rawMemberBars[i], resolvedItems[i].Color, resolvedItems[i].Visible));
        }

        using PreparedNormalizedComparison comparison = ComparisonRenderContract.Prepare(
            sources.MoveToImmutable(),
            effectiveWindowStart,
            effectiveWindowEnd,
            _resourceBudget,
            normalization,
            cancellationToken);

        string comparisonStyleKey = ComparisonMemberProjection.WithDrawingTarget(BuildComparisonSeriesStyleKey(resolvedItems, normalization), request.SavedDrawingsTargetSymbol);
        string hash8 = ContentHash.OfText(comparisonStyleKey)[..8];
        string fileName = ChartExportPathValidator.BuildComparisonChartPngFileName(
            primarySymbol,
            hash8,
            timeFrame.ToString(),
            request.EndDate,
            request.FileNameSuffix);

        if (comparison.ErrorCode is { } errCode)
        {
            throw new ChartBatchExportException(
                MapComparisonErrorCode(errCode),
                "Comparison preparation did not produce drawable observations.",
                externalCode: errCode);
        }

        ComparisonDrawingAxis? drawingAxis = null;
        if (request.SavedDrawingsTargetSymbol is { } savedTarget)
        {
            int targetIndex;
            try { targetIndex = ComparisonMemberProjection.MemberIndex(comparison, savedTarget); }
            catch (ArgumentException ex) { throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, ex.Message, "savedDrawingsTargetSymbol"); }
            drawingAxis = new ComparisonDrawingAxis(comparison, targetIndex);
        }
        // An invalid explicit member is not a successful skip, even when the destination already exists.
        foreach (var indicatorInput in indicators)
        {
            if (indicatorInput.TargetSymbol is null) continue;
            try { _ = ComparisonMemberProjection.MemberIndex(comparison,indicatorInput.TargetSymbol); }
            catch (ArgumentException ex) { throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument,ex.Message,indicatorInput.Path+".targetSymbol"); }
        }

        if (request.ConflictPolicy != ChartBatchConflictPolicy.Overwrite)
        {
            if (_writeGateway.TryPrecheckExistingImage(request.ExportSubdir, fileName, out string existingKey))
            {
                return new List<WorkItemOutcome>
                {
                    new WorkItemOutcome(
                        ChartExportWriteStatus.Skipped,
                        new ChartExportManifestEntry
                        {
                            RelativeKey = existingKey,
                            Symbol = primarySymbol,
                            Status = FileChartExportWriteGateway.StatusSkipped,
                            Reason = FileChartExportWriteGateway.FileAlreadyExistsReason,
                            Timeframe = timeFrame.ToString(),
                            Style = styleName,
                            IndicatorId = null,
                            BytesWritten = 0,
                            UpdatedAtUtc = DateTimeOffset.UtcNow,
                        },
                        StyleHash: null,
                        Failure: null,
                        Warnings: baseWarnings),
                };
            }
        }

        ChartBatchExtensionOptions effectiveExt = ext with { Normalization = normalization };
        AiChartLayoutOptions? layoutOptions = BuildLayoutOptions(
            effectiveExt,
            isUserSettings: true,
            request.IsCompact,
            appearanceSnapshot,
            limits,
            effectiveRequestedBarCount,
            request.IncludeHeader);

        int oscCount = Math.Max(0, indicators.Count - request.OverlayCount);
        ValidateLayoutSize(request.Width, request.Height, comparison.Dates.Count, request.IncludeVolume, oscCount, workerProfile.HeaderHeightPx, layoutOptions);

        (List<AiChartOverlay> overlays, List<AiChartOscillator> oscillators, List<DrawnIndicatorSpec> drawnSpecs) =
            await CalculateComparisonIndicatorsAsync(
                comparison,
                indicators,
                request.OverlayCount,
                isUserSettings: true,
                request.IncludeHistogram,
                timeFrame,
                request.EndDate,
                notes,
                baseWarnings,
                cancellationToken).ConfigureAwait(false);

        IReadOnlyList<AiChartDrawing>? comparisonDrawings = null;
        if (drawingAxis is not null)
        {
            if (_drawings is null) throw new ChartBatchExportException(ChartBatchErrorCode.DataUnavailable, "Saved drawings are unavailable for this comparison.");
            comparisonDrawings = await _drawings.LoadDrawingsAsync(drawingAxis.Symbol, timeFrame, drawingAxis, 0,
                limits.MaxImageSavedDrawings, request.EndDate, baseWarnings, cancellationToken).ConfigureAwait(false);
        }

        CandleData[]? unionVolumeBars = null;
        if (request.IncludeVolume)
        {
            NormalizedComparisonSeries primarySeries = comparison.Series[0];
            unionVolumeBars = new CandleData[comparison.Dates.Count];
            for (int d = 0; d < comparison.Dates.Count; d++)
            {
                DateOnly dt = comparison.Dates[d];
                unionVolumeBars[d] = primarySeries.At(dt) ?? new CandleData(dt.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), 0m, 0m, 0m, 0m, 0L);
            }
        }

        string firstBarDateStr = comparison.Dates[0].ToString(DateFormat, CultureInfo.InvariantCulture);
        string lastBarDateStr = comparison.Dates[^1].ToString(DateFormat, CultureInfo.InvariantCulture);
        string? indicatorSummary = drawnSpecs.Count > 0 ? string.Join(", ", drawnSpecs.Select(spec => spec.Id)) : null;

        AiChartHeaderMetadata? headerMetadata = null;
        if (request.IncludeHeader)
        {
            TickerMetadata? tickerMetadata = null;
            try
            {
                tickerMetadata = await _gateway.GetStoredTickerMetadataAsync(primarySymbol, cancellationToken).ConfigureAwait(false);
            }
            catch (DataUnavailableException)
            {
                // Header metadata is optional.
            }

            headerMetadata = new AiChartHeaderMetadata(
                Symbol: string.Join(" vs ", resolvedItems.Select(item => item.CanonicalSymbol)),
                ShortName: tickerMetadata?.ShortName,
                LongName: tickerMetadata?.LongName,
                Timeframe: timeFrame.ToString(),
                IndicatorSummary: indicatorSummary,
                Brand: HeaderBrand,
                DataAsOf: lastBarDateStr);
        }

        bool transparent = effectiveBackground == AiChartBackground.Transparent || workerProfile.Palette.IsTransparentBackground;
        ChartImageEncodingService.ValidateSelection(ImageExportFormat.Png, quality: null, transparent);

        AiChartImageResult image;
        try
        {
            image = AiChartImageRenderer.RenderComparison(
                comparison,
                workerProfile,
                request.Width,
                request.Height,
                _resourceBudget,
                effectiveBackground,
                request.IncludeVolume,
                overlays,
                oscillators,
                Array.Empty<AiChartMarker>(),
                drawings: comparisonDrawings,
                headerMetadata,
                layoutOptions,
                unionVolumeBars,
                cancellationToken,
                encoder: surface =>
                {
                    using SKImage skImage = surface.Snapshot()
                        ?? throw new InvalidOperationException("SkiaSharp could not snapshot the rendered comparison image surface.");
                    ChartEncodedImage encoded = ChartImageEncodingService.EncodeValidated(
                        skImage,
                        ImageExportFormat.Png,
                        quality: null,
                        transparent,
                        batchEstimate.MaxEncodedBytes,
                        cancellationToken);
                    return encoded.Bytes.ToArray();
                });
        }
        catch (AiChartRenderException ex)
        {
            throw new ChartBatchExportException(MapRenderErrorCode(ex.ErrorCode), _sanitize(ex.Message), externalCode: ex.ErrorCode, innerException: ex);
        }
        catch (ArgumentException ex) when (ex is not ArgumentNullException)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, _sanitize(ex.Message), externalCode: "INVALID_ARGUMENT", innerException: ex);
        }
        catch (NotSupportedException ex)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, _sanitize(ex.Message), externalCode: "INVALID_ARGUMENT", innerException: ex);
        }

        AddUniqueWarnings(baseWarnings, image.Warnings, _sanitize);

        string styleHash = ComputeStyleHash(
            appearanceSnapshot,
            workerProfile.Palette,
            request.IncludeHeader,
            request.IncludeVolume,
            request.IncludeHistogram,
            includeSavedDrawings: drawingAxis is not null,
            request.Width,
            request.Height,
            comparison.Dates.Count,
            drawnSpecs,
            image.Legend,
            request.StartDate,
            request.EndDate,
            request.CompleteBarsOnly,
            layoutOptions,
            effectiveBackground,
            standaloneIndicatorId: null,
            styleName: styleName,
            lookbackBars: request.LookbackBars,
            defaultLookbackBars: limits.MaxCandlesPerRequest,
            effectiveBackgroundSpec: effectiveBackgroundSpec,
            typedSeries: null,
            comparisonSeriesKey: comparisonStyleKey);

        var metadata = new ChartImageMetadata
        {
            Symbol = primarySymbol,
            CompanyName = headerMetadata?.Symbol ?? primarySymbol,
            Timeframe = timeFrame.ToString(),
            StartDate = comparison.Dates[0].ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            EndDate = comparison.Dates[^1].ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            IndicatorsSummary = indicatorSummary ?? string.Empty,
            GeneratedAt = DateTime.UtcNow,
            Style = styleName,
            StyleHash = styleHash,
            DataAsOf = lastBarDateStr,
        };

        ChartExportImageWriteResult writeResult = await _writeGateway.WriteImageAsync(
            new ChartExportImageWriteRequest
            {
                FileName = fileName,
                Subdir = request.ExportSubdir,
                PngBytes = image.Png,
                Metadata = metadata,
                Overwrite = request.ConflictPolicy == ChartBatchConflictPolicy.Overwrite,
            },
            cancellationToken).ConfigureAwait(false);

        string statusString = MapWriteStatusString(writeResult.Status);
        bool writeSucceeded = writeResult.Status == ChartExportWriteStatus.Succeeded;
        var entry = new ChartExportManifestEntry
        {
            RelativeKey = writeResult.RelativeKey,
            Symbol = primarySymbol,
            Status = statusString,
            Reason = writeResult.Reason,
            Timeframe = timeFrame.ToString(),
            Style = styleName,
            StyleHash = styleHash,
            DataAsOf = lastBarDateStr,
            BytesWritten = writeResult.BytesWritten,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            FirstBarDate = firstBarDateStr,
            LastBarDate = lastBarDateStr,
            BarCountDrawn = comparison.Dates.Count,
            RequestedBarCount = effectiveRequestedBarCount,
            NormalizationMode = normalization.ToString(),
            BaseDate = comparison.Series[0].Basis is { } basis ? basis.SessionDate.ToString(DateFormat, CultureInfo.InvariantCulture) : null,
            BaseClose = comparison.Series[0].Basis?.Close,
            IndicatorId = null,
            Warnings = baseWarnings.Count > 0 ? baseWarnings.ToArray() : null,
            PriceAdjustment = writeSucceeded ? ChartPriceAdjustmentEvidence.Unknown : null,
            RenderConditions = writeSucceeded
                ? new ChartRenderConditionsEvidence(
                    Background: ChartRenderConditionsEvidence.FormatBackgroundToken(effectiveBackgroundSpec, workerProfile.Palette),
                    SeriesType: resolvedItems[0].ChartType.ToString(),
                    Preset: effectiveExt.Preset?.ToString(),
                    Normalize: normalization.ToString(),
                    ThemeMode: appearanceSnapshot.EffectiveThemeMode.ToString())
                : null,
        };

        ChartBatchFailureSample? failureSample = writeResult.Status == ChartExportWriteStatus.Failed
            ? new ChartBatchFailureSample(
                primarySymbol,
                timeFrame.ToString(),
                nameof(ChartBatchErrorCode.DataUnavailable),
                _sanitize(writeResult.Reason ?? "Failed to write chart image."),
                ChartBatchErrorCode.DataUnavailable)
            : null;

        return new List<WorkItemOutcome>
        {
            new WorkItemOutcome(writeResult.Status, entry, styleHash, failureSample, baseWarnings),
        };
    }

    private async Task<List<WorkItemOutcome>> ProcessSymbolTimeFrameAsync(
        string rawSymbol,
        TimeFrame timeFrame,
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        AiChartBackground effectiveBackground,
        ChartBackgroundSpec effectiveBackgroundSpec,
        int? effectiveRequestedBarCount,
        bool includeMainChart,
        IReadOnlyList<ChartBatchIndicatorInput> indicatorRequests,
        ChartAppearanceSnapshot? appearanceSnapshot,
        ChartRenderProfile workerProfile,
        ChartImageResourceEstimate batchEstimate,
        ChartBatchExportLimits limits,
        IReadOnlyDictionary<string, ChartExportManifestEntry>? existingManifestEntries,
        string styleName,
        TypedReplyBudget? typedReplyBudget,
        List<WorkItemOutcome> partialOutcomes,
        Action<int> setActiveTarget,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var baseWarnings = new List<string>();
        ChartBatchResolvedSymbol resolved = await _symbols.ResolveAsync(rawSymbol, "symbols", request.AllowUnregistered, cancellationToken).ConfigureAwait(false);
        string symbol = resolved.Symbol;
        if (!resolved.IsRegistered)
        {
            baseWarnings.Add(_symbols.FormatOffListWarning(new[] { symbol }));
        }

        List<PlannedOutputTarget> targets = BuildPlannedTargets(symbol, timeFrame, request, ext, indicatorRequests, includeMainChart);

        bool overwrite = request.ConflictPolicy == ChartBatchConflictPolicy.Overwrite;
        bool skipUnchanged = request.ConflictPolicy == ChartBatchConflictPolicy.SkipUnchangedMerge;

        (Dictionary<int, WorkItemOutcome> preSkippedOutcomes, bool anyNeedRender, DateOnly? latestDailyDate, string? latestDailyStr) =
            await TryPrecheckTargetsAsync(
                symbol, timeFrame, request, ext, targets, effectiveRequestedBarCount,
                effectiveBackground, appearanceSnapshot, workerProfile, limits,
                existingManifestEntries, styleName, baseWarnings, overwrite, skipUnchanged, partialOutcomes, setActiveTarget, cancellationToken).ConfigureAwait(false);
        setActiveTarget(-1);

        if (!anyNeedRender)
        {
            var allSkipped = new List<WorkItemOutcome>(targets.Count);
            for (int t = 0; t < targets.Count; t++)
            {
                allSkipped.Add(preSkippedOutcomes[t]);
            }

            return allSkipped;
        }

        int effectiveMaxBars = limits.EffectiveMaxChartImageBars;
        int loadCount = ext.ChartType.HasValue || request.StartDate.HasValue || indicatorRequests.Count > 0 || request.IncludeSavedDrawings
            ? request.LookbackBars
            : (effectiveRequestedBarCount ?? request.BarCount);

        ChartBatchCandleWindow window = await _loader.LoadInRangeAsync(
            symbol, timeFrame, request.StartDate, request.EndDate, effectiveRequestedBarCount,
            loadCount, effectiveMaxBars, request.ExplicitLookback, request.CompleteBarsOnly,
            cancellationToken, knownLatestDailyDate: latestDailyDate).ConfigureAwait(false);

        List<CandleData> loaded = window.LoadedBars;
        int windowStart = window.WindowStart;
        int drawn = window.DrawnCount;
        List<CandleData> drawnCandles = loaded.GetRange(windowStart, drawn);

        (Dictionary<int, AiChartOverlay> allOverlays,
         Dictionary<int, AiChartOscillator> allOscillators,
         Dictionary<int, AiChartOscillator> allVolumeLines,
         Dictionary<int, DrawnIndicatorSpec> allIndicatorSpecs) = await CalculateSymbolIndicatorsAsync(
            loaded, windowStart, drawn, timeFrame, request, indicatorRequests, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<AiChartDrawing> savedDrawings = Array.Empty<AiChartDrawing>();
        if (request.IncludeSavedDrawings && includeMainChart && _drawings is not null)
        {
            savedDrawings = await _drawings.LoadDrawingsAsync(
                symbol, timeFrame, loaded.Select(c => c.Timestamp).ToList(), windowStart,
                limits.MaxImageSavedDrawings, request.EndDate, baseWarnings, cancellationToken).ConfigureAwait(false);
        }

        TickerMetadata? tickerMetadata = await TryLoadHeaderMetadataAsync(symbol, request, cancellationToken).ConfigureAwait(false);

        var outcomes = new List<WorkItemOutcome>(targets.Count);
        for (int t = 0; t < targets.Count; t++)
        {
            setActiveTarget(t);
            WorkItemOutcome outcome = preSkippedOutcomes.TryGetValue(t, out WorkItemOutcome? skippedOutcome)
                ? skippedOutcome
                : await ExportSingleTargetAsync(
                    symbol, timeFrame, request, ext, targets[t], window, drawnCandles,
                    effectiveBackground, effectiveRequestedBarCount, appearanceSnapshot, workerProfile,
                    batchEstimate, limits, existingManifestEntries, styleName, typedReplyBudget,
                    tickerMetadata, allOverlays, allOscillators, allVolumeLines, allIndicatorSpecs, savedDrawings,
                    baseWarnings, overwrite, skipUnchanged, latestDailyStr, cancellationToken).ConfigureAwait(false);

            outcomes.Add(outcome);
            if (skippedOutcome is null) partialOutcomes.Add(outcome);
        }

        return outcomes;
    }

    private async Task<(Dictionary<int, WorkItemOutcome> PreSkipped, bool AnyNeedRender, DateOnly? LatestDailyDate, string? LatestDailyStr)> TryPrecheckTargetsAsync(
        string symbol,
        TimeFrame timeFrame,
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        List<PlannedOutputTarget> targets,
        int? effectiveRequestedBarCount,
        AiChartBackground effectiveBackground,
        ChartAppearanceSnapshot? appearanceSnapshot,
        ChartRenderProfile workerProfile,
        ChartBatchExportLimits limits,
        IReadOnlyDictionary<string, ChartExportManifestEntry>? existingManifestEntries,
        string styleName,
        List<string> baseWarnings,
        bool overwrite,
        bool skipUnchanged,
        List<WorkItemOutcome> partialOutcomes,
        Action<int> setActiveTarget,
        CancellationToken cancellationToken)
    {
        DateOnly? latestDailyDate = null;
        string? latestDailyStr = null;
        if (skipUnchanged)
        {
            latestDailyDate = await _loader.GetLatestDailyDateAsync(symbol, cancellationToken).ConfigureAwait(false);
            if (latestDailyDate.HasValue)
            {
                latestDailyStr = latestDailyDate.Value.ToString(DateFormat, CultureInfo.InvariantCulture);
            }
        }

        var preSkippedOutcomes = new Dictionary<int, WorkItemOutcome>();
        bool anyNeedRender = false;
        for (int t = 0; t < targets.Count; t++)
        {
            PlannedOutputTarget target = targets[t];
            setActiveTarget(t);
            if (!overwrite && !skipUnchanged)
            {
                if (_writeGateway.TryPrecheckExistingImage(request.ExportSubdir, target.FileName, out string existingKey))
                {
                    preSkippedOutcomes[t] = new WorkItemOutcome(
                        ChartExportWriteStatus.Skipped,
                        new ChartExportManifestEntry
                        {
                            RelativeKey = existingKey,
                            Symbol = symbol,
                            Status = FileChartExportWriteGateway.StatusSkipped,
                            Reason = FileChartExportWriteGateway.FileAlreadyExistsReason,
                            Timeframe = timeFrame.ToString(),
                            Style = styleName,
                            IndicatorId = target.StandaloneIndicatorId,
                            BytesWritten = 0,
                            UpdatedAtUtc = DateTimeOffset.UtcNow,
                        },
                        StyleHash: null,
                        Failure: null,
                        Warnings: new List<string>(baseWarnings));
                    partialOutcomes.Add(preSkippedOutcomes[t]);
                    continue;
                }
            }
            else if (skipUnchanged && existingManifestEntries is not null && latestDailyStr is not null)
            {
                ChartExportImageVerificationResult verification = await _writeGateway
                    .VerifyExistingImageAsync(request.ExportSubdir, target.FileName, cancellationToken)
                    .ConfigureAwait(false);

                if (verification.IsValidNonEmptyFile
                    && existingManifestEntries.TryGetValue(verification.RelativeKey, out ChartExportManifestEntry? prev)
                    && string.Equals(prev.Status, FileChartExportWriteGateway.StatusSucceeded, StringComparison.Ordinal)
                    && string.Equals(prev.Style, styleName, StringComparison.Ordinal)
                    && string.Equals(prev.SourceDailyAsOf, latestDailyStr, StringComparison.Ordinal)
                    && prev.RequestedBarCount == effectiveRequestedBarCount)
                {
                    bool canShortCircuitStyleHash = false;
                    IReadOnlyList<AiChartHorizontalLine>? precheckHorizontalLines = target.SeriesTypeOverride == AiChartPrimarySeriesType.None
                        ? null
                        : request.HorizontalLines;
                    string? precheckHorizontalLinesKey = ChartStyleHashBuilder.FormatHorizontalLinesForHash(precheckHorizontalLines);
                    if (!ext.ChartType.HasValue && !string.IsNullOrEmpty(prev.StyleHash)
                        && target.IndicatorIndices.Count == 0
                        && !request.OverlayVolumeMA
                        && !target.IncludeSavedDrawings)
                    {
                        AiChartLayoutOptions? targetLayout = BuildLayoutOptions(
                            ext, request.IsUserSettings, request.IsCompact, appearanceSnapshot, limits,
                            effectiveRequestedBarCount, request.IncludeHeader, target.SeriesTypeOverride, target.YAxisScaleModeOverride);

                        int hashBarCount = prev.BarCountDrawn ?? effectiveRequestedBarCount ?? request.BarCount;
                        string expectedHash = ComputeStyleHash(
                            appearanceSnapshot, workerProfile.Palette, request.IncludeHeader, target.IncludeVolume,
                            request.IncludeHistogram, target.IncludeSavedDrawings, request.Width, request.Height, hashBarCount,
                            Array.Empty<DrawnIndicatorSpec>(), Array.Empty<AiChartLegendEntry>(),
                            request.StartDate, request.EndDate, request.CompleteBarsOnly, targetLayout,
                            effectiveBackground, target.StandaloneIndicatorId, styleName: styleName,
                            lookbackBars: request.LookbackBars, defaultLookbackBars: limits.MaxCandlesPerRequest,
                            effectiveBackgroundSpec: ext.ExplicitBackgroundSpec ?? ResolveEffectiveBackgroundSpec(request.IsUserSettings, null, appearanceSnapshot),
                            typedSeries: null,
                            horizontalLinesKey: precheckHorizontalLinesKey,
                            overlayVolumeMA: request.OverlayVolumeMA);

                        canShortCircuitStyleHash = string.Equals(prev.StyleHash, expectedHash, StringComparison.Ordinal);
                    }

                    if (canShortCircuitStyleHash)
                    {
                        preSkippedOutcomes[t] = new WorkItemOutcome(
                            ChartExportWriteStatus.Skipped,
                            prev,
                            StyleHash: prev.StyleHash,
                            Failure: null,
                            Warnings: new List<string>(baseWarnings));
                        partialOutcomes.Add(preSkippedOutcomes[t]);
                        continue;
                    }
                }
            }

            anyNeedRender = true;
        }

        return (preSkippedOutcomes, anyNeedRender, latestDailyDate, latestDailyStr);
    }

    private async Task<(
        Dictionary<int, AiChartOverlay> Overlays,
        Dictionary<int, AiChartOscillator> Oscillators,
        Dictionary<int, AiChartOscillator> VolumeLines,
        Dictionary<int, DrawnIndicatorSpec> Specs)> CalculateSymbolIndicatorsAsync(
        List<CandleData> loaded,
        int windowStart,
        int drawn,
        TimeFrame timeFrame,
        ChartBatchExportRequest request,
        IReadOnlyList<ChartBatchIndicatorInput> indicatorRequests,
        CancellationToken cancellationToken)
    {
        var allOverlays = new Dictionary<int, AiChartOverlay>();
        var allOscillators = new Dictionary<int, AiChartOscillator>();
        var allVolumeLines = new Dictionary<int, AiChartOscillator>();
        var allIndicatorSpecs = new Dictionary<int, DrawnIndicatorSpec>();
        if (indicatorRequests.Count == 0)
        {
            return (allOverlays, allOscillators, allVolumeLines, allIndicatorSpecs);
        }

        var coreCandles = ToCoreCandles(loaded);
        if (request.OverlayVolumeMA)
        {
            for (int i = 0; i < indicatorRequests.Count; i++)
            {
                ChartBatchIndicatorInput indReq = indicatorRequests[i];
                if (indReq.IsOverlay || i < request.OverlayCount)
                {
                    continue;
                }

                var indType = Enum.Parse<IndicatorType>(indReq.IndicatorTypeName);
                if (!AiChartVolumeLinePolicy.IsVolumeMovingAverage(indType))
                {
                    continue;
                }

                int period = AiChartVolumeLinePolicy.ResolveVolumeMAPeriod(indReq.Settings.ParameterObject);
                if (!AiChartVolumeLinePolicy.ValidateVolumeWindowForMA(coreCandles, period, cancellationToken, out string? safetyError))
                {
                    throw new ChartBatchExportException(
                        ChartBatchErrorCode.InvalidIndicatorParameter,
                        $"{indReq.IndicatorTypeName} could not be calculated: {safetyError}",
                        indReq.Path,
                        CalculatorHint);
                }
            }
        }

        Dictionary<string, IIndicatorResult> results = await CalculateAsync(
            coreCandles,
            indicatorRequests.Select(r => r.Settings).ToList(),
            timeFrame,
            request.EndDate,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        for (int i = 0; i < indicatorRequests.Count; i++)
        {
            ChartBatchIndicatorInput indReq = indicatorRequests[i];
            var type = Enum.Parse<IndicatorType>(indReq.IndicatorTypeName);
            if (!results.TryGetValue(indReq.Settings.Id, out IIndicatorResult? result) || !result.IsSuccessful)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.InvalidIndicatorParameter,
                    $"{indReq.IndicatorTypeName} could not be calculated: {result?.ErrorMessage ?? "no result"}.",
                    indReq.Path,
                    CalculatorHint);
            }

            bool isVolumeLine = !indReq.IsOverlay && i >= request.OverlayCount && request.OverlayVolumeMA && AiChartVolumeLinePolicy.IsVolumeMovingAverage(type);
            bool ichimoku = type == IndicatorType.Ichimoku;
            IReadOnlyList<AiChartSelectedSeries> selected = ichimoku
                ? AiChartSeriesSelector.SelectNamed(result, AiChartSeriesSelector.IchimokuDrawnSeries, windowStart, drawn)
                : AiChartSeriesSelector.Select(type, result, windowStart, drawn, indReq.Settings.ParameterObject);
            IReadOnlyList<decimal?>? histogram = !indReq.IsOverlay && !isVolumeLine && request.IncludeHistogram
                ? AiChartSeriesSelector.SelectHistogram(type, result, windowStart, drawn, indReq.Settings.ParameterObject)
                : null;
            if (selected.Count == 0 && histogram is null)
            {
                continue;
            }

            AiChartLineSeries[] series = selected.Select(s => new AiChartLineSeries(s.Name, s.Values)).ToArray();
            string? colorHexOverride = request.IsUserSettings ? indReq.ColorHexOverride : null;
            IReadOnlyDictionary<string, string>? seriesColorOverrides = request.IsUserSettings ? indReq.SeriesColorOverrides : null;

            if (indReq.IsOverlay)
            {
                AiChartCloud? cloud = ichimoku ? CloudOf(selected) : null;
                AiChartLineShape shape = type == IndicatorType.ParabolicSAR ? AiChartLineShape.Dots : AiChartLineShape.Line;
                allOverlays[i] = new AiChartOverlay(
                    indReq.Id, type, AiChartMovingAverageSet.RepresentativePeriod(type, indReq.Settings.ParameterObject),
                    series, shape, cloud, colorHexOverride, seriesColorOverrides);
                allIndicatorSpecs[i] = new DrawnIndicatorSpec(indReq.Id, indReq.IndicatorTypeName, "price", indReq.StyleHashParameters, selected.Select(s => s.Name).ToArray());
            }
            else if (isVolumeLine)
            {
                allVolumeLines[i] = new AiChartOscillator(
                    indReq.Id, series, FixedMin: null, FixedMax: null, IncludeZeroBaseline: false,
                    HistogramValues: null, Type: type, ColorHexOverride: colorHexOverride, SeriesColorHexOverrides: seriesColorOverrides);
                allIndicatorSpecs[i] = new DrawnIndicatorSpec(indReq.Id, indReq.IndicatorTypeName, AiChartVolumeLinePolicy.VolumePanelId, indReq.StyleHashParameters, selected.Select(s => s.Name).ToArray());
            }
            else
            {
                allOscillators[i] = new AiChartOscillator(
                    indReq.Id, series, indReq.Settings.MinValue, indReq.Settings.MaxValue,
                    indReq.Settings.IncludeZeroBaseline, histogram, request.IsUserSettings ? type : null, colorHexOverride, seriesColorOverrides);
                allIndicatorSpecs[i] = new DrawnIndicatorSpec(indReq.Id, indReq.IndicatorTypeName, indReq.Id, indReq.StyleHashParameters, selected.Select(s => s.Name).ToArray());
            }
        }

        return (allOverlays, allOscillators, allVolumeLines, allIndicatorSpecs);
    }

    private async Task<TickerMetadata?> TryLoadHeaderMetadataAsync(
        string symbol,
        ChartBatchExportRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.IsUserSettings || !request.IncludeHeader)
        {
            return null;
        }

        try
        {
            return await _gateway.GetStoredTickerMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
        }
        catch (DataUnavailableException)
        {
            // Header metadata is optional.
            return null;
        }
    }

    private async Task<WorkItemOutcome> ExportSingleTargetAsync(
        string symbol,
        TimeFrame timeFrame,
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        PlannedOutputTarget target,
        ChartBatchCandleWindow window,
        List<CandleData> drawnCandles,
        AiChartBackground effectiveBackground,
        int? effectiveRequestedBarCount,
        ChartAppearanceSnapshot? appearanceSnapshot,
        ChartRenderProfile workerProfile,
        ChartImageResourceEstimate batchEstimate,
        ChartBatchExportLimits limits,
        IReadOnlyDictionary<string, ChartExportManifestEntry>? existingManifestEntries,
        string styleName,
        TypedReplyBudget? typedReplyBudget,
        TickerMetadata? tickerMetadata,
        IReadOnlyDictionary<int, AiChartOverlay> allOverlays,
        IReadOnlyDictionary<int, AiChartOscillator> allOscillators,
        IReadOnlyDictionary<int, AiChartOscillator> allVolumeLines,
        IReadOnlyDictionary<int, DrawnIndicatorSpec> allIndicatorSpecs,
        IReadOnlyList<AiChartDrawing> savedDrawings,
        List<string> baseWarnings,
        bool overwrite,
        bool skipUnchanged,
        string? latestDailyStr,
        CancellationToken cancellationToken)
    {
        var itemWarnings = new List<string>(baseWarnings);
        var targetOverlays = new List<AiChartOverlay>();
        var targetOscillators = new List<AiChartOscillator>();
        var targetVolumeLines = new List<AiChartOscillator>();
        var targetSpecs = new List<DrawnIndicatorSpec>();

        for (int k = 0; k < target.IndicatorIndices.Count; k++)
        {
            int indIdx = target.IndicatorIndices[k];
            if (allOverlays.TryGetValue(indIdx, out AiChartOverlay? ov)) targetOverlays.Add(ov);
            if (allOscillators.TryGetValue(indIdx, out AiChartOscillator? osc)) targetOscillators.Add(osc);
            if (allVolumeLines.TryGetValue(indIdx, out AiChartOscillator? vol)) targetVolumeLines.Add(vol);
            if (allIndicatorSpecs.TryGetValue(indIdx, out var spec)) targetSpecs.Add(spec);
        }

        if (target.SeriesTypeOverride == AiChartPrimarySeriesType.None
            && targetOverlays.Count == 0
            && targetOscillators.Count == 0)
        {
            string relKey = BuildRelativeKey(request.ExportSubdir, target.FileName);
            const string allNullMsg = "Indicator produced no non-null values in the drawn window.";
            return new WorkItemOutcome(
                ChartExportWriteStatus.Failed,
                new ChartExportManifestEntry
                {
                    RelativeKey = relKey,
                    Symbol = symbol,
                    Status = FileChartExportWriteGateway.StatusFailed,
                    Reason = AiChartRenderException.IndicatorAllNullCode,
                    Timeframe = timeFrame.ToString(),
                    Style = styleName,
                    IndicatorId = target.StandaloneIndicatorId,
                    BytesWritten = 0,
                    UpdatedAtUtc = DateTimeOffset.UtcNow,
                    PriceAdjustment = ChartPriceAdjustmentEvidence.Unknown,
                    DerivedFrom = window.DerivedFrom,
                    RenderConditions = null,
                    MissingReason = null,
                },
                StyleHash: null,
                Failure: new ChartBatchFailureSample(symbol, timeFrame.ToString(), AiChartRenderException.IndicatorAllNullCode, allNullMsg, ChartBatchErrorCode.InsufficientMarketData),
                Warnings: itemWarnings);
        }

        AiChartLayoutOptions? layoutOptions = BuildLayoutOptions(
            ext, request.IsUserSettings, request.IsCompact, appearanceSnapshot, limits,
            effectiveRequestedBarCount, request.IncludeHeader, target.SeriesTypeOverride, target.YAxisScaleModeOverride);

        ValidateLayoutSize(request.Width, request.Height, drawnCandles.Count, target.IncludeVolume, targetOscillators.Count, workerProfile.HeaderHeightPx, layoutOptions);

        string sourceDailyAsOfStr = window.SourceDailyAsOf.ToString(DateFormat, CultureInfo.InvariantCulture);
        string firstBarDateStr = drawnCandles[0].Timestamp.ToString(DateFormat, CultureInfo.InvariantCulture);
        string lastBarDateStr = drawnCandles[^1].Timestamp.ToString(DateFormat, CultureInfo.InvariantCulture);
        string? indicatorSummary = targetSpecs.Count > 0 ? string.Join(", ", targetSpecs.Select(spec => spec.Id)) : null;

        AiChartHeaderMetadata? headerMetadata = request.IsUserSettings && request.IncludeHeader
            ? new AiChartHeaderMetadata(
                Symbol: symbol,
                ShortName: tickerMetadata?.ShortName,
                LongName: tickerMetadata?.LongName,
                Timeframe: timeFrame.ToString(),
                IndicatorSummary: indicatorSummary,
                Brand: HeaderBrand,
                DataAsOf: lastBarDateStr)
            : null;

        cancellationToken.ThrowIfCancellationRequested();
        using ChartTypeSeries? typedSeries = await BuildTypedSeriesAsync(
            ext, appearanceSnapshot, window.LoadedBars, window.WindowStart, window.DrawnCount,
            symbol, timeFrame, request.EndDate, request.CompleteBarsOnly, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<AiChartHorizontalLine>? targetHorizontalLines = target.SeriesTypeOverride == AiChartPrimarySeriesType.None
            ? null
            : request.HorizontalLines;
        string? targetHorizontalLinesKey = ChartStyleHashBuilder.FormatHorizontalLinesForHash(targetHorizontalLines);

        var renderRequest = new AiChartImageRequest(
            drawnCandles, request.Width, request.Height, effectiveBackground, target.IncludeVolume,
            targetOverlays, targetOscillators, Array.Empty<AiChartMarker>(),
            target.IncludeSavedDrawings ? savedDrawings : null, PriceScaleType.Linear,
            headerMetadata, layoutOptions, typedSeries,
            HorizontalLines: targetHorizontalLines)
        {
            VolumeLines = targetVolumeLines.Count > 0 ? targetVolumeLines : null,
        };

        AiChartImageResult image;
        byte[] pngBytes;
        try
        {
            // Keep working-memory lease strictly bounded to render + PNG encode, released before disk write.
            using ChartEncodedRender encoded = AiChartImageRenderer.RenderEncoded(
                renderRequest, workerProfile, ImageExportFormat.Png, quality: null,
                batchEstimate, _resourceBudget, cancellationToken);
            image = encoded.Geometry;
            pngBytes = encoded.Image.Bytes.ToArray();
        }
        catch (ChartImageResourceLimitException ex)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.LimitExceeded, ex.Message,
                externalCode: ChartTypeSeriesBuilder.LimitExceededCode, innerException: ex);
        }
        catch (AiChartRenderException ex)
        {
            string safeMsg = _sanitize(ex.Message);
            string relKey = BuildRelativeKey(request.ExportSubdir, target.FileName);
            string? renderMissingReason = ex.ErrorCode == AiChartRenderException.InsufficientBarsCode
                ? ChartMissingReasonCodes.InsufficientRequestedBars
                : null;
            return new WorkItemOutcome(
                ChartExportWriteStatus.Failed,
                new ChartExportManifestEntry
                {
                    RelativeKey = relKey,
                    Symbol = symbol,
                    Status = FileChartExportWriteGateway.StatusFailed,
                    Reason = ex.ErrorCode,
                    Timeframe = timeFrame.ToString(),
                    Style = styleName,
                    IndicatorId = target.StandaloneIndicatorId,
                    BytesWritten = 0,
                    UpdatedAtUtc = DateTimeOffset.UtcNow,
                    PriceAdjustment = ChartPriceAdjustmentEvidence.Unknown,
                    DerivedFrom = window.DerivedFrom,
                    RenderConditions = null,
                    MissingReason = renderMissingReason,
                },
                StyleHash: null,
                Failure: new ChartBatchFailureSample(symbol, timeFrame.ToString(), ex.ErrorCode, safeMsg, MapRenderErrorCode(ex.ErrorCode)),
                Warnings: itemWarnings);
        }
        catch (Exception ex) when ((ex is ArgumentException && ex is not ArgumentNullException) || ex is NotSupportedException)
        {
            string safeMsg = _sanitize(ex.Message);
            string relKey = BuildRelativeKey(request.ExportSubdir, target.FileName);
            return new WorkItemOutcome(
                ChartExportWriteStatus.Failed,
                new ChartExportManifestEntry
                {
                    RelativeKey = relKey,
                    Symbol = symbol,
                    Status = FileChartExportWriteGateway.StatusFailed,
                    Reason = "INVALID_ARGUMENT",
                    Timeframe = timeFrame.ToString(),
                    Style = styleName,
                    IndicatorId = target.StandaloneIndicatorId,
                    BytesWritten = 0,
                    UpdatedAtUtc = DateTimeOffset.UtcNow,
                    PriceAdjustment = ChartPriceAdjustmentEvidence.Unknown,
                    DerivedFrom = window.DerivedFrom,
                    RenderConditions = null,
                    MissingReason = null,
                },
                StyleHash: null,
                Failure: new ChartBatchFailureSample(symbol, timeFrame.ToString(), "INVALID_ARGUMENT", safeMsg, ChartBatchErrorCode.InvalidArgument),
                Warnings: itemWarnings);
        }

        AddUniqueWarnings(itemWarnings, image.Warnings, _sanitize);

        string styleHash = ComputeStyleHash(
            appearanceSnapshot, workerProfile.Palette, request.IncludeHeader, target.IncludeVolume,
            request.IncludeHistogram, target.IncludeSavedDrawings, request.Width, request.Height,
            drawnCandles.Count, targetSpecs, image.Legend, request.StartDate, request.EndDate,
            request.CompleteBarsOnly, layoutOptions, effectiveBackground, target.StandaloneIndicatorId,
            styleName: styleName, lookbackBars: request.LookbackBars, defaultLookbackBars: limits.MaxCandlesPerRequest,
            effectiveBackgroundSpec: ext.ExplicitBackgroundSpec ?? ResolveEffectiveBackgroundSpec(request.IsUserSettings, null, appearanceSnapshot),
            typedSeries: image.TypedSeries,
            horizontalLinesKey: targetHorizontalLinesKey,
            overlayVolumeMA: request.OverlayVolumeMA);

        if (skipUnchanged && !target.IncludeSavedDrawings && existingManifestEntries is not null && latestDailyStr is not null)
        {
            ChartExportImageVerificationResult verification = await _writeGateway
                .VerifyExistingImageAsync(request.ExportSubdir, target.FileName, cancellationToken)
                .ConfigureAwait(false);
            if (verification.IsValidNonEmptyFile
                && existingManifestEntries.TryGetValue(verification.RelativeKey, out ChartExportManifestEntry? prev)
                && string.Equals(prev.Status, FileChartExportWriteGateway.StatusSucceeded, StringComparison.Ordinal)
                && string.Equals(prev.Style, styleName, StringComparison.Ordinal)
                && !string.IsNullOrEmpty(prev.StyleHash)
                && !string.IsNullOrEmpty(styleHash)
                && string.Equals(prev.StyleHash, styleHash, StringComparison.Ordinal)
                && string.Equals(prev.SourceDailyAsOf, latestDailyStr, StringComparison.Ordinal)
                && prev.RequestedBarCount == effectiveRequestedBarCount)
            {
                return new WorkItemOutcome(
                    ChartExportWriteStatus.Skipped, prev, StyleHash: prev.StyleHash, Failure: null, Warnings: itemWarnings);
            }
        }

        string? typedRow = image.TypedSeries is { } typed && request.TypedRowSerializer is { } serializer
            ? serializer(symbol, timeFrame.ToString(), BuildRelativeKey(request.ExportSubdir, target.FileName), typed)
            : null;
        using TypedReplyBudget.Lease? typedMetadataLease = typedRow is null || typedReplyBudget is null ? null : typedReplyBudget.Take(typedRow);

        var metadata = new ChartImageMetadata
        {
            Symbol = symbol,
            CompanyName = tickerMetadata?.ShortName ?? tickerMetadata?.LongName ?? string.Empty,
            Timeframe = timeFrame.ToString(),
            StartDate = drawnCandles[0].Timestamp,
            EndDate = drawnCandles[^1].Timestamp,
            IndicatorsSummary = indicatorSummary ?? string.Empty,
            GeneratedAt = DateTime.UtcNow,
            Style = styleName,
            StyleHash = styleHash,
            DataAsOf = lastBarDateStr,
        };

        cancellationToken.ThrowIfCancellationRequested();
        bool effectiveOverwrite = overwrite || skipUnchanged;
        ChartExportImageWriteResult writeResult = await _writeGateway.WriteImageAsync(
            new ChartExportImageWriteRequest
            {
                FileName = target.FileName,
                Subdir = request.ExportSubdir,
                PngBytes = pngBytes,
                Metadata = metadata,
                Overwrite = effectiveOverwrite,
            },
            cancellationToken).ConfigureAwait(false);

        string statusString = MapWriteStatusString(writeResult.Status);
        bool writeSucceeded = writeResult.Status == ChartExportWriteStatus.Succeeded;
        ChartBackgroundSpec resolvedBg = ResolveEffectiveBackgroundSpec(request.IsUserSettings, ext.ExplicitBackgroundSpec, appearanceSnapshot);
        ChartRenderConditionsEvidence? targetRenderConditions = writeSucceeded
            ? new ChartRenderConditionsEvidence(
                Background: ChartRenderConditionsEvidence.FormatBackgroundToken(resolvedBg, workerProfile.Palette),
                SeriesType: (target.SeriesTypeOverride ?? ext.SeriesType).ToString(),
                Preset: ext.Preset?.ToString(),
                Normalize: ext.Normalization.ToString(),
                ThemeMode: request.IsUserSettings ? appearanceSnapshot!.EffectiveThemeMode.ToString() : "Fixed")
            : null;
        var entry = new ChartExportManifestEntry
        {
            RelativeKey = writeResult.RelativeKey,
            Symbol = symbol,
            Status = statusString,
            Reason = writeResult.Reason,
            Timeframe = timeFrame.ToString(),
            Style = styleName,
            StyleHash = styleHash,
            DataAsOf = lastBarDateStr,
            BytesWritten = writeResult.BytesWritten,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            SourceDailyAsOf = sourceDailyAsOfStr,
            FirstBarDate = firstBarDateStr,
            LastBarDate = lastBarDateStr,
            BarCountDrawn = drawnCandles.Count,
            RequestedBarCount = effectiveRequestedBarCount,
            NormalizationMode = layoutOptions is not null && layoutOptions.Normalization != ChartNormalizationMode.None
                ? layoutOptions.Normalization.ToString()
                : null,
            BaseDate = layoutOptions is not null && layoutOptions.Normalization != ChartNormalizationMode.None ? firstBarDateStr : null,
            BaseClose = image.NormalizationBaseClose,
            LastClose = drawnCandles[^1].Close,
            IndicatorId = target.StandaloneIndicatorId,
            Warnings = itemWarnings.Count > 0 ? itemWarnings.ToArray() : null,
            PriceAdjustment = writeSucceeded ? ChartPriceAdjustmentEvidence.Unknown : null,
            DerivedFrom = writeSucceeded ? window.DerivedFrom : null,
            RenderConditions = targetRenderConditions,
            MissingReason = null,
        };

        ChartBatchFailureSample? failureSample = writeResult.Status == ChartExportWriteStatus.Failed
            ? new ChartBatchFailureSample(
                symbol, timeFrame.ToString(), nameof(ChartBatchErrorCode.DataUnavailable),
                _sanitize(writeResult.Reason ?? "Failed to write chart image."), ChartBatchErrorCode.DataUnavailable)
            : null;

        if (writeSucceeded) typedMetadataLease?.Commit();
        else typedRow = null;

        return new WorkItemOutcome(writeResult.Status, entry, styleHash, failureSample, itemWarnings, typedRow);
    }

    private async Task<ChartTypeSeries?> BuildTypedSeriesAsync(
        ChartBatchExtensionOptions ext,
        ChartAppearanceSnapshot? appearance,
        IReadOnlyList<CandleData> loaded,
        int start,
        int count,
        string symbol,
        TimeFrame timeframe,
        DateOnly? endDate,
        bool completeBarsOnly,
        CancellationToken token)
    {
        if (ext.ChartType is not { } type)
        {
            return null;
        }

        if (appearance is null)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.DataUnavailable,
                "Typed chart settings are unavailable.");
        }

        ResolvedChartRenderSpec spec = ChartTypeRenderContract.Resolve(
            type,
            ext.TypedParameters,
            appearance.ChartSettings,
            appearance.Warnings.Contains(FileReadOnlyChartAppearanceSource.WarningChartSettingsMissing));

        ComparisonAlignedData? comparison = null;
        using IDisposable? alignmentLease = type == ChartType.RelativePerformance
            ? AdmitTypedComparison(_resourceBudget, checked(start + count), appearance.ChartSettings.ComparisonTargets.Count, token)
            : null;
        if (type == ChartType.RelativePerformance)
        {
            token.ThrowIfCancellationRequested();
            var source = new CausalComparisonSource(_loader, symbol, loaded, start + count, endDate, completeBarsOnly, token);
            comparison = await new ComparisonDataAligner(source)
                .AlignAsync(symbol, appearance.ChartSettings.ComparisonTargets, timeframe, start + count, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }

        return ChartTypeSeriesBuilder.Build(spec, loaded, start, count, _resourceBudget, token, comparison);
    }

    // Single export also owns an already captured primary timeline. Reuse the same
    // causal secondary loader without starting a batch or reading the primary again.
    internal static async Task<ComparisonAlignedData> AlignExportComparisonAsync(
        IResourceBudgetCoordinator budget, IChartBatchCandleLoader loader, string symbol,
        IReadOnlyList<CandleData> prefix, IReadOnlyList<string> targets, TimeFrame frame, CancellationToken token)
    {
        using var lease = AdmitTypedComparison(budget, prefix.Count, targets.Count, token);
        var source = new CausalComparisonSource(loader, symbol, prefix, prefix.Count,
            DateOnly.FromDateTime(prefix[^1].Timestamp), false, token);
        return await new ComparisonDataAligner(source).AlignAsync(symbol, targets, frame, prefix.Count, token)
            .ConfigureAwait(false);
    }

    private static IDisposable AdmitTypedComparison(
        IResourceBudgetCoordinator budget,
        int causalCount,
        int targetCount,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int seriesCount = 1 + Math.Min(targetCount, WatchlistConstants.MaxRelativePerformanceTargets);
        long candleBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<CandleData>();
        long alignedBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<CandleData?>();
        long slotBytes = checked(6 * candleBytes + 2 * alignedBytes + 2L * sizeof(long) + 4L * IntPtr.Size);
        long reservationBytes = checked((long)causalCount * seriesCount * slotBytes);
        if (!budget.TryAcquire(reservationBytes, out IDisposable? lease) || lease is null)
        {
            throw new AiChartRenderException(
                ChartTypeSeriesBuilder.LimitExceededCode,
                "Shared working-memory budget refused comparison alignment.");
        }

        return lease;
    }

    private async Task<IReadOnlyList<CandleData>> LoadComparisonMemberCandlesAsync(
        string symbol,
        TimeFrame timeFrame,
        DateOnly? endDate,
        int loadCount,
        bool completeBarsOnly,
        CancellationToken cancellationToken)
    {
        try
        {
            ChartBatchCandleWindow loaded = await _loader.LoadInRangeAsync(
                symbol,
                timeFrame,
                startDate: null,
                endDate: endDate,
                barCount: null,
                loadCount: loadCount,
                effectiveMaxBars: loadCount,
                explicitLookback: false,
                completeBarsOnly: completeBarsOnly,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return loaded.LoadedBars;
        }
        catch (ChartBatchExportException ex) when (ex.ErrorCode == ChartBatchErrorCode.InsufficientMarketData)
        {
            return Array.Empty<CandleData>();
        }
    }

    private async Task<(
        List<AiChartOverlay> Overlays,
        List<AiChartOscillator> Oscillators,
        List<DrawnIndicatorSpec> DrawnSpecs)>
        CalculateComparisonIndicatorsAsync(
            PreparedNormalizedComparison comparison,
            IReadOnlyList<ChartBatchIndicatorInput> requests,
            int overlayCount,
            bool isUserSettings,
            bool includeHistogram,
            TimeFrame timeFrame,
            DateOnly? endDate,
            List<string> notes,
            List<string> normalizationWarnings,
            CancellationToken cancellationToken)
    {
        void ReportOverflow(string id, string output)
        {
            var warning = ComparisonMemberProjection.OverflowWarning(id, output);
            notes.Add(warning);
            normalizationWarnings.Add(warning);
        }

        var overlays = new List<AiChartOverlay>();
        var oscillators = new List<AiChartOscillator>();
        var drawnSpecs = new List<DrawnIndicatorSpec>();
        if (requests.Count == 0)
        {
            return (overlays, oscillators, drawnSpecs);
        }

        var requestsById = new Dictionary<string, (ChartBatchIndicatorInput Input, int Index)>(StringComparer.Ordinal);
        for (int i = 0; i < requests.Count; i++)
        {
            requestsById[requests[i].Id] = (requests[i], i);
        }

        var classifiedSeriesKinds = new Dictionary<(string Id, string SeriesName), ComparisonIndicatorTransformKind>();

        ComparisonIndicatorTransformKind ResolveUpstreamKind(ChartBatchIndicatorInput req, HashSet<string> visiting)
        {
            if (string.IsNullOrWhiteSpace(req.SourceId) || !visiting.Add(req.Id))
            {
                return ComparisonIndicatorTransformKind.PriceLevel;
            }

            if (!requestsById.TryGetValue(req.SourceId, out var upstream))
            {
                return ComparisonIndicatorTransformKind.Unknown;
            }

            bool upstreamIsOverlay = upstream.Index < overlayCount && upstream.Input.IsOverlay;
            var upstreamType = Enum.Parse<IndicatorType>(upstream.Input.IndicatorTypeName);
            string upstreamSeries = string.IsNullOrWhiteSpace(req.SourceSeries) ? IndicatorResult.MainSeriesName : req.SourceSeries!;
            ComparisonIndicatorTransformKind parentUpstream = ResolveUpstreamKind(upstream.Input, visiting);
            return IndicatorOutputUnitCatalog.ClassifyForComparison(upstreamType, upstreamSeries, upstreamIsOverlay, parentUpstream);
        }

        var targets = new int[requests.Count];
        var blocks = new Dictionary<int, List<CoreIndicatorSettings>>();
        for (int i = 0; i < requests.Count; i++)
        {
            var req = requests[i];
            string? explicitTarget = req.TargetSymbol;
            int target;
            try { target = ComparisonMemberProjection.MemberIndex(comparison, explicitTarget); }
            catch (ArgumentException invalid) { throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, invalid.Message, req.Path + ".targetSymbol"); }
            targets[i] = target;
            if (!blocks.TryGetValue(target, out var settings)) blocks.Add(target, settings = new());
            settings.Add(req.Settings);
        }
        var byId = requests.Select((req, i) => (req.Id, Target: targets[i])).ToDictionary(x => x.Id, x => x.Target, StringComparer.Ordinal);
        for (int i = 0; i < requests.Count; i++)
        {
            var req = requests[i];
            if ((req.SourceId is { } src && byId.TryGetValue(src, out int st) && st != targets[i])
                || (req.DynamicId is { } dyn && byId.TryGetValue(dyn, out int dt) && dt != targets[i]))
                throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, "Comparison indicator chains require one member.", req.Path);
        }
        var calculated = new Dictionary<int, (Dictionary<string, IIndicatorResult> Results, int[] Indices)>();
        foreach (var (index, settingsList) in blocks)
        {
            var member = comparison.Series[index];
            if (member.Omission is not null || !member.Basis.HasValue || member.Authority.IsDefaultOrEmpty)
                throw new ChartBatchExportException(ChartBatchErrorCode.InsufficientMarketData, $"Primary symbol '{member.CanonicalSymbol}' has no valid comparison basis for indicators.");
            var core = ComparisonMemberProjection.SourceCandles(member);
            var values = await CalculateAsync(core, settingsList, timeFrame, endDate, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            calculated.Add(index, (values, ComparisonMemberProjection.BuildIndices(comparison.Dates, member)));
        }

        for (int i = 0; i < requests.Count; i++)
        {
            ChartBatchIndicatorInput req = requests[i];
            var primary = comparison.Series[targets[i]];
            int observationCount = primary.WindowEnd;
            decimal basisClose = primary.Basis!.Value.Close;
            var (results, unionToPrimaryIndex) = calculated[targets[i]];
            bool isOverlay = req.IsOverlay && i < overlayCount;
            var type = Enum.Parse<IndicatorType>(req.IndicatorTypeName);
            if (!results.TryGetValue(req.Settings.Id, out IIndicatorResult? result) || !result.IsSuccessful)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.InvalidIndicatorParameter,
                    $"{req.IndicatorTypeName} could not be calculated: {result?.ErrorMessage ?? "no result"}.",
                    req.Path);
            }

            ComparisonIndicatorTransformKind upstreamKind = ResolveUpstreamKind(req, new HashSet<string>(StringComparer.Ordinal));
            bool ichimoku = type == IndicatorType.Ichimoku;
            IReadOnlyList<AiChartSelectedSeries> selected = ichimoku
                ? AiChartSeriesSelector.SelectNamed(result, AiChartSeriesSelector.IchimokuDrawnSeries, 0, observationCount)
                : AiChartSeriesSelector.Select(type, result, 0, observationCount, req.Settings.ParameterObject);

            for (int s = 0; s < selected.Count; s++)
            {
                ComparisonIndicatorTransformKind kind = IndicatorOutputUnitCatalog.ClassifyForComparison(type, selected[s].Name, isOverlay, upstreamKind);
                if (kind == ComparisonIndicatorTransformKind.Unknown)
                {
                    throw new ChartBatchExportException(
                        ChartBatchErrorCode.InvalidArgument,
                        $"Indicator '{req.Id}' ({req.IndicatorTypeName}) output '{selected[s].Name}' has an unsupported output unit for same-axis comparison.",
                        req.Path);
                }

                classifiedSeriesKinds[(req.Id, selected[s].Name)] = kind;
            }

            IReadOnlyList<decimal?>? rawHist = !isOverlay && includeHistogram
                ? AiChartSeriesSelector.SelectHistogram(type, result, 0, observationCount, req.Settings.ParameterObject)
                : null;
            if (selected.Count == 0 && rawHist is null)
            {
                notes.Add($"'{req.Id}' ({req.IndicatorTypeName}) has no value to draw in the drawn window, so it is not drawn.");
                continue;
            }

            var mappedSeries = new List<AiChartLineSeries>(selected.Count);
            bool anyDrawnPoint = false;
            for (int s = 0; s < selected.Count; s++)
            {
                var output = selected[s];
                if (!ComparisonMemberProjection.TryScale(output.Values, unionToPrimaryIndex, basisClose, comparison.Unit,
                    classifiedSeriesKinds[(req.Id, output.Name)], out var values, out bool hasPoint))
                {
                    ReportOverflow(req.Id, output.Name);
                    continue;
                }
                mappedSeries.Add(new AiChartLineSeries(output.Name, values));
                anyDrawnPoint |= hasPoint;
            }

            if (isOverlay && !anyDrawnPoint)
            {
                notes.Add($"'{req.Id}' ({req.IndicatorTypeName}) has no value to draw in the drawn window, so it is not drawn.");
                continue;
            }

            string? colorHexOverride = isUserSettings ? req.ColorHexOverride : null;
            IReadOnlyDictionary<string, string>? seriesColorOverrides = isUserSettings ? req.SeriesColorOverrides : null;
            if (isOverlay)
            {
                AiChartCloud? cloud = ichimoku
                    ? CloudOf(mappedSeries.Select(ms => new AiChartSelectedSeries(ms.Name, ms.Values)).ToArray())
                    : null;
                AiChartLineShape shape = type == IndicatorType.ParabolicSAR ? AiChartLineShape.Dots : AiChartLineShape.Line;
                overlays.Add(new AiChartOverlay(
                    req.Id,
                    type,
                    AiChartMovingAverageSet.RepresentativePeriod(type, req.Settings.ParameterObject),
                    mappedSeries,
                    shape,
                    cloud,
                    colorHexOverride,
                    seriesColorOverrides));
                drawnSpecs.Add(new DrawnIndicatorSpec(req.Id, req.IndicatorTypeName, "price", req.StyleHashParameters, mappedSeries.Select(s => s.Name).ToArray()));
            }
            else
            {
                IReadOnlyList<decimal?>? mappedHistogram = null;
                if (rawHist is not null)
                {
                    ComparisonIndicatorTransformKind histKind = IndicatorOutputUnitCatalog.ClassifyForComparison(
                        type, IndicatorResult.MainSeriesName, isOverlay: false, upstreamKind);
                    if (histKind == ComparisonIndicatorTransformKind.Unknown)
                    {
                        throw new ChartBatchExportException(
                            ChartBatchErrorCode.InvalidArgument,
                            $"Indicator '{req.Id}' ({req.IndicatorTypeName}) histogram has an unsupported output unit for same-axis comparison.",
                            req.Path);
                    }

                    if (ComparisonMemberProjection.TryScale(rawHist, unionToPrimaryIndex, basisClose,
                        comparison.Unit, histKind, out var histogram, out bool histogramPoint))
                    {
                        mappedHistogram = histogram;
                        anyDrawnPoint |= histogramPoint;
                    }
                    else
                        ReportOverflow(req.Id, "histogram");
                }

                if (!anyDrawnPoint)
                {
                    notes.Add($"'{req.Id}' ({req.IndicatorTypeName}) has no value to draw in the drawn window, so it is not drawn.");
                    continue;
                }

                oscillators.Add(new AiChartOscillator(
                    req.Id,
                    mappedSeries,
                    req.Settings.MinValue,
                    req.Settings.MaxValue,
                    req.Settings.IncludeZeroBaseline,
                    mappedHistogram,
                    isUserSettings ? type : null,
                    colorHexOverride,
                    seriesColorOverrides));
                drawnSpecs.Add(new DrawnIndicatorSpec(req.Id, req.IndicatorTypeName, req.Id, req.StyleHashParameters, mappedSeries.Select(s => s.Name).ToArray()));
            }
        }

        return (overlays, oscillators, drawnSpecs);
    }

    private static CoreCandleData[] ToCoreCandles(IReadOnlyList<CandleData> candles)
    {
        var core = new CoreCandleData[candles.Count];
        for (int i = 0; i < candles.Count; i++)
        {
            CandleData c = candles[i];
            core[i] = new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
        }

        return core;
    }

    private Task<Dictionary<string, IIndicatorResult>> CalculateAsync(
        IReadOnlyList<CoreCandleData> candles,
        IReadOnlyList<CoreIndicatorSettings> settings,
        TimeFrame timeFrame,
        DateOnly? endDate,
        CancellationToken cancellationToken)
        => _gateway is ITimeFrameAwareIndicatorCalculation tfAware
            ? tfAware.CalculateIndicatorsAsync(candles, settings, null, timeFrame, endDate, cancellationToken)
            : _gateway is ICancellableIndicatorCalculation cancellable
                ? cancellable.CalculateIndicatorsAsync(candles, settings, null, cancellationToken)
                : _gateway.CalculateIndicatorsAsync(candles, settings, null);

    private static void CheckDrawable(ChartBatchIndicatorInput input)
    {
        if (!Enum.TryParse<IndicatorType>(input.IndicatorTypeName, out IndicatorType type))
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, $"Unknown indicator type '{input.IndicatorTypeName}'.", input.Path);
        }

        string typePath = string.IsNullOrEmpty(input.Path) ? "type" : $"{input.Path}.type";
        if (input.Settings.ParameterObject is ICrossTickerParameter)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                $"{input.IndicatorTypeName} compares two symbols and is not drawn in an image.",
                typePath,
                CalculatorHint);
        }

        if (AiChartUndrawableTypes.Contains(type))
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                $"{input.IndicatorTypeName} is drawn in a special way by the chart and cannot be drawn as a line in an image.",
                typePath,
                CalculatorHint);
        }

        if (input.IsOverlay && !input.Settings.IsOverlay)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                $"{input.IndicatorTypeName} is not on the price scale; put it in oscillators.",
                typePath);
        }

        if (!input.IsOverlay && input.Settings.IsOverlay)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                $"{input.IndicatorTypeName} is on the price scale; put it in overlays.",
                typePath);
        }
    }

    private static AiChartCloud? CloudOf(IReadOnlyList<AiChartSelectedSeries> selected)
    {
        IReadOnlyList<decimal?>? a = selected.FirstOrDefault(s => s.Name == "SenkouA")?.Values;
        IReadOnlyList<decimal?>? b = selected.FirstOrDefault(s => s.Name == "SenkouB")?.Values;
        return a is not null && b is not null ? new AiChartCloud(a, b) : null;
    }

    private static void ValidateLayoutSize(
        int width,
        int height,
        int barCount,
        bool includeVolume,
        int oscillatorCount,
        int headerHeightPx,
        AiChartLayoutOptions? layoutOptions)
    {
        AiChartSizeCheck check = layoutOptions is null
            ? AiChartLayout.CheckSize(width, height, barCount, includeVolume, oscillatorCount, headerHeightPx)
            : AiChartLayout.CheckSize(width, height, barCount, includeVolume, oscillatorCount, headerHeightPx, layoutOptions);
        if (check.IsValid)
        {
            return;
        }

        if (check.WidthTooNarrow)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                $"Width {width} cannot draw {barCount} bars (minimum width {check.MinWidthPx}px; at most {check.MaxBarsForWidth} bars fit).",
                "barCount");
        }

        throw new ChartBatchExportException(
            ChartBatchErrorCode.InvalidArgument,
            $"Height {height} is too low for this panel layout (minimum height {check.MinHeightPx}px).",
            "height");
    }

    private static AiChartLayoutOptions? BuildLayoutOptions(
        ChartBatchExtensionOptions ext,
        bool isUserSettings,
        bool isCompact,
        ChartAppearanceSnapshot? snapshot,
        ChartBatchExportLimits limits,
        int? requestedBarCount,
        bool effectiveIncludeHeader,
        AiChartPrimarySeriesType? seriesTypeOverride = null,
        AiChartYAxisScaleMode? yAxisScaleModeOverride = null)
        => AiChartLayoutOptions.BuildResolved(
            ext.Preset,
            ext.SeriesType,
            ext.Normalization,
            ext.MinBarsToRender,
            ext.Baseline,
            ext.ExplicitBaseline,
            ext.Minimal,
            ext.YAxisScaleMode,
            ext.CompactVerticalPaddingPercent,
            ext.HasNonLegacyExtension,
            isUserSettings,
            isCompact,
            isUserSettings ? snapshot?.ChartSettings.ExportExtension : null,
            limits.DefaultBaselineAboveColor,
            limits.DefaultBaselineBelowColor,
            limits.DefaultBaselineLineColor,
            limits.CompactVerticalPaddingPercent,
            limits.MinLineBarSpacingPx,
            limits.MinCompactImageWidthPx,
            limits.MinCompactImageHeightPx,
            limits.CompactChartMaxPixels,
            requestedBarCount,
            effectiveIncludeHeader,
            seriesTypeOverride,
            yAxisScaleModeOverride);

    private static ChartBackgroundSpec ResolveEffectiveBackgroundSpec(
        bool isUserSettings,
        ChartBackgroundSpec? explicitBackgroundSpec,
        ChartAppearanceSnapshot? appearanceSnapshot)
        => ChartBackgroundSpec.ResolveEffective(isUserSettings, explicitBackgroundSpec, appearanceSnapshot?.ChartSettings);

    private static string ComputeStyleHash(
        ChartAppearanceSnapshot? snapshot,
        ChartRenderPalette palette,
        bool includeHeader,
        bool includeVolume,
        bool includeHistogram,
        bool includeSavedDrawings,
        int width,
        int height,
        int barCount,
        IReadOnlyList<DrawnIndicatorSpec> drawnIndicators,
        IReadOnlyList<AiChartLegendEntry> legend,
        DateOnly? startDate,
        DateOnly? endDate,
        bool completeBarsOnly,
        AiChartLayoutOptions? layoutOptions,
        AiChartBackground? effectiveBackground,
        string? standaloneIndicatorId,
        string styleName,
        int? lookbackBars,
        int defaultLookbackBars,
        ChartBackgroundSpec? effectiveBackgroundSpec,
        ChartImageSeriesMetadata? typedSeries,
        string? comparisonSeriesKey = null,
        string? horizontalLinesKey = null,
        bool overlayVolumeMA = false)
    {
        var specs = new (string Id, string Type, string Panel, IReadOnlyList<KeyValuePair<string, string>> Parameters, IReadOnlyList<string> SeriesNames)[drawnIndicators.Count];
        for (int i = 0; i < drawnIndicators.Count; i++)
        {
            DrawnIndicatorSpec d = drawnIndicators[i];
            specs[i] = (d.Id, d.Type, d.Panel, d.Parameters, d.SeriesNames);
        }

        return ChartStyleHashBuilder.ComputeFromResolved(
            snapshot,
            palette,
            includeHeader,
            includeVolume,
            includeHistogram,
            includeSavedDrawings,
            width,
            height,
            barCount,
            specs,
            legend,
            startDate,
            endDate,
            completeBarsOnly,
            layoutOptions,
            effectiveBackground,
            standaloneIndicatorId,
            styleName,
            themeModeOverride: null,
            lookbackBars,
            defaultLookbackBars,
            effectiveBackgroundSpec,
            typedSeries,
            comparisonSeriesKey,
            horizontalLinesKey,
            overlayVolumeMA);
    }

    private static void ValidateOverlayVolumeMARequest(
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        Dictionary<TimeFrame, IReadOnlyList<ChartBatchIndicatorInput>> indicatorsByTimeFrame)
    {
        if (!request.OverlayVolumeMA)
        {
            return;
        }

        const string param = "overlayVolumeMA";
        if (!AiChartVolumeLinePolicy.TryValidateOverlayCompatibility(
                request.IncludeVolume,
                request.ComparisonSeries is { Count: > 0 },
                ext.Preset,
                request.ExportIndicatorsSeparately,
                ext.ChartType,
                ext.SeriesType,
                out string? compatibilityError))
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, compatibilityError!, param);
        }

        foreach (TimeFrame tf in request.TimeFrames)
        {
            IReadOnlyList<ChartBatchIndicatorInput> tfIndicators = indicatorsByTimeFrame[tf];
            if (!AiChartVolumeLinePolicy.TryValidateOverlayOscillators(
                    request.OverlayCount,
                    tfIndicators.Count,
                    i => !tfIndicators[i].IsOverlay && AiChartVolumeLinePolicy.IsVolumeMovingAverage(tfIndicators[i].IndicatorTypeName),
                    i => AiChartVolumeLinePolicy.HasDisallowedVolumeInputOverrides(tfIndicators[i]),
                    out string? oscillatorError))
            {
                throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, oscillatorError!, param);
            }
        }
    }

    private static void ValidateHorizontalLinesRequest(
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        ChartBatchExportLimits limits)
    {
        if (request.HorizontalLines is null || request.HorizontalLines.Count == 0)
        {
            return;
        }

        IReadOnlyList<AiChartHorizontalLine> lines = request.HorizontalLines;
        if (lines.Count > limits.MaxImageHorizontalLines)
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.LimitExceeded,
                $"horizontalLines count {lines.Count} exceeds limit {limits.MaxImageHorizontalLines}.",
                "horizontalLines");
        }

        if (!AiChartHorizontalLineValidator.ValidateAll(
                lines,
                hasComparisonSeries: request.ComparisonSeries is { Count: > 0 },
                ext.SeriesType,
                ext.Normalization,
                ext.ChartType,
                PriceScaleType.Linear,
                hasRawPercent: false,
                hasManualBounds: false,
                out string? errorMessage))
        {
            throw new ChartBatchExportException(
                ChartBatchErrorCode.InvalidArgument,
                errorMessage!,
                "horizontalLines");
        }
    }

    private static string BuildComparisonSeriesStyleKey(
        IReadOnlyList<ComparisonResolvedItem> items,
        ChartNormalizationMode normalization)
    {
        var pairs = new (string CanonicalSymbol, ChartType ChartType)[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            pairs[i] = (items[i].CanonicalSymbol, items[i].ChartType);
        }

        return ComparisonMemberProjection.StyleKey(ChartStyleHashBuilder.BuildComparisonSeriesStyleKey(pairs, normalization),
            items.Select(m => (m.Color, m.Visible)));
    }

    private sealed class PlannedSlot(string symbol, string key, string? indicator)
    {
        public string Symbol { get; } = symbol;
        public string Key { get; } = key;
        public string? Indicator { get; } = indicator;
        public ChartExportWriteStatus? Terminal { get; set; }
        public string? ReasonCode { get; set; }
    }

    private static PlannedSlot[][] BuildSlotPlan(
        IReadOnlyList<(int UnitIndex, string RawSymbol, TimeFrame TimeFrame)> work,
        ChartBatchExportRequest request, ChartBatchExtensionOptions ext,
        IReadOnlyDictionary<TimeFrame, IReadOnlyList<ChartBatchIndicatorInput>> indicators,
        int requestedCount, bool includeMain, ChartNormalizationMode comparisonNorm, IChartBatchSymbolSnapshot snapshot)
    {
        var slots = new PlannedSlot[work.Count][];
        var names = new List<string>(requestedCount);
        string? comparisonHash = null;
        if (request.ComparisonSeries is { Count: > 0 } members)
        {
            var pairs = members.Select(m => (snapshot.Classify(m.RawSymbol).CanonicalSymbol, m.ChartType)).ToArray();
            string styleKey = ComparisonMemberProjection.StyleKey(ChartStyleHashBuilder.BuildComparisonSeriesStyleKey(pairs, comparisonNorm),
                members.Select(m => (m.Color, m.Visible)));
            comparisonHash = ContentHash.OfText(ComparisonMemberProjection.WithDrawingTarget(styleKey, request.SavedDrawingsTargetSymbol))[..8];
        }
        foreach (var unit in work)
        {
            string symbol = snapshot.Classify(unit.RawSymbol).CanonicalSymbol;
            if (comparisonHash is not null)
            {
                string file = ChartExportPathValidator.BuildComparisonChartPngFileName(
                    symbol, comparisonHash, unit.TimeFrame.ToString(), request.EndDate, request.FileNameSuffix);
                slots[unit.UnitIndex] = [new(symbol, BuildRelativeKey(request.ExportSubdir, file), null)];
                names.Add(file);
            }
            else
            {
                var plan = BuildPlannedTargets(symbol, unit.TimeFrame, request, ext, indicators[unit.TimeFrame], includeMain);
                var unitSlots = new PlannedSlot[plan.Count];
                for (int i = 0; i < plan.Count; i++)
                {
                    unitSlots[i] = new(symbol, BuildRelativeKey(request.ExportSubdir, plan[i].FileName), plan[i].StandaloneIndicatorId);
                    names.Add(plan[i].FileName);
                }
                slots[unit.UnitIndex] = unitSlots;
            }
        }
        if (names.Count != requestedCount)
            throw new ChartBatchExportException(ChartBatchErrorCode.InternalError, "Expanded output count does not match its validated size.");
        try { ChartExportPathValidator.ValidateNoFileNameCollisions(names); }
        catch (ArgumentException ex) { throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, ex.Message, "fileNameSuffix"); }
        return slots;
    }

    private static List<PlannedOutputTarget> BuildPlannedTargets(
        string symbol,
        TimeFrame timeFrame,
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        IReadOnlyList<ChartBatchIndicatorInput> indicatorRequests,
        bool includeMainChart)
    {
        string tfToken = timeFrame.ToString();
        var targets = new List<PlannedOutputTarget>();

        if (!request.ExportIndicatorsSeparately)
        {
            if (ext.SeriesType == AiChartPrimarySeriesType.None && indicatorRequests.Count == 1)
            {
                string indId = indicatorRequests[0].Id;
                string fileName = BuildStandaloneFileName(symbol, tfToken, indId, request.EndDate, request.FileNameSuffix);
                bool isOverlay = indicatorRequests[0].IsOverlay;
                targets.Add(new PlannedOutputTarget(
                    FileName: fileName,
                    StandaloneIndicatorId: indId,
                    SeriesTypeOverride: AiChartPrimarySeriesType.None,
                    YAxisScaleModeOverride: isOverlay ? ext.YAxisScaleMode : AiChartYAxisScaleMode.IndicatorAuto,
                    IncludeVolume: false,
                    IncludeSavedDrawings: false,
                    IndicatorIndices: new[] { 0 }));
                return targets;
            }

            string mainFile = BuildMainFileName(symbol, tfToken, request.EndDate, request.FileNameSuffix);
            int[] allIndices = new int[indicatorRequests.Count];
            for (int i = 0; i < indicatorRequests.Count; i++)
            {
                allIndices[i] = i;
            }

            targets.Add(new PlannedOutputTarget(
                FileName: mainFile,
                StandaloneIndicatorId: null,
                SeriesTypeOverride: null,
                YAxisScaleModeOverride: null,
                IncludeVolume: request.IncludeVolume,
                IncludeSavedDrawings: request.IncludeSavedDrawings,
                IndicatorIndices: allIndices));
            return targets;
        }

        if (includeMainChart)
        {
            string mainFile = BuildMainFileName(symbol, tfToken, request.EndDate, request.FileNameSuffix);
            targets.Add(new PlannedOutputTarget(
                FileName: mainFile,
                StandaloneIndicatorId: null,
                SeriesTypeOverride: null,
                YAxisScaleModeOverride: null,
                IncludeVolume: request.IncludeVolume,
                IncludeSavedDrawings: request.IncludeSavedDrawings,
                IndicatorIndices: Array.Empty<int>()));
        }

        for (int i = 0; i < indicatorRequests.Count; i++)
        {
            string indId = indicatorRequests[i].Id;
            bool isOverlay = indicatorRequests[i].IsOverlay && i < request.OverlayCount;
            string indFile = BuildStandaloneFileName(symbol, tfToken, indId, request.EndDate, request.FileNameSuffix);
            targets.Add(new PlannedOutputTarget(
                FileName: indFile,
                StandaloneIndicatorId: indId,
                SeriesTypeOverride: AiChartPrimarySeriesType.None,
                YAxisScaleModeOverride: isOverlay ? ext.YAxisScaleMode : AiChartYAxisScaleMode.IndicatorAuto,
                IncludeVolume: false,
                IncludeSavedDrawings: false,
                IndicatorIndices: new[] { i }));
        }

        return targets;
    }

    private static List<ChartExportManifestEntry> BuildUnitFailureEntries(
        string symbol,
        TimeFrame timeFrame,
        ChartBatchExportRequest request,
        ChartBatchExtensionOptions ext,
        IReadOnlyList<ChartBatchIndicatorInput> indicatorRequests,
        string styleName,
        string reasonCode,
        ChartDerivedFromEvidence? derivedFrom = null,
        string? missingReason = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (request.ComparisonSeries is { Count: > 0 })
        {
            string keyText = string.Join(",", request.ComparisonSeries.Select(item => $"{item.RawSymbol}:{item.ChartType}"));
            string hash8 = ContentHash.OfText(keyText)[..8];
            string cmpFile = ChartExportPathValidator.BuildComparisonChartPngFileName(
                symbol,
                hash8,
                timeFrame.ToString(),
                request.EndDate,
                request.FileNameSuffix);
            return new List<ChartExportManifestEntry>
            {
                new ChartExportManifestEntry
                {
                    RelativeKey = BuildRelativeKey(request.ExportSubdir, cmpFile),
                    Symbol = symbol,
                    Status = FileChartExportWriteGateway.StatusFailed,
                    Reason = reasonCode,
                    Timeframe = timeFrame.ToString(),
                    Style = styleName,
                    IndicatorId = null,
                    BytesWritten = 0,
                    UpdatedAtUtc = now,
                    PriceAdjustment = ChartPriceAdjustmentEvidence.Unknown,
                    DerivedFrom = derivedFrom,
                    RenderConditions = null,
                    MissingReason = missingReason,
                },
            };
        }

        bool includeMainChart = !request.ExportIndicatorsSeparately || ext.SeriesType != AiChartPrimarySeriesType.None;
        List<PlannedOutputTarget> targets = BuildPlannedTargets(symbol, timeFrame, request, ext, indicatorRequests, includeMainChart);
        var entries = new List<ChartExportManifestEntry>(targets.Count);
        bool hasDataFact = derivedFrom is not null || missingReason is not null;
        for (int i = 0; i < targets.Count; i++)
        {
            entries.Add(new ChartExportManifestEntry
            {
                RelativeKey = BuildRelativeKey(request.ExportSubdir, targets[i].FileName),
                Symbol = symbol,
                Status = FileChartExportWriteGateway.StatusFailed,
                Reason = reasonCode,
                Timeframe = timeFrame.ToString(),
                Style = styleName,
                IndicatorId = targets[i].StandaloneIndicatorId,
                BytesWritten = 0,
                UpdatedAtUtc = now,
                PriceAdjustment = hasDataFact ? ChartPriceAdjustmentEvidence.Unknown : null,
                DerivedFrom = derivedFrom,
                RenderConditions = null,
                MissingReason = missingReason,
            });
        }

        return entries;
    }

    private static string BuildMainFileName(string symbol, string timeFrameToken, DateOnly? endDate, string? fileNameSuffix)
    {
        try
        {
            return ChartExportPathValidator.BuildChartPngFileName(symbol, timeFrameToken, endDate, fileNameSuffix);
        }
        catch (ArgumentException ex)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, ex.Message, "fileNameSuffix");
        }
    }

    private static string BuildStandaloneFileName(string symbol, string timeFrameToken, string indicatorId, DateOnly? endDate, string? fileNameSuffix)
    {
        try
        {
            return ChartExportPathValidator.BuildStandaloneIndicatorPngFileName(symbol, timeFrameToken, indicatorId, endDate, fileNameSuffix);
        }
        catch (ArgumentException ex)
        {
            throw new ChartBatchExportException(ChartBatchErrorCode.InvalidArgument, ex.Message, "id");
        }
    }

    private static string BuildRelativeKey(string? exportSubdir, string fileName)
        => string.IsNullOrWhiteSpace(exportSubdir)
            ? fileName
            : $"{exportSubdir.Trim('/').Replace('\\', '/')}/{fileName}";

    private static string MapWriteStatusString(ChartExportWriteStatus status) => status switch
    {
        ChartExportWriteStatus.Succeeded => FileChartExportWriteGateway.StatusSucceeded,
        ChartExportWriteStatus.Skipped => FileChartExportWriteGateway.StatusSkipped,
        _ => FileChartExportWriteGateway.StatusFailed,
    };

    private static ChartBatchErrorCode MapComparisonErrorCode(string errCode) => errCode switch
    {
        ComparisonRenderContract.NoComparableSeriesCode => ChartBatchErrorCode.NoComparableSeries,
        ComparisonRenderContract.IncompatibleAxisCode => ChartBatchErrorCode.IncompatibleAxisKind,
        _ => ChartBatchErrorCode.DataUnavailable,
    };

    private static ChartBatchErrorCode MapRenderErrorCode(string errorCode) => errorCode switch
    {
        ChartTypeSeriesBuilder.LimitExceededCode => ChartBatchErrorCode.LimitExceeded,
        ComparisonRenderContract.NoComparableSeriesCode => ChartBatchErrorCode.NoComparableSeries,
        ComparisonRenderContract.IncompatibleAxisCode => ChartBatchErrorCode.IncompatibleAxisKind,
        AiChartRenderException.InsufficientBarsCode => ChartBatchErrorCode.InsufficientMarketData,
        AiChartRenderException.InvalidBaseValueCode => ChartBatchErrorCode.InsufficientMarketData,
        AiChartRenderException.IndicatorAllNullCode => ChartBatchErrorCode.InsufficientMarketData,
        _ => ChartBatchErrorCode.InvalidArgument,
    };

    private static void RecordFailure(
        List<ChartBatchFailureSample> failures,
        object failuresLock,
        ref int totalFailures,
        ChartBatchFailureSample sample)
    {
        lock (failuresLock)
        {
            totalFailures++;
            if (failures.Count < ChartBatchExportLimits.MaxFailureSamples)
            {
                failures.Add(sample);
            }
        }
    }

    private static void AddUniqueWarnings(List<string> target, IReadOnlyList<string>? source, Func<string, string> sanitize)
    {
        if (source is null)
        {
            return;
        }

        for (int i = 0; i < source.Count; i++)
        {
            string clean = sanitize(source[i]);
            if (!string.IsNullOrWhiteSpace(clean) && !target.Contains(clean, StringComparer.Ordinal))
            {
                target.Add(clean);
            }
        }
    }

    private sealed class CausalComparisonSource(
        IChartBatchCandleLoader loader,
        string primary,
        IReadOnlyList<CandleData> data,
        int causalCount,
        DateOnly? endDate,
        bool completeBarsOnly,
        CancellationToken token) : IDataService
    {
        public async Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        {
            token.ThrowIfCancellationRequested();
            if (string.Equals(symbol, primary, StringComparison.OrdinalIgnoreCase))
            {
                return new ComparisonSourcePrefix(data, causalCount);
            }

            ChartBatchCandleWindow result = await loader.LoadInRangeAsync(
                symbol,
                timeFrame,
                startDate: null,
                endDate: endDate ?? DateOnly.FromDateTime(data[causalCount - 1].Timestamp),
                barCount: null,
                loadCount: count,
                effectiveMaxBars: count,
                explicitLookback: false,
                completeBarsOnly: completeBarsOnly,
                cancellationToken: token).ConfigureAwait(false);
            return result.LoadedBars;
        }
    }

    private sealed class ComparisonSourcePrefix(IReadOnlyList<CandleData> source, int count) : IReadOnlyList<CandleData>
    {
        public int Count => count;
        public CandleData this[int index] => (uint)index < (uint)count ? source[index] : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<CandleData> GetEnumerator()
        {
            for (int i = 0; i < count; i++)
            {
                yield return source[i];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed record ComparisonResolvedItem(
        string RawSymbol,
        string CanonicalSymbol,
        ChartType ChartType,
        ResolvedChartRenderSpec ChartSpec,
        bool IsRegistered,
        string? Color,
        bool Visible);

    private sealed record DrawnIndicatorSpec(
        string Id,
        string Type,
        string Panel,
        IReadOnlyList<KeyValuePair<string, string>> Parameters,
        IReadOnlyList<string> SeriesNames);

    private sealed record PlannedOutputTarget(
        string FileName,
        string? StandaloneIndicatorId,
        AiChartPrimarySeriesType? SeriesTypeOverride,
        AiChartYAxisScaleMode? YAxisScaleModeOverride,
        bool IncludeVolume,
        bool IncludeSavedDrawings,
        IReadOnlyList<int> IndicatorIndices);

    private sealed record WorkItemOutcome(
        ChartExportWriteStatus Status,
        ChartExportManifestEntry ManifestEntry,
        string? StyleHash,
        ChartBatchFailureSample? Failure,
        IReadOnlyList<string> Warnings,
        string? TypedRow = null);

    private sealed class TypedReplyBudget(long ceiling)
    {
        private long _used;

        public Lease Take(string row)
        {
            long bytes = Encoding.UTF8.GetByteCount(row)
                + System.Text.Json.JsonEncodedText.Encode(row).EncodedUtf8Bytes.Length + 2L;
            while (true)
            {
                long current = Interlocked.Read(ref _used);
                if (bytes > ceiling - current)
                {
                    throw new AiChartRenderException(
                        ChartTypeSeriesBuilder.LimitExceededCode,
                        "Typed batch mappings exceed the existing response budget.");
                }

                if (Interlocked.CompareExchange(ref _used, current + bytes, current) == current)
                {
                    return new Lease(this, bytes);
                }
            }
        }

        public sealed class Lease(TypedReplyBudget owner, long bytes) : IDisposable
        {
            private long _uncommitted = bytes;
            public void Commit() => Interlocked.Exchange(ref _uncommitted, 0);
            public void Dispose() => Interlocked.Add(ref owner._used, -Interlocked.Exchange(ref _uncommitted, 0));
        }
    }
}
