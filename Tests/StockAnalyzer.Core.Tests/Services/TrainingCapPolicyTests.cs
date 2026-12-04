using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>The machine-adaptive limits of supervised training, with injected memory sizes (no hardware of the test machine is read).</summary>
public sealed class TrainingCapPolicyTests
{
    private const long GiB = 1024L * 1024L * 1024L;
    private const long MiB = 1024L * 1024L;

    private static long Aligned(double bytes) => (long)bytes / MiB * MiB;

    /// <summary>The Standard (or Eco) profile of a machine with <paramref name="gib"/> GiB: budget share of the memory, hard budget 85 %.</summary>
    private static TrainingLimitSnapshot Machine(int gib, double share = 0.40, TrainingResourceOverrides? overrides = null)
        => new(overrides ?? new TrainingResourceOverrides(), null, null, Aligned(gib * GiB * share), Aligned(gib * GiB * 0.85));

    private static TrainingJobConfig Job(
        TrainingFramework framework = TrainingFramework.PyTorch, string? architecture = null, int window = 60, int channels = 5,
        Dictionary<string, string>? hyperparameters = null)
    {
        var config = new TrainingJobConfig
        {
            Symbols = new[] { "SYM" },
            Framework = framework,
            Architecture = architecture ?? TrainingArchitectureCatalog.DefaultFor(framework),
            WindowSize = window,
            Horizon = 5,
            Hyperparameters = hyperparameters ?? new Dictionary<string, string>(),
        };
        return channels == 5
            ? config
            : config with
            {
                FeatureMode = PredictionFeatureMode.ComposedFeatures,
                FeatureSpec = new FeatureSpec
                {
                    Channels = Enumerable.Range(0, channels)
                        .Select(_ => new FeatureChannel { Kind = FeatureChannelKind.Price, Price = PriceType.Close })
                        .ToArray(),
                },
            };
    }

    private static TrainingJobLimits Resolve(TrainingJobConfig config, TrainingLimitSnapshot machine)
        => TrainingResourceGuard.ResolveForJob(config, machine);

    [Fact]
    public void TheMeasuredShape_GetsTheAutomaticCeilingOn32GiB_ForEveryFramework()
    {
        foreach (TrainingFramework framework in new[] { TrainingFramework.PyTorch, TrainingFramework.TensorFlow, TrainingFramework.LightGBM })
        {
            TrainingJobLimits limits = Resolve(Job(framework), Machine(32));

            Assert.Equal(TrainingMemoryModelLimits.MeasuredAutoCapCeiling, limits.Limits.MaxSamples);
            Assert.True(limits.Decision.Extended);
            Assert.Equal(TrainingCapNotices.None, limits.Decision.Notices);
        }
    }

    [Fact]
    public void TheReferenceShape_IsBelowTheAutomaticCeilingOnlyOnASmallBudget()
    {
        Assert.Equal(40_000, Resolve(Job(), Machine(8)).Limits.MaxSamples);
        Assert.Equal(19_450, Resolve(Job(), Machine(8, share: 0.25)).Limits.MaxSamples);
    }

    [Fact]
    public void TheReferenceGuideOfTheSettingsPage_SaysWhetherTheMeasuredCeilingLimitsIt()
    {
        TrainingLimitSnapshot large = Machine(32);
        TrainingCapGuide limited = TrainingCapPolicy.ReferenceGuide(large.BudgetBytes, large.HardBudgetBytes);
        TrainingLimitSnapshot small = Machine(8, share: 0.25);
        TrainingCapGuide open = TrainingCapPolicy.ReferenceGuide(small.BudgetBytes, small.HardBudgetBytes);

        Assert.Equal((TrainingMemoryModelLimits.MeasuredAutoCapCeiling, 867_499, true), (limited.AutomaticCap, limited.HardCap, limited.LimitedByMeasuredCeiling));
        Assert.Equal((19_450, false), (open.AutomaticCap, open.LimitedByMeasuredCeiling));
        Assert.Equal(small.BudgetBytes, open.BudgetBytes);
    }

