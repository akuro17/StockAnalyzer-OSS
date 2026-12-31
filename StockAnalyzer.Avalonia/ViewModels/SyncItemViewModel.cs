using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.ViewModels
{
    /// <summary>
    /// ViewModel for an individual synchronization item in the progress grid.
    /// </summary>
    public partial class SyncItemViewModel : ObservableObject
    {
        private readonly SyncItemModel _model;
        private readonly IDispatcherService? _dispatcherService;

        public SyncItemViewModel(SyncItemModel model, IDispatcherService? dispatcherService = null)
        {
            _model = model;
            _dispatcherService = dispatcherService;
            _status = model.Status;
            _progress = model.Progress;
            string? localizedSummary = ResolveLocalizedSummary(model);
            _progressText = model.Status == SyncStatus.Error ? (localizedSummary ?? "Error") : model.ProgressText;
            _errorMessage = model.ErrorMessage;
            _errorSummary = localizedSummary;
            _errorTooltip = model.ErrorTooltip;
            _lastUpdatedText = model.LastUpdated?.ToString("HH:mm:ss") ?? "-";

            RetryCommand = new AsyncRelayCommand(OnRetry, CanRetry);
            SubscribeWeakLocaleChanged(this);
        }

        /// <summary>
        /// Reusable progress reporter instance to avoid allocations during retry.
        /// </summary>
        public IProgress<int>? ProgressReporter { get; set; }

        /// <summary>
        /// Stock symbol.
        /// </summary>
        public string Symbol => _model.Symbol;

        /// <summary>
        /// Data period.
        /// </summary>
        public string Period => _model.Period;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
        [NotifyPropertyChangedFor(nameof(HasError))]
        private SyncStatus _status;

        [ObservableProperty]
        private double _progress;

        [ObservableProperty]
        private string _progressText;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasError))]
        private string? _errorMessage;

        [ObservableProperty]
        private string? _errorSummary;

        [ObservableProperty]
        private string? _errorTooltip;

        [ObservableProperty]
        private string _lastUpdatedText;

        public bool HasError => Status == SyncStatus.Error && !string.IsNullOrWhiteSpace(ErrorMessage);

        /// <summary>
        /// Command to retry this specific item.
        /// </summary>
        public IAsyncRelayCommand RetryCommand { get; }

        /// <summary>
        /// Event triggered when retry is requested.
        /// </summary>
        public event Func<SyncItemViewModel, CancellationToken, Task>? RequestRetry;

        private async Task OnRetry(CancellationToken token)
        {
            if (RequestRetry != null)
            {
                await RequestRetry(this, token);
            }
        }

        private bool CanRetry() => Status == SyncStatus.Error || Status == SyncStatus.Canceled || Status == SyncStatus.Waiting;

        public void MarkWaiting()
        {
            _model.MarkWaiting();
            UpdateFromModel();
        }

        /// <summary>
        /// Syncs the ViewModel state with the underlying model. Dependent error/progress fields are
        /// updated before <see cref="Status"/> so listeners reacting to <see cref="Status"/> observe
        /// consistent state on the first notification.
        /// </summary>
        public void UpdateFromModel()
        {
            string? localizedSummary = ResolveLocalizedSummary(_model);
            Progress = _model.Progress;
            ProgressText = _model.Status == SyncStatus.Error ? (localizedSummary ?? "Error") : _model.ProgressText;
            ErrorMessage = _model.ErrorMessage;
            ErrorSummary = localizedSummary;
            ErrorTooltip = _model.ErrorTooltip;
            LastUpdatedText = _model.LastUpdated?.ToString("HH:mm:ss") ?? "-";
            Status = _model.Status;
            OnPropertyChanged(nameof(HasError));
        }

        private void RefreshLocalizedSummary()
        {
            if (_model.Status != SyncStatus.Error || _model.QuarantinedEntry is null)
            {
                return;
            }

            if (_dispatcherService is { } dispatcher && !dispatcher.CheckAccess())
            {
                dispatcher.Post(static vm => vm.ApplyLocalizedSummary(), this);
            }
            else
            {
                ApplyLocalizedSummary();
            }
        }

        private void ApplyLocalizedSummary()
        {
            if (_model.Status != SyncStatus.Error || _model.QuarantinedEntry is null)
            {
                return;
            }

            string? localizedSummary = ResolveLocalizedSummary(_model);
            ErrorSummary = localizedSummary;
            ProgressText = localizedSummary ?? "Error";
        }

        private static string? ResolveLocalizedSummary(SyncItemModel model)
        {
            if (model.Status != SyncStatus.Error || model.QuarantinedEntry is null)
            {
                return model.ErrorSummary;
            }

            string? unknownDate = LocalizationManager.Instance.TryGet("SyncWindow_QuarantineUnknownDate", out var ud)
                ? ud
                : null;
            string? symbolReasonsPrefix = LocalizationManager.Instance.TryGet("SyncWindow_QuarantineSymbolReasonsPrefix", out var srp)
                ? srp
                : null;
            return SyncItemModel.FormatQuarantineSummary(model.QuarantinedEntry, model.Symbol, unknownDate, symbolReasonsPrefix)
                ?? model.ErrorSummary;
        }

        private static void SubscribeWeakLocaleChanged(SyncItemViewModel instance)
        {
            var weakRef = new WeakReference<SyncItemViewModel>(instance);
            EventHandler? handler = null;
            handler = (_, _) =>
            {
                if (weakRef.TryGetTarget(out SyncItemViewModel? target))
                {
                    target.RefreshLocalizedSummary();
                }
                else
                {
                    LocalizationManager.Instance.LocaleChanged -= handler;
                }
            };
            LocalizationManager.Instance.LocaleChanged += handler;
        }
    }
}
