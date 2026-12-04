using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Models.Training;

namespace StockAnalyzer.Core.Services;

/// <summary>What a decision wants the user to know. The flags are independent of each other.</summary>
[Flags]
public enum TrainingCapNotices
{
    None = 0,
    /// <summary>A requested sample limit was above what the hard memory budget allows.</summary>
    ClampedToHardCap = 1,
    /// <summary>A requested tensor limit was above the hard memory budget.</summary>
    TensorReducedToHardBudget = 2,
    /// <summary>The sample limit was lowered to fit the requested tensor limit (<see cref="SampleFloorAboveTensor"/> when it cannot fit).</summary>
    ReducedForTensor = 4,
    /// <summary>The estimate is above 80 % of the profile budget; the run reserves the whole training ceiling.</summary>
    ExceedsProfileBudget = 8,
    MayRunOutOfMemory = 16,
    /// <summary>A limit raised by hand for a shape that was not measured.</summary>
    UnmeasuredConfiguration = 32,
    /// <summary>Above <see cref="TrainingMemoryModelLimits.MeasuredAutoCapCeiling"/>; the fixed run duration limit can also be reached.</summary>
    BeyondMeasuredRange = 64,
    /// <summary>
    /// The sample limit was lowered to its floor, <see cref="TrainingResourceOverrides.LegacyCap"/>, which the requested tensor limit still cannot
    /// hold, so the run can be refused. Set instead of <see cref="ReducedForTensor"/>.
    /// </summary>
    SampleFloorAboveTensor = 128,
}

/// <summary>Inputs of <see cref="TrainingCapPolicy.Decide"/>; the "today" tensor limit is that of a run that raises nothing.</summary>
public sealed record TrainingCapRequest(
    TrainingFramework Framework,
    long WindowSize,
    long Channels,
    bool FixedZScore,
    bool MeasuredShape,
    int? UserMaxSamples,
    int? UserMaxTensorSizeMiB,
    int? EnvironmentMaxSamples,
    int? EnvironmentMaxTensorSizeMiB,
    int TodayMaxTensorSizeMiB,
    long BudgetBytes,
    long HardBudgetBytes);

/// <summary>The limits of one run and what the two budget coordinators reserve for it.</summary>
/// <param name="LargestUserSampleLimit">
/// The largest sample limit a user value can reach with the other settings as they are: <paramref name="HardCap"/>, or less when a set tensor
/// limit holds the sample limit down.
/// </param>
public sealed record TrainingCapDecision(
    int MaxSamples,
    int MaxTensorSizeMiB,
    bool Extended,
    int AutomaticCap,
    int HardCap,
    int LargestUserSampleLimit,
    long TrainingReservationBytes,
    long SharedReservationBytes,
    TrainingCapNotices Notices);

/// <summary>The figures the settings page shows for the reference shape; it has no job.</summary>
/// <param name="LimitedByMeasuredCeiling">The memory would allow more than <see cref="TrainingMemoryModelLimits.MeasuredAutoCapCeiling"/>.</param>
/// <param name="BudgetBytes">The profile budget the automatic value was computed from.</param>
public sealed record TrainingCapGuide(int AutomaticCap, int HardCap, bool LimitedByMeasuredCeiling, long BudgetBytes);

/// <summary>The limits of one run together with the decision that produced them.</summary>
public sealed record TrainingJobLimits(TrainingResourceLimits Limits, TrainingCapDecision Decision);

/// <summary>
/// The machine-adaptive limits of supervised training: a pure function with integer arithmetic, shared by the application and the MCP sandbox.
/// </summary>
/// <remarks>
/// One rule for the three ceilings: <c>Ceiling</c> (80 % of the profile budget) is what the AUTOMATIC value fits into; <c>HardBudget</c> is what
/// the USER may allow, for samples and tensor. An extended job whose estimate exceeds <c>Ceiling</c> runs, reserves the whole <c>Ceiling</c> on the
/// training coordinator (so no other training job starts beside it) and carries <see cref="TrainingCapNotices.ExceedsProfileBudget"/>. A job that
/// is not extended keeps today's tensor limit and reservation, whatever its estimate.
/// </remarks>
public static class TrainingCapPolicy
{
    private const long RatioScale = 100L;
    /// <summary>The model-size hyperparameters whose catalog default is the largest measured value.</summary>
    private static readonly string[] ModelSizeKeys = { "hidden", "layers", "dense", "batch", "num-leaves" };

    /// <summary>
    /// True when the job has the shape that was measured, so its automatic limit may be raised: at most 5 expanded channels, window at most 60,
    /// no fixed z-score, LightGBM or an LSTM network, no ensemble, no CPCV, and a model no larger than the default without pretraining.
    /// </summary>
    public static bool IsMeasuredShape(TrainingJobConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.ExpandedFeatureChannelCount() <= TrainingMemoryModelLimits.MeasuredChannels
            && config.WindowSize <= TrainingMemoryModelLimits.MeasuredWindowSize
            && !config.FixedZScore
            && (config.Framework == TrainingFramework.LightGBM
                || string.Equals(config.Architecture?.Trim(), TrainingMemoryModelLimits.MeasuredNetworkArchitecture, StringComparison.OrdinalIgnoreCase))
            && config.EnsembleMethod == TrainingEnsembleMethod.None
            && !config.Cpcv
            && config.Pretraining == TrainingPretraining.None
            && HasDefaultOrSmallerModel(config.Framework, config.Architecture, config.Hyperparameters);
    }

