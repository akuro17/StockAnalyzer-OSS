using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Optimization;

namespace StockAnalyzer.Core.Models.Settings;

/// <summary>
/// Computed hardware-derived validation bands for all performance profile parameters.
/// Replaces fixed arbitrary upper caps with type, memory, and SkiaSharp guarantees.
/// </summary>
public sealed record DynamicResourceBoundsSet(
    HardwareCapabilitySnapshot Snapshot,
    SettingBand WorkingMemoryBytesBand,
    SettingBand GpuResourceBytesBand,
    SettingBand ReservedCpuCoresBand,
    SettingBand MaxParallelismBand,
    SettingBand DslMaxArrayLengthBand,
    SettingBand DslMaxArenaElementsBand,
    SettingBand DslMaxExecutionOpsBand,
    SettingBand DslMaxNestingDepthBand,
    SettingBand IndicatorPeriodBand,
    SettingBand HeavySoftWarningPeriodBand,
    SettingBand AsyncOffloadThresholdBand);

/// <summary>
/// Localized validation message identifier and formatting values produced during validation.
/// </summary>
public sealed record PerformanceValidationIssue(
    string LocalizationKey,
    string ParameterName,
    PerformanceValidationSeverity Severity,
    long ActualValue,
    long MinOrStandardMin,
    long MaxOrStandardMax);

/// <summary>
/// Structured validation outcome distinguishing blocking hard errors from advisory soft warnings.
/// </summary>
public sealed record PerformanceValidationResult(
    IReadOnlyList<PerformanceValidationIssue> HardErrors,
    IReadOnlyList<PerformanceValidationIssue> SoftWarnings,
    IReadOnlyList<string> SettingBandWarningMessages)
{
    public bool IsValid => HardErrors.Count == 0;
}

/// <summary>
/// Pure deterministic calculator for dynamic safety bounds, built-in hardware presets,
/// effective concurrency resolution, and non-blocking SettingBand diagnostics.
/// </summary>
public static class DynamicResourceBoundsCalculator
{
    public const long Mebibyte = 1024L * 1024L;
    public const long Gibibyte = 1024L * Mebibyte;

    public const int EffectiveIndicatorStrideBytes = 96;
    public const int AbsoluteMaxIndicatorPeriod = 1_048_576;
    public const int MaxDslNestingDepthHardLimit = 256;
    public const int AbsoluteMaxParallelismHardLimit = 256;
    public const long AutoHighCapabilityMemoryThresholdBytes = 15L * Gibibyte;
    public const long MinWorkingMemoryHardBytes = 64L * Mebibyte;

    public const string HostMemoryShareConfigSectionName = "AiIntegration";
    public const string HostMemoryShareConfigKey = "HostMemoryShareRatio";
    public const double DefaultReadOnlyHostMemoryShareRatio = 0.5;
    public const double MinHostMemoryShareRatio = 0.1;
    public const double MaxHostMemoryShareRatio = 1.0;

    private const long MinMemoryFloorBytes = HardwareCapabilitySnapshot.FallbackMinMemoryBytes;
    private const long MaxWorkingMemory32BitBytes = 1536L * Mebibyte;
    private const long MinGpuHardBytes = 16L * Mebibyte;
    private const long SkiaCeiling64BitBytes = 4L * Gibibyte;
    private const long SkiaCeiling32BitBytes = 512L * Mebibyte;

    /// <summary>
    /// Computes the safe hard ceiling for manual <c>MaxParallelism</c> from logical processor count.
    /// </summary>
    public static int CalculateMaxParallelismHardMax(int processorCount)
    {
        int cores = Math.Max(1, processorCount);
        return Math.Min(AbsoluteMaxParallelismHardLimit, Math.Max(4, cores * 4));
    }

