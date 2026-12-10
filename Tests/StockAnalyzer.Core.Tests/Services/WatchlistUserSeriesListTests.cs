using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// The third kind of <see cref="WatchlistProfile"/>, the list of imported user time series: the model (exclusive flags, defaults, the derived <c>IsWatchlist</c>), the manager,
/// both persistence paths (the application's serializer and the MCP reader of the same JSON) and the MCP group tree, which must not change when such a list exists.
/// </summary>
public sealed class WatchlistUserSeriesListTests : IDisposable
{
    private static readonly IndicatorColor Blue = IndicatorColor.FromRgb(0, 0, 255);

    // The kind is the last property of a stored profile, so removing it also removes the comma before it.
    private const string StripKindPattern = @",[^""{}]*""IsUserSeriesList"": (true|false)";

    private readonly string _directory = TestDataIsolationBootstrap.NewTempDirectory("WatchlistUserSeriesList");
    private readonly WorkspaceSerializationService _serializer = new();

    public WatchlistUserSeriesListTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private static WatchlistItem Item(string ticker) => new(ticker, DateTimeOffset.UtcNow);

    // ---- the model ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ADefaultProfile_IsAWatchlist_AndNotAUserSeriesList()
    {
        var profile = new WatchlistProfile(Guid.NewGuid(), "Tech", Blue);

        Assert.False(profile.IsPortfolio);
        Assert.False(profile.IsUserSeriesList);
        Assert.True(profile.IsWatchlist);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void IsWatchlist_IsNeitherAPortfolioNorAUserSeriesList(bool portfolio, bool userList, bool expected)
    {
        var profile = new WatchlistProfile(Guid.NewGuid(), "X", Blue, isPortfolio: portfolio, isUserSeriesList: userList);

        Assert.Equal(expected, profile.IsWatchlist);
        Assert.Equal(portfolio, profile.IsPortfolio);
        Assert.Equal(userList, profile.IsUserSeriesList);
    }

    [Fact]
    public void APortfolioCannotAlsoBeAUserSeriesList()
    {
        var error = Assert.Throws<ArgumentException>(() => new WatchlistProfile(Guid.NewGuid(), "X", Blue, isPortfolio: true, isUserSeriesList: true));

        Assert.Equal("isUserSeriesList", error.ParamName);
    }

    [Fact]
    public void TheOldConstructorCalls_StillMeanTheSame()
    {
        var items = new[] { Item("AAPL") };

        var positional = new WatchlistProfile(Guid.NewGuid(), "P", Blue, true, items);

        Assert.True(positional.IsPortfolio);
        Assert.False(positional.IsUserSeriesList);
        Assert.Equal(items, positional.Items);
    }

    [Fact]
    public void TheKindSurvives_WithExpressionsThatChangeOtherFields()
    {
        var list = new WatchlistProfile(Guid.NewGuid(), "L", Blue, isUserSeriesList: true);

        var renamed = list with { Name = "Renamed" };

        Assert.True(renamed.IsUserSeriesList);
        Assert.False(renamed.IsWatchlist);
    }

    // ---- the manager --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void CreateUserSeriesList_AddsAListThatIsNotAWatchlist_AndRaisesTheChangeEvent()
    {
        var manager = new WatchlistManager();
        int raised = 0;
        manager.WatchlistsChanged += (_, _) => raised++;

        var list = manager.CreateUserSeriesList("My series", Blue);

        Assert.True(list.IsUserSeriesList);
        Assert.False(list.IsPortfolio);
        Assert.False(list.IsWatchlist);
        Assert.Equal(1, raised);
        Assert.Equal(list, manager.GetProfileById(list.Id));
        Assert.Empty(manager.GetAllProfiles().Where(p => p.IsWatchlist));
    }

    [Fact]
    public void CreateProfile_IsUnchanged_ItNeverCreatesAUserSeriesList()
    {
        var manager = new WatchlistManager();

        var watchlist = manager.CreateProfile("W", Blue);
        var portfolio = manager.CreateProfile("P", Blue, isPortfolio: true);

        Assert.True(watchlist.IsWatchlist);
        Assert.True(portfolio.IsPortfolio);
        Assert.All(new[] { watchlist, portfolio }, p => Assert.False(p.IsUserSeriesList));
    }

    [Fact]
    public void AUserSeriesList_IsRenamedFilledEmptiedAndDeleted_LikeEveryProfile_AndKeepsItsKind()
    {
        var manager = new WatchlistManager();
        var list = manager.CreateUserSeriesList("L", Blue);

        manager.UpdateProfileName(list.Id, "Renamed");
        manager.AddTickersToProfile(list.Id, new[] { "usr-a", "USR-B" });
        manager.RemoveTickerFromProfile(list.Id, "USR-A");

        var stored = manager.GetProfileById(list.Id)!;
        Assert.True(stored.IsUserSeriesList);
        Assert.Equal("Renamed", stored.Name);
        Assert.Equal(new[] { "USR-B" }, stored.Items.Select(i => i.Ticker));

        manager.RemoveTickersFromAllProfiles(new[] { "USR-B" });
        Assert.Empty(manager.GetProfileById(list.Id)!.Items);

        manager.DeleteProfile(list.Id);
        Assert.Null(manager.GetProfileById(list.Id));
    }

    [Fact]
    public void CreateUserSeriesList_RefusesAnInvalidName_LikeCreateProfile()
    {
        var manager = new WatchlistManager();

        Assert.Throws<ArgumentException>(() => manager.CreateUserSeriesList("  ", Blue));
        Assert.Throws<ArgumentOutOfRangeException>(() => manager.CreateUserSeriesList(new string('x', 65), Blue));
        Assert.Empty(manager.GetAllProfiles());
    }

    [Fact]
    public void Initialize_KeepsTheKindOfEveryStoredProfile()
    {
        var manager = new WatchlistManager();
        var list = new WatchlistProfile(Guid.NewGuid(), "L", Blue, isUserSeriesList: true);

        manager.Initialize(new[] { new WatchlistProfile(Guid.NewGuid(), "W", Blue), list });

        Assert.Equal(new[] { "L" }, manager.GetAllProfiles().Where(p => p.IsUserSeriesList).Select(p => p.Name));
        Assert.Equal(new[] { "W" }, manager.GetAllProfiles().Where(p => p.IsWatchlist).Select(p => p.Name));
    }

    // ---- persistence: the application's serializer and the MCP reader ----------------------------------------------------------------

    private async Task<string> SaveAsync(params WatchlistProfile[] profiles)
    {
        string path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".json");
        await _serializer.SaveAsync(new WorkspaceSettings { Name = "W", WatchlistProfiles = profiles.ToList() }, path);
        return path;
    }

