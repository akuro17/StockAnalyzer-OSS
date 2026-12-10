using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services.Backtest.Engine;

namespace StockAnalyzer.Core.Services.Screener;

/// <summary>Machine-readable reason why a Screener condition node could not be converted to a Backtest condition tree.</summary>
public enum ConditionConversionIssueCode
{
    NullInput,
    UnsupportedCategory,
    UnsupportedTargetMode,
    UnsupportedOperator,
    IneligibleIndicatorNonCausal,
    IneligibleIndicatorSynchronousUnsupported,
    FinerTimeframeThanPrimary,
    UnsupportedTimeframe,
    UnsupportedPrimaryFrame,
    InvalidOffsetNegative,
    OffsetExceedsLimit,
    ParameterBindingFailed,
    TreeLimitExceeded,
    EmptyResultingTree,
}

/// <summary>A single strict conversion failure located at <see cref="Path"/>.</summary>
public sealed record ConditionConversionIssue(string Path, ConditionConversionIssueCode Code, string Message);

/// <summary>Result of <see cref="ScreenerBacktestConditionBridge.Convert"/> (<c>Success == (Tree != null)</c>).</summary>
public sealed record ScreenerToBacktestConversionResult(
    bool Success,
    BacktestConditionTree? Tree,
    IReadOnlyList<ConditionConversionIssue> Issues);

/// <summary>
/// Pure converter from a Screener <see cref="IScreenerConditionNode"/> tree into an independently owned
/// <see cref="BacktestConditionTree"/> under Strict semantics.
/// <para>
/// Phase 1 design note: this class intentionally has NO production caller yet (its consumers are unit and parity
/// tests); it is the foundation for the planned MCP/GUI exposure (backlog B-2) and MUST NOT be removed as dead code.
/// </para>
/// <para>
/// Supported primary frames are D1, W1, and MN1; higher-timeframe sides use <see cref="BacktestOffsetUnit.SideFrameBar"/>
/// with <c>CalendarPeriodEnd</c> closure relative to <c>PeriodEnd(baseBar, primaryFrame)</c>. Complete Screener-parity
/// guarantee applies ONLY when <c>primaryFrame == TimeFrame.D1</c> and <c>CompleteBarsOnly == true</c>.
/// </para>
/// </summary>
public static class ScreenerBacktestConditionBridge
{
    public static ScreenerToBacktestConversionResult Convert(
        IScreenerConditionNode? root,
        TimeFrame primaryFrame,
        BacktestConditionSection section,
        TradeSide side,
        BacktestSettings limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();

        if (!Enum.IsDefined(typeof(BacktestConditionSection), section))
        {
            throw new ArgumentOutOfRangeException(nameof(section), section, "BacktestConditionSection is undefined.");
        }

        if (!Enum.IsDefined(typeof(TradeSide), side))
        {
            throw new ArgumentOutOfRangeException(nameof(side), side, "TradeSide is undefined.");
        }

        string rootPath = BacktestConditionTree.RootName(section, side);

        if (!DataServiceTimeFrames.Supported.Contains(primaryFrame))
        {
            return Fail(new ConditionConversionIssue(
                rootPath,
                ConditionConversionIssueCode.UnsupportedPrimaryFrame,
                $"{rootPath}: primaryFrame '{primaryFrame}' is not supported; expected D1, W1, or MN1."));
        }

        if (root is null)
        {
            return Fail(new ConditionConversionIssue(
                rootPath,
                ConditionConversionIssueCode.NullInput,
                $"{rootPath}: Screener condition node must not be null."));
        }

        ScreenerConditionGroup sourceRoot = root switch
        {
            ScreenerConditionGroup group => group,
            ScreenerConditionLeaf leaf => new ScreenerConditionGroup(
                LogicalOperator.And,
                ImmutableArray.Create<IScreenerConditionNode>(leaf)),
            _ => throw new ArgumentException($"Unsupported Screener condition node type '{root.GetType().Name}'.", nameof(root)),
        };

        var issues = new List<ConditionConversionIssue>();
        BacktestConditionGroup? mappedRoot;
        try
        {
            mappedRoot = MapGroup(sourceRoot, rootPath, isRoot: true, primaryFrame, limits, issues);
        }
        catch (InsufficientExecutionStackException)
        {
            return Fail(new ConditionConversionIssue(
                rootPath,
                ConditionConversionIssueCode.TreeLimitExceeded,
                BacktestConditionTreeRule.NestingTooDeepMessage));
        }

        if (issues.Count > 0)
        {
            return new ScreenerToBacktestConversionResult(false, null, issues.AsReadOnly());
        }

        if (mappedRoot is null)
        {
            return Fail(new ConditionConversionIssue(
                rootPath,
                ConditionConversionIssueCode.EmptyResultingTree,
                $"{rootPath}: Screener condition tree produced no active backtest conditions."));
        }

        BacktestConditionTree tree = BacktestConditionTree.Create((s, t) =>
            s == section && t == side ? mappedRoot : BacktestConditionGroup.EmptyAnd);

        try
        {
            BacktestConditionTree snapshot = BacktestConditionValidator.SnapshotTree(
                tree,
                limits.MaxConditionOffset,
                limits.MaxConditionTreeDepth,
                limits.MaxConditionTreeNodes,
                limits.MaxConditionGroupNameLength);
            return new ScreenerToBacktestConversionResult(true, snapshot, Array.Empty<ConditionConversionIssue>());
        }
        catch (ArgumentException ex)
        {
            return Fail(new ConditionConversionIssue(
                rootPath,
                ConditionConversionIssueCode.TreeLimitExceeded,
                ex.Message));
        }
    }

