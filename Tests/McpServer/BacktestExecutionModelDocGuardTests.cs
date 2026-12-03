using System.IO;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Guards the single-copy rule of the backtest "Execution model" documentation: the section lives in sa_run_backtest.md only, the optimisation and
/// walk-forward documents point to it with one line, and the section keeps the anchors that clients and the engine parity tests rely on.
/// The engine behaviour behind each rule is pinned by Tests/StockAnalyzer.Core.Tests/Backtest/ExecutionModelDocParityTests.cs.
/// </summary>
public sealed class BacktestExecutionModelDocGuardTests
{
    private const string SectionHeading = "## Execution model";
    private const string PointerText = "see the Execution model section of sa_run_backtest";

    private static string ReadToolDoc(string tool)
        => File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(), "docs", "MCP", "tools", $"{tool}.md"));

    [Fact]
    public void TheRunBacktestDocumentHoldsTheExecutionModelSectionWithItsAnchors()
    {
        string doc = ReadToolDoc("sa_run_backtest");

        int contract = doc.IndexOf("## Contract & Constraints", StringComparison.Ordinal);
        int section = doc.IndexOf(SectionHeading, StringComparison.Ordinal);
        int arguments = doc.IndexOf("## Arguments (`inputSchema`)", StringComparison.Ordinal);
        Assert.True(contract >= 0 && section > contract && arguments > section, "Execution model must sit between Contract & Constraints and Arguments.");

        string body = doc.Substring(section, arguments - section);
        foreach (string anchor in new[]
                 {
                     "(R1)", "(R2)", "(R3)", "(R4)", "(R5)", "(R6)", "(R7)", "(R8)", "(R9)", "(R10)",
                     "holdingBars = N + 1", "Time Stop", "api_specification_0160", "indicators_formulas_0063",
                     "StrictNextPeriodStart", "profitFactor swings widely when lossTrades is very small", "windows.list",
                     "tightest by price level", "the highest level for a long", "never tested on the entry bar",
                     "entry fill price and", "ALL stored bars of that frame", "changes ONLY runFingerprint",
                     "reproducibilityHash stay identical", "sa_get_symbol_coverage",
                 })
        {
            Assert.Contains(anchor, body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("sa_optimize_backtest")]
    [InlineData("sa_run_walk_forward_analysis")]
    public void TheSweepDocumentsPointToTheSectionWithoutCopyingIt(string tool)
    {
        string doc = ReadToolDoc(tool);

        Assert.Equal(1, CountOf(doc, PointerText));
        Assert.DoesNotContain(SectionHeading, doc, StringComparison.Ordinal);
        Assert.DoesNotContain("holdingBars = N + 1", doc, StringComparison.Ordinal);
        Assert.DoesNotContain("(R4)", doc, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sa_run_backtest")]
    [InlineData("sa_optimize_backtest")]
    [InlineData("sa_run_walk_forward_analysis")]
    public void TheDocumentsStayAscii(string tool)
    {
        string doc = ReadToolDoc(tool);

        Assert.True(doc.All(character => character < 128), $"{tool}.md contains a non-ASCII character.");
    }

    private static int CountOf(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
