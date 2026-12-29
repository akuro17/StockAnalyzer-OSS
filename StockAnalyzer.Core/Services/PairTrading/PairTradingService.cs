#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Stateless, read-only orchestration service for pair-trading screening, spread analysis,
/// causal backtesting, and risk evaluation.
/// </summary>
public sealed class PairTradingService : IPairTradingService
{
    public const string SurvivorshipBiasWarning = "SURVIVORSHIP_BIAS_UNMITIGATED_CURRENT_CONSTITUENTS";
    public const string StatisticalConvergenceWarning = "STATISTICAL_CONVERGENCE_NOT_PROFIT_GUARANTEE";
    public const string DividendAdjustmentLookaheadWarning = "DIVIDEND_ADJUSTMENT_LOOKAHEAD_RISK_UNMITIGATED";
    public const string MarketMetadataUnavailableWarning = "MARKET_METADATA_SOURCE_UNAVAILABLE";
    public const string MarketMetadataReadFailedWarning = "MARKET_METADATA_READ_FAILED";
    public const string ScreenResultsTruncatedWarning = "SCREEN_RESULTS_TRUNCATED_BY_MAX_RETURNED_PAIRS";
    public const string CorporateActionPartialWarning = "CORPORATE_ACTION_METADATA_PARTIAL_OR_UNAVAILABLE";
    public const string NonI1PrecheckDetectedWarning = "NON_I1_PRECHECK_DETECTED";
    public const string SingleLegCurrencyUnverifiedWarning = "SINGLE_LEG_CURRENCY_UNVERIFIED";
    public const string EgSelectedDirectionXOnYWarning = "ENGLE_GRANGER_SELECTED_DIRECTION_X_ON_Y_RESIDUALS_USE_Y_ON_X";
    public const string BenchmarkDataUnacquiredWarning = "BENCHMARK_DATA_UNACQUIRED";
    public const string CurrencyMismatchReason = "CURRENCY_MISMATCH";
    public const string SectorMismatchReason = "SECTOR_MISMATCH";
    public const string SectorMetadataUnavailableReason = "SECTOR_METADATA_UNAVAILABLE";
    public const string MissingDataThresholdExceededReason = "MISSING_DATA_THRESHOLD_EXCEEDED";
    public const string InsufficientHistoryReason = "INSUFFICIENT_HISTORY";
    public const string NonPositivePriceReason = "NON_POSITIVE_PRICE";
    public const string StrictPriceBasisUnavailableReason = "STRICT_PRICE_BASIS_UNAVAILABLE";
    public const string PriceReconstructionFailedReason = "PRICE_RECONSTRUCTION_FAILED";
    public const string CointegrationTestUnassessedReason = "COINTEGRATION_TEST_UNASSESSED";

    private const double MaxAllowedMissingRatio = 0.05;
    private const int MaxAllowedConsecutiveMissingDays = 3;
    private const int MinRiskLookbackDays = 30;

    private readonly IPairRawBarSource _rawBarSource;
    private readonly IReadOnlyMarketDataSource? _marketDataSource;
    private readonly TimeProvider _timeProvider;
    private readonly MultivariateStatArbService _multivariateService;

    /// <summary>
    /// Initializes a new instance of <see cref="PairTradingService"/>.
    /// </summary>
    public PairTradingService(
        IPairRawBarSource rawBarSource,
        IReadOnlyMarketDataSource? marketDataSource = null,
        TimeProvider? timeProvider = null,
        IOhlcQuarantineStore? quarantineStore = null)
    {
        _rawBarSource = rawBarSource ?? throw new ArgumentNullException(nameof(rawBarSource));
        _marketDataSource = marketDataSource;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _multivariateService = new MultivariateStatArbService(
            new PairMarketDataLoader(_rawBarSource, _marketDataSource, _timeProvider, quarantineStore: quarantineStore));
    }

