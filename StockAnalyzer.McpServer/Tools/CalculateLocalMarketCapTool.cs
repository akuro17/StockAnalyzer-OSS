using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.ReadOnly.SharedData;

namespace StockAnalyzer.McpServer.Tools;

internal sealed class CalculateLocalMarketCapTool : IMcpTool
{
    private const string SymbolsArgument = "symbols";

    private readonly ISplitDividendSource _splitDividendSource;
    private readonly JQuantsSummarySource _summarySource;

    public CalculateLocalMarketCapTool(
        ISplitDividendSource splitDividendSource,
        JQuantsSummarySource summarySource)
    {
        _splitDividendSource = splitDividendSource ?? throw new ArgumentNullException(nameof(splitDividendSource));
        _summarySource = summarySource ?? throw new ArgumentNullException(nameof(summarySource));
    }

    public string Name => "sa_calculate_local_market_cap";

    public string Description => "Calculates on-demand local market cap in exact decimal from Yahoo Finance daily closes and J-Quants FY shares. " + ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? ExampleArgumentsJson => """{"symbols":["7203","6758"]}""";

    public string InputSchemaJson { get; } = ToolSchema.Object()
        .StringArray(SymbolsArgument, $"1 to {LocalMarketCapCalculator.MaxSymbolsPerRequest} symbols to evaluate.", required: true, minItems: 1)
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? symbols = ToolArgs.StringArray(arguments, SymbolsArgument);
        SharedDataMcpMapper.ValidateSymbolArray(symbols, SymbolsArgument, LocalMarketCapCalculator.MaxSymbolsPerRequest);

        var fyResult = _summarySource.GetLatestConfirmedFyByCanonical();
        if (!fyResult.IsSuccess)
        {
            throw SharedDataMcpMapper.CreateMappedException(fyResult.ErrorCode, fyResult.ErrorMessage);
        }

        var localPrices = new Dictionary<string, LocalPricePoint>(StringComparer.Ordinal);
        var splitHistories = new Dictionary<string, SplitDividendHistory>(StringComparer.Ordinal);

        foreach (var rawSymbol in symbols!)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!SharedDataSymbolNormalizer.TryNormalizeToCanonical(rawSymbol, out var canonical) ||
                splitHistories.ContainsKey(canonical))
            {
                continue;
            }

            var history = await _splitDividendSource.LoadHistoryAsync(canonical, cancellationToken).ConfigureAwait(false);
            splitHistories[canonical] = history;

            if (history.Exists && history.IsReadable && history.Rows.Count > 0)
            {
                for (int i = history.Rows.Count - 1; i >= 0; i--)
                {
                    var row = history.Rows[i];
                    if (row.Close.HasValue && row.Close.Value > 0m)
                    {
                        localPrices[canonical] = new LocalPricePoint(
                            canonical,
                            row.Close.Value,
                            row.Date.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture));
                        break;
                    }
                }
            }
        }

        var result = LocalMarketCapCalculator.CalculateBatch(
            symbols!,
            localPrices,
            fyResult.LatestFyByCanonical,
            splitHistories);

        if (!result.IsSuccess)
        {
            throw SharedDataMcpMapper.CreateMappedException(result.ErrorCode, result.ErrorMessage, SymbolsArgument);
        }

        return JsonSerializer.Serialize(result, SharedDataMcpMapper.JsonOptions);
    }
}
