using System.Globalization;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>Result of loading and slicing a candle window via the 5-stage range pipeline.</summary>
internal sealed record CandleRangeWindowResult(
    List<CandleData> LoadedBars,
    int WindowStart,
    int DrawnCount,
    DateOnly SourceDailyAsOf,
    DateOnly EffectiveEndDate,
    bool DroppedPartialLastBar,
    ChartDerivedFromEvidence? DerivedFrom = null);

/// <summary>The one definition of how a window of bars is loaded for a tool (shared by sa_get_candles and sa_calculate_indicators).</summary>
internal sealed class CandleWindowLoader
{
    /// <summary>The last day before a period starts is the end of the previous period: the day completeBarsOnly true cuts the history at when the last period is running.</summary>
    internal const int DaysBeforePeriodStart = 1;

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly bool _allowQuarantined;

    public CandleWindowLoader(IReadOnlyStockAnalyzerGateway gateway, bool allowQuarantined = false)
    {
        _gateway = gateway;
        _allowQuarantined = allowQuarantined;
    }

    public Task EnsureNotQuarantinedAsync(string symbol, CancellationToken cancellationToken)
    {
        if (_allowQuarantined || string.IsNullOrWhiteSpace(symbol) || _gateway is not ReadOnlyStockAnalyzerGateway concreteGateway)
        {
            return Task.CompletedTask;
        }

        return concreteGateway.ThrowIfQuarantinedAsync(symbol, cancellationToken);
    }

    /// <summary>
    /// Loads the latest <paramref name="count"/> bars. W1 and MN1 are aggregated from daily bars, so the oldest bar can cover
    /// a partial period: one extra bar is requested and the surplus oldest bar is dropped (reported as droppedLeadingBar).
    /// </summary>
    public async Task<(List<CandleData> Bars, bool DroppedLeadingBar)> LoadAsync(string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken)
    {
        await EnsureNotQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);
        bool aggregated = TimeFrameAggregator.IsPeriodFrame(timeFrame);
        int request = aggregated ? count + 1 : count;
        List<CandleData> bars = (await _gateway.GetCandlesAsync(symbol, timeFrame, request, cancellationToken).ConfigureAwait(false)).ToList();
        if (bars.Count > count)
        {
            bars = bars.Skip(bars.Count - count).ToList();
            return (bars, true);
        }

