using System;
using System.IO;
using System.Linq;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Indicators;

/// <summary>
/// F-1 guard: <c>CoreIndicatorBase.CalculateParallel</c> splits one series into chunks. That is exact only for an indicator whose value at a bar is a function of a
/// fixed window of the input (SMA, Bollinger Bands). A recursive indicator (EMA, Wilder smoothing, RSI, MACD, ...) that uses it gets values that depend on the chunk
/// boundaries, i.e. on the machine and the mode. The set of users is therefore pinned to the two fixed-window indicators.
/// </summary>
public class CalculateParallelUsageGuardTests
{
    private static readonly string[] AllowedUsers =
    {
        "MovingAverages/CoreSmaIndicator.cs",
        "Volatility/CoreBollingerBandsIndicator.cs",
    };

    [Fact]
    public void OnlyTheFixedWindowIndicatorsUseTheParallelDriver()
    {
        string indicators = Path.Combine(TestRepositoryRoot.Find(), "StockAnalyzer.Core", "Models", "Indicators");
        Assert.True(Directory.Exists(indicators), $"Indicator source folder not found: {indicators}");

        var users = Directory.EnumerateFiles(indicators, "*.cs", SearchOption.AllDirectories)
            .Where(path => !string.Equals(Path.GetFileName(path), "CoreIndicatorBase.cs", StringComparison.Ordinal))
            .Where(path =>
            {
                string text = File.ReadAllText(path);
                return text.Contains("CalculateParallel(", StringComparison.Ordinal) || text.Contains("CalculateParallelAsync(", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(indicators, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        Assert.True(users.SequenceEqual(AllowedUsers.OrderBy(p => p, StringComparer.Ordinal)),
            "A new user of CalculateParallel must be a fixed-window, non-recursive indicator; add it here only with an exactness test (P1/P2 of RecursiveIndicatorSeriesInvarianceTests). " +
            $"Found: [{string.Join(", ", users)}], allowed: [{string.Join(", ", AllowedUsers)}].");
    }
}
