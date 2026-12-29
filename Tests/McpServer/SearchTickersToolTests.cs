using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.Core.Services.Search.Query;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>Comprehensive contract, budget, streaming, notes-matrix, and integration tests for sa_search_tickers.</summary>
public sealed class SearchTickersToolTests
{
    private static readonly DateTime FixedUtc = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ToolMetadata_MatchesStrictContract()
    {
        var tool = CreateTool(new TestSearchGateway(Array.Empty<string>(), MetadataSearchSnapshot.Empty));

        Assert.Equal("sa_search_tickers", tool.Name);
        Assert.False(tool.IsHeavy);
        Assert.Null(tool.OutputSchemaJson);
        Assert.All(tool.Description, ch => Assert.True(ch < 128, $"Non-ASCII U+{(int)ch:X4} in Description."));
        Assert.True(Encoding.UTF8.GetByteCount(tool.Description) <= 220, $"Description byte count {Encoding.UTF8.GetByteCount(tool.Description)} exceeds 220.");
        Assert.Contains("sa_list_tickers", tool.Description, StringComparison.Ordinal);
        Assert.Contains(ToolJson.DocLink(tool.Name), tool.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validation_RejectsInvalidArgumentsAndLimitsWithExactCodesAndParameters()
    {
        var tool = CreateTool(new TestSearchGateway(new[] { "MSFT" }, MetadataSearchSnapshot.Empty));

        // Unknown searchField ("businessSummary") must fail with hint naming all 10 valid fields
        ToolException badField = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, """{"query":"AI","searchFields":["businessSummary"]}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, badField.Code);
        Assert.Equal("searchFields[0]", badField.Parameter);
        foreach (string validName in TickerSearchFieldNames.AllJsonNames)
        {
            Assert.Contains(validName, badField.Hint ?? string.Empty, StringComparison.Ordinal);
        }

        // Empty searchFields array
        ToolException emptyFields = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, """{"query":"AI","searchFields":[]}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, emptyFields.Code);
        Assert.Equal("searchFields", emptyFields.Parameter);

        // Hashtags-only with "###"
        ToolException hashOnly = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, """{"query":"###","searchFields":["hashtags"]}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, hashOnly.Code);
        Assert.Equal("query", hashOnly.Parameter);

        // limit: 21 with includeSnippets: true -> LIMIT_EXCEEDED
        ToolException overSnippetLimit = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, """{"query":"AI","includeSnippets":true,"limit":21}"""));
        Assert.Equal(ToolErrorCodes.LimitExceeded, overSnippetLimit.Code);
        Assert.Equal("limit", overSnippetLimit.Parameter);
        Assert.False(string.IsNullOrWhiteSpace(overSnippetLimit.Hint));

        // includeMatches: false constraints
        ToolException noStore = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, """{"query":"AI","includeMatches":false}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, noStore.Code);
        Assert.Equal("includeMatches", noStore.Parameter);

        ToolException withSnippets = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, """{"query":"AI","includeMatches":false,"storeResult":true,"includeSnippets":true}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, withSnippets.Code);
        Assert.Equal("includeSnippets", withSnippets.Parameter);

        // groupId and symbolsFromResultId mutual exclusion
        ToolException exclusive = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, """{"query":"AI","groupId":"00000000-0000-0000-0000-000000000001","symbolsFromResultId":"res_0001"}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, exclusive.Code);
        Assert.Equal("symbolsFromResultId", exclusive.Parameter);

        // resultOffset without symbolsFromResultId
        ToolException strayOffset = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, """{"query":"AI","resultOffset":1}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, strayOffset.Code);
        Assert.Equal("resultOffset", strayOffset.Parameter);
    }

    [Fact]
    public async Task OffsetIntMaxValue_DoesNotOverflow_AndEmptyUniverse_SucceedsWithoutDivisionByZero()
    {
        var emptyTool = CreateTool(new TestSearchGateway(Array.Empty<string>(), MetadataSearchSnapshot.Empty));
        using (JsonDocument emptyResp = await InvokeJsonAsync(emptyTool, """{"query":"semiconductor"}"""))
        {
            JsonElement root = emptyResp.RootElement;
            Assert.Equal(0, root.GetProperty("universe").GetProperty("evaluatedCount").GetInt32());
            Assert.Equal(0, root.GetProperty("totalMatchCount").GetInt32());
            Assert.Equal(0, root.GetProperty("returnedCount").GetInt32());
            Assert.False(root.GetProperty("hasMore").GetBoolean());
            Assert.Equal(0, root.GetProperty("metadataCoverage").GetProperty("universeCount").GetInt32());
            Assert.True(root.GetProperty("elapsedMs").GetInt64() >= 0);
        }

        var snapshot = CreateSnapshot(new[]
        {
            MakeRecord("NVDA", shortName: "NVIDIA", summary: "AI semiconductor leader"),
        });
        var tool = CreateTool(new TestSearchGateway(new[] { "NVDA" }, snapshot));
        using (JsonDocument maxOffsetResp = await InvokeJsonAsync(tool, $$$"""{"query":"AI","offset":{{{int.MaxValue}}}}"""))
        {
            JsonElement root = maxOffsetResp.RootElement;
            Assert.Equal(1, root.GetProperty("totalMatchCount").GetInt32());
            Assert.Equal(int.MaxValue, root.GetProperty("offset").GetInt32());
            Assert.Equal(0, root.GetProperty("returnedCount").GetInt32());
            Assert.False(root.GetProperty("hasMore").GetBoolean());
            Assert.Empty(root.GetProperty("matches").EnumerateArray().ToArray());
        }
    }

    [Theory]
    [InlineData("japanese")]
    [InlineData("surrogate")]
    [InlineData("ivs")]
    public async Task WorstCase20Matches3Snippets_InDualMode_StaysWithin98304BytesAnd24576Tokens(string charsetKind)
    {
        string fillerUnit = charsetKind switch
        {
            "japanese" => "漢",
            "surrogate" => "\U0001F680",
            "ivs" => "葛\U000E0100",
            _ => throw new ArgumentOutOfRangeException(nameof(charsetKind)),
        };

        string RepeatUnit(int count)
        {
            var sb = new StringBuilder(count * fillerUnit.Length);
            for (int i = 0; i < count; i++)
            {
                sb.Append(fillerUnit);
            }

            return sb.ToString();
        }

        string longShortName = RepeatUnit(80);
        string longLongName = RepeatUnit(160);
        string summary = $"AI {RepeatUnit(120)} AI {RepeatUnit(120)} AI {RepeatUnit(120)}";
        string reminder = $"AI {RepeatUnit(90)}";

        var symbols = new List<string>(25);
        var records = new List<TickerSearchRecord>(25);
        for (int i = 0; i < 25; i++)
        {
            string sym = $"SYM{i:D2}";
            symbols.Add(sym);
            records.Add(MakeRecord(
                sym,
                shortName: longShortName,
                longName: longLongName,
                sector: "Technology",
                industry: "Semiconductors",
                summary: summary,
                reminder: reminder));
        }

        var snapshot = CreateSnapshot(records);
        var tool = CreateTool(new TestSearchGateway(symbols, snapshot));

        var limits = new McpLimits
        {
            MaxResponseBytes = 98_304,
            MaxResponseTokens = 24_576,
        };
        var log = new LogSink(new StringWriter());
        var dispatcher = new McpMessageDispatcher(
            log,
            new McpToolRegistry(new IMcpTool[] { tool }),
            new ToolExecutor(limits, new ErrorMessageSanitizer(Array.Empty<string?>()), log, responseFormat: McpResponseFormat.Dual));
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        string request = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"sa_search_tickers","arguments":{"query":"AI","limit":20,"includeSnippets":true}}}""";
        string rawResponse = (await dispatcher.DispatchAsync(request, CancellationToken.None))!;
        int totalBytes = Encoding.UTF8.GetByteCount(rawResponse);
        int estimatedTokens = (totalBytes + 3) / 4;

        using JsonDocument doc = JsonDocument.Parse(rawResponse);
        Assert.False(McpTestSupport.IsError(doc), rawResponse);
        Assert.True(totalBytes <= 98_304, $"[{charsetKind}] dual response was {totalBytes} B (> 98,304 B).");
        Assert.True(estimatedTokens <= 24_576, $"[{charsetKind}] estimated tokens {estimatedTokens} (> 24,576).");

