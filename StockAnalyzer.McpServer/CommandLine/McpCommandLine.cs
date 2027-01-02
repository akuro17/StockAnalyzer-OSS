using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search.Indexing;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.McpServer.CommandLine;

/// <summary>Parsed options for the non-MCP <c>--export-charts</c> headless CLI batch mode.</summary>
internal sealed record ChartExportCliOptions(
    IReadOnlyList<string>? Symbols,
    string? GroupId,
    int Offset,
    int? Limit,
    IReadOnlyList<string> TimeFrames,
    string? Style,
    string? Background,
    string? ThemeMode,
    bool? IncludeHeader,
    bool IncludeVolume,
    bool IncludeHistogram,
    bool IncludeSavedDrawings,
    int? BarCount,
    int? LookbackBars,
    int? Width,
    int? Height,
    string? EndDate,
    string? OverlaysJson,
    string? OverlaysFile,
    string? OscillatorsJson,
    string? ExportSubdir,
    bool Overwrite,
    bool AllowUnregistered,
    int? MaxParallelism,
    decimal? AspectRatioPer100 = null,
    string? StartDate = null,
    bool CompleteBarsOnly = false,
    string? Preset = null,
    string? SeriesType = null,
    string? Normalize = null,
    int? MinBarsToRender = null,
    string? BaselineMode = null,
    decimal? BaselineValue = null,
    string? BaselineAboveColor = null,
    string? BaselineBelowColor = null,
    string? BaselineLineColor = null,
    string? BaselineLineStyle = null,
    int? BaselineFillAlpha = null,
    bool? BaselineShowLine = null,
    bool? MinimalIncludePriceAxis = null,
    bool? MinimalIncludeTimeAxis = null,
    bool? MinimalIncludeLegend = null,
    bool? MinimalIncludeGrid = null,
    int? MinimalPaddingPx = null,
    string? YAxisScaleMode = null,
    decimal? CompactVerticalPaddingPercent = null,
    bool SkipUnchanged = false,
    bool ExportIndicatorsSeparately = false,
    string? FileNameSuffix = null,
    bool? ExplicitIncludeVolume = null,
    string? ChartType = null,
    string? ChartParametersJson = null,
    IReadOnlyList<ChartImageToolSupport.ComparisonSeriesRawItem>? ComparisonSeries = null);

/// <summary>What the process was asked to do.</summary>
internal abstract record McpCommand
{
    private McpCommand()
    {
    }

    /// <summary>The stdio session (no arguments, or only option tokens such as <see cref="McpCommandLine.EnableExecutionToken"/> and <see cref="McpCommandLine.EnableDiscussionToken"/>).</summary>
    public sealed record Run : McpCommand;

    /// <summary>Print the help and exit; <paramref name="ToolName"/> is null for the overview.</summary>
    public sealed record Help(string? ToolName) : McpCommand;

    public sealed record Version : McpCommand;

    /// <summary>Create the portfolio protocol marker of the data folder and exit (human-run; never offered as a tool).</summary>
    public sealed record InitPortfolio : McpCommand;

    /// <summary>Run headless non-MCP batch chart export and print summary JSON to stdout.</summary>
    public sealed record ExportCharts(ChartExportCliOptions Options) : McpCommand;

    /// <summary>Run headless non-MCP knowledge store import and print summary JSON to stdout.</summary>
    public sealed record ImportSearchKnowledge(ImportSearchKnowledgeCliOptions Options) : McpCommand;

    /// <summary>Run headless non-MCP search index rebuild and print summary to stdout.</summary>
    public sealed record RebuildSearchIndex(RebuildSearchIndexCliOptions Options) : McpCommand;

    /// <summary>Run human-only verify-only backup package check and print redacted result without starting MCP server.</summary>
    public sealed record VerifyBackupPackage(VerifyBackupPackageCliOptions Options) : McpCommand;

    /// <summary>Validate MCP server launch options without touching disk or starting a server session.</summary>
    public sealed record ValidateLaunchArgs(McpCommandLineResult Resolved) : McpCommand;

    /// <summary>The arguments are wrong; <paramref name="Message"/> is the one line for standard error.</summary>
    public sealed record Invalid(string Message) : McpCommand;
}

internal sealed record ImportSearchKnowledgeCliOptions(
    string Kind,
    string? InputPath,
    string Layer,
    bool SeedCompanyMaster,
    int MinRows,
    bool DryRun,
    bool AllowEmptyReplacement = false,
    string? InputFormat = null);

internal sealed record RebuildSearchIndexCliOptions(
    bool Force,
    bool Json);

internal sealed record VerifyBackupPackageCliOptions(
    string PackageDirectory,
    string? ManifestPath,
    string? DestinationDirectory,
    bool Json);

internal sealed record McpCommandLineResult(
    McpCommand Command,
    bool EnableExecution,
    bool EnableDiscussion = false,
    IReadOnlyList<string>? Toolsets = null,
    McpResponseFormat ResponseFormat = McpResponseFormat.Dual,
    bool CompactDefaults = false,
    bool ProgressiveDiscovery = false,
    bool EnableNotesWrite = false,
    bool EnablePortfolioWrite = false,
    bool EnableChartExport = false,
    bool EnableDrawingsWrite = false,
    string? DataDir = null)
{
    public bool EnableWatchlistWrite { get; init; }
    public bool EnableLiveChartControl { get; init; }
    public bool AllowUnisolatedExecution { get; init; }
}

