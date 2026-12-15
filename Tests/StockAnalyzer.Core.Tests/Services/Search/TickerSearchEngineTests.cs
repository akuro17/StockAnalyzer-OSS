#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using System.Threading;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Search;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class TickerSearchEngineTests
{
    private readonly TickerSearchEngine _engine = new();

    private static TickerSearchRecord CreateRecord(
        string symbol,
        string? shortName = null,
        string? longName = null,
        string? sector = null,
        string? industry = null,
        string? tag = null,
        string? summary = null,
        string? reminder = null,
        string? notesCache = null) =>
        new(
            CanonicalSymbol: symbol,
            ShortName: shortName,
            LongName: longName,
            Region: "US",
            Sector: sector,
            Industry: industry,
            Currency: "USD",
            Tag: tag,
            MetadataLastUpdatedUtc: new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
            HasBusinessSummary: !string.IsNullOrWhiteSpace(summary),
            LongBusinessSummary: summary,
            Reminder: reminder,
            NotesCache: notesCache);

    private static void AssertValidUtf16Surrogates(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                Assert.True(
                    i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]),
                    $"Orphaned high surrogate at index {i}.");
                i++;
            }
            else
            {
                Assert.False(
                    char.IsLowSurrogate(text[i]),
                    $"Orphaned low surrogate at index {i}.");
            }
        }
    }

    [Fact]
    public void NormalizeText_AsciiInput_ReturnsSameReferenceWithoutAllocation()
    {
        string input = "Cloud Infrastructure AI 123";
        string result = TickerSearchTextNormalizer.NormalizeText(input);
        Assert.Same(input, result);
    }

    [Fact]
    public void NormalizeText_StripsBomAndZwspAndPreservesZwjAndIvs()
    {
        Assert.Equal(string.Empty, TickerSearchTextNormalizer.NormalizeText("\uFEFF\u200B\uFEFF"));
        Assert.Equal("NVDA", TickerSearchTextNormalizer.NormalizeText("\uFEFFNV\u200BDA\uFEFF"));

        string zwjAndIvs = "\uFEFF\uD83D\uDC68\u200D\uD83D\uDC69\u200D\uD83D\uDC67 \u8FBA\uDB40\uDD00\u200B";
        string normalized = TickerSearchTextNormalizer.NormalizeText(zwjAndIvs);
        Assert.DoesNotContain('\uFEFF', normalized);
        Assert.DoesNotContain('\u200B', normalized);
        Assert.Contains('\u200D', normalized);
        Assert.Contains("\uDB40\uDD00", normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\r\n  ")]
    [InlineData("\uFEFF")]
    [InlineData("\u200B")]
    [InlineData("\u00A0\u3000")]
    public void ParseQuery_NullEmptyOrWhitespaceOrIgnoredFormatOnly_ReturnsInvalidArgument(string? rawQuery)
    {
        TickerSearchQueryParseResult result = TickerSearchTextNormalizer.ParseQuery(rawQuery);
        Assert.False(result.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.InvalidArgument, result.Error);
    }

    [Fact]
    public void ParseQuery_RawLengthOver512_ReturnsLimitExceeded()
    {
        string tooLong = new string('a', 513);
        TickerSearchQueryParseResult result = TickerSearchTextNormalizer.ParseQuery(tooLong);
        Assert.False(result.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.LimitExceeded, result.Error);
    }

    [Fact]
    public void ParseQuery_NfkcExpansionAttacks_ReturnInvalidArgument()
    {
        // U+FDFA expands to 18 chars in NFKC -> 64 * 18 = 1152 > 256
        string fdfaAttack = new string('\uFDFA', 64);
        TickerSearchQueryParseResult fdfaResult = TickerSearchTextNormalizer.ParseQuery(fdfaAttack);
        Assert.False(fdfaResult.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.InvalidArgument, fdfaResult.Error);

        // U+337F (square corporation ligature) expands to 4 chars -> 64 * 4 = 256 (> 64-char single token limit)
        string corp64 = new string('\u337F', 64);
        TickerSearchQueryParseResult corp64Result = TickerSearchTextNormalizer.ParseQuery(corp64);
        Assert.False(corp64Result.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.InvalidArgument, corp64Result.Error);

        // 65 * 4 = 260 > 256 normalized query limit
        string corp65 = new string('\u337F', 65);
        TickerSearchQueryParseResult corp65Result = TickerSearchTextNormalizer.ParseQuery(corp65);
        Assert.False(corp65Result.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.InvalidArgument, corp65Result.Error);
    }

    [Fact]
    public void ParseQuery_TokenLengthBoundaryAndDeduplicationAndMax10Terms()
    {
        string exact64 = new string('x', 64);
        TickerSearchQueryParseResult ok64 = TickerSearchTextNormalizer.ParseQuery(exact64);
        Assert.True(ok64.IsSuccess);
        Assert.Single(ok64.NormalizedTokens);

        string over64 = new string('x', 65);
        TickerSearchQueryParseResult fail65 = TickerSearchTextNormalizer.ParseQuery(over64);
        Assert.False(fail65.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.InvalidArgument, fail65.Error);

        // 10 unique tokens with duplicates (12 raw tokens -> 10 unique) must succeed without MoveToImmutable crash
        string tenWithDups = "AI cloud ai GPU Cloud t4 t5 t6 t7 t8 t9 t10";
        TickerSearchQueryParseResult ok10 = TickerSearchTextNormalizer.ParseQuery(tenWithDups);
        Assert.True(ok10.IsSuccess);
        Assert.Equal(10, ok10.NormalizedTokens.Length);
        Assert.Equal("AI", ok10.NormalizedTokens[0]);
        Assert.Equal("cloud", ok10.NormalizedTokens[1]);
        Assert.Equal("GPU", ok10.NormalizedTokens[2]);
        Assert.Equal("AI cloud GPU t4 t5 t6 t7 t8 t9 t10", ok10.NormalizedQuery);

        string elevenUnique = "t1 t2 t3 t4 t5 t6 t7 t8 t9 t10 t11";
        TickerSearchQueryParseResult fail11 = TickerSearchTextNormalizer.ParseQuery(elevenUnique);
        Assert.False(fail11.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.LimitExceeded, fail11.Error);
    }

    [Fact]
    public void PrepareHashtagTokens_AndSearch_GuardedAgainstEmptyHashOnlyTokens()
    {
        var hashOnly = ImmutableArray.Create("###");
        ImmutableArray<string> emptyTokens = TickerSearchTextNormalizer.PrepareHashtagTokens(hashOnly);
        Assert.Empty(emptyTokens);

        var mixed = ImmutableArray.Create("###", "#AI", "ai");
        ImmutableArray<string> stripped = TickerSearchTextNormalizer.PrepareHashtagTokens(mixed);
        Assert.Single(stripped);
        Assert.Equal("AI", stripped[0]);

        var notes = new List<Note>
        {
            new(Guid.NewGuid(), "Notes body without hashes", DateTime.UtcNow, DateTime.UtcNow)
            {
                RelatedTicker = "NVDA",
                Hashtags = ImmutableArray.Create("ai")
            }
        };
        var records = new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["NVDA"] = CreateRecord("NVDA", shortName: "NVIDIA")
        };

        // Hashtags-only search with "###" returns empty without hanging
        ImmutableArray<TickerSearchMatch> hashOnlyMatches = _engine.Search(
            new[] { "NVDA" },
            records,
            new TickerSearchRequest(hashOnly, ImmutableArray.Create(TickerSearchField.Hashtags)));
        Assert.Empty(hashOnlyMatches);

        // All mode with ["###", "ai"] across [Hashtags, Notes]: "###" cannot match Hashtags, so must fail if absent from Notes
        ImmutableArray<TickerSearchMatch> allModeMiss = _engine.Search(
            new[] { "NVDA" },
            records,
            new TickerSearchRequest(
                ImmutableArray.Create("###", "ai"),
                ImmutableArray.Create(TickerSearchField.Hashtags, TickerSearchField.Notes),
                MatchMode: TickerSearchMatchMode.All),
            notes);
        Assert.Empty(allModeMiss);
    }

    [Fact]
    public void Search_AllVsAnyMode_CrossFieldEvaluation()
    {
        var records = new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["NVDA"] = CreateRecord("NVDA", sector: "Technology", summary: "Graphics processing and AI accelerators."),
            ["MSFT"] = CreateRecord("MSFT", sector: "Technology", summary: "Enterprise cloud software.")
        };

        var tokens = ImmutableArray.Create("technology", "accelerators");

        ImmutableArray<TickerSearchMatch> allMatches = _engine.Search(
            new[] { "NVDA", "MSFT" },
            records,
            new TickerSearchRequest(tokens, TickerSearchFieldNames.DefaultFields, TickerSearchMatchMode.All));
        Assert.Single(allMatches);
        Assert.Equal("NVDA", allMatches[0].Symbol);

        ImmutableArray<TickerSearchMatch> anyMatches = _engine.Search(
            new[] { "NVDA", "MSFT" },
            records,
            new TickerSearchRequest(tokens, TickerSearchFieldNames.DefaultFields, TickerSearchMatchMode.Any));
        Assert.Equal(2, anyMatches.Length);
    }

    [Fact]
    public void Search_NonOverlappingLeftGreedyLongestMatch_CountsCorrectly()
    {
        var records = new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = CreateRecord("AAA", summary: "aaa"),
            ["ABNB"] = CreateRecord("ABNB", summary: "airbnb"),
            ["ABC"] = CreateRecord("ABC", summary: "abc")
        };

        // "aa" in "aaa" matches once (non-overlapping)
        ImmutableArray<TickerSearchMatch> repeatMatch = _engine.Search(
            new[] { "AAA" },
            records,
            new TickerSearchRequest(
                ImmutableArray.Create("aa"),
                ImmutableArray.Create(TickerSearchField.LongBusinessSummary)));
        Assert.Single(repeatMatch);
        Assert.Equal(1, repeatMatch[0].MatchCount);

        // ["ai", "airbnb"] in "airbnb": longest match wins -> 1 match, and All mode still succeeds
        ImmutableArray<TickerSearchMatch> longestMatch = _engine.Search(
            new[] { "ABNB" },
            records,
            new TickerSearchRequest(
                ImmutableArray.Create("ai", "airbnb"),
                ImmutableArray.Create(TickerSearchField.LongBusinessSummary),
                MatchMode: TickerSearchMatchMode.All));
        Assert.Single(longestMatch);
        Assert.Equal(1, longestMatch[0].MatchCount);

        // ["ab", "bc"] in "abc": overlapping pair satisfies All mode with 1 non-overlapping match
        ImmutableArray<TickerSearchMatch> overlapAllMatch = _engine.Search(
            new[] { "ABC" },
            records,
            new TickerSearchRequest(
                ImmutableArray.Create("ab", "bc"),
                ImmutableArray.Create(TickerSearchField.LongBusinessSummary),
                MatchMode: TickerSearchMatchMode.All));
        Assert.Single(overlapAllMatch);
        Assert.Equal(1, overlapAllMatch[0].MatchCount);
    }

    [Fact]
    public void SaturateToInt32_ClampsOverflowSafely()
    {
        Assert.Equal(int.MaxValue, TickerSearchEngine.SaturateToInt32((long)int.MaxValue + 500));
        Assert.Equal(int.MinValue, TickerSearchEngine.SaturateToInt32((long)int.MinValue - 500));
        Assert.Equal(42, TickerSearchEngine.SaturateToInt32(42L));
    }

    [Fact]
    public void Search_TotalOrderSorting_ByMatchCountThenStructuredThenSymbol_AndBySymbol()
    {
        var records = new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase)
        {
            // Total 2 (both in Tag -> StructuredMatchCount = 0)
            ["AAA"] = CreateRecord("AAA", tag: "ai, ai-infra"),
            // Total 2 (both in LongBusinessSummary -> StructuredMatchCount = 2)
            ["ZZZ"] = CreateRecord("ZZZ", summary: "AI and AI"),
            // Total 2 (both in LongBusinessSummary -> StructuredMatchCount = 2, symbol < ZZZ)
            ["MMM"] = CreateRecord("MMM", summary: "AI and AI"),
            // Total 3
            ["TOP"] = CreateRecord("TOP", summary: "AI AI AI")
        };

        var universe = new[] { "ZZZ", "AAA", "TOP", "MMM" };
        var tokens = ImmutableArray.Create("ai");

        ImmutableArray<TickerSearchMatch> byCount = _engine.Search(
            universe,
            records,
            new TickerSearchRequest(tokens, TickerSearchFieldNames.DefaultFields, SortBy: TickerSearchSortBy.MatchCount));

        Assert.Equal(4, byCount.Length);
        Assert.Equal("TOP", byCount[0].Symbol);
        Assert.Equal("MMM", byCount[1].Symbol);
        Assert.Equal("ZZZ", byCount[2].Symbol);
        Assert.Equal("AAA", byCount[3].Symbol);

        ImmutableArray<TickerSearchMatch> bySymbol = _engine.Search(
            universe,
            records,
            new TickerSearchRequest(tokens, TickerSearchFieldNames.DefaultFields, SortBy: TickerSearchSortBy.Symbol));

        Assert.Equal(
            new[] { "AAA", "MMM", "TOP", "ZZZ" },
            new[] { bySymbol[0].Symbol, bySymbol[1].Symbol, bySymbol[2].Symbol, bySymbol[3].Symbol });
    }

    [Fact]
    public void Search_NotesAndHashtags_IgnoresDeletedCanonicalizesDotTickerAndAppliesTieBreakers()
    {
        DateTime sameTimestamp = new(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        DateTime older = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        var notes = new List<Note>
        {
            new(Guid.Parse("00000000-0000-0000-0000-000000000003"), "Older value thesis", older, older)
            {
                RelatedTicker = "BRK.B",
                Hashtags = ImmutableArray.Create("value-z", "value-a")
            },
            new(Guid.Parse("00000000-0000-0000-0000-000000000002"), "SameTime SecondId value", sameTimestamp, sameTimestamp)
            {
                RelatedTicker = "brk.b",
                Hashtags = ImmutableArray.Create("VALUE-B")
            },
            new(Guid.Parse("00000000-0000-0000-0000-000000000001"), "SameTime FirstId value", sameTimestamp, sameTimestamp)
            {
                RelatedTicker = "BRK-B",
                Hashtags = ImmutableArray.Create("value-a")
            },
            new(Guid.NewGuid(), "Deleted value thesis", sameTimestamp.AddDays(1), sameTimestamp.AddDays(1))
            {
                RelatedTicker = "BRK-B",
                IsDeleted = true,
                Hashtags = ImmutableArray.Create("deletedtag")
            }
        };

        var records = new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["BRK-B"] = CreateRecord("BRK-B", shortName: "Berkshire Hathaway")
        };

        ImmutableArray<TickerSearchMatch> noteMatches = _engine.Search(
            new[] { "BRK-B" },
            records,
            new TickerSearchRequest(
                ImmutableArray.Create("value"),
                ImmutableArray.Create(TickerSearchField.Notes, TickerSearchField.Hashtags),
                MatchMode: TickerSearchMatchMode.All,
                SnippetOptions: TickerSearchSnippetOptions.Default),
            notes);

        Assert.Single(noteMatches);
        Assert.Equal(3, noteMatches[0].FieldMatchCounts[TickerSearchField.Notes]);
        Assert.Equal(3, noteMatches[0].FieldMatchCounts[TickerSearchField.Hashtags]);
        Assert.Equal(3, noteMatches[0].Snippets.Length);
        Assert.Contains("FirstId", noteMatches[0].Snippets[0].Text);
        Assert.Contains("SecondId", noteMatches[0].Snippets[1].Text);
        Assert.Contains("Older", noteMatches[0].Snippets[2].Text);

        // Verify Ordinal ASC hashtag snippet order ("VALUE-B" < "value-a" < "value-z" in Ordinal)
        ImmutableArray<TickerSearchMatch> hashtagMatches = _engine.Search(
            new[] { "BRK-B" },
            records,
            new TickerSearchRequest(
                ImmutableArray.Create("value"),
                ImmutableArray.Create(TickerSearchField.Hashtags),
                SnippetOptions: TickerSearchSnippetOptions.Default),
            notes);

        Assert.Single(hashtagMatches);
        Assert.Equal(3, hashtagMatches[0].Snippets.Length);
        Assert.Equal("VALUE-B", hashtagMatches[0].Snippets[0].Text);
        Assert.Equal("value-a", hashtagMatches[0].Snippets[1].Text);
        Assert.Equal("value-z", hashtagMatches[0].Snippets[2].Text);
    }

    [Fact]
    public void Search_NotesCacheField_EvaluatesAndExtractsSnippetsWithoutExposingInMcpTryParse()
    {
        Assert.False(TickerSearchFieldNames.TryParse("notesCache", out _));
        Assert.Equal("notesCache", TickerSearchFieldNames.ToJsonName(TickerSearchField.NotesCache));

        var records = new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAPL"] = CreateRecord("AAPL", notesCache: "Cached thesis on services margin expansion.")
        };

        ImmutableArray<TickerSearchMatch> matches = _engine.Search(
            new[] { "AAPL" },
            records,
            new TickerSearchRequest(
                ImmutableArray.Create("margin"),
                ImmutableArray.Create(TickerSearchField.NotesCache),
                SnippetOptions: TickerSearchSnippetOptions.Default));

        Assert.Single(matches);
        Assert.Equal(1, matches[0].FieldMatchCounts[TickerSearchField.NotesCache]);
        Assert.Single(matches[0].Snippets);
        Assert.Equal(TickerSearchField.NotesCache, matches[0].Snippets[0].Field);
        Assert.Contains("margin", matches[0].Snippets[0].Text);
    }

    [Fact]
    public void ExtractSnippets_TwoPhaseHelper_ExtractsForPagedSlice()
    {
        TickerSearchRecord record = CreateRecord(
            symbol: "MSFT",
            summary: "Enterprise cloud platform for AI workloads.",
            reminder: "Check Azure AI growth.");

        var request = new TickerSearchRequest(
            ImmutableArray.Create("ai"),
            TickerSearchFieldNames.DefaultFields,
            SnippetOptions: null);

        ImmutableArray<TickerSearchMatch> noSnippets = _engine.Search(
            new[] { "MSFT" },
            new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase) { ["MSFT"] = record },
            request);
        Assert.Single(noSnippets);
        Assert.Empty(noSnippets[0].Snippets);

        ImmutableArray<TickerSearchSnippet> extracted = _engine.ExtractSnippets(record, "MSFT", request);
        Assert.Equal(2, extracted.Length);
        Assert.Equal(TickerSearchField.LongBusinessSummary, extracted[0].Field);
        Assert.Equal(TickerSearchField.Reminder, extracted[1].Field);
    }

    [Fact]
    public void Search_CancelledToken_ThrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var records = new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["NVDA"] = CreateRecord("NVDA", shortName: "NVIDIA")
        };

        Assert.Throws<OperationCanceledException>(() =>
            _engine.Search(
                new[] { "NVDA" },
                records,
                new TickerSearchRequest(ImmutableArray.Create("nvidia"), TickerSearchFieldNames.DefaultFields),
                cancellationToken: cts.Token));
    }

    [Fact]
    public void ExtractSnippetsForText_EmptyAndNull_ReturnsEmpty()
    {
        var tokens = ImmutableArray.Create("ai");
        Assert.Empty(TickerSearchEngine.ExtractSnippetsForText(null, tokens));
        Assert.Empty(TickerSearchEngine.ExtractSnippetsForText(string.Empty, tokens));
    }

    [Fact]
    public void ExtractSnippetsForText_MergesNearbyWindowsAndSplitsDistantWindows()
    {
        string closeText = "alpha HIT beta HIT gamma";
        ImmutableArray<string> merged = TickerSearchEngine.ExtractSnippetsForText(
            closeText,
            ImmutableArray.Create("hit"));
        Assert.Single(merged);
        Assert.Equal(closeText, merged[0]);

        string distantText = "HIT " + new string('a', 150) + " HIT";
        ImmutableArray<string> split = TickerSearchEngine.ExtractSnippetsForText(
            distantText,
            ImmutableArray.Create("hit"));
        Assert.Equal(2, split.Length);
        Assert.True(split[0].Length <= TickerSearchEngine.SnippetMaxUtf16Units);
        Assert.True(split[1].Length <= TickerSearchEngine.SnippetMaxUtf16Units);
    }

    [Fact]
    public void ExtractSnippetsForText_PreservesMatchedTokenUnderWideLeftContextAndHard80UnitCap()
    {
        // 40 surrogate-pair emojis (80 UTF-16 units) before "HIT"
        string emoji = "\uD83D\uDE80";
        var emojiBuilder = new StringBuilder();
        for (int i = 0; i < 40; i++)
        {
            emojiBuilder.Append(emoji);
        }
        emojiBuilder.Append("HIT");
        for (int i = 0; i < 30; i++)
        {
            emojiBuilder.Append(emoji);
        }

        ImmutableArray<string> emojiSnippets = TickerSearchEngine.ExtractSnippetsForText(
            emojiBuilder.ToString(),
            ImmutableArray.Create("hit"));
        Assert.Single(emojiSnippets);
        Assert.Contains("HIT", emojiSnippets[0]);
        Assert.True(emojiSnippets[0].Length <= TickerSearchEngine.SnippetMaxUtf16Units);
        AssertValidUtf16Surrogates(emojiSnippets[0]);

        // 30 IVS characters (90 UTF-16 units) before "KEY"
        string ivsChar = "\u8FBA\uDB40\uDD00";
        var ivsBuilder = new StringBuilder();
        for (int i = 0; i < 30; i++)
        {
            ivsBuilder.Append(ivsChar);
        }
        ivsBuilder.Append("KEY");
        for (int i = 0; i < 20; i++)
        {
            ivsBuilder.Append(ivsChar);
        }

        ImmutableArray<string> ivsSnippets = TickerSearchEngine.ExtractSnippetsForText(
            ivsBuilder.ToString(),
            ImmutableArray.Create("key"));
        Assert.Single(ivsSnippets);
        Assert.Contains("KEY", ivsSnippets[0]);
        Assert.True(ivsSnippets[0].Length <= TickerSearchEngine.SnippetMaxUtf16Units);
        AssertValidUtf16Surrogates(ivsSnippets[0]);
        string ivsSnippet = ivsSnippets[0];
        for (int i = 0; i < ivsSnippet.Length; i++)
        {
            if (ivsSnippet[i] == '\u8FBA')
            {
                Assert.True(
                    i + 2 < ivsSnippet.Length && ivsSnippet[i + 1] == '\uDB40' && ivsSnippet[i + 2] == '\uDD00',
                    "IVS variation selector was detached from base kanji.");
            }
        }

        // 64-char ASCII token after 40 ASCII chars must be retained in full within 80 UTF-16 units
        string token64 = "TOKEN_" + new string('Z', 58);
        string longAscii = new string('a', 40) + token64 + new string('b', 40);
        ImmutableArray<string> asciiSnippets = TickerSearchEngine.ExtractSnippetsForText(
            longAscii,
            ImmutableArray.Create(token64));
        Assert.Single(asciiSnippets);
        Assert.Contains(token64, asciiSnippets[0]);
        Assert.True(asciiSnippets[0].Length <= TickerSearchEngine.SnippetMaxUtf16Units);
    }

    [Fact]
    public void ExtractSnippetsForText_NfkcReverseMapping_PreservesLigatureHalfwidthAndNfdCombining()
    {
        // U+3231 (parenthesized ideograph stock) normalizes to "(U+682A)"
        ImmutableArray<string> ligatureSnippets = TickerSearchEngine.ExtractSnippetsForText(
            "prefix \u3231ABC suffix",
            ImmutableArray.Create("\u682A"));
        Assert.Single(ligatureSnippets);
        Assert.Contains("\u3231", ligatureSnippets[0]);
        Assert.True(ligatureSnippets[0].Length <= TickerSearchEngine.SnippetMaxUtf16Units);

        // U+FF76 + U+FF9E (halfwidth katakana ka + voiced mark) normalizes to U+30AC
        ImmutableArray<string> halfwidthSnippets = TickerSearchEngine.ExtractSnippetsForText(
            "test \uFF76\uFF9E\uFF7D industry",
            ImmutableArray.Create("\u30AC"));
        Assert.Single(halfwidthSnippets);
        Assert.Contains("\uFF76\uFF9E", halfwidthSnippets[0]);
        Assert.True(halfwidthSnippets[0].Length <= TickerSearchEngine.SnippetMaxUtf16Units);

        // U+304B + U+3099 (NFD hiragana ka + combining voiced mark) normalizes to U+304C
        ImmutableArray<string> nfdSnippets = TickerSearchEngine.ExtractSnippetsForText(
            "note \u304B\u3099\u3044\u3088\u3046 end",
            ImmutableArray.Create("\u304C"));
        Assert.Single(nfdSnippets);
        Assert.Contains("\u304B\u3099", nfdSnippets[0]);
        Assert.True(nfdSnippets[0].Length <= TickerSearchEngine.SnippetMaxUtf16Units);
    }

    [Fact]
    public void Search_Snippets_EnforcesMax3PerTickerInPriorityOrder()
    {
        var records = new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["NVDA"] = CreateRecord(
                symbol: "NVDA",
                shortName: "AI Corp",
                longName: "AI Corporation",
                sector: "AI Sector",
                industry: "AI Industry",
                tag: "AI",
                summary: "Leading AI platform.",
                reminder: "Review AI earnings.")
        };

        var notes = new List<Note>
        {
            new(Guid.NewGuid(), "Tracked AI demand.", DateTime.UtcNow, DateTime.UtcNow)
            {
                RelatedTicker = "NVDA",
                Hashtags = ImmutableArray.Create("ai")
            }
        };

        ImmutableArray<TickerSearchMatch> matches = _engine.Search(
            new[] { "NVDA" },
            records,
            new TickerSearchRequest(
                ImmutableArray.Create("ai"),
                TickerSearchFieldNames.AllFields,
                SnippetOptions: TickerSearchSnippetOptions.Default),
            notes);

        Assert.Single(matches);
        Assert.Equal(TickerSearchEngine.MaxSnippetsPerTicker, matches[0].Snippets.Length);
        Assert.Equal(TickerSearchField.LongBusinessSummary, matches[0].Snippets[0].Field);
        Assert.Equal(TickerSearchField.Notes, matches[0].Snippets[1].Field);
        Assert.Equal(TickerSearchField.Reminder, matches[0].Snippets[2].Field);
    }

    [Fact]
    public void Models_DateTimeKindValidation_RejectsLocalAndUnspecified()
    {
        DateTime localTime = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Local);
        DateTime unspecifiedTime = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Unspecified);
        DateTime utcTime = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);

        Assert.Throws<ArgumentException>(() => new TickerSearchRecord(
            "NVDA", null, null, null, null, null, null, null, localTime, false));
        Assert.Throws<ArgumentException>(() => new TickerSearchRecord(
            "NVDA", null, null, null, null, null, null, null, unspecifiedTime, false));

        Assert.Throws<ArgumentException>(() => new MetadataSnapshotDiagnostics(
            string.Empty, 0, 0, localTime, utcTime, MetadataSnapshotIndexStatus.MemoryHit, MetadataLongTextMode.Full, 0));
        Assert.Throws<ArgumentException>(() => new MetadataSnapshotDiagnostics(
            string.Empty, 0, 0, null, unspecifiedTime, MetadataSnapshotIndexStatus.MemoryHit, MetadataLongTextMode.Full, 0));
    }

    [Fact]
    public void TruncateByGraphemeUtf16_NeverSplitsSurrogatesOrIvs()
    {
        string text = "AB\uD83D\uDE80\u8FBA\uDB40\uDD00Z";
        Assert.Equal("AB", TickerSearchTextNormalizer.TruncateByGraphemeUtf16(text, 3));
        Assert.Equal("AB\uD83D\uDE80", TickerSearchTextNormalizer.TruncateByGraphemeUtf16(text, 4));
        Assert.Equal("AB\uD83D\uDE80", TickerSearchTextNormalizer.TruncateByGraphemeUtf16(text, 6));
        Assert.Equal("AB\uD83D\uDE80\u8FBA\uDB40\uDD00", TickerSearchTextNormalizer.TruncateByGraphemeUtf16(text, 7));
    }

    [Fact]
    public void TickerSearchFieldNames_TryParse_EnforcesStrictOrdinalMapping()
    {
        Assert.True(TickerSearchFieldNames.TryParse("longBusinessSummary", out TickerSearchField parsed));
        Assert.Equal(TickerSearchField.LongBusinessSummary, parsed);
        Assert.Equal("longBusinessSummary", TickerSearchFieldNames.ToJsonName(parsed));

        Assert.False(TickerSearchFieldNames.TryParse("businessSummary", out _));
        Assert.False(TickerSearchFieldNames.TryParse("Symbol", out _));
        Assert.False(TickerSearchFieldNames.TryParse("notesCache", out _));
        Assert.False(TickerSearchFieldNames.TryParse(null, out _));
        Assert.Equal(8, TickerSearchFieldNames.DefaultFields.Length);
        Assert.Equal(10, TickerSearchFieldNames.AllFields.Length);
    }
}
