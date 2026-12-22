using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Evaluation;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Run 2 of the backtest edge-verification plan: output-compatibility characterization (P2-3) and the additive output keys of sa_run_backtest.
/// Shares the throw-away data tree and helpers of <see cref="RunBacktestToolTests"/>.
/// </summary>
public sealed partial class RunBacktestToolTests
{
    // The stored series alternates up (even index) and down (odd index) closes from 2024-01-01, so a period ending on an up day
    // (2024-06-01, index 152) ends flat and one ending on a down day (2024-06-02, index 153) ends with the entry just filled.
    private const string FlatEndPeriod = ",\"startDate\":\"2024-02-01\",\"endDate\":\"2024-06-01\"";
    private const string OpenEndPeriod = ",\"startDate\":\"2024-02-01\",\"endDate\":\"2024-06-02\"";

    /// <summary>SHA-256 over every top-level property of the result except the additive keys named in <paramref name="ignored"/>.</summary>
    private static string OutputDigest(JsonElement result, params string[] ignored)
        => OutputDigestWithoutWarning(result, null, ignored);

    /// <summary>
    /// As <see cref="OutputDigest"/>, but the one warnings[] entry that starts with <paramref name="warningPrefix"/> is left out of the digested text (the other entries keep their exact
    /// raw text and order). Used where the digest was measured before an additive advisory existed: the old digest then proves that the advisory is the ONLY difference.
    /// </summary>
    private static string OutputDigestWithoutWarning(JsonElement result, string? warningPrefix, params string[] ignored)
    {
        var text = new StringBuilder();
        foreach (JsonProperty property in result.EnumerateObject())
        {
            if (ignored.Contains(property.Name, StringComparer.Ordinal))
            {
                continue;
            }

            string raw = property.Value.GetRawText();
            if (warningPrefix is not null && property.Name == "warnings")
            {
                raw = "[" + string.Join(",", property.Value.EnumerateArray().Where(w => !w.GetString()!.StartsWith(warningPrefix, StringComparison.Ordinal)).Select(w => w.GetRawText())) + "]";
            }

            text.Append(property.Name).Append(':').Append(raw).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static int WarningCount(JsonElement result, string prefix)
        => result.GetProperty("warnings").EnumerateArray().Count(w => w.GetString()!.StartsWith(prefix, StringComparison.Ordinal));

    private static decimal SumClosedNet(JsonElement result)
        => result.GetProperty("trades").GetProperty("items").EnumerateArray().Sum(trade => trade.GetProperty("closedNet").GetDecimal());

    private static decimal TotalPnL(JsonElement result) => result.GetProperty("report").GetProperty("totalPnL").GetProperty("value").GetDecimal();

    // ---- P2-3: output compatibility (the digests were measured before any production edit of Run 2) ----------------------------------

    [Fact]
    public async Task CharacterizationFlatEndOutputIsUnchanged()
    {
        var dispatcher = await StartAsync();

        JsonElement result = Result(await RunAsync(dispatcher, Conditions, FlatEndPeriod));

        Assert.Equal(TotalPnL(result), SumClosedNet(result));
        Assert.False(result.TryGetProperty("openPosition", out _));
        Assert.False(result.TryGetProperty("openPositionUnresolvedReason", out _));
        // This run closes only winners, so it carries the PROFIT_FACTOR_INFINITE advisory of the follow-up Run 2; without that one line the output is the one measured before (digest unchanged).
        Assert.Equal(1, WarningCount(result, BacktestAdvisory.ProfitFactorInfiniteCode + ":"));
        string digest = OutputDigestWithoutWarning(result, BacktestAdvisory.ProfitFactorInfiniteCode + ":");
        Assert.True(digest == "E4769F24100A02BB746A2BB63C4D542934D7175F98EF6DC29F0506A98075801E", "DIGEST=" + digest);
    }

    [Fact]
    public async Task CharacterizationOpenEndOutputIsUnchangedApartFromTheNewKey()
    {
        var dispatcher = await StartAsync();

        JsonElement result = Result(await RunAsync(dispatcher, Conditions, OpenEndPeriod));

        Assert.NotEqual(TotalPnL(result), SumClosedNet(result));
        Assert.False(result.TryGetProperty("openPositionUnresolvedReason", out _));
        // As above: the winners-only run carries the PROFIT_FACTOR_INFINITE line of the follow-up Run 2, and nothing else differs from the digest measured before.
        Assert.Equal(1, WarningCount(result, BacktestAdvisory.ProfitFactorInfiniteCode + ":"));
        string digest = OutputDigestWithoutWarning(result, BacktestAdvisory.ProfitFactorInfiniteCode + ":", "openPosition");
        Assert.True(digest == "849BA3652DFAF1211A6D6F4A64A04EB792883601AEE75E3018BD85F1B1DC4C5A", "DIGEST=" + digest);
    }

    // ---- openPosition (G-2) ------------------------------------------------------------------------------------------------------------

    // Close of the stored bar at index i: 101 + 0.5 k on the up day 2k, 100.5 + 0.5 k on the down day 2k + 1; its Open is the Close minus 0.2.
    private const decimal LastCloseOpenEnd = 138.5m;
    private const string ShortConditions = $$"""{"entryShort":{{Entry}},"exitShort":{{Exit}}}""";
    private const string LongOnlyConditions = $$"""{"entryLong":{{Entry}}}""";
    private const string CostAccount = ",\"account\":{\"commissionFlat\":1.0,\"commissionPerUnit\":0.005,\"slippageRatio\":0.0005}";

    [Fact]
    public async Task AnOpenLongIsDescribedAndTheReportTotalEqualsTheClosedTradesPlusItsUnrealizedNet()
    {
        var dispatcher = await StartAsync();

        JsonElement result = Result(await RunAsync(dispatcher, Conditions, OpenEndPeriod));

        JsonElement open = result.GetProperty("openPosition");
        Assert.Equal("Long", open.GetProperty("side").GetString());
        Assert.Equal("2024-06-02", open.GetProperty("entryDate").GetString());
        Assert.Equal("2024-06-02", open.GetProperty("valuationDate").GetString());
        Assert.Equal(1m, open.GetProperty("quantity").GetDecimal());
        Assert.Equal(LastCloseOpenEnd - 0.2m, open.GetProperty("entryPrice").GetDecimal());
        Assert.Equal(0m, open.GetProperty("entryFee").GetDecimal());
        Assert.Equal(0.2m, open.GetProperty("unrealizedNet").GetDecimal());
        Assert.True(open.GetProperty("isIncludedInReport").GetBoolean());
        Assert.Equal(TotalPnL(result), SumClosedNet(result) + open.GetProperty("unrealizedNet").GetDecimal());
        Assert.DoesNotContain(result.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.StartsWith("OPEN_POSITION_UNRESOLVED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheUnrealizedNetOfAnOpenLongIncludesTheEntryFeeAndTheSlippage()
    {
        var dispatcher = await StartAsync();

        JsonElement result = Result(await RunAsync(dispatcher, Conditions, OpenEndPeriod + CostAccount));

        JsonElement open = result.GetProperty("openPosition");
        decimal entryPrice = open.GetProperty("entryPrice").GetDecimal();
        decimal quantity = open.GetProperty("quantity").GetDecimal();
        decimal entryFee = open.GetProperty("entryFee").GetDecimal();
        Assert.Equal((LastCloseOpenEnd - 0.2m) * 1.0005m, entryPrice);
        Assert.Equal(1.005m, entryFee);
        Assert.Equal(((LastCloseOpenEnd - entryPrice) * quantity) - entryFee, open.GetProperty("unrealizedNet").GetDecimal());
        Assert.Equal(TotalPnL(result), SumClosedNet(result) + open.GetProperty("unrealizedNet").GetDecimal());
    }

    [Fact]
    public async Task AnOpenShortIsDescribedWithTheSameIdentity()
    {
        var dispatcher = await StartAsync();

        JsonElement result = Result(await RunAsync(dispatcher, ShortConditions, OpenEndPeriod + CostAccount));

        JsonElement open = result.GetProperty("openPosition");
        decimal entryPrice = open.GetProperty("entryPrice").GetDecimal();
        decimal quantity = open.GetProperty("quantity").GetDecimal();
        decimal entryFee = open.GetProperty("entryFee").GetDecimal();
        Assert.Equal("Short", open.GetProperty("side").GetString());
        Assert.Equal((LastCloseOpenEnd - 0.2m) * 0.9995m, entryPrice);
        Assert.Equal(((entryPrice - LastCloseOpenEnd) * quantity) - entryFee, open.GetProperty("unrealizedNet").GetDecimal());
        Assert.Equal(TotalPnL(result), SumClosedNet(result) + open.GetProperty("unrealizedNet").GetDecimal());
    }

    [Fact]
    public async Task AnOpenPositionWithoutAnyClosedTradeIsDescribed()
    {
        var dispatcher = await StartAsync();

        JsonElement result = Result(await RunAsync(dispatcher, LongOnlyConditions, OpenEndPeriod));

        Assert.Equal(0, result.GetProperty("trades").GetProperty("totalTrades").GetInt32());
        JsonElement open = result.GetProperty("openPosition");
        Assert.Equal(TotalPnL(result), open.GetProperty("unrealizedNet").GetDecimal());
        Assert.Equal(LastCloseOpenEnd - open.GetProperty("entryPrice").GetDecimal(), open.GetProperty("unrealizedNet").GetDecimal());
    }

    [Fact]
    public async Task ShortBorrowFeesAreInsideTheUnrealizedNetBecauseNoClosedTradeCarriesThem()
    {
        var dispatcher = await StartAsync();
        const string shortOnly = $$"""{"entryShort":{{Entry}}}""";

        JsonElement result = Result(await RunAsync(dispatcher, shortOnly, OpenEndPeriod + ",\"account\":{\"shortBorrowAnnualRate\":0.02}"));

        JsonElement open = result.GetProperty("openPosition");
        decimal entryPrice = open.GetProperty("entryPrice").GetDecimal();
        // The short entry fills on 2024-02-03 (index 33); the borrow fee is charged on each later bar through 2024-06-02 (index 153): 120 bars, one day each.
        decimal borrowFees = 120m * (entryPrice * 0.02m * (1m / 365m));
        Assert.Equal("2024-02-03", open.GetProperty("entryDate").GetString());
        Assert.Equal(entryPrice - LastCloseOpenEnd - borrowFees, open.GetProperty("unrealizedNet").GetDecimal(), 9);
        Assert.Equal(TotalPnL(result), SumClosedNet(result) + open.GetProperty("unrealizedNet").GetDecimal(), 9);
    }

    [Fact]
    public void OpenAtTheEndIsDecidedByTheSharedInMarketPredicateAndAnUnidentifiableEntryIsNeverGuessed()
    {
        var configuration = new BacktestConfiguration();
        DateTime day = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        byte[] hash = new byte[32];
        BacktestResult Build(ImmutableArray<BacktestFill> fills, ImmutableArray<BacktestTrade> trades, decimal marketValue, decimal heldMargin)
            => new(
                ImmutableArray<BacktestOrder>.Empty, fills, trades,
                ImmutableArray.Create(new EquityPoint(0, day, configuration.InitialCapital, configuration.InitialCapital, marketValue, heldMargin)),
                ImmutableArray<BacktestSignal>.Empty, configuration, RunStatus.Completed, "test", hash, isInsufficientData: false);
        var buy = new BacktestFill(1, 1, 0, day, OrderSide.Buy, 100m, 1m, 0m, 0m);

        BacktestResult flat = Build(ImmutableArray<BacktestFill>.Empty, ImmutableArray<BacktestTrade>.Empty, 0m, 0m);
        BacktestResult open = Build(ImmutableArray.Create(buy), ImmutableArray<BacktestTrade>.Empty, 100m, 0m);
        BacktestResult twoEntryFills = Build(ImmutableArray.Create(buy, buy), ImmutableArray<BacktestTrade>.Empty, 100m, 0m);
        BacktestResult wrongSide = Build(ImmutableArray.Create(buy), ImmutableArray<BacktestTrade>.Empty, -100m, 0m);
        BacktestResult empty = BacktestResult.CreateEmpty(configuration);

        Assert.False(BacktestOpenPosition.IsOpenAtEnd(flat));
        Assert.False(BacktestOpenPosition.IsOpenAtEnd(empty));
        Assert.True(BacktestOpenPosition.IsOpenAtEnd(open));
        Assert.Equal(OpenPositionStatus.None, BacktestOpenPosition.Read(flat).Status);
        Assert.Equal(OpenPositionStatus.None, BacktestOpenPosition.Read(empty).Status);
        Assert.Equal(OpenPositionStatus.Resolved, BacktestOpenPosition.Read(open).Status);
        Assert.Equal(OpenPositionStatus.Unresolved, BacktestOpenPosition.Read(twoEntryFills).Status);
        Assert.Null(BacktestOpenPosition.Read(twoEntryFills).Position);
        Assert.Equal(OpenPositionStatus.Unresolved, BacktestOpenPosition.Read(wrongSide).Status);
        Assert.Equal("UNMATCHED_ENTRY_COUNT", BacktestOpenPosition.Read(twoEntryFills).UnresolvedReason);
        Assert.Equal("ENTRY_SIDE_MARKET_VALUE_MISMATCH", BacktestOpenPosition.Read(wrongSide).UnresolvedReason);
        Assert.Null(BacktestOpenPosition.Read(open).UnresolvedReason);
        Assert.Null(BacktestOpenPosition.Read(flat).UnresolvedReason);
        Assert.Null(BacktestOpenPosition.Read(empty).UnresolvedReason);
        Assert.False(new SweepRun(null, false).OpenPositionAtEnd);
    }

    private const string CountWarning =
        "OPEN_POSITION_UNRESOLVED: The run ends with a position in the market, but its fills do not show exactly one unmatched entry fill, so openPosition is omitted; report.totalPnL still includes the position's mark-to-market.";
    private const string SideWarning =
        "OPEN_POSITION_UNRESOLVED: The run ends with a position in the market, but the side of the final entry fill does not match the sign of the final market value, so openPosition is omitted; report.totalPnL still includes the position's mark-to-market.";

    [Theory]
    [InlineData(true, false, "UNMATCHED_ENTRY_COUNT", CountWarning)]
    [InlineData(false, true, "ENTRY_SIDE_MARKET_VALUE_MISMATCH", SideWarning)]
    [InlineData(true, true, "UNMATCHED_ENTRY_COUNT", CountWarning)]
    public async Task UnresolvedPositionCarriesOnlyTheObservedReason_ThroughSingleRunWriter(
        bool countMismatch, bool sideMismatch, string expectedReason, string expectedWarning)
    {
        // Keep the real gateway's data, indicator evaluation and report. Only fixture fills are replaced,
        // after evaluation, so this is a writer exercise and not a claim about engine behaviour on market data.
        var normalDispatcher = await StartAsync();
        var runtime = McpServerComposition.Create(Configuration(), new LogSink(new StringWriter()),
            gatewayWrapper: target => OpenPositionFixtureGateway.Create(target, countMismatch, sideMismatch));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        JsonElement normal = Result(await RunAsync(normalDispatcher, Conditions, OpenEndPeriod));
        JsonElement unresolved = Result(await RunAsync(runtime.Dispatcher, Conditions, OpenEndPeriod));

        Assert.True(normal.TryGetProperty("openPosition", out _));
        Assert.False(normal.TryGetProperty("openPositionUnresolvedReason", out _));
        Assert.False(unresolved.TryGetProperty("openPosition", out _));
        Assert.Equal(expectedReason, unresolved.GetProperty("openPositionUnresolvedReason").GetString());
        string[] warnings = unresolved.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToArray();
        Assert.Equal(new[] { expectedWarning }.Concat(normal.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!)), warnings);
        Assert.Equal(OutputDigest(normal, "openPosition", "warnings"),
            OutputDigest(unresolved, "openPositionUnresolvedReason", "warnings"));
    }

    public class OpenPositionFixtureGateway : DispatchProxy
    {
        private IReadOnlyStockAnalyzerGateway _target = null!;
        private bool _countMismatch;
        private bool _sideMismatch;

        public static IReadOnlyStockAnalyzerGateway Create(
            IReadOnlyStockAnalyzerGateway target, bool countMismatch, bool sideMismatch)
        {
            var proxy = DispatchProxy.Create<IReadOnlyStockAnalyzerGateway, OpenPositionFixtureGateway>();
            var fixture = (OpenPositionFixtureGateway)(object)proxy;
            fixture._target = target;
            fixture._countMismatch = countMismatch;
            fixture._sideMismatch = sideMismatch;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IReadOnlyStockAnalyzerGateway.RunBacktestAsync))
                return ReplaceFillsAsync((BacktestRunSnapshot)args![0]!, (CancellationToken)args[1]!);
            return targetMethod.Invoke(_target, args);
        }

        private async Task<BacktestEvaluationArtifact> ReplaceFillsAsync(
            BacktestRunSnapshot snapshot, CancellationToken cancellationToken)
        {
            BacktestEvaluationArtifact original = await _target.RunBacktestAsync(snapshot, cancellationToken).ConfigureAwait(false);
            BacktestResult result = original.Result;
            var fills = result.Fills;
            Assert.True(BacktestOpenPosition.IsOpenAtEnd(result));
            Assert.Equal(OrderSide.Buy, fills[^1].Side);
            Assert.Equal(1, fills.Length - 2 * result.Trades.Length);
            if (_sideMismatch)
                fills = fills.SetItem(fills.Length - 1, fills[^1] with { Side = OrderSide.Sell });
            if (_countMismatch)
                fills = fills.Add(fills[^1]);

            var fixture = new BacktestResult(
                result.Orders, fills, result.Trades, result.EquityPoints, result.Signals, result.Configuration, result.Status,
                result.StrategyName, result.ReproducibilityHash, result.IsInsufficientData, result.Warnings, result.ComparisonCoverage);
            return new BacktestEvaluationArtifact(
                fixture, original.Report, original.RunFingerprint, original.Metadata, original.BootstrapDiagnostics, original.Sampling,
                original.RatioDrawdown, original.AmountDrawdown, original.ReportIdentity, original.RunDiagnostic);
        }
    }

    [Fact]
    public async Task ARunWithThirtyOrMoreTradesHasNoLowTradeCountWarning()
    {
        var dispatcher = await StartAsync();

        JsonElement result = Result(await RunAsync(dispatcher, Conditions, Period));

        Assert.True(result.GetProperty("trades").GetProperty("totalTrades").GetInt32() >= 30);
        Assert.DoesNotContain(result.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.StartsWith("LOW_TRADE_COUNT", StringComparison.Ordinal));
    }

    // ---- exitLevel, tradesOffset, volumeConstraint (F-5, F-6, F-8) ---------------------------------------------------------------------

    private const string TakeProfitRisk = ",\"riskManagement\":{\"takeProfitRatio\":0.002}";
    private static readonly string[] TradeColumnNames =
    {
        "tradeId", "side", "entryDate", "entryPrice", "exitDate", "exitPrice", "quantity", "closedGross", "closedNet", "entryFee", "exitFee",
        "holdingBars", "isForcedLiquidation", "entrySignal", "exitReason", "stopLevelAtExit", "mfePrice", "maePrice", "mfePercent", "maePercent",
    };

    [Fact]
    public async Task ExitLevelIsAbsentByDefaultAndPresentOnlyWhenAskedFor()
    {
        var dispatcher = await StartAsync();

        JsonElement without = Result(await RunAsync(dispatcher, Conditions, Period + TakeProfitRisk));
        JsonElement with = Result(await RunAsync(dispatcher, Conditions, Period + TakeProfitRisk + ",\"includeExitLevel\":true"));

        JsonElement[] plain = without.GetProperty("trades").GetProperty("items").EnumerateArray().ToArray();
        JsonElement[] levelled = with.GetProperty("trades").GetProperty("items").EnumerateArray().ToArray();
        Assert.NotEmpty(plain);
        Assert.All(plain, trade => Assert.False(trade.TryGetProperty("exitLevel", out _)));
        Assert.Equal(plain.Length, levelled.Length);
        Assert.Contains(levelled, trade => trade.GetProperty("exitReason").GetString() == "Take-Profit breach");
        foreach (JsonElement trade in levelled)
        {
            if (trade.GetProperty("exitReason").GetString() == "Take-Profit breach")
            {
                Assert.Equal(trade.GetProperty("entryPrice").GetDecimal() * 1.002m, trade.GetProperty("exitLevel").GetDecimal());
            }
            else
            {
                Assert.Equal(JsonValueKind.Null, trade.GetProperty("exitLevel").ValueKind);
            }
        }

        // Everything else in the result is identical: the flag only adds the key.
        Assert.Equal(without.GetProperty("reproducibilityHash").GetString(), with.GetProperty("reproducibilityHash").GetString());
        Assert.Equal(without.GetProperty("runFingerprint").GetProperty("sha256").GetString(), with.GetProperty("runFingerprint").GetProperty("sha256").GetString());
    }

    [Fact]
    public async Task CompactRowsAppendTheExitLevelColumnLastOnlyWhenAskedFor()
    {
        var dispatcher = await StartAsync();

        JsonElement without = Result(await RunAsync(dispatcher, Conditions, Period + TakeProfitRisk + ",\"compactRows\":true"));
        JsonElement with = Result(await RunAsync(dispatcher, Conditions, Period + TakeProfitRisk + ",\"compactRows\":true,\"includeExitLevel\":true"));

        string[] plainColumns = without.GetProperty("trades").GetProperty("columns").EnumerateArray().Select(c => c.GetString()!).ToArray();
        string[] levelColumns = with.GetProperty("trades").GetProperty("columns").EnumerateArray().Select(c => c.GetString()!).ToArray();
        Assert.Equal(TradeColumnNames, plainColumns);
        Assert.Equal(TradeColumnNames.Append("exitLevel").ToArray(), levelColumns);
        JsonElement firstPlain = without.GetProperty("trades").GetProperty("rows")[0];
        JsonElement firstLevel = with.GetProperty("trades").GetProperty("rows")[0];
        Assert.Equal(plainColumns.Length, firstPlain.GetArrayLength());
        Assert.Equal(levelColumns.Length, firstLevel.GetArrayLength());
        for (int i = 0; i < plainColumns.Length; i++)
        {
            Assert.Equal(firstPlain[i].GetRawText(), firstLevel[i].GetRawText());
        }
    }

    [Fact]
    public async Task TradesOffsetPagesThroughTheClosedTradesAndItsBoundariesAreFixed()
    {
        var dispatcher = await StartAsync();
        JsonElement all = Result(await RunAsync(dispatcher, Conditions, Period));
        JsonElement allTrades = all.GetProperty("trades");
        int total = allTrades.GetProperty("totalTrades").GetInt32();
        Assert.True(total > 10, "the fixture should produce more than ten trades");
        long[] ids = allTrades.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("tradeId").GetInt64()).ToArray();
        Assert.False(allTrades.TryGetProperty("tradesOffset", out _));

        JsonElement middle = Result(await RunAsync(dispatcher, Conditions, Period + ",\"tradesOffset\":3,\"maxReturnedTrades\":4")).GetProperty("trades");
        Assert.Equal(ids.Skip(3).Take(4).ToArray(), middle.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("tradeId").GetInt64()).ToArray());
        Assert.Equal(4, middle.GetProperty("returnedTrades").GetInt32());
        Assert.True(middle.GetProperty("truncated").GetBoolean());
        Assert.Equal(3, middle.GetProperty("tradesOffset").GetInt32());

        JsonElement tail = Result(await RunAsync(dispatcher, Conditions, Period + $",\"tradesOffset\":{total - 2},\"maxReturnedTrades\":5")).GetProperty("trades");
        Assert.Equal(2, tail.GetProperty("returnedTrades").GetInt32());
        Assert.False(tail.GetProperty("truncated").GetBoolean());

        foreach (int offset in new[] { total, total + 50 })
        {
            JsonElement past = Result(await RunAsync(dispatcher, Conditions, Period + $",\"tradesOffset\":{offset}")).GetProperty("trades");
            Assert.Equal(0, past.GetProperty("items").GetArrayLength());
            Assert.Equal(0, past.GetProperty("returnedTrades").GetInt32());
            Assert.False(past.GetProperty("truncated").GetBoolean());
            Assert.Equal(total, past.GetProperty("totalTrades").GetInt32());
        }

        JsonDocument negative = await RunAsync(dispatcher, Conditions, Period + ",\"tradesOffset\":-1");
        Assert.Equal("INVALID_ARGUMENT", Code(negative));
        Assert.Equal("tradesOffset", Param(negative));
    }

    [Fact]
    public async Task VolumeConstraintIsReportedOnlyWhenNamedAndAlwaysWithItsCount()
    {
        var dispatcher = await StartAsync();

        JsonElement unnamed = Result(await RunAsync(dispatcher, Conditions, Period));
        JsonElement roomy = Result(await RunAsync(dispatcher, Conditions, Period + ",\"account\":{\"maxVolumeParticipationRatio\":0.5}"));
        JsonElement tight = Result(await RunAsync(dispatcher, Conditions, Period + ",\"account\":{\"maxVolumeParticipationRatio\":0.5,\"sizingParameter\":600}"));

        Assert.False(unnamed.TryGetProperty("volumeConstraint", out _));
        JsonElement roomyConstraint = roomy.GetProperty("volumeConstraint");
        Assert.Equal(0.5m, roomyConstraint.GetProperty("maxParticipationRatio").GetDecimal());
        Assert.Equal("RejectIfExceeds", roomyConstraint.GetProperty("mode").GetString());
        Assert.Equal(0, roomyConstraint.GetProperty("rejectedOrderCount").GetInt32());
        Assert.True(tight.GetProperty("volumeConstraint").GetProperty("rejectedOrderCount").GetInt32() > 0);
    }
}
