using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.McpServer.Catalog;

/// <summary>
/// Closed partition of the read-only MCP tools into opt-in CLI <c>--toolset</c> profiles.
/// Execution tools (<c>--enable-execution</c>), discussion tools (<c>--enable-discussion</c>), note write tools (<c>--enable-notes-write</c>),
/// portfolio write tools (<c>--enable-portfolio-write</c>) and chart export tools (<c>--enable-chart-export</c>) remain governed by their own flags.
/// </summary>
internal static class McpToolsetCatalog
{
    public const string AllProfile = McpToolsetProfiles.All;
    public const string CoreProfile = McpToolsetProfiles.Core;
    public const string TechnicalProfile = McpToolsetProfiles.Technical;
    public const string TechnicalExtendedProfile = McpToolsetProfiles.TechnicalExtended;
    public const string ScreenerProfile = McpToolsetProfiles.Screener;
    public const string BacktestProfile = McpToolsetProfiles.Backtest;
    public const string PortfolioProfile = McpToolsetProfiles.Portfolio;
    public const string MlProfile = McpToolsetProfiles.Ml;
    public const string PairTradingProfile = McpToolsetProfiles.PairTrading;
    public const string ExecutionProfile = "execution";
    public const string DiscussionProfile = "discussion";
    public const string NotesWriteProfile = "notes-write";
    public const string PortfolioWriteProfile = "portfolio-write";
    public const string ChartExportProfile = "chart-export";
    public const string WatchlistWriteProfile = "watchlist-write";
    public const string DrawingsWriteProfile = "drawings-write";
    public const string LiveChartControlProfile = "live-chart-control";

    private static readonly IReadOnlySet<string> ExecutionToolNames = Set(
        "sa_start_training",
        "sa_get_training_status",
        "sa_cancel_training",
        "sa_list_training_jobs",
        "sa_start_rl_training",
        "sa_start_portfolio_rl_training",
        "sa_run_onnx_prediction",
        "sa_get_rl_playback",
        "sa_get_model_attention");

    private static readonly IReadOnlySet<string> DiscussionToolNames = Set(
        "sa_discussion_create",
        "sa_discussion_join",
        "sa_discussion_leave",
        "sa_discussion_post",
        "sa_discussion_read",
        "sa_discussion_status",
        "sa_discussion_close",
        "sa_discussion_attach_analysis",
        "sa_discussion_get_analysis");

    private static readonly IReadOnlySet<string> NotesWriteToolNames = Set(
        "sa_get_note",
        "sa_create_note",
        "sa_update_note",
        "sa_delete_note",
        "sa_get_notes_status",
        "sa_list_note_changes",
        "sa_list_trashed_notes",
        "sa_upsert_notes_bulk");

    private static readonly IReadOnlySet<string> PortfolioWriteToolNames = Set(
        "sa_get_portfolio_transaction",
        "sa_add_portfolio_transaction",
        "sa_update_portfolio_transaction",
        "sa_delete_portfolio_transaction");

    private static readonly IReadOnlySet<string> ChartExportToolNames = Set(
        "sa_export_chart_images");

    private static readonly IReadOnlySet<string> DrawingsWriteToolNames = Set(
        GetAiDrawingsTool.ToolName,
        MutateAiDrawingsTool.ToolName);

    private static readonly IReadOnlySet<string> LiveChartControlToolNames = Set(
        GetLiveChartStateTool.ToolName,
        ControlLiveChartTool.ToolName);

