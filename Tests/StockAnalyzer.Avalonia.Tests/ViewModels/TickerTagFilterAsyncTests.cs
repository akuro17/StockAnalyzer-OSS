#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Tests.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class TickerTagFilterAsyncTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static MetadataSearchSnapshot BuildSampleSnapshot(MetadataLongTextMode longTextMode = MetadataLongTextMode.Full)
    {
        bool includeLongText = longTextMode == MetadataLongTextMode.Full;
        var records = new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAPL"] = new TickerSearchRecord(
                CanonicalSymbol: "AAPL",
                ShortName: "Apple Inc.",
                LongName: "Apple Incorporated",
                Region: "US",
                Sector: "Technology",
                Industry: "Consumer Electronics",
                Currency: "USD",
                Tag: "Hardware, MegaCap",
                MetadataLastUpdatedUtc: DateTime.SpecifyKind(new DateTime(2026, 12, 15, 0, 0, 0), DateTimeKind.Utc),
                HasBusinessSummary: true,
                LongBusinessSummary: includeLongText ? "Designs smartphones and silicon processors with ecosystem services." : null,
                Reminder: includeLongText ? "Watch Q1 earnings call" : null,
                NotesCache: includeLongText ? "Strong iPhone margin trend" : null),
            ["NVDA"] = new TickerSearchRecord(
                CanonicalSymbol: "NVDA",
                ShortName: "NVIDIA Corp",
                LongName: "NVIDIA Corporation",
                Region: "US",
                Sector: "Technology",
                Industry: "Semiconductors",
                Currency: "USD",
                Tag: "AI, Growth",
                MetadataLastUpdatedUtc: DateTime.SpecifyKind(new DateTime(2026, 12, 15, 0, 0, 0), DateTimeKind.Utc),
                HasBusinessSummary: true,
                LongBusinessSummary: includeLongText ? "Builds accelerated computing GPUs and photonic datacenter interconnects." : null,
                Reminder: includeLongText ? "Blackwell rack ramp" : null,
                NotesCache: includeLongText ? "Datacenter demand catalyst" : null),
            ["JPM"] = new TickerSearchRecord(
                CanonicalSymbol: "JPM",
                ShortName: "JPMorgan Chase",
                LongName: "JPMorgan Chase & Co.",
                Region: "US",
                Sector: "Financial Services",
                Industry: "Banks - Diversified",
                Currency: "USD",
                Tag: "Value, Dividend",
                MetadataLastUpdatedUtc: DateTime.SpecifyKind(new DateTime(2026, 12, 15, 0, 0, 0), DateTimeKind.Utc),
                HasBusinessSummary: true,
                LongBusinessSummary: includeLongText ? "Global investment banking, treasury services, and commercial lending." : null,
                Reminder: includeLongText ? "Net interest income review" : null,
                NotesCache: includeLongText ? "Credit reserves stable" : null)
        };

        var symbolToTags = ImmutableDictionary.CreateBuilder<string, ImmutableArray<string>>(StringComparer.OrdinalIgnoreCase);
        symbolToTags["AAPL"] = ImmutableArray.Create("Hardware", "MegaCap");
        symbolToTags["NVDA"] = ImmutableArray.Create("AI", "Growth");
        symbolToTags["JPM"] = ImmutableArray.Create("Value", "Dividend");

        var tagToSymbols = ImmutableDictionary.CreateBuilder<string, ImmutableHashSet<string>>(StringComparer.OrdinalIgnoreCase);
        tagToSymbols["Hardware"] = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "AAPL");
        tagToSymbols["MegaCap"] = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "AAPL");
        tagToSymbols["AI"] = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "NVDA");
        tagToSymbols["Growth"] = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "NVDA");
        tagToSymbols["Value"] = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "JPM");
        tagToSymbols["Dividend"] = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "JPM");

        return new MetadataSearchSnapshot(
            recordsBySymbol: records,
            registeredTags: ImmutableArray.Create("AI", "Dividend", "Growth", "Hardware", "MegaCap", "Value"),
            tagToSymbols: tagToSymbols.ToImmutable(),
            symbolToTags: symbolToTags.ToImmutable(),
            unreadableSymbols: ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase),
            diagnostics: new MetadataSnapshotDiagnostics(
                DirectoryFingerprintSha256: "test-fp",
                IndexedFileCount: records.Count,
                UnreadableMetadataCount: 0,
                MaxMetadataLastUpdatedUtc: DateTime.SpecifyKind(new DateTime(2026, 12, 15, 0, 0, 0), DateTimeKind.Utc),
                BuiltAtUtc: DateTime.SpecifyKind(new DateTime(2026, 12, 15, 0, 0, 0), DateTimeKind.Utc),
                IndexStatus: MetadataSnapshotIndexStatus.MemoryHit,
                LongTextMode: longTextMode,
                BuildElapsedMilliseconds: 1));
    }

    private static (TickerListViewModel Vm, ManualTimeProvider Clock, StrongReferenceMessenger Messenger, Mock<IMarketDataProvider> Market) CreateViewModel(
        IMetadataSearchSnapshotProvider snapshotProvider,
        IReadOnlyList<string>? symbols = null,
        IReadOnlyList<WatchlistProfile>? watchlists = null,
        IDispatcherService? dispatcher = null,
        ILogger<TickerListViewModel>? logger = null)
    {
        var tickerList = (symbols ?? new[] { "AAPL", "NVDA", "JPM" }).ToList();
        var clock = new ManualTimeProvider(BaseUtc);
        var messenger = new StrongReferenceMessenger();
        var mockMarket = new Mock<IMarketDataProvider>();
        mockMarket.Setup(m => m.GetAvailableTickersAsync()).ReturnsAsync(tickerList);
        mockMarket.Setup(m => m.GetMetadataAsync(It.IsAny<string>())).ReturnsAsync(TickerMetadata.Unknown);
        mockMarket.Setup(m => m.GetTickersDataAsync(It.IsAny<string>(), It.IsAny<TimeFrame>())).ReturnsAsync(new List<CandleData>());

        var mockWatchlist = new Mock<IWatchlistManager>();
        mockWatchlist.Setup(w => w.GetAllProfiles()).Returns((watchlists ?? Array.Empty<WatchlistProfile>()).ToList());

        var vm = new TickerListViewModel(
            marketDataProvider: mockMarket.Object,
            pythonService: null!,
            messenger: messenger,
            dispatcherService: dispatcher ?? new SynchronousDispatcherService(),
            watchlistManager: mockWatchlist.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            logger: logger ?? NullLogger<TickerListViewModel>.Instance,
            timeProvider: clock,
            snapshotProvider: snapshotProvider,
            searchEngine: new TickerSearchEngine());

        return (vm, clock, messenger, mockMarket);
    }

    private sealed class ControlledSnapshotProvider : IMetadataSearchSnapshotProvider
    {
        private readonly Func<int, CancellationToken, Task<MetadataSearchSnapshot>> _handler;
        private readonly Func<IReadOnlyCollection<string>, Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task>, CancellationToken, Task>? _streamHandler;
        private int _callCount;
        private int _streamCallCount;

        public int CallCount => Volatile.Read(ref _callCount);
        public int StreamCallCount => Volatile.Read(ref _streamCallCount);

        public ControlledSnapshotProvider(
            MetadataSearchSnapshot snapshot,
            Func<IReadOnlyCollection<string>, Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task>, CancellationToken, Task>? streamHandler = null)
            : this((_, _) => Task.FromResult(snapshot), streamHandler)
        {
        }

        public ControlledSnapshotProvider(
            Func<int, CancellationToken, Task<MetadataSearchSnapshot>> handler,
            Func<IReadOnlyCollection<string>, Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task>, CancellationToken, Task>? streamHandler = null)
        {
            _handler = handler;
            _streamHandler = streamHandler;
        }

        public Task<MetadataSearchSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            int invocation = Interlocked.Increment(ref _callCount);
            return _handler(invocation, cancellationToken);
        }

        public Task StreamLongTextChunksAsync(
            IReadOnlyCollection<string> canonicalSymbols,
            Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _streamCallCount);
            if (_streamHandler is not null)
            {
                return _streamHandler(canonicalSymbols, onChunkAsync, cancellationToken);
            }

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Debounce200ms_DoesNotSearchAt199ms_ExecutesAt200ms()
    {
        var provider = new ControlledSnapshotProvider(BuildSampleSnapshot());
        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            int callsBefore = provider.CallCount;
            vm.TickerTagFilter.FilterText = "NVDA";

            Assert.False(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Debouncing, vm.TickerTagFilter.State);

            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(199));

            Assert.Equal(callsBefore, provider.CallCount);
            Assert.Equal(QuickFilterState.Debouncing, vm.TickerTagFilter.State);
            Assert.False(vm.TickerTagFilter.IsSearching);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(callsBefore + 1, provider.CallCount);
            Assert.False(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.Equal(QuickFilterOutcome.Matches, vm.TickerTagFilter.Outcome);
            Assert.Equal(new[] { "NVDA" }, vm.DisplayItems.Select(i => i.Symbol).ToArray());
        }
    }

    [Fact]
    public async Task RapidInputs50Times_FollowedByDispose_ThrowsNoObjectDisposedExceptionAndTransitionsToDisposed()
    {
        var provider = new ControlledSnapshotProvider(BuildSampleSnapshot());
        var (vm, _, _, _) = CreateViewModel(provider);

        var exception = Record.Exception(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                vm.TickerTagFilter.FilterText = $"Q{i}";
            }

            vm.Dispose();
        });

        Assert.Null(exception);
        await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.TickerTagFilter.IsSearching);
        Assert.Equal(QuickFilterState.Disposed, vm.TickerTagFilter.State);
        Assert.Equal(QuickFilterOutcome.None, vm.TickerTagFilter.Outcome);

        // Subsequent filter updates after Dispose must be safe no-ops
        var postDisposeEx = Record.Exception(() => vm.ApplyTickerTagFilter("AAPL"));
        Assert.Null(postDisposeEx);
        Assert.Equal(QuickFilterState.Disposed, vm.TickerTagFilter.State);
    }

    [Fact]
    public async Task EscapeAndEmptyString_CancelInFlightSearchAndRestoreAllSymbolsImmediately()
    {
        var searchEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var searchCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshot = BuildSampleSnapshot();
        bool gateEnabled = false;

        var provider = new ControlledSnapshotProvider(async (_, ct) =>
        {
            if (!Volatile.Read(ref gateEnabled))
            {
                return snapshot;
            }

            searchEntered.TrySetResult();
            using var reg = ct.Register(() => searchCanceled.TrySetResult());
            var neverCompletes = new TaskCompletionSource<MetadataSearchSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using (ct.Register(() => neverCompletes.TrySetCanceled(ct)))
            {
                return await neverCompletes.Task;
            }
        });

        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            Volatile.Write(ref gateEnabled, true);
            vm.TickerTagFilter.FilterText = "NVDA";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));

            await searchEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Searching, vm.TickerTagFilter.State);

            // Simulate Escape key immediate clear (0 ms)
            vm.TickerTagFilter.ClearFilterImmediate();

            await searchCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(string.Empty, vm.TickerTagFilter.FilterText);
            Assert.False(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.Equal(QuickFilterOutcome.None, vm.TickerTagFilter.Outcome);
            Assert.Equal(3, vm.DisplayItems.Count);
        }
    }

    [Fact]
    public async Task SnapshotProviderException_AlwaysResetsIsSearchingAndStateToIdle()
    {
        var snapshot = BuildSampleSnapshot();
        bool shouldThrow = false;
        var provider = new ControlledSnapshotProvider((_, _) =>
        {
            if (Volatile.Read(ref shouldThrow))
            {
                throw new InvalidOperationException("Simulated snapshot failure");
            }

            return Task.FromResult(snapshot);
        });

        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            await RunQueryAsync(vm, clock, "NVDA");
            var previous = Assert.Single(vm.DisplayItems);
            Assert.Equal("NVDA", previous.Symbol);

            Volatile.Write(ref shouldThrow, true);
            await RunQueryAsync(vm, clock, "AAPL");

            Assert.False(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.Equal(QuickFilterOutcome.Failed, vm.TickerTagFilter.Outcome);
            Assert.Same(previous, Assert.Single(vm.DisplayItems));
            Assert.Contains("Previous results", vm.TickerTagFilter.StatusText, StringComparison.Ordinal);
            Assert.DoesNotContain("Simulated snapshot failure", vm.TickerTagFilter.StatusText, StringComparison.Ordinal);
            vm.TickerTagFilter.ClearFilterImmediate();
            Assert.Equal(QuickFilterOutcome.None, vm.TickerTagFilter.Outcome);
            Assert.Equal(3, vm.DisplayItems.Count);
        }
    }

    private static async Task RunQueryAsync(TickerListViewModel vm, ManualTimeProvider clock, string query)
    {
        vm.TickerTagFilter.FilterText = query;
        Assert.Equal(QuickFilterOutcome.None, vm.TickerTagFilter.Outcome);
        await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromMilliseconds(200));
        await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ApplyFailureBeforePublicationKeepsAcceptedRowsAndSymbolsAndEndsBusy()
    {
        var snapshot = BuildSampleSnapshot();
        TaskCompletionSource<MetadataSearchSnapshot>? retry = null;
        var provider = new ControlledSnapshotProvider((_, _) => retry?.Task ?? Task.FromResult(snapshot));
        var logger = new Mock<ILogger<TickerListViewModel>>();
        bool throwOnProjection = false;
        logger.Setup(m => m.Log(LogLevel.Debug, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((value, _) => value.ToString()!.StartsWith("Applying filter for node:", StringComparison.Ordinal)),
            It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(new InvocationAction(_ =>
            {
                if (!throwOnProjection) return;
                throwOnProjection = false;
                throw new InvalidOperationException("synthetic failure inside ApplyFilterCore before publishing rows");
            }));
        var (vm, clock, _, _) = CreateViewModel(provider, logger: logger.Object);
        using (vm)
        {
            await RunQueryAsync(vm, clock, "NVDA");
            var original = Assert.Single(vm.DisplayItems);
            throwOnProjection = true;

            await RunQueryAsync(vm, clock, "AAPL");

            Assert.False(throwOnProjection); // The failure reached the real apply path, not the metadata provider.
            Assert.False(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.Equal(QuickFilterOutcome.Failed, vm.TickerTagFilter.Outcome);
            Assert.Same(original, Assert.Single(vm.DisplayItems));
            Assert.Equal(new[] { "NVDA" }, vm.AvailableTickers);
            retry = new TaskCompletionSource<MetadataSearchSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.RefreshNodes();
            try
            {
                // Refresh immediately projects the retained filter while the replacement query is still held.
                Assert.Same(original, Assert.Single(vm.DisplayItems));
                Assert.Equal(new[] { "NVDA" }, vm.AvailableTickers);
            }
            finally { retry.TrySetResult(snapshot); }
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("AAPL", Assert.Single(vm.DisplayItems).Symbol);
        }
    }

    [Fact]
    public async Task ObserverFailureAfterCommitDoesNotRollBackOrMislabelPublishedRows()
    {
        var (vm, clock, _, _) = CreateViewModel(new ControlledSnapshotProvider(BuildSampleSnapshot()));
        using (vm)
        {
            await RunQueryAsync(vm, clock, "NVDA");
            int thrown = 0;
            bool publishedAtomically = false;
            vm.AvailableTickers.CollectionChanged += (_, _) =>
            {
                if (Interlocked.Increment(ref thrown) != 1) return;
                publishedAtomically = vm.AvailableTickers.SequenceEqual(new[] { "AAPL" }) &&
                    vm.DisplayItems.Select(row => row.Symbol).SequenceEqual(new[] { "AAPL" });
                throw new InvalidOperationException("synthetic observer failure after the two collections committed");
            };

            await RunQueryAsync(vm, clock, "AAPL");

            Assert.True(publishedAtomically);
            Assert.Equal(1, thrown);
            Assert.Equal("AAPL", Assert.Single(vm.DisplayItems).Symbol);
            Assert.Equal("AAPL", Assert.Single(vm.AvailableTickers));
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.Equal(QuickFilterOutcome.Matches, vm.TickerTagFilter.Outcome);
            Assert.False(vm.TickerTagFilter.HasStatusText);
            Assert.False(vm.TickerTagFilter.IsSearching);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TerminalSearchingNotificationCannotOverwriteReentrantClearOrNewQuery(bool replace)
    {
        var snapshot = BuildSampleSnapshot();
        bool fail = false;
        var provider = new ControlledSnapshotProvider((_, _) =>
            Volatile.Read(ref fail) ? Task.FromException<MetadataSearchSnapshot>(new IOException("synthetic earlier query failure")) : Task.FromResult(snapshot));
        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            await RunQueryAsync(vm, clock, "JPM");
            bool notified = false;
            vm.TickerTagFilter.PropertyChanged += (_, e) =>
            {
                if (notified || e.PropertyName != nameof(vm.TickerTagFilter.IsSearching) || vm.TickerTagFilter.IsSearching)
                    return;
                notified = true;
                Volatile.Write(ref fail, false);
                if (replace) vm.TickerTagFilter.FilterText = "NVDA";
                else vm.TickerTagFilter.ClearFilterImmediate();
            };
            Volatile.Write(ref fail, true);
            vm.TickerTagFilter.FilterText = "AAPL";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            Task old = vm.ActiveQuickFilterTask;
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await old.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(notified);
            Assert.Equal(QuickFilterOutcome.None, vm.TickerTagFilter.Outcome);
            Assert.Equal(replace ? QuickFilterState.Debouncing : QuickFilterState.Idle, vm.TickerTagFilter.State);
            if (!replace)
            {
                Assert.Equal(string.Empty, vm.TickerTagFilter.FilterText);
                Assert.Equal(3, vm.DisplayItems.Count);
                return;
            }

            Assert.Equal("NVDA", vm.TickerTagFilter.FilterText);
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.Equal(QuickFilterOutcome.Matches, vm.TickerTagFilter.Outcome);
            Assert.Equal("NVDA", Assert.Single(vm.DisplayItems).Symbol);
        }
    }

    [Fact]
    public async Task StreamFailureAfterAPartialChunkRetainsAcceptedRows()
    {
        var compact = BuildSampleSnapshot(MetadataLongTextMode.CompactEvicted);
        bool fail = false;
        bool deliveredPartialMatch = false;
        var provider = new ControlledSnapshotProvider(compact, async (symbols, onChunk, ct) =>
        {
            if (!Volatile.Read(ref fail)) return;
            Assert.Contains("AAPL", symbols);
            var part = new Dictionary<string, TickerLongTextProjection> { ["AAPL"] =
                new(LongBusinessSummary: "PartialTarget business", Reminder: null, NotesCache: null) };
            await onChunk(part, ct);
            deliveredPartialMatch = true;
            throw new IOException("synthetic stream detail that must not reach the notice");
        });
        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            vm.TickerTagFilter.Scope = QuickFilterScope.Extended;
            await RunQueryAsync(vm, clock, "NVDA");
            var previous = Assert.Single(vm.DisplayItems);
            Assert.Equal("NVDA", previous.Symbol);
            Volatile.Write(ref fail, true);

            await RunQueryAsync(vm, clock, "PartialTarget");

            Assert.True(deliveredPartialMatch);
            Assert.True(provider.StreamCallCount > 0);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.Equal(QuickFilterOutcome.Failed, vm.TickerTagFilter.Outcome);
            Assert.Same(previous, Assert.Single(vm.DisplayItems));
            Assert.DoesNotContain("synthetic stream detail", vm.TickerTagFilter.StatusText, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("AAPL")]
    [InlineData("NothingInTheUniverse")]
    public async Task ACurrentSuccessfulSearchWithNoDisplayedRowsIsNoMatches(string query)
    {
        var profile = new WatchlistProfile(Guid.NewGuid(), "NVDA only", IndicatorColor.Gray, false,
            new[] { new WatchlistItem("NVDA", BaseUtc) });
        var (vm, clock, _, _) = CreateViewModel(new ControlledSnapshotProvider(BuildSampleSnapshot()), watchlists: new[] { profile });
        using (vm)
        {
            vm.SelectedNode = new WatchlistNode(profile);
            await RunQueryAsync(vm, clock, query);
            Assert.Empty(vm.DisplayItems);
            Assert.Equal(QuickFilterOutcome.NoMatches, vm.TickerTagFilter.Outcome);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParserLimitIsRejectedAndNotNoMatchesEvenWhenEvaluationFails(bool providerFails)
    {
        var snapshot = BuildSampleSnapshot();
        bool fail = false;
        var provider = new ControlledSnapshotProvider((_, _) =>
            Volatile.Read(ref fail) ? Task.FromException<MetadataSearchSnapshot>(new IOException("synthetic")) : Task.FromResult(snapshot));
        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            await RunQueryAsync(vm, clock, "NVDA");
            Volatile.Write(ref fail, providerFails);

            await RunQueryAsync(vm, clock, new string('a', TickerSearchTextNormalizer.MaxTokenLength + 1));

            Assert.Equal(QuickFilterOutcome.QueryRejected, vm.TickerTagFilter.Outcome);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.True(vm.TickerTagFilter.IsQueryLimitExceeded);
            Assert.Equal(providerFails ? new[] { "NVDA" } : Array.Empty<string>(), vm.DisplayItems.Select(i => i.Symbol));
            vm.TickerTagFilter.FilterText = "";
            Assert.False(vm.TickerTagFilter.IsQueryLimitExceeded);
            Assert.Equal(QuickFilterOutcome.None, vm.TickerTagFilter.Outcome);
            Assert.Equal(3, vm.DisplayItems.Count);
        }
    }

    [Fact]
    public async Task OldFailureAfterNewSuccessCannotReplaceTheAcceptedOutcomeOrRows()
    {
        var snapshot = BuildSampleSnapshot();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int ownerCalls = 0;
        bool started = false;
        var provider = new ControlledSnapshotProvider(async (_, _) =>
        {
            if (!Volatile.Read(ref started) || Interlocked.Increment(ref ownerCalls) != 1) return snapshot;
            entered.TrySetResult();
            await release.Task;
            throw new IOException("stale test failure");
        });
        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            Volatile.Write(ref started, true);
            vm.TickerTagFilter.FilterText = "AAPL";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var old = vm.ActiveQuickFilterTask;
            try
            {
                await RunQueryAsync(vm, clock, "NVDA");
                Assert.Equal(QuickFilterOutcome.Matches, vm.TickerTagFilter.Outcome);
            }
            finally { release.TrySetResult(); }
            await old.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(QuickFilterOutcome.Matches, vm.TickerTagFilter.Outcome);
            Assert.Equal("NVDA", Assert.Single(vm.DisplayItems).Symbol);
            Assert.False(vm.TickerTagFilter.IsSearching);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuedOldCompletionCannotWriteRowsOrClearNewSearchingState(bool oldThrows)
    {
        var fresh = BuildSampleSnapshot();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int searchCalls = 0;
        bool started = false;
        var provider = new ControlledSnapshotProvider(async (_, _) =>
        {
            if (!Volatile.Read(ref started)) return fresh;
            if (Interlocked.Increment(ref searchCalls) == 1)
                return oldThrows ? throw new IOException("queued old failure") : fresh;
            entered.TrySetResult();
            await release.Task;
            return fresh;
        });
        var dispatcher = new QueuedDispatcherService();
        var (vm, clock, _, _) = CreateViewModel(provider, dispatcher: dispatcher);
        using (vm)
        {
            dispatcher.RunAll();
            var previous = vm.DisplayItems.ToArray();
            Assert.Equal(3, previous.Length);
            Volatile.Write(ref started, true);
            await RunQueryAsync(vm, clock, "AAPL");
            Assert.True(dispatcher.PendingCount >= 2); // Old Searching and terminal presentation are queued.

            vm.TickerTagFilter.FilterText = "NVDA";
            vm.TickerTagFilter.Scope = QuickFilterScope.Extended; // Immediate current request while the old callbacks remain queued.
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                Assert.True(vm.TickerTagFilter.IsSearching);
                dispatcher.RunAll();
                Assert.Equal(QuickFilterState.Searching, vm.TickerTagFilter.State);
                Assert.True(vm.TickerTagFilter.IsSearching);
                Assert.Equal(QuickFilterOutcome.None, vm.TickerTagFilter.Outcome);
                Assert.Equal(previous, vm.DisplayItems);
            }
            finally { release.TrySetResult(); }

            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
            dispatcher.RunAll();
            Assert.Equal("NVDA", Assert.Single(vm.DisplayItems).Symbol);
            Assert.Equal(QuickFilterOutcome.Matches, vm.TickerTagFilter.Outcome);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AlreadyQueuedFailureCannotPublishAfterClearOrDispose(bool dispose)
    {
        var snapshot = BuildSampleSnapshot();
        bool fail = false;
        var provider = new ControlledSnapshotProvider((_, _) =>
            Volatile.Read(ref fail) ? Task.FromException<MetadataSearchSnapshot>(new IOException("old queued failure")) : Task.FromResult(snapshot));
        var dispatcher = new QueuedDispatcherService();
        var (vm, clock, _, _) = CreateViewModel(provider, dispatcher: dispatcher);
        using (vm)
        {
            dispatcher.RunAll();
            Volatile.Write(ref fail, true);
            await RunQueryAsync(vm, clock, "AAPL");
            Assert.True(dispatcher.PendingCount >= 2);

            if (dispose) vm.Dispose();
            else vm.TickerTagFilter.ClearFilterImmediate();
            var rows = vm.DisplayItems.ToArray();
            dispatcher.RunAll();

            Assert.Equal(rows, vm.DisplayItems);
            Assert.Equal(QuickFilterOutcome.None, vm.TickerTagFilter.Outcome);
            Assert.Equal(dispose ? QuickFilterState.Disposed : QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.False(vm.TickerTagFilter.IsSearching);
        }
    }

    [Fact]
    public async Task NodeRefreshRetiresThePreviousFailureAndReevaluatesCurrentText()
    {
        var snapshot = BuildSampleSnapshot();
        bool fail = false;
        var provider = new ControlledSnapshotProvider((_, _) =>
            Volatile.Read(ref fail) ? Task.FromException<MetadataSearchSnapshot>(new IOException("first failure")) : Task.FromResult(snapshot));
        var wl = new WatchlistProfile(Guid.NewGuid(), "Refreshed", IndicatorColor.Gray, false, new[] { new WatchlistItem("NVDA", BaseUtc) });
        var (vm, clock, _, _) = CreateViewModel(provider, watchlists: new[] { wl });
        using (vm)
        {
            var detached = new WatchlistNode(wl);
            vm.SelectedNode = detached;
            Volatile.Write(ref fail, true);
            await RunQueryAsync(vm, clock, "NVDA");
            Assert.Equal(QuickFilterOutcome.Failed, vm.TickerTagFilter.Outcome);

            int beforeRefresh = provider.CallCount;
            Volatile.Write(ref fail, false);
            vm.RefreshNodes();
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Same(detached, vm.SelectedNode); // Node equality preserves the ID-equivalent current instance.
            Assert.Equal(wl.Id, vm.SelectedNode!.Id);
            Assert.Equal(beforeRefresh + 1, provider.CallCount);
            Assert.Equal("NVDA", Assert.Single(vm.DisplayItems).Symbol);
            Assert.Equal(QuickFilterOutcome.Matches, vm.TickerTagFilter.Outcome);
        }
    }

    [Fact]
    public async Task SelectedNodeSwitchWhileSearching_DiscardsStaleResultAndEvaluatesNewNode()
    {
        // Stale first search returns a snapshot where only JPM (outside TechOnly) matches "TargetToken";
        // second search for TechOnly returns a snapshot where AAPL matches "TargetToken".
        var baseSnapshot = BuildSampleSnapshot();
        var staleRecords = new Dictionary<string, TickerSearchRecord>(baseSnapshot.RecordsBySymbol, StringComparer.OrdinalIgnoreCase);
        staleRecords["JPM"] = staleRecords["JPM"] with { ShortName = "TargetToken Bank" };
        var staleSnapshot = new MetadataSearchSnapshot(
            staleRecords,
            baseSnapshot.RegisteredTags,
            baseSnapshot.TagToSymbols,
            baseSnapshot.SymbolToTags,
            baseSnapshot.UnreadableSymbols,
            baseSnapshot.Diagnostics);

        var freshRecords = new Dictionary<string, TickerSearchRecord>(baseSnapshot.RecordsBySymbol, StringComparer.OrdinalIgnoreCase);
        freshRecords["AAPL"] = freshRecords["AAPL"] with { ShortName = "TargetToken Devices" };
        var freshSnapshot = new MetadataSearchSnapshot(
            freshRecords,
            baseSnapshot.RegisteredTags,
            baseSnapshot.TagToSymbols,
            baseSnapshot.SymbolToTags,
            baseSnapshot.UnreadableSymbols,
            baseSnapshot.Diagnostics);

        var firstSearchEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstSearch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int searchInvocation = 0;
        bool gateEnabled = false;

        var provider = new ControlledSnapshotProvider(async (_, ct) =>
        {
            if (!Volatile.Read(ref gateEnabled))
            {
                return baseSnapshot;
            }

            int idx = Interlocked.Increment(ref searchInvocation);
            if (idx == 1)
            {
                firstSearchEntered.TrySetResult();
                await releaseFirstSearch.Task;
                return staleSnapshot;
            }

            ct.ThrowIfCancellationRequested();
            return freshSnapshot;
        });

        var techWatchlist = new WatchlistProfile(
            Guid.NewGuid(),
            "TechOnly",
            IndicatorColor.FromRgb(0, 122, 204),
            false,
            new List<WatchlistItem>
            {
                new("AAPL", DateTimeOffset.UtcNow),
                new("NVDA", DateTimeOffset.UtcNow)
            });

        var (vm, clock, _, _) = CreateViewModel(provider, watchlists: new[] { techWatchlist });
        using (vm)
        {
            Volatile.Write(ref gateEnabled, true);
            vm.TickerTagFilter.FilterText = "TargetToken";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));

            await firstSearchEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task staleTask = vm.ActiveQuickFilterTask;

            // Switch SelectedNode while first search is still blocked -> triggers 0 ms re-evaluation for new node
            var watchlistNode = new WatchlistNode(techWatchlist);
            vm.SelectedNode = watchlistNode;

            Task newTask = vm.ActiveQuickFilterTask;
            await newTask.WaitAsync(TimeSpan.FromSeconds(5));

            // Release the stale first search (which matched only JPM) and ensure it does not overwrite AAPL
            releaseFirstSearch.TrySetResult();
            await staleTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Same(watchlistNode, vm.SelectedNode);
            Assert.False(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.Equal(QuickFilterOutcome.Matches, vm.TickerTagFilter.Outcome);
            Assert.Equal(new[] { "AAPL" }, vm.DisplayItems.Select(i => i.Symbol).ToArray());
        }
    }

    [Fact]
    public async Task TickerDataRefreshedMessage_CancelsInFlightSearchAndReEvaluates()
    {
        var snapshot = BuildSampleSnapshot();
        var firstSearchEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstSearchCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int searchInvocation = 0;
        bool gateEnabled = false;

        var provider = new ControlledSnapshotProvider(async (_, ct) =>
        {
            if (!Volatile.Read(ref gateEnabled))
            {
                return snapshot;
            }

            int idx = Interlocked.Increment(ref searchInvocation);
            if (idx == 1)
            {
                firstSearchEntered.TrySetResult();
                var waitTcs = new TaskCompletionSource<MetadataSearchSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                await using (ct.Register(() =>
                {
                    firstSearchCanceled.TrySetResult();
                    waitTcs.TrySetCanceled(ct);
                }))
                {
                    return await waitTcs.Task;
                }
            }

            ct.ThrowIfCancellationRequested();
            return snapshot;
        });

        var (vm, clock, messenger, _) = CreateViewModel(provider);
        using (vm)
        {
            Volatile.Write(ref gateEnabled, true);
            vm.TickerTagFilter.FilterText = "AAPL";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));

            await firstSearchEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Send TickerDataRefreshedMessage while first search is in-flight -> cancels & re-evaluates at 0 ms
            messenger.Send(new TickerDataRefreshedMessage("AAPL"));

            await firstSearchCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(2, Volatile.Read(ref searchInvocation));
            Assert.False(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
            Assert.Equal(new[] { "AAPL" }, vm.DisplayItems.Select(i => i.Symbol).ToArray());
        }
    }

    [Fact]
    public async Task BasicVsExtendedScope_EmptyToggleIsNoOp_NonEmptyReSearchesAt0msAndMatchesLongBusinessSummaryOnlyInExtended()
    {
        var provider = new ControlledSnapshotProvider(BuildSampleSnapshot());
        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            // 1. Empty FilterText: toggling Scope must be a complete No-op (zero snapshot calls)
            int callsBeforeEmptyToggle = provider.CallCount;
            vm.TickerTagFilter.IsExtendedScope = true;
            Assert.Equal(QuickFilterScope.Extended, vm.TickerTagFilter.Scope);
            Assert.Equal(callsBeforeEmptyToggle, provider.CallCount);
            Assert.False(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);

            vm.TickerTagFilter.IsExtendedScope = false;
            Assert.Equal(QuickFilterScope.Basic, vm.TickerTagFilter.Scope);
            Assert.Equal(callsBeforeEmptyToggle, provider.CallCount);

            // 2. Search for "photonic" (exists ONLY in NVDA's LongBusinessSummary) under Basic scope -> 0 matches
            vm.TickerTagFilter.FilterText = "photonic";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Empty(vm.DisplayItems);
            Assert.False(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);

            // 3. Toggle to Extended with non-empty text -> re-searches immediately at 0 ms (no clock.Advance) -> matches NVDA
            int callsBeforeScopeToggle = provider.CallCount;
            vm.TickerTagFilter.IsExtendedScope = true;
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(callsBeforeScopeToggle + 1, provider.CallCount);
            Assert.Equal(new[] { "NVDA" }, vm.DisplayItems.Select(i => i.Symbol).ToArray());
            Assert.False(vm.TickerTagFilter.IsSearching);
            Assert.Equal(QuickFilterState.Idle, vm.TickerTagFilter.State);
        }
    }

    [Fact]
    public async Task ExtendedScope_WithCompactEvictedSnapshot_StreamsLongTextChunksAndMatchesBusinessSummary()
    {
        var compactSnapshot = BuildSampleSnapshot(MetadataLongTextMode.CompactEvicted);
        var provider = new ControlledSnapshotProvider(
            compactSnapshot,
            streamHandler: async (symbols, onChunkAsync, ct) =>
            {
                var chunk = new Dictionary<string, TickerLongTextProjection>(StringComparer.OrdinalIgnoreCase);
                foreach (string sym in symbols)
                {
                    if (string.Equals(sym, "NVDA", StringComparison.OrdinalIgnoreCase))
                    {
                        chunk[sym] = new TickerLongTextProjection(
                            LongBusinessSummary: "Builds accelerated computing GPUs and photonic datacenter interconnects.",
                            Reminder: "Blackwell rack ramp",
                            NotesCache: "Datacenter demand catalyst");
                    }
                    else
                    {
                        chunk[sym] = new TickerLongTextProjection(null, null, null);
                    }
                }

                await onChunkAsync(chunk, ct);
            });

        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            // Basic mode does NOT stream long text
            vm.TickerTagFilter.FilterText = "photonic";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Empty(vm.DisplayItems);
            Assert.Equal(0, provider.StreamCallCount);

            // Extended mode streams long text chunks and matches NVDA
            vm.TickerTagFilter.IsExtendedScope = true;
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(1, provider.StreamCallCount);
            Assert.Equal(new[] { "NVDA" }, vm.DisplayItems.Select(i => i.Symbol).ToArray());
        }
    }

    [Fact]
    public async Task UnsavedLiveTagEditOnHiddenDirtyRow_RemovesGhostTagMatchesNewTagAndSupportsCrossFieldAnd()
    {
        var provider = new ControlledSnapshotProvider(BuildSampleSnapshot());
        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            // Grab NVDA row from cache while visible, then hide it via a filter on AAPL
            var nvdaRow = vm.DisplayItems.Single(i => i.Symbol == "NVDA");
            vm.TickerTagFilter.FilterText = "AAPL";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new[] { "AAPL" }, vm.DisplayItems.Select(i => i.Symbol).ToArray());

            // Edit the hidden NVDA row's tag (replacing "AI, Growth" with "CustomQuantum")
            nvdaRow.Tag = "CustomQuantum";

            // Old snapshot tag "AI" must NOT ghost-match NVDA
            vm.TickerTagFilter.FilterText = "AI";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(vm.DisplayItems);

            // New unsaved live tag "CustomQuantum" + ShortName "NVIDIA" cross-field AND must match NVDA
            vm.TickerTagFilter.FilterText = "NVIDIA CustomQuantum";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new[] { "NVDA" }, vm.DisplayItems.Select(i => i.Symbol).ToArray());

            // Clearing NVDA's live tag to empty must remove all tag matches
            nvdaRow.Tag = "";
            vm.TickerTagFilter.FilterText = "CustomQuantum";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(vm.DisplayItems);
        }
    }

    [Fact]
    public void LocaleResources_EnAndJaContainAllQuickFilterKeys()
    {
        var requiredKeys = new[]
        {
            "TickerList_TickerTagFilter_Scope_Basic",
            "TickerList_TickerTagFilter_Scope_Extended",
            "TickerList_TickerTagFilter_Scope_ToolTip",
            "TickerList_TickerTagFilter_ExtendedPlaceholder",
            "TickerList_TickerTagFilter_Searching_ToolTip",
            "TickerList_TickerTagFilter_LimitExceeded_ToolTip",
            "TickerList_TickerTagFilter_Outcome_NoMatches",
            "TickerList_TickerTagFilter_Outcome_QueryRejected",
            "TickerList_TickerTagFilter_Outcome_Failed"
        };

        Assembly avaloniaAssembly = typeof(LocalizationManager).Assembly;
        foreach (string lang in new[] { "en", "ja" })
        {
            string resourceName = string.Format(LocalizationManager.LocaleResourceNameFormat, lang);
            using Stream? stream = avaloniaAssembly.GetManifestResourceStream(resourceName);
            Assert.NotNull(stream);

            using var doc = JsonDocument.Parse(stream!);
            foreach (string key in requiredKeys)
            {
                Assert.True(doc.RootElement.TryGetProperty(key, out JsonElement value), $"Missing key '{key}' in {lang}.json");
                string? text = value.GetString();
                Assert.False(string.IsNullOrWhiteSpace(text), $"Empty value for '{key}' in {lang}.json");
            }
        }
    }

    [Fact]
    public async Task QueryLimitExceeded_CapturesAllFourParseLimits_AndResetsOnValidEmptyWhitespaceBomZwspClearAndDispose()
    {
        var provider = new ControlledSnapshotProvider(BuildSampleSnapshot());
        var (vm, _, _, _) = CreateViewModel(provider);

        try
        {
            // 1. Raw length > 512 (LimitExceeded)
            vm.TickerTagFilter.FilterText = new string('a', 513);
            Assert.True(vm.TickerTagFilter.IsQueryLimitExceeded);

            // Reset via valid input
            vm.TickerTagFilter.FilterText = "AAPL";
            Assert.False(vm.TickerTagFilter.IsQueryLimitExceeded);

            // 2. Normalized length > 256 (InvalidArgument; e.g., 257 fullwidth 'Ａ' -> 257 ASCII 'A' after NFKC, or 257 chars <= 512 raw)
            vm.TickerTagFilter.FilterText = string.Join(' ', Enumerable.Range(0, 6).Select(i => new string((char)('a' + i), 45)));
            Assert.True(vm.TickerTagFilter.IsQueryLimitExceeded);

            // Reset via whitespace
            vm.TickerTagFilter.FilterText = "   \t ";
            Assert.False(vm.TickerTagFilter.IsQueryLimitExceeded);

            // 3. Single token length > 64 (InvalidArgument)
            vm.TickerTagFilter.FilterText = new string('x', 65);
            Assert.True(vm.TickerTagFilter.IsQueryLimitExceeded);

            // Reset via BOM + ZWSP-only input (not IsNullOrWhiteSpace in .NET, normalizes to empty)
            vm.TickerTagFilter.FilterText = "\uFEFF\u200B  \u200B";
            Assert.False(vm.TickerTagFilter.IsQueryLimitExceeded);

            // 4. Unique token count > 10 (LimitExceeded)
            vm.TickerTagFilter.FilterText = "t1 t2 t3 t4 t5 t6 t7 t8 t9 t10 t11";
            Assert.True(vm.TickerTagFilter.IsQueryLimitExceeded);

            // Reset via ClearFilterImmediate
            vm.TickerTagFilter.ClearFilterImmediate();
            Assert.False(vm.TickerTagFilter.IsQueryLimitExceeded);

            // Re-trigger over-limit and verify Dispose resets it
            vm.TickerTagFilter.FilterText = new string('z', 65);
            Assert.True(vm.TickerTagFilter.IsQueryLimitExceeded);
        }
        finally
        {
            vm.Dispose();
        }

        await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.TickerTagFilter.IsQueryLimitExceeded);
    }

    [Fact]
    public async Task UnsavedLiveTagEdit_WithSemicolonAndCommaDelimiters_MatchesIndividualTags()
    {
        var provider = new ControlledSnapshotProvider(BuildSampleSnapshot());
        var (vm, clock, _, _) = CreateViewModel(provider);
        using (vm)
        {
            var nvdaRow = vm.DisplayItems.Single(i => i.Symbol == "NVDA");
            nvdaRow.Tag = "AlphaTag; BetaTag, GammaTag";

            vm.TickerTagFilter.FilterText = "BetaTag";
            await clock.TimerArmed.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await vm.ActiveQuickFilterTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(new[] { "NVDA" }, vm.DisplayItems.Select(i => i.Symbol).ToArray());
        }
    }
}
