namespace StockAnalyzer.Core.Models.Export;

/// <summary>
/// Selects which axis acts as the user-entered anchor when <see cref="ChartExportCustomSizingMode.CustomRatio100"/> is active.
/// In both modes, the aspect ratio contract remains Width : Height = 100 : R.
/// </summary>
public enum ChartExportRatioBaseAxis
{
    Width = 0,
    Height = 1
}
