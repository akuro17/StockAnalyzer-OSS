using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.MathUtils;
using Xunit;

namespace StockAnalyzer.Core.Tests.Analysis;

public class CrossSectionalMetricCalculatorTests
{
    private static CrossSectionalObservation Obs(string symbol, decimal? value, string? sector = null) => new(symbol, sector, value);

    private static IReadOnlyList<CrossSectionalObservation> Series(params decimal[] values)
        => values.Select((v, i) => Obs("S" + i.ToString("D3"), v)).ToArray();

    [Fact]
    public void NullEmptyAndAllUnusableInput_GiveEmptyResult()
    {
        Assert.Empty(CrossSectionalMetricCalculator.Calculate(null));
        Assert.Empty(CrossSectionalMetricCalculator.Calculate(Array.Empty<CrossSectionalObservation>()));
        Assert.Empty(CrossSectionalMetricCalculator.Calculate(new[] { Obs("A", null), Obs(" ", 1m), Obs("", 2m) }));
    }

    [Fact]
    public void SingleObservation_HasPercentile50_Quartile3_RankOne()
    {
        var result = CrossSectionalMetricCalculator.Calculate(new[] { Obs("A", 7m, "Tech") });

        CrossSectionalScore score = Assert.Single(result).Value;
        Assert.Equal(1, score.RankDescending);
        Assert.Equal(50m, score.Percentile);
        Assert.Equal(3, score.Quartile);
        Assert.Equal(7m, score.SectorMedian);
        Assert.Null(score.SectorRobustZ);
    }

    [Fact]
    public void TwoObservations_AreTheExtremes()
    {
        var result = CrossSectionalMetricCalculator.Calculate(Series(1m, 2m));

        Assert.Equal(new CrossSectionalScore(2, 0m, 1, null, null), result["S000"]);
        Assert.Equal(new CrossSectionalScore(1, 100m, 4, null, null), result["S001"]);
    }

    [Fact]
    public void ThreeObservations_MiddleIsThePercentile50Bucket3()
    {
        var result = CrossSectionalMetricCalculator.Calculate(Series(10m, 20m, 30m));

        Assert.Equal(new[] { 0m, 50m, 100m }, new[] { result["S000"].Percentile, result["S001"].Percentile, result["S002"].Percentile });
        Assert.Equal(new[] { 1, 3, 4 }, new[] { result["S000"].Quartile, result["S001"].Quartile, result["S002"].Quartile });
        Assert.Equal(new[] { 3, 2, 1 }, new[] { result["S000"].RankDescending, result["S001"].RankDescending, result["S002"].RankDescending });
    }

    [Fact]
    public void FiveEquallySpacedValues_PinTheHalfOpenQuartileBoundaries()
    {
        var result = CrossSectionalMetricCalculator.Calculate(Series(10m, 20m, 30m, 40m, 50m));

        Assert.Equal(new[] { 0m, 25m, 50m, 75m, 100m }, Enumerable.Range(0, 5).Select(i => result["S00" + i].Percentile).ToArray());
        Assert.Equal(new[] { 1, 2, 3, 4, 4 }, Enumerable.Range(0, 5).Select(i => result["S00" + i].Quartile).ToArray());
        Assert.Equal(new[] { 5, 4, 3, 2, 1 }, Enumerable.Range(0, 5).Select(i => result["S00" + i].RankDescending).ToArray());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(10)]
    public void AllEqualValues_ArePercentile50_Quartile3_RankOne(int count)
    {
        var result = CrossSectionalMetricCalculator.Calculate(Series(Enumerable.Repeat(4.2m, count).ToArray()));

        Assert.Equal(count, result.Count);
        Assert.All(result.Values, score =>
        {
            Assert.Equal(1, score.RankDescending);
            Assert.Equal(50m, score.Percentile);
            Assert.Equal(3, score.Quartile);
        });
    }

    [Fact]
    public void Ties_ShareTheSmallestRankAndTheMidRankPercentile()
    {
        var result = CrossSectionalMetricCalculator.Calculate(Series(1m, 2m, 2m, 3m));

        Assert.Equal(new CrossSectionalScore(4, 0m, 1, null, null), result["S000"]);
        Assert.Equal(new CrossSectionalScore(2, 50m, 3, null, null), result["S001"]);
        Assert.Equal(new CrossSectionalScore(2, 50m, 3, null, null), result["S002"]);
        Assert.Equal(new CrossSectionalScore(1, 100m, 4, null, null), result["S003"]);
    }

    [Fact]
    public void HundredObservations_FollowTheExactDecimalFormula()
    {
        var values = Enumerable.Range(1, 100).Select(i => (decimal)i).ToArray();
        var result = CrossSectionalMetricCalculator.Calculate(Series(values));

        for (int i = 0; i < 100; i++)
        {
            CrossSectionalScore score = result["S" + i.ToString("D3")];
            Assert.Equal((decimal)i * 100m / 99m, score.Percentile);
            Assert.Equal(100 - i, score.RankDescending);
        }

        Assert.Equal(0m, result["S000"].Percentile);
        Assert.Equal(100m, result["S099"].Percentile);
        Assert.Equal(1, result["S000"].Quartile);
        Assert.Equal(4, result["S099"].Quartile);
        Assert.InRange(result.Values.Count(s => s.Quartile == 1), 24, 26);
    }

