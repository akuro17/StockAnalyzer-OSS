using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public sealed class ChartBatchExportServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public ChartBatchExportServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"sa_core_batch_{Guid.NewGuid():N}");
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
            // Best-effort cleanup of temp test directory.
        }
    }

    [Fact]
    public void ValidateExplicitExportRoot_RejectsForbiddenOverlapAndCreatesWritableFolder()
    {
        string forbidden = Path.Combine(_tempRoot, "Data", "Daily");
        Directory.CreateDirectory(forbidden);

        // Exact match, nested subpath, and enclosing parent all overlap forbidden root and must fail.
        Assert.Throws<InvalidOperationException>(() => ChartExportPathValidator.ValidateExplicitExportRoot(forbidden, new[] { forbidden }));
        Assert.Throws<InvalidOperationException>(() => ChartExportPathValidator.ValidateExplicitExportRoot(Path.Combine(forbidden, "sub"), new[] { forbidden }));
        Assert.Throws<InvalidOperationException>(() => ChartExportPathValidator.ValidateExplicitExportRoot(Path.Combine(_tempRoot, "Data"), new[] { forbidden }));

        string existingFile = Path.Combine(_tempRoot, "existing.txt");
        File.WriteAllText(existingFile, "x");
        Assert.Throws<IOException>(() => ChartExportPathValidator.ValidateExplicitExportRoot(existingFile, new[] { forbidden }));

        string validDir = Path.Combine(_tempRoot, "Exports", "BatchA");
        string normalized = ChartExportPathValidator.ValidateExplicitExportRoot(validDir, new[] { forbidden });
        Assert.True(Directory.Exists(normalized));
        Assert.Empty(Directory.GetFiles(normalized));
    }

    [Fact]
    public void ComputeParallelism_RespectsDualCeilingAndLowMemoryBudget()
    {
        var limits = ChartBatchExportLimits.GuiDefaults;

        using var roomyBudget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1024L * 1024 * 1024);
        int roomyCap = limits.ComputeParallelism(1920, 1200, roomyBudget);
        ChartImageResourceEstimate est1200 = ChartBatchExportLimits.CreatePngBatchEstimate(1920, 1200);
        int expectedMax = (int)Math.Clamp(limits.ParallelWorkerBudgetBytes / est1200.TotalBytes, 1L, Math.Min(limits.MaxChartExportParallelism, Environment.ProcessorCount));
        Assert.Equal(expectedMax, roomyCap);

        // When coordinator effective ceiling is below 256 MiB (e.g., HostMemoryShareRatio * 0.80 * 512 MiB), cap drops accordingly.
        using var lowBudget = new ResourceBudgetCoordinator(explicitCeilingBytes: 24L * 1024 * 1024);
        int lowCap = limits.ComputeParallelism(1920, 1200, lowBudget);
        Assert.Equal(1, lowCap);
    }

    [Fact]
    public async Task ExecuteAsync_MixedSuccessAndFailure_PreservesIsolationAndAccountingInvariant()
    {
        string exportDir = ChartExportPathValidator.ValidateExplicitExportRoot(Path.Combine(_tempRoot, "out1"));
        var gateway = CreateMockGateway(new[] { "AAPL", "MSFT" });
        var writeGateway = new FileChartExportWriteGateway(exportDir);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(gateway.Object, writeGateway, budget, new FakeAppearanceSource());

        ChartBatchExportResult result = await service.ExecuteAsync(new ChartBatchExportRequest
        {
            Symbols = new[] { "AAPL", "MISSING", "MSFT" },
            TimeFrames = new[] { TimeFrame.D1 },
            BarCount = 40,
            LookbackBars = 40,
            Width = 1200,
            Height = 800,
            AllowUnregistered = true,
            ConflictPolicy = ChartBatchConflictPolicy.SkipExisting,
            ManifestMode = ChartExportManifestMode.Unique,
        });

        Assert.False(result.Aborted);
        Assert.True(result.ManifestWritten);
        Assert.Equal(3, result.Requested);
        Assert.Equal(2, result.Succeeded);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(1, result.Failed);
        Assert.Equal(0, result.Cancelled);
        Assert.Equal(result.Requested, result.Succeeded + result.Skipped + result.Failed + result.Cancelled);
        Assert.Equal(0L, budget.CurrentReservedBytes);
        Assert.True(File.Exists(Path.Combine(exportDir, "AAPL_D1.png")));
        Assert.True(File.Exists(Path.Combine(exportDir, "MSFT_D1.png")));
    }

    [Fact]
    public async Task ExecuteAsync_ConflictPolicies_SkipExisting_SkipUnchangedMerge_Overwrite()
    {
        string exportDir = ChartExportPathValidator.ValidateExplicitExportRoot(Path.Combine(_tempRoot, "out2"));
        var gateway = CreateMockGateway(new[] { "AAPL", "MSFT" });
        var writeGateway = new FileChartExportWriteGateway(exportDir);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(gateway.Object, writeGateway, budget, new FakeAppearanceSource());

        ChartBatchExportRequest baseReq = new()
        {
            Symbols = new[] { "AAPL", "MSFT" },
            TimeFrames = new[] { TimeFrame.D1 },
            BarCount = 40,
            LookbackBars = 40,
            Width = 1200,
            Height = 800,
            ConflictPolicy = ChartBatchConflictPolicy.SkipExisting,
            ManifestMode = ChartExportManifestMode.Merge,
        };

        ChartBatchExportResult first = await service.ExecuteAsync(baseReq);
        Assert.Equal(2, first.Succeeded);

        ChartBatchExportResult secondSkip = await service.ExecuteAsync(baseReq);
        Assert.Equal(0, secondSkip.Succeeded);
        Assert.Equal(2, secondSkip.Skipped);

        ChartBatchExportResult thirdUnchanged = await service.ExecuteAsync(baseReq with
        {
            ConflictPolicy = ChartBatchConflictPolicy.SkipUnchangedMerge,
            ManifestMode = ChartExportManifestMode.Merge,
        });
        Assert.Equal(0, thirdUnchanged.Succeeded);
        Assert.Equal(2, thirdUnchanged.Skipped);

        ChartBatchExportResult fourthOverwrite = await service.ExecuteAsync(baseReq with
        {
            ConflictPolicy = ChartBatchConflictPolicy.Overwrite,
        });
        Assert.Equal(2, fourthOverwrite.Succeeded);
        Assert.Equal(0, fourthOverwrite.Skipped);
        Assert.Equal(0L, budget.CurrentReservedBytes);
    }

    [Fact]
    public async Task ExecuteAsync_Cancellation_AbortsCleanlyAndReleasesBudget()
    {
        string exportDir = ChartExportPathValidator.ValidateExplicitExportRoot(Path.Combine(_tempRoot, "out_cancel"));
        var symbols = Enumerable.Range(1, 10).Select(i => $"SYM{i}").ToArray();
        var gateway = CreateMockGateway(symbols, perCallDelayMs: 60);
        var writeGateway = new FileChartExportWriteGateway(exportDir);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(gateway.Object, writeGateway, budget, new FakeAppearanceSource());

        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<ChartBatchProgress>(p =>
        {
            if (p.CompletedUnits >= 1)
            {
                cts.Cancel();
            }
        });

        ChartBatchExportResult result = await service.ExecuteAsync(new ChartBatchExportRequest
        {
            Symbols = symbols,
            TimeFrames = new[] { TimeFrame.D1 },
            BarCount = 40,
            LookbackBars = 40,
            Width = 1200,
            Height = 800,
            MaxParallelismOverride = 1,
            ConflictPolicy = ChartBatchConflictPolicy.SkipExisting,
            ManifestMode = ChartExportManifestMode.Unique,
        }, progress, cts.Token);

        Assert.True(result.Aborted);
        Assert.Equal(10, result.Requested);
        Assert.True(result.Cancelled > 0);
        Assert.Equal(result.Requested, result.Succeeded + result.Skipped + result.Failed + result.Cancelled);
        Assert.Equal(0L, budget.CurrentReservedBytes);
    }

    [Fact]
    public async Task ExecuteAsync_ComparisonSeries_SameAxisNormalized_Succeeds()
    {
        string exportDir = ChartExportPathValidator.ValidateExplicitExportRoot(Path.Combine(_tempRoot, "out_cmp"));
        var gateway = CreateMockGateway(new[] { "AAPL", "MSFT" });
        var writeGateway = new FileChartExportWriteGateway(exportDir);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(gateway.Object, writeGateway, budget, new FakeAppearanceSource());

        ChartBatchExportResult result = await service.ExecuteAsync(new ChartBatchExportRequest
        {
            ComparisonSeries = new[]
            {
                new ChartBatchComparisonSeriesItem("AAPL", ChartType.Candlestick),
                new ChartBatchComparisonSeriesItem("MSFT", ChartType.Line),
            },
            TimeFrames = new[] { TimeFrame.D1 },
            BarCount = 40,
            LookbackBars = 40,
            Width = 1200,
            Height = 800,
            IsUserSettings = true,
            ConflictPolicy = ChartBatchConflictPolicy.Overwrite,
            ManifestMode = ChartExportManifestMode.Unique,
        });

        Assert.False(result.Aborted);
        Assert.Equal(1, result.Requested);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(0L, budget.CurrentReservedBytes);
        Assert.Single(Directory.GetFiles(exportDir, "AAPL_cmp_*_D1.png"));
    }

    [Fact]
    public async Task ExecuteAsync_RejectsDimensionsOver1920x1200()
    {
        string exportDir = ChartExportPathValidator.ValidateExplicitExportRoot(Path.Combine(_tempRoot, "out_bounds"));
        var gateway = CreateMockGateway(new[] { "AAPL" });
        var writeGateway = new FileChartExportWriteGateway(exportDir);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(gateway.Object, writeGateway, budget, new FakeAppearanceSource());

        var exW = await Assert.ThrowsAsync<ChartBatchExportException>(() => service.ExecuteAsync(new ChartBatchExportRequest
        {
            Symbols = new[] { "AAPL" },
            TimeFrames = new[] { TimeFrame.D1 },
            Width = 1921,
            Height = 1080,
        }));
        Assert.Equal(ChartBatchErrorCode.LimitExceeded, exW.ErrorCode);

        var exH = await Assert.ThrowsAsync<ChartBatchExportException>(() => service.ExecuteAsync(new ChartBatchExportRequest
        {
            Symbols = new[] { "AAPL" },
            TimeFrames = new[] { TimeFrame.D1 },
            Width = 1280,
            Height = 1201,
        }));
        Assert.Equal(ChartBatchErrorCode.LimitExceeded, exH.ErrorCode);
    }

    [Fact]
    public void CoreAssembly_DoesNotReferenceMcpOrAvalonia()
    {
        string[] refs = typeof(ChartBatchExportService).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(refs, name => name.Contains("McpServer", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, name => name.Contains("Avalonia", StringComparison.OrdinalIgnoreCase));
    }

    private static Mock<IReadOnlyStockAnalyzerGateway> CreateMockGateway(IReadOnlyList<string> symbols, int perCallDelayMs = 0)
    {
        var symbolMap = symbols.ToDictionary(s => s, CreateSeries, StringComparer.OrdinalIgnoreCase);
        var mock = new Mock<IReadOnlyStockAnalyzerGateway>(MockBehavior.Loose) { CallBase = true };

        mock.Setup(g => g.GetAvailableTickersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(symbols.ToArray());

        mock.Setup(g => g.GetCandlesAsync(It.IsAny<string>(), It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(async (string sym, TimeFrame tf, int count, CancellationToken ct) =>
            {
                if (perCallDelayMs > 0)
                {
                    await Task.Delay(perCallDelayMs, ct).ConfigureAwait(false);
                }

                if (!symbolMap.TryGetValue(sym, out IReadOnlyList<CandleData>? bars))
                {
                    return Array.Empty<CandleData>();
                }

                return bars.Count <= count ? bars : bars.Skip(bars.Count - count).ToArray();
            });

        mock.Setup(g => g.GetCandlesUpToAsync(It.IsAny<string>(), It.IsAny<TimeFrame>(), It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string sym, TimeFrame tf, DateOnly endDate, int count, CancellationToken ct) =>
            {
                if (!symbolMap.TryGetValue(sym, out IReadOnlyList<CandleData>? bars))
                {
                    return Array.Empty<CandleData>();
                }

                var filtered = bars.Where(b => DateOnly.FromDateTime(b.Timestamp) <= endDate).ToArray();
                return filtered.Length <= count ? filtered : filtered.Skip(filtered.Length - count).ToArray();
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
        var list = new List<CandleData>(80);
        DateTime d = start;
        for (int i = 0; i < 80; i++)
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

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
