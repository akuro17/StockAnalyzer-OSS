using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Analysis;
using Xunit;

namespace StockAnalyzer.Core.Tests.Analysis;

public class CrossTabulationCalculatorTests
{
    private static CrossTabItem Item(string? row, string? column, decimal value = 1m) => new(row, column, value);

    [Fact]
    public void NullAndEmptyInput_GiveAnEmptyResult()
    {
        foreach (var result in new[] { CrossTabulationCalculator.Calculate(null), CrossTabulationCalculator.Calculate(Array.Empty<CrossTabItem>()) })
        {
            Assert.NotNull(result);
            Assert.Equal(0, result!.TotalCount);
            Assert.Empty(result.RowKeys);
            Assert.Empty(result.ColumnKeys);
            Assert.Empty(result.NonEmptyCells);
        }
    }

    [Fact]
    public void SingleItem_IsOneCellWithShareOne()
    {
        var result = CrossTabulationCalculator.Calculate(new[] { Item("Tech", "Q4", 2.5m) })!;

        CrossTabCell cell = Assert.Single(result.NonEmptyCells);
        Assert.Equal(new CrossTabCell("Tech", "Q4", 1, 2.5m, 1m), cell);
        Assert.Equal(1, result.TotalCount);
        Assert.Equal(new[] { "Tech" }, result.RowKeys);
        Assert.Equal(new[] { "Q4" }, result.ColumnKeys);
    }

    [Fact]
    public void CountsAndSums_AreExact_AndSharesAreCountBased()
    {
        var items = new[]
        {
            Item("Tech", "Q1", 100m), Item("Tech", "Q1", 0.1m), Item("Tech", "Q4", 900m),
            Item("Energy", "Q1", 1m),
        };

        var result = CrossTabulationCalculator.Calculate(items)!;

        Assert.Equal(4, result.TotalCount);
        Assert.Equal(new CrossTabCell("Energy", "Q1", 1, 1m, 0.25m), result.NonEmptyCells[0]);
        Assert.Equal(new CrossTabCell("Tech", "Q1", 2, 100.1m, 0.5m), result.NonEmptyCells[1]);
        // the share follows the count (1 of 4), not the amount (900 of 1001.1)
        Assert.Equal(new CrossTabCell("Tech", "Q4", 1, 900m, 0.25m), result.NonEmptyCells[2]);
    }

    [Fact]
    public void NullAndBlankKeys_BecomeUnknown()
    {
        var result = CrossTabulationCalculator.Calculate(new[] { Item(null, null), Item("  ", ""), Item("Tech", " ") })!;

        Assert.Equal(new[] { "Tech", "Unknown" }, result.RowKeys);
        Assert.Equal(new[] { "Unknown" }, result.ColumnKeys);
        Assert.Equal(2, result.NonEmptyCells.Single(c => c.RowKey == "Unknown").Count);
    }

    [Fact]
    public void BlankKeyAndExplicitLowerCaseUnknown_MergeIntoOneBucket_FirstSpellingWins()
    {
        var blankFirst = CrossTabulationCalculator.Calculate(new[] { Item(null, "Q1"), Item("unknown", "Q1"), Item(" UNKNOWN ", "Q1") })!;
        var explicitFirst = CrossTabulationCalculator.Calculate(new[] { Item("unknown", "Q1"), Item(null, "Q1") })!;

        CrossTabCell merged = Assert.Single(blankFirst.NonEmptyCells);
        Assert.Equal("Unknown", merged.RowKey);
        Assert.Equal(3, merged.Count);
        Assert.Equal(new[] { "Unknown" }, blankFirst.RowKeys);

        CrossTabCell other = Assert.Single(explicitFirst.NonEmptyCells);
        Assert.Equal("unknown", other.RowKey);
        Assert.Equal(2, other.Count);
    }

