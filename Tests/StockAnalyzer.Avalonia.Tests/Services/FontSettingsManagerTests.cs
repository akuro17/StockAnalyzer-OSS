using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless.XUnit;
using StockAnalyzer.Avalonia.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

public sealed class FontSettingsManagerTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"font-settings-{Guid.NewGuid():N}");
    private readonly string _settingsFilePath;

    public FontSettingsManagerTests()
    {
        Directory.CreateDirectory(_directory);
        _settingsFilePath = Path.Combine(_directory, "user_font_settings.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { /* best-effort cleanup */ }
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(11.9)]
    [InlineData(24.1)]
    public void Setters_RejectNonFiniteAndOutOfRangeValues(double invalid)
    {
        var manager = new FontSettingsManager(_settingsFilePath);

        manager.SetBaseFontSize(invalid);
        manager.SetTitleFontSize(invalid);
        manager.SetDetailFontSize(invalid);
        manager.SetHelperFontSize(invalid);
        manager.SetTooltipFontSize(invalid);

        Assert.Equal(FontDefaults.Base, manager.BaseFontSize);
        Assert.Equal(FontDefaults.Title, manager.TitleFontSize);
        Assert.Equal(FontDefaults.Detail, manager.DetailFontSize);
        Assert.Equal(FontDefaults.Helper, manager.HelperFontSize);
        Assert.Equal(FontDefaults.Tooltip, manager.TooltipFontSize);
    }

    [Theory]
    [InlineData(double.NaN, 16.0, 16.0)]
    [InlineData(double.PositiveInfinity, 20.0, 20.0)]
    [InlineData(double.NegativeInfinity, 16.0, 16.0)]
    [InlineData(11.9, 16.0, 12.0)]
    [InlineData(24.1, 20.0, 24.0)]
    [InlineData(18.0, 16.0, 18.0)]
    public void NormalizeFontSize_HandlesNonFiniteAndClampsRange(double input, double defaultSize, double expected)
    {
        Assert.Equal(expected, FontSettingsManager.NormalizeFontSize(input, defaultSize, "BaseFontSize"));
    }

    [AvaloniaFact]
    public async Task LoadAsync_WhenMissing_PersistsUtf8WithoutBom_AndSeedsDefaults()
    {
        var manager = new FontSettingsManager(_settingsFilePath);
        try
        {
            await manager.LoadAsync();

            Assert.True(File.Exists(_settingsFilePath));
            byte[] bytes = await File.ReadAllBytesAsync(_settingsFilePath);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
                "Persisted JSON must not carry a UTF-8 BOM.");

            Assert.Equal(FontDefaults.Base, manager.BaseFontSize);
            Assert.Equal(FontDefaults.Title, manager.TitleFontSize);
            Assert.Equal(FontDefaults.Detail, manager.DetailFontSize);
            Assert.Equal(FontDefaults.Helper, manager.HelperFontSize);
            Assert.Equal(FontDefaults.Tooltip, manager.TooltipFontSize);
        }
        finally
        {
            FontSettingsManager.SeedDefaultResources(Application.Current!.Resources);
        }
    }

    [AvaloniaFact]
    public async Task LoadAsync_ClampsOutOfRangeValues_PreservesZeroTooltipFallback_AndUpdatesResources()
    {
        await File.WriteAllTextAsync(_settingsFilePath, """
            {
              "BaseFontSize": 11.5,
              "TitleFontSize": 26.0,
              "DetailFontSize": 18.0,
              "HelperFontSize": -3.0,
              "TooltipFontSize": 0.0
            }
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var manager = new FontSettingsManager(_settingsFilePath);
        try
        {
            await manager.LoadAsync();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal(12.0, manager.BaseFontSize);
            Assert.Equal(24.0, manager.TitleFontSize);
            Assert.Equal(18.0, manager.DetailFontSize);
            Assert.Equal(12.0, manager.HelperFontSize);
            Assert.Equal(FontDefaults.Tooltip, manager.TooltipFontSize);

            var res = Application.Current!.Resources;
            Assert.Equal(12.0, (double)res["BaseFontSize"]!);
            Assert.Equal(12.0, (double)res["SubtitleFontSize"]!);
            Assert.Equal(24.0, (double)res["TitleFontSize"]!);
            Assert.Equal(18.0, (double)res["DetailFontSize"]!);
            Assert.Equal(12.0, (double)res["HelperFontSize"]!);
            Assert.Equal(FontDefaults.Tooltip, (double)res["TooltipFontSize"]!);
        }
        finally
        {
            FontSettingsManager.SeedDefaultResources(Application.Current!.Resources);
        }
    }

    [AvaloniaFact]
    public async Task LoadAsync_CorruptJson_UsesDefaultsAndNeverOverwritesFile()
    {
        const string corrupt = "{ invalid json";
        await File.WriteAllTextAsync(_settingsFilePath, corrupt);
        var manager = new FontSettingsManager(_settingsFilePath);
        manager.SetBaseFontSize(22.0);
        try
        {
            await manager.LoadAsync();

            Assert.Equal(FontDefaults.Base, manager.BaseFontSize);
            Assert.Equal(corrupt, await File.ReadAllTextAsync(_settingsFilePath));
            Assert.False(File.Exists(_settingsFilePath + ".bak"));
        }
        finally
        {
            FontSettingsManager.SeedDefaultResources(Application.Current!.Resources);
        }
    }

    [AvaloniaFact]
    public async Task ConcurrentLoadAndSave_DoNotDeadlock()
    {
        var manager = new FontSettingsManager(_settingsFilePath);
        try
        {
            var tasks = Enumerable.Range(0, 10)
                .Select(i => (i & 1) == 0 ? manager.LoadAsync() : manager.SaveAsync())
                .ToArray();
            var allDone = Task.WhenAll(tasks);
            var completed = await Task.WhenAny(allDone, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.Same(allDone, completed);
            await allDone;
        }
        finally
        {
            FontSettingsManager.SeedDefaultResources(Application.Current!.Resources);
        }
    }

    [AvaloniaFact]
    public void SeedDefaultResources_And_SetBaseFontSize_KeepSubtitleFontSizeSynchronized()
    {
        var res = Application.Current!.Resources;
        var manager = new FontSettingsManager(_settingsFilePath);
        try
        {
            FontSettingsManager.SeedDefaultResources(res);
            Assert.Equal(FontDefaults.Base, (double)res["SubtitleFontSize"]!);

            manager.SetBaseFontSize(20.0);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(20.0, (double)res["BaseFontSize"]!);
            Assert.Equal(20.0, (double)res["SubtitleFontSize"]!);
        }
        finally
        {
            FontSettingsManager.SeedDefaultResources(res);
        }
    }
}
