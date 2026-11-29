using System;
using System.Collections.Generic;
using System.Linq;

namespace StockAnalyzer.Core.Analysis;

/// <summary>One record of a two-way tabulation (for example sector x quartile).</summary>
/// <param name="RowKey">Row label; null or white space becomes <see cref="CrossTabulationCalculator.UnknownKey"/>.</param>
/// <param name="ColumnKey">Column label; null or white space becomes <see cref="CrossTabulationCalculator.UnknownKey"/>.</param>
/// <param name="Value">Amount summed into the cell (any unit; the cell keeps the same unit).</param>
public readonly record struct CrossTabItem(string? RowKey, string? ColumnKey, decimal Value);

/// <summary>One non-empty cell of a <see cref="CrossTabResult"/>.</summary>
/// <param name="RowKey">Row label (spelling of its first occurrence).</param>
/// <param name="ColumnKey">Column label (spelling of its first occurrence).</param>
/// <param name="Count">Number of records in the cell.</param>
/// <param name="Sum">Exact decimal sum of the record values, in the unit of the values.</param>
/// <param name="ShareOfTotal">COUNT-based share <c>Count / TotalCount</c> in [0, 1] (NOT a share of <see cref="Sum"/>); not rounded.</param>
public sealed record CrossTabCell(string RowKey, string ColumnKey, int Count, decimal Sum, decimal ShareOfTotal);

/// <summary>Sparse two-way tabulation. A dense matrix is the lookup of <see cref="NonEmptyCells"/> with zero for a missing cell; the Core allocates none.</summary>
/// <param name="RowKeys">Distinct row labels, sorted ignoring case (ordinal tie-break).</param>
/// <param name="ColumnKeys">Distinct column labels, sorted the same way.</param>
/// <param name="NonEmptyCells">Cells with at least one record, sorted by row label then column label.</param>
/// <param name="TotalCount">Number of records tabulated.</param>
public sealed record CrossTabResult(
    IReadOnlyList<string> RowKeys,
    IReadOnlyList<string> ColumnKeys,
    IReadOnlyList<CrossTabCell> NonEmptyCells,
    int TotalCount);

/// <summary>
/// Pure two-way count/sum tabulation. Keys are trimmed and merged ignoring case; a blank key and an explicit "unknown" label land in the same bucket, labelled with whichever
/// spelling occurs first in the input.
/// </summary>
public static class CrossTabulationCalculator
{
    /// <summary>Label of a null or blank key.</summary>
    public const string UnknownKey = "Unknown";

    private static readonly IComparer<string> KeyOrder = Comparer<string>.Create(
        (left, right) =>
        {
            int ignoringCase = StringComparer.OrdinalIgnoreCase.Compare(left, right);
            return ignoringCase != 0 ? ignoringCase : StringComparer.Ordinal.Compare(left, right);
        });

    /// <summary>Tabulates <paramref name="items"/>. Null or empty input gives an empty result; the result is null only when a decimal sum overflows.</summary>
    public static CrossTabResult? Calculate(IReadOnlyList<CrossTabItem>? items)
    {
        if (items is null || items.Count == 0)
        {
            return new CrossTabResult(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<CrossTabCell>(), 0);
        }

        var rowSpelling = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var columnSpelling = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var accumulators = new Dictionary<(string Row, string Column), Accumulator>();

        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                string row = Canonical(items[i].RowKey, rowSpelling);
                string column = Canonical(items[i].ColumnKey, columnSpelling);
                if (!accumulators.TryGetValue((row, column), out Accumulator? accumulator))
                {
                    accumulator = new Accumulator();
                    accumulators[(row, column)] = accumulator;
                }

                accumulator.Count++;
                accumulator.Sum += items[i].Value;
            }
        }
        catch (OverflowException)
        {
            return null;
        }

        int total = items.Count;
        var cells = accumulators
            .Select(pair => new CrossTabCell(pair.Key.Row, pair.Key.Column, pair.Value.Count, pair.Value.Sum, (decimal)pair.Value.Count / total))
            .OrderBy(cell => cell.RowKey, KeyOrder)
            .ThenBy(cell => cell.ColumnKey, KeyOrder)
            .ToArray();

        return new CrossTabResult(
            rowSpelling.Values.OrderBy(key => key, KeyOrder).ToArray(),
            columnSpelling.Values.OrderBy(key => key, KeyOrder).ToArray(),
            cells,
            total);
    }

    /// <summary>The label of <paramref name="key"/>: trimmed, blank replaced by <see cref="UnknownKey"/>, and the spelling that first occurred for that case-insensitive key.</summary>
    private static string Canonical(string? key, Dictionary<string, string> spelling)
    {
        string trimmed = string.IsNullOrWhiteSpace(key) ? UnknownKey : key.Trim();
        if (!spelling.TryGetValue(trimmed, out string? first))
        {
            spelling[trimmed] = trimmed;
            first = trimmed;
        }

        return first;
    }

    private sealed class Accumulator
    {
        public int Count { get; set; }

        public decimal Sum { get; set; }
    }
}
