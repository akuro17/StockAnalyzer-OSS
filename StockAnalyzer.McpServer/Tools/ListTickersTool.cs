using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_list_tickers: the available symbols, paged, optionally filtered and with a short stored-metadata summary.</summary>
internal sealed class ListTickersTool : IMcpTool
{
    private const string OffsetArgument = "offset";
    private const string LimitArgument = "limit";
    private const string SearchArgument = "searchQuery";
    private const string SummaryArgument = "includeMetadataSummary";
    private const string FieldsArgument = "fields";
    private const string GroupIdArgument = "groupId";

    private static readonly string[] AlwaysWrittenNames = { "symbol", "hasMetadata" };

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly ITickerGroupResolver _groupResolver;
    private readonly McpLimits _limits;
    private readonly ReadOnlyDataTree? _dataTree;

    public ListTickersTool(IReadOnlyStockAnalyzerGateway gateway, McpLimits limits)
        : this(gateway, new TickerGroupResolver(gateway, new FileReadOnlyWorkspaceSource(PathDiscovery.ResolveConfigPathWithoutCreating(LayoutConstants.DefaultWorkspaceFileName))), limits)
    {
    }

    public ListTickersTool(IReadOnlyStockAnalyzerGateway gateway, ITickerGroupResolver groupResolver, McpLimits limits, ReadOnlyDataTree? dataTree = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _groupResolver = groupResolver ?? throw new ArgumentNullException(nameof(groupResolver));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _dataTree = dataTree;
    }

    public string Name => "sa_list_tickers";

    public string Description =>
        $"Lists registered canonical ticker symbols (ascending), filtered optionally by searchQuery or groupId, with optional metadata summary (up to {_limits.MaxSymbolsPerMetadataCall} items) and {FieldsArgument}. Read-only. " +
        "For business summary, tag, reminder, or notes full-text search with snippets, use sa_search_tickers. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? CompactUsageHint => "Pass a smaller limit, omit includeMetadataSummary, or select fewer fields.";

    public string? ExampleArgumentsJson => "{\"limit\":20,\"searchQuery\":\"TOYOTA\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .Integer(OffsetArgument, "Count of matching tickers to skip.", defaultValue: 0, minimum: 0)
        .Integer(LimitArgument, $"Page size.", defaultValue: _limits.DefaultTickerPageSize, minimum: 1, maximum: _limits.MaxTickersPerPage)
        .String(SearchArgument, "Case-insensitive text that must occur in the symbol or the stored short name.")
        .Boolean(SummaryArgument, $"Add stored identity fields to each returned ticker. Max {_limits.MaxSymbolsPerMetadataCall} tickers per call.")
        .StringArray(FieldsArgument, $"Summary properties to include when {SummaryArgument} is true (camelCase names, for example shortName or sector); {string.Join(", ", AlwaysWrittenNames)} are always written. Default: all summary properties.", minItems: 1)
        .String(GroupIdArgument, "Group GUID from sa_list_ticker_groups; restricts to its members.")
        .Build();

    public string? OutputSchemaJson => OutputSchema;

    private static readonly string OutputSchema = BuildOutputSchema();

    private static string BuildOutputSchema()
    {
        var tickerItem = ToolSchema.Object()
            .String("symbol", "Ticker symbol (canonical form).", required: true)
            .Boolean("hasMetadata", "True when stored metadata exists.");

        foreach (string field in TickerMetadataJson.SummaryFields)
        {
            tickerItem.String(TickerMetadataJson.JsonName(field), $"Stored {field}.");
        }

        return ToolSchema.Object()
            .String("groupId", "Identifier of the ticker group.")
            .String("groupKind", "Kind of the ticker group.")
            .Integer("groupUnregisteredMemberCount", "Member count of unregistered tickers in the group.")
            .StringArray("groupUnknownRuleFields", "Backward-compatibility array; always [] because unknown fields in saved filters are rejected with INVALID_ARGUMENT.")
            .Integer("totalCount", "Total number of tickers matching the criteria.", required: true)
            .Integer("offset", "Paging offset applied.", required: true)
            .Integer("limit", "Page size limit applied.", required: true)
            .Integer("returnedCount", "Number of tickers returned in this page.", required: true)
            .Boolean("hasMore", "True when more tickers remain after this page.", required: true)
            .ObjectArray("tickers", "The matching tickers for this page.", tickerItem, required: true)
            .Build();
    }

