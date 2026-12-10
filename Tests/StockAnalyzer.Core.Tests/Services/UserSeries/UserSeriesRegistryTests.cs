using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

public sealed class UserSeriesRegistryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sa_userreg_" + Guid.NewGuid().ToString("N"));

    private string RegistryPath => Path.Combine(_folder, "Config", UserSeriesRegistry.FileName);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static UserSeriesRegistryEntry Entry(string symbol, int rows = 10) =>
        new(symbol, new DateTime(2026, 12, 1, 3, 4, 5, DateTimeKind.Utc), new DateTime(2026, 12, 2, 6, 7, 8, DateTimeKind.Utc), rows, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 14));

    [Fact]
    public async Task AMissingFile_IsAnEmptyRegistry_AndNothingIsCreated()
    {
        var registry = new UserSeriesRegistry(RegistryPath);

        Assert.Empty(await registry.GetEntriesAsync());
        Assert.Empty(await registry.GetSymbolsAsync());
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public async Task SavedEntries_AreReadBack_InOrdinalOrder_WithEveryField()
    {
        var registry = new UserSeriesRegistry(RegistryPath);
        var entries = new[] { Entry("USR-ZED", 3), Entry("USR-ABC", 7), Entry("USR-MID", 5) };

        await registry.SaveEntriesAsync(entries);
        IReadOnlyList<UserSeriesRegistryEntry> read = await registry.GetEntriesAsync();

        Assert.Equal(new[] { "USR-ABC", "USR-MID", "USR-ZED" }, read.Select(e => e.Symbol));
        Assert.Equal(Entry("USR-ABC", 7), read[0]);
        Assert.Equal(new[] { "USR-ABC", "USR-MID", "USR-ZED" }, await registry.GetSymbolsAsync());
    }

    [Fact]
    public async Task TheFile_HasTheDocumentedShape_AndNoByteOrderMark()
    {
        var registry = new UserSeriesRegistry(RegistryPath);
        await registry.SaveEntriesAsync(new[] { Entry("USR-ABC", 7) });

        byte[] bytes = File.ReadAllBytes(RegistryPath);
        string text = Encoding.UTF8.GetString(bytes);

        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Contains("\"schemaVersion\": 1", text);
        Assert.Contains("\"symbol\": \"USR-ABC\"", text);
        Assert.Contains("\"firstDate\": \"2026-01-05\"", text);
        Assert.Contains("\"lastDate\": \"2026-01-14\"", text);
        Assert.Contains("\"rowCount\": 7", text);
    }

    [Fact]
    public async Task TheProvisionalMark_IsWrittenAlways_AndRoundTrips()
    {
        var registry = new UserSeriesRegistry(RegistryPath);
        await registry.SaveEntriesAsync(new[] { Entry("USR-ONE") with { ProvisionalDates = true }, Entry("USR-TWO") });

        string text = File.ReadAllText(RegistryPath);
        IReadOnlyList<UserSeriesRegistryEntry> read = await registry.GetEntriesAsync();

        Assert.Contains("\"provisionalDates\": true", text);
        Assert.Contains("\"provisionalDates\": false", text);
        Assert.True(read[0].ProvisionalDates);
        Assert.False(read[1].ProvisionalDates);
        Assert.Equal(Entry("USR-ONE") with { ProvisionalDates = true }, read[0]);
        Assert.Equal(1, text.Split("\"schemaVersion\": 1").Length - 1);
    }

    [Fact]
    public async Task ARegistryWithoutTheField_ReadsAsNotProvisional()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RegistryPath)!);
        File.WriteAllText(RegistryPath,
            "{\"schemaVersion\":1,\"series\":[{\"symbol\":\"USR-OLD\",\"createdUtc\":\"2026-12-01T00:00:00Z\",\"updatedUtc\":\"2026-12-02T00:00:00Z\",\"rowCount\":4,\"firstDate\":\"2026-01-05\",\"lastDate\":\"2026-01-08\"}]}");
        var registry = new UserSeriesRegistry(RegistryPath);

        UserSeriesRegistryEntry entry = Assert.Single(await registry.GetEntriesAsync());

        Assert.False(entry.ProvisionalDates);
        Assert.Equal(4, entry.RowCount);
    }

    [Fact]
    public async Task ARegistryWithAnUnknownField_StillLoads_AndTheMarkIsKept()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RegistryPath)!);
        File.WriteAllText(RegistryPath,
            "{\"schemaVersion\":1,\"series\":[{\"symbol\":\"USR-NEW\",\"rowCount\":2,\"provisionalDates\":true,\"futureField\":7}]}");
        var registry = new UserSeriesRegistry(RegistryPath);

        UserSeriesRegistryEntry entry = Assert.Single(await registry.GetEntriesAsync());

        Assert.True(entry.ProvisionalDates);
    }

    [Fact]
    public async Task ASecondSave_ReplacesTheFirst()
    {
        var registry = new UserSeriesRegistry(RegistryPath);
        await registry.SaveEntriesAsync(new[] { Entry("USR-ONE"), Entry("USR-TWO") });

        await registry.SaveEntriesAsync(new[] { Entry("USR-TWO", 99) });

        UserSeriesRegistryEntry only = Assert.Single(await registry.GetEntriesAsync());
        Assert.Equal(99, only.RowCount);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"schemaVersion\":2,\"series\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"series\":[{\"symbol\":\"AAPL\",\"rowCount\":1}]}")]
    [InlineData("{\"schemaVersion\":1,\"series\":[{\"symbol\":\"USR-A\",\"rowCount\":1},{\"symbol\":\"USR-A\",\"rowCount\":1}]}")]
    [InlineData("{\"schemaVersion\":1,\"series\":[{\"symbol\":\"USR-A\",\"rowCount\":-1}]}")]
    [InlineData("{\"schemaVersion\":1,\"series\":[{\"symbol\":\"usr-a\",\"rowCount\":1}]}")]
    public async Task AFileThatCannotBeUsed_IsUnreadable_NeverEmpty(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RegistryPath)!);
        File.WriteAllText(RegistryPath, content);
        var registry = new UserSeriesRegistry(RegistryPath);

        await Assert.ThrowsAsync<UserSeriesRegistryUnreadableException>(() => registry.GetEntriesAsync());
        await Assert.ThrowsAsync<UserSeriesRegistryUnreadableException>(() => registry.GetSymbolsAsync());
    }

    [Theory]
    [InlineData("AAPL")]
    [InlineData("usr-lower")]
    [InlineData("USR-")]
    [InlineData("USR-WAYTOOLONGNAME")]
    public async Task ASymbolThatIsNotAUserSeriesSymbol_IsNotSaved(string symbol)
    {
        var registry = new UserSeriesRegistry(RegistryPath);

        await Assert.ThrowsAsync<ArgumentException>(() => registry.SaveEntriesAsync(new[] { Entry(symbol) }));
        Assert.False(File.Exists(RegistryPath));
    }

    [Fact]
    public async Task ADuplicateSymbol_IsNotSaved()
    {
        var registry = new UserSeriesRegistry(RegistryPath);

        await Assert.ThrowsAsync<ArgumentException>(() => registry.SaveEntriesAsync(new[] { Entry("USR-A"), Entry("USR-A") }));
    }

    [Fact]
    public async Task MoreEntriesThanTheLimit_AreNotSaved_AndExactlyTheLimitIs()
    {
        var registry = new UserSeriesRegistry(RegistryPath);
        UserSeriesRegistryEntry[] atLimit = Enumerable.Range(0, UserSeriesImportLimits.MaxUserSeriesCount).Select(i => Entry($"USR-S{i}")).ToArray();

        await registry.SaveEntriesAsync(atLimit);
        Assert.Equal(UserSeriesImportLimits.MaxUserSeriesCount, (await registry.GetEntriesAsync()).Count);

        await Assert.ThrowsAsync<ArgumentException>(() => registry.SaveEntriesAsync(atLimit.Append(Entry("USR-OVER")).ToArray()));
    }

    [Fact]
    public async Task ACancelledSave_WritesNothing()
    {
        var registry = new UserSeriesRegistry(RegistryPath);
        using var cancelled = new System.Threading.CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registry.SaveEntriesAsync(new[] { Entry("USR-A") }, cancelled.Token));
        Assert.False(File.Exists(RegistryPath));
    }

    [Fact]
    public void TheDefaultRegistry_LivesInTheConfigFolder_AndIsNotCreatedByAskingForIt()
    {
        UserSeriesRegistry registry = UserSeriesRegistry.CreateDefault();

        Assert.EndsWith(Path.Combine("Config", UserSeriesRegistry.FileName), registry.FilePath);
    }

    // ---- the guard ----------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("USR-ABC", true)]
    [InlineData("usr-abc", true)]
    [InlineData("  usr.abc ", true)]
    [InlineData("AAPL", false)]
    [InlineData("USRX", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TheReservedPrefix_DecidesWithoutReadingAnyFile(string? symbol, bool expected)
    {
        var guard = new UserSeriesGuard(new UserSeriesRegistry(RegistryPath), NullLogger<UserSeriesGuard>.Instance);

        Assert.Equal(expected, guard.IsReserved(symbol));
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public async Task ARegisteredSymbol_IsAUserSeries_AndAMarketSymbolIsNot()
    {
        var registry = new UserSeriesRegistry(RegistryPath);
        await registry.SaveEntriesAsync(new[] { Entry("USR-ABC") });
        var guard = new UserSeriesGuard(registry);

        Assert.True(await guard.IsUserSeriesAsync("USR-ABC"));
        Assert.True(await guard.IsUserSeriesAsync("usr-abc"));
        Assert.True(await guard.IsUserSeriesAsync("USR-NOTLISTED"));
        Assert.False(await guard.IsUserSeriesAsync("AAPL"));
        Assert.False(await guard.IsUserSeriesAsync(null));
        Assert.False(await guard.IsUserSeriesAsync("   "));
    }

    [Fact]
    public async Task WithAnUnreadableRegistry_ThePrefixStillProtects_AndNothingThrows()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RegistryPath)!);
        File.WriteAllText(RegistryPath, "{ broken");
        var guard = new UserSeriesGuard(new UserSeriesRegistry(RegistryPath));

        Assert.True(await guard.IsUserSeriesAsync("USR-ABC"));
        Assert.False(await guard.IsUserSeriesAsync("AAPL"));
    }
}
