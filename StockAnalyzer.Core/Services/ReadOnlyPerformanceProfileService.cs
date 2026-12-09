using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Read-only decorator over <see cref="IPerformanceProfileService"/> for co-hosted read-only / MCP hosts.
/// Scales working-memory budget and effective parallelism by <see cref="HostMemoryShareRatio"/> while
/// enforcing a hard floor of <see cref="DynamicResourceBoundsCalculator.MinWorkingMemoryHardBytes"/> (64 MiB),
/// and structurally refuses all profile mutations without touching disk.
/// </summary>
public sealed class ReadOnlyPerformanceProfileService : IPerformanceProfileService
{
    private const string MutationRefusedMessage = "Read-only host cannot mutate performance profiles.";

    private readonly IPerformanceProfileService _inner;

    public ReadOnlyPerformanceProfileService(
        IPerformanceProfileService inner,
        double hostMemoryShareRatio = DynamicResourceBoundsCalculator.DefaultReadOnlyHostMemoryShareRatio)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        if (!double.IsFinite(hostMemoryShareRatio)
            || hostMemoryShareRatio < DynamicResourceBoundsCalculator.MinHostMemoryShareRatio
            || hostMemoryShareRatio > DynamicResourceBoundsCalculator.MaxHostMemoryShareRatio)
        {
            throw new ArgumentOutOfRangeException(
                nameof(hostMemoryShareRatio),
                hostMemoryShareRatio,
                $"HostMemoryShareRatio must be within [{DynamicResourceBoundsCalculator.MinHostMemoryShareRatio}, {DynamicResourceBoundsCalculator.MaxHostMemoryShareRatio}].");
        }

        HostMemoryShareRatio = hostMemoryShareRatio;
    }

    public double HostMemoryShareRatio { get; }

    public HardwareCapabilitySnapshot CapabilitySnapshot => _inner.CapabilitySnapshot;

    public DynamicResourceBoundsSet Bounds => _inner.Bounds;

    public IReadOnlyList<PerformanceProfile> BuiltInPresets => _inner.BuiltInPresets;

    public IReadOnlyList<PerformanceProfile> CustomProfiles => _inner.CustomProfiles;

    public IReadOnlyList<PerformanceProfile> AllProfiles => _inner.AllProfiles;

    public PerformanceProfile ActiveProfile => _inner.ActiveProfile;

    public string? LastLoadError => _inner.LastLoadError;

    public bool IsReadOnlyFutureSchema => _inner.IsReadOnlyFutureSchema;

    public long StartupGpuResourceSizeBytes => _inner.StartupGpuResourceSizeBytes;

    public bool RequiresRestartForGpuChange => _inner.RequiresRestartForGpuChange;

    public event EventHandler<PerformanceProfile>? ActiveProfileChanged
    {
        add => _inner.ActiveProfileChanged += value;
        remove => _inner.ActiveProfileChanged -= value;
    }

    public PerformanceValidationResult Validate(PerformanceProfileParameters parameters)
        => _inner.Validate(parameters);

    public ResolvedPerformanceResources ResolveEffectiveResources(PerformanceExecutionOverrides? overrides = null)
    {
        var baseResources = _inner.ResolveEffectiveResources(overrides);
        if (HostMemoryShareRatio >= DynamicResourceBoundsCalculator.MaxHostMemoryShareRatio)
        {
            return baseResources;
        }

        long scaledBytes = DynamicResourceBoundsCalculator.AlignToWholeMiB(
            (long)(baseResources.MaxWorkingMemoryBudgetBytes.Value * HostMemoryShareRatio));
        long clampedBytes = Math.Max(DynamicResourceBoundsCalculator.MinWorkingMemoryHardBytes, scaledBytes);

        int scaledParallelism = Math.Max(
            1,
            (int)Math.Floor(baseResources.EffectiveParallelism.Value * HostMemoryShareRatio));

        return baseResources with
        {
            MaxWorkingMemoryBudgetBytes = baseResources.MaxWorkingMemoryBudgetBytes with { Value = clampedBytes },
            EffectiveParallelism = baseResources.EffectiveParallelism with { Value = scaledParallelism },
        };
    }

    public Task SelectProfileAsync(string profileId, CancellationToken ct = default)
        => throw new InvalidOperationException(MutationRefusedMessage);

    public Task<PerformanceProfile> CreateCustomProfileAsync(
        string displayName,
        string? basePresetId,
        PerformanceProfileParameters parameters,
        bool setActive = true,
        CancellationToken ct = default)
        => throw new InvalidOperationException(MutationRefusedMessage);

    public Task<PerformanceProfile> UpdateCustomProfileAsync(
        string profileId,
        string displayName,
        PerformanceProfileParameters parameters,
        bool setActive = true,
        CancellationToken ct = default)
        => throw new InvalidOperationException(MutationRefusedMessage);

    public Task DeleteCustomProfileAsync(string profileId, CancellationToken ct = default)
        => throw new InvalidOperationException(MutationRefusedMessage);

    public Task<PerformanceProfile> SaveDraftAsync(
        string sourceProfileId,
        string? customDisplayName,
        PerformanceProfileParameters draftParameters,
        CancellationToken ct = default)
        => throw new InvalidOperationException(MutationRefusedMessage);

    public Task ResetToStandardPresetAsync(CancellationToken ct = default)
        => throw new InvalidOperationException(MutationRefusedMessage);
}
