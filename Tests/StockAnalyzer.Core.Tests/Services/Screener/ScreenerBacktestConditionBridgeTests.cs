using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Utilities;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Screener;

public sealed class ScreenerBacktestConditionBridgeTests
{
    private static BacktestSettings SmallLimits(
        int maxOffset = 5,
        int maxDepth = 3,
        int maxNodes = 8,
        int maxNameLength = 10) => new()
        {
            MaxConditionOffset = maxOffset,
            MaxConditionTreeDepth = maxDepth,
            MaxConditionTreeNodes = maxNodes,
            MaxConditionGroupNameLength = maxNameLength,
        };

    private static ScreenerIndicatorSideConfig IndicatorSide(
        IndicatorType type = IndicatorType.SMA,
        TimeFrame frame = TimeFrame.D1,
        int offset = 0,
        string outputName = IndicatorResult.MainSeriesName,
        Dictionary<string, object>? parameters = null) => new()
        {
            CategoryType = ScreenerItemCategoryType.Indicator,
            IndicatorType = type,
            TimeFrame = frame,
            Offset = offset,
            OutputName = outputName,
            Parameters = parameters ?? new Dictionary<string, object>(),
        };

    private static ScreenerConditionLeaf Leaf(
        ScreenerIndicatorSideConfig? left = null,
        ComparisonOperator op = ComparisonOperator.GreaterThan,
        RightHandTargetMode targetMode = RightHandTargetMode.NumericValue,
        decimal rightNumeric = 100m,
        ScreenerIndicatorSideConfig? right = null,
        bool isEnabled = true) => new(new ScreenerIndicatorEntry
        {
            IsEnabled = isEnabled,
            LeftHand = left ?? IndicatorSide(),
            Operator = op,
            TargetMode = targetMode,
            RightNumericValue = rightNumeric,
            RightHand = right ?? IndicatorSide(),
        });

    private static ScreenerConditionGroup Group(LogicalOperator op, string? name, params IScreenerConditionNode[] children)
        => new(op, children.ToImmutableArray(), name);