    private static ScreenerToBacktestConversionResult Fail(ConditionConversionIssue issue)
        => new(false, null, new[] { issue });

    private static BacktestConditionGroup? MapGroup(
        ScreenerConditionGroup group,
        string path,
        bool isRoot,
        TimeFrame primaryFrame,
        BacktestSettings limits,
        List<ConditionConversionIssue> issues)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();

        var children = ImmutableArray.CreateBuilder<IBacktestConditionNode>(group.Children.Length);
        for (int i = 0; i < group.Children.Length; i++)
        {
            string childPath = BacktestConditionTreeRule.ChildPath(path, i);
            switch (group.Children[i])
            {
                case ScreenerConditionGroup childGroup:
                    BacktestConditionGroup? mappedGroup = MapGroup(
                        childGroup,
                        childPath,
                        isRoot: false,
                        primaryFrame,
                        limits,
                        issues);
                    if (mappedGroup is not null)
                    {
                        children.Add(mappedGroup);
                    }
                    break;

                case ScreenerConditionLeaf childLeaf:
                    BacktestConditionLeaf? mappedLeaf = MapLeaf(childLeaf, childPath, primaryFrame, limits, issues);
                    if (mappedLeaf is not null)
                    {
                        children.Add(mappedLeaf);
                    }
                    break;

                default:
                    throw new ArgumentException($"Unsupported Screener condition node type '{group.Children[i].GetType().Name}'.", nameof(group));
            }
        }

        if (children.Count == 0)
        {
            return null;
        }

