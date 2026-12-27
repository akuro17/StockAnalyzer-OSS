using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Single Source of Truth for Information HUD field keys, display names,
/// on-chart prefixes, and default layout ordering.
/// </summary>
public static class InformationFieldCatalog
{
    public const string LineBreakKey = "__LINE_BREAK__";

    public const string Symbol = "Symbol";
    public const string Date = "Date";
    public const string Open = "Open";
    public const string High = "High";
    public const string Low = "Low";
    public const string Close = "Close";
    public const string Change = "Change";
    public const string Ratio = "Ratio";
    public const string Volume = "Volume";

    // Specialized chart-type fields (matching DataWindowViewModel / DataWindowView)
    public const string ThreeLineBreakCount = "ThreeLineBreakCount";
    public const string KagiMove = "KagiMove";
    public const string ReversalPrice = "ReversalPrice";
    public const string RenkoCount = "RenkoCount";
    public const string UpdatePrice = "UpdatePrice";
    public const string PointAndFigureBoxCount = "PointAndFigureBoxCount";
    public const string ReverseWatchValue = "ReverseWatchValue";
    public const string ReverseWatchVolumeAverage = "ReverseWatchVolumeAverage";
    public const string TrendReversalDate = "TrendReversalDate";
    public const string TrendUpdateDate = "TrendUpdateDate";
    public const string TrendDays = "TrendDays";

    // Dynamic individual item prefixes & legacy category slots
    public const string IndicatorItemPrefix = "ind:";
    public const string DrawingItemPrefix = "drw:";
    public const string Indicators = "Indicators";
    public const string Drawings = "Drawings";

    public static readonly IReadOnlyList<string> MarketDataFieldKeys = new[]
    {
        Symbol,
        Date,
        Open,
        High,
        Low,
        Close,
        Change,
        Ratio,
        Volume,
        ThreeLineBreakCount,
        KagiMove,
        ReversalPrice,
        RenkoCount,
        UpdatePrice,
        PointAndFigureBoxCount,
        ReverseWatchValue,
        ReverseWatchVolumeAverage,
        TrendReversalDate,
        TrendUpdateDate,
        TrendDays
    };

    public static readonly IReadOnlyList<string> AllFieldKeys = new[]
    {
        Symbol,
        Date,
        Open,
        High,
        Low,
        Close,
        Change,
        Ratio,
        Volume,
        ThreeLineBreakCount,
        KagiMove,
        ReversalPrice,
        RenkoCount,
        UpdatePrice,
        PointAndFigureBoxCount,
        ReverseWatchValue,
        ReverseWatchVolumeAverage,
        TrendReversalDate,
        TrendUpdateDate,
        TrendDays,
        Indicators,
        Drawings
    };

    public static bool IsSlotKey(string? fieldKey) =>
        string.Equals(fieldKey, Indicators, StringComparison.Ordinal) ||
        string.Equals(fieldKey, Drawings, StringComparison.Ordinal);

    public static bool IsIndicatorItemKey(string? fieldKey) =>
        !string.IsNullOrEmpty(fieldKey) && fieldKey.StartsWith(IndicatorItemPrefix, StringComparison.Ordinal);

    public static bool IsDrawingItemKey(string? fieldKey) =>
        !string.IsNullOrEmpty(fieldKey) && fieldKey.StartsWith(DrawingItemPrefix, StringComparison.Ordinal);

    public static string MakeIndicatorKey(string resolvedItemKey) => IndicatorItemPrefix + resolvedItemKey;

    public static string MakeDrawingKey(string resolvedItemKey) => DrawingItemPrefix + resolvedItemKey;

    public static bool TryGetIndicatorItemKey(string? fieldKey, out string itemKey)
    {
        if (IsIndicatorItemKey(fieldKey))
        {
            itemKey = fieldKey!.Substring(IndicatorItemPrefix.Length);
            return itemKey.Length > 0;
        }
        itemKey = string.Empty;
        return false;
    }

    public static bool TryGetDrawingItemKey(string? fieldKey, out string itemKey)
    {
        if (IsDrawingItemKey(fieldKey))
        {
            itemKey = fieldKey!.Substring(DrawingItemPrefix.Length);
            return itemKey.Length > 0;
        }
        itemKey = string.Empty;
        return false;
    }

