using CoreSankey = StockAnalyzer.Core.Analysis.Sankey;

namespace StockAnalyzer.Avalonia.Views.Controls;

/// <summary>
/// Status outcome of a Sankey geometry layout calculation.
/// Preserved compatibility wrapper forwarding to <see cref="CoreSankey.SankeyLayoutStatus"/>.
/// </summary>
public enum SankeyLayoutStatus
{
    Ready = CoreSankey.SankeyLayoutStatus.Ready,
    NoPositiveFlow = CoreSankey.SankeyLayoutStatus.NoPositiveFlow,
    Suspended = CoreSankey.SankeyLayoutStatus.Suspended,
    Invalid = CoreSankey.SankeyLayoutStatus.Invalid
}

/// <summary>
/// Error diagnostic code for layout validation or numerical calculation failures.
/// Preserved compatibility wrapper forwarding to <see cref="CoreSankey.SankeyLayoutError"/>.
/// </summary>
public enum SankeyLayoutError
{
    None = CoreSankey.SankeyLayoutError.None,
    InvalidSnapshot = CoreSankey.SankeyLayoutError.InvalidSnapshot,
    InvalidViewport = CoreSankey.SankeyLayoutError.InvalidViewport,
    InsufficientViewport = CoreSankey.SankeyLayoutError.InsufficientViewport,
    BufferTooSmall = CoreSankey.SankeyLayoutError.BufferTooSmall,
    WorkspaceBusy = CoreSankey.SankeyLayoutError.WorkspaceBusy,
    WorkspaceDisposed = CoreSankey.SankeyLayoutError.WorkspaceDisposed,
    GeometryPrecision = CoreSankey.SankeyLayoutError.GeometryPrecision
}

/// <summary>
/// Display surface bounds in framework-neutral DIP coordinates.
/// </summary>
public readonly record struct SankeyViewport(double WidthDip, double HeightDip)
{
    internal CoreSankey.SankeyViewport ToCore() => new(WidthDip, HeightDip);
}

/// <summary>
/// Screen coordinate point in DIP.
/// </summary>
public readonly record struct SankeyScreenPoint(double X, double Y)
{
    internal static SankeyScreenPoint FromCore(CoreSankey.SankeyScreenPoint point) => new(point.X, point.Y);
}

/// <summary>
/// Calculated rectangular boundary for a node in DIP coordinates.
/// </summary>
public readonly record struct SankeyNodeGeometry(
    int NodeId,
    double X0,
    double Y0,
    double X1,
    double Y1)
{
    public double Width => X1 - X0;
    public double Height => Y1 - Y0;

    internal static SankeyNodeGeometry FromCore(CoreSankey.SankeyNodeGeometry node)
        => new(node.NodeId, node.X0, node.Y0, node.X1, node.Y1);
}

/// <summary>
/// Cubic Bézier curve defined by four control points.
/// </summary>
public readonly record struct SankeyCubic(
    SankeyScreenPoint P0,
    SankeyScreenPoint P1,
    SankeyScreenPoint P2,
    SankeyScreenPoint P3)
{
    internal static SankeyCubic FromCore(CoreSankey.SankeyCubic cubic) => new(
        SankeyScreenPoint.FromCore(cubic.P0),
        SankeyScreenPoint.FromCore(cubic.P1),
        SankeyScreenPoint.FromCore(cubic.P2),
        SankeyScreenPoint.FromCore(cubic.P3));
}

/// <summary>
/// Closed ribbon band boundary linking two nodes.
/// Formed by Upper cubic curve, vertical end line, LowerReverse cubic curve, and vertical start line.
/// </summary>
public readonly record struct SankeyBandGeometry(
    int EdgeId,
    double WidthDip,
    SankeyCubic Upper,
    SankeyCubic LowerReverse)
{
    internal static SankeyBandGeometry FromCore(CoreSankey.SankeyBandGeometry band) => new(
        band.EdgeId,
        band.WidthDip,
        SankeyCubic.FromCore(band.Upper),
        SankeyCubic.FromCore(band.LowerReverse));
}

/// <summary>
/// Overall result of a Sankey geometry layout run.
/// </summary>
public readonly record struct SankeyLayoutResult(
    SankeyLayoutStatus Status,
    int NodeCount,
    int BandCount,
    SankeyLayoutError Error)
{
    internal static SankeyLayoutResult FromCore(CoreSankey.SankeyLayoutResult result) => new(
        (SankeyLayoutStatus)result.Status,
        result.NodeCount,
        result.BandCount,
        (SankeyLayoutError)result.Error);
}
