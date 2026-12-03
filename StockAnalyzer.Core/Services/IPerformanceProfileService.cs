using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Runtime SSoT managing hardware capability bounds, immutable built-in performance presets,
/// non-destructive custom profile persistence, and 3-tier resource resolution.
/// </summary>
public interface IPerformanceProfileService
{
    HardwareCapabilitySnapshot CapabilitySnapshot { get; }
    DynamicResourceBoundsSet Bounds { get; }

    IReadOnlyList<PerformanceProfile> BuiltInPresets { get; }
    IReadOnlyList<PerformanceProfile> CustomProfiles { get; }
    IReadOnlyList<PerformanceProfile> AllProfiles { get; }

    PerformanceProfile ActiveProfile { get; }
    string? LastLoadError { get; }
    bool IsReadOnlyFutureSchema => false;
    long StartupGpuResourceSizeBytes { get; }
    bool RequiresRestartForGpuChange { get; }

    event EventHandler<PerformanceProfile>? ActiveProfileChanged;

    PerformanceValidationResult Validate(PerformanceProfileParameters parameters);

    /// <summary>
    /// Resolves effective parameters using strictly ordered 3-tier precedence:
    /// Tier 1 (ExecutionOverrides) &gt; Tier 2 (Active PerformanceProfile) &gt; Tier 3 (Legacy fallbacks).
    /// </summary>
    ResolvedPerformanceResources ResolveEffectiveResources(PerformanceExecutionOverrides? overrides = null);

    Task SelectProfileAsync(string profileId, CancellationToken ct = default);

    Task<PerformanceProfile> CreateCustomProfileAsync(
        string displayName,
        string? basePresetId,
        PerformanceProfileParameters parameters,
        bool setActive = true,
        CancellationToken ct = default);

    Task<PerformanceProfile> UpdateCustomProfileAsync(
        string profileId,
        string displayName,
        PerformanceProfileParameters parameters,
        bool setActive = true,
        CancellationToken ct = default);

    Task DeleteCustomProfileAsync(string profileId, CancellationToken ct = default);

    /// <summary>
    /// Saves draft changes non-destructively: built-in sources are never overwritten and
    /// modified drafts from built-ins fork into a new Custom Profile automatically.
    /// </summary>
    Task<PerformanceProfile> SaveDraftAsync(
        string sourceProfileId,
        string? customDisplayName,
        PerformanceProfileParameters draftParameters,
        CancellationToken ct = default);

    Task ResetToStandardPresetAsync(CancellationToken ct = default);
}
