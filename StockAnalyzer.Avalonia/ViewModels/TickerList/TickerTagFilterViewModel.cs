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

    [ObservableProperty]
    private bool _isSearching;

    [ObservableProperty]
    private bool _isQueryLimitExceeded;

    [ObservableProperty]
    private QuickFilterState _state = QuickFilterState.Idle;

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
        IsQueryLimitExceeded = false;
        LocalizationManager.Instance.LocaleChanged -= OnLocaleChanged;
    }
}