    private static readonly IReadOnlyDictionary<string, (string CliFlag, IReadOnlySet<string> ToolNames)> OptInToolFamiliesByMode =
        new Dictionary<string, (string CliFlag, IReadOnlySet<string> ToolNames)>(StringComparer.Ordinal)
        {
            [ExecutionProfile] = (McpCommandLine.EnableExecutionToken, ExecutionToolNames),
            [DiscussionProfile] = (McpCommandLine.EnableDiscussionToken, DiscussionToolNames),
            [NotesWriteProfile] = (McpCommandLine.EnableNotesWriteToken, NotesWriteToolNames),
            [PortfolioWriteProfile] = (McpCommandLine.EnablePortfolioWriteToken, PortfolioWriteToolNames),
            [ChartExportProfile] = (McpCommandLine.EnableChartExportToken, ChartExportToolNames),
            [WatchlistWriteProfile] = (McpCommandLine.EnableWatchlistWriteToken,
                Set(WatchlistWriteTool.Create, WatchlistWriteTool.Add, WatchlistWriteTool.Remove)),
            [DrawingsWriteProfile] = (McpCommandLine.EnableDrawingsWriteToken, DrawingsWriteToolNames),
            [LiveChartControlProfile] = (McpCommandLine.EnableLiveChartControlToken, LiveChartControlToolNames),
        };

    public static IReadOnlyDictionary<string, (string CliFlag, IReadOnlySet<string> ToolNames)> OptInFamilies => OptInToolFamiliesByMode;

