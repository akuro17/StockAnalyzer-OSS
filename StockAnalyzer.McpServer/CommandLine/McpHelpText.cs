using System.Reflection;
using System.Text;
using System.Text.Json;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.McpServer.CommandLine;

/// <summary>
/// The text of <c>--help</c> and <c>--version</c> (English, LF, one item per line, never wrapped). The tool list and the argument
/// tables are generated from the tool registry, so a tool added later appears without touching this class.
/// </summary>
internal static class McpHelpText
{
    private const string ExecutableName = "StockAnalyzer.McpServer";
    private const int MaxSummaryChars = 160;
    private const string SummaryEllipsis = "...";
    private const string SummaryTerminator = ". ";
    private const string NewLine = "\n";

    public static string Version()
    {
        string version = typeof(McpHelpText).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(McpHelpText).Assembly.GetName().Version?.ToString()
            ?? string.Empty;
        return $"{ExecutableName} {version}{NewLine}MCP protocol {string.Join(", ", McpProtocolVersions.Supported)}{NewLine}";
    }

    public static string Overview(McpToolRegistry registry, bool includeExecutionTools)
    {
        var text = new StringBuilder();
        text.Append($"Usage: {ExecutableName} [options]{NewLine}{NewLine}");

        text.Append($"Options:{NewLine}");
        var options = new List<(string Token, string Description)>();
        foreach (string token in McpCommandLine.HelpTokens)
        {
            options.Add(($"{token} [tool]", token == McpCommandLine.HelpToken ? "Print this help, or the arguments of one tool, and exit." : $"Same as {McpCommandLine.HelpToken}."));
        }

        options.Add((McpCommandLine.VersionToken, "Print the version and the supported MCP protocol versions, and exit. Cannot be combined with another argument."));
        options.Add((McpCommandLine.InitPortfolioToken, "Create the portfolio protocol marker for a data folder that has no saved portfolio, and exit. Cannot be combined with another argument. Do not use while an older StockAnalyzer application may be running on the same data folder."));
        options.Add(($"{McpCommandLine.ExportChartsToken} [export-options]", "Run headless non-MCP batch chart export (--symbols or --group-id; supports sparklines, --start-date, --skip-unchanged, --export-indicators-separately, --file-name-suffix), print summary JSON to stdout, and exit. Cannot be combined with MCP server options."));
        options.Add(($"{McpCommandLine.ImportSearchKnowledgeToken} [import-options]", "Run headless non-MCP knowledge store Parquet import (--kind, --input, --layer, --min-rows, --allow-empty-replacement, --format, --dry-run) and exit. Cannot be combined with MCP server options."));
        options.Add(($"{McpCommandLine.RebuildSearchIndexToken} [--force] [--json]", "Run headless non-MCP search index rebuild and exit. Cannot be combined with MCP server options."));
        options.Add(($"{McpCommandLine.VerifyBackupPackageToken} --package-dir <path> [--manifest <path>] [--destination-dir <path>] [--json]", "Run human-only verify-only backup package check (never modifies files) and exit. Cannot be combined with MCP server or write options."));
        options.Add(($"{McpCommandLine.ValidateLaunchArgsToken} [mcp-options]", "Validate MCP server launch options without touching disk, print resolved JSON summary to stdout, and exit. Cannot be combined with non-MCP batch options."));
        options.Add((McpCommandLine.EnableExecutionToken, "Offer the opt-in execution tools: they train a model and run it in a temporary folder under current user privileges without OS/network sandboxing (nothing is saved under Data); listed below when this option is given."));
        options.Add((McpCommandLine.AllowUnisolatedExecutionToken, "Conditional Windows/macOS exception waiving network isolation only when combined with --enable-execution, mandatory non-network safeguards, and durable pre-launch auditing."));
        options.Add((McpCommandLine.EnableDiscussionToken, "Offer the opt-in discussion tools: a volatile board in memory on which several AI agents talk about an analysis (nothing is saved under Data); listed below when this option is given."));
        options.Add((McpCommandLine.EnableNotesWriteToken, "Offer the opt-in note tools: create, read, update and move to the trash the user's Ticker Notes (the only change under Data is the notes database); listed below when this option is given."));
        options.Add((McpCommandLine.EnablePortfolioWriteToken, "Offer the opt-in portfolio tools: get, add, update and delete transactions in the user's portfolio ledger (the only changes under Data are Portfolios, portfolio.lock and PortfolioBackups); listed below when this option is given."));
        options.Add((McpCommandLine.EnableChartExportToken, "Offer the opt-in chart export tool (sa_export_chart_images): renders and writes PNG chart images and a manifest under Data/Exports/Charts; listed below when this option is given."));
        options.Add((McpCommandLine.EnableWatchlistWriteToken, "Offer watchlist creation and bulk member addition/removal. Start the updated GUI once and close it for writes. Use dryRun to preview saved state."));
        options.Add((McpCommandLine.EnableDrawingsWriteToken, "Offer the opt-in AI drawing tools (sa_get_ai_drawings, sa_mutate_ai_drawings): reads and writes isolated AI-owned drawings under Data/Drawings/AI (never modifies user Data/Drawings); listed below when this option is given."));
        options.Add((McpCommandLine.EnableLiveChartControlToken, "Offer the opt-in live chart control tools (sa_get_live_chart_state, sa_control_live_chart): inspects and mutates open StockAnalyzer.Avalonia charts over a current-user Named Pipe (requires GUI setting McpServer.EnableLiveChartControl); listed below when this option is given."));
        options.Add(($"{McpCommandLine.DataDirToken} <path>", "Override MarketDataSettings folders (Daily, Weekly, Monthly, Metadata, Tickers.csv) from <path> in memory for this session."));
        options.Add(($"{McpCommandLine.ToolsetToken} <names>", $"Restrict read-only tools to comma-separated profiles ({string.Join(", ", McpToolsetCatalog.AllowedProfiles)}). Default all (or {Core.Models.Settings.McpToolsetProfiles.RecommendedPresetToolset} with {McpCommandLine.NoProgressiveDiscoveryToken})."));
        options.Add(($"{McpCommandLine.ResponseFormatToken} <mode>", $"Tool response format: {McpCommandLine.DualFormat} (default, text + structuredContent) or {McpCommandLine.TextOnlyFormat} (text only)."));
        options.Add((McpCommandLine.CompactDefaultsToken, "Apply compact and rounded defaults on allowlisted tools when callers omit formatting parameters (excludes sa_evaluate_expressions); with --enable-discussion it also makes the discussion read tool compact with a minimal session header."));
        options.Add((McpCommandLine.ProgressiveDiscoveryToken, $"Expose only {SearchToolsTool.ToolName}, {InvokeToolProxyTool.ToolName} (and {InvokeToolProxyTool.ActionToolName} when non-read-only tools are active) in tools/list (default); discover and invoke active tools on demand."));
        options.Add((McpCommandLine.NoProgressiveDiscoveryToken, $"Disable progressive discovery and expose active tools directly in tools/list (when {McpCommandLine.ToolsetToken} is omitted, defaults to {Core.Models.Settings.McpToolsetProfiles.RecommendedPresetToolset})."));
        AppendTable(text, options);

        text.Append($"{NewLine}Search knowledge import:{NewLine}");
        text.Append($"  --format csv|jsonl selects the parser; omitted: .csv (case-insensitive) selects CSV, otherwise JSONL.{NewLine}");
        text.Append($"  Zero valid rows: exit 0 only with both --min-rows 0 and --allow-empty-replacement; otherwise exit 1.{NewLine}");
        text.Append($"  One or more valid rows: exit 0 if count >= minimum (default 1, 0 allowed) and operation succeeds; otherwise exit 1. No empty acknowledgement needed.{NewLine}");
        text.Append($"  Dry run applies the same checks without writes. Invalid contents or operational failure: exit 1.{NewLine}");
        text.Append($"  Repeated, missing or unknown arguments, negative --min-rows or invalid --format: exit 64.{NewLine}");
        text.Append($"  Replacements retain a unique backup; new targets have no backup. Backup disk usage grows without automatic purge.{NewLine}");
        text.Append($"  For safe manual restore or cleanup, see docs/MCP_SERVER_COMMAND_REFERENCE.md, Human-Run Search Maintenance.{NewLine}");

        text.Append($"{NewLine}Configuration:{NewLine}");
        text.Append($"  {McpServerComposition.ConfigurationFileName} next to the executable, section {Limits.McpLimits.SectionName}; every value is optional.{NewLine}");

        text.Append($"{NewLine}Exit codes:{NewLine}");
        AppendTable(text, new (string, string)[]
        {
            (McpCommandLine.ExitOk.ToString(), "Normal end (also --help and --version)."),
            (McpCommandLine.ExitInitializationFailed.ToString(), "The portfolio ledger could not be initialized or a chart export batch reported failures."),
            (McpCommandLine.ExitInvalidConfiguration.ToString(), "A configured limit is outside its allowed band."),
            (McpCommandLine.ExitInvalidUsage.ToString(), "Wrong command-line arguments."),
            (McpCommandLine.ExitDegradedRestart.ToString(), "Uncooperative timed-out tasks triggered degraded draining; restart the server."),
        });

        text.Append($"{NewLine}Tools (--help <tool> shows the arguments):{NewLine}");
        AppendTable(text, VisibleTools(registry, includeExecutionTools).Select(tool => (tool.Name, Summary(tool.Description))));
        if (registry.CallableTools.Count > registry.Tools.Count)
        {
            int discoverableCount = registry.CallableTools.Count(registered =>
                registered.Tool is not SearchToolsTool and not InvokeToolProxyTool
                && (includeExecutionTools || !registered.Tool.IsExecution));
            text.Append($"{NewLine}  Note: Progressive discovery is active ({discoverableCount} additional active tools are discoverable via {SearchToolsTool.ToolName} or --help <tool>).{NewLine}");
        }

        return text.ToString();
    }

