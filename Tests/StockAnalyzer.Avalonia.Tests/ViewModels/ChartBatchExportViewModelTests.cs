using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class ChartBatchExportViewModelTests : IDisposable
{
    private readonly string _tempRoot;

    public ChartBatchExportViewModelTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"sa_av_batch_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public async Task StartBatchAsync_ForbiddenRootOverlap_RefusesWithoutFallback()
    {
        string dailyDir = Path.Combine(_tempRoot, "Data", "Daily");
        string metadataDir = Path.Combine(_tempRoot, "Data", "Metadata");
        Directory.CreateDirectory(dailyDir);
        Directory.CreateDirectory(metadataDir);

        var settings = new MarketDataSettings
        {
            DailyDataPath = dailyDir,
            MetadataPath = metadataDir,
        };

        int gatewayFactoryCalls = 0;
        var gateway = CreateMockGateway(new[] { "AAPL" });
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);

        foreach (string forbiddenTarget in new[] { dailyDir, Path.Combine(dailyDir, "nested"), Path.Combine(_tempRoot, "Data"), metadataDir })
        {
            using var vm = new ChartBatchExportViewModel(
                gateway: gateway.Object,
                resourceBudget: budget,
                appearanceSource: new FakeAppearanceSource(),
                marketDataSettings: settings,
                writeGatewayFactory: dir =>
                {
                    gatewayFactoryCalls++;
                    return new FileChartExportWriteGateway(dir);
                },
                initialSymbol: "AAPL",
                initialSaveDirectory: forbiddenTarget);

            await vm.StartBatchCommand.ExecuteAsync(null);

            Assert.True(vm.HasError);
            Assert.False(vm.IsRunning);
            Assert.Equal(forbiddenTarget, vm.SaveDirectory); // Zero fallback to another path.
            Assert.Equal(0, gatewayFactoryCalls);
            Assert.Equal(0L, budget.CurrentReservedBytes);
        }

        Assert.Empty(Directory.GetFiles(dailyDir));
        Assert.False(Directory.Exists(Path.Combine(dailyDir, "nested")));
    }

    [Fact]
    public async Task StartBatchAsync_EmptyOrFilePath_RefusesWithoutFallback()
    {
        var gateway = CreateMockGateway(new[] { "AAPL" });
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        int gatewayFactoryCalls = 0;

        using var vmEmpty = new ChartBatchExportViewModel(
            gateway: gateway.Object,
            resourceBudget: budget,
            appearanceSource: new FakeAppearanceSource(),
            writeGatewayFactory: dir =>
            {
                gatewayFactoryCalls++;
                return new FileChartExportWriteGateway(dir);
            },
            initialSymbol: "AAPL",
            initialSaveDirectory: string.Empty);
        await vmEmpty.StartBatchCommand.ExecuteAsync(null);
        Assert.True(vmEmpty.HasError);
        Assert.Equal(0, gatewayFactoryCalls);

        string existingFile = Path.Combine(_tempRoot, "not_a_dir.txt");
        File.WriteAllText(existingFile, "occupied");
        using var vmFile = new ChartBatchExportViewModel(
            gateway: gateway.Object,
            resourceBudget: budget,
            appearanceSource: new FakeAppearanceSource(),
            writeGatewayFactory: dir =>
            {
                gatewayFactoryCalls++;
                return new FileChartExportWriteGateway(dir);
            },
            initialSymbol: "AAPL",
            initialSaveDirectory: existingFile);
        await vmFile.StartBatchCommand.ExecuteAsync(null);
        Assert.True(vmFile.HasError);
        Assert.Equal(existingFile, vmFile.SaveDirectory);
        Assert.Equal(0, gatewayFactoryCalls);
    }

    [Fact]
    public async Task StartBatchAsync_DimensionsExceeding1920x1200_RefusesWithoutFallback()
    {
        string outDir = Path.Combine(_tempRoot, "bounds_out");
        var gateway = CreateMockGateway(new[] { "AAPL" });
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        int gatewayFactoryCalls = 0;

        using var vm = new ChartBatchExportViewModel(
            gateway: gateway.Object,
            resourceBudget: budget,
            appearanceSource: new FakeAppearanceSource(),
            writeGatewayFactory: dir =>
            {
                gatewayFactoryCalls++;
                return new FileChartExportWriteGateway(dir);
            },
            initialSymbol: "AAPL",
            initialSaveDirectory: outDir);

        vm.SelectedSizePreset = vm.AvailableSizePresets.First(p => p.Preset == ChartBatchSizePreset.Custom);
        vm.CustomWidth = 1921;
        vm.CustomHeight = 1080;
        await vm.StartBatchCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
        Assert.Equal(0, gatewayFactoryCalls);

        vm.CustomWidth = 1280;
        vm.CustomHeight = 1201;
        await vm.StartBatchCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
        Assert.Equal(0, gatewayFactoryCalls);
    }

    [Fact]
    public async Task StartBatchAsync_MixedSuccessFailureAndConflictPolicies_EnforcesAccountingInvariantAndReleasesBudget()
    {
        string outDir = Path.Combine(_tempRoot, "mixed_out");
        var gateway = CreateMockGateway(new[] { "AAPL", "MSFT" });
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);

        using var vm = new ChartBatchExportViewModel(
            gateway: gateway.Object,
            resourceBudget: budget,
            appearanceSource: new FakeAppearanceSource(),
            initialSymbol: "AAPL, MISSING, MSFT",
            initialSaveDirectory: outDir);
        vm.BarCount = 40;
        vm.AllowUnregistered = true;
        vm.SelectedConflictPolicy = vm.AvailableConflictPolicies.First(p => p.Policy == ChartBatchConflictPolicy.SkipExisting);

        await vm.StartBatchCommand.ExecuteAsync(null);

        Assert.NotNull(vm.LastResult);
        Assert.False(vm.LastResult!.Aborted);
        Assert.Equal(3, vm.RequestedCount);
        Assert.Equal(2, vm.SucceededCount);
        Assert.Equal(0, vm.SkippedCount);
        Assert.Equal(1, vm.FailedCount);
        Assert.Equal(0, vm.CancelledCount);
        Assert.Equal(vm.RequestedCount, vm.SucceededCount + vm.SkippedCount + vm.FailedCount + vm.CancelledCount);
        Assert.Equal(0L, budget.CurrentReservedBytes);
        Assert.True(File.Exists(Path.Combine(outDir, "AAPL_D1.png")));
        Assert.True(File.Exists(Path.Combine(outDir, "MSFT_D1.png")));

        // Second pass with SkipExisting: 2 existing skipped, 1 missing failed.
        await vm.StartBatchCommand.ExecuteAsync(null);
        Assert.Equal(0, vm.SucceededCount);
        Assert.Equal(2, vm.SkippedCount);
        Assert.Equal(1, vm.FailedCount);
        Assert.Equal(0, vm.CancelledCount);

        // Overwrite pass: 2 overwritten, 1 missing failed.
        vm.SelectedConflictPolicy = vm.AvailableConflictPolicies.First(p => p.Policy == ChartBatchConflictPolicy.Overwrite);
        await vm.StartBatchCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.SucceededCount);
        Assert.Equal(0, vm.SkippedCount);
        Assert.Equal(1, vm.FailedCount);
        Assert.Equal(0, vm.CancelledCount);
        Assert.Equal(0L, budget.CurrentReservedBytes);
    }

    [Fact]
    public async Task StartBatchAsync_Cancellation_AbortsCleanlyAndPreservesAccountingAndBudget()
    {
        string outDir = Path.Combine(_tempRoot, "cancel_out");
        var symbols = Enumerable.Range(1, 8).Select(i => $"SYM{i}").ToArray();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);

        ChartBatchExportViewModel? vmRef = null;
        int fetchCount = 0;
        var gateway = new Mock<IReadOnlyStockAnalyzerGateway>(MockBehavior.Loose) { CallBase = true };
        gateway.Setup(g => g.GetAvailableTickersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(symbols);
        gateway.Setup(g => g.GetCandlesAsync(It.IsAny<string>(), It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(async (string sym, TimeFrame _, int count, CancellationToken ct) =>
            {
                if (Interlocked.Increment(ref fetchCount) >= 3)
                {
                    vmRef?.CancelBatch();
                    await Task.Delay(80, ct).ConfigureAwait(false);
                }

                var list = CreateSeries(sym);
                return list.Count <= count ? list : list.Skip(list.Count - count).ToArray();
            });
        gateway.Setup(g => g.GetCoverageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string sym, CancellationToken _) => new SymbolCoverage(sym, true, false, null, Array.Empty<TimeFrameCoverage>()));

        using var vm = new ChartBatchExportViewModel(
            gateway: gateway.Object,
            resourceBudget: budget,
            appearanceSource: new FakeAppearanceSource(),
            initialSymbol: string.Join(", ", symbols),
            initialSaveDirectory: outDir);
        vmRef = vm;
        vm.BarCount = 40;

        await vm.StartBatchCommand.ExecuteAsync(null);

        Assert.NotNull(vm.LastResult);
        Assert.True(vm.LastResult!.Aborted);
        Assert.Equal(8, vm.RequestedCount);
        Assert.Equal(vm.RequestedCount, vm.SucceededCount + vm.SkippedCount + vm.FailedCount + vm.CancelledCount);
        Assert.True(vm.CancelledCount > 0);
        Assert.Equal(0L, budget.CurrentReservedBytes);
    }

    [Fact]
    public async Task StartBatchAsync_WithoutInjectedDiServices_FailsWithoutFallbackInstantiation()
    {
        string outDir = Path.Combine(_tempRoot, "missing_di_out");
        var gateway = CreateMockGateway(new[] { "AAPL" });

        using var vm = new ChartBatchExportViewModel(
            gateway: gateway.Object,
            resourceBudget: null,
            appearanceSource: null,
            initialSymbol: "AAPL",
            initialSaveDirectory: outDir);

        await vm.StartBatchCommand.ExecuteAsync(null);

        Assert.True(vm.HasError);
        Assert.False(vm.IsRunning);
        Assert.Empty(Directory.GetFiles(outDir));
    }

    [Fact]
    public async Task LoadGroupsAsync_UsesInjectedDispatcherService()
    {
        var workspaceSource = new Mock<IReadOnlyWorkspaceSource>(MockBehavior.Strict);
        workspaceSource.Setup(w => w.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceSettings());
        int dispatchedCount = 0;
        var dispatcher = new Mock<IDispatcherService>(MockBehavior.Strict);
        dispatcher.Setup(d => d.Post(It.IsAny<Action>()))
            .Callback<Action>(action =>
            {
                dispatchedCount++;
                action();
            });

        using var vm = new ChartBatchExportViewModel(
            workspaceSource: workspaceSource.Object,
            dispatcherService: dispatcher.Object);

        await vm.LoadGroupsAsync();

        Assert.Equal(1, dispatchedCount);
        Assert.True(vm.HasGroups);
    }

    private static Mock<IReadOnlyStockAnalyzerGateway> CreateMockGateway(IReadOnlyList<string> symbols)
    {
        var symbolMap = symbols.ToDictionary(s => s, CreateSeries, StringComparer.OrdinalIgnoreCase);
        var mock = new Mock<IReadOnlyStockAnalyzerGateway>(MockBehavior.Loose) { CallBase = true };

        mock.Setup(g => g.GetAvailableTickersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(symbols.ToArray());

        mock.Setup(g => g.GetCandlesAsync(It.IsAny<string>(), It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string sym, TimeFrame _, int count, CancellationToken _) =>
            {
                if (!symbolMap.TryGetValue(sym, out IReadOnlyList<CandleData>? bars))
                {
                    return Array.Empty<CandleData>();
                }

                return bars.Count <= count ? bars : bars.Skip(bars.Count - count).ToArray();
            });

        mock.Setup(g => g.GetStoredTickerMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string sym, CancellationToken _) => new TickerMetadata(sym, sym, "US", "Tech", "Software", "USD"));

        mock.Setup(g => g.GetCoverageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string sym, CancellationToken _) =>
                new SymbolCoverage(sym, symbolMap.ContainsKey(sym), symbolMap.ContainsKey(sym), null, Array.Empty<TimeFrameCoverage>()));

        return mock;
    }

    private static IReadOnlyList<CandleData> CreateSeries(string seedKey)
    {
        int offset = Math.Abs(StringComparer.Ordinal.GetHashCode(seedKey) % 50);
        var start = new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var list = new List<CandleData>(60);
        DateTime d = start;
        for (int i = 0; i < 60; i++)
        {
            while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                d = d.AddDays(1);
            }

            decimal basePrice = 100m + offset + i * 0.5m;
            list.Add(new CandleData(d, basePrice, basePrice + 2m, basePrice - 1m, basePrice + 1m, 100_000L + i * 1000L));
            d = d.AddDays(1);
        }

        return list;
    }

    private sealed class FakeAppearanceSource : IReadOnlyChartAppearanceSource
    {
        private static ChartAppearanceSnapshot Snapshot => new(
            new GlobalChartSettings(),
            AppThemeMode.Light,
            ThemeColors.Light,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Array.Empty<string>());

        public Task<ChartAppearanceSnapshot> LoadSnapshotAsync(ChartAppearanceThemeRequest themeRequest = ChartAppearanceThemeRequest.Current, CancellationToken cancellationToken = default)
            => Task.FromResult(Snapshot);

        public Task<ChartAppearanceSnapshot> LoadTypedSnapshotAsync(ChartType chartType, ChartAppearanceThemeRequest themeRequest = ChartAppearanceThemeRequest.Current, CancellationToken cancellationToken = default)
            => Task.FromResult(Snapshot);
    }
}