    /// <summary>The automatic value and the hard cap of the reference shape (<see cref="TrainingMemoryModelLimits.ReferenceFramework"/>, the largest measured window and channel count).</summary>
    public static TrainingCapGuide ReferenceGuide(long budgetBytes, long hardBudgetBytes)
    {
        TrainingCapDecision decision = Decide(new TrainingCapRequest(
            TrainingMemoryModelLimits.ReferenceFramework, TrainingMemoryModelLimits.MeasuredWindowSize, TrainingMemoryModelLimits.MeasuredChannels,
            FixedZScore: false, MeasuredShape: true, UserMaxSamples: null, UserMaxTensorSizeMiB: null, EnvironmentMaxSamples: null,
            EnvironmentMaxTensorSizeMiB: null, TrainingResourceOverrides.LegacyTensorSizeMiB, budgetBytes, hardBudgetBytes));
        long budget = EffectiveBudget(budgetBytes, hardBudgetBytes);
        (long baseBytes, Int128 perSample) = SampleMemory(TrainingMemoryModelLimits.ReferenceFramework, TrainingMemoryModelLimits.MeasuredWindowSize,
            TrainingMemoryModelLimits.MeasuredChannels, fixedZScore: false);
        bool limited = Fit(ResourceBudgetCoordinator.CeilingFor(budget), baseBytes, perSample) > TrainingMemoryModelLimits.MeasuredAutoCapCeiling;
        return new TrainingCapGuide(decision.AutomaticCap, decision.HardCap, limited, budget);
    }

