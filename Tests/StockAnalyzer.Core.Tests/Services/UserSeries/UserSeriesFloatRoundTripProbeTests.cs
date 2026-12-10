using System;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

/// <summary>
/// Probe P-1 of the user time-series import: the evidence for owner decision D-04 (the stored bars are copied as stored, never read as <c>decimal</c> and written again).
/// <c>Convert.ToDecimal(float)</c> keeps seven significant digits while a <c>float</c> carries about 7.2, so <c>(float)(decimal)f</c> is not always <c>f</c>.
/// The result is recorded; it never switches D-04 (the decision is fixed to the SQL splice).
/// </summary>
public sealed class UserSeriesFloatRoundTripProbeTests
{
    private const int SampleCount = 1 << 20;
    private const int Seed = 20261209;
    private const double SmallestSample = 1.0;
    private const double LargestSample = 1_000_000.0;

    private readonly ITestOutputHelper _output;

    public UserSeriesFloatRoundTripProbeTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void AFloatOfSixIntegerDigitsAndTwoDecimals_IsMovedByTheDecimalRoundTrip()
    {
        float stored = (float)123456.78m; // 123456.78125: the float nearest to the price

        float back = (float)Convert.ToDecimal(stored); // decimal 123456.8 (seven digits), whose nearest float is 123456.796875

        Assert.Equal(123456.78125f, stored);
        Assert.NotEqual(stored, back);
    }

    [Fact]
    public void APriceOfAtMostSevenDigits_SurvivesTheRoundTrip()
    {
        foreach (decimal price in new[] { 100.25m, 1.5m, 0.1m, 12345.67m, 99.99m })
        {
            float stored = (float)price;

            Assert.Equal(stored, (float)Convert.ToDecimal(stored));
        }
    }

    [Fact]
    public void ARandomSweep_RecordsHowOftenTheRoundTripMovesAFloat()
    {
        var random = new Random(Seed);
        int moved = 0;
        for (int i = 0; i < SampleCount; i++)
        {
            float stored = (float)(SmallestSample + random.NextDouble() * (LargestSample - SmallestSample));
            if ((float)Convert.ToDecimal(stored) != stored)
            {
                moved++;
            }
        }

        _output.WriteLine($"P-1: {moved} of {SampleCount} floats in [{SmallestSample}, {LargestSample}) are moved by (float)Convert.ToDecimal(f) ({100.0 * moved / SampleCount:F2}%).");
        Assert.True(moved > 0, "If no float moves, the decimal rewrite would be safe; D-04 stays the SQL splice anyway, but the premise must be re-examined.");
    }
}
