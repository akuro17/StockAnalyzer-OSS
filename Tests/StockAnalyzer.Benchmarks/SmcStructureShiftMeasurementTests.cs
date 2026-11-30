using System;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Benchmarks
{
    /// <summary>
    /// Measurement-only record (time and allocated bytes) of how much of the four structure-based SMC indicators (MSS, Liquidity Sweep, Order Block, Breaker Block) is the repeated
    /// structure-shift pass (<c>StructureShiftEngine.Analyze</c>, the same call every one of them makes through <c>SmcAnalysisEngine.AnalyzeStructureShifts</c>). There is no pass/fail threshold on
    /// the numbers; the coarse gate below only states whether a shared cache is worth a prototype (plan WebaiSmcPyAuditReview1130 Run 5, W-5, decision D-8 = A). The Benchmarks sources are
    /// compiled into <c>Tests/StockAnalyzer.Tests.csproj</c> as well, so the Slow trait is what keeps this class out of the Fast loop; the Baseline run executes it (D-14 = A).
    /// </summary>
    [Trait(TestTraits.CategoryKey, TestTraits.Slow)]
    public class SmcStructureShiftMeasurementTests
    {
        private const int IndicatorCount = 4;
        private const double ShareGate = 0.30;
        private const double SavingGateMs = 5.0;
        private readonly ITestOutputHelper _output;

        public SmcStructureShiftMeasurementTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void Measure_StructureShiftShareOfTheFourSmcIndicators()
        {
            var factory = new IndicatorFactory();
            IndicatorType[] types =
            {
                IndicatorType.SmcMarketStructureShift,
                IndicatorType.SmcLiquiditySweep,
                IndicatorType.SmcOrderBlock,
                IndicatorType.SmcBreakerBlock,
            };
            Assert.Equal(IndicatorCount, types.Length);

            foreach (int length in new[] { PatternFlagPerformanceMeasurementTests.SeriesLength, PatternFlagPerformanceMeasurementTests.LargeSeriesLength })
            {
                CoreCandleData[] candles = PatternFlagPerformanceMeasurementTests.CreateCandles(length);
                CandleData[] bars = candles.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();

                double totalIndicatorMs = 0;
                foreach (IndicatorType type in types)
                {
                    var (ms, bytes) = PatternFlagPerformanceMeasurementTests.Measure(() =>
                    {
                        var result = factory.Create(type)!.Calculate(candles);
                        Assert.True(result.IsSuccessful);
                    });
                    totalIndicatorMs += ms;
                    _output.WriteLine(FormattableString.Invariant($"SMC-SHARE {type}, {length} bars: median {ms:F2} ms, {bytes / 1024.0:F1} KiB allocated"));
                }

                // The same parameters the SMC engines hand to the shared pass (SmcAnalysisEngine.AnalyzeStructureShifts): both sides, the SMC ZigZag default, every other field at its default.
                var shiftParameter = new CoreStructureShiftParameter
                {
                    DirectionMode = PatternDirectionMode.Both,
                    ZigZagThresholdPercent = PatternFlagParameterLimits.SmcZigZagDefault,
                };

                var (contextMs, contextBytes) = PatternFlagPerformanceMeasurementTests.Measure(() => _ = new PatternSeriesContext(bars, bars.Length));
                var (withContextMs, withContextBytes) = PatternFlagPerformanceMeasurementTests.Measure(() =>
                {
                    var context = new PatternSeriesContext(bars, bars.Length);
                    Assert.NotNull(StructureShiftEngine.Analyze(context, shiftParameter));
                });

                // A fresh context per run (each indicator builds its own), minus the cost of building it: the pass itself.
                double analyzeMs = Math.Max(0.0, withContextMs - contextMs);
                long analyzeBytes = Math.Max(0L, withContextBytes - contextBytes);
                double share = IndicatorCount * analyzeMs / totalIndicatorMs;
                double savingMs = (IndicatorCount - 1) * analyzeMs;
                _output.WriteLine(FormattableString.Invariant(
                    $"SMC-SHARE StructureShiftEngine.Analyze, {length} bars: median {analyzeMs:F2} ms, {analyzeBytes / 1024.0:F1} KiB allocated (context alone {contextMs:F3} ms, {contextBytes / 1024.0:F1} KiB)"));
                _output.WriteLine(
                    FormattableString.Invariant($"SMC-SHARE {length} bars: sum of the four indicators {totalIndicatorMs:F2} ms; share = {IndicatorCount} x analyze / sum = {share:F3}; saving upper bound = {IndicatorCount - 1} x analyze = {savingMs:F2} ms; ") +
                    FormattableString.Invariant($"coarse gate (share >= {ShareGate:F2} and saving >= {SavingGateMs:F1} ms) = {(share >= ShareGate && savingMs >= SavingGateMs ? "PASS" : "FAIL")}"));
            }
        }
    }
}