    /// <summary>The detail of one tool; false (with the message for standard error) when the name is not an offered tool.</summary>
    public static bool TryTool(McpToolRegistry registry, bool includeExecutionTools, string name, out string text, out string error)
    {
        if (!registry.TryGetCallable(name, out RegisteredTool? registered) || (registered.Tool.IsExecution && !includeExecutionTools))
        {
            text = string.Empty;
            error = McpCommandLine.UnknownToolMessage(name);
            return false;
        }

        IMcpTool tool = registered.Tool;
        var builder = new StringBuilder();
        builder.Append($"{tool.Name}{NewLine}{NewLine}{tool.Description}{NewLine}{NewLine}Arguments:{NewLine}");
        JsonElement schema = registered.Schema;
        var required = new HashSet<string>(StringComparer.Ordinal);
        if (schema.TryGetProperty("required", out JsonElement requiredNames))
        {
            foreach (JsonElement requiredName in requiredNames.EnumerateArray())
            {
                required.Add(requiredName.GetString()!);
            }
        }

        bool any = false;
        if (schema.TryGetProperty("properties", out JsonElement properties))
        {
            foreach (JsonProperty property in properties.EnumerateObject())
            {
                any = true;
                builder.Append($"  {property.Name} ({Facts(property.Value, required.Contains(property.Name))}) {Describe(property.Value)}{NewLine}");
            }
        }

        if (!any)
        {
            builder.Append($"  (none){NewLine}");
        }

        if (!string.IsNullOrWhiteSpace(tool.ExampleArgumentsJson))
        {
            builder.Append($"{NewLine}Example arguments:{NewLine}  {tool.ExampleArgumentsJson}{NewLine}");
        }

        text = builder.ToString();
        error = string.Empty;
        return true;
    }