    public static IReadOnlyList<string> AllowedProfiles => McpToolsetProfiles.AllowedProfiles;

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> ToolsByProfile =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [CoreProfile] = Set(
                "sa_list_tickers",
                "sa_search_tickers",
                "sa_query_knowledge",
                "sa_list_ticker_groups",
                "sa_filter_tickers",
                "sa_get_candles",
                "sa_get_ticker_metadata",
                "sa_get_fundamentals",
                "sa_get_symbol_coverage",
                "sa_get_capabilities",
                "sa_get_settings",
                "sa_get_active_workspace",
                "sa_evaluate_expressions",
                "sa_list_result_handles",
                GetResultPageTool.ToolName,
                "sa_list_edinet_filings",
                "sa_query_company_master",
                "sa_list_index_constituents",
                "sa_calculate_local_market_cap"),
            [TechnicalProfile] = Set(
                "sa_calculate_indicators",
                "sa_analyze_market_structure",
                "sa_find_support_resistance",
                "sa_detect_candle_patterns",
                "sa_detect_divergences",
                "sa_render_chart_image"),
            [TechnicalExtendedProfile] = Set(
                "sa_calculate_indicators_batch",
                "sa_calculate_chart_series",
                "sa_calculate_reverse_watch",
                "sa_calculate_volume_profile",
                "sa_calculate_drawing_values",
                "sa_get_chart_drawings",
                "sa_detect_chart_patterns",
                "sa_analyze_cycles",
                "sa_project_price_path",
                "sa_get_seasonality",
                "sa_render_sankey_image"),
            [ScreenerProfile] = Set(
                "sa_run_screener",
                "sa_list_templates",
                "sa_get_template_detail",
                "sa_build_template",
                "sa_validate_condition_tree"),
            [BacktestProfile] = Set(
                "sa_run_backtest",
                "sa_optimize_backtest",
                "sa_run_walk_forward_analysis",
                "sa_run_portfolio_backtest",
                "sa_run_rebalance_backtest",
                "sa_extract_signal_events"),
            [PortfolioProfile] = Set(
                "sa_get_portfolio_summary",
                "sa_analyze_portfolio_risk",
                "sa_search_notes",
                "sa_list_upcoming_catalysts",
                "sa_calculate_relative_performance",
                "sa_calculate_cross_asset_stats",
                "sa_calculate_market_breadth"),
            [MlProfile] = Set(
                "sa_check_portfolio_rl_preflight",
                "sa_check_rl_playback_preflight",
                "sa_list_models",
                "sa_get_model_explanation"),
            [PairTradingProfile] = Set(
                "sa_screen_cointegrated_pairs",
                GetPairScreeningResultsTool.ToolName,
                "sa_analyze_pair_spread",
                "sa_backtest_pair_strategy",
                "sa_evaluate_pair_risks",
                "sa_analyze_multivariate_stat_arb"),
        };

    /// <summary>Exposes the per-profile tool sets (excluding <c>all</c>) for partition completeness verification.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Profiles => ToolsByProfile;

    /// <summary>
    /// Parses a comma-separated list of profile names (case-sensitive lower-case ASCII, no whitespace or empty items).
    /// Duplicate profile names are folded idempotently in order of first appearance.
    /// </summary>
    public static bool TryParse(string raw, out IReadOnlyList<string> profiles)
        => McpToolsetProfiles.TryParse(raw, out profiles);

    /// <summary>
    /// Filters the server tool list when <paramref name="toolsets"/> is specified.
    /// Execution and discussion tools are always kept when enabled by their own flags; read-only tools are included if they belong to any selected profile (or <c>all</c>).
    /// </summary>
    public static List<IMcpTool> Filter(IEnumerable<IMcpTool> tools, IReadOnlyList<string>? toolsets)
    {
        if (toolsets is null || toolsets.Contains(AllProfile, StringComparer.Ordinal))
        {
            return tools is List<IMcpTool> existing ? existing : tools.ToList();
        }

        var allowedReadOnly = new HashSet<string>(StringComparer.Ordinal);
        foreach (string profile in toolsets)
        {
            if (ToolsByProfile.TryGetValue(profile, out IReadOnlySet<string>? set))
            {
                allowedReadOnly.UnionWith(set);
            }
        }

        var filtered = new List<IMcpTool>();
        foreach (IMcpTool tool in tools)
        {
            if (tool.IsExecution || IsDiscussionTool(tool) || tool is IUserDataWriteTool || allowedReadOnly.Contains(tool.Name))
            {
                filtered.Add(tool);
            }
        }

        return filtered;
    }

    /// <summary>Returns the canonical profile name (<c>core</c>.. <c>ml</c>, <c>pair-trading</c>, <c>execution</c>, or <c>discussion</c>) for an active domain tool.</summary>
    public static string ProfileOf(IMcpTool tool)
    {
        if (tool.IsExecution)
        {
            return ExecutionProfile;
        }

        if (IsDiscussionTool(tool))
        {
            return DiscussionProfile;
        }

        if (tool is IChartExportWriteTool)
        {
            return TechnicalProfile;
        }

        if (tool is ILiveChartControlTool)
        {
            return LiveChartControlProfile;
        }

        // Not in the table of profiles: the table partitions the read-only tools that --toolset selects, and these follow their own flag.
        if (tool is IUserDataWriteTool)
        {
            return PortfolioProfile;
        }

        foreach ((string profile, IReadOnlySet<string> names) in ToolsByProfile)
        {
            if (names.Contains(tool.Name))
            {
                return profile;
            }
        }

        throw new InvalidOperationException($"Tool '{tool.Name}' has no registered toolset profile.");
    }

    private static bool IsDiscussionTool(IMcpTool tool) => tool.Name.StartsWith("sa_discussion_", StringComparison.Ordinal);

    /// <summary>
    /// Resolves the profile/mode name and CLI flag required to activate a known StockAnalyzer domain tool when it is not currently active.
    /// </summary>
    public static bool TryGetActivationRequirement(string toolName, out string profileOrMode, out string cliFlag)
        => TryGetActivationRequirement(toolName, out profileOrMode, out cliFlag, out _);

    /// <summary>
    /// Resolves the profile/mode name, CLI activation flag, and whether the target belongs to a selectable <c>--toolset</c> profile.
    /// </summary>
    public static bool TryGetActivationRequirement(string toolName, out string profileOrMode, out string cliFlag, out bool isToolsetProfile)
    {
        foreach ((string mode, (string flag, IReadOnlySet<string> names)) in OptInToolFamiliesByMode)
        {
            if (names.Contains(toolName))
            {
                profileOrMode = mode;
                cliFlag = flag;
                isToolsetProfile = false;
                return true;
            }
        }

        foreach ((string profile, IReadOnlySet<string> names) in ToolsByProfile)
        {
            if (names.Contains(toolName))
            {
                profileOrMode = profile;
                cliFlag = $"{McpCommandLine.ToolsetToken} {profile}";
                isToolsetProfile = true;
                return true;
            }
        }

        profileOrMode = string.Empty;
        cliFlag = string.Empty;
        isToolsetProfile = false;
        return false;
    }

    /// <summary>
    /// Builds the single path-free activation/reconnect guidance text for a known disabled or filtered-out tool.
    /// </summary>
    public static string? FormatInactiveToolHint(string toolName)
    {
        if (!TryGetActivationRequirement(toolName, out string profileOrMode, out string cliFlag, out bool isToolsetProfile))
        {
            return null;
        }

        string scopeLabel = isToolsetProfile ? "profile" : "opt-in mode";
        return $"Tool '{toolName}' requires {cliFlag} ({scopeLabel} '{profileOrMode}'). Update launch config, restart/reconnect the MCP host, and treat post-reconnect state as a cold session; inspect stockanalyzer://diagnostics/runtime for active settings.";
    }

    /// <summary>Resolves the CLI flag required to activate a searchable profile/mode name.</summary>
    public static bool TryGetProfileActivationFlag(string profile, out string cliFlag)
    {
        if (ToolsByProfile.ContainsKey(profile))
        {
            cliFlag = $"{McpCommandLine.ToolsetToken} {profile}";
            return true;
        }

        if ((string.Equals(profile, ExecutionProfile, StringComparison.Ordinal)
                || string.Equals(profile, DiscussionProfile, StringComparison.Ordinal))
            && OptInToolFamiliesByMode.TryGetValue(profile, out (string CliFlag, IReadOnlySet<string> ToolNames) family))
        {
            cliFlag = family.CliFlag;
            return true;
        }

        cliFlag = string.Empty;
        return false;
    }

    private static IReadOnlySet<string> Set(params string[] names) => new HashSet<string>(names, StringComparer.Ordinal);
}

