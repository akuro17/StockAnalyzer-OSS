using System.Buffers;
using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Analysis.Sankey;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_render_sankey_image: renders a headless SkiaSharp PNG Sankey diagram from explicit node/link/weight data.
/// Read-only, stateless, no GUI or Avalonia dependency.
/// </summary>
internal sealed class RenderSankeyImageTool : IMcpImageTool
{
    public const string ToolName = "sa_render_sankey_image";
    public const string WarningDuplicateLinksSummed = "DUPLICATE_LINKS_SUMMED";
    public const string WarningColorOverridesIgnoredInAiStyle = "COLOR_OVERRIDES_IGNORED_IN_AI_STYLE";

    private const string NodesArgument = "nodes";
    private const string LinksArgument = "links";
    private const string MeasureArgument = "measure";
    private const string DuplicateLinkPolicyArgument = "duplicateLinkPolicy";
    private const string StyleArgument = "style";
    private const string ThemeModeArgument = "themeMode";
    private const string BackgroundArgument = "background";
    private const string IncludeHeaderArgument = "includeHeader";
    private const string TitleArgument = "title";
    private const string WidthArgument = "width";
    private const string HeightArgument = "height";
    private const string AspectRatioArgument = "aspectRatioPer100";
    private const string ShowValuesArgument = "showValues";
    private const string IncludeCoordinatesArgument = "includeCoordinates";
    private const string NodeWidthPxArgument = "nodeWidthPx";
    private const string NodePaddingPxArgument = "nodePaddingPx";
    private const string MinVisibleBandWidthPxArgument = "minVisibleBandWidthPx";
    private const string LinkColorModeArgument = "linkColorMode";

    private const string PolicyReject = "reject";
    private const string PolicySum = "sum";
    private const string PolicyKeep = "keep";

    private const string LinkColorSource = "source";
    private const string LinkColorTarget = "target";
    private const string LinkColorNeutral = "neutral";

    private const double MinNodeWidthPx = 4.0;
    private const double MaxNodeWidthPx = 64.0;
    private const double MinNodePaddingPx = 0.0;
    private const double MaxNodePaddingPx = 64.0;
    private const double MinVisibleBandWidthMinPx = 0.0;
    private const double MinVisibleBandWidthMaxPx = 8.0;

    private static readonly string[] DuplicateLinkPolicies = { PolicyReject, PolicySum, PolicyKeep };
    private static readonly string[] Styles = { AiChartImageStyle.Name, ChartRenderProfile.UserSettingsStyleName };
    private static readonly string[] ThemeModes = { ChartImageToolSupport.ThemeModeCurrent, ChartImageToolSupport.ThemeModeDark, ChartImageToolSupport.ThemeModeLight };
    private static readonly string[] Backgrounds = { ChartImageToolSupport.BackgroundWhite, ChartImageToolSupport.BackgroundLightGray, ChartImageToolSupport.BackgroundTransparent };
    private static readonly string[] LinkColorModes = { LinkColorSource, LinkColorTarget, LinkColorNeutral };

    private readonly McpLimits _limits;
    private readonly IReadOnlyChartAppearanceSource _appearanceSource;

    public RenderSankeyImageTool(McpLimits limits, IReadOnlyChartAppearanceSource appearanceSource)
    {
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _appearanceSource = appearanceSource ?? throw new ArgumentNullException(nameof(appearanceSource));
    }

    public string Name => ToolName;

    public string Description =>
        $"Renders a Sankey flow diagram as a lossless inline PNG ({AiChartImageStyle.Name} or {ChartRenderProfile.UserSettingsStyleName}) with full Unicode/CJK labels, strict DAG/flow validation, and optional node/link coordinates. Read-only. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => true;

    public string? OutputSchemaJson => null;

    public string? CompactUsageHint => "Pass includeCoordinates: false, smaller width/height, or fewer nodes/links.";