    /// <summary>
    /// Computes type-, memory-, and Skia-derived hard and recommended bands from a hardware snapshot.
    /// </summary>
    public static DynamicResourceBoundsSet CreateBounds(HardwareCapabilitySnapshot? snapshot = null)
    {
        var s = NormalizeSnapshot(snapshot);
        long totalBytes = s.TotalAvailableMemoryBytes;

        // 1. Managed working memory budget band (MiB-aligned for lossless UI display)
        long workingHardMax = s.Is64BitProcess
            ? Math.Max(MinWorkingMemoryHardBytes, AlignToWholeMiB((long)(totalBytes * 0.85)))
            : Math.Clamp(AlignToWholeMiB((long)(totalBytes * 0.70)), MinWorkingMemoryHardBytes, MaxWorkingMemory32BitBytes);
        long workingStdMin = Math.Min(workingHardMax, 128L * Mebibyte);
        long workingStdMax = Math.Clamp(AlignToWholeMiB((long)(totalBytes * 0.50)), workingStdMin, workingHardMax);
        var workingBand = new SettingBand(MinWorkingMemoryHardBytes, workingHardMax, workingStdMin, workingStdMax);

        // 2. SkiaSharp GPU cache budget band (SkiaOptions.MaxGpuResourceSizeBytes accepts long?)
        long gpuHardMax = s.Is64BitProcess
            ? Math.Clamp(AlignToWholeMiB(totalBytes / 2), MinGpuHardBytes, SkiaCeiling64BitBytes)
            : Math.Clamp(AlignToWholeMiB(totalBytes / 4), MinGpuHardBytes, SkiaCeiling32BitBytes);
        long gpuStdMin = Math.Min(gpuHardMax, 64L * Mebibyte);
        long gpuStdMax = Math.Clamp(AlignToWholeMiB(totalBytes / 4), gpuStdMin, Math.Min(gpuHardMax, Gibibyte));
        var gpuBand = new SettingBand(MinGpuHardBytes, gpuHardMax, gpuStdMin, gpuStdMax);

        // 3. Concurrency bands (ReservedCpuCores >= P warns without blocking saving on P <= 2 hosts)
        long reservedHardMax = Math.Max(64, s.ProcessorCount);
        long reservedStdMax = Math.Min(Math.Max(0, s.ProcessorCount - 1), HardwareConcurrencyPolicy.DefaultReservedCores);
        var reservedBand = new SettingBand(0, reservedHardMax, 0, reservedStdMax);
        long parallelismHardMax = CalculateMaxParallelismHardMax(s.ProcessorCount);
        var parallelismBand = new SettingBand(1, parallelismHardMax, 1, Math.Max(1, s.ProcessorCount));

        // 4. DSL array and arena limits derived from Array.MaxLength, working memory, and stack-safe recursion depth
        long decimalElementsHardMax = Math.Clamp(workingHardMax / sizeof(decimal), DslArrayArena.MaxArrayLength, Array.MaxLength);
        long dslArrayStdMin = Math.Min(64L, decimalElementsHardMax);
        var dslArrayBand = new SettingBand(1, decimalElementsHardMax, dslArrayStdMin, Math.Clamp(524_288L, dslArrayStdMin, decimalElementsHardMax));
        long dslArenaStdMin = Math.Min(512L, decimalElementsHardMax);
        var dslArenaBand = new SettingBand(1, decimalElementsHardMax, dslArenaStdMin, Math.Clamp(4_194_304L, dslArenaStdMin, decimalElementsHardMax));
        var dslOpsBand = new SettingBand(1, int.MaxValue, 1_000, 10_000_000L);
        var dslDepthBand = new SettingBand(1, MaxDslNestingDepthHardLimit, 4, MaxDslNestingDepthHardLimit);

        // 5. Indicator period & UI async offload limits using worst-case pooled multi-buffer stride and practical cap
        int periodHardMax = Math.Clamp(
            CalculateIndicatorPeriodHardMax(workingHardMax, EffectiveIndicatorStrideBytes, minPeriod: 2, isQuadraticMemory: false),
            2,
            AbsoluteMaxIndicatorPeriod);
        var indicatorBand = new SettingBand(2, periodHardMax, 2, Math.Clamp(10_000L, 2, periodHardMax));
        var softWarnBand = new SettingBand(2, periodHardMax, Math.Min(50, periodHardMax), Math.Clamp(20_000L, Math.Min(50, periodHardMax), periodHardMax));
        var offloadBand = new SettingBand(1, periodHardMax, Math.Min(64, periodHardMax), Math.Clamp(4_096L, Math.Min(64, periodHardMax), periodHardMax));

        return new DynamicResourceBoundsSet(
            s,
            workingBand,
            gpuBand,
            reservedBand,
            parallelismBand,
            dslArrayBand,
            dslArenaBand,
            dslOpsBand,
            dslDepthBand,
            indicatorBand,
            softWarnBand,
            offloadBand);
    }

