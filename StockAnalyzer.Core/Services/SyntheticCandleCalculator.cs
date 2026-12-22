using System;
using System.Collections.Generic;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Computes synthetic OHLCV candles from two aligned series based on a binary operation (+, -, *, /).
/// Enforces decimal precision, OHLC ordering invariants, and non-negative leg liquidity volume rules.
/// </summary>
public static class SyntheticCandleCalculator
{
    private static decimal Round8(decimal value) => Math.Round(value, 8, MidpointRounding.AwayFromZero);

    private static bool HasValidOhlcShape(in CandleData candle)
        => candle.Low <= Math.Min(candle.Open, candle.Close) &&
           Math.Max(candle.Open, candle.Close) <= candle.High;

    /// <summary>
    /// Computes synthetic candles for the given aligned dataset and expression.
    /// Excludes bars where either side is missing, division by zero occurs, pre-OHLC invariants fail,
    /// decimal overflow is encountered, or (for multiplication) intermediate values exceed policy bounds.
    /// </summary>
    public static IReadOnlyList<CandleData> ComputeCandles(
        ComparisonAlignedData alignedData,
        SyntheticSymbolExpression expression)
        => ComputeCandlesWithDiagnostics(alignedData, expression).Candles;

    /// <summary>
    /// Computes synthetic candles together with structured quality, alignment, and exclusion diagnostics.
    /// </summary>
    public static SyntheticCandleComputationResult ComputeCandlesWithDiagnostics(
        ComparisonAlignedData alignedData,
        SyntheticSymbolExpression expression,
        string? adoptedTimelineSymbol = null,
        DateOnly? leftLatestDate = null,
        DateOnly? rightLatestDate = null)
    {
        ArgumentNullException.ThrowIfNull(alignedData);

        if (!expression.IsOperatorSupported)
        {
            return new SyntheticCandleComputationResult(
                Array.Empty<CandleData>(),
                SyntheticCandleStatus.UnsupportedOperator,
                0,
                0,
                0,
                0,
                0,
                adoptedTimelineSymbol,
                leftLatestDate,
                rightLatestDate);
        }

        if (alignedData.Timestamps.Length == 0 ||
            !alignedData.Series.TryGetValue(expression.LeftSymbol, out var leftSeries) ||
            !alignedData.Series.TryGetValue(expression.RightSymbol, out var rightSeries) ||
            leftSeries == null || rightSeries == null)
        {
            return new SyntheticCandleComputationResult(
                Array.Empty<CandleData>(),
                SyntheticCandleStatus.StrictAlignmentEmpty,
                alignedData.Timestamps.Length,
                0,
                0,
                0,
                0,
                adoptedTimelineSymbol,
                leftLatestDate,
                rightLatestDate);
        }

        if (expression.Operation == SeriesOperation.Multiply)
        {
            return ComputeMultiplyWithDiagnostics(
                alignedData.Timestamps,
                leftSeries,
                rightSeries,
                adoptedTimelineSymbol,
                leftLatestDate,
                rightLatestDate);
        }

        int count = alignedData.Timestamps.Length;
        var result = new List<CandleData>(count);
        int gapCount = 0;
        int invalidCount = 0;

        for (int i = 0; i < count; i++)
        {
            DateTime timestamp = alignedData.Timestamps[i];
            CandleData? leftOpt = i < leftSeries.Length ? leftSeries[i] : null;
            CandleData? rightOpt = i < rightSeries.Length ? rightSeries[i] : null;

            if (!leftOpt.HasValue || !rightOpt.HasValue)
            {
                gapCount++;
                continue;
            }

            CandleData left = leftOpt.Value;
            CandleData right = rightOpt.Value;

            if (expression.Operation == SeriesOperation.Divide)
            {
                if (right.Low <= 0m || right.High <= 0m || right.Open <= 0m || right.Close <= 0m)
                {
                    invalidCount++;
                    continue;
                }
            }

            decimal? oRaw = SeriesArithmetic.Apply(expression.Operation, left.Open, right.Open, out bool divZeroO);
            decimal? cRaw = SeriesArithmetic.Apply(expression.Operation, left.Close, right.Close, out bool divZeroC);

            if (divZeroO || divZeroC || !oRaw.HasValue || !cRaw.HasValue)
            {
                invalidCount++;
                continue;
            }

            decimal open = Round8(oRaw.Value);
            decimal close = Round8(cRaw.Value);
            decimal high;
            decimal low;

            try
            {
                if (expression.Operation == SeriesOperation.Subtract)
                {
                    decimal hCandidate = left.High - right.Low;
                    decimal lCandidate = left.Low - right.High;
                    high = Round8(Math.Max(hCandidate, Math.Max(open, close)));
                    low = Round8(Math.Min(lCandidate, Math.Min(open, close)));
                }
                else if (expression.Operation == SeriesOperation.Divide)
                {
                    if (right.Low <= 0m || right.High <= 0m)
                    {
                        invalidCount++;
                        continue;
                    }
                    decimal hCandidate = left.High / right.Low;
                    decimal lCandidate = left.Low / right.High;
                    high = Round8(Math.Max(hCandidate, Math.Max(open, close)));
                    low = Round8(Math.Min(lCandidate, Math.Min(open, close)));
                }
                else
                {
                    // SeriesOperation.Add
                    decimal hCandidate = left.High + right.High;
                    decimal lCandidate = left.Low + right.Low;
                    high = Round8(Math.Max(hCandidate, Math.Max(open, close)));
                    low = Round8(Math.Min(lCandidate, Math.Min(open, close)));
                }
            }
            catch (OverflowException)
            {
                invalidCount++;
                continue;
            }

            // Invariant guarantee: Low <= Min(Open, Close) <= Max(Open, Close) <= High
            high = Math.Max(high, Math.Max(open, close));
            low = Math.Min(low, Math.Min(open, close));

            long vA = Math.Max(0L, left.Volume);
            long vB = Math.Max(0L, right.Volume);
            long volume;

            if (expression.Operation == SeriesOperation.Add)
            {
                try
                {
                    volume = checked(vA + vB);
                }
                catch (OverflowException)
                {
                    volume = long.MaxValue;
                }
            }
            else
            {
                // Subtract and Divide: minimum leg liquidity to prevent negative volume and distortion
                volume = Math.Min(vA, vB);
            }

            result.Add(new CandleData(timestamp, open, high, low, close, volume));
        }

        return new SyntheticCandleComputationResult(
            result,
            result.Count > 0 ? SyntheticCandleStatus.Succeeded : SyntheticCandleStatus.StrictAlignmentEmpty,
            count,
            result.Count,
            gapCount,
            invalidCount,
            0,
            adoptedTimelineSymbol,
            leftLatestDate,
            rightLatestDate);
    }

