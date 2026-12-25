#nullable enable
using System;
using System.Threading.Tasks;
using StockAnalyzer.Core.Tests.Services;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Calculator;

[Collection("ChildProcess")]
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class IndicatorGoldenComparisonTests
{
    private static readonly TimeSpan FixtureWatchdog = TimeSpan.FromMinutes(2);
    private readonly ITestOutputHelper _output;

    public IndicatorGoldenComparisonTests(ITestOutputHelper output) => _output = output;

    [ChildProcessFact]
    public async Task ComparisonAndCliBoundaryFixturesPassWithoutFullGeneration()
    {
        string fixture = IndicatorGoldenProcess.ResolveAsset("test_indicator_golden_comparison.py");
        string raw = await IndicatorGoldenProcess.RunAsync(_output, fixture, FixtureWatchdog);
        Assert.Contains("indicator golden comparison fixtures: OK", raw, StringComparison.Ordinal);
    }
}