    [Fact]
    public void ThePreviewDecidesAsARunDoes_ButAcceptsInputThatIsNotFinished()
    {
        TrainingLimitSnapshot machine = Machine(32);
        TrainingJobConfig unfinished = Job() with { Symbols = Array.Empty<string>() };

        Assert.Throws<InvalidOperationException>(() => TrainingResourceGuard.ResolveForJob(unfinished, machine));
        Assert.Equal(Resolve(Job(), machine), TrainingResourceGuard.PreviewForJob(unfinished, machine));
    }

    public static IEnumerable<object[]> UnmeasuredShapes()
    {
        yield return new object[] { "64 channels", Job(channels: 64) };
        yield return new object[] { "window 61", Job(window: 61) };
        yield return new object[] { "fixed z-score", Job() with { FixedZScore = true } };
        yield return new object[] { "attention", Job(architecture: "attention") };
        yield return new object[] { "cnn", Job(architecture: "cnn") };
        yield return new object[] { "gru", Job(TrainingFramework.TensorFlow, "gru") };
        yield return new object[] { "ensemble", Job() with { EnsembleMethod = TrainingEnsembleMethod.Bagging } };
        yield return new object[] { "cpcv", Job() with { Cpcv = true } };
        yield return new object[] { "pytorch hidden", Job(hyperparameters: new() { ["hidden"] = "128" }) };
        yield return new object[] { "pytorch layers", Job(hyperparameters: new() { ["layers"] = "3" }) };
        yield return new object[] { "pytorch batch", Job(hyperparameters: new() { ["batch"] = "512" }) };
        yield return new object[] { "pytorch hidden spelled as a flag", Job(hyperparameters: new() { ["--HIDDEN"] = "128" }) };
        yield return new object[] { "pytorch hidden unreadable", Job(hyperparameters: new() { ["hidden"] = "many" }) };
        yield return new object[] { "pretraining", Job() with { Pretraining = TrainingPretraining.MaskedReconstruction } };
        yield return new object[] { "tensorflow hidden", Job(TrainingFramework.TensorFlow, hyperparameters: new() { ["hidden"] = "128" }) };
        yield return new object[] { "tensorflow dense", Job(TrainingFramework.TensorFlow, hyperparameters: new() { ["dense"] = "64" }) };
        yield return new object[] { "tensorflow batch", Job(TrainingFramework.TensorFlow, hyperparameters: new() { ["batch"] = "512" }) };
        yield return new object[] { "lightgbm leaves", Job(TrainingFramework.LightGBM, hyperparameters: new() { ["num-leaves"] = "63" }) };
        yield return new object[] { "lightgbm leaves underscore", Job(TrainingFramework.LightGBM, hyperparameters: new() { ["num_leaves"] = "63" }) };
    }

    [Theory]
    [MemberData(nameof(UnmeasuredShapes))]
    public void AShapeThatWasNotMeasured_StaysAtTheLegacyCap(string reason, TrainingJobConfig config)
    {
        Assert.False(TrainingCapPolicy.IsMeasuredShape(config), reason);
        TrainingLimitSnapshot machine = Machine(32);
        TrainingCapDecision automatic = TrainingCapPolicy.Decide(Request(config, machine));

        Assert.Equal(TrainingResourceOverrides.LegacyCap, automatic.MaxSamples);
        Assert.Equal(TrainingResourceOverrides.LegacyCap, automatic.AutomaticCap);
        Assert.Equal(TrainingCapNotices.None, automatic.Notices);

        // By hand the same shape may go up to the hard cap, and says that it was not measured.
        TrainingCapDecision raised = TrainingCapPolicy.Decide(Request(config, machine) with { UserMaxSamples = automatic.HardCap });
        Assert.Equal(automatic.HardCap, raised.MaxSamples);
        Assert.True(raised.Notices.HasFlag(TrainingCapNotices.UnmeasuredConfiguration), reason);
        Assert.True(raised.Notices.HasFlag(TrainingCapNotices.MayRunOutOfMemory), reason);
    }

