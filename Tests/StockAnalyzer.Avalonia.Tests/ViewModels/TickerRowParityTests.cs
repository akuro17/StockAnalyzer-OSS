using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Watchlist;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("MessengerSharedState")]
public class TickerRowParityTests
{
    private static readonly MethodInfo ApplyTimeSeriesMethod = typeof(TickerListViewModel).GetMethod(
        "ApplyTimeSeriesDataToItem",
        BindingFlags.NonPublic | BindingFlags.Instance,
        null,
        new[] { typeof(WatchlistItemViewModel), typeof(IReadOnlyList<CandleData>) },
        null)!;

    private static TickerListViewModel CreateListViewModel()
    {
        var mockProvider = new Mock<IMarketDataProvider>();
        mockProvider.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(new List<string>());
        return TickerListViewModelTests.CreateViewModel(mockProvider.Object);
    }

    private static void ApplyViaVm(TickerListViewModel vm, WatchlistItemViewModel item, TickerMetadata? meta, IReadOnlyList<CandleData>? candles)
    {
        if (meta.HasValue)
        {
            item.ApplyStoredMetadataCore(meta.Value, cachedStrategy: null);
        }
        if (candles != null && candles.Count > 0)
        {
            ApplyTimeSeriesMethod.Invoke(vm, new object?[] { item, candles });
        }
    }

    [Fact]
    public void Parity_FullNonZeroMetadataAndTwoCandles_ProducesIdenticalProperties()
    {
        using var vm = CreateListViewModel();
        var item = new WatchlistItemViewModel("AAPL", "Apple", "Tech", "Hardware", 0, 0, 0, 0, 0, 0, 0);

        var meta = new TickerMetadata(
            ShortName: "Apple Inc.",
            LongName: "Apple Incorporated",
            Region: "US",
            Sector: "Technology",
            Industry: "Consumer Electronics",
            Currency: "USD",
            CurrentPrice: 150m,
            LastClose: 145m)
        {
            Tag = "MegaCap, Hardware",
            Notes = "Core portfolio",
            Reminder = "Review earnings",
            ReturnOnEquity = 25.5m,
            ReturnOnAssets = 15.2m,
            GrossMargins = 42.1m,
            OperatingMargins = 30.5m,
            ProfitMargins = 24.8m,
            CurrentRatio = 1.35m,
            DebtToEquity = 1.8m,
            Ebitda = 120_000_000_000m,
            FreeCashflow = 100_000_000_000m,
            OperatingCashflow = 110_000_000_000m,
            TrailingPE = 28.5m,
            ForwardPE = 25.0m,
            PriceToBook = 40.0m,
            TrailingEps = 6.2m,
            ForwardEps = 7.1m,
            BookValue = 4.2m,
            SharesOutstanding = 15_500_000_000m,
            FloatShares = 15_000_000_000m,
            ShortRatio = 1.5m,
            ShortPercentOfFloat = 2.1m,
            HeldPercentInsiders = 0.5m,
            HeldPercentInstitutions = 60.5m,
            LongBusinessSummary = "Designs consumer electronics",
            FullTimeEmployees = 160_000,
            FiftyTwoWeekHigh = 195.0m,
            FiftyTwoWeekLow = 140.0m,
            RevenueGrowth = 8.5m,
            EarningsGrowth = 10.2m,
            EnterpriseValue = 2_800_000_000_000m,
            EnterpriseToEbitda = 22.5m,
            Beta = 1.25m,
            PayoutRatio = 15.0m,
            DividendRate = 0.95m,
            DividendYield = 0.6m,
            TotalDebt = 110_000_000_000m,
            TotalCash = 60_000_000_000m,
            TotalRevenue = 380_000_000_000m,
            MarketCap = 2_500_000_000_000m,
            PriceToSalesTrailing12Months = 7.2m,
            EnterpriseToRevenue = 7.5m,
            EbitdaMargins = 32.0m,
            QuickRatio = 1.05m,
            AverageVolume = 55_000_000m,
            AverageTurnoverRate = 0.35m,
            AverageFloatTurnover = 0.38m,
            PegRatio = 2.1m,
            QuoteType = "EQUITY",
            ExchangeTimezoneName = "America/New_York",
            GmtOffSetMilliseconds = -14400000,
            ExDividendDate = 1700000000,
            LastFiscalYearEnd = 1695945600,
            MostRecentQuarter = 1703980800,
            TargetHighPrice = 220.0m,
            TargetLowPrice = 160.0m,
            TargetMeanPrice = 190.0m,
            TargetMedianPrice = 188.0m,
            RecommendationKey = "buy",
            RecommendationMean = 1.8m,
            NumberOfAnalystOpinions = 45,
            MetadataLastUpdated = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc),
            Long = 145m,
            ExitLong = 190m,
            StopLossLong = 135m,
            Short = 200m,
            ExitShort = 160m,
            StopLossShort = 210m,
            IsLong = true,
            IsTPLong = false,
            IsSLLong = false,
            IsShort = false,
            IsTPShort = false,
            IsSLShort = false
        };

