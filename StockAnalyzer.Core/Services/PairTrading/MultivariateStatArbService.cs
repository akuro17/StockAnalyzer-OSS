#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Read-only application service implementing Phase 2B multivariate statistical arbitrage
/// (multivariate Johansen, PCA eigenportfolios, ETF factor residual regression) and
/// post-hoc multi-pair portfolio netting diagnostics with common-calendar alignment,
/// single-currency enforcement, and per-request unique-symbol read caching.
/// </summary>
public sealed class MultivariateStatArbService
{
    public const int MaxPortfolioNettingPairs = PairTradingDefaults.DefaultMaxPortfolioNettingPairs;
    public const int MinJohansenAssets = MultivariateJohansenKernel.MinAssets;
    public const int DefaultMaxJohansenAssets = MultivariateJohansenKernel.DefaultMaxAssets;
    public const int MinPcaAssets = PcaAndFactorResidualKernel.MinPcaAssets;
    public const int DefaultMaxPcaAssets = PcaAndFactorResidualKernel.DefaultMaxPcaAssets;
    public const int MaxSupportedPcaAssets = PcaAndFactorResidualKernel.MaxSupportedPcaAssets;
    public const int MinFactorCount = PcaAndFactorResidualKernel.MinFactorCount;
    public const int MaxFactorCount = PcaAndFactorResidualKernel.MaxFactorCount;
    public const string PostHocNettingEstimateWarning = "PORTFOLIO_NETTING_POST_HOC_ESTIMATE_ONLY";
    public const string NettingPairInsufficientHistoryWarning = "NETTING_PAIR_INSUFFICIENT_HISTORY";
    public const string NettingPairAlignmentFailedWarning = "NETTING_PAIR_ALIGNMENT_FAILED";

    private const decimal DefaultBorrowDayCountDenominator = PairTradingDefaults.UsEquitiesTradingDaysPerYear;

    private readonly PairMarketDataLoader _dataLoader;
    private readonly ILogger<MultivariateStatArbService> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="MultivariateStatArbService"/>.
    /// </summary>
    public MultivariateStatArbService(
        PairMarketDataLoader dataLoader,
        ILogger<MultivariateStatArbService>? logger = null)
    {
        _dataLoader = dataLoader ?? throw new ArgumentNullException(nameof(dataLoader));
        _logger = logger ?? NullLogger<MultivariateStatArbService>.Instance;
    }

    /// <summary>
    /// Executes the requested Phase 2B multivariate statistical arbitrage or post-hoc portfolio netting analysis.
    /// </summary>
    public async Task<MultivariateStatArbResponse> RunMultivariateStatArbAsync(
        MultivariateStatArbRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!Enum.IsDefined(request.Mode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.Mode,
                "Unsupported multivariate statistical arbitrage mode.");
        }

        if (request.StartDate.HasValue && request.EndDate.HasValue && request.StartDate.Value > request.EndDate.Value)
        {
            throw new ArgumentException("StartDate must be less than or equal to EndDate.", nameof(request));
        }