    private static SyntheticCandleComputationResult ComputeMultiplyWithDiagnostics(
        DateTime[] timestamps,
        CandleData?[] leftSeries,
        CandleData?[] rightSeries,
        string? adoptedTimelineSymbol,
        DateOnly? leftLatestDate,
        DateOnly? rightLatestDate)
    {
        int total = timestamps.Length;
        var result = new List<CandleData>(total);
        int gapCount = 0;
        int invalidCount = 0;
        int limitExcludedCount = 0;

        for (int i = 0; i < total; i++)
        {
            CandleData? leftOpt = i < leftSeries.Length ? leftSeries[i] : null;
            CandleData? rightOpt = i < rightSeries.Length ? rightSeries[i] : null;

            // Priority 1: missing either leg at aligned timestamp -> date_gap
            if (!leftOpt.HasValue || !rightOpt.HasValue)
            {
                gapCount++;
                continue;
            }

            CandleData left = leftOpt.Value;
            CandleData right = rightOpt.Value;

            // Priority 2a: strict pre-OHLC invariant check (no post-hoc clamping of corrupt source bars)
            if (!HasValidOhlcShape(left) || !HasValidOhlcShape(right))
            {
                invalidCount++;
                continue;
            }

            decimal oRaw;
            decimal cRaw;
            decimal pHH;
            decimal pHL;
            decimal pLH;
            decimal pLL;

            // Priority 2b: exact decimal multiplication with overflow handling
            try
            {
                oRaw = left.Open * right.Open;
                cRaw = left.Close * right.Close;
                pHH = left.High * right.High;
                pHL = left.High * right.Low;
                pLH = left.Low * right.High;
                pLL = left.Low * right.Low;
            }
            catch (OverflowException)
            {
                invalidCount++;
                continue;
            }

            // Priority 3: pre-rounding magnitude cap |v| <= 10^15 on all 6 corner/endpoint values
            if (!SyntheticCalculationPolicy.IsWithinMultiplicationCap(oRaw) ||
                !SyntheticCalculationPolicy.IsWithinMultiplicationCap(cRaw) ||
                !SyntheticCalculationPolicy.IsWithinMultiplicationCap(pHH) ||
                !SyntheticCalculationPolicy.IsWithinMultiplicationCap(pHL) ||
                !SyntheticCalculationPolicy.IsWithinMultiplicationCap(pLH) ||
                !SyntheticCalculationPolicy.IsWithinMultiplicationCap(pLL))
            {
                limitExcludedCount++;
                continue;
            }

            // Single AwayFromZero rounding + four-corner interval enclosure invariant
            decimal open = Round8(oRaw);
            decimal close = Round8(cRaw);
            decimal hRaw = Math.Max(Math.Max(pHH, pHL), Math.Max(pLH, pLL));
            decimal lRaw = Math.Min(Math.Min(pHH, pHL), Math.Min(pLH, pLL));
            decimal high = Math.Max(Round8(hRaw), Math.Max(open, close));
            decimal low = Math.Min(Round8(lRaw), Math.Min(open, close));

            long vA = Math.Max(0L, left.Volume);
            long vB = Math.Max(0L, right.Volume);
            long volume = Math.Min(vA, vB);

            result.Add(new CandleData(timestamps[i], open, high, low, close, volume));
        }

        int validCount = result.Count;
        // Exact Int64 missing-rate gate: 2 * (T - N) > T rejects (>50% excluded); exact 50% passes.
        if (2L * (total - validCount) > total)
        {
            return new SyntheticCandleComputationResult(
                Array.Empty<CandleData>(),
                SyntheticCandleStatus.QualityThresholdRejected,
                total,
                validCount,
                gapCount,
                invalidCount,
                limitExcludedCount,
                adoptedTimelineSymbol,
                leftLatestDate,
                rightLatestDate);
        }

        return new SyntheticCandleComputationResult(
            result,
            SyntheticCandleStatus.Succeeded,
            total,
            validCount,
            gapCount,
            invalidCount,
            limitExcludedCount,
            adoptedTimelineSymbol,
            leftLatestDate,
            rightLatestDate);
    }
}