    [Fact]
    public async Task AUserSeriesList_RoundTripsThroughTheWorkspaceFile_WithItsItems()
    {
        var list = new WatchlistProfile(Guid.NewGuid(), "My series", Blue, items: new[] { Item("USR-A") }, isUserSeriesList: true);
        string path = await SaveAsync(new WatchlistProfile(Guid.NewGuid(), "W", Blue), list);

        var loaded = await _serializer.LoadAsync(path);

        var back = Assert.Single(loaded!.WatchlistProfiles, p => p.IsUserSeriesList);
        Assert.Equal(list.Id, back.Id);
        Assert.Equal("My series", back.Name);
        Assert.False(back.IsPortfolio);
        Assert.Equal(new[] { "USR-A" }, back.Items.Select(i => i.Ticker));
    }

    [Fact]
    public async Task TheFile_StoresTheKindAsAFlag_AndNeverTheDerivedProperty()
    {
        string path = await SaveAsync(new WatchlistProfile(Guid.NewGuid(), "L", Blue, isUserSeriesList: true));

        string text = await File.ReadAllTextAsync(path);

        Assert.Contains("\"IsUserSeriesList\": true", text);
        Assert.DoesNotContain("IsWatchlist", text);
    }

    [Fact]
    public async Task AWorkspaceWrittenBeforeTheKindExisted_StillLoads_AsWatchlistsAndPortfolios()
    {
        string path = await SaveAsync(new WatchlistProfile(Guid.NewGuid(), "W", Blue), new WatchlistProfile(Guid.NewGuid(), "P", Blue, isPortfolio: true));
        string old = Regex.Replace(await File.ReadAllTextAsync(path), StripKindPattern, string.Empty);
        Assert.DoesNotContain("IsUserSeriesList", old);
        await File.WriteAllTextAsync(path, old);

        var loaded = await _serializer.LoadAsync(path);

        Assert.Equal(2, loaded!.WatchlistProfiles.Count);
        Assert.All(loaded.WatchlistProfiles, p => Assert.False(p.IsUserSeriesList));
        Assert.Equal(new[] { "W" }, loaded.WatchlistProfiles.Where(p => p.IsWatchlist).Select(p => p.Name));
        Assert.Equal(new[] { "P" }, loaded.WatchlistProfiles.Where(p => p.IsPortfolio).Select(p => p.Name));
    }

