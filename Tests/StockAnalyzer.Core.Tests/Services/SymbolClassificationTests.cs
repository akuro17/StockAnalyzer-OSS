using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Evaluation;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// Verifies literal-first symbol classification (<see cref="SymbolLookupSnapshot"/>) and end-to-end
/// resolution across <see cref="SyntheticSymbolDataService"/>, <see cref="TimeFrameManager"/>,
/// <see cref="DrawingFileNames"/>, and <see cref="ReadOnlyStockAnalyzerGateway"/>.
/// </summary>
public sealed class SymbolClassificationTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(
        30,
        "DX-Y.NYB",
        "7203.T",
        "7267.T",
        "9984-9983",
        "9984.T",
        "9983.T",
        "BRK-B",
        "USR-MY-IDX");

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Classify_RegisteredMultiHyphenAndCollidingSymbols_ResolveLiterallyBeforeFormulas()
    {
        var snapshot = new SymbolLookupSnapshot(new[] { "DX-Y.NYB", "7203-T", "7267-T", "9984-9983", "BRK-B", "USR-MY-IDX" });

        SymbolClassification dxDot = snapshot.Classify("DX-Y.NYB");
        SymbolClassification dxHyphen = snapshot.Classify("dx-y-nyb");
        SymbolClassification colliding = snapshot.Classify("9984-9983");
        SymbolClassification spacedFormula = snapshot.Classify("9984 - 9983");
        SymbolClassification nonRegisteredFormula = snapshot.Classify("7203-7267");
        SymbolClassification brk = snapshot.Classify("BRK-B");
        SymbolClassification usr = snapshot.Classify("USR-MY-IDX");
        SymbolClassification unknownMultiHyphen = snapshot.Classify("FOO-BAR-BAZ");
        SymbolClassification storedOnly = snapshot.Classify("OFFLIST");

        Assert.Equal(SymbolClassificationKind.LiteralAvailable, dxDot.Kind);
        Assert.Equal("DX-Y-NYB", dxDot.CanonicalSymbol);
        Assert.Null(dxDot.ParsedExpression);

        Assert.Equal(dxDot, dxHyphen);

        Assert.Equal(SymbolClassificationKind.LiteralAvailable, colliding.Kind);
        Assert.Equal("9984-9983", colliding.CanonicalSymbol);

        Assert.Equal(SymbolClassificationKind.Synthetic, spacedFormula.Kind);
        Assert.Equal("9984-T - 9983-T", spacedFormula.CanonicalSymbol);
        Assert.NotNull(spacedFormula.ParsedExpression);

        Assert.Equal(SymbolClassificationKind.Synthetic, nonRegisteredFormula.Kind);
        Assert.Equal("7203-T - 7267-T", nonRegisteredFormula.CanonicalSymbol);

        Assert.Equal(SymbolClassificationKind.LiteralAvailable, brk.Kind);
        Assert.Equal("BRK-B", brk.CanonicalSymbol);

        Assert.Equal(SymbolClassificationKind.LiteralAvailable, usr.Kind);
        Assert.Equal("USR-MY-IDX", usr.CanonicalSymbol);

        // Unregistered multi-hyphen with valid single-hyphen legs remains synthetic subtraction (dot/hyphen alias parity); malformed stays Unresolved.
        Assert.Equal(SymbolClassificationKind.Synthetic, unknownMultiHyphen.Kind);
        SymbolClassification unregDxDot = snapshot.Classify("UNREG-A.NYB");
        SymbolClassification unregDxHyphen = snapshot.Classify("UNREG-A-NYB");
        Assert.Equal(SymbolClassificationKind.Synthetic, unregDxDot.Kind);
        Assert.Equal("UNREG - A-NYB", unregDxDot.CanonicalSymbol);
        Assert.Equal(unregDxDot, unregDxHyphen);
        Assert.Equal(SymbolClassificationKind.LiteralStored, storedOnly.Kind);
        Assert.Equal("OFFLIST", storedOnly.CanonicalSymbol);

        Assert.Equal(SymbolClassificationKind.Unresolved, snapshot.Classify("../bad").Kind);
        Assert.Equal(SymbolClassificationKind.Unresolved, snapshot.Classify("A:B").Kind);
        Assert.Equal(SymbolClassificationKind.Unresolved, snapshot.Classify("  ").Kind);
        Assert.Equal(SymbolClassificationKind.Unresolved, snapshot.Classify(null).Kind);
    }

    [Fact]
    public void DrawingFileNames_RegisteredMultiHyphen_IsAcceptedLiterally_WhileFormulaIsRefused()
    {
        var snapshot = new SymbolLookupSnapshot(new[] { "DX-Y.NYB", "7203-T", "7267-T" });

        DrawingFileNameRefusal litRefusal = DrawingFileNames.TryCreate(
            "DX-Y.NYB", TimeframeType.Daily, snapshot, out string normalized, out string fileName);
        Assert.Equal(DrawingFileNameRefusal.None, litRefusal);
        Assert.Equal("DX-Y-NYB", normalized);
        Assert.Equal("DX-Y-NYB.Daily.json", fileName);

        DrawingFileNameRefusal formulaRefusal = DrawingFileNames.TryCreate(
            "7203 - 7267", TimeframeType.Daily, snapshot, out _, out _);
        Assert.Equal(DrawingFileNameRefusal.SyntheticExpression, formulaRefusal);

        DrawingFileNameRefusal unregisteredMultiHyphen = DrawingFileNames.TryCreate(
            "FOO-BAR-BAZ", TimeframeType.Daily, snapshot, out _, out _);
        Assert.Equal(DrawingFileNameRefusal.SyntheticExpression, unregisteredMultiHyphen);
    }

    [Fact]
    public async Task SyntheticSymbolDataService_WithDynamicSnapshotProvider_MatchesPhysicalSeriesAndReflectsListChanges()
    {
        using var db = new DuckDBConnectionManager();
        var inner = new ParquetDataService(db, Options.Create(_fixture.Settings));
        var currentTickers = new List<string> { "DX-Y-NYB", "7203-T", "7267-T" };
        var snapshotProvider = new DynamicSnapshotProvider(() => currentTickers);
        var service = new SyntheticSymbolDataService(
            inner,
            ComparisonDataAligner.CreateStrict(inner),
            snapshotProvider: snapshotProvider);

        // Registered DX-Y.NYB loads physical candles identical (tolerance 0) to inner ParquetDataService across D1/W1/MN1.
        foreach (TimeFrame tf in new[] { TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1 })
        {
            var expected = await inner.LoadCandlesAsync("DX-Y-NYB", tf, 20);
            var actualDot = await service.LoadCandlesAsync("DX-Y.NYB", tf, 20);
            var actualHyphen = await service.LoadCandlesAsync("DX-Y-NYB", tf, 20);
            Assert.Equal(expected, actualDot);
            Assert.Equal(expected, actualHyphen);
        }

        // Dynamic list change between operations: register "7203-7267" after seeding its own parquet file.
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(_fixture.DailyDirectory, "7203-7267", new[] { 500m, 505m, 510m });
        var beforeRegistration = await service.LoadCandlesAsync("7203-7267", TimeFrame.D1, 10);
        Assert.NotEqual(510m, beforeRegistration[^1].Close);

        currentTickers.Add("7203-7267");
        var afterRegistration = await service.LoadCandlesAsync("7203-7267", TimeFrame.D1, 10);
        Assert.Equal(3, afterRegistration.Count);
        Assert.Equal(510m, afterRegistration[^1].Close);
    }

    [Fact]
    public async Task TimeFrameManager_InvalidateCache_DoesNotEvictRegisteredMultiHyphenWhenConstituentInvalidated()
    {
        var snapshot = new SymbolLookupSnapshot(new[] { "DX-Y-NYB", "DX", "Y-NYB" });
        int dxLoadCount = 0;
        int dxYLoadCount = 0;
        int synthLoadCount = 0;

        var spy = new DelegateDataService((symbol, tf, count) =>
        {
            if (symbol == "DX-Y-NYB") dxYLoadCount++;
            else if (symbol == "DX") dxLoadCount++;
            else synthLoadCount++;
            return Task.FromResult<IReadOnlyList<CandleData>>(new[]
            {
                new CandleData(new DateTime(2024, 1, 2), 100m, 101m, 99m, 100m, 1000L),
            });
        });

        var provider = new DynamicSnapshotProvider(() => snapshot.RegisteredCanonicalSymbols);
        var manager = new TimeFrameManager(spy, maxCacheEntries: 20, snapshotProvider: provider);

        await manager.GetCandlesAsync("DX-Y.NYB", TimeFrame.D1, 10);
        await manager.GetCandlesAsync("DX", TimeFrame.D1, 10);
        await manager.GetCandlesAsync("DX - Y-NYB", TimeFrame.D1, 10);
        Assert.Equal((1, 1, 1), (dxYLoadCount, dxLoadCount, synthLoadCount));

        // Invalidating "DX" evicts "DX" and "DX - Y-NYB", but MUST NOT evict registered literal "DX-Y-NYB".
        manager.InvalidateCache("DX", snapshot);
        await manager.GetCandlesAsync("DX-Y.NYB", TimeFrame.D1, 10);
        await manager.GetCandlesAsync("DX", TimeFrame.D1, 10);
        await manager.GetCandlesAsync("DX - Y-NYB", TimeFrame.D1, 10);
        Assert.Equal((1, 2, 2), (dxYLoadCount, dxLoadCount, synthLoadCount));

        // Invalidating "DX-Y.NYB" evicts "DX-Y-NYB" cleanly.
        manager.InvalidateCache("DX-Y.NYB", snapshot);
        await manager.GetCandlesAsync("DX-Y-NYB", TimeFrame.D1, 10);
        Assert.Equal(2, dxYLoadCount);
    }

    [Fact]
    public async Task ReadOnlyGateway_ZeroRowDailyParquet_ReportsNullLastUpdated_AndLiteralMultiHyphenMetadata()
    {
        await _fixture.SeedMetadataAsync("DX-Y-NYB", TickerMetadata.Unknown with { ShortName = "US Dollar Index" });
        SeedZeroRowParquet(Path.Combine(_fixture.DailyDirectory, "ZEROROW.parquet"));
        var tickers = File.ReadAllText(_fixture.TickerListPath);
        File.WriteAllText(_fixture.TickerListPath, tickers.Replace("]", ",\"ZEROROW\"]", StringComparison.Ordinal));

        using var db = new DuckDBConnectionManager();
        var provider = new ParquetMarketDataProvider(db, UnavailablePythonService.Instance, Options.Create(_fixture.Settings));
        var source = new ParquetReadOnlyMarketDataSource(provider);
        var parquet = new ParquetDataService(db, Options.Create(_fixture.Settings));
        var dataService = new SyntheticSymbolDataService(
            parquet,
            ComparisonDataAligner.CreateStrict(parquet),
            snapshotProvider: new DynamicSnapshotProvider(async () => await source.GetAvailableTickersAsync()));
        var screener = new ScreenerService(dataService, new PythonIpcTestSettingsBase(), new[] { new ReadOnlyMetadataMarketDataProvider(source) });
        var gateway = new ReadOnlyStockAnalyzerGateway(
            source,
            dataService,
            new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default),
            screener,
            new FileReadOnlyTemplateSource(Path.Combine(_fixture.Root, "Templates", "Screener")),
            new ScreenerTemplateEvaluator(screener),
            new BacktestRunPreparationService(dataService),
            new BacktestEvaluationService(new BacktestEngine(IndicatorFactory.Default), new BacktestReportGenerator(), new NoSamplingEvidenceTrustPolicy()));

        var dxMeta = await gateway.GetStoredTickerMetadataAsync("DX-Y.NYB");
        Assert.NotNull(dxMeta);
        Assert.Equal("US Dollar Index", dxMeta!.Value.ShortName);

        var dxCoverage = await gateway.GetCoverageAsync("DX-Y.NYB");
        Assert.True(dxCoverage.Found);
        Assert.Equal("DX-Y-NYB", dxCoverage.Symbol);

        Assert.Null(await gateway.GetTimeSeriesLastUpdatedAsync("ZEROROW"));
        var zeroCoverage = await gateway.GetCoverageAsync("ZEROROW");
        Assert.False(zeroCoverage.Found);
        Assert.Null(zeroCoverage.TimeSeriesLastUpdated);
        Assert.Empty(zeroCoverage.TimeFrames);
    }

    private static void SeedZeroRowParquet(string path)
    {
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            $"COPY (SELECT CAST('2024-01-01' AS DATE) AS date, 0.0 AS open, 0.0 AS high, 0.0 AS low, 0.0 AS close, CAST(0 AS BIGINT) AS volume WHERE FALSE) " +
            $"TO '{path.Replace('\\', '/')}' (FORMAT PARQUET)";
        cmd.ExecuteNonQuery();
    }

    private sealed class DynamicSnapshotProvider : ISymbolLookupSnapshotProvider
    {
        private readonly Func<Task<IReadOnlyList<string>>> _getTickers;

        public DynamicSnapshotProvider(Func<IEnumerable<string>> getTickers)
            => _getTickers = () => Task.FromResult<IReadOnlyList<string>>(getTickers().ToList());

        public DynamicSnapshotProvider(Func<Task<IReadOnlyList<string>>> getTickers)
            => _getTickers = getTickers;

        public async Task<SymbolLookupSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            if (SymbolLookupSnapshotScope.Current is { } scoped)
            {
                return scoped;
            }

            return new SymbolLookupSnapshot(await _getTickers().ConfigureAwait(false));
        }
    }

    private sealed class DelegateDataService : IDataService
    {
        private readonly Func<string, TimeFrame, int, Task<IReadOnlyList<CandleData>>> _handler;

        public DelegateDataService(Func<string, TimeFrame, int, Task<IReadOnlyList<CandleData>>> handler)
            => _handler = handler;

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => _handler(symbol, timeFrame, count);
    }
}
