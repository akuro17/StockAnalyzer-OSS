using CoreSankey = StockAnalyzer.Core.Analysis.Sankey;

namespace StockAnalyzer.Avalonia.Views.Controls;

/// <summary>
/// Color palette definition for rendering Sankey nodes, ribbon bands, labels, and focus borders.
/// Preserved compatibility wrapper mirroring <see cref="CoreSankey.SankeyPalette"/>.
/// </summary>
public readonly record struct SankeyPalette(
    uint NodeArgb,
    uint LinkArgb,
    uint TextArgb,
    uint FocusArgb,
    uint BackgroundArgb)
{
    /// <summary>
    /// Default high-contrast dark theme palette.
    /// </summary>
    public static SankeyPalette DefaultDark => FromCore(CoreSankey.SankeyPalette.DefaultDark);

    /// <summary>
    /// Default light theme palette.
    /// </summary>
    public static SankeyPalette DefaultLight => FromCore(CoreSankey.SankeyPalette.DefaultLight);

    internal CoreSankey.SankeyPalette ToCore() => new(NodeArgb, LinkArgb, TextArgb, FocusArgb, BackgroundArgb);

    internal static SankeyPalette FromCore(CoreSankey.SankeyPalette palette)
        => new(palette.NodeArgb, palette.LinkArgb, palette.TextArgb, palette.FocusArgb, palette.BackgroundArgb);
}