    /// <summary>
    /// Initializes a new instance of <see cref="PairTradingService"/> with an injected <see cref="MultivariateStatArbService"/>.
    /// </summary>
    /// <remarks>
    /// Callers must supply a <paramref name="multivariateService"/> backed by the same <paramref name="rawBarSource"/>
    /// and metadata source so pair and multivariate diagnostics observe consistent market data.
    /// </remarks>
    public PairTradingService(
        IPairRawBarSource rawBarSource,
        MultivariateStatArbService multivariateService,
        IReadOnlyMarketDataSource? marketDataSource = null,
        TimeProvider? timeProvider = null)
    {
        _rawBarSource = rawBarSource ?? throw new ArgumentNullException(nameof(rawBarSource));
        _multivariateService = multivariateService ?? throw new ArgumentNullException(nameof(multivariateService));
        _marketDataSource = marketDataSource;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public Task<MultivariateStatArbResponse> RunMultivariateStatArbAsync(
        MultivariateStatArbRequest request,
        CancellationToken cancellationToken = default) =>
        _multivariateService.RunMultivariateStatArbAsync(request, cancellationToken);

    /// <inheritdoc />
    public async Task<PairScreenResponse> ScreenPairsAsync(
        PairScreenRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        PairTradingDefaults.ValidateBhFdrAlpha(request.BhFdrAlpha);
        PairTradingDefaults.ValidateEngleGrangerSampleSize(request.FormationLookbackDays);

        if (request.MaxReturnedPairs is { } maxReturned && maxReturned <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                maxReturned,
                "MaxReturnedPairs must be strictly positive when specified.");
        }

        // Validate all symbols (including single-symbol inputs) before any I/O or early exit.
        List<string> symbols = NormalizeDistinctSymbols(request.Symbols);
        FrozenByScreenOptions? byOptions = request.FrozenByDiagnostics;
        if (byOptions is not null)
        {
            // The strict family cannot count two spellings of one hypothesis.
            // The MCP entry canonicalizes and deduplicates before reaching Core.
            // Do not silently change the legacy universe for direct Core callers.
            foreach (string symbol in symbols)
            {
                if (!TickerSymbol.TryCanonicalizeNonSynthetic(symbol, out string canonical)
                    || !string.Equals(symbol, canonical, StringComparison.Ordinal))
                {
                    throw new ArgumentException("Frozen BY diagnostics require canonical non-synthetic ticker symbols.", nameof(request));
                }
            }

            if (byOptions.MaxFamilySize is < 1 or > FrozenByScreenOptions.MaximumFamilyCapacity
                || byOptions.MaxReturnedRows < 1 || byOptions.MaxReturnedRows > FrozenByScreenOptions.MaximumFamilyCapacity
                || (long)symbols.Count * (symbols.Count - 1) / 2 > byOptions.MaxFamilySize)
            {
                throw new ArgumentOutOfRangeException(nameof(request), "Invalid or exceeded frozen BY diagnostic budgets.");
            }
        }

        var excludedCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var warnings = new List<string>();
        AddUniqueWarning(warnings, SurvivorshipBiasWarning);
        AddUniqueWarning(warnings, StatisticalConvergenceWarning);

        if (_marketDataSource is null)
        {
            AddUniqueWarning(warnings, MarketMetadataUnavailableWarning);
        }

        if (symbols.Count < 2)
        {
            DateOnly emptyAsOfDate = ResolveAsOfDate(request.AsOfDate, latestObservedDate: null);
            return new PairScreenResponse(
                AsOfDate: emptyAsOfDate,
                EvaluatedSymbolCount: symbols.Count,
                PreFilterPairCount: 0,
                EvaluatedPairCount: 0,
                SignificantPairCount: 0,
                Candidates: ImmutableArray<PairScreenCandidate>.Empty,
                IsTruncated: false,
                ResultHandleId: null,
                ExcludedReasonCounts: excludedCounts.ToImmutableDictionary(StringComparer.Ordinal),
                Warnings: warnings.ToImmutableArray())
            {
                FrozenBy = byOptions is null ? null : new FrozenByScreenCollector(
                    ImmutableArray<PairCanonicalKey>.Empty, ImmutableDictionary<string, int>.Empty)
                    .Build(request.BhFdrAlpha, byOptions.MaxReturnedRows, 0, cancellationToken),
            };
        }

        var rawBarsBySymbol = new Dictionary<string, PairBasisRead>(symbols.Count, StringComparer.Ordinal);
        var metadataBySymbol = new Dictionary<string, TickerMetadata?>(symbols.Count, StringComparer.Ordinal);
        var hasCaBySymbol = new Dictionary<string, bool>(symbols.Count, StringComparer.Ordinal);
        DateOnly? latestObservedDate = null;

        for (int i = 0; i < symbols.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string symbol = symbols[i];
            PairBasisRead rawBars = await ReadBarsForBasisAsync(
                symbol, request.AsOfDate, request.StrictPriceBasis, cancellationToken).ConfigureAwait(false);

            rawBarsBySymbol[symbol] = rawBars;
            hasCaBySymbol[symbol] = HasCorporateActionMetadata(rawBars.Bars.AsSpan());
            if (!rawBars.Bars.IsEmpty)
            {
                DateOnly lastDate = rawBars.Bars[^1].TradingDate;
                if (!latestObservedDate.HasValue || lastDate > latestObservedDate.Value)
                {
                    latestObservedDate = lastDate;
                }
            }

            (TickerMetadata? meta, bool readFailed) = await TryLoadMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
            metadataBySymbol[symbol] = meta;
            if (readFailed)
            {
                AddUniqueWarning(warnings, MarketMetadataReadFailedWarning);
            }
        }

        FrozenByScreenCollector? frozenBy = byOptions is null ? null
            : FreezeByFamily(symbols, metadataBySymbol, request.RequireSameSector, cancellationToken);
        int preFilterPairCount = symbols.Count * (symbols.Count - 1) / 2;
        var evaluatedEntries = new List<ScreenedPairIntermediate>();
        var fdrInputs = new List<BhFdrInput>();
        bool anyPartialCaMetadata = false;

        for (int i = 0; i < symbols.Count; i++)
        {
            for (int j = i + 1; j < symbols.Count; j++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PairCanonicalKey pair = PairCanonicalKey.Create(symbols[i], symbols[j]);
                string symA = pair.SymbolA;
                string symB = pair.SymbolB;

                TickerMetadata? metaA = metadataBySymbol[symA];
                TickerMetadata? metaB = metadataBySymbol[symB];

                string? metadataExclusion = GetScreenMetadataExclusion(metaA, metaB, request.RequireSameSector);
                if (metadataExclusion is not null)
                {
                    IncrementReason(excludedCounts, metadataExclusion);
                    continue;
                }

                PairBasisRead rawA = rawBarsBySymbol[symA];
                PairBasisRead rawB = rawBarsBySymbol[symB];

                if (!TryAlignPairSeriesSafe(
                        symA,
                        rawA,
                        symB,
                        rawB,
                        request.StrictPriceBasis,
                        out AlignedPairData? aligned,
                        out string? alignFailureReason))
                {
                    IncrementReason(excludedCounts, alignFailureReason!);
                    frozenBy?.RecordUnavailable(pair, alignFailureReason!);
                    continue;
                }

                if (aligned!.InnerJoinCount < PairTradingDefaults.MinEngleGrangerSampleSize)
                {
                    IncrementReason(excludedCounts, InsufficientHistoryReason);
                    frozenBy?.RecordUnavailable(pair, InsufficientHistoryReason);
                    continue;
                }

                bool bothHaveCa = hasCaBySymbol[symA] && hasCaBySymbol[symB];
                if (!TryEvaluateScreenedPair(
                        pair,
                        aligned,
                        request.FormationLookbackDays,
                        bothHaveCa,
                        frozenBy,
                        cancellationToken,
                        out ScreenedPairIntermediate evaluatedEntry,
                        out string? exclusionReason,
                        out bool statisticsAttempted))
                {
                    IncrementReason(excludedCounts, exclusionReason!);
                    frozenBy?.RecordUnavailable(pair, exclusionReason!, statisticsAttempted);
                    continue;
                }

                if (!bothHaveCa)
                {
                    anyPartialCaMetadata = true;
                }

                fdrInputs.Add(new BhFdrInput(pair, evaluatedEntry.RawPValue));
                evaluatedEntries.Add(evaluatedEntry);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        BhFdrResultItem[] fdrResults = BhFdrKernel.Apply(CollectionsMarshal.AsSpan(fdrInputs), request.BhFdrAlpha);
        cancellationToken.ThrowIfCancellationRequested();
        var fdrByPairId = new Dictionary<string, BhFdrResultItem>(fdrResults.Length, StringComparer.Ordinal);
        int significantPairCount = 0;
        for (int i = 0; i < fdrResults.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BhFdrResultItem item = fdrResults[i];
            fdrByPairId[item.Pair.PairId] = item;
            if (item.IsSignificant)
            {
                significantPairCount++;
            }
        }

        var candidates = new List<PairScreenCandidate>(evaluatedEntries.Count);
        for (int i = 0; i < evaluatedEntries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScreenedPairIntermediate entry = evaluatedEntries[i];
            BhFdrResultItem fdrItem = fdrByPairId[entry.Pair.PairId];
            candidates.Add(new PairScreenCandidate(
                Pair: entry.Pair,
                GateClassification: entry.Gate,
                RawPValue: HonestValue<double?>.Calculated(fdrItem.RawPValue),
                AdjustedQValue: HonestValue<double?>.Calculated(fdrItem.AdjustedQValue),
                HedgeRatioOls: entry.HedgeRatioOls,
                HedgeRatioTls: entry.HedgeRatioTls,
                OuHalfLifeDays: entry.OuHalfLifeDays,
                LatestZScore: entry.LatestZScore,
                PriceBasisStatus: entry.PriceBasisStatus));
        }

        cancellationToken.ThrowIfCancellationRequested();
        candidates.Sort(CompareCandidatesDeterministically);
        cancellationToken.ThrowIfCancellationRequested();

        bool isTruncated = false;
        if (request.MaxReturnedPairs is { } maxCap && candidates.Count > maxCap)
        {
            candidates.RemoveRange(maxCap, candidates.Count - maxCap);
            isTruncated = true;
            AddUniqueWarning(warnings, ScreenResultsTruncatedWarning);
        }

        if (anyPartialCaMetadata)
        {
            AddUniqueWarning(warnings, DividendAdjustmentLookaheadWarning);
            AddUniqueWarning(warnings, CorporateActionPartialWarning);
        }

        DateOnly resolvedAsOfDate = ResolveAsOfDate(request.AsOfDate, latestObservedDate);
        var response = new PairScreenResponse(
            AsOfDate: resolvedAsOfDate,
            EvaluatedSymbolCount: symbols.Count,
            PreFilterPairCount: preFilterPairCount,
            EvaluatedPairCount: evaluatedEntries.Count,
            SignificantPairCount: significantPairCount,
            Candidates: candidates.ToImmutableArray(),
            IsTruncated: isTruncated,
            ResultHandleId: null,
            ExcludedReasonCounts: excludedCounts.ToImmutableDictionary(StringComparer.Ordinal),
            Warnings: warnings.ToImmutableArray())
        {
            FrozenBy = byOptions is null ? null
                : frozenBy!.Build(request.BhFdrAlpha, byOptions.MaxReturnedRows, significantPairCount, cancellationToken),
        };
        cancellationToken.ThrowIfCancellationRequested();
        return response;
    }

    /// <inheritdoc />
    public async Task<PairSpreadAnalysisResponse> AnalyzePairSpreadAsync(
        PairSpreadAnalysisRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        PairCanonicalKey pair = PairCanonicalKey.Create(request.SymbolY, request.SymbolX);
        string symbolY = NormalizeSymbol(request.SymbolY);
        string symbolX = NormalizeSymbol(request.SymbolX);

        PairTradingDefaults.ValidateEngleGrangerSampleSize(request.FormationLookbackDays);
        PairTradingDefaults.ValidateZScoreWindow(request.ZScoreWindow);
        PairTradingDefaults.ValidateZThresholds(request.EntryZ, request.ExitZ, request.StopZ, request.BiasZ);

        if (request.AllocatedGrossCapital <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.AllocatedGrossCapital,
                "AllocatedGrossCapital must be strictly positive.");
        }

        int lotSizeY = LotSizingKernel.ResolveLotSize(request.LotSizeYOverride, request.MarketProfileId);
        int lotSizeX = LotSizingKernel.ResolveLotSize(request.LotSizeXOverride, request.MarketProfileId);

        PairBasisRead rawY = await ReadBarsForBasisAsync(
            symbolY, request.AsOfDate, request.StrictPriceBasis, cancellationToken).ConfigureAwait(false);
        PairBasisRead rawX = await ReadBarsForBasisAsync(
            symbolX, request.AsOfDate, request.StrictPriceBasis, cancellationToken).ConfigureAwait(false);

        (TickerMetadata? metaY, bool readFailedY) = await TryLoadMetadataAsync(symbolY, cancellationToken).ConfigureAwait(false);
        (TickerMetadata? metaX, bool readFailedX) = await TryLoadMetadataAsync(symbolX, cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        var warnings = new List<string>();
        AddUniqueWarning(warnings, StatisticalConvergenceWarning);
        if (readFailedY || readFailedX)
        {
            AddUniqueWarning(warnings, MarketMetadataReadFailedWarning);
        }

        HonestValue<string?> currency = ResolveCurrencyStatus(metaY, metaX, warnings);

        bool bothHaveCa = HasCorporateActionMetadata(rawY.Bars.AsSpan()) && HasCorporateActionMetadata(rawX.Bars.AsSpan());
        HonestValue<string?> signalPriceBasis = HonestValue<string?>.Calculated(
            bothHaveCa ? "FORWARD_ADJUSTED_TOTAL_RETURN" : "SPLIT_ADJUSTED_NO_CA_METADATA");
        HonestValue<string?> accountingPriceBasis = HonestValue<string?>.Calculated(
            bothHaveCa ? "UNADJUSTED_RAW_ACCOUNTING" : "SPLIT_ADJUSTED_ACCOUNTING_NO_CA_METADATA");
        if (!bothHaveCa)
        {
            AddUniqueWarning(warnings, DividendAdjustmentLookaheadWarning);
            AddUniqueWarning(warnings, CorporateActionPartialWarning);
        }

        DateOnly? latestRawDate = ResolveLatestRawDate(rawY.Bars.AsSpan(), rawX.Bars.AsSpan());
        DateOnly fallbackAsOfDate = ResolveAsOfDate(request.AsOfDate, latestRawDate);

        if (!TryAlignPairSeriesSafe(
                symbolY,
                rawY,
                symbolX,
                rawX,
                request.StrictPriceBasis,
                out AlignedPairData? aligned,
                out string? alignFailureReason))
        {
            AddUniqueWarning(warnings, alignFailureReason!);
            if (request.StrictPriceBasis)
            {
                signalPriceBasis = HonestValue<string?>.Unassessed(alignFailureReason!);
                accountingPriceBasis = HonestValue<string?>.Unassessed(alignFailureReason!);
            }

            return BuildUnassessedSpreadResponse(
                pair,
                symbolY,
                symbolX,
                fallbackAsOfDate,
                currency,
                signalPriceBasis,
                accountingPriceBasis,
                request,
                lotSizeY,
                lotSizeX,
                alignFailureReason!,
                hasDataFault: true,
                warnings);
        }

        if (aligned!.InnerJoinCount == 0)
        {
            AddUniqueWarning(warnings, InsufficientHistoryReason);
            return BuildUnassessedSpreadResponse(
                pair,
                symbolY,
                symbolX,
                fallbackAsOfDate,
                currency,
                signalPriceBasis,
                accountingPriceBasis,
                request,
                lotSizeY,
                lotSizeX,
                InsufficientHistoryReason,
                hasDataFault: false,
                warnings);
        }

        return EvaluateAlignedPairSpread(
            pair,
            symbolY,
            symbolX,
            aligned,
            request,
            currency,
            signalPriceBasis,
            accountingPriceBasis,
            lotSizeY,
            lotSizeX,
            warnings);
    }

    /// <inheritdoc />
    public Task<PairBacktestResponse> RunPairBacktestAsync(
        PairBacktestRequest request,
        CancellationToken cancellationToken = default) => RunPairBacktestCoreAsync(request, null, cancellationToken);

    /// <summary>
    /// Explicit Core route for causal observations. Existing backtest and MCP callers
    /// retain their strategy, result shape, and benchmark behavior.
    /// </summary>
    public async Task<PairBacktestCausalDiagnosticsResult> RunPairBacktestWithCausalDiagnosticsAsync(
        PairBacktestRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new PairCausalDiagnosticsSession(request);
        PairBacktestResponse response = await RunPairBacktestCoreAsync(request, diagnostics, cancellationToken)
            .ConfigureAwait(false);
        return diagnostics.Complete(response);
    }

    private async Task<PairBacktestResponse> RunPairBacktestCoreAsync(
        PairBacktestRequest request,
        PairCausalDiagnosticsSession? diagnostics,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        PairCanonicalKey pair = ValidateBacktestRequestBeforeIo(request, validateResearchCostRates: diagnostics is not null);
        string symbolY = NormalizeSymbol(request.SymbolY);
        string symbolX = NormalizeSymbol(request.SymbolX);

        // Strict causal cut at request.EndDate; request.StartDate marks the start of the full backtest
        // period (including the initial formation window), matching PairBacktestEngine.FilterBarsByDateRange.
        PairBasisRead rawY = await ReadBarsForBasisAsync(
            symbolY, request.EndDate, request.StrictPriceBasis, cancellationToken).ConfigureAwait(false);
        PairBasisRead rawX = await ReadBarsForBasisAsync(
            symbolX, request.EndDate, request.StrictPriceBasis, cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        var mandatoryWarnings = new List<string>
        {
            SurvivorshipBiasWarning,
            StatisticalConvergenceWarning,
        };

        bool bothHaveCa = HasCorporateActionMetadata(rawY.Bars.AsSpan()) && HasCorporateActionMetadata(rawX.Bars.AsSpan());
        if (!bothHaveCa)
        {
            AddUniqueWarning(mandatoryWarnings, DividendAdjustmentLookaheadWarning);
            AddUniqueWarning(mandatoryWarnings, CorporateActionPartialWarning);
        }

        if (!TryAlignPairSeriesSafe(
                symbolY,
                rawY,
                symbolX,
                rawX,
                request.StrictPriceBasis,
                out AlignedPairData? aligned,
                out string? alignFailureReason))
        {
            AddUniqueWarning(mandatoryWarnings, alignFailureReason!);
            DateOnly fallbackDate = ResolveAsOfDate(request.EndDate, ResolveLatestRawDate(rawY.Bars.AsSpan(), rawX.Bars.AsSpan()));
            return BuildUnassessedBacktestResponse(
                pair,
                symbolY,
                symbolX,
                request,
                fallbackDate,
                alignFailureReason!,
                mandatoryWarnings.ToImmutableArray());
        }

        PairBacktestResponse response;
        if (diagnostics is null)
        {
            response = PairBacktestEngine.Run(request, aligned!, cancellationToken);
        }
        else
        {
            DateOnly? formationCutoff = diagnostics.MarketBetaOnly
                ? PairBacktestEngine.GetDiagnosticsFormationCutoff(request, aligned!)
                : null;
            PairBacktestBenchmarkInput? benchmark = formationCutoff is { } cutoff
                ? await ReadDiagnosticBenchmarkAsync(request, cutoff, cancellationToken).ConfigureAwait(false)
                : null;
            response = PairBacktestEngine.RunWithCausalDiagnostics(request, aligned!, benchmark,
                diagnostics, cancellationToken).Response;
        }

        return response with
        {
            Warnings = MergeWarningsUnique(response.Warnings, mandatoryWarnings),
        };
    }

    private async Task<PairBacktestBenchmarkInput> ReadDiagnosticBenchmarkAsync(
        PairBacktestRequest request,
        DateOnly formationCutoff,
        CancellationToken cancellationToken)
    {
        if (!TickerSymbol.TryCanonicalizeNonSynthetic(request.SpreadModel?.BenchmarkSymbol, out string canonical))
        {
            return new(null, ImmutableArray<DualPriceBar>.Empty, PairCausalDiagnosticsSession.BenchmarkIdentityMismatch);
        }

        try
        {
            // Truncate before reconstruction: even a malformed future row must
            // not invalidate the historical formation sample.
            PairBasisRead raw = await ReadBarsForBasisAsync(canonical, formationCutoff,
                request.StrictPriceBasis, cancellationToken).ConfigureAwait(false);
            if (!TryReconstructDualPricesSafe(raw, request.StrictPriceBasis,
                out ImmutableArray<DualPriceBar> reconstructed, out string? reason))
            {
                return new(canonical, ImmutableArray<DualPriceBar>.Empty, reason ?? BenchmarkDataUnacquiredWarning);
            }

            return new(canonical, reconstructed, reconstructed.IsEmpty ? BenchmarkDataUnacquiredWarning : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(canonical, ImmutableArray<DualPriceBar>.Empty, BenchmarkDataUnacquiredWarning);
        }
    }

    /// <inheritdoc />
    public async Task<PairRiskEvaluationResponse> EvaluatePairRisksAsync(
        PairRiskEvaluationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        PairCanonicalKey pair = ValidateRiskRequestBeforeIo(request);
        string symbolY = NormalizeSymbol(request.SymbolY);
        string symbolX = NormalizeSymbol(request.SymbolX);

        PairBasisRead rawY = await ReadBarsForBasisAsync(
            symbolY, request.AsOfDate, request.StrictPriceBasis, cancellationToken).ConfigureAwait(false);
        PairBasisRead rawX = await ReadBarsForBasisAsync(
            symbolX, request.AsOfDate, request.StrictPriceBasis, cancellationToken).ConfigureAwait(false);

        var extraWarnings = new List<string>
        {
            StatisticalConvergenceWarning,
        };

        bool bothHaveCa = HasCorporateActionMetadata(rawY.Bars.AsSpan()) && HasCorporateActionMetadata(rawX.Bars.AsSpan());
        if (!bothHaveCa)
        {
            AddUniqueWarning(extraWarnings, DividendAdjustmentLookaheadWarning);
            AddUniqueWarning(extraWarnings, CorporateActionPartialWarning);
        }

        ImmutableArray<DualPriceBar> benchmarkBars = ImmutableArray<DualPriceBar>.Empty;
        if (!string.IsNullOrEmpty(request.BenchmarkSymbol))
        {
            string benchmarkSymbol = NormalizeSymbol(request.BenchmarkSymbol);
            PairBasisRead rawBench = await ReadBarsForBasisAsync(
                benchmarkSymbol, request.AsOfDate, request.StrictPriceBasis, cancellationToken).ConfigureAwait(false);

            if (!TryReconstructDualPricesSafe(
                    rawBench,
                    request.StrictPriceBasis,
                    out ImmutableArray<DualPriceBar> reconstructedBench,
                    out string? benchFailureReason))
            {
                AddUniqueWarning(extraWarnings, BenchmarkDataUnacquiredWarning);
                AddUniqueWarning(extraWarnings, benchFailureReason!);
                benchmarkBars = ImmutableArray<DualPriceBar>.Empty;
            }
            else
            {
                benchmarkBars = reconstructedBench;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        AlignedPairData aligned;
        double estimatedHedgeRatio;
        if (!TryAlignPairSeriesSafe(
                symbolY,
                rawY,
                symbolX,
                rawX,
                request.StrictPriceBasis,
                out AlignedPairData? alignedCandidate,
                out string? alignFailureReason))
        {
            AddUniqueWarning(extraWarnings, alignFailureReason!);
            aligned = CreateEmptyAlignedPairData(pair, symbolY, symbolX);
            estimatedHedgeRatio = double.NaN;
        }
        else
        {
            aligned = alignedCandidate!;
            estimatedHedgeRatio = EstimateHedgeRatioForRisk(aligned, request.LookbackDays);
        }

        PairRiskEvaluationResponse response = PairRiskEvaluator.Evaluate(
            request,
            aligned,
            estimatedHedgeRatio,
            referenceSide: PairPositionSide.LongYShortX,
            benchmarkBars: benchmarkBars.AsSpan());

        return response with
        {
            Warnings = MergeWarningsUnique(response.Warnings, extraWarnings),
        };
    }

    private static bool TryEvaluateScreenedPair(
        PairCanonicalKey pair,
        AlignedPairData aligned,
        int formationLookbackDays,
        bool bothHaveCa,
        FrozenByScreenCollector? frozenBy,
        CancellationToken cancellationToken,
        out ScreenedPairIntermediate evaluatedEntry,
        out string? exclusionReason,
        out bool statisticsAttempted)
    {
        statisticsAttempted = false;
        int takeCount = Math.Min(aligned.InnerJoinCount, formationLookbackDays);
        int startIndex = aligned.InnerJoinCount - takeCount;
        ReadOnlySpan<DualPriceBar> statA = aligned.StatisticalBarsY.AsSpan(startIndex, takeCount);
        ReadOnlySpan<DualPriceBar> statB = aligned.StatisticalBarsX.AsSpan(startIndex, takeCount);

        (double windowMissingRatio, int windowMaxConsecMissing) = ComputeWindowMissingness(
            aligned.BacktestBarsY.AsSpan(),
            aligned.BacktestBarsX.AsSpan(),
            statA[0].TradingDate,
            statA[^1].TradingDate);

        if (windowMissingRatio > MaxAllowedMissingRatio || windowMaxConsecMissing >= MaxAllowedConsecutiveMissingDays)
        {
            evaluatedEntry = default;
            exclusionReason = MissingDataThresholdExceededReason;
            return false;
        }

        if (!TryBuildLogPrices(statA, statB, out double[] logA, out double[] logB))
        {
            evaluatedEntry = default;
            exclusionReason = NonPositivePriceReason;
            return false;
        }

        statisticsAttempted = true;
        EngleGrangerResult eg = EngleGrangerKernel.RunBidirectional(logA, logB);
        if (!eg.BonferroniPValue.HasValue || !eg.BonferroniPValue.Value.HasValue)
        {
            evaluatedEntry = default;
            exclusionReason = CointegrationTestUnassessedReason;
            return false;
        }

        double rawPValue = eg.BonferroniPValue.Value.Value;
        TlsRegressionResult tls = TlsRegressionKernel.Fit(logA, logB);

        KpssResult kpss;
        OuHalfLifeResult ouHalfLife;
        HonestValue<double?> latestZScore;
        if (TryComputeOlsResiduals(logA, logB, eg.YOnX, out double[] residuals))
        {
            kpss = KpssKernel.ComputeLevelStationarity(residuals);
            ouHalfLife = OuHalfLifeKernel.Estimate(residuals);
            int zWindow = Math.Min(PairTradingDefaults.DefaultZScoreWindow, residuals.Length - 1);
            latestZScore = zWindow >= PairTradingDefaults.MinZScoreWindow
                ? LaggedZScoreKernel.ComputeAt(statA[^1].TradingDate, residuals, residuals.Length - 1, zWindow).ZScore
                : HonestValue<double?>.Unassessed("INSUFFICIENT_ZSCORE_WINDOW");
        }
        else
        {
            kpss = CreateUnassessedKpss("OLS_RESIDUALS_UNAVAILABLE");
            ouHalfLife = CreateUnassessedOuHalfLife(logA.Length, "OLS_RESIDUALS_UNAVAILABLE");
            latestZScore = HonestValue<double?>.Unassessed("OLS_RESIDUALS_UNAVAILABLE");
        }

        frozenBy?.Evaluate(pair, logA, logB, formationLookbackDays, eg, kpss, cancellationToken);
        CointegrationGateClassification gate = KpssKernel.ClassifyGate(eg, kpss);
        HonestValue<string?> priceBasisStatus = HonestValue<string?>.Calculated(
            bothHaveCa ? "DUAL_FORWARD_ADJUSTED_AND_RAW" : "SPLIT_ADJUSTED_NO_CA_METADATA");

        evaluatedEntry = new ScreenedPairIntermediate(
            Pair: pair,
            Gate: gate,
            RawPValue: rawPValue,
            HedgeRatioOls: eg.YOnX.HedgeRatio,
            HedgeRatioTls: tls.HedgeRatio,
            OuHalfLifeDays: ouHalfLife.HalfLifeTradingDays,
            LatestZScore: latestZScore,
            PriceBasisStatus: priceBasisStatus);
        exclusionReason = null;
        return true;
    }

    private static PairSpreadAnalysisResponse EvaluateAlignedPairSpread(
        PairCanonicalKey pair,
        string symbolY,
        string symbolX,
        AlignedPairData aligned,
        PairSpreadAnalysisRequest request,
        HonestValue<string?> currency,
        HonestValue<string?> signalPriceBasis,
        HonestValue<string?> accountingPriceBasis,
        int lotSizeY,
        int lotSizeX,
        List<string> warnings)
    {
        int takeCount = Math.Min(aligned.InnerJoinCount, request.FormationLookbackDays);
        int startIndex = aligned.InnerJoinCount - takeCount;
        ReadOnlySpan<DualPriceBar> statY = aligned.StatisticalBarsY.AsSpan(startIndex, takeCount);
        ReadOnlySpan<DualPriceBar> statX = aligned.StatisticalBarsX.AsSpan(startIndex, takeCount);
        DateOnly resolvedAsOfDate = request.AsOfDate ?? statY[^1].TradingDate;

        (double windowMissingRatio, int windowMaxConsecMissing) = ComputeWindowMissingness(
            aligned.BacktestBarsY.AsSpan(),
            aligned.BacktestBarsX.AsSpan(),
            statY[0].TradingDate,
            statY[^1].TradingDate);

        bool hasDataFault = windowMissingRatio > MaxAllowedMissingRatio || windowMaxConsecMissing >= MaxAllowedConsecutiveMissingDays;
        if (hasDataFault)
        {
            AddUniqueWarning(warnings, MissingDataThresholdExceededReason);
        }

        if (!TryBuildLogPrices(statY, statX, out double[] logY, out double[] logX))
        {
            AddUniqueWarning(warnings, NonPositivePriceReason);
            return BuildUnassessedSpreadResponse(
                pair,
                symbolY,
                symbolX,
                resolvedAsOfDate,
                currency,
                signalPriceBasis,
                accountingPriceBasis,
                request,
                lotSizeY,
                lotSizeX,
                NonPositivePriceReason,
                hasDataFault: true,
                warnings);
        }

        UnitRootPrecheckResult precheckY = EngleGrangerKernel.RunUnitRootPrecheck(symbolY, logY);
        UnitRootPrecheckResult precheckX = EngleGrangerKernel.RunUnitRootPrecheck(symbolX, logX);
        if (!precheckY.IsIntegratedOrderOne || !precheckX.IsIntegratedOrderOne)
        {
            AddUniqueWarning(warnings, NonI1PrecheckDetectedWarning);
        }

        EngleGrangerResult engleGranger = EngleGrangerKernel.RunBidirectional(logY, logX);
        if (engleGranger.SelectedDirection == EngleGrangerDirection.XOnY)
        {
            AddUniqueWarning(warnings, EgSelectedDirectionXOnYWarning);
        }

        TlsRegressionResult tls = TlsRegressionKernel.Fit(logY, logX);
        JohansenResult johansen = JohansenKernel.RunBivariate(logY, logX);

        KpssResult kpss;
        OuHalfLifeResult ouHalfLife;
        LaggedZScoreSnapshot latestZScore;
        OlsCusumResult cusum;

        if (TryComputeOlsResiduals(logY, logX, engleGranger.YOnX, out double[] residuals))
        {
            kpss = KpssKernel.ComputeLevelStationarity(residuals);
            ouHalfLife = OuHalfLifeKernel.Estimate(residuals);
            latestZScore = LaggedZScoreKernel.ComputeAt(
                statY[^1].TradingDate,
                residuals,
                residuals.Length - 1,
                request.ZScoreWindow);
            cusum = OlsCusumKernel.Compute(residuals);
        }
        else
        {
            const string residualReason = "OLS_RESIDUALS_UNAVAILABLE";
            kpss = CreateUnassessedKpss(residualReason);
            ouHalfLife = CreateUnassessedOuHalfLife(logY.Length, residualReason);
            latestZScore = CreateUnassessedZScore(statY[^1].TradingDate, request.ZScoreWindow, residualReason);
            cusum = CreateUnassessedCusum(logY.Length, residualReason);
        }

        CointegrationGateClassification gate = KpssKernel.ClassifyGate(engleGranger, kpss);
        if (gate == CointegrationGateClassification.InsufficientData)
        {
            AddUniqueWarning(warnings, InsufficientHistoryReason);
        }

        double sizingHedgeRatio = engleGranger.YOnX.HedgeRatio.HasValue && engleGranger.YOnX.HedgeRatio.Value.HasValue
            ? engleGranger.YOnX.HedgeRatio.Value.Value
            : double.NaN;

        DualPriceBar latestBarY = statY[^1];
        DualPriceBar latestBarX = statX[^1];
        LotSizingResult positionSizing = LotSizingKernel.Compute(
            latestBarY.RawClose,
            latestBarX.RawClose,
            sizingHedgeRatio,
            request.AllocatedGrossCapital,
            lotSizeY,
            lotSizeX);

        bool hasSufficientData = statY.Length >= PairTradingDefaults.MinEngleGrangerSampleSize
            && gate != CointegrationGateClassification.InsufficientData
            && latestZScore.ZScore.HasValue;
        bool isRegimeBroken = cusum.IsRegimeBroken
            || gate == CointegrationGateClassification.NonStationarySpurious;

        PairFsmTransition fsmTransition = PairStateMachine.Evaluate(new PairFsmEvaluationInput(
            TradingDate: statY[^1].TradingDate,
            IsStrategyEnabled: true,
            HasSufficientData: hasSufficientData,
            HasDataFault: hasDataFault,
            IsRegimeBroken: isRegimeBroken,
            BothLegsTradableNextOpen: latestBarY.IsObserved && latestBarX.IsObserved,
            PassedLotSizing: positionSizing.PassedRoundingCheck,
            ZScore: latestZScore.ZScore,
            EntryZ: request.EntryZ,
            ExitZ: request.ExitZ,
            StopZ: request.StopZ,
            BiasZ: request.BiasZ,
            MaxHoldingTradingDays: PairTradingDefaults.DefaultMaxHoldingTradingDays,
            CooldownTradingDays: PairTradingDefaults.DefaultCooldownTradingDays,
            CurrentState: PairRuntimeOrthogonalState.Initial));

        BertramThresholdResult? optimalThreshold = null;
        if (request.OptimalThreshold is { Method: not OptimalThresholdMethod.None } opt)
        {
            SpreadFormulaType spreadFormulaType = request.SpreadModel?.Formula ?? SpreadFormulaType.LogPriceResidual;
            double costBps = opt.OneWayCostBpsOverride ?? PairTradingDefaults.DefaultOneWayCostBps;
            double rfPercent = opt.RiskFreeRateAnnualPercentOverride ?? 0.0;
            int tradingDaysPerYear = PairSpreadZScoreFactory.ResolveTradingDaysPerYear(
                AnnualizationMode.MarketProfile,
                request.MarketProfileId);
            if (engleGranger.YOnX.HedgeRatio is { HasValue: true, Value: double hedgeRatioForBertram })
            {
                optimalThreshold = BertramThresholdKernel.ComputeOptimalThreshold(
                    opt.Method,
                    spreadFormulaType,
                    ouHalfLife,
                    hedgeRatioForBertram,
                    costBps,
                    rfPercent,
                    tradingDaysPerYear,
                    request.BiasZ,
                    request.StopZ);
            }
            else
            {
                string reason = engleGranger.YOnX.HedgeRatio.Reason ?? PairTradingReasonCodes.InvalidOuParameters;
                optimalThreshold = BertramThresholdKernel.CreateUnassessed(
                    opt.Method,
                    reason,
                    HonestValue<double?>.Unassessed(reason),
                    ImmutableArray<string>.Empty);
            }
        }

        return new PairSpreadAnalysisResponse(
            Pair: pair,
            SymbolY: symbolY,
            SymbolX: symbolX,
            AsOfDate: resolvedAsOfDate,
            Currency: currency,
            SignalPriceBasis: signalPriceBasis,
            AccountingPriceBasis: accountingPriceBasis,
            GateClassification: gate,
            PrecheckY: precheckY,
            PrecheckX: precheckX,
            EngleGranger: engleGranger,
            Kpss: kpss,
            Tls: tls,
            Johansen: johansen,
            OuHalfLife: ouHalfLife,
            LatestZScore: latestZScore,
            Cusum: cusum,
            PositionSizing: positionSizing,
            FsmTransition: fsmTransition,
            Warnings: warnings.ToImmutableArray())
        {
            OptimalThreshold = optimalThreshold,
        };
    }

    private readonly record struct PairBasisRead(
        ImmutableArray<PairRawBar> Bars,
        decimal? AttestedMultiplier,
        decimal? NonStrictPostDateSplitMultiplier = null);

    private async ValueTask<PairBasisRead> ReadBarsForBasisAsync(
        string symbol, DateOnly? endDate, bool strictPriceBasis, CancellationToken cancellationToken)
    {
        if (!strictPriceBasis)
        {
            ImmutableArray<PairRawBar> bars = await ReadRawBarsNormalizedAsync(symbol, null, endDate, cancellationToken).ConfigureAwait(false);
            decimal? postDateSplitMultiplier = endDate.HasValue && !bars.IsEmpty
                ? await _rawBarSource.GetPostDateSplitMultiplierAsync(symbol, endDate.Value, cancellationToken).ConfigureAwait(false)
                : null;
            return new(bars, null, postDateSplitMultiplier);
        }

        cancellationToken.ThrowIfCancellationRequested();
        PairAttestedRawBarRead result = await _rawBarSource
            .ReadAttestedPairRawBarsAsync(symbol, endDate, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return result.Status == PairAttestedReadStatus.Verified
            && result.Snapshot is { } snapshot
            && snapshot.TryGetSuffixMultiplier(symbol, endDate, cancellationToken, out decimal multiplier)
            ? new(snapshot.Rows, multiplier)
            : new(ImmutableArray<PairRawBar>.Empty, null);
    }

    private async Task<ImmutableArray<PairRawBar>> ReadRawBarsNormalizedAsync(
        string symbol,
        DateOnly? startDate,
        DateOnly? endDate,
        CancellationToken cancellationToken)
    {
        ImmutableArray<PairRawBar> raw = await _rawBarSource
            .ReadPairRawBarsAsync(symbol, startDate: startDate, endDate: endDate, cancellationToken)
            .ConfigureAwait(false);

        if (raw.IsDefaultOrEmpty)
        {
            return ImmutableArray<PairRawBar>.Empty;
        }

        if (!startDate.HasValue && !endDate.HasValue)
        {
            return raw;
        }

        // Defensive causal boundary enforcement even if an IPairRawBarSource ignores date bounds.
        bool needsFilter = false;
        for (int i = 0; i < raw.Length; i++)
        {
            DateOnly date = raw[i].TradingDate;
            if ((startDate.HasValue && date < startDate.Value)
                || (endDate.HasValue && date > endDate.Value))
            {
                needsFilter = true;
                break;
            }
        }

        if (!needsFilter)
        {
            return raw;
        }

        var filtered = ImmutableArray.CreateBuilder<PairRawBar>(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            PairRawBar bar = raw[i];
            if (startDate.HasValue && bar.TradingDate < startDate.Value)
            {
                continue;
            }

            if (endDate.HasValue && bar.TradingDate > endDate.Value)
            {
                continue;
            }

            filtered.Add(bar);
        }

        return filtered.ToImmutable();
    }

    private async Task<(TickerMetadata? Metadata, bool ReadFailed)> TryLoadMetadataAsync(
        string symbol,
        CancellationToken cancellationToken)
    {
        if (_marketDataSource is null)
        {
            return (null, false);
        }

        try
        {
            TickerMetadata? meta = await _marketDataSource
                .TryGetStoredMetadataAsync(symbol, cancellationToken)
                .ConfigureAwait(false);
            return (meta, false);
        }
        catch (DataUnavailableException)
        {
            return (null, true);
        }
    }

    private DateOnly ResolveAsOfDate(DateOnly? requestedAsOfDate, DateOnly? latestObservedDate)
    {
        if (requestedAsOfDate.HasValue)
        {
            return requestedAsOfDate.Value;
        }

        if (latestObservedDate.HasValue)
        {
            return latestObservedDate.Value;
        }

        return DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
    }

    private static PairCanonicalKey ValidateBacktestRequestBeforeIo(PairBacktestRequest request, bool validateResearchCostRates)
    {
        PairCanonicalKey pair = PairCanonicalKey.Create(request.SymbolY, request.SymbolX);
        PairTradingDefaults.ValidateZThresholds(request.EntryZ, request.ExitZ, request.StopZ, request.BiasZ);
        PairTradingDefaults.ValidateZScoreWindow(request.ZScoreWindow);
        PairTradingDefaults.ValidateCooldownDays(request.CooldownTradingDays);

        if (request.FormationLookbackDays < PairTradingDefaults.MinEngleGrangerSampleSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.FormationLookbackDays,
                $"Formation lookback days must be at least {PairTradingDefaults.MinEngleGrangerSampleSize}.");
        }

        if (request.TradingPeriodDays < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.TradingPeriodDays,
                "Trading period days must be at least 1.");
        }

        if (request.MaxHoldingTradingDays < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.MaxHoldingTradingDays,
                "Maximum holding trading days must be at least 1.");
        }

        if (request.AllocatedGrossCapital <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.AllocatedGrossCapital,
                "Allocated gross capital must be strictly positive.");
        }

        if (!double.IsFinite(request.RiskFreeRateAnnualPercent))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.RiskFreeRateAnnualPercent,
                "Risk-free rate annual percentage must be finite.");
        }

        if (request.StartDate.HasValue && request.EndDate.HasValue && request.StartDate.Value > request.EndDate.Value)
        {
            throw new ArgumentException("StartDate cannot be later than EndDate.", nameof(request));
        }

        double oneWayCostBps = request.OneWayCostBps ?? PairTradingDefaults.DefaultOneWayCostBps;
        double annualBorrowRatePercent = request.AnnualBorrowRatePercent ?? PairTradingDefaults.DefaultAnnualBorrowRatePercent;
        PairTradingDefaults.ValidateCostParameters(oneWayCostBps, annualBorrowRatePercent);
        if (validateResearchCostRates)
        {
            PairBacktestEngine.ValidateResearchCostRates(oneWayCostBps, annualBorrowRatePercent);
        }

        _ = LotSizingKernel.ResolveLotSize(request.LotSizeYOverride, request.MarketProfileId);
        _ = LotSizingKernel.ResolveLotSize(request.LotSizeXOverride, request.MarketProfileId);

        return pair;
    }

    private static PairCanonicalKey ValidateRiskRequestBeforeIo(PairRiskEvaluationRequest request)
    {
        PairCanonicalKey pair = PairCanonicalKey.Create(request.SymbolY, request.SymbolX);

        if (!string.IsNullOrEmpty(request.BenchmarkSymbol))
        {
            ValidateSingleSymbol(request.BenchmarkSymbol, nameof(request));
        }

        if (request.LookbackDays < MinRiskLookbackDays)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.LookbackDays,
                $"LookbackDays must be at least {MinRiskLookbackDays}.");
        }

