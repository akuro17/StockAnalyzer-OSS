using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Utilities;

namespace StockAnalyzer.Core.Theme;

/// <summary>
/// Implements IThemeManager to store and notify about application theme changes.
/// </summary>
public class ThemeManager : IThemeManager
{
    private static readonly string DefaultThemeFilePath = PathDiscovery.ResolveConfigPath("user_theme.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new IndicatorColorJsonConverter() }
    };

    private readonly IThemeVariantDispatcher? _dispatcher;
    private readonly string _themeFilePath;
    private readonly object _stateLock = new();
    private AppThemeMode _currentMode = AppThemeMode.Dark;
    private ThemeColors _currentTheme = ThemeColors.Dark;
    private FrozenDictionary<ThemeColorKey, IndicatorColor> _colorsCache = FrozenDictionary<ThemeColorKey, IndicatorColor>.Empty;

    public ThemeManager(IThemeVariantDispatcher? dispatcher = null)
        : this(dispatcher, DefaultThemeFilePath)
    {
    }

    /// <summary>Test seam: lets tests persist/load the theme file in an isolated location.</summary>
    internal ThemeManager(IThemeVariantDispatcher? dispatcher, string themeFilePath)
    {
        _dispatcher = dispatcher;
        _themeFilePath = themeFilePath;
        Volatile.Write(ref _colorsCache, BuildColorsCache(_currentTheme));
    }

    public ThemeColors CurrentTheme
    {
        get
        {
            lock (_stateLock)
            {
                return _currentTheme;
            }
        }
        private set
        {
            bool changed = false;
            lock (_stateLock)
            {
                if (_currentTheme != value)
                {
                    _currentTheme = value;
                    Volatile.Write(ref _colorsCache, BuildColorsCache(value));
                    changed = true;
                }
            }

            if (changed)
            {
                OnPropertyChanged();
            }
        }
    }

    public AppThemeMode CurrentMode
    {
        get
        {
            lock (_stateLock)
            {
                return _currentMode;
            }
        }
        private set
        {
            bool changed = false;
            lock (_stateLock)
            {
                if (_currentMode != value)
                {
                    _currentMode = value;
                    changed = true;
                }
            }

            if (changed)
            {
                OnPropertyChanged();
            }
        }
    }

    private static FrozenDictionary<ThemeColorKey, IndicatorColor> BuildColorsCache(ThemeColors theme)
        => new Dictionary<ThemeColorKey, IndicatorColor>(28)
        {
            [ThemeColorKey.TrainingPeriodTrain] = theme.TrainingPeriodTrain,
            [ThemeColorKey.TrainingPeriodValidation] = theme.TrainingPeriodValidation,
            [ThemeColorKey.TrainingPeriodOos] = theme.TrainingPeriodOos,
            [ThemeColorKey.AttentionHeat] = theme.AttentionHeat,
            [ThemeColorKey.Background] = theme.ChartBackground,
            [ThemeColorKey.Grid] = theme.GridLine,
            [ThemeColorKey.Axis] = theme.AxisText,
            [ThemeColorKey.Crosshair] = theme.Crosshair,
            [ThemeColorKey.Bullish] = theme.Bullish,
            [ThemeColorKey.Bearish] = theme.Bearish,
            [ThemeColorKey.Neutral] = theme.Neutral,
            [ThemeColorKey.VolumeUp] = theme.VolumeUp,
            [ThemeColorKey.VolumeDown] = theme.VolumeDown,
            [ThemeColorKey.RulerFill] = theme.RulerFill,
            [ThemeColorKey.RulerStroke] = theme.RulerStroke,
            [ThemeColorKey.ShellBackground] = theme.ShellBackground,
            [ThemeColorKey.ShellText] = theme.ShellText,
            [ThemeColorKey.ShellSecondaryText] = theme.ShellSecondaryText,
            [ThemeColorKey.ShellWarningText] = theme.ShellWarningText,
            [ThemeColorKey.ShellAccent] = theme.ShellAccent,
            [ThemeColorKey.ShellBorder] = theme.ShellBorder,
            [ThemeColorKey.SemanticPlus] = theme.SemanticPlus,
            [ThemeColorKey.SemanticMinus] = theme.SemanticMinus,
            [ThemeColorKey.SemanticNeutral] = theme.SemanticNeutral,
            [ThemeColorKey.ButtonBackground] = theme.ButtonBackground,
            [ThemeColorKey.ButtonText] = theme.ButtonText,
            [ThemeColorKey.ButtonHover] = theme.ButtonHover,
            [ThemeColorKey.ButtonPressed] = theme.ButtonPressed,
        }.ToFrozenDictionary();

    public void ChangeTheme(ThemeColors newTheme)
    {
        ArgumentNullException.ThrowIfNull(newTheme);
        CurrentTheme = newTheme;
    }

