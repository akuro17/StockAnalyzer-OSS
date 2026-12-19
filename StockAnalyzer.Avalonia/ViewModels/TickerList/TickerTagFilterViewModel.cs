using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;

namespace StockAnalyzer.Avalonia.ViewModels.TickerList;

public enum QuickFilterScope
{
    Basic = 0,
    Extended = 1
}

public enum QuickFilterState
{
    Idle = 0,
    Debouncing = 1,
    Searching = 2,
    Disposed = 3
}

public enum QuickFilterOutcome
{
    None = 0,
    Matches = 1,
    NoMatches = 2,
    QueryRejected = 3,
    Failed = 4
}

/// <summary>
/// Backs the Tickers tab's right-column "Ticker / Tag" filter (docs/sa_implementation_plan_TickerTagFilter_Redo
/// Phase 2). <see cref="FilterText"/> is applied directly as the filter condition on every change -
/// there is no separate "commit a suggestion" step - while <see cref="AvailableSuggestions"/> (ticker
/// symbols and registered tags combined) drives the AutoCompleteBox's suggestion popup.
/// </summary>
/// <remarks>
/// sa_improve (constraint-check follow-up, docs/sa_constraint_check_TickerTagFilter_20260923):
/// takes its data source and filter-apply callback as constructor delegates rather than holding a
/// direct reference to the owning <c>TickerListViewModel</c>, so this type can be constructed and
/// unit-tested without a full owner instance.
/// </remarks>
public sealed partial class TickerTagFilterViewModel : ObservableObject, IDisposable
{
    private readonly Action<string?> _applyFilter;
    private readonly Func<IReadOnlyList<string>> _getTickerSymbols;
    private readonly Func<IEnumerable<string>> _getExistingTags;
    private readonly Action<QuickFilterScope>? _onScopeChanged;
    private readonly Action? _onEscapePressed;
    private bool _isDisposed;

    public BulkObservableCollection<TickerTagFilterSuggestion> AvailableSuggestions { get; } = new();

