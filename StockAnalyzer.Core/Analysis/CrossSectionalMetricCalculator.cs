using System;
using System.Collections.Generic;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Analysis;

/// <summary>One symbol's value of a single metric on a single date, with the sector it is compared within.</summary>
/// <param name="Symbol">Symbol key of the result; a blank symbol is ignored.</param>
/// <param name="Sector">Sector label; a null or white-space label means "no sector" (no sector statistics). Labels are trimmed and compared ignoring case.</param>
/// <param name="Value">Metric value in the metric's own unit; null means "not available" and the observation is ignored.</param>
public readonly record struct CrossSectionalObservation(string Symbol, string? Sector, decimal? Value);

/// <summary>Position of one symbol inside the universe (and inside its sector) for one metric. Every figure is dimensionless.</summary>
/// <param name="RankDescending">1-based competition rank, the largest value is 1; equal values share the smallest rank of their group (1 + number of strictly larger values).</param>
/// <param name="Percentile">Mid-rank percentile in [0, 100]: <c>(less + 0.5 * (equal - 1)) * 100 / (N - 1)</c>; 50 for N = 1 and for N equal values. Not rounded.</param>
/// <param name="Quartile">
/// Bucket 1..4 from <see cref="Percentile"/> with half-open intervals <c>[0, 25) -> 1</c>, <c>[25, 50) -> 2</c>, <c>[50, 75) -> 3</c>, <c>[75, 100] -> 4</c>: a percentile of exactly 25, 50 or 75
/// belongs to the UPPER bucket. N = 1 and a universe of equal values give 3; the same bands apply for every N.
/// </param>
/// <param name="SectorMedian">Type 7 median of the sector's values (the symbol's own value included); null without a sector.</param>
/// <param name="SectorRobustZ">
/// <c>(Value - SectorMedian) / (MAD * 1.4826...)</c> with the raw median absolute deviation of the sector; null without a sector, for fewer than
/// <see cref="CrossSectionalMetricCalculator.MinSectorPopulationForRobustZ"/> valued sector members, for a zero MAD, or when the decimal arithmetic overflows.
/// </param>
public readonly record struct CrossSectionalScore(
    int RankDescending,
    decimal Percentile,
    int Quartile,
    decimal? SectorMedian,
    decimal? SectorRobustZ);

/// <summary>
/// Pure cross-sectional scoring of one metric over a symbol universe (percentile, quartile, rank, sector-relative median and robust Z). All arithmetic is
/// <see cref="decimal"/>. Not a hot path: one sorted copy of the values per call. Undefined results are null or omitted; nothing throws for data-dependent input.
/// <para>
/// This is not <see cref="RsRatingCalculator"/> (a 1-99 rating with its own rank direction) and not <c>SeriesSummary.PercentileRankOfLatest</c> (a time-series rank): the names
/// <see cref="CrossSectionalScore.Percentile"/> and <see cref="CrossSectionalScore.RankDescending"/> are deliberately different.
/// </para>
/// </summary>
public static class CrossSectionalMetricCalculator
{
    /// <summary>Smallest number of valued sector members for which <see cref="CrossSectionalScore.SectorRobustZ"/> is defined.</summary>
    public const int MinSectorPopulationForRobustZ = 3;

    /// <summary>Percentile below which the quartile is 1.</summary>
    public const decimal QuartileLowerPercentile = 25m;

    /// <summary>Percentile below which the quartile is 2.</summary>
    public const decimal QuartileMiddlePercentile = 50m;

    /// <summary>Percentile below which the quartile is 3; from here on it is 4.</summary>
    public const decimal QuartileUpperPercentile = 75m;

    private const decimal PercentScale = 100m;
    private const decimal TieMidRankWeight = 0.5m;
    private const decimal SinglePopulationPercentile = 50m;

