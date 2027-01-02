using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services.Backtest.Reporting;

namespace StockAnalyzer.Avalonia.ViewModels.Watchlist
{
    /// <summary>
    /// Represents a single row in the Advanced Watchlist.
    /// Changed to ObservableObject to support two-way selection binding.
    /// </summary>
    public partial class WatchlistItemViewModel : ObservableObject, IFilterableSymbol
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Reflection.PropertyInfo?> _watchlistPropertyCache = new(StringComparer.OrdinalIgnoreCase);

        [ObservableProperty]
        private bool _isChecked;

        [ObservableProperty]
        private string _symbol;

        [ObservableProperty]
        private string _name;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayShortName))]
        private string? _shortName;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplaySector))]
        private string _sector;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayIndustry))]
        private string _industry;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayOpen))]
        private decimal _open;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayHigh))]
        private decimal _high;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayLow))]
        private decimal _low;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayClose))]
        private decimal _close;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayVolume))]
        private long _volume;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayChangePercent))]
        private double _changePercent;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayChange))]
        private decimal _change;

        [ObservableProperty]
        private LoadStatus _status = LoadStatus.Pending;

        [ObservableProperty]
        private bool _isMetadataLoaded;

        [ObservableProperty]
        private string? _errorCode;

        [ObservableProperty]
        private string? _errorMessage;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayLastUpdatedUtc))]
        private DateTimeOffset? _lastUpdatedUtc;

        [ObservableProperty]
        private int _retryCount;

        // Fundamentals
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayReturnOnEquity))] private decimal? _returnOnEquity;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayReturnOnAssets))] private decimal? _returnOnAssets;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayGrossMargins))] private decimal? _grossMargins;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayOperatingMargins))] private decimal? _operatingMargins;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayProfitMargins))] private decimal? _profitMargins;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayCurrentRatio))] private decimal? _currentRatio;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayDebtToEquity))] private decimal? _debtToEquity;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayEbitda))] private decimal? _ebitda;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayFreeCashflow))] private decimal? _freeCashflow;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayOperatingCashflow))] private decimal? _operatingCashflow;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayTrailingPE))] private decimal? _trailingPE;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayForwardPE))] private decimal? _forwardPE;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayPriceToBook))] private decimal? _priceToBook;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayTrailingEps))] private decimal? _trailingEps;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayForwardEps))] private decimal? _forwardEps;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayBookValue))] private decimal? _bookValue;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplaySharesOutstanding))] private decimal? _sharesOutstanding;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayFloatShares))] private decimal? _floatShares;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayShortRatio))] private decimal? _shortRatio;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayShortPercentOfFloat))] private decimal? _shortPercentOfFloat;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayHeldPercentInsiders))] private decimal? _heldPercentInsiders;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayHeldPercentInstitutions))] private decimal? _heldPercentInstitutions;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayLongBusinessSummary))] private string? _longBusinessSummary;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayFullTimeEmployees))] private long? _fullTimeEmployees;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayFiftyTwoWeekHigh))] private decimal? _fiftyTwoWeekHigh;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayFiftyTwoWeekLow))] private decimal? _fiftyTwoWeekLow;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayRevenueGrowth))] private decimal? _revenueGrowth;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayEarningsGrowth))] private decimal? _earningsGrowth;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayEnterpriseValue))] private decimal? _enterpriseValue;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayEnterpriseToEbitda))] private decimal? _enterpriseToEbitda;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayBeta))] private decimal? _beta;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayPayoutRatio))] private decimal? _payoutRatio;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayDividendRate))] private decimal? _dividendRate;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayDividendYield))] private decimal? _dividendYield;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayTotalDebt))] private decimal? _totalDebt;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayTotalCash))] private decimal? _totalCash;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayTotalRevenue))] private decimal? _totalRevenue;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayMarketCap))] private decimal? _marketCap;

        // Derived Metrics
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayPbrCalculated))] private decimal? _pbrCalculated;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayDividendYieldCalculated))] private decimal? _dividendYieldCalculated;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayEarningsYield))] private decimal? _earningsYield;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayFcfYield))] private decimal? _fcfYield;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayFcfMargin))] private decimal? _fcfMargin;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayNetDebt))] private decimal? _netDebt;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayNetDebtToEbitda))] private decimal? _netDebtToEbitda;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayDividendCoverage))] private decimal? _dividendCoverage;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayPctFromFiftyTwoWeekHigh))] private decimal? _pctFromFiftyTwoWeekHigh;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayFloatRatio))] private decimal? _floatRatio;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayMarketCapPerEmployee))] private decimal? _marketCapPerEmployee;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayPegRatio))] private decimal? _pegRatio;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayOperatingCashFlowYield))] private decimal? _operatingCashFlowYield;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayNetCashRatio))] private decimal? _netCashRatio;

        // Advanced metrics from webai.txt
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayPriceToSalesTrailing12Months))] private decimal? _priceToSalesTrailing12Months;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayEnterpriseToRevenue))] private decimal? _enterpriseToRevenue;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayEbitdaMargins))] private decimal? _ebitdaMargins;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayQuickRatio))] private decimal? _quickRatio;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayAverageVolume))] private decimal? _averageVolume;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayPriceToCashFlowRatio))] private decimal? _priceToCashFlowRatio;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayNetDebtEquityRatio))] private decimal? _netDebtEquityRatio;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayFiftyTwoWeekRangePosition))] private decimal? _fiftyTwoWeekRangePosition;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayDailyTurnoverRate))] private decimal? _dailyTurnoverRate;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayAverageTurnoverRate))] private decimal? _averageTurnoverRate;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayDailyFloatShareTurnoverRatio))] private decimal? _dailyFloatShareTurnoverRatio;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayAverageFloatTurnover))] private decimal? _averageFloatTurnover;

        // New yfinance metadata fields
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayRegion))] private string? _region;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayQuoteType))] private string? _quoteType;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayExchangeTimezoneName))] private string? _exchangeTimezoneName;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayGmtOffSetMilliseconds))] private long? _gmtOffSetMilliseconds;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayExDividendDate))] private long? _exDividendDate;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayLastFiscalYearEnd))] private long? _lastFiscalYearEnd;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayMostRecentQuarter))] private long? _mostRecentQuarter;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayTargetHighPrice))] private decimal? _targetHighPrice;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayTargetLowPrice))] private decimal? _targetLowPrice;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayTargetMeanPrice))] private decimal? _targetMeanPrice;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayTargetMedianPrice))] private decimal? _targetMedianPrice;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayRecommendationKey))] private string? _recommendationKey;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayRecommendationMean))] private decimal? _recommendationMean;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayNumberOfAnalystOpinions))] private long? _numberOfAnalystOpinions;

        // Formatters for new fields
        public string DisplaySector => string.IsNullOrEmpty(Sector) || Sector == "N/A" ? "-" : Sector;
        public string DisplayIndustry => string.IsNullOrEmpty(Industry) || Industry == "N/A" ? "-" : Industry;
        public string DisplayRegion => Region ?? "-";
        public string DisplayQuoteType => QuoteType ?? "-";
        public string DisplayExchangeTimezoneName => ExchangeTimezoneName ?? "-";
        public string DisplayRecommendationKey => RecommendationKey ?? "-";
        public string DisplayGmtOffSetMilliseconds => GmtOffSetMilliseconds.HasValue ? GmtOffSetMilliseconds.Value.ToString() : "-";
        public string DisplayExDividendDate => FormatUnixDate(ExDividendDate);
        public string DisplayLastFiscalYearEnd => FormatUnixDate(LastFiscalYearEnd);
        public string DisplayMostRecentQuarter => FormatUnixDate(MostRecentQuarter);
        public string DisplayTargetHighPrice => TargetHighPrice == null || TargetHighPrice == 0 ? "-" : FormatDecimal(TargetHighPrice);
        public string DisplayTargetLowPrice => TargetLowPrice == null || TargetLowPrice == 0 ? "-" : FormatDecimal(TargetLowPrice);
        public string DisplayTargetMeanPrice => TargetMeanPrice == null || TargetMeanPrice == 0 ? "-" : FormatDecimal(TargetMeanPrice);
        public string DisplayTargetMedianPrice => TargetMedianPrice == null || TargetMedianPrice == 0 ? "-" : FormatDecimal(TargetMedianPrice);
        public string DisplayRecommendationMean => RecommendationMean == null || RecommendationMean == 0 ? "-" : FormatDecimal(RecommendationMean);
        public string DisplayNumberOfAnalystOpinions => NumberOfAnalystOpinions.HasValue && NumberOfAnalystOpinions.Value != 0 ? FormatLargeNumber(NumberOfAnalystOpinions) : "-";

        private string FormatUnixDate(long? seconds)
        {
            if (!seconds.HasValue) return "-";
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(seconds.Value).LocalDateTime.ToString("yyyy-MM-dd");
            }
            catch
            {
                return "-";
            }
        }

        // Timestamp
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayMetadataLastUpdated))] private DateTime? _metadataLastUpdated;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayTag))]
        private string? _tag;

        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayNotes)), NotifyPropertyChangedFor(nameof(NotesPopupText)), NotifyPropertyChangedFor(nameof(HasNotesPopupText))] private string? _notes;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayReminder))] private string? _reminder;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayLong)), NotifyPropertyChangedFor(nameof(DisplayEntryPrice))] private decimal? _long;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayExitLong)), NotifyPropertyChangedFor(nameof(DisplayTargetPrice))] private decimal? _exitLong;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayStopLossLong)), NotifyPropertyChangedFor(nameof(DisplayStopLoss))] private decimal? _stopLossLong;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayShort))] private decimal? _short;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayExitShort))] private decimal? _exitShort;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayStopLossShort))] private decimal? _stopLossShort;

        // Signal Flags
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayIsLong)), NotifyPropertyChangedFor(nameof(ToolTipIsLong))] private bool? _isLong;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayIsTPLong)), NotifyPropertyChangedFor(nameof(ToolTipIsTPLong))] private bool? _isTPLong;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayIsSLLong)), NotifyPropertyChangedFor(nameof(ToolTipIsSLLong))] private bool? _isSLLong;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayIsShort)), NotifyPropertyChangedFor(nameof(ToolTipIsShort))] private bool? _isShort;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayIsTPShort)), NotifyPropertyChangedFor(nameof(ToolTipIsTPShort))] private bool? _isTPShort;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayIsSLShort)), NotifyPropertyChangedFor(nameof(ToolTipIsSLShort))] private bool? _isSLShort;
        [ObservableProperty][NotifyPropertyChangedFor(nameof(DisplayRsRating))] private int? _rsRating;

        public decimal? EntryPrice { get => Long; set => Long = value; }
        public decimal? TargetPrice { get => ExitLong; set => ExitLong = value; }
        public decimal? StopLoss { get => StopLossLong; set => StopLossLong = value; }

        /// <summary>Single-line cell text: <see cref="Notes"/> (the latest article's full hashtag-free body)
        /// with newlines replaced by spaces, cut to Settings &gt; Notes "Read More Threshold" Max Characters.
        /// The tooltip shows <see cref="NotesPopupText"/> instead.</summary>
        public string DisplayNotes
        {
            get
            {
                var notes = Notes;
                if (string.IsNullOrWhiteSpace(notes))
                {
                    return "-";
                }

                var maxCharacters = TickerNotesDisplayContext.MaxCharacters;
                var cache = _singleLineCache;
                if (cache is not null && ReferenceEquals(cache.Notes, notes) && cache.MaxCharacters == maxCharacters)
                {
                    return cache.Text;
                }

                var text = NoteReadMorePreview.BuildSingleLineText(notes, maxCharacters);
                _singleLineCache = new SingleLineNotesCache(notes, maxCharacters, text);
                return text;
            }
        }

        /// <summary>Hover-popup text of the Notes cell: <see cref="Notes"/> (the latest article's full
        /// hashtag-free body) without images/URLs, cut to Settings &gt; Notes "Read More Threshold" (Max
        /// Characters and Max Lines) with a final "Read more" line when cut; empty when there is nothing to show.</summary>
        public string NotesPopupText
        {
            get
            {
                var notes = Notes;
                if (string.IsNullOrWhiteSpace(notes))
                {
                    return string.Empty;
                }

                var maxCharacters = TickerNotesDisplayContext.MaxCharacters;
                var maxLines = TickerNotesDisplayContext.MaxLines;
                var label = TickerNotesDisplayContext.ReadMoreLabel;
                var cache = _popupCache;
                if (cache is not null && ReferenceEquals(cache.Notes, notes) && cache.MaxCharacters == maxCharacters
                    && cache.MaxLines == maxLines && string.Equals(cache.Label, label, StringComparison.Ordinal))
                {
                    return cache.Text;
                }

                var text = NoteReadMorePreview.BuildPopupText(notes, maxCharacters, maxLines, label);
                _popupCache = new PopupNotesCache(notes, maxCharacters, maxLines, label, text);
                return text;
            }
        }

        // The Notes cell binds DisplayNotes, NotesPopupText and HasNotesPopupText for every visible row, and Notes now
        // holds the full body of the latest article, so each derived text is computed once per distinct input. The cache
        // key is every input of the computation (the Notes string instance, the thresholds, the label), so a changed
        // threshold or language yields a fresh value without any invalidation hook; a record swapped as a whole keeps a
        // read from another thread consistent.
        private sealed record SingleLineNotesCache(string Notes, int MaxCharacters, string Text);
        private sealed record PopupNotesCache(string Notes, int MaxCharacters, int MaxLines, string Label, string Text);
        private SingleLineNotesCache? _singleLineCache;
        private PopupNotesCache? _popupCache;

        /// <summary>False when <see cref="NotesPopupText"/> is empty (no note, or a note made only of images/URLs), so
        /// the cell shows no empty popup.</summary>
        public bool HasNotesPopupText => NotesPopupText.Length > 0;

        /// <summary>Re-raises the Notes cell/popup text after Settings &gt; Notes "Read More Threshold" changed (the
        /// popup's emptiness can change with it).</summary>
        public void RaiseNotesDisplayChanged()
        {
            OnPropertyChanged(nameof(DisplayNotes));
            OnPropertyChanged(nameof(NotesPopupText));
            OnPropertyChanged(nameof(HasNotesPopupText));
        }
        public string DisplayShortName => string.IsNullOrWhiteSpace(ShortName) ? "-" : ShortName;

        public string DisplayReminder => string.IsNullOrWhiteSpace(Reminder) ? "-" : Reminder;
        public string DisplayLong => Long == null || Long == 0 ? "-" : FormatDecimal(Long);
        public string DisplayExitLong => ExitLong == null || ExitLong == 0 ? "-" : FormatDecimal(ExitLong);
        public string DisplayStopLossLong => StopLossLong == null || StopLossLong == 0 ? "-" : FormatDecimal(StopLossLong);
        public string DisplayShort => Short == null || Short == 0 ? "-" : FormatDecimal(Short);
        public string DisplayExitShort => ExitShort == null || ExitShort == 0 ? "-" : FormatDecimal(ExitShort);
        public string DisplayStopLossShort => StopLossShort == null || StopLossShort == 0 ? "-" : FormatDecimal(StopLossShort);

        public string DisplayIsLong => IsLong.HasValue ? (IsLong.Value ? "True" : "False") : "-";
        public string DisplayIsTPLong => IsTPLong.HasValue ? (IsTPLong.Value ? "True" : "False") : "-";
        public string DisplayIsSLLong => IsSLLong.HasValue ? (IsSLLong.Value ? "True" : "False") : "-";
        public string DisplayIsShort => IsShort.HasValue ? (IsShort.Value ? "True" : "False") : "-";
        public string DisplayIsTPShort => IsTPShort.HasValue ? (IsTPShort.Value ? "True" : "False") : "-";
        public string DisplayIsSLShort => IsSLShort.HasValue ? (IsSLShort.Value ? "True" : "False") : "-";
        public string DisplayRsRating => RsRating.HasValue ? RsRating.Value.ToString(CultureInfo.InvariantCulture) : "-";

        public string ToolTipIsLong => GetSignalToolTip(StockAnalyzer.Core.Models.Screener.SignalTargetType.Long, IsLong);
        public string ToolTipIsTPLong => GetSignalToolTip(StockAnalyzer.Core.Models.Screener.SignalTargetType.ExitLong, IsTPLong);
        public string ToolTipIsSLLong => GetSignalToolTip(StockAnalyzer.Core.Models.Screener.SignalTargetType.StopLossLong, IsSLLong);
        public string ToolTipIsShort => GetSignalToolTip(StockAnalyzer.Core.Models.Screener.SignalTargetType.Short, IsShort);
        public string ToolTipIsTPShort => GetSignalToolTip(StockAnalyzer.Core.Models.Screener.SignalTargetType.ExitShort, IsTPShort);
        public string ToolTipIsSLShort => GetSignalToolTip(StockAnalyzer.Core.Models.Screener.SignalTargetType.StopLossShort, IsSLShort);

        private string GetSignalToolTip(StockAnalyzer.Core.Models.Screener.SignalTargetType targetType, bool? flagState)
        {
            if (string.IsNullOrEmpty(Symbol) || !flagState.HasValue) return "-";
            try
            {
                var bundles = StockAnalyzer.Core.Services.UserStrategyMetadataRepository.Instance.GetSignalBundles(Symbol)
                    .Where(b => b.TargetType == targetType).ToList();
                if (bundles.Count == 0)
                {
                    return flagState.Value ? "True" : "False";
                }
                return string.Join("\n", bundles.Select(b => $"{b.Name} {(b.IsHit ? "True" : "False")}"));
            }
            catch
            {
                return flagState.Value ? "True" : "False";
            }
        }

        public string DisplayEntryPrice => DisplayLong;
        public string DisplayTargetPrice => DisplayExitLong;
        public string DisplayStopLoss => DisplayStopLossLong;

        partial void OnSymbolChanged(string value)
        {
            Interlocked.Increment(ref _symbolGeneration);
            IssueTagEdit(); // Invalidate pending UI reflection even across an A -> B -> A rebind.
            LoadStrategyMetadata(value);
        }

        /// <summary>Re-reads this row's own strategy data (prices, flags, Notes, Reminder) from
        /// UserStrategyMetadataRepository and writes nothing. Called when StrategyChanged reports this row's
        /// ticker was updated (a new Notes-tab article, or a Ticker Dashboard save, which may have been opened
        /// from another row) and when a Ticker Dashboard opened from this row saves: the Dashboard persists
        /// under the ticker it shows, which is not necessarily this one. The tooltips also read the saved
        /// signal sets, so they are re-raised even when no flag changed.</summary>
        public void ReloadStrategyMetadata()
        {
            LoadStrategyMetadata(Symbol);
            OnPropertyChanged(nameof(ToolTipIsLong));
            OnPropertyChanged(nameof(ToolTipIsTPLong));
            OnPropertyChanged(nameof(ToolTipIsSLLong));
            OnPropertyChanged(nameof(ToolTipIsShort));
            OnPropertyChanged(nameof(ToolTipIsTPShort));
            OnPropertyChanged(nameof(ToolTipIsSLShort));
        }

        private void LoadStrategyMetadata(string? symbol)
        {
            if (!string.IsNullOrEmpty(symbol))
            {
                var saved = StockAnalyzer.Core.Services.UserStrategyMetadataRepository.Instance.GetStrategy(symbol);
                if (saved != null)
                {
                    Long = saved.EffectiveLong;
                    ExitLong = saved.EffectiveExitLong;
                    StopLossLong = saved.EffectiveStopLossLong;
                    Short = saved.Short;
                    ExitShort = saved.ExitShort;
                    StopLossShort = saved.StopLossShort;
                    Notes = saved.Notes;
                    Reminder = saved.Reminder;
                    IsLong = saved.IsLong;
                    IsTPLong = saved.IsTPLong;
                    IsSLLong = saved.IsSLLong;
                    IsShort = saved.IsShort;
                    IsTPShort = saved.IsTPShort;
                    IsSLShort = saved.IsSLShort;
                }

                var bundles = StockAnalyzer.Core.Services.UserStrategyMetadataRepository.Instance.GetSignalBundles(symbol);
                if (bundles != null && bundles.Count > 0)
                {
                    var longB = bundles.Where(b => b.TargetType == SignalTargetType.Long).ToList();
                    if (longB.Count > 0) IsLong = longB.Any(b => b.IsHit);

                    var exitLongB = bundles.Where(b => b.TargetType == SignalTargetType.ExitLong).ToList();
                    if (exitLongB.Count > 0) IsTPLong = exitLongB.Any(b => b.IsHit);

                    var slLongB = bundles.Where(b => b.TargetType == SignalTargetType.StopLossLong).ToList();
                    if (slLongB.Count > 0) IsSLLong = slLongB.Any(b => b.IsHit);

                    var shortB = bundles.Where(b => b.TargetType == SignalTargetType.Short).ToList();
                    if (shortB.Count > 0) IsShort = shortB.Any(b => b.IsHit);

                    var exitShortB = bundles.Where(b => b.TargetType == SignalTargetType.ExitShort).ToList();
                    if (exitShortB.Count > 0) IsTPShort = exitShortB.Any(b => b.IsHit);

                    var slShortB = bundles.Where(b => b.TargetType == SignalTargetType.StopLossShort).ToList();
                    if (slShortB.Count > 0) IsSLShort = slShortB.Any(b => b.IsHit);
                }
            }
        }

        public BulkObservableCollection<string> TagsList { get; } = new();

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<decimal, string> _percentCache = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<decimal, string> _decimalCache = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<decimal, string> _largeDecimalCache = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, string> _largeLongCache = new();

        private string FormatPercent(decimal? val)
        {
            if (!val.HasValue) return "-";
            if (_percentCache.Count > 10000) _percentCache.Clear();
            return _percentCache.GetOrAdd(val.Value, v => $"{v.ToString(WatchlistConstants.FormatPercent)}{WatchlistConstants.PercentSuffix}");
        }

        private string FormatDecimal(decimal? val)
        {
            if (!val.HasValue) return "-";
            if (_decimalCache.Count > 10000) _decimalCache.Clear();
            return _decimalCache.GetOrAdd(val.Value, v => v.ToString(WatchlistConstants.FormatDecimal));
        }

        private string FormatLargeNumber(decimal? val)
        {
            if (!val.HasValue) return "-";
            if (_largeDecimalCache.Count > 10000) _largeDecimalCache.Clear();
            return _largeDecimalCache.GetOrAdd(val.Value, v => v.ToString("N0"));
        }

        private string FormatLargeNumber(long? val)
        {
            if (!val.HasValue) return "-";
            if (_largeLongCache.Count > 10000) _largeLongCache.Clear();
            return _largeLongCache.GetOrAdd(val.Value, v => v.ToString("N0"));
        }
        private string FormatDateTime(DateTime? val) => val.HasValue ? val.Value.ToString("yyyyMMdd") : "";

        public string DisplayReturnOnEquity => FormatPercent(ReturnOnEquity);
        public string DisplayReturnOnAssets => FormatPercent(ReturnOnAssets);
        public string DisplayGrossMargins => FormatPercent(GrossMargins);
        public string DisplayOperatingMargins => FormatPercent(OperatingMargins);
        public string DisplayProfitMargins => FormatPercent(ProfitMargins);
        public string DisplayCurrentRatio => FormatDecimal(CurrentRatio);
        public string DisplayDebtToEquity => FormatDecimal(DebtToEquity);
        public string DisplayEbitda => FormatLargeNumber(Ebitda);
        public string DisplayFreeCashflow => FormatLargeNumber(FreeCashflow);
        public string DisplayOperatingCashflow => FormatLargeNumber(OperatingCashflow);
        public string DisplayTrailingPE => TrailingPE == null || TrailingPE == 0 ? "-" : FormatDecimal(TrailingPE);
        public string DisplayForwardPE => ForwardPE == null || ForwardPE == 0 ? "-" : FormatDecimal(ForwardPE);
        public string DisplayPriceToBook => PriceToBook == null || PriceToBook == 0 ? "-" : FormatDecimal(PriceToBook);
        public string DisplayTrailingEps => FormatDecimal(TrailingEps);
        public string DisplayForwardEps => FormatDecimal(ForwardEps);
        public string DisplayBookValue => FormatDecimal(BookValue);
        public string DisplaySharesOutstanding => SharesOutstanding == null || SharesOutstanding == 0 ? "-" : FormatLargeNumber(SharesOutstanding);
        public string DisplayFloatShares => FloatShares == null || FloatShares == 0 ? "-" : FormatLargeNumber(FloatShares);
        public string DisplayShortRatio => FormatDecimal(ShortRatio);
        public string DisplayShortPercentOfFloat => FormatPercent(ShortPercentOfFloat);
        public string DisplayHeldPercentInsiders => FormatPercent(HeldPercentInsiders);
        public string DisplayHeldPercentInstitutions => FormatPercent(HeldPercentInstitutions);
        public string DisplayLongBusinessSummary => LongBusinessSummary ?? "-";
        public string DisplayFullTimeEmployees => FormatLargeNumber(FullTimeEmployees);
        public string DisplayFiftyTwoWeekHigh => FormatDecimal(FiftyTwoWeekHigh);
        public string DisplayFiftyTwoWeekLow => FormatDecimal(FiftyTwoWeekLow);
        public string DisplayRevenueGrowth => FormatPercent(RevenueGrowth);
        public string DisplayEarningsGrowth => FormatPercent(EarningsGrowth);
        public string DisplayEnterpriseValue => FormatLargeNumber(EnterpriseValue);
        public string DisplayEnterpriseToEbitda => FormatDecimal(EnterpriseToEbitda);
        public string DisplayBeta => FormatDecimal(Beta);
        public string DisplayPayoutRatio => FormatPercent(PayoutRatio);
        public string DisplayDividendRate => FormatDecimal(DividendRate);
        public string DisplayDividendYield => FormatPercent(DividendYield);
        public string DisplayTotalDebt => FormatLargeNumber(TotalDebt);
        public string DisplayTotalCash => FormatLargeNumber(TotalCash);
        public string DisplayTotalRevenue => FormatLargeNumber(TotalRevenue);
        public string DisplayMarketCap => FormatLargeNumber(MarketCap);
        public string DisplayPbrCalculated => FormatDecimal(PbrCalculated);
        public string DisplayDividendYieldCalculated => DividendYieldCalculated.HasValue ? $"{FormatDecimal(DividendYieldCalculated)}%" : "-";
        public string DisplayEarningsYield => EarningsYield.HasValue ? $"{FormatDecimal(EarningsYield)}%" : "-";
        public string DisplayFcfYield => FcfYield.HasValue ? $"{FormatDecimal(FcfYield)}%" : "-";
        public string DisplayFcfMargin => FcfMargin.HasValue ? $"{FormatDecimal(FcfMargin)}%" : "-";
        public string DisplayNetDebt => FormatLargeNumber(NetDebt);
        public string DisplayNetDebtToEbitda => FormatDecimal(NetDebtToEbitda);
        public string DisplayDividendCoverage => FormatDecimal(DividendCoverage);
        public string DisplayPctFromFiftyTwoWeekHigh => PctFromFiftyTwoWeekHigh.HasValue ? $"{FormatDecimal(PctFromFiftyTwoWeekHigh)}%" : "-";
        public string DisplayFloatRatio => FloatRatio.HasValue ? $"{FormatDecimal(FloatRatio)}%" : "-";
        public string DisplayMarketCapPerEmployee => FormatLargeNumber(MarketCapPerEmployee);
        public string DisplayPegRatio => PegRatio == null || PegRatio == 0 ? "-" : FormatDecimal(PegRatio);
        public string DisplayOperatingCashFlowYield => OperatingCashFlowYield.HasValue ? $"{FormatDecimal(OperatingCashFlowYield)}%" : "-";
        public string DisplayNetCashRatio => FormatPercent(NetCashRatio);
        public string DisplayPriceToSalesTrailing12Months => FormatDecimal(PriceToSalesTrailing12Months);
        public string DisplayEnterpriseToRevenue => FormatDecimal(EnterpriseToRevenue);
        public string DisplayEbitdaMargins => FormatPercent(EbitdaMargins);
        public string DisplayQuickRatio => FormatDecimal(QuickRatio);
        public string DisplayAverageVolume => FormatLargeNumber(AverageVolume);
        public string DisplayPriceToCashFlowRatio => FormatDecimal(PriceToCashFlowRatio);
        public string DisplayNetDebtEquityRatio => FormatDecimal(NetDebtEquityRatio);
        public string DisplayFiftyTwoWeekRangePosition => FormatDecimal(FiftyTwoWeekRangePosition);
        public string DisplayDailyTurnoverRate => DailyTurnoverRate.HasValue ? $"{FormatDecimal(DailyTurnoverRate)}%" : "-";
        public string DisplayAverageTurnoverRate => AverageTurnoverRate.HasValue ? $"{FormatDecimal(AverageTurnoverRate)}%" : "-";
        public string DisplayDailyFloatShareTurnoverRatio => DailyFloatShareTurnoverRatio.HasValue ? $"{FormatDecimal(DailyFloatShareTurnoverRatio)}%" : "-";
        public string DisplayAverageFloatTurnover => AverageFloatTurnover.HasValue ? $"{FormatDecimal(AverageFloatTurnover)}%" : "-";
        public string DisplayLastUpdatedUtc => LastUpdatedUtc.HasValue ? FormatDateTime(LastUpdatedUtc.Value.LocalDateTime) : "";
        public string DisplayMetadataLastUpdated => MetadataLastUpdated.HasValue ? FormatDateTime(MetadataLastUpdated.Value.ToLocalTime()) : "";
        public string DisplayTag => Tag ?? "-";

        /// <summary>
        /// Transition guards to ensure deterministic state changes as per strict specifications.
        /// </summary>
        private bool IsValidTransition(LoadStatus to) => (Status, to) switch
        {
            (LoadStatus.Pending, LoadStatus.Loading) => true,
            (LoadStatus.Loading, LoadStatus.Success) => true,
            (LoadStatus.Loading, LoadStatus.Failed) => true,
            (LoadStatus.Loading, LoadStatus.Canceled) => true,
            (LoadStatus.Success, LoadStatus.Loading) => true,
            (LoadStatus.Failed, LoadStatus.Pending) => true,
            (LoadStatus.Canceled, LoadStatus.Pending) => true,
            _ => false
        };

        private void SetStatus(LoadStatus next, string? errorCode = null, string? errorMessage = null)
        {
            if (Status == next) return;

            if (!IsValidTransition(next))
                throw new InvalidOperationException($"Illegal LoadStatus transition: {Status} -> {next}");

            Status = next;
            if (errorCode != null) ErrorCode = errorCode;
            if (errorMessage != null) ErrorMessage = errorMessage;

            if (next is LoadStatus.Success or LoadStatus.Failed)
            {
                if (LastUpdatedUtc == null)
                {
                    LastUpdatedUtc = DateTimeOffset.UtcNow;
                }
            }
        }

        public void MarkLoading() => SetStatus(LoadStatus.Loading);
        public void MarkSuccess() => SetStatus(LoadStatus.Success);
        public void MarkCanceled() => SetStatus(LoadStatus.Canceled);
        public void MarkFailed(string errorCode, string errorMessage) => SetStatus(LoadStatus.Failed, errorCode, errorMessage);
        public void ResetToPending() => SetStatus(LoadStatus.Pending);


        public WatchlistItemViewModel(
            string symbol,
            string name,
            string sector,
            string industry,
            decimal open,
            decimal high,
            decimal low,
            decimal close,
            long volume,
            double changePercent,
            decimal change = 0)
        {
            _symbol = symbol;
            _name = name;
            _sector = sector;
            _industry = industry;
            _open = open;
            _high = high;
            _low = low;
            _close = close;
            _volume = volume;
            _changePercent = changePercent;
            _change = change;
            TagsList.CollectionChanged += (s, e) => UpdateTagString();
            LoadStrategyMetadata(symbol);
        }

        public static StockAnalyzer.Core.Services.IDispatcherService? DispatcherService { get; set; }

        internal Func<WatchlistItemViewModel, MetadataTagEdit, Task>? UserTagEdit { get; set; }
        private long _tagEditRevision;
        private long _symbolGeneration;
        internal readonly record struct TagEditTarget(WatchlistItemViewModel? Row, long Generation)
        {
            internal Task SubmitAsync(object? current, MetadataTagEdit edit) =>
                Row is { } row && ReferenceEquals(current, row) && Generation == Volatile.Read(ref row._symbolGeneration)
                    ? row.EditTagAsync(edit) : Task.CompletedTask;
        }
        internal TagEditTarget CaptureTagEditTarget() => new(this, Volatile.Read(ref _symbolGeneration));
        internal long IssueTagEdit() => Interlocked.Increment(ref _tagEditRevision);
        internal bool IsCurrentTagEdit(long ticket, string symbol) => UserTagEdit is not null &&
            ticket == Volatile.Read(ref _tagEditRevision) && string.Equals(Symbol, symbol, StringComparison.Ordinal);
        internal Task EditTagAsync(MetadataTagEdit edit) => UserTagEdit?.Invoke(this, edit) ?? Task.CompletedTask;

        private bool _isUpdatingTagsList;
        private bool _hasExplicitTagEdit;

        /// <summary>True once stored metadata has been hydrated onto this row or <see cref="Tag"/> has been explicitly assigned, so even an empty/cleared tag overrides snapshot values.</summary>
        internal bool HasAuthoritativeTag => IsMetadataLoaded || _hasExplicitTagEdit;

        partial void OnTagChanged(string? value)
        {
            _hasExplicitTagEdit = true;
            var dispatcher = DispatcherService;
            if (dispatcher == null)
            {
                UpdateTagsListInternal(value);
                return;
            }

            if (dispatcher.CheckAccess())
            {
                UpdateTagsListInternal(value);
            }
            else
            {
                dispatcher.Post(static state => state.Self.UpdateTagsListInternal(state.Value), (Self: this, Value: value));
            }
        }

        private void UpdateTagsListInternal(string? value)
        {
            if (_isUpdatingTagsList) return;
            _isUpdatingTagsList = true;
            try
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    if (TagsList.Count > 0)
                    {
                        TagsList.ReplaceRange(Array.Empty<string>());
                    }
                    return;
                }

                var nextTags = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ReadOnlySpan<char> token in new TagTokenEnumerator(value.AsSpan()))
                {
                    string trimmed = token.ToString();
                    if (seen.Add(trimmed))
                    {
                        nextTags.Add(trimmed);
                    }
                }

                if (nextTags.Count == 0 && TagsList.Count == 0)
                {
                    return;
                }

                TagsList.ReplaceRange(nextTags);
            }
            finally
            {
                _isUpdatingTagsList = false;
            }
        }

        private void UpdateTagString()
        {
            if (_isUpdatingTagsList) return;
            _isUpdatingTagsList = true;
            try
            {
                Tag = TagsList.Count > 0 ? string.Join(",", TagsList) : null;
            }
            finally
            {
                _isUpdatingTagsList = false;
            }
        }

        /// <summary>
        /// Forces a Tag property change notification to trigger layout recalculation
        /// (e.g., when font size changes require chip fitting to be recalculated).
        /// </summary>
        public void NotifyTagLayoutChanged()
        {
            OnPropertyChanged(nameof(Tag));
        }

        /// <summary>
        /// Applies the stored metadata of this symbol to the row: every metadata column, the columns derived from it and a stored strategy value
        /// (a missing stored value never clears one the row already holds). The tag of the metadata replaces the row tag unless it is empty.
        /// </summary>
        internal void ApplyStoredMetadata(StockAnalyzer.Core.Models.Portfolio.TickerMetadata meta)
        {
            ApplyStoredMetadataCore(
                meta,
                StockAnalyzer.Core.Services.UserStrategyMetadataRepository.Instance.GetCachedStrategy(Symbol),
                dirtyFields: null);
        }

        /// <summary>
        /// Core implementation of <see cref="ApplyStoredMetadata"/> that merges stored metadata with an optional
        /// cached strategy item. Because the current UI has no inline row editing for <c>Notes</c> or <c>Reminder</c>,
        /// <paramref name="dirtyFields"/> is retained as a future inline-edit hook while cleared dialog saves normalize
        /// cached strings to <see cref="string.Empty"/> so <c>cachedStrategy?.Notes ?? row.Notes</c> and
        /// <c>cachedStrategy?.Reminder ?? row.Reminder</c> never resurrect stale Parquet values.
        /// </summary>
        internal void ApplyStoredMetadataCore(
            StockAnalyzer.Core.Models.Portfolio.TickerMetadata meta,
            StockAnalyzer.Core.Services.UserStrategyItem? cachedStrategy,
            IReadOnlySet<string>? dirtyFields = null)
        {
            IsMetadataLoaded = true;

            var row = StockAnalyzer.Core.Services.Watchlist.TickerRowCalculator.Compute(
                Symbol,
                meta,
                Close != 0
                    ? new[] { new StockAnalyzer.Core.Models.CandleData(LastUpdatedUtc?.DateTime ?? DateTime.UtcNow, Open, High, Low, Close, Volume) }
                    : null);

            Name = row.Name;
            ShortName = row.ShortName;
            Sector = row.Sector;
            Industry = row.Industry;
            if (!string.IsNullOrEmpty(row.Tag) || string.IsNullOrEmpty(Tag))
            {
                Tag = row.Tag;
            }

            ReturnOnEquity = row.ReturnOnEquity;
            ReturnOnAssets = row.ReturnOnAssets;
            GrossMargins = row.GrossMargins;
            OperatingMargins = row.OperatingMargins;
            ProfitMargins = row.ProfitMargins;
            CurrentRatio = row.CurrentRatio;
            DebtToEquity = row.DebtToEquity;
            Ebitda = row.Ebitda;
            FreeCashflow = row.FreeCashflow;
            OperatingCashflow = row.OperatingCashflow;
            TrailingPE = row.TrailingPE;
            ForwardPE = row.ForwardPE;
            PriceToBook = row.PriceToBook;
            TrailingEps = row.TrailingEps;
            ForwardEps = row.ForwardEps;
            BookValue = row.BookValue;
            SharesOutstanding = row.SharesOutstanding;
            FloatShares = row.FloatShares;
            ShortRatio = row.ShortRatio;
            ShortPercentOfFloat = row.ShortPercentOfFloat;
            HeldPercentInsiders = row.HeldPercentInsiders;
            HeldPercentInstitutions = row.HeldPercentInstitutions;
            LongBusinessSummary = row.LongBusinessSummary;
            FullTimeEmployees = row.FullTimeEmployees;
            FiftyTwoWeekHigh = row.FiftyTwoWeekHigh;
            FiftyTwoWeekLow = row.FiftyTwoWeekLow;
            RevenueGrowth = row.RevenueGrowth;
            EarningsGrowth = row.EarningsGrowth;
            EnterpriseValue = row.EnterpriseValue;
            EnterpriseToEbitda = row.EnterpriseToEbitda;
            Beta = row.Beta;
            PayoutRatio = row.PayoutRatio;
            DividendRate = row.DividendRate;
            DividendYield = row.DividendYield;
            TotalDebt = row.TotalDebt;
            TotalCash = row.TotalCash;
            TotalRevenue = row.TotalRevenue;
            MarketCap = row.MarketCap;
            PbrCalculated = row.PbrCalculated;
            DividendYieldCalculated = row.DividendYieldCalculated;
            EarningsYield = row.EarningsYield;
            FcfYield = row.FcfYield;
            FcfMargin = row.FcfMargin;
            NetDebt = row.NetDebt;
            NetDebtToEbitda = row.NetDebtToEbitda;
            DividendCoverage = row.DividendCoverage;
            PctFromFiftyTwoWeekHigh = row.PctFromFiftyTwoWeekHigh;
            FloatRatio = row.FloatRatio;
            MarketCapPerEmployee = row.MarketCapPerEmployee;
            PegRatio = row.PegRatio;
            OperatingCashFlowYield = row.OperatingCashFlowYield;
            NetCashRatio = row.NetCashRatio;
            PriceToSalesTrailing12Months = row.PriceToSalesTrailing12Months;
            EnterpriseToRevenue = row.EnterpriseToRevenue;
            EbitdaMargins = row.EbitdaMargins;
            QuickRatio = row.QuickRatio;
            AverageVolume = row.AverageVolume;
            PriceToCashFlowRatio = row.PriceToCashFlowRatio;
            NetDebtEquityRatio = row.NetDebtEquityRatio;
            FiftyTwoWeekRangePosition = row.FiftyTwoWeekRangePosition;
            AverageTurnoverRate = row.AverageTurnoverRate;
            AverageFloatTurnover = row.AverageFloatTurnover;

            Region = row.Region;
            QuoteType = row.QuoteType;
            ExchangeTimezoneName = row.ExchangeTimezoneName;
            GmtOffSetMilliseconds = row.GmtOffSetMilliseconds;
            ExDividendDate = row.ExDividendDate;
            LastFiscalYearEnd = row.LastFiscalYearEnd;
            MostRecentQuarter = row.MostRecentQuarter;
            TargetHighPrice = row.TargetHighPrice;
            TargetLowPrice = row.TargetLowPrice;
            TargetMeanPrice = row.TargetMeanPrice;
            TargetMedianPrice = row.TargetMedianPrice;
            RecommendationKey = row.RecommendationKey;
            RecommendationMean = row.RecommendationMean;
            NumberOfAnalystOpinions = row.NumberOfAnalystOpinions;

            if (row.DailyTurnoverRate.HasValue) DailyTurnoverRate = row.DailyTurnoverRate;
            if (row.DailyFloatShareTurnoverRatio.HasValue) DailyFloatShareTurnoverRatio = row.DailyFloatShareTurnoverRatio;

            if (Close == 0 && row.Close != 0)
            {
                Close = row.Close;
                Change = row.Change;
                ChangePercent = row.ChangePercent;
            }

            if (row.Long.HasValue) Long = row.Long;
            if (row.ExitLong.HasValue) ExitLong = row.ExitLong;
            if (row.StopLossLong.HasValue) StopLossLong = row.StopLossLong;
            if (row.Short.HasValue) Short = row.Short;
            if (row.ExitShort.HasValue) ExitShort = row.ExitShort;
            if (row.StopLossShort.HasValue) StopLossShort = row.StopLossShort;
            if (row.IsLong.HasValue) IsLong = row.IsLong;
            if (row.IsTPLong.HasValue) IsTPLong = row.IsTPLong;
            if (row.IsSLLong.HasValue) IsSLLong = row.IsSLLong;
            if (row.IsShort.HasValue) IsShort = row.IsShort;
            if (row.IsTPShort.HasValue) IsTPShort = row.IsTPShort;
            if (row.IsSLShort.HasValue) IsSLShort = row.IsSLShort;

            bool isNotesDirty = dirtyFields != null && dirtyFields.Contains(nameof(Notes));
            if (!isNotesDirty)
            {
                Notes = cachedStrategy?.Notes ?? row.Notes;
            }

            bool isReminderDirty = dirtyFields != null && dirtyFields.Contains(nameof(Reminder));
            if (!isReminderDirty)
            {
                Reminder = cachedStrategy?.Reminder ?? row.Reminder;
            }

            MetadataLastUpdated = row.MetadataLastUpdated;
        }

        private bool _barsRead;

        /// <summary>True once the daily bars of this row were read, or found missing. A row that holds a bar counts as read.</summary>
        internal bool AreBarsRead => _barsRead || StockAnalyzer.Core.Services.Watchlist.FilterRuleEvaluator.HasPriceBar(this);

        internal void MarkBarsRead() => _barsRead = true;

        public object? GetPropertyValue(string propertyName)
        {
            if (string.IsNullOrEmpty(propertyName)) return null;
            return GetRawValue(propertyName);
        }

        public string DisplayOpen => Open == 0 ? "-" : Open.ToString(WatchlistConstants.FormatDecimal);
        public string DisplayHigh => High == 0 ? "-" : High.ToString(WatchlistConstants.FormatDecimal);
        public string DisplayLow => Low == 0 ? "-" : Low.ToString(WatchlistConstants.FormatDecimal);
        public string DisplayClose => Close == 0 ? "-" : Close.ToString(WatchlistConstants.FormatDecimal);
        public string DisplayVolume => Volume == 0 ? "-" : Volume.ToString(WatchlistConstants.FormatInteger);
        public string DisplayChange => Change == 0 ? "-" : Change.ToString(WatchlistConstants.FormatDecimal);
        public string DisplayChangePercent => ChangePercent == 0 ? "-" : $"{ChangePercent.ToString(WatchlistConstants.FormatPercent)}{WatchlistConstants.PercentSuffix}";

        public string GetDisplayValue(string memberName) => memberName switch
        {
            "Symbol" => Symbol,
            "Name" => Name,
            "ShortName" => DisplayShortName,
            "Sector" => DisplaySector,
            "Industry" => DisplayIndustry,
            "Open" => DisplayOpen,
            "High" => DisplayHigh,
            "Low" => DisplayLow,
            "Close" => DisplayClose,
            "Volume" => DisplayVolume,
            "Change" => DisplayChange,
            "ChangePercent" => DisplayChangePercent,
            "ReturnOnEquity" => DisplayReturnOnEquity,
            "ReturnOnAssets" => DisplayReturnOnAssets,
            "GrossMargins" => DisplayGrossMargins,
            "OperatingMargins" => DisplayOperatingMargins,
            "ProfitMargins" => DisplayProfitMargins,
            "CurrentRatio" => DisplayCurrentRatio,
            "DebtToEquity" => DisplayDebtToEquity,
            "Ebitda" => DisplayEbitda,
            "FreeCashflow" => DisplayFreeCashflow,
            "OperatingCashflow" => DisplayOperatingCashflow,
            "TrailingPE" => DisplayTrailingPE,
            "ForwardPE" => DisplayForwardPE,
            "PriceToBook" => DisplayPriceToBook,
            "TrailingEps" => DisplayTrailingEps,
            "ForwardEps" => DisplayForwardEps,
            "BookValue" => DisplayBookValue,
            "SharesOutstanding" => DisplaySharesOutstanding,
            "FloatShares" => DisplayFloatShares,
            "ShortRatio" => DisplayShortRatio,
            "ShortPercentOfFloat" => DisplayShortPercentOfFloat,
            "HeldPercentInsiders" => DisplayHeldPercentInsiders,
            "HeldPercentInstitutions" => DisplayHeldPercentInstitutions,
            "LongBusinessSummary" => DisplayLongBusinessSummary,
            "FullTimeEmployees" => DisplayFullTimeEmployees,
            "FiftyTwoWeekHigh" => DisplayFiftyTwoWeekHigh,
            "FiftyTwoWeekLow" => DisplayFiftyTwoWeekLow,
            "RevenueGrowth" => DisplayRevenueGrowth,
            "EarningsGrowth" => DisplayEarningsGrowth,
            "EnterpriseValue" => DisplayEnterpriseValue,
            "EnterpriseToEbitda" => DisplayEnterpriseToEbitda,
            "Beta" => DisplayBeta,
            "PayoutRatio" => DisplayPayoutRatio,
            "DividendRate" => DisplayDividendRate,
            "DividendYield" => DisplayDividendYield,
            "TotalDebt" => DisplayTotalDebt,
            "TotalCash" => DisplayTotalCash,
            "TotalRevenue" => DisplayTotalRevenue,
            "MarketCap" => DisplayMarketCap,
            "PbrCalculated" => DisplayPbrCalculated,
            "DividendYieldCalculated" => DisplayDividendYieldCalculated,
            "EarningsYield" => DisplayEarningsYield,
            "FcfYield" => DisplayFcfYield,
            "FcfMargin" => DisplayFcfMargin,
            "NetDebt" => DisplayNetDebt,
            "NetDebtToEbitda" => DisplayNetDebtToEbitda,
            "DividendCoverage" => DisplayDividendCoverage,
            "PctFromFiftyTwoWeekHigh" => DisplayPctFromFiftyTwoWeekHigh,
            "FloatRatio" => DisplayFloatRatio,
            "MarketCapPerEmployee" => DisplayMarketCapPerEmployee,
            "PegRatio" => DisplayPegRatio,
            "OperatingCashFlowYield" => DisplayOperatingCashFlowYield,
            "NetCashRatio" => DisplayNetCashRatio,
            "PriceToSalesTrailing12Months" => DisplayPriceToSalesTrailing12Months,
            "EnterpriseToRevenue" => DisplayEnterpriseToRevenue,
            "EbitdaMargins" => DisplayEbitdaMargins,
            "QuickRatio" => DisplayQuickRatio,
            "AverageVolume" => DisplayAverageVolume,
            "PriceToCashFlowRatio" => DisplayPriceToCashFlowRatio,
            "NetDebtEquityRatio" => DisplayNetDebtEquityRatio,
            "FiftyTwoWeekRangePosition" => DisplayFiftyTwoWeekRangePosition,
            "DailyTurnoverRate" => DisplayDailyTurnoverRate,
            "AverageTurnoverRate" => DisplayAverageTurnoverRate,
            "DailyFloatShareTurnoverRatio" => DisplayDailyFloatShareTurnoverRatio,
            "AverageFloatTurnover" => DisplayAverageFloatTurnover,
            "Region" => DisplayRegion,
            "QuoteType" => DisplayQuoteType,
            "ExchangeTimezoneName" => DisplayExchangeTimezoneName,
            "GmtOffSetMilliseconds" => DisplayGmtOffSetMilliseconds,
            "ExDividendDate" => DisplayExDividendDate,
            "LastFiscalYearEnd" => DisplayLastFiscalYearEnd,
            "MostRecentQuarter" => DisplayMostRecentQuarter,
            "TargetHighPrice" => DisplayTargetHighPrice,
            "TargetLowPrice" => DisplayTargetLowPrice,
            "TargetMeanPrice" => DisplayTargetMeanPrice,
            "TargetMedianPrice" => DisplayTargetMedianPrice,
            "RecommendationKey" => DisplayRecommendationKey,
            "RecommendationMean" => DisplayRecommendationMean,
            "NumberOfAnalystOpinions" => DisplayNumberOfAnalystOpinions,
            "LastUpdatedUtc" => DisplayLastUpdatedUtc,
            "MetadataLastUpdated" => DisplayMetadataLastUpdated,
            "Tag" => DisplayTag,
            "IsLong" => DisplayIsLong,
            "IsTPLong" => DisplayIsTPLong,
            "IsSLLong" => DisplayIsSLLong,
            "IsShort" => DisplayIsShort,
            "IsTPShort" => DisplayIsTPShort,
            "IsSLShort" => DisplayIsSLShort,
            _ => "-"
        };

        /// <summary>
        /// Dictionary holding dynamic calculated values for screening indicators (keyed by MemberName).
        /// </summary>
        public System.Collections.Generic.Dictionary<string, object?> DynamicIndicatorValues { get; } = new();

        /// <summary>
        /// Indexer allowing XAML / Avalonia bindings to bind to arbitrary column values, including dynamic metrics (e.g. "[Metric_TotalPnL]").
        /// </summary>
        public object? this[string memberName] => DynamicIndicatorValues.TryGetValue(memberName, out var dynamicVal)
            ? dynamicVal
            : GetRawValue(memberName);

        /// <summary>
        /// Sets a dynamic backtest metric value and raises indexer property notification so bindings update immediately.
        /// </summary>
        public void SetMetricValue(string memberName, object? value)
        {
            DynamicIndicatorValues[memberName] = value;
            OnPropertyChanged(memberName);
            OnPropertyChanged($"Item[{memberName}]");
            OnPropertyChanged("Item[]");
            OnPropertyChanged("Item");
            OnPropertyChanged(string.Empty);
        }

        /// <summary>
        /// Sets multiple dynamic backtest metric values in bulk and raises property change notifications once,
        /// minimizing UI thread notification overhead.
        /// </summary>
        public void SetMetricValues(System.Collections.Generic.IReadOnlyDictionary<string, object?> values)
        {
            if (values == null || values.Count == 0) return;

            foreach (var kvp in values)
            {
                DynamicIndicatorValues[kvp.Key] = kvp.Value;
                OnPropertyChanged(kvp.Key);
                OnPropertyChanged($"Item[{kvp.Key}]");
            }
            OnPropertyChanged("Item[]");
            OnPropertyChanged("Item");
            OnPropertyChanged(string.Empty);
        }

        /// <summary>
        /// Clears all dynamic backtest metric values and raises indexer property notification so cells revert to null/"-".
        /// </summary>
        public void ClearMetricValues()
        {
            var metricKeys = DynamicIndicatorValues.Keys
                .Where(k => k.StartsWith("Metric_", StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var key in metricKeys)
            {
                DynamicIndicatorValues.Remove(key);
                OnPropertyChanged(key);
                OnPropertyChanged($"Item[{key}]");
            }
            OnPropertyChanged("Item[]");
            OnPropertyChanged("Item");
            OnPropertyChanged(string.Empty);
        }

        public IComparable? GetRawValue(string memberName) => memberName switch
        {
            "Symbol" => Symbol,
            "Name" => Name,
            "ShortName" or "Short Name" => ShortName,
            "Sector" => Sector,
            "Industry" => Industry,
            "Open" => Open,
            "High" => High,
            "Low" => Low,
            "Close" => Close,
            "Volume" => Volume,
            "Change" => Change,
            "ChangePercent" or "Change %" => ChangePercent,
            "ReturnOnEquity" or "ROE" => ReturnOnEquity,
            "ReturnOnAssets" or "ROA" => ReturnOnAssets,
            "GrossMargins" or "Gross Margin" => GrossMargins,
            "OperatingMargins" or "Operating Margin" => OperatingMargins,
            "ProfitMargins" or "Profit Margin" => ProfitMargins,
            "CurrentRatio" => CurrentRatio,
            "DebtToEquity" or "D/E Ratio" => DebtToEquity,
            "Ebitda" or "EBITDA" => Ebitda,
            "FreeCashflow" or "Free Cash Flow" => FreeCashflow,
            "OperatingCashflow" or "Operating Cash Flow" => OperatingCashflow,
            "TrailingPE" or "Trailing P/E" => TrailingPE,
            "ForwardPE" or "Forward P/E" => ForwardPE,
            "PriceToBook" or "P/B Ratio" => PriceToBook,
            "TrailingEps" or "Trailing EPS" or "EPS" => TrailingEps,
            "ForwardEps" or "Forward EPS" => ForwardEps,
            "BookValue" or "Book Value" or "Book Value Per Share" or "BPS" => BookValue,
            "SharesOutstanding" or "Shares Outstanding" => SharesOutstanding,
            "FloatShares" or "Float Shares" => FloatShares,
            "ShortRatio" or "Short Ratio" or "Days to Cover" => ShortRatio,
            "ShortPercentOfFloat" or "Short % Float" or "Short Interest % of Float" => ShortPercentOfFloat,
            "HeldPercentInsiders" or "Insider Held %" or "Insider Ownership %" => HeldPercentInsiders,
            "HeldPercentInstitutions" or "Inst Held %" or "Institutional Ownership %" => HeldPercentInstitutions,
            "LongBusinessSummary" => LongBusinessSummary,
            "FullTimeEmployees" or "Full Time Employees" or "Employees" => FullTimeEmployees,
            "FiftyTwoWeekHigh" or "52W High" or "52-Week High" => FiftyTwoWeekHigh,
            "FiftyTwoWeekLow" or "52W Low" or "52-Week Low" => FiftyTwoWeekLow,
            "RevenueGrowth" or "Revenue Growth" => RevenueGrowth,
            "EarningsGrowth" or "Earnings Growth" => EarningsGrowth,
            "EnterpriseValue" or "EV" => EnterpriseValue,
            "EnterpriseToEbitda" or "EV/EBITDA" => EnterpriseToEbitda,
            "Beta" => Beta,
            "PayoutRatio" or "Payout Ratio" => PayoutRatio,
            "DividendRate" or "Dividend Rate" or "Dividend per Share" => DividendRate,
            "DividendYield" or "Dividend Yield" => DividendYield,
            "TotalDebt" or "Total Debt" => TotalDebt,
            "TotalCash" or "Total Cash" => TotalCash,
            "TotalRevenue" or "Total Revenue" => TotalRevenue,
            "MarketCap" or "Market Cap" => MarketCap,
            "PbrCalculated" or "P/B (Live)" or "P/B (Calculated)" => PbrCalculated,
            "DividendYieldCalculated" or "Div Yield (Live)" or "Div Yield (Calc)" => DividendYieldCalculated,
            "EarningsYield" or "Earnings Yield" => EarningsYield,
            "FcfYield" or "FCF Yield" => FcfYield,
            "FcfMargin" or "FCF Margin" => FcfMargin,
            "NetDebt" or "Net Debt" => NetDebt,
            "NetDebtToEbitda" or "Net Debt/EBITDA" or "Net Debt / EBITDA" => NetDebtToEbitda,
            "DividendCoverage" or "Dividend Coverage" or "Div Coverage" => DividendCoverage,
            "PctFromFiftyTwoWeekHigh" or "% Off 52W High" or "% from 52W High" => PctFromFiftyTwoWeekHigh,
            "FloatRatio" or "Float Ratio" => FloatRatio,
            "MarketCapPerEmployee" or "Market Cap/Employee" or "Market Cap / Employee" => MarketCapPerEmployee,
            "PegRatio" or "PEG Ratio" or "PEG" => PegRatio,
            "PriceToSalesTrailing12Months" or "P/S (TTM)" or "P/S" => PriceToSalesTrailing12Months,
            "EnterpriseToRevenue" or "EV/Revenue" => EnterpriseToRevenue,
            "EbitdaMargins" or "EBITDA Margin" => EbitdaMargins,
            "QuickRatio" or "Quick Ratio" => QuickRatio,
            "AverageVolume" or "Average Volume" or "Avg Volume" => AverageVolume,
            "PriceToCashFlowRatio" or "P/CF Ratio" => PriceToCashFlowRatio,
            "NetDebtEquityRatio" or "Net D/E Ratio" => NetDebtEquityRatio,
            "FiftyTwoWeekRangePosition" or "52W Range Position" or "52W Range Pos." => FiftyTwoWeekRangePosition,
            "DailyTurnoverRate" or "Daily Turnover %" or "Turnover Rate" => DailyTurnoverRate,
            "AverageTurnoverRate" or "Avg Turnover %" or "Avg Turnover Rate" => AverageTurnoverRate,
            "DailyFloatShareTurnoverRatio" or "Float Turnover Rate" => DailyFloatShareTurnoverRatio,
            "AverageFloatTurnover" or "Avg Float Turnover Rate" => AverageFloatTurnover,
            "Region" => Region,
            "QuoteType" => QuoteType,
            "ExchangeTimezoneName" => ExchangeTimezoneName,
            "GmtOffSetMilliseconds" => GmtOffSetMilliseconds,
            "ExDividendDate" => ExDividendDate,
            "LastFiscalYearEnd" => LastFiscalYearEnd,
            "MostRecentQuarter" => MostRecentQuarter,
            "TargetHighPrice" or "Target High" => TargetHighPrice,
            "TargetLowPrice" or "Target Low" => TargetLowPrice,
            "TargetMeanPrice" or "Target Mean" => TargetMeanPrice,
            "TargetMedianPrice" or "Target Median" => TargetMedianPrice,
            "RecommendationKey" => RecommendationKey,
            "RecommendationMean" => RecommendationMean,
            "NumberOfAnalystOpinions" => NumberOfAnalystOpinions,
            "LastUpdatedUtc" => LastUpdatedUtc,
            "MetadataLastUpdated" => MetadataLastUpdated,
            "Tag" => Tag,
            "Long" => Long,
            "ExitLong" or "Exit Long" or "TP Long" or "Take Profit Long" => ExitLong,
            "StopLossLong" or "Stop Loss Long" or "SL Long" => StopLossLong,
            "Short" => Short,
            "ExitShort" or "Exit Short" or "TP Short" or "Take Profit Short" => ExitShort,
            "StopLossShort" or "Stop Loss Short" or "SL Short" => StopLossShort,
            "EntryPrice" => Long,
            "TargetPrice" => ExitLong,
            "StopLoss" => StopLossLong,
            "IsLong" => IsLong,
            "IsTPLong" => IsTPLong,
            "IsSLLong" => IsSLLong,
            "IsShort" => IsShort,
            "IsTPShort" => IsTPShort,
            "IsSLShort" => IsSLShort,
            "RsRating" or "RS Rating" => RsRating,
            _ => DynamicIndicatorValues.TryGetValue(memberName, out var dynamicVal)
                ? (dynamicVal as IComparable ?? (dynamicVal is MetricValue mv ? (mv.Status == MetricStatus.Valid ? mv.Value : (mv.Status == MetricStatus.PositiveInfinity ? decimal.MaxValue : null)) : null))
                : GetRawValueReflectionFallback(memberName)
        };

        private static readonly (System.Reflection.PropertyInfo Prop, string CleanedName)[] _preNormalizedWatchlistProperties =
            Array.ConvertAll(
                typeof(WatchlistItemViewModel).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance),
                p => (p, NormalizePropertyName(p.Name)));

        private static string NormalizePropertyName(string s)
        {
            return s.Replace(" ", "").Replace("-", "").Replace("_", "").Replace("/", "").Replace("%", "").Replace("(TTM)", "").Replace("Ratio", "").ToLowerInvariant();
        }

        private IComparable? GetRawValueReflectionFallback(string memberName)
        {
            if (string.IsNullOrWhiteSpace(memberName)) return null;

            try
            {
                var prop = _watchlistPropertyCache.GetOrAdd(memberName, key =>
                {
                    string cleanedTarget = NormalizePropertyName(key);
                    for (int i = 0; i < _preNormalizedWatchlistProperties.Length; i++)
                    {
                        var entry = _preNormalizedWatchlistProperties[i];
                        if (entry.CleanedName == cleanedTarget || entry.Prop.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                        {
                            return entry.Prop;
                        }
                    }
                    return null;
                });

                if (prop != null)
                {
                    var val = prop.GetValue(this);
                    if (val is IComparable comp) return comp;
                }
            }
            catch { }

            return null;
        }
    }
}