    // The decision without the config rules, so that a shape a framework would refuse can still be checked against the policy alone.
    private static TrainingCapRequest Request(TrainingJobConfig config, TrainingLimitSnapshot machine) => new(
        config.Framework, config.WindowSize, config.FeatureMode == PredictionFeatureMode.ComposedFeatures ? config.FeatureSpec!.Channels.Count : 5,
        config.FixedZScore, TrainingCapPolicy.IsMeasuredShape(config), null, null, null, null, TrainingResourceOverrides.LegacyTensorSizeMiB,
        machine.BudgetBytes, machine.HardBudgetBytes);

    public static IEnumerable<object[]> StillMeasuredShapes()
    {
        yield return new object[] { Job(hyperparameters: new() { ["hidden"] = "64", ["layers"] = "2", ["batch"] = "256" }) };
        yield return new object[] { Job(hyperparameters: new() { ["hidden"] = "32", ["epochs"] = "500" }) };
        yield return new object[] { Job(hyperparameters: new() { ["dense"] = "64" }) };
        yield return new object[] { Job(TrainingFramework.TensorFlow, hyperparameters: new() { ["layers"] = "3" }) };
        yield return new object[] { Job(TrainingFramework.LightGBM, hyperparameters: new() { ["hidden"] = "128" }) };
        yield return new object[] { Job(window: 20) };
        yield return new object[] { Job(channels: 4) };
        yield return new object[] { Job() with { Calibration = true } };
    }

    [Theory]
    [MemberData(nameof(StillMeasuredShapes))]
    public void ValuesThatDoNotGrowTheModel_KeepTheShapeMeasured(TrainingJobConfig config)
        => Assert.True(TrainingCapPolicy.IsMeasuredShape(config));

    [Fact]
    public void TheMeasuredModelSizes_AreTheCatalogDefaultsThatWereMeasured()
    {
        // The thresholds follow the catalog, which follows the trainers: a changed default would move them to a size nobody measured.
        var defaults = new[] { "hidden", "layers", "dense", "batch", "num-leaves" }
            .ToDictionary(key => key, key => TrainingHyperparameterCatalog.Find(key)!.DefaultValue);

        Assert.Equal(new Dictionary<string, string> { ["hidden"] = "64", ["layers"] = "2", ["dense"] = "32", ["batch"] = "256", ["num-leaves"] = "31" },
            defaults);
    }

    [Theory]
    [InlineData(null, 10_000, false, false)]
    [InlineData(12_000, 12_000, true, false)]
    [InlineData(14_977, 14_977, true, false)]
    [InlineData(14_978, 14_977, true, true)]
    public void PyTorchWith64ChannelsOn8GiB_FollowsTheFixedBoundary(int? user, int expected, bool extended, bool clamped)
    {
        TrainingJobLimits limits = Resolve(Job(channels: 64), Machine(8, overrides: new TrainingResourceOverrides(MaxSamples: user)));
        const long ceiling = 2_748_107_980L;

        Assert.Equal(expected, limits.Limits.MaxSamples);
        Assert.Equal(extended, limits.Decision.Extended);
        Assert.Equal(TrainingResourceOverrides.LegacyTensorSizeMiB, limits.Limits.MaxTensorSizeMiB);
        Assert.Equal(14_977, limits.Decision.HardCap);
        Assert.Equal(extended ? ceiling : 256 * MiB, limits.Decision.TrainingReservationBytes);
        Assert.Equal(256 * MiB, limits.Decision.SharedReservationBytes);
        Assert.Equal(extended, limits.Decision.Notices.HasFlag(TrainingCapNotices.ExceedsProfileBudget));
        Assert.Equal(clamped, limits.Decision.Notices.HasFlag(TrainingCapNotices.ClampedToHardCap));
    }

