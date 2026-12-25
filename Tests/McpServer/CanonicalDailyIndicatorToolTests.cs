using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Configuration;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

public sealed class CanonicalDailyIndicatorToolTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(400,"msft","aapl");
    private readonly List<McpServerRuntime> _runtimes = new();

    private IConfiguration Configuration(int? max)
    {
        var values=new Dictionary<string,string?>
    {
        ["MarketDataSettings:DailyDataPath"]=_fixture.Settings.DailyDataPath,
        ["MarketDataSettings:WeeklyDataPath"]=_fixture.Settings.WeeklyDataPath,
        ["MarketDataSettings:MonthlyDataPath"]=_fixture.Settings.MonthlyDataPath,
        ["MarketDataSettings:MetadataPath"]=_fixture.Settings.MetadataPath,
        ["MarketDataSettings:TickerListPath"]=_fixture.Settings.TickerListPath,
    };
        if(max is { } limit) { values["AiIntegration:MaxCandlesPerRequest"]=limit.ToString(); values["AiIntegration:MaxOutputTailBars"]=limit.ToString(); }
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    public void Dispose()
    {
        foreach (var runtime in _runtimes) runtime.Dispose();
        _fixture.Dispose();
    }

    private async Task<McpMessageDispatcher> StartAsync(int? max=null,string? templatesDirectory=null,IReadOnlyWorkspaceSource? workspaceSource=null,string? backtestDirectory=null)
    {
        var runtime=McpServerComposition.Create(Configuration(max),new LogSink(new StringWriter()),templatesDirectory:templatesDirectory,workspaceSource:workspaceSource,backtestTemplatesDirectory:backtestDirectory);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage,CancellationToken.None);
        return runtime.Dispatcher;
    }

    [Fact]
    public async Task ExplicitDailyFullHistoryReturnsWindowAndLegacyKeepsInput()
    {
        var dispatcher=await StartAsync();
        using var full=(await McpTestSupport.CallAsync(dispatcher,"sa_calculate_indicators",
            """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"g","type":"GapRecovery"}],"lookbackBars":400,"outputTailCount":25}"""))!;
        using var sliced=(await McpTestSupport.CallAsync(dispatcher,"sa_calculate_indicators",
            """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"g","type":"GapRecovery"},{"id":"s","type":"SMA"}],"lookbackBars":25,"outputTailCount":25}"""))!;
        using var old=(await McpTestSupport.CallAsync(dispatcher,"sa_calculate_indicators",
            """{"symbol":"MSFT","timeFrame":"D1","indicators":[{"id":"s","type":"SMA"}],"lookbackBars":25,"outputTailCount":25}"""))!;
        Assert.False(McpTestSupport.IsError(full));
        Assert.False(McpTestSupport.IsError(sliced));
        var whole=McpTestSupport.Structured(full).GetProperty("results").GetProperty("g");
        var window=McpTestSupport.Structured(sliced).GetProperty("results");
        var gap=window.GetProperty("g");
        Assert.True(whole.GetProperty("isSuccessful").GetBoolean(),whole.GetRawText());
        Assert.True(gap.GetProperty("isSuccessful").GetBoolean(),gap.GetRawText());
        Assert.Equal(whole.GetProperty("series").GetRawText(),gap.GetProperty("series").GetRawText());
        Assert.Equal(McpTestSupport.Structured(old).GetProperty("results").GetProperty("s").GetRawText(),window.GetProperty("s").GetRawText());
        using var batch=(await McpTestSupport.CallAsync(dispatcher,"sa_calculate_indicators_batch",
            """{"symbols":["MSFT"],"timeFrame":"D1","indicators":[{"id":"g","type":"GapRecovery"}],"lookbackBars":25,"includeSeries":true,"outputTailCount":1}"""))!;
        Assert.False(McpTestSupport.IsError(batch),McpTestSupport.Structured(batch).GetRawText());
        var item=McpTestSupport.Structured(batch).GetProperty("items")[0].GetProperty("results").GetProperty("g");
        Assert.True(item.GetProperty("isSuccessful").GetBoolean(),item.GetRawText());
        Assert.Contains("Probability",item.GetRawText());
    }

    [Fact]
    public async Task OptionalRootToolsRejectMissingEvenWithSavedOrNamedDailySides()
    {
        var dispatcher=await StartAsync();
        const string condition="""{"left":{"indicator":"GapRecovery"},"comparison":"GreaterThanOrEqual","right":0}""";
        using var screener=(await McpTestSupport.CallAsync(dispatcher,"sa_run_screener",$$"""{"symbols":["MSFT"],"conditionTree":{{condition}}}"""))!;
        Assert.True(McpTestSupport.IsError(screener));
        Assert.Contains(IndicatorTimeframePolicy.ExplicitDailyRequestRequired,McpTestSupport.Structured(screener).GetProperty("message").GetString());
        using var confirmed=(await McpTestSupport.CallAsync(dispatcher,"sa_run_screener",$$"""{"symbols":["MSFT"],"timeFrame":"D1","conditionTree":{{condition}}}"""))!;
        Assert.False(McpTestSupport.IsError(confirmed),McpTestSupport.Structured(confirmed).GetRawText());
        using var backtest=(await McpTestSupport.CallAsync(dispatcher,"sa_run_backtest",$$$"""{"symbol":"MSFT","conditions":{"entryLong":{{{condition}}}}}"""))!;
        Assert.True(McpTestSupport.IsError(backtest));
        Assert.Contains(IndicatorTimeframePolicy.ExplicitDailyRequestRequired,McpTestSupport.Structured(backtest).GetProperty("message").GetString());
    }

    [Fact]
    public async Task HigherFrameNewItemFailsButLegacyStillRuns()
    {
        var dispatcher=await StartAsync();
        using var mixed=(await McpTestSupport.CallAsync(dispatcher,"sa_calculate_indicators",
            """{"symbol":"MSFT","timeFrame":"W1","indicators":[{"id":"g","type":"GapRecovery"},{"id":"s","type":"SMA"}]}"""))!;
        Assert.False(McpTestSupport.IsError(mixed));
        var results=McpTestSupport.Structured(mixed).GetProperty("results");
        Assert.False(results.GetProperty("g").GetProperty("isSuccessful").GetBoolean());
        Assert.True(results.GetProperty("s").GetProperty("isSuccessful").GetBoolean());
    }

    private const string GapCondition = """{"left":{"indicator":"GapRecovery"},"comparison":"GreaterThanOrEqual","right":0}""";
    private const string Exit = """{"left":{"price":"Close"},"comparison":"LessThan","right":{"price":"Close","offset":1}}""";

    [Theory]
    [InlineData("sa_run_backtest")]
    [InlineData("sa_run_portfolio_backtest")]
    [InlineData("sa_optimize_backtest")]
    [InlineData("sa_run_walk_forward_analysis")]
    public async Task BacktestRoutesRequireExplicitDailyAndRunOnPreparedHistory(string tool)
    {
        var dispatcher = await StartAsync();
        bool sweep = tool is "sa_optimize_backtest" or "sa_run_walk_forward_analysis";
        string entry = sweep ? GapCondition.Replace("\"right\":0", "\"right\":{\"$param\":\"threshold\"}") : GapCondition;
        string conditions = "{\"entryLong\":" + entry + ",\"exitLong\":" + Exit + "}";
        string symbol = tool == "sa_run_portfolio_backtest" ? "\"symbols\":[\"MSFT\",\"AAPL\"]" : "\"symbol\":\"MSFT\"";
        string common = "{" + symbol + ",\"conditions\":" + conditions + ",\"startDate\":\"2024-02-01\",\"endDate\":\"2024-05-31\"";
        if (sweep) common += ",\"parameterRanges\":[{\"name\":\"threshold\",\"start\":0,\"end\":1,\"step\":1}],\"objective\":\"totalPnL\"";
        if (tool == "sa_run_walk_forward_analysis") common += ",\"windows\":{\"generator\":{\"mode\":\"Rolling\",\"inSampleBars\":40,\"outOfSampleBars\":20,\"stepBars\":40}}";
        using var absent=(await McpTestSupport.CallAsync(dispatcher,tool,common+"}"))!;
        Assert.True(McpTestSupport.IsError(absent),McpTestSupport.Structured(absent).GetRawText());
        Assert.Contains(IndicatorTimeframePolicy.ExplicitDailyRequestRequired,McpTestSupport.Structured(absent).GetProperty("message").GetString());
        using var confirmed=(await McpTestSupport.CallAsync(dispatcher,tool,common+",\"timeFrame\":\"D1\"}"))!;
        Assert.False(McpTestSupport.IsError(confirmed),McpTestSupport.Structured(confirmed).GetRawText());
    }

    [Fact]
    public async Task SignalEventsAndFilterTickersDoNotBypassExplicitFrame()
    {
        var dispatcher=await StartAsync();
        const string root = "{\"symbol\":\"MSFT\",\"condition\":" + GapCondition + ",\"forwardBars\":[5]";
        using var missing=(await McpTestSupport.CallAsync(dispatcher,"sa_extract_signal_events",root+"}"))!;
        Assert.True(McpTestSupport.IsError(missing));
        using var daily=(await McpTestSupport.CallAsync(dispatcher,"sa_extract_signal_events",root+",\"timeFrame\":\"D1\"}"))!;
        Assert.False(McpTestSupport.IsError(daily),McpTestSupport.Structured(daily).GetRawText());
        using var filter=(await McpTestSupport.CallAsync(dispatcher,"sa_filter_tickers","{\"symbols\":[\"MSFT\"],\"screener\":{\"conditionTree\":"+GapCondition+"}}"))!;
        Assert.True(McpTestSupport.IsError(filter));
        Assert.Contains(IndicatorTimeframePolicy.ExplicitDailyRequestRequired,McpTestSupport.Structured(filter).GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("plain",false,399)]
    [InlineData("plain",false,400)]
    [InlineData("plain",false,401)]
    [InlineData("selected",false,399)]
    [InlineData("selected",false,400)]
    [InlineData("selected",false,401)]
    [InlineData("side",false,399)]
    [InlineData("side",false,400)]
    [InlineData("side",false,401)]
    [InlineData("plain",true,399)]
    [InlineData("plain",true,400)]
    [InlineData("plain",true,401)]
    [InlineData("selected",true,399)]
    [InlineData("selected",true,400)]
    [InlineData("selected",true,401)]
    [InlineData("side",true,399)]
    [InlineData("side",true,400)]
    [InlineData("side",true,401)]
    public async Task ActualConditionAndRestoredTemplateBudget(string route,bool template,int max)
    {
        string? directory=null;
        string args="{\"symbols\":[\"MSFT\"],\"timeFrame\":\"D1\"";
        if (template)
        {
            directory=Path.Combine(_fixture.Root,"ScreenerTemplates");
            Directory.CreateDirectory(directory);
            var saved=new ScreenerIndicatorTemplate { Id=Guid.NewGuid(),Name="Canonical daily boundary" };
            var entries=new List<ScreenerIndicatorEntry> { new()
            {
                LeftHand=new() { CategoryType=ScreenerItemCategoryType.Indicator,IndicatorType=IndicatorType.GapRecovery,TimeFrame=TimeFrame.D1 },
                Operator=ComparisonOperator.GreaterThanOrEqual, TargetMode=RightHandTargetMode.NumericValue,RightNumericValue=0m,IsEnabled=true
            }};
            if(route=="side") entries.Add(new()
            {
                LeftHand=new() { CategoryType=ScreenerItemCategoryType.Indicator,IndicatorType=IndicatorType.SMA,TimeFrame=TimeFrame.W1 },
                Operator=ComparisonOperator.GreaterThanOrEqual, TargetMode=RightHandTargetMode.NumericValue,RightNumericValue=0m,IsEnabled=true
            });
            saved.SetEntries(entries);
            File.WriteAllText(Path.Combine(directory,$"{saved.Id}.json"),JsonSerializer.Serialize(saved,FileReadOnlyTemplateSource.CreateJsonOptions()));
            args += ",\"templateId\":\""+saved.Id+"\"";
        }
        else
        {
            string condition=route=="side"?GapCondition.Replace("\"indicator\":\"GapRecovery\"","\"indicator\":\"GapRecovery\",\"timeFrame\":\"D1\""):GapCondition;
            args+=",\"conditionTree\":"+condition;
        }
        if(route=="selected") args+=",\"asOfDate\":\"2026-01-01\"";
        args+="}";
        var dispatcher=await StartAsync(max,directory);
        using var response=(await McpTestSupport.CallAsync(dispatcher,"sa_run_screener",args))!;
        if(max==399)
        {
            Assert.True(McpTestSupport.IsError(response),McpTestSupport.Structured(response).GetRawText());
            Assert.Equal("LIMIT_EXCEEDED",McpTestSupport.Structured(response).GetProperty("code").GetString());
        }
        else Assert.False(McpTestSupport.IsError(response),McpTestSupport.Structured(response).GetRawText());
        if(template && max==400)
        {
            using var omitted=(await McpTestSupport.CallAsync(dispatcher,"sa_run_screener",args.Replace(",\"timeFrame\":\"D1\"","")) )!;
            Assert.True(McpTestSupport.IsError(omitted));
            Assert.Contains(IndicatorTimeframePolicy.ExplicitDailyRequestRequired,McpTestSupport.Structured(omitted).GetProperty("message").GetString());
        }
    }

    [Theory]
    [InlineData("Daily","Candlestick",IndicatorTimeframe.SameAsChart,true)]
    [InlineData("Weekly","Candlestick",IndicatorTimeframe.SameAsChart,false)]
    [InlineData("Monthly","Candlestick",IndicatorTimeframe.SameAsChart,false)]
    [InlineData("Daily","Candlestick",IndicatorTimeframe.Weekly,false)]
    [InlineData("Daily","Candlestick",IndicatorTimeframe.Monthly,false)]
    [InlineData("Daily","Candlestick",(IndicatorTimeframe)999,false)]
    [InlineData("Daily","Renko",IndicatorTimeframe.SameAsChart,false)]
    [InlineData("Daily","Kagi",IndicatorTimeframe.SameAsChart,false)]
    [InlineData("Daily","PointAndFigure",IndicatorTimeframe.SameAsChart,false)]
    [InlineData("Daily","ThreeLineBreak",IndicatorTimeframe.SameAsChart,false)]
    public async Task RestoredWorkspaceRequestKeepsOriginalFrameAndRefusesDependentChain(string frame,string chartType,IndicatorTimeframe requested,bool allow)
    {
        var gap=IndicatorFactory.CreateStatic(IndicatorType.GapRecovery)!.GetDefaultSettings();
        gap.Timeframe=requested; gap.IsEnabled=true;
        var consumer=IndicatorFactory.CreateStatic(IndicatorType.SMA)!.GetDefaultSettings();
        consumer.IsEnabled=true; consumer.SourceIndicatorId=gap.Id;
        var old=IndicatorFactory.CreateStatic(IndicatorType.RSI)!.GetDefaultSettings();old.IsEnabled=true;
        var saved=new WorkspaceSettings { SelectedTicker="MSFT",SelectedTimeframe=frame,ChartType=chartType };
        saved.Indicators.AddRange(new[]{gap,consumer,old});
        string path=Path.Combine(_fixture.Root,"default_workspace.json");
        using(var serializer=new WorkspaceSerializationService()) await serializer.SaveAsync(saved,path);
        var dispatcher=await StartAsync(workspaceSource:new FileReadOnlyWorkspaceSource(path));
        using var response=(await McpTestSupport.CallAsync(dispatcher,"sa_get_active_workspace","{}"))!;
        Assert.False(McpTestSupport.IsError(response));
        var request=McpTestSupport.Structured(response).GetProperty("request");
        var ids=request.GetProperty("indicators").EnumerateArray().Select(x=>x.GetProperty("id").GetString()).ToArray();
        Assert.Contains(old.Id,ids);
        Assert.Equal(allow,ids.Contains(gap.Id));
        Assert.Equal(allow,ids.Contains(consumer.Id));
        if(allow)
        {
            using var executed=(await McpTestSupport.CallAsync(dispatcher,"sa_calculate_indicators",request.GetRawText()))!;
            Assert.False(McpTestSupport.IsError(executed),McpTestSupport.Structured(executed).GetRawText());
        }
    }
    [Fact]
    public async Task SavedBacktestSameAsRunDailyStillRequiresExplicitRequest()
    {
        string folder=Path.Combine(_fixture.Root,"BacktestCondition");
        Directory.CreateDirectory(folder);
        var entry=new BacktestConditionEntryDto
        {
            Left=new BacktestConditionSideDto { IndicatorType=IndicatorType.GapRecovery,Frame=null },
            Operator=ComparisonOperator.GreaterThanOrEqual,TargetMode=RightHandTargetMode.NumericValue,RightNumericValue=0m
        };
        var saved=new BacktestConditionTemplate
        {
            Id=Guid.NewGuid(),Name="Daily-only restored condition",
            ConditionTree=new BacktestConditionTreeDto { EntryLong=new BacktestConditionNodeDto
            {
                Kind=BacktestConditionNodeKind.Group,Operator=LogicalOperator.And,
                Children=new(){new BacktestConditionNodeDto{Kind=BacktestConditionNodeKind.Leaf,Comparison=entry}}
            }}
        };
        File.WriteAllText(Path.Combine(folder,$"{saved.Id}.json"),JsonSerializer.Serialize(saved,FileReadOnlyTemplateSource.CreateJsonOptions()));
        var dispatcher=await StartAsync(backtestDirectory:folder);
        string args="{\"symbol\":\"MSFT\",\"templateId\":\""+saved.Id+"\"";
        using var omitted=(await McpTestSupport.CallAsync(dispatcher,"sa_run_backtest",args+"}"))!;
        Assert.True(McpTestSupport.IsError(omitted));
        Assert.Contains(IndicatorTimeframePolicy.ExplicitDailyRequestRequired,McpTestSupport.Structured(omitted).GetProperty("message").GetString());
        using var daily=(await McpTestSupport.CallAsync(dispatcher,"sa_run_backtest",args+",\"timeFrame\":\"D1\"}"))!;
        Assert.False(McpTestSupport.IsError(daily),McpTestSupport.Structured(daily).GetRawText());
        using var weekly=(await McpTestSupport.CallAsync(dispatcher,"sa_run_backtest",args+",\"timeFrame\":\"W1\"}"))!;
        Assert.True(McpTestSupport.IsError(weekly));
    }

}
