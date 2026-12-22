using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// Retrieves stored bar counts, earliest and latest bar timestamps across supported time frames (D1, W1, MN1),
/// and metadata status for the requested symbols. The stored history is read to count it; a time frame that cannot be read is listed apart.
/// </summary>
internal sealed class GetSymbolCoverageTool : IMcpTool
{
    private const string SymbolsArgument = "symbols";

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly McpLimits _limits;
    private readonly InstanceDataIdentity? _identity;

    public GetSymbolCoverageTool(IReadOnlyStockAnalyzerGateway gateway, McpLimits limits, InstanceDataIdentity? identity = null)
    {
        _gateway = gateway;
        _limits = limits;
        _identity = identity;
    }

    public string Name => "sa_get_symbol_coverage";

    public string Description =>
        "Retrieves time-series coverage (stored bar counts, earliest/latest timestamps, invalidBarCount/firstInvalidBarDate for D1/W1/MN1), metadata status and instance identity. Deduplicates symbols; unreadableTimeFrames reports read failures, not empty data. Max 100 symbols; read-only. " + ToolJson.DocLink(Name);

    public string InputSchemaJson => ToolSchema.Object()
        .StringArray(SymbolsArgument, $"Symbols to inspect; duplicates folded. Max {_limits.MaxSymbolsPerMetadataCall} symbols per call.", required: true, minItems: 1)
        .Build();

    public bool IsHeavy => false;

    public string? ExampleArgumentsJson => "{\"symbols\":[\"7203-T\",\"6758-T\"]}";

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? rawSymbols = ToolArgs.StringArray(arguments, SymbolsArgument);
        if (rawSymbols is null)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Missing required argument 'symbols'.", SymbolsArgument);
        }

        if (rawSymbols.Count > _limits.MaxSymbolsPerMetadataCall)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"At most {_limits.MaxSymbolsPerMetadataCall} symbols per call.",
                SymbolsArgument,
                $"Send {_limits.MaxSymbolsPerMetadataCall} or fewer symbols.");
        }

        for (int index = 0; index < rawSymbols.Count; index++)
        {
            _ = SymbolResolver.ValidateShapePreservingAmbiguous(rawSymbols[index], $"{SymbolsArgument}[{index}]");
        }

        SymbolLookupSnapshot snapshot = SymbolLookupSnapshotScope.Current
            ?? new SymbolLookupSnapshot(await _gateway.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false));

        var uniqueSymbols = new List<string>();
        for (int index = 0; index < rawSymbols.Count; index++)
        {
            string canonical = snapshot.Classify(rawSymbols[index]).CanonicalSymbol;
            if (!uniqueSymbols.Contains(canonical, StringComparer.Ordinal))
            {
                uniqueSymbols.Add(canonical);
            }
        }

        using IDisposable scopeGuard = SymbolLookupSnapshotScope.Enter(snapshot);
        var results = new List<SymbolCoverage>();
        foreach (string symbol in uniqueSymbols)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SymbolCoverage coverage = await _gateway.GetCoverageAsync(symbol, cancellationToken).ConfigureAwait(false);
            results.Add(coverage);
        }

        InstanceIdentitySnapshot? identity = _identity is not null
            ? await _identity.GetForCoverageAsync(results, cancellationToken).ConfigureAwait(false)
            : null;

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            if (identity is not null)
            {
                InstanceDataIdentity.Write(writer, identity);
            }

            writer.WriteStartArray("results");

            foreach (SymbolCoverage coverage in results)
            {
                writer.WriteStartObject();
                writer.WriteString("symbol", coverage.Symbol);
                writer.WriteBoolean("found", coverage.Found);
                writer.WriteBoolean("hasMetadata", coverage.HasMetadata);

                if (coverage.TimeSeriesLastUpdated is { } updated)
                {
                    writer.WriteString("timeSeriesLastUpdated", ToolJson.FormatDate(updated.UtcDateTime));
                }
                else
                {
                    writer.WriteNull("timeSeriesLastUpdated");
                }

                writer.WriteStartArray("timeFrames");
                foreach (TimeFrameCoverage tf in coverage.TimeFrames)
                {
                    writer.WriteStartObject();
                    writer.WriteString("timeFrame", tf.TimeFrame.ToString());
                    writer.WriteNumber("barCount", tf.BarCount);
                    writer.WriteString("earliestTimestamp", ToolJson.FormatDate(tf.EarliestTimestamp));
                    writer.WriteString("latestTimestamp", ToolJson.FormatDate(tf.LatestTimestamp));
                    writer.WriteNumber("invalidBarCount", tf.InvalidBarCount);
                    if (tf.InvalidBarCount >= 1 && tf.FirstInvalidBarTimestamp is { } firstInvalid)
                    {
                        writer.WriteString("firstInvalidBarDate", ToolJson.FormatDate(firstInvalid));
                    }

                    writer.WriteEndObject();
                }
                writer.WriteEndArray();

                writer.WriteStartArray("unreadableTimeFrames");
                foreach (TimeFrame unreadable in coverage.UnreadableTimeFrames)
                {
                    writer.WriteStringValue(unreadable.ToString());
                }
                writer.WriteEndArray();

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }
}
