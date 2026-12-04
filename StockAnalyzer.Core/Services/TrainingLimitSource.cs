using System;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;

namespace StockAnalyzer.Core.Services;

/// <summary>What one supervised run needs to know about the user and the machine, captured at one moment.</summary>
/// <param name="LoadError">The saved settings could not be read: a run is refused, as in the application.</param>
/// <param name="BudgetBytes">The working-memory budget of the active performance profile.</param>
/// <param name="HardBudgetBytes">The largest budget the machine allows.</param>
public sealed record TrainingLimitSnapshot(
    TrainingResourceOverrides Overrides,
    string? LoadError,
    ResolvedPerformanceResources? ProfileResources,
    long BudgetBytes,
    long HardBudgetBytes);

/// <summary>
/// The settings and hardware behind the supervised training limits. A host without one (tests, composition without it) keeps the legacy limits.
/// </summary>
public interface ITrainingLimitSource
{
    TrainingLimitSnapshot Capture();

    /// <summary>The user settings, for the reinforcement-learning side that applies lowered values only.</summary>
    ITrainingResourceSettings ResourceSettings { get; }
}

/// <summary>
/// The coordinator that admits supervised training jobs only. It is never the shared coordinator of the process, and this wrapper owns it.
/// </summary>
public sealed class TrainingBudgetCoordinator : IDisposable
{
    public TrainingBudgetCoordinator(IResourceBudgetCoordinator coordinator)
        => Coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

    public IResourceBudgetCoordinator Coordinator { get; }

    public void Dispose() => (Coordinator as IDisposable)?.Dispose();
}

/// <summary>The application's wiring: the live training settings and the live performance profile.</summary>
public sealed class ProfileTrainingLimitSource : ITrainingLimitSource
{
    private readonly IPerformanceProfileService _profile;

    public ProfileTrainingLimitSource(ITrainingResourceSettings settings, IPerformanceProfileService profile)
    {
        ResourceSettings = settings ?? throw new ArgumentNullException(nameof(settings));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
    }

    public ITrainingResourceSettings ResourceSettings { get; }

    public TrainingLimitSnapshot Capture() => Capture(ResourceSettings, ResourceSettings.LoadError, _profile);

    internal static TrainingLimitSnapshot Capture(ITrainingResourceSettings settings, string? loadError, IPerformanceProfileService profile)
    {
        ResolvedPerformanceResources resources = profile.ResolveEffectiveResources();
        SettingBand band = profile.Bounds.WorkingMemoryBytesBand;
        long budget = resources.MaxWorkingMemoryBudgetBytes.Value;
        return new TrainingLimitSnapshot(settings.Snapshot, loadError, resources, budget > 0 ? budget : band.StandardMax, band.HardMax);
    }
}

/// <summary>
/// The wiring of a read-only host (the MCP server): the two Config files are read once, nothing is ever written, and a later change needs a
/// restart. It is not a performance profile service of the host's container.
/// </summary>
public sealed class ReadOnlyFileTrainingLimitSource : ITrainingLimitSource
{
    /// <summary>The refusal text of a settings file that cannot be read; it names no path.</summary>
    public const string SettingsLoadErrorMessage = "The saved training resource settings could not be loaded. Fix or remove them in the application, then restart the server.";

    private readonly TrainingLimitSnapshot _snapshot;

    public ReadOnlyFileTrainingLimitSource(string settingsPath, string profilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        var settings = new TrainingResourceSettings(settingsPath);
        ResourceSettings = settings;
        _snapshot = ProfileTrainingLimitSource.Capture(settings, settings.LoadError is null ? null : SettingsLoadErrorMessage,
            PerformanceProfileService.CreateForReadOnlyHost(profilePath));
    }

    /// <summary>The application's own two files below its Data folder; no folder is created.</summary>
    public static ReadOnlyFileTrainingLimitSource ForApplicationData() => new(
        PathDiscovery.ResolveConfigPathWithoutCreating(TrainingResourceSettings.FileName),
        PathDiscovery.ResolveConfigPathWithoutCreating(PerformanceProfile.ConfigFileName));

    public ITrainingResourceSettings ResourceSettings { get; }

    public TrainingLimitSnapshot Capture() => _snapshot;
}
