using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// D-14 (user time series, T6): a watchlist may hold an imported user series (reserved prefix <c>USR-</c>; its daily file exists but it is not in the master
/// ticker list). The MCP tools keep their default: such a symbol is "not registered" (<c>SYMBOL_NOT_FOUND</c>) unless the caller passes
/// <c>allowUnregistered</c>, a group that contains it is screened without it and without an error, and nothing crashes. No MCP tool or schema changed for the feature.
/// </summary>
public sealed class UserSeriesWatchlistTests : IDisposable
{
    private const string UserSymbol = "USR-MYIDX";
    private const string Registered = "MSFT";
    private const int Days = 40;
    private const string CloseAboveZero = """{"left":{"price":"Close"},"comparison":"GreaterThan","right":0}""";

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(Days, Registered);
    private readonly List<McpServerRuntime> _runtimes = new();
    private readonly string _workspacePath;

    public UserSeriesWatchlistTests()
    {
        // What an import leaves behind: the daily file of the user series (the master ticker list does not get the symbol).
        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, UserSymbol, Days);
        string configDir = Path.Combine(_fixture.Root, "Config");
        Directory.CreateDirectory(configDir);
        _workspacePath = Path.Combine(configDir, StockAnalyzer.Core.Constants.LayoutConstants.DefaultWorkspaceFileName);
    }

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes) runtime.Dispose();
        _fixture.Dispose();
    }

    private async Task<Guid> SaveWatchlistWithUserSeriesAsync()
    {
        var id = Guid.NewGuid();
        var workspace = new WorkspaceSettings
        {
            WatchlistProfiles = new List<WatchlistProfile>
            {
                new(id, "Mixed", IndicatorColor.FromRgb(0, 0, 255), false, new[]
                {
                    new WatchlistItem(Registered, DateTimeOffset.UtcNow),
                    new WatchlistItem(UserSymbol, DateTimeOffset.UtcNow),
                }),
            },
        };
        await new WorkspaceSerializationService().SaveAsync(workspace, _workspacePath);
        return id;
    }

    private async Task<McpMessageDispatcher> StartAsync()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(_fixture)).Build();
        McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(new StringWriter()), workspaceSource: new FileReadOnlyWorkspaceSource(_workspacePath));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string tool, string arguments)
        => (await McpTestSupport.CallAsync(dispatcher, tool, arguments))!;

    [Fact]
    public async Task AGroupThatContainsAUserSeries_IsScreenedWithoutItAndWithoutAnError()
    {
        Guid group = await SaveWatchlistWithUserSeriesAsync();
        var dispatcher = await StartAsync();

        using var response = await CallAsync(dispatcher, "sa_run_screener", $$"""{"conditionTree":{{CloseAboveZero}},"groupId":"{{group}}"}""");

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        JsonElement root = McpTestSupport.Structured(response);
        Assert.Equal(1, root.GetProperty("evaluatedSymbolCount").GetInt32()); // the registered symbol only
        Assert.DoesNotContain(UserSymbol, root.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AUserSeriesNamedDirectly_IsNotRegistered_ByDefault()
    {
        var dispatcher = await StartAsync();

        using var response = await CallAsync(dispatcher, "sa_run_screener", $$"""{"conditionTree":{{CloseAboveZero}},"symbols":["{{UserSymbol}}"]}""");

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal("SYMBOL_NOT_FOUND", McpTestSupport.ErrorCodeOf(response));
    }

    [Fact]
    public async Task AUserSeriesNamedDirectly_IsReadWhenAllowUnregisteredIsTrue()
    {
        var dispatcher = await StartAsync();

        using var response = await CallAsync(dispatcher, "sa_run_screener", $$"""{"conditionTree":{{CloseAboveZero}},"symbols":["{{UserSymbol}}"],"allowUnregistered":true}""");

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        Assert.Equal(1, McpTestSupport.Structured(response).GetProperty("evaluatedSymbolCount").GetInt32());
    }

    [Fact]
    public async Task TheGroupListsAndTheTickerList_DoNotShowTheUserSeriesAsAMarketTicker()
    {
        Guid group = await SaveWatchlistWithUserSeriesAsync();
        var dispatcher = await StartAsync();

        using var tickers = await CallAsync(dispatcher, "sa_list_tickers", "{}");
        using var groups = await CallAsync(dispatcher, "sa_list_ticker_groups", "{}");

        Assert.False(McpTestSupport.IsError(tickers));
        Assert.False(McpTestSupport.IsError(groups));
        Assert.DoesNotContain(UserSymbol, McpTestSupport.Structured(tickers).ToString(), StringComparison.Ordinal);
        Assert.Contains(group.ToString("D"), McpTestSupport.Structured(groups).ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
