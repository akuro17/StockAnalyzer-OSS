using StockAnalyzer.Core.ReadOnly.SharedData;
using System.Globalization;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Discussion;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Drawing;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.Core.Services.ReinforcementLearning;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.Core.Services.Search.Query;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Prompts;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Resources;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.McpServer.Tools.Discussion;

namespace StockAnalyzer.McpServer;

/// <summary>Everything the host needs, built once at start-up; disposing it releases the services behind the gateway.</summary>
internal sealed class McpServerRuntime : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly Action? _prepareExecution;
    private readonly ToolExecutor? _executor;
    private readonly CancellationTokenSource? _degradedShutdown;

    public McpServerRuntime(
        ServiceProvider services,
        McpLimits limits,
        McpMessageDispatcher dispatcher,
        McpToolRegistry tools,
        Action? prepareExecution = null,
        ToolExecutor? executor = null,
        CancellationTokenSource? degradedShutdown = null)
    {
        _services = services;
        Limits = limits;
        Dispatcher = dispatcher;
        Tools = tools;
        _prepareExecution = prepareExecution;
        _executor = executor;
        _degradedShutdown = degradedShutdown;
    }

    /// <summary>
    /// Builds the execution gateway (start-up clean-up of old sandbox sessions) when the execution tools are on; nothing otherwise. A server run calls it
    /// before the first request; the help command never does.
    /// </summary>
    public void PrepareExecution() => _prepareExecution?.Invoke();

    public McpLimits Limits { get; }

    /// <summary>The tools the dispatcher offers; the help command lists them.</summary>
    public McpToolRegistry Tools { get; }

    public McpMessageDispatcher Dispatcher { get; }

    internal CancellationToken DegradedShutdownToken => _degradedShutdown?.Token ?? CancellationToken.None;

    internal bool IsDegradedDraining => _executor?.IsDegradedDraining ?? false;

    /// <summary>Only for tests: what the composition registered.</summary>
    internal IServiceProvider Services => _services;

    public void Dispose()
    {
        _executor?.Dispose();
        _degradedShutdown?.Dispose();
        _services.Dispose();
    }
}

/// <summary>The composition root of the server: configuration, limits, the read-only gateway, the tools.</summary>
internal static class McpServerComposition
{
    public const string ConfigurationFileName = "appsettings.json";

    /// <summary>The same file the GUI reads, next to the executable; it is optional, every value has a default.</summary>
    public static IConfiguration LoadConfiguration(
        string baseDirectory,
        string? userSettingsPathOverride = null,
        string? dataDirOverride = null,
        LogSink? log = null)
    {
        var builder = new ConfigurationBuilder()
            .SetBasePath(baseDirectory)
            .Add(MarketRateJsonSource(ConfigurationFileName));

        string userSettingsPath = userSettingsPathOverride
            ?? PathDiscovery.ResolveConfigPathWithoutCreating(Core.Models.Settings.McpServerSettings.UserConfigFileName);
        if (File.Exists(userSettingsPath))
        {
            IConfigurationRoot userConfig = BuildSettings(new ConfigurationBuilder().Add(MarketRateJsonSource(userSettingsPath)));

            var allowedEntries = new List<KeyValuePair<string, string?>>();
            var ignoredKeys = log is null ? null : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (KeyValuePair<string, string?> entry in userConfig.AsEnumerable())
            {
                if (entry.Value is null)
                {
                    continue;
                }

                if (IsAllowedUserMcpSettingKey(entry.Key))
                {
                    allowedEntries.Add(entry);
                }
                else if (ignoredKeys is not null && ignoredKeys.Add(entry.Key))
                {
                    // Redacted warning per distinct ignored administrator-only key per load; never log values or paths.
                    log!.Warning($"Ignored administrator-only setting key '{entry.Key}' in user configuration.");
                }
            }

            if (allowedEntries.Count > 0)
            {
                builder.Add(new McpLimitsSnapshot.UserOverlayConfigurationSource(allowedEntries));
            }
        }

        if (!string.IsNullOrWhiteSpace(dataDirOverride))
        {
            string fullDataDir = Path.GetFullPath(dataDirOverride.Trim());
            var dataDirEntries = new KeyValuePair<string, string?>[]
            {
                new("MarketDataSettings:DailyDataPath", Path.Combine(fullDataDir, "Daily")),
                new("MarketDataSettings:WeeklyDataPath", Path.Combine(fullDataDir, "Weekly")),
                new("MarketDataSettings:MonthlyDataPath", Path.Combine(fullDataDir, "Monthly")),
                new("MarketDataSettings:MetadataPath", Path.Combine(fullDataDir, "Metadata")),
                new("MarketDataSettings:TickerListPath", Path.Combine(fullDataDir, "Tickers.csv")),
            };
            builder.Add(new McpLimitsSnapshot.UserOverlayConfigurationSource(dataDirEntries));
        }

        return BuildSettings(builder);
    }

    private static IConfigurationRoot BuildSettings(IConfigurationBuilder builder)
    {
        try
        {
            return builder.Build();
        }
        catch (InvalidDataException error) when (error.InnerException is PortfolioMarketRateSettingsException marketRates)
        {
            // FileConfigurationProvider wraps errors raised while loading its stream.
            throw marketRates;
        }
    }

    private static McpLimitsSnapshot.AppSettingsConfigurationSource MarketRateJsonSource(string path)
    {
        var source = new McpLimitsSnapshot.AppSettingsConfigurationSource
        {
            Path = path,
            Optional = true,
            ReloadOnChange = false,
            ValidateJson = stream => ValidateAdditionalMarketRateKeys(stream, Path.GetFileName(path)),
        };
        // Preserve AddJsonFile's resolution of absolute user-settings paths outside the executable directory.
        source.ResolveFileProvider();
        return source;
    }

    private const string AdditionalMarketRatesPath =
        $"{PortfolioMarketRateSettings.SectionName}:{nameof(PortfolioMarketRateSettings.AdditionalPairs)}";