    /// <summary>
    /// Returns whether <paramref name="fieldKey"/> is displayed in the Data tab for the specified <paramref name="chartType"/>.
    /// Specialized fields (Kagi/Renko/P&amp;F/TLB/ReverseWatch/Trend) are hidden on standard charts.
    /// </summary>
    public static bool IsFieldApplicable(string? fieldKey, StockAnalyzer.Core.Models.ChartType chartType)
    {
        if (string.IsNullOrEmpty(fieldKey)) return false;
        if (string.Equals(fieldKey, LineBreakKey, StringComparison.Ordinal)) return true;
        if (IsIndicatorItemKey(fieldKey)) return chartType != StockAnalyzer.Core.Models.ChartType.ReverseWatch;
        if (IsDrawingItemKey(fieldKey)) return true;

        return fieldKey switch
        {
            Symbol or Date or Drawings => true,
            Indicators => chartType != StockAnalyzer.Core.Models.ChartType.ReverseWatch,
            Open or Close or Change or Ratio => chartType != StockAnalyzer.Core.Models.ChartType.ReverseWatch &&
                                               chartType != StockAnalyzer.Core.Models.ChartType.RelativePerformance,
            High or Low => chartType != StockAnalyzer.Core.Models.ChartType.Kagi &&
                           chartType != StockAnalyzer.Core.Models.ChartType.Renko &&
                           chartType != StockAnalyzer.Core.Models.ChartType.ThreeLineBreak &&
                           chartType != StockAnalyzer.Core.Models.ChartType.ReverseWatch &&
                           chartType != StockAnalyzer.Core.Models.ChartType.RelativePerformance,
            Volume => chartType != StockAnalyzer.Core.Models.ChartType.Kagi &&
                      chartType != StockAnalyzer.Core.Models.ChartType.Renko &&
                      chartType != StockAnalyzer.Core.Models.ChartType.PointAndFigure &&
                      chartType != StockAnalyzer.Core.Models.ChartType.ThreeLineBreak &&
                      chartType != StockAnalyzer.Core.Models.ChartType.ReverseWatch &&
                      chartType != StockAnalyzer.Core.Models.ChartType.RelativePerformance,
            ThreeLineBreakCount => chartType == StockAnalyzer.Core.Models.ChartType.ThreeLineBreak,
            KagiMove => chartType == StockAnalyzer.Core.Models.ChartType.Kagi,
            RenkoCount => chartType == StockAnalyzer.Core.Models.ChartType.Renko,
            PointAndFigureBoxCount => chartType == StockAnalyzer.Core.Models.ChartType.PointAndFigure,
            ReversalPrice => chartType is StockAnalyzer.Core.Models.ChartType.Kagi
                or StockAnalyzer.Core.Models.ChartType.Renko
                or StockAnalyzer.Core.Models.ChartType.PointAndFigure
                or StockAnalyzer.Core.Models.ChartType.ThreeLineBreak,
            UpdatePrice => chartType is StockAnalyzer.Core.Models.ChartType.Renko
                or StockAnalyzer.Core.Models.ChartType.PointAndFigure,
            TrendReversalDate or TrendUpdateDate or TrendDays =>
                chartType is StockAnalyzer.Core.Models.ChartType.Kagi
                    or StockAnalyzer.Core.Models.ChartType.Renko
                    or StockAnalyzer.Core.Models.ChartType.PointAndFigure
                    or StockAnalyzer.Core.Models.ChartType.ThreeLineBreak,
            ReverseWatchValue or ReverseWatchVolumeAverage =>
                chartType == StockAnalyzer.Core.Models.ChartType.ReverseWatch,
            _ => false
        };
    }

    public static List<InformationLayoutItemRecord> CreateDefaultLayout() => new()
    {
        Field(Symbol),
        Field(Date),
        LineBreak(),
        Field(Open),
        Field(High),
        LineBreak(),
        Field(Low),
        Field(Close),
        LineBreak(),
        Field(Change),
        Field(Ratio),
        LineBreak(),
        Field(Volume),
        Field(ThreeLineBreakCount),
        Field(KagiMove),
        Field(ReversalPrice),
        Field(RenkoCount),
        Field(UpdatePrice),
        Field(PointAndFigureBoxCount),
        Field(ReverseWatchValue),
        Field(ReverseWatchVolumeAverage),
        Field(TrendReversalDate),
        Field(TrendUpdateDate),
        Field(TrendDays)
    };

    /// <summary>
    /// Clones <paramref name="source"/> while preserving user additions/removals (deduplicating non-break keys).
    /// Returns the default layout if <paramref name="source"/> is null or empty.
    /// </summary>
    public static List<InformationLayoutItemRecord> NormalizeLayout(IReadOnlyList<InformationLayoutItemRecord>? source)
    {
        if (source == null || source.Count == 0)
        {
            return CreateDefaultLayout();
        }

        var result = new List<InformationLayoutItemRecord>(source.Count);
        var seenFields = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < source.Count; i++)
        {
            var item = source[i];
            if (item == null) continue;

            if (item.Kind == InformationItemKind.LineBreak)
            {
                result.Add(new InformationLayoutItemRecord
                {
                    EntryId = item.EntryId == Guid.Empty ? Guid.NewGuid() : item.EntryId,
                    Kind = InformationItemKind.LineBreak,
                    FieldKey = LineBreakKey,
                    IsVisible = item.IsVisible,
                    CustomFontColorArgb = null
                });
            }
            else if (!string.IsNullOrWhiteSpace(item.FieldKey) && seenFields.Add(item.FieldKey))
            {
                result.Add(new InformationLayoutItemRecord
                {
                    EntryId = item.EntryId == Guid.Empty ? Guid.NewGuid() : item.EntryId,
                    Kind = InformationItemKind.Field,
                    FieldKey = item.FieldKey,
                    IsVisible = item.IsVisible,
                    CustomFontColorArgb = item.CustomFontColorArgb
                });
            }
        }

