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
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Search;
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

        // 1. sa_search_tickers with storeResult: true -> resultId -> sa_run_screener
        using JsonDocument searchResp = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            "sa_search_tickers",
            """{"query":"hybrid","storeResult":true,"includeMatches":false}"""))!;
        Assert.False(McpTestSupport.IsError(searchResp), searchResp.RootElement.ToString());
        JsonElement searchStructured = McpTestSupport.Structured(searchResp);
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

    private static SearchTickersTool CreateTool(
        IReadOnlyStockAnalyzerGateway gateway,
        IMetadataSearchSnapshotProvider? snapshotProvider = null,
        IReadOnlyNoteSource? noteSource = null,
        McpResultHandleStore? handles = null) =>
        new(
            gateway,
            snapshotProvider ?? new EmptyMetadataSearchSnapshotProvider(),
            new EmptyTickerGroupResolver(),
            noteSource ?? new TestNoteSource(),
            new McpLimits(),
            handles);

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
