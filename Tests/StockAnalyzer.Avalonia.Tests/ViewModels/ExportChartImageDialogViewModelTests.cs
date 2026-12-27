using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Moq;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Export;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("LocalizationSharedState")]
public class ExportChartImageDialogViewModelTests
{
    // Default Japanese company name ("Toyota Motor") for dialog view-model tests.
    private const string DefaultJapaneseCompany = "\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA";

    private static (ExportChartImageDialogViewModel, Mock<IChartImageExportService>, Mock<IDialogService>, Mock<ITemplateService>) CreateSut(
        string symbol = "7203",
        string company = DefaultJapaneseCompany,
        string timeframe = "Daily",
        bool simulateFileExists = false,
        bool switchable = false,
        SingleChartExportSource? singleSource = null)
    {
        var candles = new List<CoreCandleData>();
        for (int i = 0; i < 10; i++)
        {
            candles.Add(new CoreCandleData(DateTime.Today.AddDays(i), 100m, 110m, 90m, 105m, 1000));
        }

        var snapshot = singleSource?.Snapshot ?? new ChartDataSnapshot(candles: candles, startIndex: 0, count: 10);
        var bounds = new Rect(0, 0, 800, 600);
        var layout = ChartLayoutService.CreateLayout(bounds, ChartType.Candlestick);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 600);
        var themeManager = new ThemeManager();

        var config = new CandlestickRenderConfig(
            ThemeManager: themeManager,
            ChartType: ChartType.Candlestick,
            CurrentPrice: 105.0,
            BullishColor: IndicatorColor.FromRgb(0, 200, 0),
            BearishColor: IndicatorColor.FromRgb(200, 0, 0),
            NeutralColor: IndicatorColor.FromRgb(128, 128, 128),
            ReversalLabelColor: new NamedColor("Green", "#00FF00"),
            PriceLabelColor: new NamedColor("White", "#FFFFFF"),
            VisibleStartIndex: 0,
            VisibleCandleCount: 10,
            Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false,
            ShowGhostProjections: false,
            GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: false,
            RenderScaling: 1.0,
            IsSubWindowVisible: false,
            InvertOscillator: false,
            DefaultDrawingThickness: 1.0,
            CrosshairLabelVisible: false,
            MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null,
            MultiWaveBearishColor: null);

        var mockExportService = new Mock<IChartImageExportService>();
        mockExportService
            .Setup(s => s.RenderChartImageAsync(
                It.IsAny<ChartDataSnapshot>(),
                It.IsAny<ChartLayoutContext>(),
                It.IsAny<ICoordinateTransform>(),
                It.IsAny<ChartImageExportOptions>(),
                It.IsAny<IThemeManager>(),
                It.IsAny<ChartObjectManager>(),
                It.IsAny<IChartRenderer>(),
                It.IsAny<IChartRenderConfig>(),
                It.IsAny<ChartType>(),
                It.IsAny<RulerRenderer>(),
                It.IsAny<ChartImageMetadata>()))
            .ReturnsAsync(new byte[] { 0x89, 0x50, 0x4E, 0x47 });

