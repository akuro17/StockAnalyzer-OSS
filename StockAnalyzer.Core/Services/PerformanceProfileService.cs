using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Optimization;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Thread-safe manager for hardware presets, atomic custom profile persistence,
/// built-in immutability enforcement, and 3-tier resource resolution.
/// </summary>
public sealed class PerformanceProfileService : IPerformanceProfileService
{
    private readonly string _configFilePath;
    private readonly FrozenDictionary<string, PerformanceProfile> _builtInCatalog;
    private readonly IReadOnlyList<PerformanceProfile> _builtInOrdered;
    private readonly IOptions<RenderingSettings>? _legacyRenderingOptions;
    private readonly IOptions<InfrastructureSettings>? _legacyInfrastructureOptions;
    private readonly ILogger<PerformanceProfileService> _logger;
    private readonly object _sync = new();
    private readonly long? _startupGpuOverrideBytes;

    private List<PerformanceProfile> _customProfiles;
    private PerformanceProfile _activeProfile;
    private bool _hasExplicitPersistedProfile;

    public HardwareCapabilitySnapshot CapabilitySnapshot { get; }
    public DynamicResourceBoundsSet Bounds { get; }
    public string? LastLoadError { get; private set; }
    public bool IsReadOnlyFutureSchema { get; private set; }

    public IReadOnlyList<PerformanceProfile> BuiltInPresets => _builtInOrdered;

    public IReadOnlyList<PerformanceProfile> CustomProfiles
    {
        get { lock (_sync) return _customProfiles.ToArray(); }
    }

    public IReadOnlyList<PerformanceProfile> AllProfiles
    {
        get { lock (_sync) return _builtInOrdered.Concat(_customProfiles).ToArray(); }
    }

    public PerformanceProfile ActiveProfile
    {
        get { lock (_sync) return _activeProfile; }
    }

    public long StartupGpuResourceSizeBytes
        => _startupGpuOverrideBytes ?? PerformanceProfileStartupReader.StartupGpuResourceSizeBytes;

    public bool RequiresRestartForGpuChange
        => ResolveEffectiveResources().MaxGpuResourceSizeBytes.Value != StartupGpuResourceSizeBytes;

    public event EventHandler<PerformanceProfile>? ActiveProfileChanged;

    public PerformanceProfileService(
        IOptions<RenderingSettings>? legacyRenderingOptions = null,
        IOptions<InfrastructureSettings>? legacyInfrastructureOptions = null,
        ILogger<PerformanceProfileService>? logger = null)
        : this(
            configFilePath: null,
            snapshot: null,
            startupGpuOverrideBytes: null,
            legacyRenderingOptions: legacyRenderingOptions,
            legacyInfrastructureOptions: legacyInfrastructureOptions,
            logger: logger)
    {
    }