    public string? ExampleArgumentsJson =>
        "{\"nodes\":[{\"id\":\"rev\",\"label\":\"Revenue\"},{\"id\":\"cogs\",\"label\":\"COGS\"},{\"id\":\"gp\",\"label\":\"Gross Profit\"}],\"links\":[{\"source\":\"rev\",\"target\":\"cogs\",\"value\":600},{\"source\":\"rev\",\"target\":\"gp\",\"value\":400}]}";

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["edges"] = "Use 'links' (array of {source, target, value}) instead of 'edges'.",
        ["weight"] = "Use 'value' on each link object instead of 'weight'.",
    };

    public string InputSchemaJson
    {
        get
        {
            ToolSchema nodeSchema = ToolSchema.Object()
                .String("id", "Unique node identifier (1..128 chars, no leading/trailing whitespace).", required: true)
                .String("label", "Optional display label (Unicode/CJK allowed, <=128 chars; defaults to id).")
                .String("color", "Optional hex color (#RRGGBB or #AARRGGBB, alpha != 0). Ignored with warning in AiRecognitionV1.");

            ToolSchema linkSchema = ToolSchema.Object()
                .String("source", "Source node id.", required: true)
                .String("target", "Target node id (must differ from source).", required: true)
                .Number("value", "Positive flow weight (<=1e12, step 1e-6).", required: true)
                .String("color", "Optional hex color (#RRGGBB or #AARRGGBB, alpha != 0). Ignored with warning in AiRecognitionV1.");

            ToolSchema measureSchema = ToolSchema.Object()
                .String("kind", "Measure category.", allowedValues: Enum.GetNames<SankeyMeasureKind>())
                .String("unit", "Unit code (1..128 chars, default 'unit').")
                .String("provenance", "Data provenance.", allowedValues: Enum.GetNames<SankeyProvenance>())
                .String("definitionId", "Measure definition id (1..128 chars, default 'mcp_manual_v1').");

            return ToolSchema.Object()
                .ObjectArray(NodesArgument, $"Unique nodes (2..{SankeyConstants.MaxNodes}); every node must appear in at least one link.", nodeSchema, required: true, minItems: 2)
                .ObjectArray(LinksArgument, $"Directed positive-weight links (1..{SankeyConstants.MaxEdges}).", linkSchema, required: true, minItems: 1)
                .NestedObject(MeasureArgument, "Optional flow unit and provenance metadata.", measureSchema)
                .String(DuplicateLinkPolicyArgument, "How to handle duplicate (source, target) pairs. Default 'reject'.", allowedValues: DuplicateLinkPolicies)
                .String(StyleArgument, $"Render style. Default '{AiChartImageStyle.Name}'.", allowedValues: Styles)
                .String(ThemeModeArgument, $"Theme mode for '{ChartRenderProfile.UserSettingsStyleName}' only (mutually exclusive with opaque background).", allowedValues: ThemeModes)
                .String(BackgroundArgument, $"Background mode ('Transparent' requires '{ChartRenderProfile.UserSettingsStyleName}').", allowedValues: Backgrounds)
                .Boolean(IncludeHeaderArgument, $"Show 52px header band ('{ChartRenderProfile.UserSettingsStyleName}' only; default true there, false in '{AiChartImageStyle.Name}').")
                .String(TitleArgument, "Optional header title (<=128 chars; allowed only when effective includeHeader is true).")
                .Integer(WidthArgument, $"Image width in pixels (default {_limits.DefaultChartImageWidth}).", defaultValue: _limits.DefaultChartImageWidth, minimum: AiChartImageStyle.MinImageWidthPx, maximum: _limits.MaxChartImageWidth)
                .Integer(HeightArgument, $"Image height in pixels (default {_limits.DefaultChartImageHeight}).", defaultValue: _limits.DefaultChartImageHeight, minimum: AiChartImageStyle.MinImageHeightPx, maximum: _limits.MaxChartImageHeight)
                .Number(AspectRatioArgument, "Optional Width 100 : Height R aspect ratio (specify exactly one of width or height).")
                .Boolean(ShowValuesArgument, "Append formatted node capacities to labels. Default true.")
                .Boolean(IncludeCoordinatesArgument, "Include nodes/links layout coordinates in JSON. Default false.")
                .Number(NodeWidthPxArgument, "Node rectangle width in px (default 20, range 4..64).", minimum: (decimal)MinNodeWidthPx, maximum: (decimal)MaxNodeWidthPx)
                .Number(NodePaddingPxArgument, "Vertical gap between nodes in the same layer in px (default 8, range 0..64).", minimum: (decimal)MinNodePaddingPx, maximum: (decimal)MaxNodePaddingPx)
                .Number(MinVisibleBandWidthPxArgument, "Minimum visual thickness for micro-flow bands clamped inside node bounds (default 1, range 0..8).", minimum: (decimal)MinVisibleBandWidthMinPx, maximum: (decimal)MinVisibleBandWidthMaxPx)
                .String(LinkColorModeArgument, "Default ribbon color mode when no link color override applies. Default 'source'.", allowedValues: LinkColorModes)
                .Build();
        }
    }

    public async Task<ToolImageResult> InvokeImageAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // 2. Dimensions via ChartImageSizeResolver
        long? widthArg = ToolArgs.Integer(arguments, WidthArgument);
        long? heightArg = ToolArgs.Integer(arguments, HeightArgument);
        decimal? aspectRatio = ToolArgs.Decimal(arguments, AspectRatioArgument);
        (int widthPx, int heightPx) = ChartImageSizeResolver.Resolve(
            widthArg,
            heightArg,
            aspectRatio,
            _limits.DefaultChartImageWidth,
            AiChartImageStyle.MinImageWidthPx,
            _limits.MaxChartImageWidth,
            _limits.DefaultChartImageHeight,
            AiChartImageStyle.MinImageHeightPx,
            _limits.MaxChartImageHeight,
            WidthArgument,
            HeightArgument,
            AspectRatioArgument);

        // 3. Style compatibility matrix (1:1 with ChartImageToolSupport.cs:180-267)
        string styleRaw = ToolArgs.String(arguments, StyleArgument) ?? AiChartImageStyle.Name;
        bool isUserSettings = string.Equals(styleRaw, ChartRenderProfile.UserSettingsStyleName, StringComparison.Ordinal);
        string? themeModeRaw = ToolArgs.String(arguments, ThemeModeArgument);
        string? backgroundRaw = ToolArgs.String(arguments, BackgroundArgument);
        bool? includeHeaderArg = ToolArgs.Boolean(arguments, IncludeHeaderArgument);
        string? title = ToolArgs.String(arguments, TitleArgument);

        AiChartBackground? explicitBackground = ChartImageToolSupport.ParseBackground(backgroundRaw, isUserSettings);
        (ChartAppearanceThemeRequest themeRequest, bool effectiveIncludeHeader) = ChartImageToolSupport.ResolveStyleOptions(
            isUserSettings,
            backgroundRaw,
            themeModeRaw,
            includeHeaderArg,
            preset: null);

        if (!string.IsNullOrEmpty(title))
        {
            if (!effectiveIncludeHeader)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{TitleArgument}' is only allowed when effective '{IncludeHeaderArgument}' is true.",
                    TitleArgument,
                    isUserSettings
                        ? $"Set '{IncludeHeaderArgument}' to true or omit '{TitleArgument}'."
                        : $"Set '{StyleArgument}' to '{ChartRenderProfile.UserSettingsStyleName}' (with '{IncludeHeaderArgument}' true), or omit '{TitleArgument}'.");
            }

            if (title.Length > SankeyConstants.MaxMetadataLength)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{TitleArgument}' must be at most {SankeyConstants.MaxMetadataLength} characters.",
                    TitleArgument);
            }
        }

        // Numeric / enum options
        string duplicatePolicy = ToolArgs.String(arguments, DuplicateLinkPolicyArgument) ?? PolicyReject;
        bool showValues = ToolArgs.Boolean(arguments, ShowValuesArgument) ?? true;
        bool includeCoordinates = ToolArgs.Boolean(arguments, IncludeCoordinatesArgument) ?? false;
        double nodeWidthPx = ReadBoundedDouble(arguments, NodeWidthPxArgument, SankeyConstants.NodeWidthDip, MinNodeWidthPx, MaxNodeWidthPx);
        double nodePaddingPx = ReadBoundedDouble(arguments, NodePaddingPxArgument, SankeyConstants.LayerNodeSpacingDip, MinNodePaddingPx, MaxNodePaddingPx);
        double minVisibleBandWidthPx = ReadBoundedDouble(arguments, MinVisibleBandWidthPxArgument, SankeyConstants.MinVisibleBandWidthDip, MinVisibleBandWidthMinPx, MinVisibleBandWidthMaxPx);
        SankeyLinkColorMode linkColorMode = (ToolArgs.String(arguments, LinkColorModeArgument) ?? LinkColorSource) switch
        {
            LinkColorTarget => SankeyLinkColorMode.Target,
            LinkColorNeutral => SankeyLinkColorMode.Neutral,
            _ => SankeyLinkColorMode.Source,
        };

        SankeyMeasure measure = ParseMeasure(arguments);

        var warnings = new List<string>();
        bool hasAnyColorOverride = false;

        // 4-5. Parse & validate nodes
        JsonElement nodesEl = arguments.GetProperty(NodesArgument);
        int rawNodeCount = nodesEl.GetArrayLength();
        if (rawNodeCount < 2)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{NodesArgument}' must contain at least 2 nodes.",
                NodesArgument);
        }

        if (rawNodeCount > SankeyConstants.MaxNodes)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"'{NodesArgument}' count ({rawNodeCount}) exceeds the limit {SankeyConstants.MaxNodes}.",
                NodesArgument);
        }

        var parsedNodes = new ParsedNode[rawNodeCount];
        var nodeIndexById = new Dictionary<string, int>(rawNodeCount, StringComparer.Ordinal);
        int nodeIdxCounter = 0;
        foreach (JsonElement nodeEl in nodesEl.EnumerateArray())
        {
            string id = ToolArgs.String(nodeEl, "id") ?? string.Empty;
            string path = $"{NodesArgument}[{nodeIdxCounter}].id";
            if (id.Length == 0 || id.Length > SankeyConstants.MaxMetadataLength || !string.Equals(id, id.Trim(), StringComparison.Ordinal))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{path}' must be 1..{SankeyConstants.MaxMetadataLength} characters with no leading or trailing whitespace.",
                    path);
            }

            if (!nodeIndexById.TryAdd(id, nodeIdxCounter))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Duplicate node id '{id}' at '{path}'.",
                    path);
            }

            string? labelRaw = ToolArgs.String(nodeEl, "label");
            if (labelRaw is not null && labelRaw.Length > SankeyConstants.MaxMetadataLength)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{NodesArgument}[{nodeIdxCounter}].label' must be at most {SankeyConstants.MaxMetadataLength} characters.",
                    $"{NodesArgument}[{nodeIdxCounter}].label");
            }

            string effectiveLabel = string.IsNullOrEmpty(labelRaw) ? id : labelRaw;
            uint? parsedColor = null;
            if (ToolArgs.HasNonNullProperty(nodeEl, "color", out JsonElement colorEl))
            {
                string colorPath = $"{NodesArgument}[{nodeIdxCounter}].color";
                string validatedHex = ChartImageToolSupport.ValidateHexColor(colorEl.GetString(), colorPath);
                parsedColor = ParseValidatedColorArgb(validatedHex, colorPath);
                hasAnyColorOverride = true;
            }

            parsedNodes[nodeIdxCounter] = new ParsedNode(id, effectiveLabel, parsedColor);
            nodeIdxCounter++;
        }

        // 6-7. Parse & validate links
        JsonElement linksEl = arguments.GetProperty(LinksArgument);
        int rawLinkCount = linksEl.GetArrayLength();
        if (rawLinkCount < 1)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{LinksArgument}' must contain at least 1 link.",
                LinksArgument);
        }

        if (rawLinkCount > SankeyConstants.MaxEdges)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"'{LinksArgument}' count ({rawLinkCount}) exceeds the limit {SankeyConstants.MaxEdges}.",
                LinksArgument);
        }

        var effectiveLinks = new List<MutableLink>(rawLinkCount);
        var duplicateIndexByPair = new Dictionary<(int Src, int Tgt), int>();
        bool summedAnyDuplicate = false;

        int linkIdxCounter = 0;
        foreach (JsonElement linkEl in linksEl.EnumerateArray())
        {
            string linkPath = $"{LinksArgument}[{linkIdxCounter}]";
            string srcId = ToolArgs.String(linkEl, "source") ?? string.Empty;
            string tgtId = ToolArgs.String(linkEl, "target") ?? string.Empty;

            if (!nodeIndexById.TryGetValue(srcId, out int srcIdx))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Unknown source node '{srcId}' at '{linkPath}.source'.",
                    $"{linkPath}.source");
            }

            if (!nodeIndexById.TryGetValue(tgtId, out int tgtIdx))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Unknown target node '{tgtId}' at '{linkPath}.target'.",
                    $"{linkPath}.target");
            }

            if (srcIdx == tgtIdx)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Self-loop on node '{srcId}' is not allowed at '{linkPath}'.",
                    linkPath);
            }

            decimal value = ReadLinkValue(linkEl, $"{linkPath}.value");
            uint? linkColor = null;
            if (ToolArgs.HasNonNullProperty(linkEl, "color", out JsonElement lColorEl))
            {
                string colorPath = $"{linkPath}.color";
                string validatedHex = ChartImageToolSupport.ValidateHexColor(lColorEl.GetString(), colorPath);
                linkColor = ParseValidatedColorArgb(validatedHex, colorPath);
                hasAnyColorOverride = true;
            }

            // 8. duplicateLinkPolicy resolution
            var key = (srcIdx, tgtIdx);
            if (!string.Equals(duplicatePolicy, PolicyKeep, StringComparison.Ordinal) &&
                duplicateIndexByPair.TryGetValue(key, out int existingIdx))
            {
                if (string.Equals(duplicatePolicy, PolicyReject, StringComparison.Ordinal))
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Duplicate link ({srcId} -> {tgtId}) at '{linkPath}'. Set '{DuplicateLinkPolicyArgument}' to '{PolicySum}' or '{PolicyKeep}'.",
                        DuplicateLinkPolicyArgument);
                }

                // PolicySum: checked decimal sum + first non-null color wins
                MutableLink acc = effectiveLinks[existingIdx];
                decimal combined;
                try
                {
                    combined = checked(acc.Value + value);
                }
                catch (OverflowException)
                {
                    throw new ToolException(
                        ToolErrorCodes.LimitExceeded,
                        $"Summed link weight for ({srcId} -> {tgtId}) overflows decimal precision.",
                        $"{linkPath}.value");
                }

                if (combined > SankeyConstants.MaxWeight)
                {
                    throw new ToolException(
                        ToolErrorCodes.LimitExceeded,
                        $"Summed link weight ({combined}) for ({srcId} -> {tgtId}) exceeds the limit {SankeyConstants.MaxWeight}.",
                        $"{linkPath}.value");
                }

                acc.Value = combined;
                acc.ColorArgb ??= linkColor;
                effectiveLinks[existingIdx] = acc;
                summedAnyDuplicate = true;
            }
            else
            {
                duplicateIndexByPair.TryAdd(key, effectiveLinks.Count);
                effectiveLinks.Add(new MutableLink(srcIdx, tgtIdx, value, linkColor));
            }

            linkIdxCounter++;
        }

        if (summedAnyDuplicate)
        {
            warnings.Add(WarningDuplicateLinksSummed);
        }

        // 9. Isolated node check (Gap 3 / D-04): reject ANY node appearing in neither source nor target of any effective link.
        var hasIncidentLink = new bool[parsedNodes.Length];
        for (int i = 0; i < effectiveLinks.Count; i++)
        {
            hasIncidentLink[effectiveLinks[i].SrcIdx] = true;
            hasIncidentLink[effectiveLinks[i].TgtIdx] = true;
        }

        for (int i = 0; i < parsedNodes.Length; i++)
        {
            if (!hasIncidentLink[i])
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Isolated node '{parsedNodes[i].Id}' does not appear in any link source or target.",
                    NodesArgument);
            }
        }

        // 10. Resolve style profile (read appearance settings ONLY for UserSettings)
        ChartRenderProfile profile;
        if (isUserSettings)
        {
            ChartAppearanceSnapshot snapshot = await _appearanceSource
                .LoadSnapshotAsync(themeRequest, cancellationToken)
                .ConfigureAwait(false);
            foreach (string w in snapshot.Warnings)
            {
                AddWarningOnce(warnings, w);
            }

            profile = ChartRenderProfile.CreateUserSettings(
                snapshot,
                _limits.ChartImageFontFamily,
                effectiveIncludeHeader,
                explicitBackground ?? AiChartBackground.White);
        }
        else
        {
            if (hasAnyColorOverride)
            {
                AddWarningOnce(warnings, WarningColorOverridesIgnoredInAiStyle);
            }

            profile = ChartRenderProfile.CreateAiRecognitionV1(explicitBackground ?? AiChartBackground.White);
        }

        using (profile)
        {
            bool isDark = profile.Palette.IsDark;

            // Dense ID mapping (eliminates SankeySkipLinkRouter.cs:273 overflow for MCP calls)
            var rawNodes = new SankeyNode[parsedNodes.Length];
            var metaByNodeId = new Dictionary<int, SankeyNodeMeta>(parsedNodes.Length);
            for (int i = 0; i < parsedNodes.Length; i++)
            {
                rawNodes[i] = new SankeyNode(i);
                uint defaultArgb = ToArgb(ChartColorPalette.Get(i, isDark));
                uint resolvedArgb = isUserSettings ? (parsedNodes[i].ColorArgb ?? defaultArgb) : defaultArgb;
                metaByNodeId[i] = new SankeyNodeMeta(parsedNodes[i].Id, parsedNodes[i].Label, resolvedArgb);
            }

            var rawEdges = new SankeyEdge[effectiveLinks.Count];
            Dictionary<int, uint>? edgeColors = null;
            for (int j = 0; j < effectiveLinks.Count; j++)
            {
                MutableLink ml = effectiveLinks[j];
                rawEdges[j] = new SankeyEdge(j, ml.SrcIdx, ml.TgtIdx, ml.Value);
                if (isUserSettings && ml.ColorArgb is { } explicitLinkColor)
                {
                    edgeColors ??= new Dictionary<int, uint>();
                    edgeColors[j] = explicitLinkColor;
                }
            }

            // 11. Route skip links (explicit LIMIT_EXCEEDED on BufferTooSmall — NEVER silent fallback!)
            SankeyNode[] routedNodesBuf = ArrayPool<SankeyNode>.Shared.Rent(SankeyConstants.MaxNodes);
            SankeyEdge[] routedEdgesBuf = ArrayPool<SankeyEdge>.Shared.Rent(SankeyConstants.MaxEdges);
            SankeyNodeValue[] analyzedNodesBuf = ArrayPool<SankeyNodeValue>.Shared.Rent(SankeyConstants.MaxNodes);
            SankeyEdgeValue[] analyzedEdgesBuf = ArrayPool<SankeyEdgeValue>.Shared.Rent(SankeyConstants.MaxEdges);

            try
            {
                SankeySkipLinkRouter.Route(
                    rawNodes,
                    rawEdges,
                    routedNodesBuf.AsSpan(0, SankeyConstants.MaxNodes),
                    routedEdgesBuf.AsSpan(0, SankeyConstants.MaxEdges),
                    out SankeyRoutingResult routing);

                if (routing.Status == SankeyRoutingStatus.BufferTooSmall)
                {
                    throw new ToolException(
                        ToolErrorCodes.LimitExceeded,
                        $"Skip-link dummy expansion exceeded the buffer limit (MaxNodes={SankeyConstants.MaxNodes}, MaxEdges={SankeyConstants.MaxEdges}). Reduce graph depth or skip-links.",
                        LinksArgument);
                }

                if (routing.Status == SankeyRoutingStatus.Cycle)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        "Sankey graph contains a directed cycle; only acyclic DAGs are supported.",
                        LinksArgument);
                }

                if (routing.Status != SankeyRoutingStatus.Success && routing.Status != SankeyRoutingStatus.NoSkipLinks)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Sankey skip-link routing failed with status '{routing.Status}'.",
                        LinksArgument);
                }

                // 12. Decompose DAG
                SankeyRunResult runResult;
                using (var decompWorkspace = new SankeyWorkspace())
                {
                    SankeyDecompositionEngine.Analyze(
                        routedNodesBuf.AsSpan(0, routing.NodeCount),
                        routedEdgesBuf.AsSpan(0, routing.EdgeCount),
                        in measure,
                        analyzedNodesBuf.AsSpan(0, routing.NodeCount),
                        analyzedEdgesBuf.AsSpan(0, routing.EdgeCount),
                        decompWorkspace,
                        out runResult);
                }

                if (runResult.Status != SankeyStatus.Success)
                {
                    string code = runResult.Error is SankeyError.LimitExceeded or SankeyError.NumericOverflow
                        ? ToolErrorCodes.LimitExceeded
                        : ToolErrorCodes.InvalidArgument;
                    throw new ToolException(
                        code,
                        $"Sankey decomposition failed: status={runResult.Status}, error={runResult.Error}, errorId={runResult.ErrorId}.");
                }

                var nodeValues = new SankeyNodeValue[runResult.NodeCount];
                Array.Copy(analyzedNodesBuf, nodeValues, runResult.NodeCount);
                var edgeValues = new SankeyEdgeValue[runResult.EdgeCount];
                Array.Copy(analyzedEdgesBuf, edgeValues, runResult.EdgeCount);

                // 13. Render PNG via Core headless SankeyImageRenderer
                var renderRequest = new SankeyImageRequest(
                    Nodes: nodeValues,
                    Edges: edgeValues,
                    NodeMetaById: metaByNodeId,
                    Options: new SankeyRenderOptions(
                        WidthPx: widthPx,
                        HeightPx: heightPx,
                        Title: title,
                        PreferredFontFamily: _limits.ChartImageFontFamily,
                        ShowValues: showValues,
                        LinkColorMode: linkColorMode,
                        NodeWidthPx: nodeWidthPx,
                        NodePaddingPx: nodePaddingPx,
                        MinVisibleBandWidthPx: minVisibleBandWidthPx,
                        IncludeCoordinates: includeCoordinates),
                    LayerCount: runResult.LayerCount,
                    DummyNodeCount: routing.DummyNodeCount,
                    EdgeColorArgbById: edgeColors);

                SankeyImageResult rendered;
                try
                {
                    rendered = SankeyImageRenderer.Render(in renderRequest, profile, cancellationToken);
                }
                catch (SankeyRenderException ex)
                {
                    string errorCode = ex.Error is SankeyLayoutError.InvalidViewport or SankeyLayoutError.InsufficientViewport
                        || ex.Status == SankeyLayoutStatus.NoPositiveFlow
                        ? ToolErrorCodes.InvalidArgument
                        : ToolErrorCodes.InternalError;
                    throw new ToolException(errorCode, ex.Message);
                }

                foreach (string rw in rendered.Warnings)
                {
                    AddWarningOnce(warnings, rw);
                }

                string backgroundLabel = ResolveBackgroundLabel(
                    isUserSettings ? explicitBackground : (explicitBackground ?? AiChartBackground.White),
                    profile.Palette);
                string json = ToolJson.Build(writer =>
                {
                    writer.WriteStartObject();
                    writer.WriteString("style", profile.StyleName);
                    writer.WriteString("mimeType", IMcpImageTool.PngMimeType);
                    writer.WriteNumber("widthPx", rendered.WidthPx);
                    writer.WriteNumber("heightPx", rendered.HeightPx);
                    writer.WriteString("background", backgroundLabel);

                    writer.WriteStartObject("measure");
                    writer.WriteString("kind", measure.Kind.ToString());
                    writer.WriteString("unit", measure.UnitCode);
                    writer.WriteString("provenance", measure.Provenance.ToString());
                    writer.WriteString("definitionId", measure.DefinitionId);
                    writer.WriteEndObject();

                    writer.WriteNumber("nodeCount", rendered.NodeCount);
                    writer.WriteNumber("linkCount", rendered.LinkCount);
                    writer.WriteNumber("layerCount", rendered.LayerCount);
                    writer.WriteNumber("dummyNodeCount", rendered.DummyNodeCount);
                    writer.WriteNumber("clampedBandCount", rendered.ClampedBandCount);
                    writer.WriteNumber("omittedLabelCount", rendered.OmittedLabelCount);
                    writer.WriteNumber("totalSourceFlow", rendered.TotalSourceFlow);
                    writer.WriteNumber("totalSinkFlow", rendered.TotalSinkFlow);
                    ToolJson.WriteStringArray(writer, "warnings", warnings);

                    if (includeCoordinates)
                    {
                        writer.WriteStartArray("nodes");
                        foreach (SankeyRenderedNode n in rendered.RenderedNodes)
                        {
                            writer.WriteStartObject();
                            writer.WriteString("id", n.Id);
                            writer.WriteString("label", n.Label);
                            writer.WriteNumber("layer", n.Layer);
                            writer.WriteNumber("order", n.Order);
                            writer.WriteNumber("incoming", n.Incoming);
                            writer.WriteNumber("outgoing", n.Outgoing);
                            writer.WriteNumber("capacity", n.Capacity);
                            writer.WriteNumber("balance", n.Balance);
                            writer.WriteNumber("x0", n.X0);
                            writer.WriteNumber("y0", n.Y0);
                            writer.WriteNumber("x1", n.X1);
                            writer.WriteNumber("y1", n.Y1);
                            writer.WriteString("colorHex", n.ColorHex);
                            writer.WriteEndObject();
                        }

                        writer.WriteEndArray();

                        writer.WriteStartArray("links");
                        foreach (SankeyRenderedLink l in rendered.RenderedLinks)
                        {
                            writer.WriteStartObject();
                            writer.WriteString("source", l.Source);
                            writer.WriteString("target", l.Target);
                            writer.WriteNumber("value", l.Value);
                            writer.WriteNumber("widthPx", l.WidthPx);
                            writer.WriteString("colorHex", l.ColorHex);
                            writer.WriteEndObject();
                        }

                        writer.WriteEndArray();
                    }

                    writer.WriteEndObject();
                });

                return new ToolImageResult(json, rendered.Png);
            }
            finally
            {
                ArrayPool<SankeyNode>.Shared.Return(routedNodesBuf);
                ArrayPool<SankeyEdge>.Shared.Return(routedEdgesBuf);
                ArrayPool<SankeyNodeValue>.Shared.Return(analyzedNodesBuf);
                ArrayPool<SankeyEdgeValue>.Shared.Return(analyzedEdgesBuf);
            }
        }
    }

    private static SankeyMeasure ParseMeasure(JsonElement arguments)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, MeasureArgument, out JsonElement m))
        {
            return new SankeyMeasure(SankeyMeasureKind.Amount, "unit", SankeyProvenance.Observed, "mcp_manual_v1");
        }

        SankeyMeasureKind kind = ToolArgs.String(m, "kind") is { } k ? Enum.Parse<SankeyMeasureKind>(k) : SankeyMeasureKind.Amount;
        string unit = ToolArgs.String(m, "unit") ?? "unit";
        if (unit.Length == 0 || unit.Length > SankeyConstants.MaxMetadataLength)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{MeasureArgument}.unit' must be 1..{SankeyConstants.MaxMetadataLength} characters.",
                $"{MeasureArgument}.unit");
        }

        SankeyProvenance provenance = ToolArgs.String(m, "provenance") is { } p ? Enum.Parse<SankeyProvenance>(p) : SankeyProvenance.Observed;
        string definitionId = ToolArgs.String(m, "definitionId") ?? "mcp_manual_v1";
        if (definitionId.Length == 0 || definitionId.Length > SankeyConstants.MaxMetadataLength)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{MeasureArgument}.definitionId' must be 1..{SankeyConstants.MaxMetadataLength} characters.",
                $"{MeasureArgument}.definitionId");
        }

        return new SankeyMeasure(kind, unit, provenance, definitionId);
    }

    private static decimal ReadLinkValue(JsonElement linkEl, string path)
    {
        JsonElement valEl = linkEl.GetProperty("value");
        if (!valEl.TryGetDecimal(out decimal value))
        {
            // Numbers beyond decimal range are either <= 0 or exceed MaxWeight.
            if (valEl.TryGetDouble(out double d) && double.IsFinite(d))
            {
                if (d <= 0.0)
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{path}' must be greater than 0.", path);
                }

                if (d > (double)SankeyConstants.MaxWeight)
                {
                    throw new ToolException(ToolErrorCodes.LimitExceeded, $"'{path}' exceeds the limit {SankeyConstants.MaxWeight}.", path);
                }
            }

            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{path}' must be a valid decimal number.", path);
        }

        if (value <= 0m)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{path}' must be greater than 0.", path);
        }

        if (value > SankeyConstants.MaxWeight)
        {
            throw new ToolException(ToolErrorCodes.LimitExceeded, $"'{path}' ({value}) exceeds the limit {SankeyConstants.MaxWeight}.", path);
        }

        if (value % SankeyConstants.WeightQuantum != 0m)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{path}' ({value}) must be an integer multiple of {SankeyConstants.WeightQuantum}.",
                path);
        }

        return value;
    }

    private static double ReadBoundedDouble(JsonElement arguments, string name, double defaultValue, double min, double max)
    {
        double? value = ToolArgs.Number(arguments, name);
        if (value is null)
        {
            return defaultValue;
        }

        if (value.Value < min || value.Value > max)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{name}' ({value.Value}) must be between {min} and {max}.",
                name);
        }

        return value.Value;
    }

    private static string ResolveBackgroundLabel(AiChartBackground? explicitBackground, ChartRenderPalette palette)
    {
        if (explicitBackground is { } bg)
        {
            return bg.ToString();
        }

        if (palette.IsTransparentBackground)
        {
            return ChartImageToolSupport.BackgroundTransparent;
        }

        return palette.IsDark ? ChartImageToolSupport.ThemeModeDark : ChartImageToolSupport.ThemeModeLight;
    }

    private static uint ParseValidatedColorArgb(string validatedHex, string path)
    {
        if (!HexColorParser.TryParse(validatedHex, out IndicatorColor ic, out string errorReason))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{path}' is not a valid color: {errorReason}", path);
        }

        return ToArgb(ic);
    }

    private static uint ToArgb(IndicatorColor color)
        => ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    private static void AddWarningOnce(List<string> warnings, string code)
    {
        for (int i = 0; i < warnings.Count; i++)
        {
            if (string.Equals(warnings[i], code, StringComparison.Ordinal))
            {
                return;
            }
        }

        warnings.Add(code);
    }

    private readonly record struct ParsedNode(string Id, string Label, uint? ColorArgb);

    private struct MutableLink
    {
        public MutableLink(int srcIdx, int tgtIdx, decimal value, uint? colorArgb)
        {
            SrcIdx = srcIdx;
            TgtIdx = tgtIdx;
            Value = value;
            ColorArgb = colorArgb;
        }

        public int SrcIdx { get; }
        public int TgtIdx { get; }
        public decimal Value { get; set; }
        public uint? ColorArgb { get; set; }
    }
}