    /// <summary>
    /// Scores every usable observation. Observations with a blank symbol or a null value are dropped first; then, over the remaining sequence in input order, the first
    /// occurrence of each symbol (trimmed, ignoring case) wins and later duplicates are ignored. The result is keyed by the trimmed symbol, ignoring case; it is empty when no
    /// observation is usable.
    /// </summary>
    public static IReadOnlyDictionary<string, CrossSectionalScore> Calculate(IReadOnlyList<CrossSectionalObservation>? observations)
    {
        var result = new Dictionary<string, CrossSectionalScore>(StringComparer.OrdinalIgnoreCase);
        if (observations is null || observations.Count == 0)
        {
            return result;
        }

        var kept = new List<(string Symbol, string? SectorKey, decimal Value)>(observations.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < observations.Count; i++)
        {
            CrossSectionalObservation observation = observations[i];
            if (string.IsNullOrWhiteSpace(observation.Symbol) || observation.Value is not { } value)
            {
                continue;
            }

            string symbol = observation.Symbol.Trim();
            if (!seen.Add(symbol))
            {
                continue;
            }

            string? sectorKey = string.IsNullOrWhiteSpace(observation.Sector) ? null : observation.Sector.Trim();
            kept.Add((symbol, sectorKey, value));
        }

        int count = kept.Count;
        if (count == 0)
        {
            return result;
        }

        var sorted = new decimal[count];
        for (int i = 0; i < count; i++)
        {
            sorted[i] = kept[i].Value;
        }

        Array.Sort(sorted);

        Dictionary<string, SectorStatistics> sectors = BuildSectorStatistics(kept);

        foreach ((string symbol, string? sectorKey, decimal value) in kept)
        {
            int lowerBound = LowerBound(sorted, value);
            int upperBound = UpperBound(sorted, value);
            int less = lowerBound;
            int equal = upperBound - lowerBound;
            int greater = count - upperBound;

            decimal percentile = count == 1
                ? SinglePopulationPercentile
                : (((decimal)less) + (TieMidRankWeight * (equal - 1))) * PercentScale / (count - 1);

            decimal? sectorMedian = null;
            decimal? sectorRobustZ = null;
            if (sectorKey is not null && sectors.TryGetValue(sectorKey, out SectorStatistics? statistics))
            {
                sectorMedian = statistics.Median;
                sectorRobustZ = statistics.RobustZ(value);
            }

            result[symbol] = new CrossSectionalScore(1 + greater, percentile, QuartileOf(percentile), sectorMedian, sectorRobustZ);
        }

        return result;
    }

    private static int QuartileOf(decimal percentile)
    {
        if (percentile < QuartileLowerPercentile)
        {
            return 1;
        }

        if (percentile < QuartileMiddlePercentile)
        {
            return 2;
        }

        return percentile < QuartileUpperPercentile ? 3 : 4;
    }

    /// <summary>Per-sector median and scaled MAD, computed once per sector. Every order-statistics call gets its own copy because those functions permute their input.</summary>
    private static Dictionary<string, SectorStatistics> BuildSectorStatistics(List<(string Symbol, string? SectorKey, decimal Value)> kept)
    {
        var groups = new Dictionary<string, List<decimal>>(StringComparer.OrdinalIgnoreCase);
        foreach ((_, string? sectorKey, decimal value) in kept)
        {
            if (sectorKey is null)
            {
                continue;
            }

            if (!groups.TryGetValue(sectorKey, out List<decimal>? members))
            {
                members = new List<decimal>();
                groups[sectorKey] = members;
            }

            members.Add(value);
        }

        var statistics = new Dictionary<string, SectorStatistics>(StringComparer.OrdinalIgnoreCase);
        foreach ((string sectorKey, List<decimal> members) in groups)
        {
            decimal[] medianCopy = members.ToArray();
            decimal? median = OrderStatisticsMath.Median<decimal>(medianCopy);

            decimal? sigma = null;
            if (members.Count >= MinSectorPopulationForRobustZ)
            {
                decimal[] madCopy = members.ToArray();
                decimal[] scratch = new decimal[madCopy.Length];
                decimal? mad = OrderStatisticsMath.MedianAbsoluteDeviation<decimal>(madCopy, scratch);
                if (mad is { } rawMad && rawMad != 0m)
                {
                    sigma = ScaleToSigma(rawMad);
                }
            }

            statistics[sectorKey] = new SectorStatistics(median, sigma);
        }

        return statistics;
    }

    private static decimal? ScaleToSigma(decimal mad)
    {
        try
        {
            decimal sigma = mad * OrderStatisticsMath.MadToSigmaDecimal;
            return sigma == 0m ? null : sigma;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>First index whose element is not smaller than <paramref name="value"/> (the number of strictly smaller elements).</summary>
    private static int LowerBound(decimal[] sorted, decimal value)
    {
        int low = 0;
        int high = sorted.Length;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (sorted[middle] < value)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>First index whose element is larger than <paramref name="value"/> (the number of elements not larger than it).</summary>
    private static int UpperBound(decimal[] sorted, decimal value)
    {
        int low = 0;
        int high = sorted.Length;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (sorted[middle] <= value)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private sealed class SectorStatistics(decimal? median, decimal? sigma)
    {
        public decimal? Median { get; } = median;

        public decimal? RobustZ(decimal value)
        {
            if (Median is not { } center || sigma is not { } scale)
            {
                return null;
            }

            try
            {
                return (value - center) / scale;
            }
            catch (OverflowException)
            {
                return null;
            }
        }
    }
}
