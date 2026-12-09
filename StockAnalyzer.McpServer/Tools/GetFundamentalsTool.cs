using System.Text.Json;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Fundamentals;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// <c>sa_get_fundamentals</c>: read-only point-in-time fundamental raw items and derived metrics
/// across multiple fiscal periods as of an optional date. Never fetches anything.
/// </summary>
internal sealed class GetFundamentalsTool : IMcpTool
{
    public const string ToolName = "sa_get_fundamentals";

    private const string SymbolsArgument = "symbols";
    private const string FieldsArgument = "fields";
    private const string PeriodsArgument = "periods";
    private const string AsOfDateArgument = "asOfDate";
    private const string IncludeProvenanceArgument = "includeProvenance";

    private const int MinFields = 1;
    private const int MaxFields = 64;
    private const int DefaultPeriods = 3;
    private const int MaxPeriods = 10;

    private static readonly IReadOnlyDictionary<string, ScreenerFiledColumnDefinition> FieldsByMemberKey =
        ScreenerFiledColumns.All.ToDictionary(def => def.MemberName, StringComparer.Ordinal);

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly SymbolResolver _symbols;
    private readonly IReadOnlyFundamentalsSource _fundamentalsSource;
    private readonly ISplitDividendSource _splitDividendSource;
    private readonly McpLimits _limits;
    private readonly TimeProvider _timeProvider;

