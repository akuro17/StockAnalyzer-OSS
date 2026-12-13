using System;
using System.Collections.Generic;
using System.Threading;

namespace StockAnalyzer.Core.Models.MarketStructure;

/// <summary>
/// Detects market structure shifts (BOS/CHoCH) from candle data using pivot point analysis.
/// BOS (Break of Structure) indicates trend continuation.
/// CHoCH (Change of Character) indicates potential trend reversal.
/// </summary>
public static class MarketStructureDetector
{
    /// <summary>
    /// Minimum number of candles needed for meaningful structure analysis.
    /// </summary>
    public const int MinimumCandleCount = 5;

    /// <summary>
    /// Detects all market structure shifts in the given candle data.
    /// </summary>
    /// <param name="candles">The candle data to analyze.</param>
    /// <param name="zigzagThresholdPercent">
    /// The minimum percentage change required to register a new pivot point.
    /// Higher values produce fewer, more significant pivots.
    /// </param>
    /// <returns>A list of detected structure shifts, ordered by index.</returns>
    public static IReadOnlyList<MarketStructureShift> Detect(
        IReadOnlyList<CandleData> candles,
        decimal zigzagThresholdPercent = 5.0m,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (candles == null || candles.Count < MinimumCandleCount)
        {
            return Array.Empty<MarketStructureShift>();
        }

        // Step 1: Extract pivot points using simplified ZigZag
        var pivots = ExtractPivots(candles, zigzagThresholdPercent, cancellationToken);

        if (pivots.Count < 4)
        {
            return Array.Empty<MarketStructureShift>();
        }

        // Step 2: Analyze pivot sequences for BOS/CHoCH
        return AnalyzePivotSequence(pivots, candles);
    }

    /// <summary>
    /// Gets the most recent structure shift from the candle data.
    /// Useful for screening where only the latest state matters.
    /// </summary>
    public static MarketStructureShift? DetectLatest(
        IReadOnlyList<CandleData> candles,
        decimal zigzagThresholdPercent = 5.0m,
        CancellationToken cancellationToken = default)
    {
        var shifts = Detect(candles, zigzagThresholdPercent, cancellationToken);
        return shifts.Count > 0 ? shifts[shifts.Count - 1] : null;
    }

