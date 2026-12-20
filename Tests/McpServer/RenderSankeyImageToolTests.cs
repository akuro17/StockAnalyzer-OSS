using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Analysis.Sankey;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Tools;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class RenderSankeyImageToolTests : IDisposable
{
    private readonly string _emptyRoot = Path.Combine(Path.GetTempPath(), "SaRenderSankey-" + Guid.NewGuid().ToString("N"));
    private readonly McpServerRuntime _runtime;

    public RenderSankeyImageToolTests()
    {
        _runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot),
            new LogSink(TextWriter.Null, quiet: true));
    }

    public void Dispose()
    {
        _runtime.Dispose();
        if (Directory.Exists(_emptyRoot))
        {
            Directory.Delete(_emptyRoot, recursive: true);
        }
    }

    private async Task<JsonDocument> CallSankeyAsync(string argumentsJson)
    {
        await _runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return (await McpTestSupport.CallAsync(_runtime.Dispatcher, RenderSankeyImageTool.ToolName, argumentsJson))!;
    }

    private static (bool IsError, JsonElement Json, byte[]? PngBytes) UnpackImageResponse(JsonDocument doc)
    {
        JsonElement result = doc.RootElement.GetProperty("result");
        bool isError = result.GetProperty("isError").GetBoolean();
        JsonElement content = result.GetProperty("content");
        string text = content[0].GetProperty("text").GetString()!;
        JsonElement payload = JsonDocument.Parse(text).RootElement.Clone();

        if (isError)
        {
            Assert.Equal(1, content.GetArrayLength());
            return (true, payload, null);
        }

        Assert.Equal(2, content.GetArrayLength());
        JsonElement imageBlock = content[1];
        Assert.Equal("image", imageBlock.GetProperty("type").GetString());
        Assert.Equal(IMcpImageTool.PngMimeType, imageBlock.GetProperty("mimeType").GetString());
        byte[] png = Convert.FromBase64String(imageBlock.GetProperty("data").GetString()!);
        return (false, payload, png);
    }

    [Fact]
    public async Task Success_DefaultOmitsCoordinates_ExplicitTrueIncludesThem_AndDeterministicPng()
    {
        const string baseArgs = """{"nodes":[{"id":"rev","label":"売上高"},{"id":"profit","label":"営業利益"},{"id":"sga","label":"販管費"}],"links":[{"source":"rev","target":"profit","value":600.123456},{"source":"rev","target":"sga","value":399.876544}],"width":640,"height":400}""";
        const string withCoordsArgs = """{"nodes":[{"id":"rev","label":"売上高"},{"id":"profit","label":"営業利益"},{"id":"sga","label":"販管費"}],"links":[{"source":"rev","target":"profit","value":600.123456},{"source":"rev","target":"sga","value":399.876544}],"width":640,"height":400,"includeCoordinates":true}""";

        using JsonDocument doc1 = await CallSankeyAsync(baseArgs);
        using JsonDocument doc2 = await CallSankeyAsync(baseArgs);
        using JsonDocument docCoords = await CallSankeyAsync(withCoordsArgs);

        var (err1, json1, png1) = UnpackImageResponse(doc1);
        var (err2, _, png2) = UnpackImageResponse(doc2);
        var (err3, json3, _) = UnpackImageResponse(docCoords);

        Assert.False(err1);
        Assert.False(err2);
        Assert.False(err3);
        Assert.NotNull(png1);
        Assert.NotNull(png2);

        // PNG magic bytes + determinism
        byte[] magic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Assert.Equal(magic, png1.Take(8).ToArray());
        Assert.Equal(SHA256.HashData(png1), SHA256.HashData(png2));

        // Exact decimal fidelity + default AiRecognitionV1 background label ("White")
        Assert.Equal("White", json1.GetProperty("background").GetString());
        Assert.Equal(1000m, json1.GetProperty("totalSourceFlow").GetDecimal());
        Assert.Equal(1000m, json1.GetProperty("totalSinkFlow").GetDecimal());

        // D-07 = B: default includeCoordinates is false -> omit nodes & links
        Assert.False(json1.TryGetProperty("nodes", out _));
        Assert.False(json1.TryGetProperty("links", out _));

        // Explicit true includes exact decimal flows and Japanese labels
        Assert.True(json3.TryGetProperty("nodes", out JsonElement nodesArr));
        Assert.True(json3.TryGetProperty("links", out JsonElement linksArr));
        Assert.Equal(3, nodesArr.GetArrayLength());
        Assert.Contains(nodesArr.EnumerateArray(), n => n.GetProperty("label").GetString() == "売上高");
        Assert.Contains(nodesArr.EnumerateArray(), n => n.GetProperty("label").GetString() == "営業利益");
        Assert.Contains(nodesArr.EnumerateArray(), n => n.GetProperty("label").GetString() == "販管費");
        Assert.Equal(600.123456m, linksArr[0].GetProperty("value").GetDecimal());
        Assert.Equal(399.876544m, linksArr[1].GetProperty("value").GetDecimal());
    }

    [Theory]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10}],"themeMode":"Dark"}""")]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10}],"background":"Transparent"}""")]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10}],"includeHeader":true}""")]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10}],"title":"Header"}""")]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10}],"style":"UserSettings","themeMode":"Dark","background":"White"}""")]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10}],"style":"UserSettings","includeHeader":false,"title":"Forbidden"}""")]
    public async Task StyleConflicts_ReturnInvalidArgument(string argsJson)
    {
        using JsonDocument doc = await CallSankeyAsync(argsJson);
        var (isError, json, _) = UnpackImageResponse(doc);
        Assert.True(isError);
        Assert.Equal(ToolErrorCodes.InvalidArgument, json.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ColorOverrides_ValidatedInBothStyles_IgnoredWithWarningInAiStyle_AppliedInUserSettings()
    {
        // Invalid alpha == 0 hex rejected even under AiRecognitionV1
        using JsonDocument badDoc = await CallSankeyAsync("""{"nodes":[{"id":"a","color":"#00FF0000"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10}]}""");
        var (badErr, badJson, _) = UnpackImageResponse(badDoc);
        Assert.True(badErr);
        Assert.Equal(ToolErrorCodes.InvalidArgument, badJson.GetProperty("code").GetString());

        // Valid hex ignored with warning under AiRecognitionV1
        using JsonDocument aiDoc = await CallSankeyAsync("""{"nodes":[{"id":"a","color":"#FF00AA"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10,"color":"#00AAFF"}],"includeCoordinates":true}""");
        var (aiErr, aiJson, _) = UnpackImageResponse(aiDoc);
        Assert.False(aiErr);
        Assert.Contains(
            RenderSankeyImageTool.WarningColorOverridesIgnoredInAiStyle,
            aiJson.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
        Assert.NotEqual("#FF00AA", aiJson.GetProperty("nodes")[0].GetProperty("colorHex").GetString());

        // Applied under UserSettings (also allows themeMode + Transparent together)
        using JsonDocument userDoc = await CallSankeyAsync("""{"nodes":[{"id":"a","color":"#FF00AA"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10,"color":"#00AAFF"}],"style":"UserSettings","themeMode":"Dark","background":"Transparent","includeCoordinates":true}""");
        var (uErr, uJson, _) = UnpackImageResponse(userDoc);
        Assert.False(uErr);
        Assert.Equal("#FF00AA", uJson.GetProperty("nodes")[0].GetProperty("colorHex").GetString());
        Assert.Equal("#00AAFF", uJson.GetProperty("links")[0].GetProperty("colorHex").GetString());
    }

    [Fact]
    public async Task PartialIsolatedNode_RejectedNamingOffendingId()
    {
        using JsonDocument doc = await CallSankeyAsync("""{"nodes":[{"id":"A"},{"id":"B"},{"id":"ORPHAN_C"}],"links":[{"source":"A","target":"B","value":10}]}""");
        var (isError, json, _) = UnpackImageResponse(doc);
        Assert.True(isError);
        Assert.Equal(ToolErrorCodes.InvalidArgument, json.GetProperty("code").GetString());
        Assert.Contains("ORPHAN_C", json.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DuplicateLinkPolicy_Reject_SumFirstNonNullColor_AndKeep()
    {
        // Default reject
        using JsonDocument rejDoc = await CallSankeyAsync("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10},{"source":"a","target":"b","value":5}]}""");
        var (rejErr, rejJson, _) = UnpackImageResponse(rejDoc);
        Assert.True(rejErr);
        Assert.Equal(ToolErrorCodes.InvalidArgument, rejJson.GetProperty("code").GetString());

        // Sum: first non-null color wins (#00FF00 appears second after null, #0000FF appears third -> #00FF00 wins)
        using JsonDocument sumDoc = await CallSankeyAsync("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10},{"source":"a","target":"b","value":5,"color":"#00FF00"},{"source":"a","target":"b","value":2.5,"color":"#0000FF"}],"duplicateLinkPolicy":"sum","style":"UserSettings","includeCoordinates":true}""");
        var (sumErr, sumJson, _) = UnpackImageResponse(sumDoc);
        Assert.False(sumErr);
        Assert.Contains(
            RenderSankeyImageTool.WarningDuplicateLinksSummed,
            sumJson.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
        Assert.Equal(1, sumJson.GetProperty("linkCount").GetInt32());
        Assert.Equal(17.5m, sumJson.GetProperty("links")[0].GetProperty("value").GetDecimal());
        Assert.Equal("#00FF00", sumJson.GetProperty("links")[0].GetProperty("colorHex").GetString());

        // Keep: retains both parallel links
        using JsonDocument keepDoc = await CallSankeyAsync("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10},{"source":"a","target":"b","value":5}],"duplicateLinkPolicy":"keep"}""");
        var (keepErr, keepJson, _) = UnpackImageResponse(keepDoc);
        Assert.False(keepErr);
        Assert.Equal(2, keepJson.GetProperty("linkCount").GetInt32());
        Assert.Equal(15m, keepJson.GetProperty("totalSourceFlow").GetDecimal());
    }

    [Theory]
    [InlineData("""{"nodes":[{"id":"a"}],"links":[{"source":"a","target":"a","value":10}]}""", ToolErrorCodes.InvalidArgument)]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"a"}],"links":[{"source":"a","target":"a","value":10}]}""", ToolErrorCodes.InvalidArgument)]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"missing","value":10}]}""", ToolErrorCodes.InvalidArgument)]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"a","value":10}]}""", ToolErrorCodes.InvalidArgument)]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":0}]}""", ToolErrorCodes.InvalidArgument)]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":-5}]}""", ToolErrorCodes.InvalidArgument)]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":0.0000001}]}""", ToolErrorCodes.InvalidArgument)]
    [InlineData("""{"nodes":[{"id":"a"},{"id":"b"}],"links":[{"source":"a","target":"b","value":10},{"source":"b","target":"a","value":10}]}""", ToolErrorCodes.InvalidArgument)]
    public async Task InvalidGraphOrWeights_ReturnsExpectedErrorCode(string argsJson, string expectedCode)
    {
        using JsonDocument doc = await CallSankeyAsync(argsJson);
        var (isError, json, _) = UnpackImageResponse(doc);
        Assert.True(isError);
        Assert.Equal(expectedCode, json.GetProperty("code").GetString());
    }

    [Fact]
    public async Task TooManyNodes_ReturnsLimitExceeded()
    {
        var sb = new StringBuilder();
        sb.Append("""{"nodes":[""");
        for (int i = 0; i < SankeyConstants.MaxNodes + 1; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append($"{{\"id\":\"n{i}\"}}");
        }
        sb.Append("""],"links":[{"source":"n0","target":"n1","value":1}]}""");

        using JsonDocument doc = await CallSankeyAsync(sb.ToString());
        var (isError, json, _) = UnpackImageResponse(doc);
        Assert.True(isError);
        Assert.Equal(ToolErrorCodes.LimitExceeded, json.GetProperty("code").GetString());
    }

    [Fact]
    public async Task SkipLinkDummyOverflow_ReturnsLimitExceededWithoutFallback()
    {
        // Chain of 510 nodes (0..509) plus 3 skip links from 0 -> 509 (3 * 508 dummies >> MaxNodes=512).
        const int count = 510;
        var sb = new StringBuilder();
        sb.Append("""{"nodes":[""");
        for (int i = 0; i < count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append($"{{\"id\":\"n{i}\"}}");
        }

        sb.Append("""],"links":[""");
        for (int i = 0; i < count - 1; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append($"{{\"source\":\"n{i}\",\"target\":\"n{i + 1}\",\"value\":1}}");
        }

        sb.Append(""",{"source":"n0","target":"n509","value":1},{"source":"n0","target":"n508","value":1}]}""");

        using JsonDocument doc = await CallSankeyAsync(sb.ToString());
        var (isError, json, _) = UnpackImageResponse(doc);
        Assert.True(isError);
        Assert.Equal(ToolErrorCodes.LimitExceeded, json.GetProperty("code").GetString());
    }
}