    /// <summary>The text up to the first ". " (the whole text when there is none), cut to <see cref="MaxSummaryChars"/> characters plus an ellipsis.</summary>
    public static string Summary(string description)
    {
        int end = description.IndexOf(SummaryTerminator, StringComparison.Ordinal);
        string summary = end < 0 ? description : description[..end];
        return summary.Length > MaxSummaryChars ? summary[..MaxSummaryChars] + SummaryEllipsis : summary;
    }

    private static IEnumerable<IMcpTool> VisibleTools(McpToolRegistry registry, bool includeExecutionTools)
        => registry.Tools.Select(registered => registered.Tool).Where(tool => includeExecutionTools || !tool.IsExecution);

    private static void AppendTable(StringBuilder text, IEnumerable<(string Token, string Description)> rows)
    {
        List<(string Token, string Description)> list = rows.ToList();
        int width = list.Count == 0 ? 0 : list.Max(row => row.Token.Length);
        foreach ((string token, string description) in list)
        {
            text.Append($"  {token.PadRight(width)}  {description}".TrimEnd()).Append(NewLine);
        }
    }

    /// <summary>Type, required or optional, then default, minimum, maximum and allowed values when the schema states them.</summary>
    private static string Facts(JsonElement property, bool required)
    {
        var facts = new List<string>
        {
            property.TryGetProperty("type", out JsonElement type) ? (type.ValueKind == JsonValueKind.Array
                ? string.Join("|", type.EnumerateArray().Select(t => t.GetString())) : type.GetString()!) : "any",
            required ? "required" : "optional",
        };
        AddRaw(facts, property, "default");
        AddRaw(facts, property, "minimum");
        AddRaw(facts, property, "maximum");
        if (property.TryGetProperty("enum", out JsonElement allowed))
        {
            facts.Add("allowed " + string.Join("|", allowed.EnumerateArray().Select(value => value.GetString())));
        }

        return string.Join(", ", facts);
    }

    private static void AddRaw(List<string> facts, JsonElement property, string key)
    {
        if (property.TryGetProperty(key, out JsonElement value))
        {
            facts.Add($"{key} {value.GetRawText()}");
        }
    }

    private static string Describe(JsonElement property)
        => property.TryGetProperty("description", out JsonElement description) ? description.GetString() ?? string.Empty : string.Empty;
}
