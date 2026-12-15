using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models.Portfolio;
using Xunit;

namespace StockAnalyzer.Core.Tests.Models.Portfolio;

public sealed class TagTokenEnumeratorTests
{
    private static List<string> Collect(string? tags)
    {
        var result = new List<string>();
        foreach (ReadOnlySpan<char> token in new TagTokenEnumerator(tags.AsSpan()))
        {
            result.Add(token.ToString());
        }
        return result;
    }

    [Fact]
    public void Enumerator_SplitsMixedCommaAndSemicolonAndTrimsTokens()
    {
        var tokens = Collect("  AI , Semiconductor ; Cloud,  Growth ; ");
        Assert.Equal(new[] { "AI", "Semiconductor", "Cloud", "Growth" }, tokens);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(",,,;; ; , ")]
    public void Enumerator_EmptyOrDelimiterOnly_YieldsNoTokens(string? input)
    {
        Assert.Empty(Collect(input));
    }

    [Fact]
    public void Enumerator_ConsecutiveDelimitersAndDuplicates_YieldsEachNonEmptyTokenInOrder()
    {
        var tokens = Collect("Core,,Tech;;Core,;Value");
        Assert.Equal(new[] { "Core", "Tech", "Core", "Value" }, tokens);
    }

    [Fact]
    public void Enumerator_PreservesInternalSpacesAndCase()
    {
        var tokens = Collect(" Mega Cap , High Growth ; AI Infrastructure ");
        Assert.Equal(new[] { "Mega Cap", "High Growth", "AI Infrastructure" }, tokens);
    }

    [Theory]
    [InlineData("AI, Semiconductor; Cloud", "ai", true)]
    [InlineData("AI, Semiconductor; Cloud", "  SEMICONDUCTOR  ", true)]
    [InlineData("AI, Semiconductor; Cloud", "Cloud", true)]
    [InlineData("AI, Semiconductor; Cloud", "Semi", false)]
    [InlineData("AI, Semiconductor; Cloud", "", false)]
    [InlineData("AI, Semiconductor; Cloud", "   ", false)]
    [InlineData(null, "AI", false)]
    [InlineData("", "AI", false)]
    public void TagMatcher_Contains_MatchesTokenExactCaseInsensitive(string? tags, string? target, bool expected)
    {
        Assert.Equal(expected, TagMatcher.Contains(tags, target));
    }
}
