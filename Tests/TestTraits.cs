namespace StockAnalyzer.TestSupport;

/// <summary>
/// Single source of truth for xUnit [Trait] category constants introduced for slow-test filtering.
/// </summary>
internal static class TestTraits
{
    internal const string CategoryKey = "Category";
    internal const string Slow = "Slow";
}