/// <summary>Path-free catalog and opt-in activation snapshot exposed via <c>stockanalyzer://diagnostics/runtime</c>.</summary>
internal sealed record McpCatalogRuntimeStatus(
    bool ProgressiveDiscovery,
    IReadOnlyList<string> ActiveToolsets,
    IReadOnlyList<string> OmittedReadOnlyProfiles,
    bool ExecutionEnabled,
    bool DiscussionEnabled,
    bool NotesWriteEnabled,
    bool PortfolioWriteEnabled,
    bool ChartExportEnabled,
    bool DrawingsWriteEnabled = false)
{
    public bool WatchlistWriteEnabled { get; init; }
    public bool LiveChartControlEnabled { get; init; }

    public static McpCatalogRuntimeStatus FromConfiguration(
        IReadOnlyList<string>? toolsets,
        bool progressiveDiscovery,
        bool executionEnabled,
        bool discussionEnabled,
        bool notesWriteEnabled,
        bool portfolioWriteEnabled,
        bool chartExportEnabled,
        bool drawingsWriteEnabled = false,
        bool watchlistWriteEnabled = false,
        bool liveChartControlEnabled = false)
    {
        bool isAll = toolsets is null || toolsets.Contains(McpToolsetProfiles.All, StringComparer.Ordinal);
        IReadOnlyList<string> active = isAll
            ? new[] { McpToolsetProfiles.All }
            : toolsets!;
        IReadOnlyList<string> omitted = isAll
            ? Array.Empty<string>()
            : McpToolsetProfiles.SelectableProfiles
                .Where(p => !active.Contains(p, StringComparer.Ordinal))
                .ToArray();
        return new McpCatalogRuntimeStatus(
            progressiveDiscovery,
            active,
            omitted,
            executionEnabled,
            discussionEnabled,
            notesWriteEnabled,
            portfolioWriteEnabled,
            chartExportEnabled,
            drawingsWriteEnabled) { WatchlistWriteEnabled = watchlistWriteEnabled, LiveChartControlEnabled = liveChartControlEnabled };
    }
}
