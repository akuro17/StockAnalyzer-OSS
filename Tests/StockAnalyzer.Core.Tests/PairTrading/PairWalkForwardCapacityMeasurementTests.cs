#nullable enable

using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.PairTrading;

/// <summary>Reference-only isolated synthetic measurement. Tests correctness, never timing limits.</summary>
public sealed class PairWalkForwardCapacityMeasurementTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Slow")]
    public async Task MeasuresAdmittedSyntheticPairScenariosWithoutDerivingHardLimits()
    {
        using Process process = Process.GetCurrentProcess();
        output.WriteLine(FormattableString.Invariant(
            $"Runtime={RuntimeInformation.FrameworkDescription} Arch={RuntimeInformation.ProcessArchitecture} OS={RuntimeInformation.OSDescription} LogicalCpu={Environment.ProcessorCount} ServerGC={GCSettings.IsServerGC}"));
        output.WriteLine("Two declared legs; synthetic D1 keys, fixed capital, no entry exposure, no persistence/cache/network, one primary pass per complete fold.");
        output.WriteLine("Measurements are in-test process-wide allocations and GC; peak working set is whole test host lifetime.");
        const int warmup = 2;
        const int repeats = 10;
        const int formation = 30;

        foreach ((int windowCount, int evaluationDays) in new[] { (1, 63), (8, 252), (1, 2520) })
        {
            int totalRows = formation + windowCount * evaluationDays;
            PairWalkForwardVerifiedInput input = PairWalkForwardServiceTests.Fixture(totalRows);
            var reader = new PairWalkForwardServiceTests.VerifiedFixtureReader(input);
            var service = new PairWalkForwardService(reader);
            PairWalkForwardRequest request = PairWalkForwardServiceTests.Request(totalRows) with
            {
                MaxWindows = windowCount, TradingPeriodDays = evaluationDays, EntryZ = 99.0, StopZ = 100.0,
            };
            for (int i = 0; i < warmup; i++)
            {
                PairWalkForwardRun run = await service.RunAsync(request);
                Assert.Null(run.Status);
                Assert.Equal(windowCount, run.SimulationPasses);
            }

            int gen0 = GC.CollectionCount(0);
            int gen1 = GC.CollectionCount(1);
            int gen2 = GC.CollectionCount(2);
            double[] milliseconds = new double[repeats];
            long[] bytes = new long[repeats];
            for (int i = 0; i < repeats; i++)
            {
                long before = GC.GetTotalAllocatedBytes(precise: true);
                long started = Stopwatch.GetTimestamp();
                PairWalkForwardRun run = await service.RunAsync(request);
                milliseconds[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                bytes[i] = GC.GetTotalAllocatedBytes(precise: true) - before;
                Assert.Equal(windowCount, run.SimulationPasses);
                Assert.Equal(windowCount * (formation + evaluationDays), run.PairDateVisits);
                Assert.Equal(windowCount * evaluationDays, run.Aggregate.Equity.Length);
                Assert.Equal(0m, run.Aggregate.NetPnl);
            }

            Array.Sort(milliseconds);
            Array.Sort(bytes);
            process.Refresh();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"W={windowCount} F={formation} D={evaluationDays} rowsPerLeg={totalRows} passes={windowCount} visits={windowCount * (formation + evaluationDays)} warm={warmup} n={repeats} ms_p50={Rank(milliseconds, .50):F3} ms_p95={Rank(milliseconds, .95):F3} ms_max={milliseconds[^1]:F3} bytes_p50={Rank(bytes, .50)} bytes_p95={Rank(bytes, .95)} bytes_max={bytes[^1]} GC={GC.CollectionCount(0) - gen0}/{GC.CollectionCount(1) - gen1}/{GC.CollectionCount(2) - gen2} hostLifetimePeakBytes={process.PeakWorkingSet64}"));
            Assert.Equal(warmup + repeats, reader.Calls);
        }
    }

    private static T Rank<T>(T[] sorted, double p) => sorted[(int)Math.Ceiling(sorted.Length * p) - 1];
}
