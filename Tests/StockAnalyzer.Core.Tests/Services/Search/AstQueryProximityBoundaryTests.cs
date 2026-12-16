#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.Notes;
using System.Threading;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Search.Query;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class AstQueryProximityBoundaryTests
{
    [Fact]
    public void Parse_ValidAndBoundaryErrors_MatchPhase2Spec()
    {
        var fields = TickerSearchFieldNames.AllFields;

        // Valid NEAR/10, ONEAR/0, phrase, field:term, NOT, -term
        AstQueryParseResult ok = AstQueryParser.Parse("\"data center\" NEAR/10 power -coal NOT nuclear", fields);
        Assert.True(ok.IsSuccess, ok.ErrorMessage);
        Assert.Equal(3, ok.Root!.Clauses.Length);

        // N > 200 -> LimitExceeded
        AstQueryParseResult overN = AstQueryParser.Parse("a NEAR/201 b", fields);
        Assert.False(overN.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.LimitExceeded, overN.Error);

        // Leading zero NEAR/05 -> InvalidArgument
        AstQueryParseResult zeroPad = AstQueryParser.Parse("a NEAR/05 b", fields);
        Assert.False(zeroPad.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.InvalidArgument, zeroPad.Error);

        // Chained proximity -> InvalidArgument
        AstQueryParseResult chained = AstQueryParser.Parse("a NEAR/5 b NEAR/5 c", fields);
        Assert.False(chained.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.InvalidArgument, chained.Error);

        // Negation only -> InvalidArgument
        AstQueryParseResult negOnly = AstQueryParser.Parse("NOT coal", fields);
        Assert.False(negOnly.IsSuccess);
        Assert.Equal(TickerSearchQueryValidationError.InvalidArgument, negOnly.Error);
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("aa", "aa")]
    [InlineData("a", "bb")]
    [InlineData("ab", "ba")]
    public void Proximity_AgreesWithExhaustiveEnumeration(string left, string right)
    {
        for (int pattern = 0; pattern < 64; pattern++)
        {
            string text = new string(EnumerableCharacters(pattern));
            foreach (ProximityDirection direction in Enum.GetValues<ProximityDirection>())
            {
                for (int bound = 0; bound <= 4; bound++)
                {
                    int? expected = ExhaustiveGap(text, left, right, bound, direction);
                    bool hit = AstQueryEvaluator.EvaluateProximity(text, left, right, direction, bound,
                        out int actual, out bool capped);
                    Assert.False(capped);
                    Assert.Equal(expected.HasValue, hit);
                    Assert.Equal(expected ?? AstQueryEvaluator.NoProximityGapSentinel, actual);
                }
            }
        }

        static char[] EnumerableCharacters(int pattern)
        {
            var values = new char[6];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = (pattern & (1 << i)) == 0 ? 'a' : 'b';
            }

            return values;
        }

        static int? ExhaustiveGap(string text, string left, string right, int bound, ProximityDirection direction)
        {
            int? best = null;
            for (int i = 0; i <= text.Length - left.Length; i++)
            {
                if (!text.AsSpan(i, left.Length).SequenceEqual(left.AsSpan())) continue;
                for (int j = 0; j <= text.Length - right.Length; j++)
                {
                    if (!text.AsSpan(j, right.Length).SequenceEqual(right.AsSpan())) continue;
                    int gap = j - (i + left.Length);
                    if (gap < 0 && direction == ProximityDirection.Undirected)
                    {
                        gap = i - (j + right.Length);
                    }

                    if (gap >= 0 && gap <= bound)
                    {
                        best = Math.Min(best ?? gap, gap);
                    }
                }
            }

            return best;
        }
    }

    [Fact]
    public void AdvancedRelevance_UsesGapFirst_AndNeverScoresNegation()
    {
        const string query = "alpha ONEAR/5 beta NOT coal";
        var matches = Search(query, new()
        {
            ["ZZZ"] = Record("ZZZ", "ALPHABETA"),
            ["AAA"] = Record("AAA", "ALPHA BETA ALPHA BETA ALPHA BETA"),
            ["BBB"] = Record("BBB", "BETA ALPHA"),
            ["CCC"] = Record("CCC", "ALPHABETA COAL"),
        }, out AdvancedSearchIssue issue);
        Assert.Equal(AdvancedSearchIssue.None, issue);
        Assert.Collection(matches,
            first =>
            {
                Assert.Equal("ZZZ", first.Symbol);
                Assert.Equal(1, first.MatchTier);
                Assert.Equal(0, first.MeasuredProximityGap);
                Assert.Equal(2, first.MatchCount);
            },
            second =>
            {
                Assert.Equal("AAA", second.Symbol);
                Assert.Equal(1, second.MatchTier);
                Assert.Equal(1, second.MeasuredProximityGap);
                Assert.Equal(6, second.MatchCount);
            });

        var termOnly = Search("alpha NOT coal", new() { ["ZZZ"] = Record("ZZZ", "ALPHA") }, out issue);
        Assert.Equal(AdvancedSearchIssue.None, issue);
        Assert.Null(Assert.Single(termOnly).MeasuredProximityGap);
        Assert.True(TickerSearchEngine.CompareByRelevance(matches[0], termOnly[0]) < 0);
    }

    [Fact]
    public void AdvancedProximity_WhenCapped_RequiresOnlyEvidenceThatCanChangeTheResult()
    {
        var records = new Dictionary<string, TickerSearchRecord>
        {
            ["ZX"] = Record("ZX", new string('a', AstQueryEvaluator.MaxOccurrencesPerToken) + "b"),
        };
        Assert.Equal(0, Assert.Single(Search("a ONEAR/0 b", records, out AdvancedSearchIssue issue)).MeasuredProximityGap);
        Assert.Equal(AdvancedSearchIssue.None, issue);

        records["ZX"] = Record("ZX", new string('a', AstQueryEvaluator.MaxOccurrencesPerToken + 1) + "b");
        Assert.Empty(Search("a ONEAR/0 b", records, out issue));
        Assert.Equal(AdvancedSearchIssue.LimitExceeded, issue);
        Assert.Empty(Search("symbol:zx NOT a ONEAR/0 b", records, out issue));
        Assert.Equal(AdvancedSearchIssue.LimitExceeded, issue);
        var provedFalse = Search("a ONEAR/0 b symbol:ZZ", records, out issue);
        Assert.Empty(provedFalse);
        Assert.Equal(AdvancedSearchIssue.None, issue);

        records["ZX"] = Record("ZX", "a b" + new string('a', AstQueryEvaluator.MaxOccurrencesPerToken + 1) + "b");
        Assert.Empty(Search("a ONEAR/1 b", records, out issue));
        Assert.Equal(AdvancedSearchIssue.LimitExceeded, issue);
        Assert.Empty(Search("symbol:zx NOT a ONEAR/1 b", records, out issue));
        Assert.Equal(AdvancedSearchIssue.None, issue); // a known positive witness proves NOT false

        records["ZX"] = Record("ZX", "ab" + new string('a', AstQueryEvaluator.MaxOccurrencesPerToken + 1));
        Assert.Equal(0, Assert.Single(Search("a ONEAR/0 b", records, out issue)).MeasuredProximityGap);
        Assert.Equal(AdvancedSearchIssue.None, issue); // zero is the provable minimum despite the cap

        records["ZX"] = Record("ZX", new string('a', AstQueryEvaluator.MaxOccurrencesPerToken + 1));
        Assert.Single(Search("symbol:zx NOT a ONEAR/0 b", records, out issue));
        Assert.Equal(AdvancedSearchIssue.None, issue); // operand b exhaustively absent from every value
    }

    [Fact]
    public void AdvancedSearch_DistinguishesUnknownFromHealthyEmpty_AndNeverMixesNotes()
    {
        var records = new Dictionary<string, TickerSearchRecord>
        {
            ["AX"] = Record("AX", "ＡＬＰＨＡ power"),
        };
        var notes = new[]
        {
            new Note(Guid.NewGuid(), "alpha supply", DateTime.UtcNow, DateTime.UtcNow) { RelatedTicker = "AX" },
            new Note(Guid.NewGuid(), "power", DateTime.UtcNow, DateTime.UtcNow) { RelatedTicker = "AX" },
        };
        Assert.Empty(Search("notes:alpha NEAR/50 notes:power", records, out AdvancedSearchIssue issue, notes));
        Assert.Equal(AdvancedSearchIssue.None, issue);
        Assert.Empty(Search("""notes:"alpha power" """, records, out issue, notes));
        Assert.Equal(AdvancedSearchIssue.None, issue);
        Assert.Single(Search("""longBusinessSummary:"alpha power" NOT notes:coal""", records, out issue, notes));
        Assert.Equal(AdvancedSearchIssue.None, issue);
        Assert.Empty(Search("""longBusinessSummary:"alpha power" NOT notes:coal""", records, out issue, notes, notesAvailable: false));
        Assert.Equal(AdvancedSearchIssue.DataUnavailable, issue);
        Assert.Single(Search("symbol:ax NOT notes:coal", records, out issue, Array.Empty<Note>()));
        Assert.Equal(AdvancedSearchIssue.None, issue);
        Assert.Empty(Search("alpha", records, out issue, notesAvailable: false));
        Assert.Equal(AdvancedSearchIssue.DataUnavailable, issue); // true membership would still have an unknown positive score
        Assert.Empty(Search("symbol:bad NOT notes:coal", records, out issue, notesAvailable: false));
        Assert.Equal(AdvancedSearchIssue.None, issue); // F AND U = F
    }

    private static ImmutableArray<TickerSearchMatch> Search(
        string query,
        Dictionary<string, TickerSearchRecord> records,
        out AdvancedSearchIssue issue,
        IReadOnlyList<Note>? notes = null,
        bool notesAvailable = true)
    {
        var fields = ImmutableArray.Create(TickerSearchField.Symbol, TickerSearchField.LongBusinessSummary, TickerSearchField.Notes);
        AstQueryParseResult ast = AstQueryParser.Parse(query, fields);
        Assert.True(ast.IsSuccess, ast.ErrorMessage);
        return new TickerSearchEngine().SearchAdvanced(
            ImmutableArray.CreateRange(records.Keys), records,
            new(ast.PositiveTerms, fields, SortBy: TickerSearchSortBy.Relevance),
            ast.Root!, notes, true, notesAvailable, ImmutableHashSet<string>.Empty, null, CancellationToken.None, out issue);
    }

    private static TickerSearchRecord Record(string symbol, string summary) =>
        new(symbol, null, null, null, null, null, null, null, null, true, summary, null, null);

    [Fact]
    public void EvaluateProximity_OverlappingPosPlus1AndSlidingWindowBoundary()
    {
        // Overlapping "aa" in "aaa" (positions 0 and 1): end of pos 0 is 2, pos 1 starts at 1 (<2), so no self-overlap match
        bool overlapSelf = AstQueryEvaluator.EvaluateProximity("aaa", "aa", "aa", ProximityDirection.Ordered, 0, out _, out _);
        Assert.False(overlapSelf);

        // Ordered vs Undirected
        bool orderedHit = AstQueryEvaluator.EvaluateProximity("power grid datacenter", "datacenter", "power", ProximityDirection.Ordered, 10, out _, out _);
        Assert.False(orderedHit);

        bool undirectedHit = AstQueryEvaluator.EvaluateProximity("power grid datacenter", "datacenter", "power", ProximityDirection.Undirected, 10, out int gap, out _);
        Assert.True(undirectedHit);
        Assert.Equal(6, gap); // " grid " = 6 chars

        // Sliding window boundary: match crossing 32,768-char chunk boundary
        string prefix = new string('x', 32760);
        string longText = prefix + "ALPHA12345BETA" + new string('y', 100);
        bool acrossChunk = AstQueryEvaluator.EvaluateProximity(longText, "ALPHA", "BETA", ProximityDirection.Ordered, 10, out int crossGap, out bool capReached);
        Assert.True(acrossChunk);
        Assert.Equal(5, crossGap);
        Assert.False(capReached);
    }
}