        if (request.LookbackDays < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.LookbackDays,
                "LookbackDays must be at least 1.");
        }

        if (!double.IsFinite(request.MarginRateRatio) || request.MarginRateRatio <= 0.0 || request.MarginRateRatio > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.MarginRateRatio,
                "MarginRateRatio must be finite and in (0, 1].");
        }

        _logger.LogTrace("Starting RunMultivariateStatArbAsync in mode {Mode}.", request.Mode);

        return request.Mode switch
        {
            MultivariateStatArbMode.Johansen => await RunJohansenAsync(request, cancellationToken).ConfigureAwait(false),
            MultivariateStatArbMode.PcaEigenportfolio => await RunPcaAsync(request, cancellationToken).ConfigureAwait(false),
            MultivariateStatArbMode.FactorResidualRegression => await RunFactorResidualAsync(request, cancellationToken).ConfigureAwait(false),
            MultivariateStatArbMode.PortfolioNetting => await RunPortfolioNettingAsync(request, cancellationToken).ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Mode, "Unsupported mode."),
        };
    }

    private async Task<MultivariateStatArbResponse> RunJohansenAsync(
        MultivariateStatArbRequest request,
        CancellationToken cancellationToken)
    {
        List<string> symbols = NormalizeDistinctSymbolsPreserveOrder(request.Symbols, nameof(request.Symbols));
        int maxAssets = ResolveJohansenMaxAssets(request.MaxJohansenAssetsOverride);
        if (symbols.Count < MultivariateJohansenKernel.MinAssets || symbols.Count > maxAssets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                symbols.Count,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Johansen mode requires between {0} and {1} distinct symbols.",
                    MultivariateJohansenKernel.MinAssets,
                    maxAssets));
        }

        if (request.JohansenDetOrder < -1 || request.JohansenDetOrder > 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.JohansenDetOrder,
                "JohansenDetOrder must be -1, 0, or 1.");
        }

        PairTradingDefaults.ValidateJohansenArDiffLags(request.JohansenArDiffLags);

        PairMarketDataLoader.PairRequestDataScope scope = _dataLoader.CreateRequestScope();
        var warnings = new List<string>();
        string? currency = await ValidateSingleCurrencyAsync(scope, symbols, warnings, cancellationToken).ConfigureAwait(false);

        (Dictionary<string, ImmutableArray<PairRawBar>> rawBySymbol, Dictionary<string, decimal> postDateSplitMultipliers) =
            await LoadUniqueSymbolsAsync(
                scope,
                symbols,
                request.StartDate,
                request.EndDate,
                request.StrictPriceBasis,
                cancellationToken).ConfigureAwait(false);

        AlignedPanelData panel = BuildCommonCalendarPanel(
            symbols,
            rawBySymbol,
            postDateSplitMultipliers,
            request.StrictPriceBasis,
            request.StartDate,
            request.LookbackDays,
            warnings,
            cancellationToken);

        DateOnly? asOfDate = panel.CommonDates.Length > 0
            ? panel.CommonDates[^1]
            : ResolveLatestDateAcrossSymbols(symbols, rawBySymbol);

        MultivariateJohansenResult johansenResult = ExecuteJohansenCore(
            symbols,
            panel,
            request.JohansenDetOrder,
            request.JohansenArDiffLags);

        ImmutableArray<string> mergedWarnings = PairMarketDataLoader.MergeWarningsUnique(johansenResult.Warnings, warnings);
        return new MultivariateStatArbResponse(
            Mode: MultivariateStatArbMode.Johansen,
            AsOfDate: asOfDate,
            Currency: currency,
            CommonObservationCount: panel.ObservationCount,
            Johansen: johansenResult,
            Pca: null,
            FactorResidual: null,
            PortfolioNetting: null,
            Warnings: mergedWarnings);
    }

    private async Task<MultivariateStatArbResponse> RunPcaAsync(
        MultivariateStatArbRequest request,
        CancellationToken cancellationToken)
    {
        List<string> symbols = NormalizeDistinctSymbolsPreserveOrder(request.Symbols, nameof(request.Symbols));
        int maxAssets = ResolvePcaMaxAssets(request.MaxPcaAssetsOverride);
        if (symbols.Count < PcaAndFactorResidualKernel.MinPcaAssets || symbols.Count > maxAssets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                symbols.Count,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "PCA eigenportfolio mode requires between {0} and {1} distinct symbols.",
                    PcaAndFactorResidualKernel.MinPcaAssets,
                    maxAssets));
        }

        if (!Enum.IsDefined(request.PcaMode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.PcaMode,
                "Unsupported PCA matrix mode.");
        }

        if (request.PcaTopComponents.HasValue
            && (request.PcaTopComponents.Value < 1 || request.PcaTopComponents.Value > symbols.Count))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.PcaTopComponents.Value,
                "PcaTopComponents must be between 1 and the number of symbols.");
        }

        PairMarketDataLoader.PairRequestDataScope scope = _dataLoader.CreateRequestScope();
        var warnings = new List<string>();
        string? currency = await ValidateSingleCurrencyAsync(scope, symbols, warnings, cancellationToken).ConfigureAwait(false);

        (Dictionary<string, ImmutableArray<PairRawBar>> rawBySymbol, Dictionary<string, decimal> postDateSplitMultipliers) =
            await LoadUniqueSymbolsAsync(
                scope,
                symbols,
                request.StartDate,
                request.EndDate,
                request.StrictPriceBasis,
                cancellationToken).ConfigureAwait(false);

        int effectivePriceLookback = request.LookbackDays < int.MaxValue ? request.LookbackDays + 1 : request.LookbackDays;
        AlignedPanelData panel = BuildCommonCalendarPanel(
            symbols,
            rawBySymbol,
            postDateSplitMultipliers,
            request.StrictPriceBasis,
            request.StartDate,
            effectivePriceLookback,
            warnings,
            cancellationToken);

        DateOnly? asOfDate = panel.CommonDates.Length > 0
            ? panel.CommonDates[^1]
            : ResolveLatestDateAcrossSymbols(symbols, rawBySymbol);

        PcaEigenportfolioResult pcaResult = ExecutePcaCore(
            symbols,
            panel,
            request.PcaMode,
            request.PcaTopComponents,
            maxAssets);

        ImmutableArray<string> mergedWarnings = PairMarketDataLoader.MergeWarningsUnique(pcaResult.Warnings, warnings);
        return new MultivariateStatArbResponse(
            Mode: MultivariateStatArbMode.PcaEigenportfolio,
            AsOfDate: asOfDate,
            Currency: currency,
            CommonObservationCount: panel.ObservationCount,
            Johansen: null,
            Pca: pcaResult,
            FactorResidual: null,
            PortfolioNetting: null,
            Warnings: mergedWarnings);
    }

    private async Task<MultivariateStatArbResponse> RunFactorResidualAsync(
        MultivariateStatArbRequest request,
        CancellationToken cancellationToken)
    {
        List<string> symbols = NormalizeDistinctSymbolsPreserveOrder(request.Symbols, nameof(request.Symbols));
        List<string> factorSymbols = NormalizeDistinctSymbolsPreserveOrder(request.FactorSymbols, nameof(request.FactorSymbols));

        if (symbols.Count < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                symbols.Count,
                "Factor residual regression mode requires at least 1 target symbol.");
        }

        if (factorSymbols.Count < PcaAndFactorResidualKernel.MinFactorCount
            || factorSymbols.Count > PcaAndFactorResidualKernel.MaxFactorCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                factorSymbols.Count,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Factor residual regression mode requires between {0} and {1} factor symbols.",
                    PcaAndFactorResidualKernel.MinFactorCount,
                    PcaAndFactorResidualKernel.MaxFactorCount));
        }

        var allUniqueSymbols = new List<string>(symbols.Count + factorSymbols.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < symbols.Count; i++)
        {
            if (seen.Add(symbols[i]))
            {
                allUniqueSymbols.Add(symbols[i]);
            }
        }

        for (int i = 0; i < factorSymbols.Count; i++)
        {
            if (seen.Add(factorSymbols[i]))
            {
                allUniqueSymbols.Add(factorSymbols[i]);
            }
        }

        PairMarketDataLoader.PairRequestDataScope scope = _dataLoader.CreateRequestScope();
        var warnings = new List<string>();
        string? currency = await ValidateSingleCurrencyAsync(scope, allUniqueSymbols, warnings, cancellationToken).ConfigureAwait(false);

        (Dictionary<string, ImmutableArray<PairRawBar>> rawBySymbol, Dictionary<string, decimal> postDateSplitMultipliers) =
            await LoadUniqueSymbolsAsync(
                scope,
                allUniqueSymbols,
                request.StartDate,
                request.EndDate,
                request.StrictPriceBasis,
                cancellationToken).ConfigureAwait(false);

        int effectivePriceLookback = request.LookbackDays < int.MaxValue ? request.LookbackDays + 1 : request.LookbackDays;
        AlignedPanelData panel = BuildCommonCalendarPanel(
            allUniqueSymbols,
            rawBySymbol,
            postDateSplitMultipliers,
            request.StrictPriceBasis,
            request.StartDate,
            effectivePriceLookback,
            warnings,
            cancellationToken);

        DateOnly? asOfDate = panel.CommonDates.Length > 0
            ? panel.CommonDates[^1]
            : ResolveLatestDateAcrossSymbols(allUniqueSymbols, rawBySymbol);

        FactorResidualRegressionResult factorResult = ExecuteFactorResidualCore(
            symbols,
            factorSymbols,
            allUniqueSymbols,
            panel);

        ImmutableArray<string> mergedWarnings = PairMarketDataLoader.MergeWarningsUnique(factorResult.Warnings, warnings);
        return new MultivariateStatArbResponse(
            Mode: MultivariateStatArbMode.FactorResidualRegression,
            AsOfDate: asOfDate,
            Currency: currency,
            CommonObservationCount: panel.ObservationCount,
            Johansen: null,
            Pca: null,
            FactorResidual: factorResult,
            PortfolioNetting: null,
            Warnings: mergedWarnings);
    }

    private async Task<MultivariateStatArbResponse> RunPortfolioNettingAsync(
        MultivariateStatArbRequest request,
        CancellationToken cancellationToken)
    {
        if (request.NettingPairs.IsDefaultOrEmpty || request.NettingPairs.Length < 1)
        {
            throw new ArgumentException("PortfolioNetting mode requires at least 1 pair specification.", nameof(request));
        }

        if (request.NettingPairs.Length > MaxPortfolioNettingPairs)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.NettingPairs.Length,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "PortfolioNetting mode supports at most {0} pairs.",
                    MaxPortfolioNettingPairs));
        }

        if (request.LookbackDays < PairTradingDefaults.MinEngleGrangerSampleSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.LookbackDays,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "PortfolioNetting LookbackDays must be at least {0}.",
                    PairTradingDefaults.MinEngleGrangerSampleSize));
        }

        double oneWayCostBps = request.OneWayCostBps ?? PairTradingDefaults.DefaultOneWayCostBps;
        double annualBorrowRatePercent = request.AnnualBorrowRatePercent ?? PairTradingDefaults.DefaultAnnualBorrowRatePercent;
        PairTradingDefaults.ValidateCostParameters(oneWayCostBps, annualBorrowRatePercent);
        PairTradingDefaults.ValidateZThresholds(request.EntryZ, request.ExitZ, request.StopZ, request.BiasZ);
        PairTradingDefaults.ValidateZScoreWindow(request.ZScoreWindow);
        PairTradingDefaults.ValidateCooldownDays(request.CooldownTradingDays);

        var normalizedPairs = new List<NettingPairLegSpec>(request.NettingPairs.Length);
        var seenPairIds = new HashSet<string>(StringComparer.Ordinal);
        var uniqueSymbols = new List<string>(request.NettingPairs.Length * 2);
        var seenSymbols = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < request.NettingPairs.Length; i++)
        {
            NettingPairLegSpec spec = request.NettingPairs[i]
                ?? throw new ArgumentException("Netting pair specification must not be null.", nameof(request));

            string symY = PairMarketDataLoader.ValidateSingleSymbol(spec.SymbolY, nameof(request.NettingPairs));
            string symX = PairMarketDataLoader.ValidateSingleSymbol(spec.SymbolX, nameof(request.NettingPairs));
            if (StringComparer.Ordinal.Equals(symY, symX))
            {
                throw new ArgumentException("Netting pair legs must be distinct symbols.", nameof(request));
            }

            PairCanonicalKey canonicalPair = PairCanonicalKey.Create(symY, symX);
            if (!seenPairIds.Add(canonicalPair.PairId))
            {
                throw new ArgumentException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Duplicate or reversed netting pair detected for '{0}'.",
                        canonicalPair.PairId),
                    nameof(request));
            }

            if (spec.AllocatedGrossCapital <= 0m)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request),
                    spec.AllocatedGrossCapital,
                    "AllocatedGrossCapital for each netting pair must be strictly positive.");
            }

            normalizedPairs.Add(new NettingPairLegSpec(symY, symX, spec.AllocatedGrossCapital));
            if (seenSymbols.Add(symY))
            {
                uniqueSymbols.Add(symY);
            }

            if (seenSymbols.Add(symX))
            {
                uniqueSymbols.Add(symX);
            }
        }

        PairMarketDataLoader.PairRequestDataScope scope = _dataLoader.CreateRequestScope();
        var warnings = new List<string>();
        PairMarketDataLoader.AddUniqueWarning(warnings, PostHocNettingEstimateWarning);

        string? currency = await ValidateSingleCurrencyAsync(scope, uniqueSymbols, warnings, cancellationToken).ConfigureAwait(false);

        (Dictionary<string, ImmutableArray<PairRawBar>> rawBySymbol, Dictionary<string, decimal> postDateSplitMultipliers) =
            await LoadUniqueSymbolsAsync(
                scope,
                uniqueSymbols,
                request.StartDate,
                request.EndDate,
                request.StrictPriceBasis,
                cancellationToken).ConfigureAwait(false);

        PortfolioNettingResult nettingResult = ExecutePortfolioNettingCore(
            request,
            normalizedPairs,
            uniqueSymbols,
            rawBySymbol,
            postDateSplitMultipliers,
            oneWayCostBps,
            annualBorrowRatePercent,
            warnings,
            cancellationToken);

        DateOnly? asOfDate = ResolveLatestDateAcrossSymbols(uniqueSymbols, rawBySymbol);
        ImmutableArray<string> mergedWarnings = PairMarketDataLoader.MergeWarningsUnique(nettingResult.Warnings, warnings);

        return new MultivariateStatArbResponse(
            Mode: MultivariateStatArbMode.PortfolioNetting,
            AsOfDate: asOfDate,
            Currency: currency,
            CommonObservationCount: nettingResult.UnionTradingDays,
            Johansen: null,
            Pca: null,
            FactorResidual: null,
            PortfolioNetting: nettingResult,
            Warnings: mergedWarnings);
    }

    private static MultivariateJohansenResult ExecuteJohansenCore(
        List<string> symbols,
        AlignedPanelData panel,
        int detOrder,
        int arDiffLags)
    {
        int n = symbols.Count;
        int obs = panel.ObservationCount;
        double[] logPrices = new double[obs * n];
        for (int t = 0; t < obs; t++)
        {
            int rowOffset = t * n;
            for (int c = 0; c < n; c++)
            {
                logPrices[rowOffset + c] = Math.Log(panel.PricesRowMajor[rowOffset + c]);
            }
        }

        return MultivariateJohansenKernel.Run(
            symbols,
            logPrices,
            obs,
            n,
            detOrder,
            arDiffLags);
    }

    private static PcaEigenportfolioResult ExecutePcaCore(
        List<string> symbols,
        AlignedPanelData panel,
        PcaMatrixMode mode,
        int? topComponents,
        int maxAssets)
    {
        int n = symbols.Count;
        int returnCount = Math.Max(0, panel.ObservationCount - 1);
        double[] returns = BuildSimpleReturnsRowMajor(panel.PricesRowMajor, panel.ObservationCount, n);

        return PcaAndFactorResidualKernel.RunPcaEigenportfolios(
            symbols,
            returns,
            returnCount,
            n,
            mode,
            topComponents,
            maxAssets);
    }

    private static FactorResidualRegressionResult ExecuteFactorResidualCore(
        List<string> symbols,
        List<string> factorSymbols,
        List<string> allUniqueSymbols,
        AlignedPanelData panel)
    {
        var indexBySymbol = new Dictionary<string, int>(allUniqueSymbols.Count, StringComparer.Ordinal);
        for (int i = 0; i < allUniqueSymbols.Count; i++)
        {
            indexBySymbol[allUniqueSymbols[i]] = i;
        }

        int totalCols = allUniqueSymbols.Count;
        int obs = panel.ObservationCount;
        int returnCount = Math.Max(0, obs - 1);
        int assetCount = symbols.Count;
        int factorCount = factorSymbols.Count;

        double[] assetReturns = new double[returnCount * assetCount];
        double[] factorReturns = new double[returnCount * factorCount];

        for (int t = 1; t < obs; t++)
        {
            int prevRow = (t - 1) * totalCols;
            int currRow = t * totalCols;
            int assetOutRow = (t - 1) * assetCount;
            int factorOutRow = (t - 1) * factorCount;

            for (int a = 0; a < assetCount; a++)
            {
                int col = indexBySymbol[symbols[a]];
                double prev = panel.PricesRowMajor[prevRow + col];
                double curr = panel.PricesRowMajor[currRow + col];
                assetReturns[assetOutRow + a] = (curr - prev) / prev;
            }

            for (int f = 0; f < factorCount; f++)
            {
                int col = indexBySymbol[factorSymbols[f]];
                double prev = panel.PricesRowMajor[prevRow + col];
                double curr = panel.PricesRowMajor[currRow + col];
                factorReturns[factorOutRow + f] = (curr - prev) / prev;
            }
        }

        return PcaAndFactorResidualKernel.RunFactorResidualRegression(
            symbols,
            assetReturns,
            factorSymbols,
            factorReturns,
            returnCount);
    }

    private static PortfolioNettingResult ExecutePortfolioNettingCore(
        MultivariateStatArbRequest request,
        List<NettingPairLegSpec> pairs,
        List<string> uniqueSymbols,
        Dictionary<string, ImmutableArray<PairRawBar>> rawBySymbol,
        IReadOnlyDictionary<string, decimal> postDateSplitMultipliers,
        double oneWayCostBps,
        double annualBorrowRatePercent,
        List<string> serviceWarnings,
        CancellationToken cancellationToken)
    {
        var nettingWarnings = new List<string> { PostHocNettingEstimateWarning };
        decimal? annualBorrowRatePercentDecimal = IndicatorCalculationHelper.ToDecimalOrNull(annualBorrowRatePercent);
        if (!annualBorrowRatePercentDecimal.HasValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(annualBorrowRatePercent),
                annualBorrowRatePercent,
                "AnnualBorrowRatePercent cannot be represented as a finite decimal.");
        }

        decimal annualBorrowRate = annualBorrowRatePercentDecimal.Value / 100m;
        BorrowDayCountBasis borrowBasis = request.MarketConventions?.BorrowDayCountBasis ?? BorrowDayCountBasis.TradingDays252;
        decimal borrowDayCountDenominator = borrowBasis == BorrowDayCountBasis.CalendarDays365
            ? PairTradingDefaults.CalendarDaysPerYear
            : DefaultBorrowDayCountDenominator;
        bool useCalendarBorrowBasis = borrowBasis == BorrowDayCountBasis.CalendarDays365;

        // 1. Reconstruct per-symbol DualPriceBars and collect the union trading calendar.
        var symbolBars = new Dictionary<string, ImmutableArray<DualPriceBar>>(uniqueSymbols.Count, StringComparer.Ordinal);
        var unionDateSet = new HashSet<DateOnly>();

        for (int i = 0; i < uniqueSymbols.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sym = uniqueSymbols[i];
            ImmutableArray<PairRawBar> raw = rawBySymbol[sym];
            if (raw.IsDefaultOrEmpty)
            {
                symbolBars[sym] = ImmutableArray<DualPriceBar>.Empty;
                continue;
            }

            decimal postDateSplitMultiplier = postDateSplitMultipliers.TryGetValue(sym, out decimal mult) ? mult : 1m;
            if (!PairMarketDataLoader.TryReconstructDualPricesSafe(
                    raw.AsSpan(),
                    request.StrictPriceBasis,
                    out ImmutableArray<DualPriceBar> dual,
                    out _,
                    postDateSplitMultiplier))
            {
                symbolBars[sym] = ImmutableArray<DualPriceBar>.Empty;
                PairMarketDataLoader.AddUniqueWarning(nettingWarnings, NettingPairAlignmentFailedWarning);
                PairMarketDataLoader.AddUniqueWarning(serviceWarnings, NettingPairAlignmentFailedWarning);
                continue;
            }

            symbolBars[sym] = dual;

            for (int b = 0; b < dual.Length; b++)
            {
                if (dual[b].IsObserved && dual[b].RawClose > 0m)
                {
                    unionDateSet.Add(dual[b].TradingDate);
                }
            }
        }

        var unionDates = new List<DateOnly>(unionDateSet);
        unionDates.Sort();
        int unionDays = unionDates.Count;

        if (unionDays == 0)
        {
            var emptyContribs = ImmutableArray.CreateBuilder<NettingPairContribution>(pairs.Count);
            for (int p = 0; p < pairs.Count; p++)
            {
                NettingPairLegSpec spec = pairs[p];
                emptyContribs.Add(new NettingPairContribution(
                    Pair: PairCanonicalKey.Create(spec.SymbolY, spec.SymbolX),
                    SymbolY: spec.SymbolY,
                    SymbolX: spec.SymbolX,
                    TradeCount: 0,
                    AverageGrossNotional: HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.InsufficientSample),
                    StandaloneBorrowCost: HonestValue<decimal?>.Parameterized(0m, PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate)));
            }

            return new PortfolioNettingResult(
                PairCount: pairs.Count,
                UnionTradingDays: 0,
                AverageGrossNotional: HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.InsufficientSample),
                AverageNetNotional: HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.InsufficientSample),
                GrossToNetCompressionRatio: HonestValue<double?>.Unassessed(PairTradingReasonCodes.NoActivePositions),
                Margin30PercentCompressionRatio: HonestValue<double?>.Unassessed(PairTradingReasonCodes.NoActivePositions),
                StandaloneTotalBorrowCost: HonestValue<decimal?>.Parameterized(0m, PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate),
                NettedTotalBorrowCost: HonestValue<decimal?>.Parameterized(0m, PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate),
                EstimatedBorrowCostSavings: HonestValue<decimal?>.Parameterized(0m, PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate),
                PairContributions: emptyContribs.ToImmutable(),
                Warnings: nettingWarnings.ToImmutableArray())
            {
                IsPostHocEstimateOnly = true,
            };
        }

        // 2. Build LOCF close price table [symbolIndex][dayIndex] on the union calendar.
        var symbolIndex = new Dictionary<string, int>(uniqueSymbols.Count, StringComparer.Ordinal);
        decimal[][] locfCloses = new decimal[uniqueSymbols.Count][];
        for (int s = 0; s < uniqueSymbols.Count; s++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sym = uniqueSymbols[s];
            symbolIndex[sym] = s;
            ImmutableArray<DualPriceBar> dual = symbolBars[sym];
            decimal[] closes = new decimal[unionDays];
            int cursor = 0;
            decimal lastClose = 0m;

            for (int d = 0; d < unionDays; d++)
            {
                DateOnly targetDate = unionDates[d];
                while (cursor < dual.Length && dual[cursor].TradingDate < targetDate)
                {
                    if (dual[cursor].IsObserved && dual[cursor].RawClose > 0m)
                    {
                        lastClose = dual[cursor].RawClose;
                    }

                    cursor++;
                }

                if (cursor < dual.Length && dual[cursor].TradingDate == targetDate)
                {
                    if (dual[cursor].IsObserved && dual[cursor].RawClose > 0m)
                    {
                        lastClose = dual[cursor].RawClose;
                    }

                    cursor++;
                }

                closes[d] = lastClose;
            }

            locfCloses[s] = closes;
        }

        // 3. Run standalone causal backtests for each pair and accumulate daily signed leg quantities.
        int[,] netSharesBySymbolDay = new int[uniqueSymbols.Count, unionDays];
        decimal[] dailyGrossNotionalSum = new decimal[unionDays];
        decimal standaloneTotalBorrowCost = 0m;
        int evaluatedPairCount = 0;
        var contributions = ImmutableArray.CreateBuilder<NettingPairContribution>(pairs.Count);

        for (int p = 0; p < pairs.Count; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NettingPairLegSpec spec = pairs[p];
            PairCanonicalKey pairKey = PairCanonicalKey.Create(spec.SymbolY, spec.SymbolX);
            ImmutableArray<PairRawBar> rawY = rawBySymbol[spec.SymbolY];
            ImmutableArray<PairRawBar> rawX = rawBySymbol[spec.SymbolX];

            if (rawY.IsDefaultOrEmpty || rawX.IsDefaultOrEmpty)
            {
                PairMarketDataLoader.AddUniqueWarning(nettingWarnings, NettingPairInsufficientHistoryWarning);
                PairMarketDataLoader.AddUniqueWarning(serviceWarnings, NettingPairInsufficientHistoryWarning);
                contributions.Add(new NettingPairContribution(
                    Pair: pairKey,
                    SymbolY: spec.SymbolY,
                    SymbolX: spec.SymbolX,
                    TradeCount: 0,
                    AverageGrossNotional: HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.InsufficientSample),
                    StandaloneBorrowCost: HonestValue<decimal?>.Parameterized(0m, PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate)));
                continue;
            }

            if (!PairMarketDataLoader.TryAlignPairSeriesSafe(
                    spec.SymbolY,
                    rawY.AsSpan(),
                    spec.SymbolX,
                    rawX.AsSpan(),
                    request.StrictPriceBasis,
                    out AlignedPairData? aligned,
                    out _))
            {
                PairMarketDataLoader.AddUniqueWarning(nettingWarnings, NettingPairAlignmentFailedWarning);
                PairMarketDataLoader.AddUniqueWarning(serviceWarnings, NettingPairAlignmentFailedWarning);
                contributions.Add(new NettingPairContribution(
                    Pair: pairKey,
                    SymbolY: spec.SymbolY,
                    SymbolX: spec.SymbolX,
                    TradeCount: 0,
                    AverageGrossNotional: HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.PriceReconstructionFailed),
                    StandaloneBorrowCost: HonestValue<decimal?>.Parameterized(0m, PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate)));
                continue;
            }

            if (aligned!.BacktestBarsY.Length <= request.LookbackDays)
            {
                PairMarketDataLoader.AddUniqueWarning(nettingWarnings, NettingPairInsufficientHistoryWarning);
                PairMarketDataLoader.AddUniqueWarning(serviceWarnings, NettingPairInsufficientHistoryWarning);
                contributions.Add(new NettingPairContribution(
                    Pair: pairKey,
                    SymbolY: spec.SymbolY,
                    SymbolX: spec.SymbolX,
                    TradeCount: 0,
                    AverageGrossNotional: HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.InsufficientSample),
                    StandaloneBorrowCost: HonestValue<decimal?>.Parameterized(0m, PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate)));
                continue;
            }

            var btReq = new PairBacktestRequest(
                SymbolY: spec.SymbolY,
                SymbolX: spec.SymbolX,
                StartDate: request.StartDate,
                EndDate: request.EndDate,
                FormationLookbackDays: request.LookbackDays,
                ZScoreWindow: request.ZScoreWindow,
                EntryZ: request.EntryZ,
                ExitZ: request.ExitZ,
                StopZ: request.StopZ,
                BiasZ: request.BiasZ,
                CooldownTradingDays: request.CooldownTradingDays,
                MaxHoldingTradingDays: request.MaxHoldingTradingDays,
                AllocatedGrossCapital: spec.AllocatedGrossCapital,
                OneWayCostBps: oneWayCostBps,
                AnnualBorrowRatePercent: annualBorrowRatePercent,
                MarketProfileId: request.MarketProfileId,
                StrictPriceBasis: request.StrictPriceBasis)
            {
                HedgeModel = request.HedgeModel,
                SpreadModel = request.SpreadModel,
                MarketConventions = request.MarketConventions,
            };

            PairBacktestResponse btRes = PairBacktestEngine.Run(btReq, aligned, cancellationToken);
            evaluatedPairCount++;
            int idxY = symbolIndex[spec.SymbolY];
            int idxX = symbolIndex[spec.SymbolX];
            decimal[] closesY = locfCloses[idxY];
            decimal[] closesX = locfCloses[idxX];

            decimal pairGrossNotionalTotal = 0m;
            decimal pairStandaloneBorrow = 0m;
            ImmutableArray<PairTradeRecord> trades = btRes.Trades;

            if (!trades.IsDefaultOrEmpty)
            {
                int tradeCursor = 0;
                for (int d = 0; d < unionDays; d++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DateOnly date = unionDates[d];
                    while (tradeCursor < trades.Length && trades[tradeCursor].ExitDate < date)
                    {
                        tradeCursor++;
                    }

                    int signedY = 0;
                    int signedX = 0;
                    PairPositionSide activeSide = PairPositionSide.Flat;
                    int absSharesY = 0;
                    int absSharesX = 0;

                    for (int ti = tradeCursor; ti < trades.Length; ti++)
                    {
                        PairTradeRecord tr = trades[ti];
                        if (tr.EntryDate > date)
                        {
                            break;
                        }

                        bool isHeldOnDay = tr.EntryDate == tr.ExitDate
                            ? date == tr.EntryDate
                            : (date >= tr.EntryDate && date < tr.ExitDate);
                        if (!isHeldOnDay)
                        {
                            continue;
                        }

                        int signY = tr.Side == PairPositionSide.LongYShortX ? 1 : -1;
                        signedY = checked(signedY + (signY * tr.SharesY));
                        signedX = checked(signedX - (signY * tr.SharesX));
                        activeSide = tr.Side;
                        absSharesY = checked(absSharesY + tr.SharesY);
                        absSharesX = checked(absSharesX + tr.SharesX);
                    }

                    if (signedY == 0 && signedX == 0)
                    {
                        continue;
                    }

                    decimal py = closesY[d];
                    decimal px = closesX[d];
                    if (py <= 0m || px <= 0m)
                    {
                        continue;
                    }

                    netSharesBySymbolDay[idxY, d] = checked(netSharesBySymbolDay[idxY, d] + signedY);
                    netSharesBySymbolDay[idxX, d] = checked(netSharesBySymbolDay[idxX, d] + signedX);

                    decimal legGross = checked((Math.Abs(signedY) * py) + (Math.Abs(signedX) * px));
                    pairGrossNotionalTotal = checked(pairGrossNotionalTotal + legGross);
                    dailyGrossNotionalSum[d] = checked(dailyGrossNotionalSum[d] + legGross);

                    int elapsedDays = useCalendarBorrowBasis && d > 0
                        ? Math.Max(1, unionDates[d].DayNumber - unionDates[d - 1].DayNumber)
                        : 1;
                    decimal dayBorrow = PairAccountingPrimitives.ComputeDailyBorrowCost(
                        activeSide,
                        absSharesY,
                        absSharesX,
                        py,
                        px,
                        annualBorrowRate,
                        borrowDayCountDenominator,
                        elapsedDays);
                    pairStandaloneBorrow = checked(pairStandaloneBorrow + dayBorrow);
                }
            }

            standaloneTotalBorrowCost = checked(standaloneTotalBorrowCost + pairStandaloneBorrow);
            decimal pairAvgGross = pairGrossNotionalTotal / unionDays;
            contributions.Add(new NettingPairContribution(
                Pair: pairKey,
                SymbolY: spec.SymbolY,
                SymbolX: spec.SymbolX,
                TradeCount: trades.IsDefault ? 0 : trades.Length,
                AverageGrossNotional: HonestValue<decimal?>.Calculated(pairAvgGross),
                StandaloneBorrowCost: HonestValue<decimal?>.Parameterized(
                    pairStandaloneBorrow,
                    PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate)));
        }

        // 4. Aggregate netted notional and netted short borrow cost across union trading days.
        decimal totalGrossNotional = 0m;
        decimal totalNetNotional = 0m;
        decimal nettedTotalBorrowCost = 0m;

        for (int d = 0; d < unionDays; d++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            totalGrossNotional = checked(totalGrossNotional + dailyGrossNotionalSum[d]);

            decimal dayNetNotional = 0m;
            decimal dayNetShortNotional = 0m;
            for (int s = 0; s < uniqueSymbols.Count; s++)
            {
                int netQty = netSharesBySymbolDay[s, d];
                if (netQty == 0)
                {
                    continue;
                }

                decimal closePrice = locfCloses[s][d];
                if (closePrice <= 0m)
                {
                    continue;
                }

                decimal absNotional = checked(Math.Abs(netQty) * closePrice);
                dayNetNotional = checked(dayNetNotional + absNotional);
                if (netQty < 0)
                {
                    dayNetShortNotional = checked(dayNetShortNotional + absNotional);
                }
            }

            totalNetNotional = checked(totalNetNotional + dayNetNotional);

            if (dayNetShortNotional > 0m)
            {
                int elapsedDays = useCalendarBorrowBasis && d > 0
                    ? Math.Max(1, unionDates[d].DayNumber - unionDates[d - 1].DayNumber)
                    : 1;
                decimal dayNetBorrow = PairAccountingPrimitives.ComputeShortBorrowCost(
                    dayNetShortNotional,
                    annualBorrowRate,
                    borrowDayCountDenominator,
                    elapsedDays);
                nettedTotalBorrowCost = checked(nettedTotalBorrowCost + dayNetBorrow);
            }
        }

        decimal avgGross = totalGrossNotional / unionDays;
        decimal avgNet = totalNetNotional / unionDays;
        decimal borrowSavings = checked(standaloneTotalBorrowCost - nettedTotalBorrowCost);

        HonestValue<decimal?> avgGrossValue;
        HonestValue<decimal?> avgNetValue;
        HonestValue<double?> grossToNetCompression;
        HonestValue<double?> marginCompression;
        if (evaluatedPairCount == 0)
        {
            avgGrossValue = HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.InsufficientSample);
            avgNetValue = HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.InsufficientSample);
            grossToNetCompression = HonestValue<double?>.Unassessed(PairTradingReasonCodes.InsufficientSample);
            marginCompression = HonestValue<double?>.Unassessed(PairTradingReasonCodes.InsufficientSample);
        }
        else
        {
            avgGrossValue = HonestValue<decimal?>.Calculated(avgGross);
            avgNetValue = HonestValue<decimal?>.Calculated(avgNet);
            if (avgGross <= 0m)
            {
                grossToNetCompression = HonestValue<double?>.Unassessed(PairTradingReasonCodes.NoActivePositions);
                marginCompression = HonestValue<double?>.Unassessed(PairTradingReasonCodes.NoActivePositions);
            }
            else
            {
                double ratio = 1.0 - (double)(avgNet / avgGross);
                double clampedRatio = Math.Clamp(ratio, 0.0, 1.0);
                grossToNetCompression = HonestValue<double?>.Calculated(clampedRatio);

                decimal? marginRateDecimal = IndicatorCalculationHelper.ToDecimalOrNull(request.MarginRateRatio);
                if (marginRateDecimal is { } marginRate && marginRate > 0m)
                {
                    decimal grossMargin = checked(avgGross * marginRate);
                    decimal netMargin = checked(avgNet * marginRate);
                    double marginRatio = grossMargin > 0m
                        ? Math.Clamp(1.0 - (double)(netMargin / grossMargin), 0.0, 1.0)
                        : 0.0;
                    marginCompression = HonestValue<double?>.Calculated(marginRatio);
                }
                else
                {
                    marginCompression = HonestValue<double?>.Unassessed(PairTradingReasonCodes.NonFiniteInput);
                }
            }
        }

        return new PortfolioNettingResult(
            PairCount: pairs.Count,
            UnionTradingDays: unionDays,
            AverageGrossNotional: avgGrossValue,
            AverageNetNotional: avgNetValue,
            GrossToNetCompressionRatio: grossToNetCompression,
            Margin30PercentCompressionRatio: marginCompression,
            StandaloneTotalBorrowCost: HonestValue<decimal?>.Parameterized(
                standaloneTotalBorrowCost,
                PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate),
            NettedTotalBorrowCost: HonestValue<decimal?>.Parameterized(
                nettedTotalBorrowCost,
                PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate),
            EstimatedBorrowCostSavings: HonestValue<decimal?>.Parameterized(
                borrowSavings,
                PairTradingReasonCodes.EstimatedFromParameterizedBorrowRate),
            PairContributions: contributions.ToImmutable(),
            Warnings: nettingWarnings.ToImmutableArray())
        {
            IsPostHocEstimateOnly = true,
        };
    }

    private async Task<string?> ValidateSingleCurrencyAsync(
        PairMarketDataLoader.PairRequestDataScope scope,
        IReadOnlyList<string> symbols,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (!_dataLoader.HasMarketDataSource)
        {
            PairMarketDataLoader.AddUniqueWarning(warnings, PairTradingService.MarketMetadataUnavailableWarning);
            return null;
        }

        string? resolvedCurrency = null;
        string? firstCurrencySymbol = null;

        for (int i = 0; i < symbols.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sym = symbols[i];
            (TickerMetadata? meta, bool readFailed) = await scope
                .TryLoadMetadataAsync(sym, cancellationToken)
                .ConfigureAwait(false);

            if (readFailed)
            {
                PairMarketDataLoader.AddUniqueWarning(warnings, PairTradingService.MarketMetadataReadFailedWarning);
                continue;
            }

            if (!meta.HasValue || string.IsNullOrWhiteSpace(meta.Value.Currency))
            {
                continue;
            }

            string currency = meta.Value.Currency.Trim().ToUpperInvariant();
            if (resolvedCurrency is null)
            {
                resolvedCurrency = currency;
                firstCurrencySymbol = sym;
            }
            else if (!StringComparer.OrdinalIgnoreCase.Equals(resolvedCurrency, currency))
            {
                throw new ArgumentException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}: Cross-currency multivariate analysis is not supported ({1}={2}, {3}={4}).",
                        PairTradingService.CurrencyMismatchReason,
                        firstCurrencySymbol,
                        resolvedCurrency,
                        sym,
                        currency),
                    nameof(symbols));
            }
        }

        return resolvedCurrency;
    }

    private static async Task<(Dictionary<string, ImmutableArray<PairRawBar>> RawBySymbol, Dictionary<string, decimal> PostDateSplitMultipliers)> LoadUniqueSymbolsAsync(
        PairMarketDataLoader.PairRequestDataScope scope,
        IReadOnlyList<string> uniqueSymbols,
        DateOnly? startDate,
        DateOnly? endDate,
        bool strictPriceBasis,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, ImmutableArray<PairRawBar>>(uniqueSymbols.Count, StringComparer.Ordinal);
        var postDateSplitMultipliers = new Dictionary<string, decimal>(uniqueSymbols.Count, StringComparer.Ordinal);
        for (int i = 0; i < uniqueSymbols.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sym = uniqueSymbols[i];
            if (result.ContainsKey(sym))
            {
                continue;
            }

            ImmutableArray<PairRawBar> bars = await scope
                .ReadRawBarsNormalizedAsync(sym, startDate, endDate, cancellationToken)
                .ConfigureAwait(false);
            result[sym] = bars;
            if (!strictPriceBasis && endDate.HasValue && !bars.IsEmpty)
            {
                postDateSplitMultipliers[sym] = await scope
                    .GetPostDateSplitMultiplierAsync(sym, endDate.Value, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return (result, postDateSplitMultipliers);
    }

    private static AlignedPanelData BuildCommonCalendarPanel(
        IReadOnlyList<string> symbols,
        IReadOnlyDictionary<string, ImmutableArray<PairRawBar>> rawBySymbol,
        IReadOnlyDictionary<string, decimal> postDateSplitMultipliers,
        bool strictPriceBasis,
        DateOnly? explicitStartDate,
        int lookbackLimit,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        int n = symbols.Count;
        var priceMaps = new Dictionary<DateOnly, double>[n];
        HashSet<DateOnly>? intersection = null;
        bool hasAnyCorporateAction = false;

        for (int c = 0; c < n; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sym = symbols[c];
            ImmutableArray<PairRawBar> raw = rawBySymbol[sym];
            if (raw.IsDefaultOrEmpty)
            {
                return AlignedPanelData.Empty;
            }

            if (PairMarketDataLoader.HasCorporateActionMetadata(raw.AsSpan()))
            {
                hasAnyCorporateAction = true;
            }

            decimal postDateSplitMultiplier = postDateSplitMultipliers.TryGetValue(sym, out decimal mult) ? mult : 1m;
            if (!PairMarketDataLoader.TryReconstructDualPricesSafe(
                    raw.AsSpan(),
                    strictPriceBasis,
                    out ImmutableArray<DualPriceBar> dual,
                    out _,
                    postDateSplitMultiplier))
            {
                return AlignedPanelData.Empty;
            }

            var map = new Dictionary<DateOnly, double>(dual.Length);
            for (int i = 0; i < dual.Length; i++)
            {
                DualPriceBar bar = dual[i];
                if (bar.IsObserved && double.IsFinite(bar.ForwardAdjustedClose) && bar.ForwardAdjustedClose > 0.0)
                {
                    map[bar.TradingDate] = bar.ForwardAdjustedClose;
                }
            }

            priceMaps[c] = map;
            if (intersection is null)
            {
                intersection = new HashSet<DateOnly>(map.Keys);
            }
            else
            {
                intersection.IntersectWith(map.Keys);
            }
        }

        if (!hasAnyCorporateAction)
        {
            PairMarketDataLoader.AddUniqueWarning(warnings, PairTradingService.DividendAdjustmentLookaheadWarning);
            PairMarketDataLoader.AddUniqueWarning(warnings, PairTradingService.CorporateActionPartialWarning);
        }

        if (intersection is null || intersection.Count == 0)
        {
            return AlignedPanelData.Empty;
        }

        var sortedDates = new List<DateOnly>(intersection);
        sortedDates.Sort();

        int startIdx = 0;
        if (!explicitStartDate.HasValue && lookbackLimit > 0 && sortedDates.Count > lookbackLimit)
        {
            startIdx = sortedDates.Count - lookbackLimit;
        }

        int obsCount = sortedDates.Count - startIdx;
        DateOnly[] commonDates = new DateOnly[obsCount];
        double[] pricesRowMajor = new double[obsCount * n];

        for (int t = 0; t < obsCount; t++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateOnly d = sortedDates[startIdx + t];
            commonDates[t] = d;
            int rowOffset = t * n;
            for (int c = 0; c < n; c++)
            {
                pricesRowMajor[rowOffset + c] = priceMaps[c][d];
            }
        }

        return new AlignedPanelData(commonDates, pricesRowMajor, obsCount);
    }

    private static double[] BuildSimpleReturnsRowMajor(double[] pricesRowMajor, int obsCount, int assetCount)
    {
        if (obsCount <= 1)
        {
            return Array.Empty<double>();
        }

        int returnCount = obsCount - 1;
        double[] returns = new double[returnCount * assetCount];
        for (int t = 1; t < obsCount; t++)
        {
            int prevRow = (t - 1) * assetCount;
            int currRow = t * assetCount;
            int outRow = (t - 1) * assetCount;
            for (int c = 0; c < assetCount; c++)
            {
                double prev = pricesRowMajor[prevRow + c];
                double curr = pricesRowMajor[currRow + c];
                returns[outRow + c] = (curr - prev) / prev;
            }
        }

        return returns;
    }

    private static int ResolveJohansenMaxAssets(int? overrideCap)
    {
        int cap = overrideCap ?? DefaultMaxJohansenAssets;
        if (cap < MultivariateJohansenKernel.MinAssets || cap > MultivariateJohansenKernel.MaxSupportedAssets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(overrideCap),
                cap,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "MaxJohansenAssetsOverride must be between {0} and {1}.",
                    MultivariateJohansenKernel.MinAssets,
                    MultivariateJohansenKernel.MaxSupportedAssets));
        }

        return cap;
    }

    private static int ResolvePcaMaxAssets(int? overrideCap)
    {
        int cap = overrideCap ?? DefaultMaxPcaAssets;
        if (cap < PcaAndFactorResidualKernel.MinPcaAssets || cap > PcaAndFactorResidualKernel.MaxSupportedPcaAssets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(overrideCap),
                cap,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "MaxPcaAssetsOverride must be between {0} and {1}.",
                    PcaAndFactorResidualKernel.MinPcaAssets,
                    PcaAndFactorResidualKernel.MaxSupportedPcaAssets));
        }

        return cap;
    }

    private static List<string> NormalizeDistinctSymbolsPreserveOrder(ImmutableArray<string> rawSymbols, string paramName)
    {
        if (rawSymbols.IsDefaultOrEmpty)
        {
            return new List<string>();
        }

        var result = new List<string>(rawSymbols.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < rawSymbols.Length; i++)
        {
            string normalized = PairMarketDataLoader.ValidateSingleSymbol(rawSymbols[i], paramName);
            if (seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    private static DateOnly? ResolveLatestDateAcrossSymbols(
        IReadOnlyList<string> symbols,
        IReadOnlyDictionary<string, ImmutableArray<PairRawBar>> rawBySymbol)
    {
        DateOnly? latest = null;
        for (int i = 0; i < symbols.Count; i++)
        {
            if (!rawBySymbol.TryGetValue(symbols[i], out ImmutableArray<PairRawBar> bars) || bars.IsDefaultOrEmpty)
            {
                continue;
            }

            DateOnly last = bars[^1].TradingDate;
            if (!latest.HasValue || last > latest.Value)
            {
                latest = last;
            }
        }

        return latest;
    }

    private readonly record struct AlignedPanelData(
        DateOnly[] CommonDates,
        double[] PricesRowMajor,
        int ObservationCount)
    {
        public static AlignedPanelData Empty { get; } = new(Array.Empty<DateOnly>(), Array.Empty<double>(), 0);
    }
}
