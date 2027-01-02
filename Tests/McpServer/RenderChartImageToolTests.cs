using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using SkiaSharp;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Plan 15, T3b: sa_render_chart_image through the real composition on a stored data tree: the image block and the mapping, the proofs (the close row of every bar has the
/// up colour at the reported position; an overlay is warmed up over the whole window and equals sa_calculate_indicators), the validation and the hints (rules R-1 and R-4),
/// the markers, the limits and the response size.
/// </summary>
public sealed class RenderChartImageToolTests : IDisposable
{
    private const int StoredDays = 400;
    private static readonly DateTime FirstDay = new(2024, 1, 1);
    private static readonly DateTime LastDay = FirstDay.AddDays(StoredDays - 1);
    private const string Frame = "\"symbol\":\"MSFT\",\"timeFrame\":\"D1\"";

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(StoredDays, "msft");
    private readonly List<McpServerRuntime> _runtimes = new();

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
    }

    private Task<McpMessageDispatcher> StartAsync(params (string Key, string Value)[] limitOverrides)
        => StartWithAppearanceAsync(appearanceSource: null, limitOverrides);

    private async Task<McpMessageDispatcher> StartWithAppearanceAsync(
        IReadOnlyChartAppearanceSource? appearanceSource,
        params (string Key, string Value)[] limitOverrides)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        foreach ((string key, string value) in limitOverrides)
        {
            values[$"AiIntegration:{key}"] = value;
        }

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        McpServerRuntime runtime = McpServerComposition.Create(
            configuration,
            new LogSink(new StringWriter()),
            chartAppearanceSource: appearanceSource);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static async Task<JsonDocument> RenderAsync(McpMessageDispatcher dispatcher, string extra = "")
        => (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", $"{{{Frame}{extra}}}"))!;

    private static byte[] PngOf(JsonDocument response)
    {
        JsonElement content = McpTestSupport.Result(response).GetProperty("content");
        Assert.Equal(2, content.GetArrayLength());
        Assert.Equal("image", content[1].GetProperty("type").GetString());
        Assert.Equal("image/png", content[1].GetProperty("mimeType").GetString());
        return Convert.FromBase64String(content[1].GetProperty("data").GetString()!);
    }

    private static SKColor Pixel(SKBitmap bitmap, double x, double y) => bitmap.GetPixel((int)Math.Floor(x), (int)Math.Floor(y));

    private static decimal?[] Values(JsonElement array)
        => array.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? (decimal?)null : e.GetDecimal()).ToArray();

    private static string Param(JsonDocument response) => McpTestSupport.Structured(response).GetProperty("param").GetString()!;

    private static string Hint(JsonDocument response) => McpTestSupport.Structured(response).GetProperty("hint").GetString()!;

    [Fact]
    public async Task AnImageOfTheStoredBarsComesBackAsPngWithTheMappingAndTheStyle()
    {
        using JsonDocument response = await RenderAsync(await StartAsync(), ",\"barCount\":30");

        Assert.False(McpTestSupport.IsError(response));
        byte[] png = PngOf(response);
        using SKBitmap bitmap = SKBitmap.Decode(png);
        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(1200, bitmap.Width);
        Assert.Equal(800, bitmap.Height);
        Assert.Equal("AiRecognitionV1", result.GetProperty("style").GetString());
        Assert.Equal("MSFT", result.GetProperty("symbol").GetString());
        Assert.Equal(1200, result.GetProperty("widthPx").GetInt32());
        Assert.Equal(30, result.GetProperty("barCountDrawn").GetInt32());
        Assert.Equal(LastDay.AddDays(-29).ToString("yyyy-MM-dd"), result.GetProperty("firstBarDate").GetString());
        Assert.Equal(LastDay.ToString("yyyy-MM-dd"), result.GetProperty("lastBarDate").GetString());
        Assert.Equal(30, result.GetProperty("bars").GetArrayLength());
        Assert.Equal(0, result.GetProperty("barsOmittedCount").GetInt32());
        Assert.Equal(new[] { "price", "volume" }, result.GetProperty("panels").EnumerateArray().Select(p => p.GetProperty("id").GetString()));
        Assert.Equal(0, result.GetProperty("legend").GetArrayLength());
        Assert.Equal(AiChartImageStyle.UpHex, result.GetProperty("colors").GetProperty("upHex").GetString());
        Assert.Equal(AiChartImageStyle.DojiHex, result.GetProperty("colors").GetProperty("dojiHex").GetString());
        Assert.True(result.TryGetProperty("units", out _));
        Assert.Contains("Do not read prices", result.GetProperty("notes")[0].GetString());
        Assert.Equal(result.GetRawText(), McpTestSupport.Result(response).GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task TheCloseRowOfEveryDrawnBarHasTheUpColourAtTheReportedPositionAndTheCloseYMatchesTheAxes()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument candles = (await McpTestSupport.CallAsync(dispatcher, "sa_get_candles", $"{{{Frame},\"count\":40}}"))!;
        decimal[] closes = McpTestSupport.Structured(candles).GetProperty("candles").EnumerateArray().Select(c => c.GetProperty("close").GetDecimal()).ToArray();
        using JsonDocument response = await RenderAsync(dispatcher, ",\"barCount\":40");
        using SKBitmap bitmap = SKBitmap.Decode(PngOf(response));
        JsonElement result = McpTestSupport.Structured(response);
        JsonElement axes = result.GetProperty("axes");
        decimal min = axes.GetProperty("priceMin").GetDecimal();
        decimal max = axes.GetProperty("priceMax").GetDecimal();
        double top = axes.GetProperty("pricePlotTopPx").GetDouble();
        double bottom = axes.GetProperty("pricePlotBottomPx").GetDouble();
        SKColor up = AiChartImageStyle.Color(AiChartImageStyle.UpHex);

        JsonElement[] bars = result.GetProperty("bars").EnumerateArray().ToArray();
        Assert.Equal(40, bars.Length);
        for (int i = 0; i < bars.Length; i++)
        {
            double expectedY = top + ((bottom - top) * (1 - (double)((closes[i] - min) / (max - min))));
            Assert.InRange(Math.Abs(bars[i].GetProperty("closeYPx").GetDouble() - expectedY), 0, 0.006);
            Assert.Equal(up, Pixel(bitmap, bars[i].GetProperty("xPx").GetDouble(), bars[i].GetProperty("closeYPx").GetDouble()));
        }
    }

    [Fact]
    public async Task AnOverlayIsCalculatedOverTheWholeWindowSoItIsAlreadyWarmedUpAtTheFirstDrawnBar_AndEqualsSaCalculateIndicators()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument calculated = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_calculate_indicators",
            $"{{{Frame},\"indicators\":[{{\"id\":\"e\",\"type\":\"EMA\",\"parameters\":{{\"Period\":50}}}}],\"outputTailCount\":30}}"))!;
        decimal?[] ema = Values(McpTestSupport.Structured(calculated).GetProperty("results").GetProperty("e").GetProperty("series").GetProperty("EMA"));
        Assert.Equal(30, ema.Length);
        Assert.All(ema, v => Assert.NotNull(v));

        using JsonDocument response = await RenderAsync(dispatcher, ",\"barCount\":30,\"overlays\":[{\"id\":\"e\",\"type\":\"EMA\",\"parameters\":{\"Period\":50}}]");
        using SKBitmap bitmap = SKBitmap.Decode(PngOf(response));
        JsonElement result = McpTestSupport.Structured(response);
        JsonElement axes = result.GetProperty("axes");
        decimal min = axes.GetProperty("priceMin").GetDecimal();
        decimal max = axes.GetProperty("priceMax").GetDecimal();
        double top = axes.GetProperty("pricePlotTopPx").GetDouble();
        double bottom = axes.GetProperty("pricePlotBottomPx").GetDouble();
        SKColor line = AiChartImageStyle.Color(AiChartImageStyle.MovingAverageShortHex);
        JsonElement[] bars = result.GetProperty("bars").EnumerateArray().ToArray();

        // The first, a middle and the last drawn bar: the line passes through the row of the value of sa_calculate_indicators at that bar.
        foreach (int i in new[] { 0, 14, 29 })
        {
            double y = top + ((bottom - top) * (1 - (double)((ema[i]!.Value - min) / (max - min))));
            Assert.Equal(line, Pixel(bitmap, bars[i].GetProperty("xPx").GetDouble(), Math.Round(y, 2)));
        }

        JsonElement legend = result.GetProperty("legend");
        Assert.Equal(1, legend.GetArrayLength());
        Assert.Equal("e", legend[0].GetProperty("id").GetString());
        Assert.Equal(AiChartImageStyle.MovingAverageShortHex, legend[0].GetProperty("colorHex").GetString());
        Assert.Equal("Solid", legend[0].GetProperty("lineStyle").GetString());
    }

    [Fact]
    public async Task AnOscillatorGetsAPanelOfItsOwn_AndAnIndicatorInTheWrongListIsRefusedWithTheRightListNamed()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument good = await RenderAsync(dispatcher, ",\"oscillators\":[{\"id\":\"r\",\"type\":\"RSI\"}],\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"parameters\":{\"Period\":10}}]");
        Assert.False(McpTestSupport.IsError(good));
        JsonElement panels = McpTestSupport.Structured(good).GetProperty("panels");
        Assert.Equal(new[] { "price", "volume", "r" }, panels.EnumerateArray().Select(p => p.GetProperty("id").GetString()));
        Assert.Equal("Oscillator", panels[2].GetProperty("kind").GetString());

        using JsonDocument rsiAsOverlay = await RenderAsync(dispatcher, ",\"overlays\":[{\"id\":\"r\",\"type\":\"RSI\"}]");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(rsiAsOverlay));
        Assert.Equal("overlays[0].type", Param(rsiAsOverlay));
        Assert.Contains("oscillators", Hint(rsiAsOverlay));

        using JsonDocument smaAsOscillator = await RenderAsync(dispatcher, ",\"oscillators\":[{\"id\":\"s\",\"type\":\"SMA\"}]");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(smaAsOscillator));
        Assert.Equal("oscillators[0].type", Param(smaAsOscillator));
        Assert.Contains("overlays", Hint(smaAsOscillator));
    }

    [Theory]
    [InlineData("VolumeProfile")]
    [InlineData("GranvilleLaw")]
    public async Task ATypeTheChartDrawsInASpecialWayIsRefusedWithAHint(string type)
    {
        using JsonDocument response = await RenderAsync(await StartAsync(), $",\"overlays\":[{{\"id\":\"x\",\"type\":\"{type}\"}}]");

        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal("overlays[0].type", Param(response));
        Assert.Contains("sa_calculate_indicators", Hint(response));
    }

    [Fact]
    public async Task AnIndicatorThatLooksAheadIsRefusedWhereverItIsListed_AndTheHintNamesTheToolsThatCanHelp()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        const string zigzag = "{\"id\":\"zz\",\"type\":\"ZigZag\",\"parameters\":{\"Threshold\":3}}";

        using JsonDocument asOverlay = await RenderAsync(dispatcher, $",\"overlays\":[{zigzag}]");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(asOverlay));
        Assert.Equal("overlays[0].type", Param(asOverlay));
        Assert.Contains("'zz' (ZigZag) looks ahead", McpTestSupport.Structured(asOverlay).GetProperty("message").GetString());
        Assert.Contains("sa_calculate_indicators", Hint(asOverlay));
        Assert.Contains("nonCausalSeries", Hint(asOverlay));
        Assert.Contains("sa_analyze_market_structure", Hint(asOverlay));

        // Looking ahead is checked before the list: the right list is not suggested for an indicator that cannot be drawn anywhere.
        using JsonDocument asOscillator = await RenderAsync(dispatcher, $",\"oscillators\":[{zigzag}]");
        Assert.Equal("oscillators[0].type", Param(asOscillator));
        Assert.Contains("looks ahead", McpTestSupport.Structured(asOscillator).GetProperty("message").GetString());
        Assert.DoesNotContain("Put it in", Hint(asOscillator));
    }

    [Fact]
    public async Task AnIndicatorThatTakesAnInputThatLooksAheadIsRefusedAtTheKeyThatNamesTheInput()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        const string zigzag = "{\"id\":\"zz\",\"type\":\"ZigZag\"}";
        const string smaOfZigzag = "{\"id\":\"sma\",\"type\":\"SMA\",\"parameters\":{\"Period\":5},\"sourceIndicatorId\":\"zz\"}";

        // The array is checked from the front: the ZigZag itself first, the indicator that uses it when it comes first.
        using JsonDocument zigzagFirst = await RenderAsync(dispatcher, $",\"overlays\":[{zigzag},{smaOfZigzag}]");
        Assert.Equal("overlays[0].type", Param(zigzagFirst));

        using JsonDocument userFirst = await RenderAsync(dispatcher, $",\"overlays\":[{smaOfZigzag},{zigzag}]");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(userFirst));
        Assert.Equal("overlays[0].sourceIndicatorId", Param(userFirst));
        string message = McpTestSupport.Structured(userFirst).GetProperty("message").GetString()!;
        Assert.Contains("'sma' (SMA)", message);
        Assert.Contains("'zz' (ZigZag)", message);
        Assert.Contains("looks ahead", message);

        // Two steps away: the message still names the indicator that looks ahead, the param is the first input of the indicator that is refused.
        using JsonDocument twoSteps = await RenderAsync(
            dispatcher,
            $",\"overlays\":[{{\"id\":\"ema\",\"type\":\"EMA\",\"parameters\":{{\"Period\":5}},\"sourceIndicatorId\":\"sma\"}},{smaOfZigzag},{zigzag}]");
        Assert.Equal("overlays[0].sourceIndicatorId", Param(twoSteps));
        Assert.Contains("'zz' (ZigZag)", McpTestSupport.Structured(twoSteps).GetProperty("message").GetString());

        // The dynamic-period input is a chain too; the source input is named first when both look ahead.
        using JsonDocument dynamic = await RenderAsync(
            dispatcher,
            $",\"overlays\":[{{\"id\":\"sma\",\"type\":\"SMA\",\"parameters\":{{\"Period\":5}},\"dynamicPeriodIndicatorId\":\"zz\"}},{zigzag}]");
        Assert.Equal("overlays[0].dynamicPeriodIndicatorId", Param(dynamic));
        using JsonDocument both = await RenderAsync(
            dispatcher,
            $",\"overlays\":[{{\"id\":\"sma\",\"type\":\"SMA\",\"parameters\":{{\"Period\":5}},\"sourceIndicatorId\":\"zz\",\"dynamicPeriodIndicatorId\":\"zz\"}},{zigzag}]");
        Assert.Equal("overlays[0].sourceIndicatorId", Param(both));

        // A chain of indicators that look back only is still drawn.
        using JsonDocument causal = await RenderAsync(
            dispatcher,
            ",\"barCount\":30,\"overlays\":[{\"id\":\"ema\",\"type\":\"EMA\",\"parameters\":{\"Period\":5}},{\"id\":\"sma\",\"type\":\"SMA\",\"parameters\":{\"Period\":5},\"sourceIndicatorId\":\"ema\"}]");
        Assert.False(McpTestSupport.IsError(causal));
    }

    [Fact]
    public async Task AnIndicatorThatCannotBeDrawnIsRefusedBeforeTheSymbolIsLookedUp()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        // An unknown symbol would be SYMBOL_NOT_FOUND once the symbol is looked up; the structure of the request is judged first, so no stored data is touched.
        using JsonDocument lookAhead = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_render_chart_image",
            "{\"symbol\":\"NOSUCH\",\"timeFrame\":\"D1\",\"overlays\":[{\"id\":\"zz\",\"type\":\"ZigZag\"}]}"))!;
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(lookAhead));
        Assert.Equal("overlays[0].type", Param(lookAhead));

        using JsonDocument wrongList = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_render_chart_image",
            "{\"symbol\":\"NOSUCH\",\"timeFrame\":\"D1\",\"overlays\":[{\"id\":\"r\",\"type\":\"RSI\"}]}"))!;
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(wrongList));

        using JsonDocument plain = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", "{\"symbol\":\"NOSUCH\",\"timeFrame\":\"D1\"}"))!;
        Assert.Equal(ToolErrorCodes.SymbolNotFound, McpTestSupport.ErrorCodeOf(plain));
    }

    [Fact]
    public async Task AnIndicatorWithItsOwnTimeFrameOrASecondSymbolOrASiblingToolArgumentIsRefused()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument ownFrame = await RenderAsync(dispatcher, ",\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"timeFrame\":\"W1\"}]");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(ownFrame));

        using JsonDocument crossTicker = await RenderAsync(dispatcher, ",\"oscillators\":[{\"id\":\"c\",\"type\":\"Correlation\",\"parameters\":{\"ComparisonSymbol\":\"MSFT\"}}]");
        Assert.True(McpTestSupport.IsError(crossTicker));
        Assert.Equal("oscillators[0].type", Param(crossTicker));

        using JsonDocument misnamed = await RenderAsync(dispatcher, ",\"indicators\":[{\"id\":\"s\",\"type\":\"SMA\"}]");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(misnamed));
        Assert.Contains("overlays", Hint(misnamed));

        using JsonDocument derived = await RenderAsync(dispatcher, ",\"derived\":[]");
        Assert.Contains("sa_calculate_indicators", Hint(derived));
    }

    [Fact]
    public async Task TooManyBarsForTheWidthIsRefusedAndTheHintStatesWhatFits()
    {
        using JsonDocument response = await RenderAsync(await StartAsync(), ",\"barCount\":300");

        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal("barCount", Param(response));
        // Width 1200: plot 1116 px, 4 px per bar -> 279 bars fit; 300 bars need 300 x 4 + 84 = 1284.
        Assert.Contains("at most 279", Hint(response));
        Assert.Contains("width 1284", Hint(response));
    }

    [Fact]
    public async Task ABarCountThatNeedsMoreThanTheWidthLimitSaysOnlyToReduceTheBarCount()
    {
        using JsonDocument response = await RenderAsync(await StartAsync(), ",\"barCount\":500,\"width\":1920");

        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
        Assert.Contains("Reduce barCount", Hint(response));
        Assert.DoesNotContain("increase width", Hint(response));
    }

    [Fact]
    public async Task AHeightThatCannotHoldThePanelsIsRefusedAndTheHintStatesTheHeightThatDoes()
    {
        int required = AiChartLayout.CheckSize(1200, 100, 200, true, 2).MinHeightPx;
        string oscillators = ",\"oscillators\":[{\"id\":\"r\",\"type\":\"RSI\"},{\"id\":\"m\",\"type\":\"MACD\"}]";
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument tooLow = await RenderAsync(dispatcher, $",\"height\":{required - 1}{oscillators}");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(tooLow));
        Assert.Equal("height", Param(tooLow));
        Assert.Contains($"height {required}", Hint(tooLow));

        using JsonDocument enough = await RenderAsync(dispatcher, $",\"height\":{required}{oscillators}");
        Assert.False(McpTestSupport.IsError(enough));
        Assert.Equal(4, McpTestSupport.Structured(enough).GetProperty("panels").GetArrayLength());
    }

    [Fact]
    public async Task ASizeBelowTheStyleMinimumOrALookbackBelowTheBarCountIsRefused()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument narrow = await RenderAsync(dispatcher, ",\"width\":100");
        Assert.True(McpTestSupport.IsError(narrow));
        using JsonDocument low = await RenderAsync(dispatcher, ",\"height\":100");
        Assert.True(McpTestSupport.IsError(low));

        using JsonDocument lookback = await RenderAsync(dispatcher, ",\"barCount\":50,\"lookbackBars\":10");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(lookback));
        Assert.Equal("lookbackBars", Param(lookback));
    }

    [Fact]
    public async Task AMarkerMustNameTheDateOfADrawnBarExactly_AndIsDrawnUnderTheLowOfItsBar()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        string drawnDate = LastDay.AddDays(-10).ToString("yyyy-MM-dd");
        string outsideDate = LastDay.AddDays(-100).ToString("yyyy-MM-dd");

        using JsonDocument outside = await RenderAsync(dispatcher, $",\"barCount\":30,\"markers\":[{{\"date\":\"{outsideDate}\",\"side\":\"Buy\"}}]");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(outside));
        Assert.Equal("markers[0].date", Param(outside));
        Assert.Contains(LastDay.AddDays(-29).ToString("yyyy-MM-dd"), Hint(outside));
        Assert.Contains(LastDay.ToString("yyyy-MM-dd"), Hint(outside));

        using JsonDocument malformed = await RenderAsync(dispatcher, ",\"barCount\":30,\"markers\":[{\"date\":\"10/02/2025\",\"side\":\"Buy\"}]");
        Assert.Equal("markers[0].date", Param(malformed));

        using JsonDocument drawn = await RenderAsync(dispatcher, $",\"barCount\":30,\"markers\":[{{\"date\":\"{drawnDate}\",\"side\":\"Buy\"}}]");
        using SKBitmap bitmap = SKBitmap.Decode(PngOf(drawn));
        JsonElement result = McpTestSupport.Structured(drawn);
        JsonElement bar = result.GetProperty("bars").EnumerateArray().Single(b => b.GetProperty("date").GetString() == drawnDate);
        Assert.Equal(bar.GetProperty("index").GetInt32(), result.GetProperty("markers")[0].GetProperty("barIndex").GetInt32());
        double markerY = Math.Floor(bar.GetProperty("lowYPx").GetDouble()) + 1 + AiChartImageStyle.MarkerGapPx + 4;
        Assert.Equal(AiChartImageStyle.Color(AiChartImageStyle.SignalHex), Pixel(bitmap, bar.GetProperty("xPx").GetDouble(), markerY));
    }

    [Fact]
    public async Task TheEndDateEndsTheWindow_AndWithoutVolumeThereIsOnePanel()
    {
        string endDate = LastDay.AddDays(-20).ToString("yyyy-MM-dd");

        using JsonDocument response = await RenderAsync(await StartAsync(), $",\"barCount\":10,\"endDate\":\"{endDate}\",\"includeVolume\":false,\"background\":\"LightGray\"");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(endDate, result.GetProperty("lastBarDate").GetString());
        Assert.Equal(endDate, result.GetProperty("endDate").GetString());
        Assert.Equal(1, result.GetProperty("panels").GetArrayLength());
        Assert.Equal("LightGray", result.GetProperty("background").GetString());
        using SKBitmap bitmap = SKBitmap.Decode(PngOf(response));
        Assert.Equal(SKColor.Parse(AiChartImageStyle.BackgroundLightGrayHex), bitmap.GetPixel(0, 0));
    }

    [Fact]
    public async Task BarsBeyondTheListingLimitAreCountedNeverSilentlyDropped()
    {
        using JsonDocument response = await RenderAsync(await StartAsync(("MaxImageBarsListed", "10")), ",\"barCount\":40");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(40, result.GetProperty("barCountDrawn").GetInt32());
        Assert.Equal(10, result.GetProperty("bars").GetArrayLength());
        Assert.Equal(30, result.GetProperty("barsOmittedCount").GetInt32());
        Assert.Equal(39, result.GetProperty("bars")[9].GetProperty("index").GetInt32());
    }

    [Fact]
    public async Task AnImageOverTheResponseSizeLimitIsRefusedAndNothingIsCut()
    {
        // 400 bars at 1920 x 1200 with volume: the PNG alone is larger than the 64 KiB band minimum once Base64 encoded.
        using JsonDocument response = await RenderAsync(await StartAsync(("MaxResponseBytes", "65536")), ",\"barCount\":400,\"width\":1920,\"height\":1200");

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(1, McpTestSupport.Result(response).GetProperty("content").GetArrayLength());
    }

    [Fact]
    public async Task TheSameRequestGivesTheSamePngAndAnUnknownSymbolIsAnOrdinaryError()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument first = await RenderAsync(dispatcher, ",\"barCount\":60,\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"parameters\":{\"Period\":5}}]");
        using JsonDocument second = await RenderAsync(dispatcher, ",\"barCount\":60,\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"parameters\":{\"Period\":5}}]");
        Assert.Equal(PngOf(first), PngOf(second));

        using JsonDocument unknown = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", "{\"symbol\":\"NOSUCH\",\"timeFrame\":\"D1\"}"))!;
        Assert.Equal(ToolErrorCodes.SymbolNotFound, McpTestSupport.ErrorCodeOf(unknown));
    }

    [Fact]
    public async Task AnIndicatorWithNoValueInTheDrawnWindowIsNamedInTheNotesAndNotDrawn()
    {
        // SMA(5000) needs more bars than are stored: every value is null, so there is nothing to draw.
        using JsonDocument response = await RenderAsync(await StartAsync(), ",\"barCount\":30,\"overlays\":[{\"id\":\"long\",\"type\":\"SMA\",\"parameters\":{\"Period\":5000}}]");

        if (McpTestSupport.IsError(response))
        {
            // A period above the parameter's own range is refused by the binder; either way nothing is silently drawn.
            Assert.Equal(ToolErrorCodes.InvalidIndicatorParameter, McpTestSupport.ErrorCodeOf(response));
            return;
        }

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(0, result.GetProperty("legend").GetArrayLength());
        Assert.Contains(result.GetProperty("notes").EnumerateArray(), n => n.GetString()!.Contains("'long'", StringComparison.Ordinal));
    }

    [Fact]
    public void TheToolIsListedAsAnImageToolWithItsLimitsInTheSchema()
    {
        var limits = new StockAnalyzer.McpServer.Limits.McpLimits();
        var tool = (IMcpTool)new RenderChartImageTool(new EmptyReadOnlyStockAnalyzerGateway(), null!, null!, null!, null!, limits);

        using JsonDocument schema = JsonDocument.Parse(tool.InputSchemaJson);
        JsonElement properties = schema.RootElement.GetProperty("properties");
        Assert.True(tool is IMcpImageTool);
        Assert.Equal(limits.MaxChartImageWidth, properties.GetProperty("width").GetProperty("maximum").GetInt64());
        Assert.Equal(limits.DefaultChartImageHeight, properties.GetProperty("height").GetProperty("default").GetInt64());
        Assert.Equal(limits.DefaultChartImageBars, properties.GetProperty("barCount").GetProperty("default").GetInt64());
        Assert.Equal(new[] { "symbol", "timeFrame" }, schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.True(properties.TryGetProperty("style", out _));
        Assert.True(properties.TryGetProperty("themeMode", out _));
        Assert.True(properties.TryGetProperty("includeHeader", out _));
    }

    [Fact]
    public void DescriptionAndCompactHintStayPureAsciiAndWithinByteBudget()
    {
        var limits = new StockAnalyzer.McpServer.Limits.McpLimits();
        var tool = new RenderChartImageTool(new EmptyReadOnlyStockAnalyzerGateway(), null!, null!, null!, null!, limits);

        Assert.All(tool.Description, ch => Assert.True(ch < 128));
        Assert.True(Encoding.UTF8.GetByteCount(tool.Description) <= 316, $"Description was {Encoding.UTF8.GetByteCount(tool.Description)} bytes.");
        Assert.Contains(ToolJson.DocLink(tool.Name), tool.Description, StringComparison.Ordinal);

        Assert.NotNull(tool.CompactUsageHint);
        Assert.All(tool.CompactUsageHint!, ch => Assert.True(ch < 128));
        Assert.True(Encoding.UTF8.GetByteCount(tool.CompactUsageHint!) <= 160);
    }

    [Fact]
    public async Task AiRecognitionV1NeverTouchesAppearanceSourceAndOmitsUserSettingsKeys()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument implicitDefault = await RenderAsync(dispatcher, ",\"barCount\":30");
        using JsonDocument explicitV1 = await RenderAsync(dispatcher, ",\"barCount\":30,\"style\":\"AiRecognitionV1\"");

        Assert.Equal(0, appearance.CallCount);
        Assert.False(McpTestSupport.IsError(implicitDefault));
        Assert.False(McpTestSupport.IsError(explicitV1));
        Assert.Equal(PngOf(implicitDefault), PngOf(explicitV1));

        JsonElement result = McpTestSupport.Structured(implicitDefault);
        Assert.Equal("AiRecognitionV1", result.GetProperty("style").GetString());
        Assert.False(result.TryGetProperty("styleHash", out _));
        Assert.False(result.TryGetProperty("resolvedFontFamily", out _));
        Assert.False(result.TryGetProperty("dataAsOf", out _));
        Assert.False(result.TryGetProperty("appliedIndicators", out _));
        Assert.False(result.TryGetProperty("drawnObjectCount", out _));
    }

    [Fact]
    public async Task AiRecognitionV1AllowsIncludeHeaderFalseWithoutTouchingAppearanceSource()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument baseline = await RenderAsync(dispatcher, ",\"barCount\":30");
        using JsonDocument withHeaderFalse = await RenderAsync(dispatcher, ",\"barCount\":30,\"includeHeader\":false");

        Assert.Equal(0, appearance.CallCount);
        Assert.False(McpTestSupport.IsError(withHeaderFalse));
        Assert.Equal(PngOf(baseline), PngOf(withHeaderFalse));
    }

    [Fact]
    public async Task AiRecognitionV1RejectsThemeModeAndIncludeHeaderTrue()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument withThemeMode = await RenderAsync(dispatcher, ",\"barCount\":30,\"themeMode\":\"Dark\"");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(withThemeMode));
        Assert.Equal("themeMode", Param(withThemeMode));

        using JsonDocument withHeader = await RenderAsync(dispatcher, ",\"barCount\":30,\"includeHeader\":true");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(withHeader));
        Assert.Equal("includeHeader", Param(withHeader));
        Assert.Equal(0, appearance.CallCount);
    }

    [Fact]
    public async Task UserSettingsRejectsMutuallyExclusiveBackgroundAndThemeMode()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument response = await RenderAsync(dispatcher, ",\"barCount\":30,\"style\":\"UserSettings\",\"background\":\"White\",\"themeMode\":\"Dark\"");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal("themeMode", Param(response));
        Assert.Equal(0, appearance.CallCount);
    }

    [Fact]
    public async Task UserSettingsBackgroundWithoutThemeModeMapsToLightTheme()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument response = await RenderAsync(dispatcher, ",\"barCount\":30,\"style\":\"UserSettings\",\"background\":\"LightGray\"");
        Assert.False(McpTestSupport.IsError(response));
        Assert.Equal(1, appearance.CallCount);
        Assert.Equal(ChartAppearanceThemeRequest.Light, appearance.LastThemeRequest);
        Assert.Equal("light", McpTestSupport.Structured(response).GetProperty("background").GetString());
    }

    [Fact]
    public async Task UserSettingsIncludeHeaderFalseOmitsHeaderOffset()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument withHeader = await RenderAsync(dispatcher, ",\"barCount\":30,\"style\":\"UserSettings\",\"themeMode\":\"Dark\",\"includeHeader\":true");
        using JsonDocument withoutHeader = await RenderAsync(dispatcher, ",\"barCount\":30,\"style\":\"UserSettings\",\"themeMode\":\"Dark\",\"includeHeader\":false");

        Assert.False(McpTestSupport.IsError(withHeader));
        Assert.False(McpTestSupport.IsError(withoutHeader));

        double topWithHeader = McpTestSupport.Structured(withHeader).GetProperty("panels")[0].GetProperty("topPx").GetDouble();
        double topWithoutHeader = McpTestSupport.Structured(withoutHeader).GetProperty("panels")[0].GetProperty("topPx").GetDouble();
        Assert.Equal(AiChartImageStyle.MarginTopPx, topWithoutHeader);
        Assert.True(topWithHeader > topWithoutHeader, $"Expected header offset: withHeader={topWithHeader}, withoutHeader={topWithoutHeader}");
    }

    [Fact]
    public async Task UserSettingsIncludeHeaderTrueRejectsHeightThatFitsOnlyWithoutHeader()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        // Height 240 fits price + volume without header (min 240), but cannot fit with the 52 px header (min 292).
        using JsonDocument withoutHeader = await RenderAsync(dispatcher, ",\"barCount\":30,\"height\":240,\"style\":\"UserSettings\",\"themeMode\":\"Dark\",\"includeHeader\":false");
        Assert.False(McpTestSupport.IsError(withoutHeader));

        using JsonDocument withHeader = await RenderAsync(dispatcher, ",\"barCount\":30,\"height\":240,\"style\":\"UserSettings\",\"themeMode\":\"Dark\",\"includeHeader\":true");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(withHeader));
        Assert.Equal("height", Param(withHeader));
        Assert.Contains("includeHeader", Hint(withHeader), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UserSettingsLoadsSnapshotOnceRendersDarkThemeAndEmitsVerificationFields()
    {
        var appearance = new CountingChartAppearanceSource(
            bullishHex: "#22AA44",
            bearishHex: "#DD3355",
            warnings: new[] { "APPEARANCE_FALLBACK_TEST" });
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument response = await RenderAsync(
            dispatcher,
            ",\"barCount\":30,\"style\":\"UserSettings\",\"themeMode\":\"Dark\",\"overlays\":[{\"id\":\"s10\",\"type\":\"SMA\",\"parameters\":{\"Period\":10},\"color\":\"#FFAA00\"}],\"oscillators\":[{\"id\":\"r14\",\"type\":\"RSI\",\"parameters\":{\"Period\":14},\"seriesColors\":{\"Main\":\"#00CCFF\"}}]");

        Assert.False(McpTestSupport.IsError(response));
        Assert.Equal(1, appearance.CallCount);
        Assert.Equal(ChartAppearanceThemeRequest.Dark, appearance.LastThemeRequest);

        byte[] png = PngOf(response);
        using SKBitmap bitmap = SKBitmap.Decode(png);
        Assert.Equal(1200, bitmap.Width);
        Assert.Equal(800, bitmap.Height);

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal("UserSettings", result.GetProperty("style").GetString());
        Assert.Equal("dark", result.GetProperty("background").GetString());
        Assert.Equal("#22AA44", result.GetProperty("colors").GetProperty("upHex").GetString());
        Assert.Equal("#DD3355", result.GetProperty("colors").GetProperty("downHex").GetString());
        Assert.Equal(64, result.GetProperty("styleHash").GetString()!.Length);
        Assert.Equal("system-default", result.GetProperty("resolvedFontFamily").GetString());
        Assert.Equal(LastDay.ToString("yyyy-MM-dd"), result.GetProperty("dataAsOf").GetString());
        Assert.Equal(new[] { "s10", "r14" }, result.GetProperty("appliedIndicators").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(0, result.GetProperty("drawnObjectCount").GetInt32());
        Assert.Contains("APPEARANCE_FALLBACK_TEST", result.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()));

        JsonElement legend = result.GetProperty("legend");
        Assert.Equal("#FFAA00", legend[0].GetProperty("colorHex").GetString());
        Assert.Equal("#00CCFF", legend[1].GetProperty("colorHex").GetString());
    }

    [Fact]
    public async Task UserSettingsStyleHashIsInvariantToConfiguredFontFamilyAndParameterCasing()
    {
        var appearanceA = new CountingChartAppearanceSource();
        var appearanceB = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcherA = await StartWithAppearanceAsync(appearanceA, ("ChartImageFontFamily", "Arial"));
        McpMessageDispatcher dispatcherB = await StartWithAppearanceAsync(appearanceB, ("ChartImageFontFamily", "Yu Gothic UI"));

        using JsonDocument respA = await RenderAsync(dispatcherA, ",\"barCount\":30,\"style\":\"UserSettings\",\"themeMode\":\"Light\",\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"parameters\":{\"Period\":25}}]");
        using JsonDocument respB = await RenderAsync(dispatcherB, ",\"barCount\":30,\"style\":\"UserSettings\",\"themeMode\":\"Light\",\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"parameters\":{\"period\":25}}]");

        JsonElement resA = McpTestSupport.Structured(respA);
        JsonElement resB = McpTestSupport.Structured(respB);
        Assert.Equal(resA.GetProperty("styleHash").GetString(), resB.GetProperty("styleHash").GetString());
        Assert.Equal("Arial", resA.GetProperty("resolvedFontFamily").GetString());
        Assert.Equal("Yu Gothic UI", resB.GetProperty("resolvedFontFamily").GetString());
        Assert.Equal("light", resA.GetProperty("background").GetString());
    }

    [Theory]
    [InlineData(",\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"color\":\"not-a-color\"}]", "overlays[0].color")]
    [InlineData(",\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"color\":\"#00FF0000\"}]", "overlays[0].color")]
    [InlineData(",\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"seriesColors\":{\"SMA\":\"#123\"}}]", "overlays[0].seriesColors.SMA")]
    [InlineData(",\"oscillators\":[{\"id\":\"r\",\"type\":\"RSI\",\"seriesColors\":{\"RSI\":123}}]", "oscillators[0].seriesColors.RSI")]
    public async Task InvalidIndicatorColorOverridesAreRejected(string extra, string expectedParam)
    {
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(new CountingChartAppearanceSource());

        using JsonDocument response = await RenderAsync(dispatcher, $",\"barCount\":30,\"style\":\"UserSettings\"{extra}");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(expectedParam, Param(response));
    }

    [Fact]
    public async Task DuplicateCaseFoldedSeriesColorsKeysAreRejected()
    {
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(new CountingChartAppearanceSource());

        using JsonDocument response = await RenderAsync(
            dispatcher,
            ",\"barCount\":30,\"style\":\"UserSettings\",\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"seriesColors\":{\"SMA\":\"#FF0000\",\"sma\":\"#00FF00\"}}]");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal("overlays[0].seriesColors", Param(response));
    }

    [Fact]
    public async Task OversizedOrControlCharSeriesColorsKeyIsRejected()
    {
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(new CountingChartAppearanceSource());
        string longKey = new('K', 65);

        using JsonDocument oversized = await RenderAsync(
            dispatcher,
            $",\"barCount\":30,\"style\":\"UserSettings\",\"overlays\":[{{\"id\":\"s\",\"type\":\"SMA\",\"seriesColors\":{{\"{longKey}\":\"#FF0000\"}}}}]");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(oversized));
        Assert.Equal("overlays[0].seriesColors", Param(oversized));
        Assert.DoesNotContain(longKey, McpTestSupport.Structured(oversized).GetProperty("message").GetString()!, StringComparison.Ordinal);

        using JsonDocument withControl = await RenderAsync(
            dispatcher,
            ",\"barCount\":30,\"style\":\"UserSettings\",\"overlays\":[{\"id\":\"s\",\"type\":\"SMA\",\"seriesColors\":{\"SM\\u0007A\":\"#FF0000\"}}]");
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(withControl));
        Assert.Equal("overlays[0].seriesColors", Param(withControl));
    }

    [Fact]
    public async Task UserSettingsMapsAppearanceDataUnavailableWithoutLeakingFilePath()
    {
        var appearance = new CountingChartAppearanceSource(throwOnLoad: true);
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument response = await RenderAsync(dispatcher, ",\"barCount\":30,\"style\":\"UserSettings\"");
        Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(response));
        string message = McpTestSupport.Structured(response).GetProperty("message").GetString()!;
        Assert.DoesNotContain("secret_path", message, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CountingChartAppearanceSource : IReadOnlyChartAppearanceSource
    {
        private readonly string? _bullishHex;
        private readonly string? _bearishHex;
        private readonly IReadOnlyList<string> _warnings;
        private readonly bool _throwOnLoad;

        public CountingChartAppearanceSource(
            string? bullishHex = null,
            string? bearishHex = null,
            IReadOnlyList<string>? warnings = null,
            bool throwOnLoad = false)
        {
            _bullishHex = bullishHex;
            _bearishHex = bearishHex;
            _warnings = warnings ?? Array.Empty<string>();
            _throwOnLoad = throwOnLoad;
        }

        public int CallCount { get; private set; }

        public ChartAppearanceThemeRequest? LastThemeRequest { get; private set; }

        public Task<ChartAppearanceSnapshot> LoadSnapshotAsync(
            ChartAppearanceThemeRequest themeRequest = ChartAppearanceThemeRequest.Current,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastThemeRequest = themeRequest;
            if (_throwOnLoad)
            {
                throw new DataUnavailableException(@"Corrupt file at C:\secret_path\user_theme.json");
            }

            AppThemeMode effectiveMode = themeRequest == ChartAppearanceThemeRequest.Light
                ? AppThemeMode.Light
                : AppThemeMode.Dark;
            ThemeColors colors = effectiveMode == AppThemeMode.Light ? ThemeColors.Light : ThemeColors.Dark;
            GlobalChartSettings settings = new GlobalChartSettings
            {
                CandlestickBullishColor = _bullishHex ?? ChartSettingsConstants.DefaultBullishColor,
                CandlestickBearishColor = _bearishHex ?? ChartSettingsConstants.DefaultBearishColor,
            };

            return Task.FromResult(new ChartAppearanceSnapshot(
                settings,
                effectiveMode,
                colors,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(),
                _warnings));
        }
    }

    [Fact]
    public async Task AspectRatioPer100_WidthAndHeightAnchors_ComputesExactDimensionsAndRejectsViolations()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        // Anchor = Width (1000), R = 50 -> 1000x500
        using (JsonDocument widthAnchor = await RenderAsync(dispatcher, ",\"barCount\":30,\"width\":1000,\"aspectRatioPer100\":50"))
        {
            Assert.False(McpTestSupport.IsError(widthAnchor), McpTestSupport.Structured(widthAnchor).ToString());
            using SKBitmap bmp = SKBitmap.Decode(PngOf(widthAnchor));
            Assert.Equal(1000, bmp.Width);
            Assert.Equal(500, bmp.Height);
        }

        // Anchor = Height (540), R = 56.25 -> 960x540
        using (JsonDocument heightAnchor = await RenderAsync(dispatcher, ",\"barCount\":30,\"height\":540,\"aspectRatioPer100\":56.25"))
        {
            Assert.False(McpTestSupport.IsError(heightAnchor), McpTestSupport.Structured(heightAnchor).ToString());
            using SKBitmap bmp = SKBitmap.Decode(PngOf(heightAnchor));
            Assert.Equal(960, bmp.Width);
            Assert.Equal(540, bmp.Height);
        }

        // UserSettings with includeHeader=true preserves exact 1000x500 PNG output
        using (JsonDocument withHeader = await RenderAsync(dispatcher, ",\"barCount\":30,\"style\":\"UserSettings\",\"includeHeader\":true,\"width\":1000,\"aspectRatioPer100\":50"))
        {
            Assert.False(McpTestSupport.IsError(withHeader), McpTestSupport.Structured(withHeader).ToString());
            using SKBitmap bmp = SKBitmap.Decode(PngOf(withHeader));
            Assert.Equal(1000, bmp.Width);
            Assert.Equal(500, bmp.Height);
        }

        // Both width and height specified -> INVALID_ARGUMENT
        using (JsonDocument both = await RenderAsync(dispatcher, ",\"barCount\":30,\"width\":1000,\"height\":500,\"aspectRatioPer100\":50"))
        {
            Assert.True(McpTestSupport.IsError(both));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(both));
            Assert.Equal("aspectRatioPer100", Param(both));
        }

        // Neither width nor height specified -> INVALID_ARGUMENT
        using (JsonDocument neither = await RenderAsync(dispatcher, ",\"barCount\":30,\"aspectRatioPer100\":50"))
        {
            Assert.True(McpTestSupport.IsError(neither));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(neither));
            Assert.Equal("aspectRatioPer100", Param(neither));
        }

        // Out-of-range R (< 10 or > 1000) -> INVALID_ARGUMENT
        using (JsonDocument lowR = await RenderAsync(dispatcher, ",\"barCount\":30,\"width\":1000,\"aspectRatioPer100\":9.5"))
        {
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(lowR));
            Assert.Equal("aspectRatioPer100", Param(lowR));
        }

        using (JsonDocument highR = await RenderAsync(dispatcher, ",\"barCount\":30,\"width\":1000,\"aspectRatioPer100\":1000.5"))
        {
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(highR));
            Assert.Equal("aspectRatioPer100", Param(highR));
        }

        // Derived height > MaxChartImageHeight (1200) -> LIMIT_EXCEEDED (never silently clamped)
        using (JsonDocument tooTall = await RenderAsync(dispatcher, ",\"barCount\":30,\"width\":1500,\"aspectRatioPer100\":100"))
        {
            Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(tooTall));
            Assert.Equal("aspectRatioPer100", Param(tooTall));
        }

        // Derived height < MinImageHeightPx (240) -> INVALID_ARGUMENT (never silently clamped)
        using (JsonDocument tooShort = await RenderAsync(dispatcher, ",\"barCount\":30,\"width\":1000,\"aspectRatioPer100\":10"))
        {
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(tooShort));
            Assert.Equal("aspectRatioPer100", Param(tooShort));
        }
    }

    [Fact]
    public async Task SparklinePreset_RendersCompactNormalizedChartWithTransparentBackgroundAndThemeMode()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument response = await RenderAsync(
            dispatcher,
            ",\"style\":\"UserSettings\",\"preset\":\"Sparkline\",\"background\":\"Transparent\",\"themeMode\":\"Dark\"");

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        byte[] png = PngOf(response);
        using SKBitmap bitmap = SKBitmap.Decode(png);
        Assert.Equal(160, bitmap.Width);
        Assert.Equal(40, bitmap.Height);
        Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal("Transparent", result.GetProperty("background").GetString());
        Assert.Equal(60, result.GetProperty("barCountDrawn").GetInt32());
        Assert.True(result.GetProperty("normalizationBaseClose").GetDecimal() > 0m);
        Assert.Equal(100m, result.GetProperty("resolvedBaseline").GetDecimal());
    }

    [Theory]
    [InlineData(",\"preset\":\"Sparkline\"")]
    [InlineData(",\"background\":\"Transparent\"")]
    [InlineData(",\"background\":\"#F7EEE3\"")]
    [InlineData(",\"seriesType\":\"CloseLine\"")]
    [InlineData(",\"normalize\":\"Index100\"")]
    [InlineData(",\"minBarsToRender\":5")]
    public async Task AiRecognitionV1_RejectsFrozenExtensionArguments(string extra)
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument response = await RenderAsync(dispatcher, $",\"barCount\":30,\"style\":\"AiRecognitionV1\"{extra}");
        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
    }

    [Fact]
    public async Task StandaloneIndicator_SeriesTypeNone_RendersSingleOverlayAndRejectsVolumeTrue()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using (JsonDocument ok = await RenderAsync(
            dispatcher,
            ",\"barCount\":40,\"style\":\"UserSettings\",\"seriesType\":\"None\",\"yAxisScaleMode\":\"IndicatorAuto\",\"overlays\":[{\"id\":\"sma20\",\"type\":\"SMA\",\"parameters\":{\"Period\":20}}]"))
        {
            Assert.False(McpTestSupport.IsError(ok), McpTestSupport.Structured(ok).ToString());
            using SKBitmap bmp = SKBitmap.Decode(PngOf(ok));
            Assert.Equal(1200, bmp.Width);
            Assert.Equal(800, bmp.Height);
        }

        using (JsonDocument badVol = await RenderAsync(
            dispatcher,
            ",\"barCount\":40,\"style\":\"UserSettings\",\"seriesType\":\"None\",\"includeVolume\":true,\"overlays\":[{\"id\":\"sma20\",\"type\":\"SMA\",\"parameters\":{\"Period\":20}}]"))
        {
            Assert.True(McpTestSupport.IsError(badVol));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(badVol));
        }
    }

    [Fact]
    public async Task UserSettings_CustomOpaqueHexBackground_RendersNormalizedHexWithExplicitThemeAndRejectsInvalidHex()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument response = await RenderAsync(
            dispatcher,
            ",\"style\":\"UserSettings\",\"preset\":\"Sparkline\",\"background\":\"#f7eee3\",\"themeMode\":\"Dark\"");

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        byte[] png = PngOf(response);
        using SKBitmap bitmap = SKBitmap.Decode(png);
        SKColor corner = bitmap.GetPixel(1, 1);
        Assert.Equal(255, corner.Alpha);
        Assert.Equal(0xF7, corner.Red);
        Assert.Equal(0xEE, corner.Green);
        Assert.Equal(0xE3, corner.Blue);

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal("#F7EEE3", result.GetProperty("background").GetString());
        Assert.True(result.GetProperty("colors").TryGetProperty("upHex", out _));

        foreach (string badBg in new[] { "#FFF", "#FF112233", " #F7EEE3", "red", "white" })
        {
            using JsonDocument badResp = await RenderAsync(
                dispatcher,
                $",\"style\":\"UserSettings\",\"background\":\"{badBg}\"");
            Assert.True(McpTestSupport.IsError(badResp));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(badResp));
        }
    }

    [Fact]
    public async Task Evidence_LiteralOmitsDerivedFrom_AndSyntheticCarriesBoundedDerivedFromAndRenderConditions()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument literalResp = await RenderAsync(dispatcher, ",\"barCount\":20");
        Assert.False(McpTestSupport.IsError(literalResp), McpTestSupport.Structured(literalResp).ToString());
        JsonElement lit = McpTestSupport.Structured(literalResp);
        Assert.Equal("unknown", lit.GetProperty("priceAdjustment").GetProperty("split").GetString());
        Assert.Equal("unknown", lit.GetProperty("priceAdjustment").GetProperty("dividend").GetString());
        Assert.False(lit.TryGetProperty("derivedFrom", out _));
        JsonElement litCond = lit.GetProperty("renderConditions");
        Assert.Equal("#FFFFFF", litCond.GetProperty("background").GetString());
        Assert.Equal("Candlestick", litCond.GetProperty("seriesType").GetString());
        Assert.False(litCond.TryGetProperty("preset", out _));
        Assert.Equal("None", litCond.GetProperty("normalize").GetString());
        Assert.Equal("Fixed", litCond.GetProperty("themeMode").GetString());

        DateTime asOf = LastDay.AddDays(-5);
        string asOfStr = asOf.ToString("yyyy-MM-dd");
        using JsonDocument synthResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_render_chart_image",
            $$$"""{"symbol":"MSFT * MSFT","timeFrame":"D1","endDate":"{{{asOfStr}}}","style":"UserSettings","preset":"Sparkline","background":"#f7eee3","themeMode":"Dark"}"""))!;
        Assert.False(McpTestSupport.IsError(synthResp), McpTestSupport.Structured(synthResp).ToString());
        JsonElement syn = McpTestSupport.Structured(synthResp);
        JsonElement derived = syn.GetProperty("derivedFrom");
        Assert.Equal("MSFT * MSFT", derived.GetProperty("expression").GetString());
        Assert.Equal("*", derived.GetProperty("operator").GetString());
        Assert.Equal("MSFT", derived.GetProperty("leftSymbol").GetString());
        Assert.Equal("MSFT", derived.GetProperty("rightSymbol").GetString());
        Assert.Equal("StrictInnerJoin", derived.GetProperty("alignmentMode").GetString());
        Assert.Equal("MSFT", derived.GetProperty("adoptedTimelineSymbol").GetString());
        Assert.Equal(asOfStr, derived.GetProperty("leftLatestDate").GetString());
        Assert.Equal(asOfStr, derived.GetProperty("rightLatestDate").GetString());

        JsonElement synCond = syn.GetProperty("renderConditions");
        Assert.Equal("#F7EEE3", synCond.GetProperty("background").GetString());
        Assert.Equal("CloseLine", synCond.GetProperty("seriesType").GetString());
        Assert.Equal("Sparkline", synCond.GetProperty("preset").GetString());
        Assert.Equal("Index100", synCond.GetProperty("normalize").GetString());
        Assert.Equal("Dark", synCond.GetProperty("themeMode").GetString());

        // When endDate is omitted, staggered leg latest dates must reflect each constituent's actual stored latest date,
        // and allowUnregistered must succeed even when barCount (e.g. 5) or HasStoredBarsAsync(1) spans lagged leg tails.
        DateTime laggedLastDay = LastDay.AddDays(-10);
        var laggedBars = Enumerable.Range(0, StoredDays - 10)
            .Select(i => (FirstDay.AddDays(i), 50m + i * 0.1m))
            .ToArray();
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(_fixture.DailyDirectory, "LAGGED", laggedBars);
        using JsonDocument staggeredResp = (await McpTestSupport.CallAsync(
            dispatcher,
            "sa_render_chart_image",
            """{"symbol":"MSFT * LAGGED","timeFrame":"D1","barCount":5,"allowUnregistered":true,"style":"UserSettings","background":"#F7EEE3"}"""))!;
        Assert.False(McpTestSupport.IsError(staggeredResp), McpTestSupport.Structured(staggeredResp).ToString());
        JsonElement staggeredDerived = McpTestSupport.Structured(staggeredResp).GetProperty("derivedFrom");
        Assert.Equal(LastDay.ToString("yyyy-MM-dd"), staggeredDerived.GetProperty("leftLatestDate").GetString());
        Assert.Equal(laggedLastDay.ToString("yyyy-MM-dd"), staggeredDerived.GetProperty("rightLatestDate").GetString());
    }

    [Fact]
    public async Task CandlestickWithBaselineOrNormalization_ReturnsInvalidArgument_NotInternalError()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument baselineResp = await RenderAsync(
            dispatcher,
            ",\"style\":\"UserSettings\",\"baseline\":{\"mode\":\"Value\",\"value\":13455}");
        Assert.True(McpTestSupport.IsError(baselineResp));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(baselineResp));
        Assert.Equal("baseline", Param(baselineResp));
        Assert.Contains("CloseLine", McpTestSupport.Structured(baselineResp).GetProperty("message").GetString(), StringComparison.Ordinal);

        using JsonDocument normResp = await RenderAsync(
            dispatcher,
            ",\"style\":\"UserSettings\",\"normalize\":\"Index100\"");
        Assert.True(McpTestSupport.IsError(normResp));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(normResp));
        Assert.Equal("normalize", Param(normResp));
        Assert.Contains("CloseLine", McpTestSupport.Structured(normResp).GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HorizontalLines_SupportsAiRecognitionV1_AndEnforcesValidations()
    {
        var appearance = new CountingChartAppearanceSource();
        McpMessageDispatcher dispatcher = await StartWithAppearanceAsync(appearance);

        using JsonDocument baseline = await RenderAsync(dispatcher, string.Empty);
        JsonElement baseAxes = McpTestSupport.Structured(baseline).GetProperty("axes");
        decimal midPrice = decimal.Round((baseAxes.GetProperty("priceMin").GetDecimal() + baseAxes.GetProperty("priceMax").GetDecimal()) / 2m, 2);

        using JsonDocument ok = await RenderAsync(
            dispatcher,
            $",\"horizontalLines\":[{{\"price\":{midPrice.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"label\":\"Entry\",\"lineStyle\":\"Solid\",\"color\":\"#2E7D32\"}},{{\"price\":999999,\"label\":\"Far\",\"outOfRange\":\"PinToEdge\"}},{{\"price\":1,\"outOfRange\":\"Hide\"}}]");
        Assert.False(McpTestSupport.IsError(ok), McpTestSupport.Structured(ok).GetRawText());
        JsonElement structured = McpTestSupport.Structured(ok);
        JsonElement hLines = structured.GetProperty("horizontalLines");
        Assert.Equal(3, hLines.GetArrayLength());
        Assert.True(hLines[0].GetProperty("visible").GetBoolean());
        Assert.True(hLines[1].GetProperty("visible").GetBoolean());
        Assert.Equal("PinnedTop", hLines[1].GetProperty("clipReason").GetString());
        Assert.False(hLines[2].GetProperty("visible").GetBoolean());
        Assert.Equal("BelowMin", hLines[2].GetProperty("clipReason").GetString());

        using JsonDocument noneSeries = await RenderAsync(
            dispatcher,
            ",\"style\":\"UserSettings\",\"seriesType\":\"None\",\"overlays\":[{\"id\":\"sma\",\"type\":\"SMA\",\"parameters\":{\"Period\":5}}],\"horizontalLines\":[{\"price\":13400}]");
        Assert.True(McpTestSupport.IsError(noneSeries));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(noneSeries));

        using JsonDocument normalized = await RenderAsync(
            dispatcher,
            ",\"style\":\"UserSettings\",\"seriesType\":\"CloseLine\",\"normalize\":\"Index100\",\"horizontalLines\":[{\"price\":100}]");
        Assert.True(McpTestSupport.IsError(normalized));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(normalized));

        string tooMany = string.Join(",", Enumerable.Range(1, 21).Select(i => $"{{\"price\":{13000 + i}}}"));
        using JsonDocument limitExceeded = await RenderAsync(dispatcher, $",\"horizontalLines\":[{tooMany}]");
        Assert.True(McpTestSupport.IsError(limitExceeded));
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(limitExceeded));
    }

    [Fact]
    public async Task InlineBars_RendersWithoutStoredData_PreservesFinalizedWeeklyBarsWhenEndDateOmitted_AndEnforcesExclusions()
    {
        // Incomplete data root proves inline bars bypass disk/symbol storage completely.
        string incompleteRoot = Path.Combine(Path.GetTempPath(), "sa_inline_bars_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(incompleteRoot);
        try
        {
            using var runtime = McpServerComposition.Create(
                McpTestSupport.EmptyDataConfiguration(incompleteRoot),
                new LogSink(new StringWriter(), quiet: true));
            await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

            // Weekly bars (Mondays); omitted endDate treats all supplied bars as finalized even with completeBarsOnly: true.
            string wBars = "[" + string.Join(",", Enumerable.Range(0, 6).Select(i =>
            {
                DateOnly d = new DateOnly(2026, 1, 5).AddDays(i * 7);
                decimal p = 100m + i;
                return $"{{\"date\":\"{d:yyyy-MM-dd}\",\"open\":{p},\"high\":{p + 2},\"low\":{p - 1},\"close\":{p + 1},\"volume\":{1000 + i}}}";
            })) + "]";

            using JsonDocument okWeekly = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
                $$$"""{"symbol":"INLINE-X","timeFrame":"W1","completeBarsOnly":true,"style":"UserSettings","overlays":[{"id":"sma3","type":"SMA","parameters":{"Period":3}}],"horizontalLines":[{"price":108,"outOfRange":"ExpandRange"}],"bars":{{{wBars}}}}"""))!;
            JsonElement okRoot = McpTestSupport.Structured(okWeekly);
            Assert.False(McpTestSupport.IsError(okWeekly), okRoot.GetRawText());
            Assert.Equal("inline", okRoot.GetProperty("dataSource").GetString());
            Assert.Equal(6, okRoot.GetProperty("barCountDrawn").GetInt32());
            Assert.True(okRoot.GetProperty("axes").GetProperty("priceMax").GetDecimal() >= 108m);

            // Narrow width (640px) with omitted barCount checks against inline bar count (6), not default 200.
            using JsonDocument okNarrow = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
                $$$"""{"symbol":"INLINE-X","timeFrame":"W1","width":640,"height":400,"bars":{{{wBars}}}}"""))!;
            JsonElement narrowRoot = McpTestSupport.Structured(okNarrow);
            Assert.False(McpTestSupport.IsError(okNarrow), narrowRoot.GetRawText());
            Assert.Equal(6, narrowRoot.GetProperty("barCountDrawn").GetInt32());

            // Explicit endDate inside final week (Wednesday 2026-02-11) drops trailing partial bar when completeBarsOnly: true.
            using JsonDocument droppedPartial = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
                $$$"""{"symbol":"INLINE-X","timeFrame":"W1","endDate":"2026-02-11","completeBarsOnly":true,"bars":{{{wBars}}}}"""))!;
            JsonElement dropRoot = McpTestSupport.Structured(droppedPartial);
            Assert.False(McpTestSupport.IsError(droppedPartial), dropRoot.GetRawText());
            Assert.Equal(5, dropRoot.GetProperty("barCountDrawn").GetInt32());

            // Mutual exclusions
            using JsonDocument errDrawings = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
                $$$"""{"symbol":"INLINE-X","timeFrame":"D1","includeSavedDrawings":true,"bars":{{{wBars}}}}"""))!;
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(errDrawings));

            using JsonDocument errAllowUnreg = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
                $$$"""{"symbol":"INLINE-X","timeFrame":"D1","allowUnregistered":true,"bars":{{{wBars}}}}"""))!;
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(errAllowUnreg));

            using JsonDocument errComparison = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
                $$$"""{"symbol":"INLINE-X","timeFrame":"D1","style":"UserSettings","comparisonSeries":[{"symbol":"INLINE-X"}],"bars":{{{wBars}}}}"""))!;
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(errComparison));

            // Invalid OHLC & non-ascending dates
            using JsonDocument errOhlc = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
                """{"symbol":"INLINE-X","timeFrame":"D1","bars":[{"date":"2026-01-05","open":10,"high":9,"low":8,"close":10}]}"""))!;
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(errOhlc));

            using JsonDocument errDescDate = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_render_chart_image",
                """{"symbol":"INLINE-X","timeFrame":"D1","bars":[{"date":"2026-01-06","open":10,"high":11,"low":9,"close":10},{"date":"2026-01-05","open":10,"high":11,"low":9,"close":10}]}"""))!;
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(errDescDate));

            // Inactive chart export note appears when enableChartExport=false, preserves notes[0]
            Assert.Contains("Do not read prices", okRoot.GetProperty("notes")[0].GetString(), StringComparison.Ordinal);
            Assert.Contains(okRoot.GetProperty("notes").EnumerateArray(), n => n.GetString()!.Contains("--enable-chart-export", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(incompleteRoot))
            {
                Directory.Delete(incompleteRoot, recursive: true);
            }
        }

        // Enabled chart export suppresses the inactive-export note
        using var exportEnabledRuntime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(_fixture)).Build(),
            new LogSink(new StringWriter(), quiet: true),
            enableChartExport: true,
            chartExportsDirectory: Path.Combine(Path.GetTempPath(), "sa_exp_" + Guid.NewGuid().ToString("N")));
        await exportEnabledRuntime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using JsonDocument enabledResp = (await McpTestSupport.CallAsync(exportEnabledRuntime.Dispatcher, "sa_render_chart_image",
            """{"symbol":"MSFT","timeFrame":"D1","barCount":20}"""))!;
        Assert.DoesNotContain(McpTestSupport.Structured(enabledResp).GetProperty("notes").EnumerateArray(),
            n => n.GetString()!.Contains("--enable-chart-export", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OverlayVolumeMA_120BarsWithSmasAndVolumeMAs_MatchesParityAndPreservesLegacyWhenFalseOrOmitted()
    {
        McpMessageDispatcher dispatcher = await StartAsync();
        string bars120 = BuildInlineBarsJson(Enumerable.Range(1, 120).Select(k => (long)k).ToArray());

        string common = $$$"""{"symbol":"7203-T","timeFrame":"D1","barCount":120,"lookbackBars":120,"width":1280,"height":960,"includeVolume":true,"overlays":[{"id":"s5","type":"SMA","parameters":{"Period":5}},{"id":"s25","type":"SMA","parameters":{"Period":25}},{"id":"s75","type":"SMA","parameters":{"Period":75}}],"oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}},{"id":"v25","type":"VolumeMA","parameters":{"Period":25}}],"bars":{{{bars120}}}""";

        using JsonDocument omittedResp = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", common + "}"))!;
        using JsonDocument falseResp = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", common + ",\"overlayVolumeMA\":false}"))!;
        using JsonDocument trueResp = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", common + ",\"overlayVolumeMA\":true}"))!;

        Assert.False(McpTestSupport.IsError(omittedResp), McpTestSupport.Structured(omittedResp).GetRawText());
        Assert.False(McpTestSupport.IsError(falseResp), McpTestSupport.Structured(falseResp).GetRawText());
        Assert.False(McpTestSupport.IsError(trueResp), McpTestSupport.Structured(trueResp).GetRawText());

        // Omitted and false are byte-identical
        Assert.Equal(McpTestSupport.Structured(omittedResp).GetRawText(), McpTestSupport.Structured(falseResp).GetRawText());
        Assert.Equal(PngOf(omittedResp), PngOf(falseResp));

        JsonElement legacyRoot = McpTestSupport.Structured(omittedResp);
        Assert.Equal(new[] { "price", "volume", "v5", "v25" }, legacyRoot.GetProperty("panels").EnumerateArray().Select(p => p.GetProperty("id").GetString()));

        JsonElement trueRoot = McpTestSupport.Structured(trueResp);
        Assert.Equal(new[] { "price", "volume" }, trueRoot.GetProperty("panels").EnumerateArray().Select(p => p.GetProperty("id").GetString()));
        JsonElement volPanel = trueRoot.GetProperty("panels")[1];
        Assert.Equal(0m, volPanel.GetProperty("valueMin").GetDecimal());
        Assert.Equal(120m, volPanel.GetProperty("valueMax").GetDecimal());
        Assert.Equal(new[] { "s5", "s25", "s75", "v5", "v25" }, trueRoot.GetProperty("legend").EnumerateArray().Select(l => l.GetProperty("id").GetString()));
        Assert.DoesNotContain(trueRoot.GetProperty("notes").EnumerateArray(), n => n.GetString() == AiChartVolumeLinePolicy.ClippingNote);

        // UserSettings styleHash differs between off and on, and mixed [VolumeMA, RSI] keeps 3 panels and histogram only on RSI.
        string userCommon = $$$"""{"symbol":"7203-T","timeFrame":"D1","style":"UserSettings","barCount":120,"lookbackBars":120,"width":1280,"height":960,"includeVolume":true,"includeHistogram":true,"overlays":[{"id":"s5","type":"SMA","parameters":{"Period":5}}],"oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}},{"id":"macd1","type":"MACD"}],"bars":{{{bars120}}}""";
        using JsonDocument mixedResp = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", userCommon + ",\"overlayVolumeMA\":true}"))!;
        Assert.False(McpTestSupport.IsError(mixedResp), McpTestSupport.Structured(mixedResp).GetRawText());
        JsonElement mixedRoot = McpTestSupport.Structured(mixedResp);
        Assert.Equal(new[] { "price", "volume", "macd1" }, mixedRoot.GetProperty("panels").EnumerateArray().Select(p => p.GetProperty("id").GetString()));
        Assert.Equal(new[] { "s5", "v5", "macd1", "macd1.Signal" }, mixedRoot.GetProperty("legend").EnumerateArray().Select(l => l.GetProperty("id").GetString()));
        Assert.Equal(new[] { "macd1" }, mixedRoot.GetProperty("histograms").EnumerateArray().Select(h => h.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task OverlayVolumeMA_ClippingFixturesAndEqualityAndInsufficientHistory_EnforceExactNotesAndPixels()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        // 1. 24 prior 1,000,000 + 10 visible 100,000 -> U=100,000, means 964k..640k, 1 clipping note, zero diff inside volume plot incl top row.
        long[] highPrior = Enumerable.Repeat(1_000_000L, 24).Concat(Enumerable.Repeat(100_000L, 10)).ToArray();
        await AssertFullyClippedFixtureAsync(dispatcher, highPrior, expectedU: 100_000m, expectedNote: true);

        // 2. 23 prior 0 + 1 prior 1000 + 10 visible 0 -> U=1, means 40, 1 clipping note, zero diff inside volume plot incl top row.
        long[] zeroWith1000 = Enumerable.Repeat(0L, 23).Append(1000L).Concat(Enumerable.Repeat(0L, 10)).ToArray();
        await AssertFullyClippedFixtureAsync(dispatcher, zeroWith1000, expectedU: 1m, expectedNote: true);

        // 3. Zero-visible boundary: spike 25 (mean 1 == U, NO note), spike 26 (mean 1.04 > U, 1 note), spike 0 (mean 0, NO note).
        await AssertFullyClippedFixtureAsync(dispatcher, Enumerable.Repeat(0L, 23).Append(25L).Concat(Enumerable.Repeat(0L, 10)).ToArray(), expectedU: 1m, expectedNote: false);
        await AssertFullyClippedFixtureAsync(dispatcher, Enumerable.Repeat(0L, 23).Append(26L).Concat(Enumerable.Repeat(0L, 10)).ToArray(), expectedU: 1m, expectedNote: true);
        await AssertFullyClippedFixtureAsync(dispatcher, Enumerable.Repeat(0L, 34).ToArray(), expectedU: 1m, expectedNote: false);

        // 4. Partial case P=5: prior [0,0,0,600], visible 10 bars of 100 -> 1 clipping note; fifth bar 0 -> interior crossing at 80.
        long[] partial = new long[] { 0, 0, 0, 600 }.Concat(Enumerable.Repeat(100L, 10)).ToArray();
        string partialArgs = $$$"""{"symbol":"T","timeFrame":"D1","barCount":10,"lookbackBars":14,"width":640,"height":400,"overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}}],"bars":{{{BuildInlineBarsJson(partial)}}}}""";
        using JsonDocument partialResp = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", partialArgs))!;
        Assert.False(McpTestSupport.IsError(partialResp), McpTestSupport.Structured(partialResp).GetRawText());
        Assert.Single(McpTestSupport.Structured(partialResp).GetProperty("notes").EnumerateArray(), n => n.GetString() == AiChartVolumeLinePolicy.ClippingNote);

        long[] partialInterior = new long[] { 0, 0, 0, 600, 100, 100, 100, 100, 0, 100, 100, 100, 100, 100 };
        string partialIntArgs = $$$"""{"symbol":"T","timeFrame":"D1","barCount":10,"lookbackBars":14,"width":640,"height":400,"overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}}],"bars":{{{BuildInlineBarsJson(partialInterior)}}}}""";
        using JsonDocument partialIntResp = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", partialIntArgs))!;
        Assert.False(McpTestSupport.IsError(partialIntResp));
        Assert.Single(McpTestSupport.Structured(partialIntResp).GetProperty("notes").EnumerateArray(), n => n.GetString() == AiChartVolumeLinePolicy.ClippingNote);

        // 5. Two exceeding VolumeMAs together -> deduplicated single clipping note.
        string twoExceedArgs = $$$"""{"symbol":"T","timeFrame":"D1","barCount":10,"lookbackBars":34,"width":640,"height":400,"overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}},{"id":"v25","type":"VolumeMA","parameters":{"Period":25}}],"bars":{{{BuildInlineBarsJson(highPrior)}}}}""";
        using JsonDocument twoExceedResp = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", twoExceedArgs))!;
        Assert.False(McpTestSupport.IsError(twoExceedResp));
        Assert.Equal(1, McpTestSupport.Structured(twoExceedResp).GetProperty("notes").EnumerateArray().Count(n => n.GetString() == AiChartVolumeLinePolicy.ClippingNote));

        // 6. Insufficient history (10 bars, P=25) -> all null, no v25 legend, existing omission note, NO clipping note.
        string shortArgs = $$$"""{"symbol":"T","timeFrame":"D1","barCount":10,"lookbackBars":10,"width":640,"height":400,"overlayVolumeMA":true,"oscillators":[{"id":"v25","type":"VolumeMA","parameters":{"Period":25}}],"bars":{{{BuildInlineBarsJson(Enumerable.Repeat(100L, 10).ToArray())}}}}""";
        using JsonDocument shortResp = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", shortArgs))!;
        Assert.False(McpTestSupport.IsError(shortResp));
        JsonElement shortRoot = McpTestSupport.Structured(shortResp);
        Assert.Equal(0, shortRoot.GetProperty("legend").GetArrayLength());
        Assert.Contains(shortRoot.GetProperty("notes").EnumerateArray(), n => n.GetString()!.Contains("has no value to draw", StringComparison.Ordinal));
        Assert.DoesNotContain(shortRoot.GetProperty("notes").EnumerateArray(), n => n.GetString() == AiChartVolumeLinePolicy.ClippingNote);

        // 7. overlayVolumeMA false/omitted on spike fixture -> NO clipping note.
        string offSpikeArgs = $$$"""{"symbol":"T","timeFrame":"D1","barCount":10,"lookbackBars":34,"width":640,"height":400,"overlayVolumeMA":false,"oscillators":[{"id":"v25","type":"VolumeMA","parameters":{"Period":25}}],"bars":{{{BuildInlineBarsJson(highPrior)}}}}""";
        using JsonDocument offSpikeResp = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", offSpikeArgs))!;
        Assert.False(McpTestSupport.IsError(offSpikeResp));
        Assert.DoesNotContain(McpTestSupport.Structured(offSpikeResp).GetProperty("notes").EnumerateArray(), n => n.GetString() == AiChartVolumeLinePolicy.ClippingNote);
    }

    [Fact]
    public async Task OverlayVolumeMA_ValidationSafetyBoundariesAndPreflightBeforeMarketAccess()
    {
        var trackingGateway = new VolumeTrackingGateway();
        IConfiguration trackingConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(_fixture))
            .Build();
        using McpServerRuntime trackingRuntime = McpServerComposition.Create(
            trackingConfig,
            new LogSink(new StringWriter(), quiet: true),
            gatewayWrapper: _ => trackingGateway);
        await trackingRuntime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        McpMessageDispatcher emptyConfigDispatcher = trackingRuntime.Dispatcher;

        // Rejects before market access
        foreach (string invalidArgs in new[]
        {
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":null,"oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":"true","oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":true,"includeVolume":false,"oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":true}""",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":true,"oscillators":[]}""",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":true,"oscillators":[{"id":"rsi","type":"RSI"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","style":"UserSettings","preset":"Sparkline","includeVolume":true,"overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","style":"UserSettings","chartType":"Candlestick","overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","style":"UserSettings","seriesType":"CloseLine","overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","style":"UserSettings","comparisonSeries":[{"symbol":"MSFT"}],"overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA","priceSource":"Close"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":true,"overlays":[{"id":"s5","type":"SMA"}],"oscillators":[{"id":"v5","type":"VolumeMA","sourceIndicatorId":"s5"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA","sourceOutputSeriesName":"Main"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA","dynamicPeriodOutputSeriesName":"Main"}]}""",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA"},{"id":"v5","type":"VolumeMA"}]}""",
        })
        {
            using JsonDocument err = (await McpTestSupport.CallAsync(emptyConfigDispatcher, "sa_render_chart_image", invalidArgs))!;
            Assert.True(McpTestSupport.IsError(err), $"Expected error for: {invalidArgs}");
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(err));
        }
        Assert.Equal(0, trackingGateway.MarketReads);

        // 3 oscillator entries still hit LIMIT_EXCEEDED even with overlayVolumeMA: true
        using (JsonDocument limitErr = (await McpTestSupport.CallAsync(emptyConfigDispatcher, "sa_render_chart_image",
            """{"symbol":"MSFT","timeFrame":"D1","overlayVolumeMA":true,"oscillators":[{"id":"v5","type":"VolumeMA"},{"id":"v25","type":"VolumeMA"},{"id":"rsi","type":"RSI"}]}"""))!)
        {
            Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(limitErr));
        }
        Assert.Equal(0, trackingGateway.MarketReads);

        // Height admitted for 2 panels (250px) when overlayVolumeMA:true, refused when false (4 panels need 278px).
        McpMessageDispatcher dispatcher = await StartAsync();
        string bars10 = BuildInlineBarsJson(Enumerable.Repeat(100L, 10).ToArray());
        string heightBase = $$$"""{"symbol":"MSFT","timeFrame":"D1","barCount":10,"width":400,"height":250,"oscillators":[{"id":"v5","type":"VolumeMA","parameters":{"Period":5}},{"id":"v25","type":"VolumeMA","parameters":{"Period":25}}],"bars":{{{bars10}}}""";
        using JsonDocument heightRefused = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", heightBase + "}"))!;
        Assert.True(McpTestSupport.IsError(heightRefused));
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(heightRefused));

        using JsonDocument heightAdmitted = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", heightBase + ",\"overlayVolumeMA\":true}"))!;
        Assert.False(McpTestSupport.IsError(heightAdmitted), McpTestSupport.Structured(heightAdmitted).GetRawText());

        // Parameter boundaries 0/1/1000/1001/10000/10001 + omitted Period (20)
        foreach (int badPeriod in new[] { 0, 10001 })
        {
            using JsonDocument badP = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image",
                $$$"""{"symbol":"MSFT","timeFrame":"D1","barCount":10,"overlayVolumeMA":true,"oscillators":[{"id":"v","type":"VolumeMA","parameters":{"Period":{{{badPeriod}}}}}],"bars":{{{bars10}}}}"""))!;
            Assert.True(McpTestSupport.IsError(badP));
            Assert.Equal(ToolErrorCodes.InvalidIndicatorParameter, McpTestSupport.ErrorCodeOf(badP));
        }

        foreach (int goodPeriod in new[] { 1, 1000, 1001, 10000 })
        {
            using JsonDocument okP = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image",
                $$$"""{"symbol":"MSFT","timeFrame":"D1","barCount":10,"overlayVolumeMA":true,"oscillators":[{"id":"v","type":"VolumeMA","parameters":{"Period":{{{goodPeriod}}}}}],"bars":{{{bars10}}}}"""))!;
            Assert.False(McpTestSupport.IsError(okP), McpTestSupport.Structured(okP).GetRawText());
        }

        // long.MaxValue with P=1 passes; [long.MaxValue, 1] with P=2 fails overflow before CoreVolumeMAIndicator!
        string maxVolBar = BuildInlineBarsJson(new[] { long.MaxValue });
        using JsonDocument maxP1 = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image",
            $$$"""{"symbol":"MSFT","timeFrame":"D1","barCount":1,"lookbackBars":1,"overlayVolumeMA":true,"oscillators":[{"id":"v1","type":"VolumeMA","parameters":{"Period":1}}],"bars":{{{maxVolBar}}}}"""))!;
        Assert.False(McpTestSupport.IsError(maxP1), McpTestSupport.Structured(maxP1).GetRawText());

        string overflowBars = BuildInlineBarsJson(new[] { long.MaxValue, 1L });
        using JsonDocument overflowP2 = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image",
            $$$"""{"symbol":"MSFT","timeFrame":"D1","barCount":2,"lookbackBars":2,"overlayVolumeMA":true,"oscillators":[{"id":"v2","type":"VolumeMA","parameters":{"Period":2}}],"bars":{{{overflowBars}}}}"""))!;
        Assert.True(McpTestSupport.IsError(overflowP2));
        Assert.Equal(ToolErrorCodes.InvalidIndicatorParameter, McpTestSupport.ErrorCodeOf(overflowP2));

        // Negative volume in stored candle window -> InvalidIndicatorParameter before calculation
        var negGateway = new VolumeTrackingGateway(new[]
        {
            new CandleData(new DateTime(2026, 1, 1), 100m, 105m, 95m, 102m, -5L),
            new CandleData(new DateTime(2026, 1, 2), 100m, 105m, 95m, 102m, 10L),
        });
        using McpServerRuntime negRuntime = McpServerComposition.Create(
            trackingConfig,
            new LogSink(new StringWriter(), quiet: true),
            gatewayWrapper: _ => negGateway);
        await negRuntime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        const string negCallArgs = """{"symbol":"NEG","timeFrame":"D1","barCount":2,"allowUnregistered":true,"overlayVolumeMA":true,"oscillators":[{"id":"v1","type":"VolumeMA","parameters":{"Period":1}}]}""";
        using JsonDocument negResp = (await McpTestSupport.CallAsync(negRuntime.Dispatcher, "sa_render_chart_image", negCallArgs))!;
        Assert.True(McpTestSupport.IsError(negResp));
        Assert.Equal(ToolErrorCodes.InvalidIndicatorParameter, McpTestSupport.ErrorCodeOf(negResp));

        // Cancellation
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Null(await negRuntime.Dispatcher.DispatchAsync(
            McpTestSupport.CallMessage(99, "sa_render_chart_image", negCallArgs), cts.Token));
    }

    private static async Task AssertFullyClippedFixtureAsync(McpMessageDispatcher dispatcher, long[] volumes, decimal expectedU, bool expectedNote)
    {
        string barsJson = BuildInlineBarsJson(volumes);
        string ctrlArgs = $$$"""{"symbol":"T","timeFrame":"D1","barCount":10,"lookbackBars":34,"width":640,"height":400,"bars":{{{barsJson}}}}""";
        string testArgs = $$$"""{"symbol":"T","timeFrame":"D1","barCount":10,"lookbackBars":34,"width":640,"height":400,"overlayVolumeMA":true,"oscillators":[{"id":"v25","type":"VolumeMA","parameters":{"Period":25}}],"bars":{{{barsJson}}}}""";

        using JsonDocument ctrlDoc = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", ctrlArgs))!;
        using JsonDocument testDoc = (await McpTestSupport.CallAsync(dispatcher, "sa_render_chart_image", testArgs))!;
        Assert.False(McpTestSupport.IsError(ctrlDoc));
        Assert.False(McpTestSupport.IsError(testDoc), McpTestSupport.Structured(testDoc).GetRawText());

        JsonElement root = McpTestSupport.Structured(testDoc);
        Assert.Equal(expectedU, root.GetProperty("panels")[1].GetProperty("valueMax").GetDecimal());
        Assert.Equal(new[] { "v25" }, root.GetProperty("legend").EnumerateArray().Select(l => l.GetProperty("id").GetString()));
        int noteCount = root.GetProperty("notes").EnumerateArray().Count(n => n.GetString() == AiChartVolumeLinePolicy.ClippingNote);
        Assert.Equal(expectedNote ? 1 : 0, noteCount);

        if (expectedNote)
        {
            using SKBitmap bmpCtrl = SKBitmap.Decode(PngOf(ctrlDoc));
            using SKBitmap bmpTest = SKBitmap.Decode(PngOf(testDoc));
            JsonElement volPanel = root.GetProperty("panels")[1];
            int left = (int)root.GetProperty("axes").GetProperty("pricePlotLeftPx").GetDouble();
            int right = (int)root.GetProperty("axes").GetProperty("pricePlotRightPx").GetDouble();
            int top = (int)volPanel.GetProperty("topPx").GetDouble();
            int bottom = (int)volPanel.GetProperty("bottomPx").GetDouble();
            for (int y = top; y < bottom; y++)
            {
                for (int x = left; x < right; x++)
                {
                    Assert.Equal(bmpCtrl.GetPixel(x, y), bmpTest.GetPixel(x, y));
                }
            }
        }
    }

    private static string BuildInlineBarsJson(long[] volumes)
        => "[" + string.Join(",", volumes.Select((v, idx) =>
        {
            DateOnly d = new DateOnly(2025, 1, 1).AddDays(idx);
            decimal p = 100m + (idx % 10);
            return $"{{\"date\":\"{d:yyyy-MM-dd}\",\"open\":{p},\"high\":{p + 2m},\"low\":{p - 1m},\"close\":{p + 1m},\"volume\":{v}}}";
        })) + "]";

    private sealed class VolumeTrackingGateway : EmptyReadOnlyStockAnalyzerGateway
    {
        private readonly IReadOnlyList<CandleData> _bars;
        public int MarketReads { get; private set; }

        public VolumeTrackingGateway(IReadOnlyList<CandleData>? bars = null)
        {
            _bars = bars ?? Array.Empty<CandleData>();
        }

        public override Task<IReadOnlyList<CandleData>> GetCandlesAsync(string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken = default)
        {
            MarketReads++;
            return Task.FromResult(_bars);
        }

        public override Task<IReadOnlyList<CandleData>> GetCandlesUpToAsync(string symbol, TimeFrame timeFrame, DateOnly endDate, int count, CancellationToken cancellationToken = default)
        {
            MarketReads++;
            return Task.FromResult(_bars);
        }

        public override Task<SymbolCoverage> GetCoverageAsync(string symbol, CancellationToken cancellationToken = default)
            => Task.FromResult(new SymbolCoverage(symbol, _bars.Count > 0, _bars.Count > 0, null, Array.Empty<TimeFrameCoverage>()));
    }
}
