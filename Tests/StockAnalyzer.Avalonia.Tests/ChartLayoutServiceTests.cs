using Avalonia;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using Xunit;
using System.Collections.Generic;
using System.Drawing; // For Color if needed, but likely SKColor or Avalonia Color

namespace StockAnalyzer.Avalonia.Tests
{
    public class ChartLayoutServiceTests
    {
        [Fact]
        public void CreateLayout_Candlestick_AllocatesPanels()
        {
            // Arrange
            var bounds = new Rect(0, 0, 1000, 1000);
            var chartType = ChartType.Candlestick;
            var indicators = new List<CoreIndicatorSettings>
            {
                new CoreIndicatorSettings { IsOverlay = false, IsEnabled = true }
            };

            // Act
            var layout = ChartLayoutService.CreateLayout(bounds, chartType, indicators);

            // Assert
            Assert.Single(layout.PanelAreas);
        }

        [Theory]
        [InlineData(ChartType.Renko)]
        [InlineData(ChartType.ReverseWatch)]
        public void CreateLayout_NonIndicatorChart_DoesNotAllocatePanels(ChartType chartType)
        {
            // Arrange
            var bounds = new Rect(0, 0, 1000, 1000);
            var indicators = new List<CoreIndicatorSettings>
            {
                new CoreIndicatorSettings { IsOverlay = false, IsEnabled = true }
            };

            // Act
            var layout = ChartLayoutService.CreateLayout(bounds, chartType, indicators);

            // Assert
            // These chart types set SupportsIndicators = false, so the entire indicator pass is
            // skipped and no panel is allocated even with an enabled non-overlay indicator.
            // See SA_UI_INTERACTION.md section 27.
            Assert.Empty(layout.PanelAreas);
        }

        [Fact]
        public void CreateLayout_HeikinAshi_AllocatesPanels()
        {
           // Arrange
            var bounds = new Rect(0, 0, 1000, 1000);
            var chartType = ChartType.HeikinAshi;
            var indicators = new List<CoreIndicatorSettings>
            {
                new CoreIndicatorSettings { IsOverlay = false, IsEnabled = true }
            };

            // Act
            var layout = ChartLayoutService.CreateLayout(bounds, chartType, indicators);

            // Assert
            Assert.Single(layout.PanelAreas);
        }
        [Fact]
        public void CreateLayout_WithMultiplePanels_AddsGaps()
        {
            // Arrange
            var bounds = new Rect(0, 0, 1000, 1000);
            var chartType = ChartType.Candlestick;
            var indicators = new List<CoreIndicatorSettings>
            {
                new CoreIndicatorSettings { IsOverlay = false, IsEnabled = true },
                new CoreIndicatorSettings { IsOverlay = false, IsEnabled = true }
            };

            // Act
            var layout = ChartLayoutService.CreateLayout(bounds, chartType, indicators);

            // Assert
            Assert.Equal(2, layout.PanelAreas.Count);
            
            var panel1 = layout.PanelAreas[0];
            var panel2 = layout.PanelAreas[1];
            
            // Gap should be 10
            var gap = panel2.Y - panel1.Bottom;
            Assert.Equal(10, gap);
        }

        [Fact]
        public void CreateLayout_CustomLeftMargin_ShiftsChartAreaAndPanels()
        {
            var bounds = new Rect(0, 0, 1000, 600);
            var indicators = new List<CoreIndicatorSettings>
            {
                new CoreIndicatorSettings { IsOverlay = false, IsEnabled = true }
            };

            var defaultLayout = ChartLayoutService.CreateLayout(bounds, ChartType.Candlestick, indicators);
            var customLayout = ChartLayoutService.CreateLayout(
                bounds,
                ChartType.Candlestick,
                indicators,
                customMarginLeft: 65f);

            Assert.Equal(StockAnalyzer.Core.ChartConstants.MarginLeft, defaultLayout.MarginLeft);
            Assert.Equal(65f, customLayout.MarginLeft);
            Assert.Equal(65.0, customLayout.ChartArea.Left);
            Assert.Equal(defaultLayout.ChartArea.Width - (65.0 - StockAnalyzer.Core.ChartConstants.MarginLeft), customLayout.ChartArea.Width);
            Assert.Equal(65.0, customLayout.PanelAreas[0].Left);
        }

        [Theory]
        [InlineData(ChartType.Candlestick)]
        [InlineData(ChartType.RelativePerformance)]
        [InlineData(ChartType.ReverseWatch)]
        [InlineData(ChartType.Renko)]
        [InlineData(ChartType.PointAndFigure)]
        [InlineData(ChartType.Kagi)]
        public void CreateLayout_DefaultMargins_PreserveExactGeometryWithoutPanels(ChartType chartType)
        {
            var bounds = new Rect(7, 11, 800, 600);

            var layout = ChartLayoutService.CreateLayout(bounds, chartType, indicators: null);

            Assert.Equal(bounds, layout.TotalBounds);
            Assert.Equal(10f, layout.MarginLeft);
            Assert.Equal(65f, layout.MarginRight);
            Assert.Equal(0f, layout.MarginTop);
            Assert.Equal(30f, layout.MarginBottom);
            Assert.Equal(new Rect(17, 11, 725, 570), layout.ChartArea);
            Assert.Equal(new Rect(17, 581, 725, 0), layout.VolumeArea);
            Assert.Empty(layout.PanelAreas);
        }

