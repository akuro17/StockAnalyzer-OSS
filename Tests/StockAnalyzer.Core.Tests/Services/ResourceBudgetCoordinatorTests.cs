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
    public void TryAcquire_RejectsOverflowingReservation_ButAcceptsExactCeilingAndZero()
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: long.MaxValue);
        Assert.True(coordinator.TryAcquire(long.MaxValue - 1, out IDisposable? held));
        using (held)
        {
            Assert.False(coordinator.TryAcquire(2, out IDisposable? rejected));
            Assert.Null(rejected);
            Assert.True(coordinator.TryAcquire(1, out IDisposable? atCeiling));
            using (atCeiling)
            {
                Assert.Equal(long.MaxValue, coordinator.CurrentReservedBytes);
                Assert.True(coordinator.TryAcquire(0, out IDisposable? zero));
                zero!.Dispose();
                Assert.Equal(long.MaxValue, coordinator.CurrentReservedBytes);
            }
        }

        Assert.Equal(0L, coordinator.CurrentReservedBytes);
        Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.TryAcquire(long.MinValue, out _));
    }

    [Fact]
    public async Task AcquireAsync_QueuesOverflowingReservation_UntilTheEarlierLeaseReleases()
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: long.MaxValue);
        using var earlier = await coordinator.AcquireAsync(long.MaxValue);
        Task<IDisposable> pending = coordinator.AcquireAsync(1).AsTask();
        Assert.False(pending.IsCompleted);
        Assert.Equal(long.MaxValue, coordinator.CurrentReservedBytes);

        earlier.Dispose();
        using IDisposable admitted = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1L, coordinator.CurrentReservedBytes);
    }

    [Fact]
    public async Task QueuedDispatch_StopsWhenAdmittingTheNextWaiterWouldOverflow()
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: long.MaxValue - 10);
        using var large = await coordinator.AcquireAsync(long.MaxValue - 40);
        using var small = await coordinator.AcquireAsync(10);
        Task<IDisposable> head = coordinator.AcquireAsync(25).AsTask();
        Task<IDisposable> tail = coordinator.AcquireAsync(long.MaxValue / 2).AsTask();
        Assert.False(head.IsCompleted);
        Assert.False(tail.IsCompleted);

        small.Dispose();
        using IDisposable first = await head.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(tail.IsCompleted);
        Assert.Equal(long.MaxValue - 15, coordinator.CurrentReservedBytes);

        large.Dispose();
        using IDisposable second = await tail.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(long.MaxValue / 2 + 25, coordinator.CurrentReservedBytes);
    }

    [Fact]
    public async Task AcquireAsync_AtMaxMinusOne_QueuesTwoAndAcceptsRemainingByte()
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: long.MaxValue);
        using IDisposable held = await coordinator.AcquireAsync(long.MaxValue - 1);
        Task<IDisposable> pending = coordinator.AcquireAsync(2).AsTask();
        Assert.False(pending.IsCompleted);
        Assert.True(coordinator.TryAcquire(1, out IDisposable? exact));
        using (exact)
        {
            Assert.Equal(long.MaxValue, coordinator.CurrentReservedBytes);
            using IDisposable zero = await coordinator.AcquireAsync(0);
            Assert.Equal(long.MaxValue, coordinator.CurrentReservedBytes);
        }
        Assert.False(pending.IsCompleted);
        held.Dispose();
        using IDisposable resumed = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2L, coordinator.CurrentReservedBytes);
    }

    [Theory]
    [InlineData(1_000L)]
    [InlineData(67_108_864L)]
    public async Task ExactCeilingAndOneByteOver_PreserveAdmissionAndExceptionFields(long ceiling)
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: ceiling);
        var error = Assert.Throws<ResourceBudgetExceededException>(() => coordinator.AcquireAsync(ceiling + 1));
        Assert.Equal(ceiling + 1, error.EstimatedBytes);
        Assert.Equal(ceiling, error.BudgetBytes);
        Assert.False(coordinator.TryAcquire(ceiling + 1, out IDisposable? rejected));
        Assert.Null(rejected);
        using IDisposable exact = await coordinator.AcquireAsync(ceiling);
        Assert.Equal(ceiling, coordinator.CurrentReservedBytes);
        exact.Dispose();
        exact.Dispose();
        Assert.Equal(0L, coordinator.CurrentReservedBytes);
        using IDisposable later = await coordinator.AcquireAsync(1);
        Assert.Equal(1L, coordinator.CurrentReservedBytes);
    }

    [Fact]
    public async Task ProfileShrink_RetainsActiveLeaseRejectsOversizedHeadAndResumesTailAfterRelease()
    {
        var service = CreateProfileService(new HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, Is64BitProcess: true));
        await service.SelectProfileAsync(PerformanceProfile.BuiltInEcoId);
        long smallerCeiling = ResourceBudgetCoordinator.CeilingFor(service.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value);
        await service.SelectProfileAsync(PerformanceProfile.BuiltInStandardId);
        using var coordinator = new ResourceBudgetCoordinator(service);
        long originalCeiling = coordinator.EffectiveCeilingBytes;
        Assert.True(originalCeiling > smallerCeiling);
        using IDisposable held = await coordinator.AcquireAsync(originalCeiling);
        Task<IDisposable> oversizedHead = coordinator.AcquireAsync(originalCeiling).AsTask();
        Task<IDisposable> tail = coordinator.AcquireAsync(1).AsTask();
        Assert.False(oversizedHead.IsCompleted);
        Assert.False(tail.IsCompleted);

        await service.SelectProfileAsync(PerformanceProfile.BuiltInEcoId);
        var error = await Assert.ThrowsAsync<ResourceBudgetExceededException>(() => oversizedHead);
        Assert.Equal(originalCeiling, error.EstimatedBytes);
        Assert.Equal(smallerCeiling, error.BudgetBytes);
        Assert.Equal(originalCeiling, coordinator.CurrentReservedBytes);
        Assert.False(coordinator.TryAcquire(1, out IDisposable? rejected));
        Assert.Null(rejected);
        Assert.False(tail.IsCompleted);
        Assert.True(coordinator.TryAcquire(0, out IDisposable? zero));
        zero!.Dispose();
        Assert.Equal(originalCeiling, coordinator.CurrentReservedBytes);

        held.Dispose();
        using IDisposable resumed = await tail.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1L, coordinator.CurrentReservedBytes);
    }

    [Fact]
    public async Task QueuedFifo_DoesNotPassLiveHead_AndTryAcquireKeepsItsExistingIndependentAdmission()
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: 100);
        using IDisposable held = await coordinator.AcquireAsync(80);
        Task<IDisposable> head = coordinator.AcquireAsync(30).AsTask();
        Task<IDisposable> tail = coordinator.AcquireAsync(10).AsTask();
        Assert.False(head.IsCompleted);
        Assert.False(tail.IsCompleted);
        Assert.True(coordinator.TryAcquire(5, out IDisposable? direct));
        Assert.Equal(85L, coordinator.CurrentReservedBytes);
        direct!.Dispose();
        Assert.False(head.IsCompleted);
        Assert.False(tail.IsCompleted);
        held.Dispose();
        using IDisposable first = await head.WaitAsync(TimeSpan.FromSeconds(5));
        using IDisposable second = await tail.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(40L, coordinator.CurrentReservedBytes);
    }

    [Fact]
    public async Task CancelledQueueHead_IsDroppedOnRelease_WithoutChargingIt()
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: 100);
        using IDisposable held = await coordinator.AcquireAsync(90);
        using var cancellation = new CancellationTokenSource();
        Task<IDisposable> head = coordinator.AcquireAsync(30, cancellation.Token).AsTask();
        Task<IDisposable> tail = coordinator.AcquireAsync(10).AsTask();
        Assert.False(tail.IsCompleted);
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => head);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(90L, coordinator.CurrentReservedBytes);
        held.Dispose();
        using IDisposable resumed = await tail.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(10L, coordinator.CurrentReservedBytes);
    }

    [Fact]
    public async Task ZeroAndNegativeRequests_PreserveValidationCancellationAndDisposalOrder()
    {
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: 100);
        coordinator.Dispose();
        Assert.True(coordinator.TryAcquire(0, out IDisposable? zero));
        zero!.Dispose();
        using IDisposable asyncZero = await coordinator.AcquireAsync(0);
        Assert.Equal(0L, coordinator.CurrentReservedBytes);
        Assert.Throws<ObjectDisposedException>(() => coordinator.TryAcquire(1, out _));
        Assert.Throws<ObjectDisposedException>(() => coordinator.AcquireAsync(1));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => coordinator.AcquireAsync(0, cancellation.Token));
        Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.TryAcquire(-1, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.AcquireAsync(-1, cancellation.Token));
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
    [Fact]
    public async Task ReadOnlyObservationsRemainCoherentDuringActiveProfileChanges()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profiles = CreateProfileService(snapshot);
        var host = new ReadOnlyPerformanceProfileService(profiles, 0.25);
        using var coordinator = new ResourceBudgetCoordinator(host);
        IResourceBudgetObservationSource observations = coordinator;
        var known = new HashSet<ResourceBudgetObservation>();
        foreach (string profile in new[] { PerformanceProfile.BuiltInStandardId, PerformanceProfile.BuiltInEcoId })
        {
            await profiles.SelectProfileAsync(profile);
            var independentlyResolved = host.ResolveEffectiveResources();
            long budget = independentlyResolved.MaxWorkingMemoryBudgetBytes.Value;
            known.Add(new(budget, ResourceBudgetCoordinator.CeilingFor(budget), independentlyResolved.EffectiveParallelism.Value, 0.25));
        }
        Assert.Equal(2, known.Count);
        Assert.True(coordinator.TryAcquire(43, out var lease));
        using (lease!)
        using (var ready = new Barrier(3))
        {
            int events = 0;
            profiles.ActiveProfileChanged += (_, _) => Interlocked.Increment(ref events);
            var updates = Task.Run(async () =>
            {
                Assert.True(ready.SignalAndWait(TimeSpan.FromSeconds(5)));
                for (int i = 0; i < 30; i++)
                    await profiles.SelectProfileAsync(i % 2 == 0 ? PerformanceProfile.BuiltInStandardId : PerformanceProfile.BuiltInEcoId);
            });
            var reads = new Task[2];
            for (int worker = 0; worker < reads.Length; worker++)
            {
                reads[worker] = Task.Run(() =>
                {
                    Assert.True(ready.SignalAndWait(TimeSpan.FromSeconds(5)));
                    for (int i = 0; i < 300; i++)
                    {
                        Assert.True(observations.TryObserve(host, out var observed));
                        Assert.Contains(observed, known);
                        Assert.Equal(43, coordinator.CurrentReservedBytes);
                    }
                });
            }
            await Task.WhenAll(updates, reads[0], reads[1]).WaitAsync(TimeSpan.FromSeconds(12));
            Assert.Equal(30, events);
            Assert.Equal(43, coordinator.CurrentReservedBytes);
        }
    }

    [Fact]
    public void ReadOnlyObservationHasNoFallbackForMismatchedOrDisposedCoordinator()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profiles = CreateProfileService(snapshot);
        var host = new ReadOnlyPerformanceProfileService(profiles, 0.25);
        using var coordinator = new ResourceBudgetCoordinator(host);
        Assert.False(coordinator.TryObserve(new ReadOnlyPerformanceProfileService(profiles, 0.25), out _));
        using var profileless = new ResourceBudgetCoordinator(explicitCeilingBytes: 12345);
        Assert.False(profileless.TryObserve(host, out _));
        coordinator.Dispose();
        Assert.False(coordinator.TryObserve(host, out _));
    }
}
