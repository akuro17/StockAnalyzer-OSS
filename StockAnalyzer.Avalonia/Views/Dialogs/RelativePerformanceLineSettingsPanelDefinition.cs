using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.Views.Dialogs;

/// <summary>
/// Settings panel definition for <see cref="RelativePerformanceLineObject"/>.
/// Shares <see cref="GlobalChartSettings.RelativePerformancePresets"/> strictly as a read/save catalog
/// (Zero Live Reference: applying a preset deep-copies symbols into the drawing object, while preset
/// Save/Delete commits directly to <see cref="IChartSettingsManager"/> outside dialog Cancel rollback).
/// </summary>
public sealed class RelativePerformanceLineSettingsPanelDefinition : IDrawingSettingsPanelDefinition
{
    private readonly IChartSettingsManager? _chartSettingsManager;
    private readonly IMarketDataProvider? _marketDataProvider;
    private readonly IDispatcherService? _dispatcherService;
    private readonly ILogger<RelativePerformanceLineSettingsPanelDefinition>? _logger;
    private readonly ConditionalWeakTable<Window, PanelSession> _sessions = new();

    public RelativePerformanceLineSettingsPanelDefinition(
        IChartSettingsManager? chartSettingsManager = null,
        IMarketDataProvider? marketDataProvider = null,
        IDispatcherService? dispatcherService = null,
        ILogger<RelativePerformanceLineSettingsPanelDefinition>? logger = null)
    {
        _chartSettingsManager = chartSettingsManager;
        _marketDataProvider = marketDataProvider;
        _dispatcherService = dispatcherService;
        _logger = logger;
    }

    public DrawingSettingsWindowHint? WindowHint => new()
    {
        Width = 780,
        MinWidth = 680,
        CanResize = true
    };

    public bool UsesDynamicSettings => false;

    public bool SupportsStrokeColor => true;

    public bool SupportsStrokeThickness => true;

    public bool CanHandle(IChartObject drawing) => drawing is RelativePerformanceLineObject;

