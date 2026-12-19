using StockAnalyzer.Core.Services;
using Avalonia.Styling;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core;
using Avalonia.Data.Core.Plugins;
using System.Linq;
using Avalonia.Markup.Xaml;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Theme;
using System;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Avalonia;

/// <summary>
/// Application entry point.
/// Manages the DI Container and ensures proper resource disposal on exit.
/// </summary>
public partial class App : Application, IDisposable, IThemeVariantDispatcher
{
    private bool _disposed;
    private PredictionOperationsLifetime? _operations;
    private Window? _pythonProgressWindow;
    private TextBlock? _pythonProgressTextBlock;
    private IProgress<string>? _currentPythonProgress;

    private void OnPythonProgressChanged(object? sender, string e)
    {
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_pythonProgressTextBlock != null)
            {
                _pythonProgressTextBlock.Text = e;
            }
        });
    }

    /// <summary>
    /// Gets the current <see cref="App"/> instance in use. Returns null instead of throwing when
    /// <see cref="Application.Current"/> is unset or is a different Application type (e.g. the
    /// headless Application that Avalonia.Headless.XUnit's [AvaloniaFact] installs process-wide
    /// for UI tests) — most callers already guard access with <c>App.Current?.</c>.
    /// </summary>
    public new static App? Current => Application.Current as App;

    /// <summary>
    /// Gets the <see cref="IServiceProvider"/> instance to resolve application services.
    /// </summary>
    public IServiceProvider? Services { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        StockAnalyzer.Avalonia.Services.FontSettingsManager.SeedDefaultResources(Resources);
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Common.TreeDataGridExtensions).TypeHandle);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        ActualThemeVariantChanged += OnRequestedThemeVariantChanged;
        try
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                // 1. Load configuration for Localization and DI
                var config = new ConfigurationBuilder()
                    .SetBasePath(AppContext.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                    .Build();

                var localePath = config["Localization:ResourcePath"];
                LocalizationManager.Instance.Initialize("en", localePath);

                // 2. Ensure DI is built
                if (Services == null)
                {
                    var services = new ServiceCollection();

                    // Decided ONCE and BEFORE the container exists: settings managers resolve their folders in their constructors.
                    // The status is fixed for this run (a permission fix is picked up by restarting).
                    var dataStorage = StockAnalyzer.Core.Common.DataStorageProbe.Evaluate(
                        StockAnalyzer.Core.Common.PathDiscovery.ResolveDataRootWithoutCreating());
                    if (dataStorage.IsWritable)
                    {
                        StockAnalyzer.Core.Common.DataDirectoryLayout.EnsureAllDirectories(dataStorage.DataRoot);
                    }
                    else
                    {
                        Serilog.Log.Warning(
                            "The Data folder is not writable ({Reason}); starting in read-only mode. Folder: {DataRoot}. {Detail}",
                            dataStorage.Reason,
                            StockAnalyzer.Core.Common.ExceptionSanitizer.Sanitize(dataStorage.DataRoot),
                            dataStorage.Detail);
                    }
                    services.AddSingleton<StockAnalyzer.Core.Common.IDataStorageState>(new StockAnalyzer.Core.Common.DataStorageState(dataStorage));

                    services.AddCommonServices(config);
                    services.AddViewModels();
                    services.AddSingleton<IThemeVariantDispatcher>(this);
                    Services = services.BuildServiceProvider();

                    StockAnalyzer.Avalonia.ViewModels.Watchlist.WatchlistItemViewModel.DispatcherService = Services.GetRequiredService<StockAnalyzer.Core.Services.IDispatcherService>();
                    StockAnalyzer.Core.Services.UserStrategyMetadataRepository.MarketDataProvider =
                        Services.GetRequiredService<StockAnalyzer.Core.Services.IMarketDataProvider>() as StockAnalyzer.Core.Services.ParquetMarketDataProvider;

                    // Configure Python setup decision hook
                    var pythonService = Services.GetRequiredService<StockAnalyzer.Core.Services.IPythonService>();
                    var dialogService = Services.GetRequiredService<IDialogService>();
                    pythonService.SetupDecisionProvider = async () =>
                    {
                        var decision = await dialogService.ShowPythonSetupConfirmationAsync();
                        if (decision == StockAnalyzer.Core.Services.PythonSetupDecision.Manual)
                        {
                            await dialogService.ShowManualSetupInstructionsAsync();
                        }
                        return decision;
                    };

                    // Manual: the dialog's own handler has already copied the update command to the clipboard; no second window.
                    pythonService.UpdateDecisionProvider = () => dialogService.ShowPythonUpdateConfirmationAsync();

                    // Awaited synchronously (small local JSON read) so IsUpdateSuppressed is
                    // guaranteed set before any Python-dependent UI action can trigger
                    // PythonService.InitializeAsync(), which reads it - a fire-and-forget
                    // ContinueWith here would race against that lazily-triggered call. Run on a
                    // thread-pool thread via Task.Run rather than blocking directly: this method
                    // executes on the Avalonia UI thread, whose SynchronizationContext would
                    // otherwise be captured by the awaits inside LoadAsync() and never get a
                    // chance to run their continuations while this same thread sits blocked on
                    // GetResult() - a classic sync-over-async deadlock that hung app startup.
                    var pythonSettingsManager = Services.GetRequiredService<IPythonSettingsManager>();
                    Task.Run(() => pythonSettingsManager.LoadAsync()).GetAwaiter().GetResult();
                    if (!pythonSettingsManager.ShowUpdateConfirmationDialog)
                    {
                        pythonService.IsUpdateSuppressed = true;
                    }

                    pythonService.SetupProgressStarted = (progress) =>
                    {
                        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        {
                            var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
                            if (desktop == null) return;

                            var bgSecondaryBrush = Application.Current!.FindResource("Brush.Background.Secondary") as IBrush ?? Brushes.Black;
                            var textPrimaryBrush = Application.Current!.FindResource("Brush.Text.Primary") as IBrush ?? Brushes.White;
                            var borderPrimaryBrush = Application.Current!.FindResource("Brush.Border.Primary") as IBrush ?? Brushes.DarkGray;

                            _pythonProgressTextBlock = new TextBlock
                            {
                                Text = "Initializing...",
                                TextWrapping = TextWrapping.Wrap,
                                Foreground = textPrimaryBrush,
                                FontSize = 14,
                                HorizontalAlignment = HorizontalAlignment.Center
                            };

                            var progressBar = new ProgressBar
                            {
                                IsIndeterminate = true,
                                Height = 4,
                                Margin = new Thickness(0, 10, 0, 0),
                                Background = Brushes.Gray,
                                Foreground = Application.Current!.FindResource("Brush_ActionPrimary") as IBrush ?? Brushes.DodgerBlue
                            };

                            _pythonProgressWindow = new Window
                            {
                                Title = "Python Setup Progress",
                                MinWidth = 400,
                                MinHeight = 120,
                                SizeToContent = SizeToContent.WidthAndHeight,
                                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                                CanResize = false,
                                Background = bgSecondaryBrush,
                                Foreground = textPrimaryBrush,
                                Icon = desktop.MainWindow?.Icon,
                                Content = new Border
                                {
                                    BorderBrush = borderPrimaryBrush,
                                    BorderThickness = new Thickness(1),
                                    Child = new StackPanel
                                    {
                                        Margin = new Thickness(24),
                                        Spacing = 16,
                                        Children = { _pythonProgressTextBlock, progressBar }
                                    }
                                }
                            };

                            _currentPythonProgress = progress;
                            if (progress is Progress<string> pObj)
                            {
                                pObj.ProgressChanged += OnPythonProgressChanged;
                            }

                            if (desktop.MainWindow != null)
                            {
                                _pythonProgressWindow.Show(desktop.MainWindow);
                            }
                            else
                            {
                                _pythonProgressWindow.Show();
                            }
                        });
                    };

                    pythonService.SetupProgressFinished = () =>
                    {
                        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        {
                            try
                            {
                                if (_currentPythonProgress is Progress<string> pObj)
                                {
                                    pObj.ProgressChanged -= OnPythonProgressChanged;
                                }
                                _pythonProgressWindow?.Close();
                            }
                            catch { }
                            _currentPythonProgress = null;
                            _pythonProgressWindow = null;
                            _pythonProgressTextBlock = null;
                        });
                    };
                }

                DisableAvaloniaDataAnnotationValidation();

                desktop.ShutdownRequested += (sender, args) =>
                {
                    try
                    {
                        Services?.GetService<Services.IMcpServerProcessService>()?.StopServer();
                    }
                    catch { }
                    Dispose();
                };

                var mainViewModel = Services.GetRequiredService<MainWindowViewModel>();

                // Initialize Theme and Chart Settings
                var themeManager = Services.GetRequiredService<IThemeManager>();
                var chartSettingsManager = Services.GetRequiredService<StockAnalyzer.Core.Services.IChartSettingsManager>();
                var fontSettingsManager = Services.GetRequiredService<IFontSettingsManager>();
                var notesSettingsManager = Services.GetRequiredService<StockAnalyzer.Core.Services.Notes.INotesSettingsManager>();
                var tickersSettingsManager = Services.GetRequiredService<StockAnalyzer.Core.Services.Tickers.ITickersSettingsManager>();

                // Tickers-tab Notes cell/popup read the Read More Threshold live through this context
                // (WatchlistItemViewModel rows have no constructor DI); it must exist before any grid renders.
                StockAnalyzer.Avalonia.Common.TickerNotesDisplayContext.Initialize(notesSettingsManager, Services.GetRequiredService<IMessenger>());

                // FR: theme/font-aware drawing-tool labels (LongShortPositionObject, TargetPriceProjectionObject)
                var iconDrawingService = Services.GetService<StockAnalyzer.Avalonia.Services.Drawing.IIconDrawingService>();
                Drawing.DrawingThemeContext.Initialize(themeManager, fontSettingsManager, chartSettingsManager, iconDrawingService);

                // Subscribe to theme changes for dynamic resource sync
                themeManager.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(IThemeManager.CurrentTheme))
                    {
                        SyncThemeResources(themeManager.CurrentTheme);
                    }
                };

                _ = themeManager.LoadAsync().ContinueWith(_ =>
                {
                    SyncThemeResources(themeManager.CurrentTheme);
                }, TaskScheduler.FromCurrentSynchronizationContext());

                _ = chartSettingsManager.EnsureLoadedAsync();
                _ = fontSettingsManager.LoadAsync();
                _ = notesSettingsManager.LoadAsync();
                _ = tickersSettingsManager.LoadAsync();
                var predictionSettingsManager = Services.GetRequiredService<IPredictionSettingsManager>();
                _ = predictionSettingsManager.LoadAsync();

                desktop.MainWindow = new MainWindow
                {
                    DataContext = mainViewModel,
                };

                // The monitoring backend may have to import its JSON files once, which can take long: it initialises on a pool thread
                // while the window is already shown, and its consumers (the lifetime, the charts of the default workspace) start after it.
                _ = StartMonitoringAndWorkspaceAsync(mainViewModel);

                // Read-only mode (the Data folder is not writable): the notes database is off for this run, so neither background pass below starts.
                bool notesStorageWritable = StockAnalyzer.Core.Common.DataStorageGuard.IsWritable(Services.GetService<StockAnalyzer.Core.Common.IDataStorageState>());

                // Ticker Note spec section 4.5: detect (never auto-delete) orphaned attachment
                // files once per launch, in the background so it never delays startup. The result
                // is stashed in OrphanedAttachmentScanResultHolder for the trash dialog's "Orphaned
                // Files" tab; a status-bar notice is only raised when there's actually something to
                // report (MainWindowViewModel.Receive(OrphanedAttachmentsDetectedMessage)).
                if (notesStorageWritable) _ = Task.Run(async () =>
                {
                    try
                    {
                        var cleanupService = Services.GetRequiredService<StockAnalyzer.Core.Services.Notes.OrphanedAttachmentCleanupService>();
                        var resultHolder = Services.GetRequiredService<StockAnalyzer.Core.Services.Notes.OrphanedAttachmentScanResultHolder>();
                        var report = await cleanupService.DetectOrphansAsync().ConfigureAwait(false);
                        resultHolder.SetLatestReport(report);

                        if (report.HasOrphans)
                        {
                            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                                WeakReferenceMessenger.Default.Send(
                                    new StockAnalyzer.Avalonia.Common.OrphanedAttachmentsDetectedMessage(report.OrphanedFileNames.Count)));
                        }
                    }
                    catch
                    {
                        // Best-effort background scan; must never crash or block startup.
                    }
                });

                // The Tickers-tab Notes cache now stores each latest Note's full hashtag-free body (the Read
                // More cut happens at display time). Caches written by the earlier truncated-preview format are
                // converted exactly once (a persistent marker records it; a partly failed pass is retried on the
                // next start), off the UI thread. Its wall time is logged so its cost stays observable.
                if (notesStorageWritable) _ = Task.Run(async () =>
                {
                    var logger = (Microsoft.Extensions.Logging.ILogger?)Services.GetService<Microsoft.Extensions.Logging.ILogger<App>>()
                        ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
                    try
                    {
                        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                        await InitializeNotesSchemaForStartupAsync(
                            Services.GetRequiredService<NoteSchemaInitializer>(),
                            Services.GetRequiredService<INoteSchemaState>(),
                            Services.GetRequiredService<IMessenger>()).ConfigureAwait(false);
                        var result = await Services.GetRequiredService<StockAnalyzer.Core.Services.Notes.NotesCacheFormatMigration>()
                            .RunIfNeededAsync().ConfigureAwait(false);
                        stopwatch.Stop();
                        if (result is { } pass)
                        {
                            Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(logger, "Notes cache conversion finished: {Rewritten} of {Total} ticker(s) rewritten, {Failed} failed, in {ElapsedMs} ms.", pass.Rewritten, pass.Total, pass.Failed, stopwatch.ElapsedMilliseconds);
                        }
                    }
                    catch (Exception ex)
                    {
                        // Best-effort background conversion; must never crash or block startup.
                        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, ex, "Notes cache backfill failed.");
                    }

                    // Notes written by another process (MCP). Started after the conversion above so the two never write the cache at once;
                    // the market data provider the cache is written through was wired right after the container was built.
                    try
                    {
                        Services.GetRequiredService<ExternalNoteChangeMonitor>().Start();
                    }
                    catch (Exception ex)
                    {
                        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, ex, "The external note change monitor could not start.");
                    }

                    try
                    {
                        Services.GetRequiredService<ExternalPortfolioChangeMonitor>().Start();
                    }
                    catch (Exception ex)
                    {
                        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, ex, "The external portfolio change monitor could not start.");
                    }
                });
            }

            base.OnFrameworkInitializationCompleted();
        }
        catch (Exception ex)
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.MainWindow = new Window
                {
                    Title = "Startup Error",
                    Width = 800,
                    Height = 600,
                    Content = new ScrollViewer
                    {
                        Content = new TextBlock
                        {
                            Text = StockAnalyzer.Core.Common.ExceptionSanitizer.FormatStartupException(ex),
                            Margin = new Thickness(20),
                            TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
                            FontFamily = new global::Avalonia.Media.FontFamily("Consolas")
                        }
                    }
                };
            }
            else
            {
                throw;
            }
        }
    }

    private void DisableAvaloniaDataAnnotationValidation()
    {
        // Get an array of plugins to remove
        var dataValidationPluginsToRemove =
            BindingPlugins.DataValidators.OfType<DataAnnotationsValidationPlugin>().ToArray();

        // remove each entry found
        foreach (var plugin in dataValidationPluginsToRemove)
        {
            BindingPlugins.DataValidators.Remove(plugin);
        }
    }

    /// <summary>
    /// Initialises the monitoring backend off the UI thread, then starts the prediction-operations lifetime and loads the default
    /// workspace on the UI context. A failed initialisation keeps its fail-fast meaning (no fallback): it is logged and rethrown on
    /// the UI thread, now after the window is visible instead of before it exists.
    /// </summary>
    private async Task StartMonitoringAndWorkspaceAsync(MainWindowViewModel mainViewModel)
    {
        try
        {
            await Services!.GetRequiredService<StockAnalyzer.Core.Services.PredictionMonitoringBackendFactory>().InitializeAsync();
        }
        catch (Exception ex)
        {
            FailStartup(ex, "The prediction monitoring backend could not be initialised.");
            return;
        }
        try
        {
            // Kept before Start so that a lifetime that started only partly is still stopped; Dispose never constructs one.
            _operations = Services!.GetRequiredService<PredictionOperationsLifetime>();
            _operations.Start();
        }
        catch (Exception ex)
        {
            FailStartup(ex, "The prediction operations could not be started.");
            return;
        }
        await mainViewModel.TryLoadDefaultWorkspaceAsync();
    }

    internal static async Task InitializeNotesSchemaForStartupAsync(
        NoteSchemaInitializer initializer, INoteSchemaState schemaState, IMessenger messenger)
    {
        try
        {
            await initializer.InitializeAsync().ConfigureAwait(false);
        }
        finally
        {
            ViewModels.Notes.NoteTimelineViewModel.PublishSchemaDegradation(schemaState, messenger);
        }
    }

    private void FailStartup(Exception ex, string message)
    {
        if (Services?.GetService<Microsoft.Extensions.Logging.ILogger<App>>() is { } logger)
            Microsoft.Extensions.Logging.LoggerExtensions.LogCritical(logger, ex, message);
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw());
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            // Only a lifetime this application started: resolving it here would wait for (or rethrow the failure of) the backend initialisation.
            if (_operations is { } operations)
            {
                try
                {
                    Task.Run(operations.StopAsync).Wait(TimeSpan.FromSeconds(5));
                }
                catch { }
            }
            if (Services is IAsyncDisposable asyncDisposable)
            {
                try
                {
                    Task.Run(() => asyncDisposable.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(5));
                }
                catch { }
            }
            else if (Services is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch { }
            }
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }

    public void OnRequestedThemeVariantChanged(object? sender, EventArgs e)
    {
        // When in System (Default) mode, ensure the ThemeManager's Skia palette stays in sync with Avalonia's ActualThemeVariant
        var themeManager = Services?.GetService<IThemeManager>() as ThemeManager;
        if (themeManager != null && themeManager.CurrentMode == AppThemeMode.System)
        {
            var actual = GetActualThemeMode();
            bool targetIsDark = (actual == AppThemeMode.Dark);
            if (themeManager.CurrentTheme.IsDark != targetIsDark)
            {
                themeManager.ChangeTheme(targetIsDark ? ThemeColors.Dark : ThemeColors.Light);
            }
        }
    }

    /// <inheritdoc/>
    public void ApplyTheme(AppThemeMode mode)
    {
        var variant = mode switch
        {
            AppThemeMode.Light => global::Avalonia.Styling.ThemeVariant.Light,
            AppThemeMode.Dark => global::Avalonia.Styling.ThemeVariant.Dark,
            _ => global::Avalonia.Styling.ThemeVariant.Default
        };

        if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            RequestedThemeVariant = variant;
        }
        else
        {
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => RequestedThemeVariant = variant);
        }
    }

    /// <inheritdoc/>
    public AppThemeMode GetActualThemeMode()
    {
        var actual = ActualThemeVariant;
        return actual == global::Avalonia.Styling.ThemeVariant.Light ? AppThemeMode.Light : AppThemeMode.Dark;
    }

    private void SyncThemeResources(ThemeColors colors)
    {
        if (!global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => SyncThemeResources(colors));
            return;
        }

        // Helper to convert IndicatorColor to Avalonia Color
        static global::Avalonia.Media.Color ToAvColor(IndicatorColor c) =>
            global::Avalonia.Media.Color.FromArgb(c.A, c.R, c.G, c.B);

        void SetOrUpdateBrush(string key, global::Avalonia.Media.Color color)
        {
            if (Resources.TryGetValue(key, out var obj) && obj is SolidColorBrush brush)
            {
                brush.Color = color;
            }
            else
            {
                Resources[key] = new SolidColorBrush(color);
            }
        }

        // Update Backgrounds
        SetOrUpdateBrush("Brush.TrainingPeriod.Train", ToAvColor(colors.TrainingPeriodTrain));
        SetOrUpdateBrush("Brush.TrainingPeriod.Validation", ToAvColor(colors.TrainingPeriodValidation));
        SetOrUpdateBrush("Brush.TrainingPeriod.Oos", ToAvColor(colors.TrainingPeriodOos));
        SetOrUpdateBrush("Brush.Attention.Heat", ToAvColor(colors.AttentionHeat));
        var bg = ToAvColor(colors.ShellBackground);
        Resources["Color.Background.Primary"] = bg;
        Resources["Color.Background.Secondary"] = bg;
        Resources["Color.Background.Tertiary"] = bg;

        var chartBg = ToAvColor(colors.ChartBackground);
        Resources["Color.Chart.Background"] = chartBg;
        SetOrUpdateBrush("Brush.Chart.Background", chartBg);

        // Update Texts
        var text = ToAvColor(colors.ShellText);
        var secText = ToAvColor(colors.ShellSecondaryText);
        Resources["Color.Text.Primary"] = text;
        Resources["Color.Foreground.Primary"] = text;
        Resources["Color.Text.Secondary"] = secText;
        Resources["Color.Foreground.Secondary"] = secText;
        SetOrUpdateBrush("Brush.Text.Secondary", secText);
        SetOrUpdateBrush("Brush.Text.Warning", ToAvColor(colors.ShellWarningText));

        // Update Accents
        var accent = ToAvColor(colors.ShellAccent);
        Resources["Color.Accent.Primary"] = accent;
        SetOrUpdateBrush("Stock.Brush.Accent", accent);

        // Update Button Colors
        var btnBg = ToAvColor(colors.ButtonBackground);
        var btnText = ToAvColor(colors.ButtonText);
        var btnHover = ToAvColor(colors.ButtonHover);
        var btnPressed = ToAvColor(colors.ButtonPressed);

        Resources["Color_ActionPrimary"] = btnBg;
        Resources["Color_ActionPrimaryHover"] = btnHover;
        SetOrUpdateBrush("Brush_ActionPrimary", btnBg);
        SetOrUpdateBrush("Brush_ActionPrimaryHover", btnHover);
        SetOrUpdateBrush("Brush.Button.Background", btnBg);
        SetOrUpdateBrush("Brush.Button.Text", btnText);
        SetOrUpdateBrush("Brush.Button.Hover", btnHover);
        SetOrUpdateBrush("Brush.Button.Pressed", btnPressed);

        // Set secondary button colors directly to the custom button background color
        Resources["Color_ActionSecondary"] = btnBg;
        Resources["Color_ActionSecondaryHover"] = btnHover;
        SetOrUpdateBrush("Brush_ActionSecondary", btnBg);
        SetOrUpdateBrush("Brush_ActionSecondaryHover", btnHover);

        // Set Stock action button brushes
        SetOrUpdateBrush("Stock.Brush.Background", btnBg);
        SetOrUpdateBrush("Stock.Brush.Background.Hover", btnHover);

        // Update FluentTheme accent button resources (used for OK/Cancel/Apply action buttons)
        SetOrUpdateBrush("AccentButtonBackground", btnBg);
        SetOrUpdateBrush("AccentButtonForeground", btnText);
        SetOrUpdateBrush("AccentButtonBackgroundPointerOver", btnHover);
        SetOrUpdateBrush("AccentButtonBackgroundPressed", btnPressed);

        // Separate DropDownButton and ComboBox controls from custom ButtonBackground using Core ThemeColors
        var ctrlBg = ToAvColor(colors.ControlBackground);
        var ctrlHover = ToAvColor(colors.ControlBackgroundHover);
        var ctrlPressed = ToAvColor(colors.ControlBackgroundPressed);

        // Standard default button resources
        SetOrUpdateBrush("ButtonBackground", ctrlBg);
        SetOrUpdateBrush("ButtonForeground", text);
        SetOrUpdateBrush("ButtonBackgroundPointerOver", ctrlHover);
        SetOrUpdateBrush("ButtonBackgroundPressed", ctrlPressed);

        // DropDownButton resources (matching glyph foreground to text color)
        SetOrUpdateBrush("DropDownButtonBackground", ctrlBg);
        SetOrUpdateBrush("DropDownButtonForeground", text);
        SetOrUpdateBrush("DropDownButtonChevronForeground", text);
        SetOrUpdateBrush("DropDownButtonBackgroundPointerOver", ctrlHover);
        SetOrUpdateBrush("DropDownButtonForegroundPointerOver", text);
        SetOrUpdateBrush("DropDownButtonBackgroundPressed", ctrlPressed);
        SetOrUpdateBrush("DropDownButtonForegroundPressed", text);

        // ComboBox resources (matching glyph foreground to text color)
        SetOrUpdateBrush("ComboBoxBackground", ctrlBg);
        SetOrUpdateBrush("ComboBoxForeground", text);
        SetOrUpdateBrush("ComboBoxDropDownGlyphForeground", text);
        SetOrUpdateBrush("ComboBoxBackgroundPointerOver", ctrlHover);
        SetOrUpdateBrush("ComboBoxForegroundPointerOver", text);
        SetOrUpdateBrush("ComboBoxBackgroundPressed", ctrlPressed);
        SetOrUpdateBrush("ComboBoxForegroundPressed", text);

        // Set button text color
        Resources["Color.Text.Inverse"] = btnText;
        SetOrUpdateBrush("Brush.Text.Inverse", btnText);

        // Update Borders
        var border = ToAvColor(colors.ShellBorder);
        Resources["Color.Border.Primary"] = border;
        SetOrUpdateBrush("Brush.Border", border);

        // Update Semantic Colors
        var semPlus = ToAvColor(colors.SemanticPlus);
        var semMinus = ToAvColor(colors.SemanticMinus);
        var semNeutral = ToAvColor(colors.SemanticNeutral);
        Resources["Color.Semantic.Success"] = semPlus;
        Resources["Color.Semantic.Error"] = semMinus;
        Resources["Color.Semantic.Neutral"] = semNeutral;

        SetOrUpdateBrush("Brush.Semantic.Success", semPlus);
        SetOrUpdateBrush("Brush.Semantic.Error", semMinus);
        SetOrUpdateBrush("Brush.Semantic.Neutral", semNeutral);
    }
}