    public void UpdateSingleColor(ThemeColorKey key, IndicatorColor color)
    {
        var updated = key switch
        {
            ThemeColorKey.TrainingPeriodTrain => CurrentTheme with { TrainingPeriodTrain = color },
            ThemeColorKey.TrainingPeriodValidation => CurrentTheme with { TrainingPeriodValidation = color },
            ThemeColorKey.TrainingPeriodOos => CurrentTheme with { TrainingPeriodOos = color },
            ThemeColorKey.AttentionHeat => CurrentTheme with { AttentionHeat = color },
            ThemeColorKey.Background => CurrentTheme with { ChartBackground = color },
            ThemeColorKey.Grid => CurrentTheme with { GridLine = color },
            ThemeColorKey.Axis => CurrentTheme with { AxisText = color },
            ThemeColorKey.Crosshair => CurrentTheme.WithDerivedCrosshair(color),
            ThemeColorKey.Bullish => CurrentTheme with { Bullish = color, BullishWick = color },
            ThemeColorKey.Bearish => CurrentTheme with { Bearish = color, BearishWick = color },
            ThemeColorKey.Neutral => CurrentTheme with { Neutral = color },
            ThemeColorKey.VolumeUp => CurrentTheme with { VolumeUp = color },
            ThemeColorKey.VolumeDown => CurrentTheme with { VolumeDown = color },
            ThemeColorKey.RulerFill => CurrentTheme with { RulerFill = color },
            ThemeColorKey.RulerStroke => CurrentTheme with { RulerStroke = color },
            ThemeColorKey.ShellBackground => CurrentTheme with { ShellBackground = color },
            ThemeColorKey.ShellText => CurrentTheme with { ShellText = color },
            ThemeColorKey.ShellSecondaryText => CurrentTheme with { ShellSecondaryText = color },
            ThemeColorKey.ShellWarningText => CurrentTheme with { ShellWarningText = color },
            ThemeColorKey.ShellAccent => CurrentTheme with { ShellAccent = color },
            ThemeColorKey.ShellBorder => CurrentTheme with { ShellBorder = color },
            ThemeColorKey.SemanticPlus => CurrentTheme with { SemanticPlus = color },
            ThemeColorKey.SemanticMinus => CurrentTheme with { SemanticMinus = color },
            ThemeColorKey.SemanticNeutral => CurrentTheme with { SemanticNeutral = color },
            ThemeColorKey.ButtonBackground => CurrentTheme with { ButtonBackground = color },
            ThemeColorKey.ButtonText => CurrentTheme with { ButtonText = color },
            ThemeColorKey.ButtonHover => CurrentTheme with { ButtonHover = color },
            ThemeColorKey.ButtonPressed => CurrentTheme with { ButtonPressed = color },
            _ => CurrentTheme
        };

        ChangeTheme(updated);
    }

    public IReadOnlyDictionary<ThemeColorKey, IndicatorColor> GetCurrentColors()
    {
        return Volatile.Read(ref _colorsCache);
    }

    public void SetThemeMode(AppThemeMode mode) => ApplyThemeMode(mode, forceApply: false);

    /// <summary>
    /// Applies <paramref name="mode"/> to the dispatcher and persists it. <paramref name="forceApply"/>
    /// bypasses the "mode unchanged" short-circuit for initialisation: the field default is already
    /// Dark, so without it a fresh install (no user_theme.json) never reached
    /// <see cref="IThemeVariantDispatcher.ApplyTheme"/> and Avalonia's variant stayed on the OS setting.
    /// </summary>
    private void ApplyThemeMode(AppThemeMode mode, bool forceApply)
    {
        if (CurrentMode == mode && !forceApply) return;

        CurrentMode = mode;

        // Resolve actual mode if System is selected
        AppThemeMode actualMode = mode;
        if (mode == AppThemeMode.System && _dispatcher != null)
        {
            actualMode = _dispatcher.GetActualThemeMode();
        }

        // Sync Skia Colors only if theme mode actually changed
        bool targetIsDark = (actualMode == AppThemeMode.Dark);
        if (CurrentTheme.IsDark != targetIsDark)
        {
            ChangeTheme(targetIsDark ? ThemeColors.Dark : ThemeColors.Light);
        }

        // Notify UI Dispatcher (Avalonia)
        _dispatcher?.ApplyTheme(mode);

        // Persist Settings
        _ = SaveAsync();
    }

    public async Task SaveAsync()
    {
        try
        {
            ThemePersistenceData data;
            lock (_stateLock)
            {
                data = new ThemePersistenceData
                {
                    Mode = _currentMode,
                    Colors = _currentTheme
                };
            }

            using (await SerializedPathGate.AcquireAsync(_themeFilePath).ConfigureAwait(false))
            {
                await AtomicJsonFile.SaveAsync(_themeFilePath, data, JsonOptions);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to save theme atomically: {ex.Message}");
        }
    }

    public async Task LoadAsync()
    {
        try
        {
            if (!File.Exists(_themeFilePath))
            {
                // Set default if no file
                ApplyThemeMode(AppThemeMode.Dark, forceApply: true);
                return;
            }

            var data = await AtomicJsonFile.LoadAsync<ThemePersistenceData>(_themeFilePath, JsonOptions);
            if (data != null)
            {
                CurrentMode = data.Mode;
                CurrentTheme = data.Colors ?? ThemeColors.Dark;

                // Trigger initial apply (without saving again)
                _dispatcher?.ApplyTheme(CurrentMode);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to load theme: {ex.Message}");
            // Keep the UI variant consistent with the in-memory mode, but never persist here: the
            // unreadable user_theme.json must not be overwritten by defaults.
            _dispatcher?.ApplyTheme(CurrentMode);
        }
    }

    private class ThemePersistenceData
    {
        public AppThemeMode Mode { get; set; }
        public ThemeColors? Colors { get; set; }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
