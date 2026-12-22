using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.Core.Utilities;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Reads <c>user_chart_settings.json</c>, <c>user_theme.json</c>, and <c>user_indicator_defaults.json</c> strictly read-only.
/// Rejects reparse points within the trusted boundary root and on the target file (including dangling symlinks) prior to reading,
/// rejects directory targets immediately, enforces a 4 MiB file-size cap, strips UTF-8 BOM, uses <see cref="FileShare.ReadWrite"/> |
/// <see cref="FileShare.Delete"/> with 3 attempts ([15, 30] ms retry delays) to tolerate concurrent atomic saves, and never creates folders or writes files.
/// </summary>
public sealed class FileReadOnlyChartAppearanceSource : IReadOnlyChartAppearanceSource
{
    public const string ChartSettingsFileName = "user_chart_settings.json";
    public const string ThemeFileName = "user_theme.json";
    public const string IndicatorDefaultsFileName = "user_indicator_defaults.json";

    public const string WarningChartSettingsMissing = "CHART_SETTINGS_MISSING_USING_DEFAULTS";
    public const string WarningThemeSettingsMissing = "THEME_SETTINGS_MISSING_USING_DEFAULTS";
    public const string WarningIndicatorDefaultsMissing = "INDICATOR_DEFAULTS_MISSING_USING_DEFAULTS";

    /// <summary>Maximum permitted configuration file size in bytes (4 MiB).</summary>
    public const int MaxConfigFileBytes = 4 * 1024 * 1024;

    private const int MaxIoAttempts = 3;
    private const int ReadChunkSize = 16 * 1024;
    private static readonly int[] RetryDelaysMs = { 15, 30 };

