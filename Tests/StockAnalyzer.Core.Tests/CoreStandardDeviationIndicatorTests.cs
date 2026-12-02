using Xunit;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators.Volatility;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StockAnalyzer.Core.Tests
{
    public class CoreStandardDeviationIndicatorTests
    {
        private static List<CoreCandleData> CreateTestCandles(decimal[] closes)
        {
            var startDate = DateTime.Today;
            return closes.Select((close, i) => new CoreCandleData(
                startDate.AddDays(i),
                i > 0 ? closes[i - 1] : close,
                close + 1,
                close - 1,
                close,
                1000
            )).ToList();
        }

        [Fact]
        public void Calculate_WithValidData_ReturnsCorrectStdDev()
        {
            // The expected values below are the SAMPLE form (divisor N-1); the default became the population form (2026-12-02), so the sample form is requested explicitly.
            var indicator = new CoreStandardDeviationIndicator { Period = 5, IsPopulation = false };
            var closes = new decimal[] { 10, 12, 11, 13, 10, 11, 12 };
            var candles = CreateTestCandles(closes);
            indicator.Calculate(candles);

            // Period 1: Var=1.7, StdDev=sqrt(1.7)=1.3038
            // Period 2: Var=1.3, StdDev=sqrt(1.3)=1.1402
            // Period 3: Var=1.3, StdDev=sqrt(1.3)=1.1402
            var expected = new decimal?[]
            {
                null, null, null, null,
                1.30384048104052974295438038m,
                1.14017542509913797913304524m,
                1.14017542509913797913304524m
            };

            Assert.Equal(expected.Length, indicator.Values.Count);
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i].HasValue)
                {
                    Assert.Equal(expected[i].Value, indicator.Values[i].Value, 8);
                }
                else
                {
                    Assert.Null(indicator.Values[i]);
                }
            }
        }

        [Fact]
        public void Calculate_WithNotEnoughData_ReturnsAllNulls()
        {
            var indicator = new CoreStandardDeviationIndicator { Period = 5 };
            var candles = CreateTestCandles(new decimal[] { 10, 12, 11 });
            indicator.Calculate(candles);
            Assert.Equal(3, indicator.Values.Count);
            Assert.All(indicator.Values, v => Assert.Null(v));
        }

        [Fact]
        public void Calculate_WithConstantData_ReturnsZeroStdDev()
        {
            var indicator = new CoreStandardDeviationIndicator { Period = 5 };
            var candles = CreateTestCandles(new decimal[] { 10, 10, 10, 10, 10 });
            indicator.Calculate(candles);
            Assert.Equal(0, indicator.Values.Last().Value, 4);
        }

        [Fact]
        public void Calculate_WithPeriodOne_DoesNotDivideByZero_ReturnsZero()
        {
            var indicator = new CoreStandardDeviationIndicator { Period = 1 };
            var candles = CreateTestCandles(new decimal[] { 10, 12, 14 });
            var result = indicator.Calculate(candles);

            Assert.True(result.IsSuccessful);
            Assert.Equal(3, indicator.Values.Count);
            // Single period has 0 variance / standard deviation
            Assert.All(indicator.Values, v => Assert.Equal(0m, v));
        }

        [Fact]
        public void Calculate_WithIsPopulationTrue_CalculatesPopulationVariance()
        {
            // Closes: [10, 12, 14], Mean = 12. SumSqDiff = (10-12)^2 + (12-12)^2 + (14-12)^2 = 8
            // Population Variance = 8 / 3 = 2.66666667, StdDev = Sqrt(8/3) ~ 1.63299316m
            var indicator = new CoreStandardDeviationIndicator { Period = 3, IsPopulation = true };
            var candles = CreateTestCandles(new decimal[] { 10, 12, 14 });
            indicator.Calculate(candles);

            Assert.Equal(3, indicator.Values.Count);
            Assert.Null(indicator.Values[0]);
            Assert.Null(indicator.Values[1]);
            Assert.Equal(1.63299316m, indicator.Values[2]!.Value, 6);
        }

        private static readonly System.Text.Json.JsonSerializerOptions WorkspaceOptions = new() { TypeInfoResolver = StockAnalyzer.Core.Serialization.WorkspacePolymorphicResolver.CreateResolver() };

        [Fact]
        public void Defaults_ArePopulationOnEveryPath()
        {
            // Population (divisor N) is the default since 2026-12-02: the same definition as Bollinger Bands and the Z-Score (docs/indicators_formulas.md, decision B1 2026-10-28).
            Assert.True(new CoreStandardDeviationIndicator().IsPopulation);
            Assert.True(new StockAnalyzer.Core.Models.Parameters.CoreStandardDeviationParameter().IsPopulation);

            var registered = Assert.IsType<StockAnalyzer.Core.Models.Parameters.CoreStandardDeviationParameter>(
                DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == IndicatorType.StandardDeviation).ParameterObject);
            Assert.True(registered.IsPopulation);

            var instancePath = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.StandardDeviation)!.GetDefaultSettings().ParameterObject;
            Assert.True(Assert.IsType<StockAnalyzer.Core.Models.Parameters.CoreStandardDeviationParameter>(instancePath).IsPopulation);
        }

        [Fact]
        public void Calculate_Default_EqualsTheSigmaOfBollingerBandsOfTheSamePeriod()
        {
            const int seriesBars = 60;
            const decimal driftPerBar = 0.1m;
            const decimal bandMultiplier = 2.0m;
            var candles = DeterministicCandleSeries.Create(seriesBars, DateTime.Today, driftPerBar);

            var stdDev = new CoreStandardDeviationIndicator();
            var bollinger = new CoreBollingerBandsIndicator { Period = stdDev.Period, StdDevMultiplier = bandMultiplier };
            stdDev.Calculate(candles);
            bollinger.Calculate(candles);

            int compared = 0;
            for (int i = 0; i < candles.Count; i++)
            {
                if (!stdDev.Values[i].HasValue)
                {
                    Assert.Null(bollinger.UpperBand[i]);
                    continue;
                }

                decimal sigmaOfBands = (bollinger.UpperBand[i]!.Value - bollinger.MiddleBand[i]!.Value) / bandMultiplier;
                Assert.Equal(sigmaOfBands, stdDev.Values[i]!.Value);
                compared++;
            }

            Assert.Equal(candles.Count - stdDev.Period + 1, compared);
        }

        [Fact]
        public void ParameterJson_WithoutIsPopulationKey_ReadsAsPopulation_AndAnExplicitKeyIsKept()
        {
            // A parameter saved before 2026-10-05 (the date IsPopulation was introduced) has no key: it reads as the new default (population). A saved key is never overridden.
            var missing = Assert.IsType<StockAnalyzer.Core.Models.Parameters.CoreStandardDeviationParameter>(
                System.Text.Json.JsonSerializer.Deserialize<CoreIndicatorParameterBase>(
                    "{\"$type\":\"CoreStandardDeviationParameter\",\"Period\":20}", WorkspaceOptions));
            Assert.True(missing.IsPopulation);
            Assert.Equal(20, missing.Period);

            var sample = Assert.IsType<StockAnalyzer.Core.Models.Parameters.CoreStandardDeviationParameter>(
                System.Text.Json.JsonSerializer.Deserialize<CoreIndicatorParameterBase>(
                    "{\"$type\":\"CoreStandardDeviationParameter\",\"Period\":20,\"IsPopulation\":false}", WorkspaceOptions));
            Assert.False(sample.IsPopulation);
        }

        [Fact]
        public void Period_Setter_ClampsToMinimumOfOne()
        {
            var indicator = new CoreStandardDeviationIndicator { Period = 0 };
            Assert.Equal(1, indicator.Period);

            indicator.Period = -5;
            Assert.Equal(1, indicator.Period);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(10001)]
        public void Parameter_Validate_ThrowsArgumentOutOfRangeException(int invalidPeriod)
        {
            var param = new StockAnalyzer.Core.Models.Parameters.CoreStandardDeviationParameter { Period = invalidPeriod };
            Assert.Throws<ArgumentOutOfRangeException>(() => param.Validate());
        }
    }
}