        mockExportService
            .Setup(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()))
            .ReturnsAsync(true);

        var mockDialogService = new Mock<IDialogService>();
        var mockTemplateService = new Mock<ITemplateService>();

        var vm = new ExportChartImageDialogViewModel(
            snapshot,
            layout,
            transform,
            new ChartObjectManager(),
            new CandleStickRenderer(),
            config,
            ChartType.Candlestick,
            new RulerRenderer(),
            themeManager,
            mockExportService.Object,
            mockDialogService.Object,
            mockTemplateService.Object,
            symbol,
            company,
            timeframe,
            chartTypeAlternatives: switchable
                ? ExportChartTypeContext.CaptureAlternatives(snapshot, layout, transform,
                    Mock.Of<IChartRenderSettings>(s => s.ChartType == ChartType.Candlestick && s.ThemeManager == themeManager),
                    105m, null)
                : null,
            singleSource: singleSource);

        return (vm, mockExportService, mockDialogService, mockTemplateService);
    }

    [Fact]
    public async Task FullSelectorMaintainsDefaultAndRefusesOnlyStaleConversions()
    {
        using var owner = new StockAnalyzer.Avalonia.ViewModels.ChartViewModel();
        using var budget = new ResourceBudgetCoordinator();
        var source = Tests.Services.SingleChartSceneBuilderTests.Create(owner, budget);
        var (vm, export, _, _) = CreateSut(switchable: true, singleSource: source);
        using var dialog = vm;
        Assert.Equal(14, vm.AvailableChartTypes.Count);
        var original = Assert.Single(vm.AvailableChartTypes.Where(t => t.Value == null));
        Assert.Same(original, vm.SelectedChartTypeOption);
        Assert.Equal(Enum.GetValues<ChartType>(), vm.AvailableChartTypes.Skip(1).Select(t => t.Value!.Value));
        var choice = vm.AvailableChartTypes.Single(t => t.Value == ChartType.HeikinAshi);
        vm.SelectedChartTypeOption = choice;
        vm.ExportUsingCurrentChartType = true;
        Assert.Equal(ChartType.Candlestick, vm.SelectedChartTypeOption!.Value);
        vm.ExportUsingCurrentChartType = false;
        Assert.Same(choice, vm.SelectedChartTypeOption);
        await vm.InitializeAsync();
        vm.SaveDirectory = Path.GetTempPath();
        vm.FileName = Guid.NewGuid().ToString("N");
        var path = Path.Combine(vm.SaveDirectory, vm.FileName + ".png");
        vm.SelectedFormat = ImageExportFormat.Png;
        try
        {
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.True(File.Exists(path), vm.StatusMessage);
            Assert.Equal(ChartType.HeikinAshi, export.Invocations.Last(i => i.Method.Name == "RenderChartImageAsync").Arguments[8]);
        }
        finally { File.Delete(path); }
        owner.Candles = Array.Empty<CoreCandleData>();
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(File.Exists(path));
        Assert.NotEmpty(vm.ConversionNotice);
        vm.SelectedChartTypeOption = original;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Same(source.Snapshot, export.Invocations.Last(i => i.Method.Name == "RenderChartImageAsync").Arguments[0]);
        Assert.Null(vm.BatchExport.BatchChartType!.Value);
    }

    [Theory]
    [InlineData(ChartType.Candlestick)]
    [InlineData(ChartType.Line)]
    [InlineData(ChartType.Area)]
    [InlineData(ChartType.Dot)]
    [InlineData(ChartType.OHLCBar)]
    public async Task SelectedStyleMatchesPreviewAndSaveWithoutChangingBatch(ChartType target)
    {
        var (vm, service, _, _) = CreateSut(switchable: true);
        using var dialog = vm;
        Assert.True(vm.CanSelectChartType);
        var choice = vm.AvailableChartTypes.Single(o => o.Value == target);
        vm.SelectedChartTypeOption = choice;
        vm.ExportUsingCurrentChartType = true;
        Assert.False(vm.CanSelectChartType);
        Assert.Equal(ChartType.Candlestick, vm.SelectedChartTypeOption!.Value);
        vm.ExportUsingCurrentChartType = false;
        Assert.Same(choice, vm.SelectedChartTypeOption);
        await vm.InitializeAsync();
        vm.SaveDirectory = Path.GetTempPath();
        vm.FileName = Guid.NewGuid().ToString("N");
        await vm.SaveCommand.ExecuteAsync(null);

        foreach (var method in new[] { "RenderChartPreviewAsync", "RenderChartImageAsync" })
        {
            var args = service.Invocations.Last(i => i.Method.Name == method).Arguments;
            Assert.Equal(target, Assert.IsType<ChartDataSnapshot>(args[0]).ChartType);
            Assert.Equal(target, Assert.IsAssignableFrom<IChartRenderConfig>(args[7]).ChartType);
            Assert.Equal(target, args[8]);
            var expected = ChartTypeProfileRegistry.Get(target).CreateRenderer();
            using var owned = expected as IDisposable;
            Assert.Equal(expected.GetType(), args[6].GetType());
        }
        Assert.Null(vm.BatchExport.BatchChartType!.Value);
        service.Verify(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()), Times.Once);
    }

    [AvaloniaFact]
    public void SwitchingModesRestoresBoundSelectionsAcrossTabs()
    {
        using var vm = CreateSut(switchable: true).Item1;
        var window = new StockAnalyzer.Avalonia.Views.Dialogs.ExportChartImageView { DataContext = vm };
        try
        {
            window.Show();
            ComboBox Selector()
            {
                window.UpdateLayout();
                return window.GetVisualDescendants().OfType<ComboBox>()
                    .Single(c => c.IsEffectivelyVisible && c.ItemsSource is IReadOnlyList<ExportChartTypeOption>);
            }
            var line = vm.AvailableChartTypes.Single(o => o.Value == ChartType.Line);
            Selector().SetCurrentValue(ComboBox.SelectedItemProperty, line);
            Assert.Same(line, vm.SelectedChartTypeOption);
            vm.ExportUsingCurrentChartType = true;
            Assert.False(Selector().IsEnabled);
            Assert.Equal(ChartType.Candlestick, Assert.IsType<ExportChartTypeOption>(Selector().SelectedItem).Value);
            vm.ExportUsingCurrentChartType = false;
            Assert.Same(line, Selector().SelectedItem);
            vm.ActiveTabIndex = 1;
            var batch = vm.BatchExport;
            var renko = batch.BatchChartTypes.Single(o => o.Value == ChartType.Renko);
            Selector().SetCurrentValue(ComboBox.SelectedItemProperty, renko);
            Assert.Same(renko, batch.BatchChartType);
            batch.UseComparisonMode = true;
            Assert.Equal(7, Selector().ItemCount);
            Assert.Same(batch.PrimaryChartType, Selector().SelectedItem);
            batch.UseComparisonMode = false;
            Assert.Same(renko, Selector().SelectedItem);
            vm.ActiveTabIndex = 0;
            Assert.Same(line, Selector().SelectedItem);
        }
        finally { window.Close(); }
    }

    [Fact]
    public async Task UnavailableOrInvalidStyleCannotBeSubstituted()
    {
        using var legacy = CreateSut().Item1;
        Assert.False(legacy.CanSelectChartType);
        Assert.Equal(ChartType.Candlestick, Assert.Single(legacy.AvailableChartTypes).Value);
        var (vm, service, _, _) = CreateSut(switchable: true);
        using var dialog = vm;
        vm.SelectedChartTypeOption = new ExportChartTypeOption((ChartType)(-1), "Invalid");
        vm.SaveDirectory = Path.GetTempPath();
        vm.FileName = Guid.NewGuid().ToString("N");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Null(vm.SelectedChartTypeOption);
        Assert.Null(vm.PreviewImage);
        service.Verify(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()), Times.Never);
    }

    [Fact]
    public void Constructor_InitializesDefaultValues()
    {
        var (sut, _, _, _) = CreateSut();

        Assert.Equal("7203", sut.Symbol);
        Assert.Equal(DefaultJapaneseCompany, sut.CompanyName);
        Assert.Equal("Daily", sut.Timeframe);
        Assert.Equal(ImageExportFormat.Png, sut.SelectedFormat);
        Assert.Equal(ChartExportSizeMode.CurrentWindow, sut.SelectedSizeMode);
        Assert.NotNull(sut.SelectedTheme);
        Assert.Equal("Dark", sut.SelectedTheme?.Name);
        Assert.Equal(5, sut.AvailableSizeModes.Count);
        Assert.True(sut.AvailableThemes.Count >= 2);
        Assert.True(sut.IncludeVisualHeader);
        Assert.True(sut.IncludeSymbol);
        Assert.True(sut.IncludeCompanyName);
        Assert.True(sut.IncludeTimeframe);
        Assert.True(sut.IncludeDateRange);
        Assert.True(sut.IncludeIndicators);
        Assert.True(sut.IncludeBrand);
        Assert.True(sut.EmbedFileMetadata);
        Assert.False(sut.IncludeCrosshair);
        Assert.False(sut.IsQualityVisible);
        Assert.False(sut.IsCustomSize);
        Assert.NotEmpty(sut.SaveDirectory);
        Assert.NotEmpty(sut.FileName);
        Assert.Contains(".png", sut.FilePath);
        Assert.NotEmpty(sut.OutputDimensionsText);
    }

    [Fact]
    public void ChangingFormat_UpdatesExtensionAndQualityVisibility()
    {
        var (sut, _, _, _) = CreateSut();

        sut.SelectedFormat = ImageExportFormat.Jpeg;
        Assert.True(sut.IsQualityVisible);
        Assert.EndsWith(".jpg", sut.FilePath);

        sut.SelectedFormat = ImageExportFormat.Webp;
        Assert.True(sut.IsQualityVisible);
        Assert.EndsWith(".webp", sut.FilePath);

        sut.SelectedFormat = ImageExportFormat.Png;
        Assert.False(sut.IsQualityVisible);
        Assert.EndsWith(".png", sut.FilePath);
    }

    [Fact]
    public void ChangingSizeMode_UpdatesOutputDimensionsTextAndScale()
    {
        var (sut, _, _, _) = CreateSut();

        sut.SelectedSizeMode = ChartExportSizeMode.Preset1280x720;
        var dimHD = sut.OutputDimensionsText;
        var (wHD, hHD, scaleHD) = sut.CalculateOutputDimensions();
        Assert.True(wHD <= 1280 && hHD <= 720);
        Assert.True(scaleHD > 0);

        sut.SelectedSizeMode = ChartExportSizeMode.Preset1920x1080;
        var dimFHD = sut.OutputDimensionsText;
        var (wFHD, hFHD, scaleFHD) = sut.CalculateOutputDimensions();
        Assert.True(wFHD <= 1920 && hFHD <= 1080);
        Assert.True(scaleFHD > scaleHD);

        sut.SelectedSizeMode = ChartExportSizeMode.Preset3840x2160;
        var dim4K = sut.OutputDimensionsText;
        var (w4K, h4K, scale4K) = sut.CalculateOutputDimensions();
        Assert.True(w4K <= 3840 && h4K <= 2160);
        Assert.True(scale4K > scaleFHD);

        Assert.NotEqual(dimHD, dimFHD);
        Assert.NotEqual(dimFHD, dim4K);
    }

    [Fact]
    public void CustomSize_LockAspectRatio_AutomaticallySynchronizesDimensions()
    {
        var (sut, _, _, _) = CreateSut();
        sut.SelectedSizeMode = ChartExportSizeMode.Custom;
        Assert.True(sut.IsCustomSize);
        Assert.True(sut.LockAspectRatio);

        // Change width -> height automatically updates
        sut.CustomWidth = 1600;
        Assert.True(sut.CustomHeight > 0);

        var previousHeight = sut.CustomHeight;

        // Change height -> width automatically updates
        sut.CustomHeight = 652;
        Assert.NotEqual(1600, sut.CustomWidth);
    }

    [Fact]
    public async Task InitializeAsync_LoadsCustomThemesFromTemplateService()
    {
        var (sut, _, _, mockTemplate) = CreateSut();

        var customTemplate = new ThemeTemplate
        {
            Id = Guid.NewGuid(),
            Name = "Cyberpunk Neon",
            Colors = ThemeColors.Dark with { ChartBackground = IndicatorColor.FromRgb(10, 10, 30) }
        };

        mockTemplate
            .Setup(t => t.GetAllAsync<ThemeTemplate>(TemplateType.Theme))
            .ReturnsAsync(new List<ThemeTemplate> { customTemplate });

        await sut.InitializeAsync();

        Assert.Contains(sut.AvailableThemes, t => t.Name == "Cyberpunk Neon" && t.IsCustom);
    }

    [Fact]
    public async Task SaveCommand_WhenFileDoesNotExist_SavesDirectlyAndCloses()
    {
        var (sut, mockExport, mockDialog, _) = CreateSut();
        sut.SaveDirectory = Path.GetTempPath();
        sut.FileName = $"TestExport_{Guid.NewGuid():N}";
        bool? closedResult = null;
        sut.RequestClose = res => closedResult = res;

        await sut.SaveCommand.ExecuteAsync(null);

        Assert.True(closedResult);
        mockExport.Verify(s => s.ExportToFileAsync(sut.FilePath, It.IsAny<byte[]>()), Times.Once);
        mockDialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    private static ExportChartImageDialogViewModel CreateLayeredSut(
        Mock<IChartImageExportService> exportMock,
        LayeredDrawingScene? scene)
    {
        var candles = new List<CoreCandleData>();
        for (int i = 0; i < 10; i++)
        {
            candles.Add(new CoreCandleData(DateTime.Today.AddDays(i), 100m, 110m, 90m, 105m, 1000));
        }

        var snapshot = new ChartDataSnapshot(candles: candles, startIndex: 0, count: 10);
        var layout = ChartLayoutService.CreateLayout(new Rect(0, 0, 800, 600), ChartType.Candlestick);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 600);
        var themeManager = new ThemeManager();
        var config = new CandlestickRenderConfig(
            ThemeManager: themeManager, ChartType: ChartType.Candlestick, CurrentPrice: 105.0,
            BullishColor: IndicatorColor.FromRgb(0, 200, 0), BearishColor: IndicatorColor.FromRgb(200, 0, 0),
            NeutralColor: IndicatorColor.FromRgb(128, 128, 128),
            ReversalLabelColor: new NamedColor("Green", "#00FF00"), PriceLabelColor: new NamedColor("White", "#FFFFFF"),
            VisibleStartIndex: 0, VisibleCandleCount: 10, Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false, ShowGhostProjections: false, GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: false, RenderScaling: 1.0, IsSubWindowVisible: false, InvertOscillator: false,
            DefaultDrawingThickness: 1.0, CrosshairLabelVisible: false, MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null, MultiWaveBearishColor: null);

        return new ExportChartImageDialogViewModel(
            snapshot, layout, transform, new ChartObjectManager(), new CandleStickRenderer(), config,
            ChartType.Candlestick, new RulerRenderer(), themeManager, exportMock.Object,
            new Mock<IDialogService>().Object, new Mock<ITemplateService>().Object,
            "7203", "Company", "Daily", null, scene);
    }

    [Fact]
    public async Task SaveCommand_WithLayeredScene_AndLayeredCapableService_UsesLayeredRenderPath()
    {
        var exportMock = new Mock<IChartImageExportService>();
        var layeredMock = exportMock.As<ILayeredChartImageExportService>();
        layeredMock
            .Setup(s => s.RenderLayeredChartImageAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
                It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>(), It.IsAny<LayeredDrawingScene?>()))
            .ReturnsAsync(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        exportMock.Setup(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>())).ReturnsAsync(true);

        var scene = new LayeredDrawingScene();
        var sut = CreateLayeredSut(exportMock, scene);
        sut.SaveDirectory = Path.GetTempPath();
        sut.FileName = $"TestExport_{Guid.NewGuid():N}";
        sut.RequestClose = _ => { };

        await sut.SaveCommand.ExecuteAsync(null);

        layeredMock.Verify(s => s.RenderLayeredChartImageAsync(
            It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
            It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
            It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
            It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>(), scene), Times.Once);
        exportMock.Verify(s => s.RenderChartImageAsync(
            It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
            It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
            It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
            It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>()), Times.Never);
    }

    [Fact]
    public async Task SaveCommand_WithoutLayeredScene_UsesLegacyRenderPath()
    {
        var exportMock = new Mock<IChartImageExportService>();
        var layeredMock = exportMock.As<ILayeredChartImageExportService>();
        exportMock
            .Setup(s => s.RenderChartImageAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
                It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>()))
            .ReturnsAsync(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        exportMock.Setup(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>())).ReturnsAsync(true);

        var sut = CreateLayeredSut(exportMock, null);
        sut.SaveDirectory = Path.GetTempPath();
        sut.FileName = $"TestExport_{Guid.NewGuid():N}";
        sut.RequestClose = _ => { };

        await sut.SaveCommand.ExecuteAsync(null);

        exportMock.Verify(s => s.RenderChartImageAsync(
            It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
            It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
            It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
            It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>()), Times.Once);
        layeredMock.Verify(s => s.RenderLayeredChartImageAsync(
            It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
            It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
            It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
            It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>(), It.IsAny<LayeredDrawingScene?>()), Times.Never);
    }

    [Fact]
    public async Task SaveCommand_WhenFileExists_AndUserConfirms_OverwritesAndCloses()
    {
        var (sut, mockExport, mockDialog, _) = CreateSut();
        var tempPng = Path.Combine(Path.GetTempPath(), $"TestExport_{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(tempPng, [1, 2, 3]);
        try
        {
            sut.SaveDirectory = Path.GetDirectoryName(tempPng)!;
            sut.FileName = Path.GetFileNameWithoutExtension(tempPng);
            sut.SelectedFormat = ImageExportFormat.Png;

            // User confirms overwrite
            mockDialog
                .Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(true);

            bool? closedResult = null;
            sut.RequestClose = res => closedResult = res;

            await sut.SaveCommand.ExecuteAsync(null);

            Assert.True(closedResult);
            mockDialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
            mockExport.Verify(s => s.ExportToFileAsync(sut.FilePath, It.IsAny<byte[]>()), Times.Once);
        }
        finally
        {
            if (File.Exists(tempPng)) File.Delete(tempPng);
        }
    }

    [Fact]
    public async Task SaveCommand_WhenFileExists_AndUserDeclines_AbortsSaveWithoutClosing()
    {
        var (sut, mockExport, mockDialog, _) = CreateSut();
        var tempPng = Path.Combine(Path.GetTempPath(), $"TestExport_{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(tempPng, [1, 2, 3]);
        try
        {
            sut.SaveDirectory = Path.GetDirectoryName(tempPng)!;
            sut.FileName = Path.GetFileNameWithoutExtension(tempPng);
            sut.SelectedFormat = ImageExportFormat.Png;

            // User declines overwrite
            mockDialog
                .Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(false);

            bool? closedResult = null;
            sut.RequestClose = res => closedResult = res;

            await sut.SaveCommand.ExecuteAsync(null);

            Assert.Null(closedResult);
            mockDialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
            mockExport.Verify(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()), Times.Never);
            Assert.Equal("Save cancelled.", sut.StatusMessage);
        }
        finally
        {
            if (File.Exists(tempPng)) File.Delete(tempPng);
        }
    }

    [Fact]
    public async Task BrowseFolderCommand_UpdatesSaveDirectory()
    {
        var (sut, _, mockDialog, _) = CreateSut();
        mockDialog
            .Setup(d => d.ShowOpenFolderDialogAsync("Select Save Folder", sut.SaveDirectory))
            .ReturnsAsync(@"C:\CustomExports");

        await sut.BrowseFolderCommand.ExecuteAsync(null);

        Assert.Equal(@"C:\CustomExports", sut.SaveDirectory);
        Assert.StartsWith(@"C:\CustomExports", sut.FilePath);
    }

    [Fact]
    public void CancelCommand_ClosesDialogWithFalse()
    {
        var (sut, _, _, _) = CreateSut();
        bool? closedResult = null;
        sut.RequestClose = res => closedResult = res;

        sut.CancelCommand.Execute(null);

        Assert.False(closedResult);
    }

    [Fact]
    public void CustomSize_CalculateOutputDimensions_ReturnsScaleOneAndExactDimensions()
    {
        var (sut, _, _, _) = CreateSut(company: "  MITSUBISHI UFJ FINANCIAL GROUP   ");
        sut.SelectedSizeMode = ChartExportSizeMode.Custom;
        sut.LockAspectRatio = false;
        sut.CustomWidth = 800;
        sut.CustomHeight = 483;

        var (width, height, scale) = sut.CalculateOutputDimensions();

        Assert.Equal(800, width);
        Assert.Equal(483, height);
        Assert.Equal(1.0f, scale);
        Assert.Equal("MITSUBISHI UFJ FINANCIAL GROUP", sut.CompanyName);
    }

    [Fact]
    public async Task SaveCommand_WithIncludeCrosshair_PassesCrosshairAnchorAndScaleOneForCustom()
    {
        var candles = new List<CoreCandleData>();
        for (int i = 0; i < 10; i++)
        {
            candles.Add(new CoreCandleData(DateTime.Today.AddDays(i), 100m, 110m, 90m, 105m, 1000));
        }

        var snapshot = new ChartDataSnapshot(candles: candles, startIndex: 0, count: 10);
        var layout = ChartLayoutService.CreateLayout(new Rect(0, 0, 1280, 720), ChartType.Candlestick);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 1280, 720);
        var themeManager = new ThemeManager();
        var config = new CandlestickRenderConfig(
            ThemeManager: themeManager, ChartType: ChartType.Candlestick, CurrentPrice: 105.0,
            BullishColor: IndicatorColor.FromRgb(0, 200, 0), BearishColor: IndicatorColor.FromRgb(200, 0, 0),
            NeutralColor: IndicatorColor.FromRgb(128, 128, 128),
            ReversalLabelColor: new NamedColor("Green", "#00FF00"), PriceLabelColor: new NamedColor("White", "#FFFFFF"),
            VisibleStartIndex: 0, VisibleCandleCount: 10, Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false, ShowGhostProjections: false, GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: false, RenderScaling: 1.0, IsSubWindowVisible: false, InvertOscillator: false,
            DefaultDrawingThickness: 1.0, CrosshairLabelVisible: false, MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null, MultiWaveBearishColor: null);

        ChartImageExportOptions? capturedOptions = null;
        var mockExport = new Mock<IChartImageExportService>();
        mockExport
            .Setup(s => s.RenderChartImageAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
                It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>()))
            .Callback<ChartDataSnapshot, ChartLayoutContext, ICoordinateTransform, ChartImageExportOptions, IThemeManager, ChartObjectManager, IChartRenderer, IChartRenderConfig, ChartType, RulerRenderer, ChartImageMetadata>(
                (_, _, _, opt, _, _, _, _, _, _, _) => capturedOptions = opt)
            .ReturnsAsync(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        mockExport.Setup(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>())).ReturnsAsync(true);

        var anchor = new ExportCrosshairAnchor(candles[5].Timestamp, 103m, 5, 0.55, 0.45);
        var sut = new ExportChartImageDialogViewModel(
            snapshot, layout, transform, new ChartObjectManager(), new CandleStickRenderer(), config,
            ChartType.Candlestick, new RulerRenderer(), themeManager, mockExport.Object,
            new Mock<IDialogService>().Object, new Mock<ITemplateService>().Object,
            "8306-T", "MUFG ", "Daily", null, null, anchor);
        sut.SaveDirectory = Path.GetTempPath();
        sut.FileName = $"TestExport_{Guid.NewGuid():N}";
        sut.SelectedSizeMode = ChartExportSizeMode.Custom;
        sut.LockAspectRatio = false;
        sut.CustomWidth = 800;
        sut.CustomHeight = 483;
        sut.IncludeCrosshair = true;
        sut.RequestClose = _ => { };

        await sut.SaveCommand.ExecuteAsync(null);

        Assert.NotNull(capturedOptions);
        Assert.Equal(1.0f, capturedOptions!.Scale);
        Assert.Equal(800, capturedOptions.CustomWidth);
        Assert.Equal(483, capturedOptions.CustomHeight);
        Assert.Equal(anchor, capturedOptions.CrosshairAnchor);
    }

    [Fact]
    public void ChangingFormat_ToWebp_DisablesCanEmbedFileMetadataWhilePreservingToggle()
    {
        var (sut, _, _, _) = CreateSut();
        Assert.True(sut.EmbedFileMetadata);
        Assert.True(sut.CanEmbedFileMetadata);

        sut.SelectedFormat = ImageExportFormat.Webp;

        Assert.False(sut.CanEmbedFileMetadata);
        Assert.True(sut.EmbedFileMetadata);

        sut.SelectedFormat = ImageExportFormat.Jpeg;

        Assert.True(sut.CanEmbedFileMetadata);
        Assert.True(sut.EmbedFileMetadata);
    }

    [Fact]
    public void Quality_OutOfRangeValues_ClampsToBounds()
    {
        var (sut, _, _, _) = CreateSut();

        sut.Quality = 5;
        Assert.Equal(10, sut.Quality);

        sut.Quality = 150;
        Assert.Equal(100, sut.Quality);

        sut.Quality = 72;
        Assert.Equal(72, sut.Quality);
    }

    private static ExportChartImageDialogViewModel CreatePersistenceSut(
        IChartSettingsManager settingsManager,
        IDataStorageState? dataStorageState = null,
        Mock<IChartImageExportService>? mockExportOverride = null,
        ITemplateService? templateService = null)
    {
        var candles = new List<CoreCandleData>();
        for (int i = 0; i < 10; i++)
        {
            candles.Add(new CoreCandleData(DateTime.Today.AddDays(i), 100m, 110m, 90m, 105m, 1000));
        }

        var snapshot = new ChartDataSnapshot(candles: candles, startIndex: 0, count: 10);
        var layout = ChartLayoutService.CreateLayout(new Rect(0, 0, 800, 600), ChartType.Candlestick);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 600);
        var themeManager = new ThemeManager();
        var config = new CandlestickRenderConfig(
            ThemeManager: themeManager, ChartType: ChartType.Candlestick, CurrentPrice: 105.0,
            BullishColor: IndicatorColor.FromRgb(0, 200, 0), BearishColor: IndicatorColor.FromRgb(200, 0, 0),
            NeutralColor: IndicatorColor.FromRgb(128, 128, 128),
            ReversalLabelColor: new NamedColor("Green", "#00FF00"), PriceLabelColor: new NamedColor("White", "#FFFFFF"),
            VisibleStartIndex: 0, VisibleCandleCount: 10, Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false, ShowGhostProjections: false, GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: false, RenderScaling: 1.0, IsSubWindowVisible: false, InvertOscillator: false,
            DefaultDrawingThickness: 1.0, CrosshairLabelVisible: false, MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null, MultiWaveBearishColor: null);

        var exportMock = mockExportOverride ?? new Mock<IChartImageExportService>();
        if (mockExportOverride == null)
        {
            exportMock
                .Setup(s => s.RenderChartImageAsync(
                    It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                    It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
                    It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                    It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>()))
                .ReturnsAsync(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
            exportMock.Setup(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>())).ReturnsAsync(true);
        }

        return new ExportChartImageDialogViewModel(
            snapshot, layout, transform, new ChartObjectManager(), new CandleStickRenderer(), config,
            ChartType.Candlestick, new RulerRenderer(), themeManager, exportMock.Object,
            new Mock<IDialogService>().Object, templateService ?? new Mock<ITemplateService>().Object,
            "8306-T", "MUFG", "Daily", null, null, null, settingsManager, dataStorageState);
    }

    [Fact]
    public async Task SaveCommand_PersistsPreferencesAndRestoresOnNextOpen_IncludingCustomThemeAndMissingDirFallback()
    {
        var settingsManager = new FakeChartSettingsManager();
        var customDir = Path.Combine(Path.GetTempPath(), $"export_pref_dir_{Guid.NewGuid():N}");
        Directory.CreateDirectory(customDir);

        try
        {
            var customTemplate = new ThemeTemplate
            {
                Id = Guid.NewGuid(),
                Name = "Midnight",
                Colors = ThemeColors.Dark with { ChartBackground = IndicatorColor.FromRgb(5, 5, 15) }
            };
            var mockTemplate = new Mock<ITemplateService>();
            mockTemplate
                .Setup(t => t.GetAllAsync<ThemeTemplate>(TemplateType.Theme))
                .ReturnsAsync(new List<ThemeTemplate> { customTemplate });

            var first = CreatePersistenceSut(settingsManager, templateService: mockTemplate.Object);
            await first.InitializeAsync();
            first.SaveDirectory = customDir;
            first.FileName = $"TestExport_{Guid.NewGuid():N}";
            first.SelectedFormat = ImageExportFormat.Jpeg;
            first.SelectedSizeMode = ChartExportSizeMode.Preset1920x1080;
            first.Quality = 78;
            first.SelectedTheme = first.AvailableThemes.First(t => t.Name == "Midnight");
            first.IncludeCrosshair = true;
            first.RequestClose = _ => { };

            await first.SaveCommand.ExecuteAsync(null);
            Assert.Equal(1, settingsManager.UpdateCount);

            var second = CreatePersistenceSut(settingsManager, templateService: mockTemplate.Object);
            await second.InitializeAsync();
            Assert.Equal(customDir, second.SaveDirectory);
            Assert.Equal(ImageExportFormat.Jpeg, second.SelectedFormat);
            Assert.Equal(ChartExportSizeMode.Preset1920x1080, second.SelectedSizeMode);
            Assert.Equal(78, second.Quality);
            Assert.True(second.IncludeCrosshair);
            Assert.Equal("Midnight", second.SelectedTheme?.Name);

            second.SelectedFormat = ImageExportFormat.Webp;
            second.RequestClose = _ => { };
            second.CancelCommand.Execute(null);
            Assert.Equal(1, settingsManager.UpdateCount);

            Directory.Delete(customDir, recursive: true);
            var third = CreatePersistenceSut(settingsManager, templateService: mockTemplate.Object);
            Assert.NotEqual(customDir, third.SaveDirectory);
            Assert.False(string.IsNullOrWhiteSpace(third.SaveDirectory));
        }
        finally
        {
            if (Directory.Exists(customDir)) Directory.Delete(customDir, recursive: true);
        }
    }

    [Fact]
    public async Task SaveCommand_WhenStorageReadOnly_SkipsSettingsWriteAndStillClosesTrue()
    {
        var settingsManager = new FakeChartSettingsManager();
        var readOnlyState = new DataStorageState(
            new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, Path.GetTempPath(), "read-only"));

        var sut = CreatePersistenceSut(settingsManager, readOnlyState);
        sut.SaveDirectory = Path.GetTempPath();
        sut.FileName = $"ReadOnlyExport_{Guid.NewGuid():N}";
        bool? closedResult = null;
        sut.RequestClose = res => closedResult = res;

        await sut.SaveCommand.ExecuteAsync(null);

        Assert.True(closedResult);
        Assert.Equal(0, settingsManager.UpdateCount);
        Assert.DoesNotContain("Error", sut.StatusMessage);
    }

    [Fact]
    public async Task SaveCommand_WhenSettingsUpdateThrows_LogsWarningAndStillClosesTrue()
    {
        var failingSettings = new Mock<IChartSettingsManager>();
        failingSettings.Setup(s => s.Current).Returns(new GlobalChartSettings());
        failingSettings.Setup(s => s.UpdateAsync(It.IsAny<GlobalChartSettings>()))
            .ThrowsAsync(new UnauthorizedAccessException("Access denied"));

        var sut = CreatePersistenceSut(failingSettings.Object);
        sut.SaveDirectory = Path.GetTempPath();
        sut.FileName = $"ThrowExport_{Guid.NewGuid():N}";
        bool? closedResult = null;
        sut.RequestClose = res => closedResult = res;

        await sut.SaveCommand.ExecuteAsync(null);

        Assert.True(closedResult);
        failingSettings.Verify(s => s.UpdateAsync(It.IsAny<GlobalChartSettings>()), Times.Once);
    }

    [Fact]
    public async Task InitializeAsync_WhenDisposedDuringTemplateLoad_DoesNotMutateOrRenderPreview()
    {
        var (sut, mockExport, _, mockTemplate) = CreateSut();
        var tcs = new TaskCompletionSource<IReadOnlyList<ThemeTemplate>>(TaskCreationOptions.RunContinuationsAsynchronously);
        mockTemplate
            .Setup(t => t.GetAllAsync<ThemeTemplate>(TemplateType.Theme))
            .Returns(tcs.Task);

        var initTask = sut.InitializeAsync();
        sut.Dispose();

        tcs.SetResult(new List<ThemeTemplate>
        {
            new() { Id = Guid.NewGuid(), Name = "LateTheme", Colors = ThemeColors.Dark }
        });
        await initTask;

        Assert.DoesNotContain(sut.AvailableThemes, t => t.Name == "LateTheme");
        mockExport.Verify(s => s.RenderChartPreviewAsync(
            It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
            It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
            It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
            It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task RequestPreviewUpdate_WhenDisposedWhileRenderInFlight_DiscardsLatePreviewImage()
    {
        var (sut, mockExport, _, _) = CreateSut();
        var renderTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var renderStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        mockExport
            .Setup(s => s.RenderChartPreviewAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
                It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>(), It.IsAny<int>()))
            .Callback(() => renderStarted.TrySetResult(true))
            .Returns(renderTcs.Task);

        var initTask = sut.InitializeAsync();
        await renderStarted.Task;

        sut.Dispose();
        // Minimal valid 1x1 transparent PNG bytes
        byte[] minimalPng =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4, 0x89,
            0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41, 0x54,
            0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00, 0x05, 0x00, 0x01,
            0x0D, 0x0A, 0x2D, 0xB4,
            0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44,
            0xAE, 0x42, 0x60, 0x82
        ];
        renderTcs.SetResult(minimalPng);
        await initTask;

        Assert.Null(sut.PreviewImage);
    }

    [Fact]
    public void CustomRatio100_WidthAndHeightAnchors_ComputeExact100ToRRatios()
    {
        var (sut, _, _, _) = CreateSut();
        sut.SelectedSizeMode = ChartExportSizeMode.Custom;

        Assert.Equal(ChartExportCustomSizingMode.WindowAspectRatio, sut.CustomSizingMode);
        Assert.Equal(ChartExportRatioBaseAxis.Width, sut.SelectedRatioBaseAxis);
        Assert.Equal(50m, sut.CustomAspectRatioPercent);

        // Switch to 100:R mode (default R=50 -> 2:1)
        sut.CustomSizingMode = ChartExportCustomSizingMode.CustomRatio100;
        Assert.False(sut.LockAspectRatio);
        Assert.True(sut.IsCustomRatioMode);
        Assert.True(sut.IsCustomWidthEditable);
        Assert.False(sut.IsCustomHeightEditable);

        sut.CustomWidth = 1000;
        Assert.Equal(500, sut.CustomHeight);
        Assert.False(sut.IsCustomRatioClamped);
        Assert.Equal("1000 × 500 px", sut.OutputDimensionsText);

        // 16:9 (100:56.25) with Width anchor
        sut.CustomAspectRatioPercent = 56.25m;
        sut.CustomWidth = 1920;
        Assert.Equal(1080, sut.CustomHeight);
        Assert.False(sut.IsCustomRatioClamped);

        // Switch anchor to Height (still Width : Height = 100 : R)
        sut.SelectedRatioBaseAxis = ChartExportRatioBaseAxis.Height;
        Assert.False(sut.IsCustomWidthEditable);
        Assert.True(sut.IsCustomHeightEditable);

        sut.CustomHeight = 540;
        Assert.Equal(960, sut.CustomWidth);

        sut.CustomAspectRatioPercent = 50m;
        sut.CustomHeight = 500;
        Assert.Equal(1000, sut.CustomWidth);
        Assert.False(sut.IsCustomRatioClamped);
    }

    [Fact]
    public void CustomRatio100_OutOfBoundsDerivedDimension_SetsAndClearsWarningBadge()
    {
        var (sut, _, _, _) = CreateSut();
        sut.SelectedSizeMode = ChartExportSizeMode.Custom;
        sut.CustomSizingMode = ChartExportCustomSizingMode.CustomRatio100;
        sut.SelectedRatioBaseAxis = ChartExportRatioBaseAxis.Width;
        sut.CustomAspectRatioPercent = 200m;

        sut.CustomWidth = 8000;
        Assert.Equal(8192, sut.CustomHeight);
        Assert.True(sut.IsCustomRatioClamped);
        Assert.NotEmpty(sut.CustomRatioClampedMessage);

        // Returning within bounds clears badge immediately
        sut.CustomWidth = 2000;
        Assert.Equal(4000, sut.CustomHeight);
        Assert.False(sut.IsCustomRatioClamped);
        Assert.Equal(string.Empty, sut.CustomRatioClampedMessage);

        // Out-of-bounds programmatic anchor also normalizes anchor side to [100, 8192]
        sut.CustomAspectRatioPercent = 50m;
        sut.CustomWidth = 50;
        Assert.Equal(100, sut.CustomWidth);
        Assert.Equal(100, sut.CustomHeight);
        Assert.True(sut.IsCustomRatioClamped);
    }

    [Fact]
    public async Task SaveCommand_PersistsAndRestoresCustomRatio100AndLegacyFreeSettings()
    {
        var legacyMock = new Mock<IChartSettingsManager>();
        legacyMock.Setup(m => m.Current).Returns(new GlobalChartSettings
        {
            ExportImageCustomSizingMode = null,
            ExportImageLockAspectRatio = false
        });
        var legacyVm = CreatePersistenceSut(legacyMock.Object);
        Assert.Equal(ChartExportCustomSizingMode.Free, legacyVm.CustomSizingMode);
        Assert.False(legacyVm.LockAspectRatio);

        var settingsManager = new FakeChartSettingsManager();
        var dir = Path.Combine(Path.GetTempPath(), $"export_ratio_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var first = CreatePersistenceSut(settingsManager);
            first.SaveDirectory = dir;
            first.FileName = $"RatioTest_{Guid.NewGuid():N}";
            first.SelectedSizeMode = ChartExportSizeMode.Custom;
            first.CustomSizingMode = ChartExportCustomSizingMode.CustomRatio100;
            first.SelectedRatioBaseAxis = ChartExportRatioBaseAxis.Height;
            first.CustomAspectRatioPercent = 56.25m;
            first.CustomHeight = 1080;
            first.RequestClose = _ => { };

            await first.SaveCommand.ExecuteAsync(null);

            var second = CreatePersistenceSut(settingsManager);
            Assert.Equal(ChartExportSizeMode.Custom, second.SelectedSizeMode);
            Assert.Equal(ChartExportCustomSizingMode.CustomRatio100, second.CustomSizingMode);
            Assert.Equal(ChartExportRatioBaseAxis.Height, second.SelectedRatioBaseAxis);
            Assert.Equal(56.25m, second.CustomAspectRatioPercent);
            Assert.Equal(1920, second.CustomWidth);
            Assert.Equal(1080, second.CustomHeight);
            Assert.False(second.LockAspectRatio);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task InitializeAsync_AwaitsEnsureLoadedAsync_AndPreservesEarlyUserEditsIncludingExportExtension()
    {
        var loadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = new GlobalChartSettings();
        var loadedFromDisk = new GlobalChartSettings
        {
            ExportImageFormat = ImageExportFormat.Webp,
            ExportExtension = new ChartExportExtensionSettings
            {
                UseTransparentBackground = true,
                DefaultNormalizationBars = 90
            }
        };

        var settingsMock = new Mock<IChartSettingsManager>();
        settingsMock.Setup(m => m.Current).Returns(() => current);
        settingsMock.Setup(m => m.EnsureLoadedAsync()).Returns(() =>
        {
            current = loadedFromDisk;
            return loadGate.Task;
        });

        // Case A: no user edits during async load -> hydrated from loaded settings (including UseTransparentBackground).
        var uneditedVm = CreatePersistenceSut(settingsMock.Object);
        var uneditedInitTask = uneditedVm.InitializeAsync();
        loadGate.SetResult();
        await uneditedInitTask;

        Assert.Equal(ImageExportFormat.Webp, uneditedVm.SelectedFormat);
        Assert.Equal(90, uneditedVm.ExportExtension?.DefaultNormalizationBars);
        Assert.True(uneditedVm.UseTransparentBackground);

        // Case B: user edits properties (including ExportExtension and UseTransparentBackground) while EnsureLoadedAsync is pending -> edits win.
        var pendingGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        current = new GlobalChartSettings();
        settingsMock.Setup(m => m.EnsureLoadedAsync()).Returns(() =>
        {
            current = loadedFromDisk;
            return pendingGate.Task;
        });

        var editedVm = CreatePersistenceSut(settingsMock.Object);
        var editedInitTask = editedVm.InitializeAsync();
        editedVm.UseTransparentBackground = false;
        editedVm.SelectedFormat = ImageExportFormat.Jpeg;
        editedVm.ExportExtension = new ChartExportExtensionSettings
        {
            UseTransparentBackground = false,
            DefaultNormalizationBars = 120
        };

        pendingGate.SetResult();
        await editedInitTask;

        Assert.Equal(ImageExportFormat.Jpeg, editedVm.SelectedFormat);
        Assert.False(editedVm.UseTransparentBackground);
        Assert.False(editedVm.ExportExtension?.UseTransparentBackground);
        Assert.Equal(120, editedVm.ExportExtension?.DefaultNormalizationBars);
    }

    [Fact]
    public async Task MissingSavedDirectory_ShowsFallbackNotice_AndClearsOnUserDirectoryEdit()
    {
        string missingDir = Path.Combine(Path.GetTempPath(), $"missing_export_dir_{Guid.NewGuid():N}");
        var settingsManager = new FakeChartSettingsManager();
        await settingsManager.UpdateAsync(new GlobalChartSettings
        {
            ExportImageDirectory = missingDir
        });

        var sut = CreatePersistenceSut(settingsManager);

        Assert.True(sut.IsSaveDirectoryFallbackNoticeVisible);
        Assert.Contains(missingDir, sut.SaveDirectoryFallbackNotice, StringComparison.Ordinal);
        Assert.NotEqual(missingDir, sut.SaveDirectory);

        await sut.InitializeAsync();
        Assert.True(sut.IsSaveDirectoryFallbackNoticeVisible);

        sut.SaveDirectory = Path.GetTempPath();
        Assert.False(sut.IsSaveDirectoryFallbackNoticeVisible);
        Assert.Equal(string.Empty, sut.SaveDirectoryFallbackNotice);
    }

    [Fact]
    public async Task ReadOnlyStorage_ShowsReadOnlyPreferencesNotice_FromConstructionAndAfterInitialize()
    {
        var readOnlyState = new DataStorageState(
            new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, Path.GetTempPath(), "read-only"));

        var readOnlyVm = CreatePersistenceSut(new FakeChartSettingsManager(), readOnlyState);
        Assert.True(readOnlyVm.IsReadOnlyPreferencesNoticeVisible);
        Assert.False(string.IsNullOrWhiteSpace(readOnlyVm.ReadOnlyPreferencesNotice));

        await readOnlyVm.InitializeAsync();
        Assert.True(readOnlyVm.IsReadOnlyPreferencesNoticeVisible);

        var writableState = new DataStorageState(
            new DataStorageStatus(true, DataStorageReadOnlyReason.None, Path.GetTempPath(), null));
        var writableVm = CreatePersistenceSut(new FakeChartSettingsManager(), writableState);
        Assert.False(writableVm.IsReadOnlyPreferencesNoticeVisible);
        Assert.Equal(string.Empty, writableVm.ReadOnlyPreferencesNotice);
    }

    [Fact]
    public async Task SaveCommand_PersistsExportExtensionViaEnsureLoadedAsync_WhileCancelNeverWrites()
    {
        var settingsManager = new FakeChartSettingsManager();
        var dir = Path.Combine(Path.GetTempPath(), $"export_ext_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);

        try
        {
            var first = CreatePersistenceSut(settingsManager);
            await first.InitializeAsync();
            first.SaveDirectory = dir;
            first.FileName = $"ExportExt_{Guid.NewGuid():N}";
            first.ExportExtension = new ChartExportExtensionSettings
            {
                UseTransparentBackground = true,
                DefaultNormalizationBars = 45
            };
            first.RequestClose = _ => { };

            await first.SaveCommand.ExecuteAsync(null);
            Assert.Equal(1, settingsManager.UpdateCount);
            Assert.True(settingsManager.Current.ExportExtension?.UseTransparentBackground);
            Assert.Equal(45, settingsManager.Current.ExportExtension?.DefaultNormalizationBars);

            var second = CreatePersistenceSut(settingsManager);
            await second.InitializeAsync();
            Assert.True(second.ExportExtension?.UseTransparentBackground);
            Assert.Equal(45, second.ExportExtension?.DefaultNormalizationBars);

            second.ExportExtension = new ChartExportExtensionSettings
            {
                UseTransparentBackground = false,
                DefaultNormalizationBars = 150
            };
            second.RequestClose = _ => { };
            second.CancelCommand.Execute(null);
            Assert.Equal(1, settingsManager.UpdateCount);

            var ensureLoadedMock = new Mock<IChartSettingsManager>();
            var mockCurrent = new GlobalChartSettings();
            ensureLoadedMock.Setup(m => m.Current).Returns(() => mockCurrent);
            ensureLoadedMock.Setup(m => m.EnsureLoadedAsync()).Returns(Task.CompletedTask);
            ensureLoadedMock.Setup(m => m.UpdateAsync(It.IsAny<GlobalChartSettings>()))
                .Callback<GlobalChartSettings>(updated => mockCurrent = updated)
                .Returns(Task.CompletedTask);

            var third = CreatePersistenceSut(ensureLoadedMock.Object);
            third.SaveDirectory = dir;
            third.FileName = $"ExportExtMock_{Guid.NewGuid():N}";
            third.ExportExtension = new ChartExportExtensionSettings
            {
                UseTransparentBackground = true,
                DefaultNormalizationBars = 30
            };
            third.RequestClose = _ => { };

            await third.SaveCommand.ExecuteAsync(null);
            ensureLoadedMock.Verify(m => m.EnsureLoadedAsync(), Times.AtLeastOnce);
            ensureLoadedMock.Verify(m => m.UpdateAsync(
                It.Is<GlobalChartSettings>(s => s.ExportExtension != null && s.ExportExtension.UseTransparentBackground == true && s.ExportExtension.DefaultNormalizationBars == 30)),
                Times.Once);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void TransparentBackground_DisabledForJpegAndEnabledForPngAndWebp()
    {
        var (sut, _, _, _) = CreateSut();
        using (sut)
        {
            sut.SelectedFormat = ImageExportFormat.Png;
            Assert.True(sut.CanUseTransparentBackground);

            sut.UseTransparentBackground = true;
            sut.SelectedFormat = ImageExportFormat.Jpeg;
            Assert.False(sut.CanUseTransparentBackground);

            sut.SelectedFormat = ImageExportFormat.Webp;
            Assert.True(sut.CanUseTransparentBackground);
        }
    }

    private const string JpegRefusalKey = "Dialog_ExportChartImage_JpegTransparencyRefused";
    private static string ExpectedJpegRefusal => LocalizationManager.Instance.TryGet(JpegRefusalKey, out var message)
        ? message : "JPEG does not support a transparent background. Select PNG or WebP.";

    [Theory]
    [InlineData(ChartExportTargetMode.FullChart, false)]
    [InlineData(ChartExportTargetMode.FullChart, true)]
    [InlineData(ChartExportTargetMode.SelectedIndicator, false)]
    [InlineData(ChartExportTargetMode.SelectedIndicator, true)]
    [InlineData(ChartExportTargetMode.AllActiveIndicators, false)]
    [InlineData(ChartExportTargetMode.AllActiveIndicators, true)]
    public async Task SaveCommand_JpegWithTransparentChecked_RefusesBeforeRender(
        ChartExportTargetMode mode, bool typed)
    {
        using var work = Tests.Services.ChartImageExportServiceTests.Ir03Directory.Create($"jpeg_{mode}_{typed}");
        var settings = new FakeChartSettingsManager();
        var dialog = new Mock<IDialogService>();
        var indicators = new Mock<IIndicatorImageExportService>();
        var (vm, export) = CreateIr03SaveSut(settings, dialog.Object, withIndicator: true, indicatorOverride: indicators);
        using var sut = vm;
        sut.SaveDirectory = work.DirectoryPath;
        sut.FileName = "requested";
        sut.SelectedTargetMode = mode;
        sut.ExportUsingCurrentChartType = typed;
        sut.SelectedFormat = ImageExportFormat.Png;
        sut.UseTransparentBackground = true;
        sut.SelectedFormat = ImageExportFormat.Jpeg;
        bool closed = false;
        sut.RequestClose = _ => closed = true;
        string reason = ExpectedJpegRefusal;
        Assert.Contains("JPEG", reason);
        Assert.NotEqual(reason, sut.DisplayStatusMessage);
        bool notified = false;
        sut.PropertyChanged += (_, e) => notified |= e.PropertyName == nameof(sut.DisplayStatusMessage);
        var generatedAt = DateTime.Now;
        var paths = mode == ChartExportTargetMode.AllActiveIndicators
            ? ChartExportFileNameGenerator.ResolveGuiUniqueFileNames(sut.AvailableIndicators.Select(ind =>
                ChartExportFileNameGenerator.GenerateStandaloneIndicatorFileName(
                    sut.Symbol, sut.CompanyName, ind.DisplayName, generatedAt, sut.SelectedFormat)).ToArray())
                .Select(name => Path.Combine(sut.SaveDirectory, name)).ToArray()
            : new[] { sut.FilePath };
        Assert.NotEmpty(paths);
        Assert.Empty(Directory.GetFileSystemEntries(work.DirectoryPath));
        await sut.SaveCommand.ExecuteAsync(null);
        Assert.True(notified);
        Assert.Equal(reason, sut.DisplayStatusMessage);
        Assert.Empty(Directory.GetFileSystemEntries(work.DirectoryPath));

        using var bitmap = new SkiaSharp.SKBitmap(1, 1);
        using var jpeg = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
        var bytes = jpeg.ToArray();
        foreach (var path in paths)
            File.WriteAllBytes(path, bytes);
        var modified = paths.ToDictionary(path => path, File.GetLastWriteTimeUtc);
        await sut.SaveCommand.ExecuteAsync(null);
        Assert.Equal(reason, sut.DisplayStatusMessage);
        Assert.Equal(paths.Order(StringComparer.Ordinal), Directory.GetFileSystemEntries(work.DirectoryPath).Order(StringComparer.Ordinal));
        foreach (var path in paths)
        {
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(modified[path], File.GetLastWriteTimeUtc(path));
        }
        Assert.False(closed);
        Assert.False(sut.IsExporting);
        Assert.Equal(0, settings.UpdateCount);
        dialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.DoesNotContain(export.Invocations, i => i.Method.Name is
            nameof(IChartImageExportService.RenderChartImageAsync) or nameof(IChartImageExportService.ExportToFileAsync));
        Assert.DoesNotContain(indicators.Invocations, i =>
            i.Method.Name == nameof(IIndicatorImageExportService.ExportIndicatorsToDirectoryAsync));
        indicators.Verify(s => s.RenderSingleIndicatorImageAsync(
            It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
            It.IsAny<CoreIndicatorSettings>(), It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(),
            It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(), It.IsAny<ChartImageMetadata>(),
            null, It.IsAny<CancellationToken>()), Times.Never);

        sut.StatusMessage = "Preview failed";
        Assert.Equal(reason, sut.DisplayStatusMessage);
        sut.SelectedFormat = ImageExportFormat.Webp;
        Assert.NotEqual(reason, sut.DisplayStatusMessage);
        Assert.True(sut.UseTransparentBackground);
    }

    [Theory]
    [InlineData(ImageExportFormat.Png, false)]
    [InlineData(ImageExportFormat.Png, true)]
    [InlineData(ImageExportFormat.Webp, false)]
    [InlineData(ImageExportFormat.Webp, true)]
    [InlineData(ImageExportFormat.Jpeg, false)]
    public async Task SaveCommand_AfterRefusal_SavesCompatibleOptions(ImageExportFormat format, bool transparent)
    {
        var (vm, export, _, _) = CreateSut();
        using var sut = vm;
        sut.SaveDirectory = Path.GetTempPath();
        sut.FileName = Guid.NewGuid().ToString("N");
        sut.UseTransparentBackground = true;
        sut.SelectedFormat = ImageExportFormat.Jpeg;
        await sut.SaveCommand.ExecuteAsync(null);
        Assert.Equal(ExpectedJpegRefusal, sut.DisplayStatusMessage);
        sut.SelectedFormat = ImageExportFormat.Png;
        sut.UseTransparentBackground = transparent;
        sut.SelectedFormat = format;
        sut.ExportUsingCurrentChartType = format == ImageExportFormat.Jpeg;
        await sut.SaveCommand.ExecuteAsync(null);
        export.Verify(s => s.RenderChartImageAsync(
            It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
            It.Is<ChartImageExportOptions>(o => o.Format == format && o.UseTransparentBackground == transparent),
            It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(), It.IsAny<IChartRenderer>(),
            It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(), It.IsAny<RulerRenderer>(),
            It.IsAny<ChartImageMetadata>()), Times.Once);
        export.Verify(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()), Times.Once);
    }

    [Fact]
    public async Task RestoredTransparentJpeg_RefusesBeforeDestinationAndSurvivesPreviewFailure()
    {
        var settings = new FakeChartSettingsManager();
        await settings.UpdateAsync(new GlobalChartSettings
        {
            ExportImageFormat = ImageExportFormat.Jpeg,
            ExportExtension = new ChartExportExtensionSettings { UseTransparentBackground = true }
        });
        using var sut = CreatePersistenceSut(settings);
        await sut.InitializeAsync();
        Assert.True(sut.UseTransparentBackground);
        Assert.Equal(ImageExportFormat.Jpeg, sut.SelectedFormat);
        sut.FileName = "../escape";
        await sut.SaveCommand.ExecuteAsync(null);
        Assert.Equal(ExpectedJpegRefusal, sut.DisplayStatusMessage);
        sut.IncludeVisualHeader = !sut.IncludeVisualHeader;
        await WaitForPreviewIdleAsync(sut);
        Assert.True(sut.HasPreviewError);
        Assert.Equal(ExpectedJpegRefusal, sut.DisplayStatusMessage);
        Assert.Equal(1, settings.UpdateCount);
    }

    [Fact]
    public async Task SaveCommand_TransparentJpegWithoutLocaleKey_ShowsEnglishReason()
    {
        using var work = Tests.Services.ChartImageExportServiceTests.Ir03Directory.Create("missing_locale");
        var locale = LocalizationManager.Instance;
        var previous = locale.CurrentLanguage;
        var (vm, _, _, _) = CreateSut();
        using var sut = vm;
        sut.UseTransparentBackground = true;
        sut.SelectedFormat = ImageExportFormat.Jpeg;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(work.DirectoryPath, "zz.json"), "{}");
            locale.Initialize("zz", work.DirectoryPath);
            Assert.False(locale.ContainsKey(JpegRefusalKey));
            await sut.SaveCommand.ExecuteAsync(null);
            Assert.Equal("JPEG does not support a transparent background. Select PNG or WebP.", sut.DisplayStatusMessage);
        }
        finally
        {
            locale.Initialize(previous);
        }
    }

    // The sealed scene builder has no injectable pause before conversion. Keep the
    // private gate lookup here so no test hook is needed in the production API.
    private static SemaphoreSlim GetPreparationGate(ExportChartImageDialogViewModel dialog)
    {
        var field = typeof(ExportChartImageDialogViewModel).GetField("_prepareGate",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<SemaphoreSlim>(field.GetValue(dialog));
    }

    [Fact]
    public async Task SaveCommand_TransparencyEnabledWhilePreparing_RefusesBeforeOverwritePrompt()
    {
        using var work = Tests.Services.ChartImageExportServiceTests.Ir03Directory.Create("jpeg_prepare");
        using var owner = new StockAnalyzer.Avalonia.ViewModels.ChartViewModel();
        using var budget = new ResourceBudgetCoordinator();
        var source = Tests.Services.SingleChartSceneBuilderTests.Create(owner, budget);
        var (vm, _, dialog, _) = CreateSut(switchable: true, singleSource: source);
        using var sut = vm;
        var gate = GetPreparationGate(sut);
        Assert.True(await gate.WaitAsync(ExportWaitTimeout));
        Task saving;
        try
        {
            sut.SaveDirectory = work.DirectoryPath;
            sut.FileName = "converted";
            sut.SelectedFormat = ImageExportFormat.Jpeg;
            sut.SelectedChartTypeOption = sut.AvailableChartTypes.Single(t => t.Value == ChartType.HeikinAshi);
            File.WriteAllBytes(sut.FilePath, Array.Empty<byte>());
            saving = sut.SaveCommand.ExecuteAsync(null);
            Assert.False(saving.IsCompleted);
            sut.UseTransparentBackground = true;
        }
        finally
        {
            gate.Release();
        }
        await saving;
        Assert.Equal(ExpectedJpegRefusal, sut.DisplayStatusMessage);
        dialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.False(sut.IsExporting);
        Assert.True(sut.CanSelectChartType);
        Assert.Empty(File.ReadAllBytes(sut.FilePath));
    }

    [Fact]
    public async Task SaveCommand_TransparencyEnabledWhileConfirmingOverwrite_RefusesBeforeRender()
    {
        using var work = Tests.Services.ChartImageExportServiceTests.Ir03Directory.Create("jpeg_confirm");
        var (vm, export, dialog, _) = CreateSut();
        using var sut = vm;
        sut.SaveDirectory = work.DirectoryPath;
        sut.FileName = "existing";
        sut.SelectedFormat = ImageExportFormat.Jpeg;
        File.WriteAllBytes(sut.FilePath, Array.Empty<byte>());
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).Returns(confirmation.Task);
        var saving = sut.SaveCommand.ExecuteAsync(null);
        dialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        sut.UseTransparentBackground = true;
        confirmation.SetResult(true);
        await saving;
        Assert.Equal(ExpectedJpegRefusal, sut.DisplayStatusMessage);
        Assert.False(sut.IsExporting);
        Assert.DoesNotContain(export.Invocations, i => i.Method.Name is
            nameof(IChartImageExportService.RenderChartImageAsync) or nameof(IChartImageExportService.ExportToFileAsync));
        Assert.Empty(File.ReadAllBytes(sut.FilePath));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SaveCommand_TransparencyEnabledDuringJpegRender_StopsBeforeWrite(
        bool changeLanguage, bool replaceWithSameText)
    {
        using var work = Tests.Services.ChartImageExportServiceTests.Ir03Directory.Create("late_jpeg");
        var settings = new FakeChartSettingsManager();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (vm, export) = CreateIr03SaveSut(settings, Mock.Of<IDialogService>(), beforeRender: () => gate.Task);
        using var sut = vm;
        sut.SaveDirectory = work.DirectoryPath;
        sut.FileName = "late";
        sut.SelectedFormat = ImageExportFormat.Jpeg;
        var locale = LocalizationManager.Instance;
        var previous = locale.CurrentLanguage;
        try
        {
            var saving = sut.SaveCommand.ExecuteAsync(null);
            Assert.True(sut.IsExporting);
            var initialStatus = sut.StatusMessage;
            Assert.NotEmpty(initialStatus);
            if (changeLanguage)
            {
                locale.Initialize(previous == "ja" ? "en" : "ja");
                Assert.NotEqual(initialStatus, locale.Get("Dialog_ExportChartImage_Exporting"));
            }
            if (replaceWithSameText)
                sut.StatusMessage = initialStatus;
            sut.UseTransparentBackground = true;
            gate.SetResult();
            await saving;
            Assert.False(sut.IsExporting);
            Assert.Equal(ExpectedJpegRefusal, sut.DisplayStatusMessage);
            export.Verify(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()), Times.Never);
            Assert.Equal(0, settings.UpdateCount);
            sut.UseTransparentBackground = false;
            Assert.Equal(replaceWithSameText ? initialStatus : string.Empty, sut.DisplayStatusMessage);
        }
        finally
        {
            gate.TrySetCanceled();
            if (changeLanguage)
                locale.Initialize(previous);
        }
    }

    [Fact]
    public async Task SaveCommand_PersistsAndRestoresExportExtensionSettings_AndRespectsReadOnlyDataStorage()
    {
        var settingsManager = new FakeChartSettingsManager();
        var dir = Path.Combine(Path.GetTempPath(), $"vm_ext_persist_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using (var first = CreatePersistenceSut(settingsManager))
            {
                first.SaveDirectory = dir;
                first.FileName = $"ExtPersist_{Guid.NewGuid():N}";
                first.SelectedFormat = ImageExportFormat.Png;
                first.UseTransparentBackground = true;
                first.RequestClose = _ => { };

                await first.SaveCommand.ExecuteAsync(null);
            }

            Assert.NotNull(settingsManager.Current.ExportExtension);
            Assert.True(settingsManager.Current.ExportExtension!.UseTransparentBackground);
            Assert.Equal(ChartExportTargetMode.FullChart, settingsManager.Current.ExportExtension.TargetMode);

            using (var second = CreatePersistenceSut(settingsManager))
            {
                Assert.True(second.UseTransparentBackground);
                Assert.Equal(ChartExportTargetMode.FullChart, second.SelectedTargetMode);
            }

            // Verify read-only data storage suppresses UpdateAsync while still completing save
            var mockReadOnlySettings = new Mock<IChartSettingsManager>();
            mockReadOnlySettings.Setup(m => m.Current).Returns(new GlobalChartSettings());
            var readOnlyState = new DataStorageState(
                new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, Path.GetTempPath(), "read-only"));

            bool closedWithSuccess = false;
            using (var roVm = CreatePersistenceSut(mockReadOnlySettings.Object, readOnlyState))
            {
                roVm.SaveDirectory = dir;
                roVm.FileName = $"ReadOnly_{Guid.NewGuid():N}";
                roVm.UseTransparentBackground = true;
                roVm.RequestClose = ok => closedWithSuccess = ok;

                await roVm.SaveCommand.ExecuteAsync(null);
            }

            Assert.True(closedWithSuccess);
            mockReadOnlySettings.Verify(m => m.UpdateAsync(It.IsAny<GlobalChartSettings>()), Times.Never);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task TargetModeSwitchingAndDispose_CancelsInFlightIndicatorBatchExport()
    {
        var candles = new List<CoreCandleData>();
        for (int i = 0; i < 10; i++)
        {
            candles.Add(new CoreCandleData(DateTime.Today.AddDays(i), 100m, 110m, 90m, 105m, 1000));
        }

        var rsiSetting = new CoreIndicatorSettings
        {
            Id = "rsi_14",
            DisplayName = "RSI(14)",
            TypeEnum = IndicatorType.RSI,
            IsEnabled = true,
            IsOverlay = false
        };

        var snapshot = new ChartDataSnapshot(
            candles: candles,
            indicatorSettings: new List<CoreIndicatorSettings> { rsiSetting },
            startIndex: 0,
            count: 10);

        var layout = ChartLayoutService.CreateLayout(new Rect(0, 0, 800, 600), ChartType.Candlestick, new[] { rsiSetting }, true, true);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 600);
        var themeManager = new ThemeManager();
        var config = new CandlestickRenderConfig(
            ThemeManager: themeManager, ChartType: ChartType.Candlestick, CurrentPrice: 105.0,
            BullishColor: IndicatorColor.FromRgb(0, 200, 0), BearishColor: IndicatorColor.FromRgb(200, 0, 0),
            NeutralColor: IndicatorColor.FromRgb(128, 128, 128),
            ReversalLabelColor: new NamedColor("Green", "#00FF00"), PriceLabelColor: new NamedColor("White", "#FFFFFF"),
            VisibleStartIndex: 0, VisibleCandleCount: 10, Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false, ShowGhostProjections: false, GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: false, RenderScaling: 1.0, IsSubWindowVisible: true, InvertOscillator: false,
            DefaultDrawingThickness: 1.0, CrosshairLabelVisible: false, MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null, MultiWaveBearishColor: null);

        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedCancel = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var mockIndService = new Mock<IIndicatorImageExportService>();
        mockIndService
            .Setup(s => s.ExportIndicatorsToDirectoryAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<IReadOnlyList<CoreIndicatorSettings>>(), It.IsAny<string>(), It.IsAny<ChartImageExportOptions>(),
                It.IsAny<IThemeManager>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                It.IsAny<ChartImageMetadata>(), It.IsAny<CancellationToken>()))
            .Returns(async (ChartDataSnapshot _, ChartLayoutContext _, ICoordinateTransform _, IReadOnlyList<CoreIndicatorSettings> _,
                string _, ChartImageExportOptions _, IThemeManager _, IChartRenderConfig _, ChartType _,
                ChartImageMetadata _, CancellationToken ct) =>
            {
                started.TrySetResult(true);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), ct);
                }
                catch (OperationCanceledException)
                {
                    observedCancel.TrySetResult(true);
                    throw;
                }
                return new IndicatorBatchExportResult(1, 1, 0, Array.Empty<IndicatorExportItemResult>());
            });

        var sut = new ExportChartImageDialogViewModel(
            snapshot, layout, transform, new ChartObjectManager(), new CandleStickRenderer(), config,
            ChartType.Candlestick, new RulerRenderer(), themeManager, new Mock<IChartImageExportService>().Object,
            new Mock<IDialogService>().Object, new Mock<ITemplateService>().Object,
            "7203-T", "Toyota", "Daily", null, null, null, null, null, mockIndService.Object);

        Assert.True(sut.HasActiveIndicators);
        sut.SelectedTargetMode = ChartExportTargetMode.SelectedIndicator;
        Assert.True(sut.IsIndicatorSelectionVisible);
        Assert.True(sut.IsSingleFileSaveMode);

        sut.SelectedTargetMode = ChartExportTargetMode.AllActiveIndicators;
        Assert.False(sut.IsIndicatorSelectionVisible);
        Assert.False(sut.IsSingleFileSaveMode);
        sut.SaveDirectory = Path.GetTempPath();

        var saveTask = sut.SaveCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sut.Dispose();

        Assert.True(await observedCancel.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await saveTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task SaveCommand_PreservesSavedIndicatorYAxisScaleModeAndIndicatorSummary()
    {
        var candles = new List<CoreCandleData>();
        for (int i = 0; i < 10; i++)
        {
            candles.Add(new CoreCandleData(DateTime.Today.AddDays(i), 100m, 110m, 90m, 105m, 1000));
        }

        var smaSetting = new CoreIndicatorSettings
        {
            Id = "sma_20",
            DisplayName = "SMA(20)",
            TypeEnum = IndicatorType.SMA,
            IsEnabled = true,
            IsOverlay = true
        };

        var snapshot = new ChartDataSnapshot(
            candles: candles,
            indicatorSettings: new List<CoreIndicatorSettings> { smaSetting },
            startIndex: 0,
            count: 10);

        var layout = ChartLayoutService.CreateLayout(new Rect(0, 0, 800, 600), ChartType.Candlestick, new[] { smaSetting }, true, true);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 600);
        var themeManager = new ThemeManager();
        var config = new CandlestickRenderConfig(
            ThemeManager: themeManager, ChartType: ChartType.Candlestick, CurrentPrice: 105.0,
            BullishColor: IndicatorColor.FromRgb(0, 200, 0), BearishColor: IndicatorColor.FromRgb(200, 0, 0),
            NeutralColor: IndicatorColor.FromRgb(128, 128, 128),
            ReversalLabelColor: new NamedColor("Green", "#00FF00"), PriceLabelColor: new NamedColor("White", "#FFFFFF"),
            VisibleStartIndex: 0, VisibleCandleCount: 10, Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false, ShowGhostProjections: false, GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: false, RenderScaling: 1.0, IsSubWindowVisible: true, InvertOscillator: false,
            DefaultDrawingThickness: 1.0, CrosshairLabelVisible: false, MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null, MultiWaveBearishColor: null);

        ChartImageExportOptions? capturedOptions = null;
        ChartImageMetadata? capturedMetadata = null;
        var mockIndService = new Mock<IIndicatorImageExportService>();
        mockIndService
            .Setup(s => s.RenderSingleIndicatorImageAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<CoreIndicatorSettings>(), It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(),
                It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(), It.IsAny<ChartImageMetadata>(),
                It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Callback<ChartDataSnapshot, ChartLayoutContext, ICoordinateTransform, CoreIndicatorSettings, ChartImageExportOptions, IThemeManager, IChartRenderConfig, ChartType, ChartImageMetadata, int?, CancellationToken>(
                (_, _, _, _, opts, _, _, _, meta, _, _) =>
                {
                    capturedOptions = opts;
                    capturedMetadata = meta;
                })
            .ReturnsAsync(new byte[] { 0x89, 0x50, 0x4E, 0x47 });

        var mockExport = new Mock<IChartImageExportService>();
        mockExport.Setup(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>())).ReturnsAsync(true);

        var settingsManager = new FakeChartSettingsManager();
        await settingsManager.UpdateAsync(new GlobalChartSettings
        {
            ExportExtension = new ChartExportExtensionSettings
            {
                TargetMode = ChartExportTargetMode.SelectedIndicator,
                IndicatorYAxisScaleMode = "PriceRange"
            }
        });

        var dir = Path.Combine(Path.GetTempPath(), $"vm_scale_mode_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var sut = new ExportChartImageDialogViewModel(
                snapshot, layout, transform, new ChartObjectManager(), new CandleStickRenderer(), config,
                ChartType.Candlestick, new RulerRenderer(), themeManager, mockExport.Object,
                new Mock<IDialogService>().Object, new Mock<ITemplateService>().Object,
                "7203-T", "Toyota", "Daily", null, null, null, settingsManager, null, mockIndService.Object);
            sut.SaveDirectory = dir;
            sut.FileName = "sma_single";
            sut.RequestClose = _ => { };

            await sut.SaveCommand.ExecuteAsync(null);

            Assert.NotNull(capturedOptions);
            Assert.Equal("PriceRange", capturedOptions!.IndicatorYAxisScaleMode);
            Assert.NotNull(capturedMetadata);
            Assert.Equal("SMA(20)", capturedMetadata!.IndicatorsSummary);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("sub/name")]
    [InlineData("sub\\name")]
    public async Task SaveCommand_RejectsInvalidFileNameWithPathTraversal(string invalidFileName)
    {
        var mockExport = new Mock<IChartImageExportService>();
        var settingsManager = new FakeChartSettingsManager();
        using var sut = CreatePersistenceSut(settingsManager, mockExportOverride: mockExport);
        sut.SaveDirectory = Path.GetTempPath();
        sut.FileName = invalidFileName;

        await sut.SaveCommand.ExecuteAsync(null);

        Assert.False(string.IsNullOrWhiteSpace(sut.StatusMessage));
        mockExport.Verify(
            s => s.RenderChartImageAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
                It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>()),
            Times.Never);
        mockExport.Verify(
            s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()),
            Times.Never);
    }
    private static (ExportChartImageDialogViewModel Vm, Mock<IChartImageExportService> Export) CreateIr03SaveSut(
        IChartSettingsManager settings, IDialogService dialog, bool withIndicator = false,
        Func<Task>? beforeRender = null, Func<Task>? afterWrite = null,
        Mock<IIndicatorImageExportService>? indicatorOverride = null)
    {
        var f = StockAnalyzer.Avalonia.Tests.Services.ChartImageExportServiceTests.CreateIr03Fixture(withIndicator);
        var actual = new ChartImageExportService();
        var export = new Mock<IChartImageExportService>();
        export.Setup(s => s.RenderChartImageAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
                It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>()))
            .Returns(async (ChartDataSnapshot snapshot, ChartLayoutContext layout, ICoordinateTransform transform,
                ChartImageExportOptions options, IThemeManager theme, ChartObjectManager manager,
                IChartRenderer renderer, IChartRenderConfig config, ChartType chartType,
                RulerRenderer ruler, ChartImageMetadata metadata) =>
            {
                if (beforeRender != null) await beforeRender();
                return await actual.RenderChartImageAsync(snapshot, layout, transform, options, theme,
                    manager, renderer, config, chartType, ruler, metadata);
            });
        export.Setup(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()))
            .Returns(async (string path, byte[] bytes) =>
            {
                bool result = await actual.ExportToFileAsync(path, bytes);
                if (afterWrite != null) await afterWrite();
                return result;
            });
        // No rendered controls or asynchronous Bitmap updates in these command-only checks.
        export.Setup(s => s.RenderChartPreviewAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
                It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>(), It.IsAny<int>()))
            .ReturnsAsync(Array.Empty<byte>());
        // The real indicator service calculates its image, but preview requests return no bytes here.
        var indicator = indicatorOverride ?? new Mock<IIndicatorImageExportService>();
        indicator.Setup(s => s.RenderSingleIndicatorImageAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<CoreIndicatorSettings>(), It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(),
                It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(), It.IsAny<ChartImageMetadata>(),
                It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Returns((ChartDataSnapshot snapshot, ChartLayoutContext layout, ICoordinateTransform transform,
                CoreIndicatorSettings setting, ChartImageExportOptions options, IThemeManager theme,
                IChartRenderConfig config, ChartType chartType, ChartImageMetadata metadata,
                int? previewWidth, CancellationToken ct) => previewWidth.HasValue
                    ? Task.FromResult(Array.Empty<byte>())
                    : actual.RenderSingleIndicatorImageAsync(snapshot, layout, transform, setting, options,
                        theme, config, chartType, metadata, null, ct));
        var vm = new ExportChartImageDialogViewModel(f.Snapshot, f.Layout, f.Transform,
            new ChartObjectManager(), new CandleStickRenderer(), f.Config, ChartType.Candlestick,
            new RulerRenderer(), f.Theme, export.Object, dialog, new Mock<ITemplateService>().Object,
            "IR03", "Fixture", "Daily", chartSettingsManager: settings, indicatorExportService: indicator.Object);
        return (vm, export);
    }

    [Theory]
    [InlineData(ChartExportTargetMode.FullChart, "fresh")]
    [InlineData(ChartExportTargetMode.FullChart, "refuse")]
    [InlineData(ChartExportTargetMode.FullChart, "overwrite")]
    [InlineData(ChartExportTargetMode.SelectedIndicator, "fresh")]
    [InlineData(ChartExportTargetMode.SelectedIndicator, "refuse")]
    [InlineData(ChartExportTargetMode.SelectedIndicator, "overwrite")]
    public async Task Ir03_SaveCommand_CommitsOnlyRequestedImageAndSeparatePreference(
        ChartExportTargetMode mode, string operation)
    {
        using var work = StockAnalyzer.Avalonia.Tests.Services.ChartImageExportServiceTests.Ir03Directory.Create(
            mode + "_" + operation);
        string directory = work.DirectoryPath;
        string output = Path.Combine(directory, "output");
        string preferences = Path.Combine(directory, "preferences", "user_chart_settings.json");
        Directory.CreateDirectory(output);
        var settings = new ChartSettingsManager(preferences);
        await settings.EnsureLoadedAsync();
        byte[] initialPreferences = await File.ReadAllBytesAsync(preferences);
        int preferenceUpdates = 0;
        settings.SettingsChanged += () => preferenceUpdates++;
        var dialog = new Mock<IDialogService>();
        dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(operation == "overwrite");
        var (vm, export) = CreateIr03SaveSut(settings, dialog.Object, withIndicator: true);
        using (vm)
        {
            vm.SaveDirectory = output;
            vm.FileName = "requested";
            vm.SelectedTargetMode = mode;
            vm.SelectedSizeMode = ChartExportSizeMode.Custom;
            vm.CustomSizingMode = ChartExportCustomSizingMode.Free;
            vm.CustomWidth = 800;
            vm.CustomHeight = 483;
            vm.IncludeVisualHeader = false;
            vm.EmbedFileMetadata = false;
            bool? closed = null;
            vm.RequestClose = result => closed = result;
            byte[] original = [12, 34, 56, 78];
            if (operation != "fresh") await File.WriteAllBytesAsync(vm.FilePath, original);
            Assert.Equal(operation == "fresh" ? 0 : 1, Directory.GetFiles(output).Length);
            Assert.Equal(initialPreferences, await File.ReadAllBytesAsync(preferences));
            await vm.SaveCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(new[] { vm.FilePath }, Directory.GetFiles(output));
            bool accepted = operation != "refuse";
            Assert.Equal(accepted ? 1 : 0, preferenceUpdates);
            Assert.True(File.Exists(preferences));
            export.Verify(s => s.ExportToFileAsync(vm.FilePath, It.IsAny<byte[]>()),
                accepted ? Times.Once() : Times.Never());
            if (accepted)
            {
                Assert.True(closed);
                using var png = global::SkiaSharp.SKBitmap.Decode(vm.FilePath);
                Assert.NotNull(png);
                Assert.Equal(800, png.Width);
                Assert.Equal(483, png.Height);
                Assert.Equal(new[] { preferences }, Directory.GetFiles(Path.GetDirectoryName(preferences)!));
                Assert.Equal(2, Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length);
            }
            else
            {
                Assert.Null(closed);
                Assert.Equal(original, await File.ReadAllBytesAsync(vm.FilePath));
                Assert.Equal(initialPreferences, await File.ReadAllBytesAsync(preferences));
                Assert.Equal(2, Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length);
            }
            if (work.KeepEvidence)
                await File.WriteAllTextAsync(Path.Combine(directory, "observations.txt"),
                    $"mode={mode}; operation={operation}; imagesBefore={(operation == "fresh" ? 0 : 1)}; imagesAfter=1; preferencesBefore=1; preferencesAfter=1; preferenceSaveEvents={preferenceUpdates}; retainedStaging=0");
            dialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()),
                operation == "fresh" ? Times.Never() : Times.Once());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ir03_CancelBeforeWriteOrAfterCommit_PreservesActualCommitBoundary(bool afterCommit)
    {
        using var work = StockAnalyzer.Avalonia.Tests.Services.ChartImageExportServiceTests.Ir03Directory.Create(
            afterCommit ? "cancel_after_commit" : "cancel_before_write");
        string directory = work.DirectoryPath;
        string preferences = Path.Combine(directory, "preferences", "user_chart_settings.json");
        var settings = new ChartSettingsManager(preferences);
        await settings.EnsureLoadedAsync();
        byte[] initialPreferences = await File.ReadAllBytesAsync(preferences);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Gate()
        {
            entered.TrySetResult(true);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        var (vm, export) = CreateIr03SaveSut(settings, new Mock<IDialogService>().Object,
            beforeRender: afterCommit ? null : Gate, afterWrite: afterCommit ? Gate : null);
        using (vm)
        {
            vm.SaveDirectory = directory;
            vm.FileName = "requested";
            vm.IncludeVisualHeader = false;
            // In the real dialog, a close request disposes the view model.
            vm.RequestClose = _ => vm.Dispose();
            Assert.Equal(new[] { preferences }, Directory.GetFiles(directory, "*", SearchOption.AllDirectories));
            var save = vm.SaveCommand.ExecuteAsync(null);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(afterCommit, File.Exists(vm.FilePath));
                vm.CancelCommand.Execute(null);
            }
            finally { release.TrySetResult(true); }
            await save.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(initialPreferences, await File.ReadAllBytesAsync(preferences));
            Assert.Equal(afterCommit ? 2 : 1, Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length);
            export.Verify(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()),
                afterCommit ? Times.Once() : Times.Never());
            if (work.KeepEvidence)
                await File.WriteAllTextAsync(Path.Combine(directory, "observations.txt"),
                    $"afterCommit={afterCommit}; imagesBefore=0; imagesAfter={(afterCommit ? 1 : 0)}; preferencesBefore=1; preferencesAfter=1; preferenceBytesUnchanged=true; retainedStaging=0");
            if (afterCommit)
            {
                using var image = global::SkiaSharp.SKBitmap.Decode(vm.FilePath);
                Assert.NotNull(image);
            }
        }
    }

    private static TaskCompletionSource<byte[]> HoldSaveRender(Mock<IChartImageExportService> export)
    {
        var gate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        export.Setup(s => s.RenderChartImageAsync(
            It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
            It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
            It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
            It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>())).Returns(gate.Task);
        return gate;
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ExportProgress_StaleRender_ClearsOnlyOwnedStatus(bool changeFormat, bool replaceStatus)
    {
        var (vm, export, _, _) = CreateSut();
        using var sut = vm;
        sut.SaveDirectory = Path.GetTempPath();
        sut.FileName = Guid.NewGuid().ToString("N");
        var render = HoldSaveRender(export);
        var saving = sut.SaveCommand.ExecuteAsync(null);
        Assert.True(sut.IsExporting);
        Assert.NotEmpty(sut.DisplayStatusMessage);
        if (changeFormat)
            sut.SelectedFormat = ImageExportFormat.Webp;
        else
            sut.SelectedTargetMode = ChartExportTargetMode.AllActiveIndicators;
        const string replacement = "Preview failed";
        if (replaceStatus)
            sut.StatusMessage = replacement;
        render.SetResult(CreateValidPngBytes());
        await saving;
        Assert.False(sut.IsExporting);
        Assert.Equal(replaceStatus ? replacement : string.Empty, sut.DisplayStatusMessage);
        Assert.True(sut.SaveCommand.CanExecute(null));
        export.Verify(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()), Times.Never);
    }

    [Fact]
    public async Task ExportProgress_SupersededCancellation_DoesNotReplaceNewerStatus()
    {
        var (vm, export, _, _) = CreateSut();
        using var sut = vm;
        sut.SaveDirectory = Path.GetTempPath();
        sut.FileName = Guid.NewGuid().ToString("N");
        var firstRender = HoldSaveRender(export);
        var first = sut.SaveCommand.ExecuteAsync(null);
        var secondRender = HoldSaveRender(export);
        // Direct invocation deliberately bypasses the button's CanExecute guard.
        var second = sut.SaveCommand.ExecuteAsync(null);
        var progress = sut.DisplayStatusMessage;
        Assert.NotEmpty(progress);
        firstRender.SetCanceled();
        await first;
        Assert.True(sut.IsExporting);
        Assert.Equal(progress, sut.DisplayStatusMessage);
        secondRender.SetCanceled();
        await second;
        Assert.False(sut.IsExporting);
        Assert.Equal(LocalizationManager.Instance.Get("Dialog_ExportChartImage_SaveCancelled"), sut.DisplayStatusMessage);
        export.Verify(s => s.ExportToFileAsync(It.IsAny<string>(), It.IsAny<byte[]>()), Times.Never);
    }

    [Fact]
    public async Task Ir03_RepeatedUiCommandAttempt_IsDisabledWhileFirstSaveIsInFlight()
    {
        using var work = StockAnalyzer.Avalonia.Tests.Services.ChartImageExportServiceTests.Ir03Directory.Create("repeated_command");
        string directory = work.DirectoryPath;
        string preferences = Path.Combine(directory, "preferences", "user_chart_settings.json");
        var settings = new ChartSettingsManager(preferences);
        await settings.EnsureLoadedAsync();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (vm, export) = CreateIr03SaveSut(settings, new Mock<IDialogService>().Object,
            beforeRender: async () =>
            {
                entered.TrySetResult(true);
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            });
        using (vm)
        {
            vm.SaveDirectory = directory;
            vm.FileName = "requested";
            vm.RequestClose = _ => { };
            var first = vm.SaveCommand.ExecuteAsync(null);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(vm.IsExporting);
                Assert.False(vm.SaveCommand.CanExecute(null));
                // Avalonia's command route checks CanExecute. Direct ExecuteAsync bypass is not a UI click.
                if (vm.SaveCommand.CanExecute(null)) vm.SaveCommand.Execute(null);
                Assert.False(File.Exists(vm.FilePath));
            }
            finally { release.TrySetResult(true); }
            await first.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(vm.IsExporting);
            Assert.True(vm.SaveCommand.CanExecute(null));
            export.Verify(s => s.ExportToFileAsync(vm.FilePath, It.IsAny<byte[]>()), Times.Once());
            Assert.Equal(2, Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ir03_AllSizeModes_KeepExactExistingGeometryContract(bool header)
    {
        var (vm, _) = CreateIr03SaveSut(new FakeChartSettingsManager(), new Mock<IDialogService>().Object);
        using (vm)
        {
            vm.IncludeVisualHeader = header;
            int baseHeight = header ? 371 : 319;
            vm.SelectedSizeMode = ChartExportSizeMode.CurrentWindow;
            Assert.Equal((441, baseHeight, 1f), vm.CalculateOutputDimensions());
            foreach (var preset in new[]
            {
                (ChartExportSizeMode.Preset1280x720, 1280, 720),
                (ChartExportSizeMode.Preset1920x1080, 1920, 1080),
                (ChartExportSizeMode.Preset3840x2160, 3840, 2160)
            })
            {
                vm.SelectedSizeMode = preset.Item1;
                double scale = Math.Min(preset.Item2 / 441.0, preset.Item3 / (double)baseHeight);
                Assert.Equal(((int)Math.Round(441 * scale), (int)Math.Round(baseHeight * scale), (float)scale),
                    vm.CalculateOutputDimensions());
            }
            vm.SelectedSizeMode = ChartExportSizeMode.Custom;
            vm.CustomSizingMode = ChartExportCustomSizingMode.Free;
            vm.CustomWidth = 800;
            vm.CustomHeight = 483;
            Assert.Equal((800, 483, 1f), vm.CalculateOutputDimensions());
        }
    }

    [AvaloniaFact]
    public async Task CurrentChartTypeToggle_Candlestick_EnablesToggleAndSavesViaOriginalChart()
    {
        var (visualVm, _, _, _) = CreateSut();
        var visualWindow = new StockAnalyzer.Avalonia.Views.Dialogs.ExportChartImageView { DataContext = visualVm };
        try
        {
            visualWindow.Show();
            visualWindow.UpdateLayout();
            var checkBox = visualWindow.GetVisualDescendants().OfType<CheckBox>()
                .Single(c => string.Equals(c.Content?.ToString(),
                    LocalizationManager.Instance.Get("Dialog_ExportChartImage_UseCurrentChartType"),
                    StringComparison.Ordinal));
            Assert.True(visualVm.CanToggleCurrentChartType);
            Assert.True(checkBox.IsEnabled);
        }
        finally { visualWindow.Close(); }

        var (candlestickVm, exportMock, _, _) = CreateSut();
        exportMock.Setup(s => s.RenderChartPreviewAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
                It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>(), It.IsAny<int>()))
            .ReturnsAsync(() => CreateValidPngBytes());

        string outputDir = Path.Combine(Path.GetTempPath(), "sa_typed_cs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDir);
        using (candlestickVm)
        {
            try
            {
                Assert.True(candlestickVm.CanToggleCurrentChartType);
                Assert.Empty(candlestickVm.TypedExportNotice);

                candlestickVm.SaveDirectory = outputDir;
                candlestickVm.FileName = "candlestick_current";
                candlestickVm.ExportUsingCurrentChartType = true;

                await WaitForPreviewIdleAsync(candlestickVm);

                Assert.NotNull(candlestickVm.PreviewImage);
                Assert.False(candlestickVm.HasPreviewError);
                Assert.Empty(candlestickVm.PreviewErrorMessage);
                Assert.Empty(candlestickVm.TypedExportNotice);
                Assert.Equal(ChartType.Candlestick, candlestickVm.SelectedChartTypeOption?.Value);

                await candlestickVm.SaveCommand.ExecuteAsync(null);
                exportMock.Verify(s => s.ExportToFileAsync(candlestickVm.FilePath, It.IsAny<byte[]>()), Times.Once());
            }
            finally
            {
                if (Directory.Exists(outputDir)) Directory.Delete(outputDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task CurrentChartTypeToggle_RenkoWithActiveIndicatorOrMissingBudget_FallsBackAndSaves_WhileStaleRefusesWithOverlay()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        var day = new DateTime(2024, 1, 1);
        var rawBars = new[] { 100m, 120m, 104m, 125m }
            .Select((p, i) => new CoreCandleData(day.AddDays(i), p, p, p, p, 10))
            .ToArray();
        var strategyParams = new StockAnalyzer.Core.Strategies.ChartStrategyParameters(
            ChartSizingMode.Fixed, 5m, 14, 1m, 1m, RenkoReversal: 2);
        var strategyResult = new StockAnalyzer.Core.Strategies.RenkoChartStrategy().Calculate(rawBars, strategyParams);
        var adapter = Assert.IsType<StockAnalyzer.ZeroAllocation.ChartSegmentAdapter>(strategyResult.Adapter);
        var bricks = new CoreCandleData[adapter.Count];
        for (int i = 0; i < adapter.Count; i++)
        {
            bricks[i] = new CoreCandleData(
                adapter.Timestamps.Span[i],
                adapter.Opens.Span[i],
                adapter.Highs.Span[i],
                adapter.Lows.Span[i],
                adapter.Closes.Span[i],
                adapter.Volumes.Span[i]);
        }

        bool isCurrent = true;
        var spec = StockAnalyzer.Core.Rendering.ChartTypeRenderContract.Resolve(
            ChartType.Renko,
            new StockAnalyzer.Core.Rendering.ChartTypeParameterOverrides(Reversal: 2),
            new GlobalChartSettings { RenkoSizingMode = ChartSizingMode.Fixed, RenkoBrickSize = 5m });
        var generation = new TypedChartExportGeneration(spec, rawBars)
        {
            EffectiveSize = strategyResult.EffectiveSize,
            Adapter = adapter,
            SourceIdentity = rawBars,
            CanPublish = () => isCurrent,
        };
        var activeIndicator = new CoreIndicatorSettings { Id = "sma-1", DisplayName = "SMA(20)", IsEnabled = true };
        var snapshot = new ChartDataSnapshot(
            candles: bricks,
            symbol: "RENKO",
            timeframe: "Daily",
            indicatorResults: null,
            indicatorSettings: new[] { activeIndicator },
            startIndex: 0,
            count: bricks.Length,
            allPnfCandles: bricks,
            chartType: ChartType.Renko,
            visibleCandleCount: bricks.Length,
            priceScale: PriceScaleType.Linear,
            typedExportGeneration: generation);

        var bounds = new Rect(0, 0, 800, 600);
        var layout = ChartLayoutService.CreateLayout(bounds, ChartType.Renko);
        var transform = ChartExportTransformHelper.CreateExportTransform(
            layout, snapshot, ChartType.Renko, rawBars, false, true, PriceScaleType.Linear);
        var themeManager = new ThemeManager();
        var profile = ChartTypeProfileRegistry.Get(ChartType.Renko);
        var config = profile.CreateRenderConfig(
            Mock.Of<IChartRenderSettings>(s =>
                s.ChartType == ChartType.Renko &&
                s.ThemeManager == themeManager &&
                s.EffectiveRenkoBrickSize == 5m),
            125m, 0, bricks.Length, new StockAnalyzer.Core.Models.Point(0, 0), transform, 1.0);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        var exportService = new ChartImageExportService();
        string outputDir = Path.Combine(Path.GetTempPath(), "sa_typed_fallback_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDir);
        try
        {
            // Fallback with active indicators (IncludeIndicators = true by default) and no injected budget
            using (var noBudgetVm = new ExportChartImageDialogViewModel(
                snapshot, layout, transform, new ChartObjectManager(), profile.CreateRenderer(),
                config, ChartType.Renko, new RulerRenderer(), themeManager, exportService,
                new Mock<IDialogService>().Object, symbol: "RENKO", timeframe: "Daily"))
            {
                noBudgetVm.SaveDirectory = outputDir;
                noBudgetVm.FileName = "renko_fallback_nobudget";
                noBudgetVm.SelectedSizeMode = ChartExportSizeMode.CurrentWindow;
                noBudgetVm.SelectedFormat = ImageExportFormat.Png;
                noBudgetVm.IncludeVisualHeader = false;
                noBudgetVm.EmbedFileMetadata = false;
                noBudgetVm.ExportUsingCurrentChartType = true;

                await WaitForPreviewIdleAsync(noBudgetVm);
                Assert.NotNull(noBudgetVm.PreviewImage);
                Assert.False(noBudgetVm.HasPreviewError);
                Assert.Empty(noBudgetVm.TypedExportNotice);

                await noBudgetVm.SaveCommand.ExecuteAsync(null);
                Assert.True(File.Exists(noBudgetVm.FilePath), noBudgetVm.StatusMessage);
            }

            // Fallback with injected budget + indicators enabled, then typed PNG when indicators disabled, then stale refusal overlay
            using var renkoVm = new ExportChartImageDialogViewModel(
                snapshot, layout, transform, new ChartObjectManager(), profile.CreateRenderer(),
                config, ChartType.Renko, new RulerRenderer(), themeManager, exportService,
                new Mock<IDialogService>().Object, symbol: "RENKO", timeframe: "Daily",
                typedResourceBudget: budget);
            renkoVm.SaveDirectory = outputDir;
            renkoVm.FileName = "renko_with_indicators";
            renkoVm.SelectedSizeMode = ChartExportSizeMode.CurrentWindow;
            renkoVm.SelectedFormat = ImageExportFormat.Png;
            renkoVm.IncludeVisualHeader = false;
            renkoVm.EmbedFileMetadata = false;
            renkoVm.ExportUsingCurrentChartType = true;

            await WaitForPreviewIdleAsync(renkoVm);
            Assert.NotNull(renkoVm.PreviewImage);
            Assert.False(renkoVm.HasPreviewError);
            Assert.Empty(renkoVm.PreviewErrorMessage);

            await renkoVm.SaveCommand.ExecuteAsync(null);
            Assert.True(File.Exists(renkoVm.FilePath), renkoVm.StatusMessage);

            renkoVm.FileName = "renko_typed_clean";
            renkoVm.IncludeIndicators = false;
            await WaitForPreviewIdleAsync(renkoVm);
            Assert.NotNull(renkoVm.PreviewImage);
            Assert.False(renkoVm.HasPreviewError);

            await renkoVm.SaveCommand.ExecuteAsync(null);
            Assert.True(File.Exists(renkoVm.FilePath), renkoVm.StatusMessage);

            isCurrent = false;
            renkoVm.FileName = "renko_stale";
            renkoVm.IncludeCrosshair = true;
            await WaitForPreviewIdleAsync(renkoVm);
            Assert.Null(renkoVm.PreviewImage);
            Assert.True(renkoVm.HasPreviewError);
            Assert.NotEmpty(renkoVm.PreviewErrorMessage);
            Assert.Equal(renkoVm.PreviewErrorMessage, renkoVm.StatusMessage);

            await renkoVm.SaveCommand.ExecuteAsync(null);
            Assert.False(File.Exists(renkoVm.FilePath));
        }
        finally
        {
            if (Directory.Exists(outputDir)) Directory.Delete(outputDir, recursive: true);
        }
    }

    private static readonly TimeSpan ExportWaitTimeout = TimeSpan.FromSeconds(10);

    private static async Task WaitForPreviewIdleAsync(ExportChartImageDialogViewModel dialog)
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(dialog.IsLoadingPreview) && !dialog.IsLoadingPreview)
                idle.TrySetResult();
        }

        dialog.PropertyChanged += OnChanged;
        try
        {
            // Preview requests set IsLoadingPreview synchronously before debouncing.
            if (dialog.IsLoadingPreview)
                await idle.Task.WaitAsync(ExportWaitTimeout);
        }
        finally
        {
            dialog.PropertyChanged -= OnChanged;
        }
    }

    private static byte[] CreateValidPngBytes()
    {
        using var bitmap = new global::SkiaSharp.SKBitmap(16, 16);
        using var data = bitmap.Encode(global::SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public async Task ChartTypeConversion_WithOmittedIndicators_LeavesConversionNoticeEmpty()
    {
        using var owner = new StockAnalyzer.Avalonia.ViewModels.ChartViewModel();
        var sma = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(
            IndicatorType.SMA, new StockAnalyzer.Core.Models.Parameters.CoreSmaParameter { Period = 5 })!.GetDefaultSettings();
        sma.Id = "sma-omitted";
        sma.DisplayName = "UniqueOmittedSmaName";
        sma.IsEnabled = true;
        var rsi = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(
            IndicatorType.RSI, new StockAnalyzer.Core.Models.Parameters.CoreRsiParameter { Period = 14 })!.GetDefaultSettings();
        rsi.Id = "rsi-omitted";
        rsi.DisplayName = "UniqueOmittedRsiName";
        rsi.IsEnabled = true;
        owner.Indicators.Add(sma);
        owner.Indicators.Add(rsi);

        using var budget = new ResourceBudgetCoordinator();
        var source = Tests.Services.SingleChartSceneBuilderTests.Create(owner, budget);
        var (vm, _, _, _) = CreateSut(switchable: true, singleSource: source);
        using (vm)
        {
            vm.SelectedChartTypeOption = vm.AvailableChartTypes.Single(t => t.Value == ChartType.Renko);
            await WaitForPreviewIdleAsync(vm);

            Assert.Empty(vm.ConversionNotice);
        }
    }

    [Fact]
    public async Task RequestPreviewUpdate_SuccessDoesNotClearSaveValidationStatusMessage()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        var (vm, exportMock, _, _) = CreateSut();
        exportMock.Setup(s => s.RenderChartPreviewAsync(
                It.IsAny<ChartDataSnapshot>(), It.IsAny<ChartLayoutContext>(), It.IsAny<ICoordinateTransform>(),
                It.IsAny<ChartImageExportOptions>(), It.IsAny<IThemeManager>(), It.IsAny<ChartObjectManager>(),
                It.IsAny<IChartRenderer>(), It.IsAny<IChartRenderConfig>(), It.IsAny<ChartType>(),
                It.IsAny<RulerRenderer>(), It.IsAny<ChartImageMetadata>(), It.IsAny<int>()))
            .ReturnsAsync(() => CreateValidPngBytes());

        using (vm)
        {
            vm.SaveDirectory = Path.GetTempPath();
            vm.IncludeVisualHeader = !vm.IncludeVisualHeader;
            vm.FileName = "../escape";
            await vm.SaveCommand.ExecuteAsync(null);
            string expectedValidationMessage = vm.StatusMessage;
            Assert.False(string.IsNullOrWhiteSpace(expectedValidationMessage));

            await WaitForPreviewIdleAsync(vm);

            Assert.NotNull(vm.PreviewImage);
            Assert.False(vm.HasPreviewError);
            Assert.Equal(expectedValidationMessage, vm.StatusMessage);

            vm.UseTransparentBackground = true;
            vm.SelectedFormat = ImageExportFormat.Jpeg;
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.Equal(ExpectedJpegRefusal, vm.DisplayStatusMessage);
            vm.IncludeVisualHeader = !vm.IncludeVisualHeader;
            await WaitForPreviewIdleAsync(vm);
            Assert.NotNull(vm.PreviewImage);
            Assert.False(vm.HasPreviewError);
            Assert.Equal(ExpectedJpegRefusal, vm.DisplayStatusMessage);
        }
    }
}
