using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class ResourceBudgetCoordinatorTests : IDisposable
{
    private readonly string _tempDir;

    public ResourceBudgetCoordinatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "sa_mpd2_budget_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private PerformanceProfileService CreateProfileService(HardwareCapabilitySnapshot snapshot, string name = "profiles.json")
        => new(Path.Combine(_tempDir, name), snapshot);

    [Fact]
    public async Task EffectiveCeilingBytes_IsEightyPercentOfActiveBudget_AndTracksProfileSwitch()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot);
        using var coordinator = new ResourceBudgetCoordinator(profileService);

        long expectedStd = (long)(profileService.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value * 0.80);
        Assert.Equal(expectedStd, coordinator.EffectiveCeilingBytes);

        await profileService.SelectProfileAsync(PerformanceProfile.BuiltInEcoId);
        long expectedEco = (long)(profileService.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value * 0.80);
        Assert.Equal(expectedEco, coordinator.EffectiveCeilingBytes);
    }

    [Fact]
    public void TryAcquire_EnforcesSumCeiling_AndRestoresCapacityOnDispose()
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000L);

        Assert.True(coordinator.TryAcquire(600L, out var lease1));
        Assert.NotNull(lease1);
        Assert.Equal(600L, coordinator.CurrentReservedBytes);

        Assert.False(coordinator.TryAcquire(500L, out var rejected));
        Assert.Null(rejected);

        Assert.True(coordinator.TryAcquire(400L, out var lease2));
        Assert.Equal(1_000L, coordinator.CurrentReservedBytes);

        lease1!.Dispose();
        lease1.Dispose(); // Idempotent double dispose must not double-release.
        Assert.Equal(400L, coordinator.CurrentReservedBytes);

        Assert.True(coordinator.TryAcquire(500L, out var lease3));
        lease3!.Dispose();
        lease2!.Dispose();
        Assert.Equal(0L, coordinator.CurrentReservedBytes);
    }

    [Fact]
    public async Task AcquireAsync_RejectsSingleRequestExceedingCeiling_AndQueuesWaiterUntilRelease()
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000L);

        await Assert.ThrowsAsync<ResourceBudgetExceededException>(
            () => coordinator.AcquireAsync(1_001L).AsTask());

        var lease1 = await coordinator.AcquireAsync(700L);
        var waiterTask = coordinator.AcquireAsync(500L).AsTask();
        Assert.False(waiterTask.IsCompleted);

        lease1.Dispose();
        using var lease2 = await waiterTask;
        Assert.Equal(500L, coordinator.CurrentReservedBytes);
    }

    [Fact]
    public async Task AcquireAsync_HonorsCancellationAndDispose_WithoutLeakingReservation()
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: 1_000L);
        var held = await coordinator.AcquireAsync(900L);

        using var cts = new CancellationTokenSource();
        var canceledTask = coordinator.AcquireAsync(200L, cts.Token).AsTask();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledTask);

        var blockedTask = coordinator.AcquireAsync(200L).AsTask();
        coordinator.Dispose();
        await Assert.ThrowsAnyAsync<ObjectDisposedException>(() => blockedTask);

        held.Dispose();
        Assert.Equal(0L, coordinator.CurrentReservedBytes);
    }

    [Fact]
    public void AnalysisPipelineService_EnforcesCoordinatorCeiling_OnProfileAwareIndicators()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot, "pipeline.json");
        using var tinyCoordinator = new ResourceBudgetCoordinator(profileService, explicitCeilingBytes: 100L);

        var pipeline = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: StockAnalyzer.Core.Models.Indicators.IndicatorFactory.Default,
            sourceIndicatorService: null,
            logger: null,
            dynamicPeriodDriverService: null,
            marketBreadthProvider: null,
            performanceProfileService: profileService,
            resourceBudgetCoordinator: tinyCoordinator);

        var candles = new List<CoreCandleData>(120);
        var start = new DateTime(2024, 1, 1);
        for (int i = 0; i < 120; i++)
        {
            decimal c = 100m + i * 0.5m;
            candles.Add(new CoreCandleData(start.AddDays(i), c, c, c, c, 100L));
        }

        // 120 candles * 72 bytes = 8,640 bytes > explicit 100-byte coordinator ceiling -> rejects immediately instead of deadlocking.
        var settings = new List<CoreIndicatorSettings>
        {
            new()
            {
                Id = "ts_exceed",
                TypeEnum = IndicatorType.TheilSenRegression,
                DisplayName = "Theil-Sen (10)",
                IsEnabled = true,
                ParameterObject = new CoreTheilSenRegressionParameter { Period = 10 }
            }
        };

        var results = pipeline.CalculateIndicators(candles, settings);
        Assert.False(results["ts_exceed"].IsSuccessful);
        Assert.Contains("budget ceiling", results["ts_exceed"].ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, tinyCoordinator.CurrentReservedBytes);
    }
}
