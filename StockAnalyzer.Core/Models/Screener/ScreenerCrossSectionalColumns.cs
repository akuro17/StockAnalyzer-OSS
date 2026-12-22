using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Watchlist;

namespace StockAnalyzer.Core.Models.Screener;

/// <summary>Which figure of a <see cref="CrossSectionalScore"/> a derived Screener column reads.</summary>
public enum CrossSectionalColumnKind
{
    /// <summary>Mid-rank percentile of the metric among the scanned symbols, 0..100 (a high value is a high metric value, not a "better" one).</summary>
    Percentile,

    /// <summary>Quartile bucket 1..4 of that percentile (4 = highest values).</summary>
    Quartile,

    /// <summary>Robust Z-score of the metric within the symbol's sector (median and MAD of the sector).</summary>
    SectorZ,
}

/// <summary>One derived Screener column: the catalog name, the internal key, the metadata column it is derived from and what it reads.</summary>
/// <param name="Name">Catalog short name, e.g. <c>Trailing P/E Percentile</c> (the registry short name of the metric plus the kind label).</param>
/// <param name="MemberName">Internal key of the column (<c>TrailingPEPercentile</c>); never a property of a row type.</param>
/// <param name="MetricMember">Canonical <see cref="WatchlistColumnRegistry"/> member name of the metadata column the metric is read from (<c>TrailingPE</c>).</param>
/// <param name="Kind">The figure this column reads.</param>
/// <param name="Category">The registry category of the metric (decides the catalog group, as for the metric column itself).</param>
/// <param name="Description">Catalog description.</param>
/// <param name="MetricName">Catalog short name of the metric column itself (<c>Trailing P/E</c>), the column to sort by instead.</param>
public sealed record CrossSectionalColumnDefinition(
    string Name,
    string MemberName,
    string MetricMember,
    CrossSectionalColumnKind Kind,
    string? Category,
    string Description,
    string MetricName)
{
    /// <summary>Source definition for a Filed relative column; null for the original metadata columns.</summary>
    public ScreenerFiledColumnDefinition? FiledMetric { get; init; }

    /// <summary>The value of this column for <paramref name="score"/>; null without a score or when the figure is undefined (a sector Z-score).</summary>
    public decimal? Select(CrossSectionalScore? score) => score is not { } s
        ? null
        : Kind switch
        {
            CrossSectionalColumnKind.Percentile => s.Percentile,
            CrossSectionalColumnKind.Quartile => s.Quartile,
            CrossSectionalColumnKind.SectorZ => s.SectorRobustZ,
            _ => null,
        };
}

/// <summary>
/// The single definition of the Screener's cross-sectional (relative) columns: for each metric of <see cref="MetricMembers"/> a percentile, a quartile and a sector robust Z-score
/// among the symbols of the scan. The catalog, the value extractor, the evaluation-context inspector and the MCP binder all read this table; no name is written anywhere else.
/// <para>
/// The columns exist only in the Screener catalog (not in <see cref="WatchlistColumnRegistry"/>, so not in the Tickers grid). Like RS Rating they are today's snapshot over the scanned
/// symbols: they are null with an as-of date, with an Offset above 0, in a backtest, and without an evaluation context.
/// </para>
/// </summary>
public static class ScreenerCrossSectionalColumns
{
    private const string SigmaScaleFormat = "0.0000";

    private static readonly (CrossSectionalColumnKind Kind, string Label, string Suffix)[] Kinds =
    {
        (CrossSectionalColumnKind.Percentile, "Percentile", "Percentile"),
        (CrossSectionalColumnKind.Quartile, "Quartile", "Quartile"),
        (CrossSectionalColumnKind.SectorZ, "Sector Z", "SectorZ"),
    };

    /// <summary>The metadata columns that have derived columns: canonical registry member names (the same names as the properties of <see cref="Portfolio.TickerMetadata"/>).</summary>
    public static IReadOnlyList<string> MetricMembers { get; } = new[]
    {
        "TrailingPE",
        "ForwardPE",
        "PriceToBook",
        "EnterpriseToEbitda",
        "ReturnOnEquity",
        "OperatingMargins",
        "RevenueGrowth",
        "EarningsGrowth",
        "DividendYield",
        "MarketCap",
    };

    /// <summary>Every derived column, metric by metric, in the order percentile, quartile, sector Z.</summary>
    public static IReadOnlyList<CrossSectionalColumnDefinition> All { get; } = Build();

    /// <summary>The additional Filed relative columns, kept separate from the original metadata catalog.</summary>
    public static IReadOnlyList<CrossSectionalColumnDefinition> Filed { get; } = BuildFiled();

    private static readonly Dictionary<string, CrossSectionalColumnDefinition> ByName = BuildLookup();