    private static IReadOnlySet<string>? ReadFields(JsonElement arguments, bool includeSummary)
    {
        IReadOnlyList<string>? named = ToolArgs.StringArray(arguments, FieldsArgument);
        if (named is null)
        {
            return null;
        }

        if (!includeSummary)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{FieldsArgument}' selects summary metadata properties and requires '{SummaryArgument}' true.",
                FieldsArgument,
                $"Set {SummaryArgument} to true, or omit {FieldsArgument}.");
        }

        if (named.Count == 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{FieldsArgument}' must name at least one property, or be omitted.",
                FieldsArgument,
                $"Omit {FieldsArgument} for every summary property.");
        }

        var selected = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < named.Count; index++)
        {
            string name = named[index];
            if (TickerMetadataJson.SummaryFieldNames.Contains(name, StringComparer.Ordinal))
            {
                selected.Add(name);
            }
            else if (!AlwaysWrittenNames.Contains(name, StringComparer.Ordinal))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Unknown summary property '{name}'.",
                    $"{FieldsArgument}[{index}]",
                    $"Valid names: {string.Join(", ", TickerMetadataJson.SummaryFieldNames.Concat(AlwaysWrittenNames))}.");
            }
        }

        return selected;
    }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        long offset = ToolArgs.Integer(arguments, OffsetArgument) ?? 0;
        if (offset < 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{OffsetArgument}' must not be negative.", OffsetArgument);
        }

        int limit = ToolArgs.PositiveWithin(arguments, LimitArgument, _limits.DefaultTickerPageSize, _limits.MaxTickersPerPage);
        bool includeSummary = ToolArgs.Boolean(arguments, SummaryArgument) ?? false;
        IReadOnlySet<string>? onlyFields = ReadFields(arguments, includeSummary);
        if (includeSummary && limit > _limits.MaxSymbolsPerMetadataCall)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"A summary can be added to at most {_limits.MaxSymbolsPerMetadataCall} tickers per call.",
                LimitArgument,
                $"Use {LimitArgument} {_limits.MaxSymbolsPerMetadataCall} or less with {SummaryArgument}.");
        }

        string? query = ToolArgs.String(arguments, SearchArgument)?.Trim();
        if (query is { Length: 0 })
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{SearchArgument}' must not be empty.", SearchArgument);
        }

        string? groupIdRaw = ToolArgs.String(arguments, GroupIdArgument)?.Trim();
        Guid? groupId = null;
        GroupMembers? groupMembers = null;
        if (groupIdRaw is not null)
        {
            ResolvedGroup resolved = await GroupMembersLookup.ResolveAsync(_groupResolver, groupIdRaw, GroupIdArgument, _limits.MaxFilterEvaluationSymbols, cancellationToken).ConfigureAwait(false);
            groupId = resolved.Id;
            groupMembers = resolved.Members;
        }

        List<string> tickers;
        if (groupMembers is not null)
        {
            tickers = groupMembers.Symbols.ToList();
        }
        else
        {
            if (_dataTree is { AreDataDirectoriesComplete: false })
            {
                string missing = string.Join(", ", _dataTree.MissingRequiredDataDirectoryItems);
                throw new ToolException(
                    ToolErrorCodes.DataUnavailable,
                    $"The data folder is incomplete (missing: {missing}). Market data tools cannot read stored data until all required folders exist.",
                    hint: "Ensure DailyDataPath, WeeklyDataPath, MonthlyDataPath, and MetadataPath exist in MarketDataSettings, then restart the server.");
            }

            tickers = (await _gateway.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();
        }

        MetadataSearchSnapshot? cachedSnapshot = null;
        ValueTask<MetadataSearchSnapshot> GetSnapshotOnceAsync()
        {
            if (cachedSnapshot is not null)
            {
                return ValueTask.FromResult(cachedSnapshot);
            }

            return LoadSnapshotAsync();
        }

        async ValueTask<MetadataSearchSnapshot> LoadSnapshotAsync()
        {
            try
            {
                cachedSnapshot = await _gateway.GetMetadataSearchSnapshotAsync(cancellationToken).ConfigureAwait(false);
                return cachedSnapshot;
            }
            catch (DataUnavailableException)
            {
                throw MetadataUnavailable();
            }
        }

        if (query is not null)
        {
            tickers = await FilterAsync(tickers, query, GetSnapshotOnceAsync, cancellationToken).ConfigureAwait(false);
        }

        List<string> page = tickers.Skip((int)Math.Min(offset, int.MaxValue)).Take(limit).ToList();
        var summaries = new Dictionary<string, TickerMetadata?>(includeSummary ? page.Count : 0, StringComparer.Ordinal);
        if (includeSummary)
        {
            foreach (string symbol in page)
            {
                cancellationToken.ThrowIfCancellationRequested();
                summaries[symbol] = await ResolveSummaryMetadataAsync(symbol, GetSnapshotOnceAsync, cancellationToken).ConfigureAwait(false);
            }
        }

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            if (groupId.HasValue && groupMembers is not null)
            {
                writer.WriteString("groupId", groupId.Value.ToString("D").ToLowerInvariant());
                writer.WriteString("groupKind", groupMembers.Kind.ToCamelCase());
                writer.WriteNumber("groupUnregisteredMemberCount", groupMembers.UnregisteredCount);
                writer.WriteStartArray("groupUnknownRuleFields");
                foreach (string field in groupMembers.UnknownRuleFields)
                {
                    writer.WriteStringValue(field);
                }
                writer.WriteEndArray();
            }

            writer.WriteNumber("totalCount", tickers.Count);
            writer.WriteNumber("offset", offset);
            writer.WriteNumber("limit", limit);
            writer.WriteNumber("returnedCount", page.Count);
            writer.WriteBoolean("hasMore", offset + page.Count < tickers.Count);
            writer.WriteStartArray("tickers");
            foreach (string symbol in page)
            {
                writer.WriteStartObject();
                writer.WriteString("symbol", symbol);
                if (includeSummary)
                {
                    TickerMetadata? metadata = summaries[symbol];
                    writer.WriteBoolean("hasMetadata", metadata is not null);
                    if (metadata is { } stored)
                    {
                        TickerMetadataJson.WriteSummaryFields(writer, stored, onlyFields);
                    }
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    private async Task<List<string>> FilterAsync(
        List<string> tickers,
        string query,
        Func<ValueTask<MetadataSearchSnapshot>> getSnapshotAsync,
        CancellationToken cancellationToken)
    {
        string normalizedQuery = TickerSearchTextNormalizer.NormalizeText(query);
        var matches = new List<string>();
        MetadataSearchSnapshot? snapshot = null;
        bool useSnapshot = false;

        foreach (string symbol in tickers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedSymbol = TickerSearchTextNormalizer.NormalizeText(symbol);
            if (normalizedSymbol.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(symbol);
                continue;
            }

            if (!TickerSymbol.IsWellFormed(symbol))
            {
                continue;
            }

            if (snapshot is null)
            {
                snapshot = await getSnapshotAsync().ConfigureAwait(false);
                useSnapshot = UseSnapshot(snapshot);
            }

            if (useSnapshot)
            {
                if (TryGetSnapshotRecord(snapshot, symbol, out TickerSearchRecord? record)
                    && record is { ShortName: { } shortName }
                    && TickerSearchTextNormalizer.NormalizeText(shortName).Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(symbol);
                }
            }
            else
            {
                TickerMetadata? metadata = await StoredMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
                if (metadata is { ShortName: { } shortName }
                    && TickerSearchTextNormalizer.NormalizeText(shortName).Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(symbol);
                }
            }
        }

        return matches;
    }

    private async Task<TickerMetadata?> ResolveSummaryMetadataAsync(
        string symbol,
        Func<ValueTask<MetadataSearchSnapshot>> getSnapshotAsync,
        CancellationToken cancellationToken)
    {
        // A malformed entry in the user's ticker list has no usable file name, so it has no stored metadata.
        if (!TickerSymbol.IsWellFormed(symbol))
        {
            return null;
        }

        MetadataSearchSnapshot snapshot = await getSnapshotAsync().ConfigureAwait(false);
        if (UseSnapshot(snapshot))
        {
            return TryGetSnapshotRecord(snapshot, symbol, out TickerSearchRecord? record) && record is not null
                ? ToSummaryMetadata(record)
                : null;
        }

        return await StoredMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
    }

    private static bool UseSnapshot(MetadataSearchSnapshot snapshot) =>
        snapshot.RecordsBySymbol.Count > 0
        || snapshot.UnreadableSymbols.Count > 0
        || !string.IsNullOrEmpty(snapshot.Diagnostics.DirectoryFingerprintSha256);

    private static bool TryGetSnapshotRecord(
        MetadataSearchSnapshot snapshot,
        string symbol,
        out TickerSearchRecord? record)
    {
        string canonical = TickerSymbol.Canonicalize(symbol);
        if (snapshot.RecordsBySymbol.TryGetValue(canonical, out record))
        {
            return true;
        }

        if (snapshot.UnreadableSymbols.Contains(canonical))
        {
            throw MetadataUnavailable();
        }

        return false;
    }

    private static TickerMetadata ToSummaryMetadata(TickerSearchRecord record) =>
        TickerMetadata.Unknown with
        {
            ShortName = record.ShortName ?? record.CanonicalSymbol,
            LongName = record.LongName ?? record.CanonicalSymbol,
            Region = record.Region ?? string.Empty,
            Sector = record.Sector ?? string.Empty,
            Industry = record.Industry ?? string.Empty,
            Currency = record.Currency ?? "USD",
            MetadataLastUpdated = record.MetadataLastUpdatedUtc,
        };

    private static ToolException MetadataUnavailable() =>
        new(ToolErrorCodes.DataUnavailable, "Stored metadata is temporarily unreadable.", hint: "Retry in a moment.");

    private async Task<TickerMetadata?> StoredMetadataAsync(string symbol, CancellationToken cancellationToken)
    {
        // A malformed entry in the user's ticker list has no usable file name, so it has no stored metadata.
        if (!TickerSymbol.IsWellFormed(symbol))
        {
            return null;
        }

        try
        {
            return await _gateway.GetStoredTickerMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
        }
        catch (DataUnavailableException)
        {
            throw MetadataUnavailable();
        }
    }
}
