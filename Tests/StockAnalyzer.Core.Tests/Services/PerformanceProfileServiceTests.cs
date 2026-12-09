using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class PerformanceProfileServiceTests : IDisposable
{
    private const long GiB = DynamicResourceBoundsCalculator.Gibibyte;
    private const long MiB = DynamicResourceBoundsCalculator.Mebibyte;

    private readonly string _tempDir;
    private readonly string _configPath;

    public PerformanceProfileServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"PerfProfileTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, PerformanceProfile.ConfigFileName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore cleanup */ }
    }

    [Fact]
    public async Task BuiltInPresets_RejectMutationAndDeletionStructurally()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16 * GiB, Is64BitProcess: true);
        var sut = new PerformanceProfileService(_configPath, snapshot);
        var standard = sut.ActiveProfile;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.UpdateCustomProfileAsync(PerformanceProfile.BuiltInStandardId, "Hacked", standard.Parameters));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.DeleteCustomProfileAsync(PerformanceProfile.BuiltInAutoId));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.DeleteCustomProfileAsync("BUILTIN:ECO"));
    }

    [Fact]
    public async Task SaveDraftAsync_OnModifiedBuiltIn_ForksCustomProfileLeavingBuiltInImmutable()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 32 * GiB, Is64BitProcess: true);
        var sut = new PerformanceProfileService(_configPath, snapshot);
        var ecoOriginal = sut.BuiltInPresets[0];
        Assert.Equal(PerformanceProfile.BuiltInEcoId, ecoOriginal.Id);

        var edited = ecoOriginal.Parameters with
        {
            MaxWorkingMemoryBudgetBytes = 6L * GiB,
            AutoScaleParallelism = false,
            MaxParallelism = 6
        };

        var savedCustom = await sut.SaveDraftAsync(PerformanceProfile.BuiltInEcoId, "Eco Tuned", edited);

        Assert.False(savedCustom.IsBuiltIn);
        Assert.StartsWith(PerformanceProfile.CustomPrefix, savedCustom.Id, StringComparison.Ordinal);
        Assert.Equal(PerformanceProfile.BuiltInEcoId, savedCustom.BasePresetId);
        Assert.Equal("Eco Tuned", savedCustom.DisplayName);
        Assert.Equal(6, savedCustom.Parameters.MaxParallelism);

        // Built-in Eco preset remains strictly unchanged and persisted store survives reload
        var reloaded = new PerformanceProfileService(_configPath, snapshot);
        Assert.Equal(savedCustom.Id, reloaded.ActiveProfile.Id);
        Assert.Equal(ecoOriginal.Parameters, reloaded.BuiltInPresets[0].Parameters);
    }

    [Fact]
    public async Task AutoPreset_MatchesPreDiStartupReaderBitForBit_NoFalseRestartBanner()
    {
        var snapshot = new HardwareCapabilitySnapshot(12, 32 * GiB, Is64BitProcess: true);
        var sut = new PerformanceProfileService(_configPath, snapshot);
        await sut.SelectProfileAsync(PerformanceProfile.BuiltInAutoId);

        long startupGpu = PerformanceProfileStartupReader.ResolveGpuResourceSizeBytes(
            appsettingsPath: Path.Combine(_tempDir, "missing_appsettings.json"),
            isDesignMode: false,
            profileConfigPath: _configPath,
            snapshot: snapshot);

        var reloaded = new PerformanceProfileService(
            _configPath,
            snapshot,
            startupGpuOverrideBytes: startupGpu);

        Assert.Equal(PerformanceProfile.BuiltInAutoId, reloaded.ActiveProfile.Id);
        Assert.Equal(startupGpu, reloaded.ActiveProfile.Parameters.MaxGpuResourceSizeBytes);
        Assert.False(reloaded.RequiresRestartForGpuChange);
    }

    [Fact]
    public async Task CorruptJsonAndTamperedBuiltInEntriesInCustomList_RecoverSafely()
    {
        File.WriteAllText(_configPath, "{ invalid json !!!");
        var snapshot = new HardwareCapabilitySnapshot(4, 8 * GiB, Is64BitProcess: true);
        var corruptedLoad = new PerformanceProfileService(_configPath, snapshot);

        Assert.NotNull(corruptedLoad.LastLoadError);
        Assert.Equal(PerformanceProfile.BuiltInStandardId, corruptedLoad.ActiveProfile.Id);

        // Tampered file attempting to sneak a builtin:* entry into customProfiles
        string tamperedJson = """
        {
          "schemaVersion": 1,
          "activeProfileId": "builtin:high_performance",
          "customProfiles": [
            {
              "id": "builtin:eco",
              "displayName": "Tampered",
              "tier": "Eco",
              "isBuiltIn": true,
              "parameters": { "autoScaleParallelism": false, "maxParallelism": 1, "reservedCpuCores": 0, "maxWorkingMemoryBudgetBytes": 100000000, "maxGpuResourceSizeBytes": 67108864 }
            }
          ]
        }
        """;
        File.WriteAllText(_configPath, tamperedJson);

        var sanitizedLoad = new PerformanceProfileService(_configPath, snapshot);
        Assert.Empty(sanitizedLoad.CustomProfiles);
        Assert.Equal(PerformanceProfile.BuiltInHighPerformanceId, sanitizedLoad.ActiveProfile.Id);
    }

    [Fact]
    public async Task ThreeTierPrecedence_RespectsOverrideAboveProfileAboveLegacyFallback()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16 * GiB, Is64BitProcess: true);
        var legacyInfra = Options.Create(new InfrastructureSettings { ScreenerMaxParallelism = 5 });
        var legacyRendering = Options.Create(new RenderingSettings { MaxGpuResourceSizeBytes = 256L * MiB });

        // No file saved yet -> Tier 3 legacy non-default values win over unset profile
        var beforeSave = new PerformanceProfileService(_configPath, snapshot, null, legacyRendering, legacyInfra);
        var tier3 = beforeSave.ResolveEffectiveResources();
        Assert.Equal(5, tier3.EffectiveParallelism.Value);
        Assert.Equal(EffectiveResourceSource.LegacyFallback, tier3.EffectiveParallelism.Source);
        Assert.Equal(256L * MiB, tier3.MaxGpuResourceSizeBytes.Value);
        Assert.Equal(EffectiveResourceSource.LegacyFallback, tier3.MaxGpuResourceSizeBytes.Source);

        // Save active profile -> Tier 2 wins over Tier 3
        await beforeSave.SelectProfileAsync(PerformanceProfile.BuiltInEcoId);
        var tier2 = beforeSave.ResolveEffectiveResources();
        Assert.Equal(EffectiveResourceSource.PerformanceProfile, tier2.EffectiveParallelism.Source);
        Assert.Equal(64L * MiB, tier2.MaxGpuResourceSizeBytes.Value);
        Assert.Equal(EffectiveResourceSource.PerformanceProfile, tier2.MaxGpuResourceSizeBytes.Source);

        // Explicit run override -> Tier 1 wins over Tier 2 & Tier 3
        var tier1 = beforeSave.ResolveEffectiveResources(new PerformanceExecutionOverrides(MaxParallelism: 12, MaxGpuResourceSizeBytes: 512L * MiB));
        Assert.Equal(12, tier1.EffectiveParallelism.Value);
        Assert.Equal(EffectiveResourceSource.ExecutionOverride, tier1.EffectiveParallelism.Source);
        Assert.Equal(512L * MiB, tier1.MaxGpuResourceSizeBytes.Value);
        Assert.Equal(EffectiveResourceSource.ExecutionOverride, tier1.MaxGpuResourceSizeBytes.Source);
    }

    [Fact]
    public async Task DeleteActiveCustomProfile_SwitchesCleanlyBackToStandardPreset()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16 * GiB, Is64BitProcess: true);
        var sut = new PerformanceProfileService(_configPath, snapshot);
        var custom = await sut.CreateCustomProfileAsync(
            "My Temp Profile",
            PerformanceProfile.BuiltInStandardId,
            sut.ActiveProfile.Parameters with { ReservedCpuCores = 1 });

        Assert.Equal(custom.Id, sut.ActiveProfile.Id);

        await sut.DeleteCustomProfileAsync(custom.Id);

        Assert.Equal(PerformanceProfile.BuiltInStandardId, sut.ActiveProfile.Id);
        Assert.Empty(sut.CustomProfiles);
    }

    [Fact]
    public void RequiresRestartForGpuChange_UsesTier3RenderingSettingsWhenUnconfigured()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16 * GiB, Is64BitProcess: true);
        long startupBytes = 256L * MiB;
        var legacyRendering = Options.Create(new RenderingSettings { MaxGpuResourceSizeBytes = startupBytes });
        var sut = new PerformanceProfileService(
            _configPath,
            snapshot,
            startupGpuOverrideBytes: startupBytes,
            legacyRenderingOptions: legacyRendering);

        Assert.False(sut.RequiresRestartForGpuChange);

        var differentStartup = new PerformanceProfileService(
            _configPath,
            snapshot,
            startupGpuOverrideBytes: 128L * MiB,
            legacyRenderingOptions: legacyRendering);

        Assert.True(differentStartup.RequiresRestartForGpuChange);
    }

    [Fact]
    public void CorruptJsonCreatesTimestampedBackupFile()
    {
        File.WriteAllText(_configPath, "{ invalid json !!!");
        var snapshot = new HardwareCapabilitySnapshot(4, 8 * GiB, Is64BitProcess: true);
        var loaded = new PerformanceProfileService(_configPath, snapshot);

        Assert.NotNull(loaded.LastLoadError);
        string dir = Path.GetDirectoryName(_configPath)!;
        string prefix = Path.GetFileName(_configPath) + ".corrupt.";
        var backups = Directory.GetFiles(dir, prefix + "*");
        Assert.NotEmpty(backups);
    }

    [Fact]
    public async Task FutureSchemaVersionOpensReadOnlyAndBlocksWritesWithoutOverwriting()
    {
        const string futureJson = """
            {
              "SchemaVersion": 99,
              "ActiveProfileId": "builtin:standard",
              "CustomProfiles": []
            }
            """;
        await File.WriteAllTextAsync(_configPath, futureJson);

        var snapshot = new HardwareCapabilitySnapshot(4, 8 * GiB, Is64BitProcess: true);
        var service = new PerformanceProfileService(_configPath, snapshot);

        Assert.True(service.IsReadOnlyFutureSchema);
        Assert.NotNull(service.LastLoadError);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SelectProfileAsync(PerformanceProfile.BuiltInEcoId));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SaveDraftAsync(
                PerformanceProfile.BuiltInStandardId,
                "Blocked",
                service.ActiveProfile.Parameters with { MaxParallelism = 1 }));

        string onDisk = await File.ReadAllTextAsync(_configPath);
        Assert.Contains("\"SchemaVersion\": 99", onDisk);
    }

    [Fact]
    public async Task FailedOrCanceledPersistenceLeavesInMemoryStateUnchangedAndDoesNotNotify()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16 * GiB, Is64BitProcess: true);
        var service = new PerformanceProfileService(_configPath, snapshot);
        await service.SelectProfileAsync(PerformanceProfile.BuiltInStandardId);

        int eventCount = 0;
        service.ActiveProfileChanged += (_, _) => System.Threading.Interlocked.Increment(ref eventCount);

        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.SelectProfileAsync(PerformanceProfile.BuiltInHighPerformanceId, cts.Token));

        Assert.Equal(PerformanceProfile.BuiltInStandardId, service.ActiveProfile.Id);
        Assert.Equal(0, eventCount);

        // Lock target file exclusively so AtomicJsonFile.SaveAsync fails during write/replace
        using (new FileStream(_configPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var ex = await Assert.ThrowsAnyAsync<Exception>(
                () => service.SelectProfileAsync(PerformanceProfile.BuiltInEcoId));
            Assert.True(ex is IOException or UnauthorizedAccessException);
        }

        Assert.Equal(PerformanceProfile.BuiltInStandardId, service.ActiveProfile.Id);
        Assert.Equal(0, eventCount);
    }

    [Fact]
    public async Task ConcurrentCustomProfileCreationsPreserveAllProfilesWithoutLostUpdates()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16 * GiB, Is64BitProcess: true);
        var service = new PerformanceProfileService(_configPath, snapshot);
        var baseParams = service.ActiveProfile.Parameters;

        var tasks = new System.Threading.Tasks.Task[6];
        for (int i = 0; i < tasks.Length; i++)
        {
            tasks[i] = service.CreateCustomProfileAsync(
                $"Concurrent-{i}",
                PerformanceProfile.BuiltInStandardId,
                baseParams,
                setActive: false);
        }

        await Task.WhenAll(tasks);

        Assert.Equal(6, service.CustomProfiles.Count);
        var reloaded = new PerformanceProfileService(_configPath, snapshot);
        Assert.Equal(6, reloaded.CustomProfiles.Count);
    }

    [Fact]
    public void RecordedStartupCapabilitySnapshotIsReusedWhenSnapshotOmitted()
    {
        var customStartup = new HardwareCapabilitySnapshot(12, 24 * GiB, Is64BitProcess: true);
        PerformanceProfileStartupReader.RecordStartupCapabilitySnapshot(customStartup);

        var service = new PerformanceProfileService(_configPath, snapshot: null);
        Assert.Equal(12, service.CapabilitySnapshot.ProcessorCount);
        Assert.Equal(24 * GiB, service.CapabilitySnapshot.TotalAvailableMemoryBytes);
    }

    [Fact]
    public async Task ReadOnlyPerformanceProfileService_ScalesResourcesWithHardFloor_AndRefusesMutationsWithoutWriting()
    {
        // Small-memory host (~128 MiB -> Standard ~64 MiB * 0.5 = 32 MiB) MUST clamp to MinWorkingMemoryHardBytes (64 MiB).
        var lowMemSnapshot = new HardwareCapabilitySnapshot(8, 128 * MiB, Is64BitProcess: true);
        var innerLow = new PerformanceProfileService(Path.Combine(_tempDir, "ro_low.json"), lowMemSnapshot);
        var roLow = new ReadOnlyPerformanceProfileService(innerLow, hostMemoryShareRatio: 0.5);

        var lowRes = roLow.ResolveEffectiveResources();
        Assert.Equal(DynamicResourceBoundsCalculator.MinWorkingMemoryHardBytes, lowRes.MaxWorkingMemoryBudgetBytes.Value);
        Assert.Equal(Math.Max(1, innerLow.ResolveEffectiveResources().EffectiveParallelism.Value / 2), lowRes.EffectiveParallelism.Value);

        // Normal host with ratio = 0.5 scales both memory budget and parallelism; ratio = 1.0 preserves full standalone values.
        var normalSnapshot = new HardwareCapabilitySnapshot(16, 32 * GiB, Is64BitProcess: true);
        var innerNormal = new PerformanceProfileService(Path.Combine(_tempDir, "ro_normal.json"), normalSnapshot);
        var roShared = new ReadOnlyPerformanceProfileService(innerNormal, hostMemoryShareRatio: 0.5);
        var roStandalone = new ReadOnlyPerformanceProfileService(innerNormal, hostMemoryShareRatio: 1.0);

        Assert.Equal(innerNormal.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value, roStandalone.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value);
        Assert.Equal(innerNormal.ResolveEffectiveResources().EffectiveParallelism.Value, roStandalone.ResolveEffectiveResources().EffectiveParallelism.Value);
        long expectedSharedBytes = Math.Max(
            DynamicResourceBoundsCalculator.MinWorkingMemoryHardBytes,
            DynamicResourceBoundsCalculator.AlignToWholeMiB((long)(innerNormal.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value * 0.5)));
        Assert.Equal(expectedSharedBytes, roShared.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value);
        Assert.Equal(innerNormal.ResolveEffectiveResources().EffectiveParallelism.Value / 2, roShared.ResolveEffectiveResources().EffectiveParallelism.Value);

        // Out-of-range ratios rejected immediately.
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReadOnlyPerformanceProfileService(innerNormal, 0.09));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReadOnlyPerformanceProfileService(innerNormal, 1.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReadOnlyPerformanceProfileService(innerNormal, double.NaN));

        // All mutations throw InvalidOperationException and write nothing to disk.
        string roPath = Path.Combine(_tempDir, "ro_normal.json");
        Assert.False(File.Exists(roPath));
        await Assert.ThrowsAsync<InvalidOperationException>(() => roShared.SelectProfileAsync(PerformanceProfile.BuiltInEcoId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => roShared.CreateCustomProfileAsync("X", PerformanceProfile.BuiltInStandardId, innerNormal.ActiveProfile.Parameters));
        await Assert.ThrowsAsync<InvalidOperationException>(() => roShared.UpdateCustomProfileAsync("x", "X", innerNormal.ActiveProfile.Parameters));
        await Assert.ThrowsAsync<InvalidOperationException>(() => roShared.DeleteCustomProfileAsync("x"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => roShared.SaveDraftAsync(PerformanceProfile.BuiltInStandardId, "X", innerNormal.ActiveProfile.Parameters));
        await Assert.ThrowsAsync<InvalidOperationException>(() => roShared.ResetToStandardPresetAsync());
        Assert.False(File.Exists(roPath));
    }
}
