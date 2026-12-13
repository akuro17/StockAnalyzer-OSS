using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.McpServer.CommandLine;

/// <summary>
/// Headless non-MCP CLI runner for <c>--export-charts</c>. Shares configuration loading and read-only Core DI registration
/// with <see cref="McpServerComposition"/>, reads <c>--overlays-file</c> via <see cref="ChartExportOverlayFileLoader"/>,
/// writes PNGs and a <c>CliSingle</c> manifest via <see cref="FileChartExportWriteGateway"/>, and writes BOM-free UTF-8 LF
/// summary JSON to stdout.
/// </summary>
internal static class ChartExportCliRunner
{
    public static async Task<int> RunAsync(
        ChartExportCliOptions options,
        string baseDirectory,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        IConfiguration configuration;
        try
        {
            configuration = McpServerComposition.LoadConfiguration(baseDirectory);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException)
        {
            await stderr.WriteLineAsync($"Invalid configuration: {ex.Message}").ConfigureAwait(false);
            return McpCommandLine.ExitInvalidConfiguration;
        }

        return await RunWithConfigurationAsync(
            options,
            configuration,
            stdout,
            stderr,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<int> RunWithConfigurationAsync(
        ChartExportCliOptions options,
        IConfiguration configuration,
        TextWriter stdout,
        TextWriter stderr,
        IChartExportWriteGateway? writeGatewayOverride = null,
        IReadOnlyChartAppearanceSource? appearanceSourceOverride = null,
        IReadOnlyWorkspaceSource? workspaceSourceOverride = null,
        IReadOnlyDrawingDocumentSource? drawingSourceOverride = null,
        CancellationToken cancellationToken = default)
    {
        McpLimits limits;
        try
        {
            limits = configuration.GetSection(McpLimits.SectionName).Get<McpLimits>() ?? new McpLimits();
            McpLimitsContract.Validate(limits);
        }
        catch (McpLimitsException ex)
        {
            await stderr.WriteLineAsync($"Invalid configuration: {ex.Message}").ConfigureAwait(false);
            return McpCommandLine.ExitInvalidConfiguration;
        }

        var log = new LogSink(stderr);
        var collection = new ServiceCollection().AddStockAnalyzerReadOnlyCore(configuration);
        collection.TryAddSingleton<ILogger<StockAnalyzerSettings>>(new LogSinkLogger<StockAnalyzerSettings>(log));
        collection.TryAddSingleton<ILogger<TimeFrameManager>>(new LogSinkLogger<TimeFrameManager>(log));

        if (workspaceSourceOverride is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<IReadOnlyWorkspaceSource>(workspaceSourceOverride));
        }

        collection.Replace(ServiceDescriptor.Singleton<IReadOnlyDrawingDocumentSource>(_ =>
            drawingSourceOverride ?? FileReadOnlyDrawingDocumentSource.ForApplicationData(limits.MaxDrawingFileBytes)));

        if (appearanceSourceOverride is not null)
        {
            collection.Replace(ServiceDescriptor.Singleton<IReadOnlyChartAppearanceSource>(appearanceSourceOverride));
        }

        ServiceProvider services = collection.BuildServiceProvider();
        try
        {
            MarketDataSettings marketData = services.GetRequiredService<IOptions<MarketDataSettings>>().Value;
            IChartExportWriteGateway writeGateway = writeGatewayOverride ?? new FileChartExportWriteGateway();
            var sanitizer = new ErrorMessageSanitizer(BuildKnownRoots(marketData, writeGateway.ExportRootDirectory));

            List<JsonElement> overlayItems;
            List<JsonElement> oscillatorItems;
            JsonDocument? overlaysDoc = null;
            JsonDocument? oscillatorsDoc = null;

            try
            {
                string? overlaysJsonText = options.OverlaysJson;
                if (options.OverlaysFile is not null)
                {
                    try
                    {
                        overlaysJsonText = await ChartExportOverlayFileLoader
                            .LoadNormalizedJsonAsync(options.OverlaysFile, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException)
                    {
                        await stderr.WriteLineAsync($"Failed to load --overlays-file: {sanitizer.Sanitize(ex.Message)}").ConfigureAwait(false);
                        return McpCommandLine.ExitInvalidUsage;
                    }
                }

                if (!TryParseIndicatorArray(overlaysJsonText, "--overlays-json/--overlays-file", limits.MaxImageOverlays, out overlaysDoc, out overlayItems, out string? ovErr))
                {
                    await stderr.WriteLineAsync(ovErr!).ConfigureAwait(false);
                    return McpCommandLine.ExitInvalidUsage;
                }

                if (!TryParseIndicatorArray(options.OscillatorsJson, "--oscillators-json", AiChartImageStyle.MaxOscillatorPanels, out oscillatorsDoc, out oscillatorItems, out string? oscErr))
                {
                    await stderr.WriteLineAsync(oscErr!).ConfigureAwait(false);
                    return McpCommandLine.ExitInvalidUsage;
                }

                ChartExportBatchRequest batchRequest;
                try
                {
                    batchRequest = BuildBatchRequest(options, limits, overlayItems, oscillatorItems);
                }
                catch (ToolException ex)
                {
                    await stderr.WriteLineAsync($"Invalid arguments: {sanitizer.Sanitize(ex.Message)}").ConfigureAwait(false);
                    return McpCommandLine.ExitInvalidUsage;
                }

                IReadOnlyStockAnalyzerGateway gateway = services.GetRequiredService<IReadOnlyStockAnalyzerGateway>();
                var factory = services.GetRequiredService<IIndicatorFactory>();
                var catalogProvider = new ScreenerCatalogProvider();
                var catalog = new IndicatorCatalog(factory, catalogProvider);
                var indicatorBinder = new IndicatorSettingsBinder(catalogProvider, factory);
                var symbols = new SymbolResolver(gateway);
                var resolvedWorkspaceSource = services.GetRequiredService<IReadOnlyWorkspaceSource>();
                var groupResolver = services.GetService<ITickerGroupResolver>() ?? new TickerGroupResolver(gateway, resolvedWorkspaceSource);

                var engine = new ChartExportBatchEngine(
                    gateway,
                    symbols,
                    groupResolver,
                    catalog,
                    indicatorBinder,
                    new IndicatorChainPlan(factory),
                    limits,
                    writeGateway,
                    sanitizer,
                    services.GetRequiredService<IReadOnlyDrawingDocumentSource>(),
                    services.GetRequiredService<IReadOnlyChartAppearanceSource>());

                ChartExportBatchResult result;
                try
                {
                    result = await engine.ExecuteAsync(batchRequest, cancellationToken).ConfigureAwait(false);
                }
                catch (ToolException ex) when (ex.Code is ToolErrorCodes.InvalidArgument or ToolErrorCodes.UnsupportedTimeFrame)
                {
                    await stderr.WriteLineAsync($"Invalid arguments: {sanitizer.Sanitize(ex.Message)}").ConfigureAwait(false);
                    return McpCommandLine.ExitInvalidUsage;
                }
                catch (ToolException ex)
                {
                    await stderr.WriteLineAsync($"Export failed ({ex.Code}): {sanitizer.Sanitize(ex.Message)}").ConfigureAwait(false);
                    return McpCommandLine.ExitInitializationFailed;
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    await stderr.WriteLineAsync($"Export failed: {sanitizer.Sanitize(ex.Message)}").ConfigureAwait(false);
                    return McpCommandLine.ExitInitializationFailed;
                }

                string summaryJson = ExportChartImagesTool.SerializeBatchResult(result);
                await stdout.WriteAsync(summaryJson).ConfigureAwait(false);
                await stdout.WriteAsync("\n").ConfigureAwait(false);
                await stdout.FlushAsync().ConfigureAwait(false);

                return result.Failed == 0 && !result.Aborted
                    ? McpCommandLine.ExitOk
                    : McpCommandLine.ExitInitializationFailed;
            }
            finally
            {
                overlaysDoc?.Dispose();
                oscillatorsDoc?.Dispose();
            }
        }
        finally
        {
            services.Dispose();
        }
    }

    private static ChartExportBatchRequest BuildBatchRequest(
        ChartExportCliOptions options,
        McpLimits limits,
        IReadOnlyList<JsonElement> overlayItems,
        IReadOnlyList<JsonElement> oscillatorItems)
    {
        var timeFrames = new List<TimeFrame>(options.TimeFrames.Count);
        var seenTf = new HashSet<TimeFrame>();
        for (int i = 0; i < options.TimeFrames.Count; i++)
        {
            if (!ExportChartImagesTool.TryParseSupportedTimeFrame(options.TimeFrames[i], out TimeFrame tf))
            {
                throw new ToolException(
                    ToolErrorCodes.UnsupportedTimeFrame,
                    $"Unsupported time frame '{options.TimeFrames[i]}'. Supported: {ToolArgs.SupportedTimeFrameNames}.",
                    "timeFrames");
            }

            if (seenTf.Add(tf))
            {
                timeFrames.Add(tf);
            }
        }

        DateOnly? endDate = null;
        if (options.EndDate is not null)
        {
            if (!DateOnly.TryParseExact(options.EndDate, ToolJson.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"--end-date must be formatted as {ToolJson.DateFormat}.",
                    "endDate");
            }

            endDate = parsed;
        }

        bool isUserSettings = ChartImageToolSupport.ParseStyle(options.Style, defaultUserSettings: true);
        if (options.Background is not null
            && !string.Equals(options.Background, ChartImageToolSupport.BackgroundWhite, StringComparison.Ordinal)
            && !string.Equals(options.Background, ChartImageToolSupport.BackgroundLightGray, StringComparison.Ordinal))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Unsupported --background value. Use White or LightGray.", "background");
        }

        (ChartAppearanceThemeRequest themeRequest, bool effectiveIncludeHeader) = ChartImageToolSupport.ResolveStyleOptions(
            isUserSettings,
            options.Background,
            options.ThemeMode,
            options.IncludeHeader);

        int maxBars = McpLimitsContract.EffectiveMaxChartImageBars(limits);
        int barCount = options.BarCount ?? McpLimitsContract.EffectiveDefaultChartImageBars(limits);
        if (barCount < 1 || barCount > maxBars)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"--bar-count must be between 1 and {maxBars}.", "barCount");
        }

