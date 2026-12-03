using System;
using Avalonia;
using Avalonia.Controls;

namespace StockAnalyzer.Avalonia.Common;

/// <summary>The height, the minimum height (device independent pixels) and the top edge (device pixels) of a window after <see cref="WindowWorkingAreaFit.Compute"/>.</summary>
public readonly record struct WorkingAreaFitResult(double Height, double MinHeight, int PositionY);

/// <summary>
/// Keeps a window of a fixed design height inside the working area of its screen (the screen without the taskbar). At a display scale above 100 percent the
/// working area has fewer device independent pixels than the design height, so the footer of the window would fall below the screen. The height is reduced to the
/// working area only when it is larger (no factor such as 0.9: the working area itself), the minimum height follows it, and the top edge is moved up only when
/// the height was reduced and the bottom edge would still leave the working area. A window that already fits is not touched.
/// </summary>
public static class WindowWorkingAreaFit
{
    /// <summary>Pure calculation. <paramref name="scaling"/> is the display scale of the screen (1.25 for 125 percent); the top edge and the working area are in device pixels.</summary>
    public static WorkingAreaFitResult Compute(double heightDip, double minHeightDip, int positionYPixels, int workAreaYPixels, int workAreaHeightPixels, double scaling)
    {
        var unchanged = new WorkingAreaFitResult(heightDip, minHeightDip, positionYPixels);
        if (double.IsNaN(heightDip) || heightDip <= 0 || double.IsNaN(scaling) || scaling <= 0)
        {
            return unchanged;
        }

        double workAreaHeightDip = workAreaHeightPixels / scaling;
        if (heightDip <= workAreaHeightDip)
        {
            return unchanged;
        }

        double height = workAreaHeightDip;
        double minHeight = Math.Min(minHeightDip, workAreaHeightDip);
        int heightPixels = (int)Math.Round(height * scaling, MidpointRounding.AwayFromZero);
        int workAreaBottom = workAreaYPixels + workAreaHeightPixels;
        int positionY = positionYPixels + heightPixels > workAreaBottom
            ? Math.Max(workAreaYPixels, workAreaBottom - heightPixels)
            : positionYPixels;
        return new WorkingAreaFitResult(height, minHeight, positionY);
    }

    /// <summary>Applies <see cref="Compute"/> to a window that is open (call it from <c>Opened</c>). Nothing happens when no screen can be found.</summary>
    public static void ClampHeight(Window window)
    {
        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        if (screen is null)
        {
            return;
        }

        var area = screen.WorkingArea;
        var fitted = Compute(window.Height, window.MinHeight, window.Position.Y, area.Y, area.Height, screen.Scaling);
        if (fitted.Height != window.Height)
        {
            window.MinHeight = fitted.MinHeight;
            window.Height = fitted.Height;
        }

        if (fitted.PositionY != window.Position.Y)
        {
            window.Position = new PixelPoint(window.Position.X, fitted.PositionY);
        }
    }
}
