using Xunit;

namespace StockAnalyzer.Tests.E2E
{
    [Trait("Category", "E2E")]
    [Collection("E2E")]
    public class IndicatorTests
    {
        [Fact]
        public void CanAddIndicator_ThroughUI()
        {
            using var session = new T10DesktopSession(T10DesktopSession.AddCase);
            session.Run();
        }

        [Fact]
        public void Indicator_AppearsOnChart_AfterAdding()
        {
            using var session = new T10DesktopSession(T10DesktopSession.PlotCase);
            session.Run();
        }
    }
}
