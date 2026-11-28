using System;
using Avalonia;
using StockAnalyzer.Avalonia.Views.Chart;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// <see cref="ViewportManager.FutureEndUnit"/> and <see cref="ViewportManager.MinVisibleDurationUnits"/> are the one owner of the right bound and of the narrowest width of a view;
/// the chart coordinator reads them instead of recomputing them. Before any data is set they have to be safe values (finite, never negative or zero width).
/// </summary>
public class ViewportManagerBoundsTests
{
    private const int LastIndex = 99;
    private const int FutureOffset = 26;
    private const double OneUnitInterval = 1d;
    private const double DefaultMinimumWidth = 10000d;
    private const int Precision = 9;

    [Fact]
    public void BeforeAnyData_BothValuesAreFiniteAndSafe()
    {
        var viewport = new ViewportManager();

        Assert.True(double.IsFinite(viewport.FutureEndUnit));
        Assert.True(viewport.FutureEndUnit >= 0d);
        Assert.True(double.IsFinite(viewport.MinVisibleDurationUnits));
        Assert.True(viewport.MinVisibleDurationUnits > 0d);
        Assert.Equal(DefaultMinimumWidth, viewport.MinVisibleDurationUnits);
    }

    [Fact]
    public void AfterTheIndexBoundsAndTheFutureOffset_FutureEndIsDataEndPlusOffset()
    {
        var viewport = new ViewportManager();

        viewport.SetDataBounds(0, LastIndex);
        viewport.SetFutureOffsetUnits(FutureOffset);

        Assert.Equal(LastIndex + FutureOffset, viewport.FutureEndUnit, Precision);
    }

    [Fact]
    public void WithoutAFutureOffset_FutureEndIsNeverBelowTheDataEnd()
    {
        var viewport = new ViewportManager();

        viewport.SetDataBounds(0, LastIndex);

        Assert.True(viewport.FutureEndUnit >= LastIndex);
    }

    [Fact]
    public void AfterTheTimeBasedBoundsAndTheFutureOffset_FutureEndIsDataEndPlusOffsetInTicks()
    {
        var viewport = new ViewportManager();
        var first = new DateTime(2024, 1, 1);
        var last = new DateTime(2024, 12, 31);
        var offset = TimeSpan.FromDays(5);

        viewport.SetDataBounds(first, last);
        viewport.SetFutureOffset(offset);

        Assert.Equal((double)last.Ticks + offset.Ticks, viewport.FutureEndUnit);
    }

    [Fact]
    public void TheMinimumWidthIsTwiceTheDataInterval_AndAnInvalidIntervalKeepsTheLastValidOne()
    {
        var viewport = new ViewportManager();

        viewport.SetDataIntervalUnits(OneUnitInterval);
        Assert.Equal(2d * OneUnitInterval, viewport.MinVisibleDurationUnits, Precision);

        viewport.SetDataIntervalUnits(0d);
        viewport.SetDataIntervalUnits(-OneUnitInterval);
        Assert.Equal(2d * OneUnitInterval, viewport.MinVisibleDurationUnits, Precision);
    }

    [Fact]
    public void PanningFarToTheRight_StopsExactlyAtFutureEnd()
    {
        var viewport = new ViewportManager { ScreenBounds = new Rect(0, 0, 1000, 500) };
        viewport.SetDataIntervalUnits(OneUnitInterval);
        viewport.SetDataBounds(0, LastIndex);
        viewport.SetFutureOffsetUnits(FutureOffset);
        viewport.ForceVisibleRange(10, 60);

        viewport.Pan(-1_000_000d);

        Assert.Equal(viewport.FutureEndUnit, viewport.VisibleEndUnit, Precision);
    }

    [Fact]
    public void ZoomingOutAsFarAsPossible_NeverMakesTheViewNarrowerThanTheMinimumOrWiderThanTheRange()
    {
        var viewport = new ViewportManager { ScreenBounds = new Rect(0, 0, 1000, 500) };
        viewport.SetDataIntervalUnits(OneUnitInterval);
        viewport.SetDataBounds(0, LastIndex);
        viewport.SetFutureOffsetUnits(FutureOffset);
        viewport.ForceVisibleRange(10, 60);

        for (int i = 0; i < 200; i++)
        {
            viewport.Zoom(0.5, 500);
        }

        double width = viewport.VisibleEndUnit - viewport.VisibleStartUnit;
        Assert.True(width <= viewport.FutureEndUnit + 1e-6);
        for (int i = 0; i < 400; i++)
        {
            viewport.Zoom(2, 500);
        }

        Assert.True(viewport.VisibleEndUnit - viewport.VisibleStartUnit >= viewport.MinVisibleDurationUnits - 1e-6);
    }
}
