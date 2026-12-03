using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Optimization;

namespace StockAnalyzer.Core.Models.Settings;

/// <summary>
/// Built-in hardware preset tier or user-managed custom profile classification.
/// </summary>
public enum PerformancePresetTier
{
    Eco = 0,
    Standard = 1,
    HighPerformance = 2,
    AutoDetected = 3,
    Custom = 99
}

/// <summary>
/// 3-tier resolution provenance for resource parameters:
/// Tier 1 (ExecutionOverride) > Tier 2 (PerformanceProfile) > Tier 3 (LegacyFallback).
/// </summary>
public enum EffectiveResourceSource
{
    ExecutionOverride = 0,
    PerformanceProfile = 1,
    LegacyFallback = 2
}

/// <summary>
/// Validation severity for performance profile parameters.
/// Hard errors block saving; soft warnings advise without blocking.
/// </summary>
public enum PerformanceValidationSeverity
{
    SoftWarning = 0,
    HardError = 1
}

/// <summary>
/// Immutable snapshot of host hardware capabilities used to compute dynamic safety bounds
/// and auto-detected hardware presets deterministically (and injectably in unit tests).
/// </summary>
public sealed record HardwareCapabilitySnapshot(
    int ProcessorCount,
    long TotalAvailableMemoryBytes,
    bool Is64BitProcess)
{
    public const long FallbackMinMemoryBytes = 256L * 1024L * 1024L;

    /// <summary>
    /// True when the OS reported an explicit positive memory limit below <see cref="FallbackMinMemoryBytes"/>.
    /// </summary>
    public bool IsLowMemoryHost => TotalAvailableMemoryBytes > 0 && TotalAvailableMemoryBytes < FallbackMinMemoryBytes;

    /// <summary>
    /// Captures the current runtime CPU count, memory capacity, and process bitness.
    /// Preserves positive reported memory values even below 256 MiB while falling back to
    /// <see cref="FallbackMinMemoryBytes"/> only when the runtime reports a non-positive value.
    /// </summary>
    public static HardwareCapabilitySnapshot CaptureCurrent()
    {
        var memInfo = GC.GetGCMemoryInfo();
        long reportedBytes = memInfo.TotalAvailableMemoryBytes;
        long totalBytes = reportedBytes > 0 ? reportedBytes : FallbackMinMemoryBytes;
        return new HardwareCapabilitySnapshot(
            ProcessorCount: Math.Max(1, Environment.ProcessorCount),
            TotalAvailableMemoryBytes: totalBytes,
            Is64BitProcess: Environment.Is64BitProcess);
    }
}

/// <summary>
/// Resource budget parameters encapsulated within a performance profile.
/// </summary>
public sealed record PerformanceProfileParameters
{
    public bool AutoScaleParallelism { get; init; } = true;
    public int MaxParallelism { get; init; }
    public int ReservedCpuCores { get; init; } = HardwareConcurrencyPolicy.DefaultReservedCores;

    public long MaxWorkingMemoryBudgetBytes { get; init; }
    public long MaxGpuResourceSizeBytes { get; init; } = RenderingLimits.DefaultMaxGpuResourceSizeBytes;

    // Default false preserves the static DslArrayArena.MaxArrayLength = 512 / MCP / ParallelizationThreshold contract.
    public bool ExpandedDslEnabled { get; init; }
    public int DslMaxExecutionOps { get; init; } = DslExecutionBudget.DefaultMaxOps;
    public int DslMaxNestingDepth { get; init; } = DslExecutionBudget.DefaultMaxDepth;
    public int DslMaxArenaElements { get; init; } = DslArrayArena.DefaultMaxArenaElements;
    public int DslMaxArrayLength { get; init; } = DslArrayArena.MaxArrayLength;