        return (bars, false);
    }

    /// <summary>
    /// Loads the latest <paramref name="count"/> bars dated on or before <paramref name="endDate"/>, however old that date is (the gateway reads the whole
    /// stored history for the call, which <see cref="LoadAsync"/> does not).
    /// </summary>
    public async Task<List<CandleData>> LoadUpToAsync(string symbol, TimeFrame timeFrame, DateOnly endDate, int count, CancellationToken cancellationToken)
    {
        await EnsureNotQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);
        return (await _gateway.GetCandlesUpToAsync(symbol, timeFrame, endDate, count, cancellationToken).ConfigureAwait(false)).ToList();
    }

    /// <summary>
    /// The date the bars are known up to: <paramref name="end"/>, but never later than the last stored daily bar; null when nothing is stored.
    /// A weekly or monthly period is complete only once this date reaches its last calendar day. Call it BEFORE the bars are read: a Sync can replace the stored
    /// file between the two reads, and a reference date read after the bars could be later than the data behind them (a week would then look complete).
    /// Read first, it is never later, so the flag can only err towards "partial".
    /// </summary>
    public async Task<DateTime?> ReferenceDateAsync(string symbol, DateOnly? end, CancellationToken cancellationToken)
    {
        await EnsureNotQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<CandleData> latest = await _gateway.GetCandlesAsync(symbol, TimeFrame.D1, 1, cancellationToken).ConfigureAwait(false);
        if (latest.Count == 0)
        {
            return null;
        }

        return TimeFrameAggregator.ReferenceDate(latest[^1].Timestamp, end);
    }

    /// <summary>
    /// The completeBarsOnly true cut: the running last period of <paramref name="loaded"/> (non-empty, ending in a partial W1 or MN1 bar) is left out by loading again up to the
    /// day before that period starts, so the daily bars are cut exactly as an explicit endDate cuts them. The result may be empty (a history of one running period);
    /// <c>EffectiveEnd</c> is the date the window was cut at.
    /// </summary>
    public async Task<(List<CandleData> Bars, DateOnly EffectiveEnd)> LoadWithoutRunningPeriodAsync(string symbol, TimeFrame timeFrame, IReadOnlyList<CandleData> loaded, int count, CancellationToken cancellationToken)
    {
        DateOnly effectiveEnd = DateOnly.FromDateTime(TimeFrameAggregator.PeriodStart(loaded[^1].Timestamp, timeFrame)).AddDays(-DaysBeforePeriodStart);
        List<CandleData> bars = await LoadUpToAsync(symbol, timeFrame, effectiveEnd, count, cancellationToken).ConfigureAwait(false);
        return (bars, effectiveEnd);
    }

    /// <summary>True when the last of <paramref name="bars"/> is a W1 or MN1 bar whose period ends after <paramref name="referenceDate"/> (false for no bar or no reference date).</summary>
    public static bool IsLastBarPartial(IReadOnlyList<CandleData> bars, TimeFrame timeFrame, DateTime? referenceDate)
        => bars.Count > 0
            && referenceDate is { } reference
            && TimeFrameAggregator.IsPartialPeriod(bars[^1].Timestamp, timeFrame, reference);

    /// <summary>
    /// Lightweight 1-bar daily fetch returning the latest stored daily bar date for incremental skip evaluation,
    /// or <see langword="null"/> when no stored daily bars exist for <paramref name="symbol"/>.
    /// </summary>
    public async Task<DateOnly?> GetLatestDailyDateAsync(string symbol, CancellationToken cancellationToken)
    {
        await EnsureNotQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<CandleData> latest = await _gateway.GetCandlesAsync(symbol, TimeFrame.D1, 1, cancellationToken).ConfigureAwait(false);
        if (latest.Count == 0 && IsSyntheticCandidate(symbol))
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

    /// <summary>
    /// 5-stage date-range and timeframe pipeline for chart rendering and export:
    /// (1) resolve latest stored daily bar and reference date,
    /// (2) load bars up to effectiveEndDate via <see cref="IReadOnlyStockAnalyzerGateway.GetCandlesInRangeAsync"/> (or barCount path) and guard lookback truncation,
    /// (3) drop trailing partial W1/MN1 period when <paramref name="completeBarsOnly"/> is true,
    /// (4) return full loaded window for indicator calculation,
    /// (5) compute drawn slice bounds (<c>PeriodEnd &gt;= startDate</c> or trailing <paramref name="barCount"/>) and enforce limits.
    /// </summary>
    public async Task<CandleRangeWindowResult> LoadInRangeAsync(
        string symbol,
        TimeFrame timeFrame,
        DateOnly? startDate,
        DateOnly? endDate,
        int? barCount,
        int loadCount,
        int effectiveMaxBars,
        bool explicitLookback,
        bool completeBarsOnly,
        CancellationToken cancellationToken = default,
        DateOnly? knownLatestDailyDate = null)
    {
        if (startDate.HasValue && barCount.HasValue)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "'startDate' and 'barCount' are mutually exclusive.",
                "startDate",
                "Provide either 'startDate' or 'barCount', not both.");
        }

        if (startDate.HasValue && endDate.HasValue && startDate.Value > endDate.Value)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'startDate' ({startDate.Value.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)}) must be on or before 'endDate' ({endDate.Value.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)}).",
                "startDate");
        }

        await EnsureNotQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);

        // Stage 1: resolve latest stored daily bar BEFORE loading full range.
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
            if (latestDaily.Count == 0 && IsSyntheticCandidate(symbol))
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
                throw await BuildDataUnavailableExceptionAsync(
                    symbol,
                    timeFrame,
                    endDate,
                    "symbol",
                    $"No stored {timeFrame} bars exist for {symbol}.",
                    hasAnyStoredDaily: false,
                    cancellationToken).ConfigureAwait(false);
            }

            latestDailyTimestamp = latestDaily[^1].Timestamp;
            lastStoredDaily = DateOnly.FromDateTime(latestDailyTimestamp);
        }

        DateTime referenceDate = TimeFrameAggregator.ReferenceDate(latestDailyTimestamp, endDate);
        DateOnly effectiveEndDate = endDate ?? lastStoredDaily;

        if (startDate.HasValue && lastStoredDaily < startDate.Value)
        {
            throw await BuildDataUnavailableExceptionAsync(
                symbol,
                timeFrame,
                endDate,
                "startDate",
                $"No stored {timeFrame} bars exist on or after {startDate.Value.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} for {symbol}.",
                hasAnyStoredDaily: true,
                cancellationToken).ConfigureAwait(false);
        }

        // Stage 2: load bars (range mode uses GetCandlesInRangeAsync with AggregateToPeriodStart).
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
                throw await BuildDataUnavailableExceptionAsync(
                    symbol,
                    timeFrame,
                    endDate ?? effectiveEndDate,
                    "startDate",
                    $"No stored {timeFrame} bars exist between {startDate.Value.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} and {effectiveEndDate.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} for {symbol}.",
                    hasAnyStoredDaily: true,
                    cancellationToken).ConfigureAwait(false);
            }

            DateOnly startPeriod = DateOnly.FromDateTime(
                TimeFrameAggregator.PeriodStart(startDate.Value.ToDateTime(TimeOnly.MinValue), timeFrame));
            if (rangeResult.HasOlderBarsBeforeLookback && DateOnly.FromDateTime(loaded[0].Timestamp) > startPeriod)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Requested date range from {startDate.Value.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} to {effectiveEndDate.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} exceeds lookback limit ({loadCount} bars).",
                    "startDate",
                    "Use a later startDate, an earlier endDate, or a larger lookbackBars.");
            }
        }
        else
        {
            int fetchCount = completeBarsOnly && TimeFrameAggregator.IsPeriodFrame(timeFrame) && loadCount < int.MaxValue
                ? loadCount + 1
                : loadCount;
            if (endDate is { } asOf)
            {
                loaded = await LoadUpToAsync(symbol, timeFrame, asOf, fetchCount, cancellationToken).ConfigureAwait(false);
                if (loaded.Count == 0)
                {
                    throw await BuildDataUnavailableExceptionAsync(
                        symbol,
                        timeFrame,
                        asOf,
                        "endDate",
                        $"No stored {timeFrame} bars exist on or before {asOf.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} for {symbol}.",
                        hasAnyStoredDaily: true,
                        cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                (loaded, _) = await LoadAsync(symbol, timeFrame, fetchCount, cancellationToken).ConfigureAwait(false);
                if (loaded.Count == 0)
                {
                    throw await BuildDataUnavailableExceptionAsync(
                        symbol,
                        timeFrame,
                        endDate: null,
                        "symbol",
                        $"No stored {timeFrame} bars exist for {symbol}.",
                        hasAnyStoredDaily: true,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // Stage 3: completeBarsOnly drops a running partial trailing W1/MN1 bar.
        bool droppedPartial = false;
        if (completeBarsOnly && TimeFrameAggregator.IsPartialPeriod(loaded[^1].Timestamp, timeFrame, referenceDate))
        {
            loaded.RemoveAt(loaded.Count - 1);
            droppedPartial = true;
            if (loaded.Count == 0)
            {
                throw await BuildDataUnavailableExceptionAsync(
                    symbol,
                    timeFrame,
                    effectiveEndDate,
                    "completeBarsOnly",
                    $"No complete {timeFrame} bars exist in the requested window for {symbol}.",
                    hasAnyStoredDaily: true,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        if (!startDate.HasValue && loaded.Count > loadCount)
        {
            loaded = loaded.GetRange(loaded.Count - loadCount, loadCount);
        }

        // Stage 5 (slice indices computed here; Stage 4 indicator calculation runs on LoadedBars before slicing).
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
                throw await BuildDataUnavailableExceptionAsync(
                    symbol,
                    timeFrame,
                    effectiveEndDate,
                    "startDate",
                    $"No stored {timeFrame} bars overlap the range starting {start.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} for {symbol}.",
                    hasAnyStoredDaily: true,
                    cancellationToken).ConfigureAwait(false);
            }

            drawnCount = loaded.Count - windowStart;
            if (drawnCount <= 0)
            {
                throw await BuildDataUnavailableExceptionAsync(
                    symbol,
                    timeFrame,
                    effectiveEndDate,
                    "startDate",
                    $"No stored {timeFrame} bars exist in the requested range for {symbol}.",
                    hasAnyStoredDaily: true,
                    cancellationToken).ConfigureAwait(false);
            }

            if (drawnCount > effectiveMaxBars)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Requested date range contains {drawnCount} {timeFrame} bars, exceeding the limit {effectiveMaxBars}.",
                    "startDate",
                    "Narrow the date range or switch to a coarser timeFrame.");
            }

            if (explicitLookback && loadCount < drawnCount)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'lookbackBars' ({loadCount}) is smaller than the drawn bar count ({drawnCount}).",
                    "lookbackBars",
                    $"Give at least {drawnCount}, or omit lookbackBars.");
            }
        }
        else
        {
            int requestedBars = barCount ?? effectiveMaxBars;
            drawnCount = Math.Min(requestedBars, loaded.Count);
            windowStart = loaded.Count - drawnCount;
        }

        ChartDerivedFromEvidence? derivedFrom = await ResolveDerivedFromAsync(symbol, timeFrame, endDate, cancellationToken).ConfigureAwait(false);
        return new CandleRangeWindowResult(loaded, windowStart, drawnCount, lastStoredDaily, effectiveEndDate, droppedPartial, derivedFrom);
    }

    internal static bool IsSyntheticCandidate(string symbol)
    {
        if (SymbolLookupSnapshotScope.Current is { } activeSnapshot)
        {
            return activeSnapshot.Classify(symbol).IsSynthetic;
        }

        return SyntheticSymbolParser.TryParse(symbol, out _);
    }

    /// <summary>
    /// Resolves <see cref="ChartDerivedFromEvidence"/> for synthetic symbols (classified literal-first via gateway)
    /// while returning <see langword="null"/> for physical literal tickers with zero extra I/O.
    /// </summary>
    public async Task<ChartDerivedFromEvidence?> ResolveDerivedFromAsync(
        string symbol,
        TimeFrame timeFrame,
        DateOnly? effectiveEndDate,
        CancellationToken cancellationToken)
    {
        if (!IsSyntheticCandidate(symbol))
        {
            return null;
        }

        if (!SyntheticSymbolParser.TryParse(symbol, out SyntheticSymbolExpression expr))
        {
            return null;
        }

        SyntheticCandleComputationResult? diag = await _gateway
            .GetSyntheticDiagnosticsAsync(symbol, timeFrame, count: 0, endDate: effectiveEndDate, cancellationToken)
            .ConfigureAwait(false);
        return diag is null ? null : ChartDerivedFromEvidence.Create(expr, diag);
    }

    private async Task<ToolException> BuildDataUnavailableExceptionAsync(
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

        if (IsSyntheticCandidate(symbol) && SyntheticSymbolParser.TryParse(symbol, out SyntheticSymbolExpression expr))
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

        return new ToolException(
            ToolErrorCodes.InsufficientMarketData,
            message,
            param,
            derivedFrom: derivedFrom,
            missingReason: missingReason);
    }
}