    public void Activate(Window dialogWindow)
    {
        var genericColorPanel = dialogWindow.FindControl<StackPanel>("GenericColorPanel");
        var thicknessPanel = dialogWindow.FindControl<StackPanel>("ThicknessPanel");
        var panel = dialogWindow.FindControl<StackPanel>("RelativePerformanceLinePanel");

        if (genericColorPanel != null) genericColorPanel.IsVisible = true;
        if (thicknessPanel != null) thicknessPanel.IsVisible = true;
        if (panel != null) panel.IsVisible = true;

        if (panel == null) return;

        PanelSession session = _sessions.GetValue(dialogWindow, w => CreateSession(w));
        if (panel.Tag is string)
        {
            return;
        }

        panel.Tag = "wired";
        ApplyDomainBounds(dialogWindow);

        var modeCombo = dialogWindow.FindControl<ComboBox>("RplDisplayModeCombo");
        var showPreCheck = dialogWindow.FindControl<CheckBox>("RplShowPreLineCheck");
        var showPostCheck = dialogWindow.FindControl<CheckBox>("RplShowPostLineCheck");
        var newSymbolBox = dialogWindow.FindControl<TextBox>("RplNewSymbolTextBox");
        var addSymbolBtn = dialogWindow.FindControl<Button>("RplAddSymbolButton");
        var importActiveBtn = dialogWindow.FindControl<Button>("RplImportActiveButton");
        var suggestionsList = dialogWindow.FindControl<ListBox>("RplSuggestionsListBox");
        var symbolList = dialogWindow.FindControl<ListBox>("RplSymbolListBox");
        var newPresetBox = dialogWindow.FindControl<TextBox>("RplNewPresetNameTextBox");
        var savePresetBtn = dialogWindow.FindControl<Button>("RplSavePresetButton");
        var presetsList = dialogWindow.FindControl<ListBox>("RplSavedPresetsListBox");

        if (symbolList != null)
        {
            symbolList.ItemsSource = session.WorkingSymbols;
            symbolList.ItemTemplate = BuildSymbolItemTemplate(dialogWindow, session);
        }

        if (suggestionsList != null)
        {
            suggestionsList.ItemsSource = session.Suggestions;
            suggestionsList.Tapped += (_, _) =>
            {
                if (suggestionsList.SelectedItem is string picked)
                {
                    AddSymbolFromText(dialogWindow, session, picked);
                }
            };
        }

        if (presetsList != null)
        {
            presetsList.ItemsSource = session.SavedPresets;
            presetsList.ItemTemplate = BuildPresetItemTemplate(dialogWindow, session);
        }

        if (modeCombo != null)
        {
            modeCombo.SelectionChanged += (_, _) => UpdateControlStates(dialogWindow);
        }
        if (showPreCheck != null)
        {
            showPreCheck.IsCheckedChanged += (_, _) => UpdateControlStates(dialogWindow);
        }
        if (showPostCheck != null)
        {
            showPostCheck.IsCheckedChanged += (_, _) => UpdateControlStates(dialogWindow);
        }

        if (newSymbolBox != null)
        {
            newSymbolBox.TextChanged += (_, _) => session.ScheduleSearch(newSymbolBox.Text ?? string.Empty);
            newSymbolBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    AddSymbolFromText(dialogWindow, session, newSymbolBox.Text);
                    e.Handled = true;
                }
            };
        }

        if (addSymbolBtn != null)
        {
            addSymbolBtn.Click += (_, _) => AddSymbolFromText(dialogWindow, session, newSymbolBox?.Text);
        }

        if (importActiveBtn != null)
        {
            importActiveBtn.IsEnabled = _chartSettingsManager != null;
            importActiveBtn.Click += (_, _) =>
            {
                IReadOnlyList<string>? activeTargets = _chartSettingsManager?.Current.ComparisonTargets;
                if (activeTargets == null) return;
                ReplaceWorkingSymbols(dialogWindow, session, activeTargets);
            };
        }

        if (newPresetBox != null)
        {
            newPresetBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    SaveCurrentAsPreset(dialogWindow, session, newPresetBox.Text);
                    e.Handled = true;
                }
            };
        }

        if (savePresetBtn != null)
        {
            savePresetBtn.IsEnabled = _chartSettingsManager != null;
            savePresetBtn.Click += (_, _) => SaveCurrentAsPreset(dialogWindow, session, newPresetBox?.Text);
        }

        session.EnsureTickersLoaded();
    }

    public void Populate(Window dialogWindow, IChartObject drawing)
    {
        if (drawing is not RelativePerformanceLineObject relLine) return;

        PanelSession session = _sessions.GetValue(dialogWindow, w => CreateSession(w));

        var modeCombo = dialogWindow.FindControl<ComboBox>("RplDisplayModeCombo");
        var showPreCheck = dialogWindow.FindControl<CheckBox>("RplShowPreLineCheck");
        var preSpin = dialogWindow.FindControl<NumericUpDown>("RplPreLinePeriodSpin");
        var showPostCheck = dialogWindow.FindControl<CheckBox>("RplShowPostLineCheck");
        var postSpin = dialogWindow.FindControl<NumericUpDown>("RplPostLinePeriodSpin");
        var selfSpin = dialogWindow.FindControl<NumericUpDown>("RplSelfLookbackSpin");
        var barPeriodSpin = dialogWindow.FindControl<NumericUpDown>("RplBarPeriodSpin");
        var barDirCombo = dialogWindow.FindControl<ComboBox>("RplBarDirectionCombo");

        if (modeCombo != null) modeCombo.SelectedIndex = (int)relLine.DisplayMode;
        if (showPreCheck != null) showPreCheck.IsChecked = relLine.ShowPreLine;
        if (preSpin != null) preSpin.Value = Math.Clamp(relLine.PreLinePeriodBars, RelativePerformanceLineDefaults.MinPeriodBars, RelativePerformanceLineDefaults.MaxPeriodBars);
        if (showPostCheck != null) showPostCheck.IsChecked = relLine.ShowPostLine;
        if (postSpin != null) postSpin.Value = Math.Clamp(relLine.PostLinePeriodBars, RelativePerformanceLineDefaults.MinPeriodBars, RelativePerformanceLineDefaults.MaxPeriodBars);
        if (selfSpin != null) selfSpin.Value = Math.Clamp(relLine.SelfLookbackPeriodBars, RelativePerformanceLineDefaults.MinSelfLookbackPeriodBars, RelativePerformanceLineDefaults.MaxSelfLookbackPeriodBars);
        if (barPeriodSpin != null) barPeriodSpin.Value = Math.Clamp(relLine.RateOfChangePeriodBars, RelativePerformanceLineDefaults.MinRateOfChangePeriodBars, RelativePerformanceLineDefaults.MaxRateOfChangePeriodBars);
        if (barDirCombo != null) barDirCombo.SelectedIndex = (int)relLine.BarDirection;

        ReplaceWorkingSymbols(dialogWindow, session, relLine.ComparisonSymbols);
        ReloadPresetsFromSettings(session);
        UpdateControlStates(dialogWindow);
    }

    public void Commit(Window dialogWindow, IChartObject drawing)
    {
        if (drawing is not RelativePerformanceLineObject relLine) return;

        var modeCombo = dialogWindow.FindControl<ComboBox>("RplDisplayModeCombo");
        var showPreCheck = dialogWindow.FindControl<CheckBox>("RplShowPreLineCheck");
        var preSpin = dialogWindow.FindControl<NumericUpDown>("RplPreLinePeriodSpin");
        var showPostCheck = dialogWindow.FindControl<CheckBox>("RplShowPostLineCheck");
        var postSpin = dialogWindow.FindControl<NumericUpDown>("RplPostLinePeriodSpin");
        var selfSpin = dialogWindow.FindControl<NumericUpDown>("RplSelfLookbackSpin");
        var barPeriodSpin = dialogWindow.FindControl<NumericUpDown>("RplBarPeriodSpin");
        var barDirCombo = dialogWindow.FindControl<ComboBox>("RplBarDirectionCombo");

        if (modeCombo != null && modeCombo.SelectedIndex >= 0 && Enum.IsDefined(typeof(RelativePerformanceDisplayMode), modeCombo.SelectedIndex))
        {
            relLine.DisplayMode = (RelativePerformanceDisplayMode)modeCombo.SelectedIndex;
        }
        if (showPreCheck?.IsChecked != null) relLine.ShowPreLine = showPreCheck.IsChecked.Value;
        if (preSpin?.Value != null) relLine.PreLinePeriodBars = (int)preSpin.Value;
        if (showPostCheck?.IsChecked != null) relLine.ShowPostLine = showPostCheck.IsChecked.Value;
        if (postSpin?.Value != null) relLine.PostLinePeriodBars = (int)postSpin.Value;
        if (selfSpin?.Value != null) relLine.SelfLookbackPeriodBars = (int)selfSpin.Value;
        if (barPeriodSpin?.Value != null) relLine.RateOfChangePeriodBars = (int)barPeriodSpin.Value;
        if (barDirCombo != null && barDirCombo.SelectedIndex >= 0 && Enum.IsDefined(typeof(RelativePerformanceBarDirection), barDirCombo.SelectedIndex))
        {
            relLine.BarDirection = (RelativePerformanceBarDirection)barDirCombo.SelectedIndex;
        }

        if (_sessions.TryGetValue(dialogWindow, out PanelSession? session))
        {
            relLine.ComparisonSymbols = new List<string>(session.WorkingSymbols);
        }
    }

    internal void AddSymbolFromText(Window dialogWindow, PanelSession session, string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return;
        }

        ReplaceWorkingSymbols(dialogWindow, session, session.WorkingSymbols.Append(rawText));
        ClearSymbolInput(dialogWindow, session);
    }

    internal void RemoveSymbol(Window dialogWindow, PanelSession session, string symbol)
    {
        if (session.WorkingSymbols.Remove(symbol))
        {
            UpdateSymbolCountText(dialogWindow, session);
        }
    }

    internal void LoadPresetIntoWorking(Window dialogWindow, PanelSession session, RelativePerformancePreset? preset)
    {
        if (preset?.Targets == null) return;
        ReplaceWorkingSymbols(dialogWindow, session, preset.Targets);
    }

    internal void AppendPresetIntoWorking(Window dialogWindow, PanelSession session, RelativePerformancePreset? preset)
    {
        if (preset?.Targets == null) return;
        ReplaceWorkingSymbols(dialogWindow, session, session.WorkingSymbols.Concat(preset.Targets));
    }

    internal void SaveCurrentAsPreset(Window dialogWindow, PanelSession session, string? rawName)
    {
        if (_chartSettingsManager == null || string.IsNullOrWhiteSpace(rawName) || session.WorkingSymbols.Count == 0)
        {
            return;
        }

        string name = rawName.Trim();
        var preset = new RelativePerformancePreset
        {
            Name = name,
            Targets = session.WorkingSymbols.ToList()
        };

        int existingIndex = -1;
        for (int i = 0; i < session.SavedPresets.Count; i++)
        {
            if (string.Equals(session.SavedPresets[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
        {
            session.SavedPresets[existingIndex] = preset;
        }
        else
        {
            session.SavedPresets.Add(preset);
        }

        var presetNameBox = dialogWindow.FindControl<TextBox>("RplNewPresetNameTextBox");
        if (presetNameBox != null) presetNameBox.Text = string.Empty;

        PersistPresetsToSettings(session);
    }

    internal void DeletePreset(PanelSession session, RelativePerformancePreset? preset)
    {
        if (_chartSettingsManager == null || preset == null) return;

        if (session.SavedPresets.Remove(preset))
        {
            PersistPresetsToSettings(session);
        }
    }

    private void PersistPresetsToSettings(PanelSession session)
    {
        if (_chartSettingsManager == null) return;
        GlobalChartSettings updated = _chartSettingsManager.Current with
        {
            RelativePerformancePresets = session.SavedPresets.ToList()
        };
        _ = _chartSettingsManager.UpdateAsync(updated).ContinueWith(
            static (task, state) =>
            {
                if (state is ILogger logger && task.Exception != null)
                {
                    logger.LogWarning(task.Exception.GetBaseException(), "Failed to persist shared Relative Performance presets.");
                }
            },
            _logger,
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private void ReloadPresetsFromSettings(PanelSession session)
    {
        session.SavedPresets.Clear();
        IReadOnlyList<RelativePerformancePreset>? presets = _chartSettingsManager?.Current.RelativePerformancePresets;
        if (presets == null) return;

        for (int i = 0; i < presets.Count; i++)
        {
            session.SavedPresets.Add(presets[i]);
        }
    }

    private static void ReplaceWorkingSymbols(Window dialogWindow, PanelSession session, IEnumerable<string>? source)
    {
        IReadOnlyList<string> normalized = RelativePerformanceLineValues.NormalizeComparisonSymbols(null, source);
        session.WorkingSymbols.Clear();
        for (int i = 0; i < normalized.Count; i++)
        {
            session.WorkingSymbols.Add(normalized[i]);
        }

        UpdateSymbolCountText(dialogWindow, session);
    }

    private static void ClearSymbolInput(Window dialogWindow, PanelSession session)
    {
        var newSymbolBox = dialogWindow.FindControl<TextBox>("RplNewSymbolTextBox");
        if (newSymbolBox != null) newSymbolBox.Text = string.Empty;
        session.Suggestions.Clear();
        var suggestionsList = dialogWindow.FindControl<ListBox>("RplSuggestionsListBox");
        if (suggestionsList != null) suggestionsList.IsVisible = false;
    }

    private static void UpdateSymbolCountText(Window dialogWindow, PanelSession session)
    {
        var countText = dialogWindow.FindControl<TextBlock>("RplSymbolCountText");
        if (countText == null) return;

        string fmt = LocalizationManager.Instance.Get("Param_Rpl_SymbolCountFormat") ?? "{0} / {1}";
        countText.Text = string.Format(fmt, session.WorkingSymbols.Count, RelativePerformanceLineDefaults.MaxComparisonTargets);
    }

    private static void UpdateControlStates(Window dialogWindow)
    {
        var modeCombo = dialogWindow.FindControl<ComboBox>("RplDisplayModeCombo");
        var showPreCheck = dialogWindow.FindControl<CheckBox>("RplShowPreLineCheck");
        var preSpin = dialogWindow.FindControl<NumericUpDown>("RplPreLinePeriodSpin");
        var showPostCheck = dialogWindow.FindControl<CheckBox>("RplShowPostLineCheck");
        var postSpin = dialogWindow.FindControl<NumericUpDown>("RplPostLinePeriodSpin");
        var barPeriodSpin = dialogWindow.FindControl<NumericUpDown>("RplBarPeriodSpin");
        var barDirCombo = dialogWindow.FindControl<ComboBox>("RplBarDirectionCombo");

        bool isLineMode = modeCombo?.SelectedIndex != (int)RelativePerformanceDisplayMode.Bar;
        if (showPreCheck != null) showPreCheck.IsEnabled = isLineMode;
        if (showPostCheck != null) showPostCheck.IsEnabled = isLineMode;
        if (preSpin != null) preSpin.IsEnabled = isLineMode && (showPreCheck?.IsChecked == true);
        if (postSpin != null) postSpin.IsEnabled = isLineMode && (showPostCheck?.IsChecked == true);
        if (barPeriodSpin != null) barPeriodSpin.IsEnabled = !isLineMode;
        if (barDirCombo != null) barDirCombo.IsEnabled = !isLineMode;
    }

    private static void ApplyDomainBounds(Window dialogWindow)
    {
        ConfigureIntSpin(dialogWindow.FindControl<NumericUpDown>("RplPreLinePeriodSpin"), RelativePerformanceLineDefaults.MinPeriodBars, RelativePerformanceLineDefaults.MaxPeriodBars);
        ConfigureIntSpin(dialogWindow.FindControl<NumericUpDown>("RplPostLinePeriodSpin"), RelativePerformanceLineDefaults.MinPeriodBars, RelativePerformanceLineDefaults.MaxPeriodBars);
        ConfigureIntSpin(dialogWindow.FindControl<NumericUpDown>("RplSelfLookbackSpin"), RelativePerformanceLineDefaults.MinSelfLookbackPeriodBars, RelativePerformanceLineDefaults.MaxSelfLookbackPeriodBars);
        ConfigureIntSpin(dialogWindow.FindControl<NumericUpDown>("RplBarPeriodSpin"), RelativePerformanceLineDefaults.MinRateOfChangePeriodBars, RelativePerformanceLineDefaults.MaxRateOfChangePeriodBars);
    }

    private static void ConfigureIntSpin(NumericUpDown? spin, int min, int max)
    {
        if (spin == null) return;
        spin.Minimum = min;
        spin.Maximum = max;
    }

    private FuncDataTemplate<string> BuildSymbolItemTemplate(Window dialogWindow, PanelSession session)
    {
        return new FuncDataTemplate<string>((symbol, _) =>
        {
            var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*, Auto") };
            var text = new TextBlock
            {
                Text = symbol,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeight.Medium
            };
            var removeBtn = new Button
            {
                Classes = { "RelPerfActionBtn" },
                Padding = new Thickness(4),
                Content = new PathIcon
                {
                    Data = StreamGeometry.Parse(SharedIconGeometries.Delete),
                    Width = 14,
                    Height = 14
                }
            };
            ToolTip.SetTip(removeBtn, LocalizationManager.Instance.Get("Tooltip_RemoveSymbol") ?? "Remove Ticker");
            removeBtn.Click += (_, _) => RemoveSymbol(dialogWindow, session, symbol);
            Grid.SetColumn(removeBtn, 1);

            grid.Children.Add(text);
            grid.Children.Add(removeBtn);
            return grid;
        });
    }

    private FuncDataTemplate<RelativePerformancePreset> BuildPresetItemTemplate(Window dialogWindow, PanelSession session)
    {
        return new FuncDataTemplate<RelativePerformancePreset>((preset, _) =>
        {
            var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*, Auto, Auto, Auto") };
            var text = new TextBlock
            {
                Text = preset?.Name ?? string.Empty,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeight.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var loadBtn = CreatePresetActionButton(SharedIconGeometries.Load, LocalizationManager.Instance.Get("Tooltip_LoadPreset") ?? "Load");
            loadBtn.Margin = new Thickness(0, 0, 4, 0);
            loadBtn.Click += (_, _) => LoadPresetIntoWorking(dialogWindow, session, preset);
            Grid.SetColumn(loadBtn, 1);

            var appendBtn = CreatePresetActionButton(SharedIconGeometries.Add, LocalizationManager.Instance.Get("Tooltip_AppendPreset") ?? "Append");
            appendBtn.Margin = new Thickness(0, 0, 4, 0);
            appendBtn.Click += (_, _) => AppendPresetIntoWorking(dialogWindow, session, preset);
            Grid.SetColumn(appendBtn, 2);

            var deleteBtn = CreatePresetActionButton(SharedIconGeometries.Delete, LocalizationManager.Instance.Get("Tooltip_DeletePreset") ?? "Delete");
            deleteBtn.Click += (_, _) => DeletePreset(session, preset);
            Grid.SetColumn(deleteBtn, 3);

            grid.Children.Add(text);
            grid.Children.Add(loadBtn);
            grid.Children.Add(appendBtn);
            grid.Children.Add(deleteBtn);
            return grid;
        });
    }

    private static Button CreatePresetActionButton(string iconPathData, string tooltip)
    {
        var btn = new Button
        {
            Classes = { "RelPerfActionBtn" },
            Padding = new Thickness(4),
            Content = new PathIcon
            {
                Data = StreamGeometry.Parse(iconPathData),
                Width = 14,
                Height = 14
            }
        };
        ToolTip.SetTip(btn, tooltip);
        return btn;
    }

    private PanelSession CreateSession(Window dialogWindow)
    {
        var session = new PanelSession(dialogWindow, _marketDataProvider, _dispatcherService);
        dialogWindow.Closed += (_, _) => session.Dispose();
        return session;
    }

    internal sealed class PanelSession : IDisposable
    {
        private readonly Window _window;
        private readonly IMarketDataProvider? _marketDataProvider;
        private readonly IDispatcherService? _dispatcherService;
        private IReadOnlyList<string>? _masterTickers;
        private CancellationTokenSource? _searchCts;
        private bool _isDisposed;
        private int _tickersLoadStarted;

        public ObservableCollection<string> WorkingSymbols { get; } = new();
        public ObservableCollection<string> Suggestions { get; } = new();
        public ObservableCollection<RelativePerformancePreset> SavedPresets { get; } = new();

        public PanelSession(Window window, IMarketDataProvider? marketDataProvider, IDispatcherService? dispatcherService)
        {
            _window = window;
            _marketDataProvider = marketDataProvider;
            _dispatcherService = dispatcherService;
        }

        public void EnsureTickersLoaded()
        {
            if (_marketDataProvider == null || Interlocked.Exchange(ref _tickersLoadStarted, 1) != 0)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    _masterTickers = await _marketDataProvider.GetAvailableTickersAsync().ConfigureAwait(false);
                }
                catch
                {
                    _masterTickers = Array.Empty<string>();
                }
            });
        }

        public void ScheduleSearch(string input)
        {
            if (_isDisposed || _marketDataProvider == null)
            {
                return;
            }

            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = new CancellationTokenSource();
            CancellationToken ct = _searchCts.Token;

            if (string.IsNullOrWhiteSpace(input))
            {
                Suggestions.Clear();
                var list = _window.FindControl<ListBox>("RplSuggestionsListBox");
                if (list != null) list.IsVisible = false;
                return;
            }

            string normalized = input.Trim().ToUpperInvariant();
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(SettingsConstants.UI_StandardInputThrottleMs, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested || _isDisposed) return;

                    IReadOnlyList<string>? tickers = _masterTickers;
                    if (tickers == null && _marketDataProvider != null)
                    {
                        tickers = await _marketDataProvider.GetAvailableTickersAsync().ConfigureAwait(false);
                        _masterTickers = tickers;
                    }

                    if (tickers == null || ct.IsCancellationRequested || _isDisposed) return;

                    string[] matches = ArrayPool<string>.Shared.Rent(WatchlistConstants.MaxSearchSuggestions);
                    int matchCount = 0;

                    try
                    {
                        for (int i = 0; i < tickers.Count; i++)
                        {
                            if (ct.IsCancellationRequested)
                            {
                                ArrayPool<string>.Shared.Return(matches, clearArray: true);
                                return;
                            }

                            string ticker = tickers[i];
                            if (ticker.StartsWith(normalized, StringComparison.OrdinalIgnoreCase))
                            {
                                if (matchCount < WatchlistConstants.MaxSearchSuggestions)
                                {
                                    matches[matchCount++] = ticker;
                                }
                            }
                        }

                        if (_dispatcherService != null)
                        {
                            _dispatcherService.Post(static state =>
                            {
                                try
                                {
                                    if (state.ct.IsCancellationRequested || state.session._isDisposed) return;
                                    state.session.Suggestions.Clear();
                                    for (int i = 0; i < state.matchCount; i++)
                                    {
                                        state.session.Suggestions.Add(state.matches[i]);
                                    }
                                    var list = state.session._window.FindControl<ListBox>("RplSuggestionsListBox");
                                    if (list != null) list.IsVisible = state.session.Suggestions.Count > 0;
                                }
                                finally
                                {
                                    ArrayPool<string>.Shared.Return(state.matches, clearArray: true);
                                }
                            }, (session: this, matches, matchCount, ct));
                        }
                        else
                        {
                            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                            {
                                try
                                {
                                    if (ct.IsCancellationRequested || _isDisposed) return;
                                    Suggestions.Clear();
                                    for (int i = 0; i < matchCount; i++)
                                    {
                                        Suggestions.Add(matches[i]);
                                    }
                                    var list = _window.FindControl<ListBox>("RplSuggestionsListBox");
                                    if (list != null) list.IsVisible = Suggestions.Count > 0;
                                }
                                finally
                                {
                                    ArrayPool<string>.Shared.Return(matches, clearArray: true);
                                }
                            });
                        }
                    }
                    catch
                    {
                        ArrayPool<string>.Shared.Return(matches, clearArray: true);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }, ct);
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = null;
        }
    }
}
