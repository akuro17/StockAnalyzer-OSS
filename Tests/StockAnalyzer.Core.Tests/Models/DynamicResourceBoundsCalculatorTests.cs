using System;
using System.Linq;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Optimization;
using Xunit;

namespace StockAnalyzer.Core.Tests.Models;

public sealed class DynamicResourceBoundsCalculatorTests
{
    private const long GiB = DynamicResourceBoundsCalculator.Gibibyte;
    private const long MiB = DynamicResourceBoundsCalculator.Mebibyte;

    [Fact]
    public void CreateBounds_HighSpec64BitHost_ScalesBeyondLegacyFixed512MiBGpuCap()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 16, TotalAvailableMemoryBytes: 64 * GiB, Is64BitProcess: true);

        var bounds = DynamicResourceBoundsCalculator.CreateBounds(snapshot);

        Assert.Equal(16, bounds.Snapshot.ProcessorCount);
        Assert.True(bounds.GpuResourceBytesBand.HardMax > 512L * MiB);
        Assert.Equal(4L * GiB, bounds.GpuResourceBytesBand.HardMax);
        Assert.Equal(1L * GiB, bounds.GpuResourceBytesBand.StandardMax);
        Assert.True(bounds.WorkingMemoryBytesBand.HardMax > 50L * GiB);
        Assert.Equal(64, bounds.MaxParallelismBand.HardMax);
        Assert.True(bounds.DslMaxArrayLengthBand.HardMax > 65_536);
    }

    [Fact]
    public void CreateBounds_32BitProcess_RespectsAddressSpaceSafetyCaps()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 4, TotalAvailableMemoryBytes: 16 * GiB, Is64BitProcess: false);

        var bounds = DynamicResourceBoundsCalculator.CreateBounds(snapshot);

        Assert.Equal(1536L * MiB, bounds.WorkingMemoryBytesBand.HardMax);
        Assert.Equal(512L * MiB, bounds.GpuResourceBytesBand.HardMax);
    }

    [Fact]
    public void CreateBounds_ZeroOrNegativeProbeValues_ClampSafelyWithoutThrowing()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 0, TotalAvailableMemoryBytes: -100, Is64BitProcess: true);

        var bounds = DynamicResourceBoundsCalculator.CreateBounds(snapshot);

        Assert.Equal(1, bounds.Snapshot.ProcessorCount);
        Assert.Equal(256L * MiB, bounds.Snapshot.TotalAvailableMemoryBytes);
        Assert.True(bounds.WorkingMemoryBytesBand.HardMin <= bounds.WorkingMemoryBytesBand.HardMax);
        Assert.True(bounds.GpuResourceBytesBand.HardMin <= bounds.GpuResourceBytesBand.HardMax);
    }

    [Fact]
    public void CreateBuiltInCatalog_ProducesFourImmutablePresets_AndAutoMatchesAcrossCalls()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 12, TotalAvailableMemoryBytes: 32 * GiB, Is64BitProcess: true);

        var catalogA = DynamicResourceBoundsCalculator.CreateBuiltInCatalog(snapshot);
        var catalogB = DynamicResourceBoundsCalculator.CreateBuiltInCatalog(snapshot);

        Assert.Equal(4, catalogA.Count);
        Assert.All(catalogA.Values, p => Assert.True(p.IsBuiltIn));
        Assert.Equal(RenderingLimits.DefaultMaxGpuResourceSizeBytes, catalogA[PerformanceProfile.BuiltInStandardId].Parameters.MaxGpuResourceSizeBytes);
        Assert.Equal(catalogA[PerformanceProfile.BuiltInAutoId].Parameters, catalogB[PerformanceProfile.BuiltInAutoId].Parameters);
        Assert.True(catalogA[PerformanceProfile.BuiltInHighPerformanceId].Parameters.MaxWorkingMemoryBudgetBytes
                    > catalogA[PerformanceProfile.BuiltInEcoId].Parameters.MaxWorkingMemoryBudgetBytes);
    }

    [Fact]
    public void ResolveEffectiveParallelism_MatchesHardwareConcurrencyPolicyWhenAutoScaled()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 10, TotalAvailableMemoryBytes: 16 * GiB, Is64BitProcess: true);
        var parameters = new PerformanceProfileParameters
        {
            AutoScaleParallelism = true,
            MaxParallelism = 0,
            ReservedCpuCores = 2
        };

        int actual = DynamicResourceBoundsCalculator.ResolveEffectiveParallelism(parameters, snapshot);
        int expected = HardwareConcurrencyPolicy.ResolveEffectiveParallelism(
            configured: 10,
            autoScale: true,
            min: 1,
            max: 10,
            reservedCores: 2,
            processorCountOverride: 10);

        Assert.Equal(expected, actual);
        Assert.Equal(8, actual);
    }

    [Fact]
    public void ValidateParameters_SeparatesHardErrorsFromNonBlockingSoftWarnings()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 8, TotalAvailableMemoryBytes: 8 * GiB, Is64BitProcess: true);
        var bounds = DynamicResourceBoundsCalculator.CreateBounds(snapshot);
        var baseline = DynamicResourceBoundsCalculator.CreateBuiltInCatalog(snapshot)[PerformanceProfile.BuiltInStandardId].Parameters;

        // Within HardMax but outside StandardMax => valid with soft warning
        var oversubscribed = baseline with
        {
            AutoScaleParallelism = false,
            MaxParallelism = 32
        };
        var softResult = DynamicResourceBoundsCalculator.ValidateParameters(oversubscribed, bounds);
        Assert.True(softResult.IsValid);
        Assert.NotEmpty(softResult.SoftWarnings);
        Assert.NotEmpty(softResult.SettingBandWarningMessages);

        // Outside HardMax => hard error blocks save
        var invalidGpu = baseline with { MaxGpuResourceSizeBytes = 1024L };
        var hardResult = DynamicResourceBoundsCalculator.ValidateParameters(invalidGpu, bounds);
        Assert.False(hardResult.IsValid);
        Assert.Contains(hardResult.HardErrors, e => e.ParameterName == nameof(PerformanceProfileParameters.MaxGpuResourceSizeBytes));
    }

    [Fact]
    public void CalculateIndicatorPeriodHardMax_RespectsQuadraticVsLinearMemoryFootprint()
    {
        long budget = 4L * GiB;
        int linear = DynamicResourceBoundsCalculator.CalculateIndicatorPeriodHardMax(budget, elementByteFootprint: 16, minPeriod: 2, isQuadraticMemory: false);
        int quadratic = DynamicResourceBoundsCalculator.CalculateIndicatorPeriodHardMax(budget, elementByteFootprint: 16, minPeriod: 2, isQuadraticMemory: true);

        Assert.True(linear > quadratic);
        Assert.True(quadratic > 1000);
    }

    [Fact]
    public void LowMemoryHostPreservesReportedBytesAndAutoThresholdUses15GiB()
    {
        var rawLowMem = new HardwareCapabilitySnapshot(4, 128L * 1024L * 1024L, Is64BitProcess: true);
        var normalizedLow = DynamicResourceBoundsCalculator.CreateBounds(rawLowMem).Snapshot;
        Assert.Equal(128L * 1024L * 1024L, normalizedLow.TotalAvailableMemoryBytes);
        Assert.True(normalizedLow.IsLowMemoryHost);

        var catalog156GiB = DynamicResourceBoundsCalculator.CreateBuiltInCatalog(
            new HardwareCapabilitySnapshot(8, (long)(15.6 * 1024 * 1024 * 1024), Is64BitProcess: true));
        Assert.True(catalog156GiB[PerformanceProfile.BuiltInAutoId].Parameters.ExpandedDslEnabled);
    }

    [Fact]
    public void ReservedCpuCoresGreaterOrEqualProcessorsEmitsSoftWarningOnly()
    {
        var snapshot = new HardwareCapabilitySnapshot(2, 8 * GiB, Is64BitProcess: true);
        var bounds = DynamicResourceBoundsCalculator.CreateBounds(snapshot);
        var catalog = DynamicResourceBoundsCalculator.CreateBuiltInCatalog(snapshot);
        var baseline = catalog[PerformanceProfile.BuiltInStandardId].Parameters;

        var tweaked = baseline with { ReservedCpuCores = 2 };
        var result = DynamicResourceBoundsCalculator.ValidateParameters(tweaked, bounds);

        Assert.True(result.IsValid);
        Assert.Empty(result.HardErrors);
        Assert.Contains(result.SoftWarnings, w => w.ParameterName == nameof(PerformanceProfileParameters.ReservedCpuCores));
    }

    [Fact]
    public void ProfileCoupledValidationRejectsMemoryPeriodMismatchAndEnforcesNestingHardMax()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 16 * GiB, Is64BitProcess: true);
        var bounds = DynamicResourceBoundsCalculator.CreateBounds(snapshot);
        var catalog = DynamicResourceBoundsCalculator.CreateBuiltInCatalog(snapshot);
        var baseline = catalog[PerformanceProfile.BuiltInStandardId].Parameters;

        Assert.Equal(DynamicResourceBoundsCalculator.MaxDslNestingDepthHardLimit, bounds.DslMaxNestingDepthBand.HardMax);

        // MaxIndicatorPeriod exceeding budget / 96 yields HardError
        var tooLargePeriod = baseline with
        {
            MaxWorkingMemoryBudgetBytes = 64L * 1024L * 1024L,
            MaxIndicatorPeriod = 1_000_000
        };
        var periodResult = DynamicResourceBoundsCalculator.ValidateParameters(tooLargePeriod, bounds);
        Assert.False(periodResult.IsValid);
        Assert.Contains(periodResult.HardErrors, e => e.ParameterName == nameof(PerformanceProfileParameters.MaxIndicatorPeriod));

        // DslMaxArrayLength > DslMaxArenaElements yields HardError when ExpandedDslEnabled is true
        var expandedBaseline = catalog[PerformanceProfile.BuiltInHighPerformanceId].Parameters with
        {
            ExpandedDslEnabled = true
        };
        var arrayExceedsArena = expandedBaseline with
        {
            DslMaxArrayLength = expandedBaseline.DslMaxArenaElements + 1
        };
        var arenaResult = DynamicResourceBoundsCalculator.ValidateParameters(arrayExceedsArena, bounds);
        Assert.False(arenaResult.IsValid);
        Assert.Contains(arenaResult.HardErrors, e => e.ParameterName == nameof(PerformanceProfileParameters.DslMaxArenaElements));

        // DslMaxArenaElements < 4 * DslMaxArrayLength yields SoftWarning
        var lowHeadroom = expandedBaseline with
        {
            DslMaxArrayLength = Math.Max(64, expandedBaseline.DslMaxArenaElements / 2)
        };
        var headroomResult = DynamicResourceBoundsCalculator.ValidateParameters(lowHeadroom, bounds);
        Assert.True(headroomResult.IsValid);
        Assert.Contains(headroomResult.SoftWarnings, w => w.ParameterName == nameof(PerformanceProfileParameters.DslMaxArenaElements));

        // Manual parallelism exceeding HardMax is clamped
        var clampedParams = baseline with { AutoScaleParallelism = false, MaxParallelism = 10_000 };
        int effective = DynamicResourceBoundsCalculator.ResolveEffectiveParallelism(clampedParams, snapshot);
        Assert.Equal(bounds.MaxParallelismBand.HardMax, effective);
    }
}
