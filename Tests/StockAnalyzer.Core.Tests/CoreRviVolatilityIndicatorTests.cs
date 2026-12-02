using Xunit;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators.Volatility;
using System.Collections.Generic;
using System.Linq;

namespace StockAnalyzer.Core.Tests
{
    public class CoreRviVolatilityIndicatorTests
    {
        private readonly List<CoreCandleData> _testData;

        public CoreRviVolatilityIndicatorTests()
        {
            _testData = new List<CoreCandleData>();
            for (int i = 0; i < 40; i++)
            {
                // Create some volatility
                decimal close = 100 + 10 * (decimal)System.Math.Sin(i / 5.0);
                _testData.Add(new CoreCandleData(new System.DateTime(2023, 1, 1).AddDays(i), close - 2, close + 5, close - 5, close, 1000));
            }
        }

        [Fact]
        public void Calculate_WithValidData_ReturnsNonNullValues()
        {
            var indicator = new CoreRviVolatilityIndicator { Period = 10 };
            indicator.Calculate(_testData);
            var result = indicator.Values;

            Assert.NotNull(result);
            Assert.Equal(_testData.Count, result.Count);

            // First value requires Period for StdDev, then another Period for the EMA of StdDev
            // StdDev first value at Period-1. StdDev diff starts at Period. EMA needs `Period` of those diffs.
            // So, first non-null is at (Period-1) + 1 + (Period-1) = 2*Period -1
            int firstNonNull = 2 * indicator.Period - 1;

            Assert.True(result.Skip(firstNonNull).All(v => v.HasValue));
        }

        [Fact]
        public void Calculate_WithEmptyData_ReturnsEmpty()
        {
            var indicator = new CoreRviVolatilityIndicator();
            indicator.Calculate(new List<CoreCandleData>());
            Assert.Empty(indicator.Values);
        }

        [Fact]
        public void Calculate_WithInsufficientData_ReturnsNulls()
        {
            var indicator = new CoreRviVolatilityIndicator { Period = 10 };
            var insufficientData = _testData.Take(18).ToList();
            indicator.Calculate(insufficientData);
            var result = indicator.Values;

            Assert.Equal(insufficientData.Count, result.Count);
            Assert.True(result.All(v => !v.HasValue));
        }

        [Fact]
        public void Calculate_PriceSourceIsEffective()
        {
            // Open uses a different shape (not a parallel shift of Close) so that
            // standard-deviation-based statistics, which are shift-invariant, genuinely differ.
            var candles = new List<CoreCandleData>();
            for (int i = 0; i < 40; i++)
            {
                decimal close = 100 + 10 * (decimal)System.Math.Sin(i / 5.0);
                decimal open = 100 + (i % 7) * 3;
                candles.Add(new CoreCandleData(new System.DateTime(2023, 1, 1).AddDays(i), open, close + 5, close - 5, close, 1000));
            }

            var closeBased = new CoreRviVolatilityIndicator { Period = 10, PriceSource = PriceType.Close };
            var openBased = new CoreRviVolatilityIndicator { Period = 10, PriceSource = PriceType.Open };
            closeBased.Calculate(candles);
            openBased.Calculate(candles);

            int lastIndex = candles.Count - 1;
            Assert.NotNull(closeBased.Values[lastIndex]);
            Assert.NotNull(openBased.Values[lastIndex]);
            Assert.NotEqual(closeBased.Values[lastIndex], openBased.Values[lastIndex]);
        }

        /// <summary>
        /// RviVolatility has no specification section; it keeps its behaviour from before 2026-12-02 (sample standard deviation, divisor N-1). The default of the StandardDeviation indicator
        /// became the population form on that date and RVI pins the sample form itself, so its default output must stay bit-identical. The expected values were taken from the implementation
        /// BEFORE that change (default RVI, Period 10, this series).
        /// </summary>
        [Fact]
        public void Calculate_DefaultIndicator_IsUnchangedByTheStandardDeviationDefault()
        {
            // The golden values below were captured on exactly this series (DeterministicCandleSeries, no drift, 40 bars, from 2025-01-01).
            const int goldenSeriesBars = 40;
            var candles = DeterministicCandleSeries.Create(goldenSeriesBars, new System.DateTime(2025, 1, 1));

            var indicator = new CoreRviVolatilityIndicator();
            indicator.Calculate(candles);

            Assert.Equal(10, indicator.Period);
            Assert.Equal(candles.Count, indicator.Values.Count);
            Assert.Null(indicator.Values[17]);
            Assert.Equal(49.432221714095395305987765630m, indicator.Values[18]);
            Assert.Equal(45.374988499683208648573545180m, indicator.Values[19]);
            Assert.Equal(47.177632959962323527400889140m, indicator.Values[25]);
            Assert.Equal(45.051130463216228924212155030m, indicator.Values[32]);
            Assert.Equal(43.082858908043622580858581330m, indicator.Values[39]);
        }
    }
}