    [Fact]
    public void ArgumentPreconditions_NullOrInvalidLimits_AndUndefinedEnums_Throw()
    {
        ScreenerConditionLeaf validLeaf = Leaf();

        Assert.Throws<ArgumentNullException>(() =>
            ScreenerBacktestConditionBridge.Convert(validLeaf, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, null!));

        // D-10 / S-5: invalid BacktestSettings throw InvalidOperationException (never converted to issues), even when root is null.
        foreach (BacktestSettings invalid in new[]
        {
            new BacktestSettings { MaxConditionOffset = -1 },
            new BacktestSettings { MaxConditionTreeDepth = 0 },
            new BacktestSettings { MaxConditionTreeDepth = 4, MaxConditionTreeNodes = 3 },
            new BacktestSettings { MaxConditionGroupNameLength = 0 },
        })
        {
            Assert.Throws<InvalidOperationException>(() =>
                ScreenerBacktestConditionBridge.Convert(null, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, invalid));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ScreenerBacktestConditionBridge.Convert(validLeaf, TimeFrame.D1, (BacktestConditionSection)99, TradeSide.Long, SmallLimits()));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ScreenerBacktestConditionBridge.Convert(validLeaf, TimeFrame.D1, BacktestConditionSection.Entry, (TradeSide)99, SmallLimits()));
    }

    [Fact]
    public void IssueCodes_AllFourteenCodes_AreIndividuallyProducedWithExactPaths()
    {
        BacktestSettings limits = SmallLimits();

        // 1. NullInput
        var rNull = ScreenerBacktestConditionBridge.Convert(null, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits);
        AssertSingleIssue(rNull, "EntryLong", ConditionConversionIssueCode.NullInput);

        // 2. UnsupportedPrimaryFrame
        var rPrimary = ScreenerBacktestConditionBridge.Convert(Leaf(), TimeFrame.H4, BacktestConditionSection.Exit, TradeSide.Short, limits);
        AssertSingleIssue(rPrimary, "ExitShort", ConditionConversionIssueCode.UnsupportedPrimaryFrame);

        // 3. UnsupportedCategory (Column & Criteria)
        var colLeft = Leaf(left: new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Column, CustomDisplayName = "Close" });
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(colLeft, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.UnsupportedCategory);

        var criteriaRight = Leaf(
            targetMode: RightHandTargetMode.Indicator,
            right: new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Criteria, OutputName = "HeadAndShoulders" });
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(criteriaRight, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].right",
            ConditionConversionIssueCode.UnsupportedCategory);

        // 4. UnsupportedTargetMode
        var rTargetMode = ScreenerBacktestConditionBridge.Convert(
            Leaf(targetMode: RightHandTargetMode.StringValue, op: ComparisonOperator.Equal),
            TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits);
        AssertSingleIssue(rTargetMode, "EntryLong.children[0]", ConditionConversionIssueCode.UnsupportedTargetMode);

        // 5. UnsupportedOperator
        var rOp = ScreenerBacktestConditionBridge.Convert(
            Leaf(op: ComparisonOperator.Contains),
            TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits);
        AssertSingleIssue(rOp, "EntryLong.children[0]", ConditionConversionIssueCode.UnsupportedOperator);

        // 6. IneligibleIndicatorNonCausal (whole indicator and series-level ChikouSpan)
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(Leaf(IndicatorSide(IndicatorType.ZigZag)), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.IneligibleIndicatorNonCausal);
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(Leaf(IndicatorSide(IndicatorType.Ichimoku, outputName: "ChikouSpan")), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.IneligibleIndicatorNonCausal);

        // 7. IneligibleIndicatorSynchronousUnsupported (a market-wide indicator has no value for one symbol)
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(Leaf(IndicatorSide(IndicatorType.MarketBreadth)), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.IneligibleIndicatorSynchronousUnsupported);

        // 8. FinerTimeframeThanPrimary
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(Leaf(IndicatorSide(frame: TimeFrame.D1)), TimeFrame.W1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.FinerTimeframeThanPrimary);

        // 9. UnsupportedTimeframe
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(Leaf(IndicatorSide(frame: TimeFrame.H1)), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.UnsupportedTimeframe);

        // 10. InvalidOffsetNegative
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(Leaf(IndicatorSide(offset: -1)), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.InvalidOffsetNegative);

        // 11. OffsetExceedsLimit
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(Leaf(IndicatorSide(offset: limits.MaxConditionOffset + 1)), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.OffsetExceedsLimit);

        // 12. ParameterBindingFailed (bad conversion + Validate() failure)
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(
                Leaf(IndicatorSide(IndicatorType.SMA, parameters: new Dictionary<string, object> { ["Period"] = "not-an-int" })),
                TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.ParameterBindingFailed);
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(
                Leaf(IndicatorSide(IndicatorType.SMA, parameters: new Dictionary<string, object> { ["Period"] = 0 })),
                TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.ParameterBindingFailed);

        // 13. TreeLimitExceeded
        var tooLongNameGroup = Group(LogicalOperator.And, null, Group(LogicalOperator.Or, "12345678901", Leaf()));
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(tooLongNameGroup, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong",
            ConditionConversionIssueCode.TreeLimitExceeded);

        // 14. EmptyResultingTree
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(Group(LogicalOperator.And, null), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits),
            "EntryLong",
            ConditionConversionIssueCode.EmptyResultingTree);
    }

    [Fact]
    public void BareLeaf_And_NestedGroupCollapse_And_DisabledLeafAbsent()
    {
        BacktestSettings limits = SmallLimits();

        // Bare enabled leaf wraps in root And group on target section/side.
        ScreenerToBacktestConversionResult bareOk = ScreenerBacktestConditionBridge.Convert(
            Leaf(), TimeFrame.D1, BacktestConditionSection.Reverse, TradeSide.Short, limits);
        Assert.True(bareOk.Success);
        Assert.Empty(bareOk.Issues);
        Assert.Single(bareOk.Tree!.ReverseShort.Children);
        Assert.Empty(bareOk.Tree.EntryLong.Children);

        // Bare disabled leaf -> EmptyResultingTree.
        ScreenerToBacktestConversionResult bareDisabled = ScreenerBacktestConditionBridge.Convert(
            Leaf(isEnabled: false), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits);
        AssertSingleIssue(bareDisabled, "EntryLong", ConditionConversionIssueCode.EmptyResultingTree);

        // D-5: disabled leaf with every unsupported kind produces NO issue and drops cleanly;
        // nested all-disabled group collapses; remaining active leaf succeeds.
        ScreenerConditionGroup treeWithDisabled = Group(
            LogicalOperator.And,
            "ignored-root-name",
            Leaf(left: new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Column }, op: ComparisonOperator.Contains, targetMode: RightHandTargetMode.StringValue, isEnabled: false),
            Group(
                LogicalOperator.Or,
                "Collapses",
                Leaf(IndicatorSide(IndicatorType.ZigZag, frame: TimeFrame.H1, offset: -5, parameters: new Dictionary<string, object> { ["Period"] = "bad" }), isEnabled: false),
                Leaf(IndicatorSide(IndicatorType.PairRatio, offset: 9999), isEnabled: false)),
            Leaf(IndicatorSide(IndicatorType.EMA, frame: TimeFrame.W1, offset: 2)));

        ScreenerToBacktestConversionResult collapsed = ScreenerBacktestConditionBridge.Convert(
            treeWithDisabled, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits);
        Assert.True(collapsed.Success);
        Assert.Null(collapsed.Tree!.EntryLong.Name); // root has no name
        var onlyChild = Assert.IsType<BacktestConditionLeaf>(Assert.Single(collapsed.Tree.EntryLong.Children));
        Assert.Equal(IndicatorType.EMA, onlyChild.Comparison.Left.IndicatorType);
        Assert.Equal(TimeFrame.W1, onlyChild.Comparison.Left.Frame);
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, onlyChild.Comparison.Left.OffsetUnit);
        Assert.Equal(2, onlyChild.Comparison.Left.Offset);

        // Disabled leaf at index 0 preserves source index [1] for following invalid sibling's issue Path.
        ScreenerConditionGroup indexed = Group(
            LogicalOperator.And,
            null,
            Leaf(isEnabled: false),
            Leaf(IndicatorSide(offset: -1)));
        ScreenerToBacktestConversionResult indexPreserved = ScreenerBacktestConditionBridge.Convert(
            indexed, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits);
        AssertSingleIssue(indexPreserved, "EntryLong.children[1].left", ConditionConversionIssueCode.InvalidOffsetNegative);
    }

    [Theory]
    [InlineData(TimeFrame.D1, TimeFrame.D1, true, null, BacktestOffsetUnit.BaseBar)]
    [InlineData(TimeFrame.D1, TimeFrame.W1, true, TimeFrame.W1, BacktestOffsetUnit.SideFrameBar)]
    [InlineData(TimeFrame.D1, TimeFrame.MN1, true, TimeFrame.MN1, BacktestOffsetUnit.SideFrameBar)]
    [InlineData(TimeFrame.W1, TimeFrame.D1, false, null, BacktestOffsetUnit.BaseBar)]
    [InlineData(TimeFrame.W1, TimeFrame.W1, true, null, BacktestOffsetUnit.BaseBar)]
    [InlineData(TimeFrame.W1, TimeFrame.MN1, true, TimeFrame.MN1, BacktestOffsetUnit.SideFrameBar)]
    [InlineData(TimeFrame.MN1, TimeFrame.D1, false, null, BacktestOffsetUnit.BaseBar)]
    [InlineData(TimeFrame.MN1, TimeFrame.W1, false, null, BacktestOffsetUnit.BaseBar)]
    [InlineData(TimeFrame.MN1, TimeFrame.MN1, true, null, BacktestOffsetUnit.BaseBar)]
    public void FrameMappingMatrix_D1_W1_MN1_MatchesContract(
        TimeFrame primaryFrame,
        TimeFrame sideFrame,
        bool expectedSuccess,
        TimeFrame? expectedMappedFrame,
        BacktestOffsetUnit expectedUnit)
    {
        ScreenerToBacktestConversionResult result = ScreenerBacktestConditionBridge.Convert(
            Leaf(IndicatorSide(frame: sideFrame, offset: 1)),
            primaryFrame,
            BacktestConditionSection.Entry,
            TradeSide.Long,
            SmallLimits());

        Assert.Equal(expectedSuccess, result.Success);
        if (expectedSuccess)
        {
            var leaf = Assert.IsType<BacktestConditionLeaf>(Assert.Single(result.Tree!.EntryLong.Children));
            Assert.Equal(expectedMappedFrame, leaf.Comparison.Left.Frame);
            Assert.Equal(expectedUnit, leaf.Comparison.Left.OffsetUnit);
            Assert.Equal(1, leaf.Comparison.Left.Offset);
        }
        else
        {
            AssertSingleIssue(result, "EntryLong.children[0].left", ConditionConversionIssueCode.FinerTimeframeThanPrimary);
        }
    }

    [Fact]
    public void SmallCustomLimits_EnforceExactMaxAndMaxPlusOneBoundaries()
    {
        // Offset boundary
        BacktestSettings offsetLimits = SmallLimits(maxOffset: 3, maxDepth: 4, maxNodes: 16, maxNameLength: 10);
        Assert.True(ScreenerBacktestConditionBridge.Convert(Leaf(IndicatorSide(offset: 3)), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, offsetLimits).Success);
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(Leaf(IndicatorSide(offset: 4)), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, offsetLimits),
            "EntryLong.children[0].left",
            ConditionConversionIssueCode.OffsetExceedsLimit);

        // Depth boundary (root = 1, child group = 2)
        BacktestSettings depthLimits = SmallLimits(maxOffset: 5, maxDepth: 2, maxNodes: 16, maxNameLength: 10);
        var depth2 = Group(LogicalOperator.And, null, Group(LogicalOperator.Or, "g1", Leaf()));
        var depth3 = Group(LogicalOperator.And, null, Group(LogicalOperator.Or, "g1", Group(LogicalOperator.And, "g2", Leaf())));
        Assert.True(ScreenerBacktestConditionBridge.Convert(depth2, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, depthLimits).Success);
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(depth3, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, depthLimits),
            "EntryLong",
            ConditionConversionIssueCode.TreeLimitExceeded);

        // Node count boundary (root + 3 leaves = 4 nodes)
        BacktestSettings nodeLimits = SmallLimits(maxOffset: 5, maxDepth: 3, maxNodes: 4, maxNameLength: 10);
        var nodes4 = Group(LogicalOperator.And, null, Leaf(), Leaf(), Leaf());
        var nodes5 = Group(LogicalOperator.And, null, Leaf(), Leaf(), Leaf(), Leaf());
        Assert.True(ScreenerBacktestConditionBridge.Convert(nodes4, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, nodeLimits).Success);
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(nodes5, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, nodeLimits),
            "EntryLong",
            ConditionConversionIssueCode.TreeLimitExceeded);

        // Group name length boundary
        BacktestSettings nameLimits = SmallLimits(maxOffset: 5, maxDepth: 3, maxNodes: 8, maxNameLength: 5);
        Assert.True(ScreenerBacktestConditionBridge.Convert(Group(LogicalOperator.And, null, Group(LogicalOperator.Or, "12345", Leaf())), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, nameLimits).Success);
        AssertSingleIssue(
            ScreenerBacktestConditionBridge.Convert(Group(LogicalOperator.And, null, Group(LogicalOperator.Or, "123456", Leaf())), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, nameLimits),
            "EntryLong",
            ConditionConversionIssueCode.TreeLimitExceeded);
    }

    [Fact]
    public void PriceTypeResolution_AllPriceTypesResolve_AndOutputNameIsMain()
    {
        foreach (PriceType priceType in Enum.GetValues<PriceType>())
        {
            var sideByName = new ScreenerIndicatorSideConfig
            {
                CategoryType = ScreenerItemCategoryType.Indicator,
                IndicatorType = IndicatorType.Price,
                OutputName = priceType.ToString(),
            };
            ScreenerToBacktestConversionResult resByName = ScreenerBacktestConditionBridge.Convert(
                Leaf(sideByName), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, SmallLimits());
            Assert.True(resByName.Success, $"Failed for {priceType}");
            var leafByName = (BacktestConditionLeaf)resByName.Tree!.EntryLong.Children[0];
            Assert.Equal(priceType, leafByName.Comparison.Left.PriceSource);
            Assert.Equal(IndicatorResult.MainSeriesName, leafByName.Comparison.Left.OutputName);

            var sideByLabel = new ScreenerIndicatorSideConfig
            {
                CategoryType = ScreenerItemCategoryType.Indicator,
                IndicatorType = IndicatorType.Price,
                OutputName = string.Empty,
                CustomDisplayName = PriceDataHelper.FormatPriceTypeLabel(priceType),
            };
            ScreenerToBacktestConversionResult resByLabel = ScreenerBacktestConditionBridge.Convert(
                Leaf(sideByLabel), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, SmallLimits());
            Assert.True(resByLabel.Success, $"Failed by label for {priceType}");
            var leafByLabel = (BacktestConditionLeaf)resByLabel.Tree!.EntryLong.Children[0];
            Assert.Equal(priceType, leafByLabel.Comparison.Left.PriceSource);
            Assert.Equal(IndicatorResult.MainSeriesName, leafByLabel.Comparison.Left.OutputName);
        }
    }

    [Fact]
    public void Parameters_AreIndependentCopies_UnknownKeysIgnored_AndPreOrderIssuesDeterministic()
    {
        var dict = new Dictionary<string, object>
        {
            ["Period"] = 7,
            ["UnknownKey"] = 999,
            ["NullableIgnored"] = null!,
        };
        ScreenerIndicatorSideConfig side = IndicatorSide(IndicatorType.SMA, parameters: dict);
        ScreenerToBacktestConversionResult ok = ScreenerBacktestConditionBridge.Convert(
            Leaf(side), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, SmallLimits());

        Assert.True(ok.Success);
        dict["Period"] = 25; // Mutating original Screener dictionary after conversion
        var leaf = (BacktestConditionLeaf)ok.Tree!.EntryLong.Children[0];
        Assert.Equal(7, ((CoreSmaParameter)leaf.Comparison.Left.Parameters!).Period);

        // Pre-order multi-issue determinism: collects all issues left-to-right, skips parameter check when a-d fails.
        ScreenerConditionGroup badTree = Group(
            LogicalOperator.And,
            null,
            Leaf(
                left: IndicatorSide(IndicatorType.ZigZag, offset: -1),
                targetMode: RightHandTargetMode.Indicator,
                right: IndicatorSide(IndicatorType.SMA, frame: TimeFrame.H1, parameters: new Dictionary<string, object> { ["Period"] = "bad" })),
            Leaf(op: ComparisonOperator.Contains));

        ScreenerToBacktestConversionResult first = ScreenerBacktestConditionBridge.Convert(badTree, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, SmallLimits());
        ScreenerToBacktestConversionResult second = ScreenerBacktestConditionBridge.Convert(badTree, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, SmallLimits());

        Assert.False(first.Success);
        Assert.Equal(first.Issues, second.Issues);
        Assert.Collection(
            first.Issues,
            i => { Assert.Equal("EntryLong.children[0].left", i.Path); Assert.Equal(ConditionConversionIssueCode.IneligibleIndicatorNonCausal, i.Code); },
            i => { Assert.Equal("EntryLong.children[0].left", i.Path); Assert.Equal(ConditionConversionIssueCode.InvalidOffsetNegative, i.Code); },
            i => { Assert.Equal("EntryLong.children[0].right", i.Path); Assert.Equal(ConditionConversionIssueCode.UnsupportedTimeframe, i.Code); },
            i => { Assert.Equal("EntryLong.children[1]", i.Path); Assert.Equal(ConditionConversionIssueCode.UnsupportedOperator, i.Code); });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Main")]
    public void BlankOrMainOutputName_NormalizesToMainSeriesName_AndMatchesScreenerAndBacktestValues(string? rawOutputName)
    {
        var side = new ScreenerIndicatorSideConfig
        {
            CategoryType = ScreenerItemCategoryType.Indicator,
            IndicatorType = IndicatorType.SMA,
            Parameters = new Dictionary<string, object> { ["Period"] = 5 },
            TimeFrame = TimeFrame.D1,
            Offset = 0,
            OutputName = rawOutputName!,
        };

        ScreenerToBacktestConversionResult converted = ScreenerBacktestConditionBridge.Convert(
            Leaf(side), TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, SmallLimits());
        Assert.True(converted.Success);
        var leaf = (BacktestConditionLeaf)converted.Tree!.EntryLong.Children[0];
        Assert.Equal(IndicatorResult.MainSeriesName, leaf.Comparison.Left.OutputName);

        // Verify Screener ExtractValueNullable and Backtest ConditionSeriesEvaluator produce the identical decimal value.
        var candles = Enumerable.Range(0, 20)
            .Select(i => new CandleData(new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc).AddDays(i), 100m + i, 102m + i, 99m + i, 101m + i, 1000))
            .ToImmutableArray();

        decimal? screenerVal = ScreenerValueExtractor.Default.ExtractValueNullable(side, candles);
        (IReadOnlyList<StrategyIndicatorRequest> reqs, IReadOnlyDictionary<BacktestConditionSide, string> map) =
            ConditionSeriesEvaluator.BuildIndicatorRequests(converted.Tree.EntryLong);
        IndicatorSeriesSet backtestSeries = ConditionSeriesEvaluator.PrepareIndicators(
            IndicatorFactory.Default, candles, TimeFrame.D1, reqs);
        decimal? backtestVal = ConditionSeriesEvaluator.EvaluateLeaves(converted.Tree.EntryLong, map, backtestSeries, candles.Length - 1)[0].Left;

        Assert.NotNull(screenerVal);
        Assert.Equal(screenerVal, backtestVal);
    }

    [Fact]
    public void CorruptInputs_NullHandsAndUndefinedIndicatorType_FailExplicitlyWhenEnabled_AndDropWhenDisabled()
    {
        BacktestSettings limits = SmallLimits();

        var nullLeftEnabled = new ScreenerConditionLeaf(new ScreenerIndicatorEntry
        {
            IsEnabled = true,
            LeftHand = null!,
        });
        var exLeft = Assert.Throws<ArgumentException>(() =>
            ScreenerBacktestConditionBridge.Convert(nullLeftEnabled, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits));
        Assert.Contains(".left", exLeft.Message);

        var nullRightEnabled = new ScreenerConditionLeaf(new ScreenerIndicatorEntry
        {
            IsEnabled = true,
            LeftHand = IndicatorSide(),
            TargetMode = RightHandTargetMode.Indicator,
            RightHand = null!,
        });
        var exRight = Assert.Throws<ArgumentException>(() =>
            ScreenerBacktestConditionBridge.Convert(nullRightEnabled, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits));
        Assert.Contains(".right", exRight.Message);

        var undefinedIndicatorEnabled = Leaf(IndicatorSide((IndicatorType)99999));
        var exUndefined = Assert.Throws<ArgumentOutOfRangeException>(() =>
            ScreenerBacktestConditionBridge.Convert(undefinedIndicatorEnabled, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits));
        Assert.Contains("IndicatorType", exUndefined.Message);

        // D-5 preservation: disabled corrupt leaves drop cleanly as ABSENT while enabled sibling converts.
        ScreenerConditionGroup withDisabledCorrupt = Group(
            LogicalOperator.And,
            null,
            new ScreenerConditionLeaf(new ScreenerIndicatorEntry
            {
                IsEnabled = false,
                LeftHand = null!,
                TargetMode = RightHandTargetMode.Indicator,
                RightHand = null!,
            }),
            Leaf(IndicatorSide((IndicatorType)99999), isEnabled: false),
            Leaf());
        ScreenerToBacktestConversionResult converted = ScreenerBacktestConditionBridge.Convert(
            withDisabledCorrupt, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, limits);
        Assert.True(converted.Success);
        Assert.Single(converted.Tree!.EntryLong.Children);
    }

    [Fact]
    public void TwoSymbolSide_ConvertsWithItsComparisonSymbol_AndReportsWhatABacktestCannotRun()
    {
        BacktestSettings limits = SmallLimits();
        const string path = "EntryLong.children[0].left";
        Dictionary<string, object> Spy() => new() { ["ComparisonSymbol"] = "SPY" };
        ScreenerToBacktestConversionResult Convert(ScreenerConditionLeaf leaf, TimeFrame primaryFrame = TimeFrame.D1)
            => ScreenerBacktestConditionBridge.Convert(leaf, primaryFrame, BacktestConditionSection.Entry, TradeSide.Long, limits);

        ScreenerToBacktestConversionResult converted = Convert(Leaf(IndicatorSide(IndicatorType.PairRatio, parameters: Spy())));
        Assert.True(converted.Success);
        var convertedLeaf = Assert.IsType<BacktestConditionLeaf>(Assert.Single(converted.Tree!.EntryLong.Children));
        Assert.Equal("SPY", Assert.IsType<CorePairRatioParameter>(convertedLeaf.Comparison.Left.Parameters).ComparisonSymbol);

        // Without a symbol the correlations compare Price with Volume; every other two-symbol indicator needs one.
        foreach (IndicatorType correlation in BacktestIndicatorEligibility.CrossTickerUnsupportedTypes)
        {
            Assert.True(Convert(Leaf(IndicatorSide(correlation))).Success, correlation.ToString());
        }

        ScreenerToBacktestConversionResult blank = Convert(Leaf(IndicatorSide(IndicatorType.PairRatio)));
        AssertSingleIssue(blank, path, ConditionConversionIssueCode.ParameterBindingFailed);
        Assert.Contains("'PairRatio' needs a ComparisonSymbol.", blank.Issues[0].Message);

        ScreenerToBacktestConversionResult weeklySide = Convert(Leaf(IndicatorSide(IndicatorType.PairRatio, frame: TimeFrame.W1, parameters: Spy())));
        AssertSingleIssue(weeklySide, path, ConditionConversionIssueCode.UnsupportedTimeframe);
        Assert.Contains("daily bars only", weeklySide.Issues[0].Message);

        ScreenerToBacktestConversionResult weeklyRun = Convert(
            Leaf(IndicatorSide(IndicatorType.PairRatio, frame: TimeFrame.W1, parameters: Spy())), TimeFrame.W1);
        AssertSingleIssue(weeklyRun, path, ConditionConversionIssueCode.UnsupportedTimeframe);
        Assert.Contains("needs a daily (D1) backtest", weeklyRun.Issues[0].Message);

        // A daily two-symbol side beside a weekly single-symbol side converts.
        Assert.True(Convert(Leaf(
            IndicatorSide(IndicatorType.PairRatio, parameters: Spy()),
            targetMode: RightHandTargetMode.Indicator,
            right: IndicatorSide(IndicatorType.SMA, frame: TimeFrame.W1))).Success);
    }

    private static ScreenerToBacktestConversionResult Parity(IScreenerConditionNode? root, TimeFrame frame = TimeFrame.D1, bool complete = true)
        => ScreenerBacktestConditionBridge.ConvertForParity(root, frame, BacktestConditionSection.Entry, TradeSide.Long, new BacktestSettings(), complete);

    [Theory]
    [InlineData(TimeFrame.D1, true)]
    [InlineData(TimeFrame.D1, false)]
    [InlineData(TimeFrame.W1, true)]
    [InlineData(TimeFrame.W1, false)]
    [InlineData(TimeFrame.MN1, true)]
    [InlineData(TimeFrame.MN1, false)]
    public void Parity_PreconditionsAreExplicitAndDoNotReplaceStructuralConversion(TimeFrame frame, bool complete)
    {
        var source = Leaf(IndicatorSide(frame: frame));
        Assert.True(ScreenerBacktestConditionBridge.Convert(source, frame, BacktestConditionSection.Entry, TradeSide.Long, SmallLimits()).Success);
        var result = Parity(source, frame, complete);
        if (frame == TimeFrame.D1 && complete) Assert.NotNull(result.Tree);
        else AssertSingleIssue(result, "EntryLong", ConditionConversionIssueCode.ParityPreconditionNotMet);
    }

    [Fact]
    public void Parity_ValidationOrderAndStableLegacyIssueNumbers()
    {
        Assert.Throws<ArgumentNullException>(() => ScreenerBacktestConditionBridge.ConvertForParity(null, (TimeFrame)999, (BacktestConditionSection)999, (TradeSide)999, null!, false));
        Assert.Throws<InvalidOperationException>(() => ScreenerBacktestConditionBridge.ConvertForParity(null, (TimeFrame)999, (BacktestConditionSection)999, (TradeSide)999, SmallLimits(maxDepth: 0), false));
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenerBacktestConditionBridge.ConvertForParity(null, (TimeFrame)999, (BacktestConditionSection)999, TradeSide.Long, SmallLimits(), false));
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenerBacktestConditionBridge.ConvertForParity(null, (TimeFrame)999, BacktestConditionSection.Entry, (TradeSide)999, SmallLimits(), false));
        AssertSingleIssue(Parity(null, (TimeFrame)999, false), "EntryLong", ConditionConversionIssueCode.UnsupportedPrimaryFrame);
        AssertSingleIssue(Parity(null, TimeFrame.W1, false), "EntryLong", ConditionConversionIssueCode.NullInput);
        string[] legacy = "NullInput UnsupportedCategory UnsupportedTargetMode UnsupportedOperator IneligibleIndicatorNonCausal IneligibleIndicatorSynchronousUnsupported FinerTimeframeThanPrimary UnsupportedTimeframe UnsupportedPrimaryFrame InvalidOffsetNegative OffsetExceedsLimit ParameterBindingFailed TreeLimitExceeded EmptyResultingTree".Split(' ');
        for (int i = 0; i < legacy.Length; i++) Assert.Equal(legacy[i], ((ConditionConversionIssueCode)i).ToString());
        Assert.False(typeof(ScreenerBacktestConditionBridge).GetMethod(nameof(ScreenerBacktestConditionBridge.ConvertForParity))!.GetParameters()[5].IsOptional);
    }

    [Theory]
    [InlineData(TimeFrame.W1)]
    [InlineData(TimeFrame.MN1)]
    public void Parity_SharedScanRules_SeeAcrossBranchesAndKeepPriority(TimeFrame foreign)
    {
        static ScreenerIndicatorSideConfig Pair(string? symbol, TimeFrame frame = TimeFrame.D1)
            => IndicatorSide(IndicatorType.PairRatio, frame, parameters: symbol is null ? null : new() { ["ComparisonSymbol"] = symbol });
        int limit = StockAnalyzer.Core.Models.Watchlist.WatchlistConstants.MaxRelativePerformanceTargets;
        var parts = Enumerable.Range(0, limit).Select(i => (IScreenerConditionNode)Group(LogicalOperator.And, null, Leaf(Pair($"P{i}")))).ToList();
        var within = Group(LogicalOperator.Or, null, parts.ToArray());
        Assert.True(Parity(within).Success);
        parts.Add(Leaf(Pair("p0"))); // same symbol; a disabled off-daily side also contributes nothing
        parts.Add(Leaf(Pair("ignored", foreign), isEnabled: false));
        Assert.True(Parity(Group(LogicalOperator.Or, null, parts.ToArray())).Success);
        parts.Add(Leaf(Pair("extra")));
        AssertSingleIssue(Parity(Group(LogicalOperator.Or, null, parts.ToArray())), "EntryLong", ConditionConversionIssueCode.TooManyComparisonSymbols);
        parts.Add(Leaf(IndicatorSide(frame: foreign)));
        AssertSingleIssue(Parity(Group(LogicalOperator.Or, null, parts.ToArray())), "EntryLong", ConditionConversionIssueCode.ComparisonWithOtherFrames);
        parts.Add(Leaf(IndicatorSide(), targetMode: RightHandTargetMode.Indicator, right: Pair(null)));
        AssertSingleIssue(Parity(Group(LogicalOperator.Or, null, parts.ToArray())), $"EntryLong.children[{parts.Count - 1}].right", ConditionConversionIssueCode.ComparisonSymbolRequired);
        parts.Add(Leaf(Pair("off", foreign)));
        AssertSingleIssue(Parity(Group(LogicalOperator.Or, null, parts.ToArray())), $"EntryLong.children[{parts.Count - 1}].left", ConditionConversionIssueCode.TwoTickerOffDaily);
        var mixed = Leaf(Pair("SPY"), targetMode: RightHandTargetMode.Indicator, right: IndicatorSide(frame: foreign));
        AssertSingleIssue(Parity(mixed), "EntryLong", ConditionConversionIssueCode.ComparisonWithOtherFrames);
        Assert.True(ScreenerBacktestConditionBridge.Convert(mixed, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, SmallLimits()).Success);
    }

    [Fact]
    public void Parity_FiledColumnsAndCriteriaRetainLeftAndRightPathsWithoutSubstitution()
    {
        Assert.Equal(39, ScreenerCrossSectionalColumns.Filed.Count);
        foreach (var (name, category) in ScreenerCrossSectionalColumns.Filed.Select(c => (c.Name, ScreenerItemCategoryType.Column))
            .Concat(ScreenerFiledColumns.All.Select(c => (c.Name, ScreenerItemCategoryType.Column)))
            .Append(("Head and Shoulders", ScreenerItemCategoryType.Criteria)))
        {
            var unsupported = new ScreenerIndicatorSideConfig { CategoryType = category, CustomDisplayName = name };
            foreach (bool left in new[] { true, false })
            {
                var root = Leaf(left ? unsupported : IndicatorSide(), targetMode: RightHandTargetMode.Indicator, right: left ? IndicatorSide() : unsupported);
                string path = left ? "EntryLong.children[0].left" : "EntryLong.children[0].right";
                AssertSingleIssue(Parity(root), path, ConditionConversionIssueCode.UnsupportedCategory);
                AssertSingleIssue(ScreenerBacktestConditionBridge.Convert(root, TimeFrame.D1, BacktestConditionSection.Entry, TradeSide.Long, SmallLimits()), path, ConditionConversionIssueCode.UnsupportedCategory);
            }
        }
    }

    [Theory]
    [InlineData(TimeFrame.W1)]
    [InlineData(TimeFrame.MN1)]
    public void Parity_NonDailyAnchoredVwapIsNotEvaluable(TimeFrame frame)
    {
        var side = IndicatorSide(IndicatorType.AnchoredVWAP, frame);
        var root = Leaf(IndicatorSide(), targetMode: RightHandTargetMode.Indicator, right: side);
        var result = Parity(root);
        Assert.Null(result.Tree);
        Assert.Contains(result.Issues, i => i.Code == ConditionConversionIssueCode.SideNotEvaluableInScreener && i.Path == "EntryLong.children[0].right");
    }

    private static void AssertSingleIssue(
        ScreenerToBacktestConversionResult result,
        string expectedPath,
        ConditionConversionIssueCode expectedCode)
    {
        Assert.False(result.Success);
        Assert.Null(result.Tree);
        ConditionConversionIssue issue = Assert.Single(result.Issues);
        Assert.Equal(expectedPath, issue.Path);
        Assert.Equal(expectedCode, issue.Code);
        Assert.False(string.IsNullOrWhiteSpace(issue.Message));
    }
}
