#nullable enable

using System;
using System.IO;
using System.Text.Json;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class PairTradingPhase2bMcpTests
{
    [Fact]
    public void AnalyzeMultivariateStatArbTool_SatisfiesSchemaAndProfileContracts()
    {
        string emptyRoot = Path.Combine(Path.GetTempPath(), "sa_p2b_" + Guid.NewGuid().ToString("N"));
        using McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(emptyRoot),
            new LogSink(TextWriter.Null),
            enableExecution: false,
            enableDiscussion: false);

        Assert.True(runtime.Tools.TryGet("sa_analyze_multivariate_stat_arb", out RegisteredTool registered));
        IMcpTool tool = registered.Tool;

        Assert.Equal("sa_analyze_multivariate_stat_arb", tool.Name);
        Assert.True(tool.IsReadOnly);
        Assert.True(tool.IsHeavy);
        Assert.NotNull(tool.CompactUsageHint);
        Assert.True(tool.CompactUsageHint!.Length <= 160);
        Assert.All(tool.CompactUsageHint, ch => Assert.True(char.IsAscii(ch)));

        Assert.True(McpToolsetCatalog.Profiles["pair-trading"].Contains(tool.Name));

        using JsonDocument doc = JsonDocument.Parse(tool.InputSchemaJson);
        JsonElement props = doc.RootElement.GetProperty("properties");

        // All integer parameters except optional decimalPlaces must declare explicit defaultValue.
        foreach (JsonProperty prop in props.EnumerateObject())
        {
            if (prop.Name == "decimalPlaces")
            {
                continue;
            }

            if (prop.Value.TryGetProperty("type", out JsonElement typeNode)
                && typeNode.GetString() == "integer")
            {
                Assert.True(
                    prop.Value.TryGetProperty("default", out _),
                    $"Integer argument '{prop.Name}' is missing defaultValue in inputSchema.");
            }
        }

        string marketProfileDesc = props.GetProperty("marketProfileId").GetProperty("description").GetString()!;
        Assert.Contains("JPX_TSE", marketProfileDesc, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Johansen", "factorSymbols", "[\"SPY\"]")]
    [InlineData("Johansen", "nettingPairs", "[{\"symbolY\":\"AAA\",\"symbolX\":\"BBB\",\"allocatedGrossCapital\":100000}]")]
    [InlineData("Johansen", "pcaMode", "\"Correlation\"")]
    [InlineData("Johansen", "pcaTopComponents", "2")]
    [InlineData("PcaEigenportfolio", "factorSymbols", "[\"SPY\"]")]
    [InlineData("PcaEigenportfolio", "nettingPairs", "[{\"symbolY\":\"AAA\",\"symbolX\":\"BBB\",\"allocatedGrossCapital\":100000}]")]
    [InlineData("PcaEigenportfolio", "johansenArDiffLags", "2")]
    [InlineData("PcaEigenportfolio", "johansenDetOrder", "0")]
    [InlineData("FactorResidualRegression", "nettingPairs", "[{\"symbolY\":\"AAA\",\"symbolX\":\"BBB\",\"allocatedGrossCapital\":100000}]")]
    [InlineData("FactorResidualRegression", "johansenArDiffLags", "2")]
    [InlineData("FactorResidualRegression", "johansenDetOrder", "0")]
    [InlineData("FactorResidualRegression", "pcaMode", "\"Correlation\"")]
    [InlineData("FactorResidualRegression", "pcaTopComponents", "2")]
    [InlineData("PortfolioNetting", "symbols", "[\"AAA\",\"BBB\",\"CCC\"]")]
    [InlineData("PortfolioNetting", "factorSymbols", "[\"SPY\"]")]
    [InlineData("PortfolioNetting", "johansenArDiffLags", "2")]
    [InlineData("PortfolioNetting", "johansenDetOrder", "0")]
    [InlineData("PortfolioNetting", "pcaMode", "\"Correlation\"")]
    [InlineData("PortfolioNetting", "pcaTopComponents", "2")]
    public void ParseMultivariateStatArbRequest_RejectsForbiddenCrossModeArguments(
        string mode,
        string forbiddenArg,
        string forbiddenJsonValue)
    {
        string baseArgs = mode switch
        {
            "Johansen" => "\"symbols\":[\"AAA\",\"BBB\",\"CCC\"]",
            "PcaEigenportfolio" => "\"symbols\":[\"AAA\",\"BBB\",\"CCC\"]",
            "FactorResidualRegression" => "\"symbols\":[\"AAA\"],\"factorSymbols\":[\"SPY\"]",
            "PortfolioNetting" => "\"nettingPairs\":[{\"symbolY\":\"AAA\",\"symbolX\":\"BBB\",\"allocatedGrossCapital\":100000},{\"symbolY\":\"CCC\",\"symbolX\":\"DDD\",\"allocatedGrossCapital\":100000}]",
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };

        string json = $"{{\"mode\":\"{mode}\",{baseArgs},\"{forbiddenArg}\":{forbiddenJsonValue}}}";
        using JsonDocument doc = JsonDocument.Parse(json);

        ToolException ex = Assert.Throws<ToolException>(() =>
            PairTradingMcpMapper.ParseMultivariateStatArbRequest(doc.RootElement, new McpLimits()));
        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Equal(forbiddenArg, ex.Parameter);
    }
}