    public GetFundamentalsTool(
        IReadOnlyStockAnalyzerGateway gateway,
        SymbolResolver symbols,
        IReadOnlyFundamentalsSource fundamentalsSource,
        ISplitDividendSource splitDividendSource,
        McpLimits limits,
        TimeProvider? timeProvider = null)
    {
        _gateway = gateway;
        _symbols = symbols;
        _fundamentalsSource = fundamentalsSource;
        _splitDividendSource = splitDividendSource;
        _limits = limits;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string Name => ToolName;

    public string Description =>
        $"Returns point-in-time filed fundamental items and derived metrics for 1..{_limits.MaxSymbolsPerMetadataCall} symbols over up to {MaxPeriods} fiscal periods as of optional {AsOfDateArgument}. Read-only; never fetches data. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForAsOfDate;

    public string? CompactUsageHint => "Request fewer symbols, fewer fields, fewer periods, or keep includeProvenance false.";

    public string? ExampleArgumentsJson =>
        "{\"symbols\":[\"7203-T\"],\"fields\":[\"FiledRevenue\",\"FiledOperatingIncome\",\"FiledMarketCap\"],\"periods\":3}";

    public string InputSchemaJson => ToolSchema.Object()
        .StringArray(SymbolsArgument, $"Ticker symbols (1..{_limits.MaxSymbolsPerMetadataCall}); '.' and '-' are interchangeable.", required: true, minItems: 1)
        .StringArray(FieldsArgument, $"Filed member keys (1..{MaxFields}, e.g. FiledRevenue, FiledMarketCap).", required: true, minItems: MinFields)
        .Integer(PeriodsArgument, $"Fiscal years back from offset 0 (1..{MaxPeriods}). Default {DefaultPeriods}.", defaultValue: DefaultPeriods, minimum: 1, maximum: MaxPeriods)
        .String(AsOfDateArgument, $"Point-in-time evaluation date ({ToolJson.DateFormat}, inclusive). Default: today.")
        .Boolean(IncludeProvenanceArgument, "Include element, docId, filedDate, standard, consolidation on raw facts. Default false.")
        .Boolean(SymbolResolver.AllowUnregisteredArgument, "Accept symbols not in ticker list that have stored daily bars. Default false.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? rawSymbols = ToolArgs.StringArray(arguments, SymbolsArgument);
        if (rawSymbols is null || rawSymbols.Count == 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{SymbolsArgument}' must name at least one symbol.",
                SymbolsArgument,
                "Pass 1 or more symbols, or call sa_list_tickers.");
        }

        if (rawSymbols.Count > _limits.MaxSymbolsPerMetadataCall)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"At most {_limits.MaxSymbolsPerMetadataCall} symbols per call.",
                SymbolsArgument,
                $"Send {_limits.MaxSymbolsPerMetadataCall} or fewer symbols.");
        }

        List<ScreenerFiledColumnDefinition> requestedFields = ReadFields(arguments);
        int periods = ToolArgs.PositiveWithin(arguments, PeriodsArgument, DefaultPeriods, MaxPeriods);
        DateOnly? requestedAsOfDate = ToolArgs.Date(arguments, AsOfDateArgument);
        bool includeProvenance = ToolArgs.Boolean(arguments, IncludeProvenanceArgument) ?? false;
        bool allowUnregistered = ToolArgs.Boolean(arguments, SymbolResolver.AllowUnregisteredArgument) ?? false;

        DateOnly effectiveAsOfDate = PointInTimeResolver.ResolveAsOfDate(requestedAsOfDate, _timeProvider);

        var uniqueCanonical = new List<string>(rawSymbols.Count);
        var uniqueIndexBySymbol = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < rawSymbols.Count; index++)
        {
            string canonical = SymbolResolver.Canonical(rawSymbols[index], $"{SymbolsArgument}[{index}]", allowSynthetic: false);
            if (!uniqueIndexBySymbol.ContainsKey(canonical))
            {
                uniqueIndexBySymbol[canonical] = index;
                uniqueCanonical.Add(canonical);
            }
        }

        var resolvedSymbols = new List<ResolvedSymbol>(uniqueCanonical.Count);
        var offList = new List<string>();
        foreach (string canonical in uniqueCanonical)
        {
            ResolvedSymbol resolved = await _symbols.ResolveAsync(
                canonical,
                $"{SymbolsArgument}[{uniqueIndexBySymbol[canonical]}]",
                allowUnregistered,
                cancellationToken,
                allowSynthetic: false).ConfigureAwait(false);
            resolvedSymbols.Add(resolved);
            if (!resolved.IsRegistered)
            {
                offList.Add(resolved.Symbol);
            }
        }

        bool needsDerived = requestedFields.Any(static f => f.IsDerived);
        bool needsSplitDividend = requestedFields.Any(static f => f.IsDerived && ScreenerFiledInspector.RequiresSplitDividend(f.MemberName));

        var results = new List<SymbolFundamentalsPayload>(resolvedSymbols.Count);
        foreach (ResolvedSymbol entry in resolvedSymbols)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await EvaluateSymbolAsync(
                entry.Symbol,
                requestedFields,
                periods,
                effectiveAsOfDate,
                includeProvenance,
                needsDerived,
                needsSplitDividend,
                cancellationToken).ConfigureAwait(false));
        }

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("asOfDate", ToolJson.FormatDate(effectiveAsOfDate));
            if (offList.Count > 0)
            {
                ToolJson.WriteStringArray(writer, "warnings", new[] { SymbolResolver.OffListWarning(offList) });
            }

            writer.WriteStartArray("results");
            foreach (SymbolFundamentalsPayload symbolResult in results)
            {
                WriteSymbolResult(writer, symbolResult, includeProvenance);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    private static List<ScreenerFiledColumnDefinition> ReadFields(JsonElement arguments)
    {
        IReadOnlyList<string>? rawFields = ToolArgs.StringArray(arguments, FieldsArgument);
        if (rawFields is null || rawFields.Count == 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{FieldsArgument}' must name at least one member key.",
                FieldsArgument,
                "Pass 1..64 filed member keys such as FiledRevenue or FiledMarketCap.");
        }

        if (rawFields.Count > MaxFields)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"At most {MaxFields} fields per call.",
                FieldsArgument,
                $"Send {MaxFields} or fewer member keys.");
        }

        var defs = new List<ScreenerFiledColumnDefinition>(rawFields.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < rawFields.Count; index++)
        {
            string key = rawFields[index];
            if (string.IsNullOrWhiteSpace(key) || !FieldsByMemberKey.TryGetValue(key, out ScreenerFiledColumnDefinition? def))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Unknown fundamental field '{key}'.",
                    $"{FieldsArgument}[{index}]",
                    "Use a member key from ScreenerFiledColumns (e.g. FiledRevenue, FiledMarketCap), or inspect sa_get_capabilities with includeScreenerCatalog: true.");
            }

            if (seen.Add(def.MemberName))
            {
                defs.Add(def);
            }
        }

        return defs;
    }

    private async Task<SymbolFundamentalsPayload> EvaluateSymbolAsync(
        string symbol,
        IReadOnlyList<ScreenerFiledColumnDefinition> fields,
        int periods,
        DateOnly effectiveAsOfDate,
        bool includeProvenance,
        bool needsDerived,
        bool needsSplitDividend,
        CancellationToken cancellationToken)
    {
        FundamentalsReadResult factsResult = await _fundamentalsSource.LoadFactsAsync(symbol, cancellationToken).ConfigureAwait(false);
        if (factsResult.Status == FundamentalsReadStatus.FileMissing)
        {
            return new SymbolFundamentalsPayload(symbol, FiledReason.NoStore.ToString(), Array.Empty<FiscalYearPayload>());
        }

        if (factsResult.Status == FundamentalsReadStatus.Unreadable)
        {
            return new SymbolFundamentalsPayload(symbol, "Unreadable", Array.Empty<FiscalYearPayload>());
        }

        PointInTimeContext pitContext = PointInTimeResolver.Prepare(factsResult.Facts, effectiveAsOfDate, hasStore: true);
        if (pitContext.PreCheckFailure != FiledReason.None)
        {
            return new SymbolFundamentalsPayload(symbol, pitContext.PreCheckFailure.ToString(), Array.Empty<FiscalYearPayload>());
        }

        SplitDividendHistory? splitHistory = needsSplitDividend
            ? await _splitDividendSource.LoadHistoryAsync(symbol, cancellationToken).ConfigureAwait(false)
            : null;

        TickerMetadata? metadata = null;
        if (needsDerived)
        {
            try
            {
                metadata = await _gateway.GetStoredTickerMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
            }
            catch (DataUnavailableException)
            {
                throw new ToolException(
                    ToolErrorCodes.DataUnavailable,
                    $"Stored metadata of '{symbol}' is temporarily unreadable.",
                    SymbolsArgument,
                    "Retry in a moment.");
            }
        }

        var fiscalYears = new List<FiscalYearPayload>(periods);
        for (int offset = 0; offset < periods; offset++)
        {
            if (!pitContext.TryGetFiscalPeriodEnd(offset, out DateOnly periodEnd, out _))
            {
                break;
            }

            var evaluatedValues = new List<FieldEvaluationPayload>(fields.Count);
            foreach (ScreenerFiledColumnDefinition def in fields)
            {
                if (def.IsDerived)
                {
                    FiledValue value = FiledMetricsCalculator.EvaluateMetric(pitContext, def.MemberName, offset, splitHistory, metadata);
                    evaluatedValues.Add(new FieldEvaluationPayload(def.MemberName, value, Provenance: null));
                }
                else
                {
                    FiledFactResolution resolution = pitContext.Resolve(def.SourceKey, offset);
                    evaluatedValues.Add(new FieldEvaluationPayload(def.MemberName, resolution.Value, includeProvenance ? resolution.Fact : null));
                }
            }

            fiscalYears.Add(new FiscalYearPayload(offset, periodEnd, evaluatedValues));
        }

        return new SymbolFundamentalsPayload(symbol, "Ok", fiscalYears);
    }

    private static void WriteSymbolResult(Utf8JsonWriter writer, SymbolFundamentalsPayload payload, bool includeProvenance)
    {
        writer.WriteStartObject();
        writer.WriteString("symbol", payload.Symbol);
        writer.WriteString("status", payload.Status);
        writer.WriteStartArray("fiscalYears");
        foreach (FiscalYearPayload year in payload.FiscalYears)
        {
            writer.WriteStartObject();
            writer.WriteNumber("fiscalOffset", year.FiscalOffset);
            writer.WriteString("periodEnd", ToolJson.FormatDate(year.PeriodEnd));
            writer.WriteStartObject("values");
            foreach (FieldEvaluationPayload field in year.Values)
            {
                writer.WriteStartObject(field.Key);
                ToolJson.WriteNullableNumber(writer, "value", field.Value.Value);
                if (field.Value.Value is null)
                {
                    FiledReason reason = field.Value.Reason != FiledReason.None
                        ? field.Value.Reason
                        : FiledReason.NotReported;
                    writer.WriteString("reason", reason.ToString());
                }

                if (field.Value.AssumedZero)
                {
                    writer.WriteBoolean("assumedZero", true);
                }

                if (field.Value.IsLowerBound)
                {
                    writer.WriteBoolean("isLowerBound", true);
                }

                if (includeProvenance && field.Provenance is { } fact)
                {
                    writer.WriteString("element", fact.Element);
                    writer.WriteString("docId", fact.DocId);
                    writer.WriteString("filedDate", ToolJson.FormatDate(fact.FiledDate));
                    writer.WriteString("standard", fact.Standard);
                    writer.WriteString("consolidation", fact.Consolidation);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private sealed record SymbolFundamentalsPayload(
        string Symbol,
        string Status,
        IReadOnlyList<FiscalYearPayload> FiscalYears);

    private sealed record FiscalYearPayload(
        int FiscalOffset,
        DateOnly PeriodEnd,
        IReadOnlyList<FieldEvaluationPayload> Values);

    private sealed record FieldEvaluationPayload(
        string Key,
        FiledValue Value,
        FiledFact? Provenance);
}