    /// <summary>A Filed relative side's underlying point-in-time input and fiscal year, if defined for the bar offset.</summary>
    public static bool TryGetFiledKey(ScreenerIndicatorSideConfig? side, out FiledLookupKey key)
    {
        key = default;
        if (side is not { Offset: 0, FiscalOffset: >= ScreenerIndicatorSideConfig.MinFiscalOffset and <= ScreenerIndicatorSideConfig.MaxFiscalOffset }
            || !TryResolve(side, out var column) || column.FiledMetric is null)
        {
            return false;
        }

        key = new FiledLookupKey(column.MetricMember, side.FiscalOffset);
        return true;
    }

    /// <summary>The derived column a Column <paramref name="side"/> names (by any of CustomDisplayName, OutputName, DisplayName; catalog name or internal key, ignoring case); false otherwise.</summary>
    public static bool TryResolve(ScreenerIndicatorSideConfig? side, out CrossSectionalColumnDefinition definition)
    {
        definition = null!;
        if (side is not { CategoryType: ScreenerItemCategoryType.Column })
        {
            return false;
        }

        return TryFind(side.CustomDisplayName, out definition)
            || TryFind(side.OutputName, out definition)
            || TryFind(side.DisplayName, out definition);
    }

    /// <summary>The derived column of that catalog name or internal key (trimmed, ignoring case); false for a blank or unknown name.</summary>
    public static bool TryFind(string? name, out CrossSectionalColumnDefinition definition)
    {
        definition = null!;
        return !string.IsNullOrWhiteSpace(name) && ByName.TryGetValue(name.Trim(), out definition!);
    }

    private static IReadOnlyList<CrossSectionalColumnDefinition> Build()
    {
        var all = new List<CrossSectionalColumnDefinition>(MetricMembers.Count * Kinds.Length);
        foreach (string member in MetricMembers)
        {
            WatchlistColumnMetadata metric = WatchlistColumnRegistry.AllColumns.SingleOrDefault(column => column.MemberName == member)
                ?? throw new InvalidOperationException($"The cross-sectional metric '{member}' is not a column of the registry.");
            string metricName = metric.DisplayName ?? metric.MemberName;
            foreach ((CrossSectionalColumnKind kind, string label, string suffix) in Kinds)
            {
                all.Add(new CrossSectionalColumnDefinition(
                    $"{metricName} {label}",
                    member + suffix,
                    member,
                    kind,
                    metric.Category,
                    Describe(kind, metricName),
                    metricName));
            }
        }

        return all;
    }

    private static IReadOnlyList<CrossSectionalColumnDefinition> BuildFiled()
    {
        var columns = new List<CrossSectionalColumnDefinition>();
        foreach (ScreenerFiledColumnDefinition metric in ScreenerFiledColumns.All)
        {
            if (!metric.SupportsCrossSectional)
                continue;

            foreach ((CrossSectionalColumnKind kind, string label, string suffix) in Kinds)
            {
                columns.Add(new CrossSectionalColumnDefinition(
                    $"{metric.Name} {label}", metric.MemberName + suffix, metric.MemberName, kind, null,
                    Describe(kind, metric.Name, filed: true),
                    metric.Name) { FiledMetric = metric });
            }
        }

        return columns.AsReadOnly();
    }

    private static Dictionary<string, CrossSectionalColumnDefinition> BuildLookup()
    {
        var lookup = new Dictionary<string, CrossSectionalColumnDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (CrossSectionalColumnDefinition definition in All.Concat(Filed))
        {
            lookup.Add(definition.Name, definition);
            lookup.Add(definition.MemberName, definition);
        }

        return lookup;
    }

    private static string Describe(CrossSectionalColumnKind kind, string metricName, bool filed = false)
        => DescribeMetric(kind, metricName) + (filed
            ? " Today's snapshot of point-in-time filed values at the same fiscalOffset (default 0); not available with an as-of date or a bar offset."
            : " Today's snapshot: not available with an as-of date or an offset.");

    private static string DescribeMetric(CrossSectionalColumnKind kind, string metricName) => kind switch
    {
        CrossSectionalColumnKind.Percentile =>
            $"Percentile (0-100) of {metricName} among the symbols of this scan; a high value means a high {metricName}, not a better one.",
        CrossSectionalColumnKind.Quartile =>
            $"Quartile (1-4) of {metricName} among the symbols of this scan (4 = highest values; the bands of the percentile).",
        _ =>
            $"Robust Z-score of {metricName} within the symbol's sector: (value - sector median) / ({SigmaScaleText} x sector MAD); needs at least {CrossSectionalMetricCalculator.MinSectorPopulationForRobustZ} symbols with a value in the sector.",
    };

    /// <summary>The MAD-to-sigma factor of the calculator shown to the user (four decimals); read from the one constant so the text follows it.</summary>
    private static string SigmaScaleText => OrderStatisticsMath.MadToSigmaDecimal.ToString(SigmaScaleFormat, CultureInfo.InvariantCulture);   // computed, not cached: the static initialisers above call Describe first
}
