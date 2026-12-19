using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Benchmarks
{
    /// <summary>
    /// Measurement-only records (time and allocated bytes) of the DSL indicator-bridge functions <c>ind_*</c> at the largest input the
    /// calculator accepts (512 bars). There is no pass/fail threshold on the numbers: they go to the test output and the step log, and a
    /// later decision (budget classes, per-row cost) is taken from them, not from this test. Only the public calculator API is used.
    /// </summary>
    [Trait(TestTraits.CategoryKey, TestTraits.Slow)]
    public class DslIndicatorBridgePerformanceMeasurementTests
    {
        private const int BarCount = 512;
        private const int CallsPerMeasuredRun = 20;
        private const int MeasuredRuns = 7;
        private const int Seed = 42;
        private const decimal StartPrice = 100m;
        private const int StepRangeCents = 150;
        private const decimal CentSize = 0.01m;
        private const decimal HalfRange = 0.5m;
        private const string IndicatorPrefix = "ind_";
        private const string FillPlaceholder = "fill";
        private const string FillValue = "0";
        private const char OptionalPartStart = '[';

        /// <summary>Bollinger Bands with the window at half the input: the largest window work per call (period 256, multiplier 2).</summary>
        private const string BollingerWorstCase = "ind_bb(series, 0, 256, 2)";

        private readonly ITestOutputHelper _output;

        public DslIndicatorBridgePerformanceMeasurementTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static Dictionary<string, IReadOnlyList<decimal>> CreateInputs()
        {
            var rng = new Random(Seed);
            var close = new decimal[BarCount];
            var high = new decimal[BarCount];
            var low = new decimal[BarCount];
            var volume = new decimal[BarCount];
            var opens = new decimal[BarCount];
            decimal price = StartPrice;
            for (int i = 0; i < BarCount; i++)
            {
                decimal open = price;
                opens[i] = open;
                price = Math.Max(1m, price + (rng.Next(-StepRangeCents, StepRangeCents + 1) * CentSize));
                close[i] = price;
                high[i] = Math.Max(open, price) + HalfRange;
                low[i] = Math.Min(open, price) - HalfRange;
                volume[i] = 1000 + i;
            }

            return new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
            {
                ["series"] = close,
                ["open"] = opens,
                ["close"] = close,
                ["high"] = high,
                ["low"] = low,
                ["volume"] = volume,
            };
        }

        /// <summary>The call with the inputs and the fill only (the signature text up to its optional part), e.g. <c>ind_atr(high, low, close, 0)</c>.</summary>
        private static string MinimalCall(string signature)
        {
            int optional = signature.IndexOf(OptionalPartStart);
            string head = optional < 0 ? signature[..^1] : signature[..optional];
            return head.Replace(FillPlaceholder, FillValue, StringComparison.Ordinal) + ")";
        }

        private static (double MedianMs, long MedianBytes) Measure(Action action)
        {
            action(); // JIT warm-up
            var times = new List<double>();
            var bytes = new List<long>();
            for (int run = 0; run < MeasuredRuns; run++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                long before = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                for (int call = 0; call < CallsPerMeasuredRun; call++)
                {
                    action();
                }

                sw.Stop();
                bytes.Add((GC.GetAllocatedBytesForCurrentThread() - before) / CallsPerMeasuredRun);
                times.Add(sw.Elapsed.TotalMilliseconds / CallsPerMeasuredRun);
            }

            times.Sort();
            bytes.Sort();
            return (times[MeasuredRuns / 2], bytes[MeasuredRuns / 2]);
        }

        private (double Ms, long Bytes) MeasureExpression(string expression, IReadOnlyDictionary<string, IReadOnlyList<decimal>> inputs)
        {
            var scalars = new Dictionary<string, decimal>(StringComparer.Ordinal);
            var items = new[] { new ExpressionCalculator.CalculatorBatchItem("r", expression) };
            return Measure(() =>
            {
                ExpressionCalculator.CalculatorBatchResult result = ExpressionCalculator.EvaluateBatch(scalars, inputs, items, CalculatorLimits.Default)[0];
                Assert.True(result.IsOk, $"{expression} => {result.Error?.Code}");
            });
        }

        [Fact]
        public void Measure_EveryIndicatorFunction_WithDefaults_AtTheLargestInput()
        {
            IReadOnlyDictionary<string, IReadOnlyList<decimal>> inputs = CreateInputs();
            CalculatorFunctionInfo[] functions = ExpressionCalculator.Functions
                .Where(function => function.Name.StartsWith(IndicatorPrefix, StringComparison.Ordinal))
                .ToArray();
            Assert.NotEmpty(functions);

            foreach (CalculatorFunctionInfo function in functions)
            {
                string expression = MinimalCall(function.Signature);
                (double ms, long bytes) = MeasureExpression(expression, inputs);
                _output.WriteLine($"MEASURE {expression}, {BarCount} bars: median {ms:F3} ms per call, {bytes / 1024.0:F1} KiB allocated per call");
            }
        }

        [Fact]
        public void Measure_BollingerBands_WithTheLargestWindow()
        {
            (double ms, long bytes) = MeasureExpression(BollingerWorstCase, CreateInputs());
            _output.WriteLine($"MEASURE {BollingerWorstCase}, {BarCount} bars: median {ms:F3} ms per call, {bytes / 1024.0:F1} KiB allocated per call");
        }
    }
}
