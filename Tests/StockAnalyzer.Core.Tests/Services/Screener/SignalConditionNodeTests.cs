using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Screener;

/// <summary>
/// The saved AND/OR structure of a signal bundle: a plain AND is written exactly as before, a nested tree comes back as it was, and a structure that does not name
/// every comparison exactly once is never read as something else.
/// </summary>
[Collection("UserStrategyMetadataRepository MarketDataProvider")]
public sealed class SignalConditionNodeTests : IDisposable
{
    private readonly string _directory = TestDataIsolationBootstrap.NewTempDirectory(TestDataIsolationBootstrap.SignalBundlesFolderName);
    private readonly string? _previous = UserStrategyMetadataRepository.SignalBundlesDirectory;

    public SignalConditionNodeTests()
    {
        Directory.CreateDirectory(_directory);
        UserStrategyMetadataRepository.SignalBundlesDirectory = _directory;
    }

    public void Dispose()
    {
        UserStrategyMetadataRepository.SignalBundlesDirectory = _previous;
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { /* best-effort cleanup */ }
    }

    private static ScreenerIndicatorEntry Entry(decimal value) => new()
    {
        LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.Price, OutputName = "Close" },
        Operator = ComparisonOperator.GreaterThan,
        TargetMode = RightHandTargetMode.NumericValue,
        RightNumericValue = value,
    };

    private static ScreenerConditionGroup Group(LogicalOperator op, string? name, params IScreenerConditionNode[] children)
        => new(op, children.ToImmutableArray(), name);

    private static ScreenerConditionLeaf Leaf(decimal value) => new(Entry(value));

    /// <summary>The tree as one line, so that operators, names and order are compared at once.</summary>
    private static string Text(IScreenerConditionNode node) => node switch
    {
        ScreenerConditionLeaf leaf => leaf.Entry.RightNumericValue.ToString()!,
        ScreenerConditionGroup group => $"{group.Operator}{(group.Name is null ? "" : ":" + group.Name)}({string.Join(",", group.Children.Select(Text))})",
        _ => throw new InvalidOperationException(),
    };

    private static ScreenerConditionGroup Nested() => Group(
        LogicalOperator.And, null,
        Group(LogicalOperator.Or, "either", Leaf(1m), Leaf(2m)),
        Leaf(3m));

    [Fact]
    public void APlainAnd_IsStoredWithoutAStructure()
    {
        var bundle = new BundledSignalCondition("b", SignalTargetType.Long);

        SignalBundleStructure.Store(bundle, Group(LogicalOperator.And, null, Leaf(1m), Leaf(2m)));

        Assert.Null(bundle.Structure);
        Assert.Equal(new decimal?[] { 1m, 2m }, bundle.Conditions.Select(entry => (decimal?)entry.RightNumericValue));
        Assert.DoesNotContain("Structure", JsonSerializer.Serialize(bundle), StringComparison.Ordinal);
        Assert.Equal("And(1,2)", Text(SignalBundleStructure.ToTree(bundle)!));
    }

    [Theory]
    [InlineData(LogicalOperator.Or)]
    [InlineData(LogicalOperator.And)]
    public void AnythingElse_ComesBackAsItWasAfterSaving(LogicalOperator rootOperator)
    {
        ScreenerConditionGroup tree = rootOperator == LogicalOperator.Or ? Group(LogicalOperator.Or, null, Leaf(1m), Leaf(2m)) : Nested();
        var bundle = new BundledSignalCondition("b", SignalTargetType.Long);

        SignalBundleStructure.Store(bundle, tree);
        var read = JsonSerializer.Deserialize<BundledSignalCondition>(JsonSerializer.Serialize(bundle))!;

        Assert.NotNull(read.Structure);
        Assert.Equal(Text(tree), Text(SignalBundleStructure.ToTree(read)!));
    }

    [Fact]
    public void TheTree_HoldsCopiesOfTheEntries()
    {
        var bundle = new BundledSignalCondition("b", SignalTargetType.Long);
        SignalBundleStructure.Store(bundle, Nested());

        ScreenerConditionGroup tree = SignalBundleStructure.ToTree(bundle)!;
        bundle.Conditions[2].RightNumericValue = 99m;

        Assert.Equal("And(Or:either(1,2),3)", Text(tree));
    }

    private const string Leaf0 = """{ "Operator": 0, "Entry": 0 }""";
    private const string Leaf1 = """{ "Operator": 0, "Entry": 1 }""";

    public static TheoryData<string> InvalidStructures() => new()
    {
        $$"""{ "Operator": 1, "Children": [ {{Leaf0}} ] }""",                                   // entry 1 is not named
        $$"""{ "Operator": 1, "Children": [ {{Leaf0}}, {{Leaf0}}, {{Leaf1}} ] }""",             // entry 0 twice
        $$"""{ "Operator": 1, "Children": [ {{Leaf0}}, {{Leaf1}}, { "Operator": 0, "Entry": 2 } ] }""", // out of range
        $$"""{ "Operator": 1, "Children": [ {{Leaf0}}, { "Operator": 0, "Entry": 1, "Children": [] } ] }""", // leaf and group at once
        $$"""{ "Operator": 1, "Children": [ {{Leaf0}}, {{Leaf1}}, { "Operator": 0 } ] }""",     // neither leaf nor group
        $$"""{ "Operator": 1, "Children": [ {{Leaf0}}, {{Leaf1}}, null ] }""",
        $$"""{ "Operator": 7, "Children": [ {{Leaf0}}, {{Leaf1}} ] }""",                         // undefined operator
        Leaf0,                                                                                    // the root is a leaf
    };

    [Theory]
    [MemberData(nameof(InvalidStructures))]
    public void AnInvalidStructure_HasNoTree_AndReadingItDoesNotTouchTheFile(string structure)
    {
        string ticker = $"SIGNODE_{Guid.NewGuid():N}";
        string entries = JsonSerializer.Serialize(new[] { Entry(1m), Entry(2m) });
        string path = Path.Combine(_directory, $"{ticker}.signals.json");
        string json = $$"""[ { "Name": "b", "TargetType": 1, "Conditions": {{entries}}, "Structure": {{structure}} } ]""";
        File.WriteAllText(path, json);

        BundledSignalCondition bundle = Assert.Single(UserStrategyMetadataRepository.Instance.GetSignalBundles(ticker));

        Assert.Equal(2, bundle.Conditions.Count);
        Assert.Null(SignalBundleStructure.ToTree(bundle));
        Assert.IsNotType<ScreenerConditionTreeCondition>(SignalBundleConditions.From(bundle));
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public void AFileWrittenBeforeTheStructureExisted_IsTheAndOfItsEntries()
    {
        string ticker = $"SIGNODE_{Guid.NewGuid():N}";
        string entries = JsonSerializer.Serialize(new[] { Entry(1m), Entry(2m) });
        File.WriteAllText(Path.Combine(_directory, $"{ticker}.signals.json"), $$"""[ { "Name": "b", "TargetType": 1, "Conditions": {{entries}} } ]""");

        BundledSignalCondition bundle = Assert.Single(UserStrategyMetadataRepository.Instance.GetSignalBundles(ticker));

        Assert.Null(bundle.Structure);
        Assert.Equal("And(1,2)", Text(SignalBundleStructure.ToTree(bundle)!));
    }
}
