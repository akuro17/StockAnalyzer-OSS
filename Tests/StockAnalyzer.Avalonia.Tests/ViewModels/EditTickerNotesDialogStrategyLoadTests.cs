using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// The Ticker Dashboard saves every field it shows. It must therefore not be able to save before the stored strategy of its ticker has been read: the empty fields
/// would overwrite the stored Reminder, prices and flags. The collection runs alone because the repository's market-data provider is process-wide.
/// </summary>
[Collection("MessengerSharedState")]
public sealed class EditTickerNotesDialogStrategyLoadTests : IDisposable
{
    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(20);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_dashboard_load_" + Guid.NewGuid().ToString("N"));
    private readonly ParquetMarketDataProvider? _previousProvider = UserStrategyMetadataRepository.MarketDataProvider;
    private readonly DuckDBConnectionManager _db = new(NullLogger<DuckDBConnectionManager>.Instance);
    private readonly ParquetMarketDataProvider _provider;

    public EditTickerNotesDialogStrategyLoadTests()
    {
        string metadata = Path.Combine(_root, "metadata");
        Directory.CreateDirectory(metadata);
        var settings = Options.Create(new MarketDataSettings
        {
            DailyDataPath = Path.Combine(_root, "daily"),
            WeeklyDataPath = Path.Combine(_root, "weekly"),
            MonthlyDataPath = Path.Combine(_root, "monthly"),
            MetadataPath = metadata,
        });
        _provider = new ParquetMarketDataProvider(_db, null!, settings, NullLogger<ParquetMarketDataProvider>.Instance);
        UserStrategyMetadataRepository.MarketDataProvider = _provider;
    }

    public void Dispose()
    {
        UserStrategyMetadataRepository.MarketDataProvider = _previousProvider;
        try { Directory.Delete(_root, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }

    private static string UniqueTicker() => "DL" + Guid.NewGuid().ToString("N").ToUpperInvariant();

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + Ceiling;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition did not hold in time.");
            await Task.Delay(20);
        }
    }

    /// <summary>Stored data with two met targets; not yet in the repository's memory.</summary>
    private async Task SeedAsync(string ticker)
    {
        await _provider.SaveStrategyMetadataAsync(ticker, 100m, 120m, 90m, null, null, null, null,
            isTPLong: true, isSLLong: true, reminder: "keep me");
        _provider.InvalidateMetadataCache(ticker);
    }

    [Theory]
    [InlineData(false)] // opened for the ticker
    [InlineData(true)]  // switched to the ticker (typed symbol or Sync)
    public async Task BeforeTheStoredDataIsRead_NothingCanBeSaved_AndAfterwardsItIsShownAndKept(bool switched)
    {
        string ticker = UniqueTicker();
        await SeedAsync(ticker);
        EditTickerNotesDialogViewModel vm;
        using (await _db.AcquireLockAsync("test: hold the metadata read"))
        {
            vm = new EditTickerNotesDialogViewModel(switched ? UniqueTicker() : ticker);
            if (switched) vm.Symbol = ticker;

            await vm.ApplyCommand.ExecuteAsync(null);

            Assert.Null(UserStrategyMetadataRepository.Instance.GetCachedStrategy(ticker));
            Assert.False(vm.SaveCommand.CanExecute(null));
            Assert.False(vm.ApplyCommand.CanExecute(null));
        }

        await WaitUntilAsync(() => vm.SaveCommand.CanExecute(null));

        Assert.Equal("keep me", vm.Reminder);
        Assert.Equal("100.00", vm.LongText);
        Assert.True(vm.IsTPLong);
        Assert.True(vm.IsSLLong); // showing the first met target must not clear the second

        await vm.ApplyCommand.ExecuteAsync(null);

        UserStrategyItem saved = UserStrategyMetadataRepository.Instance.GetCachedStrategy(ticker)!;
        Assert.Equal("keep me", saved.Reminder);
        Assert.Equal(100m, saved.Long);
        Assert.True(saved.IsTPLong);
        Assert.True(saved.IsSLLong);
        vm.Dispose();
    }

    [Fact]
    public async Task AStoredFileThatCannotBeRead_KeepsSavingDisabled()
    {
        string ticker = UniqueTicker();
        await File.WriteAllTextAsync(Path.Combine(_root, "metadata", ticker + ".meta.parquet"), "not a parquet file");

        var vm = new EditTickerNotesDialogViewModel(ticker);
        await WaitUntilAsync(() => vm.IsStrategyLoadFailed);
        await vm.ApplyCommand.ExecuteAsync(null);

        Assert.False(vm.IsStrategyLoaded);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Null(UserStrategyMetadataRepository.Instance.GetCachedStrategy(ticker));
        vm.Dispose();
    }
}
