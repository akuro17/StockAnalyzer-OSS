namespace StockAnalyzer.Core.Models.Export;

/// <summary>
/// Controls how custom width and height interact when <see cref="ChartExportSizeMode.Custom"/> is selected.
/// </summary>
public enum ChartExportCustomSizingMode
{
    Free = 0,
    WindowAspectRatio = 1,
    CustomRatio100 = 2
}
