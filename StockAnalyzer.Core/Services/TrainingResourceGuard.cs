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
    private const string TensorEnvironmentVariable = "SA_MAX_COMPOSED_TENSOR_SIZE_MB";
    private const string SamplesEnvironmentVariable = "SA_MAX_COMPOSED_BATCH_SAMPLES";

    public static void Validate(TrainingJobConfig config, TrainingResourceOverrides limits)
        => Validate(config, Resolve(limits));

    public static TrainingResourceLimits Resolve(TrainingResourceOverrides limits)
        => Resolve(limits, profileResources: null);

    /// <summary>
    /// Resolves training resource limits using strict 3-tier precedence:
    /// Tier 1 (explicit <see cref="TrainingResourceOverrides"/> / process env vars) &gt;
    /// Tier 2 (<see cref="ResolvedPerformanceResources"/> active profile memory budget) &gt;
    /// Tier 3 (the legacy values of <see cref="TrainingResourceOverrides"/>, which this method never exceeds).
    /// </summary>
    public static TrainingResourceLimits Resolve(
        TrainingResourceOverrides limits,
        ResolvedPerformanceResources? profileResources)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        int maxChannels = EffectiveLimit(limits.MaxChannels, "SA_MAX_COMPOSED_CHANNELS",
            TrainingResourceOverrides.MaximumChannels);

        int profileTensorFallback = TrainingResourceOverrides.LegacyTensorSizeMiB;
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
            profileTensorFallback = (int)Math.Clamp(scaledMiB, TrainingResourceOverrides.Minimum, TrainingResourceOverrides.LegacyTensorSizeMiB);
        }

        // This overload never raises a limit: RL, previews and hosts without a limit source stay at the legacy values even when a
        // setting or the environment names more. Supervised training raises them through TrainingCapPolicy (ResolveForJob).
        int maxMiB = Math.Min(EffectiveLimit(limits.MaxTensorSizeMiB, TensorEnvironmentVariable,
            TrainingResourceOverrides.LegacyTensorSizeMiB, profileTensorFallback), TrainingResourceOverrides.LegacyTensorSizeMiB);
        int maxSamples = Math.Min(EffectiveLimit(limits.MaxSamples, SamplesEnvironmentVariable,
            TrainingResourceOverrides.LegacyCap), TrainingResourceOverrides.LegacyCap);
        var resolved = new TrainingResourceLimits(TrainingResourceLimits.CurrentContractVersion,
            maxChannels, maxMiB, maxSamples, TrainingResourceOverrides.MaximumEvaluationFolds,
            TrainingResourceOverrides.MaximumFeatureLag, TrainingResourceOverrides.MaximumEnsembleMembers,
            checked(TrainingResourceOverrides.MaximumRunDurationMinutes * 60));
        resolved.Validate();
        return resolved;
    }

    /// <summary>
    /// The limits of one supervised training run. Without a snapshot the result is that of <see cref="Resolve(TrainingResourceOverrides, ResolvedPerformanceResources?)"/>;
    /// with one, <see cref="TrainingCapPolicy"/> may raise the sample and tensor limits. The application and the MCP sandbox both call this.
    /// </summary>
    public static TrainingJobLimits ResolveForJob(TrainingJobConfig config, TrainingLimitSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        return PreviewForJob(config, snapshot);
    }

    /// <summary>
    /// The same decision without validating the configuration: the wizard shows the limit of input that is not finished yet. A run always uses
    /// <see cref="ResolveForJob"/>.
    /// </summary>
    public static TrainingJobLimits PreviewForJob(TrainingJobConfig config, TrainingLimitSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(snapshot);
        TrainingResourceLimits today = Resolve(snapshot.Overrides, snapshot.ProfileResources);
        TrainingCapDecision decision = TrainingCapPolicy.Decide(new TrainingCapRequest(
            config.Framework,
            config.WindowSize,
            config.ExpandedFeatureChannelCount(),
            config.FixedZScore,
            TrainingCapPolicy.IsMeasuredShape(config),
            snapshot.Overrides.MaxSamples,
            snapshot.Overrides.MaxTensorSizeMiB,
            ReadEnvironment(SamplesEnvironmentVariable, TrainingResourceOverrides.AbsoluteMaximumSamples),
            ReadEnvironment(TensorEnvironmentVariable, TrainingResourceOverrides.AbsoluteMaximumTensorSizeMiB),
            today.MaxTensorSizeMiB,
            snapshot.BudgetBytes,
            snapshot.HardBudgetBytes));
        TrainingResourceLimits limits = today with { MaxSamples = decision.MaxSamples, MaxTensorSizeMiB = decision.MaxTensorSizeMiB };
        limits.Validate();
        return new TrainingJobLimits(limits, decision);
    }

    private static int? ReadEnvironment(string name, int maximum)
        => int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            && value >= TrainingResourceOverrides.Minimum && value <= maximum ? value : null;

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