    /// <summary>
    /// Extracts pivot points (swing highs and swing lows) using a ZigZag-like algorithm.
    /// </summary>
    public static IReadOnlyList<PivotPoint> ExtractPivots(
        IReadOnlyList<CandleData> candles,
        decimal thresholdPercent,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (candles.Count < 3)
        {
            return Array.Empty<PivotPoint>();
        }

        var pivots = new List<PivotPoint>();
        decimal threshold = thresholdPercent / 100m;

        // Initialize with the first candle
        decimal lastHigh = candles[0].High;
        decimal lastLow = candles[0].Low;
        int lastHighIdx = 0;
        int lastLowIdx = 0;

        // initial direction: unknown (0), up (1), down (-1)
        int direction = 0;

        for (int i = 1; i < candles.Count; i++)
        {
            if ((i & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            decimal high = candles[i].High;
            decimal low = candles[i].Low;

            if (direction >= 0) // currently in upswing or unknown
            {
                if (high > lastHigh)
                {
                    lastHigh = high;
                    lastHighIdx = i;
                }

                // Check for reversal down
                if (lastHigh > 0 && (lastHigh - low) / lastHigh >= threshold)
                {
                    if (direction != 0 || pivots.Count == 0)
                    {
                        pivots.Add(new PivotPoint(lastHighIdx, candles[lastHighIdx].Time, lastHigh, isHigh: true));
                    }
                    direction = -1;
                    lastLow = low;
                    lastLowIdx = i;
                    continue; // Skip checking for reversal up on the same candle
                }
            }

            if (direction <= 0) // currently in downswing or unknown
            {
                if (low < lastLow)
                {
                    lastLow = low;
                    lastLowIdx = i;
                }

                // Check for reversal up
                if (lastLow > 0 && (high - lastLow) / lastLow >= threshold)
                {
                    if (direction != 0 || pivots.Count == 0)
                    {
                        pivots.Add(new PivotPoint(lastLowIdx, candles[lastLowIdx].Time, lastLow, isHigh: false));
                    }
                    direction = 1;
                    lastHigh = high;
                    lastHighIdx = i;
                }
            }
        }

        // Add the last unconfirmed pivot
        if (pivots.Count > 0)
        {
            var lastPivot = pivots[pivots.Count - 1];
            if (lastPivot.IsHigh && lastLowIdx > lastPivot.Index)
            {
                pivots.Add(new PivotPoint(lastLowIdx, candles[lastLowIdx].Time, lastLow, isHigh: false));
            }
            else if (!lastPivot.IsHigh && lastHighIdx > lastPivot.Index)
            {
                pivots.Add(new PivotPoint(lastHighIdx, candles[lastHighIdx].Time, lastHigh, isHigh: true));
            }
        }

        return pivots;
    }

    /// <summary>
    /// Extracts strictly confirmed pivot points (swing highs and swing lows) using a ZigZag algorithm.
    /// Unlike <see cref="ExtractPivots"/>, reversals are only evaluated on subsequent bars (preventing same-bar reversals)
    /// and the trailing unconfirmed extreme is omitted, ensuring prefix consistency and causal validity.
    /// </summary>
    public static IReadOnlyList<PivotPoint> ExtractConfirmedPivots(
        IReadOnlyList<CandleData> candles,
        decimal thresholdPercent,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (candles == null || candles.Count < 3)
        {
            return Array.Empty<PivotPoint>();
        }

        if (thresholdPercent <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(thresholdPercent), "Threshold percentage must be greater than zero.");
        }

        var pivots = new List<PivotPoint>();
        decimal threshold = thresholdPercent / 100m;

        // Initialize with the first candle
        decimal lastHigh = candles[0].High;
        decimal lastLow = candles[0].Low;
        int lastHighIdx = 0;
        int lastLowIdx = 0;

        // initial direction: unknown (0), up (1), down (-1)
        int direction = 0;

        for (int i = 1; i < candles.Count; i++)
        {
            if ((i & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            decimal high = candles[i].High;
            decimal low = candles[i].Low;

            if (direction >= 0) // currently in upswing or unknown
            {
                if (high > lastHigh)
                {
                    lastHigh = high;
                    lastHighIdx = i;
                }

                // Check for reversal down on a strictly later bar
                if (lastHighIdx < i && lastHigh > 0 && (lastHigh - low) / lastHigh >= threshold)
                {
                    if (direction != 0 || pivots.Count == 0)
                    {
                        pivots.Add(new PivotPoint(lastHighIdx, candles[lastHighIdx].Time, lastHigh, isHigh: true, confirmedAtIndex: i));
                    }
                    direction = -1;
                    lastLow = low;
                    lastLowIdx = i;
                    continue; // Skip checking for reversal up on the same candle
                }
            }

            if (direction <= 0) // currently in downswing or unknown
            {
                if (low < lastLow)
                {
                    lastLow = low;
                    lastLowIdx = i;
                }

                // Check for reversal up on a strictly later bar
                if (lastLowIdx < i && lastLow > 0 && (high - lastLow) / lastLow >= threshold)
                {
                    if (direction != 0 || pivots.Count == 0)
                    {
                        pivots.Add(new PivotPoint(lastLowIdx, candles[lastLowIdx].Time, lastLow, isHigh: false, confirmedAtIndex: i));
                    }
                    direction = 1;
                    lastHigh = high;
                    lastHighIdx = i;
                }
            }
        }

        // Note: Trailing unconfirmed pivot is intentionally NOT added for confirmed pivots.
        return pivots;
    }

    /// <summary>
    /// Analyzes a sequence of pivot points to detect BOS and CHoCH patterns.
    /// </summary>
    public static IReadOnlyList<MarketStructureShift> AnalyzePivotSequence(
        IReadOnlyList<PivotPoint> pivots,
        IReadOnlyList<CandleData> candles)
    {
        var shifts = new List<MarketStructureShift>();

        // We need at least 4 pivots to compare two consecutive highs and two consecutive lows.
        // Track the trend state based on previous pivot comparisons.
        // TrendState: 0 = unknown, 1 = bullish structure, -1 = bearish structure
        int trendState = 0;

        // Collect separate high and low pivots for comparison
        var highs = new List<PivotPoint>();
        var lows = new List<PivotPoint>();

        foreach (var pivot in pivots)
        {
            if (pivot.IsHigh)
                highs.Add(pivot);
            else
                lows.Add(pivot);
        }

        // We need at least 2 highs and 2 lows to make any comparison
        if (highs.Count < 2 || lows.Count < 2)
        {
            return shifts;
        }

        // Determine initial trend from first two pairs
        bool initialHigherHighs = highs[1].Price > highs[0].Price;
        bool initialHigherLows = lows[1].Price > lows[0].Price;

        if (initialHigherHighs && initialHigherLows)
            trendState = 1; // Bullish
        else if (!initialHigherHighs && !initialHigherLows)
            trendState = -1; // Bearish
        else
            trendState = initialHigherHighs ? 1 : -1; // Fallback to Highs direction if mixed

        // Analyze subsequent pivot pairs
        int highIdx = 2;
        int lowIdx = 2;

        while (highIdx < highs.Count || lowIdx < lows.Count)
        {
            // Determine which pivot comes next chronologically
            bool processHigh = false;
            if (highIdx < highs.Count && lowIdx < lows.Count)
            {
                processHigh = highs[highIdx].Index <= lows[lowIdx].Index;
            }
            else if (highIdx < highs.Count)
            {
                processHigh = true;
            }

            if (processHigh && highIdx < highs.Count)
            {
                var currentHigh = highs[highIdx];
                var previousHigh = highs[highIdx - 1];
                bool higherHigh = currentHigh.Price > previousHigh.Price;

                // Find the most recent low before this high for context
                var recentLow = lows.Count > 0 ? lows[Math.Min(lowIdx, lows.Count) - 1] : new PivotPoint(0, System.DateTime.MinValue, 0, false);

                if (trendState == 1 && higherHigh)
                {
                    // Uptrend continues: higher high in bullish structure = BOS
                    shifts.Add(new MarketStructureShift(
                        MarketStructureType.BullishBOS,
                        currentHigh.Index,
                        currentHigh.Time,
                        currentHigh.Price,
                        previousHigh.Price,
                        previousHigh.Index,
                        previousHigh.Time,
                        recentLow.Price,
                        recentLow.Index,
                        recentLow.Time));
                }
                else if (trendState == -1 && higherHigh)
                {
                    // Previously bearish, now higher high = CHoCH (bullish reversal)
                    shifts.Add(new MarketStructureShift(
                        MarketStructureType.BullishCHoCH,
                        currentHigh.Index,
                        currentHigh.Time,
                        currentHigh.Price,
                        previousHigh.Price,
                        previousHigh.Index,
                        previousHigh.Time,
                        recentLow.Price,
                        recentLow.Index,
                        recentLow.Time));
                    trendState = 1;
                }

                highIdx++;
            }
            else if (lowIdx < lows.Count)
            {
                var currentLow = lows[lowIdx];
                var previousLow = lows[lowIdx - 1];
                bool lowerLow = currentLow.Price < previousLow.Price;

                // Find the most recent high before this low for context
                var recentHigh = highs.Count > 0 ? highs[Math.Min(highIdx, highs.Count) - 1] : new PivotPoint(0, System.DateTime.MinValue, 0, true);

                if (trendState == -1 && lowerLow)
                {
                    // Downtrend continues: lower low in bearish structure = BOS
                    shifts.Add(new MarketStructureShift(
                        MarketStructureType.BearishBOS,
                        currentLow.Index,
                        currentLow.Time,
                        currentLow.Price,
                        recentHigh.Price,
                        recentHigh.Index,
                        recentHigh.Time,
                        previousLow.Price,
                        previousLow.Index,
                        previousLow.Time));
                }
                else if (trendState == 1 && lowerLow)
                {
                    // Previously bullish, now lower low = CHoCH (bearish reversal)
                    shifts.Add(new MarketStructureShift(
                        MarketStructureType.BearishCHoCH,
                        currentLow.Index,
                        currentLow.Time,
                        currentLow.Price,
                        recentHigh.Price,
                        recentHigh.Index,
                        recentHigh.Time,
                        previousLow.Price,
                        previousLow.Index,
                        previousLow.Time));
                    trendState = -1;
                }

                lowIdx++;
            }
        }

        return shifts;
    }
    private static bool IsHeadAndShouldersTopCore(IReadOnlyList<PivotPoint> pivots)
    {
        var highs = pivots.Where(p => p.IsHigh).ToList();
        if (highs.Count < 3) return false;

        // Take the last 3 high pivots
        var h1 = highs[^3];
        var h2 = highs[^2];
        var h3 = highs[^1];

        // Head (H2) must be strictly higher than Left Shoulder (H1) and Right Shoulder (H3)
        if (h2.Price <= h1.Price || h2.Price <= h3.Price) return false;

        // Shoulders (H1 & H3) should be within 15% tolerance of each other
        decimal diff = Math.Abs(h1.Price - h3.Price);
        decimal maxShoulder = Math.Max(h1.Price, h3.Price);
        return (diff / maxShoulder) <= 0.15m;
    }

    private static bool IsHeadAndShouldersBottomCore(IReadOnlyList<PivotPoint> pivots)
    {
        var lows = pivots.Where(p => !p.IsHigh).ToList();
        if (lows.Count < 3) return false;

        // Take the last 3 low pivots
        var l1 = lows[^3];
        var l2 = lows[^2];
        var l3 = lows[^1];

        // Head (L2) must be strictly lower than Left Shoulder (L1) and Right Shoulder (L3)
        if (l2.Price >= l1.Price || l2.Price >= l3.Price) return false;

        // Shoulders (L1 & L3) should be within 15% tolerance of each other
        decimal diff = Math.Abs(l1.Price - l3.Price);
        decimal maxShoulder = Math.Max(l1.Price, l3.Price);
        return (diff / maxShoulder) <= 0.15m;
    }

    private static bool IsDoubleTopCore(IReadOnlyList<PivotPoint> pivots)
    {
        var highs = pivots.Where(p => p.IsHigh).ToList();
        if (highs.Count < 2) return false;

        var h1 = highs[^2];
        var h2 = highs[^1];

        // Peaks should be within 5% price tolerance of each other
        decimal diff = Math.Abs(h1.Price - h2.Price);
        decimal maxPeak = Math.Max(h1.Price, h2.Price);
        return (diff / maxPeak) <= 0.05m;
    }

    private static bool IsDoubleBottomCore(IReadOnlyList<PivotPoint> pivots)
    {
        var lows = pivots.Where(p => !p.IsHigh).ToList();
        if (lows.Count < 2) return false;

        var l1 = lows[^2];
        var l2 = lows[^1];

        // Troughs should be within 5% price tolerance of each other
        decimal diff = Math.Abs(l1.Price - l2.Price);
        decimal maxTrough = Math.Max(l1.Price, l2.Price);
        return (diff / maxTrough) <= 0.05m;
    }

    /// <summary>
    /// Checks for a strict Head and Shoulders Top pattern (Head higher than shoulders, shoulders at similar level).
    /// Uses unconfirmed trailing pivots for legacy compatibility.
    /// </summary>
    public static bool IsHeadAndShouldersTop(IReadOnlyList<CandleData> candles, decimal zigzagThresholdPercent = 3.0m)
        => IsHeadAndShouldersTopCore(ExtractPivots(candles, zigzagThresholdPercent));

    /// <summary>
    /// Checks for a strict Inverse Head and Shoulders (Bottom) pattern.
    /// Uses unconfirmed trailing pivots for legacy compatibility.
    /// </summary>
    public static bool IsHeadAndShouldersBottom(IReadOnlyList<CandleData> candles, decimal zigzagThresholdPercent = 3.0m)
        => IsHeadAndShouldersBottomCore(ExtractPivots(candles, zigzagThresholdPercent));

    /// <summary>
    /// Checks for a strict Double Top pattern (Two consecutive high peaks at approximately the same level).
    /// Uses unconfirmed trailing pivots for legacy compatibility.
    /// </summary>
    public static bool IsDoubleTop(IReadOnlyList<CandleData> candles, decimal zigzagThresholdPercent = 3.0m)
        => IsDoubleTopCore(ExtractPivots(candles, zigzagThresholdPercent));

    /// <summary>
    /// Checks for a strict Double Bottom pattern (Two consecutive low troughs at approximately the same level).
    /// Uses unconfirmed trailing pivots for legacy compatibility.
    /// </summary>
    public static bool IsDoubleBottom(IReadOnlyList<CandleData> candles, decimal zigzagThresholdPercent = 3.0m)
        => IsDoubleBottomCore(ExtractPivots(candles, zigzagThresholdPercent));

    /// <summary>
    /// Checks for a strict Head and Shoulders Top pattern using strictly confirmed pivots (no unconfirmed tail).
    /// </summary>
    public static bool IsHeadAndShouldersTopConfirmed(IReadOnlyList<CandleData> candles, decimal zigzagThresholdPercent = 3.0m)
        => IsHeadAndShouldersTopCore(ExtractConfirmedPivots(candles, zigzagThresholdPercent));

    /// <summary>
    /// Checks for a strict Inverse Head and Shoulders (Bottom) pattern using strictly confirmed pivots (no unconfirmed tail).
    /// </summary>
    public static bool IsHeadAndShouldersBottomConfirmed(IReadOnlyList<CandleData> candles, decimal zigzagThresholdPercent = 3.0m)
        => IsHeadAndShouldersBottomCore(ExtractConfirmedPivots(candles, zigzagThresholdPercent));

    /// <summary>
    /// Checks for a strict Double Top pattern using strictly confirmed pivots (no unconfirmed tail).
    /// </summary>
    public static bool IsDoubleTopConfirmed(IReadOnlyList<CandleData> candles, decimal zigzagThresholdPercent = 3.0m)
        => IsDoubleTopCore(ExtractConfirmedPivots(candles, zigzagThresholdPercent));

    /// <summary>
    /// Checks for a strict Double Bottom pattern using strictly confirmed pivots (no unconfirmed tail).
    /// </summary>
    public static bool IsDoubleBottomConfirmed(IReadOnlyList<CandleData> candles, decimal zigzagThresholdPercent = 3.0m)
        => IsDoubleBottomCore(ExtractConfirmedPivots(candles, zigzagThresholdPercent));

    /// <summary>
    /// Detects BOS (Break of Structure) and CHoCH (Change of Character) events in a strictly causal,
    /// prefix-invariant manner based on confirmed pivots and close breaks.
    /// </summary>
    public static IReadOnlyList<MarketStructureShift> DetectCausal(
        IReadOnlyList<CandleData> candles,
        decimal zigzagThresholdPercent = 5.0m,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (candles == null || candles.Count < MinimumCandleCount)
        {
            return Array.Empty<MarketStructureShift>();
        }

        var pivots = ExtractConfirmedPivots(candles, zigzagThresholdPercent, cancellationToken);
        if (pivots.Count == 0)
        {
            return Array.Empty<MarketStructureShift>();
        }

        var shifts = new List<MarketStructureShift>();
        int trend = 0; // 0 = uninitialized, 1 = bullish, -1 = bearish

        PivotPoint? activeHigh = null;
        bool highConsumed = false;
        PivotPoint? activeLow = null;
        bool lowConsumed = false;

        PivotPoint? latestConfirmedHigh = null;
        PivotPoint? latestConfirmedLow = null;

        int pivotIdx = 0;

        for (int t = 0; t < candles.Count; t++)
        {
            // At the start of bar t, activate pivots confirmed strictly prior to bar t (ConfirmedAtIndex < t)
            while (pivotIdx < pivots.Count && pivots[pivotIdx].ConfirmedAtIndex.HasValue && pivots[pivotIdx].ConfirmedAtIndex.Value < t)
            {
                var p = pivots[pivotIdx];
                if (p.IsHigh)
                {
                    activeHigh = p;
                    highConsumed = false;
                    latestConfirmedHigh = p;
                }
                else
                {
                    activeLow = p;
                    lowConsumed = false;
                    latestConfirmedLow = p;
                }
                pivotIdx++;
            }

            decimal close = candles[t].Close;
            bool up = activeHigh != null && !highConsumed && close > activeHigh.Price;
            bool down = activeLow != null && !lowConsumed && close < activeLow.Price;

            // Up-break is tested first; at most one event per bar
            if (up)
            {
                highConsumed = true;
                if (trend == 0)
                {
                    trend = 1; // Initial break establishes trend without emitting event
                }
                else
                {
                    MarketStructureType type = (trend == 1)
                        ? MarketStructureType.BullishBOS
                        : MarketStructureType.BullishCHoCH;
                    trend = 1;

                    shifts.Add(new MarketStructureShift(
                        type,
                        t,
                        candles[t].Time,
                        close,
                        activeHigh!.Price,
                        activeHigh.Index,
                        activeHigh.Time,
                        latestConfirmedLow?.Price ?? 0m,
                        latestConfirmedLow?.Index ?? 0,
                        latestConfirmedLow?.Time ?? System.DateTime.MinValue));
                }
            }
            else if (down)
            {
                lowConsumed = true;
                if (trend == 0)
                {
                    trend = -1; // Initial break establishes trend without emitting event
                }
                else
                {
                    MarketStructureType type = (trend == -1)
                        ? MarketStructureType.BearishBOS
                        : MarketStructureType.BearishCHoCH;
                    trend = -1;

                    shifts.Add(new MarketStructureShift(
                        type,
                        t,
                        candles[t].Time,
                        close,
                        latestConfirmedHigh?.Price ?? 0m,
                        latestConfirmedHigh?.Index ?? 0,
                        latestConfirmedHigh?.Time ?? System.DateTime.MinValue,
                        activeLow!.Price,
                        activeLow.Index,
                        activeLow.Time));
                }
            }
        }

        return shifts;
    }
}

/// <summary>
/// Represents a single pivot point (swing high or swing low) in a price series.
/// </summary>
public class PivotPoint
{
    /// <summary>The index in the candle array where this pivot occurs.</summary>
    public int Index { get; }

    /// <summary>The timestamp of the pivot.</summary>
    public System.DateTime Time { get; }

    /// <summary>The price level of the pivot (High for swing highs, Low for swing lows).</summary>
    public decimal Price { get; }

    /// <summary>True if this is a swing high, false if swing low.</summary>
    public bool IsHigh { get; }

    /// <summary>The candle index at which this pivot was confirmed by subsequent price movement. Null if unconfirmed or not tracked.</summary>
    public int? ConfirmedAtIndex { get; }

    public PivotPoint(int index, System.DateTime time, decimal price, bool isHigh, int? confirmedAtIndex = null)
    {
        Index = index;
        Time = time;
        Price = price;
        IsHigh = isHigh;
        ConfirmedAtIndex = confirmedAtIndex;
    }

    public override string ToString()
        => $"{(IsHigh ? "H" : "L")}[{Index}]={Price}{(ConfirmedAtIndex.HasValue ? $"@{ConfirmedAtIndex.Value}" : "")}";
}