    [Fact]
    public void PercentileStaysInZeroToHundred_ForRandomTiedData()
    {
        var random = new Random(12345);
        var data = Enumerable.Range(0, 500).Select(i => Obs("R" + i, random.Next(0, 20))).ToArray();

        var result = CrossSectionalMetricCalculator.Calculate(data);

        Assert.Equal(500, result.Count);
        Assert.All(result.Values, s => Assert.InRange(s.Percentile, 0m, 100m));
        Assert.All(result.Values, s => Assert.InRange(s.Quartile, 1, 4));
    }

    [Fact]
    public void NullValuesAndBlankSymbols_AreIgnored_NotCounted()
    {
        var result = CrossSectionalMetricCalculator.Calculate(new[] { Obs("A", 1m), Obs("B", null), Obs("  ", 5m), Obs("C", 3m) });

        Assert.Equal(2, result.Count);
        Assert.Equal(0m, result["A"].Percentile);
        Assert.Equal(100m, result["C"].Percentile);
        Assert.False(result.ContainsKey("B"));
    }

    [Fact]
    public void Exclusion_HappensBeforeDeduplication_ANullFirstDuplicateDoesNotShadowALaterValidOne()
    {
        var result = CrossSectionalMetricCalculator.Calculate(new[] { Obs("A", null), Obs("a", 9m), Obs("B", 1m) });

        Assert.Equal(2, result.Count);
        Assert.Equal(100m, result["A"].Percentile);
    }