        JsonElement structured = McpTestSupport.Structured(doc);
        JsonElement[] matches = structured.GetProperty("matches").EnumerateArray().ToArray();
        Assert.Equal(20, matches.Length);
        foreach (JsonElement match in matches)
        {
            string shortName = match.GetProperty("shortName").GetString()!;
            string longName = match.GetProperty("longName").GetString()!;
            Assert.True(shortName.Length <= 64, $"shortName length {shortName.Length} > 64");
            Assert.True(longName.Length <= 128, $"longName length {longName.Length} > 128");
            JsonElement[] snippets = match.GetProperty("snippets").EnumerateArray().ToArray();
            Assert.InRange(snippets.Length, 1, 3);
            foreach (JsonElement snippet in snippets)
            {
                string text = snippet.GetProperty("text").GetString()!;
                Assert.True(text.Length <= 80, $"snippet UTF-16 length {text.Length} > 80");
            }
        }
    }

    [Fact]
    public async Task NotesDbFourStateMatrix_SoloAndMixed_AndDotCanonicalization()
    {
        var snapshot = CreateSnapshot(new[]
        {
            MakeRecord("7203-T", shortName: "Toyota Motor", summary: "Automotive leader"),
            MakeRecord("MSFT", shortName: "Microsoft", summary: "Cloud and AI platform"),
        });
        var gateway = new TestSearchGateway(new[] { "7203-T", "MSFT" }, snapshot);

        // 1. ok + RelatedTicker dot notation ("7203.T") matches canonical "7203-T"
        var okNotes = new TestNoteSource(notes: new[]
        {
            new Note(Guid.Parse("00000000-0000-0000-0000-000000000001"), "Strong hybrid demand outlook", FixedUtc, FixedUtc)
            {
                RelatedTicker = "7203.T",
                Hashtags = ImmutableArray.Create("ev", "auto"),
            },
        });
        var okTool = CreateTool(gateway, noteSource: okNotes);
        using (JsonDocument okResp = await InvokeJsonAsync(okTool, """{"query":"hybrid","searchFields":["notes"]}"""))
        {
            JsonElement root = okResp.RootElement;
            Assert.False(root.GetProperty("partialResult").GetBoolean());
            Assert.Equal("ok", root.GetProperty("sourceStatuses").GetProperty("notes").GetString());
            JsonElement match = root.GetProperty("matches").EnumerateArray().Single();
            Assert.Equal("7203-T", match.GetProperty("symbol").GetString());
        }

        // Default searchFields (metadata-only) must NOT touch noteSource and must omit sourceStatuses.notes
        int callsBefore = okNotes.CallCount;
        using (JsonDocument metaOnlyResp = await InvokeJsonAsync(okTool, """{"query":"Cloud"}"""))
        {
            Assert.Equal(callsBefore, okNotes.CallCount);
            Assert.False(metaOnlyResp.RootElement.GetProperty("sourceStatuses").TryGetProperty("notes", out _));
        }

        // 2. missing (SqliteReadOnlyNoteSource pointing to non-existent file): solo returns 0 matches, partialResult: false
        string missingDbPath = Path.Combine(Path.GetTempPath(), $"sa_missing_notes_{Guid.NewGuid():N}.db");
        var missingTool = CreateTool(gateway, noteSource: new SqliteReadOnlyNoteSource(missingDbPath));
        using (JsonDocument missingSolo = await InvokeJsonAsync(missingTool, """{"query":"hybrid","searchFields":["notes"]}"""))
        {
            Assert.Equal(0, missingSolo.RootElement.GetProperty("totalMatchCount").GetInt32());
            Assert.False(missingSolo.RootElement.GetProperty("partialResult").GetBoolean());
            Assert.Equal("missing", missingSolo.RootElement.GetProperty("sourceStatuses").GetProperty("notes").GetString());
        }

        using (JsonDocument missingMixed = await InvokeJsonAsync(missingTool, """{"query":"Cloud","searchFields":["longBusinessSummary","notes"]}"""))
        {
            Assert.Equal(1, missingMixed.RootElement.GetProperty("totalMatchCount").GetInt32());
            Assert.False(missingMixed.RootElement.GetProperty("partialResult").GetBoolean());
            Assert.Equal("missing", missingMixed.RootElement.GetProperty("sourceStatuses").GetProperty("notes").GetString());
        }

        // 3. busy: solo -> SERVER_BUSY; mixed -> partialResult: true
        var busyTool = CreateTool(gateway, noteSource: new TestNoteSource(exception: new DataUnavailableException("Locked", isBusy: true)));
        ToolException busySoloEx = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(busyTool, """{"query":"hybrid","searchFields":["notes"]}"""));
        Assert.Equal(ToolErrorCodes.ServerBusy, busySoloEx.Code);

        using (JsonDocument busyMixed = await InvokeJsonAsync(busyTool, """{"query":"Cloud","searchFields":["longBusinessSummary","notes"]}"""))
        {
            Assert.True(busyMixed.RootElement.GetProperty("partialResult").GetBoolean());
            Assert.Equal("busy", busyMixed.RootElement.GetProperty("sourceStatuses").GetProperty("notes").GetString());
            Assert.Equal(1, busyMixed.RootElement.GetProperty("totalMatchCount").GetInt32());
        }

        // 4. unavailable: solo -> DATA_UNAVAILABLE; mixed -> partialResult: true
        var unavailTool = CreateTool(gateway, noteSource: new TestNoteSource(exception: new DataUnavailableException("Corrupt", isBusy: false)));
        ToolException unavailSoloEx = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(unavailTool, """{"query":"hybrid","searchFields":["notes"]}"""));
        Assert.Equal(ToolErrorCodes.DataUnavailable, unavailSoloEx.Code);

        using (JsonDocument unavailMixed = await InvokeJsonAsync(unavailTool, """{"query":"Cloud","searchFields":["longBusinessSummary","notes"]}"""))
        {
            Assert.True(unavailMixed.RootElement.GetProperty("partialResult").GetBoolean());
            Assert.Equal("unavailable", unavailMixed.RootElement.GetProperty("sourceStatuses").GetProperty("notes").GetString());
            Assert.Equal(1, unavailMixed.RootElement.GetProperty("totalMatchCount").GetInt32());
        }
    }

    [Fact]
    public async Task CompactEvictedSnapshot_StreamsLongTextWithoutMutatingCache()
    {
        var compactRecord = MakeRecord("NVDA", shortName: "NVIDIA", summary: null, hasBusinessSummary: true);
        var compactSnapshot = CreateSnapshot(
            new[] { compactRecord },
            longTextMode: MetadataLongTextMode.CompactEvicted);

        var streamedProvider = new TestSnapshotProvider(
            compactSnapshot,
            new Dictionary<string, TickerLongTextProjection>(StringComparer.OrdinalIgnoreCase)
            {
                ["NVDA"] = new TickerLongTextProjection("Accelerated GPU and AI data center platform", "Check Q4 earnings", null),
            });

        var gateway = new TestSearchGateway(new[] { "NVDA" }, compactSnapshot);
        var tool = CreateTool(gateway, snapshotProvider: streamedProvider);

        using JsonDocument resp = await InvokeJsonAsync(tool, """{"query":"GPU","searchFields":["longBusinessSummary"],"includeSnippets":true}""");
        JsonElement root = resp.RootElement;
        Assert.Equal(1, root.GetProperty("totalMatchCount").GetInt32());
        JsonElement match = root.GetProperty("matches").EnumerateArray().Single();
        Assert.Equal("NVDA", match.GetProperty("symbol").GetString());
        Assert.NotEmpty(match.GetProperty("snippets").EnumerateArray().ToArray());
        Assert.True(streamedProvider.StreamCallCount >= 1);
        Assert.Null(compactSnapshot.RecordsBySymbol["NVDA"].LongBusinessSummary);
    }

    [Fact]
    public async Task UnreadableSymbols_AreIsolated_RemainingSymbolsSearchable_AndWarningsContainNoPaths()
    {
        var snapshot = CreateSnapshot(
            records: new[] { MakeRecord("MSFT", shortName: "Microsoft", summary: "Cloud software") },
            unreadableSymbols: new[] { "CORRUPT-1", "CORRUPT-2" });
        var tool = CreateTool(new TestSearchGateway(new[] { "MSFT", "CORRUPT-1", "CORRUPT-2" }, snapshot));

        using JsonDocument resp = await InvokeJsonAsync(tool, """{"query":"Cloud"}""");
        JsonElement root = resp.RootElement;
        Assert.Equal(1, root.GetProperty("totalMatchCount").GetInt32());
        Assert.Equal(2, root.GetProperty("metadataCoverage").GetProperty("unreadableMetadataCount").GetInt32());

        string[] warnings = root.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToArray();
        Assert.Single(warnings);
        Assert.Contains("2 metadata file(s)", warnings[0], StringComparison.Ordinal);
        Assert.DoesNotContain("\\", warnings[0], StringComparison.Ordinal);
        Assert.DoesNotContain("/", warnings[0], StringComparison.Ordinal);
        Assert.All(warnings[0], ch => Assert.True(ch < 128));
    }

    [Fact]
    public async Task StoreResult_IntegratesWithRunScreener_AndAsOfDateRefusesNewTextColumns()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(30, "msft", "7203.T");
        await fixture.SeedMetadataAsync("7203-T", TickerMetadata.Unknown with
        {
            ShortName = "Toyota Motor Corp",
            LongBusinessSummary = "Global automotive manufacturer specializing in hybrid vehicles.",
        });
        await fixture.SeedMetadataAsync("MSFT", TickerMetadata.Unknown with
        {
            ShortName = "Microsoft Corp",
            LongBusinessSummary = "Enterprise cloud computing and AI software platform.",
        });

        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = fixture.Settings.TickerListPath,
        };
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        using McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(new StringWriter()));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument advanced = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_search_tickers",
            """{"query":"hybrid ONEAR/1 vehicles NOT computing","querySyntax":"advanced","searchFields":["longBusinessSummary"]}"""))!;
        Assert.False(McpTestSupport.IsError(advanced), advanced.RootElement.ToString());
        JsonElement advancedStructured = McpTestSupport.Structured(advanced);
        Assert.Equal("advanced", advancedStructured.GetProperty("querySyntax").GetString());
        Assert.Equal(new[] { "longBusinessSummary" }, advancedStructured.GetProperty("searchFields").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal("All", advancedStructured.GetProperty("matchMode").GetString());
        Assert.Equal("matchCount", advancedStructured.GetProperty("sortBy").GetString());
        Assert.Equal(new[] { "7203-T" }, MatchedSymbols(advancedStructured));

        using JsonDocument presetDispatch = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_search_tickers",
            """{"savedQueryId":"preset:supply_chain_upstream"}"""))!;
        Assert.False(McpTestSupport.IsError(presetDispatch), presetDispatch.RootElement.ToString());
        JsonElement presetStructured = McpTestSupport.Structured(presetDispatch);
        Assert.Equal("advanced", presetStructured.GetProperty("querySyntax").GetString());
        Assert.Equal(new[] { "longBusinessSummary", "shortName", "longName", "sector", "industry", "tag" },
            presetStructured.GetProperty("searchFields").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal("All", presetStructured.GetProperty("matchMode").GetString());
        Assert.Equal("relevance", presetStructured.GetProperty("sortBy").GetString());

        using JsonDocument nullFieldsDispatch = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_search_tickers",
            """{"savedQueryId":"preset:supply_chain_upstream","searchFields":null}"""))!;
        Assert.True(McpTestSupport.IsError(nullFieldsDispatch), nullFieldsDispatch.RootElement.ToString());
        JsonElement nullFieldsErr = McpTestSupport.Structured(nullFieldsDispatch);
        Assert.Equal(ToolErrorCodes.InvalidArgument, nullFieldsErr.GetProperty("code").GetString());
        Assert.Equal("searchFields", nullFieldsErr.GetProperty("param").GetString());

        // 1. sa_search_tickers with storeResult: true -> resultId -> sa_run_screener
        using JsonDocument searchResp = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            "sa_search_tickers",
            """{"query":"hybrid","storeResult":true,"includeMatches":false}"""))!;
        Assert.False(McpTestSupport.IsError(searchResp), searchResp.RootElement.ToString());
        JsonElement searchStructured = McpTestSupport.Structured(searchResp);
        Assert.Equal("plain", searchStructured.GetProperty("querySyntax").GetString());
        Assert.Equal(1, searchStructured.GetProperty("totalMatchCount").GetInt32());
        Assert.False(searchStructured.TryGetProperty("matches", out _));
        string resultId = searchStructured.GetProperty("resultId").GetString()!;
        Assert.StartsWith("res_", resultId, StringComparison.Ordinal);

        using JsonDocument screenerResp = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            "sa_run_screener",
            $$$"""{"symbolsFromResultId":"{{{resultId}}}","conditionTree":{"left":{"price":"Close"},"comparison":"GreaterThan","right":0}}"""))!;
        Assert.False(McpTestSupport.IsError(screenerResp), screenerResp.RootElement.ToString());
        string[] screenedSymbols = McpTestSupport.Structured(screenerResp)
            .GetProperty("matchedSymbols")
            .EnumerateArray()
            .Select(m => m.GetString()!)
            .ToArray();
        Assert.Equal(new[] { "7203-T" }, screenedSymbols);

        // 2. L-04 carryover: ScreenerAsOfColumnGuard refuses the 4 new text snapshot columns with asOfDate
        foreach (string columnName in new[] { "Business Summary", "Notes", "Reminder", "Short Name" })
        {
            using JsonDocument asOfResp = (await McpTestSupport.CallAsync(
                runtime.Dispatcher,
                "sa_run_screener",
                $$$"""{"symbols":["MSFT"],"asOfDate":"2025-01-15","conditionTree":{"left":{"column":"{{{columnName}}}"},"comparison":"Contains","right":"AI"}}"""))!;
            Assert.True(McpTestSupport.IsError(asOfResp), $"Expected asOfDate refusal for column '{columnName}'.");
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(asOfResp));
        }
    }

    [Fact]
    public async Task QueryBoundaryValidation_EnforcesRawLengthNfkcLengthTokenLengthAndUniqueTokenLimit()
    {
        var tool = CreateTool(new TestSearchGateway(new[] { "MSFT" }, MetadataSearchSnapshot.Empty));

        // 1. Raw length > 512 -> LIMIT_EXCEEDED
        string rawTooLong = new('a', 513);
        ToolException rawEx = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, JsonSerializer.Serialize(new { query = rawTooLong })));
        Assert.Equal(ToolErrorCodes.LimitExceeded, rawEx.Code);
        Assert.Equal("query", rawEx.Parameter);

        // 2. NFKC normalized length > 256 (U+337F expands to 4 chars: 65 * 4 = 260 > 256, while raw length 65 <= 512) -> INVALID_ARGUMENT
        string nfkcTooLong = new('\u337F', 65);
        ToolException nfkcEx = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, JsonSerializer.Serialize(new { query = nfkcTooLong })));
        Assert.Equal(ToolErrorCodes.InvalidArgument, nfkcEx.Code);
        Assert.Equal("query", nfkcEx.Parameter);

        // 3. Single token > 64 NFKC chars -> INVALID_ARGUMENT
        string tokenTooLong = new('b', 65);
        ToolException tokenEx = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, JsonSerializer.Serialize(new { query = tokenTooLong })));
        Assert.Equal(ToolErrorCodes.InvalidArgument, tokenEx.Code);
        Assert.Equal("query", tokenEx.Parameter);

        // 4. Unique token count > 10 -> LIMIT_EXCEEDED
        ToolException countEx = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, """{"query":"t1 t2 t3 t4 t5 t6 t7 t8 t9 t10 t11"}"""));
        Assert.Equal(ToolErrorCodes.LimitExceeded, countEx.Code);
        Assert.Equal("query", countEx.Parameter);
    }

    [Fact]
    public async Task MultipleNotes_SnippetsFollowDeterministicUpdatedAtDescThenIdAscOrder()
    {
        var snapshot = CreateSnapshot(new[] { MakeRecord("MSFT", shortName: "Microsoft") });
        var gateway = new TestSearchGateway(new[] { "MSFT" }, snapshot);

        DateTime newer = FixedUtc.AddDays(2);
        DateTime older = FixedUtc.AddDays(-1);
        var idLow = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var idHigh = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var idOld = Guid.Parse("00000000-0000-0000-0000-000000000003");

        var noteSource = new TestNoteSource(notes: new[]
        {
            new Note(idOld, "alpha note-old", older, older) { RelatedTicker = "MSFT" },
            new Note(idHigh, "alpha note-tie-high", newer, newer) { RelatedTicker = "MSFT" },
            new Note(idLow, "alpha note-tie-low", newer, newer) { RelatedTicker = "MSFT" },
        });

        var tool = CreateTool(gateway, noteSource: noteSource);
        using JsonDocument resp = await InvokeJsonAsync(tool, """{"query":"alpha","searchFields":["notes"],"includeSnippets":true}""");
        JsonElement match = resp.RootElement.GetProperty("matches").EnumerateArray().Single();
        string[] snippetTexts = match.GetProperty("snippets").EnumerateArray().Select(s => s.GetProperty("text").GetString()!).ToArray();

        Assert.Equal(3, snippetTexts.Length);
        Assert.Contains("note-tie-low", snippetTexts[0], StringComparison.Ordinal);
        Assert.Contains("note-tie-high", snippetTexts[1], StringComparison.Ordinal);
        Assert.Contains("note-old", snippetTexts[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task MetadataUnavailable_SoloThrowsDataUnavailable_MixedReturnsPartialResultWithNotes()
    {
        var unavailableGateway = new TestSearchGateway(
            new[] { "MSFT" },
            MetadataSearchSnapshot.Empty,
            snapshotException: new DataUnavailableException("Metadata storage locked"));

        var noteSource = new TestNoteSource(notes: new[]
        {
            new Note(Guid.Parse("00000000-0000-0000-0000-000000000010"), "Strong cloud momentum", FixedUtc, FixedUtc)
            {
                RelatedTicker = "MSFT",
            },
        });

        var tool = CreateTool(unavailableGateway, noteSource: noteSource);

        // Solo metadata search -> DATA_UNAVAILABLE
        ToolException soloEx = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, """{"query":"cloud"}"""));
        Assert.Equal(ToolErrorCodes.DataUnavailable, soloEx.Code);

        // Mixed metadata + notes search -> partialResult: true, metadata: unavailable, notes: ok
        using JsonDocument mixedResp = await InvokeJsonAsync(tool, """{"query":"cloud","searchFields":["longBusinessSummary","notes"]}""");
        JsonElement root = mixedResp.RootElement;
        Assert.True(root.GetProperty("partialResult").GetBoolean());
        Assert.Equal("unavailable", root.GetProperty("sourceStatuses").GetProperty("metadata").GetString());
        Assert.Equal("ok", root.GetProperty("sourceStatuses").GetProperty("notes").GetString());
        Assert.Equal(1, root.GetProperty("totalMatchCount").GetInt32());
        Assert.Equal("MSFT", root.GetProperty("matches").EnumerateArray().Single().GetProperty("symbol").GetString());
    }

    [Fact]
    public async Task UnreadableMetadataCount_IsScopedToUniverse_AndStreamFailureThrowsDataUnavailable()
    {
        // INV-4: out-of-universe unreadable symbol must NOT inflate unreadableMetadataCount
        var snapshot = CreateSnapshot(
            records: new[] { MakeRecord("MSFT", shortName: "Microsoft", summary: "Cloud software") },
            unreadableSymbols: new[] { "CORRUPT-IN", "CORRUPT-OUTSIDE" });
        var scopedTool = CreateTool(new TestSearchGateway(new[] { "MSFT", "CORRUPT-IN" }, snapshot));

        using (JsonDocument resp = await InvokeJsonAsync(scopedTool, """{"query":"Cloud"}"""))
        {
            JsonElement cov = resp.RootElement.GetProperty("metadataCoverage");
            int universeCount = cov.GetProperty("universeCount").GetInt32();
            int withMetadata = cov.GetProperty("withMetadataCount").GetInt32();
            int unreadable = cov.GetProperty("unreadableMetadataCount").GetInt32();
            Assert.Equal(2, universeCount);
            Assert.Equal(1, withMetadata);
            Assert.Equal(1, unreadable);
            Assert.True(withMetadata + unreadable <= universeCount);
        }

        // StreamLongTextChunksAsync throwing DataUnavailableException -> ToolException(DATA_UNAVAILABLE)
        var compactRecord = MakeRecord("NVDA", shortName: "NVIDIA", summary: null, hasBusinessSummary: true);
        var compactSnapshot = CreateSnapshot(new[] { compactRecord }, longTextMode: MetadataLongTextMode.CompactEvicted);
        var failingProvider = new TestSnapshotProvider(
            compactSnapshot,
            new Dictionary<string, TickerLongTextProjection>(),
            streamException: new DataUnavailableException("Parquet read failed"));
        var streamFailTool = CreateTool(new TestSearchGateway(new[] { "NVDA" }, compactSnapshot), snapshotProvider: failingProvider);

        ToolException streamEx = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(streamFailTool, """{"query":"GPU","searchFields":["longBusinessSummary"]}"""));
        Assert.Equal(ToolErrorCodes.DataUnavailable, streamEx.Code);
    }

    [Fact]
    public async Task CompactEvicted_StreamingUnreadableSymbols_AggregatesWithoutDoubleCountOrFallbackAndKeepsPartialResultFalse()
    {
        var msftRecord = MakeRecord("MSFT", shortName: "Microsoft", summary: null, hasBusinessSummary: true);
        var bad1Record = MakeRecord("BAD1", shortName: "CorruptOne", summary: null, hasBusinessSummary: true);
        var bad2Record = MakeRecord("BAD2", shortName: "CorruptTwo", summary: null, hasBusinessSummary: true);
        var snapshot = CreateSnapshot(new[] { msftRecord, bad1Record, bad2Record }, longTextMode: MetadataLongTextMode.CompactEvicted);

        var longText = new Dictionary<string, TickerLongTextProjection>(StringComparer.OrdinalIgnoreCase)
        {
            ["MSFT"] = new("Cloud GPU platform summary", null, null),
            // BAD1 fails during phase 1 search streaming (so it must not fall back to ShortName match on "CorruptOne" or "GPU" and must not be double-counted).
            // BAD2 succeeds in phase 1 (or was matched via ShortName) and fails in phase 2 snippet streaming, testing deduplicated aggregation across both phases.
            ["BAD2"] = new("Cloud GPU platform summary", null, null),
        };

        int streamInvocation = 0;
        var provider = new TestSnapshotProvider(
            snapshot,
            longText,
            unreadableSelector: _ =>
            {
                streamInvocation++;
                return streamInvocation == 1
                    ? new[] { "BAD1" }
                    : new[] { "BAD1", "BAD2" };
            });

        // Query matches MSFT + BAD2 via streamed longBusinessSummary ("GPU"), plus BAD1 if fallback weren't suppressed? Wait: BAD1 has ShortName "CorruptOne" so query "GPU" wouldn't match BAD1 anyway;
        // also verify ShortName token would NOT match BAD1 when BAD1 is reported unreadable during streaming!
        var tool = CreateTool(new TestSearchGateway(new[] { "MSFT", "BAD1", "BAD2" }, snapshot), snapshotProvider: provider);

        using JsonDocument resp = await InvokeJsonAsync(
            tool,
            """{"query":"GPU","searchFields":["longBusinessSummary","shortName"],"includeSnippets":true}""");
        JsonElement root = resp.RootElement;

        Assert.False(root.GetProperty("partialResult").GetBoolean());
        Assert.Equal("ok", root.GetProperty("sourceStatuses").GetProperty("metadata").GetString());

        JsonElement coverage = root.GetProperty("metadataCoverage");
        Assert.Equal(3, coverage.GetProperty("universeCount").GetInt32());
        Assert.Equal(1, coverage.GetProperty("withMetadataCount").GetInt32());
        Assert.Equal(2, coverage.GetProperty("unreadableMetadataCount").GetInt32());

        string[] warnings = root.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToArray();
        string streamingWarning = Assert.Single(warnings, w => w.Contains("long-text streaming", StringComparison.Ordinal));
        Assert.Contains("2 metadata file(s) were unreadable during long-text streaming and skipped.", streamingWarning, StringComparison.Ordinal);
        Assert.DoesNotContain(".parquet", streamingWarning, StringComparison.OrdinalIgnoreCase);

        // Verify fallback exclusion: when searching "CorruptOne", BAD1 failed streaming so it must NOT fall back to RecordsBySymbol["BAD1"].
        streamInvocation = 0;
        var providerFallbackCheck = new TestSnapshotProvider(
            snapshot,
            longText,
            unreadableSelector: _ => new[] { "BAD1" });
        var toolFallbackCheck = CreateTool(new TestSearchGateway(new[] { "MSFT", "BAD1", "BAD2" }, snapshot), snapshotProvider: providerFallbackCheck);
        using JsonDocument fallbackResp = await InvokeJsonAsync(
            toolFallbackCheck,
            """{"query":"CorruptOne","searchFields":["longBusinessSummary","shortName"]}""");
        Assert.Equal(0, fallbackResp.RootElement.GetProperty("totalMatchCount").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdvancedSearch_UsesRealAstAndMeasuredRelevance_InFullAndCompact(bool compact)
    {
        var rows = new[]
        {
            MakeRecord("ZZZ", summary: "alpha beta", shortName: "allowed"),
            MakeRecord("AAA", summary: "alpha  beta alpha  beta", shortName: "allowed"),
            MakeRecord("REV", summary: "beta alpha", shortName: "allowed"),
            MakeRecord("DENY", summary: "alpha beta", shortName: "allowed blocked"),
            MakeRecord("FIELD", summary: "allowed alpha beta", shortName: "not qualified"),
            MakeRecord("SPLIT", summary: "alpha", reminder: "beta", shortName: "allowed"),
        };
        var snapshot = compact
            ? CreateSnapshot(rows.Select(row => row with { LongBusinessSummary = null, Reminder = null }),
                longTextMode: MetadataLongTextMode.CompactEvicted)
            : CreateSnapshot(rows);
        var provider = new TestSnapshotProvider(snapshot, rows.ToDictionary(row => row.CanonicalSymbol,
            row => new TickerLongTextProjection(row.LongBusinessSummary, row.Reminder, null), StringComparer.OrdinalIgnoreCase));
        var handles = new McpResultHandleStore();
        var tool = CreateTool(new TestSearchGateway(rows.Select(row => row.CanonicalSymbol).ToArray(), snapshot),
            snapshotProvider: provider, handles: handles);

        using JsonDocument ordered = await InvokeJsonAsync(tool,
            """{"query":"shortName:allowed alpha ONEAR/2 beta NOT shortName:blocked","querySyntax":"advanced","searchFields":["shortName","longBusinessSummary","reminder"],"sortBy":"relevance","includeSnippets":true,"storeResult":true}""");
        Assert.Equal(new[] { "ZZZ", "AAA" }, MatchedSymbols(ordered));
        Assert.False(ordered.RootElement.GetProperty("partialResult").GetBoolean());
        string id = ordered.RootElement.GetProperty("resultId").GetString()!;
        Assert.Equal(new[] { "ZZZ", "AAA" }, handles.ResolveSymbols(id, 0, 10));

        using JsonDocument undirected = await InvokeJsonAsync(tool,
            """{"query":"shortName:allowed alpha NEAR/2 beta -shortName:blocked","querySyntax":"advanced","searchFields":["shortName","longBusinessSummary","reminder"],"sortBy":"symbol"}""");
        Assert.Equal(new[] { "AAA", "REV", "ZZZ" }, MatchedSymbols(undirected));

        using JsonDocument phrase = await InvokeJsonAsync(tool,
            """{"query":"shortName:allowed \"alpha beta\"","querySyntax":"advanced","searchFields":["shortName","longBusinessSummary","reminder"],"sortBy":"symbol"}""");
        Assert.Equal(new[] { "DENY", "ZZZ" }, MatchedSymbols(phrase));

        using JsonDocument legacy = await InvokeJsonAsync(tool,
            """{"query":"alpha beta","searchFields":["longBusinessSummary","reminder"],"sortBy":"symbol"}""");
        Assert.Equal(new[] { "AAA", "DENY", "FIELD", "REV", "SPLIT", "ZZZ" }, MatchedSymbols(legacy));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdvancedEvidenceFailure_DoesNotReturnAnIncompletePageOrStoreAHandle(bool compact)
    {
        var snapshot = CreateSnapshot(
            new[] { MakeRecord("OK", summary: compact ? null : "alpha beta"), MakeRecord("LOST", hasBusinessSummary: true) },
            unreadableSymbols: compact ? null : new[] { "LOST" },
            longTextMode: compact ? MetadataLongTextMode.CompactEvicted : MetadataLongTextMode.Full);
        var handles = new McpResultHandleStore();
        var provider = new TestSnapshotProvider(snapshot, new Dictionary<string, TickerLongTextProjection>
        {
            ["OK"] = new("alpha beta", null, null),
            // No callback or projection for a row that was already loaded into the compact snapshot.
        });
        var gateway = new TestSearchGateway(new[] { "OK", "LOST" }, snapshot);
        var tool = CreateTool(gateway, snapshotProvider: provider, handles: handles);
        ToolException unavailable = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool,
            """{"query":"alpha ONEAR/1 beta","querySyntax":"advanced","searchFields":["longBusinessSummary"],"limit":1,"storeResult":true}"""));
        Assert.Equal(ToolErrorCodes.DataUnavailable, unavailable.Code);
        Assert.Empty(handles.SnapshotMostRecentFirst());

        // The unavailable row can be proved false without knowing its long text.
        using JsonDocument proven = await InvokeJsonAsync(tool,
            """{"query":"symbol:OK alpha ONEAR/1 beta","querySyntax":"advanced","searchFields":["symbol","longBusinessSummary"],"storeResult":true}""");
        Assert.Equal(new[] { "OK" }, MatchedSymbols(proven));
        Assert.Single(handles.SnapshotMostRecentFirst());
    }

    [Fact]
    public async Task AdvancedMissingAndBusyNotes_AreUnknownUnderNot_ButHealthyEmptyIsFalse()
    {
        var snapshot = CreateSnapshot(new[] { MakeRecord("MSFT", summary: "alpha beta") });
        var gateway = new TestSearchGateway(new[] { "MSFT" }, snapshot);
        var handles = new McpResultHandleStore();
        const string query = """{"query":"symbol:MSFT NOT notes:coal","querySyntax":"advanced","searchFields":["symbol","notes"],"storeResult":true}""";
        string missingPath = Path.Combine(Path.GetTempPath(), $"sa_missing_notes_{Guid.NewGuid():N}.db");
        var missing = CreateTool(gateway, noteSource: new SqliteReadOnlyNoteSource(missingPath), handles: handles);
        Assert.Equal(ToolErrorCodes.DataUnavailable, (await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(missing, query))).Code);
        var busy = CreateTool(gateway, noteSource: new TestNoteSource(exception: new DataUnavailableException("Locked", isBusy: true)), handles: handles);
        Assert.Equal(ToolErrorCodes.DataUnavailable, (await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(busy, query))).Code);
        Assert.Empty(handles.SnapshotMostRecentFirst());

        using JsonDocument healthy = await InvokeJsonAsync(CreateTool(gateway, handles: handles), query);
        Assert.Equal(new[] { "MSFT" }, MatchedSymbols(healthy));
        Assert.Single(handles.SnapshotMostRecentFirst());
    }

    [Fact]
    public async Task AdvancedOccurrenceLimit_DoesNotStoreTruncatedResults()
    {
        var snapshot = CreateSnapshot(new[]
        {
            MakeRecord("OK", summary: "a b"),
            MakeRecord("LATE", summary: "a b" + new string('a', AstQueryEvaluator.MaxOccurrencesPerToken + 1) + "b"),
        });
        var handles = new McpResultHandleStore();
        var tool = CreateTool(new TestSearchGateway(new[] { "OK", "LATE" }, snapshot), handles: handles);
        ToolException ex = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool,
            """{"query":"a ONEAR/1 b","querySyntax":"advanced","searchFields":["longBusinessSummary"],"sortBy":"relevance","limit":1,"storeResult":true}"""));
        Assert.Equal(ToolErrorCodes.LimitExceeded, ex.Code);
        Assert.Empty(handles.SnapshotMostRecentFirst());
    }

    [Fact]
    public async Task SavedQueries_RespectExplicitSyntaxRejectFiltersAndLeaveSavedStateUnchanged()
    {
        var snapshot = CreateSnapshot(new[]
        {
            MakeRecord("AAA", summary: "plain", tag: "plain"),
            MakeRecord("BBB", summary: "plain NOT denied", tag: "plain NOT denied"),
        });
        var saved = new SearchQueryTemplate
        {
            PresetId = "preset:good",
            QuerySyntax = "advanced",
            QueryText = "plain NOT denied",
            SearchFields = new() { "tag" },
            MatchMode = "All",
            SortBy = "symbol",
            LastExecutionCoverage = new() { MatchedCount = 42 },
        };
        var invalidTag = new SearchQueryTemplate { PresetId = "preset:tag", QueryText = "plain", TagFilter = "tag" };
        var invalidRelation = new SearchQueryTemplate { QueryText = "plain", RelationFilter = " " };
        var defaultSyntax = new SearchQueryTemplate { QueryText = "plain NOT denied", QuerySyntax = "" };
        var invalidSyntax = new SearchQueryTemplate { QueryText = "plain", QuerySyntax = "future" };
        var futureSchema = new SearchQueryTemplate { QueryText = "plain", SchemaVersion = SearchQueryTemplate.CurrentSchemaVersion + 1 };
        var gateway = new TestSearchGateway(new[] { "AAA", "BBB" }, snapshot);
        var tool = new SearchTickersTool(gateway, new EmptyMetadataSearchSnapshotProvider(), new EmptyTickerGroupResolver(),
            new TestNoteSource(), new McpLimits(), templateSource: new TestSavedQuerySource(invalidRelation, defaultSyntax, invalidSyntax, futureSchema),
            presetCatalog: new TestPresetCatalog(saved, invalidTag));

        using JsonDocument scheduled = await InvokeJsonAsync(tool, """{"savedQueryId":"preset:good","searchFields":["longBusinessSummary"]}""");
        Assert.Equal(new[] { "AAA" }, MatchedSymbols(scheduled));
        Assert.Equal("advanced", scheduled.RootElement.GetProperty("querySyntax").GetString());
        Assert.Equal(new[] { "longBusinessSummary" }, scheduled.RootElement.GetProperty("searchFields").EnumerateArray().Select(x => x.GetString()).ToArray());

        using JsonDocument explicitPlain = await InvokeJsonAsync(tool, """{"savedQueryId":"preset:good","querySyntax":"plain"}""");
        Assert.Equal(new[] { "BBB" }, MatchedSymbols(explicitPlain));
        Assert.Equal("plain", explicitPlain.RootElement.GetProperty("querySyntax").GetString());
        Assert.Equal(new[] { "tag" }, explicitPlain.RootElement.GetProperty("searchFields").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal("All", explicitPlain.RootElement.GetProperty("matchMode").GetString());
        Assert.Equal("symbol", explicitPlain.RootElement.GetProperty("sortBy").GetString());

        using JsonDocument inheritedPlain = await InvokeJsonAsync(tool, JsonSerializer.Serialize(new { savedQueryId = defaultSyntax.Id }));
        Assert.Equal(new[] { "BBB" }, MatchedSymbols(inheritedPlain));
        Assert.Equal("plain", inheritedPlain.RootElement.GetProperty("querySyntax").GetString());

        using JsonDocument overriddenInvalid = await InvokeJsonAsync(tool, JsonSerializer.Serialize(new { savedQueryId = invalidSyntax.Id, querySyntax = "plain" }));
        Assert.Equal(2, MatchedSymbols(overriddenInvalid).Length);

        foreach (string args in new[]
        {
            """{"query":"plain","savedQueryId":"preset:good"}""",
            """{"savedQueryId":"preset:tag","querySyntax":"plain"}""",
            JsonSerializer.Serialize(new { savedQueryId = invalidRelation.Id }),
            JsonSerializer.Serialize(new { savedQueryId = invalidSyntax.Id }),
            JsonSerializer.Serialize(new { savedQueryId = futureSchema.Id }),
        })
        {
            ToolException ex = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, args));
            Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
            Assert.Equal("savedQueryId", ex.Parameter);
        }

        Assert.Equal(42, saved.LastExecutionCoverage!.MatchedCount);
    }

    [Fact]
    public async Task SavedQueries_ApplySearchFieldsMatchModeAndSortBy_WithExplicitPrecedenceAndFailClosedValidation()
    {
        var snapshot = CreateSnapshot(new[]
        {
            MakeRecord("7203-T", shortName: "Toyota Motor", summary: "Automotive maker"),
            MakeRecord("AAA", shortName: "Alpha", summary: "alpha beta"),
            MakeRecord("ZZZ", shortName: "Beta", summary: "beta alpha"),
        });
        var noteSource = new TestNoteSource(notes: new[]
        {
            new Note(Guid.Parse("00000000-0000-0000-0000-000000000101"), "\u70ba\u66ff\u30ea\u30b9\u30af \u6d77\u5916\u5c55\u958b", FixedUtc, FixedUtc)
            {
                RelatedTicker = "AAA",
            },
        });
        var savedSymbolOnly = new SearchQueryTemplate
        {
            QuerySyntax = "plain",
            QueryText = "Toyota alpha",
            SearchFields = new() { "symbol" },
            MatchMode = "Any",
            SortBy = "symbol",
        };
        var savedPlainAny = new SearchQueryTemplate
        {
            QuerySyntax = "plain",
            QueryText = "alpha gamma",
            SearchFields = new() { "longBusinessSummary" },
            MatchMode = "Any",
            SortBy = "symbol",
        };
        var savedAdvancedAll = new SearchQueryTemplate
        {
            QuerySyntax = "advanced",
            QueryText = "alpha beta",
            SearchFields = new() { "longBusinessSummary" },
            MatchMode = "All",
            SortBy = "relevance",
        };
        var savedAdvancedAndAny = new SearchQueryTemplate
        {
            QuerySyntax = "advanced",
            QueryText = "alpha beta",
            SearchFields = new() { "longBusinessSummary" },
            MatchMode = "Any",
            SortBy = "symbol",
        };
        var savedEmptyDefaults = new SearchQueryTemplate
        {
            QuerySyntax = "",
            QueryText = "alpha",
            SearchFields = new(),
            MatchMode = " ",
            SortBy = "",
        };
        var savedFieldPrefixed = new SearchQueryTemplate
        {
            QuerySyntax = "advanced",
            QueryText = "notes:\u70BA\u66FF",
            SearchFields = new() { "notes" },
        };
        var invalidSavedField = new SearchQueryTemplate
        {
            QueryText = "alpha",
            SearchFields = new() { "notesCache" },
        };
        var invalidSavedMatchMode = new SearchQueryTemplate
        {
            QueryText = "alpha",
            MatchMode = "Some",
        };
        var invalidSavedSortBy = new SearchQueryTemplate
        {
            QueryText = "alpha",
            SortBy = "date",
        };

        var gateway = new TestSearchGateway(new[] { "7203-T", "AAA", "ZZZ" }, snapshot);
        var tool = new SearchTickersTool(
            gateway,
            new EmptyMetadataSearchSnapshotProvider(),
            new EmptyTickerGroupResolver(),
            noteSource,
            new McpLimits(),
            templateSource: new TestSavedQuerySource(
                savedSymbolOnly, savedPlainAny, savedAdvancedAll, savedAdvancedAndAny,
                savedEmptyDefaults, savedFieldPrefixed, invalidSavedField, invalidSavedMatchMode, invalidSavedSortBy),
            presetCatalog: new EmbeddedRelationPresetCatalog());

        // 1. Saved searchFields=["symbol"] must match 0 for "Toyota alpha" (7203-T has Toyota in shortName, not symbol)
        using JsonDocument symbolOnlyResp = await InvokeJsonAsync(tool, JsonSerializer.Serialize(new { savedQueryId = savedSymbolOnly.Id }));
        Assert.Empty(MatchedSymbols(symbolOnlyResp));
        Assert.Equal(new[] { "symbol" }, symbolOnlyResp.RootElement.GetProperty("searchFields").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal("Any", symbolOnlyResp.RootElement.GetProperty("matchMode").GetString());
        Assert.Equal("symbol", symbolOnlyResp.RootElement.GetProperty("sortBy").GetString());
        Assert.Equal("plain", symbolOnlyResp.RootElement.GetProperty("querySyntax").GetString());

        // 2. Built-in preset (preset:fx_export_sensitivity) includes "notes" in searchFields and sorts by "relevance"
        using JsonDocument fxPresetResp = await InvokeJsonAsync(tool, """{"savedQueryId":"preset:fx_export_sensitivity"}""");
        Assert.Equal(new[] { "AAA" }, MatchedSymbols(fxPresetResp));
        Assert.Equal(new[] { "longBusinessSummary", "tag", "notes" },
            fxPresetResp.RootElement.GetProperty("searchFields").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal("All", fxPresetResp.RootElement.GetProperty("matchMode").GetString());
        Assert.Equal("relevance", fxPresetResp.RootElement.GetProperty("sortBy").GetString());
        Assert.Equal("advanced", fxPresetResp.RootElement.GetProperty("querySyntax").GetString());

        // 3. Explicit overrides take precedence independently; scalar JSON null falls back to saved value
        using JsonDocument explicitOverrides = await InvokeJsonAsync(tool, JsonSerializer.Serialize(new
        {
            savedQueryId = savedSymbolOnly.Id,
            searchFields = new[] { "shortName" },
            matchMode = (string?)null,
            sortBy = "matchCount",
        }));
        Assert.Equal(new[] { "7203-T", "AAA" }, MatchedSymbols(explicitOverrides));
        Assert.Equal(new[] { "shortName" }, explicitOverrides.RootElement.GetProperty("searchFields").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal("Any", explicitOverrides.RootElement.GetProperty("matchMode").GetString());
        Assert.Equal("matchCount", explicitOverrides.RootElement.GetProperty("sortBy").GetString());

        // 4. Empty/whitespace saved options fall back to defaults (8 metadata fields, All, matchCount, plain)
        using JsonDocument defaultsResp = await InvokeJsonAsync(tool, JsonSerializer.Serialize(new { savedQueryId = savedEmptyDefaults.Id }));
        Assert.Equal(TickerSearchFieldNames.DefaultFields.Select(TickerSearchFieldNames.ToJsonName).ToArray(),
            defaultsResp.RootElement.GetProperty("searchFields").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal("All", defaultsResp.RootElement.GetProperty("matchMode").GetString());
        Assert.Equal("matchCount", defaultsResp.RootElement.GetProperty("sortBy").GetString());
        Assert.Equal("plain", defaultsResp.RootElement.GetProperty("querySyntax").GetString());

        // 5. Direct searchFields: null fails closed with INVALID_ARGUMENT at "searchFields" (never falls back to saved.SearchFields)
        ToolException directNullFields = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool,
            $$$"""{"savedQueryId":"{{{savedSymbolOnly.Id}}}","searchFields":null}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, directNullFields.Code);
        Assert.Equal("searchFields", directNullFields.Parameter);

        // 6. Deterministic 4-case param attribution for querySyntax="advanced" + matchMode="Any"
        ToolException bothSaved = await Assert.ThrowsAsync<ToolException>(() =>
            InvokeAsync(tool, JsonSerializer.Serialize(new { savedQueryId = savedAdvancedAndAny.Id })));
        Assert.Equal(ToolErrorCodes.InvalidArgument, bothSaved.Code);
        Assert.Equal("savedQueryId", bothSaved.Parameter);

        ToolException explicitAnySavedAdv = await Assert.ThrowsAsync<ToolException>(() =>
            InvokeAsync(tool, JsonSerializer.Serialize(new { savedQueryId = savedAdvancedAll.Id, matchMode = "Any" })));
        Assert.Equal(ToolErrorCodes.InvalidArgument, explicitAnySavedAdv.Code);
        Assert.Equal("matchMode", explicitAnySavedAdv.Parameter);

        ToolException explicitAdvSavedAny = await Assert.ThrowsAsync<ToolException>(() =>
            InvokeAsync(tool, JsonSerializer.Serialize(new { savedQueryId = savedPlainAny.Id, querySyntax = "advanced" })));
        Assert.Equal(ToolErrorCodes.InvalidArgument, explicitAdvSavedAny.Code);
        Assert.Equal("querySyntax", explicitAdvSavedAny.Parameter);

        ToolException bothExplicit = await Assert.ThrowsAsync<ToolException>(() =>
            InvokeAsync(tool, """{"query":"alpha beta","querySyntax":"advanced","matchMode":"Any"}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, bothExplicit.Code);
        Assert.Equal("matchMode", bothExplicit.Parameter);

        // 7. Invalid saved SearchFields / MatchMode / SortBy fail closed at "savedQueryId"
        foreach (Guid badId in new[] { invalidSavedField.Id, invalidSavedMatchMode.Id, invalidSavedSortBy.Id })
        {
            ToolException badSaved = await Assert.ThrowsAsync<ToolException>(() =>
                InvokeAsync(tool, JsonSerializer.Serialize(new { savedQueryId = badId })));
            Assert.Equal(ToolErrorCodes.InvalidArgument, badSaved.Code);
            Assert.Equal("savedQueryId", badSaved.Parameter);
        }

        // 8. Saved advanced query with field:term overridden by explicit searchFields excluding that field -> param "searchFields"
        using JsonDocument savedFieldIncluded = await InvokeJsonAsync(tool, JsonSerializer.Serialize(new { savedQueryId = savedFieldPrefixed.Id }));
        Assert.Equal(new[] { "AAA" }, MatchedSymbols(savedFieldIncluded));

        ToolException fieldOverrideExcluded = await Assert.ThrowsAsync<ToolException>(() =>
            InvokeAsync(tool, JsonSerializer.Serialize(new { savedQueryId = savedFieldPrefixed.Id, searchFields = new[] { "symbol" } })));
        Assert.Equal(ToolErrorCodes.InvalidArgument, fieldOverrideExcluded.Code);
        Assert.Equal("searchFields", fieldOverrideExcluded.Parameter);
    }

    private static string?[] MatchedSymbols(JsonDocument response) => MatchedSymbols(response.RootElement);

    private static string?[] MatchedSymbols(JsonElement response) =>
        response.GetProperty("matches").EnumerateArray().Select(match => match.GetProperty("symbol").GetString()).ToArray();

    private sealed class TestPresetCatalog(params SearchQueryTemplate[] presets) : IRelationPresetCatalog
    {
        public IReadOnlyList<SearchQueryTemplate> GetPresets() => presets;

        public bool TryGetByPresetId(string presetId, out SearchQueryTemplate? template)
        {
            template = presets.SingleOrDefault(preset => preset.PresetId == presetId);
            return template is not null;
        }
    }

    private sealed class TestSavedQuerySource(params SearchQueryTemplate[] templates) : IReadOnlyTemplateSource
    {
        public Task<SearchQueryTemplate?> GetSearchQueryTemplateAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(templates.SingleOrDefault(template => template.Id == id));

        public Task<ScreenerTemplateListing> ListScreenerTemplatesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BacktestConditionTemplateListing> ListBacktestConditionTemplatesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ScreenerIndicatorTemplate?> GetScreenerTemplateAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BacktestConditionTemplate?> GetBacktestConditionTemplateAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutOfScopeCheck_ComputesExactOutsideCountWithSameAstAndDoesNotBroadenHandle(bool compact)
    {
        var rows = new[]
        {
            MakeRecord("AAA", summary: "alpha not-near",
                reminder: "inside evidence"),
            MakeRecord("BBB", summary: "alpha beta", reminder: null),
            MakeRecord("CCC", summary: "beta alpha", reminder: null),
            MakeRecord("DDD", summary: "alpha beta excluded", reminder: null),
        };
        var snapshot = compact
            ? CreateSnapshot(rows.Select(r => r with { LongBusinessSummary = null, Reminder = null }),
                longTextMode: MetadataLongTextMode.CompactEvicted)
            : CreateSnapshot(rows);
        var provider = new TestSnapshotProvider(snapshot, rows.ToDictionary(r => r.CanonicalSymbol,
            r => new TickerLongTextProjection(r.LongBusinessSummary, r.Reminder, null)));
        var handles = new McpResultHandleStore();
        string id = handles.Store("fixture", new[] { "AAA" }).ResultId;
        var gateway = new TestSearchGateway(rows.Select(r => r.CanonicalSymbol).ToArray(), snapshot);
        var tool = CreateTool(gateway, snapshotProvider: provider, handles: handles);
        Task<JsonDocument> Run(bool check) => InvokeJsonAsync(tool, JsonSerializer.Serialize(new
        {
            query = "alpha ONEAR/1 beta NOT excluded", querySyntax = "advanced",
            searchFields = new[] { "longBusinessSummary", "reminder" }, symbolsFromResultId = id,
            checkOutOfScope = check, storeResult = true,
        }));
        using JsonDocument off = await Run(false);
        Assert.False(off.RootElement.GetProperty("outOfScopeChecked").GetBoolean());
        Assert.False(off.RootElement.TryGetProperty("outOfScopeMatchCount", out _));
        Assert.Equal("not_mentioned", off.RootElement.GetProperty("zeroMatchReason").GetString());
        Assert.Equal(compact ? 1 : 0, provider.StreamCallCount);

        using JsonDocument on = await Run(true);
        Assert.True(on.RootElement.GetProperty("outOfScopeChecked").GetBoolean());
        Assert.Equal(1, on.RootElement.GetProperty("outOfScopeMatchCount").GetInt32());
        Assert.Equal("out_of_scope", on.RootElement.GetProperty("zeroMatchReason").GetString());
        Assert.Equal(0, on.RootElement.GetProperty("totalMatchCount").GetInt32());
        Assert.Empty(handles.ResolveSymbols(on.RootElement.GetProperty("resultId").GetString(), 0, 10));
        Assert.Equal(compact ? 3 : 0, provider.StreamCallCount);
    }

    [Fact]
    public async Task OutOfScopeCheck_DoesNotInferFromSkippedEmptyCappedOrUnreadableScopes()
    {
        string[] registered = { "AAA", "BBB", "CCC" };
        var rows = new[] { MakeRecord("AAA", shortName: "Other"), MakeRecord("BBB", shortName: "Target") };
        var handleStore = new McpResultHandleStore();
        string id = handleStore.Store("fixture", new[] { "AAA" }).ResultId;
        string emptyId = handleStore.Store("fixture", Array.Empty<string>()).ResultId;
        async Task<JsonDocument> Run(TestSearchGateway gateway, string handle, McpLimits? limits = null) =>
            await InvokeJsonAsync(CreateTool(gateway, handles: handleStore, limits: limits), JsonSerializer.Serialize(new
            {
                query = "Target", searchFields = new[] { "shortName" }, symbolsFromResultId = handle, checkOutOfScope = true,
            }));

        using JsonDocument empty = await Run(new TestSearchGateway(registered, CreateSnapshot(rows)), emptyId);
        Assert.False(empty.RootElement.GetProperty("outOfScopeChecked").GetBoolean());
        Assert.Equal("out_of_scope", empty.RootElement.GetProperty("zeroMatchReason").GetString()); // known empty scope, not a claimed outside hit
        Assert.False(empty.RootElement.TryGetProperty("outOfScopeMatchCount", out _));

        using JsonDocument capped = await Run(new TestSearchGateway(registered, CreateSnapshot(rows)), id, new McpLimits { MaxFilterEvaluationSymbols = 1 });
        Assert.False(capped.RootElement.GetProperty("outOfScopeChecked").GetBoolean());
        Assert.Equal("not_mentioned", capped.RootElement.GetProperty("zeroMatchReason").GetString());
        Assert.False(capped.RootElement.TryGetProperty("outOfScopeMatchCount", out _));

        using JsonDocument unreadable = await Run(new TestSearchGateway(registered, CreateSnapshot(rows, new[] { "CCC" })), id);
        Assert.False(unreadable.RootElement.GetProperty("outOfScopeChecked").GetBoolean());
        Assert.Equal("not_mentioned", unreadable.RootElement.GetProperty("zeroMatchReason").GetString());

        using JsonDocument complete = await Run(new TestSearchGateway(new[] { "AAA" }, CreateSnapshot(rows)), id);
        Assert.True(complete.RootElement.GetProperty("outOfScopeChecked").GetBoolean());
        Assert.Equal(0, complete.RootElement.GetProperty("outOfScopeMatchCount").GetInt32());
    }

    [Fact]
    public async Task ZeroMatchReason_UsesRequestedFieldsNotUnrelatedMetadata_AndPreservesNotesOnlyCoverage()
    {
        var snapshot = CreateSnapshot(new[] { MakeRecord("AAA", tag: "populated"), MakeRecord("BBB", shortName: "Target") });
        var gateway = new TestSearchGateway(new[] { "AAA", "BBB" }, snapshot);
        var handles = new McpResultHandleStore();
        string id = handles.Store("fixture", new[] { "AAA" }).ResultId;
        var notes = new TestNoteSource(new[]
        {
            new Note(Guid.NewGuid(), "unrelated body", FixedUtc, FixedUtc) { RelatedTicker = "AAA" },
        });
        var tool = CreateTool(gateway, noteSource: notes, handles: handles);
        using JsonDocument noShortName = await InvokeJsonAsync(tool, JsonSerializer.Serialize(new
        {
            query = "Target", searchFields = new[] { "shortName" }, symbolsFromResultId = id, checkOutOfScope = true,
        }));
        Assert.False(noShortName.RootElement.GetProperty("outOfScopeChecked").GetBoolean());
        Assert.Equal("data_insufficient", noShortName.RootElement.GetProperty("zeroMatchReason").GetString());

        var notesOnly = CreateTool(new TestSearchGateway(new[] { "AAA" }, MetadataSearchSnapshot.Empty), noteSource: notes);
        using JsonDocument notePresent = await InvokeJsonAsync(notesOnly, """{"query":"target","searchFields":["notes"],"checkOutOfScope":true}""");
        Assert.False(notePresent.RootElement.GetProperty("outOfScopeChecked").GetBoolean()); // unrestricted
        Assert.Equal("not_mentioned", notePresent.RootElement.GetProperty("zeroMatchReason").GetString());
        using JsonDocument hashtagAbsent = await InvokeJsonAsync(notesOnly, """{"query":"target","searchFields":["hashtags"]}""");
        Assert.Equal("data_insufficient", hashtagAbsent.RootElement.GetProperty("zeroMatchReason").GetString());
    }

    [Fact]
    public async Task OutOfScopeCheck_CompactMissingProjectionDoesNotReportAnUnverifiedCount()
    {
        var snapshot = CreateSnapshot(new[] { MakeRecord("AAA", hasBusinessSummary: true), MakeRecord("BBB", hasBusinessSummary: true) },
            longTextMode: MetadataLongTextMode.CompactEvicted);
        var provider = new TestSnapshotProvider(snapshot, new Dictionary<string, TickerLongTextProjection> { ["AAA"] = new("other", null, null) });
        var handles = new McpResultHandleStore();
        string id = handles.Store("fixture", new[] { "AAA" }).ResultId;
        var tool = CreateTool(new TestSearchGateway(new[] { "AAA", "BBB" }, snapshot), snapshotProvider: provider, handles: handles);
        using JsonDocument response = await InvokeJsonAsync(tool, JsonSerializer.Serialize(new
        {
            query = "target", searchFields = new[] { "longBusinessSummary" }, symbolsFromResultId = id, checkOutOfScope = true,
        }));
        Assert.Equal(2, provider.StreamCallCount);
        Assert.False(response.RootElement.GetProperty("outOfScopeChecked").GetBoolean());
        Assert.False(response.RootElement.TryGetProperty("outOfScopeMatchCount", out _));
    }

    [Fact]
    public async Task AliasDiagnostics_AreOptIn_AndNeverChangeRegisteredMatchesOrHandles()
    {
        var rows = CreateSnapshot(new[] { MakeRecord("MSFT", summary: "Alpha Beta") });
        var gateway = new TestSearchGateway(new[] { "MSFT" }, rows);
        var handles = new McpResultHandleStore();
        using var dictionary = new CandidateSource(new(KnowledgeStoreStatus.Ok, ImmutableArray.Create(
            AliasEntry("u-alpha", "Alpha"),
            AliasEntry("u-beta", "Beta"),
            AliasEntry("u-live", "Live", symbol: "msft"),
            AliasEntry("u-guarded", "AI", guarded: true),
            AliasEntry("u-collision", "Power"),
            AliasEntry("r-collision", "Power", registered: true))));
        var tool = CreateTool(gateway, handles: handles, knowledge: dictionary);

        using JsonDocument disabled = await InvokeJsonAsync(tool, """{"query":"Alpha Beta","storeResult":true}""");
        Assert.Equal(0, dictionary.DictionaryReads);
        Assert.False(disabled.RootElement.GetProperty("aliasDictionaryLoaded").GetBoolean());
        Assert.False(disabled.RootElement.TryGetProperty("unregisteredCandidates", out _));

        using JsonDocument enabled = await InvokeJsonAsync(tool,
            """{"query":"Alpha Beta","storeResult":true,"includeUnregisteredCandidates":true,"unregisteredCandidateLimit":1}""");
        Assert.Equal(1, dictionary.DictionaryReads);
        Assert.Equal("ok", enabled.RootElement.GetProperty("aliasDictionaryStatus").GetString());
        Assert.Equal(2, enabled.RootElement.GetProperty("totalUnregisteredCandidateCount").GetInt32());
        Assert.Equal("u-alpha", Assert.Single(enabled.RootElement.GetProperty("unregisteredCandidates").EnumerateArray()).GetProperty("entityId").GetString());
        Assert.Equal(MatchedSymbols(disabled), MatchedSymbols(enabled));
        var original = handles.ResolveSymbols(disabled.RootElement.GetProperty("resultId").GetString(), 0, 10);
        var diagnostic = handles.ResolveSymbols(enabled.RootElement.GetProperty("resultId").GetString(), 0, 10);
        Assert.Equal(new[] { "MSFT" }, diagnostic);
        Assert.Equal(original, diagnostic);

        using JsonDocument negated = await InvokeJsonAsync(tool,
            """{"query":"Alpha NOT Beta","querySyntax":"advanced","includeUnregisteredCandidates":true}""");
        Assert.Equal("u-alpha", Assert.Single(negated.RootElement.GetProperty("unregisteredCandidates").EnumerateArray()).GetProperty("entityId").GetString());
        using JsonDocument collision = await InvokeJsonAsync(tool,
            """{"query":"POWER live RAIL AI","includeUnregisteredCandidates":true}""");
        Assert.Equal(0, collision.RootElement.GetProperty("totalUnregisteredCandidateCount").GetInt32());
        Assert.True(collision.RootElement.GetProperty("aliasDictionaryLoaded").GetBoolean());
        using JsonDocument protectedAlias = await InvokeJsonAsync(tool, """{"query":"株式会社AI","includeUnregisteredCandidates":true}""");
        Assert.Equal("u-guarded", Assert.Single(protectedAlias.RootElement.GetProperty("unregisteredCandidates").EnumerateArray()).GetProperty("entityId").GetString());
    }

    [Theory]
    [InlineData(KnowledgeStoreStatus.Ok, true, "limit_exceeded")]
    [InlineData(KnowledgeStoreStatus.Missing, false, "missing")]
    [InlineData(KnowledgeStoreStatus.Corrupt, false, "corrupt")]
    [InlineData(KnowledgeStoreStatus.UnsupportedVersion, false, "unsupported_version")]
    public async Task AliasDiagnostics_UnknownCountsAreNotMistakenForValidEmpty(KnowledgeStoreStatus status, bool loaded, string provenance)
    {
        var snapshot = CreateSnapshot(new[] { MakeRecord("MSFT", summary: "Something else") });
        using var dictionary = new CandidateSource(new(status, ImmutableArray.Create(AliasEntry("u1", "Alpha"), AliasEntry("u2", "Beta"))));
        var tool = CreateTool(new TestSearchGateway(new[] { "MSFT" }, snapshot), knowledge: dictionary, limits: new McpLimits { MaxFilterEvaluationSymbols = 1 });
        using JsonDocument response = await InvokeJsonAsync(tool,
            """{"query":"Alpha","searchFields":["longBusinessSummary"],"includeUnregisteredCandidates":true}""");
        Assert.Equal(provenance, response.RootElement.GetProperty("aliasDictionaryStatus").GetString());
        Assert.Equal(loaded, response.RootElement.GetProperty("aliasDictionaryLoaded").GetBoolean());
        Assert.Equal(JsonValueKind.Null, response.RootElement.GetProperty("totalUnregisteredCandidateCount").ValueKind);
        Assert.Empty(response.RootElement.GetProperty("unregisteredCandidates").EnumerateArray());
        Assert.Equal("not_mentioned", response.RootElement.GetProperty("zeroMatchReason").GetString());
    }

    [Theory]
    [InlineData("""{"query":"alpha","unregisteredCandidateLimit":1}""")]
    [InlineData("""{"query":"alpha","includeUnregisteredCandidates":true,"unregisteredCandidateLimit":0}""")]
    [InlineData("""{"query":"alpha","includeUnregisteredCandidates":true,"unregisteredCandidateLimit":21}""")]
    [InlineData("""{"query":"alpha","includeUnregisteredCandidates":true,"unregisteredCandidateLimit":4294967297}""")]
    public async Task AliasDiagnostics_RejectsInvalidPageLimitBeforeReadingDictionary(string args)
    {
        using var dictionary = new CandidateSource(new(KnowledgeStoreStatus.Ok, ImmutableArray<EntityDictionaryEntry>.Empty));
        var tool = CreateTool(new TestSearchGateway(Array.Empty<string>(), MetadataSearchSnapshot.Empty), knowledge: dictionary);
        var ex = await Assert.ThrowsAsync<ToolException>(() => InvokeAsync(tool, args));
        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
        Assert.Equal("unregisteredCandidateLimit", ex.Parameter);
        Assert.Equal(0, dictionary.DictionaryReads);
    }

    [Fact]
    public async Task AliasDiagnostics_DefaultPageIsTenWithKnownTotalAndZeroReason()
    {
        var snapshot = CreateSnapshot(new[] { MakeRecord("MSFT", summary: "Something else") });
        var entities = Enumerable.Range(1, 12).Select(i => AliasEntry($"u{i}", $"alias{i}")).ToImmutableArray();
        using var dictionary = new CandidateSource(new(KnowledgeStoreStatus.Ok, entities));
        var tool = CreateTool(new TestSearchGateway(new[] { "MSFT" }, snapshot), knowledge: dictionary);
        using JsonDocument response = await InvokeJsonAsync(tool, JsonSerializer.Serialize(new
        {
            query = string.Join(" ", entities.Take(10).Select(entity => entity.CanonicalName)),
            includeUnregisteredCandidates = true, searchFields = new[] { "longBusinessSummary" },
        }));
        Assert.Equal(10, response.RootElement.GetProperty("totalUnregisteredCandidateCount").GetInt32());
        Assert.Equal(10, response.RootElement.GetProperty("unregisteredCandidates").GetArrayLength());
        Assert.Equal("unregistered", response.RootElement.GetProperty("zeroMatchReason").GetString());

        // Advanced syntax allows more unique leaves than the plain 10-token limit.
        using JsonDocument paged = await InvokeJsonAsync(tool, JsonSerializer.Serialize(new
        {
            query = string.Join(" ", entities.Select(entity => entity.CanonicalName)), querySyntax = "advanced", includeUnregisteredCandidates = true,
        }));
        Assert.Equal(12, paged.RootElement.GetProperty("totalUnregisteredCandidateCount").GetInt32());
        Assert.Equal(10, paged.RootElement.GetProperty("unregisteredCandidates").GetArrayLength());
    }

    private static EntityDictionaryEntry AliasEntry(string id, string name, string? symbol = null, bool registered = false, bool guarded = false) =>
        new(EntityDictionaryEntry.CurrentSchemaVersion, id, symbol, name, EntityKind.UnlistedCompany,
            ImmutableArray<string>.Empty, null, null, registered, 0, guarded, "fixture", FixedUtc);

    private sealed class CandidateSource(EntityDictionarySnapshot result) : IKnowledgeSnapshotProvider, IEntityDictionarySnapshotProvider
    {
        public int DictionaryReads { get; private set; }

        public Task<EntityDictionarySnapshot> GetEntityDictionaryAsync(CancellationToken cancellationToken = default)
        {
            DictionaryReads++;
            return Task.FromResult(result);
        }

        public Task<KnowledgeSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Alias diagnostics must not read other knowledge stores.");

        public void Dispose() { }
    }

    private static SearchTickersTool CreateTool(
        IReadOnlyStockAnalyzerGateway gateway,
        IMetadataSearchSnapshotProvider? snapshotProvider = null,
        IReadOnlyNoteSource? noteSource = null,
        McpResultHandleStore? handles = null,
        McpLimits? limits = null,
        IKnowledgeSnapshotProvider? knowledge = null) =>
        new(
            gateway,
            snapshotProvider ?? new EmptyMetadataSearchSnapshotProvider(),
            new EmptyTickerGroupResolver(),
            noteSource ?? new TestNoteSource(),
            limits ?? new McpLimits(),
            handles,
            knowledgeProvider: knowledge);

    private static async Task<string> InvokeAsync(SearchTickersTool tool, string argumentsJson)
    {
        using JsonDocument doc = JsonDocument.Parse(argumentsJson);
        return await tool.InvokeAsync(doc.RootElement, CancellationToken.None);
    }

    private static async Task<JsonDocument> InvokeJsonAsync(SearchTickersTool tool, string argumentsJson)
        => JsonDocument.Parse(await InvokeAsync(tool, argumentsJson));

    private static TickerSearchRecord MakeRecord(
        string symbol,
        string? shortName = null,
        string? longName = null,
        string? sector = null,
        string? industry = null,
        string? summary = null,
        string? reminder = null,
        string? tag = null,
        bool? hasBusinessSummary = null) =>
        new(
            CanonicalSymbol: symbol,
            ShortName: shortName,
            LongName: longName,
            Region: "US",
            Sector: sector,
            Industry: industry,
            Currency: "USD",
            Tag: tag,
            MetadataLastUpdatedUtc: FixedUtc,
            HasBusinessSummary: hasBusinessSummary ?? !string.IsNullOrWhiteSpace(summary),
            LongBusinessSummary: summary,
            Reminder: reminder,
            NotesCache: null);

    private static MetadataSearchSnapshot CreateSnapshot(
        IEnumerable<TickerSearchRecord> records,
        IEnumerable<string>? unreadableSymbols = null,
        MetadataLongTextMode longTextMode = MetadataLongTextMode.Full)
    {
        var bySymbol = records.ToDictionary(r => r.CanonicalSymbol, StringComparer.OrdinalIgnoreCase);
        ImmutableHashSet<string> unreadable = unreadableSymbols is null
            ? ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase)
            : unreadableSymbols.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);

        return new MetadataSearchSnapshot(
            recordsBySymbol: bySymbol,
            registeredTags: ImmutableArray<string>.Empty,
            tagToSymbols: ImmutableDictionary<string, ImmutableHashSet<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
            symbolToTags: ImmutableDictionary<string, ImmutableArray<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
            unreadableSymbols: unreadable,
            diagnostics: new MetadataSnapshotDiagnostics(
                DirectoryFingerprintSha256: "test-fingerprint",
                IndexedFileCount: bySymbol.Count,
                UnreadableMetadataCount: unreadable.Count,
                MaxMetadataLastUpdatedUtc: bySymbol.Count > 0 ? FixedUtc : null,
                BuiltAtUtc: FixedUtc,
                IndexStatus: MetadataSnapshotIndexStatus.MemoryHit,
                LongTextMode: longTextMode,
                BuildElapsedMilliseconds: 1));
    }

    private sealed class TestSearchGateway : EmptyReadOnlyStockAnalyzerGateway
    {
        private readonly IReadOnlyList<string> _tickers;
        private readonly MetadataSearchSnapshot _snapshot;
        private readonly Exception? _snapshotException;

        public TestSearchGateway(
            IReadOnlyList<string> tickers,
            MetadataSearchSnapshot snapshot,
            Exception? snapshotException = null)
        {
            _tickers = tickers;
            _snapshot = snapshot;
            _snapshotException = snapshotException;
        }

        public override Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_tickers);

        public override Task<MetadataSearchSnapshot> GetMetadataSearchSnapshotAsync(CancellationToken cancellationToken = default)
        {
            if (_snapshotException is not null)
            {
                throw _snapshotException;
            }

            return Task.FromResult(_snapshot);
        }
    }

    private sealed class TestSnapshotProvider : IMetadataSearchSnapshotProvider
    {
        private readonly MetadataSearchSnapshot _snapshot;
        private readonly IReadOnlyDictionary<string, TickerLongTextProjection> _longText;
        private readonly Exception? _streamException;
        private readonly Func<IReadOnlyCollection<string>, IReadOnlyCollection<string>>? _unreadableSelector;

        public TestSnapshotProvider(
            MetadataSearchSnapshot snapshot,
            IReadOnlyDictionary<string, TickerLongTextProjection> longText,
            Exception? streamException = null,
            Func<IReadOnlyCollection<string>, IReadOnlyCollection<string>>? unreadableSelector = null)
        {
            _snapshot = snapshot;
            _longText = longText;
            _streamException = streamException;
            _unreadableSelector = unreadableSelector;
        }

        public int StreamCallCount { get; private set; }

        public Task<MetadataSearchSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_snapshot);

        public Task StreamLongTextChunksAsync(
            IReadOnlyCollection<string> canonicalSymbols,
            Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
            CancellationToken cancellationToken = default)
            => StreamLongTextChunksAsync(canonicalSymbols, onChunkAsync, onUnreadableSymbols: null, cancellationToken);

        public async Task StreamLongTextChunksAsync(
            IReadOnlyCollection<string> canonicalSymbols,
            Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
            Action<IReadOnlyCollection<string>>? onUnreadableSymbols,
            CancellationToken cancellationToken = default)
        {
            StreamCallCount++;
            if (_streamException is not null)
            {
                throw _streamException;
            }

            IReadOnlyCollection<string>? unreadable = _unreadableSelector?.Invoke(canonicalSymbols);
            var unreadableSet = unreadable is { Count: > 0 }
                ? new HashSet<string>(unreadable, StringComparer.OrdinalIgnoreCase)
                : null;

            var chunk = new Dictionary<string, TickerLongTextProjection>(StringComparer.OrdinalIgnoreCase);
            foreach (string symbol in canonicalSymbols)
            {
                if (unreadableSet is not null && unreadableSet.Contains(symbol))
                {
                    continue;
                }

                if (_longText.TryGetValue(symbol, out TickerLongTextProjection? projection))
                {
                    chunk[symbol] = projection;
                }
            }

            if (chunk.Count > 0)
            {
                await onChunkAsync(chunk, cancellationToken).ConfigureAwait(false);
            }

            if (unreadable is { Count: > 0 })
            {
                onUnreadableSymbols?.Invoke(unreadable);
            }
        }
    }

    private sealed class TestNoteSource : IReadOnlyNoteSource
    {
        private readonly IReadOnlyList<Note> _notes;
        private readonly Exception? _exception;

        public TestNoteSource(IReadOnlyList<Note>? notes = null, Exception? exception = null)
        {
            _notes = notes ?? Array.Empty<Note>();
            _exception = exception;
        }

        public int CallCount { get; private set; }

        public Task<IReadOnlyList<Note>> GetActiveNotesAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (_exception is not null)
            {
                throw _exception;
            }

            return Task.FromResult(_notes);
        }

        public Task<IReadOnlyList<Note>> GetCatalystNotesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Note>>(Array.Empty<Note>());

        public Task<IReadOnlyDictionary<Guid, Note>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, Note>>(new Dictionary<Guid, Note>());
    }

    private sealed class EmptyTickerGroupResolver : ITickerGroupResolver
    {
        public Task<GroupMembers> ResolveAsync(Guid groupId, int maxFilterEvaluationSymbols, CancellationToken cancellationToken = default)
            => throw new GroupNotFoundException(groupId);
    }
}
