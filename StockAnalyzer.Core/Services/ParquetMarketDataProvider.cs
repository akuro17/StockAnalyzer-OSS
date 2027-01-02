using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Retry;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Services.HistoryCorrection;
using StockAnalyzer.Core.Services.UserSeries;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using StockAnalyzer.Core.Models.Portfolio;
using Python.Runtime;
using System.Text.Json;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// High-performance market data provider using DuckDB and Parquet files.
/// </summary>
public class ParquetMarketDataProvider : IMarketDataProvider, IMetadataTagWriter
{
    private static readonly JsonSerializerOptions s_tickerJsonOptions = new() { WriteIndented = true };
    private readonly DuckDBConnectionManager _dbManager;
    private readonly IPythonService _pythonService;
    private readonly ILogger<ParquetMarketDataProvider> _logger;
    private readonly string _baseDataPath;
    private readonly string _metadataPath;
    private readonly string? _tickerListPath;
    private readonly ResiliencePipeline _resiliencePipeline;
    private readonly Search.IMetadataSearchSnapshotInvalidator? _metadataSearchSnapshotInvalidator;
    private readonly IOhlcQuarantineStore? _quarantineStore;
    private readonly Common.IDataStorageState? _dataStorageState;
    private readonly StorageBrokerOptions? _brokerOptions;
    private readonly StorageAuthorityDetector? _authorityDetector;
    private readonly IStorageBrokerClient? _storageBrokerClient;

    // Low-allocation cache for ticker metadata (Sector/Industry) with TTL
    private readonly ConcurrentDictionary<string, (TickerMetadata Meta, DateTime Timestamp)> _metadataCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _userTags = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _metadataSemaphore = new(1, 1);
    private readonly Dictionary<string, Task> _tagWriteTails = new(StringComparer.OrdinalIgnoreCase);

    // Column Constants for Metadata Parquet
    private const string ColMetadataVersion = "metadata_version";
    private const string ColShortName = "short_name";
    private const string ColLongName = "long_name";
    private const string ColRegion = "region";
    private const string ColSector = "sector";
    private const string ColIndustry = "industry";
    private const string ColCurrency = "currency";
    private const string ColCurrentPrice = "current_price";
    private const string ColLastClose = "last_close";
    private const string ColReturnOnEquity = "return_on_equity";
    private const string ColReturnOnAssets = "return_on_assets";
    private const string ColGrossMargins = "gross_margins";
    private const string ColOperatingMargins = "operating_margins";
    private const string ColProfitMargins = "profit_margins";
    private const string ColCurrentRatio = "current_ratio";
    private const string ColDebtToEquity = "debt_to_equity";
    private const string ColEbitda = "ebitda";
    private const string ColFreeCashflow = "free_cashflow";
    private const string ColOperatingCashflow = "operating_cashflow";
    private const string ColTrailingPE = "trailing_pe";
    private const string ColForwardPE = "forward_pe";
    private const string ColPriceToBook = "price_to_book";
    private const string ColTrailingEps = "trailing_eps";
    private const string ColForwardEps = "forward_eps";
    private const string ColBookValue = "book_value";
    private const string ColSharesOutstanding = "shares_outstanding";
    private const string ColFloatShares = "float_shares";
    private const string ColShortRatio = "short_ratio";
    private const string ColShortPercentOfFloat = "short_percent_of_float";
    private const string ColHeldPercentInsiders = "held_percent_insiders";
    private const string ColHeldPercentInstitutions = "held_percent_institutions";
    private const string ColLongBusinessSummary = "long_business_summary";
    private const string ColFullTimeEmployees = "full_time_employees";
    private const string ColFiftyTwoWeekHigh = "fifty_two_week_high";
    private const string ColFiftyTwoWeekLow = "fifty_two_week_low";
    private const string ColRevenueGrowth = "revenue_growth";
    private const string ColEarningsGrowth = "earnings_growth";
    private const string ColEnterpriseValue = "enterprise_value";
    private const string ColEnterpriseToEbitda = "enterprise_to_ebitda";
    private const string ColBeta = "beta";
    private const string ColPayoutRatio = "payout_ratio";
    private const string ColDividendRate = "dividend_rate";
    private const string ColDividendYield = "dividend_yield";
    private const string ColTotalDebt = "total_debt";
    private const string ColTotalCash = "total_cash";
    private const string ColTotalRevenue = "total_revenue";
    private const string ColMarketCap = "market_cap";
    private const string ColPbrCalculated = "pbr_calculated";
    private const string ColDividendYieldCalculated = "dividend_yield_calculated";
    private const string ColEarningsYield = "earnings_yield";
    private const string ColFcfYield = "fcf_yield";
    private const string ColFcfMargin = "fcf_margin";
    private const string ColNetDebt = "net_debt";
    private const string ColNetDebtToEbitda = "net_debt_to_ebitda";
    private const string ColDividendCoverage = "dividend_coverage";
    private const string ColPctFromFiftyTwoWeekHigh = "pct_from_fifty_two_week_high";
    private const string ColFloatRatio = "float_ratio";
    private const string ColMarketCapPerEmployee = "market_cap_per_employee";
    private const string ColPegRatio = "peg_ratio";
    private const string ColOperatingCashFlowYield = "operating_cash_flow_yield";
    private const string ColNetCashRatio = "net_cash_ratio";
    private const string ColPriceToSalesTrailing12Months = "price_to_sales_trailing_12_months";
    private const string ColEnterpriseToRevenue = "enterprise_to_revenue";
    private const string ColEbitdaMargins = "ebitda_margins";
    private const string ColQuickRatio = "quick_ratio";
    private const string ColAverageVolume = "average_volume";
    private const string ColPriceToCashFlowRatio = "price_to_cash_flow_ratio";
    private const string ColNetDebtEquityRatio = "net_debt_equity_ratio";
    private const string ColFiftyTwoWeekRangePosition = "fifty_two_week_range_position";
    private const string ColDailyTurnoverRate = "daily_turnover_rate";
    private const string ColAverageTurnoverRate = "average_turnover_rate";
    private const string ColDailyFloatShareTurnoverRatio = "daily_float_turnover_ratio";
    private const string ColAverageFloatTurnover = "average_float_turnover";
    private const string ColQuoteType = "quote_type";
    private const string ColExchangeTimezoneName = "exchange_timezone_name";
    private const string ColGmtOffSetMilliseconds = "gmt_offset_milliseconds";
    private const string ColExDividendDate = "ex_dividend_date";
    private const string ColLastFiscalYearEnd = "last_fiscal_year_end";
    private const string ColMostRecentQuarter = "most_recent_quarter";
    private const string ColTargetHighPrice = "target_high_price";
    private const string ColTargetLowPrice = "target_low_price";
    private const string ColTargetMeanPrice = "target_mean_price";
    private const string ColTargetMedianPrice = "target_median_price";
    private const string ColRecommendationKey = "recommendation_key";
    private const string ColRecommendationMean = "recommendation_mean";
    private const string ColNumberOfAnalystOpinions = "number_of_analyst_opinions";
    private const string ColMetadataLastUpdated = "metadata_last_updated";
    private const string ColTag = "tag";
    private const string ColLongPrice = "long_price";
    private const string ColExitLong = "exit_long";
    private const string ColStopLossLong = "stop_loss_long";
    private const string ColShortPrice = "short_price";
    private const string ColExitShort = "exit_short";
    private const string ColStopLossShort = "stop_loss_short";
    private const string ColEntryPrice = "entry_price";
    private const string ColTargetPrice = "target_price";
    private const string ColStopLoss = "stop_loss";
    private const string ColNotes = "notes";
    private const string ColReminder = "reminder";
    private const string ColIsLong = "is_long";
    private const string ColIsTPLong = "is_tp_long";
    private const string ColIsSLLong = "is_sl_long";
    private const string ColIsShort = "is_short";
    private const string ColIsTPShort = "is_tp_short";
    private const string ColIsSLShort = "is_sl_short";