    /// <summary>
    /// Computes the memory-safe maximum bar window for a single indicator calculation.
    /// Reserves at most 1/4 of working memory hard cap to avoid single-overlay exhaustion.
    /// </summary>
    public static int CalculateIndicatorPeriodHardMax(
        long workingMemoryHardMaxBytes,
        int elementByteFootprint,
        int minPeriod = 2,
        bool isQuadraticMemory = false)
    {
        long safeBudget = Math.Max(MinWorkingMemoryHardBytes / 4, workingMemoryHardMaxBytes / 4);
        long stride = Math.Max(1, elementByteFootprint);
        long capacity = isQuadraticMemory
            ? (long)Math.Sqrt((double)safeBudget / stride)
            : safeBudget / stride;
        long clamped = Math.Clamp(capacity, Math.Max(1, minPeriod), Array.MaxLength);
        return (int)clamped;
    }

    /// <summary>
    /// Creates the canonical immutable catalog of built-in hardware presets for the given snapshot.
    /// </summary>
    public static FrozenDictionary<string, PerformanceProfile> CreateBuiltInCatalog(HardwareCapabilitySnapshot? snapshot = null)
    {
        var bounds = CreateBounds(snapshot);
        var s = bounds.Snapshot;
        long totalBytes = s.TotalAvailableMemoryBytes;

        int maxEffectiveReserved = Math.Max(0, s.ProcessorCount - 1);

        // Eco preset: conservative battery / low-RAM footprint
        var ecoParams = ClampParameters(new PerformanceProfileParameters
        {
            AutoScaleParallelism = false,
            MaxParallelism = Math.Max(1, s.ProcessorCount / 2),
            ReservedCpuCores = Math.Min(maxEffectiveReserved, Math.Max(1, s.ProcessorCount / 2)),
            MaxWorkingMemoryBudgetBytes = AlignToWholeMiB((long)(totalBytes * 0.25)),
            MaxGpuResourceSizeBytes = 64L * Mebibyte,
            ExpandedDslEnabled = false,
            DslMaxExecutionOps = DslExecutionBudget.DefaultMaxOps,
            DslMaxNestingDepth = DslExecutionBudget.DefaultMaxDepth,
            DslMaxArenaElements = DslArrayArena.DefaultMaxArenaElements,
            DslMaxArrayLength = DslArrayArena.MaxArrayLength,
            HeavyIndicatorSoftWarningPeriod = 500,
            MaxIndicatorPeriod = 2_000,
            AsyncOffloadThresholdElements = 512
        }, bounds);

        // Standard preset: desktop baseline matching legacy 128 MiB GPU default & reserved 2 cores
        var standardParams = ClampParameters(new PerformanceProfileParameters
        {
            AutoScaleParallelism = true,
            MaxParallelism = 0,
            ReservedCpuCores = Math.Min(maxEffectiveReserved, HardwareConcurrencyPolicy.DefaultReservedCores),
            MaxWorkingMemoryBudgetBytes = AlignToWholeMiB((long)(totalBytes * 0.40)),
            MaxGpuResourceSizeBytes = RenderingLimits.DefaultMaxGpuResourceSizeBytes,
            ExpandedDslEnabled = false,
            DslMaxExecutionOps = CalculatorLimits.MaxAllowedExecutionOps / 10,
            DslMaxNestingDepth = CalculatorLimits.MaxAllowedNestingDepth / 2,
            DslMaxArenaElements = DslArrayArena.MaxAllowedArenaElements,
            DslMaxArrayLength = DslArrayArena.MaxArrayLength,
            HeavyIndicatorSoftWarningPeriod = 2_000,
            MaxIndicatorPeriod = 10_000,
            AsyncOffloadThresholdElements = 1_024
        }, bounds);

        // High Performance preset: multi-core workstation with opt-in expanded DSL budgets
        long highPerfArena = Math.Clamp(bounds.WorkingMemoryBytesBand.HardMax / (8L * sizeof(decimal)), 262_144L, 4_194_304L);
        long highPerfArray = Math.Clamp(highPerfArena / 4L, 65_536L, 524_288L);
        var highParams = ClampParameters(new PerformanceProfileParameters
        {
            AutoScaleParallelism = true,
            MaxParallelism = 0,
            ReservedCpuCores = Math.Min(maxEffectiveReserved, 1),
            MaxWorkingMemoryBudgetBytes = AlignToWholeMiB((long)(totalBytes * 0.70)),
            MaxGpuResourceSizeBytes = AlignToWholeMiB(bounds.GpuResourceBytesBand.StandardMax),
            ExpandedDslEnabled = true,
            DslMaxExecutionOps = 10_000_000,
            DslMaxNestingDepth = CalculatorLimits.MaxAllowedNestingDepth,
            DslMaxArenaElements = (int)highPerfArena,
            DslMaxArrayLength = (int)highPerfArray,
            HeavyIndicatorSoftWarningPeriod = 10_000,
            MaxIndicatorPeriod = 100_000,
            AsyncOffloadThresholdElements = 2_048
        }, bounds);

        // Auto-Detected preset: scales dynamically with host capability; deterministic per snapshot
        // Uses 15 GiB threshold to accommodate BIOS/iGPU hardware-reserved RAM on 16 GB machines.
        bool highCapabilityHost = s.ProcessorCount >= 8 && totalBytes >= AutoHighCapabilityMemoryThresholdBytes;
        var autoParams = ClampParameters(new PerformanceProfileParameters
        {
            AutoScaleParallelism = true,
            MaxParallelism = 0,
            ReservedCpuCores = Math.Min(maxEffectiveReserved, s.ProcessorCount >= 8 ? 2 : 1),
            MaxWorkingMemoryBudgetBytes = AlignToWholeMiB(bounds.WorkingMemoryBytesBand.StandardMax),
            MaxGpuResourceSizeBytes = AlignToWholeMiB(bounds.GpuResourceBytesBand.StandardMax),
            ExpandedDslEnabled = highCapabilityHost,
            DslMaxExecutionOps = highCapabilityHost ? 5_000_000 : 100_000,
            DslMaxNestingDepth = highCapabilityHost ? CalculatorLimits.MaxAllowedNestingDepth : 32,
            DslMaxArenaElements = highCapabilityHost ? 2_097_152 : DslArrayArena.MaxAllowedArenaElements,
            DslMaxArrayLength = highCapabilityHost ? 262_144 : DslArrayArena.MaxArrayLength,
            HeavyIndicatorSoftWarningPeriod = highCapabilityHost ? 4_000 : 1_000,
            MaxIndicatorPeriod = highCapabilityHost ? 50_000 : 5_000,
            AsyncOffloadThresholdElements = highCapabilityHost ? 2_048 : 1_024
        }, bounds);

        var profiles = new[]
        {
            new PerformanceProfile
            {
                Id = PerformanceProfile.BuiltInEcoId,
                DisplayName = "Eco",
                Tier = PerformancePresetTier.Eco,
                IsBuiltIn = true,
                BasePresetId = PerformanceProfile.BuiltInEcoId,
                Parameters = ecoParams,
                UpdatedAtUtc = DateTimeOffset.UnixEpoch
            },
            new PerformanceProfile
            {
                Id = PerformanceProfile.BuiltInStandardId,
                DisplayName = "Standard",
                Tier = PerformancePresetTier.Standard,
                IsBuiltIn = true,
                BasePresetId = PerformanceProfile.BuiltInStandardId,
                Parameters = standardParams,
                UpdatedAtUtc = DateTimeOffset.UnixEpoch
            },
            new PerformanceProfile
            {
                Id = PerformanceProfile.BuiltInHighPerformanceId,
                DisplayName = "High Performance",
                Tier = PerformancePresetTier.HighPerformance,
                IsBuiltIn = true,
                BasePresetId = PerformanceProfile.BuiltInHighPerformanceId,
                Parameters = highParams,
                UpdatedAtUtc = DateTimeOffset.UnixEpoch
            },
            new PerformanceProfile
            {
                Id = PerformanceProfile.BuiltInAutoId,
                DisplayName = "Auto-Detected",
                Tier = PerformancePresetTier.AutoDetected,
                IsBuiltIn = true,
                BasePresetId = PerformanceProfile.BuiltInAutoId,
                Parameters = autoParams,
                UpdatedAtUtc = DateTimeOffset.UnixEpoch
            }
        };

        return profiles.ToFrozenDictionary(static p => p.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves effective worker parallelism delegating auto-scaling to <see cref="HardwareConcurrencyPolicy"/>.
    /// </summary>
    public static int ResolveEffectiveParallelism(
        PerformanceProfileParameters parameters,
        HardwareCapabilitySnapshot? snapshot = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var s = NormalizeSnapshot(snapshot);
        int reserved = Math.Clamp(parameters.ReservedCpuCores, 0, Math.Max(0, s.ProcessorCount - 1));

        if (parameters.AutoScaleParallelism)
        {
            int configured = parameters.MaxParallelism > 0 ? parameters.MaxParallelism : s.ProcessorCount;
            return HardwareConcurrencyPolicy.ResolveEffectiveParallelism(
                configured: configured,
                autoScale: true,
                min: 1,
                max: s.ProcessorCount,
                reservedCores: reserved,
                processorCountOverride: s.ProcessorCount);
        }

        int hardMax = CalculateMaxParallelismHardMax(s.ProcessorCount);
        return Math.Clamp(parameters.MaxParallelism <= 0 ? 1 : parameters.MaxParallelism, 1, hardMax);
    }

    /// <summary>
    /// Clamps a parameter set to hard dynamic boundaries without altering relative intent.
    /// </summary>
    public static PerformanceProfileParameters ClampParameters(
        PerformanceProfileParameters parameters,
        DynamicResourceBoundsSet bounds)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(bounds);

        long clampedWorkingMem = Math.Clamp(parameters.MaxWorkingMemoryBudgetBytes, bounds.WorkingMemoryBytesBand.HardMin, bounds.WorkingMemoryBytesBand.HardMax);
        int profilePeriodCap = Math.Clamp(
            CalculateIndicatorPeriodHardMax(clampedWorkingMem, EffectiveIndicatorStrideBytes, minPeriod: 2, isQuadraticMemory: false),
            (int)bounds.IndicatorPeriodBand.HardMin,
            (int)bounds.IndicatorPeriodBand.HardMax);
        int maxPeriod = Math.Clamp(parameters.MaxIndicatorPeriod, (int)bounds.IndicatorPeriodBand.HardMin, profilePeriodCap);

        int clampedArrayLen = (int)Math.Clamp(parameters.DslMaxArrayLength, bounds.DslMaxArrayLengthBand.HardMin, bounds.DslMaxArrayLengthBand.HardMax);
        long profileArenaCap = Math.Min(
            bounds.DslMaxArenaElementsBand.HardMax,
            Math.Max(DslArrayArena.DefaultMaxArenaElements, clampedWorkingMem / (4L * sizeof(decimal))));
        long minArena = parameters.ExpandedDslEnabled
            ? Math.Max(bounds.DslMaxArenaElementsBand.HardMin, clampedArrayLen)
            : bounds.DslMaxArenaElementsBand.HardMin;
        long maxArena = Math.Max(minArena, profileArenaCap);
        int clampedArena = (int)Math.Clamp(parameters.DslMaxArenaElements, minArena, maxArena);
        if (parameters.ExpandedDslEnabled && clampedArrayLen > clampedArena)
        {
            clampedArrayLen = clampedArena;
        }

        return parameters with
        {
            ReservedCpuCores = (int)Math.Clamp(parameters.ReservedCpuCores, bounds.ReservedCpuCoresBand.HardMin, bounds.ReservedCpuCoresBand.HardMax),
            MaxParallelism = parameters.AutoScaleParallelism && parameters.MaxParallelism == 0
                ? 0
                : (int)Math.Clamp(parameters.MaxParallelism, bounds.MaxParallelismBand.HardMin, bounds.MaxParallelismBand.HardMax),
            MaxWorkingMemoryBudgetBytes = clampedWorkingMem,
            MaxGpuResourceSizeBytes = Math.Clamp(parameters.MaxGpuResourceSizeBytes, bounds.GpuResourceBytesBand.HardMin, bounds.GpuResourceBytesBand.HardMax),
            DslMaxExecutionOps = (int)Math.Clamp(parameters.DslMaxExecutionOps, bounds.DslMaxExecutionOpsBand.HardMin, bounds.DslMaxExecutionOpsBand.HardMax),
            DslMaxNestingDepth = (int)Math.Clamp(parameters.DslMaxNestingDepth, bounds.DslMaxNestingDepthBand.HardMin, bounds.DslMaxNestingDepthBand.HardMax),
            DslMaxArenaElements = clampedArena,
            DslMaxArrayLength = clampedArrayLen,
            HeavyIndicatorSoftWarningPeriod = (int)Math.Clamp(parameters.HeavyIndicatorSoftWarningPeriod, bounds.HeavySoftWarningPeriodBand.HardMin, bounds.HeavySoftWarningPeriodBand.HardMax),
            MaxIndicatorPeriod = maxPeriod,
            AsyncOffloadThresholdElements = (int)Math.Clamp(parameters.AsyncOffloadThresholdElements, bounds.AsyncOffloadThresholdBand.HardMin, bounds.AsyncOffloadThresholdBand.HardMax)
        };
    }

    /// <summary>
    /// Validates parameters against hard safety boundaries and emits advisory soft warnings
    /// using <see cref="SettingBandValidation.Check"/> for values outside recommended ranges.
    /// </summary>
    public static PerformanceValidationResult ValidateParameters(
        PerformanceProfileParameters parameters,
        DynamicResourceBoundsSet bounds)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(bounds);

        var hardErrors = new List<PerformanceValidationIssue>();
        var softWarnings = new List<PerformanceValidationIssue>();
        var bandWarnings = new List<string>();

        CheckBand(nameof(parameters.MaxWorkingMemoryBudgetBytes), bounds.WorkingMemoryBytesBand, parameters.MaxWorkingMemoryBudgetBytes, "bytes",
            "exceeding recommended system memory may trigger GC pauses or OS paging", hardErrors, softWarnings, bandWarnings);

        CheckBand(nameof(parameters.MaxGpuResourceSizeBytes), bounds.GpuResourceBytesBand, parameters.MaxGpuResourceSizeBytes, "bytes",
            "Skia GPU cache sizes outside recommended memory proportions may evict textures or pressure shared VRAM", hardErrors, softWarnings, bandWarnings);

        CheckBand(nameof(parameters.ReservedCpuCores), bounds.ReservedCpuCoresBand, parameters.ReservedCpuCores, "cores",
            "reserving too few or at least all logical cores leaves no dedicated UI headroom and clamps effective cores at runtime", hardErrors, softWarnings, bandWarnings);

        if (!parameters.AutoScaleParallelism || parameters.MaxParallelism != 0)
        {
            CheckBand(nameof(parameters.MaxParallelism), bounds.MaxParallelismBand, parameters.MaxParallelism, "workers",
                "oversubscribing logical cores increases context-switching overhead", hardErrors, softWarnings, bandWarnings);
        }

        CheckBand(nameof(parameters.DslMaxArrayLength), bounds.DslMaxArrayLengthBand, parameters.DslMaxArrayLength, "elements",
            "very large DSL arrays reserve additional pooled memory", hardErrors, softWarnings, bandWarnings);

        CheckBand(nameof(parameters.DslMaxArenaElements), bounds.DslMaxArenaElementsBand, parameters.DslMaxArenaElements, "elements",
            "very large DSL arenas increase expression memory footprint", hardErrors, softWarnings, bandWarnings);

        CheckBand(nameof(parameters.DslMaxExecutionOps), bounds.DslMaxExecutionOpsBand, parameters.DslMaxExecutionOps, "ops",
            "high DSL op counts may lengthen per-series script execution", hardErrors, softWarnings, bandWarnings);

        CheckBand(nameof(parameters.DslMaxNestingDepth), bounds.DslMaxNestingDepthBand, parameters.DslMaxNestingDepth, "levels",
            "deep AST nesting slows expression parsing and traversal", hardErrors, softWarnings, bandWarnings);

        CheckBand(nameof(parameters.MaxIndicatorPeriod), bounds.IndicatorPeriodBand, parameters.MaxIndicatorPeriod, "bars",
            "long indicator windows require larger historical bar buffers", hardErrors, softWarnings, bandWarnings);

        CheckBand(nameof(parameters.HeavyIndicatorSoftWarningPeriod), bounds.HeavySoftWarningPeriodBand, parameters.HeavyIndicatorSoftWarningPeriod, "bars",
            "raising heavy indicator soft-warning threshold delays diagnostic alerts on high-cost windows", hardErrors, softWarnings, bandWarnings);

        CheckBand(nameof(parameters.AsyncOffloadThresholdElements), bounds.AsyncOffloadThresholdBand, parameters.AsyncOffloadThresholdElements, "elements",
            "raising synchronous UI offload threshold may degrade chart interaction smoothness", hardErrors, softWarnings, bandWarnings);

        // Profile-coupled cross-validation against configured MaxWorkingMemoryBudgetBytes
        if (parameters.MaxWorkingMemoryBudgetBytes >= bounds.WorkingMemoryBytesBand.HardMin)
        {
            int profilePeriodMax = Math.Clamp(
                CalculateIndicatorPeriodHardMax(parameters.MaxWorkingMemoryBudgetBytes, EffectiveIndicatorStrideBytes, minPeriod: 2, isQuadraticMemory: false),
                2,
                (int)bounds.IndicatorPeriodBand.HardMax);
            if (parameters.MaxIndicatorPeriod > profilePeriodMax
                && !hardErrors.Exists(e => e.ParameterName == nameof(parameters.MaxIndicatorPeriod)))
            {
                hardErrors.Add(new PerformanceValidationIssue(
                    "Settings_Performance_Validation_OutOfHardRange",
                    nameof(parameters.MaxIndicatorPeriod),
                    PerformanceValidationSeverity.HardError,
                    parameters.MaxIndicatorPeriod,
                    bounds.IndicatorPeriodBand.HardMin,
                    profilePeriodMax));
            }

            if (parameters.ExpandedDslEnabled)
            {
                long profileArenaHardMax = Math.Min(
                    bounds.DslMaxArenaElementsBand.HardMax,
                    Math.Max(DslArrayArena.DefaultMaxArenaElements, parameters.MaxWorkingMemoryBudgetBytes / (4L * sizeof(decimal))));

                bool arenaHardFailed = hardErrors.Exists(e => e.ParameterName == nameof(parameters.DslMaxArenaElements));
                if (!arenaHardFailed && parameters.DslMaxArenaElements < parameters.DslMaxArrayLength)
                {
                    hardErrors.Add(new PerformanceValidationIssue(
                        "Settings_Performance_Validation_OutOfHardRange",
                        nameof(parameters.DslMaxArenaElements),
                        PerformanceValidationSeverity.HardError,
                        parameters.DslMaxArenaElements,
                        parameters.DslMaxArrayLength,
                        profileArenaHardMax));
                }
                else if (!arenaHardFailed && parameters.DslMaxArenaElements > profileArenaHardMax)
                {
                    hardErrors.Add(new PerformanceValidationIssue(
                        "Settings_Performance_Validation_OutOfHardRange",
                        nameof(parameters.DslMaxArenaElements),
                        PerformanceValidationSeverity.HardError,
                        parameters.DslMaxArenaElements,
                        bounds.DslMaxArenaElementsBand.HardMin,
                        profileArenaHardMax));
                }
                else if (!arenaHardFailed && parameters.DslMaxArenaElements < 4L * parameters.DslMaxArrayLength)
                {
                    long recommendedArenaMin = Math.Min(profileArenaHardMax, 4L * parameters.DslMaxArrayLength);
                    softWarnings.Add(new PerformanceValidationIssue(
                        "Settings_Performance_Validation_OutsideRecommendedBand",
                        nameof(parameters.DslMaxArenaElements),
                        PerformanceValidationSeverity.SoftWarning,
                        parameters.DslMaxArenaElements,
                        recommendedArenaMin,
                        bounds.DslMaxArenaElementsBand.StandardMax));
                    bandWarnings.Add(
                        $"Performance {nameof(parameters.DslMaxArenaElements)} ({parameters.DslMaxArenaElements} elements) is below 4x {nameof(parameters.DslMaxArrayLength)}; multi-array expressions may exhaust arena capacity.");
                }
            }
        }

        if (parameters.HeavyIndicatorSoftWarningPeriod > parameters.MaxIndicatorPeriod)
        {
            softWarnings.Add(new PerformanceValidationIssue(
                "Settings_Performance_Validation_OutsideRecommendedBand",
                nameof(parameters.HeavyIndicatorSoftWarningPeriod),
                PerformanceValidationSeverity.SoftWarning,
                parameters.HeavyIndicatorSoftWarningPeriod,
                bounds.HeavySoftWarningPeriodBand.StandardMin,
                parameters.MaxIndicatorPeriod));
            bandWarnings.Add(
                $"Performance {nameof(parameters.HeavyIndicatorSoftWarningPeriod)} ({parameters.HeavyIndicatorSoftWarningPeriod} bars) exceeds {nameof(parameters.MaxIndicatorPeriod)} ({parameters.MaxIndicatorPeriod} bars), so soft warnings will not trigger.");
        }

        return new PerformanceValidationResult(hardErrors, softWarnings, bandWarnings);
    }