    [Fact]
    public void CaseVariantKeys_Merge_AndKeepTheFirstSpelling()
    {
        var result = CrossTabulationCalculator.Calculate(new[] { Item("Tech", "q1"), Item("TECH", "Q1"), Item(" tech ", "Q1") })!;

        CrossTabCell cell = Assert.Single(result.NonEmptyCells);
        Assert.Equal(("Tech", "q1", 3), (cell.RowKey, cell.ColumnKey, cell.Count));
    }

    [Fact]
    public void Conservation_CountsAndSumsAddUpToTheInput()
    {
        var random = new Random(99);
        var rows = new[] { "A", "B", "C", null };
        var columns = new[] { "Q1", "Q2", "Q3", "Q4" };
        var items = Enumerable.Range(0, 400)
            .Select(_ => Item(rows[random.Next(rows.Length)], columns[random.Next(columns.Length)], random.Next(-500, 500) / 8m))
            .ToArray();

        var result = CrossTabulationCalculator.Calculate(items)!;

        Assert.Equal(400, result.TotalCount);
        Assert.Equal(400, result.NonEmptyCells.Sum(c => c.Count));
        Assert.Equal(items.Sum(i => i.Value), result.NonEmptyCells.Sum(c => c.Sum));
        Assert.InRange(Math.Abs(result.NonEmptyCells.Sum(c => c.ShareOfTotal) - 1m), 0m, 0.0000000000000000001m);
        Assert.All(result.NonEmptyCells, c => Assert.InRange(c.ShareOfTotal, 0m, 1m));
    }

    [Fact]
    public void OrderingIsDeterministic_UnderShuffledInput()
    {
        var items = new[]
        {
            Item("b", "Q2"), Item("A", "Q1"), Item("a", "Q10"), Item("c", "Q1"), Item("B", "Q1"),
        }.Select((item, i) => item with { Value = i }).ToArray();

        var expected = CrossTabulationCalculator.Calculate(items)!;
        Assert.Equal(new[] { "A", "b", "c" }, expected.RowKeys);
        Assert.Equal(new[] { "Q1", "Q10", "Q2" }, expected.ColumnKeys);

        var random = new Random(3);
        for (int round = 0; round < 5; round++)
        {
            var actual = CrossTabulationCalculator.Calculate(items.OrderBy(_ => random.Next()).ToArray())!;

            Assert.Equal(expected.RowKeys.Select(k => k.ToUpperInvariant()), actual.RowKeys.Select(k => k.ToUpperInvariant()));
            Assert.Equal(expected.NonEmptyCells.Select(c => (c.RowKey.ToUpperInvariant(), c.ColumnKey, c.Count, c.Sum)),
                actual.NonEmptyCells.Select(c => (c.RowKey.ToUpperInvariant(), c.ColumnKey, c.Count, c.Sum)));
        }
    }

    [Fact]
    public void DecimalSumOverflow_ReturnsNull()
    {
        var result = CrossTabulationCalculator.Calculate(new[] { Item("A", "Q1", decimal.MaxValue), Item("A", "Q1", decimal.MaxValue) });

        Assert.Null(result);
    }

    [Fact]
    public void LargeValuesInDifferentCells_DoNotOverflow()
    {
        var result = CrossTabulationCalculator.Calculate(new[] { Item("A", "Q1", decimal.MaxValue), Item("A", "Q2", decimal.MaxValue) });

        Assert.NotNull(result);
        Assert.Equal(2, result!.NonEmptyCells.Count);
    }

    [Fact]
    public void ADenseView_IsALookupWithZeroForMissingCells()
    {
        var result = CrossTabulationCalculator.Calculate(new[] { Item("A", "Q1"), Item("B", "Q2") })!;

        var lookup = result.NonEmptyCells.ToDictionary(c => (c.RowKey, c.ColumnKey));
        decimal Dense(string row, string column) => lookup.TryGetValue((row, column), out var c) ? c.Sum : 0m;

        Assert.Equal(1m, Dense("A", "Q1"));
        Assert.Equal(0m, Dense("A", "Q2"));
        Assert.Equal(2, result.NonEmptyCells.Count);
    }
}