        [Theory]
        [InlineData(ChartType.Candlestick)]
        [InlineData(ChartType.RelativePerformance)]
        [InlineData(ChartType.ReverseWatch)]
        [InlineData(ChartType.Renko)]
        [InlineData(ChartType.PointAndFigure)]
        [InlineData(ChartType.Kagi)]
        public void CreateLayout_CustomFourEdgeMargins_PreserveExactGeometry(ChartType chartType)
        {
            var bounds = new Rect(7, 11, 800, 600);

            var layout = ChartLayoutService.CreateLayout(
                bounds, chartType, customMarginTop: 12f, customMarginBottom: 34f,
                customMarginRight: 56f, customMarginLeft: 23f);

            Assert.Equal(23f, layout.MarginLeft);
            Assert.Equal(56f, layout.MarginRight);
            Assert.Equal(12f, layout.MarginTop);
            Assert.Equal(34f, layout.MarginBottom);
            Assert.Equal(new Rect(30, 23, 721, 554), layout.ChartArea);
            Assert.Equal(new Rect(30, 577, 721, 0), layout.VolumeArea);
            Assert.Empty(layout.PanelAreas);
        }

        [Theory]
        [InlineData(0, null, null, 0)]
        [InlineData(74, null, null, 0)]
        [InlineData(75, null, null, 0)]
        [InlineData(76, null, null, 1)]
        [InlineData(78, 23f, 56f, 0)]
        [InlineData(79, 23f, 56f, 0)]
        [InlineData(80, 23f, 56f, 1)]
        public void CreateLayout_NarrowBounds_ClampAllPlotWidthsAtZero(
            double width, float? left, float? right, double expectedWidth)
        {
            var indicators = new List<CoreIndicatorSettings>
            {
                new CoreIndicatorSettings { IsOverlay = false, IsEnabled = true }
            };

            var layout = ChartLayoutService.CreateLayout(
                new Rect(7, 11, width, 600), ChartType.Candlestick, indicators,
                customMarginRight: right, customMarginLeft: left);

            Assert.Equal(expectedWidth, layout.ChartArea.Width);
            Assert.Equal(expectedWidth, layout.VolumeArea.Width);
            Assert.Equal(expectedWidth, Assert.Single(layout.PanelAreas).Width);
        }

        [Fact]
        public void CreateLayout_HiddenMainWindow_PreservesCustomHorizontalPanelGeometry()
        {
            var indicators = new List<CoreIndicatorSettings>
            {
                new CoreIndicatorSettings { IsOverlay = false, IsEnabled = true }
            };

            var layout = ChartLayoutService.CreateLayout(
                new Rect(7, 11, 800, 600), ChartType.Candlestick, indicators,
                isMainWindowVisible: false, customMarginTop: 12f, customMarginBottom: 34f,
                customMarginRight: 56f, customMarginLeft: 23f);

            Assert.Equal(new Rect(30, 23, 721, 0), layout.ChartArea);
            Assert.Equal(new Rect(30, 23, 721, 0), layout.VolumeArea);
            Assert.Equal(new Rect(30, 23, 721, 554), Assert.Single(layout.PanelAreas));
        }

        [Theory]
        [InlineData(ChartType.RelativePerformance)]
        [InlineData(ChartType.ReverseWatch)]
        [InlineData(ChartType.Renko)]
        [InlineData(ChartType.PointAndFigure)]
        [InlineData(ChartType.Kagi)]
        public void CreateLayout_CompactChartTypes_HonorBottomMarginAndCustomBottom(ChartType chartType)
        {
            var bounds = new Rect(0, 0, 800, 600);

            var defaultLayout = ChartLayoutService.CreateLayout(bounds, chartType);
            var zeroBottomLayout = ChartLayoutService.CreateLayout(bounds, chartType, customMarginBottom: 0f);
            var customBottomLayout = ChartLayoutService.CreateLayout(bounds, chartType, customMarginBottom: 40f);

            Assert.Equal(StockAnalyzer.Core.ChartConstants.MarginBottom, defaultLayout.MarginBottom);
            Assert.Equal(0f, zeroBottomLayout.MarginBottom);
            Assert.Equal(40f, customBottomLayout.MarginBottom);
            Assert.Equal(600.0 - 40.0, customBottomLayout.ChartArea.Bottom);
        }
    }
}
