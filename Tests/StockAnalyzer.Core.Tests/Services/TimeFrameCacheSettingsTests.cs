#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class TimeFrameCacheSettingsTests
{
    private const int TestBars = 30;

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4097)]
    [InlineData(int.MaxValue)]
    public void TimeFrameCache_OutsideHardBand_ThrowsNamingTheKey(int value)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => TimeFrameCacheSettingsValidator.Validate(value));

        Assert.Contains(TimeFrameCacheSettingsValidator.MaxEntriesKey, ex.Message);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(256)]
    [InlineData(512)]
    public void TimeFrameCache_InsideStandardBand_IsSilent(int value)
    {
        Assert.Empty(TimeFrameCacheSettingsValidator.Validate(value));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(19)]
    [InlineData(513)]
    [InlineData(4096)]
    public void TimeFrameCache_BetweenBands_ReturnsOneWarningNamingTheKey(int value)
    {
        string warning = Assert.Single(TimeFrameCacheSettingsValidator.Validate(value));

        Assert.Contains(TimeFrameCacheSettingsValidator.MaxEntriesKey, warning);
    }

    [Fact]
    public void TimeFrameCache_ShippedDefault_IsInsideStandardBand()
    {
        Assert.True(TimeFrameCacheLimits.MaxEntries.IsWithinStandard(TimeFrameCacheLimits.DefaultMaxEntries));
        Assert.Equal(256, new MarketDataSettings().TimeFrameCacheMaxEntries);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void TimeFrameManager_NonPositiveCapacity_ThrowsArgumentOutOfRangeException(int capacity)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(TestBars, "AAPL");
        using var db = new DuckDBConnectionManager();
        var dataService = new ParquetDataService(db, Options.Create(fixture.Settings));

        Assert.Throws<ArgumentOutOfRangeException>(() => new TimeFrameManager(dataService, capacity));
    }

    [Fact]
    public void TimeFrameManager_CreateConfigured_AboveHardMax_ThrowsNamingKey()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(TestBars, "AAPL");
        using var db = new DuckDBConnectionManager();
        var dataService = new ParquetDataService(db, Options.Create(fixture.Settings));

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => TimeFrameManager.CreateConfigured(dataService, 5000));
        Assert.Contains(TimeFrameCacheSettingsValidator.MaxEntriesKey, ex.Message);
    }

    [Fact]
    public async Task TimeFrameManager_Configured256Entries_RetainsMoreThan20SymbolsWithoutReload()
    {
        string[] symbols = new string[25];
        for (int i = 0; i < symbols.Length; i++)
        {
            symbols[i] = $"SYM{i:D2}";
        }

        using var fixture = ReadOnlyDataTreeFixture.Create(TestBars, symbols);
        using var db = new DuckDBConnectionManager();
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        var parquet = new ParquetDataService(db, Options.Create(fixture.Settings), readPool: pool);
        var counting = new CountingDataService(parquet);
        var manager = new TimeFrameManager(counting, TimeFrameCacheLimits.DefaultMaxEntries);

        for (int i = 0; i < symbols.Length; i++)
        {
            var bars = await manager.GetCandlesAsync(symbols[i], TimeFrame.D1, 20);
            Assert.Equal(20, bars.Count);
        }

        int afterWarmup = counting.LoadCount;
        Assert.Equal(25, afterWarmup);

        // With legacy default 20, SYM00..SYM04 would have been evicted; with 256 all 25 stay cached.
        for (int i = 0; i < symbols.Length; i++)
        {
            var bars = await manager.GetCandlesAsync(symbols[i], TimeFrame.D1, 20);
            Assert.Equal(20, bars.Count);
        }

        Assert.Equal(afterWarmup, counting.LoadCount);
    }

    [Fact]
    public void ReadOnlyDiContainer_RegistersPoolAndTimeFrameFactory()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MarketDataSettings:TimeFrameCacheMaxEntries"] = "300",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddStockAnalyzerReadOnlyCore(config);

        Assert.Contains(services, sd => sd.ServiceType == typeof(IReadOnlyParquetConnectionPool) && sd.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, sd => sd.ServiceType == typeof(ITimeFrameManager) && sd.Lifetime == ServiceLifetime.Singleton);
    }

    [Theory]
    [InlineData(33_554_431L)]
    [InlineData(536_870_913L)]
    public void RenderingSettings_OutsideHardBand_ThrowsNamingTheKey(long bytes)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => RenderingSettingsValidator.Validate(bytes));

        Assert.Contains(RenderingSettingsValidator.MaxGpuResourceSizeBytesKey, ex.Message);
    }

    [Theory]
    [InlineData(67_108_864L)]
    [InlineData(RenderingLimits.DefaultMaxGpuResourceSizeBytes)]
    [InlineData(268_435_456L)]
    public void RenderingSettings_InsideStandardBand_IsSilent(long bytes)
    {
        Assert.Empty(RenderingSettingsValidator.Validate(bytes));
    }

    [Theory]
    [InlineData(33_554_432L)]
    [InlineData(536_870_912L)]
    public void RenderingSettings_BetweenBands_EmitsWarningNamingTheKey(long bytes)
    {
        string warning = Assert.Single(RenderingSettingsValidator.Validate(bytes));

        Assert.Contains(RenderingSettingsValidator.MaxGpuResourceSizeBytesKey, warning);
    }

    private sealed class CountingDataService : IDataService
    {
        private readonly IDataService _inner;
        private int _loadCount;

        public CountingDataService(IDataService inner) => _inner = inner;
        public int LoadCount => Volatile.Read(ref _loadCount);

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        {
            Interlocked.Increment(ref _loadCount);
            return _inner.LoadCandlesAsync(symbol, timeFrame, count);
        }

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count, bool includePartialBar, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _loadCount);
            return _inner.LoadCandlesAsync(symbol, timeFrame, count, includePartialBar, cancellationToken);
        }
    }

    private sealed class MutableGenerationVerifier : IDatasetGenerationVerifier
    {
        public Func<string, DatasetGenerationEvidence?>? Resolver { get; set; }
        public DatasetGenerationEvidence? TryGetVerifiedGeneration(string datasetIdentity)
            => Resolver?.Invoke(datasetIdentity);
    }

    private sealed class StubDelegateDataService : IDataService
    {
        private readonly Func<string, TimeFrame, int, Task<IReadOnlyList<CandleData>>> _handler;
        public int Calls { get; private set; }

        public StubDelegateDataService(Func<string, TimeFrame, int, Task<IReadOnlyList<CandleData>>> handler)
            => _handler = handler;

        public async Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        {
            Calls++;
            return await _handler(symbol, timeFrame, count);
        }

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count, bool includePartialBar, CancellationToken cancellationToken = default)
            => LoadCandlesAsync(symbol, timeFrame, count);
    }

    [Fact]
    public async Task Mem01_CoreGenerationGatedTimeFrameManager_PreservesBudgetsPoolBalanceOrderEmptySingletonAndCancellation()
    {
        Assert.Equal(0.5, DynamicResourceBoundsCalculator.DefaultReadOnlyHostMemoryShareRatio);
        Assert.Equal(64L * 1024L * 1024L, DynamicResourceBoundsCalculator.MinWorkingMemoryHardBytes);

        int largeLen = LargeBufferPool<CandleData>.EffectiveThresholdElements + 1;
        var beforePool = LargeBufferPool<CandleData>.GetSnapshot();
        var smallBuf = LargeBufferPool<CandleData>.Rent(16);
        var largeBuf = LargeBufferPool<CandleData>.Rent(largeLen);
        LargeBufferPool<CandleData>.Return(smallBuf, clearArray: true);
        LargeBufferPool<CandleData>.Return(largeBuf, clearArray: true);
        var afterPool = LargeBufferPool<CandleData>.GetSnapshot();
        Assert.Equal(beforePool.ActiveLargeLeases, afterPool.ActiveLargeLeases);
        Assert.Equal(1, afterPool.SharedRents - beforePool.SharedRents);
        Assert.Equal(1, afterPool.SharedReturns - beforePool.SharedReturns);
        Assert.Equal(1, afterPool.LargeRents - beforePool.LargeRents);
        Assert.Equal(1, afterPool.LargeReturns - beforePool.LargeReturns);

        var start = new DateTime(2026, 1, 5);
        var data = new StubDelegateDataService((sym, tf, cnt) =>
        {
            if (sym == "EMPTY") return Task.FromResult<IReadOnlyList<CandleData>>(Array.Empty<CandleData>());
            int n = sym == "SINGLE" ? 1 : Math.Max(14, cnt);
            var list = new List<CandleData>(n);
            for (int i = 0; i < n; i++)
            {
                list.Add(new CandleData(start.AddDays(i), 100m + i, 105m + i, 95m + i, 102m + i, 1000L + i));
            }
            return Task.FromResult<IReadOnlyList<CandleData>>(list);
        });

        var manager = new TimeFrameManager(data, maxCacheEntries: 10, generationVerifier: UnverifiedDatasetGenerationVerifier.Instance);

        Assert.Empty(await manager.GetCandlesAsync("EMPTY", TimeFrame.D1, 10));
        Assert.Single(await manager.GetCandlesAsync("SINGLE", TimeFrame.D1, 1));

        var weekly = await manager.GetCandlesAsync("AAPL", TimeFrame.W1, 2);
        Assert.NotEmpty(weekly);
        for (int i = 1; i < weekly.Count; i++)
        {
            Assert.True(weekly[i].Timestamp > weekly[i - 1].Timestamp);
        }
        Assert.Equal(0, manager.CacheEntryCount);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => manager.GetCandlesAsync("AAPL", TimeFrame.D1, 10, cts.Token));
    }

    [Fact]
    public async Task Mem02_CoreGenerationGatedTimeFrameManager_BypassesStalePreSeededAndUnverifiedEntriesAndSurfacesErrors()
    {
        var staleBars = new[] { new CandleData(new DateTime(2020, 1, 1), 1m, 2m, 0.5m, 1.5m, 10L) };
        var freshBars = new[]
        {
            new CandleData(new DateTime(2026, 12, 1), 200m, 210m, 195m, 205m, 5000L),
            new CandleData(new DateTime(2026, 12, 2), 206m, 212m, 200m, 210m, 6000L),
        };

        bool failRead = false;
        var data = new StubDelegateDataService((sym, tf, cnt) =>
        {
            if (failRead) throw new IOException("Authoritative source failed.");
            return Task.FromResult<IReadOnlyList<CandleData>>(freshBars);
        });

        var verifier = new MutableGenerationVerifier();
        var manager = new TimeFrameManager(data, maxCacheEntries: 10, generationVerifier: verifier);

        manager.SeedEntryForTest("AAPL", TimeFrame.D1, staleBars, requestedCount: 0, complete: true,
            datasetIdentity: "AAPL:D1", generationId: "gen-1");
        Assert.Equal(1, manager.CacheEntryCount);

        // 1. Unknown/null generation -> bypasses pre-seeded stale entry AND skips insertion.
        verifier.Resolver = _ => null;
        Assert.Equal(freshBars, await manager.GetCandlesAsync("AAPL", TimeFrame.D1, 2));
        Assert.Equal(freshBars, await manager.GetCandlesAsync("MSFT", TimeFrame.D1, 2));
        Assert.Equal(freshBars, await manager.GetCandlesAsync("MSFT", TimeFrame.D1, 2));
        Assert.Equal(3, data.Calls);
        Assert.Equal(1, manager.CacheEntryCount);

        // 2. Incomplete writer coverage -> bypasses lookup and insertion.
        verifier.Resolver = id => new DatasetGenerationEvidence(id, "gen-1", CoversAllRelevantWriters: false);
        Assert.Equal(freshBars, await manager.GetCandlesAsync("AAPL", TimeFrame.D1, 2));
        Assert.Equal(4, data.Calls);

        // 3. Quarantine-only manifest or timestamp evidence cannot establish price freshness -> bypasses cache.
        verifier.Resolver = id => new DatasetGenerationEvidence(id, "gen-1", CoversAllRelevantWriters: true, IsQuarantineOrTimestampOnly: true);
        Assert.Equal(freshBars, await manager.GetCandlesAsync("AAPL", TimeFrame.D1, 2));
        Assert.Equal(5, data.Calls);

        // 4. Changed / mismatched dataset identity -> bypasses cache.
        verifier.Resolver = _ => new DatasetGenerationEvidence("WRONG:D1", "gen-1", CoversAllRelevantWriters: true);
        Assert.Equal(freshBars, await manager.GetCandlesAsync("AAPL", TimeFrame.D1, 2));
        Assert.Equal(6, data.Calls);

        // 5. Verified generation matches new gen-2 (not stale gen-1) -> loads fresh, inserts gen-2, hits cache on 2nd call.
        verifier.Resolver = id => new DatasetGenerationEvidence(id, "gen-2", CoversAllRelevantWriters: true);
        Assert.Equal(freshBars, await manager.GetCandlesAsync("AAPL", TimeFrame.D1, 2));
        Assert.Equal(7, data.Calls);
        Assert.Equal(freshBars, await manager.GetCandlesAsync("AAPL", TimeFrame.D1, 2));
        Assert.Equal(7, data.Calls);

        // 6. Period frame W1 bypasses W1 cache if either D1 or W1 loses writer coverage.
        verifier.Resolver = id => id.EndsWith(":D1", StringComparison.Ordinal)
            ? new DatasetGenerationEvidence(id, "gen-2", CoversAllRelevantWriters: true)
            : new DatasetGenerationEvidence(id, "gen-w", CoversAllRelevantWriters: false);
        await manager.GetCandlesAsync("AAPL", TimeFrame.W1, 2);
        await manager.GetCandlesAsync("AAPL", TimeFrame.W1, 2);
        Assert.True(manager.CacheEntryCount == 1); // Only AAPL:D1 cached, W1 was NOT inserted!

        // 7. Read failure surfaces exception without falling back to stale cache.
        verifier.Resolver = _ => null;
        failRead = true;
        await Assert.ThrowsAsync<IOException>(() => manager.GetCandlesAsync("AAPL", TimeFrame.D1, 2));
    }
}
