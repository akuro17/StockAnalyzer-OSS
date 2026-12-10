using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.UserSeries;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

/// <summary>
/// T4 gates in Core: G1 (the update pipeline refuses a user series before any process starts, both overloads), G7 (the master ticker list never takes the
/// reserved prefix) and the C# half of the user-series contract (<c>StockAnalyzer.Python/user_series_contract.json</c>, shared with <c>user_series_guard.py</c>).
/// </summary>
public sealed class UserSeriesProtectionGateTests : IDisposable
{
    private sealed class Settings : PythonIpcTestSettingsBase { }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_us_gate_" + Guid.NewGuid().ToString("N"));

    public UserSeriesProtectionGateTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static IUserSeriesGuard GuardListing(params string[] registrySymbols)
    {
        var registry = new Mock<IUserSeriesRegistryReader>();
        registry.Setup(r => r.GetSymbolsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(registrySymbols);
        return new UserSeriesGuard(registry.Object);
    }

    // ---- G1: PythonService -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("USR-NIKKEI")]
    [InlineData("usr-nikkei")]
    [InlineData("usr.nikkei")]
    [InlineData("AAPL,USR-A")] // one user series in a list is enough: the pipeline would run it
    public async Task BothUpdatePipelineOverloads_RefuseAUserSeries_BeforeAnyProcessStarts(string symbol)
    {
        await using var service = new PythonService(new Settings(), userSeriesGuard: GuardListing());
        var config = new SyncSessionConfig(true, true, false, false, 2.0m, 5.0m, 5);

        var plain = await Assert.ThrowsAsync<UserSeriesProtectedException>(() => service.RunUpdatePipelineAsync(symbol));
        var withConfig = await Assert.ThrowsAsync<UserSeriesProtectedException>(() => service.RunUpdatePipelineAsync(symbol, config));

        Assert.False(string.IsNullOrWhiteSpace(plain.Symbol));
        Assert.Equal(plain.Symbol, withConfig.Symbol);
        Assert.IsAssignableFrom<InvalidOperationException>(plain);
    }

    [Fact]
    public async Task ARegistryListedSymbolWithoutThePrefix_IsRefusedToo()
    {
        await using var service = new PythonService(new Settings(), userSeriesGuard: GuardListing("LEGACYIDX"));

        await Assert.ThrowsAsync<UserSeriesProtectedException>(() => service.RunUpdatePipelineAsync("LEGACYIDX"));
    }

    [Fact]
    public async Task AnUnreadableRegistry_StillRefusesThePrefixedSymbol_AndTheRefusalIsNotRetried()
    {
        var registry = new Mock<IUserSeriesRegistryReader>();
        registry.Setup(r => r.GetSymbolsAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new UserSeriesRegistryUnreadableException("unreadable"));
        await using var service = new PythonService(new Settings(), userSeriesGuard: new UserSeriesGuard(registry.Object));

        await Assert.ThrowsAsync<UserSeriesProtectedException>(() => service.RunUpdatePipelineAsync("USR-X"));

        registry.Verify(r => r.GetSymbolsAsync(It.IsAny<CancellationToken>()), Times.Never); // the prefix decides without reading the registry
    }

    [Fact]
    public async Task AMarketSymbol_PassesTheGuard_AndReachesTheStartOfThePipeline()
    {
        var guard = new Mock<IUserSeriesGuard>();
        guard.Setup(g => g.IsUserSeriesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        await using var service = new PythonService(new Settings(), userSeriesGuard: guard.Object);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel(); // the pipeline stops at its first await instead of starting a process

        var error = await Record.ExceptionAsync(() => service.RunUpdatePipelineAsync("AAPL", null, false, cancelled.Token));

        Assert.IsNotType<UserSeriesProtectedException>(error);
        guard.Verify(g => g.IsUserSeriesAsync("AAPL", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task WithoutAGuard_NothingIsRefused_AsBefore()
    {
        await using var service = new PythonService(new Settings());
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var error = await Record.ExceptionAsync(() => service.RunUpdatePipelineAsync("USR-X", null, false, cancelled.Token));

        Assert.IsNotType<UserSeriesProtectedException>(error);
    }

    // ---- G7: the master ticker list ------------------------------------------------------------------------------

    private ParquetMarketDataProvider NewProvider(out string tickerFile, out DuckDBConnectionManager db)
    {
        tickerFile = Path.Combine(_root, "tickers.json");
        File.WriteAllText(tickerFile, "[\"AAPL\"]");
        var settings = new MarketDataSettings
        {
            DailyDataPath = Path.Combine(_root, "Daily"),
            WeeklyDataPath = Path.Combine(_root, "Weekly"),
            MonthlyDataPath = Path.Combine(_root, "Monthly"),
            MetadataPath = Path.Combine(_root, "Metadata"),
            TickerListPath = tickerFile,
        };
        db = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        return new ParquetMarketDataProvider(db, new MockPythonServiceBase(), Options.Create(settings), NullLogger<ParquetMarketDataProvider>.Instance);
    }

    private static string[] ReadList(string file) => JsonSerializer.Deserialize<string[]>(File.ReadAllText(file))!;

    [Theory]
    [InlineData("USR-NIKKEI")]
    [InlineData("usr-nikkei")]
    [InlineData("usr.nikkei")]
    [InlineData("  USR-A ")]
    public async Task AddTickerAsync_RefusesTheReservedPrefix_AndLeavesTheMasterListUntouched(string symbol)
    {
        var provider = NewProvider(out string file, out var db);
        using (db)
        {
            string before = File.ReadAllText(file);

            await Assert.ThrowsAsync<ArgumentException>(() => provider.AddTickerAsync(symbol));

            Assert.Equal(before, File.ReadAllText(file));
        }
    }

    [Fact]
    public async Task AddTickersAsync_SkipsReservedSymbols_AndStillAddsTheOthers()
    {
        var provider = NewProvider(out string file, out var db);
        using (db)
        {
            await provider.AddTickersAsync(new[] { "USR-A", "MSFT", "usr.b" });

            Assert.Equal(new[] { "AAPL", "MSFT" }, ReadList(file));
        }
    }

    [Fact]
    public async Task AddTickersAsync_WithOnlyReservedSymbols_WritesNothing()
    {
        var provider = NewProvider(out string file, out var db);
        using (db)
        {
            string before = File.ReadAllText(file);

            await provider.AddTickersAsync(new[] { "USR-A", "USR-B" });

            Assert.Equal(before, File.ReadAllText(file));
        }
    }

    [Fact]
    public async Task AddTickerAsync_AMarketSymbol_IsAddedAsBefore()
    {
        var provider = NewProvider(out string file, out var db);
        using (db)
        {
            await provider.AddTickerAsync("USRX"); // not the prefix: 'USR' without the hyphen is an ordinary symbol

            Assert.Equal(new[] { "AAPL", "USRX" }, ReadList(file));
        }
    }

    // ---- contract parity (user_series_contract.json is shared with user_series_guard.py) ---------------------------

    private static JsonElement Contract()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StockAnalyzer.sln"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "StockAnalyzer.Python", "user_series_contract.json")));
        return document.RootElement.Clone();
    }

    [Fact]
    public void ThePrefixAndTheRegistryFileName_EqualTheSharedDefinition()
    {
        var contract = Contract();

        Assert.Equal(contract.GetProperty("reserved_prefix").GetString(), UserSeriesSymbolPolicy.ReservedPrefix);
        Assert.Equal(contract.GetProperty("registry_file_name").GetString(), UserSeriesRegistry.FileName);
        Assert.Equal(contract.GetProperty("registry_directory").GetString(), PathDiscovery.ConfigFolderName);
    }

    [Fact]
    public void EveryProbeOfTheSharedDefinition_IsJudgedTheSameByTheCSharpGuard()
    {
        var contract = Contract();
        var guard = GuardListing();
        var probes = contract.GetProperty("probes").EnumerateArray().ToArray();
        Assert.NotEmpty(probes); // the comparison must not pass vacuously

        var mismatches = new List<string>();
        foreach (var probe in probes)
        {
            string symbol = probe.GetProperty("symbol").GetString()!;
            bool expected = probe.GetProperty("user_series").GetBoolean();
            if (guard.IsReserved(symbol) != expected) mismatches.Add($"{symbol}: file says {expected}");
        }

        Assert.Empty(mismatches);
    }
}
