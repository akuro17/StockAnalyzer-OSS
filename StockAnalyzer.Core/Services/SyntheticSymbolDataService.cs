using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Decorator for <see cref="IDataService"/> that transparently intercepts synthetic custom formula symbols
/// (e.g. 7203-T / 7267-T, 7203-T - 7267-T, AAPL + MSFT, AAPL * MSFT) and calculates synthetic OHLCV candles on the fly
/// without ever persisting them to disk.
/// </summary>
public sealed class SyntheticSymbolDataService : IDataService, IDataReadStatusSource
{
    private readonly IDataService _inner;
    private readonly IComparisonDataAligner _aligner;
    private readonly bool _hasCustomAligner;
    private readonly ILogger<SyntheticSymbolDataService> _logger;
    private readonly ISymbolLookupSnapshotProvider? _snapshotProvider;
    private readonly IOhlcQuarantineStore? _quarantineStore;

    public SyntheticSymbolDataService(
        IDataService inner,
        IComparisonDataAligner? aligner = null,
        ILogger<SyntheticSymbolDataService>? logger = null,
        ISymbolLookupSnapshotProvider? snapshotProvider = null,
        IOhlcQuarantineStore? quarantineStore = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _hasCustomAligner = aligner is not null && aligner.GetType() != typeof(ComparisonDataAligner);
        _aligner = aligner ?? ComparisonDataAligner.CreateStrict(inner);
        _logger = logger ?? NullLogger<SyntheticSymbolDataService>.Instance;
        _snapshotProvider = snapshotProvider;
        _quarantineStore = quarantineStore;
    }