    [ObservableProperty]
    private string? _filterText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExtendedScope))]
    [NotifyPropertyChangedFor(nameof(ScopeToggleLabel))]
    [NotifyPropertyChangedFor(nameof(WatermarkText))]
    private QuickFilterScope _scope = QuickFilterScope.Basic;

    public bool IsExtendedScope
    {
        get => Scope == QuickFilterScope.Extended;
        set => Scope = value ? QuickFilterScope.Extended : QuickFilterScope.Basic;
    }

    private bool _isSearching;
    private bool _isQueryLimitExceeded;
    private QuickFilterState _state = QuickFilterState.Idle;

    public bool IsSearching { get => _isSearching; set => SetProperty(ref _isSearching, value); }
    public bool IsQueryLimitExceeded { get => _isQueryLimitExceeded; set => SetProperty(ref _isQueryLimitExceeded, value); }
    public QuickFilterState State { get => _state; set => SetProperty(ref _state, value); }

    private QuickFilterOutcome _outcome;

    public QuickFilterOutcome Outcome => _outcome;

    public bool HasStatusText => Outcome is QuickFilterOutcome.NoMatches or QuickFilterOutcome.QueryRejected or QuickFilterOutcome.Failed;

    public string StatusText => Outcome switch
    {
        QuickFilterOutcome.NoMatches => LocalizationManager.Instance["TickerList_TickerTagFilter_Outcome_NoMatches"],
        QuickFilterOutcome.QueryRejected => LocalizationManager.Instance["TickerList_TickerTagFilter_Outcome_QueryRejected"],
        QuickFilterOutcome.Failed => LocalizationManager.Instance["TickerList_TickerTagFilter_Outcome_Failed"],
        _ => string.Empty
    };

    internal void SetSearchPresentation(QuickFilterState state, QuickFilterOutcome outcome = QuickFilterOutcome.None,
        bool? queryLimitExceeded = null)
    {
        if (state != QuickFilterState.Idle)
            outcome = QuickFilterOutcome.None;
        bool searching = state == QuickFilterState.Searching;
        bool limit = queryLimitExceeded ?? _isQueryLimitExceeded;
        bool searchingChanged = _isSearching != searching;
        bool stateChanged = _state != state;
        bool outcomeChanged = _outcome != outcome;
        bool limitChanged = _isQueryLimitExceeded != limit;

        // Observers may synchronously clear or start another request. Commit the entire presentation before the first notification;
        // this call performs no state writes after an observer can replace it.
        _isSearching = searching;
        _state = state;
        _outcome = outcome;
        _isQueryLimitExceeded = limit;
        if (searchingChanged) OnPropertyChanged(nameof(IsSearching));
        if (stateChanged) OnPropertyChanged(nameof(State));
        if (outcomeChanged)
        {
            OnPropertyChanged(nameof(Outcome));
            OnPropertyChanged(nameof(HasStatusText));
            OnPropertyChanged(nameof(StatusText));
        }
        if (limitChanged) OnPropertyChanged(nameof(IsQueryLimitExceeded));
    }

    public string ScopeToggleLabel =>
        LocalizationManager.Instance[
            Scope == QuickFilterScope.Extended
                ? "TickerList_TickerTagFilter_Scope_Extended"
                : "TickerList_TickerTagFilter_Scope_Basic"];

    public string WatermarkText =>
        LocalizationManager.Instance[
            Scope == QuickFilterScope.Extended
                ? "TickerList_TickerTagFilter_ExtendedPlaceholder"
                : "TickerList_TickerTagFilter_Placeholder"];

    public string QueryLimitExceededToolTip =>
        LocalizationManager.Instance["TickerList_TickerTagFilter_LimitExceeded_ToolTip"];

    public TickerTagFilterViewModel(
        Action<string?> applyFilter,
        Func<IReadOnlyList<string>> getTickerSymbols,
        Func<IEnumerable<string>> getExistingTags,
        Action<QuickFilterScope>? onScopeChanged = null,
        Action? onEscapePressed = null)
    {
        _applyFilter = applyFilter ?? throw new ArgumentNullException(nameof(applyFilter));
        _getTickerSymbols = getTickerSymbols ?? throw new ArgumentNullException(nameof(getTickerSymbols));
        _getExistingTags = getExistingTags ?? throw new ArgumentNullException(nameof(getExistingTags));
        _onScopeChanged = onScopeChanged;
        _onEscapePressed = onEscapePressed;
        LocalizationManager.Instance.LocaleChanged += OnLocaleChanged;
    }

    partial void OnFilterTextChanged(string? value) => _applyFilter(value);

    partial void OnScopeChanged(QuickFilterScope value)
    {
        if (string.IsNullOrWhiteSpace(FilterText))
        {
            return;
        }

        _onScopeChanged?.Invoke(value);
    }

    /// <summary>
    /// Immediately clears the filter text and cancels any in-flight search (0 ms reset).
    /// </summary>
    public void ClearFilterImmediate()
    {
        // A standalone filter has no owner to reset the query limit together with its presentation.
        if (_onEscapePressed is null)
            IsQueryLimitExceeded = false;
        if (!string.IsNullOrEmpty(FilterText))
        {
            FilterText = string.Empty;
        }
        else
        {
            _onEscapePressed?.Invoke();
        }
    }

    public void NotifyLocalizationChanged()
    {
        OnPropertyChanged(nameof(ScopeToggleLabel));
        OnPropertyChanged(nameof(WatermarkText));
        OnPropertyChanged(nameof(QueryLimitExceededToolTip));
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnLocaleChanged(object? sender, EventArgs e)
    {
        NotifyLocalizationChanged();
    }

    /// <summary>Rebuilds <see cref="AvailableSuggestions"/> from the current ticker symbols and
    /// registered tags in one <see cref="BulkObservableCollection{T}.ReplaceRange"/> call (single Reset
    /// notification) instead of a Clear+per-item Add loop. Called whenever either source changes
    /// (ticker load, tag add/remove).</summary>
    public void RebuildAvailableSuggestions()
    {
        AvailableSuggestions.ReplaceRange(
            _getTickerSymbols().Select(TickerTagFilterSuggestion.ForTicker)
                .Concat(_getExistingTags().Select(TickerTagFilterSuggestion.ForTag)));
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        SetSearchPresentation(QuickFilterState.Disposed, queryLimitExceeded: false);
        LocalizationManager.Instance.LocaleChanged -= OnLocaleChanged;
    }
}