    [Fact]
    public async Task TheMcpReader_ReadsTheNewKind_AndTheOldFile()
    {
        var list = new WatchlistProfile(Guid.NewGuid(), "L", Blue, isUserSeriesList: true);
        string path = await SaveAsync(new WatchlistProfile(Guid.NewGuid(), "W", Blue), list);
        string oldPath = Path.Combine(_directory, "old.json");
        await File.WriteAllTextAsync(oldPath, Regex.Replace(await File.ReadAllTextAsync(path), StripKindPattern, string.Empty));

        var current = await new FileReadOnlyWorkspaceSource(path).LoadAsync();
        var legacy = await new FileReadOnlyWorkspaceSource(oldPath).LoadAsync();

        Assert.Equal(new[] { "L" }, current!.WatchlistProfiles.Where(p => p.IsUserSeriesList).Select(p => p.Name));
        Assert.Equal(2, legacy!.WatchlistProfiles.Count);
        Assert.DoesNotContain(legacy.WatchlistProfiles, p => p.IsUserSeriesList);
    }

    [Fact]
    public void AStoredProfileThatIsBothAPortfolioAndAUserSeriesList_IsRefusedByTheConstructorGuard()
    {
        string json = "{\"Id\":\"" + Guid.NewGuid() + "\",\"Name\":\"X\",\"IsPortfolio\":true,\"IsUserSeriesList\":true,\"Items\":[]}";

        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<WatchlistProfile>(json, WorkspaceSerializationService.SharedJsonOptions));
    }

    // ---- the MCP group tree ----------------------------------------------------------------------------------------------------------

    private static IReadOnlyList<(Guid Id, Guid? ParentId, TickerGroupKind Kind, string Name, string Members)> Shape(TickerGroupTree tree) =>
        tree.Nodes.Select(n => (n.Id, n.ParentId, n.Kind, n.Name, string.Join(",", n.Members ?? Array.Empty<string>()))).ToList();

    [Fact]
    public void TheMcpGroupTree_IsIdentical_WhenAUserSeriesListExists()
    {
        var watchlist = new WatchlistProfile(Guid.NewGuid(), "W", Blue, items: new[] { Item("AAPL") });
        var portfolio = new WatchlistProfile(Guid.NewGuid(), "P", Blue, isPortfolio: true, items: new[] { Item("MSFT") });
        var list = new WatchlistProfile(Guid.NewGuid(), "My series", Blue, items: new[] { Item("USR-A"), Item("AAPL") }, isUserSeriesList: true);
        var registry = new[] { "AAPL", "MSFT" };

        var without = TickerGroupTree.Build(new WorkspaceSettings { WatchlistProfiles = new List<WatchlistProfile> { watchlist, portfolio } }, registry);
        var with = TickerGroupTree.Build(new WorkspaceSettings { WatchlistProfiles = new List<WatchlistProfile> { watchlist, portfolio, list } }, registry);

        Assert.Equal(Shape(without), Shape(with));
        Assert.DoesNotContain(with.Nodes, n => n.Id == list.Id);
        Assert.Equal(without.DroppedFilterCount, with.DroppedFilterCount);
    }

    [Fact]
    public void TheMcpGroupTree_LeavesOutFiltersSavedUnderTheUserSeriesNodeOrAList_WithoutCountingThemAsDropped()
    {
        var watchlist = new WatchlistProfile(Guid.NewGuid(), "W", Blue, items: new[] { Item("AAPL") });
        var list = new WatchlistProfile(Guid.NewGuid(), "My series", Blue, items: new[] { Item("USR-A") }, isUserSeriesList: true);
        var registry = new[] { "AAPL" };
        var plain = new FilterSettings { Id = Guid.NewGuid(), Name = "Plain", ParentId = watchlist.Id };
        var underNode = new FilterSettings { Id = Guid.NewGuid(), Name = "UnderNode", ParentId = TickerGroupIds.UserSeries };
        var underList = new FilterSettings { Id = Guid.NewGuid(), Name = "UnderList", ParentId = list.Id };
        underList.Children.Add(new FilterSettings { Id = Guid.NewGuid(), Name = "Nested", ParentId = underList.Id });

        var without = TickerGroupTree.Build(new WorkspaceSettings { WatchlistProfiles = new List<WatchlistProfile> { watchlist }, TagFilters = new List<FilterSettings> { plain } }, registry);
        var with = TickerGroupTree.Build(new WorkspaceSettings
        {
            WatchlistProfiles = new List<WatchlistProfile> { watchlist, list },
            TagFilters = new List<FilterSettings> { plain, underNode, underList },
        }, registry);

        Assert.Equal(Shape(without), Shape(with));
        Assert.Equal(0, with.DroppedFilterCount);
        Assert.Equal(without.DroppedFilterCount, with.DroppedFilterCount);
        Assert.DoesNotContain(with.Nodes, n => n.Name is "UnderNode" or "UnderList" or "Nested");
    }

    [Fact]
    public void TheMcpGroupTree_StillCountsAFilterWhoseParentIsUnknown_AsDropped()
    {
        var watchlist = new WatchlistProfile(Guid.NewGuid(), "W", Blue, items: new[] { Item("AAPL") });
        var orphan = new FilterSettings { Id = Guid.NewGuid(), Name = "Orphan", ParentId = Guid.NewGuid() };
        var noParent = new FilterSettings { Id = Guid.NewGuid(), Name = "NoParent", ParentId = Guid.Empty };

        var tree = TickerGroupTree.Build(new WorkspaceSettings { WatchlistProfiles = new List<WatchlistProfile> { watchlist }, TagFilters = new List<FilterSettings> { orphan, noParent } }, new[] { "AAPL" });

        Assert.Equal(2, tree.DroppedFilterCount);
    }

    [Fact]
    public void AUserSeriesList_AloneLeavesTheWatchlistAndPortfolioRootsEmpty()
    {
        var list = new WatchlistProfile(Guid.NewGuid(), "L", Blue, items: new[] { Item("USR-A") }, isUserSeriesList: true);

        var tree = TickerGroupTree.Build(new WorkspaceSettings { WatchlistProfiles = new List<WatchlistProfile> { list } }, new[] { "AAPL" });

        Assert.Equal(3, tree.Nodes.Count);
        Assert.Empty(tree.Nodes.Single(n => n.Kind == TickerGroupKind.WatchlistCategory).Members!);
        Assert.Empty(tree.Nodes.Single(n => n.Kind == TickerGroupKind.PortfolioCategory).Members!);
    }
}
