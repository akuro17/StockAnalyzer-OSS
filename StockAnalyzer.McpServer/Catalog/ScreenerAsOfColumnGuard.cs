using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.McpServer.Catalog;

/// <summary>Admission metadata only: it does not guarantee available values, history, membership, or an observation date.</summary>
internal sealed record ScreenerColumnTemporalCapability(string TemporalKind, bool SupportsAsOfDate);

/// <summary>
/// An as-of Column side must read bar series or point-in-time filed fundamentals. Other columns use a stored snapshot or the current scan context
/// (including RS Rating and cross-sectional values), and are refused rather than treated as historical observations.
/// </summary>
internal sealed class ScreenerAsOfColumnGuard
{
    private readonly ScreenerCatalog _catalog;

    public ScreenerAsOfColumnGuard(ScreenerCatalog catalog)
    {
        _catalog = catalog;
    }

    /// <summary>Names of the columns that stay available with an as-of date, in catalogue order.</summary>
    public IReadOnlyList<string> AllowedColumns => _catalog.Columns
        .Where(column => _catalog.FindColumn(column.Name) is { } item && IsAsOfAllowed(ScreenerCatalog.ColumnSide(item, 0)))
        .Select(column => column.Name)
        .ToList();

    private static readonly ScreenerColumnTemporalCapability BarSeries = new("barSeries", true);
    private static readonly ScreenerColumnTemporalCapability FiledPointInTime = new("filedPointInTime", true);
    private static readonly ScreenerColumnTemporalCapability CurrentContext = new("currentContext", false);

    /// <summary>The single ordered classification used by both admission and catalog disclosure; delegates aliases to the actual extractors.</summary>
    public static ScreenerColumnTemporalCapability Classify(ScreenerIndicatorSideConfig side)
        => ScreenerCatalog.ReadsFromBars(side) ? BarSeries
            : ScreenerValueExtractor.IsFiledColumn(side) ? FiledPointInTime : CurrentContext;

    private static bool IsAsOfAllowed(ScreenerIndicatorSideConfig side)
        => Classify(side).SupportsAsOfDate;

    /// <summary>
    /// Refuses the first comparison side that reads a current-context column. <paramref name="sidePaths"/> maps a leaf to the argument paths of its left and right side
    /// (a condition tree names them <c>left</c>/<c>right</c> and appends <c>.column</c>, a saved template names them <c>leftHand</c>/<c>rightHand</c>).
    /// </summary>
    public void Require(IReadOnlyList<ScreenerLeaf> leaves, Func<ScreenerLeaf, (string Left, string Right)> sidePaths, string asOfArgument)
    {
        foreach (ScreenerLeaf leaf in leaves)
        {
            (string left, string right) = sidePaths(leaf);
            Require(leaf.Entry.LeftHand, left, asOfArgument);
            if (leaf.Entry.TargetMode == RightHandTargetMode.Indicator)
            {
                Require(leaf.Entry.RightHand, right, asOfArgument);
            }
        }
    }

    private void Require(ScreenerIndicatorSideConfig? side, string path, string asOfArgument)
    {
        if (side is not { CategoryType: ScreenerItemCategoryType.Column } || IsAsOfAllowed(side))
        {
            return;
        }

        string name = side.OutputName ?? side.CustomDisplayName ?? side.DisplayName ?? "(unnamed)";
        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"Column '{name}' uses a stored snapshot or current-scan context, not a value admitted on a past date, so it cannot be combined with {asOfArgument}.",
            path,
            $"With {asOfArgument} these bar-series or point-in-time Filed columns can be used: {string.Join(", ", AllowedColumns)}. Admission does not guarantee available values or historical universe membership. Use an indicator or price side for other conditions, or omit {asOfArgument}.");
    }
}