    private static void CheckBand(
        string paramName,
        SettingBand band,
        long value,
        string unit,
        string consequence,
        List<PerformanceValidationIssue> hardErrors,
        List<PerformanceValidationIssue> softWarnings,
        List<string> bandWarnings)
    {
        if (value < band.HardMin || value > band.HardMax)
        {
            hardErrors.Add(new PerformanceValidationIssue(
                "Settings_Performance_Validation_OutOfHardRange",
                paramName,
                PerformanceValidationSeverity.HardError,
                value,
                band.HardMin,
                band.HardMax));
            return;
        }

        if (value < band.StandardMin || value > band.StandardMax)
        {
            softWarnings.Add(new PerformanceValidationIssue(
                "Settings_Performance_Validation_OutsideRecommendedBand",
                paramName,
                PerformanceValidationSeverity.SoftWarning,
                value,
                band.StandardMin,
                band.StandardMax));
            SettingBandValidation.Check("Performance", paramName, band, value, unit, consequence, bandWarnings);
        }
    }

    public static long AlignToWholeMiB(long bytes)
        => Math.Max(Mebibyte, (bytes / Mebibyte) * Mebibyte);

    private static HardwareCapabilitySnapshot NormalizeSnapshot(HardwareCapabilitySnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return HardwareCapabilitySnapshot.CaptureCurrent();
        }

        long normalizedMemory = snapshot.TotalAvailableMemoryBytes > 0
            ? snapshot.TotalAvailableMemoryBytes
            : MinMemoryFloorBytes;

        return new HardwareCapabilitySnapshot(
            ProcessorCount: Math.Max(1, snapshot.ProcessorCount),
            TotalAvailableMemoryBytes: normalizedMemory,
            Is64BitProcess: snapshot.Is64BitProcess);
    }
}