        var candles = new List<CandleData>
        {
            new CandleData(new DateTime(2026, 1, 10), 168m, 172m, 167m, 170m, 50_000_000),
            new CandleData(new DateTime(2026, 1, 11), 171m, 176m, 170m, 175m, 62_000_000)
        };

        ApplyViaVm(vm, item, meta, candles);
        var row = TickerRowCalculator.Compute("AAPL", meta, candles);

        AssertRowsMatch(item, row);
    }

    [Fact]
    public void Parity_CurrentPriceFallbackNoCandles_ProducesIdenticalProperties()
    {
        using var vm = CreateListViewModel();
        var item = new WatchlistItemViewModel("FALLBACK", "Fallback", "Tech", "Hardware", 0, 0, 0, 0, 0, 0, 0);

        var meta = new TickerMetadata(
            ShortName: "Fallback Corp",
            LongName: "Fallback Corporation",
            Region: "US",
            Sector: "Technology",
            Industry: "Software",
            Currency: "USD",
            CurrentPrice: 85.5m,
            LastClose: 82.0m)
        {
            SharesOutstanding = 1_000_000m,
            BookValue = 20m,
            TrailingEps = 4m,
            FiftyTwoWeekHigh = 100m,
            FiftyTwoWeekLow = 60m
        };

        ApplyViaVm(vm, item, meta, null);
        var row = TickerRowCalculator.Compute("FALLBACK", meta, null);

        AssertRowsMatch(item, row);
    }

    [Fact]
    public void Parity_ZeroDivisorEdgeCases_ProducesIdenticalProperties()
    {
        using var vm = CreateListViewModel();
        var item = new WatchlistItemViewModel("ZERO", "Zero Co", "Tech", "Hardware", 0, 0, 0, 0, 0, 0, 0);

        var meta = new TickerMetadata(
            ShortName: "Zero Co",
            LongName: "Zero Company",
            Region: "US",
            Sector: "Technology",
            Industry: "Hardware",
            Currency: "USD")
        {
            SharesOutstanding = 0m,
            BookValue = 0m,
            FullTimeEmployees = 0,
            FiftyTwoWeekHigh = 0m,
            FiftyTwoWeekLow = 50m,
            TrailingEps = 0m,
            ForwardEps = 0m
        };

        var candles = new List<CandleData>
        {
            new CandleData(new DateTime(2026, 1, 15), 10m, 11m, 9m, 10m, 10_000)
        };

        ApplyViaVm(vm, item, meta, candles);
        var row = TickerRowCalculator.Compute("ZERO", meta, candles);

        AssertRowsMatch(item, row);
    }

    [Fact]
    public void Parity_RuleEvaluation_WatchlistFilterEngineAndFilterRuleEvaluatorAgree()
    {
        using var vm = CreateListViewModel();
        var item = new WatchlistItemViewModel("AAPL", "Apple", "Technology", "Consumer Electronics", 150m, 155m, 149m, 152m, 1000000, 2.0, 3.0m)
        {
            Tag = "Core, Tech, MegaCap",
            ReturnOnAssets = 14.5m,
            FiftyTwoWeekHigh = 200m,
            Sector = "Technology"
        };

        var row = new TickerRow
        {
            Symbol = item.Symbol,
            Name = item.Name,
            Sector = item.Sector,
            Industry = item.Industry,
            Open = item.Open,
            High = item.High,
            Low = item.Low,
            Close = item.Close,
            Volume = item.Volume,
            Change = item.Change,
            ChangePercent = item.ChangePercent,
            Tag = item.Tag,
            ReturnOnAssets = item.ReturnOnAssets,
            FiftyTwoWeekHigh = item.FiftyTwoWeekHigh
        };

        var engine = new WatchlistFilterEngine();

        var rulesToTest = new[]
        {
            new FilterRule { Field = "Close", Operator = ">", Value = "150" },
            new FilterRule { Field = "Close", Operator = "<=", Value = "152" },
            new FilterRule { Field = "Close", Operator = "==", Value = "152" },
            new FilterRule { Field = "ROA", Operator = ">", Value = "10" },
            new FilterRule { Field = "ReturnOnAssets", Operator = ">=", Value = "14.5" },
            new FilterRule { Field = "52W High", Operator = "==", Value = "200" },
            new FilterRule { Field = "Tag", Operator = "Contains", Value = "Tech" },
            new FilterRule { Field = "Tag", Operator = "!*=", Value = "Bio" },
            new FilterRule { Field = "Sector", Operator = "==", Value = "Technology" },
            new FilterRule { Field = "Sector", Operator = "Contains", Value = "Tech" },
            new FilterRule { Field = "Close", Operator = "<", Value = "FiftyTwoWeekHigh", IsCompareToField = true },
            new FilterRule { Field = "Close", Operator = ">", Value = "FiftyTwoWeekHigh", IsCompareToField = true },
            new FilterRule { Field = "NonExistent", Operator = ">", Value = "10" }
        };

        foreach (var rule in rulesToTest)
        {
            bool engineResult = engine.EvaluateRule(item, rule);
            bool coreResult = FilterRuleEvaluator.EvaluateRule(row, rule);
            Assert.Equal(engineResult, coreResult);
        }
    }

    [Fact]
    public void WatchlistColumnRegistry_Contains109ColumnsIncludingShortNameAtPriority109()
    {
        Assert.Equal(109, WatchlistColumnRegistry.AllColumns.Count);
        var shortNameCol = Assert.Single(WatchlistColumnRegistry.AllColumns, c => c.HeaderKey == "Col_ShortName");
        Assert.Equal("ShortName", shortNameCol.MemberName);
        Assert.Equal(109, shortNameCol.Priority);
        Assert.Equal("Short Name", shortNameCol.DisplayName);
    }

    [Fact]
    public void Parity_WhitespaceShortName_StaysNullInBothVmAndRow()
    {
        using var vm = CreateListViewModel();
        var item = new WatchlistItemViewModel("WS", "WS", "Tech", "Software", 0, 0, 0, 0, 0, 0, 0);
        var meta = new TickerMetadata(
            ShortName: "   ",
            LongName: "Whitespace Corp",
            Region: "US",
            Sector: "Technology",
            Industry: "Software",
            Currency: "USD")
        {
            Notes = "Note A",
            Reminder = "Reminder A"
        };

        ApplyViaVm(vm, item, meta, null);
        var row = TickerRowCalculator.Compute("WS", meta, null);

        Assert.Equal("WS", item.Name);
        Assert.Null(item.ShortName);
        Assert.Equal("-", item.DisplayShortName);
        Assert.Equal("-", item.GetDisplayValue("ShortName"));
        AssertRowsMatch(item, row);
    }

    [Fact]
    public void ApplyStoredMetadataCore_DirtyFieldsProtectIntentionalTombstoneClearAgainstParquetValues()
    {
        var item = new WatchlistItemViewModel("DIRTY", "Dirty Corp", "Tech", "Software", 0, 0, 0, 0, 0, 0, 0)
        {
            Notes = null,
            Reminder = string.Empty
        };

        var meta = new TickerMetadata(
            ShortName: "Dirty Co",
            LongName: "Dirty Corporation",
            Region: "US",
            Sector: "Technology",
            Industry: "Software",
            Currency: "USD")
        {
            Notes = "Stale parquet note",
            Reminder = "Stale parquet reminder"
        };

        var dirtyFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Notes", "Reminder" };
        item.ApplyStoredMetadataCore(meta, cachedStrategy: null, dirtyFields: dirtyFields);

        Assert.Equal("Dirty Co", item.ShortName);
        Assert.Null(item.Notes);
        Assert.Equal(string.Empty, item.Reminder);

        // When fields are not dirty, cachedStrategy takes precedence over Parquet values, falling back to Parquet.
        var strategy = new UserStrategyItem { Notes = "Cached strategy note", Reminder = null };
        item.ApplyStoredMetadataCore(meta, cachedStrategy: strategy, dirtyFields: null);

        Assert.Equal("Cached strategy note", item.Notes);
        Assert.Equal("Stale parquet reminder", item.Reminder);
    }

    private static void AssertRowsMatch(WatchlistItemViewModel item, TickerRow row)
    {
        foreach (var col in WatchlistColumnRegistry.AllColumns)
        {
            if (string.Equals(col.MemberName, "IsChecked", StringComparison.OrdinalIgnoreCase))
                continue;

            var itemProp = typeof(WatchlistItemViewModel).GetProperty(col.MemberName);
            var rowProp = typeof(TickerRow).GetProperty(col.MemberName);

            Assert.NotNull(itemProp);
            Assert.NotNull(rowProp);

            var itemVal = itemProp.GetValue(item);
            var rowVal = rowProp.GetValue(row);

            if (itemVal is decimal itemDec && rowVal is decimal rowDec)
            {
                Assert.True(itemDec == rowDec, $"Mismatch on {col.MemberName}: VM={itemDec}, Row={rowDec}");
            }
            else if (itemVal is double itemDbl && rowVal is double rowDbl)
            {
                Assert.True(Math.Abs(itemDbl - rowDbl) < 0.0001, $"Mismatch on {col.MemberName}: VM={itemDbl}, Row={rowDbl}");
            }
            else if (itemVal is DateTimeOffset itemDto && rowVal is DateTimeOffset rowDto)
            {
                Assert.True(itemDto == rowDto, $"Mismatch on {col.MemberName}: VM={itemDto}, Row={rowDto}");
            }
            else if (itemVal is DateTime itemDt && rowVal is DateTime rowDt)
            {
                Assert.True(itemDt == rowDt, $"Mismatch on {col.MemberName}: VM={itemDt}, Row={rowDt}");
            }
            else
            {
                Assert.True(Equals(itemVal, rowVal), $"Mismatch on {col.MemberName}: VM={itemVal}, Row={rowVal}");
            }
        }
    }

    [Fact]
    public void TagsList_MultiTagUpdate_FiresSingleResetNotificationAndPreservesDedupedOrder()
    {
        var item = new WatchlistItemViewModel("NVDA", "NVIDIA", "Tech", "Semiconductors", 0, 0, 0, 0, 0, 0, 0);
        Assert.IsType<BulkObservableCollection<string>>(item.TagsList);

        var actions = new List<NotifyCollectionChangedAction>();
        item.TagsList.CollectionChanged += (_, e) => actions.Add(e.Action);

        item.Tag = " AI , Semiconductors ; Growth , ai ; DataCenter , ";

        Assert.Single(actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, actions[0]);
        Assert.Equal(new[] { "AI", "Semiconductors", "Growth", "DataCenter" }, item.TagsList.ToArray());

        // Clearing to null also fires exactly one Reset
        actions.Clear();
        item.Tag = null;
        Assert.Single(actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, actions[0]);
        Assert.Empty(item.TagsList);

        // Empty-to-empty whitespace update fires zero notifications
        actions.Clear();
        item.Tag = "   ";
        Assert.Empty(actions);
        Assert.Empty(item.TagsList);
    }

    [Fact]
    public async Task RefreshExistingTagsAsync_WithSnapshotProvider_MergesSnapshotAndUnsavedLiveOverlayWithoutMetadataScan()
    {
        var symbolToTags = ImmutableDictionary.CreateBuilder<string, ImmutableArray<string>>(StringComparer.OrdinalIgnoreCase);
        symbolToTags["AAPL"] = ImmutableArray.Create("Hardware");
        symbolToTags["MSFT"] = ImmutableArray.Create("MegaCap");
        var snapshot = new MetadataSearchSnapshot(
            recordsBySymbol: new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase),
            registeredTags: ImmutableArray.Create("Hardware", "MegaCap"),
            tagToSymbols: ImmutableDictionary<string, ImmutableHashSet<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
            symbolToTags: symbolToTags.ToImmutable(),
            unreadableSymbols: ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase),
            diagnostics: new MetadataSnapshotDiagnostics("fp", 2, 0, DateTime.UtcNow, DateTime.UtcNow, MetadataSnapshotIndexStatus.MemoryHit, MetadataLongTextMode.Full, 1));

        var snapshotProvider = new StubParitySnapshotProvider(snapshot);
        var mockMarket = new Mock<IMarketDataProvider>(MockBehavior.Strict);
        mockMarket.Setup(m => m.GetAvailableTickersAsync()).ReturnsAsync(new List<string>());
        var mockWatchlist = new Mock<StockAnalyzer.Core.Interfaces.IWatchlistManager>();
        mockWatchlist.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile>());

        using var vm = new TickerListViewModel(
            marketDataProvider: mockMarket.Object,
            pythonService: null!,
            messenger: new CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger(),
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlist.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            snapshotProvider: snapshotProvider);

        // Simulate an unsaved live tag edit on a displayed row
        vm.DisplayItems.Add(new WatchlistItemViewModel("NVDA", "NVIDIA", "Tech", "Semiconductors", 0, 0, 0, 0, 0, 0, 0)
        {
            Tag = "UnsavedDraft; AI"
        });

        await vm.RefreshExistingTagsAsync();

        Assert.Equal(new[] { "AI", "Hardware", "MegaCap", "UnsavedDraft" }, vm.ExistingTags.ToArray());
        mockMarket.Verify(m => m.GetMetadataAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task RefreshExistingTagsAsync_WithSnapshotProvider_RemovesGhostTagsWhenLiveRowClearsOrReplacesTag_AndPreservesUnhydratedRows()
    {
        var symbolToTags = ImmutableDictionary.CreateBuilder<string, ImmutableArray<string>>(StringComparer.OrdinalIgnoreCase);
        symbolToTags["AAPL"] = ImmutableArray.Create("OnlyApple", "Shared");
        symbolToTags["MSFT"] = ImmutableArray.Create("OnlyMsft", "Shared");
        symbolToTags["GOOGL"] = ImmutableArray.Create("UnhydratedKeep");
        var snapshot = new MetadataSearchSnapshot(
            recordsBySymbol: new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase),
            registeredTags: ImmutableArray.Create("OnlyApple", "OnlyMsft", "Shared", "UnhydratedKeep"),
            tagToSymbols: ImmutableDictionary<string, ImmutableHashSet<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
            symbolToTags: symbolToTags.ToImmutable(),
            unreadableSymbols: ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase),
            diagnostics: new MetadataSnapshotDiagnostics("fp", 3, 0, DateTime.UtcNow, DateTime.UtcNow, MetadataSnapshotIndexStatus.MemoryHit, MetadataLongTextMode.Full, 1));

        var snapshotProvider = new StubParitySnapshotProvider(snapshot);
        var mockMarket = new Mock<IMarketDataProvider>(MockBehavior.Strict);
        mockMarket.Setup(m => m.GetAvailableTickersAsync()).ReturnsAsync(new List<string>());
        var mockWatchlist = new Mock<StockAnalyzer.Core.Interfaces.IWatchlistManager>();
        mockWatchlist.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile>());

        using var vm = new TickerListViewModel(
            marketDataProvider: mockMarket.Object,
            pythonService: null!,
            messenger: new CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger(),
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlist.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            snapshotProvider: snapshotProvider);

        // AAPL explicitly cleared to empty string -> OnlyApple must be removed as a ghost tag
        vm.DisplayItems.Add(new WatchlistItemViewModel("AAPL", "Apple", "", "", 0, 0, 0, 0, 0, 0, 0) { Tag = "" });
        // MSFT explicitly replaced -> OnlyMsft and Shared (last remaining holder) must both be removed
        vm.DisplayItems.Add(new WatchlistItemViewModel("MSFT", "Microsoft", "", "", 0, 0, 0, 0, 0, 0, 0) { Tag = "ReplacedTag" });
        // GOOGL unhydrated row -> must preserve snapshot tag UnhydratedKeep
        vm.DisplayItems.Add(new WatchlistItemViewModel("GOOGL", "Alphabet", "", "", 0, 0, 0, 0, 0, 0, 0));

        await vm.RefreshExistingTagsAsync();

        Assert.Equal(new[] { "ReplacedTag", "UnhydratedKeep" }, vm.ExistingTags.ToArray());
        mockMarket.Verify(m => m.GetMetadataAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void ApplyStoredMetadataCore_EmptySavedNotesAndReminderInCachedStrategy_AreNotOverwrittenByStaleMetadata()
    {
        var item = new WatchlistItemViewModel("AAPL", "Apple", "Tech", "Hardware", 0, 0, 0, 0, 0, 0, 0)
        {
            Notes = "Old notes",
            Reminder = "Old reminder"
        };

        var staleParquetMeta = TickerMetadata.Unknown with
        {
            ShortName = "Apple Inc.",
            Notes = "Stale Parquet notes",
            Reminder = "Stale Parquet reminder"
        };

        var cachedStrategy = new UserStrategyItem
        {
            Notes = string.Empty,
            Reminder = string.Empty
        };

        item.ApplyStoredMetadataCore(staleParquetMeta, cachedStrategy, dirtyFields: null);

        Assert.Equal(string.Empty, item.Notes);
        Assert.Equal(string.Empty, item.Reminder);
    }

    private sealed class StubParitySnapshotProvider : IMetadataSearchSnapshotProvider
    {
        private readonly MetadataSearchSnapshot _snapshot;
        public StubParitySnapshotProvider(MetadataSearchSnapshot snapshot) => _snapshot = snapshot;
        public Task<MetadataSearchSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_snapshot);
        public Task StreamLongTextChunksAsync(
            IReadOnlyCollection<string> canonicalSymbols,
            Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