    /// <summary>
    /// Creates a profile service instance bound to an explicit <paramref name="configFilePath"/>
    /// for headless/read-only hosts without touching the default application config path.
    /// </summary>
    public static PerformanceProfileService CreateFromConfigPath(
        string configFilePath,
        ILogger<PerformanceProfileService>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configFilePath);
        return new PerformanceProfileService(
            configFilePath: configFilePath,
            snapshot: null,
            startupGpuOverrideBytes: null,
            legacyRenderingOptions: null,
            legacyInfrastructureOptions: null,
            logger: logger);
    }

    /// <summary>
    /// The same instance for a read-only host: loading writes nothing, so an empty or corrupt file is not copied beside itself.
    /// </summary>
    public static PerformanceProfileService CreateForReadOnlyHost(string configFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configFilePath);
        return new PerformanceProfileService(configFilePath: configFilePath, backUpCorruptFile: false);
    }

    internal PerformanceProfileService(
        string? configFilePath,
        HardwareCapabilitySnapshot? snapshot = null,
        long? startupGpuOverrideBytes = null,
        IOptions<RenderingSettings>? legacyRenderingOptions = null,
        IOptions<InfrastructureSettings>? legacyInfrastructureOptions = null,
        ILogger<PerformanceProfileService>? logger = null,
        bool backUpCorruptFile = true)
    {
        _configFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? PathDiscovery.ResolveConfigPathWithoutCreating(PerformanceProfile.ConfigFileName)
            : configFilePath;
        _startupGpuOverrideBytes = startupGpuOverrideBytes;
        _legacyRenderingOptions = legacyRenderingOptions;
        _legacyInfrastructureOptions = legacyInfrastructureOptions;
        _logger = logger ?? NullLogger<PerformanceProfileService>.Instance;

        var effectiveSnapshot = snapshot ?? PerformanceProfileStartupReader.StartupCapabilitySnapshot;
        Bounds = DynamicResourceBoundsCalculator.CreateBounds(effectiveSnapshot);
        CapabilitySnapshot = Bounds.Snapshot;
        _builtInCatalog = DynamicResourceBoundsCalculator.CreateBuiltInCatalog(CapabilitySnapshot);
        _builtInOrdered = new[]
        {
            _builtInCatalog[PerformanceProfile.BuiltInEcoId],
            _builtInCatalog[PerformanceProfile.BuiltInStandardId],
            _builtInCatalog[PerformanceProfile.BuiltInHighPerformanceId],
            _builtInCatalog[PerformanceProfile.BuiltInAutoId]
        };

        if (PerformanceProfileStartupReader.TryLoadStore(_configFilePath, out var store, out var loadError, backUpCorruptFile))
        {
            _hasExplicitPersistedProfile = true;
            _customProfiles = store.CustomProfiles.Select(NormalizeCustomProfile).ToList();
            _activeProfile = PerformanceProfileStartupReader.ResolveActiveProfile(store, _builtInCatalog, Bounds);
            if (store.SchemaVersion > PerformanceProfileStoreDto.CurrentSchemaVersion)
            {
                IsReadOnlyFutureSchema = true;
                LastLoadError =
                    $"Performance profiles schema version {store.SchemaVersion} exceeds supported version {PerformanceProfileStoreDto.CurrentSchemaVersion}; opened in read-only mode.";
                _logger.LogWarning(
                    "Performance profiles schema version {SchemaVersion} at {Path} exceeds supported version {SupportedVersion}; enabling read-only protection.",
                    store.SchemaVersion,
                    _configFilePath,
                    PerformanceProfileStoreDto.CurrentSchemaVersion);
            }
        }
        else
        {
            _hasExplicitPersistedProfile = false;
            LastLoadError = loadError;
            if (!string.IsNullOrEmpty(loadError))
            {
                _logger.LogWarning("Performance profiles load issue at {Path}: {Error}", _configFilePath, loadError);
            }
            _customProfiles = new List<PerformanceProfile>();
            _activeProfile = _builtInCatalog[PerformanceProfile.BuiltInStandardId];
        }

        _logger.LogInformation(
            "Performance profile service initialized: ActiveProfile={ActiveProfileId}, Cores={ProcessorCount}, TotalMemoryBytes={TotalMemoryBytes}, Is64Bit={Is64BitProcess}, IsLowMemoryHost={IsLowMemoryHost}, StartupGpuBytes={StartupGpuBytes}, ReadOnlyFutureSchema={ReadOnlyFutureSchema}",
            _activeProfile.Id,
            CapabilitySnapshot.ProcessorCount,
            CapabilitySnapshot.TotalAvailableMemoryBytes,
            CapabilitySnapshot.Is64BitProcess,
            CapabilitySnapshot.IsLowMemoryHost,
            StartupGpuResourceSizeBytes,
            IsReadOnlyFutureSchema);
    }

    public PerformanceValidationResult Validate(PerformanceProfileParameters parameters)
        => DynamicResourceBoundsCalculator.ValidateParameters(parameters, Bounds);

    public ResolvedPerformanceResources ResolveEffectiveResources(PerformanceExecutionOverrides? overrides = null)
    {
        PerformanceProfile profile;
        bool hasExplicitProfile;
        lock (_sync)
        {
            profile = _activeProfile;
            hasExplicitProfile = _hasExplicitPersistedProfile;
        }

        var p = profile.Parameters;
        string profileLabel = profile.DisplayName;

        // Tier 3 legacy fallbacks (only active when Tier 1 & Tier 2 user profile aren't explicitly set)
        RenderingSettings? legacyRendering = _legacyRenderingOptions?.Value;
        InfrastructureSettings? legacyInfra = _legacyInfrastructureOptions?.Value;

        int profileParallelism = DynamicResourceBoundsCalculator.ResolveEffectiveParallelism(p, CapabilitySnapshot);
        ResourceValueWithSource<int> resolvedParallelism;
        if (overrides?.MaxParallelism is int overridePar)
        {
            int clampedPar = Math.Clamp(overridePar, 1, int.MaxValue);
            resolvedParallelism = new(clampedPar, EffectiveResourceSource.ExecutionOverride, "ExecutionOverride");
        }
        else if (!hasExplicitProfile
                 && legacyInfra is not null
                 && (legacyInfra.ScreenerMaxParallelism != InfrastructureSettings.DefaultScreenerMaxParallelism
                     || legacyInfra.AutoScaleScreenerParallelism))
        {
            int legacyPar = HardwareConcurrencyPolicy.ResolveEffectiveParallelism(
                configured: legacyInfra.ScreenerMaxParallelism,
                autoScale: legacyInfra.AutoScaleScreenerParallelism,
                min: 1,
                max: InfrastructureSettings.DefaultMaxAutoScreenerParallelism,
                processorCountOverride: CapabilitySnapshot.ProcessorCount);
            resolvedParallelism = new(legacyPar, EffectiveResourceSource.LegacyFallback, "InfrastructureSettings");
        }
        else
        {
            resolvedParallelism = new(profileParallelism, EffectiveResourceSource.PerformanceProfile, profileLabel);
        }

        ResourceValueWithSource<long> resolvedGpu;
        if (overrides?.MaxGpuResourceSizeBytes is long overrideGpu)
        {
            resolvedGpu = new(
                Math.Clamp(overrideGpu, Bounds.GpuResourceBytesBand.HardMin, Bounds.GpuResourceBytesBand.HardMax),
                EffectiveResourceSource.ExecutionOverride,
                "ExecutionOverride");
        }
        else if (!hasExplicitProfile
                 && legacyRendering is not null
                 && legacyRendering.MaxGpuResourceSizeBytes != RenderingLimits.DefaultMaxGpuResourceSizeBytes)
        {
            resolvedGpu = new(
                Math.Clamp(legacyRendering.MaxGpuResourceSizeBytes, Bounds.GpuResourceBytesBand.HardMin, Bounds.GpuResourceBytesBand.HardMax),
                EffectiveResourceSource.LegacyFallback,
                "RenderingSettings");
        }
        else
        {
            resolvedGpu = new(p.MaxGpuResourceSizeBytes, EffectiveResourceSource.PerformanceProfile, profileLabel);
        }

        ResourceValueWithSource<T> ResolveField<T>(T? overrideVal, T profileVal) where T : struct
            => overrideVal.HasValue
                ? new ResourceValueWithSource<T>(overrideVal.Value, EffectiveResourceSource.ExecutionOverride, "ExecutionOverride")
                : new ResourceValueWithSource<T>(profileVal, EffectiveResourceSource.PerformanceProfile, profileLabel);

        return new ResolvedPerformanceResources(
            ActiveProfileId: profile.Id,
            ActiveProfileName: profileLabel,
            EffectiveParallelism: resolvedParallelism,
            MaxWorkingMemoryBudgetBytes: ResolveField(overrides?.MaxWorkingMemoryBudgetBytes, p.MaxWorkingMemoryBudgetBytes),
            MaxGpuResourceSizeBytes: resolvedGpu,
            ExpandedDslEnabled: ResolveField(overrides?.ExpandedDslEnabled, p.ExpandedDslEnabled),
            DslMaxExecutionOps: ResolveField(overrides?.DslMaxExecutionOps, p.DslMaxExecutionOps),
            DslMaxNestingDepth: ResolveField(overrides?.DslMaxNestingDepth, p.DslMaxNestingDepth),
            DslMaxArenaElements: ResolveField(overrides?.DslMaxArenaElements, p.DslMaxArenaElements),
            DslMaxArrayLength: ResolveField(overrides?.DslMaxArrayLength, p.DslMaxArrayLength),
            HeavyIndicatorSoftWarningPeriod: ResolveField(overrides?.HeavyIndicatorSoftWarningPeriod, p.HeavyIndicatorSoftWarningPeriod),
            MaxIndicatorPeriod: ResolveField(overrides?.MaxIndicatorPeriod, p.MaxIndicatorPeriod),
            AsyncOffloadThresholdElements: ResolveField(overrides?.AsyncOffloadThresholdElements, p.AsyncOffloadThresholdElements),
            EnableHeavyCalculationProgressAndWarning: ResolveField(overrides?.EnableHeavyCalculationProgressAndWarning, p.EnableHeavyCalculationProgressAndWarning));
    }

    public async Task SelectProfileAsync(string profileId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        await ExecutePersistedMutationAsync<PerformanceProfile>(
            () =>
            {
                var selected = FindProfileLocked(profileId)
                    ?? throw new KeyNotFoundException($"Performance profile '{profileId}' was not found.");
                var dto = CreateStoreSnapshot(selected.Id, _customProfiles.ToList());
                return (selected, dto, () =>
                {
                    _activeProfile = selected;
                    _hasExplicitPersistedProfile = true;
                }, (PerformanceProfile?)selected);
            },
            ct).ConfigureAwait(false);
    }

    public async Task<PerformanceProfile> CreateCustomProfileAsync(
        string displayName,
        string? basePresetId,
        PerformanceProfileParameters parameters,
        bool setActive = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        EnsureWritableSchema();
        EnsureValidHardBounds(parameters);

        string cleanName = string.IsNullOrWhiteSpace(displayName)
            ? throw new ArgumentException("Custom profile display name cannot be empty.", nameof(displayName))
            : displayName.Trim();

        return await ExecutePersistedMutationAsync<PerformanceProfile>(
            () =>
            {
                string uniqueName = EnsureUniqueCustomNameLocked(cleanName, excludeId: null);
                string newId = PerformanceProfile.CustomPrefix + Guid.NewGuid().ToString("N");
                var created = new PerformanceProfile
                {
                    Id = newId,
                    DisplayName = uniqueName,
                    Tier = PerformancePresetTier.Custom,
                    IsBuiltIn = false,
                    BasePresetId = basePresetId,
                    Parameters = parameters,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };

                var candidateList = new List<PerformanceProfile>(_customProfiles.Count + 1);
                candidateList.AddRange(_customProfiles);
                candidateList.Add(created);
                string candidateActiveId = setActive ? created.Id : _activeProfile.Id;
                var dto = CreateStoreSnapshot(candidateActiveId, candidateList);

                return (created, dto, () =>
                {
                    _customProfiles.Add(created);
                    if (setActive)
                    {
                        _activeProfile = created;
                    }
                    _hasExplicitPersistedProfile = true;
                }, setActive ? created : null);
            },
            ct).ConfigureAwait(false);
    }

    public async Task<PerformanceProfile> UpdateCustomProfileAsync(
        string profileId,
        string displayName,
        PerformanceProfileParameters parameters,
        bool setActive = true,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        ArgumentNullException.ThrowIfNull(parameters);
        EnsureWritableSchema();
        EnsureNotBuiltInTarget(profileId);
        EnsureValidHardBounds(parameters);

        string cleanName = string.IsNullOrWhiteSpace(displayName)
            ? throw new ArgumentException("Custom profile display name cannot be empty.", nameof(displayName))
            : displayName.Trim();

        return await ExecutePersistedMutationAsync<PerformanceProfile>(
            () =>
            {
                int idx = _customProfiles.FindIndex(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
                if (idx < 0)
                {
                    throw new KeyNotFoundException($"Custom profile '{profileId}' was not found.");
                }

                var existing = _customProfiles[idx];
                string uniqueName = EnsureUniqueCustomNameLocked(cleanName, excludeId: existing.Id);
                var updated = existing with
                {
                    DisplayName = uniqueName,
                    IsBuiltIn = false,
                    Tier = PerformancePresetTier.Custom,
                    Parameters = parameters,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };

                var candidateList = new List<PerformanceProfile>(_customProfiles);
                candidateList[idx] = updated;
                bool becomesActive = setActive || string.Equals(_activeProfile.Id, updated.Id, StringComparison.OrdinalIgnoreCase);
                string candidateActiveId = becomesActive ? updated.Id : _activeProfile.Id;
                var dto = CreateStoreSnapshot(candidateActiveId, candidateList);

                return (updated, dto, () =>
                {
                    _customProfiles[idx] = updated;
                    if (becomesActive)
                    {
                        _activeProfile = updated;
                    }
                    _hasExplicitPersistedProfile = true;
                }, becomesActive ? updated : null);
            },
            ct).ConfigureAwait(false);
    }

    public async Task DeleteCustomProfileAsync(string profileId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        EnsureWritableSchema();
        EnsureNotBuiltInTarget(profileId);

        await ExecutePersistedMutationAsync<bool>(
            () =>
            {
                int idx = _customProfiles.FindIndex(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
                if (idx < 0)
                {
                    throw new KeyNotFoundException($"Custom profile '{profileId}' was not found.");
                }

                bool wasActive = string.Equals(_activeProfile.Id, profileId, StringComparison.OrdinalIgnoreCase);
                PerformanceProfile? switchedTo = wasActive
                    ? _builtInCatalog[PerformanceProfile.BuiltInStandardId]
                    : null;

                var candidateList = new List<PerformanceProfile>(_customProfiles);
                candidateList.RemoveAt(idx);
                string candidateActiveId = switchedTo?.Id ?? _activeProfile.Id;
                var dto = CreateStoreSnapshot(candidateActiveId, candidateList);

                return (true, dto, () =>
                {
                    _customProfiles.RemoveAt(idx);
                    if (switchedTo is not null)
                    {
                        _activeProfile = switchedTo;
                    }
                    _hasExplicitPersistedProfile = true;
                }, switchedTo);
            },
            ct).ConfigureAwait(false);
    }

    public async Task<PerformanceProfile> SaveDraftAsync(
        string sourceProfileId,
        string? customDisplayName,
        PerformanceProfileParameters draftParameters,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceProfileId);
        ArgumentNullException.ThrowIfNull(draftParameters);
        EnsureWritableSchema();
        EnsureValidHardBounds(draftParameters);

        if (_builtInCatalog.TryGetValue(sourceProfileId, out var builtIn))
        {
            // Non-destructive inheritance: clean built-in selection persists active selection without cloning;
            // any parameter deviation forks immediately into an independent Custom Profile, never modifying the built-in.
            if (draftParameters.Equals(builtIn.Parameters))
            {
                await SelectProfileAsync(builtIn.Id, ct).ConfigureAwait(false);
                return builtIn;
            }

            string derivedName = string.IsNullOrWhiteSpace(customDisplayName)
                ? $"{builtIn.DisplayName} (Custom)"
                : customDisplayName.Trim();

            return await CreateCustomProfileAsync(
                derivedName,
                basePresetId: builtIn.Id,
                parameters: draftParameters,
                setActive: true,
                ct: ct).ConfigureAwait(false);
        }

        EnsureNotBuiltInTarget(sourceProfileId);

        PerformanceProfile? existingCustom;
        lock (_sync)
        {
            existingCustom = _customProfiles.FirstOrDefault(
                p => string.Equals(p.Id, sourceProfileId, StringComparison.OrdinalIgnoreCase));
        }

        if (existingCustom is null)
        {
            throw new KeyNotFoundException($"Performance profile '{sourceProfileId}' was not found.");
        }

        string targetName = string.IsNullOrWhiteSpace(customDisplayName)
            ? existingCustom.DisplayName
            : customDisplayName.Trim();

        return await UpdateCustomProfileAsync(
            existingCustom.Id,
            targetName,
            draftParameters,
            setActive: true,
            ct: ct).ConfigureAwait(false);
    }

    public Task ResetToStandardPresetAsync(CancellationToken ct = default)
        => SelectProfileAsync(PerformanceProfile.BuiltInStandardId, ct);

    private void EnsureNotBuiltInTarget(string profileId)
    {
        if (PerformanceProfile.IsBuiltInId(profileId) || _builtInCatalog.ContainsKey(profileId))
        {
            throw new InvalidOperationException(
                $"Built-in preset '{profileId}' is immutable and cannot be modified or deleted.");
        }
    }

    private void EnsureValidHardBounds(PerformanceProfileParameters parameters)
    {
        var result = Validate(parameters);
        if (!result.IsValid)
        {
            var first = result.HardErrors[0];
            throw new ArgumentOutOfRangeException(
                first.ParameterName,
                first.ActualValue,
                $"Parameter '{first.ParameterName}' value {first.ActualValue} must be within [{first.MinOrStandardMin}, {first.MaxOrStandardMax}].");
        }
    }

    private PerformanceProfile? FindProfileLocked(string id)
    {
        if (_builtInCatalog.TryGetValue(id, out var builtIn))
        {
            return builtIn;
        }

        return _customProfiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private PerformanceProfile NormalizeCustomProfile(PerformanceProfile raw)
    {
        return raw with
        {
            IsBuiltIn = false,
            Tier = PerformancePresetTier.Custom,
            Parameters = DynamicResourceBoundsCalculator.ClampParameters(raw.Parameters, Bounds)
        };
    }

    private string EnsureUniqueCustomNameLocked(string candidate, string? excludeId)
    {
        bool Exists(string name) =>
            _builtInOrdered.Any(p => string.Equals(p.DisplayName, name, StringComparison.OrdinalIgnoreCase))
            || _customProfiles.Any(p => !string.Equals(p.Id, excludeId, StringComparison.OrdinalIgnoreCase)
                                        && string.Equals(p.DisplayName, name, StringComparison.OrdinalIgnoreCase));

        if (!Exists(candidate))
        {
            return candidate;
        }

        for (int i = 2; i < 10_000; i++)
        {
            string numbered = $"{candidate} ({i})";
            if (!Exists(numbered))
            {
                return numbered;
            }
        }

        return $"{candidate} ({Guid.NewGuid():N})";
    }

    private void EnsureWritableSchema()
    {
        if (IsReadOnlyFutureSchema)
        {
            throw new InvalidOperationException(
                "Performance profile store uses a newer schema version and is opened in read-only mode.");
        }
    }

    private static PerformanceProfileStoreDto CreateStoreSnapshot(
        string activeProfileId,
        List<PerformanceProfile> customProfiles) => new()
    {
        SchemaVersion = PerformanceProfileStoreDto.CurrentSchemaVersion,
        ActiveProfileId = activeProfileId,
        CustomProfiles = customProfiles
    };

    private async Task<TResult> ExecutePersistedMutationAsync<TResult>(
        Func<(TResult Result, PerformanceProfileStoreDto Snapshot, Action Commit, PerformanceProfile? NewActiveProfile)> prepareLocked,
        CancellationToken ct)
    {
        EnsureWritableSchema();

        TResult result;
        PerformanceProfile? newActiveProfile;

        using (await SerializedPathGate.AcquireAsync(_configFilePath, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();

            PerformanceProfileStoreDto snapshotDto;
            Action commit;
            lock (_sync)
            {
                (result, snapshotDto, commit, newActiveProfile) = prepareLocked();
            }

            ct.ThrowIfCancellationRequested();
            await AtomicJsonFile.SaveAsync(
                _configFilePath,
                snapshotDto,
                PerformanceProfileStartupReader.SerializerOptions).ConfigureAwait(false);

            lock (_sync)
            {
                commit();
            }
        }

        if (newActiveProfile is not null)
        {
            ActiveProfileChanged?.Invoke(this, newActiveProfile);
        }

        return result;
    }
}
