using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Backtest;

public sealed class BacktestProfileBudgetWiringTests : IDisposable
{
    private readonly string _tempDir;

    public BacktestProfileBudgetWiringTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "sa_mpe_bt_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static ImmutableArray<CandleData> MakeBars(int count)
    {
        var start = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var builder = ImmutableArray.CreateBuilder<CandleData>(count);
        for (int i = 0; i < count; i++)
        {
            decimal c = 100m + ((i % 20) * 0.5m);
            builder.Add(new CandleData(start.AddDays(i), c, c + 1m, c - 1m, c, 1000L));
        }
        return builder.MoveToImmutable();
    }

    private static BacktestConfiguration DefaultConfig() => new()
    {
        InitialCapital = 10_000m,
        SizingModel = PositionSizingModel.FixedQuantity,
        SizingParameter = 1m
    };

    private async Task<PerformanceProfileService> CreateServiceWith64MiBBudgetAsync(string suffix)
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var service = new PerformanceProfileService(Path.Combine(_tempDir, $"profiles_{suffix}.json"), snapshot);
        await service.CreateCustomProfileAsync(
            "Tight 64 MiB",
            PerformanceProfile.BuiltInEcoId,
            service.ActiveProfile.Parameters with
            {
                MaxWorkingMemoryBudgetBytes = 64L * 1024L * 1024L
            },
            setActive: true);
        return service;
    }

    [Fact]
    public async Task BacktestEngine_WithAndWithoutProfileService_ProducesIdenticalRunFingerprint()
    {
        var profileService = await CreateServiceWith64MiBBudgetAsync("fp");
        var bars = MakeBars(120);
        var input = new BacktestInput(bars, "TEST", TimeFrame.D1, BacktestInput.CurrentDataVersion, bars[0].Timestamp, bars[^1].Timestamp, 0, 20);
        var config = DefaultConfig();
        var strategy = new MultiRequestStrategy(TimeFrame.D1, count: 2);

        var legacyEngine = new BacktestEngine(IndicatorFactory.Default);
        var profiledEngine = new BacktestEngine(IndicatorFactory.Default, performanceProfileService: profileService);

        BacktestResult legacyResult = legacyEngine.Run(input, config, strategy);
        BacktestResult profiledResult = profiledEngine.Run(input, config, strategy);

        Assert.Equal(Convert.ToHexString(legacyResult.ReproducibilityHash), Convert.ToHexString(profiledResult.ReproducibilityHash));
        Assert.Equal(legacyResult.Trades.Length, profiledResult.Trades.Length);
        Assert.Equal(legacyResult.EquityPoints[^1].Equity, profiledResult.EquityPoints[^1].Equity);
    }

    [Fact]
    public async Task BacktestEngine_MemoryGuard_WarnsAbove80PercentAndThrowsAbove100PercentIncludingForeignBars()
    {
        var profileService = await CreateServiceWith64MiBBudgetAsync("guard");
        var logger = new RecordingLogger<BacktestEngine>();
        var engine = new BacktestEngine(IndicatorFactory.Default, logger, profileService);
        var config = DefaultConfig();

        // 1,000 requests * 16 bytes + 64 = 16,064 bytes/bar against 64 MiB (67,108,864 bytes):
        // 3,500 bars = 56,224,000 bytes (83.78% > 80%) => LogWarning emitted, run completes.
        var warnBars = MakeBars(3_500);
        var warnInput = new BacktestInput(warnBars, "WARN", TimeFrame.D1, BacktestInput.CurrentDataVersion, warnBars[0].Timestamp, warnBars[^1].Timestamp, 0, 20);
        var warnResult = engine.Run(warnInput, config, new MultiRequestStrategy(TimeFrame.D1, count: 1_000));
        Assert.Equal(RunStatus.Completed, warnResult.Status);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("80%"));

        // 4,500 bars = 72,288,000 bytes (> 64 MiB) => throws ResourceBudgetExceededException (subclass of InvalidOperationException) immediately.
        var overBars = MakeBars(4_500);
        var overInput = new BacktestInput(overBars, "OVER", TimeFrame.D1, BacktestInput.CurrentDataVersion, overBars[0].Timestamp, overBars[^1].Timestamp, 0, 20);
        var overEx = Assert.Throws<ResourceBudgetExceededException>(() =>
            engine.Run(overInput, config, new MultiRequestStrategy(TimeFrame.D1, count: 1_000)));
        Assert.IsAssignableFrom<InvalidOperationException>(overEx);
        Assert.True(overEx.EstimatedBytes > overEx.BudgetBytes);

        // Foreign AdditionalTimeframeBars combine cleanly into budget estimation:
        // 3,000 primary (48.2 MB < 80%) + 1,500 W1 (24.1 MB) = 72.3 MB > 64 MiB => throws ResourceBudgetExceededException.
        var foreignMap = new Dictionary<TimeFrame, ImmutableArray<CandleData>> { [TimeFrame.W1] = MakeBars(1_500) };
        var combinedInput = new BacktestInput(
            MakeBars(3_000),
            "MULTI",
            TimeFrame.D1,
            BacktestInput.CurrentDataVersion,
            warnBars[0].Timestamp,
            warnBars[^1].Timestamp,
            0,
            20,
            foreignMap);
        Assert.Throws<ResourceBudgetExceededException>(() =>
            engine.Run(combinedInput, config, new MultiRequestStrategy(TimeFrame.D1, 1_000, TimeFrame.W1, 1_000)));
    }

    [Fact]
    public async Task BacktestEngine_AccountsNullFrameRequestsInPrimaryBudgetAndCoordinatorLease()
    {
        var profileService = await CreateServiceWith64MiBBudgetAsync("nullframe");
        var engine = new BacktestEngine(IndicatorFactory.Default, performanceProfileService: profileService);
        var bars = MakeBars(4_500);
        var input = new BacktestInput(bars, "NULLFRAME", TimeFrame.D1, BacktestInput.CurrentDataVersion, bars[0].Timestamp, bars[^1].Timestamp, 0, 20);

        // Requests with Frame == null default to input.Frame and must count toward primaryReqCount.
        Assert.Throws<ResourceBudgetExceededException>(() =>
            engine.Run(input, DefaultConfig(), new MultiRequestStrategy(null, count: 1_000)));

        // When coordinator ceiling is tighter than single-run budget, exceeding ceiling throws ResourceBudgetExceededException cleanly and leaks zero reservation.
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_024L);
        var coordinatedEngine = new BacktestEngine(IndicatorFactory.Default, performanceProfileService: profileService, resourceBudgetCoordinator: coordinator);
        Assert.Throws<ResourceBudgetExceededException>(() =>
            coordinatedEngine.Run(input, DefaultConfig(), new MultiRequestStrategy(null, count: 2)));
        Assert.Equal(0L, coordinator.CurrentReservedBytes);

        // Within coordinator ceiling: acquires during PrepareIndicators/RunCore and releases afterward.
        using var permissiveCoordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: 16L * 1024L * 1024L);
        var smallEngine = new BacktestEngine(IndicatorFactory.Default, performanceProfileService: profileService, resourceBudgetCoordinator: permissiveCoordinator);
        var smallBars = MakeBars(60);
        var smallInput = new BacktestInput(smallBars, "OK", TimeFrame.D1, BacktestInput.CurrentDataVersion, smallBars[0].Timestamp, smallBars[^1].Timestamp, 0, 20);
        var result = smallEngine.Run(smallInput, DefaultConfig(), new MultiRequestStrategy(null, count: 2));
        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.Equal(0L, permissiveCoordinator.CurrentReservedBytes);
    }

    [Fact]
    public async Task BacktestEngine_ExactEstimatedCoordinatorCeiling_AcceptsAndOneByteLowerRejects()
    {
        var service = await CreateServiceWith64MiBBudgetAsync("exact_coordinator");
        var bars = MakeBars(120);
        var input = new BacktestInput(bars, "EXACT", TimeFrame.D1, BacktestInput.CurrentDataVersion, bars[0].Timestamp, bars[^1].Timestamp, 0, 20);
        var strategy = new MultiRequestStrategy(TimeFrame.D1, count: 2);
        const long expectedBytes = 120L * (64L + 2L * 16L);
        Assert.Equal(expectedBytes, BacktestEngine.EstimateWorkingMemoryBytes(input, strategy.GetRequiredIndicators()));
        var legacy = new BacktestEngine(IndicatorFactory.Default).Run(input, DefaultConfig(), strategy);

        using var exact = new ResourceBudgetCoordinator(explicitCeilingBytes: expectedBytes);
        var accepted = new BacktestEngine(IndicatorFactory.Default, performanceProfileService: service, resourceBudgetCoordinator: exact)
            .Run(input, DefaultConfig(), strategy);
        Assert.Equal(RunStatus.Completed, accepted.Status);
        Assert.Equal(legacy.ReproducibilityHash, accepted.ReproducibilityHash);
        Assert.Equal(legacy.Trades, accepted.Trades);
        Assert.Equal(legacy.EquityPoints, accepted.EquityPoints);
        Assert.Equal(0L, exact.CurrentReservedBytes);

        using var oneByteLower = new ResourceBudgetCoordinator(explicitCeilingBytes: expectedBytes - 1);
        var error = Assert.Throws<ResourceBudgetExceededException>(() =>
            new BacktestEngine(IndicatorFactory.Default, performanceProfileService: service, resourceBudgetCoordinator: oneByteLower)
                .Run(input, DefaultConfig(), strategy));
        Assert.Equal(expectedBytes, error.EstimatedBytes);
        Assert.Equal(expectedBytes - 1, error.BudgetBytes);
        Assert.Equal(0L, oneByteLower.CurrentReservedBytes);
    }

    [Fact]
    public async Task BacktestEngine_AtFullProfileBudget_ProfileOnlyWarnsButSharedCoordinatorRejects()
    {
        var service = await CreateServiceWith64MiBBudgetAsync("exact_profile");
        long budget = service.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value;
        // 2,048 * (64 + 2,044 * 16) = 67,108,864: this is an attainable exact estimate.
        var bars = MakeBars(2_048);
        var input = new BacktestInput(bars, "FULL", TimeFrame.D1, BacktestInput.CurrentDataVersion, bars[0].Timestamp, bars[^1].Timestamp, 0, 20);
        var strategy = new MultiRequestStrategy(TimeFrame.D1, count: 2_044);
        Assert.Equal(budget, BacktestEngine.EstimateWorkingMemoryBytes(input, strategy.GetRequiredIndicators()));
        var logger = new RecordingLogger<BacktestEngine>();
        var accepted = new BacktestEngine(IndicatorFactory.Default, logger, service).Run(input, DefaultConfig(), strategy);
        Assert.Equal(RunStatus.Completed, accepted.Status);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("80%"));

        using var shared = new ResourceBudgetCoordinator(service);
        var error = Assert.Throws<ResourceBudgetExceededException>(() =>
            new BacktestEngine(IndicatorFactory.Default, performanceProfileService: service, resourceBudgetCoordinator: shared)
                .Run(input, DefaultConfig(), strategy));
        Assert.Equal(budget, error.EstimatedBytes);
        Assert.Equal(ResourceBudgetCoordinator.CeilingFor(budget), error.BudgetBytes);
        Assert.Equal(0L, shared.CurrentReservedBytes);

        // One extra bar is 32,768 bytes, not an invented one-byte estimator increment.
        var aboveBars = MakeBars(2_049);
        var above = new BacktestInput(aboveBars, "LEGACY", TimeFrame.D1, BacktestInput.CurrentDataVersion, aboveBars[0].Timestamp, aboveBars[^1].Timestamp, 0, 20);
        Assert.Equal(budget + 32_768L, BacktestEngine.EstimateWorkingMemoryBytes(above, strategy.GetRequiredIndicators()));
        var aboveError = Assert.Throws<ResourceBudgetExceededException>(() =>
            new BacktestEngine(IndicatorFactory.Default, performanceProfileService: service).Run(above, DefaultConfig(), strategy));
        Assert.Equal(budget + 32_768L, aboveError.EstimatedBytes);
        Assert.Equal(budget, aboveError.BudgetBytes);
        var legacy = new BacktestEngine(IndicatorFactory.Default).Run(above, DefaultConfig(), strategy);
        Assert.Equal(RunStatus.Completed, legacy.Status);
    }

    [Fact]
    public void ComputeEntryQuantity_ZeroPriceOrZeroDenominator_ReturnsZeroSafelyWithoutDivideByZero()
    {
        var percentConfig = new BacktestConfiguration
        {
            InitialCapital = 10_000m,
            SizingModel = PositionSizingModel.PercentOfEquity,
            SizingParameter = 0.5m,
            InitialMarginRatio = 0.0001m,
            CommissionFlat = 0m,
            CommissionPerUnit = 0m
        };

        Assert.Equal(0m, BacktestEngine.ComputeEntryQuantity(percentConfig, equity: 10_000m, estimatePrice: 0m));
        Assert.Equal(0m, BacktestEngine.ComputeEntryQuantity(percentConfig, equity: 10_000m, estimatePrice: 1e-26m));
    }

    [Fact]
    public async Task ReadOnlyStockAnalyzerGateway_ResolveEffectiveBatchParallelism_FollowsThreeTierPrecedenceAndHardMax()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(120, "MSFT");
        using var db = new DuckDBConnectionManager();
        decimal[] closes = Enumerable.Range(0, 120).Select(i => 100m + (i % 7)).ToArray();
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "MSFT", closes);

        var data = new StockAnalyzer.Core.Services.ParquetDataService(db, Microsoft.Extensions.Options.Options.Create(fixture.Settings));
        var source = new ParquetReadOnlyMarketDataSource(new ParquetMarketDataProvider(db, UnavailablePythonService.Instance, Microsoft.Extensions.Options.Options.Create(fixture.Settings)));
        var screener = new StockAnalyzer.Core.Services.ScreenerService(data, new PythonIpcTestSettingsBase(), new IMarketDataProvider[] { new ReadOnlyMetadataMarketDataProvider(source) });

        var snapshot = new HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = new PerformanceProfileService(Path.Combine(_tempDir, "gateway_profiles.json"), snapshot);
        await profileService.CreateCustomProfileAsync(
            "Batch 3 Workers",
            PerformanceProfile.BuiltInEcoId,
            profileService.ActiveProfile.Parameters with { AutoScaleParallelism = false, MaxParallelism = 3 },
            setActive: true);

        var gateway = new ReadOnlyStockAnalyzerGateway(
            source,
            data,
            new StockAnalyzer.Core.Services.Analysis.AnalysisPipelineService(),
            screener,
            new FileReadOnlyTemplateSource(Path.Combine(fixture.Root, "Templates", "Screener")),
            new StockAnalyzer.Core.Services.Screener.ScreenerTemplateEvaluator(screener),
            new BacktestRunPreparationService(data),
            new StockAnalyzer.Core.Services.Backtest.Evaluation.BacktestEvaluationService(
                new BacktestEngine(IndicatorFactory.Default),
                new StockAnalyzer.Core.Services.Backtest.Reporting.BacktestReportGenerator(),
                new StockAnalyzer.Core.Services.Backtest.Evaluation.NoSamplingEvidenceTrustPolicy()),
            performanceProfileService: profileService);

        int hardMax = (int)profileService.Bounds.MaxParallelismBand.HardMax; // 8 * 4 = 32
        Assert.Equal(5, gateway.ResolveEffectiveBatchParallelism(5)); // Tier 1 explicit wins over Tier 2 (3)
        Assert.Equal(hardMax, gateway.ResolveEffectiveBatchParallelism(10_000)); // Clamped at MaxParallelismBand.HardMax
        Assert.Equal(3, gateway.ResolveEffectiveBatchParallelism(null)); // Tier 2 profile default
        Assert.Throws<ArgumentOutOfRangeException>(() => gateway.ResolveEffectiveBatchParallelism(0));

        // 2-arg RunBacktestBatchAsync(snapshots) executes using Tier 2 profile default seamlessly
        var start = new DateTime(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2024, 4, 15, 0, 0, 0, DateTimeKind.Utc);
        var batch = await gateway.RunBacktestBatchAsync(new[]
        {
            SmaCrossBacktestKit.Snapshot("MSFT", 5, start, end, BacktestDefaults.BootstrapIterations),
            SmaCrossBacktestKit.Snapshot("MSFT", 10, start, end, BacktestDefaults.BootstrapIterations)
        });
        Assert.Equal(2, batch.Count);

        // Tier 3 fallback (profileService == null) still works and clamps to HardMax
        var legacyGateway = SmaCrossBacktestKit.CreateGateway(data, db, fixture);
        int expectedLegacy = Math.Clamp(Math.Max(1, Environment.ProcessorCount), 1, DynamicResourceBoundsCalculator.CalculateMaxParallelismHardMax(Environment.ProcessorCount));
        Assert.Equal(expectedLegacy, legacyGateway.ResolveEffectiveBatchParallelism(null));
    }

    private sealed class MultiRequestStrategy : IBacktestStrategy
    {
        private readonly ImmutableArray<StrategyIndicatorRequest> _requests;

        public MultiRequestStrategy(TimeFrame? primaryFrame, int count, TimeFrame? extraFrame = null, int extraCount = 0)
        {
            var builder = ImmutableArray.CreateBuilder<StrategyIndicatorRequest>(count + extraCount);
            var param = new CoreSmaParameter { Period = 2 };
            for (int i = 0; i < count; i++)
            {
                builder.Add(new StrategyIndicatorRequest($"p_{i}", IndicatorType.SMA, param, primaryFrame));
            }
            if (extraFrame is TimeFrame ef)
            {
                for (int i = 0; i < extraCount; i++)
                {
                    builder.Add(new StrategyIndicatorRequest($"f_{i}", IndicatorType.SMA, param, ef));
                }
            }
            _requests = builder.MoveToImmutable();
        }

        public string Name => "MultiRequestBudgetProbe";
        public IReadOnlyList<StrategyIndicatorRequest> GetRequiredIndicators() => _requests;
        public StrategyOrderRequest? Evaluate(StrategyContext context)
        {
            var tif = new TimeInForce(true, -1);
            return (context.BarIndex % 10) switch
            {
                0 => new StrategyOrderRequest(SignalType.LongEntry, OrderType.Market, null, null, tif, "probe_entry"),
                5 => new StrategyOrderRequest(SignalType.LongExit, OrderType.Market, null, null, tif, "probe_exit"),
                _ => null
            };
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }
}