    public int HeavyIndicatorSoftWarningPeriod { get; init; } = 2_000;
    public int MaxIndicatorPeriod { get; init; } = 10_000;
    public int AsyncOffloadThresholdElements { get; init; } = 1_024;
    public bool EnableHeavyCalculationProgressAndWarning { get; init; } = true;
}

/// <summary>
/// Immutable representation of a built-in preset or a persisted custom performance profile.
/// </summary>
public sealed record PerformanceProfile
{
    public const string BuiltInPrefix = "builtin:";
    public const string CustomPrefix = "custom:";

    public const string BuiltInEcoId = BuiltInPrefix + "eco";
    public const string BuiltInStandardId = BuiltInPrefix + "standard";
    public const string BuiltInHighPerformanceId = BuiltInPrefix + "high_performance";
    public const string BuiltInAutoId = BuiltInPrefix + "auto";

    public const string ConfigFileName = "performance_profiles.json";

    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required PerformancePresetTier Tier { get; init; }
    public required bool IsBuiltIn { get; init; }
    public string? BasePresetId { get; init; }
    public required PerformanceProfileParameters Parameters { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Returns true if the supplied profile identifier belongs to the reserved built-in namespace.
    /// </summary>
    public static bool IsBuiltInId(string? id)
        => !string.IsNullOrWhiteSpace(id) && id.StartsWith(BuiltInPrefix, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// On-disk JSON persistence DTO for user-created custom profiles and active selection.
/// Built-in presets are never stored as editable entities here.
/// </summary>
public sealed record PerformanceProfileStoreDto
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string ActiveProfileId { get; init; } = PerformanceProfile.BuiltInStandardId;
    public List<PerformanceProfile> CustomProfiles { get; init; } = new();
}

/// <summary>
/// Pairs a resolved scalar resource limit with its resolution source for transparency and UI badges.
/// </summary>
public readonly record struct ResourceValueWithSource<T>(
    T Value,
    EffectiveResourceSource Source,
    string? SourceDetail = null);

/// <summary>
/// 3-tier resolved effective resource snapshot used across computation engines.
/// </summary>
public sealed record ResolvedPerformanceResources(
    string ActiveProfileId,
    string ActiveProfileName,
    ResourceValueWithSource<int> EffectiveParallelism,
    ResourceValueWithSource<long> MaxWorkingMemoryBudgetBytes,
    ResourceValueWithSource<long> MaxGpuResourceSizeBytes,
    ResourceValueWithSource<bool> ExpandedDslEnabled,
    ResourceValueWithSource<int> DslMaxExecutionOps,
    ResourceValueWithSource<int> DslMaxNestingDepth,
    ResourceValueWithSource<int> DslMaxArenaElements,
    ResourceValueWithSource<int> DslMaxArrayLength,
    ResourceValueWithSource<int> HeavyIndicatorSoftWarningPeriod,
    ResourceValueWithSource<int> MaxIndicatorPeriod,
    ResourceValueWithSource<int> AsyncOffloadThresholdElements,
    ResourceValueWithSource<bool>? EnableHeavyCalculationProgressAndWarning = null)
{
    public bool IsHeavyCalculationProgressAndWarningEnabled => EnableHeavyCalculationProgressAndWarning?.Value ?? true;
}

/// <summary>
/// Run-level explicit overrides (Tier 1) that take precedence over the active profile (Tier 2).
/// </summary>
public sealed record PerformanceExecutionOverrides(
    int? MaxParallelism = null,
    long? MaxWorkingMemoryBudgetBytes = null,
    long? MaxGpuResourceSizeBytes = null,
    bool? ExpandedDslEnabled = null,
    int? DslMaxExecutionOps = null,
    int? DslMaxNestingDepth = null,
    int? DslMaxArenaElements = null,
    int? DslMaxArrayLength = null,
    int? HeavyIndicatorSoftWarningPeriod = null,
    int? MaxIndicatorPeriod = null,
    int? AsyncOffloadThresholdElements = null,
    bool? EnableHeavyCalculationProgressAndWarning = null);