        return new BacktestConditionGroup(group.Operator, children.ToImmutable(), isRoot ? null : group.Name);
    }

    private static BacktestConditionLeaf? MapLeaf(
        ScreenerConditionLeaf leaf,
        string path,
        TimeFrame primaryFrame,
        BacktestSettings limits,
        List<ConditionConversionIssue> issues)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();

        ScreenerIndicatorEntry entry = leaf.Entry;
        if (!entry.IsEnabled)
        {
            return null;
        }

        if (entry.TargetMode is not (RightHandTargetMode.NumericValue or RightHandTargetMode.Indicator))
        {
            issues.Add(new ConditionConversionIssue(
                path,
                ConditionConversionIssueCode.UnsupportedTargetMode,
                $"{path}: TargetMode '{entry.TargetMode}' is not supported in Backtest conditions."));
            return null;
        }

        if (!IsSupportedOperator(entry.Operator))
        {
            issues.Add(new ConditionConversionIssue(
                path,
                ConditionConversionIssueCode.UnsupportedOperator,
                $"{path}: Operator '{entry.Operator}' is not supported in Backtest conditions."));
            return null;
        }

        if (entry.LeftHand is null)
        {
            throw new ArgumentException($"{path}.left: Condition leaf LeftHand must not be null.", nameof(leaf));
        }

        BacktestConditionSide? left = ConvertSide(entry.LeftHand, $"{path}.left", primaryFrame, limits, issues);
        BacktestConditionSide? right = null;
        if (entry.TargetMode == RightHandTargetMode.Indicator)
        {
            if (entry.RightHand is null)
            {
                throw new ArgumentException($"{path}.right: Condition leaf RightHand is required when TargetMode is Indicator.", nameof(leaf));
            }

            right = ConvertSide(entry.RightHand, $"{path}.right", primaryFrame, limits, issues);
        }

        if (left is null || (entry.TargetMode == RightHandTargetMode.Indicator && right is null))
        {
            return null;
        }

        return new BacktestConditionLeaf(new BacktestConditionEntry
        {
            Left = left,
            Operator = entry.Operator,
            TargetMode = entry.TargetMode,
            RightNumericValue = entry.RightNumericValue,
            Right = right,
        });
    }

    private static BacktestConditionSide? ConvertSide(
        ScreenerIndicatorSideConfig side,
        string sidePath,
        TimeFrame primaryFrame,
        BacktestSettings limits,
        List<ConditionConversionIssue> issues)
    {
        if (side.CategoryType != ScreenerItemCategoryType.Indicator)
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.UnsupportedCategory,
                $"{sidePath}: CategoryType '{side.CategoryType}' is not supported; only Indicator sides can be converted."));
            return null;
        }

        if (!Enum.IsDefined(typeof(IndicatorType), side.IndicatorType))
        {
            throw new ArgumentOutOfRangeException(
                nameof(side),
                side.IndicatorType,
                $"{sidePath}: IndicatorType '{side.IndicatorType}' is undefined.");
        }

        int sideIssueStart = issues.Count;

        TimeFrame frame = ScreenerSideFrames.FrameOf(side);
        if (!DataServiceTimeFrames.Supported.Contains(frame))
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.UnsupportedTimeframe,
                $"{sidePath}: TimeFrame '{frame}' is not supported; expected D1, W1, or MN1."));
        }
        else if (frame < primaryFrame)
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.FinerTimeframeThanPrimary,
                $"{sidePath}: TimeFrame '{frame}' is finer than primaryFrame '{primaryFrame}'."));
        }

        bool comparesTwoSymbols = ScreenerIndicatorEligibility.IsTwoTickerType(side.IndicatorType);
        if (comparesTwoSymbols && primaryFrame != TimeFrame.D1)
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.UnsupportedTimeframe,
                $"{sidePath}: {BacktestComparisonRequests.DailyRunRequiredMessage(side.IndicatorType)}"));
        }
        else if (comparesTwoSymbols && frame != TimeFrame.D1)
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.UnsupportedTimeframe,
                $"{sidePath}: {BacktestComparisonRequests.DailyFrameOnlyMessage(side.IndicatorType, frame)}"));
        }

        BacktestIndicatorViolationReason violation = BacktestRunIndicatorEligibility.Check(side.IndicatorType, side.OutputName);
        if (violation == BacktestIndicatorViolationReason.NonCausal)
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.IneligibleIndicatorNonCausal,
                $"{sidePath}: {BacktestIndicatorEligibility.Describe(side.IndicatorType, side.OutputName, violation)}"));
        }
        else if (violation is BacktestIndicatorViolationReason.SynchronousCalculationUnsupported or BacktestIndicatorViolationReason.CrossTickerUnsupported)
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.IneligibleIndicatorSynchronousUnsupported,
                $"{sidePath}: {BacktestIndicatorEligibility.Describe(side.IndicatorType, side.OutputName, violation)}"));
        }

        if (!BacktestConditionOffsetRule.IsValid(side.Offset))
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.InvalidOffsetNegative,
                $"{sidePath}: Offset {side.Offset} must be >= {BacktestConditionOffsetRule.MinOffset}."));
        }
        else if (!BacktestConditionOffsetRule.IsWithinLimit(side.Offset, limits.MaxConditionOffset))
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.OffsetExceedsLimit,
                $"{sidePath}: Offset {side.Offset} exceeds configured Backtest:MaxConditionOffset ({limits.MaxConditionOffset})."));
        }

        if (issues.Count > sideIssueStart)
        {
            return null;
        }

        CoreIndicatorParameterBase? configuredParameters;
        try
        {
            configuredParameters = ScreenerValueExtractor.Default.CreateConfiguredParameterObject(side.IndicatorType, side.Parameters);
            configuredParameters?.Validate();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.ParameterBindingFailed,
                $"{sidePath}: {ex.GetType().Name}: {ex.Message}"));
            return null;
        }

        if (comparesTwoSymbols
            && BacktestComparisonRequests.NamedSymbol(configuredParameters) is null
            && !ScreenerComparisonSymbols.IsComparisonSymbolOptional(side.IndicatorType))
        {
            issues.Add(new ConditionConversionIssue(
                sidePath,
                ConditionConversionIssueCode.ParameterBindingFailed,
                $"{sidePath}: {BacktestComparisonRequests.SymbolRequiredMessage(side.IndicatorType)}"));
            return null;
        }

        PriceType? resolvedPriceSource = side.IndicatorType == IndicatorType.Price
            ? ScreenerValueExtractor.ResolveSidePriceType(side)
            : null;
        string outputName = side.IndicatorType == IndicatorType.Price
            ? IndicatorResult.MainSeriesName
            : IndicatorOutputSeriesResolver.Normalize(side.IndicatorType, side.OutputName, resolvedPriceSource);

        return new BacktestConditionSide
        {
            IndicatorType = side.IndicatorType,
            Parameters = configuredParameters?.Clone(),
            OutputName = outputName,
            Offset = side.Offset,
            Frame = frame == primaryFrame ? null : frame,
            OffsetUnit = frame > primaryFrame ? BacktestOffsetUnit.SideFrameBar : BacktestOffsetUnit.BaseBar,
            PriceSource = resolvedPriceSource,
        };
    }

    private static bool IsSupportedOperator(ComparisonOperator value) => value is
        ComparisonOperator.GreaterThan or
        ComparisonOperator.GreaterThanOrEqual or
        ComparisonOperator.LessThan or
        ComparisonOperator.LessThanOrEqual or
        ComparisonOperator.Equal or
        ComparisonOperator.NotEqual;
}
