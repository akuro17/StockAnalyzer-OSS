using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Moq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.UI;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.ReinforcementLearning;
using StockAnalyzer.Core.Strategies;
using StockAnalyzer.Core.Theme;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Avalonia.Tests.Views;

// Opt-in integration observations: one fresh testhost per case. The launcher supplies an empty private
// case Data root, sibling temp and read-only fixture locations. No shared settings/environment is modified.
[Collection("MessengerSharedState"), Trait("Category", "E2E")]
public sealed class MoneFinalUiObservationTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    private const string Model = "6d1fc29d67338cd7b068a0a1ad32dcebf5f7c5af4e9a408a795305d5e76c0f5e";
    private static readonly string[] Columns = ["IsChecked", "Symbol", "Name", "Close", "ChangePercent"];
    private static readonly (string Path, string Sha)[] MarketFiles =
    [
        ("Data/Daily/^GSPC.parquet","42AEFF7E62D2D7CDE1E1DA2C09420BA9C59B114756FB5A77B48B0C3F9CDECB49"),
        ("Data/Daily/AAPL.parquet","3B52A1375B14E7585387353CEC304D131B47439CE9D2695D5748E124C797B067"),
        ("Data/Metadata/^GSPC.meta.parquet","5C9B088E9B8748C3068549B05CC59051CB2E3752E5A24A683A0763CDF3BD038B"),
        ("Data/Metadata/AAPL.meta.parquet","417BB8540ABCC8F46775EE405D396EB0F67395E49063EB85B2B554F615FFF538"),
        ("master/tickers.json","FE1B275F7611AD768D26A1196039B9C3A9F48277812E728F91A0C5F5C52BC72A")
    ];

    [AvaloniaFact]
    public async Task P2_RowClicksLoadBothSeries()
    {
        string root = Case("P2"), data = Path.Combine(root, "Data");
        string source = RequiredPath("MONE_MARKET_FIXTURE");
        foreach (var (relative, sha) in MarketFiles)
        {
            string from = Path.Combine(source, relative), to = Path.Combine(root, relative);
            Assert.Equal(sha, Hash(from));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, overwrite: false);
        }
        var paths = Options.Create(new MarketDataSettings
        {
            DailyDataPath = Path.Combine(data, "Daily"), WeeklyDataPath = Path.Combine(data, "Weekly"),
            MonthlyDataPath = Path.Combine(data, "Monthly"), MetadataPath = Path.Combine(data, "Metadata"),
            TickerListPath = Path.Combine(root, "master", "tickers.json")
        });
        foreach (var folder in new[] { paths.Value.WeeklyDataPath!, paths.Value.MonthlyDataPath!, Path.Combine(data, "Config") })
            Directory.CreateDirectory(folder);
        var before = Inventory(data, Path.Combine(root, "master"));
        using var db = new DuckDBConnectionManager();
        var python = UnavailablePythonService.Instance;
        var market = new ParquetMarketDataProvider(db, python, paths, NullLogger<ParquetMarketDataProvider>.Instance);
        var bars = new ParquetDataService(db, paths);
        var settings = Settings(root);
        var dispatch = new DispatcherService();
        var watch = new Mock<IWatchlistManager>();
        watch.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile>());
        var dialog = Mock.Of<IDialogService>();
        var theme = new ThemeManager();
        var chartSettings = new MockChartSettingsManager();
        var clock = new TimeFrameManager(bars);
        using var tickers = new TickerListViewModel(market, python, WeakReferenceMessenger.Default, dispatch,
            watch.Object, Mock.Of<IPortfolioManager>(), dialog, new TickerImportService(NullLogger<TickerImportService>.Instance),
            chartSettings, NullLogger<TickerListViewModel>.Instance, dataService: bars, timeFrameManager: clock, settings: settings);
        var facade = new Mock<IWorkspaceViewModelFacade>();
        facade.SetupGet(f => f.TickerList).Returns(tickers);
        var core = new Mock<ICoreServicesFacade>();
        core.SetupGet(f => f.MarketDataProvider).Returns(market);
        core.SetupGet(f => f.WatchlistManager).Returns(watch.Object);
        core.SetupGet(f => f.Settings).Returns(settings);
        core.SetupGet(f => f.PythonService).Returns(python);
        var windows = new Mock<IWindowManagementService> { DefaultValue = DefaultValue.Mock };
        using var main = new MainWindowViewModel(dialog, facade.Object, theme, dispatch, Mock.Of<ILocalizationService>(),
            core.Object, windows.Object, Mock.Of<IDetachedTabManager>(), NullLogger<MainWindowViewModel>.Instance,
            new LayoutStateStore(), Mock.Of<ILayoutSaveScheduler>(), Mock.Of<IWorkspaceCoordinator>(), Mock.Of<IWorkspaceSerializationService>(),
            () => new ChartViewModel(bars, dialog, new ChartStrategyFactory(Array.Empty<IChartStrategy>()), settings, clock,
                new MarketStructureService(python), theme, chartSettings, dispatch, null, new AnalysisPipelineService(), market, python));
        using var chart = main.ChartViewModel;
        var view = new TickerListView { DataContext = tickers };
        var window = new Window { Content = view, Width = 1100, Height = 760 };
        var listener = new object();
        var messages = new List<string>();
        WeakReferenceMessenger.Default.Register<TickerSelectedMessage>(listener, (_, msg) => messages.Add(msg.Value));
        try
        {
            window.Show();
            var tree = view.FindControl<TreeView>("TickersTreeView")!;
            var grid = view.FindControl<TreeDataGrid>("MainGrid")!;
            Assert.Equal(0, Grid.GetColumn(tree));
            Assert.Equal(2, Grid.GetColumn(Assert.IsType<Grid>(grid.Parent)));
            Assert.True(chart.IsSyncEnabled);
            Assert.Equal("Daily", chart.SelectedTimeFrame.ToString());
            Assert.False(tickers.IsAutoPlayEnabled);
            Assert.True(string.IsNullOrEmpty(tickers.TickerTagFilter.FilterText));
            Assert.Equal("AAPL", chart.Symbol);
            // Only startup is loaded explicitly. Neither switch below calls a selection, dispatch or load API.
            await chart.LoadDataAsync().WaitAsync(Limit);
            await Wait(() => chart.Candles.Count == 96 && tickers.DisplayItems.Count == 2);
            Assert.Equal(Series("AAPL"), chart.Candles.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray());
            var all = tickers.Groups.Single(n => n.Id == TickerListViewModel.AllTickersId);
            await Wait(() => tree.TreeContainerFromItem(all) is TreeViewItem { IsEffectivelyVisible: true });
            var item = Assert.IsType<TreeViewItem>(tree.TreeContainerFromItem(all));
            Click(window, item);
            await Wait(() => tickers.IsAllTickersSelected && tickers.DisplayItems.Count == 2);
            Assert.Equal(Columns, tickers.ActiveColumns.Select(c => c.MemberName));
            Assert.Equal(new[] { "AAPL", "^GSPC" }.OrderBy(s => s, StringComparer.Ordinal),
                tickers.DisplayItems.Select(i => i.Symbol).OrderBy(s => s, StringComparer.Ordinal));
            foreach (var symbol in new[] { "^GSPC", "AAPL" })
            {
                // VM publication precedes realization of the virtualized grid. Wait for the actual Symbol cell
                // to exist in exactly one visible row before resolving its geometry; never force row selection.
                TreeDataGridRow[] Rows() => grid.GetVisualDescendants().OfType<TreeDataGridRow>().Where(r =>
                    r.IsEffectivelyVisible && r.DataContext is WatchlistItemViewModel w && w.Symbol == symbol).ToArray();
                TreeDataGridCell[] Cells(TreeDataGridRow r) => r.GetVisualDescendants().OfType<TreeDataGridCell>()
                    .Where(c => c.IsEffectivelyVisible && c.ColumnIndex == Array.IndexOf(Columns, "Symbol") &&
                        c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == symbol))
                    .ToArray();
                await Wait(() => Rows() is [var realized] && Cells(realized).Length == 1);
                var row = Assert.Single(Rows());
                var cell = Assert.Single(Cells(row));
                Assert.Same(row, cell.FindAncestorOfType<TreeDataGridRow>());
                Assert.Equal(Array.IndexOf(Columns, "Symbol"), cell.ColumnIndex);
                Click(window, cell, row);
                var expected = Series(symbol);
                await Wait(() => chart.Symbol == symbol && chart.Candles.Count == 96 && chart.Candles[^1].Close == expected[^1].Close);
                Assert.Equal(symbol, tickers.SelectedItem?.Symbol);
                Assert.Equal(symbol, tickers.SelectedTicker);
                Assert.Equal(symbol, main.SelectedTicker);
                Assert.Equal(symbol, chart.Symbol);
                var actual = chart.Candles.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
                Assert.Equal(expected, actual);
                output.WriteLine($"{symbol}: rows expected/actual 96/{actual.Length}; final expected/actual {expected[^1]}/{actual[^1]}; all six fields matched.");
            }
            Assert.NotNull(tickers.SelectedItem);
            int count = messages.Count;
            tickers.SelectedItem = null;
            using (var dispatcherDeadline = new CancellationTokenSource(Limit))
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, dispatcherDeadline.Token);
            Assert.Equal(count, messages.Count);
            Assert.Equal("AAPL", main.SelectedTicker);
            output.WriteLine($"Null selection: message count {count} -> {messages.Count}.");
            tickers.TickerTagFilter.FilterText = "NOMATCHZZ99";
            await Wait(() => tickers.DisplayItems.Count == 0);
            tickers.TickerTagFilter.FilterText = "";
            await Wait(() => tickers.DisplayItems.Count == 2);
            Assert.Equal(before, Inventory(data, Path.Combine(root, "master")));
            output.WriteLine("No-match/clear: 0/2. Market inputs unchanged.");
        }
        finally { WeakReferenceMessenger.Default.UnregisterAll(listener); window.Close(); }
    }

    [AvaloniaFact]
    public async Task P3_ActivationIsDistinctFromLegacyFallback()
    {
        string root = Case("P3"), fixture = RequiredPath("MONE_ONNX_FIXTURE");
        string cfg = PathDiscovery.ResolveConfigPath("user_prediction_settings.json");
        Assert.Equal(Path.Combine(root, "Data", "Config", "user_prediction_settings.json"), cfg);
        Assert.False(File.Exists(cfg));
        using (var file = new FileStream(cfg, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await file.WriteAsync("{\"WindowSize\":10}"u8.ToArray()).AsTask().WaitAsync(Limit);
        string configSha = Hash(cfg);
        var manager = new PredictionSettingsManager();
        await manager.LoadAsync().WaitAsync(Limit);
        Assert.Equal(10, manager.WindowSize);
        var settings = Settings(root, manager);
        string legacy = Path.Combine(root, "absent-legacy.onnx");
        Assert.Equal(legacy, settings.PredictionModelPath);
        Assert.Equal(legacy, PathDiscovery.ResolvePredictionModelPath(settings.PredictionModelPath));
        AssertMissing(legacy);
        string defaultCandidate = Path.Combine(root, "Data", "Models", "trend_predictor.onnx");
        Assert.Equal(defaultCandidate, PathDiscovery.ResolvePredictionModelPath(null));
        AssertMissing(defaultCandidate);
        LocalizationManager.Instance.Initialize("en");
        Assert.True(LocalizationManager.Instance.TryGet("Settings_ModelGenerations_Error_WindowMismatch", out var mismatchFormat));
        Assert.Equal("73792D543409FA18BB0679D528610811119D3EE4D6E5A489A03D91C74C211917", Hash(fixture));
        Assert.Equal("B41F655E37DE5CA208105E895F80BB4A23DA19CF6E63C1539B86D9BCFF279DB7", Hash(fixture + ".analysis.json"));
        Assert.Equal("77913BAC64135C4F01CE8C73BD8C73D34CF0071129A78DF0FD6300B123CF516F", Hash(fixture + ".metrics.json"));
        using (var options = OnnxSessionOptionsFactory.CreateMetadataInspectionOptions())
        using (var onnx = new InferenceSession(fixture, options))
            Assert.Equal(settings.PredictionWindowSize.ToString(CultureInfo.InvariantCulture),
                onnx.ModelMetadata.CustomMetadataMap[PredictionModelMetadata.WindowSizeKey]);
        string registryPath = PathDiscovery.ResolveModelGenerationsDirectoryWithoutCreating();
        using var registry = new ModelGenerationRegistry(registryPath, predictionSettings: settings);
        Assert.Equal(Model, (await registry.RegisterAsync(fixture).WaitAsync(Limit)).ModelId);
        var ro = new ReadOnlyModelGenerationRegistry(registryPath);
        AssertMissing(Path.Combine(registryPath, "active.json"));
        Assert.Null(ro.ActiveId);
        AssertNoRl(registryPath, ro);
        Assert.Equal(Model, Assert.Single(ro.List()).ModelId);
        var protectedFiles = Inventory(Path.Combine(registryPath, Model));
        var ensemblePath = PathDiscovery.ResolveConfigPath("user_ensemble_settings.json");
        AssertMissing(ensemblePath);
        var ensemble = new EnsembleSettingsManager(registry, ensemblePath);
        await ensemble.LoadAsync().WaitAsync(Limit);
        Assert.Null(ensemble.Current);
        var log = new ExceptionLog();
        using var predictor = new PredictionService(settings, new MLDataProcessor(), log, modelRegistry: registry);
        await predictor.InitializeAsync().WaitAsync(Limit);
        var missing = Assert.IsType<FileNotFoundException>(Assert.Single(log.Errors));
        Assert.Equal(legacy, missing.FileName);
        var candles = Series("AAPL");
        var fallback = await predictor.PredictAsync(candles).WaitAsync(Limit);
        Assert.True(fallback.IsFallback); Assert.Null(fallback.ModelId);
        using var vm = new PredictionModelsViewModel(manager, registry, ensemble, settings: settings, messenger: new StrongReferenceMessenger());
        await vm.GenerationGroupingTask.WaitAsync(Limit);
        var inactive = Assert.Single(vm.GenerationRows.Where(r => r.IsItem));
        Assert.Equal(Model, inactive.Summary!.ModelId); Assert.False(inactive.IsActive);
        var view = new PredictionModelsView { DataContext = vm };
        var window = new Window { Content = view, Width = 900, Height = 720 };
        try
        {
            window.Show();
            await Wait(() => view.GetVisualDescendants().OfType<CheckBox>().Any(b => ReferenceEquals(b.DataContext, inactive) && b.IsEffectivelyVisible));
            var toggle = view.GetVisualDescendants().OfType<CheckBox>().Single(b => ReferenceEquals(b.DataContext, inactive) && b.IsEffectivelyVisible);
            Assert.False(toggle.IsChecked); Assert.Same(inactive, toggle.CommandParameter);
            Assert.Same(vm.ToggleGenerationRowActivationCommand, toggle.Command);
            Click(window, toggle);
            await Wait(() => !vm.IsBusy && vm.GenerationRows.Any(r => r.IsItem && r.IsActive && !ReferenceEquals(r, inactive)));
            await vm.GenerationGroupingTask.WaitAsync(Limit);
            var active = Assert.Single(vm.GenerationRows.Where(r => r.IsItem));
            Assert.True(active.IsActive); Assert.Equal(Model, active.Summary!.ModelId);
            await Wait(() => view.GetVisualDescendants().OfType<CheckBox>().Any(b => ReferenceEquals(b.DataContext, active) && b.IsChecked == true));
            Assert.Equal(LocalizationManager.Instance["Settings_ModelGenerations_Activated"], vm.GenerationStatusMessage);
            Assert.Equal(Model, ro.ActiveId);
            AssertNoRl(registryPath, ro);
            var prediction = await predictor.PredictAsync(candles).WaitAsync(Limit);
            Assert.False(prediction.IsFallback); Assert.Equal(Model, prediction.ModelId);
            Assert.Equal(protectedFiles, Inventory(Path.Combine(registryPath, Model)));
            output.WriteLine($"Legacy error {missing.GetType().Name}, missing requested filename matched. Before: fallback={fallback.IsFallback}, id=null; after: fallback={prediction.IsFallback}, id={prediction.ModelId}; RL null.");
        }
        finally { window.Close(); }
        string positivePointer = Path.Combine(registryPath, "active.json");
        string positivePointerHash = Hash(positivePointer);
        var negativeManager = new PredictionSettingsManager();
        negativeManager.SetWindowSize(11); // Do not persist over the positive configuration.
        var negativeSettings = Settings(root, negativeManager);
        string negRoot = Path.Combine(root, "negative", "Generations");
        using var negative = new ModelGenerationRegistry(negRoot, predictionSettings: negativeSettings);
        Assert.Equal(Model, (await negative.RegisterAsync(fixture).WaitAsync(Limit)).ModelId);
        var negativeRo = new ReadOnlyModelGenerationRegistry(negRoot);
        var original = Inventory(Path.Combine(negRoot, Model));
        AssertMissing(Path.Combine(negRoot, "active.json"));
        Assert.Null(negativeRo.ActiveId);
        AssertNoRl(negRoot, negativeRo);
        using var negativeVm = new PredictionModelsViewModel(negativeManager, negative, settings: negativeSettings,
            messenger: new StrongReferenceMessenger());
        await negativeVm.GenerationGroupingTask.WaitAsync(Limit);
        var row = Assert.Single(negativeVm.GenerationRows.Where(r => r.IsItem));
        Assert.False(row.IsActive);
        await negativeVm.ToggleGenerationRowActivationCommand.ExecuteAsync(row).WaitAsync(Limit);
        await negativeVm.GenerationGroupingTask.WaitAsync(Limit);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, mismatchFormat!, 10, 11), negativeVm.GenerationStatusMessage);
        Assert.Contains("10", negativeVm.GenerationStatusMessage); Assert.Contains("11", negativeVm.GenerationStatusMessage);
        Assert.False(Assert.Single(negativeVm.GenerationRows.Where(r => r.IsItem)).IsActive);
        AssertMissing(Path.Combine(negRoot, "active.json"));
        Assert.Null(negativeRo.ActiveId);
        AssertNoRl(negRoot, negativeRo);
        Assert.Equal(original, Inventory(Path.Combine(negRoot, Model)));
        Assert.Equal(configSha, Hash(cfg)); Assert.Equal(Model, ro.ActiveId);
        Assert.Equal(positivePointerHash, Hash(positivePointer));
        AssertNoRl(registryPath, ro);
        AssertMissing(ensemblePath); Assert.Null(ensemble.Current);
        output.WriteLine($"Isolated negative: {negativeVm.GenerationStatusMessage}; model 10, configured {negativeSettings.PredictionWindowSize}, pointers null, artifacts and positive settings unchanged.");
    }

    private static string RequiredPath(string key)
    {
        var path = Environment.GetEnvironmentVariable(key);
        Assert.True(!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path), $"Missing absolute {key} in the isolated runsettings.");
        return Path.GetFullPath(path!);
    }

    private static string Case(string name)
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable));
        var data = RequiredPath(PathDiscovery.UiTestDataRootEnvironmentVariable);
        var root = Directory.GetParent(data)!.FullName;
        Assert.Equal(name, Path.GetFileName(root));
        Assert.Equal("Data", Path.GetFileName(data));
        Assert.Equal(data, PathDiscovery.ResolveDataRootWithoutCreating());
        Assert.Equal(Path.Combine(root, "temp"), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), ignoreCase: true);
        Assert.True(Directory.Exists(data)); Assert.Empty(Directory.EnumerateFileSystemEntries(data));
        return root;
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string[] Inventory(params string[] directories) => directories.SelectMany(d =>
        Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(d, p) + "|" + Hash(p)))
        .OrderBy(s => s, StringComparer.Ordinal).ToArray();

    private static void AssertMissing(string path)
    {
        Assert.DoesNotContain(path, Directory.GetFiles(Path.GetDirectoryName(path)!), StringComparer.OrdinalIgnoreCase);
        var missing = Assert.Throws<FileNotFoundException>(() => { using var _ = File.OpenRead(path); });
        Assert.Equal(unchecked((int)0x80070002), missing.HResult);
    }

    private void AssertNoRl(string registryRoot, ReadOnlyModelGenerationRegistry view)
    {
        // ReadOnlyModelGenerationRegistry is deliberately best-effort. Null/empty can also denote an I/O
        // failure; independently enumerate the normal parent and, when present, the actual RL directory.
        var rootAttributes = File.GetAttributes(registryRoot);
        Assert.True(rootAttributes.HasFlag(FileAttributes.Directory));
        Assert.False(rootAttributes.HasFlag(FileAttributes.ReparsePoint));
        string rlRoot = Path.Combine(registryRoot, RlFiles.RlFolder);
        var matches = Directory.EnumerateFileSystemEntries(registryRoot)
            .Where(p => string.Equals(Path.GetFileName(p), RlFiles.RlFolder, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length != 0)
        {
            Assert.Equal(rlRoot, Assert.Single(matches));
            var attrs = File.GetAttributes(rlRoot);
            Assert.True(attrs.HasFlag(FileAttributes.Directory));
            Assert.False(attrs.HasFlag(FileAttributes.ReparsePoint));
            AssertMissing(Path.Combine(rlRoot, RlFiles.Active));
            Assert.Empty(Directory.EnumerateFileSystemEntries(rlRoot));
        }
        Assert.Null(view.RlActiveId);
        Assert.Empty(view.ListRl());
        output.WriteLine($"RL root entries={matches.Length}; verified physical {(matches.Length == 0 ? "absence" : "empty directory and missing pointer")}; read-only API pointer null and zero generations.");
    }

    private static StockAnalyzerSettings Settings(string root, IPredictionSettingsManager? manager = null) => new(
        new ConfigurationBuilder().Build(), Def<PythonSettings>(), Options.Create(new ChartDefaultSettings { DefaultSymbol = "AAPL" }),
        Options.Create(new PredictionSettings { ModelPath = Path.Combine(root, "absent-legacy.onnx"), WindowSize = 10, ClassLabels = ["Up", "Down", "Neutral"] }),
        Def<ScreenerSettings>(), Def<SmartScreenerSettings>(), Def<InfrastructureSettings>(), Def<MarketStructureSettings>(),
        Def<PatternRecognitionSettings>(), Def<ResilienceSettings>(), Def<LocalizationSettings>(), predictionSettingsManager: manager);

    private static IOptions<T> Def<T>() where T : class, new() => Options.Create(new T());

    private static CandleData[] Series(string symbol)
    {
        bool equity = symbol == "AAPL";
        var date = new DateTime(2025, 3, 3);
        var result = new CandleData[96];
        for (int i = 0; i < result.Length; i++)
        {
            decimal close = (equity ? 150m : 5000m) + 0.25m * i;
            result[i] = new(date, close - 0.25m, close + 0.5m, close - 0.5m, close, (equity ? 1100 : 2500) + i);
            do { date = date.AddDays(1); } while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        }
        return result;
    }

    private static async Task Wait(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < Limit)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            if (timer.Elapsed >= Limit) break;
            if (ready()) return;
            await Task.Delay(10);
        }
        throw new TimeoutException("Headless observation did not settle within 60 s.");
    }

    private void Click(Window window, Control target, TreeDataGridRow? row = null)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        Rect Box(Visual v) => new(v.TranslatePoint(default, window)!.Value, v.Bounds.Size);
        var box = Box(target);
        var clip = box.Intersect(new Rect(window.ClientSize));
        foreach (var parent in target.GetVisualAncestors().Where(v => v.ClipToBounds || v is ScrollContentPresenter or TreeDataGridRow))
            clip = clip.Intersect(Box(parent));
        var point = box.Center;
        Assert.True(double.IsFinite(clip.X) && double.IsFinite(clip.Y) && double.IsFinite(clip.Width) && double.IsFinite(clip.Height)
            && clip.Width > 0 && clip.Height > 0 && clip.Contains(point), $"Target center {point} not inside clipped {clip} (cell {box}).");
        var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(point));
        Assert.True(ReferenceEquals(hit, target) || hit.GetVisualAncestors().Contains(target));
        if (row != null) Assert.Same(row, hit.FindAncestorOfType<TreeDataGridRow>(includeSelf: true));
        output.WriteLine($"Click {target.GetType().Name}: box={box}, clip={clip}, center={point}, hit={hit.GetType().Name}.");
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private sealed class ExceptionLog : ILogger<PredictionService>
    {
        internal readonly List<Exception> Errors = [];
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        { if (level == LogLevel.Error && exception != null) Errors.Add(exception); }
    }
}
