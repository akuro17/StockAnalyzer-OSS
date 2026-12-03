#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class ThreeTierResourcePrecedenceTests : IDisposable
{
    private readonly string _tempDir;

    public ThreeTierResourcePrecedenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "sa_mp6_3tier_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private PerformanceProfileService CreateProfileService(HardwareCapabilitySnapshot snapshot, string suffix = "")
    {
        return new PerformanceProfileService(
            configFilePath: Path.Combine(_tempDir, $"profiles{suffix}.json"),
            snapshot: snapshot);
    }

    [Fact]
    public async Task TrainingResourceGuard_EnforcesThreeTierPrecedence()
    {
        // Eco preset on 8 GiB machine -> 2 GiB working mem -> 2048 / 16 = 128 MiB tensor fallback (Tier 2).
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 8, TotalAvailableMemoryBytes: 8L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot);
        await profileService.SelectProfileAsync(PerformanceProfile.BuiltInEcoId);
        var ecoResources = profileService.ResolveEffectiveResources();

        string? priorEnv = Environment.GetEnvironmentVariable("SA_MAX_COMPOSED_TENSOR_SIZE_MB");
        try
        {
            Environment.SetEnvironmentVariable("SA_MAX_COMPOSED_TENSOR_SIZE_MB", null);

            // Tier 2 lowers cap to 128 MiB when Tier 1 override & env var are absent.
            var fromProfile = TrainingResourceGuard.Resolve(new TrainingResourceOverrides(), ecoResources);
            Assert.Equal(128, fromProfile.MaxTensorSizeMiB);

            // Tier 1 process env var overrides Tier 2 (128 MiB).
            Environment.SetEnvironmentVariable("SA_MAX_COMPOSED_TENSOR_SIZE_MB", "192");
            var fromEnv = TrainingResourceGuard.Resolve(new TrainingResourceOverrides(), ecoResources);
            Assert.Equal(192, fromEnv.MaxTensorSizeMiB);

            // Tier 1 explicit TrainingResourceOverrides overrides both env var and Tier 2.
            var fromExplicit = TrainingResourceGuard.Resolve(new TrainingResourceOverrides(MaxTensorSizeMiB: 64), ecoResources);
            Assert.Equal(64, fromExplicit.MaxTensorSizeMiB);

            // Tier 3 static fallback when profileResources == null & env unset.
            Environment.SetEnvironmentVariable("SA_MAX_COMPOSED_TENSOR_SIZE_MB", null);
            var legacyFallback = TrainingResourceGuard.Resolve(new TrainingResourceOverrides(), profileResources: null);
            Assert.Equal(TrainingResourceOverrides.MaximumTensorSizeMiB, legacyFallback.MaxTensorSizeMiB);

            // Standard on 8 GiB preserves legacy 256 MiB (TensorShareDivisor = 8 -> no regression).
            await profileService.SelectProfileAsync(PerformanceProfile.BuiltInStandardId);
            var std8GiB = TrainingResourceGuard.Resolve(new TrainingResourceOverrides(), profileService.ResolveEffectiveResources());
            Assert.Equal(256, std8GiB.MaxTensorSizeMiB);

            // Eco on 32 GiB still caps TensorSizeMiB at 128 MiB (no 256 MiB saturation).
            var highMemService = CreateProfileService(
                new HardwareCapabilitySnapshot(ProcessorCount: 16, TotalAvailableMemoryBytes: 32L * 1024 * 1024 * 1024, Is64BitProcess: true),
                "_eco32");
            await highMemService.SelectProfileAsync(PerformanceProfile.BuiltInEcoId);
            var eco32GiB = TrainingResourceGuard.Resolve(new TrainingResourceOverrides(), highMemService.ResolveEffectiveResources());
            Assert.Equal(128, eco32GiB.MaxTensorSizeMiB);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SA_MAX_COMPOSED_TENSOR_SIZE_MB", priorEnv);
        }
    }

    [Fact]
    public async Task PythonChildEnvironment_RespectsTier1OverTier2OverTier3ThreadCaps()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 32, TotalAvailableMemoryBytes: 32L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot, "_py");
        await profileService.CreateCustomProfileAsync(
            "Manual 24 Workers",
            PerformanceProfile.BuiltInHighPerformanceId,
            profileService.ActiveProfile.Parameters with
            {
                AutoScaleParallelism = false,
                MaxParallelism = 24
            },
            setActive: true);

        var resources = profileService.ResolveEffectiveResources();

        // Training worker scales past static MaxTrainingThreads (8) via Tier 2: BLAS <= min(P, 32), Polars <= min(P, 16).
        var trainStartInfo = new ProcessStartInfo();
        PythonChildEnvironment.ApplyTrainingWorkerThreadCaps(trainStartInfo, processorCountOverride: 32, profileResources: resources);
        Assert.Equal("24", trainStartInfo.Environment[PythonChildEnvironment.OmpNumThreadsVariable]);
        Assert.Equal("12", trainStartInfo.Environment[PythonChildEnvironment.PolarsMaxThreadsVariable]);

        // Tier 1 pre-set env var wins over Tier 2.
        var overriddenTrain = new ProcessStartInfo();
        overriddenTrain.Environment[PythonChildEnvironment.OmpNumThreadsVariable] = "3";
        PythonChildEnvironment.ApplyTrainingWorkerThreadCaps(overriddenTrain, processorCountOverride: 32, profileResources: resources);
        Assert.Equal("3", overriddenTrain.Environment[PythonChildEnvironment.OmpNumThreadsVariable]);
        Assert.Equal("12", overriddenTrain.Environment[PythonChildEnvironment.PolarsMaxThreadsVariable]);

        // High-core ceiling clamps BLAS at 32 and Polars at 16.
        var highCoreResources = resources with
        {
            EffectiveParallelism = new ResourceValueWithSource<int>(64, EffectiveResourceSource.PerformanceProfile)
        };
        var cappedTrain = new ProcessStartInfo();
        PythonChildEnvironment.ApplyTrainingWorkerThreadCaps(cappedTrain, processorCountOverride: 64, profileResources: highCoreResources);
        Assert.Equal("32", cappedTrain.Environment[PythonChildEnvironment.OmpNumThreadsVariable]);
        Assert.Equal("16", cappedTrain.Environment[PythonChildEnvironment.PolarsMaxThreadsVariable]);

        // Interactive worker keeps BLAS/OpenMP single-threaded while scaling Polars threads.
        var interactiveStartInfo = new ProcessStartInfo();
        PythonChildEnvironment.ApplyInteractiveWorkerThreadCaps(interactiveStartInfo, processorCountOverride: 32, profileResources: resources);
        Assert.Equal("1", interactiveStartInfo.Environment[PythonChildEnvironment.OmpNumThreadsVariable]);
        Assert.Equal("1", interactiveStartInfo.Environment[PythonChildEnvironment.OpenBlasNumThreadsVariable]);
        Assert.Equal("1", interactiveStartInfo.Environment[PythonChildEnvironment.MklNumThreadsVariable]);
        Assert.Equal("12", interactiveStartInfo.Environment[PythonChildEnvironment.PolarsMaxThreadsVariable]);

        // Tier 3 fallback preserves MaxTrainingThreads (8) and MaxInteractivePolarsThreads (4).
        var legacyTrain = new ProcessStartInfo();
        PythonChildEnvironment.ApplyTrainingWorkerThreadCaps(legacyTrain, processorCountOverride: 32, profileResources: null);
        Assert.Equal("8", legacyTrain.Environment[PythonChildEnvironment.OmpNumThreadsVariable]);
    }

    [Fact]
    public async Task AnalysisPipelineService_UsesProfileAwareIndicatorsAboveStaticLimit()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 8, TotalAvailableMemoryBytes: 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot, "_pipe");
        await profileService.SelectProfileAsync(PerformanceProfile.BuiltInHighPerformanceId);

        var pipeline = new AnalysisPipelineService(performanceProfileService: profileService);

        var candles = new List<CoreCandleData>(1_200);
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 1_200; i++)
        {
            decimal close = Math.Round((decimal)(100.0 + 0.05 * i + 3.0 * Math.Sin(i * 0.1)), 4);
            candles.Add(new CoreCandleData(start.AddDays(i), close - 0.1m, close + 0.5m, close - 0.5m, close, 10_000L));
        }

        var fftSetting = new CoreIndicatorSettings
        {
            Id = "fft-768",
            TypeEnum = IndicatorType.FFTCycle,
            DisplayName = "FFT 768",
            ParameterObject = new CoreFFTCycleParameter { WindowSize = 768 }
        };

        var theilSenSetting = new CoreIndicatorSettings
        {
            Id = "theilsen-120",
            TypeEnum = IndicatorType.TheilSenRegression,
            DisplayName = "TheilSen 120",
            ParameterObject = new CoreTheilSenRegressionParameter { Period = 120 }
        };

        var syncResults = pipeline.CalculateIndicators(candles, new[] { fftSetting, theilSenSetting });
        Assert.True(syncResults["fft-768"].IsSuccessful, syncResults["fft-768"].ErrorMessage);
        Assert.True(syncResults["theilsen-120"].IsSuccessful, syncResults["theilsen-120"].ErrorMessage);
        Assert.Equal(candles.Count, syncResults["fft-768"].MainValues.Count);
        Assert.NotNull(syncResults["fft-768"].MainValues[^1]);
        Assert.NotNull(syncResults["theilsen-120"].MainValues[^1]);

        var asyncResults = await pipeline.CalculateIndicatorsAsync(candles, new[] { fftSetting, theilSenSetting });
        Assert.True(asyncResults["fft-768"].IsSuccessful, asyncResults["fft-768"].ErrorMessage);
        Assert.True(asyncResults["theilsen-120"].IsSuccessful, asyncResults["theilsen-120"].ErrorMessage);
        Assert.Equal(syncResults["fft-768"].MainValues[^1], asyncResults["fft-768"].MainValues[^1]);
        Assert.Equal(syncResults["theilsen-120"].MainValues[^1], asyncResults["theilsen-120"].MainValues[^1]);
    }

    [Fact]
    public async Task FixedSeedDeterminismAndRlContractHashes_UnaffectedByProfileParallelism()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 16, TotalAvailableMemoryBytes: 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot, "_rl");

        string contractBefore = RlPortfolioContract.ContractHash;
        string rlBefore = RlContract.ContractHash;

        await profileService.SelectProfileAsync(PerformanceProfile.BuiltInEcoId);
        var ecoRng = new DeterministicRng(seed: 123456789UL);
        ulong ecoFirst = ecoRng.NextUInt64();
        ulong ecoSecond = ecoRng.NextUInt64();

        await profileService.SelectProfileAsync(PerformanceProfile.BuiltInHighPerformanceId);
        var hpRng = new DeterministicRng(seed: 123456789UL);
        ulong hpFirst = hpRng.NextUInt64();
        ulong hpSecond = hpRng.NextUInt64();

        Assert.Equal(ecoFirst, hpFirst);
        Assert.Equal(ecoSecond, hpSecond);
        Assert.Equal(contractBefore, RlPortfolioContract.ContractHash);
        Assert.Equal(rlBefore, RlContract.ContractHash);
        Assert.Equal(1, RlContract.CpuThreads);
    }

    [Fact]
    public async Task AnalysisPipelineService_AlignedMultiTimeframe_ExecutesProfileAwareIndicator()
    {
        var snapshot = new HardwareCapabilitySnapshot(ProcessorCount: 8, TotalAvailableMemoryBytes: 16L * 1024 * 1024 * 1024, Is64BitProcess: true);
        var profileService = CreateProfileService(snapshot, "_aligned_mtf");
        await profileService.SelectProfileAsync(PerformanceProfile.BuiltInHighPerformanceId);

        var pipeline = new AnalysisPipelineService(performanceProfileService: profileService);

        var candles = new List<CoreCandleData>(1_200);
        var start = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 1_200; i++)
        {
            decimal close = Math.Round(100m + 0.08m * i, 4);
            candles.Add(new CoreCandleData(start.AddDays(i), close - 0.1m, close + 0.5m, close - 0.5m, close, 10_000L));
        }

        var weeklyTheilSen = new CoreIndicatorSettings
        {
            Id = "theilsen-weekly-80",
            TypeEnum = IndicatorType.TheilSenRegression,
            DisplayName = "TheilSen Weekly 80",
            Timeframe = IndicatorTimeframe.Weekly,
            ParameterObject = new CoreTheilSenRegressionParameter { Period = 80 }
        };

        var syncResults = pipeline.CalculateIndicators(candles, new[] { weeklyTheilSen });
        Assert.True(syncResults["theilsen-weekly-80"].IsSuccessful, syncResults["theilsen-weekly-80"].ErrorMessage);
        Assert.Equal(candles.Count, syncResults["theilsen-weekly-80"].MainValues.Count);
        Assert.NotNull(syncResults["theilsen-weekly-80"].MainValues[^1]);

        var asyncResults = await pipeline.CalculateIndicatorsAsync(candles, new[] { weeklyTheilSen }, secondaryCandlesBySymbol: null, timeFrame: TimeFrame.D1);
        Assert.True(asyncResults["theilsen-weekly-80"].IsSuccessful, asyncResults["theilsen-weekly-80"].ErrorMessage);
        Assert.Equal(syncResults["theilsen-weekly-80"].MainValues[^1], asyncResults["theilsen-weekly-80"].MainValues[^1]);
    }
}
