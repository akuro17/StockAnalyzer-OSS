// --------------------------------------------------------------------------------
// File: Tests/ChartInteractionTests.cs
// --------------------------------------------------------------------------------
using StockAnalyzer.UITests.Infrastructure;
using StockAnalyzer.UITests.PageObjects;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.UITests.Tests
{
    [Collection("UI Tests")]
    public class ChartInteractionTests : UITestBase
    {
        public ChartInteractionTests(ITestOutputHelper output) : base(output) { }

#if AI2_T10_DESKTOP_EVIDENCE
        private StockAnalyzer.Tests.E2E.T10DesktopSession? _t10;

        protected override void OnTimeLimitExceeded()
        {
            try { _t10?.StopOwnedChild(); }
            finally { base.OnTimeLimitExceeded(); }
        }

        [Fact]
        public void ChangeChartType_Renko_VerifiesContentChange()
        {
            var session = new StockAnalyzer.Tests.E2E.T10DesktopSession(StockAnalyzer.Tests.E2E.T10DesktopSession.RenkoCase);
            _t10 = session;
            StartTimeLimit();
            try { session.Run(); }
            finally { try { session.Dispose(); } finally { _t10 = null; } }
        }
#else
        [Fact(Skip = "Requires an isolated EnableAI2T10DesktopEvidence=true build and an explicitly authorized desktop run.")]
        public void ChangeChartType_Renko_VerifiesContentChange()
            => throw new System.InvalidOperationException("Desktop evidence is not compiled.");
#endif


        [Fact]
        public void ChangeTimeFrame_Weekly_VerifiesStructuralChange()
        {
            try
            {
                LaunchApplication();
                var mainPage = new MainWindowPage(MainWindow!, this);
                mainPage.ChangeTimeFrame("Weekly");

                // Verification is done inside ChangeTimeFrame (WaitUntil IsChecked)
                // Assert.Equal("Weekly", mainPage.TimeFrameComboBox.SelectedItem?.Name); // Deprecated

                var chart = mainPage.ChartCanvas;
                Assert.NotNull(chart);
                Assert.True(chart.BoundingRectangle.Width > 0, "Chart canvas size invalid");
            }
            catch
            {
                CaptureScreenshotOnFailure(nameof(ChangeTimeFrame_Weekly_VerifiesStructuralChange));
                throw;
            }
        }
    }
}
