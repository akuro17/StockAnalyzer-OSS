using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Models.Settings;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public class ChartSettingsManagerTests
{
    [Fact]
    public async Task LoadAsync_ShouldRaiseSettingsChangedEvent()
    {
        // Arrange
        var manager = new ChartSettingsManager();
        bool eventRaised = false;
        manager.SettingsChanged += () => eventRaised = true;

        // Act
        await manager.LoadAsync();

        // Assert
        Assert.True(eventRaised, "LoadAsync should raise the SettingsChanged event to notify UI views.");
    }

    [Fact]
    public async Task UpdateAsync_ShouldPersistSettingsAndReadBackCorrectly()
    {
        // Arrange
        string testPath = Path.Combine(Path.GetTempPath(), $"chart_settings_{Guid.NewGuid()}.json");
        var manager = new ChartSettingsManager(testPath);
        var settings = new GlobalChartSettings();
        var customSettings = settings with { DefaultStrokeThickness = 2.5 };

        try
        {
            // Act
            await manager.UpdateAsync(customSettings);

            // Assert
            Assert.True(File.Exists(testPath));
            var loadedManager = new ChartSettingsManager(testPath);
            await loadedManager.LoadAsync();
            Assert.Equal(2.5, loadedManager.Current.DefaultStrokeThickness);
        }
        finally
        {
            if (File.Exists(testPath)) File.Delete(testPath);
            if (File.Exists(testPath + ".bak")) File.Delete(testPath + ".bak");
        }
    }

    [Fact]
    public void Validate_ClampsAndSanitizesChartImageExportPreferences()
    {
        var raw = new GlobalChartSettings
        {
            ExportImageDirectory = "  C:\\Exports  ",
            ExportImageFormat = (StockAnalyzer.Core.Models.Export.ImageExportFormat)999,
            ExportImageSizeMode = (StockAnalyzer.Core.Models.Export.ChartExportSizeMode)999,
            ExportImageCustomWidth = 10,
            ExportImageCustomHeight = 99999,
            ExportImageQuality = 5,
            ExportImageThemeName = "   "
        };

        var validated = raw.Validate();

        Assert.Equal("C:\\Exports", validated.ExportImageDirectory);
        Assert.Equal(StockAnalyzer.Core.Models.Export.ImageExportFormat.Png, validated.ExportImageFormat);
        Assert.Equal(StockAnalyzer.Core.Models.Export.ChartExportSizeMode.CurrentWindow, validated.ExportImageSizeMode);
        Assert.Equal(100, validated.ExportImageCustomWidth);
        Assert.Equal(8192, validated.ExportImageCustomHeight);
        Assert.Equal(10, validated.ExportImageQuality);
        Assert.Null(validated.ExportImageThemeName);
    }

    [Fact]
    public async Task UpdateAsync_PersistsAndRestoresExportPreferences()
    {
        string testPath = Path.Combine(Path.GetTempPath(), $"chart_settings_export_{Guid.NewGuid()}.json");
        var manager = new ChartSettingsManager(testPath);
        var custom = new GlobalChartSettings
        {
            ExportImageFormat = StockAnalyzer.Core.Models.Export.ImageExportFormat.Jpeg,
            ExportImageSizeMode = StockAnalyzer.Core.Models.Export.ChartExportSizeMode.Preset1920x1080,
            ExportImageQuality = 82,
            ExportImageThemeName = "Light",
            ExportImageIncludeCrosshair = true
        };

        try
        {
            await manager.UpdateAsync(custom);
            var reloaded = new ChartSettingsManager(testPath);
            await reloaded.LoadAsync();

            Assert.Equal(StockAnalyzer.Core.Models.Export.ImageExportFormat.Jpeg, reloaded.Current.ExportImageFormat);
            Assert.Equal(StockAnalyzer.Core.Models.Export.ChartExportSizeMode.Preset1920x1080, reloaded.Current.ExportImageSizeMode);
            Assert.Equal(82, reloaded.Current.ExportImageQuality);
            Assert.Equal("Light", reloaded.Current.ExportImageThemeName);
            Assert.True(reloaded.Current.ExportImageIncludeCrosshair);
        }
        finally
        {
            if (File.Exists(testPath)) File.Delete(testPath);
            if (File.Exists(testPath + ".bak")) File.Delete(testPath + ".bak");
        }
    }

    [Fact]
    public async Task LoadAsync_MigratesLegacyLockAspectRatioAndPreservesExplicitFreeAndCustomRatio()
    {
        string testPath = Path.Combine(Path.GetTempPath(), $"chart_settings_legacy_{Guid.NewGuid()}.json");
        try
        {
            // Legacy JSON without exportImageCustomSizingMode key and lockAspectRatio=false -> Free
            await File.WriteAllTextAsync(testPath, """{"exportImageLockAspectRatio": false}""");
            var legacyFalse = new ChartSettingsManager(testPath);
            await legacyFalse.LoadAsync();
            Assert.Equal(StockAnalyzer.Core.Models.Export.ChartExportCustomSizingMode.Free, legacyFalse.Current.ExportImageCustomSizingMode);
            Assert.False(legacyFalse.Current.ExportImageLockAspectRatio);

            // Legacy JSON without exportImageCustomSizingMode key and lockAspectRatio=true -> WindowAspectRatio
            await File.WriteAllTextAsync(testPath, """{"exportImageLockAspectRatio": true}""");
            var legacyTrue = new ChartSettingsManager(testPath);
            await legacyTrue.LoadAsync();
            Assert.Equal(StockAnalyzer.Core.Models.Export.ChartExportCustomSizingMode.WindowAspectRatio, legacyTrue.Current.ExportImageCustomSizingMode);
            Assert.True(legacyTrue.Current.ExportImageLockAspectRatio);

            // Explicit Free (0) even when exportImageLockAspectRatio is omitted (defaults true in record)
            await File.WriteAllTextAsync(testPath, """{"exportImageCustomSizingMode": 0}""");
            var explicitFree = new ChartSettingsManager(testPath);
            await explicitFree.LoadAsync();
            Assert.Equal(StockAnalyzer.Core.Models.Export.ChartExportCustomSizingMode.Free, explicitFree.Current.ExportImageCustomSizingMode);
            Assert.False(explicitFree.Current.ExportImageLockAspectRatio);

            // Persist and reload CustomRatio100
            var manager = new ChartSettingsManager(testPath);
            await manager.UpdateAsync(new GlobalChartSettings
            {
                ExportImageCustomSizingMode = StockAnalyzer.Core.Models.Export.ChartExportCustomSizingMode.CustomRatio100,
                ExportImageRatioBaseAxis = StockAnalyzer.Core.Models.Export.ChartExportRatioBaseAxis.Height,
                ExportImageAspectRatioPercent = 56.25m
            });
            var reloaded = new ChartSettingsManager(testPath);
            await reloaded.LoadAsync();
            Assert.Equal(StockAnalyzer.Core.Models.Export.ChartExportCustomSizingMode.CustomRatio100, reloaded.Current.ExportImageCustomSizingMode);
            Assert.False(reloaded.Current.ExportImageLockAspectRatio);
            Assert.Equal(StockAnalyzer.Core.Models.Export.ChartExportRatioBaseAxis.Height, reloaded.Current.ExportImageRatioBaseAxis);
            Assert.Equal(56.25m, reloaded.Current.ExportImageAspectRatioPercent);
        }
        finally
        {
            if (File.Exists(testPath)) File.Delete(testPath);
            if (File.Exists(testPath + ".bak")) File.Delete(testPath + ".bak");
        }
    }

    [Fact]
    public void Validate_SanitizesInvalidAspectRatioPreferences()
    {
        var raw = new GlobalChartSettings
        {
            ExportImageCustomSizingMode = (StockAnalyzer.Core.Models.Export.ChartExportCustomSizingMode)99,
            ExportImageLockAspectRatio = false,
            ExportImageRatioBaseAxis = (StockAnalyzer.Core.Models.Export.ChartExportRatioBaseAxis)99,
            ExportImageAspectRatioPercent = 56.256m
        };

        var validated = raw.Validate();

        Assert.Equal(StockAnalyzer.Core.Models.Export.ChartExportCustomSizingMode.Free, validated.ExportImageCustomSizingMode);
        Assert.False(validated.ExportImageLockAspectRatio);
        Assert.Equal(StockAnalyzer.Core.Models.Export.ChartExportRatioBaseAxis.Width, validated.ExportImageRatioBaseAxis);
        Assert.Equal(56.26m, validated.ExportImageAspectRatioPercent);

        var lowRatio = (raw with { ExportImageAspectRatioPercent = 1m }).Validate();
        Assert.Equal(10m, lowRatio.ExportImageAspectRatioPercent);

        var highRatio = (raw with { ExportImageAspectRatioPercent = 2000m }).Validate();
        Assert.Equal(1000m, highRatio.ExportImageAspectRatioPercent);
    }

    [Fact]
    public async Task UpdateAsync_WhenDataStorageIsReadOnly_SkipsDiskWriteAndUpdatesMemory()
    {
        string testPath = Path.Combine(Path.GetTempPath(), $"test_readonly_settings_{Guid.NewGuid():N}.json");
        try
        {
            var readOnlyState = new StockAnalyzer.Core.Common.DataStorageState(
                new StockAnalyzer.Core.Common.DataStorageStatus(
                    IsWritable: false,
                    Reason: StockAnalyzer.Core.Common.DataStorageReadOnlyReason.DataRootNotWritable,
                    DataRoot: Path.GetTempPath(),
                    Detail: "Read-only test"));

            var manager = new ChartSettingsManager(testPath, logger: null, dataStorageState: readOnlyState);
            bool changedFired = false;
            manager.SettingsChanged += () => changedFired = true;

            await manager.UpdateAsync(new GlobalChartSettings
            {
                ExportExtension = new ChartExportExtensionSettings
                {
                    UseTransparentBackground = true,
                    DefaultNormalizationBars = 60
                }
            });

            Assert.True(changedFired);
            Assert.False(File.Exists(testPath));
            Assert.NotNull(manager.Current.ExportExtension);
            Assert.True(manager.Current.ExportExtension!.UseTransparentBackground);
            Assert.Equal(60, manager.Current.ExportExtension.DefaultNormalizationBars);
        }
        finally
        {
            if (File.Exists(testPath)) File.Delete(testPath);
            if (File.Exists(testPath + ".bak")) File.Delete(testPath + ".bak");
        }
    }

    [Fact]
    public async Task UpdateAsync_AndLoadAsync_ShouldPersistExportExtensionSettings()
    {
        string testPath = Path.Combine(Path.GetTempPath(), $"test_ext_settings_{Guid.NewGuid():N}.json");
        try
        {
            var manager = new ChartSettingsManager(testPath);
            await manager.UpdateAsync(new GlobalChartSettings
            {
                ExportExtension = new ChartExportExtensionSettings
                {
                    UseTransparentBackground = true,
                    TargetMode = StockAnalyzer.Core.Models.Export.ChartExportTargetMode.SelectedIndicator,
                    IndicatorYAxisScaleMode = "PriceRange",
                    DefaultNormalizationBars = 45,
                    BaselineAboveColor = "#00AA55",
                    BaselineBelowColor = "#CC2233",
                    BaselineLineColor = "#AAAAAA",
                    BaselineLineStyle = "Solid"
                }
            });

            var reloaded = new ChartSettingsManager(testPath);
            await reloaded.LoadAsync();

            Assert.NotNull(reloaded.Current.ExportExtension);
            Assert.True(reloaded.Current.ExportExtension!.UseTransparentBackground);
            Assert.Equal(StockAnalyzer.Core.Models.Export.ChartExportTargetMode.SelectedIndicator, reloaded.Current.ExportExtension.TargetMode);
            Assert.Equal("PriceRange", reloaded.Current.ExportExtension.IndicatorYAxisScaleMode);
            Assert.Equal(45, reloaded.Current.ExportExtension.DefaultNormalizationBars);
            Assert.Equal("#00AA55", reloaded.Current.ExportExtension.BaselineAboveColor);
            Assert.Equal("#CC2233", reloaded.Current.ExportExtension.BaselineBelowColor);
            Assert.Equal("#AAAAAA", reloaded.Current.ExportExtension.BaselineLineColor);
            Assert.Equal("Solid", reloaded.Current.ExportExtension.BaselineLineStyle);
        }
        finally
        {
            if (File.Exists(testPath)) File.Delete(testPath);
            if (File.Exists(testPath + ".bak")) File.Delete(testPath + ".bak");
        }
    }

    [Fact]
    public async Task LoadAsync_WhenDataStorageIsReadOnlyAndFileIsCorrupted_FallsBackWithoutCreatingCorruptBackup()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"test_ro_corrupt_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string testPath = Path.Combine(tempDir, "user_chart_settings.json");
        try
        {
            await File.WriteAllTextAsync(testPath, "{ invalid json");

            var readOnlyState = new StockAnalyzer.Core.Common.DataStorageState(
                new StockAnalyzer.Core.Common.DataStorageStatus(
                    IsWritable: false,
                    Reason: StockAnalyzer.Core.Common.DataStorageReadOnlyReason.DataRootNotWritable,
                    DataRoot: tempDir,
                    Detail: "Read-only corruption test"));

            var manager = new ChartSettingsManager(testPath, logger: null, dataStorageState: readOnlyState);
            await manager.LoadAsync();

            Assert.Null(manager.Current.ExportExtension);
            Assert.Equal(ChartSettingsConstants.DefaultStrokeThicknessValue, manager.Current.DefaultStrokeThickness);

            string[] files = Directory.GetFiles(tempDir);
            Assert.Single(files);
            Assert.Equal(testPath, files[0]);
            Assert.DoesNotContain(files, f => f.Contains(".corrupt", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task UpdateAsync_DoesNotCreateBakOrTmpFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"chart_settings_nobak_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string testPath = Path.Combine(tempDir, "user_chart_settings.json");

        try
        {
            var manager = new ChartSettingsManager(testPath);
            await manager.UpdateAsync(new GlobalChartSettings { DefaultStrokeThickness = 2.0 });
            await manager.UpdateAsync(new GlobalChartSettings
            {
                DefaultStrokeThickness = 3.5,
                ExportExtension = new ChartExportExtensionSettings { UseTransparentBackground = true }
            });

            Assert.True(File.Exists(testPath));
            Assert.False(File.Exists(testPath + ".bak"));

            string[] files = Directory.GetFiles(tempDir);
            Assert.Single(files);
            Assert.Equal(testPath, files[0]);
            Assert.DoesNotContain(files, f => f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(files, f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task EnsureLoadedAsync_SingleFlightLoadsOnceAcrossConcurrentCallers_AndRetriesAfterFault()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"chart_settings_sf_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string testPath = Path.Combine(tempDir, "user_chart_settings.json");

        try
        {
            var writer = new ChartSettingsManager(testPath);
            await writer.UpdateAsync(new GlobalChartSettings { DefaultStrokeThickness = 4.0 });

            var manager = new ChartSettingsManager(testPath);
            int loadNotifications = 0;
            bool shouldFail = true;

            void Handler()
            {
                if (shouldFail)
                {
                    throw new InvalidOperationException("Transient listener fault");
                }
                Interlocked.Increment(ref loadNotifications);
            }

            manager.SettingsChanged += Handler;

            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.EnsureLoadedAsync());

            shouldFail = false;
            Task[] concurrentLoads = Enumerable.Range(0, 8)
                .Select(_ => manager.EnsureLoadedAsync())
                .ToArray();
            await Task.WhenAll(concurrentLoads);

            Assert.Equal(1, loadNotifications);
            Assert.Equal(4.0, manager.Current.DefaultStrokeThickness);

            // Subsequent call returns already-loaded state without re-reading or re-notifying.
            await manager.EnsureLoadedAsync();
            Assert.Equal(1, loadNotifications);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AtomicJsonFile_ConcurrentOpenForReadAndUpdateAsync_SucceedWithoutSharingViolation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"chart_settings_concurrent_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string testPath = Path.Combine(tempDir, "user_chart_settings.json");

        try
        {
            var manager = new ChartSettingsManager(testPath);
            await manager.UpdateAsync(new GlobalChartSettings { ExportImageQuality = 85 });

            // OpenForRead shares delete access so an active reader never blocks UpdateAsync replace/commit.
            using (var sharedReader = AtomicJsonFile.OpenForRead(testPath))
            {
                await manager.UpdateAsync(new GlobalChartSettings
                {
                    ExportImageQuality = 92,
                    ExportExtension = new ChartExportExtensionSettings { UseTransparentBackground = true }
                });
                using var reader = new StreamReader(sharedReader);
                string snapshotJson = await reader.ReadToEndAsync();
                Assert.Contains("85", snapshotJson, StringComparison.Ordinal);
            }

            // Concurrent in-process LoadAsync and UpdateAsync serialize cleanly via SerializedPathGate without creating .corrupt/.bak/.tmp files.
            Task writeLoop = Task.Run(async () =>
            {
                for (int i = 0; i < 20; i++)
                {
                    await manager.UpdateAsync(new GlobalChartSettings
                    {
                        ExportImageQuality = 60 + (i % 40),
                        ExportExtension = new ChartExportExtensionSettings { UseTransparentBackground = (i % 2) == 0 }
                    });
                }
            });

            Task loadLoop = Task.Run(async () =>
            {
                for (int i = 0; i < 20; i++)
                {
                    await manager.LoadAsync();
                    Assert.InRange(manager.Current.ExportImageQuality, 60, 99);
                }
            });

            await Task.WhenAll(writeLoop, loadLoop);

            string[] files = Directory.GetFiles(tempDir);
            Assert.Single(files);
            Assert.Equal(testPath, files[0]);
            Assert.False(File.Exists(testPath + ".bak"));
            Assert.DoesNotContain(files, f => f.Contains(".corrupt", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(files, f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ChartSettingsManager_SourceGeneratedSaveAndLoad_PreservesCamelCaseAndLegacyOptionsOverload()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"chart_settings_aot_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string managerPath = Path.Combine(tempDir, "user_chart_settings.json");
        string legacyPath = Path.Combine(tempDir, "legacy_options.json");

        try
        {
            var manager = new ChartSettingsManager(managerPath);
            await manager.UpdateAsync(new GlobalChartSettings
            {
                DefaultStrokeThickness = 3.5,
                BacktestEquityColorMode = StockAnalyzer.Core.Models.Backtest.Configuration.BacktestEquityColorMode.PreviousBar,
                ExportExtension = new ChartExportExtensionSettings { DefaultNormalizationBars = 120 }
            });

            string persisted = await File.ReadAllTextAsync(managerPath);
            Assert.Contains("\"defaultStrokeThickness\": 3.5", persisted, StringComparison.Ordinal);
            Assert.Contains("\"backtestEquityColorMode\": 1", persisted, StringComparison.Ordinal);
            Assert.Contains("\"defaultNormalizationBars\": 120", persisted, StringComparison.Ordinal);

            var reloaded = new ChartSettingsManager(managerPath);
            await reloaded.LoadAsync();
            Assert.Equal(3.5, reloaded.Current.DefaultStrokeThickness);
            Assert.Equal(StockAnalyzer.Core.Models.Backtest.Configuration.BacktestEquityColorMode.PreviousBar, reloaded.Current.BacktestEquityColorMode);
            Assert.Equal(120, reloaded.Current.ExportExtension?.DefaultNormalizationBars);

            GlobalChartSettings? aotFullLoaded = await AtomicJsonFile.LoadAsync(managerPath, GlobalChartSettingsJsonContext.Default.GlobalChartSettings);
            Assert.NotNull(aotFullLoaded);
            Assert.Equal(3.5, aotFullLoaded!.DefaultStrokeThickness);
            Assert.Equal(StockAnalyzer.Core.Models.Backtest.Configuration.BacktestEquityColorMode.PreviousBar, aotFullLoaded.BacktestEquityColorMode);
            Assert.Equal(120, aotFullLoaded.ExportExtension?.DefaultNormalizationBars);

            // Prove existing JsonSerializerOptions? AtomicJsonFile overloads remain unchanged.
            var legacyPayload = new GlobalChartSettings { DefaultStrokeThickness = 2.25 };
            var legacyOptions = new System.Text.Json.JsonSerializerOptions { WriteIndented = false };
            await AtomicJsonFile.SaveAsync(legacyPath, legacyPayload, legacyOptions, preserveBackup: true);
            GlobalChartSettings? legacyLoaded = await AtomicJsonFile.LoadAsync<GlobalChartSettings>(legacyPath, legacyOptions);
            Assert.NotNull(legacyLoaded);
            Assert.Equal(2.25, legacyLoaded!.DefaultStrokeThickness);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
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
    public async Task ReservedNormalization_PersistedLoadWarnsOnceBeforeValidation(string json, int? expected, int warnings)
    {
        string directory = Path.Combine(Path.GetTempPath(), "chart_diagnostic_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "private-settings.json");
        try
        {
            await File.WriteAllTextAsync(path, json);
            byte[] original = await File.ReadAllBytesAsync(path);
            var logger = new ReservedNormalizationTestLogger<ChartSettingsManager>();
            var manager = new ChartSettingsManager(path, logger);
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => manager.LoadAsync()));
            await manager.EnsureLoadedAsync();
            Assert.Equal(expected, manager.Current.ExportExtension?.DefaultNormalizationBars);
            Assert.Equal(warnings, logger.Messages.Count);
            Assert.All(logger.Messages, message => Assert.Equal(ReservedNormalizationTestLogger<ChartSettingsManager>.Expected, message));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.Equal(new[] { path }, Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories));
            var second = new ChartSettingsManager(path, logger);
            await second.LoadAsync();
            Assert.Equal(2 * warnings, logger.Messages.Count);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ReservedNormalization_ThrowingWarningLoggerDoesNotRecoverValidFileAsCorrupt()
    {
        string directory = Path.Combine(Path.GetTempPath(), "chart_warning_failure_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "user_chart_settings.json");
        try
        {
            await File.WriteAllTextAsync(path, "{\"defaultStrokeThickness\":3.5,\"exportExtension\":{\"defaultNormalizationBars\":60}}");
            byte[] original = await File.ReadAllBytesAsync(path);
            var logger = new ReservedNormalizationTestLogger<ChartSettingsManager> { ThrowOnReservedWarning = true };
            var manager = new ChartSettingsManager(path, logger);

            await manager.LoadAsync();
            Assert.Equal((60, 1), (manager.Current.ExportExtension?.DefaultNormalizationBars ?? -1,
                Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories).Length));
            Assert.Equal(3.5, manager.Current.DefaultStrokeThickness);
            await manager.LoadAsync();
            Assert.Equal(60, manager.Current.ExportExtension?.DefaultNormalizationBars);
            Assert.Equal(ReservedNormalizationTestLogger<ChartSettingsManager>.Expected, Assert.Single(logger.Messages));
            Assert.Equal(new[] { path }, Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ReservedNormalization_NullLoadDoesNotConsumeGuardAndUpdatesDoNotWarn()
    {
        string path = Path.Combine(Path.GetTempPath(), "chart_diagnostic_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await File.WriteAllTextAsync(path, "{}");
            var logger = new ReservedNormalizationTestLogger<ChartSettingsManager>();
            var manager = new ChartSettingsManager(path, logger);
            await manager.LoadAsync();
            var value = new GlobalChartSettings { ExportExtension = new() { DefaultNormalizationBars = 60 } };
            manager.UpdatePreview(value);
            await manager.UpdateAsync(value);
            Assert.Empty(logger.Messages);
            await manager.LoadAsync();
            Assert.Equal(ReservedNormalizationTestLogger<ChartSettingsManager>.Expected, Assert.Single(logger.Messages));
            await manager.LoadAsync();
            Assert.Single(logger.Messages);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}


internal sealed class ReservedNormalizationTestLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
{
    internal const string Expected = "exportExtension.defaultNormalizationBars is deprecated/reserved and ignored by MCP/CLI. Use AiIntegration:DefaultNormalizationBars or explicit per-call barCount instead.";
    internal System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();
    internal bool ThrowOnReservedWarning { get; init; }
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;
    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id,
        TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (level != Microsoft.Extensions.Logging.LogLevel.Warning) return;
        string message = formatter(state, exception);
        Messages.Enqueue(message);
        if (ThrowOnReservedWarning && string.Equals(message, Expected, StringComparison.Ordinal))
            throw new IOException("Synthetic failure writing the reserved normalization warning.");
    }
}
