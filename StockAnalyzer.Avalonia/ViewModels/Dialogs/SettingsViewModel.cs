using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Avalonia.Models;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

public partial class SettingsViewModel : ViewModelBase, IDisposable
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly Dictionary<string, ISettingsPageViewModel> _pageCache = new();
    private bool _isSaved;
    private bool _discardAccepted;
    private bool _isSaving;
    private bool _isDisposed;

    public event Action? RequestClose;

    [ObservableProperty]
    private ISettingsPageViewModel? _currentPage;

    [ObservableProperty]
    private SettingsCategory? _selectedCategory;

    public IReadOnlyList<SettingsCategory> Categories => SettingsConstants.Categories;

    public string AppVersion => $"v{Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}{SettingsConstants.VersionSuffix}";

    public bool IsAnyModified => _pageCache.Values.Any(p => p.IsModified);

    public SettingsViewModel(IServiceProvider serviceProvider, ILogger<SettingsViewModel>? logger = null)
    {
        _serviceProvider = serviceProvider;
        _logger = logger ?? NullLogger<SettingsViewModel>.Instance;

        // Initialize with first category
        SelectedCategory = Categories.FirstOrDefault();
    }

    partial void OnSelectedCategoryChanged(SettingsCategory? value)
    {
        if (_isDisposed || value == null) return;

        // Note: Even if !IsImplemented, we navigate to the placeholder now.
        NavigateTo(value.Key);
    }

    private void NavigateTo(string key)
    {
        if (_isDisposed) return;

        // Check cache first for ALL categories
        if (_pageCache.TryGetValue(key, out var cachedPage))
        {
            // A cached About page shows the environment as of its last probe; packages may have been installed from another page since.
            if (cachedPage is AboutSettingsViewModel about)
            {
                _ = about.RefreshEnvironmentStatusAsync();
            }
            if (cachedPage is TrainingResourceSettingsViewModel trainingResources)
            {
                trainingResources.Activate();
            }
        }
        else
        {
            _logger.LogDebug("Resolving settings page for key: {Key}", key);

            // Resolve page via DI based on key
            cachedPage = key switch
            {
                // Main Categories
                SettingsConstants.Keys.Theme => _serviceProvider.GetRequiredService<ThemeSettingsViewModel>(),
                SettingsConstants.Keys.Fonts => _serviceProvider.GetRequiredService<FontsSettingsViewModel>(),
                SettingsConstants.Keys.Python => _serviceProvider.GetRequiredService<PythonSettingsViewModel>(),
                SettingsConstants.Keys.AIPredictions => _serviceProvider.GetRequiredService<AIPredictionsSettingsViewModel>(),
                SettingsConstants.Keys.Backtest => _serviceProvider.GetRequiredService<BacktestSettingsViewModel>(),
                SettingsConstants.Keys.PairResearch => _serviceProvider.GetRequiredService<PairResearchSettingsViewModel>(),
                SettingsConstants.Keys.McpServer => _serviceProvider.GetRequiredService<McpServerSettingsViewModel>(),
                SettingsConstants.Keys.BacktestMcpServer => _serviceProvider.GetRequiredService<McpServerSettingsViewModel>(),
                SettingsConstants.Keys.Performance => _serviceProvider.GetRequiredService<PerformanceSettingsViewModel>(),
                SettingsConstants.Keys.TrainingWizard => _serviceProvider.GetRequiredService<TrainingResourceSettingsViewModel>(),
                SettingsConstants.Keys.Tickers => _serviceProvider.GetRequiredService<TickersSettingsViewModel>(),
                SettingsConstants.Keys.Notes => _serviceProvider.GetRequiredService<NotesSettingsViewModel>(),
                SettingsConstants.Keys.SeasonalityChart => _serviceProvider.GetRequiredService<SeasonalitySettingsViewModel>(),
                SettingsConstants.Keys.ScatterAnalysis => _serviceProvider.GetRequiredService<ScatterAnalysisSettingsViewModel>(),
                SettingsConstants.Keys.Chart => _serviceProvider.GetRequiredService<ChartGeneralSettingsViewModel>(),

                // Chart Sub-categories
                SettingsConstants.Keys.ChartDrawing => _serviceProvider.GetRequiredService<DrawingSettingsViewModel>(),
                SettingsConstants.Keys.ChartCandlestick => _serviceProvider.GetRequiredService<CandlestickSettingsViewModel>(),
                SettingsConstants.Keys.ChartOhlcBar => _serviceProvider.GetRequiredService<OhlcBarSettingsViewModel>(),
                SettingsConstants.Keys.ChartRenko => _serviceProvider.GetRequiredService<RenkoSettingsViewModel>(),
                SettingsConstants.Keys.ChartKagi => _serviceProvider.GetRequiredService<KagiSettingsViewModel>(),
                SettingsConstants.Keys.ChartPnf => _serviceProvider.GetRequiredService<PnfSettingsViewModel>(),
                SettingsConstants.Keys.ChartLine => _serviceProvider.GetRequiredService<LineSettingsViewModel>(),
                SettingsConstants.Keys.ChartArea => _serviceProvider.GetRequiredService<AreaSettingsViewModel>(),
                SettingsConstants.Keys.ChartDot => _serviceProvider.GetRequiredService<DotSettingsViewModel>(),
                SettingsConstants.Keys.ChartHeikinAshi => _serviceProvider.GetRequiredService<HeikinAshiSettingsViewModel>(),
                SettingsConstants.Keys.ChartTlb => _serviceProvider.GetRequiredService<ThreeLineBreakSettingsViewModel>(),
                SettingsConstants.Keys.ChartRelativePerformance => _serviceProvider.GetRequiredService<RelativePerformanceSettingsViewModel>(),
                SettingsConstants.Keys.ChartReverseWatch => _serviceProvider.GetRequiredService<ReverseWatchSettingsViewModel>(),

                SettingsConstants.Keys.About => _serviceProvider.GetRequiredService<AboutSettingsViewModel>(),

                // Fallback
                _ => _serviceProvider.GetRequiredService<PlaceholderSettingsViewModel>()
            };

            if (cachedPage != null)
            {
                _pageCache[key] = cachedPage;
                cachedPage.PropertyChanged += OnPagePropertyChanged;
            }
        }

        if (cachedPage != null)
        {
            CurrentPage = cachedPage;
        }
    }

    // Removed SetCurrentPage(page, isTransient) as it is no longer needed.
    // All pages are now cached in _pageCache for the duration of the dialog session
    // and are disposed in the SettingsViewModel.Dispose method.

    private void OnPagePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISettingsPageViewModel.IsModified))
        {
            OnPropertyChanged(nameof(IsAnyModified));
        }
    }

    /// <summary>Apply is always enabled (owner decision; it deliberately departs from SA_UI_SUBWINDOW_STANDARD 5.2) and saves only the modified pages.</summary>
    [RelayCommand]
    private async Task SaveAllChanges()
    {
        await SavePagesAsync();
    }

    private async Task<bool> SavePagesAsync()
    {
        if (_isDisposed || _isSaving) return false;
        _isSaving = true;
        try
        {
            foreach (var page in _pageCache.Values.Where(p => p.IsModified))
            {
                if (page is ITransactionalSettingsPage transactional)
                {
                    if (!await transactional.TrySaveChangesAsync()) return false;
                }
                else
                {
                    await page.SaveChangesAsync();
                }
            }
            _isSaved = true;
            OnPropertyChanged(nameof(IsAnyModified));
            return true;
        }
        finally
        {
            _isSaving = false;
        }
    }

    [RelayCommand]
    private async Task SaveAndClose()
    {
        if (await SavePagesAsync()) RequestClose?.Invoke();
    }

    [RelayCommand]
    private void RevertAllChanges()
    {
        if (_isDisposed || _isSaving) return;

        foreach (var page in _pageCache.Values)
        {
            page.RevertChanges();
        }
        OnPropertyChanged(nameof(IsAnyModified));
    }

    /// <summary>True while closing would silently lose changes: the window then asks first (Cancel button, Esc and the close button share this path).</summary>
    public bool NeedsDiscardConfirmation => !_discardAccepted && !_isSaving && IsAnyModified;

    /// <summary>
    /// Cancel: with unsaved changes the owner confirms first (SA_UI_SUBWINDOW_STANDARD 5.2); a "no" keeps the window open and the changes.
    /// A confirmed or unnecessary discard reverts every page and closes.
    /// </summary>
    [RelayCommand]
    private async Task DiscardAndClose()
    {
        if (_isSaving) return;
        if (NeedsDiscardConfirmation && !await ConfirmDiscardAsync()) return;
        _discardAccepted = true;
        RevertAllChanges();
        RequestClose?.Invoke();
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        var dialogs = _serviceProvider.GetService<StockAnalyzer.Avalonia.Services.IDialogService>();
        if (dialogs is null) return true; // no dialog service (design time): nothing to ask with
        return await dialogs.ShowConfirmationAsync(
            StockAnalyzer.Avalonia.Services.LocalizationManager.Instance["Settings_DiscardConfirm_Title"],
            StockAnalyzer.Avalonia.Services.LocalizationManager.Instance["Settings_DiscardConfirm_Message"]);
    }

    [RelayCommand]
    private void ResetCurrentPage()
    {
        if (_isDisposed || _isSaving) return;
        CurrentPage?.ResetToDefault();
    }

    public bool OnClosing()
    {
        if (_isDisposed) return true;
        if (_isSaving || _pageCache.Values.OfType<ITransactionalSettingsPage>().Any(p => p.IsSaveInProgress))
            return false;
        foreach (var page in _pageCache.Values.OfType<ITransactionalSettingsPage>())
            page.RestoreSavedPreviewOnClose();
        if (!_isSaved || IsAnyModified)
        {
            // Also after an Apply: what was edited since then is not saved either.
            RevertAllChanges();
        }
        return true;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        foreach (var page in _pageCache.Values)
        {
            page.PropertyChanged -= OnPagePropertyChanged;
            if (page is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
        _pageCache.Clear();
        GC.SuppressFinalize(this);
    }
}
