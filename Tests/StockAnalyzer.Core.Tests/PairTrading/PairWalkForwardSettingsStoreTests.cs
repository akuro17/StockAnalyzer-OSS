#nullable enable

using System;
using System.IO;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Services.PairTrading;
using StockAnalyzer.TestSupport;
using Xunit;
using static StockAnalyzer.Core.Tests.PairTrading.PairWalkForwardServiceTests;

namespace StockAnalyzer.Core.Tests.PairTrading;

[Collection("PathDiscovery UIA environment")]
public sealed class PairWalkForwardSettingsStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"sa_pair_research_{Guid.NewGuid():N}.json");

    [Fact]
    public async Task DefaultLoadDoesNotCreateDirectoriesUntilUserSaves()
    {
        using var fixture = ReadOnlyDataRootFixture.Create(readOnly: false);
        using var baseDirectory = fixture.UseAsBaseDirectory();
        string? previousUiTestMode = Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, null);
            string configFolder = Path.Combine(fixture.DataRoot, PathDiscovery.ConfigFolderName);
            Assert.False(Directory.Exists(configFolder));

            var store = new PairWalkForwardSettingsStore();
            PairWalkForwardSettingsSnapshot missing = await store.LoadAsync();
            Assert.Equal(PairWalkForwardSettingsState.Missing, missing.State);
            Assert.False(Directory.Exists(configFolder));
            Assert.Empty(Directory.GetFileSystemEntries(fixture.Root));

            PairWalkForwardSettingsSnapshot saved = await store.SaveAsync(new(DefaultWindows: 21), missing);
            Assert.Equal(PairWalkForwardSettingsState.Ready, saved.State);
            Assert.True(File.Exists(Path.Combine(configFolder, "user_pair_research_settings.json")));
            Assert.Equal(saved, await new PairWalkForwardSettingsStore().LoadAsync());
        }
        finally
        {
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, previousUiTestMode);
        }
    }

    [Fact]
    public async Task SavedValuesReopenAndReachTheSameAdmissionAsTheRealIsolatedRun()
    {
        var store = new PairWalkForwardSettingsStore(_path);
        PairWalkForwardSettingsSnapshot missing = await store.LoadAsync();
        Assert.Equal(PairWalkForwardSettingsState.Missing, missing.State);
        Assert.False(File.Exists(_path));

        var settings = new PairWalkForwardPreferenceOverrides(12, 2, 86, 2, 4);
        PairWalkForwardSettingsSnapshot saved = await store.SaveAsync(settings, missing);
        PairWalkForwardSettingsSnapshot reloaded = await new PairWalkForwardSettingsStore(_path).LoadAsync();
        Assert.Equal(new(PairWalkForwardSettingsState.Ready, settings), saved);
        Assert.Equal(saved, reloaded);

        var request = Request(43) with { MaxWindows = null };
        var accepted = PairWalkForwardSettingsPreview.Evaluate(request.StartDate!.Value, request.EndDate!.Value,
            request.TradingPeriodDays, request.MaxWindows, reloaded.Preferences);
        var engine = await new PairWalkForwardService(new VerifiedFixtureReader(Fixture(43)))
            .RunWithResearchSettingsAsync(request, reloaded.Preferences);

        Assert.True(accepted.Accepted);
        Assert.Equal(2, accepted.RequestedWindows);
        Assert.Equal(engine.Run.Admitted!.Value.OosSessions, accepted.OosSessions);
        Assert.Equal(engine.Run.Admitted!.Value.SimulationPasses, accepted.SimulationPasses);
        Assert.Equal(engine.Run.Admitted!.Value.PairDateVisits, accepted.PairDateVisits);
        Assert.Equal(engine.OosStatistics.PsrMinimumSessions, accepted.MinimumPsrSessions);
        Assert.NotNull(engine.OosStatistics.Statistics.ProbabilisticSharpeRatio);

        var overrideBudget = new PairWalkForwardPreferenceOverrides(PairDateVisitBudget: 85);
        var refused = PairWalkForwardSettingsPreview.Evaluate(request.StartDate.Value, request.EndDate.Value,
            request.TradingPeriodDays, request.MaxWindows, reloaded.Preferences, overrideBudget);
        var rejectedReader = new VerifiedFixtureReader(null);
        var rejectedEngine = await new PairWalkForwardService(rejectedReader)
            .RunWithResearchSettingsAsync(request, reloaded.Preferences, overrideBudget);

        Assert.False(refused.Accepted);
        Assert.Equal(PairWalkForwardSettingsPreview.PairDateLimit, refused.Reason);
        Assert.Equal(rejectedEngine.Run.Reason, refused.Reason);
        Assert.Equal(0, rejectedReader.Calls);
    }

    [Theory]
    [InlineData("{", PairWalkForwardSettingsStore.InvalidFormat)]
    [InlineData("{\"schema_version\":2,\"preferences\":{}}", PairWalkForwardSettingsStore.UnsupportedVersion)]
    [InlineData("{\"schema_version\":1,\"preferences\":null}", PairWalkForwardSettingsStore.InvalidFormat)]
    [InlineData("{\"schema_version\":1,\"preferences\":{\"oos_session_budget\":1,\"oos_session_budget\":2}}", PairWalkForwardSettingsStore.InvalidFormat)]
    [InlineData("{\"schema_version\":1,\"preferences\":{\"oos_session_budget\":9223372036854775808}}", PairWalkForwardSettingsStore.InvalidFormat)]
    [InlineData("{\"schema_version\":1,\"preferences\":{\"oos_session_budget\":0}}", PairWalkForwardSettingsPreview.InvalidResourcePreference)]
    [InlineData("{\"schema_version\":1,\"preferences\":{\"minimum_psr_sessions\":3}}", PairWalkForwardSettingsPreview.InvalidPsrDisplaySessions)]
    public async Task DamagedOrUnusableSettingsAreNotMissingOrOverwritten(string json, string reason)
    {
        await File.WriteAllTextAsync(_path, json);
        var store = new PairWalkForwardSettingsStore(_path);
        PairWalkForwardSettingsSnapshot failed = await store.LoadAsync();
        Assert.Equal(PairWalkForwardSettingsState.Unavailable, failed.State);
        Assert.Null(failed.Preferences);
        Assert.Equal(reason, failed.Reason);

        var attempt = await store.SaveAsync(new(OosSessionBudget: 100), failed);
        Assert.Equal(failed, attempt);
        Assert.Equal(json, await File.ReadAllTextAsync(_path));
    }

    [Fact]
    public async Task SavingAnOldSnapshotCannotOverwriteAChangedFile()
    {
        var store = new PairWalkForwardSettingsStore(_path);
        var expected = await store.LoadAsync();
        Assert.Equal(PairWalkForwardSettingsState.Ready, (await store.SaveAsync(new(DefaultWindows: 23), expected)).State);
        var stale = await store.SaveAsync(new(DefaultWindows: 64), expected);
        Assert.Equal(PairWalkForwardSettingsStore.Changed, stale.Reason);
        Assert.Equal(23, (await store.LoadAsync()).Preferences!.DefaultWindows);
    }

    [Fact]
    public async Task MissingFieldsInheritDefaultsAndNativeMaximumValuesRoundTrip()
    {
        var store = new PairWalkForwardSettingsStore(_path);
        var expected = await store.LoadAsync();
        var settings = new PairWalkForwardPreferenceOverrides(PairDateVisitBudget: long.MaxValue, MinimumPsrSessions: int.MaxValue);
        Assert.Equal(PairWalkForwardSettingsState.Ready, (await store.SaveAsync(settings, expected)).State);
        var actual = await store.LoadAsync();
        Assert.Equal(settings, actual.Preferences);
        var day = new DateOnly(2025, 1, 2);
        var accepted = PairWalkForwardSettingsPreview.Evaluate(day, day.AddDays(4), 1, null, actual.Preferences);
        Assert.True(accepted.Accepted);
        Assert.Equal(PairWalkForwardSettingsPreview.Defaults.DefaultWindows, accepted.RequestedWindows);
        Assert.Equal(100, accepted.PairDateVisits);
        Assert.Equal(int.MaxValue, accepted.MinimumPsrSessions);
        Assert.Equal(PairWalkForwardSettingsPreview.InvalidSchedule,
            PairWalkForwardSettingsPreview.Evaluate(day.AddDays(4), day, 1, null, actual.Preferences).Reason);
    }

    public void Dispose()
    {
        File.Delete(_path);
        File.Delete(_path + ".bak");
    }
}