    /// <summary>
    /// Single source of truth for all metadata Parquet columns owned by StockAnalyzer C# (<see cref="SaveMetadataToDiskAsync"/>).
    /// Any column outside this set (e.g., EDINET/EDGAR columns written externally) is preserved untouched during C# saves.
    /// Includes <see cref="ColMetadataVersion"/> so C# v2 percentage writes always update the scale version cleanly.
    /// </summary>
    internal static readonly IReadOnlySet<string> KnownMetadataColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ColShortName, ColLongName, ColRegion, ColSector, ColIndustry, ColCurrency, ColCurrentPrice, ColLastClose,
        ColReturnOnEquity, ColReturnOnAssets, ColGrossMargins, ColOperatingMargins, ColProfitMargins, ColCurrentRatio,
        ColDebtToEquity, ColEbitda, ColFreeCashflow, ColOperatingCashflow, ColTrailingPE, ColForwardPE, ColPriceToBook,
        ColTrailingEps, ColForwardEps, ColBookValue, ColSharesOutstanding, ColFloatShares, ColShortRatio,
        ColShortPercentOfFloat, ColHeldPercentInsiders, ColHeldPercentInstitutions, ColLongBusinessSummary,
        ColFullTimeEmployees, ColFiftyTwoWeekHigh, ColFiftyTwoWeekLow, ColRevenueGrowth, ColEarningsGrowth,
        ColEnterpriseValue, ColEnterpriseToEbitda, ColBeta, ColPayoutRatio, ColDividendRate, ColDividendYield,
        ColTotalDebt, ColTotalCash, ColTotalRevenue, ColMarketCap, ColPbrCalculated, ColDividendYieldCalculated,
        ColEarningsYield, ColFcfYield, ColFcfMargin, ColNetDebt, ColNetDebtToEbitda, ColDividendCoverage,
        ColPctFromFiftyTwoWeekHigh, ColFloatRatio, ColMarketCapPerEmployee, ColPegRatio, ColOperatingCashFlowYield,
        ColNetCashRatio, ColPriceToSalesTrailing12Months, ColEnterpriseToRevenue, ColEbitdaMargins, ColQuickRatio,
        ColAverageVolume, ColPriceToCashFlowRatio, ColNetDebtEquityRatio, ColFiftyTwoWeekRangePosition,
        ColDailyTurnoverRate, ColAverageTurnoverRate, ColDailyFloatShareTurnoverRatio, ColAverageFloatTurnover,
        ColQuoteType, ColExchangeTimezoneName, ColGmtOffSetMilliseconds, ColExDividendDate, ColLastFiscalYearEnd,
        ColMostRecentQuarter, ColTargetHighPrice, ColTargetLowPrice, ColTargetMeanPrice, ColTargetMedianPrice,
        ColRecommendationKey, ColRecommendationMean, ColNumberOfAnalystOpinions, ColMetadataLastUpdated,
        ColTag, ColLongPrice, ColExitLong, ColStopLossLong, ColShortPrice, ColExitShort, ColStopLossShort,
        ColEntryPrice, ColTargetPrice, ColStopLoss, ColNotes, ColReminder,
        ColIsLong, ColIsTPLong, ColIsSLLong, ColIsShort, ColIsTPShort, ColIsSLShort, ColMetadataVersion
    };

    private const string KnownMetadataSelectSql = $@"
                            CAST(? AS VARCHAR) as {ColShortName},
                            CAST(? AS VARCHAR) as {ColLongName},
                            CAST(? AS VARCHAR) as {ColRegion},
                            CAST(? AS VARCHAR) as {ColSector},
                            CAST(? AS VARCHAR) as {ColIndustry},
                            CAST(? AS VARCHAR) as {ColCurrency},
                            CAST(? AS DOUBLE) as {ColCurrentPrice},
                            CAST(? AS DOUBLE) as {ColLastClose},
                            CAST(? AS DOUBLE) as {ColReturnOnEquity},
                            CAST(? AS DOUBLE) as {ColReturnOnAssets},
                            CAST(? AS DOUBLE) as {ColGrossMargins},
                            CAST(? AS DOUBLE) as {ColOperatingMargins},
                            CAST(? AS DOUBLE) as {ColProfitMargins},
                            CAST(? AS DOUBLE) as {ColCurrentRatio},
                            CAST(? AS DOUBLE) as {ColDebtToEquity},
                            CAST(? AS DOUBLE) as {ColEbitda},
                            CAST(? AS DOUBLE) as {ColFreeCashflow},
                            CAST(? AS DOUBLE) as {ColOperatingCashflow},
                            CAST(? AS DOUBLE) as {ColTrailingPE},
                            CAST(? AS DOUBLE) as {ColForwardPE},
                            CAST(? AS DOUBLE) as {ColPriceToBook},
                            CAST(? AS DOUBLE) as {ColTrailingEps},
                            CAST(? AS DOUBLE) as {ColForwardEps},
                            CAST(? AS DOUBLE) as {ColBookValue},
                            CAST(? AS DOUBLE) as {ColSharesOutstanding},
                            CAST(? AS DOUBLE) as {ColFloatShares},
                            CAST(? AS DOUBLE) as {ColShortRatio},
                            CAST(? AS DOUBLE) as {ColShortPercentOfFloat},
                            CAST(? AS DOUBLE) as {ColHeldPercentInsiders},
                            CAST(? AS DOUBLE) as {ColHeldPercentInstitutions},
                            CAST(? AS VARCHAR) as {ColLongBusinessSummary},
                            CAST(? AS BIGINT) as {ColFullTimeEmployees},
                            CAST(? AS DOUBLE) as {ColFiftyTwoWeekHigh},
                            CAST(? AS DOUBLE) as {ColFiftyTwoWeekLow},
                            CAST(? AS DOUBLE) as {ColRevenueGrowth},
                            CAST(? AS DOUBLE) as {ColEarningsGrowth},
                            CAST(? AS DOUBLE) as {ColEnterpriseValue},
                            CAST(? AS DOUBLE) as {ColEnterpriseToEbitda},
                            CAST(? AS DOUBLE) as {ColBeta},
                            CAST(? AS DOUBLE) as {ColPayoutRatio},
                            CAST(? AS DOUBLE) as {ColDividendRate},
                            CAST(? AS DOUBLE) as {ColDividendYield},
                            CAST(? AS DOUBLE) as {ColTotalDebt},
                            CAST(? AS DOUBLE) as {ColTotalCash},
                            CAST(? AS DOUBLE) as {ColTotalRevenue},
                            CAST(? AS DOUBLE) as {ColMarketCap},
                            CAST(? AS DOUBLE) as {ColPbrCalculated},
                            CAST(? AS DOUBLE) as {ColDividendYieldCalculated},
                            CAST(? AS DOUBLE) as {ColEarningsYield},
                            CAST(? AS DOUBLE) as {ColFcfYield},
                            CAST(? AS DOUBLE) as {ColFcfMargin},
                            CAST(? AS DOUBLE) as {ColNetDebt},
                            CAST(? AS DOUBLE) as {ColNetDebtToEbitda},
                            CAST(? AS DOUBLE) as {ColDividendCoverage},
                            CAST(? AS DOUBLE) as {ColPctFromFiftyTwoWeekHigh},
                            CAST(? AS DOUBLE) as {ColFloatRatio},
                            CAST(? AS DOUBLE) as {ColMarketCapPerEmployee},
                            CAST(? AS DOUBLE) as {ColPegRatio},
                            CAST(? AS DOUBLE) as {ColOperatingCashFlowYield},
                            CAST(? AS DOUBLE) as {ColNetCashRatio},
                            CAST(? AS DOUBLE) as {ColPriceToSalesTrailing12Months},
                            CAST(? AS DOUBLE) as {ColEnterpriseToRevenue},
                            CAST(? AS DOUBLE) as {ColEbitdaMargins},
                            CAST(? AS DOUBLE) as {ColQuickRatio},
                            CAST(? AS DOUBLE) as {ColAverageVolume},
                            CAST(? AS DOUBLE) as {ColPriceToCashFlowRatio},
                            CAST(? AS DOUBLE) as {ColNetDebtEquityRatio},
                            CAST(? AS DOUBLE) as {ColFiftyTwoWeekRangePosition},
                            CAST(? AS DOUBLE) as {ColDailyTurnoverRate},
                            CAST(? AS DOUBLE) as {ColAverageTurnoverRate},
                            CAST(? AS DOUBLE) as {ColDailyFloatShareTurnoverRatio},
                            CAST(? AS DOUBLE) as {ColAverageFloatTurnover},
                            CAST(? AS VARCHAR) as {ColQuoteType},
                            CAST(? AS VARCHAR) as {ColExchangeTimezoneName},
                            CAST(? AS BIGINT) as {ColGmtOffSetMilliseconds},
                            CAST(? AS BIGINT) as {ColExDividendDate},
                            CAST(? AS BIGINT) as {ColLastFiscalYearEnd},
                            CAST(? AS BIGINT) as {ColMostRecentQuarter},
                            CAST(? AS DOUBLE) as {ColTargetHighPrice},
                            CAST(? AS DOUBLE) as {ColTargetLowPrice},
                            CAST(? AS DOUBLE) as {ColTargetMeanPrice},
                            CAST(? AS DOUBLE) as {ColTargetMedianPrice},
                            CAST(? AS VARCHAR) as {ColRecommendationKey},
                            CAST(? AS DOUBLE) as {ColRecommendationMean},
                            CAST(? AS BIGINT) as {ColNumberOfAnalystOpinions},
                            CAST(? AS TIMESTAMP) as {ColMetadataLastUpdated},
                            CAST(? AS VARCHAR) as {ColTag},
                            CAST(? AS DOUBLE) as {ColLongPrice},
                            CAST(? AS DOUBLE) as {ColExitLong},
                            CAST(? AS DOUBLE) as {ColStopLossLong},
                            CAST(? AS DOUBLE) as {ColShortPrice},
                            CAST(? AS DOUBLE) as {ColExitShort},
                            CAST(? AS DOUBLE) as {ColStopLossShort},
                            CAST(? AS DOUBLE) as {ColEntryPrice},
                            CAST(? AS DOUBLE) as {ColTargetPrice},
                            CAST(? AS DOUBLE) as {ColStopLoss},
                            CAST(? AS VARCHAR) as {ColNotes},
                            CAST(? AS VARCHAR) as {ColReminder},
                            CAST(? AS BOOLEAN) as {ColIsLong},
                            CAST(? AS BOOLEAN) as {ColIsTPLong},
                            CAST(? AS BOOLEAN) as {ColIsSLLong},
                            CAST(? AS BOOLEAN) as {ColIsShort},
                            CAST(? AS BOOLEAN) as {ColIsTPShort},
                            CAST(? AS BOOLEAN) as {ColIsSLShort},
                            CAST(? AS BIGINT) as {ColMetadataVersion}";

    public ParquetMarketDataProvider(
        DuckDBConnectionManager dbManager,
        IPythonService pythonService,
        IOptions<MarketDataSettings> settings,
        ILogger<ParquetMarketDataProvider>? logger = null,
        Common.IDataStorageState? dataStorageState = null,
        Search.IMetadataSearchSnapshotInvalidator? metadataSearchSnapshotInvalidator = null,
        IOhlcQuarantineStore? quarantineStore = null,
        IOptions<StorageBrokerOptions>? brokerOptions = null,
        StorageAuthorityDetector? authorityDetector = null,
        IStorageBrokerClient? storageBrokerClient = null)
    {
        _dbManager = dbManager;
        _pythonService = pythonService;
        _logger = logger ?? NullLogger<ParquetMarketDataProvider>.Instance;
        _metadataSearchSnapshotInvalidator = metadataSearchSnapshotInvalidator;
        _quarantineStore = quarantineStore;
        _dataStorageState = dataStorageState;
        _brokerOptions = brokerOptions?.Value;
        _authorityDetector = authorityDetector;
        _storageBrokerClient = storageBrokerClient;

        // Fail-Fast: Validate settings immediately
        settings.Value.Validate();

        _baseDataPath = Common.PathDiscovery.ResolveDataPath(settings.Value.DailyDataPath, MarketDataSettings.DefaultDailyDataPath, "*.parquet");
        _metadataPath = Common.PathDiscovery.ResolveDataPath(settings.Value.MetadataPath, "Data/Metadata");

        if (!string.IsNullOrEmpty(settings.Value.TickerListPath))
        {
            _tickerListPath = Common.PathDiscovery.ResolveFilePath(settings.Value.TickerListPath, MarketDataSettings.DefaultTickerListPath);
        }

        // Ensure default tickers.json exists
        if (!string.IsNullOrEmpty(_tickerListPath) && !File.Exists(_tickerListPath) && Common.DataStorageGuard.IsWritable(dataStorageState))
        {
            try
            {
                var parentDir = Path.GetDirectoryName(_tickerListPath);
                if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }
                var defaultTickers = Common.TickerListDefaults.CreateDefaultList();
                // Shared atomic writer: UTF-8 without BOM, tmp + move, preserveBackup: true suppresses .bak creation.
                Common.AtomicJsonFile.Save(_tickerListPath, defaultTickers, s_tickerJsonOptions, preserveBackup: true);
                _logger.LogInformation("Created default master ticker list at {Path}", _tickerListPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to create default master ticker list at {Path}", _tickerListPath);
            }
        }

        var weeklyPath = Common.PathDiscovery.ResolveDataPath(settings.Value.WeeklyDataPath, "Data/Weekly");
        var monthlyPath = Common.PathDiscovery.ResolveDataPath(settings.Value.MonthlyDataPath, "Data/Monthly");

        // Ensure directories exist or can be created during initialization
        // Read-only mode (the data folder is not writable): nothing can be created, so no folder is. The provider then serves what already
        // exists (a missing folder reads as "no data") and every write fails on its own write, which the UI has disabled up front.
        if (Common.DataStorageGuard.IsWritable(dataStorageState))
        {
            foreach (var path in new[] { _baseDataPath, weeklyPath, monthlyPath, _metadataPath })
            {
                if (!Directory.Exists(path))
                {
                    try
                    {
                        Directory.CreateDirectory(path);
                        _logger.LogInformation("Created missing data directory: {Path}", path);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogCritical(ex, "Failed to initialize ParquetMarketDataProvider: Cannot create directory {Path}", path);
                        throw;
                    }
                }
            }
        }

        _resiliencePipeline = BuildResiliencePipeline();
        _logger.LogDebug("ParquetMarketDataProvider initialized with base path: {BasePath}", _baseDataPath);
    }

    private ResiliencePipeline BuildResiliencePipeline()
    {
        return new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 3,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromMilliseconds(200),
                OnRetry = args =>
                {
                    _logger.LogWarning(args.Outcome.Exception, "DuckDB operation failed. Retrying ({AttemptNumber}/3)...", args.AttemptNumber);
                    return default;
                },
                ShouldHandle = new PredicateBuilder()
                    .Handle<Exception>(ex =>
                        ex.Message.Contains("Database is locked", StringComparison.OrdinalIgnoreCase) ||
                        ex is IOException ||
                        ex.GetType().Name.Contains("DuckDBException"))
            })
            .Build();
    }

    internal string? ResolvedTickerListPath => _tickerListPath;

    public async Task<IReadOnlyList<string>> GetAvailableTickersAsync()
    {
        using (await _dbManager.AcquireLockAsync("GetAvailableTickers"))
        {
            if (!string.IsNullOrEmpty(_tickerListPath) && File.Exists(_tickerListPath))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(_tickerListPath);
                    return ParseMasterTickerList(json, _tickerListPath);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to read master ticker list from {Path}. Falling back to directory crawl.", _tickerListPath);
                }
            }
        }

        if (!Directory.Exists(_baseDataPath))
        {
            return Array.Empty<string>();
        }

        // Fallback: simple disk crawl for existing data files
        var tickers = await Task.Run(() =>
            Directory.GetFiles(_baseDataPath, "*.parquet")
                     .Select(Path.GetFileNameWithoutExtension)
                     .Where(f => !string.IsNullOrWhiteSpace(f))
                     .Select(f => TickerSymbol.Canonicalize(f!))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(x => x)
                     .ToList());

        _logger.LogTrace("Discovered {Count} available tickers via disk crawl in {BasePath}", tickers.Count, _baseDataPath);
        return tickers;
    }

    /// <summary>
    /// Reads the configured master ticker list without ever falling back to a directory crawl.
    /// Fails closed with <see cref="DataUnavailableException"/> when the file cannot be used.
    /// </summary>
    public Task<IReadOnlyList<string>> GetRegisteredTickersAsync()
        => ReadRegisteredTickersAsync(requireVerifiedEntries: false, CancellationToken.None);

    internal Task<IReadOnlyList<string>> GetVerifiedRegisteredTickersAsync(CancellationToken cancellationToken)
        => ReadRegisteredTickersAsync(requireVerifiedEntries: true, cancellationToken);

    private async Task<IReadOnlyList<string>> ReadRegisteredTickersAsync(
        bool requireVerifiedEntries, CancellationToken cancellationToken)
    {
        using (await _dbManager.AcquireLockAsync("GetAvailableTickers", cancellationToken).ConfigureAwait(false))
        {
            if (string.IsNullOrEmpty(_tickerListPath))
            {
                throw new DataUnavailableException("No ticker list is configured.");
            }

            if (!File.Exists(_tickerListPath))
            {
                throw new DataUnavailableException("The ticker list file is missing.");
            }

            try
            {
                var json = await File.ReadAllTextAsync(_tickerListPath, cancellationToken).ConfigureAwait(false);
                return ParseMasterTickerList(json, _tickerListPath, requireVerifiedEntries, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (DataUnavailableException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read master ticker list from {Path}.", _tickerListPath);
                throw new DataUnavailableException("The ticker list could not be read.", ex);
            }
        }
    }

    private IReadOnlyList<string> ParseMasterTickerList(
        string json, string path, bool requireVerifiedEntries = false, CancellationToken cancellationToken = default)
    {
        List<string>? rawList;
        try
        {
            rawList = JsonSerializer.Deserialize<List<string>>(json);
        }
        catch (Exception ex)
        {
            throw new DataUnavailableException("The ticker list could not be read.", ex);
        }

        if (rawList == null)
        {
            throw new DataUnavailableException("The ticker list could not be read.");
        }

        var deduplicatedList = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawList)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryNormalizePlainCanonicalSymbol(raw, out var normalized))
            {
                if (requireVerifiedEntries)
                {
                    throw new DataUnavailableException("The master ticker list contains an invalid registered symbol.");
                }

                if (!string.IsNullOrWhiteSpace(raw))
                {
                    _logger.LogWarning("Ignored unsafe ticker symbol '{Symbol}' in master ticker list.", raw.Trim());
                }

                continue;
            }

            if (requireVerifiedEntries && !TickerSymbol.TryCanonicalizeNonSynthetic(normalized, out _))
            {
                throw new DataUnavailableException("The master ticker list contains an invalid registered symbol.");
            }
            if (seen.Add(normalized))
            {
                deduplicatedList.Add(normalized);
            }
        }

        _logger.LogTrace("Loaded {Count} available tickers from master list: {Path}", deduplicatedList.Count, path);
        return deduplicatedList;
    }

    public async Task AddTickerAsync(string symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return;
        if (!TryNormalizePlainCanonicalSymbol(symbol, out var canonical))
        {
            _logger.LogWarning("Rejected unsafe ticker symbol '{Symbol}' in AddTickerAsync.", symbol);
            throw new ArgumentException($"Ticker symbol '{symbol}' is not a valid plain file name stem.", nameof(symbol));
        }

        // The reserved prefix belongs to imported user series; on the master list the vendor sync would fetch into (and overwrite) the user's file.
        if (UserSeriesSymbolPolicy.IsReserved(canonical))
        {
            _logger.LogWarning("Rejected reserved user-series symbol '{Symbol}' in AddTickerAsync.", canonical);
            throw new ArgumentException($"Ticker symbol '{canonical}' uses the prefix reserved for imported user series.", nameof(symbol));
        }

        await UpdateTickerListAsync(list =>
        {
            if (!list.Contains(canonical, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(canonical);
                return true;
            }
            return false;
        });
    }

    public async Task AddTickersAsync(IEnumerable<string> symbols)
    {
        if (symbols == null) return;

        var normalizedSymbols = new List<string>();
        foreach (var raw in symbols)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!TryNormalizePlainCanonicalSymbol(raw, out var canonical))
            {
                _logger.LogWarning("Ignored unsafe ticker symbol '{Symbol}' in AddTickersAsync.", raw);
                continue;
            }
            if (UserSeriesSymbolPolicy.IsReserved(canonical))
            {
                _logger.LogWarning("Ignored reserved user-series symbol '{Symbol}' in AddTickersAsync.", canonical);
                continue;
            }
            normalizedSymbols.Add(canonical);
        }

        if (normalizedSymbols.Count == 0) return;

        await UpdateTickerListAsync(list =>
        {
            bool added = false;
            foreach (var symbol in normalizedSymbols)
            {
                if (!list.Contains(symbol, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(symbol);
                    added = true;
                }
            }
            return added;
        });
    }

    public async Task RemoveTickerAsync(string symbol) => await RemoveTickersAsync(new[] { symbol });

    public async Task RemoveTickersAsync(IEnumerable<string> symbols)
    {
        if (symbols == null) return;

        var normalizedSymbols = symbols
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => TickerSymbol.Canonicalize(s))
            .ToList();

        if (normalizedSymbols.Count == 0) return;

        await UpdateTickerListAsync(list =>
        {
            bool removed = false;
            foreach (var symbol in normalizedSymbols)
            {
                var item = list.FirstOrDefault(x => x.Equals(symbol, StringComparison.OrdinalIgnoreCase));
                if (item != null)
                {
                    list.Remove(item);
                    removed = true;
                }
            }
            return removed;
        });
    }

    private async Task UpdateTickerListAsync(Func<List<string>, bool> updateAction)
    {
        if (string.IsNullOrEmpty(_tickerListPath))
        {
            _logger.LogWarning("TickerListPath is not configured. Cannot update master ticker list.");
            return;
        }

        using (await _dbManager.AcquireLockAsync("UpdateTickerList"))
        {
            await _resiliencePipeline.ExecuteAsync(async ct =>
            {
                using (await Common.SerializedPathGate.AcquireAsync(_tickerListPath, ct).ConfigureAwait(false))
                {
                    List<string> list;
                    if (File.Exists(_tickerListPath))
                    {
                        using var readStream = Common.AtomicJsonFile.OpenForRead(_tickerListPath);
                        list = await JsonSerializer.DeserializeAsync<List<string>>(readStream, cancellationToken: ct).ConfigureAwait(false)
                               ?? new List<string>();
                    }
                    else
                    {
                        // Fallback to defaults if file missing
                        list = Common.TickerListDefaults.CreateDefaultList();
                        _logger.LogInformation("Master ticker list not found. Initialized with defaults.");
                    }

                    if (updateAction(list))
                    {
                        list = list.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToList();
                        await Common.AtomicJsonFile.SaveAsync(_tickerListPath, list, s_tickerJsonOptions, preserveBackup: true).ConfigureAwait(false);
                        _logger.LogDebug("Master ticker list updated successfully at {Path}", _tickerListPath);
                    }
                }
            });
        }
    }

    public async Task<IReadOnlyList<CandleData>> GetTickersDataAsync(string ticker, TimeFrame timeFrame)
    {
        // For now, we only handle D1 from the Daily folder.
        if (timeFrame != TimeFrame.D1)
        {
            throw new NotSupportedException($"TimeFrame {timeFrame} is not yet supported in ParquetMarketDataProvider.");
        }

        var filePath = ResolveFilePath(_baseDataPath, ticker);
        if (filePath == null)
        {
            _logger.LogDebug("Parquet file not found for ticker: {Ticker}", ticker);
            return Array.Empty<CandleData>();
        }


        var candles = new List<CandleData>();

        using (await _dbManager.AcquireLockAsync("GetTickersData"))
        {
            await _resiliencePipeline.ExecuteAsync(async ct =>
            {
                candles.Clear();
                var sw = Stopwatch.StartNew();
                var connection = _dbManager.GetConnection();

                if (connection is not DbConnection dbConnection)
                {
                    throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
                }

                using var command = dbConnection.CreateCommand();
                command.CommandText = $"SELECT * FROM read_parquet('{FormatDuckDbPath(filePath)}') WHERE close IS NOT NULL AND date IS NOT NULL ORDER BY date ASC";

                // Use true async API and pass CancellationToken
                using var reader = await command.ExecuteReaderAsync(ct);

                int dateIdx = reader.GetOrdinal("date");
                int openIdx = reader.GetOrdinal("open");
                int highIdx = reader.GetOrdinal("high");
                int lowIdx = reader.GetOrdinal("low");
                int closeIdx = reader.GetOrdinal("close");
                int volumeIdx = reader.GetOrdinal("volume");

                while (await reader.ReadAsync(ct))
                {
                    if (reader.IsDBNull(dateIdx) || reader.IsDBNull(closeIdx)) continue;

                    var dt = reader.GetDateTime(dateIdx);
                    var close = Convert.ToDecimal(reader.GetValue(closeIdx));
                    var open = reader.IsDBNull(openIdx) ? close : Convert.ToDecimal(reader.GetValue(openIdx));
                    var high = reader.IsDBNull(highIdx) ? Math.Max(open, close) : Convert.ToDecimal(reader.GetValue(highIdx));
                    var low = reader.IsDBNull(lowIdx) ? Math.Min(open, close) : Convert.ToDecimal(reader.GetValue(lowIdx));
                    var volume = reader.IsDBNull(volumeIdx) ? 0L : Convert.ToInt64(reader.GetValue(volumeIdx));

                    candles.Add(new CandleData(dt, open, high, low, close, volume));
                }
                sw.Stop();
                _logger.LogTrace("Loaded {Count} candles for {Ticker} in {ElapsedMs}ms", candles.Count, ticker, sw.ElapsedMilliseconds);
            });
        }

        var diagnostics = CandleInvariant.DiagnoseSeries(ticker, candles);
        if (diagnostics.HasIssues)
        {
            _logger.LogWarning(
                "OHLCV diagnostic warning for {Symbol} ({TimeFrame}): {InvalidCount} invalid bar(s), {NonMonotonicCount} non-monotonic/duplicate timestamp(s), first at {FirstDate:yyyy-MM-dd} ({Detail}). Rows retained unchanged.",
                ticker,
                timeFrame,
                diagnostics.InvalidBarCount,
                diagnostics.NonMonotonicBarCount,
                diagnostics.FirstInvalidTimestamp,
                diagnostics.FirstViolationDetail ?? string.Empty);
        }

        return candles;
    }

    public async Task<int> DeleteTickerDataFromDateAsync(string symbol, DateTime cutoffDate)
    {
        // This method rewrites and replaces the file, so a symbol that could name a file outside the data folder is refused the same way as a missing file.
        if (!AttestedFileNames.IsPlain(symbol))
        {
            _logger.LogWarning("Cannot delete time series data: the ticker name is not a plain file name");
            return 0;
        }

        var filePath = Path.Combine(_baseDataPath, $"{symbol}.parquet").Replace("\\", "/");

        StorageAuthorityDetection authority = DetectAuthority();
        if (authority.Mode == StorageAuthorityMode.ManagedUnavailable)
        {
            throw new IOException("AuthorityUnavailable: managed storage broker is unavailable.");
        }

        if (authority.Mode == StorageAuthorityMode.ManagedAvailable)
        {
            if (_storageBrokerClient is null)
            {
                throw new IOException("AuthorityUnavailable: storage broker client is not configured.");
            }

            StorageBrokerTransactionResult brokerRes = await _storageBrokerClient.ExecuteClassBOperationAsync(
                new StorageBrokerClassBRequest(
                    StorageBrokerOperationKind.VendorDelete,
                    authority.LogicalRootId ?? _brokerOptions?.LogicalRootId ?? "default",
                    symbol,
                    Guid.NewGuid().ToString("N"),
                    DeleteCutoffDate: cutoffDate.Date)).ConfigureAwait(false);
            if (!brokerRes.Success)
            {
                if (brokerRes.ErrorCode == StorageBrokerErrorCode.AuthorityUnavailable)
                {
                    throw new IOException($"AuthorityUnavailable: {brokerRes.Message}");
                }

                throw new InvalidOperationException($"{brokerRes.ErrorCode}: {brokerRes.Message}");
            }

            InvalidateMetadataCache(symbol);
            return 1;
        }

        if (!File.Exists(filePath))
        {
            _logger.LogWarning("Cannot delete time series data: Parquet file not found for ticker {Ticker}", symbol);
            return 0;
        }

        var cutoff = cutoffDate.Date;
        var tempPath = filePath + ".tmp";

        int deletedRows;
        using (await _dbManager.AcquireLockAsync("DeleteTickerDataFromDate"))
        {
            deletedRows = await _resiliencePipeline.ExecuteAsync(async ct =>
            {
                var connection = _dbManager.GetConnection();
                if (connection is not DbConnection dbConnection)
                {
                    throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
                }

                int deletedCount;
                using (var countCommand = dbConnection.CreateCommand())
                {
                    countCommand.CommandText = $"SELECT COUNT(*) FROM read_parquet('{FormatDuckDbPath(filePath)}') WHERE date >= ?";
                    var countParam = countCommand.CreateParameter();
                    countParam.Value = cutoff;
                    countCommand.Parameters.Add(countParam);
                    var scalar = await ((DbCommand)countCommand).ExecuteScalarAsync(ct);
                    deletedCount = Convert.ToInt32(scalar);
                }

                if (deletedCount == 0)
                {
                    return 0;
                }

                using (var copyCommand = dbConnection.CreateCommand())
                {
                    copyCommand.CommandText = $@"
                        COPY (
                            SELECT * FROM read_parquet('{FormatDuckDbPath(filePath)}')
                            WHERE date < ?
                            ORDER BY date ASC
                        ) TO '{FormatDuckDbPath(tempPath)}' (FORMAT PARQUET)";
                    var copyParam = copyCommand.CreateParameter();
                    copyParam.Value = cutoff;
                    copyCommand.Parameters.Add(copyParam);
                    await ((DbCommand)copyCommand).ExecuteNonQueryAsync(ct);
                }

                // Atomic Safe Write: swap in the rewritten file only after it was fully written.
                if (!File.Exists(tempPath))
                {
                    _logger.LogError("Delete time series data failed: Temporary file was not created for {Ticker}", symbol);
                    return 0;
                }

                if (File.Exists(filePath))
                {
                    File.Replace(tempPath, filePath, null);
                }
                else
                {
                    File.Move(tempPath, filePath);
                }

                _logger.LogInformation("Deleted {Count} time series rows for {Ticker} from {CutoffDate:yyyy-MM-dd} onward.", deletedCount, symbol, cutoff);
                return deletedCount;
            }, CancellationToken.None);
        }

        if (deletedRows > 0 && _quarantineStore is not null)
        {
            await _quarantineStore.ReconcileSymbolAsync(symbol, CancellationToken.None).ConfigureAwait(false);
        }

        return deletedRows;
    }

    public async Task<int> DeleteLatestTickerDataAsync(string symbol, int count)
    {
        if (count <= 0) return 0;
        if (!AttestedFileNames.IsPlain(symbol))
        {
            _logger.LogWarning("Cannot delete latest time series data: Invalid ticker symbol '{Ticker}'", symbol);
            return 0;
        }

        var filePath = Path.Combine(_baseDataPath, $"{symbol}.parquet").Replace("\\", "/");

        StorageAuthorityDetection authority = DetectAuthority();
        if (authority.Mode == StorageAuthorityMode.ManagedUnavailable)
        {
            throw new IOException("AuthorityUnavailable: managed storage broker is unavailable.");
        }

        if (!File.Exists(filePath))
        {
            _logger.LogWarning("Cannot delete latest time series data: Parquet file not found for ticker {Ticker}", symbol);
            return 0;
        }

        DateTime cutoffDate;
        using (await _dbManager.AcquireLockAsync("DeleteLatestTickerData"))
        {
            var connection = _dbManager.GetConnection();
            if (connection is not DbConnection dbConnection)
            {
                throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
            }

            using var cmd = dbConnection.CreateCommand();
            cmd.CommandText = $"SELECT date FROM read_parquet('{FormatDuckDbPath(filePath)}') ORDER BY date DESC LIMIT ?";
            var countParam = cmd.CreateParameter();
            countParam.Value = count;
            cmd.Parameters.Add(countParam);

            var dates = new List<DateTime>();
            using var reader = await ((DbCommand)cmd).ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                dates.Add(reader.GetDateTime(0));
            }

            if (dates.Count == 0) return 0;
            cutoffDate = dates.Min();
        }

        return await DeleteTickerDataFromDateAsync(symbol, cutoffDate);
    }

    public async Task<IReadOnlyList<string>> ScreenAsync(ScreeningCriteria criteria)
    {
        if (criteria == null || criteria.Conditions == null || criteria.Conditions.Count == 0)
        {
            return await GetAvailableTickersAsync();
        }

        using (await _dbManager.AcquireLockAsync("Screen"))
        {
            var sw = Stopwatch.StartNew();
            return await _resiliencePipeline.ExecuteAsync(async ct =>
            {
                var matchedTickers = new List<string>();
                var connection = _dbManager.GetConnection();

                if (connection is not DbConnection dbConnection)
                {
                    throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
                }

                // High-performance batch screening using glob patterns
                var parquetPattern = Path.Combine(_baseDataPath, "*.parquet").Replace("\\", "/");
#pragma warning disable CS0618 // SqlConditionTranslator is retained intentionally for legacy DuckDB batch ScreeningCriteria queries.
                var sql = SqlConditionTranslator.BuildBatchQuery(parquetPattern, criteria);
#pragma warning restore CS0618

                using var command = dbConnection.CreateCommand();
                command.CommandText = sql;

                using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    matchedTickers.Add(reader.GetString(0));
                }

                sw.Stop();
                _logger.LogInformation("Batch screening completed. Matched {Count} tickers in {ElapsedMs}ms", matchedTickers.Count, sw.ElapsedMilliseconds);
                return (IReadOnlyList<string>)matchedTickers;
            }, CancellationToken.None);
        }
    }

    public async Task<IReadOnlyDictionary<string, decimal>> GetLatestPricesAsync(IEnumerable<string> symbols)
    {
        var symbolList = symbols?.ToList() ?? new List<string>();
        if (symbolList.Count == 0) return new Dictionary<string, decimal>();

        var results = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        using (await _dbManager.AcquireLockAsync("GetLatestPrices"))
        {
            var sw = Stopwatch.StartNew();
            await _resiliencePipeline.ExecuteAsync(async ct =>
            {
                results.Clear();
                var connection = _dbManager.GetConnection();
                if (connection is not DbConnection dbConnection)
                {
                    throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
                }

                var targetFiles = symbolList
                    .Where(AttestedFileNames.IsPlain)
                    .Select(s => Path.Combine(_baseDataPath, $"{s}.parquet").Replace("\\", "/"))
                    .Where(f => File.Exists(f))
                    .ToList();

                if (targetFiles.Count == 0)
                {
                    _logger.LogDebug("No parquet files found for the requested symbols.");
                    return;
                }

                var filesListString = string.Join(", ", targetFiles.Select(f => $"'{FormatDuckDbPath(f)}'"));
                var sql = $@"
                    SELECT 
                        replace(regexp_replace(filename, '.*[\\\\/]', ''), '.parquet', '') as ticker,
                        arg_max(close, date) as close
                    FROM read_parquet([{filesListString}], filename=true)
                    WHERE close IS NOT NULL
                    GROUP BY filename";

                using var command = dbConnection.CreateCommand();
                command.CommandText = sql;

                using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    results[reader.GetString(0)] = Convert.ToDecimal(reader.GetValue(1));
                }
            });

            sw.Stop();
            _logger.LogTrace("Fetched latest prices for {Count} symbols in {ElapsedMs}ms", results.Count, sw.ElapsedMilliseconds);
        }

        return results;
    }

    public async Task<TickerMetadata> FetchMetadataFromPythonAsync(string ticker)
    {
        if (!TryNormalizeMetadataSymbol(ticker, out var canonical))
        {
            _logger.LogWarning("Cannot fetch metadata via Python: Invalid ticker symbol '{Ticker}'", ticker);
            return TickerMetadata.Unknown;
        }

        await _metadataSemaphore.WaitAsync();
        try
        {
            var meta = await _pythonService.RunAsync(py =>
            {
                try
                {
                    using var sys = py.Import("sys");
                    var scriptDir = Path.GetDirectoryName(PythonScriptLocator.Resolve("data_provider.py"))
                        ?? throw new DirectoryNotFoundException("Python data provider directory could not be resolved.");

                    // Convert backslashes for Python sys.path
                    scriptDir = scriptDir.Replace("\\", "/");

                    using var pathList = sys.GetAttr("path");
                    bool pathExists = false;
                    foreach (var path in (dynamic)pathList)
                    {
                        if (path.ToString() == scriptDir)
                        {
                            pathExists = true;
                            break;
                        }
                    }
                    if (!pathExists)
                    {
                        using var pyScriptDir = new PyString(scriptDir);
                        pathList.InvokeMethod("append", pyScriptDir);
                    }

                    using var dp = py.Import("data_provider");
                    using var providerClass = dp.GetAttr("StockDataProvider");
                    using var provider = providerClass.Invoke();
                    using var pyTicker = new PyString(canonical);
                    using var result = provider.InvokeMethod("get_ticker_metadata", pyTicker);

                    using (var status = result["status"])
                    {
                        if (status.ToString() != "ok")
                        {
                            return new TickerMetadata(canonical, canonical, "", "", "", "");
                        }
                    }

                    string Normalize(object? val, string fallback = "-")
                    {
                        var s = val?.ToString()?.Trim();
                        if (string.IsNullOrEmpty(s)) return fallback;
                        if (s.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                        {
                            return fallback;
                        }
                        return s;
                    }

                    decimal? GetDecimal(string key)
                    {
                        try
                        {
                            using var val = result[key];
                            if (val == null) return null;
                            var s = val.ToString()?.Trim();
                            if (string.IsNullOrEmpty(s) || s.Equals("N/A", StringComparison.OrdinalIgnoreCase) || s.Equals("None", StringComparison.OrdinalIgnoreCase)) return null;
                            return ParseInvariantDecimal(s);
                        }
                        catch
                        {
                            return null;
                        }
                    }

                    decimal? GetPercent(string key)
                    {
                        var d = GetDecimal(key);
                        return d.HasValue ? d.Value * 100m : null;
                    }

                    long? GetLong(string key)
                    {
                        try
                        {
                            using var val = result[key];
                            if (val == null) return null;
                            var s = val.ToString()?.Trim();
                            if (string.IsNullOrEmpty(s) || s.Equals("N/A", StringComparison.OrdinalIgnoreCase) || s.Equals("None", StringComparison.OrdinalIgnoreCase)) return null;
                            return Convert.ToInt64(s);
                        }
                        catch
                        {
                            return null;
                        }
                    }

                    string? GetString(string key)
                    {
                        using var val = result[key];
                        if (val == null) return null;
                        var s = val.ToString()?.Trim();
                        if (string.IsNullOrEmpty(s) || s.Equals("N/A", StringComparison.OrdinalIgnoreCase) || s.Equals("None", StringComparison.OrdinalIgnoreCase)) return null;
                        return s;
                    }

                    using var shortName = result["shortName"];
                    using var longName = result["longName"];
                    using var country = result["country"];
                    using var sector = result["sector"];
                    using var industry = result["industry"];
                    using var currency = result["currency"];
                    using var currentPrice = result["currentPrice"];
                    using var lastClose = result["lastClose"];

                    var rawMeta = new TickerMetadata(
                        Normalize(shortName, canonical),
                        Normalize(longName, canonical),
                        Normalize(country),
                        Normalize(sector),
                        Normalize(industry),
                        Normalize(currency, "USD"),
                        currentPrice != null && currentPrice.ToString() != "None" ? (decimal?)ParseInvariantDecimal(currentPrice.ToString()) : null,
                        lastClose != null && lastClose.ToString() != "None" ? (decimal?)ParseInvariantDecimal(lastClose.ToString()) : null
                    )
                    {
                        ReturnOnEquity = GetPercent("returnOnEquity"),
                        ReturnOnAssets = GetPercent("returnOnAssets"),
                        GrossMargins = GetPercent("grossMargins"),
                        OperatingMargins = GetPercent("operatingMargins"),
                        ProfitMargins = GetPercent("profitMargins"),
                        CurrentRatio = GetDecimal("currentRatio"),
                        DebtToEquity = GetDecimal("debtToEquity"),
                        Ebitda = GetDecimal("ebitda"),
                        FreeCashflow = GetDecimal("freeCashflow"),
                        OperatingCashflow = GetDecimal("operatingCashflow"),
                        TrailingPE = GetDecimal("trailingPE"),
                        ForwardPE = GetDecimal("forwardPE"),
                        PriceToBook = GetDecimal("priceToBook"),
                        TrailingEps = GetDecimal("trailingEps"),
                        ForwardEps = GetDecimal("forwardEps"),
                        BookValue = GetDecimal("bookValue"),
                        SharesOutstanding = GetDecimal("sharesOutstanding"),
                        FloatShares = GetDecimal("floatShares"),
                        ShortRatio = GetDecimal("shortRatio"),
                        ShortPercentOfFloat = GetPercent("shortPercentOfFloat"),
                        HeldPercentInsiders = GetPercent("heldPercentInsiders"),
                        HeldPercentInstitutions = GetPercent("heldPercentInstitutions"),
                        LongBusinessSummary = GetString("longBusinessSummary"),
                        FullTimeEmployees = GetLong("fullTimeEmployees"),
                        FiftyTwoWeekHigh = GetDecimal("fiftyTwoWeekHigh"),
                        FiftyTwoWeekLow = GetDecimal("fiftyTwoWeekLow"),
                        RevenueGrowth = GetPercent("revenueGrowth"),
                        EarningsGrowth = GetPercent("earningsGrowth"),
                        EnterpriseValue = GetDecimal("enterpriseValue"),
                        EnterpriseToEbitda = GetDecimal("enterpriseToEbitda"),
                        Beta = GetDecimal("beta"),
                        PayoutRatio = GetPercent("payoutRatio"),
                        DividendRate = GetDecimal("dividendRate"),
                        DividendYield = GetPercent("dividendYield"),
                        TotalDebt = GetDecimal("totalDebt"),
                        TotalCash = GetDecimal("totalCash"),
                        TotalRevenue = GetDecimal("totalRevenue"),
                        MarketCap = GetDecimal("marketCap"),
                        QuoteType = GetString("quoteType"),
                        ExchangeTimezoneName = GetString("exchangeTimezoneName"),
                        GmtOffSetMilliseconds = GetLong("gmtOffSetMilliseconds"),
                        ExDividendDate = GetLong("exDividendDate"),
                        LastFiscalYearEnd = GetLong("lastFiscalYearEnd"),
                        MostRecentQuarter = GetLong("mostRecentQuarter"),
                        TargetHighPrice = GetDecimal("targetHighPrice"),
                        TargetLowPrice = GetDecimal("targetLowPrice"),
                        TargetMeanPrice = GetDecimal("targetMeanPrice"),
                        TargetMedianPrice = GetDecimal("targetMedianPrice"),
                        RecommendationKey = GetString("recommendationKey"),
                        RecommendationMean = GetDecimal("recommendationMean"),
                        NumberOfAnalystOpinions = GetLong("numberOfAnalystOpinions"),
                        MetadataLastUpdated = DateTime.UtcNow
                    };

                    return FundamentalsCalculator.CalculateDerived(rawMeta);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to fetch metadata for {Ticker} via Python", canonical);
                    return TickerMetadata.Unknown;
                }
            });

            // Persist successful fetch results
            if (!string.IsNullOrEmpty(meta.ShortName))
            {
                await SaveMetadataToDiskAsync(canonical, meta);
            }
            else
            {
                _metadataCache[canonical] = (meta, DateTime.UtcNow);
            }

            return meta;
        }
        finally
        {
            _metadataSemaphore.Release();
        }
    }

    public Task SaveStrategyMetadataAsync(string ticker, decimal? longVal, decimal? exitLong, decimal? stopLossLong, decimal? shortVal, decimal? exitShort, decimal? stopLossShort, string? notes,
        bool? isLong = null, bool? isTPLong = null, bool? isSLLong = null, bool? isShort = null, bool? isTPShort = null, bool? isSLShort = null, string? reminder = null)
        => SaveStrategyFieldsAsync(ticker, longVal, exitLong, stopLossLong, shortVal, exitShort, stopLossShort, notes,
            isLong, isTPLong, isSLLong, isShort, isTPShort, isSLShort, reminder, notesOnly: false);

    internal Task SaveNotesOnlyAsync(string ticker, string? notes)
        => SaveStrategyFieldsAsync(ticker, null, null, null, null, null, null, notes,
            null, null, null, null, null, null, null, notesOnly: true);

    private async Task SaveStrategyFieldsAsync(string ticker, decimal? longVal, decimal? exitLong, decimal? stopLossLong,
        decimal? shortVal, decimal? exitShort, decimal? stopLossShort, string? notes, bool? isLong, bool? isTPLong,
        bool? isSLLong, bool? isShort, bool? isTPShort, bool? isSLShort, string? reminder, bool notesOnly)
    {
        if (!TryNormalizeMetadataSymbol(ticker, out var canonical))
        {
            _logger.LogWarning("Cannot save strategy metadata: Invalid ticker symbol '{Ticker}'", ticker);
            throw new ArgumentException($"Invalid ticker symbol '{ticker}'.", nameof(ticker));
        }

        var finalPath = GetCanonicalMetadataFilePath(canonical);
        using var gate = await Common.SerializedPathGate.AcquireAsync(finalPath);

        var source = ResolveExistingMetadataSourcePath(canonical, finalPath);
        if (source != null && (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Refusing to replace linked metadata for {canonical}.");
        var loadResult = source is null ? new MetadataDiskLoad(TickerMetadata.Unknown, false)
            : await TryLoadMetadataFromDiskAsync(canonical, source);
        if (loadResult.ReadFailed)
        {
            _logger.LogError("Aborting SaveStrategyMetadataAsync for {Ticker}: Disk read failed and overwriting would destroy existing metadata.", canonical);
            throw new InvalidOperationException($"Cannot save strategy metadata for {canonical} because loading existing metadata failed.");
        }
        var existing = loadResult.Meta;
        var updated = notesOnly ? existing with { Notes = notes } : existing with
        {
            Long = longVal,
            ExitLong = exitLong,
            StopLossLong = stopLossLong,
            Short = shortVal,
            ExitShort = exitShort,
            StopLossShort = stopLossShort,
            Notes = notes,
            Reminder = reminder,
            EntryPrice = longVal,
            TargetPrice = exitLong,
            StopLoss = stopLossLong,
            IsLong = isLong ?? existing.IsLong,
            IsTPLong = isTPLong ?? existing.IsTPLong,
            IsSLLong = isSLLong ?? existing.IsSLLong,
            IsShort = isShort ?? existing.IsShort,
            IsTPShort = isTPShort ?? existing.IsTPShort,
            IsSLShort = isSLShort ?? existing.IsSLShort
        };
        var changes = new Dictionary<string, StrategyField>(StringComparer.OrdinalIgnoreCase);
        void Change<T>(string column, T before, T after, string sqlType, string? mirror = null)
        {
            if (EqualityComparer<T>.Default.Equals(before, after)) return;
            changes[column] = new(after, sqlType, mirror);
        }

        Change(ColNotes, existing.Notes, updated.Notes, "VARCHAR");
        if (!notesOnly)
        {
            Change(ColLongPrice, existing.Long, updated.Long, "DOUBLE", ColEntryPrice);
            Change(ColExitLong, existing.ExitLong, updated.ExitLong, "DOUBLE", ColTargetPrice);
            Change(ColStopLossLong, existing.StopLossLong, updated.StopLossLong, "DOUBLE", ColStopLoss);
            Change(ColShortPrice, existing.Short, updated.Short, "DOUBLE");
            Change(ColExitShort, existing.ExitShort, updated.ExitShort, "DOUBLE");
            Change(ColStopLossShort, existing.StopLossShort, updated.StopLossShort, "DOUBLE");
            Change(ColReminder, existing.Reminder, updated.Reminder, "VARCHAR");
            Change(ColIsLong, existing.IsLong, updated.IsLong, "BOOLEAN");
            Change(ColIsTPLong, existing.IsTPLong, updated.IsTPLong, "BOOLEAN");
            Change(ColIsSLLong, existing.IsSLLong, updated.IsSLLong, "BOOLEAN");
            Change(ColIsShort, existing.IsShort, updated.IsShort, "BOOLEAN");
            Change(ColIsTPShort, existing.IsTPShort, updated.IsTPShort, "BOOLEAN");
            Change(ColIsSLShort, existing.IsSLShort, updated.IsSLShort, "BOOLEAN");
        }
        if (changes.Count == 0) return; // No creation, replacement, timestamp update or alias cleanup.
        if (source is null)
            await SaveMetadataToDiskUnlockedAsync(canonical, updated, updateTagCache: true);
        else
            await WriteMetadataFileUnlockedAsync(canonical, updated, true, updated.Tag, source, changes);
    }

    public async Task SaveStrategyMetadataAsync(string ticker, decimal? entryPrice, decimal? targetPrice, decimal? stopLoss, string? notes)
    {
        await SaveStrategyMetadataAsync(ticker, entryPrice, targetPrice, stopLoss, null, null, null, notes);
    }

    public async Task<string?> EditTagAsync(string symbol, MetadataTagEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (!TryNormalizeMetadataSymbol(symbol, out var canonical)) throw new ArgumentException("Invalid metadata symbol.", nameof(symbol));
        Common.DataStorageGuard.ThrowIfReadOnly(_dataStorageState, nameof(EditTagAsync));

        // The shared path gate excludes every metadata writer; its semaphore does not promise FIFO.
        Task preceding;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_tagWriteTails)
        {
            preceding = _tagWriteTails.GetValueOrDefault(canonical, Task.CompletedTask);
            _tagWriteTails[canonical] = done.Task;
        }
        try
        {
            await preceding.ConfigureAwait(false);
            var path = GetCanonicalMetadataFilePath(canonical);
            using var gate = await Common.SerializedPathGate.AcquireAsync(path).ConfigureAwait(false);
            Common.DataStorageGuard.ThrowIfReadOnly(_dataStorageState, nameof(EditTagAsync));
            var source = ResolveTagSource(canonical, path);
            string? old = await ReadPhysicalTagAsync(source).ConfigureAwait(false);
            string? next = edit.Apply(old);
            if (!string.Equals(old ?? "", next ?? "", StringComparison.Ordinal))
            {
                if (source is null)
                    await SaveMetadataToDiskUnlockedAsync(canonical, TickerMetadata.Unknown with { Tag = next }, true, checkedTagCommit: true);
                else
                    await WriteMetadataFileUnlockedAsync(canonical, TickerMetadata.Unknown, true, next, source,
                        new(StringComparer.OrdinalIgnoreCase) { [ColTag] = new(next, "VARCHAR", null) }, checkedTagCommit: true);
            }
            // Also reconcile an obsolete cache when the physical row was already correct.
            if (string.IsNullOrEmpty(next)) _userTags.TryRemove(canonical, out _);
            else _userTags[canonical] = next;
            _metadataCache.TryRemove(canonical, out _);
            return next;
        }
        finally
        {
            lock (_tagWriteTails)
            {
                if (ReferenceEquals(_tagWriteTails[canonical], done.Task)) _tagWriteTails.Remove(canonical);
                done.SetResult();
            }
        }
    }

    public async Task<string?> ReadStoredTagAsync(string symbol)
    {
        if (!TryNormalizeMetadataSymbol(symbol, out var canonical)) throw new ArgumentException("Invalid metadata symbol.", nameof(symbol));
        var path = GetCanonicalMetadataFilePath(canonical);
        using var gate = await Common.SerializedPathGate.AcquireAsync(path).ConfigureAwait(false);
        return await ReadPhysicalTagAsync(ResolveTagSource(canonical, path)).ConfigureAwait(false);
    }

    private string? ResolveTagSource(string canonical, string path)
    {
        static bool IsFile(string candidate)
        {
            try
            {
                if ((File.GetAttributes(candidate) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new IOException("Metadata is not a regular file.");
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }
        if (IsFile(path)) return path;
        if (!canonical.Contains('-')) return null;
        var alias = Path.Combine(_metadataPath, canonical.Replace('-', '.') + ReinforcementLearning.RlLocalParquetReader.MetadataFileSuffix);
        return IsFile(alias) ? alias : null;
    }

    private async Task<string?> ReadPhysicalTagAsync(string? source)
    {
        if (source is null) return null;
        using var guard = await _dbManager.AcquireLockAsync("ReadMetadataTag");
        var connection = _dbManager.GetConnection();
        using var cmd = connection.CreateCommand();
        string path = FormatDuckDbPath(source);
        // read_parquet can disambiguate names. Check physical top-level names before any projection.
        cmd.CommandText = $"SELECT name, num_children FROM parquet_schema('{path}')";
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var schema = cmd.ExecuteReader())
        {
            if (!schema.Read()) throw new InvalidDataException("Missing metadata schema.");
            int descendants = 0;
            while (schema.Read())
            {
                if (descendants == 0)
                {
                    if (!columns.Add(schema.GetString(0))) throw new InvalidDataException("Ambiguous metadata column.");
                }
                else descendants--;
                if (!schema.IsDBNull(1)) descendants = checked(descendants + Convert.ToInt32(schema.GetValue(1)));
            }
        }
        var tag = columns.Contains(ColTag) ? $"CAST({FormatDuckDbIdentifier(ColTag)} AS VARCHAR)" : "NULL::VARCHAR";
        cmd.CommandText = $"SELECT {tag} FROM read_parquet('{path}') LIMIT 2";
        using var row = cmd.ExecuteReader();
        if (!row.Read()) throw new InvalidDataException("Expected one metadata row, found none.");
        string? value = row.IsDBNull(0) ? null : row.GetString(0);
        if (row.Read()) throw new InvalidDataException("Expected exactly one metadata row.");
        return value;
    }

    public async Task SaveMetadataAsync(string ticker, TickerMetadata meta)
    {
        if (!TryNormalizeMetadataSymbol(ticker, out var canonical))
        {
            _logger.LogWarning("Cannot save metadata: Invalid ticker symbol '{Ticker}'", ticker);
            return;
        }

        var finalPath = GetCanonicalMetadataFilePath(canonical);
        using var gate = await Common.SerializedPathGate.AcquireAsync(finalPath);
        await SaveMetadataToDiskUnlockedAsync(canonical, meta, updateTagCache: true);
    }

    private string GetCanonicalMetadataFilePath(string canonical) =>
        Path.Combine(_metadataPath, $"{canonical}{ReinforcementLearning.RlLocalParquetReader.MetadataFileSuffix}");

    private async Task SaveMetadataToDiskAsync(string ticker, TickerMetadata meta)
    {
        if (!TryNormalizeMetadataSymbol(ticker, out var canonical))
        {
            _logger.LogWarning("Cannot save metadata to disk: Invalid ticker symbol '{Ticker}'", ticker);
            return;
        }

        var finalPath = GetCanonicalMetadataFilePath(canonical);
        using var gate = await Common.SerializedPathGate.AcquireAsync(finalPath);
        await SaveMetadataToDiskUnlockedAsync(canonical, meta, updateTagCache: false);
    }

    private async Task SaveMetadataToDiskUnlockedAsync(string canonical, TickerMetadata meta, bool updateTagCache, bool checkedTagCommit = false)
    {
        string? explicitTag = meta.Tag;
        if (explicitTag == null)
        {
            if (_userTags.TryGetValue(canonical, out var userTag) && !string.IsNullOrEmpty(userTag))
            {
                meta = meta with { Tag = userTag };
            }
            else if (_metadataCache.TryGetValue(canonical, out var cached) && !string.IsNullOrEmpty(cached.Meta.Tag))
            {
                meta = meta with { Tag = cached.Meta.Tag };
            }
        }

        var strategy = UserStrategyMetadataRepository.Instance.GetCachedStrategy(canonical);
        if (strategy != null)
        {
            meta = meta with
            {
                Long = meta.Long ?? strategy.Long,
                ExitLong = meta.ExitLong ?? strategy.ExitLong,
                StopLossLong = meta.StopLossLong ?? strategy.StopLossLong,
                Short = meta.Short ?? strategy.Short,
                ExitShort = meta.ExitShort ?? strategy.ExitShort,
                StopLossShort = meta.StopLossShort ?? strategy.StopLossShort,
                Notes = meta.Notes ?? strategy.Notes,
                Reminder = meta.Reminder ?? strategy.Reminder,
                EntryPrice = meta.EntryPrice ?? strategy.EntryPrice,
                TargetPrice = meta.TargetPrice ?? strategy.TargetPrice,
                StopLoss = meta.StopLoss ?? strategy.StopLoss,
                IsLong = meta.IsLong ?? strategy.IsLong,
                IsTPLong = meta.IsTPLong ?? strategy.IsTPLong,
                IsSLLong = meta.IsSLLong ?? strategy.IsSLLong,
                IsShort = meta.IsShort ?? strategy.IsShort,
                IsTPShort = meta.IsTPShort ?? strategy.IsTPShort,
                IsSLShort = meta.IsSLShort ?? strategy.IsSLShort
            };
        }

        await WriteMetadataFileUnlockedAsync(canonical, meta, updateTagCache, explicitTag, null, null, checkedTagCommit);
    }

    private readonly record struct StrategyField(object? Value, string SqlType, string? Mirror);

    private async Task WriteMetadataFileUnlockedAsync(string canonical, TickerMetadata meta, bool updateTagCache,
        string? explicitTag, string? partialSource, Dictionary<string, StrategyField>? changes, bool checkedTagCommit = false)
    {
        if (!Directory.Exists(_metadataPath))
        {
            try { Directory.CreateDirectory(_metadataPath); } catch { /* Ignore creation errors, will fail on save */ }
        }
        var finalPath = GetCanonicalMetadataFilePath(canonical);
        var tempPath = $"{finalPath}.{Guid.NewGuid():N}.tmp";
        var duckDbPath = tempPath.Replace("\\", "/");

        try
        {
            using (await _dbManager.AcquireLockAsync("SaveMetadataToDisk"))
            {
                var connection = _dbManager.GetConnection();
                using var command = connection.CreateCommand();
                if (changes is not null && partialSource is not null)
                {
                    if (!await ConfigureStrategyCopyAsync(connection, command, partialSource, tempPath, changes))
                        return; // All remaining differences are equal in the persisted representation.
                }
                else
                {
                    var source = checkedTagCommit ? ResolveTagSource(canonical, finalPath) : ResolveExistingMetadataSourcePath(canonical, finalPath);
                    if (checkedTagCommit && source is not null) throw new IOException("Metadata appeared before first tag publication.");
                    await EnsureSupportedMetadataVersionForOverwriteAsync(connection, source);
                    var unknown = source is null ? Array.Empty<string>() : await ReadSourceColumnsAsync(connection, source, true);
                    command.CommandText = BuildMetadataCopySql(duckDbPath, source, unknown);
                    BindFullMetadataRow(command, meta);
                }

                if (command is DbCommand dbCommand)
                {
                    await dbCommand.ExecuteNonQueryAsync();
                }
                else
                {
                    command.ExecuteNonQuery();
                }

                // Atomic Swap with Verification
                var tempInfo = new FileInfo(tempPath);
                if (tempInfo.Exists && tempInfo.Length > 0)
                {
                    bool replace = checkedTagCommit
                        ? string.Equals(partialSource, finalPath, Common.PathDiscovery.PathComparison)
                        : File.Exists(finalPath);
                    if (replace)
                    {
                        File.Replace(tempPath, finalPath, null);
                    }
                    else
                    {
                        File.Move(tempPath, finalPath);
                    }

                    if (checkedTagCommit && string.IsNullOrEmpty(explicitTag)) _userTags.TryRemove(canonical, out _);
                    else if (updateTagCache || !string.IsNullOrEmpty(explicitTag))
                    {
                        if (explicitTag != null)
                        {
                            _userTags[canonical] = explicitTag;
                        }
                    }
                    if (changes is null) _metadataCache[canonical] = (meta, DateTime.UtcNow);
                    else _metadataCache.TryRemove(canonical, out _); // Reload the actual column types and legacy aliases.

                    _logger.LogTrace("Saved metadata for {Ticker} to disk.", canonical);

                    // Post-commit cleanup only: remove superseded dot-alias file once the canonical file is safely committed.
                    if (canonical.Contains('-') && (!checkedTagCommit || partialSource is not null))
                    {
                        var dotAliasPath = Path.Combine(
                            _metadataPath,
                            $"{canonical.Replace('-', '.')}{ReinforcementLearning.RlLocalParquetReader.MetadataFileSuffix}");
                        if (File.Exists(dotAliasPath) &&
                            !string.Equals(Path.GetFullPath(dotAliasPath), Path.GetFullPath(finalPath), Common.PathDiscovery.PathComparison))
                        {
                            Common.BestEffortFile.TryDelete(dotAliasPath);
                        }
                    }

                    _metadataSearchSnapshotInvalidator?.Invalidate();
                }
                else
                {
                    if (checkedTagCommit) throw new IOException("Metadata output is missing or empty.");
                    _logger.LogWarning("Metadata save failed: Temporary file is missing or empty for {Ticker} at {Path}", canonical, tempPath);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save metadata to disk for {Ticker}", canonical);
            if (checkedTagCommit) throw;
        }
        finally
        {
            Common.BestEffortFile.TryDelete(tempPath);
        }
    }

    private static void BindFullMetadataRow(IDbCommand command, TickerMetadata meta)
    {
        void AddParam(object? value)
        {
            var p = command.CreateParameter();
            p.Value = value ?? DBNull.Value;
            command.Parameters.Add(p);
        }

        AddParam(meta.ShortName);
        AddParam(meta.LongName);
        AddParam(meta.Region);
        AddParam(meta.Sector);
        AddParam(meta.Industry);
        AddParam(meta.Currency);
        AddParam(meta.CurrentPrice);
        AddParam(meta.LastClose);
        AddParam(meta.ReturnOnEquity);
        AddParam(meta.ReturnOnAssets);
        AddParam(meta.GrossMargins);
        AddParam(meta.OperatingMargins);
        AddParam(meta.ProfitMargins);
        AddParam(meta.CurrentRatio);
        AddParam(meta.DebtToEquity);
        AddParam(meta.Ebitda);
        AddParam(meta.FreeCashflow);
        AddParam(meta.OperatingCashflow);
        AddParam(meta.TrailingPE);
        AddParam(meta.ForwardPE);
        AddParam(meta.PriceToBook);
        AddParam(meta.TrailingEps);
        AddParam(meta.ForwardEps);
        AddParam(meta.BookValue);
        AddParam(meta.SharesOutstanding);
        AddParam(meta.FloatShares);
        AddParam(meta.ShortRatio);
        AddParam(meta.ShortPercentOfFloat);
        AddParam(meta.HeldPercentInsiders);
        AddParam(meta.HeldPercentInstitutions);
        AddParam(meta.LongBusinessSummary);
        AddParam(meta.FullTimeEmployees);
        AddParam(meta.FiftyTwoWeekHigh);
        AddParam(meta.FiftyTwoWeekLow);
        AddParam(meta.RevenueGrowth);
        AddParam(meta.EarningsGrowth);
        AddParam(meta.EnterpriseValue);
        AddParam(meta.EnterpriseToEbitda);
        AddParam(meta.Beta);
        AddParam(meta.PayoutRatio);
        AddParam(meta.DividendRate);
        AddParam(meta.DividendYield);
        AddParam(meta.TotalDebt);
        AddParam(meta.TotalCash);
        AddParam(meta.TotalRevenue);
        AddParam(meta.MarketCap);
        AddParam(meta.PbrCalculated);
        AddParam(meta.DividendYieldCalculated);
        AddParam(meta.EarningsYield);
        AddParam(meta.FcfYield);
        AddParam(meta.FcfMargin);
        AddParam(meta.NetDebt);
        AddParam(meta.NetDebtToEbitda);
        AddParam(meta.DividendCoverage);
        AddParam(meta.PctFromFiftyTwoWeekHigh);
        AddParam(meta.FloatRatio);
        AddParam(meta.MarketCapPerEmployee);
        AddParam(meta.PegRatio);
        AddParam(meta.OperatingCashFlowYield);
        AddParam(meta.NetCashRatio);
        AddParam(meta.PriceToSalesTrailing12Months);
        AddParam(meta.EnterpriseToRevenue);
        AddParam(meta.EbitdaMargins);
        AddParam(meta.QuickRatio);
        AddParam(meta.AverageVolume);
        AddParam(meta.PriceToCashFlowRatio);
        AddParam(meta.NetDebtEquityRatio);
        AddParam(meta.FiftyTwoWeekRangePosition);
        AddParam(meta.DailyTurnoverRate);
        AddParam(meta.AverageTurnoverRate);
        AddParam(meta.DailyFloatShareTurnoverRatio);
        AddParam(meta.AverageFloatTurnover);
        AddParam(meta.QuoteType);
        AddParam(meta.ExchangeTimezoneName);
        AddParam(meta.GmtOffSetMilliseconds);
        AddParam(meta.ExDividendDate);
        AddParam(meta.LastFiscalYearEnd);
        AddParam(meta.MostRecentQuarter);
        AddParam(meta.TargetHighPrice);
        AddParam(meta.TargetLowPrice);
        AddParam(meta.TargetMeanPrice);
        AddParam(meta.TargetMedianPrice);
        AddParam(meta.RecommendationKey);
        AddParam(meta.RecommendationMean);
        AddParam(meta.NumberOfAnalystOpinions);
        AddParam(meta.MetadataLastUpdated);
        AddParam(meta.Tag);
        AddParam(meta.Long);
        AddParam(meta.ExitLong);
        AddParam(meta.StopLossLong);
        AddParam(meta.Short);
        AddParam(meta.ExitShort);
        AddParam(meta.StopLossShort);
        AddParam(meta.EntryPrice ?? meta.Long);
        AddParam(meta.TargetPrice ?? meta.ExitLong);
        AddParam(meta.StopLoss ?? meta.StopLossLong);
        AddParam(meta.Notes);
        AddParam(meta.Reminder);
        AddParam(meta.IsLong);
        AddParam(meta.IsTPLong);
        AddParam(meta.IsSLLong);
        AddParam(meta.IsShort);
        AddParam(meta.IsTPShort);
        AddParam(meta.IsSLShort);
        AddParam(2L); // Version 2: Real Percentage Scale Storage
    }

    // Keep untouched columns in DuckDB, including native Parquet types, NULLs and absent fields.
    private static async Task<bool> ConfigureStrategyCopyAsync(IDbConnection connection, IDbCommand command,
        string source, string destination, Dictionary<string, StrategyField> changes)
    {
        var columns = await ReadSourceColumnsAsync(connection, source, false);
        var names = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
        string from = $"(SELECT 1) AS seed LEFT JOIN (SELECT * FROM read_parquet('{FormatDuckDbPath(source)}') LIMIT 1) AS old ON TRUE";
        static string Ref(string name) => "old." + FormatDuckDbIdentifier(name);
        static void Bind(IDbCommand cmd, object? value)
        {
            var parameter = cmd.CreateParameter();
            parameter.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(parameter);
        }

        // Readback converts persisted DOUBLE to decimal. Do not rewrite a value on a repeat call
        // merely because the caller supplied more decimal digits than the storage type can represent.
        using var compare = connection.CreateCommand();
        var comparisons = new List<string>(changes.Count);
        void Compare(string expression, StrategyField field)
        {
            comparisons.Add($"{expression} IS DISTINCT FROM CAST(? AS {field.SqlType})");
            Bind(compare, field.Value);
        }

        foreach (var (key, field) in changes)
        {
            string stored = names.Contains(key) ? Ref(key) : "NULL";
            if (field.Mirror is null)
            {
                Compare(key == ColTag ? $"CAST({stored} AS VARCHAR)" : stored, field);
                continue;
            }

            // First decide whether the effective strategy actually changed. Only then
            // synchronize physical columns whose values differ; preserve equal types and NULLs.
            string mirror = names.Contains(field.Mirror) ? Ref(field.Mirror) : "NULL";
            Compare($"COALESCE({stored}, {mirror})", field);
            Compare(stored, field);
            Compare(mirror, field);
        }
        compare.CommandText = $"SELECT {string.Join(", ", comparisons)} FROM {from}";
        var edits = new Dictionary<string, StrategyField>(StringComparer.OrdinalIgnoreCase);
        using (var reader = compare is DbCommand comparison ? await comparison.ExecuteReaderAsync() : compare.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidDataException("Cannot compare the stored metadata row.");
            int i = 0;
            foreach (var (key, field) in changes)
            {
                bool changed = reader.GetBoolean(i++);
                if (field.Mirror is null)
                {
                    if (changed) edits.Add(key, field);
                    continue;
                }

                bool primaryChanged = reader.GetBoolean(i++);
                bool mirrorChanged = reader.GetBoolean(i++);
                if (changed && primaryChanged) edits.Add(key, field);
                if (changed && mirrorChanged) edits.Add(field.Mirror, field);
            }
        }
        if (edits.Count == 0) return false;
        var projection = new List<string>();
        foreach (string name in columns.Concat(edits.Keys.Where(k => !names.Contains(k))))
        {
            if (!edits.TryGetValue(name, out var edit)) { projection.Add(Ref(name)); continue; }
            projection.Add($"CAST(? AS {edit.SqlType}) AS {FormatDuckDbIdentifier(name)}");
            Bind(command, edit.Value);
        }
        command.CommandText = $"COPY (SELECT {string.Join(", ", projection)} FROM {from}) TO '{FormatDuckDbPath(destination)}' (FORMAT PARQUET)";
        return true;
    }

    public async ValueTask<TickerMetadata> GetMetadataAsync(string ticker)
    {
        if (!TryNormalizeMetadataSymbol(ticker, out var canonical)) return TickerMetadata.Unknown;

        // 1. Memory Check
        if (_metadataCache.TryGetValue(canonical, out var cached))
        {
            // Simple TTL: 24h for valid data, 1m for empty/error/fallback results
            var isFallback = string.IsNullOrEmpty(cached.Meta.ShortName) || cached.Meta.ShortName.Equals(canonical, StringComparison.OrdinalIgnoreCase);
            var ttl = isFallback ? TimeSpan.FromMinutes(1) : TimeSpan.FromHours(24);
            if (DateTime.UtcNow - cached.Timestamp < ttl)
            {
                var result = cached.Meta;
                if (string.IsNullOrEmpty(result.Tag) && _userTags.TryGetValue(canonical, out var uTag) && !string.IsNullOrEmpty(uTag))
                {
                    result = result with { Tag = uTag };
                }
                return result;
            }
        }

        // Cache misses hold the same path gate through physical read AND cache publication. A reader
        // that started before a tag clear cannot publish its stale tag after the writer invalidates it.
        using var readGate = await Common.SerializedPathGate.AcquireAsync(GetCanonicalMetadataFilePath(canonical));
        var diskMeta = await LoadMetadataFromDiskAsync(canonical);
        if (_userTags.TryGetValue(canonical, out var userTag) && !string.IsNullOrEmpty(userTag))
        {
            diskMeta = diskMeta with { Tag = userTag };
        }
        else if (_metadataCache.TryGetValue(canonical, out var prevCached) && !string.IsNullOrEmpty(prevCached.Meta.Tag) && string.IsNullOrEmpty(diskMeta.Tag))
        {
            diskMeta = diskMeta with { Tag = prevCached.Meta.Tag };
        }

        if (!string.IsNullOrEmpty(diskMeta.ShortName))
        {
            _metadataCache[canonical] = (diskMeta, DateTime.UtcNow);
            return diskMeta;
        }

        // 3. User-Triggered Throttled Python Fetch
        // NOTE: We no longer auto-fetch here as per user constraint.
        // Python fetch is ONLY triggered via manual Sync calls that write back to disk.
        var fallbackMeta = new TickerMetadata(canonical, canonical, "", "Unknown", "Unknown", "");
        if (!string.IsNullOrEmpty(diskMeta.Tag))
        {
            fallbackMeta = fallbackMeta with { Tag = diskMeta.Tag };
        }
        else if (_userTags.TryGetValue(canonical, out var uTagFallback) && !string.IsNullOrEmpty(uTagFallback))
        {
            fallbackMeta = fallbackMeta with { Tag = uTagFallback };
        }
        _metadataCache[canonical] = (fallbackMeta, DateTime.UtcNow);
        return fallbackMeta;
    }

    private async Task<TickerMetadata> LoadMetadataFromDiskAsync(string ticker)
        => (await TryLoadMetadataFromDiskAsync(ticker)).Meta;

    /// <summary>
    /// Reads <c>{ticker}.meta.parquet</c> and, when it holds strategy data, registers that data with
    /// <see cref="UserStrategyMetadataRepository"/> (the single place a persisted strategy enters the in-memory cache).
    /// Result: a missing file or a file without a row is "no stored data" (<see cref="MetadataDiskLoad.ReadFailed"/> false);
    /// an exception while reading is a FAILED read (<see cref="MetadataDiskLoad.ReadFailed"/> true, Meta = Unknown), which a
    /// caller that is about to write must not mistake for "no stored data".
    /// </summary>
    /// <remarks>Public entry point for read-modify-write callers: unlike <see cref="GetMetadataAsync"/> it has no side
    /// effects on the metadata cache, the user-tag store or the file.</remarks>
    public async Task<MetadataDiskLoad> TryLoadStoredMetadataAsync(string ticker)
        => string.IsNullOrWhiteSpace(ticker)
            ? new MetadataDiskLoad(TickerMetadata.Unknown, ReadFailed: false)
            : await TryLoadMetadataFromDiskAsync(ticker);

    private async Task<MetadataDiskLoad> TryLoadMetadataFromDiskAsync(string ticker, string? sourcePath = null)
    {
        if (!TryNormalizeMetadataSymbol(ticker, out var canonical))
        {
            _logger.LogWarning("Cannot load metadata: Invalid ticker symbol '{Ticker}'", ticker);
            return new MetadataDiskLoad(TickerMetadata.Unknown, ReadFailed: false);
        }

        var filePath = sourcePath ?? ResolveMetadataFilePath(_metadataPath, canonical);
        if (filePath == null)
        {
            _logger.LogWarning("Metadata file does not exist for {Ticker} under {MetadataPath}", canonical, _metadataPath);
            return new MetadataDiskLoad(TickerMetadata.Unknown, ReadFailed: false);
        }

        try
        {
            using (await _dbManager.AcquireLockAsync("LoadMetadataFromDisk"))
            {
                var loaded = await _resiliencePipeline.ExecuteAsync(async ct =>
                {
                    var connection = _dbManager.GetConnection();
                    if (connection is not DbConnection dbConnection)
                    {
                        throw new InvalidOperationException("Connection must be a DbConnection.");
                    }

                    using var command = dbConnection.CreateCommand();
                    command.CommandText = $"SELECT * FROM read_parquet('{FormatDuckDbPath(filePath)}') LIMIT 1";

                    using var reader = await command.ExecuteReaderAsync(ct);
                    if (await reader.ReadAsync(ct))
                    {
                        var columnMap = GetColumnMap(reader);

                        int GetOrdinal(string colName)
                        {
                            return columnMap.TryGetValue(colName, out int idx) ? idx : -1;
                        }

                        long fileVersion = GetLong(ColMetadataVersion) ?? 1L;

                        decimal? GetDecimal(string colName)
                        {
                            int idx = GetOrdinal(colName);
                            return idx < 0 || reader.IsDBNull(idx) ? null : Convert.ToDecimal(reader.GetValue(idx));
                        }

                        decimal? GetPercentFromDisk(string colName)
                        {
                            var d = GetDecimal(colName);
                            if (!d.HasValue) return null;
                            if (fileVersion >= 2L)
                            {
                                return d.Value; // Version 2+: Real Percentage Scale (8.0 for 8%, 0.5 for 0.5%)
                            }
                            // Legacy Version 1: raw decimal ratio (0.08 for 8%)
                            return d.Value * 100m;
                        }

                        long? GetLong(string colName)
                        {
                            int idx = GetOrdinal(colName);
                            return idx < 0 || reader.IsDBNull(idx) ? null : Convert.ToInt64(reader.GetValue(idx));
                        }

                        string? GetString(string colName)
                        {
                            int idx = GetOrdinal(colName);
                            return idx < 0 || reader.IsDBNull(idx) ? null : reader.GetString(idx);
                        }

                        DateTime? GetDateTime(string colName)
                        {
                            int idx = GetOrdinal(colName);
                            return idx < 0 || reader.IsDBNull(idx) ? null : reader.GetDateTime(idx);
                        }

                        bool? GetBoolean(string colName)
                        {
                            int idx = GetOrdinal(colName);
                            return idx < 0 || reader.IsDBNull(idx) ? null : Convert.ToBoolean(reader.GetValue(idx));
                        }

                        var loadedTag = GetString(ColTag);
                        if (!string.IsNullOrEmpty(loadedTag))
                        {
                            _userTags[canonical] = loadedTag;
                        }
                        else if (_userTags.TryGetValue(canonical, out var storedTag) && !string.IsNullOrEmpty(storedTag))
                        {
                            loadedTag = storedTag;
                        }

                        var rawMeta = new TickerMetadata(
                            GetString(ColShortName) ?? canonical,
                            GetString(ColLongName) ?? canonical,
                            GetString(ColRegion) ?? "",
                            GetString(ColSector) ?? "",
                            GetString(ColIndustry) ?? "",
                            GetString(ColCurrency) ?? "USD",
                            GetDecimal(ColCurrentPrice),
                            GetDecimal(ColLastClose)
                        )
                        {
                            ReturnOnEquity = GetPercentFromDisk(ColReturnOnEquity),
                            ReturnOnAssets = GetPercentFromDisk(ColReturnOnAssets),
                            GrossMargins = GetPercentFromDisk(ColGrossMargins),
                            OperatingMargins = GetPercentFromDisk(ColOperatingMargins),
                            ProfitMargins = GetPercentFromDisk(ColProfitMargins),
                            CurrentRatio = GetDecimal(ColCurrentRatio),
                            DebtToEquity = GetDecimal(ColDebtToEquity),
                            Ebitda = GetDecimal(ColEbitda),
                            FreeCashflow = GetDecimal(ColFreeCashflow),
                            OperatingCashflow = GetDecimal(ColOperatingCashflow),
                            TrailingPE = GetDecimal(ColTrailingPE),
                            ForwardPE = GetDecimal(ColForwardPE),
                            PriceToBook = GetDecimal(ColPriceToBook),
                            TrailingEps = GetDecimal(ColTrailingEps),
                            ForwardEps = GetDecimal(ColForwardEps),
                            BookValue = GetDecimal(ColBookValue),
                            SharesOutstanding = GetDecimal(ColSharesOutstanding),
                            FloatShares = GetDecimal(ColFloatShares),
                            ShortRatio = GetDecimal(ColShortRatio),
                            ShortPercentOfFloat = GetPercentFromDisk(ColShortPercentOfFloat),
                            HeldPercentInsiders = GetPercentFromDisk(ColHeldPercentInsiders),
                            HeldPercentInstitutions = GetPercentFromDisk(ColHeldPercentInstitutions),
                            LongBusinessSummary = GetString(ColLongBusinessSummary),
                            FullTimeEmployees = GetLong(ColFullTimeEmployees),
                            FiftyTwoWeekHigh = GetDecimal(ColFiftyTwoWeekHigh),
                            FiftyTwoWeekLow = GetDecimal(ColFiftyTwoWeekLow),
                            RevenueGrowth = GetPercentFromDisk(ColRevenueGrowth),
                            EarningsGrowth = GetPercentFromDisk(ColEarningsGrowth),
                            EnterpriseValue = GetDecimal(ColEnterpriseValue),
                            EnterpriseToEbitda = GetDecimal(ColEnterpriseToEbitda),
                            Beta = GetDecimal(ColBeta),
                            PayoutRatio = GetPercentFromDisk(ColPayoutRatio),
                            DividendRate = GetDecimal(ColDividendRate),
                            DividendYield = GetPercentFromDisk(ColDividendYield),
                            TotalDebt = GetDecimal(ColTotalDebt),
                            TotalCash = GetDecimal(ColTotalCash),
                            TotalRevenue = GetDecimal(ColTotalRevenue),
                            MarketCap = GetDecimal(ColMarketCap),
                            PbrCalculated = GetDecimal(ColPbrCalculated),
                            DividendYieldCalculated = GetDecimal(ColDividendYieldCalculated),
                            EarningsYield = GetDecimal(ColEarningsYield),
                            FcfYield = GetDecimal(ColFcfYield),
                            FcfMargin = GetDecimal(ColFcfMargin),
                            NetDebt = GetDecimal(ColNetDebt),
                            NetDebtToEbitda = GetDecimal(ColNetDebtToEbitda),
                            DividendCoverage = GetDecimal(ColDividendCoverage),
                            PctFromFiftyTwoWeekHigh = GetDecimal(ColPctFromFiftyTwoWeekHigh),
                            FloatRatio = GetDecimal(ColFloatRatio),
                            MarketCapPerEmployee = GetDecimal(ColMarketCapPerEmployee),
                            PegRatio = GetDecimal(ColPegRatio),
                            OperatingCashFlowYield = GetDecimal(ColOperatingCashFlowYield),
                            NetCashRatio = GetDecimal(ColNetCashRatio),
                            PriceToSalesTrailing12Months = GetDecimal(ColPriceToSalesTrailing12Months),
                            EnterpriseToRevenue = GetDecimal(ColEnterpriseToRevenue),
                            EbitdaMargins = GetDecimal(ColEbitdaMargins),
                            QuickRatio = GetDecimal(ColQuickRatio),
                            AverageVolume = GetDecimal(ColAverageVolume),
                            PriceToCashFlowRatio = GetDecimal(ColPriceToCashFlowRatio),
                            NetDebtEquityRatio = GetDecimal(ColNetDebtEquityRatio),
                            FiftyTwoWeekRangePosition = GetDecimal(ColFiftyTwoWeekRangePosition),
                            DailyTurnoverRate = GetDecimal(ColDailyTurnoverRate),
                            AverageTurnoverRate = GetDecimal(ColAverageTurnoverRate),
                            DailyFloatShareTurnoverRatio = GetDecimal(ColDailyFloatShareTurnoverRatio),
                            AverageFloatTurnover = GetDecimal(ColAverageFloatTurnover),
                            QuoteType = GetString(ColQuoteType),
                            ExchangeTimezoneName = GetString(ColExchangeTimezoneName),
                            GmtOffSetMilliseconds = GetLong(ColGmtOffSetMilliseconds),
                            ExDividendDate = GetLong(ColExDividendDate),
                            LastFiscalYearEnd = GetLong(ColLastFiscalYearEnd),
                            MostRecentQuarter = GetLong(ColMostRecentQuarter),
                            TargetHighPrice = GetDecimal(ColTargetHighPrice),
                            TargetLowPrice = GetDecimal(ColTargetLowPrice),
                            TargetMeanPrice = GetDecimal(ColTargetMeanPrice),
                            TargetMedianPrice = GetDecimal(ColTargetMedianPrice),
                            RecommendationKey = GetString(ColRecommendationKey),
                            RecommendationMean = GetDecimal(ColRecommendationMean),
                            NumberOfAnalystOpinions = GetLong(ColNumberOfAnalystOpinions),
                            MetadataLastUpdated = GetDateTime(ColMetadataLastUpdated),
                            Tag = loadedTag,
                            Long = GetDecimal(ColLongPrice) ?? GetDecimal(ColEntryPrice),
                            ExitLong = GetDecimal(ColExitLong) ?? GetDecimal(ColTargetPrice),
                            StopLossLong = GetDecimal(ColStopLossLong) ?? GetDecimal(ColStopLoss),
                            Short = GetDecimal(ColShortPrice),
                            ExitShort = GetDecimal(ColExitShort),
                            StopLossShort = GetDecimal(ColStopLossShort),
                            EntryPrice = GetDecimal(ColEntryPrice) ?? GetDecimal(ColLongPrice),
                            TargetPrice = GetDecimal(ColTargetPrice) ?? GetDecimal(ColExitLong),
                            StopLoss = GetDecimal(ColStopLoss) ?? GetDecimal(ColStopLossLong),
                            Notes = GetString(ColNotes),
                            Reminder = GetString(ColReminder),
                            IsLong = GetBoolean(ColIsLong),
                            IsTPLong = GetBoolean(ColIsTPLong),
                            IsSLLong = GetBoolean(ColIsSLLong),
                            IsShort = GetBoolean(ColIsShort),
                            IsTPShort = GetBoolean(ColIsTPShort),
                            IsSLShort = GetBoolean(ColIsSLShort)
                        };
                        if (rawMeta.Long != null || rawMeta.ExitLong != null || rawMeta.StopLossLong != null || rawMeta.Short != null || rawMeta.ExitShort != null || rawMeta.StopLossShort != null || rawMeta.Notes != null || rawMeta.Reminder != null ||
                            rawMeta.IsLong != null || rawMeta.IsTPLong != null || rawMeta.IsSLLong != null || rawMeta.IsShort != null || rawMeta.IsTPShort != null || rawMeta.IsSLShort != null)
                        {
                            UserStrategyMetadataRepository.Instance.RegisterLoadedStrategy(canonical, rawMeta.Long, rawMeta.ExitLong, rawMeta.StopLossLong, rawMeta.Short, rawMeta.ExitShort, rawMeta.StopLossShort, rawMeta.Notes,
                                rawMeta.IsLong, rawMeta.IsTPLong, rawMeta.IsSLLong, rawMeta.IsShort, rawMeta.IsTPShort, rawMeta.IsSLShort, rawMeta.Reminder);
                        }
                        var finalMeta = FundamentalsCalculator.CalculateDerived(rawMeta);
                        _logger.LogInformation("Successfully loaded metadata for {Ticker} from disk. ShortName: {ShortName}, ROE: {ROE}", canonical, finalMeta.ShortName, finalMeta.ReturnOnEquity);
                        return finalMeta;
                    }
                    _logger.LogWarning("No metadata row found for {Ticker} in Parquet file", canonical);
                    return TickerMetadata.Unknown;
                }, CancellationToken.None);
                return new MetadataDiskLoad(loaded, ReadFailed: false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load metadata from disk for {Ticker}", canonical);
            return new MetadataDiskLoad(TickerMetadata.Unknown, ReadFailed: true);
        }
    }

    public void InvalidateMetadataCache(string ticker)
    {
        if (string.IsNullOrWhiteSpace(ticker)) return;
        if (TryNormalizeMetadataSymbol(ticker, out var canonical))
        {
            _metadataCache.TryRemove(canonical, out _);
        }
        _metadataCache.TryRemove(ticker.Trim(), out _);
        _metadataSearchSnapshotInvalidator?.Invalidate();
    }

    /// <summary>
    /// Deletes the stored metadata file of one symbol and forgets its cached tag, so a series created again under the same name does not inherit the old tag.
    /// Takes the gate of the metadata file. Returns false when the file is still there afterwards (in use or refused); a symbol that has no file counts as deleted.
    /// </summary>
    internal async Task<bool> DeleteStoredMetadataAsync(string ticker)
    {
        if (!TryNormalizeMetadataSymbol(ticker, out var canonical))
        {
            return true;
        }

        var path = GetCanonicalMetadataFilePath(canonical);
        using var gate = await Common.SerializedPathGate.AcquireAsync(path).ConfigureAwait(false);
        _userTags.TryRemove(canonical, out _);
        _metadataCache.TryRemove(canonical, out _);
        Common.BestEffortFile.TryDelete(path);
        _metadataSearchSnapshotInvalidator?.Invalidate();
        return !File.Exists(path);
    }

    public async Task<System.DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return null;
        }

        var filePath = ResolveFilePath(_baseDataPath, symbol);
        if (filePath == null)
        {
            return null;
        }


        try
        {
            using (await _dbManager.AcquireLockAsync("GetTimeSeriesLastUpdated"))
            {
                var connection = _dbManager.GetConnection();
                if (connection is DbConnection dbConnection)
                {
                    using var command = dbConnection.CreateCommand();
                    command.CommandText = $"SELECT MAX(date) FROM read_parquet('{FormatDuckDbPath(filePath)}')";
                    var result = await command.ExecuteScalarAsync();
                    if (result != null && result != DBNull.Value)
                    {
                        if (DateTime.TryParse(
                                result.ToString(),
                                System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                                out var dt))
                        {
                            return new System.DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to query max date from Parquet file for ticker {Ticker}", symbol);
        }

        try
        {
            var lastWriteTime = File.GetLastWriteTimeUtc(filePath);
            return new System.DateTimeOffset(lastWriteTime);
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, int> GetColumnMap(DbDataReader reader)
    {
        var map = new Dictionary<string, int>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < reader.FieldCount; i++)
        {
            map[reader.GetName(i)] = i;
        }
        return map;
    }

    internal static bool TryNormalizeMetadataSymbol(string? ticker, out string canonical) =>
        TryNormalizePlainCanonicalSymbol(ticker, out canonical);

    internal static bool TryNormalizePlainCanonicalSymbol(string? ticker, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(ticker))
        {
            return false;
        }

        string trimmed = ticker.Trim();
        // Validate plain-filename rules BEFORE '.' -> '-' canonicalization so trailing '.' or reserved device stems (e.g. "victim.", "CON.T") are rejected.
        if (!AttestedFileNames.IsPlain(trimmed))
        {
            return false;
        }

        string candidate = TickerSymbol.Canonicalize(trimmed);
        if (!AttestedFileNames.IsPlain(candidate))
        {
            return false;
        }

        canonical = candidate;
        return true;
    }

    private StorageAuthorityDetection DetectAuthority()
    {
        if (_brokerOptions is null && _authorityDetector is null && _storageBrokerClient is null)
        {
            return new StorageAuthorityDetection(StorageAuthorityMode.Unmigrated, false, null, null);
        }

        string fullDaily = Path.GetFullPath(_baseDataPath);
        string dataRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(fullDaily)) ?? fullDaily;
        StorageAuthorityDetector detector = _authorityDetector ?? new StorageAuthorityDetector();
        return detector.Detect(dataRoot, _brokerOptions ?? new StorageBrokerOptions(), _dataStorageState);
    }

    public async Task<StorageBrokerSnapshotInfo?> GetBrokerSnapshotInfoAsync(CancellationToken cancellationToken = default)
    {
        if (DetectAuthority().Mode == StorageAuthorityMode.Unmigrated || _storageBrokerClient is null)
        {
            return null;
        }

        return await _storageBrokerClient.GetSnapshotInfoAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static string? ResolveFilePath(string basePath, string symbol) =>
        ResolveFilePathCore(basePath, symbol, ".parquet");

    internal static string? ResolveMetadataFilePath(string basePath, string symbol) =>
        ResolveFilePathCore(basePath, symbol, ReinforcementLearning.RlLocalParquetReader.MetadataFileSuffix);

    private static string? ResolveFilePathCore(string basePath, string symbol, string extension)
    {
        if (string.IsNullOrWhiteSpace(basePath) || string.IsNullOrWhiteSpace(symbol)) return null;

        // The symbol becomes a file name below; a name that is not a plain file name (separators, "..", reserved characters, device names)
        // could leave the data folder, so it resolves to "not found".
        if (!AttestedFileNames.IsPlain(symbol)) return null;

        string normalizedBase = Path.GetFullPath(basePath);
        string baseWithSep = normalizedBase.EndsWith(Path.DirectorySeparatorChar) || normalizedBase.EndsWith(Path.AltDirectorySeparatorChar)
            ? normalizedBase
            : normalizedBase + Path.DirectorySeparatorChar;

        var candidates = new List<string> { symbol };
        if (symbol.StartsWith('^'))
        {
            candidates.Add(symbol.TrimStart('^'));
        }
        else
        {
            candidates.Add("^" + symbol);
        }

        int count = candidates.Count;
        for (int i = 0; i < count; i++)
        {
            var s = candidates[i];
            if (s.Contains('.')) candidates.Add(s.Replace('.', '-'));
            if (s.Contains('-')) candidates.Add(s.Replace('-', '.'));
        }

        for (int i = 0; i < candidates.Count; i++)
        {
            var full = Path.GetFullPath(Path.Combine(normalizedBase, $"{candidates[i]}{extension}"));
            if (!full.StartsWith(baseWithSep, Common.PathDiscovery.PathComparison))
            {
                continue;
            }

            try
            {
                if (!File.Exists(full))
                {
                    continue;
                }

                var fileInfo = new FileInfo(full);
                if (fileInfo.LinkTarget is not null || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                {
                    return null;
                }

                return full.Replace("\\", "/");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// Formats a file system path for DuckDB SQL interpolation by converting backslashes to forward slashes
    /// and escaping single quotes against SQL injection and syntax errors.
    /// </summary>
    internal static string FormatDuckDbPath(string path) => path.Replace("\\", "/").Replace("'", "''");

    /// <summary>
    /// Quotes a DuckDB SQL column identifier with double quotes and doubles any embedded quote characters.
    /// </summary>
    internal static string FormatDuckDbIdentifier(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// Resolves the pre-existing metadata Parquet path whose unknown columns should be preserved when saving <paramref name="canonical"/>:
    /// prefers the canonical target file, falling back only to its legacy dot-alias counterpart (never caret-prefixed files).
    /// </summary>
    private string? ResolveExistingMetadataSourcePath(string canonical, string finalPath)
    {
        if (File.Exists(finalPath))
        {
            return finalPath;
        }

        if (canonical.Contains('-'))
        {
            var dotAliasPath = Path.Combine(
                _metadataPath,
                $"{canonical.Replace('-', '.')}{ReinforcementLearning.RlLocalParquetReader.MetadataFileSuffix}");
            if (File.Exists(dotAliasPath))
            {
                return dotAliasPath;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads column names from <paramref name="existingSourcePath"/>, optionally excluding <see cref="KnownMetadataColumns"/>
    /// in original file order (case-insensitively deduplicated). Throws on unreadable/corrupt files so callers fail closed.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ReadSourceColumnsAsync(IDbConnection connection, string existingSourcePath, bool unknownOnly)
    {
        using var schemaCommand = connection.CreateCommand();
        schemaCommand.CommandText = $"SELECT * FROM read_parquet('{FormatDuckDbPath(existingSourcePath)}') LIMIT 0";

        using IDataReader reader = schemaCommand is DbCommand dbSchemaCommand
            ? await dbSchemaCommand.ExecuteReaderAsync().ConfigureAwait(false)
            : schemaCommand.ExecuteReader();

        var unknown = new List<string>();
        var seen = unknownOnly ? new HashSet<string>(KnownMetadataColumns, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < reader.FieldCount; i++)
        {
            string name = reader.GetName(i);
            if (!string.IsNullOrEmpty(name) && seen.Add(name))
            {
                unknown.Add(name);
            }
        }

        return unknown;
    }

    private static async Task EnsureSupportedMetadataVersionForOverwriteAsync(IDbConnection connection, string? existingSourcePath)
    {
        if (string.IsNullOrEmpty(existingSourcePath))
        {
            return;
        }

        IReadOnlyList<string> cols = await ReadSourceColumnsAsync(connection, existingSourcePath, false).ConfigureAwait(false);
        if (!cols.Any(c => string.Equals(c, ColMetadataVersion, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {FormatDuckDbIdentifier(ColMetadataVersion)} FROM read_parquet('{FormatDuckDbPath(existingSourcePath)}') LIMIT 1";
        object? raw = cmd is DbCommand dbCmd
            ? await dbCmd.ExecuteScalarAsync().ConfigureAwait(false)
            : cmd.ExecuteScalar();
        if (raw is null || raw == DBNull.Value)
        {
            return;
        }

        long version;
        try
        {
            version = Convert.ToInt64(raw, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException("Existing metadata_version is invalid; refusing write.", ex);
        }

        if (version is not (1L or 2L))
        {
            throw new InvalidDataException($"Unsupported metadata_version '{version}'; refusing write.");
        }
    }

    /// <summary>
    /// Builds the DuckDB <c>COPY (...) TO ... (FORMAT PARQUET)</c> SQL for <see cref="SaveMetadataToDiskAsync"/>.
    /// Uses a <c>LEFT JOIN ... ON TRUE</c> when <paramref name="unknownColumns"/> is non-empty so zero-row source files still emit
    /// the updated known row while keeping native Parquet column types for all unknown columns (including typed NULLs).
    /// </summary>
    private static string BuildMetadataCopySql(string duckDbPath, string? existingSourcePath, IReadOnlyList<string> unknownColumns)
    {
        if (unknownColumns.Count == 0 || string.IsNullOrEmpty(existingSourcePath))
        {
            return $"COPY (SELECT {KnownMetadataSelectSql}) TO '{FormatDuckDbPath(duckDbPath)}' (FORMAT PARQUET)";
        }

        const string existingAlias = "_sa_existing";
        string unknownProjection = string.Join(
            ", ",
            unknownColumns.Select(col => $"{existingAlias}.{FormatDuckDbIdentifier(col)} AS {FormatDuckDbIdentifier(col)}"));

        return $@"
                    COPY (
                        SELECT
                            {KnownMetadataSelectSql},
                            {unknownProjection}
                        FROM (SELECT 1) AS _sa_base
                        LEFT JOIN (SELECT * FROM read_parquet('{FormatDuckDbPath(existingSourcePath)}') LIMIT 1) AS {existingAlias} ON TRUE
                    ) TO '{FormatDuckDbPath(duckDbPath)}' (FORMAT PARQUET)";
    }

    /// <summary>
    /// Parses decimal text coming from Python (<c>str()</c> of a float: '.' decimal separator) independently of the thread culture.
    /// Accepts exactly what <c>Convert.ToDecimal(string)</c> accepts under en-US (white space, sign, '.', ',' thousands); exponent
    /// notation, currency symbols and parentheses are still rejected with <see cref="FormatException"/>.
    /// </summary>
    internal static decimal ParseInvariantDecimal(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return decimal.Parse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture);
    }
}