    [Fact]
    public void DuplicateSymbols_FirstValidOccurrenceWins_AndTheResultDependsOnInputOrder()
    {
        var ab = CrossSectionalMetricCalculator.Calculate(new[] { Obs("A", 1m), Obs(" a ", 9m), Obs("B", 5m) });
        var ba = CrossSectionalMetricCalculator.Calculate(new[] { Obs(" a ", 9m), Obs("A", 1m), Obs("B", 5m) });

        Assert.Equal(2, ab.Count);
        Assert.Equal(0m, ab["A"].Percentile);   // value 1 won
        Assert.Equal(100m, ba["A"].Percentile); // value 9 won
        Assert.Equal(new[] { "A", "B" }, ab.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void ResultKeysAreTrimmedAndCaseInsensitive()
    {
        var result = CrossSectionalMetricCalculator.Calculate(new[] { Obs("  7203-T ", 1m), Obs("aapl", 2m) });

        Assert.True(result.ContainsKey("7203-T"));
        Assert.True(result.ContainsKey("AAPL"));
        Assert.True(result.ContainsKey("aapl"));
    }

    [Fact]
    public void ShuffledUniqueSymbols_GiveTheSameResult()
    {
        var sectors = new[] { "Tech", "Energy", null, "Tech", "Energy", "Health" };
        var data = Enumerable.Range(0, 60).Select(i => Obs("U" + i.ToString("D2"), (i * 7 % 13) + (i % 3) * 0.5m, sectors[i % sectors.Length])).ToList();
        var expected = CrossSectionalMetricCalculator.Calculate(data);

        var random = new Random(7);
        for (int round = 0; round < 5; round++)
        {
            var shuffled = data.OrderBy(_ => random.Next()).ToList();
            var actual = CrossSectionalMetricCalculator.Calculate(shuffled);

            Assert.Equal(expected.Count, actual.Count);
            foreach (var (symbol, score) in expected)
            {
                Assert.Equal(score, actual[symbol]);
            }
        }
    }

    // ---- sector statistics ----

    [Fact]
    public void Sector_WithFiveMembers_HasMedianAndRobustZ()
    {
        var data = new[]
        {
            Obs("A", 1m, "Tech"), Obs("B", 2m, "Tech"), Obs("C", 3m, "Tech"), Obs("D", 4m, "Tech"), Obs("E", 100m, "Tech"),
        };

        var result = CrossSectionalMetricCalculator.Calculate(data);

        // median 3; absolute deviations 2,1,0,1,97 -> MAD 1 -> sigma = MadToSigmaDecimal
        Assert.All(result.Values, s => Assert.Equal(3m, s.SectorMedian));
        Assert.Equal((100m - 3m) / OrderStatisticsMath.MadToSigmaDecimal, result["E"].SectorRobustZ);
        Assert.InRange(result["E"].SectorRobustZ!.Value, 65.4m, 65.5m);
        Assert.Equal(0m, result["C"].SectorRobustZ);
        Assert.Equal((1m - 3m) / OrderStatisticsMath.MadToSigmaDecimal, result["A"].SectorRobustZ);
    }

    [Fact]
    public void Sector_OneOrTwoValuedMembers_HaveMedianButNoRobustZ()
    {
        var data = new[]
        {
            Obs("A", 10m, "Solo"),
            Obs("B", 1m, "Pair"), Obs("C", 3m, "Pair"),
        };

        var result = CrossSectionalMetricCalculator.Calculate(data);

        Assert.Equal(10m, result["A"].SectorMedian);
        Assert.Null(result["A"].SectorRobustZ);
        Assert.Equal(2m, result["B"].SectorMedian);
        Assert.Equal(2m, result["C"].SectorMedian);
        Assert.Null(result["B"].SectorRobustZ);
        Assert.Null(result["C"].SectorRobustZ);
    }

    [Fact]
    public void Sector_NullValuedMembers_DoNotCountTowardThePopulation()
    {
        var data = new[]
        {
            Obs("A", 1m, "Tech"), Obs("B", 5m, "Tech"), Obs("C", null, "Tech"),
        };

        var result = CrossSectionalMetricCalculator.Calculate(data);

        Assert.Equal(2, result.Count);
        Assert.Equal(3m, result["A"].SectorMedian);
        Assert.Null(result["A"].SectorRobustZ); // two valued members only, although three rows name the sector
    }

    [Fact]
    public void Sector_ThreeValuedMembers_AreEnoughForRobustZ()
    {
        var data = new[] { Obs("A", 1m, "Tech"), Obs("B", 2m, "Tech"), Obs("C", 6m, "Tech") };

        var result = CrossSectionalMetricCalculator.Calculate(data);

        // median 2; deviations 1,0,4 -> MAD 1
        Assert.Equal((6m - 2m) / OrderStatisticsMath.MadToSigmaDecimal, result["C"].SectorRobustZ);
        Assert.Equal(CrossSectionalMetricCalculator.MinSectorPopulationForRobustZ, 3);
    }

    [Fact]
    public void Sector_BlankOrMissing_HasNoSectorStatistics()
    {
        var data = new[] { Obs("A", 1m, null), Obs("B", 2m, ""), Obs("C", 3m, "   "), Obs("D", 4m, "Tech") };

        var result = CrossSectionalMetricCalculator.Calculate(data);

        Assert.All(new[] { "A", "B", "C" }, s =>
        {
            Assert.Null(result[s].SectorMedian);
            Assert.Null(result[s].SectorRobustZ);
        });
        Assert.Equal(4m, result["D"].SectorMedian);
    }

    [Fact]
    public void Sector_LabelsAreTrimmedAndCaseInsensitive()
    {
        var data = new[] { Obs("A", 1m, "Tech"), Obs("B", 2m, " tech "), Obs("C", 6m, "TECH") };

        var result = CrossSectionalMetricCalculator.Calculate(data);

        Assert.All(result.Values, s => Assert.Equal(2m, s.SectorMedian));
        Assert.NotNull(result["C"].SectorRobustZ);
    }

    [Fact]
    public void Sector_ZeroMad_GivesNullRobustZ_ButKeepsTheMedian()
    {
        var data = new[] { Obs("A", 5m, "Flat"), Obs("B", 5m, "Flat"), Obs("C", 5m, "Flat"), Obs("D", 9m, "Flat") };

        var result = CrossSectionalMetricCalculator.Calculate(data);

        Assert.All(result.Values, s =>
        {
            Assert.Equal(5m, s.SectorMedian);
            Assert.Null(s.SectorRobustZ);
        });
    }

    [Fact]
    public void Sector_DecimalOverflowInTheZ_GivesNull_WithoutThrowing()
    {
        var data = new[]
        {
            Obs("A", 0.00000000000000000001m, "Edge"), Obs("B", 0.00000000000000000002m, "Edge"),
            Obs("C", 0.00000000000000000003m, "Edge"), Obs("D", decimal.MaxValue, "Edge"),
        };

        var result = CrossSectionalMetricCalculator.Calculate(data);

        Assert.Null(result["D"].SectorRobustZ);
        Assert.NotNull(result["D"].SectorMedian);
        Assert.NotNull(result["A"].SectorRobustZ);
        Assert.Equal(1, result["D"].RankDescending);
    }

    [Fact]
    public void Input_IsNotMutated()
    {
        var data = new[] { Obs("B", 2m, "Tech"), Obs("A", 1m, "Tech"), Obs("C", 3m, "Tech") };
        var copy = data.ToArray();

        CrossSectionalMetricCalculator.Calculate(data);

        Assert.Equal(copy, data);
    }

    [Fact]
    public void Sectors_AreScoredIndependently_ButPercentileIsUniverseWide()
    {
        var data = new[]
        {
            Obs("A", 1m, "X"), Obs("B", 2m, "X"), Obs("C", 3m, "X"),
            Obs("D", 100m, "Y"), Obs("E", 200m, "Y"), Obs("F", 300m, "Y"),
        };

        var result = CrossSectionalMetricCalculator.Calculate(data);

        Assert.Equal(2m, result["A"].SectorMedian);
        Assert.Equal(200m, result["D"].SectorMedian);
        Assert.Equal(0m, result["A"].Percentile);
        Assert.Equal(100m, result["F"].Percentile);
        Assert.Equal(60m, result["D"].Percentile);
    }
}