/// <summary>
/// Reads the command-line arguments. A pure function: it touches no stream and starts nothing, so it can run before the
/// process redirects standard output for the protocol.
/// </summary>
internal static class McpCommandLine
{
    public const string HelpToken = "--help";
    public const string VersionToken = "--version";
    public const string InitPortfolioToken = "--init-portfolio";
    public const string ExportChartsToken = "--export-charts";
    public const string ImportSearchKnowledgeToken = "--import-search-knowledge";
    public const string RebuildSearchIndexToken = "--rebuild-search-index";
    public const string VerifyBackupPackageToken = "--verify-backup-package";
    public const string ValidateLaunchArgsToken = "--validate-launch-args";
    public const string EnableExecutionToken = "--enable-execution";
    public const string AllowUnisolatedExecutionToken = "--allow-unisolated-execution";
    public const string EnableDiscussionToken = McpToolsetProfiles.EnableDiscussionToken;
    public const string EnableNotesWriteToken = "--enable-notes-write";
    public const string EnablePortfolioWriteToken = "--enable-portfolio-write";
    public const string EnableChartExportToken = McpToolsetProfiles.EnableChartExportToken;
    public const string EnableWatchlistWriteToken = "--enable-watchlist-write";
    public const string EnableDrawingsWriteToken = "--enable-drawings-write";
    public const string EnableLiveChartControlToken = McpToolsetProfiles.EnableLiveChartControlToken;
    public const string DataDirToken = "--data-dir";
    public const string ToolsetToken = McpToolsetProfiles.ToolsetToken;
    public const string ResponseFormatToken = McpToolsetProfiles.ResponseFormatToken;
    public const string DualFormat = McpToolsetProfiles.DualResponseFormat;
    public const string TextOnlyFormat = McpToolsetProfiles.TextOnlyResponseFormat;
    public const string CompactDefaultsToken = McpToolsetProfiles.CompactDefaultsToken;
    public const string ProgressiveDiscoveryToken = McpToolsetProfiles.ProgressiveDiscoveryToken;
    public const string NoProgressiveDiscoveryToken = McpToolsetProfiles.NoProgressiveDiscoveryToken;

    /// <summary>Exit code of a normal end.</summary>
    public const int ExitOk = 0;

    /// <summary>Exit code of a portfolio initialization or batch export that did not complete cleanly.</summary>
    public const int ExitInitializationFailed = 1;

    /// <summary>Exit code of a configured limit outside its hard band.</summary>
    public const int ExitInvalidConfiguration = 2;

    /// <summary>Exit code of wrong command-line arguments (EX_USAGE).</summary>
    public const int ExitInvalidUsage = 64;

    /// <summary>Exit code when uncooperative timed-out tasks trigger degraded draining and the host should restart the server (EX_TEMPFAIL).</summary>
    public const int ExitDegradedRestart = 75;

    /// <summary>The tokens that ask for the help; the first is the canonical one.</summary>
    public static IReadOnlyList<string> HelpTokens { get; } = new[] { HelpToken, "-h", "-?", "/?" };

    private const int MaxEchoedTokenChars = 100;
    private const string EchoEllipsis = "...";