        return result;
    }

    public static string GetPrefix(string fieldKey) => fieldKey switch
    {
        Symbol => string.Empty,
        Date => string.Empty,
        Open => "O: ",
        High => "H: ",
        Low => "L: ",
        Close => "C: ",
        Change => "Chg: ",
        Ratio => "Ratio: ",
        Volume => "Vol: ",
        ThreeLineBreakCount => "Count: ",
        KagiMove => "Move: ",
        ReversalPrice => "Rev: ",
        RenkoCount => "Count: ",
        UpdatePrice => "Upd: ",
        PointAndFigureBoxCount => "Box: ",
        ReverseWatchValue => "Val: ",
        ReverseWatchVolumeAverage => "VolAvg: ",
        TrendReversalDate => "RevDate: ",
        TrendUpdateDate => "UpdDate: ",
        TrendDays => "Days: ",
        _ => string.Empty
    };

    public static string GetDisplayName(string fieldKey, Func<string, string>? localize)
    {
        if (fieldKey == LineBreakKey) return LocalizeOrFallback(localize, "InfoField_LineBreak", "--- Line Break ---");
        if (TryGetIndicatorItemKey(fieldKey, out var indKey)) return indKey;
        if (TryGetDrawingItemKey(fieldKey, out var drwKey)) return drwKey;

        return fieldKey switch
        {
            Symbol => LocalizeOrFallback(localize, "InfoField_Symbol", "Symbol"),
            Date => LocalizeOrFallback(localize, "InfoField_Date", "Date"),
            Open => LocalizeOrFallback(localize, "Col_Open", "Open"),
            High => LocalizeOrFallback(localize, "Col_High", "High"),
            Low => LocalizeOrFallback(localize, "Col_Low", "Low"),
            Close => LocalizeOrFallback(localize, "Col_Price", "Close"),
            Change => LocalizeOrFallback(localize, "Col_Change", "Change"),
            Ratio => LocalizeOrFallback(localize, "Col_Ratio", "Ratio"),
            Volume => LocalizeOrFallback(localize, "Col_Volume", "Volume"),
            ThreeLineBreakCount => LocalizeOrFallback(localize, "InfoField_ThreeLineBreakCount", "TLB Count"),
            KagiMove => LocalizeOrFallback(localize, "InfoField_KagiMove", "Kagi Move"),
            ReversalPrice => LocalizeOrFallback(localize, "DataWindow_Row_Reversal", "Reversal"),
            RenkoCount => LocalizeOrFallback(localize, "InfoField_RenkoCount", "Renko Count"),
            UpdatePrice => LocalizeOrFallback(localize, "DataWindow_Row_Update", "Update"),
            PointAndFigureBoxCount => LocalizeOrFallback(localize, "DataWindow_Row_BoxCount", "Box Count"),
            ReverseWatchValue => LocalizeOrFallback(localize, "DataWindow_Row_Value", "RW Value"),
            ReverseWatchVolumeAverage => LocalizeOrFallback(localize, "DataWindow_Row_VolumeAverage", "RW Volume Avg"),
            TrendReversalDate => LocalizeOrFallback(localize, "DataWindow_Row_ReversalDate", "Reversal Date"),
            TrendUpdateDate => LocalizeOrFallback(localize, "DataWindow_Row_UpdateDate", "Update Date"),
            TrendDays => LocalizeOrFallback(localize, "DataWindow_Row_TrendDays", "Trend Days"),
            Indicators => LocalizeOrFallback(localize, "DataWindow_Category_Indicators", "Technical Indicators"),
            Drawings => LocalizeOrFallback(localize, "DataWindow_Category_Drawings", "Drawing Tools"),
            _ => fieldKey
        };
    }

    private static string LocalizeOrFallback(Func<string, string>? localize, string key, string fallback)
    {
        if (localize == null) return fallback;
        string s = localize(key);
        if (string.IsNullOrWhiteSpace(s) || (s.StartsWith('[') && s.EndsWith(']')))
        {
            return fallback;
        }
        return s;
    }

    public static InformationLayoutItemRecord Field(string key, bool isVisible = true) => new()
    {
        EntryId = Guid.NewGuid(),
        Kind = InformationItemKind.Field,
        FieldKey = key,
        IsVisible = isVisible
    };

    public static InformationLayoutItemRecord LineBreak() => new()
    {
        EntryId = Guid.NewGuid(),
        Kind = InformationItemKind.LineBreak,
        FieldKey = LineBreakKey,
        IsVisible = true
    };
}
