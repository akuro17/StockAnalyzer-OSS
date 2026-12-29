using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Moq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("MessengerSharedState")]
public class DynamicPeriodDriverIntegrationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task RegisteredSeries_ReadSelectReopen_PreservesTheStoredRecord()
    {
        await IndicatorRegistrationCatalogTests.WithRegisteredAdxFixture(async path =>
        {
            using var storage = new StockAnalyzer.Core.Services.DynamicPeriodDriverService(path);
            using var vm = new DynamicPeriodDriverRegistrationViewModel(storage, IndicatorFactory.Default,
                dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService());
            await vm.InitializationTask;
            vm.IsSelectedMode = true;
            IndicatorRegistrationCatalogTests.CheckRegisteredAdx(vm.RegisteredIndicators, true,
                row => { vm.SelectedRegisteredIndicator = row; return (vm.PreviewName, vm.SelectedOutput, vm.EditingSettings!); });
            Assert.Equal(IndicatorRegistrationCatalogTests.StoredNames, storage.GetDynamicPeriodDrivers().Select(row => row.DisplayName).ToArray());
        });
    }

    [Fact]
    public void PopulateReferenceOptions_OrdersDefaultThenActiveThenRegisteredDrivers()
    {
        // Arrange
        var activeChartIndicators = new List<CoreIndicatorSettings>
        {
            new CoreIndicatorSettings
            {
                Id = "Chart_SMA",
                DisplayName = "SMA (20)",
                TypeEnum = IndicatorType.SMA,
                IsEnabled = true,
                IsOverlay = true
            }
        };

        var registeredDrivers = new List<CoreIndicatorSettings>
        {
            new CoreIndicatorSettings
            {
                Id = "Driver_HT",
                DisplayName = "Dominant Cycle",
                TypeEnum = IndicatorType.HilbertTransform,
                IsOverlay = false
            }
        };

        var sources = new ObservableCollection<IndicatorReferenceOption>();
        var drivers = new ObservableCollection<IndicatorReferenceOption>();

        // Act
        IndicatorReferenceHelper.PopulateReferenceOptions(
            sources,
            drivers,
            allIndicators: activeChartIndicators,
            currentIndicatorId: "Target_EMA",
            selectedSourceId: null,
            selectedDriverId: null,
            registeredSourceIndicators: null,
            registeredDrivers: registeredDrivers);

        // Assert: Dynamic period drivers collection structure
        Assert.Equal(3, drivers.Count);
        // [0] None/Static
        Assert.Null(drivers[0].Id);
        // [1] Upper tier: Active chart indicator
        Assert.Equal("Chart_SMA", drivers[1].Id);
        Assert.StartsWith("SMA (20)", drivers[1].DisplayName);
        // [2] Lower tier: Registered dynamic period driver
        Assert.Equal("Driver_HT", drivers[2].Id);
        Assert.StartsWith("Dominant Cycle", drivers[2].DisplayName);
    }

    [Fact]
    public void PopulateReferenceOptions_WithNullRegisteredDrivers_MaintainsBackwardsCompatibility()
    {
        // Arrange
        var registeredSources = new List<CoreIndicatorSettings>
        {
            new CoreIndicatorSettings
            {
                Id = "Source_RSI",
                DisplayName = "RSI (14)",
                TypeEnum = IndicatorType.RSI
            }
        };

        var sources = new ObservableCollection<IndicatorReferenceOption>();
        var drivers = new ObservableCollection<IndicatorReferenceOption>();

        // Act: Call without registeredDrivers argument
        IndicatorReferenceHelper.PopulateReferenceOptions(
            sources,
            drivers,
            allIndicators: null,
            currentIndicatorId: "Target_EMA",
            selectedSourceId: null,
            selectedDriverId: null,
            registeredSourceIndicators: registeredSources);

        // Assert: Backwards compatibility populates registeredSources into drivers
        Assert.Equal(2, drivers.Count);
        Assert.Equal("Source_RSI", drivers[1].Id);
    }

    [Fact]
    public void AnalysisPipelineService_WithRegisteredDriver_ModulatesIndicatorOutput()
    {
        // Arrange
        var candles = new List<CoreCandleData>();
        var now = DateTime.UtcNow;
        for (int i = 0; i < 60; i++)
        {
            decimal price = 100m + (decimal)Math.Sin(i * 0.2) * 20m;
            candles.Add(new CoreCandleData(
                now.AddDays(i),
                price,
                price + 2m,
                price - 2m,
                price,
                1000L));
        }

        var driverSetting = new CoreIndicatorSettings
        {
            Id = "Registered_Driver_HT",
            DisplayName = "HT Dominant Cycle",
            TypeEnum = IndicatorType.HilbertTransform,
            ParameterObject = new CoreHilbertTransformParameter()
        };

        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriver("Registered_Driver_HT"))
            .Returns(driverSetting);

        var pipeline = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default,
            sourceIndicatorService: null,
            logger: null,
            dynamicPeriodDriverService: mockDriverService.Object);

        // Indicator without dynamic driver (Static 20)
        var staticEma = new CoreIndicatorSettings
        {
            Id = "EMA_Static",
            DisplayName = "Static EMA",
            TypeEnum = IndicatorType.EMA,
            ParameterObject = new CoreEmaParameter { Period = 20 }
        };

        // Indicator with registered dynamic driver
        var dynamicEma = new CoreIndicatorSettings
        {
            Id = "EMA_Dynamic",
            DisplayName = "Dynamic EMA",
            TypeEnum = IndicatorType.EMA,
            ParameterObject = new CoreEmaParameter { Period = 20 },
            DynamicPeriodIndicatorId = "Registered_Driver_HT"
        };

        // Act
        var results = pipeline.CalculateIndicators(candles, new[] { staticEma, dynamicEma });

        // Assert
        Assert.True(results["EMA_Static"].IsSuccessful);
        Assert.True(results["EMA_Dynamic"].IsSuccessful);

        var staticValues = results["EMA_Static"].MainValues;
        var dynamicValues = results["EMA_Dynamic"].MainValues;

        // Verify that dynamic driver actually modulated the values (not identical to static)
        bool valuesDiffer = false;
        for (int i = 20; i < candles.Count; i++)
        {
            if (staticValues[i].HasValue && dynamicValues[i].HasValue &&
                Math.Abs(staticValues[i]!.Value - dynamicValues[i]!.Value) > 0.001m)
            {
                valuesDiffer = true;
                break;
            }
        }
        Assert.True(valuesDiffer, "Dynamic period driver must modulate calculation output values differently from static period.");
    }

    [Fact]
    public void AnalysisPipelineService_IchimokuChikouSpanDriver_AppliesCausalityGuardFallback()
    {
        // Arrange
        var candles = new List<CoreCandleData>();
        var now = DateTime.UtcNow;
        for (int i = 0; i < 50; i++)
        {
            candles.Add(new CoreCandleData(
                now.AddDays(i),
                100m + i,
                105m + i,
                95m + i,
                100m + i,
                1000L));
        }

        var ichimokuSetting = new CoreIndicatorSettings
        {
            Id = "Driver_Ichimoku",
            DisplayName = "Ichimoku",
            TypeEnum = IndicatorType.Ichimoku,
            OutputSeriesName = "Chikou", // Non-causal future series
            ParameterObject = new CoreIchimokuParameter()
        };

        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriver("Driver_Ichimoku"))
            .Returns(ichimokuSetting);

        var pipeline = new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: IndicatorFactory.Default,
            sourceIndicatorService: null,
            logger: null,
            dynamicPeriodDriverService: mockDriverService.Object);

        var drivenEma = new CoreIndicatorSettings
        {
            Id = "EMA_DrivenByChikou",
            DisplayName = "Driven EMA",
            TypeEnum = IndicatorType.EMA,
            ParameterObject = new CoreEmaParameter { Period = 10 },
            DynamicPeriodIndicatorId = "Driver_Ichimoku"
        };

        // Act
        var results = pipeline.CalculateIndicators(candles, new[] { drivenEma });

        // Assert: Calculations should succeed without null crash on recent 25 bars
        Assert.True(results["EMA_DrivenByChikou"].IsSuccessful);
        var drivenValues = results["EMA_DrivenByChikou"].MainValues;
        // Last bar should be valid (not null caused by lookahead failure)
        Assert.NotNull(drivenValues[^1]);
    }

    [Fact]
    public async Task DynamicPeriodDriverRegistrationViewModel_DisplayNameFormatting_IncludesPeriodInLongName()
    {
        // Arrange
        var savedDrivers = new List<CoreIndicatorSettings>();
        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriversAsync())
            .ReturnsAsync(savedDrivers);
        mockDriverService.Setup(s => s.SaveDynamicPeriodDriverAsync(It.IsAny<CoreIndicatorSettings>()))
            .Callback<CoreIndicatorSettings>(s => savedDrivers.Add(s.Snapshot()))
            .Returns(Task.CompletedTask);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DynamicPeriodDriverRegistrationViewModel(
            mockDriverService.Object,
            IndicatorFactory.Default,
            toastService: null,
            templateService: null,
            dispatcherService: dispatcher);
        await vm.InitializationTask;

        // Switch to Catalog mode and select SMA
        vm.ClearCategoryFilterCommand.Execute(null);
        var smaItem = vm.FilteredCatalogItems.FirstOrDefault(i => i.Type == IndicatorType.SMA);
        Assert.NotNull(smaItem);
        vm.SelectedCatalogItem = smaItem;

        Assert.NotNull(vm.EditingSettings);
        Assert.Equal(IndicatorType.SMA, vm.EditingSettings.TypeEnum);

        var smaParam = vm.EditingSettings.ParameterObject as CoreSmaParameter;
        Assert.NotNull(smaParam);
        smaParam.Period = 25;

        // Act 1: UseShortName is false (Long name)
        vm.UseShortName = false;

        // Assert 1: PreviewName and EditingSettings.DisplayName have period
        Assert.Equal("Simple Moving Average (25)", vm.PreviewName);
        Assert.Equal("Simple Moving Average (25)", vm.EditingSettings.DisplayName);

        // Register it
        await vm.RegisterIndicatorCommand.ExecuteAsync(null);

        // Assert registered item in service and list has period in DisplayName
        Assert.Single(savedDrivers);
        Assert.Equal("Simple Moving Average (25)", savedDrivers[0].DisplayName);
        Assert.Single(vm.RegisteredIndicators);
        Assert.Equal("Simple Moving Average (25)", vm.RegisteredIndicators[0].DisplayName);

        // Act 2: UseShortName is true (Short name)
        vm.UseShortName = true;
        Assert.Equal("SMA(25)", vm.PreviewName);
        Assert.Equal("SMA(25)", vm.EditingSettings.DisplayName);
    }

    [Fact]
    public async Task DynamicPeriodDriverRegistrationViewModel_CatalogSelect_IndicatorWithoutStaticDefault_StillSeedsParameterObject()
    {
        // Arrange: CMO has no DefaultCoreIndicatorSettings entry (see IndicatorDefaultParameterFallbackTests),
        // so OnSelectedCatalogItemChanged must fall back to GetDefaultSettings() the same way
        // SourceIndicatorRegistrationViewModel does, instead of leaving ParameterObject null.
        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriversAsync())
            .ReturnsAsync(new List<CoreIndicatorSettings>());

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DynamicPeriodDriverRegistrationViewModel(
            mockDriverService.Object,
            IndicatorFactory.Default,
            toastService: null,
            templateService: null,
            dispatcherService: dispatcher);
        await vm.InitializationTask;

        // Act: select CMO from the catalog
        vm.ClearCategoryFilterCommand.Execute(null);
        var cmoItem = vm.FilteredCatalogItems.FirstOrDefault(i => i.Type == IndicatorType.CMO);
        Assert.NotNull(cmoItem);
        vm.SelectedCatalogItem = cmoItem;

        // Assert: ParameterObject is seeded (Period editable), matching Source Indicator/Screener behavior
        Assert.NotNull(vm.EditingSettings);
        var cmoParam = Assert.IsType<CoreSmaParameter>(vm.EditingSettings!.ParameterObject);
        Assert.Equal(14, cmoParam.Period);
    }

    [Fact]
    public async Task DynamicPeriodDriverRegistrationViewModel_RegisterThenReselectIndicatorWithoutStaticDefault_KeepsParameterObject()
    {
        // Arrange: end-to-end round trip for an indicator type without a DefaultCoreIndicatorSettings
        // entry (CMO) - register it as a driver, then reload the window (as a fresh VM, like reopening
        // the dialog) and re-select it from the persisted RegisteredIndicators list. Verifies the
        // catalog-select fix (OnSelectedCatalogItemChanged) actually produces a ParameterObject that
        // survives persistence/round-trip, not just the in-memory EditingSettings at selection time.
        var savedDrivers = new List<CoreIndicatorSettings>();
        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriversAsync())
            .ReturnsAsync(() => savedDrivers.Select(s => s.Snapshot()).ToList());
        mockDriverService.Setup(s => s.SaveDynamicPeriodDriverAsync(It.IsAny<CoreIndicatorSettings>()))
            .Callback<CoreIndicatorSettings>(s => savedDrivers.Add(s.Snapshot()))
            .Returns(Task.CompletedTask);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DynamicPeriodDriverRegistrationViewModel(
            mockDriverService.Object,
            IndicatorFactory.Default,
            toastService: null,
            templateService: null,
            dispatcherService: dispatcher);
        await vm.InitializationTask;

        vm.ClearCategoryFilterCommand.Execute(null);
        var cmoItem = vm.FilteredCatalogItems.FirstOrDefault(i => i.Type == IndicatorType.CMO);
        Assert.NotNull(cmoItem);
        vm.SelectedCatalogItem = cmoItem;
        await vm.RegisterIndicatorCommand.ExecuteAsync(null);
        Assert.Single(savedDrivers);
        Assert.NotNull(savedDrivers[0].ParameterObject);

        // Act: simulate reopening the dialog (fresh VM reloads from the persisted service) and
        // re-selecting the already-registered CMO driver.
        var vm2 = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DynamicPeriodDriverRegistrationViewModel(
            mockDriverService.Object,
            IndicatorFactory.Default,
            toastService: null,
            templateService: null,
            dispatcherService: dispatcher);
        await vm2.InitializationTask;

        var registeredCmo = vm2.RegisteredIndicators.FirstOrDefault(i => i.TypeEnum == IndicatorType.CMO);
        Assert.NotNull(registeredCmo);
        vm2.SelectedRegisteredIndicator = registeredCmo;

        // Assert: Period is still editable after the full register -> persist -> reload -> reselect cycle.
        Assert.NotNull(vm2.EditingSettings);
        var cmoParam = Assert.IsType<CoreSmaParameter>(vm2.EditingSettings!.ParameterObject);
        Assert.Equal(14, cmoParam.Period);
    }

    [Fact]
    public async Task DynamicPeriodDriverRegistrationViewModel_ChangingPriceTypeOnSelectedIndicator_PersistsToRegisteredIndicator()
    {
        // Arrange: register a non-Price indicator (SMA), then select it from "Selected" mode and
        // change its Price Type (EditingSettings.PriceSource) via the newly-added Price Type selector.
        // This window has no visible "Add Indicator" button in Selected mode (Catalog-mode only), so
        // unlike Catalog mode, a change made here must persist through the same PropertyChanged-driven
        // auto-save path already used for Parameters/Output/UseShortName - not silently stay unsaved.
        var saveCalls = new List<(string Id, PriceType PriceSource)>();
        var saveCompleted = new TaskCompletionSource();
        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriversAsync())
            .ReturnsAsync(new List<CoreIndicatorSettings>());
        mockDriverService.Setup(s => s.SaveDynamicPeriodDriverAsync(It.IsAny<CoreIndicatorSettings>()))
            .Callback<CoreIndicatorSettings>(s =>
            {
                saveCalls.Add((s.Id, s.PriceSource));
                if (saveCalls.Count > 1) saveCompleted.TrySetResult();
            })
            .Returns(Task.CompletedTask);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DynamicPeriodDriverRegistrationViewModel(
            mockDriverService.Object,
            IndicatorFactory.Default,
            toastService: null,
            templateService: null,
            dispatcherService: dispatcher);
        await vm.InitializationTask;

        vm.ClearCategoryFilterCommand.Execute(null);
        var smaItem = vm.FilteredCatalogItems.FirstOrDefault(i => i.Type == IndicatorType.SMA);
        Assert.NotNull(smaItem);
        vm.SelectedCatalogItem = smaItem;
        await vm.RegisterIndicatorCommand.ExecuteAsync(null);
        Assert.Single(saveCalls);
        Assert.Equal(PriceType.Close, saveCalls[0].PriceSource); // default before change

        // Registering leaves the window in Catalog mode (deliberately, per the reentrancy fix
        // documented in this feature's step log Lesson Learned) - navigate to "Selected" like a
        // real user would to edit it.
        vm.SelectSelectedCommand.Execute(null);

        // Act: with the registered SMA now selected (Selected mode), change Price Type. The actual
        // persistence call (FireAndForgetSave) runs on a background Task.
        Assert.True(vm.IsSelectedMode);
        Assert.NotNull(vm.EditingSettings);
        vm.EditingSettings!.PriceSource = PriceType.High;

        // Assert: the change persisted onto the registered/saved indicator, not just EditingSettings.
        Assert.Equal(PriceType.High, vm.SelectedRegisteredIndicator?.PriceSource);
        await saveCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(100); // settle window: prove no further (redundant/re-entrant) saves follow

        // Exactly one additional save (register + this one change = 2 total), not a multiplied burst.
        // CoreIndicatorSettings.Snapshot()/Clone() are MemberwiseClone()-based and shallow-copy the
        // PropertyChanged delegate field, so a naive resubscribe can silently double-subscribe and/or
        // re-enter via SelectedRegisteredIndicator's own inherited subscription - both are guarded
        // against in OnEditingSettingsPropertyChanged/LoadEditingSettings.
        Assert.Equal(2, saveCalls.Count);
        Assert.Equal(PriceType.High, saveCalls[1].PriceSource);
    }

    [Fact]
    public async Task DynamicPeriodDriverRegistrationViewModel_ChangingParameterOnSelectedIndicator_SavesExactlyOnce()
    {
        // Regression test for the MemberwiseClone()-inherited-subscription hazard: OnParameterChanged
        // assigns SelectedRegisteredIndicator.ParameterObject = EditingSettings.ParameterObject.Clone(),
        // and Clone() is MemberwiseClone()-based, so the clone can silently inherit this very handler's
        // subscription and re-enter it when later mutated. Without the _isSyncingParameterChange guard,
        // a single Period edit could multiply into several redundant saves.
        var saveCalls = new List<int>();
        var saveCompleted = new TaskCompletionSource();
        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriversAsync())
            .ReturnsAsync(new List<CoreIndicatorSettings>());
        mockDriverService.Setup(s => s.SaveDynamicPeriodDriverAsync(It.IsAny<CoreIndicatorSettings>()))
            .Callback<CoreIndicatorSettings>(s =>
            {
                saveCalls.Add((s.ParameterObject as CoreSmaParameter)?.Period ?? -1);
                if (saveCalls.Count > 1) saveCompleted.TrySetResult();
            })
            .Returns(Task.CompletedTask);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DynamicPeriodDriverRegistrationViewModel(
            mockDriverService.Object,
            IndicatorFactory.Default,
            toastService: null,
            templateService: null,
            dispatcherService: dispatcher);
        await vm.InitializationTask;

        vm.ClearCategoryFilterCommand.Execute(null);
        var smaItem = vm.FilteredCatalogItems.FirstOrDefault(i => i.Type == IndicatorType.SMA);
        Assert.NotNull(smaItem);
        vm.SelectedCatalogItem = smaItem;
        await vm.RegisterIndicatorCommand.ExecuteAsync(null);
        Assert.Single(saveCalls);

        vm.SelectSelectedCommand.Execute(null);

        // Act: edit the Period parameter of the now-selected registered indicator.
        var param = Assert.IsType<CoreSmaParameter>(vm.EditingSettings?.ParameterObject);
        param.Period = 42;

        // Assert: exactly one additional save (register + this one edit = 2 total).
        await saveCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(100);
        Assert.Equal(2, saveCalls.Count);
        Assert.Equal(42, saveCalls[1]);
    }

    [Fact]
    public async Task DynamicPeriodDriverRegistrationViewModel_RegisterIndicator_PreventsReentrancyAndPreservesCatalogMode()
    {
        // Arrange
        var savedDrivers = new List<CoreIndicatorSettings>();
        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriversAsync())
            .ReturnsAsync(savedDrivers);
        mockDriverService.Setup(s => s.SaveDynamicPeriodDriverAsync(It.IsAny<CoreIndicatorSettings>()))
            .Callback<CoreIndicatorSettings>(s => savedDrivers.Add(s.Snapshot()))
            .Returns(Task.CompletedTask);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DynamicPeriodDriverRegistrationViewModel(
            mockDriverService.Object,
            IndicatorFactory.Default,
            toastService: null,
            templateService: null,
            dispatcherService: dispatcher);
        await vm.InitializationTask;

        // Switch to Catalog mode
        vm.ClearCategoryFilterCommand.Execute(null);
        Assert.True(vm.IsCatalogMode);
        Assert.False(vm.IsSelectedMode);

        var catalogItem = vm.FilteredCatalogItems.FirstOrDefault(i => i.Type == IndicatorType.RSI);
        Assert.NotNull(catalogItem);
        vm.SelectedCatalogItem = catalogItem;

        // Act: Register indicator
        await vm.RegisterIndicatorCommand.ExecuteAsync(null);

        // Assert: Registration succeeds, user remains in Catalog mode (no UI flip re-entrancy)
        Assert.True(vm.IsCatalogMode);
        Assert.False(vm.IsSelectedMode);
        Assert.Single(savedDrivers);
        Assert.Single(vm.RegisteredIndicators);
    }

    [Fact]
    public async Task DynamicPeriodDriverRegistrationViewModel_TemplateCrud_SavesLoadsAndDeletesTemplates()
    {
        // Arrange
        var templates = new List<DynamicPeriodDriverTemplate>();
        var mockTemplateService = new Mock<ITemplateService>();
        mockTemplateService.Setup(t => t.GetAllAsync<DynamicPeriodDriverTemplate>(TemplateType.DynamicPeriodDriver))
            .ReturnsAsync(templates);
        mockTemplateService.Setup(t => t.ValidateAsync(It.IsAny<DynamicPeriodDriverTemplate>()))
            .ReturnsAsync(StockAnalyzer.Core.Models.Templates.TemplateValidationResult.Success());
        mockTemplateService.Setup(t => t.SaveAsync(It.IsAny<DynamicPeriodDriverTemplate>()))
            .Returns<DynamicPeriodDriverTemplate>(t =>
            {
                templates.Add(t);
                return Task.CompletedTask;
            });
        mockTemplateService.Setup(t => t.DeleteAsync(TemplateType.DynamicPeriodDriver, It.IsAny<Guid>()))
            .Returns<TemplateType, Guid>((_, id) =>
            {
                int count = templates.RemoveAll(x => x.Id == id);
                return Task.FromResult(count > 0);
            });

        var registered = new List<CoreIndicatorSettings>
        {
            new CoreIndicatorSettings
            {
                Id = "Driver_1",
                TypeEnum = IndicatorType.SMA,
                DisplayName = "Simple Moving Average (25)",
                ParameterObject = new CoreSmaParameter { Period = 25 }
            }
        };

        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriversAsync())
            .ReturnsAsync(registered);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DynamicPeriodDriverRegistrationViewModel(
            mockDriverService.Object,
            IndicatorFactory.Default,
            toastService: null,
            templateService: mockTemplateService.Object,
            dispatcherService: dispatcher);
        await vm.InitializationTask;

        // Act 1: Switch to Templates mode
        vm.SelectTemplatesCommand.Execute(null);
        Assert.True(vm.IsTemplatesSelected);
        Assert.False(vm.IsNotTemplatesSelected);
        Assert.False(vm.IsCatalogMode);
        Assert.False(vm.IsSelectedMode);

        // Act 2: Save template
        vm.NewTemplateName = "Trend Drivers Template";
        await vm.SaveTemplateCommand.ExecuteAsync(null);

        // Assert 2: Saved via ITemplateService with TemplateType.DynamicPeriodDriver
        Assert.Single(templates);
        Assert.Equal("Trend Drivers Template", templates[0].Name);
        Assert.Single(templates[0].Indicators);

        // Act 3: Preview template indicators
        vm.SelectedTemplate = vm.Templates.First();
        Assert.Single(vm.SelectedTemplateIndicatorNames);
        Assert.Equal("Simple Moving Average (25)", vm.SelectedTemplateIndicatorNames[0]);

        // Act 4: Delete template
        await vm.DeleteTemplateCommand.ExecuteAsync(vm.SelectedTemplate);
        Assert.Empty(templates);
        Assert.Empty(vm.Templates);
    }

    [Fact]
    public async Task DynamicPeriodDriverRegistrationViewModel_RegisterIndicator_ShowsIndicatorManagerStyleToastNotification()
    {
        // Arrange
        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriversAsync())
            .ReturnsAsync(new List<CoreIndicatorSettings>());
        mockDriverService.Setup(s => s.SaveDynamicPeriodDriverAsync(It.IsAny<CoreIndicatorSettings>()))
            .Returns(Task.CompletedTask);

        string? shownToastMessage = null;
        var mockToastService = new Mock<IToastNotificationService>();
        mockToastService.Setup(t => t.ShowNotification(It.IsAny<string>()))
            .Callback<string>(msg => shownToastMessage = msg);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DynamicPeriodDriverRegistrationViewModel(
            mockDriverService.Object,
            IndicatorFactory.Default,
            toastService: mockToastService.Object,
            templateService: null,
            dispatcherService: dispatcher);
        await vm.InitializationTask;

        // Verify ToastService property is exposed
        Assert.NotNull(vm.ToastService);
        Assert.Same(mockToastService.Object, vm.ToastService);

        // Select an indicator from catalog
        vm.ClearCategoryFilterCommand.Execute(null);
        var rsiItem = vm.FilteredCatalogItems.FirstOrDefault(i => i.Type == IndicatorType.RSI);
        Assert.NotNull(rsiItem);
        vm.SelectedCatalogItem = rsiItem;

        // Act: Register indicator
        await vm.RegisterIndicatorCommand.ExecuteAsync(null);

        // Assert: Toast notification was displayed matching Indicator Manager style
        Assert.NotNull(shownToastMessage);
        Assert.Contains("Relative Strength Index", shownToastMessage);
    }

    [Fact]
    public async Task SourceIndicatorRegistrationViewModel_RegisterIndicator_ShowsIndicatorManagerStyleToastNotification()
    {
        // Arrange
        var mockSourceService = new Mock<ISourceIndicatorService>();
        mockSourceService.Setup(s => s.GetSourceIndicatorsAsync())
            .ReturnsAsync(new List<CoreIndicatorSettings>());
        mockSourceService.Setup(s => s.SaveSourceIndicatorAsync(It.IsAny<CoreIndicatorSettings>()))
            .Returns(Task.CompletedTask);

        string? shownToastMessage = null;
        var mockToastService = new Mock<IToastNotificationService>();
        mockToastService.Setup(t => t.ShowNotification(It.IsAny<string>()))
            .Callback<string>(msg => shownToastMessage = msg);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = new StockAnalyzer.Avalonia.ViewModels.Dialogs.SourceIndicatorRegistrationViewModel(
            mockSourceService.Object,
            IndicatorFactory.Default,
            toastService: mockToastService.Object,
            templateService: null,
            dispatcherService: dispatcher);
        await vm.InitializationTask;

        // Verify ToastService property is exposed
        Assert.NotNull(vm.ToastService);
        Assert.Same(mockToastService.Object, vm.ToastService);

        // Select an indicator from catalog
        vm.ClearCategoryFilterCommand.Execute(null);
        var smaItem = vm.FilteredCatalogItems.FirstOrDefault(i => i.Type == IndicatorType.SMA);
        Assert.NotNull(smaItem);
        vm.SelectedCatalogItem = smaItem;

        // Act: Register indicator
        await vm.RegisterIndicatorCommand.ExecuteAsync(null);

        // Assert: Toast notification was displayed matching Indicator Manager style
        Assert.NotNull(shownToastMessage);
        Assert.Contains("Simple Moving Average", shownToastMessage);
    }

    [Fact]
    public async Task DynamicPeriodDriverRegistrationViewModel_Delete_BroadcastsSingleIndicatorSettingsChangedMessage()
    {
        // Arrange
        var registeredDriver = new CoreIndicatorSettings
        {
            Id = "Driver_ToDelete",
            TypeEnum = IndicatorType.HilbertTransform,
            DisplayName = "Dominant Cycle"
        };
        var savedDrivers = new List<CoreIndicatorSettings> { registeredDriver };

        var mockDriverService = new Mock<IDynamicPeriodDriverService>();
        mockDriverService.Setup(s => s.GetDynamicPeriodDriversAsync()).ReturnsAsync(savedDrivers);
        mockDriverService.Setup(s => s.DeleteDynamicPeriodDriverAsync(It.IsAny<string>()))
            .Returns<string>(id =>
            {
                int count = savedDrivers.RemoveAll(x => x.Id == id);
                return Task.FromResult(count > 0);
            });

        // Filter by Id: WeakReferenceMessenger.Default is a process-wide singleton also used by
        // other test classes that may run concurrently (different xUnit test classes default to
        // separate parallel collections), so an unfiltered handler can capture an unrelated
        // message broadcast by a concurrently-running test.
        SingleIndicatorSettingsChangedMessage? receivedMessage = null;
        WeakReferenceMessenger.Default.Register<SingleIndicatorSettingsChangedMessage>(this, (_, msg) =>
        {
            if (msg.Value.Id == "Driver_ToDelete") receivedMessage = msg;
        });

        try
        {
            var vm = new DynamicPeriodDriverRegistrationViewModel(
                mockDriverService.Object,
                IndicatorFactory.Default);
            await vm.InitializationTask;

            vm.IsSelectedMode = true;
            var toDelete = vm.RegisteredIndicators.First();

            // Act
            await vm.DeleteRegisteredIndicatorCommand.ExecuteAsync(toDelete);

            // Assert: deletion broadcasts the same message type Save/Update use, so other open
            // dialogs refresh their Dynamic Period Driver reference dropdowns and drop the
            // deleted entry instead of continuing to show a now-dangling option.
            Assert.NotNull(receivedMessage);
            Assert.Equal("Driver_ToDelete", receivedMessage.Value.Id);
        }
        finally
        {
            WeakReferenceMessenger.Default.Unregister<SingleIndicatorSettingsChangedMessage>(this);
        }
    }

    [Fact]
    public void Localization_Btn_AddIndicator_IsDefined()
    {
        var text = StockAnalyzer.Avalonia.Services.LocalizationManager.Instance["Btn_AddIndicator"];
        Assert.False(string.IsNullOrEmpty(text), "Btn_AddIndicator must be defined in localization resources.");
    }

    private static CoreIndicatorSettings Driver(int which = 0) => new()
    {
        Id = $"driver{which}", DisplayName = $"FFT {which}", TypeEnum = IndicatorType.FFTCycle,
        OutputSeriesName = which == 0 ? IndicatorResult.MainSeriesName : "Oscillator",
        IsEnabled = true, PriceSource = PriceType.Close
    };

    private static CoreIndicatorSettings Consumer() => new()
    {
        Id = "consumer", DisplayName = "EMA", TypeEnum = IndicatorType.EMA,
        IsEnabled = true, IsOverlay = true, ParameterObject = new CoreEmaParameter { Period = 10 }
    };

    private static IndicatorSettingsDialogViewModel ListEditor()
    {
        var templates = new Mock<ITemplateService>();
        templates.Setup(s => s.GetAllAsync<IndicatorTemplate>(TemplateType.Indicator))
            .ReturnsAsync(new List<IndicatorTemplate>());
        return new IndicatorSettingsDialogViewModel(Mock.Of<IDialogService>(), IndicatorFactory.Default,
            Mock.Of<IToastNotificationService>(), templates.Object, Mock.Of<IIndicatorUserDefaultService>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ListApply_ActualComboboxOnlyAndIdMapping(bool callback)
    {
        var parts = StockAnalyzer.Avalonia.Tests.TestHelpers.MainWindowViewModelFactory.Create();
        using var main = parts.Vm;
        var chart = main.ChartViewModel;
        chart.Candles = Array.Empty<CoreCandleData>();
        chart.Indicators.Clear();
        chart.Indicators.Add(Driver());
        chart.Indicators.Add(Driver(1));
        chart.Indicators.Add(Consumer());
        using var vm = ListEditor();
        vm.Initialize(chart.Indicators);
        if (callback)
        {
            var apply = typeof(StockAnalyzer.Avalonia.ViewModels.ChartViewModel)
                .GetMethod("ApplyIndicators", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            vm.OnApplyCallback = settings => apply.Invoke(chart, new object[] { settings });
        }

        vm.SelectedIndicator = vm.Indicators.Single(s => s.Id == "consumer");
        vm.HasDynamicPeriodDriver = true; // automatic first driver is not an opt-in
        vm.SelectedDynamicPeriodDriverOption = vm.SelectedDynamicPeriodDriverOption;
        Assert.Empty(chart.PeriodSettings.Bindings);

        vm.SelectedDynamicPeriodDriverOption = vm.AvailableDynamicPeriodDrivers.Single(s => s.Id == "driver1");
        Assert.Empty(chart.PeriodSettings.Bindings); // still staged
        vm.ApplyCommand.Execute(null);
        var consumer = chart.Indicators.Single(s => s.TypeEnum == IndicatorType.EMA);
        var driver = chart.Indicators.Single(s => s.OutputSeriesName == "Oscillator");
        Assert.Equal(callback, consumer.Id != "consumer");
        Assert.Equal(driver.Id, consumer.DynamicPeriodIndicatorId);
        Assert.Equal(new DynamicPeriodBinding(driver.Id, "Oscillator"), chart.PeriodSettings.Bindings[consumer.Id]);

        vm.ApplyCommand.Execute(null);
        // Complete list replacement clears runtime consent; repeated Apply alone cannot mint a new one.
        Assert.Empty(chart.PeriodSettings.Bindings);
        vm.SelectedDynamicPeriodDriverOption = vm.AvailableDynamicPeriodDrivers.Single(s => s.Id == "driver0");
        vm.ApplyCommand.Execute(null);
        consumer = chart.Indicators.Single(s => s.TypeEnum == IndicatorType.EMA);
        driver = chart.Indicators.Single(s => s.TypeEnum == IndicatorType.FFTCycle && s.OutputSeriesName == "Main");
        Assert.Equal(new DynamicPeriodBinding(driver.Id, "Main"), chart.PeriodSettings.Bindings[consumer.Id]);
        var options = new System.Text.Json.JsonSerializerOptions
        {
            TypeInfoResolver = StockAnalyzer.Core.Serialization.WorkspacePolymorphicResolver.CreateResolver()
        };
        string saved = System.Text.Json.JsonSerializer.Serialize(chart.Indicators.ToArray(), options);
        Assert.DoesNotContain("DynamicPeriodBinding", saved);
        Assert.DoesNotContain("PeriodSettings", saved);
        var restored = System.Text.Json.JsonSerializer.Deserialize<CoreIndicatorSettings[]>(saved, options)!;
        chart.Indicators.Clear();
        foreach (var row in restored) chart.Indicators.Add(row);
        Assert.Empty(chart.PeriodSettings.Bindings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleApply_ActualComboboxAndNoCrossChartConsent(bool callback)
    {
        var parts = StockAnalyzer.Avalonia.Tests.TestHelpers.MainWindowViewModelFactory.Create();
        using var main = parts.Vm;
        var chart = main.ChartViewModel;
        chart.Candles = Array.Empty<CoreCandleData>();
        chart.Indicators.Clear();
        chart.Indicators.Add(Driver());
        var original = Consumer();
        original.DynamicPeriodIndicatorId = "driver0";
        original.DynamicPeriodOutputSeriesName = "Main";
        chart.Indicators.Add(original);
        chart.Indicators.Add(Driver(1));
        using var editor = new IndicatorPropertiesViewModel(original, WeakReferenceMessenger.Default,
            new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(), chart.Indicators);
        if (callback) editor.OnApplyCallback = chart.ApplySingleIndicator;
        editor.SelectedDynamicPeriodDriverOption = editor.SelectedDynamicPeriodDriverOption;
        editor.BuildReferenceOptions(chart.Indicators);
        Assert.Empty(chart.PeriodSettings.Bindings);
        editor.SelectedDynamicPeriodDriverOption = editor.AvailableDynamicPeriodDrivers.Single(o => o.Id == "driver1");
        Assert.Empty(chart.PeriodSettings.Bindings);
        editor.ApplyCommand.Execute(null);
        var applied = new DynamicPeriodBinding("driver1", "Main");
        Assert.Equal(applied, chart.PeriodSettings.Bindings["consumer"]);
        chart.Candles = PeriodCandles();
        await WaitForPeriods(chart, applied, native: true);
        var prior = chart.IndicatorResults!["consumer"];
        long generation = chart.PeriodSettings.Generation;
        editor.SelectedDynamicPeriodDriverOption = editor.AvailableDynamicPeriodDrivers.Single(s => s.Id == "driver0");
        var live = chart.Indicators.Single(s => s.Id == "consumer");
        Assert.Equal("driver1", live.DynamicPeriodIndicatorId);
        Assert.Equal("Main", live.DynamicPeriodOutputSeriesName);
        Assert.Equal(applied, chart.PeriodSettings.Bindings["consumer"]);
        Assert.Equal(generation, chart.PeriodSettings.Generation);
        Assert.Same(prior, chart.IndicatorResults!["consumer"]);
        chart.Candles = Array.Empty<CoreCandleData>();
        editor.ApplyCommand.Execute(null);
        Assert.Equal(new DynamicPeriodBinding("driver0", "Main"), chart.PeriodSettings.Bindings["consumer"]);
        editor.HasDynamicPeriodDriver = false;
        editor.ApplyCommand.Execute(null);
        Assert.Empty(chart.PeriodSettings.Bindings);
        editor.HasDynamicPeriodDriver = true;
        editor.ApplyCommand.Execute(null);
        Assert.Empty(chart.PeriodSettings.Bindings);
        editor.SelectedDynamicPeriodDriverOption = editor.AvailableDynamicPeriodDrivers.Single(s => s.Id == "driver1");
        editor.CancelCommand.Execute(null);
        Assert.Empty(chart.PeriodSettings.Bindings);
        editor.ApplyCommand.Execute(null); // stale callback cannot publish the canceled choice
        Assert.Empty(chart.PeriodSettings.Bindings);
        editor.SelectedDynamicPeriodDriverOption = editor.AvailableDynamicPeriodDrivers.Single(s => s.Id == "driver0");
        editor.ApplyCommand.Execute(null);
        Assert.Equal(new DynamicPeriodBinding("driver0", "Main"), chart.PeriodSettings.Bindings["consumer"]);
        var other = new DynamicPeriodSettingsCollection();
        foreach (var row in chart.Indicators) other.Add(row);
        Assert.Empty(other.Bindings);
        Assert.Null(other.Consume(editor.EditingSettings));
        chart.Indicators.Clear();
        foreach (var row in other) chart.Indicators.Add(row);
        Assert.Empty(chart.PeriodSettings.Bindings);
        editor.ApplyCommand.Execute(null);
        Assert.Empty(chart.PeriodSettings.Bindings);
        editor.SelectedDynamicPeriodDriverOption = editor.AvailableDynamicPeriodDrivers.Single(s => s.Id == "driver1");
        editor.ApplyCommand.Execute(null); // external reload invalidated the editor's generation
        Assert.Empty(chart.PeriodSettings.Bindings);
    }

    private static CoreCandleData[] PeriodCandles() => Enumerable.Range(0, 320).Select(i =>
    {
        decimal p = 100m + (decimal)Math.Sin(i * 0.29) * 10m + i / 10m;
        return new CoreCandleData(new DateTime(2020, 1, 1).AddDays(i), p, p + 1m, p - 1m, p, 1000L);
    }).ToArray();

    private Task WaitForPeriods(StockAnalyzer.Avalonia.ViewModels.ChartViewModel chart,
        DynamicPeriodBinding binding, bool native) => ChartViewModelTestWaits.EventuallyAsync(() =>
    {
        var results = chart.IndicatorResults!;
        Assert.Same(results, chart.PeriodSettings.Proof);
        var driver = results[binding.DriverId].GetSeries(binding.SeriesName);
        Assert.Contains(driver, v => v.HasValue);
        var smooth = AdaptiveSmoothingHelper.SmoothDriverSeries(driver);
        var expected = native ? smooth : AdaptiveSmoothingHelper.NormalizeDriverSeriesCausal(smooth);
        var result = results["consumer"];
        Assert.Equal(expected.ToArray(), result.EffectiveDynamicPeriods!.ToArray());
        Assert.NotNull(result.MainValues[^1]);
        output.WriteLine($"{binding.DriverId}/{binding.SeriesName} native={native}, bars={expected.Count}, raw={driver[^1]}, expected={expected[^1]}, actual={result.EffectiveDynamicPeriods[^1]}, EMA={result.MainValues[^1]}");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleBroadcast_TwoOwnersKeepTheirOwnConsentAndValues(bool originFirst)
    {
        using var origin = StockAnalyzer.Avalonia.Tests.TestHelpers.MainWindowViewModelFactory.Create().Vm;
        using var other = StockAnalyzer.Avalonia.Tests.TestHelpers.MainWindowViewModelFactory.Create().Vm;
        var owner = origin.ChartViewModel;
        var peer = other.ChartViewModel;
        foreach (var chart in new[] { owner, peer })
        {
            chart.Candles = Array.Empty<CoreCandleData>();
            chart.Indicators.Clear();
            chart.Indicators.Add(Driver(1));
            chart.Indicators.Add(new CoreIndicatorSettings { Id = "ssa", TypeEnum = IndicatorType.SSACycle, DisplayName = "SSA Cycle",
                IsEnabled = true, OutputSeriesName = "DominantPeriod", PriceSource = PriceType.Close });
            chart.Indicators.Add(Consumer());
        }

        // Production receivers, dispatched in each explicit order without relying on weak-table enumeration.
        var bus = new StrongReferenceMessenger();
        CoreIndicatorSettings? delivered = null;
        bus.Register<SingleIndicatorSettingsChangedMessage>(this, (_, message) =>
        {
            delivered = message.Value;
            (originFirst ? origin : other).Receive(message);
            (originFirst ? other : origin).Receive(message);
        });
        CoreIndicatorSettings Live(StockAnalyzer.Avalonia.ViewModels.ChartViewModel chart) =>
            chart.Indicators.Single(s => s.Id == "consumer");
        IndicatorPropertiesViewModel Open() => new(Live(owner), bus,
            new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(), owner.Indicators);
        using var editor = Open();
        var fft = new DynamicPeriodBinding("driver1", "Oscillator");
        var ssa = new DynamicPeriodBinding("ssa", "DominantPeriod");
        editor.SelectedDynamicPeriodDriverOption = editor.AvailableDynamicPeriodDrivers.Single(s => s.Id == fft.DriverId);
        editor.ApplyCommand.Execute(null);
        Assert.Equal(fft.DriverId, Live(peer).DynamicPeriodIndicatorId);
        Assert.Equal(fft, owner.PeriodSettings.Bindings["consumer"]);
        Assert.Empty(peer.PeriodSettings.Bindings);
        Assert.NotSame(Live(owner), Live(peer));
        Assert.NotSame(editor.EditingSettings, Live(owner));
        Assert.NotSame(delivered, Live(owner));
        Assert.NotSame(delivered, Live(peer));
        Assert.Equal(editor.EditingSettings.MathematicalVersion, delivered!.MathematicalVersion);

        owner.Candles = peer.Candles = PeriodCandles();
        await WaitForPeriods(owner, fft, native: false);
        await WaitForPeriods(peer, fft, native: true);
        var oldOwner = owner.IndicatorResults!["consumer"];
        var oldPeer = peer.IndicatorResults!["consumer"];
        Assert.False(oldOwner.EffectiveDynamicPeriods!.SequenceEqual(oldPeer.EffectiveDynamicPeriods!));
        long prior = owner.PeriodSettings.Generation;
        using var canceled = Open();
        canceled.SelectedDynamicPeriodDriverOption = canceled.AvailableDynamicPeriodDrivers.Single(s => s.Id == ssa.DriverId);
        Assert.Equal(fft, owner.PeriodSettings.Bindings["consumer"]);
        Assert.Equal(fft.DriverId, Live(owner).DynamicPeriodIndicatorId);
        Assert.Equal(prior, owner.PeriodSettings.Generation);
        Assert.Same(oldOwner, owner.IndicatorResults!["consumer"]);
        canceled.CancelCommand.Execute(null);
        Assert.Equal(false, canceled.DialogResult);
        Assert.Equal(fft.DriverId, Live(owner).DynamicPeriodIndicatorId);
        Assert.Equal(fft.DriverId, Live(peer).DynamicPeriodIndicatorId);
        Assert.Equal(fft, owner.PeriodSettings.Bindings["consumer"]);
        Assert.Equal(prior, owner.PeriodSettings.Generation);
        Assert.Same(oldOwner, owner.IndicatorResults!["consumer"]);
        Assert.Same(oldPeer, peer.IndicatorResults!["consumer"]);

        // Reuse the original editor: a foreign receiver must not have made its accepted generation stale.
        editor.SelectedDynamicPeriodDriverOption = editor.AvailableDynamicPeriodDrivers.Single(s => s.Id == ssa.DriverId);
        editor.OkCommand.Execute(null);
        Assert.Equal(true, editor.DialogResult);
        Assert.Equal(ssa, owner.PeriodSettings.Bindings["consumer"]);
        Assert.Empty(peer.PeriodSettings.Bindings);
        Assert.Equal(ssa.DriverId, Live(peer).DynamicPeriodIndicatorId);
        await WaitForPeriods(owner, ssa, native: true);
        await WaitForPeriods(peer, ssa, native: false);
        Assert.False(owner.IndicatorResults!["consumer"].EffectiveDynamicPeriods!
            .SequenceEqual(peer.IndicatorResults!["consumer"].EffectiveDynamicPeriods!));

        using var unlink = Open();
        unlink.HasDynamicPeriodDriver = false;
        Assert.Equal(ssa.DriverId, Live(owner).DynamicPeriodIndicatorId);
        Assert.Equal(ssa, owner.PeriodSettings.Bindings["consumer"]);
        unlink.ApplyCommand.Execute(null);
        Assert.Null(Live(owner).DynamicPeriodIndicatorId);
        Assert.Null(Live(peer).DynamicPeriodIndicatorId);
        Assert.Empty(owner.PeriodSettings.Bindings);
        Assert.Empty(peer.PeriodSettings.Bindings);
        var expected = IndicatorFactory.CreateStatic(IndicatorType.EMA, new CoreEmaParameter { Period = 10 })!
            .Calculate(owner.Candles).MainValues;
        foreach (var chart in new[] { owner, peer })
            await ChartViewModelTestWaits.EventuallyAsync(() =>
            {
                var actual = chart.IndicatorResults!["consumer"];
                Assert.Null(actual.EffectiveDynamicPeriods);
                Assert.Equal(expected.ToArray(), actual.MainValues.ToArray());
            });
    }

    [Fact]
    public void LabelRequiresCurrentProofAndExactResolvedPair()
    {
        var owner = new DynamicPeriodSettingsCollection { Driver(), Driver(1), Consumer() };
        var consumer = owner.Single(s => s.Id == "consumer");
        var editor = owner.BeginEdit(() => { });
        var sources = new ObservableCollection<IndicatorReferenceOption>();
        var drivers = new ObservableCollection<IndicatorReferenceOption>();
        void Populate() => IndicatorReferenceHelper.PopulateReferenceOptions(sources, drivers, owner, consumer.Id,
            null, consumer.DynamicPeriodIndicatorId, null, null, consumer, editor);
        string nativeSuffix = LocalizationManager.Instance["Suffix_PeriodNative"] ?? " [Period-native]";
        Populate();
        Assert.DoesNotContain(nativeSuffix, drivers.Single(d => d.Id == "driver0").DisplayName);
        var candles = Enumerable.Range(0, 280).Select(i => { decimal p = 100m + (decimal)Math.Sin(i * 0.3) * 5m;
            return new CoreCandleData(new DateTime(2020, 1, 1).AddDays(i), p, p + 1m, p - 1m, p, 1000L); }).ToArray();
        var proof = new AnalysisPipelineService().CalculateIndicators(candles, owner);
        long oldGeneration = owner.Generation;
        owner.PublishProof(oldGeneration, proof);
        Populate();
        Assert.Contains(nativeSuffix, drivers.Single(d => d.Id == "driver0").DisplayName);
        Assert.DoesNotContain(nativeSuffix, drivers.Single(d => d.Id == "driver1").DisplayName);
        foreach (bool separate in new[] { false, true })
        {
            var registered = owner.Where(s => s.Id != consumer.Id).ToArray();
            IndicatorReferenceHelper.PopulateReferenceOptions(sources, drivers, null, consumer.Id, null, null,
                registered, separate ? registered : null, consumer, editor);
            Assert.Contains(nativeSuffix, drivers.Single(d => d.Id == "driver0").DisplayName);
            Assert.DoesNotContain(nativeSuffix, drivers.Single(d => d.Id == "driver1").DisplayName);
        }
        owner.Clear();
        owner.PublishProof(oldGeneration, proof);
        Assert.Null(owner.Proof); // Old generation cannot publish proof.
    }

    private sealed class CompletionDispatcher : StockAnalyzer.Core.Services.IDispatcherService
    {
        private readonly System.Threading.Channels.Channel<Action> _completion =
            System.Threading.Channels.Channel.CreateUnbounded<Action>();
        private readonly StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService _sync = new();
        public void Post(Action action) => _sync.Post(action);
        public void Post<T>(Action<T> action, T state)
        {
            if (state is System.Runtime.CompilerServices.ITuple tuple && tuple.Length >= 5 &&
                tuple[0] is StockAnalyzer.Avalonia.ViewModels.ChartViewModel &&
                tuple[2] is IReadOnlyDictionary<string, IIndicatorResult>)
                _completion.Writer.TryWrite(() => _sync.Post(action, state));
            else _sync.Post(action, state);
        }

        public Task PostAsync(Func<Task> action) => _sync.PostAsync(action);
        public Task PostAsync<T>(Func<T, Task> action, T state) => _sync.PostAsync(action, state);
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
        internal async Task<Action> Next() => await _completion.Reader.ReadAsync()
            .AsTask().WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task OldChartCompletionCannotWriteCacheOrProofAfterNewApply()
    {
        var data = new MockDataService();
        var dispatcher = new CompletionDispatcher();
        using var chart = new StockAnalyzer.Avalonia.ViewModels.ChartViewModel(data, new DialogService(),
            null!, new MockStockAnalyzerSettings(), new StockAnalyzer.Core.Services.TimeFrameManager(data),
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(), dispatcher,
            null, new AnalysisPipelineService(), messenger: new StrongReferenceMessenger());
        chart.Candles = Array.Empty<CoreCandleData>();
        chart.Indicators.Clear();
        chart.Indicators.Add(Driver());
        chart.Indicators.Add(Driver(1));
        var consumer = Consumer();
        consumer.DynamicPeriodIndicatorId = "driver0";
        chart.Indicators.Add(consumer);

        object? Cache() => typeof(StockAnalyzer.Avalonia.ViewModels.ChartViewModel)
            .GetField("_lastMathVersions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(chart);
        object? initialCache = Cache();
        var candles = Enumerable.Range(0, 280).Select(i => { decimal p = 100m + (decimal)Math.Sin(i * 0.3) * 5m;
            return new CoreCandleData(new DateTime(2020, 1, 1).AddDays(i), p, p + 1m, p - 1m, p, 1000L); }).ToArray();
        chart.Candles = candles;
        var old = await dispatcher.Next();
        Assert.Same(initialCache, Cache()); // The calculated but not committed old result may not install a cache key.

        using var editor = new IndicatorPropertiesViewModel(consumer, chart.Messenger,
            dispatcher, chart.Indicators);
        editor.OnApplyCallback = chart.ApplySingleIndicator;
        editor.SelectedDynamicPeriodDriverOption = editor.AvailableDynamicPeriodDrivers.Single(d => d.Id == "driver1");
        editor.ApplyCommand.Execute(null);
        var current = await dispatcher.Next();
        current();
        var committed = chart.IndicatorResults!;
        var installed = Cache();
        var proof = chart.PeriodSettings.Proof;
        var raw = committed["driver1"].GetSeries("Oscillator");
        var expected = AdaptiveSmoothingHelper.NormalizeDriverSeriesCausal(AdaptiveSmoothingHelper.SmoothDriverSeries(raw));
        Assert.Equal(expected.ToArray(), committed["consumer"].EffectiveDynamicPeriods!.ToArray());

        old();
        Assert.Same(installed, Cache());
        Assert.Same(committed, chart.IndicatorResults);
        Assert.Same(proof, chart.PeriodSettings.Proof);

        // Re-run an unchanged ordinary calculation; cache must use current-generation math.
        typeof(StockAnalyzer.Avalonia.ViewModels.ChartViewModel)
            .GetMethod("CalculateIndicatorsAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(chart, null);
        var again = await dispatcher.Next();
        again();
        Assert.Equal(expected.ToArray(), chart.IndicatorResults!["consumer"].EffectiveDynamicPeriods!.ToArray());
    }

    // A private deterministic UI queue for the comparison commit. All unrelated posts, including the
    // newer primary-chart completion, remain held while we release one comparison result at a time.
    private sealed class ComparisonCompletionDispatcher : StockAnalyzer.Core.Services.IDispatcherService
    {
        private readonly System.Threading.Channels.Channel<Action> _comparison =
            System.Threading.Channels.Channel.CreateUnbounded<Action>();
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _held = new();

        public void Post(Action action)
        {
            if (action.Method.Name.Contains("RefreshComparisonOutputsAsync", StringComparison.Ordinal))
                _comparison.Writer.TryWrite(action);
            else _held.Enqueue(action);
        }

        public void Post<T>(Action<T> action, T state) => _held.Enqueue(() => action(state));
        public Task PostAsync(Func<Task> action) => action();
        public Task PostAsync<T>(Func<T, Task> action, T state) => action(state);
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
        internal async Task<Action> NextComparison() => await _comparison.Reader.ReadAsync()
            .AsTask().WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task OldComparisonCompletionCannotPublishAfterNewPeriodApply()
    {
        var dispatcher = new ComparisonCompletionDispatcher();
        var data = new MockDataService();
        using var chart = new StockAnalyzer.Avalonia.ViewModels.ChartViewModel(data, new DialogService(),
            null!, new MockStockAnalyzerSettings(), new StockAnalyzer.Core.Services.TimeFrameManager(data),
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(), dispatcher,
            null, new AnalysisPipelineService(), messenger: new StrongReferenceMessenger());

        CoreCandleData[] Bars(bool shock) => Enumerable.Range(0, 357).Select(i =>
        {
            decimal p = 113m + (decimal)(Math.Sin(i * 0.2617993877991494) * 8 + Math.Sin(i * 0.108) * 3) + i / 25m;
            if (shock && i >= 257) p += 21 + (i % 17) * 4;
            return new CoreCandleData(new DateTime(2022, 3, 14).AddDays(i), p + 0.25m, p + 1m, p - 1m, p, 1000L + i % 53);
        }).ToArray();

        chart.Candles = Array.Empty<CoreCandleData>();
        chart.Indicators.Clear();
        chart.Symbol = "EXT20A";
        var a = Bars(false);
        var b = Bars(true);
        chart.ConfigureSameAxisComparison(true, new StockAnalyzer.Core.Models.Settings.ComparisonSeriesSettingItem[]
        {
            new("EXT20A", ChartType.Line, "#4488CC", true),
            new("EXT20B", ChartType.Line, "#4488CC", true)
        }, StockAnalyzer.Core.Rendering.ChartNormalizationMode.Index100);
        Assert.True(chart.SetSameAxisComparisonDataFromMemory(
            new Dictionary<string, IReadOnlyList<CoreCandleData>> { ["EXT20A"] = a, ["EXT20B"] = b },
            windowStart: DateOnly.FromDateTime(a[1].Timestamp), windowEnd: DateOnly.FromDateTime(a[^1].Timestamp)));

        var driver = Driver();
        driver.Id = "driver";
        driver.DisplayName = "Main cycle";
        var consumer = Consumer();
        consumer.DisplayName = "Consumer EMA";
        consumer.PriceSource = PriceType.Close;
        consumer.DynamicPeriodIndicatorId = driver.Id;
        consumer.DynamicPeriodOutputSeriesName = string.Empty;
        var alternate = driver.Clone();
        alternate.Id = "driverAlt";
        alternate.DisplayName = "Alternate Oscillator";
        alternate.OutputSeriesName = "Oscillator";
        chart.Indicators.Add(driver);
        chart.Indicators.Add(consumer);
        chart.Indicators.Add(alternate);

        // Use the actual kernels independently of the chart/pipeline resolver. The exact index
        // calculation is applied to all 356 visible bars; no platform-dependent trigonometric
        // literal is used as the expected result.
        decimal?[] Expected(string series, bool native)
        {
            var fft = Assert.IsAssignableFrom<CoreIndicatorBase>(IndicatorFactory.CreateStatic(IndicatorType.FFTCycle));
            fft.PriceSource = PriceType.Close;
            var raw = fft.Calculate(a);
            Assert.True(raw.IsSuccessful);
            var smooth = AdaptiveSmoothingHelper.SmoothDriverSeries(raw.GetSeries(series));
            var periods = native ? smooth : AdaptiveSmoothingHelper.NormalizeDriverSeriesCausal(smooth);
            var ema = Assert.IsAssignableFrom<CoreIndicatorBase>(IndicatorFactory.CreateStatic(IndicatorType.EMA, new CoreEmaParameter { Period = 10 }));
            ema.PriceSource = PriceType.Close;
            var result = ema.CalculateSeries(a.Select(c => (decimal?)c.Close).ToArray(), periods);
            Assert.True(result.IsSuccessful);
            // PriorObservationComparisonBasis.Find is at or before (inclusive).
            // The chosen anchor is the second real bar, so its own close is the basis.
            decimal basis = a[1].Close;
            return result.MainValues.Skip(1).Select(v => v is { } value
                ? (decimal?)(100m + (value - basis) * 100m / basis) : null).ToArray();
        }

        // A successful old-generation comparison is the baseline, not a fabricated result.
        async Task<Action> Capture()
        {
            await chart.RefreshComparisonOutputsAsync().WaitAsync(TimeSpan.FromSeconds(20));
            return await dispatcher.NextComparison();
        }
        (await Capture())();
        Assert.Equal(3, chart.ComparisonOutputs.Count);
        decimal? previous = chart.ComparisonOutputs["consumer"].MainValues[^1];
        Assert.Equal(Expected(IndicatorResult.MainSeriesName, true), chart.ComparisonOutputs["consumer"].MainValues.ToArray());
        var old = await Capture();
        Assert.Empty(chart.ComparisonOutputs);
        long oldPeriodGeneration = chart.PeriodSettings.Generation;
        var comparisonGeneration = typeof(StockAnalyzer.Avalonia.ViewModels.ChartViewModel)
            .GetField("_comparisonOutputGeneration", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var oldComparisonGeneration = comparisonGeneration.GetValue(chart);

        using var editor = new IndicatorPropertiesViewModel(consumer, chart.Messenger, dispatcher, chart.Indicators);
        editor.OnApplyCallback = chart.ApplySingleIndicator;
        editor.SelectedDynamicPeriodDriverOption = editor.AvailableDynamicPeriodDrivers.Single(d => d.Id == alternate.Id);
        editor.ApplyCommand.Execute(null);
        Assert.True(chart.PeriodSettings.Generation > oldPeriodGeneration);
        Assert.Equal(new DynamicPeriodBinding(alternate.Id, "Oscillator"), chart.PeriodSettings.Bindings[consumer.Id]);
        Assert.Equal(oldComparisonGeneration, comparisonGeneration.GetValue(chart));
        Assert.Empty(chart.ComparisonOutputs);
        Assert.Empty(chart.Candles);

        string warningBefore = chart.IndicatorSoftWarningText;
        bool hasWarningBefore = chart.HasIndicatorSoftWarning;
        old(); // Deliver only the old comparison, before the newer primary-chart result.
        var stale = chart.ComparisonOutputs;
        string warningAfter = chart.IndicatorSoftWarningText;
        bool hasWarningAfter = chart.HasIndicatorSoftWarning;
        decimal? staleValue = stale.TryGetValue(consumer.Id, out var invalid) ? invalid.MainValues[^1] : null;

        // A fresh comparison must still commit the new, genuinely normalized value.
        (await Capture())();
        Assert.Equal(3, chart.ComparisonOutputs.Count);
        decimal? current = chart.ComparisonOutputs[consumer.Id].MainValues[^1];
        Assert.Equal(Expected("Oscillator", false), chart.ComparisonOutputs[consumer.Id].MainValues.ToArray());
        Assert.NotEqual(previous, current);
        Assert.True(stale.Count == 0,
            $"Old comparison generation published {stale.Count} rows; previous={previous}, stale={staleValue}, current={current}.");
        Assert.Equal(warningBefore, warningAfter);
        Assert.Equal(hasWarningBefore, hasWarningAfter);
    }
}


