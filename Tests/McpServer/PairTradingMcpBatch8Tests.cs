#nullable enable

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class PairTradingMcpBatch8Tests : IDisposable
{
    private readonly string _emptyRoot = Path.Combine(Path.GetTempPath(), "SaMcpPairB8-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_emptyRoot))
        {
            Directory.Delete(_emptyRoot, recursive: true);
        }
    }

    public class FakePairHeavyGatewayProxy : DispatchProxy
    {
        public Func<PairScreenRequest, CancellationToken, Task<PairScreenResponse>>? ScreenHandler { get; set; }

        public Func<PairBacktestRequest, CancellationToken, Task<PairBacktestResponse>>? BacktestHandler { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
            {
                throw new InvalidOperationException("Target method was null.");
            }

            if (targetMethod.Name == nameof(IReadOnlyStockAnalyzerGateway.RunPairScreeningAsync)
                && args is { Length: 2 }
                && args[0] is PairScreenRequest screenRequest
                && args[1] is CancellationToken screenCt)
            {
                if (ScreenHandler is null)
                {
                    throw new NotSupportedException("ScreenHandler was not configured.");
                }

                return ScreenHandler(screenRequest, screenCt);
            }

            if (targetMethod.Name == nameof(IReadOnlyStockAnalyzerGateway.RunPairBacktestAsync)
                && args is { Length: 2 }
                && args[0] is PairBacktestRequest backtestRequest
                && args[1] is CancellationToken backtestCt)
            {
                if (BacktestHandler is null)
                {
                    throw new NotSupportedException("BacktestHandler was not configured.");
                }

                return BacktestHandler(backtestRequest, backtestCt);
            }

            throw new NotSupportedException($"Unexpected gateway invocation: {targetMethod.Name}");
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public ManualTimeProvider(DateTimeOffset startUtc) => _utcNow = startUtc;

        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    private static (IReadOnlyStockAnalyzerGateway Gateway, FakePairHeavyGatewayProxy Proxy) CreateFakeGateway()
    {
        IReadOnlyStockAnalyzerGateway gateway = DispatchProxy.Create<IReadOnlyStockAnalyzerGateway, FakePairHeavyGatewayProxy>();
        var proxy = (FakePairHeavyGatewayProxy)(object)gateway;
        return (gateway, proxy);
    }

    private static JsonElement ParseJson(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static PairScreenResponse CreateSampleScreenResponse(ImmutableArray<string>? warnings = null)
    {
        PairCanonicalKey pair = PairCanonicalKey.Create("7203-T", "7267-T");
        var candidate = new PairScreenCandidate(
            Pair: pair,
            GateClassification: CointegrationGateClassification.CointegratedStationary,
            RawPValue: HonestValue<double?>.Calculated(0.0042),
            AdjustedQValue: HonestValue<double?>.Calculated(0.0126),
            HedgeRatioOls: HonestValue<double?>.Calculated(1.15234),
            HedgeRatioTls: HonestValue<double?>.Calculated(1.16123),
            OuHalfLifeDays: HonestValue<double?>.Calculated(9.85),
            LatestZScore: HonestValue<double?>.Calculated(-2.1456),
            PriceBasisStatus: HonestValue<string?>.Calculated("VerifiedDualBasis"));

        return new PairScreenResponse(
            AsOfDate: new DateOnly(2026, 3, 27),
            EvaluatedSymbolCount: 3,
            PreFilterPairCount: 3,
            EvaluatedPairCount: 2,
            SignificantPairCount: 1,
            Candidates: ImmutableArray.Create(candidate),
            IsTruncated: false,
            ResultHandleId: null,
            ExcludedReasonCounts: ImmutableDictionary<string, int>.Empty
                .Add("DIFFERENT_SECTOR", 1)
                .Add("INSUFFICIENT_HISTORY", 0),
            Warnings: warnings ?? ImmutableArray.Create("PRICE_BASIS_OK"));
    }

    private static PairBacktestResponse CreateSampleBacktestResponse(int tradeCount = 2, ImmutableArray<string>? warnings = null)
    {
        PairCanonicalKey pair = PairCanonicalKey.Create("7203-T", "7267-T");
        var tradesBuilder = ImmutableArray.CreateBuilder<PairTradeRecord>(tradeCount);
        for (int i = 1; i <= tradeCount; i++)
        {
            tradesBuilder.Add(new PairTradeRecord(
                TradeNumber: i,
                Side: i % 2 == 1 ? PairPositionSide.LongYShortX : PairPositionSide.ShortYLongX,
                EntryDate: new DateOnly(2026, 1, 5).AddDays(i * 5),
                ExitDate: new DateOnly(2026, 1, 9).AddDays(i * 5),
                HoldingTradingDays: 4,
                SharesY: 300,
                SharesX: 600,
                EntryPriceY: 3000.25m,
                EntryPriceX: 1500.50m,
                ExitPriceY: 3090.75m,
                ExitPriceX: 1480.25m,
                GrossPnl: 39_300.50m,
                TransactionCosts: 540.25m,
                BorrowCosts: 112.10m,
                NetDividends: 0m,
                NetPnl: 38_648.15m,
                ExitReason: "MeanReversionExit"));
        }

        var sensitivity = ImmutableArray.Create(
            new PairCostSensitivityCell(
                OneWayCostBps: 5.0,
                AnnualBorrowRatePercent: 1.0,
                NetTotalPnl: HonestValue<decimal?>.Calculated(78_200.50m),
                NetReturnRatio: HonestValue<double?>.Calculated(0.0391),
                NetSharpeRatio: HonestValue<double?>.Calculated(1.62)),
            new PairCostSensitivityCell(
                OneWayCostBps: 15.0,
                AnnualBorrowRatePercent: 3.0,
                NetTotalPnl: HonestValue<decimal?>.Calculated(77_296.30m),
                NetReturnRatio: HonestValue<double?>.Calculated(0.0386),
                NetSharpeRatio: HonestValue<double?>.Calculated(1.55)));

        return new PairBacktestResponse(
            Pair: pair,
            SymbolY: "7203-T",
            SymbolX: "7267-T",
            FormationStartDate: new DateOnly(2025, 1, 6),
            FormationEndDate: new DateOnly(2025, 12, 30),
            TradingStartDate: new DateOnly(2026, 1, 5),
            TradingEndDate: new DateOnly(2026, 3, 27),
            AllocatedGrossCapital: 2_000_000.50m,
            CapitalBaseMode: PairCapitalBaseMode.GrossNotional,
            TotalTrades: tradeCount,
            WinRate: HonestValue<double?>.Calculated(1.0),
            GrossTotalPnl: HonestValue<decimal?>.Calculated(78_601.00m),
            NetTotalPnl: HonestValue<decimal?>.Calculated(77_296.30m),
            GrossReturnRatio: HonestValue<double?>.Calculated(0.0393),
            NetReturnRatio: HonestValue<double?>.Calculated(0.038648),
            GrossSharpeRatio: HonestValue<double?>.Calculated(1.68),
            NetSharpeRatio: HonestValue<double?>.Calculated(1.55),
            GrossSortinoRatio: HonestValue<double?>.Calculated(2.10),
            NetSortinoRatio: HonestValue<double?>.Calculated(1.95),
            MaxDrawdownRatio: HonestValue<double?>.Calculated(-0.0125),
            ProfitFactor: HonestValue<double?>.Unassessed("No losing trades in sample."),
            AnnualizedTurnover: HonestValue<double?>.Calculated(4.25),
            DelayedCloseNetReturnRatio: HonestValue<double?>.Calculated(0.0361),
            Trades: tradesBuilder.ToImmutable(),
            CostSensitivityGrid: sensitivity,
            Warnings: warnings ?? ImmutableArray.Create("BORROW_RATE_DEFAULT"));
    }

    // ---- ScreenCointegratedPairsTool ----------------------------------------------------------------------------------

    [Fact]
    public void ScreenCointegratedPairsTool_Metadata_MatchesContractAndCanonicalExample()
    {
        var (gateway, _) = CreateFakeGateway();
        IMcpTool tool = new ScreenCointegratedPairsTool(gateway, new McpLimits(), new PairScreeningResultStore());

        Assert.Equal("sa_screen_cointegrated_pairs", tool.Name);
        Assert.True(tool.IsHeavy);
        Assert.True(tool.IsReadOnly);
        Assert.False(tool.IsDestructive);
        Assert.False(tool.IsExecution);
        Assert.Contains(ToolJson.DocLink(tool.Name), tool.Description, StringComparison.Ordinal);
        Assert.NotNull(tool.MisnamedArgumentHints);
        Assert.True(tool.MisnamedArgumentHints!.ContainsKey("endDate"));
        Assert.NotNull(tool.ExampleArgumentsJson);
        Assert.DoesNotContain("\n", tool.ExampleArgumentsJson!, StringComparison.Ordinal);

        JsonElement example = ParseJson(tool.ExampleArgumentsJson!);
        string[] exampleSymbols = example.GetProperty("symbols").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(new[] { "7203-T", "7267-T", "7201-T" }, exampleSymbols);

        JsonElement schema = ParseJson(tool.InputSchemaJson);
        Assert.Contains(
            "JPX_TSE",
            schema.GetProperty("properties").GetProperty("marketProfileId").GetProperty("description").GetString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScreenCointegratedPairsTool_InvokeAsync_MapsRequestAndSerializesCandidates()
    {
        var (gateway, proxy) = CreateFakeGateway();
        PairScreenRequest? captured = null;
        proxy.ScreenHandler = (req, _) =>
        {
            captured = req;
            return Task.FromResult(CreateSampleScreenResponse());
        };

        var store = new PairScreeningResultStore(new ManualTimeProvider(new DateTimeOffset(2026, 3, 27, 9, 0, 0, TimeSpan.Zero)));
        var tool = new ScreenCointegratedPairsTool(gateway, new McpLimits(), store, compactDefaults: true);
        JsonElement args = ParseJson("""
            {
              "symbols": ["7203.t", "7267.t", "7203-T", "7201.t"],
              "asOfDate": "2026-03-27",
              "formationLookbackDays": 180,
              "bhFdrAlpha": 0.03,
              "requireSameSector": false,
              "strictPriceBasis": true,
              "marketProfileId": "JPX_TSE",
              "maxReturnedPairs": 5,
              "storeResult": false
            }
            """);

        string json = await tool.InvokeAsync(args, CancellationToken.None);

        Assert.NotNull(captured);
        Assert.Equal(new[] { "7203-T", "7267-T", "7201-T" }, captured!.Symbols.ToArray());
        Assert.Equal(new DateOnly(2026, 3, 27), captured.AsOfDate);
        Assert.Equal(180, captured.FormationLookbackDays);
        Assert.Equal(0.03, captured.BhFdrAlpha);
        Assert.False(captured.RequireSameSector);
        Assert.True(captured.StrictPriceBasis);
        Assert.Equal("JPX_TSE", captured.MarketProfileId);
        Assert.Equal(5, captured.MaxReturnedPairs);
        Assert.Equal(0, store.Count);

        JsonElement root = ParseJson(json);
        Assert.Equal("2026-03-27", root.GetProperty("asOfDate").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("resultHandleId").ValueKind);
        Assert.Equal(1, root.GetProperty("candidates").GetArrayLength());
        Assert.Equal("7203-T__7267-T", root.GetProperty("candidates")[0].GetProperty("pairId").GetString());
        Assert.Equal(1.1523, root.GetProperty("candidates")[0].GetProperty("hedgeRatioOls").GetProperty("value").GetDouble());
        Assert.Equal(1, root.GetProperty("excludedReasonCounts").GetProperty("DIFFERENT_SECTOR").GetInt32());
        Assert.Equal(McpDisclaimerConstants.ResearchNotAdvice, root.GetProperty("disclaimer").GetString());
    }

    [Fact]
    public async Task ScreenCointegratedPairsTool_InvokeAsync_StoresHandleWhenStoreResultIsTrue()
    {
        var (gateway, proxy) = CreateFakeGateway();
        proxy.ScreenHandler = (_, _) => Task.FromResult(CreateSampleScreenResponse());

        var store = new PairScreeningResultStore(new ManualTimeProvider(new DateTimeOffset(2026, 3, 27, 9, 0, 0, TimeSpan.Zero)));
        var tool = new ScreenCointegratedPairsTool(gateway, new McpLimits(), store);

        string json = await tool.InvokeAsync(
            ParseJson("""{"symbols":["7203-T","7267-T"],"storeResult":true}"""),
            CancellationToken.None);

        JsonElement root = ParseJson(json);
        string? handleId = root.GetProperty("resultHandleId").GetString();
        Assert.Equal("pair_scr_000001", handleId);
        Assert.Equal(1, store.Count);
        Assert.True(store.TryGet(handleId, out PairScreenResponse? stored));
        Assert.Equal(1, stored.SignificantPairCount);
    }

    [Fact]
    public async Task ScreenCointegratedPairsTool_InvokeAsync_RejectsTooFewDistinctSymbolsAfterDedup()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new ScreenCointegratedPairsTool(gateway, new McpLimits(), new PairScreeningResultStore());

        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbols":["7203.t","7203-T"]}"""), CancellationToken.None));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Equal("symbols", ex.Parameter);
    }

    [Fact]
    public async Task ScreenCointegratedPairsTool_InvokeAsync_EnforcesSymbolAndPairCountLimits()
    {
        var (gateway, _) = CreateFakeGateway();
        var limits = new McpLimits { MaxPairScreenSymbols = 4, MaxPairScreenPairs = 3 };
        var tool = new ScreenCointegratedPairsTool(gateway, limits, new PairScreeningResultStore());

        // 5 distinct symbols > MaxPairScreenSymbols(4) -> LIMIT_EXCEEDED
        ToolException tooManySymbols = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbols":["AAA","BBB","CCC","DDD","EEE"]}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.LimitExceeded, tooManySymbols.Code);
        Assert.Equal("symbols", tooManySymbols.Parameter);

        // 4 distinct symbols -> 6 pairs > MaxPairScreenPairs(3) -> LIMIT_EXCEEDED
        ToolException tooManyPairs = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbols":["AAA","BBB","CCC","DDD"]}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.LimitExceeded, tooManyPairs.Code);
        Assert.Equal("symbols", tooManyPairs.Parameter);
    }

    [Fact]
    public async Task ScreenCointegratedPairsTool_InvokeAsync_RejectsInvalidAlphaTypeAndControlChars()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new ScreenCointegratedPairsTool(gateway, new McpLimits(), new PairScreeningResultStore());

        ToolException badAlpha = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbols":["7203-T","7267-T"],"bhFdrAlpha":1.0}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, badAlpha.Code);
        Assert.Equal("bhFdrAlpha", badAlpha.Parameter);

        ToolException badType = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbols":"7203-T"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, badType.Code);
        Assert.Equal("symbols", badType.Parameter);

        ToolException badElem = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbols":["7203-T",123]}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, badElem.Code);

        ToolException badCtrl = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbols":["7203-T","7267-T"],"marketProfileId":"JPX_TSE\n"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, badCtrl.Code);
        Assert.Equal("marketProfileId", badCtrl.Parameter);
    }

    [Fact]
    public async Task ScreenCointegratedPairsTool_InvokeAsync_MapsDomainExceptionsWithoutLeakingPaths()
    {
        var (gateway, proxy) = CreateFakeGateway();
        proxy.ScreenHandler = (_, _) => Task.FromException<PairScreenResponse>(
            new InvalidOperationException(@"Cannot open C:\Users\TestUser\My Folder\screen.parquet for universe"));

        var tool = new ScreenCointegratedPairsTool(gateway, new McpLimits(), new PairScreeningResultStore());
        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbols":["7203-T","7267-T"]}"""), CancellationToken.None));

        Assert.Equal(ToolErrorCodes.DataUnavailable, ex.Code);
        Assert.DoesNotContain("TestUser", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("My Folder", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("screen.parquet", ex.Message, StringComparison.Ordinal);
        Assert.Contains("[redacted-path]", ex.Message, StringComparison.Ordinal);
    }

    // ---- BacktestPairStrategyTool -------------------------------------------------------------------------------------

    [Fact]
    public void BacktestPairStrategyTool_Metadata_MatchesContractAndCanonicalExample()
    {
        var (gateway, _) = CreateFakeGateway();
        IMcpTool tool = new BacktestPairStrategyTool(gateway, new McpLimits());

        Assert.Equal("sa_backtest_pair_strategy", tool.Name);
        Assert.True(tool.IsHeavy);
        Assert.True(tool.IsReadOnly);
        Assert.False(tool.IsDestructive);
        Assert.False(tool.IsExecution);
        Assert.Contains(ToolJson.DocLink(tool.Name), tool.Description, StringComparison.Ordinal);
        Assert.NotNull(tool.MisnamedArgumentHints);
        Assert.True(tool.MisnamedArgumentHints!.ContainsKey("fromDate"));
        Assert.NotNull(tool.ExampleArgumentsJson);
        Assert.DoesNotContain("\n", tool.ExampleArgumentsJson!, StringComparison.Ordinal);

        JsonElement example = ParseJson(tool.ExampleArgumentsJson!);
        Assert.Equal("7203-T", example.GetProperty("symbolY").GetString());
        Assert.Equal("7267-T", example.GetProperty("symbolX").GetString());

        JsonElement schema = ParseJson(tool.InputSchemaJson);
        Assert.Contains(
            "JPX_TSE",
            schema.GetProperty("properties").GetProperty("marketProfileId").GetProperty("description").GetString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task BacktestPairStrategyTool_InvokeAsync_MapsRequestAndSerializesExactDecimalsAndGrid()
    {
        var (gateway, proxy) = CreateFakeGateway();
        PairBacktestRequest? captured = null;
        proxy.BacktestHandler = (req, _) =>
        {
            captured = req;
            return Task.FromResult(CreateSampleBacktestResponse(tradeCount: 2));
        };

        var tool = new BacktestPairStrategyTool(gateway, new McpLimits());
        JsonElement args = ParseJson("""
            {
              "symbolY": "7203.t",
              "symbolX": "7267.t",
              "startDate": "2026-01-05",
              "endDate": "2026-03-27",
              "formationLookbackDays": 200,
              "tradingPeriodDays": 60,
              "zScoreWindow": 15,
              "entryZ": 2.1,
              "exitZ": 0.4,
              "stopZ": 3.6,
              "biasZ": 1.0,
              "cooldownTradingDays": 3,
              "maxHoldingTradingDays": 30,
              "allocatedGrossCapital": 2500000.25,
              "capitalBaseMode": "SingleLeg",
              "riskFreeRateAnnualPercent": 0.25,
              "oneWayCostBps": 10.5,
              "annualBorrowRatePercent": 2.5,
              "lotSizeYOverride": 100,
              "lotSizeXOverride": 100,
              "includeDelayedCloseRobustnessTest": true,
              "marketProfileId": "JPX_TSE",
              "strictPriceBasis": true,
              "maxReturnedTrades": 10
            }
            """);

        string json = await tool.InvokeAsync(args, CancellationToken.None);

        Assert.NotNull(captured);
        Assert.Equal("7203-T", captured!.SymbolY);
        Assert.Equal("7267-T", captured.SymbolX);
        Assert.Equal(new DateOnly(2026, 1, 5), captured.StartDate);
        Assert.Equal(new DateOnly(2026, 3, 27), captured.EndDate);
        Assert.Equal(200, captured.FormationLookbackDays);
        Assert.Equal(60, captured.TradingPeriodDays);
        Assert.Equal(15, captured.ZScoreWindow);
        Assert.Equal(3, captured.CooldownTradingDays);
        Assert.Equal(30, captured.MaxHoldingTradingDays);
        Assert.Equal(2500000.25m, captured.AllocatedGrossCapital);
        Assert.Equal(PairCapitalBaseMode.SingleLeg, captured.CapitalBaseMode);
        Assert.Equal(0.25, captured.RiskFreeRateAnnualPercent);
        Assert.Equal(10.5, captured.OneWayCostBps);
        Assert.Equal(2.5, captured.AnnualBorrowRatePercent);
        Assert.True(captured.IncludeDelayedCloseRobustnessTest);
        Assert.Equal("JPX_TSE", captured.MarketProfileId);
        Assert.True(captured.StrictPriceBasis);

        JsonElement root = ParseJson(json);
        Assert.Equal("7203-T__7267-T", root.GetProperty("pairId").GetString());
        Assert.Equal(2_000_000.50m, root.GetProperty("allocatedGrossCapital").GetDecimal());
        Assert.Equal(77_296.30m, root.GetProperty("netTotalPnl").GetProperty("value").GetDecimal());
        Assert.Equal(2, root.GetProperty("returnedTradeCount").GetInt32());
        Assert.False(root.GetProperty("tradesTruncated").GetBoolean());
        Assert.Equal(38_648.15m, root.GetProperty("trades")[0].GetProperty("netPnl").GetDecimal());
        Assert.Equal(2, root.GetProperty("costSensitivityGrid").GetArrayLength());
        Assert.Equal(78_200.50m, root.GetProperty("costSensitivityGrid")[0].GetProperty("netTotalPnl").GetProperty("value").GetDecimal());
        Assert.Equal("Unassessed", root.GetProperty("profitFactor").GetProperty("status").GetString());
        Assert.Equal(McpDisclaimerConstants.ResearchNotAdvice, root.GetProperty("disclaimer").GetString());
    }

    [Fact]
    public async Task BacktestPairStrategyTool_InvokeAsync_TruncatesTradesAtMaxReturnedTrades()
    {
        var (gateway, proxy) = CreateFakeGateway();
        proxy.BacktestHandler = (_, _) => Task.FromResult(CreateSampleBacktestResponse(tradeCount: 5));

        var tool = new BacktestPairStrategyTool(gateway, new McpLimits());
        string json = await tool.InvokeAsync(
            ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T","maxReturnedTrades":2}"""),
            CancellationToken.None);

        JsonElement root = ParseJson(json);
        Assert.Equal(5, root.GetProperty("totalTrades").GetInt32());
        Assert.Equal(2, root.GetProperty("returnedTradeCount").GetInt32());
        Assert.True(root.GetProperty("tradesTruncated").GetBoolean());
        Assert.Equal(2, root.GetProperty("trades").GetArrayLength());
    }

    [Fact]
    public async Task BacktestPairStrategyTool_InvokeAsync_RejectsStartDateAfterEndDate()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new BacktestPairStrategyTool(gateway, new McpLimits());

        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T","startDate":"2026-04-01","endDate":"2026-03-01"}"""),
                CancellationToken.None));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Equal("startDate", ex.Parameter);
    }

    [Fact]
    public async Task BacktestPairStrategyTool_InvokeAsync_RejectsInvalidCapitalBaseModeAndNegativeCosts()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new BacktestPairStrategyTool(gateway, new McpLimits());

        ToolException badMode = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T","capitalBaseMode":"InvalidMode"}"""),
                CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, badMode.Code);
        Assert.Equal("capitalBaseMode", badMode.Parameter);

        ToolException negCost = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T","oneWayCostBps":-1.0}"""),
                CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, negCost.Code);
        Assert.Equal("oneWayCostBps", negCost.Parameter);

        ToolException negBorrow = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T","annualBorrowRatePercent":-0.5}"""),
                CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, negBorrow.Code);
        Assert.Equal("annualBorrowRatePercent", negBorrow.Parameter);
    }

    [Fact]
    public async Task BacktestPairStrategyTool_InvokeAsync_EnforcesMaxReturnedTradesLimit()
    {
        var (gateway, _) = CreateFakeGateway();
        var limits = new McpLimits { MaxPairBacktestTrades = 50 };
        var tool = new BacktestPairStrategyTool(gateway, limits);

        ToolException tooLow = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T","maxReturnedTrades":-1}"""),
                CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, tooLow.Code);

        ToolException tooHigh = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T","maxReturnedTrades":51}"""),
                CancellationToken.None));
        Assert.Equal(ToolErrorCodes.LimitExceeded, tooHigh.Code);
    }

    [Fact]
    public async Task BacktestPairStrategyTool_InvokeAsync_RejectsIdenticalPairAndBadZOrder()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new BacktestPairStrategyTool(gateway, new McpLimits());

        ToolException samePair = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203-T","symbolX":"7203.t"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, samePair.Code);
        Assert.Equal("symbolX", samePair.Parameter);

        ToolException badZ = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T","entryZ":1.5,"exitZ":0.5,"biasZ":1.6,"stopZ":3.5}"""),
                CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, badZ.Code);
    }

    [Fact]
    public async Task BacktestPairStrategyTool_InvokeAsync_MapsDomainExceptionsWithoutLeakingPaths()
    {
        var (gateway, proxy) = CreateFakeGateway();
        proxy.BacktestHandler = (_, _) => Task.FromException<PairBacktestResponse>(
            new KeyNotFoundException("No data under /srv/data/7203.parquet"));

        var tool = new BacktestPairStrategyTool(gateway, new McpLimits());
        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T"}"""), CancellationToken.None));

        Assert.Equal(ToolErrorCodes.SymbolNotFound, ex.Code);
        Assert.DoesNotContain("/srv", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("7203.parquet", ex.Message, StringComparison.Ordinal);
        Assert.Contains("[redacted-path]", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BacktestPairStrategyTool_InvokeAsync_RejectsExcessiveOneWayCostBps()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new BacktestPairStrategyTool(gateway, new McpLimits());

        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T","oneWayCostBps":1e30}"""),
                CancellationToken.None));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Equal("oneWayCostBps", ex.Parameter);
    }

    [Fact]
    public async Task BacktestPairStrategyTool_InvokeAsync_ZeroMaxReturnedTradesEmitsEmptyArrayAndTruncatedFlag()
    {
        var (gateway, proxy) = CreateFakeGateway();
        proxy.BacktestHandler = (_, _) => Task.FromResult(CreateSampleBacktestResponse(tradeCount: 3));

        var tool = new BacktestPairStrategyTool(gateway, new McpLimits());
        string json = await tool.InvokeAsync(
            ParseJson("""{"symbolY":"7203-T","symbolX":"7267-T","maxReturnedTrades":0}"""),
            CancellationToken.None);

        JsonElement root = ParseJson(json);
        Assert.Equal(3, root.GetProperty("totalTrades").GetInt32());
        Assert.Equal(0, root.GetProperty("returnedTradeCount").GetInt32());
        Assert.True(root.GetProperty("tradesTruncated").GetBoolean());
        Assert.Equal(JsonValueKind.Array, root.GetProperty("trades").ValueKind);
        Assert.Equal(0, root.GetProperty("trades").GetArrayLength());
    }

    // ---- Registration, Catalog, Aliases, SearchToolsTool Integration --------------------------------------------------

    [Fact]
    public void McpToolsetProfilesAndCatalog_RegisterPairTradingProfileWithFiveTools()
    {
        Assert.Equal("pair-trading", McpToolsetProfiles.PairTrading);
        Assert.Contains(McpToolsetProfiles.PairTrading, McpToolsetProfiles.AllowedProfiles);
        Assert.Contains(McpToolsetProfiles.PairTrading, McpToolsetProfiles.SelectableProfiles);
        Assert.True(McpToolsetProfiles.TryParse("pair-trading", out IReadOnlyList<string> parsed));
        Assert.Equal(new[] { "pair-trading" }, parsed);

        IReadOnlySet<string> members = McpToolsetCatalog.Profiles[McpToolsetCatalog.PairTradingProfile];
        Assert.Equal(6, members.Count);
        Assert.Contains("sa_screen_cointegrated_pairs", members);
        Assert.Contains(GetPairScreeningResultsTool.ToolName, members);
        Assert.Contains("sa_analyze_pair_spread", members);
        Assert.Contains("sa_backtest_pair_strategy", members);
        Assert.Contains("sa_evaluate_pair_risks", members);
        Assert.Contains("sa_analyze_multivariate_stat_arb", members);
    }

    [Fact]
    public void McpToolSearchAliases_ContainsValidLowercaseAsciiAliasesForAllFivePairTools()
    {
        string[] expectedTools =
        {
            "sa_screen_cointegrated_pairs",
            GetPairScreeningResultsTool.ToolName,
            "sa_analyze_pair_spread",
            "sa_backtest_pair_strategy",
            "sa_evaluate_pair_risks",
        };

        foreach (string toolName in expectedTools)
        {
            Assert.True(McpToolSearchAliases.ByToolName.TryGetValue(toolName, out var aliases), $"Missing aliases for {toolName}");
            Assert.NotEmpty(aliases);
            foreach (string alias in aliases)
            {
                Assert.All(alias, c => Assert.True(
                    (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_',
                    $"Invalid alias char '{c}' in '{alias}' for '{toolName}'."));
            }
        }
    }

    [Fact]
    public void McpServerComposition_RegistersAllFivePairToolsAndFiltersByPairTradingToolset()
    {
        using McpServerRuntime full = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot),
            new LogSink(new StringWriter(), quiet: true));

        Assert.Equal(64, full.Tools.Tools.Count);

        using McpServerRuntime filtered = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot),
            new LogSink(new StringWriter(), quiet: true),
            toolsets: new[] { McpToolsetProfiles.PairTrading });

        string[] filteredNames = filtered.Tools.Tools.Select(t => t.Tool.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(
            new[]
            {
                "sa_analyze_multivariate_stat_arb",
                "sa_analyze_pair_spread",
                "sa_backtest_pair_strategy",
                "sa_evaluate_pair_risks",
                GetPairScreeningResultsTool.ToolName,
                "sa_screen_cointegrated_pairs",
            },
            filteredNames);
    }

    [Fact]
    public async Task SearchToolsTool_FindsAllFivePairToolsByProfileAndByDomainAlias()
    {
        using McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot),
            new LogSink(new StringWriter(), quiet: true),
            progressiveDiscovery: true);

        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        string profileReq = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"sa_search_tools","arguments":{"profile":"pair-trading","limit":10}}}""";
        using JsonDocument profileDoc = JsonDocument.Parse((await runtime.Dispatcher.DispatchAsync(profileReq, CancellationToken.None))!);
        string profileText = profileDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        JsonElement profileRoot = ParseJson(profileText);
        Assert.Equal(6, profileRoot.GetProperty("matchedCount").GetInt32());

        string aliasReq = """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"sa_search_tools","arguments":{"query":"johansen","limit":10}}}""";
        using JsonDocument aliasDoc = JsonDocument.Parse((await runtime.Dispatcher.DispatchAsync(aliasReq, CancellationToken.None))!);
        string aliasText = aliasDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        JsonElement aliasRoot = ParseJson(aliasText);
        Assert.Contains(
            aliasRoot.GetProperty("tools").EnumerateArray(),
            t => t.GetProperty("name").GetString() == "sa_analyze_pair_spread");
    }
}
