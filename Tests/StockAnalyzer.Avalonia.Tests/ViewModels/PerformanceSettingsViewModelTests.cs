using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class PerformanceSettingsViewModelTests : IDisposable
{
    private const long GiB = DynamicResourceBoundsCalculator.Gibibyte;
    private const long MiB = DynamicResourceBoundsCalculator.Mebibyte;

    private readonly string _tempDir;
    private readonly string _configPath;

    public PerformanceSettingsViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"PerfVmTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, PerformanceProfile.ConfigFileName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
    }

    private PerformanceProfileService CreateService(HardwareCapabilitySnapshot? snapshot = null, long? startupGpu = null)
        => new(
            _configPath,
            snapshot ?? new HardwareCapabilitySnapshot(8, 16 * GiB, Is64BitProcess: true),
            startupGpuOverrideBytes: startupGpu);

    [Fact]
    public async Task EditingBuiltInPreset_TrySaveChangesAsync_ForksNewCustomProfileNonDestructively()
    {
        var service = CreateService(startupGpu: RenderingLimits.DefaultMaxGpuResourceSizeBytes);
        var sut = new PerformanceSettingsViewModel(service);
        var standardParamsBefore = service.BuiltInPresets.First(p => p.Id == PerformanceProfile.BuiltInStandardId).Parameters;

        Assert.True(sut.IsSelectedBuiltIn);
        Assert.False(sut.IsModified);

        sut.MaxGpuCacheMiB = 512m;
        sut.CustomProfileName = "Workstation 512M";

        Assert.True(sut.IsModified);
        bool saved = await sut.TrySaveChangesAsync();

        Assert.True(saved);
        Assert.False(sut.IsModified);
        Assert.False(sut.IsSelectedBuiltIn);
        Assert.True(sut.CanDeleteSelectedCustom);
        Assert.True(sut.RequiresRestartBanner);
        Assert.StartsWith(PerformanceProfile.CustomPrefix, service.ActiveProfile.Id, StringComparison.Ordinal);
        Assert.Equal("Workstation 512M", service.ActiveProfile.DisplayName);
        // Built-in standard stays immutable
        Assert.Equal(standardParamsBefore, service.BuiltInPresets.First(p => p.Id == PerformanceProfile.BuiltInStandardId).Parameters);
    }

    [Fact]
    public async Task OutOfHardBoundsValue_BlocksSaveWithHardError_WhileSoftWarningAllowsSave()
    {
        var service = CreateService(new HardwareCapabilitySnapshot(8, 16 * GiB, Is64BitProcess: true));
        var sut = new PerformanceSettingsViewModel(service);

        // Hard violation (1 MiB < 16 MiB floor)
        sut.MaxGpuCacheMiB = 1m;
        Assert.True(sut.HasHardErrors);
        Assert.False(await sut.TrySaveChangesAsync());

        // Valid within hard bounds, outside recommended concurrency (soft warning only)
        sut.MaxGpuCacheMiB = 128m;
        sut.AutoScaleParallelism = false;
        sut.MaxParallelism = 32m;

        Assert.False(sut.HasHardErrors);
        Assert.True(sut.HasSoftWarnings);
        Assert.True(await sut.TrySaveChangesAsync());
    }

    [Fact]
    public async Task RevertChanges_And_DeleteCustom_BehaveCleanly()
    {
        var service = CreateService();
        var sut = new PerformanceSettingsViewModel(service);

        sut.ReservedCpuCores = 0m;
        Assert.True(sut.IsModified);
        sut.RevertChanges();
        Assert.False(sut.IsModified);
        Assert.Equal(service.ActiveProfile.Parameters.ReservedCpuCores, (int)sut.ReservedCpuCores!.Value);

        await sut.SaveAsNewCustomCommand.ExecuteAsync(null);
        Assert.False(sut.IsSelectedBuiltIn);
        await sut.DeleteSelectedCustomCommand.ExecuteAsync(null);
        Assert.True(sut.IsSelectedBuiltIn);
        Assert.Equal(PerformanceProfile.BuiltInStandardId, service.ActiveProfile.Id);
    }

    [Fact]
    public void SettingsViewModel_NavigatesToPerformanceCategory()
    {
        var service = CreateService();
        var services = new ServiceCollection();
        services.AddSingleton<StockAnalyzer.Core.Theme.IThemeManager>(new StockAnalyzer.Core.Theme.ThemeManager());
        services.AddTransient<ThemeSettingsViewModel>();
        services.AddSingleton<IPerformanceProfileService>(service);
        services.AddTransient<PerformanceSettingsViewModel>();

        using var settingsVm = new SettingsViewModel(services.BuildServiceProvider());
        var category = SettingsConstants.Categories.First(c => c.Key == SettingsConstants.Keys.Performance);

        settingsVm.SelectedCategory = category;

        var page = Assert.IsType<PerformanceSettingsViewModel>(settingsVm.CurrentPage);
        Assert.Equal("Settings_Performance", page.TitleKey);
    }

    [Fact]
    public async Task ToggleHeavyProgressAndWarning_PersistsThroughTrySaveChangesAsync()
    {
        var service = CreateService();
        var vm = new PerformanceSettingsViewModel(service);
        Assert.True(vm.EnableHeavyCalculationProgressAndWarning);

        vm.EnableHeavyCalculationProgressAndWarning = false;
        Assert.True(await vm.TrySaveChangesAsync());

        Assert.False(service.ResolveEffectiveResources().IsHeavyCalculationProgressAndWarningEnabled);
    }
}
