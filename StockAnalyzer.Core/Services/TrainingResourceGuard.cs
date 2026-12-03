using System;
using System.Diagnostics;
using System.Globalization;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;

namespace StockAnalyzer.Core.Services;

/// <summary>Validates and applies one immutable per-run snapshot at the training boundary.</summary>
public static class TrainingResourceGuard
{
    private const long TensorShareDivisor = 8L;
    private const long EcoMaxTensorSizeMiB = 128L;
    private const long LowMemoryBudgetThresholdMiB = 2048L;

    public static void Validate(TrainingJobConfig config, TrainingResourceOverrides limits)
        => Validate(config, Resolve(limits));

    public static TrainingResourceLimits Resolve(TrainingResourceOverrides limits)
        => Resolve(limits, profileResources: null);

    /// <summary>
    /// Resolves training resource limits using strict 3-tier precedence:
    /// Tier 1 (explicit <see cref="TrainingResourceOverrides"/> / process env vars) &gt;
    /// Tier 2 (<see cref="ResolvedPerformanceResources"/> active profile memory budget) &gt;
    /// Tier 3 (static <see cref="TrainingResourceOverrides"/> maximums).
    /// </summary>
    public static TrainingResourceLimits Resolve(
        TrainingResourceOverrides limits,
        ResolvedPerformanceResources? profileResources)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        int maxChannels = EffectiveLimit(limits.MaxChannels, "SA_MAX_COMPOSED_CHANNELS",
            TrainingResourceOverrides.MaximumChannels);

        int profileTensorFallback = TrainingResourceOverrides.MaximumTensorSizeMiB;
        if (profileResources is not null &&
            profileResources.MaxWorkingMemoryBudgetBytes.Source != EffectiveResourceSource.LegacyFallback)
        {
            long budgetMiB = profileResources.MaxWorkingMemoryBudgetBytes.Value / TrainingResourceOverrides.MiB;
            long scaledMiB = Math.Max(TrainingResourceOverrides.Minimum, budgetMiB / TensorShareDivisor);
            if (string.Equals(profileResources.ActiveProfileId, PerformanceProfile.BuiltInEcoId, StringComparison.OrdinalIgnoreCase)
                || budgetMiB < LowMemoryBudgetThresholdMiB)
            {
                scaledMiB = Math.Min(scaledMiB, EcoMaxTensorSizeMiB);
            }
            profileTensorFallback = (int)Math.Clamp(scaledMiB, TrainingResourceOverrides.Minimum, TrainingResourceOverrides.MaximumTensorSizeMiB);
        }

        int maxMiB = EffectiveLimit(limits.MaxTensorSizeMiB, "SA_MAX_COMPOSED_TENSOR_SIZE_MB",
            TrainingResourceOverrides.MaximumTensorSizeMiB, profileTensorFallback);
        int maxSamples = EffectiveLimit(limits.MaxSamples, "SA_MAX_COMPOSED_BATCH_SAMPLES",
            TrainingResourceOverrides.MaximumSamples);
        var resolved = new TrainingResourceLimits(TrainingResourceLimits.CurrentContractVersion,
            maxChannels, maxMiB, maxSamples, TrainingResourceOverrides.MaximumEvaluationFolds,
            TrainingResourceOverrides.MaximumFeatureLag, TrainingResourceOverrides.MaximumEnsembleMembers,
            checked(TrainingResourceOverrides.MaximumRunDurationMinutes * 60));
        resolved.Validate();
        return resolved;
    }

    public static void Validate(TrainingJobConfig config, TrainingResourceLimits limits)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        config.Validate();
        if (!config.FixedZScore && config.FeatureMode != PredictionFeatureMode.ComposedFeatures) return;

        long channels = config.ExpandedFeatureChannelCount();
        if (channels > limits.MaxChannels)
            throw new InvalidOperationException($"Training resource limit: expanded channels exceed {limits.MaxChannels}.");
        long bytes = checked((long)TrainingResourceOverrides.Float32Bytes * config.WindowSize * channels);
        long maximum = checked((long)limits.MaxTensorSizeMiB * TrainingResourceOverrides.MiB);
        if (bytes > maximum)
            throw new InvalidOperationException($"Training tensor has {bytes} bytes, exceeding the {limits.MaxTensorSizeMiB} MiB limit.");
    }

    public static void ApplyToChild(ProcessStartInfo startInfo, TrainingResourceOverrides limits)
        => ApplyToChild(startInfo, Resolve(limits));

    public static void ApplyToChild(ProcessStartInfo startInfo, TrainingResourceLimits limits)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        startInfo.Environment["SA_MAX_COMPOSED_CHANNELS"] = limits.MaxChannels.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["SA_MAX_COMPOSED_TENSOR_SIZE_MB"] = limits.MaxTensorSizeMiB.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["SA_MAX_COMPOSED_BATCH_SAMPLES"] = limits.MaxSamples.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["SA_MAX_EVALUATION_FOLDS"] = limits.MaxEvaluationFolds.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["SA_MAX_FEATURE_LAG"] = limits.MaxFeatureLag.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["SA_MAX_ENSEMBLE_MEMBERS"] = limits.MaxEnsembleMembers.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["SA_MAX_RUN_DURATION_SECONDS"] = limits.MaxRunDurationSeconds.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["SA_TRAINING_RESOURCE_CONTRACT_VERSION"] = limits.ContractVersion.ToString(CultureInfo.InvariantCulture);
    }

    private static int EffectiveLimit(int? configured, string environmentName, int maximum, int? tier2Fallback = null)
    {
        if (configured is { } value) return value;
        var raw = Environment.GetEnvironmentVariable(environmentName);
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var inherited)
            && inherited is >= TrainingResourceOverrides.Minimum && inherited <= maximum)
        {
            return inherited;
        }

        return tier2Fallback ?? maximum;
    }
}
