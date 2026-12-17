#nullable enable
using System;
using System.Collections.Immutable;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.PairTrading;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairStrictPriceBasisTests
{
    private static readonly DateOnly First = new(2024, 6, 3);
    private static readonly DateOnly Cutoff = First.AddDays(39);

    [Fact]
    public async Task LegacyZeroActionsAreNotAttestation_AndNonStrictBehaviorRemainsAvailable()
    {
        var source = new OrdinarySource();
        var service = new PairTradingService(source);
        PairSpreadAnalysisResponse strict = await service.AnalyzePairSpreadAsync(new(
            "AAA", "BBB", AsOfDate: Cutoff, FormationLookbackDays: 30, StrictPriceBasis: true));

        Assert.Contains(PairTradingService.StrictPriceBasisUnavailableReason, strict.Warnings);
        Assert.False(strict.AccountingPriceBasis.HasValue);
        Assert.False(strict.SignalPriceBasis.HasValue);
        Assert.Equal(0, source.OrdinaryReads);

        PairSpreadAnalysisResponse ordinary = await service.AnalyzePairSpreadAsync(new(
            "AAA", "BBB", AsOfDate: Cutoff, FormationLookbackDays: 30));
        Assert.True(ordinary.AccountingPriceBasis.HasValue);
        Assert.True(ordinary.SignalPriceBasis.HasValue);
        Assert.Equal(2, source.OrdinaryReads);
    }

    [Fact]
    public async Task StrictScreenBacktestAndRiskDoNotFallBackToOrdinaryBars()
    {
        var source = new OrdinarySource();
        var service = new PairTradingService(source);
        PairScreenResponse screen = await service.ScreenPairsAsync(new(
            ["AAA", "BBB"], Cutoff, FormationLookbackDays: 30, RequireSameSector: false, StrictPriceBasis: true));
        Assert.Equal(0, screen.EvaluatedPairCount);
        Assert.Equal(1, screen.ExcludedReasonCounts[PairTradingService.StrictPriceBasisUnavailableReason]);

        PairBacktestResponse backtest = await service.RunPairBacktestAsync(new(
            "AAA", "BBB", First, Cutoff, FormationLookbackDays: 30, StrictPriceBasis: true));
        Assert.Contains(PairTradingService.StrictPriceBasisUnavailableReason, backtest.Warnings);
        Assert.False(backtest.NetTotalPnl.HasValue);

        PairRiskEvaluationResponse risk = await service.EvaluatePairRisksAsync(new(
            "AAA", "BBB", "CCC", Cutoff, LookbackDays: 30, StrictPriceBasis: true));
        Assert.Contains(PairTradingService.StrictPriceBasisUnavailableReason, risk.Warnings);
        Assert.Contains(PairTradingService.BenchmarkDataUnacquiredWarning, risk.Warnings);
        Assert.False(risk.NetMarketBetaExposure.HasValue);
        Assert.Equal(0, source.OrdinaryReads);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task OnlyTrustedSameGenerationSnapshotContributesItsSuffixMultiplier(bool atShareBasisDate, bool reverseSplit)
    {
        decimal expectedMultiplier = atShareBasisDate ? 1m : reverseSplit ? 0.5m : 2m;
        var source = new FixtureAttestedSource((symbol, endDate) => BuildAttested(symbol, endDate,
            atShareBasisDate ? Cutoff : Cutoff.AddDays(1), symbol == "AAA" ? expectedMultiplier : 1m));
        var service = new PairTradingService(source);
        PairSpreadAnalysisResponse response = await service.AnalyzePairSpreadAsync(new(
            "AAA", "BBB", AsOfDate: Cutoff, FormationLookbackDays: 30, StrictPriceBasis: true));

        Assert.DoesNotContain(PairTradingService.StrictPriceBasisUnavailableReason, response.Warnings);
        Assert.True(response.AccountingPriceBasis.HasValue);
        Assert.True(response.SignalPriceBasis.HasValue);
        Assert.True(response.PositionSizing.SharesY > 0);
        Assert.Equal(143m * expectedMultiplier * response.PositionSizing.SharesY,
            response.PositionSizing.NotionalY.Value);
        Assert.Equal(2, source.AttestedReads);
        Assert.Equal(0, source.OrdinaryReads);
    }

    [Theory]
    [InlineData("wrong-generation")]
    [InlineData("wrong-cutoff")]
    [InlineData("wrong-symbol")]
    [InlineData("unknown-source")]
    [InlineData("not-covered")]
    [InlineData("unknown-basis")]
    [InlineData("zero-factor")]
    [InlineData("missing-session")]
    [InlineData("duplicated-session")]
    [InlineData("disagreeing-factor")]
    [InlineData("decimal-underflow")]
    [InlineData("decimal-overflow")]
    [InlineData("missing-split")]
    [InlineData("missing-dividend")]
    [InlineData("positive-dividend-underflow")]
    [InlineData("future-row")]
    public async Task DisagreeingEvidenceNeverAuthorizesStrictPricing(string failure)
    {
        var source = new FixtureAttestedSource((symbol, endDate) =>
        {
            PairAttestedRawBarSnapshot snapshot = BuildAttested(symbol, endDate, Cutoff.AddDays(1), 1m);
            if (symbol != "AAA")
            {
                return snapshot;
            }

            return failure switch
            {
                "wrong-generation" => snapshot with { EvidenceGeneration = new(new string('b', 64), 4096) },
                "wrong-cutoff" => snapshot with { InclusiveCutoff = Cutoff.AddDays(-1) },
                "wrong-symbol" => snapshot with { CanonicalSymbol = "WRONG" },
                "unknown-source" => snapshot with { SourceId = "" },
                "not-covered" => snapshot with { CorporateActionsComplete = false },
                "unknown-basis" => snapshot with { SourceBasis = PairAttestedSourceBasis.Unknown },
                "zero-factor" => snapshot with { ExpectedSessions = snapshot.ExpectedSessions.SetItem(40, new(Cutoff.AddDays(1), 0m)) },
                "missing-session" => snapshot with { Rows = snapshot.Rows.RemoveAt(5) },
                "duplicated-session" => snapshot with { ExpectedSessions = snapshot.ExpectedSessions.SetItem(7, snapshot.ExpectedSessions[6]) },
                "disagreeing-factor" => snapshot with { ExpectedSessions = snapshot.ExpectedSessions.SetItem(5, new(First.AddDays(5), 2m)) },
                "decimal-underflow" => snapshot with
                {
                    ExpectedSessions = snapshot.ExpectedSessions
                        .SetItem(40, new(Cutoff.AddDays(1), 0.0000000000000000000000000001m))
                        .SetItem(39, new(Cutoff, 0.1m)),
                    Rows = snapshot.Rows.SetItem(39, snapshot.Rows[39] with { SplitFactor = 0.1m }),
                },
                "decimal-overflow" => snapshot with { ExpectedSessions = snapshot.ExpectedSessions.SetItem(40, new(Cutoff.AddDays(1), decimal.MaxValue)) },
                "missing-split" => snapshot with { Rows = snapshot.Rows.SetItem(5, snapshot.Rows[5] with { SplitFactor = null }) },
                "missing-dividend" => snapshot with { Rows = snapshot.Rows.SetItem(5, snapshot.Rows[5] with { RawDividend = null }) },
                "positive-dividend-underflow" => snapshot with
                {
                    ExpectedSessions = snapshot.ExpectedSessions
                        .SetItem(40, new(Cutoff.AddDays(1), 0.0000000000000000000000000001m)),
                    Rows = snapshot.Rows.SetItem(39, snapshot.Rows[39] with { RawDividend = 0.1m }),
                },
                _ => snapshot with { Rows = snapshot.Rows.SetItem(39, snapshot.Rows[39] with { TradingDate = Cutoff.AddDays(1) }) },
            };
        });
        var service = new PairTradingService(source);
        PairSpreadAnalysisResponse response = await service.AnalyzePairSpreadAsync(new(
            "AAA", "BBB", AsOfDate: Cutoff, FormationLookbackDays: 30, StrictPriceBasis: true));
        Assert.Contains(PairTradingService.StrictPriceBasisUnavailableReason, response.Warnings);
        Assert.False(response.AccountingPriceBasis.HasValue);
        Assert.Equal(0, source.OrdinaryReads);
    }

    [Fact]
    public async Task DailySidecarIsNotAnIssuer_EvenWithSameFileHashAndAssertedVerifiedStatus()
    {
        string root = TestDataIsolationBootstrap.NewTempDirectory("TestPairStrictBasis");
        Directory.CreateDirectory(root);
        try
        {
            const string parquetName = "AAA.parquet";
            string parquet = Path.Combine(root, parquetName);
            byte[] bytes = [1, 2, 3];
            await File.WriteAllBytesAsync(parquet, bytes);
            string sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            string sidecar = parquet + ".pair-basis.v1.json";
            using var manager = new DuckDBConnectionManager();
            var provider = new ParquetDataService(manager, Options.Create(new MarketDataSettings { DailyDataPath = root }));

            Assert.Equal(PairAttestedReadStatus.MissingSidecar,
                (await provider.ReadAttestedPairRawBarsAsync("AAA", Cutoff)).Status);

            await File.WriteAllTextAsync(sidecar, """{"schema_version":1,"canonical_symbol":"AAA","timeframe":"D1","split_history":{"status":"Unverified"}}""");
            PairAttestedRawBarRead unverified = await provider.ReadAttestedPairRawBarsAsync("AAA", Cutoff);
            Assert.Equal(PairAttestedReadStatus.UnverifiedSource, unverified.Status);
            Assert.Null(unverified.Snapshot);

            await File.WriteAllTextAsync(sidecar,
                """{"schema_version":1,"canonical_symbol":"AAA","timeframe":"D1","split_history":{"status":"Verified"},"generation":{"sha256":"HASH","byte_length":3},"coverage":{"corporate_actions_complete":true}}""".Replace("HASH", sha, StringComparison.Ordinal));
            PairAttestedRawBarRead forged = await provider.ReadAttestedPairRawBarsAsync("AAA", Cutoff);
            Assert.Equal(PairAttestedReadStatus.UnsupportedEvidenceIssuer, forged.Status);
            Assert.Null(forged.Snapshot);

            await File.WriteAllTextAsync(sidecar, new string('a', 4097));
            Assert.Equal(PairAttestedReadStatus.InvalidSidecar,
                (await provider.ReadAttestedPairRawBarsAsync("AAA", Cutoff)).Status);
            await File.WriteAllTextAsync(sidecar, "{ malformed");
            Assert.Equal(PairAttestedReadStatus.InvalidSidecar,
                (await provider.ReadAttestedPairRawBarsAsync("AAA", Cutoff)).Status);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(parquet));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidConfiguredDailyPathDoesNotEscapeTheStrictRead()
    {
        var settings = new MarketDataSettings { DailyDataPath = "Data/Daily\0invalid" };
        using var manager = new DuckDBConnectionManager();
        var provider = new ParquetDataService(manager, Options.Create(settings));
        PairAttestedRawBarRead result = await provider.ReadAttestedPairRawBarsAsync("AAA", Cutoff);
        Assert.Equal(PairAttestedReadStatus.InvalidSidecar, result.Status);
        Assert.Null(result.Snapshot);

        var service = new PairTradingService(provider);
        PairSpreadAnalysisResponse spread = await service.AnalyzePairSpreadAsync(new(
            "AAA", "BBB", AsOfDate: Cutoff, FormationLookbackDays: 30, StrictPriceBasis: true));
        Assert.Contains(PairTradingService.StrictPriceBasisUnavailableReason, spread.Warnings);
        Assert.False(spread.AccountingPriceBasis.HasValue);
    }

    private static PairAttestedRawBarSnapshot BuildAttested(
        string symbol, DateOnly? endDate, DateOnly shareBasisDate, decimal factor)
    {
        var generation = new PairBarFileGeneration(new string('a', 64), 4096);
        ImmutableArray<PairRawBar> rows = BuildBars(symbol, 1m);
        var sessions = ImmutableArray.CreateBuilder<PairAttestedSession>(shareBasisDate.DayNumber - First.DayNumber + 1);
        foreach (PairRawBar bar in rows)
        {
            sessions.Add(new(bar.TradingDate, 1m));
        }

        if (shareBasisDate > Cutoff)
        {
            sessions.Add(new(shareBasisDate, factor));
        }

        return new(symbol, "trusted-synthetic-fixture", PairAttestedSourceBasis.LatestShareAdjusted,
            endDate, generation, generation, First, shareBasisDate, true, sessions.MoveToImmutable(), rows);
    }

    private sealed class FixtureAttestedSource(Func<string, DateOnly?, PairAttestedRawBarSnapshot> read) : IPairRawBarSource
    {
        public int OrdinaryReads { get; private set; }

        public int AttestedReads { get; private set; }

        public Task<ImmutableArray<PairRawBar>> ReadPairRawBarsAsync(
            string symbol, DateOnly? startDate = null, DateOnly? endDate = null, CancellationToken cancellationToken = default)
        {
            OrdinaryReads++;
            return Task.FromResult(BuildBars(symbol, 0m));
        }

        public ValueTask<PairAttestedRawBarRead> ReadAttestedPairRawBarsAsync(
            string symbol, DateOnly? endDate, CancellationToken cancellationToken = default)
        {
            AttestedReads++;
            return ValueTask.FromResult(new PairAttestedRawBarRead(PairAttestedReadStatus.Verified, read(symbol, endDate)));
        }
    }

    private sealed class OrdinarySource : IPairRawBarSource
    {
        public int OrdinaryReads { get; private set; }

        public Task<ImmutableArray<PairRawBar>> ReadPairRawBarsAsync(
            string symbol, DateOnly? startDate = null, DateOnly? endDate = null, CancellationToken cancellationToken = default)
        {
            OrdinaryReads++;
            return Task.FromResult(BuildBars(symbol, 0m));
        }
    }

    private static ImmutableArray<PairRawBar> BuildBars(string symbol, decimal splitFactor)
    {
        var bars = ImmutableArray.CreateBuilder<PairRawBar>(40);
        for (int i = 0; i < 40; i++)
        {
            decimal close = (symbol == "AAA" ? 100m + (i % 7) : 80m + (i % 3)) + i;
            bars.Add(new PairRawBar(First.AddDays(i), close, close + 1m, close - 1m, close, 1000, splitFactor, 0m));
        }

        return bars.MoveToImmutable();
    }
}