    /// <summary>Tokens are case-sensitive and processed left to right; a token after a help token that starts with neither '-' nor '/' is a tool name.</summary>
    public static McpCommandLineResult Parse(string[] args)
    {
        bool help = false;
        bool version = false;
        bool initPortfolio = false;
        bool enableExecution = false;
        bool allowUnisolatedExecution = false;
        bool enableDiscussion = false;
        bool enableNotesWrite = false;
        bool enablePortfolioWrite = false;
        bool enableChartExport = false;
        bool enableWatchlistWrite = false;
        bool enableDrawingsWrite = false;
        bool enableLiveChartControl = false;
        bool compactDefaults = false;
        bool? progressiveDiscovery = null;
        string? toolName = null;
        string? dataDir = null;
        IReadOnlyList<string>? toolsets = null;
        McpResponseFormat? responseFormat = null;
        int processed = 0;

        for (int index = 0; index < args.Length; index++)
        {
            string token = args[index];
            if (version || initPortfolio)
            {
                return Invalid(token);
            }

            if (string.Equals(token, ExportChartsToken, StringComparison.Ordinal))
            {
                if (processed > 0)
                {
                    return Invalid(token);
                }

                return ParseExportCharts(args);
            }

            if (string.Equals(token, ImportSearchKnowledgeToken, StringComparison.Ordinal))
            {
                if (processed > 0)
                {
                    return Invalid(token);
                }

                return ParseImportSearchKnowledge(args);
            }

            if (string.Equals(token, RebuildSearchIndexToken, StringComparison.Ordinal))
            {
                if (processed > 0)
                {
                    return Invalid(token);
                }

                return ParseRebuildSearchIndex(args);
            }

            if (string.Equals(token, VerifyBackupPackageToken, StringComparison.Ordinal))
            {
                if (processed > 0)
                {
                    return Invalid(token);
                }

                return ParseVerifyBackupPackage(args);
            }

            if (string.Equals(token, ValidateLaunchArgsToken, StringComparison.Ordinal))
            {
                if (processed > 0)
                {
                    return Invalid(token);
                }

                return ParseValidateLaunchArgs(args);
            }

            if (HelpTokens.Contains(token, StringComparer.Ordinal))
            {
                if (help)
                {
                    return Invalid(token);
                }

                help = true;
                if (index + 1 < args.Length && !StartsLikeOption(args[index + 1]))
                {
                    toolName = args[++index];
                    processed++;
                }
            }
            else if (string.Equals(token, VersionToken, StringComparison.Ordinal))
            {
                if (processed > 0)
                {
                    return Invalid(token);
                }

                version = true;
            }
            else if (string.Equals(token, InitPortfolioToken, StringComparison.Ordinal))
            {
                if (processed > 0)
                {
                    return Invalid(token);
                }

                initPortfolio = true;
            }
            else if (string.Equals(token, EnableExecutionToken, StringComparison.Ordinal))
            {
                enableExecution = true;
            }
            else if (string.Equals(token, AllowUnisolatedExecutionToken, StringComparison.Ordinal))
            {
                allowUnisolatedExecution = true;
            }
            else if (string.Equals(token, EnableDiscussionToken, StringComparison.Ordinal))
            {
                enableDiscussion = true;
            }
            else if (string.Equals(token, EnableNotesWriteToken, StringComparison.Ordinal))
            {
                enableNotesWrite = true;
            }
            else if (string.Equals(token, EnablePortfolioWriteToken, StringComparison.Ordinal))
            {
                enablePortfolioWrite = true;
            }
            else if (string.Equals(token, EnableChartExportToken, StringComparison.Ordinal))
            {
                enableChartExport = true;
            }
            else if (string.Equals(token, EnableWatchlistWriteToken, StringComparison.Ordinal))
            {
                enableWatchlistWrite = true;
            }
            else if (string.Equals(token, EnableDrawingsWriteToken, StringComparison.Ordinal))
            {
                enableDrawingsWrite = true;
            }
            else if (string.Equals(token, EnableLiveChartControlToken, StringComparison.Ordinal))
            {
                enableLiveChartControl = true;
            }
            else if (string.Equals(token, DataDirToken, StringComparison.Ordinal))
            {
                if (dataDir is not null)
                {
                    return InvalidMessage(DuplicateArgumentMessage(token));
                }

                if (!TryReadValue(args, ref index, token, out string? rawDataDir, out string? dataDirErr))
                {
                    return InvalidMessage(dataDirErr!);
                }

                if (StartsLikeOption(rawDataDir!))
                {
                    return InvalidMessage(InvalidDataDirMessage(rawDataDir!));
                }

                dataDir = rawDataDir!;
                processed++;
            }
            else if (string.Equals(token, CompactDefaultsToken, StringComparison.Ordinal))
            {
                if (compactDefaults)
                {
                    return InvalidMessage(DuplicateArgumentMessage(token));
                }

                compactDefaults = true;
            }
            else if (string.Equals(token, ProgressiveDiscoveryToken, StringComparison.Ordinal))
            {
                if (progressiveDiscovery == true)
                {
                    return InvalidMessage(DuplicateArgumentMessage(token));
                }

                if (progressiveDiscovery == false)
                {
                    return InvalidMessage(ConflictingProgressiveFlagsMessage());
                }

                progressiveDiscovery = true;
            }
            else if (string.Equals(token, NoProgressiveDiscoveryToken, StringComparison.Ordinal))
            {
                if (progressiveDiscovery == false)
                {
                    return InvalidMessage(DuplicateArgumentMessage(token));
                }

                if (progressiveDiscovery == true)
                {
                    return InvalidMessage(ConflictingProgressiveFlagsMessage());
                }

                progressiveDiscovery = false;
            }
            else if (string.Equals(token, ToolsetToken, StringComparison.Ordinal))
            {
                if (toolsets is not null)
                {
                    return InvalidMessage(DuplicateArgumentMessage(token));
                }

                if (index + 1 >= args.Length)
                {
                    return InvalidMessage(InvalidToolsetMessage(string.Empty));
                }

                string rawToolsets = args[++index];
                processed++;
                if (!McpToolsetCatalog.TryParse(rawToolsets, out IReadOnlyList<string> parsedToolsets))
                {
                    return InvalidMessage(InvalidToolsetMessage(rawToolsets));
                }

                toolsets = parsedToolsets;
            }
            else if (string.Equals(token, ResponseFormatToken, StringComparison.Ordinal))
            {
                if (responseFormat is not null)
                {
                    return InvalidMessage(DuplicateArgumentMessage(token));
                }

                if (index + 1 >= args.Length)
                {
                    return InvalidMessage(InvalidResponseFormatMessage(string.Empty));
                }

                string rawFormat = args[++index];
                processed++;
                if (string.Equals(rawFormat, DualFormat, StringComparison.Ordinal))
                {
                    responseFormat = McpResponseFormat.Dual;
                }
                else if (string.Equals(rawFormat, TextOnlyFormat, StringComparison.Ordinal))
                {
                    responseFormat = McpResponseFormat.TextOnly;
                }
                else
                {
                    return InvalidMessage(InvalidResponseFormatMessage(rawFormat));
                }
            }
            else
            {
                return Invalid(token);
            }

            processed++;
        }

        bool effectiveProgressiveDiscovery = progressiveDiscovery ?? true;
        IReadOnlyList<string>? effectiveToolsets = toolsets ?? (effectiveProgressiveDiscovery ? null : McpToolsetProfiles.RecommendedPresetProfiles);
        McpCommand command = version ? new McpCommand.Version() : initPortfolio ? new McpCommand.InitPortfolio() : help ? new McpCommand.Help(toolName) : new McpCommand.Run();
        return new McpCommandLineResult(
            command,
            enableExecution,
            enableDiscussion,
            effectiveToolsets,
            responseFormat ?? McpResponseFormat.Dual,
            compactDefaults,
            effectiveProgressiveDiscovery,
            enableNotesWrite,
            enablePortfolioWrite,
            enableChartExport,
            enableDrawingsWrite,
            dataDir) { EnableWatchlistWrite = enableWatchlistWrite, EnableLiveChartControl = enableLiveChartControl, AllowUnisolatedExecution = allowUnisolatedExecution };
    }

    private static McpCommandLineResult ParseExportCharts(string[] args)
    {
        List<string>? symbols = null;
        string? groupId = null;
        string? comparisonSeriesRaw = null;
        string? comparisonSeriesJson = null;
        IReadOnlyList<ChartImageToolSupport.ComparisonSeriesRawItem>? comparisonSeries = null;
        int? offset = null;
        int? limit = null;
        List<string>? timeFrames = null;
        string? style = null;
        string? background = null;
        string? themeMode = null;
        bool? includeHeader = null;
        bool? includeVolume = null;
        bool includeHistogram = false;
        bool includeSavedDrawings = false;
        int? barCount = null;
        int? lookbackBars = null;
        int? width = null;
        int? height = null;
        decimal? aspectRatioPer100 = null;
        string? startDate = null;
        string? endDate = null;
        bool completeBarsOnly = false;
        string? preset = null;
        string? seriesType = null;
        string? chartType = null;
        string? chartParametersJson = null;
        string? normalize = null;
        int? minBarsToRender = null;
        string? baselineMode = null;
        decimal? baselineValue = null;
        string? baselineAboveColor = null;
        string? baselineBelowColor = null;
        string? baselineLineColor = null;
        string? baselineLineStyle = null;
        int? baselineFillAlpha = null;
        bool? baselineShowLine = null;
        bool? minimalIncludePriceAxis = null;
        bool? minimalIncludeTimeAxis = null;
        bool? minimalIncludeLegend = null;
        bool? minimalIncludeGrid = null;
        int? minimalPaddingPx = null;
        string? yAxisScaleMode = null;
        decimal? compactVerticalPaddingPercent = null;
        string? overlaysJson = null;
        string? overlaysFile = null;
        string? oscillatorsJson = null;
        string? exportSubdir = null;
        bool overwrite = false;
        bool skipUnchanged = false;
        bool exportIndicatorsSeparately = false;
        string? fileNameSuffix = null;
        bool allowUnregistered = false;
        int? maxParallelism = null;

        for (int index = 1; index < args.Length; index++)
        {
            string token = args[index];
            switch (token)
            {
                case "--symbols":
                    if (symbols is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out string? rawSymbols, out string? symErr))
                    {
                        return InvalidMessage(symErr!);
                    }

                    symbols = SplitCommaList(rawSymbols!);
                    if (symbols.Count == 0)
                    {
                        return InvalidMessage($"Invalid {token} value. Provide one or more comma-separated symbols. Run with {HelpToken}.");
                    }

                    break;

                case "--group-id":
                    if (groupId is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out groupId, out string? grpErr))
                    {
                        return InvalidMessage(grpErr!);
                    }

                    break;

                case "--comparison-series":
                    if (comparisonSeriesRaw is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out comparisonSeriesRaw, out string? csErr))
                    {
                        return InvalidMessage(csErr!);
                    }

