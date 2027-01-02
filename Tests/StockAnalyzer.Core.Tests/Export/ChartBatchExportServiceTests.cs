using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public sealed class ChartBatchExportServiceTests : IDisposable
{
    private readonly string _tempRoot;

    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public ChartBatchExportServiceTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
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

    [Theory]
    [InlineData(0)]
    [InlineData(24)]
    [InlineData(49)]
    public async Task QuarantinedUnit_LeavesOtherFortyNineImagesIntact(int quarantineAt)
    {
        string[] symbols = Enumerable.Range(0, 50).Select(i => FormattableString.Invariant($"S{i:D4}")).ToArray();
        var market = CreateMockGateway(symbols);
        string symbol = symbols[quarantineAt];
        Quarantine(market, symbol);
        var writer = new FileChartExportWriteGateway(_tempRoot);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(market.Object, writer, budget, new FakeAppearanceSource());
        var result = await service.ExecuteAsync(new ChartBatchExportRequest
        {
            Symbols = symbols, TimeFrames = new[] { TimeFrame.D1 }, BarCount = 40, LookbackBars = 40,
            Width = 640, Height = 480, MaxParallelismOverride = 1, ConflictPolicy = ChartBatchConflictPolicy.Overwrite,
            ManifestMode = ChartExportManifestMode.CliSingle,
        });
        Assert.Equal((49, 0, 1, 0, false), (result.Succeeded, result.Skipped, result.Failed, result.Cancelled, result.Aborted));
        Assert.Equal(OhlcQuarantinedSymbolException.ReasonCode, Assert.Single(result.Failures).Code);
        Assert.Equal(49, Directory.GetFiles(_tempRoot, "*.png").Length);
        Assert.False(File.Exists(Path.Combine(_tempRoot, symbol + "_D1.png")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(21)]
    public async Task FailureSampleCap_DoesNotLimitOrderedManifestEvidence(int count)
    {
        string[] symbols = Enumerable.Range(0, 21).Select(i => FormattableString.Invariant($"S{i:D4}")).ToArray();
        var market = CreateMockGateway(symbols);
        foreach (string symbol in symbols.Take(count)) Quarantine(market, symbol);
        var writer = new FileChartExportWriteGateway(_tempRoot);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(market.Object, writer, budget, new FakeAppearanceSource());
        var result = await service.ExecuteAsync(Request(symbols));
        Assert.Equal((21 - count, 0, count, 0, false), (result.Succeeded, result.Skipped, result.Failed, result.Cancelled, result.Aborted));
        Assert.Equal(Math.Min(count, 20), result.Failures.Count);
        Assert.Equal(count > 20, result.FailuresTruncated);
        Assert.Equal(symbols.Take(count), result.ExceptionTargets!.Select(r => r.Symbol));
        var doc = (await writer.ReadManifestSnapshotAsync(null)).Document!;
        Assert.Equal(count, doc.LastRunExceptions?.Count ?? 0);
        if (count == 0) Assert.Null(doc.LastRunExceptions);
    }

    [Fact]
    public async Task PreskippedMainRemainsSkippedWhenItsOtherVariantHitsQuarantine()
    {
        string[] symbols = ["S0000"];
        var market = CreateMockGateway(symbols);
        Quarantine(market, symbols[0]);
        var writer = new FileChartExportWriteGateway(_tempRoot);
        string oldFile = Path.Combine(_tempRoot, "S0000_D1.png");
        byte[] existing = [9, 7, 4]; await File.WriteAllBytesAsync(oldFile, existing);
        var oldTime = File.GetLastWriteTimeUtc(oldFile);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(market.Object, writer, budget, new FakeAppearanceSource());
        var sma = DefaultCoreIndicatorSettings.GetDefault().First(x => x.TypeEnum == IndicatorType.SMA);
        var result = await service.ExecuteAsync(Request(symbols) with { ExportIndicatorsSeparately = true,
            OverlayCount = 1, Indicators = [new("ma", "SMA", sma, true)], ConflictPolicy = ChartBatchConflictPolicy.SkipExisting });
        Assert.Equal((2, 0, 1, 1, 0, false), (result.Requested, result.Succeeded, result.Skipped, result.Failed, result.Cancelled, result.Aborted));
        var row = Assert.Single(result.ExceptionTargets!);
        Assert.Equal((1, "ma", "S0000_D1_ind_ma.png"), (row.TargetOrdinal, row.IndicatorId, row.RelativeKey));
        Assert.Equal(existing, await File.ReadAllBytesAsync(oldFile));
        Assert.Equal(oldTime, File.GetLastWriteTimeUtc(oldFile));
    }

    [Fact]
    public async Task UnequalTimeframeVariants_UseActualFileCountBeforeDispatch()
    {
        var symbols = new[] { "S0000" };
        var market = CreateMockGateway(symbols);
        Quarantine(market, symbols[0]);
        var writer = new FileChartExportWriteGateway(_tempRoot);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(market.Object, writer, budget, new FakeAppearanceSource());
        var sma = DefaultCoreIndicatorSettings.GetDefault().First(x => x.TypeEnum == IndicatorType.SMA);
        var request = Request(symbols) with { TimeFrames = [TimeFrame.D1, TimeFrame.W1], ExportIndicatorsSeparately = true,
            IndicatorsByTimeFrame = new Dictionary<TimeFrame,IReadOnlyList<ChartBatchIndicatorInput>>
            {
                [TimeFrame.D1] = [], [TimeFrame.W1] = [new("ma", "SMA", sma, true)],
            }, OverlayCount = 1 };
        var result = await service.ExecuteAsync(request);
        Assert.Equal((3, 3, 0), (result.Requested, result.Failed, result.Cancelled));
        Assert.Equal(new[] { (0, 0), (1, 0), (1, 1) }, result.ExceptionTargets!.Select(row => (row.UnitIndex, row.TargetOrdinal)));
        var error = await Assert.ThrowsAsync<ChartBatchExportException>(() => service.ExecuteAsync(request with
            { Limits = request.Limits with { MaxChartExportImages = 2 } }));
        Assert.Equal(ChartBatchErrorCode.LimitExceeded, error.ErrorCode);
    }

    [Fact]
    public async Task ParallelQuarantineAndFatalStore_PreserveSettledWorkAndPlanOrder()
    {
        var symbols = new[] { "A", "B", "C", "D" };
        var market = CreateMockGateway(symbols);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var q = new OhlcQuarantinedSymbolException(new("A", 1, 1, 1, 0, null, ["invalid"], DateTimeOffset.UnixEpoch));
        async Task<IReadOnlyList<CandleData>> DelayedQuarantine()
        {
            entered.TrySetResult();
            await released.Task.WaitAsync(TimeSpan.FromSeconds(10));
            throw q;
        }
        market.Setup(g => g.GetCandlesAsync("A", It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(DelayedQuarantine);
        market.Setup(g => g.GetCandlesAsync("B", It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(async () => { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); return CreateSeries("B"); });
        var writer = new FileChartExportWriteGateway(_tempRoot);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(market.Object, writer, budget, new FakeAppearanceSource());
        market.Setup(g => g.GetCandlesAsync("C", It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new QuarantineManifestCorruptException("Invalid store."));
        var result = await service.ExecuteAsync(Request(symbols) with { MaxParallelismOverride = 2 },
            new SyncProgress<ChartBatchProgress>(p => { if (p.CurrentSymbol == "C") released.TrySetResult(); }));
        Assert.True(result.Aborted);
        Assert.Equal((1, 2, 1), (result.Succeeded, result.Failed, result.Cancelled));
        Assert.Equal(new[] { "A", "C", "D" }, result.ExceptionTargets!.Select(x => x.Symbol));
        Assert.True(File.Exists(Path.Combine(_tempRoot, "B_D1.png")));
    }

    [Fact]
    public void Retry1_PublicResultKeepsLegacyConstructorAndDeconstruct()
    {
        var type = typeof(ChartBatchExportResult);
        Assert.Contains(type.GetConstructors(), c => c.GetParameters().Length == 16 &&
            c.GetParameters()[15].Name == "TypedImages");
        Assert.Contains(type.GetMethods(), m => m.Name == "Deconstruct" && m.GetParameters().Length == 16);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retry1_FirstAbortCauseSurvivesLinkedTokenCallback(bool cancelFirst)
    {
        using var external = new CancellationTokenSource();
        var market = CreateMockGateway(["A", "B"]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        market.Setup(g => g.GetCandlesAsync("A", It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, TimeFrame _, int _, CancellationToken linked) =>
            {
                if (cancelFirst)
                    linked.Register(() =>
                    {
                        release.TrySetResult();
                        reported.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                    });
                entered.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                throw new IOException("Fixture fatal read.");
            });
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var writer = new FileChartExportWriteGateway(_tempRoot);
        var service = new ChartBatchExportService(market.Object, writer, budget, new FakeAppearanceSource());
        var call = service.ExecuteAsync(Request(["A", "B"]), new SyncProgress<ChartBatchProgress>(p =>
        {
            reported.TrySetResult();
            if (!cancelFirst) external.Cancel();
        }), external.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (cancelFirst) external.Cancel(); else release.TrySetResult();
        var result = await call.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((1, 1, true), (result.Failed, result.Cancelled, result.Aborted));
        var document = (await writer.ReadManifestSnapshotAsync(null)).Document!;
        Assert.Equal(cancelFirst ? "Batch export was cancelled." : "Fixture fatal read.", document.AbortReason);
    }

    private static ChartBatchExportRequest Request(string[] symbols) => new()
    {
        Symbols = symbols, TimeFrames = [TimeFrame.D1], BarCount = 40, LookbackBars = 40,
        Width = 640, Height = 480, MaxParallelismOverride = 1, ConflictPolicy = ChartBatchConflictPolicy.Overwrite,
        ManifestMode = ChartExportManifestMode.CliSingle,
    };

    [Fact]
    public async Task CancelAfterFourWritesAndOneQuarantine_RecordsAllFortyFiveUnprocessedTargets()
    {
        string[] symbols = Enumerable.Range(0, 50).Select(i => FormattableString.Invariant($"S{i:D4}")).ToArray();
        var market = CreateMockGateway(symbols);
        Quarantine(market, symbols[4]);
        var writer = new FileChartExportWriteGateway(_tempRoot);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(market.Object, writer, budget, new FakeAppearanceSource());
        using var cts = new CancellationTokenSource();
        var result = await service.ExecuteAsync(new ChartBatchExportRequest
        {
            Symbols = symbols, TimeFrames = new[] { TimeFrame.D1 }, BarCount = 40, LookbackBars = 40,
            Width = 640, Height = 480, MaxParallelismOverride = 1, ConflictPolicy = ChartBatchConflictPolicy.Overwrite,
            ManifestMode = ChartExportManifestMode.CliSingle,
        }, new SyncProgress<ChartBatchProgress>(p => { if (p.CompletedUnits == 5) cts.Cancel(); }), cts.Token);
        Assert.Equal((4, 0, 1, 45, true), (result.Succeeded, result.Skipped, result.Failed, result.Cancelled, result.Aborted));
        var snapshot = (await writer.ReadManifestSnapshotAsync(null)).Document!;
        var rows = Assert.IsAssignableFrom<IReadOnlyList<ChartExportExceptionTarget>>(snapshot.LastRunExceptions);
        Assert.Equal(result.ExceptionTargets!.ToArray(), rows.ToArray());
        Assert.Equal(46, rows.Count);
        for (int j = 0; j < rows.Count; j++)
        {
            var row = rows[j];
            Assert.Equal((symbols[4+j], "D1", 0, 4+j, symbols[4+j] + "_D1.png"),
                (row.Symbol, row.TimeFrame, row.TargetOrdinal, row.UnitIndex, row.RelativeKey));
            Assert.Equal(j == 0 ? "failed" : "unprocessed", row.Status);
            Assert.Equal(j == 0 ? OhlcQuarantinedSymbolException.ReasonCode : null, row.ReasonCode);
        }
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task Milestone_CanonicalSingleCoreBatch_1057SymbolsThreeFramesDecodesExactly3039NewPngs()
    {
        string[] symbols = Enumerable.Range(0, 1057).Select(i => FormattableString.Invariant($"S{i:D4}")).ToArray();
        TimeFrame[] frames = [TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1];
        var market = CreateMockGateway(symbols);
        foreach (string symbol in symbols.Take(44)) Quarantine(market, symbol);
        DateTime oldTime = new(2025, 1, 3, 12, 0, 0, DateTimeKind.Utc);
        byte[] prior = [83, 65, 45, 80, 82, 73, 79, 82];
        foreach (string symbol in symbols)
        foreach (TimeFrame tf in frames)
        {
            string path = Path.Combine(_tempRoot, ChartExportPathValidator.BuildChartPngFileName(symbol, tf.ToString()));
            await File.WriteAllBytesAsync(path, prior);
            File.SetLastWriteTimeUtc(path, oldTime);
        }
        var writer = new FileChartExportWriteGateway(_tempRoot);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(market.Object, writer, budget, new FakeAppearanceSource());
        var result = await service.ExecuteAsync(new ChartBatchExportRequest
        {
            Symbols = symbols, TimeFrames = frames, BarCount = 40, LookbackBars = 40,
            Width = 640, Height = 480, EnforceBatchLimits = false, ConflictPolicy = ChartBatchConflictPolicy.Overwrite,
            ExportIndicatorsSeparately = false, ManifestMode = ChartExportManifestMode.CliSingle,
        });
        Assert.Equal((3171, 3039, 0, 132, 0, false, true),
            (result.Requested, result.Succeeded, result.Skipped, result.Failed, result.Cancelled, result.Aborted, result.ManifestWritten));
        for (int i = 0; i < symbols.Length; i++)
        foreach (TimeFrame tf in frames)
        {
            string path = Path.Combine(_tempRoot, ChartExportPathValidator.BuildChartPngFileName(symbols[i], tf.ToString()));
            if (i < 44)
            {
                Assert.Equal(prior, await File.ReadAllBytesAsync(path));
                Assert.Equal(oldTime, File.GetLastWriteTimeUtc(path));
            }
            else
            {
                Assert.True(File.GetLastWriteTimeUtc(path) > oldTime);
                using var decoded = SkiaSharp.SKBitmap.Decode(path);
                Assert.NotNull(decoded);
                Assert.Equal((640, 480), (decoded.Width, decoded.Height));
            }
        }
    }

    private static void Quarantine(Mock<IReadOnlyStockAnalyzerGateway> market, string symbol)
    {
        market.Setup(g => g.GetCandlesAsync(symbol, It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OhlcQuarantinedSymbolException(new(symbol, 8192, 1000, 1, 0, "2026-01-02",
                new[] { "HighBelowLow" }, DateTimeOffset.UnixEpoch)));
    }

    [Fact]
    public async Task FixedClockCleanLegacySurface_RecordsPngAndManifestByteHashes()
    {
        string[] symbols = ["FIXED"];
        var market = CreateMockGateway(symbols);
        var bars = Enumerable.Range(0, 60).Select(i => new CandleData(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc).AddDays(i),
            100m+i, 103m+i, 98m+i, 101m+i, 110000+i)).ToArray();
        market.Setup(g => g.GetCandlesAsync("FIXED", It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, TimeFrame _, int count, CancellationToken _) => (IReadOnlyList<CandleData>)bars.TakeLast(count).ToArray());
        market.Setup(g => g.GetCandlesUpToAsync("FIXED", It.IsAny<TimeFrame>(), It.IsAny<DateOnly>(),
            It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((string _, TimeFrame _, DateOnly end, int count, CancellationToken _) =>
                (IReadOnlyList<CandleData>)bars.Where(b => DateOnly.FromDateTime(b.Timestamp) <= end).TakeLast(count).ToArray());
        var actual = new FileChartExportWriteGateway(_tempRoot);
        var writer = new Mock<IChartExportWriteGateway>();
        writer.SetupGet(w => w.ExportRootDirectory).Returns(_tempRoot);
        var timestamp = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        writer.Setup(w => w.WriteImageAsync(It.IsAny<ChartExportImageWriteRequest>(), It.IsAny<CancellationToken>()))
            .Returns((ChartExportImageWriteRequest image, CancellationToken ct) => actual.WriteImageAsync(image with
                { Metadata = image.Metadata is null ? null : image.Metadata with { GeneratedAt = timestamp.UtcDateTime } }, ct));
        writer.Setup(w => w.WriteManifestAsync(It.IsAny<ChartExportManifestWriteRequest>(), It.IsAny<CancellationToken>()))
            .Returns((ChartExportManifestWriteRequest manifest, CancellationToken ct) => actual.WriteManifestAsync(manifest with
                { GeneratedAtUtc = timestamp, Entries = manifest.Entries.Select(e => e with { UpdatedAtUtc = timestamp }).ToArray() }, ct));
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var service = new ChartBatchExportService(market.Object, writer.Object, budget, new FakeAppearanceSource());
        var result = await service.ExecuteAsync(Request(symbols));
        Assert.Equal((1, 0, 0, 0, false), (result.Succeeded, result.Skipped, result.Failed, result.Cancelled, result.Aborted));
        foreach (var entry in new[] { ("assembly", typeof(ChartBatchExportService).Assembly.Location),
                     ("png", Path.Combine(_tempRoot, "FIXED_D1.png")), ("manifest", Path.Combine(_tempRoot, "manifest.json")) })
        {
            byte[] bytes = await File.ReadAllBytesAsync(entry.Item2);
            _output.WriteLine($"{entry.Item1} bytes={bytes.Length} SHA256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))}");
        }
    }

    [Fact]
    public async Task CancellationDuringManifestCommit_AbortsWithNoOutstandingImages()
    {
        string[] symbols = ["A"];
        var actual = new FileChartExportWriteGateway(_tempRoot);
        var writer = new Mock<IChartExportWriteGateway>();
        writer.SetupGet(w => w.ExportRootDirectory).Returns(_tempRoot);
        writer.Setup(w => w.WriteImageAsync(It.IsAny<ChartExportImageWriteRequest>(), It.IsAny<CancellationToken>()))
            .Returns((ChartExportImageWriteRequest r, CancellationToken ct) => actual.WriteImageAsync(r, ct));
        writer.Setup(w => w.WriteManifestAsync(It.IsAny<ChartExportManifestWriteRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        writer.Setup(w => w.TryWriteAbortedManifestAsync(It.IsAny<ChartExportManifestWriteRequest>(), It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
            .Returns((ChartExportManifestWriteRequest r, IEnumerable<string>? temp, CancellationToken ct) => actual.TryWriteAbortedManifestAsync(r, temp, ct));
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024);
        var result = await new ChartBatchExportService(CreateMockGateway(symbols).Object, writer.Object, budget,
            new FakeAppearanceSource()).ExecuteAsync(Request(symbols));
        Assert.Equal((1, 0, 0, 0, true, true), (result.Succeeded, result.Skipped, result.Failed, result.Cancelled, result.Aborted, result.ManifestWritten));
        Assert.Empty(result.ExceptionTargets!);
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

    [Fact]
    public async Task OverlayVolumeMA_RoutesToVolumePanel_PreservesSkipUnchangedCycleAndValidatesSafely()
    {
        Mock<IReadOnlyStockAnalyzerGateway> gateway = CreateMockGateway(new[] { "AAPL", "MSFT" });
        gateway.Setup(g => g.CalculateIndicatorsAsync(
                It.IsAny<IReadOnlyList<CoreCandleData>>(),
                It.IsAny<IEnumerable<CoreIndicatorSettings>>(),
                It.IsAny<IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>?>()))
            .ReturnsAsync((IReadOnlyList<CoreCandleData> candles, IEnumerable<CoreIndicatorSettings> settings, IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? _) =>
            {
                var dict = new Dictionary<string, IIndicatorResult>(StringComparer.Ordinal);
                foreach (CoreIndicatorSettings s in settings)
                {
                    ICoreIndicator ind = IndicatorFactory.Default.Create(s.TypeEnum!.Value)!;
                    if (s.ParameterObject is not null)
                    {
                        ind.Configure(s.ParameterObject);
                    }

                    dict[s.Id] = ind.Calculate(candles);
                }

                return dict;
            });

        string exportDir = Path.Combine(_tempRoot, "volma_batch");
        var writeGateway = new FileChartExportWriteGateway(exportDir);
        using var budget = new ResourceBudgetCoordinator();
        var service = new ChartBatchExportService(gateway.Object, writeGateway, budget, new FakeAppearanceSource());

        ChartBatchIndicatorInput[] indicators =
        [
            new ChartBatchIndicatorInput("v5", nameof(IndicatorType.VolumeMA), new CoreIndicatorSettings { TypeEnum = IndicatorType.VolumeMA, Id = "v5", IsOverlay = false, ParameterObject = new CoreSmaParameter { Period = 5 } }, IsOverlay: false),
            new ChartBatchIndicatorInput("v25", nameof(IndicatorType.VolumeMA), new CoreIndicatorSettings { TypeEnum = IndicatorType.VolumeMA, Id = "v25", IsOverlay = false, ParameterObject = new CoreSmaParameter { Period = 25 } }, IsOverlay: false),
        ];

        // Validation: IncludeVolume = false rejected before market access
        await Assert.ThrowsAsync<ChartBatchExportException>(() => service.ExecuteAsync(new ChartBatchExportRequest
        {
            Symbols = new[] { "AAPL" },
            TimeFrames = new[] { TimeFrame.D1 },
            IncludeVolume = false,
            OverlayVolumeMA = true,
            Indicators = indicators,
        }));

        // Validation: ExportIndicatorsSeparately = true rejected
        await Assert.ThrowsAsync<ChartBatchExportException>(() => service.ExecuteAsync(new ChartBatchExportRequest
        {
            Symbols = new[] { "AAPL" },
            TimeFrames = new[] { TimeFrame.D1 },
            IncludeVolume = true,
            ExportIndicatorsSeparately = true,
            OverlayVolumeMA = true,
            Indicators = indicators,
        }));

        // off -> on -> on -> off with SkipUnchangedMerge across 2 symbols x 2 timeframes
        ChartBatchExportRequest MakeReq(bool overlayVolumeMA) => new()
        {
            Symbols = new[] { "AAPL", "MSFT" },
            TimeFrames = new[] { TimeFrame.D1, TimeFrame.W1 },
            BarCount = 15,
            LookbackBars = 40,
            Width = 640,
            Height = 400,
            IncludeVolume = true,
            OverlayVolumeMA = overlayVolumeMA,
            ConflictPolicy = ChartBatchConflictPolicy.SkipUnchangedMerge,
            ManifestMode = ChartExportManifestMode.Merge,
            Indicators = indicators,
        };

        ChartBatchExportResult r1 = await service.ExecuteAsync(MakeReq(false));
        Assert.Equal(4, r1.Succeeded);
        Assert.Equal(0, r1.Skipped);

        ChartBatchExportResult r2 = await service.ExecuteAsync(MakeReq(true));
        Assert.Equal(4, r2.Succeeded);
        Assert.Equal(0, r2.Skipped);
        Assert.NotEqual(r1.StyleHash, r2.StyleHash);

        ChartBatchExportResult r3 = await service.ExecuteAsync(MakeReq(true));
        Assert.Equal(0, r3.Succeeded);
        Assert.Equal(4, r3.Skipped);
        Assert.Equal(r2.StyleHash, r3.StyleHash);

        ChartBatchExportResult r4 = await service.ExecuteAsync(MakeReq(false));
        Assert.Equal(4, r4.Succeeded);
        Assert.Equal(0, r4.Skipped);
        Assert.Equal(r1.StyleHash, r4.StyleHash);
    }

    [Fact]
    public async Task OverlayVolumeMA_SafetyOverflowAndNegativeVolume_FailsOnlyAffectedSymbol()
    {
        var okBars = CreateSeries("AAPL");
        var overflowBars = okBars.Select((b, idx) => idx == okBars.Count - 2
            ? b with { Volume = long.MaxValue }
            : b with { Volume = 1L }).ToArray();
        Mock<IReadOnlyStockAnalyzerGateway> gateway = CreateMockGateway(new[] { "AAPL", "OVER" });
        gateway.Setup(g => g.GetCandlesAsync("OVER", It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, TimeFrame _, int count, CancellationToken _) =>
                overflowBars.Length <= count ? overflowBars : overflowBars.Skip(overflowBars.Length - count).ToArray());
        gateway.Setup(g => g.GetCandlesUpToAsync("OVER", It.IsAny<TimeFrame>(), It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, TimeFrame _, DateOnly endDate, int count, CancellationToken _) =>
            {
                var filtered = overflowBars.Where(b => DateOnly.FromDateTime(b.Timestamp) <= endDate).ToArray();
                return filtered.Length <= count ? filtered : filtered.Skip(filtered.Length - count).ToArray();
            });
        var calculatedSymbols = new List<string>();
        gateway.Setup(g => g.CalculateIndicatorsAsync(
                It.IsAny<IReadOnlyList<CoreCandleData>>(),
                It.IsAny<IEnumerable<CoreIndicatorSettings>>(),
                It.IsAny<IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>?>()))
            .ReturnsAsync((IReadOnlyList<CoreCandleData> candles, IEnumerable<CoreIndicatorSettings> settings, IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? _) =>
            {
                lock (calculatedSymbols)
                {
                    calculatedSymbols.Add(candles.Any(c => c.Volume == long.MaxValue) ? "OVER" : "AAPL");
                }

                var dict = new Dictionary<string, IIndicatorResult>(StringComparer.Ordinal);
                foreach (CoreIndicatorSettings s in settings)
                {
                    ICoreIndicator ind = IndicatorFactory.Default.Create(s.TypeEnum!.Value)!;
                    if (s.ParameterObject is not null)
                    {
                        ind.Configure(s.ParameterObject);
                    }

                    dict[s.Id] = ind.Calculate(candles);
                }

                return dict;
            });

        string exportDir = Path.Combine(_tempRoot, "volma_safety");
        var writeGateway = new FileChartExportWriteGateway(exportDir);
        using var budget = new ResourceBudgetCoordinator();
        var service = new ChartBatchExportService(gateway.Object, writeGateway, budget, new FakeAppearanceSource());

        ChartBatchExportResult result = await service.ExecuteAsync(new ChartBatchExportRequest
        {
            Symbols = new[] { "AAPL", "OVER" },
            TimeFrames = new[] { TimeFrame.D1 },
            BarCount = 10,
            LookbackBars = 40,
            Width = 640,
            Height = 400,
            IncludeVolume = true,
            OverlayVolumeMA = true,
            Indicators = new[]
            {
                new ChartBatchIndicatorInput("v2", nameof(IndicatorType.VolumeMA), new CoreIndicatorSettings { TypeEnum = IndicatorType.VolumeMA, Id = "v2", IsOverlay = false, ParameterObject = new CoreSmaParameter { Period = 2 } }, IsOverlay: false),
            },
        });

        Assert.Equal(1, result.Succeeded);
        Assert.Equal(1, result.Failed);
        Assert.Single(result.Failures);
        Assert.Equal("OVER", result.Failures[0].Symbol);
        Assert.DoesNotContain("OVER", calculatedSymbols);
    }
}
