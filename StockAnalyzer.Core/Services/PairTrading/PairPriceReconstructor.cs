#nullable enable

using System;
using System.Collections.Immutable;
using System.Globalization;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Pure, deterministic dual-price reconstructor and two-stage calendar aligner
/// for pair-trading statistical testing and backtesting.
/// </summary>
public static class PairPriceReconstructor
{
    /// <summary>
    /// Reconstructs causal forward-adjusted signal prices alongside historical unadjusted accounting prices
    /// from split-adjusted daily bars (<c>auto_adjust=False</c> Parquet convention where OHLC and dividends
    /// are already split-adjusted to the latest share basis and <see cref="PairRawBar.SplitFactor"/> records
    /// the split ratio on ex-split dates).
    /// </summary>
    /// <remarks>
    /// Forward-adjusted closes are strictly causal (zero look-ahead) and depend only on bars up to index <c>t</c>.
    /// Historical unadjusted accounting prices (<see cref="DualPriceBar.RawOpen"/>, <see cref="DualPriceBar.RawClose"/>,
    /// and <see cref="DualPriceBar.RawDividend"/>) are restored by backward-accumulating post-date split factors
    /// starting from <paramref name="postDateSplitMultiplier"/>; callers requiring exact unadjusted historical prices
    /// on a truncated date prefix should pass the cumulative post-end-date split multiplier.
    /// </remarks>
    public static ImmutableArray<DualPriceBar> ReconstructDualPrices(
        ReadOnlySpan<PairRawBar> rawBars,
        bool strictPriceBasis = false,
        decimal postDateSplitMultiplier = 1m)
    {
        if (postDateSplitMultiplier <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(postDateSplitMultiplier),
                postDateSplitMultiplier,
                "Post-date split multiplier must be strictly positive.");
        }

        if (rawBars.IsEmpty)
        {
            return ImmutableArray<DualPriceBar>.Empty;
        }