    private static readonly JsonSerializerOptions ChartSettingsJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions ThemeJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new IndicatorColorJsonConverter() }
    };

    private static readonly JsonSerializerOptions IndicatorDefaultsJsonOptions = new()
    {
        TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver(),
        IncludeFields = true,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new IndicatorColorJsonConverter() }
    };

    private readonly string _chartSettingsPath;
    private readonly string _themeFilePath;
    private readonly string _indicatorDefaultsPath;
    private readonly string? _trustedRootDirectory;
    private readonly ILogger<FileReadOnlyChartAppearanceSource> _logger;
    private int _reservedNormalizationWarningEmitted;

    public FileReadOnlyChartAppearanceSource(ILogger<FileReadOnlyChartAppearanceSource>? logger = null)
        : this(
            PathDiscovery.ResolveConfigPathWithoutCreating(ChartSettingsFileName),
            PathDiscovery.ResolveConfigPathWithoutCreating(ThemeFileName),
            PathDiscovery.ResolveIndicatorDefaultsPathWithoutCreating(IndicatorDefaultsFileName),
            logger,
            trustedRootDirectory: PathDiscovery.ResolveDataRootWithoutCreating())
    {
    }

    public FileReadOnlyChartAppearanceSource(
        string chartSettingsPath,
        string themeFilePath,
        string indicatorDefaultsPath,
        ILogger<FileReadOnlyChartAppearanceSource>? logger = null,
        string? trustedRootDirectory = null)
    {
        _chartSettingsPath = chartSettingsPath ?? throw new ArgumentNullException(nameof(chartSettingsPath));
        _themeFilePath = themeFilePath ?? throw new ArgumentNullException(nameof(themeFilePath));
        _indicatorDefaultsPath = indicatorDefaultsPath ?? throw new ArgumentNullException(nameof(indicatorDefaultsPath));
        _logger = logger ?? NullLogger<FileReadOnlyChartAppearanceSource>.Instance;
        _trustedRootDirectory = string.IsNullOrWhiteSpace(trustedRootDirectory)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(trustedRootDirectory));
    }

    /// <inheritdoc />
    public async Task<ChartAppearanceSnapshot> LoadSnapshotAsync(
        ChartAppearanceThemeRequest themeRequest = ChartAppearanceThemeRequest.Current,
        CancellationToken cancellationToken = default)
        => await LoadSnapshotCoreAsync(null, themeRequest, cancellationToken).ConfigureAwait(false);

    public Task<ChartAppearanceSnapshot> LoadTypedSnapshotAsync(ChartType type,
        ChartAppearanceThemeRequest themeRequest = ChartAppearanceThemeRequest.Current,
        CancellationToken cancellationToken = default)
        => LoadSnapshotCoreAsync(type, themeRequest, cancellationToken);

    private async Task<ChartAppearanceSnapshot> LoadSnapshotCoreAsync(ChartType? type,
        ChartAppearanceThemeRequest themeRequest, CancellationToken cancellationToken)
    {
        var warnings = new List<string>();

        GlobalChartSettings chartSettings = await LoadChartSettingsAsync(warnings, cancellationToken, type).ConfigureAwait(false);
        (AppThemeMode effectiveThemeMode, ThemeColors themeColors) = await LoadThemeAsync(themeRequest, warnings, cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<IndicatorType, CoreIndicatorSettings> indicatorDefaults =
            await LoadIndicatorDefaultsAsync(warnings, cancellationToken).ConfigureAwait(false);

        return new ChartAppearanceSnapshot(
            chartSettings,
            effectiveThemeMode,
            themeColors,
            indicatorDefaults,
            warnings);
    }

    private async Task<GlobalChartSettings> LoadChartSettingsAsync(List<string> warnings, CancellationToken cancellationToken, ChartType? type)
    {
        byte[]? bytes = await ReadFileBytesOrNullAsync(_chartSettingsPath, ChartSettingsFileName, _trustedRootDirectory, cancellationToken).ConfigureAwait(false);
        if (bytes is null)
        {
            warnings.Add(WarningChartSettingsMissing);
            return new GlobalChartSettings().Validate();
        }

        try
        {
            GlobalChartSettings? parsed = DeserializeUtf8WithBomStripping<GlobalChartSettings>(bytes, ChartSettingsFileName, ChartSettingsJsonOptions);
            if (parsed is null)
            {
                throw new DataUnavailableException($"Configuration file '{ChartSettingsFileName}' contains null JSON.");
            }

            if (type is { } chartType)
            {
                _ = Rendering.ChartTypeRenderContract.Resolve(chartType, null, parsed);
                parsed = parsed with { ComparisonTargets = new List<string>(parsed.ComparisonTargets) };
            }
            ChartExportSettingsDiagnostics.WarnIfReservedNormalizationIsPersisted(parsed, _logger, ref _reservedNormalizationWarningEmitted);
            return parsed.Validate();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException || type.HasValue && ex is ArgumentException)
        {
            _logger.LogWarning(ex, "Corrupt JSON in {FileName}.", ChartSettingsFileName);
            throw new DataUnavailableException($"Configuration file '{ChartSettingsFileName}' is corrupt and cannot be parsed.", ex);
        }
    }

    private async Task<(AppThemeMode EffectiveMode, ThemeColors Colors)> LoadThemeAsync(
        ChartAppearanceThemeRequest themeRequest,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (themeRequest == ChartAppearanceThemeRequest.Dark)
        {
            return (AppThemeMode.Dark, ThemeColors.Dark);
        }

        if (themeRequest == ChartAppearanceThemeRequest.Light)
        {
            return (AppThemeMode.Light, ThemeColors.Light);
        }

        byte[]? bytes = await ReadFileBytesOrNullAsync(_themeFilePath, ThemeFileName, _trustedRootDirectory, cancellationToken).ConfigureAwait(false);
        if (bytes is null)
        {
            warnings.Add(WarningThemeSettingsMissing);
            return (AppThemeMode.Dark, ThemeColors.Dark);
        }

        try
        {
            ThemePersistenceDto? parsed = DeserializeUtf8WithBomStripping<ThemePersistenceDto>(bytes, ThemeFileName, ThemeJsonOptions);
            if (parsed is null)
            {
                throw new DataUnavailableException($"Configuration file '{ThemeFileName}' contains null JSON.");
            }

            AppThemeMode effectiveMode = parsed.Mode == AppThemeMode.Light ? AppThemeMode.Light : AppThemeMode.Dark;
            ThemeColors fallbackColors = effectiveMode == AppThemeMode.Light ? ThemeColors.Light : ThemeColors.Dark;
            return (effectiveMode, parsed.Colors ?? fallbackColors);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException )
        {
            _logger.LogWarning(ex, "Corrupt JSON in {FileName}.", ThemeFileName);
            throw new DataUnavailableException($"Configuration file '{ThemeFileName}' is corrupt and cannot be parsed.", ex);
        }
    }

    private async Task<IReadOnlyDictionary<IndicatorType, CoreIndicatorSettings>> LoadIndicatorDefaultsAsync(
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        byte[]? bytes = await ReadFileBytesOrNullAsync(_indicatorDefaultsPath, IndicatorDefaultsFileName, _trustedRootDirectory, cancellationToken).ConfigureAwait(false);
        if (bytes is null)
        {
            warnings.Add(WarningIndicatorDefaultsMissing);
            return FrozenDictionary<IndicatorType, CoreIndicatorSettings>.Empty;
        }

        try
        {
            List<CoreIndicatorSettings?>? list = DeserializeUtf8WithBomStripping<List<CoreIndicatorSettings?>>(bytes, IndicatorDefaultsFileName, IndicatorDefaultsJsonOptions);
            if (list is null)
            {
                throw new DataUnavailableException($"Configuration file '{IndicatorDefaultsFileName}' contains null JSON.");
            }

            var result = new Dictionary<IndicatorType, CoreIndicatorSettings>();
            foreach (CoreIndicatorSettings? item in list)
            {
                if (item is null)
                {
                    throw new DataUnavailableException($"Configuration file '{IndicatorDefaultsFileName}' contains a null indicator entry.");
                }

                if (item.TypeEnum.HasValue)
                {
                    DefaultCoreIndicatorSettings.AutoHeal(item);
                    IndicatorTimeframePolicy.ForceSameAsChart(item);
                    result[item.TypeEnum.Value] = item;
                }
            }

            return result;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException )
        {
            _logger.LogWarning(ex, "Corrupt JSON in {FileName}.", IndicatorDefaultsFileName);
            throw new DataUnavailableException($"Configuration file '{IndicatorDefaultsFileName}' is corrupt and cannot be parsed.", ex);
        }
    }

    private static T? DeserializeUtf8WithBomStripping<T>(byte[] bytes, string logicalName, JsonSerializerOptions options)
    {
        ReadOnlySpan<byte> utf8 = StripUtf8BomOrThrowEmpty(bytes, logicalName);
        return JsonSerializer.Deserialize<T>(utf8, options);
    }

    private static ReadOnlySpan<byte> StripUtf8BomOrThrowEmpty(byte[] bytes, string logicalName)
    {
        ReadOnlySpan<byte> utf8 = bytes;
        ReadOnlySpan<byte> preamble = Encoding.UTF8.Preamble;
        if (utf8.StartsWith(preamble))
        {
            utf8 = utf8[preamble.Length..];
        }

        if (utf8.IsEmpty)
        {
            throw new DataUnavailableException($"Configuration file '{logicalName}' is empty.");
        }

        return utf8;
    }

    private static async Task<byte[]?> ReadFileBytesOrNullAsync(
        string filePath,
        string logicalName,
        string? trustedRootDirectory,
        CancellationToken cancellationToken)
    {
        string fullPath = Path.GetFullPath(filePath);

        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                ValidateAncestorsNoReparsePoint(fullPath, logicalName, trustedRootDirectory);
                if (!ValidateTargetFileExistsAndNoReparsePoint(fullPath, logicalName))
                {
                    return null;
                }

                await using var stream = new FileStream(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    4096,
                    useAsync: true);

                if (stream.CanSeek && stream.Length > MaxConfigFileBytes)
                {
                    throw new DataUnavailableException($"Configuration file '{logicalName}' exceeds the maximum allowed size of {MaxConfigFileBytes} bytes.");
                }

                using var content = new MemoryStream(stream.CanSeek ? (int)Math.Min(stream.Length, MaxConfigFileBytes) : 4096);
                byte[] buffer = new byte[ReadChunkSize];
                long totalRead = 0;
                int bytesRead;
                while ((bytesRead = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    totalRead += bytesRead;
                    if (totalRead > MaxConfigFileBytes)
                    {
                        throw new DataUnavailableException($"Configuration file '{logicalName}' exceeds the maximum allowed size of {MaxConfigFileBytes} bytes.");
                    }

                    content.Write(buffer, 0, bytesRead);
                }

                return content.ToArray();
            }
            catch (DataUnavailableException)
            {
                throw;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                if (OperatingSystem.IsWindows() && attempt < MaxIoAttempts - 1)
                {
                    await Task.Delay(RetryDelaysMs[attempt], cancellationToken).ConfigureAwait(false);
                    continue;
                }

                throw new DataUnavailableException($"Access denied while reading configuration file '{logicalName}'.", ex, isBusy: false);
            }
            catch (IOException ex)
            {
                if (attempt < MaxIoAttempts - 1)
                {
                    await Task.Delay(RetryDelaysMs[attempt], cancellationToken).ConfigureAwait(false);
                    continue;
                }

                throw new DataUnavailableException($"Configuration file '{logicalName}' could not be read after retries.", ex, isBusy: true);
            }
        }
    }

    private static void ValidateAncestorsNoReparsePoint(string fullFilePath, string logicalName, string? trustedRootDirectory)
    {
        string? parentPath = Path.GetDirectoryName(fullFilePath);
        if (string.IsNullOrEmpty(parentPath))
        {
            return;
        }

        string normalizedParent = Path.TrimEndingDirectorySeparator(parentPath);

        // Determine the boundary root where upward reparse-point traversal stops so OS-managed symlinks
        // (such as macOS /var -> /private/var above Path.GetTempPath()) are never falsely rejected.
        string? stopRoot = trustedRootDirectory;
        if (stopRoot is null)
        {
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (IsStrictlyBelowRoot(normalizedParent, tempRoot))
            {
                stopRoot = tempRoot;
            }
            else
            {
                // Explicit non-temp path without a trusted root: inspect only the immediate parent directory.
                ThrowIfDirectoryIsReparsePoint(normalizedParent, logicalName);
                return;
            }
        }

        string? current = normalizedParent;
        while (!string.IsNullOrEmpty(current) && IsStrictlyBelowRoot(current, stopRoot))
        {
            ThrowIfDirectoryIsReparsePoint(current, logicalName);

            DirectoryInfo? parent = Directory.GetParent(current);
            if (parent is null)
            {
                break;
            }

            string next = Path.TrimEndingDirectorySeparator(parent.FullName);
            if (string.Equals(next, current, PathDiscovery.PathComparison))
            {
                break;
            }

            current = next;
        }
    }

    private static bool IsStrictlyBelowRoot(string path, string normalizedRoot)
        => path.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, PathDiscovery.PathComparison);

    private static void ThrowIfDirectoryIsReparsePoint(string directoryPath, string logicalName)
    {
        var dirInfo = new DirectoryInfo(directoryPath);
        if (dirInfo.LinkTarget is not null
            || (dirInfo.Exists && (dirInfo.Attributes & FileAttributes.ReparsePoint) != 0))
        {
            throw new DataUnavailableException($"Configuration directory for '{logicalName}' must not be a symbolic link or reparse point.");
        }
    }

    private static bool ValidateTargetFileExistsAndNoReparsePoint(string fullFilePath, string logicalName)
    {
        var fileInfo = new FileInfo(fullFilePath);
        if (fileInfo.LinkTarget is not null)
        {
            throw new DataUnavailableException($"Configuration path for '{logicalName}' must not be a symbolic link or reparse point.");
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(fullFilePath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new DataUnavailableException($"Configuration path for '{logicalName}' must not be a symbolic link or reparse point.");
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                throw new DataUnavailableException($"Configuration path for '{logicalName}' points to a directory, not a file.", isBusy: false);
            }

            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private sealed class ThemePersistenceDto
    {
        public AppThemeMode Mode { get; set; }
        public ThemeColors? Colors { get; set; }
    }
}
