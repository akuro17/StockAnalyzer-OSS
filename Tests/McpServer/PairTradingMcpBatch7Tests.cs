#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class PairTradingMcpBatch7Tests
{
    public class FakePairGatewayProxy : DispatchProxy
    {
        public Func<PairSpreadAnalysisRequest, CancellationToken, Task<PairSpreadAnalysisResponse>>? SpreadHandler { get; set; }

        public Func<PairRiskEvaluationRequest, CancellationToken, Task<PairRiskEvaluationResponse>>? RiskHandler { get; set; }

        public Func<PairScreenRequest, CancellationToken, Task<PairScreenResponse>>? ScreenHandler { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
            {
                throw new InvalidOperationException("Target method was null.");
            }

            if (targetMethod.Name == nameof(IReadOnlyStockAnalyzerGateway.CalculatePairSpreadAnalysisAsync)
                && args is { Length: 2 }
                && args[0] is PairSpreadAnalysisRequest spreadRequest
                && args[1] is CancellationToken spreadCt)
            {
                if (SpreadHandler is null)
                {
                    throw new NotSupportedException("SpreadHandler was not configured.");
                }

                return SpreadHandler(spreadRequest, spreadCt);
            }

            if (targetMethod.Name == nameof(IReadOnlyStockAnalyzerGateway.EvaluatePairRisksAsync)
                && args is { Length: 2 }
                && args[0] is PairRiskEvaluationRequest riskRequest
                && args[1] is CancellationToken riskCt)
            {
                if (RiskHandler is null)
                {
                    throw new NotSupportedException("RiskHandler was not configured.");
                }

                return RiskHandler(riskRequest, riskCt);
            }

            if (targetMethod.Name == nameof(IReadOnlyStockAnalyzerGateway.RunPairScreeningAsync)
                && args is { Length: 2 } && args[0] is PairScreenRequest screen && args[1] is CancellationToken screenCt)
            {
                return (ScreenHandler ?? throw new NotSupportedException("ScreenHandler was not configured."))(screen, screenCt);
            }

            throw new NotSupportedException($"Unexpected gateway invocation: {targetMethod.Name}");
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public ManualTimeProvider(DateTimeOffset startUtc)
        {
            _utcNow = startUtc;
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
        }
    }

    private static (IReadOnlyStockAnalyzerGateway Gateway, FakePairGatewayProxy Proxy) CreateFakeGateway()
    {
        IReadOnlyStockAnalyzerGateway gateway = DispatchProxy.Create<IReadOnlyStockAnalyzerGateway, FakePairGatewayProxy>();
        var proxy = (FakePairGatewayProxy)(object)gateway;
        return (gateway, proxy);
    }

    private static JsonElement ParseJson(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static PairScreenResponse CreateSampleScreenResponse(DateOnly asOfDate, int evaluatedPairCount)
    {
        return new PairScreenResponse(
            AsOfDate: asOfDate,
            EvaluatedSymbolCount: 4,
            PreFilterPairCount: 6,
            EvaluatedPairCount: evaluatedPairCount,
            SignificantPairCount: 1,
            Candidates: ImmutableArray<PairScreenCandidate>.Empty,
            IsTruncated: false,
            ResultHandleId: null,
            ExcludedReasonCounts: ImmutableDictionary<string, int>.Empty,
            Warnings: ImmutableArray<string>.Empty);
    }

    [Fact]
    public async Task ScreenFrozenByIsOptInUnroundedAndNotStoredInTheLegacyHandle()
    {
        (IReadOnlyStockAnalyzerGateway gateway, FakePairGatewayProxy proxy) = CreateFakeGateway();
        PairScreenRequest? captured = null;
        var store = new PairScreeningResultStore();
        var tool = new ScreenCointegratedPairsTool(gateway, new McpLimits(), store);
        proxy.ScreenHandler = (request, _) =>
        {
            captured = request;
            PairScreenResponse response = CreateSampleScreenResponse(new DateOnly(2026, 3, 27), 2);
            if (request.FrozenByDiagnostics is not null)
            {
                var pairA = PairCanonicalKey.Create("7203-T", "7267-T");
                var pairB = PairCanonicalKey.Create("7203-T", "7201-T");
                response = response with
                {
                    FrozenBy = new("CANONICAL_PAIRS_CURRENT_METADATA_PREFILTER", new string('a', 64),
                        3, 2, 1, 2, 1, 1, 0.05, 11.0 / 6.0, "NUMERICAL_DIAGNOSTIC_ONLY",
                        "NOT_ESTABLISHED_PIT_OR_MARGINAL_VALIDITY", ImmutableDictionary<string, int>.Empty,
                        ImmutableDictionary<string, int>.Empty.Add("BY_UNASSESSED", 2),
                        [new(pairA, true, null, 1, 0.001, 0.0055, true, EngleGrangerDirection.XOnY,
                            EngleGrangerDirection.YOnX, false, null, null, 2, 1),
                         new(pairB, false, "BY_UNASSESSED", null, null, null, null, null, null, null,
                             null, null, null, null)], true),
                };
            }

            return Task.FromResult(response);
        };

        string omitted = await tool.InvokeAsync(ParseJson("""{"symbols":["7203-T","7267-T"]}"""), CancellationToken.None);
        Assert.Null(captured!.FrozenByDiagnostics);
        string disabled = await tool.InvokeAsync(ParseJson("""{"symbols":["7203-T","7267-T"],"includeFrozenByDiagnostics":false}"""), CancellationToken.None);
        Assert.Equal(omitted, disabled);
        Assert.False(ParseJson(omitted).TryGetProperty("frozenBy", out _));

        JsonElement parsed = ParseJson(await tool.InvokeAsync(ParseJson(
            """{"symbols":["7203.T","7203-T","7267-T"],"includeFrozenByDiagnostics":true,"maxReturnedPairs":2,"decimalPlaces":0,"storeResult":true}"""),
            CancellationToken.None));
        Assert.Equal(new FrozenByScreenOptions(1225, 2), captured!.FrozenByDiagnostics);
        Assert.Collection(captured.Symbols, first => Assert.Equal("7203-T", first), second => Assert.Equal("7267-T", second));
        JsonElement by = parsed.GetProperty("frozenBy");
        Assert.Equal(3, by.GetProperty("familySize").GetInt32());
        Assert.Equal(1, by.GetProperty("validCount").GetInt32());
        Assert.Equal("NOT_ESTABLISHED_PIT_OR_MARGINAL_VALIDITY", by.GetProperty("guaranteeStatus").GetString());
        Assert.Equal(0.001, by.GetProperty("rows")[0].GetProperty("rawPValue").GetDouble());
        Assert.Equal(0.0055, by.GetProperty("rows")[0].GetProperty("adjustedQValue").GetDouble());
        Assert.Equal(JsonValueKind.Null, by.GetProperty("rows")[1].GetProperty("rawPValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, by.GetProperty("rows")[1].GetProperty("rank").ValueKind);
        Assert.Equal(JsonValueKind.Null, by.GetProperty("rows")[1].GetProperty("meetsNumericalByThreshold").ValueKind);
        Assert.True(store.TryGet(parsed.GetProperty("resultHandleId").GetString(), out var cached));
        Assert.Null(cached!.FrozenBy);
        Assert.Equal(1, parsed.GetProperty("significantPairCount").GetInt32());
    }

    [Fact]
    public async Task ScreenFrozenByRejectsWrongOptInTypeBeforeServiceCall()
    {
        (IReadOnlyStockAnalyzerGateway gateway, FakePairGatewayProxy _) = CreateFakeGateway();
        var tool = new ScreenCointegratedPairsTool(gateway, new McpLimits(), new PairScreeningResultStore());
        ToolException result = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(ParseJson(
            """{"symbols":["7203-T","7267-T"],"includeFrozenByDiagnostics":"true"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, result.Code);
    }

    private static PairSpreadAnalysisResponse CreateSampleSpreadResponse(ImmutableArray<string>? warnings = null)
    {
        PairCanonicalKey pair = PairCanonicalKey.Create("7203-T", "7267-T");
        var asOf = new DateOnly(2026, 3, 27);
        var precheckY = new UnitRootPrecheckResult(
            Symbol: "7203-T",
            IsIntegratedOrderOne: true,
            LevelAdfStatistic: HonestValue<double?>.Calculated(-1.45),
            LevelAdfPValue: HonestValue<double?>.Calculated(0.55),
            DiffAdfStatistic: HonestValue<double?>.Calculated(-14.2),
            DiffAdfPValue: HonestValue<double?>.Calculated(0.001),
            SelectedLagLevel: 1,
            SelectedLagDiff: 0,
            SampleSize: 252);
        var precheckX = new UnitRootPrecheckResult(
            Symbol: "7267-T",
            IsIntegratedOrderOne: true,
            LevelAdfStatistic: HonestValue<double?>.Calculated(-1.32),
            LevelAdfPValue: HonestValue<double?>.Calculated(0.62),
            DiffAdfStatistic: HonestValue<double?>.Calculated(-13.8),
            DiffAdfPValue: HonestValue<double?>.Calculated(0.001),
            SelectedLagLevel: 1,
            SelectedLagDiff: 0,
            SampleSize: 252);
        var yOnX = new EngleGrangerDirectionResult(
            Direction: EngleGrangerDirection.YOnX,
            Intercept: HonestValue<double?>.Calculated(0.12345),
            HedgeRatio: HonestValue<double?>.Calculated(1.15234),
            AdfStatistic: HonestValue<double?>.Calculated(-4.12),
            RawPValue: HonestValue<double?>.Calculated(0.006),
            CriticalValue5Percent: HonestValue<double?>.Calculated(-3.34),
            SelectedLag: 1,
            SampleSize: 252);
        var xOnY = new EngleGrangerDirectionResult(
            Direction: EngleGrangerDirection.XOnY,
            Intercept: HonestValue<double?>.Calculated(-0.0891),
            HedgeRatio: HonestValue<double?>.Calculated(0.8421),
            AdfStatistic: HonestValue<double?>.Calculated(-3.91),
            RawPValue: HonestValue<double?>.Calculated(0.011),
            CriticalValue5Percent: HonestValue<double?>.Calculated(-3.34),
            SelectedLag: 1,
            SampleSize: 252);
        var eg = new EngleGrangerResult(
            SelectedDirection: EngleGrangerDirection.YOnX,
            YOnX: yOnX,
            XOnY: xOnY,
            BonferroniPValue: HonestValue<double?>.Calculated(0.012),
            PassesAtAlpha5Percent: true);
        var kpss = new KpssResult(
            Statistic: HonestValue<double?>.Calculated(0.18),
            PValue: HonestValue<double?>.Calculated(0.10),
            IsPValueTruncated: true,
            Bandwidth: 8,
            RejectsStationarityAt5Percent: false);
        var tls = new TlsRegressionResult(
            HedgeRatio: HonestValue<double?>.Calculated(1.16),
            Intercept: HonestValue<double?>.Calculated(0.11),
            ResidualVariance: HonestValue<double?>.Calculated(0.0004),
            SampleSize: 252);
        var johansen = new JohansenResult(
            ArDiffLags: 1,
            DeterministicOrder: 0,
            CointegrationRank95: 1,
            TraceStatRank0: HonestValue<double?>.Calculated(24.5),
            TraceCritical95Rank0: HonestValue<double?>.Calculated(15.4947),
            MaxEigenStatRank0: HonestValue<double?>.Calculated(21.1),
            MaxEigenCritical95Rank0: HonestValue<double?>.Calculated(14.2646),
            Rank1TraceStatistic: HonestValue<double?>.Calculated(3.4),
            Rank1MaxEigenStatistic: HonestValue<double?>.Calculated(3.4),
            Rank1TraceCritical95: 3.8415,
            Rank1MaxEigenCritical95: 3.8415,
            NormalizedHedgeRatio: HonestValue<double?>.Calculated(1.14),
            SampleSize: 250);
        var ou = new OuHalfLifeResult(
            Phi: HonestValue<double?>.Calculated(0.933),
            HalfLifeTradingDays: HonestValue<double?>.Calculated(10.0),
            IsMeanReverting: true,
            SampleSize: 251);
        var zScore = new LaggedZScoreSnapshot(
            TradingDate: asOf,
            Window: 20,
            SpreadValue: HonestValue<double?>.Calculated(-0.0456),
            LaggedMean: HonestValue<double?>.Calculated(0.0012),
            LaggedStdDev: HonestValue<double?>.Calculated(0.0210),
            ZScore: HonestValue<double?>.Calculated(-2.22857));
        var cusum = new OlsCusumResult(
            MaxStatistic: HonestValue<double?>.Calculated(0.62),
            CriticalValue5Percent: HonestValue<double?>.Calculated(1.358),
            PValue: HonestValue<double?>.Calculated(0.83),
            IsRegimeBroken: false,
            SampleSize: 252);
        var sizing = new LotSizingResult(
            LotSizeY: 100,
            LotSizeX: 100,
            SharesY: 300,
            SharesX: 600,
            AllocatedGrossCapital: 2_000_000.25m,
            NotionalY: HonestValue<decimal?>.Calculated(900_000.50m),
            NotionalX: HonestValue<decimal?>.Calculated(1_020_000.75m),
            NetNotional: HonestValue<decimal?>.Calculated(-120_000.25m),
            RoundingTrackingErrorRatio: HonestValue<double?>.Calculated(0.0142),
            StepDownCount: 0,
            PassedRoundingCheck: true);
        var fsm = new PairFsmTransition(
            State: PairFsmState.FlatReady,
            Action: PairFsmAction.ScheduleLongSpreadEntry,
            EffectiveExitPriority: PairPendingExitPriority.None,
            NextState: PairRuntimeOrthogonalState.Initial with { EntryHedgeRatio = 1.15234 },
            ReasonCodes: ImmutableArray.Create("Z_BELOW_NEG_ENTRY"));

        return new PairSpreadAnalysisResponse(
            Pair: pair,
            SymbolY: "7203-T",
            SymbolX: "7267-T",
            AsOfDate: asOf,
            Currency: HonestValue<string?>.Calculated("JPY"),
            SignalPriceBasis: HonestValue<string?>.Calculated("ForwardAdjustedClose"),
            AccountingPriceBasis: HonestValue<string?>.Calculated("UnadjustedRawClose"),
            GateClassification: CointegrationGateClassification.CointegratedStationary,
            PrecheckY: precheckY,
            PrecheckX: precheckX,
            EngleGranger: eg,
            Kpss: kpss,
            Tls: tls,
            Johansen: johansen,
            OuHalfLife: ou,
            LatestZScore: zScore,
            Cusum: cusum,
            PositionSizing: sizing,
            FsmTransition: fsm,
            Warnings: warnings ?? ImmutableArray.Create("PRICE_BASIS_INFO"));
    }

    private static PairRiskEvaluationResponse CreateSampleRiskResponse(ImmutableArray<string>? warnings = null)
    {
        PairCanonicalKey pair = PairCanonicalKey.Create("7203-T", "7267-T");
        var sizing = new LotSizingResult(
            LotSizeY: 100,
            LotSizeX: 100,
            SharesY: 300,
            SharesX: 600,
            AllocatedGrossCapital: 2_000_000m,
            NotionalY: HonestValue<decimal?>.Calculated(900_000.50m),
            NotionalX: HonestValue<decimal?>.Calculated(1_020_000.75m),
            NetNotional: HonestValue<decimal?>.Calculated(-120_000.25m),
            RoundingTrackingErrorRatio: HonestValue<double?>.Calculated(0.015),
            StepDownCount: 1,
            PassedRoundingCheck: true);

        return new PairRiskEvaluationResponse(
            Pair: pair,
            SymbolY: "7203-T",
            SymbolX: "7267-T",
            AsOfDate: new DateOnly(2026, 3, 27),
            BenchmarkSymbol: HonestValue<string?>.Calculated("1306-T"),
            BetaY: HonestValue<double?>.Calculated(1.12),
            BetaX: HonestValue<double?>.Calculated(1.04),
            NetMarketBetaExposure: HonestValue<double?>.Calculated(-0.025),
            LotSizing: sizing,
            ShortBorrowFeeEstimate: HonestValue<decimal?>.Parameterized(121.43m, "Estimated at default annual borrow rate."),
            EarningsCalendarRisk: HonestValue<string?>.Unacquired("Earnings calendar feed is not stored locally."),
            ShortSaleRestrictionRisk: HonestValue<string?>.Unassessed("Exchange short-sale restriction list is unavailable."),
            OrderBookLiquidityRisk: HonestValue<string?>.Unacquired("Intraday L2 order-book depth is not stored locally."),
            Warnings: warnings ?? ImmutableArray.Create("BORROW_RATE_PARAMETERIZED"));
    }

    [Fact]
    public void McpLimits_PairTradingDefaults_AreValid()
    {
        var limits = new McpLimits();

        Assert.Equal(50, limits.MaxPairScreenSymbols);
        Assert.Equal(1225, limits.MaxPairScreenPairs);
        Assert.Equal(20, limits.MaxPairScreenReturnedCandidates);
        Assert.Equal(200, limits.MaxPairBacktestTrades);
        Assert.Equal(252, limits.MaxPairSpreadSeriesBars);
        Assert.Equal(60, limits.DefaultPairSpreadSeriesBars);

        McpLimitsContract.Validate(limits);
    }

    [Fact]
    public void McpLimitsContract_RejectsOutOfBandPairTradingLimits()
    {
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxPairScreenSymbols = 1 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxPairScreenSymbols = 201 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxPairScreenPairs = 0 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxPairScreenPairs = 20001 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxPairScreenReturnedCandidates = 0 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxPairScreenReturnedCandidates = 101 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxPairBacktestTrades = -1 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxPairBacktestTrades = 1001 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxPairSpreadSeriesBars = 0 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { MaxPairSpreadSeriesBars = 5001 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits { DefaultPairSpreadSeriesBars = 0 }));
        Assert.Throws<McpLimitsException>(() => McpLimitsContract.Validate(new McpLimits
        {
            MaxPairSpreadSeriesBars = 50,
            DefaultPairSpreadSeriesBars = 51,
        }));
    }

    [Fact]
    public void PairScreeningResultStore_StoreAndTryGet_ReturnsStoredResponseWithDeterministicPrefix()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 3, 27, 9, 0, 0, TimeSpan.Zero));
        var store = new PairScreeningResultStore(clock);
        PairScreenResponse sample = CreateSampleScreenResponse(new DateOnly(2026, 3, 27), 6);

        string handleId = store.Store(sample);

        Assert.Equal("pair_scr_000001", handleId);
        Assert.Equal(1, store.Count);
        Assert.True(store.TryGet(handleId, out PairScreenResponse? fetched));
        Assert.Same(sample, fetched);
        Assert.False(store.TryGet(null, out _));
        Assert.False(store.TryGet("pair_scr_999999", out _));
    }

    [Fact]
    public void PairScreeningResultStore_EvictsLeastRecentlyUsed_AndPromotesHitToMostRecent()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 3, 27, 9, 0, 0, TimeSpan.Zero));
        var store = new PairScreeningResultStore(clock);
        string[] handles = new string[PairScreeningResultStore.MaxHandles];

        for (int i = 0; i < PairScreeningResultStore.MaxHandles; i++)
        {
            handles[i] = store.Store(CreateSampleScreenResponse(new DateOnly(2026, 3, 27), i + 1));
        }

        Assert.Equal(PairScreeningResultStore.MaxHandles, store.Count);

        // Touch the oldest handle so handles[1] becomes the least-recently-used entry.
        Assert.True(store.TryGet(handles[0], out _));

        string ninthHandle = store.Store(CreateSampleScreenResponse(new DateOnly(2026, 3, 27), 99));

        Assert.Equal(PairScreeningResultStore.MaxHandles, store.Count);
        Assert.True(store.TryGet(handles[0], out _));
        Assert.False(store.TryGet(handles[1], out _));
        Assert.True(store.TryGet(ninthHandle, out _));
    }

    [Fact]
    public void PairScreeningResultStore_ExpiresEntriesAfterDefaultTtl_AndClearEmptiesStore()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 3, 27, 9, 0, 0, TimeSpan.Zero));
        var store = new PairScreeningResultStore(clock);
        string h1 = store.Store(CreateSampleScreenResponse(new DateOnly(2026, 3, 27), 6));

        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.True(store.TryGet(h1, out _));

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(store.TryGet(h1, out _));
        Assert.Equal(0, store.Count);

        string h2 = store.Store(CreateSampleScreenResponse(new DateOnly(2026, 3, 27), 10));
        Assert.Equal(1, store.Count);
        store.Clear();
        Assert.Equal(0, store.Count);
        Assert.False(store.TryGet(h2, out _));
    }

    [Fact]
    public void PairScreeningResultStore_RejectsInvalidTtl()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 3, 27, 9, 0, 0, TimeSpan.Zero));

        Assert.Throws<ArgumentOutOfRangeException>(() => new PairScreeningResultStore(clock, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PairScreeningResultStore(clock, TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PairScreeningResultStore(clock, TimeSpan.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new PairScreeningResultStore(clock, PairScreeningResultStore.MaxTtl + TimeSpan.FromTicks(1)));

        var atMax = new PairScreeningResultStore(clock, PairScreeningResultStore.MaxTtl);
        string handle = atMax.Store(CreateSampleScreenResponse(new DateOnly(2026, 3, 27), 3));
        Assert.True(atMax.TryGet(handle, out _));
    }

    [Fact]
    public void PairScreeningResultStore_ThreadSafeUnderConcurrentStoreAndTryGet()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 3, 27, 9, 0, 0, TimeSpan.Zero));
        var store = new PairScreeningResultStore(clock);
        var handles = new ConcurrentBag<string>();

        Parallel.For(0, 64, i =>
        {
            string id = store.Store(CreateSampleScreenResponse(new DateOnly(2026, 3, 27), i + 1));
            handles.Add(id);
            store.TryGet(id, out _);
            _ = store.Count;
        });

        Assert.Equal(64, handles.Count);
        Assert.InRange(store.Count, 1, PairScreeningResultStore.MaxHandles);
    }

    [Fact]
    public void AnalyzePairSpreadTool_Metadata_MatchesContractAndValidExampleJson()
    {
        var (gateway, _) = CreateFakeGateway();
        IMcpTool tool = new AnalyzePairSpreadTool(gateway, new McpLimits());

        Assert.Equal("sa_analyze_pair_spread", tool.Name);
        Assert.False(tool.IsHeavy);
        Assert.True(tool.IsReadOnly);
        Assert.False(tool.IsDestructive);
        Assert.False(tool.IsExecution);
        Assert.Contains(ToolJson.DocLink(tool.Name), tool.Description, StringComparison.Ordinal);
        Assert.NotNull(tool.MisnamedArgumentHints);
        Assert.True(tool.MisnamedArgumentHints!.ContainsKey("endDate"));
        Assert.False(string.IsNullOrWhiteSpace(tool.CompactUsageHint));
        Assert.NotNull(tool.ExampleArgumentsJson);
        Assert.DoesNotContain("\n", tool.ExampleArgumentsJson!, StringComparison.Ordinal);

        JsonElement example = ParseJson(tool.ExampleArgumentsJson!);
        Assert.Equal("7203.T", example.GetProperty("symbolY").GetString());
        Assert.Equal("7267.T", example.GetProperty("symbolX").GetString());

        JsonElement schema = ParseJson(tool.InputSchemaJson);
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.True(schema.GetProperty("properties").TryGetProperty("symbolY", out _));
        Assert.True(schema.GetProperty("properties").TryGetProperty("symbolX", out _));
        Assert.Contains(
            "JPX_TSE",
            schema.GetProperty("properties").GetProperty("marketProfileId").GetProperty("description").GetString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnalyzePairSpreadTool_InvokeAsync_MapsRequestAndSerializesHonestValuesAndDecimals()
    {
        var (gateway, proxy) = CreateFakeGateway();
        PairSpreadAnalysisRequest? captured = null;
        proxy.SpreadHandler = (req, _) =>
        {
            captured = req;
            return Task.FromResult(CreateSampleSpreadResponse());
        };

        var tool = new AnalyzePairSpreadTool(gateway, new McpLimits());
        JsonElement args = ParseJson("""
            {
              "symbolY": "7203.t",
              "symbolX": "7267.t",
              "asOfDate": "2026-03-27",
              "formationLookbackDays": 180,
              "zScoreWindow": 25,
              "entryZ": 2.2,
              "exitZ": 0.4,
              "stopZ": 3.8,
              "biasZ": 1.1,
              "allocatedGrossCapital": 1500000.5,
              "marketProfileId": "JPX_TSE",
              "lotSizeYOverride": 100,
              "lotSizeXOverride": 100,
              "strictPriceBasis": true,
              "decimalPlaces": 2
            }
            """);

        string json = await tool.InvokeAsync(args, CancellationToken.None);

        Assert.NotNull(captured);
        Assert.Equal("7203-T", captured!.SymbolY);
        Assert.Equal("7267-T", captured.SymbolX);
        Assert.Equal(new DateOnly(2026, 3, 27), captured.AsOfDate);
        Assert.Equal(180, captured.FormationLookbackDays);
        Assert.Equal(25, captured.ZScoreWindow);
        Assert.Equal(2.2, captured.EntryZ);
        Assert.Equal(0.4, captured.ExitZ);
        Assert.Equal(3.8, captured.StopZ);
        Assert.Equal(1.1, captured.BiasZ);
        Assert.Equal(1500000.5m, captured.AllocatedGrossCapital);
        Assert.Equal("JPX_TSE", captured.MarketProfileId);
        Assert.Equal(100, captured.LotSizeYOverride);
        Assert.Equal(100, captured.LotSizeXOverride);
        Assert.True(captured.StrictPriceBasis);

        JsonElement root = ParseJson(json);
        Assert.Equal("7203-T__7267-T", root.GetProperty("pairId").GetString());
        Assert.Equal("2026-03-27", root.GetProperty("asOfDate").GetString());
        Assert.Equal("CointegratedStationary", root.GetProperty("gateClassification").GetString());
        Assert.Equal("Calculated", root.GetProperty("currency").GetProperty("status").GetString());
        Assert.Equal("JPY", root.GetProperty("currency").GetProperty("value").GetString());
        Assert.Equal(-2.23, root.GetProperty("latestZScore").GetProperty("zScore").GetProperty("value").GetDouble());

        JsonElement sizing = root.GetProperty("positionSizing");
        Assert.Equal(JsonValueKind.Number, sizing.GetProperty("allocatedGrossCapital").ValueKind);
        Assert.Equal(2_000_000.25m, sizing.GetProperty("allocatedGrossCapital").GetDecimal());
        Assert.Equal(900_000.50m, sizing.GetProperty("notionalY").GetProperty("value").GetDecimal());
        Assert.Equal("ScheduleLongSpreadEntry", root.GetProperty("fsmTransition").GetProperty("action").GetString());
        Assert.Equal(McpDisclaimerConstants.ResearchNotAdvice, root.GetProperty("disclaimer").GetString());
    }

    [Fact]
    public async Task AnalyzePairSpreadTool_InvokeAsync_TruncatesWarningsAtMaxReturnedWarnings()
    {
        var (gateway, proxy) = CreateFakeGateway();
        proxy.SpreadHandler = (_, _) => Task.FromResult(
            CreateSampleSpreadResponse(ImmutableArray.Create("W1", "W2", "W3", "W4")));

        var limits = new McpLimits { MaxReturnedWarnings = 2 };
        var tool = new AnalyzePairSpreadTool(gateway, limits);

        string json = await tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T"}"""), CancellationToken.None);
        JsonElement root = ParseJson(json);

        Assert.Equal(2, root.GetProperty("warnings").GetArrayLength());
        Assert.True(root.GetProperty("warningsTruncated").GetBoolean());
        Assert.Equal(4, root.GetProperty("totalWarningCount").GetInt32());
    }

    [Fact]
    public async Task AnalyzePairSpreadTool_InvokeAsync_RejectsIdenticalPairSymbols()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new AnalyzePairSpreadTool(gateway, new McpLimits());

        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7203.t"}"""), CancellationToken.None));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Equal("symbolX", ex.Parameter);
    }

    [Fact]
    public async Task AnalyzePairSpreadTool_InvokeAsync_RejectsInvalidAsOfDate()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new AnalyzePairSpreadTool(gateway, new McpLimits());

        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","asOfDate":"2026/03/27"}"""), CancellationToken.None));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Equal("asOfDate", ex.Parameter);
    }

    [Fact]
    public async Task AnalyzePairSpreadTool_InvokeAsync_RejectsInvalidZThresholdOrder()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new AnalyzePairSpreadTool(gateway, new McpLimits());

        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","entryZ":1.5,"exitZ":0.5,"biasZ":1.8,"stopZ":3.5}"""),
                CancellationToken.None));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
    }

    [Fact]
    public async Task AnalyzePairSpreadTool_InvokeAsync_RejectsOutOfRangeLookbackDays()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new AnalyzePairSpreadTool(gateway, new McpLimits());

        ToolException tooLow = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","formationLookbackDays":10}"""),
                CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, tooLow.Code);

        ToolException tooHigh = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","formationLookbackDays":2000}"""),
                CancellationToken.None));
        Assert.Equal(ToolErrorCodes.LimitExceeded, tooHigh.Code);
    }

    [Fact]
    public async Task AnalyzePairSpreadTool_InvokeAsync_RejectsMismatchedJsonTypesAndControlCharacters()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new AnalyzePairSpreadTool(gateway, new McpLimits());

        ToolException numSymbol = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":7203,"symbolX":"7267.T"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, numSymbol.Code);
        Assert.Equal("symbolY", numSymbol.Parameter);

        ToolException strBool = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","strictPriceBasis":"true"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, strBool.Code);
        Assert.Equal("strictPriceBasis", strBool.Parameter);

        ToolException arrayDate = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","asOfDate":["2026-03-27"]}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, arrayDate.Code);
        Assert.Equal("asOfDate", arrayDate.Parameter);

        ToolException floatDecimals = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","decimalPlaces":2.5}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, floatDecimals.Code);
        Assert.Equal("decimalPlaces", floatDecimals.Parameter);

        ToolException newlineProfile = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","marketProfileId":"JPX_TSE\nINJECT"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, newlineProfile.Code);
        Assert.Equal("marketProfileId", newlineProfile.Parameter);

        ToolException nullCharProfile = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","marketProfileId":"JPX_TSE\u0000"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, nullCharProfile.Code);
        Assert.Equal("marketProfileId", nullCharProfile.Parameter);
    }

    [Fact]
    public async Task AnalyzePairSpreadTool_InvokeAsync_MapsDomainExceptionsWithoutLeakingPaths()
    {
        var (gateway, proxy) = CreateFakeGateway();
        var tool = new AnalyzePairSpreadTool(gateway, new McpLimits());
        JsonElement args = ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T"}""");

        proxy.SpreadHandler = (_, _) => Task.FromException<PairSpreadAnalysisResponse>(
            new KeyNotFoundException("Missing cache file at C:/Users/alice/data.parquet while reading"));
        ToolException winSlash = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(args, CancellationToken.None));
        Assert.Equal(ToolErrorCodes.SymbolNotFound, winSlash.Code);
        Assert.DoesNotContain("alice", winSlash.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("data.parquet", winSlash.Message, StringComparison.Ordinal);
        Assert.Contains("[redacted-path]", winSlash.Message, StringComparison.Ordinal);

        proxy.SpreadHandler = (_, _) => Task.FromException<PairSpreadAnalysisResponse>(
            new InvalidOperationException(@"Failed to open C:\Users\TestUser\My Folder\data.parquet during scan"));
        ToolException winSpace = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(args, CancellationToken.None));
        Assert.Equal(ToolErrorCodes.DataUnavailable, winSpace.Code);
        Assert.DoesNotContain("TestUser", winSpace.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("My Folder", winSpace.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("data.parquet", winSpace.Message, StringComparison.Ordinal);
        Assert.Contains("[redacted-path]", winSpace.Message, StringComparison.Ordinal);

        proxy.SpreadHandler = (_, _) => Task.FromException<PairSpreadAnalysisResponse>(
            new InvalidOperationException(@"Cannot read \\fileserver\shared dir\secret.db from share"));
        ToolException uncSpace = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(args, CancellationToken.None));
        Assert.Equal(ToolErrorCodes.DataUnavailable, uncSpace.Code);
        Assert.DoesNotContain("fileserver", uncSpace.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("shared dir", uncSpace.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret.db", uncSpace.Message, StringComparison.Ordinal);
        Assert.Contains("[redacted-path]", uncSpace.Message, StringComparison.Ordinal);

        proxy.SpreadHandler = (_, _) => Task.FromException<PairSpreadAnalysisResponse>(
            new InvalidOperationException("Unreadable archive /srv/data/pair.parquet on host"));
        ToolException unixSrv = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(args, CancellationToken.None));
        Assert.Equal(ToolErrorCodes.DataUnavailable, unixSrv.Code);
        Assert.DoesNotContain("/srv", unixSrv.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("pair.parquet", unixSrv.Message, StringComparison.Ordinal);
        Assert.Contains("[redacted-path]", unixSrv.Message, StringComparison.Ordinal);

        proxy.SpreadHandler = (_, _) => Task.FromException<PairSpreadAnalysisResponse>(
            new ArgumentException("Invalid profile", "marketProfileId"));
        ToolException invalidArg = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(args, CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, invalidArg.Code);
        Assert.Equal("marketProfileId", invalidArg.Parameter);
    }

    [Fact]
    public void EvaluatePairRisksTool_Metadata_MatchesContractAndValidExampleJson()
    {
        var (gateway, _) = CreateFakeGateway();
        IMcpTool tool = new EvaluatePairRisksTool(gateway, new McpLimits());

        Assert.Equal("sa_evaluate_pair_risks", tool.Name);
        Assert.False(tool.IsHeavy);
        Assert.True(tool.IsReadOnly);
        Assert.False(tool.IsDestructive);
        Assert.False(tool.IsExecution);
        Assert.Contains(ToolJson.DocLink(tool.Name), tool.Description, StringComparison.Ordinal);
        Assert.NotNull(tool.MisnamedArgumentHints);
        Assert.True(tool.MisnamedArgumentHints!.ContainsKey("toDate"));
        Assert.False(string.IsNullOrWhiteSpace(tool.CompactUsageHint));
        Assert.NotNull(tool.ExampleArgumentsJson);
        Assert.DoesNotContain("\n", tool.ExampleArgumentsJson!, StringComparison.Ordinal);

        JsonElement example = ParseJson(tool.ExampleArgumentsJson!);
        Assert.Equal("7203.T", example.GetProperty("symbolY").GetString());
        Assert.Equal("7267.T", example.GetProperty("symbolX").GetString());
        Assert.Equal("1306.T", example.GetProperty("benchmarkSymbol").GetString());

        JsonElement schema = ParseJson(tool.InputSchemaJson);
        Assert.Contains(
            "JPX_TSE",
            schema.GetProperty("properties").GetProperty("marketProfileId").GetProperty("description").GetString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task EvaluatePairRisksTool_InvokeAsync_MapsRequestAndPreservesUnacquiredUnassessedHonestValues()
    {
        var (gateway, proxy) = CreateFakeGateway();
        PairRiskEvaluationRequest? captured = null;
        proxy.RiskHandler = (req, _) =>
        {
            captured = req;
            return Task.FromResult(CreateSampleRiskResponse());
        };

        var tool = new EvaluatePairRisksTool(gateway, new McpLimits());
        JsonElement args = ParseJson("""
            {
              "symbolY": "7203.t",
              "symbolX": "7267.t",
              "benchmarkSymbol": "1306.t",
              "asOfDate": "2026-03-27",
              "lookbackDays": 200,
              "allocatedGrossCapital": 2500000.75,
              "marketProfileId": "JPX_TSE",
              "lotSizeYOverride": 100,
              "lotSizeXOverride": 100,
              "strictPriceBasis": true
            }
            """);

        string json = await tool.InvokeAsync(args, CancellationToken.None);

        Assert.NotNull(captured);
        Assert.Equal("7203-T", captured!.SymbolY);
        Assert.Equal("7267-T", captured.SymbolX);
        Assert.Equal("1306-T", captured.BenchmarkSymbol);
        Assert.Equal(new DateOnly(2026, 3, 27), captured.AsOfDate);
        Assert.Equal(200, captured.LookbackDays);
        Assert.Equal(2500000.75m, captured.AllocatedGrossCapital);
        Assert.Equal("JPX_TSE", captured.MarketProfileId);
        Assert.Equal(100, captured.LotSizeYOverride);
        Assert.Equal(100, captured.LotSizeXOverride);
        Assert.True(captured.StrictPriceBasis);

        JsonElement root = ParseJson(json);
        Assert.Equal("7203-T__7267-T", root.GetProperty("pairId").GetString());
        Assert.Equal("1306-T", root.GetProperty("benchmarkSymbol").GetProperty("value").GetString());
        Assert.Equal("Parameterized", root.GetProperty("shortBorrowFeeEstimate").GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Number, root.GetProperty("shortBorrowFeeEstimate").GetProperty("value").ValueKind);
        Assert.Equal(121.43m, root.GetProperty("shortBorrowFeeEstimate").GetProperty("value").GetDecimal());

        JsonElement earnings = root.GetProperty("earningsCalendarRisk");
        Assert.Equal(JsonValueKind.Null, earnings.GetProperty("value").ValueKind);
        Assert.Equal("Unacquired", earnings.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(earnings.GetProperty("reason").GetString()));

        JsonElement ssr = root.GetProperty("shortSaleRestrictionRisk");
        Assert.Equal(JsonValueKind.Null, ssr.GetProperty("value").ValueKind);
        Assert.Equal("Unassessed", ssr.GetProperty("status").GetString());

        JsonElement ob = root.GetProperty("orderBookLiquidityRisk");
        Assert.Equal(JsonValueKind.Null, ob.GetProperty("value").ValueKind);
        Assert.Equal("Unacquired", ob.GetProperty("status").GetString());

        Assert.Equal(McpDisclaimerConstants.ResearchNotAdvice, root.GetProperty("disclaimer").GetString());
    }

    [Fact]
    public async Task EvaluatePairRisksTool_InvokeAsync_RejectsIdenticalPairSymbols()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new EvaluatePairRisksTool(gateway, new McpLimits());

        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"AAPL","symbolX":"aapl"}"""), CancellationToken.None));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Equal("symbolX", ex.Parameter);
    }

    [Fact]
    public async Task EvaluatePairRisksTool_InvokeAsync_RejectsNonPositiveAllocatedGrossCapital()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new EvaluatePairRisksTool(gateway, new McpLimits());

        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(
                ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","allocatedGrossCapital":0}"""),
                CancellationToken.None));

        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Equal("allocatedGrossCapital", ex.Parameter);
    }

    [Fact]
    public async Task EvaluatePairRisksTool_InvokeAsync_RejectsMismatchedJsonTypesAndControlCharacters()
    {
        var (gateway, _) = CreateFakeGateway();
        var tool = new EvaluatePairRisksTool(gateway, new McpLimits());

        ToolException numSymbol = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":123,"symbolX":"7267.T"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, numSymbol.Code);
        Assert.Equal("symbolY", numSymbol.Parameter);

        ToolException strBool = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","strictPriceBasis":"false"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, strBool.Code);
        Assert.Equal("strictPriceBasis", strBool.Parameter);

        ToolException arrayDate = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","asOfDate":["2026-03-27"]}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, arrayDate.Code);
        Assert.Equal("asOfDate", arrayDate.Parameter);

        ToolException floatDecimals = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","decimalPlaces":1.5}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, floatDecimals.Code);
        Assert.Equal("decimalPlaces", floatDecimals.Parameter);

        ToolException ctrlProfile = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T","marketProfileId":"JPX_TSE\n"}"""), CancellationToken.None));
        Assert.Equal(ToolErrorCodes.InvalidArgument, ctrlProfile.Code);
        Assert.Equal("marketProfileId", ctrlProfile.Parameter);
    }

    [Fact]
    public async Task EvaluatePairRisksTool_InvokeAsync_MapsDomainExceptionsToToolException()
    {
        var (gateway, proxy) = CreateFakeGateway();
        var tool = new EvaluatePairRisksTool(gateway, new McpLimits());
        proxy.RiskHandler = (_, _) => Task.FromException<PairRiskEvaluationResponse>(
            new KeyNotFoundException("Symbol not found."));

        ToolException ex = await Assert.ThrowsAsync<ToolException>(
            () => tool.InvokeAsync(ParseJson("""{"symbolY":"7203.T","symbolX":"7267.T"}"""), CancellationToken.None));

        Assert.Equal(ToolErrorCodes.SymbolNotFound, ex.Code);
    }
}