                    if (!TryParseComparisonSeriesShort(comparisonSeriesRaw!, out comparisonSeries, out string? csParseErr))
                    {
                        return InvalidMessage(csParseErr!);
                    }

                    break;

                case "--comparison-series-json":
                    if (comparisonSeriesJson is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out comparisonSeriesJson, out string? csjErr))
                    {
                        return InvalidMessage(csjErr!);
                    }

                    if (!TryParseComparisonSeriesJson(comparisonSeriesJson!, out comparisonSeries, out string? csjParseErr))
                    {
                        return InvalidMessage(csjParseErr!);
                    }

                    break;

                case "--offset":
                    if (offset is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadInt(args, ref index, token, minValue: 0, out int parsedOffset, out string? offErr))
                    {
                        return InvalidMessage(offErr!);
                    }

                    offset = parsedOffset;
                    break;

                case "--limit":
                    if (limit is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadInt(args, ref index, token, minValue: 1, out int parsedLimit, out string? limErr))
                    {
                        return InvalidMessage(limErr!);
                    }

                    limit = parsedLimit;
                    break;

                case "--timeframes":
                    if (timeFrames is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out string? rawTfs, out string? tfErr))
                    {
                        return InvalidMessage(tfErr!);
                    }

                    timeFrames = SplitCommaList(rawTfs!);
                    if (timeFrames.Count == 0)
                    {
                        return InvalidMessage($"Invalid {token} value. Provide one or more comma-separated timeframes (D1, W1, MN1). Run with {HelpToken}.");
                    }

                    break;

                case "--style":
                    if (style is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out style, out string? styleErr))
                    {
                        return InvalidMessage(styleErr!);
                    }

                    break;

                case "--background":
                    if (background is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out background, out string? bgErr))
                    {
                        return InvalidMessage(bgErr!);
                    }

                    break;

                case "--theme-mode":
                    if (themeMode is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out themeMode, out string? tmErr))
                    {
                        return InvalidMessage(tmErr!);
                    }

                    break;

                case "--include-header":
                    if (includeHeader is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    includeHeader = true;
                    break;

                case "--no-header":
                    if (includeHeader is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    includeHeader = false;
                    break;

                case "--include-volume":
                    if (includeVolume is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    includeVolume = true;
                    break;

                case "--no-volume":
                    if (includeVolume is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    includeVolume = false;
                    break;

                case "--include-histogram":
                    includeHistogram = true;
                    break;

                case "--include-saved-drawings":
                    includeSavedDrawings = true;
                    break;

                case "--bar-count":
                    if (barCount is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadInt(args, ref index, token, minValue: 1, out int parsedBarCount, out string? bcErr))
                    {
                        return InvalidMessage(bcErr!);
                    }

                    barCount = parsedBarCount;
                    break;

                case "--lookback-bars":
                    if (lookbackBars is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadInt(args, ref index, token, minValue: 1, out int parsedLookback, out string? lbErr))
                    {
                        return InvalidMessage(lbErr!);
                    }

                    lookbackBars = parsedLookback;
                    break;

                case "--width":
                    if (width is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadInt(args, ref index, token, minValue: 1, out int parsedWidth, out string? wErr))
                    {
                        return InvalidMessage(wErr!);
                    }

                    width = parsedWidth;
                    break;

                case "--height":
                    if (height is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadInt(args, ref index, token, minValue: 1, out int parsedHeight, out string? hErr))
                    {
                        return InvalidMessage(hErr!);
                    }

                    height = parsedHeight;
                    break;

                case "--aspect-ratio":
                    if (aspectRatioPer100 is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadDecimal(args, ref index, token, ChartImageExportLimits.MinAspectRatioPercent, ChartImageExportLimits.MaxAspectRatioPercent, out decimal parsedRatio, out string? arErr))
                    {
                        return InvalidMessage(arErr!);
                    }

                    aspectRatioPer100 = parsedRatio;
                    break;

                case "--start-date":
                    if (startDate is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out startDate, out string? sdErr))
                    {
                        return InvalidMessage(sdErr!);
                    }

                    break;

                case "--end-date":
                    if (endDate is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out endDate, out string? edErr))
                    {
                        return InvalidMessage(edErr!);
                    }

                    break;

                case "--complete-bars-only":
                    completeBarsOnly = true;
                    break;

                case "--preset":
                    if (preset is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out preset, out string? prErr))
                    {
                        return InvalidMessage(prErr!);
                    }

                    break;

                case "--chart-type":
                    if (chartType is not null) return InvalidMessage(DuplicateArgumentMessage(token));
                    if (!TryReadValue(args, ref index, token, out chartType, out string? chartTypeError)) return InvalidMessage(chartTypeError!);
                    if (chartType!.StartsWith("--", StringComparison.Ordinal)) return InvalidMessage("--chart-type requires a value.");
                    break;

                case "--parameters":
                    if (chartParametersJson is not null) return InvalidMessage(DuplicateArgumentMessage(token));
                    if (!TryReadValue(args, ref index, token, out chartParametersJson, out string? chartParametersError)) return InvalidMessage(chartParametersError!);
                    if (chartParametersJson!.StartsWith("--", StringComparison.Ordinal)) return InvalidMessage("--parameters requires a JSON object.");
                    break;

                case "--series-type":
                    if (seriesType is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out seriesType, out string? stErr))
                    {
                        return InvalidMessage(stErr!);
                    }

                    break;

                case "--normalize":
                    if (normalize is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out normalize, out string? normErr))
                    {
                        return InvalidMessage(normErr!);
                    }

                    break;

                case "--min-bars-to-render":
                    if (minBarsToRender is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadInt(args, ref index, token, minValue: 2, out int parsedMinBars, out string? mbErr))
                    {
                        return InvalidMessage(mbErr!);
                    }

                    minBarsToRender = parsedMinBars;
                    break;

                case "--baseline-mode":
                    if (baselineMode is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out baselineMode, out string? bmErr))
                    {
                        return InvalidMessage(bmErr!);
                    }

                    break;

                case "--baseline-value":
                    if (baselineValue is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadDecimal(args, ref index, token, -BaselineCrossingMath.MaxAbsBaselineValue, BaselineCrossingMath.MaxAbsBaselineValue, out decimal parsedBaseVal, out string? bvErr))
                    {
                        return InvalidMessage(bvErr!);
                    }

                    baselineValue = parsedBaseVal;
                    break;

                case "--baseline-above-color":
                    if (baselineAboveColor is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out baselineAboveColor, out string? baErr))
                    {
                        return InvalidMessage(baErr!);
                    }

                    break;

                case "--baseline-below-color":
                    if (baselineBelowColor is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out baselineBelowColor, out string? bbErr))
                    {
                        return InvalidMessage(bbErr!);
                    }

                    break;

                case "--baseline-line-color":
                    if (baselineLineColor is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out baselineLineColor, out string? blcErr))
                    {
                        return InvalidMessage(blcErr!);
                    }

                    break;

                case "--baseline-line-style":
                    if (baselineLineStyle is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out baselineLineStyle, out string? blsErr))
                    {
                        return InvalidMessage(blsErr!);
                    }

                    break;

                case "--baseline-fill-alpha":
                    if (baselineFillAlpha is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadInt(args, ref index, token, minValue: 0, out int parsedAlpha, out string? bfaErr))
                    {
                        return InvalidMessage(bfaErr!);
                    }

                    if (parsedAlpha > 255)
                    {
                        return InvalidMessage($"Invalid {token} value '{parsedAlpha}'. Expected integer in [0, 255]. Run with {HelpToken}.");
                    }

                    baselineFillAlpha = parsedAlpha;
                    break;

                case "--no-baseline-line":
                    baselineShowLine = false;
                    break;

                case "--no-price-axis":
                    minimalIncludePriceAxis = false;
                    break;

                case "--no-time-axis":
                    minimalIncludeTimeAxis = false;
                    break;

                case "--no-legend":
                    minimalIncludeLegend = false;
                    break;

                case "--no-grid":
                    minimalIncludeGrid = false;
                    break;

                case "--padding-px":
                    if (minimalPaddingPx is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadInt(args, ref index, token, minValue: 0, out int parsedPad, out string? padErr))
                    {
                        return InvalidMessage(padErr!);
                    }

                    if (parsedPad > AiChartMinimalOptions.MaxPaddingPx)
                    {
                        return InvalidMessage($"Invalid {token} value '{parsedPad}'. Expected integer in [0, {AiChartMinimalOptions.MaxPaddingPx}]. Run with {HelpToken}.");
                    }

                    minimalPaddingPx = parsedPad;
                    break;

                case "--y-axis-scale-mode":
                    if (yAxisScaleMode is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out yAxisScaleMode, out string? ymErr))
                    {
                        return InvalidMessage(ymErr!);
                    }

                    break;

                case "--compact-vertical-padding-percent":
                    if (compactVerticalPaddingPercent is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadDecimal(args, ref index, token, 0.0m, 20.0m, out decimal parsedCvp, out string? cvpErr))
                    {
                        return InvalidMessage(cvpErr!);
                    }

                    compactVerticalPaddingPercent = parsedCvp;
                    break;

                case "--overlays-json":
                    if (overlaysJson is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out overlaysJson, out string? ojErr))
                    {
                        return InvalidMessage(ojErr!);
                    }

                    break;

                case "--overlays-file":
                    if (overlaysFile is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out overlaysFile, out string? ofErr))
                    {
                        return InvalidMessage(ofErr!);
                    }

                    break;

                case "--oscillators-json":
                    if (oscillatorsJson is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out oscillatorsJson, out string? oscErr))
                    {
                        return InvalidMessage(oscErr!);
                    }

                    break;

                case "--export-subdir":
                    if (exportSubdir is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out exportSubdir, out string? subErr))
                    {
                        return InvalidMessage(subErr!);
                    }

                    break;

                case "--overwrite":
                    overwrite = true;
                    break;

                case "--skip-unchanged":
                    skipUnchanged = true;
                    break;

                case "--export-indicators-separately":
                    exportIndicatorsSeparately = true;
                    break;

                case "--file-name-suffix":
                    if (fileNameSuffix is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadValue(args, ref index, token, out fileNameSuffix, out string? fnsErr))
                    {
                        return InvalidMessage(fnsErr!);
                    }

                    break;

                case "--allow-unregistered":
                    allowUnregistered = true;
                    break;

                case "--max-parallelism":
                    if (maxParallelism is not null)
                    {
                        return InvalidMessage(DuplicateArgumentMessage(token));
                    }

                    if (!TryReadInt(args, ref index, token, minValue: 1, out int parsedParallel, out string? parErr))
                    {
                        return InvalidMessage(parErr!);
                    }

                    maxParallelism = parsedParallel;
                    break;

                default:
                    return Invalid(token);
            }
        }

        int targetModeCount = (symbols is not null ? 1 : 0)
            + (groupId is not null ? 1 : 0)
            + (comparisonSeriesRaw is not null ? 1 : 0)
            + (comparisonSeriesJson is not null ? 1 : 0);
        if (targetModeCount != 1)
        {
            return InvalidMessage($"{ExportChartsToken} requires exactly one of --symbols, --group-id, --comparison-series, or --comparison-series-json. Run with {HelpToken}.");
        }

        if (groupId is null && (offset is not null || limit is not null))
        {
            return InvalidMessage($"--offset and --limit can only be used with --group-id. Run with {HelpToken}.");
        }

        if (comparisonSeries is not null && skipUnchanged)
        {
            return InvalidMessage($"--skip-unchanged cannot be used with --comparison-series or --comparison-series-json. Run with {HelpToken}.");
        }

        if (comparisonSeries is not null && exportIndicatorsSeparately)
        {
            return InvalidMessage($"--export-indicators-separately cannot be used with --comparison-series or --comparison-series-json. Run with {HelpToken}.");
        }

        if (overlaysJson is not null && overlaysFile is not null)
        {
            return InvalidMessage($"--overlays-json and --overlays-file are mutually exclusive. Run with {HelpToken}.");
        }

        if (aspectRatioPer100 is not null && (width is not null) == (height is not null))
        {
            return InvalidMessage($"--aspect-ratio requires exactly one of --width or --height. Run with {HelpToken}.");
        }

        if (skipUnchanged && overwrite)
        {
            return InvalidMessage($"--skip-unchanged and --overwrite cannot both be specified. Run with {HelpToken}.");
        }

        var options = new ChartExportCliOptions(
            Symbols: symbols,
            GroupId: groupId,
            Offset: offset ?? 0,
            Limit: limit,
            TimeFrames: timeFrames ?? new List<string> { "D1" },
            Style: style,
            Background: background,
            ThemeMode: themeMode,
            IncludeHeader: includeHeader,
            IncludeVolume: includeVolume ?? true,
            IncludeHistogram: includeHistogram,
            IncludeSavedDrawings: includeSavedDrawings,
            BarCount: barCount,
            LookbackBars: lookbackBars,
            Width: width,
            Height: height,
            EndDate: endDate,
            OverlaysJson: overlaysJson,
            OverlaysFile: overlaysFile,
            OscillatorsJson: oscillatorsJson,
            ExportSubdir: exportSubdir,
            Overwrite: overwrite,
            AllowUnregistered: allowUnregistered,
            MaxParallelism: maxParallelism,
            AspectRatioPer100: aspectRatioPer100,
            StartDate: startDate,
            CompleteBarsOnly: completeBarsOnly,
            Preset: preset,
            SeriesType: seriesType,
            Normalize: normalize,
            MinBarsToRender: minBarsToRender,
            BaselineMode: baselineMode,
            BaselineValue: baselineValue,
            BaselineAboveColor: baselineAboveColor,
            BaselineBelowColor: baselineBelowColor,
            BaselineLineColor: baselineLineColor,
            BaselineLineStyle: baselineLineStyle,
            BaselineFillAlpha: baselineFillAlpha,
            BaselineShowLine: baselineShowLine,
            MinimalIncludePriceAxis: minimalIncludePriceAxis,
            MinimalIncludeTimeAxis: minimalIncludeTimeAxis,
            MinimalIncludeLegend: minimalIncludeLegend,
            MinimalIncludeGrid: minimalIncludeGrid,
            MinimalPaddingPx: minimalPaddingPx,
            YAxisScaleMode: yAxisScaleMode,
            CompactVerticalPaddingPercent: compactVerticalPaddingPercent,
            SkipUnchanged: skipUnchanged,
            ExportIndicatorsSeparately: exportIndicatorsSeparately,
            FileNameSuffix: fileNameSuffix,
            ExplicitIncludeVolume: includeVolume,
            ChartType: chartType,
            ChartParametersJson: chartParametersJson,
            ComparisonSeries: comparisonSeries);

        return new McpCommandLineResult(new McpCommand.ExportCharts(options), EnableExecution: false);
    }

    private static McpCommandLineResult ParseImportSearchKnowledge(string[] args)
    {
        string? kind = null;
        string? inputPath = null;
        string? layer = null;
        bool seedCompanyMaster = false;
        int? minRows = null;
        bool dryRun = false;
        bool allowEmptyReplacement = false;
        string? inputFormat = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int index = 1; index < args.Length; index++)
        {
            string token = args[index];
            if (!seen.Add(token)) return InvalidMessage(DuplicateArgumentMessage(token));
            switch (token)
            {
                case "--kind":
                    if (!TryReadValue(args, ref index, token, out kind, out string? kErr)) return InvalidMessage(kErr!);
                    if (kind is not ("relations" or "entities" or "structured_tags" or "summary_provenance" or "all"))
                    {
                        return InvalidMessage($"Invalid {token} value '{TruncateForEcho(kind!)}'. Run with {HelpToken}.");
                    }
                    break;
                case "--input":
                    if (!TryReadValue(args, ref index, token, out inputPath, out string? iErr)) return InvalidMessage(iErr!);
                    // Option-like text is not a path value; use a qualified path for dash-prefixed names.
                    if (inputPath!.StartsWith('-') || HelpTokens.Contains(inputPath, StringComparer.Ordinal))
                    {
                        return InvalidMessage($"Missing value for '{token}'. Run with {HelpToken}.");
                    }
                    break;
                case "--layer":
                    if (!TryReadValue(args, ref index, token, out layer, out string? lErr)) return InvalidMessage(lErr!);
                    if (layer is not ("base" or "override"))
                    {
                        return InvalidMessage($"Invalid {token} value '{TruncateForEcho(layer!)}'. Allowed: base, override. Run with {HelpToken}.");
                    }
                    break;
                case "--allow-empty-replacement":
                    allowEmptyReplacement = true;
                    break;
                case "--format":
                    if (!TryReadValue(args, ref index, token, out inputFormat, out string? fErr)) return InvalidMessage(fErr!);
                    if (inputFormat is not (KnowledgeSafeImportRequest.CsvFormat or KnowledgeSafeImportRequest.JsonlFormat))
                    {
                        return InvalidMessage($"Invalid {token} value. Allowed: csv, jsonl. Run with {HelpToken}.");
                    }
                    break;
                case "--seed-company-master":
                    seedCompanyMaster = true;
                    break;
                case "--min-rows":
                    if (!TryReadInt(args, ref index, token, minValue: 0, out int parsedMin, out string? mErr)) return InvalidMessage(mErr!);
                    minRows = parsedMin;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                default:
                    return Invalid(token);
            }
        }

        if (kind is null)
        {
            return InvalidMessage($"{ImportSearchKnowledgeToken} requires --kind. Run with {HelpToken}.");
        }

        if (inputPath is null && !seedCompanyMaster)
        {
            return InvalidMessage($"{ImportSearchKnowledgeToken} requires --input. Run with {HelpToken}.");
        }

        return new McpCommandLineResult(
            new McpCommand.ImportSearchKnowledge(new ImportSearchKnowledgeCliOptions(
                Kind: kind,
                InputPath: inputPath,
                Layer: layer ?? "base",
                SeedCompanyMaster: seedCompanyMaster,
                MinRows: minRows ?? 1,
                DryRun: dryRun,
                AllowEmptyReplacement: allowEmptyReplacement,
                InputFormat: inputFormat)),
            EnableExecution: false);
    }

    private static McpCommandLineResult ParseRebuildSearchIndex(string[] args)
    {
        bool force = false;
        bool json = false;

        for (int index = 1; index < args.Length; index++)
        {
            string token = args[index];
            switch (token)
            {
                case "--force":
                    force = true;
                    break;
                case "--json":
                    json = true;
                    break;
                default:
                    return Invalid(token);
            }
        }

        return new McpCommandLineResult(
            new McpCommand.RebuildSearchIndex(new RebuildSearchIndexCliOptions(force, json)),
            EnableExecution: false);
    }

    private static McpCommandLineResult ParseVerifyBackupPackage(string[] args)
    {
        string? packageDir = null;
        string? manifestPath = null;
        string? destinationDir = null;
        bool json = false;

        for (int index = 1; index < args.Length; index++)
        {
            string token = args[index];
            switch (token)
            {
                case "--package-dir":
                    if (packageDir is not null) return InvalidMessage(DuplicateArgumentMessage(token));
                    if (!TryReadValue(args, ref index, token, out packageDir, out string? pkgErr)) return InvalidMessage(pkgErr!);
                    break;
                case "--manifest":
                    if (manifestPath is not null) return InvalidMessage(DuplicateArgumentMessage(token));
                    if (!TryReadValue(args, ref index, token, out manifestPath, out string? manErr)) return InvalidMessage(manErr!);
                    break;
                case "--destination-dir":
                    if (destinationDir is not null) return InvalidMessage(DuplicateArgumentMessage(token));
                    if (!TryReadValue(args, ref index, token, out destinationDir, out string? destErr)) return InvalidMessage(destErr!);
                    break;
                case "--json":
                    if (json) return InvalidMessage(DuplicateArgumentMessage(token));
                    json = true;
                    break;
                case "--apply":
                case "--restore":
                case "--repair":
                case "--pre-restore-dir":
                case "--create":
                case "--write":
                    return InvalidMessage($"Write/restore mode '{token}' is prohibited during verify-only {VerifyBackupPackageToken}.");
                default:
                    return Invalid(token);
            }
        }

        if (string.IsNullOrWhiteSpace(packageDir))
        {
            return InvalidMessage($"{VerifyBackupPackageToken} requires --package-dir <path>. Run with {HelpToken}.");
        }

        return new McpCommandLineResult(
            new McpCommand.VerifyBackupPackage(new VerifyBackupPackageCliOptions(packageDir, manifestPath, destinationDir, json)),
            EnableExecution: false);
    }

    private static McpCommandLineResult ParseValidateLaunchArgs(string[] args)
    {
        McpCommandLineResult inner = Parse(args[1..]);
        if (inner.Command is McpCommand.Invalid)
        {
            return inner;
        }

        if (inner.Command is not McpCommand.Run)
        {
            return InvalidMessage($"Option {ValidateLaunchArgsToken} validates MCP server launch options only. Run with {HelpToken}.");
        }

        return inner with { Command = new McpCommand.ValidateLaunchArgs(inner) };
    }

    private static bool TryReadValue(string[] args, ref int index, string optionToken, out string? value, out string? error)
    {
        if (index + 1 >= args.Length)
        {
            value = null;
            error = $"Missing value for '{optionToken}'. Run with {HelpToken}.";
            return false;
        }

        string next = args[++index];
        if (string.IsNullOrWhiteSpace(next))
        {
            value = null;
            error = $"Invalid {optionToken} value ''. Run with {HelpToken}.";
            return false;
        }

        value = next;
        error = null;
        return true;
    }

    private static bool TryReadInt(string[] args, ref int index, string optionToken, int minValue, out int value, out string? error)
    {
        if (!TryReadValue(args, ref index, optionToken, out string? raw, out error))
        {
            value = 0;
            return false;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < minValue)
        {
            error = $"Invalid {optionToken} value '{TruncateForEcho(raw!)}'. Expected integer >= {minValue}. Run with {HelpToken}.";
            return false;
        }

        return true;
    }

    private static bool TryReadDecimal(string[] args, ref int index, string optionToken, decimal minValue, decimal maxValue, out decimal value, out string? error)
    {
        if (!TryReadValue(args, ref index, optionToken, out string? raw, out error))
        {
            value = 0;
            return false;
        }

        if (!decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) ||
            value < minValue ||
            value > maxValue)
        {
            value = 0;
            error = $"Invalid {optionToken} value '{TruncateForEcho(raw!)}'. Expected decimal in [{minValue.ToString(CultureInfo.InvariantCulture)}, {maxValue.ToString(CultureInfo.InvariantCulture)}]. Run with {HelpToken}.";
            return false;
        }

        return true;
    }

    private static bool TryParseComparisonSeriesShort(
        string raw,
        out IReadOnlyList<ChartImageToolSupport.ComparisonSeriesRawItem>? items,
        out string? error)
    {
        items = null;
        string[] segments = raw.Split(',', StringSplitOptions.None);
        var parsed = new List<ChartImageToolSupport.ComparisonSeriesRawItem>(segments.Length);
        for (int i = 0; i < segments.Length; i++)
        {
            string entry = segments[i].Trim();
            if (string.IsNullOrEmpty(entry))
            {
                error = $"Invalid --comparison-series element at position {i}: empty entry. Run with {HelpToken}.";
                return false;
            }

            int firstColon = entry.IndexOf(':');
            if (firstColon < 0)
            {
                parsed.Add(new ChartImageToolSupport.ComparisonSeriesRawItem(entry, ChartType.Candlestick));
                continue;
            }

            if (entry.IndexOf(':', firstColon + 1) >= 0)
            {
                error = $"Invalid --comparison-series entry '{TruncateForEcho(entry)}': multiple ':' separators are not allowed. Run with {HelpToken}.";
                return false;
            }

            string symbolPart = entry[..firstColon].Trim();
            string typePart = entry[(firstColon + 1)..].Trim();
            if (string.IsNullOrEmpty(symbolPart) || string.IsNullOrEmpty(typePart))
            {
                error = $"Invalid --comparison-series entry '{TruncateForEcho(entry)}': expected SYMBOL or SYMBOL:ChartType. Run with {HelpToken}.";
                return false;
            }

            ChartType chartType;
            try
            {
                chartType = ChartTypeRenderContract.ParseType(typePart);
            }
            catch (ArgumentException ex)
            {
                error = $"Invalid --comparison-series ChartType '{TruncateForEcho(typePart)}': {ex.Message} Run with {HelpToken}.";
                return false;
            }

            parsed.Add(new ChartImageToolSupport.ComparisonSeriesRawItem(symbolPart, chartType));
        }

        items = parsed;
        error = null;
        return true;
    }

    private static bool TryParseComparisonSeriesJson(
        string rawJson,
        out IReadOnlyList<ChartImageToolSupport.ComparisonSeriesRawItem>? items,
        out string? error)
    {
        items = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawJson);
            items = ChartImageToolSupport.ParseComparisonSeriesArray(doc.RootElement, int.MaxValue);
            error = null;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON in --comparison-series-json: {ex.Message} Run with {HelpToken}.";
            return false;
        }
        catch (ToolException ex)
        {
            error = $"{ex.Message} Run with {HelpToken}.";
            return false;
        }
    }

    private static List<string> SplitCommaList(string raw)
    {
        string[] parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var list = new List<string>(parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(parts[i]))
            {
                list.Add(parts[i]);
            }
        }

        return list;
    }

    /// <summary>The one-line message for an argument that is not accepted; an over-long token is cut so the line stays short.</summary>
    public static string UnknownArgumentMessage(string token)
        => $"Unknown argument '{TruncateForEcho(token)}'. Run with {HelpToken}.";

    public static string DuplicateArgumentMessage(string token)
        => $"Duplicate argument '{TruncateForEcho(token)}'. Run with {HelpToken}.";

    public static string ConflictingProgressiveFlagsMessage()
        => $"Cannot combine {ProgressiveDiscoveryToken} with {NoProgressiveDiscoveryToken}. Run with {HelpToken}.";

    public static string UnknownToolMessage(string name)
        => $"Unknown tool '{TruncateForEcho(name)}'. Run with {HelpToken}.";

    public static string InvalidToolsetMessage(string value)
        => $"Invalid {ToolsetToken} value '{TruncateForEcho(value)}'. Allowed: {string.Join(", ", McpToolsetCatalog.AllowedProfiles)}. Run with {HelpToken}.";

    public static string InvalidResponseFormatMessage(string value)
        => $"Invalid {ResponseFormatToken} value '{TruncateForEcho(value)}'. Allowed: {DualFormat}, {TextOnlyFormat}. Run with {HelpToken}.";

    public static string InvalidDataDirMessage(string value)
        => $"Invalid {DataDirToken} value '{TruncateForEcho(value)}'. Expected a non-empty directory path. Run with {HelpToken}.";

    /// <summary>The line (LF-terminated) that <see cref="InitPortfolioToken"/> prints for <paramref name="status"/>; <paramref name="dataRoot"/> is the full data folder path.</summary>
    public static string InitPortfolioMessage(PortfolioInitializeStatus status, string dataRoot) => status switch
    {
        PortfolioInitializeStatus.Initialized => $"Initialized the portfolio protocol marker in {dataRoot}.\n",
        PortfolioInitializeStatus.AlreadyInitialized => $"The portfolio protocol marker already exists in {dataRoot}.\n",
        PortfolioInitializeStatus.DataRootMissing => $"The data folder does not exist: {dataRoot}\nThe data folder is located relative to the executable. Run --init-portfolio with the same executable your MCP client launches, or start the StockAnalyzer application once to create the Data folder.\n",
        PortfolioInitializeStatus.LedgerExists => "Portfolio files already exist. Start the StockAnalyzer application once instead.\n",
        PortfolioInitializeStatus.MarkerUnsupported => "The existing portfolio protocol marker is not supported and was not changed.\n",
        PortfolioInitializeStatus.Busy => "The portfolio ledger is locked by another process. Retry later.\n",
        _ => "The portfolio ledger cannot be read or written.\n",
    };

    /// <summary>The exit code of <see cref="InitPortfolioToken"/>: 0 when the marker exists afterwards, else <see cref="ExitInitializationFailed"/>.</summary>
    public static int InitPortfolioExitCode(PortfolioInitializeStatus status)
        => status is PortfolioInitializeStatus.Initialized or PortfolioInitializeStatus.AlreadyInitialized ? ExitOk : ExitInitializationFailed;

    private static string TruncateForEcho(string token)
        => token.Length > MaxEchoedTokenChars ? token[..MaxEchoedTokenChars] + EchoEllipsis : token;

    private static bool StartsLikeOption(string token) => token.StartsWith('-') || token.StartsWith('/');

    private static McpCommandLineResult Invalid(string token)
        => InvalidMessage(UnknownArgumentMessage(token));

    private static McpCommandLineResult InvalidMessage(string message)
        => new(new McpCommand.Invalid(message), EnableExecution: false);
}
