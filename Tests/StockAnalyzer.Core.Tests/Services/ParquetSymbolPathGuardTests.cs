using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// A ticker name becomes a file name in the data folder. A name that is not a plain file name (separators, "..", reserved characters, device names)
/// must not resolve to a file outside the folder, and the destructive <c>DeleteTickerDataFromDateAsync</c> must refuse it before it touches any file.
/// </summary>
public sealed class ParquetSymbolPathGuardTests : IDisposable
{
    private readonly string _root;
    private readonly string _dataDir;
    private readonly string _victimPath;

    public ParquetSymbolPathGuardTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sa_symbol_guard_" + Guid.NewGuid());
        _dataDir = Path.Combine(_root, "data");
        Directory.CreateDirectory(_dataDir);
        // A real parquet file next to (not inside) the data folder: the target a traversal symbol would aim at.
        ParquetFixtureBuilder.SeedDailyOhlcv(_root, "victim");
        _victimPath = Path.Combine(_root, "victim.parquet");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best-effort cleanup */ }
    }

    public static TheoryData<string> UnsafeSymbols => new()
    {
        "../victim", "..\\victim", "sub/victim", "sub\\victim", "C:victim", "CON", "NUL", "a|b", "a*b", "a?b", "victim.", " ",
    };

    [Theory]
    [MemberData(nameof(UnsafeSymbols))]
    public void ResolveFilePath_UnsafeSymbol_ResolvesToNotFound(string symbol)
    {
        Assert.Null(ParquetMarketDataProvider.ResolveFilePath(_dataDir, symbol));
        Assert.Null(ParquetMarketDataProvider.ResolveMetadataFilePath(_dataDir, symbol));
        Assert.False(ParquetMarketDataProvider.TryNormalizeMetadataSymbol(symbol, out _));
    }

    [Theory]
    [InlineData("CON.T")]
    [InlineData("victim.")]
    [InlineData(" victim. ")]
    [InlineData(" CON.T ")]
    public void TryNormalizeMetadataSymbol_RejectsUnsafeDotNamesBeforeCanonicalization(string symbol)
    {
        Assert.False(ParquetMarketDataProvider.TryNormalizeMetadataSymbol(symbol, out _));
    }

    [Theory]
    [InlineData("7203-T", "7203.T")]
    [InlineData("7203-T", "7203-T")]
    [InlineData("BRK-B", "BRK.B")]
    [InlineData("GSPC", "^GSPC")]
    public void ResolveMetadataFilePath_ResolvesCanonicalAndDotAliasStems(string symbol, string existingStem)
    {
        string expectedPath = Path.Combine(_dataDir, existingStem + ".meta.parquet").Replace("\\", "/");
        File.WriteAllBytes(expectedPath, Array.Empty<byte>());

        string? resolved = ParquetMarketDataProvider.ResolveMetadataFilePath(_dataDir, symbol);

        Assert.Equal(expectedPath, resolved);
    }

    [Theory]
    [InlineData("../victim")]
    [InlineData("..\\victim")]
    public void ResolveFilePath_TraversalSymbol_DoesNotReachTheFileOutsideTheDataFolder(string symbol)
    {
        Assert.True(File.Exists(_victimPath));

        Assert.Null(ParquetMarketDataProvider.ResolveFilePath(_dataDir, symbol));
    }

    [Theory]
    [InlineData("MSFT", "MSFT")]
    [InlineData("^GSPC", "^GSPC")]
    [InlineData("BRK-B", "BRK-B")]
    [InlineData("7203.T", "7203.T")]
    [InlineData("BRK.B", "BRK-B")]   // the existing '.'/'-' alias lookup is unchanged
    [InlineData("GSPC", "^GSPC")]    // the existing '^' alias lookup is unchanged
    public void ResolveFilePath_OrdinarySymbol_ResolvesAsBefore(string symbol, string existingStem)
    {
        File.WriteAllBytes(Path.Combine(_dataDir, existingStem + ".parquet"), Array.Empty<byte>());

        string? resolved = ParquetMarketDataProvider.ResolveFilePath(_dataDir, symbol);

        Assert.Equal(Path.Combine(_dataDir, existingStem + ".parquet").Replace("\\", "/"), resolved);
    }

    [Theory]
    [InlineData("../victim")]
    [InlineData("..\\victim")]
    [InlineData("sub/victim")]
    public async Task DeleteTickerDataFromDateAsync_UnsafeSymbol_ReturnsZeroAndLeavesTheOutsideFileUntouched(string symbol)
    {
        byte[] before = await File.ReadAllBytesAsync(_victimPath);
        var settings = Options.Create(new MarketDataSettings { DailyDataPath = _dataDir });
        using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var provider = new ParquetMarketDataProvider(dbManager, new MockPythonServiceBase(), settings, NullLogger<ParquetMarketDataProvider>.Instance);

        int deleted = await provider.DeleteTickerDataFromDateAsync(symbol, new DateTime(2024, 1, 1));

        Assert.Equal(0, deleted);
        Assert.Equal(before, await File.ReadAllBytesAsync(_victimPath));
        Assert.False(File.Exists(_victimPath + ".tmp"));
    }

    [Theory]
    [InlineData("../victim")]
    [InlineData("..\\victim")]
    [InlineData("sub/victim")]
    public async Task DeleteLatestTickerDataAsync_UnsafeSymbol_ReturnsZeroAndLeavesOutsideFileUntouched(string symbol)
    {
        byte[] before = await File.ReadAllBytesAsync(_victimPath);
        var settings = Options.Create(new MarketDataSettings { DailyDataPath = _dataDir });
        using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var provider = new ParquetMarketDataProvider(dbManager, new MockPythonServiceBase(), settings, NullLogger<ParquetMarketDataProvider>.Instance);

        int deleted = await provider.DeleteLatestTickerDataAsync(symbol, 5);

        Assert.Equal(0, deleted);
        Assert.Equal(before, await File.ReadAllBytesAsync(_victimPath));
    }

    [Theory]
    [InlineData("../victim")]
    [InlineData("..\\victim")]
    public async Task SaveMetadataAsync_UnsafeSymbol_LeavesOutsideFileUntouched(string symbol)
    {
        var settings = Options.Create(new MarketDataSettings { DailyDataPath = _dataDir });
        using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var provider = new ParquetMarketDataProvider(dbManager, new MockPythonServiceBase(), settings, NullLogger<ParquetMarketDataProvider>.Instance);

        await provider.SaveMetadataAsync(symbol, TickerMetadata.Unknown with { Tag = "malicious_tag" });

        Assert.False(File.Exists(Path.Combine(_root, "victim.meta.parquet")));
        Assert.False(File.Exists(Path.Combine(_root, "victim.meta.parquet.tmp")));
    }

    [Theory]
    [InlineData("../victim")]
    [InlineData("..\\victim")]
    public async Task ParquetDataService_LoadCandlesAsync_UnsafeSymbol_ReturnsEmpty(string symbol)
    {
        var settings = Options.Create(new MarketDataSettings { DailyDataPath = _dataDir });
        using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var service = new ParquetDataService(dbManager, settings, NullLogger<ParquetDataService>.Instance);

        var candles = await service.LoadCandlesAsync(symbol, TimeFrame.D1, 10);

        Assert.Empty(candles);
    }
}
