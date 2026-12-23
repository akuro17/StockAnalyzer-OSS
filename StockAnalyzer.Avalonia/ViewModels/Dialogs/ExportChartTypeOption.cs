using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

public sealed record ExportChartTypeOption(ChartType? Value, string DisplayName)
{
    public override string ToString() => DisplayName;

    internal static IReadOnlyList<ExportChartTypeOption> Create(IEnumerable<ChartType> types, bool includeDefault = false)
    {
        var options = new List<ExportChartTypeOption>();
        var locale = LocalizationManager.Instance;
        if (includeDefault) options.Add(new(null, locale.Get("Dialog_ExportChartImage_Batch_DefaultType")));
        foreach (var type in types.Where(t => Enum.IsDefined(t)))
            options.Add(new(type, locale.Get($"ChartType_{type}")));
        return options.AsReadOnly();
    }

    internal static string InvalidMessage => LocalizationManager.Instance.Get("Dialog_ExportChartImage_InvalidType");
}
