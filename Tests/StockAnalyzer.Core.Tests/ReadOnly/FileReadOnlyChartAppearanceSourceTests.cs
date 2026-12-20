#nullable enable
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Core.Tests.ReadOnly;

public sealed class FileReadOnlyChartAppearanceSourceTests : IDisposable
{
    private readonly string _tempRoot;

    public FileReadOnlyChartAppearanceSourceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sa_chart_appearance_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup errors.
        }
    }

    [Fact]
    public async Task LoadSnapshotAsync_WhenAllFilesMissing_ReturnsDefaultsAndWarningsWithoutCreatingAnything()
    {
        string configDir = Path.Combine(_tempRoot, "MissingConfig");
        string defaultsDir = Path.Combine(_tempRoot, "MissingDefaults");
        var source = new FileReadOnlyChartAppearanceSource(
            Path.Combine(configDir, FileReadOnlyChartAppearanceSource.ChartSettingsFileName),
            Path.Combine(configDir, FileReadOnlyChartAppearanceSource.ThemeFileName),
            Path.Combine(defaultsDir, FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName));

        ChartAppearanceSnapshot snapshot = await source.LoadSnapshotAsync(ChartAppearanceThemeRequest.Current);

        Assert.False(Directory.Exists(configDir));
        Assert.False(Directory.Exists(defaultsDir));
        Assert.Equal(ChartSettingsConstants.DefaultBullishColor, snapshot.ChartSettings.CandlestickBullishColor);
        Assert.Equal(ChartSettingsConstants.DefaultBearishColor, snapshot.ChartSettings.CandlestickBearishColor);
        Assert.Equal(AppThemeMode.Dark, snapshot.EffectiveThemeMode);
        Assert.Equal(ThemeColors.Dark, snapshot.ThemeColors);
        Assert.Empty(snapshot.IndicatorDefaults);
        Assert.Contains(FileReadOnlyChartAppearanceSource.WarningChartSettingsMissing, snapshot.Warnings);
        Assert.Contains(FileReadOnlyChartAppearanceSource.WarningThemeSettingsMissing, snapshot.Warnings);
        Assert.Contains(FileReadOnlyChartAppearanceSource.WarningIndicatorDefaultsMissing, snapshot.Warnings);
    }

    [Fact]
    public async Task LoadSnapshotAsync_WhenValidFilesPresentWithUtf8Bom_ReadsSettingsAndIndicatorDefaults()
    {
        string chartPath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ChartSettingsFileName);
        string themePath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ThemeFileName);
        string defaultsPath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName);

        await File.WriteAllTextAsync(
            chartPath,
            """{"candlestickBullishColor":"#11AA22","candlestickBearishColor":"#CC2211","candlestickNeutralColor":"#999999"}""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        await File.WriteAllTextAsync(
            themePath,
            """{"Mode":0,"Colors":{"ChartBackground":"#FF101218","GridLine":"#FF222630","IsDark":true}}""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        await File.WriteAllTextAsync(
            defaultsPath,
            """[{"TypeEnum":0,"Color":"#FFE53935","Thickness":2.0}]""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var source = new FileReadOnlyChartAppearanceSource(chartPath, themePath, defaultsPath);
        ChartAppearanceSnapshot snapshot = await source.LoadSnapshotAsync(ChartAppearanceThemeRequest.Current);

        Assert.Empty(snapshot.Warnings);
        Assert.Equal("#11AA22", snapshot.ChartSettings.CandlestickBullishColor);
        Assert.Equal("#CC2211", snapshot.ChartSettings.CandlestickBearishColor);
        Assert.Equal(AppThemeMode.Dark, snapshot.EffectiveThemeMode);
        Assert.Equal(IndicatorColor.FromUInt(0xFF101218), snapshot.ThemeColors.ChartBackground);
        Assert.True(snapshot.IndicatorDefaults.TryGetValue(IndicatorType.SMA, out CoreIndicatorSettings? sma));
        Assert.Equal(IndicatorColor.FromUInt(0xFFE53935), sma!.Color);
    }

    [Theory]
    [InlineData(ChartAppearanceThemeRequest.Dark, AppThemeMode.Dark)]
    [InlineData(ChartAppearanceThemeRequest.Light, AppThemeMode.Light)]
    public async Task LoadSnapshotAsync_WhenExplicitThemeModeRequested_DoesNotReadThemeFileEvenIfCorrupt(
        ChartAppearanceThemeRequest request,
        AppThemeMode expectedMode)
    {
        string chartPath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ChartSettingsFileName);
        string themePath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ThemeFileName);
        string defaultsPath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName);

        await File.WriteAllTextAsync(themePath, "{not valid json", new UTF8Encoding(false));

        var source = new FileReadOnlyChartAppearanceSource(chartPath, themePath, defaultsPath);
        ChartAppearanceSnapshot snapshot = await source.LoadSnapshotAsync(request);

        Assert.Equal(expectedMode, snapshot.EffectiveThemeMode);
        Assert.Equal(expectedMode == AppThemeMode.Light ? ThemeColors.Light : ThemeColors.Dark, snapshot.ThemeColors);
        Assert.DoesNotContain(FileReadOnlyChartAppearanceSource.WarningThemeSettingsMissing, snapshot.Warnings);
    }

    [Fact]
    public async Task LoadSnapshotAsync_WhenEmptyOrBomOnlyOrNullElementArray_ThrowsDataUnavailableException()
    {
        string chartPath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ChartSettingsFileName);
        string themePath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ThemeFileName);
        string defaultsPath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName);
        var source = new FileReadOnlyChartAppearanceSource(chartPath, themePath, defaultsPath);

        // 0-byte JSON
        await File.WriteAllBytesAsync(chartPath, Array.Empty<byte>());
        await Assert.ThrowsAsync<DataUnavailableException>(() => source.LoadSnapshotAsync(ChartAppearanceThemeRequest.Dark));

        // UTF-8 BOM-only (3 bytes)
        await File.WriteAllBytesAsync(chartPath, Encoding.UTF8.GetPreamble());
        await Assert.ThrowsAsync<DataUnavailableException>(() => source.LoadSnapshotAsync(ChartAppearanceThemeRequest.Dark));

        // [null] in indicator defaults
        await File.WriteAllTextAsync(chartPath, "{}", new UTF8Encoding(false));
        await File.WriteAllTextAsync(defaultsPath, "[null]", new UTF8Encoding(false));
        await Assert.ThrowsAsync<DataUnavailableException>(() => source.LoadSnapshotAsync(ChartAppearanceThemeRequest.Dark));
    }

    [Fact]
    public async Task LoadSnapshotAsync_WhenTargetOrDanglingOrAncestorIsSymbolicLink_ThrowsDataUnavailableException()
    {
        string realDir = Path.Combine(_tempRoot, "real_dir");
        Directory.CreateDirectory(realDir);
        string realFile = Path.Combine(realDir, "real_chart_settings.json");
        await File.WriteAllTextAsync(realFile, "{}", new UTF8Encoding(false));

        string linkFile = Path.Combine(_tempRoot, "link_chart_settings.json");
        string danglingLink = Path.Combine(_tempRoot, "dangling_chart_settings.json");
        string linkDir = Path.Combine(_tempRoot, "link_dir");

        try
        {
            File.CreateSymbolicLink(linkFile, realFile);
            File.CreateSymbolicLink(danglingLink, Path.Combine(_tempRoot, "does_not_exist.json"));
            Directory.CreateSymbolicLink(linkDir, realDir);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return;
        }

        string themePath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ThemeFileName);
        string defaultsPath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName);

        await Assert.ThrowsAsync<DataUnavailableException>(
            () => new FileReadOnlyChartAppearanceSource(linkFile, themePath, defaultsPath)
                .LoadSnapshotAsync(ChartAppearanceThemeRequest.Dark));

        await Assert.ThrowsAsync<DataUnavailableException>(
            () => new FileReadOnlyChartAppearanceSource(danglingLink, themePath, defaultsPath)
                .LoadSnapshotAsync(ChartAppearanceThemeRequest.Dark));

        await Assert.ThrowsAsync<DataUnavailableException>(
            () => new FileReadOnlyChartAppearanceSource(Path.Combine(linkDir, "real_chart_settings.json"), themePath, defaultsPath)
                .LoadSnapshotAsync(ChartAppearanceThemeRequest.Dark));
    }

    [Fact]
    public async Task LoadSnapshotAsync_WhenExclusivelyLocked_RetriesAndThrowsBusyDataUnavailableException()
    {
        string chartPath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ChartSettingsFileName);
        await File.WriteAllTextAsync(chartPath, """{"candlestickBullishColor":"#00B050"}""", new UTF8Encoding(false));

        await using var exclusiveLock = new FileStream(chartPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var source = new FileReadOnlyChartAppearanceSource(
            chartPath,
            Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ThemeFileName),
            Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName));

        DataUnavailableException ex = await Assert.ThrowsAsync<DataUnavailableException>(
            () => source.LoadSnapshotAsync(ChartAppearanceThemeRequest.Dark));
        Assert.True(ex.IsBusy);
    }

    [Fact]
    public async Task LoadSnapshotAsync_CanReadWhileConcurrentHandleUsesReadWriteDeleteSharing()
    {
        string chartPath = Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ChartSettingsFileName);
        await File.WriteAllTextAsync(
            chartPath,
            """{"candlestickBullishColor":"#00B050"}""",
            new UTF8Encoding(false));

        await using var concurrentHandle = new FileStream(
            chartPath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);

        var source = new FileReadOnlyChartAppearanceSource(
            chartPath,
            Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.ThemeFileName),
            Path.Combine(_tempRoot, FileReadOnlyChartAppearanceSource.IndicatorDefaultsFileName));

        ChartAppearanceSnapshot snapshot = await source.LoadSnapshotAsync(ChartAppearanceThemeRequest.Dark);

        Assert.Equal("#00B050", snapshot.ChartSettings.CandlestickBullishColor);
    }

    [Theory]
    [InlineData("{}", null, 0)]
    [InlineData("{\"exportExtension\":{\"defaultNormalizationBars\":null}}", null, 0)]
    [InlineData("{\"exportExtension\":{\"defaultNormalizationBars\":0}}", null, 1)]
    [InlineData("{\"exportExtension\":{\"defaultNormalizationBars\":-7}}", null, 1)]
    [InlineData("{\"exportExtension\":{\"defaultNormalizationBars\":1}}", null, 1)]
    [InlineData("{\"exportExtension\":{\"defaultNormalizationBars\":2}}", 2, 1)]
    [InlineData("{\"exportExtension\":{\"defaultNormalizationBars\":60}}", 60, 1)]
    [InlineData("{\"exportExtension\":{\"defaultNormalizationBars\":5000}}", 5000, 1)]
    [InlineData("{\"exportExtension\":{\"defaultNormalizationBars\":6000}}", 5000, 1)]
    public async Task ReservedNormalization_ReadOnlyConcurrentLoadWarnsOnceWithoutMutation(string json, int? expected, int warnings)
    {
        string path = Path.Combine(_tempRoot, "private-settings.json");
        await File.WriteAllTextAsync(path, json);
        byte[] original = await File.ReadAllBytesAsync(path);
        string[] inventory = Directory.GetFileSystemEntries(_tempRoot, "*", SearchOption.AllDirectories);
        var logger = new StockAnalyzer.Core.Tests.Services.ReservedNormalizationTestLogger<FileReadOnlyChartAppearanceSource>();
        FileReadOnlyChartAppearanceSource Create() => new(path, Path.Combine(_tempRoot, "missing", "theme.json"),
            Path.Combine(_tempRoot, "missing", "defaults.json"), logger);
        var source = Create();
        var snapshots = await Task.WhenAll(System.Linq.Enumerable.Select(System.Linq.Enumerable.Range(0, 8), _ => source.LoadSnapshotAsync()));
        Assert.All(snapshots, snapshot =>
        {
            Assert.Equal(expected, snapshot.ChartSettings.ExportExtension?.DefaultNormalizationBars);
            Assert.Equal(new[] { FileReadOnlyChartAppearanceSource.WarningThemeSettingsMissing,
                FileReadOnlyChartAppearanceSource.WarningIndicatorDefaultsMissing }, snapshot.Warnings);
        });
        Assert.Equal(warnings, logger.Messages.Count);
        Assert.All(logger.Messages, message => Assert.Equal(StockAnalyzer.Core.Tests.Services.ReservedNormalizationTestLogger<FileReadOnlyChartAppearanceSource>.Expected, message));
        await Create().LoadSnapshotAsync();
        Assert.Equal(2 * warnings, logger.Messages.Count);
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        Assert.Equal(inventory, Directory.GetFileSystemEntries(_tempRoot, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ReservedNormalization_ThrowingWarningLoggerKeepsValidReadOnlySnapshot()
    {
        string path = Path.Combine(_tempRoot, "user_chart_settings.json");
        await File.WriteAllTextAsync(path, "{\"defaultStrokeThickness\":3.5,\"exportExtension\":{\"defaultNormalizationBars\":60}}");
        byte[] original = await File.ReadAllBytesAsync(path);
        string[] before = Directory.GetFileSystemEntries(_tempRoot, "*", SearchOption.AllDirectories);
        var logger = new StockAnalyzer.Core.Tests.Services.ReservedNormalizationTestLogger<FileReadOnlyChartAppearanceSource>
        {
            ThrowOnReservedWarning = true
        };
        var source = new FileReadOnlyChartAppearanceSource(path, Path.Combine(_tempRoot, "missing", "theme.json"),
            Path.Combine(_tempRoot, "missing", "defaults.json"), logger);

        for (int i = 0; i < 2; i++)
        {
            var snapshot = await source.LoadSnapshotAsync();
            Assert.Equal(60, snapshot.ChartSettings.ExportExtension?.DefaultNormalizationBars);
            Assert.Equal(3.5, snapshot.ChartSettings.DefaultStrokeThickness);
            Assert.Equal(new[] { FileReadOnlyChartAppearanceSource.WarningThemeSettingsMissing,
                FileReadOnlyChartAppearanceSource.WarningIndicatorDefaultsMissing }, snapshot.Warnings);
        }
        Assert.Equal(StockAnalyzer.Core.Tests.Services.ReservedNormalizationTestLogger<FileReadOnlyChartAppearanceSource>.Expected, Assert.Single(logger.Messages));
        Assert.Equal(before, Directory.GetFileSystemEntries(_tempRoot, "*", SearchOption.AllDirectories));
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task ReservedNormalization_MissingThenNullThenNonNullDoesNotConsumeGuardEarly()
    {
        string path = Path.Combine(_tempRoot, "later", "settings.json");
        var logger = new StockAnalyzer.Core.Tests.Services.ReservedNormalizationTestLogger<FileReadOnlyChartAppearanceSource>();
        var source = new FileReadOnlyChartAppearanceSource(path, Path.Combine(_tempRoot, "theme.json"), Path.Combine(_tempRoot, "defaults.json"), logger);
        await source.LoadSnapshotAsync();
        Assert.Empty(Directory.GetFileSystemEntries(_tempRoot));
        Assert.Empty(logger.Messages);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{\"exportExtension\":{\"defaultNormalizationBars\":null}}");
        await source.LoadSnapshotAsync();
        Assert.Empty(logger.Messages);
        await File.WriteAllTextAsync(path, "{\"exportExtension\":{\"defaultNormalizationBars\":0}}");
        await source.LoadSnapshotAsync();
        await source.LoadSnapshotAsync();
        Assert.Equal(StockAnalyzer.Core.Tests.Services.ReservedNormalizationTestLogger<FileReadOnlyChartAppearanceSource>.Expected, Assert.Single(logger.Messages));
    }
}
