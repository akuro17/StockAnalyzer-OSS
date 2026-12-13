using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Models.Settings;
using System;
using System.IO;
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
}
