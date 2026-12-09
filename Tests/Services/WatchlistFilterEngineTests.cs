using System.Reflection;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Tests.Services
{
    public class WatchlistFilterEngineTests
    {
        [Fact]
        public void ContainsTag_ZeroAllocationHelper_EvaluatesCommaSeparatedTagsCorrectly()
        {
            var containsTagMethod = typeof(WatchlistFilterEngine).GetMethod("ContainsTag", BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(containsTagMethod);

            bool Evaluate(string tags, string target) => (bool)containsTagMethod.Invoke(null, new object[] { tags, target })!;

            Assert.True(Evaluate("Tech, Semiconductor, Core", "Semiconductor"));
            Assert.True(Evaluate("Tech, Semiconductor, Core", "tech"));
            Assert.True(Evaluate("  Tech ,  Semiconductor ", "Semiconductor"));
            Assert.False(Evaluate("Tech, Semiconductor", "Hardware"));
            Assert.False(Evaluate("", "Semiconductor"));
        }

        // One tag-match algorithm (TagMatcher in Core) serves the Watchlist filter and the Screener text conditions; these vectors pin it from both entry points.
        [Theory]
        [InlineData("Growth, Tech;Value", "tech", true)]
        [InlineData("Growth, Tech;Value", "Value", true)]
        [InlineData("Growth, Tech;Value", "  growth ", true)]
        [InlineData("Growth, Tech;Value", "ech", false)]
        [InlineData("Growth, Tech;Value", "Growth, Tech", false)]
        [InlineData("Tech", "Tech", true)]
        [InlineData("a,b;c,d", "d", true)]
        [InlineData(";,Tech,;", "Tech", true)]
        [InlineData("", "Tech", false)]
        [InlineData("Tech", "", false)]
        [InlineData("Tech", "   ", false)]
        [InlineData("   ", "Tech", false)]
        public void ContainsTag_WatchlistAndCoreEntryPoints_AgreeOnEveryVector(string tags, string target, bool expected)
        {
            Assert.Equal(expected, WatchlistFilterEngine.ContainsTag(tags, target));
            Assert.Equal(expected, StockAnalyzer.Core.Models.Portfolio.TagMatcher.Contains(tags, target));
        }

        [Fact]
        public void EvaluateRule_ROA_AliasAndNumericFiltering_WorksCorrectly()
        {
            var item = new WatchlistItemViewModel("AAPL", "Apple", "Tech", "Hardware", 150m, 158m, 149m, 155m, 1000, 0)
            {
                ReturnOnAssets = 12.5m // 12.5% ROA
            };

            var filterEngine = new WatchlistFilterEngine();

            // Test using MemberName "ReturnOnAssets"
            var rule1 = new FilterRule { Field = "ReturnOnAssets", Operator = ">", Value = "8" };
            Assert.True(filterEngine.EvaluateRule(item, rule1));

            // Test using Alias "ROA"
            var rule2 = new FilterRule { Field = "ROA", Operator = ">", Value = "8" };
            Assert.True(filterEngine.EvaluateRule(item, rule2));

            // Test > 0 condition
            var rule3 = new FilterRule { Field = "ROA", Operator = ">", Value = "0" };
            Assert.True(filterEngine.EvaluateRule(item, rule3));

            // Test condition higher than actual ROA (12.5 > 15 -> False)
            var rule4 = new FilterRule { Field = "ROA", Operator = ">", Value = "15" };
            Assert.False(filterEngine.EvaluateRule(item, rule4));
        }

        [Fact]
        public void ARowWithoutPriceData_MatchesNoPriceRule_AndStillShowsADash()
        {
            var item = new WatchlistItemViewModel("NOBARS", "No Bars", "Tech", "Hardware", 0m, 0m, 0m, 0m, 0, 0)
            {
                StopLossLong = 90m
            };
            var filterEngine = new WatchlistFilterEngine();

            Assert.False(filterEngine.EvaluateRule(item, new FilterRule { Field = "StopLossLong", Operator = ">", Value = "Close", IsCompareToField = true }));
            Assert.False(filterEngine.EvaluateRule(item, new FilterRule { Field = "Change %", Operator = "<=", Value = "0" }));
            Assert.True(filterEngine.EvaluateRule(item, new FilterRule { Field = "Close", Operator = "IsEmpty" }));
            Assert.Equal("-", item.DisplayClose);
            Assert.Equal(0m, item.GetRawValue("Close"));
        }
    }
}
