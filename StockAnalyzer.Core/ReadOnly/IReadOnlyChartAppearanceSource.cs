using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Requested theme mode when loading a read-only chart appearance snapshot.
/// </summary>
public enum ChartAppearanceThemeRequest
{
    /// <summary>Use the user's persisted theme file (<c>user_theme.json</c>); <see cref="AppThemeMode.System"/> resolves to <see cref="AppThemeMode.Dark"/>.</summary>
    Current,

    /// <summary>Force the built-in dark theme without reading <c>user_theme.json</c>.</summary>
    Dark,

    /// <summary>Force the built-in light theme without reading <c>user_theme.json</c>.</summary>
    Light
}

/// <summary>
/// Immutable snapshot of user chart appearance settings loaded without mutating any directory or file.
/// </summary>
public sealed record ChartAppearanceSnapshot(
    GlobalChartSettings ChartSettings,
    AppThemeMode EffectiveThemeMode,
    ThemeColors ThemeColors,
    IReadOnlyDictionary<IndicatorType, CoreIndicatorSettings> IndicatorDefaults,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Read-only source for user chart appearance settings (<c>user_chart_settings.json</c>, <c>user_theme.json</c>, and <c>user_indicator_defaults.json</c>).
/// Never creates directories, writes files, or quarantines corrupt files.
/// </summary>
public interface IReadOnlyChartAppearanceSource
{
    /// <summary>
    /// Loads a single point-in-time snapshot of the appearance settings.
    /// Missing files fall back to in-memory defaults with warnings; corrupt files or reparse points throw <see cref="DataUnavailableException"/>.
    /// </summary>
    Task<ChartAppearanceSnapshot> LoadSnapshotAsync(
        ChartAppearanceThemeRequest themeRequest = ChartAppearanceThemeRequest.Current,
        CancellationToken cancellationToken = default);

    /// <summary>Loads and checks selected chart parameters before legacy normalization.</summary>
    Task<ChartAppearanceSnapshot> LoadTypedSnapshotAsync(ChartType type,
        ChartAppearanceThemeRequest themeRequest = ChartAppearanceThemeRequest.Current,
        CancellationToken cancellationToken = default)
        => LoadSnapshotAsync(themeRequest, cancellationToken);
}