        if (request.AllocatedGrossCapital <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.AllocatedGrossCapital,
                "Allocated gross capital must be strictly positive.");
        }

        _ = LotSizingKernel.ResolveLotSize(request.LotSizeYOverride, request.MarketProfileId);
        _ = LotSizingKernel.ResolveLotSize(request.LotSizeXOverride, request.MarketProfileId);

        return pair;
    }

    private static string NormalizeSymbol(string symbol) => symbol.Trim().ToUpperInvariant();

    private static string ValidateSingleSymbol(string raw, string paramName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ArgumentException("Symbol must not be null or whitespace.", paramName);
        }

        for (int i = 0; i < raw.Length; i++)
        {
            if (char.IsControl(raw[i]))
            {
                throw new ArgumentException("Symbol must not contain control characters.", paramName);
            }
        }

        string normalized = NormalizeSymbol(raw);
        if (normalized.Contains("__", StringComparison.Ordinal))
        {
            throw new ArgumentException("Symbol must not contain the canonical pair delimiter '__'.", paramName);
        }

        for (int i = 0; i < normalized.Length; i++)
        {
            if (char.IsWhiteSpace(normalized[i]))
            {
                throw new ArgumentException("Symbol must not contain internal whitespace.", paramName);
            }
        }

        return normalized;
    }

    private static List<string> NormalizeDistinctSymbols(ImmutableArray<string> rawSymbols)
    {
        if (rawSymbols.IsDefaultOrEmpty)
        {
            return new List<string>();
        }

        var unique = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < rawSymbols.Length; i++)
        {
            string normalized = ValidateSingleSymbol(rawSymbols[i], nameof(rawSymbols));
            unique.Add(normalized);
        }

        var sorted = new List<string>(unique);
        sorted.Sort(StringComparer.Ordinal);
        return sorted;
    }

    private static FrozenByScreenCollector FreezeByFamily(
        List<string> symbols,
        Dictionary<string, TickerMetadata?> metadata,
        bool requireSameSector,
        CancellationToken cancellationToken)
    {
        var family = ImmutableArray.CreateBuilder<PairCanonicalKey>();
        var excluded = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < symbols.Count; i++)
        {
            for (int j = i + 1; j < symbols.Count; j++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? reason = GetScreenMetadataExclusion(metadata[symbols[i]], metadata[symbols[j]], requireSameSector);
                if (reason is not null)
                {
                    IncrementReason(excluded, reason);
                }
                else
                {
                    family.Add(PairCanonicalKey.Create(symbols[i], symbols[j]));
                }
            }
        }

        return new(family.ToImmutable(), excluded.ToImmutableDictionary(StringComparer.Ordinal));
    }

    private static string? GetScreenMetadataExclusion(TickerMetadata? metaA, TickerMetadata? metaB, bool requireSameSector) =>
        HasCurrencyMismatch(metaA, metaB) ? CurrencyMismatchReason : requireSameSector ? EvaluateSectorFilter(metaA, metaB) : null;

    private static bool HasCurrencyMismatch(TickerMetadata? metaA, TickerMetadata? metaB)
    {
        if (!metaA.HasValue || !metaB.HasValue)
        {
            return false;
        }

        string? currA = metaA.Value.Currency;
        string? currB = metaB.Value.Currency;
        if (string.IsNullOrWhiteSpace(currA) || string.IsNullOrWhiteSpace(currB))
        {
            return false;
        }

        return !string.Equals(currA.Trim(), currB.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static string? EvaluateSectorFilter(TickerMetadata? metaA, TickerMetadata? metaB)
    {
        if (!metaA.HasValue || !metaB.HasValue
            || string.IsNullOrWhiteSpace(metaA.Value.Sector)
            || string.IsNullOrWhiteSpace(metaB.Value.Sector))
        {
            return SectorMetadataUnavailableReason;
        }

        if (!string.Equals(metaA.Value.Sector.Trim(), metaB.Value.Sector.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return SectorMismatchReason;
        }

        return null;
    }

    private static HonestValue<string?> ResolveCurrencyStatus(
        TickerMetadata? metaY,
        TickerMetadata? metaX,
        List<string> warnings)
    {
        string? currY = metaY.HasValue && !string.IsNullOrWhiteSpace(metaY.Value.Currency)
            ? metaY.Value.Currency.Trim().ToUpperInvariant()
            : null;
        string? currX = metaX.HasValue && !string.IsNullOrWhiteSpace(metaX.Value.Currency)
            ? metaX.Value.Currency.Trim().ToUpperInvariant()
            : null;

        if (currY is not null && currX is not null)
        {
            if (!string.Equals(currY, currX, StringComparison.OrdinalIgnoreCase))
            {
                AddUniqueWarning(warnings, CurrencyMismatchReason);
                return HonestValue<string?>.Unassessed(CurrencyMismatchReason);
            }

            return HonestValue<string?>.Calculated(currY);
        }

        if (currY is not null)
        {
            AddUniqueWarning(warnings, SingleLegCurrencyUnverifiedWarning);
            return HonestValue<string?>.Calculated(currY, "SINGLE_LEG_CURRENCY_METADATA");
        }

        if (currX is not null)
        {
            AddUniqueWarning(warnings, SingleLegCurrencyUnverifiedWarning);
            return HonestValue<string?>.Calculated(currX, "SINGLE_LEG_CURRENCY_METADATA");
        }

        return HonestValue<string?>.Unacquired("CURRENCY_METADATA_UNAVAILABLE");
    }

    private static bool HasCorporateActionMetadata(ReadOnlySpan<PairRawBar> rawBars)
    {
        for (int i = 0; i < rawBars.Length; i++)
        {
            if (rawBars[i].SplitFactor is not null || rawBars[i].RawDividend is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static DateOnly? ResolveLatestRawDate(ReadOnlySpan<PairRawBar> rawY, ReadOnlySpan<PairRawBar> rawX)
    {
        DateOnly? latest = null;
        if (!rawY.IsEmpty)
        {
            latest = rawY[^1].TradingDate;
        }

        if (!rawX.IsEmpty)
        {
            DateOnly lastX = rawX[^1].TradingDate;
            if (!latest.HasValue || lastX > latest.Value)
            {
                latest = lastX;
            }
        }

        return latest;
    }

    private static bool TryAlignPairSeriesSafe(
        string symbolY,
        PairBasisRead rawY,
        string symbolX,
        PairBasisRead rawX,
        bool strictPriceBasis,
        out AlignedPairData? aligned,
        out string? failureReason)
    {
        if (strictPriceBasis && (!rawY.AttestedMultiplier.HasValue || !rawX.AttestedMultiplier.HasValue))
        {
            aligned = null;
            failureReason = StrictPriceBasisUnavailableReason;
            return false;
        }

        try
        {
            aligned = PairPriceReconstructor.AlignPairSeries(
                symbolY, rawY.Bars.AsSpan(), symbolX, rawX.Bars.AsSpan(), strictPriceBasis,
                strictPriceBasis ? rawY.AttestedMultiplier!.Value : rawY.NonStrictPostDateSplitMultiplier ?? 1m,
                strictPriceBasis ? rawX.AttestedMultiplier!.Value : rawX.NonStrictPostDateSplitMultiplier ?? 1m);
            failureReason = null;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            aligned = null;
            failureReason = NonPositivePriceReason;
            return false;
        }
        catch (InvalidOperationException)
        {
            aligned = null;
            failureReason = strictPriceBasis ? StrictPriceBasisUnavailableReason : PriceReconstructionFailedReason;
            return false;
        }
    }

    private static bool TryReconstructDualPricesSafe(
        PairBasisRead rawBars,
        bool strictPriceBasis,
        out ImmutableArray<DualPriceBar> dualBars,
        out string? failureReason)
    {
        if (strictPriceBasis && !rawBars.AttestedMultiplier.HasValue)
        {
            dualBars = ImmutableArray<DualPriceBar>.Empty;
            failureReason = StrictPriceBasisUnavailableReason;
            return false;
        }

        try
        {
            dualBars = PairPriceReconstructor.ReconstructDualPrices(
                rawBars.Bars.AsSpan(),
                strictPriceBasis,
                strictPriceBasis ? rawBars.AttestedMultiplier!.Value : rawBars.NonStrictPostDateSplitMultiplier ?? 1m);
            failureReason = null;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            dualBars = ImmutableArray<DualPriceBar>.Empty;
            failureReason = NonPositivePriceReason;
            return false;
        }
        catch (InvalidOperationException)
        {
            dualBars = ImmutableArray<DualPriceBar>.Empty;
            failureReason = strictPriceBasis ? StrictPriceBasisUnavailableReason : PriceReconstructionFailedReason;
            return false;
        }
    }

    private static AlignedPairData CreateEmptyAlignedPairData(
        PairCanonicalKey pair,
        string symbolY,
        string symbolX)
    {
        return new AlignedPairData(
            Pair: pair,
            SymbolY: symbolY,
            SymbolX: symbolX,
            StatisticalBarsY: ImmutableArray<DualPriceBar>.Empty,
            StatisticalBarsX: ImmutableArray<DualPriceBar>.Empty,
            BacktestBarsY: ImmutableArray<DualPriceBar>.Empty,
            BacktestBarsX: ImmutableArray<DualPriceBar>.Empty,
            InnerJoinCount: 0,
            UnionCount: 0,
            MissingRatio: 1.0,
            MaxConsecutiveMissingDays: 0);
    }

    private static (double MissingRatio, int MaxConsecutiveMissingDays) ComputeWindowMissingness(
        ReadOnlySpan<DualPriceBar> backtestY,
        ReadOnlySpan<DualPriceBar> backtestX,
        DateOnly windowStart,
        DateOnly windowEnd)
    {
        int unionCount = 0;
        int missingDays = 0;
        int currentStreak = 0;
        int maxStreak = 0;

        int len = Math.Min(backtestY.Length, backtestX.Length);
        for (int i = 0; i < len; i++)
        {
            DateOnly date = backtestY[i].TradingDate;
            if (date < windowStart || date > windowEnd)
            {
                continue;
            }

            unionCount++;
            bool bothObserved = backtestY[i].IsObserved && backtestX[i].IsObserved;
            if (!bothObserved)
            {
                missingDays++;
                currentStreak++;
                if (currentStreak > maxStreak)
                {
                    maxStreak = currentStreak;
                }
            }
            else
            {
                currentStreak = 0;
            }
        }

        double ratio = unionCount > 0 ? (double)missingDays / unionCount : 1.0;
        return (ratio, maxStreak);
    }

    private static bool TryBuildLogPrices(
        ReadOnlySpan<DualPriceBar> barsY,
        ReadOnlySpan<DualPriceBar> barsX,
        out double[] logY,
        out double[] logX)
    {
        int n = Math.Min(barsY.Length, barsX.Length);
        logY = new double[n];
        logX = new double[n];

        for (int i = 0; i < n; i++)
        {
            double py = barsY[i].ForwardAdjustedClose;
            double px = barsX[i].ForwardAdjustedClose;
            if (!double.IsFinite(py) || py <= 0.0 || !double.IsFinite(px) || px <= 0.0)
            {
                return false;
            }

            logY[i] = Math.Log(py);
            logX[i] = Math.Log(px);
        }

        return true;
    }

    private static bool TryComputeOlsResiduals(
        ReadOnlySpan<double> logY,
        ReadOnlySpan<double> logX,
        EngleGrangerDirectionResult yOnX,
        out double[] residuals)
    {
        if (!yOnX.Intercept.HasValue || !yOnX.Intercept.Value.HasValue
            || !yOnX.HedgeRatio.HasValue || !yOnX.HedgeRatio.Value.HasValue
            || logY.Length != logX.Length
            || logY.Length == 0)
        {
            residuals = Array.Empty<double>();
            return false;
        }

        double intercept = yOnX.Intercept.Value.Value;
        double hedgeRatio = yOnX.HedgeRatio.Value.Value;
        residuals = new double[logY.Length];
        for (int i = 0; i < logY.Length; i++)
        {
            double r = logY[i] - (intercept + (hedgeRatio * logX[i]));
            if (!double.IsFinite(r))
            {
                residuals = Array.Empty<double>();
                return false;
            }

            residuals[i] = r;
        }

        return true;
    }

    private static double EstimateHedgeRatioForRisk(AlignedPairData aligned, int lookbackDays)
    {
        if (aligned.InnerJoinCount < PairTradingDefaults.MinEngleGrangerSampleSize)
        {
            return double.NaN;
        }

        int cappedLookback = Math.Min(lookbackDays, PairTradingDefaults.MaxEngleGrangerSampleSize);
        int takeCount = Math.Min(aligned.InnerJoinCount, Math.Max(PairTradingDefaults.MinEngleGrangerSampleSize, cappedLookback));
        int startIndex = aligned.InnerJoinCount - takeCount;
        ReadOnlySpan<DualPriceBar> statY = aligned.StatisticalBarsY.AsSpan(startIndex, takeCount);
        ReadOnlySpan<DualPriceBar> statX = aligned.StatisticalBarsX.AsSpan(startIndex, takeCount);

        if (!TryBuildLogPrices(statY, statX, out double[] logY, out double[] logX))
        {
            return double.NaN;
        }

        EngleGrangerResult eg = EngleGrangerKernel.RunBidirectional(logY, logX);
        if (eg.YOnX.HedgeRatio.HasValue && eg.YOnX.HedgeRatio.Value.HasValue)
        {
            return eg.YOnX.HedgeRatio.Value.Value;
        }

        TlsRegressionResult tls = TlsRegressionKernel.Fit(logY, logX);
        if (tls.HedgeRatio.HasValue && tls.HedgeRatio.Value.HasValue)
        {
            return tls.HedgeRatio.Value.Value;
        }

        return double.NaN;
    }

    private static PairBacktestResponse BuildUnassessedBacktestResponse(
        PairCanonicalKey pair,
        string symbolY,
        string symbolX,
        PairBacktestRequest request,
        DateOnly fallbackDate,
        string reason,
        ImmutableArray<string> warnings)
    {
        DateOnly startDate = request.StartDate ?? fallbackDate;
        DateOnly endDate = request.EndDate ?? fallbackDate;
        return new PairBacktestResponse(
            Pair: pair,
            SymbolY: symbolY,
            SymbolX: symbolX,
            FormationStartDate: startDate,
            FormationEndDate: endDate,
            TradingStartDate: startDate,
            TradingEndDate: endDate,
            AllocatedGrossCapital: request.AllocatedGrossCapital,
            CapitalBaseMode: request.CapitalBaseMode,
            TotalTrades: 0,
            WinRate: HonestValue<double?>.Unassessed(reason),
            GrossTotalPnl: HonestValue<decimal?>.Unassessed(reason),
            NetTotalPnl: HonestValue<decimal?>.Unassessed(reason),
            GrossReturnRatio: HonestValue<double?>.Unassessed(reason),
            NetReturnRatio: HonestValue<double?>.Unassessed(reason),
            GrossSharpeRatio: HonestValue<double?>.Unassessed(reason),
            NetSharpeRatio: HonestValue<double?>.Unassessed(reason),
            GrossSortinoRatio: HonestValue<double?>.Unassessed(reason),
            NetSortinoRatio: HonestValue<double?>.Unassessed(reason),
            MaxDrawdownRatio: HonestValue<double?>.Unassessed(reason),
            ProfitFactor: HonestValue<double?>.Unassessed(reason),
            AnnualizedTurnover: HonestValue<double?>.Unassessed(reason),
            DelayedCloseNetReturnRatio: HonestValue<double?>.Unassessed(reason),
            Trades: ImmutableArray<PairTradeRecord>.Empty,
            CostSensitivityGrid: ImmutableArray<PairCostSensitivityCell>.Empty,
            Warnings: warnings);
    }

    private static PairSpreadAnalysisResponse BuildUnassessedSpreadResponse(
        PairCanonicalKey pair,
        string symbolY,
        string symbolX,
        DateOnly asOfDate,
        HonestValue<string?> currency,
        HonestValue<string?> signalPriceBasis,
        HonestValue<string?> accountingPriceBasis,
        PairSpreadAnalysisRequest request,
        int lotSizeY,
        int lotSizeX,
        string reason,
        bool hasDataFault,
        List<string> warnings)
    {
        HonestValue<double?> unassessedDouble = HonestValue<double?>.Unassessed(reason);
        var precheckY = new UnitRootPrecheckResult(
            symbolY, false, unassessedDouble, unassessedDouble, unassessedDouble, unassessedDouble, 0, 0, 0);
        var precheckX = new UnitRootPrecheckResult(
            symbolX, false, unassessedDouble, unassessedDouble, unassessedDouble, unassessedDouble, 0, 0, 0);
        var yOnX = new EngleGrangerDirectionResult(
            EngleGrangerDirection.YOnX, unassessedDouble, unassessedDouble, unassessedDouble, unassessedDouble, unassessedDouble, 0, 0);
        var xOnY = new EngleGrangerDirectionResult(
            EngleGrangerDirection.XOnY, unassessedDouble, unassessedDouble, unassessedDouble, unassessedDouble, unassessedDouble, 0, 0);
        var engleGranger = new EngleGrangerResult(
            EngleGrangerDirection.YOnX, yOnX, xOnY, unassessedDouble, false);
        KpssResult kpss = CreateUnassessedKpss(reason);
        var tls = new TlsRegressionResult(unassessedDouble, unassessedDouble, unassessedDouble, 0);
        var johansen = new JohansenResult(
            PairTradingDefaults.DefaultJohansenArDiffLags,
            PairTradingDefaults.JohansenDeterministicOrder,
            0,
            unassessedDouble,
            unassessedDouble,
            unassessedDouble,
            unassessedDouble,
            unassessedDouble,
            unassessedDouble,
            JohansenKernel.Rank1TraceCritical95,
            JohansenKernel.Rank1MaxEigenCritical95,
            unassessedDouble,
            0);
        OuHalfLifeResult ouHalfLife = CreateUnassessedOuHalfLife(0, reason);
        LaggedZScoreSnapshot latestZScore = CreateUnassessedZScore(asOfDate, request.ZScoreWindow, reason);
        OlsCusumResult cusum = CreateUnassessedCusum(0, reason);
        LotSizingResult sizing = LotSizingKernel.Compute(
            0m,
            0m,
            double.NaN,
            request.AllocatedGrossCapital,
            lotSizeY,
            lotSizeX);

        PairFsmTransition fsm = PairStateMachine.Evaluate(new PairFsmEvaluationInput(
            TradingDate: asOfDate,
            IsStrategyEnabled: true,
            HasSufficientData: false,
            HasDataFault: hasDataFault,
            IsRegimeBroken: false,
            BothLegsTradableNextOpen: false,
            PassedLotSizing: false,
            ZScore: unassessedDouble,
            EntryZ: request.EntryZ,
            ExitZ: request.ExitZ,
            StopZ: request.StopZ,
            BiasZ: request.BiasZ,
            MaxHoldingTradingDays: PairTradingDefaults.DefaultMaxHoldingTradingDays,
            CooldownTradingDays: PairTradingDefaults.DefaultCooldownTradingDays,
            CurrentState: PairRuntimeOrthogonalState.Initial));

        return new PairSpreadAnalysisResponse(
            Pair: pair,
            SymbolY: symbolY,
            SymbolX: symbolX,
            AsOfDate: asOfDate,
            Currency: currency,
            SignalPriceBasis: signalPriceBasis,
            AccountingPriceBasis: accountingPriceBasis,
            GateClassification: CointegrationGateClassification.InsufficientData,
            PrecheckY: precheckY,
            PrecheckX: precheckX,
            EngleGranger: engleGranger,
            Kpss: kpss,
            Tls: tls,
            Johansen: johansen,
            OuHalfLife: ouHalfLife,
            LatestZScore: latestZScore,
            Cusum: cusum,
            PositionSizing: sizing,
            FsmTransition: fsm,
            Warnings: warnings.ToImmutableArray());
    }

    private static KpssResult CreateUnassessedKpss(string reason)
    {
        HonestValue<double?> u = HonestValue<double?>.Unassessed(reason);
        return new KpssResult(u, u, false, 0, false);
    }

    private static OuHalfLifeResult CreateUnassessedOuHalfLife(int sampleSize, string reason)
    {
        HonestValue<double?> u = HonestValue<double?>.Unassessed(reason);
        return new OuHalfLifeResult(u, u, false, sampleSize);
    }

    private static LaggedZScoreSnapshot CreateUnassessedZScore(DateOnly date, int window, string reason)
    {
        HonestValue<double?> u = HonestValue<double?>.Unassessed(reason);
        return new LaggedZScoreSnapshot(date, window, u, u, u, u);
    }

    private static OlsCusumResult CreateUnassessedCusum(int sampleSize, string reason)
    {
        HonestValue<double?> u = HonestValue<double?>.Unassessed(reason);
        return new OlsCusumResult(u, u, u, false, sampleSize);
    }

    private static void AddUniqueWarning(List<string> warnings, string warning)
    {
        if (!warnings.Contains(warning, StringComparer.Ordinal))
        {
            warnings.Add(warning);
        }
    }

    private static ImmutableArray<string> MergeWarningsUnique(
        ImmutableArray<string> existing,
        IReadOnlyList<string> additions)
    {
        var merged = new List<string>(existing.IsDefault ? 0 : existing.Length + additions.Count);
        if (!existing.IsDefault)
        {
            for (int i = 0; i < existing.Length; i++)
            {
                AddUniqueWarning(merged, existing[i]);
            }
        }

        for (int i = 0; i < additions.Count; i++)
        {
            AddUniqueWarning(merged, additions[i]);
        }

        return merged.ToImmutableArray();
    }

    private static void IncrementReason(Dictionary<string, int> counts, string reason)
    {
        counts[reason] = counts.TryGetValue(reason, out int existing) ? existing + 1 : 1;
    }

    private static int CompareCandidatesDeterministically(PairScreenCandidate left, PairScreenCandidate right)
    {
        double leftQ = left.AdjustedQValue.HasValue && left.AdjustedQValue.Value.HasValue
            ? left.AdjustedQValue.Value.Value
            : double.PositiveInfinity;
        double rightQ = right.AdjustedQValue.HasValue && right.AdjustedQValue.Value.HasValue
            ? right.AdjustedQValue.Value.Value
            : double.PositiveInfinity;

        int cmpQ = leftQ.CompareTo(rightQ);
        if (cmpQ != 0)
        {
            return cmpQ;
        }

        double leftP = left.RawPValue.HasValue && left.RawPValue.Value.HasValue
            ? left.RawPValue.Value.Value
            : double.PositiveInfinity;
        double rightP = right.RawPValue.HasValue && right.RawPValue.Value.HasValue
            ? right.RawPValue.Value.Value
            : double.PositiveInfinity;

        int cmpP = leftP.CompareTo(rightP);
        if (cmpP != 0)
        {
            return cmpP;
        }

        return StringComparer.Ordinal.Compare(left.Pair.PairId, right.Pair.PairId);
    }

    private readonly record struct ScreenedPairIntermediate(
        PairCanonicalKey Pair,
        CointegrationGateClassification Gate,
        double RawPValue,
        HonestValue<double?> HedgeRatioOls,
        HonestValue<double?> HedgeRatioTls,
        HonestValue<double?> OuHalfLifeDays,
        HonestValue<double?> LatestZScore,
        HonestValue<string?> PriceBasisStatus);
}