    private async Task ThrowIfSyntheticLegsQuarantinedAsync(SyntheticSymbolExpression expr, CancellationToken cancellationToken)
    {
        if (_quarantineStore is null)
        {
            return;
        }

        await _quarantineStore.ThrowIfQuarantinedAsync(expr.LeftSymbol, cancellationToken).ConfigureAwait(false);
        await _quarantineStore.ThrowIfQuarantinedAsync(expr.RightSymbol, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        => LoadCandlesAsync(symbol, timeFrame, count, includePartialBar: true, CancellationToken.None);

    private async ValueTask<(bool IsSynthetic, string TargetSymbol, SyntheticSymbolExpression Expression)> ResolveSymbolAsync(
        string symbol,
        CancellationToken cancellationToken)
    {
        if (SymbolLookupSnapshot.IsAmbiguousHyphenatedCandidate(symbol))
        {
            SymbolLookupSnapshot? snapshot = SymbolLookupSnapshotScope.Current;
            if (snapshot is null && _snapshotProvider is not null)
            {
                snapshot = await _snapshotProvider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            }

            if (snapshot is not null)
            {
                SymbolClassification classification = snapshot.Classify(symbol);
                if (classification.Kind == SymbolClassificationKind.Synthetic && classification.ParsedExpression is { } parsed)
                {
                    return (true, classification.CanonicalSymbol, parsed);
                }

                return (false, classification.IsLiteral ? classification.CanonicalSymbol : symbol, default);
            }
        }

        if (SyntheticSymbolParser.TryParse(symbol, out var expr))
        {
            return (true, expr.CanonicalExpression, expr);
        }

        return (false, symbol, default);
    }

    public async Task<IReadOnlyList<CandleData>> LoadCandlesAsync(
        string symbol,
        TimeFrame timeFrame,
        int count,
        bool includePartialBar,
        CancellationToken cancellationToken = default)
    {
        (bool isSynthetic, string targetSymbol, SyntheticSymbolExpression expr) =
            await ResolveSymbolAsync(symbol, cancellationToken).ConfigureAwait(false);
        if (!isSynthetic)
        {
            return await _inner.LoadCandlesAsync(targetSymbol, timeFrame, count, includePartialBar, cancellationToken).ConfigureAwait(false);
        }

        if (!expr.IsOperatorSupported)
        {
            _logger.LogWarning("Synthetic symbol '{Symbol}' uses unsupported operator '{OperatorChar}'. Returning empty candles.", symbol, expr.OperatorChar);
            return Array.Empty<CandleData>();
        }

        await ThrowIfSyntheticLegsQuarantinedAsync(expr, cancellationToken).ConfigureAwait(false);

        if (expr.Operation == MathUtils.SeriesOperation.Multiply)
        {
            SyntheticCandleComputationResult multiplyResult = await LoadMultiplyWithDiagnosticsAsync(
                expr,
                timeFrame,
                count,
                endDate: null,
                includePartialBar,
                cancellationToken).ConfigureAwait(false);
            return multiplyResult.Candles;
        }

        try
        {
            if (timeFrame == TimeFrame.D1)
            {
                var aligned = await AlignSyntheticAsync(
                    expr.LeftSymbol,
                    expr.RightSymbol,
                    TimeFrame.D1,
                    count,
                    cancellationToken).ConfigureAwait(false);

                var computed = SyntheticCandleCalculator.ComputeCandles(aligned, expr);
                if (count > 0 && computed.Count > count)
                {
                    return computed.TakeLast(count).ToArray();
                }
                return computed;
            }

            if (TimeFrameAggregator.IsPeriodFrame(timeFrame))
            {
                // For weekly/monthly, align daily candles first, compute synthetic daily candles,
                // and aggregate to weekly/monthly using AggregateToPeriodStart.
                int dailyFetchCount;
                if (count <= 0)
                {
                    dailyFetchCount = 0;
                }
                else if (timeFrame == TimeFrame.W1)
                {
                    int safeCount = Math.Min(count, 50000);
                    dailyFetchCount = Math.Max(safeCount * 7 + 14, 100);
                }
                else
                {
                    // MN1
                    int safeCount = Math.Min(count, 20000);
                    dailyFetchCount = Math.Max(safeCount * 25 + 35, 100);
                }

                var dailyAligned = await AlignSyntheticAsync(
                    expr.LeftSymbol,
                    expr.RightSymbol,
                    TimeFrame.D1,
                    dailyFetchCount,
                    cancellationToken).ConfigureAwait(false);

                var syntheticDaily = SyntheticCandleCalculator.ComputeCandles(dailyAligned, expr);
                if (syntheticDaily.Count > 0)
                {
                    var aggregated = TimeFrameAggregator.AggregateToPeriodStart(syntheticDaily, timeFrame);
                    var resultList = aggregated.ToList();

                    if (!includePartialBar && syntheticDaily.Count > 0)
                    {
                        DateTime refDate = syntheticDaily[^1].Timestamp.Date;
                        while (resultList.Count > 0 && TimeFrameAggregator.IsPartialPeriod(resultList[^1].Timestamp, timeFrame, refDate))
                        {
                            resultList.RemoveAt(resultList.Count - 1);
                        }
                    }

                    if (count > 0 && resultList.Count > count)
                    {
                        return resultList.TakeLast(count).ToArray();
                    }
                    return resultList;
                }

                // Fallback for environments or tests where only period frames (W1/MN1) are present
                var periodAligned = await AlignSyntheticAsync(
                    expr.LeftSymbol,
                    expr.RightSymbol,
                    timeFrame,
                    count,
                    cancellationToken).ConfigureAwait(false);

                var syntheticPeriod = SyntheticCandleCalculator.ComputeCandles(periodAligned, expr);
                if (count > 0 && syntheticPeriod.Count > count)
                {
                    return syntheticPeriod.TakeLast(count).ToArray();
                }
                return syntheticPeriod;
            }

            // Intraday or other timeframes: align directly
            var directAligned = await AlignSyntheticAsync(
                expr.LeftSymbol,
                expr.RightSymbol,
                timeFrame,
                count,
                cancellationToken).ConfigureAwait(false);

            var directComputed = SyntheticCandleCalculator.ComputeCandles(directAligned, expr);
            if (count > 0 && directComputed.Count > count)
            {
                return directComputed.TakeLast(count).ToArray();
            }
            return directComputed;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OhlcQuarantinedSymbolException)
        {
            throw;
        }
        catch (QuarantineManifestCorruptException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load/compute candles for synthetic symbol '{Symbol}'. Returning empty candles.", symbol);
            return Array.Empty<CandleData>();
        }
    }

    /// <summary>
    /// Evaluates candles together with structured quality, alignment, and leg-availability diagnostics.
    /// When <paramref name="endDate"/> is supplied, constituent legs are clipped before alignment so future bars
    /// cannot influence aligned timestamps, quality counts, or inclusion gates.
    /// </summary>
    public async Task<SyntheticCandleComputationResult> LoadCandlesWithDiagnosticsAsync(
        string symbol,
        TimeFrame timeFrame,
        int count,
        DateOnly? endDate = null,
        bool includePartialBar = true,
        CancellationToken cancellationToken = default)
    {
        (bool isSynthetic, string targetSymbol, SyntheticSymbolExpression expr) =
            await ResolveSymbolAsync(symbol, cancellationToken).ConfigureAwait(false);
        if (!isSynthetic)
        {
            IReadOnlyList<CandleData> raw = await _inner.LoadCandlesAsync(targetSymbol, timeFrame, endDate.HasValue ? 0 : count, includePartialBar, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<CandleData> finalBars = endDate.HasValue ? AsOfCandleWindow.CutAt(raw, endDate.Value) : raw;
            if (count > 0 && finalBars.Count > count)
            {
                finalBars = finalBars.TakeLast(count).ToArray();
            }

            return new SyntheticCandleComputationResult(
                finalBars,
                finalBars.Count > 0 ? SyntheticCandleStatus.Succeeded : (endDate.HasValue && raw.Count > 0 ? SyntheticCandleStatus.AsOfNoBars : SyntheticCandleStatus.ConstituentMissing),
                finalBars.Count,
                finalBars.Count,
                0,
                0,
                0,
                targetSymbol,
                raw.Count > 0 ? DateOnly.FromDateTime(raw[^1].Timestamp) : null,
                null);
        }

        if (!expr.IsOperatorSupported)
        {
            return new SyntheticCandleComputationResult(
                Array.Empty<CandleData>(),
                SyntheticCandleStatus.UnsupportedOperator,
                0, 0, 0, 0, 0, null, null, null);
        }

        await ThrowIfSyntheticLegsQuarantinedAsync(expr, cancellationToken).ConfigureAwait(false);

        if (expr.Operation == MathUtils.SeriesOperation.Multiply)
        {
            return await LoadMultiplyWithDiagnosticsAsync(expr, timeFrame, count, endDate, includePartialBar, cancellationToken).ConfigureAwait(false);
        }

        if (!_hasCustomAligner && _inner is IDataReadStatusSource statusSource)
        {
            DataReadResult leftRead = await statusSource.LoadCandlesWithStatusAsync(expr.LeftSymbol, TimeFrame.D1, 0, cancellationToken).ConfigureAwait(false);
            DataReadResult rightRead = await statusSource.LoadCandlesWithStatusAsync(expr.RightSymbol, TimeFrame.D1, 0, cancellationToken).ConfigureAwait(false);

            if (leftRead.Status == DataReadStatus.Unreadable || rightRead.Status == DataReadStatus.Unreadable)
            {
                return new SyntheticCandleComputationResult(
                    Array.Empty<CandleData>(),
                    SyntheticCandleStatus.ConstituentUnreadable,
                    0, 0, 0, 0, 0, null, null, null);
            }

            IReadOnlyList<CandleData> leftD1 = endDate.HasValue ? AsOfCandleWindow.CutAt(leftRead.Candles, endDate.Value) : leftRead.Candles;
            IReadOnlyList<CandleData> rightD1 = endDate.HasValue ? AsOfCandleWindow.CutAt(rightRead.Candles, endDate.Value) : rightRead.Candles;

            DateOnly? leftLatest = leftD1.Count > 0 ? DateOnly.FromDateTime(leftD1[^1].Timestamp) : null;
            DateOnly? rightLatest = rightD1.Count > 0 ? DateOnly.FromDateTime(rightD1[^1].Timestamp) : null;

            if (leftRead.Status == DataReadStatus.FileMissing || leftRead.Candles.Count == 0 ||
                rightRead.Status == DataReadStatus.FileMissing || rightRead.Candles.Count == 0)
            {
                return new SyntheticCandleComputationResult(
                    Array.Empty<CandleData>(),
                    SyntheticCandleStatus.ConstituentMissing,
                    0, 0, 0, 0, 0, null, leftLatest, rightLatest);
            }

            if (leftD1.Count == 0 || rightD1.Count == 0)
            {
                return new SyntheticCandleComputationResult(
                    Array.Empty<CandleData>(),
                    SyntheticCandleStatus.AsOfNoBars,
                    0, 0, 0, 0, 0, null, leftLatest, rightLatest);
            }

            var memoryInner = new PreloadedLegDataService(expr.LeftSymbol, leftD1, expr.RightSymbol, rightD1);
            var strictMemoryAligner = ComparisonDataAligner.CreateStrict(memoryInner);
            (ComparisonAlignedData? aligned, string? adoptedPrimary) =
                await AlignWithFallbackTimelineAsync(strictMemoryAligner, expr.LeftSymbol, expr.RightSymbol, TimeFrame.D1, 0, cancellationToken).ConfigureAwait(false);

            if (aligned is null ||
                aligned.Timestamps.Length == 0 ||
                !aligned.Series.ContainsKey(expr.LeftSymbol) ||
                !aligned.Series.ContainsKey(expr.RightSymbol))
            {
                return new SyntheticCandleComputationResult(
                    Array.Empty<CandleData>(),
                    SyntheticCandleStatus.StrictAlignmentEmpty,
                    0, 0, 0, 0, 0, adoptedPrimary, leftLatest, rightLatest);
            }

            IReadOnlyList<CandleData> dailyComputed = SyntheticCandleCalculator.ComputeCandles(aligned, expr);
            IReadOnlyList<CandleData> finalBars = timeFrame == TimeFrame.D1
                ? (count > 0 && dailyComputed.Count > count ? dailyComputed.TakeLast(count).ToArray() : dailyComputed)
                : AsOfCandleWindow.BuildFromCut(dailyComputed, endDate.HasValue ? timeFrame : timeFrame, count);
            if (!includePartialBar && TimeFrameAggregator.IsPeriodFrame(timeFrame) && dailyComputed.Count > 0 && finalBars.Count > 0)
            {
                DateTime refDate = dailyComputed[^1].Timestamp.Date;
                var list = finalBars.ToList();
                while (list.Count > 0 && TimeFrameAggregator.IsPartialPeriod(list[^1].Timestamp, timeFrame, refDate))
                {
                    list.RemoveAt(list.Count - 1);
                }

                finalBars = list;
            }

            return new SyntheticCandleComputationResult(
                finalBars,
                finalBars.Count > 0 ? SyntheticCandleStatus.Succeeded : SyntheticCandleStatus.StrictAlignmentEmpty,
                aligned.Timestamps.Length,
                dailyComputed.Count,
                0,
                0,
                0,
                adoptedPrimary,
                leftLatest,
                rightLatest);
        }

        IReadOnlyList<CandleData> loaded = endDate.HasValue
            ? AsOfCandleWindow.Build(
                await LoadCandlesAsync(expr.CanonicalExpression, TimeFrame.D1, 0, includePartialBar: true, cancellationToken).ConfigureAwait(false),
                endDate.Value,
                timeFrame,
                count)
            : await LoadCandlesAsync(expr.CanonicalExpression, timeFrame, count, includePartialBar, cancellationToken).ConfigureAwait(false);

        return new SyntheticCandleComputationResult(
            loaded,
            loaded.Count > 0 ? SyntheticCandleStatus.Succeeded : SyntheticCandleStatus.StrictAlignmentEmpty,
            loaded.Count,
            loaded.Count,
            0,
            0,
            0,
            expr.LeftSymbol,
            null,
            null);
    }

    private async Task<SyntheticCandleComputationResult> LoadMultiplyWithDiagnosticsAsync(
        SyntheticSymbolExpression expr,
        TimeFrame timeFrame,
        int count,
        DateOnly? endDate,
        bool includePartialBar,
        CancellationToken cancellationToken)
    {
        bool isPeriodFrame = TimeFrameAggregator.IsPeriodFrame(timeFrame);
        bool computeFromDaily = timeFrame == TimeFrame.D1 || isPeriodFrame;
        TimeFrame alignFrame = computeFromDaily ? TimeFrame.D1 : timeFrame;
        int fetchCount;
        if (endDate.HasValue || count <= 0 || !_hasCustomAligner)
        {
            fetchCount = 0;
        }
        else if (timeFrame == TimeFrame.W1)
        {
            int safeCount = Math.Min(count, 50000);
            fetchCount = Math.Max(safeCount * 7 + 14, 100);
        }
        else if (timeFrame == TimeFrame.MN1)
        {
            int safeCount = Math.Min(count, 20000);
            fetchCount = Math.Max(safeCount * 25 + 35, 100);
        }
        else
        {
            fetchCount = count;
        }

        IReadOnlyList<CandleData>? leftCandles = null;
        IReadOnlyList<CandleData>? rightCandles = null;
        DateOnly? leftLatest = null;
        DateOnly? rightLatest = null;
        ComparisonAlignedData? aligned = null;
        string? adoptedPrimary = null;

        if (!_hasCustomAligner && _inner is IDataReadStatusSource statusSource)
        {
            DataReadResult leftRead = await statusSource.LoadCandlesWithStatusAsync(expr.LeftSymbol, alignFrame, fetchCount, cancellationToken).ConfigureAwait(false);
            DataReadResult rightRead = await statusSource.LoadCandlesWithStatusAsync(expr.RightSymbol, alignFrame, fetchCount, cancellationToken).ConfigureAwait(false);

            if (leftRead.Status == DataReadStatus.Unreadable || rightRead.Status == DataReadStatus.Unreadable)
            {
                return new SyntheticCandleComputationResult(
                    Array.Empty<CandleData>(),
                    SyntheticCandleStatus.ConstituentUnreadable,
                    0, 0, 0, 0, 0, null, null, null);
            }

            leftCandles = endDate.HasValue ? AsOfCandleWindow.CutAt(leftRead.Candles, endDate.Value) : leftRead.Candles;
            rightCandles = endDate.HasValue ? AsOfCandleWindow.CutAt(rightRead.Candles, endDate.Value) : rightRead.Candles;

            leftLatest = leftCandles.Count > 0 ? DateOnly.FromDateTime(leftCandles[^1].Timestamp) : null;
            rightLatest = rightCandles.Count > 0 ? DateOnly.FromDateTime(rightCandles[^1].Timestamp) : null;

            if (leftRead.Status == DataReadStatus.FileMissing || leftRead.Candles.Count == 0 ||
                rightRead.Status == DataReadStatus.FileMissing || rightRead.Candles.Count == 0)
            {
                return new SyntheticCandleComputationResult(
                    Array.Empty<CandleData>(),
                    SyntheticCandleStatus.ConstituentMissing,
                    0, 0, 0, 0, 0, null, leftLatest, rightLatest);
            }

            if (leftCandles.Count == 0 || rightCandles.Count == 0)
            {
                return new SyntheticCandleComputationResult(
                    Array.Empty<CandleData>(),
                    SyntheticCandleStatus.AsOfNoBars,
                    0, 0, 0, 0, 0, null, leftLatest, rightLatest);
            }

            var memoryInner = new PreloadedLegDataService(expr.LeftSymbol, leftCandles, expr.RightSymbol, rightCandles);
            var strictMemoryAligner = ComparisonDataAligner.CreateStrict(memoryInner);
            (aligned, adoptedPrimary) = await AlignWithFallbackTimelineAsync(strictMemoryAligner, expr.LeftSymbol, expr.RightSymbol, alignFrame, fetchCount, cancellationToken).ConfigureAwait(false);
        }
        else if (!_hasCustomAligner)
        {
            IReadOnlyList<CandleData> rawLeft = await _inner.LoadCandlesAsync(expr.LeftSymbol, alignFrame, fetchCount, includePartialBar: true, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<CandleData> rawRight = await _inner.LoadCandlesAsync(expr.RightSymbol, alignFrame, fetchCount, includePartialBar: true, cancellationToken).ConfigureAwait(false);
            leftCandles = endDate.HasValue ? AsOfCandleWindow.CutAt(rawLeft, endDate.Value) : rawLeft;
            rightCandles = endDate.HasValue ? AsOfCandleWindow.CutAt(rawRight, endDate.Value) : rawRight;

            leftLatest = leftCandles.Count > 0 ? DateOnly.FromDateTime(leftCandles[^1].Timestamp) : null;
            rightLatest = rightCandles.Count > 0 ? DateOnly.FromDateTime(rightCandles[^1].Timestamp) : null;

            if (rawLeft.Count == 0 || rawRight.Count == 0)
            {
                return new SyntheticCandleComputationResult(
                    Array.Empty<CandleData>(),
                    SyntheticCandleStatus.ConstituentMissing,
                    0, 0, 0, 0, 0, null, leftLatest, rightLatest);
            }

            if (leftCandles.Count == 0 || rightCandles.Count == 0)
            {
                return new SyntheticCandleComputationResult(
                    Array.Empty<CandleData>(),
                    SyntheticCandleStatus.AsOfNoBars,
                    0, 0, 0, 0, 0, null, leftLatest, rightLatest);
            }

            var memoryInner = new PreloadedLegDataService(expr.LeftSymbol, leftCandles, expr.RightSymbol, rightCandles);
            var strictMemoryAligner = ComparisonDataAligner.CreateStrict(memoryInner);
            (aligned, adoptedPrimary) = await AlignWithFallbackTimelineAsync(strictMemoryAligner, expr.LeftSymbol, expr.RightSymbol, alignFrame, fetchCount, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // Custom IComparisonDataAligner (primarily unit-test doubles): invoke it directly without extra _inner calls.
            (aligned, adoptedPrimary) = await AlignWithFallbackTimelineAsync(_aligner, expr.LeftSymbol, expr.RightSymbol, alignFrame, fetchCount, cancellationToken).ConfigureAwait(false);
            if (aligned is not null && endDate.HasValue)
            {
                DateTime cutoff = endDate.Value.ToDateTime(TimeOnly.MaxValue);
                var keepIndices = new List<int>(aligned.Timestamps.Length);
                for (int i = 0; i < aligned.Timestamps.Length; i++)
                {
                    if (aligned.Timestamps[i] <= cutoff)
                    {
                        keepIndices.Add(i);
                    }
                }

                if (keepIndices.Count == 0)
                {
                    return new SyntheticCandleComputationResult(
                        Array.Empty<CandleData>(),
                        SyntheticCandleStatus.AsOfNoBars,
                        0, 0, 0, 0, 0, adoptedPrimary, null, null);
                }

                DateTime[] cutTs = keepIndices.Select(idx => aligned.Timestamps[idx]).ToArray();
                var cutSeries = new Dictionary<string, CandleData?[]>(aligned.Series.Count);
                foreach (var kv in aligned.Series)
                {
                    cutSeries[kv.Key] = keepIndices.Select(idx => idx < kv.Value.Length ? kv.Value[idx] : null).ToArray();
                }

                aligned = new ComparisonAlignedData(aligned.PrimarySymbol, cutTs, cutSeries, aligned.Warnings);
            }
        }

        if (aligned is null ||
            aligned.Timestamps.Length == 0 ||
            !aligned.Series.ContainsKey(expr.LeftSymbol) ||
            !aligned.Series.ContainsKey(expr.RightSymbol))
        {
            SyntheticCandleStatus emptyStatus = HasCommonTimestamp(leftCandles, rightCandles)
                ? SyntheticCandleStatus.QualityThresholdRejected
                : SyntheticCandleStatus.StrictAlignmentEmpty;

            return new SyntheticCandleComputationResult(
                Array.Empty<CandleData>(),
                emptyStatus,
                aligned?.Timestamps.Length ?? leftCandles?.Count ?? 0,
                0,
                0,
                0,
                0,
                adoptedPrimary,
                leftLatest,
                rightLatest);
        }

        SyntheticCandleComputationResult dailyComputed = SyntheticCandleCalculator.ComputeCandlesWithDiagnostics(
            aligned,
            expr,
            adoptedPrimary,
            leftLatest,
            rightLatest);

        if (dailyComputed.Status != SyntheticCandleStatus.Succeeded || dailyComputed.Candles.Count == 0)
        {
            // Never fall back to stored period bars for '*' when daily computation failed or was quality-rejected.
            return dailyComputed;
        }

        IReadOnlyList<CandleData> resultCandles = dailyComputed.Candles;
        if (isPeriodFrame)
        {
            var aggregated = TimeFrameAggregator.AggregateToPeriodStart(resultCandles, timeFrame).ToList();
            if (!includePartialBar && resultCandles.Count > 0)
            {
                DateTime refDate = resultCandles[^1].Timestamp.Date;
                while (aggregated.Count > 0 && TimeFrameAggregator.IsPartialPeriod(aggregated[^1].Timestamp, timeFrame, refDate))
                {
                    aggregated.RemoveAt(aggregated.Count - 1);
                }
            }

            resultCandles = aggregated;
        }

        if (count > 0 && resultCandles.Count > count)
        {
            resultCandles = resultCandles.TakeLast(count).ToArray();
        }

        return dailyComputed with { Candles = resultCandles };
    }

    private static async Task<(ComparisonAlignedData? Aligned, string? AdoptedPrimary)> AlignWithFallbackTimelineAsync(
        IComparisonDataAligner aligner,
        string leftSymbol,
        string rightSymbol,
        TimeFrame timeFrame,
        int count,
        CancellationToken cancellationToken)
    {
        try
        {
            ComparisonAlignedData aligned = await aligner.AlignAsync(
                leftSymbol,
                new[] { rightSymbol },
                timeFrame,
                count,
                cancellationToken).ConfigureAwait(false);

            if (aligned.Series.ContainsKey(leftSymbol) && aligned.Series.ContainsKey(rightSymbol))
            {
                return (aligned, leftSymbol);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            // Primary leg missing/empty or rejected before alignment.
        }

        try
        {
            ComparisonAlignedData reverseAligned = await aligner.AlignAsync(
                rightSymbol,
                new[] { leftSymbol },
                timeFrame,
                count,
                cancellationToken).ConfigureAwait(false);

            if (reverseAligned.Series.ContainsKey(leftSymbol) && reverseAligned.Series.ContainsKey(rightSymbol))
            {
                return (reverseAligned, rightSymbol);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            // Secondary leg also could not form an aligned series.
        }

        return (null, null);
    }

    private static bool HasCommonTimestamp(IReadOnlyList<CandleData>? left, IReadOnlyList<CandleData>? right)
    {
        if (left is null || right is null || left.Count == 0 || right.Count == 0)
        {
            return false;
        }

        var leftTimestamps = new HashSet<DateTime>(left.Count);
        for (int i = 0; i < left.Count; i++)
        {
            leftTimestamps.Add(left[i].Timestamp);
        }

        for (int i = 0; i < right.Count; i++)
        {
            if (leftTimestamps.Contains(right[i].Timestamp))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class PreloadedLegDataService : IDataService
    {
        private readonly string _leftSymbol;
        private readonly IReadOnlyList<CandleData> _leftCandles;
        private readonly string _rightSymbol;
        private readonly IReadOnlyList<CandleData> _rightCandles;

        public PreloadedLegDataService(
            string leftSymbol,
            IReadOnlyList<CandleData> leftCandles,
            string rightSymbol,
            IReadOnlyList<CandleData> rightCandles)
        {
            _leftSymbol = leftSymbol;
            _leftCandles = leftCandles;
            _rightSymbol = rightSymbol;
            _rightCandles = rightCandles;
        }

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        {
            if (string.Equals(symbol, _leftSymbol, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(_leftCandles);
            }

            if (string.Equals(symbol, _rightSymbol, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(_rightCandles);
            }

            return Task.FromResult<IReadOnlyList<CandleData>>(Array.Empty<CandleData>());
        }
    }

    private async Task<ComparisonAlignedData> AlignSyntheticAsync(
        string leftSymbol,
        string rightSymbol,
        TimeFrame timeFrame,
        int count,
        CancellationToken cancellationToken)
    {
        var aligned = await _aligner.AlignAsync(
            leftSymbol,
            new[] { rightSymbol },
            timeFrame,
            count,
            cancellationToken).ConfigureAwait(false);

        if (aligned.Series.ContainsKey(leftSymbol) && aligned.Series.ContainsKey(rightSymbol))
        {
            return aligned;
        }

        // If rightSymbol was excluded (e.g. due to shorter history / leading nulls triggering fragmentation threshold),
        // try aligning with rightSymbol as the primary base timeline so the overlapping history is captured.
        try
        {
            var reverseAligned = await _aligner.AlignAsync(
                rightSymbol,
                new[] { leftSymbol },
                timeFrame,
                count,
                cancellationToken).ConfigureAwait(false);

            if (reverseAligned.Series.ContainsKey(leftSymbol) && reverseAligned.Series.ContainsKey(rightSymbol))
            {
                return reverseAligned;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Reverse alignment for synthetic pair {Right}/{Left} failed.", rightSymbol, leftSymbol);
        }

        return aligned;
    }

    public async Task<MonitoringObservation?> LoadMonitoringObservationAsync(
        string symbol,
        TimeFrame timeFrame,
        CancellationToken cancellationToken = default)
    {
        (bool isSynthetic, string targetSymbol, _) = await ResolveSymbolAsync(symbol, cancellationToken).ConfigureAwait(false);
        if (isSynthetic)
        {
            return null;
        }

        return await _inner.LoadMonitoringObservationAsync(targetSymbol, timeFrame, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DataReadResult> LoadCandlesWithStatusAsync(
        string symbol,
        TimeFrame timeFrame,
        int count,
        CancellationToken cancellationToken = default)
    {
        (bool isSynthetic, string targetSymbol, _) = await ResolveSymbolAsync(symbol, cancellationToken).ConfigureAwait(false);
        if (isSynthetic)
        {
            return new DataReadResult(DataReadStatus.FileMissing, Array.Empty<CandleData>());
        }

        if (_inner is IDataReadStatusSource statusSource)
        {
            return await statusSource.LoadCandlesWithStatusAsync(targetSymbol, timeFrame, count, cancellationToken).ConfigureAwait(false);
        }

        return new DataReadResult(DataReadStatus.FileMissing, Array.Empty<CandleData>());
    }
}