    public static TrainingCapDecision Decide(TrainingCapRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.WindowSize, nameof(request.WindowSize));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Channels, nameof(request.Channels));
        (long baseBytes, Int128 perSample) = SampleMemory(request.Framework, request.WindowSize, request.Channels, request.FixedZScore);
        long ceiling = ResourceBudgetCoordinator.CeilingFor(EffectiveBudget(request.BudgetBytes, request.HardBudgetBytes));

        int automaticCap = request.MeasuredShape
            ? Clamp(Fit(ceiling, baseBytes, perSample), TrainingResourceOverrides.LegacyCap, TrainingMemoryModelLimits.MeasuredAutoCapCeiling)
            : TrainingResourceOverrides.LegacyCap;
        int hardCap = Clamp(Fit(request.HardBudgetBytes, baseBytes, perSample), TrainingResourceOverrides.LegacyCap,
            TrainingResourceOverrides.AbsoluteMaximumSamples);

        var notices = TrainingCapNotices.None;
        int? asked = request.UserMaxSamples ?? request.EnvironmentMaxSamples;
        int cap = asked is { } value ? Math.Min(value, hardCap) : automaticCap;
        if (asked > hardCap)
        {
            notices |= TrainingCapNotices.ClampedToHardCap;
        }

        bool extended = cap > TrainingResourceOverrides.LegacyCap
            || request.UserMaxTensorSizeMiB > TrainingResourceOverrides.LegacyTensorSizeMiB;
        int tensorMiB = request.TodayMaxTensorSizeMiB;
        // The factor 4 below is the Python tensor-element contract (float32), not the memory use of fixed z-score data.
        Int128 elementsPerSample = SaturatingMultiply(request.WindowSize, request.Channels, TrainingResourceOverrides.Float32Bytes);
        int? setTensor = request.UserMaxTensorSizeMiB ?? request.EnvironmentMaxTensorSizeMiB;
        int setTensorMiB = 0;
        int tensorCap = TrainingResourceOverrides.AbsoluteMaximumSamples;
        if (setTensor is { } asking)
        {
            long hardMiB = Math.Max(TrainingResourceOverrides.Minimum, request.HardBudgetBytes / TrainingResourceOverrides.MiB);
            setTensorMiB = (int)Math.Min(asking, hardMiB);
            tensorCap = Clamp((Int128)setTensorMiB * TrainingResourceOverrides.MiB / elementsPerSample,
                TrainingResourceOverrides.LegacyCap, TrainingResourceOverrides.AbsoluteMaximumSamples);
        }

        // Raising the sample limit never raises a tensor limit that was set, so the set one also bounds what a user value can reach.
        int largestUserLimit = Math.Min(hardCap, tensorCap);
        if (!extended)
        {
            long todayBytes = (long)tensorMiB * TrainingResourceOverrides.MiB;
            return new TrainingCapDecision(cap, tensorMiB, false, automaticCap, hardCap, largestUserLimit, todayBytes, todayBytes, notices);
        }

        if (setTensor is { } set)
        {
            tensorMiB = setTensorMiB;
            if (tensorMiB < set)
            {
                notices |= TrainingCapNotices.TensorReducedToHardBudget;
            }

            if (tensorCap < cap)
            {
                cap = tensorCap;
                // The limit is never lowered below the legacy one, so a smaller tensor does not hold it.
                notices |= SaturatingProduct(cap, elementsPerSample) > (Int128)tensorMiB * TrainingResourceOverrides.MiB
                    ? TrainingCapNotices.SampleFloorAboveTensor
                    : TrainingCapNotices.ReducedForTensor;
            }
        }
        else
        {
            Int128 neededMiB = (SaturatingProduct(cap, elementsPerSample) + TrainingResourceOverrides.MiB - 1) / TrainingResourceOverrides.MiB;
            tensorMiB = Math.Max(tensorMiB, Clamp(neededMiB, TrainingResourceOverrides.Minimum, TrainingResourceOverrides.AbsoluteMaximumTensorSizeMiB));
        }

        long tensorBytes = (long)tensorMiB * TrainingResourceOverrides.MiB;
        Int128 estimate = baseBytes + SaturatingProduct(cap, perSample) / RatioScale;
        if (estimate > ceiling)
        {
            notices |= TrainingCapNotices.ExceedsProfileBudget;
        }

        notices |= ShapeNotices(cap, automaticCap, request.MeasuredShape);
        long trainingReservation = (long)Int128.Min(Int128.Max(tensorBytes, estimate), ceiling);
        long sharedReservation = Math.Min(tensorBytes, (long)TrainingResourceOverrides.LegacyTensorSizeMiB * TrainingResourceOverrides.MiB);
        return new TrainingCapDecision(cap, tensorMiB, true, automaticCap, hardCap, largestUserLimit, trainingReservation, sharedReservation, notices);
    }

    private static TrainingCapNotices ShapeNotices(int cap, int automaticCap, bool measuredShape)
    {
        if (cap <= TrainingResourceOverrides.LegacyCap || (measuredShape && cap <= automaticCap))
        {
            return TrainingCapNotices.None;
        }

        var notices = TrainingCapNotices.MayRunOutOfMemory;
        if (!measuredShape)
        {
            notices |= TrainingCapNotices.UnmeasuredConfiguration;
        }

        if (cap > TrainingMemoryModelLimits.MeasuredAutoCapCeiling)
        {
            notices |= TrainingCapNotices.BeyondMeasuredRange;
        }

        return notices;
    }

    private static bool HasDefaultOrSmallerModel(TrainingFramework framework, string? architecture, IReadOnlyDictionary<string, string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return true;
        }

        // Only the keys this trainer takes are looked at, so a value that belongs to another framework cannot change the decision.
        foreach (TrainingHyperparameterDefinition definition in TrainingHyperparameterCatalog.For(framework, architecture?.Trim().ToLowerInvariant())
            .Where(d => ModelSizeKeys.Contains(d.Key, StringComparer.Ordinal)))
        {
            long largest = long.Parse(definition.DefaultValue, CultureInfo.InvariantCulture);
            foreach ((string key, string text) in values)
            {
                if (string.Equals(TrainingHyperparameterCatalog.Normalize(key), definition.Key, StringComparison.OrdinalIgnoreCase)
                    && !(long.TryParse(text?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long given) && given <= largest))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static long EffectiveBudget(long budgetBytes, long hardBudgetBytes)
        => Math.Min(Math.Max(0L, budgetBytes), Math.Max(0L, hardBudgetBytes));

    /// <summary>The memory model of one shape: the base bytes and, times <see cref="RatioScale"/>, the bytes one sample adds.</summary>
    private static (long BaseBytes, Int128 PerSample) SampleMemory(TrainingFramework framework, long windowSize, long channels, bool fixedZScore)
    {
        (long baseBytes, long ratioPercent) = TrainingMemoryModelLimits.For(framework);
        int elementBytes = fixedZScore ? TrainingMemoryModelLimits.FixedZScoreElementBytes : TrainingMemoryModelLimits.ElementBytes;
        return (baseBytes, SaturatingMultiply(ratioPercent, windowSize, channels, elementBytes));
    }

    private static Int128 Fit(long budgetBytes, long baseBytes, Int128 perSample)
        => budgetBytes <= baseBytes ? 0 : (Int128)(budgetBytes - baseBytes) * RatioScale / perSample;

    // Extreme inputs (a window or a channel count at int.MaxValue) give the floor or the ceiling, never a wrap or an exception.
    private static Int128 SaturatingMultiply(params long[] factors)
    {
        Int128 product = 1;
        foreach (long factor in factors)
        {
            product = SaturatingProduct(product, factor);
        }

        return product;
    }

    private static Int128 SaturatingProduct(Int128 left, Int128 right)
    {
        Int128 limit = Int128.MaxValue / (RatioScale * 2);
        return left != 0 && right > limit / left ? limit : left * right;
    }

    private static int Clamp(Int128 value, int minimum, int maximum) => (int)Int128.Clamp(value, minimum, maximum);
}
