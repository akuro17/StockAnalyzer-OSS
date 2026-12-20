using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Settings;
using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// GS-6, GS-8: Implementation of IChartSettingsManager with atomic persistence, single-flight initial load, and thread safety.
/// </summary>
public sealed class ChartSettingsManager : IChartSettingsManager
{
    // Retained for LoadCoreAsync: .NET 8 System.Text.Json source generation uses parameterized ctor binding for
    // init-only properties and overwrites omitted JSON keys with default(T) instead of C# property initializers.
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsFilePath;
    private readonly ILogger<ChartSettingsManager> _logger;
    private readonly IDataStorageState? _dataStorageState;
    private readonly object _loadGate = new();
    private Task? _loadTask;
    private volatile bool _isLoaded;
    private int _reservedNormalizationWarningEmitted;

    // GS-8-2: Volatile immutable snapshot
    private volatile GlobalChartSettings _current = new();

    public event Action? SettingsChanged;

    public GlobalChartSettings Current => _current;

    public ChartSettingsManager(
        ILogger<ChartSettingsManager>? logger = null,
        IDataStorageState? dataStorageState = null)
        : this(null, logger, dataStorageState)
    {
    }

    public ChartSettingsManager(
        string? customPath,
        ILogger<ChartSettingsManager>? logger = null,
        IDataStorageState? dataStorageState = null)
    {
        _logger = logger ?? NullLogger<ChartSettingsManager>.Instance;
        _dataStorageState = dataStorageState;
        _settingsFilePath = string.IsNullOrWhiteSpace(customPath)
            ? PathDiscovery.ResolveConfigPath("user_chart_settings.json")
            : customPath;
    }

    /// <summary>
    /// GS-11: Updates settings and persists them atomically without creating backup files.
    /// </summary>
    public async Task UpdateAsync(GlobalChartSettings settings)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));

        var validated = settings.Validate();
        _current = validated;
        _isLoaded = true;

        await SaveAsync(validated).ConfigureAwait(false);

        // GS-12-1: Notify listeners outside all locks (e.g., renderers to invalidate visual)
        SettingsChanged?.Invoke();
    }

    public void UpdatePreview(GlobalChartSettings settings)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));

        _current = settings.Validate();
        SettingsChanged?.Invoke();
    }

    /// <summary>
    /// Ensures settings are loaded once across concurrent callers; clears the in-flight task on cancellation or fault so retries remain possible.
    /// </summary>
    public Task EnsureLoadedAsync()
    {
        if (_isLoaded)
        {
            return Task.CompletedTask;
        }

        Task loadTask;
        lock (_loadGate)
        {
            if (_isLoaded)
            {
                return Task.CompletedTask;
            }

            _loadTask ??= EnsureLoadedCoreAsync();
            loadTask = _loadTask;
        }

        return loadTask;
    }

    private async Task EnsureLoadedCoreAsync()
    {
        try
        {
            await LoadCoreAsync().ConfigureAwait(false);
            _isLoaded = true;
        }
        catch
        {
            lock (_loadGate)
            {
                _loadTask = null;
            }
            throw;
        }
    }

    /// <summary>
    /// GS-6-2: Atomic save using SerializedPathGate and AtomicJsonFile with preserveBackup: true (.bak suppressed).
    /// </summary>
    private async Task SaveAsync(GlobalChartSettings settings)
    {
        if (!DataStorageGuard.IsWritable(_dataStorageState))
        {
            return;
        }

        try
        {
            using (await SerializedPathGate.AcquireAsync(_settingsFilePath).ConfigureAwait(false))
            {
                await AtomicJsonFile.SaveAsync(_settingsFilePath, settings, GlobalChartSettingsJsonContext.Default.GlobalChartSettings, preserveBackup: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GS-15: Failed to save chart settings to {Path}", _settingsFilePath);
            // GS-15: Continue in memory-only mode if persistence fails
        }
    }

    /// <summary>
    /// GS-6-3: Loads settings from disk with corruption recovery.
    /// </summary>
    public async Task LoadAsync()
    {
        await LoadCoreAsync().ConfigureAwait(false);
        _isLoaded = true;
    }

    private async Task LoadCoreAsync()
    {
        bool shouldSaveDefaults = false;
        using (await SerializedPathGate.AcquireAsync(_settingsFilePath).ConfigureAwait(false))
        {
            if (!File.Exists(_settingsFilePath))
            {
                _current = new GlobalChartSettings().Validate();
                shouldSaveDefaults = true;
            }
            else
            {
                try
                {
                    var settings = await AtomicJsonFile.LoadAsync<GlobalChartSettings>(_settingsFilePath, SerializerOptions).ConfigureAwait(false);
                    ChartExportSettingsDiagnostics.WarnIfReservedNormalizationIsPersisted(settings, _logger, ref _reservedNormalizationWarningEmitted);
                    _current = (settings ?? new GlobalChartSettings()).Validate();
                }
                catch (FileNotFoundException)
                {
                    // TOCTOU: file disappeared between File.Exists and OpenForRead; apply defaults without corruption backup.
                    _current = new GlobalChartSettings().Validate();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "GS-6-3: Chart settings file corrupted or unreadable. Falling back to defaults.");

                    // GS-6-3: Create backup of corrupted file only when data storage is writable
                    try
                    {
                        if (DataStorageGuard.IsWritable(_dataStorageState) && File.Exists(_settingsFilePath))
                        {
                            string backupPath = CorruptedFile.PathFor(_settingsFilePath);
                            File.Copy(_settingsFilePath, backupPath, true);
                        }
                    }
                    catch { /* Ignore secondary failures */ }

                    _current = new GlobalChartSettings().Validate();
                }
            }
        }

        if (shouldSaveDefaults)
        {
            SettingsChanged?.Invoke();
            await SaveAsync(_current).ConfigureAwait(false);
            return;
        }

        SettingsChanged?.Invoke();
    }
}
