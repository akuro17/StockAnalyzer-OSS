using StockAnalyzer.Core.Models.Settings;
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
                "sa_evaluate_pair_risks"),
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

    private static IReadOnlySet<string> Set(params string[] names) => new HashSet<string>(names, StringComparer.Ordinal);
}
