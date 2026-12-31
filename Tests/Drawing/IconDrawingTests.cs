using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Behaviors;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.TestSupport;
using Xunit;
using Point = Avalonia.Point;

namespace StockAnalyzer.Tests.Drawing;

[Collection("LocalizationSharedState")]
public class IconDrawingTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public IconDrawingTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    private class DummyCoordinateTransform : ICoordinateTransform
    {
        public double CanvasWidth => 800;
        public double CanvasHeight => 600;
        public Rect ScreenRect => new Rect(0, 0, 800, 600);
        public double ViewportX => 0;
        public double ViewportWidth => 800;
        public double ScaleX => 1.0;
        public PriceScaleType PriceScale => PriceScaleType.Linear;
        public TransformMetadata Metadata => new TransformMetadata(false, true, ChartType.Line);
        public IReadOnlyList<DateTime>? TimeMap => null;

        public Point ChartToScreen(ChartPoint chartPoint)
        {
            double x = (chartPoint.Time - new DateTime(2025, 1, 1)).TotalDays * 10.0;
            double y = 600.0 - (double)chartPoint.Price;
            return new Point(x, y);
        }

        public ChartPoint ScreenToChart(Point screenPoint)
        {
            var time = new DateTime(2025, 1, 1).AddDays(screenPoint.X / 10.0);
            var price = (decimal)(600.0 - screenPoint.Y);
            return new ChartPoint(time, price);
        }

        public Point NumericToScreen(double x, double y) => new Point(x, y);
        public (double x, double y) ScreenToNumeric(Point screenPoint) => (screenPoint.X, screenPoint.Y);
        public void UpdateRange(DateTime minTime, DateTime maxTime, decimal minPrice, decimal maxPrice, double? newCanvasWidth = null, double? newCanvasHeight = null) { }
        public void SetTimeMap(IReadOnlyList<DateTime> timeMap) { }
        public double GetXFromIndex(double index) => index;
        public double GetYFromPrice(decimal price) => 600.0 - (double)price;
    }

    [Fact]
    public void DrawingToolCategoryService_ContainsIconCategoryRightAfterCycles()
    {
        var categories = DrawingToolCategoryService.GetCategories();
        int cyclesIdx = -1;
        int iconIdx = -1;

        for (int i = 0; i < categories.Count; i++)
        {
            if (categories[i].NameKey == "DrawCat_Cycles") cyclesIdx = i;
            if (categories[i].NameKey == "DrawCat_Icon") iconIdx = i;
        }

        Assert.True(cyclesIdx >= 0, "DrawCat_Cycles must exist");
        Assert.True(iconIdx >= 0, "DrawCat_Icon must exist");
        Assert.Equal(cyclesIdx + 1, iconIdx);

        var iconCat = categories[iconIdx];
        Assert.Equal("\U0001F5BC\uFE0F", iconCat.Icon);
    }

    [Fact]
    public void DrawingToolBehaviorRegistry_ContainsIconBehavior()
    {
        var behavior = DrawingToolBehaviorRegistry.GetBehavior(DrawingTool.Icon);
        Assert.NotNull(behavior);
        Assert.IsType<IconBehavior>(behavior);
        Assert.Equal(1, behavior.RequiredSteps);
    }

    [Fact]
    public void IconObject_Initialization_HasCorrectDefaults()
    {
        var pt = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        using var iconObj = new IconObject(pt, "sub/test.png", "test");

        Assert.Equal(ChartObjectType.Icon, iconObj.Type);
        Assert.Single(iconObj.Points);
        Assert.Equal(pt, iconObj.Points[0]);
        Assert.Equal("test", iconObj.CustomName);
        Assert.Equal("sub/test.png", iconObj.IconPath);
        Assert.Equal(100.0, iconObj.FontOpacity);
        Assert.True(iconObj.FontSize > 0);
    }

    [Fact]
    public void IconObject_HitTest_AccurateBoundingCheck()
    {
        var transform = new DummyCoordinateTransform();
        // ChartToScreen: (2025-01-11, 500m) -> x = 100, y = 600 - 500 = 100
        var pt = new ChartPoint(new DateTime(2025, 1, 11), 500m);
        using var iconObj = new IconObject(pt, "test.png", "test")
        {
            FontSize = 40.0
        };

        // Center (100, 100) should hit
        Assert.True(iconObj.HitTest(new Point(100, 100), transform));

        // Point within 40x40 box (e.g. 115, 115) should hit
        Assert.True(iconObj.HitTest(new Point(115, 115), transform));

        // Far point (200, 200) should miss
        Assert.False(iconObj.HitTest(new Point(200, 200), transform));
    }

    [Fact]
    public void IconObject_Translate_MovesPositionCorrectly()
    {
        var pt = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        using var iconObj = new IconObject(pt, "test.png", "test");

        iconObj.Translate(TimeSpan.FromDays(2), 25.5m);

        Assert.Equal(new DateTime(2025, 1, 3), iconObj.Points[0].Time);
        Assert.Equal(125.5m, iconObj.Points[0].Price);
    }

    [Fact]
    public void IconObject_Render_ExecutesWithoutError()
    {
        var transform = new DummyCoordinateTransform();
        var pt = new ChartPoint(new DateTime(2025, 1, 11), 500m);
        using var iconObj = new IconObject(pt, "test.png", "test");

        // Supply a mock 16x16 SKBitmap
        using var bmp = new SKBitmap(16, 16);
        iconObj.SetBitmap(bmp);

        using var surface = SKSurface.Create(new SKImageInfo(800, 600));
        var canvas = surface.Canvas;

        // Should render without throwing
        iconObj.Render(canvas, transform);
        iconObj.IsSelected = true;
        iconObj.Render(canvas, transform);
    }

    [Fact]
    public void IconSettingsPanelDefinition_CanHandle_OnlyIconObject()
    {
        var def = new IconSettingsPanelDefinition();
        var pt = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        using var iconObj = new IconObject(pt, "test.png", "test");

        Assert.True(def.CanHandle(iconObj));
    }

    [Fact]
    public void IcnsDecoder_ExtractsPngPayloadCorrectly()
    {
        // Build a mock ICNS container with 'icns' magic and 'ic07' chunk
        byte[] mockPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01, 0x02 };
        int chunkLen = 8 + mockPng.Length;
        int totalLen = 8 + chunkLen;

        byte[] icnsData = new byte[totalLen];
        // 'icns'
        icnsData[0] = (byte)'i'; icnsData[1] = (byte)'c'; icnsData[2] = (byte)'n'; icnsData[3] = (byte)'s';
        icnsData[4] = (byte)(totalLen >> 24);
        icnsData[5] = (byte)(totalLen >> 16);
        icnsData[6] = (byte)(totalLen >> 8);
        icnsData[7] = (byte)totalLen;

        // 'ic07'
        icnsData[8] = (byte)'i'; icnsData[9] = (byte)'c'; icnsData[10] = (byte)'0'; icnsData[11] = (byte)'7';
        icnsData[12] = (byte)(chunkLen >> 24);
        icnsData[13] = (byte)(chunkLen >> 16);
        icnsData[14] = (byte)(chunkLen >> 8);
        icnsData[15] = (byte)chunkLen;

        Array.Copy(mockPng, 0, icnsData, 16, mockPng.Length);

        byte[]? extracted = IcnsDecoder.ExtractLargestPng(icnsData);
        Assert.NotNull(extracted);
        Assert.Equal(mockPng, extracted);
    }

    [Fact]
    public void SvgIconDecoder_ParsesPathAndRendersBitmap()
    {
        string svg = @"<svg viewBox=""0 0 100 100"" xmlns=""http://www.w3.org/2000/svg"">
            <path d=""M 10 10 L 90 90"" stroke=""black"" />
        </svg>";

        var bmp = SvgIconDecoder.RenderToSkBitmapFromXml(svg);
        Assert.NotNull(bmp);
        Assert.Equal(256, bmp.Width);
        Assert.Equal(256, bmp.Height);
        bmp.Dispose();
    }

    [Fact]
    public void IconDrawingService_DiscoversOnlySupported4FormatsAnd1stLevelFolders()
    {
        // Setup isolated test folder structure
        string tempDir = Path.Combine(Path.GetTempPath(), "StockAnalyzer_IconTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            // Root valid files
            File.WriteAllBytes(Path.Combine(tempDir, "root_a.png"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(tempDir, "root_b.svg"), Encoding.UTF8.GetBytes("<svg></svg>"));
            File.WriteAllBytes(Path.Combine(tempDir, "root_c.ico"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(tempDir, "root_d.icns"), new byte[] { 1, 2, 3 });

            // Root INVALID files (should be ignored)
            File.WriteAllBytes(Path.Combine(tempDir, "root_invalid.jpg"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(tempDir, "root_invalid.txt"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(tempDir, "root_invalid.bmp"), new byte[] { 1, 2, 3 });

            // 1st level subfolder
            string subDir = Path.Combine(tempDir, "Arrows");
            Directory.CreateDirectory(subDir);
            File.WriteAllBytes(Path.Combine(subDir, "arrow_up.png"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(subDir, "arrow_down.svg"), Encoding.UTF8.GetBytes("<svg></svg>"));
            File.WriteAllBytes(Path.Combine(subDir, "arrow_invalid.gif"), new byte[] { 1, 2, 3 });

            // 2nd level subfolder (should be IGNORED completely)
            string deepDir = Path.Combine(subDir, "DeepSubfolder");
            Directory.CreateDirectory(deepDir);
            File.WriteAllBytes(Path.Combine(deepDir, "deep_arrow.png"), new byte[] { 1, 2, 3 });

            var service = new IconDrawingService(null, tempDir);

            // Verify groups
            var groups = service.GetGroups();
            Assert.Equal(2, groups.Count);
            Assert.Contains(groups, g => g.IsAll);
            Assert.Contains(groups, g => g.Key == "Arrows");

            // Verify "All Icons" group contains root 4 + subfolder 2 = 6 icons (ignoring invalid extensions and deep folder)
            var allIcons = service.GetIcons(null);
            Assert.Equal(6, allIcons.Count);
            Assert.DoesNotContain(allIcons, i => i.Name.Contains("invalid"));
            Assert.DoesNotContain(allIcons, i => i.Name.Contains("deep"));

            // Verify "Arrows" group contains 2 icons
            var arrowIcons = service.GetIcons("Arrows");
            Assert.Equal(2, arrowIcons.Count);
            Assert.All(arrowIcons, i => Assert.Equal("Arrows", i.GroupKey));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void BuildOutput_DefaultDrawingIcons_ArrowFolderCopiedToDataDirectory()
    {
        var service = new IconDrawingService();
        var groups = service.GetGroups();

        var arrowGroup = groups.FirstOrDefault(g => string.Equals(g.Key, "Arrow", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(arrowGroup);

        var arrowIcons = service.GetIcons("Arrow");
        Assert.Equal(8, arrowIcons.Count);
        Assert.Contains(arrowIcons, i => i.Name == "north");
        Assert.Contains(arrowIcons, i => i.Name == "south");
        Assert.Contains(arrowIcons, i => i.Name == "east");
        Assert.Contains(arrowIcons, i => i.Name == "west");
    }

    [Fact]
    public void DrawingToolSidebarViewModel_IconCategory_SwitchesGroupsAndLoadsArrowTools()
    {
        var iconService = new IconDrawingService();
        var chartVm = new ChartViewModel();
        var sidebarVm = new DrawingToolSidebarViewModel(
            chartVm,
            new DrawingObjectsViewModel(chartVm, new StockAnalyzer.Tests.Backtest.SynchronousDispatcherService()),
            iconService);

        var iconCat = sidebarVm.Categories.FirstOrDefault(c => c.IsIconCategory);
        Assert.NotNull(iconCat);

        // Open Icon category
        sidebarVm.OpenCategory(iconCat);
        Assert.True(sidebarVm.IsFlyoutOpen);
        Assert.Contains(sidebarVm.IconGroups, g => string.Equals(g.Key, "Arrow", StringComparison.OrdinalIgnoreCase));

        // Switch to "Arrow" group
        var arrowGroup = sidebarVm.IconGroups.First(g => string.Equals(g.Key, "Arrow", StringComparison.OrdinalIgnoreCase));
        sidebarVm.SelectedIconGroup = arrowGroup;

        Assert.Equal(8, iconCat.Tools.Count);
        Assert.Contains(iconCat.Tools, t => t.NameKey == "north");
        Assert.Contains(iconCat.Tools, t => t.NameKey == "south");
    }

    [Fact]
    public void DrawingToolSidebarViewModel_IconCategory_NoToolsSelectedInitiallyUntilExplicitSelection()
    {
        var iconService = new IconDrawingService();
        var chartVm = new ChartViewModel();
        var sidebarVm = new DrawingToolSidebarViewModel(
            chartVm,
            new DrawingObjectsViewModel(chartVm, new StockAnalyzer.Tests.Backtest.SynchronousDispatcherService()),
            iconService);

        var iconCat = sidebarVm.Categories.FirstOrDefault(c => c.IsIconCategory);
        Assert.NotNull(iconCat);

        // Open Icon category initially
        sidebarVm.OpenCategory(iconCat);
        Assert.True(sidebarVm.IsFlyoutOpen);

        // All tools must be unselected initially (none are blue)
        Assert.NotEmpty(iconCat.Tools);
        Assert.All(iconCat.Tools, t => Assert.False(t.IsSelected));

        // Select the second tool
        var targetTool = iconCat.Tools[1];
        sidebarVm.SelectTool(targetTool);
        Assert.True(targetTool.IsSelected);
        Assert.Equal(DrawingTool.Icon, chartVm.CurrentTool);
        Assert.NotNull(iconService.ActiveIcon);
        Assert.Equal(targetTool.IconInfo?.RelativePath, iconService.ActiveIcon.RelativePath);

        // Reopen Icon category: only the selected tool is marked as selected
        sidebarVm.OpenCategory(iconCat);
        Assert.True(iconCat.Tools.First(t => t.IconInfo?.RelativePath == targetTool.IconInfo?.RelativePath).IsSelected);
        Assert.Single(iconCat.Tools.Where(t => t.IsSelected));

        // Switch to a non-icon tool: all icons become unselected
        chartVm.CurrentTool = DrawingTool.TrendLine;
        sidebarVm.OpenCategory(iconCat);
        Assert.All(iconCat.Tools, t => Assert.False(t.IsSelected));
    }

    [Fact]
    public void DrawingThemeContext_DrawingIconFontSize_DefaultsTo32AndIconObjectInherits()
    {
        Assert.Equal(32.0f, ChartSettingsConstants.DefaultDrawingIconFontSize);
        Assert.Equal(32.0f, DrawingThemeContext.DrawingIconFontSize);

        var pt = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        using var iconObj = new IconObject(pt, "test.png", "test");
        Assert.Equal(32.0, iconObj.FontSize);
    }

    [Fact]
    public void DrawingSettingsViewModel_DrawingIconFontSize_TracksModification()
    {
        var settingsManager = new MockChartSettingsManager();
        var vm = new DrawingSettingsViewModel(settingsManager);
        Assert.Equal(32.0f, vm.DrawingIconFontSize);
        Assert.False(vm.IsModified);

        vm.DrawingIconFontSize = 48.0f;
        Assert.True(vm.IsModified);
    }

    [Fact]
    public void DrawingObjectItemViewModel_IsIconObject_IdentifiesIconAndNonIcon()
    {
        var manager = new ChartObjectManager();
        var pt = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        using var iconObj = new IconObject(pt, "test.png", "test");
        var iconItemVm = new DrawingObjectItemViewModel(iconObj, manager);

        Assert.True(iconItemVm.IsIconObject);

        var pt2 = new ChartPoint(new DateTime(2025, 1, 2), 105m);
        var trendLine = new TrendLineObject(pt, pt2);
        var trendLineItemVm = new DrawingObjectItemViewModel(trendLine, manager);

        Assert.False(trendLineItemVm.IsIconObject);
    }

    [Fact]
    public void Favorites_SelectionSync_UpdatesIsSelected()
    {
        var chartVm = new ChartViewModel();
        var sidebarVm = new DrawingToolSidebarViewModel(
            chartVm,
            new DrawingObjectsViewModel(chartVm, new StockAnalyzer.Tests.Backtest.SynchronousDispatcherService()),
            new IconDrawingService());

        var tool1 = sidebarVm.Categories[0].Tools[0];
        var tool2 = sidebarVm.Categories[0].Tools[1];

        // Favorite tool1
        tool1.ToggleFavoriteCommand.Execute(null);
        Assert.Contains(tool1, sidebarVm.Favorites);

        // Select tool1 via sidebar
        sidebarVm.SelectTool(tool1);
        Assert.True(tool1.IsSelected);
        Assert.True(sidebarVm.Favorites.First(f => f == tool1).IsSelected);

        // Select tool2
        sidebarVm.SelectTool(tool2);
        Assert.False(tool1.IsSelected);
        Assert.True(tool2.IsSelected);
        Assert.False(sidebarVm.Favorites.First(f => f == tool1).IsSelected);
    }

    [Fact]
    public void DrawingObjectItemViewModel_WithInjectedIconService_LoadsThumbnail()
    {
        var manager = new ChartObjectManager();
        var pt = new ChartPoint(new DateTime(2025, 1, 1), 100m);
        using var iconObj = new IconObject(pt, "non_existent.png", "test");
        var iconService = new IconDrawingService();
        var iconItemVm = new DrawingObjectItemViewModel(iconObj, manager, null, null, iconService);

        Assert.True(iconItemVm.IsIconObject);
        Assert.Null(iconItemVm.IconThumbnail);
    }

    [Fact]
    public void DrawingThemeContext_IconDrawingService_IsAccessibleWithoutServiceLocator()
    {
        var service = new IconDrawingService();
        DrawingThemeContext.IconDrawingService = service;
        Assert.Same(service, DrawingThemeContext.IconDrawingService);
    }

    [Theory]
    [InlineData(@"\\127.0.0.1\share\icon.png")]
    [InlineData(@"\\localhost\c$\windows\system32\cmd.exe")]
    [InlineData("//127.0.0.1/share/icon.png")]
    [InlineData("//localhost/share/icon.png")]
    public void ResolveFullPath_UncPaths_ReturnsNull(string uncPath)
    {
        var service = new IconDrawingService();
        Assert.Null(service.ResolveFullPath(uncPath));
        Assert.Null(service.GetSkiaBitmap(uncPath));
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("..\\outside.png")]
    [InlineData("sub/../../outside.png")]
    [InlineData("sub\\..\\..\\outside.png")]
    public void ResolveFullPath_TraversalPaths_ReturnsNull(string traversalPath)
    {
        var service = new IconDrawingService();
        Assert.Null(service.ResolveFullPath(traversalPath));
        Assert.Null(service.GetSkiaBitmap(traversalPath));
    }

    [Fact]
    public void ResolveFullPath_RootedPathOutsideRoot_ReturnsNull()
    {
        var tempOutside = Path.Combine(Path.GetTempPath(), "outside_icon_" + Guid.NewGuid().ToString("N") + ".png");
        var service = new IconDrawingService();
        Assert.Null(service.ResolveFullPath(tempOutside));
        Assert.Null(service.GetSkiaBitmap(tempOutside));
    }

    [Fact]
    public void ResolveFullPath_NormalRelativePath_ReturnsPathWithinRoot()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "icon_root_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var service = new IconDrawingService(rootDirectory: tempRoot);
            var resolved = service.ResolveFullPath("star.png");
            Assert.NotNull(resolved);
            Assert.Equal(Path.Combine(tempRoot, "star.png"), resolved);

            var resolvedSub = service.ResolveFullPath(Path.Combine("Arrows", "up.png"));
            Assert.NotNull(resolvedSub);
            Assert.Equal(Path.Combine(tempRoot, "Arrows", "up.png"), resolvedSub);
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    // These tests switch the application base directory, never the user's checkout or installed data.
    private sealed class IconFixture : IDisposable
    {
        private readonly object? _oldBase = AppContext.GetData("APP_CONTEXT_BASE_DIRECTORY");
        private readonly string? _oldUi = Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable);
        private readonly string? _oldUiRoot = Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable);
        public string Work { get; }
        public string Checkout => Path.Combine(Work, "checkout");
        public string Output => Path.Combine(Checkout, "bin");
        public string Assets => Path.Combine(Checkout, "StockAnalyzer.Avalonia", "Assets", "Icons", "Drawings", "Icon", "Arrow");
        public string Primary => Path.Combine(Checkout, "Data", "Drawings", "Icon");
        public string OutputArrows => Path.Combine(Output, "Data", "Drawings", "Icon", "Arrow");
        public static readonly string North = Path.Combine("Arrow", "north.svg");

        public IconFixture(string? fixtureRoot = null)
        {
            Work = Path.Combine(fixtureRoot ?? Path.GetTempPath(), "StockAnalyzer", "DrawingIcons", Guid.NewGuid().ToString("N"));
            string repo = TestRepositoryRoot.Find();
            Directory.CreateDirectory(Assets);
            Directory.CreateDirectory(OutputArrows);
            File.Copy(Path.Combine(repo, "StockAnalyzer.sln"), Path.Combine(Checkout, "StockAnalyzer.sln"));
            foreach (string src in Directory.GetFiles(Path.Combine(repo, "StockAnalyzer.Avalonia", "Assets", "Icons", "Drawings", "Icon", "Arrow"), "*.svg"))
            {
                File.Copy(src, Path.Combine(Assets, Path.GetFileName(src)));
                File.Copy(src, Path.Combine(OutputArrows, Path.GetFileName(src)));
            }
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, null);
            SetBase(Output);
        }

        public static void SetBase(string path) => AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", path + Path.DirectorySeparatorChar);
        public void Dispose()
        {
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", _oldBase);
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, _oldUi);
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable, _oldUiRoot);
            Directory.Delete(Work, recursive: true);
        }
    }

    private static string ImageHash(SKBitmap image) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image.Bytes));

    private static string ThumbnailHash(Bitmap image)
    {
        using var png = new MemoryStream();
        image.Save(png);
        using var decoded = SKBitmap.Decode(png.ToArray());
        return ImageHash(decoded);
    }

    [Fact]
    public void DeveloperArrows_RoundTripAndRefreshUseIdenticalRelativeIdsAndPixels()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        var service = new IconDrawingService();
        string id = IconFixture.North;
        string user = Path.Combine(f.Primary, id);
        using var std = SvgIconDecoder.RenderToSkBitmap(Path.Combine(f.OutputArrows, "north.svg"));
        string expectedDefault = ImageHash(std!);
        // No enumeration before restoring a saved path.
        Assert.Equal(expectedDefault, ImageHash(service.GetSkiaBitmap(id)!));
        Assert.Equal(expectedDefault, ThumbnailHash(service.GetAvaloniaBitmap(id)!));
        var names = Directory.GetFiles(f.Assets).Select(Path.GetFileNameWithoutExtension).Order().ToArray();
        Assert.Equal(8, names.Length);
        Assert.Equal(names, service.GetIcons("Arrow").Select(i => i.Name).Order());
        Assert.Equal(8, service.GetIcons().Select(i => i.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Empty(Directory.EnumerateFiles(f.Primary, "*", SearchOption.AllDirectories));

        Directory.CreateDirectory(Path.GetDirectoryName(user)!);
        File.Copy(Path.Combine(f.Assets, "east.svg"), user);
        File.WriteAllText(Path.Combine(f.Primary, "mine.svg"), "user");
        string custom = Directory.CreateDirectory(Path.Combine(f.Primary, "Signals")).FullName;
        File.WriteAllText(Path.Combine(custom, "mine.png"), "user");
        string deep = Directory.CreateDirectory(Path.Combine(custom, "Deep")).FullName;
        File.WriteAllText(Path.Combine(deep, "ignored.svg"), "user");
        using var east = SvgIconDecoder.RenderToSkBitmap(user);
        string expectedEast = ImageHash(east!);
        Assert.NotEqual(expectedDefault, expectedEast);

        var manager = new ChartObjectManager();
        using var original = new IconObject(new ChartPoint(new DateTime(2025, 1, 1), 100m), id, "north");
        manager.AddObject(original);
        string json = DrawingDocumentCodec.SerializeToJson(DrawingDocumentCodec.Capture(manager, new DrawingDocumentKey("7203", TimeframeType.Daily), 1));
        using var doc = DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(json));
        var restored = Assert.IsType<IconObject>(Assert.Single(doc.Objects.Values.SelectMany(x => x)));
        Assert.Equal(id, restored.IconPath);
        service = new IconDrawingService();
        Assert.Equal(expectedEast, ImageHash(service.GetSkiaBitmap(restored.IconPath)!));
        Assert.Equal(expectedEast, ThumbnailHash(service.GetAvaloniaBitmap(restored.IconPath)!));
        Assert.Equal(10, service.GetIcons().Count);
        Assert.Single(service.GetIcons("Signals"));
        Assert.Equal(user, Assert.Single(service.GetIcons("Arrow"), i => i.Name == "north").FullPath);
        Assert.DoesNotContain(service.GetIcons(), i => i.Name == "ignored");
        Assert.Null(service.GetSkiaBitmap(Path.Combine(f.OutputArrows, "north.svg")));

        File.Copy(Path.Combine(f.Assets, "west.svg"), user, overwrite: true);
        service.Refresh();
        using var west = SvgIconDecoder.RenderToSkBitmap(user);
        string expectedWest = ImageHash(west!);
        Assert.NotEqual(expectedEast, expectedWest);
        Assert.Equal(expectedWest, ImageHash(service.GetSkiaBitmap(id)!));
        Assert.Equal(expectedWest, ThumbnailHash(service.GetAvaloniaBitmap(id)!));
        File.Delete(user);
        service.Refresh();
        Assert.Equal(expectedDefault, ImageHash(service.GetSkiaBitmap(id)!));
        Assert.Equal(expectedDefault, ThumbnailHash(service.GetAvaloniaBitmap(id)!));
        Assert.Equal(expectedDefault, ImageHash(service.GetSkiaBitmap(Path.Combine(f.OutputArrows, "north.svg"))!));
        Assert.False(File.Exists(user));
        Assert.All(Directory.EnumerateFiles(f.Primary, "*", SearchOption.AllDirectories), p => Assert.Equal("user", File.ReadAllText(p)));
        _output.WriteLine($"north/both={expectedDefault}; user east/both={expectedEast}; replacement west/both={expectedWest}; restored={expectedDefault}; id={restored.IconPath}; userSvgAfterDelete={File.Exists(user)}");
    }

    [Fact]
    public void DeveloperArrows_DoNotSubstituteBrokenUnknownOrUnlistedFiles()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        Directory.CreateDirectory(Path.Combine(f.Primary, "Arrow"));
        var service = new IconDrawingService();
        string user = Path.Combine(f.Primary, IconFixture.North);
        File.WriteAllText(user, "invalid");
        Assert.Null(service.GetSkiaBitmap(IconFixture.North));
        Assert.Null(service.GetAvaloniaBitmap(IconFixture.North));
        File.Delete(user);
        string standard = Path.Combine(f.OutputArrows, "north.svg");
        File.Delete(standard);
        File.Copy(Path.Combine(f.Assets, "east.svg"), Path.Combine(f.OutputArrows, "not-shipped.svg"));
        service.Refresh();
        Assert.Equal(7, service.GetIcons("Arrow").Count);
        Assert.DoesNotContain(service.GetIcons(), i => i.Name is "north" or "not-shipped");
        Assert.Null(service.GetSkiaBitmap(Path.Combine(f.OutputArrows, "not-shipped.svg")));
        Assert.Null(service.GetSkiaBitmap(Path.Combine(f.Assets, "east.svg")));
        File.WriteAllText(standard, "invalid");
        service.Refresh();
        Assert.Equal(8, service.GetIcons("Arrow").Count);
        Assert.Null(service.GetSkiaBitmap(IconFixture.North));
        File.Delete(Path.Combine(f.Assets, "south.svg"));
        service.Refresh();
        Assert.Equal(7, service.GetIcons("Arrow").Count);
        Assert.Null(service.GetAvaloniaBitmap(Path.Combine(f.OutputArrows, "south.svg")));
        // A file in place of the primary group means absence of its children cannot be established.
        Directory.Delete(Path.Combine(f.Primary, "Arrow"));
        File.WriteAllText(Path.Combine(f.Primary, "Arrow"), "keep");
        File.WriteAllText(Path.Combine(f.Primary, "mine.png"), "mine");
        service.Refresh();
        Assert.Empty(service.GetIcons("Arrow"));
        Assert.Equal("mine", Assert.Single(service.GetIcons()).Name);
    }

    [Fact]
    public void DeveloperArrows_ExplicitRootUiIsolationAndDistributionNeverBorrowCheckoutFiles()
    {
        using var f = new IconFixture();
        Assert.Empty(new IconDrawingService(rootDirectory: Path.Combine(f.Work, "explicit")).GetIcons());
        Environment.SetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable, Path.Combine(f.Work, "isolated"));
        Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, "1");
        Assert.Empty(new IconDrawingService().GetIcons());
        Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, null);
        string dist = Path.Combine(f.Work, "installed");
        string arrows = Directory.CreateDirectory(Path.Combine(dist, "Data", "Drawings", "Icon", "Arrow")).FullName;
        File.Copy(Path.Combine(f.OutputArrows, "west.svg"), Path.Combine(arrows, "west.svg"));
        File.Copy(Path.Combine(f.OutputArrows, "east.svg"), Path.Combine(arrows, "mine.svg"));
        IconFixture.SetBase(dist);
        var service = new IconDrawingService();
        Assert.Equal(new[] { "mine", "west" }, service.GetIcons("Arrow").Select(i => i.Name));
        Assert.All(service.GetIcons(), i => Assert.Equal(arrows, Path.GetDirectoryName(i.FullPath)));
        Assert.Null(service.GetSkiaBitmap(IconFixture.North));
        Assert.Null(service.GetSkiaBitmap(Path.Combine(f.OutputArrows, "north.svg")));
    }

    [Fact]
    public void DeveloperArrows_LinkedOutputGroupCannotExposeItsTarget()
    {
        using var f = new IconFixture();
        string outside = Path.Combine(f.Work, "other");
        Directory.CreateDirectory(outside);
        File.Copy(Path.Combine(f.Assets, "north.svg"), Path.Combine(outside, "north.svg"));
        Directory.Delete(f.OutputArrows, recursive: true);
        if (OperatingSystem.IsWindows())
        {
            // A local junction does not require the machine's symbolic-link privilege.
            var info = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
                { UseShellExecute = false, CreateNoWindow = true };
            info.Arguments = $"/d /c mklink /J \"{f.OutputArrows}\" \"{outside}\"";
            using var process = System.Diagnostics.Process.Start(info)!;
            Assert.True(process.WaitForExit(10000));
            Assert.Equal(0, process.ExitCode);
        }
        else Directory.CreateSymbolicLink(f.OutputArrows, outside);
        try
        {
            var service = new IconDrawingService();
            Assert.Empty(service.GetIcons("Arrow"));
            Assert.Null(service.GetSkiaBitmap(IconFixture.North));
            Assert.Null(service.GetSkiaBitmap(Path.Combine(f.OutputArrows, "north.svg")));
        }
        finally { Directory.Delete(f.OutputArrows); }
    }

    [Fact]
    public void DeveloperArrows_RefreshRebindsSelectionToCurrentPhysicalItemAndCase()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        var service = new IconDrawingService();
        var chartVm = new ChartViewModel();
        var sidebar = new DrawingToolSidebarViewModel(
            chartVm,
            new DrawingObjectsViewModel(chartVm, new StockAnalyzer.Tests.Backtest.SynchronousDispatcherService()),
            service);
        var cat = Assert.Single(sidebar.Categories.Where(c => c.IsIconCategory));
        sidebar.OpenCategory(cat);
        sidebar.SelectedIconGroup = Assert.Single(sidebar.IconGroups.Where(g => g.Key == "Arrow"));
        var north = Assert.Single(cat.Tools.Where(t => t.IconInfo!.Name == "north"));
        sidebar.SelectTool(north);
        Assert.Equal(Path.Combine(f.OutputArrows, "north.svg"), service.ActiveIcon!.FullPath);
        using var defaultBmp = SvgIconDecoder.RenderToSkBitmap(service.ActiveIcon.FullPath);
        string defaultHash = ImageHash(defaultBmp!);
        Assert.Equal(defaultHash, ImageHash(service.GetSkiaBitmap(IconFixture.North)!));
        Assert.Equal(defaultHash, ThumbnailHash(service.GetAvaloniaBitmap(IconFixture.North)!));
        string primary = Path.Combine(Directory.CreateDirectory(Path.Combine(f.Primary, "Arrow")).FullName, "NORTH.svg");
        File.Copy(Path.Combine(f.Assets, "east.svg"), primary);
        service.Refresh();
        var chosen = Assert.Single(service.GetIcons("Arrow"), i => string.Equals(i.Name, "north", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(primary, chosen.FullPath);
        Assert.Same(chosen, service.ActiveIcon);
        sidebar.OpenCategory(cat);
        sidebar.SelectedIconGroup = Assert.Single(sidebar.IconGroups.Where(g => g.Key == "Arrow"));
        var selected = Assert.Single(cat.Tools.Where(t => t.IsSelected));
        Assert.Equal(chosen.RelativePath, selected.IconInfo!.RelativePath);
        Assert.Equal(primary, selected.IconInfo.FullPath);
        using var overrideBmp = SvgIconDecoder.RenderToSkBitmap(primary);
        string overrideHash = ImageHash(overrideBmp!);
        Assert.NotEqual(defaultHash, overrideHash);
        Assert.Equal(overrideHash, ImageHash(service.GetSkiaBitmap(selected.IconInfo.RelativePath)!));
        Assert.Equal(overrideHash, ThumbnailHash(service.GetAvaloniaBitmap(selected.IconInfo.RelativePath)!));
        File.Delete(primary);
        service.Refresh();
        Assert.Equal(Path.Combine(f.OutputArrows, "north.svg"), service.ActiveIcon!.FullPath);
        Assert.Equal(IconFixture.North, service.ActiveIcon.RelativePath);
        Assert.Equal(defaultHash, ImageHash(service.GetSkiaBitmap(service.ActiveIcon.RelativePath)!));
        Assert.Equal(defaultHash, ThumbnailHash(service.GetAvaloniaBitmap(service.ActiveIcon.RelativePath)!));
        _output.WriteLine($"override={chosen.RelativePath}; selected={selected.IconInfo.RelativePath}; fallback={service.ActiveIcon.RelativePath}; default/both={defaultHash}; override/both={overrideHash}; restored/both={defaultHash}");
        File.Delete(Path.Combine(f.OutputArrows, "north.svg"));
        service.Refresh();
        Assert.Null(service.ActiveIcon);
        Assert.DoesNotContain(service.GetIcons("Arrow"), i => string.Equals(i.Name, "north", StringComparison.OrdinalIgnoreCase));
        File.Copy(Path.Combine(f.Assets, "north.svg"), Path.Combine(f.OutputArrows, "north.svg"));
        service.Refresh();
        Assert.Null(service.ActiveIcon); // restoring a removed item must not select it
        Assert.Equal(8, service.GetIcons("Arrow").Count);
    }

    [Fact]
    public void DeveloperArrows_IndividualUnreadableAssetsAreExcludedWithoutLosingOtherArrows()
    {
        using var f = new IconFixture();
        var service = new IconDrawingService();
        string output = Path.Combine(f.OutputArrows, "north.svg");
        string source = Path.Combine(f.Assets, "south.svg");
        using (var inaccessible = new FileStream(output, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => File.OpenRead(output));
            Assert.Equal(7, service.GetIcons("Arrow").Count);
            Assert.DoesNotContain(service.GetIcons("Arrow"), i => i.Name == "north");
        }
        using (var inaccessible = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => File.OpenRead(source));
            service.Refresh();
            Assert.Equal(7, service.GetIcons("Arrow").Count);
            Assert.DoesNotContain(service.GetIcons("Arrow"), i => i.Name == "south");
            Assert.Contains(service.GetIcons("Arrow"), i => i.Name == "north");
        }
        service.Refresh();
        Assert.Equal(8, service.GetIcons("Arrow").Count);
    }

    [Fact]
    public void DeveloperArrowIds_OmitAmbiguousLogicalIdsButPreserveUniquePrimaryItems()
    {
        using var f = new IconFixture();
        // Two actual, distinct standard files represent distinct physical items with
        // one logical saved ID. The service uses this same reducer before fallback.
        string lower = Path.Combine("Arrow", "north.svg");
        string upper = Path.Combine("arrow", "NORTH.svg");
        var first = new IconItemInfo(lower, Path.Combine(f.Assets, "north.svg"), "north", "Arrow");
        var second = new IconItemInfo(upper, Path.Combine(f.Assets, "east.svg"), "NORTH", "arrow");
        var retained = new IconItemInfo(Path.Combine("Arrow", "south.svg"), Path.Combine(f.Assets, "south.svg"), "south", "Arrow");
        var items = new List<IconItemInfo> { first, second, retained };
        var rejected = IconDrawingService.ExcludeAmbiguousArrowIds(items);
        Assert.Single(rejected);
        Assert.Contains(lower, rejected);
        Assert.True(rejected.Contains(upper));
        Assert.Same(retained, Assert.Single(items));

        string primary = Directory.CreateDirectory(Path.Combine(f.Primary, "Arrow")).FullName;
        string a = Path.Combine(primary, "north.svg"), b = Path.Combine(primary, "NORTH.svg");
        File.Copy(first.FullPath, a);
        if (File.Exists(b))
        {
            _output.WriteLine("Case-insensitive test filesystem: collision reducer tested directly; physical case-distinct pair unavailable.");
            Assert.Single(new IconDrawingService().GetIcons("Arrow"), i => string.Equals(i.Name, "north", StringComparison.OrdinalIgnoreCase));
            return;
        }

        var service = new IconDrawingService();
        service.ActiveIcon = Assert.Single(service.GetIcons("Arrow"), i => string.Equals(i.Name, "north", StringComparison.OrdinalIgnoreCase));
        File.Copy(second.FullPath, b);
        service.Refresh();
        Assert.Null(service.ActiveIcon);
        Assert.Equal(7, service.GetIcons("Arrow").Count);
        Assert.DoesNotContain(service.GetIcons(), i => string.Equals(i.RelativePath, lower, StringComparison.OrdinalIgnoreCase));
        Assert.Null(service.GetSkiaBitmap(lower));
        Assert.Null(service.GetSkiaBitmap(upper));
        Assert.Null(service.GetAvaloniaBitmap(lower));
        Assert.Null(service.GetAvaloniaBitmap(upper));
        Assert.Null(service.GetSkiaBitmap(Path.Combine(f.OutputArrows, "north.svg")));
        Assert.Null(service.GetAvaloniaBitmap(Path.Combine(f.OutputArrows, "north.svg")));
    }

    [Fact]
    public void DeveloperArrows_CurrentAccessAndNonRegularPrimaryNeverBorrowTheStandard()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        var service = new IconDrawingService();
        string id = IconFixture.North;
        string output = Path.Combine(f.OutputArrows, "north.svg");
        string source = Path.Combine(f.Assets, "north.svg");
        using var standard = SvgIconDecoder.RenderToSkBitmap(output);
        string expected = ImageHash(standard!);
        Assert.Equal(8, service.GetIcons("Arrow").Count);

        // The candidate was already enumerated. Both readers must recheck current access.
        using (var locked = new FileStream(output, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => File.OpenRead(output));
            Assert.Null(service.GetSkiaBitmap(id));
            Assert.Null(service.GetAvaloniaBitmap(id));
            Assert.Null(service.GetSkiaBitmap(output));
            Assert.Null(service.GetAvaloniaBitmap(output));
            service.Refresh();
            Assert.Equal(7, service.GetIcons("Arrow").Count);
        }
        service.Refresh();
        Assert.Equal(expected, ImageHash(service.GetSkiaBitmap(id)!));
        Assert.Equal(expected, ThumbnailHash(service.GetAvaloniaBitmap(output)!));
        using (var locked = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => File.OpenRead(source));
            Assert.Null(service.GetSkiaBitmap(id));
            Assert.Null(service.GetAvaloniaBitmap(id));
            service.Refresh();
            Assert.Equal(7, service.GetIcons("Arrow").Count);
        }
        service.Refresh();

        string primary = Path.Combine(Directory.CreateDirectory(Path.Combine(f.Primary, "Arrow")).FullName, "north.svg");
        File.Copy(Path.Combine(f.Assets, "east.svg"), primary);
        using (var locked = new FileStream(primary, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => File.OpenRead(primary));
            Assert.Null(service.GetSkiaBitmap(id));
            Assert.Null(service.GetAvaloniaBitmap(id));
            service.Refresh();
            Assert.Equal(7, service.GetIcons("Arrow").Count);
            Assert.Null(service.GetSkiaBitmap(output));
        }
        service.Refresh();
        using var own = SvgIconDecoder.RenderToSkBitmap(primary);
        string ownHash = ImageHash(own!);
        Assert.NotEqual(expected, ownHash);
        Assert.Equal(ownHash, ImageHash(service.GetSkiaBitmap(id)!));
        Assert.Equal(ownHash, ThumbnailHash(service.GetAvaloniaBitmap(id)!));

        // Entry exists but is not a regular file: it does not mean "missing".
        File.Delete(primary);
        Directory.CreateDirectory(primary);
        service.Refresh();
        Assert.Equal(7, service.GetIcons("Arrow").Count);
        Assert.Null(service.GetSkiaBitmap(id));
        Assert.Null(service.GetAvaloniaBitmap(id));
        Assert.Null(service.GetAvaloniaBitmap(output));
        Assert.True(Directory.Exists(primary));
        Directory.Delete(primary);
        File.Delete(output);
        Directory.CreateDirectory(output);
        service.Refresh();
        Assert.Equal(7, service.GetIcons("Arrow").Count);
        Assert.Null(service.GetSkiaBitmap(id));
        Assert.Null(service.GetAvaloniaBitmap(id));
        Directory.Delete(output);
        File.Copy(source, output);
        service.Refresh();
        Assert.Equal(8, service.GetIcons("Arrow").Count);
        Assert.Equal(expected, ImageHash(service.GetSkiaBitmap(id)!));
        Assert.Equal(expected, ThumbnailHash(service.GetAvaloniaBitmap(id)!));
        Assert.False(File.Exists(primary));
        _output.WriteLine($"current read guards=source/output/primary; standard={expected}; primary={ownHash}; missing-primary-restored={expected}; rejected directories=2");
    }

    [Fact]
    public void SharedRegularFilePredicate_UsesPosixTypeOrFailsClosedOnUnsupportedPlatform()
    {
        using var f = new IconFixture();
        string ordinary = Path.Combine(f.Assets, "north.svg");
        string missing = Path.Combine(f.Assets, "missing.svg");
        Assert.False(UnixPrivateDirectoryValidator.IsRegularFile(missing));
        Assert.False(UnixPrivateDirectoryValidator.IsRegularFile(f.Assets));
        Assert.False(UnixPrivateDirectoryValidator.IsRegularFile(ordinary + "\0suffix"));
        var architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture;
        if (!(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) ||
            architecture is not (System.Runtime.InteropServices.Architecture.X64 or System.Runtime.InteropServices.Architecture.Arm64))
        {
            Assert.False(UnixPrivateDirectoryValidator.IsRegularFile(ordinary));
            _output.WriteLine("Unsupported host rejects the Unix predicate; POSIX regular/FIFO/link classification not executed.");
            return;
        }

        Assert.True(UnixPrivateDirectoryValidator.IsRegularFile(ordinary));
        string link = Path.Combine(f.Assets, "link.svg");
        File.CreateSymbolicLink(link, ordinary);
        Assert.False(UnixPrivateDirectoryValidator.IsRegularFile(link));
        string fifo = Path.Combine(f.Assets, "fifo.svg");
        const uint ownerReadWrite = 0x180; // POSIX 0600
        Assert.Equal(0, CreateFifo(fifo, ownerReadWrite));
        Assert.False(UnixPrivateDirectoryValidator.IsRegularFile(fifo)); // never open the FIFO
        string north = Path.Combine(f.OutputArrows, "north.svg");
        File.Delete(north);
        Assert.Equal(0, CreateFifo(north, ownerReadWrite));
        var service = new IconDrawingService();
        Assert.Equal(7, service.GetIcons("Arrow").Count);
        Assert.Null(service.GetSkiaBitmap(IconFixture.North));
        Assert.Null(service.GetAvaloniaBitmap(IconFixture.North));
        _output.WriteLine("POSIX ordinary/directory/missing/link/FIFO and service FIFO exclusion passed.");
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int CreateFifo(string path, uint mode);

    [Fact]
    public void DeveloperArrowEntryRule_CountsDirectoriesInSvgCollisionsAndPreservesNonSvg()
    {
        using var f = new IconFixture();
        string normal = Path.Combine(f.Assets, "north.svg");
        string directory = Directory.CreateDirectory(Path.Combine(f.Work, "NORTH.svg")).FullName;
        string other = Path.Combine(f.Assets, "south.svg");
        // Real distinct physical entries given the colliding logical IDs that a
        // case-sensitive Arrow directory would return (including the directory).
        var fileItem = new IconItemInfo(Path.Combine("Arrow", "north.svg"), normal, "north", "Arrow");
        var dirItem = new IconItemInfo(Path.Combine("arrow", "NORTH.svg"), directory, "NORTH", "arrow");
        var unique = new IconItemInfo(Path.Combine("Arrow", "south.svg"), other, "south", "Arrow");
        string png1 = Path.Combine(f.Work, "p1.png"), png2 = Path.Combine(f.Work, "p2.png");
        File.WriteAllBytes(png1, [1]); File.WriteAllBytes(png2, [2]);
        var legacy1 = new IconItemInfo(Path.Combine("Arrow", "logo.png"), png1, "logo", "Arrow");
        var legacy2 = new IconItemInfo(Path.Combine("arrow", "LOGO.png"), png2, "LOGO", "arrow");
        var entries = new List<IconItemInfo> { fileItem, dirItem, unique, legacy1, legacy2 };
        var ambiguous = IconDrawingService.ExcludeAmbiguousArrowIds(entries);
        Assert.Single(ambiguous);
        Assert.True(ambiguous.Contains(fileItem.RelativePath));
        Assert.True(ambiguous.Contains(dirItem.RelativePath));
        Assert.Equal(new[] { unique, legacy1, legacy2 }, entries);

        string primary = Directory.CreateDirectory(Path.Combine(f.Primary, "Arrow")).FullName;
        string a = Path.Combine(primary, "north.svg"), b = Path.Combine(primary, "NORTH.svg");
        File.Copy(normal, a);
        if (File.Exists(b))
        {
            _output.WriteLine("Physical case-distinct file/directory pair unavailable on this filesystem; real entry reducer exercised.");
            Assert.Single(new IconDrawingService().GetIcons("Arrow"), i => string.Equals(i.Name, "north", StringComparison.OrdinalIgnoreCase));
            return;
        }
        Directory.CreateDirectory(b);
        var service = new IconDrawingService();
        Assert.Equal(7, service.GetIcons("Arrow").Count);
        Assert.DoesNotContain(service.GetIcons(), i => string.Equals(i.RelativePath, IconFixture.North, StringComparison.OrdinalIgnoreCase));
        foreach (var id in new[] { IconFixture.North, Path.Combine("Arrow", "NORTH.svg") })
        {
            Assert.Null(service.GetSkiaBitmap(id));
            Assert.Null(service.GetAvaloniaBitmap(id));
        }
        File.Copy(png1, Path.Combine(primary, "logo.png"));
        File.Copy(png2, Path.Combine(primary, "LOGO.png"));
        service.Refresh();
        Assert.Equal(2, service.GetIcons("Arrow").Count(i => string.Equals(i.Name, "logo", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(Path.Combine(primary, "logo.png"), service.ResolveFullPath(Path.Combine("Arrow", "logo.png")));
        Assert.Equal(Path.Combine(primary, "LOGO.png"), service.ResolveFullPath(Path.Combine("Arrow", "LOGO.png")));
    }

    [Fact]
    public void DeveloperArrowNormalizedRelativeIdUsesSameCandidateRuleWithoutEscapingRoot()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        var service = new IconDrawingService();
        string id = Path.Combine("Arrow", "..", "Arrow", "north.svg");
        string output = Path.Combine(f.OutputArrows, "north.svg");
        string outside = Path.GetRelativePath(f.Primary, output);
        using var standard = SvgIconDecoder.RenderToSkBitmap(output);
        string stdHash = ImageHash(standard!);
        Assert.Equal(output, service.ResolveFullPath(id));
        Assert.Equal(stdHash, ImageHash(service.GetSkiaBitmap(id)!));
        Assert.Equal(stdHash, ThumbnailHash(service.GetAvaloniaBitmap(id)!));
        Assert.Null(service.ResolveFullPath(outside));
        Assert.Null(service.GetSkiaBitmap(outside));
        Assert.Null(service.GetAvaloniaBitmap(outside));

        string primary = Path.Combine(Directory.CreateDirectory(Path.Combine(f.Primary, "Arrow")).FullName, "north.svg");
        File.Copy(Path.Combine(f.Assets, "east.svg"), primary);
        service.Refresh();
        Assert.Equal(primary, service.ResolveFullPath(id));
        using (var locked = new FileStream(primary, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => File.OpenRead(primary));
            Assert.Null(service.ResolveFullPath(id));
            Assert.Null(service.GetSkiaBitmap(id));
            Assert.Null(service.GetAvaloniaBitmap(id));
            service.Refresh();
            Assert.DoesNotContain(service.GetIcons("Arrow"), i => i.Name == "north");
        }
        service.Refresh();
        using var own = SvgIconDecoder.RenderToSkBitmap(primary);
        string ownerHash = ImageHash(own!);
        Assert.NotEqual(stdHash, ownerHash);
        Assert.Equal(ownerHash, ImageHash(service.GetSkiaBitmap(id)!));
        Assert.Equal(ownerHash, ThumbnailHash(service.GetAvaloniaBitmap(id)!));
        File.Delete(primary);
        Directory.CreateDirectory(primary);
        service.Refresh();
        Assert.Null(service.ResolveFullPath(id));
        Assert.Null(service.GetSkiaBitmap(id));
        Assert.Null(service.GetAvaloniaBitmap(id));
        Directory.Delete(primary);
        service.Refresh();
        Assert.Equal(stdHash, ImageHash(service.GetSkiaBitmap(id)!));
        Assert.Equal(stdHash, ThumbnailHash(service.GetAvaloniaBitmap(id)!));
        _output.WriteLine($"normalized={id}; fallback/both={stdHash}; primary/both={ownerHash}; outside=reject; ineligible-primary=reject");
    }

    [Theory]
    [InlineData("explicit")]
    [InlineData("installed")]
    [InlineData("developer-nonsvg")]
    public void RefreshPreservesLegacySelectionReferencesForExplicitInstalledAndNonSvgItems(string mode)
    {
        using var f = new IconFixture();
        string file;
        IconDrawingService service;
        if (mode == "explicit")
        {
            string root = Directory.CreateDirectory(Path.Combine(f.Work, "explicit")).FullName;
            file = Path.Combine(root, "north.svg");
            File.Copy(Path.Combine(f.Assets, "north.svg"), file);
            service = new IconDrawingService(rootDirectory: root);
        }
        else if (mode == "installed")
        {
            string installed = Path.Combine(f.Work, "installed");
            string root = Directory.CreateDirectory(Path.Combine(installed, "Data", "Drawings", "Icon", "Arrow")).FullName;
            file = Path.Combine(root, "north.svg");
            File.Copy(Path.Combine(f.Assets, "north.svg"), file);
            IconFixture.SetBase(installed);
            service = new IconDrawingService();
        }
        else
        {
            string root = Directory.CreateDirectory(Path.Combine(f.Primary, "Arrow")).FullName;
            file = Path.Combine(root, "legacy.png");
            File.WriteAllBytes(file, [1, 2, 3]);
            service = new IconDrawingService();
        }
        var selected = Assert.Single(service.GetIcons(), i => i.FullPath == file);
        service.ActiveIcon = selected;
        service.Refresh();
        // The ordinary scanner kept a valid previous selection instance.
        Assert.Same(selected, service.ActiveIcon);
        File.Delete(file);
        service.Refresh();
        Assert.Null(service.ActiveIcon);
    }

    [Theory]
    [InlineData("explicit")]
    [InlineData("installed")]
    public void LegacyRefreshRootFailurePreservesPriorSelection(string mode)
    {
        using var f = new IconFixture();
        string root;
        IconDrawingService service;
        if (mode == "explicit")
        {
            root = Directory.CreateDirectory(Path.Combine(f.Work, "explicit")).FullName;
            service = new IconDrawingService(rootDirectory: root);
        }
        else
        {
            string installed = Path.Combine(f.Work, "installed");
            root = Directory.CreateDirectory(Path.Combine(installed, "Data", "Drawings", "Icon")).FullName;
            IconFixture.SetBase(installed);
            service = new IconDrawingService();
        }
        string file = Path.Combine(root, "north.svg");
        File.Copy(Path.Combine(f.Assets, "north.svg"), file);
        var selected = Assert.Single(service.GetIcons());
        service.ActiveIcon = selected;
        File.Delete(file);
        Directory.Delete(root);
        File.WriteAllText(root, "cannot create directory");
        service.Refresh();
        Assert.Empty(service.GetIcons());
        Assert.Same(selected, service.ActiveIcon);
    }

    [Fact]
    public void DeveloperSvgSnapshotKeepsReadableArrowWhenEarlierUnrelatedDirectoryCannotBeEnumerated()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        string primary = Directory.CreateDirectory(Path.Combine(f.Primary, "Arrow")).FullName;
        string path = Path.Combine(primary, "north.svg");
        File.Copy(Path.Combine(f.Assets, "east.svg"), path);
        string rootIcon = Path.Combine(f.Primary, "legacy.png");
        File.WriteAllBytes(rootIcon, [1, 2, 3]);
        string target = Directory.CreateDirectory(Path.Combine(f.Work, "unrelated-target")).FullName;
        string broken = Path.Combine(f.Primary, "A0-broken");
        if (OperatingSystem.IsWindows())
        {
            var info = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
                { UseShellExecute = false, CreateNoWindow = true };
            info.Arguments = $"/d /c mklink /J \"{broken}\" \"{target}\"";
            using var process = System.Diagnostics.Process.Start(info)!;
            Assert.True(process.WaitForExit(10000));
            Assert.Equal(0, process.ExitCode);
        }
        else Directory.CreateSymbolicLink(broken, target);
        try
        {
            Directory.Delete(target);
            bool enumerated = Directory.EnumerateDirectories(f.Primary).Contains(broken);
            if (enumerated)
                Assert.ThrowsAny<IOException>(() => Directory.EnumerateFiles(broken).ToArray());

            var service = new IconDrawingService();
            using var own = SvgIconDecoder.RenderToSkBitmap(path);
            string hash = ImageHash(own!);
            Assert.Equal(hash, ImageHash(service.GetSkiaBitmap(IconFixture.North)!));
            Assert.Equal(hash, ThumbnailHash(service.GetAvaloniaBitmap(IconFixture.North)!));
            Assert.Equal(path, Assert.Single(service.GetIcons("Arrow"), i => i.Name == "north").FullPath);
            Assert.Equal(8, service.GetIcons("Arrow").Count);
            Assert.Equal(rootIcon, Assert.Single(service.GetIcons(), i => i.Name == "legacy").FullPath);
            _output.WriteLine($"unrelated-directory-enumerated={enumerated}; current primary/both={hash}; Arrow=8; legacy=preserved");
        }
        finally { Directory.Delete(broken); }
    }

    private class MockCountingIconService : IIconDrawingService
    {
        public int CallCount { get; private set; }
        public IconItemInfo? ActiveIcon { get; set; }

        public IReadOnlyList<IconGroupInfo> GetGroups() => Array.Empty<IconGroupInfo>();
        public IReadOnlyList<IconItemInfo> GetIcons(string? groupKey = null) => Array.Empty<IconItemInfo>();
        public SKBitmap? GetSkiaBitmap(string relativeOrFullPath)
        {
            CallCount++;
            return null; // Simulate missing or invalid icon
        }
        public global::Avalonia.Media.Imaging.Bitmap? GetAvaloniaBitmap(string relativeOrFullPath) => null;
        public void Refresh() { }
    }

    [Fact]
    public void IconObject_NegativeCache_CallsGetSkiaBitmapAtMostOnceForMissingOrInvalidPath()
    {
        var mockService = new MockCountingIconService();
        var prevService = DrawingThemeContext.IconDrawingService;
        try
        {
            DrawingThemeContext.IconDrawingService = mockService;

            var pt = new ChartPoint(new DateTime(2025, 1, 1), 100m);
            using var iconObj = new IconObject(pt, "non_existent.png", "test");

            var transform = new DummyCoordinateTransform();
            using var surface = SKSurface.Create(new SKImageInfo(800, 600));
            var canvas = surface.Canvas;

            // Render multiple frames
            for (int i = 0; i < 60; i++)
            {
                iconObj.Render(canvas, transform);
                iconObj.HitTest(new Point(10, 10), transform);
            }

            Assert.Equal(1, mockService.CallCount);

            // Change path resets negative cache
            iconObj.IconPath = "another_missing.png";
            iconObj.Render(canvas, transform);
            Assert.Equal(2, mockService.CallCount);
        }
        finally
        {
            DrawingThemeContext.IconDrawingService = prevService;
        }
    }
    private static (long Bytes, int G0, int G1, int G2) MeasureIconOperation(Action action)
    {
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long start = GC.GetAllocatedBytesForCurrentThread();
        action();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        return (allocated, GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2);
    }

    private static string PaintHash(IconObject icon, SKSurface surface, DummyCoordinateTransform transform)
    {
        surface.Canvas.Clear(SKColors.Transparent);
        icon.Render(surface.Canvas, transform);
        using var image = surface.Snapshot();
        using var pixels = SKBitmap.FromImage(image);
        return ImageHash(pixels);
    }

    [Theory]
    [InlineData(false, "north.svg")]
    [InlineData(true, "north.svg")]
    [InlineData(false, "east.svg")]
    [InlineData(true, "missing.svg")]
    [InlineData(false, "refused.svg")]
    public void M01_ColdDeveloperOperationsDoNotAcquireOrAllocate(bool hitFirst, string name)
        => VerifyColdDeveloperOperations(hitFirst, name, name, absolute: false);

    [Theory]
    [InlineData(false, "north.svg/.", false)]
    [InlineData(true, "north.svg/.", false)]
    [InlineData(false, "north.svg/unused/..", false)]
    [InlineData(true, "north.svg/unused/..", false)]
    [InlineData(false, "NORTH.svg/.", false)]
    [InlineData(true, "NORTH.svg/.", false)]
    [InlineData(false, "north.svg/.", true)]
    [InlineData(true, "north.svg/.", true)]
    public void M01_NormalizedAliasDoesNotAcquireOrAllocate(bool hitFirst, string alias, bool absolute)
        => VerifyColdDeveloperOperations(hitFirst, "north.svg", alias, absolute);

    private void VerifyColdDeveloperOperations(bool hitFirst, string name, string alias, bool absolute)
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        string primary = Directory.CreateDirectory(Path.Combine(f.Primary, "Arrow")).FullName;
        File.Copy(Path.Combine(f.Assets, "east.svg"), Path.Combine(primary, "east.svg"));
        Directory.CreateDirectory(Path.Combine(primary, "refused.svg"));
        string id = absolute ? Path.Combine(f.OutputArrows, alias) : Path.Combine("Arrow", alias);
        var pt = new ChartPoint(new DateTime(2025, 1, 11), 500m);
        var transform = new DummyCoordinateTransform();
        var point = new Point(100, 100);
        using var surface = SKSurface.Create(new SKImageInfo(256, 256));
        var canvas = surface.Canvas;
        var previous = DrawingThemeContext.IconDrawingService;
        try
        {
            DrawingThemeContext.IconDrawingService = new IconDrawingService();
            using var warm = new IconObject(pt, id) { IsSelected = true, FontSize = 40, FontOpacity = 60, FontColor = global::Avalonia.Media.Colors.Orange };
            IconObject obj = warm;
            bool hit = false;
            Action render = () => obj.Render(canvas, transform);
            Action testHit = () => hit = obj.HitTest(point, transform);
            Action render60 = () => { for (int i = 0; i < 60; i++) render(); };
            Action hit60 = () => { for (int i = 0; i < 60; i++) testHit(); };
            // Warm the exact delegates and Skia binding on a separate object.
            MeasureIconOperation(render);
            MeasureIconOperation(testHit);
            MeasureIconOperation(render60);
            MeasureIconOperation(hit60);
            using var expectedImage = name == "north.svg" ? SvgIconDecoder.RenderToSkBitmap(Path.Combine(f.OutputArrows, name))
                : name == "east.svg" ? SvgIconDecoder.RenderToSkBitmap(Path.Combine(primary, name)) : null;
            using var expected = new IconObject(pt) { IsSelected = true, FontSize = 40, FontOpacity = 60, FontColor = global::Avalonia.Media.Colors.Orange };
            expected.SetBitmap(expectedImage);
            string expectedHash = PaintHash(expected, surface, transform);
            var service = new IconDrawingService();
            DrawingThemeContext.IconDrawingService = service;
            var initial = service.AcquisitionCounts;
            Action prepare = () => obj = new IconObject(pt, id) { IsSelected = true, FontSize = 40, FontOpacity = 60, FontColor = global::Avalonia.Media.Colors.Orange };
            var prep = MeasureIconOperation(prepare);
            using (obj)
            {
                var afterPrep = service.AcquisitionCounts;
                Action first = hitFirst ? testHit : render, second = hitFirst ? render : testHit;
                var firstMeasure = MeasureIconOperation(first); var firstCounts = service.AcquisitionCounts;
                var secondMeasure = MeasureIconOperation(second); var secondCounts = service.AcquisitionCounts;
                var repeatRender = MeasureIconOperation(render60); var renderCounts = service.AcquisitionCounts;
                var repeatHit = MeasureIconOperation(hit60); var hitCounts = service.AcquisitionCounts;
                string actualHash = PaintHash(obj, surface, transform);
                _output.WriteLine($"id={id}; hitFirst={hitFirst}; roots/checkouts/scan/primary/source/output/decode {initial} -> {afterPrep} -> {firstCounts} -> {secondCounts} -> {renderCounts} -> {hitCounts}; prep={prep}; first={firstMeasure}; second={secondMeasure}; render60={repeatRender}; hit60={repeatHit}; actual={actualHash}; expected={expectedHash}");
                Assert.Equal(expectedHash, actualHash);
                Assert.True(hit);
                foreach (var p in new[] { new Point(79, 100), new Point(80, 100), new Point(119, 100), new Point(120, 100), new Point(100, 121) })
                    Assert.Equal(expected.HitTest(p, transform, 0), obj.HitTest(p, transform, 0));
                Assert.True(afterPrep.Primary > initial.Primary, "Developer image eligibility must be resolved during preparation");
                Assert.Equal(afterPrep, firstCounts);
                Assert.Equal(afterPrep, secondCounts);
                Assert.Equal(afterPrep, renderCounts);
                Assert.Equal(afterPrep, hitCounts);
                foreach (var v in new[] { firstMeasure, secondMeasure, repeatRender, repeatHit })
                    Assert.Equal((0L, 0, 0, 0), v);
            }
        }
        finally { DrawingThemeContext.IconDrawingService = previous; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void M01_DistributionColdSingleReadKeepsSelectionAndAvoidsList(bool avalonia)
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        string dist = Directory.CreateDirectory(Path.Combine(f.Work, "installed")).FullName;
        string path = Path.Combine(dist, "Data", "Drawings", "Icon", IconFixture.North);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Path.Combine(f.Assets, "east.svg"), path);
        IconFixture.SetBase(dist);
        var service = new IconDrawingService();
        var sentinel = new IconItemInfo("missing.svg", path, "missing", IconDrawingService.AllGroupKey);
        service.ActiveIcon = sentinel;
        using var expectedImage = SvgIconDecoder.RenderToSkBitmap(path);
        string expected = ImageHash(expectedImage!);
        string actual = avalonia ? ThumbnailHash(service.GetAvaloniaBitmap(IconFixture.North)!) : ImageHash(service.GetSkiaBitmap(IconFixture.North)!);
        var cold = service.AcquisitionCounts;
        bool retained = ReferenceEquals(service.ActiveIcon, sentinel);
        Assert.Single(service.GetIcons());
        var afterList = service.AcquisitionCounts;
        _output.WriteLine($"avalonia={avalonia}; cold={cold}; afterList={afterList}; retained={retained}; actual={actual}; expected={expected}");
        Assert.Equal(expected, actual);
        Assert.True(retained, "Cold single-image access must not clear ActiveIcon");
        Assert.Null(service.ActiveIcon);
        Assert.Equal((1, 0, 0, 0, 0, 0, 1), cold);
        Assert.Equal(1, afterList.Scans);
        Assert.Equal(0, afterList.Checkouts);
    }

    [Fact]
    public void M01_DistributionObjectDefersCreationAndConsumesOnlyOneRootDecision()
        => VerifyDistributionObjectDefersCreation(IconFixture.North);

    [Theory]
    [InlineData("north.svg/.")]
    [InlineData("north.svg/unused/..")]
    public void M01_DistributionNormalizedAliasDefersCreation(string alias)
        => VerifyDistributionObjectDefersCreation(Path.Combine("Arrow", alias));

    private void VerifyDistributionObjectDefersCreation(string id)
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture(Environment.GetEnvironmentVariable("SA_M01_FIXTURE_ROOT"));
        string dist = Directory.CreateDirectory(Path.Combine(f.Work, "empty-install")).FullName;
        IconFixture.SetBase(dist);
        var previous = DrawingThemeContext.IconDrawingService;
        try
        {
            var service = new IconDrawingService();
            DrawingThemeContext.IconDrawingService = service;
            var pt = new ChartPoint(new DateTime(2025, 1, 11), 500m);
            string root = Path.Combine(dist, "Data", "Drawings", "Icon");
            Assert.Equal(root, PathDiscovery.ResolveDataPathWithoutCreating(null, "Data/Drawings/Icon"));
            using var obj = new IconObject(pt, id);
            Assert.False(Directory.Exists(Path.Combine(dist, "Data")));
            Assert.Equal((1, 0, 0, 0, 0, 0, 0), service.AcquisitionCounts);
            using var surface = SKSurface.Create(new SKImageInfo(256, 256));
            var transform = new DummyCoordinateTransform();
            using var expected = new IconObject(pt);
            expected.SetBitmap(null);
            string missing = PaintHash(expected, surface, transform);
            Assert.Equal(missing, PaintHash(obj, surface, transform));
            Assert.True(Directory.Exists(root));
            Assert.Equal((1, 0, 0, 0, 0, 0, 0), service.AcquisitionCounts);
            // A new object may see the first subsequently installed image; the
            // original negative cache is still retained.
            string path = Path.Combine(root, IconFixture.North);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(f.Assets, "north.svg"), path);
            using var actual = new IconObject(pt, id);
            using var bitmap = SvgIconDecoder.RenderToSkBitmap(path);
            expected.SetBitmap(bitmap);
            string expectedHash = PaintHash(expected, surface, transform);
            Assert.Equal(expectedHash, PaintHash(actual, surface, transform));
            Assert.Equal(missing, PaintHash(obj, surface, transform));
            Assert.Equal((2, 0, 0, 0, 0, 0, 1), service.AcquisitionCounts);
            _output.WriteLine($"distribution: absent Data at construction; first missing paint creates only resolved root, next cold object decodes once; counts={service.AcquisitionCounts}; actual={expectedHash}; missing={missing}");
        }
        finally { DrawingThemeContext.IconDrawingService = previous; }
    }

    [Fact]
    public void M01_RealPlacementRestoreCloneHistoryAndDelayPrepareBeforeFirstDraw()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        var pt = new ChartPoint(new DateTime(2025, 1, 11), 500m);
        var transform = new DummyCoordinateTransform();
        using var surface = SKSurface.Create(new SKImageInfo(256, 256));
        var previous = DrawingThemeContext.IconDrawingService;
        try
        {
            using var north = SvgIconDecoder.RenderToSkBitmap(Path.Combine(f.OutputArrows, "north.svg"));
            using var east = SvgIconDecoder.RenderToSkBitmap(Path.Combine(f.OutputArrows, "east.svg"));
            using var expected = new IconObject(pt);
            expected.SetBitmap(north);
            string northHash = PaintHash(expected, surface, transform);
            expected.SetBitmap(east);
            string eastHash = PaintHash(expected, surface, transform);
            expected.SetBitmap(null);
            string missingHash = PaintHash(expected, surface, transform);
            Assert.NotEqual(northHash, eastHash);
            Assert.NotEqual(northHash, missingHash);
            var service = new IconDrawingService();
            DrawingThemeContext.IconDrawingService = service;
            var northId = IconFixture.North;
            var eastId = Path.Combine("Arrow", "east.svg");
            service.ActiveIcon = new IconItemInfo(northId, Path.Combine(f.OutputArrows, "north.svg"), "north", "Arrow");
            var manager = new ChartObjectManager();
            var key = new DrawingDocumentKey("7203", TimeframeType.Daily);
            using var coordinator = new DrawingEditCoordinator(manager, new DrawingHistoryService(key), new DrawingDocumentSession(key));
            var behavior = DrawingToolBehaviorRegistry.GetBehavior(DrawingTool.Icon);
            var obj = Assert.IsType<IconObject>(behavior.CreateObject(pt));
            Assert.True(service.AcquisitionCounts.Primary > 0);
            Assert.True(manager.AddObject(obj));
            string stored = DrawingDocumentCodec.SerializeToJson(DrawingDocumentCodec.Capture(manager, key, 1));
            // Cold new service: restoration, not the sidebar list, triggers acquisition.
            service = new IconDrawingService();
            DrawingThemeContext.IconDrawingService = service;
            using var restoredDoc = System.Threading.Tasks.Task.Run(() =>
                DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(stored))).GetAwaiter().GetResult();
            var restored = Assert.IsType<IconObject>(Assert.Single(restoredDoc.Objects.Values.SelectMany(v => v)));
            Assert.True(service.AcquisitionCounts.Primary > 0);
            var clone = Assert.IsType<IconObject>(manager.DuplicateObject(obj.Id, TimeSpan.Zero, 0m));
            Assert.Equal(northId, clone.IconPath);
            // Actual history replay invokes the codec/materialization path.
            int rootsBeforeEdit = service.AcquisitionCounts.Roots;
            Assert.True(coordinator.ExecuteEdit(DrawingOperationKind.SettingsApply, () => obj.IconPath = eastId).IsSuccess);
            Assert.Equal(rootsBeforeEdit + 1, service.AcquisitionCounts.Roots);
            var afterSetter = service.AcquisitionCounts;
            obj.IconPath = eastId;
            Assert.Equal(afterSetter, service.AcquisitionCounts);
            Assert.True(coordinator.Undo().IsSuccess);
            var undone = manager.Objects.OfType<IconObject>().ToArray();
            Assert.Equal(2, undone.Length);
            Assert.All(undone, i => Assert.Equal(northId, i.IconPath));
            Assert.True(coordinator.Redo().IsSuccess);
            var redone = manager.Objects.OfType<IconObject>().ToArray();
            Assert.Equal(2, redone.Length);
            Assert.Contains(redone, i => i.IconPath == eastId);
            var afterHistory = service.AcquisitionCounts;
            Assert.Equal(northHash, PaintHash(restored, surface, transform));
            foreach (var i in redone)
            {
                // Duplicate positions are explicitly zero-offset.
                Assert.Equal(i.IconPath == eastId ? eastHash : northHash, PaintHash(i, surface, transform));
                Assert.True(i.HitTest(new Point(100, 100), transform));
            }
            Assert.Equal(afterHistory, service.AcquisitionCounts);

            DrawingThemeContext.IconDrawingService = null;
            using var pending = new IconObject(pt, northId);
            using var changed = new IconObject(pt, northId);
            changed.IconPath = eastId;
            using var cleared = new IconObject(pt, northId);
            cleared.IconPath = "";
            var disposed = new IconObject(pt, northId);
            disposed.Dispose();
            Assert.Equal(missingHash, PaintHash(pending, surface, transform));
            Assert.True(pending.HitTest(new Point(100, 100), transform));
            var beforeInjection = service.AcquisitionCounts;
            DrawingThemeContext.IconDrawingService = service;
            Assert.Equal(beforeInjection.Roots + 2, service.AcquisitionCounts.Roots);
            var injected = service.AcquisitionCounts;
            Assert.Equal(northHash, PaintHash(pending, surface, transform));
            Assert.Equal(eastHash, PaintHash(changed, surface, transform));
            Assert.Equal(missingHash, PaintHash(cleared, surface, transform));
            Assert.Equal(injected, service.AcquisitionCounts);
            _output.WriteLine($"behavior/restoration/clone/Undo/Redo/delayed: history={afterHistory}; injected={injected}; north={northHash}; east={eastHash}; missing={missingHash}");
            manager.DeleteAll();
        }
        finally { DrawingThemeContext.IconDrawingService = previous; }
    }

    [Fact]
    public void M01_PreparationSnapshotRemainsWhileNewObjectsRecheckCurrentPrimaryAndStandard()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        string id = IconFixture.North;
        string output = Path.Combine(f.OutputArrows, "north.svg");
        string source = Path.Combine(f.Assets, "north.svg");
        string primary = Path.Combine(Directory.CreateDirectory(Path.Combine(f.Primary, "Arrow")).FullName, "north.svg");
        var pt = new ChartPoint(new DateTime(2025, 1, 11), 500m);
        var transform = new DummyCoordinateTransform();
        using var surface = SKSurface.Create(new SKImageInfo(256, 256));
        var previous = DrawingThemeContext.IconDrawingService;
        try
        {
            var service = new IconDrawingService();
            DrawingThemeContext.IconDrawingService = service;
            using var north = SvgIconDecoder.RenderToSkBitmap(output);
            using var east = SvgIconDecoder.RenderToSkBitmap(Path.Combine(f.Assets, "east.svg"));
            using var control = new IconObject(pt);
            control.SetBitmap(north); string n = PaintHash(control, surface, transform);
            control.SetBitmap(east); string e = PaintHash(control, surface, transform);
            control.SetBitmap(null); string m = PaintHash(control, surface, transform);
            using var old = new IconObject(pt, id);
            File.Copy(Path.Combine(f.Assets, "east.svg"), primary);
            using var own = new IconObject(pt, id);
            using var blockedAbsolute = new IconObject(pt, output);
            File.Delete(primary);
            Directory.CreateDirectory(primary);
            using var rejected = new IconObject(pt, id);
            Directory.Delete(primary);
            File.Delete(output);
            using var absentOutput = new IconObject(pt, id);
            File.Copy(source, output);
            File.Delete(source);
            using var absentSource = new IconObject(pt, id);
            File.Copy(output, source);
            using var restored = new IconObject(pt, id);
            using var exactAbsolute = new IconObject(pt, output);
            using var normalized = new IconObject(pt, Path.Combine("Arrow", "..", id));
            File.WriteAllText(primary, "not an SVG");
            service.Refresh();
            using var malformed = new IconObject(pt, id);
            File.Delete(primary);
            var before = service.AcquisitionCounts;
            foreach (var (item, hash) in new[] { (old,n), (own,e), (blockedAbsolute,m), (rejected,m), (absentOutput,m), (absentSource,m), (restored,n), (exactAbsolute,n), (normalized,n), (malformed,m) })
            {
                Assert.Equal(hash, PaintHash(item, surface, transform));
                Assert.True(item.HitTest(new Point(100, 100), transform));
            }
            Assert.Equal(before, service.AcquisitionCounts);
            _output.WriteLine($"prepared snapshots after filesystem changes and refresh: {before}; north={n}; east={e}; missing={m}; 10 objects");
        }
        finally { DrawingThemeContext.IconDrawingService = previous; }
    }

    [Fact]
    public void M01_OrdinaryBitmapAspectRatioAndMissingPaintRemainUnchanged()
    {
        var pt = new ChartPoint(new DateTime(2025, 1, 11), 500m);
        using var bitmap = new SKBitmap(80, 40);
        bitmap.Erase(SKColors.White);
        using var icon = new IconObject(pt) { FontSize = 40, FontOpacity = 50, FontColor = global::Avalonia.Media.Colors.Orange };
        icon.SetBitmap(bitmap);
        var transform = new DummyCoordinateTransform();
        using var surface = SKSurface.Create(new SKImageInfo(256, 256));
        string rectangular = PaintHash(icon, surface, transform);
        Assert.True(icon.HitTest(new Point(100, 109), transform, 0));
        Assert.False(icon.HitTest(new Point(100, 111), transform, 0));
        Assert.True(icon.HitTest(new Point(119, 100), transform, 0));
        Assert.False(icon.HitTest(new Point(121, 100), transform, 0));
        icon.SetBitmap(null);
        string missing = PaintHash(icon, surface, transform);
        Assert.True(icon.HitTest(new Point(100, 119), transform, 0));
        Assert.NotEqual(rectangular, missing);
        _output.WriteLine($"non-target injected 80x40 bitmap: {rectangular}; missing-square={missing}");
    }

    [Fact]
    public void M01_CurrentRelativeEligibilityDoesNotExpandUnlistedAbsoluteAccess()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        var service = new IconDrawingService();
        string output = Path.Combine(f.OutputArrows, "north.svg");
        File.Delete(output);
        Assert.DoesNotContain(service.GetIcons("Arrow"), i => i.Name == "north");
        File.Copy(Path.Combine(f.Assets, "north.svg"), output);
        // Relative saved IDs can now resolve from the current eligible files.
        Assert.NotNull(service.GetSkiaBitmap(IconFixture.North));
        // Existing absolute-path restriction remains tied to the published list.
        Assert.Null(service.GetSkiaBitmap(output));
        Assert.Null(service.GetAvaloniaBitmap(output));
        service.Refresh();
        Assert.NotNull(service.GetSkiaBitmap(output));
        Assert.NotNull(service.GetAvaloniaBitmap(output));
        _output.WriteLine($"relative restored before Refresh; absolute restored only after Refresh; {service.AcquisitionCounts}");
    }

    [Fact]
    public void M01_NonArrowAliasRemainsLazyAndAbsoluteBoundaryIsNotExpanded()
    {
        global::Avalonia.Skia.SkiaPlatform.Initialize();
        using var f = new IconFixture();
        Directory.CreateDirectory(f.Primary);
        string ordinaryPath = Path.Combine(f.Primary, "mine.svg");
        File.Copy(Path.Combine(f.Assets, "east.svg"), ordinaryPath);
        var previous = DrawingThemeContext.IconDrawingService;
        var pt = new ChartPoint(new DateTime(2025, 1, 11), 500m);
        var transform = new DummyCoordinateTransform();
        using var surface = SKSurface.Create(new SKImageInfo(256, 256));
        try
        {
            var service = new IconDrawingService();
            DrawingThemeContext.IconDrawingService = service;
            using var icon = new IconObject(pt, Path.Combine("mine.svg", "."));
            Assert.Equal((0, 0, 0, 0, 0, 0, 0), service.AcquisitionCounts);
            using var expectedBitmap = SvgIconDecoder.RenderToSkBitmap(ordinaryPath);
            using var expected = new IconObject(pt);
            expected.SetBitmap(expectedBitmap);
            Assert.Equal(PaintHash(expected, surface, transform), PaintHash(icon, surface, transform));
            Assert.Equal((1, 0, 0, 0, 0, 0, 1), service.AcquisitionCounts);
            var beforeAbsolute = service.AcquisitionCounts;
            using var absolutePrimary = new IconObject(pt, Path.Combine(ordinaryPath, "."));
            Assert.Equal(beforeAbsolute, service.AcquisitionCounts);
            Assert.Equal(PaintHash(expected, surface, transform), PaintHash(absolutePrimary, surface, transform));
            Assert.Equal((2, 0, 0, 0, 0, 0, 1), service.AcquisitionCounts);
            var beforeUnc = service.AcquisitionCounts;
            Assert.Null(service.GetSkiaBitmap(@"\\server\share\Arrow\north.svg\."));
            Assert.Equal(beforeUnc, service.AcquisitionCounts);
            Assert.Null(service.GetSkiaBitmap(Path.Combine("..", "Arrow", "north.svg", ".")));
            Assert.Null(service.GetSkiaBitmap(Path.Combine(f.OutputArrows, "north.svg", "unused", "..")));
            Assert.Null(service.GetSkiaBitmap(Path.Combine(f.Assets, "north.svg", ".")));
            _output.WriteLine($"ordinary bitmap lazily loaded; UNC unchanged; relative escape and absolute traversal/source rejected; {service.AcquisitionCounts}");
        }
        finally { DrawingThemeContext.IconDrawingService = previous; }
    }

}