    [Theory]
    [InlineData(40_000, TrainingCapNotices.None)]
    [InlineData(50_000, TrainingCapNotices.MayRunOutOfMemory | TrainingCapNotices.BeyondMeasuredRange)]
    public void AMeasuredShape_WarnsOnlyAboveTheAutomaticValue(int user, TrainingCapNotices expected)
        => Assert.Equal(expected, Resolve(Job(), Machine(32, overrides: new TrainingResourceOverrides(MaxSamples: user))).Decision.Notices);

    [Fact]
    public void LargeMemory_KeepsTheAutomaticCeilingAndReachesTheAbsoluteHardCap()
    {
        TrainingCapDecision decision = Resolve(Job(), Machine(64)).Decision;

        Assert.Equal(40_000, decision.AutomaticCap);
        Assert.Equal(TrainingResourceOverrides.AbsoluteMaximumSamples, decision.HardCap);
        Assert.Equal(867_499, Resolve(Job(), Machine(32)).Decision.HardCap);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(256L * 1024 * 1024)]
    [InlineData(-5L)]
    public void NoUsableBudget_KeepsTheLegacyCap(long budget)
    {
        TrainingLimitSnapshot machine = new(new TrainingResourceOverrides(), null, null, budget, budget);

        Assert.Equal(TrainingResourceOverrides.LegacyCap, Resolve(Job(), machine).Limits.MaxSamples);
    }

    [Fact]
    public void ALoweredUserValue_KeepsTodaysTensor()
    {
        TrainingJobLimits limits = Resolve(Job(), Machine(32, overrides: new TrainingResourceOverrides(MaxTensorSizeMiB: 100, MaxSamples: 1_900)));

        Assert.Equal(1_900, limits.Limits.MaxSamples);
        Assert.Equal(100, limits.Limits.MaxTensorSizeMiB);
        Assert.False(limits.Decision.Extended);
    }

    [Fact]
    public void ASetTensor_LowersTheSampleCapButNeverBelowTheLegacyCap()
    {
        TrainingJobLimits limits = Resolve(Job(), Machine(32, overrides: new TrainingResourceOverrides(MaxTensorSizeMiB: 20, MaxSamples: 100_000)));

        Assert.Equal(17_476, limits.Limits.MaxSamples);   // 20 MiB / (60 x 5 x 4 bytes)
        Assert.Equal(20, limits.Limits.MaxTensorSizeMiB);
        Assert.True(limits.Decision.Notices.HasFlag(TrainingCapNotices.ReducedForTensor));
        TrainingJobLimits floored = Resolve(Job(), Machine(32, overrides: new TrainingResourceOverrides(MaxTensorSizeMiB: 1, MaxSamples: 100_000)));
        Assert.Equal(TrainingResourceOverrides.LegacyCap, floored.Limits.MaxSamples);
        // 1 MiB cannot hold the floor, so the decision does not claim a fit.
        Assert.True(floored.Decision.Notices.HasFlag(TrainingCapNotices.SampleFloorAboveTensor));
        Assert.False(floored.Decision.Notices.HasFlag(TrainingCapNotices.ReducedForTensor));
        Assert.False(limits.Decision.Notices.HasFlag(TrainingCapNotices.SampleFloorAboveTensor));
    }

    [Fact]
    public void TheLargestLimitAUserCanReach_IsTheHardCap_UnlessASetTensorHoldsItDown()
    {
        TrainingCapDecision free = Resolve(Job(), Machine(32)).Decision;
        Assert.Equal(free.HardCap, free.LargestUserSampleLimit);

        TrainingCapDecision held = Resolve(Job(), Machine(32, overrides: new TrainingResourceOverrides(MaxTensorSizeMiB: 64))).Decision;
        TrainingJobLimits asking = Resolve(Job(), Machine(32,
            overrides: new TrainingResourceOverrides(MaxTensorSizeMiB: 64, MaxSamples: TrainingResourceOverrides.AbsoluteMaximumSamples)));

        Assert.True(held.LargestUserSampleLimit < held.HardCap);
        Assert.Equal(asking.Limits.MaxSamples, held.LargestUserSampleLimit);   // exactly what asking for more gives
    }

