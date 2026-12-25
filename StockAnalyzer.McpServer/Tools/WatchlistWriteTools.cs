using System.Text.Json;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.McpServer.Tools;

internal sealed class WatchlistWriteTool(WatchlistOperation operation, IWatchlistExternalWriteService service)
    : IWatchlistWriteTool, IMcpStagedResultTool
{
    internal const string Create = "sa_create_watchlist";
    internal const string Add = "sa_add_watchlist_items";
    internal const string Remove = "sa_remove_watchlist_items";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public string Name => operation switch { WatchlistOperation.Create => Create, WatchlistOperation.Add => Add, _ => Remove };
    public bool IsHeavy => true;
    public bool IsReadOnly => false;
    public bool IsDestructive => operation == WatchlistOperation.Remove;
    public string Description => (operation switch
    {
        WatchlistOperation.Create => "Create an ordinary watchlist with optional initial members. Same name returns nameConflict unless reuse is explicit.",
        WatchlistOperation.Add => "Append members to one ordinary watchlist by ID or unique name, skipping duplicates.",
        _ => "Remove members from one ordinary watchlist, skipping missing members. Even removal needs a verified master for unregisteredMemberCountAfter or returns DATA_UNAVAILABLE."
    }) + " Preview the saved snapshot with dryRun. Close the GUI for live writes. Check outcome and committed before assuming success.";
    public string CompactUsageHint => "Use itemsMode=\"summaryOnly\" or \"errorsOnly\". On outer sa_invoke_action set responseFormat: \"text-only\".";
    public string TimeoutHint => "Close the GUI. Check sa_list_ticker_groups and sa_list_tickers before retrying.";
    public string ExampleArgumentsJson => """{"name":"Tech","tickers":["AAPL"],"dryRun":true}""";

    public string InputSchemaJson { get; } = BuildSchema(operation);

    private static string BuildSchema(WatchlistOperation op)
    {
        bool create = op == WatchlistOperation.Create;
        var schema = ToolSchema.Object().String("name", $"Trimmed name, 1..{WatchlistProfile.MaximumNameLength} characters. Do not combine with watchlistId.", create);
        if (create)
            schema.String("color", "#AARRGGBB, default gray for new lists.")
                .String("onNameConflict", "Default fail. Reuse only one matching list.", allowedValues: ["fail", "reuse"]);
        else
            schema.String("watchlistId", "Hyphenated group GUID instead of name.");
        if (op != WatchlistOperation.Remove)
            schema.Boolean("allowUnregistered", "Allow unknown symbols. Default false.");
        return schema.StringArray("tickers", "Input symbols in order.", !create, create ? 0 : 1)
            .Boolean("dryRun", "Preview without saving. Default false.")
            .String("mode", "Default atomic.", allowedValues: ["atomic", "bestEffort"])
            .String("itemsMode", "Detail projection. Default all. Counts always cover all inputs.",
                allowedValues: ["all", "errorsOnly", "summaryOnly"]).Build();
    }

    private WatchlistRequest Parse(JsonElement args)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in args.EnumerateObject())
            if (!keys.Add(p.Name) || p.Value.ValueKind == JsonValueKind.Null)
                throw new ToolException(ToolErrorCodes.InvalidArgument, "Null or repeated argument.");

        string? name = ToolArgs.String(args, "name")?.Trim();
        string? idText = ToolArgs.String(args, "watchlistId");
        if ((name == null) == (idText == null) || name is { Length: 0 or > WatchlistProfile.MaximumNameLength } || name?.Any(char.IsControl) == true)
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Specify exactly one valid name or watchlistId.");
        Guid? id = null;
        if (idText != null)
        {
            if (idText.Length != 36 || !Guid.TryParseExact(idText, "D", out var value) || value == Guid.Empty)
                throw new ToolException(ToolErrorCodes.InvalidArgument, "Invalid watchlistId.");
            id = value;
        }
        IndicatorColor? color = null;
        if (args.TryGetProperty("color", out var colorJson))
        {
            if (!WatchlistWorkspaceStore.ValidColor(colorJson.GetString(), false))
                throw new ToolException(ToolErrorCodes.InvalidArgument, "Expected #AARRGGBB.");
            color = colorJson.Deserialize<IndicatorColor>();
        }
        string[] tickers = args.TryGetProperty("tickers", out var input)
            ? input.EnumerateArray().Select(s => s.GetString() ?? throw new ToolException(
                ToolErrorCodes.InvalidArgument, "Each ticker must be a string.")).ToArray() : [];
        if (operation != WatchlistOperation.Create && tickers.Length == 0)
            throw new ToolException(ToolErrorCodes.InvalidArgument, "At least one ticker is required.");
        return new(operation, name, id, color, tickers, ToolArgs.String(args, "onNameConflict") == "reuse",
            ToolArgs.Boolean(args, "allowUnregistered") ?? false, ToolArgs.Boolean(args, "dryRun") ?? false,
            ToolArgs.String(args, "mode") != "bestEffort", ToolArgs.String(args, "itemsMode") ?? "all");
    }

    public Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Watchlist writes require staged response admission.");

    public async Task<StagedToolResult> PrepareResultAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        var request = Parse(arguments);
        PreparedWatchlistWrite? pending = null;
        try
        {
            var prepared = pending = await service.PrepareAsync(request, cancellationToken).ConfigureAwait(false);
            string json = JsonSerializer.Serialize(prepared.Result, JsonOptions);
            if (!prepared.Result.Committed) return new(json);
            pending = null;
            return new(json, (format, token) =>
            {
                using (prepared)
                {
                    try { return prepared.Complete(() => format(json), token); }
                    catch (Exception ex) when (StorageFailure(ex)) { throw Map(ex); }
                }
            });
        }
        catch (Exception ex) when (StorageFailure(ex)) { throw Map(ex); }
        finally { pending?.Dispose(); }
    }

    private static bool StorageFailure(Exception ex) => ex is WatchlistFailureException or DataUnavailableException
        or IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException
        or InvalidOperationException or FormatException or OverflowException or NotSupportedException;

    private static ToolException Map(Exception ex) => ex switch
    {
        OverflowException => new(ToolErrorCodes.LimitExceeded, "Workspace size exceeds supported limits."),
        WatchlistFailureException error => error.Reason switch
        {
            WatchlistFailure.InvalidArgument => new(ToolErrorCodes.InvalidArgument, "Target must be an ordinary watchlist."),
            WatchlistFailure.Conflict => new(ToolErrorCodes.Conflict, "Ambiguous name or conflicting color."),
            WatchlistFailure.GroupNotFound => new(ToolErrorCodes.GroupNotFound, "Watchlist not found."),
            WatchlistFailure.Busy => new(ToolErrorCodes.ServerBusy, "Workspace busy or snapshot changed.", hint: WorkspaceWriteLease.BusyHint),
            WatchlistFailure.Uninitialized => new(ToolErrorCodes.DataUnavailable, "Workspace lease missing.", hint: WorkspaceWriteLease.InitHint),
            WatchlistFailure.UnknownOutcome => new(ToolErrorCodes.DataUnavailable, "Unknown commit outcome.", hint: "Read back membership before retrying."),
            _ => new(ToolErrorCodes.DataUnavailable, "Workspace replacement failed.")
        },
        _ => new(ToolErrorCodes.DataUnavailable, "Workspace or verified master unavailable.")
    };
}
