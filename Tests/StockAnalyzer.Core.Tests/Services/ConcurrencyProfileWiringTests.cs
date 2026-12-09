#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class ConcurrencyProfileWiringTests : IDisposable
{
    private readonly string _tempDir;

    public ConcurrencyProfileWiringTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "sa_mp5_concurrency_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private PerformanceProfileService CreateProfileService(
        HardwareCapabilitySnapshot snapshot,
        InfrastructureSettings? legacyInfra = null)
    {
        return new PerformanceProfileService(
            configFilePath: Path.Combine(_tempDir, PerformanceProfile.ConfigFileName),
            snapshot: snapshot,
            startupGpuOverrideBytes: null,
            legacyRenderingOptions: null,
            legacyInfrastructureOptions: legacyInfra is not null ? Options.Create(legacyInfra) : null);
    }

    [Fact]
    public async Task ReadOnlyDuckDbConnectionPool_ScalesPoolSizeFromActivePerformanceProfile()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 32, TotalAvailableMemoryBytes: 32L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot);

        // Create custom high-concurrency profile exceeding legacy MaxDefaultPoolSize = 8.
        await profileService.CreateCustomProfileAsync(
            "Workstation 32T",
            PerformanceProfile.BuiltInHighPerformanceId,
            profileService.ActiveProfile.Parameters with
            {
                AutoScaleParallelism = false,
                MaxParallelism = 32
            },
            setActive: true);

        using var dynamicPool = new ReadOnlyDuckDbConnectionPool(performanceProfileService: profileService);
        Assert.Equal(16, dynamicPool.PoolSize);

        // Selecting Eco (2 cores floor -> pool min 2) lowers profile-resolved pool size cleanly.
        var ecoSnapshot = new HardwareCapabilitySnapshot(ProcessorCount: 4, TotalAvailableMemoryBytes: 8L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var ecoService = CreateProfileService(ecoSnapshot);
        await ecoService.SelectProfileAsync(PerformanceProfile.BuiltInEcoId);

        using var ecoPool = new ReadOnlyDuckDbConnectionPool(performanceProfileService: ecoService);
        Assert.Equal(ReadOnlyDuckDbConnectionPool.MinDefaultPoolSize, ecoPool.PoolSize);
    }

    [Fact]
    public async Task ScreenerService_EnforcesActivePerformanceProfileParallelismAndLegacyFallback()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 8, TotalAvailableMemoryBytes: 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot);

        // Pin active profile parallelism to 1 -> Screener must never exceed 1 concurrent symbol load.
        await profileService.CreateCustomProfileAsync(
            "Single Worker",
            PerformanceProfile.BuiltInEcoId,
            profileService.ActiveProfile.Parameters with
            {
                AutoScaleParallelism = false,
                MaxParallelism = 1
            },
            setActive: true);

        var dataService = new ConcurrencyTrackingDataService(delayMs: 15);
        var settings = new ConfigurableScreenerSettings(maxPar: 4);
        var screener = new ScreenerService(
            dataService,
            settings,
            Array.Empty<IMarketDataProvider>(),
            performanceProfileService: profileService);

        var condition = new ScreenerConditionTreeCondition(
            ScreenerSideFrameFixtures.Group(
                LogicalOperator.And,
                ScreenerSideFrameFixtures.Leaf(
                    ScreenerSideFrameFixtures.Versus(
                        ScreenerSideFrameFixtures.Close(),
                        ComparisonOperator.GreaterThan,
                        ScreenerSideFrameFixtures.Sma(5)))));

        var symbols = new List<string> { "A1", "A2", "A3", "A4", "A5", "A6" };
        var matched = await screener.ScreenAsync(symbols, condition, TimeFrame.D1, new Progress<int>(), CancellationToken.None);

        Assert.Equal(symbols.Count, matched.Count);
        Assert.Equal(1, dataService.MaxConcurrentLoads);

        // When no persisted profile exists and custom Legacy InfrastructureSettings is configured, fallback preserves legacy setting.
        var fallbackDir = Path.Combine(_tempDir, "fallback");
        Directory.CreateDirectory(fallbackDir);
        var fallbackService = new PerformanceProfileService(
            configFilePath: Path.Combine(fallbackDir, PerformanceProfile.ConfigFileName),
            snapshot: snapshot,
            startupGpuOverrideBytes: null,
            legacyRenderingOptions: null,
            legacyInfrastructureOptions: Options.Create(new InfrastructureSettings { ScreenerMaxParallelism = 1, AutoScaleScreenerParallelism = false }));

        var fallbackData = new ConcurrencyTrackingDataService(delayMs: 15);
        var fallbackScreener = new ScreenerService(
            fallbackData,
            new ConfigurableScreenerSettings(maxPar: 1),
            Array.Empty<IMarketDataProvider>(),
            performanceProfileService: fallbackService);

        await fallbackScreener.ScreenAsync(symbols, condition, TimeFrame.D1, new Progress<int>(), CancellationToken.None);
        Assert.Equal(1, fallbackData.MaxConcurrentLoads);
    }

    [Fact]
    public async Task ReadOnlyDuckDbConnectionPool_ResizesDynamicallyWithoutBreakingLeases_AndCapsAt32()
    {
        var baseResources = new ResolvedPerformanceResources(
            ActiveProfileId: "custom:cap-test",
            ActiveProfileName: "Cap Test",
            EffectiveParallelism: new(128, EffectiveResourceSource.PerformanceProfile),
            MaxWorkingMemoryBudgetBytes: new(16L * 1024 * 1024 * 1024, EffectiveResourceSource.PerformanceProfile),
            MaxGpuResourceSizeBytes: new(256L * 1024 * 1024, EffectiveResourceSource.PerformanceProfile),
            ExpandedDslEnabled: new(false, EffectiveResourceSource.PerformanceProfile),
            DslMaxExecutionOps: new(100_000, EffectiveResourceSource.PerformanceProfile),
            DslMaxNestingDepth: new(64, EffectiveResourceSource.PerformanceProfile),
            DslMaxArenaElements: new(32_768, EffectiveResourceSource.PerformanceProfile),
            DslMaxArrayLength: new(512, EffectiveResourceSource.PerformanceProfile),
            HeavyIndicatorSoftWarningPeriod: new(2_000, EffectiveResourceSource.PerformanceProfile),
            MaxIndicatorPeriod: new(10_000, EffectiveResourceSource.PerformanceProfile),
            AsyncOffloadThresholdElements: new(1_024, EffectiveResourceSource.PerformanceProfile));

        Assert.Equal(8, ReadOnlyDuckDbConnectionPool.ResolveProfilePoolSize(baseResources, processorCountOverride: 4));
        Assert.Equal(32, ReadOnlyDuckDbConnectionPool.ResolveProfilePoolSize(baseResources, processorCountOverride: 64));
        Assert.Equal(16, ReadOnlyDuckDbConnectionPool.ResolveProfilePoolSize(baseResources, processorCountOverride: 64, hostMemoryShareRatio: 0.5));
        Assert.Equal(ReadOnlyDuckDbConnectionPool.MinDefaultPoolSize, ReadOnlyDuckDbConnectionPool.ResolveProfilePoolSize(baseResources, processorCountOverride: 4, hostMemoryShareRatio: 0.1));

        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 32, TotalAvailableMemoryBytes: 32L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot);
        var highProfile = await profileService.CreateCustomProfileAsync(
            "Dynamic 32T",
            PerformanceProfile.BuiltInHighPerformanceId,
            profileService.ActiveProfile.Parameters with { AutoScaleParallelism = false, MaxParallelism = 32 },
            setActive: true);

        var lowProfile = await profileService.CreateCustomProfileAsync(
            "Low 4T",
            PerformanceProfile.BuiltInEcoId,
            profileService.ActiveProfile.Parameters with { AutoScaleParallelism = false, MaxParallelism = 4 },
            setActive: false);

        using var pool = new ReadOnlyDuckDbConnectionPool(performanceProfileService: profileService);
        Assert.Equal(16, pool.PoolSize);

        // Hold 4 active leases, then shrink pool to 2 via Low 4T profile -> active leases must remain valid.
        var l1 = await pool.AcquireLeaseAsync();
        var l2 = await pool.AcquireLeaseAsync();
        var l3 = await pool.AcquireLeaseAsync();
        var l4 = await pool.AcquireLeaseAsync();

        await profileService.SelectProfileAsync(lowProfile.Id);
        Assert.Equal(2, pool.PoolSize);

        // Fifth caller blocks while activeLeases (4) >= target (2); growing back up unblocks immediately.
        var pendingTask = pool.AcquireLeaseAsync().AsTask();
        Assert.False(pendingTask.IsCompleted);

        await profileService.SelectProfileAsync(highProfile.Id);
        Assert.Equal(16, pool.PoolSize);

        using var l5 = await pendingTask;
        l1.Dispose();
        l2.Dispose();
        l3.Dispose();
        l4.Dispose();
    }

    [Fact]
    public async Task ReadOnlyDuckDbConnectionPool_DisposeFailsQueuedWaitersAndUnsubscribesCleanly()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 4, TotalAvailableMemoryBytes: 8L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot);

        var pool = new ReadOnlyDuckDbConnectionPool(poolSize: null, performanceProfileService: profileService);
        await profileService.SelectProfileAsync(PerformanceProfile.BuiltInEcoId);
        int limit = pool.PoolSize;

        var held = new List<IReadOnlyDbConnectionLease>(limit);
        for (int i = 0; i < limit; i++)
        {
            held.Add(await pool.AcquireLeaseAsync());
        }

        var blockedTask = pool.AcquireLeaseAsync().AsTask();
        Assert.False(blockedTask.IsCompleted);

        pool.Dispose();
        await Assert.ThrowsAnyAsync<ObjectDisposedException>(() => blockedTask);

        foreach (var lease in held)
        {
            lease.Dispose();
        }

        // Subsequent profile notifications do not touch disposed pool.
        await profileService.SelectProfileAsync(PerformanceProfile.BuiltInStandardId);
    }

    [Fact]
    public async Task PythonProcessManager_TracksGenerationAndMarksRecycleOnProfileChange()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 16, TotalAvailableMemoryBytes: 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot);
        await using var manager = new PythonProcessManager(new ConfigurableScreenerSettings(maxPar: 4), profileService);

        int genBefore = manager.WorkerProfileGeneration;
        Assert.False(manager.IsRecyclePending);

        await profileService.CreateCustomProfileAsync(
            "Py 2 Workers",
            PerformanceProfile.BuiltInEcoId,
            profileService.ActiveProfile.Parameters with { AutoScaleParallelism = false, MaxParallelism = 2 },
            setActive: true);

        Assert.True(manager.WorkerProfileGeneration > genBefore);
        Assert.True(manager.IsRecyclePending);

        await manager.DisposeAsync();
        await profileService.SelectProfileAsync(PerformanceProfile.BuiltInStandardId);
    }

    private sealed class ConfigurableScreenerSettings : PythonIpcTestSettingsBase
    {
        private readonly int _maxPar;
        public ConfigurableScreenerSettings(int maxPar) => _maxPar = maxPar;
        public override int ScreenerMaxParallelism => _maxPar;
    }

    private sealed class ConcurrencyTrackingDataService : IDataService
    {
        private readonly int _delayMs;
        private readonly List<CandleData> _candles;
        private int _inFlight;
        private int _maxConcurrent;

        public ConcurrencyTrackingDataService(int delayMs)
        {
            _delayMs = delayMs;
            _candles = new List<CandleData>(30);
            var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 30; i++)
            {
                decimal close = 100m + i * 0.5m;
                _candles.Add(new CandleData(start.AddDays(i), close - 0.1m, close + 0.5m, close - 0.5m, close, 1_000L));
            }
        }

        public int MaxConcurrentLoads => Volatile.Read(ref _maxConcurrent);

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => LoadCandlesAsync(symbol, timeFrame, count, includePartialBar: true, CancellationToken.None);

        public async Task<IReadOnlyList<CandleData>> LoadCandlesAsync(
            string symbol,
            TimeFrame timeFrame,
            int count,
            bool includePartialBar,
            CancellationToken cancellationToken = default)
        {
            int active = Interlocked.Increment(ref _inFlight);
            int prevMax;
            do
            {
                prevMax = Volatile.Read(ref _maxConcurrent);
                if (active <= prevMax)
                {
                    break;
                }
            }
            while (Interlocked.CompareExchange(ref _maxConcurrent, active, prevMax) != prevMax);

            try
            {
                await Task.Delay(_delayMs, cancellationToken).ConfigureAwait(false);
                return _candles;
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }
}