    [Fact]
    public void AnExtendedRunWithoutASetTensor_GetsATensorThatHoldsTheWholeCap()
    {
        foreach (int user in new[] { 10_001, 40_000, 500_000, TrainingResourceOverrides.AbsoluteMaximumSamples })
        {
            TrainingJobLimits limits = Resolve(Job(), Machine(64, overrides: new TrainingResourceOverrides(MaxSamples: user)));

            Assert.True(limits.Limits.MaxTensorElements >= (long)limits.Limits.MaxSamples * 60 * 5, $"user {user}");
        }
    }

    [Fact]
    public void TheAutomaticCap_IsNeverAboveTheHardCap_AndExtremeShapesDoNotWrap()
    {
        foreach (TrainingFramework framework in Enum.GetValues<TrainingFramework>())
        foreach (long size in new[] { 1L, 60L, 10_000L, int.MaxValue })
        foreach (long memory in new[] { GiB, 8 * GiB, 1024 * GiB, long.MaxValue })
        {
            TrainingCapDecision decision = TrainingCapPolicy.Decide(new TrainingCapRequest(framework, size, size, true, true, null, null, null,
                null, 256, memory, memory));

            Assert.InRange(decision.AutomaticCap, TrainingResourceOverrides.LegacyCap, TrainingMemoryModelLimits.MeasuredAutoCapCeiling);
            Assert.True(decision.AutomaticCap <= decision.HardCap);
        }
    }

    [Fact]
    public void TheLegacyResolution_NeverRaisesALimit()
    {
        TrainingResourceLimits limits = TrainingResourceGuard.Resolve(new TrainingResourceOverrides(MaxTensorSizeMiB: 4_000, MaxSamples: 100_000));

        Assert.Equal(TrainingResourceOverrides.LegacyTensorSizeMiB, limits.MaxTensorSizeMiB);
        Assert.Equal(TrainingResourceOverrides.LegacyCap, limits.MaxSamples);
        Assert.Equal(TrainingResourceOverrides.LegacyCap,
            StockAnalyzer.Core.Models.ReinforcementLearning.RlTrainingValidation.FreezeLimits(new TrainingResourceOverrides(MaxSamples: 100_000)).MaxSamples);
    }

    [Fact]
    public void EveryPythonFeatureMode_HasAtMostTheChannelsTheLimitsAreSizedFor()
    {
        // C# sizes every non-composed mode at 5 channels (ExpandedFeatureChannelCount); the trainer may use fewer, never more.
        string source = DatasetSource();
        var counts = System.Text.RegularExpressions.Regex.Matches(source, @"^FEATURES_[A-Z_]+: int = (\d+)", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(match => int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();

        Assert.NotEmpty(counts);
        Assert.All(counts, count => Assert.InRange(count, 1, TrainingResourceOverrides.RawOhlcvChannels));
    }

    [Theory]
    [InlineData("legacy_tensor_size_mib", "LEGACY_TENSOR_SIZE_MB", TrainingResourceOverrides.LegacyTensorSizeMiB)]
    [InlineData("legacy_max_samples", "LEGACY_MAX_SAMPLES", TrainingResourceOverrides.LegacyCap)]
    [InlineData("absolute_max_samples", "ABSOLUTE_MAX_SAMPLES", TrainingResourceOverrides.AbsoluteMaximumSamples)]
    [InlineData("absolute_max_tensor_size_mib", "ABSOLUTE_MAX_TENSOR_SIZE_MB", TrainingResourceOverrides.AbsoluteMaximumTensorSizeMiB)]
    public void TheSharedBoundsFile_HoldsTheValuesOfTheApplication_AndTheTrainerReadsIt(string key, string pythonName, int expected)
    {
        using var bounds = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(TrainingFolder(), "resource_bounds.json")));

        Assert.Equal(1, bounds.RootElement.GetProperty("schema_version").GetInt32());
        Assert.Contains("RESOURCE_BOUNDS_SCHEMA_VERSION: int = 1", DatasetSource(), StringComparison.Ordinal);
        Assert.Equal(expected, bounds.RootElement.GetProperty(key).GetInt32());
        Assert.Contains(pythonName + ": int = int(_RESOURCE_BOUNDS[\"" + key + "\"])", DatasetSource(), StringComparison.Ordinal);
    }

