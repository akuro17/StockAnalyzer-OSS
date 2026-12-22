using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Core.Rendering;

/// <summary>The five stored shapes whose exact Core drawing geometry already exists.</summary>
internal static class SavedObjectGeometryCatalog
{
    public static (DrawingValueDescriptor? Descriptor, AiChartDrawingKind? Kind) Resolve(DrawingObjectRecord record)
    {
        if (!DrawingValueCatalog.TryGetStored(record.TypeName, DrawingStoredOptions.ReadTool(record.StyleAndParameters), out var descriptor))
            return (null, null);

        AiChartDrawingKind? kind = descriptor.Name switch
        {
            DrawingValueCatalog.HorizontalLineName => AiChartDrawingKind.HorizontalLine,
            DrawingValueCatalog.VerticalLineName => AiChartDrawingKind.VerticalLine,
            DrawingValueCatalog.TrendLineName => AiChartDrawingKind.TrendLine,
            DrawingValueCatalog.RayName => AiChartDrawingKind.Ray,
            DrawingValueCatalog.ParallelChannelName => AiChartDrawingKind.ParallelChannel,
            _ => null,
        };
        return (descriptor, kind);
    }
}