        int lookback = options.LookbackBars ?? limits.MaxCandlesPerRequest;
        if (lookback < 1 || lookback > limits.MaxCandlesPerRequest)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"--lookback-bars must be between 1 and {limits.MaxCandlesPerRequest}.", "lookbackBars");
        }

        if (options.LookbackBars is not null && lookback < barCount)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"--lookback-bars ({lookback}) must be at least --bar-count ({barCount}).", "lookbackBars");
        }

        (int width, int height) = ChartImageSizeResolver.Resolve(
            options.Width,
            options.Height,
            options.AspectRatioPer100,
            limits.DefaultChartImageWidth,
            AiChartImageStyle.MinImageWidthPx,
            limits.MaxChartImageWidth,
            limits.DefaultChartImageHeight,
            AiChartImageStyle.MinImageHeightPx,
            limits.MaxChartImageHeight);

        return new ChartExportBatchRequest(
            ExplicitSymbols: options.Symbols,
            GroupId: options.GroupId,
            Offset: options.Offset,
            Limit: options.Limit ?? int.MaxValue,
            TimeFrames: timeFrames,
            EndDate: endDate,
            BarCount: barCount,
            LookbackBars: lookback,
            Width: width,
            Height: height,
            IsUserSettings: isUserSettings,
            LightGrayBackground: string.Equals(options.Background, "LightGray", StringComparison.Ordinal),
            ThemeRequest: themeRequest,
            IncludeHeader: effectiveIncludeHeader,
            IncludeVolume: options.IncludeVolume,
            IncludeHistogram: options.IncludeHistogram,
            IncludeSavedDrawings: options.IncludeSavedDrawings,
            OverlayItems: overlayItems,
            OscillatorItems: oscillatorItems,
            ExportSubdir: options.ExportSubdir,
            Overwrite: options.Overwrite,
            ManifestMode: ChartExportManifestMode.CliSingle,
            AllowUnregistered: options.AllowUnregistered,
            EnforceMcpBatchLimits: false,
            MaxParallelismOverride: options.MaxParallelism);
    }

    private static bool TryParseIndicatorArray(
        string? rawJson,
        string optionName,
        int maxCount,
        out JsonDocument? document,
        out List<JsonElement> items,
        out string? error)
    {
        document = null;
        items = new List<JsonElement>();
        error = null;
        if (rawJson is null)
        {
            return true;
        }

        try
        {
            document = JsonDocument.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON in {optionName}: {ex.Message}";
            return false;
        }

        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            document.Dispose();
            document = null;
            error = $"{optionName} must be a JSON array.";
            return false;
        }

        int length = document.RootElement.GetArrayLength();
        if (length > maxCount)
        {
            document.Dispose();
            document = null;
            error = $"{optionName} cannot contain more than {maxCount} items.";
            return false;
        }

        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                document.Dispose();
                document = null;
                error = $"Each element in {optionName} must be a JSON object.";
                return false;
            }

            items.Add(item);
        }

        return true;
    }

    private static IEnumerable<string?> BuildKnownRoots(MarketDataSettings settings, string exportRootDirectory)
    {
        yield return AppContext.BaseDirectory;
        yield return Environment.CurrentDirectory;
        yield return Path.GetTempPath();
        yield return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return PathDiscovery.ResolveDataPathWithoutCreating(null, "Data");
        yield return exportRootDirectory;
        yield return settings.DailyDataPath;
        yield return settings.WeeklyDataPath;
        yield return settings.MonthlyDataPath;
        yield return settings.MetadataPath;
        yield return settings.TickerListPath;
    }
}