    private static string DatasetSource() => File.ReadAllText(Path.Combine(TrainingFolder(), "dataset.py"));

    private static string TrainingFolder() => Path.Combine(StockAnalyzer.TestSupport.TestRepositoryRoot.Find(), "StockAnalyzer.Python", "training");

    [Fact]
    public void EveryRatio_IsAtLeastOne()
        => Assert.All(Enum.GetValues<TrainingFramework>(), f => Assert.True(TrainingMemoryModelLimits.For(f).RatioPercent >= 100));

    [Fact]
    public void TheApplicationAndTheReadOnlyHost_ReadTheSameLimitsFromTheSameFiles()
    {
        string folder = Directory.CreateTempSubdirectory("sa_limits_").FullName;
        try
        {
            string settingsPath = Path.Combine(folder, TrainingResourceSettings.FileName);
            string profilePath = Path.Combine(folder, PerformanceProfile.ConfigFileName);
            File.WriteAllText(settingsPath, "{\"schema_version\":1,\"max_channels\":null,\"max_tensor_size_mib\":512,\"max_samples\":50000}");

            TrainingLimitSnapshot application = new ProfileTrainingLimitSource(
                new TrainingResourceSettings(settingsPath), PerformanceProfileService.CreateFromConfigPath(profilePath)).Capture();
            TrainingLimitSnapshot server = new ReadOnlyFileTrainingLimitSource(settingsPath, profilePath).Capture();
            TrainingJobLimits fromApplication = Resolve(Job(), application);
            TrainingJobLimits fromServer = Resolve(Job(), server);

            Assert.Equal(application.BudgetBytes, server.BudgetBytes);
            Assert.Equal(application.HardBudgetBytes, server.HardBudgetBytes);
            Assert.Equal(fromApplication.Limits, fromServer.Limits);
            Assert.Equal(fromApplication.Decision, fromServer.Decision);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AReadOnlyHost_ReadsTheFilesWithoutWritingAnything()
    {
        string folder = Directory.CreateTempSubdirectory("sa_limits_").FullName;
        try
        {
            string settings = Path.Combine(folder, TrainingResourceSettings.FileName);
            string profile = Path.Combine(folder, PerformanceProfile.ConfigFileName);
            File.WriteAllText(settings, "{\"schema_version\":1,\"max_channels\":null,\"max_tensor_size_mib\":null,\"max_samples\":50000}");
            File.WriteAllText(profile, "{ not json");

            var source = new ReadOnlyFileTrainingLimitSource(settings, profile);

            Assert.Equal(50_000, source.Capture().Overrides.MaxSamples);
            Assert.Null(source.Capture().LoadError);
            Assert.True(source.Capture().BudgetBytes > 0);
            Assert.Equal(2, Directory.GetFiles(folder).Length);   // no copy of the corrupt profile file

            File.WriteAllText(settings, "{ not json");
            var broken = new ReadOnlyFileTrainingLimitSource(settings, profile);
            Assert.Equal(ReadOnlyFileTrainingLimitSource.SettingsLoadErrorMessage, broken.Capture().LoadError);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
