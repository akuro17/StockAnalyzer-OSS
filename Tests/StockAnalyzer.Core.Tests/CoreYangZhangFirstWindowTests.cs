using Xunit;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Volatility;
using StockAnalyzer.Core.Models.Parameters;
using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Tests
{
    public class CoreYangZhangFirstWindowTests
    {
        private const int Period = 4;

        private static List<CoreCandleData> CreateCandles()
        {
            var start = DateTime.Today;
            var rows = new (decimal O, decimal H, decimal L, decimal C)[]
            {
                (100m, 103m, 98m, 101m),
                (102m, 106m, 100m, 105m),
                (104m, 107m, 101m, 102m),
                (103m, 108m, 102m, 107m),
                (109m, 112m, 105m, 106m),
                (105m, 109m, 103m, 108m),
                (110m, 113m, 107m, 109m),
            };
            var list = new List<CoreCandleData>();
            for (int i = 0; i < rows.Length; i++)
            {
                list.Add(new CoreCandleData(start.AddDays(i), rows[i].O, rows[i].H, rows[i].L, rows[i].C, 1000));
            }
            return list;
        }

        // Independent oracle over bars [first..last] (window of `period` bars, all overnight terms defined). `period` defaults to Period (4), so the callers of the
        // two tests above are unchanged.
        private static double Oracle(IReadOnlyList<CoreCandleData> c, int last, int period = Period)
        {
            int first = last - period + 1;
            var o = new double[period];
            var cc = new double[period];
            double sumRs = 0.0;
            for (int j = 0; j < period; j++)
            {
                int m = first + j;
                double open = (double)c[m].Open, high = (double)c[m].High, low = (double)c[m].Low, close = (double)c[m].Close;
                o[j] = Math.Log(open / (double)c[m - 1].Close);
                cc[j] = Math.Log(close / open);
                double u = Math.Log(high / open), d = Math.Log(low / open);
                sumRs += u * (u - cc[j]) + d * (d - cc[j]);
            }
            double meanO = 0, meanC = 0;
            for (int j = 0; j < period; j++) { meanO += o[j]; meanC += cc[j]; }
            meanO /= period; meanC /= period;
            double varO = 0, varC = 0;
            for (int j = 0; j < period; j++)
            {
                varO += (o[j] - meanO) * (o[j] - meanO);
                varC += (cc[j] - meanC) * (cc[j] - meanC);
            }
            varO /= period - 1; varC /= period - 1;
            double k = 0.34 / (1.34 + (double)(period + 1) / (period - 1));
            return Math.Sqrt(varO + k * varC + (1.0 - k) * (sumRs / period)) * 100.0;
        }

        // A longer deterministic series (valid OHLC, positive prices) for windows of 10 and 20 bars. An integer generator keeps it identical on every platform.
        private const int LongSeriesBars = 60;

        private static List<CoreCandleData> CreateLongSeries()
        {
            var start = DateTime.Today;
            var list = new List<CoreCandleData>(LongSeriesBars);
            long seed = 12345;
            int Next(int modulus)
            {
                seed = (seed * 1103515245L + 12345L) & 0x7fffffffL;
                return (int)((seed >> 8) % modulus);
            }

            decimal previousClose = 100m;
            for (int i = 0; i < LongSeriesBars; i++)
            {
                decimal open = previousClose + (Next(41) - 20) / 10m;
                decimal close = open + (Next(61) - 30) / 10m;
                decimal high = Math.Max(open, close) + (2 + Next(19)) / 10m;
                decimal low = Math.Min(open, close) - (2 + Next(19)) / 10m;
                list.Add(new CoreCandleData(start.AddDays(i), open, high, low, close, 1000));
                previousClose = close;
            }
            return list;
        }

        [Theory]
        [InlineData(10)]
        [InlineData(20)]
        public void Calculate_ExplicitPeriod_MatchesIndependentOracle(int period)
        {
            var indicator = new CoreYangZhangVolatilityIndicator { Period = period };
            var candles = CreateLongSeries();

            indicator.Calculate(candles);

            Assert.Equal(candles.Count, indicator.Values.Count);
            for (int i = 0; i < period; i++)
            {
                Assert.Null(indicator.Values[i]);
            }
            for (int i = period; i < candles.Count; i++)
            {
                Assert.Equal(Oracle(candles, i, period), (double)indicator.Values[i]!, 9);
            }
        }

        [Fact]
        public void Calculate_DefaultConstructor_EqualsExplicitDefaultPeriodBarByBar()
        {
            int defaultPeriod = IndicatorDefaultConstants.RangeVolatilityDefaultPeriod;
            var byDefault = new CoreYangZhangVolatilityIndicator();
            var explicitPeriod = new CoreYangZhangVolatilityIndicator { Period = defaultPeriod };
            var candles = CreateLongSeries();

            byDefault.Calculate(candles);
            explicitPeriod.Calculate(candles);

            Assert.Equal(defaultPeriod, byDefault.Period);
            Assert.Equal(explicitPeriod.Values.Count, byDefault.Values.Count);
            for (int i = 0; i < explicitPeriod.Values.Count; i++)
            {
                Assert.Equal(explicitPeriod.Values[i], byDefault.Values[i]);
            }
            Assert.NotNull(byDefault.Values[candles.Count - 1]);
        }

        [Fact]
        public void GetDefaultSettings_ParameterObject_CarriesTheRangeVolatilityDefaultPeriod()
        {
            var indicator = IndicatorFactory.CreateStatic(IndicatorType.YangZhangVolatility);

            Assert.NotNull(indicator);
            var parameter = Assert.IsType<CoreSmaParameter>(indicator!.GetDefaultSettings().ParameterObject);
            Assert.Equal(IndicatorDefaultConstants.RangeVolatilityDefaultPeriod, parameter.Period);
        }

        [Fact]
        public void Calculate_FirstBarOvernightIsUndefined_FirstValueAtIndexPeriod()
        {
            var indicator = new CoreYangZhangVolatilityIndicator { Period = Period };
            var candles = CreateCandles();

            indicator.Calculate(candles);

            Assert.Equal(candles.Count, indicator.Values.Count);
            for (int i = 0; i < Period; i++)
            {
                Assert.Null(indicator.Values[i]);
            }
            Assert.NotNull(indicator.Values[Period]);
        }

        [Fact]
        public void Calculate_ValuesFromIndexPeriod_MatchIndependentOracle()
        {
            var indicator = new CoreYangZhangVolatilityIndicator { Period = Period };
            var candles = CreateCandles();

            indicator.Calculate(candles);

            for (int i = Period; i < candles.Count; i++)
            {
                Assert.Equal(Oracle(candles, i), (double)indicator.Values[i]!, 9);
            }
        }
    }
}