        bool hasCorporateActionMetadata = false;
        for (int i = 0; i < rawBars.Length; i++)
        {
            PairRawBar bar = rawBars[i];
            if (i > 0 && bar.TradingDate <= rawBars[i - 1].TradingDate)
            {
                string currentDate = bar.TradingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string previousDate = rawBars[i - 1].TradingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                throw new ArgumentException(
                    $"Raw bars must be ordered by strictly increasing TradingDate (index {i}: {currentDate} <= {previousDate}).",
                    nameof(rawBars));
            }

            if (bar.RawClose <= 0m)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(rawBars),
                    $"RawClose must be strictly positive at index {i}.");
            }

            if (bar.RawOpen is { } rawOpen && rawOpen <= 0m)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(rawBars),
                    $"RawOpen must be strictly positive when present at index {i}.");
            }

            if (bar.RawDividend is { } rawDividend && rawDividend < 0m)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(rawBars),
                    $"RawDividend must be non-negative when present at index {i}.");
            }

            if (bar.SplitFactor is { } splitFactor && splitFactor < 0m)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(rawBars),
                    $"SplitFactor must be non-negative when present at index {i}.");
            }

            if (bar.SplitFactor is not null || bar.RawDividend is not null)
            {
                hasCorporateActionMetadata = true;
            }
        }

        if (strictPriceBasis && !hasCorporateActionMetadata)
        {
            throw new InvalidOperationException(
                "Strict price basis requires corporate action metadata (SplitFactor or RawDividend), but all bars have null corporate action fields.");
        }

        double[] forwardCloses = new double[rawBars.Length];
        double previousForwardClose = (double)rawBars[0].RawClose;
        if (!double.IsFinite(previousForwardClose) || previousForwardClose <= 0.0)
        {
            throw new InvalidOperationException("Initial forward-adjusted close must be finite and strictly positive.");
        }

        forwardCloses[0] = previousForwardClose;

        // Input OHLC and dividends are already split-adjusted (auto_adjust=False),
        // so dividends are reinvested causally without re-multiplying by SplitFactor.
        for (int i = 1; i < rawBars.Length; i++)
        {
            PairRawBar bar = rawBars[i];
            PairRawBar previousBar = rawBars[i - 1];

            double dividendAmount = bar.RawDividend is > 0m
                ? (double)bar.RawDividend.Value
                : 0.0;

            double totalReturnFactor = ((double)bar.RawClose + dividendAmount) / (double)previousBar.RawClose;
            double forwardClose = previousForwardClose * totalReturnFactor;
            if (!double.IsFinite(forwardClose) || forwardClose <= 0.0)
            {
                throw new InvalidOperationException(
                    $"Reconstructed forward-adjusted close became non-finite or non-positive at index {i}.");
            }

            forwardCloses[i] = forwardClose;
            previousForwardClose = forwardClose;
        }

        // Restore historical unadjusted accounting prices via backward scan of post-date split factors:
        // on ex-split date t, trading already occurs on post-split shares, so cumulativeSplitAfter
        // is applied to bar t before multiplying by bar t's SplitFactor for earlier dates (< t).
        DualPriceBar[] reconstructed = new DualPriceBar[rawBars.Length];
        decimal cumulativeSplitAfter = postDateSplitMultiplier;
        for (int i = rawBars.Length - 1; i >= 0; i--)
        {
            PairRawBar bar = rawBars[i];
            decimal? unadjustedOpen;
            decimal unadjustedClose;
            decimal unadjustedDividend;
            checked
            {
                unadjustedOpen = bar.RawOpen is { } open
                    ? open * cumulativeSplitAfter
                    : null;
                unadjustedClose = bar.RawClose * cumulativeSplitAfter;
                unadjustedDividend = (bar.RawDividend ?? 0m) * cumulativeSplitAfter;
            }

            // In auto_adjust=False Parquet convention, non-split days store 0m or null.
            decimal effectiveSplitFactor = bar.SplitFactor is null or 0m
                ? 1m
                : bar.SplitFactor.Value;

            reconstructed[i] = new DualPriceBar(
                bar.TradingDate,
                forwardCloses[i],
                unadjustedOpen,
                unadjustedClose,
                unadjustedDividend,
                IsObserved: true)
            {
                SplitFactor = effectiveSplitFactor,
            };

            if (bar.SplitFactor is > 0m and not 1m)
            {
                checked
                {
                    cumulativeSplitAfter *= bar.SplitFactor.Value;
                }
            }
        }

        return ImmutableArray.Create(reconstructed);
    }

    /// <summary>
    /// Reconstructs both legs independently and performs two-stage calendar alignment:
    /// Stage 1 (strict inner join) for statistical series and Stage 2 (common-range union with LOCF)
    /// for backtest series.
    /// </summary>
    /// <remarks>
    /// <see cref="AlignedPairData.MaxConsecutiveMissingDays"/> reports the maximum number of consecutive
    /// trading days in the common union calendar on which either leg is unobserved (<c>!IsObserved</c>).
    /// </remarks>
    public static AlignedPairData AlignPairSeries(
        string symbolY,
        ReadOnlySpan<PairRawBar> rawY,
        string symbolX,
        ReadOnlySpan<PairRawBar> rawX,
        bool strictPriceBasis = false,
        decimal postDateSplitMultiplierY = 1m,
        decimal postDateSplitMultiplierX = 1m)
    {
        PairCanonicalKey pair = PairCanonicalKey.Create(symbolY, symbolX);
        string normalizedY = symbolY.Trim().ToUpperInvariant();
        string normalizedX = symbolX.Trim().ToUpperInvariant();

        ImmutableArray<DualPriceBar> dualY = ReconstructDualPrices(rawY, strictPriceBasis, postDateSplitMultiplierY);
        ImmutableArray<DualPriceBar> dualX = ReconstructDualPrices(rawX, strictPriceBasis, postDateSplitMultiplierX);

        if (dualY.IsEmpty || dualX.IsEmpty)
        {
            return CreateEmptyAlignment(pair, normalizedY, normalizedX);
        }

        DateOnly commonStart = dualY[0].TradingDate >= dualX[0].TradingDate
            ? dualY[0].TradingDate
            : dualX[0].TradingDate;
        DateOnly commonEnd = dualY[^1].TradingDate <= dualX[^1].TradingDate
            ? dualY[^1].TradingDate
            : dualX[^1].TradingDate;

        if (commonStart > commonEnd)
        {
            return CreateEmptyAlignment(pair, normalizedY, normalizedX);
        }

        int iy = 0;
        DualPriceBar? lastObservedY = null;
        while (iy < dualY.Length && dualY[iy].TradingDate < commonStart)
        {
            lastObservedY = dualY[iy];
            iy++;
        }

        int ix = 0;
        DualPriceBar? lastObservedX = null;
        while (ix < dualX.Length && dualX[ix].TradingDate < commonStart)
        {
            lastObservedX = dualX[ix];
            ix++;
        }

        ImmutableArray<DualPriceBar>.Builder statY = ImmutableArray.CreateBuilder<DualPriceBar>();
        ImmutableArray<DualPriceBar>.Builder statX = ImmutableArray.CreateBuilder<DualPriceBar>();
        ImmutableArray<DualPriceBar>.Builder btY = ImmutableArray.CreateBuilder<DualPriceBar>();
        ImmutableArray<DualPriceBar>.Builder btX = ImmutableArray.CreateBuilder<DualPriceBar>();

        int currentMissingStreak = 0;
        int maxConsecutiveMissingDays = 0;

        while (true)
        {
            bool hasY = iy < dualY.Length && dualY[iy].TradingDate <= commonEnd;
            bool hasX = ix < dualX.Length && dualX[ix].TradingDate <= commonEnd;
            if (!hasY && !hasX)
            {
                break;
            }

            if (hasY && hasX && dualY[iy].TradingDate == dualX[ix].TradingDate)
            {
                DualPriceBar barY = dualY[iy++];
                DualPriceBar barX = dualX[ix++];
                lastObservedY = barY;
                lastObservedX = barX;

                statY.Add(barY);
                statX.Add(barX);
                btY.Add(barY);
                btX.Add(barX);
                currentMissingStreak = 0;
            }
            else if (hasY && (!hasX || dualY[iy].TradingDate < dualX[ix].TradingDate))
            {
                DualPriceBar barY = dualY[iy++];
                lastObservedY = barY;

                DualPriceBar priorX = lastObservedX
                    ?? throw new InvalidOperationException("Prior observed bar for leg X is unavailable for LOCF.");
                DualPriceBar locfX = new DualPriceBar(
                    barY.TradingDate,
                    priorX.ForwardAdjustedClose,
                    RawOpen: null,
                    priorX.RawClose,
                    RawDividend: 0m,
                    IsObserved: false)
                {
                    SplitFactor = 1m,
                };

                btY.Add(barY);
                btX.Add(locfX);

                currentMissingStreak++;
                if (currentMissingStreak > maxConsecutiveMissingDays)
                {
                    maxConsecutiveMissingDays = currentMissingStreak;
                }
            }
            else
            {
                DualPriceBar barX = dualX[ix++];
                lastObservedX = barX;

                DualPriceBar priorY = lastObservedY
                    ?? throw new InvalidOperationException("Prior observed bar for leg Y is unavailable for LOCF.");
                DualPriceBar locfY = new DualPriceBar(
                    barX.TradingDate,
                    priorY.ForwardAdjustedClose,
                    RawOpen: null,
                    priorY.RawClose,
                    RawDividend: 0m,
                    IsObserved: false)
                {
                    SplitFactor = 1m,
                };

                btY.Add(locfY);
                btX.Add(barX);

                currentMissingStreak++;
                if (currentMissingStreak > maxConsecutiveMissingDays)
                {
                    maxConsecutiveMissingDays = currentMissingStreak;
                }
            }
        }

        int innerJoinCount = statY.Count;
        int unionCount = btY.Count;
        double missingRatio = unionCount == 0
            ? 1.0
            : (double)(unionCount - innerJoinCount) / unionCount;

        return new AlignedPairData(
            pair,
            normalizedY,
            normalizedX,
            statY.ToImmutable(),
            statX.ToImmutable(),
            btY.ToImmutable(),
            btX.ToImmutable(),
            innerJoinCount,
            unionCount,
            missingRatio,
            maxConsecutiveMissingDays);
    }

    private static AlignedPairData CreateEmptyAlignment(
        PairCanonicalKey pair,
        string normalizedY,
        string normalizedX) =>
        new AlignedPairData(
            pair,
            normalizedY,
            normalizedX,
            ImmutableArray<DualPriceBar>.Empty,
            ImmutableArray<DualPriceBar>.Empty,
            ImmutableArray<DualPriceBar>.Empty,
            ImmutableArray<DualPriceBar>.Empty,
            InnerJoinCount: 0,
            UnionCount: 0,
            MissingRatio: 1.0,
            MaxConsecutiveMissingDays: 0);
}
