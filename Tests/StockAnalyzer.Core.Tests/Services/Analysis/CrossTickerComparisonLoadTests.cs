using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Analysis;

/// <summary><see cref="ScreenerSecondaryCandles"/>: the gap limit it carries, and the per-symbol handling of a failed read.</summary>
public sealed class CrossTickerComparisonLoadTests
{
    private sealed class OneBrokenSymbol : IDataService
    {
        private readonly Exception _failure;

        public OneBrokenSymbol(Exception failure) => _failure = failure;

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => symbol == "BAD"
                ? Task.FromException<IReadOnlyList<CandleData>>(_failure)
                : Task.FromResult<IReadOnlyList<CandleData>>(new[] { new CandleData(new DateTime(2025, 1, 6, 0, 0, 0, DateTimeKind.Utc), 1m, 1m, 1m, 1m, 1) });
    }

    private static readonly string[] Spellings = { "BAD", "GOOD" };

    [Fact]
    public async Task WithoutAHandlerAFailedReadEndsTheLoad()
        => await Assert.ThrowsAsync<IOException>(() => ScreenerSecondaryCandles.LoadForSpellingsAsync(
            new OneBrokenSymbol(new IOException("broken")), Spellings, TimeFrame.D1, 0, CancellationToken.None));

    [Fact]
    public async Task WithAHandlerOnlyTheBrokenSymbolIsLeftOut()
    {
        var failures = new List<string>();

        ScreenerSecondaryCandles loaded = await ScreenerSecondaryCandles.LoadForSpellingsAsync(
            new OneBrokenSymbol(new IOException("broken")), Spellings, TimeFrame.D1, 0, CancellationToken.None, onSymbolError: (symbol, _) => failures.Add(symbol));

        Assert.Equal(new[] { "BAD" }, failures);
        Assert.Null(loaded.Get("BAD"));
        Assert.NotNull(loaded.Get("GOOD"));
    }

    [Fact]
    public async Task ACancellationIsNeverHandledAsASymbolFailure()
        => await Assert.ThrowsAsync<OperationCanceledException>(() => ScreenerSecondaryCandles.LoadForSpellingsAsync(
            new OneBrokenSymbol(new OperationCanceledException()), Spellings, TimeFrame.D1, 0, CancellationToken.None, onSymbolError: (_, _) => { }));

    [Theory]
    [InlineData(7, 7)]
    [InlineData(0, CrossTickerAlignmentSettings.DefaultMaxGapBars)]
    public async Task TheGapLimitTravelsWithTheBars(int requested, int expected)
    {
        ScreenerSecondaryCandles bySpelling = await ScreenerSecondaryCandles.LoadForSpellingsAsync(
            new OneBrokenSymbol(new IOException()), new[] { "GOOD" }, TimeFrame.D1, 0, CancellationToken.None, requested);

        Assert.Equal(expected, bySpelling.MaxGapBars);
    }
}