    private static void ValidateAdditionalMarketRateKeys(Stream stream, string provider)
    {
        // Inspect each provider's original names before JsonConfigurationProvider flattens them.
        // Compare separately per file; overlaying a key from another file is allowed.
        JsonDocument document;
        try
        {
            using var reader = new StreamReader(stream, leaveOpen: true);
            document = JsonDocument.Parse(reader.ReadToEnd(), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException)
        {
            return; // The existing provider owns general JSON syntax diagnostics.
        }

        using (document)
        {
            var spellings = new Dictionary<CurrencyCode, string>();
            var declarations = new HashSet<CurrencyCode>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Walk(document.RootElement, string.Empty);

            void Walk(JsonElement parent, string prefix)
            {
                if (parent.ValueKind != JsonValueKind.Object)
                    return;

                foreach (JsonProperty property in parent.EnumerateObject())
                {
                    string path = prefix.Length == 0 ? property.Name : $"{prefix}:{property.Name}";
                    if (path.StartsWith($"{AdditionalMarketRatesPath}:", StringComparison.OrdinalIgnoreCase))
                    {
                        if (AdditionalMarketRatesPath.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                            ReadAdditionalCurrency(property.Name, provider);
                        ReadOnlySpan<char> tail = path.AsSpan(AdditionalMarketRatesPath.Length + 1);
                        int separator = tail.IndexOf(':');
                        string raw = (separator < 0 ? tail : tail[..separator]).ToString();
                        CurrencyCode currency = ReadAdditionalCurrency(raw, provider);
                        if ((spellings.TryGetValue(currency, out string? first) && !string.Equals(first, raw, StringComparison.Ordinal))
                            || (separator < 0 && !declarations.Add(currency))
                            || !paths.Add(path))
                        {
                            throw new PortfolioMarketRateSettingsException(
                                $"{AdditionalMarketRatesPath}:{raw} is duplicated in {provider} (at {path}).");
                        }

                        spellings.TryAdd(currency, raw);
                    }
                    else if (!AdditionalMarketRatesPath.Equals(path, StringComparison.OrdinalIgnoreCase)
                             && !AdditionalMarketRatesPath.StartsWith($"{path}:", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (AdditionalMarketRatesPath.Equals(path, StringComparison.OrdinalIgnoreCase)
                        && property.Value.ValueKind is not JsonValueKind.Object)
                    {
                        throw new PortfolioMarketRateSettingsException($"{AdditionalMarketRatesPath} in {provider} must be a currency-keyed object.");
                    }

                    Walk(property.Value, path);
                }
            }
        }
    }

    private static CurrencyCode ReadAdditionalCurrency(string raw, string? provider = null)
    {
        string where = provider is null ? string.Empty : $" in {provider}";
        if (raw.Length != 3 || raw.Any(c => !char.IsAsciiLetter(c)))
        {
            throw new PortfolioMarketRateSettingsException(
                $"{AdditionalMarketRatesPath}:{raw}{where} must be an unpadded three-letter ASCII currency code.");
        }

        var currency = new CurrencyCode(raw);
        if (currency == CurrencyCode.USD || currency == CurrencyCode.JPY || currency == CurrencyCode.EUR)
        {
            throw new PortfolioMarketRateSettingsException(
                $"{AdditionalMarketRatesPath}:{raw}{where} is not allowed; USD requires no pair and JPY/EUR already have built-in entries.");
        }

        return currency;
    }

    internal static bool IsAllowedUserMcpSettingKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (key.StartsWith($"{Core.Models.Settings.McpServerSettings.SectionName}:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (key.StartsWith($"{Limits.McpLimits.SectionName}:", StringComparison.OrdinalIgnoreCase))
        {
            // HostMemoryShareRatio (PRF-09) and AiIntegration:Execution (M03) are reserved for admin-level appsettings.json only.
            const string hostMemoryShareKey = $"{Limits.McpLimits.SectionName}:{Core.Models.Settings.DynamicResourceBoundsCalculator.HostMemoryShareConfigKey}";
            if (key.Equals(hostMemoryShareKey, StringComparison.OrdinalIgnoreCase)
                || key.StartsWith($"{hostMemoryShareKey}:", StringComparison.OrdinalIgnoreCase)
                || key.Equals(SandboxedExecutionSettings.SectionName, StringComparison.OrdinalIgnoreCase)
                || key.StartsWith($"{SandboxedExecutionSettings.SectionName}:", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        return key.Equals("MarketDataSettings:TickerListPath", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The "RlPortfolio" section (defaults when absent), checked at start-up against the same limits as the GUI. A value outside the standard band runs and is
    /// logged; one outside the hard band stops the start-up.
    /// </summary>
    /// <exception cref="ExecutionLimitsException">A value is outside its hard band.</exception>
    private static Core.Models.Settings.RlPortfolioSettings ReadPortfolioSettings(IConfiguration configuration, LogSink log)
    {
        var settings = configuration.GetSection(Core.Models.Settings.RlPortfolioSettings.SectionName).Get<Core.Models.Settings.RlPortfolioSettings>()
            ?? new Core.Models.Settings.RlPortfolioSettings();
        try
        {
            foreach (string warning in Core.Models.Settings.RlPortfolioSettingsValidator.Validate(
                settings, Core.Models.ReinforcementLearning.RlTrainingValidation.FreezeLimits(continuous: true)))
            {
                log.Info(warning);
            }
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new ExecutionLimitsException($"{Core.Models.Settings.RlPortfolioSettings.SectionName}:{error.ParamName} = {error.ActualValue}: {error.Message.ReplaceLineEndings(" ")}");
        }

        return settings;
    }

    private static Core.Models.Settings.PortfolioMarketRateSettings ReadMarketRateSettings(IConfiguration configuration)
    {
        var defaults = new Core.Models.Settings.PortfolioMarketRateSettings();
        IConfigurationSection section = configuration.GetSection(PortfolioMarketRateSettings.SectionName);
        IConfigurationSection additions = section.GetSection(nameof(PortfolioMarketRateSettings.AdditionalPairs));
        var additionalPairs = new Dictionary<CurrencyCode, PortfolioMarketRatePairSettings>();
        foreach (IConfigurationSection pair in additions.GetChildren())
        {
            CurrencyCode currency = ReadAdditionalCurrency(pair.Key);
            if (additionalPairs.ContainsKey(currency))
            {
                throw new PortfolioMarketRateSettingsException($"{pair.Path} is duplicated after currency normalization.");
            }
            additionalPairs.Add(currency, ReadMarketRatePair(additions, pair.Key, defaults: null));
        }

        return new Core.Models.Settings.PortfolioMarketRateSettings
        {
            Jpy = ReadMarketRatePair(section, nameof(Core.Models.Settings.PortfolioMarketRateSettings.Jpy), defaults.Jpy),
            Eur = ReadMarketRatePair(section, nameof(Core.Models.Settings.PortfolioMarketRateSettings.Eur), defaults.Eur),
            AdditionalPairs = additionalPairs,
        };
    }

    private static Core.Models.Settings.PortfolioMarketRatePairSettings ReadMarketRatePair(
        IConfigurationSection parent,
        string pairName,
        Core.Models.Settings.PortfolioMarketRatePairSettings? defaults)
    {
        IConfigurationSection pairSection = parent.GetSection(pairName);
        string pairPrefix = pairSection.Path;
        if (!pairSection.Exists() && defaults is not null)
        {
            return new Core.Models.Settings.PortfolioMarketRatePairSettings
            {
                Symbol = TickerSymbol.Canonicalize(defaults.Symbol),
                Direction = defaults.Direction,
            };
        }

        IConfigurationSection symbolSection = pairSection.GetSection(nameof(Core.Models.Settings.PortfolioMarketRatePairSettings.Symbol));
        string rawSymbol = (symbolSection.Exists() ? symbolSection.Value : defaults?.Symbol) ?? string.Empty;
        if (!TickerSymbol.TryCanonicalizeNonSynthetic(rawSymbol, out string canonicalSymbol))
        {
            throw new PortfolioMarketRateSettingsException(
                $"{pairPrefix}:{nameof(Core.Models.Settings.PortfolioMarketRatePairSettings.Symbol)} must be a well-formed non-synthetic ticker symbol.");
        }

        Core.Models.Settings.PortfolioFxQuoteDirection direction = defaults?.Direction ?? default;
        IConfigurationSection directionSection = pairSection.GetSection(nameof(Core.Models.Settings.PortfolioMarketRatePairSettings.Direction));
        if (directionSection.Exists() || defaults is null)
        {
            string? rawDirection = directionSection.Value;
            // Enum binding also accepts comma-separated enum names and combines their bits.
            // Additional pairs require one explicit value; keep the legacy Jpy/Eur binder unchanged.
            if (string.IsNullOrWhiteSpace(rawDirection) || (defaults is null && rawDirection.Contains(',')))
            {
                throw new PortfolioMarketRateSettingsException(
                    $"{pairPrefix}:{nameof(Core.Models.Settings.PortfolioMarketRatePairSettings.Direction)} must be {nameof(Core.Models.Settings.PortfolioFxQuoteDirection.CurrencyPerUsd)} or {nameof(Core.Models.Settings.PortfolioFxQuoteDirection.UsdPerCurrency)}.");
            }

            try
            {
                direction = directionSection.Get<Core.Models.Settings.PortfolioFxQuoteDirection>();
            }
            catch (InvalidOperationException error)
            {
                throw new PortfolioMarketRateSettingsException(
                    $"{pairPrefix}:{nameof(Core.Models.Settings.PortfolioMarketRatePairSettings.Direction)} must be {nameof(Core.Models.Settings.PortfolioFxQuoteDirection.CurrencyPerUsd)} or {nameof(Core.Models.Settings.PortfolioFxQuoteDirection.UsdPerCurrency)}.",
                    error);
            }

            if (!Enum.IsDefined(direction))
            {
                throw new PortfolioMarketRateSettingsException(
                    $"{pairPrefix}:{nameof(Core.Models.Settings.PortfolioMarketRatePairSettings.Direction)} must be {nameof(Core.Models.Settings.PortfolioFxQuoteDirection.CurrencyPerUsd)} or {nameof(Core.Models.Settings.PortfolioFxQuoteDirection.UsdPerCurrency)}.");
            }
        }

        return new Core.Models.Settings.PortfolioMarketRatePairSettings
        {
            Symbol = canonicalSymbol,
            Direction = direction,
        };
    }

    /// <exception cref="McpLimitsException">A configured limit is outside its hard band.</exception>
    /// <exception cref="ExecutionLimitsException">A configured execution setting is outside its band (only when <paramref name="enableExecution"/>), or a configured <c>RlPortfolio</c> value is outside its hard band.</exception>
    /// <param name="templatesDirectory">Only for hosts and tests that keep the Screener templates elsewhere; null reads the application's own template folder.</param>
    /// <param name="backtestTemplatesDirectory">The same for the backtest-condition templates. When only <paramref name="templatesDirectory"/> is given, there are no backtest templates (the application's folder is not read).</param>
    /// <param name="enableExecution">Offer the execution tools (<c>--enable-execution</c>); without it they are neither registered nor built, and the execution sandbox folder is never touched (sa_check_rl_playback_preflight alone may create a transient RlReplay working folder below the operating system's temporary folder).</param>
    /// <param name="executionGateway">Only for tests: the gateway the execution tools use instead of the real one.</param>
    /// <param name="workspaceSource">Only for tests: the workspace source used instead of reading the application's default workspace file.</param>
    /// <param name="rlRegistry">Only for tests: the RL model registry used instead of the application's default registry.</param>
    /// <param name="portfolioSource">Only for tests: the portfolio source used instead of reading the application's saved portfolio files.</param>
    /// <param name="noteSource">Only for tests: the note source used instead of opening the application's notes database.</param>
    /// <param name="registeredIndicatorSource">Only for tests: the registered indicator source used instead of reading the application's source indicator and dynamic period driver files.</param>
    /// <param name="drawingSource">Only for tests: the drawing document source used instead of reading the application's Data/Drawings files.</param>
    /// <param name="gatewayWrapper">Only for tests: wraps the read-only gateway every data tool uses (a decorator that forwards the calls and changes a result).</param>
    /// <param name="enableDiscussion">Offer the discussion tools (<c>--enable-discussion</c>) and record every tool call in the command log; without it neither exists and the discussion settings are never read. The board itself is built when the first discussion tool is called.</param>
    /// <param name="discussionGateway">Only for tests: the gateway the discussion tools use instead of the real board.</param>
    /// <param name="timeProvider">Only for tests: the clock of the board and the command log.</param>
    /// <param name="commandLog">Only for tests: the command log instead of the real one.</param>
    /// <param name="toolsets">Optional CLI <c>--toolset</c> profile names restricting registered read-only tools; null registers all.</param>
    /// <param name="responseFormat">Selects whether <c>tools/call</c> emits <c>structuredContent</c> (<see cref="McpResponseFormat.Dual"/>) or omits it (<see cref="McpResponseFormat.TextOnly"/>).</param>
    /// <param name="compactDefaults">When true (<c>--compact-defaults</c>), allowlisted tools default to compact/rounded outputs when callers omit formatting parameters.</param>
    /// <param name="trainingLimitSource">The user settings and machine behind the supervised training limits (with <paramref name="enableExecution"/>); null reads no user file and keeps the legacy limits.</param>
    /// <param name="progressiveDiscovery">When true (<c>--progressive-discovery</c>), <c>tools/list</c> exposes only <c>sa_search_tools</c> and <c>sa_invoke_tool</c> (plus <c>sa_invoke_action</c> when non-read-only tools are active) while keeping all active tools callable on demand.</param>
    /// <param name="enableNotesWrite">Offer the note tools (<c>--enable-notes-write</c>); without it the writer is neither registered nor built and its settings are never read.</param>
    /// <param name="noteWriteService">Only for tests: the writer the note tools use instead of the real one.</param>
    /// <param name="notesDirectory">Only for tests and hosts that keep the notes elsewhere: the folder of notes.db for both the reader and the writer.</param>
    /// <param name="enablePortfolioWrite">Offer the portfolio transaction write tools (<c>--enable-portfolio-write</c>); without it the writer is neither registered nor built and its settings are never read.</param>
    /// <param name="portfolioWriteService">Only for tests: the writer the portfolio tools use instead of the real one.</param>
    /// <param name="portfoliosDirectory">Only for tests and hosts that keep the portfolio files elsewhere: the folder of Portfolios for both the reader and the writer.</param>
    /// <param name="chartAppearanceSource">Only for tests: the read-only chart appearance source used for UserSettings chart rendering.</param>
    /// <param name="enableChartExport">Offer the opt-in chart export tool (<c>--enable-chart-export</c>); without it the tool is neither registered nor built.</param>
    /// <param name="chartExportWriteGateway">Only for tests: the chart export write gateway used instead of the real filesystem gateway.</param>
    /// <param name="chartExportsDirectory">Only for tests and hosts that keep chart exports elsewhere: the root directory for chart image exports.</param>
    /// <param name="noteQueryService">Only for tests: the note query service used instead of the default one.</param>
    /// <param name="enforceCompleteDataDirectories">Only for tests: explicitly enforces or bypasses the <see cref="ReadOnlyDataTree"/> completeness guard on symbol/ticker tools; defaults to <see langword="true"/> when <paramref name="gatewayWrapper"/> is null.</param>
    public static McpServerRuntime Create(
        IConfiguration configuration,
        LogSink log,
        string? templatesDirectory = null,
        string? backtestTemplatesDirectory = null,
        bool enableExecution = false,
        ISandboxedExecutionGateway? executionGateway = null,
        IReadOnlyWorkspaceSource? workspaceSource = null,
        IRlModelGenerationRegistry? rlRegistry = null,
        Func<IReadOnlyStockAnalyzerGateway, IReadOnlyStockAnalyzerGateway>? gatewayWrapper = null,
        bool enableDiscussion = false,
        IDiscussionGateway? discussionGateway = null,
        TimeProvider? timeProvider = null,
        ICommandLog? commandLog = null,
        IReadOnlyPortfolioSource? portfolioSource = null,
        IReadOnlyNoteSource? noteSource = null,
        IReadOnlyRegisteredIndicatorSource? registeredIndicatorSource = null,
        IReadOnlyDrawingDocumentSource? drawingSource = null,
        IReadOnlyList<string>? toolsets = null,
        McpResponseFormat responseFormat = McpResponseFormat.Dual,
        bool compactDefaults = false,
        bool progressiveDiscovery = false,
        ITrainingLimitSource? trainingLimitSource = null,
        bool enableNotesWrite = false,
        INoteExternalWriteService? noteWriteService = null,
        string? notesDirectory = null,
        bool enablePortfolioWrite = false,
        IPortfolioExternalWriteService? portfolioWriteService = null,
        string? portfoliosDirectory = null,
        IReadOnlyChartAppearanceSource? chartAppearanceSource = null,
        bool enableChartExport = false,
        IChartExportWriteGateway? chartExportWriteGateway = null,
        string? chartExportsDirectory = null,
        INoteQueryService? noteQueryService = null,
        bool enableDrawingsWrite = false,
        IAiDrawingWriteService? aiDrawingWriteService = null,
        string? aiDrawingsDirectory = null,
        bool enableWatchlistWrite = false,
        WatchlistWorkspaceStore? watchlistStore = null,
        bool enableLiveChartControl = false,
        string? liveChartPipeNameOverride = null,
        bool? enforceCompleteDataDirectories = null,
        bool allowUnisolatedExecution = false,
        INetworkIsolationProbe? networkIsolationProbe = null,
        IExecutionAdmissionAuditLog? executionAuditLog = null,
        IExecutionPrincipalProvider? executionPrincipalProvider = null,
        IExecutionAdmissionGate? executionAdmissionGate = null)
    {
        McpLimits limits = configuration.GetSection(McpLimits.SectionName).Get<McpLimits>() ?? new McpLimits();
        McpLimitsSnapshot limitSnapshot = McpLimitsSnapshot.Create(limits, configuration);
        Core.Models.Settings.RlPortfolioSettings portfolioSettings = ReadPortfolioSettings(configuration, log);
        Core.Models.Settings.PortfolioMarketRateSettings marketRateSettings = ReadMarketRateSettings(configuration);

        var collection = new ServiceCollection().AddStockAnalyzerReadOnlyCore(configuration);
        collection.TryAddSingleton<ILogger<StockAnalyzerSettings>>(new LogSinkLogger<StockAnalyzerSettings>(log));
        collection.TryAddSingleton<ILogger<TimeFrameManager>>(new LogSinkLogger<TimeFrameManager>(log));
        collection.TryAddSingleton<ILogger<FileReadOnlyChartAppearanceSource>>(new LogSinkLogger<FileReadOnlyChartAppearanceSource>(log));
        // The portfolio preflight and the portfolio training run of the execution gateway use the settings the GUI reads from the same section.
        collection.AddSingleton(portfolioSettings);
        if (enableExecution)
        {
            // The gateway's information log (job ids and states) goes to standard error; the orchestrator's own log is not routed anywhere.
            collection.AddSingleton<ILogger<SandboxedExecutionGateway>>(new LogSinkLogger<SandboxedExecutionGateway>(log));
            if (trainingLimitSource is not null)
            {
                collection.AddSingleton(trainingLimitSource);
            }

            if (networkIsolationProbe is not null)
            {
                collection.AddSingleton(networkIsolationProbe);
            }

            if (executionAuditLog is not null)
            {
                collection.AddSingleton(executionAuditLog);
            }

            if (executionPrincipalProvider is not null)
            {
                collection.AddSingleton(executionPrincipalProvider);
            }

            if (executionAdmissionGate is not null)
            {
                collection.AddSingleton(executionAdmissionGate);
            }

            collection.AddStockAnalyzerSandboxedExecution(
                configuration,
                enableExecution: true,
                allowUnisolatedExecution: allowUnisolatedExecution);
        }

        if (enableDiscussion)
        {
            // Test replacements are registered first: the registration below only fills what is still missing.
            if (timeProvider is not null)
            {
                collection.AddSingleton(timeProvider);
            }

            if (commandLog is not null)
            {
                collection.AddSingleton(commandLog);
            }

            if (discussionGateway is not null)
            {
                collection.AddSingleton(discussionGateway);
            }

            collection.AddStockAnalyzerDiscussion(configuration, log.Info, log.Error, McpDisclaimerConstants.ResearchNotAdvice);
        }

        if (enableWatchlistWrite)
        {
            collection.AddSingleton<ILogger<WatchlistWorkspaceStore>>(new LogSinkLogger<WatchlistWorkspaceStore>(log));
            collection.AddSingleton<IWatchlistExternalWriteService>(sp => new WatchlistExternalWriteService(
                    watchlistStore ?? new WatchlistWorkspaceStore(WorkspaceWriteLease.DefaultPath, sp.GetRequiredService<ILogger<WatchlistWorkspaceStore>>()),
                    sp.GetRequiredService<IReadOnlyMarketDataSource>(), sp.GetRequiredService<IReadOnlyStockAnalyzerGateway>(),
                    timeProvider ?? TimeProvider.System));
        }

        if (notesDirectory is not null)
        {
            // One registration: the reader and the writer move together.
            collection.Replace(ServiceDescriptor.Singleton(NotesDatabaseLocation.FromDirectory(notesDirectory)));
        }

        if (enableNotesWrite)
        {
            try
            {
                collection.AddSingleton(configuration.GetSection(NoteWriteSettings.SectionName).Get<NoteWriteSettings>() ?? new NoteWriteSettings());
            }
            catch (InvalidOperationException error)
            {
                // The binder throws this for a value it cannot convert; the host reports it like every other configuration error.
                throw new NotesWriteSettingsException(
                    $"{NoteWriteSettings.SectionName}:{nameof(NoteWriteSettings.AllowModifyAppNotes)} must be true or false.", error);
            }

            collection.AddSingleton<ILogger<NoteExternalWriteService>>(new LogSinkLogger<NoteExternalWriteService>(log));
            if (noteWriteService is not null)
            {
                collection.AddSingleton(noteWriteService);
            }

            collection.AddStockAnalyzerNoteWriting();
        }

        if (portfoliosDirectory is not null)
        {
            // One registration: the reader and the writer move together.
            collection.Replace(ServiceDescriptor.Singleton(PortfoliosLocation.FromDirectory(portfoliosDirectory)));
        }

        if (enablePortfolioWrite)
        {
            IConfigurationSection section = configuration.GetSection(PortfolioWriteSettings.SectionName);
            PortfolioWriteSettings portfolioWriteSettings;
            try
            {
                portfolioWriteSettings = section.Get<PortfolioWriteSettings>() ?? new PortfolioWriteSettings();
                PortfolioJournalLimits.Validate(portfolioWriteSettings);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentOutOfRangeException)
            {
                throw new PortfolioWriteSettingsException(FormatPortfolioWriteSettingsError(section, error), error);
            }

            collection.AddSingleton(portfolioWriteSettings);

            collection.AddSingleton<ILogger<PortfolioExternalWriteService>>(new LogSinkLogger<PortfolioExternalWriteService>(log));
            if (portfolioWriteService is not null)
            {
                collection.AddSingleton(portfolioWriteService);
            }

            collection.AddStockAnalyzerPortfolioWriting();
        }

        // The portfolio preflight reads the same configured market-data folders as the other tools (not only the fixed Data folders).
        collection.AddSingleton<IRlPortfolioService>(sp => new RlPortfolioService(
            portfolioSettings,
            sourceFolders: RlLocalSourceFolders.FromSettings(sp.GetRequiredService<IOptions<MarketDataSettings>>().Value),
            quarantineStore: sp.GetService<IOhlcQuarantineStore>()));

        if (templatesDirectory is not null || backtestTemplatesDirectory is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<IReadOnlyTemplateSource>(new FileReadOnlyTemplateSource(
                templatesDirectory ?? PathDiscovery.ResolveTemplatesDirectoryWithoutCreating(TemplateType.Screener),
                backtestTemplatesDirectory ?? (templatesDirectory is null ? PathDiscovery.ResolveTemplatesDirectoryWithoutCreating(TemplateType.BacktestCondition) : null))));
        }

        if (workspaceSource is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<IReadOnlyWorkspaceSource>(workspaceSource));
        }

        if (portfolioSource is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<IReadOnlyPortfolioSource>(portfolioSource));
        }

        if (registeredIndicatorSource is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<IReadOnlyRegisteredIndicatorSource>(registeredIndicatorSource));
        }

        // The saved drawing file is read under the byte limit of the contract (the registration of the Core library has the library default).
        // A factory, as the library registration is: the folder is resolved when the source is first needed, not while the composition is built.
        collection.Replace(ServiceDescriptor.Singleton<IReadOnlyDrawingDocumentSource>(sp => drawingSource ?? FileReadOnlyDrawingDocumentSource.ForApplicationData(
            limits.MaxDrawingFileBytes,
            sp.GetRequiredService<ISymbolLookupSnapshotProvider>())));

        if (noteSource is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<IReadOnlyNoteSource>(noteSource));
        }

        if (noteQueryService is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<INoteQueryService>(noteQueryService));
        }
        else if (noteSource is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<INoteQueryService>(_ => new ReadOnlyNoteSourceQueryAdapter(noteSource)));
        }

        if (rlRegistry is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<IRlModelGenerationRegistry>(rlRegistry));
        }

        if (chartAppearanceSource is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<IReadOnlyChartAppearanceSource>(chartAppearanceSource));
        }

        ServiceProvider services = collection.BuildServiceProvider();
        try
        {
            ReadOnlyDataTree tree = services.GetRequiredService<ReadOnlyDataTree>();
            if (!tree.AreDataDirectoriesComplete)
            {
                log.Warning($"The data folder is incomplete ({string.Join(", ", tree.MissingRequiredDataDirectoryItems)}); data tools return empty results until it is complete.");
            }
            else if (!tree.IsComplete)
            {
                log.Info($"The ticker registration list is absent ({string.Join(", ", tree.MissingItems)}); read-only tools operate from stored data without creating it.");
            }

            MarketDataSettings marketData = services.GetRequiredService<IOptions<MarketDataSettings>>().Value;
            SharedDataOptions sharedDataOptions = services.GetRequiredService<SharedDataOptions>();
            SharedDataPathResolver sharedDataResolver = services.GetRequiredService<SharedDataPathResolver>();
            var sanitizer = ErrorMessageSanitizer.ForMcpDiagnostics(KnownRoots(marketData, sharedDataOptions.ResolveRoot(), chartExportsDirectory, chartExportWriteGateway?.ExportRootDirectory));
            // The replay tools read the same configured market-data folders as the other data tools (not only the fixed Data folders).
            RlLocalSourceFolders rlSourceFolders = RlLocalSourceFolders.FromSettings(marketData);
            IReadOnlyStockAnalyzerGateway gateway = services.GetRequiredService<IReadOnlyStockAnalyzerGateway>();
            if (gatewayWrapper is not null)
            {
                gateway = gatewayWrapper(gateway);
            }

            var factory = services.GetRequiredService<IIndicatorFactory>();
            var catalogProvider = new ScreenerCatalogProvider();
            var catalog = new IndicatorCatalog(factory, catalogProvider);
            ReadOnlyDataTree? symbolDirectoryGuard = (enforceCompleteDataDirectories ?? (gatewayWrapper is null)) ? tree : null;
            var symbols = new SymbolResolver(gateway, symbolDirectoryGuard);
            var settings = services.GetRequiredService<IStockAnalyzerSettings>();
            var screenerCatalog = new ScreenerCatalog(catalogProvider, factory);
            var indicatorBinder = new IndicatorSettingsBinder(catalogProvider, factory);
            var screenerBinder = new ScreenerConditionBinder(catalog, indicatorBinder, screenerCatalog, settings);
            var backtestBinder = new BacktestConditionBinder(catalog, indicatorBinder, settings);
            var templateAdvisor = new ScreenerTemplateAdvisor(catalog);
            var templateWriter = new TemplateConditionWriter(catalog, screenerCatalog);
            var templateBuilder = new TemplateStructureBuilder(gateway, screenerBinder, backtestBinder, templateAdvisor, templateWriter, settings);
            var resolvedWorkspaceSource = services.GetRequiredService<IReadOnlyWorkspaceSource>();
            var groupResolver = services.GetService<ITickerGroupResolver>() ?? new TickerGroupResolver(gateway, resolvedWorkspaceSource);
            SandboxedExecutionSettings? executionSettings = enableExecution ? services.GetRequiredService<SandboxedExecutionSettings>() : null;
            if (executionSettings is not null && executionSettings.MaxPredictionBars > limits.MaxCandlesPerRequest)
            {
                throw new ExecutionLimitsException(
                    $"{SandboxedExecutionSettings.SectionName}:{nameof(SandboxedExecutionSettings.MaxPredictionBars)} is {executionSettings.MaxPredictionBars}; it must be at most {McpLimits.SectionName}:{nameof(McpLimits.MaxCandlesPerRequest)} ({limits.MaxCandlesPerRequest}).");
            }

            DiscussionSettings? discussionSettings = enableDiscussion ? services.GetRequiredService<DiscussionSettings>() : null;
            if (discussionSettings is not null)
            {
                DiscussionSettingsValidator.ValidateAgainstHost(discussionSettings, limits.MaxResponseBytes, limits.ToolTimeoutSeconds);
            }

            var crossTickerAlignment = services.GetService<IOptions<CrossTickerAlignmentSettings>>();
            var capabilitiesTool = new GetCapabilitiesTool(catalog, screenerCatalog, executionSettings, compactDefaults, limitSnapshot,
                () => new McpExecutionContractSnapshot(limits,
                    () => services.GetRequiredService<IPerformanceProfileService>(),
                    () => services.GetRequiredService<IResourceBudgetCoordinator>(),
                    () => McpExecutionContractSnapshot.ObserveHost(
                        services.GetService<IPerformanceProfileService>(), services.GetService<IResourceBudgetCoordinator>())), crossTickerAlignment);
            var dataIdentity = new InstanceDataIdentity(gateway, marketData.DailyDataPath);
            var settingsTool = new GetSettingsTool(settings, dataIdentity);
            var modelRegistry = services.GetService<IRlModelGenerationRegistry>() as ReadOnlyModelGenerationRegistry ?? new ReadOnlyModelGenerationRegistry();

            var calculateIndicators = new CalculateIndicatorsTool(gateway, symbols, catalog, indicatorBinder, new IndicatorChainPlan(factory), sanitizer, limits, compactDefaults);
            var activeWorkspaceTool = new GetActiveWorkspaceTool(resolvedWorkspaceSource, services.GetRequiredService<IReadOnlyRegisteredIndicatorSource>(), catalog, limits);
            var resultHandles = new McpResultHandleStore();
            var pairScreeningResultStore = new PairScreeningResultStore(timeProvider);
            var tools = new List<IMcpTool>
            {
                new ListTickersTool(gateway, groupResolver, limits, symbolDirectoryGuard),
                new SearchTickersTool(
                    gateway,
                    services.GetRequiredService<IMetadataSearchSnapshotProvider>(),
                    groupResolver,
                    services.GetRequiredService<IReadOnlyNoteSource>(),
                    limits,
                    resultHandles,
                    searchEngine: null,
                    templateSource: services.GetRequiredService<IReadOnlyTemplateSource>(),
                    presetCatalog: services.GetRequiredService<IRelationPresetCatalog>(),
                    knowledgeProvider: services.GetRequiredService<IKnowledgeSnapshotProvider>(),
                    entityAliasResolver: services.GetRequiredService<IEntityAliasResolver>()),
                new QueryKnowledgeTool(
                    services.GetRequiredService<IReadOnlyMarketDataSource>(),
                    services.GetRequiredService<IKnowledgeSnapshotProvider>(),
                    services.GetRequiredService<IRelationGraphQueryService>(),
                    services.GetRequiredService<IStructuredTagQueryService>(),
                    services.GetRequiredService<IReadOnlyTemplateSource>(),
                    services.GetRequiredService<IRelationPresetCatalog>(),
                    resultHandles,
                    limits),
                new ListTickerGroupsTool(gateway, resolvedWorkspaceSource, limits),
                new FilterTickersTool(gateway, groupResolver, screenerBinder, limits, resultHandles),
                new GetCandlesTool(gateway, symbols, limits, compactDefaults),
                new GetTickerMetadataTool(gateway, limits, resultHandles),
                new GetFundamentalsTool(
                    gateway,
                    symbols,
                    services.GetRequiredService<IReadOnlyFundamentalsSource>(),
                    services.GetRequiredService<ISplitDividendSource>(),
                    limits,
                    timeProvider),
                capabilitiesTool,
                settingsTool,
                calculateIndicators,
                new CalculateIndicatorsBatchTool(calculateIndicators, symbols, groupResolver, sanitizer, limits, resultHandles, compactDefaults),
                new GetPortfolioSummaryTool(services.GetRequiredService<IReadOnlyPortfolioSource>(), gateway, limits, marketRateSettings),
                new AnalyzePortfolioRiskTool(services.GetRequiredService<IReadOnlyPortfolioSource>(), gateway, symbols, limits, compactDefaults),
                new SearchNotesTool(services.GetRequiredService<INoteQueryService>(), limits, compactDefaults),
                new ListUpcomingCatalystsTool(services.GetRequiredService<INoteQueryService>(), limits, timeProvider),
                activeWorkspaceTool,
                new RunScreenerTool(
                    gateway, groupResolver, screenerBinder, ScreenerValueExtractor.Default, templateAdvisor, settings, limits, resultHandles,
                    crossTickerAlignment),
                new ListTemplatesTool(gateway, templateAdvisor, backtestBinder),
                new RunBacktestTool(gateway, symbols, backtestBinder, limits, compactDefaults),
                new ExtractSignalEventsTool(
                    gateway, symbols, backtestBinder, factory, limits, compactDefaults,
                    crossTickerAlignment),
                new DetectDivergencesTool(gateway, symbols, catalog, indicatorBinder, factory, limits),
                new OptimizeBacktestTool(gateway, symbols, backtestBinder, limits, compactDefaults),
                new RunWalkForwardTool(gateway, symbols, backtestBinder, limits, compactDefaults),
                new RunPortfolioBacktestTool(gateway, groupResolver, symbols, backtestBinder, limits, resultHandles, compactDefaults),
                new RunRebalanceBacktestTool(
                    gateway,
                    groupResolver,
                    symbols,
                    screenerBinder,
                    services.GetRequiredService<Core.Services.Backtest.Rebalance.IRebalanceBacktestService>(),
                    limits,
                    resultHandles),
                new CalculateReverseWatchTool(gateway, symbols, limits),
                new CalculateChartSeriesTool(gateway, symbols, limits, compactDefaults),
                new RenderChartImageTool(gateway, symbols, catalog, indicatorBinder, new IndicatorChainPlan(factory), limits, services.GetRequiredService<IReadOnlyDrawingDocumentSource>(), compactDefaults, services.GetRequiredService<IReadOnlyChartAppearanceSource>(), services.GetRequiredService<IResourceBudgetCoordinator>(), chartExportEnabled: enableChartExport),
                new RenderSankeyImageTool(limits, services.GetRequiredService<IReadOnlyChartAppearanceSource>()),
                new CalculateVolumeProfileTool(gateway, symbols, limits, compactDefaults),
                new AnalyzeMarketStructureTool(gateway, symbols, limits),
                new FindSupportResistanceTool(gateway, symbols, limits),
                new CalculateDrawingValuesTool(gateway, symbols, limits),
                new GetChartDrawingsTool(services.GetRequiredService<IReadOnlyDrawingDocumentSource>(), gateway, symbols, limits),
                new DetectCandlePatternsTool(gateway, symbols, limits),
                new DetectChartPatternsTool(gateway, symbols, limits),
                new AnalyzeCyclesTool(gateway, symbols, limits),
                new ProjectPricePathTool(gateway, symbols, limits, compactDefaults),
                new GetSeasonalityTool(gateway, symbols, limits, compactDefaults),
                new CalculateRelativePerformanceTool(gateway, symbols, sanitizer, limits, compactDefaults),
                new CalculateCrossAssetStatsTool(gateway, symbols, groupResolver, limits, resultHandles, compactDefaults),
                new CalculateMarketBreadthTool(gateway, symbols, groupResolver, limits, resultHandles),
                new CheckPortfolioRlPreflightTool(symbols, sanitizer, services.GetService<IRlPortfolioService>(), gateway),
                new CheckRlPlaybackPreflightTool(symbols, sanitizer, services.GetService<IRlModelGenerationRegistry>(), sourceFolders: rlSourceFolders, gateway: gateway, quarantineStore: services.GetService<IOhlcQuarantineStore>()),
                new ListModelsTool(symbols, modelRegistry, limits),
                new GetModelExplanationTool(gateway, symbols, modelRegistry),
                new GetSymbolCoverageTool(gateway, limits, dataIdentity),
                new ValidateConditionTreeTool(gateway, screenerBinder, backtestBinder, limits),
                new GetTemplateDetailTool(gateway, templateWriter),
                new BuildTemplateTool(templateBuilder),
                new EvaluateExpressionsTool(limits),
                new ListResultHandlesTool(resultHandles),
                new GetResultPageTool(resultHandles, limits),
                new ScreenCointegratedPairsTool(gateway, limits, pairScreeningResultStore, compactDefaults),
                new GetPairScreeningResultsTool(pairScreeningResultStore, limits),
                new AnalyzePairSpreadTool(gateway, limits, compactDefaults),
                new BacktestPairStrategyTool(gateway, limits, compactDefaults),
                new EvaluatePairRisksTool(gateway, limits, compactDefaults),
                new AnalyzeMultivariateStatArbTool(gateway, limits, compactDefaults),
                new ListEdinetFilingsTool(services.GetRequiredService<EdinetManifestSource>()),
                new QueryCompanyMasterTool(services.GetRequiredService<CompanyMasterSource>()),
                new ListIndexConstituentsTool(new IndexConstituentsSource(sharedDataResolver)),
                new CalculateLocalMarketCapTool(
                    services.GetRequiredService<ISplitDividendSource>(),
                    new JQuantsSummarySource(sharedDataResolver)),
            };

            Action? prepareExecution = null;
            if (executionSettings is not null)
            {
                ISandboxedExecutionGateway execution;
                if (executionGateway is not null)
                {
                    execution = executionGateway;
                }
                else
                {
                    var deferred = new DeferredSandboxedExecutionGateway(services);
                    prepareExecution = deferred.Prepare;
                    execution = deferred;
                }

                tools.Add(new StartTrainingTool(execution, symbols, limits));
                tools.Add(new GetTrainingStatusTool(execution, sanitizer));
                tools.Add(new CancelTrainingTool(execution));
                tools.Add(new ListTrainingJobsTool(execution, sanitizer));
                tools.Add(new StartRlTrainingTool(execution, symbols));
                tools.Add(new StartPortfolioRlTrainingTool(execution, symbols));
                tools.Add(new RunOnnxPredictionTool(execution, gateway, symbols, new MLDataProcessor(), limits, executionSettings));
                tools.Add(new GetRlPlaybackTool(symbols, services.GetService<IRlModelGenerationRegistry>(), sourceFolders: rlSourceFolders, quarantineStore: services.GetService<IOhlcQuarantineStore>()));
                tools.Add(new GetModelAttentionTool(gateway, symbols, settings: settings, registry: modelRegistry, limits: limits, sanitizer: sanitizer));
            }

            ClientIdentity? identity = null;
            IToolCallObserver? observer = commandLog is not null ? new CommandLogObserver(commandLog) : null;
            McpToolRegistry? registryOfTools = null; // the analysis snapshot tool looks tools up by name, and is itself one of them
            if (discussionSettings is not null)
            {
                identity = new ClientIdentity();
                observer = new CommandLogObserver(services.GetRequiredService<ICommandLog>());
                IDiscussionGateway board = new DeferredDiscussionGateway(services);
                tools.Add(new DiscussionCreateTool(board, identity));
                tools.Add(new DiscussionJoinTool(board, identity));
                tools.Add(new DiscussionLeaveTool(board, identity));
                tools.Add(new DiscussionPostTool(board, identity, discussionSettings));
                tools.Add(new DiscussionReadTool(board, identity, discussionSettings, compactDefaults));
                tools.Add(new DiscussionStatusTool(board, identity));
                tools.Add(new DiscussionCloseTool(board, identity));
                tools.Add(new DiscussionAttachAnalysisTool(board, identity, () => registryOfTools!, progressiveDiscovery));
                tools.Add(new DiscussionGetAnalysisTool(board, identity));
            }

            if (enableNotesWrite)
            {
                identity ??= new ClientIdentity(); // the journal records which client wrote
                var noteSourceForTools = services.GetRequiredService<IReadOnlyNoteSource>();
                var writer = services.GetRequiredService<INoteExternalWriteService>();
                var noteWriteSettings = services.GetRequiredService<NoteWriteSettings>();
                tools.Add(new GetNoteTool(noteSourceForTools, writer));
                var preview = writer as INoteSinglePreviewService; // Never fall back to another store for an injected writer.
                tools.Add(new CreateNoteTool(writer, preview, symbols, identity));
                tools.Add(new UpdateNoteTool(writer, preview, symbols, identity));
                tools.Add(new DeleteNoteTool(writer, preview, identity));
                tools.Add(new GetNotesStatusTool(services.GetRequiredService<INoteStatusSource>(), noteWriteSettings));
                tools.Add(new ListNoteChangesTool(services.GetRequiredService<INoteJournalSource>(), limits));
                tools.Add(new ListTrashedNotesTool(services.GetRequiredService<INoteTrashSource>(), limits));
                tools.Add(new UpsertNotesBulkTool(services.GetRequiredService<INoteBulkWriteService>(), gateway, limits, identity));
            }

            if (enablePortfolioWrite)
            {
                identity ??= new ClientIdentity();
                var portfolioWriter = services.GetRequiredService<IPortfolioExternalWriteService>();
                var portfolioWriteSettings = services.GetRequiredService<PortfolioWriteSettings>();
                tools.Add(new GetPortfolioTransactionTool(portfolioWriter, portfolioWriteSettings));
                tools.Add(new AddPortfolioTransactionTool(portfolioWriter, identity));
                tools.Add(new UpdatePortfolioTransactionTool(portfolioWriter, identity));
                tools.Add(new DeletePortfolioTransactionTool(portfolioWriter, identity));
            }

            if (enableChartExport)
            {
                IChartExportWriteGateway exportGateway = chartExportWriteGateway
                    ?? (chartExportsDirectory is not null
                        ? new FileChartExportWriteGateway(chartExportsDirectory, limits.MaxManifestBytes)
                        : new FileChartExportWriteGateway(PathDiscovery.ResolveChartExportsDirectoryWithoutCreating(), limits.MaxManifestBytes));
                tools.Add(new ExportChartImagesTool(
                    gateway,
                    symbols,
                    groupResolver,
                    catalog,
                    indicatorBinder,
                    new IndicatorChainPlan(factory),
                    limits,
                    exportGateway,
                    sanitizer,
                    services.GetRequiredService<IReadOnlyDrawingDocumentSource>(),
                    services.GetRequiredService<IReadOnlyChartAppearanceSource>(),
                    services.GetRequiredService<IResourceBudgetCoordinator>()));
            }

            if (enableWatchlistWrite)
            {
                var writer = services.GetRequiredService<IWatchlistExternalWriteService>();
                foreach (var operation in Enum.GetValues<WatchlistOperation>())
                    tools.Add(new WatchlistWriteTool(operation, writer));
            }

            if (enableDrawingsWrite)
            {
                identity ??= new ClientIdentity();
                AiDrawingWriteSettings drawingsWriteSettings = configuration.GetSection(AiDrawingWriteSettings.SectionName).Get<AiDrawingWriteSettings>()
                    ?? new AiDrawingWriteSettings();
                IAiDrawingWriteService drawingsWriter = aiDrawingWriteService
                    ?? new AiDrawingWriteService(aiDrawingsDirectory, drawingsWriteSettings);
                tools.Add(new GetAiDrawingsTool(drawingsWriter, gateway, symbols));
                tools.Add(new MutateAiDrawingsTool(drawingsWriter, gateway, symbols, identity, limits));
            }

            if (enableLiveChartControl)
            {
                string pipeName = !string.IsNullOrWhiteSpace(liveChartPipeNameOverride)
                    ? liveChartPipeNameOverride
                    : StockAnalyzer.Core.LiveChartIpc.LiveChartIpcPipeKey.BuildPipeName(
                        Environment.UserName,
                        StockAnalyzer.Core.Discussion.DiscussionSharingKey.ResolveDataFolder(marketData.DailyDataPath));
                tools.Add(new GetLiveChartStateTool(pipeName));
                tools.Add(new ControlLiveChartTool(pipeName));
            }

            List<IMcpTool> activeTools = McpToolsetCatalog.Filter(tools, toolsets);
            McpToolRegistry registry;
            if (!progressiveDiscovery)
            {
                registry = new McpToolRegistry(activeTools);
            }
            else
            {
                var profilesByName = new Dictionary<string, string>(activeTools.Count, StringComparer.Ordinal);
                foreach (IMcpTool active in activeTools)
                {
                    profilesByName[active.Name] = McpToolsetCatalog.ProfileOf(active);
                }

                bool hasNonReadOnly = activeTools.Any(t => !t.IsReadOnly);
                var searchTool = new SearchToolsTool(() => registryOfTools!, profilesByName, responseFormat, hasNonReadOnly);
                var invokeReadOnlyTool = new InvokeToolProxyTool(readOnlyOnly: true);
                IMcpTool[] metaTools = hasNonReadOnly
                    ? new IMcpTool[] { invokeReadOnlyTool, new InvokeToolProxyTool(readOnlyOnly: false), searchTool }
                    : new IMcpTool[] { invokeReadOnlyTool, searchTool };
                registry = new McpToolRegistry(metaTools, activeTools.Concat(metaTools));
            }

            registryOfTools = registry;
            var catalogStatus = McpCatalogRuntimeStatus.FromConfiguration(
                toolsets,
                progressiveDiscovery,
                executionSettings is not null,
                discussionSettings is not null,
                enableNotesWrite,
                enablePortfolioWrite,
                enableChartExport,
                enableDrawingsWrite, enableWatchlistWrite, enableLiveChartControl);
            var degradedShutdown = new CancellationTokenSource();
            ToolExecutor? executor = null;
            try
            {
                executor = new ToolExecutor(
                    limits,
                    sanitizer,
                    log,
                    observer,
                    responseFormat,
                    registry,
                    progressiveDiscovery,
                    onDegradedDraining: () =>
                    {
                        try
                        {
                            degradedShutdown.Cancel();
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    },
                    catalogStatus: catalogStatus);
                string toolDocPrefix = ToolJson.ToolDocPrefix;
                var resources = new McpResourceRegistry(
                    new[]
                    {
                        new McpResource(
                            $"{McpResourceRegistry.UriScheme}catalog/indicators",
                            "Indicator catalogue",
                            "Every indicator type with its parameters (default, range), output series and flags; the same content as sa_get_capabilities with includeDetails, except its execution block.",
                            McpResourceRegistry.JsonMimeType,
                            capabilitiesTool.IndicatorCatalogJson),
                        new McpResource(
                            $"{McpResourceRegistry.UriScheme}catalog/screener",
                            "Screener catalogue",
                            "The columns, patterns, price sources and operators sa_run_screener accepts, and the columns it cannot read.",
                            McpResourceRegistry.JsonMimeType,
                            capabilitiesTool.ScreenerCatalogJson),
                        new McpResource(
                            $"{McpResourceRegistry.UriScheme}settings/current",
                            "Current settings",
                            "The allow-listed application settings (limits and defaults); the same content as sa_get_settings. File locations and credentials are never included.",
                            McpResourceRegistry.JsonMimeType,
                            cancellationToken => settingsTool.BuildAsync(null, cancellationToken)),
                        new McpResource(
                            GetActiveWorkspaceTool.ResourceUri,
                            "Active workspace",
                            "The chart set-up the user last saved (symbol, time frame, active indicators) and the same indicators as an sa_calculate_indicators request; the same content as sa_get_active_workspace. Unsaved edits are not included.",
                            McpResourceRegistry.JsonMimeType,
                            cancellationToken => ReadActiveWorkspaceAsync(activeWorkspaceTool, cancellationToken)),
                        new McpResource(
                            $"{McpResourceRegistry.UriScheme}diagnostics/runtime",
                            "Runtime diagnostics",
                            "Read-only snapshot of executor turn health, abandoned call counts, degraded-draining state, and active catalog profiles/opt-in flags.",
                            McpResourceRegistry.JsonMimeType,
                            executor.GetRuntimeDiagnosticsJson),
                    },
                    new[]
                    {
                        new McpResourceTemplate(
                            $"{toolDocPrefix}{{name}}",
                            "Tool documentation",
                            "Full Markdown reference for one active MCP tool.",
                            McpResourceRegistry.MarkdownMimeType,
                            uri => ResolveToolDocumentationResource(uri, toolDocPrefix, registry, limits.MaxResponseBytes)),
                        LocalizedDslCatalogResource.Template(limits.MaxResponseBytes),
                    });
                var dispatcher = new McpMessageDispatcher(
                    log,
                    registry,
                    executor,
                    resources,
                    identity,
                    new McpPromptRegistry(limits, registry, progressiveDiscovery),
                    limits.MaxResponseBytes);
                return new McpServerRuntime(services, limits, dispatcher, registry, prepareExecution, executor, degradedShutdown);
            }
            catch
            {
                executor?.Dispose();
                degradedShutdown.Dispose();
                throw;
            }
        }
        catch
        {
            services.Dispose();
            throw;
        }
    }

    /// <summary>The workspace document for resources/read: a document that cannot be read now is a protocol error the client can retry, never a stale or empty document.</summary>
    private static async Task<string> ReadActiveWorkspaceAsync(GetActiveWorkspaceTool tool, CancellationToken cancellationToken)
    {
        try
        {
            return await tool.BuildAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ToolException error) when (error.Code == ToolErrorCodes.DataUnavailable)
        {
            throw new JsonRpcException(JsonRpcErrorCodes.InternalError, error.Message);
        }
    }

    private static McpResource? ResolveToolDocumentationResource(string uri, string prefix, McpToolRegistry registry, int maxResponseBytes)
    {
        if (!uri.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        string rawName = uri[prefix.Length..];
        if (string.IsNullOrEmpty(rawName)
            || rawName.IndexOfAny(new[] { '/', '\\' }) >= 0
            || rawName.Contains("..", StringComparison.Ordinal)
            || rawName.Any(char.IsWhiteSpace)
            || !registry.TryGetCallable(rawName, out RegisteredTool? registered))
        {
            return null;
        }

        string toolsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "docs", "MCP", "tools"));
        string docPath = Path.GetFullPath(Path.Combine(toolsDir, $"{registered.Tool.Name}.md"));
        StringComparison pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!docPath.StartsWith(toolsDir + Path.DirectorySeparatorChar, pathComparison) || !File.Exists(docPath))
        {
            return null;
        }

        return new McpResource(
            uri,
            registered.Tool.Name,
            $"Full Markdown reference for {registered.Tool.Name}.",
            McpResourceRegistry.MarkdownMimeType,
            async cancellationToken =>
            {
                string text = await File.ReadAllTextAsync(docPath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
                if (Encoding.UTF8.GetByteCount(text) > maxResponseBytes)
                {
                    throw new JsonRpcException(JsonRpcErrorCodes.InternalError, "Resource exceeds response byte limit.");
                }

                return text;
            });
    }

    private static IEnumerable<string?> KnownRoots(
        MarketDataSettings settings,
        string? sharedDataRoot,
        string? chartExportsDirectory = null,
        string? chartExportGatewayRoot = null)
    {
        yield return AppContext.BaseDirectory;
        yield return Environment.CurrentDirectory;
        yield return Path.GetTempPath();
        yield return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return PathDiscovery.ResolveDataPathWithoutCreating(null, "Data");
        yield return PathDiscovery.ResolveChartExportsDirectoryWithoutCreating();
        yield return chartExportsDirectory;
        yield return chartExportGatewayRoot;
        yield return Path.GetDirectoryName(settings.DailyDataPath);
        yield return settings.DailyDataPath;
        yield return settings.WeeklyDataPath;
        yield return settings.MonthlyDataPath;
        yield return settings.MetadataPath;
        yield return settings.TickerListPath;
        yield return sharedDataRoot;
    }

    private static string FormatPortfolioWriteSettingsError(IConfigurationSection section, Exception error)
    {
        if (error is ArgumentOutOfRangeException)
        {
            return error.Message;
        }

        string? rawAllow = section[nameof(PortfolioWriteSettings.AllowModifyAppTransactions)];
        if (rawAllow is not null && !bool.TryParse(rawAllow, out _))
        {
            return PortfolioJournalLimits.AllowModifyAppTransactionsErrorMessage;
        }

        string? rawMaxEntries = section[nameof(PortfolioWriteSettings.MaxJournalEntries)];
        if (!string.IsNullOrEmpty(rawMaxEntries)
            && !int.TryParse(rawMaxEntries, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            return PortfolioJournalLimits.MaxJournalEntriesErrorMessage;
        }

        string? rawMaxBytes = section[nameof(PortfolioWriteSettings.MaxJournalBytes)];
        if (!string.IsNullOrEmpty(rawMaxBytes)
            && !long.TryParse(rawMaxBytes, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            return PortfolioJournalLimits.MaxJournalBytesErrorMessage;
        }

        string? rawAction = section[nameof(PortfolioWriteSettings.JournalOverflowAction)];
        if (rawAction is not null
            && (!Enum.TryParse<PortfolioJournalOverflowAction>(rawAction, ignoreCase: true, out var parsedAction)
                || !Enum.IsDefined(parsedAction)))
        {
            return PortfolioJournalLimits.JournalOverflowActionErrorMessage;
        }

        return $"{PortfolioWriteSettings.SectionName} configuration is invalid.";
    }
}
