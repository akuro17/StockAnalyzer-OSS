using System.IO;
using System.Linq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Common;

/// <summary>
/// The formula of <see cref="WindowWorkingAreaFit.Compute"/>: the height is reduced to the working area only when it is larger, the minimum height follows it, and the
/// top edge moves only when the height was reduced. Rows 1-8 are the boundary table of the plan (minimum height 600, height 820, working area top 0 unless stated);
/// rows 3-5 are the fractions of a 125 and 150 percent display. The expected values follow from the formula, not from the implementation.
/// </summary>
public sealed class WindowWorkingAreaFitTests
{
    private const double HeightTolerance = 1e-9;

    [Theory]
    // scaling, workAreaHeight(px), positionY(px), minHeight, expected height (DIP), expected min height, expected positionY (px)
    [InlineData(1.00, 1040, 0, 600.0, 820.0, 600.0, 0)]                       // 1: fits
    [InlineData(1.25, 1040, 0, 600.0, 820.0, 600.0, 0)]                       // 2: 1040 / 1.25 = 832 >= 820, inside the 125 percent boundary
    [InlineData(1.25, 1000, 0, 600.0, 800.0, 600.0, 0)]                       // 3: 1000 / 1.25 = 800; bottom round(800 * 1.25) = 1000 is the bottom of the working area
    [InlineData(1.25, 999, 0, 600.0, 799.2, 600.0, 0)]                        // 4: fraction; round(799.2 * 1.25) = 999
    [InlineData(1.50, 1000, 0, 600.0, 1000.0 / 1.5, 600.0, 0)]                // 5: floating point; round(666.67 * 1.5) = 1000, not "1000.0000000000001 > 1000"
    [InlineData(1.50, 1000, 40, 600.0, 1000.0 / 1.5, 600.0, 0)]               // 6: bottom 40 + 1000 > 1000, so the top edge moves to max(0, 1000 - 1000)
    [InlineData(1.00, 500, 0, 600.0, 500.0, 500.0, 0)]                        // 7: the working area is lower than the minimum height, so the minimum follows
    [InlineData(1.00, 1040, 300, 600.0, 820.0, 600.0, 300)]                   // 8: the height fits, so the top edge is not touched even though 300 + 820 > 1040
    public void Compute_FollowsTheBoundaryTable(double scaling, int workAreaHeight, int positionY, double minHeight, double expectedHeight, double expectedMinHeight, int expectedPositionY)
    {
        WorkingAreaFitResult result = WindowWorkingAreaFit.Compute(820.0, minHeight, positionY, 0, workAreaHeight, scaling);

        Assert.Equal(expectedHeight, result.Height, HeightTolerance);
        Assert.Equal(expectedMinHeight, result.MinHeight, HeightTolerance);
        Assert.Equal(expectedPositionY, result.PositionY);
    }

    [Fact]
    public void Compute_MovesTheTopEdgeNoHigherThanTheTopOfTheWorkingArea()
    {
        // The working area starts at 40 px (a taskbar on top); the window is reduced to 1000 px and sits at 200: bottom 1200 > 1040 -> top = max(40, 1040 - 1000) = 40.
        WorkingAreaFitResult result = WindowWorkingAreaFit.Compute(820.0, 600.0, 200, 40, 1000, 1.25);

        Assert.Equal(800.0, result.Height, HeightTolerance);
        Assert.Equal(40, result.PositionY);
    }

    [Fact]
    public void Compute_KeepsTheTopEdge_WhenTheReducedWindowStillEndsInsideTheWorkingArea()
    {
        // Reduced to 800 DIP (1000 px) at top 20: bottom 1020 <= 1020 (working area 20 + 1000).
        WorkingAreaFitResult result = WindowWorkingAreaFit.Compute(820.0, 600.0, 20, 20, 1000, 1.25);

        Assert.Equal(800.0, result.Height, HeightTolerance);
        Assert.Equal(20, result.PositionY);
    }

    [Theory]
    [InlineData(double.NaN, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    [InlineData(double.NegativeInfinity, 1.0)]
    [InlineData(0.0, 1.0)]
    [InlineData(-5.0, 1.0)]
    [InlineData(820.0, 0.0)]
    [InlineData(820.0, double.NaN)]
    [InlineData(820.0, double.PositiveInfinity)]
    public void Compute_DoesNothing_ForAnUnusableHeightOrScale(double height, double scaling)
    {
        WorkingAreaFitResult result = WindowWorkingAreaFit.Compute(height, 600.0, 33, 0, 500, scaling);

        Assert.Equal(new WorkingAreaFitResult(height, 600.0, 33), result);
    }

    [Fact]
    public void Compute_DoesNothing_ForNonFiniteMinHeightOrNonPositiveWorkAreaHeight()
    {
        Assert.Equal(new WorkingAreaFitResult(820.0, double.NaN, 33),
            WindowWorkingAreaFit.Compute(820.0, double.NaN, 33, 0, 500, 1.0));
        Assert.Equal(new WorkingAreaFitResult(820.0, 600.0, 33),
            WindowWorkingAreaFit.Compute(820.0, 600.0, 33, 0, 0, 1.0));
    }

    [global::Avalonia.Headless.XUnit.AvaloniaFact]
    public void ClampHeight_ClampsTallSizeToContentWindow_WhenScreenWorkingAreaIsSmaller()
    {
        var window = new global::Avalonia.Controls.Window
        {
            Width = 400,
            SizeToContent = global::Avalonia.Controls.SizeToContent.Height,
            Content = new global::Avalonia.Controls.Border { Height = 800 }
        };
        try
        {
            window.Show();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            // FHD 150% DPI working area (1920x1008 px -> 1280x672 DIP)
            var workingArea150 = new global::Avalonia.PixelRect(0, 0, 1920, 1008);
            const double expectedMaxDip = 1008.0 / 1.5;

            WindowWorkingAreaFit.ClampHeight(window, workingArea150, 1.5);

            Assert.True(double.IsFinite(window.Height));
            Assert.Equal(expectedMaxDip, window.Height, HeightTolerance);
            Assert.Equal(expectedMaxDip, window.MaxHeight, HeightTolerance);
            Assert.Equal(global::Avalonia.Controls.SizeToContent.Manual, window.SizeToContent);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void ThePredictionModelsWindow_CallsTheFitOnOpened_AndTheOtherFixedHeightWindowsAreInTheBacklog()
    {
        string root = TestRepositoryRoot.Find();
        string window = File.ReadAllText(Path.Combine(root, "StockAnalyzer.Avalonia", "Views", "PredictionModelsWindow.axaml.cs"));
        string backlog = File.ReadAllText(Path.Combine(root, "docs", "ja", "Future_Improvements.md"));

        Assert.Contains("Opened += (_, _) => WindowWorkingAreaFit.ClampHeight(this);", window);
        foreach (string name in new[] { "RlPlaybackUiLayout.WindowHeight", "RlUiLayout.WindowHeight", "ScatterMetricUiLayout.WindowHeight" })
        {
            Assert.Contains(name, backlog);
        }
    }
}
