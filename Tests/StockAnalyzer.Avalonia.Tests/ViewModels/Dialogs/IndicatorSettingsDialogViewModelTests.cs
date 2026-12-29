using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.ViewModels.Backtest;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Templates;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels.Dialogs;

/// <summary>
/// Coverage for HasDynamicPeriodDriver (DynamicPeriodParameterVisibility feature): its ON/OFF
/// round-trip sync with CoreIndicatorSettings.DynamicPeriodIndicatorId, and the regression fixed
/// this session where switching SelectedIndicator away and back reset the driver to OFF because
/// UpdateReferenceOptions() clearing AvailableDynamicPeriodDrivers transiently nulled the bound
/// ComboBox selection back into the model.
/// </summary>
[Collection("LocalizationSharedState")]
public class IndicatorSettingsDialogViewModelTests : IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    public IndicatorSettingsDialogViewModelTests()
    {
        // Both the localization and messenger collections disable parallel execution.
        LocalizationManager.Instance.Initialize("en");
    }

    private IndicatorSettingsDialogViewModel CreateViewModel(IIndicatorUserDefaultService? userDefaultService = null)
    {
        var mockDialogService = new Mock<IDialogService>();
        var mockToastService = new Mock<IToastNotificationService>();
        var mockTemplateService = new Mock<ITemplateService>();
        mockTemplateService
            .Setup(s => s.GetAllAsync<IndicatorTemplate>(TemplateType.Indicator))
            .ReturnsAsync(new List<IndicatorTemplate>());

        var mockUserDefaultService = userDefaultService ?? new Mock<IIndicatorUserDefaultService>().Object;

        var vm = new IndicatorSettingsDialogViewModel(
            mockDialogService.Object,
            IndicatorFactory.Default,
            mockToastService.Object,
            mockTemplateService.Object,
            mockUserDefaultService);
        _disposables.Add(vm);
        return vm;
    }

    public void Dispose()
    {
        foreach (var d in _disposables)
        {
            d.Dispose();
        }
        _disposables.Clear();
    }

    private static CoreIndicatorSettings CreateSmaSettings(string id, int period)
    {
        return new CoreIndicatorSettings
        {
            Id = id,
            DisplayName = $"SMA({period})",
            TypeEnum = IndicatorType.SMA,
            Category = CoreIndicatorCategory.Trend,
            IsEnabled = true,
            ParameterObject = new CoreSmaParameter { Period = period }
        };
    }

    [Fact]
    public void HasDynamicPeriodDriver_TurningOn_SelectsFirstAvailableDriver_AndSyncsBackingId()
    {
        var vm = CreateViewModel();
        vm.Initialize(new[] { CreateSmaSettings("a", 14), CreateSmaSettings("b", 20) });

        Assert.False(vm.HasDynamicPeriodDriver);
        Assert.True(string.IsNullOrEmpty(vm.SelectedIndicator!.DynamicPeriodIndicatorId));

        vm.HasDynamicPeriodDriver = true;

        Assert.True(vm.HasDynamicPeriodDriver);
        Assert.Equal("b", vm.SelectedIndicator!.DynamicPeriodIndicatorId);
    }

    [Fact]
    public void HasDynamicPeriodDriver_TurningOff_ClearsBackingId()
    {
        var vm = CreateViewModel();
        vm.Initialize(new[] { CreateSmaSettings("a", 14), CreateSmaSettings("b", 20) });
        vm.HasDynamicPeriodDriver = true;

        vm.HasDynamicPeriodDriver = false;

        Assert.False(vm.HasDynamicPeriodDriver);
        Assert.True(string.IsNullOrEmpty(vm.SelectedIndicator!.DynamicPeriodIndicatorId));
    }

    [Fact]
    public void SwitchingSelectedIndicatorAwayAndBack_PreservesDynamicPeriodDriver()
    {
        var vm = CreateViewModel();
        vm.Initialize(new[] { CreateSmaSettings("a", 14), CreateSmaSettings("b", 20) });

        var indicatorA = vm.Indicators[0];
        var indicatorB = vm.Indicators[1];

        vm.SelectedIndicator = indicatorA;
        vm.HasDynamicPeriodDriver = true;
        var driverIdAfterEnable = indicatorA.DynamicPeriodIndicatorId;
        Assert.False(string.IsNullOrEmpty(driverIdAfterEnable));

        // Regression for the "switch away and back resets to OFF" bug: UpdateReferenceOptions()
        // clears/rebuilds AvailableDynamicPeriodDrivers on every SelectedIndicator change, which
        // used to transiently null-out the currently selected indicator's DynamicPeriodIndicatorId
        // via the TwoWay-bound SelectedDynamicPeriodDriverOption setter.
        vm.SelectedIndicator = indicatorB;
        vm.SelectedIndicator = indicatorA;

        Assert.True(vm.HasDynamicPeriodDriver);
        Assert.Equal(driverIdAfterEnable, indicatorA.DynamicPeriodIndicatorId);
    }

    [Fact]
    public void HasDynamicPeriodDriver_TurningOnWithNoAvailableDrivers_StaysOff_AndNotifiesPropertyChanged()
    {
        // Regression for the constraint-check finding M-1a: with a single indicator loaded,
        // AvailableDynamicPeriodDrivers contains only the "(None)" sentinel, so there is no
        // candidate driver. The setter's early-return branch must still raise PropertyChanged
        // so a bound CheckBox re-reads the getter (false) instead of staying visually checked.
        var vm = CreateViewModel();
        vm.Initialize(new[] { CreateSmaSettings("a", 14) });

        var raisedProperties = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => raisedProperties.Add(e.PropertyName);

        vm.HasDynamicPeriodDriver = true;

        Assert.False(vm.HasDynamicPeriodDriver);
        Assert.True(string.IsNullOrEmpty(vm.SelectedIndicator!.DynamicPeriodIndicatorId));
        Assert.Contains(nameof(IndicatorSettingsDialogViewModel.HasDynamicPeriodDriver), raisedProperties);
    }

    [Fact]
    public void HiddenParameterTags_StaysEmpty_WhenDynamicPeriodDriverIsActive()
    {
        // Period remains editable even when a Dynamic Period Driver is assigned: the static value
        // is still used as AdaptiveSmoothingHelper.CalculateAdaptiveSma's defaultPeriod fallback for
        // bars where the driver has no value yet, so it must stay visible/editable, not hidden.
        // Also covers the Library tab, which binds the same VM-level HiddenParameterTags property.
        var vm = CreateViewModel();
        vm.Initialize(new[] { CreateSmaSettings("a", 14), CreateSmaSettings("b", 20) });

        vm.HasDynamicPeriodDriver = true;

        Assert.True(vm.HasDynamicPeriodDriver);
        Assert.Empty(vm.HiddenParameterTags);
    }

    [Fact]
    public void SupportsDynamicPeriod_SinglePeriodIndicator_ReturnsTrue()
    {
        var vm = CreateViewModel();
        vm.Initialize(new[] { CreateSmaSettings("sma", 20) });

        Assert.True(vm.SupportsDynamicPeriod);
    }

    [Fact]
    public void SupportsDynamicPeriod_MultiPeriodIndicator_ReturnsTrue()
    {
        var vm = CreateViewModel();
        var ichimokuSettings = new CoreIndicatorSettings
        {
            Id = "ichi",
            DisplayName = "Ichimoku",
            TypeEnum = IndicatorType.Ichimoku,
            Category = CoreIndicatorCategory.Trend,
            IsEnabled = true,
            ParameterObject = new CoreIchimokuParameter()
        };
        var macdSettings = new CoreIndicatorSettings
        {
            Id = "macd",
            DisplayName = "MACD",
            TypeEnum = IndicatorType.MACD,
            Category = CoreIndicatorCategory.Oscillator,
            IsEnabled = true,
            ParameterObject = new CoreMacdParameter()
        };

        vm.Initialize(new[] { ichimokuSettings, macdSettings });

        vm.SelectedIndicator = ichimokuSettings;
        Assert.True(vm.SupportsDynamicPeriod);

        vm.SelectedIndicator = macdSettings;
        Assert.True(vm.SupportsDynamicPeriod);
    }

    [Fact]
    public void SupportsDynamicPeriod_NonPeriodIndicatorOrNull_ReturnsFalse()
    {
        var vm = CreateViewModel();
        var avwapSettings = new CoreIndicatorSettings
        {
            Id = "avwap",
            DisplayName = "Anchored VWAP",
            TypeEnum = IndicatorType.AnchoredVWAP,
            Category = CoreIndicatorCategory.Other,
            IsEnabled = true,
            ParameterObject = new CoreAnchoredVwapParameter()
        };

        vm.Initialize(new[] { avwapSettings });
        vm.SelectedIndicator = avwapSettings;
        Assert.False(vm.SupportsDynamicPeriod);

        vm.SelectedIndicator = null;
        Assert.False(vm.SupportsDynamicPeriod);
    }

    [Fact]
    public void PriceTypeOptions_MatchesPriceDataHelper_WithCloseDefault()
    {
        var vm = CreateViewModel();
        Assert.Equal(PriceDataHelper.PriceTypeOptions, vm.PriceTypeOptions);
        Assert.Equal(PriceType.Close, vm.PriceTypeOptions[3]); // Close below Low
    }

    [Fact]
    public void SelectedCatalogItem_WhenSelected_ClonesDefaultSettingsAndUpdatesPreviewName()
    {
        var vm = CreateViewModel();
        Assert.NotEmpty(vm.FilteredCatalogItems);

        var smaItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
        vm.SelectedCatalogItem = smaItem;

        Assert.NotNull(vm.SelectedLibraryIndicatorSettings);
        Assert.Equal(IndicatorType.SMA, vm.SelectedLibraryIndicatorSettings.TypeEnum);
        Assert.False(vm.UseShortName);
        Assert.Equal("Simple Moving Average (20)", vm.LibraryIndicatorPreviewName);
    }

    [Fact]
    public void UseShortName_Toggle_UpdatesPreviewNameBetweenLongAndShort()
    {
        var vm = CreateViewModel();
        var smaItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
        vm.SelectedCatalogItem = smaItem;

        Assert.Equal("Simple Moving Average (20)", vm.LibraryIndicatorPreviewName);

        vm.UseShortName = true;
        Assert.Equal("SMA(20)", vm.LibraryIndicatorPreviewName);

        vm.UseShortName = false;
        Assert.Equal("Simple Moving Average (20)", vm.LibraryIndicatorPreviewName);
    }

    [Fact]
    public void ParameterChange_InLibraryMode_UpdatesPreviewNameDynamically()
    {
        var vm = CreateViewModel();
        var smaItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
        vm.SelectedCatalogItem = smaItem;

        var smaParam = Assert.IsType<CoreSmaParameter>(vm.SelectedLibraryIndicatorSettings!.ParameterObject);
        smaParam.Period = 25;

        Assert.Equal("Simple Moving Average (25)", vm.LibraryIndicatorPreviewName);

        vm.UseShortName = true;
        Assert.Equal("SMA(25)", vm.LibraryIndicatorPreviewName);
    }

    [Fact]
    public void AddSelectedLibraryIndicatorCommand_AddsConfiguredIndicatorToIndicatorsList()
    {
        var vm = CreateViewModel();
        vm.Initialize(new List<CoreIndicatorSettings>());

        var smaItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
        vm.SelectedCatalogItem = smaItem;

        var smaParam = Assert.IsType<CoreSmaParameter>(vm.SelectedLibraryIndicatorSettings!.ParameterObject);
        smaParam.Period = 50;
        vm.UseShortName = true;

        vm.AddSelectedLibraryIndicatorCommand.Execute(null);

        Assert.Single(vm.Indicators);
        var added = vm.Indicators[0];
        Assert.Equal("SMA(50)", added.DisplayName);
        Assert.True(added.UseShortName);
        Assert.True(added.IsEnabled);
        var addedParam = Assert.IsType<CoreSmaParameter>(added.ParameterObject);
        Assert.Equal(50, addedParam.Period);
    }

    [Fact]
    public void AddSelectedLibraryIndicatorCommand_WhenLongName_AddsWithLongNameAndPeriod()
    {
        var vm = CreateViewModel();
        vm.Initialize(new List<CoreIndicatorSettings>());

        var smaItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
        vm.SelectedCatalogItem = smaItem;

        var smaParam = Assert.IsType<CoreSmaParameter>(vm.SelectedLibraryIndicatorSettings!.ParameterObject);
        smaParam.Period = 50;
        vm.UseShortName = false;

        vm.AddSelectedLibraryIndicatorCommand.Execute(null);

        Assert.Single(vm.Indicators);
        var added = vm.Indicators[0];
        Assert.Equal("Simple Moving Average (50)", added.DisplayName);
        Assert.False(added.UseShortName);
    }

    [Fact]
    public void ResetLibraryIndicatorSettingsCommand_RestoresFactoryDefaults()
    {
        var vm = CreateViewModel();
        var smaItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
        vm.SelectedCatalogItem = smaItem;

        var smaParam = Assert.IsType<CoreSmaParameter>(vm.SelectedLibraryIndicatorSettings!.ParameterObject);
        smaParam.Period = 99;
        Assert.Equal("Simple Moving Average (99)", vm.LibraryIndicatorPreviewName);

        vm.ResetLibraryIndicatorSettingsCommand.Execute(null);

        var restoredParam = Assert.IsType<CoreSmaParameter>(vm.SelectedLibraryIndicatorSettings.ParameterObject);
        Assert.Equal(20, restoredParam.Period);
        Assert.Equal("Simple Moving Average (20)", vm.LibraryIndicatorPreviewName);
    }

    [Fact]
    public async Task SetAsDefaultCommand_PersistsUserDefaultAndIsLoadedAsBaseline()
    {
        var mockService = new Mock<IIndicatorUserDefaultService>();
        CoreIndicatorSettings? savedSettings = null;
        mockService
            .Setup(s => s.SaveUserDefaultAsync(It.IsAny<CoreIndicatorSettings>()))
            .Callback<CoreIndicatorSettings>(s => savedSettings = s)
            .Returns(Task.CompletedTask);

        var vm = CreateViewModel(mockService.Object);
        var smaItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
        vm.SelectedCatalogItem = smaItem;

        var smaParam = Assert.IsType<CoreSmaParameter>(vm.SelectedLibraryIndicatorSettings!.ParameterObject);
        smaParam.Period = 35;
        vm.UseShortName = true;

        await vm.SetAsDefaultCommand.ExecuteAsync(null);

        mockService.Verify(s => s.SaveUserDefaultAsync(It.IsAny<CoreIndicatorSettings>()), Times.Once);
        Assert.NotNull(savedSettings);
        Assert.Equal(IndicatorType.SMA, savedSettings.TypeEnum);
        Assert.Equal("SMA(35)", savedSettings.DisplayName);
        var savedParam = Assert.IsType<CoreSmaParameter>(savedSettings.ParameterObject);
        Assert.Equal(35, savedParam.Period);
    }

    [Fact]
    public async Task ResetCommand_InActiveMode_RestoresSystemDefault()
    {
        var vm = CreateViewModel();
        vm.Initialize(new[] { CreateSmaSettings("a", 99) });

        Assert.Equal("SMA(99)", vm.Indicators[0].ShortDisplayName);
        vm.SelectedIndicator = vm.Indicators[0];

        await vm.ResetCommand.ExecuteAsync(null);

        var activeParam = Assert.IsType<CoreSmaParameter>(vm.Indicators[0].ParameterObject);
        Assert.Equal(20, activeParam.Period);
        Assert.Equal("SMA(20)", vm.Indicators[0].ShortDisplayName);
    }

    [Fact]
    public async Task ResetCommand_InLibraryMode_ClearsUserDefaultAndRestoresSystemDefault()
    {
        var mockService = new Mock<IIndicatorUserDefaultService>();
        var userDefaults = new Dictionary<IndicatorType, CoreIndicatorSettings>
        {
            [IndicatorType.SMA] = new CoreIndicatorSettings
            {
                TypeEnum = IndicatorType.SMA,
                DisplayName = "SMA(42)",
                ParameterObject = new CoreSmaParameter { Period = 42 }
            }
        };
        mockService.Setup(s => s.LoadUserDefaults()).Returns(userDefaults);
        mockService.Setup(s => s.ResetToSystemDefaultAsync(IndicatorType.SMA)).Returns(Task.CompletedTask);

        var vm = CreateViewModel(mockService.Object);
        vm.IsLibraryMode = true;

        var smaItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
        vm.SelectedCatalogItem = smaItem;

        var loadedParam = Assert.IsType<CoreSmaParameter>(vm.SelectedLibraryIndicatorSettings!.ParameterObject);
        Assert.Equal(42, loadedParam.Period);

        await vm.ResetCommand.ExecuteAsync(null);

        mockService.Verify(s => s.ResetToSystemDefaultAsync(IndicatorType.SMA), Times.Once);
        var restoredParam = Assert.IsType<CoreSmaParameter>(vm.SelectedLibraryIndicatorSettings.ParameterObject);
        Assert.Equal(20, restoredParam.Period);
        Assert.Equal("Simple Moving Average (20)", vm.LibraryIndicatorPreviewName);
    }

    [Theory]
    [InlineData(true, "en")]
    [InlineData(true, "ja")]
    [InlineData(false, "en")]
    [InlineData(false, "ja")]
    public async Task UserDefaultCommands_LegacyConflict_KeepDefaultsAndEditsAndShowOnlyTheReason(bool save, string language)
    {
        var service = new Mock<IIndicatorUserDefaultService>();
        service.Setup(s => s.LoadUserDefaults()).Returns(new Dictionary<IndicatorType, CoreIndicatorSettings>
        {
            [IndicatorType.SMA] = CreateSmaSettings("saved", 42)
        });
        var conflict = Assert.Throws<InvalidOperationException>(() => DefaultCoreIndicatorSettings.AutoHeal(
            new CoreIndicatorSettings { TypeEnum = IndicatorType.Rectangle, ParameterObject = new CoreCupHandleParameter() }));
        service.Setup(s => s.SaveUserDefaultAsync(It.IsAny<CoreIndicatorSettings>())).ThrowsAsync(conflict);
        service.Setup(s => s.ResetToSystemDefaultAsync(IndicatorType.SMA)).ThrowsAsync(conflict);

        var locale = LocalizationManager.Instance;
        var previousLanguage = locale.CurrentLanguage;
        try
        {
            locale.Initialize(language);
            var vm = CreateViewModel(service.Object);
            vm.IsLibraryMode = true;
            var sma = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
            vm.SelectedCatalogItem = sma;
            var editor = vm.SelectedLibraryIndicatorSettings!;
            Assert.IsType<CoreSmaParameter>(editor.ParameterObject).Period = 99;
            var preview = vm.LibraryIndicatorPreviewName;

            await (save ? vm.SetAsDefaultCommand : vm.ResetCommand).ExecuteAsync(null);

            Assert.Same(editor, vm.SelectedLibraryIndicatorSettings);
            Assert.Equal(99, Assert.IsType<CoreSmaParameter>(editor.ParameterObject).Period);
            Assert.Equal(preview, vm.LibraryIndicatorPreviewName);
            vm.SelectedCatalogItem = null;
            vm.SelectedCatalogItem = sma;
            Assert.Equal(42, Assert.IsType<CoreSmaParameter>(vm.SelectedLibraryIndicatorSettings!.ParameterObject).Period);
            Assert.True(locale.TryGet("Msg_IndicatorDefaultLegacyConflict", out var reason));
            Assert.False(string.IsNullOrWhiteSpace(reason));
            var toast = Mock.Get(vm.ToastService);
            toast.Verify(t => t.ShowNotification(reason!), Times.Once);
            toast.VerifyNoOtherCalls();
        }
        finally
        {
            locale.Initialize(previousLanguage);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UserDefaultCommands_SuccessAfterSelectionChange_CommitOnlyOriginalDefault(bool save)
    {
        var service = new Mock<IIndicatorUserDefaultService>();
        service.Setup(s => s.LoadUserDefaults()).Returns(new Dictionary<IndicatorType, CoreIndicatorSettings>
        {
            [IndicatorType.SMA] = CreateSmaSettings("saved", 42)
        });
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Setup(s => s.SaveUserDefaultAsync(It.Is<CoreIndicatorSettings>(v => v.TypeEnum == IndicatorType.SMA)))
            .Returns(completion.Task);
        service.Setup(s => s.ResetToSystemDefaultAsync(IndicatorType.SMA)).Returns(completion.Task);
        var vm = CreateViewModel(service.Object);
        vm.IsLibraryMode = true;
        vm.SelectedCatalogItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
        Assert.IsType<CoreSmaParameter>(vm.SelectedLibraryIndicatorSettings!.ParameterObject).Period = 99;
        var originalName = vm.LibraryIndicatorPreviewName;

        var pending = (save ? vm.SetAsDefaultCommand : vm.ResetCommand).ExecuteAsync(null);
        var whilePending = vm.GetEffectiveDefaultSettings(IndicatorType.SMA);
        vm.SelectedCatalogItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.EMA);
        var current = vm.SelectedLibraryIndicatorSettings!;
        Assert.IsType<CoreEmaParameter>(current.ParameterObject).Period = 71;
        var currentName = vm.LibraryIndicatorPreviewName;
        completion.SetResult();
        await pending;

        Assert.Equal(42, Assert.IsType<CoreSmaParameter>(whilePending.ParameterObject).Period);
        Assert.Equal(save ? 99 : 20, Assert.IsType<CoreSmaParameter>(vm.GetEffectiveDefaultSettings(IndicatorType.SMA).ParameterObject).Period);
        Assert.Same(current, vm.SelectedLibraryIndicatorSettings);
        Assert.Equal(71, Assert.IsType<CoreEmaParameter>(current.ParameterObject).Period);
        Assert.Equal(currentName, vm.LibraryIndicatorPreviewName);
        var success = save ? $"{originalName} {LocalizationManager.Instance["Msg_SavedAsDefault"]}" :
            LocalizationManager.Instance["Msg_ResetToSystemDefault"];
        var toast = Mock.Get(vm.ToastService);
        toast.Verify(t => t.ShowNotification(success), Times.Once);
        toast.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UserDefaultCommands_UntaggedInvalidOperation_ShowsOnlyOperationFailure(bool save)
    {
        var service = new Mock<IIndicatorUserDefaultService>();
        var error = new InvalidOperationException("Unrelated persistence failure.");
        service.Setup(s => s.SaveUserDefaultAsync(It.IsAny<CoreIndicatorSettings>())).ThrowsAsync(error);
        service.Setup(s => s.ResetToSystemDefaultAsync(IndicatorType.SMA)).ThrowsAsync(error);
        var vm = CreateViewModel(service.Object);
        vm.IsLibraryMode = true;
        vm.SelectedCatalogItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);

        await (save ? vm.SetAsDefaultCommand : vm.ResetCommand).ExecuteAsync(null);
        var toast = Mock.Get(vm.ToastService);
        var reason = LocalizationManager.Instance["Msg_IndicatorDefaultOperationFailed"];
        toast.Verify(t => t.ShowNotification(reason), Times.Once);
        toast.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true, "en")]
    [InlineData(false, "en")]
    [InlineData(true, "ja")]
    [InlineData(false, "ja")]
    public async Task UserDefaultCommands_PersistenceFailureKeepsCachedDefaultAndShowsOnlyLocalizedFailure(bool save, string language)
    {
        var service = new Mock<IIndicatorUserDefaultService>();
        service.Setup(s => s.LoadUserDefaults()).Returns(new Dictionary<IndicatorType, CoreIndicatorSettings>
        {
            [IndicatorType.SMA] = CreateSmaSettings("saved", 42)
        });
        var error = new System.IO.IOException("Private file information must not be displayed.");
        service.Setup(s => s.SaveUserDefaultAsync(It.IsAny<CoreIndicatorSettings>())).ThrowsAsync(error);
        service.Setup(s => s.ResetToSystemDefaultAsync(IndicatorType.SMA)).ThrowsAsync(error);
        var locale = LocalizationManager.Instance;
        var previous = locale.CurrentLanguage;
        try
        {
            locale.Initialize(language);
            var vm = CreateViewModel(service.Object);
            vm.IsLibraryMode = true;
            vm.SelectedCatalogItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
            var editor = vm.SelectedLibraryIndicatorSettings!;
            Assert.IsType<CoreSmaParameter>(editor.ParameterObject).Period = 99;
            await (save ? vm.SetAsDefaultCommand : vm.ResetCommand).ExecuteAsync(null);
            Assert.Same(editor, vm.SelectedLibraryIndicatorSettings);
            Assert.Equal(99, Assert.IsType<CoreSmaParameter>(editor.ParameterObject).Period);
            Assert.Equal(42, Assert.IsType<CoreSmaParameter>(vm.GetEffectiveDefaultSettings(IndicatorType.SMA).ParameterObject).Period);
            Assert.True(locale.TryGet("Msg_IndicatorDefaultOperationFailed", out var failure));
            Assert.False(string.IsNullOrWhiteSpace(failure));
            var toast = Mock.Get(vm.ToastService);
            toast.Verify(t => t.ShowNotification(failure!), Times.Once);
            toast.VerifyNoOtherCalls();
        }
        finally { locale.Initialize(previous); }
    }



    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UserDefaultCommands_RealStoreNoCommitKeepsTheEditorAndDoesNotNotify(bool save)
    {
        using var root = StockAnalyzer.TestSupport.ReadOnlyDataRootFixture.Create(readOnly: false);
        using var scope = root.UseAsBaseDirectory();
        const string name = "user_indicator_defaults.json";
        var path = StockAnalyzer.Core.Common.PathDiscovery.ResolveIndicatorDefaultsPathWithoutCreating(name);
        Assert.Equal(System.IO.Path.Combine(root.DataRoot, StockAnalyzer.Core.Common.PathDiscovery.IndicatorDefaultsFolderName, name), path);
        using var service = new StockAnalyzer.Core.Services.IndicatorUserDefaultService();
        var vm = CreateViewModel(service);
        vm.IsLibraryMode = true;
        vm.SelectedCatalogItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.SMA);
        var editor = vm.SelectedLibraryIndicatorSettings!;
        var baseline = Assert.IsType<CoreSmaParameter>(vm.GetEffectiveDefaultSettings(IndicatorType.SMA).ParameterObject).Period;
        Assert.IsType<CoreSmaParameter>(editor.ParameterObject).Period = 99;
        if (save) editor.TypeEnum = null;
        await (save ? vm.SetAsDefaultCommand : vm.ResetCommand).ExecuteAsync(null);
        Assert.False(System.IO.File.Exists(path));
        Assert.Same(editor, vm.SelectedLibraryIndicatorSettings);
        Assert.Equal(99, Assert.IsType<CoreSmaParameter>(editor.ParameterObject).Period);
        Assert.Equal(baseline, Assert.IsType<CoreSmaParameter>(vm.GetEffectiveDefaultSettings(IndicatorType.SMA).ParameterObject).Period);
        Mock.Get(vm.ToastService).VerifyNoOtherCalls();
    }

    [Fact]
    public void ClearCategoryFilterCommand_AfterSelectTemplates_RestoresAllCategoriesAndResetsTemplateCategory()
    {
        var vm = CreateViewModel();
        vm.IsLibraryMode = true;

        // Select templates
        vm.SelectTemplatesCommand.Execute(null);
        Assert.True(vm.IsTemplatesSelected);
        Assert.True(vm.IsTemplatesCategory);
        Assert.False(vm.IsNotTemplatesCategory);

        // Click "All Categories"
        vm.ClearCategoryFilterCommand.Execute(null);
        Assert.False(vm.IsTemplatesSelected);
        Assert.False(vm.IsTemplatesCategory);
        Assert.True(vm.IsNotTemplatesCategory);
        Assert.Null(vm.SelectedCategory);
        Assert.Equal(vm.AllCatalogItems.Count, vm.FilteredCatalogItems.Count);
    }

    [Fact]
    public void SelectedLibraryIndicatorSettings_StochasticParameterChanges_UpdatesPreviewNameDynamically()
    {
        var vm = CreateViewModel();
        vm.IsLibraryMode = true;

        var stochItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.Stoch);
        vm.SelectedCatalogItem = stochItem;

        var stochParam = Assert.IsType<CoreStochasticParameter>(vm.SelectedLibraryIndicatorSettings!.ParameterObject);
        Assert.Equal("Stochastic Oscillator (14, 3, 3)", vm.LibraryIndicatorPreviewName);

        stochParam.KPeriod = 21;
        Assert.Equal("Stochastic Oscillator (21, 3, 3)", vm.LibraryIndicatorPreviewName);

        stochParam.DPeriod = 5;
        Assert.Equal("Stochastic Oscillator (21, 5, 3)", vm.LibraryIndicatorPreviewName);

        stochParam.Smooth = 4;
        Assert.Equal("Stochastic Oscillator (21, 5, 4)", vm.LibraryIndicatorPreviewName);

        vm.UseShortName = true;
        Assert.Equal("Stoch(21, 5, 4)", vm.LibraryIndicatorPreviewName);
    }

    [Fact]
    public void SelectedLibraryIndicatorSettings_IchimokuParameterChanges_UpdatesPreviewNameDynamically()
    {
        var vm = CreateViewModel();
        vm.IsLibraryMode = true;

        var ichimokuItem = vm.FilteredCatalogItems.First(i => i.Type == IndicatorType.Ichimoku);
        vm.SelectedCatalogItem = ichimokuItem;

        var ichimokuParam = Assert.IsType<CoreIchimokuParameter>(vm.SelectedLibraryIndicatorSettings!.ParameterObject);
        Assert.Equal("Ichimoku Kinko Hyo (9, 26)", vm.LibraryIndicatorPreviewName);

        ichimokuParam.TenkanSample = 7;
        Assert.Equal("Ichimoku Kinko Hyo (7, 26)", vm.LibraryIndicatorPreviewName);

        ichimokuParam.KijunSample = 22;
        Assert.Equal("Ichimoku Kinko Hyo (7, 22)", vm.LibraryIndicatorPreviewName);
    }

    [Fact]
    public void SelectPrice_Populates15PriceCatalogItems_InOrder()
    {
        var vm = CreateViewModel();
        vm.IsLibraryMode = true;

        vm.SelectPriceCommand.Execute(null);

        Assert.True(vm.IsPriceCategory);
        Assert.False(vm.IsTemplatesCategory);
        Assert.Null(vm.SelectedCategory);
        Assert.Equal(15, vm.FilteredCatalogItems.Count);

        for (int i = 0; i < PriceDataHelper.PriceTypeOptions.Count; i++)
        {
            var expectedType = PriceDataHelper.PriceTypeOptions[i];
            Assert.Equal(expectedType, vm.FilteredCatalogItems[i].PriceType);
            Assert.Equal(IndicatorType.Price, vm.FilteredCatalogItems[i].Type);
            Assert.Equal(PriceDataHelper.FormatPriceTypeLabel(expectedType), vm.FilteredCatalogItems[i].DisplayName);
        }
    }

    [Fact]
    public void AddSelectedLibraryIndicator_WhenPriceSelected_AddsPriceOverlayToIndicators()
    {
        var vm = CreateViewModel();
        vm.IsLibraryMode = true;

        vm.SelectPriceCommand.Execute(null);

        // Select Median (H+L)/2
        var medianItem = vm.FilteredCatalogItems.First(i => i.PriceType == PriceType.Median);
        vm.SelectedCatalogItem = medianItem;

        Assert.Equal("Median (H+L)/2", vm.LibraryIndicatorPreviewName);
        Assert.NotNull(vm.SelectedLibraryIndicatorSettings);
        Assert.Equal(PriceType.Median, vm.SelectedLibraryIndicatorSettings.PriceSource);
        Assert.Equal(IndicatorType.Price, vm.SelectedLibraryIndicatorSettings.TypeEnum);

        vm.AddSelectedLibraryIndicatorCommand.Execute(null);

        Assert.Single(vm.Indicators);
        var added = vm.Indicators[0];
        Assert.Equal(IndicatorType.Price, added.TypeEnum);
        Assert.Equal(PriceType.Median, added.PriceSource);
        Assert.Equal("Median (H+L)/2", added.DisplayName);
        Assert.True(added.IsEnabled);
    }

    [Fact]
    public void Initialize_WithPriceIndicatorGenericName_HealsDisplayNameToPriceSourceLabel()
    {
        var vm = CreateViewModel();
        var existing = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.Price,
            PriceSource = PriceType.HeikinAshiClose,
            DisplayName = "Price" // Generic legacy name
        };

        vm.Initialize(new[] { existing });

        Assert.Single(vm.Indicators);
        Assert.Equal("Heikin-Ashi Close", vm.Indicators[0].DisplayName);
    }

    [Fact]
    public void SelectedIndicator_VolumeProfile_ShowPriceTypeAndSourceIndicator_IsFalse()
    {
        var vm = CreateViewModel();
        var vp = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.VolumeProfile,
            DisplayName = "Volume Profile"
        };

        vm.Initialize(new[] { vp });
        vm.SelectedIndicator = vp;

        Assert.False(vm.ShowPriceTypeAndSourceIndicator);
        Assert.False(vm.IsPriceTypeEnabled);
        Assert.Null(vm.PriceTypeToolTip);
    }

    [Fact]
    public void SelectedIndicator_TimeAtPrice_ShowPriceTypeAndSourceIndicator_IsTrue()
    {
        var vm = CreateViewModel();
        var tap = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.TimeAtPrice,
            DisplayName = "Time at Price"
        };

        vm.Initialize(new[] { tap });
        vm.SelectedIndicator = tap;

        Assert.True(vm.ShowPriceTypeAndSourceIndicator);
        Assert.True(vm.IsPriceTypeEnabled);
        Assert.Null(vm.PriceTypeToolTip);
    }

    [Fact]
    public void SelectedIndicator_TimeAtPrice_WhenBaseIndicatorSelected_IsPriceTypeEnabled_IsFalse()
    {
        var vm = CreateViewModel();
        var rsi = new CoreIndicatorSettings
        {
            Id = "rsi-1",
            TypeEnum = IndicatorType.RSI,
            DisplayName = "RSI"
        };
        var tap = new CoreIndicatorSettings
        {
            Id = "tap-1",
            TypeEnum = IndicatorType.TimeAtPrice,
            DisplayName = "Time at Price",
            SourceIndicatorId = "rsi-1"
        };

        vm.Initialize(new[] { rsi, tap });
        vm.SelectedIndicator = tap;

        Assert.True(vm.ShowPriceTypeAndSourceIndicator);
        Assert.False(vm.IsPriceTypeEnabled);
        Assert.Equal(LocalizationManager.Instance["Tooltip_PriceTypeDisabled"], vm.PriceTypeToolTip);
    }

    [Fact]
    public void SelectedIndicator_Null_PropertiesAreFalseAndToolTipIsNull()
    {
        var vm = CreateViewModel();
        vm.SelectedIndicator = null;

        Assert.False(vm.ShowPriceTypeAndSourceIndicator);
        Assert.False(vm.IsPriceTypeEnabled);
        Assert.Null(vm.PriceTypeToolTip);
    }

    private static IndicatorTemplate CreateTemplate(params CoreIndicatorSettings[] indicators)
    {
        var template = new IndicatorTemplate { Name = "Template Preview Test" };
        template.SetIndicators(indicators);
        return template;
    }

    [Fact]
    public void SelectedTemplate_WhenIndicatorUsesShortName_ShowsPeriodExactlyOnce()
    {
        var vm = CreateViewModel();
        var template = CreateTemplate(new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.SMA,
            UseShortName = true,
            ParameterObject = new CoreSmaParameter { Period = 20 }
        });

        vm.SelectedTemplate = template;

        Assert.Single(vm.SelectedTemplateIndicatorNames);
        Assert.Equal("SMA(20)", vm.SelectedTemplateIndicatorNames[0]);
    }

    [Fact]
    public void SelectedTemplate_WhenIndicatorUsesLongName_ShowsPeriodExactlyOnce()
    {
        var vm = CreateViewModel();
        var template = CreateTemplate(new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.SMA,
            UseShortName = false,
            ParameterObject = new CoreSmaParameter { Period = 20 }
        });

        vm.SelectedTemplate = template;

        Assert.Single(vm.SelectedTemplateIndicatorNames);
        Assert.Equal("Simple Moving Average (20)", vm.SelectedTemplateIndicatorNames[0]);
    }

    [Fact]
    public void SelectedTemplate_WithMultiParameterIndicator_ShowsParameterGroupExactlyOnce()
    {
        var vm = CreateViewModel();
        var template = CreateTemplate(new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.MACD,
            UseShortName = true,
            ParameterObject = new CoreMacdParameter { ShortPeriod = 12, LongPeriod = 26, SignalPeriod = 9 }
        });

        vm.SelectedTemplate = template;

        var name = Assert.Single(vm.SelectedTemplateIndicatorNames);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(name, @"\(12, 26, 9\)"));
        Assert.DoesNotContain(") (", name);
    }

    [Fact]
    public void SelectedTemplate_WhenIndicatorHasNoParameterObject_ShowsNameUnchanged()
    {
        var vm = CreateViewModel();
        var indicator = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.SMA,
            UseShortName = true,
            DisplayName = "SMA"
        };
        vm.SelectedTemplate = CreateTemplate(indicator);

        var name = Assert.Single(vm.SelectedTemplateIndicatorNames);
        Assert.False(string.IsNullOrEmpty(name));
        Assert.Equal(indicator.GetFormattedDisplayName(), name);
    }

    [Fact]
    public void SelectedTemplate_WhenTemplateHasZeroIndicators_ProducesEmptyList()
    {
        var vm = CreateViewModel();

        vm.SelectedTemplate = CreateTemplate();

        Assert.Empty(vm.SelectedTemplateIndicatorNames);
    }

    [Fact]
    public void SelectedTemplate_ThenChangedToNull_ClearsNames()
    {
        var vm = CreateViewModel();
        vm.SelectedTemplate = CreateTemplate(new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.SMA,
            UseShortName = true,
            ParameterObject = new CoreSmaParameter { Period = 20 }
        });
        Assert.Single(vm.SelectedTemplateIndicatorNames);

        vm.SelectedTemplate = null;

        Assert.Empty(vm.SelectedTemplateIndicatorNames);
    }

    [Fact]
    public void Initialize_SeparatesBaseAndSubWindowIndicators_AndSetsHasSubWindowIndicators()
    {
        var vm = CreateViewModel();
        var sma = new CoreIndicatorSettings { Id = "sma", TypeEnum = IndicatorType.SMA, IsOverlay = true, IsEnabled = true };
        var ema = new CoreIndicatorSettings { Id = "ema", TypeEnum = IndicatorType.EMA, IsOverlay = true, IsEnabled = true };
        var rsi = new CoreIndicatorSettings { Id = "rsi", TypeEnum = IndicatorType.RSI, IsOverlay = false, IsEnabled = true };
        var macd = new CoreIndicatorSettings { Id = "macd", TypeEnum = IndicatorType.MACD, IsOverlay = false, IsEnabled = true };

        vm.Initialize(new[] { sma, rsi, ema, macd });

        Assert.Equal(2, vm.BaseIndicators.Count);
        Assert.Equal("sma", vm.BaseIndicators[0].Id);
        Assert.Equal("ema", vm.BaseIndicators[1].Id);

        Assert.Equal(2, vm.SubWindowIndicators.Count);
        Assert.Equal("rsi", vm.SubWindowIndicators[0].Id);
        Assert.Equal("macd", vm.SubWindowIndicators[1].Id);

        Assert.True(vm.HasSubWindowIndicators);
        Assert.Equal(4, vm.Indicators.Count);
    }

    [Fact]
    public void Initialize_WithOnlyBaseIndicators_HasSubWindowIndicatorsIsFalse()
    {
        var vm = CreateViewModel();
        var sma = new CoreIndicatorSettings { Id = "sma", TypeEnum = IndicatorType.SMA, IsOverlay = true, IsEnabled = true };

        vm.Initialize(new[] { sma });

        Assert.Single(vm.BaseIndicators);
        Assert.Empty(vm.SubWindowIndicators);
        Assert.False(vm.HasSubWindowIndicators);
    }

    [Fact]
    public void MoveIndicator_ReordersWithinPartition_AndSyncsMasterIndicators()
    {
        var vm = CreateViewModel();
        var sma1 = new CoreIndicatorSettings { Id = "sma1", TypeEnum = IndicatorType.SMA, IsOverlay = true, IsEnabled = true };
        var sma2 = new CoreIndicatorSettings { Id = "sma2", TypeEnum = IndicatorType.SMA, IsOverlay = true, IsEnabled = true };
        var sma3 = new CoreIndicatorSettings { Id = "sma3", TypeEnum = IndicatorType.SMA, IsOverlay = true, IsEnabled = true };
        var rsi = new CoreIndicatorSettings { Id = "rsi", TypeEnum = IndicatorType.RSI, IsOverlay = false, IsEnabled = true };

        vm.Initialize(new[] { sma1, sma2, sma3, rsi });

        // Move sma1 after sma3 in BaseIndicators
        var targetSma1 = vm.BaseIndicators[0];
        var targetSma3 = vm.BaseIndicators[2];
        var result = vm.MoveIndicator(targetSma1, targetSma3, ConditionDropPlacement.After);

        Assert.Equal(ConditionMoveResult.Moved, result);
        Assert.Equal("sma2", vm.BaseIndicators[0].Id);
        Assert.Equal("sma3", vm.BaseIndicators[1].Id);
        Assert.Equal("sma1", vm.BaseIndicators[2].Id);

        // Verify master Indicators order: [...BaseIndicators, ...SubWindowIndicators]
        Assert.Equal(new[] { "sma2", "sma3", "sma1", "rsi" }, new[] { vm.Indicators[0].Id, vm.Indicators[1].Id, vm.Indicators[2].Id, vm.Indicators[3].Id });
    }

    [Fact]
    public void MoveIndicator_AcrossPartitions_IsRejected()
    {
        var vm = CreateViewModel();
        var sma = new CoreIndicatorSettings { Id = "sma", TypeEnum = IndicatorType.SMA, IsOverlay = true, IsEnabled = true };
        var rsi = new CoreIndicatorSettings { Id = "rsi", TypeEnum = IndicatorType.RSI, IsOverlay = false, IsEnabled = true };

        vm.Initialize(new[] { sma, rsi });

        var result = vm.MoveIndicator(vm.BaseIndicators[0], vm.SubWindowIndicators[0], ConditionDropPlacement.After);
        Assert.Equal(ConditionMoveResult.Rejected, result);
    }

    [Theory]
    [InlineData(10.0, 40.0, ConditionDropPlacement.Before)]
    [InlineData(30.0, 40.0, ConditionDropPlacement.After)]
    [InlineData(20.0, 40.0, ConditionDropPlacement.After)]
    [InlineData(5.0, 0.0, ConditionDropPlacement.After)]
    [InlineData(double.NaN, 40.0, ConditionDropPlacement.After)]
    public void IndicatorListDragGesture_GetRowPlacement_CalculatesCorrectly(double y, double height, ConditionDropPlacement expected)
    {
        var actual = IndicatorListDragGesture.GetRowPlacement(y, height);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BuildCatalog_HidesLegacySkewnessKurtosis_WhileKeepingSplitIndicatorsAndLegacyWorkspaceEditSupport()
    {
        var vm = CreateViewModel();

        Assert.DoesNotContain(vm.AllCatalogItems, i => i.Type == IndicatorType.SkewnessKurtosis);
        Assert.Contains(vm.AllCatalogItems, i => i.Type == IndicatorType.Skewness && i.Category == CoreIndicatorCategory.Oscillator);
        Assert.Contains(vm.AllCatalogItems, i => i.Type == IndicatorType.Kurtosis && i.Category == CoreIndicatorCategory.Oscillator);

        var legacy = DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == IndicatorType.SkewnessKurtosis).Clone();
        legacy.Id = "legacy-skew-kurt";
        legacy.IsEnabled = true;

        vm.Initialize(new[] { legacy });

        Assert.Single(vm.SubWindowIndicators);
        Assert.Equal(IndicatorType.SkewnessKurtosis, vm.SubWindowIndicators[0].TypeEnum);
        Assert.IsType<CoreSkewnessKurtosisParameter>(vm.SubWindowIndicators[0].ParameterObject);
    }

    [Fact]
    public void BuildCatalog_HidesLegacyBoundaryBreakout_WhileShowingAllSevenSplitIndicatorsAndSupportingLegacyWorkspaces()
    {
        var vm = CreateViewModel();

        Assert.DoesNotContain(vm.AllCatalogItems, i => i.Type == IndicatorType.BoundaryBreakout);
        foreach (IndicatorType splitType in StockAnalyzer.Core.Models.Indicators.Ohlcv.CoreBoundaryPatternIndicatorBase.OrderedTypes)
        {
            Assert.Contains(vm.AllCatalogItems, i => i.Type == splitType && i.Category == CoreIndicatorCategory.PatternRecognition);
        }

        var legacy = DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == IndicatorType.BoundaryBreakout).Clone();
        legacy.Id = "legacy-boundary-breakout";
        legacy.IsEnabled = true;

        vm.Initialize(new[] { legacy });

        Assert.Single(vm.SubWindowIndicators);
        Assert.Equal(IndicatorType.BoundaryBreakout, vm.SubWindowIndicators[0].TypeEnum);
        Assert.IsType<CoreBoundaryBreakoutParameter>(vm.SubWindowIndicators[0].ParameterObject);
    }

    [Fact]
    public void BuildCatalog_ExcludesDeregisteredOhlcvIndicators_WithoutDeletingSourceTypes()
    {
        var vm = CreateViewModel();

        IndicatorType[] deregistered =
        [
            IndicatorType.IchimokuProjections,
            IndicatorType.FibonacciMap,
            IndicatorType.FailedSwingZone,
            IndicatorType.GannMap,
            IndicatorType.LiquidityMap,
        ];

        foreach (IndicatorType type in deregistered)
        {
            Assert.False(IndicatorFactory.IsRegisteredStatic(type));
            Assert.DoesNotContain(DefaultCoreIndicatorSettings.GetDefault(), s => s.TypeEnum == type);
            Assert.DoesNotContain(vm.AllCatalogItems, i => i.Type == type);
        }
    }
}
